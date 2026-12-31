using System.Text.Json;
using CP6.Core.Services.Erp;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using static CP6.Core.Services.Pur.PrIntakeWire;
using Po = CP6.Core.Services.Pur.PurchaseOrderCommercialOwner;

namespace CP6.Core.Services.Pur;

public sealed partial class PurchaseRequestSourceOwner
{
    // 重新验证本组的叶和商业原件，其他组已经执行或换代不影响本组。
    private async Task<Frame> CurrentGroup(Access a,UnitOfConversion u,bool hold,CancellationToken ct)
    {
        var f=await FrameFor(a,u.Batch.Pr,ct);
        Need(f.Head.Revision==u.Batch.Revision,"VERSION_CHANGED",412);
        var rows=u.Plan.Rows;
        var source=await ConversionSources(a,f,rows.Select(r=>r.Grant).ToArray(),hold,ct,u.Head.Claims);
        VerifyApproval(u,source);
        var choices=await ChoicesFor(a,f,rows.Select(r=>Id(r.Selection.Id)).ToArray(),null,null,ct,originalBuyer:u.Batch.Actor);
        var byId=choices.ToDictionary(x=>x.Document.SelectionRef);
        var records=await CommercialRecords(a,f,choices,ct);
        foreach(var row in rows)
        {
            var leaf=WholeLeaf(source,row.Line.ToString("D"),Local(row.Grant),row.Quantity,row.Uom);
            Need(leaf.Leaf.Row.Version==row.Version+(u.Head.Claims==null?0:1) &&
                JsonElement.DeepEquals(leaf.Leaf.Share,row.Share),"SOURCE_VERSION_CONFLICT",409);
            var choice=byId.GetValueOrDefault(row.Selection)??throw Error(Unresolved);
            var result=ResolveChoice(a,source,leaf,choice,records,clock.GetUtcNow());
            Need(result.Issue==null && result.Offer!=null && result.Choice.Document.BasisRef==row.Basis &&
                result.Choice.Document.Proofs.SequenceEqual(row.Proofs) &&
                result.Originals[1].AsSpan().SequenceEqual(Canonical(row.Offer)),result.Issue??Unresolved);
            a.RequireUntil(result.Until);
        }
        return f;
    }

    // 建批时保留原买方及授权快照。接手人由当前读写门、字段、范围和原件读权判定，不能替换批准或政策。
    private static void VerifyApproval(UnitOfConversion u,ConversionSource source)
    {
        var saved=ReadCommercial<JsonElement>(u.Plan.Authorization);
        var current=ReadCommercial<JsonElement>(source.Authorization);
        Need(saved.GetProperty("userId").GetGuid()==u.Batch.Actor &&
            new[]{"tenantId","environment","pr","legal","site","policy","submission","receiptId","unit","subject","version"}
                .All(name=>JsonElement.DeepEquals(saved.GetProperty(name),current.GetProperty(name))),
            "PR_APPROVAL_REQUIRED",409);
    }

    private static Progress ReplaceStep(Progress h,int i,Transport step)
    {
        var steps=h.Steps.ToArray();
        steps[i]=step;
        return h with {Steps=steps};
    }

    private async Task MarkFailure(Guid id,long version,int index,string code,bool uncertain,bool resume,CancellationToken ct)
    {
        await Run(null,true,async(a,t)=>
        {
            var u=await Unit(a,id,t,true,resume);
            if(u.Group.Version!=version) return false;
            var h=u.Head;
            var step=h.Steps[index];
            var terminal=!uncertain && h.Claims==null && code is ("PR_APPROVAL_REQUIRED" or "VERSION_CHANGED" or
                "COMMERCIAL_BASIS_UNRESOLVED" or "SOURCE_BUDGET_EXCEEDED" or "SOURCE_VERSION_CONFLICT" or
                "SOURCE_VERSION_CHANGED" or "SOURCE_UNREGISTERED" or "PO_PREPARATION_CLOSED" or "PO_REVISION_CONFLICT");
            var state=uncertain?"UNKNOWN":terminal?"REJECTED_NO_EFFECT":"BLOCKED";
            var next=ReplaceStep(h,index,step with {State=uncertain?"UNKNOWN":"REJECTED",Observed=Instant(clock.GetUtcNow())});
            await Advance(u,next with {State=state,Error=code},t);
            return true;
        },ct);
    }

