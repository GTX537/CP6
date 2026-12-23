using System.Globalization;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes.Scheduling;
using CP6.Core.Services.Plm;
using CP6.Entity.DomainModels.Mes;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Mes;

public partial class WorkOrderService
{
    // 仅供排程读门参加。原主体来自不可变回执，绝不以此替代当前读取者的授权。
    internal async Task<WorkOrderScheduleRootV1> ReadSchedulingSnapshotWithinOwnerAsync(
        OperationsAccessV1 access, Guid rootId, SchedRefV1? expected, CancellationToken ct)
    {
        if (!access.OwnsContext(_db) || access.Authorities[0].Resource != OperationsOwnerV1.Planning || access.Authorities[0].Action != "query" ||
            _db.Database.CurrentTransaction == null)
            throw IntakeMissing();
        var allowed = await access.PlanningOrders(ct);
        var header = await allowed.SingleOrDefaultAsync(w => w.Id == rootId, ct) ?? throw IntakeMissing();
        access.AtCommit(async token =>
        {
            if (!await allowed.AnyAsync(w => w.Id == rootId && w.WorkOrderNo == header.WorkOrderNo, token))
                throw IntakeMissing();
        });

        var journal = new MainOwnerOperationJournalV1(_db);
        var row = await journal.ReadCommitted(IntakeJournal, rootId, ct) ?? throw IntakeMissing();
        if (row.Actor == Guid.Empty || row.Input == null || !MainOwnerOperationJournalV1.Matches(row, row.Input))
            throw IntakeMissing();
        var receipt = DecodeIntake(row, rootId, row.Actor);
        var exact = SchedulingSnapshotRef(receipt);
        if (header.WorkOrderNo != receipt.WorkOrderNo || expected != null && expected != exact ||
            exact.Id == Guid.Empty || !EngineeringProductValuesV1.ValidDigest(exact.Digest) ||
            !await SchedulingOriginalsCommitted(rootId, exact.Id, ct)) throw IntakeMissing();

        var snapshot = await ReadIntakeSnapshot(journal, receipt, row.Actor, ct, committedOnly: true);
        var lease = await IntakeFence.AcquireAsync(ct);
        var intent = await ExecutionIntents.ReadOriginalAsync(_db, lease, receipt.Intent, ct);
        if (intent.State != "CREATED" || intent.Original?.ActorId != row.Actor ||
            intent.Original.Request != snapshot.Source || intent.CreationReceipt?.WorkOrderNo != receipt.WorkOrderNo ||
            snapshot.Source.ExpectedScope.TenantId != _db.CurrentTenantId ||
            snapshot.Source.ExpectedScope.EnvironmentId != IntakeFence.EnvironmentId ||
            snapshot.Source.ExpectedScope.ActorId != row.Actor) throw IntakeMissing();

        var reservation = await IntakeReservations.ReadOriginalAsync(_db, lease, receipt.Intent, ct);
        if (reservation.Receipt == null || reservation.Receipt.Reference != snapshot.Reservation.Reference ||
            !SameOriginal(reservation.Receipt, snapshot.Reservation)) throw IntakeMissing();
        if (snapshot.Deviation != null)
        {
            if (_intakeClaims == null || await _intakeClaims.ReadForQualityAsync(_db, lease, access, receipt.Intent, ct)
                is not { } original || !SameOriginal(original.Receipt, snapshot.Deviation)) throw IntakeMissing();
        }
        var baseline = await IntakeBaselines.Source(access, snapshot.Source.Baseline, current: false, ct);
        if (baseline.OriginalJson != snapshot.BaselineOriginal || snapshot.Operations is not { Length: > 0 } ||
            snapshot.Operations.DistinctBy(o => o.Operation.OccurrenceId).Count() != snapshot.Operations.Length)
            throw IntakeMissing();

        return await ProjectSchedulingRoot(access, header, receipt, snapshot, ct);

        static bool SameOriginal<T>(T left, T right) =>
            MainOwnerOperationJournalV1.Encode(left).AsSpan().SequenceEqual(MainOwnerOperationJournalV1.Encode(right));
    }

