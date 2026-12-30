using System.Text.Json;
using System.Globalization;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Pur;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Core.Services.Wms.StockKernel;

public sealed record StockIqcReceiptV1(Guid TaskId, Guid MessageId, Guid DecisionId, Guid PartId, Guid RootId,
    string State, Guid? ApplicationId, string Sequence, string? CurrentQuantity, string? NoncurrentQuantity,
    string PhysicalDelta, string SemanticDigest, EngineeringSourceRefV1 DecisionRef,
    string? CurrentHold = null, string? NoncurrentHold = null);

internal sealed record StockIqcNoticeV1(IqcFrozenTaskV1 Task, IqcDecisionV1 Decision, IqcDeliveryV1 Delivery,
    StockIqcScaleV1 Scale)
{
    internal QualityEffectIdentityV1 Effect => new(StockIqcStoreV1.Consumer, Delivery.Key.ToString("D"), "QUALITY_APPLY",
        Task.Source, Task.Part.ToString("D"));

    internal StockInboxPositionV1 Position => new(IqcQualityNoticeV1.Owner, "QUALITY_APPLY", StockIqcStoreV1.Consumer,
        Decision.Stream, 1, Decision.Sequence);

    internal byte[] Intent => Encode(new { Task.Environment, Task.Id, Task.Receipt, Task.Part, Task.StockOperation,
        Task.StockRoot, Position, Delivery, Decision });

    internal static string Quantity(decimal amount) => amount.ToString("0.00000000", CultureInfo.InvariantCulture);

    internal StockIqcReceiptV1 Receipt(string state, Guid? application = null, decimal? current = null) =>
        new(Task.Id, Delivery.Key, Decision.Reference.Id, Task.Part, Task.StockRoot, state, application,
            Decision.Reference.Version, current.HasValue ? Quantity(current.Value) : null,
            current.HasValue ? Quantity(InboundReceiptContractV1.Quantity(Task.Quantity) - current.Value) : null,
            Quantity(0), Decision.SemanticDigest, Decision.Reference);

    internal StockIqcReceiptV1 Applied(StockIqcSliceV1[] slices)
    {
        // 移库和出库会切开整箱。先按实物汇总，再换算回执说明量，不要求库位边界能换回箱数。
        decimal? Measure(bool onHand, bool holdOnly = false)
        {
            var amount = slices.Where(s => s.PoolId.HasValue == onHand && (!holdOnly || s.Quality == "HOLD"))
                .Sum(s => InboundReceiptContractV1.Quantity(s.To) - InboundReceiptContractV1.Quantity(s.From));
            return GoodsReceiptReductionV1.Rescale(amount, Scale.Received, Scale.Purchased);
        }

        // 在库和非在库之和为精确的任务量，两者同时可表示或同时留空。保留量独立换算。
        string? Hold(bool onHand) => Measure(onHand, holdOnly: true) is { } value ? Quantity(value) : null;
        return Receipt(slices.Any(slice => slice.PoolId == null) ? "APPLIED_WITH_NONCURRENT_SUBJECTS" : "APPLIED",
            Delivery.Key, Measure(onHand: true)) with
        {
            CurrentHold = Hold(onHand: true),
            NoncurrentHold = Hold(onHand: false)
        };
    }

    internal StockPostingSourceCutV1 Address(CP6Context db, OperationsAccessV1 reader)
    {
        var original = new FulfilmentRefV1(StockIqcStoreV1.Inbox, Delivery.Key.ToString("D"), "1", Digest(Intent));
        var inbox = new StockInboxApplicationV1(Position, "QA-IQC-01/R5", JsonSerializer.Deserialize<JsonElement>(Delivery.Body),
            original, IqcQualityNoticeV1.Wire(Decision.SnapshotProofRef), null);
        var target = new ReturnStockScopeV1(Task.Part.ToString("D"), Decision.ScopeProof.DecisionFamilyRef,
            IqcEvidenceV1.Digest(new { Task.Receipt, Task.StockRoot, Task.Context.Mapping }));
        var authority = new StockContinuationAuthorityV1(
            new(db.CurrentTenantId, reader.ActorId, Task.Environment, "REAL", db.Database.CurrentTransaction!), target, null, inbox);
        return StockQuantityContinuationV1.Bind(db, reader, authority, original) with { RootIds = [Task.StockRoot] };
    }
}

internal sealed record StockIqcSliceV1(string From, string To, string Quality, Guid? PoolId);
internal sealed record StockIqcResultV1(StockIqcReceiptV1 Receipt, Guid Actor, Guid Environment,
    EngineeringSourceRefV1 Decision, string InputDigest, StockIqcSliceV1[] Slices)
{
    internal QualityRangeV1[] AcceptedOnHand() => Slices.Where(s => s is { PoolId: not null, Quality: "ACCEPTED" })
        .Select(s => new QualityRangeV1(s.From, s.To)).ToArray();
}

