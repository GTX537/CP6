using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Entity.DomainModels;
using CP6.Entity.DomainModels.Mes;
using CP6.Entity.DomainModels.Wms;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Wms;

/// <summary>
/// 出庫サービス実装。
/// </summary>
/// <remarks>
/// 仕様書 §6 §9。
/// 採番 OUT = 出庫指示、PKG = 出荷梱包。
/// FIFO + 期限優先 引当：Stock を ReceiveDate ASC, ExpiryDate ASC で抽出して順次採用。
/// 第一版では 1 明細 = 1 ロット の引当に限定（単一 Stock 行で必要量を確保できないと例外）。
/// </remarks>
public partial class OutboundService : IOutboundService
{
    private readonly CP6Context _db;
    private readonly IWmsSequenceService _seq;
    private readonly IStockMovementService _stock;
    private readonly IWmsNotifier _notifier;
    private readonly IErpBridgeHook _erpBridge;
    private readonly IFinBridgeHook _finBridge;
    private readonly IMaterialShortageService? _shortage;
    private readonly IMaterialShortageNotifier? _shortageNotifier;
    private readonly IOutboundRoutingService? _routing;

    private readonly OperationsOwnerV1? _owner;
    private const string OrderPrefix = "OUT";
    private const string PackagePrefix = "PKG";

    public OutboundService(
        CP6Context db,
        IWmsSequenceService seq,
        IStockMovementService stock,
        IWmsNotifier? notifier = null,
        IErpBridgeHook? erpBridge = null,
        IMaterialShortageService? shortage = null,
        IMaterialShortageNotifier? shortageNotifier = null,
        IOutboundRoutingService? routing = null,
        IFinBridgeHook? finBridge = null,
        OperationsOwnerV1? owner = null)
    {
        _owner = owner;
        _db = db;
        _seq = seq;
        _stock = stock;
        _notifier = notifier ?? new NoOpWmsNotifier();
        _erpBridge = erpBridge ?? new NoOpErpBridgeHook();
        _finBridge = finBridge ?? new NoOpFinBridgeHook();
        _shortage = shortage;
        _shortageNotifier = shortageNotifier;
        _routing = routing;
    }

    // ═══════════════════════════════════════════════════════════
    //  CRUD
    // ═══════════════════════════════════════════════════════════

    private async Task<List<OutboundOrder>> SearchOrdersCoreAsync(OutboundOrderSearchQuery q, IQueryable<OutboundOrder>? allowed = null)
    {
        var query = (allowed ?? _db.OutboundOrders.AsNoTracking()).Where(x => !x.IsDeleted);
        if (!string.IsNullOrWhiteSpace(q.OutboundNo)) query = query.Where(x => x.OutboundNo.Contains(q.OutboundNo));
        if (q.OutboundType.HasValue) query = query.Where(x => x.OutboundType == q.OutboundType.Value);
        if (q.Status.HasValue) query = query.Where(x => x.Status == q.Status.Value);
        if (!string.IsNullOrWhiteSpace(q.WorkOrderNo)) query = query.Where(x => x.WorkOrderNo == q.WorkOrderNo);
        if (!string.IsNullOrWhiteSpace(q.WebOrderNo)) query = query.Where(x => x.WebOrderNo == q.WebOrderNo);
        if (!string.IsNullOrWhiteSpace(q.CustomerCd)) query = query.Where(x => x.CustomerCd == q.CustomerCd);
        if (!string.IsNullOrWhiteSpace(q.WarehouseCd)) query = query.Where(x => x.WarehouseCd == q.WarehouseCd);
        if (q.PlannedFrom.HasValue) query = query.Where(x => x.PlannedDate >= q.PlannedFrom.Value);
        if (q.PlannedTo.HasValue) query = query.Where(x => x.PlannedDate <= q.PlannedTo.Value);

        return await query
            .OrderByDescending(x => x.PlannedDate)
            .Skip((q.Page - 1) * q.PageSize)
            .Take(q.PageSize)
            .ToListAsync();
    }

    private async Task<OutboundOrderDto?> GetOrderCoreAsync(string outboundNo)
    {
        var h = await _db.OutboundOrders.AsNoTracking()
            .FirstOrDefaultAsync(x => x.OutboundNo == outboundNo && !x.IsDeleted);
        if (h == null) return null;

        var details = await _db.OutboundOrderDetails.AsNoTracking()
            .Where(d => d.OutboundNo == outboundNo && !d.IsDeleted)
            .OrderBy(d => d.LineNo)
            .ToListAsync();

        return new OutboundOrderDto
        {
            OutboundNo = h.OutboundNo,
            OutboundType = h.OutboundType,
            WorkOrderNo = h.WorkOrderNo,
            WebOrderNo = h.WebOrderNo,
            CustomerCd = h.CustomerCd,
            CustomerName = h.CustomerName,
            WarehouseCd = h.WarehouseCd,
            PlannedDate = h.PlannedDate,
            Status = h.Status,
            Priority = h.Priority,
            ShipToAddress = h.ShipToAddress,
            CarrierCd = h.CarrierCd,
            Remarks = h.Remarks,
            Details = details.Select(d => new OutboundOrderDetailDto
            {
                LineNo = d.LineNo,
                ProductCd = d.ProductCd,
                ProductName = d.ProductName,
                RequiredQty = d.RequiredQty,
                AllocatedQty = d.AllocatedQty,
                ShippedQty = d.ShippedQty,
                LotNo = d.LotNo,
                LocationCd = d.LocationCd,
                WarehouseCd = d.WarehouseCd,
                UnitCd = d.UnitCd,
                UnitPrice = d.UnitPrice,
                AllocateTxnNo = d.AllocateTxnNo,
                ShipTxnNo = d.ShipTxnNo,
                Remarks = d.Remarks,
            }).ToList(),
        };
    }

