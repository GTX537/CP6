using System.Globalization;
using System.Text.Json;
using CP6.Core.Services.Erp;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static CP6.Core.Services.Pur.PrIntakeWire;
using Po = CP6.Core.Services.Pur.PurchaseOrderCommercialOwner;

namespace CP6.Core.Services.Pur;

public sealed partial class PurchaseRequestSourceOwner
{
    private sealed record NewGroup(Guid Id,string Identity,Proposal Plan,Progress Initial);
    private static RfqRef PoReference(PrNativeRef r)=>new(r.Owner,r.Id,r.Version);
    private static NewGroup Propose(Frame f,SavedConversion saved,JsonElement view,JsonElement frozen)
    {
        var identity=view.GetProperty("previewGroupKey").GetString()!;
        Need(identity==frozen.GetProperty("previewGroupKey").GetString(),"PREVIEW_MISMATCH",409);
        var target=frozen.GetProperty("targetCommercialPayloadCanonicalBytesBase64").GetBytesFromBase64();
        var payload=ReadCommercial<JsonElement>(target);
        var mappings=frozen.GetProperty("mappingEvidenceCanonicalBytesBase64").EnumerateArray()
            .Select(m=>m.GetBytesFromBase64()).ToArray();
        var rows=new List<ConversionRow>();
        var draft=new List<Po.PreparationLine>();
        foreach(var original in frozen.GetProperty("originals").EnumerateArray())
        {
            var index=rows.Count;
            var input=Parse<ConversionAllocation>(original.GetProperty("input"));
            var originals=original.GetProperty("originals");
            var choice=ReadCommercial<SelectionDocument>(originals[0].GetBytesFromBase64());
            var offer=ReadCommercial<JsonElement>(originals[1].GetBytesFromBase64());
            var line=payload.GetProperty("lines")[index];
            var map=ReadCommercial<JsonElement>(mappings[index]);
            var version=long.Parse(map.GetProperty("sourceVersion").GetString()!,CultureInfo.InvariantCulture);
            var row=new ConversionRow(Id(input.GrantRef.Id),Id(input.PrLineId),version,
                line.GetProperty("quantity").GetString()!,input.UomCode,Guid.NewGuid(),original.GetProperty("share"),
                offer,line,choice.SelectionRef,choice.BasisRef,choice.Proofs);
            rows.Add(row);
            draft.Add(new(row.DraftLine.ToString("D"),line.GetProperty("itemKey").GetString(),row.Quantity,row.Uom,
                null,null,PoReference(row.Selection),PoReference(row.Basis),null));
        }
        var provisional=Element(new {stage="PROVISIONAL",supplierKey=view.GetProperty("supplierKey"),siteKey=f.Head.Site,
            buyerKey=view.GetProperty("buyerKey"),orderKind=view.GetProperty("orderKind"),allocations=view.GetProperty("allocations"),
            generation="1",provisionalGroupDigest=Digest(Canonical(Element(new {identity,view,frozen}))),
            commercialPayloadHash=view.GetProperty("commercialPayloadHash"),mappingRefs=view.GetProperty("mappingRefs"),
            targetCommercialPayloadCanonicalBytesBase64=target,mappingEvidenceCanonicalBytesBase64=mappings});
        var body=Po.Canonical(new Po.PreparationInput(view.GetProperty("supplierKey").GetString(),f.Head.Site,
            view.GetProperty("buyerKey").GetString()!,view.GetProperty("orderKind").GetString()!,f.Grant.Date,
            null,null,draft.ToArray()));
        Need(body.Length<=2097152,"FIELD_INVALID",422);
        var keys=new[]{"PREPARATION","VALIDATE","CREATE_ORDER"}.Select(s=>new Transport(s,Guid.NewGuid(),"NOT_SENT",
            0,s=="PREPARATION"?PoApi+"preparations":null,s=="PREPARATION"?body:null,null,null)).ToArray();
        return new(Guid.NewGuid(),identity,new(provisional,rows.ToArray(),saved.Authorization,body),
            new("DRAFT",keys,null,null,null,null,null,null));
    }

