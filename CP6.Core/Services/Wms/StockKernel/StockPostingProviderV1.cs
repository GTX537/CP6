using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore.Storage;

namespace CP6.Core.Services.Wms.StockKernel;

// 来源 Owner 先持久化计划与意图。普通读原件和最终写入准入分别调用，撤销写权不会改变历史。
internal sealed record StockPostingPlaceAuthorityV1(Guid Warehouse,Guid Location,Guid Site,FulfilmentRefV1 Original);
internal sealed record StockPostingLineAuthorityV1(string LineKey,ReturnStockDimensionsV1 Dimensions,string ProductCode,
    string LotCode,string? OwnerCode,FulfilmentRefV1 Allowance,ReturnStockCodeV1 Unit,string Ceiling,
    ReturnStockUseV1 Use,FulfilmentRefV1 PurposeDecision,FulfilmentRefV1 QualityDecision,string QualityState,
    FulfilmentRefV1? FreeIssue,FulfilmentRefV1? DifferenceDecision,StockPostingClaimV1[] Claims,StockPostingPlaceAuthorityV1[] Places,StockCapacityCutV1[]? Capacity=null);
internal sealed record StockPostingClaimV1(Guid ClaimId,Guid BindingId,string Revision,ReturnStockSpanV1[] Spans,string State);
internal sealed record StockPostingScopeV1(Guid Tenant,Guid Actor,Guid Environment,string Mode,IDbContextTransaction Transaction,Guid? Sandbox=null);
internal sealed record StockPostingAliasProofV1(StockSourceCanonicalV1 Canonical,StockSourceCanonicalV1 Transport,FulfilmentRefV1 Decision);
internal sealed record StockPostingAuthorityV1(StockPostingScopeV1 Scope,ReturnStockPlanRefV1 Intent,
    StockSourceCanonicalV1 Canonical,ReturnStockManifestV1 Manifest,ReturnStockPlanRequestV1 Request,
    FulfilmentRefV1 Authority,StockPostingLineAuthorityV1[] Lines,
    IReadOnlyDictionary<FulfilmentRefV1,StockPostingConversionV1> Conversions,StockPostingAliasProofV1? Alias=null,
    CapacityOccupancyStoreV1.Evidence? CapacityGroup=null);
internal sealed record StockSourceClosureV1(StockPostingAuthorityV1 Plan,FulfilmentRefV1 Decision,bool FutureEffectsExcluded);

internal sealed record StockSourceRejectionV1(ReturnStockPlanRefV1 Intent,FulfilmentRefV1 Decision,string Code);
internal sealed record StockClaimCorrectionV1(StockSourceCanonicalV1 Locator, Guid Command,
    ReturnStockPlanRefV1 OriginalPlan, Guid OriginalOperation, Guid OriginalMovement,
    Guid Claim, Guid Binding, long ClaimRevision, ReturnStockPoolVersionV1 Pool, ReturnStockSpanV1 Range,
    FulfilmentRefV1 Approval, FulfilmentRefV1 RestoreClaimAuthority, FulfilmentRefV1 SourceClosure);
internal sealed record StockClaimCorrectionAdmissionV1(StockPostingScopeV1 Scope, StockClaimCorrectionV1 Intent);

