using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wf;
using CP6.Entity.Contracts.Wire;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.Core.Services.Oa;

public sealed record ApprovalOwnerRouteView(Guid BindingId, Guid RevisionId, Guid TimelineRevisionId, string Owner,
    string BizType, string SubjectKind, string State, string PrimaryWriter, long Sequence, string Etag,
    int UnverifiedLegacy, int PendingLegacy, int PinnedSubmissions, int PendingDecisions, Guid? BatchId,
    int PendingSubmissions, int PendingWithdrawals, int PendingReceipts, string Watermark);

public sealed record ApprovalOwnerRouteReceipt(Guid CommandId, Guid BindingId, Guid BatchId, long Sequence, string State,
    string Watermark, string RegistrationDigest, Guid RevisionId, Guid TimelineRevisionId);

internal static class ApprovalOwnerRouteCutoverService
{
    internal const string Operation = "OWNER_ROUTE";
    internal const string PausedCode = "ITERATION_REVIEW_ROUTE_PAUSED";
    internal static readonly ApprovalBusinessProfileV2 Iteration = ApprovalBusinessProfileV2.For(ApprovalBusinessProfileV2.IterationOwner);
    internal sealed record Registration(Guid? Binding, string? BoundOwner, Guid? BoundRevision, Guid Revision,
        Guid Principal, string Audience, string Schema, string Fields, string Route, string Mode, bool Enabled)
    {
        internal bool Valid => Enabled && Principal != Guid.Empty && Revision != Guid.Empty && Audience == "CP6.Services"
            && Schema == IterationReviewCanonicalV1.SnapshotSchema && Route == Iteration.DecisionRoute
            && (Binding == null || BoundOwner == Iteration.Owner && BoundRevision == Revision);
    }

    internal static string Hash(object value) => MainOwnerOperationJournalV1.Digest(MainOwnerOperationJournalV1.Encode(value));

    internal static Task<Registration?> Registered(CP6Context db, Guid environment, CancellationToken ct) =>
        db.Database.SqlQuery<Registration>($"""
            SELECT head.id AS "Binding", head.owner AS "BoundOwner", revision.registration_revision AS "BoundRevision",
              reg.revision AS "Revision", reg.service_principal AS "Principal", reg.snapshot_fields AS "Fields",
              reg.audience AS "Audience", reg.snapshot_schema AS "Schema", reg.fixed_route AS "Route",
              reg.evidence_mode AS "Mode", reg.enabled AS "Enabled"
            FROM cp6_approval_binding_v2.registrations reg
            LEFT JOIN cp6_approval_binding_v2.heads head USING(tenant_id,environment_id,biz_type,subject_kind)
            LEFT JOIN cp6_approval_binding_v2.revisions revision ON (revision.tenant_id,revision.environment_id,revision.binding_id,revision.id)
              =(head.tenant_id,head.environment_id,head.id,head.revision_id)
            WHERE reg.tenant_id={db.CurrentTenantId} AND reg.environment_id={environment} AND reg.owner={Iteration.Owner}
              AND reg.biz_type={Iteration.BizType} AND reg.subject_kind={Iteration.SubjectKind}
            """).SingleOrDefaultAsync(ct);

    private sealed record Recorded(Guid CommandId, string Result, bool? Visible);

    internal static async Task<ApprovalOwnerRouteReceipt?> Latest(CP6Context db, Guid environment, Guid binding, CancellationToken ct)
    {
        var row = await db.Database.SqlQuery<Recorded>($"""
            SELECT command_id AS "CommandId", result_json AS "Result",
              pg_visible_in_snapshot((evidence_json::jsonb->>'writerXid')::xid8,pg_current_snapshot()) AS "Visible"
            FROM cp6_approval_binding_v2.commands
            WHERE tenant_id={db.CurrentTenantId} AND environment_id={environment} AND binding_id={binding} AND operation={Operation}
              AND ((evidence_json::jsonb->>'writerXid') IS NULL OR
                (evidence_json::jsonb->>'writerXid')::xid8 IS DISTINCT FROM pg_current_xact_id_if_assigned())
            ORDER BY (result_json::jsonb->>'sequence')::bigint DESC LIMIT 1
            """).SingleOrDefaultAsync(ct);
        if (row == null) return null;
        var receipt = JsonSerializer.Deserialize<ApprovalOwnerRouteReceipt>(row.Result, ApprovalBindingOwnerV2.Json);
        if (row.Visible != true || receipt == null || receipt.CommandId != row.CommandId || receipt.BindingId != binding
            || receipt.Sequence <= 0 || receipt.BatchId == Guid.Empty || receipt.State is not ("PREPARED" or "ACTIVE" or "PAUSED"))
            throw new ScopeAuthorizationExceptionV1("OWNER_ROUTE_EVIDENCE_UNAVAILABLE");
        return receipt;
    }

