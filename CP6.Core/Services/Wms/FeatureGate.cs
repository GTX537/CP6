using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Entity.DomainModels.Wms;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.WmsControl;

namespace CP6.Core.Services.Wms;

internal sealed class FeatureGate(CP6Context db, Guid environment)
{
    internal static readonly string[] Writers = ["cp6_mobile_work_v3.entries", "public.\"T_LabelJob\"",
        "public.\"T_MobileTask\"", "public.\"T_MobileTaskReservation\"", "public.\"T_StockSerial\"",
        "public.\"T_StockSerialTransaction\"", "public.\"T_LogisticsUnit\"", "public.\"T_LpnContent\"", "public.\"T_LpnEvent\""];
    private sealed record GateRow(Guid Environment, Guid ChangeId, Guid Operation, Guid Head, string State,
        bool BlockMove, bool BlockSerial, byte[] Original);
    private static Task<GateRow?> Latest(CP6Context db, string warehouse, CancellationToken ct) =>
        db.Database.SqlQuery<GateRow>($"""
            SELECT environment_id AS "Environment",change_id AS "ChangeId",operation_id AS "Operation",
                head AS "Head",state AS "State",block_move AS "BlockMove",block_serial AS "BlockSerial",original AS "Original"
            FROM cp6_wms_ctrl_v3.gates WHERE tenant_id={db.CurrentTenantId} AND warehouse={warehouse}
            ORDER BY sequence DESC LIMIT 1
            """).SingleOrDefaultAsync(ct);

    internal static async Task<bool> Blocks(CP6Context db, string warehouse, bool movement, CancellationToken ct)
    {
        var row = await Latest(db, warehouse, ct);
        return row != null && (movement ? row.BlockMove : row.BlockSerial);
    }

    internal async Task<bool> Installed(CancellationToken ct)
    {
        if (db.Database.CurrentTransaction == null) throw Fenced();
        // 沿用 StockDirectMoveV1 的实际持锁核验。保存点回滚释放的锁必须重取。
        string[] sources = [.. Writers, "public.\"T_TaskCommandReceipt\""];
        var held = await db.Database.SqlQuery<bool>($"""
            SELECT NOT EXISTS(SELECT FROM unnest({sources}) AS w(name) WHERE NOT EXISTS(
                SELECT FROM pg_catalog.pg_locks l WHERE l.locktype='relation' AND l.pid=pg_backend_pid()
                  AND l.granted AND l.relation=to_regclass(w.name)
                  AND l.mode IN ('ShareLock','ShareRowExclusiveLock','ExclusiveLock','AccessExclusiveLock'))) AS "Value"
            """).SingleAsync(ct);
        if (!held)
            await db.Database.ExecuteSqlRawAsync("""
                LOCK TABLE cp6_mobile_work_v3.entries,public."T_LabelJob",public."T_TaskCommandReceipt",
                    public."T_MobileTask",public."T_MobileTaskReservation",public."T_StockSerial",public."T_StockSerialTransaction",
                    public."T_LogisticsUnit",public."T_LpnContent",public."T_LpnEvent" IN SHARE MODE
                """,ct);
        return await db.Database.SqlQuery<bool>($"""
            SELECT current_setting('track_counts')::boolean AND NOT EXISTS(
                SELECT FROM pg_catalog.pg_stat_xact_user_tables s JOIN unnest({sources}) AS w(name) ON s.relid=to_regclass(w.name)
                WHERE s.n_tup_ins<>0 OR s.n_tup_upd<>0 OR s.n_tup_del<>0)
              AND NOT EXISTS(SELECT FROM unnest({Writers}) AS w(name)
                WHERE NOT EXISTS(SELECT FROM pg_trigger AS t WHERE t.tgrelid=to_regclass(w.name)
                    AND t.tgname='control_admission' AND t.tgenabled IN ('O','A')
                    AND t.tgfoid='cp6_wms_ctrl_v3.admit()'::regprocedure
                    AND t.tgtype=CASE WHEN w.name='cp6_mobile_work_v3.entries' THEN 7 ELSE 23 END
                    AND t.tgqual IS NULL)) AND current_setting('session_replication_role')='origin' AS "Value"
            """).SingleAsync(ct);
    }

