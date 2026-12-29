using System.Text.Json;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Entity.DomainModels.Wms;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.RmaFormalStoreV1;

namespace CP6.Core.Services.Wms;

public partial class StockMovementService
{
    private const string QuantityOwner="WMS-STOCK-01";

    private async Task RequirePostingEnvironment(Guid environment,CancellationToken ct)
    {
        var bound=await _db.Database.SqlQueryRaw<Guid?>(
            """SELECT environment_id AS "Value" FROM cp6_scope_authorization_v1.environment WHERE singleton""").SingleOrDefaultAsync(ct);
        if (bound!=environment) throw StockBirthDisclosureV1.Hidden();
    }

    internal async Task<ReturnStockResponseV1> ReadSourceCommandWithinOwnerAsync(OperationsAccessV1 parent,IStockQuantitySourceV1 provider,
        Guid command,CancellationToken ct)=>await TryReadSourceCommand(parent,provider,command,ct) ?? throw StockBirthDisclosureV1.Hidden();

    internal async Task<ReturnStockResponseV1> ReadSourcePostingWithinOwnerAsync(OperationsAccessV1 parent,IStockQuantitySourceV1 provider,
        ReturnStockPlanRefV1 intent,CancellationToken ct)=>await TryReadSourcePosting(parent,provider,intent,ct) ?? throw StockBirthDisclosureV1.Hidden();

    // 后续移动以原命令和已披露的明细定位新增份额，部分释放时仍引用该完整原件。
    internal async Task<CapacityOccupancyStoreV1.Share> ReadSourceGroupShareWithinOwnerAsync(
        OperationsAccessV1 parent,IStockQuantitySourceV1 provider,Guid command,ReturnStockCapacityRefV1 transition,
        string lineKey,CapacityOccupancyStoreV1.Range selected,CancellationToken ct)
    {
        var original=await ReadSourceCommandWithinOwnerAsync(parent,provider,command,ct);
        if(original.Result?.CapacityTransitions?.Contains(transition)!=true) throw StockBirthDisclosureV1.Hidden();
        var space=new CapacityOccupancyStoreV1.Space(transition.Environment,original.Simulation?"SIMULATION":"PRODUCTION",transition.Sandbox);
        var group=await CapacityOccupancyStoreV1.ReadGroup(_db,space,transition.OperationKey,transition.Digest,ct);
        if(group==null || group.Posting!=original.OperationId) throw StockBirthDisclosureV1.Hidden();
        var from=StockDirectMoveValuesV1.Number(selected.From);
        var to=StockDirectMoveValuesV1.Number(selected.To);
        if(from>=to) throw StockBirthDisclosureV1.Hidden();
        return group.Items.SingleOrDefault(i=>i.Side=="TO" && i.Location==transition.Location && i.LineKey==lineKey &&
            i.Added?.Original.Id==transition.Root && StockDirectMoveValuesV1.Number(i.Added.Range.From)<=from &&
            StockDirectMoveValuesV1.Number(i.Added.Range.To)>=to)?.Added ?? throw StockBirthDisclosureV1.Hidden();
    }

    private async Task<ReturnStockResponseV1?> TryReadSourceCommand(OperationsAccessV1 parent,
        IStockQuantitySourceV1 provider,Guid command,CancellationToken ct)
    {
        RequireParentTransaction();
        var reader=await StockPostingDisclosureV1.StockReader(parent,ct);
        var original=await StockPostingSourceLedgerV1.Command(_db,command,ct);
        return original==null ? null : await ReadQuantityOriginal(reader,provider,original,ct)
            ?? throw StockBirthDisclosureV1.Hidden();
    }

    private async Task<ReturnStockResponseV1?> TryReadSourcePosting(OperationsAccessV1 parent,
        IStockQuantitySourceV1 provider,ReturnStockPlanRefV1 intent,CancellationToken ct,bool bindKnownAlias=false,
        Action<StockPostingAuthorityV1,StockPostingSourceCutV1>? located=null)
    {
        RequireParentTransaction();
        var reader=await StockPostingDisclosureV1.StockReader(parent,ct);
        var read=await provider.ReadPlanAsync(_db,reader,intent,ct) ?? throw StockBirthDisclosureV1.Hidden();
        if(provider is IStockMoveOwnerV1 && read.Manifest.PostingKind is "MOVE" or "TRANSIT_DISPATCH" or "TRANSIT_RECEIVE" &&
            (read.Scope.Tenant!=_db.CurrentTenantId || read.Scope.Actor!=reader.ActorId ||
             read.Scope.Mode!="REAL" || read.Scope.Sandbox!=null)) throw StockMoveAdmissionV1.Hidden();
        await RequirePostingEnvironment(read.Scope.Environment,ct);
        var cut=StockPostingProviderV1.Validate(_db,reader,provider,intent,read);
        located?.Invoke(read,cut);
        var disclosed=new Dictionary<StockPostingOriginalV1,ReturnStockResponseV1>();
        async Task<bool> CanRead(StockPostingOriginalV1 prior,CancellationToken token)
        {
            if (disclosed.ContainsKey(prior)) return true;
            var saved=await ReadQuantityOriginal(reader,provider,prior,token);
            if (saved==null) return false;
            disclosed.Add(prior,saved);
            return true;
        }
        var prior=await StockPostingSourceLedgerV1.Observe(_db,cut,CanRead,ct);
        if (prior!=null && bindKnownAlias && cut.Canonical!=cut.Transport)
            prior=(await StockPostingSourceLedgerV1.Hold(_db,[cut],CanRead,ct)).Single().Original;
        return prior==null ? null : disclosed[prior];
    }

