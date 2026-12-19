using CP6.Core.EFDbContext;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Pur.Contracts;
using CP6.Entity.DomainModels.Pur;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Pur;

/// <summary>外注加工服务实现（采购 章07）。发支給材（委托 WMS 出库 + 追踪 IssuedQty）；成本核算/对账见后续任务。</summary>
public class SubcontractService : ISubcontractService
{
    private const int SubcontractPoType = 2;   // 外注委托（PurchaseOrder.Type）

    private readonly CP6Context _db;
    private readonly IWmsIssueService _wmsIssue;
    private readonly IFinCostService _finCost;

    private readonly TimeProvider _clock;
    private SubcontractCostDto? _currentCost;

    private static Task<PurchaseOrder?> LockOrder(CP6Context db, string number) =>
        db.PurchaseOrders.FromSqlInterpolated($"""
            SELECT * FROM public."Pur_PurchaseOrder"
            WHERE "TenantId"={db.CurrentTenantId} AND "PoNo"={number} AND NOT "IsDeleted" FOR SHARE
            """).AsNoTracking().SingleOrDefaultAsync();

    private static Task<PurchaseOrderLine?> LockLine(CP6Context db, string number, int line) =>
        db.PurchaseOrderLines.FromSqlInterpolated($"""
            SELECT * FROM public."Pur_PurchaseOrderLine" WHERE "TenantId"={db.CurrentTenantId}
              AND "PoNo"={number} AND "LineNo"={line} AND NOT "IsDeleted" AND "Status"<>9 FOR UPDATE
            """).AsNoTracking().SingleOrDefaultAsync();

    private static Task<List<PoConsignMaterial>> LockConsigns(CP6Context db, string number, int line) =>
        db.PoConsignMaterials.FromSqlInterpolated($"""
            SELECT * FROM public."Pur_PoConsignMaterial" WHERE "TenantId"={db.CurrentTenantId}
              AND "PoNo"={number} AND "LineNo"={line} AND NOT "IsDeleted" ORDER BY "Id" FOR SHARE
            """).AsNoTracking().ToListAsync();

    private static bool PendingCostInputs(CP6Context db, Guid orderId, PurchaseOrderLine line,
        IReadOnlyList<PoConsignMaterial> materials)
    {
        if (!db.ChangeTracker.AutoDetectChangesEnabled) db.ChangeTracker.DetectChanges();
        foreach (var tracked in db.ChangeTracker.Entries())
        {
            if (tracked.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted)) continue;
            if (tracked.Entity is PurchaseOrder order &&
                (order.Id == orderId || SameOrder(order.PoNo, order.TenantId))) return true;
            if (tracked.Entity is PurchaseOrderLine product &&
                (product.Id == line.Id || product.LineNo == line.LineNo && SameOrder(product.PoNo, product.TenantId)))
                return true;
            if (tracked.Entity is PoConsignMaterial material &&
                (materials.Any(row => row.Id == material.Id) ||
                 material.LineNo == line.LineNo && SameOrder(material.PoNo, material.TenantId))) return true;
        }
        return false;

