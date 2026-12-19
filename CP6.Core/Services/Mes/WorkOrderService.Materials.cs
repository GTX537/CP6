using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using static CP6.Core.Services.Mes.MaterialValuesV1;

namespace CP6.Core.Services.Mes;

public partial class WorkOrderService
{
    private async Task<MaterialLineV1[]> PrepareObligations(OperationsAccessV1 access,
        OperationsAccessV1.NewWorkOrderBinding ticket, ExecutionIntentOriginal intent,
        WorkOrderManufacturingSnapshotV1 snapshot, ScopeAuthorizationLeaseV1 lease, Guid? portion, CancellationToken ct)
    {
        if (snapshot.Materials.Length == 0) return [];
        var expected = snapshot.Source.ExpectedScope;
        if (!access.OwnsContext(_db) || !ReferenceEquals(lease.Database, _db) ||
            lease.Transaction != _db.Database.CurrentTransaction?.TransactionId ||
            expected.TenantId != _db.CurrentTenantId || expected.EnvironmentId != lease.Snapshot.EnvironmentId ||
            expected.ActorId != access.ActorId || intent.ActorId != access.ActorId ||
            expected.EvidenceMode != _materialRuntime?.EvidenceMode || expected.EvidenceMode is not ("REAL" or "DEMO") ||
            snapshot.Source != intent.Request || ticket.Id != intent.Identity.ReservedRoot || ticket.Id != snapshot.RootId ||
            snapshot.Reservation.ReservedRoot != ticket.Id || snapshot.Reservation.ExecutionDigest != intent.Identity.RequestDigest ||
            snapshot.Reservation.Purpose != snapshot.Source.Purpose || !Exact(snapshot.Source.Site, EngineeringProductValuesV1.SiteOwner))
            throw IntakeMissing();
        var provider = _materialPlans ?? throw IntakeError("WORK_ORDER_MATERIAL_SOURCE_REQUIRED", 409);
        var batch = OperationsOwnerV1.Freeze(await provider.HoldAsync(_db, lease, intent.Identity, portion,
            OperationsOwnerV1.Freeze(snapshot), ct));
        if (batch == null || batch.TenantId != expected.TenantId || batch.EnvironmentId != expected.EnvironmentId ||
            batch.Mode != expected.EvidenceMode || batch.RootId != ticket.Id || batch.SourcePortionId != portion ||
            batch.IntentDigest != intent.Identity.RequestDigest) throw IntakeMissing();
        var lines = BindMaterialLines(snapshot, batch.Lines);
        await MaterialLedgerV1.HoldSources(_db, lines, ct);
        await provider.ConfirmAsync(_db, lease, OperationsOwnerV1.Freeze(batch), ct);
        access.AtCommit(async t =>
        {
            await provider.ConfirmAsync(_db, lease, OperationsOwnerV1.Freeze(batch), t);
            await IntakeFence.ValidateAsync(lease, t);
            await MaterialLedgerV1.RequireCreated(_db, ticket.Id, lines, t);
        });
        return lines;
    }

