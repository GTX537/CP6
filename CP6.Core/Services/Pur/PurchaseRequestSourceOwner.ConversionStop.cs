using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using static CP6.Core.Services.Pur.PrIntakeWire;

namespace CP6.Core.Services.Pur;

public sealed partial class PurchaseRequestSourceOwner
{
    private sealed record EndConversionRequest(string Schema,string CommandId,string Operation,string ExpectedGroupState,
        string ExpectedGroupRowVersion,string Reason);

    // 这里只撤销尚未保护的分组意图。没有 UPDATE 份额或删除原件的路径。
    internal async Task<JsonElement> EndConversion(Guid group,string header,JsonElement raw,PurchaseOrderCommercialOwner? po,
        CancellationToken ct)
    {
        var request=Parse<EndConversionRequest>(raw);
        var command=Id(request.CommandId);
        Need(request.Schema==Manual && header==request.CommandId,"IDEMPOTENCY_KEY_INVALID",400);
        Need(request.Operation=="END_UNCLAIMED" && !string.IsNullOrWhiteSpace(request.Reason) && request.Reason.Length<=500);
        var input=Canonical(raw);
        await Run(null,true,async(a,t)=>
        {
            var u=await Unit(a,group,t,true,true);
            await RequireResultRead(a,u,po,t);
            var f=await FrameFor(a,u.Batch.Pr,t);
            await LockChange(command,t);
            if(await PriorConversion(a,f,command,GroupKind,input,t) is {} prior)
            {
                Need(prior==group,"INTENT_PAYLOAD_CONFLICT",409);
                return false;
            }
            var h=u.Head;
            Need(request.ExpectedGroupState==h.State && request.ExpectedGroupRowVersion==RowVersion(group,u.Group.Version),
                "VERSION_CHANGED",412);
            Need(h.Claims==null && h.Result==null && h.State is not ("SUCCEEDED" or "REJECTED_NO_EFFECT") &&
                h.Steps[2] is { Attempt:0,Result:null,State:"NOT_SENT" or "REJECTED" },"GROUP_EFFECT_NOT_EXCLUDED",409);
            Need(po!=null && po.ParticipatesIn(db,this),"OWNER_PARTICIPANT_UNPROVEN",503);
            var until=await po!.EndBeforeClaim(db.Database.CurrentTransaction!.GetDbTransaction(),a.Actor.UserId,command,
                h.Steps[2].Key,OriginalStep(h.Steps[0]),h.Preparation==null?null:OriginalStep(h.Steps[1]),
                h.Preparation,h.Creation,f.Head.Site,t);
            a.RequireUntil(until);
            var grants=u.Plan.Rows.Select(r=>r.Grant).ToArray();
            await HoldClaimRoots(grants,t);
            var free=await db.Database.SqlQuery<Guid>($"""
                SELECT s.grant_id AS "Value" FROM cp6_main_owner_v1.pr_shares s
                JOIN cp6_main_owner_v1.pr_conversion_allocations x USING(tenant_id,grant_id)
                WHERE s.tenant_id={Tenant} AND x.group_id={group} AND x.active AND s.state='FREE'
                  AND cp6_pur_gr_v1.committed_tuple(s.xmin) AND cp6_pur_gr_v1.committed_tuple(x.xmin)
                  AND NOT EXISTS(SELECT FROM cp6_po_v1.portions p WHERE p.tenant_id=s.tenant_id AND p.grant_id=s.grant_id)
                ORDER BY s.grant_id FOR UPDATE OF s
                """).ToArrayAsync(t);
            Need(free.Length==grants.Length && free.ToHashSet().SetEquals(grants),"GROUP_EFFECT_NOT_EXCLUDED",409);
            await Advance(u,NoEffect(h,h.Preparation==null?0:h.Creation==null?1:2),t);
            await RecordConversion(a,f,command,group,GroupKind,input,Instant(clock.GetUtcNow()),t);
            return true;
        },ct);
        return await ConversionGroup(group,po,ct);
    }

    private Progress NoEffect(Progress h,int index)=>ReplaceStep(h,index,h.Steps[index] with
    {
        State="REJECTED",Observed=Instant(clock.GetUtcNow())
    }) with { State="REJECTED_NO_EFFECT",Error="CANCELLED_NO_EFFECT",Claims=null };

    // 不以查不到、超时或报价失效判断无效果。PO 先在原创建键上排除已建单，两个 Owner 共用外层事务。
    private Task<bool> CloseDirect(UnitOfConversion before,PurchaseOrderCommercialOwner po,CancellationToken ct)=>
        Run(null,true,async(a,t)=>
        {
            var u=await Unit(a,before.Group.Id,t,true,true);
            if(u.Group.Version!=before.Group.Version) return true;
            var h=u.Head;
            var step=h.Steps[2];
            var grants=u.Plan.Rows.Select(r=>r.Grant).ToArray();
            var until=await po.FenceDirect(db.Database.CurrentTransaction!.GetDbTransaction(),a.Actor.UserId,u.Group.Id,
                h.Preparation!.Value,h.Creation!.Value,h.Bound!.Value.GetProperty("manifestHash").GetString()!,
                step.Key,step.Request!,grants,t);
            if(until==null) return false;
            a.RequireUntil(until.Value);
            var f=await FrameFor(a,u.Batch.Pr,t);
            Need(f.Head.Revision==u.Batch.Revision && h.Claims?.Count==grants.Length,"SOURCE_VERSION_CONFLICT",409);
            // 释放不再要求报价仍有效，但需求、批准、每份原占用及未执行事实必须全部成立。
            var originals=await ConversionSources(a,f,grants,true,t,h.Claims,releasing:true);
            VerifyApproval(u,originals);
            foreach(var row in u.Plan.Rows.OrderBy(r=>r.Grant))
            {
                var leaf=WholeLeaf(originals,row.Line.ToString("D"),Local(row.Grant),row.Quantity,row.Uom);
                Need(JsonElement.DeepEquals(leaf.Leaf.Share,row.Share),"SOURCE_VERSION_CONFLICT",409);
                var changed=await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE cp6_main_owner_v1.pr_shares s SET state='FREE',version=version+1
                    WHERE s.tenant_id={Tenant} AND s.grant_id={row.Grant} AND s.state='PROTECTED'
                      AND s.version={row.Version+1} AND EXISTS (
                        SELECT FROM cp6_main_owner_v1.pr_claims c WHERE c.tenant_id=s.tenant_id AND c.grant_id=s.grant_id
                          AND c.claim_id={h.Claims![row.Grant]} AND c.expected_version={row.Version}
                          AND c.subject={h.ClaimActor??u.Batch.Actor} AND cp6_pur_gr_v1.committed_tuple(c.xmin))
                      AND NOT EXISTS(SELECT FROM cp6_po_v1.portions p WHERE p.tenant_id=s.tenant_id AND p.grant_id=s.grant_id)
                    """,t);
                Need(changed==1,"SOURCE_VERSION_CONFLICT",409);
            }
            await Advance(u,NoEffect(h,2),t);
            return true;
        },ct);
}
