using System.Text.Json;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.RmaFormalStoreV1;
using static CP6.Core.Services.Wms.Reservations.RsvRules;

namespace CP6.Core.Services.Wms.Reservations;

internal sealed partial class ReservationSessionV1
{
    // 原键索引只证明登记意图。只有已提交的 use 或 absent 才是登记决定。
    private async Task<JsonElement> RegistrationView(ReservationStoreV1.Entry? entry)
    {
        if(entry==null)return Element(new {state="UNKNOWN"});
        if(entry.Step=="absent")return Element(new {state="CLOSED_NEVER_REGISTERED",closureId=entry.Id});
        var use=entry.Value<RsvUse>();
        var outcome=(await store.Action(use.UseId,"outcome",ct))?.Value<RsvUseFact>();
        return Element(new {state="FOUND",use=UseView(use,outcome,await store.Protection(use.UseId,ct)!=null)});
    }

    private async Task<JsonElement> LookupUse()
    {
        await access.ActionAsync(OperationsOwnerV1.Stock,"rsv-use-register",ct);
        var key=Parse<RsvUseLookup>(Body);
        if(!Named(key.Producer,64) || !Named(key.UseRequestKey))throw Invalid();
        var (r,effect,_)=await CurrentReservation(key.ReservationId);
        if(effect.Stock.Subject!=key.ClaimId)throw Hidden();
        var slot=await store.Slot(key.Producer,key.UseRequestKey,ct);
        if(slot==null || slot.RequestId!=r.Id || slot.ClaimId!=key.ClaimId)return await RegistrationView(null);
        var input=slot.Value<RsvUseSlot>().Input;
        var decisions=await store.Decisions(key.Producer,input.ExecutionIdentity.Id,ct);
        return await RegistrationView(decisions.SingleOrDefault(e=>e.ClaimId==key.ClaimId && e.RequestId==r.Id));
    }

    private async Task<JsonElement> RegisterUse(bool closeAbsent=false)
    {
        await access.ActionAsync(OperationsOwnerV1.Stock,"rsv-use-register",ct);
        if(closeAbsent)await access.ActionAsync(OperationsOwnerV1.Stock,"rsv-use-close",ct);
        var input=Parse<RsvUseInput>(Body);
        ReservationUseGateV1.Validate(input);
        var (r,effect,position)=await CurrentReservation(input.ReservationId);
        if(input.ClaimId!=effect.Stock.Subject)throw Hidden();
        var execution=input.ExecutionIdentity;
        var slot=await store.Slot(input.Producer,input.UseRequestKey,ct);
        var decisions=await store.Decisions(input.Producer,execution.Id,ct);
        var original=decisions.SingleOrDefault(x=>x.ClaimId==input.ClaimId);
        if(slot!=null && (slot.RequestId!=r.Id || Digest(slot.Value<RsvUseSlot>().Input)!=Digest(input)))
            throw Error("USE_IDENTITY_CONFLICT",409);
        if(original!=null)
        {
            if(original.RequestId!=r.Id)throw Hidden();
            if(slot==null || Digest(original.Value<RsvUseSlot>().Input)!=Digest(input))throw Error("USE_IDENTITY_CONFLICT",409);
            if(!closeAbsent && original.Step=="absent")throw Error("USE_REGISTRATION_CLOSED",409);
            var result=await RegistrationView(original);
            return await store.Record(cmd,r,original.Id,null,closeAbsent?result:result.GetProperty("use"),ct);
        }

        var header=await store.Group(input.Producer,execution.Id,ct);
        if(header==null && (decisions.Length!=0 || slot!=null) || header!=null && slot?.ActionId!=header.Id)
            throw Error("USE_IDENTITY_CONFLICT",409);
        var ranges=closeAbsent && slot!=null?slot.Value<RsvUseSlot>().Demand:UseRanges(r,position,input);
        var (signed,roster)=await ReservationUseGateV1.Admit(db,access,authority,r,input,ranges,ct,cmd.Step);
        if(header!=null && header.Value<RsvUseGroup>().Roster!=roster)throw Error("USE_FENCE_CHANGED",409);
        if(header!=null && (signed==null || signed.Digest!=header.Value<RsvUseGroup>().Digest ||
            Digest(ranges)!=Digest(slot!.Value<RsvUseSlot>().Demand)))throw Error("USE_IDENTITY_CONFLICT",409);
        // 首次缺席关闭仍须核齐并绑定全部原槽。关闭不产生使用，不要求选择内的空余仍可用。
        (RsvRequest Request,RsvRange[] Demand)[] members=[];
        if(signed!=null && (!closeAbsent || header==null))
            members=closeAbsent?await CheckStageMembers(signed.Stage):await CheckStage(signed.Stage);
        var id=Guid.NewGuid();
        if(header==null)
        {
            if(signed!=null)
            {
                await AppendGroup(r,input,signed,members);
            }
            else
            {
                if(closeAbsent)throw Error("USE_ADMISSION_UNKNOWN",409);
                await AddSlot(r,input,ranges,id);
            }
        }

        if(closeAbsent)
        {
            await store.Append(r,id,input.ReservationId,input.ClaimId,id,"absent",1,new RsvUseSlot(input,ranges),
                "USE_CLOSED_NEVER_REGISTERED",ct,execution);
            return await store.Record(cmd,r,id,null,Element(new {state="CLOSED_NEVER_REGISTERED",closureId=id}),ct);
        }
        var item=await AppendUse(r,input,ranges,roster,id);
        return await store.Record(cmd,r,id,null,UseView(item,null),ct);
    }

