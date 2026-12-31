using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using CP6.Core.Services.Sys;
using static CP6.Core.Services.Pur.PrIntakeWire;

namespace CP6.Core.Services.Pur;

public sealed partial class PurchaseRequestSourceOwner
{
    private const string BatchKind="CONVERSION_BATCH", GroupKind="CONVERSION_GROUP", PoApi="/api/pur/po/v1/";
    private sealed record StartRequest(string Schema,string CommandId,string PreviewToken,PrNativeDigest IntentDigest,string ExpectedRowVersion);
    private sealed record ResumeRequest(string Schema,string CommandId,string ExpectedGroupState,string ExpectedGroupRowVersion,string Reason);
    private sealed record BatchRow(Guid Id,Guid Pr,long Revision,Guid Preview,Guid Actor,byte[] Manifest,DateTimeOffset Created);
    private sealed record GroupRow(Guid Id,Guid Batch,int Ordinal,string Identity,byte[] Provisional,long Version,
        Guid? Preparation,Guid? Creation,byte[] Body,DateTimeOffset Observed);
    private sealed record ConversionRow(Guid Grant,Guid Line,long Version,string Quantity,string Uom,Guid DraftLine,
        JsonElement Share,JsonElement Offer,JsonElement Target,PrNativeRef Selection,PrNativeRef Basis,PrNativeRef[] Proofs);
    private sealed record Proposal(JsonElement View,ConversionRow[] Rows,byte[] Authorization,byte[] PreparationBody);
    private sealed record Transport(string Step,Guid Key,string State,int Attempt,string? Path,byte[]? Request,byte[]? Result,
        DateTimeOffset? Observed)
    {
        internal string? RequestHash=>Request==null?null:RfqCommercialWire.Hash(RfqCommercialWire.CommandInput("POST",Path!,Request));
    }
    private sealed record Progress(string State,Transport[] Steps,Guid? Preparation,Guid? Creation,JsonElement? Bound,
        Dictionary<Guid,Guid>? Claims,JsonElement? Result,string? Error,Guid? ClaimActor=null,Guid? Sender=null,bool Recover=false);
    private sealed record UnitOfConversion(BatchRow Batch,GroupRow Group,Proposal Plan,Progress Head);
    private static DateTimeOffset Instant(DateTimeOffset at)=>DateTimeOffset.FromUnixTimeMilliseconds(at.ToUnixTimeMilliseconds());

    private async Task<Frame> BatchAccess(Access a,Guid pr,CancellationToken ct,bool write=false,bool resume=false)
    {
        MovementGate(a);
        Need(Can(a,"commercial.read") && Can(a,"approval.read"),"NOT_FOUND",404);
        var f=await FrameFor(a,pr,ct);
        if(write)
        {
            Need(Can(a,"convert.execute") && (!resume || Can(a,"convert.recover")) && f.Grant.Claim,"NOT_FOUND",404);
            Fields(a,true,"Source");
        }
        a.RequireUntil(await PurchaseOrderCommercialOwner.RequireCommercialReader(db,authority,http,FieldCatalog,
            a.Actor.UserId,f.Head.Legal,f.Head.Site,a.Environment,ct,write));
        a.FinalCheck??=_=>{};
        return f;
    }

    private async Task<BatchRow> BatchFor(Access a,Guid? batch,Guid? group,CancellationToken ct)
    {
        MovementGate(a);
        Need(Can(a,"commercial.read") && Can(a,"approval.read"),"NOT_FOUND",404);
        Fields(a,false,"Source","Request","Result");
        return await db.Database.SqlQuery<BatchRow>($"""
            SELECT b.batch_id AS "Id",b.pr_id AS "Pr",b.revision AS "Revision",b.preview_id AS "Preview",
              b.subject AS "Actor",b.manifest AS "Manifest",b.created_at AS "Created"
            FROM cp6_main_owner_v1.pr_conversion_batches b
            WHERE b.tenant_id={Tenant} AND b.environment_id={a.Environment}
              AND cp6_pur_gr_v1.committed_tuple(b.xmin) AND (b.batch_id={batch} OR EXISTS(
                SELECT FROM cp6_main_owner_v1.pr_conversion_groups g WHERE g.tenant_id=b.tenant_id
                  AND g.batch_id=b.batch_id AND g.group_id={group} AND cp6_pur_gr_v1.committed_tuple(g.xmin)))
            """).SingleOrDefaultAsync(ct) ?? throw Error("NOT_FOUND",404);
    }

