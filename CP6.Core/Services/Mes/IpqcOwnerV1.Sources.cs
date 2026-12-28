using System.Globalization;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Space;
using CP6.Core.Services.Wms;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Mes.MaterialValuesV1;

namespace CP6.Core.Services.Mes;

public sealed partial class IpqcOwnerV1
{
    private async Task<IpqcAdmissionV1> Source(OperationsAccessV1 access, IpqcSourceKeyV1 key, bool current, CancellationToken ct)
    {
        if (key.SourceId == Guid.Empty || !Version(key.Revision)) throw Hidden();
        await ResourceGateStoreV1.RequireNoLocalWrites(db,
            ["cp6_mes_exec_v1.events", "cp6_mes_wo_exec_v1.decisions", "cp6_mes_output_v1.outputs",
             "cp6_quality_policy_v1.revisions", "cp6_quality_policy_v1.task_contexts",
             "cp6_quality_policy_v1.source_originals","cp6_quality_policy_v1.family_cuts"], ct);
        var source = key.Kind switch
        {
            "EXEC" => await Operation(access, key, current, ct),
            "OUTPUT" => await Output(access, key, current, ct),
            _ => throw Hidden()
        };
        participant.Admit(access, source, current);
        return source;
    }

    private async Task<IpqcAdmissionV1> Operation(OperationsAccessV1 access, IpqcSourceKeyV1 key, bool current, CancellationToken ct)
    {
        var chain = await execution.HoldIpqcChain(access, key.RootId, key.SourceId, key.Revision, current, ct);
        var r = chain.Last;
        var s = chain.Snapshot;
        var mapping = chain.Start.ScopeMapping!;
        var projection = runtime.EvidenceMode == "DEMO" && ReleaseProjection != null
            ? ReleaseProjection(chain, key) : await ReleaseBinding(access, chain, ct);
        var (b, policy, plan, site, purpose, deviation, requiresRelease) = projection;
        if (mapping.UnitRef != b.Scope.PopulationUnit) throw Error("UNIT_NOT_EXACT");
        var envelope = ProductionExecutionOwnerV1.SignIpqc(chain, policy);
        var bytes = Bytes(envelope);
        var head = new EngineeringSourceRefV1(IpqcParticipantV1.Issuer, key.SourceId, key.Revision, Hash(bytes));
        var map = new EngineeringSourceRefV1(IpqcParticipantV1.Issuer, IpqcIdentityV1.Derive("MAPPING", mapping.Registration.Id),
            mapping.Registration.Version, Digest(mapping));
        var report = chain.Reports[^1];
        var source = new IpqcSourceV1(key, head, map, site, s.Source.Baseline, purpose, r.OccurredAt,
            envelope, report.Parts, null, null, [], bytes);
        var admission = await PreparePopulation(access, source, b, policy, plan,
            report.Scope.Ranges.Select(p => new QualityRangeV1(p.From, p.To)).ToArray(), r.ActualId,
            deviation, ct);
        return requiresRelease ? admission : admission with
        {
            Cut = admission.Cut with { Population = admission.Cut.Population with { RequiresReleaseUse = false } }
        };
    }

    internal sealed record ReleaseBindingV1(QualityTechnicalBindingV1 Binding, QualityPolicyRefV1 Policy,
        QualityPolicyRefV1? Plan, EngineeringSourceRefV1 Site, string Purpose, QualityDeviationPathV1? Deviation,
        bool RequiresRelease);

    // 隔离演示可提供模拟下达的映射。真实模式只接受已提交的下达上下文。
    internal Func<IpqcExecutionChainV1, IpqcSourceKeyV1, ReleaseBindingV1>? ReleaseProjection { get; init; }

