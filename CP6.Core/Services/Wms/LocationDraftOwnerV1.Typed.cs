using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Wms;

// 独立启用 Owner 只在当前选择器、占用闭包和所有消费者 typed 能力均有准确原件时给出依据。
// 历史读取重核每份依据的当前普通读权。写入读取必须持有这些前驱的保护直到外层提交。
internal interface ILocationTypedEvidenceV1
{
    Task<LocationTypedEvidenceV1?> ReadOwnedAsync(OperationsAccessV1 access, EngineeringSourceRefV1 decision,
        bool forEffect, CancellationToken ct);
}

// 完整覆盖和去重由占用 Owner 在当前保护下证明，数量带原单位和指标，主数据不维护第二份余额。
internal sealed record LocationTypedOccupancyV1(EngineeringSourceRefV1 Reference, string MetricId,
    UomProfileRefV1 Unit, string Quantity);

internal sealed record LocationTypedEvidenceV1(Guid OperationId, Guid TenantId, Guid WarehouseId, Guid LocationId, Guid SiteId,
    string BusinessRevision, string ControlRevision, Guid SelectorId, string SelectorRevision,
    EngineeringSourceRefV1 Decision, EngineeringSourceRefV1 Rule, LocationTypedOccupancyV1 Occupancy,
    EngineeringSourceRefV1 ConsumerCapability);

internal sealed record LocationTypedResultV1(Guid OperationId, Guid WarehouseId, Guid LocationId, Guid SiteId,
    string BusinessRevision, string ControlRevision, EngineeringSourceRefV1 Decision, EngineeringSourceRefV1 Rule,
    Guid SelectorId, string SelectorRevision, EngineeringSourceRefV1 Dictionary, LocationRuleCapacityV1 Capacity,
    LocationTypedOccupancyV1 Occupancy, EngineeringSourceRefV1 ConsumerCapability)
{
    public string InitializationState => "READY_TYPED";
    public bool AdmissionGrant => false;
}

public sealed partial class LocationDraftOwnerV1
{
    private const string TypedOwner = "Main.Wms.LocationInitialization.Typed.v1";
    private const string TypedContract = "LOCATION-READY-TYPED/1";