    private async Task<UnitOfConversion[]> Units(Access a,BatchRow batch,Guid? group,CancellationToken ct)
    {
        var rows=await db.Database.SqlQuery<GroupRow>($"""
            SELECT g.group_id AS "Id",g.batch_id AS "Batch",g.ordinal AS "Ordinal",g.identity_hash AS "Identity",
              g.provisional AS "Provisional",g.version AS "Version",g.preparation_id AS "Preparation",
              g.creation_key AS "Creation",v.body AS "Body",v.observed_at AS "Observed"
            FROM cp6_main_owner_v1.pr_conversion_groups g
            JOIN cp6_main_owner_v1.pr_conversion_versions v USING(tenant_id,group_id,version)
            WHERE g.tenant_id={Tenant} AND g.batch_id={batch.Id} AND (CAST({group} AS uuid) IS NULL OR g.group_id={group})
              AND cp6_pur_gr_v1.committed_tuple(g.xmin) AND cp6_pur_gr_v1.committed_tuple(v.xmin)
            ORDER BY g.ordinal
            """).ToArrayAsync(ct);
        var manifest=ReadCommercial<JsonElement>(batch.Manifest).GetProperty("groups");
        Need(group==null ? rows.Length==manifest.GetArrayLength() && rows.Length>0 : rows.Length==1,"NOT_FOUND",404);
        var units=new List<UnitOfConversion>();
        foreach(var row in rows)
        {
            var item=manifest[row.Ordinal-1];
            var head=ReadCommercial<Progress>(row.Body);
            Need(item.GetProperty("groupId").GetGuid()==row.Id && item.GetProperty("hash").GetString()==Digest(row.Provisional).Value
                && row.Creation==head.Creation && row.Preparation==head.Preparation && head.Steps.Length==3,"ORIGINAL_UNAVAILABLE",503);
            units.Add(new(batch,row,ReadCommercial<Proposal>(row.Provisional),head));
        }
        return units.ToArray();
    }

    private async Task CheckDisclosure(Access a,Frame f,IEnumerable<UnitOfConversion> units,CancellationToken ct)
    {
        static IEnumerable<PrNativeRef> References(UnitOfConversion u)
        {
            foreach(var row in u.Plan.Rows)
            {
                yield return row.Selection;
                yield return row.Basis;
                foreach(var proof in row.Proofs) yield return proof;
            }
            if(u.Head.Bound is not {} frozen) yield break;
            yield return Parse<PrNativeRef>(frozen.GetProperty("authorizedBundleRef"));
            var bundle=RfqCommercialWire.Parse<PoAuthorizedBundle>(frozen.GetProperty("poAuthorizedBundleCanonicalBytesBase64").GetBytesFromBase64());
            foreach(var item in bundle.CommercialRefs.Concat(bundle.Lines.Select(l=>l.TechnicalRef)).Append(bundle.ControlUseRef))
                yield return new(item.Owner,item.Id,item.Version);
        }
        foreach(var u in units)
            await PurchaseOrderCommercialOwner.CheckDirectScope(db,a.Actor,f.Head.Legal,f.Head.Site,a.Environment,
                u.Head.Preparation,u.Head.Result?.GetProperty("poId").GetGuid(),ct);
        var refs=units.SelectMany(References)
            .Distinct().Select(r=>new {kind=r.Owner,id=r.Id,version=r.Version}).ToArray();
        var limits=await db.Database.SqlQuery<DateTimeOffset>($"""
            SELECT r.valid_until AS "Value" FROM jsonb_to_recordset(CAST({Text(refs)} AS jsonb)) q(kind text,id text,version text)
            JOIN cp6_po_v1.evidence e ON e.kind=q.kind AND e.source_key=q.id AND e.version=q.version
            JOIN cp6_po_v1.evidence_readers r ON r.tenant_id=e.tenant_id AND r.site=e.site
              AND r.kind=e.kind AND r.source_key=e.source_key
            WHERE e.tenant_id={Tenant} AND e.legal={f.Head.Legal} AND e.site={f.Head.Site} AND e.mode={a.Environment}
              AND r.subject={a.Actor.UserId} AND r.valid_until>clock_timestamp()
              AND cp6_pur_gr_v1.committed_tuple(e.xmin) AND cp6_pur_gr_v1.committed_tuple(r.xmin)
            """).ToArrayAsync(ct);
        Need(limits.Length==refs.Length && limits.Length>0,"NOT_FOUND",404);
        a.RequireUntil(limits.Min());
    }