        bool SameOrder(string number, Guid tenant) => (tenant == db.CurrentTenantId || tenant == Guid.Empty) &&
            string.Equals(number?.TrimEnd(' '), line.PoNo.TrimEnd(' '), StringComparison.OrdinalIgnoreCase);
    }

    internal sealed class CostAdmission(SubcontractService owner, PurchaseOrder order, PurchaseOrderLine line,
        List<PoConsignMaterial> materials, decimal quantity, DateTime date)
    {
        private readonly Guid _tenant = owner._db.CurrentTenantId;
        private readonly Guid? _transaction = owner._db.Database.CurrentTransaction?.TransactionId;

        internal BudgetPostingGuardV1.SubcontractPosting? Posting { get; set; }
        internal DateTime Date { get; } = date.AddTicks(-(date.Ticks % TimeSpan.TicksPerMicrosecond));
        internal Guid LineId => line.Id;
        internal decimal Quantity => quantity;
        internal bool HasPendingInputs(CP6Context db) => PendingCostInputs(db, order.Id, line, materials);

        internal async Task<bool> Verify(CP6Context db, SubcontractCostDto dto)
        {
            if (!ReferenceEquals(owner._currentCost, dto) || !ReferenceEquals(owner._db, db) ||
                db.CurrentTenantId != _tenant || _transaction is null || db.Database.CurrentTransaction?.TransactionId != _transaction ||
                dto.PoNo != line.PoNo || dto.LineNo != line.LineNo || dto.FinishedItemId != line.ItemId ||
                dto.FinishedQty != quantity || quantity <= 0 || HasPendingInputs(db)) return false;

            var current = await db.PurchaseOrderLines.AsNoTracking().SingleOrDefaultAsync(row =>
                row.TenantId == _tenant && row.Id == line.Id && !row.IsDeleted && row.Status != 9);
            var header = await db.PurchaseOrders.AsNoTracking().SingleOrDefaultAsync(row =>
                row.TenantId == _tenant && row.Id == order.Id && !row.IsDeleted && row.Type == SubcontractPoType);
            if (header is null || header.PoNo != order.PoNo || header.SupplierId != order.SupplierId ||
                header.CurrencyCd != order.CurrencyCd || header.FxRate != order.FxRate ||
                !SameVersion(header.RowVersion, order.RowVersion) ||
                current is null || current.PoNo != line.PoNo || current.LineNo != line.LineNo ||
                current.ItemId != line.ItemId || current.UnitPrice != line.UnitPrice ||
                !SameVersion(current.RowVersion, line.RowVersion)) return false;
            var rows = await db.PoConsignMaterials.AsNoTracking().Where(row => row.TenantId == _tenant &&
                row.PoNo == line.PoNo && row.LineNo == line.LineNo && !row.IsDeleted).ToArrayAsync();
            if (rows.Length != materials.Count || !rows.OrderBy(row => row.Id).Zip(materials.OrderBy(row => row.Id))
                .All(pair => Detail(pair.First) == Detail(pair.Second) &&
                    SameVersion(pair.First.RowVersion, pair.Second.RowVersion))) return false;
            var processing = current.UnitPrice * quantity;
            var consign = rows.Sum(row => row.ConsignQty * row.ConsignUnitCost);
            return dto.ProcessingFee == processing && dto.ConsignCost == consign && dto.FinishedCost == processing + consign;

            static bool SameVersion(byte[]? current, byte[]? locked) =>
                locked is { Length: > 0 } && current.AsSpan().SequenceEqual(locked);

            static (Guid, string, decimal, decimal) Detail(PoConsignMaterial row) =>
                (row.Id, row.ConsignItemId, row.ConsignQty, row.ConsignUnitCost);
        }
    }

    public SubcontractService(CP6Context db, IWmsIssueService wmsIssue, IFinCostService finCost, TimeProvider? clock = null)
    {
        _db = db;
        _wmsIssue = wmsIssue;
        _finCost = finCost;
        _clock = clock ?? TimeProvider.System;
    }

    /// <inheritdoc />
    public Task<List<PoConsignMaterial>> AddConsignAsync(string poNo, int lineNo, IEnumerable<ConsignMaterialDto> items, string? userName) =>
        FiscalPeriodWriteGateV1.InTransactionAsync(_db, () => AddConsignCore(poNo, lineNo, items, userName), _ => true);

    private async Task<List<PoConsignMaterial>> AddConsignCore(string poNo, int lineNo, IEnumerable<ConsignMaterialDto> items,
        string? userName)
    {
        var po = await _db.PurchaseOrders.FirstOrDefaultAsync(p => p.PoNo == poNo && !p.IsDeleted)
                 ?? throw new InvalidOperationException("E-PUR-071");   // 外注 PO 不存在
        if (po.Type != SubcontractPoType) throw new InvalidOperationException("E-PUR-072"); // 非外注 PO（Type≠2）

        var lineExists = await BudgetApprovalGateV1.Registered(_db, default)
            ? await LockLine(_db, poNo, lineNo) is not null
            : await _db.PurchaseOrderLines.AnyAsync(l => l.PoNo == poNo && l.LineNo == lineNo && !l.IsDeleted && l.Status != 9);
        if (!lineExists) throw new InvalidOperationException("E-PUR-073");  // 外注成品行不存在

        var now = DateTime.Now;
        var existing = await _db.PoConsignMaterials
            .Where(c => c.PoNo == poNo && c.LineNo == lineNo && !c.IsDeleted).ToListAsync();

        foreach (var dto in items ?? Enumerable.Empty<ConsignMaterialDto>())
        {
            if (dto.ConsignQty <= 0) throw new InvalidOperationException("E-PUR-074"); // 应发数量须>0

            var row = existing.FirstOrDefault(c => c.ConsignItemId == dto.ConsignItemId);
            if (row == null)
            {
                row = new PoConsignMaterial
                {
                    PoNo = poNo,
                    LineNo = lineNo,
                    ConsignItemId = dto.ConsignItemId,
                    IssuedQty = 0m,
                    Creator = userName,
                    CreateDate = now,
                };
                _db.PoConsignMaterials.Add(row);
                existing.Add(row);
            }
            else
            {
                row.Modifier = userName;
                row.ModifyDate = now;
            }
            row.ConsignQty = dto.ConsignQty;            // upsert：应发量/成本更新（实发 IssuedQty 不动）
            row.ConsignUnitCost = dto.ConsignUnitCost;
        }

        await _db.SaveChangesAsync();
        return await GetConsignAsync(poNo, lineNo);
    }

    /// <inheritdoc />
    public async Task<List<PurchaseOrder>> ListOrdersAsync()
    {
        var pos = await _db.PurchaseOrders
            .Where(p => p.Type == SubcontractPoType && !p.IsDeleted)
            .OrderByDescending(p => p.OrderDate).ThenByDescending(p => p.PoNo).ToListAsync();
        if (pos.Count == 0) return pos;

        var poNos = pos.Select(p => p.PoNo).ToList();
        var linesByPo = (await _db.PurchaseOrderLines
                .Where(l => poNos.Contains(l.PoNo) && !l.IsDeleted && l.Status != 9).ToListAsync())
            .GroupBy(l => l.PoNo).ToDictionary(g => g.Key, g => g.OrderBy(l => l.LineNo).ToList());
        foreach (var p in pos)
            p.Lines = linesByPo.TryGetValue(p.PoNo, out var ls) ? ls : new List<PurchaseOrderLine>();
        return pos;
    }

    /// <inheritdoc />
    public async Task<List<PoConsignMaterial>> GetConsignAsync(string poNo, int? lineNo = null)
    {
        var q = _db.PoConsignMaterials.Where(c => c.PoNo == poNo && !c.IsDeleted);
        if (lineNo.HasValue) q = q.Where(c => c.LineNo == lineNo.Value);
        return await q.OrderBy(c => c.LineNo).ThenBy(c => c.ConsignItemId).ToListAsync();
    }

    /// <inheritdoc />
    public async Task<List<PoConsignMaterial>> IssueConsignAsync(string poNo, int lineNo, IEnumerable<ConsignIssueDto>? issuances, string? userName)
    {
        var consigns = await _db.PoConsignMaterials
            .Where(c => c.PoNo == poNo && c.LineNo == lineNo && !c.IsDeleted).ToListAsync();
        if (consigns.Count == 0) throw new InvalidOperationException("E-PUR-075"); // 该行无支給材可发料

        // 分批模式：仅发指定支給材的指定量；null → 各支給材一次发齐剩余应发量
        var batch = issuances?.ToList();
        if (batch != null)
            foreach (var b in batch)
                if (b.Qty <= 0) throw new InvalidOperationException("E-PUR-076"); // 发料量须>0

        var now = DateTime.Now;
        foreach (var c in consigns)
        {
            decimal qty;
            if (batch != null)
            {
                var pick = batch.FirstOrDefault(b => b.ConsignItemId == c.ConsignItemId);
                if (pick == null) continue;             // 本批未指定此料 → 跳过
                qty = pick.Qty;
            }
            else
            {
                qty = c.ConsignQty - c.IssuedQty;        // 剩余应发
                if (qty <= 0) continue;                  // 已发齐 → 跳过
            }

            var wms = await _wmsIssue.IssueAsync(new WmsIssueRequest
            {
                ItemId = c.ConsignItemId,
                Qty = qty,
                Purpose = "subcontract",                 // ★标明用途=外注支給，非销售出库/生产领料
                RefNo = $"{poNo}-{lineNo}",
            }, userName);

            c.IssuedQty += wms.IssuedQty;                // ★按实出累加（防吞料的锚）
            c.WmsIssueNo = wms.IssueNo;
            c.Modifier = userName;
            c.ModifyDate = now;
        }

        await _db.SaveChangesAsync();
        return await GetConsignAsync(poNo, lineNo);
    }

    /// <inheritdoc />
    public Task<SubcontractCostResult> CalcFinishedCostAsync(string poNo, int lineNo, decimal finishedQty, string? userName) =>
        FiscalPeriodWriteGateV1.InTransactionAsync(_db, () => CalcFinishedCostCore(poNo, lineNo, finishedQty, userName), _ => true);

    private async Task<SubcontractCostResult> CalcFinishedCostCore(string poNo, int lineNo, decimal finishedQty, string? userName)
    {
        if (finishedQty <= 0) throw new InvalidOperationException("E-PUR-077"); // 成品数量须>0

        var registered = await BudgetApprovalGateV1.Registered(_db, default);
        var po = registered ? await LockOrder(_db, poNo)
            : await _db.PurchaseOrders.FirstOrDefaultAsync(p => p.PoNo == poNo && !p.IsDeleted);
        if (po is null) throw new InvalidOperationException("E-PUR-071");
        if (po.Type != SubcontractPoType) throw new InvalidOperationException("E-PUR-072");

        var poLine = registered ? await LockLine(_db, po.PoNo, lineNo)
            : await _db.PurchaseOrderLines.FirstOrDefaultAsync(l => l.PoNo == poNo && l.LineNo == lineNo && !l.IsDeleted && l.Status != 9);
        if (poLine is null) throw new InvalidOperationException("E-PUR-073");

        var consigns = registered ? await LockConsigns(_db, po.PoNo, lineNo)
            : await _db.PoConsignMaterials.Where(c => c.PoNo == poNo && c.LineNo == lineNo && !c.IsDeleted).ToListAsync();
        if (registered && PendingCostInputs(_db, po.Id, poLine, consigns)) throw new InvalidOperationException("E-PUR-078");

        var processingFee = poLine.UnitPrice * finishedQty;                 // ① 加工费（PO 行单价 × 成品数）
        var consignCost = consigns.Sum(c => c.ConsignQty * c.ConsignUnitCost); // ② 支給材成本（并入非另付）
        var finishedCost = processingFee + consignCost;                    // 成品成本 = 加工费 + 支給材成本

        var request = new SubcontractCostDto
        {
            Admission = registered ? new CostAdmission(this, po, poLine, consigns, finishedQty, _clock.GetLocalNow().DateTime) : null,
            PoNo = registered ? po.PoNo : poNo,
            LineNo = lineNo,
            FinishedItemId = poLine.ItemId,
            FinishedQty = finishedQty,
            ProcessingFee = processingFee,
            ConsignCost = consignCost,
            FinishedCost = finishedCost,
        };
        FinCostResult posted;
        _currentCost = request;
        try
        {
            posted = request.Admission is { } admission
                ? await PostRegisteredCost(request, admission, userName)
                : await _finCost.PostSubcontractCostAsync(request, userName);
        }
        finally { _currentCost = null; }
        if (!posted.Ok) throw new InvalidOperationException("E-PUR-078");

        return new SubcontractCostResult
        {
            ProcessingFee = processingFee,
            ConsignCost = consignCost,
            FinishedCost = finishedCost,
            CostVoucherNo = posted.CostVoucherNo,
        };
    }

    private async Task<FinCostResult> PostRegisteredCost(SubcontractCostDto request, CostAdmission admission, string? userName)
    {
        var transaction = _db.Database.CurrentTransaction!;
        const string point = "subcontract_cost_post";
        var previous = await FinCostServiceAdapter.ExistingVoucher(_db, request);
        var snapshot = _db.ChangeTracker.Entries().ToDictionary(entry => entry.Entity, entry => new
        {
            entry.State,
            Current = entry.CurrentValues.Clone(),
            Original = entry.OriginalValues.Clone(),
            Modified = entry.Properties.Where(property => property.IsModified).Select(property => property.Metadata.Name).ToArray(),
        }, ReferenceEqualityComparer.Instance);

        await transaction.CreateSavepointAsync(point);
        var accepted = false;
        try
        {
            var posted = await _finCost.PostSubcontractCostAsync(request, userName);
            if (!posted.Ok || !await admission.Verify(_db, request)) return FinCostResult.Fail("E-PUR-078");
            var journal = await FinCostServiceAdapter.VerifiedVoucher(_db, request, previous, posted.CostVoucherNo);
            accepted = journal is not null && !admission.HasPendingInputs(_db) &&
                !FinCostServiceAdapter.PendingEffect(_db, journal, admission.Posting?.Origin.RuleId);
            return accepted ? posted : FinCostResult.Fail("E-PUR-078");
        }
        finally
        {
            if (!accepted)
            {
                await transaction.RollbackToSavepointAsync(point);
                foreach (var entry in _db.ChangeTracker.Entries().ToArray())
                    if (!snapshot.ContainsKey(entry.Entity)) entry.State = EntityState.Detached;
                foreach (var (entity, saved) in snapshot)
                {
                    var entry = _db.Entry(entity);
                    entry.CurrentValues.SetValues(saved.Current);
                    entry.OriginalValues.SetValues(saved.Original);
                    entry.State = saved.State;
                    if (saved.State == EntityState.Modified)
                        foreach (var property in entry.Properties)
                            property.IsModified = saved.Modified.Contains(property.Metadata.Name, StringComparer.Ordinal);
                }
            }
            await transaction.ReleaseSavepointAsync(point);
        }
    }

    /// <inheritdoc />
    public async Task<ConsignReconcileResult> ReconcileConsignAsync(string poNo, int lineNo, decimal finishedQty, decimal tolerancePct, string? userName)
    {
        if (finishedQty <= 0) throw new InvalidOperationException("E-PUR-077"); // 成品数量须>0

        var po = await _db.PurchaseOrders.FirstOrDefaultAsync(p => p.PoNo == poNo && !p.IsDeleted)
                 ?? throw new InvalidOperationException("E-PUR-071");   // 外注 PO 不存在
        if (po.Type != SubcontractPoType) throw new InvalidOperationException("E-PUR-072"); // 非外注 PO（Type≠2）

        var poLine = await _db.PurchaseOrderLines
            .FirstOrDefaultAsync(l => l.PoNo == poNo && l.LineNo == lineNo && !l.IsDeleted && l.Status != 9)
            ?? throw new InvalidOperationException("E-PUR-073");        // 外注成品行不存在
        if (poLine.Qty <= 0) throw new InvalidOperationException("E-PUR-079"); // 计划成品数为 0，无法反推单耗

        var consigns = await _db.PoConsignMaterials
            .Where(c => c.PoNo == poNo && c.LineNo == lineNo && !c.IsDeleted)
            .OrderBy(c => c.ConsignItemId).ToListAsync();

        var tol = tolerancePct < 0 ? 0m : tolerancePct;
        var lines = new List<ConsignReconcileLine>();
        var hasAnomaly = false;
        foreach (var c in consigns)
        {
            // 单耗 = 计划应发 ÷ 计划成品数；应耗 = 单耗 × 实收成品数（成品反推）
            var unitUsage = c.ConsignQty / poLine.Qty;
            var expected = unitUsage * finishedQty;
            var variance = c.IssuedQty - expected;               // 正=多发（含合理损耗）
            var allowed = expected * tol;
            var anomaly = variance > allowed;                    // 多领超损耗 → 私吞/多领未用
            if (anomaly) hasAnomaly = true;

            lines.Add(new ConsignReconcileLine
            {
                ConsignItemId = c.ConsignItemId,
                IssuedQty = c.IssuedQty,
                ExpectedQty = expected,
                Variance = variance,
                AllowedVariance = allowed,
                IsAnomaly = anomaly,
            });
        }

        return new ConsignReconcileResult
        {
            PoNo = poNo,
            LineNo = lineNo,
            FinishedQty = finishedQty,
            TolerancePct = tol,
            HasAnomaly = hasAnomaly,
            Lines = lines,
        };
    }
}
