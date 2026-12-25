using System.Text.Json;
using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using static CP6.Core.Services.Wms.InboundReceiptContractV1;

namespace CP6.Core.Services.Wms;

internal sealed record InboundRequestRowV1(Guid Id, Guid EnvironmentId, Guid ActorId, Guid RequestKey,
    string SourceKind, Guid? GrOperationId, byte[] Input, string Digest);
internal sealed record InboundReceiptFactV1(string Stage, Guid FactId, byte[] Body)
{
    internal T Read<T>() => JsonSerializer.Deserialize<T>(Body, WireOptions) ?? throw Error("IN_ORIGINAL_INVALID", 503);
}

internal sealed class InboundReceiptStoreV1(CP6Context db)
{
    private Guid Tenant => db.CurrentTenantId;

    internal void RequireNative()
    {
        if (Tenant == Guid.Empty || db.Database.CurrentTransaction?.GetDbTransaction() is not NpgsqlTransaction transaction ||
            !ReferenceEquals(transaction.Connection, db.Database.GetDbConnection()) ||
            transaction.IsolationLevel is not (System.Data.IsolationLevel.ReadCommitted or System.Data.IsolationLevel.Serializable))
            throw Error("NATIVE_QUANTITY_UOW_REQUIRED", 503);
    }

    internal async Task<Guid> Environment(CancellationToken ct)
    {
        RequireNative();
        return await db.Database.SqlQueryRaw<Guid?>("""
            SELECT environment_id AS "Value" FROM cp6_scope_authorization_v1.environment WHERE singleton
            """).SingleOrDefaultAsync(ct) is { } environment && environment != Guid.Empty
            ? environment : throw Error("IN_ENVIRONMENT_UNPROVEN", 503);
    }

    private IQueryable<InboundRequestRowV1> Requests() => db.Database.SqlQuery<InboundRequestRowV1>($"""
        SELECT id AS "Id",environment_id AS "EnvironmentId",actor_id AS "ActorId",request_key AS "RequestKey",
               source_kind AS "SourceKind",gr_operation_id AS "GrOperationId",input AS "Input",digest AS "Digest"
        FROM cp6_inbound_receipt_v1.requests WHERE tenant_id={Tenant}
          AND writer_xid IS DISTINCT FROM pg_catalog.pg_current_xact_id_if_assigned()
        """);

    internal Task<InboundRequestRowV1?> ById(Guid id, CancellationToken ct) =>
        Requests().SingleOrDefaultAsync(row => row.Id == id, ct);

    internal Task<InboundRequestRowV1?> ByKey(Guid actor, Guid key, CancellationToken ct) =>
        Requests().SingleOrDefaultAsync(row => row.ActorId == actor && row.RequestKey == key && row.GrOperationId == null, ct);

    internal Task<InboundRequestRowV1?> ByPurchase(Guid operation, CancellationToken ct) =>
        Requests().SingleOrDefaultAsync(row => row.GrOperationId == operation, ct);

    internal Task<InboundRequestRowV1?> ByWork(Guid workId, string cut, CancellationToken ct)
    {
        var request = db.Database.SqlQuery<Guid>($"""
            SELECT request_id AS "Value" FROM cp6_inbound_receipt_v1.facts
            WHERE tenant_id={Tenant} AND stage='OWNER_CALL' AND fact_id={workId}
              AND writer_xid IS DISTINCT FROM pg_catalog.pg_current_xact_id_if_assigned()
              AND pg_catalog.pg_visible_in_snapshot(writer_xid,cast({cut} AS pg_snapshot))
            """);
        return Requests().SingleOrDefaultAsync(row => request.Contains(row.Id), ct);
    }

