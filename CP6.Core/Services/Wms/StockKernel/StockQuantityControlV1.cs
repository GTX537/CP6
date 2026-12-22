using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Persistence.Tenancy;
using CP6.Core.Services.Integration;
using CP6.Entity.DomainModels.Wms;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Wms.StockKernel;

internal sealed record StockReleaseProtectionV1(Guid Subject, long Revision, FulfilmentRefV1 Decision,
    bool Complete, StockSourceCanonicalV1[] Unresolved);
internal sealed record StockControlAdmissionV1(StockActionSourceV1 Source,Guid Subject,Guid Binding,
    Guid Environment,string Mode,FulfilmentRefV1 Grant,string Ceiling,ReturnStockCodeV1 Unit,
    IReadOnlyDictionary<Guid,ReturnStockDimensionsV1> Pools, StockReleaseProtectionV1? ReleaseProtection = null,
    Guid OriginalCommand = default, StockReservationPoolV1? ReservationPool = null);
internal sealed record StockControlReceiptV1(Guid Operation,Guid Command,Guid Subject,long Revision,string Kind,string Unbacked,
    Guid[] Movements,ReturnStockPoolVersionV1[] Pools,StockControlChangeV1[] Changes,FulfilmentRefV1 Authority,string EffectDigest);
internal interface IStockControlSourceV1
{
    Task<StockControlAdmissionV1?> ReadAsync(CP6Context db,OperationsAccessV1 actor,StockSourceCanonicalV1 locator,bool forUpdate,CancellationToken ct);
    Task<bool> CanReadAsync(CP6Context db,OperationsAccessV1 reader,StockControlReceiptV1 original,CancellationToken ct);
    Task RequireFinalAsync(CP6Context db,OperationsAccessV1 current,StockControlAdmissionV1 admitted,StockControlReceiptV1 result,CancellationToken ct);
}

internal static class StockQuantityControlV1
{
    private sealed record RootPool(Guid Root, Guid Pool);

    internal static StockPostingSourceCutV1 Cut(CP6Context db,OperationsAccessV1 access,StockControlAdmissionV1 facts,
        StockActionInputV1 request,StockSourceCanonicalV1 locator)
    {
        var cut=StockQuantityActionV1.Bind(db,access,facts.Source,request);
        if (facts.ReservationPool!=null && locator.Producer!="WMS-RSV")
            throw RmaFormalStoreV1.Error("STOCK_POOL_DIMENSION_UNPROVEN",409);
        if (facts.Environment==Guid.Empty || facts.Mode is not ("REAL" or "DEMO")) throw RmaFormalStoreV1.Error("ACTION_DEFINITION_MISMATCH",409);
        cut=cut with { ScopeDigest=RmaFormalStoreV1.Digest(new { facts.Environment,facts.Mode,Target=facts.Source.Action.Scope }),
            ControlIds=[facts.Subject] };
        if (facts.Subject==Guid.Empty || facts.Binding==Guid.Empty || cut.Canonical!=locator ||
            request.TargetId!=null && request.TargetId!=facts.Subject) throw RmaFormalStoreV1.Error("ACTION_DEFINITION_MISMATCH",409);
        if (request.WriteKind!="CLAIM_CREATE") return cut;
        var body=request.Input;
        if (body.GetProperty("sourceGrantRef").Deserialize<FulfilmentRefV1>(RmaFormalStoreV1.Json)!=facts.Grant ||
            body.GetProperty("baseUomRef").Deserialize<ReturnStockCodeV1>(RmaFormalStoreV1.Json)!=facts.Unit)
            throw RmaFormalStoreV1.Error("SOURCE_BINDING_MISMATCH",409);
        return cut with { Debits=[new(new(locator.Producer,locator.ExecutionKey,"CLAIM_CREATE"),facts.Grant,
            facts.Unit,facts.Ceiling,body.GetProperty("grantedQuantity").GetString()!)] };
    }