    internal static Task<bool> LegacyEnabled(CP6Context db, CancellationToken ct) => db.Wf_ApprovalBindings.AsNoTracking()
        .AnyAsync(item => item.TenantId == db.CurrentTenantId && item.BizType == Iteration.BizType && item.Enable, ct);

    internal static async Task<string?> DispatchPin(CP6Context db, Guid environment, CancellationToken ct)
    {
        if (!await db.Database.SqlQueryRaw<bool>("SELECT cp6_approval_binding_v2.ready() AS \"Value\"").SingleAsync(ct))
            throw new ScopeAuthorizationExceptionV1("BINDING_WRITER_COVERAGE_UNAVAILABLE");
        var registration = await Registered(db, environment, ct);
        if (registration is not { Valid: true } || await LegacyEnabled(db, ct)) return null;
        var last = registration.Binding is Guid binding ? await Latest(db, environment, binding, ct) : null;
        if (last != null && (last.State != "ACTIVE" || last.BindingId != registration.Binding
            || last.RegistrationDigest != Hash(registration))) return null;
        if (await db.Wf_FlowInstances.AsNoTracking().AnyAsync(item => item.TenantId == db.CurrentTenantId
            && item.BizType == Iteration.BizType && item.Status != FlowInstanceStatus.Approved
            && item.Status != FlowInstanceStatus.Rejected && item.Status != FlowInstanceStatus.Withdrawn, ct)) return null;
        return Hash(new { registration, last });
    }

    internal static async Task<bool> AllowsAsync(CP6Context db, Guid environment, CancellationToken ct) =>
        await DispatchPin(db, environment, ct) != null;

    internal static async Task<bool> RecheckSend(CP6Context db, ScopeAuthorizationFenceV1 scope, string? pin,
        Func<Task<bool>> authorized, CancellationToken ct)
    {
        if (pin == null) return false;
        await using var check = await db.Database.BeginTransactionAsync(ct);
        var lease = await scope.AcquireAsync(ct);
        if (!await authorized() || await DispatchPin(db, scope.EnvironmentId, ct) != pin) return false;
        await scope.ValidateAsync(lease, ct);
        return true;
    }

    internal static async Task RequireAsync(CP6Context db, Guid environment, CancellationToken ct)
    {
        if (!await AllowsAsync(db, environment, ct)) throw new ScopeAuthorizationExceptionV1(PausedCode, 409);
    }
}

public sealed partial class ApprovalBindingOwnerV2
{
    private const string RouteOperation = ApprovalOwnerRouteCutoverService.Operation;
    private sealed record RoutePin(Guid Submission, Guid Revision, Guid Timeline, Guid Version, string Digest,
        Guid? Instance, Guid? EngineVersion, Guid? Decision, Guid? Event, string? EventDigest, string? Delivery);
    private sealed record RouteInventory(ApprovalOwnerRouteView View, ApprovalOwnerRouteReceipt? Last, string Watermark,
        string RegistrationDigest, bool CanActivate, object Evidence);

    private sealed record OwnerEvent(string Kind, Guid Id, Guid Submission, string Digest, string? State, long? Epoch);