    private async Task<ReleaseBindingV1> ReleaseBinding(OperationsAccessV1 access, IpqcExecutionChainV1 chain, CancellationToken ct)
    {
        var r = chain.Last;
        var s = chain.Snapshot;
        var stored = await new QualityCurrentStoreV1(db, fence.EnvironmentId, runtime.EvidenceMode).Context(r.Scope.QualityDigest, ct);
        if (stored == null) throw Error("QUALITY_POLICY_UNKNOWN");
        var original = await quality.ReadResolutionOriginalAsync(db, access, r.Scope.QualityDigest, ct) ?? throw Hidden();
        var context = original.Context;
        var b = context.Binding;
        var root = new WorkOrderReleaseRootV1(s.RootId, s.Id, r.Scope.SnapshotDigest, []);
        if (context.Mapping.Origin?.Source != WorkOrderReleaseIdentityV1.Snapshot(root) ||
            context.Mapping.PartKey != WorkOrderReleaseIdentityV1.Occurrence(s.RootId, s.Id, r.Scope.OccurrenceId) ||
            context.Mapping.Stage != "IPQC" || b.Scope.Stage != "IPQC" || b.Scope.SourceKind != "OPERATION" ||
            b.Scope.Operation != r.Scope.OccurrenceId || b.Scope.Site != s.Source.Site || b.Baseline != s.Source.Baseline ||
            b.Scope.Configuration != s.Configuration || b.Scope.Purpose != s.Source.Purpose ||
            !QualityPolicyOwnerV1.MatchesIpqcRelease(b, s) ||
            original.Resolution.Policy is not { } policy) throw Error("QUALITY_POLICY_UNKNOWN");
        return new(b, policy, original.Resolution.Plan, s.Source.Site, s.Source.Purpose, context.Mapping.Deviation, true);
    }

    private async Task<IpqcAdmissionV1> Output(OperationsAccessV1 access, IpqcSourceKeyV1 key, bool current, CancellationToken ct)
    {
        var reader = await access.ActionAsync(OperationsOwnerV1.Production, "output.read", ct);
        await reader.RequireWorkOrderIdentity(key.RootId, ct);
        reader.AtCommit(t => reader.RequireWorkOrderIdentity(key.RootId, t));
        if (key.Revision != "1") throw Hidden();
        var aliases = await db.Database.SqlQuery<Guid>($"""
            SELECT output_id AS "Value" FROM cp6_mes_output_v1.outputs
            WHERE tenant_id={db.CurrentTenantId} AND environment_id={fence.EnvironmentId} AND root_id={key.RootId}
                AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
                AND (output_id={key.SourceId} OR (convert_from(body,'UTF8')::jsonb->'quality'->>'sourceKey')::uuid={key.SourceId})
            """).ToArrayAsync(ct);
        if (aliases is not [var id]) throw Hidden();
        var actor = await db.Database.SqlQuery<Guid>($"""
            SELECT c.actor_id AS "Value" FROM cp6_mes_output_v1.outputs o
            JOIN cp6_mes_output_v1.commands c USING(tenant_id,environment_id,root_id,operation_id,execution_id)
            WHERE o.tenant_id={db.CurrentTenantId} AND o.output_id={id} AND o.root_id={key.RootId}
                AND o.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned() AND c.writer_xid=o.writer_xid
            """).SingleAsync(ct);
        var ledger = new FinalOutputLedgerV1(db);
        var output = await ledger.Read(key.RootId, id, actor, ct);
        var fact = output.Fact;
        var chain = await execution.HoldIpqcChain(access, key.RootId, fact.Fact.Id, fact.Fact.Version, current, ct, output: true);
        if (!Equal(chain.Last, fact)) throw Unavailable();
        await ledger.Hold("source", fact.IdentityDomain, ct);
        var q = output.Quality;
        var binding = q.Binding;
        ValidateFirstOutput(q);
        if (q.Policy is not { } proof || FinalOutputLedgerV1.Inspection(output) is not { } envelope)
            throw Error("QUALITY_POLICY_UNKNOWN");
        if (binding.Tenant != db.CurrentTenantId || binding.Environment != fence.EnvironmentId || binding.Mode != runtime.EvidenceMode ||
            proof.Binding != binding || binding.Root != key.RootId || binding.Actor != actor ||
            binding.Candidate != output.Candidate.Basis || binding.TechnicalOutput != output.Candidate.OutputId ||
            binding.Generation != fact.Fact.Id || binding.IdentityDomain != fact.IdentityDomain || binding.ActualId != fact.ActualId ||
            binding.Site != chain.Snapshot.Source.Site || binding.Baseline != chain.Snapshot.Source.Baseline ||
            binding.Configuration != chain.Snapshot.Configuration || binding.Purpose != fact.Scope.Purpose ||
            binding.CoverageDigest != Digest(output.Coordinates) || Number(binding.Range.From) != 0 ||
            Number(binding.Range.To) != Number(output.Quantity) || Number(output.Quantity) != Number(fact.Good))
            throw Unavailable();
        var bytes = Bytes(envelope);
        await ledger.RequireDelivery(id, "QA", bytes, ct);
        var original = await quality.IpqcOutputOriginal(access, proof, ct);
        var selected = QualityPolicyOwnerV1.SelectIpqcOutputBinding(original.Bindings, binding, chain.Snapshot)
            ?? throw Error("PURPOSE_UNPROVEN");
        var head = new EngineeringSourceRefV1(IpqcParticipantV1.Issuer, q.SourceKey, q.Revision, Hash(bytes));
        var map = new EngineeringSourceRefV1(IpqcParticipantV1.Issuer, IpqcIdentityV1.Derive("MAPPING", id), q.Revision, Digest(q));
        var source = new IpqcSourceV1(key with { SourceId = id }, head, map, binding.Site, binding.Baseline, binding.Purpose,
            fact.OccurredAt, null, [], envelope, q, output.Coordinates, bytes);
        if (chain.Snapshot.Deviation != null) throw Error("DEV_CLAIM_NOT_CONFIRMED");
        return await PreparePopulation(access, source, selected, original.Policy, original.Plan,
            [new("0", Format(Number(output.Quantity)))], fact.ActualId, null, ct);
    }

