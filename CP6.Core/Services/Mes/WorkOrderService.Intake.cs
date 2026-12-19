using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Plm;
using CP6.Entity.DTOs.Mes;

namespace CP6.Core.Services.Mes;

public partial class WorkOrderService : IWorkOrderIntakeOperationsV1
{
    internal const string IntakeJournal = "Main.Mes.WorkOrderIntake.v1";
    internal const string SnapshotJournal = "Main.Mes.WorkOrderSnapshot.v1";

    private ScopeAuthorizationFenceV1 IntakeFence => _intakeFence is { } fence && fence.Owns(_db)
        ? fence : throw IntakeError("AUTHORITY_FENCE_UNAVAILABLE", 503);
    private ReleaseReservationService IntakeReservations => _intakeReservations
        ?? throw IntakeError("AUTHORITY_FENCE_UNAVAILABLE", 503);
    private EngineeringBaselineOwnerV1 IntakeBaselines => _intakeBaselines is { } baselines && baselines.Owns(_db)
        ? baselines : throw IntakeError("AUTHORITY_FENCE_UNAVAILABLE", 503);

    private static OrderPriceCorrectionException IntakeError(string code, int status) => new(code, status);
    private static OrderPriceCorrectionException IntakeMissing() => IntakeError("RESOURCE_NOT_FOUND", 404);

    private static bool IntakeHidden(OrderPriceCorrectionException error) =>
        error.Status is 403 or 404 || error.Message is "EXECUTION_INTENT_NOT_OBSERVED" or "EXECUTION_INTENT_CHANGED";

    private static async Task<T> IntakeVisible<T>(Func<Task<T>> action)
    {
        try { return await action(); }
        catch (OrderPriceCorrectionException error) when (IntakeHidden(error)) { throw IntakeMissing(); }
        catch (ScopeAuthorizationExceptionV1 error) { throw IntakeError(error.Message, error.Status); }
    }

    public Task<WorkOrderIntakeReceiptV1> CreateFromIntentAsync(WorkOrderIntakeCommandV1 command, CancellationToken ct) =>
        CreateFromIntent(command, null, ct);

    internal Task<WorkOrderIntakeReceiptV1> ReceiveCp22Async(WorkOrderIntakeCommandV1 command,
        ICp22WorkOrderSourceBudgetV1 budget, CancellationToken ct) =>
        CreateFromIntent(command, budget ?? throw new ArgumentNullException(nameof(budget)), ct);