    internal async Task<bool> Insert(InboundRequestRowV1 row, CancellationToken ct)
    {
        RequireNative();
        return await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_inbound_receipt_v1.requests
            (tenant_id,id,environment_id,actor_id,request_key,source_kind,gr_operation_id,input,digest)
            VALUES ({Tenant},{row.Id},{row.EnvironmentId},{row.ActorId},{row.RequestKey},{row.SourceKind},{row.GrOperationId},{row.Input},{row.Digest})
            ON CONFLICT DO NOTHING
            """, ct) == 1;
    }

    internal Task<InboundReceiptFactV1[]> Committed(Guid request, string cut, CancellationToken ct) =>
        db.Database.SqlQuery<InboundReceiptFactV1>($"""
            SELECT stage AS "Stage",fact_id AS "FactId",body AS "Body" FROM cp6_inbound_receipt_v1.facts
            WHERE tenant_id={Tenant} AND request_id={request}
              AND writer_xid IS DISTINCT FROM pg_catalog.pg_current_xact_id_if_assigned()
              AND pg_catalog.pg_visible_in_snapshot(writer_xid,cast({cut} AS pg_snapshot))
            """).ToArrayAsync(ct);

    internal Task<string> Capture(CancellationToken ct)
    {
        RequireNative();
        return db.Database.SqlQueryRaw<string>("""SELECT pg_catalog.pg_current_snapshot()::text AS "Value" """).SingleAsync(ct);
    }

    internal async Task Append<T>(Guid request, string stage, Guid id, T value, CancellationToken ct)
    {
        RequireNative();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, WireOptions);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_inbound_receipt_v1.facts (tenant_id,request_id,stage,fact_id,body)
            VALUES ({Tenant},{request},{stage},{id},{bytes})
            """, ct);
    }

    internal Task<bool> HasStaged(Guid request, string stage, CancellationToken ct) =>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT FROM cp6_inbound_receipt_v1.facts WHERE tenant_id={Tenant} AND request_id={request}
              AND stage={stage} AND writer_xid=pg_catalog.pg_current_xact_id_if_assigned()) AS "Value"
            """).SingleAsync(ct);

    // 事务局部登记随最近保存点回滚，与 PostgreSQL 持有的行锁使用相同生命周期。
    private async Task Hold(string id, Func<Task> acquire, CancellationToken ct)
    {
        RequireNative();
        var setting = await db.Database.SqlQueryRaw<string>("""
            SELECT coalesce(nullif(pg_catalog.current_setting('cp6.inbound_receipt_locks_v1',true),''),'[]') AS "Value"
            """).SingleAsync(ct);
        var acquired = JsonSerializer.Deserialize<HashSet<string>>(setting)!;
        var key = Tenant.ToString("D") + "/" + id;
        if (acquired.Contains(key)) return;
        await acquire();
        acquired.Add(key);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT pg_catalog.set_config('cp6.inbound_receipt_locks_v1',{JsonSerializer.Serialize(acquired)},true)
            """, ct);
    }

    internal Task HoldRequest(Guid id, CancellationToken ct) => Hold("request/" + id.ToString("D"), () =>
        db.Database.ExecuteSqlInterpolatedAsync($"""SELECT cp6_inbound_receipt_v1.hold_request({Tenant},{id})""", ct), ct);

    internal async Task<bool> HasSources(string[] keys, CancellationToken ct)
    {
        RequireNative();
        var required = keys.Distinct(StringComparer.Ordinal).ToArray();
        return required.Length > 0 && await db.Database.SqlQuery<bool>($"""
            SELECT count(*) = {required.Length} AS "Value" FROM cp6_inbound_receipt_v1.source_roots
            WHERE tenant_id={Tenant} AND source_key=ANY({required})
            """).SingleAsync(ct);
    }

    internal async Task HoldSources(string[] keys, CancellationToken ct, bool existingOnly = false)
    {
        foreach (var key in keys.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            await Hold("source/" + key, async () =>
            {
                if (!existingOnly)
                    await db.Database.ExecuteSqlInterpolatedAsync($"""
                        INSERT INTO cp6_inbound_receipt_v1.source_roots (tenant_id,source_key)
                        VALUES ({Tenant},{key}) ON CONFLICT DO NOTHING
                        """, ct);
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    SELECT cp6_inbound_receipt_v1.hold_source({Tenant},{key})
                    """, ct);
            }, ct);
        }
    }

    internal async Task BindRange(InboundRequestRowV1 request, InboundSourceRangeV1 range, string cut, CancellationToken ct)
    {
        var key = SourceKey(request.EnvironmentId, request.SourceKind == "PURCHASE" ? "PURCHASE" : "OUTPUT", range);
        var start = Quantity(range.Range.From);
        var end = Quantity(range.Range.To);
        // 暂存行保留排他保护，只有已提交的正式关闭可释放给另一个原请求。
        var occupied = await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (
              SELECT FROM cp6_inbound_receipt_v1.source_ranges r
              WHERE r.tenant_id={Tenant} AND r.source_key={key} AND r.from_qty<{end} AND r.to_qty>{start}
              AND NOT EXISTS (
                SELECT FROM cp6_inbound_receipt_v1.facts f
                WHERE f.tenant_id=r.tenant_id AND f.request_id=r.request_id AND f.stage='TERMINAL'
                  AND f.writer_xid IS DISTINCT FROM pg_catalog.pg_current_xact_id_if_assigned()
                  AND pg_catalog.pg_visible_in_snapshot(f.writer_xid,cast({cut} AS pg_snapshot))
                  AND convert_from(f.body,'UTF8')::jsonb->>'status'='SEALED_NO_EFFECT')
            ) AS "Value"
            """).SingleAsync(ct);
        if (occupied) throw Error("IN_SOURCE_RANGE_OCCUPIED", 409);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_inbound_receipt_v1.source_ranges (tenant_id,request_id,line_key,source_key,from_qty,to_qty)
            VALUES ({Tenant},{request.Id},{range.LineKey},{key},{start},{end})
            """, ct);
    }
}