    private async Task<string> CreateOrderCoreAsync(OutboundOrderDto dto, string? userName)
    {
        ValidateOrder(dto);
        var no = await _seq.NextAsync(OrderPrefix);
        await CreateOrderInternalAsync(no, dto, userName);
        await _db.SaveChangesAsync();
        return no;
    }

    private Task<List<OutboundOrderDetail>> CreateOrderInternalAsync(string outboundNo, OutboundOrderDto dto, string? userName)
    {
        var header = new OutboundOrder
        {
            OutboundNo = outboundNo,
            OutboundType = dto.OutboundType,
            WorkOrderNo = dto.WorkOrderNo,
            WebOrderNo = dto.WebOrderNo,
            CustomerCd = dto.CustomerCd,
            CustomerName = dto.CustomerName,
            WarehouseCd = dto.WarehouseCd,
            PlannedDate = dto.PlannedDate,
            Status = OutboundOrderStatus.Draft,
            Priority = dto.Priority == 0 ? 1 : dto.Priority,
            ShipToAddress = dto.ShipToAddress,
            CarrierCd = dto.CarrierCd,
            Remarks = dto.Remarks,
            Creator = userName,
        };
        _db.OutboundOrders.Add(header);

        var generated = new List<OutboundOrderDetail>();
        int line = 1;
        foreach (var d in dto.Details)
        {
            var detail = new OutboundOrderDetail
            {
                OutboundNo = outboundNo,
                LineNo = line++,
                ProductCd = d.ProductCd,
                ProductName = d.ProductName,
                RequiredQty = d.RequiredQty,
                UnitCd = d.UnitCd,
                UnitPrice = d.UnitPrice,
                Remarks = d.Remarks,
                Creator = userName,
            };
            _db.OutboundOrderDetails.Add(detail);
            generated.Add(detail);
        }
        return Task.FromResult(generated);
    }

    private async Task UpdateOrderCoreAsync(string outboundNo, OutboundOrderDto dto, string? userName)
    {
        var header = await _db.OutboundOrders
            .FirstOrDefaultAsync(x => x.OutboundNo == outboundNo && !x.IsDeleted)
            ?? throw new InvalidOperationException("WM-MSG-070: 出庫指示が見つかりません");

        if (header.Status != OutboundOrderStatus.Draft && header.Status != OutboundOrderStatus.Confirmed)
            throw new InvalidOperationException("WM-MSG-043: 当該ステータスでは訂正できません");

        ValidateOrder(dto);

        header.OutboundType = dto.OutboundType;
        header.WorkOrderNo = dto.WorkOrderNo;
        header.WebOrderNo = dto.WebOrderNo;
        header.CustomerCd = dto.CustomerCd;
        header.CustomerName = dto.CustomerName;
        header.WarehouseCd = dto.WarehouseCd;
        header.PlannedDate = dto.PlannedDate;
        header.Priority = dto.Priority;
        header.ShipToAddress = dto.ShipToAddress;
        header.CarrierCd = dto.CarrierCd;
        header.Remarks = dto.Remarks;
        header.Modifier = userName;
        header.ModifyDate = DateTime.Now;

        var oldDetails = await _db.OutboundOrderDetails
            .Where(d => d.OutboundNo == outboundNo).ToListAsync();
        _db.OutboundOrderDetails.RemoveRange(oldDetails);

        int line = 1;
        foreach (var d in dto.Details)
        {
            _db.OutboundOrderDetails.Add(new OutboundOrderDetail
            {
                OutboundNo = outboundNo,
                LineNo = line++,
                ProductCd = d.ProductCd,
                ProductName = d.ProductName,
                RequiredQty = d.RequiredQty,
                UnitCd = d.UnitCd,
                UnitPrice = d.UnitPrice,
                Remarks = d.Remarks,
                Creator = userName,
            });
        }

        await _db.SaveChangesAsync();
    }

    private async Task DeleteOrderCoreAsync(string outboundNo, string? userName)
    {
        var header = await _db.OutboundOrders
            .FirstOrDefaultAsync(x => x.OutboundNo == outboundNo && !x.IsDeleted)
            ?? throw new InvalidOperationException("WM-MSG-070");

        if (header.Status != OutboundOrderStatus.Draft)
            throw new InvalidOperationException("WM-MSG-043: 確定済以降は削除不可");

        header.IsDeleted = true;
        header.Modifier = userName;
        header.ModifyDate = DateTime.Now;
        await _db.SaveChangesAsync();
    }

