using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.Replenish.ReplenishPlanningValuesV1;
using Store = CP6.Core.Services.Wms.Replenish.ReplenishPlanningStoreV1;

namespace CP6.Core.Services.Wms.Replenish;

public sealed partial class ReplenishPlanningOwnerV1
{
    private Task<bool> Formal(CancellationToken ct) => Persistence.Documents().AnyAsync(d => d.Kind=="rule-basis",ct);

    private async Task<T> PlanningRead<T>(Func<Task<T>> read, CancellationToken ct)
    {
        try { return await read(); }
        catch (OrderPriceCorrectionException e) when (Invisible(e))
        {
            if (await Formal(ct)) throw Hidden();
            throw;
        }
        catch (ScopeAuthorizationExceptionV1 e) when (e.Message is "SCOPE_MAPPING_DISABLED" or "SCOPE_MAPPING_REQUIRED")
        {
            if (await Formal(ct)) throw Hidden();
            throw;
        }
    }

    private static async Task<RepObservationV1> OriginalObservation(Store store, Store.Document doc, CancellationToken ct)
    {
        RepRefV1? cut = doc.Kind switch
        {
            "cut" => Store.Decode<RepCutV1>(doc.Body).Ref,
            "suggestion" => Store.Decode<RepSuggestionV1>(doc.Body).CutRef,
            "plan" => Store.Decode<RepPlanV1>(doc.Body).CutRef,
            "intent" => Store.Decode<RepIntentV1>(doc.Body).CutRef,
            "batch" => Store.Decode<RepPlanV1>((await store.Read(Id(Store.Decode<RepBatchV1>(doc.Body).Items[0].AllocationPlanRef),"plan",ct)).Body).CutRef,
            _ => null
        };
        if (cut == null) return await store.Observation(doc.ScopeKey,ct);
        var original = Store.Decode<RepCutV1>((await store.Read(Id(cut),"cut",ct)).Body);
        if (original.Ref != cut) throw Hidden();
        return await store.ObservationAt(doc.ScopeKey,original.UpstreamCutRef,ct);
    }

    private static Guid DemandId(Guid order) => Guid.ParseExact(Hash(new { kind="source-demand",order })[..32],"N");

    private static RepSourceDemandV1 Demand(RepPlanV1 plan, RepSplitV1 split, RepIntentV1 intent,
        RepRefV1 order, RepRowV1 row)
    {
        var id = DemandId(Id(order));
        var reference = Ref("source-demand",id,new { order,plan.Ref,plan.CutRef,intentRef=intent.Ref,split,row.RuleRef });
        return new(reference,order,plan.Ref,intent.Ref,plan.CutRef,row.RuleRef,split.SplitKey,plan.DemandSlotKey,
            split.SourceLocationRef,row.TargetLocationRef,row.ProductRef,row.TechnicalRef,row.OwnerRef,
            split.Quantity,split.Source.Spans,"REGISTERED_COUNTED",false);
    }

    // 给 Transfer 的当前读本。登记只冻结一份来源需求，不能据此认定已派发或已移动。
    public Task<RepSourceDemandV1> SourceDemandAsync(Guid id, CancellationToken ct=default) =>
        Opaque(() => Authority.ExecuteAsync(OperationsOwnerV1.Replenish,"query",false,async (access,t) =>
        {
            await Lease(access,t);
            var store = Persistence;
            await store.Fence(false,t);
            if (!await access.ReplenishPlanningLocations().AnyAsync(t)) throw Hidden();
            var doc = await store.CurrentOrder(id,t);
            await Visible(access,store,doc,t);
            var saved = Store.Decode<RepSourceDemandV1>((await store.Read(DemandId(id),"source-demand",t)).Body);
            var order = Store.Decode<RepOrderV1>(doc.Body);
            var intent = Store.Decode<RepIntentV1>((await store.Read(Id(saved.IntentRef),"intent",t)).Body);
            var plan = Store.Decode<RepPlanV1>((await store.Read(Id(saved.PlanRef),"plan",t)).Body);
            var suggestion = Store.Decode<RepSuggestionV1>((await store.Read(Id(plan.SuggestionRef),"suggestion",t)).Body);
            var row = suggestion.Rows.Single(r => r.AllocationPlanRef == plan.Ref);
            var split = plan.Splits.Single(s => s.SplitKey == saved.SplitKey);
            var current = await store.Observation(doc.ScopeKey,t);
            await Visible(access,current,doc.CreatorId,doc.DepartmentId,t,current:true);
            await DiscloseBasis(access,store,current,t,current:true);
            var rule = Rule(current,order.Input);
            if (current.DataKind != "OBSERVED" || order.Input.Source.StockObservationRef != current.CutRef ||
                rule.Ref != row.RuleRef || order.Lifecycle != "REGISTERED" || order.Knowledge != "KNOWN" ||
                order.Ref != saved.OrderRef || order.SelectionRef != plan.Ref || order.Planned != split.Quantity ||
                order.CurrentCutRef != plan.CutRef || order.ExecutionLink != null || intent.AllocationPlanRef != plan.Ref ||
                !intent.Splits.Any(s => s.SplitKey == split.SplitKey && s.OrderRef == order.Ref && s.Planned == order.Planned) ||
                Hash(Demand(plan,split,intent,order.Ref,row)) != Hash(saved)) throw Error("REP_DEMAND_CHANGED",409);
            await CheckSource(store,current,rule,order.Input,[],true,t);
            return saved;
        },ct));
}