    private async Task<UnitOfConversion> Unit(Access a,Guid id,CancellationToken ct,bool write=false,bool resume=false)
    {
        var batch=await BatchFor(a,null,id,ct);
        var f=await BatchAccess(a,batch.Pr,ct,write,resume);
        var list=await Units(a,batch,id,ct);
        await CheckDisclosure(a,f,list,ct);
        return list.Single();
    }

    private static string SummaryState(string[] states)
    {
        if(states.All(s=>s=="DRAFT")) return "DRAFT";
        if(states.All(s=>s=="SUCCEEDED")) return "COMPLETE";
        if(states.Any(s=>s is not ("REJECTED_NO_EFFECT" or "SUCCEEDED" or "BLOCKED"))) return "PENDING";
        if(states.All(s=>s=="REJECTED_NO_EFFECT")) return "FAILED_NO_EFFECT";
        return states.Contains("SUCCEEDED")?"PARTIAL":"BLOCKED";
    }

    private JsonElement ShowGroup(UnitOfConversion unit)
    {
        var g=unit.Group;
        var h=unit.Head;
        var value=h.Result;
        var empty=Element(new {kind="EMPTY"});
        JsonElement Field<T>(T v)=>Element(new {kind="VALUE",value=v});
        var claims=h.Claims==null ? empty : Field(new PrNativeRef(Owner,g.Id.ToString("D"),"1"));
        return Element(new { groupId=g.Id,provisionalGroupDigest=unit.Plan.View.GetProperty("provisionalGroupDigest"),
            identityBindingState=h.Bound==null?"UNBOUND":"BOUND",canonicalGroupKey=h.Creation,h.State,rowVersion=RowVersion(g.Id,g.Version),
            preparationId=h.Preparation,creationKey=h.Creation,
            transportSteps=h.Steps.Select(s=>new {s.Step,transportCommandKey=s.Key,s.RequestHash,s.State,
                queryRef=PoApi+"commands/"+s.Key.ToString("D"),resultRef=s.Result==null?null:new PrNativeRef("PUR-PO",s.Key.ToString("D"),"1"),
                s.Attempt,lastObservedAt=s.Observed is {} at?Now(at):null}),
            frozen=Field(h.Bound??unit.Plan.View),claimBundleRef=claims,
            poId=value?.GetProperty("poId"),poNo=value?.GetProperty("poNo"),
            poLines=value==null?empty:Field(value.Value.GetProperty("poLines")),
            possibleEffectGrantRefs=h.Claims!=null && value==null?Field(unit.Plan.Rows.Select(r=>Local(r.Grant))):empty,
            errorCode=h.Error,queryRef="/api/pur/pr/v1/conversion-groups/"+g.Id.ToString("D"),lastObservedAt=Now(g.Observed) });
    }

    private async Task RequireResultRead(Access a,UnitOfConversion u,PurchaseOrderCommercialOwner? po,CancellationToken ct)
    {
        if(u.Head.Bound==null) return;
        Need(po!=null && po.ParticipatesIn(db,this),"OWNER_PARTICIPANT_UNPROVEN",503);
        a.RequireUntil(await po!.ReadDirectResult(db.Database.CurrentTransaction!.GetDbTransaction(),a.Actor.UserId,
            u.Head.Preparation!.Value,u.Head.Creation!.Value,u.Head.Result?.GetProperty("poId").GetGuid(),
            u.Plan.PreparationBody,ct));
    }

