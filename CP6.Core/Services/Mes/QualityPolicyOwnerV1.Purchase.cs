using System.Text.Json.Serialization;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Wms;
using Microsoft.EntityFrameworkCore.Storage;
using static CP6.Core.Services.Mes.QualityPolicyRules;

namespace CP6.Core.Services.Mes;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PurchaseQualityRefV1(string Owner,string Id,string Version);
public sealed record PurchaseQualityEvidenceV1(string Owner,string Id,string Version,string Digest);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PurchaseInspectionPolicyRequestV1(string OperationId,string ReceiptLineId,string PoId,string PoRevisionId,
    string ItemKey,PurchaseQualityRefV1? TechnicalRef,string SiteKey,string SupplierKey,string ReceiptQuantity,
    ReturnStockCodeV1 UomRef,ReturnStockWireSourceV1 ReceiptSource,string PartKey,DateTimeOffset At,PurchaseQualityRefV1? Hint);
public sealed record PurchaseInspectionPolicyResultV1(string Mode,PurchaseQualityEvidenceV1? PolicyRef,PurchaseQualityEvidenceV1? DecisionFamilyRef,
    PurchaseQualityEvidenceV1? ExemptionRef,string Stage,string AppliesToQuantity,ReturnStockCodeV1 UomRef,
    DateTimeOffset? ValidFrom,DateTimeOffset? ValidTo,bool RequiresValuationBeforePhysical,string[] Missing);

public sealed record PurchaseQualityBasisV1(Guid Tenant, Guid Environment, string Mode, PurchaseInspectionPolicyRequestV1 Original,
    EngineeringSourceRefV1 Source, EngineeringSourceRefV1 Control, EngineeringSourceRefV1 CommercialPolicy,
    UomProfileRefV1 SourceUnit,bool RequiresValuationBeforePhysical, DateTimeOffset ValidFrom, DateTimeOffset ValidTo, IDbContextTransaction Transaction);

// 采购 Owner 按实际收货叶读取 PO 版次、技术、估价及事件时点。接口仅接受来源定位，不使用请求自报的商业事实。
public interface IQualityPurchaseSourceV1 : IQualityMappedSourceV1
{
    string Producer { get; }
    Task<PurchaseQualityBasisV1?> HoldPurchaseAsync(CP6Context transaction, Guid actor, Guid environment, string mode,
        ReturnStockWireSourceV1 source, string partKey, CancellationToken ct);
}

