using System.Globalization;
using System.Text.Json;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Entity.DomainModels.Mes;
using CP6.Entity.DomainModels.Plm;
using CP6.Entity.DTOs.Mes;

namespace CP6.Core.Services.Mes;

public partial class WorkOrderService
{
    private async Task<(WorkOrderManufacturingSnapshotV1 Snapshot, WorkOrderDto Header)> FreezeIntake(
        OperationsAccessV1 access, ReleaseReservationAdmission approval, DeviationClaimReceipt? deviation,
        WorkOrderSubstitutionSelectionV1[] substitutions, CancellationToken ct)
    {
        var intent = approval.Intent;
        var request = intent.Request;
        var reservation = approval.Original;
        var baseline = await IntakeBaselines.Source(access, request.Baseline, current: false, ct);
        var frozen = baseline.Original;
        var check = frozen.Check;
        if (frozen.Manifest.Digest != request.TechnicalManifestDigest || check.State != "PASS"
            || frozen.OutputRelations is not { } output || check.Command.Operations is not { Length: > 0 } uses)
            throw IntakeError("WORK_ORDER_ENGINEERING_UNPROVEN", 409);

        var cutId = await new ConfigurationSubstitutionStoreV1(_db).Snapshot(ct);
        var cut = new EngineeringSourceCutV1(_db, cutId);
        var revision = Ref(frozen.Command.Revision);
        await RequireCut(cut, EngineeringVersionSourceV1.Revision, revision, ct);
        await RequireCut(cut, EngineeringVersionSourceV1.Site, request.Site, ct);
        foreach (var pin in check.Sources.DistinctBy(p => p.Reference))
        {
            var kind = pin.NativeSchema switch
            {
                "cp6_configuration_rule_v1" => EngineeringVersionSourceV1.Configuration,
                "cp6_engineering_bom_v1" => EngineeringVersionSourceV1.Bom,
                "cp6_engineering_routing_v1" => EngineeringVersionSourceV1.Routing,
                "cp6_engineering_product_v1" when pin.Reference.Owner == EngineeringProductValuesV1.Owner => EngineeringVersionSourceV1.EngineeringProduct,
                "cp6_engineering_product_v1" => EngineeringVersionSourceV1.Mapping,
                "cp6_product_identity_v1" => EngineeringVersionSourceV1.CommercialProduct,
                "cp6_uom_profile_v1" => EngineeringVersionSourceV1.UomProfile,
                "cp6_physical_site_identity_v1" => EngineeringVersionSourceV1.Site,
                _ => (EngineeringVersionSourceV1?)null
            };
            if (kind.HasValue) await RequireCut(cut, kind.Value, pin.Reference, ct);
        }

        var outputPin = Pin(check, output, "Main.Plm.EngineeringOutputRelationsSource/1");
        using var outputSource = JsonDocument.Parse(outputPin.OriginalJson);
        var relation = DecodeFrozen<OutputRelationsOriginalV1>(outputSource.RootElement.GetProperty("versionOriginalJson").GetString()!);
        var manufacturing = DecodeFrozen<EngineeringManufacturingStoredV1>(relation.ManufacturingOriginal).Body;
        var route = DecodeFrozen<EngineeringRoutingStoredV1>(
            Pin(check, manufacturing.RoutingRef, "cp6_engineering_routing_v1").OriginalJson).Body;
        var bom = DecodeFrozen<EngineeringBomStoredV1>(
            Pin(check, manufacturing.MbomRef, "cp6_engineering_bom_v1").OriginalJson).Body;
        var product = DecodeFrozen<EngineeringProductStoredV1>(
            Pin(check, Ref(reservation.Technical.Product), "cp6_engineering_product_v1").OriginalJson).Product;
        return await AssembleIntake(intent, reservation, deviation, revision, cut.Snapshot, baseline.OriginalJson,
            manufacturing, route, bom, relation.Body.Inputs, uses, product, substitutions,
            (occurrence, selection) => ResolveIntakeSubstitution(access, cut, request.Site, manufacturing.MbomRef,
                frozen, occurrence, selection, ct));
    }