internal sealed class StockIqcStoreV1(CP6Context db, Guid environment)
{
    internal const string Consumer = "WMS-STOCK-01/IQC";
    internal const string Inbox = "WMS-STOCK-01/IQC/INBOX";
    private static OrderPriceCorrectionException Invalid() => new("STOCK_QUALITY_ORIGINAL_UNPROVEN", 503);
    private sealed record Row(byte[] Body, string Digest);

    internal async Task<StockIqcNoticeV1?> Notice(Guid taskId, Guid key, CancellationToken ct)
    {
        var tasks = new IqcInspectionStoreV1(db, environment);
        var dispositions = new IqcDispositionStoreV1(db, environment);
        if (await tasks.TaskAsync(taskId, ct) is not { } frozen ||
            await dispositions.Delivery(taskId, key, ct) is not { Leg: "STOCK" } delivery) return null;
        var task = IqcInspectionStoreV1.Decode<IqcFrozenTaskV1>(frozen);
        var history = await dispositions.Read(task.Id, ct);
        var entry = history.Find(delivery.DecisionId) ?? throw Invalid();
        if (task.Environment != environment || task.Id != taskId) throw Invalid();
        IqcQualityNoticeV1.RequireStockOriginal(db.CurrentTenantId, task, entry, delivery);
        var cut = await StockCommittedCutV1.Capture(db, ct);
        return new(task, entry.Decision!, delivery, await GoodsReceiptProviderV1.StockScale(db, task, cut.For(db), ct));
    }

    internal async Task Accept(OperationsAccessV1 reader, StockIqcNoticeV1 notice, CancellationToken ct)
    {
        if (!reader.OwnsContext(db) || notice.Task.Environment != environment) throw Invalid();
        var message = notice.Delivery.Key;
        var writer = await db.Database.SqlQueryRaw<string>("""SELECT pg_current_xact_id()::text AS "Value" """).SingleAsync(ct);
        var input = notice.Intent;
        var receipt = notice.Receipt("RECEIVED");
        var journal = new MainOwnerOperationJournalV1(db);
        await journal.Store(Inbox, Inbox, message, reader.ActorId, input, receipt,
            [notice.Task.Id, notice.Task.StockRoot, notice.Task.Part],
            new { writer, notice.Position, notice.Decision.SemanticDigest, notice.Delivery.Digest }, ct);
        reader.AtCommit(async token =>
        {
            var saved = await journal.Read(Inbox, message, token);
            if (saved == null || saved.Actor != reader.ActorId || !Matches(saved, input) ||
                !saved.Result.AsSpan().SequenceEqual(Encode(receipt)) ||
                !await db.Database.SqlQuery<bool>($"""
                    SELECT EXISTS(SELECT FROM cp6_main_owner_v1.operations WHERE tenant_id={db.CurrentTenantId}
                        AND owner={Inbox} AND operation_id={message} AND audit_json->>'writer'={writer}
                        AND pg_current_xact_id_if_assigned()::text={writer}) AS "Value"
                    """).SingleAsync(token)) throw Invalid();
        });
    }

