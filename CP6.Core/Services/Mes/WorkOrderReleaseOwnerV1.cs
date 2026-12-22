using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Mes;
using CP6.Entity.DomainModels.Plm;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Mes;

public sealed partial class WorkOrderReleaseOwnerV1(CP6Context db, OperationsOwnerV1 owner, IWorkOrderService workOrders,
    ScopeAuthorizationFenceV1 fence, QualityPolicyOwnerV1 quality, ResourceWriteGateV1 resources,
    ControlledDocumentOwnerV1 documents, IEnumerable<IWorkOrderTechnicalPackageSourceV1> packageSources,
    IEnumerable<IWorkOrderResourceEvidenceSourceV1>? resourceSources = null)
{
    internal const string ReleaseJournal = "Main.Mes.WorkOrderRelease.v1";
    internal const string RootJournal = "Main.Mes.WorkOrderRelease.Root.v1";

    private WorkOrderService WorkOrders => workOrders is WorkOrderService service && service.Owns(db)
        ? service : throw Fail("AUTHORITY_FENCE_UNAVAILABLE", 503);
    private MainOwnerOperationJournalV1 Journal => new(db);

    private static OrderPriceCorrectionException Fail(string code, int status) => new(code, status);
    private static OrderPriceCorrectionException Missing() => Fail("RESOURCE_NOT_FOUND", 404);

    private sealed record Root(WorkOrderReleaseRootV1 Request, WorkOrderIntakeReceiptV1 Receipt,
        WorkOrderManufacturingSnapshotV1 Snapshot, ReleaseUseScope? UseScope = null);

    private static WorkOrderReleaseCommandV1 Normalize(WorkOrderReleaseCommandV1 command)
    {
        if (command?.OperationId == Guid.Empty || command?.Roots is not { Length: > 0 and <= 100 } ||
            command.Roots.Any(r => r is null || r.RootId == Guid.Empty || r.SnapshotId == Guid.Empty ||
                !EngineeringProductValuesV1.ValidDigest(r.SnapshotDigest) || r.Occurrences is not { Length: > 0 and <= 500 } ||
                r.Occurrences.Any(o => o is null || o.OccurrenceId == Guid.Empty || o.ResourceClaimId == Guid.Empty ||
                    !EngineeringProductValuesV1.ValidDigest(o.QualityContextDigest)) ||
                r.Occurrences.DistinctBy(o => o.OccurrenceId).Count() != r.Occurrences.Length) ||
            command.Roots.DistinctBy(r => r.RootId).Count() != command.Roots.Length)
            throw Fail("WORK_ORDER_RELEASE_INVALID", 400);

        return command with { Roots = command.Roots.OrderBy(r => r.RootId)
            .Select(r => r with { Occurrences = r.Occurrences.OrderBy(o => o.OccurrenceId).ToArray() }).ToArray() };
    }

    private async Task<Root> ReadRoot(OperationsAccessV1 access, WorkOrderReleaseRootV1 expected, CancellationToken ct)
    {
        var (receipt, snapshot) = await WorkOrders.ReadIntakeWithinOwner(access, expected.RootId, expected.SnapshotId, ct,
            committedOnly: true);
        if (receipt.SnapshotDigest != expected.SnapshotDigest) throw Missing();
        return new(expected, receipt, snapshot);
    }

    private Task Hold(string kind, Guid id, CancellationToken ct) => Hold(db, kind, id, ct);

    internal static Task HoldExecutionRoot(CP6Context transaction, Guid root, CancellationToken ct) =>
        Hold(transaction, "root", root, ct);

    private static Task Hold(CP6Context db, string kind, Guid id, CancellationToken ct)
    {
        var key = $"{ReleaseJournal}/{db.CurrentTenantId:D}/{kind}/{id:D}";
        return OwnerAdmissionLocksV1.Hold(db, key, () => db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtextextended({key},0)) /* wo-release-admission */
            """, ct), ct);
    }

    public Task<WorkOrderReleaseReceiptV1> ReleaseAsync(WorkOrderReleaseCommandV1 input, CancellationToken ct)
    {
        var command = Normalize(input);
        var body = MainOwnerOperationJournalV1.Encode(command);
        return Visible(() => EngineeringIterationService.RetrySerialization(() =>
            owner.ExecuteAsync(OperationsOwnerV1.Mes, "query", true, async (access, token) =>
            {
                foreach (var root in command.Roots) await access.RequireWorkOrderIdentity(root.RootId, token);
                await Hold("command", command.OperationId, token);
                var journal = Journal;
                var previous = await journal.ReadCommitted(ReleaseJournal, command.OperationId, token);
                if (previous is not null)
                {
                    var original = await DiscloseOriginal(access, command.OperationId, previous, token);
                    if (!MainOwnerOperationJournalV1.Matches(previous, body))
                        throw Fail("ORIGINAL_OPERATION_INPUT_CONFLICT", 409);
                    return original;
                }

                var write = await access.ActionAsync(OperationsOwnerV1.Mes, "release", token);
                var lease = await fence.AcquireAsync(token);
                var roots = new List<Root>(command.Roots.Length);
                foreach (var request in command.Roots)
                {
                    var root = await ReadRoot(access, request, token);
                    await write.RequireWorkOrderIdentity(root.Receipt.WorkOrderId, token);
                    write.AtCommit(last => write.RequireWorkOrderIdentity(root.Receipt.WorkOrderId, last));
                    var permit = await WorkOrders.HoldReleasedIntakeWithinOwner(write, lease, root.Receipt, root.Snapshot, token);
                    roots.Add(root with { UseScope = permit });
                }

                foreach (var root in roots)
                {
                    await Hold("root", root.Receipt.WorkOrderId, token);
                    await RequireUnreleased(root.Receipt.WorkOrderId, journal, token);
                }

                await HoldRequirements(write, roots, token);
                var receipt = new WorkOrderReleaseReceiptV1(command.OperationId, roots.Select(root => new WorkOrderReleaseDecisionV1(
                    root.Receipt.WorkOrderId, root.Receipt.SnapshotId, root.Receipt.SnapshotDigest, root.Receipt.WorkOrderNo,
                    "RELEASED", "REQUIRES_CURRENT_ADMISSION", HandoffsPending())).ToArray());
                await journal.Store(ReleaseJournal, ReleaseJournal, command.OperationId, access.ActorId, body, receipt,
                    receipt.Roots.Select(root => root.RootId).ToArray(), new { action = "release-work-orders", access.ReadScopeVersion }, token);
                foreach (var root in receipt.Roots)
                {
                    await journal.Store(RootJournal, RootJournal, root.RootId, access.ActorId,
                        MainOwnerOperationJournalV1.Encode(new { command.OperationId, root.SnapshotId, root.SnapshotDigest }),
                        command.OperationId, [root.RootId], new { action = "bind-work-order-release", command.OperationId }, token);
                    await EnqueueHandoffs(root.RootId, root.SnapshotId, command.OperationId, "RELEASED", token);
                }
                access.AtCommit(last => fence.ValidateAsync(lease, last));
                return receipt;
            }, ct), ct, retryDeadlock: true));
    }

    private Task EnqueueHandoffs(Guid root, Guid snapshot, Guid operation, string kind, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_mes_work_order_release_v1.handoffs(tenant_id,root_id,operation_id,snapshot_id,target,kind)
            SELECT {db.CurrentTenantId},{root},{operation},{snapshot},target,{kind}
            FROM (VALUES ('EXEC'),('MAT'),('SUP')) AS targets(target)
            """, ct);

    private async Task RequireUnreleased(Guid root, MainOwnerOperationJournalV1 journal, CancellationToken ct)
    {
        var status = await db.WorkOrders.AsNoTracking().Where(w => w.Id == root && !w.IsDeleted)
            .Select(w => (int?)w.Status).SingleOrDefaultAsync(ct) ?? throw Missing();
        if (status is not (WorkOrderStatus.Draft or WorkOrderStatus.Confirmed) ||
            await journal.ReadCommitted(RootJournal, root, ct) is not null)
            throw Fail("WORK_ORDER_RELEASE_STATE_CHANGED", 409);
    }

    private async Task HoldRequirements(OperationsAccessV1 write, IReadOnlyList<Root> roots, CancellationToken ct)
    {
        var qualityRequirements = new List<WorkOrderQualityRequirementV1>();
        var resourceRequirements = new List<WorkOrderResourceRequirementV1>();
        foreach (var root in roots)
        {
            var operations = root.Snapshot.Operations.ToDictionary(x => x.Operation.OccurrenceId);
            if (!operations.Keys.ToHashSet().SetEquals(root.Request.Occurrences.Select(o => o.OccurrenceId)))
                throw Fail("WORK_ORDER_RELEASE_GROUP_INCOMPLETE", 409);
            var reference = WorkOrderReleaseIdentityV1.Snapshot(root.Request);
            foreach (var expected in root.Request.Occurrences)
            {
                var operation = operations[expected.OccurrenceId];
                var part = WorkOrderReleaseIdentityV1.Occurrence(root.Request.RootId, root.Request.SnapshotId, expected.OccurrenceId);
                qualityRequirements.Add(QualityRequirement(root, expected.OccurrenceId, expected.QualityContextDigest));
                if (operation.Operation.Resources.Length == 0 && expected.ResourceClaimId is null) continue;
                if (operation.Operation.Resources.Length == 0 || expected.ResourceClaimId is not { } claim)
                    throw Fail("WORK_ORDER_RESOURCE_CLAIM_REQUIRED", 409);
                resourceRequirements.Add(new(claim, part, reference, operation.Routing, expected.OccurrenceId, operation.Operation.Resources));
            }
        }

        await quality.HoldWorkOrderObligationsAsync(db, write, qualityRequirements, ct);
        await resources.HoldWorkOrderReleaseClaimsAsync(write, resourceRequirements, EvidenceReader(roots), ct);
    }

    public Task<string> PrepareQualityAsync(WorkOrderReleaseQualityCandidateV1 input, CancellationToken ct)
    {
        if (input is null || input.RootId == Guid.Empty || input.SnapshotId == Guid.Empty || input.OccurrenceId == Guid.Empty ||
            input.Control is not { Id: var id } || id == Guid.Empty || !EngineeringProductValuesV1.ValidDigest(input.SnapshotDigest))
            throw Fail("WORK_ORDER_RELEASE_INVALID", 400);
        return Visible(() => EngineeringIterationService.RetrySerialization(() =>
            owner.ExecuteAsync(OperationsOwnerV1.Mes, "query", true, async (access, token) =>
            {
                var root = await ReadRoot(access, new(input.RootId, input.SnapshotId, input.SnapshotDigest, []), token);
                if (!root.Snapshot.Operations.Any(o => o.Operation.OccurrenceId == input.OccurrenceId)) throw Missing();
                var write = await access.ActionAsync(OperationsOwnerV1.Mes, "release", token);
                await write.RequireWorkOrderIdentity(input.RootId, token);
                write.AtCommit(last => write.RequireWorkOrderIdentity(input.RootId, last));
                var lease = await fence.AcquireAsync(token);
                await WorkOrders.HoldReleasedIntakeWithinOwner(write, lease, root.Receipt, root.Snapshot, token);
                await Hold("root", input.RootId, token);
                await RequireUnreleased(input.RootId, Journal, token);
                return await quality.PrepareWorkOrderObligationAsync(db, write, QualityRequirement(root, input.OccurrenceId, ""),
                    input.Control, token);
            }, ct), ct, retryDeadlock: true));
    }

    private static WorkOrderQualityRequirementV1 QualityRequirement(Root root, Guid occurrence, string digest)
    {
        var source = root.Snapshot.Source;
        var extent = QualityEffectCoordinatesV1.Text(QualityPolicyRules.Quantity(source.ScopeTo) - QualityPolicyRules.Quantity(source.ScopeFrom));
        var part = WorkOrderReleaseIdentityV1.Occurrence(root.Request.RootId, root.Request.SnapshotId, occurrence);
        var deviation = root.Snapshot.Deviation is { } original
            ? new QualityDeviationPathV1(new(root.Receipt.Intent, root.Snapshot.Reservation.Reference), original.Seals)
            : null;
        return new(WorkOrderReleaseIdentityV1.Snapshot(root.Request), part, occurrence, source.Site, source.Baseline,
            root.Snapshot.Configuration, source.Purpose, source.DispatchId, root.Snapshot.Reservation.Authorization,
            deviation, new("0", extent), digest);
    }

    public Task<WorkOrderReleaseOriginalV1> OriginalAsync(Guid root, Guid operation, CancellationToken ct) =>
        Visible(() => owner.ExecuteAsync(OperationsOwnerV1.Mes, "query", false, async (access, token) =>
        {
            await access.RequireWorkOrderIdentity(root, token);
            var previous = await Journal.ReadCommitted(ReleaseJournal, operation, token);
            if (previous is null || !previous.Objects.Contains(root)) throw Missing();
            var receipt = await DiscloseOriginal(access, operation, previous, token);
            return new WorkOrderReleaseOriginalV1(operation, root, "COMMITTED", receipt);
        }, ct));

    private async Task<WorkOrderReleaseReceiptV1> DiscloseOriginal(OperationsAccessV1 access, Guid operation,
        MainOwnerOperationJournalV1.Original previous, CancellationToken ct)
    {
        if (previous.Actor != access.ActorId) throw Missing();
        if (previous is not { State: "COMMITTED", Contract: ReleaseJournal, Input: { } body } ||
            !MainOwnerOperationJournalV1.Matches(previous, body) ||
            JsonSerializer.Deserialize<WorkOrderReleaseCommandV1>(body) is not { } command || command.OperationId != operation ||
            JsonSerializer.Deserialize<WorkOrderReleaseReceiptV1>(previous.Result) is not { } receipt || receipt.OperationId != operation ||
            !receipt.Roots.Select(r => r.RootId).SequenceEqual(previous.Objects))
            throw Fail("OPERATIONS_OUTCOME_UNKNOWN", 503);

        foreach (var root in command.Roots)
        {
            await ReadRoot(access, root, ct);
            foreach (var occurrence in root.Occurrences)
            {
                if (await quality.ReadResolutionOriginalAsync(db, access, occurrence.QualityContextDigest, ct) is null)
                    throw Missing();
                if (occurrence.ResourceClaimId is not { } resource) continue;
                var intent = WorkOrderReleaseIdentityV1.Occurrence(root.RootId, root.SnapshotId, occurrence.OccurrenceId);
                if ((await resources.ReadClaimWithinOwnerAsync(access, intent, ResourceWriteGateV1.WorkOrderReleasePurpose, ct)).CommandId != resource)
                    throw Missing();
            }
        }
        return receipt;
    }

    private static async Task<T> Visible<T>(Func<Task<T>> action)
    {
        try { return await action(); }
        catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404) { throw Missing(); }
        catch (ScopeAuthorizationExceptionV1 error) when (error.Status is 403 or 404) { throw Missing(); }
        catch (ScopeAuthorizationExceptionV1 error) { throw Fail(error.Message, error.Status); }
    }
}
