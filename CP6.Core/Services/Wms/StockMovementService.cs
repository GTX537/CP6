using CP6.Core.EFDbContext;
using CP6.Core.Persistence.Tenancy;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Integration;
using CP6.Entity.DomainModels.Wms;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace CP6.Core.Services.Wms;

/// <summary>
/// 在庫移動サービス実装。
/// </summary>
/// <remarks>
/// 仕様書 §13.3 ApplyAsync 実装。
/// 1) BeginTransaction → 2) 対象 Stock SELECT (no-tracking) → 3) AllowNegative チェック
/// → 4) Stock 更新（RowVersion で楽観ロック） → 5) StockTransaction INSERT → 6) Commit。
///
/// 並行安全：DbUpdateConcurrencyException が出たら呼び出し側でリトライ。
/// EF Core の InMemory プロバイダはトランザクション・RowVersion を限定的にのみサポートするため、
/// 単体テストでは AllowNegative 判定など論理レベルのみ検証する。
/// </remarks>
public partial class StockMovementService : IStockMovementService
{
    private readonly CP6Context _db;
    private readonly IWmsSequenceService _seq;
    private readonly IWmsNotifier _notifier;
    private readonly IStockFinBridge _finBridge;
    private readonly OperationsOwnerV1? _owner;
    private readonly TenantStockReadStore? _tenantStorage;
    private const string TxnPrefix = "TXN";

    public StockMovementService(CP6Context db, IWmsSequenceService seq, IWmsNotifier? notifier = null,
        IStockFinBridge? finBridge = null, OperationsOwnerV1? owner = null)
        : this(db, seq, notifier, finBridge, owner, null) { }

    internal StockMovementService(CP6Context db, IWmsSequenceService seq, IWmsNotifier? notifier,
        IStockFinBridge? finBridge, OperationsOwnerV1? owner, TenantStockReadStore? tenantStorage)
    {
        _db = db;
        _owner = owner;
        _tenantStorage = tenantStorage;
        _seq = seq;
        _notifier = notifier ?? new NoOpWmsNotifier();
        _finBridge = finBridge ?? new NoOpStockFinBridge();
    }

    internal bool Owns(CP6Context db) => ReferenceEquals(_db,db)
        && _seq is WmsSequenceService sequence && sequence.Owns(db);
    internal async Task PublishCommittedCancellationAsync(StockTransaction transaction)
    {
        await PublishStockFinanceAsync(transaction);
        try { await _notifier.NotifyStockChangedAsync(new StockChangedEvent { TxnNo=transaction.TxnNo,TxnType=transaction.TxnType,TxnAt=transaction.TxnDateTime,WarehouseCd=transaction.WarehouseCd,LocationCd=transaction.LocationCd,ProductCd=transaction.ProductCd,LotNo=transaction.LotNo,Qty=transaction.Qty,RelatedNo=transaction.RelatedNo,OperatorCd=transaction.OperatorCd }); } catch { /* existing best-effort notification */ }
    }

    private async Task PublishStockFinanceAsync(StockTransaction transaction)
    {
        try
        {
            if (_finBridge is not StockFinBridge finance || !await finance.TryProcessCommittedStockMoveAsync(transaction.Id))
                await _finBridge.OnStockMovedAsync(transaction, transaction.RelatedType ?? "", transaction.OperatorCd);
        }
        catch { /* existing best-effort bridge */ }
    }

    private Task<string> ApplyCoreAsync(StockMovementRequest req, CancellationToken ct = default)
        => ApplyInternalAsync(req, publishWhenCommitted: true, ct);