    internal async Task<StockIqcNoticeV1?> Received(Guid key, CancellationToken ct, StockCommittedCutV1? cut = null)
    {
        var snapshot = cut?.For(db);
        if (!await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_main_owner_v1.operations
                WHERE tenant_id={db.CurrentTenantId} AND owner={Inbox} AND operation_id={key}
                  AND audit_json->>'writer' IS NOT NULL
                AND ({snapshot}::text IS NULL OR pg_visible_in_snapshot((audit_json->>'writer')::xid8,{snapshot}::pg_snapshot))
                  AND audit_json->>'writer' IS DISTINCT FROM pg_current_xact_id_if_assigned()::text) AS "Value"
            """).SingleAsync(ct)) return null;
        var saved = await new MainOwnerOperationJournalV1(db).ReadCommitted(Inbox, key, ct);
        if (saved == null) return null;
        if (saved.Contract != Inbox || saved.State != "COMMITTED" ||
            saved.Objects is not [var task, var root, var part] ||
            await Notice(task, key, ct) is not { } notice || root != notice.Task.StockRoot || part != notice.Task.Part ||
            !Matches(saved, notice.Intent) || !saved.Result.AsSpan().SequenceEqual(Encode(notice.Receipt("RECEIVED"))))
            throw Invalid();
        return notice;
    }

    internal async Task<Guid?> ReceivedTask(Guid root, StockCommittedCutV1 cut, CancellationToken ct)
    {
        var ids = await ReceivedTasks(root, cut, ct);
        // 旧普通使用入口没有多周期准入合同，保持拒绝。
        return ids.Length == 1 ? ids[0] : null;
    }

    internal async Task<Guid[]> ReceivedTasks(Guid root, StockCommittedCutV1 cut, CancellationToken ct)
    {
        var snapshot = cut.For(db);
        return await db.Database.SqlQuery<Guid>($"""
            SELECT DISTINCT j.object_ids[1] AS "Value" FROM cp6_main_owner_v1.operations j
            JOIN cp6_wms_iqc_v1.deliveries d ON d.tenant_id=j.tenant_id AND d.message_id=j.operation_id
                AND d.task_id=j.object_ids[1] AND d.leg='STOCK' AND d.environment_id={environment}
            WHERE j.tenant_id={db.CurrentTenantId} AND j.owner={Inbox} AND j.object_ids[2]={root}
                AND (j.audit_json->>'writer')::xid8 IS DISTINCT FROM pg_current_xact_id_if_assigned()
                AND pg_visible_in_snapshot((j.audit_json->>'writer')::xid8,{snapshot}::pg_snapshot)
                AND d.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
                AND pg_visible_in_snapshot(d.writer_xid,{snapshot}::pg_snapshot)
            """).ToArrayAsync(ct);
    }

    internal async Task<StockIqcResultV1?> Result(StockIqcNoticeV1 notice, StockCommittedCutV1? cut, CancellationToken ct)
    {
        var snapshot = cut?.For(db);
        var locator = StockQuantityContinuationV1.InboxLocator(notice.Position);
        var row = await db.Database.SqlQuery<Row>($"""
            SELECT o.payload AS "Body", e.result_digest AS "Digest"
            FROM cp6_stock_posting_v1.executions e
            JOIN cp6_stock_posting_v1.outbox o ON (o.tenant_id,o.owner,o.terminal_id)=(e.tenant_id,e.terminal_owner,e.terminal_id)
            WHERE e.tenant_id={db.CurrentTenantId} AND e.producer={locator.Producer} AND e.execution_key={locator.ExecutionKey}
              AND e.write_kind='SOURCE_APPLICATION' AND e.terminal_owner={Consumer} AND e.terminal_id={notice.Delivery.Key}
              AND o.event_type='STOCK_CONTINUATION_APPLIED' AND o.xmin=e.xmin
              AND ({snapshot}::text IS NULL OR (e.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
                AND pg_visible_in_snapshot(e.writer_xid,{snapshot}::pg_snapshot)))
            """).SingleOrDefaultAsync(ct);
        if (row == null) return null;
        var saved = JsonSerializer.Deserialize<StockIqcResultV1>(row.Body);
        if (saved?.Receipt == null || saved.Slices == null || saved.Actor == Guid.Empty ||
            Digest(row.Body) != row.Digest || saved.InputDigest != Digest(notice.Intent) ||
            saved.Environment != environment || saved.Decision != notice.Decision.Reference ||
            (saved.Receipt.State == "SUPERSEDED" ? saved.Receipt != notice.Receipt("SUPERSEDED") :
                saved.Slices.Length == 0 || saved.Receipt != notice.Applied(saved.Slices)))
            throw Invalid();
        if (saved.Receipt.ApplicationId != null)
        {
            var occupied = saved.Slices.Where(s => s.PoolId.HasValue).Select(s =>
                new StockAvailabilityProjectionV1.Located(s.PoolId!.Value, notice.Task.StockRoot,
                    InboundReceiptContractV1.Quantity(s.From), InboundReceiptContractV1.Quantity(s.To), 1, false)).ToArray();
            if (!Split(notice, occupied).SequenceEqual(saved.Slices)) throw Invalid();
        }
        return saved;
    }

    internal async Task<Guid[]> Pools(Guid root, StockCommittedCutV1 cut, CancellationToken ct)
    {
        var snapshot = cut.For(db);
        return await db.Database.SqlQuery<Guid>($"""
            SELECT DISTINCT w.pool_id AS "Value" FROM cp6_stock_posting_v1.pool_writes w
            JOIN cp6_stock_posting_v1.legs l USING(tenant_id,movement_id)
            JOIN cp6_stock_posting_v1.root_legs r USING(tenant_id,terminal_owner,terminal_id,line_key,ordinal)
            JOIN cp6_stock_posting_v1.executions e USING(tenant_id,terminal_owner,terminal_id)
            WHERE w.tenant_id={db.CurrentTenantId} AND r.root_id={root}
              AND e.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
              AND pg_visible_in_snapshot(e.writer_xid,{snapshot}::pg_snapshot)
            ORDER BY 1
            """).ToArrayAsync(ct);
    }

    // 只要本批有一处历史库存行不可读，整批隐藏。跟随已提交库存腿，不采信选段方列出的池集合。
    internal static async Task RequireReadableHistory(CP6Context db, OperationsAccessV1 reader, Guid[] roots,
        StockCommittedCutV1 cut, CancellationToken ct)
    {
        var rows = await db.Database.SqlQuery<HistoryPool>($"""
            SELECT DISTINCT r.root_id AS "Root",w.pool_id AS "Pool" FROM cp6_stock_posting_v1.pool_writes w
            JOIN cp6_stock_posting_v1.legs l USING(tenant_id,movement_id)
            JOIN cp6_stock_posting_v1.root_legs r USING(tenant_id,terminal_owner,terminal_id,line_key,ordinal)
            JOIN cp6_stock_posting_v1.executions e USING(tenant_id,terminal_owner,terminal_id)
            WHERE w.tenant_id={db.CurrentTenantId} AND r.root_id=ANY({roots})
              AND e.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
              AND pg_visible_in_snapshot(e.writer_xid,{cut.For(db)}::pg_snapshot)
            """).ToArrayAsync(ct);
        if (!roots.ToHashSet().SetEquals(rows.Select(r => r.Root))) throw StockBirthDisclosureV1.Hidden();
        await StockQuantityControlV1.RequireReadablePools(reader, rows.Select(r => r.Pool).Distinct().ToArray(), ct);
    }

    private sealed record HistoryPool(Guid Root, Guid Pool);

    internal async Task<StockIqcSliceV1[]> Partition(StockIqcNoticeV1 notice, StockCommittedCutV1 cut,
        OperationsAccessV1 reader, CancellationToken ct)
    {
        var root = notice.Task.StockRoot;
        var pools = await Pools(root, cut, ct);
        if (pools.Length == 0) throw Invalid();
        await StockQuantityControlV1.RequireReadablePools(reader, pools, ct);
        reader.AtCommit(token => StockQuantityControlV1.RequireReadablePools(reader, pools, token));
        var positions = await StockAvailabilityProjectionV1.Physical(db, pools[0], cut, ct);
        return Split(notice, positions.Where(position => position.Root == root).ToArray());
    }

    internal static StockIqcSliceV1[] Split(StockIqcNoticeV1 notice, StockAvailabilityProjectionV1.Located[] positions)
    {
        var local = QualityPolicyRules.Ranges(notice.Task.Context.LocalRanges);
        if (local[0].From < 0 || local[^1].To > notice.Scale.Purchased ||
            local.Sum(r => r.To - r.From) != InboundReceiptContractV1.Quantity(notice.Task.Quantity) ||
            !QualityEffectCoordinatesV1.Normalize(notice.Decision.Partition.Select(s => s.Range).ToArray())
                .SequenceEqual(QualityEffectCoordinatesV1.Normalize(notice.Task.Context.CanonicalRanges))) throw Invalid();
        var extent = notice.Scale.Received;
        var domain = local.Select(r => (From: notice.Scale.Stock(r.From), To: notice.Scale.Stock(r.To))).ToArray();
        var spans = notice.Scale.Partition(notice.Task, notice.Decision).Select(s =>
            (From: InboundReceiptContractV1.Quantity(s.From), To: InboundReceiptContractV1.Quantity(s.To), s.Quality));
        var occupied = positions.OrderBy(position => position.Start).ToArray();
        if (occupied.Where((item, index) => item.Root != notice.Task.StockRoot || item.Balance != 1 ||
            item.Start < 0 || item.End <= item.Start || item.End > extent ||
            index > 0 && occupied[index - 1].End > item.Start).Any()) throw Invalid();
        var result = new List<StockIqcSliceV1>();
        var interval = 0;
        var cursor = domain[0].From;
        var active = 0;
        foreach (var span in spans)
        {
            if (interval >= domain.Length || cursor != span.From || span.To <= cursor || span.To > domain[interval].To)
                throw Invalid();
            while (cursor < span.To)
            {
                while (active < occupied.Length && occupied[active].End <= cursor) active++;
                var location = active < occupied.Length ? occupied[active] : null;
                var current = location != null && location.Start <= cursor;
                var end = Math.Min(span.To, current ? location!.End : location?.Start ?? span.To);
                result.Add(new(RmaRangeSetV1.Text(cursor), RmaRangeSetV1.Text(end), span.Quality, current ? location!.Pool : null));
                cursor = end;
            }
            if (cursor == domain[interval].To && ++interval < domain.Length) cursor = domain[interval].From;
        }
        if (interval != domain.Length) throw Invalid();
        return result.ToArray();
    }
}
