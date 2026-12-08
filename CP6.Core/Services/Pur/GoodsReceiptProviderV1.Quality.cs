using System.Data;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Wms;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using static CP6.Core.Services.Pur.GoodsReceiptWireV1;
using static CP6.Core.Services.Wms.InboundReceiptContractV1;

namespace CP6.Core.Services.Pur;

public sealed partial class GoodsReceiptProviderV1 : IQualityPurchaseSourceV1
{
    string IQualityPolicyPopulationSourceV1.SourceOwner => Producer;
    string IQualityPurchaseSourceV1.Producer => Producer;

    public static void Register(IServiceCollection services)
    {
        services.AddScoped(sp => new GoodsReceiptProviderV1(sp.GetRequiredService<CP6Context>(),
            sp.GetRequiredService<OperationsOwnerV1>(), sp.GetRequiredService<PurchaseOrderCommercialOwner>(),
            sp.GetServices<IGoodsReceiptProfessionalSourceV1>().SingleOrDefault()));
        services.AddScoped<IInboundReceiptSourceV1>(sp => sp.GetRequiredService<GoodsReceiptProviderV1>());
        services.TryAddScoped(sp => new InboundReceiptSourceRegistryV1(sp.GetServices<IInboundReceiptSourceV1>()));
        services.AddScoped<IQualityPolicyPopulationSourceV1>(sp => sp.GetRequiredService<GoodsReceiptProviderV1>());
    }

    Task<QualityPolicySourceCutV1?> IQualityPolicyPopulationSourceV1.ReadAuthorizedCurrentAsync(CP6Context context, Guid reader,
        Guid environmentId, string mode, EngineeringSourceRefV1 source, CancellationToken ct) =>
        ReadPopulation(context, reader, environmentId, mode, source, ct);

    private async Task<QualityPolicySourceCutV1?> ReadPopulation(CP6Context context, Guid actor, Guid environmentId,
        string mode, EngineeringSourceRefV1 source, CancellationToken ct)
    {
        if (source.Owner != Producer) return null;
        var leaf = await HoldQualityLeaf(context, actor, environmentId, mode, source.Id, null, ct);
        return leaf?.Population.Source == source ? leaf.Population : null;
    }

    async Task<QualityMappedSourceCutV1?> IQualityMappedSourceV1.HoldMappingAsync(CP6Context context, Guid actor,
        Guid environment, string mode, EngineeringSourceRefV1 source, string partKey, CancellationToken ct)
    {
        if (source.Owner != Producer || !Guid.TryParse(partKey, out var part) || source.Id != part) return null;
        var leaf = await HoldQualityLeaf(context, actor, environment, mode, source.Id, null, ct);
        return leaf?.Population.Source == source ? new(leaf.Population, leaf.Mapping, db.Database.CurrentTransaction!) : null;
    }

    async Task<PurchaseQualityBasisV1?> IQualityPurchaseSourceV1.HoldPurchaseAsync(CP6Context context, Guid actor, Guid environment,
        string mode, ReturnStockWireSourceV1 source, string partKey, CancellationToken ct)
    {
        if (source.Producer != Producer || source.SourceKind != GoodsReceiptWireV1.SourceKind ||
            !Guid.TryParse(source.DocumentId, out var receipt) || !Guid.TryParse(partKey, out var part) ||
            !Guid.TryParse(source.LineId, out var line) || part != line) return null;
        var leaf = await HoldQualityLeaf(context, actor, environment, mode, receipt, part, ct);
        return leaf != null && MatchesPurchaseSource(leaf.Mapping.Source, source) ? leaf.Commercial : null;
    }

    internal static bool MatchesPurchaseSource(ReturnStockWireSourceV1 canonical, ReturnStockWireSourceV1 source) =>
        Guid.TryParse(source.DocumentId, out var receipt) && Guid.TryParse(source.LineId, out var part) &&
        canonical == source with { DocumentId = receipt.ToString("D"), LineId = part.ToString("D") };