    private async Task AppendGroup(RsvRequest r,RsvUseInput input,RsvUseGroup signed,
        (RsvRequest Request,RsvRange[] Demand)[] members)
    {
        var groupId=Guid.NewGuid();
        await store.Append(r,groupId,input.ReservationId,input.ClaimId,groupId,"useGroup",1,signed,
            "USE_GROUP_FROZEN",ct,input.ExecutionIdentity);
        foreach(var (member,current) in signed.Stage.Claims.Zip(members))
        {
            if(await store.Slot(member.Producer,member.UseRequestKey,ct)!=null)throw Error("USE_IDENTITY_CONFLICT",409);
            await AddSlot(current.Request,member,current.Demand,groupId);
        }
    }

    private async Task<RsvUse> AppendUse(RsvRequest r,RsvUseInput input,RsvRange[] ranges,FulfilmentRefV1? roster,Guid id)
    {
        var digest=roster==null?Hash("RSV-USE-1",new {r.Reference,input,ranges}):
            Hash("RSV-USE-ROSTER-1",new {r.Reference,input,ranges,roster});
        var item=new RsvUse(id,new(Owner,id.ToString("D"),"1",digest),input,ranges,roster);
        await store.Append(r,id,input.ReservationId,input.ClaimId,id,"use",1,item,"USE_REGISTERED",ct,input.ExecutionIdentity);
        return item;
    }

    private Task AddSlot(RsvRequest r,RsvUseInput input,RsvRange[] ranges,Guid group)=>
        store.Append(r,Guid.NewGuid(),input.ReservationId,input.ClaimId,group,"useSlot",1,
            new RsvUseSlot(input,ranges),"USE_KEY_BOUND",ct,input.ExecutionIdentity with {Id=input.UseRequestKey});

    private async Task DiscloseBatch(ReservationStoreV1.Entry protection)
    {
        var first=(await store.Get(protection.ActionId!.Value,"use",ct)).Value<RsvUse>().Input;
        foreach(var entry in await store.Decisions(first.Producer,first.ExecutionIdentity.Id,ct))
        {
            var r=await store.Request(entry.RequestId,ct);
            await Disclose(r);
            await CheckMembers(await StockReservationPoolV1.Capture(db,access,r.Source.Dimensions,ct));
        }
    }

