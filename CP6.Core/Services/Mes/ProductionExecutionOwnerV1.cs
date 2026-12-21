using System.Globalization;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Mes;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Mes.MaterialValuesV1;
using static CP6.Core.Services.Mes.ProductionExecutionDecisionV1;

namespace CP6.Core.Services.Mes;

public sealed partial class ProductionExecutionOwnerV1 : IProductionBasisProviderV1
{
    private readonly CP6Context db;
    private readonly OperationsOwnerV1 owner;
    private readonly ScopeAuthorizationFenceV1 fence;
    private readonly QualitySpecificationRuntimeV1 runtime;
    private readonly ResourceWriteGateV1 resources;
    private readonly MaterialUpstreamDisclosure disclose;
    private readonly ProductionUpstreamV1 upstream;
    private readonly IProductionEvidenceSourceV1? site;
    private readonly ProductionExecutionLedgerV1 ledger;

    public ProductionExecutionOwnerV1(CP6Context db, OperationsOwnerV1 owner, ScopeAuthorizationFenceV1 fence,
        QualitySpecificationRuntimeV1 runtime, IWorkOrderService orders, WorkOrderReleaseOwnerV1 releases,
        ResourceWriteGateV1 resources, QualityPolicyOwnerV1 quality, IEnumerable<IProductionEvidenceSourceV1> sites)
        : this(db, owner, fence, runtime, resources, (orders as WorkOrderService ?? throw Unavailable()).CheckIntakeSources,
            new ProductionExecutionSourcesV1(db, releases, resources, quality).Read, sites.SingleOrDefault()) { }

    internal ProductionExecutionOwnerV1(CP6Context db, OperationsOwnerV1 owner, ScopeAuthorizationFenceV1 fence,
        QualitySpecificationRuntimeV1 runtime, ResourceWriteGateV1 resources, MaterialUpstreamDisclosure disclose,
        ProductionUpstreamV1 upstream, IProductionEvidenceSourceV1? site)
    {
        (this.db, this.owner, this.fence, this.runtime, this.resources, this.disclose, this.upstream, this.site) =
            (db, owner, fence, runtime, resources, disclose, upstream, site);
        ledger = new(db);
    }

    private sealed record Work(WorkOrderIntakeReceiptV1 Receipt, WorkOrderManufacturingSnapshotV1 Snapshot,
        ProductionAdmissionV1 Admission, WorkOrder Header, WorkOrderProcess[] Processes, OperationsAccessV1 Reader);