    private Task<WorkOrderIntakeReceiptV1> CreateFromIntent(WorkOrderIntakeCommandV1 command,
        ICp22WorkOrderSourceBudgetV1? budget, CancellationToken ct)
    {
        var sourcePortion = budget?.OriginalSourcePortionId;
        if (command?.Intent is null || command.Reservation is null || command.DepartmentId == Guid.Empty || sourcePortion == Guid.Empty
            || string.IsNullOrEmpty(command.AuthorityVersion) || command.DeviationSeals?.Any(seal => seal is null) == true
            || command.Substitutions is { } choices && (choices.Any(s => s == null || s.OccurrenceId == Guid.Empty
                || s.ResolutionOperationId == Guid.Empty) || choices.DistinctBy(s => s.OccurrenceId).Count() != choices.Length))
            throw IntakeError("WORK_ORDER_INTAKE_INVALID", 400);
        var request = OperationsOwnerV1.Freeze(command);
        var journal = new MainOwnerOperationJournalV1(_db);
        var root = request.Intent.ReservedRoot;
        // 保存建单的准确输入。原键查询独立按当前读权披露。
        var input = MainOwnerOperationJournalV1.Encode(new
        {
            request.Intent, request.Reservation, request.AuthorityVersion, request.DepartmentId,
            Seals = request.DeviationSeals?.OrderBy(s => s.ClaimId).ToArray() ?? [],
            Substitutions = request.Substitutions?.OrderBy(s => s.OccurrenceId).ToArray() ?? [],
            Cp22SourcePortionId = sourcePortion
        });
        var fence = IntakeFence;
        return IntakeVisible(() => EngineeringIterationService.RetrySerialization(() =>
            Owner.ExecuteAsync(OperationsOwnerV1.Mes, "query", true, async (access, token) =>
            {
                // ExecuteAsync 只从空白原生事务开始。先取准入并完成工程读取，写集只在 WriteIntake 内打开。
                var lease = await fence.AcquireAsync(token);
                var view = await ExecutionIntents.ReadOriginalAsync(_db, lease, request.Intent, token);
                if (view.Original!.ActorId != access.ActorId) throw IntakeMissing();
                var original = await journal.ReadCommitted(IntakeJournal, root, token);
                if (original != null)
                {
                    var receipt = await DiscloseIntake(access, journal, original, view, token);
                    if (!MainOwnerOperationJournalV1.Matches(original, input))
                        throw IntakeError("ORIGINAL_OPERATION_INPUT_CONFLICT", 409);
                    return receipt;
                }

                var writeAccess = await access.ActionAsync(OperationsOwnerV1.Mes, "add", token);
                if (view.State != "PENDING")
                    throw IntakeError(view.State == "CLOSED" ? "EXECUTION_INTENT_NOT_PENDING" : "OPERATIONS_OUTCOME_UNKNOWN",
                        view.State == "CLOSED" ? 409 : 503);
                var expected = new ReleaseReservationExpected(request.Intent, request.Reservation);
                var admission = await IntakeReservations.HoldForAdmissionAsync(_db, lease, expected, token);
                var deviation = await HoldIntakeDeviation(request, admission, lease, expected, token);
                if (budget is null && admission.Intent.Request.Purpose == "PRODUCTION")
                    throw IntakeError("WORK_ORDER_SOURCE_BUDGET_REQUIRED", 409);
                var source = budget is null ? null : await budget.HoldAsync(_db, lease, admission.Intent, token)
                    ?? throw IntakeError("WORK_ORDER_SOURCE_BUDGET_REQUIRED", 409);
                var details = await FreezeIntake(access, admission, deviation?.Original, request.Substitutions ?? [], token);
                var ticket = await writeAccess.BeginWorkOrderCreation(request.AuthorityVersion, request.DepartmentId, null,
                    token, root);

                if (deviation is null) await admission.ConfirmAsync(token);
                else await deviation.ConfirmAsync(token);
                if (source != null) await source.ConfirmAsync(token);
                await fence.ValidateAsync(lease, token);
                access.AtCommit(_ =>
                {
                    admission.CheckWindow();
                    deviation?.CheckWindow();
                    return Task.CompletedTask;
                });
                return await WriteIntake(access, writeAccess, ticket, journal, input, admission.Intent,
                    details.Snapshot, details.Header, source, lease, sourcePortion, token);
            }, ct), ct, retryDeadlock: true));
    }

    private async Task<DeviationClaimAdmission?> HoldIntakeDeviation(WorkOrderIntakeCommandV1 request,
        ReleaseReservationAdmission admission, ScopeAuthorizationLeaseV1 lease, ReleaseReservationExpected expected,
        CancellationToken ct)
    {
        var applicability = admission.Policy.Applicability.SingleOrDefault(x => x.Condition == "DEV")
            ?? throw IntakeError("DEV_APPLICABILITY_UNKNOWN", 409);
        if (applicability.Required == false && !string.IsNullOrWhiteSpace(applicability.Basis))
        {
            if (request.DeviationSeals is { Length: > 0 }) throw IntakeError("DEV_CLAIM_NOT_APPLICABLE", 409);
            return null;
        }
        if (applicability.Required != true || request.DeviationSeals is not { Length: > 0 } seals || _intakeClaims is null)
            throw IntakeError("DEV_CLAIM_NOT_CONFIRMED", 409);
        return await _intakeClaims.HoldForAdmissionAsync(_db, lease, expected, seals, ct);
    }

