using System.Globalization;
using System.Text.Json;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms.Reservations;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Entity.DomainModels.Wms;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.RmaFormalStoreV1;

namespace CP6.Core.Services.Wms;

public partial class StockMovementService
{
    internal async Task<StockControlReceiptV1> ReadSourceActionWithinOwnerAsync(OperationsAccessV1 parent,IStockControlSourceV1 provider,
        Guid command,CancellationToken ct)
    {
        RequireParentTransaction();
        var reader=await StockPostingDisclosureV1.StockReader(parent,ct);
        var original=await StockPostingSourceLedgerV1.Command(_db,command,ct) ?? throw StockBirthDisclosureV1.Hidden();
        var receipt=await StockQuantityControlV1.Read(_db,reader,provider,original,ct) ?? throw StockBirthDisclosureV1.Hidden();
        // 拣货参加者可反查本次暂存结果，按原号恢复只承认已提交的受管采购拣货。
        if (receipt.Kind=="CLAIM_PICK" && await ReservationUseGateV1.Registered(_db,receipt.Subject,ct) &&
            await _db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_stock_posting_v1.executions WHERE tenant_id={_db.CurrentTenantId}
                  AND terminal_owner={original.Owner} AND terminal_id={original.Id}
                  AND writer_xid=pg_current_xact_id_if_assigned()) AS "Value"
                """).SingleAsync(ct))
        {
            var roots=receipt.Changes.Where(c=>c.Change>0).Select(c=>c.Span.RootId).Distinct().ToArray();
            if (await StockQuantityControlV1.PendingPurchaseRoots(_db,await StockCommittedCutV1.Capture(_db,ct))
                .AnyAsync(root=>roots.Contains(root),ct)) throw StockBirthDisclosureV1.Hidden();
        }
        return receipt;
    }

    internal async Task<StockClaimStateV1> ReadClaimStateWithinOwnerAsync(OperationsAccessV1 parent,
        IStockControlSourceV1 provider, Guid claim, Guid grantCommand, long? expectedRevision, CancellationToken ct)
    {
        var grant = await ReadSourceActionWithinOwnerAsync(parent, provider, grantCommand, ct);
        if (grant.Kind != "CLAIM_CREATE" || grant.Subject != claim) throw StockBirthDisclosureV1.Hidden();
        var reader = await StockPostingDisclosureV1.StockReader(parent, ct);
        var cut = await StockCommittedCutV1.Capture(_db, ct);
        var revision = await StockQuantityControlV1.CurrentRevision(_db, claim, ct, cut);
        var pools = await StockClaimBalanceV1.AffectedPools(_db, claim, cut, ct);
        await StockQuantityControlV1.RequireReadablePools(reader, pools, ct);
        if (revision == 0 || expectedRevision.HasValue && expectedRevision.Value != revision)
            throw StockBirthDisclosureV1.Hidden();
        reader.AtCommit(t => StockQuantityControlV1.RequireReadablePools(reader, pools, t));
        var balance = await StockClaimBalanceV1.Read(_db, claim, cut, ct);
        return new(claim, revision.ToString(CultureInfo.InvariantCulture), balance is null ? "UNKNOWN" : "COMPLETE", balance);
    }

    internal async Task<StockControlReceiptV1> ApplySourceActionWithinOwnerAsync(OperationsAccessV1 parent,IStockControlSourceV1 provider,
        StockSourceCanonicalV1 locator,StockActionInputV1 request,Guid command,CancellationToken ct,
        StockIqcUseV1? purchaseQuality = null, IqcInspectionOwnerV1.ReservationBatch? reservation = null)
    {
        RequireParentTransaction();
        if (command==Guid.Empty) throw Error("VALIDATION_FAILED",400);
        var reader=await StockPostingDisclosureV1.StockReader(parent,ct);
        var plan=await provider.ReadAsync(_db,reader,locator,false,ct) ?? throw StockBirthDisclosureV1.Hidden();
        await RequirePostingEnvironment(plan.Environment,ct);
        await StockQuantityControlV1.RequireReadablePools(reader,plan.Pools.Keys.ToArray(),ct);
        var frozen=StockQuantityControlV1.Cut(_db,reader,plan,request,locator);
        async Task<bool> Visible(StockPostingOriginalV1 o,CancellationToken t)=>await StockQuantityControlV1.Read(_db,reader,provider,o,t)!=null;
        var previous=await StockPostingSourceLedgerV1.Observe(_db,frozen,Visible,ct);
        var byCommand=await StockPostingSourceLedgerV1.Command(_db,command,ct);
        if (byCommand!=null && !await Visible(byCommand,ct)) throw StockBirthDisclosureV1.Hidden();
        if (byCommand!=null && byCommand!=previous) throw Error("COMMAND_BINDING_CONFLICT",409);
        if (previous!=null)
        {
            if (byCommand==null) await StockPostingSourceLedgerV1.RememberCommand(_db,command,previous,Visible,ct);
            return await StockQuantityControlV1.Read(_db,reader,provider,previous,ct) ?? throw StockBirthDisclosureV1.Hidden();
        }
        var access=await parent.ActionAsync(OperationsOwnerV1.Stock,"edit",ct);
        var admitted=await provider.ReadAsync(_db,access,locator,true,ct) ?? throw Error("STOCK_SOURCE_UNAVAILABLE",422);
        var cut=StockQuantityControlV1.Cut(_db,access,admitted,request,locator);
        if (cut.BusinessDigest!=frozen.BusinessDigest || cut.Authority!=frozen.Authority || cut.ScopeDigest!=frozen.ScopeDigest ||
            plan.Subject!=admitted.Subject) throw Error("ACTION_DEFINITION_MISMATCH",409);
        var registeredPick = request.WriteKind=="CLAIM_PICK" && await ReservationUseGateV1.Registered(_db,admitted.Subject,ct);
        var purchasePick = registeredPick && cut.RootIds is { Length: > 0 } roots &&
            await StockQuantityControlV1.PendingPurchaseRoots(_db,await StockCommittedCutV1.Capture(_db,ct))
                .AnyAsync(root=>roots.Contains(root),ct);
        if (purchasePick)
        {
            OperationsOwnerV1.RequireStockRoot(_db,parent);
            if (plan.Grant != admitted.Grant || plan.Ceiling != admitted.Ceiling || plan.Unit != admitted.Unit ||
                plan.Binding != admitted.Binding || plan.OriginalCommand != admitted.OriginalCommand ||
                !plan.Pools.OrderBy(p=>p.Key).SequenceEqual(admitted.Pools.OrderBy(p=>p.Key)))
                throw Error("ACTION_DEFINITION_MISMATCH",409);
            await ReservationSessionV1.HoldWrites(_db,ct);
            (purchaseQuality,reservation)=await ReservationSessionV1.HoldPick(_db,parent,reader,access,provider,
                admitted,request,cut,command,ct);
        }
        var quality = purchaseQuality == null ? null : await purchaseQuality.ForControl(reader, admitted, request, cut, command, ct, reservation);
        var participant=(await StockPostingSourceLedgerV1.Hold(_db,[cut],Visible,ct)).Single();
        if (participant.Original is {} observed)
        {
            await StockPostingSourceLedgerV1.RememberCommand(_db,command,observed,Visible,ct);
            return await StockQuantityControlV1.Read(_db,reader,provider,observed,ct) ?? throw StockBirthDisclosureV1.Hidden();
        }
        if (await StockPostingSourceLedgerV1.Command(_db,command,ct) is {} occupied)
        {
            if (!await Visible(occupied,ct)) throw StockBirthDisclosureV1.Hidden();
            throw Error("COMMAND_BINDING_CONFLICT",409);
        }
        // 来源已固定原意图键。暂未观察到库存终态不能成为更换执行键的依据。
        if (admitted.OriginalCommand!=command)
            throw Error("STOCK_ORIGINAL_COMMAND_REQUIRED",409);
        var committed=await StockCommittedCutV1.Capture(_db,ct);
        var bytes=await StockQuantityControlV1.Last(_db,admitted.Subject,committed,ct);
        var prior=bytes==null ? null : JsonSerializer.Deserialize<StockControlReceiptV1>(bytes,RmaFormalStoreV1.Json);
        if (prior==null && request.WriteKind is not ("CLAIM_CREATE" or "HOLD_PLACE"))
            throw StockBirthDisclosureV1.Hidden();
        if (prior!=null)
            await StockQuantityControlV1.RequireReadablePools(reader,prior.Pools.Select(p=>p.PoolId).ToArray(),ct);
        if (await StockQuantityControlV1.HasStagedAction(_db,admitted.Subject,ct))
            throw Error("STOCK_ACTION_VERSION_CONFLICT",409);
        var currentRevision=await StockQuantityControlV1.CurrentRevision(_db,admitted.Subject,ct,committed);
        var (changes,unbacked)=await StockQuantityControlV1.Changes(_db,admitted,request,prior,currentRevision,committed,ct);
        if (quality != null && reservation != null)
            reservation.RequireEffect(changes.Where(c=>c.Change>0).Select(c=>c.Span).ToArray());
        if(request.WriteKind is "CLAIM_BACKING" or "CLAIM_ALLOCATE" or "CLAIM_RELEASE" or "CLAIM_REBIND" &&
            admitted.ReservationPool==null && await Reservations.ReservationUseGateV1.Registered(_db,admitted.Subject,ct))
            throw Error("STOCK_POOL_VERSION_CONFLICT",409);
        if(registeredPick && !purchasePick)
        {
            var input=request.Input;
            await Reservations.ReservationUseGateV1.Posting(_db,access,provider,locator,"PICK",cut.Authority,
                admitted.Source.Action.Scope,[new(admitted.Subject,input.GetProperty("allocationId").GetGuid(),
                    input.GetProperty("expectedClaimRevision").GetString()!,
                    input.GetProperty("spans").Deserialize<ReturnStockSpanV1[]>(RmaFormalStoreV1.Json)!,"ALLOCATED")],
                ct,input.GetProperty("pickExecutionRef").Deserialize<FulfilmentRefV1>(RmaFormalStoreV1.Json));
        }
        await StockQuantityControlV1.RequirePurchaseQualityForNewUse(_db,
            changes.Where(change=>change.Change>0 && change.Control.State!="HOLD" && change.Span.RootId != quality?.Root)
                .Select(change=>change.Span.RootId).Distinct().ToArray(),committed,ct);
        var deltas=new Dictionary<Guid,decimal>();
        var newUsePools=new HashSet<Guid>();
        foreach(var change in changes)
            foreach(var (pool,amount) in await StockControlRangesV1.Located(_db,change.Span,ct))
            {
                deltas[pool]=deltas.GetValueOrDefault(pool)+(change.Control.State=="HOLD" ? 0 : change.Change*amount);
                if (change.Change>0 && change.Control.State!="HOLD") newUsePools.Add(pool);
            }
        var expected=request.WriteKind=="CLAIM_CREATE"
            ? new[]{new ReturnStockPoolVersionV1(request.Input.GetProperty("poolId").GetGuid(),request.Input.GetProperty("expectedPoolRevision").GetString()!)}
            : request.Input.GetProperty("expectedPools").Deserialize<ReturnStockPoolVersionV1[]>(RmaFormalStoreV1.Json)!;
        if (admitted.ReservationPool is { } domain)
            expected=await domain.Resolve(_db,reader,admitted,request,expected,deltas,ct);
        if (expected.Length!=expected.DistinctBy(v=>v.PoolId).Count() || expected.Any(v=>v.PoolId==Guid.Empty) ||
            !expected.Select(v=>v.PoolId).ToHashSet().SetEquals(admitted.Pools.Keys) ||
            deltas.Keys.Any(id=>!admitted.Pools.ContainsKey(id))) throw Error("STOCK_POOL_VERSION_CONFLICT",409);
        var id=Guid.NewGuid();
        var movements=new List<Guid>();
        var revision=checked(currentRevision+1);
        var versions=new List<ReturnStockPoolVersionV1>();
        using var inherited=InheritTransactions(access);
        foreach(var v in expected.OrderBy(v=>v.PoolId))
        {
            var before=await ControlPoolRevision(v.PoolId,ct);
            if (before!=v.Revision) throw Error("STOCK_POOL_VERSION_CONFLICT",409);
            var pool=await access.InventoryStocks().SingleOrDefaultAsync(p=>p.Id==v.PoolId,ct) ?? throw StockBirthDisclosureV1.Hidden();
            await access.RequireStockKey(pool.WarehouseCd,pool.LocationCd,pool.ProductCd,pool.LotNo,false,ct);
            if (newUsePools.Contains(pool.Id))
            {
                if (pool.RecallFlag) throw Error("STOCK_RANGE_RESTRICTED",422);
                await access.GuardNewLocationUse(pool.WarehouseCd,pool.LocationCd,ct);
            }
            var delta=deltas.GetValueOrDefault(v.PoolId);
            if (delta!=0)
            {
                if (pool.AllocatedQty+delta<0 || pool.AvailableQty-delta<0) throw Error("STOCK_QUANTITY_UNAVAILABLE",422);
                var metadata=MoveStockMetadata.From(pool);
                var move=new StockMovementRequest { TxnType=delta>0 ? WmsTxnType.RSV : WmsTxnType.UNRSV,
                    WarehouseCd=pool.WarehouseCd,LocationCd=pool.LocationCd,ProductCd=pool.ProductCd,LotNo=pool.LotNo,
                    Qty=Math.Abs(delta),RelatedType="STOCK-CLAIM",RelatedNo=id.ToString("D"),OperatorCd=access.Actor };
                metadata.CopyTo(move);
                var number=await ApplyInternalAsync(move,false,ct,moveMetadata:metadata,preserveReservations:true,
                    posting:new(QuantityOwner,id,admitted.Pools[pool.Id],delta));
                movements.Add(await _db.StockTransactions.Where(t=>t.TxnNo==number).Select(t=>t.Id).SingleAsync(ct));
            }
            versions.Add(new(v.PoolId,await ControlPoolRevision(v.PoolId,ct)));
        }
        var receipt=new StockControlReceiptV1(id,command,admitted.Subject,revision,request.WriteKind,RmaRangeSetV1.Text(unbacked),
            movements.ToArray(),versions.ToArray(),changes.ToArray(),cut.Authority,cut.BusinessDigest);
        var result=new StockPostingOriginalV1(QuantityOwner,id,Digest(receipt));
        // 旧入口原件保持逐字节相同。逻辑池入口另存完整向量，回读不能换位置或使用新版本。
        var intent=admitted.ReservationPool==null
            ? Encode(new { Definition=admitted.Source.Action,admitted.Environment,admitted.Mode,Request=request,
                admitted.ReleaseProtection,admitted.OriginalCommand })
            : Encode(new { Definition=admitted.Source.Action,admitted.Environment,admitted.Mode,Request=request,
                admitted.ReleaseProtection,admitted.OriginalCommand,admitted.ReservationPool });
        await _db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_stock_posting_v1.action_results(tenant_id,subject_id,revision,terminal_owner,terminal_id,
                actor_id,command_id,body,original_intent)
            VALUES({_db.CurrentTenantId},{receipt.Subject},{revision},{QuantityOwner},{id},{access.ActorId},{command},{Encode(receipt)},
                {intent})
            """,ct);
        for(var i=0;i<changes.Count;i++)
        {
            var change=changes[i];
            await _db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_stock_posting_v1.control_ranges(tenant_id,subject_id,revision,ordinal,binding_id,state,root_id,
                    range_from,range_to,change) VALUES({_db.CurrentTenantId},{receipt.Subject},{revision},{i},{change.Control.Binding},
                    {change.Control.State},{change.Span.RootId},{StockRmaPostingV1.Number(change.Span.From)},
                    {StockRmaPostingV1.Number(change.Span.To)},{change.Change})
                """,ct);
        }
        await participant.Record(result,ct);
        if (request.WriteKind.StartsWith("CLAIM_",StringComparison.Ordinal))
            await StockClaimBalanceV1.RequireConserved(_db,admitted.Subject,ct);
        await participant.BindCommand(command,result,ct);
        await participant.Enqueue("STOCK_ACTION_APPLIED",result,Encode(receipt),ct);
        if (quality != null) await quality.Record(reader, ct);
        if (await StockQuantityControlV1.Read(_db,reader,provider,result,ct)==null) throw StockBirthDisclosureV1.Hidden();
        access.AtCommit(t=>provider.RequireFinalAsync(_db,access,admitted,receipt,t));
        return receipt;
    }

    private async Task<string> ControlPoolRevision(Guid pool,CancellationToken ct)
    {
        var value=await _db.Database.SqlQuery<long>($"""
            SELECT coalesce(max(sequence),0) AS "Value" FROM cp6_stock_return_v1.movement_sequences
            WHERE tenant_id={_db.CurrentTenantId} AND pool_id={pool}
            """).SingleAsync(ct);
        return value.ToString(CultureInfo.InvariantCulture);
    }
}
