using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Mes.MaterialValuesV1;

namespace CP6.Core.Services.Mes;

public sealed partial class ProductionExecutionOwnerV1
{
    private async Task Materials(Work work, ProductionEvidenceV1 e, CancellationToken ct)
    {
        var snapshot = work.Snapshot;
        var lines = snapshot.MaterialLines ?? [];
        var expected = lines.Where(l => l.Plan.OperationId == e.Scope.OccurrenceId).ToArray();
        if (snapshot.Materials.Any(m => !lines.Any(l => Equal(l.Engineering, m))) ||
            !lines.Select(l => l.MaterialObligationId).Order().SequenceEqual(
                (await MaterialLedgerV1.List(db, snapshot.RootId, snapshot.Id, ct)).Order()) ||
            e.Targets == null || e.Targets.Any(t => t == null || t.BasisDomainId == Guid.Empty) ||
            e.Targets.GroupBy(t => t.BasisDomainId).Any(g => g.Select(t => t.Selector).Distinct().Count() != 1) ||
            !expected.Select(l => l.MaterialObligationId).Order()
                .SequenceEqual(e.Targets.Select(t => t.ObligationId).Order())) throw Error("EXEC_MATERIAL_UNPROVEN");
        if (expected.Length == 0) return;
        var reader = await work.Reader.ActionAsync(OperationsOwnerV1.Mes, ViewPermission, ct);
        await reader.RequireWorkOrderIdentity(snapshot.RootId, ct);
        foreach (var target in e.Targets)
        {
            var head = await MaterialLedgerV1.Read(db, reader, target.ObligationId, disclose, ct);
            var binding = head.Transition.Binding;
            if (head.Application.ReceiptId != target.ApplicationId || binding.OperationId != e.Scope.OccurrenceId ||
                binding.RootWorkOrderId != snapshot.RootId || binding.SnapshotDigest != e.Scope.SnapshotDigest ||
                target.Binding != BindingProof(binding) || target.Selector is not ("GOOD" or "PROCESSED") ||
                Number(head.Transition.Pending.Value) != 0) throw Error("EXEC_MATERIAL_UNPROVEN");
        }
    }

    private async Task<string> ResourceCut(OperationsAccessV1 access, Work work, ProductionEvidenceV1 e,
        bool admit, CancellationToken ct)
    {
        var claim = work.Admission.Claims.SingleOrDefault(c => c.CommandId == e.Scope.ClaimId);
        var machines = claim?.Original.Resources.Where(r => r.Kind == "MACHINE").OrderBy(r => r.Id).ToArray() ?? [];
        var at = e.Time.Instant();
        if (e.Runs.Any(r => r?.Machine == null) || !machines.SequenceEqual(e.Runs.Select(r => r.Machine).OrderBy(r => r.Id)) ||
            claim != null && admit && (claim.CurrentDecision != null || at < claim.Original.UseFrom ||
                claim.Original.UseTo is not { } until || at >= until)) throw Error("EXEC_RESOURCE_UNPROVEN");
        if (machines.Length == 0) return "NO_MACHINE";
        var reader = await access.ActionAsync(OperationsOwnerV1.Machine, "fact.read", ct);
        var store = new ResourceFactStoreV1(db);
        var gate = new ResourceGateStoreV1(db);
        await gate.Fence(ct);
        await ResourceGateLocksV1.Roots(db, machines.Select(m => (m.Kind, m.Id)), ct);
        var cut = await store.CutAsync(ct);
        foreach (var run in e.Runs)
        {
            var machine = await gate.Read(reader, "MACHINE", run.Machine.Id, ct);
            var timeline = await store.TimelineAsync(run.Machine.Id, cut, ct);
            foreach (var siteRef in timeline.Facts.Select(f => f.Site).Distinct())
                await resources.RequireFactSiteAsync(reader, siteRef, ct);
            if (!admit) continue;
            var fact = timeline.Facts.SingleOrDefault(f => f.FactId == run.FactId);
            if (machine.Resource.Reference != run.Machine || machine.Effect?.Site != work.Snapshot.Source.Site ||
                timeline.Currentness != "AVAILABLE" || timeline.TimelineVersion != run.TimelineVersion ||
                fact is not { State: "EFFECTIVE", Withdrawn: false, CandidateId: null, Effective: { } effective } ||
                fact.Site != work.Snapshot.Source.Site || effective.EventId != run.EventId ||
                effective.Observation is not { Kind: "ACTUAL_RUN", WorkOrderRef: { } wo } observation ||
                wo != new ResourceFactReferenceV1("MES_WO", e.Scope.RootId, "1") ||
                observation.Start.Instant() > at || observation.End?.Instant() < at ||
                observation.End?.Instant() == at && e.Action != "COMPLETE" ||
                timeline.Facts.Any(f => f.Effective?.Observation is { Kind: "ACTUAL_DOWN" } down &&
                    down.Start.Instant() <= at && (down.End == null || at < down.End.Instant())))
                throw Error("EXEC_RESOURCE_UNPROVEN");
        }
        return cut;
    }

    public Task<ProductionMaterialBasisV1> MaterialAsync(Guid root, Guid operation, Guid obligation,
        EngineeringSourceRefV1 basis, string purpose, CancellationToken ct = default) =>
        Provide(root, operation, (original, current) =>
        {
            var item = original.Receipt.Materials.SingleOrDefault(m => m.ObligationId == obligation && m.Basis == basis)
                ?? throw Hidden();
            var successor = current.Receipt.Materials.SingleOrDefault(m => m.ObligationId == obligation);
            if (purpose is not ("NEW_CONSUMPTION" or "PENDING_BASIS_SUCCESSION") ||
                successor == null || successor.Binding != item.Binding || successor.ApplicationId != item.ApplicationId ||
                successor.Selector != item.Selector || successor.BasisDomainId != item.BasisDomainId ||
                item.Basis.Id != item.BasisDomainId || successor.Basis.Id != item.Basis.Id ||
                purpose == "NEW_CONSUMPTION" && successor != item ||
                current.Evidence.Generation != original.Evidence.Generation ||
                current.Evidence.IdentityDomain != original.Evidence.IdentityDomain)
                throw Error("EXEC_BASIS_CHANGED");
            return successor;
        }, ct);

    public Task<ProductionOutputAllowanceV1> OutputAsync(Guid root, Guid operation, Guid output,
        EngineeringSourceRefV1 basis, CancellationToken ct = default) =>
        Provide(root, operation, (original, current) =>
        {
            if (current.Receipt.OperationId != operation || current.Receipt.State != "ENDED") throw Hidden();
            return original.Receipt.Outputs.SingleOrDefault(o => o.OutputId == output && o.Basis == basis) ?? throw Hidden();
        }, ct);

    private Task<T> Provide<T>(Guid root, Guid operation, Func<ProductionEventV1, ProductionEventV1, T> select, CancellationToken ct) =>
        Execute(false, async (access, token) =>
        {
            var work = await Load(access, root, false, token);
            var original = await ledger.Original(access.ActorId, root, operation, token) ?? throw Hidden();
            await RequireDisclosure(access, work, original, token);
            var i = original.Receipt.Intent;
            await ledger.Hold("measurement", i.IdentityDomain, token);
            await ledger.Hold("basis", i.ProcessId, token);
            var current = await ledger.Head(root, i.OccurrenceId, token) ?? throw Hidden();
            if (current.Receipt.OperationId != operation) await RequireDisclosure(access, work, current, token);
            return select(original, current);
        }, ct);
}