    private static ControlRef GateReference(GateRow row) =>
        new(Owner,row.Head.ToString("D"),"1",HashBytes(row.Original));

    private bool Prepared(FeatureChange change,GateRow? row) =>
        row?.Environment==environment && row.ChangeId==change.Id && row.State=="PREPARED" &&
        row.Operation==change.DrainKey?.OperationId && GateReference(row)==change.DrainRef &&
        row.BlockMove!=change.Request.Body.TargetValues.ProductionMoveEnabled &&
        row.BlockSerial!=change.Request.Body.TargetValues.SerialLpnEnabled;

    internal async Task<bool> IsPrepared(FeatureChange change,CancellationToken ct) =>
        Prepared(change,await Latest(db,change.Warehouse,ct));

    internal async Task<ControlRef> Install(FeatureChange change, Guid operation, string state, FeatureValues target,
        object proof, CancellationToken ct)
    {
        var current = await Latest(db,change.Warehouse,ct);
        if (current!=null && current.Environment!=environment ||
            (current?.State=="PREPARED" || change.DrainRef!=null || state=="RELEASED") && !Prepared(change,current))
            throw Conflict("NEWER_CONTROL_CONFLICT");
        var head = Guid.NewGuid();
        var original = Bytes(new { environment, db.CurrentTenantId, change.Id, change.Warehouse, operation, head, state,
            target, previous = current?.Head, change.Request.SnapshotRef, proof });
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_wms_ctrl_v3.gates(tenant_id,environment_id,warehouse,change_id,operation_id,head,state,block_move,block_serial,original)
            VALUES ({db.CurrentTenantId},{environment},{change.Warehouse},{change.Id},{operation},{head},{state},
                {!target.ProductionMoveEnabled},{!target.SerialLpnEnabled},{original})
            """, ct);
        return new(Owner,head.ToString("D"),"1",HashBytes(original));
    }

    internal async Task<DrainView> Inspect(FeatureChange change, CancellationToken ct)
    {
        if (!change.Closing) return new("NOT_REQUIRED","COMPLETE",null,[]);
        if (change.DrainRef == null) return new("NOT_PREPARED","UNKNOWN",null,null);
        var current = await Latest(db,change.Warehouse,ct);
        if (current?.Environment != environment || current.ChangeId != change.Id || !await Installed(ct))
            return new("UNKNOWN","UNKNOWN",change.DrainRef,null);
        if (current.State == "SUCCESSOR_CONTROL_BOUND" && change.Application == "APPLIED")
            return new(current.State,"COMPLETE",GateReference(current),[]);
        if (current.State=="RELEASED" && GateReference(current)==change.ReleaseRef)
            return new("RELEASED","COMPLETE",change.ReleaseRef,[]);
        if (!Prepared(change,current))
            return new("UNKNOWN","UNKNOWN",change.DrainRef,null);
        var intents = await Open(change, ct);
        return new("PREPARED","COMPLETE",change.DrainRef,intents);
    }

    internal async Task<bool> FinalCoverage(FeatureChange change, ControlRef successor, CancellationToken ct)
    {
        var row = await Latest(db,change.Warehouse,ct);
        return row?.Environment == environment && row.ChangeId == change.Id && row.State == "SUCCESSOR_CONTROL_BOUND"
            && GateReference(row) == successor && await Installed(ct)
            && (!change.Closing || (await Open(change,ct)).Length == 0);
    }

    private async Task<OpenIntent[]> Open(FeatureChange change, CancellationToken ct)
    {
        var warehouse = change.Warehouse;
        var move = !change.Request.Body.TargetValues.ProductionMoveEnabled;
        var serial = !change.Request.Body.TargetValues.SerialLpnEnabled;
        var open = new List<OpenIntent>();
        var rows = await new MobileWorkStoreV3(db).Heads().Where(x => x.Warehouse == warehouse &&
            (x.Kind == "MOVE" && move || x.Kind != "MOVE" && serial) && x.Status != "COMPLETED" && x.Status != "CANCELLED").ToListAsync(ct);
        foreach (var row in rows)
        {
            var state = row.Read();
            var frame = await new MainOwnerOperationJournalV1(db).ReadCommitted(MobileWorkProtocolV3.Owner,row.Operation,ct);
            if (frame?.Digest == null || frame.State != "COMMITTED" || state.Task.Id != row.TaskId ||
                state.Task.Revision != row.Revision || state.Task.Status != row.Status || state.Task.Source.WarehouseCd != warehouse)
                throw Fenced();
            open.Add(new(MobileWorkProtocolV3.Owner,(state.Intent?.OwnerCommandKey ?? row.Operation).ToString("D"),
                state.Intent?.Digest ?? frame.Digest, row.Status is "OUTCOME_UNKNOWN" or "RECOVERY_REQUIRED" or "COMPLETION_PENDING"
                    ? "UNKNOWN" : "ACCEPTED",row.TaskId.ToString("D")));
        }
        if (move)
        {
            var tasks = await db.MobileTasks.IgnoreQueryFilters().AsNoTracking().Where(x => x.TenantId == db.CurrentTenantId
                && (x.WarehouseCd == warehouse || x.WarehouseCd == null || x.WarehouseCd == "") && x.TaskType == "MOVE"
                && x.Status != MobileTaskStatus.Completed && x.Status != MobileTaskStatus.Cancelled).ToArrayAsync(ct);
            foreach (var task in tasks) open.Add(new("WMS-MOBILE", (task.CompletionOperationId ?? task.Id).ToString("D"),
                Hash(task), "UNKNOWN", task.MobileTaskNo));
            var reservations = await db.MobileTaskReservations.IgnoreQueryFilters().AsNoTracking().Where(x =>
                x.TenantId == db.CurrentTenantId && x.WarehouseCd == warehouse
                && (x.IsActive || x.ReservedQty != x.ReleasedQty+x.ConsumedQty)).ToArrayAsync(ct);
            foreach (var r in reservations) open.Add(new("WMS-RESERVATION",r.Id.ToString("D"),Hash(r),"UNKNOWN",r.TaskNo));
        }
        if (serial)
        {
            var jobs = await db.LabelJobs.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.TenantId == db.CurrentTenantId && x.WarehouseCd == warehouse).ToListAsync(ct);
            foreach (var job in jobs)
            {
                var receipts = await db.TaskCommandReceipts.AsNoTracking().Where(r => r.TaskNo == job.JobNo &&
                    (r.CommandName == "label-claim" || r.CommandName == "label-complete" || r.CommandName == "label-fail"))
                    .ToArrayAsync(ct);
                var claim = receipts.Where(r => r.CommandName == "label-claim").ToArray();
                var finish = receipts.Where(r => r.CommandName == "label-complete").ToArray();
                if (!job.IsDeleted && job.Status == LabelJobStatus.Completed && job.AttemptCount == 1 && job.CompletedAt != null
                    && receipts.Length == 2 && claim.Length == 1 && finish.Length == 1)
                {
                    var first = LabelReceiptV1.Read(claim[0].ResultJson,job.JobNo);
                    var last = LabelReceiptV1.Read(finish[0].ResultJson,job.JobNo);
                    if (first.Status == LabelJobStatus.Printing && last.Status == LabelJobStatus.Completed &&
                        new[] { first,last }.All(x => x.OperationId == job.OperationId && x.AttemptCount == 1
                            && x.RequestedDeviceId == job.RequestedDeviceId && x.WarehouseCd == warehouse
                            && x.TemplateName == job.TemplateName && x.PayloadJson == job.PayloadJson)) continue;
                }
                var key = claim.Length == 1 ? claim[0].OperationId : job.OperationId;
                if (!open.Any(x => x.OwnerCommandKey == key.ToString("D")))
                    open.Add(new("WMS-LABEL",key.ToString("D"),Hash(new { job.OperationId,job.WarehouseCd,job.PayloadJson,job.TemplateName }),
                        job.Status == LabelJobStatus.Pending ? "ACCEPTED" : "UNKNOWN",job.JobNo));
            }
        }
        return open.OrderBy(x => x.Owner,StringComparer.Ordinal).ThenBy(x => x.OwnerCommandKey,StringComparer.Ordinal).ToArray();
    }
}
