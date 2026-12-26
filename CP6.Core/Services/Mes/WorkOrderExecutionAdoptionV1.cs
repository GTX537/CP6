using System.Globalization;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Entity.DomainModels.Mes;
using CP6.Entity.DomainModels.Plm;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Mes.MaterialValuesV1;
using static CP6.Core.Services.Mes.ProductionExecutionLedgerV1;

namespace CP6.Core.Services.Mes;

internal sealed record WorkOrderExecutionDeliveryV1(Guid OperationId, Guid MessageId, Guid EventId, Guid RootId,
    EngineeringSourceRefV1 Fact, ProductionEventV1 Event);

public sealed record WorkOrderExecutionMeterV1(ReleaseUseMeter Limit, string Actual, string Covered,
    string UncoveredExposure, string AddedCovered, string AddedExposure);

public sealed record WorkOrderExecutionReceiptV1(Guid OperationId, Guid ExecutionId, EngineeringSourceRefV1 Fact,
    EngineeringSourceRefV1? Previous, EngineeringSourceRefV1[] Dependencies, ProductionScopeV1 Scope,
    Guid IdentityDomain, Guid ActualId, EngineeringSourceRefV1 SiteSource, string Action, string OccurredAt,
    string PhysicalFrom, string PhysicalTo, ProductionPartV1[] Coverage, string Good, string Defect,
    WorkOrderExecutionMeterV1[] Meters, ProductionOutputAllowanceV1[] Outputs, string EvidenceVersion,
    Guid? SuspensionAtAdoption);

public sealed record WorkOrderExecutionProofV1(WorkOrderExecutionReceiptV1 Receipt, bool Effective,
    bool PendingSuccessor, bool Suspended, Guid? SuspensionId, bool Restricted)
{
    public string State => "APPLIED";
}

public sealed record WorkOrderExecutionResultV1(Guid OperationId, string State, WorkOrderExecutionProofV1? Proof);

internal sealed record WorkOrderExecutionSourceV1(ProductionEventV1 Event, ProductionEventV1? Prior,
    EngineeringSourceRefV1[] Dependencies, ReleaseReservationShare[] Shares, Guid? SuspensionId,
    bool SourceAdvanced, bool Restricted);

public sealed partial class ProductionExecutionOwnerV1
{
    public WorkOrderExecutionAdoptionV1 WorkOrderFacts => new(db, this);

    // 由 EXEC 从已提交发件原件构造投递，运输重试无权改写业务标识。
    internal Task<WorkOrderExecutionDeliveryV1> WorkOrderDeliveryAsync(Guid root, Guid execution, Guid operation,
        Guid message, Guid eventId, CancellationToken ct) => Execute(false, async (access, t) =>
    {
        var work = await Load(access, root, false, t);
        var original = await ledger.Original(access.ActorId, root, execution, t) ?? throw Hidden();
        await RequireDisclosure(access, work, original, t);
        if (!original.Targets.Contains("WO")) throw Hidden();
        return new WorkOrderExecutionDeliveryV1(operation, message, eventId, root, WorkOrderRef(original), original);
    }, ct);

    internal Task<T> RunWorkOrder<T>(bool write, Func<OperationsAccessV1, CancellationToken, Task<T>> body,
        CancellationToken ct) => Execute(write, body, ct);

    internal async Task CheckWorkOrderAccess(OperationsAccessV1 caller, Guid root, CancellationToken ct)
    {
        if (!caller.OwnsContext(db) || !owner.Owns(db) || !fence.Owns(db)) throw Unavailable();
        fence.RequireTransaction();
        var read = await caller.SourceAsync(OperationsOwnerV1.Mes, ct);
        await read.RequireWorkOrderIdentity(root, ct);
        var production = await caller.SourceAsync(OperationsOwnerV1.Production, ct);
        if (!await production.ProductionWorkOrders().AnyAsync(w => w.Id == root, ct)) throw Hidden();
        read.AtCommit(t => read.RequireWorkOrderIdentity(root, t));
    }