    private async Task ConfirmOrderCoreAsync(string outboundNo, string? userName)
    {
        var header = await _db.OutboundOrders
            .FirstOrDefaultAsync(x => x.OutboundNo == outboundNo && !x.IsDeleted)
            ?? throw new InvalidOperationException("WM-MSG-070");
        if (header.Status != OutboundOrderStatus.Draft)
            throw new InvalidOperationException("WM-MSG-043: 下書きでないため確定不可");

        var detailCount = await _db.OutboundOrderDetails
            .CountAsync(d => d.OutboundNo == outboundNo && !d.IsDeleted);
        if (detailCount == 0)
            throw new InvalidOperationException("WM-MSG-020: 出庫明細が1件もありません");

        header.Status = OutboundOrderStatus.Confirmed;
        header.Modifier = userName;
        header.ModifyDate = DateTime.Now;
        await _db.SaveChangesAsync();
    }


    internal bool OwnsCancellation(CP6Context db) => ReferenceEquals(_db,db)
        && _stock is StockMovementService stock && stock.Owns(db);
    internal async Task<Guid?> CancelFromOrderAsync(string outboundNo,string userName,StockTransactionInheritanceV1 inheritance)
    {
        if(!_db.Database.IsNpgsql() || _db.Database.CurrentTransaction==null)
            throw new CP6.Core.Services.Erp.OrderPriceCorrectionException("AUTHORITY_FENCE_UNAVAILABLE",503);
        using var scope=((StockMovementService)_stock).InheritTransactions(inheritance);
        return await CancelCoreAsync(outboundNo,userName,true);
    }
    internal async Task PublishOrderCancellationAsync(string outboundNo,bool shipping,string actor,
        IReadOnlyList<StockTransaction> transactions,Guid? financeEvent)
    {
        foreach(var transaction in transactions)
            await ((StockMovementService)_stock).PublishCommittedCancellationAsync(transaction);
        if (!shipping) return;
        if (_finBridge is FinBridgeHook finance)
        {
            if (financeEvent is Guid id) await finance.ApplyCommittedShipmentAsync(id);
        }
        else await _finBridge.OnShipmentCancelledAsync(outboundNo, actor);
    }
    private async Task<Guid?> CancelCoreAsync(string outboundNo,string? userName,bool deferEffects)
    {
        var header = await _db.OutboundOrders
            .FirstOrDefaultAsync(x => x.OutboundNo == outboundNo && !x.IsDeleted)
            ?? throw new InvalidOperationException("WM-MSG-070");

        if (deferEffects && header.Status == OutboundOrderStatus.Cancelled) return null;
        if (header.Status == OutboundOrderStatus.Completed)
            throw new InvalidOperationException("WM-MSG-043: 完了済の指示は取消不可");

        // 引当済の場合は UNRSV で在庫を戻す
        if (header.Status == OutboundOrderStatus.Allocated || header.Status == OutboundOrderStatus.Picking
            || (deferEffects && header.Status == OutboundOrderStatus.PartialAllocated))
        {
            var details = await _db.OutboundOrderDetails
                .Where(d => d.OutboundNo == outboundNo && !d.IsDeleted)
                .ToListAsync();
            foreach (var d in details.Where(x => x.AllocatedQty > x.ShippedQty))
            {
                var releaseQty = d.AllocatedQty - d.ShippedQty;
                await ApplyStockFromParentAsync(new StockMovementRequest
                {
                    TxnType = WmsTxnType.UNRSV,
                    WarehouseCd = d.WarehouseCd ?? header.WarehouseCd,
                    LocationCd = d.LocationCd ?? "",
                    ProductCd = d.ProductCd,
                    LotNo = d.LotNo ?? "",
                    Qty = releaseQty,
                    UnitCd = d.UnitCd,
                    RelatedNo = outboundNo,
                    RelatedType = "OUTBOUND",
                    OperatorCd = userName,
                    Remark = $"取消による引当解除 {outboundNo}",
                });
                d.AllocatedQty -= releaseQty;
                d.Modifier = userName;
                d.ModifyDate = DateTime.Now;
            }
        }

        header.Status = OutboundOrderStatus.Cancelled;
        header.Modifier = userName;
        header.ModifyDate = DateTime.Now;
        await _db.SaveChangesAsync();

        // WMS→FIN 接缝：出荷区分の取消 → AR 红冲（幂等 ShipmentId=出庫号、best-effort）。
        //  主控裁決1：消費端は発票が無ければ Skipped で優雅に no-op するため、WMS 側から Fin テーブルを
        //  跨模块照会せず無条件点火し、発票の有無は Fin 側で判定させる（低耦合）。B.1 の Shipping 門槛と対称。
        //  現状態機では Completed（開票済の可能性あり）は取消不可のため、実質「出荷前取消」の空振り紅冲が主だが、
        //  空振りは消費端が Skipped で吸収する。紅冲失敗は取消をブロックしない（_erpBridge 先例に倣う）。
        if (deferEffects && header.OutboundType == OutboundType.Shipping && _finBridge is FinBridgeHook finance)
            return await finance.StageShipmentCancellationAsync(_db, outboundNo, userName!);
        if (!deferEffects && header.OutboundType == OutboundType.Shipping)
        {
            try { await _finBridge.OnShipmentCancelledAsync(outboundNo, userName); }
            catch { /* best-effort：紅冲失敗は取消を失敗させない */ }
        }
        return null;
    }

    // ═══════════════════════════════════════════════════════════
    //  StartPicking — Allocated → Picking 状态遷移
    // ═══════════════════════════════════════════════════════════