    private async Task<string> ApplyInternalAsync(
        StockMovementRequest req,
        bool publishWhenCommitted,
        CancellationToken ct, bool stockTakeApproval = false, MoveStockMetadata? moveMetadata = null, bool preserveReservations = false,
        StockKernel.StockPostingPoolWriterV1? posting = null)
    {
        Validate(req);

        // 棚卸凍結ガード（波F）：進行中の棚卸（Counting/DiffReview/AwaitingApproval）が対象ロケーションを
        // 覆っている間は物理数を動かす移動（IN/OUT/MOVE/ADJ）を拒否し、カウント基準の正確性を保護する。
        // 豁免は「棚卸承認自身の差異調整」＝ ADJ かつ RelatedType=="STOCKTAKE" のみ（A.2 前提：ADJ で账实を収束）。
        // 効期核銷（EXPIRY_DISPOSE）・RMA 調整等の他 ADJ は快照 BookQty を狂わせるため同様に拒否
        //（判別子は StockFinBridge の (TxnType,RelatedType) 帰属フィルタと同源）。
        // RSV/UNRSV は引当のみで物理数を動かさないため凍結対象外。
        // 反冲（OUT/ISSUE, AllowNegativeOverride）も凍結ロケーションでは拒否＝盘点基线正确性优先
        //（反冲は best-effort：呼出側 C.1/C.2 の二重闸が吞错＋归集跳过で吸収し後補償可能）。
        var isStockTakeAdj = stockTakeApproval || (!_db.Database.IsNpgsql() && req.TxnType == WmsTxnType.ADJ && req.RelatedType == "STOCKTAKE");
        if (!isStockTakeAdj
            && (req.TxnType is WmsTxnType.IN or WmsTxnType.OUT or WmsTxnType.MOVE or WmsTxnType.ADJ)
            && await IsLocationFrozenAsync(req.WarehouseCd, req.LocationCd, ct))
        {
            throw new InvalidOperationException(
                $"WM-MSG-304: 棚卸進行中のロケーション（{req.WarehouseCd} / {req.LocationCd}）は入出庫できません");
        }

        // SQL Server のみトランザクションを張る（InMemory は SupportsTransactions=false）
        IDbContextTransaction? tx = null;
        var isInMemory = _db.Database.ProviderName == "Microsoft.EntityFrameworkCore.InMemory";
        var hasAmbientTransaction = _db.Database.CurrentTransaction != null;
        if (!isInMemory && !hasAmbientTransaction)
        {
            tx = await _db.Database.BeginTransactionAsync(ct);
        }

        try
        {
            // 在庫行を取得 or 新規（業務 UK で一意）
            var stock = await _db.Stocks
                .FirstOrDefaultAsync(s =>
                    s.WarehouseCd == req.WarehouseCd &&
                    s.LocationCd == req.LocationCd &&
                    s.ProductCd == req.ProductCd &&
                    s.LotNo == req.LotNo &&
                    !s.IsDeleted, ct);

            if (stock == null)
            {
                stock = NewStock(req,moveMetadata);
                _db.Stocks.Add(stock);
            }

            if(posting==null && _db.Database.IsNpgsql() && stock.Id!=Guid.Empty &&
                (req.TxnType is WmsTxnType.RSV or WmsTxnType.UNRSV or WmsTxnType.OUT ||
                 req.TxnType is WmsTxnType.MOVE or WmsTxnType.ADJ && req.Qty<0))
                await Reservations.ReservationUseGateV1.CheckLegacyRow(_db,stock.Id,ct);
            var binding=_db.Database.IsNpgsql()?await InheritanceAccess.BeginStockTransaction(stock,ct):null;

            // 在庫数の更新（種別毎にロジック分岐）
            if (posting is { AllocationDelta: not 0 } admitted && req.TxnType is not (WmsTxnType.RSV or WmsTxnType.UNRSV))
                stock.AllocatedQty+=admitted.AllocationDelta;
            ApplyDelta(stock, req, preserveReservations);

            // マイナス在庫チェック（AllowNegative=true の倉庫、または要求で明示的に上書きされた場合は除外）
            var allowNegative = req.AllowNegativeOverride || (await _db.Warehouses
                .Where(w => w.WarehouseCd == req.WarehouseCd && !w.IsDeleted)
                .Select(w => (bool?)w.AllowNegative)
                .FirstOrDefaultAsync(ct) ?? false);

            if (!allowNegative)
            {
                if (stock.PhysicalQty < 0)
                    throw new InsufficientStockException(req.ProductCd, req.LotNo, req.Qty, stock.PhysicalQty + req.Qty);
                if (stock.AvailableQty < 0)
                    throw new InsufficientStockException(req.ProductCd, req.LotNo, req.Qty, stock.AvailableQty + req.Qty);
            }

            stock.Modifier = req.OperatorCd;
            stock.ModifyDate = DateTime.Now;

            // トランザクション履歴を INSERT
            var txnNo = await _seq.NextAsync(TxnPrefix, DateTime.Today);
            var txn = new StockTransaction
            {
                Id = binding?.TransactionId ?? Guid.NewGuid(),
                TxnNo = txnNo,
                TxnType = req.TxnType,
                TxnDateTime = DateTime.Now,
                WarehouseCd = req.WarehouseCd,
                LocationCd = req.LocationCd,
                ProductCd = req.ProductCd,
                LotNo = req.LotNo,
                Qty = req.Qty,
                UnitCd = req.UnitCd,
                UnitPrice = req.UnitPrice,
                RelatedNo = req.RelatedNo,
                RelatedType = req.RelatedType,
                OperatorCd = req.OperatorCd,
                Remark = req.Remark,
                OwnerType = req.OwnerType,
                OwnerCd = req.OwnerCd,
                PaperRollNo = req.PaperRollNo,
                Creator = req.OperatorCd,
            };
            _db.StockTransactions.Add(txn);

            await _db.SaveChangesAsync(ct);
            if (_db.Database.IsNpgsql()) await StockMovementSequenceV1.Record(_db,stock.Id,txn.Id,ct);
            if (posting!=null) await posting.Record(_db,stock,txn,ct);
            if(binding!=null)await InheritanceAccess.CompleteStockTransaction(binding,ct);
            if (_db.Database.IsNpgsql() && _finBridge is StockFinBridge finance)
                await finance.StageStockMoveAsync(_db, txn, ct);
            if (tx != null) await tx.CommitAsync(ct);
            var canPublishNow = publishWhenCommitted && (tx != null || isInMemory);

            // WMS→Fin 库存过账桥点火（best-effort、commit 之后・通知の前、失敗しても在庫移動は成功扱い）。
            // 実際に過账するか否かは桥内の (TxnType,RelatedType) 帰属フィルタが判定（採購入庫/盘盈亏/报废のみ）。
            if (canPublishNow) await PublishStockFinanceAsync(txn);

            // SignalR リアルタイム通知（best-effort、失敗しても本処理は成功扱い）
            if (canPublishNow) try
            {
                await PublishStockChangedAsync(txnNo, req, txn.TxnDateTime);
            }
            catch { /* notifier failure must not break stock movement */ }

            return txnNo;
        }
        catch
        {
            if (tx != null) await tx.RollbackAsync(ct);
            throw;
        }
        finally
        {
            if (tx != null) await tx.DisposeAsync();
        }
    }