    internal async Task<WorkOrderIntakeReceiptV1> WriteIntake(OperationsAccessV1 access, OperationsAccessV1 writeAccess,
        OperationsAccessV1.NewWorkOrderBinding ticket, MainOwnerOperationJournalV1 journal, byte[] input,
        ExecutionIntentOriginal intent, WorkOrderManufacturingSnapshotV1 snapshot, WorkOrderDto header,
        Cp22WorkOrderAdmissionV1? source, ScopeAuthorizationLeaseV1 lease, Guid? portion, CancellationToken ct)
    {
        var lines = await PrepareObligations(access, ticket, intent, snapshot, lease, portion, ct);
        if (lines.Length != 0) snapshot = snapshot with { MaterialLines = lines };
        var number = await CreateCoreAsync(header, access.Actor, owned: true, creationId: ticket.Id);
        await writeAccess.CompleteWorkOrderCreation(ticket, ct);
        var identity = intent.Identity;
        var receipt = new WorkOrderIntakeReceiptV1(identity, ticket.Id, number, snapshot.Id,
            MainOwnerOperationJournalV1.Digest(MainOwnerOperationJournalV1.Encode(snapshot)));
        await journal.Store(SnapshotJournal, SnapshotJournal, snapshot.Id, access.ActorId,
            MainOwnerOperationJournalV1.Encode(new { snapshot.RootId, receipt.SnapshotDigest }), snapshot,
            [ticket.Id], new { action = "freeze-work-order", snapshot.Id, snapshot.RootId }, ct);
        await journal.Store(IntakeJournal, IntakeJournal, ticket.Id, access.ActorId, input, receipt,
            [ticket.Id, snapshot.Id], new { action = "intake-work-order", identity, snapshot.Source.Purpose }, ct);
        await journal.Store(ExecutionIntentService.CreationJournal, ExecutionIntentService.CreationJournal, ticket.Id, access.ActorId,
            intent.RequestBytes, new WorkOrderCreationResultV1(ticket.Id, ticket.Id, number, ticket.Department),
            [ticket.Id], new { action = "bind-work-order", identity, receipt.SnapshotId }, ct);
        if (source != null) await source.RecordCreatedAsync(receipt, ct);
        if (lines.Length != 0)
        {
            var transfers = new List<MaterialTransitionV1>();
            foreach (var line in lines)
                transfers.Add(await MaterialLedgerV1.Create(_db, access, receipt, snapshot, line, ct));
            await _materialPlans!.RecordTransfersAsync(_db, lease, receipt, OperationsOwnerV1.Freeze(transfers.ToArray()), ct);
        }
        await access.RequireWorkOrderIdentity(ticket.Id, ct);
        access.AtCommit(t => access.RequireWorkOrderIdentity(ticket.Id, t));
        return receipt;
    }

    public Task<WorkOrderIntakeResultV1> FindByIntentAsync(ExecutionIntentIdentity intent, CancellationToken ct) =>
        IntakeVisible(() => Owner.ExecuteAsync(OperationsOwnerV1.Mes, "query", false, async (access, token) =>
        {
            var lease = await IntakeFence.AcquireAsync(token);
            var view = await ExecutionIntents.ReadOriginalAsync(_db, lease, intent, token);
            if (view.Original!.ActorId != access.ActorId) throw IntakeMissing();
            var journal = new MainOwnerOperationJournalV1(_db);
            var row = await journal.Read(IntakeJournal, intent.ReservedRoot, token);
            if (row != null)
                return new WorkOrderIntakeResultV1("COMMITTED", intent, await DiscloseIntake(access, journal, row, view, token));
            return new WorkOrderIntakeResultV1(view.State is "PENDING" or "CLOSED" ? view.State : "UNKNOWN", intent);
        }, ct));

