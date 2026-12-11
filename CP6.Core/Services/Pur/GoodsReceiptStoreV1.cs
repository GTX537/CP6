using System.Runtime.CompilerServices;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.InboundReceiptContractV1;

namespace CP6.Core.Services.Pur;

internal sealed class GoodsReceiptStoreV1(CP6Context db)
{
    internal sealed record Original(Guid Id, byte[] Body, string Digest);
    internal sealed record DiscoveryRoot(Guid Id, Guid Po);
    internal sealed record Fact(string Kind, long Revision, byte[] Body);
    internal sealed record Command(Guid Root, string Kind, string Digest, byte[] Body);
    internal sealed record Occupied(Guid Receipt, Guid Arrival, string Line, Guid Schedule, Guid Portion,
        decimal From, decimal To, decimal PoQuantity, bool Staged);

    private Guid Tenant => db.CurrentTenantId;

    // 准入才引用 GR 的已提交函数，旧 PO／RFQ／PR 调用不需要 GR schema 权限。
    internal static FormattableString AdmissionQuery(FormattableString query, bool committedOnly, string committedPredicate,
        string suffix = "") => FormattableStringFactory.Create(query.Format +
            (committedOnly ? "\n AND " + committedPredicate : "") + suffix, query.GetArguments());

    internal Task<string> Capture(CancellationToken ct)
    {
        OrderSourceFacts.RequireTransaction(db);
        return db.Database.SqlQueryRaw<string>("""
            SELECT pg_catalog.pg_current_snapshot()::text AS "Value"
            """).SingleAsync(ct);
    }

    internal Task<Guid> Environment(CancellationToken ct) => db.Database.SqlQueryRaw<Guid>("""
        SELECT environment_id AS "Value" FROM cp6_scope_authorization_v1.environment WHERE singleton
        """).SingleOrDefaultAsync(ct);

    private IQueryable<Original> Arrivals(string cut) => db.Database.SqlQuery<Original>($"""
        SELECT id AS "Id", original AS "Body", digest AS "Digest" FROM cp6_pur_gr_v1.arrivals
        WHERE tenant_id={Tenant}
          AND writer_xid IS DISTINCT FROM pg_catalog.pg_current_xact_id_if_assigned()
          AND pg_catalog.pg_visible_in_snapshot(writer_xid,cast({cut} AS pg_snapshot))
        """);

    internal Task<Original?> Arrival(Guid id, string cut, CancellationToken ct) =>
        Arrivals(cut).SingleOrDefaultAsync(o => o.Id == id, ct);

    internal Task<Original?> Receipt(Guid id, string cut, CancellationToken ct) => db.Database.SqlQuery<Original>($"""
        SELECT id AS "Id", original AS "Body", digest AS "Digest" FROM cp6_pur_gr_v1.receipts
        WHERE tenant_id={Tenant} AND id={id}
          AND writer_xid IS DISTINCT FROM pg_catalog.pg_current_xact_id_if_assigned()
          AND pg_catalog.pg_visible_in_snapshot(writer_xid,cast({cut} AS pg_snapshot))
        """).SingleOrDefaultAsync(ct);

    internal IQueryable<DiscoveryRoot> PostedDiscoveryRoots(Guid environment, string cut) =>
        db.Database.SqlQuery<DiscoveryRoot>($"""
            SELECT r.id AS "Id",r.po_id AS "Po"
            FROM cp6_pur_gr_v1.receipts r JOIN cp6_pur_gr_v1.arrivals a ON a.tenant_id=r.tenant_id AND a.id=r.arrival_id
            WHERE r.tenant_id={Tenant} AND a.environment_id={environment}
              AND r.writer_xid IS DISTINCT FROM pg_catalog.pg_current_xact_id_if_assigned()
              AND a.writer_xid IS DISTINCT FROM pg_catalog.pg_current_xact_id_if_assigned()
              AND pg_catalog.pg_visible_in_snapshot(r.writer_xid,cast({cut} AS pg_snapshot))
              AND pg_catalog.pg_visible_in_snapshot(a.writer_xid,cast({cut} AS pg_snapshot))
              AND EXISTS(SELECT FROM cp6_pur_gr_v1.committed_facts({Tenant},r.id,cast({cut} AS pg_snapshot)) f WHERE f.kind='RECEIVED')
              AND NOT EXISTS(SELECT FROM cp6_pur_gr_v1.committed_facts({Tenant},r.id,cast({cut} AS pg_snapshot)) f WHERE f.kind='VOID')
            """);

    internal Task<Command?> OriginalCommand(Guid actor, Guid key, string cut, CancellationToken ct) => db.Database.SqlQuery<Command>($"""
        SELECT root_id AS "Root", kind AS "Kind", input_digest AS "Digest", original AS "Body"
        FROM cp6_pur_gr_v1.commands WHERE tenant_id={Tenant} AND actor_id={actor} AND id={key}
          AND writer_xid IS DISTINCT FROM pg_catalog.pg_current_xact_id_if_assigned()
          AND pg_catalog.pg_visible_in_snapshot(writer_xid,cast({cut} AS pg_snapshot))
        """).SingleOrDefaultAsync(ct);