    private async Task<T> Execute<T>(bool write, Func<OperationsAccessV1, CancellationToken, Task<T>> body, CancellationToken ct)
    {
        if (!owner.Owns(db) || !fence.Owns(db)) throw Unavailable();
        try
        {
            return await EngineeringIterationService.RetrySerialization(() =>
                owner.ExecuteAsync(OperationsOwnerV1.Mes, write ? "start" : "query", write, body, ct), ct, retryDeadlock: true);
        }
        catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404) { throw Error("RESOURCE_NOT_FOUND", 404); }
        catch (ScopeAuthorizationExceptionV1 error) when (error.Status is 403 or 404) { throw Error("RESOURCE_NOT_FOUND", 404); }
        catch (ScopeAuthorizationExceptionV1 error) { throw Error(error.Message, error.Status); }
    }

    private async Task<Work> Load(OperationsAccessV1 access, Guid root, bool admit, CancellationToken ct)
    {
        var reader = await access.SourceAsync(OperationsOwnerV1.Mes, ct);
        var production = await access.SourceAsync(OperationsOwnerV1.Production, ct);
        await reader.RequireWorkOrderIdentity(root, ct);
        var header = await production.ProductionWorkOrders().SingleOrDefaultAsync(w => w.Id == root, ct) ?? throw Hidden();
        reader.AtCommit(t => reader.RequireWorkOrderIdentity(root, t));
        production.AtCommit(t => production.RequireProductionWorkOrder(header.WorkOrderNo, t));
        var journal = new MainOwnerOperationJournalV1(db);
        var intake = await journal.ReadCommitted(WorkOrderService.IntakeJournal, root, ct) ?? throw Hidden();
        var receipt = WorkOrderService.DecodeIntake(intake, root, access.ActorId);
        var snapshot = await WorkOrderService.ReadIntakeSnapshot(journal, receipt, access.ActorId, ct, committedOnly: true);
        if (snapshot.Source.ExpectedScope != new ExecutionIntentScope(db.CurrentTenantId, access.ActorId,
                fence.EnvironmentId, runtime.EvidenceMode) || receipt.WorkOrderNo != header.WorkOrderNo) throw Hidden();
        await disclose(reader, receipt, snapshot, ct);
        var registration = await ProductionExecutionSourcesV1.Registration(db, access, receipt, ct);
        if (admit && registration.Suspended) throw Error("WORK_ORDER_EXECUTION_SUSPENDED");
        var admission = await upstream(access, registration, snapshot, admit, ct);
        if (admission.Release != registration) throw Error("EXEC_RELEASE_CHANGED");
        ProductionExecutionSourcesV1.Validate(receipt, snapshot, admission);
        var processes = await db.WorkOrderProcesses.AsNoTracking().Where(p => !p.IsDeleted &&
            p.WorkOrderNo == header.WorkOrderNo).ToArrayAsync(ct);
        var extent = Number(snapshot.Source.ScopeTo) - Number(snapshot.Source.ScopeFrom);
        if (processes.Length != snapshot.Operations.Length || extent <= 0 || header.ProductionQty != extent ||
            admit && header.Status is not (WorkOrderStatus.Draft or WorkOrderStatus.Confirmed)) throw Error("EXEC_WORK_CHANGED");
        return new(receipt, snapshot, admission, header, processes, reader);
    }

    private static ProductionScopeV1 Scope(Work work, Guid occurrence)
    {
        var s = work.Snapshot;
        var index = Array.FindIndex(s.Operations, o => o.Operation.OccurrenceId == occurrence);
        if (index < 0) throw Hidden();
        var op = s.Operations[index];
        var p = work.Processes.SingleOrDefault(x => x.TaskCd == (index + 1).ToString(CultureInfo.InvariantCulture) &&
            x.ProcessCd == op.Operation.ProcessCode && x.ProcessName == op.Operation.Name && x.SortOrder == op.Operation.SemanticOrder);
        if (p == null || p.PlanQty != work.Header.ProductionQty) throw Error("EXEC_WORK_CHANGED");
        var released = work.Admission.Root.Occurrences.Single(o => o.OccurrenceId == occurrence);
        var claim = work.Admission.Claims.SingleOrDefault(c => c.CommandId == released.ResourceClaimId);
        if (!Hex(released.QualityContextDigest) || (op.Operation.Resources.Length > 0) != (claim != null) ||
            released.ResourceClaimId != claim?.CommandId || claim != null && (claim.Owner != "EXEC" ||
                claim.Original.BusinessIntent != WorkOrderReleaseIdentityV1.Snapshot(work.Admission.Root) ||
                claim.OwnerIntentKey != WorkOrderReleaseIdentityV1.Occurrence(s.RootId, s.Id, occurrence) ||
                claim.RelationPurpose != ResourceWriteGateV1.WorkOrderReleasePurpose || claim.Original.Route != op.Routing ||
                claim.Original.OccurrenceId != occurrence || !Hex(claim.AdmissionDigest) ||
                !claim.Original.Resources.OrderBy(r => r.Id).SequenceEqual(op.Operation.Resources.OrderBy(r => r.Id))))
            throw Error("EXEC_RESOURCE_UNPROVEN");
        var source = s.Source;
        return new(source.ExpectedScope, s.RootId, s.Id, work.Receipt.SnapshotDigest, work.Admission.ReleaseId,
            work.Receipt.WorkOrderNo, p.Id, occurrence, op.Routing, source.Purpose, source.ScopeFrom, source.ScopeTo,
            source.Unit, work.Header.DeliveryDate?.ToString("O", CultureInfo.InvariantCulture),
            Digest(new { op, p.Id, p.PlanQty, p.TaskCd, p.PlanStartTime, p.PlanEndTime, work.Header.ProductionQty,
                work.Header.PlanStartDate, work.Header.PlanEndDate, work.Header.ProductCd }), s.Reservation.Reference,
            released.ResourceClaimId, claim?.AdmissionDigest, released.QualityContextDigest);
    }

    private static async Task RequireAction(OperationsAccessV1 access, string no, string action, CancellationToken ct)
    {
        var writer = await access.ActionAsync(OperationsOwnerV1.Production, action.ToLowerInvariant(), ct);
        await writer.RequireProductionWorkOrder(no, ct);
        writer.AtCommit(t => writer.RequireProductionWorkOrder(no, t));
    }

    private async Task RequireDisclosure(OperationsAccessV1 access, Work work, ProductionEventV1 original, CancellationToken ct)
    {
        var e = original.Evidence;
        if (e.Scope != Scope(work, e.Scope.OccurrenceId) || site == null ||
            !await site.CanDiscloseAsync(db, access.ActorId, OperationsOwnerV1.Freeze(e), ct)) throw Hidden();
        await RequireAction(access, e.Scope.WorkOrderNo, e.Action, ct);
        await Materials(work, e, ct);
        await ResourceCut(access, work, e, false, ct);
    }

    public Task<ProductionExecutionContextV1> ContextAsync(string no, CancellationToken ct = default) =>
        Execute(false, async (access, token) =>
        {
            var production = await access.SourceAsync(OperationsOwnerV1.Production, token);
            var root = await production.ProductionWorkOrders().Where(w => w.WorkOrderNo == no).Select(w => w.Id)
                .SingleOrDefaultAsync(token);
            if (root == Guid.Empty) throw Hidden();
            var work = await Load(access, root, false, token);
            var rows = new List<ProductionExecutionRowV1>();
            foreach (var original in work.Snapshot.Operations)
            {
                var op = original.Operation;
                var scope = Scope(work, op.OccurrenceId);
                var head = await ledger.Head(root, op.OccurrenceId, token);
                if (head != null) await RequireDisclosure(access, work, head, token);
                var receipt = head?.Receipt;
                ProductionExecutionIntentV1? intent = null;
                if (!work.Admission.Suspended && receipt?.State != "ENDED" && site != null &&
                    await site.HoldAsync(db, scope, token) is { } e &&
                    e.ExpectedRevision == (receipt?.Revision ?? "0"))
                {
                    if (!await site.CanDiscloseAsync(db, access.ActorId, e, token)) throw Hidden();
                    intent = Intent(scope, e, receipt, work.Admission.Engineering.Manufacturing.Outputs);
                    if (head != null) RequireBinding(head.Evidence, e);
                    await RequireAction(access, no, e.Action, token);
                    await Dependencies(work, op, e, token);
                    await Materials(work, e, token);
                    await ResourceCut(access, work, e, true, token);
                }
                rows.Add(new(op.OccurrenceId, scope.ProcessId, op.ProcessCode, op.Name, receipt?.State ?? "READY",
                    receipt?.Revision ?? "0", receipt?.Good ?? "0", receipt?.Defect ?? "0", intent));
            }
            return new ProductionExecutionContextV1(root, no, work.Snapshot.Id, work.Receipt.SnapshotDigest,
                work.Admission.ReleaseId, work.Admission.Suspended, rows.ToArray());
        }, ct);

    private async Task Dependencies(Work work, RoutingOperationV1 op, ProductionEvidenceV1 e, CancellationToken ct)
    {
        var root = work.Snapshot.RootId;
        var links = e.Transfers;
        if (links != null && links.Length != op.DependsOn.Length) throw Error("EXEC_PREDECESSOR_REQUIRED");
        foreach (var id in op.DependsOn)
        {
            // 只认冻结工艺指定的已提交头，并与该命令的原始输入、回执及现场摘要互证。
            var head = await ledger.Head(root, id, ct);
            if (head?.Receipt is not { State: "ENDED", Intent.Action: "COMPLETE" } end ||
                head.Evidence.Action != "COMPLETE" || head.Evidence.Scope != Scope(work, id) ||
                end.Intent.OccurrenceId != id || end.Intent.ProcessId != head.Evidence.Scope.ProcessId ||
                await ledger.Original(work.Reader.ActorId, root, end.OperationId, ct) is not { } original ||
                !Equal(head, original)) throw Error("EXEC_PREDECESSOR_REQUIRED");
            var prior = original.Evidence;
            if (site == null || !await site.CanDiscloseAsync(db, work.Reader.ActorId, OperationsOwnerV1.Freeze(prior), ct))
                throw Hidden();
            if (prior.PhysicalFrom != e.PhysicalFrom || prior.PhysicalTo != e.PhysicalTo ||
                e.Time == null || prior.Time.Instant() > e.Time.Instant()) throw Error("EXEC_PREDECESSOR_REQUIRED");

            // 同域可直接核物理区间。跨域时现场须以同一根预约和份额逐边证明两端登记。
            if (links == null && prior.IdentityDomain == e.IdentityDomain) continue;
            var expected = new ProductionTransferV1(root, work.Snapshot.Reservation.Reference,
                work.Snapshot.Source.ScopeFrom, work.Snapshot.Source.ScopeTo, work.Snapshot.Source.Unit,
                prior.PhysicalFrom, prior.PhysicalTo, Registration(prior), end.OperationId, Digest(end), Registration(e));
            if (links == null || links.Count(link => link == expected) != 1) throw Error("EXEC_PREDECESSOR_REQUIRED");
        }
        // 承接的是已经进入工单的同一批，即使另一域也有首次投入额度，也不能再次认领。
        if (op.DependsOn.Length != 0 && e.Meters?.Any(m => m?.Limit?.Profile == "REL-UNIT-START-v1") == true)
            throw Error("EXEC_UNIT_ALREADY_STARTED");
    }

    public Task<ProductionExecutionReceiptV1> OriginalAsync(Guid root, Guid operation, CancellationToken ct = default) =>
        Execute(false, async (access, token) =>
        {
            var work = await Load(access, root, false, token);
            var original = await ledger.Original(access.ActorId, root, operation, token) ?? throw Hidden();
            await RequireDisclosure(access, work, original, token);
            return original.Receipt;
        }, ct);

    public Task<ProductionExecutionReceiptV1> RecordAsync(ProductionExecutionCommandV1 command, CancellationToken ct = default)
    {
        if (command == null) throw Error("EXEC_INVALID", 400);
        command = OperationsOwnerV1.Freeze(command);
        if (command.OperationId == Guid.Empty || command.Intent is not { } i || i.RootId == Guid.Empty ||
            i.SnapshotId == Guid.Empty || i.ReleaseId == Guid.Empty || i.ProcessId == Guid.Empty ||
            i.OccurrenceId == Guid.Empty || i.Generation == Guid.Empty || i.IdentityDomain == Guid.Empty ||
            !Hex(i.EvidenceDigest) || !Hex(i.SnapshotDigest) || !Exact(i.Source, "MES_SITE") ||
            i.Action is not ("START" or "REPORT" or "COMPLETE") || !Text(i.WorkOrderNo) || !Text(i.OccurredAt) ||
            i.Targets is not { Length: <= 2000 } || i.ExpectedRevision != "0" && !Version(i.ExpectedRevision))
            throw Error("EXEC_INVALID", 400);
        return Execute(true, async (access, token) =>
        {
            await access.RequireWorkOrderIdentity(i.RootId, token);
            var read = await access.SourceAsync(OperationsOwnerV1.Production, token);
            if (!await read.ProductionWorkOrders().AnyAsync(w => w.Id == i.RootId && w.WorkOrderNo == i.WorkOrderNo, token))
                throw Hidden();
            await RequireAction(access, i.WorkOrderNo, i.Action, token);
            await ledger.Hold("command", command.OperationId, token);
            var original = await ledger.Original(access.ActorId, i.RootId, command.OperationId, token);
            var work = await Load(access, i.RootId, original == null, token);
            var scope = Scope(work, i.OccurrenceId);
            if (original != null)
            {
                await RequireDisclosure(access, work, original, token);
                if (!Equal(original.Receipt.Intent, i)) throw Error("ORIGINAL_OPERATION_INPUT_CONFLICT");
                return original.Receipt;
            }
            if (await new MainOwnerOperationJournalV1(db).ReadCommitted(ProductionExecutionLedgerV1.Contract, command.OperationId, token) != null)
                throw Hidden();
            if (site == null || await site.HoldAsync(db, scope, token) is not { } observation)
                throw Error("ACTUAL_EVIDENCE_UNPROVEN");
            var e = OperationsOwnerV1.Freeze(observation);
            if (!await site.CanDiscloseAsync(db, access.ActorId, e, token)) throw Hidden();
            if (e.Scope != scope || e.Action != i.Action || Digest(e) != i.EvidenceDigest)
                throw Error("EXEC_EVIDENCE_CHANGED");
            var op = work.Snapshot.Operations.Single(o => o.Operation.OccurrenceId == i.OccurrenceId).Operation;
            await Dependencies(work, op, e, token);
            await Materials(work, e, token);
            var cut = await ResourceCut(access, work, e, true, token);
            await ledger.Hold("source", i.Source.Id, token);
            await ledger.Hold("generation", i.Generation, token);
            await ledger.Hold("measurement", i.IdentityDomain, token);
            await ledger.Hold("basis", i.ProcessId, token);
            await ledger.Hold("work", i.ProcessId, token);
            await ledger.RequireUnused(e, token);
            var prior = await ledger.Head(i.RootId, i.OccurrenceId, token);
            if (!Equal(Intent(scope, e, prior?.Receipt, work.Admission.Engineering.Manufacturing.Outputs), i))
                throw Error("EXEC_EVIDENCE_CHANGED");
            var next = Decide(command.OperationId, i, e, prior, work.Snapshot.Reservation.Shares,
                work.Admission.Engineering.Manufacturing.Outputs, cut);
            await ledger.Append(access, next, token);
            access.AtCommit(async last =>
            {
                if (!await site.ConfirmAsync(db, OperationsOwnerV1.Freeze(e), last) ||
                    !await site.CanDiscloseAsync(db, access.ActorId, e, last)) throw Hidden();
                await access.RequireWorkOrderIdentity(i.RootId, last);
                await Dependencies(work, op, e, last);
            });
            return next.Receipt;
        }, ct);
    }
}
