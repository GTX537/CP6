using System.Data.Common;
using System.Text.Json;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Erp;

public sealed partial class SalesOrderDraftOwnerV1
{
    private sealed class Root
    {
        public long HeadVersion { get; init; }
        public long? EditingVersion { get; init; }
        public long? EffectiveVersion { get; init; }
        public bool Discarded { get; init; }
        public string SourceKind { get; init; } = "";
        public byte[] SourceInput { get; init; } = [];
        internal QuoteDraftReceipt? Quote { get; set; }
        internal SalesDraftCreateV1 Create => Decode<SalesDraftCreateV1>(SourceInput) ?? throw Unavailable();
    }

    private sealed record ImportOrigin(Guid OrderLineId, Guid ScheduleId, Guid PreviewId, string Digest, string RowKey);
    private sealed record Snapshot(SalesDraftSaveV1 Content, ImportOrigin[] Imports, SalesDraftConditionV1[] Missing);

    private static T? Decode<T>(byte[]? bytes) where T : class
    {
        if (bytes is null) return null;
        try
        {
            return JsonSerializer.Deserialize<T>(bytes);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static OrderPriceCorrectionException Unavailable() => new("ORDER_DRAFT_ORIGINAL_UNAVAILABLE", 503);

    private async Task<Root> LoadRoot(Guid order, CancellationToken ct) =>
        await db.Database.SqlQuery<Root>($"""
            SELECT head_version AS "HeadVersion",editing_version AS "EditingVersion",effective_version AS "EffectiveVersion",
                discarded AS "Discarded",source_kind AS "SourceKind",source_input AS "SourceInput"
            FROM cp6_sales_order_draft_v1.roots WHERE tenant_id={Tenant} AND order_id={order}
            """).SingleOrDefaultAsync(ct) ?? throw Missing();

    private Task<byte[]?> RevisionBytes(Guid order, long version, CancellationToken ct) =>
        db.Database.SqlQuery<byte[]>($"""
            SELECT snapshot AS "Value" FROM cp6_sales_order_draft_v1.revisions
            WHERE tenant_id={Tenant} AND order_id={order} AND version_no={version}
            """).SingleOrDefaultAsync(ct);

    private async Task<Snapshot?> FindSnapshot(Guid order, long version, CancellationToken ct)
    {
        var snapshot = Decode<Snapshot>(await RevisionBytes(order, version, ct));
        return snapshot is { Content: not null, Imports: not null, Missing: not null } ? snapshot : null;
    }

    // 已持久化的修订指针必须能指向完整原件。
    private async Task<Snapshot?> SnapshotAt(Guid order, long? version, CancellationToken ct) =>
        version is long revision ? await FindSnapshot(order, revision, ct) ?? throw Unavailable() : null;

    private static OrderPriceCorrectionException Stale() => new("ORDER_DRAFT_VERSION_STALE", 412);

    private async Task<Snapshot> Editable(Root root, Guid id, string? expected, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(expected)) throw new OrderPriceCorrectionException("ORDER_DRAFT_IF_MATCH_REQUIRED", 428);
        if (expected != Etag(id, root.HeadVersion)) throw Stale();
        return await SnapshotAt(id, root.EditingVersion ?? root.EffectiveVersion, ct)
            ?? throw Invalid("ORDER_DRAFT_EDITING_VERSION_REQUIRED");
    }

    private Task<int> InsertRevision(Guid id, long version, Guid actor, Snapshot draft, CancellationToken ct)
    {
        var bytes = MainOwnerOperationJournalV1.Encode(draft);
        if (bytes.Length > 2 * 1024 * 1024) throw Invalid();
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_sales_order_draft_v1.revisions (tenant_id,order_id,version_no,actor_id,snapshot)
            VALUES ({Tenant},{id},{version},{actor},{bytes})
            """, ct);
    }

    private async Task<long> SaveRevision(Root root, Guid id, Guid actor, Snapshot proposed, CancellationToken ct)
    {
        var next = checked(root.HeadVersion + 1);
        var content = proposed.Content with { EditingVersion = Version(next) };
        await InsertRevision(id, next, actor, proposed with { Content = content, Missing = MissingConditions(root.Create, content) }, ct);
        await AdvanceHead(id, root.HeadVersion, next, next, false, ct);
        return next;
    }

    private async Task AdvanceHead(Guid id, long expected, long next, long? edit, bool discard, CancellationToken ct)
    {
        var count = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_sales_order_draft_v1.roots SET head_version={next},editing_version={edit},discarded={discard}
            WHERE tenant_id={Tenant} AND order_id={id} AND head_version={expected} AND NOT discarded
            """, ct);
        if (count != 1) throw Stale();
    }

