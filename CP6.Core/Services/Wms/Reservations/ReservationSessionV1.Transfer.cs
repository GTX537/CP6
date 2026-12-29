using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.RmaFormalStoreV1;
using static CP6.Core.Services.Wms.Reservations.RsvRules;

namespace CP6.Core.Services.Wms.Reservations;

internal sealed partial class ReservationSessionV1
{
    // 整组首登没有可供查回的中间版本。先用已提交原件核齐各成员，再沿普通登记和保护的写法一次追加。
    internal async Task<Guid[]> PrepareTransfer(RsvUseGroup expected, ReturnStockScopeV1 scope, Guid environment)
    {
        OperationsOwnerV1.RequireStockRoot(db, access);
        StockProfileExecutorV1.TrackReservation(db);
        await access.ActionAsync(OperationsOwnerV1.Stock, "rsv-read", ct);
        await access.ActionAsync(OperationsOwnerV1.Stock, "rsv-use-register", ct);
        await access.ActionAsync(OperationsOwnerV1.Stock, "rsv-use-close", ct);
        await db.Database.ExecuteSqlRawAsync("""
            LOCK TABLE cp6_reservation_v1.entries,cp6_reservation_v1.commands,
              cp6_reservation_v1.demand_map,cp6_reservation_v1.outbox IN SHARE ROW EXCLUSIVE MODE
            """, ct);
        var claims = expected.Stage.Claims;
        var identity = claims[0].ExecutionIdentity;
        if (authority is not ReservationAuthorityV1 || await store.Group(identity.Owner, identity.Id, ct) != null ||
            (await store.Decisions(identity.Owner, identity.Id, ct)).Length != 0)
            throw Error("USE_IDENTITY_CONFLICT", 409);
        var members = await CheckStage(expected.Stage);
        RsvUseGroup? group = null;
        foreach (var (input, member) in claims.Zip(members))
        {
            var r = member.Request;
            if (r.Environment != environment || r.Mode != "REAL" || r.Scope != scope) throw Hidden();
            var signed = await ReservationUseGateV1.Admit(db, access, authority, r, input, member.Demand, ct);
            if (signed.Group?.Digest != expected.Digest || signed.Roster == null ||
                group != null && group.Roster != signed.Roster) throw Error("USE_FENCE_CHANGED", 409);
            group = signed.Group;
        }
        await AppendGroup(members[0].Request, claims[0], group!, members);
        var uses = new List<RsvUse>();
        var first = Guid.NewGuid();
        foreach (var (input, member) in claims.Zip(members))
        {
            var r = member.Request;
            var use = await AppendUse(r, input, member.Demand, group!.Roster, Guid.NewGuid());
            await store.Record(new(Guid.NewGuid(), "use", Guid.Empty, Element(input)), r, use.UseId, null, UseView(use, null), ct);
            var verified = await ReservationUseGateV1.Admit(db, access, authority, r, input, use.Demand, ct, "useProtect", use);
            if (verified.Group?.Digest != expected.Digest || verified.Roster != group.Roster)
                throw Error("USE_FENCE_CHANGED", 409);
            await AppendProtection(r, uses.Count == 0 ? first : Guid.NewGuid(), use, group);
            uses.Add(use);
        }
        var batch = new RsvUseBatch(identity, uses.Select(u => new RsvUseRevision(u.UseId, "1")).ToArray());
        await store.Record(new(cmd.Key, "useProtect", Guid.Empty, Element(batch)), members[0].Request, first, null,
            Element(new { state = "EXECUTION_UNKNOWN", groupDigest = expected.Digest,
                uses = uses.Select(u => UseView(u, null, true)) }), ct);
        var ids = uses.Select(u => u.UseId).ToArray();
        access.AtCommit(async t =>
        {
            if (await db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM cp6_reservation_v1.entries
                WHERE tenant_id={db.CurrentTenantId} AND writer_xid=pg_current_xact_id_if_assigned()
                  AND step='unknown' AND action_id=ANY({ids})
                """).SingleAsync(t) != ids.Length) throw Error("USE_GROUP_INCOMPLETE", 409);
        });
        return ids;
    }

    internal async Task CompleteTransfer(StockSourceCanonicalV1 execution, string digest, Guid[] ids,
        FulfilmentRefV1 receipt, ReturnStockReceiptRefV1 stockReceipt)
    {
        OperationsOwnerV1.RequireStockRoot(db, access);
        await access.ActionAsync(OperationsOwnerV1.Stock, "rsv-read", ct);
        await access.ActionAsync(OperationsOwnerV1.Stock, "rsv-use-close", ct);
        var header = await store.Group(execution.Producer, execution.ExecutionKey, ct) ?? throw Hidden();
        var members = await ReservationUseGateV1.Members(store, header, ct);
        if (header.Value<RsvUseGroup>().Digest != digest || !ids.SequenceEqual(members.Select(m => m.Use.UseId)))
            throw Error("USE_GROUP_INCOMPLETE", 409);
        foreach (var (r, use) in members)
        {
            var input = use.Input;
            var fact = new RsvUseFact(input, "EXECUTED", receipt, stockReceipt, true, null, true);
            async Task RequireWritten(CancellationToken t)
            {
                if (!await Terminal(use, fact, t, enlisted: true)) throw Error("USE_OUTCOME_UNKNOWN", 409);
            }
            await RequireWritten(ct);
            var id = Guid.NewGuid();
            await store.Append(r, id, input.ReservationId, input.ClaimId, use.UseId, "outcome", 3, fact, "USE_OUTCOME", ct);
            await store.Record(new(Guid.NewGuid(), "outcome", use.UseId, Element(new
            {
                expectedUseRevision = "2", outcome = fact.State, sourceReceipt = receipt, stockReceipt
            })), r, id, null, UseView(use, fact, true), ct);
            access.AtCommit(RequireWritten);
        }
    }
}
