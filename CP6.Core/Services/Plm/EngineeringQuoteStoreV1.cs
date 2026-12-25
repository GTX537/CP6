using System.Globalization;
using System.Text;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Plm.EngineeringProductValuesV1;

namespace CP6.Core.Services.Plm;

public sealed partial class EngineeringQuoteOwnerV1
{
    // 只供报价在当前事务中复算 I07。旧工程命令及查询继续使用原时钟。
    private sealed class AdmissionClock(DateTimeOffset at) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => at;
    }

    internal async Task<EngineeringQuoteDecisionV1> CheckQuotePartner(CP6Context context, Npgsql.NpgsqlTransaction tx,
        EngineeringQuoteQueryV1 query, CancellationToken ct)
    {
        scope.RequireTransaction();
        var at = await db.Database.SqlQueryRaw<DateTimeOffset>(
            """SELECT pg_catalog.clock_timestamp() AS "Value" """).SingleAsync(ct);
        var reader = new EngineeringQuoteOwnerV1(db, owner, scope, runtime, baselines, sets, new AdmissionClock(at));
        var seen = await reader.QueryForAdmissionAsync(context, tx, query, ct) ?? throw Error("OBJECT_FORBIDDEN", 404);
        return await reader.RecheckForAdmissionAsync(context, tx, query, seen, ct);
    }
}

internal sealed class EngineeringQuoteStoreV1(CP6Context db, ScopeAuthorizationSnapshotV1 scope, string evidenceMode)
{
    private readonly Guid environment = scope.EnvironmentId;
    internal string AuthorityDigest(OperationsAccessV1 access) => EngineeringSourceCheckValuesV1.Digest(
        new { scope, authority = access.EngineeringAuthorityWatermark() });
    internal const string Policy = "PLM.QuotePolicy", Decision = "ENG.QUOTE", Purpose = "QUOTE_READ";
    private const string Journal = "Main.Plm.EngineeringQuote.v1";
    private sealed record Stored(string Schema, Guid TenantId, Guid EnvironmentId, string EvidenceMode, Guid ActorId,
        DateTimeOffset RecordedAt, string Issuer, Guid Id, string Version, string Purpose, string Authority,
        EngineeringQuoteSubmissionV1 Command, EngineeringQuotePolicyV1? Policy, EngineeringQuoteFindingV1? Finding, string Result);
    private sealed record Row(Guid OperationId, Guid ActorId, Guid Id, Guid EnvironmentId, string Issuer,
        string Version, byte[] Input, string InputDigest, byte[] Original, string Digest);

    internal static async Task RequireCommitted(CP6Context context, CancellationToken ct)
    {
        if (await CommittedCut(context, ct) == null) throw Error("ENGINEERING_QUOTE_UNCOMMITTED", 409);
    }

    // 后端尚未上报的计数可跨提交残留。实际 DML 还会持有该关系的 RowExclusiveLock，
    // 释放保存点时由父事务继承，提交才释放。仅有预锁或仅有旧计数均不能证明自写。
    internal static Task<string?> CommittedCut(CP6Context context, CancellationToken ct) =>
        context.Database.SqlQueryRaw<string>("""
            SELECT pg_catalog.pg_current_snapshot()::text AS "Value"
            WHERE pg_catalog.current_setting('track_counts') = 'on'
              AND NOT EXISTS (
                SELECT FROM pg_catalog.pg_locks held
                JOIN pg_catalog.pg_stat_xact_all_tables written ON written.relid=held.relation
                WHERE held.pid=pg_catalog.pg_backend_pid() AND held.granted
                  AND held.locktype='relation' AND held.mode='RowExclusiveLock'
                  AND written.relid <> 'cp6_platform_admin_guard_v1.root'::regclass
                  AND (written.n_tup_ins > 0 OR written.n_tup_upd > 0 OR written.n_tup_del > 0)
              )
            """).SingleOrDefaultAsync(ct);

    internal Task Hold(string issuer, Guid id, CancellationToken ct)
    {
        var identity = $"engineering-quote/{environment:D}/{db.CurrentTenantId:D}/{issuer}/{id:D}";
        return OwnerAdmissionLocksV1.Hold(db, identity, () => db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtextextended({identity}, 0))", ct), ct);
    }

    private IQueryable<Row> Rows() => db.Database.SqlQuery<Row>($"""
        SELECT operation_id AS "OperationId", actor_id AS "ActorId", object_ids[1] AS "Id", object_ids[2] AS "EnvironmentId",
            contract AS "Issuer", audit_json->>'version' AS "Version", input_bytes AS "Input", input_sha256 AS "InputDigest",
            result_bytes AS "Original", audit_json->>'digest' AS "Digest"
        FROM cp6_main_owner_v1.operations
        WHERE tenant_id={db.CurrentTenantId} AND owner={Journal} AND state='COMMITTED'
        """);

