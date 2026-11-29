using System.Text.Json;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using static CP6.Core.Services.Plm.EngineeringProductStoreV1;
using static CP6.Core.Services.Plm.EngineeringProductValuesV1;
using static CP6.Core.Services.Plm.ToolAssociationStoreV1;

namespace CP6.Core.Services.Plm;

public sealed partial class ToolAssociationOwnerV1
{
    internal sealed record HeldAssociation(ToolAssociationSubjectV1 Subject, ToolAssociationApplicationV1 Application, ToolInstanceViewV1 Instance,
        ToolAssociationNativeEvidenceV1 Engineering, ToolAssociationNativeEvidenceV1 Physical);

    private sealed record ProcessScope(EngineeringSourceRefV1 Routing, Guid[] OccurrenceIds);
    private static readonly JsonSerializerOptions ScopeJson = new(EngineeringProductStoreV1.Json)
    {
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true
    };

    private static void RequireOperationScope(ToolAssociationScopeV1 scope, EngineeringSourceRefV1 routing,
        Guid occurrenceId, EngineeringRevisionRefV1? configuration)
    {
        // 原回执允许自然语言。仅在当轮签认的原文字段中读取准确引用，不从说明文字猜测适用范围。
        ProcessScope? process;
        EngineeringRevisionRefV1? approvedConfiguration;
        try
        {
            process = JsonSerializer.Deserialize<ProcessScope>(scope.ProcessApplicability, ScopeJson);
            approvedConfiguration = JsonSerializer.Deserialize<EngineeringRevisionRefV1>(scope.ConfigurationApplicability, ScopeJson);
        }
        catch (JsonException) { throw Error("TOOL_ASSOCIATION_OPERATION_SCOPE_REQUIRED", 503); }
        if (process?.Routing == null || process.OccurrenceIds is not { Length: > 0 } occurrences
            || occurrences.Contains(Guid.Empty) || approvedConfiguration == null || configuration == null)
            throw Error("TOOL_ASSOCIATION_OPERATION_SCOPE_REQUIRED", 503);
        if (process.Routing != routing || !occurrences.Contains(occurrenceId))
            throw Error("TOOL_ASSOCIATION_OPERATION_SCOPE_MISMATCH", 412);
        if (approvedConfiguration != configuration)
            throw Error("TOOL_ASSOCIATION_CONFIGURATION_SCOPE_MISMATCH", 412);
    }

    internal async Task<EngineeringSourceRefV1[]> AuthorizeCheckOriginal(OperationsAccessV1 root,
        EngineeringCheckToolBindingV1 binding, CancellationToken ct)
    {
        var access = await root.SourceAsync(OperationsOwnerV1.ToolInstance, ct);
        var store = new ToolAssociationStoreV1(db);
        await store.Fence(false, ct);
        var (subject, digest) = await store.Subject(binding.Association.Id, ct);
        var projection = await store.Projection(binding.Association.Id, Revision(binding.Association.Version), ct);
        var application = await store.ApplicationAtProjection(projection, ct);
        if (subject.Technical != binding.Tool || projection.SubjectDigest != digest || application?.ProjectionDigest != binding.Association.Digest)
            throw Error("TOOL_ASSOCIATION_ORIGINAL_UNAVAILABLE", 503);
        // 旧回执原件只需当前读者有权读取配对双方；决定是否仍有效由当前工序观察单独裁决。
        await PairCurrent(access, subject, false, ct);
        return [binding.Association, Ref(application.Engineering), Ref(application.Physical),
            new(subject.Native.Owner, subject.Native.Id, subject.Native.Version, subject.Native.Digest),
            new(subject.Physical.Owner, subject.Physical.Id, subject.Physical.Version, subject.Physical.Digest)];
        static EngineeringSourceRefV1 Ref(ToolAssociationDecisionRefV1 r) => new(r.Owner, r.Id, r.Version, r.Digest);
    }

    internal async Task<HeldAssociation> HoldForEngineeringCheck(OperationsAccessV1 root,
        EngineeringCheckToolBindingV1 binding, EngineeringProductRefV1 product, EngineeringSourceRefV1 routing,
        Guid occurrenceId, EngineeringRevisionRefV1? configuration, CancellationToken ct)
    {
        var access = await root.SourceAsync(OperationsOwnerV1.ToolInstance, ct);
        var store = new ToolAssociationStoreV1(db);
        await store.Fence(false, ct);
        var reference = binding.Association;
        var (subject, subjectDigest) = await store.Subject(reference.Id, ct);
        var projection = await store.Projection(reference.Id, Revision(reference.Version), ct);
        var pairCurrent = await PairCurrent(access, subject, false, ct);
        if (subject.Technical != binding.Tool || subject.Product != product || projection.SubjectDigest != subjectDigest
            || Digest(Encode(projection)) != reference.Digest)
            throw Error("TOOL_ASSOCIATION_INPUT_MISMATCH", 412);

        var head = await store.Projection(reference.Id, null, ct);
        if (head.Revision != projection.Revision || !pairCurrent)
            throw Error("TOOL_ASSOCIATION_SOURCE_CHANGED", 412);
        RequireOperationScope(subject.Scope, routing, occurrenceId, configuration);
        await Technical(access, binding.Tool, true, ct);
        var instance = await new ToolInstanceStoreV1(db).HoldExactAsync(access, subject.Physical, ct);
        var applied = await store.ApplicationAtProjection(projection, ct);
        if (projection.State != "CONFIRMED" || applied == null || applied.ProjectionDigest != reference.Digest
            || !await DecisionCurrent(access, subject, projection, projection.Engineering, EngineeringRole, true, ct)
            || !await DecisionCurrent(access, subject, projection, projection.Physical, PhysicalRole, true, ct))
            throw Error("TOOL_ASSOCIATION_PARTICIPANTS_REQUIRED", 503);
        void Effective()
        {
            var now = DateTimeOffset.UtcNow;
            if (now < subject.Scope.EffectiveFrom || now >= subject.Scope.EffectiveTo)
                throw Error("TOOL_ASSOCIATION_INTERVAL_CHANGED", 412);
        }
        Effective();
        access.AtCommit(async t =>
        {
            Effective();
            if ((await store.Projection(reference.Id, null, t)).Revision != projection.Revision)
                throw Error("TOOL_ASSOCIATION_SOURCE_CHANGED", 412);
        });
        return new(subject, applied, instance, (await store.NativeEvidence(applied.Engineering, ct)).Envelope,
            (await store.NativeEvidence(applied.Physical, ct)).Envelope);
    }
}