    private async Task StartPickingCoreAsync(string outboundNo, string? userName)
    {
        var header = await _db.OutboundOrders
            .FirstOrDefaultAsync(x => x.OutboundNo == outboundNo && !x.IsDeleted)
            ?? throw new InvalidOperationException("WM-MSG-070");

        if (header.Status != OutboundOrderStatus.Allocated)
            throw new InvalidOperationException("WM-MSG-043: 引当済でないためピッキング開始不可");

        header.Status = OutboundOrderStatus.Picking;
        header.Modifier = userName;
        header.ModifyDate = DateTime.Now;
        await _db.SaveChangesAsync();
    }

    // ═══════════════════════════════════════════════════════════
    //  Allocate（FIFO + 期限優先）
    // ═══════════════════════════════════════════════════════════

    /// <summary>
    /// 指定倉庫内で、需要量を単一ロットで賄える在庫を FEFO（期限→受入日→ロット）で 1 行探す。
    /// QC・リコール・所有者・利用可能数の各条件は従来と同一。多倉庫ルーティングの各倉庫評価で使用。
    /// </summary>
    private async Task<(Stock? Stock,string? ControlFailure)> FindCandidateStockAsync(string warehouseCd, string productCd, decimal needed,
        OperationsAccessV1? access, IQueryable<Guid>? pendingPurchasePools, CancellationToken ct)
    {
        var candidates = (access == null ? _db.Stocks : access.Stocks(_db.Stocks))
            .Where(s => s.ProductCd == productCd
                        && s.WarehouseCd == warehouseCd
                        && !s.IsDeleted
                        && !s.RecallFlag
                        && s.AvailableQty >= needed
                        && s.OwnerType == StockOwnerType.Self
                        && s.QcStatus != StockQcStatus.Failed
                        && s.QcStatus != StockQcStatus.Hold
                        // 棚卸凍結（波F）：進行中の棚卸に覆われたロケーションは引当候補から除外
                        && !_db.StockTakeDetails.Any(d => !d.IsDeleted
                            && d.WarehouseCd == s.WarehouseCd && d.LocationCd == s.LocationCd
                            && _db.StockTakes.Any(h => h.StockTakeNo == d.StockTakeNo && !h.IsDeleted
                                && (h.Status == StockTakeStatus.Counting
                                    || h.Status == StockTakeStatus.DiffReview
                                    || h.Status == StockTakeStatus.AwaitingApproval))));
        if (pendingPurchasePools != null)
            candidates = candidates.Where(stock => !pendingPurchasePools.Contains(stock.Id));
        var eligible=access==null?candidates:candidates.Where(s=>_db.Locations.Any(l=>!l.IsDeleted
            && l.WarehouseCd==s.WarehouseCd && l.LocationCd==s.LocationCd && !l.IsBlocked));
        var stock=await eligible.OrderBy(s => s.ExpiryDate ?? DateTime.MaxValue)
            .ThenBy(s => s.ReceiveDate ?? DateTime.MaxValue)
            .ThenBy(s => s.LotNo)
            .FirstOrDefaultAsync(ct);
        if(stock!=null || access==null)return(stock,null);
        // Do not turn an unknown location/control or a blocked candidate into a zero-stock assertion.
        if(await candidates.AnyAsync(s=>!_db.Locations.Any(l=>!l.IsDeleted && l.WarehouseCd==s.WarehouseCd && l.LocationCd==s.LocationCd), ct))
            return(null,"LOCATION_CONTROL_UNAVAILABLE");
        return(null,await candidates.AnyAsync(ct)?"LOCATION_OPERATION_BLOCKED":null);
    }