    internal async Task CheckDeliveryAccess(OperationsAccessV1 caller, WorkOrderExecutionDeliveryV1 d, CancellationToken ct)
    {
        var e = d.Event.Evidence;
        var work = await Load(caller, d.RootId, false, ct);
        if (e.Scope.Authority != work.Snapshot.Source.ExpectedScope || site == null ||
            !await site.CanDiscloseAsync(db, caller.ActorId, OperationsOwnerV1.Freeze(e), ct)) throw Hidden();
        await RequireAction(caller, work.Receipt.WorkOrderNo, e.Action, ct);
        caller.AtCommit(async last =>
        {
            if (!await site.CanDiscloseAsync(db, caller.ActorId, OperationsOwnerV1.Freeze(e), last)) throw Hidden();
        });
    }

    // 这里只查当时已成立的绑定。现时暂停限制新增作用，不能抹去当时的准入或实际量。
    internal async Task<WorkOrderExecutionSourceV1?> WorkOrderSource(OperationsAccessV1 caller, Guid root,
        Guid generation, long revision, CancellationToken ct)
    {
        await CheckWorkOrderAccess(caller, root, ct);
        var lease = await fence.AcquireAsync(ct);
        caller.AtCommit(t => fence.ValidateAsync(lease, t));
        var work = await Load(caller, root, false, ct);
        await WorkOrderReleaseOwnerV1.HoldExecutionRoot(db, root, ct);
        var value = await ledger.ForWorkOrder(caller.ActorId, root, generation, revision, ct);
        if (value == null) return null;
        await RequireDisclosure(caller, work, value, ct);
        var e = value.Evidence;
        var scope = e.Scope;
        var op = work.Snapshot.Operations.Single(o => o.Operation.OccurrenceId == scope.OccurrenceId).Operation;
        var restricted = work.Header.Status is not (WorkOrderStatus.Draft or WorkOrderStatus.Confirmed) ||
            work.Admission.Claims.Any(c => c.CurrentDecision != null);
        // 已通过历史披露。复用执行侧的当前资源判定，运行与停机待核时保留历史，阻止新作用。
        try { await ResourceCut(caller, work, e, true, ct); }
        catch (OrderPriceCorrectionException error) when (error is { Status: 409, Message: "EXEC_RESOURCE_UNPROVEN" })
        {
            restricted = true;
        }
        await ledger.Hold("measurement", e.IdentityDomain, ct);
        await ledger.Hold("basis", scope.ProcessId, ct);
        await ledger.Hold("work", scope.ProcessId, ct);

        var original = await ledger.ForWorkOrder(caller.ActorId, root, generation, revision, ct) ?? throw Hidden();
        var registration = await ProductionExecutionSourcesV1.Registration(db, caller, work.Receipt, ct);
        if (!Equal(value, original) || registration.ReleaseId != scope.ReleaseId ||
            !Equal(registration.Root, work.Admission.Root) || scope != Scope(work, op.OccurrenceId)) throw Unavailable();
        var prior = revision == 1 ? null :
            await ledger.ForWorkOrder(caller.ActorId, root, generation, revision - 1, ct) ?? throw Unavailable();
        if (prior != null) ProductionExecutionDecisionV1.RequireBinding(prior.Evidence, e);
        var intent = ProductionExecutionDecisionV1.Intent(scope, e, prior?.Receipt, work.Admission.Engineering.Manufacturing.Outputs);
        if (!Equal(intent, original.Receipt.Intent) || (revision == 1) != (e.Action == "START") ||
            prior != null && prior.Receipt.State != "RUNNING") throw Unavailable();
        await Dependencies(work, op, e, ct);
        var predecessors = new List<EngineeringSourceRefV1>();
        foreach (var id in op.DependsOn.Order())
        {
            var end = await ledger.Head(root, id, ct) ?? throw Unavailable();
            if (!end.Targets.Contains("WO")) throw Unavailable();
            predecessors.Add(WorkOrderRef(end));
        }
        var head = await ledger.Head(root, op.OccurrenceId, ct) ?? throw Unavailable();
        var suspension = await CurrentSuspension(root, registration, ct);
        caller.AtCommit(async last =>
        {
            if (site == null || !await site.CanDiscloseAsync(db, caller.ActorId, OperationsOwnerV1.Freeze(e), last) ||
                !Equal(original, await ledger.ForWorkOrder(caller.ActorId, root, generation, revision, last))) throw Hidden();
            await Dependencies(work, op, e, last);
            if (!Equal(head, await ledger.Head(root, op.OccurrenceId, last)) ||
                await CurrentSuspension(root, registration, last) != suspension) throw Unavailable();
        });
        return new(original, prior, predecessors.ToArray(), work.Snapshot.Reservation.Shares, suspension,
            head.Receipt.OperationId != original.Receipt.OperationId, restricted);
    }

