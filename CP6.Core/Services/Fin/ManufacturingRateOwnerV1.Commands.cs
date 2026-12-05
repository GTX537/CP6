using System.Text.Json;
using System.Text.Json.Serialization;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using static CP6.Core.Services.Fin.ManufacturingFinanceScopeV1;
using static CP6.Core.Services.Fin.ManufacturingRateStoreV1;

namespace CP6.Core.Services.Fin;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ManufacturingRateDraftCommandV1(Guid CommandId, Guid? PreviousRateId,
    string Currency, ManufacturingRateDraftV1 Draft);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ManufacturingRateStepCommandV1(Guid CommandId, long ExpectedRevision, string Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ManufacturingRateActionCommandV1(Guid CommandId, string Kind, long ExpectedRevision,
    Guid? PreviewToken, long? ExpectedControlRevision, string? Reason);

public sealed partial class ManufacturingRateOwnerV1
{
    private const string RatesRoute = "/api/fin/cost/v1/rates";
    internal const string RateAdoptionJournal = "Main.Fin.ManufacturingRate.v1/";
    internal const string RateAdoptionContract = "FIN-COST-01.RATE-RELEASE.v1";
    private static readonly JsonSerializerOptions CommandWire = new(JsonSerializerDefaults.Web);

    private static bool OwnsCommandRoute(string route) => route is RatesRoute
        or RatesRoute + "/{id}/revisions" or RatesRoute + "/{id}/submit" or RatesRoute + "/{id}/review"
        or RatesRoute + "/{id}/actions";

    public Task<ManufacturingRateStatusV1> CreateVersionAsync(Guid context, Guid? previous, ManufacturingRateDraftCommandV1 command,
        CancellationToken ct)
    {
        var route = previous == null ? RatesRoute : RatesRoute + "/{id}/revisions";
        var identity = FinanceCostCommandIdentityV1.Create(command.CommandId, route,
            new { previous, command }, new { command.PreviousRateId });
        return RunCommandAsync(context, Draft, previous == null ? "RATE_DRAFT" : "RATE_REVISE", identity,
            async (ledger, access, token) =>
            {
                var input = command.Draft;
                if (command.PreviousRateId != previous || input?.CostCenter == null || input.From == default
                    || input.ToExclusive <= input.From || command.Currency != ledger.Currency)
                    throw Error("RATE_DRAFT_INVALID", 422);
                var rate = new RateRow
                {
                    Id = Guid.NewGuid(), Maker = access.ActorId, WorkCenterId = input.WorkCenterId,
                    OperationId = input.OperationProfileId, CenterId = input.CostCenter.RootId,
                    CenterVersionId = input.CostCenter.VersionId, PolicyVersionId = input.PolicyVersionId, BasisId = input.BasisId,
                    From = input.From, ToExclusive = input.ToExclusive, PreviousRateId = previous,
                    LaborRate = ParseRate(input.LaborRate), OverheadRate = ParseRate(input.OverheadRate),
                };
                await RequireReadableAsync(access, rate, token);
                if (previous is Guid preceding)
                {
                    var prior = await RequireManagedHeadAsync(ledger, access, preceding, token);
                    if (prior.WorkCenterId != rate.WorkCenterId || prior.OperationId != rate.OperationId)
                        throw MissingRate();
                    if (prior.State is not ("DRAFT" or "RELEASED") || prior.State == "DRAFT" && prior.Maker != access.ActorId)
                        throw Error("RATE_STATE_INVALID", 409);
                    if ((await store.ControlAsync(ledger.Id, prior, token))?.State == "RETIRED")
                        throw Error("RATE_RETIRED", 409);
                }
                await scope.RequireLocatorAsync(ledger.Id, access.ActorId, input.CostCenter, token);
                await RequireSourcesAsync(ledger, access, rate, true, token);
                await PinSourcesAsync(access, rate, true, token);
                if (!await store.ReserveManagedAsync(ledger.Id, rate, previous, token))
                {
                    await RequireRootVisibilityAsync(ledger, access, rate, token);
                    throw Error(previous == null ? "RATE_ROOT_ALREADY_EXISTS" : "RATE_VERSION_STALE", previous == null ? 409 : 412);
                }
                if (previous == null)
                {
                    var revision = await store.AdvanceHeadAsync(ledger.Id, rate, token);
                    await store.AppendControlAsync(ledger.Id, rate, revision, access.ActorId, "SUSPENDED", "首版待专业发布", token);
                }
                return new(rate.Id, "DRAFT", 1) { PreviousRateId = previous };
            }, ct);
    }

    public Task<ManufacturingRateStatusV1> AdvanceVersionAsync(Guid context, Guid id, bool review,
        ManufacturingRateStepCommandV1 command, CancellationToken ct)
    {
        var route = RatesRoute + (review ? "/{id}/review" : "/{id}/submit");
        var identity = FinanceCostCommandIdentityV1.Create(command.CommandId, route, new { id, command },
            new { command.ExpectedRevision });
        return RunCommandAsync(context, review ? Review : Draft, review ? "RATE_REVIEW" : "RATE_SUBMIT", identity,
            async (ledger, access, token) =>
            {
                var rate = await RequireManagedHeadAsync(ledger, access, id, token);
                RequireReason(command.Reason);
                return review ? await ReviewAsync(ledger, access, rate, command.ExpectedRevision, token)
                    : await SubmitAsync(ledger, access, rate, command.ExpectedRevision, token);
            }, ct);
    }

    public Task<ManufacturingRatePreviewV1> PreviewVersionAsync(Guid context, Guid id, ManufacturingRateTransitionV1 command,
        CancellationToken ct)
        => scope.WithContextAsync(owner, context, Release, true, async (ledger, access, token) =>
        {
            var rate = await RequireManagedHeadAsync(ledger, access, id, token);
            return await PreviewAsync(ledger, access, rate, command.ExpectedRevision, true, token);
        }, ct, serializable: true);

    public Task<ManufacturingRateStatusV1> ApplyVersionAsync(Guid context, Guid id, ManufacturingRateActionCommandV1 command,
        CancellationToken ct)
    {
        var identity = FinanceCostCommandIdentityV1.Create(command.CommandId, RatesRoute + "/{id}/actions", new { id, command },
            new { command.ExpectedRevision, command.ExpectedControlRevision, command.PreviewToken });
        return RunCommandAsync(context, Release, "RATE_ACTION", identity, async (ledger, access, token) =>
        {
            var rate = await RequireManagedHeadAsync(ledger, access, id, token);
            await RequireTimelineVisibilityAsync(ledger, access, await store.SegmentsAsync(ledger.Id, rate, token), token);
            var current = await store.ControlAsync(ledger.Id, rate, token);
            if (command.ExpectedControlRevision != (current?.Revision ?? 0))
                throw Error("RATE_CONTROL_STALE", 412);
            if (current?.State == "RETIRED")
                throw Error("RATE_RETIRED", 409);
            if (command.Kind == "PUBLISH" && command.PreviewToken is Guid preview && command.Reason == null)
            {
                Expect(rate, command.ExpectedRevision, "APPROVED");
                var use = await PrepareMasterUseAsync(context, ledger, access, rate, command.CommandId, token);
                var published = await PublishAsync(ledger, access, rate, preview, true, token);
                if (use != null)
                    await RecordMasterUseAsync(ledger, access, rate, published, command, use, token);
                return published;
            }
            if (command.PreviewToken != null || current == null || command.Kind is not ("SUSPEND" or "ACTIVATE" or "RETIRE"))
                throw Error("RATE_CONTROL_INVALID", 422);
            Expect(rate, command.ExpectedRevision, "RELEASED");
            RequireReason(command.Reason);
            var state = command.Kind switch { "SUSPEND" => "SUSPENDED", "ACTIVATE" => "ACTIVE", _ => "RETIRED" };
            if (state == current.State)
                throw Error("RATE_STATE_INVALID", 409);
            var qualification = await scope.QualificationAsync(ledger.Id, access.ActorId, Release, token);
            if (state == "ACTIVE")
                await RequireSourcesAsync(ledger, access, rate, false, token);
            access.AtCommit(async final =>
            {
                if (await scope.QualificationAsync(ledger.Id, access.ActorId, Release, final) != qualification)
                    throw Error("FINANCE_QUALIFICATION_REQUIRED", 403);
            });
            var head = await store.AdvanceHeadAsync(ledger.Id, rate, token);
            await store.AppendControlAsync(ledger.Id, rate, head, access.ActorId, state, command.Reason!, token);
            return new(rate.Id, state, head);
        }, ct);
    }

    public Task<object> ReadVersionAsync(Guid context, Guid id, CancellationToken ct)
        => scope.WithContextAsync<object>(owner, context, "view", false, async (ledger, access, token) =>
        {
            var rate = await store.RateAsync(ledger.Id, id, token);
            await RequireReadableAsync(access, rate, token);
            var head = await store.ManagedHeadAsync(ledger.Id, rate, token);
            if (head == null)
                throw MissingRate();
            if (head != id)
                await RequireReadableAsync(access, await store.RateAsync(ledger.Id, head.Value, token), token);
            var control = await store.ControlAsync(ledger.Id, rate, token);
            var segments = await store.SegmentsAsync(ledger.Id, rate, token);
            await RequireTimelineVisibilityAsync(ledger, access, segments, token);
            return new
            {
                rateId = id, rate.State, rate.Revision, isCurrent = head == id,
                rate.PreviousRateId,
                controlState = control?.State ?? "SUSPENDED", controlRevision = control?.Revision ?? 0,
                timelineRevision = await store.HeadAsync(ledger.Id, rate, token), segments, ledger.Currency,
                rate.WorkCenterId, rate.OperationId, rate.CenterId, rate.CenterVersionId, rate.PolicyVersionId, rate.BasisId,
                workCenterSource = rate.WorkCenterSource, rate.OperationSourceVersion,
                laborRate = StandardBasisBodyV1.DecimalText(rate.LaborRate), laborUnit = "PERSON_HOUR",
                overheadRate = StandardBasisBodyV1.DecimalText(rate.OverheadRate), overheadUnit = "MACHINE_HOUR",
            };
        }, ct);

    public async Task<ManufacturingRateStatusV1> ReadCommandAsync(Guid context, Guid commandId, CancellationToken ct)
    {
        try
        {
            return await scope.WithContextAsync(owner, context, "view", false, async (ledger, access, token) =>
            {
                var binding = await journal.FindAsync(ledger.Id, commandId, token);
                if (binding == null || !OwnsCommandRoute(binding.Route))
                    throw MissingRate();
                var terminal = await journal.ReadTerminalAsync(ledger.Id, commandId, token)
                    ?? throw Error("AUTHORITY_UNAVAILABLE", 503);
                await RequireCommandVisibilityAsync(ledger.Id, terminal, access, token);
                return JsonSerializer.Deserialize<ManufacturingRateStatusV1>(terminal.Result, CommandWire)!;
            }, ct);
        }
        catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404)
        {
            throw Error("NOT_FOUND_OR_NOT_VISIBLE", 404);
        }
    }

    private async Task RequireCommandVisibilityAsync(Guid ledger, FinanceCostCommandJournalV1.Terminal terminal,
        OperationsAccessV1 access, CancellationToken ct)
    {
        var id = ManufacturingCostMasterOwnerV1.CommandVersion(terminal);
        var rate = await store.RateAsync(ledger, id, ct);
        await RequireReadableAsync(access, rate, ct);
        if (rate.PreviousRateId is Guid previous)
            await RequireReadableAsync(access, await store.RateAsync(ledger, previous, ct), ct);
    }

    private Task<ManufacturingRateStatusV1> RunCommandAsync(Guid context, string action, string operation,
        FinanceCostCommandIdentityV1 identity, Func<LedgerRow, OperationsAccessV1, CancellationToken, Task<ManufacturingRateStatusV1>> write,
        CancellationToken ct)
    {
        return EngineeringIterationService.RetrySerialization(Execute, ct);

        Task<ManufacturingRateStatusV1> Execute()
        {
            FinanceCostCommandJournalV1.Binding? prior = null;
            return scope.WithContextAsync(owner, context, action, true, async (ledger, access, token) =>
            {
                if (prior != null)
                {
                    if (!OwnsCommandRoute(prior.Route))
                        throw Error("NOT_FOUND_OR_NOT_VISIBLE", 404);
                    var terminal = await journal.ReadTerminalAsync(ledger.Id, identity.CommandId, token)
                        ?? throw Error("AUTHORITY_UNAVAILABLE", 503);
                    await RequireCommandVisibilityAsync(ledger.Id, terminal, access, token);
                    if (!prior.Matches(access.ActorId, identity))
                        throw Error("COMMAND_IDENTITY_CONFLICT", 409);
                    return JsonSerializer.Deserialize<ManufacturingRateStatusV1>(terminal.Result, CommandWire)!;
                }

                var status = (await write(ledger, access, token)) with { CommandId = identity.CommandId };
                await journal.BindAsync(ledger.Id, access.ActorId, identity, token);
                await journal.RecordAsync(ledger.Id, identity, Guid.NewGuid(), operation, status.RateId,
                    "COST_RATE_COMMAND_RESULT", status, token);
                if (operation == "RATE_ACTION")
                    await store.EnqueueNoticeAsync(ledger, status, identity.CommandId, token);
                await new MainOwnerOperationJournalV1(db).Store("Main.Fin.ManufacturingRate.Commands.v1/" + ledger.Id.ToString("N"),
                    "FIN-COST-01.RATE-COMMAND.v1", identity.CommandId, access.ActorId,
                    identity.CanonicalBody ?? throw Error("FINANCE_COMMAND_BODY_UNAVAILABLE", 503),
                    status, [status.RateId], new { operation, identity.Route, status.RateId }, token);
                return status;
            }, ct, async (ledger, token) =>
            {
                prior = await journal.FindAsync(ledger.Id, identity.CommandId, token);
                return prior == null ? action : "view";
            }, serializable: true);
        }
    }

    private sealed record RateCenterUse(FinMasterUseParticipantV1 Participant, FinMasterUseSubjectV1 Subject,
        FinancialSourceRefV1 Intent, FinancialSourceRefV1 Receipt);

    private async Task<RateCenterUse?> PrepareMasterUseAsync(Guid context, LedgerRow ledger, OperationsAccessV1 access,
        RateRow rate, Guid commandId, CancellationToken ct)
    {
        if (financeMaster == null)
            throw Error("OWNER_PARTICIPANT_UNPROVEN", 503);
        await GlAccountScopeGateV1.Enter(db, ledger.Id, false, ct);
        var registration = await financeMaster.RateAttributionRegistrationAsync(ledger.Id, ct);
        if (registration == null)
            return null;
        if (registration.JournalPrefix != RateAdoptionJournal || registration.ResultContract != RateAdoptionContract)
            throw Error("CONSUMER_REGISTRATION_UNPROVEN", 422);

        const string purpose = "COST_ATTRIBUTION";
        var member = await financeMaster.JoinConsumerAsync(this, purpose, context, _ => Task.FromResult(access.ActorId),
            async (original, token) =>
            {
                var terminal = await journal.ReadTerminalAsync(ledger.Id, original, token) ?? throw MissingRate();
                await RequireCommandVisibilityAsync(ledger.Id, terminal, access, token);
            }, ct);
        var bound = await db.Database.SqlQuery<RateCenterBinding>($"""
            SELECT master_root_id AS "Root",master_version_id AS "Version"
            FROM cp6_fin_mfg_v1.rate_center_bindings WHERE (tenant_id,ledger_id,center_id,center_version_id)
                =({db.CurrentTenantId},{ledger.Id},{rate.CenterId},{rate.CenterVersionId})
            """).SingleOrDefaultAsync(ct) ?? throw Error("RATE_CENTER_BINDING_UNPROVEN", 422);
        var exactVersion = await financeMaster.RequireRateCenterRefAsync(ledger.Id, bound.Root, bound.Version,
            access.ActorId, rate.OperationId, rate.From, rate.ToExclusive, ct);
        var subject = new FinMasterUseSubjectV1(member.Scope, commandId.ToString("D"), rate.Id.ToString("D"),
            rate.From, ledger.Currency, purpose, [new("rate-center", bound.Root, exactVersion, purpose)]);
        var intent = await member.StageIntentAsync(subject, ct);
        var receipt = await member.EnlistAsync(intent, subject, ct);
        if (receipt.Replayed)
            throw Error("CONSUMER_RESULT_UNPROVEN", 409);
        return new(member, subject, intent, receipt.ReceiptRef);
    }

    private sealed record RateCenterBinding(Guid Root, Guid Version);

    private async Task RecordMasterUseAsync(LedgerRow ledger, OperationsAccessV1 access, RateRow rate,
        ManufacturingRateStatusV1 status, ManufacturingRateActionCommandV1 command, RateCenterUse use, CancellationToken ct)
    {
        var source = new MainOwnerOperationJournalV1(db);
        await source.Store(RateAdoptionJournal + ledger.Id.ToString("N"), RateAdoptionContract, command.CommandId, access.ActorId,
            FinanceCostCommandCanonicalV1.Bytes(new { rateId = rate.Id, command }),
            new { Status = status, MasterUseReceipts = new[] { use.Receipt } }, [rate.Id],
            new { action = "RATE_PUBLISH", rateId = rate.Id, masterUse = use.Receipt.Id }, ct);
        await use.Participant.FinalizeAsync(use.Intent, use.Subject, use.Receipt, command.CommandId, rate.Id, ct);
    }

    private async Task<RateRow> RequireManagedHeadAsync(LedgerRow ledger, OperationsAccessV1 access, Guid id, CancellationToken ct)
    {
        var rate = await store.RateAsync(ledger.Id, id, ct);
        await RequireReadableAsync(access, rate, ct);
        var head = await store.ManagedHeadAsync(ledger.Id, rate, ct);
        if (head == null)
            throw MissingRate();
        if (head != id)
        {
            await RequireReadableAsync(access, await store.RateAsync(ledger.Id, head.Value, ct), ct);
            throw Error("RATE_VERSION_STALE", 412);
        }
        return rate;
    }

    private async Task RequireRootVisibilityAsync(LedgerRow ledger, OperationsAccessV1 access, RateRow rate, CancellationToken ct)
    {
        var head = await store.ManagedHeadAsync(ledger.Id, rate, ct);
        var rows = await store.Versions(ledger.Id).Where(row => row.WorkCenterId == rate.WorkCenterId
            && row.OperationId == rate.OperationId && (head == null || row.Id == head)).ToArrayAsync(ct);
        foreach (var row in rows)
            await RequireReadableAsync(access, row, ct);
    }

    private async Task RequireTimelineVisibilityAsync(LedgerRow ledger, OperationsAccessV1 access,
        ManufacturingRateSegmentV1[] segments, CancellationToken ct)
    {
        foreach (var id in segments.Select(segment => segment.RateId).Distinct())
            await RequireReadableAsync(access, await store.RateAsync(ledger.Id, id, ct), ct);
    }

    private async Task RequireReadableAsync(OperationsAccessV1 access, RateRow rate, CancellationToken ct)
    {
        try
        {
            await access.ActionAsync(OperationsOwnerV1.FinCost, "view", ct);
            var gate = await ManufacturingRateReadGateV1.OpenAsync(db, access, ct);
            await gate.RequireAsync([(rate.WorkCenterId, rate.Maker)], ct);
            await RequireProductScopeAsync(access, rate, ct);
        }
        catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404)
        {
            throw MissingRate();
        }
    }

    // 当前使用前重新核验资源 Owner 的准确版本和原工序行版本。历史披露仍使用普通读门。
    private async Task PinSourcesAsync(OperationsAccessV1 access, RateRow rate, bool capture, CancellationToken ct)
    {
        var resource = new ResourceSourceStoreV1(db);
        var workCenterAccess = await access.SourceAsync(OperationsOwnerV1.WorkCenter, ct);
        ResourceSourceVersionV1 center;
        if (db.Database.CurrentTransaction?.GetDbTransaction().IsolationLevel == System.Data.IsolationLevel.Serializable)
            center = await resource.ReadSnapshot(workCenterAccess, "WORK_CENTER", rate.WorkCenterId, ct);
        else
        {
            await resource.FenceReadWithinOwnerAsync(ct);
            center = await resource.Read(workCenterAccess, "WORK_CENTER", rate.WorkCenterId, null, ct);
        }
        var operation = await db.ProductProcesses.AsNoTracking().Where(row => row.Id == rate.OperationId && !row.IsDeleted)
            .Select(row => new { row.RowVersion, row.WgCd }).SingleOrDefaultAsync(ct);
        var centerCode = center.Source.GetProperty("master").GetProperty("code").GetString();
        if (operation?.RowVersion == null || !center.SourceEnabled || centerCode == null
            || operation.WgCd != null && !string.Equals(centerCode.TrimEnd(), operation.WgCd.TrimEnd(), StringComparison.Ordinal))
            throw Error("RATE_SOURCE_VERSION_UNAVAILABLE", 422);
        if (capture)
        {
            rate.WorkCenterSourceJson = JsonSerializer.Serialize(center.Reference);
            rate.OperationSourceVersion = operation.RowVersion;
        }
        else if (rate.WorkCenterSource != center.Reference || !operation.RowVersion.AsSpan().SequenceEqual(rate.OperationSourceVersion))
        {
            throw Error("RATE_SOURCE_VERSION_STALE", 412);
        }
    }

    private static void RequireReason(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 1000)
            throw Error("RATE_REASON_REQUIRED", 422);
    }

    private static OrderPriceCorrectionException MissingRate() => ManufacturingRateReadGateV1.MissingRate();
}