internal interface IStockQuantitySourceV1
{
    IStockCapacityGroupSourceV1? CapacityGroups => null;
    string Producer { get; }
    Task<StockPostingAuthorityV1?> ReadPlanAsync(CP6Context db,OperationsAccessV1 reader,ReturnStockPlanRefV1 intent,CancellationToken ct);
    Task<StockPostingAuthorityV1?> HoldCurrentAsync(CP6Context db,OperationsAccessV1 current,ReturnStockPlanRefV1 intent,CancellationToken ct);
    Task<StockSourceRejectionV1?> HoldFinalRejectionAsync(CP6Context db,OperationsAccessV1 current,StockPostingAuthorityV1 plan,
        CancellationToken ct)=>Task.FromResult<StockSourceRejectionV1?>(null);
    Task<StockSourceClosureV1?> HoldClosureAsync(CP6Context db,OperationsAccessV1 current,ReturnStockPlanRefV1 intent,
        FulfilmentRefV1 decision,CancellationToken ct)=>Task.FromResult<StockSourceClosureV1?>(null);
    Task<StockClaimCorrectionAdmissionV1?> ReadClaimCorrectionAsync(CP6Context db,OperationsAccessV1 access,
        StockSourceCanonicalV1 locator,bool forWrite,CancellationToken ct)=>Task.FromResult<StockClaimCorrectionAdmissionV1?>(null);
    Task RequireFinalAsync(CP6Context db,OperationsAccessV1 current,StockPostingAuthorityV1 admitted,
        ReturnStockResponseV1 result,CancellationToken ct);
    Task<bool> CanReadOriginalAsync(CP6Context db,OperationsAccessV1 reader,StockPostingOriginalV1 original,CancellationToken ct);
}

internal static class StockPostingProviderV1
{
    private static Exception Invalid() => RmaFormalStoreV1.Error("SOURCE_BINDING_MISMATCH",409);

    internal static string ScopeDigest(Guid environment,string mode,Guid? sandbox,ReturnStockScopeV1 scope)=>
        StockPlanContractV1.Digest("STK-SOURCE-SCOPE/1",new {Environment=environment,Mode=mode,Sandbox=sandbox,Scope=scope});

    internal static StockPostingSourceCutV1 Validate(CP6Context db,OperationsAccessV1 access,IStockQuantitySourceV1 provider,
        ReturnStockPlanRefV1 intent,StockPostingAuthorityV1 source) =>
        ValidateOriginal(db, access, provider.Producer, intent, source);