    internal static async Task<StockControlReceiptV1?> Read(CP6Context db,OperationsAccessV1 reader,IStockControlSourceV1 provider,
        StockPostingOriginalV1 original,CancellationToken ct)
    {
        var bytes=await db.Database.SqlQuery<byte[]>($"""
            SELECT body AS "Value" FROM cp6_stock_posting_v1.action_results WHERE tenant_id={db.CurrentTenantId}
            AND terminal_owner={original.Owner} AND terminal_id={original.Id}
            """).SingleOrDefaultAsync(ct);
        if (bytes==null) return null;
        var receipt=JsonSerializer.Deserialize<StockControlReceiptV1>(bytes,RmaFormalStoreV1.Json)!;
        if (RmaFormalStoreV1.Digest(receipt)!=original.Digest || !await provider.CanReadAsync(db,reader,receipt,ct)) return null;
        var binding=await db.Database.SqlQuery<byte[]>($"""
            SELECT original_intent AS "Value" FROM cp6_stock_posting_v1.action_results
            WHERE tenant_id={db.CurrentTenantId} AND terminal_owner={original.Owner} AND terminal_id={original.Id}
            """).SingleAsync(ct);
        using var document=JsonDocument.Parse(binding);
        var saved=document.RootElement;
        var definition=saved.GetProperty("definition").Deserialize<StockActionDefinitionV1>(RmaFormalStoreV1.Json)!;
        var plan=await provider.ReadAsync(db,reader,definition.Locator,false,ct);
        if (saved.TryGetProperty("reservationPool",out var pool) && pool.ValueKind!=JsonValueKind.Null &&
            (plan?.ReservationPool is null || RmaFormalStoreV1.Digest(plan.ReservationPool)!=
             RmaFormalStoreV1.Digest(pool.Deserialize<StockReservationPoolV1>(RmaFormalStoreV1.Json)))) return null;
        if (plan==null || plan.Subject!=receipt.Subject || plan.Source.Action.Locator!=definition.Locator || plan.Source.Action.ActionRef!=definition.ActionRef ||
            plan.Environment!=saved.GetProperty("environment").GetGuid() || plan.Mode!=saved.GetProperty("mode").GetString() ||
            plan.Source.Actor!=reader.ActorId || plan.Source.Tenant!=db.CurrentTenantId ||
            !ReferenceEquals(plan.Source.Context,db) || !ReferenceEquals(plan.Source.Transaction,db.Database.CurrentTransaction)) return null;
        var environment=await db.Database.SqlQueryRaw<Guid?>(
            """SELECT environment_id AS "Value" FROM cp6_scope_authorization_v1.environment WHERE singleton""").SingleOrDefaultAsync(ct);
        if (environment!=plan.Environment) return null;
        async Task Check(CancellationToken token)
        {
            await RequireReadablePools(reader,receipt.Pools.Select(p=>p.PoolId).ToArray(),token);
            if (receipt.Movements.Length!=await reader.InventoryTransactions().CountAsync(t=>receipt.Movements.Contains(t.Id),token) ||
                !await provider.CanReadAsync(db,reader,receipt,token)) throw StockBirthDisclosureV1.Hidden();
        }
        await Check(ct); reader.AtCommit(Check);
        return receipt;
    }

    internal static async Task RequireReadablePools(OperationsAccessV1 reader, Guid[] pools, CancellationToken ct)
    {
        var located = from pool in reader.InventoryStocks()
                      join location in reader.TransferLocations() on new { pool.WarehouseCd, pool.LocationCd }
                        equals new { location.WarehouseCd, location.LocationCd }
                      where pools.Contains(pool.Id)
                      select pool.Id;
        if (pools.Length != await located.Distinct().CountAsync(ct))
            throw StockBirthDisclosureV1.Hidden();
    }

    internal static async Task RequirePurchaseQualityForNewUse(CP6Context db, Guid[] roots, StockCommittedCutV1 cut,
        CancellationToken ct)
    {
        if (roots.Length > 0 && await PendingPurchaseRoots(db, cut).AnyAsync(root => roots.Contains(root), ct))
            throw RmaFormalStoreV1.Error("STOCK_QUALITY_NOT_RELEASED", 422);
    }