    private static Po.DirectCommand OriginalStep(Transport step)=>
        new(step.Key,step.Path??throw Error("ORIGINAL_UNAVAILABLE",503),step.Request??throw Error("ORIGINAL_UNAVAILABLE",503));

    // 只在命令锁内核对原文和可能的创建效果。未登记不释放占用，重入仍经过原命令锁和参加者最终门。
    private Task<RfqReply?> ObserveStep(UnitOfConversion before,int index,Po po,CancellationToken ct)=>
        Run<RfqReply?>(null,false,async(a,t)=>
        {
            var u=await Unit(a,before.Group.Id,t,true,true);
            Need(u.Group.Version==before.Group.Version,"VERSION_CHANGED",412);
            var observation=await po.ObserveDirect(db.Database.CurrentTransaction!.GetDbTransaction(),a.Actor.UserId,
                OriginalStep(u.Head.Steps[index]),u.Head.Preparation,u.Head.Creation,u.Plan.PreparationBody,t);
            a.RequireUntil(observation.Until);
            return observation.Reply;
        },ct);

    // 发送前提交原键和准确字节。中途取消保留 SENT，下一次办理先核实该步。
    private async Task Drive(Guid id,Po po,string expectedVersion,bool resume,CancellationToken ct)
    {
        for(var pass=0;pass<4;pass++)
        {
            var unit=await Run(null,false,(a,t)=>Unit(a,id,t,true,resume),ct);
            // 建批提交后其他设备已能接手。只推进本次登记或本调用上一步刚提交的版本。
            if(RowVersion(id,unit.Group.Version)!=expectedVersion) return;
            var h=unit.Head;
            if(h.State is "SUCCEEDED" or "REJECTED_NO_EFFECT") return;
            var i=h.Preparation==null?0:h.Creation==null?1:2;
            var step=h.Steps[i];
            var version=unit.Group.Version;
            var lookup=step.State is "SENT" or "UNKNOWN";
            var sent=lookup;
            var answered=false;
            try
            {
                if(i==2 && h.Claims==null)
                {
                    await ClaimGroup(unit,po,resume,ct);
                    expectedVersion=RowVersion(id,version+1);
                    continue;
                }
                var reply=resume && (lookup || step.Attempt>0) ? await ObserveStep(unit,i,po,ct) : null;
                var replay=reply!=null;
                if(reply==null)
                {
                    // 查回已有订单不写认证根，也不尝试终止。只有尚未得到原件的占用才进入双证明核对。
                    if(resume && i==2 && h.Claims!=null && await CloseDirect(unit,po,ct)) return;
                    var sending=step with {State="SENT",Attempt=step.Attempt+1,Observed=Instant(clock.GetUtcNow())};
                    await Run(null,true,async(a,t)=>
                    {
                        var u=await Unit(a,id,t,true,resume);
                        Need(u.Group.Version==version,"VERSION_CHANGED",412);
                        await CurrentGroup(a,u,true,t);
                        await Advance(u,ReplaceStep(h,i,sending) with {State=i==0?"REGISTERING":i==1?"VALIDATING":"EXECUTING",
                            Error=null,Sender=a.Actor.UserId,Recover=resume},t);
                        return true;
                    },ct);
                    version++;
                    step=sending;
                    sent=true;
                    lookup=false;
                    reply=await po.Write(i==0?"preparation.create":i==1?"preparation.validate":"create.execute",
                        i==0?null:h.Preparation,step.Path!,step.Key,step.Request!,ct);
                }
                answered=true;
                if(replay && i==2)
                {
                    var original=await po.CreationResult(h.Creation!.Value,ct);
                    var data=RfqCommercialWire.Parse<JsonElement>(reply.Body).GetProperty("data");
                    Need(Po.Canonical(original).AsSpan().SequenceEqual(Po.Canonical(data)),"GROUP_IDENTITY_CONFLICT",409);
                }
                if(!await AcceptReply(id,version,i,reply,po,resume,ct)) return;
                expectedVersion=RowVersion(id,version+1);
            }
            catch(OrderPriceCorrectionException e)
            {
                var uncertain=lookup || answered || sent && e.Message is "PO_OUTCOME_UNKNOWN" or "OPERATIONS_OUTCOME_UNKNOWN";
                var code=e.Message=="PO_NOT_FOUND" && !lookup ? "OWNER_PARTICIPANT_UNPROVEN":e.Message;
                await MarkFailure(id,version,i,code,uncertain,resume,ct);
                return;
            }
            catch(PostgresException e) when(e.SqlState=="23505" && e.TableName=="pr_conversion_groups")
            {
                await MarkFailure(id,version,i,"GROUP_IDENTITY_CONFLICT",true,resume,ct);
                return;
            }
            catch(NpgsqlException e) when(e is not PostgresException || e.IsTransient)
            {
                await MarkFailure(id,version,i,"OWNER_PARTICIPANT_UNPROVEN",sent,resume,ct);
                return;
            }
        }
    }