    // 同一快照下按申请发现。只返回当前可见的原组，不用局部结果冒充整批状态，也不返回被遮盖的组数。
    internal Task<JsonElement> ConversionBatches(Guid pr,PurchaseOrderCommercialOwner? po,CancellationToken ct)=>Run(null,false,async(a,t)=>
    {
        var f=await BatchAccess(a,pr,t);
        var batches=await db.Database.SqlQuery<BatchRow>($"""
            SELECT batch_id AS "Id",pr_id AS "Pr",revision AS "Revision",preview_id AS "Preview",
              subject AS "Actor",manifest AS "Manifest",created_at AS "Created"
            FROM cp6_main_owner_v1.pr_conversion_batches
            WHERE tenant_id={Tenant} AND environment_id={a.Environment} AND pr_id={pr}
              AND cp6_pur_gr_v1.committed_tuple(xmin)
            ORDER BY created_at DESC,batch_id
            """).ToArrayAsync(t);
        var visible=new List<JsonElement>();
        foreach(var batch in batches)
        {
            var groups=new List<JsonElement>();
            foreach(var unit in await Units(a,batch,null,t))
            {
                try
                {
                    await CheckDisclosure(a,f,[unit],t);
                    await RequireResultRead(a,unit,po,t);
                }
                catch(Exception e) when(e is OrderPriceCorrectionException {Status:403 or 404}
                    or IamAdministrationExceptionV1 {Status:403 or 404}) { continue; }
                groups.Add(ShowGroup(unit));
            }
            if(groups.Count>0) visible.Add(Element(new {batchId=batch.Id,businessRevision=Sequence(batch.Revision),
                createdAt=Now(batch.Created),groups}));
        }
        return Element(new {prId=pr,batches=visible});
    },ct);

    internal Task<JsonElement> ConversionGroup(Guid id,PurchaseOrderCommercialOwner? po,CancellationToken ct)=>Run(null,false,async (a,t)=>
    {
        var unit=await Unit(a,id,t);
        await RequireResultRead(a,unit,po,t);
        return ShowGroup(unit);
    },ct);
    internal Task<JsonElement> ConversionBatch(Guid id,PurchaseOrderCommercialOwner? po,CancellationToken ct)=>Run(null,false,async (a,t)=>
    {
        var batch=await BatchFor(a,id,null,t);
        var f=await BatchAccess(a,batch.Pr,t);
        var list=await Units(a,batch,null,t);
        await CheckDisclosure(a,f,list,t);
        foreach(var unit in list) await RequireResultRead(a,unit,po,t);
        return Element(new { batchId=id,prId=batch.Pr,businessRevision=Sequence(batch.Revision),
            state=SummaryState(list.Select(u=>u.Head.State).ToArray()),manifestDigest=Digest(batch.Manifest),
            groups=list.Select(ShowGroup),createdAt=Now(batch.Created),updatedAt=Now(list.Max(u=>u.Group.Observed)) });
    },ct);

    private async Task Advance(UnitOfConversion u,Progress next,CancellationToken ct)
    {
        var g=u.Group;
        Need(g.Creation==null || g.Creation==next.Creation,"GROUP_IDENTITY_CONFLICT",409);
        Need(g.Preparation==null || g.Preparation==next.Preparation,"GROUP_IDENTITY_CONFLICT",409);
        var changed=await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_conversion_groups SET version=version+1,
              preparation_id={next.Preparation},creation_key={next.Creation}
            WHERE tenant_id={Tenant} AND group_id={g.Id} AND version={g.Version}
            """,ct);
        Need(changed==1,"VERSION_CHANGED",412);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_main_owner_v1.pr_conversion_versions
              VALUES({Tenant},{g.Id},{g.Version+1},{Canonical(Element(next))},{Instant(clock.GetUtcNow())})
            """,ct);
        if(next.State=="REJECTED_NO_EFFECT" && next.Claims==null)
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE cp6_main_owner_v1.pr_conversion_allocations SET active=false
                WHERE tenant_id={Tenant} AND group_id={g.Id} AND active
                """,ct);
    }

    private async Task RecordConversion(Access a,Frame f,Guid command,Guid resource,string kind,byte[] input,
        DateTimeOffset at,CancellationToken ct)
    {
        await ChangeEntry(a,command,f.Pr,f.Head.Revision,kind,input,at,ct);
        var result=Element(new { commandId=command,prId=f.Pr,outcome="SUCCEEDED",effect=kind+"_REGISTERED",
            replayed=false,request=JsonSerializer.Deserialize<JsonElement>(input),errorCode=(string?)null,
            resource=new {kind,id=resource,businessRevision=Sequence(f.Head.Revision),rowVersion=(string?)null},
            recordedAt=Now(at),queryRef=ChangeQuery(command,f.Pr) });
        await new MainOwnerOperationJournalV1(db).Store(Journal(a.Environment,a.Actor.UserId,kind),Manual,command,
            a.Actor.UserId,input,result,[f.Pr],new {action=kind,actor=a.Actor.UserId,pr=f.Pr,resource,inputDigest=Digest(input)},ct);
    }
}