    private async Task<ReturnStockResponseV1?> ReadQuantityOriginal(OperationsAccessV1 reader,IStockQuantitySourceV1 provider,
        StockPostingOriginalV1 original,CancellationToken ct)
    {
        if (original.Owner!=QuantityOwner || !await provider.CanReadOriginalAsync(_db,reader,original,ct)) return null;
        var bytes=await _db.Database.SqlQuery<byte[]>($"""
            SELECT body AS "Value" FROM cp6_stock_posting_v1.results WHERE tenant_id={_db.CurrentTenantId}
              AND owner={original.Owner} AND terminal_id={original.Id}
            """).SingleOrDefaultAsync(ct);
        if (bytes==null) return null;
        var response=JsonSerializer.Deserialize<ReturnStockResponseV1>(bytes,RmaFormalStoreV1.Json)!;
        if (response.OperationId!=original.Id || Digest(response)!=original.Digest) throw Error("STOCK_ORIGINAL_MISMATCH",503);
        var intentBytes=await _db.Database.SqlQuery<byte[]>($"""
            SELECT original_intent AS "Value" FROM cp6_stock_posting_v1.results WHERE tenant_id={_db.CurrentTenantId}
              AND owner={original.Owner} AND terminal_id={original.Id}
            """).SingleAsync(ct);
        using var document=JsonDocument.Parse(intentBytes);
        var frozen=document.RootElement.GetProperty("intent").Deserialize<ReturnStockPlanRefV1>(RmaFormalStoreV1.Json)!;
        var plan=await provider.ReadPlanAsync(_db,reader,frozen,ct) ?? throw StockBirthDisclosureV1.Hidden();
        if (plan.Intent!=frozen || plan.Scope.Actor!=reader.ActorId || plan.Scope.Tenant!=_db.CurrentTenantId ||
            !ReferenceEquals(plan.Scope.Transaction,_db.Database.CurrentTransaction)) throw StockBirthDisclosureV1.Hidden();
        var stored=document.RootElement;
        if (stored.GetProperty("environment").GetGuid()!=plan.Scope.Environment || stored.GetProperty("mode").GetString()!=plan.Scope.Mode ||
            (stored.TryGetProperty("sandbox",out var sandbox) && sandbox.ValueKind!=JsonValueKind.Null ? sandbox.GetGuid() : (Guid?)null)!=plan.Scope.Sandbox)
            throw StockBirthDisclosureV1.Hidden();
        await RequirePostingEnvironment(plan.Scope.Environment,ct);
        await RequirePlanRead(reader,plan,ct);
        if (stored.TryGetProperty("claimCorrection",out var savedCorrection))
        {
            var correction=savedCorrection.Deserialize<StockClaimCorrectionV1>(RmaFormalStoreV1.Json)!;
            var admitted=await provider.ReadClaimCorrectionAsync(_db,reader,correction.Locator,false,ct);
            if (!MatchesClaimCorrection(reader,plan.Scope,admitted,correction))
                throw StockBirthDisclosureV1.Hidden();
            var pools=await StockClaimBalanceV1.AffectedPools(_db,correction.Claim,
                await StockCommittedCutV1.Capture(_db,ct),ct);
            await StockQuantityControlV1.RequireReadablePools(reader,pools,ct);
            reader.AtCommit(async token =>
            {
                var current=await provider.ReadClaimCorrectionAsync(_db,reader,correction.Locator,false,token);
                if (!MatchesClaimCorrection(reader,plan.Scope,current,correction)) throw StockBirthDisclosureV1.Hidden();
                await StockQuantityControlV1.RequireReadablePools(reader,pools,token);
            });
        }
        StockCapacityProofV1? capacityProof=null;
        if(stored.TryGetProperty("capacityGroup",out var group))
        {
            // 同事务内保存点已释放也不等于原件已提交。首次写入的披露由写路径直接完成。
            if(!await _db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_stock_posting_v1.executions
                  WHERE tenant_id={_db.CurrentTenantId} AND terminal_owner={original.Owner} AND terminal_id={original.Id}
                    AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
                    AND pg_visible_in_snapshot(writer_xid,pg_current_snapshot())) AS "Value"
                """).SingleAsync(ct)) throw StockBirthDisclosureV1.Hidden();
            capacityProof=group.Deserialize<StockCapacityProofV1>(RmaFormalStoreV1.Json)??throw StockBirthDisclosureV1.Hidden();
        }
        if (response.Status is not ("SEALED_NO_EFFECT" or "REJECTED"))
            await StockPostingDisclosureV1.Require(_db,reader,response,ct,capacityProof);
        reader.AtCommit(async token=>
        {
            if (!await provider.CanReadOriginalAsync(_db,reader,original,token)) throw StockBirthDisclosureV1.Hidden();
        });
        return response;
    }

    internal async Task<ReturnStockResponseV1> PostSourceWithinOwnerAsync(OperationsAccessV1 parent,IStockQuantitySourceV1 provider,
        ReturnStockPlanRefV1 intent,Guid command,CancellationToken ct, StockIqcUseV1? purchaseQuality = null,
        Transfer.TransferManagedMoveV1? preparedMove = null)
    {
        if (command==Guid.Empty) throw Error("VALIDATION_FAILED",400);
        StockPostingAuthorityV1? observed=null;
        StockPostingSourceCutV1? observedAddress=null;
        async Task<ReturnStockResponseV1?> Existing(CancellationToken t)
        {
            var original=await TryReadSourcePosting(parent,provider,intent,t,bindKnownAlias:true,
                located:(plan,address)=>(observed,observedAddress)=(plan,address));
            var byCommand=await TryReadSourceCommand(parent,provider,command,t);
            if (byCommand!=null && original?.OperationId!=byCommand.OperationId) throw Error("COMMAND_BINDING_CONFLICT",409);
            if (original==null) return null;
            if (original.Status=="SEALED_NO_EFFECT") throw Error("OPERATION_SEALED_NO_EFFECT",410);
            if (byCommand==null)
                await StockPostingSourceLedgerV1.RememberCommand(_db,command,new(QuantityOwner,original.OperationId,Digest(original)),
                    async (o,u)=>await ReadQuantityOriginal(await StockPostingDisclosureV1.StockReader(parent,u),provider,o,u)!=null,t);
            return original;
        }
        if (await Existing(ct) is { } originalResult) return originalResult;
        StockMoveBatchV1? move=null;
        var registered=observed!.Manifest.PostingKind is "MOVE" or "TRANSIT_DISPATCH" or "TRANSIT_RECEIVE"
            ? provider as IStockMoveOwnerV1 : null;
        if (preparedMove != null && (registered == null || preparedMove.Intent != intent ||
            preparedMove.ExecuteOperationId != command || StockMoveBatchV1.PlanDigest(observed) != preparedMove.SelectionDigest))
            throw Error("TRANSFER_INSTRUCTION_CONFLICT",409);
        if(registered!=null)
        {
            OperationsOwnerV1.RequireStockRoot(_db,parent);
            StockProfileExecutorV1.TrackReservation(_db);
        }
        var access=await parent.ActionAsync(OperationsOwnerV1.Stock,"edit",ct);
        if(registered!=null)
        {
            if(purchaseQuality!=null) throw StockProfileRegistryV1.Unproven();
            await RequirePlanRead(await StockPostingDisclosureV1.StockReader(access,ct),observed!,ct);
            move=await StockMoveBatchV1.LocateAsync(_db,parent,access,registered,observed!,observedAddress!,Existing,ct);
            if (preparedMove != null && CapacityOccupancyStoreV1.GroupDigest(move.Capacity.Proof) != preparedMove.CapacityDigest)
                throw Error("CAPACITY_RULE_CHANGED",409);
            move.BindCommand(command);
            var held=await HoldMoveCoreAsync(parent,provider,intent,registered.Purchase,ct,move);
            if(move.Recorded!=null) return move.Recorded;
            if(move.Rejection==null) move.Purchase=held ?? throw StockProfileRegistryV1.Unproven();
        }
        var current=move!=null ? move.Held :
            await provider.HoldCurrentAsync(_db,access,intent,ct) ?? throw Error("STOCK_SOURCE_UNAVAILABLE",422);
        if(provider is IStockMoveOwnerV1 && current.Manifest.PostingKind!=observed.Manifest.PostingKind)
            throw StockProfileRegistryV1.Unproven();
        await RequirePostingEnvironment(current.Scope.Environment,ct);
        var cut=StockPostingProviderV1.Validate(_db,access,provider,intent,current);
        async Task<bool> CanRead(StockPostingOriginalV1 prior,CancellationToken token) =>
            await ReadQuantityOriginal(access,provider,prior,token)!=null;
        var rejection=move!=null ? move.Rejection : await provider.HoldFinalRejectionAsync(_db,access,current,ct);
        if (rejection!=null && (rejection.Intent!=intent || rejection.Decision==null ||
            string.IsNullOrWhiteSpace(rejection.Decision.Owner) || string.IsNullOrWhiteSpace(rejection.Decision.Id) ||
            string.IsNullOrWhiteSpace(rejection.Decision.Version) || rejection.Decision.Digest is not {Length:64} ||
            !rejection.Decision.Digest.All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f') ||
            string.IsNullOrWhiteSpace(rejection.Code) || rejection.Code.Length>128))
            throw Error("STOCK_SOURCE_REJECTION_UNPROVEN",422);
        var quality = purchaseQuality == null || rejection != null ? null :
            await purchaseQuality.ForPosting(access, current, cut, command, ct);
        var capacityGroup=rejection==null ? move?.Capacity ?? await StockCapacityGroupV1.Collect(_db,access,provider,current,ct) : null;
        var participant=(await StockPostingSourceLedgerV1.Hold(_db,[cut],CanRead,ct,sealing:rejection!=null)).Single();
        if (participant.Original is {} recorded)
        {
            var recovered=await ReadQuantityOriginal(access,provider,recorded,ct) ?? throw StockBirthDisclosureV1.Hidden();
            if (recovered.Status=="SEALED_NO_EFFECT") throw Error("OPERATION_SEALED_NO_EFFECT",410);
            return recovered;
        }
        if (await TryReadSourceCommand(parent,provider,command,ct)!=null) throw Error("COMMAND_BINDING_CONFLICT",409);
        if (rejection!=null)
            return await SaveNoEffect(access,provider,current,cut,participant,command,rejection.Decision,"REJECTED",rejection.Code,ct);
        if (current.Manifest.PostingKind is "SHIP" or "CONSUME" && current.Lines.Any(l=>l.QualityState!="RELEASED"))
            throw Error("STOCK_QUALITY_NOT_RELEASED",422);
        var effects=StockPostingLegsV1.Plan(current.Manifest,current.Request,current.Conversions);
        var reservationGroupDigest=await Reservations.ReservationUseGateV1.Posting(_db,access,provider,cut.Canonical,current.Manifest.PostingKind,
            current.Authority,current.Manifest.Scope,current.Lines.SelectMany(x=>x.Claims).ToArray(),ct,effects:effects,
            transport:cut.Transport,managed:move!=null);
        if (current.Manifest.PostingKind is "SHIP" or "CONSUME")
        {
            var roots = effects.SelectMany(effect => effect.Spans).Select(span => span.RootId)
                .Where(root => root != quality?.Root).Distinct().ToArray();
            await StockQuantityControlV1.RequirePurchaseQualityForNewUse(_db, roots,
                await StockCommittedCutV1.Capture(_db, ct), ct);
        }
        var capacity=capacityGroup==null ? await StockPostingCapacityV1.Open(_db,current,effects,ct) : null;
        var transitions=new List<ReturnStockCapacityRefV1>();
        await RequirePostingPoolVersions(current,effects,ct);
        var facts=current.Lines.ToDictionary(l=>l.LineKey,StringComparer.Ordinal);
        var amounts=new List<ReturnStockRootV1>();
        var movements=new List<Guid>();
        var id=Guid.NewGuid();
        var committed=capacityGroup==null ? null : await StockCommittedCutV1.Capture(_db,ct);
        if(capacityGroup!=null) transitions.AddRange(await capacityGroup.Apply(effects,id,committed!,ct,
            move==null ? null : t=>RecheckMoveBeforeWriteAsync(move,access,provider,current,cut,effects,reservationGroupDigest,participant,id,t)));
        using var inherited=InheritTransactions(access);
        foreach(var effect in effects)
        {
            var item=facts[effect.LineKey];
            var rooted=effect.Spans;
            if (rooted.Length==0)
                rooted=[new(Guid.NewGuid(),"0",StockDirectMoveValuesV1.Text(StockDirectMoveValuesV1.Number(
                    current.Manifest.Parts.Single(p=>p.ClientLineKey==effect.LineKey).BaseQuantity)))];
            else if(move==null)
            {
                // 整组实收已按同一切点和原执行空间逐段核过持有量，不能再混入其他沙箱的正负腿。
                if(capacityGroup==null || current.Manifest.PostingKind!="TRANSIT_RECEIVE")
                    await StockPostingLegsV1.RequireHeld(_db,effect,ct,committed);
                await RequireReturnOrigin(effect,current,ct);
                await StockControlRangesV1.CheckPosting(_db,effect,item.Claims,ct);
            }
            var group=new StockPostingOriginalV1(QuantityOwner,id,intent.Digest);
            await StockPostingLegsV1.Identity(_db,group,effect,rooted,item.Dimensions,item.Allowance,effect.Spans.Length==0,ct);
            var resulting=await ApplyQuantityLine(access,current.Manifest.PostingKind,id,effect,item,ct,quality,capacityGroup,
                move?.ArrivalMetadata(effect));
            movements.AddRange(resulting);
            if (capacity!=null) await capacity.Apply(effect,item,rooted,id,transitions,ct);
            foreach(var root in rooted.GroupBy(s=>s.RootId))
                amounts.Add(new(effect.LineKey,root.Key,RmaRangeSetV1.Text(root.Sum(s=>StockRmaPostingV1.Number(s.To)-StockRmaPostingV1.Number(s.From)))));
            await StockPostingLegsV1.Record(_db,group,effect,resulting,rooted,ct);
            if (current.Manifest.PostingKind is "SHIP" or "CONSUME") await StockControlRangesV1.Spend(_db,group,effect.LineKey,item.Claims,ct);
        }
        var ids=movements.ToArray();
        var entries=await StockMovementSequenceV1.Entries(_db,ids,ct);
        var versions=entries.GroupBy(l=>l.PoolId).Select(group=>new ReturnStockPoolVersionV1(group.Key,
            group.Max(l=>long.Parse(l.Sequence,System.Globalization.CultureInfo.InvariantCulture)).ToString(System.Globalization.CultureInfo.InvariantCulture)))
            .OrderBy(v=>v.PoolId).ToArray();
        var saved=new ReturnStockResultV1(new(QuantityOwner,id.ToString("D"),"1"),ids.Length==1 ? ids[0] : null,
            null,null,null,null,ids,null,null,entries,amounts.ToArray(),versions,cut.BusinessDigest,transitions.Count==0 ? null : transitions.ToArray());
        var response=new ReturnStockResponseV1(id,new(cut.Canonical.Producer,cut.Canonical.ExecutionKey,command),
            "SUCCEEDED","COMMITTED",saved,"APPLIED",false,[],[],"1",[],true,current.Scope.Mode=="DEMO","STK-QUANTITY-SOURCE/1");
        await _db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_stock_posting_v1.results(tenant_id,owner,terminal_id,intent_id,command_id,actor_id,body,original_intent)
            VALUES({_db.CurrentTenantId},{QuantityOwner},{id},{intent.Id},{command},{access.ActorId},{Encode(response)},
            {PostingIntent(new { intent,current.Scope.Environment,current.Scope.Mode,current.Scope.Sandbox,current.Request,current.Manifest,current.Authority,Lines=current.Lines },reservationGroupDigest,capacityGroup?.Proof,move?.Original)})
            """,ct);
        var audit=Encode(new { Source=cut.Canonical,Command=command,Intent=intent,Receipt=saved.Receipt,
            Authority=current.Authority,Actor=access.ActorId,Scope=current.Manifest.Scope,SemanticDigest=cut.BusinessDigest,
            Movements=ids,Roots=amounts,Entries=entries,PoolVersions=versions });
        var terminal=new StockPostingOriginalV1(QuantityOwner,id,Digest(response));
        await participant.Enqueue("STOCK_QUANTITY_POSTED",terminal,audit,ct);
        await participant.Record(terminal,ct);
        if (current.Manifest.PostingKind is "SHIP" or "CONSUME")
            foreach (var claim in current.Lines.SelectMany(l=>l.Claims).Select(c=>c.ClaimId).Distinct())
                await StockClaimBalanceV1.RequireConserved(_db,claim,ct);
        await participant.BindCommand(command,terminal,ct);
        if (quality != null) await quality.Record(access, ct);
        if (move != null) await move.RecordQualityAsync(ct);
        await StockPostingDisclosureV1.Require(_db,parent,response,ct,capacityGroup?.Proof);
        access.AtCommit(token=>provider.RequireFinalAsync(_db,access,current,response,token));
        if(capacityGroup!=null) access.AtCommit(capacityGroup.Final);
        if(move!=null) parent.AtCommit(async t=>
        {
            var final=await move.Purchase.CaptureAsync([],t);
            await move.VerifyAsync(final.Committed,true,t);
            await move.VerifyQualityAsync(t);
            await final.Check(effects.Select(e=>(e,facts[e.LineKey].Claims)).ToArray(),t);
        });
        return response;
    }