    private static SchedRefV1 SchedulingSnapshotRef(WorkOrderIntakeReceiptV1 receipt)
    {
        var reference = WorkOrderReleaseIdentityV1.Snapshot(new(receipt.WorkOrderId, receipt.SnapshotId, receipt.SnapshotDigest, []));
        return new(reference.Owner, reference.Id, reference.Version, reference.Digest);
    }

    // 只投影本事务已核对的工单和快照。对外读取仍须先通过全部来源的披露门。
    internal async Task<WorkOrderScheduleRootV1> ProjectSchedulingRoot(OperationsAccessV1 access, WorkOrder header,
        WorkOrderIntakeReceiptV1 receipt, WorkOrderManufacturingSnapshotV1 snapshot, CancellationToken ct)
    {
        var rootId = receipt.WorkOrderId;
        var exact = SchedulingSnapshotRef(receipt);
        if (!access.OwnsContext(_db) || _db.Database.CurrentTransaction == null ||
            header.Id != rootId || header.WorkOrderNo != receipt.WorkOrderNo || snapshot.RootId != rootId ||
            snapshot.Id != exact.Id || snapshot.Source.ExpectedScope.TenantId != _db.CurrentTenantId) throw IntakeMissing();
        // 原建单的完整投影逐行校验。业务复合键、创建批次及冻结属性必须同时成立，不能按显示码或排序猜配。
        var quantity = decimal.Parse(snapshot.Source.ScopeTo, CultureInfo.InvariantCulture)
            - decimal.Parse(snapshot.Source.ScopeFrom, CultureInfo.InvariantCulture);
        var projected = ProjectIntakeProcesses(snapshot.Operations, quantity);
        var rows = await _db.WorkOrderProcesses.AsNoTracking().Where(p => !p.IsDeleted && p.WorkOrderNo == header.WorkOrderNo)
            .ToArrayAsync(ct);
        if (rows.Length != projected.Count || header.ProductionQty != quantity) throw IntakeMissing();
        // 技术快照固定需求，当前资源原件只决定候选的约束与当前性，不授予分配或开工资格。
        var keys = snapshot.Operations.SelectMany(x => x.Operation.Resources)
            .Select(r => (r.Kind, r.Id)).Distinct().OrderBy(r => r.Id).ThenBy(r => r.Kind, StringComparer.Ordinal).ToArray();
        var resources = new Dictionary<(string Kind, Guid Id), ResourceGateSubjectV1>();
        if (keys.Length != 0)
        {
            var gate = new ResourceGateStoreV1(_db);
            await gate.Fence(ct);
            await ResourceGateLocksV1.Roots(_db, keys, ct);
            foreach (var key in keys)
                resources.Add(key, await gate.Read(access, key.Kind, key.Id, ct));
        }
        var operations = new List<WorkOrderScheduleOperationV1>();
        for (int i = 0; i < projected.Count; i++)
        {
            var member = snapshot.Operations[i];
            var step = member.Operation;
            var proof = projected[i];
            var process = rows.SingleOrDefault(p => p.ProcessCd == proof.ProcessCd && p.TaskCd == proof.TaskCd);
            if (process == null || process.CreateDate != header.CreateDate || process.Creator != header.Creator ||
                process.ProcessName != proof.ProcessName || process.SortOrder != proof.SortOrder || process.PlanQty != proof.PlanQty ||
                member.Routing.Owner != EngineeringRoutingValuesV1.Owner || member.Routing != member.FrozenUse.Routing || member.FrozenUse.OccurrenceId != step.OccurrenceId ||
                step.OccurrenceId == Guid.Empty || step.DependsOn.Any(id => !snapshot.Operations.Any(o => o.Operation.OccurrenceId == id)))
                throw IntakeMissing();
            var state = process.ProcessStatus switch
            {
                1 => "STARTED", 2 => "COMPLETED", 3 => "SUSPENDED", 9 => "CANCELLED", _ => "UNKNOWN"
            };
            if (header.Status == WorkOrderStatus.Cancelled) state = "CANCELLED";
            else if (header.Status == WorkOrderStatus.Completed) state = "COMPLETED";
            else if (header.Status == WorkOrderStatus.Inspected) state = "LEGACY_INSPECTED";
            else if (state == "UNKNOWN" && (process.ActualStartTime != null || process.ActualEndTime != null ||
                     process.GoodQty != 0 || process.DefectQty != 0)) state = "REASSESS";
            var subjects = step.Resources.Select(r => resources[(r.Kind, r.Id)]).ToArray();
            var changed = step.Resources.Any(r => resources[(r.Kind, r.Id)].Resource.Reference != r ||
                !resources[(r.Kind, r.Id)].Resource.SourceEnabled) ||
                (step.ResourceCapabilities ?? []).Any(pin => !resources.TryGetValue((pin.Kind, pin.Id), out var value) ||
                    value.Capability?.Reference != pin);
            var windows = subjects.Select(subject => new WorkOrderResourceWindowV1(subject.Resource.Reference,
                subject.Effect?.Site == snapshot.Source.Site ? subject.Effect.Segments.Where(s => s.Lifecycle == "ACTIVE")
                    .Select(s => new WorkOrderActiveIntervalV1(s.ValidFrom, s.ValidTo)).ToArray() : null)).ToArray();
            // 无工厂时区的计划仍按现场原值披露。旧状态只锁定位置，不作为报工时间或产量的证据。
            operations.Add(new(step.OccurrenceId, step.ProcessCode, step.Name, step.SemanticOrder, step.DependsOn,
                step.Resources, state, null, null,
                process.PlanStartTime == null && process.PlanEndTime == null ? "UNPLANNED" : "SITE_ZONE_UNKNOWN",
                "EXECUTION_UNKNOWN", process.PlanStartTime, process.PlanEndTime, null, null, null, null,
                ResourceChanged: changed, ResourceCutDigest: SchedulingValuesV1.Digest(subjects.Select(x => new
                {
                    x.Resource.Reference, x.Resource.SourceEnabled, Capability = x.Capability?.Reference,
                    Assignment = x.Assignment?.Reference, x.Effect
                })), ResourceWindows: windows));
        }
        var site = snapshot.Source.Site;
        return new(rootId, receipt.WorkOrderNo, exact, new(site.Owner, site.Id, site.Version, site.Digest),
            Text(quantity), snapshot.Source.Unit, header.Priority switch { >= 3 => "EXPEDITE", 2 => "URGENT", _ => "NORMAL" },
            header.DeliveryDate, operations.ToArray(), RootStartLocal: header.PlanStartDate, RootEndLocal: header.PlanEndDate);

        static string Text(decimal value) => value.ToString("0.########", CultureInfo.InvariantCulture);
    }