    // 上游给出已固定的工程组成和专业解析。材料发生、消耗点、工序和快照身份由 WO 构造。
    internal static async Task<(WorkOrderManufacturingSnapshotV1 Snapshot, WorkOrderDto Header)> AssembleIntake(
        ExecutionIntentOriginal intent, ReleaseReservationReceipt reservation, DeviationClaimReceipt? deviation,
        EngineeringSourceRefV1 revision, string engineeringCut, string baselineOriginal,
        EngineeringManufacturingBodyV1 manufacturing, EngineeringRoutingBodyV1 route, EngineeringBomBodyV1 bom,
        OutputInputProofV1[] specifications, EngineeringCheckOperationInputV1[] uses, EngineeringProductInputV1 product,
        WorkOrderSubstitutionSelectionV1[] substitutions,
        Func<BomOccurrenceV1, WorkOrderSubstitutionSelectionV1, Task<SubstitutionResolutionV1>> resolve)
    {
        var request = intent.Request;
        var reviewed = uses.ToDictionary(use => (use.Routing, use.OccurrenceId));
        var occurrences = route.Operations.Where(op => op.Applicability == "APPLIES").OrderBy(op => op.SemanticOrder)
            .Select(op => new WorkOrderOperationOccurrenceV1(manufacturing.RoutingRef, op,
                reviewed.TryGetValue((manufacturing.RoutingRef, op.OccurrenceId), out var originalUse)
                    ? originalUse : throw IntakeError("WORK_ORDER_OCCURRENCE_UNPROVEN", 409))).ToArray();
        var operationIds = occurrences.Select(x => x.Operation.OccurrenceId).ToHashSet();
        if (occurrences.Length == 0 || reservation.Shares.Any(s => !operationIds.Contains(s.Limit.OccurrenceId))
            || occurrences.Any(x => x.Operation.DependsOn.Any(p => !operationIds.Contains(p))))
            throw IntakeError("WORK_ORDER_OCCURRENCE_UNPROVEN", 409);

        var selected = substitutions.ToDictionary(x => x.OccurrenceId);
        var materialBindings = new List<WorkOrderMaterialBindingV1>();
        foreach (var occurrence in bom.Occurrences.Where(o => o.Applicability == "APPLIES").OrderBy(o => o.SemanticOrder))
        {
            var mapping = manufacturing.Mappings.Where(m => m.MbomOccurrenceIds.Contains(occurrence.OccurrenceId))
                .SelectMany(m => m.OperationOccurrenceIds).Distinct().Order().ToArray();
            if (occurrence.ItemRef == null || occurrence.UnitRef == null || occurrence.Quantity == null
                || mapping.Any(id => !operationIds.Contains(id))
                || occurrence.RoutingOccurrenceId is { } operation && !mapping.Contains(operation))
                throw IntakeError("WORK_ORDER_MATERIAL_BINDING_UNPROVEN", 409);
            var resolution = selected.Remove(occurrence.OccurrenceId, out var selection)
                ? await resolve(occurrence, selection)
                : null;
            if (resolution == null && !string.IsNullOrEmpty(occurrence.SubstitutionRequirement))
                throw IntakeError("WORK_ORDER_SUBSTITUTION_REQUIRED", 409);
            var spec = specifications.SingleOrDefault(x => x.OccurrenceId == occurrence.OccurrenceId);
            if (spec is null || mapping.Length == 0 || manufacturing.SiteRef != request.Site || bom.SiteRef != request.Site
                || bom.RoutingRef != manufacturing.RoutingRef || route.SiteRef != request.Site)
                throw IntakeError("WORK_ORDER_MATERIAL_BINDING_UNPROVEN", 409);
            materialBindings.Add(new(manufacturing.MbomRef, occurrence, mapping, resolution, spec.Specification));
        }
        if (selected.Count > 0) throw IntakeError("WORK_ORDER_MATERIAL_BINDING_UNPROVEN", 409);

        if (product.Code.Length > 20 || product.Name.Length > 100
            || occurrences.Any(o => o.Operation.ProcessCode.Length > 10 || o.Operation.Name.Length > 100))
            throw IntakeError("WORK_ORDER_PROJECTION_UNAVAILABLE", 409);
        var quantity = decimal.Parse(request.ScopeTo, CultureInfo.InvariantCulture) -
            decimal.Parse(request.ScopeFrom, CultureInfo.InvariantCulture);
        var header = new WorkOrderDto
        {
            ProductCd = product.Code,
            ProductName = product.Name,
            ProductionQty = quantity,
            Status = WorkOrderStatus.Draft,
            Processes = ProjectIntakeProcesses(occurrences, quantity)
        };
        var snapshot = new WorkOrderManufacturingSnapshotV1(Guid.NewGuid(), intent.Identity.ReservedRoot, engineeringCut,
            request, reservation, deviation, revision, Ref(reservation.Configuration), baselineOriginal,
            occurrences, materialBindings.ToArray());
        return (snapshot, header);
    }

