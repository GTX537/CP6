using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using static CP6.Core.Services.Pur.PrIntakeWire;

namespace CP6.Core.Services.Pur;

public sealed partial class PurchaseRequestSourceOwner
{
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
            await ConversionSources(a,f,grants,true,t,h.Claims);
            foreach(var row in u.Plan.Rows.OrderBy(r=>r.Grant))
            {
                var changed=await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE cp6_main_owner_v1.pr_shares s SET state='FREE',version=version+1
                    WHERE s.tenant_id={Tenant} AND s.grant_id={row.Grant} AND s.state='PROTECTED'
                      AND s.version={row.Version+1} AND EXISTS (
                        SELECT FROM cp6_main_owner_v1.pr_claims c WHERE c.tenant_id=s.tenant_id AND c.grant_id=s.grant_id
                          AND c.claim_id={h.Claims![row.Grant]} AND c.expected_version={row.Version}
                          AND c.subject={a.Actor.UserId} AND cp6_pur_gr_v1.committed_tuple(c.xmin))
                      AND NOT EXISTS(SELECT FROM cp6_po_v1.portions p WHERE p.tenant_id=s.tenant_id AND p.grant_id=s.grant_id)
                    """,t);
                Need(changed==1,"SOURCE_VERSION_CONFLICT",409);
            }
            await Advance(u,NoEffect(h,2),t);
            return true;
        },ct);
}
