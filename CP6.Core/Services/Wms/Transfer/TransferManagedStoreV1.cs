using System.Globalization;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using Store = CP6.Core.Services.Wms.Transfer.TransferRequestStoreV1;

namespace CP6.Core.Services.Wms.Transfer;

// 只追加受管版本。原生按行移库只读 heads，无法选到这里的阶段。
internal sealed class TransferManagedStoreV1(CP6Context db, TransferDeploymentV1 space)
{
    internal const string JournalOwner = "Main.Wms.TransferManaged.v1";
    internal const string JournalContract = "Main.Wms.TransferManaged.commands.v1";
    private Guid Sandbox => space.SandboxScopeId ?? Guid.Empty;
    private Guid Tenant => db.CurrentTenantId;

    internal async Task LockCommand(Guid operation, Guid actor, string? draft, CancellationToken ct,
        Guid[]? future = null)
    {
        // 签发一次取齐三个号。所有写者先按同一顺序锁命令，之后才可锁草稿、请求和预算。
        Guid[] numbers = [operation, .. future ?? []];
        if (numbers.Contains(Guid.Empty) || numbers.Distinct().Count() != numbers.Length)
            throw TransferEnvironmentStoreV1.Error("TRANSFER_OPERATION_RESERVED", 409);
        foreach (var number in numbers.Order())
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                SELECT pg_advisory_xact_lock(hashtextextended({$"TF/command/{Tenant:D}/{number:D}"},0))
                """, ct);
        // 等锁之后另起语句，读取刚提交的别名、普通命令和此前签发的未来号。
        if (future is { Length: > 0 } && (await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_main_owner_v1.operations
                WHERE tenant_id={Tenant} AND owner={JournalOwner} AND operation_id=ANY({future})) AS "Value"
            """).SingleAsync(ct) || await ReservedBy(future, ct) != null))
            throw TransferEnvironmentStoreV1.Error("TRANSFER_OPERATION_RESERVED", 409);
        if (draft != null)
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                SELECT pg_advisory_xact_lock(hashtextextended({$"TF/create/{Tenant:D}/{space.EnvironmentId:D}/{Sandbox:D}/{actor:D}/{draft}"},0))
                """, ct);
    }

    // 日志键跨环境共用。首签审计随受管版本原子追加，别名没有 Move，停止后也不回收旧号。
    internal Task<Guid?> ReservedBy(Guid[] numbers, CancellationToken ct)
    {
        var ids = numbers.Select(n => n.ToString("D")).ToArray();
        return db.Database.SqlQuery<Guid?>($"""
            SELECT object_ids[1] AS "Value" FROM cp6_main_owner_v1.operations
            WHERE tenant_id={Tenant} AND owner={JournalOwner} AND contract={JournalContract}
              AND audit_json->>'permission'='managed-issue'
              AND (audit_json->'Move'->>'PrepareOperationId'=ANY({ids})
                OR audit_json->'Move'->>'ExecuteOperationId'=ANY({ids}))
            LIMIT 1
            """).SingleOrDefaultAsync(ct);
    }

    internal Task<Guid?> Creation(Guid actor, string draft, CancellationToken ct) =>
        db.Database.SqlQuery<Guid?>($"""
            SELECT operation_id AS "Value" FROM cp6_transfer_request_v1.managed_versions
            WHERE tenant_id={Tenant} AND environment_id={space.EnvironmentId} AND sandbox_id={Sandbox}
              AND creator_id={actor} AND draft_key={draft} AND revision=1
              AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
            """).SingleOrDefaultAsync(ct);

    internal Task<string> WriterXid(CancellationToken ct) =>
        db.Database.SqlQueryRaw<string>("""SELECT pg_current_xact_id()::text AS "Value" """).SingleAsync(ct);

    // 保存点可能给日志行分配子事务 xmin。原结果和别名都必须指向另一个顶层事务已提交的准确修订。
    internal Task<bool> Committed(TransferManagedResultV1 result, CancellationToken ct) =>
        result.Outcome == "NO_CHANGE" ? db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_transfer_request_v1.managed_versions v
                JOIN cp6_main_owner_v1.operations j ON j.tenant_id=v.tenant_id AND j.owner={JournalOwner}
                  AND j.operation_id={result.OperationId} AND j.contract={JournalContract} AND j.state='COMMITTED'
                  AND j.result_bytes={MainOwnerOperationJournalV1.Encode(result)}
                  AND j.audit_json->>'permission'='edit' AND j.audit_json->>'Outcome'='NO_CHANGE'
                  AND j.audit_json->>'writerXid' IS NOT NULL
                  AND j.audit_json->>'writerXid' IS DISTINCT FROM pg_current_xact_id_if_assigned()::text
                WHERE v.tenant_id={Tenant} AND v.environment_id={space.EnvironmentId} AND v.sandbox_id={Sandbox}
                  AND v.id={result.Request.Id} AND v.revision={long.Parse(result.Request.Revision, CultureInfo.InvariantCulture)}
                  AND v.body={Store.Bytes(result.Request)} AND v.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()) AS "Value"
            """).SingleAsync(ct) :
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_transfer_request_v1.managed_versions
                WHERE tenant_id={Tenant} AND environment_id={space.EnvironmentId} AND sandbox_id={Sandbox}
                    AND id={result.Request.Id} AND operation_id={result.OperationId}
                    AND revision={long.Parse(result.Request.Revision, CultureInfo.InvariantCulture)}
                    AND body={Store.Bytes(result.Request)} AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()) AS "Value"
            """).SingleAsync(ct);

    internal async Task<TransferManagedViewV1> Current(Guid id, CancellationToken ct)
    {
        var bytes = await db.Database.SqlQuery<byte[]>($"""
            SELECT body AS "Value" FROM cp6_transfer_request_v1.managed_versions
            WHERE tenant_id={Tenant} AND environment_id={space.EnvironmentId} AND sandbox_id={Sandbox} AND id={id}
              AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
            ORDER BY revision DESC LIMIT 1
            """).SingleOrDefaultAsync(ct) ?? throw TransferEnvironmentStoreV1.Error("TRANSFER_NOT_FOUND", 404);
        return JsonSerializer.Deserialize<TransferManagedViewV1>(bytes, Store.Json)!;
    }

    internal async Task<TransferManagedPieceV1[]> Occupied(Guid request, Guid[] roots, CancellationToken ct)
    {
        // 各版保留全部行和根。先取每个请求最新版本，再判断停止或未明，不能把早期占用算第二遍。
        var rows = await db.Database.SqlQuery<byte[]>($"""
            SELECT current_request.body AS "Value" FROM (
                SELECT DISTINCT ON (id) state,body FROM cp6_transfer_request_v1.managed_versions
                WHERE tenant_id={Tenant} AND environment_id={space.EnvironmentId} AND sandbox_id={Sandbox}
                  AND id<>{request} AND roots && {roots} AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
                ORDER BY id,revision DESC
            ) AS current_request WHERE state IN ('APPROVED','STOPPING')
            """).ToArrayAsync(ct);
        return rows.SelectMany(b => JsonSerializer.Deserialize<TransferManagedViewV1>(b, Store.Json)!.Stages)
            .Where(s => Counts(s) && s.State != "COMPLETED").SelectMany(s => s.Lines).ToArray();
    }

    internal static bool Counts(TransferManagedStageV1 s) => s.State is "ALLOCATED" or "ISSUED" or "PREPARED" or "UNKNOWN" or "COMPLETED";

    internal Task<Guid[]> StockRoots(Guid[] roots, CancellationToken ct) =>
        db.Database.SqlQuery<Guid>($"""
            SELECT root_id AS "Value" FROM cp6_stock_posting_v1.root_identities
              WHERE tenant_id={Tenant} AND root_id=ANY({roots})
            """).ToArrayAsync(ct);

    // 下游只披露与当前过账事件精确对应的收件原件。收件不推进调拨版本，也不能证明已经应用。
    internal async Task<TransferPlanningReceiptV1[]?> PlanningReceived(TransferManagedViewV1 view, CancellationToken ct)
    {
        var posted = view.Stages.Where(s => s.State == "COMPLETED" && s.Move?.Receipt != null)
            .ToDictionary(s => Guid.Parse(s.Move!.Receipt!.Id));
        if (posted.Count == 0) return null;
        var events = await db.Database.SqlQuery<PlanningEvent>($"""
            SELECT o.event_id AS "Event",o.terminal_id AS "Terminal",j.result_bytes AS "Result"
            FROM cp6_stock_posting_v1.outbox o JOIN cp6_main_owner_v1.operations j
              ON j.tenant_id=o.tenant_id AND j.operation_id=o.event_id
            WHERE o.tenant_id={Tenant} AND o.owner='WMS-STOCK-01' AND o.terminal_id=ANY({posted.Keys.ToArray()})
              AND o.event_type='STOCK_QUANTITY_POSTED' AND j.owner='Main.Plan.Transfer.v1'
              AND j.contract='Main.Plan.Transfer.received.v1' AND j.state='COMMITTED'
              AND j.xmin IS DISTINCT FROM pg_current_xact_id_if_assigned()::xid
            ORDER BY o.event_id
            """).ToArrayAsync(ct);
        if (events.Length == 0) return null;
        return events.Select(e =>
        {
            var stage = posted[e.Terminal];
            var expected = new TransferPlanningReceiptV1(Tenant, space, view.Id, stage.Id, e.Event,
                stage.Move!.Receipt!, stage.Move.ReceiptDigest!, "RECEIVED");
            if (!MainOwnerOperationJournalV1.Encode(expected).AsSpan().SequenceEqual(e.Result))
                throw TransferEnvironmentStoreV1.Error("TRANSFER_RECEIPT_UNPROVEN");
            return expected;
        }).ToArray();
    }

    private sealed record PlanningEvent(Guid Event, Guid Terminal, byte[] Result);

    internal Task Append(TransferManagedResultV1 result, CancellationToken ct)
    {
        var v = result.Request;
        var roots = v.Lines.Select(l => l.Route.Origin.RootId).Distinct().ToArray();
        static decimal Number(string value) => decimal.Parse(value, CultureInfo.InvariantCulture);
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_transfer_request_v1.managed_versions
                (tenant_id,environment_id,sandbox_id,id,creator_id,draft_key,revision,operation_id,state,
                 roots,total,allocated,completed,unknown_qty,body)
            VALUES ({Tenant},{space.EnvironmentId},{Sandbox},{v.Id},{v.CreatorId},{v.DraftKey},
                {long.Parse(v.Revision, CultureInfo.InvariantCulture)},{result.OperationId},{v.State},{roots},
                {v.Lines.Sum(l => Number(l.Request.BaseQuantity))},{Number(v.Allocated)},{Number(v.Completed)},
                {Number(v.Unknown)},{Store.Bytes(v)})
            """, ct);
    }
}
