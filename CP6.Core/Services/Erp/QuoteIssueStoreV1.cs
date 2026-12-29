using System.Security.Cryptography;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Core.Services.Erp;

internal sealed partial class QuoteIssueStoreV1(CP6Context db, Guid environment, string mode, IDataProtectionProvider protection)
{
    internal const string Owner = "Main.Erp.QuoteOffer.v1";
    private const string Contract = "QTN-OFFER/1";
    private Guid Tenant => db.CurrentTenantId;
    private readonly IDataProtector vault = protection.CreateProtector(Owner, db.CurrentTenantId.ToString("D"), environment.ToString("D"), mode);
    private sealed record Envelope(Guid Version, byte[] Material, QuoteOfferInputV1 Request, QuoteOfferHeadersV1 Headers, byte[] Mac);
    private sealed record Protected(byte[] Bytes);
    private static OrderPriceCorrectionException Corrupt() => Invalid("REPLAY_EVIDENCE_UNAVAILABLE", 503);

    internal byte[] Seal<T>(string purpose, T value) => vault.CreateProtector(purpose).Protect(Encode(value));

    internal T Open<T>(string purpose, byte[] bytes) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(vault.CreateProtector(purpose).Unprotect(bytes)) ?? throw Corrupt(); }
        catch (Exception e) when (e is JsonException or CryptographicException) { throw Corrupt(); }
    }

    internal static Guid Address(Guid actor, Guid key) =>
        new(SHA256.HashData(Encode(new { Owner, actor, key })).AsSpan(0, 16));

    private static byte[] Fingerprint(Guid version, byte[] material, QuoteOfferInputV1 input) =>
        HMACSHA256.HashData(material, Encode(new { domain = Contract, version, input }));

    private static void CheckHeaders(QuoteOfferInputV1 input, QuoteOfferHeadersV1 headers)
    {
        if (headers.IfMatch.Length != 1 || headers.IfMatch[0].Trim(' ', '\t') != input.IfMatch ||
            headers.Keys.Length != 1 || !Guid.TryParseExact(headers.Keys[0], "D", out var id) || id != input.Key ||
            headers.Intent.Length != 0 || headers.Fact.Length != 0 || input.Intent != null || input.Fact != null)
            throw Invalid("PRECONDITION_BODY_MISMATCH", 400);
    }

    internal async Task Record(QuoteOfferInputV1 input, QuoteOfferHeadersV1 headers, QuoteOfferResultV1 reply, CancellationToken ct)
    {
        CheckHeaders(input, headers);
        var operation = Address(input.Actor, input.Key);
        var version = Guid.NewGuid();
        var material = RandomNumberGenerator.GetBytes(32);
        try
        {
            var frozen = new Envelope(version, material, input, headers, Fingerprint(version, material, input));
            var result = new Protected(Seal($"result/{operation:D}", reply));
            await new MainOwnerOperationJournalV1(db).Store(Owner, Contract, operation, input.Actor,
                Seal($"command/{operation:D}", frozen), result, [reply.Request.QuoteId, environment],
                new { mode, reply.Request.Action, reply.Outcome, reply.Revision, reply.VersionNo, version,
                    digest = FormalQuoteRulesV1.Digest(result) }, ct);
        }
        finally { CryptographicOperations.ZeroMemory(material); }
    }

    internal async Task<(QuoteOfferInputV1 Input, QuoteOfferResultV1 Result)?> Original(Guid actor, Guid key, CancellationToken ct)
    {
        var operation = Address(actor, key);
        var row = await new MainOwnerOperationJournalV1(db).Read(Owner, operation, ct);
        if (row == null) return null;
        if (row.Actor != actor || row.Objects.Length != 2 || row.Objects[1] != environment) throw Missing();
        if (row.State != "COMMITTED" || row.Contract != Contract || row.Input == null ||
            row.Digest != MainOwnerOperationJournalV1.Digest(row.Input)) throw Corrupt();
        var stored = Open<Envelope>($"command/{operation:D}", row.Input);
        try
        {
            var input = stored.Request;
            var payload = JsonSerializer.Deserialize<Protected>(row.Result) ?? throw Corrupt();
            var result = Open<QuoteOfferResultV1>($"result/{operation:D}", payload.Bytes);
            CheckHeaders(input, stored.Headers);
            if (stored.Material.Length != 32 || stored.Version == Guid.Empty ||
                !CryptographicOperations.FixedTimeEquals(stored.Mac, Fingerprint(stored.Version, stored.Material, input)) ||
                input.Tenant != Tenant || input.Actor != actor || input.Key != key || input.Operation != input.Body.Action ||
                result.CommandKey != key || result.IfMatch != input.IfMatch || result.Request.QuoteId != row.Objects[0] ||
                !Encode(input.Body).AsSpan().SequenceEqual(Encode(result.Request))) throw Corrupt();
            return (input, result);
        }
        catch (JsonException) { throw Corrupt(); }
        finally { CryptographicOperations.ZeroMemory(stored.Material); }
    }

    internal async Task<QuoteOfferBindingV1?> Binding(Guid root, CancellationToken ct)
    {
        var bytes = await db.Database.SqlQuery<byte[]>($"""
            SELECT original AS "Value" FROM cp6_quote_v1.bindings WHERE tenant_id={Tenant} AND quote_id={root}
            """).SingleOrDefaultAsync(ct);
        if (bytes == null) return null;
        var binding = Open<QuoteOfferBindingV1>($"binding/{root:D}", bytes);
        var o = binding.Origin;
        if (o.Quote != root || o.Tenant != Tenant || o.Environment != environment || o.Mode != mode ||
            (!o.IsManual && !o.IsIntake) || !await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_quote_v1.bindings WHERE tenant_id={Tenant} AND quote_id={root}
                AND legal={o.Legal} AND offer={o.Offer} AND customer={o.Customer} AND kind={o.Kind} AND creation={o.Creation}) AS "Value"
                """).SingleAsync(ct)) throw Corrupt();
        return binding;
    }

    internal async Task Claim(QuoteOfferBindingV1 binding, bool create, CancellationToken ct)
    {
        var o = binding.Origin;
        if (o.IsIntake)
        {
            var identity = Owner + "/claim/" + FormalQuoteRulesV1.Digest(new { Tenant, o.Legal, o.Owner, o.Id, o.Offer });
            await OwnerAdmissionLocksV1.Hold(db, identity, () => db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended({identity},0))", ct), ct);
        }
        if (create)
        {
            var bytes = Seal($"binding/{o.Quote:D}", binding);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_quote_v1.bindings(tenant_id,quote_id,legal,customer,offer,kind,creation,original)
                VALUES({Tenant},{o.Quote},{o.Legal},{o.Customer},{o.Offer},{o.Kind},{o.Creation},{bytes})
                """, ct);
            if (o.IsIntake && await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_quote_v1.claims(tenant_id,quote_id,legal,owner,business_root,offer)
                VALUES({Tenant},{o.Quote},{o.Legal},{o.Owner},{o.Id},{o.Offer}) ON CONFLICT DO NOTHING
                """, ct) != 1) throw Invalid("SOURCE_OFFER_CONFLICT", 409);
        }
        await VerifyClaim(binding, ct);
    }

    internal async Task VerifyClaim(QuoteOfferBindingV1 binding, CancellationToken ct)
    {
        var o = binding.Origin;
        if (await Binding(o.Quote, ct) != binding || o.IsIntake && !await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_quote_v1.claims WHERE tenant_id={Tenant} AND quote_id={o.Quote}
                AND legal={o.Legal} AND owner={o.Owner} AND business_root={o.Id} AND offer={o.Offer}) AS "Value"
            """).SingleAsync(ct)) throw Required();
    }

    internal static OrderPriceCorrectionException Required() => Invalid("SOURCE_OFFER_CLAIM_REQUIRED", 409);

    internal async Task Select(QuoteOfferTicketV1 ticket, long revision, CancellationToken ct)
    {
        var bytes = Seal($"selection/{ticket.Selection:D}", ticket);
        if (await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_quote_v1.selections(tenant_id,quote_id,revision,selection,original)
            VALUES({Tenant},{ticket.Binding.Origin.Quote},{revision},{ticket.Selection},{bytes})
            ON CONFLICT DO NOTHING
            """, ct) != 1) throw Invalid("QUOTE_CONTEXT_STALE", 412);
    }

    internal static QuoteSealSubjectV1 Subject(QuoteStateV1 state, QuoteSealedV1? previous)
    {
        if (state.Review is not { Submission: { } submission, DecisionId: { } decision, ApplicationId: { } application,
            EvidenceDigest: { } evidence, Decision: "APPROVED" } review || submission.Subject != review.Subject ||
            review.Application == null || review.Envelope == null || !Hash(review.Subject.ContentDigest.Value) ||
            !Hash(evidence) || (state.VersionNo > 0) != (previous != null)) throw Corrupt();
        return new(state.QuoteId, review.Subject.BusinessRevision, review.Subject.ContentDigest.Value,
            review.SubmissionId, FormalQuoteRulesV1.Digest(review.Policy), decision,
            FormalQuoteRulesV1.Digest(new { review.Envelope, review.Approvers, evidence }), application, previous?.Digest,
            state.Body.Lines.Where(x => x.Estimate != null).OrderBy(x => x.LineId).Select(x => x.Estimate! with
            { AcceptedAssumptions = x.Estimate!.AcceptedAssumptions.OrderBy(a => a.BindingId).ToArray() }).ToArray());
    }

    internal async Task<QuoteControlV1?> Control(Guid quote, long number, bool first, CancellationToken ct, long? revision = null)
    {
        var row = await db.Database.SqlQuery<ControlRow>($"""
            SELECT original AS "Original",revision AS "Revision",status AS "Status" FROM cp6_quote_v1.controls
            WHERE tenant_id={Tenant} AND quote_id={quote} AND version_no={number} AND (NOT {first} OR revision=1)
                AND ({revision ?? 0} = 0 OR revision={revision ?? 0})
            ORDER BY revision DESC LIMIT 1
            """).SingleOrDefaultAsync(ct);
        if (row == null) return null;
        var control = Open<QuoteControlV1>($"control/{quote:D}/{number}/{row.Revision}", row.Original);
        if (control.QuoteId != quote || control.VersionNo != number || control.Revision != row.Revision ||
            control.Status != row.Status || control.ETag != ControlTag(quote, number, row.Revision)) throw Corrupt();
        return control;
    }

    private sealed record ControlRow(byte[] Original, long Revision, string Status);
    private sealed record SealRow(byte[] Original, long VersionNo, Guid Operation, string Hash);
    private static string ControlTag(Guid quote, long number, long revision) => $"\"QTN-CONTROL:{quote:D}:{number}:{revision}\"";

    internal async Task<QuoteControlV1> AppendIssued(QuoteControlV1 draft, CancellationToken ct)
    {
        if (draft is not { Status: "DRAFT", Revision: 1 } || await Control(draft.QuoteId, draft.VersionNo, false, ct) != draft)
            throw Invalid("QUOTE_STALE", 412);
        return await AppendControl(draft, "ISSUED", ct);
    }

    internal async Task<QuoteControlV1> AppendAccepted(QuoteControlV1 issued, CancellationToken ct)
    {
        if (issued is not { Status: "ISSUED", Revision: 2 } || await Control(issued.QuoteId, issued.VersionNo, false, ct) != issued)
            throw Invalid("QUOTE_STALE", 412);
        return await AppendControl(issued, "ACCEPTED", ct);
    }

    internal async Task<QuoteControlV1> AppendStop(QuoteControlV1 current, string action, CancellationToken ct)
    {
        if (await Control(current.QuoteId, current.VersionNo, false, ct) != current)
            throw Invalid("QUOTE_STALE", 412);
        var status = (action, current.Status) switch
        {
            ("CORRECT", "ACCEPTED") => "WITHDRAWN",
            ("RESTORE", "WITHDRAWN") => "ACCEPTED",
            ("REJECT", "ISSUED") => "REJECTED",
            ("REVOKE_ACCEPTANCE", "ACCEPTED" or "WITHDRAWN") => "WITHDRAWN",
            ("WITHDRAW", "DRAFT" or "ISSUED") => "WITHDRAWN",
            _ => throw Invalid("QUOTE_PHASE_CONFLICT", 409)
        };
        return await AppendControl(current, status, ct);
    }

    private async Task<QuoteControlV1> AppendControl(QuoteControlV1 current, string status, CancellationToken ct)
    {
        var revision = checked(current.Revision + 1);
        var next = current with { Status = status, Revision = revision, ETag = ControlTag(current.QuoteId, current.VersionNo, revision) };
        var bytes = Seal($"control/{next.QuoteId:D}/{next.VersionNo}/{revision}", next);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_quote_v1.controls(tenant_id,quote_id,version_no,revision,status,original)
            VALUES({Tenant},{next.QuoteId},{next.VersionNo},{next.Revision},{next.Status},{bytes})
            """, ct);
        if (await Control(next.QuoteId, next.VersionNo, false, ct) != next) throw Corrupt();
        return next;
    }

    internal async Task<(FormalQuoteStoreV1.Original Seal, QuoteControlV1 Control)?> FindBusiness(
        FormalQuoteStoreV1 store, QuoteSealSubjectV1 subject, CancellationToken ct)
    {
        var hash = FormalQuoteRulesV1.Digest(subject);
        var row = await db.Database.SqlQuery<SealRow>($"""
            SELECT original AS "Original",version_no AS "VersionNo",operation AS "Operation",subject_hash AS "Hash"
            FROM cp6_quote_v1.seals WHERE tenant_id={Tenant} AND quote_id={subject.Quote}
            AND (subject_hash={hash} OR approval={subject.Application})
            """).SingleOrDefaultAsync(ct);
        if (row == null) return null;
        var exact = Open<QuoteSealSubjectV1>($"subject/{subject.Quote:D}/{row.VersionNo}", row.Original);
        var seal = await store.Version(subject.Quote, row.VersionNo, ct) ?? throw Corrupt();
        var control = await Control(subject.Quote, row.VersionNo, true, ct) ?? throw Corrupt();
        if (row.Hash != hash || !Encode(exact).AsSpan().SequenceEqual(Encode(subject)) ||
            seal.Command.OperationId != row.Operation || seal.Receipt.State.Version?.Digest != control.Digest ||
            seal.Receipt.State.Review?.ApplicationId != subject.Application || control.Status != "DRAFT") throw Corrupt();
        return (seal, control);
    }

    internal async Task<QuoteControlV1> StoreSeal(QuoteSealSubjectV1 subject, QuoteReceiptV1 receipt, CancellationToken ct)
    {
        var state = receipt.State;
        var version = state.Version ?? throw Corrupt();
        var quote = state.QuoteId;
        var number = state.VersionNo;
        var control = new QuoteControlV1(quote, number, 1, "DRAFT", version.Digest, version.Content.Totals.Net,
            state.Body.Currency!, ControlTag(quote, number, 1));
        var body = Seal($"subject/{quote:D}/{number}", subject);
        var first = Seal($"control/{quote:D}/{number}/1", control);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_quote_v1.seals(tenant_id,quote_id,version_no,subject_hash,approval,operation,original)
            VALUES({Tenant},{quote},{number},{FormalQuoteRulesV1.Digest(subject)},{subject.Application},{receipt.OperationId},{body});
            INSERT INTO cp6_quote_v1.controls(tenant_id,quote_id,version_no,revision,status,original)
            VALUES({Tenant},{quote},{number},1,'DRAFT',{first})
            """, ct);
        return control;
    }
}