    // ReadCommitted 排除本事务顶层写入。沿用 FxPublicationStoreV1 的 xmin 纪元还原，另排除未提交的保存点子事务。
    internal Task<bool> SchedulingOriginalsCommitted(Guid root, Guid snapshot, CancellationToken ct) =>
        _db.Database.SqlQuery<bool>($"""
            SELECT count(*)=2 AS "Value" FROM cp6_main_owner_v1.operations o
            CROSS JOIN (SELECT pg_catalog.pg_current_xact_id_if_assigned() AS id) writer
            CROSS JOIN LATERAL (SELECT mod(o.xmin::text::numeric - (writer.id::xid)::text::numeric + 4294967296, 4294967296) AS distance) delta
            CROSS JOIN LATERAL (SELECT (writer.id::text::numeric + delta.distance)::text::xid8 AS id) version
            WHERE o.tenant_id={_db.CurrentTenantId}
              AND ((o.owner={IntakeJournal} AND o.operation_id={root}) OR (o.owner={SnapshotJournal} AND o.operation_id={snapshot}))
              AND CASE WHEN writer.id IS NULL OR delta.distance >= 2147483648 OR o.xmin::text::numeric < 3 THEN true
                       WHEN version.id >= pg_catalog.pg_snapshot_xmax(pg_catalog.pg_current_snapshot()) THEN false
                       ELSE pg_catalog.pg_xact_status(version.id)='committed' END
            """).SingleAsync(ct);
}
