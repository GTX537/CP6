using System.Globalization;
using System.Text.Json.Serialization;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Plm;

namespace CP6.Core.Services.Mes;

// EXEC 以执行代次定位，OUTPUT 以产出或其原 QA 来源号定位。外部请求不能自带信封或名单。
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record IpqcSourceKeyV1(Guid RootId, string Kind, Guid SourceId, string Revision);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record IpqcResolveV1(Guid OperationId, IpqcSourceKeyV1 Source);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record IpqcBindV1(Guid OperationId, IpqcSourceKeyV1 Source, Guid ResolutionId, string ResolutionDigest);

public sealed record IpqcSourceV1(IpqcSourceKeyV1 Key, EngineeringSourceRefV1 Head, EngineeringSourceRefV1 Mapping,
    EngineeringSourceRefV1 Site, EngineeringSourceRefV1 Baseline, string Purpose, string OccurredAt,
    IpqcExecEnvelopeV1? Execution, IpqcActualPartV1[] Actuals, OutputQualitySourceV1? Output,
    OutputPopulationV1? OutputOriginal, OutputCoordinateV1[] Coordinates, byte[] OriginalBytes);
public sealed record IpqcResolutionV1(Guid OperationId, IpqcSourceV1 Source, QualityTaskContextV1 Context,
    QualityPolicyResolutionV1 Resolution, string OriginalDigest, IpqcPlanV1? PlanInstance, string Digest);
public sealed record IpqcSlotV1(string Id, string RequirementId, string MemberId, string PointId,
    string Episode, QualityRangeV1 Range);
// QAP 的单位只含标识与版本。EXEC/OUTPUT 原单位及摘要另随原始来源保留。
public sealed record IpqcUomV1(Guid Id, string Version);
public sealed record IpqcPopulationV1(string Schema, EngineeringSourceRefV1 DomainRef, EngineeringSourceRefV1 SourceContextRef,
    QualityRangeV1[] ScopeRanges, IpqcUomV1 UnitRef, string PopulationQuantity, string UnitKind,
    EngineeringSourceRefV1 MemberSetRef, bool Complete, EngineeringSourceRefV1? LotRef);
public sealed record IpqcInstructionV1(string RequirementId, string RuleKind, string? RequiredSampleCount,
    EngineeringSourceRefV1? SelectionSetRef, EngineeringSourceRefV1 MethodRef, EngineeringSourceRefV1 SpecificationRef,
    IpqcUomV1 MeasurementUnitRef, QualityRangeV1[] InferableRanges, EngineeringSourceRefV1[] InferenceConditions,
    bool MeasuredFactsPresent, bool DecisionPresent);
public sealed record IpqcPlanV1(string Schema, string Id, EngineeringSourceRefV1 ResolutionRef,
    EngineeringSourceRefV1 PolicyRef, EngineeringSourceRefV1 PlanRef, IpqcPopulationV1 Population,
    IpqcInstructionV1[] Instructions, string? SelectionSeed, string TaskOwner,
    EngineeringSourceRefV1 CanonicalPolicyVersionRef, DateTimeOffset CreatedAt);
public sealed record IpqcTaskV1(Guid Id, string Revision, string State, int Cycle, string FamilyId,
    IpqcSourceV1 Source, IpqcResolutionV1 Resolution, IpqcPlanV1 Plan, QualityPopulationV1 Population,
    QualityRequirementV1[] Requirements, QualitySamplingInstructionV1[] Roster, IpqcSlotV1[] Slots, string Digest);

internal sealed record IpqcAdmissionV1(IpqcSourceV1 Source, QualityPolicySourceCutV1 Cut,
    QualityEffectMappingV1 Mapping, QualityPolicyRefV1 Policy, QualityPolicyRefV1? Plan, QualityRequirementV1[] Requirements)
{
    internal QualityFamilyKeyV1 Family => new(Mapping.Domain, Mapping.Stage);
    internal QualityRangeV1[] Local => [new("0", Mapping.LocalExtent)];
}

internal static class IpqcIdentityV1
{
    // 投影的业务标识按证据种类区分。版本、内容和完整摘要另外校验，不把同号异义当成一个原件。
    internal static Guid Derive(string kind, Guid original, string? member = null) =>
        new(Convert.FromHexString(QualityPolicyRules.Digest(new { schema = "IPQC-ID-1", kind, original, member }))
            .AsSpan(0, 16), bigEndian: true);
}