    private async Task AllocateCoreAsync(string outboundNo, string? userName, OperationsAccessV1? access = null,
        List<Func<Task>>? effects = null, CancellationToken ct = default)
    {
        var header = await _db.OutboundOrders
            .FirstOrDefaultAsync(x => x.OutboundNo == outboundNo && !x.IsDeleted)
            ?? throw new InvalidOperationException("WM-MSG-070");

        if (header.Status != OutboundOrderStatus.Confirmed)
            throw new InvalidOperationException("WM-MSG-043: 確定済でないため引当できません");

        var details = await _db.OutboundOrderDetails
            .Where(d => d.OutboundNo == outboundNo && !d.IsDeleted && d.AllocatedQty < d.RequiredQty)
            .OrderBy(d => d.LineNo)
            .ToListAsync();

        var pendingPurchasePools = access == null || details.Count == 0 ? null :
            StockQuantityControlV1.PendingPurchasePools(_db, await StockCommittedCutV1.Capture(_db, ct));
        var anyShortage = false;
        foreach (var d in details)
        {
            var needed = d.RequiredQty - d.AllocatedQty;
            if (needed <= 0) continue;

            // 多倉庫ルーティング（Gap 4.2 / T14）：候補倉庫を優先順に解決し、
            // 各倉庫内で FEFO（期限→受入日→ロット）で単一 Stock 行を探す。最初に賄える倉庫を採用。
            var candidateWarehouses = access!=null ? _routing switch
            {
                OutboundRoutingService routing => await routing.ResolveWithinOwnerAsync(access,header.Id,d.Id),
                NoOpOutboundRoutingService disabled => await disabled.ResolveWithinOwnerAsync(access,header.Id,d.Id),
                null => new List<string>{header.WarehouseCd},
                _ => throw new CP6.Core.Services.Erp.OrderPriceCorrectionException("AUTHORITY_FENCE_UNAVAILABLE",503)
            } : _routing != null
                ? await _routing.ResolveCandidateWarehousesAsync(
                    header.CustomerCd, d.ProductCd, header.OutboundType, header.WarehouseCd)
                : new List<string> { header.WarehouseCd };

            Stock? candidate = null;
            string? controlFailure = null;
            string chosenWarehouse = header.WarehouseCd;
            foreach (var wh in candidateWarehouses)
            {
                var choice = await FindCandidateStockAsync(wh, d.ProductCd, needed, access, pendingPurchasePools, ct);
                candidate = choice.Stock;
                if(choice.ControlFailure!=null && controlFailure!="LOCATION_CONTROL_UNAVAILABLE")controlFailure=choice.ControlFailure;
                if (candidate != null)
                {
                    chosenWarehouse = wh;
                    break;
                }
            }

            if (candidate == null)
            {
                if(controlFailure!=null)throw new CP6.Core.Services.Erp.OrderPriceCorrectionException(controlFailure,409);
                if (header.OutboundType == OutboundType.Material && _shortage != null)
                {
                    var shortage = new MaterialShortage
                    {
                        Id = Guid.NewGuid(),
                        WorkOrderNo = header.WorkOrderNo ?? "",
                        RelatedOutboundNo = outboundNo,
                        ProductCd = d.ProductCd,
                        LotNo = d.LotNo,
                        RequiredQty = needed,
                        AvailableQty = 0m,
                        DetectedAt = DateTime.UtcNow,
                        Status = MaterialShortageStatus.Open,
                        Creator = userName ?? "system",
                        CreateDate = DateTime.Now,
                    };
                    if (access != null)
                        await ((MaterialShortageService)_shortage).CreateWithinOwnerAsync(shortage, access, CancellationToken.None);
                    else await _shortage.CreateAsync(shortage);
                    if (_shortageNotifier != null)
                    {
                        if(effects == null) await _shortageNotifier.NotifyAsync(header.WorkOrderNo ?? "", d.ProductCd, needed);
                        else effects.Add(()=>_shortageNotifier.NotifyAsync(header.WorkOrderNo ?? "", d.ProductCd, needed));
                    }
                    anyShortage = true;
                    continue;
                }

                throw new InsufficientStockException(d.ProductCd, d.LotNo ?? "", needed, 0m);
            }

            if (access != null)
            {
                await access.GuardNewLocationUse(chosenWarehouse, candidate.LocationCd, ct);
                // 预留流水始终携带候选库存单价，空值也要走同一来源权限。
                var source = await access.SourceAsync(OperationsOwnerV1.Stock, ct);
                source.RequirePriceRead();
                var stockId = candidate.Id;
                if (!await source.InventoryStocks().AnyAsync(stock => stock.Id == stockId, ct))
                    throw new OrderPriceCorrectionException("OBJECT_FORBIDDEN", 403);
            }
            // 引当（RSV）— 実際に引き当てた倉庫(chosenWarehouse)で発行
            var txnNo = await ApplyStockFromParentAsync(new StockMovementRequest
            {
                TxnType = WmsTxnType.RSV,
                WarehouseCd = chosenWarehouse,
                LocationCd = candidate.LocationCd,
                ProductCd = candidate.ProductCd,
                LotNo = candidate.LotNo,
                Qty = needed,
                UnitCd = candidate.UnitCd,
                UnitPrice = candidate.UnitPrice,
                RelatedNo = outboundNo,
                RelatedType = "OUTBOUND",
                OperatorCd = userName,
                Remark = $"引当 {outboundNo} 行 {d.LineNo} @{chosenWarehouse}",
            });

            // 明細に引当結果を反映（実引当倉庫を記録 → Ship/Cancel が参照）
            d.AllocatedQty += needed;
            d.WarehouseCd = chosenWarehouse;
            d.LotNo = candidate.LotNo;
            d.LocationCd = candidate.LocationCd;
            d.UnitCd ??= candidate.UnitCd;
            d.UnitPrice ??= candidate.UnitPrice;
            d.AllocateTxnNo = txnNo;
            d.Modifier = userName;
            d.ModifyDate = DateTime.Now;
        }

        header.Status = anyShortage ? OutboundOrderStatus.PartialAllocated : OutboundOrderStatus.Allocated;
        header.Modifier = userName;
        header.ModifyDate = DateTime.Now;
        await _db.SaveChangesAsync();
    }

    // ═══════════════════════════════════════════════════════════
    //  Ship（出庫確定）
    // ═══════════════════════════════════════════════════════════