    private async Task<JsonElement> PrepareUses(bool protect)
    {
        await access.ActionAsync(OperationsOwnerV1.Stock,"rsv-use-register",ct);
        if(protect)await access.ActionAsync(OperationsOwnerV1.Stock,"rsv-use-close",ct);
        var batch=Parse<RsvUseBatch>(Body);
        var identity=batch.ExecutionIdentity;
        if(!Ref(identity) || batch.Uses is not {Length:>0 and <=500} ||
           batch.Uses.Any(x=>x==null || x.UseId==Guid.Empty || !Version(x.ExpectedUseRevision)))throw Invalid();
        var header=await store.Group(identity.Owner,identity.Id,ct);
        RsvUseGroup group;
        (RsvRequest Request,RsvUse Use)[] members;
        if(header==null)
        {
            // 旧单笔保留原 Use 和原键。仅接受来源对该笔补齐的完整单笔选择，不能追认另一个执行。
            if(batch.Uses.Length!=1)throw Hidden();
            var entry=await store.Get(batch.Uses[0].UseId,"use",ct);
            var use=entry.Value<RsvUse>();
            var input=use.Input;
            var (request,effect,position)=await CurrentReservation(input.ReservationId);
            if(request.Id!=entry.RequestId || input.ExecutionIdentity!=identity || input.ClaimId!=effect.Stock.Subject)throw Hidden();
            if(input.Action!="MOVE" || await store.Action(use.UseId,"outcome",ct)!=null ||
               (await store.Slot(input.Producer,input.UseRequestKey,ct))?.ActionId!=use.UseId ||
               Digest(UseRanges(request,position,input))!=Digest(use.Demand))throw Error("USE_GROUP_INCOMPLETE",409);
            group=(await ReservationUseGateV1.Admit(db,access,authority,request,input,use.Demand,ct,cmd.Step,use)).Group
                ??throw Error("USE_GROUP_INCOMPLETE",409);
            if(group.Stage.Claims.Length!=1)throw Error("USE_GROUP_INCOMPLETE",409);
            await CheckStage(group.Stage);
            if(protect)await store.Append(request,Guid.NewGuid(),input.ReservationId,input.ClaimId,use.UseId,
                "useGroup",1,group,"USE_GROUP_FROZEN",ct,identity);
            members=[(request,use)];
        }
        else
        {
            group=header.Value<RsvUseGroup>();
            await CheckStage(group.Stage);
            members=await ReservationUseGateV1.Members(store,header,ct);
        }
        if(group.Stage.Claims[0].ExecutionIdentity!=identity || batch.Uses.Length!=members.Length ||
           !members.Select(x=>x.Use.UseId).ToHashSet().SetEquals(batch.Uses.Select(x=>x.UseId)))
            throw Error("USE_GROUP_INCOMPLETE",409);
        if(batch.Uses.Any(x=>x.ExpectedUseRevision!="1"))throw Error("USE_REVISION_STALE",409);
        var views=new List<JsonElement>();
        Guid? first=null;
        foreach(var (r,use) in members)
        {
            if(await store.Protection(use.UseId,ct)!=null)throw Error("USE_REVISION_STALE",409);
            if(header!=null)
            {
                var signed=await ReservationUseGateV1.Admit(db,access,authority,r,use.Input,use.Demand,ct,cmd.Step,use);
                if(signed.Group?.Digest!=group.Digest || signed.Roster!=group.Roster)throw Error("USE_IDENTITY_CONFLICT",409);
            }
            if(protect)
            {
                var id=Guid.NewGuid();
                first??=id;
                await AppendProtection(r,id,use,group);
            }
            views.Add(UseView(use,null,protect));
        }
        var result=Element(new {state=protect?"EXECUTION_UNKNOWN":"READY",groupDigest=group.Digest,uses=views});
        return protect?await store.Record(cmd,members[0].Request,first!.Value,null,result,ct):result;
    }

    private Task AppendProtection(RsvRequest r,Guid id,RsvUse use,RsvUseGroup group) =>
        store.Append(r,id,use.Input.ReservationId,use.Input.ClaimId,use.UseId,"unknown",2,
            new RsvUseProtection(use.Reference,"1",group.Digest,"EXECUTION_UNKNOWN"),"USE_EXECUTION_UNKNOWN",ct);
}