    private async Task<(string OutTxnNo, string InTxnNo)> MoveCoreAsync(StockMoveRequest req, CancellationToken ct = default)
    {
        if (req.Qty <= 0)
            throw new ArgumentException("WM-MSG-011: 移動数量は0より大きい値を指定してください。");
        if (string.Equals(req.FromLocationCd, req.ToLocationCd, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("WM-MSG-010: 移動先は移動元と異なるロケーションを指定してください。");

        // 棚卸凍結の双端予検（波F）：MOVE 两腿加入同一事务；先预检目标库位，
        // 避免完成事务在第二腿才发现冻结并做无谓回滚。
        // 腿1発行前に移動先の凍結を先読みして早期拒否する（移動元は腿1の ApplyAsync 内ガードが検査）。
        // TOCTOU（予検通過後に凍結開始）は残るが、窓は極小かつ StartCountAsync 時点の快照 BookQty が
        // 腿2前の在庫を反映するため棚卸収束は破れない。
        if (await IsLocationFrozenAsync(req.WarehouseCd, req.ToLocationCd, ct))
        {
            throw new InvalidOperationException(
                $"WM-MSG-304: 棚卸進行中のロケーション（{req.WarehouseCd} / {req.ToLocationCd}）は入出庫できません");
        }

        IDbContextTransaction? tx = null;
        var isInMemory = _db.Database.ProviderName == "Microsoft.EntityFrameworkCore.InMemory";
        var hasAmbientTransaction = _db.Database.CurrentTransaction != null;
        if (!isInMemory && !hasAmbientTransaction)
            tx = await _db.Database.BeginTransactionAsync(ct);

        // 源 OUT 側：物理在庫を減らす（StockTransaction には MOVE 種別 + Qty=-X で記録）
        var outRequest = new StockMovementRequest
        {
            TxnType = WmsTxnType.MOVE,
            WarehouseCd = req.WarehouseCd,
            LocationCd = req.FromLocationCd,
            ProductCd = req.ProductCd,
            LotNo = req.LotNo,
            Qty = -req.Qty,
            OperatorCd = req.OperatorCd,
            Remark = req.Remark ?? $"MOVE → {req.ToLocationCd}",
            RelatedType = "MOVE",
        };

        // 先 IN 側：物理在庫を増やす（Qty=+X で記録）
        var inRequest = new StockMovementRequest
        {
            TxnType = WmsTxnType.MOVE,
            WarehouseCd = req.WarehouseCd,
            LocationCd = req.ToLocationCd,
            ProductCd = req.ProductCd,
            LotNo = req.LotNo,
            Qty = req.Qty,
            OperatorCd = req.OperatorCd,
            Remark = req.Remark ?? $"MOVE ← {req.FromLocationCd}",
            RelatedType = "MOVE",
        };

        try
        {
            // PostgreSQL public entry points hold the Owner's stock table fence for this entire transaction.
            // MOVE changes location, never custody, valuation, units or quality. Keep these server-derived
            // fields out of the public request so existing v1 canonical input/replay bytes stay unchanged.
            var metadata = await ReadMoveMetadataAsync(req, ct);
            metadata.CopyTo(outRequest);
            metadata.CopyTo(inRequest);
            var outNo = await ApplyInternalAsync(outRequest, publishWhenCommitted: false, ct, moveMetadata: metadata);
            inRequest.RelatedNo = outNo;
            var inNo = await ApplyInternalAsync(inRequest, publishWhenCommitted: false, ct, moveMetadata: metadata);
            if (tx != null) await tx.CommitAsync(ct);

            // When this method owns the transaction boundary, publish only after
            // both legs commit.  An ambient caller publishes after its own commit.
            if (tx != null || (isInMemory && !hasAmbientTransaction))
            {
                try
                {
                    await PublishStockChangedAsync(outNo, outRequest);
                    await PublishStockChangedAsync(inNo, inRequest);
                }
                catch { /* notifier failure must not break a committed MOVE */ }
            }

            return (outNo, inNo);
        }
        catch
        {
            if (tx != null) await tx.RollbackAsync(ct);
            throw;
        }
        finally
        {
            if (tx != null) await tx.DisposeAsync();
        }
    }

    // ───────── 内部ヘルパー ─────────

    private Task PublishStockChangedAsync(
        string txnNo,
        StockMovementRequest req,
        DateTime? txnAt = null)
        => _notifier.NotifyStockChangedAsync(new StockChangedEvent
        {
            TxnNo = txnNo,
            TxnType = req.TxnType,
            TxnAt = txnAt ?? DateTime.Now,
            WarehouseCd = req.WarehouseCd,
            LocationCd = req.LocationCd,
            ProductCd = req.ProductCd,
            LotNo = req.LotNo,
            Qty = req.Qty,
            RelatedNo = req.RelatedNo,
            OperatorCd = req.OperatorCd,
        });

    /// <summary>
    /// 指定ロケーションが進行中の棚卸（Counting/DiffReview/AwaitingApproval）に覆われ、凍結中かを判定する（波F）。
    /// カバレッジ粒度 = StockTakeDetail（倉庫＋ロケーション）。承認（ApproveAndApplyAsync）or 取消（CancelAsync）で
    /// ヘッダ状態が Completed/Cancelled へ遷移すれば、活性单クエリが空になり自然解凍される（状態の巻き戻し書込は不要）。
    /// 性能：AnyAsync による存在判定のみ（等値条件でインデックス親和）。ApplyAsync 1 件あたり物理入出庫時に最小 1 クエリ。
    /// </summary>
    private Task<bool> IsLocationFrozenAsync(string warehouseCd, string locationCd, CancellationToken ct = default)
    {
        var active = _db.StockTakes.Where(h => !h.IsDeleted && (h.Status == StockTakeStatus.Counting
            || h.Status == StockTakeStatus.DiffReview || h.Status == StockTakeStatus.AwaitingApproval))
            .Select(h => h.StockTakeNo);
        return _db.StockTakeDetails.AnyAsync(d => !d.IsDeleted && d.WarehouseCd == warehouseCd
            && d.LocationCd == locationCd && active.Contains(d.StockTakeNo), ct);
    }

    private static void Validate(StockMovementRequest req)
    {
        if (string.IsNullOrWhiteSpace(req.TxnType))
            throw new ArgumentException("TxnType is required.");
        if (string.IsNullOrWhiteSpace(req.WarehouseCd))
            throw new ArgumentException("WarehouseCd is required.");
        if (string.IsNullOrWhiteSpace(req.LocationCd))
            throw new ArgumentException("LocationCd is required.");
        if (string.IsNullOrWhiteSpace(req.ProductCd))
            throw new ArgumentException("ProductCd is required.");
        if (req.LotNo == null)
            throw new ArgumentException("LotNo cannot be null (use empty string for no-lot).");
        if (req.Qty == 0 && req.TxnType != WmsTxnType.ADJ)
            throw new ArgumentException("WM-MSG-031: 数量は0以外を指定してください。");
        // IN/OUT/RSV/UNRSV は正数のみ（負数で逆操作を不可、誤用防止）
        var requirePositive = req.TxnType is WmsTxnType.IN or WmsTxnType.OUT
                                          or WmsTxnType.RSV or WmsTxnType.UNRSV;
        if (requirePositive && req.Qty <= 0)
            throw new ArgumentException("WM-MSG-021: 数量は0より大きい値を入力してください。");
    }

    /// <summary>種別ごとに Stock の数量列を増減する</summary>
    private static void ApplyDelta(Stock stock, StockMovementRequest req, bool preserveReservations = false)
    {
        switch (req.TxnType)
        {
            case WmsTxnType.IN:
                stock.PhysicalQty += req.Qty;
                break;
            case WmsTxnType.OUT:
                stock.PhysicalQty -= req.Qty;
                if (!preserveReservations) stock.AllocatedQty = Math.Max(0m, stock.AllocatedQty - req.Qty);
                break;
            case WmsTxnType.MOVE:
                // MoveAsync 経由：源 OUT=Qty<0 / 先 IN=Qty>0 を符号で表現
                stock.PhysicalQty += req.Qty;
                if (req.Qty < 0 && !preserveReservations)
                    stock.AllocatedQty = Math.Max(0m, stock.AllocatedQty + req.Qty);
                break;
            case WmsTxnType.ADJ:
                // 棚卸差異等、符号付き差分（+/-）
                stock.PhysicalQty += req.Qty;
                break;
            case WmsTxnType.RSV:
                stock.AllocatedQty += req.Qty;
                break;
            case WmsTxnType.UNRSV:
                stock.AllocatedQty = Math.Max(0m, stock.AllocatedQty - req.Qty);
                break;
            default:
                throw new ArgumentException($"Unsupported TxnType: {req.TxnType}");
        }
        stock.AvailableQty = stock.PhysicalQty - stock.AllocatedQty;
    }
}
