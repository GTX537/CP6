using System.Text.Json;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Pur.PrIntakeWire;

namespace CP6.Core.Services.Pur;

public sealed partial class PurchaseRequestSourceOwner
{
    private sealed record PendingCancel(Guid Command,Guid Actor,DateTimeOffset At);
    private sealed record WorkAction(string Schema,string CommandId,string Action,string ExpectedRowVersion);
    private sealed record EndRequest(string Schema,string CommandId,string Action,JsonElement Original);

    private static bool CanHandleCancel(Access a,Grant grant)=>grant.Draft && Can(a,"cancel") &&
        Can(a,"history.read") && Can(a,"source.read") && a.FieldDecision.Fields["Request"].CanWrite &&
        a.FieldDecision.Fields["Source"].CanWrite;

    private async Task<JsonElement?> PendingWork(Access a,Grant grant,Guid pr,Head h,long version,CancellationToken ct)
    {
        if (h.State!="CANCEL_PENDING" || !CanHandleCancel(a,grant)) return null;
        var row=await db.Database.SqlQuery<PendingCancel>($"""
            SELECT w.command_id AS "Command",c.subject AS "Actor",c.recorded_at AS "At"
            FROM cp6_main_owner_v1.pr_cancel_work w JOIN cp6_main_owner_v1.pr_changes c USING(tenant_id,command_id,pr_id)
            WHERE w.tenant_id={Tenant} AND w.pr_id={pr} AND w.control_version={version} AND w.revision={h.Revision}
              AND NOT EXISTS(SELECT FROM cp6_main_owner_v1.pr_cancel_results z
                  WHERE z.tenant_id=w.tenant_id AND z.command_id=w.command_id)
            """).SingleOrDefaultAsync(ct) ?? throw Error("ORIGINAL_UNAVAILABLE",503);
        // 同一次裁决必须重新取得全部三路仍有效的证明，先前观察不授予部分释放权。
        var name=await db.Sys_Users.AsNoTracking().Where(u=>u.Id==row.Actor).Select(u=>u.NickName).SingleOrDefaultAsync(ct);
        return Element(new { commandId=row.Command,registeredBy=row.Actor,registeredAt=Now(row.At),
            registeredByName=string.IsNullOrWhiteSpace(name) ? null : name,
            waitingFor=new[]{"PO_EXECUTE","PO_WORKER","SOURCE_CLAIM"} });
    }

    private async Task<bool> CanReadChange(Access a,Frame f,Guid id,ChangeRow row,CancellationToken ct) =>
        row.Pr==f.Pr && (row.Actor==a.Actor.UserId || row.Kind is "CANCEL" or "CANCEL_LINE" &&
            CanHandleCancel(a,f.Grant) && await CancelWork(f.Pr,id,ct)!=null);

    // 经办人只提交服务端给出的待办编号和当前控制版本，不能改登记人的原文或取消范围。
    private async Task<JsonElement> HandleCancel(Guid pr,string header,JsonElement raw,bool inspect,CancellationToken ct)
    {
        var action=Parse<WorkAction>(raw);
        var id=Id(action.CommandId);
        Need(header==action.CommandId,"IDEMPOTENCY_KEY_INVALID",400);
        Need(action.Schema==Manual && action.Action is "RESUME" or "WITHDRAW");
        var change=await Run(null,false,async (a,t)=>
        {
            var frame=(await MovementFrames(a,[pr],"cancel",t)).Single();
            var row=await FindChange(id,t);
            Need(row!=null && row.Pr==frame.Pr && row.Kind is "CANCEL" or "CANCEL_LINE" &&
                await CancelWork(pr,id,t)!=null,"NOT_FOUND",404);
            return row!;
        },ct);
        var original=JsonSerializer.Deserialize<JsonElement>(change.Body);
        return await Cancel(pr,header,original,ct,inspect,
            change.Kind=="CANCEL_LINE" ? Parse<PrReviseCommand>(original) : null,action.ExpectedRowVersion,action.Action=="WITHDRAW");
    }