public sealed partial class QualityPolicyOwnerV1
{
    public async Task<PurchaseInspectionPolicyResultV1> ResolvePurchaseAsync(PurchaseInspectionPolicyRequestV1 request,CancellationToken ct)
    {
        if (request.ReceiptSource == null || request.UomRef == null || request.At == default ||
            new[] {request.OperationId,request.ReceiptLineId,request.PoId,request.PoRevisionId,request.PartKey,
                request.ItemKey,request.SiteKey,request.SupplierKey,request.UomRef.Id,request.UomRef.Version,request.ReceiptSource.Producer,
                request.ReceiptSource.SourceKind,request.ReceiptSource.DocumentId,request.ReceiptSource.LineId,request.ReceiptSource.ExecutionKey,
                request.ReceiptSource.SourceVersion}.Any(x =>
                    !EngineeringProductValuesV1.ValidText(x,256))) throw Error("QAP_COMMAND_INVALID",400);
        if (Quantity(request.ReceiptQuantity) <= 0) throw Error("QAP_COMMAND_INVALID",400);
        PurchaseInspectionPolicyResultV1 Unknown(string reason) =>
            new("UNKNOWN",null,null,null,"IQC",request.ReceiptQuantity,request.UomRef,null,null,false,[reason]);
        try { return await Run(true,async (reader,store,t) =>
        {
            var sources = populations.OfType<IQualityPurchaseSourceV1>().Where(p => p.Producer == request.ReceiptSource.Producer).Take(2).ToArray();
            if (sources.Length != 1) return Unknown("OWNER_PROTOCOL_NOT_READY");
            var basis = await sources[0].HoldPurchaseAsync(db,reader.ActorId,fence.EnvironmentId,runtime.EvidenceMode,
                request.ReceiptSource,request.PartKey,t);
            if (basis == null || !ReferenceEquals(db.Database.CurrentTransaction,basis.Transaction) || basis.Tenant != db.CurrentTenantId ||
                basis.Environment != fence.EnvironmentId || basis.Mode != runtime.EvidenceMode || basis.Source.Owner != sources[0].SourceOwner)
                return Unknown("QAP_SOURCE_UNAVAILABLE");
            if (basis.Original.ReceiptQuantity != request.ReceiptQuantity) return Unknown("SOURCE_QUANTITY_MISMATCH");
            if (basis.Original with { Hint=null } != request with { Hint=null }) return Unknown("QAP_SOURCE_MISMATCH");
            if (!Evidence(basis.CommercialPolicy) || basis.ValidFrom >= basis.ValidTo ||
                request.At < basis.ValidFrom || request.At >= basis.ValidTo) return Unknown("COMMERCIAL_POLICY_UNAVAILABLE");
            await ReadEvidence(reader,store,[basis.CommercialPolicy],t);
            var held = await HoldSourceMapping(reader,basis.Source,basis.Control,request.PartKey,t);
            if (held.Mapping.Stage != "IQC" || held.SourceCut.Population.Binding.Scope.SourceKind != "PURCHASE_RECEIPT" ||
                held.Mapping.Source != request.ReceiptSource || held.SourceCut.Population.OccurredAt != request.At)
                return Unknown("QAP_SOURCE_MISMATCH");
            if (held.Mapping.LocalUnit != basis.SourceUnit || held.Mapping.LocalExtent != request.ReceiptQuantity) return Unknown("SOURCE_QUANTITY_MISMATCH");
            var writer = await reader.ActionAsync(CP6.Core.Services.Integration.OperationsOwnerV1.Quality,"add",t);
            var selected = await MappedResolution(writer,held.SourceCut.Population,held.Mapping,[new("0",request.ReceiptQuantity)],null,true,t);
            if (selected.Context is not { } context || selected.Resolution.Policy is not { } policy)
                return Unknown(selected.Resolution.Reason ?? "NO_RULE");
            var resolutionDigest = Digest(new {context,resolution=selected.Resolution});
            var family = (await ReadDirectory(reader,new(held.Mapping.Domain,held.Mapping.Stage),context.DirectoryRevision,t))
                .Heads.Single(h => h.FamilyId == context.FamilyId);
            var view = await Read(reader,store,policy.Id,policy.Version,policy.Revision,t);
            var population = QualityEffectCoordinatesV1.Population(held.SourceCut.Population,held.Mapping,await Converter(reader,held.Mapping,t));
            var intervals = new List<QualityPolicyScopeV1>();
            foreach (var binding in view.Original.Input.Bindings.Where(b => SameAxes(b,population.Binding)))
            {
                if (Matches(binding,await InUnit(reader,population,binding.Scope.PopulationUnit,t))) intervals.Add(binding.Scope);
            }
            if (intervals.Count == 0) throw Error("EXPECTED_MISMATCH",409);
            var ground = selected.Resolution.Ground;
            return new PurchaseInspectionPolicyResultV1(selected.Resolution.Mode,new("MAIN_QUALITY",resolutionDigest,"1",resolutionDigest),
                new("MAIN_QUALITY",family.FamilyId,family.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture),Digest(family)),
                ground == null ? null : new("MAIN_QUALITY",ground.Id.ToString("D"),ground.Version.ToString(System.Globalization.CultureInfo.InvariantCulture),ground.Digest),
                "IQC",request.ReceiptQuantity,request.UomRef,intervals.Select(s=>s.From).Append(basis.ValidFrom).Max(),
                intervals.Select(s=>s.Until).Append(basis.ValidTo).Min(),basis.RequiresValuationBeforePhysical,[]);
        },ct); }
        catch (OrderPriceCorrectionException e) when (e.Status is 412 or 422)
        {
            // 回滚未完成的登记后才输出 UNKNOWN，不能留下没有完整商业和技术依据的族。
            return Unknown(e.Message);
        }
    }
}
