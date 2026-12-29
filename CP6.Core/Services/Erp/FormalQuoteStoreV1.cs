using System.Security.Cryptography;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;

namespace CP6.Core.Services.Erp;

internal sealed class FormalQuoteStoreV1(CP6Context db, Guid environment, string mode, IDataProtectionProvider protection,
    IQuotePartnerOriginV1? origins = null)
{
    internal const string Journal = "Main.Erp.FormalQuote.v1";
    private const string Contract = "QTN-STATE/1";
    private readonly IDataProtector protector = protection.CreateProtector(Journal, db.CurrentTenantId.ToString("D"),
        environment.ToString("D"), mode);
    private sealed record Row(Guid Operation, Guid Actor, Guid Root, long Revision, long Version, string Action,
        byte[] Input, string InputDigest, byte[] Result, string ResultDigest, string Outcome, string? SealIntent);
    private sealed record ProtectedOriginal(byte[] Bytes);
    internal sealed record Original(Guid Actor, QuoteCommandV1 Command, QuoteReceiptV1 Receipt, string Authority, DateTimeOffset At,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        QuotePartnerOriginV1? Origin = null);

    internal Task Hold(string kind, Guid id, CancellationToken ct)
    {
        var key = $"formal-quote/{db.CurrentTenantId:D}/{environment:D}/{mode}/{kind}/{id:D}";
        return OwnerAdmissionLocksV1.Hold(db, key, () => db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtextextended({key}, 0))", ct), ct);
    }

    private IQueryable<Row> Rows() => db.Database.SqlQuery<Row>($"""
        SELECT operation_id AS "Operation",actor_id AS "Actor",object_ids[1] AS "Root",
            (audit_json->>'revision')::bigint AS "Revision",(audit_json->>'version')::bigint AS "Version",
            audit_json->>'action' AS "Action",input_bytes AS "Input",input_sha256 AS "InputDigest",
            result_bytes AS "Result",audit_json->>'digest' AS "ResultDigest",
            audit_json->>'outcome' AS "Outcome",audit_json->>'sealIntent' AS "SealIntent"
        FROM cp6_main_owner_v1.operations
        WHERE tenant_id={db.CurrentTenantId} AND owner={Journal} AND contract={Contract}
          AND state='COMMITTED' AND object_ids[2]={environment} AND audit_json->>'mode'={mode}
        """);

    internal static string Tag(QuoteStateV1 state) =>
        $"\"QTN1:{state.QuoteId:D}:{state.Revision}:{Digest(state)}\"";

    private static OrderPriceCorrectionException Corrupt() => Invalid("QUOTE_ORIGINAL_UNAVAILABLE", 503);

    private Original? Decode(Row? row)
    {
        if (row == null) return null;
        try
        {
            if (MainOwnerOperationJournalV1.Digest(row.Input) != row.InputDigest ||
                MainOwnerOperationJournalV1.Digest(row.Result) != row.ResultDigest) throw Corrupt();
            var payload = JsonSerializer.Deserialize<ProtectedOriginal>(row.Result) ?? throw Corrupt();
            var stored = JsonSerializer.Deserialize<Original>(protector.Unprotect(payload.Bytes)) ?? throw Corrupt();
            var receipt = stored.Receipt;
            var state = receipt.State;
            if (state.TenantId != db.CurrentTenantId || state.EnvironmentId != environment || state.EvidenceMode != mode ||
                stored.Actor != row.Actor || state.QuoteId != row.Root || state.Revision != row.Revision ||
                state.VersionNo != row.Version || receipt.OperationId != row.Operation || stored.Command.OperationId != row.Operation ||
                receipt.Action != row.Action || stored.Command.Action != row.Action || stored.Command.QuoteId != row.Root ||
                receipt.ETag != Tag(state) || receipt.IntentDigest != Digest(stored.Command) ||
                receipt.Outcome != row.Outcome || SealIntent(stored.Command) != row.SealIntent ||
                !protector.Unprotect(row.Input).AsSpan().SequenceEqual(MainOwnerOperationJournalV1.Encode(stored.Command)) ||
                state.Version != null && Digest(state.Version.Content) != state.Version.Digest) throw Corrupt();
            return stored with { Receipt = receipt with { OriginalRequest = stored.Command } };
        }
        catch (Exception error) when (error is CryptographicException or JsonException)
        {
            throw new OrderPriceCorrectionException("QUOTE_ORIGINAL_UNAVAILABLE", 503, error);
        }
    }

    internal async Task<Original?> Operation(Guid id, CancellationToken ct) =>
        Decode(await Rows().SingleOrDefaultAsync(row => row.Operation == id, ct));

    internal async Task<Original?> Creation(Guid id, CancellationToken ct) =>
        Decode(await Rows().SingleOrDefaultAsync(row => row.Root == id && row.Revision == 1 && row.Outcome == "COMMITTED", ct));

    internal Task<bool> Registered(Guid id, CancellationToken ct) => db.Database.SqlQuery<bool>($"""
        SELECT EXISTS(SELECT FROM cp6_main_owner_v1.operations WHERE tenant_id={db.CurrentTenantId}
            AND owner={QuoteIssueStoreV1.Owner} AND object_ids[1]={id} AND object_ids[2]={environment}
            AND state='COMMITTED' AND audit_json->>'mode'={mode} AND audit_json->>'Action' IN ('SAVE','COPY')) AS "Value"
        """).SingleAsync(ct);

    internal async Task<Original?> Head(Guid id, CancellationToken ct) =>
        Decode(await Rows().Where(row => row.Root == id && row.Outcome == "COMMITTED")
            .OrderByDescending(row => row.Revision).FirstOrDefaultAsync(ct));

    // 工作稿可在原版签发后继续修订。只有实际封存才递增版号，重放的 NO_CHANGE 不参与选版。
    internal async Task<Original?> LatestSeal(Guid id, CancellationToken ct) =>
        Decode(await Rows().Where(row => row.Root == id && row.Action == "SEAL" && row.Outcome == "COMMITTED")
            .OrderByDescending(row => row.Version).FirstOrDefaultAsync(ct));

    // 同一封存版之后的增量构成本稿。只认解封并核对过的业务原件，不把接收、应用或查询人算成编辑者。
    internal async Task<Guid[]> Editors(QuoteStateV1 state, Guid submitter, CancellationToken ct)
    {
        var edits = await Rows().Where(row => row.Root == state.QuoteId && row.Version == state.VersionNo &&
            row.Revision <= state.Revision && row.Outcome == "COMMITTED" &&
            (row.Action == "CREATE" || row.Action == "COPY" || row.Action == "SAVE" || row.Action == "REVISE"))
            .ToArrayAsync(ct);
        if (edits.Length == 0) throw Corrupt();
        return edits.Select(row => Decode(row)!.Actor).Append(state.Editor).Append(submitter).Distinct().Order().ToArray();
    }

    internal async Task<Original?> Version(Guid id, long number, CancellationToken ct) =>
        Decode(await Rows().SingleOrDefaultAsync(row => row.Root == id && row.Version == number &&
            row.Action == "SEAL" && row.Outcome == "COMMITTED", ct));

    internal sealed record Lineage(Original Creation, Original Draft, Original Submission, Original? Withdrawal,
        Original Received, Original Applied);

    private static bool Follows(QuoteStateV1 before, QuoteCommandV1 command, QuoteStateV1 after) =>
        (before.Phase, command.Action, after.Phase) switch
        {
            ("DRAFT" or "REJECTED" or "WITHDRAWN", "SAVE", "DRAFT") => true,
            ("SEALED" or "APPROVED" or "DECIDED", "REVISE", "DRAFT") => before.Review?.Decision == "APPROVED",
            ("DRAFT", "SUBMIT", "REVIEW") => after.Review?.Submission?.CommandId == command.OperationId,
            ("REVIEW", "WITHDRAW", "WITHDRAW_PENDING") => after.Review?.Withdrawal?.Fact.OwnerCommandId == command.OperationId,
            ("REVIEW" or "WITHDRAW_PENDING", "RECEIVE", "DECIDED") =>
                before.Review?.SubmissionId == command.SubmissionId && after.Review?.DecisionId == command.DecisionId,
            ("DECIDED", "APPLY", "APPROVED" or "REJECTED" or "WITHDRAWN") =>
                before.Review?.Decision == after.Phase && before.Review.SubmissionId == command.SubmissionId &&
                before.Review.DecisionId == command.DecisionId && after.Review?.ApplicationId == command.OperationId,
            ("APPROVED", "SEAL", "SEALED") => true,
            _ => false
        };

    // 按真正的父摘要和强标签回溯。版本号只在 SEAL 递增，不能把封存后的号用来找本稿编辑者。
    internal async Task<Lineage> Trace(Original seal, CancellationToken ct, bool proposed = false)
    {
        var state = seal.Receipt.State;
        var rows = await Rows().Where(row => row.Root == state.QuoteId && row.Outcome == "COMMITTED" &&
            row.Revision <= state.Revision).OrderBy(row => row.Revision).ToArrayAsync(ct);
        if (rows.LongLength + (proposed ? 1 : 0) != state.Revision || rows.Length < 4) throw Corrupt();
        var originals = rows.Select(row => Decode(row)!).ToArray();
        if (proposed) originals = [.. originals, seal];
        var creation = originals[0];
        if (creation.Command.Action is not ("CREATE" or "COPY") || creation.Receipt.State.ParentDigest != null ||
            creation.Receipt.State.Phase != "DRAFT" || creation.Receipt.State.VersionNo != 0 ||
            originals[^1].Receipt.ETag != seal.Receipt.ETag) throw Corrupt();
        for (var i = 0; i < originals.Length; i++)
        {
            var entry = originals[i];
            var current = entry.Receipt.State;
            if (current.Revision != i + 1 || current.Creator != creation.Actor || current.Body.OfferKey != state.Body.OfferKey ||
                current.Body.LegalEntityKey != state.Body.LegalEntityKey) throw Corrupt();
            if (i == 0) continue;
            var prior = originals[i - 1].Receipt;
            if (!Follows(prior.State, entry.Command, current) || entry.Command.IfMatch != prior.ETag ||
                current.ParentDigest != Digest(prior.State) ||
                current.VersionNo != prior.State.VersionNo + (entry.Command.Action == "SEAL" ? 1 : 0)) throw Corrupt();
        }
        var parents = originals.ToDictionary(item => Digest(item.Receipt.State), StringComparer.Ordinal);
        Original Parent(Original child) => child.Receipt.State.ParentDigest is { } hash &&
            parents.TryGetValue(hash, out var prior) ? prior : throw Corrupt();
        var apply = Parent(seal);
        var receive = Parent(apply);
        var open = Parent(receive);
        var withdrawal = open.Command.Action == "WITHDRAW" ? open : null;
        var submit = withdrawal == null ? open : Parent(withdrawal);
        var draft = Parent(submit);
        if (seal.Command.Action != "SEAL" || state.Phase != "SEALED" || apply.Command.Action != "APPLY" ||
            state.Review?.ApplicationId != apply.Command.OperationId ||
            state.Review?.Submission?.CommandId != submit.Command.OperationId ||
            apply.Receipt.State.Phase != "APPROVED" || receive.Command.Action != "RECEIVE" ||
            receive.Receipt.State.Phase != "DECIDED" || submit.Command.Action != "SUBMIT" ||
            submit.Receipt.State.Phase != "REVIEW" || draft.Receipt.State.Phase != "DRAFT" ||
            draft.Command.Action is not ("SAVE" or "REVISE" or "CREATE" or "COPY")) throw Corrupt();
        return new(creation, draft, submit, withdrawal, receive, apply);
    }

    private static string? SealIntent(QuoteCommandV1 command) => command.Action != "SEAL" ? null :
        Digest(new { command.QuoteId, command.IfMatch, command.Corrections });

    internal async Task<Original?> SealedBusiness(QuoteCommandV1 command, CancellationToken ct)
    {
        var key = SealIntent(command) ?? throw Invalid();
        return Decode(await Rows().SingleOrDefaultAsync(row => row.Root == command.QuoteId &&
            row.Action == "SEAL" && row.Outcome == "COMMITTED" && row.SealIntent == key, ct));
    }

    internal async Task<QuoteReceiptV1> Append(OperationsAccessV1 access, QuoteCommandV1 command,
        QuoteStateV1 state, DateTimeOffset now, CancellationToken ct, bool replay = false, QuotePartnerOriginV1? copyOrigin = null)
    {
        if (!access.HoldsWriteFence || !access.OwnsContext(db) || state.QuoteId != command.QuoteId ||
            state.TenantId != db.CurrentTenantId || state.EnvironmentId != environment || state.EvidenceMode != mode)
            throw Invalid("QUOTE_TRANSACTION_MISMATCH", 503);
        var receipt = new QuoteReceiptV1(command.OperationId, command.Action, Digest(command), Tag(state), state,
            replay ? "NO_CHANGE" : "COMMITTED");
        var original = new Original(access.ActorId, command, receipt, access.ReadScopeVersion, now,
            copyOrigin ?? (command.Action is "CREATE" or "COPY" ? origins?.AtCreation(command.OperationId) : null));
        var application = command.Action == "APPLY" ? state.Review?.Application : null;
        var result = new ProtectedOriginal(protector.Protect(MainOwnerOperationJournalV1.Encode(original)));
        await new MainOwnerOperationJournalV1(db).Store(Journal, Contract, command.OperationId, access.ActorId,
            protector.Protect(MainOwnerOperationJournalV1.Encode(command)), result, [state.QuoteId, environment],
            new { revision = state.Revision, version = state.VersionNo, action = command.Action, mode, digest = Digest(result),
                outcome = receipt.Outcome, sealIntent = SealIntent(command), receipt.IntentDigest, state.Phase,
                state.ParentDigest, original.At, applicationHash = application == null ? null :
                    Oa.ApprovalCanonicalV2.Hash(Oa.ApprovalCanonicalV2.Bytes(application)),
                ReceiptEventId = application?.ReceiptEventId, SubmissionId = application?.SubmissionId,
                DecisionId = application?.DecisionId }, ct);
        return receipt with { OriginalRequest = command };
    }
}