    private async Task<bool> AcceptReply(Guid id,long version,int i,RfqReply reply,Po po,bool resume,CancellationToken ct)
    {
        return await Run(null,true,async(a,t)=>
        {
            var u=await Unit(a,id,t,true,resume);
            if(u.Group.Version!=version) return false;
            var h=u.Head;
            var step=h.Steps[i];
            var body=RfqCommercialWire.Parse<JsonElement>(reply.Body);
            if(i<2 && reply.Status==200 && h.Claims==null && body.GetProperty("outcome").GetString()=="CANCELLED_NO_EFFECT")
            {
                Need(body.GetProperty("commandId").GetGuid()==step.Key && body.GetProperty("effect").GetString()=="LOCAL_COMMAND_FENCED"
                    && body.GetProperty("requestHash").GetString()==step.RequestHash && body.GetProperty("originalMethod").GetString()=="POST"
                    && body.GetProperty("originalPath").GetString()==step.Path,"GROUP_IDENTITY_CONFLICT",409);
                await Advance(u,NoEffect(h,i),t);
                return true;
            }
            Need(reply.Status is 200 or 201 && body.GetProperty("commandId").GetGuid()==step.Key &&
                body.GetProperty("requestHash").GetString()==step.RequestHash && body.GetProperty("outcome").GetString()=="SUCCEEDED" &&
                body.GetProperty("targetId").GetGuid()==(i==0?step.Key:h.Preparation),"GROUP_IDENTITY_CONFLICT",409);
            var data=body.GetProperty("data");
            var at=Instant(clock.GetUtcNow());
            var next=ReplaceStep(h,i,step with {Observed=at,State="SUCCEEDED",Result=reply.Body}) with {Error=null};
            if(i==2)
            {
                var result=await IngestCreation(a,u,body,reply.Body,t);
                next=next with {State="SUCCEEDED",Result=result};
            }
            else
            {
                var prepared=data.GetProperty("id").GetGuid();
                var tag=data.GetProperty("version").GetString();
                Need(prepared!=Guid.Empty && !string.IsNullOrEmpty(tag) &&
                    body.GetProperty("resource").GetProperty("id").GetGuid()==prepared &&
                    body.GetProperty("resource").GetProperty("version").GetString()==tag &&
                    data.GetProperty("state").GetString()==(i==0?"DRAFT":"VALIDATED") &&
                    JsonElement.DeepEquals(data.GetProperty("input"),JsonSerializer.Deserialize<JsonElement>(u.Plan.PreparationBody)),
                    "GROUP_IDENTITY_CONFLICT",409);
                if(i==0)
                {
                    Need(data.GetProperty("creationKey").ValueKind==JsonValueKind.Null,"GROUP_IDENTITY_CONFLICT",409);
                    next=ReplaceStep(next,1,h.Steps[1] with {Path=PoApi+$"preparations/{prepared:D}/validate",
                        Request=Po.Canonical(new {expectedVersion=tag})}) with {Preparation=prepared,State="VALIDATING"};
                }
                else
                {
                    Need(prepared==h.Preparation,"GROUP_IDENTITY_CONFLICT",409);
                    var bound=await BindGroup(a,u,po,data,t);
                    next=ReplaceStep(next,2,h.Steps[2] with {Path=PoApi+$"preparations/{prepared:D}/create-order",
                        Request=Po.Canonical(new {expectedVersion=tag,expectedValidatedSnapshotHash=data.GetProperty("validatedSnapshotHash")})})
                        with {Creation=data.GetProperty("creationKey").GetGuid(),Bound=bound,State="BOUND"};
                }
            }
            await Advance(u,next,t);
            return true;
        },ct);
    }
}