    private Task<OwnerEvent[]> OwnerEvents(Guid environment, CancellationToken ct) =>
        db.Database.SqlQuery<OwnerEvent>($"""
            SELECT 'SUBMISSION' AS "Kind", source.id AS "Id", source.submission_id AS "Submission",
              source.payload_digest AS "Digest", delivery.state AS "State", delivery.epoch AS "Epoch"
            FROM cp6_iteration_review_v1.outbox source
            LEFT JOIN cp6_iteration_review_v1.delivery delivery ON (delivery.environment_id,delivery.tenant_id,delivery.outbox_id)
              =(source.environment_id,source.tenant_id,source.id)
            WHERE source.environment_id={environment} AND source.tenant_id={db.CurrentTenantId}
            UNION ALL
            SELECT 'WITHDRAWAL',source.id,source.submission_id,source.digest,delivery.state,delivery.epoch
            FROM cp6_iteration_review_control_v1.withdraw_outbox source
            LEFT JOIN cp6_iteration_withdrawal_delivery_v1.delivery delivery ON (delivery.environment_id,delivery.tenant_id,delivery.outbox_id)
              =(source.environment_id,source.tenant_id,source.id)
            WHERE source.environment_id={environment} AND source.tenant_id={db.CurrentTenantId}
            UNION ALL
            SELECT 'RECEIPT',source.event_id,receipt.submission_id,source.payload_hash,delivery.state,delivery.epoch
            FROM cp6_iteration_review_application_v1.outbox source
            JOIN cp6_iteration_review_application_v1.receipts receipt ON (receipt.environment_id,receipt.tenant_id,receipt.id)
              =(source.environment_id,source.tenant_id,source.receipt_id)
            LEFT JOIN cp6_iteration_application_delivery_v1.delivery delivery ON (delivery.environment_id,delivery.tenant_id,delivery.outbox_id)
              =(source.environment_id,source.tenant_id,source.event_id)
            WHERE source.environment_id={environment} AND source.tenant_id={db.CurrentTenantId}
            ORDER BY 1,2
            """).ToArrayAsync(ct);

    private async Task<RouteInventory> Inventory(Head head, CancellationToken ct)
    {
        var profile = ApprovalOwnerRouteCutoverService.Iteration;
        var supported = head.Owner == profile.Owner && head.BizType == profile.BizType && head.SubjectKind == profile.SubjectKind;
        var environment = fence.EnvironmentId;
        var registration = supported ? await ApprovalOwnerRouteCutoverService.Registered(db, environment, ct) : null;
        var last = supported ? await ApprovalOwnerRouteCutoverService.Latest(db, environment, head.Id, ct) : null;
        var legacyEnabled = supported && await ApprovalOwnerRouteCutoverService.LegacyEnabled(db, ct);
        var legacy = await db.Wf_FlowInstances.AsNoTracking().Where(item => supported && item.TenantId == db.CurrentTenantId
            && item.BizType == head.BizType).OrderBy(item => item.Id)
            .Select(item => new { item.Id, item.BizId, item.FlowDefVersionId, item.StarterId, item.Status }).ToArrayAsync(ct);
        var pending = legacy.Count(item => item.Status is not (FlowInstanceStatus.Approved or FlowInstanceStatus.Rejected or FlowInstanceStatus.Withdrawn));
        var pins = await db.Database.SqlQuery<RoutePin>($"""
            SELECT sub.id AS "Submission", sub.binding_revision AS "Revision", sub.timeline_id AS "Timeline",
              sub.flow_version AS "Version", sub.payload_digest AS "Digest", engine.instance_id AS "Instance",
              engine.flow_version AS "EngineVersion", event.decision_id AS "Decision", event.id AS "Event",
              event.payload_digest AS "EventDigest", delivery.state AS "Delivery"
            FROM cp6_approval_intake_v2.submissions sub
            LEFT JOIN cp6_approval_start_v2.starts engine ON (engine.tenant_id,engine.environment_id,engine.owner,engine.submission_id)
              =(sub.tenant_id,sub.environment_id,sub.owner,sub.id)
            LEFT JOIN cp6_approval_decision_v2.outbox event ON (event.tenant_id,event.environment_id,event.consumer_owner,event.submission_id)
              =(sub.tenant_id,sub.environment_id,sub.owner,sub.id)
            LEFT JOIN cp6_approval_delivery_v2.delivery delivery ON (delivery.tenant_id,delivery.environment_id,delivery.outbox_id)
              =(event.tenant_id,event.environment_id,event.id)
            WHERE sub.tenant_id={db.CurrentTenantId} AND sub.environment_id={environment} AND sub.binding_id={head.Id} AND sub.owner={head.Owner}
            ORDER BY sub.id,event.id
            """).ToArrayAsync(ct);
        var events = supported ? await OwnerEvents(environment, ct) : [];
        var valid = registration is { Valid: true } && registration.Binding == head.Id && !legacyEnabled && pending == 0
            && pins.All(pin => pin.Instance == null ? pin.Event == null : pin.EngineVersion == pin.Version);
        var evidence = new { db.CurrentTenantId, environment, head, registration, legacyEnabled, legacySource = "Wf_FlowInstance",
            legacyClassification = "UNVERIFIED_LEGACY", missing = "OWNER_APPLICATION_RECEIPT", unverifiedLegacy = legacy, pins, events };
        var watermark = ApprovalOwnerRouteCutoverService.Hash(evidence);
        var registered = registration == null ? "UNREGISTERED" : ApprovalOwnerRouteCutoverService.Hash(registration);
        var state = !supported ? "UNMIGRATED" : last?.State == "PAUSED" ? "PAUSED" : !valid || last != null && last.RegistrationDigest != registered
            ? "QUARANTINED" : last?.State ?? "ORIGINAL";
        var writer = state is "ORIGINAL" or "ACTIVE" ? "PERSISTENT" : !supported ? "ORIGINAL" : "NONE";
        var sequence = last?.Sequence ?? 0;
        var tag = $"\"ROUTE1:{head.Id:D}:{ApprovalOwnerRouteCutoverService.Hash(new { watermark, sequence })}\"";
        return new(new(head.Id, head.RevisionId, head.TimelineId, head.Owner, head.BizType, head.SubjectKind, state, writer,
            sequence, tag, legacy.Length, pending, pins.Length, pins.Count(pin => pin.Event != null && pin.Delivery != "RECEIVED"),
            last?.BatchId, events.Count(item => item.Kind == "SUBMISSION" && item.State is not ("RECEIVED" or "DUPLICATE_OF")),
            events.Count(item => item.Kind == "WITHDRAWAL" && item.State is not ("WITHDRAWN" or "TERMINAL_CONFLICT")),
            events.Count(item => item.Kind == "RECEIPT" && item.State != "RECORDED"), watermark),
            last, watermark, registered, valid, evidence);
    }