    internal static StockPostingSourceCutV1 ValidateOriginal(CP6Context db, OperationsAccessV1 access, string producer,
        ReturnStockPlanRefV1 intent, StockPostingAuthorityV1 source)
    {
        if (!access.OwnsContext(db) || source.Scope.Tenant!=db.CurrentTenantId || source.Scope.Actor!=access.ActorId ||
            db.Database.CurrentTransaction==null || !ReferenceEquals(source.Scope.Transaction,db.Database.CurrentTransaction) ||
            source.Scope.Environment==Guid.Empty || (source.Scope.Mode=="DEMO" ? source.Scope.Sandbox.GetValueOrDefault()==Guid.Empty : source.Scope.Sandbox!=null) || source.Scope.Mode is not ("REAL" or "DEMO") || source.Intent!=intent ||
            source.Manifest.Parent.Producer!=producer || source.Manifest.AuthorityRef!=source.Authority) throw Invalid();
        var transport=new StockSourceCanonicalV1(producer,source.Manifest.Parent.ExecutionKey);
        var alias=source.Alias;
        if (source.Canonical==transport ? alias!=null : alias==null || alias.Canonical!=source.Canonical || alias.Transport!=transport ||
            alias.Decision==null || alias.Decision.Owner!=source.Canonical.Producer || string.IsNullOrWhiteSpace(alias.Decision.Id) ||
            string.IsNullOrWhiteSpace(alias.Decision.Version) || alias.Decision.Digest is not {Length:64} ||
            !alias.Decision.Digest.All(c=>c is >= 'a' and <= 'f' or >= '0' and <= '9')) throw Invalid();
        var parts=StockPostingManifestV1.Bind(source.Manifest,source.Request,conversions:source.Conversions);
        if (source.Lines.Length!=parts.Count || !parts.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(source.Lines.Select(l=>l.LineKey)))
            throw Invalid();
        var native=source.Lines.ToDictionary(l=>l.LineKey,StringComparer.Ordinal);
        var effects=StockPostingLegsV1.Plan(source.Manifest,source.Request,source.Conversions);
        var debits=new List<StockSourceDebitV1>();
        foreach(var line in source.Request.Data.GetProperty("lines").EnumerateArray())
        {
            var key=line.GetProperty("clientLineKey").GetString()!;
            var part=parts[key]; var facts=native[key];
            if (facts.Allowance!=part.AllowanceRef || facts.Unit!=part.BaseUomRef || facts.Dimensions.BaseUomRef!=facts.Unit ||
                facts.Use!=source.Request.Use || facts.Dimensions.SiteId==Guid.Empty || string.IsNullOrWhiteSpace(facts.ProductCode) ||
                facts.Dimensions.TechnicalIdentity.Kind is not ("KNOWN" or "NOT_APPLICABLE") ||
                facts.Dimensions.Lot.Kind is not ("TRACKED" or "NOT_TRACKED") ||
                facts.Dimensions.Lot.Kind=="TRACKED" && facts.LotCode!=facts.Dimensions.Lot.LotCode ||
                facts.Dimensions.Lot.Kind=="NOT_TRACKED" && facts.LotCode!="" ||
                facts.PurposeDecision==null || facts.QualityDecision==null || facts.QualityState is not ("PENDING" or "RELEASED") ||
                StockDirectMoveValuesV1.Number(facts.Ceiling,positive:true)<StockDirectMoveValuesV1.Number(part.BaseQuantity,positive:true))
                throw Invalid();
            var effect=effects.Single(e=>e.LineKey==key);
            var sites=new[]{effect.From,effect.To}.Where(l=>l.Kind=="LOCATION").Select(l=>(l.Warehouse,l.Location)).Distinct().ToArray();
            if (facts.Places.Length!=sites.Length || facts.Places.Any(p=>p.Site==Guid.Empty || p.Original==null) ||
                !facts.Places.Select(p=>((Guid?)p.Warehouse,(Guid?)p.Location)).ToHashSet().SetEquals(sites)) throw Invalid();
            if (effect.Spans.Length==0 && facts.Places.Single(p=>p.Location==effect.To.Location).Site!=facts.Dimensions.SiteId) throw Invalid();
            if (facts.Dimensions.SerialRef!=null && (part.BaseQuantity==null ||
                StockDirectMoveValuesV1.Number(part.BaseQuantity)!=StockDirectMoveValuesV1.Number("1") ||
                effect.Spans.Any(s=>StockDirectMoveValuesV1.Number(s.From)!=0 || StockDirectMoveValuesV1.Number(s.To)!=StockDirectMoveValuesV1.Number("1"))))
                throw Invalid();
            if (facts.Claims.Select(c=>(c.ClaimId,c.BindingId)).Distinct().Count()!=facts.Claims.Length ||
                facts.Claims.Any(c=>c.Spans.Length==0 || c.Spans.Any(s=>!effect.Spans.Any(r=>r.RootId==s.RootId &&
                    StockDirectMoveValuesV1.Number(r.From)<=StockDirectMoveValuesV1.Number(s.From) &&
                    StockDirectMoveValuesV1.Number(r.To)>=StockDirectMoveValuesV1.Number(s.To))))) throw Invalid();
            if (line.TryGetProperty("dimensions",out var dimensions) && dimensions.ValueKind!=JsonValueKind.Null &&
                dimensions.Deserialize<ReturnStockDimensionsV1>(RmaFormalStoreV1.Json)!=facts.Dimensions) throw Invalid();
            if (line.TryGetProperty("qualityBasis",out var quality) &&
                (quality.GetProperty("policyRef").Deserialize<FulfilmentRefV1>(RmaFormalStoreV1.Json)!=facts.QualityDecision ||
                 (quality.GetProperty("kind").GetString()=="REQUIRES_INSPECTION")!=(facts.QualityState=="PENDING"))) throw Invalid();
            if (line.TryGetProperty("returnQuality",out var returned) &&
                (returned.GetProperty("basisRef").Deserialize<FulfilmentRefV1>(RmaFormalStoreV1.Json)!=facts.QualityDecision ||
                 (returned.GetProperty("kind").GetString()=="PENDING_INSPECTION")!=(facts.QualityState=="PENDING"))) throw Invalid();
            if (line.TryGetProperty("countOrDisposalDecision",out var decision) &&
                decision.Deserialize<FulfilmentRefV1>(RmaFormalStoreV1.Json)!=facts.DifferenceDecision) throw Invalid();
            if (line.TryGetProperty("reservationMode",out var mode))
            {
                if (mode.GetString()=="AUTHORIZED_FREE")
                {
                    if (facts.Claims.Length!=0 || facts.FreeIssue==null ||
                        facts.FreeIssue!=line.GetProperty("freeIssueAuthority").Deserialize<FulfilmentRefV1>(RmaFormalStoreV1.Json))
                        throw Invalid();
                }
                else
                {
                    var spends=line.GetProperty("claimSpends").EnumerateArray().ToArray();
                    if (spends.Length!=facts.Claims.Length) throw Invalid();
                    foreach(var spend in spends)
                    {
                        var claim=facts.Claims.SingleOrDefault(c=>c.ClaimId==spend.GetProperty("claimId").GetGuid() &&
                            c.BindingId==spend.GetProperty("bindingId").GetGuid());
                        if (claim==null || claim.Revision!=spend.GetProperty("expectedClaimRevision").GetString() ||
                            claim.State is not ("RESERVED" or "ALLOCATED" or "PICKED") ||
                            StockPostingBusinessV1.Line(new {spans=claim.Spans})!=
                            StockPostingBusinessV1.Line(new {spans=spend.GetProperty("spans")})) throw Invalid();
                    }
                }
            }
            if (line.TryGetProperty("retainedClaimIds",out var retained) &&
                !facts.Claims.Select(c=>c.ClaimId).ToHashSet().SetEquals(retained.EnumerateArray().Select(e=>e.GetGuid()))) throw Invalid();
            debits.Add(new(part.Occurrence,facts.Allowance,facts.Unit,facts.Ceiling,part.BaseQuantity));
        }
        // 清单内的原始摘要已逐行校验。比较经济效果时，只用来源 Owner 证明的叶身份替换传输包装。
        var lines=source.Request.Data.GetProperty("lines").EnumerateArray().ToDictionary(x=>x.GetProperty("clientLineKey").GetString()!,StringComparer.Ordinal);
        if (source.CapacityGroup!=null) StockCapacityGroupV1.ValidateShape(source);
        var stable=source.Lines.OrderBy(l=>l.LineKey,StringComparer.Ordinal).Select(l=>
        {
            var line=System.Text.Json.Nodes.JsonNode.Parse(lines[l.LineKey].GetRawText())!.AsObject();
            line["sourceUse"]!["source"]=JsonSerializer.SerializeToNode(parts[l.LineKey].Occurrence,RmaFormalStoreV1.Json);
            return new {l.LineKey,l.Dimensions,l.ProductCode,l.LotCode,l.OwnerCode,l.Use,l.PurposeDecision,l.QualityDecision,l.QualityState,
                l.FreeIssue,l.DifferenceDecision,Capacity=StockPostingCapacityV1.Ordered(l).Select(StockPostingCapacityV1.Semantic),Places=l.Places.OrderBy(p=>p.Warehouse).ThenBy(p=>p.Location),LineDigest=StockPostingBusinessV1.Line(line)};
        });
        var original=source.Request.Data.TryGetProperty("originalMovementRef",out var movement) ? StockPostingBusinessV1.Digest(movement) : null;
        var semantic=StockPlanContractV1.Digest("WMS-STOCK-EFFECT-2",new { source.Manifest.PostingKind,source.Manifest.OccurredAt,
            source.Request.Use,OriginalMovement=original,Lines=stable });
        if(source.CapacityGroup!=null)
            semantic=StockPlanContractV1.Digest("STK-CAPACITY-GROUP/1",new {semantic,source.CapacityGroup});
        var scopeDigest=ScopeDigest(source.Scope.Environment,source.Scope.Mode,source.Scope.Sandbox,source.Manifest.Scope);
        return new(source.Canonical,transport,"POSTING",alias?.Decision??source.Authority,scopeDigest,
            semantic,debits.ToArray(),effects.SelectMany(e=>e.Spans).Select(s=>s.RootId).Distinct().ToArray(),
            source.Lines.SelectMany(l=>l.Claims).Select(c=>c.ClaimId).Distinct().ToArray());
    }
}
