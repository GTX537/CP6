using System.Globalization;
using System.Text.Json;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Entity.DomainModels.Mes;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Mes.MaterialValuesV1;
using static CP6.Core.Services.Mes.ProductionExecutionDecisionV1;
using static CP6.Core.Services.Mes.ProductionExecutionLedgerV1;

namespace CP6.Core.Services.Mes;

public sealed record IpqcActualPartV1(string PortionId, string PhysicalFrom, string PhysicalTo,
    string From, string To, string Classification);
public sealed record IpqcExecEnvelopeV1(string Schema, string SourceId, string Revision, string? PreviousRevision,
    string WorkOrderId, string OperationId, MatEvidence ActualManifestRef, MatEvidence[] ReportRefs,
    MatScope Scope, MatRef InspectionPolicyRef, MatRef ActualBaselineRef, MatQuantity Quantity,
    MatEvidence[] EvidenceRefs, string Digest);

internal sealed record IpqcReportV1(WorkOrderExecutionReceiptV1 Adoption, IpqcActualPartV1[] Parts,
    MatScope Scope, MatQuantity Quantity, MatEvidence Manifest);
internal sealed record IpqcExecutionChainV1(WorkOrderManufacturingSnapshotV1 Snapshot, ProductionEvidenceV1 Start,
    WorkOrderExecutionReceiptV1 Last, IpqcReportV1[] Reports);

