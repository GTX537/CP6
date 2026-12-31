using System.Globalization;
using System.Numerics;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Wms.StockKernel;
using static CP6.Core.Services.Wms.RmaFormalStoreV1;

namespace CP6.Core.Services.Wms.Reservations;

internal static class RsvRules
{
    internal const string Owner="WMS-RSV", Create="CREATE_CLAIM", Back="BACK_CLAIM", Allocate="ALLOCATE_CLAIM";
    internal const string Release="RELEASE_CLAIM";
    internal const string Zero="0.00000000";
    internal static OrderPriceCorrectionException Hidden()=>Error("RESERVATION_NOT_FOUND",404);
    internal static OrderPriceCorrectionException Invalid(string field="body")=>new("SCHEMA_INVALID",400){Data={["path"]=field}};
    // 依据齐全时得出的结论，再交不会改变。冻结方案重算遇到它，登记确定拒绝。
    internal static OrderPriceCorrectionException Settled(string code,int status=422)
    {
        var error=Error(code,status);
        error.Data[typeof(RsvPlan)]=true;
        return error;
    }
    internal static bool IsSettled(OrderPriceCorrectionException error)=>error.Data[typeof(RsvPlan)] is true;
    internal static bool Named(string? value,int max=160)=>!string.IsNullOrWhiteSpace(value) &&
        value.Length<=max && value.Trim()==value && !value.Any(char.IsControl);
    internal static bool Ref(FulfilmentRefV1? r)=>r!=null && Named(r.Owner,64) && Named(r.Id) && Named(r.Version,100) &&
        r.Digest is {Length:64} && r.Digest.All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f');
    internal static bool Code(ReturnStockCodeV1? r)=>r!=null && Named(r.Id,100) && Named(r.Version,64);
    internal static bool Version(string? v)=>long.TryParse(v,NumberStyles.None,CultureInfo.InvariantCulture,out var n) &&
        n>0 && v==n.ToString(CultureInfo.InvariantCulture);
    internal static JsonElement Element(object? value)=>JsonSerializer.SerializeToElement(value,RmaFormalStoreV1.Json);
    internal static string Hash(string schema,object value)=>StockPlanContractV1.Digest(schema,Element(value));
    internal static string Canon(JsonElement value)=>StockPlanContractV1.Canonical(value);
    internal static decimal Qty(string value,bool positive=false)
    {
        StockDirectMoveValuesV1.Number(value,positive:positive);
        return decimal.Parse(value,CultureInfo.InvariantCulture);
    }
    internal static string Text(decimal value)=>value.ToString("0.00000000",CultureInfo.InvariantCulture);
    internal static decimal Size(ReturnStockSpanV1 span)=>Qty(span.To)-Qty(span.From);
    internal static bool Overlap(ReturnStockSpanV1 a,ReturnStockSpanV1 b)=>a.RootId==b.RootId &&
        Qty(a.From)<Qty(b.To) && Qty(b.From)<Qty(a.To);
    internal static string SpanDigest(ReturnStockSpanV1[] spans)=>Hash("RSV-SPANS-1",
        spans.OrderBy(s=>s.RootId).ThenBy(s=>Qty(s.From)).Select(s=>new {s.RootId,From=Text(Qty(s.From)),To=Text(Qty(s.To))}).ToArray());
    internal static void Fields(JsonElement body,params string[] names)
    {
        if(body.ValueKind!=JsonValueKind.Object) throw Invalid();
        var left=names.ToHashSet(StringComparer.Ordinal);
        foreach(var p in body.EnumerateObject())
            if(!left.Remove(p.Name))throw new OrderPriceCorrectionException("UNKNOWN_FIELD",400){Data={["path"]=p.Name}};
        if(left.Count>0)throw new OrderPriceCorrectionException("REQUIRED_FIELD_MISSING",400){Data={["path"]=left.First()}};
    }
    internal static string String(JsonElement body,string field,int limit=1000)
    {
        if(!body.TryGetProperty(field,out var p) || p.ValueKind!=JsonValueKind.String || !Named(p.GetString(),limit))
            throw Invalid(field);
        return p.GetString()!;
    }
    internal static Guid Id(JsonElement body,string field)
    {
        var raw=String(body,field,36);
        if(!Guid.TryParseExact(raw,"D",out var id) || id==Guid.Empty || raw!=id.ToString("D"))throw Invalid(field);
        return id;
    }
    // 以封闭 DTO 的实际成员递归核对，防止缺失可空字段、重复字段和客户端附加批准。
    internal static T Parse<T>(JsonElement body,string path="body") where T:class
    {
        try
        {
            var value=body.Deserialize<T>(RmaFormalStoreV1.Json)??throw Invalid(path);
            Shape(body,Element(value),path);
            return value;
        }
        catch(JsonException e){throw Invalid(e.Path??path);}
    }
    private static void Shape(JsonElement input,JsonElement expected,string path)
    {
        if(input.ValueKind!=expected.ValueKind)throw Invalid(path);
        if(expected.ValueKind==JsonValueKind.Object)
        {
            Fields(input,expected.EnumerateObject().Select(x=>x.Name).ToArray());
            foreach(var p in expected.EnumerateObject())Shape(input.GetProperty(p.Name),p.Value,path+"."+p.Name);
        }
        else if(expected.ValueKind==JsonValueKind.Array)
        {
            for(int i=0;i<expected.GetArrayLength();i++)Shape(input[i],expected[i],path+"["+i+"]");
        }
        else if(expected.ValueKind==JsonValueKind.String && expected.GetString()!=input.GetString())
        {
            if(!(path.EndsWith(".validFrom",StringComparison.Ordinal) || path.EndsWith(".validTo",StringComparison.Ordinal)) ||
               !input.TryGetDateTimeOffset(out var instant) || !input.GetString()!.EndsWith('Z') ||
               instant!=expected.GetDateTimeOffset())throw Invalid(path);
        }
    }
    internal static FulfilmentRefV1 Reference(JsonElement input)
    {
        Fields(input,"owner","id","version","digest");
        var r=Parse<FulfilmentRefV1>(input);
        return Ref(r)?r:throw Invalid("reference");
    }
    internal static bool Valid(RsvValidity? window,DateTimeOffset now)=>window!=null && Ref(window.BasisRef) &&
        window.ValidFrom!=default && window.ValidFrom<=now &&
        (window.Kind=="NO_END" && window.ValidTo==null || window.Kind=="FINITE" && window.ValidTo>now);