    private async Task<(UserPermissionContext Actor, Head Head)> RouteAccess(Guid binding, CancellationToken ct)
    {
        await Root(ct);
        var actor = await Actor(ct);
        await FieldsPermission(actor, false, ct);
        var head = await HeadFor(actor, binding, ct);
        await Ready(ct);
        return (actor, head);
    }

    public async Task<ApprovalOwnerRouteView> OwnerRouteAsync(Guid binding, CancellationToken ct = default)
    {
        Entry();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var (actor, head) = await RouteAccess(binding, ct);
        var current = await Inventory(head, ct);
        await CompleteRead(actor, ct, [head]);
        Clock();
        return current.View;
    }

    public async Task<ApprovalOwnerRouteReceipt> OwnerRouteOriginalAsync(Guid binding, Guid command, CancellationToken ct = default)
    {
        Entry();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var (actor, head) = await RouteAccess(binding, ct);
        var row = await Original(actor.UserId, command, ct);
        await CompleteRead(actor, ct, [head]);
        Clock();
        if (row?.Operation != RouteOperation || row.BindingId != binding) throw Error("RESOURCE_NOT_FOUND", 404);
        return JsonSerializer.Deserialize<ApprovalOwnerRouteReceipt>(row.ResultJson, Json)!;
    }

    private static (Guid Command, string Action, string Reason, string Digest) ParseRoute(Guid binding, string? tag, byte[] raw)
    {
        StrictJsonDocument document;
        try { document = WorkflowCommandJsonV1.Parse(raw); }
        catch (JsonException) { throw Error("MALFORMED_JSON", 400); }
        using var parsed = document;
        try
        {
            var root = document.RootElement;
            Shape(root, "commandId", "action", "reason");
            Id(root, "commandId");
            var action = root.GetProperty("action").GetString();
            var reason = root.GetProperty("reason").GetString();
            if (action is not ("PREPARE" or "ACTIVATE" or "PAUSE") || !Key(reason, 500)) throw new JsonException();
            return (root.GetProperty("commandId").GetGuid(), action, reason!,
                ApprovalOwnerRouteCutoverService.Hash(new { binding, tag, body = WorkflowCommandJsonV1.Canonical(root) }));
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException)
        { throw Error("ROUTE_SHAPE_INVALID", 422); }
    }