    private async Task<string?> ShipCoreAsync(string outboundNo, ShipRequest req, string? userName,
        List<Func<Task>>? effects = null, CancellationToken ct = default)
    {
        var header = await _db.OutboundOrders
            .FirstOrDefaultAsync(x => x.OutboundNo == outboundNo && !x.IsDeleted)
            ?? throw new InvalidOperationException("WM-MSG-070");

        if (header.Status != OutboundOrderStatus.Allocated && header.Status != OutboundOrderStatus.Picking)
            throw new InvalidOperationException("WM-MSG-043: 引当済 or ピッキング中のみ出庫確定可");

        var details = await _db.OutboundOrderDetails
            .Where(d => d.OutboundNo == outboundNo && !d.IsDeleted && d.ShippedQty < d.AllocatedQty)
            .OrderBy(d => d.LineNo)
            .ToListAsync();

        if (details.Count == 0)
            throw new InvalidOperationException("WM-MSG-041: 出庫対象明細がありません");

        // 今回出荷数のスナップショット（ループで ShippedQty が更新される前に確保）— FIN 自動開票の行数量に使用
        var shippedByLine = details.ToDictionary(d => d.LineNo, d => d.AllocatedQty - d.ShippedQty);
        var nativeFinance = effects is not null ? _finBridge as FinBridgeHook : null;
        // 原生财务意图在同一事务内保存。先取得可用售价，再扣减库存。
        var nativeInvoice = header.OutboundType == OutboundType.Shipping && nativeFinance is not null
            ? await BuildFinInvoiceRequestAsync(header, details, shippedByLine, useOrderLineage: true, ct)
            : null;

        foreach (var d in details)
        {
            var shipQty = d.AllocatedQty - d.ShippedQty;
            if (shipQty <= 0) continue;

            // 出庫（OUT）— OUT が AllocatedQty も同時に減らすので、UNRSV は不要
            //  多倉庫ルーティング：引当時に確定した実倉庫(d.WarehouseCd)から出庫。旧データは header にフォールバック。
            var txnNo = await ApplyStockFromParentAsync(new StockMovementRequest
            {
                TxnType = WmsTxnType.OUT,
                WarehouseCd = d.WarehouseCd ?? header.WarehouseCd,
                LocationCd = d.LocationCd ?? "",
                ProductCd = d.ProductCd,
                LotNo = d.LotNo ?? "",
                Qty = shipQty,
                UnitCd = d.UnitCd,
                UnitPrice = d.UnitPrice,
                RelatedNo = outboundNo,
                RelatedType = "OUTBOUND",
                OperatorCd = userName,
                Remark = $"出庫確定 {outboundNo} 行 {d.LineNo}",
            });

            d.ShippedQty += shipQty;
            d.ShipTxnNo = txnNo;
            d.Modifier = userName;
            d.ModifyDate = DateTime.Now;
        }

        header.Status = OutboundOrderStatus.Completed;
        header.Modifier = userName;
        header.ModifyDate = DateTime.Now;

        // 出荷区分の場合は梱包レコードを作成
        string? packageNo = null;
        if (header.OutboundType == OutboundType.Shipping)
        {
            packageNo = await _seq.NextAsync(PackagePrefix);
            _db.ShippingPackages.Add(new ShippingPackage
            {
                PackageNo = packageNo,
                OutboundNo = outboundNo,
                CaseQty = req.CaseQty <= 0 ? 1 : req.CaseQty,
                TotalWeightKg = req.TotalWeightKg,
                TotalVolumeM3 = req.TotalVolumeM3,
                CarrierCd = req.CarrierCd ?? header.CarrierCd,
                TrackingNo = req.TrackingNo,
                DepartureTime = DateTime.Now,
                Remarks = req.Remarks,
                Creator = userName,
            });
        }

        var projectOrder = header.OutboundType == OutboundType.Shipping && !string.IsNullOrWhiteSpace(header.WebOrderNo);
        var nativeErp = effects is not null ? _erpBridge as ErpBridgeHook : null;
        var erpIntent = projectOrder && nativeErp is not null
            ? nativeErp.StageShipmentProjection(_db, header, userName) : (Guid?)null;

        await _db.SaveChangesAsync();

        try { if(effects==null) await _notifier.NotifyOutboundShippedAsync(outboundNo, packageNo); else effects.Add(()=>_notifier.NotifyOutboundShippedAsync(outboundNo,packageNo)); }
        catch { /* best-effort */ }

        if (erpIntent is Guid projectionId)
            effects!.Add(() => nativeErp!.ApplyCommittedShipmentProjectionAsync(projectionId));
        else if (projectOrder)
        {
            try { if(effects==null) await _erpBridge.OnShipmentConfirmedAsync(outboundNo, userName); else effects.Add(()=>_erpBridge.OnShipmentConfirmedAsync(outboundNo,userName)); }
            catch { /* Existing best-effort callback for the unowned path. */ }
        }

        // WMS→FIN 接缝：出荷区分の出庫確定 → AR 自動開票（幂等 ShipmentId=出庫号、best-effort）
        //  受注售価を優先取得し、成本は工単成本単があれば消費端が実成本へ切替、無ければ EstimatedCost 回退（0=成本凭证保留）。
        if (header.OutboundType == OutboundType.Shipping)
        {
            try
            {
                var finReq = nativeInvoice ?? await BuildFinInvoiceRequestAsync(header, details, shippedByLine);
                if (finReq.Lines.Count > 0)
                {
                    if (nativeFinance is not null)
                    {
                        var id = await nativeFinance.StageShipmentConfirmationAsync(_db, finReq, userName!);
                        effects!.Add(() => nativeFinance.ApplyCommittedShipmentAsync(id));
                    }
                    else if (effects == null) await _finBridge.OnShipmentConfirmedAsync(finReq, userName);
                    else effects.Add(() => _finBridge.OnShipmentConfirmedAsync(finReq, userName));
                }
            }
            catch when (nativeFinance is null) { /* Existing best-effort callback for the unowned path. */ }
        }

        return packageNo;
    }