    internal static void RequireSource(RsvEvidence e,DateTimeOffset now)
    {
        var s=e.Request;
        if(s.Simulation || e.SimulationEligibilityChange || e.SimulationStockReceipt)throw Error("SIMULATION_EFFECT_FORBIDDEN");
        if(!e.Complete || !e.KernelExclusive || !Ref(e.WriterFence) || !Ref(e.Current) || !e.Active)
            throw Error("SOURCE_CURRENT_UNKNOWN",409);
        if(!Valid(s.Validity,now))throw Error("RESERVATION_EXPIRED");
        var d=s.Dimensions;
        var grant=e.Grant;
        var share=s.DemandShare;
        if(s.Schema!="WMS-RSV-SOURCE-1" || !Named(s.Producer,64) || !Named(s.ReservationRequestId) ||
            !Named(s.RequestVersion,100) || !Ref(e.Reference) || e.Reference.Owner!=s.Producer ||
            e.Reference.Version!=s.RequestVersion || e.Reference.Digest!=Hash("RSV-REQUEST-1",s) ||
            !Ref(s.DemandRef) || !Ref(s.SourceGrantRef) || !Ref(s.SourceControlRef) || !Ref(s.PolicyDomainRef) ||
            !Ref(s.AuthorityRef) || (s.ReleaseRef==null ? !e.ReleaseExempt : !Ref(s.ReleaseRef)) ||
            s.NeedAt==default || e.Scope==null || !Named(e.Scope.TargetKey) ||
            e.Scope.MemberDigest is not {Length:64} || !e.Scope.MemberDigest.All(Uri.IsHexDigit) ||
            e.Scope.DefinitionRef!=null && !Ref(e.Scope.DefinitionRef) ||
            d==null || d.SiteId==Guid.Empty || !Ref(d.ProductRef) || d.Owner?.Kind is not ("SELF" or "CUSTOMER") ||
            !Ref(d.Owner.Reference) || !Code(d.BaseUomRef) || !Code(d.PrecisionPolicyRef) || !Code(d.OriginPurposeRef) ||
            !(d.TechnicalIdentity is {Kind:"KNOWN",ApplicabilityRef:null} tech && Ref(tech.RevisionRef) ||
              d.TechnicalIdentity is {Kind:"NOT_APPLICABLE",RevisionRef:null} na && Ref(na.ApplicabilityRef)) ||
            s.WarehouseIds is not {Length:>0 and <=50} || s.WarehouseIds.Contains(Guid.Empty) ||
            s.WarehouseIds.Distinct().Count()!=s.WarehouseIds.Length || s.OutboundUse is not ("SHIP" or "MATERIAL" or "TRANSFER") ||
            !(s.Customer is {Kind:"SPECIFIED",BasisRef:null} && Ref(s.Customer.Reference) ||
              s.Customer is {Kind:"NOT_APPLICABLE",Reference:null} && Ref(s.Customer.BasisRef)) ||
            !(s.LotConstraint is {Kind:"ANY",LotIds:null} ||
              s.LotConstraint is {Kind:"EXACT" or "IN_SET",LotIds:{Length:>0 and <=500} lots} &&
              (s.LotConstraint.Kind!="EXACT" || lots.Length==1) && lots.All(l=>Named(l)) && lots.Distinct().Count()==lots.Length) ||
            share?.Identity==null || !Named(share.Identity.DocumentId) || !Named(share.Identity.LineId) ||
            !Named(share.Identity.LineageKey) || share.Identity.Owner!=s.DemandRef.Owner || share.BaseUomRef!=d.BaseUomRef ||
            grant==null || !Version(grant.Revision) || grant.Reference!=s.SourceGrantRef || grant.Demand!=share.Identity ||
            grant.Unit!=d.BaseUomRef || grant.AuthorizedRange==null || share.Range==null ||
            Qty(share.Range.From)<Qty(grant.AuthorizedRange.From) || Qty(share.Range.To)>Qty(grant.AuthorizedRange.To) ||
            Qty(share.Range.To)-Qty(share.Range.From)!=Qty(s.RequestedBaseQuantity,true) ||
            Qty(grant.Granted,true)<Qty(s.RequestedBaseQuantity) || !Code(s.InputUomRef))
            throw Error("SOURCE_BINDING_MISMATCH",409);
        if(s.Mode is not ("BACKED_ONLY" or "LOGICAL_WITH_DEFERRED_BACKING") ||
            s.Mode=="LOGICAL_WITH_DEFERRED_BACKING" && (!grant.LogicalAllowed || !e.LogicalPolicy || s.PartialPolicy!="REQUIRE_FULL") ||
            !(s.PartialPolicy=="REQUIRE_FULL" && s.MinAcceptQuantity==null ||
              s.PartialPolicy=="ALLOW_FINAL_PARTIAL" && grant.PartialAllowed && e.PartialPolicy && s.MinAcceptQuantity!=null &&
              Qty(s.MinAcceptQuantity,true)<=Qty(s.RequestedBaseQuantity))) throw Error("SOURCE_BINDING_MISMATCH",409);
        var input=StockDirectMoveValuesV1.Number(s.InputQuantity,positive:true);
        var output=StockDirectMoveValuesV1.Number(s.RequestedBaseQuantity,positive:true);
        if(s.InputUomRef==d.BaseUomRef ? input!=output || s.ConversionRef!=null :
           e.Conversion is not {} c || !Ref(s.ConversionRef) || c.Reference!=s.ConversionRef || c.From!=s.InputUomRef ||
           c.To!=d.BaseUomRef || !Version(c.Numerator) || !Version(c.Denominator) ||
           input*BigInteger.Parse(c.Numerator,CultureInfo.InvariantCulture)!=output*BigInteger.Parse(c.Denominator,CultureInfo.InvariantCulture))
            throw Error("QUANTITY_CONVERSION_INEXACT");
    }