    public async Task<ApprovalOwnerRouteReceipt> ChangeOwnerRouteAsync(Guid binding, string? tag, byte[] raw, CancellationToken ct = default)
    {
        Entry();
        for (var attempt = 1; ; attempt++)
        {
            try { return await ChangeRouteOnce(binding, tag, raw, ct); }
            catch (PostgresException error) when (error.SqlState is "40001" or "40P01" && attempt < 3) { ct.ThrowIfCancellationRequested(); }
        }
    }

    private async Task<ApprovalOwnerRouteReceipt> ChangeRouteOnce(Guid binding, string? tag, byte[] raw, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var (actor, head) = await RouteAccess(binding, ct);
        var command = ParseRoute(binding, tag, raw);
        var original = await Original(actor.UserId, command.Command, ct);
        if (original != null)
        {
            var target = await HeadFor(actor, original.BindingId, ct);
            await CompleteRead(actor, ct, [head, target]);
            Clock();
            if (original.BindingId != binding || original.Operation != RouteOperation || command.Digest != original.Digest)
                throw Error("INTENT_PAYLOAD_CONFLICT", 409);
            return JsonSerializer.Deserialize<ApprovalOwnerRouteReceipt>(original.ResultJson, Json)!;
        }
        var lease = await fence.AcquireAsync(ct);
        await Ready(ct);
        await FieldsPermission(actor, true, ct);
        var current = await Inventory(head, ct);
        if (tag == null) throw Error("PRECONDITION_REQUIRED", 428);
        if (tag != current.View.Etag) throw Error("VERSION_CHANGED", 412);
        if (current.View.State == "UNMIGRATED") throw Error("OWNER_ROUTE_UNSUPPORTED", 409);
        var next = command.Action switch
        {
            "PREPARE" => "PREPARED",
            "ACTIVATE" when current.CanActivate && current.Last is { State: "PREPARED" } && current.Last.Watermark == current.Watermark => "ACTIVE",
            "PAUSE" when current.Last?.State != "PAUSED" => "PAUSED",
            _ => throw Error("OWNER_ROUTE_RECONCILIATION_REQUIRED", 409)
        };
        var receipt = new ApprovalOwnerRouteReceipt(command.Command, binding, next == "PREPARED" ? Guid.NewGuid() : current.Last?.BatchId ?? Guid.NewGuid(),
            checked(current.View.Sequence + 1), next, current.Watermark, current.RegistrationDigest, head.RevisionId, head.TimelineId);
        var final = await Actor(ct);
        if (actor.UserId != final.UserId) throw Error("AUTHENTICATION_REQUIRED", 401);
        var permissions = await FieldsPermission(final, true, ct);
        var finalHead = await HeadFor(final, binding, ct);
        if ((await Inventory(finalHead, ct)).View.Etag != tag) throw Error("VERSION_CHANGED", 412);
        var writerXid = await db.Database.SqlQueryRaw<string>("SELECT pg_current_xact_id()::text AS \"Value\"").SingleAsync(ct);
        var evidence = Serialize(new { writerXid, actor.UserId, command.Action, command.Reason, command.Digest, tag,
            rawDigest = MainOwnerOperationJournalV1.Digest(raw), lease.Snapshot, permissions, current.Evidence, previous = current.Last?.CommandId });
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_approval_binding_v2.commands(tenant_id,environment_id,actor_id,command_id,binding_id,operation,digest,raw_body,result_json,evidence_json,recorded_at)
            VALUES({db.CurrentTenantId},{fence.EnvironmentId},{actor.UserId},{command.Command},{binding},{RouteOperation},{command.Digest},
              {raw},{Serialize(receipt)},{evidence},clock_timestamp())
            """, ct);
        await Ready(ct);
        await fence.ValidateAsync(lease, ct);
        Clock();
        ct.ThrowIfCancellationRequested();
        try { await transaction.CommitAsync(ct); }
        catch (PostgresException error) when (error.SqlState is "40001" or "40P01") { throw; }
        catch (Exception error) { throw new ScopeAuthorizationExceptionV1("OUTCOME_UNKNOWN", 504, error); }
        return receipt;
    }
}
