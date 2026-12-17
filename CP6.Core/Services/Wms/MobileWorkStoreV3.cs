using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.MobileWorkProtocolV3;

namespace CP6.Core.Services.Wms;

internal sealed record MobileWorkRowV3(Guid Operation, Guid TaskId, Guid Creator, string Warehouse, string FromCd,
    string ToCd, int Revision, string Status, string? AssignedTo, string Kind, string Root, Guid? JobId,
    string? Device, string? ScanNo, Guid? CopyId, Guid? Seals, byte[] Snapshot)
{
    internal MobileWorkStateV3 Read() => JsonSerializer.Deserialize<MobileWorkStateV3>(Snapshot) ?? throw Fenced();
}

internal sealed class MobileWorkStoreV3(CP6Context db)
{
    // writer_xid 使用顶层事务号，覆盖保存点释放后仍未提交的子事务。所有恢复和当前态读取共用此门。
    internal IQueryable<MobileWorkRowV3> Entries() => db.Database.SqlQuery<MobileWorkRowV3>($"""
        SELECT operation_id AS "Operation",task_id AS "TaskId",creator_id AS "Creator",
            warehouse_cd AS "Warehouse",from_cd AS "FromCd",to_cd AS "ToCd",revision AS "Revision",
            status AS "Status",assigned_to AS "AssignedTo",kind AS "Kind",source_root AS "Root",
            label_job_id AS "JobId",device_id AS "Device",scan_no AS "ScanNo",copy_id AS "CopyId",seals AS "Seals",snapshot AS "Snapshot"
        FROM cp6_mobile_work_v3.entries
        WHERE tenant_id={db.CurrentTenantId} AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
          AND pg_visible_in_snapshot(writer_xid,pg_current_snapshot())
        """);

    internal IQueryable<MobileWorkRowV3> Heads()
    {
        var rows = Entries();
        return rows.Where(row => !rows.Any(next => next.TaskId == row.TaskId && next.Revision > row.Revision));
    }

    internal async Task<(MobileWorkReceiptV3 Receipt, MainOwnerOperationJournalV1.Original Frame)> Original(
        MobileWorkRowV3 row, Guid actor, CancellationToken ct)
    {
        var frame = await new MainOwnerOperationJournalV1(db).Read(Owner, row.Operation, ct);
        if (frame == null || frame.Contract != Contract || frame.State != "COMMITTED"
            || frame.Objects.Length != 1 || frame.Objects[0] != row.TaskId) throw Fenced();
        if (frame.Actor != actor) throw Hidden();
        var result = JsonSerializer.Deserialize<MobileWorkReceiptV3>(frame.Result);
        if (result?.OperationId != row.Operation || result.Task.Id != row.TaskId || result.Task.Revision != row.Revision)
            throw Fenced();
        return (result, frame);
    }

    internal async Task Append(OperationsAccessV1 access, MobileWorkCommandV3 command, byte[] input,
        MobileWorkStateV3 state, MobileWorkReceiptV3 receipt, CancellationToken ct)
    {
        var task = state.Task;
        var source = task.Source;
        var scan = receipt.Outcome == "SCAN_ACCEPTED" ? command.Scan?.ClientScanNo : null;
        var copy = command.Action is "adopt-copy" or "replace-copy" ? command.Copy?.CopyId : null;
        await new MainOwnerOperationJournalV1(db).Store(Owner, Contract, command.OperationId, access.ActorId,
            input, receipt, [task.Id], new { command.Action, task.Revision, task.WorkIntentRoot, task.ExecutionVersion,
                receipt.Outcome, receipt.DispatchCount, receipt.OwnerCommandKey, access.ReadScopeVersion }, ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_mobile_work_v3.entries(tenant_id,operation_id,task_id,revision,creator_id,warehouse_cd,
                from_cd,to_cd,kind,source_root,label_job_id,execution_id,generation,device_id,scan_no,copy_id,seals,
                status,assigned_to,snapshot)
            VALUES ({db.CurrentTenantId},{command.OperationId},{task.Id},{task.Revision},{state.Creator},
                {source.WarehouseCd},{source.From},{source.To},{source.Kind},{task.WorkIntentRoot},{task.Print?.JobId},
                {task.ExecutionId},{task.ExecutionVersion},{command.DeviceId},{scan},{copy},{(command.Action == "seal-copy" ? command.Copy?.CopyId : command.Copy?.Replaces)},{task.Status},
                {task.AssignedTo},{MainOwnerOperationJournalV1.Encode(state)})
            """, ct);
    }
}