    internal static void RequireApproval(RsvRequest request,RsvAction action,RsvPlan plan,RsvApproval? a,
        RsvEvidence e,Guid actor,DateTimeOffset now)
    {
        if(plan.Input.ManualSelection is null || plan.Spans.Length==0)
        {
            if(a!=null)throw Invalid("manualSelectionApproval");
            return;
        }
        if(a==null)throw Invalid("manualSelectionApproval");
        if(plan.Route?.ManualMode!="WITH_APPROVAL" || !Ref(a.ApprovalRef) || !Ref(a.Authority) ||
            !Named(a.ApprovalBusinessKey) || !Version(a.ApprovalRevision) || a.TenantId!=e.Tenant ||
            a.SiteId!=request.Source.Dimensions.SiteId || a.PolicyDomainRef!=request.Source.PolicyDomainRef ||
            a.ActionId!=action.Id || a.PlanDigest!=plan.PlanRef.Digest ||
            a.BusinessDigest!=null && a.BusinessDigest!=plan.BusinessDigest ||
            a.RequestedQuantity!=action.Quantity || a.SelectedSpansDigest!=SpanDigest(plan.Spans) ||
            a.RoutePolicyRef!=plan.Route.Reference || a.SelectorRevision!=plan.Route.SelectorRevision ||
            a.SourceScope!=request.Scope || a.DemandRef!=request.Source.DemandRef ||
            a.ClaimId!=(action.Kind==Create?(Guid?)null:action.ClaimId))
            throw Error("PLAN_APPROVAL_MISMATCH",409);
        var current=e.Approval??throw Error("APPROVAL_CURRENT_UNKNOWN",409);
        if(current.Revoked || a.RevokeRef!=null)throw Settled("APPROVAL_REVOKED");
        if(current.Superseded || a.SupersedeRef!=null)throw Settled("APPROVAL_SUPERSEDED");
        if(!Valid(a.Validity,now))throw Settled("APPROVAL_EXPIRED");
        if(current.Snapshot!=a)throw Settled("PLAN_APPROVAL_MISMATCH",409);
        if(current.Approver==Guid.Empty || current.Approver==actor || current.Approver==action.Actor || !current.Qualified)
            throw Error("APPROVAL_AUTHORITY_INVALID",403);
    }
}
