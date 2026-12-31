using CP6.Core.EFDbContext;
using CP6.Core.Services.Plm;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;
using Journal = CP6.Core.Services.Integration.MainOwnerOperationJournalV1;
using Sale = CP6.Core.Services.Erp.SalesOrderDraftOwnerV1.QuoteDraftReceipt;

namespace CP6.Core.Services.Erp;

// I11 只在 Sales 的真实取消事务内构造。原命令、原收据、整份分配和实际后继均参与签证。
internal sealed record OrderSuccessorV1(string Owner, Guid Id, string Version, string Digest, string Purpose);
internal sealed record OrderSourceCorrectionInput(Guid CorrectionKey, Guid AllocationId, long ExpectedAllocationRevision,
    string OriginalReceiptDigest, OrderSuccessorV1 OrderSuccessor, string Reason);
internal sealed record OrderAuthorityProofV1(string Owner, Guid Id, string Digest);
internal sealed record OrderSourceCorrectionProof(Guid AllocationId, string OriginalReceiptDigest, string OriginalOrderKey,
    OrderSuccessorV1 OrderSuccessor, string QuantityDisposition, bool EverCommercialConfirmed, bool RemainingUnknownEffects,
    bool NoDemandOrInventoryEffects, OrderAuthorityProofV1 AuthorityProof, string CurrentHeadWatermark);
internal sealed record ReleasedOrderAllocationV1(Guid AllocationId, Guid QuoteId, long VersionNo, string VersionDigest,
    Guid AcceptanceId, Guid OrderIntentId, string OrderKey, QuoteSalesLineV1[] Lines, string State, long Revision,
    string ReceiptDigest, OrderSuccessorV1 Correction);
internal sealed record OrderSourceCorrectionReceipt(Guid CorrectionKey, ReleasedOrderAllocationV1 Allocation,
    OrderSourceCorrectionProof Proof, DateTime CorrectedAt, string Digest);

internal sealed record QuoteOrderCorrectionEvidenceV1(Guid Tenant, Guid Environment, Guid Actor, Guid EntryId,
    OrderSourceCorrectionInput Input, OrderSourceCorrectionReceipt Receipt, QuoteReleaseHistoryV1 Release)
{
    internal static QuoteOrderCorrectionEvidenceV1 Create(Sale sale, QuoteAllocationV1 held, Guid actor, Guid entry,
        Guid proofId, SalesDraftReceiptV1 command, string reason, byte[] snapshot)
    {
        var s = sale.Source.Subject;
        var receipt = Digest(sale);
        var head = Digest(new { sale.OrderId, command.TargetVersion, actor, command.ReceiptId, reason,
            Snapshot = Journal.Digest(snapshot), Discarded = true });
        var successor = new OrderSuccessorV1("Main.Sales", sale.OrderId, command.TargetVersion, head, "QTN_SOURCE_CORRECTION");
        var input = new OrderSourceCorrectionInput(command.ReceiptId, held.AllocationId, held.Revision, receipt, successor, reason);
        var authority = new OrderAuthorityProofV1("Main.Sales", proofId,
            Digest(new { s.Tenant, s.Environment, actor, entry, input, command, held, sale.SourceDigest, sale.FactSnapshotDigest }));
        var orderKey = sale.OrderId.ToString("D");
        var proof = new OrderSourceCorrectionProof(held.AllocationId, receipt, orderKey, successor,
            "CANCELLED_BEFORE_COMMERCIAL_CONFIRM", false, false, true, authority, head);
        var allocation = new ReleasedOrderAllocationV1(held.AllocationId, s.QuoteId, s.VersionNo, s.SealDigest,
            sale.Source.Intent.DecisionId, s.IntentId, orderKey,
            sale.Source.Lines.Select(l => new QuoteSalesLineV1(l.OrderLineId, l.Allocation, l.Unit)).ToArray(),
            "OWNER_RELEASED", checked(held.Revision + 1), receipt, successor);
        var result = new OrderSourceCorrectionReceipt(input.CorrectionKey, allocation, proof, command.CompletedAt,
            Digest(new { input.CorrectionKey, allocation, proof, CorrectedAt = command.CompletedAt }));
        return new(s.Tenant, s.Environment, actor, entry, input, result, new(proofId, held.AllocationId, sale.OrderId,
            sale.ReceiptId, sale.SourceDigest, held.Digest, true, true, true, true, true));
    }
}

