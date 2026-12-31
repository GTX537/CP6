using CP6.Core.Services.Plm;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;
using Journal = CP6.Core.Services.Integration.MainOwnerOperationJournalV1;
using DraftAccess = CP6.Core.Services.Erp.OrderWriteOwnerV1.DraftAccess;

namespace CP6.Core.Services.Erp;

public sealed partial class SalesOrderDraftOwnerV1
{
    private sealed record Origin(Guid Environment, Guid Quote, Guid Intent);
    private sealed record ProtectedOrder(QuoteDraftReceipt Sale, QuoteIssueStoreV1 Vault,
        QuoteAllocationStoreV1.ProtectedSale Allocation, Root Head, Snapshot Draft);
    private static OrderPriceCorrectionException Unproven() => new("ALLOCATION_RELEASE_UNPROVEN", 409);
    private static OrderPriceCorrectionException BindingDenied() => new("QUOTE_ORDER_BINDING_UNPROVEN", 409);

    private Task<bool> IsQuoteDraft(Guid id, CancellationToken ct) => db.Database.SqlQuery<bool>($"""
        SELECT EXISTS(SELECT FROM cp6_sales_order_draft_v1.roots WHERE tenant_id={Tenant}
          AND order_id={id} AND source_kind='QTN') AS "Value"
        """).SingleAsync(ct);

    // 同一订单的稳定来源只作定位，写入前须在原根和原槽下重新核实。
    private Task<Origin?> LocateQuote(Guid order, CancellationToken ct) =>
        db.Database.SqlQuery<Origin>($"""
            SELECT environment_id AS "Environment",quote_id AS "Quote",intent_id AS "Intent"
            FROM cp6_sales_order_draft_v1.quote_sources WHERE tenant_id={Tenant} AND order_id={order}
            """).SingleOrDefaultAsync(ct);

    private async Task<ProtectedOrder> ProtectOrder(DraftAccess access, Guid id, Origin origin,
        string? expected, bool consume, CancellationToken ct)
    {
        OrderSourceFacts.RequireTransaction(db);
        if (quoteProtection == null || !access.OwnsWrite(db)) throw Unavailable();
        var number = await access.LocateOrder(id, ct);
        await access.RequireWrite(consume ? "edit" : "del", number, ct);
        await EngineeringQuoteStoreV1.RequireCommitted(db, ct);
        var vault = new QuoteIssueStoreV1(db, origin.Environment, "REAL", quoteProtection);
        var store = new QuoteAllocationStoreV1(db, origin.Environment, "REAL", quoteProtection);
        await new FormalQuoteStoreV1(db, origin.Environment, "REAL", quoteProtection).Hold("root", origin.Quote, ct);
        var sale = await LoadQuote(id, null, ct, vault) ?? throw Unavailable();
        var s = sale.Source.Subject;
        if (sale.Number != number || new Origin(s.Environment, s.QuoteId, s.IntentId) != origin) throw Unavailable();
        var allocation = await store.ProtectSale(sale, consume, ct);
        await HoldQuoteSlot(s.IntentId, false, ct);
        await access.LockQuoteOrder(db, id, number, ct);
        if (!consume) await HoldEffectFence(id, ct);
        var (_, head, _, _) = await RequireVisible(access, id, ct);
        var draft = await Editable(head, id, expected, ct);
        if (head.SourceKind != QuoteKind || head.EffectiveVersion != null || head.EditingVersion != head.HeadVersion ||
            !await HoldsSlot(s.IntentId, ct) || await Slot(s.IntentId, ct) != SlotState.Occupied ||
            !FrozenQuoteFields(QuoteContent(sale.Source), draft.Content)) throw Unproven();
        return new(sale, vault, allocation, head, draft);
    }

    private async Task HoldEffectFence(Guid id, CancellationToken ct)
    {
        // 与三类写者共享同一销售草稿头。等待结束后由下一条 READ COMMITTED 语句复读实际效果。
        if (!await db.Database.SqlQuery<bool>($"""
            SELECT NOT discarded AS "Value" FROM cp6_sales_order_draft_v1.roots
            WHERE tenant_id={Tenant} AND order_id={id} AND source_kind='QTN' FOR UPDATE
            """).SingleOrDefaultAsync(ct)) throw Unproven();
        // 缺迁移、禁用或少装任一触发器时拒绝释放，不能把未保护的空集当成无后续效果。
        if (!await db.Database.SqlQueryRaw<bool>("""
            SELECT count(*)=3 AS "Value" FROM pg_catalog.pg_trigger t
            JOIN (VALUES ('public."T_WorkOrder"'::regclass,21), ('public."T_OutboundOrder"'::regclass,21),
                         ('cp6_fin_credit_v1.booking_events'::regclass,5)) AS e(rel,kind)
              ON t.tgrelid=e.rel AND t.tgtype=e.kind
            WHERE t.tgname='guard_quote_effect' AND t.tgenabled IN ('O','A') AND t.tgqual IS NULL
              AND t.tgattr=''::int2vector AND t.tgfoid=to_regprocedure('cp6_sales_order_draft_v1.guard_quote_effect()')
            """).SingleAsync(ct)) throw Unproven();
    }