    private async Task<JsonElement> WithdrawCancel(Access a,Frame f,Guid id,Work work,byte[] canonical,CancellationToken ct)
    {
        // 释放、返还与结果在同一事务落账。撤回共用原号锁和结果主键，不依赖外部证明是否仍在线。
        Need(!await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_main_owner_v1.pr_cancel_results WHERE tenant_id={Tenant} AND command_id={id}
                UNION ALL SELECT FROM cp6_main_owner_v1.pr_returns WHERE tenant_id={Tenant} AND command_id={id}) AS "Value"
            """).SingleAsync(ct),"CANCEL_ALREADY_RESOLVED",409);
        var now=clock.GetUtcNow();
        var pr=f.Pr;
        var next=f.Head.Revision;
        var actor=a.Actor.UserId;
        var result=Element(new { commandId=id,outcome="CANCELLED_NO_EFFECT",effect="CANCEL_WITHDRAWN",handledBy=actor,
            resource=new { kind="REQUEST",id=pr,businessRevision=Sequence(next),rowVersion=RowVersion(pr,f.Control.Version+1) },
            replayed=false,recordedAt=Now(now),errorCode=(string?)null,queryRef=ChangeQuery(id,pr) });
        var evidence=Canonical(Element(new { withdrawn=true,actor,registeredBy=work.Actor,now }));
        var eventId=Guid.NewGuid();
        await Advance(f,next,work.State,work.Approval,ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_main_owner_v1.pr_outbox VALUES({Tenant},{eventId},{pr},{Canonical(result)});
            INSERT INTO cp6_main_owner_v1.pr_cancel_results VALUES({Tenant},{id},{pr},{next},{evidence},{eventId})
            """,ct);
        await new MainOwnerOperationJournalV1(db).Store(Journal(a.Environment,work.Actor,"CANCEL_RESOLVED"),
            Manual,id,actor,canonical,result,[pr],new { tenant=Tenant,actor,command=id,now,pr,action="WITHDRAW",
                registeredBy=work.Actor,work.State,work.Approval },ct);
        return result;
    }

    // 未送达的取消稿也可能迟到。本人确认结束时先占住同一命令号，迟到原文只能读到无效果结果。
    private async Task<JsonElement> EndCancel(Guid pr,string header,JsonElement raw,CancellationToken ct)
    {
        var end=Parse<EndRequest>(raw);
        var request=Parse<CancelRequest>(end.Original);
        var id=Id(end.CommandId);
        Need(header==end.CommandId && request.CommandId==header,"IDEMPOTENCY_KEY_INVALID",400);
        Need(end.Schema==Manual && end.Action=="END" && request.Schema==Manual && request.ExpectedRowVersion.Length>0 &&
            !string.IsNullOrWhiteSpace(request.Reason) && request.Reason.Length<=500);
        var canonical=Canonical(end.Original);
        return await ObserveCommit(id,null,canonical,()=>Run(null,true,async (a,t)=>
        {
            var f=(await MovementFrames(a,[pr],"cancel",t)).Single();
            if (await PriorMovement(a,f,id,"CANCEL",canonical,false,t) is { } prior) return prior;
            var now=clock.GetUtcNow();
            await ChangeEntry(a,id,pr,f.Head.Revision,"CANCEL",canonical,now,t);
            await HeadEntry(id,pr,f.Head.Revision,f,null,null,f.Head.State,f.Head.Approval,t);
            var result=Element(new { commandId=id,outcome="CANCELLED_NO_EFFECT",effect="CANCEL_ABANDONED",
                resource=new { kind="REQUEST",id=pr,businessRevision=Sequence(f.Head.Revision),rowVersion=RowVersion(pr,f.Control.Version) },
                recordedAt=Now(now),replayed=false,errorCode=(string?)null,queryRef=ChangeQuery(id,pr) });
            await new MainOwnerOperationJournalV1(db).Store(Journal(a.Environment,a.Actor.UserId,"CANCEL"),
                Manual,id,a.Actor.UserId,canonical,result,[pr],new { tenant=Tenant,actor=a.Actor.UserId,command=id,pr,now,
                    action="END",original=Digest(canonical) },t);
            return result;
        },ct),pr);
    }
}
