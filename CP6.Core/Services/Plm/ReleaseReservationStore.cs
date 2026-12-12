using System.Globalization;
using System.Text;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Plm;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Plm.ReleaseUsePolicy;

namespace CP6.Core.Services.Plm;

internal sealed class ReleaseReservationStore(CP6Context db, ScopeAuthorizationFenceV1 fence)
{
    private const string BindJournal = "Main.Plm.ReleaseReservation.Bind.v1";
    internal const string ReserveJournal = "Main.Plm.ReleaseReservation.v1";
    private MainOwnerOperationJournalV1 Journal => new(db);

    internal async Task<ReleaseReservationBinding?> Binding(ExecutionIntentOriginal original, CancellationToken ct,
        bool committedOnly = false)
    {
        var row = committedOnly
            ? await Journal.ReadCommitted(BindJournal, original.Identity.ReservedRoot, ct)
            : await Journal.Read(BindJournal, original.Identity.ReservedRoot, ct);
        if (row == null) return null;
        if (row.Contract != BindJournal || row.State != "COMMITTED" || row.Actor != original.ActorId
            || row.Input == null || !MainOwnerOperationJournalV1.Matches(row, row.Input)
            || !row.Objects.SequenceEqual([original.Identity.ReservedRoot])
            || JsonSerializer.Deserialize<ExecutionIntentIdentity>(row.Result) != original.Identity)
            throw Fail("REL_RESERVATION_ORIGINAL_UNAVAILABLE", 503);
        return new(row.Digest!, Encoding.UTF8.GetString(row.Input));
    }

    internal Task Bind(ExecutionIntentOriginal original, ReleaseReservationCommand command, byte[] input, string authorityVersion, CancellationToken ct) =>
        Journal.Store(BindJournal, BindJournal, original.Identity.ReservedRoot, original.ActorId, input, original.Identity, [original.Identity.ReservedRoot],
            new { command.Authorization, command.MeterOwner, ReadScopeVersion = authorityVersion }, ct);

    private sealed record StoredShare(Guid Authorization, string Basis, decimal Granted);

    private static string Basis(ReleaseUseMeter limit) =>
        MainOwnerOperationJournalV1.Digest(MainOwnerOperationJournalV1.Encode(limit with { Maximum = "" }));

    internal async Task<ReleaseReservationReceipt> Receipt(MainOwnerOperationJournalV1.Original row, ExecutionIntentOriginal intent,
        CancellationToken ct)
    {
        var r = JsonSerializer.Deserialize<ReleaseReservationReceipt>(row.Result);
        if (r == null || row.Contract != ReserveJournal || row.State != "COMMITTED" || row.Actor != intent.ActorId
            || r.ReservedRoot != intent.Identity.ReservedRoot || r.ExecutionRequestKey != intent.Identity.ExecutionRequestKey
            || r.ExecutionDigest != intent.Identity.RequestDigest || row.Input == null || r.Reference.InputDigest != row.Digest
            || !MainOwnerOperationJournalV1.Matches(row, row.Input) || !row.Objects.SequenceEqual([r.Reference.Id, r.ReservedRoot]))
            throw Fail("REL_RESERVATION_ORIGINAL_UNAVAILABLE", 503);
        var stored = await db.Database.SqlQuery<StoredShare>($"""
            SELECT authorization_id AS "Authorization", basis_digest AS "Basis", granted AS "Granted"
            FROM cp6_main_owner_v1.release_reservation_shares WHERE environment_id={fence.EnvironmentId}
              AND tenant_id={db.CurrentTenantId} AND reserved_root={r.ReservedRoot}
            """).ToDictionaryAsync(s => s.Basis, ct);
        if (stored.Count != r.Shares.Length || r.Shares.Any(s => !stored.TryGetValue(Basis(s.Limit), out var actual)
            || actual.Authorization != r.Authorization.Id || actual.Granted != decimal.Parse(s.Granted, CultureInfo.InvariantCulture)))
            throw Fail("REL_RESERVATION_ORIGINAL_UNAVAILABLE", 503);
        return r;
    }

    private async Task AppendShares(Guid authorization, Guid root, ReleaseReservationShare[] shares, CancellationToken ct)
    {
        foreach (var share in shares)
        {
            var basis = Basis(share.Limit);
            var granted = decimal.Parse(share.Granted, CultureInfo.InvariantCulture);
            var ceiling = Quantity(share.Limit);
            // PostgreSQL numeric 保持完整精度，第二项不足时连同先前份额和日志一起回滚。
            var available = await db.Database.SqlQuery<bool>($"""
                SELECT COALESCE(sum(granted),0) + {granted} <= {ceiling} AS "Value"
                FROM cp6_main_owner_v1.release_reservation_shares
                WHERE environment_id={fence.EnvironmentId} AND tenant_id={db.CurrentTenantId}
                  AND authorization_id={authorization} AND basis_digest={basis}
                """).SingleAsync(ct);
            if (!available) throw Fail("REL_RESERVATION_LIMIT_EXCEEDED", 409);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_main_owner_v1.release_reservation_shares
                  (environment_id, tenant_id, reserved_root, authorization_id, basis_digest, granted)
                VALUES ({fence.EnvironmentId},{db.CurrentTenantId},{root},{authorization},{basis},{granted})
                """, ct);
        }
    }

    // 消费已经核准的两个 Owner 原件；日志、份额和额度检查归调用方的实际根事务。
    internal async Task<ReleaseReservationReceipt> Create(ScopeAuthorizationLeaseV1 lease, ExecutionIntentOriginal original,
        ReleaseUseView use, ReleaseReservationCommand c, byte[] bytes, string authorityVersion, CancellationToken ct)
    {
        await fence.ValidateAsync(lease, ct);
        var signed = use.Snapshot!;
        var shares = ReleaseReservationContract.Shares(original, use, c);
        var root = original.Identity.ReservedRoot;
        var digest = MainOwnerOperationJournalV1.Digest(bytes);
        var binding = await Binding(original, ct) ?? throw Fail("REL_RESERVATION_BINDING_REQUIRED", 409);
        if (binding.InputDigest != digest || !bytes.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(binding.Body)))
            throw Fail("ORIGINAL_OPERATION_INPUT_CONFLICT", 409);
        var result = new ReleaseReservationReceipt(new(Guid.NewGuid(), 1, digest), c.Intent.ExecutionRequestKey, root, c.Intent.RequestDigest,
            c.Authorization, c.MeterOwner, signed.PolicyOperation!.Value, signed.DispatchId, signed.Scope.Baseline,
            signed.Scope.ManifestDigest, signed.Configuration, signed.Scope.Site, signed.Scope.Purpose,
            signed.Technical!, original.Request.ScopeFrom, original.Request.ScopeTo, shares);
        await Journal.Store(ReserveJournal, ReserveJournal, root, original.ActorId, bytes, result, [result.Reference.Id, root],
            new { c.Intent, c.Authorization, c.MeterOwner, signed.PolicyOperation, ReadScopeVersion = authorityVersion }, ct);
        await AppendShares(c.Authorization.Id, root, shares, ct);
        return result;
    }
}