public sealed partial class ProductionExecutionOwnerV1
{
    // 当前读者独立通过工单、执行、现场和专业原件读门。原执行者只用于核实命令的签发身份。
    internal async Task<IpqcExecutionChainV1> HoldIpqcChain(OperationsAccessV1 access, Guid root, Guid generation,
        string revision, bool current, CancellationToken ct, bool output = false)
    {
        await CheckWorkOrderAccess(access, root, ct);
        if (!Version(revision) || generation == Guid.Empty || site == null) throw Hidden();
        var n = long.Parse(revision, CultureInfo.InvariantCulture);
        var lease = await fence.AcquireAsync(ct);
        access.AtCommit(t => fence.ValidateAsync(lease, t));
        await WorkOrderReleaseOwnerV1.HoldExecutionRoot(db, root, ct);
        var last = await WorkOrderFacts.Committed(root, generation, n, ct) ?? throw Hidden();
        var scope = last.Scope;
        if (scope.Authority.EnvironmentId != fence.EnvironmentId || scope.Authority.EvidenceMode != runtime.EvidenceMode ||
            last.Action != (output ? "COMPLETE" : "REPORT")) throw Hidden();
        var selected = await ledger.ForWorkOrder(scope.Authority.ActorId, root, generation, n, ct) ?? throw Hidden();
        if (!await site.CanDiscloseAsync(db, access.ActorId, OperationsOwnerV1.Freeze(selected.Evidence), ct)) throw Hidden();
        var journal = new MainOwnerOperationJournalV1(db);
        var intake = await journal.ReadCommitted(WorkOrderService.IntakeJournal, root, ct) ?? throw Hidden();
        var receipt = WorkOrderService.DecodeIntake(intake, root, intake.Actor);
        var snapshot = await WorkOrderService.ReadIntakeSnapshot(journal, receipt, intake.Actor, ct, committedOnly: true);
        var source = snapshot.Source;
        if (source.ExpectedScope != scope.Authority || snapshot.Id != scope.SnapshotId ||
            receipt.SnapshotDigest != scope.SnapshotDigest || receipt.WorkOrderNo != scope.WorkOrderNo ||
            source.ScopeFrom != scope.From || source.ScopeTo != scope.To || source.Unit != scope.Unit ||
            source.Purpose != scope.Purpose || snapshot.Reservation.Reference != scope.Reservation ||
            !snapshot.Operations.Any(o => o.Operation.OccurrenceId == scope.OccurrenceId && o.Routing == scope.Routing))
            throw Unavailable();
        var release = await journal.ReadCommitted(WorkOrderReleaseOwnerV1.ReleaseJournal, scope.ReleaseId, ct) ?? throw Hidden();
        if (release.Input == null || !MainOwnerOperationJournalV1.Matches(release, release.Input) ||
            release.Contract != WorkOrderReleaseOwnerV1.ReleaseJournal || release.State != "COMMITTED" ||
            JsonSerializer.Deserialize<WorkOrderReleaseCommandV1>(release.Input) is not { } command ||
            command.OperationId != scope.ReleaseId || !command.Roots.Any(r => r.RootId == root && r.SnapshotId == snapshot.Id &&
                r.SnapshotDigest == scope.SnapshotDigest && r.Occurrences.Any(o => o.OccurrenceId == scope.OccurrenceId &&
                    o.ResourceClaimId == scope.ClaimId && o.QualityContextDigest == scope.QualityDigest)))
            throw Unavailable();

        var binding = await journal.ReadCommitted(WorkOrderReleaseOwnerV1.RootJournal, root, ct) ?? throw Hidden();
        if (binding.Contract != WorkOrderReleaseOwnerV1.RootJournal || binding.State != "COMMITTED" ||
            JsonSerializer.Deserialize<Guid>(binding.Result) != scope.ReleaseId || !binding.Objects.SequenceEqual([root]) ||
            !MainOwnerOperationJournalV1.Matches(binding, MainOwnerOperationJournalV1.Encode(
                new { OperationId = scope.ReleaseId, receipt.SnapshotId, receipt.SnapshotDigest }))) throw Unavailable();
        var suspended = await journal.ReadCommitted("Main.Mes.WorkOrderRelease.SuspendRoot.v1", root, ct) != null;
        var registration = new ProductionReleaseV1(scope.ReleaseId, command.Roots.Single(x => x.RootId == root), suspended);
        var admission = await upstream(access, registration, snapshot, false, ct);
        if (admission.Release != registration) throw Unavailable();
        ProductionExecutionSourcesV1.Validate(receipt, snapshot, admission);
        var production = await access.SourceAsync(OperationsOwnerV1.Production, ct);
        var header = await production.ProductionWorkOrders().SingleOrDefaultAsync(w => w.Id == root, ct) ?? throw Hidden();
        var processes = await db.WorkOrderProcesses.AsNoTracking().Where(p => !p.IsDeleted &&
            p.WorkOrderNo == header.WorkOrderNo).ToArrayAsync(ct);
        var work = new Work(receipt, snapshot, admission, header, processes, await access.SourceAsync(OperationsOwnerV1.Mes, ct));
        if (Scope(work, scope.OccurrenceId) != scope) throw Hidden();
        await ResourceCut(access, work, selected.Evidence, current, ct);
        await ledger.Hold("measurement", last.IdentityDomain, ct);
        await ledger.Hold("basis", scope.ProcessId, ct);
        await ledger.Hold("work", scope.ProcessId, ct);
        var reports = new List<IpqcReportV1>();
        ProductionEvidenceV1? start = null;
        EngineeringSourceRefV1? previous = null;
        for (long index = 1; index <= n; index++)
        {
            var applied = index == n ? last : await WorkOrderFacts.Committed(root, generation, index, ct) ?? throw Hidden();
            var original = await ledger.ForWorkOrder(scope.Authority.ActorId, root, generation, index, ct) ?? throw Hidden();
            var e = original.Evidence;
            if (!await site.CanDiscloseAsync(db, access.ActorId, OperationsOwnerV1.Freeze(e), ct)) throw Hidden();
            if (e.Scope != scope || applied.Scope != scope || applied.Fact != WorkOrderRef(original) ||
                applied.ExecutionId != original.Receipt.OperationId || applied.Previous != previous ||
                applied.IdentityDomain != e.IdentityDomain || applied.ActualId != e.StableOccurrenceId ||
                applied.SiteSource != e.Source || applied.Action != e.Action || !Equal(applied.Coverage, original.Coverage) ||
                applied.Good != original.Receipt.Good || applied.Defect != original.Receipt.Defect ||
                e.Action != (index == 1 ? "START" : output && index == n ? "COMPLETE" : "REPORT"))
                throw Unavailable();
            if (index == 1) start = e;
            else RequireBinding(start!, e);
            if (current && (applied.SuspensionAtAdoption != null || applied.Meters.Any(m => Number(m.UncoveredExposure) != 0)))
                throw Error("SOURCE_RESTRICTED");
            if (!output && e.Action == "REPORT")
            {
                if (!original.Targets.Contains("QA")) throw Hidden();
                var mapping = start!.ScopeMapping ?? throw Error("MAPPING_NOT_CONFIGURED");
                RequireMapping(scope, mapping);
                reports.Add(ProjectReport(applied, mapping));
            }
            previous = applied.Fact;
            access.AtCommit(async t =>
            {
                if (!await site.CanDiscloseAsync(db, access.ActorId, OperationsOwnerV1.Freeze(e), t)) throw Hidden();
            });
        }
        if (current)
        {
            await CheckHead(ct);
            access.AtCommit(CheckHead);
        }
        return new(snapshot, start!, last, reports.ToArray());

        async Task CheckHead(CancellationToken t)
        {
            var head = await ledger.Head(root, scope.OccurrenceId, t) ?? throw Hidden();
            if (head.Evidence.Generation != generation ||
                head.Receipt.Revision != revision && (output || head.Evidence.Action != "COMPLETE" ||
                    head.Evidence.ExpectedRevision != revision ||
                    (await WorkOrderFacts.Committed(root, generation, checked(n + 1), t))?.Fact != WorkOrderRef(head)) ||
                await journal.ReadCommitted("Main.Mes.WorkOrderRelease.SuspendRoot.v1", root, t) != null ||
                !await db.WorkOrders.AsNoTracking().AnyAsync(w => w.Id == root && !w.IsDeleted &&
                    (w.Status == WorkOrderStatus.Draft || w.Status == WorkOrderStatus.Confirmed), t))
                throw Error("STALE_HEAD");
        }
    }

