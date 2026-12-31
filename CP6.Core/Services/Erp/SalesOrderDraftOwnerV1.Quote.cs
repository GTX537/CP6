using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Integration;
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
    internal sealed record FactSnapshot(QuoteAcceptanceReceiptV1 Decision, QuoteAcceptanceFactV1 Current,
        QuoteFactCorrectionReceiptV1[] Corrections, QuoteCustomerEvidenceV1 EffectiveEvidence);
    internal static string SnapshotDigest(FactSnapshot snapshot) =>
        Digest(new { domain = "QTN-ACCEPTANCE-FACT-SNAPSHOT-1", snapshot });
    internal sealed record QuoteLine(Guid OrderLineId, QuoteAllocatedLineV1 Allocation, QuoteUnitV1 Unit);
    internal sealed record QuoteOrderSource(QuoteSalesSubjectV1 Subject, QuoteSealedV1 Quote, QuoteOrderIntentV1 Intent,
        QuoteOrderPreviewV1 Preview, FactSnapshot AcceptanceFact, QuoteCustomerEvidenceV1 CustomerEvidence,
        QuoteOfferBindingV1 Handoff, BpUseReference Partner, BpUseMapping? Mapping, BpUseSourceRef[] MappingReferences,
        QuoteRefV1 CurrencyPolicy, QuoteRefV1 TaxPolicy, string EngineeringBasisDigest, QuoteLine[] Lines);
    internal sealed record QuoteDraftReceipt(Guid OrderId, string Number, Guid CommandId, Guid AllocationId,
        Guid ReceiptId, Guid UseId, string SourceDigest, string FactSnapshotDigest, QuoteOrderSource Source)
    {
        internal Guid[] Objects => [OrderId, Source.Subject.IntentId, ReceiptId, AllocationId, UseId];
        internal QuoteOrderClaimV1 Claim => new(AllocationId, Source.Preview.PlanId, OrderId, ReceiptId, SourceDigest);
        internal BpUseSourceRef Consumer => new(BpUseParticipant.SalesOwner, Source.Subject.IntentId.ToString("D"),
            "1", SourceDigest, "SALES_NEW_SOURCE");
    }

    private async Task<QuoteOrderSource> RecheckSource(Admission gate, CancellationToken ct)
    {
        var s = gate.Subject;
        var root = s.QuoteId;
        var book = await gate.Store.Read(root, ct) ?? throw AdmissionRequired();
        var intent = book.Intents.SingleOrDefault(x => x.Intent.IntentId == s.IntentId);
        var preview = book.Previews.SingleOrDefault(x => x.PlanId == gate.Prior!.PlanId);
        if (intent is not { State: "PREPARED" } || Digest(intent) != Digest(gate.Intent) ||
            preview == null || gate.Proof?.SameBasis(preview.Sales) != true || preview.IntentId != s.IntentId ||
            Digest(preview.Expected) != Digest(gate.Expected) || Digest(preview.Plan) != s.PlanDigest ||
            !FormalQuoteOwnerV1.ProvesSalesCreation(preview.Sales, s)) throw AdmissionRequired();

        // 重读受保护的封版、决定和采用账，不能只相信外层传来的向量或重算后的摘要。
        var (quote, decision) = await gate.Store.CurrentSale(intent.Intent, gate.Expected, ct);
        var v = quote.Content;
        var original = await gate.Vault.Binding(root, ct);
        if (Digest(original) != Digest(gate.Binding) || decision != gate.Acceptance ||
            quote.Digest != s.SealDigest || decision.DecisionId != intent.Intent.DecisionId ||
            decision.DecisionDigest != intent.Intent.DecisionDigest || v.QuoteId != root || v.VersionNo != s.VersionNo ||
            Digest(Allocate(v, book.Set, intent.Intent.Lines)) != s.PlanDigest ||
            await gate.Vault.Control(root, s.VersionNo, false, ct) != gate.Control ||
            decision.ReceiptHash != gate.AcceptedUse.Receipt.ReceiptHash || v.Body.Customer?.Id != gate.AcceptedUse.Receipt.Bp.BpId)
            throw AdmissionRequired();
        var impacts = new QuoteFactImpactV1(db, s.Environment, gate.Vault);
        var chain = await impacts.Chain(decision, ct);
        var decisions = new QuoteAcceptanceStoreV1(db, s.Environment, gate.Vault);
        var corrections = new List<QuoteFactCorrectionReceiptV1>();
        foreach (var item in chain)
            corrections.Add(await decisions.OriginalCorrection(item.RecordedBy, item.CommandKey, ct) ?? throw AdmissionRequired());
        var fact = chain.LastOrDefault()?.Fact ?? decision.Fact;
        var effective = corrections.Count == 0 ? decision.Request.Evidence : corrections[^1].Request.Read.Assessment.Evidence;
        if (fact.Status != "PROVEN" || fact.DecisionId != decision.DecisionId || fact.Revision != preview.Expected.FactRevision ||
            fact.Digest != preview.Expected.FactDigest || effective == null || effective != gate.Evidence ||
            effective.Reference != fact.Evidence || effective.Action != "ACCEPT") throw AdmissionRequired();
        await gate.RecheckCustomer(ct);
        var inventory = await impacts.Read(decision, ct);
        FormalQuoteOwnerV1.CheckAdoptions(inventory, book);
        if (Digest(inventory) != preview.Expected.ObservationDigest) throw AdmissionRequired();
        var mapping = gate.Validation.Mapping;
        if (gate.Binding.Origin.IsIntake != (mapping != null) || mapping?.Proof.Current != gate.AcceptedUse.Receipt.Mapping)
            throw AdmissionRequired();
        var units = v.Sources.Lines.ToDictionary(l => l.LineId, l => l.Unit);
        var lines = preview.Plan.Lines.Select(l => new QuoteLine(
            ProofId(Digest(new { Owner, s.Tenant, s.IntentId, l.LineId })), l, units[l.LineId])).ToArray();
        return new(s, quote, intent.Intent, preview, new(decision, fact, [.. corrections], effective), effective,
            gate.Binding, gate.AcceptedUse.Receipt.Bp, mapping?.Proof.Current, mapping?.References ?? [],
            v.Sources.Currency, v.Sources.Tax, Digest(v.Engineering), lines);
    }

    private static SalesDraftEvidenceV1 QuoteReference(QuoteRefV1 r) =>
        new(r.Owner, "QTN/1", "1", r.Id.ToString("D"), r.Version, r.Digest);

    private static SalesDraftCreateV1 QuoteCreate(QuoteOrderSource source) =>
        new(QuoteKind, source.Subject.IntentId.ToString("D"),
            [new("Main.QTN", "QTN/1", "1", source.Subject.QuoteId.ToString("D"),
                Version(source.Subject.VersionNo), source.Quote.Digest)], null, source.Subject.SalesOrganization, "已接受报价转单");

    private static SalesDraftSaveV1 QuoteContent(QuoteOrderSource source)
    {
        var version = source.Quote.Content;
        var original = version.Body.Lines.ToDictionary(l => l.LineId);
        var currency = QuoteReference(source.CurrencyPolicy);
        var lines = source.Lines.Select(item =>
        {
            var row = item.Allocation;
            var line = original[row.LineId];
            var unit = QuoteReference(item.Unit.Reference);
            var product = line.Product!;
            return new SalesDraftLineV1(item.OrderLineId, line.DisplaySequence, "GOODS",
                new(product.Owner, "QTN/1", "1", product.Id.ToString("D"), product.Version, product.Digest),
                new(row.RequestedQuantity, unit), new(unit, "1", row.UnitPrice, currency, [],
                    QuoteReference(source.TaxPolicy), currency, line.ZeroPriceReason),
                new("Main.QTN", "QTN-LINE/1", "1", row.LineId.ToString("D"), Version(version.VersionNo), Digest(item)));
        });
        return new() { EditingVersion = "1", SoldTo = QuoteReference(version.Sources.Customer), Currency = currency,
            ResponsibleActor = source.Subject.Actor.ToString("D"), Lines = lines.OrderBy(x => x.DisplaySequence).ToArray() };
    }

    internal async Task LockQuoteOrder(NpgsqlTransaction transaction, Guid order, CancellationToken ct)
    {
        OrderSourceFacts.RequireTransaction(db, transaction);
        await OrderSourceFacts.LockNative(db, order, ct);
    }

    // I10 只参加外层同连接事务。客户用途、分配和采用清单均留给外层，任何一项未配对就不能提交。
    internal async Task<QuoteDraftReceipt> EnlistQuote(CP6Context context, NpgsqlTransaction transaction,
        Admission? gate, Guid allocation, Guid receipt, Guid use, CancellationToken ct)
    {
        if (!ReferenceEquals(context, db) || gate is not { Adopting: true, Prior: not null, Proof: not null } ||
            !ReferenceEquals(gate, admission) || !gate.Matches(db, transaction) || allocation == Guid.Empty ||
            receipt == Guid.Empty || use == Guid.Empty || use == gate.Acceptance.UseKey || staged != null)
            throw AdmissionRequired();
        var s = gate.Subject;
        if (await ReadAsync(context, transaction, s, true, ct) != gate.Proof ||
            await gate.Validation.DatabaseTime(ct) >= gate.Proof.ValidUntil) throw AdmissionRequired();
        var source = await RecheckSource(gate, ct);
        var access = await CreationAccess(gate, ct);
        var create = QuoteCreate(source);
        var content = QuoteContent(source);
        var command = QuoteCommand(s.IntentId);
        var order = await NewDraftOrder(access, create, ct);
        await LockQuoteOrder(transaction, order.Id, ct);
        var result = new QuoteDraftReceipt(order.Id, order.WebOrderNo, command, allocation, receipt, use,
            Digest(source), SnapshotDigest(source.AcceptanceFact), source);
        var bytes = gate.Vault.Seal($"sales-order/{order.Id:D}", result);
        await InsertDraftRoot(order.Id, create, command, ct);
        await InsertRevision(order.Id, 1, access.Actor, new(content, [], MissingConditions(create, content)), ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_sales_order_draft_v1.quote_sources
              (tenant_id,environment_id,order_id,quote_id,intent_id,plan_id,command_id,allocation_id,receipt_id,use_id,
               source_digest,fact_digest,line_count,original)
            VALUES ({Tenant},{s.Environment},{order.Id},{s.QuoteId},{s.IntentId},{gate.Prior.PlanId},{command},{allocation},
              {receipt},{use},{result.SourceDigest},{result.FactSnapshotDigest},{source.Lines.Length},{bytes})
            """, ct);
        var lines = source.Lines.Select(l => new { tenant_id = Tenant, order_id = order.Id,
            quote_line_id = l.Allocation.LineId, order_line_id = l.OrderLineId, line_digest = Digest(l) });
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_sales_order_draft_v1.quote_lines
            SELECT * FROM jsonb_populate_recordset(NULL::cp6_sales_order_draft_v1.quote_lines,{JsonSerializer.Serialize(lines)}::jsonb)
            """, ct);
        await journal.Store(Owner, QuoteContract, command, access.Actor, bytes, Digest(result), result.Objects,
            new { result.SourceDigest, result.FactSnapshotDigest, result.ReceiptId, result.OrderId }, ct);
        staged = result;
        gate.Access.AtCommit(async last =>
        {
            await access.Final(last);
            if (!await MatchesStaged(gate, result, last)) throw AdmissionRequired();
            await RequireAdoption(gate, result, last);
        });
        return OperationsOwnerV1.Freeze(result);
    }
}