    internal static IQueryable<Guid> PendingPurchasePools(CP6Context db, StockCommittedCutV1 cut)
    {
        var snapshot = cut.For(db);
        var pendingRoots = PendingPurchaseRoots(db, cut);
        // 从已提交的根分录计算当前所在库存行。旧库存没有这类采购根，沿用既有可用规则。
        var positions = db.Database.SqlQuery<RootPool>($"""
            SELECT r.root_id AS "Root",w.pool_id AS "Pool"
            FROM cp6_stock_posting_v1.root_legs r
            JOIN cp6_stock_posting_v1.legs l USING(tenant_id,terminal_owner,terminal_id,line_key,ordinal)
            JOIN cp6_stock_posting_v1.pool_writes w ON (w.tenant_id,w.movement_id)=(l.tenant_id,l.movement_id)
            JOIN cp6_stock_posting_v1.executions e
              ON (e.tenant_id,e.terminal_owner,e.terminal_id)=(r.tenant_id,r.terminal_owner,r.terminal_id)
            WHERE r.tenant_id={db.CurrentTenantId}
              AND e.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
              AND pg_visible_in_snapshot(e.writer_xid,{snapshot}::pg_snapshot)
            GROUP BY r.root_id,w.pool_id
            HAVING sum(CASE WHEN r.ordinal=0 THEN r.range_from-r.range_to ELSE r.range_to-r.range_from END)>0
            """);
        return positions.Where(position => pendingRoots.Contains(position.Root)).Select(position => position.Pool);
    }

    internal static async Task RequirePurchaseQualityForPoolUse(CP6Context db, IQueryable<Stock> stocks,
        CancellationToken ct)
    {
        var cut = await StockCommittedCutV1.Capture(db, ct);
        bool hasPending;
        if (db is StockMovementWriteContextV1)
            hasPending = await HasPendingPurchasePoolsForTenantWriter(db, stocks, cut, ct);
        else
        {
            var pending = PendingPurchasePools(db, cut);
            hasPending = await stocks.AnyAsync(stock => pending.Contains(stock.Id), ct);
        }
        if (hasPending)
            throw RmaFormalStoreV1.Error("STOCK_QUALITY_NOT_RELEASED", 422);
    }

    private static async Task<bool> HasPendingPurchasePoolsForTenantWriter(CP6Context db, IQueryable<Stock> stocks,
        StockCommittedCutV1 cut, CancellationToken ct)
    {
        // 先按当前写者的租户策略和调用方的库存条件取候选行，再请求一位待检判断。
        var pools = await stocks.Select(stock => stock.Id).ToArrayAsync(ct);
        return pools.Length > 0 && await db.Database.SqlQuery<bool>($"""
            SELECT cp6_stock_move_v1.has_pending_purchase_pool(
                {db.CurrentTenantId}, {pools}, {cut.For(db)}::pg_snapshot) AS "Value"
            """).SingleAsync(ct);
    }

    internal static IQueryable<Guid> PendingPurchaseRoots(CP6Context db, StockCommittedCutV1 cut) =>
        db.Database.SqlQuery<Guid>($"""
            SELECT l.root_id AS "Value" FROM cp6_stock_posting_v1.root_legs l
            JOIN cp6_stock_posting_v1.results r
              ON (r.tenant_id,r.owner,r.terminal_id)=(l.tenant_id,l.terminal_owner,l.terminal_id)
            JOIN cp6_stock_posting_v1.executions e
              ON (e.tenant_id,e.terminal_owner,e.terminal_id)=(l.tenant_id,l.terminal_owner,l.terminal_id)
            CROSS JOIN LATERAL (SELECT convert_from(r.original_intent,'UTF8')::jsonb AS original) input
            CROSS JOIN LATERAL jsonb_array_elements(input.original->'lines') AS admitted(line)
            WHERE l.tenant_id={db.CurrentTenantId} AND l.ordinal=1
              AND e.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
              AND pg_visible_in_snapshot(e.writer_xid,{cut.For(db)}::pg_snapshot)
              AND input.original->'manifest'->>'postingKind'='RECEIPT'
              AND input.original->'manifest'->'parent'->>'producer'='PUR_GR'
              AND admitted.line->>'lineKey'=l.line_key AND admitted.line->>'qualityState'='PENDING'
            """);

    internal static Task<long> CurrentRevision(CP6Context db, Guid subject, CancellationToken ct, StockCommittedCutV1? cut = null)
    {
        var snapshot = cut?.For(db);
        return db.Database.SqlQuery<long>($"""
            SELECT
              (SELECT count(*) FROM cp6_stock_posting_v1.action_results a
                JOIN cp6_stock_posting_v1.executions e USING(tenant_id,terminal_owner,terminal_id)
                WHERE a.tenant_id={db.CurrentTenantId} AND a.subject_id={subject}
                  AND e.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
                  AND pg_visible_in_snapshot(e.writer_xid,coalesce({snapshot}::pg_snapshot,pg_current_snapshot())))+
              (SELECT count(DISTINCT (s.terminal_owner,s.terminal_id)) FROM cp6_stock_posting_v1.claim_spends s
                JOIN cp6_stock_posting_v1.executions e USING(tenant_id,terminal_owner,terminal_id)
                WHERE s.tenant_id={db.CurrentTenantId} AND s.claim_id={subject}
                  AND e.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
                  AND pg_visible_in_snapshot(e.writer_xid,coalesce({snapshot}::pg_snapshot,pg_current_snapshot()))) AS "Value"
            """).SingleAsync(ct);
    }