    internal static MaterialLineV1[] BindMaterialLines(WorkOrderManufacturingSnapshotV1 snapshot, WorkOrderMaterialPlanV1[] plans)
    {
        static OrderPriceCorrectionException Missing() => IntakeError("WORK_ORDER_MATERIAL_BINDING_UNPROVEN", 409);
        if (plans is not { Length: > 0 and <= 2000 } || plans.Any(p => p == null) ||
            plans.DistinctBy(p => (p.OccurrenceId, p.OperationId)).Count() != plans.Length ||
            snapshot.Materials.Length != snapshot.Materials.DistinctBy(m => m.Occurrence.OccurrenceId).Count()) throw Missing();
        var result = new List<MaterialLineV1>();
        foreach (var material in snapshot.Materials)
        {
            var row = material.Occurrence;
            if (row.OccurrenceId == Guid.Empty || row.Applicability != "APPLIES" ||
                !Exact(material.Bom, EngineeringBomValuesV1.Owner) ||
                !Exact(material.Specification, QualitySpecificationValuesV1.Owner) ||
                !(Exact(row.ItemRef, EngineeringProductValuesV1.Owner) || Exact(row.ItemRef, EngineeringProductValuesV1.BusinessOwner)) ||
                row.UnitRef is not { } unit || unit.Owner != UomProfileValuesV1.Owner || unit.Id == Guid.Empty ||
                !Hex(unit.Digest) || !Text(unit.Version) || !Text(row.QuantityBasis) || Number(row.Quantity) <= 0 ||
                row.Loss != null && (Number(row.Loss) < 0 || !Text(row.LossBasis))) throw Missing();
            var positions = row.RoutingOccurrenceId is Guid op ? new[] { op } : material.OperationOccurrenceIds;
            var selected = plans.Where(p => p.OccurrenceId == row.OccurrenceId).ToArray();
            if (positions.Length == 0 || !positions.Order().SequenceEqual(selected.Select(p => p.OperationId).Order()))
                throw Missing();
            foreach (var plan in selected)
            {
                if (plan.OperationId == Guid.Empty || !material.OperationOccurrenceIds.Contains(plan.OperationId) ||
                    snapshot.Operations.Count(o => o.Operation.OccurrenceId == plan.OperationId &&
                        o.FrozenUse.OccurrenceId == plan.OperationId && o.FrozenUse.Routing == o.Routing) != 1 ||
                    plan.Bom != material.Bom || plan.Specification != material.Specification ||
                    plan.FrozenBindingDigest != Digest(material) || !Proof(plan.Allocation, "PLANNING") ||
                    !Proof(plan.DerivedObligation, "PLANNING") || !Proof(plan.DerivedOccurrence, "PLANNING") ||
                    !Proof(plan.SourceLineage, "PLANNING") || !Valid(plan.NeedNode, "PLANNING") ||
                    !Proof(plan.UnitBasis, "PLM") || !Proof(plan.Usage, "PLM") || !Proof(plan.Loss, "PLM") ||
                    !Proof(plan.StockMapping, "PLM") || plan.StockItem == null ||
                    !Proof(Evidence(plan.StockItem), EngineeringProductValuesV1.BusinessOwner) ||
                    !Guid.TryParseExact(plan.StockItem.Id, "D", out var productId) || productId == Guid.Empty ||
                    !RatioTerm(plan.StockNumerator) || !RatioTerm(plan.StockDenominator) ||
                    plan.StockUnit == null || !Text(plan.StockUnit.Id) || !Text(plan.StockUnit.Version) ||
                    !ValidScope(plan.Scope) || plan.Portions is not { Length: > 0 and <= 500 } ||
                    plan.Portions.Any(s => s == null || !Text(s.ShareKey) || s.Kind is not ("TRANSFERRED" or "RETAINED" or "PENDING") ||
                        !Proof(s.Origin, "PLANNING") || !Proof(s.Protection, "PLANNING") || s.Quantity == null ||
                        s.Quantity.UnitRef != plan.Planned?.UnitRef || Number(s.Quantity.Value) <= 0) ||
                    plan.Portions.DistinctBy(s => s.ShareKey).Count() != plan.Portions.Length ||
                    !ValidScope(plan.Scope with { Ranges = plan.Portions.Select(p => p.Range).ToArray() }) ||
                    !SameScope(plan.Scope, plan.Scope with { Ranges = plan.Portions.Select(p => p.Range).ToArray() }))
                    throw Missing();
                var supplied = EffectiveMaterial(material);
                var uom = new MatRef(supplied.Unit.Owner, supplied.Unit.Id.ToString("D"), supplied.Unit.Version);
                if (supplied.Item.Owner == EngineeringProductValuesV1.BusinessOwner &&
                    (productId != supplied.Item.Id || plan.StockItem.Digest != supplied.Item.Digest ||
                        plan.StockItem.Version != supplied.Item.Version) ||
                    plan.Planned?.UnitRef != uom || plan.Original?.UnitRef != uom ||
                    Number(plan.Planned.Value) <= 0 ||
                    plan.Portions.Where(s => s.Kind == "TRANSFERRED").Sum(s => Number(s.Quantity.Value)) != Number(plan.Planned.Value) ||
                    plan.Portions.Sum(s => Number(s.Quantity.Value)) != Number(plan.Original.Value)) throw Missing();
                // 原件保存整个用量与转换证据。新行和义务都在初次建单内分配，重放走原建单回执。
                result.Add(new(Guid.NewGuid(), Guid.NewGuid(), plan, material));
            }
        }
        if (plans.Length != result.Count) throw Missing();
        return result.ToArray();
    }

    internal static SubstitutionMaterialV1 EffectiveMaterial(WorkOrderMaterialBindingV1 material)
    {
        var row = material.Occurrence;
        if (material.Substitution is null && string.IsNullOrEmpty(row.SubstitutionRequirement))
            return new(row.ItemRef!, row.UnitRef!);
        var resolution = material.Substitution;
        if (resolution is not { Status: "MATCH", SelectedRuleId: Guid rule, Candidates: { } candidates } ||
            rule == Guid.Empty || !Exact(resolution.Catalogue, ConfigurationSubstitutionStoreV1.Owner) ||
            candidates.Count(c => c.RuleId == rule) != 1 ||
            candidates.Single(c => c.RuleId == rule) is not { Reason: "APPLICABLE", Consumption: [var supply] } ||
            supply.Material == null || !Exact(supply.Material.Item, EngineeringProductValuesV1.BusinessOwner) ||
            supply.Material.Unit.Owner != UomProfileValuesV1.Owner || !Hex(supply.Material.Unit.Digest) ||
            supply.Material.Unit.Id == Guid.Empty || !Text(supply.Material.Unit.Version) ||
            supply.LossPerUnitNumerator != "0" && !RatioTerm(supply.LossPerUnitNumerator) ||
            new[] { supply.PerUnitNumerator, supply.PerUnitDenominator, supply.LossPerUnitDenominator,
                supply.FromNumerator, supply.FromDenominator, supply.ToNumerator, supply.ToDenominator }
                .Any(n => !RatioTerm(n)))
            throw IntakeError("WORK_ORDER_SUBSTITUTION_UNPROVEN", 409);
        return supply.Material;
    }
}
