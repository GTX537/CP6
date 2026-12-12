using System.Text.Json;
using System.Text.Json.Serialization;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace CP6.Core.Services.Mes;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorkOrderTechnicalCopyCommandV1(Guid OperationId, Guid RootId, Guid SnapshotId, string SnapshotDigest,
    Guid CopySlot, [property: JsonRequired] Guid? ExpectedPrevious, EngineeringSourceRefV1 Package);

public sealed record WorkOrderTechnicalCopyReceiptV1(Guid OperationId, Guid RootId, Guid SnapshotId, string SnapshotDigest,
    Guid CopySlot, long Revision, EngineeringSourceRefV1 Package, Guid? SealedPrevious, string Application);

public sealed record WorkOrderTechnicalPackageCutV1(IDbContextTransaction Transaction, Guid Tenant, Guid Environment,
    string Mode, Guid RootId, Guid CopySlot, EngineeringSourceRefV1 Site, EngineeringSourceRefV1 Baseline,
    EngineeringSourceRefV1 Package, EngineeringSourceRefV1[] Members);

// PLM 发放方提供自身已提交原件，并保持撤回门。同一条边也负责历史副本原件的当前披露。
public interface IWorkOrderTechnicalPackageSourceV1
{
    string Owner { get; }
    Task<WorkOrderTechnicalPackageCutV1?> HoldAuthorizedCopyAsync(CP6Context db, Guid actor, EngineeringSourceRefV1 package,
        Guid rootId, Guid copySlot, bool current, CancellationToken ct);
}

public sealed partial class WorkOrderReleaseOwnerV1
{
    private const string CopyJournal = "Main.Mes.WorkOrderTechnicalCopy.v1";
    private sealed record CopyHead(Guid OperationId, long Revision);