internal sealed class QuoteCorrectionStoreV1(CP6Context db, QuoteIssueStoreV1 vault)
{
    private Guid Tenant => db.CurrentTenantId;
    private static OrderPriceCorrectionException Broken() => Invalid("QUOTE_ALLOCATION_EVIDENCE_UNAVAILABLE", 503);
    private sealed record Row(byte[] Original, byte[] Sale, byte[] Snapshot, byte[] Input, byte[] Result,
        string ReceiptDigest, string CorrectionDigest, long Successor, Guid CommandId);
    private sealed record Request(SalesDraftLocatorV1 locator, Guid id, string expected, SalesDraftReasonV1 input);

    internal async Task Insert(QuoteOrderCorrectionEvidenceV1 item, long successor, CancellationToken ct)
    {
        var r = item.Release;
        var original = vault.Seal($"sales-correction/{r.ProofId:D}", item);
        var count = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_sales_order_draft_v1.quote_corrections
              (tenant_id,order_id,successor,actor_id,proof_id,allocation_id,quote_id,receipt_id,command_id,entry_id,
               receipt_digest,correction_digest,original)
            VALUES ({Tenant},{r.OrderId},{successor},{item.Actor},{r.ProofId},{r.AllocationId},{item.Receipt.Allocation.QuoteId},
              {r.ReceiptId},{item.Input.CorrectionKey},{item.EntryId},{item.Input.OriginalReceiptDigest},{item.Receipt.Digest},{original})
            """, ct);
        if (count != 1) throw Broken();
    }

    // 提交历史用独立语句的已提交快照判定，保存点释放不改变 recorded_xact 的可见性。
    // 最后核写只接纳调用方给出的本事务准确原件，不能拿临时证明参加历史重放。
    internal async Task Verify(Guid environment, Guid root, Guid entry, Guid actor, QuoteReleaseHistoryV1 release,
        QuoteAllocationV1 held, QuoteOrderClaimV1 claim, QuoteOrderPreviewV1 plan, QuoteOrderCorrectionEvidenceV1? staged, CancellationToken ct)
    {
        if (staged == null) await EngineeringQuoteStoreV1.RequireCommitted(db, ct);
        var own = staged != null;
        var row = await db.Database.SqlQuery<Row>($"""
            SELECT c.original AS "Original",q.original AS "Sale",v.snapshot AS "Snapshot",o.input_bytes AS "Input",
              o.result_bytes AS "Result",c.receipt_digest AS "ReceiptDigest",c.correction_digest AS "CorrectionDigest",
              c.successor AS "Successor",c.command_id AS "CommandId"
            FROM cp6_sales_order_draft_v1.quote_corrections c
            JOIN cp6_sales_order_draft_v1.quote_sources q USING(tenant_id,order_id)
            JOIN cp6_sales_order_draft_v1.roots r USING(tenant_id,order_id)
            JOIN cp6_sales_order_draft_v1.revisions v USING(tenant_id,order_id)
            JOIN cp6_sales_order_draft_v1.revisions p USING(tenant_id,order_id)
            JOIN cp6_main_owner_v1.operations o ON o.tenant_id=c.tenant_id AND o.operation_id=c.command_id
              AND o.owner={SalesOrderDraftOwnerV1.Owner} AND o.contract={SalesOrderDraftOwnerV1.Contract}
              AND o.state='COMMITTED' AND o.actor_id=c.actor_id AND o.object_ids=ARRAY[c.order_id]
              AND o.input_sha256=encode(sha256(o.input_bytes),'hex')
              AND o.audit_json=jsonb_build_object('operation','ORD_DRAFT_CANCEL','id',c.order_id,'revision',c.successor)
            JOIN cp6_main_owner_v1.operations first_op ON first_op.tenant_id=q.tenant_id AND first_op.operation_id=q.command_id
              AND first_op.owner={SalesOrderDraftOwnerV1.Owner} AND first_op.contract='ORD-QTN/1'
              AND first_op.state='COMMITTED' AND first_op.input_bytes=q.original
            WHERE c.tenant_id={Tenant} AND c.proof_id={release.ProofId} AND c.entry_id={entry} AND c.actor_id={actor}
              AND c.quote_id={root} AND c.order_id={claim.OrderId} AND c.receipt_id={claim.ReceiptId}
              AND c.allocation_id={held.AllocationId} AND q.environment_id={environment}
              AND (q.quote_id,q.allocation_id,q.receipt_id)=(c.quote_id,c.allocation_id,c.receipt_id)
              AND q.plan_id={claim.PlanId} AND q.source_digest={claim.SourceDigest} AND q.intent_id={plan.IntentId}
              AND r.source_kind='QTN' AND r.discarded AND r.head_version=c.successor AND r.effective_version IS NULL
              AND r.editing_version IS NULL AND r.original_operation=q.command_id AND r.source_intent_key=q.intent_id::text
              AND v.version_no=c.successor AND v.actor_id=c.actor_id AND p.version_no=c.successor-1 AND p.snapshot=v.snapshot
              AND CASE WHEN {own} THEN c.recorded_xact=pg_current_xact_id_if_assigned()
                       ELSE pg_visible_in_snapshot(c.recorded_xact,pg_current_snapshot())
                         AND c.recorded_xact IS DISTINCT FROM pg_current_xact_id_if_assigned() END
            """).SingleOrDefaultAsync(ct) ?? throw Broken();
        var item = vault.Open<QuoteOrderCorrectionEvidenceV1>($"sales-correction/{release.ProofId:D}", row.Original);
        var sale = vault.Open<Sale>($"sales-order/{claim.OrderId:D}", row.Sale);
        var request = System.Text.Json.JsonSerializer.Deserialize<Request>(row.Input) ?? throw Broken();
        var command = System.Text.Json.JsonSerializer.Deserialize<SalesDraftReceiptV1>(row.Result) ?? throw Broken();
        if (request is not { locator.Operation: SalesOrderDraftOwnerV1.DiscardOperation, input.Reason: not null } ||
            request.id != claim.OrderId || request.expected != SalesOrderDraftOwnerV1.Etag(request.id, row.Successor - 1) ||
            !Journal.Encode(request).SequenceEqual(row.Input) || !Journal.Encode(command).SequenceEqual(row.Result) ||
            command is not { Outcome: "COMMITTED", Scope: "ENTITY_APPLY", CanOpen: false, Replayed: false, NoEffectProven: false } ||
            command.Locator != request.locator || command.ReceiptId != row.CommandId ||
            command.ReceiptId != SalesOrderDraftOwnerV1.StorageKey(request.locator) ||
            command.TargetId != request.id || command.TargetVersion != row.Successor.ToString(System.Globalization.CultureInfo.InvariantCulture) ||
            sale.Claim != claim || Digest(sale.Source) != claim.SourceDigest || sale.Source.Subject != plan.Sales?.Subject ||
            Digest(sale.Source.Preview) != Digest(plan) || sale.FactSnapshotDigest != SalesOrderDraftOwnerV1.SnapshotDigest(sale.Source.AcceptanceFact) ||
            Digest(sale) != row.ReceiptDigest || item.Receipt.Digest != row.CorrectionDigest ||
            item.Environment != environment || item.Tenant != Tenant || item.Release != release ||
            staged != null && Digest(item) != Digest(staged) ||
            Digest(item) != Digest(QuoteOrderCorrectionEvidenceV1.Create(sale, held, actor, entry, release.ProofId, command,
                request.input.Reason, row.Snapshot))) throw Broken();
    }
}