    // 只认连续的首版和已落账的保存。任何其他决定、未知结果、曾用版或引用都不能据此返量。
    private async Task RequireUnused(ProtectedOrder original, Guid? cancelling, CancellationToken ct)
    {
        var sale = original.Sale;
        var id = sale.OrderId;
        var number = sale.Number;
        var last = original.Head.HeadVersion;
        if (!await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM public."T_Order" t WHERE t."TenantId"={Tenant} AND t."Id"={id}
                AND t."WebOrderNo"={number} AND t."OrderStatus"='DRAFT' AND t."CancelledAt" IS NULL AND NOT t."IsDeleted")
              AND NOT EXISTS(SELECT FROM public."T_OrderDetail" WHERE "TenantId"={Tenant} AND "WebOrderNo"={number})
              AND NOT EXISTS(SELECT FROM public."T_WorkOrder" WHERE "TenantId"={Tenant} AND "WebOrderNo"={number})
              AND NOT EXISTS(SELECT FROM public."T_OutboundOrder" WHERE "TenantId"={Tenant} AND "WebOrderNo"={number})
              AND NOT EXISTS(SELECT FROM cp6_sales_order_draft_v1.schedule_references WHERE tenant_id={Tenant} AND order_id={id})
              AND NOT EXISTS(SELECT FROM cp6_sales_order_draft_v1.import_previews WHERE tenant_id={Tenant} AND order_id={id})
              AND NOT EXISTS(SELECT FROM cp6_sales_order_source_v1.legacy_originals WHERE tenant_id={Tenant} AND order_id={id})
              AND NOT EXISTS(SELECT FROM cp6_sales_order_source_v1.confirmed_scopes WHERE tenant_id={Tenant} AND order_id={id})
              AND NOT EXISTS(SELECT FROM cp6_sales_order_source_v1.operations WHERE tenant_id={Tenant} AND order_id={id})
              AND NOT EXISTS(SELECT FROM cp6_planning_demand_source_v1.lineages WHERE tenant_id={Tenant} AND order_id={id})
              AND NOT EXISTS(SELECT FROM cp6_fin_credit_v1.booking_events WHERE tenant_id={Tenant} AND order_id={id})
              AND (SELECT count(*) FROM cp6_sales_order_draft_v1.revisions WHERE tenant_id={Tenant} AND order_id={id})
                ={last + (cancelling.HasValue ? 1 : 0)}
              AND (SELECT count(*) FROM cp6_main_owner_v1.operations o WHERE o.tenant_id={Tenant}
                AND o.owner IN ({Owner},'Main.Sales') AND {id}=ANY(o.object_ids))={last + (cancelling.HasValue ? 1 : 0)}
              AND NOT EXISTS(
                SELECT FROM cp6_main_owner_v1.operations o WHERE o.tenant_id={Tenant}
                  AND o.owner IN ({Owner},'Main.Sales') AND {id}=ANY(o.object_ids)
                  AND NOT (o.owner={Owner} AND (o.operation_id={sale.CommandId}
                    OR o.operation_id IS NOT DISTINCT FROM {cancelling}::uuid
                    OR (o.contract={Contract} AND o.state='COMMITTED' AND o.object_ids=ARRAY[{id}]
                      AND coalesce(o.audit_json->>'operation','')={SaveOperation}))))
              AS "Value"
            """).SingleAsync(ct)) throw Unproven();

        var revisions = await db.Database.SqlQuery<EditProof>($"""
            SELECT v.version_no AS "Version", v.snapshot AS "Snapshot",o.input_bytes AS "Input",o.result_bytes AS "Result",
                   o.operation_id AS "Operation",o.input_sha256 AS "InputHash"
            FROM cp6_sales_order_draft_v1.revisions v
            JOIN cp6_main_owner_v1.operations o ON o.tenant_id=v.tenant_id AND o.owner={Owner}
              AND o.contract={Contract} AND o.state='COMMITTED' AND o.object_ids=ARRAY[v.order_id] AND v.actor_id=o.actor_id
              AND o.audit_json=jsonb_build_object('operation',{SaveOperation}::text,'id',v.order_id,'revision',v.version_no)
            WHERE v.tenant_id={Tenant} AND v.order_id={id} AND v.version_no BETWEEN 2 AND {last}
            ORDER BY v.version_no
            """).ToArrayAsync(ct);
        if (revisions.LongLength != last - 1) throw Unproven();
        var first = QuoteContent(sale.Source);
        long version = 1;
        foreach (var row in revisions)
        {
            var snapshot = Decode<Snapshot>(row.Snapshot) ?? throw Unproven();
            var command = Decode<SalesDraftReceiptV1>(row.Result) ?? throw Unproven();
            var saved = Decode<SavedEdit>(row.Input) ?? throw Unproven();
            if (row.Version != ++version || command.Locator.Operation != SaveOperation ||
                command.TargetId != id || command.TargetVersion != Version(version) ||
                command.ReceiptId != row.Operation || StorageKey(command.Locator) != row.Operation ||
                command.Outcome != "COMMITTED" || !command.CanOpen || saved.id != id ||
                saved.expected != Etag(id, version - 1) || saved.locator != command.Locator ||
                saved.input.EditingVersion != Version(version - 1) || Journal.Digest(row.Input) != row.InputHash ||
                snapshot.Content.EditingVersion != Version(version) || snapshot.Imports.Length != 0 ||
                !FrozenQuoteFields(first, saved.input) || !FrozenQuoteFields(first, snapshot.Content)) throw Unproven();
        }
    }

    private sealed record EditProof(long Version, byte[] Snapshot, byte[] Input, byte[] Result, Guid Operation, string InputHash);
    private sealed record SavedEdit(SalesDraftLocatorV1 locator, Guid id, string expected, SalesDraftSaveV1 input);

    private async Task<SalesDraftReceiptV1> DiscardQuote(DraftAccess access, Guid id, Origin origin,
        SalesDraftLocatorV1 locator, string? expected, SalesDraftReasonV1 input, byte[] bytes, CancellationToken ct)
    {
        RequireKey(input.Reason, 1000);
        var original = await ProtectOrder(access, id, origin, expected, false, ct);
        await RequireUnused(original, null, ct);
        var next = checked(original.Head.HeadVersion + 1);
        var key = StorageKey(locator);
        var command = new SalesDraftReceiptV1(locator, key, "COMMITTED", "ENTITY_APPLY", id, Version(next),
            clock.GetUtcNow().UtcDateTime, false, false, false, null);
        await InsertRevision(id, next, access.Actor, original.Draft, ct);
        await AdvanceHead(id, original.Head.HeadVersion, next, null, true, ct);
        await journal.Store(Owner, Contract, key, access.Actor, bytes, command, [id],
            new { operation = DiscardOperation, id, revision = next }, ct);
        var correction = QuoteOrderCorrectionEvidenceV1.Create(original.Sale, original.Allocation.Allocation, access.Actor,
            Guid.NewGuid(), Guid.NewGuid(), command, input.Reason, Journal.Encode(original.Draft));
        await new QuoteCorrectionStoreV1(db, original.Vault).Insert(correction, next, ct);
        await original.Allocation.Release(correction, access, ct);
        access.AtCommit(async last =>
        {
            var head = await LoadRoot(id, last);
            if (!head.Discarded || head.HeadVersion != next || head.EditingVersion != null || head.EffectiveVersion != null ||
                !await HoldsSlot(origin.Intent, last) || Digest(await LoadQuote(id, null, last, original.Vault)) != Digest(original.Sale))
                throw Unproven();
            await RequireUnused(original, key, last);
        });
        return command;
    }

    private async Task VerifyReleased(Guid id, Guid key, CancellationToken ct)
    {
        var origin = await LocateQuote(id, ct) ?? throw Unavailable();
        var store = new QuoteAllocationStoreV1(db, origin.Environment, "REAL", quoteProtection ?? throw Unavailable());
        var book = await store.ReadHistory(origin.Quote, ct);
        var release = book.Releases.SingleOrDefault(x => x.OrderId == id) ?? throw Unavailable();
        if (!await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_sales_order_draft_v1.quote_corrections
                WHERE tenant_id={Tenant} AND order_id={id} AND command_id={key} AND proof_id={release.ProofId}) AS "Value"
            """).SingleAsync(ct)) throw Unavailable();
    }
}