    internal Task<Fact[]> Facts(Guid id, string cut, CancellationToken ct) => db.Database.SqlQuery<Fact>($"""
        SELECT kind AS "Kind", revision AS "Revision", original AS "Body"
        FROM cp6_pur_gr_v1.committed_facts({Tenant},{id},cast({cut} AS pg_snapshot))
        ORDER BY revision
        """).ToArrayAsync(ct);

    internal Task<Occupied[]> OccupiedRanges(Guid po, Guid arrival, string cut, CancellationToken ct) =>
        db.Database.SqlQuery<Occupied>($"""
            SELECT receipt_id AS "Receipt", arrival_id AS "Arrival", arrival_line AS "Line", schedule_id AS "Schedule",
              portion_id AS "Portion", from_qty AS "From", to_qty AS "To", po_qty AS "PoQuantity",
              writer_xid=pg_catalog.pg_current_xact_id_if_assigned() IS TRUE AS "Staged"
            FROM cp6_pur_gr_v1.slices
            WHERE tenant_id={Tenant} AND (po_id={po} OR arrival_id={arrival})
              AND (writer_xid=pg_catalog.pg_current_xact_id_if_assigned()
                   OR pg_catalog.pg_visible_in_snapshot(writer_xid,cast({cut} AS pg_snapshot)))
            """).ToArrayAsync(ct);

    internal Task<int> AddArrival(GoodsReceiptArrivalV1 arrival, Guid environment, CancellationToken ct)
    {
        var data = Serialize(arrival);
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_pur_gr_v1.arrivals (tenant_id,id,environment_id,po_id,producer,event_id,original,digest)
            VALUES ({Tenant},{arrival.Id},{environment},{arrival.PoId},{arrival.Producer},{arrival.EventId},{data},{Hash(arrival)})
            ON CONFLICT DO NOTHING
            """, ct);
    }

    internal async Task AddReceipt(GoodsReceiptFrozenV1 receipt, CancellationToken ct)
    {
        var data = Serialize(receipt);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_pur_gr_v1.receipts (tenant_id,id,arrival_id,po_id,revision_id,original,digest)
            VALUES ({Tenant},{receipt.Id},{receipt.ArrivalId},{receipt.PoId},{receipt.PoRevisionId},{data},{receipt.IntentHash})
            """, ct);
        foreach (var part in receipt.Parts)
        {
            var from = Quantity(part.ArrivalRange.From);
            var to = Quantity(part.ArrivalRange.To);
            var poQuantity = Quantity(part.Quantity);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_pur_gr_v1.slices
                (tenant_id,receipt_id,id,arrival_id,arrival_line,po_id,schedule_id,portion_id,from_qty,to_qty,po_qty)
                VALUES ({Tenant},{receipt.Id},{part.Id},{receipt.ArrivalId},{part.ArrivalLine},{receipt.PoId},
                    {part.ScheduleId},{part.PortionId},{from},{to},{poQuantity})
                """, ct);
        }
    }

    internal Task AddFact<T>(Guid root, string kind, long revision, T original, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_pur_gr_v1.facts (tenant_id,root_id,kind,revision,original)
            VALUES ({Tenant},{root},{kind},{revision},{Serialize(original)})
            """, ct);

    internal Task AddCommand(Guid actor, GoodsReceiptCommandV1 command, string digest, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_pur_gr_v1.commands (tenant_id,actor_id,id,root_id,kind,input_digest,original)
            VALUES ({Tenant},{actor},{command.RequestKey},{command.ResourceId},{command.Kind},{digest},{Serialize(command)})
            """, ct);

    internal Task HoldArrival(Guid id, CancellationToken ct) => Hold("arrival/" + id.ToString("D"),
        () => db.Database.ExecuteSqlInterpolatedAsync($"SELECT cp6_pur_gr_v1.hold_arrival({Tenant},{id})", ct), ct);

    internal Task HoldReceipt(Guid id, CancellationToken ct) => Hold("receipt/" + id.ToString("D"),
        () => db.Database.ExecuteSqlInterpolatedAsync($"SELECT cp6_pur_gr_v1.hold_receipt({Tenant},{id})", ct), ct);

    internal async Task Hold(string resource, Func<Task> acquire, CancellationToken ct)
    {
        OrderSourceFacts.RequireTransaction(db);
        var setting = await db.Database.SqlQueryRaw<string>("""
            SELECT coalesce(nullif(pg_catalog.current_setting('cp6.pur_gr_locks_v1',true),''),'[]') AS "Value"
            """).SingleAsync(ct);
        var keys = JsonSerializer.Deserialize<HashSet<string>>(setting)!;
        var key = $"{Tenant:D}/{resource}";
        if (keys.Contains(key)) return;
        await acquire();
        keys.Add(key);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT pg_catalog.set_config('cp6.pur_gr_locks_v1',{JsonSerializer.Serialize(keys)},true)
            """, ct);
    }

    internal static byte[] Serialize<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, WireOptions);
    internal static T Read<T>(byte[] bytes) => JsonSerializer.Deserialize<T>(bytes, WireOptions)
        ?? throw Error("GR_ORIGINAL_UNPROVEN", 503);
}