    private static async Task<WorkOrderIntakeReceiptV1> DiscloseIntake(OperationsAccessV1 access,
        MainOwnerOperationJournalV1 journal, MainOwnerOperationJournalV1.Original row, ExecutionIntentView view,
        CancellationToken ct)
    {
        var root = view.Original!.Identity.ReservedRoot;
        await access.RequireWorkOrderIdentity(root, ct);
        var receipt = DecodeIntake(row, root, access.ActorId);
        if (view.State != "CREATED" || view.CreationReceipt?.WorkOrderNo != receipt.WorkOrderNo
            || receipt.Intent != view.Original.Identity)
            throw IntakeError("OPERATIONS_OUTCOME_UNKNOWN", 503);
        await ReadIntakeSnapshot(journal, receipt, access.ActorId, ct);
        access.AtCommit(t => access.RequireWorkOrderIdentity(root, t));
        return receipt;
    }

    public Task<WorkOrderManufacturingSnapshotV1> ReadManufacturingSnapshotAsync(Guid rootId, Guid snapshotId, CancellationToken ct) =>
        IntakeVisible(() => Owner.ExecuteAsync(OperationsOwnerV1.Mes, "query", false, async (access, token) =>
            (await ReadIntakeWithinOwner(access, rootId, snapshotId, token)).Snapshot, ct));

    internal async Task<(WorkOrderIntakeReceiptV1 Receipt, WorkOrderManufacturingSnapshotV1 Snapshot)> ReadIntakeWithinOwner(
        OperationsAccessV1 access, Guid rootId, Guid snapshotId, CancellationToken token, bool committedOnly = false)
    {
        await access.RequireWorkOrderIdentity(rootId, token);
        var journal = new MainOwnerOperationJournalV1(_db);
        var row = committedOnly
            ? await journal.ReadCommitted(IntakeJournal, rootId, token)
            : await journal.Read(IntakeJournal, rootId, token);
        if (row is null) throw IntakeMissing();
        var receipt = DecodeIntake(row, rootId, access.ActorId);
        if (receipt.SnapshotId != snapshotId) throw IntakeMissing();
        var snapshot = await ReadIntakeSnapshot(journal, receipt, access.ActorId, token, committedOnly);
        await CheckIntakeSources(access, receipt, snapshot, token);
        access.AtCommit(t => access.RequireWorkOrderIdentity(rootId, t));
        return (receipt, snapshot);
    }

    internal async Task CheckIntakeSources(OperationsAccessV1 access, WorkOrderIntakeReceiptV1 receipt,
        WorkOrderManufacturingSnapshotV1 snapshot, CancellationToken token)
    {
        if (!access.OwnsContext(_db)) throw IntakeMissing();
        var lease = await IntakeFence.AcquireAsync(token);
        var reservation = await IntakeReservations.ReadOriginalAsync(_db, lease, receipt.Intent, token);
        if (reservation.Receipt?.Reference != snapshot.Reservation.Reference) throw IntakeMissing();
        if (snapshot.Deviation != null)
        {
            var claims = _intakeClaims ?? throw IntakeError("AUTHORITY_FENCE_UNAVAILABLE", 503);
            if (await claims.ReadForQualityAsync(_db, lease, access, receipt.Intent, token) is null)
                throw IntakeMissing();
        }
        await IntakeBaselines.Source(access, snapshot.Source.Baseline, current: false, token);
    }