    private async Task<GoodsReceiptPolicyLeafV1?> HoldQualityLeaf(CP6Context context, Guid actor, Guid environment,
        string mode, Guid receiptId, Guid? part, CancellationToken ct)
    {
        // 采购原件披露沿用 PO／RFQ 的原生事务约束。Quality 的通用授权事务仍由其 Owner 管理。
        if (!ReferenceEquals(context, db) || mode != "REAL" || professional == null ||
            db.Database.CurrentTransaction?.GetDbTransaction().IsolationLevel != IsolationLevel.Serializable)
            return null;
        try
        {
            await RequireAction(actor, "query", ct);
            var cut = await store.Capture(ct);
            // 发布给 Quality 的原件以逐叶域定位，不能用当前 PO 总体补尾。
            if (part == null)
            {
                var byPart = await db.Database.SqlQuery<Guid>($"""
                    SELECT receipt_id AS "Value" FROM cp6_pur_gr_v1.slices
                    WHERE tenant_id={db.CurrentTenantId} AND id={receiptId}
                      AND writer_xid IS DISTINCT FROM pg_catalog.pg_current_xact_id_if_assigned()
                      AND pg_catalog.pg_visible_in_snapshot(writer_xid,cast({cut} AS pg_snapshot))
                    """).SingleOrDefaultAsync(ct);
                if (byPart == Guid.Empty) return null;
                part = receiptId;
                receiptId = byPart;
            }
            var receipt = await ReceiptForRead(receiptId, actor, cut, ct);
            if (receipt.Environment != environment) return null;
            var selected = receipt.Parts.SingleOrDefault(p => p.Id == part);
            if (selected == null) return null;
            await HoldRoots(receipt, ct);
            // 已发生 VOID 的范围必须由专业映射接续，旧全域不能冒充当前有效范围。
            if ((await store.Facts(receipt.Id, await store.Capture(ct), ct)).Any(f => f.Kind == "VOID")) return null;
            var basis = await professional.HoldQualitySourceAsync(db, actor, receipt, selected, ct);
            if (basis == null) return null;
            var domain = new EngineeringSourceRefV1(Producer, selected.Id, selected.Domain.Version, selected.Domain.Digest);
            var original = basis.Commercial.Original;
            if (basis.Population.TenantId != db.CurrentTenantId || basis.Population.EnvironmentId != environment ||
                basis.Population.Mode != mode || basis.Population.Source != domain ||
                basis.Population.Population.Domain != domain || basis.Population.Population.OccurredAt != receipt.OccurredAt ||
                basis.Mapping.Source != selected.Source || basis.Mapping.Domain != domain || basis.Mapping.Stage != "IQC" ||
                !Guid.TryParse(basis.Mapping.PartKey, out var mapped) || mapped != selected.Id ||
                Quantity(basis.Mapping.LocalExtent) != Quantity(selected.Quantity) ||
                Quantity(basis.Population.Population.PopulationQuantity) != Quantity(selected.Quantity) ||
                basis.Commercial.Tenant != db.CurrentTenantId || basis.Commercial.Environment != environment ||
                basis.Commercial.Mode != mode || !ReferenceEquals(basis.Commercial.Transaction, db.Database.CurrentTransaction) ||
                basis.Commercial.Source != domain || basis.Commercial.Control != basis.Population.Control ||
                original != original with { OperationId = receipt.Id.ToString("D"), ReceiptLineId = selected.Id.ToString("D"),
                    PoId = receipt.PoId.ToString("D"), PoRevisionId = receipt.PoRevisionId.ToString("D"), ItemKey = selected.Item,
                    SiteKey = receipt.Site, SupplierKey = receipt.Supplier, UomRef = selected.Unit, ReceiptSource = selected.Source,
                    PartKey = selected.Id.ToString("D"), At = receipt.OccurredAt } ||
                Quantity(original.ReceiptQuantity) != Quantity(selected.Quantity))
                return null;
            return basis;
        }
        catch (OrderPriceCorrectionException e) when (e.Status is 403 or 404) { return null; }
    }

    internal async Task<GoodsReceiptLeafV1> ReadPurchasePartWithinOwnerAsync(OperationsAccessV1 reader,
        Guid receipt, Guid part, CancellationToken ct)
    {
        var entry = await ReadGrant(db, reader, receipt, ct) ?? throw Hidden();
        return entry.Receipt.Parts.SingleOrDefault(line => line.Id == part) ?? throw Hidden();
    }

    internal Task<GoodsReceiptPolicyLeafV1?> HoldActualQualityBasisWithinOwnerAsync(OperationsAccessV1 reader,
        Guid environment, Guid receipt, Guid part, CancellationToken ct) =>
        HoldQualityLeaf(db, reader.ActorId, environment, "REAL", receipt, part, ct);
}
