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

    internal async Task LockCommand(Guid operation, Guid actor, string? draft, CancellationToken ct)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT pg_advisory_xact_lock(hashtextextended({$"TF/command/{Tenant:D}/{operation:D}"},0))
            """, ct);
        if (draft != null)
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                SELECT pg_advisory_xact_lock(hashtextextended({$"TF/create/{Tenant:D}/{space.EnvironmentId:D}/{Sandbox:D}/{actor:D}/{draft}"},0))
                """, ct);
    }

    internal Task<Guid?> Creation(Guid actor, string draft, CancellationToken ct) =>
        db.Database.SqlQuery<Guid?>($"""
            SELECT operation_id AS "Value" FROM cp6_transfer_request_v1.managed_versions
            WHERE tenant_id={Tenant} AND environment_id={space.EnvironmentId} AND sandbox_id={Sandbox}
              AND creator_id={actor} AND draft_key={draft} AND revision=1
              AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
            """).SingleOrDefaultAsync(ct);

    // 保存点可能给日志行分配子事务 xmin。原结果和别名都必须指向另一个顶层事务已提交的准确修订。
    internal Task<bool> Committed(TransferManagedResultV1 result, CancellationToken ct) =>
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
            .Where(Counts).SelectMany(s => s.Lines).ToArray();
    }

    internal static bool Counts(TransferManagedStageV1 s) => s.State is "ALLOCATED" or "UNKNOWN" or "COMPLETED";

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