    private async Task RequirePlanRead(OperationsAccessV1 reader,StockPostingAuthorityV1 current,CancellationToken ct)
    {
        var effects=StockPostingLegsV1.Plan(current.Manifest,current.Request,current.Conversions);
        var locations=effects.SelectMany(e=>new[]{e.From,e.To}).Where(l=>l.Kind=="LOCATION").Select(l=>l.Location!.Value).Distinct().ToArray();
        var pools=current.Request.ExpectedPools.Select(p=>p.PoolId).ToArray();
        async Task Check(CancellationToken token)
        {
            if (await reader.TransferLocations().CountAsync(l=>locations.Contains(l.Id),token)!=locations.Length ||
                await reader.InventoryStocks().CountAsync(s=>pools.Contains(s.Id),token)!=pools.Length) throw StockBirthDisclosureV1.Hidden();
        }
        await Check(ct);
        reader.AtCommit(Check);
    }

    internal async Task<ReturnStockResponseV1> SealSourceWithinOwnerAsync(OperationsAccessV1 parent,IStockQuantitySourceV1 provider,
        ReturnStockPlanRefV1 intent,Guid command,FulfilmentRefV1 closure,CancellationToken ct)
    {
        RequireParentTransaction();
        if (command==Guid.Empty) throw Error("VALIDATION_FAILED",400);
        var original=await TryReadSourcePosting(parent,provider,intent,ct,bindKnownAlias:true);
        var byCommand=await TryReadSourceCommand(parent,provider,command,ct);
        if (byCommand!=null && byCommand.OperationId!=original?.OperationId) throw Error("COMMAND_BINDING_CONFLICT",409);
        if (original!=null)
        {
            if (byCommand==null)
                await StockPostingSourceLedgerV1.RememberCommand(_db,command,new(QuantityOwner,original.OperationId,Digest(original)),
                    async (o,t)=>await ReadQuantityOriginal(await StockPostingDisclosureV1.StockReader(parent,t),provider,o,t)!=null,ct);
            return original;
        }
        var access=await parent.ActionAsync(OperationsOwnerV1.Stock,"operation.seal",ct);
        var proof=await provider.HoldClosureAsync(_db,access,intent,closure,ct);
        if (proof?.FutureEffectsExcluded!=true || proof.Decision!=closure) throw Error("STOCK_SOURCE_CLOSURE_UNPROVEN",422);
        var plan=proof.Plan;
        await RequirePostingEnvironment(plan.Scope.Environment,ct);
        var cut=StockPostingProviderV1.Validate(_db,access,provider,intent,plan);
        async Task<bool> CanRead(StockPostingOriginalV1 prior,CancellationToken token)=>
            await ReadQuantityOriginal(access,provider,prior,token)!=null;
        var holder=(await StockPostingSourceLedgerV1.Hold(_db,[cut],CanRead,ct,sealing:true)).Single();
        if (holder.Original is {} prior) return await ReadQuantityOriginal(access,provider,prior,ct) ?? throw StockBirthDisclosureV1.Hidden();
        if (await TryReadSourceCommand(parent,provider,command,ct)!=null) throw Error("COMMAND_BINDING_CONFLICT",409);
        return await SaveNoEffect(access,provider,plan,cut,holder,command,closure,"SEALED_NO_EFFECT","SEALED_NO_EFFECT",ct);
    }