    private async Task<Guid?> CurrentSuspension(Guid root, ProductionReleaseV1 registration, CancellationToken ct)
    {
        const string binding = "Main.Mes.WorkOrderRelease.SuspendRoot.v1";
        const string journal = "Main.Mes.WorkOrderRelease.Suspend.v1";
        var store = new MainOwnerOperationJournalV1(db);
        var row = await store.ReadCommitted(binding, root, ct);
        if (row == null) return registration.Suspended ? throw Unavailable() : null;
        var id = JsonSerializer.Deserialize<Guid>(row.Result);
        var decision = await store.ReadCommitted(journal, id, ct);
        var input = MainOwnerOperationJournalV1.Encode(new WorkOrderReleaseSuspendV1(id, root, registration.ReleaseId));
        if (!registration.Suspended || row.Contract != binding || row.State != "COMMITTED" ||
            !row.Objects.SequenceEqual([root]) || !MainOwnerOperationJournalV1.Matches(row, input) ||
            decision is not { Contract: journal, State: "COMMITTED" } || !decision.Objects.SequenceEqual([root]) ||
            !MainOwnerOperationJournalV1.Matches(decision, input) ||
            JsonSerializer.Deserialize<WorkOrderReleaseControlReceiptV1>(decision.Result) is not { ExecutionAdmission: "SUSPENDED" } stop ||
            stop.OperationId != id || stop.RootId != root || stop.ReleaseOperationId != registration.ReleaseId ||
            stop.SnapshotId != registration.Root.SnapshotId) throw Unavailable();
        return id;
    }
}

// 收件与消费分两次事务。后续所有读取与写入使用同一份已提交来源和同一资格判定。
public sealed class WorkOrderExecutionAdoptionV1
{
    private const string Journal = "Main.Mes.WorkOrderExecutionAdoption.v1";
    private readonly CP6Context db;
    private readonly ProductionExecutionOwnerV1 execution;
    private Guid Tenant => db.CurrentTenantId;

    internal WorkOrderExecutionAdoptionV1(CP6Context db, ProductionExecutionOwnerV1 execution) =>
        (this.db, this.execution) = (db, execution);

    private static long Revision(string value) => long.Parse(value, CultureInfo.InvariantCulture);

