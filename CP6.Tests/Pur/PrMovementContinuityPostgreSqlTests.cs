using System.Data.Common;
using System.Text.Json;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Text.Json.Nodes;
using CP6.Core.Services.Pur;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using static CP6.Core.Services.Pur.PrIntakeWire;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private sealed class PrClaimReads : DbCommandInterceptor
    {
        internal int Reviews;
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData,InterceptionResult<DbDataReader> result,CancellationToken ct=default)
        {
            if(command.CommandText.Contains("WITH chosen AS (",StringComparison.Ordinal) &&
                command.CommandText.Contains("cp6_main_owner_v1.pr_shares",StringComparison.Ordinal)) Reviews++;
            return base.ReaderExecutingAsync(command,eventData,result,ct);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02d_direct_authorized_purchase_reads_both_claims_in_one_review()
    {
        var reads=new PrClaimReads();
        await using var h=await Seed(reads);
        var purchase=await PurchaseWorkFixture(h,split:true);
        Assert.Equal(2,(await purchase.State()).Items.Length);
        Assert.Equal(2,await PrCount(h,"claims"));
        Assert.Equal(1,reads.Reviews);
    }

    private static async Task<Harness> MovementPeer(Harness h,string name)
    {
        var actor=Guid.NewGuid();
        h.Db.Sys_Users.Add(new() { Id=actor,UserName=name,RoleId=72 });
        if (!await h.Db.Sys_RoleDataScopes.AnyAsync(x=>x.RoleId==72 && x.ResourceKey=="pur-pr"))
            h.Db.Sys_RoleDataScopes.Add(new() { RoleId=72,ResourceKey="pur-pr",ScopeType=5 });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_main_owner_v1.pr_access
            SELECT tenant_id,{actor},legal,site,policy_id,revision,requester,department,business_date,valid_until,
                   can_read,can_draft,can_claim FROM cp6_main_owner_v1.pr_access
            WHERE tenant_id={h.Tenant} AND subject={h.User}
            """);
        return DecisionActor(h,actor);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02d_approved_price_change_allows_claim_and_missing_fence_keeps_conversion_live()
    {
        await using var h=await Seed();
        var x=await PrepareDecision(h);
        await EnableMovement(h,true);
        var delivered=x.Issue();
        RevisionValue(await x.Receive(delivered));
        Assert.Equal("APPLIED",(await x.Apply(delivered)).GetProperty("application").GetString());
        var v=await x.Owner.Revision(x.Pr,"1",default);
        var grant=v.GetProperty("lines")[0].GetProperty("sourceShares")[0].GetProperty("grantRef").GetProperty("id").GetGuid();
        var quote=Element(new { kind="KNOWN",amount="7.5500",currencyCode="CNY",priceUom="EA",
            basisRef=new PrNativeRef("SIMULATED","采购估价","2"),asOf="2026-12-29T10:00:00.000Z" });
        var supplier=new PrNativeRef("BP",Guid.NewGuid().ToString("D"),"2");
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_manual_options SET availability='STALE' WHERE tenant_id={h.Tenant};
            INSERT INTO cp6_main_owner_v1.pr_manual_options
            SELECT tenant_id,policy_id,policy_revision,{Guid.NewGuid()},item,uom,purpose,technical,
                estimate,CAST({Text(supplier)} AS jsonb),NULL
            FROM cp6_main_owner_v1.pr_manual_options WHERE tenant_id={h.Tenant}
            """);
        var changedSupplier=await x.Owner.ReadReadiness(x.Pr,"1",default);
        Assert.Contains("SUPPLIER_STALE",changedSupplier.GetProperty("warnings").GetRawText());
        Assert.DoesNotContain("SUPPLIER_STALE",changedSupplier.GetProperty("blockers").GetRawText());
        await using(var inquiry=await h.Db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable))
        {
            var quoted=await x.Owner.RfqLeaf(inquiry.GetDbTransaction(),x.Pr,grant,1,true,null,default);
            Assert.Equal(grant.ToString("D"),quoted.Share.GrantRef.Id);
            await inquiry.RollbackAsync();
        }
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_manual_options SET estimate=CAST({Text(quote)} AS jsonb)
            WHERE tenant_id={h.Tenant} AND availability='AVAILABLE'
            """);
        var claim=Guid.NewGuid();
        RfqShare share;
        await using(var tx=await h.Db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable))
        {
            share=(await x.Owner.RfqLeaf(tx.GetDbTransaction(),x.Pr,grant,1,true,claim,default)).Share
                with { NativeGrant=grant,PrRevision=1 };
            await tx.CommitAsync();
        }
        var check=await x.Owner.ReadReadiness(x.Pr,"1",default);
        Assert.Contains("ESTIMATE_STALE",check.GetProperty("warnings").GetRawText());
        Assert.DoesNotContain("ESTIMATE_STALE",check.GetProperty("blockers").GetRawText());
        var id=Guid.NewGuid();
        var rejected=RevisionFailure(await RevisionController(x.Owner,id).Cancel(x.Pr,CancelInput(id,v),default),409,"CANCEL_EVIDENCE_UNAVAILABLE");
        Assert.Equal(claim,rejected.GetProperty("holders")[0].GetProperty("claimId").GetGuid());
        Assert.Equal(h.User,rejected.GetProperty("holders")[0].GetProperty("heldBy").GetGuid());
        Assert.Equal(0,await PrCount(h,"cancel_work"));
        await using(var direct=await h.Db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable))
        {
            Assert.True(await x.Owner.RfqProtected(direct.GetDbTransaction(),share,claim,default)>DateTimeOffset.UtcNow);
            await direct.RollbackAsync();
        }
        var pendingOwner=PrOwner(h,h.Db,x.Data.Participant,approval:x.Registry,cancel:new MovementProof());
        RevisionValue(await RevisionController(pendingOwner,id).Cancel(x.Pr,CancelInput(id,v),default),202);
        var pending=await x.Owner.ReadReadiness(x.Pr,"1",default);
        Assert.Equal(id,pending.GetProperty("cancelWork").GetProperty("commandId").GetGuid());
        var withdrawal=Element(new { schema=PrIntakeWire.Manual,commandId=id,action="WITHDRAW",
            expectedRowVersion=pending.GetProperty("rowVersion") });
        RevisionValue(await RevisionController(x.Owner,id).Cancel(x.Pr,withdrawal,default));
        var restored=await x.Owner.ReadDraft(x.Pr,null,default);
        Assert.Equal("APPROVED",restored.GetProperty("documentState").GetString());
        Assert.Equal("APPLIED",restored.GetProperty("approval").GetString());
        await using var next=await h.Db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        Assert.True(await x.Owner.RfqProtected(next.GetDbTransaction(),share,claim,default)>DateTimeOffset.UtcNow);
        await next.RollbackAsync();
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02d_lineage_authors_follow_two_splits_and_ledger_links_survive_handoff()
    {
        await using var h=await Seed();
        var f=await ConfigurePr(h);
        await EnableMovement(h);
        var writer=await MovementPeer(h,"pr-writer");
        var editor=await MovementPeer(h,"pr-editor");
        var before=await MovementDraft(f with { Owner=PrOwner(writer,h.Db,f.Participant) });
        var revised=await ReviseFrom(PrOwner(editor,h.Db,f.Participant),PrOf(before),before,"复核规格");
        var owner=PrOwner(h,h.Db,f.Participant);
        var first=PrOf((await Move(owner,revised)).GetProperty("headResults")[1]);
        var second=PrOf((await Move(owner,await owner.Revision(first,"1",default))).GetProperty("headResults")[1]);
        var eligibility=new IsolatedPrApproval(h.Tenant,second,h.User,f.Manual.Lines[0]);
        var registry=new DecisionRegistry(eligibility,h.Tenant,second,h.User);
        var approver=PrOwner(h,h.Db,f.Participant,approval:registry);
        var api=RevisionController(approver);
        registry.Trusted=api.HttpContext;
        foreach(var actor in new[]{writer.User,editor.User})
        {
            eligibility.Reviewer=actor;
            var id=Guid.NewGuid();
            var input=SubmitBody(id,RevisionValue(await api.ApprovalContext(second,default)));
            RevisionFailure(await RevisionController(approver,id).Submit(second,input,default),422,"INDEPENDENT_APPROVER_REQUIRED");
        }
        eligibility.Reviewer=Guid.NewGuid();
        var command=Guid.NewGuid();
        var context=RevisionValue(await api.ApprovalContext(second,default));
        var sent=RevisionValue(await RevisionController(approver,command).Submit(second,SubmitBody(command,context),default),202);
        var original=CP6.Core.Services.Oa.ApprovalSubmissionWireV2.Parse(await approver.Submission(second,sent.GetProperty("submissionId").GetGuid(),default)).Value;
        Assert.Contains(writer.User,original.SeparationSubjectIds);
        Assert.Contains(editor.User,original.SeparationSubjectIds);
        var blockedSource=new IsolatedPrApproval(h.Tenant,first,h.User,f.Manual.Lines[0]);
        var blockedRegistry=new DecisionRegistry(blockedSource,h.Tenant,first,h.User);
        var blockedOwner=PrOwner(h,h.Db,f.Participant,approval:blockedRegistry);
        var blockedId=Guid.NewGuid();
        var blockedApi=RevisionController(blockedOwner,blockedId);
        blockedRegistry.Trusted=blockedApi.HttpContext;
        var inputFirst=SubmitBody(blockedId,RevisionValue(await blockedApi.ApprovalContext(first,default)));
        var sentFirst=RevisionValue(await blockedApi.Submit(first,inputFirst,default),202);
        var requestFirst=CP6.Core.Services.Oa.ApprovalSubmissionWireV2.Parse(await blockedOwner.Submission(first,
            sentFirst.GetProperty("submissionId").GetGuid(),default)).Value;
        var blocked=new DecisionCase(f,first,blockedOwner,blockedSource,blockedRegistry,requestFirst,blockedApi);
        blockedSource.Reviewer=editor.User;
        var forbidden=blocked.Issue();
        RevisionValue(await blocked.Receive(forbidden));
        Assert.Contains("INDEPENDENT_APPROVER_REQUIRED",(await blocked.Apply(forbidden)).GetRawText());
        var x=new DecisionCase(f,second,approver,eligibility,registry,original,api);
        var decision=x.Issue();
        RevisionValue(await x.Receive(decision));
        Assert.Equal("APPLIED",(await x.Apply(decision)).GetProperty("application").GetString());
        var ledger=await PrOwner(writer,h.Db,f.Participant).SourceLedger(PrOf(before),default);
        var leaf=ledger.GetProperty("roots")[0].GetProperty("shares").EnumerateArray().Single(l=>PrOf(l)==second);
        Assert.Equal("1",leaf.GetProperty("businessRevision").GetString());
        Assert.False(string.IsNullOrEmpty(leaf.GetProperty("prNo").GetString()));
        // 批准已应用后再拆，旧作者的责任止于该版，拆合操作人继续回避。
        var next=PrOf((await Move(owner,await owner.Revision(second,"1",default))).GetProperty("headResults")[1]);
        var later=new IsolatedPrApproval(h.Tenant,next,h.User,f.Manual.Lines[0]) { Reviewer=writer.User };
        var after=PrOwner(h,h.Db,f.Participant,approval:later);
        var nextId=Guid.NewGuid();
        var nextApi=RevisionController(after,nextId);
        var nextInput=SubmitBody(nextId,RevisionValue(await nextApi.ApprovalContext(next,default)));
        RevisionValue(await nextApi.Submit(next,nextInput,default),202);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02d_requested_dates_cannot_collapse_and_merged_sources_link_to_output()
    {
        await using var h=await Seed();
        var f=await ConfigurePr(h);
        await EnableMovement(h);
        var a=await MovementDraft(f);
        var b=await MovementDraft(f,"8.75000000","2026-12-21");
        var intent=MovementIntent(a,b);
        var id=Guid.NewGuid();
        var api=RevisionController(f.Owner,id);
        Assert.Contains("requiredDate",RevisionFailure(await api.Preview(PrOf(a),intent,default),422,"FIELD_INVALID").GetRawText());
        var separate=JsonNode.Parse(Text(intent))!;
        separate["lines"]![1]!["targets"]![0]!["targetLineKey"]="later";
        var payload=Element(separate);
        var preview=RevisionValue(await api.Preview(PrOf(a),payload,default));
        var result=RevisionValue(await api.Confirm(PrOf(a),ConfirmBody(id,payload,preview),default));
        var merged=PrOf(result.GetProperty("headResults")[0]);
        var rows=(await f.Owner.Revision(merged,"1",default)).GetProperty("lines");
        Assert.Equal(new[]{"2026-12-15","2026-12-21"},rows.EnumerateArray().Select(r=>r.GetProperty("requiredDate").GetString()).Order());
        foreach(var old in new[]{PrOf(a),PrOf(b)})
        {
            var ledger=await f.Owner.SourceLedger(old,default);
            Assert.Equal(merged,PrOf(ledger.GetProperty("roots")[0].GetProperty("shares")[0]));
            Assert.Contains("SUPERSEDED_BY_MERGE",(await f.Owner.ReadReadiness(old,"1",default)).GetRawText());
        }
        Assert.Equal(2,(await f.Owner.SourceLedger(merged,default)).GetProperty("links").GetArrayLength());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02d_cancel_peer_resume_withdraw_and_proof_race_only_one_resolution()
    {
        await using var h=await Seed();
        var f=await ConfigurePr(h);
        await EnableMovement(h);
        var peer=await MovementPeer(h,"pr-handler");
        await using var db=server.Context(new CP6.Core.Services.Common.TenantContext { CurrentTenantId=h.Tenant });
        var proof=new MovementProof();
        var owner=PrOwner(h,h.Db,f.Participant,cancel:proof);
        var other=PrOwner(peer,db,f.Participant,cancel:proof);
        foreach(var mode in new[]{"WITHDRAW","RESUME","RACE"})
        {
            proof.Complete=false;
            var v=await MovementDraft(f);
            var pr=PrOf(v);
            var grant=v.GetProperty("lines")[0].GetProperty("sourceShares")[0].GetProperty("grantRef").GetProperty("id").GetGuid();
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE cp6_main_owner_v1.pr_shares SET state='UNKNOWN',version=version+1 WHERE tenant_id={h.Tenant} AND grant_id={grant}
                """);
            var id=Guid.NewGuid();
            var input=CancelInput(id,v);
            RevisionValue(await RevisionController(owner,id).Cancel(pr,input,default),202);
            var draft=await other.ReadDraft(pr,null,default);
            var work=draft.GetProperty("cancelWork");
            Assert.Equal(id,work.GetProperty("commandId").GetGuid());
            Assert.Equal(h.User,work.GetProperty("registeredBy").GetGuid());
            Assert.NotEmpty(work.GetProperty("waitingFor").EnumerateArray());
            Assert.NotEqual(default,work.GetProperty("registeredAt").GetDateTimeOffset());
            JsonElement Act(string action)=>Element(new {schema=PrIntakeWire.Manual,commandId=id,action,expectedRowVersion=draft.GetProperty("rowVersion")});
            proof.Complete=true;
            var api=RevisionController(other,id);
            if(mode=="RACE")
                await Task.WhenAll(api.Cancel(pr,Act("WITHDRAW"),default),RevisionController(owner,id).Cancel(pr,input,default));
            else
            {
                var done=RevisionValue(await api.Cancel(pr,Act(mode),default));
                Assert.Equal(peer.User,done.GetProperty("handledBy").GetGuid());
                Assert.Equal(mode=="WITHDRAW"?"CANCEL_WITHDRAWN":"SHARES_RELEASED",done.GetProperty("effect").GetString());
            }
            var final=RevisionValue(await RevisionController(owner).Original(id,default,pr)).GetProperty("result");
            var withdrawn=final.GetProperty("effect").GetString()=="CANCEL_WITHDRAWN";
            Assert.Equal("DRAFT",(await owner.ReadDraft(pr,null,default)).GetProperty("documentState").GetString());
            var state=await h.Db.Database.SqlQuery<string>($"""
                SELECT state AS "Value" FROM cp6_main_owner_v1.pr_shares WHERE tenant_id={h.Tenant} AND grant_id={grant}
                """).SingleAsync();
            Assert.Equal(withdrawn?"UNKNOWN":"FREE",state);
            Assert.Equal(0,await PrCount(h,"returns"));
        }
        Assert.Equal(3,await PrCount(h,"cancel_results"));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02d_end_missing_cancel_seals_key_before_late_delivery()
    {
        await using var h=await Seed();
        var f=await ConfigurePr(h);
        await EnableMovement(h);
        await using var db=server.Context(new CP6.Core.Services.Common.TenantContext { CurrentTenantId=h.Tenant });
        var peer=PrOwner(h,db,f.Participant);
        foreach(var race in new[]{false,true})
        {
            var v=await MovementDraft(f);
            var pr=PrOf(v);
            var id=Guid.NewGuid();
            var body=CancelInput(id,v);
            var end=Element(new { schema=PrIntakeWire.Manual,commandId=id,action="END",original=body });
            var api=RevisionController(f.Owner,id);
            var delayed=RevisionController(peer,id);
            if(race) await Task.WhenAll(api.Cancel(pr,end,default),delayed.Cancel(pr,body,default));
            else
            {
                Assert.Equal("CANCEL_ABANDONED",RevisionValue(await api.Cancel(pr,end,default)).GetProperty("effect").GetString());
                Assert.Equal("CANCEL_ABANDONED",RevisionValue(await delayed.Cancel(pr,body,default)).GetProperty("effect").GetString());
            }
            var original=RevisionValue(await api.Original(id,default,pr)).GetProperty("result");
            var abandoned=original.GetProperty("effect").GetString()=="CANCEL_ABANDONED";
            Assert.Equal(abandoned?"DRAFT":"CANCELLED",(await f.Owner.ReadDraft(pr,null,default)).GetProperty("documentState").GetString());
            Assert.Equal(abandoned?0:1,await PrCount(h,"returns"));
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02d_multiple_materials_sixty_lines_and_oversize_preview()
    {
        await using var h=await Seed();
        var f=await ConfigurePr(h);
        await EnableMovement(h);
        var first=f.Manual.Lines[0];
        var second=first with { ItemKey="滚轮",TechnicalBasis=first.TechnicalBasis with { ItemKey="滚轮" } };
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_main_owner_v1.pr_manual_options
            SELECT tenant_id,policy_id,policy_revision,{Guid.NewGuid()},{second.ItemKey},uom,purpose,
                CAST({Text(second.TechnicalBasis)} AS jsonb),estimate,NULL,NULL
            FROM cp6_main_owner_v1.pr_manual_options WHERE tenant_id={h.Tenant}
            """);
        async Task<JsonElement> Create(int count)
        {
            var body=f.Manual with { CommandId=Guid.NewGuid().ToString("D"),ManualSubmissionKey=Guid.NewGuid().ToString("D"),
                Lines=Enumerable.Range(0,count).Select(i=>(i%2==0?first:second) with { ClientLineKey="row-"+i,
                    RequiredDate=new DateOnly(2026,12,10).AddDays(i).ToString("yyyy-MM-dd") }).ToArray() };
            var pr=(await f.Owner.CreateManual(Element(body),default)).GetProperty("resource").GetProperty("id").GetGuid();
            return await f.Owner.Revision(pr,"1",default);
        }
        foreach(var count in new[]{30,110})
        {
            var a=await Create(count);
            var b=await Create(count);
            var intent=JsonNode.Parse(Text(MovementIntent(a,b)))!;
            var index=0;
            foreach(var line in intent["lines"]!.AsArray())
                line!["targets"]![0]!["targetLineKey"]="line-"+(index++%count);
            var body=Element(intent);
            var id=Guid.NewGuid();
            var api=RevisionController(f.Owner,id);
            var response=await api.Preview(PrOf(a),body,default);
            if(count>30)
            {
                RevisionFailure(response,422,"SNAPSHOT_SCHEMA_INVALID");
                Assert.Equal(1,await PrCount(h,"previews"));
                continue;
            }
            var preview=RevisionValue(response);
            var result=RevisionValue(await api.Confirm(PrOf(a),ConfirmBody(id,body,preview),default));
            var pr=PrOf(result.GetProperty("headResults")[0]);
            var lines=(await f.Owner.Revision(pr,"1",default)).GetProperty("lines");
            Assert.Equal(count,lines.GetArrayLength());
            Assert.All(lines.EnumerateArray(),l=>Assert.Equal("6.00000000",l.GetProperty("quantity").GetString()));
            Assert.Equal(2,lines.EnumerateArray().Select(l=>l.GetProperty("itemKey").GetString()).Distinct().Count());
        }
    }
}