    internal static void ValidateFirstOutput(OutputPopulationV1 q)
    {
        if (q.ReceiptMappings == null || q.ReceiptMappings.Any(m => m?.ReceiptSubject?.ReceiptSource == null ||
            !Text(m.ReceiptSubject.ReceiptLineKey) || m.ReceiptSubject.Range == null))
            throw Error("RECEIPT_SUBJECT_REQUIRED");
        if (q.SourceKey == Guid.Empty || q.Revision != "1" || q.ReceiptMappings.Length != 0)
            throw Error("UNSUPPORTED_MAPPING_REVISION");
    }

    internal async Task<IpqcAdmissionV1> PreparePopulation(OperationsAccessV1 access, IpqcSourceV1 source,
        QualityTechnicalBindingV1 binding, QualityPolicyRefV1 policy, QualityPolicyRefV1? plan,
        QualityRangeV1[] ranges, Guid actual, QualityDeviationPathV1? deviation, CancellationToken ct)
    {
        var unit = binding.Scope.PopulationUnit;
        var sites = await access.SourceAsync(OperationsOwnerV1.PhysicalSite, ct);
        var site = await PhysicalSiteIdentityReaderV1.ReadOwnedAsync(db, sites, source.Site.Id, ct,
            EngineeringProductValuesV1.Revision(source.Site.Version));
        if (site.Reference != source.Site) throw Hidden();
        var kind = await quality.IpqcUnitKind(access, unit, ct);
        if (source.OutputOriginal?.Policy is { } proof && proof.UnitKind != kind) throw Error("UNIT_NOT_EXACT");
        var canonical = QualityEffectCoordinatesV1.Normalize(ranges);
        var domain = new EngineeringSourceRefV1(IpqcParticipantV1.Issuer, IpqcIdentityV1.Derive("DOMAIN", source.Head.Id), "1",
            Digest(new { source.Key.RootId, source.Key.Kind, source.Head.Id, actual, unit, binding.Scope.Stage }));
        var segments = new List<QualityMapSegmentV1>();
        decimal cursor = 0;
        foreach (var range in canonical)
        {
            var from = Number(range.From);
            var to = Number(range.To);
            var end = cursor + (to - from);
            segments.Add(new(new(Format(cursor), Format(end)), range));
            cursor = end;
        }
        var coordinates = source.Execution == null ? source.Coordinates : source.Actuals.Select(p =>
            new OutputCoordinateV1(new(p.PhysicalFrom, p.PhysicalTo), new(p.From, p.To), new(p.From, p.To))).ToArray();
        var roster = kind == "DISCRETE" ? PhysicalMembers(actual, source.Head, coordinates, canonical) : [];
        var membership = QualityPolicyOwnerV1.Membership(roster);
        var set = new EngineeringSourceRefV1(IpqcParticipantV1.Issuer, IpqcIdentityV1.Derive("MEMBER_SET", source.Head.Id), source.Head.Version,
            Digest(new { source.Head, source.Mapping, canonical, membership, unit }));
        var population = new QualityPopulationV1(binding, DateTimeOffset.Parse(source.OccurredAt, CultureInfo.InvariantCulture),
            Format(cursor), domain, canonical, kind, set, roster, source.Head, true, membership);
        var wire = new ReturnStockWireSourceV1(source.Execution == null ? "MES_OUTPUT" : "MES_EXEC",
            binding.Scope.SourceKind, source.Key.RootId.ToString("D"), source.Head.Id.ToString("D"),
            actual.ToString("D"), source.Head.Version);
        var part = source.Key.SourceId.ToString("D");
        var map = new QualityEffectMappingV1(wire, part, binding.Scope.Stage, domain, unit, unit, Format(cursor),
            segments.ToArray(), source.Mapping, set, source.Head, long.Parse(source.Mapping.Version, CultureInfo.InvariantCulture),
            [source.Head, source.Mapping, set], null, deviation == null ? source.Head : null, deviation);
        var requirements = await quality.IpqcRequirements(access, binding, ct);
        return new(source, new(db.CurrentTenantId, fence.EnvironmentId, runtime.EvidenceMode, source.Head,
            source.Mapping, population), map, policy, plan, requirements);
    }