    private EngineeringQuoteOriginalV1 Decode(Row row)
    {
        var stored = JsonSerializer.Deserialize<Stored>(row.Original);
        if (stored == null || stored.Schema != Journal || stored.EnvironmentId != row.EnvironmentId
            || stored.TenantId != db.CurrentTenantId || stored.ActorId != row.ActorId || stored.Command.OperationId != row.OperationId
            || stored.Issuer != row.Issuer || stored.Id != row.Id || stored.Version != row.Version || stored.Purpose != Purpose
            || MainOwnerOperationJournalV1.Digest(row.Original) != row.Digest
            || MainOwnerOperationJournalV1.Digest(row.Input) != row.InputDigest
            || !row.Input.AsSpan().SequenceEqual(MainOwnerOperationJournalV1.Encode(stored.Command)))
            throw Error("ENGINEERING_QUOTE_ORIGINAL_UNAVAILABLE", 503);
        if (stored.EnvironmentId != environment || stored.EvidenceMode != evidenceMode) throw Error("OBJECT_FORBIDDEN", 404);
        return View(stored, row.Original);
    }

    private static EngineeringQuoteOriginalV1 View(Stored stored, byte[] bytes) => new(
        new(stored.Issuer, stored.Id, stored.Version, MainOwnerOperationJournalV1.Digest(bytes), Purpose),
        stored.Command.OperationId, stored.ActorId, stored.TenantId, stored.EnvironmentId, stored.EvidenceMode, stored.RecordedAt,
        stored.Command.Previous, stored.Command.Reason, stored.Result == "WITHDRAWN", stored.Policy, stored.Finding,
        stored.Result, Encoding.UTF8.GetString(bytes));

    internal async Task<EngineeringQuoteOriginalV1?> Operation(Guid operation, CancellationToken ct)
    {
        var row = await Rows().SingleOrDefaultAsync(value => value.OperationId == operation, ct);
        return row == null ? null : Decode(row);
    }

    internal async Task<EngineeringQuoteOriginalV1?> Read(string issuer, Guid id, string? version, CancellationToken ct)
    {
        var rows = Rows().Where(row => row.EnvironmentId == environment && row.Issuer == issuer && row.Id == id);
        var found = version == null
            ? await rows.OrderByDescending(row => row.Version.Length).ThenByDescending(row => EF.Functions.Collate(row.Version, "C")).FirstOrDefaultAsync(ct)
            : await rows.SingleOrDefaultAsync(row => row.Version == version, ct);
        return found == null ? null : Decode(found);
    }

    internal async Task<EngineeringQuoteOriginalV1> Exact(EngineeringQuoteRefV1 reference, bool current, CancellationToken ct)
    {
        if (reference is not { Owner: Policy or Decision, Purpose: Purpose } || reference.Id == Guid.Empty
            || !ValidDigest(reference.Digest) || !ValidText(reference.Version, 19)) throw Error("OBJECT_FORBIDDEN", 404);
        var original = await Read(reference.Owner, reference.Id, current ? null : reference.Version, ct);
        if (original == null || original.Reference != reference || current && original.Withdrawn) throw Error("OBJECT_FORBIDDEN", 404);
        return original;
    }

    internal async Task<EngineeringQuoteOriginalV1> Append(OperationsAccessV1 access, EngineeringQuoteSubmissionV1 command,
        string issuer, Guid id, EngineeringQuotePolicyV1? policy, EngineeringQuoteFindingV1? finding,
        string result, DateTimeOffset now, CancellationToken ct)
    {
        var version = command.Previous == null ? 1 : checked(Revision(command.Previous.Version) + 1);
        var stored = new Stored(Journal, db.CurrentTenantId, environment, evidenceMode, access.ActorId, now, issuer, id,
            version.ToString(CultureInfo.InvariantCulture), Purpose, AuthorityDigest(access), command, policy, finding, result);
        var original = View(stored, MainOwnerOperationJournalV1.Encode(stored));
        await new MainOwnerOperationJournalV1(db).Store(Journal, issuer, command.OperationId, access.ActorId,
            MainOwnerOperationJournalV1.Encode(command), stored, [id, environment], new
            {
                version = stored.Version, digest = original.Reference.Digest, result, previous = command.Previous, purpose = Purpose
            }, ct);
        return original;
    }

    internal static bool Matches(EngineeringQuoteOriginalV1 original, EngineeringQuoteSubmissionV1 command) =>
        MainOwnerOperationJournalV1.Encode(JsonSerializer.Deserialize<Stored>(original.OriginalJson)!.Command)
            .AsSpan().SequenceEqual(MainOwnerOperationJournalV1.Encode(command));
}
