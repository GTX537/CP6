using CP6.Core.EFDbContext;
using CP6.Core.Services.Plm;
using CP6.Entity.DomainModels.Erp;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;
using Admission = CP6.Core.Services.Erp.FormalQuoteOwnerV1.SalesAdmission;
using Journal = CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Core.Services.Erp;

public sealed partial class SalesOrderDraftOwnerV1
{
    private sealed record StoredQuote(Guid Environment, Guid Order, Guid Root, Guid Intent, Guid Plan,
        Guid Command, Guid Allocation, Guid Receipt, Guid Use, string SourceDigest, string FactDigest,
        int Count, byte[] Bytes);
    private sealed record StoredLine(Guid Original, Guid Line, string Digest);

    private static bool FrozenQuoteFields(SalesDraftSaveV1 basis, SalesDraftSaveV1 proposed) =>
        basis.SoldTo != null && basis.SoldTo == proposed.SoldTo && basis.Currency != null &&
        basis.Currency == proposed.Currency && basis.Lines.Length != 0 &&
        Digest(basis.Lines) == Digest(proposed.Lines);

    internal static SalesDraftSaveV1 ValidateQuoteEdit(SalesDraftSaveV1 input, SalesDraftSaveV1 previous)
    {
        if (!FrozenQuoteFields(previous, input)) throw Invalid("ORDER_DRAFT_SOURCE_LINE_IMMUTABLE");
        if (input.Schedules == null || input.Schedules.Length > MaxMembers || input.Schedules.Any(x => x == null))
            throw Invalid();
        var checkedFields = ValidateAndAssign(input with { Lines = [], Schedules = [] }, previous with { Lines = [] });
        var parents = previous.Lines.ToDictionary(l => l.OrderLineId!.Value);
        return checkedFields with { Lines = previous.Lines, Schedules = AssignSchedules(input, previous, parents, true) };
    }

    internal async Task<QuoteDraftReceipt?> ReadQuoteSource(CP6Context context, NpgsqlTransaction tx,
        Guid order, CancellationToken ct, OrderWriteOwnerV1.DraftAccess? access = null)
    {
        if (!ReferenceEquals(db, context) || !read.Owns(context) || !write.Owns(context)) throw AdmissionRequired();
        OrderSourceFacts.RequireTransaction(db, tx);
        if (await EngineeringQuoteStoreV1.CommittedCut(db, ct) == null) return null;
        if (access != null)
        {
            // 普通草稿读已在同一访问器中持有整单读门，不重复申请订单根。
            await access.ReadOrder(order, ct);
            return await LoadQuote(order, null, ct);
        }
        return await read.ParticipateOrderReadAsync<QuoteDraftReceipt?>(async (disclosure, token) =>
        {
            OrderReadOwnerV1.RequireFullFields(disclosure);
            var number = await disclosure.Headers.Where(x => x.Id == order).Select(x => x.WebOrderNo)
                .SingleOrDefaultAsync(token);
            if (number == null) return null;
            await read.RequireWholeOrderAsync(disclosure, number, false, token, order);
            return await LoadQuote(order, null, token);
        }, ct);
    }

    // 查回只披露不可变首版。现在的销售范围和全部行仍走普通订单读门，不为历史另取编辑锁。
    internal async Task<QuoteDraftReceipt> ReadQuoteHistory(CP6Context context, NpgsqlTransaction tx,
        QuoteIssueStoreV1 vault, QuoteSalesSubjectV1 subject, Guid order, Guid reader, CancellationToken ct)
    {
        if (!ReferenceEquals(db, context) || !read.Owns(context) || !write.Owns(context)) throw Missing();
        OrderSourceFacts.RequireTransaction(db, tx);
        await EngineeringQuoteStoreV1.RequireCommitted(db, ct);
        return await read.ParticipateOrderReadAsync(async (access, last) =>
        {
            OrderReadOwnerV1.RequireFullFields(access);
            if (access.SubjectId != reader || subject.Tenant != Tenant) throw Missing();
            var number = await access.Headers.Where(x => x.Id == order && x.OrderDepartment == subject.SalesOrganization)
                .Select(x => x.WebOrderNo).SingleOrDefaultAsync(last) ?? throw Missing();
            await read.RequireVisibleRowsAsync(access, number, false, order, last);
            var receipt = await LoadQuote(order, null, last, vault) ?? throw Unavailable();
            if (receipt.Source.Subject != subject || receipt.Number != number ||
                await Slot(subject.IntentId, last) != SlotState.Occupied) throw Unavailable();
            return receipt;
        }, ct);
    }

