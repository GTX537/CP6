using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Wms.StockKernel;

internal sealed record StockControlAdmissionV1(StockActionSourceV1 Source,Guid Subject,Guid Binding,
    Guid Environment,string Mode,FulfilmentRefV1 Grant,string Ceiling,ReturnStockCodeV1 Unit,IReadOnlyDictionary<Guid,ReturnStockDimensionsV1> Pools);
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
    internal static StockPostingSourceCutV1 Cut(CP6Context db,OperationsAccessV1 access,StockControlAdmissionV1 facts,
        StockActionInputV1 request,StockSourceCanonicalV1 locator)
    {
        var cut=StockQuantityActionV1.Bind(db,access,facts.Source,request);
        if (facts.Environment==Guid.Empty || facts.Mode is not ("REAL" or "DEMO")) throw RmaFormalStoreV1.Error("ACTION_DEFINITION_MISMATCH",409);
        cut=cut with { ScopeDigest=RmaFormalStoreV1.Digest(new { facts.Environment,facts.Mode,Target=facts.Source.Action.Scope }) };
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
        if (plan==null || plan.Source.Action.Locator!=definition.Locator || plan.Source.Action.ActionRef!=definition.ActionRef ||
            plan.Environment!=saved.GetProperty("environment").GetGuid() || plan.Mode!=saved.GetProperty("mode").GetString() ||
            plan.Source.Actor!=reader.ActorId || plan.Source.Tenant!=db.CurrentTenantId ||
            !ReferenceEquals(plan.Source.Context,db) || !ReferenceEquals(plan.Source.Transaction,db.Database.CurrentTransaction)) return null;
        var environment=await db.Database.SqlQueryRaw<Guid?>(
            """SELECT environment_id AS "Value" FROM cp6_scope_authorization_v1.environment WHERE singleton""").SingleOrDefaultAsync(ct);
        if (environment!=plan.Environment) return null;
        async Task Check(CancellationToken token)
        {
            var pools=receipt.Pools.Select(p=>p.PoolId).ToArray();
            var located=from pool in reader.InventoryStocks()
                        join location in reader.TransferLocations() on new {pool.WarehouseCd,pool.LocationCd}
                            equals new {location.WarehouseCd,location.LocationCd}
                        where pools.Contains(pool.Id) select pool.Id;
            if (pools.Length!=await located.Distinct().CountAsync(token) ||
                receipt.Movements.Length!=await reader.InventoryTransactions().CountAsync(t=>receipt.Movements.Contains(t.Id),token) ||
                !await provider.CanReadAsync(db,reader,receipt,token)) throw StockBirthDisclosureV1.Hidden();
        }
        await Check(ct); reader.AtCommit(Check);
        return receipt;
    }

    internal static Task<long> CurrentRevision(CP6Context db,Guid subject,CancellationToken ct)=>db.Database.SqlQuery<long>($"""
        SELECT (SELECT count(*) FROM cp6_stock_posting_v1.action_results WHERE tenant_id={db.CurrentTenantId} AND subject_id={subject})+
          (SELECT count(DISTINCT (terminal_owner,terminal_id)) FROM cp6_stock_posting_v1.claim_spends
            WHERE tenant_id={db.CurrentTenantId} AND claim_id={subject}) AS "Value"
        """).SingleAsync(ct);

    internal static Task<byte[]?> Last(CP6Context db,Guid subject,CancellationToken ct)=>db.Database.SqlQuery<byte[]>($"""
        SELECT body AS "Value" FROM cp6_stock_posting_v1.action_results WHERE tenant_id={db.CurrentTenantId}
        AND subject_id={subject} ORDER BY revision DESC LIMIT 1
        """).SingleOrDefaultAsync(ct);

    internal static async Task<(List<StockControlChangeV1> Changes,decimal Unbacked)> Changes(CP6Context db,
        StockControlAdmissionV1 facts,StockActionInputV1 request,StockControlReceiptV1? prior,long revision,CancellationToken ct)
    {
        var kind=request.WriteKind; var input=request.Input;
        var create=kind is "CLAIM_CREATE" or "HOLD_PLACE";
        if (create!=(prior==null)) throw RmaFormalStoreV1.Error("STOCK_ACTION_VERSION_CONFLICT",409);
        if (prior!=null && (input.GetProperty(kind=="HOLD_RELEASE" ? "expectedRevision" : "expectedClaimRevision").GetString()!=
            revision.ToString(System.Globalization.CultureInfo.InvariantCulture) ||
            kind.StartsWith("HOLD",StringComparison.Ordinal)!=prior.Kind.StartsWith("HOLD",StringComparison.Ordinal)))
            throw RmaFormalStoreV1.Error("STOCK_ACTION_VERSION_CONFLICT",409);
        var unbacked=prior==null ? 0 : StockRmaPostingV1.Number(prior.Unbacked);
        var changes=new List<StockControlChangeV1>();
        async Task Select(string field,bool adding)
        {
            foreach(var span in input.GetProperty(field).Deserialize<ReturnStockSpanV1[]>(RmaFormalStoreV1.Json)!)
            {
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
                            if (slice.Current.Length!=0) throw RmaFormalStoreV1.Error("STOCK_RANGE_UNAVAILABLE",409);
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