    private static List<WorkOrderProcessDto> ProjectIntakeProcesses(WorkOrderOperationOccurrenceV1[] occurrences, decimal quantity) =>
        occurrences.Select((o, index) => new WorkOrderProcessDto
        {
            ProcessCd = o.Operation.ProcessCode,
            TaskCd = (index + 1).ToString(CultureInfo.InvariantCulture),
            ProcessName = o.Operation.Name,
            SortOrder = o.Operation.SemanticOrder,
            PlanQty = quantity
        }).ToList();

    private Task<SubstitutionResolutionV1> ResolveIntakeSubstitution(OperationsAccessV1 access,
        EngineeringSourceCutV1 cut, EngineeringSourceRefV1 site, EngineeringSourceRefV1 bom,
        EngineeringBaselineOriginalV1 baseline, BomOccurrenceV1 occurrence, WorkOrderSubstitutionSelectionV1 selection,
        CancellationToken ct)
    {
        var configuration = baseline.Revision.Draft.Configuration?.Input;
        if (_intakeConfigurations is null || configuration?.RuleRef is not { } rule)
            throw IntakeError("WORK_ORDER_SUBSTITUTION_REQUIRED", 409);
        var demand = new SubstitutionDemandV1(bom, occurrence.OccurrenceId, new(occurrence.ItemRef!, occurrence.UnitRef!));
        return _intakeConfigurations.AdoptResolution(access, cut, selection.ResolutionOperationId, rule, demand,
            site, configuration.Options, occurrence.Quantity!, ct);
    }

    private static EngineeringSourceRefV1 Ref(EngineeringRevisionRefV1 reference) =>
        new(reference.Owner, reference.Id, reference.Version, reference.Digest);

    private static EngineeringSourceRefV1 Ref(ReleaseUseRef reference) =>
        new(reference.Owner, reference.Id, reference.Version, reference.Digest);

    private static EngineeringSourcePinV1 Pin(EngineeringCheckRunV1 check, EngineeringSourceRefV1 reference, string schema) =>
        check.Sources.FirstOrDefault(p => p.Reference == reference && p.NativeSchema == schema)
        ?? throw IntakeError("WORK_ORDER_ENGINEERING_UNPROVEN", 409);

    private static T DecodeFrozen<T>(string original) where T : class =>
        JsonSerializer.Deserialize<T>(original, EngineeringProductStoreV1.Json)
        ?? throw IntakeError("WORK_ORDER_ENGINEERING_UNPROVEN", 409);

    private static async Task RequireCut(EngineeringSourceCutV1 cut, EngineeringVersionSourceV1 kind,
        EngineeringSourceRefV1 reference, CancellationToken ct)
    {
        if (!long.TryParse(reference.Version, NumberStyles.None, CultureInfo.InvariantCulture, out var exact)
            || await cut.Latest(kind, reference.Id, ct) != exact)
            throw IntakeError("WORK_ORDER_ENGINEERING_CHANGED", 412);
    }
}