    internal static Task<byte[]?> Last(CP6Context db, Guid subject, StockCommittedCutV1 cut, CancellationToken ct)
        => db.Database.SqlQuery<byte[]>($"""
            SELECT a.body AS "Value" FROM cp6_stock_posting_v1.action_results a
            JOIN cp6_stock_posting_v1.executions e USING(tenant_id,terminal_owner,terminal_id)
            WHERE a.tenant_id={db.CurrentTenantId} AND a.subject_id={subject}
              AND e.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
              AND pg_visible_in_snapshot(e.writer_xid,{cut.For(db)}::pg_snapshot)
            ORDER BY a.revision DESC LIMIT 1
            """).SingleOrDefaultAsync(ct);

    internal static Task<bool> HasStagedAction(CP6Context db, Guid subject, CancellationToken ct)
        => db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT 1 FROM cp6_stock_posting_v1.action_results a
              JOIN cp6_stock_posting_v1.executions e USING(tenant_id,terminal_owner,terminal_id)
              WHERE a.tenant_id={db.CurrentTenantId} AND a.subject_id={subject}
                AND e.writer_xid=pg_current_xact_id_if_assigned()
              UNION ALL SELECT 1 FROM cp6_stock_posting_v1.claim_spends s
              JOIN cp6_stock_posting_v1.executions e USING(tenant_id,terminal_owner,terminal_id)
              WHERE s.tenant_id={db.CurrentTenantId} AND s.claim_id={subject}
                AND e.writer_xid=pg_current_xact_id_if_assigned()) AS "Value"
            """).SingleAsync(ct);

    internal static async Task<(List<StockControlChangeV1> Changes,decimal Unbacked)> Changes(CP6Context db,
        StockControlAdmissionV1 facts,StockActionInputV1 request,StockControlReceiptV1? prior,long revision,
        StockCommittedCutV1 committed,CancellationToken ct)
    {
        var kind=request.WriteKind; var input=request.Input;
        var create=kind is "CLAIM_CREATE" or "HOLD_PLACE";
        if (create!=(prior==null)) throw RmaFormalStoreV1.Error("STOCK_ACTION_VERSION_CONFLICT",409);
        if (prior!=null && (input.GetProperty(kind=="HOLD_RELEASE" ? "expectedRevision" : "expectedClaimRevision").GetString()!=
            revision.ToString(System.Globalization.CultureInfo.InvariantCulture) ||
            kind.StartsWith("HOLD",StringComparison.Ordinal)!=prior.Kind.StartsWith("HOLD",StringComparison.Ordinal)))
            throw RmaFormalStoreV1.Error("STOCK_ACTION_VERSION_CONFLICT",409);
        if (kind is "CLAIM_RELEASE" or "CLAIM_REBIND" or "HOLD_RELEASE")
        {
            // 只有来源 Owner 在同一事务证明该准确动作已覆盖全部潜在执行，才能撤掉原占用。
            var protection = facts.ReleaseProtection;
            if (protection is not { Complete: true, Unresolved.Length: 0 } || protection.Subject != facts.Subject ||
                protection.Revision != revision || protection.Decision != facts.Source.Action.ActionRef)
                throw RmaFormalStoreV1.Error("STOCK_RELEASE_EXECUTION_UNKNOWN", 422);
        }
        var unbacked=prior==null ? 0 : StockRmaPostingV1.Number(prior.Unbacked);
        var changes=new List<StockControlChangeV1>();

        bool ReplacedByThisAction(Guid root, StockControlSliceV1 slice)
        {
            if (kind!="CLAIM_REBIND" || slice.Current.Length!=1) return false;
            var binding=slice.Current[0];
            if (binding.State!="RESERVED" || binding.Subject!=facts.Subject) return false;
            var removed=changes.Where(c=>c.Change==-1 && c.Control==binding && c.Span.RootId==root)
                .Select(c=>new RmaRangeSetV1.Segment(StockRmaPostingV1.Number(c.Span.From),StockRmaPostingV1.Number(c.Span.To)));
            return RmaRangeSetV1.Subset([new(slice.Start,slice.End)],removed);
        }

        async Task Select(string field,bool adding)
        {
            foreach(var span in input.GetProperty(field).Deserialize<ReturnStockSpanV1[]>(RmaFormalStoreV1.Json)!)
            {
                if (adding && kind!="HOLD_PLACE" || kind is "CLAIM_PICK" or "CLAIM_ALLOCATE")
                {
                    var effective = await StockControlRangesV1.Read(db,span,ct,committed);
                    if (effective.Any(e=>e.Current.Any(c=>c.State=="HOLD")))
                        throw RmaFormalStoreV1.Error("STOCK_RANGE_RESTRICTED",422);
                    if (adding && effective.Any(e=>e.Current.Length!=0 && !ReplacedByThisAction(span.RootId,e)))
                        throw RmaFormalStoreV1.Error("STOCK_RANGE_UNAVAILABLE",409);
                }
                foreach(var slice in await StockControlRangesV1.Read(db,span,ct))
                {
                    var exact=new ReturnStockSpanV1(span.RootId,RmaRangeSetV1.Text(slice.Start),RmaRangeSetV1.Text(slice.End));
                    if (adding)
                    {
                        if (kind=="HOLD_PLACE")
                        {
                            if (slice.Current.Any(c=>c.Subject==facts.Subject)) throw RmaFormalStoreV1.Error("STOCK_RANGE_ALREADY_HELD",409);
                            changes.Add(new(new(facts.Subject,facts.Binding,"HOLD"),exact,1));
                        }
                        else
                        {
                            if (slice.Current.Length!=0 && !ReplacedByThisAction(span.RootId,slice))
                                throw RmaFormalStoreV1.Error("STOCK_RANGE_UNAVAILABLE",409);
                            changes.Add(new(new(facts.Subject,facts.Binding,"RESERVED"),exact,1));
                        }
                        continue;
                    }
                    var own=slice.Current.SingleOrDefault(c=>c.Subject==facts.Subject);
                    if (own==null || kind=="HOLD_RELEASE" && own.State!="HOLD" ||
                        kind is "CLAIM_ALLOCATE" or "CLAIM_REBIND" && own.State!="RESERVED" ||
                        kind=="CLAIM_PICK" && own.State!="ALLOCATED")
                        throw RmaFormalStoreV1.Error("STOCK_CLAIM_BINDING_MISMATCH",409);
                    if (kind=="CLAIM_PICK" && own.Binding!=input.GetProperty("allocationId").GetGuid())
                        throw RmaFormalStoreV1.Error("STOCK_CLAIM_BINDING_MISMATCH",409);
                    if (kind is "CLAIM_PICK" or "CLAIM_ALLOCATE" && slice.Current.Any(c=>c.State=="HOLD"))
                        throw RmaFormalStoreV1.Error("STOCK_RANGE_RESTRICTED",422);
                    changes.Add(new(own,exact,-1));
                    if (kind=="CLAIM_ALLOCATE") changes.Add(new(new(facts.Subject,facts.Binding,"ALLOCATED"),exact,1));
                    if (kind=="CLAIM_PICK") changes.Add(new(new(facts.Subject,own.Binding,"PICKED"),exact,1));
                }
            }
        }
        if (kind=="CLAIM_CREATE")
        {
            await Select("backing",true);
            unbacked=StockRmaPostingV1.Number(input.GetProperty("grantedQuantity").GetString()!)-changes.Sum(c=>
                StockRmaPostingV1.Number(c.Span.To)-StockRmaPostingV1.Number(c.Span.From));
        }
        else if (kind=="CLAIM_REBIND")
        {
            await Select("oldSpans",false);
            await Select("newSpans",true);
        }
        else
        {
            await Select("spans",kind is "CLAIM_BACKING" or "HOLD_PLACE");
            if (kind=="CLAIM_BACKING" || kind=="CLAIM_RELEASE" && changes.Count==0)
                unbacked-=StockRmaPostingV1.Number(input.GetProperty("quantity").GetString()!);
        }
        if (unbacked<0) throw RmaFormalStoreV1.Error("STOCK_CLAIM_UNBACKED_EXHAUSTED",409);
        return (changes,unbacked);
    }
}
