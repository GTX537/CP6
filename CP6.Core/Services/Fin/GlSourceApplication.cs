using CP6.Core.EFDbContext;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Fin;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Fin.GlSourceWireV1;

namespace CP6.Core.Services.Fin;

/// <summary>原始包、完整计划和不可变草稿在调用方的真实 PostgreSQL 事务内办理。</summary>
public sealed partial class GlSourceApplication(CP6Context db, IDataProtectionProvider protection,
    IEnumerable<IGlSourceOriginalOwnerV1> sourceOwners, GlAccountWorkflowOwnerV1? accountOwner = null,
    IGlAccountingPolicyOwnerV1? policyOwner = null)
{
    public const string Resource = "fin-journal";
    private const string Manual = "MANUAL";
    private const string GlOwner = "Finance GL";
    private readonly GlSourceStoreV1 store = new(db, protection);
    private readonly GlDraftSelectionsV1 selections = new(protection, db.CurrentTenantId, accountOwner);
    private readonly IReadOnlyDictionary<string, IGlSourceOriginalOwnerV1> owners =
        sourceOwners.ToDictionary(owner => owner.Owner, StringComparer.Ordinal);

    public async Task<GlSourceReceiveResultV1> ReceiveInUowAsync(GlSourceProducerV1 producer, byte[] original, CancellationToken ct,
        bool allowNew = true)
    {
        RequireTransaction();
        var (envelope, core) = Envelope(original);
        var ledger = await ServiceLedger(producer, ct);
        if (envelope.Scope != producer.Scope || envelope.ProducerOwner != producer.Owner) throw Hidden();
        owners.TryGetValue(producer.Owner, out var owner);

        var inbox = await store.Inbox(ledger.Id, producer.Owner, envelope.TransportEventId, ct);
        var replay = await CheckTransport(ledger.Id, producer, envelope.TransportEventId, original, inbox, allowNew, ct);
        if (replay is not null) return replay;
        if (!allowNew) throw Error("GL_ACTION_DENIED", 403);

        if (inbox is null && owner is not null
            && !await owner.CanReadInUowAsync(db, envelope, producer.PrincipalId, ct)) throw Hidden();
        var proof = owner is null ? null : await owner.ResolveInUowAsync(db, envelope, ct);
        if (proof is not null && !GlPostingPlanV1.Verifies(envelope, core, proof))
            throw Error("SOURCE_ORIGINAL_MISMATCH", 409);
        var adoption = proof is null || !GlPostingPlanV1.CompleteSourceEvidence(envelope, proof)
            ? null : await Published(ledger, envelope, proof, ct);
        var period = adoption is null ? null : await Period(envelope.BusinessDate);

        await store.Lock(ledger.Id, "transport", new { producer.Owner, envelope.TransportEventId }, ct);
        inbox = await store.Inbox(ledger.Id, producer.Owner, envelope.TransportEventId, ct);
        replay = await CheckTransport(ledger.Id, producer, envelope.TransportEventId, original, inbox, allowNew, ct);
        if (replay is not null) return replay;

        if (adoption is null || period is null)
        {
            if (inbox is null) await store.AddInbox(ledger.Id, producer, envelope, original, ct);
            return new("PENDING_VALIDATION", envelope.TransportEventId, null, null, null, null);
        }

        await LockSource(ledger.Id, envelope, ct);
        if (!await adoption.StillCurrent(ct))
        {
            if (inbox is null) await store.AddInbox(ledger.Id, producer, envelope, original, ct);
            return new("PENDING_VALIDATION", envelope.TransportEventId, null, null, null, null);
        }
        var existing = await store.ExactSource(ledger.Id, envelope, ct);
        if (existing is not null)
        {
            var prior = await RequireReadableSource(ledger.Id, existing, producer.PrincipalId, ct);
            if (!prior.Core.AsSpan().SequenceEqual(core))
                return await RejectSourceConflict(ledger.Id, producer, envelope.TransportEventId, existing.Id,
                    "SOURCE_CONTENT_CONFLICT", original, ct);
            var canonical = await store.Canonical(ledger.Id, existing.Id, ct)
                ?? throw new InvalidOperationException("GL 原始收据缺失。");
            var alias = new GlSourceStoreV1.ReceiptRow(Guid.NewGuid(), existing.Id, canonical.Id, envelope.TransportEventId);
            if (inbox is null) await store.AddInbox(ledger.Id, producer, envelope, original, ct);
            await store.AddReceipt(ledger.Id, producer.Owner, envelope.TransportEventId, alias, ct);
            if (!await adoption.StillCurrent(ct)) throw Error("GL_SOURCE_EVIDENCE_UNPROVEN", 503);
            return await Recorded(producer.Scope, ledger.Id, alias, ct);
        }

        var predecessor = await store.LatestSource(ledger.Id, envelope, ct);
        if (predecessor is not null)
        {
            var prior = await RequireReadableSource(ledger.Id, predecessor, producer.PrincipalId, ct);
            var priorRef = EventReference(predecessor.Id, predecessor.Generation, prior.Core);
            var hasPosted = await store.HasPosted(ledger.Id, predecessor.Id, ct);
            if (hasPosted ? envelope.CorrectionOf != priorRef : envelope.SupersedesUnposted != priorRef)
                return await RejectSourceConflict(ledger.Id, producer, envelope.TransportEventId, predecessor.Id,
                    "SOURCE_CONTENT_CONFLICT", original, ct);
        }
        else if (envelope.CorrectionOf is not null || envelope.SupersedesUnposted is not null)
            throw Error("SOURCE_PREDECESSOR_UNPROVEN");

        var id = Guid.NewGuid();
        var next = new GlSourceStoreV1.EventRow(id, producer.Owner, envelope.EventType,
            checked((predecessor?.Generation ?? 0) + 1), period.Id, envelope.BusinessDate, []);
        await store.AddEvent(ledger.Id, next, predecessor?.Id, envelope.SourceFactId, envelope.SourceLineId,
            envelope.SourceVersion, Hash(Bytes(envelope.PolicyRef)), original, ct);
        var receipt = new GlSourceStoreV1.ReceiptRow(Guid.NewGuid(), id, null, envelope.TransportEventId);
        if (inbox is null) await store.AddInbox(ledger.Id, producer, envelope, original, ct);
        await store.AddReceipt(ledger.Id, producer.Owner, envelope.TransportEventId, receipt, ct);
        await store.EnqueueSourceRecorded(ledger.Id, receipt, ct);
        if (!await adoption.StillCurrent(ct)) throw Error("GL_SOURCE_EVIDENCE_UNPROVEN", 503);
        return await Recorded(producer.Scope, ledger.Id, receipt, ct);
    }

    public async Task<GlSourceReceiveResultV1> SourceOriginalInUowAsync(GlSourceProducerV1 producer,
        Guid transportId, CancellationToken ct)
    {
        RequireTransaction();
        var ledger = await ServiceLedger(producer, ct);
        var inbox = await store.Inbox(ledger.Id, producer.Owner, transportId, ct);
        if (inbox is null || inbox.ActorId != producer.PrincipalId) throw Hidden();
        var receipt = await store.Receipt(ledger.Id, producer.Owner, transportId, ct);
        if (receipt is null)
        {
            await OpenReadableSource(ledger.Id, producer.Owner, "inbox", inbox.Original, producer.PrincipalId, ct);
            return new("PENDING_VALIDATION", transportId, null, null, null, null);
        }
        var source = await store.Event(ledger.Id, receipt.EventId, ct) ?? throw Hidden();
        await RequireReadableSource(ledger.Id, source, producer.PrincipalId, ct);
        return await Recorded(producer.Scope, ledger.Id, receipt, ct);
    }

    internal async Task<GlLedgerV1[]> LedgerChoices(UserPermissionContext current, string environment, CancellationToken ct)
    {
        RequireTransaction();
        await RequireOrdinaryRead(current, ct);
        return await store.Ledgers(current.UserId, environment, ct);
    }

    internal async Task<GlLedgerV1> OpenLedger(UserPermissionContext current, Guid ledger, string environment, CancellationToken ct)
    {
        RequireTransaction();
        await RequireOrdinaryRead(current, ct);
        return await store.Ledger(current.UserId, ledger, environment, ct) ?? throw Hidden();
    }

    internal async Task<GlCommandResultV1> PrepareInUowAsync(GlLedgerV1 ledger, UserPermissionContext current,
        Guid eventId, GlPrepareCommandV1 command, CancellationToken ct)
    {
        RequireTransaction();
        Ensure(command.CommandId != Guid.Empty && command.SourceReceiptId != Guid.Empty && command.ExpectedRevision >= 0
            && command.Reason is { Length: > 0 and <= 500 }, "GL_PREPARE_INVALID");
        Reference(command.PolicyRef);
        var evt = await store.Event(ledger.Id, eventId, ct) ?? throw Hidden();
        var (envelope, core) = await RequireReadableSource(ledger.Id, evt, current.UserId, ct);
        var route = $"POST/events/{eventId:D}/prepare";
        var request = Bytes(command);
        var prior = await Replay(ledger, current, command.CommandId, route, request, ct);
        if (prior is not null) return prior;

        var resolved = await owners[evt.Producer].ResolveInUowAsync(db, envelope, ct);
        var adoption = resolved is not null && GlPostingPlanV1.Verifies(envelope, core, resolved)
            && GlPostingPlanV1.CompleteSourceEvidence(envelope, resolved)
            ? await Published(ledger, envelope, resolved, ct) : null;
        var period = await FiscalPeriodWriteGateV1.ForIdAsync(db, evt.PeriodId);
        await store.Lock(ledger.Id, "command", new { current.UserId, command.CommandId }, ct);
        prior = await Replay(ledger, current, command.CommandId, route, request, ct);
        if (prior is not null) return prior;
        await RequireAction(current, "prepare", ct);

        await LockSource(ledger.Id, envelope, ct);
        await store.Lock(ledger.Id, "event", eventId, ct);
        var canonical = await store.Canonical(ledger.Id, eventId, ct);
        if (canonical is null || canonical.Id != command.SourceReceiptId) throw Hidden();
        if (await store.HasPosted(ledger.Id, eventId, ct)) throw Error("GL_PLAN_FROZEN", 409);
        var latest = await store.LatestSource(ledger.Id, envelope, ct);
        if (latest?.Id != evt.Id) throw Error("GL_SOURCE_SUPERSEDED", 409);
        if (command.PolicyRef != envelope.PolicyRef) throw Error("GL_PLAN_POLICY_CONFLICT", 409);
        var oldPlan = await store.Plan(ledger.Id, eventId, ct);
        if ((oldPlan?.Revision ?? 0) != command.ExpectedRevision) throw Error("GL_PLAN_STALE", 409);
        if (oldPlan?.Readiness == "READY") throw Error("GL_PLAN_FROZEN", 409);
        if (adoption is null || resolved is null || !await adoption.StillCurrent(ct))
            throw Error("GL_SOURCE_EVIDENCE_UNPROVEN", 503);
        RequireDraftPeriod(period, evt.BusinessDate);
        var (plan, journals) = GlPostingPlanV1.Build(eventId, checked(command.ExpectedRevision + 1), evt.PeriodId,
            envelope, resolved, oldPlan?.Legs.ToDictionary(leg => leg.LegKey, StringComparer.Ordinal)
                ?? new Dictionary<string, GlPlanLegV1>(StringComparer.Ordinal));
        await store.AddPlan(ledger.Id, plan, ct);
        foreach (var leg in plan.Legs)
        {
            if (oldPlan is null) await store.AddLeg(ledger.Id, evt.Id, leg, ct);
            if (leg.NoEffectReceiptId is not null) await store.AddNoEffectReceipt(ledger.Id, plan, leg, ct);
            if (!journals.TryGetValue(leg.LegKey, out var lines)) continue;
            await store.AddRevision(ledger.Id, evt.Id, leg.JournalId, plan.Revision, plan.Revision,
                new { schema = "gl.journal/1.0", entryKind = "AUTO", plan.Scope, plan.EventId, leg.LegKey, leg.JournalId,
                    plan.SourceRef, plan.PolicyRef, voucherDate = evt.BusinessDate, lines, revision = plan.Revision },
                ct);
            foreach (var line in lines)
                foreach (var allocation in line.Allocations)
                    await store.AddAllocation(ledger.Id, leg.JournalId, plan.Revision, line.LineKey, allocation, ct);
        }
        var result = new GlCommandResultV1("COMPLETED", command.CommandId, eventId, null, plan.Revision, plan.State);
        await store.AddCommand(ledger.Id, current.UserId, route, request, result, ct);
        if (!await adoption.StillCurrent(ct)) throw Error("GL_SOURCE_EVIDENCE_UNPROVEN", 503);
        return result;
    }

    internal async Task<GlCommandResultV1> SaveDraftInUowAsync(GlLedgerV1 ledger, UserPermissionContext current,
        Guid? journalId, GlDraftCommandV1 command, CancellationToken ct)
    {
        RequireTransaction();
        Draft(command, journalId is null);
        var route = journalId is Guid id ? $"POST/journals/{id:D}/revisions" : "POST/journals";
        var request = Bytes(command);
        var prior = await Replay(ledger, current, command.CommandId, route, request, ct);
        if (prior is not null) return prior;

        var eventId = journalId is Guid target ? await ManualEvent(ledger.Id, target, ct) : Guid.NewGuid();
        var period = await Period(command.Draft.VoucherDate);
        await selections.Pin(ledger, command.Draft, ct);
        await store.Lock(ledger.Id, "command", new { current.UserId, command.CommandId }, ct);
        prior = await Replay(ledger, current, command.CommandId, route, request, ct);
        if (prior is not null) return prior;
        await RequireAction(current, journalId is null ? "add" : "revise", ct);
        await store.Lock(ledger.Id, "event", eventId, ct);
        RequireDraftPeriod(period, command.Draft.VoucherDate);

        if (command.Draft.Currency != ledger.Currency)
            throw Error("GL_DRAFT_CURRENCY_UNPROVEN");
        var journal = journalId ?? Guid.NewGuid();
        var head = journalId is null ? null : await store.Draft(ledger.Id, journal, null, ct);
        var oldPlan = journalId is null ? null : await store.Plan(ledger.Id, eventId, ct);
        if (journalId is not null && (head is null || oldPlan is null)) throw Hidden();
        if ((head?.Revision.Revision ?? 0) != command.ExpectedRevision) throw Error("GL_DRAFT_STALE", 412);
        if (head is not null && (head.Revision.State is not ("DRAFT" or "REJECTED") || await store.HasPosted(ledger.Id, eventId, ct)))
            throw Error("GL_DRAFT_FROZEN", 409);
        if (head is not null && await ApprovalPreventsRevision(ledger.Id, journal, head.Revision.Revision, ct))
            throw Error("GL_DRAFT_FROZEN", 409);

        var nextRevision = checked(command.ExpectedRevision + 1);
        var accountRefs = await selections.Resolve(ledger, current, journal, command.Draft, head, ct);
        var content = command.Draft with { Lines = command.Draft.Lines.Select(line => line with { Account = null }).ToArray() };
        var snapshot = new GlDraftRevisionV1(journal, eventId, nextRevision, period!.Id, content,
            [.. (head?.Revision.Makers ?? []).Append(current.UserId).Distinct()], "DRAFT", DateTimeOffset.UtcNow);
        var scope = ledger.Scope(db.CurrentTenantId);
        var manualBytes = Bytes(new { schema = "gl.manual/1.0", scope, eventId, journalId = journal,
            createdBy = current.UserId });
        var sourceRef = oldPlan?.SourceRef ?? new CostPolicyRefV1(GlOwner, eventId.ToString("D"), "1", Hash(manualBytes), "SOURCE_FACT");
        var leg = oldPlan?.Legs.Single() ?? new GlPlanLegV1(Manual, [], "UNRESOLVED", journal, Guid.NewGuid(),
            null, null, null, [], null, ["MANUAL_ACCOUNTING_POLICY", "MASTER_SELECTION"]);
        if (journalId is null)
        {
            var evt = new GlSourceStoreV1.EventRow(eventId, GlOwner, Manual, 1, period.Id, command.Draft.VoucherDate, []);
            await store.AddEvent(ledger.Id, evt, null, eventId.ToString("D"), Manual, "1", Hash(manualBytes), manualBytes, ct);
            await store.AddLeg(ledger.Id, eventId, leg, ct);
        }
        var plan = new GlEventPlanV1(eventId, nextRevision, period.Id, scope, sourceRef, null, "UNRESOLVED",
            "PENDING", [leg], null, DateTimeOffset.UtcNow);
        await store.AddPlan(ledger.Id, plan, ct);
        await store.AddRevision(ledger.Id, eventId, journal, nextRevision, plan.Revision, new GlStoredDraftV1(snapshot, accountRefs), ct);
        var result = new GlCommandResultV1("COMPLETED", command.CommandId, eventId, journal, nextRevision, "DRAFT");
        await store.AddCommand(ledger.Id, current.UserId, route, request, result, ct);
        return result;
    }

    internal async Task<GlDraftRevisionV1> DraftOriginal(GlLedgerV1 ledger, UserPermissionContext actor,
        Guid journal, long? revision, CancellationToken ct)
    {
        await ManualEvent(ledger.Id, journal, ct);
        var original = await store.Draft(ledger.Id, journal, revision, ct) ?? throw Hidden();
        return await selections.View(ledger, actor, original, ct);
    }

    internal async Task<IReadOnlyList<GlDraftRevisionV1>> Drafts(GlLedgerV1 ledger, int limit, CancellationToken ct)
    {
        var results = new List<GlDraftRevisionV1>();
        foreach (var id in await store.ManualJournals(ledger.Id, limit, ct))
            results.Add((await store.Draft(ledger.Id, id, null, ct) ?? throw Hidden()).Revision);
        return results;
    }

    internal Task<GlDraftAccountChoiceV1[]> JournalAccountChoices(GlLedgerV1 ledger, UserPermissionContext actor,
        DateOnly date, CancellationToken ct) => selections.Choices(ledger, actor, date, ct);

    internal async Task<GlEventPlanV1> EventOriginal(GlLedgerV1 ledger, Guid actor, Guid eventId, CancellationToken ct)
    {
        var row = await store.Event(ledger.Id, eventId, ct) ?? throw Hidden();
        var source = row.EventType == Manual ? null : (await RequireReadableSource(ledger.Id, row, actor, ct)).Envelope;
        return await store.Plan(ledger.Id, eventId, ct) ?? (source is null ? throw Hidden() :
            new GlEventPlanV1(eventId, 0, row.PeriodId, source.Scope, source.SourceRef, source.PolicyRef, "UNRESOLVED", "PENDING",
                [], null, DateTimeOffset.MinValue));
    }

    internal async Task<GlSourceViewV1> SourceReceipt(GlLedgerV1 ledger, Guid actor, Guid receiptId, CancellationToken ct)
    {
        var receipt = await store.SourceReceipt(ledger.Id, receiptId, ct) ?? throw Hidden();
        return await ViewSource(ledger, actor, receipt, ct);
    }

    internal async Task<IReadOnlyList<GlSourceViewV1>> SourceReceipts(GlLedgerV1 ledger, Guid actor, int limit, CancellationToken ct)
    {
        var results = new List<GlSourceViewV1>();
        foreach (var receipt in await store.SourceReceipts(ledger.Id, limit, ct))
        {
            try { results.Add(await ViewSource(ledger, actor, receipt, ct)); }
            catch (CP6.Core.Services.Erp.OrderPriceCorrectionException error) when (error.Status == 404) { }
        }
        return results;
    }

    private async Task<GlSourceViewV1> ViewSource(GlLedgerV1 ledger, Guid actor, GlSourceStoreV1.ReceiptRow receipt, CancellationToken ct)
    {
        var row = await store.Event(ledger.Id, receipt.EventId, ct) ?? throw Hidden();
        var (envelope, _) = await RequireReadableSource(ledger.Id, row, actor, ct);
        var plan = await store.Plan(ledger.Id, row.Id, ct);
        return new(receipt.Id, row.Id, envelope.ProducerOwner, envelope.EventType, envelope.SourceDocNo,
            envelope.SourceFactId, envelope.SourceLineId, envelope.SourceVersion, envelope.BusinessDate, plan?.State ?? "PENDING");
    }

    internal async Task<GlCommandResultV1> CommandOriginal(GlLedgerV1 ledger, UserPermissionContext actor, Guid command, CancellationToken ct) =>
        await Replay(ledger, actor, command, null, null, ct) ?? throw Hidden();

    private async Task RequireOrdinaryRead(UserPermissionContext current, CancellationToken ct)
    {
        if (current.UserId == Guid.Empty || current.DataScopes.GetValueOrDefault(Resource, 5) != 5
            || current.FieldPerms.GetValueOrDefault(Resource)?.Values.Any(access => access >= 3) == true)
            throw Hidden();
        var menu = await db.Sys_Menus.AsNoTracking().Where(row => row.Enable && row.MenuKey == Resource)
            .Select(row => (int?)row.MenuId).SingleOrDefaultAsync(ct);
        if (menu is null) throw Hidden();
        if (current.MenuKeys.Contains(Resource)) return;
        var active = await db.Sys_MenuActions.AsNoTracking().Where(row => row.MenuId == menu)
            .Select(row => row.ActionCode).ToArrayAsync(ct);
        if (!active.Any(action => current.ActionKeys.Contains($"{Resource}:{action}"))) throw Hidden();
    }

    private async Task RequireAction(UserPermissionContext current, string action, CancellationToken ct)
    {
        if (!current.ActionKeys.Contains($"{Resource}:{action}")
            || current.FieldPerms.GetValueOrDefault(Resource)?.Values.Any(access => access >= 2) == true
            || !await (from menu in db.Sys_Menus.AsNoTracking()
                       join entry in db.Sys_MenuActions.AsNoTracking() on menu.MenuId equals entry.MenuId
                       where menu.Enable && menu.MenuKey == Resource && entry.ActionCode == action
                       select entry.Id).AnyAsync(ct))
            throw Error("GL_ACTION_DENIED", 403);
    }

    private async Task<GlCommandResultV1?> Replay(GlLedgerV1 ledger, UserPermissionContext actor, Guid command,
        string? route, byte[]? request, CancellationToken ct)
    {
        var original = await store.Command(ledger.Id, actor.UserId, command, ct);
        if (original is null) return null;
        var evt = await store.Event(ledger.Id, original.EventId, ct) ?? throw Hidden();
        var result = Read<GlCommandResultV1>(store.Open(ledger.Id, "result", original.Result));
        if (evt.EventType != Manual) await RequireReadableSource(ledger.Id, evt, actor.UserId, ct);
        else
        {
            var draft = result.JournalId is Guid journal
                ? await store.Draft(ledger.Id, journal, result.Revision, ct) : null;
            await selections.RequireOriginalDisclosure(ledger, actor, draft ?? throw Hidden(), ct);
        }
        if (route is not null && (original.Route != route
            || !store.Open(ledger.Id, "command", original.Request).AsSpan().SequenceEqual(request)))
            throw Error("GL_COMMAND_CONFLICT", 409);
        return result;
    }

    private async Task<GlSourceReceiveResultV1?> CheckTransport(Guid ledger, GlSourceProducerV1 producer,
        Guid transport, byte[] original, GlSourceStoreV1.InboxRow? inbox, bool allowNew, CancellationToken ct)
    {
        if (inbox is null) return null;
        if (inbox.ActorId != producer.PrincipalId) throw Hidden();
        var receipt = await store.Receipt(ledger, producer.Owner, transport, ct);
        byte[]? pendingOriginal = null;
        if (receipt is null)
        {
            var disclosed = await OpenReadableSource(ledger, producer.Owner, "inbox", inbox.Original, producer.PrincipalId, ct);
            pendingOriginal = disclosed.Original;
        }
        else
        {
            var row = await store.Event(ledger, receipt.EventId, ct) ?? throw Hidden();
            await RequireReadableSource(ledger, row, producer.PrincipalId, ct);
        }
        if (inbox.Digest != Hash(original)
            || !(pendingOriginal ?? store.Open(ledger, "inbox", inbox.Original)).AsSpan().SequenceEqual(original))
            return allowNew
                ? await RejectSourceConflict(ledger, producer, transport, receipt?.EventId, "SOURCE_EVENT_CONFLICT", original, ct)
                : throw Error("SOURCE_EVENT_CONFLICT", 409);
        if (!allowNew && receipt is null) return new("PENDING_VALIDATION", transport, null, null, null, null);
        return receipt is null ? null : (await Recorded(producer.Scope, ledger, receipt, ct)) with { IsReplay = true };
    }

    private async Task<GlSourceReceiveResultV1> RejectSourceConflict(Guid ledger, GlSourceProducerV1 producer,
        Guid transport, Guid? eventId, string code, byte[] original, CancellationToken ct)
    {
        await store.AddSourceConflict(ledger, producer, transport, eventId, code, original, ct);
        return new("CONFLICT", transport, null, null, null, null) { ConflictCode = code };
    }

    private async Task<(GlSourceEnvelopeV1 Envelope, byte[] Core)> RequireReadableSource(Guid ledger,
        GlSourceStoreV1.EventRow row, Guid actor, CancellationToken ct)
    {
        var (envelope, core, _) = await OpenReadableSource(ledger, row.Producer, "event", row.Original, actor, ct);
        return (envelope, core);
    }

    private async Task<(GlSourceEnvelopeV1 Envelope, byte[] Core, byte[] Original)> OpenReadableSource(Guid ledger,
        string producer, string storageUse, byte[] protectedOriginal, Guid actor, CancellationToken ct)
    {
        if (!owners.TryGetValue(producer, out var owner)) throw Hidden();
        var original = store.Open(ledger, storageUse, protectedOriginal);
        var (envelope, core) = Envelope(original);
        if (!await owner.CanReadInUowAsync(db, envelope, actor, ct)) throw Hidden();
        return (envelope, core, original);
    }

    private async Task<Guid> ManualEvent(Guid ledger, Guid journal, CancellationToken ct)
    {
        var id = await store.JournalEvent(ledger, journal, ct) ?? throw Hidden();
        var evt = await store.Event(ledger, id, ct) ?? throw Hidden();
        if (evt.EventType != Manual) throw Hidden();
        return id;
    }

    private Task LockSource(Guid ledger, GlSourceEnvelopeV1 envelope, CancellationToken ct) =>
        store.Lock(ledger, "source", new { envelope.ProducerOwner, envelope.SourceFactId, envelope.SourceLineId, envelope.EventType }, ct);

    private Task<GlPolicyAdoptionV1?> Published(GlLedgerV1 ledger, GlSourceEnvelopeV1 envelope, GlSourceOriginalV1 proof, CancellationToken ct) =>
        policyOwner?.PinInUowAsync(db, ledger.Id, envelope, proof, ct) ?? Task.FromResult<GlPolicyAdoptionV1?>(null);

    private async Task<GlLedgerV1> ServiceLedger(GlSourceProducerV1 producer, CancellationToken ct)
    {
        if (producer.PrincipalId == Guid.Empty || producer.Scope.TenantId != db.CurrentTenantId) throw Hidden();
        return await store.Ledger(producer.Scope, ct) ?? throw Hidden();
    }

    private Task<FiscalPeriod?> Period(DateOnly date) =>
        FiscalPeriodWriteGateV1.ForDateAsync(db, date.ToDateTime(TimeOnly.MinValue));

    private static void RequireDraftPeriod(FiscalPeriod? period, DateOnly date)
    {
        var admission = FiscalPeriodWriteGateV1.Check(period, date.ToDateTime(TimeOnly.MinValue),
            FiscalPeriodWriteGateV1.Purpose.LegacyJournalDraftSubmission);
        if (!admission.Ok) throw Error(admission.Code!);
    }

    private void RequireTransaction()
    {
        if (!db.Database.IsNpgsql() || db.Database.CurrentTransaction is null
            || db.CurrentTenantId == Guid.Empty || System.Transactions.Transaction.Current is not null)
            throw Error("GL_UOW_REQUIRED", 503);
    }

    private async Task<GlSourceReceiveResultV1> Recorded(FinanceScopeV1 scope, Guid ledger,
        GlSourceStoreV1.ReceiptRow receipt, CancellationToken ct)
    {
        var canonical = receipt.CanonicalId is Guid parent
            ? await store.SourceReceipt(ledger, parent, ct) ?? throw new InvalidOperationException("GL 正本收据缺失。")
            : receipt;
        var reference = ReferenceOf(receipt);
        return new("RECORDED", receipt.TransportId, receipt.EventId, receipt.Id, canonical.Id,
            receipt.CanonicalId is null ? null : receipt.Id)
        {
            SourceReceiptRef = reference,
            CanonicalReceiptRef = ReferenceOf(canonical),
            AliasReceiptRef = receipt.CanonicalId is null ? null : reference,
        };

        CostPolicyRefV1 ReferenceOf(GlSourceStoreV1.ReceiptRow row) =>
            new(GlOwner, row.Id.ToString("D"), "1", Hash(Bytes(new { scope, row })), "SOURCE_RECEIPT");
    }

    private static CostPolicyRefV1 EventReference(Guid id, long generation, byte[] core) =>
        new(GlOwner, id.ToString("D"), generation.ToString(System.Globalization.CultureInfo.InvariantCulture), Hash(core), "ACCOUNTING_EVENT");
}
