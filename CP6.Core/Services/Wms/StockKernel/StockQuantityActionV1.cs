using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore.Storage;

namespace CP6.Core.Services.Wms.StockKernel;

internal sealed record StockActionTargetV1(string Kind,string Key);
internal sealed record StockActionDefinitionV1(string Schema,StockSourceCanonicalV1 Locator,string WriteKind,
    FulfilmentRefV1 ActionRef,StockActionTargetV1 Target,JsonElement BusinessInput,string BusinessInputDigest,
    ReturnStockScopeV1 Scope,string State);
internal sealed record StockActionSourceV1(CP6Context Context,IDbContextTransaction Transaction,Guid Tenant,Guid Actor,
    StockActionDefinitionV1 Action);
internal sealed record StockActionInputV1(string WriteKind,Guid? TargetId,JsonElement Input);

// 实际动作 Owner 在同一连接中取得自己的不可变定义。准备者只能消费该定义指定的动作和数量。
internal static class StockQuantityActionV1
{
    private static Exception Invalid() => RmaFormalStoreV1.Error("ACTION_DEFINITION_MISMATCH",409);
    private static string[] Fields(string kind) => kind switch
    {
        "CLAIM_CREATE"=>["reservationKey","source","sourceGrantRef","requestedUse","poolId","expectedPoolRevision",
            "grantedQuantity","baseUomRef","backing","reason"],
        "CLAIM_BACKING" or "CLAIM_RELEASE"=>["expectedClaimRevision","expectedPools","sourceActionRef","spans","quantity","reason"],
        "CLAIM_ALLOCATE"=>["expectedClaimRevision","expectedPools","sourceActionRef","spans","quantity","allocationKey","reason"],
        "CLAIM_PICK"=>["expectedClaimRevision","expectedPools","sourceActionRef","spans","quantity","allocationId","pickExecutionRef","reason"],
        "CLAIM_REBIND"=>["expectedClaimRevision","expectedPools","sourceActionRef","oldSpans","newSpans","quantity","baseUomRef","reason"],
        "HOLD_PLACE"=>["source","authorityRef","kind","spans","expectedPools","reason"],
        "HOLD_RELEASE"=>["expectedRevision","releaseAuthorityRef","spans","expectedPools","reason"],
        _=>throw RmaFormalStoreV1.Error("INVALID_ACTION_KIND",400)
    };

    internal static JsonElement Project(StockActionInputV1 request,bool definition)
    {
        var input=request.Input;
        if (input.ValueKind!=JsonValueKind.Object) throw Invalid();
        var expected=Fields(request.WriteKind);
        var actual=input.EnumerateObject().Select(p=>p.Name).ToArray();
        if (actual.Length!=expected.Length || !actual.ToHashSet(StringComparer.Ordinal).SetEquals(expected) ||
            !input.TryGetProperty("reason",out var reason) || reason.ValueKind!=JsonValueKind.String || string.IsNullOrWhiteSpace(reason.GetString()))
            throw Invalid();
        var projection=new JsonObject();
        foreach(var property in input.EnumerateObject())
        {
            if (property.Name is "expectedPoolRevision" or "expectedPools" or "expectedClaimRevision" or "expectedRevision") continue;
            if (definition && property.Name is "sourceActionRef" or "releaseAuthorityRef") continue;
            var value=JsonNode.Parse(property.Value.GetRawText());
            if (definition && property.Name=="pickExecutionRef" && input.TryGetProperty("sourceActionRef",out var action) &&
                property.Value.Deserialize<FulfilmentRefV1>(RmaFormalStoreV1.Json)==action.Deserialize<FulfilmentRefV1>(RmaFormalStoreV1.Json))
                value?.AsObject().Remove("digest");
            projection.Add(property.Name,value);
        }
        return JsonSerializer.SerializeToElement(projection);
    }

    private static System.Numerics.BigInteger Measure(JsonElement value)
    {
        if (value.ValueKind!=JsonValueKind.Array || value.GetArrayLength()>2000) throw Invalid();
        var ranges=value.Deserialize<ReturnStockSpanV1[]>(RmaFormalStoreV1.Json) ?? throw Invalid();
        System.Numerics.BigInteger total=0;
        foreach(var root in ranges.GroupBy(r=>r.RootId))
        {
            System.Numerics.BigInteger prior=-1;
            foreach(var range in root.OrderBy(r=>StockDirectMoveValuesV1.Number(r.From)))
            {
                var start=StockDirectMoveValuesV1.Number(range.From);
                var end=StockDirectMoveValuesV1.Number(range.To);
                if (root.Key==Guid.Empty || end<=start || start<prior) throw Invalid();
                total+=end-start; prior=end;
            }
        }
        return total;
    }