internal static class IpqcPlanBuilderV1
{
    internal static IpqcPlanV1? Freeze(Guid operation, IpqcAdmissionV1 source, QualityTaskContextV1 context,
        QualityPolicyResolutionV1 resolution, string originalDigest)
    {
        if (resolution.Mode is "NONE" or "EXEMPT" && resolution.Ground != null) return null;
        if (resolution is not { Mode: "REQUIRED", Policy: { } policy, Plan: { } plan, Sampling: { Length: > 0 } samples })
            throw MaterialValuesV1.Error("UNSUPPORTED_PLAN", 422);
        var p = source.Cut.Population;
        var b = p.Binding;
        var unit = b.Scope.PopulationUnit;
        var version = context.DirectoryRevision.ToString(CultureInfo.InvariantCulture);
        var reference = new EngineeringSourceRefV1("QA-POL", IpqcIdentityV1.Derive("RESOLUTION", operation), version, originalDigest);
        var canonicalPolicy = QualityPolicyOwnerV1.IpqcReference("QA-POL", policy);
        var population = new IpqcPopulationV1("QAP-POPULATION-1", p.Domain,
            new("QA-POL", IpqcIdentityV1.Derive("CONTEXT", operation), version, QualityPolicyRules.Digest(context)), p.Ranges,
            new(unit.Id, unit.Version), p.PopulationQuantity, p.UnitKind, p.MemberSet, true, p.Lot);
        var instructions = new List<IpqcInstructionV1>();
        foreach (var rule in resolution.Instructions)
        {
            var r = source.Requirements.Single(x => x.Id == rule.RequirementId);
            var sample = samples.Single(x => x.RequirementId == r.Id);
            var selection = new EngineeringSourceRefV1("QA-POL", IpqcIdentityV1.Derive("SELECTION", operation, r.Id),
                version, QualityPolicyRules.Digest(sample));
            // 代码型全检按总体计件，保留规格中无数值单位的原要求。推断条件完全取自已批准规则。
            var measurement = r.Unit ?? unit;
            instructions.Add(new(r.Id, rule.Kind, sample.RequiredCount?.ToString(CultureInfo.InvariantCulture),
                sample.Members.Length == 0 ? null : selection, rule.Method ?? r.StandardDocument, b.Specification,
                new(measurement.Id, measurement.Version), p.Ranges,
                new[] { rule.SamplingTable, rule.Homogeneity }.OfType<EngineeringSourceRefV1>().ToArray(), false, false));
        }
        var seeds = samples.Select(s => s.Seed).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
        return new("QAP-PLAN-INSTANCE-1", operation.ToString("D"), reference, canonicalPolicy,
            QualityPolicyOwnerV1.IpqcReference("QA-PLAN", plan), population, instructions.ToArray(),
            seeds is [var seed] ? seed : null, IpqcParticipantV1.TaskOwner, canonicalPolicy, DateTimeOffset.UtcNow);
    }

    internal static IpqcSlotV1[] Slots(Guid task, QualityPopulationV1 population, QualityPolicyResolutionV1 decision)
    {
        if (decision is not { Mode: "REQUIRED", Policy: not null, Plan: not null, Sampling: { Length: > 0 } roster } ||
            roster.Length != decision.Instructions.Length) throw MaterialValuesV1.Error("UNSUPPORTED_PLAN", 422);
        var expected = QualityPolicyOwnerV1.Sample(population, decision.Plan, decision.Instructions);
        if (!MaterialValuesV1.Equal(roster, expected)) throw MaterialValuesV1.Error("MEMBER_SET_INCOMPLETE", 422);
        var slots = new List<IpqcSlotV1>();
        foreach (var rule in decision.Instructions)
        {
            var sample = roster.Single(r => r.RequirementId == rule.RequirementId);
            if (sample.Kind != rule.Kind || sample.MeasuredFactsPresent || sample.DecisionPresent)
                throw MaterialValuesV1.Error("UNSUPPORTED_PLAN", 422);
            // 当前模板只有文档引用，没有已登记的测点清单，不能把模板号当作测点。
            if ((rule.Kind, rule.Selection) is not (("FULL_COUNT", "ALL") or ("COUNT_TABLE", "CANONICAL_HASH_ORDER")))
                throw MaterialValuesV1.Error("UNSUPPORTED_PLAN", 422);
            foreach (var member in sample.Members)
            {
                var id = QualityPolicyRules.Digest(new { task, rule.RequirementId, member.MemberId, point = "1", episode = "1" });
                slots.Add(new(id, rule.RequirementId, member.MemberId, "1", "1", member.Range));
            }
        }
        if (slots.Count == 0 || slots.DistinctBy(s => s.Id).Count() != slots.Count)
            throw MaterialValuesV1.Error("UNSUPPORTED_PLAN", 422);
        return slots.ToArray();
    }
}