    private async Task ProtectRemoval(Guid id, Root root, SalesDraftSaveV1 previous, SalesDraftSaveV1 next, CancellationToken ct)
    {
        var remaining = next.Schedules.Select(row => row.ScheduleId!.Value).ToHashSet();
        var removed = previous.Schedules.Select(row => row.ScheduleId!.Value).Where(key => !remaining.Contains(key)).ToArray();
        if (removed.Length == 0) return;
        var effective = await SnapshotAt(id, root.EffectiveVersion, ct);
        var formal = await db.Database.SqlQuery<string>($"""
            SELECT schedule_id AS "Value" FROM cp6_sales_order_source_v1.confirmed_scopes
            WHERE tenant_id={Tenant} AND order_id={id}
            """).ToArrayAsync(ct);
        var referenced = await db.Database.SqlQuery<Guid>($"""
            SELECT schedule_id AS "Value" FROM cp6_sales_order_draft_v1.schedule_references
            WHERE tenant_id={Tenant} AND order_id={id} AND schedule_id=ANY({removed})
            """).AnyAsync(ct);
        if (referenced || effective?.Content.Schedules.Any(row => removed.Contains(row.ScheduleId!.Value)) == true
            || formal.Any(key => Guid.TryParse(key, out var value) && removed.Contains(value)))
            throw new OrderPriceCorrectionException("ORDER_DRAFT_SCHEDULE_IN_USE", 409);
    }

    // 下游 Owner 验证自己的原件后，在其外层事务内登记准确交期引用。
    // 当前草稿版本和成员在同一个原订单锁下核对，登记者不在这里提交。
    internal async Task EnlistScheduleReference(DbTransaction caller, Guid id, long version, Guid line, Guid schedule,
        string referenceOwner, string referenceKey, CancellationToken ct = default)
    {
        OrderSourceFacts.RequireTransaction(db, caller);
        RequireKey(referenceOwner);
        RequireKey(referenceKey);
        await OrderSourceFacts.LockNative(db, id, ct);
        var root = await LoadRoot(id, ct);
        if (root.Discarded) throw Missing();
        if (version != root.EditingVersion && version != root.EffectiveVersion)
        {
            if (version > root.HeadVersion || await FindSnapshot(id, version, ct) is null) throw Missing();
            throw Stale();
        }
        var snapshot = await SnapshotAt(id, version, ct);
        if (snapshot?.Content.Schedules.Any(row => row.OrderLineId == line && row.ScheduleId == schedule) != true)
            throw Missing();
        var count = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_sales_order_draft_v1.schedule_references
                (tenant_id,order_id,version_no,line_id,schedule_id,reference_owner,reference_id)
            VALUES ({Tenant},{id},{version},{line},{schedule},{referenceOwner},{referenceKey}) ON CONFLICT DO NOTHING
            """, ct);
        if (count == 0 && !await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_sales_order_draft_v1.schedule_references
                WHERE tenant_id={Tenant} AND order_id={id} AND version_no={version} AND line_id={line} AND schedule_id={schedule}
                  AND reference_owner={referenceOwner} AND reference_id={referenceKey}) AS "Value"
            """).SingleAsync(ct))
            throw new OrderPriceCorrectionException("ORDER_DRAFT_REFERENCE_KEY_REUSED", 409);
    }
}