    /// <summary>
    /// 使用发货数量与可用售价构造开票意图。
    /// </summary>
    private async Task<FinShipmentInvoiceRequest> BuildFinInvoiceRequestAsync(
        OutboundOrder header, List<OutboundOrderDetail> details, IReadOnlyDictionary<int, decimal> shippedByLine,
        bool useOrderLineage = false, CancellationToken ct = default)
    {
        var orderPriceByLine = useOrderLineage ? await ResolveShipmentOrderPricesAsync(header, details, ct) : null;
        var orderPriceByProduct = new Dictionary<string, decimal?>();
        if (!useOrderLineage && !string.IsNullOrWhiteSpace(header.WebOrderNo))
        {
            var ods = await _db.OrderDetails.AsNoTracking()
                .Where(d => d.WebOrderNo == header.WebOrderNo && !d.IsDeleted)
                .ToListAsync();
            orderPriceByProduct = ods
                .GroupBy(d => d.ProductCd)
                .ToDictionary(g => g.Key, g => g.Select(x => x.IndividualUnitPrice).FirstOrDefault(p => p.HasValue));
        }

        var lines = new List<FinShipmentInvoiceLine>();
        foreach (var d in details)
        {
            if (!shippedByLine.TryGetValue(d.LineNo, out var qty) || qty <= 0m) continue;

            var orderPrice = orderPriceByLine is null
                ? orderPriceByProduct.GetValueOrDefault(d.ProductCd)
                : orderPriceByLine.GetValueOrDefault(d.Id);
            var unitPrice = orderPrice ?? d.UnitPrice ?? 0m;
            lines.Add(new FinShipmentInvoiceLine { ItemId = d.ProductCd, Qty = qty, UnitPrice = unitPrice });
        }

        return new FinShipmentInvoiceRequest
        {
            ShipmentId = header.OutboundNo,   // 幂等键
            OrderId = string.IsNullOrWhiteSpace(header.WebOrderNo) ? null : header.WebOrderNo,
            WorkOrderNo = string.IsNullOrWhiteSpace(header.WorkOrderNo) ? null : header.WorkOrderNo,
            CustomerId = header.CustomerCd ?? string.Empty,
            InvoiceDate = DateTime.Today,
            DueDate = DateTime.Today,
            EstimatedCost = 0m,   // 工単成本単があれば消費端が実 FG 単位成本へ切替、無ければ成本凭证は保留（CostAmount>0 のみ計上）
            Lines = lines,
        };
    }

    private async Task<Dictionary<Guid, decimal?>> ResolveShipmentOrderPricesAsync(OutboundOrder shipment,
        List<OutboundOrderDetail> details, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(shipment.WebOrderNo)) return [];

        var bindings = await OutboundOrderLineageV1.Read(_db, shipment.OutboundNo, ct);
        // 当前订单及其明细已通过来源权限和业务锁。用原生关系取得当前行，保留数据库的业务键语义。
        var orderLines = await (from line in _db.OrderDetails.AsNoTracking()
            join order in _db.Orders.AsNoTracking() on line.WebOrderNo equals order.WebOrderNo
            where order.WebOrderNo == shipment.WebOrderNo && !line.IsDeleted
            select new { OrderId = order.Id, line.Id, line.ProductCd, line.QtyUnit, line.IndividualUnitPrice }).ToArrayAsync(ct);
        var byId = orderLines.ToDictionary(line => line.Id);
        var byProduct = orderLines.ToLookup(line => line.ProductCd);
        var prices = new Dictionary<Guid, decimal?>();
        foreach (var detail in details)
        {
            if (bindings.TryGetValue(detail.Id, out var origin))
            {
                if (!byId.TryGetValue(origin.OrderLineId, out var line) || line.OrderId != origin.OrderId
                    || line.ProductCd != origin.ProductCode || detail.ProductCd != origin.ProductCode
                    || line.QtyUnit != origin.QuantityUnit)
                    throw new OrderPriceCorrectionException("SHIPMENT_INVOICE_SOURCE_UNAVAILABLE", 409);
                prices[detail.Id] = line.IndividualUnitPrice ?? detail.UnitPrice
                    ?? throw new OrderPriceCorrectionException("SHIPMENT_INVOICE_SOURCE_UNAVAILABLE", 409);
                continue;
            }

            // 历史或手工关联缺少原生行绑定时，只能复用没有歧义的已有售价。
            var candidates = byProduct[detail.ProductCd].Select(line => line.IndividualUnitPrice).Distinct().ToArray();
            if (candidates.Length > 1)
                throw new OrderPriceCorrectionException("SHIPMENT_INVOICE_SOURCE_AMBIGUOUS", 409);
            prices[detail.Id] = candidates.SingleOrDefault();
        }