    internal async Task<LocationTypedResultV1> EnlistTypedReadinessAsync(OperationsAccessV1 outer,
        Guid warehouse, Guid location, Guid operation, EngineeringSourceRefV1 decision,
        ILocationTypedEvidenceV1 source, OperationalCatalogueEvidenceAdapter catalogue, CancellationToken ct)
    {
        outer.RequireLocationTransaction(db,write:true);
        if (operation == Guid.Empty || !ValidReference(decision)) throw Error("LOCATION_TYPED_COMMAND_INVALID", 400);
        var read = await outer.SourceAsync(OperationsOwnerV1.Location, ct);
        var view = await Read(read, warehouse, location, ct);
        var journal = new MainOwnerOperationJournalV1(db);
        var bytes = MainOwnerOperationJournalV1.Encode(new { warehouse, location, decision });
        var original = await journal.Read(TypedOwner, operation, ct);
        if (original != null)
        {
            var result = await ReadOriginal(()=>DiscloseTyped(read, view, operation, original, source, catalogue, ct));
            if (!MainOwnerOperationJournalV1.Matches(original, bytes)) throw Error("ORIGINAL_OPERATION_INPUT_CONFLICT", 409);
            return result;
        }

        var edit = await outer.ActionAsync(OperationsOwnerV1.Location, "edit", ct);
        await edit.RequireLocationDraft(location, ct);
        await Fence(ct);
        var proof = await source.ReadOwnedAsync(read, decision, true, ct);
        if (proof == null) throw Error("LOCATION_TYPED_EVIDENCE_REQUIRED");
        if (proof.OperationId != operation) throw Error("LOCATION_TYPED_OPERATION_MISMATCH",409);
        if (!Bound(proof, view, decision) || proof.BusinessRevision != view.BusinessRevision
            || proof.ControlRevision != view.ControlRevision || view.InitializationState != "QUARANTINED")
            throw Error("LOCATION_TYPED_PREDECESSOR_CHANGED", 412);
        var (policy, capacity) = await ReadCapacity(read, proof, catalogue, true, ct);
        var saved = new LocationTypedResultV1(operation, warehouse, location, proof.SiteId, view.BusinessRevision,
            view.ControlRevision, decision, proof.Rule, proof.SelectorId, proof.SelectorRevision, policy, capacity,
            proof.Occupancy, proof.ConsumerCapability);
        await journal.Store(TypedOwner, TypedContract, operation, outer.ActorId, bytes, saved, [location],
            new { proof, saved, action = "location-ready-typed" }, ct);
        var changes = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_location_draft_v1.locations SET initialization_state='READY_TYPED'
            WHERE tenant_id={db.CurrentTenantId} AND warehouse_id={warehouse} AND id={location}
              AND initialization_state='QUARANTINED' AND business_revision={EngineeringProductValuesV1.Revision(view.BusinessRevision)}
              AND control_revision={EngineeringProductValuesV1.Revision(view.ControlRevision)}
            """, ct);
        if (changes != 1) throw Error("LOCATION_TYPED_PREDECESSOR_CHANGED", 412);
        return saved;
    }

    internal async Task<LocationTypedResultV1> ReadTypedOperationOwnedAsync(OperationsAccessV1 outer, Guid warehouse,
        Guid location, Guid operation, EngineeringSourceRefV1 decision, ILocationTypedEvidenceV1 source, OperationalCatalogueEvidenceAdapter catalogue,
        CancellationToken ct)
    {
        outer.RequireLocationTransaction(db);
        return await ReadOriginal(async () =>
        {
            var read = await outer.SourceAsync(OperationsOwnerV1.Location, ct);
            var view = await Read(read, warehouse, location, ct);
            var proof = await source.ReadOwnedAsync(read, decision, false, ct);
            if (proof == null || !Bound(proof, view, decision)) throw Hidden();
            var evidence = await ReadCapacity(read, proof, catalogue, false, ct);
            var original = await new MainOwnerOperationJournalV1(db).Read(TypedOwner, operation, ct) ?? throw Hidden();
            return DiscloseTyped(read, view, operation, original, proof, evidence);
        });
    }

    private async Task<LocationTypedResultV1> DiscloseTyped(OperationsAccessV1 read, LocationDraftViewV1 view,
        Guid operation, MainOwnerOperationJournalV1.Original original, ILocationTypedEvidenceV1 source,
        OperationalCatalogueEvidenceAdapter catalogue, CancellationToken ct)
    {
        var r = JsonSerializer.Deserialize<LocationTypedResultV1>(original.Result) ?? throw Hidden();
        var proof = await source.ReadOwnedAsync(read, r.Decision, false, ct);
        if (proof == null || !Bound(proof, view, r.Decision)) throw Hidden();
        return DiscloseTyped(read, view, operation, original, proof, await ReadCapacity(read, proof, catalogue, false, ct));
    }

    private static LocationTypedResultV1 DiscloseTyped(OperationsAccessV1 read, LocationDraftViewV1 view, Guid operation,
        MainOwnerOperationJournalV1.Original original, LocationTypedEvidenceV1 proof, (EngineeringSourceRefV1 Dictionary, LocationRuleCapacityV1 Capacity) evidence)
    {
        if (original.Actor != read.ActorId || original.Contract != TypedContract) throw Hidden();
        var r = JsonSerializer.Deserialize<LocationTypedResultV1>(original.Result) ?? throw Hidden();
        if (r.OperationId != operation || r.LocationId != view.Id || r.WarehouseId != view.WarehouseId
            || r.SiteId != view.SiteRef.Id || !original.Objects.SequenceEqual([view.Id])
            || proof.OperationId != operation || proof.Decision != r.Decision || proof.Rule != r.Rule || proof.SelectorId != r.SelectorId
            || proof.SelectorRevision != r.SelectorRevision || proof.Occupancy != r.Occupancy
            || proof.ConsumerCapability != r.ConsumerCapability || proof.BusinessRevision != r.BusinessRevision
            || proof.ControlRevision != r.ControlRevision || evidence.Dictionary != r.Dictionary || evidence.Capacity != r.Capacity) throw Hidden();
        return r;
    }

    private bool Bound(LocationTypedEvidenceV1 p, LocationDraftViewV1 view, EngineeringSourceRefV1 decision) =>
        p.TenantId == db.CurrentTenantId && p.LocationId == view.Id && p.WarehouseId == view.WarehouseId
        && p.SiteId == view.SiteRef.Id && p.Decision == decision && p.SelectorId != Guid.Empty
        && PositiveRevision(p.SelectorRevision)
        && ValidReference(p.Rule) && p.Occupancy != null && ValidReference(p.Occupancy.Reference) && ValidReference(p.ConsumerCapability);

    private static bool ValidReference(EngineeringSourceRefV1 r) => r != null && r.Id != Guid.Empty
        && EngineeringProductValuesV1.ValidText(r.Owner, 128) && EngineeringProductValuesV1.ValidText(r.Version, 64)
        && EngineeringProductValuesV1.ValidDigest(r.Digest);

    private async Task<(EngineeringSourceRefV1, LocationRuleCapacityV1)> ReadCapacity(OperationsAccessV1 read,
        LocationTypedEvidenceV1 proof, OperationalCatalogueEvidenceAdapter catalogue, bool current, CancellationToken ct)
    {
        var ruleAccess = await read.SourceAsync(OperationsOwnerV1.LocationRule, ct);
        var store = new LocationRuleStoreV1(db);
        var rule = await LocationRuleOwnerV1.ReadOwnedAsync(ruleAccess, store, proof.LocationId, proof.Rule.Id,
            EngineeringProductValuesV1.Revision(proof.Rule.Version), ct);
        if (rule.Reference != proof.Rule || rule.SelectorId != proof.SelectorId || rule.OriginalJson == null
            || rule.ReferenceBinding == null) throw current ? Error("LOCATION_TYPED_EVIDENCE_REQUIRED") : Hidden();
        var draft = JsonSerializer.Deserialize<LocationRuleOriginalV1>(rule.OriginalJson, EngineeringProductStoreV1.Json)!.Draft;
        if (draft.Capacity.Mode is not ("LIMITED" or "UNLIMITED")) throw current ? Error("LOCATION_TYPED_EVIDENCE_REQUIRED") : Hidden();
        var warehouseRead = await read.SourceAsync(OperationsOwnerV1.Warehouse, ct);
        var metric = (await catalogue.ReadCapacityMetricOwnedAsync(warehouseRead, proof.WarehouseId,
            new(draft.SelectorKey.MetricId, rule.ReferenceBinding.Policy, current), ct)).Evidence;
        if (metric == null) throw current ? Error("LOCATION_TYPED_DICTIONARY_UNAVAILABLE") : Hidden();
        var fact = proof.Occupancy;
        var unit = metric.Units.SingleOrDefault(x => x.Reference == fact.Unit);
        if (fact.MetricId != metric.Metric.Id || unit == null)
            throw current ? Error("LOCATION_TYPED_OCCUPANCY_UNPROVEN") : Hidden();
        var target = draft.Capacity.Mode == "LIMITED"
            ? metric.Units.SingleOrDefault(x => x.Profile.Code == draft.Capacity.UomRef!.Id && x.Reference.Version == draft.Capacity.UomRef.Version)
            : unit;
        if (target == null) throw current ? Error("LOCATION_TYPED_DICTIONARY_UNAVAILABLE") : Hidden();
        // 两个单位均取自上面获准的同一指标，使用 WP10-47 的原单位换算，不舍入。
        LocationRuleValuesV1.Quantity(fact.Quantity);
        var occupied = UomProfileValuesV1.ConvertExact(LocationRuleReferencesValuesV1.Quantity(fact.Quantity),
            unit.Profile, target.Profile);
        if (draft.Capacity.Mode == "LIMITED" && LocationRuleValuesV1.Quantity(occupied) > LocationRuleValuesV1.Quantity(draft.Capacity.Value))
            throw current ? Error("LOCATION_TYPED_CAPACITY_EXCEEDED") : Hidden();
        return (metric.Policy, draft.Capacity);
    }
}