    private async Task InsertGroup(Guid batch,int ordinal,NewGroup group,DateTimeOffset at,CancellationToken ct)
    {
        var steps=group.Initial.Steps;
        var grants=group.Plan.Rows.Select(r=>r.Grant).ToArray();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_main_owner_v1.pr_conversion_groups
              VALUES({Tenant},{group.Id},{batch},{ordinal},{group.Identity},{Canonical(Element(group.Plan))},1,NULL,NULL);
            INSERT INTO cp6_main_owner_v1.pr_conversion_versions
              VALUES({Tenant},{group.Id},1,{Canonical(Element(group.Initial))},{at});
            INSERT INTO cp6_main_owner_v1.pr_conversion_transport
              SELECT {Tenant},{group.Id},s,k FROM unnest({steps.Select(s=>s.Step).ToArray()},{steps.Select(s=>s.Key).ToArray()}) x(s,k);
            INSERT INTO cp6_main_owner_v1.pr_conversion_allocations(tenant_id,grant_id,group_id)
              SELECT {Tenant},id,{group.Id} FROM unnest({grants}) x(id) ORDER BY id
            """,ct);
    }

    private async Task<Guid?> PriorConversion(Access a,Frame f,Guid key,string kind,byte[] input,CancellationToken ct)
    {
        if(await FindChange(key,ct) is not {} prior) return null;
        Need(await CanReadChange(a,f,key,prior,ct),"NOT_FOUND",404);
        Need(prior.Kind==kind && prior.Body.AsSpan().SequenceEqual(input),"INTENT_PAYLOAD_CONFLICT",409);
        var result=await ChangeResult(a,f,key,prior,ct);
        return result.GetProperty("resource").GetProperty("id").GetGuid();
    }

    internal async Task<JsonElement> StartConversion(Guid pr,string header,JsonElement raw,Po? po,CancellationToken ct)
    {
        var request=Parse<StartRequest>(raw);
        var key=Id(request.CommandId);
        var preview=Id(request.PreviewToken);
        Need(request.Schema==Manual && header==request.CommandId,"IDEMPOTENCY_KEY_INVALID",400);
        var input=Canonical(raw);
        async Task<(Guid Batch,Guid[] Groups)> Register(bool replay)=>await Run<(Guid,Guid[])>(null,!replay,async (a,t)=>
        {
            var f=await BatchAccess(a,pr,t);
            if(!replay) await LockChange(key,t);
            if(await PriorConversion(a,f,key,BatchKind,input,t) is {} prior) return (prior,[]);
            await BatchAccess(a,pr,t,true);
            var saved=await FindConversion(a,pr,null,preview,t)??throw Error("NOT_FOUND",404);
            var original=ConversionRequest(ReadCommercial<JsonElement>(saved.Input));
            var view=await InspectConversion(a,f,original,saved.Input,saved,false,!replay,t);
            Need(request.ExpectedRowVersion==original.ExpectedRowVersion,"VERSION_CHANGED",412);
            Need(request.IntentDigest==Digest(saved.Input),"PREVIEW_MISMATCH",409);
            var groups=view.GetProperty("groups").EnumerateArray().ToArray();
            Need(groups.All(x=>x.GetProperty("eligible").GetBoolean()),Unresolved);
            Need(groups.All(x=>x.GetProperty("buyerKey").GetGuid()==a.Actor.UserId),"NOT_FOUND",404);
            Need(po!=null && po.ParticipatesIn(db,this),"OWNER_PARTICIPANT_UNPROVEN",503);
            var evidence=ReadCommercial<JsonElement>(saved.Evidence).GetProperty("groups");
            var records=groups.Select((g,i)=>Propose(f,saved,g,evidence[i])).ToArray();
            var grants=records.SelectMany(g=>g.Plan.Rows.Select(x=>x.Grant)).ToArray();
            Need(!await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_main_owner_v1.pr_conversion_allocations
                  WHERE tenant_id={Tenant} AND active AND grant_id=ANY({grants})) AS "Value"
                """).SingleAsync(t),"SOURCE_BUDGET_EXCEEDED",409);
            // 同一胜者建批后可能立刻再取认证根。写事务两次被 40001 中止时，只在新读快照内认已提交事实。
            // 既无原命令也无实际竞争份额，必须仍报可重试的技术回滚。
            Need(!replay,"TECHNICAL_RETRY",503);
            var batch=Guid.NewGuid();
            var at=Instant(clock.GetUtcNow());
            var manifest=Canonical(Element(new {pr,preview,request.IntentDigest,groups=records.Select(r=>
                new {groupId=r.Id,r.Identity,hash=Fingerprint(r.Plan)})}));
            // 直到原件、准备参加者和所有叶均已核齐，才允许首笔业务写。
            var changed=await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE cp6_main_owner_v1.pr_conversion_control SET state='CONSUMED',consumed_by={key}
                WHERE tenant_id={Tenant} AND preview_id={preview} AND state='ACTIVE' AND consumed_by IS NULL
                  AND snapshot_hash={saved.Hash}
                """,t);
            Need(changed==1,"PREVIEW_ALREADY_CONSUMED",409);
            await RecordConversion(a,f,key,batch,BatchKind,input,at,t);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_main_owner_v1.pr_conversion_batches VALUES
                  ({Tenant},{batch},{preview},{key},{pr},{f.Head.Revision},{a.Actor.UserId},{a.Environment},{manifest},{at})
                """,t);
            for(var i=0;i<records.Length;i++) await InsertGroup(batch,i+1,records[i],at,t);
            return (batch,records.Select(r=>r.Id).ToArray());
        },ct);
        (Guid Batch,Guid[] Groups) registered;
        try { registered=await Register(false); }
        catch(PostgresException e) when(e.SqlState=="23505" && e.TableName is "pr_changes" or "pr_conversion_batches" or "pr_conversion_allocations")
        { registered=await Register(true); }
        catch(OrderPriceCorrectionException e) when(e.Message=="TECHNICAL_RETRY" && e.InnerException is PostgresException {SqlState:"40001"})
        { registered=await Register(true); }
        foreach(var id in registered.Groups) await Drive(id,po!,RowVersion(id,1),false,ct);
        return await ConversionBatch(registered.Batch,po,ct);
    }

    // 只读核对始终先过原件读门。仅当原预览已由别的命令消费或在数据库时点已过期，迟到的旧请求才必然不能生效。
    internal Task<JsonElement> CheckConversionStart(Guid pr,Guid key,JsonElement raw,Po? po,CancellationToken ct)=>
        Run(null,false,async(a,t)=>
        {
            var request=Parse<StartRequest>(raw);
            Need(request.Schema==Manual && Id(request.CommandId)==key,"IDEMPOTENCY_KEY_INVALID",400);
            var f=await BatchAccess(a,pr,t);
            if(await FindChange(key,t) is {} prior)
            {
                var original=await ChangeResult(a,f,key,prior,t);
                Need(prior.Kind==BatchKind && prior.Body.AsSpan().SequenceEqual(Canonical(raw)),"INTENT_PAYLOAD_CONFLICT",409);
                return original;
            }
            var preview=Id(request.PreviewToken);
            var saved=await FindConversion(a,pr,null,preview,t)??throw Error("NOT_FOUND",404);
            var input=ConversionRequest(ReadCommercial<JsonElement>(saved.Input));
            var closed=false;
            string? code=null;
            try
            {
                var answer=await InspectConversion(a,f,input,saved.Input,saved,true,false,t);
                Need(request.IntentDigest==Digest(saved.Input) && request.ExpectedRowVersion==input.ExpectedRowVersion,
                    "PREVIEW_MISMATCH",409);
                code=answer.GetProperty("code").GetString();
                if(code is "PREVIEW_ALREADY_CONSUMED" or "PREVIEW_EXPIRED")
                {
                    closed=await db.Database.SqlQuery<bool>($"""
                        SELECT EXISTS(SELECT FROM cp6_main_owner_v1.pr_conversion_control
                          WHERE tenant_id={Tenant} AND preview_id={preview} AND cp6_pur_gr_v1.committed_tuple(xmin)
                            AND ((state='CONSUMED' AND consumed_by<>{key}) OR (state='ACTIVE' AND clock_timestamp()>={saved.Expires})))
                          AS "Value"
                        """).SingleAsync(t);
                }
                else
                {
                    await BatchAccess(a,pr,t,true);
                    Need(answer.GetProperty("preview").GetProperty("groups").EnumerateArray()
                        .All(x=>x.GetProperty("eligible").GetBoolean()),Unresolved);
                    Need(po!=null && po.ParticipatesIn(db,this),"OWNER_PARTICIPANT_UNPROVEN",503);
                    var grants=input.Allocations.Select(x=>Id(x.GrantRef.Id)).ToArray();
                    if(await db.Database.SqlQuery<bool>($"""
                        SELECT EXISTS(SELECT FROM cp6_main_owner_v1.pr_conversion_allocations
                        WHERE tenant_id={Tenant} AND active AND grant_id=ANY({grants})) AS "Value"
                        """).SingleAsync(t)) code="SOURCE_BUDGET_EXCEEDED";
                }
            }
            catch(OrderPriceCorrectionException e) when(e.Status is 409 or 410 or 412 or 422){code=e.Message;}
            return Element(new { commandId=key,prId=pr,request=raw,outcome="NOT_OBSERVED",provesNoEffect=closed,
                eligibility=code==null?"UNDETERMINED":"REJECTED",errorCode=code,queryRef=ChangeQuery(key,pr) });
        },ct);

    internal async Task<JsonElement> ResumeConversion(Guid group,string header,JsonElement raw,Po? po,CancellationToken ct)
    {
        var request=Parse<ResumeRequest>(raw);
        var key=Id(request.CommandId);
        Need(request.Schema==Manual && header==request.CommandId,"IDEMPOTENCY_KEY_INVALID",400);
        Need(!string.IsNullOrWhiteSpace(request.Reason) && request.Reason.Length<=500);
        var input=Canonical(raw);
        var run=await Run(null,true,async(a,t)=>
        {
            var u=await Unit(a,group,t,true,true);
            await RequireResultRead(a,u,po,t);
            var f=await FrameFor(a,u.Batch.Pr,t);
            await LockChange(key,t);
            if(await PriorConversion(a,f,key,GroupKind,input,t) is {} prior)
            {
                Need(prior==group,"INTENT_PAYLOAD_CONFLICT",409);
                return false;
            }
            Need(request.ExpectedGroupState==u.Head.State && request.ExpectedGroupRowVersion==RowVersion(group,u.Group.Version),
                "VERSION_CHANGED",412);
            Need(po!=null && po.ParticipatesIn(db,this),"OWNER_PARTICIPANT_UNPROVEN",503);
            // 登记与版本推进互斥。读到新版后仍未登记的旧版本请求，迟到时不能再通过。
            await HoldGroupVersion(u,t);
            await RecordConversion(a,f,key,group,GroupKind,input,Instant(clock.GetUtcNow()),t);
            return u.Head.State is not ("SUCCEEDED" or "REJECTED_NO_EFFECT");
        },ct);
        if(run) await Drive(group,po!,request.ExpectedGroupRowVersion,true,ct);
        return await ConversionGroup(group,po,ct);
    }
}