    private async Task<QuoteDraftReceipt?> LoadQuote(Guid order, Admission? checking, CancellationToken ct,
        QuoteIssueStoreV1? history = null)
    {
        var row = await db.Database.SqlQuery<StoredQuote>($"""
            SELECT environment_id AS "Environment", order_id AS "Order", quote_id AS "Root", intent_id AS "Intent",
              plan_id AS "Plan", command_id AS "Command", allocation_id AS "Allocation", receipt_id AS "Receipt",
              use_id AS "Use", source_digest AS "SourceDigest", fact_digest AS "FactDigest", line_count AS "Count",
              original AS "Bytes" FROM cp6_sales_order_draft_v1.quote_sources
            WHERE tenant_id={Tenant} AND order_id={order}
            """).SingleOrDefaultAsync(ct);
        if (row == null) return null;
        var vault = checking?.Vault ?? history ?? new QuoteIssueStoreV1(db, row.Environment, "REAL", quoteProtection ?? throw Unavailable());
        var r = vault.Open<QuoteDraftReceipt>($"sales-order/{order:D}", row.Bytes);
        var s = r.Source.Subject;
        var operation = checking == null ? await journal.ReadCommitted(Owner, row.Command, ct) : await journal.Read(Owner, row.Command, ct);
        if (operation is not { State: "COMMITTED", Contract: QuoteContract, Input: not null } ||
            operation.Actor != s.Actor || !operation.Objects.SequenceEqual(r.Objects) ||
            !Journal.Matches(operation, row.Bytes) || !operation.Result.SequenceEqual(Journal.Encode(Digest(r))) ||
            s.Tenant != Tenant || s.Environment != row.Environment || s.QuoteId != row.Root || s.IntentId != row.Intent ||
            r.OrderId != order || r.CommandId != row.Command || r.CommandId != QuoteCommand(row.Intent) ||
            r.Source.Preview.PlanId != row.Plan || r.AllocationId != row.Allocation || r.UseId != row.Use ||
            r.ReceiptId != row.Receipt || r.SourceDigest != row.SourceDigest || Digest(r.Source) != r.SourceDigest ||
            r.FactSnapshotDigest != row.FactDigest || SnapshotDigest(r.Source.AcceptanceFact) != r.FactSnapshotDigest ||
            r.Source.AcceptanceFact.EffectiveEvidence != r.Source.CustomerEvidence || r.Source.Lines.Length != row.Count)
            throw Unavailable();
        var lines = await db.Database.SqlQuery<StoredLine>($"""
            SELECT quote_line_id AS "Original", order_line_id AS "Line", line_digest AS "Digest"
            FROM cp6_sales_order_draft_v1.quote_lines WHERE tenant_id={Tenant} AND order_id={order}
            """).ToArrayAsync(ct);
        if (!lines.OrderBy(x => x.Original).SequenceEqual(r.Source.Lines
            .Select(l => new StoredLine(l.Allocation.LineId, l.OrderLineId, Digest(l))).OrderBy(x => x.Original)))
            throw Unavailable();
        var root = await LoadRoot(order, ct);
        var create = QuoteCreate(r.Source);
        var first = QuoteContent(r.Source);
        var expected = new Snapshot(first, [], MissingConditions(create, first));
        if (root.SourceKind != QuoteKind || !root.SourceInput.SequenceEqual(Journal.Encode(create)) ||
            Digest(await SnapshotAt(order, 1, ct)) != Digest(expected) ||
            !await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_sales_order_draft_v1.roots
                WHERE tenant_id={Tenant} AND order_id={order} AND original_operation={r.CommandId}
                  AND source_intent_key={s.IntentId.ToString("D")}) AS "Value"
                """).SingleAsync(ct)) throw Unavailable();
        return r;
    }

    private async Task<bool> MatchesStaged(Admission gate, QuoteDraftReceipt receipt, CancellationToken ct)
    {
        if (!gate.Matches(db, gate.Transaction) || gate.Proof?.SameBasis(receipt.Source.Preview.Sales) != true ||
            Digest(await LoadQuote(receipt.OrderId, gate, ct)) != Digest(receipt)) return false;
        var root = await LoadRoot(receipt.OrderId, ct);
        return root is { HeadVersion: 1, EditingVersion: 1, EffectiveVersion: null, Discarded: false } &&
            await db.Orders.AsNoTracking().AnyAsync(x => x.Id == receipt.OrderId && x.TenantId == Tenant &&
                x.WebOrderNo == receipt.Number && x.OrderStatus == OrderLifecycleStatus.Draft &&
                x.OrderDepartment == gate.Subject.SalesOrganization && x.Creator == gate.Access.Actor && !x.IsDeleted, ct);
    }

    private async Task RequireAdoption(Admission gate, QuoteDraftReceipt result, CancellationToken ct)
    {
        var s = gate.Subject;
        var actual = await db.Database.SqlQuery<string>($"""
            SELECT receipt AS "Value" FROM main_bp.use_receipts
            WHERE tenant_id={Tenant} AND consumer_owner='Main.Sales' AND use_key={result.UseId}
              AND purpose='SALES_NEW_SOURCE' AND consumer_id={s.IntentId.ToString("D")} AND consumer_version='1'
              AND business_effect_key={result.OrderId.ToString("D")} AND bp_id={result.Source.Partner.BpId}
              AND legal_entity_key={result.Source.Partner.LegalEntityKey} AND bp_revision::text={result.Source.Partner.Revision}
            """).SingleOrDefaultAsync(ct) ?? throw AdmissionRequired();
        var use = BpUseParticipant.ReadOriginal(actual);
        if (use.Consumer != result.Consumer || use.UseKey != result.UseId || use.Purpose != "SALES_NEW_SOURCE" ||
            use.Bp != result.Source.Partner || use.Mapping != result.Source.Mapping ||
            use.BusinessEffectKey != result.OrderId.ToString("D") || use.Currency != gate.AcceptedUse.Receipt.Currency)
            throw AdmissionRequired();
        var inventory = await new QuoteFactImpactV1(db, s.Environment, gate.Vault).Read(gate.Acceptance, ct, ownWrite: true);
        if (inventory.Revision != gate.Expected.ObservationRevision + 1 ||
            inventory.Orders.LastOrDefault() != new QuoteFactImpactV1.Use(result.OrderId, result.ReceiptId,
                result.AllocationId, result.SourceDigest)) throw AdmissionRequired();
        await gate.Store.VerifySalesClaim(s.Actor, s.QuoteId, gate.Intent.Intent, result.Source.Preview, result.Claim, ct);
    }
}
