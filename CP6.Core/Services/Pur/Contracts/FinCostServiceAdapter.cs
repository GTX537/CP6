using CP6.Core.EFDbContext;
using CP6.Core.Services.Fin;
using CP6.Entity.DomainModels.Fin;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Pur.Contracts;

/// <summary>
/// 财务成本入账适配器（P2-D2 真实实现）。外注收成品后，把成品成本（加工费 + 支給材成本并入）
/// 经自动凭证引擎 <see cref="IAutoVoucherEngine"/> 按 <c>Subcontract.CostPosted</c> 规则生成成本凭证
/// （借 库存商品 FG / 贷 原材料 INVENTORY = FinishedCost）——成本唯一真相在财务，采购不双写。
/// 加工费的应付由三单匹配（<see cref="FinApServiceAdapter"/>）独立记，本适配器不碰应付（零重复）。
/// </summary>
public class FinCostServiceAdapter : IFinCostService
{
    private readonly IAutoVoucherEngine _engine;
    private readonly CP6Context _db;

    public FinCostServiceAdapter(IAutoVoucherEngine engine, CP6Context db)
    {
        _engine = engine;
        _db = db;
    }

    private const string SubcontractCostEvent = "Subcontract.CostPosted";   // 对应 PostingRuleSeed 同名规则

    internal sealed class CostEvent(SubcontractCostDto request) : FinBizEvent
    {
        internal SubcontractService.CostAdmission? Admission => request.Admission;
        internal Guid? LineId { get; } = request.Admission?.LineId;
        internal decimal FinishedQty { get; } = request.FinishedQty;

        internal async Task<bool> Verify(CP6Context db) =>
            request.Admission is { } basis && LineId == basis.LineId && FinishedQty == basis.Quantity &&
            BizDate == basis.Date && SourceDocNo == $"SC-{request.PoNo}-{request.LineNo}" &&
            GetAmount("Amount") == request.FinishedCost && await basis.Verify(db, request);
    }

    private static string Document(SubcontractCostDto request) => $"SC-{request.PoNo}-{request.LineNo}";

    internal static Task<Guid?> ExistingVoucher(CP6Context db, SubcontractCostDto request)
    {
        var document = Document(request);
        return db.JournalEntries.AsNoTracking().Where(row => row.TenantId == db.CurrentTenantId &&
            row.Source == VoucherSource.Cost && row.SourceDocNo == document && row.Status == JournalStatus.Posted)
            .Select(row => (Guid?)row.Id).SingleOrDefaultAsync();
    }

    internal static async Task<JournalEntry?> VerifiedVoucher(CP6Context db, SubcontractCostDto request, Guid? previous, string? voucher)
    {
        if (request.Admission is not { } basis || string.IsNullOrWhiteSpace(voucher)) return null;
        var document = Document(request);
        var journal = await db.JournalEntries.AsNoTracking().Include(row => row.Lines)
            .SingleOrDefaultAsync(row => row.TenantId == db.CurrentTenantId && row.Source == VoucherSource.Cost &&
                row.SourceDocNo == document && row.Status == JournalStatus.Posted);
        if (journal is null || journal.No != voucher || journal.SourceDocNo != document ||
            PendingEffect(db, journal, basis.Posting?.Origin.RuleId)) return null;
        if (previous.HasValue) return previous == journal.Id && basis.Posting is null ? journal : null;

        var total = decimal.Round(request.FinishedCost, 2, MidpointRounding.AwayFromZero);
        var verified = basis.Posting is { } proof && proof.Origin.Id == basis.LineId &&
            proof.Origin.Kind == SubcontractCostEvent && journal.VoucherDate == basis.Date &&
            journal.AutoPosted && journal.ReverseOfId == null && journal.ReversedById == null &&
            journal.Lines.Count == 2 && journal.Lines.All(row => row.TenantId == db.CurrentTenantId &&
                row.EntryId == journal.Id) && journal.Lines.Sum(row => row.Debit) == total &&
            journal.Lines.Sum(row => row.Credit) == total && await proof.VerifySaved(db, journal);
        return verified ? journal : null;
    }

    internal static bool PendingEffect(CP6Context db, JournalEntry journal, Guid? rule)
    {
        if (!db.ChangeTracker.AutoDetectChangesEnabled) db.ChangeTracker.DetectChanges();
        return db.ChangeTracker.Entries().Any(tracked =>
            tracked.State is EntityState.Added or EntityState.Modified or EntityState.Deleted &&
            (tracked.Entity switch
            {
                JournalEntry row => row.Id == journal.Id ||
                    row.Source == VoucherSource.Cost && row.SourceDocNo == journal.SourceDocNo,
                JournalLine row => row.EntryId == journal.Id || journal.Lines.Any(line => line.Id == row.Id),
                PostingRule row => row.Id == rule || row.EventType == SubcontractCostEvent,
                PostingRuleLine row => row.RuleId == rule,
                GlAccount row => journal.Lines.Any(line => line.AccountId == row.Id),
                FiscalPeriod row => row.Id == journal.PeriodId,
                FinSequence row => row.SeqKey == "GL" && row.SeqDate == journal.VoucherDate.ToString("yyyy-MM"),
                _ => false,
            }));
    }

    /// <inheritdoc />
    public async Task<FinCostResult> PostSubcontractCostAsync(SubcontractCostDto dto, string? operatorId)
    {
        var sourceDocNo = Document(dto);

        var evt = new CostEvent(dto)
        {
            EventType = SubcontractCostEvent,
            Source = VoucherSource.Cost,
            SourceDocNo = sourceDocNo,
            BizDate = dto.Admission?.Date ?? DateTime.Now,
            Description = $"外注成品成本入账 {dto.PoNo}-{dto.LineNo}",
        };
        evt.HeaderAmounts["Amount"] = dto.FinishedCost;    // 借 FG / 贷 INVENTORY = 成品成本（加工费+支給材并入）

        // 外注沿用旧日期来源，实际落期仍随凭证进入共同写入门。
        var r = _engine is AutoVoucherEngine native ? await native.GenerateSubcontractCostAsync(evt)
            : await _engine.GenerateAsync(evt);
        if (!r.Ok) return FinCostResult.Fail(r.Code ?? "E-FIN-UNKNOWN");

        // 引擎只返回 FinResult（无凭证号），按幂等键回查凭证号（含幂等跳过时已存在的那张）
        var voucherNo = await _db.JournalEntries
            .Where(j => j.Source == VoucherSource.Cost && j.SourceDocNo == sourceDocNo && j.Status == JournalStatus.Posted)
            .Select(j => j.No)
            .FirstOrDefaultAsync();

        return FinCostResult.Pass(voucherNo);
    }
}