    private static WorkOrderExecutionDeliveryV1 Parse(byte[] body)
    {
        if (body is not { Length: > 0 and <= 4194304 }) throw Error("WO_EXEC_INVALID", 400);
        WorkOrderExecutionDeliveryV1? d;
        try { d = JsonSerializer.Deserialize<WorkOrderExecutionDeliveryV1>(body, MaterialValuesV1.Json); }
        catch (JsonException) { throw Error("WO_EXEC_INVALID", 400); }
        if (d == null || d.RootId == Guid.Empty || d.OperationId == Guid.Empty || d.EventId == Guid.Empty ||
            d.MessageId == Guid.Empty || !Exact(d.Fact, "MES-EXEC") || !Version(d.Fact.Version) ||
            d.Event?.Evidence?.Scope?.Authority == null || d.Event.Receipt?.Intent == null ||
            !Exact(d.Event.Evidence.Source, "MES_SITE") || !Exact(d.Event.Evidence.Permit, "MES_WO") ||
            !Exact(d.Event.Evidence.Qualification, "MES_SITE") ||
            d.Event.Evidence.Action is not ("START" or "REPORT" or "COMPLETE"))
            throw Error("WO_EXEC_INVALID", 400);
        // 旧合同把显式空登记视为多余字段。仅缺省才允许走原收件路径。
        if (d.Event.Evidence.ScopeMapping == null)
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.GetProperty("event").GetProperty("evidence").TryGetProperty("scopeMapping", out _))
                throw Error("WO_EXEC_INVALID", 400);
        }
        return d;
    }

    public async Task<WorkOrderExecutionResultV1> AdoptAsync(byte[] input, CancellationToken ct = default)
    {
        var received = await ReceiveAsync(input, ct);
        return received.Conflict ? new(received.Delivery.OperationId, "CONFLICT", null) :
            await ResolveAsync(received.Delivery.RootId, received.Delivery.OperationId, ct);
    }

    internal Task<(WorkOrderExecutionDeliveryV1 Delivery, bool Conflict)> ReceiveAsync(byte[] input,
        CancellationToken ct = default)
    {
        var body = input?.ToArray() ?? throw Error("WO_EXEC_INVALID", 400);
        var d = Parse(body);
        return execution.RunWorkOrder(true, async (access, t) =>
        {
            await RequireWrite(access, d.RootId, t);
            if (d.Event.Evidence.Scope.RootId != d.RootId || d.Event.Receipt.Intent.RootId != d.RootId ||
                d.Event.Evidence.Scope.Authority.TenantId != Tenant ||
                d.Event.Evidence.Scope.Authority.ActorId != access.ActorId) throw Hidden();
            var locks = new ProductionExecutionLedgerV1(db);
            foreach (var id in new[] { d.OperationId, d.MessageId, d.EventId }.Distinct().Order())
                await locks.Hold("wo-transport", id, t);
            await execution.CheckDeliveryAccess(access, d, t);
            // 带登记的新合同只收已提交的 EXEC 事件原字节。运输编号不属于事件正文。
            if (d.Event.Evidence.ScopeMapping != null)
            {
                var originalEvent = await locks.ForWorkOrder(access.ActorId, d.RootId, d.Fact.Id, Revision(d.Fact.Version), t);
                using var document = JsonDocument.Parse(body);
                if (originalEvent == null || WorkOrderRef(originalEvent) != d.Fact ||
                    !System.Text.Encoding.UTF8.GetBytes(document.RootElement.GetProperty("event").GetRawText())
                        .AsSpan().SequenceEqual(Bytes(originalEvent)))
                    return (d, true);
            }
            var existing = await db.Database.SqlQuery<byte[]>($"""
                SELECT i.body AS "Value" FROM cp6_mes_wo_exec_v1.inbox i WHERE i.tenant_id={Tenant}
                  AND i.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
                  AND (i.operation_id={d.OperationId} OR
                    ((i.message_id={d.MessageId} OR i.event_id={d.EventId}) AND NOT EXISTS(
                        SELECT FROM cp6_mes_wo_exec_v1.conflicts c WHERE c.tenant_id=i.tenant_id
                          AND c.operation_id=i.operation_id AND c.body_digest=i.body_digest)))
                ORDER BY (i.operation_id={d.OperationId}) DESC, i.operation_id
                """).ToListAsync(t);
            Guid? conflict = null;
            var replay = false;
            foreach (var raw in existing)
            {
                var prior = Parse(raw);
                if (prior.RootId != d.RootId || prior.Event.Evidence.Scope.Authority.ActorId != access.ActorId) throw Hidden();
                replay = prior.OperationId == d.OperationId;
                if (replay && Equal(prior, d)) break;
                if (replay || prior.Fact != d.Fact || !Equal(prior.Event, d.Event))
                {
                    await execution.WorkOrderSource(access, prior.RootId, prior.Fact.Id, Revision(prior.Fact.Version), t);
                    conflict = prior.OperationId;
                    break;
                }
            }
            if (!replay)
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO cp6_mes_wo_exec_v1.inbox(tenant_id,root_id,actor_id,operation_id,message_id,event_id,
                        generation,revision,body,body_digest,fact_digest)
                    VALUES({Tenant},{d.RootId},{access.ActorId},{d.OperationId},{d.MessageId},{d.EventId},
                        {d.Fact.Id},{Revision(d.Fact.Version)},{body},{Hash(body)},{d.Fact.Digest})
                    """, t);
            // 新命令即使复用了冲突运输号，也须能按自己的原键查回冲突。旧命令仍查原收件。
            if (conflict is { } original) await Conflict(d.OperationId, original, body, "TRANSPORT", t);
            return (d, conflict != null);
        }, ct);
    }

    private async Task RequireWrite(OperationsAccessV1 access, Guid root, CancellationToken ct)
    {
        if (!access.HoldsWriteFence) throw Unavailable();
        await execution.CheckWorkOrderAccess(access, root, ct);
        var write = await access.ActionAsync(OperationsOwnerV1.Mes, "start", ct);
        await write.RequireWorkOrderIdentity(root, ct);
        write.AtCommit(t => write.RequireWorkOrderIdentity(root, t));
    }

    private Task Conflict(Guid operation, Guid original, byte[] body, string reason, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_mes_wo_exec_v1.conflicts(tenant_id,operation_id,original_id,body,body_digest,reason)
            VALUES({Tenant},{operation},{original},{body},{Hash(body)},{reason}) ON CONFLICT DO NOTHING
            """, ct);

    public Task<WorkOrderExecutionResultV1> ResolveAsync(Guid root, Guid operation, CancellationToken ct = default) =>
        execution.RunWorkOrder(true, (a, t) => ResolveWithinAsync(a, root, operation, t), ct);

    internal async Task<WorkOrderExecutionResultV1> ResolveWithinAsync(OperationsAccessV1 access, Guid root,
        Guid operation, CancellationToken ct)
    {
        await RequireWrite(access, root, ct);
        return await Observe(access, root, operation, true, ct);
    }

    public Task<WorkOrderExecutionResultV1> OriginalAsync(Guid root, Guid operation, CancellationToken ct = default) =>
        execution.RunWorkOrder(false, (a, t) => Observe(a, root, operation, false, t), ct);

    private async Task<WorkOrderExecutionResultV1> Observe(OperationsAccessV1 access, Guid root, Guid operation,
        bool resolve, CancellationToken ct)
    {
        await execution.CheckWorkOrderAccess(access, root, ct);
        var raw = await db.Database.SqlQuery<byte[]>($"""
            SELECT body AS "Value" FROM cp6_mes_wo_exec_v1.inbox
            WHERE tenant_id={Tenant} AND root_id={root} AND actor_id={access.ActorId} AND operation_id={operation}
              AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
            """).SingleOrDefaultAsync(ct) ?? throw Hidden();
        var d = Parse(raw);
        if (d.RootId != root || d.OperationId != operation) throw Unavailable();
        var revision = Revision(d.Fact.Version);
        var source = await execution.WorkOrderSource(access, root, d.Fact.Id, revision, ct);
        if (source == null) await execution.CheckDeliveryAccess(access, d, ct);
        if (await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_mes_wo_exec_v1.conflicts
                WHERE tenant_id={Tenant} AND operation_id={operation} AND body_digest={Hash(raw)}
                  AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()) AS "Value"
            """).SingleAsync(ct)) return new(operation, "CONFLICT", null);
        if (source == null) return new(operation, "PENDING", null);
        if (d.Fact != WorkOrderRef(source.Event) || !Equal(source.Event, d.Event))
        {
            if (resolve) await Conflict(operation, operation, raw, "FACT", ct);
            return new(operation, "CONFLICT", null);
        }
        var receipt = await Committed(root, d.Fact.Id, revision, ct);
        if (receipt != null)
            return new(operation, "APPLIED", await Proof(source, receipt, ct));
        if (!resolve) return new(operation, "PENDING", null);

        // 只沿已提交的工序前驱及跨工序承接推进。缺口保留在收件箱，补齐后按原命令续办。
        if (source.Prior != null)
        {
            var previous = await Committed(root, d.Fact.Id, revision - 1, ct);
            if (previous == null) return new(operation, "PENDING", null);
            if (previous.Fact != WorkOrderRef(source.Prior) || previous.Scope != source.Event.Evidence.Scope ||
                previous.ActualId != source.Event.Evidence.StableOccurrenceId ||
                previous.IdentityDomain != source.Event.Evidence.IdentityDomain) throw Unavailable();
        }
        foreach (var dependency in source.Dependencies)
        {
            var predecessor = await Committed(root, dependency.Id, Revision(dependency.Version), ct);
            if (predecessor == null) return new(operation, "PENDING", null);
            if (predecessor.Fact != dependency || predecessor.Action != "COMPLETE") throw Unavailable();
        }
        var next = await db.Database.SqlQuery<long>($"""
            SELECT coalesce(max(evidence_version),0)+1 AS "Value" FROM cp6_mes_wo_exec_v1.decisions
            WHERE tenant_id={Tenant} AND root_id={root}
            """).SingleAsync(ct);
        receipt = Decide(operation, source, next);
        await Append(access, raw, receipt, next, ct);
        return new(operation, "APPLIED", Qualify(source, receipt, true));
    }

    internal static WorkOrderExecutionMeterV1 Measure(ProductionMeterV1 meter, ReleaseReservationShare share, decimal prior)
    {
        if (meter.Limit != share.Limit) throw Unavailable();
        var actual = Number(meter.Value);
        var available = Math.Min(Number(share.Limit.Maximum), Number(share.Granted)) - Number(share.Released);
        if (available < 0 || actual < prior) throw Unavailable();
        var covered = Math.Min(actual, available);
        var previous = Math.Min(prior, available);
        return new(meter.Limit, Format(actual), Format(covered), Format(actual - covered),
            Format(covered - previous), Format((actual - covered) - (prior - previous)));
    }

    private static WorkOrderExecutionReceiptV1 Decide(Guid operation, WorkOrderExecutionSourceV1 source, long version)
    {
        var e = source.Event.Evidence;
        var r = source.Event.Receipt;
        var limits = source.Shares.Where(s => s.Limit.OccurrenceId == e.Scope.OccurrenceId).ToArray();
        if (limits.Length == 0 || limits.Length != e.Meters.Length ||
            limits.Any(l => e.Meters.Count(m => m.Limit == l.Limit) != 1)) throw Unavailable();
        var meters = limits.Select(l => Measure(e.Meters.Single(m => m.Limit == l.Limit), l,
            source.Prior == null ? Number(l.Covered) :
                Number(source.Prior.Evidence.Meters.Single(m => m.Limit == l.Limit).Value))).ToArray();
        var previous = source.Prior == null ? null : WorkOrderRef(source.Prior);
        return new(operation, r.OperationId, WorkOrderRef(source.Event), previous, source.Dependencies, e.Scope,
            e.IdentityDomain, e.StableOccurrenceId, e.Source, e.Action, e.Time.Normalize().Value, e.PhysicalFrom,
            e.PhysicalTo, source.Event.Coverage, r.Good, r.Defect, meters, r.Outputs,
            version.ToString(CultureInfo.InvariantCulture), source.SuspensionId);
    }

    private async Task Append(OperationsAccessV1 access, byte[] raw, WorkOrderExecutionReceiptV1 r, long version,
        CancellationToken ct)
    {
        var root = r.Scope.RootId;
        var operation = r.OperationId;
        var revision = Revision(r.Fact.Version);
        var meters = Bytes(r.Meters);
        await new MainOwnerOperationJournalV1(db).Store(Journal, Journal, operation, access.ActorId, raw, r,
            [root, r.Scope.OccurrenceId], new { action = "APPLIED", r.Fact, r.Previous, r.EvidenceVersion,
                r.SuspensionAtAdoption, access.ReadScopeVersion }, ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_mes_wo_exec_v1.decisions(tenant_id,root_id,operation_id,exec_id,generation,
                occurrence_id,domain_id,actual_id,revision,fact_digest,evidence_version)
            VALUES({Tenant},{root},{operation},{r.ExecutionId},{r.Fact.Id},{r.Scope.OccurrenceId},
                {r.IdentityDomain},{r.ActualId},{revision},{r.Fact.Digest},{version})
            """, ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_mes_wo_exec_v1.notifications(tenant_id,operation_id,body,digest)
            VALUES({Tenant},{operation},{meters},{Hash(meters)})
            """, ct);
        access.AtCommit(async last =>
        {
            if (!await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_mes_wo_exec_v1.decisions d
                    JOIN cp6_main_owner_v1.operations j USING(tenant_id,owner,operation_id)
                    JOIN cp6_mes_wo_exec_v1.notifications n USING(tenant_id,operation_id)
                    WHERE d.tenant_id={Tenant} AND d.root_id={root} AND d.operation_id={operation}
                      AND d.writer_xid=pg_current_xact_id_if_assigned() AND n.writer_xid=d.writer_xid
                      AND d.evidence_version={version} AND j.actor_id={access.ActorId} AND j.input_bytes={raw}
                      AND j.result_bytes={MainOwnerOperationJournalV1.Encode(r)} AND n.body={meters}) AS "Value"
                """).SingleAsync(last)) throw Unavailable();
        });
    }

    private sealed record Stored(Guid Operation, Guid Execution, Guid Actor, Guid Occurrence, Guid Domain, Guid Actual,
        string Digest, long EvidenceVersion, byte[] Result, byte[] Notification);

    // 同一事务内释放保存点不会使顶层 writer_xid 成为已提交决定。
    internal async Task<WorkOrderExecutionReceiptV1?> Committed(Guid root, Guid generation, long revision, CancellationToken ct)
    {
        var saved = await db.Database.SqlQuery<Stored>($"""
            SELECT d.operation_id AS "Operation",d.exec_id AS "Execution",j.actor_id AS "Actor",
                d.occurrence_id AS "Occurrence",d.domain_id AS "Domain",d.actual_id AS "Actual",
                d.fact_digest AS "Digest",d.evidence_version AS "EvidenceVersion",
                j.result_bytes AS "Result",n.body AS "Notification" FROM cp6_mes_wo_exec_v1.decisions d
            JOIN cp6_main_owner_v1.operations j USING(tenant_id,owner,operation_id)
            JOIN cp6_mes_wo_exec_v1.inbox i USING(tenant_id,operation_id)
            JOIN cp6_mes_wo_exec_v1.notifications n USING(tenant_id,operation_id)
            WHERE d.tenant_id={Tenant} AND d.root_id={root} AND d.generation={generation} AND d.revision={revision}
              AND d.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned() AND n.writer_xid=d.writer_xid
              AND i.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
              AND j.actor_id=i.actor_id AND j.state='COMMITTED' AND j.contract=d.owner
              AND j.input_bytes=i.body AND j.input_sha256=i.body_digest AND j.object_ids=ARRAY[d.root_id,d.occurrence_id]
            """).SingleOrDefaultAsync(ct);
        if (saved == null) return null;
        var receipt = JsonSerializer.Deserialize<WorkOrderExecutionReceiptV1>(saved.Result) ?? throw Unavailable();
        if (receipt.OperationId != saved.Operation || receipt.ExecutionId != saved.Execution ||
            receipt.Scope.Authority.TenantId != Tenant || receipt.Scope.Authority.ActorId != saved.Actor ||
            receipt.IdentityDomain != saved.Domain || receipt.ActualId != saved.Actual || receipt.Scope.OccurrenceId != saved.Occurrence ||
            receipt.Scope.RootId != root || receipt.Fact.Id != generation || !Exact(receipt.Fact, "MES-EXEC") ||
            receipt.Fact.Version != revision.ToString(CultureInfo.InvariantCulture) || receipt.Fact.Digest != saved.Digest ||
            receipt.EvidenceVersion != saved.EvidenceVersion.ToString(CultureInfo.InvariantCulture) ||
            !saved.Notification.AsSpan().SequenceEqual(Bytes(receipt.Meters))) throw Unavailable();
        return receipt;
    }

    private static WorkOrderExecutionProofV1 Qualify(WorkOrderExecutionSourceV1 source,
        WorkOrderExecutionReceiptV1 receipt, bool effective)
    {
        var suspended = source.SuspensionId != null;
        return new(receipt, effective, effective && source.SourceAdvanced, suspended, source.SuspensionId,
            suspended || !effective || source.SourceAdvanced || source.Restricted ||
            receipt.Meters.Any(m => Number(m.UncoveredExposure) != 0));
    }

    private async Task<WorkOrderExecutionProofV1> Proof(WorkOrderExecutionSourceV1 source,
        WorkOrderExecutionReceiptV1 receipt, CancellationToken ct)
    {
        var fact = WorkOrderRef(source.Event);
        var root = source.Event.Evidence.Scope.RootId;
        // 按发生时的控制引用重建整份证明。今日停止另列，不能倒写历史。
        var expected = Decide(receipt.OperationId, source with { SuspensionId = receipt.SuspensionAtAdoption },
            Revision(receipt.EvidenceVersion));
        if (!Equal(expected, receipt)) throw Unavailable();
        var effective = !await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_mes_wo_exec_v1.decisions WHERE tenant_id={Tenant} AND root_id={root}
                AND generation={fact.Id} AND revision>{Revision(fact.Version)}
                AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()) AS "Value"
            """).SingleAsync(ct);
        return Qualify(source, receipt, effective);
    }

    public Task<WorkOrderExecutionProofV1> ReadAsync(Guid root, Guid generation, string revision,
        CancellationToken ct = default) => execution.RunWorkOrder(false, (a, t) =>
            Version(revision) ? ReadWithinAsync(a, root, generation, Revision(revision), t) : throw Hidden(), ct);

    internal async Task<WorkOrderExecutionProofV1> ReadWithinAsync(OperationsAccessV1 access, Guid root, Guid generation,
        long revision, CancellationToken ct)
    {
        var source = await execution.WorkOrderSource(access, root, generation, revision, ct) ?? throw Hidden();
        var receipt = await Committed(root, generation, revision, ct) ?? throw Hidden();
        return await Proof(source, receipt, ct);
    }

    // O05 在自己的原生写事务中参加。只核准确候选与 WO 证据，不授予下游库存、许可或产出决定。
    internal async Task<WorkOrderExecutionProofV1> HoldForAdmissionAsync(CP6Context transaction, OperationsAccessV1 caller,
        Guid root, EngineeringSourceRefV1 fact, ProductionOutputAllowanceV1 candidate, CancellationToken ct)
    {
        if (!ReferenceEquals(transaction, db) || !caller.OwnsContext(db) || !caller.HoldsWriteFence) throw Unavailable();
        if (!Exact(fact, "MES-EXEC") || !Version(fact.Version)) throw Error("RESOURCE_NOT_FOUND", 404);
        var revision = Revision(fact.Version);
        var proof = await ReadWithinAsync(caller, root, fact.Id, revision, ct);
        if (proof.Receipt.Fact != fact) throw Hidden();
        if (proof.Restricted || proof.Receipt.Action != "COMPLETE" || !proof.Receipt.Outputs.Contains(candidate))
            throw Error("WO_EXEC_NOT_ELIGIBLE");
        caller.AtCommit(async last =>
        {
            if (!Equal(proof.Receipt, await Committed(root, fact.Id, revision, last)) ||
                await db.Database.SqlQuery<bool>($"""
                    SELECT EXISTS(SELECT FROM cp6_mes_wo_exec_v1.decisions WHERE tenant_id={Tenant}
                        AND generation={fact.Id} AND revision>{revision}) AS "Value"
                    """).SingleAsync(last)) throw Error("WO_EXEC_NOT_ELIGIBLE");
        });
        return proof;
    }
}
