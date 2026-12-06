using CP6.Core.EFDbContext;
using CP6.Entity.DomainModels.Fin;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Fin;

/// <summary>
/// 应付发票服务实现（章03 §3①）。
/// 错误码：201 供应商发票号重复 / 202 发票不存在 / 203 仅草稿可过账 / 204 无明细行。
/// </summary>
public class ApInvoiceService : IFinMasterUseConsumerV1, IApInvoiceService, IFinAp
{
    private readonly CP6Context _db;
    FinMasterConsumerIntentsV1 IFinMasterUseConsumerV1.UseIntents => new(_db);
    private readonly IAutoVoucherEngine _engine;
    private readonly IFinSequenceService _seq;
    private const string SeqKey = "AP";

    public ApInvoiceService(CP6Context db, IAutoVoucherEngine engine, IFinSequenceService seq)
    {
        _db = db;
        _engine = engine;
        _seq = seq;
    }

    public Task<ApInvoice?> GetAsync(Guid id) =>
        _db.ApInvoices.Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == id);

    public async Task<List<ApInvoice>> ListAsync(string? supplierId = null, ApInvoiceStatus? status = null)
    {
        var q = _db.ApInvoices.Include(x => x.Lines).AsQueryable();
        if (!string.IsNullOrEmpty(supplierId)) q = q.Where(x => x.SupplierId == supplierId);
        if (status is ApInvoiceStatus s) q = q.Where(x => x.Status == s);
        return await q.OrderByDescending(x => x.InvoiceDate).ThenByDescending(x => x.No).ToListAsync();
    }

    public Task<FinResult> CreateAsync(ApInvoice invoice, string user) =>
        FiscalPeriodWriteGateV1.InTransactionAsync(_db, () => WriteDraftAsync(invoice, user, validateLinks: true));

    internal Task<FinResult> CreateWithFrozenTaxAsync(CP6Context participant, ApInvoice invoice, string user,
        Dictionary<Guid, TaxCode> taxes)
    {
        if (!ReferenceEquals(participant, _db) || _db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("OWNER_PARTICIPANT_UNPROVEN");
        return WriteDraftAsync(invoice, user, true, taxes);
    }

    private async Task<FinResult> WriteDraftAsync(ApInvoice invoice, string user, bool validateLinks,
        Dictionary<Guid, TaxCode>? frozenTaxes = null)
    {
        // 防重：同供应商同发票号（红字/空号不约束，与过滤唯一索引一致）
        if (!string.IsNullOrEmpty(invoice.SupplierInvoiceNo) && !invoice.IsCreditMemo)
        {
            var dup = await _db.ApInvoices.AnyAsync(x =>
                x.SupplierId == invoice.SupplierId &&
                x.SupplierInvoiceNo == invoice.SupplierInvoiceNo &&
                !x.IsCreditMemo);
            if (dup) return FinResult.Fail("E-FIN-201", invoice.SupplierInvoiceNo!);
        }

        if (invoice.Lines.Count == 0) return FinResult.Fail("E-FIN-204");

        // 行级算税：可抵扣→独立进项税；不可抵扣→并入成本，不单列
        var taxIds = invoice.Lines.Where(l => l.TaxCodeId != null).Select(l => l.TaxCodeId!.Value).Distinct().ToList();
        var taxes = frozenTaxes ?? (taxIds.Count == 0
            ? new Dictionary<Guid, TaxCode>()
            : await _db.TaxCodes.Where(t => taxIds.Contains(t.Id)).ToDictionaryAsync(t => t.Id));

        var native = _db.Database.IsNpgsql();
        if (native && frozenTaxes is null && await FinanceLegacyMasterGateV1.Registered(_db,FinanceMasterRulesV1.Tax))
            return FinResult.Fail("TAX_VERSION_REQUIRED");
        if (native && invoice.Lines.Any(line => line.CostCenterId.GetValueOrDefault() != Guid.Empty) &&
            await FinanceLegacyMasterGateV1.Registered(_db, FinanceMasterRulesV1.Center))
            return FinResult.Fail("COST_CENTER_VERSION_REQUIRED");
        // 历史 Guid.Empty 是该旧接口约定的可空维度；任何非空未知税码均拒绝。
        if (native && taxIds.Any(id => id != Guid.Empty && (!taxes.TryGetValue(id,out var taxCode) || !taxCode.IsActive)))
            return FinResult.Fail("E-FIN-205");
        if (native && validateLinks)
        {
            var links = await ValidateDraftLinksAsync(invoice, taxes);
            if (!links.Ok) return links;
        }

        decimal net = 0m, tax = 0m;
        foreach (var line in invoice.Lines)
        {
            if (line.TaxCodeId is Guid tid && taxes.TryGetValue(tid, out var tc))
            {
                var t = InvoiceTaxCalculationV1.Tax(line.Amount,tc.Rate);
                if (tc.Recoverable) { line.TaxAmount = t; tax += t; }
                else { line.Amount += t; line.TaxAmount = 0m; }   // 不可抵扣并入成本行
            }
            else
            {
                line.TaxAmount = 0m;
            }
            net += line.Amount;
        }

        if (frozenTaxes is not null && net + tax >= 10000000000000000m)
            return FinResult.Fail("INVOICE_AMOUNT_OUT_OF_RANGE");
        var admission = await FiscalPeriodWriteGateV1.CheckDateAsync(_db, invoice.InvoiceDate);
        if (!admission.Ok) return admission;
        invoice.NetAmount = net;
        invoice.TaxAmount = tax;
        invoice.GrossAmount = net + tax;

        if (native)
        {
            invoice.TenantId = _db.CurrentTenantId;
            invoice.JournalEntryId = null;
        }

        invoice.Id = invoice.Id == Guid.Empty ? Guid.NewGuid() : invoice.Id;
        invoice.No = await _seq.NextAsync(SeqKey, invoice.InvoiceDate);
        invoice.Status = ApInvoiceStatus.Draft;
        if (invoice.FxRate <= 0m) invoice.FxRate = 1m;
        invoice.Creator = user;
        invoice.CreateDate = DateTime.Now;

        var n = 1;
        foreach (var line in invoice.Lines)
        {
            if (native) line.TenantId = invoice.TenantId;
            line.InvoiceId = invoice.Id;
            if (line.LineNo == 0) line.LineNo = n;
            n++;
        }

        _db.ApInvoices.Add(invoice);
        await _db.SaveChangesAsync();
        return FinResult.Pass();
    }

    public Task<FinResult> PostAsync(Guid invoiceId, string user) =>
        FiscalPeriodWriteGateV1.InTransactionAsync(_db, () => PostCoreAsync(invoiceId));

    private async Task<FinResult> PostCoreAsync(Guid invoiceId)
    {
        var inv = await _db.ApInvoices.Include(x => x.Lines).FirstOrDefaultAsync(x => x.Id == invoiceId);
        if (inv == null) return FinResult.Fail("E-FIN-202");
        if (inv.Status != ApInvoiceStatus.Draft) return FinResult.Fail("E-FIN-203");

        // Posting copies the draft's dimension onto a new journal line.
        if (_db.Database.IsNpgsql() && !await OwnsCostCentersAsync(inv.Lines))
            return FinResult.Fail("E-FIN-206");
        var evt = new FinBizEvent
        {
            EventType = inv.IsCreditMemo ? "AP.CreditMemo" : "AP.InvoicePosted",
            Source = VoucherSource.AP,
            SourceDocNo = inv.No,
            BizDate = inv.InvoiceDate,
            PartnerId = inv.SupplierId,
            Description = $"应付发票 {inv.No}",
            CurrencyCd = inv.CurrencyCd,
            FxRate = string.IsNullOrEmpty(inv.CurrencyCd) ? null : inv.FxRate,
        };
        evt.HeaderAmounts["GrossAmount"] = inv.GrossAmount;
        evt.HeaderAmounts["TaxAmount"] = inv.TaxAmount;
        foreach (var line in inv.Lines)
        {
            var dl = new FinBizEventLine { CostCenterId = line.CostCenterId };
            dl.Guids["ExpenseAccountId"] = line.ExpenseAccountId;
            dl.Amounts["Amount"] = line.Amount;
            evt.DocLines.Add(dl);
        }

        var r = await _engine.GenerateAsync(evt);
        if (!r.Ok) return r;

        var entry = await _db.JournalEntries.FirstOrDefaultAsync(j =>
            j.Source == VoucherSource.AP && j.SourceDocNo == inv.No && j.Status == JournalStatus.Posted);
        var admission = await FiscalPeriodWriteGateV1.CheckDateAsync(_db, inv.InvoiceDate);
        if (!admission.Ok) return admission;
        inv.JournalEntryId = entry?.Id;
        inv.Status = ApInvoiceStatus.Posted;
        inv.ModifyDate = DateTime.Now;
        await _db.SaveChangesAsync();
        return FinResult.Pass();
    }

    private async Task<FinResult> ValidateDraftLinksAsync(ApInvoice invoice, IReadOnlyDictionary<Guid, TaxCode> taxes)
    {
        if (invoice.Lines.Any(line => line.TaxCodeId is Guid id && id != Guid.Empty && !taxes.ContainsKey(id)))
            return FinResult.Fail("E-FIN-205");
        if (!await OwnsCostCentersAsync(invoice.Lines))
            return FinResult.Fail("E-FIN-206");
        if (invoice.PurchaseOrderId is Guid purchase && purchase != Guid.Empty
            && !await _db.PurchaseOrders.AnyAsync(order => order.Id == purchase))
            return FinResult.Fail("E-PUR-027");
        if (invoice.OriginInvoiceId is Guid origin && origin != Guid.Empty
            && !await _db.ApInvoices.AnyAsync(existing => existing.Id == origin))
            return FinResult.Fail("E-FIN-202");

        var accounts = invoice.Lines.Select(line => line.ExpenseAccountId).Where(id => id != Guid.Empty).Distinct().ToArray();
        if (accounts.Length != 0)
        {
            var owned = await _db.GlAccounts.Where(account => accounts.Contains(account.Id)).Select(account => account.Id).ToListAsync();
            if (owned.Count != accounts.Length)
            {
                var index = invoice.Lines.FindIndex(line => line.ExpenseAccountId != Guid.Empty && !owned.Contains(line.ExpenseAccountId));
                var lineNo = invoice.Lines[index].LineNo;
                return FinResult.Fail("E-FIN-108", lineNo == 0 ? index + 1 : lineNo);
            }
        }
        return FinResult.Pass();
    }

    private async Task<bool> OwnsCostCentersAsync(IReadOnlyList<ApInvoiceLine> lines)
    {
        var centers = lines.Select(line => line.CostCenterId.GetValueOrDefault()).Where(id => id != Guid.Empty).Distinct().ToArray();
        return centers.Length == 0 || await _db.CostCenters.CountAsync(center => centers.Contains(center.Id)) == centers.Length;
    }

    // ── IFinAp（F2-D3 采购对外契约）：采购三单匹配后据匹配结果建票并过账 ──
    public async Task<FinApInvoiceResult> CreateInvoiceFromPurchaseAsync(FinApInvoiceRequest request, string operatorId)
    {
        var native = _db.Database.IsNpgsql();
        if (!string.IsNullOrEmpty(request.SupplierInvoiceNo))
        {
            var existing = await _db.ApInvoices.Include(x => x.Lines).FirstOrDefaultAsync(x =>
                x.SupplierId == request.SupplierId &&
                x.SupplierInvoiceNo == request.SupplierInvoiceNo && !x.IsCreditMemo);
            if (existing != null)
                return native
                    ? await RecoverPurchaseInvoiceAsync(existing, request, operatorId)
                    : new FinApInvoiceResult { Result = FinResult.Pass(), InvoiceId = existing.Id, InvoiceNo = existing.No };
        }

        var inv = new ApInvoice
        {
            SupplierId = request.SupplierId,
            SupplierInvoiceNo = request.SupplierInvoiceNo,
            InvoiceDate = request.InvoiceDate,
            DueDate = request.DueDate,
            CurrencyCd = request.CurrencyCd,
            FxRate = request.FxRate ?? 1m,
            PurchaseOrderId = request.PurchaseOrderId,
            Lines = request.Lines.Select(l => new ApInvoiceLine
            {
                ItemId = l.ItemId,
                Qty = l.Qty,
                UnitPrice = l.UnitPrice,
                Amount = Math.Round(l.Qty * l.UnitPrice, 2, MidpointRounding.AwayFromZero),
                TaxCodeId = l.TaxCodeId,
                ExpenseAccountId = l.ExpenseAccountId,
                CostCenterId = l.CostCenterId,
            }).ToList(),
        };

        var created = await FiscalPeriodWriteGateV1.InTransactionAsync(_db,
            () => WriteDraftAsync(inv, operatorId, validateLinks: false));
        if (!created.Ok) return new FinApInvoiceResult { Result = created };

        var posted = await PostAsync(inv.Id, operatorId);
        return new FinApInvoiceResult { Result = posted, InvoiceId = inv.Id, InvoiceNo = inv.No };
    }

    private async Task<FinApInvoiceResult> RecoverPurchaseInvoiceAsync(
        ApInvoice existing, FinApInvoiceRequest request, string operatorId)
    {
        var duplicate = FinApInvoiceResult.Fail("E-FIN-201", request.SupplierInvoiceNo);
        var rate = request.FxRate is > 0 ? request.FxRate.Value : 1m;
        if (!request.OriginalPurchaseLinesAreUnambiguous || existing.PurchaseOrderId != request.PurchaseOrderId
            || existing.CurrencyCd != request.CurrencyCd
            || existing.FxRate != Math.Round(rate, 6, MidpointRounding.AwayFromZero)
            || existing.Lines.Count != request.Lines.Count
            || existing.NetAmount != existing.Lines.Sum(line => line.Amount)
            || existing.TaxAmount != existing.Lines.Sum(line => line.TaxAmount)
            || existing.GrossAmount != existing.NetAmount + existing.TaxAmount)
            return duplicate;

        var originalDate = request.UseOriginalInvoiceDate ? existing.InvoiceDate : request.InvoiceDate;
        var originalDue = request.UseOriginalInvoiceDate
            ? originalDate + (request.DueDate - request.InvoiceDate) : request.DueDate;
        if (existing.InvoiceDate.Ticks != originalDate.Ticks - originalDate.Ticks % TimeSpan.TicksPerMicrosecond
            || existing.DueDate.Ticks != originalDue.Ticks - originalDue.Ticks % TimeSpan.TicksPerMicrosecond)
            return duplicate;

        var index = 0;
        foreach (var stored in existing.Lines.OrderBy(line => line.LineNo))
        {
            var line = request.Lines[index++];
            if (stored.LineNo != index || stored.ItemId != line.ItemId || stored.TaxCodeId != line.TaxCodeId
                || stored.CostCenterId != line.CostCenterId
                || stored.Qty != Math.Round(line.Qty, 8, MidpointRounding.AwayFromZero)
                || stored.UnitPrice != Math.Round(line.UnitPrice, 4, MidpointRounding.AwayFromZero))
                return duplicate;

            var baseAmount = Math.Round(line.Qty * line.UnitPrice, 2, MidpointRounding.AwayFromZero);
            if (stored.Amount == baseAmount) continue;
            // 新版账套的不可抵扣历史成本只认当时冻结的行金额；缺原件须由采购 Owner 补证。
            if (await FinanceLegacyMasterGateV1.Registered(_db,FinanceMasterRulesV1.Tax))
            {
                // 旧采购登录可能只有原发票的读取权。缺冻结原件的披露权时保留历史，不能确认恢复。
                if (!await _db.Database.SqlQueryRaw<bool>(
                    "SELECT has_table_privilege('cp6_fin_gl_v1.invoice_tax_freezes','SELECT') AS \"Value\"").SingleAsync())
                    return duplicate;
                var proven = await _db.Database.SqlQuery<bool>($"""
                    SELECT EXISTS(SELECT FROM cp6_fin_gl_v1.invoice_tax_freezes WHERE tenant_id={_db.CurrentTenantId}
                      AND invoice_kind='AP' AND invoice_id={existing.Id} AND line_no={index} AND root_id={stored.TaxCodeId}
                      AND NOT recoverable AND taxable_amount={baseAmount} AND taxable_amount+actual_tax={stored.Amount}) AS "Value"
                    """).SingleAsync();
                if (!proven || stored.TaxAmount != 0m) return duplicate;
                continue;
            }
            if (stored.TaxCodeId is not Guid taxId || stored.TaxAmount != 0m) return duplicate;
            var tax = await _db.TaxCodes.AsNoTracking().FirstOrDefaultAsync(code => code.Id == taxId);
            if (tax is null || tax.Recoverable
                || stored.Amount != baseAmount + Math.Round(baseAmount * tax.Rate, 2, MidpointRounding.AwayFromZero))
                return duplicate;
        }

        var journal = await _db.JournalEntries.AsNoTracking().FirstOrDefaultAsync(entry =>
            entry.Source == VoucherSource.AP && entry.SourceDocNo == existing.No);
        if (journal is not null && (journal.Status != JournalStatus.Posted || !journal.AutoPosted
            || journal.VoucherDate != existing.InvoiceDate)) return duplicate;

        if (existing.Status == ApInvoiceStatus.Draft)
        {
            if (existing.JournalEntryId.HasValue && existing.JournalEntryId != journal?.Id) return duplicate;
            // PostAsync also adopts an already committed source voucher for this original draft.
            var posted = await PostAsync(existing.Id, operatorId);
            if (!posted.Ok) return new FinApInvoiceResult { Result = posted };
        }
        else if (existing.Status is not (ApInvoiceStatus.Posted or ApInvoiceStatus.PartiallySettled or ApInvoiceStatus.Settled)
            || journal is null || existing.JournalEntryId != journal.Id)
        {
            return duplicate;
        }

        return new FinApInvoiceResult
        {
            Result = FinResult.Pass(), InvoiceId = existing.Id, InvoiceNo = existing.No,
            OriginalInvoiceDate = existing.InvoiceDate,
        };
    }
}