    // 相邻同类段先归并，再按工单坐标与固定份额线性求交。保留物理起点和分类。
    internal static IpqcReportV1 ProjectReport(WorkOrderExecutionReceiptV1 report, ProductionScopeMappingV1 mapping)
    {
        var offset = Number(report.Scope.From) - Number(report.PhysicalFrom);
        var segments = new List<IpqcActualPartV1>();
        var cursor = 0;
        decimal quantity = 0;
        for (var i = 0; i < report.Coverage.Length; i++)
        {
            var p = report.Coverage[i];
            var left = Number(p.From) + offset;
            var right = Number(p.To) + offset;
            while (i + 1 < report.Coverage.Length && report.Coverage[i + 1].Classification == p.Classification &&
                   Number(report.Coverage[i + 1].From) + offset == right)
                right = Number(report.Coverage[++i].To) + offset;
            while (left < right)
            {
                while (cursor < mapping.Portions.Length && Number(mapping.Portions[cursor].To) <= left) cursor++;
                if (cursor == mapping.Portions.Length || Number(mapping.Portions[cursor].From) > left)
                    throw Error("EXEC_MAPPING_INVALID");
                var portion = mapping.Portions[cursor];
                var end = Math.Min(right, Number(portion.To));
                segments.Add(new(portion.PortionId, Format(left - offset), Format(end - offset),
                    Format(left), Format(end), p.Classification));
                quantity += end - left;
                left = end;
            }
        }
        if (quantity <= 0 || quantity != Number(report.Good) + Number(report.Defect)) throw Unavailable();
        var parts = segments.ToArray();
        var scope = new MatScope(mapping.ScopeId, mapping.ScopeVersion,
            parts.Select(p => new MatRange(p.PortionId, p.From, p.To)).ToArray());
        var amount = new MatQuantity(Format(quantity), new(mapping.UnitRef.Owner, mapping.UnitRef.Id.ToString("D"), mapping.UnitRef.Version));
        var manifest = new MatEvidence(new("MES-EXEC", $"ACTUAL/{report.Fact.Id:D}", report.Fact.Version),
            QualityPolicyRules.Digest(new { report.Scope.RootId, report.Scope.OccurrenceId, report.Scope.ProcessId,
                report.IdentityDomain, report.ActualId, generation = report.Fact.Id, revision = report.Fact.Version,
                mapping, scope, parts, report.Good, report.Defect, processed = amount }));
        return new(report, parts, scope, amount, manifest);
    }

    internal static IpqcExecEnvelopeV1 SignIpqc(IpqcExecutionChainV1 chain, QualityPolicyRefV1 policy)
    {
        var s = chain.Start.Scope;
        var refs = new List<MatEvidence>();
        var evidence = new List<MatEvidence>();
        void Add(EngineeringSourceRefV1 r) => evidence.Add(new(Ref(r), r.Digest));
        Add(chain.Start.Source);
        Add(chain.Start.ScopeMapping!.Registration);
        Add(chain.Snapshot.Source.Baseline);
        var policyRef = new MatRef("QA-POL", policy.Id.ToString("D"), policy.Version.ToString(CultureInfo.InvariantCulture));
        evidence.Add(new(policyRef, policy.Digest));
        IpqcExecEnvelopeV1? prior = null;
        foreach (var report in chain.Reports)
        {
            var r = report.Adoption;
            refs.Add(new(Ref(r.Fact), r.Fact.Digest));
            Add(r.SiteSource);
            evidence.Add(new(new("MES-WO", r.OperationId.ToString("D"), r.EvidenceVersion), Digest(r)));
            var proofs = prior == null ? evidence.ToArray() :
                [.. evidence, new MatEvidence(new("MES-EXEC", prior.SourceId, prior.Revision), prior.Digest)];
            var original = new IpqcExecEnvelopeV1("EXEC-QA-SOURCE-1", r.Fact.Id.ToString("D"), r.Fact.Version,
                prior?.Revision, s.RootId.ToString("D"), s.OccurrenceId.ToString("D"), report.Manifest,
                refs.ToArray(), report.Scope, policyRef, Ref(chain.Snapshot.Source.Baseline), report.Quantity, proofs, "");
            prior = original with { Digest = QualityPolicyRules.Digest(new { original.Schema, original.SourceId,
                original.Revision, original.PreviousRevision, original.WorkOrderId, original.OperationId,
                original.ActualManifestRef, original.ReportRefs, original.Scope, original.InspectionPolicyRef,
                original.ActualBaselineRef, original.Quantity, original.EvidenceRefs }) };
        }
        return prior ?? throw Hidden();
    }
}
