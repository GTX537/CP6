using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Entity.DomainModels.Plm;
using static CP6.Core.Services.Mes.QualityEffectCoordinatesV1;
using static CP6.Core.Services.Mes.QualityPolicyRules;

namespace CP6.Core.Services.Mes;

internal sealed record WorkOrderQualityRequirementV1(EngineeringSourceRefV1 Snapshot, string PartKey, Guid OccurrenceId,
    EngineeringSourceRefV1 Site, EngineeringSourceRefV1 Baseline, EngineeringSourceRefV1 Configuration, string Purpose,
    Guid DispatchId, ReleaseUseRef UseAuthorization, QualityDeviationPathV1? Deviation, QualityRangeV1 Range, string ContextDigest);

public sealed partial class QualityPolicyOwnerV1
{
    internal async Task<string> PrepareWorkOrderObligationAsync(CP6Context transaction, OperationsAccessV1 caller,
        WorkOrderQualityRequirementV1 requirement, EngineeringSourceRefV1 control, CancellationToken ct)
    {
        RequireParticipant(transaction, caller);
        CurrentStore().RequireSourcePrefix();
        var reader = await caller.SourceAsync(OperationsOwnerV1.Quality, ct);
        var held = await HoldSourceMapping(reader, requirement.Snapshot, control, requirement.PartKey, ct);
        RequireWorkOrderBinding(held.Mapping, held.SourceCut.Population.Binding, requirement);
        var plan = await PlanMapping(reader, held.SourceCut.Population, held.Mapping, [requirement.Range], ct, createdWorkOrder: true);
        var selected = await DecideMapping(reader, plan, null, registerRequired: true, ct);
        return selected.OriginalDigest ?? throw Error(selected.Resolution.Reason ?? "WORK_ORDER_QUALITY_OBLIGATION_REQUIRED", 409);
    }

    // 只采用已有的质量决定。此入口在 WO 下达事务内保持全部目录及政策当前头。
    internal async Task HoldWorkOrderObligationsAsync(CP6Context transaction, OperationsAccessV1 caller,
        IReadOnlyList<WorkOrderQualityRequirementV1> requirements, CancellationToken ct)
    {
        RequireParticipant(transaction, caller);
        CurrentStore().RequireSourcePrefix();
        await ResourceGateStoreV1.RequireNoLocalWrites(db,
            ["cp6_quality_policy_v1.revisions", "cp6_quality_policy_v1.source_originals",
                "cp6_quality_policy_v1.family_cuts", "cp6_quality_policy_v1.task_contexts"], ct);
        var reader = await caller.SourceAsync(OperationsOwnerV1.Quality, ct);
        var resolved = new List<QualityResolutionOriginalV1>(requirements.Count);
        foreach (var requirement in requirements)
        {
            var original = await ReadResolutionOriginalAsync(transaction, caller, requirement.ContextDigest, ct)
                ?? throw Error("WORK_ORDER_QUALITY_OBLIGATION_REQUIRED", 409);
            var context = original.Context;
            RequireWorkOrderBinding(context.Mapping, context.Binding, requirement);
            if (context.Mapping.Origin is not { } origin || !Normalize(context.LocalRanges).SequenceEqual(Normalize([requirement.Range])))
                throw Error("QAP_SOURCE_MISMATCH", 409);
            var held = await HoldSourceMapping(reader, origin.Source, origin.Control, requirement.PartKey, ct);
            if (Digest(held.Mapping) != Digest(context.Mapping) ||
                Digest(held.SourceCut.Population.Binding) != Digest(context.Binding))
                throw Error("QAP_SOURCE_MISMATCH", 409);
            var population = Population(held.SourceCut.Population, held.Mapping, await Converter(reader, held.Mapping, ct));
            var current = await ResolveCurrent(reader, Store(), population, ct, planned: true);
            if (Digest(current) != Digest(original.Resolution)) throw Error("EXPECTED_MISMATCH", 409);
            resolved.Add(original);
        }

        var byDirectory = resolved.GroupBy(x => new QualityFamilyKeyV1(x.Context.Mapping.Domain, x.Context.Mapping.Stage))
            .OrderBy(group => group.Key.Domain.Owner, StringComparer.Ordinal).ThenBy(group => group.Key.Domain.Id)
            .ThenBy(group => group.Key.Stage, StringComparer.Ordinal).ToArray();
        foreach (var group in byDirectory)
            await CurrentStore().HoldDirectory(group.Key, false, ct);

        var catalog = resolved.Select(original => original.Resolution.Catalog).Distinct().ToArray();
        if (catalog.Length != 1) throw Error("EXPECTED_MISMATCH", 409);
        await HoldCatalog(reader, Store(), catalog[0], ct);
        foreach (var group in byDirectory)
        {
            var current = await ReadDirectory(reader, group.Key, null, ct);
            foreach (var (context, resolution) in group)
            {
                var family = current.Heads.SingleOrDefault(x => x.FamilyId == context.FamilyId);
                if (resolution.Mode == "REQUIRED" && resolution.Policy is not null && resolution.Plan is not null && family is not null &&
                    Covers(family.Ranges, context.CanonicalRanges) && family.Obligations.Any(obligation =>
                        obligation.Kind == "REQUIRED_INSPECTION" && Covers(obligation.Ranges, context.CanonicalRanges)))
                    continue;
                if (resolution.Mode is "NONE" or "EXEMPT" && resolution.Policy is not null && resolution.Ground is not null &&
                    family?.State == "REGISTERED_NO_TASK" && Covers(family.Ranges, context.CanonicalRanges) &&
                    !HasOpen(current, context.CanonicalRanges))
                    continue;
                throw Error("WORK_ORDER_QUALITY_OBLIGATION_REQUIRED", 409);
            }
        }
    }

    private static void RequireWorkOrderBinding(QualityEffectMappingV1 map, QualityTechnicalBindingV1 binding,
        WorkOrderQualityRequirementV1 requirement)
    {
        if (map.Origin?.Source != requirement.Snapshot || map.PartKey != requirement.PartKey ||
            (map.Stage, binding.Scope.Stage, binding.Scope.SourceKind) != ("IPQC", "IPQC", "OPERATION") ||
            binding.Scope.Operation != requirement.OccurrenceId || binding.Scope.Site != requirement.Site ||
            binding.Baseline != requirement.Baseline || binding.Scope.Configuration != requirement.Configuration ||
            binding.Scope.Purpose != requirement.Purpose || binding.DispatchId != requirement.DispatchId ||
            binding.UseAuthorization != requirement.UseAuthorization || !SameDeviation(map.Deviation, requirement.Deviation))
            throw Error("QAP_SOURCE_MISMATCH", 409);
    }

    private static bool SameDeviation(QualityDeviationPathV1? observed, QualityDeviationPathV1? expected)
    {
        if (observed is null || expected is null) return observed is null && expected is null;
        return observed.Reservation == expected.Reservation && observed.Seals.Length == expected.Seals.Length &&
            observed.Seals.ToHashSet().SetEquals(expected.Seals);
    }
}
