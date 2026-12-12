using System.Security.Cryptography;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Mes.ResourceFactRulesV1;

namespace CP6.Core.Services.Mes;

public sealed class ResourceFactOwnerV1(CP6Context db, OperationsOwnerV1 owner, ResourceWriteGateV1 resources,
    IDataProtectionProvider protection, TimeProvider clock)
{
    private const string Register = "REGISTER_ACTUAL";
    private const string End = "END_FACT";
    private const string Resolve = "RESOLVE_CONFLICT";
    private const string CorrectContent = "CORRECT_CONTENT";
    private const string CorrectTime = "CORRECT_TIME";
    private const string Retract = "RETRACT_FACT";
    private const string Source = "PROCESS_SOURCE";
    private const string FactRead = "fact.read";
    private const string CommandRead = "command.read";
    private const string Machine = OperationsOwnerV1.Machine;
    private readonly ResourceFactStoreV1 store = new(db);

    public Task<ResourceFactLookupV1> ReceiveActualAsync(Guid machine, Guid command, ResourceFactObservationV1 input,
        CancellationToken ct = default)
        => ReceiveAsync(command, new(Register, machine, Observation: (input ?? throw Invalid()).Normalize()), ct);

    internal Task<ResourceFactLookupV1> ReceiveSourceAsync(Guid message, ResourceFactSourceObservationV1 input,
        CancellationToken ct = default)
    {
        if (message == Guid.Empty || input?.Source is not { } source || input.Observation is null
            || source.SourceId == Guid.Empty || !Text(source.SourceFactKey))
            throw Invalid();
        var revision = Revision(source.SourceRevision);
        if (source.PredecessorSourceRevision is { } previous ? Revision(previous) >= revision : revision != 1)
            throw Invalid();
        return ReceiveAsync(Guid.NewGuid(), new(Source, input.MachineId,
            Observation: input.Observation.Normalize(), Source: source), ct, message);
    }

    public Task<ResourceFactLookupV1> ReceiveEndAsync(Guid fact, Guid command, ResourceFactEndV1 input,
        CancellationToken ct = default)
    {
        if (input?.End is null || input.EvidenceRefs is null) throw Invalid();
        input.Predecessor.Validate();
        References(input.RecoveryOperatorRef);
        References(input.EvidenceRefs);
        return ReceiveAsync(command, new(End, fact, End: input with { End = input.End.Normalize() }), ct);
    }

    public Task<ResourceFactLookupV1> ReceiveResolutionAsync(Guid conflict, Guid command, ResourceFactResolutionV1 input,
        CancellationToken ct = default)
    {
        if (input is null || input.Members is not { Length: > 0 and <= 100 } || input.EvidenceRefs is null
            || !Reason(input.Reason) || input.MemberDigest is not { Length: 64 })
            throw Invalid();
        Revision(input.ExpectedConflictVersion);
        Revision(input.ExpectedTimelineVersion);
        References(input.EvidenceRefs);
        foreach (var member in input.Members)
        {
            if (member is null || member.FactId == Guid.Empty || member.ExpectedCandidateId == Guid.Empty
                || member.Action is not ("KEEP" or "REJECT_CANDIDATE" or "CONFIRM_CANDIDATE" or "CORRECT_TIME")
                || member.Action is "REJECT_CANDIDATE" or "CONFIRM_CANDIDATE" && member.ExpectedCandidateId is null
                || member.Action == "KEEP" && member.ExpectedCandidateId is not null
                || (member.Action == "CORRECT_TIME") != (member.Changes is not null))
                throw Invalid();
            member.Predecessor.Validate();
        }
        var members = input.Members.OrderBy(member => member.FactId).Select(member => member.Changes is { } changes
            ? member with { Changes = new((changes.Start ?? throw Invalid()).Normalize(), changes.End?.Normalize()) }
            : member).ToArray();
        if (members.Select(member => member.FactId).Distinct().Count() != members.Length)
            throw Invalid();
        return ReceiveAsync(command, new(Resolve, conflict, Resolution: input with { Members = members }), ct);
    }

    public Task<ResourceFactLookupV1> ReceiveContentCorrectionAsync(Guid fact, Guid command, ResourceFactCorrectContentV1 input,
        CancellationToken ct = default)
    {
        var revision = RevisionInput(input);
        var changes = input.Changes is { } supplied ? supplied with
        {
            ReasonRef = CanonicalChange<ResourceFactReasonV1>(supplied.ReasonRef),
            Description = CanonicalChange<string>(supplied.Description),
            WorkOrderRef = CanonicalChange<ResourceFactReferenceV1>(supplied.WorkOrderRef),
            OperatorRef = CanonicalChange<ResourceFactReferenceV1>(supplied.OperatorRef),
            RecoveryOperatorRef = CanonicalChange<ResourceFactReferenceV1>(supplied.RecoveryOperatorRef)
        } : throw Invalid();
        if (changes == new ResourceFactContentChangesV1()) throw Invalid();
        return ReceiveAsync(command, new(CorrectContent, fact, Revision: revision, Content: changes), ct);
    }

    public Task<ResourceFactLookupV1> ReceiveTimeCorrectionAsync(Guid fact, Guid command, ResourceFactCorrectTimeV1 input,
        CancellationToken ct = default)
        => ReceiveAsync(command, new(CorrectTime, fact, Revision: RevisionInput(input),
            Time: new((input.Start ?? throw Invalid()).Normalize(), input.End?.Normalize())), ct);

    public Task<ResourceFactLookupV1> ReceiveWithdrawalAsync(Guid fact, Guid command, ResourceFactRevisionV1 input,
        CancellationToken ct = default)
        => ReceiveAsync(command, new(Retract, fact, Revision: RevisionInput(input)), ct);

    private static ResourceFactRevisionV1 RevisionInput(ResourceFactRevisionV1 input)
    {
        if (input is null || !Reason(input.Reason) || input.EvidenceRefs is null) throw Invalid();
        input.Predecessor.Validate();
        References(input.EvidenceRefs);
        return new()
        {
            ExpectedRecordEventId = input.ExpectedRecordEventId, ExpectedRecordRevision = input.ExpectedRecordRevision,
            ExpectedEffectiveEventId = input.ExpectedEffectiveEventId, ExpectedDecisionRevision = input.ExpectedDecisionRevision,
            ExpectedTimelineVersion = input.ExpectedTimelineVersion, Reason = input.Reason, EvidenceRefs = input.EvidenceRefs
        };
    }

    private static JsonElement CanonicalChange<T>(JsonElement value)
    {
        if (value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) return value;
        try { return JsonSerializer.SerializeToElement(value.Deserialize<T>(SerializerOptions), SerializerOptions); }
        catch (JsonException) { throw Invalid(); }
    }

    private async Task<ResourceFactLookupV1> ReceiveAsync(Guid command, ResourceFactCommandV1 input, CancellationToken ct,
        Guid? message = null)
    {
        if (input.Target == Guid.Empty || command == Guid.Empty) throw Invalid();
        var body = ResourceFactStoreV1.Encode(input);
        var digest = MainOwnerOperationJournalV1.Digest(body);
        try
        {
            return await ResourceWriteGateV1.RetryAsync(() => owner.ExecuteAsync(Machine, FactRead, true, async (access, token) =>
            {
                if (input.Source is { } source)
                {
                    await store.RequireSourceAsync(access.ActorId, input.Target, source, token);
                    await ResourceGateLocksV1.Intent(db, "SOURCE_FACT", $"{source.SourceId:D}/{source.SourceFactKey}", "RESOURCE_FACT", token);
                    command = await store.SourceCommandAsync(source, Revision(source.SourceRevision), token) ?? command;
                }
                await ResourceGateLocksV1.Command(db, command, token);
                var cut = await store.CutAsync(token);
                var prior = await store.FindAsync(command, byIntent: false, cut, token);
                if (prior is not null)
                {
                    var lookup = await DiscloseAsync(access, prior, cut, token);
                    if (prior.Digest != digest || !Unprotect(prior.Body, prior, "evidence").AsSpan().SequenceEqual(body))
                        throw new OrderPriceCorrectionException("ORIGINAL_OPERATION_INPUT_CONFLICT", 409);
                    if (input.Source is { } originalSource && message is { } originalMessage)
                        await store.AddSourceMessageAsync(originalSource, originalMessage, command, token);
                    return lookup;
                }

                var machine = await ResolveMachineAsync(input, cut, token);
                var resource = await ReadResourceAsync(access, machine, token);
                await RequireCommandActionAsync(access, input, token);
                var timeline = await store.TimelineAsync(machine, cut, token);
                await RequireSitesAsync(access, timeline, token);
                var session = owner.CaptureResourceFactSession(access.ActorId);
                if (session.Subject != access.ActorId) throw ResourceGateStoreV1.NotFound();
                var now = clock.GetUtcNow().ToUniversalTime();
                now = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
                var intent = new ResourceFactStoreV1.Intent(command, Guid.NewGuid(), access.ActorId, machine, Guid.NewGuid(),
                    input.Operation, [], digest, [], now, JsonSerializer.Serialize(resource, SerializerOptions));
                intent = intent with
                {
                    Body = Protector(intent, "evidence").Protect(body),
                    Actor = Protector(intent, "actor").Protect(ResourceFactStoreV1.Encode(session))
                };
                await store.InsertIntentAsync(intent, token);
                if (input.Source is { } newSource && message is { } newMessage)
                {
                    await store.AddSourceVersionAsync(newSource, command, token);
                    await store.AddSourceMessageAsync(newSource, newMessage, command, token);
                }
                return Lookup(intent, null);
            }, ct, resourceFactSnapshot: true), ct);
        }
        catch (OrderPriceCorrectionException error) when (error.Message == "OPERATIONS_OUTCOME_UNKNOWN")
        {
            return await RecoverUnknownAsync(command, error, ct);
        }
        catch (OrderPriceCorrectionException error) when (error.Status == 404 || error.Status == 403 && error.Message != "RESOURCE_FACT_ACTION_FORBIDDEN")
        {
            throw ResourceGateStoreV1.NotFound();
        }
    }

    public Task<ResourceFactLookupV1> ReadCommandAsync(Guid command, CancellationToken ct = default)
        => ReadAsync(CommandRead, async (access, cut, token) =>
        {
            var intent = await store.FindAsync(command, byIntent: false, cut, token) ?? throw ResourceGateStoreV1.NotFound();
            return await DiscloseAsync(access, intent, cut, token);
        }, ct);

    public Task<ResourceFactTimelineV1> ReadTimelineAsync(Guid machine, CancellationToken ct = default)
        => ReadAsync(FactRead, async (access, cut, token) =>
        {
            await ReadResourceAsync(access, machine, token);
            var timeline = await store.TimelineAsync(machine, cut, token);
            await RequireSitesAsync(access, timeline, token);
            return timeline with { Facts = timeline.Facts.Select(DiscloseFact).ToArray() };
        }, ct);

    public Task<ResourceFactV1> ReadFactAsync(Guid id, CancellationToken ct = default)
        => ReadAsync(FactRead, async (access, cut, token) =>
        {
            var machine = await store.LocateAsync(id, conflict: false, cut, token) ?? throw ResourceGateStoreV1.NotFound();
            await ReadResourceAsync(access, machine, token);
            var timeline = await store.TimelineAsync(machine, cut, token);
            await RequireSitesAsync(access, timeline, token);
            return DiscloseFact(timeline.Facts.Single(fact => fact.FactId == id));
        }, ct);

    public Task<ResourceFactConflictV1> ReadConflictAsync(Guid id, CancellationToken ct = default)
        => ReadAsync(FactRead, async (access, cut, token) =>
        {
            var machine = await store.LocateAsync(id, conflict: true, cut, token) ?? throw ResourceGateStoreV1.NotFound();
            await ReadResourceAsync(access, machine, token);
            var timeline = await store.TimelineAsync(machine, cut, token);
            await RequireSitesAsync(access, timeline, token);
            return timeline.Conflicts.Single(conflict => conflict.ConflictId == id);
        }, ct);

    public Task<ResourceFactLookupV1> RetryAsync(Guid intent, CancellationToken ct = default)
        => ProcessAsync(intent, fromWorker: false, ct);

    internal async Task ProcessPendingAsync(Guid command, CancellationToken ct)
    {
        try { await ProcessAsync(command, fromWorker: true, ct); }
        catch (OrderPriceCorrectionException error) when (error.Status is 401 or 403 or 404 or 503)
        {
            // 仅登记重试调度。原 Actor 失权时后台不写业务决定或时间线。
            await store.RecordAttemptAsync(command, clock.GetUtcNow(), error.Message, ct);
        }
    }

    internal async Task<Guid[]> PendingCommandsAsync(CancellationToken ct)
    {
        if (!db.Database.IsNpgsql() || db.CurrentTenantId == Guid.Empty) return [];
        var allowed = await db.Database.SqlQueryRaw<bool>("""
            SELECT CASE WHEN coalesce(has_schema_privilege(to_regnamespace('cp6_resource_fact_v1'), 'USAGE'), false)
              THEN coalesce(has_table_privilege(to_regclass('cp6_resource_fact_v1.intents'), 'SELECT'), false)
              ELSE false END AS "Value"
            """).SingleAsync(ct);
        return allowed ? await store.PendingAsync(clock.GetUtcNow(), ct) : [];
    }

    private async Task<ResourceFactLookupV1> ProcessAsync(Guid key, bool fromWorker, CancellationToken ct)
    {
        Guid? originalCommand = fromWorker ? key : null;
        try
        {
            return await ResourceWriteGateV1.RetryAsync(Process, ct);
        }
        catch (OrderPriceCorrectionException error) when (!fromWorker && originalCommand.HasValue && error.Message == "OPERATIONS_OUTCOME_UNKNOWN")
        {
            return await RecoverUnknownAsync(originalCommand.Value, error, ct);
        }
        catch (OrderPriceCorrectionException error) when (!fromWorker && error.Status is 403 or 404)
        {
            throw ResourceGateStoreV1.NotFound();
        }

        Task<ResourceFactLookupV1> Process()
        {
            ResourceFactStoreV1.Intent? original = null;
            string cut = "";
            return owner.ExecuteAsync(Machine, CommandRead, true, async (access, token) =>
            {
                if (!fromWorker)
                {
                    cut = await store.CutAsync(token);
                    original = await store.FindAsync(key, byIntent: true, cut, token) ?? throw ResourceGateStoreV1.NotFound();
                    if (original.ActorId != access.ActorId) throw ResourceGateStoreV1.NotFound();
                    await ResourceGateLocksV1.Command(db, original.CommandId, token);
                    originalCommand = original.CommandId;
                }
                var intent = original ?? throw ResourceGateStoreV1.NotFound();
                var disclosed = await DiscloseAsync(access, intent, cut, token);
                if (disclosed.CommandResult is not null) return disclosed;
                var requestBytes = Unprotect(intent.Body, intent, "evidence");
                var input = ResourceFactStoreV1.Decode<ResourceFactCommandV1>(requestBytes);
                if (input.Operation != intent.Operation || MainOwnerOperationJournalV1.Digest(requestBytes) != intent.Digest)
                    throw new OrderPriceCorrectionException("RESOURCE_FACT_ORIGINAL_UNAVAILABLE", 503);
                await RequireCommandActionAsync(access, input, token);
                var head = await store.TimelineAsync(intent.MachineId, cut, token);
                var revision = checked(long.Parse(head.TimelineVersion, System.Globalization.CultureInfo.InvariantCulture) + 1);
                var version = Version(revision);
                ResourceFactDecisionV1 decision;
                ResourceFactResourceV1 resource;
                try
                {
                    resource = await resources.ReadForFactAsync(access, intent.MachineId, decision: true, token);
                    var staged = JsonSerializer.Deserialize<ResourceFactResourceV1>(intent.Basis, SerializerOptions);
                    if (staged != resource) throw Changed();
                    decision = input.Operation switch
                    {
                        Register => ResourceFactDeciderV1.Register(head, intent, resource, input.Observation!, version),
                        Source => await DecideSourceAsync(access, head, intent, resource, input, cut, version, token),
                        End => ResourceFactDeciderV1.End(head, intent,
                            head.Facts.SingleOrDefault(fact => fact.FactId == input.Target) ?? throw Changed(), input.End!, version),
                        Resolve => ResourceFactDeciderV1.Resolve(head, intent,
                            head.Conflicts.SingleOrDefault(conflict => conflict.ConflictId == input.Target) ?? throw Changed(),
                            input.Resolution!, version),
                        CorrectContent or CorrectTime or Retract => ResourceFactDeciderV1.Revise(head, intent,
                            head.Facts.SingleOrDefault(fact => fact.FactId == input.Target) ?? throw Changed(), input, version),
                        _ => throw new OrderPriceCorrectionException("RESOURCE_FACT_ORIGINAL_UNAVAILABLE", 503)
                    };
                }
                catch (OrderPriceCorrectionException error) when (error.Status is 400 or 409 or 412)
                {
                    var rejected = new ResourceFactReceiptV1(intent.CommandId, intent.IntentId, intent.EvidenceId, intent.MachineId,
                        "REJECTED", "REJECTED", ErrorCode: error.Message);
                    await SaveReceiptAsync(intent, rejected, token);
                    return Lookup(intent, rejected);
                }
                await store.AppendAsync(intent, resource, cut, revision, decision.Facts, decision.Conflicts, token);
                var receipt = new ResourceFactReceiptV1(intent.CommandId, intent.IntentId, intent.EvidenceId, intent.MachineId,
                    "COMMITTED", decision.Outcome, decision.FactId, decision.ConflictId, version);
                await SaveReceiptAsync(intent, receipt, token);
                return Lookup(intent, receipt);
            }, ct, actionAtFence: fromWorker ? async token =>
            {
                cut = await store.CutAsync(token);
                var observed = await store.FindAsync(key, byIntent: false, cut, token) ?? throw ResourceGateStoreV1.NotFound();
                await ResourceGateLocksV1.Command(db, observed.CommandId, token);
                original = observed;
                originalCommand = observed.CommandId;
                return CommandRead;
            } : null, resourceFactSnapshot: true, resourceFactSession: fromWorker ? _ =>
            {
                var intent = original ?? throw ResourceGateStoreV1.NotFound();
                var session = ResourceFactStoreV1.Decode<MesCompletionSessionV1>(Unprotect(intent.Actor, intent, "actor"));
                if (session.Subject != intent.ActorId) throw ResourceGateStoreV1.NotFound();
                return Task.FromResult(session);
            } : null);
        }
    }

    private async Task SaveReceiptAsync(ResourceFactStoreV1.Intent intent, ResourceFactReceiptV1 receipt, CancellationToken ct)
    {
        await store.AddReceiptAsync(receipt, ct);
        await new MainOwnerOperationJournalV1(db).Store("Main.Mes.ResourceFact.v1", intent.Operation,
            intent.CommandId, intent.ActorId, ResourceFactStoreV1.Encode(new { intent.Digest }), receipt, [intent.MachineId],
            new { intent.EvidenceId, intent.IntentId, intent.ActorId, receipt.DecisionOutcome, receipt.TimelineVersion }, ct);
    }

    private async Task<ResourceFactDecisionV1> DecideSourceAsync(OperationsAccessV1 access, ResourceFactTimelineV1 timeline,
        ResourceFactStoreV1.Intent intent, ResourceFactResourceV1 resource, ResourceFactCommandV1 input, string cut,
        string version, CancellationToken ct)
    {
        var source = input.Source!;
        await store.RequireSourceAsync(access.ActorId, intent.MachineId, source, ct);
        if (source.PredecessorSourceRevision is null)
            return ResourceFactDeciderV1.Register(timeline, intent, resource, input.Observation!, version);
        var prior = await store.SourcePredecessorAsync(source, cut, ct);
        var receipt = prior is null ? null : await store.ReceiptAsync(prior.CommandId, ct);
        if (receipt is null)
            throw new OrderPriceCorrectionException("RESOURCE_SOURCE_PREDECESSOR_PENDING", 503);
        if (prior!.MachineId != intent.MachineId || receipt.FactId is not { } factId)
            throw Changed();
        var fact = timeline.Facts.SingleOrDefault(item => item.FactId == factId) ?? throw Changed();
        if (fact.Withdrawn) throw Changed();
        return ResourceFactDeciderV1.SourceSuccessor(timeline, intent, fact, prior.EvidenceId, input.Observation!, version);
    }

    private async Task<ResourceFactLookupV1> RecoverUnknownAsync(Guid command, OrderPriceCorrectionException error, CancellationToken ct)
    {
        try { return await ReadCommandAsync(command, ct); }
        catch (OrderPriceCorrectionException lookup) when (lookup.Status == 404) { throw error; }
    }

    private async Task<ResourceFactLookupV1> DiscloseAsync(OperationsAccessV1 access, ResourceFactStoreV1.Intent intent,
        string cut, CancellationToken ct)
    {
        if (intent.ActorId != access.ActorId) throw ResourceGateStoreV1.NotFound();
        await access.ActionAsync(Machine, CommandRead, ct);
        await access.ActionAsync(Machine, FactRead, ct);
        await ReadResourceAsync(access, intent.MachineId, ct);
        var basis = JsonSerializer.Deserialize<ResourceFactResourceV1>(intent.Basis, SerializerOptions)
            ?? throw new OrderPriceCorrectionException("RESOURCE_FACT_ORIGINAL_UNAVAILABLE", 503);
        await resources.RequireFactSiteAsync(access, basis.Site, ct);
        var timeline = await store.TimelineAsync(intent.MachineId, cut, ct);
        await RequireSitesAsync(access, timeline, ct);
        return Lookup(intent, await store.ReceiptAsync(intent.CommandId, ct));
    }

    private async Task<T> ReadAsync<T>(string action, Func<OperationsAccessV1, string, CancellationToken, Task<T>> body, CancellationToken ct)
    {
        try
        {
            return await ResourceWriteGateV1.RetryAsync(() => owner.ExecuteAsync(Machine, action, false,
                async (access, token) => await body(access, await store.CutAsync(token), token), ct,
                readOnlyAuthorityFence: true, resourceFactSnapshot: true), ct);
        }
        catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404)
        {
            throw ResourceGateStoreV1.NotFound();
        }
    }

    private async Task<ResourceFactResourceV1> ReadResourceAsync(OperationsAccessV1 access, Guid machine, CancellationToken ct)
    {
        try { return await resources.ReadForFactAsync(access, machine, decision: false, ct); }
        catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404) { throw ResourceGateStoreV1.NotFound(); }
    }

    private async Task RequireSitesAsync(OperationsAccessV1 access, ResourceFactTimelineV1 timeline, CancellationToken ct)
    {
        foreach (var site in timeline.Facts.Select(fact => fact.Site).Distinct())
            await resources.RequireFactSiteAsync(access, site, ct);
    }

    private static ResourceFactV1 DiscloseFact(ResourceFactV1 fact)
        => fact with { Record = View(fact.Record), Effective = fact.Effective is { } current ? View(current) : null };

    private static ResourceFactEventV1 View(ResourceFactEventV1 factEvent)
    {
        // 工作单、人员和文件引用保留在原件，由相应 Owner 在确认字段披露权后提供。
        return factEvent with
        {
            RecoveryOperatorRef = null,
            Observation = factEvent.Observation with { WorkOrderRef = null, OperatorRef = null, EvidenceRefs = null }
        };
    }

    private async Task<Guid> ResolveMachineAsync(ResourceFactCommandV1 input, string cut, CancellationToken ct)
        => input.Operation is Register or Source ? input.Target : await store.LocateAsync(input.Target, input.Operation == Resolve, cut, ct)
            ?? throw ResourceGateStoreV1.NotFound();

    private static async Task RequireCommandActionAsync(OperationsAccessV1 access, ResourceFactCommandV1 input, CancellationToken ct)
    {
        try
        {
            switch (input.Operation)
            {
                case Register:
                    await access.ActionAsync(Machine, "fact.register", ct);
                    break;
                case Source:
                    await access.ActionAsync(Machine, "source.receive", ct);
                    break;
                case End:
                    await access.ActionAsync(Machine, "fact.register", ct);
                    await access.ActionAsync(Machine, "fact.end", ct);
                    break;
                case Resolve:
                    await access.ActionAsync(Machine, "conflict.resolve", ct);
                    if (input.Resolution!.Members.Any(member => member.Action == "CORRECT_TIME"))
                        await access.ActionAsync(Machine, "fact.correct-time", ct);
                    break;
                case CorrectContent:
                    await access.ActionAsync(Machine, "fact.correct-content", ct);
                    break;
                case CorrectTime:
                    await access.ActionAsync(Machine, "fact.correct-time", ct);
                    break;
                case Retract:
                    await access.ActionAsync(Machine, "fact.retract", ct);
                    break;
                default:
                    throw Invalid();
            }
        }
        catch (OrderPriceCorrectionException error) when (error.Status == 403)
        {
            throw new OrderPriceCorrectionException("RESOURCE_FACT_ACTION_FORBIDDEN", 403, error);
        }
    }

    private IDataProtector Protector(ResourceFactStoreV1.Intent intent, string kind)
        => protection.CreateProtector("CP6.ResourceFact.V1", db.CurrentTenantId.ToString("D"), intent.IntentId.ToString("D"), kind);

    private byte[] Unprotect(byte[] cipher, ResourceFactStoreV1.Intent intent, string kind)
    {
        try { return Protector(intent, kind).Unprotect(cipher); }
        catch (CryptographicException error) { throw new OrderPriceCorrectionException("RESOURCE_FACT_ORIGINAL_UNAVAILABLE", 503, error); }
    }

    private static ResourceFactLookupV1 Lookup(ResourceFactStoreV1.Intent intent, ResourceFactReceiptV1? receipt)
        => new(intent.CommandId, intent.IntentId, intent.EvidenceId, intent.MachineId,
            receipt is null ? "IN_PROGRESS" : "TERMINAL",
            receipt?.Status switch { "COMMITTED" => "COMPLETED", "REJECTED" => "REJECTED", _ => "READY" },
            "QUERY_RESULT", intent.ReceivedAt, receipt);
}