    internal async Task<ReleaseUseScope> HoldReleasedIntakeWithinOwner(OperationsAccessV1 access, ScopeAuthorizationLeaseV1 lease,
        WorkOrderIntakeReceiptV1 receipt, WorkOrderManufacturingSnapshotV1 snapshot, CancellationToken ct)
    {
        var intake = await new MainOwnerOperationJournalV1(_db).ReadCommitted(IntakeJournal, receipt.WorkOrderId, ct);
        if (intake?.Input is not { } input || !MainOwnerOperationJournalV1.Matches(intake, input))
            throw IntakeError("OPERATIONS_OUTCOME_UNKNOWN", 503);
        using var command = JsonDocument.Parse(input);
        if (!command.RootElement.TryGetProperty("Cp22SourcePortionId", out var portion))
            throw IntakeError("OPERATIONS_OUTCOME_UNKNOWN", 503);
        if (portion.ValueKind != JsonValueKind.Null)
            throw IntakeError("WORK_ORDER_SOURCE_CURRENT_REQUIRED", 409);

        var expected = new ReleaseReservationExpected(receipt.Intent, snapshot.Reservation.Reference);
        var reservation = await IntakeReservations.HoldCreatedForAdmissionAsync(_db, lease, expected, ct);
        var applicability = reservation.Policy.Applicability.SingleOrDefault(x => x.Condition == "DEV");
        DeviationClaimAdmission? deviation = null;
        if (applicability is { Required: true } && snapshot.Deviation is { Seals.Length: > 0 } original && _intakeClaims is { } claims)
            deviation = await claims.HoldCreatedForAdmissionAsync(_db, lease, expected, original.Seals, ct);
        else if (applicability is not { Required: false } || string.IsNullOrWhiteSpace(applicability.Basis) || snapshot.Deviation is not null)
            throw IntakeError("DEV_CLAIM_NOT_CONFIRMED", 409);

        var current = await IntakeBaselines.Source(access, snapshot.Source.Baseline, current: true, ct);
        if (current.OriginalJson != snapshot.BaselineOriginal || reservation.Intent.Request != snapshot.Source ||
            MainOwnerOperationJournalV1.Digest(MainOwnerOperationJournalV1.Encode(reservation.Original)) !=
            MainOwnerOperationJournalV1.Digest(MainOwnerOperationJournalV1.Encode(snapshot.Reservation)))
            throw IntakeError("WORK_ORDER_ENGINEERING_CHANGED", 412);
        if (snapshot.Source.Purpose == "PRODUCTION") throw IntakeError("REL_REQUIRED_FENCED", 409);

        await Confirm(ct);
        access.AtCommit(Confirm);
        return reservation.Scope;

        async Task Confirm(CancellationToken token)
        {
            if (deviation is null) await reservation.ConfirmAsync(token);
            else await deviation.ConfirmAsync(token);
        }
    }

    internal static WorkOrderIntakeReceiptV1 DecodeIntake(MainOwnerOperationJournalV1.Original row, Guid root, Guid actor)
    {
        if (row.Actor != actor) throw IntakeMissing();
        var receipt = JsonSerializer.Deserialize<WorkOrderIntakeReceiptV1>(row.Result);
        if (row.State != "COMMITTED" || row.Contract != IntakeJournal || receipt?.WorkOrderId != root
            || receipt.Intent.ReservedRoot != root || !row.Objects.SequenceEqual([root, receipt.SnapshotId]))
            throw IntakeError("OPERATIONS_OUTCOME_UNKNOWN", 503);
        return receipt;
    }

    internal static async Task<WorkOrderManufacturingSnapshotV1> ReadIntakeSnapshot(MainOwnerOperationJournalV1 journal,
        WorkOrderIntakeReceiptV1 receipt, Guid actor, CancellationToken ct, bool committedOnly = false)
    {
        var row = committedOnly
            ? await journal.ReadCommitted(SnapshotJournal, receipt.SnapshotId, ct)
            : await journal.Read(SnapshotJournal, receipt.SnapshotId, ct);
        if (row?.Contract != SnapshotJournal || row.Actor != actor || row.State != "COMMITTED"
            || !row.Objects.SequenceEqual([receipt.WorkOrderId])
            || MainOwnerOperationJournalV1.Digest(row.Result) != receipt.SnapshotDigest)
            throw IntakeError("OPERATIONS_OUTCOME_UNKNOWN", 503);
        var snapshot = JsonSerializer.Deserialize<WorkOrderManufacturingSnapshotV1>(row.Result);
        if (snapshot?.RootId != receipt.WorkOrderId || snapshot.Id != receipt.SnapshotId)
            throw IntakeError("OPERATIONS_OUTCOME_UNKNOWN", 503);
        return snapshot;
    }
}