    internal static StockPostingSourceCutV1 Bind(CP6Context db,OperationsAccessV1 access,
        StockActionSourceV1 source,StockActionInputV1 request)
    {
        var a=source.Action;
        if (!ReferenceEquals(db,source.Context) || !access.OwnsContext(db) || source.Tenant!=db.CurrentTenantId ||
            source.Actor!=access.ActorId || db.Database.CurrentTransaction==null || !ReferenceEquals(db.Database.CurrentTransaction,source.Transaction) ||
            a.Schema!="STK-SOURCE-ACTION-1" || a.State!="AUTHORIZED" || a.WriteKind!=request.WriteKind) throw Invalid();
        if (a.ActionRef==null || a.Scope==null || a.Target==null || a.Locator==null ||
            string.IsNullOrWhiteSpace(a.Locator.ExecutionKey) || string.IsNullOrWhiteSpace(a.Scope.TargetKey) ||
            string.IsNullOrWhiteSpace(a.Target.Key) || a.Scope.MemberDigest.Length!=64) throw Invalid();
        var core=Project(request,true);
        if (StockPostingBusinessV1.Digest(core)!=a.BusinessInputDigest ||
            StockPostingBusinessV1.Digest(a.BusinessInput)!=a.BusinessInputDigest) throw Invalid();
        var input=request.Input;
        if (request.WriteKind is "CLAIM_CREATE" or "HOLD_PLACE")
        {
            var wire=input.GetProperty("source").Deserialize<ReturnStockWireSourceV1>(RmaFormalStoreV1.Json) ?? throw Invalid();
            if (request.TargetId!=null || wire.Producer!=a.Locator.Producer || wire.ExecutionKey!=a.Locator.ExecutionKey) throw Invalid();
            if (request.WriteKind=="CLAIM_CREATE")
            {
                if (a.Target!=new StockActionTargetV1("RESERVATION_KEY",input.GetProperty("reservationKey").GetString()!) ||
                    input.GetProperty("sourceGrantRef").Deserialize<FulfilmentRefV1>(RmaFormalStoreV1.Json) is not {} grant ||
                    string.IsNullOrWhiteSpace(grant.Digest) ||
                    Measure(input.GetProperty("backing"))>StockDirectMoveValuesV1.Number(input.GetProperty("grantedQuantity").GetString(),positive:true)) throw Invalid();
            }
            else if (a.Target.Kind!="CONTROL_REQUEST" || input.GetProperty("kind").GetString()!="LOCAL_HOLD" ||
                input.GetProperty("authorityRef").Deserialize<FulfilmentRefV1>(RmaFormalStoreV1.Json)!=a.ActionRef ||
                Measure(input.GetProperty("spans"))<=0) throw Invalid();
        }
        else
        {
            var release=request.WriteKind=="HOLD_RELEASE";
            var expectedTarget=release ? "RESTRICTION" : "CLAIM";
            var actionRef=input.GetProperty(release ? "releaseAuthorityRef" : "sourceActionRef").Deserialize<FulfilmentRefV1>(RmaFormalStoreV1.Json);
            if (actionRef!=a.ActionRef || a.Target.Kind!=expectedTarget || !Guid.TryParse(a.Target.Key,out var target) ||
                target==Guid.Empty || request.TargetId!=target) throw Invalid();
            if (release)
            {
                if (Measure(input.GetProperty("spans"))<=0) throw Invalid();
            }
            else
            {
                var quantity=StockDirectMoveValuesV1.Number(input.GetProperty("quantity").GetString(),positive:true);
                if (request.WriteKind=="CLAIM_REBIND")
                {
                    if (Measure(input.GetProperty("oldSpans"))!=quantity || Measure(input.GetProperty("newSpans"))!=quantity) throw Invalid();
                }
                else
                {
                    var spans=Measure(input.GetProperty("spans"));
                    if (spans!=quantity && !(request.WriteKind=="CLAIM_RELEASE" && spans.IsZero)) throw Invalid();
                }
            }
        }
        var effect=JsonSerializer.SerializeToElement(new { schema="STK-ACTION-EFFECT-1",writeKind=request.WriteKind,
            locator=a.Locator,targetKey=a.Target.Key,businessInput=Project(request,false) },RmaFormalStoreV1.Json);
        var roots=new List<Guid>();
        foreach (var name in new[]{"spans","backing","oldSpans","newSpans"})
            if (input.TryGetProperty(name,out var ranges))
                roots.AddRange(ranges.EnumerateArray().Select(s=>s.GetProperty("rootId").GetGuid()));
        return new(a.Locator,a.Locator,request.WriteKind,a.ActionRef,RmaFormalStoreV1.Digest(a.Scope),
            StockPostingBusinessV1.Digest(effect),[],roots.Distinct().ToArray());
    }

    internal static StockSourceCanonicalV1 Resolution(FulfilmentRefV1 plan)
    {
        if (!Guid.TryParse(plan.Id,out var id) || id==Guid.Empty || !long.TryParse(plan.Version,NumberStyles.None,CultureInfo.InvariantCulture,out var version) ||
            version<1 || plan.Version!=version.ToString(CultureInfo.InvariantCulture)) throw Invalid();
        return new("WMS_RECONCILIATION",$"resolution/{id:D}/v{version}/apply");
    }
}