        return prices;
    }

    // ═══════════════════════════════════════════════════════════
    //  自動展開
    // ═══════════════════════════════════════════════════════════

    private async Task<string> CreateFromWorkOrderCoreAsync(string workOrderNo, string? userName, bool owned = false)
    {
        // 二重生成防止
        var existing = await _db.OutboundOrders
            .Where(x => x.WorkOrderNo == workOrderNo && !x.IsDeleted && x.Status != OutboundOrderStatus.Cancelled)
            .FirstOrDefaultAsync();
        if (existing != null && owned)
            throw new CP6.Core.Services.Erp.OrderPriceCorrectionException("OUTBOUND_SOURCE_ALREADY_GENERATED",409);
        if (existing != null)
            throw new InvalidOperationException($"WM-MSG-043: 既に該当指図 [{workOrderNo}] の材料出庫指示 [{existing.OutboundNo}] が生成されています");

        var wo = await _db.WorkOrders.AsNoTracking()
            .FirstOrDefaultAsync(x => x.WorkOrderNo == workOrderNo && !x.IsDeleted)
            ?? throw new InvalidOperationException($"指図 [{workOrderNo}] が見つかりません");

        var materials = await _db.WorkOrderMaterials.AsNoTracking()
            .Where(m => m.WorkOrderNo == workOrderNo && !m.IsDeleted)
            .OrderBy(m => m.SortOrder)
            .ToListAsync();

        if (materials.Count == 0)
            throw new InvalidOperationException($"指図 [{workOrderNo}] に必要材料が登録されていません");

        var no = await _seq.NextAsync(OrderPrefix);
        var dto = new OutboundOrderDto
        {
            OutboundType = OutboundType.Material,
            WorkOrderNo = workOrderNo,
            WarehouseCd = "W01", // 既定原材料倉庫。本来は ProductMaster.DefaultRawMaterialWarehouse などから取得
            PlannedDate = wo.PlanStartDate?.Date ?? DateTime.Today,
            Priority = wo.Priority == 0 ? 1 : wo.Priority,
            Remarks = $"製造指図 {workOrderNo} 自動展開",
            Details = materials.Select((m, i) => new OutboundOrderDetailDto
            {
                LineNo = i + 1,
                ProductCd = m.MaterialCd,
                ProductName = m.MaterialName,
                RequiredQty = m.PlanQty ?? 0,
                UnitCd = m.Unit,
                Remarks = m.Remarks,
            }).ToList(),
        };
        await CreateOrderInternalAsync(no, dto, userName);
        await _db.SaveChangesAsync();
        return no;
    }

    private async Task<string> CreateFromOrderCoreAsync(string webOrderNo, string? userName, bool owned = false)
    {
        var existing = await _db.OutboundOrders
            .Where(x => x.WebOrderNo == webOrderNo && !x.IsDeleted && x.Status != OutboundOrderStatus.Cancelled)
            .FirstOrDefaultAsync();
        if (existing != null && owned)
            throw new CP6.Core.Services.Erp.OrderPriceCorrectionException("OUTBOUND_SOURCE_ALREADY_GENERATED",409);
        if (existing != null)
            throw new InvalidOperationException($"WM-MSG-043: 既に該当受注 [{webOrderNo}] の出荷指示 [{existing.OutboundNo}] が生成されています");

        var order = await _db.Orders.AsNoTracking()
            .FirstOrDefaultAsync(x => x.WebOrderNo == webOrderNo && !x.IsDeleted)
            ?? throw new InvalidOperationException($"受注 [{webOrderNo}] が見つかりません");

        var orderDetails = await _db.OrderDetails.AsNoTracking()
            .Where(d => d.WebOrderNo == webOrderNo && !d.IsDeleted)
            .OrderBy(d => d.WebOrderDetailNo)
            .ToListAsync();

        if (orderDetails.Count == 0)
            throw new InvalidOperationException($"受注 [{webOrderNo}] に明細がありません");

        var no = await _seq.NextAsync(OrderPrefix);
        var dto = new OutboundOrderDto
        {
            OutboundType = OutboundType.Shipping,
            WebOrderNo = webOrderNo,
            CustomerCd = order.CustomerCd,
            CustomerName = null, // 必要なら BP マスタから取得
            WarehouseCd = "W01", // 既定完成品倉庫
            PlannedDate = DateTime.Today,
            Priority = 1,
            Remarks = $"受注 {webOrderNo} 自動展開",
            Details = orderDetails.Select((d, i) => new OutboundOrderDetailDto
            {
                LineNo = i + 1,
                ProductCd = d.ProductCd,
                RequiredQty = d.Quantity ?? 0,
                UnitCd = owned ? d.QtyUnit : d.UnitPriceUnit,
                UnitPrice = d.IndividualUnitPrice,
            }).ToList(),
        };
        var generated = await CreateOrderInternalAsync(no, dto, userName);
        await _db.SaveChangesAsync();
        if (owned) await OutboundOrderLineageV1.Capture(_db, order, orderDetails, generated);
        return no;
    }

    // ═══════════════════════════════════════════════════════════
    //  バリデーション
    // ═══════════════════════════════════════════════════════════

    private static void ValidateOrder(OutboundOrderDto dto)
    {
        if (string.IsNullOrWhiteSpace(dto.WarehouseCd))
            throw new InvalidOperationException("出庫倉庫CDは必須です");
        if (dto.Details.Count == 0)
            throw new InvalidOperationException("WM-MSG-020: 出庫明細が1件もありません");
        for (int i = 0; i < dto.Details.Count; i++)
        {
            var d = dto.Details[i];
            if (string.IsNullOrWhiteSpace(d.ProductCd))
                throw new InvalidOperationException($"行 {i + 1}: 製品CDが未入力です");
            if (d.RequiredQty <= 0)
                throw new InvalidOperationException($"WM-MSG-021: 行 {i + 1}: 必要数量は0より大きい値を入力してください");
        }
    }
    private Task<string> ApplyStockFromParentAsync(StockMovementRequest request)
        => _db.Database.IsNpgsql()
            ? ((StockMovementService)_stock).ApplyWithinOwnerAsync(request)
            : _stock.ApplyAsync(request);
}