    private static byte[] PostingIntent(object original,string? reservationGroupDigest,StockCapacityProofV1? capacityGroup=null,
        object? move=null)
    {
        if(reservationGroupDigest==null && capacityGroup==null)return Encode(original);
        var body=JsonSerializer.SerializeToNode(original,RmaFormalStoreV1.Json)!;
        if(reservationGroupDigest!=null) body["reservationGroupDigest"]=reservationGroupDigest;
        if(capacityGroup!=null) body["capacityGroup"]=JsonSerializer.SerializeToNode(capacityGroup,RmaFormalStoreV1.Json);
        if(move!=null) body["moveAdmission"]=JsonSerializer.SerializeToNode(move,RmaFormalStoreV1.Json);
        return Encode(body);
    }

    private async Task<ReturnStockResponseV1> SaveNoEffect(OperationsAccessV1 access,IStockQuantitySourceV1 provider,
        StockPostingAuthorityV1 plan,StockPostingSourceCutV1 cut,StockPostingSourceLedgerV1 holder,Guid command,
        FulfilmentRefV1 decision,string status,string resultCode,CancellationToken ct)
    {
        await RequirePlanRead(await StockPostingDisclosureV1.StockReader(access,ct),plan,ct);
        var id=Guid.NewGuid();
        var intent=plan.Intent;
        string? reservationGroupDigest=null;
        if(provider is Reservations.IReservationUseParticipantV1 &&
            await Reservations.ReservationUseGateV1.PostingGroup(new(_db,access),cut.Canonical,cut.Transport,
                plan.Manifest.PostingKind,plan.Authority,plan.Lines.SelectMany(x=>x.Claims).ToArray(),
                StockPostingLegsV1.Plan(plan.Manifest,plan.Request,plan.Conversions),ct) is {} header)
            reservationGroupDigest=header.Value<Reservations.RsvUseGroup>().Digest;
        var result=new ReturnStockResponseV1(id,new(cut.Canonical.Producer,cut.Canonical.ExecutionKey,command),
            status,"NO_NEW_EFFECT",null,resultCode,false,[],[],"1",[],true,plan.Scope.Mode=="DEMO","STK-QUANTITY-SOURCE/1");
        await _db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_stock_posting_v1.results(tenant_id,owner,terminal_id,intent_id,command_id,actor_id,body,original_intent)
            VALUES({_db.CurrentTenantId},{QuantityOwner},{id},{intent.Id},{command},{access.ActorId},{Encode(result)},
                {PostingIntent(new { intent,plan.Scope.Environment,plan.Scope.Mode,plan.Scope.Sandbox,plan.Manifest,plan.Request,decision },reservationGroupDigest)})
            """,ct);
        var terminal=new StockPostingOriginalV1(QuantityOwner,id,Digest(result));
        await holder.Record(terminal,ct,sealedNoEffect:true);
        await holder.BindCommand(command,terminal,ct);
        await holder.Enqueue(status=="REJECTED" ? "STOCK_SOURCE_REJECTED" : "STOCK_SOURCE_CLOSED",terminal,
            Encode(new {intent,decision,Actor=access.ActorId,Result=result}),ct);
        access.AtCommit(token=>provider.RequireFinalAsync(_db,access,plan,result,token));
        return result;
    }

    private async Task RequirePostingPoolVersions(StockPostingAuthorityV1 plan,StockPostingLineEffectV1[] effects,CancellationToken ct)
    {
        var observed=new Dictionary<Guid,string>();
        var lines=plan.Lines.ToDictionary(l=>l.LineKey,StringComparer.Ordinal);
        foreach(var effect in effects)
        {
            var item=lines[effect.LineKey];
            foreach(var leg in new[]{effect.From,effect.To}.Where(l=>l.Kind=="LOCATION"))
            {
                var pool=await (from stock in _db.Stocks.AsNoTracking()
                    join warehouse in _db.Warehouses on stock.WarehouseCd equals warehouse.WarehouseCd
                    join place in _db.Locations on new { stock.WarehouseCd,stock.LocationCd } equals new { place.WarehouseCd,place.LocationCd }
                    where warehouse.Id==leg.Warehouse && place.Id==leg.Location && stock.ProductCd==item.ProductCode &&
                        stock.LotNo==item.LotCode && !stock.IsDeleted && !place.IsDeleted && !warehouse.IsDeleted
                    select (Guid?)stock.Id).SingleOrDefaultAsync(ct);
                if (pool==null || observed.ContainsKey(pool.Value)) continue;
                var version=await _db.Database.SqlQuery<long>($"""
                    SELECT coalesce(max(sequence),0) AS "Value" FROM cp6_stock_return_v1.movement_sequences
                    WHERE tenant_id={_db.CurrentTenantId} AND pool_id={pool.Value}
                    """).SingleAsync(ct);
                observed.Add(pool.Value,version.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
        }
        if (observed.Count!=plan.Request.ExpectedPools.Length ||
            !plan.Request.ExpectedPools.All(v=>observed.TryGetValue(v.PoolId,out var current) && current==v.Revision))
            throw Error("STOCK_POOL_VERSION_CONFLICT",409);
    }

    private async Task RequireReturnOrigin(StockPostingLineEffectV1 effect,
        StockPostingAuthorityV1 source,CancellationToken ct)
    {
        if (source.Manifest.PostingKind!="RETURN") return;
        var reference=source.Request.Data.GetProperty("originalMovementRef").Deserialize<ReturnStockReceiptRefV1>(RmaFormalStoreV1.Json);
        if (reference==null || reference.Owner!=QuantityOwner || reference.Version!="1" || !Guid.TryParse(reference.Id,out var id))
            throw Error("STOCK_RETURN_ORIGINAL_MISMATCH",409);
        foreach(var span in effect.Spans)
        {
            var from=StockRmaPostingV1.Number(span.From); var to=StockRmaPostingV1.Number(span.To);
            var covered=await _db.Database.SqlQuery<decimal>($"""
                SELECT coalesce(sum(least(range_to,{to})-greatest(range_from,{from})),0) AS "Value"
                FROM cp6_stock_posting_v1.root_legs WHERE tenant_id={_db.CurrentTenantId} AND terminal_owner={reference.Owner}
                AND terminal_id={id} AND root_id={span.RootId} AND ordinal=1 AND account_digest={StockPostingLegsV1.Account(effect.From)}
                AND range_from<{to} AND range_to>{from}
                """).SingleAsync(ct);
            if (covered!=to-from) throw Error("STOCK_RETURN_ORIGINAL_MISMATCH",409);
        }
    }

    private async Task<Guid[]> ApplyQuantityLine(OperationsAccessV1 access,string kind,Guid operation,
        StockPostingLineEffectV1 effect,StockPostingLineAuthorityV1 facts,CancellationToken ct,StockIqcUseV1.Held? quality = null,
        StockCapacityGroupV1? capacityGroup=null,MoveStockMetadata? arrival=null)
    {
        var ids=new List<Guid>();
        var claimed=facts.Claims.SelectMany(c=>c.Spans).Sum(s=>StockRmaPostingV1.Number(s.To)-StockRmaPostingV1.Number(s.From));
        var metadata=arrival ?? new MoveStockMetadata(facts.Dimensions.Owner.Kind,facts.OwnerCode,facts.Unit.Id,null,null,null,null,
            facts.QualityState=="RELEASED" ? StockQcStatus.Passed : StockQcStatus.Pending,false);
        foreach(var leg in new[]{effect.From,effect.To}.Where(l=>l.Kind=="LOCATION"))
        {
            var warehouse=await _db.Warehouses.AsNoTracking().Where(w=>w.Id==leg.Warehouse && !w.IsDeleted)
                .Select(w=>w.WarehouseCd).SingleOrDefaultAsync(ct) ?? throw StockBirthDisclosureV1.Hidden();
            var location=await access.TransferLocations().SingleOrDefaultAsync(l=>l.Id==leg.Location && l.WarehouseCd==warehouse,ct)
                ?? throw StockBirthDisclosureV1.Hidden();
            await access.RequireStockKey(warehouse,location.LocationCd,facts.ProductCode,facts.LotCode,leg.Delta>0,ct);
            await access.GuardNewLocationUse(warehouse,location.LocationCd,ct);
            var current=await _db.Stocks.AsNoTracking().SingleOrDefaultAsync(s=>s.WarehouseCd==warehouse &&
                s.LocationCd==location.LocationCd && s.ProductCd==facts.ProductCode && s.LotNo==facts.LotCode && !s.IsDeleted,ct);
            var allocated=leg.Delta<0 ? -claimed : claimed;
            if (leg.Delta<0)
            {
                if (current==null || current.PhysicalQty+leg.Delta<0 || current.AllocatedQty+allocated<0 ||
                    current.AvailableQty+leg.Delta-allocated<0) throw Error("STOCK_QUANTITY_UNAVAILABLE",422);
                metadata=MoveStockMetadata.From(current);
                if (metadata.OwnerType!=facts.Dimensions.Owner.Kind || metadata.OwnerCd!=facts.OwnerCode || metadata.UnitCd!=facts.Unit.Id ||
                    metadata.RecallFlag || kind is "SHIP" or "CONSUME" && metadata.QcStatus!=StockQcStatus.Passed &&
                    !(metadata.QcStatus==StockQcStatus.Pending && quality != null && effect.Spans.Length != 0 &&
                        effect.Spans.All(span => span.RootId == quality.Root)))
                    throw Error("STOCK_POOL_DIMENSION_CONFLICT",409);
            }
            else
            {
                if (current!=null && MoveStockMetadata.From(current)!=metadata) throw Error("STOCK_POOL_DIMENSION_CONFLICT",409);
                if(capacityGroup==null)
                {
                    var occupied=await _db.Stocks.Where(s=>s.WarehouseCd==warehouse && s.LocationCd==location.LocationCd && !s.IsDeleted)
                        .SumAsync(s=>s.PhysicalQty,ct);
                    if (location.CapacityQty>0 && occupied+location.ReservedCapacityQty+leg.Delta>location.CapacityQty)
                        throw Error("STOCK_LOCATION_CAPACITY_EXCEEDED",409);
                }
            }
            var type=kind switch { "MOVE" or "TRANSIT_DISPATCH" or "TRANSIT_RECEIVE"=>WmsTxnType.MOVE,
                "SHIP" or "CONSUME"=>WmsTxnType.OUT,"ADJUSTMENT"=>WmsTxnType.ADJ,_=>WmsTxnType.IN };
            var request=new StockMovementRequest { TxnType=type,WarehouseCd=warehouse,LocationCd=location.LocationCd,
                ProductCd=facts.ProductCode,LotNo=facts.LotCode,Qty=type==WmsTxnType.OUT ? -leg.Delta : leg.Delta,
                RelatedType="STOCK-POSTING",RelatedNo=operation.ToString("D"),OperatorCd=access.Actor };
            metadata.CopyTo(request);
            var number=await ApplyInternalAsync(request,false,ct,moveMetadata:metadata,preserveReservations:true,
                posting:new(QuantityOwner,operation,facts.Dimensions,allocated,facts.Places.Single(p=>p.Location==leg.Location && p.Warehouse==leg.Warehouse).Site));
            ids.Add(await _db.StockTransactions.Where(t=>t.TxnNo==number).Select(t=>t.Id).SingleAsync(ct));
        }
        return ids.ToArray();
    }
}