    // 产出局部坐标会跳过现场不良段。成员以原物理发生和物理起点命名，范围仍按来源合同表达。
    internal static QualityMemberV1[] PhysicalMembers(Guid actual, EngineeringSourceRefV1 head,
        OutputCoordinateV1[] coordinates, QualityRangeV1[] canonical)
    {
        QualityRangeV1 Normal(QualityRangeV1 r) => new(Format(Number(r.From)), Format(Number(r.To)));
        var local = QualityEffectCoordinatesV1.Normalize(coordinates.Select(c => Normal(c.Output)).ToArray());
        if (!local.SequenceEqual(canonical) || Overlaps(coordinates.Select(c => (Number(c.Physical.From), Number(c.Physical.To)))))
            throw Error("INCOMPLETE_POPULATION");
        var members = new List<QualityMemberV1>();
        foreach (var segment in coordinates.OrderBy(c => Number(c.Output.From)))
        {
            var from = Number(segment.Output.From);
            var to = Number(segment.Output.To);
            var physical = Number(segment.Physical.From);
            if (decimal.Truncate(from) != from || decimal.Truncate(to) != to || decimal.Truncate(physical) != physical ||
                to - from != Number(segment.Physical.To) - physical) throw Error("UNIT_NOT_EXACT");
            if (members.Count + (to - from) > Array.MaxLength) throw Error("UNSUPPORTED_PLAN", 422);
            for (var point = from; point < to; point++)
                members.Add(new($"{actual:D}/{Format(physical + point - from)}", new(Format(point), Format(point + 1)), head));
        }
        return members.ToArray();
    }
}