    public Task<WorkOrderTechnicalCopyReceiptV1> ApplyTechnicalCopyAsync(WorkOrderTechnicalCopyCommandV1 input, CancellationToken ct)
    {
        if (input is null || input.OperationId == Guid.Empty || input.RootId == Guid.Empty || input.SnapshotId == Guid.Empty ||
            input.CopySlot == Guid.Empty || input.ExpectedPrevious == Guid.Empty || input.Package is not { Id: var id } || id == Guid.Empty ||
            !EngineeringProductValuesV1.ValidText(input.Package.Owner, 256) || !EngineeringProductValuesV1.ValidText(input.Package.Version, 128) ||
            !EngineeringProductValuesV1.ValidDigest(input.Package.Digest) || !EngineeringProductValuesV1.ValidDigest(input.SnapshotDigest))
            throw Fail("WORK_ORDER_TECHNICAL_COPY_INVALID", 400);
        var body = MainOwnerOperationJournalV1.Encode(input);
        return Visible(() => EngineeringIterationService.RetrySerialization(() =>
            owner.ExecuteAsync(OperationsOwnerV1.Mes, "query", true, async (access, token) =>
            {
                var root = await ReadRoot(access, CopyRoot(input), token);
                await Hold("copy-command", input.OperationId, token);
                var journal = Journal;
                var prior = await journal.ReadCommitted(CopyJournal, input.OperationId, token);
                if (prior is not null)
                {
                    var original = await ReadCopyReceipt(access, input.RootId, input.OperationId, prior, token);
                    if (!MainOwnerOperationJournalV1.Matches(prior, body)) throw Fail("ORIGINAL_OPERATION_INPUT_CONFLICT", 409);
                    return original;
                }

                var apply = await access.ActionAsync(OperationsOwnerV1.Mes, "technical-copy.apply", token);
                await apply.RequireWorkOrderIdentity(input.RootId, token);
                apply.AtCommit(last => apply.RequireWorkOrderIdentity(input.RootId, last));
                await Hold("root", input.RootId, token);
                var head = await db.Database.SqlQuery<CopyHead>($"""
                    SELECT operation_id AS "OperationId",revision AS "Revision"
                    FROM cp6_mes_work_order_release_v1.copy_applications
                    WHERE tenant_id={db.CurrentTenantId} AND root_id={input.RootId} AND copy_slot={input.CopySlot}
                    ORDER BY revision DESC LIMIT 1
                    """).SingleOrDefaultAsync(token);
                if (head?.OperationId != input.ExpectedPrevious) throw Fail("WORK_ORDER_TECHNICAL_COPY_CHANGED", 412);
                var previouslyApplied = await db.Database.SqlQuery<bool>($"""
                    SELECT EXISTS(SELECT FROM cp6_mes_work_order_release_v1.copy_applications
                        WHERE tenant_id={db.CurrentTenantId} AND root_id={input.RootId} AND copy_slot={input.CopySlot}
                          AND package_owner={input.Package.Owner} AND package_id={input.Package.Id}
                          AND package_version={input.Package.Version}) AS "Value"
                    """).SingleAsync(token);
                if (previouslyApplied) throw Fail("WORK_ORDER_TECHNICAL_COPY_ALREADY_APPLIED", 409);
                if (head is not null)
                {
                    var previousCopy = await journal.ReadCommitted(CopyJournal, head.OperationId, token)
                        ?? throw Fail("OPERATIONS_OUTCOME_UNKNOWN", 503);
                    await ReadCopyReceipt(access, input.RootId, head.OperationId, previousCopy, token);
                }
                await RequireTechnicalPackage(apply, root, input, current: true, token);
                var receipt = new WorkOrderTechnicalCopyReceiptV1(input.OperationId, input.RootId, input.SnapshotId,
                    input.SnapshotDigest, input.CopySlot, checked((head?.Revision ?? 0) + 1), input.Package, head?.OperationId, "APPLIED");
                await journal.Store(CopyJournal, CopyJournal, input.OperationId, access.ActorId, body, receipt, [input.RootId],
                    new { action = "apply-shop-floor-technical-copy", receipt.SealedPrevious, access.ReadScopeVersion }, token);
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO cp6_mes_work_order_release_v1.copy_applications
                        (tenant_id,root_id,copy_slot,revision,operation_id,package_owner,package_id,package_version)
                    VALUES({db.CurrentTenantId},{input.RootId},{input.CopySlot},{receipt.Revision},{input.OperationId},
                        {input.Package.Owner},{input.Package.Id},{input.Package.Version})
                    """, token);
                return receipt;
            }, ct), ct, retryDeadlock: true));
    }

    public Task<WorkOrderTechnicalCopyReceiptV1> OriginalTechnicalCopyAsync(Guid root, Guid operation, CancellationToken ct) =>
        Visible(() => owner.ExecuteAsync(OperationsOwnerV1.Mes, "query", false, async (access, token) =>
        {
            await access.RequireWorkOrderIdentity(root, token);
            var prior = await Journal.ReadCommitted(CopyJournal, operation, token) ?? throw Missing();
            return await ReadCopyReceipt(access, root, operation, prior, token);
        }, ct));

    private static WorkOrderReleaseRootV1 CopyRoot(WorkOrderTechnicalCopyCommandV1 command) =>
        new(command.RootId, command.SnapshotId, command.SnapshotDigest, []);

    private async Task<WorkOrderTechnicalCopyReceiptV1> ReadCopyReceipt(OperationsAccessV1 access, Guid root, Guid operation,
        MainOwnerOperationJournalV1.Original original, CancellationToken ct)
    {
        if (original.Actor != access.ActorId || !original.Objects.SequenceEqual([root])) throw Missing();
        if (original is not { Contract: CopyJournal, State: "COMMITTED", Input: { } body } ||
            !MainOwnerOperationJournalV1.Matches(original, body) ||
            JsonSerializer.Deserialize<WorkOrderTechnicalCopyCommandV1>(body) is not { } command || command.RootId != root ||
            JsonSerializer.Deserialize<WorkOrderTechnicalCopyReceiptV1>(original.Result) is not { } receipt || receipt.OperationId != operation)
            throw Fail("OPERATIONS_OUTCOME_UNKNOWN", 503);
        var intake = await ReadRoot(access, CopyRoot(command), ct);
        await RequireTechnicalPackage(access, intake, command, current: false, ct);
        return receipt;
    }

    private async Task RequireTechnicalPackage(OperationsAccessV1 access, Root root, WorkOrderTechnicalCopyCommandV1 command,
        bool current, CancellationToken ct)
    {
        var providers = packageSources.Where(source => source.Owner == command.Package.Owner).Take(2).ToArray();
        if (providers.Length != 1) throw current ? Fail("WORK_ORDER_TECHNICAL_PACKAGE_REQUIRED", 409) : Missing();
        var package = await providers[0].HoldAuthorizedCopyAsync(db, access.ActorId, command.Package,
            command.RootId, command.CopySlot, current, ct);
        var members = root.Snapshot.Operations.Select(operation => operation.FrozenUse.Document).ToHashSet();
        if (package is null || !ReferenceEquals(package.Transaction, db.Database.CurrentTransaction) ||
            package.Tenant != db.CurrentTenantId || package.Environment != fence.EnvironmentId ||
            package.Mode != root.Snapshot.Source.ExpectedScope.EvidenceMode || package.RootId != command.RootId ||
            package.CopySlot != command.CopySlot || package.Site != root.Snapshot.Source.Site || package.Package != command.Package ||
            package.Baseline != root.Snapshot.Source.Baseline || package.Members is null || members.Count == 0 ||
            package.Members.Length != members.Count || !members.SetEquals(package.Members))
            throw current ? Fail("WORK_ORDER_TECHNICAL_PACKAGE_REQUIRED", 409) : Missing();

        var reader = await access.SourceAsync(OperationsOwnerV1.ControlledDocument, ct);
        await EngineeringBaselineSourceFenceV1.Begin(db, ct);
        foreach (var document in package.Members.OrderBy(document => document.Id))
        {
            var member = await documents.ReviewSource(reader, document, current, ct, fence.EnvironmentId.ToString("D"));
            if (current && (!member.IsCurrent || member.State != "APPROVED"))
                throw Fail("WORK_ORDER_TECHNICAL_DOCUMENT_CHANGED", 412);
        }
    }
}
