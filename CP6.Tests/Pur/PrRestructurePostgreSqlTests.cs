using Microsoft.EntityFrameworkCore.Storage;
using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.Core.Services.Pur;
using CP6.WebApi.Controllers.Pur;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using static CP6.Core.Services.Pur.PrIntakeWire;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task WP07_02c_A1_forward_preserves_each_original_and_closed_create_contract()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20270117100000_QuoteAllocationLedgerV1");
        await using var h = await SeedForDatabase(database);
        var f = await ConfigurePr(h);
        var api = RevisionController(f.Owner);
        var forged = JsonNode.Parse(Text(f.Manual))!;
        forged["targetHeads"] = new JsonArray();
        async Task<string> Invalid() => Text(RevisionFailure(await api.Create(Element(forged),default),400,"FIELD_INVALID"));
        var before = await Invalid();
        RevisionValue(await api.Create(Element(f.Manual),default),201);
        async Task<string[]> Originals()
        {
            var rows = new List<string>();
            foreach (var table in new[] { "pr_revisions","pr_heads","pr_slots","pr_shares","pr_roots","pr_lines","pr_assignments","operations","pr_outbox" })
            {
                var sql=$"SELECT encode(sha256(convert_to(to_jsonb(t)::text,'UTF8')),'hex') AS \"Value\" FROM cp6_main_owner_v1.{table} t ORDER BY 1";
                rows.AddRange(await h.Db.Database.SqlQueryRaw<string>(sql).ToArrayAsync());
            }
            return rows.ToArray();
        }
        var old = await Originals();
        await h.Db.GetService<IMigrator>().MigrateAsync();
        Assert.Equal(old,await Originals());
        Assert.Equal(before,await Invalid());
        Assert.True(await h.Db.Database.SqlQueryRaw<bool>("""
            SELECT to_regclass('cp6_main_owner_v1.pr_lineage_edges') IS NOT NULL
              AND to_regclass('cp6_main_owner_v1.pr_previews') IS NOT NULL
              AND to_regclass('cp6_main_owner_v1.pr_cancel_work') IS NOT NULL AS "Value"
            """).SingleAsync());
        Assert.Equal(1,await PrCount(h,"heads"));
    }

    [Fact]
    public void WP07_02c_routes_are_explicit_and_scoped_to_one_request()
    {
        var routes = typeof(PrSourceController).GetMethods().SelectMany(m => m.GetCustomAttributes(false)
            .OfType<HttpMethodAttribute>()).SelectMany(a => a.HttpMethods.Select(method => (method,a.Template))).ToArray();
        foreach (var action in new[] { "restructure/preview","restructure/confirm","cancel","source-ledger" })
            Assert.Contains((action=="source-ledger" ? "GET" : "POST","/api/pur/pr/v1/requests/{prId:guid}/"+action),routes);
    }
    private static async Task EnableMovement(Harness h,bool revisionEnabled=false)
    {
        if (!revisionEnabled) await EnableRevision(h);
        var menu = await h.Db.Sys_Menus.SingleAsync(x=>x.MenuKey=="pur-pr");
        CP6.WebApi.Seed.PurPermissionSeed.EnsurePrMovementActions(h.Db);
        foreach (var code in new[] { "source.read","restructure","cancel" })
        {
            Assert.False(await h.Db.Sys_RoleActions.AnyAsync(x=>x.MenuId==menu.MenuId && x.ActionCode==code));
            h.Db.Sys_RoleActions.Add(new() { MenuId=menu.MenuId,RoleId=72,ActionCode=code });
        }
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
    }

    private static async Task<JsonElement> MovementDraft(PrFixture f,string quantity="100.00000000",
        string day="2026-12-15",string constraint="REQUESTED")
    {
        var body=f.Manual with { CommandId=Guid.NewGuid().ToString("D"),ManualSubmissionKey=Guid.NewGuid().ToString("D"),
            Lines=[f.Manual.Lines[0] with { Quantity=quantity,RequiredDate=day,RequiredDateConstraint=constraint }] };
        var pr=(await f.Owner.CreateManual(Element(body),default)).GetProperty("resource").GetProperty("id").GetGuid();
        return await f.Owner.Revision(pr,"1",default);
    }

    private static Guid PrOf(JsonElement version)=>version.GetProperty("prId").GetGuid();
    private static JsonElement MovementIntent(params JsonElement[] versions)
    {
        var split=versions.Length==1;
        var first=versions[0];
        var sources=versions.Select(v=>new { prId=PrOf(v),expectedBusinessRevision=v.GetProperty("businessRevision"),
            expectedRowVersion=v.GetProperty("rowVersion") }).ToArray();
        var targets=new List<object>();
        if (split) targets.Add(new { kind="EXISTING_PR",targetHeadKey="a",sources[0].prId,
            sources[0].expectedBusinessRevision,sources[0].expectedRowVersion });
        targets.Add(new { kind="NEW_PR",targetHeadKey="head-c",clientTargetHeadKey="c",header=new {
            legalEntityKey=first.GetProperty("legalEntityKey"),siteKey=first.GetProperty("siteKey"),
            requesterRef=first.GetProperty("requesterRef"),departmentRef=first.GetProperty("departmentRef"),
            requestDate=first.GetProperty("requestDate"),remarks="接收拆合" } });
        var lines=versions.SelectMany(v=>v.GetProperty("lines").EnumerateArray()).Select(line=>
        {
            object Target(string key,decimal ratio)=>new { targetHeadKey=key,targetLineKey="line-"+key,
                allocations=line.GetProperty("sourceShares").EnumerateArray().Select(s=>new { grantRef=s.GetProperty("grantRef"),
                    quantity=(Quantity(s.GetProperty("canonicalQuantity").GetString()!)*ratio).ToString("F8",System.Globalization.CultureInfo.InvariantCulture),
                    uomCode=s.GetProperty("canonicalUom") }) };
            return new { sourcePrLineId=line.GetProperty("prLineId"),
                targets=split ? new[]{Target("a",0.6m),Target("head-c",0.4m)} : new[]{Target("head-c",1m)} };
        });
        return Element(new { kind=split?"SPLIT":"MERGE",commandDraftId=Guid.NewGuid(),sourceHeads=sources,
            targetHeads=targets,lines,reason="按交付批次调整" });
    }

    private static JsonElement ConfirmBody(Guid id,JsonElement input,JsonElement preview)=>Element(new {
        schema=PrIntakeWire.Manual,commandId=id,previewToken=preview.GetProperty("previewToken"),intentDigest=preview.GetProperty("intentDigest"),
        sourceHeads=input.GetProperty("sourceHeads") });

    private static async Task<JsonElement> Move(PurchaseRequestSourceOwner owner,params JsonElement[] versions)
    {
        var id=Guid.NewGuid();
        var api=RevisionController(owner,id);
        var pr=PrOf(versions[0]);
        var intent=MovementIntent(versions);
        var preview=RevisionValue(await api.Preview(pr,intent,default));
        Assert.False(preview.GetProperty("isExecutionPermit").GetBoolean());
        Assert.True(preview.GetProperty("conservation").EnumerateArray().All(x=>x.GetProperty("balanced").GetBoolean()));
        return RevisionValue(await api.Confirm(pr,ConfirmBody(id,intent,preview),default));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02c_B1_N01_approved_split_freezes_two_distinct_submissions()
    {
        await using var h=await Seed();
        var f=await ConfigurePr(h);
        await EnableMovement(h);
        var first=await MovementDraft(f);
        var pr=PrOf(first);
        var eligibility=new IsolatedPrApproval(h.Tenant,pr,h.User,f.Manual.Lines[0]);
        var registry=new DecisionRegistry(eligibility,h.Tenant,pr,h.User);
        var owner=PrOwner(h,h.Db,f.Participant,approval:registry);
        var api=RevisionController(owner);
        registry.Trusted=api.HttpContext;
        async Task<CP6.Core.Services.Oa.ApprovalSubmitCommandV2> Submit()
        {
            var id=Guid.NewGuid();
            var context=RevisionValue(await api.ApprovalContext(pr,default));
            var result=RevisionValue(await RevisionController(owner,id).Submit(pr,SubmitBody(id,context),default),202);
            return CP6.Core.Services.Oa.ApprovalSubmissionWireV2.Parse(await owner.Submission(pr,result.GetProperty("submissionId").GetGuid(),default)).Value;
        }
        var original=await Submit();
        var x=new DecisionCase(f,pr,owner,eligibility,registry,original,api);
        var approved=x.Issue();
        RevisionValue(await x.Receive(approved));
        await x.Apply(approved);
        var reviewed=await owner.Revision(pr,"1",default);
        var split=await Move(owner,reviewed);
        var heads=split.GetProperty("headResults");
        Assert.Equal("STALE",heads[0].GetProperty("approval").GetString());
        Assert.Equal("NOT_SUBMITTED",heads[1].GetProperty("approval").GetString());
        var next=await owner.Revision(pr,"2",default);
        Assert.Equal("60.00000000",next.GetProperty("lines")[0].GetProperty("quantity").GetString());
        Assert.Equal("40.00000000",(await owner.Revision(PrOf(heads[1]),"1",default)).GetProperty("lines")[0].GetProperty("quantity").GetString());
        Assert.NotEqual(first.GetProperty("canonicalBytesBase64").GetString(),next.GetProperty("canonicalBytesBase64").GetString());
        var second=await Submit();
        Assert.NotEqual(original.Subject,second.Subject);
        Assert.NotEqual(original.Snapshot.CanonicalBytesBase64,second.Snapshot.CanonicalBytesBase64);
        Assert.NotEqual(original.Snapshot.Digest,second.Snapshot.Digest);
        Assert.Equal(2,await PrCount(h,"submissions"));
        await x.Apply(approved);
        Assert.Equal("SUBMITTED",(await owner.ReadDraft(pr,null,default)).GetProperty("documentState").GetString());
        var newEvent=CP6.Core.Services.Oa.ApprovalDecisionWireV2.Parse(registry.Issue(second,eligibility.Reviewer)).Value;
        var signed=registry.Sign(newEvent with { InstanceId=Guid.NewGuid() });
        RevisionValue(await x.Receive(signed));
        Assert.Equal("APPLIED",(await x.Apply(signed)).GetProperty("application").GetString());
        var grant=next.GetProperty("lines")[0].GetProperty("sourceShares")[0].GetProperty("grantRef").GetProperty("id").GetGuid();
        await using (var tx=await h.Db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable))
        {
            var leaf=await owner.RfqLeaf(tx.GetDbTransaction(),pr,grant,2,true,Guid.NewGuid(),default);
            Assert.Equal("2",leaf.Share.GrantRef.Version);
            Assert.Equal(1,await PrCount(h,"claims"));
            await tx.RollbackAsync();
        }
        Assert.Equal(0,await PrCount(h,"claims"));
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_heads SET last_submission={original.SubmissionId}
            WHERE tenant_id={h.Tenant} AND pr_id={pr}
            """);
        await using var changed=await h.Db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        await Assert.ThrowsAsync<CP6.Core.Services.Erp.OrderPriceCorrectionException>(()=>
            owner.RfqLeaf(changed.GetDbTransaction(),pr,grant,2,true,Guid.NewGuid(),default));
        Assert.Equal(0,await PrCount(h,"claims"));
        await changed.RollbackAsync();
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02c_B2_N08_restart_lost_ack_maps_one_new_approvable_head()
    {
        var fault=new PrLostAcknowledgment();
        await using var h=await Seed(fault);
        var f=await ConfigurePr(h);
        await EnableMovement(h);
        async Task<JsonElement> At(int revision)
        {
            var root=revision==4?"MERGE-A":"MERGE-B";
            var allocation=f.Plan.SourceAllocationRef with { Id=root };
            var quantity=revision==4?"60.00000000":"40.00000000";
            var plan=f.Plan with { ConvertRequestId=Guid.NewGuid().ToString("D"),PlannedOrderId=Guid.NewGuid().ToString("D"),
                SourceAllocationRef=allocation,SourceAllocationRootKey=root,PlannedOrderBusinessVersion=revision.ToString(),
                Quantity=quantity,Pegging=[f.Plan.Pegging[0] with { Quantity=quantity,SourceLineKey=root }] };
            f.Participant.Original=plan;
            f.Participant.Portion=Canonical(Element(new { quantity,root,version=revision }));
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_main_owner_v1.pr_source_registry
                SELECT tenant_id,CAST({Text(allocation)} AS jsonb),legal,site,
                  jsonb_set(registry_body::jsonb,ARRAY['sourceAllocationRef'],CAST({Text(allocation)} AS jsonb))::text,
                  namespace_body,valid_until FROM cp6_main_owner_v1.pr_source_registry
                WHERE tenant_id={h.Tenant} AND allocation=CAST({Text(f.Plan.SourceAllocationRef)} AS jsonb)
                """);
            var created=await f.Owner.Receive(f.Caller,Element(plan),default);
            var v=await f.Owner.Revision(PrOf(created),"1",default);
            for(var i=2;i<=revision;i++)
            {
                var id=Guid.NewGuid();
                RevisionValue(await RevisionController(f.Owner,id).Revise(PrOf(v),RevisionBody(id,v,remarks:"第"+i+"版"),default),201);
                v=await f.Owner.Revision(PrOf(v),i.ToString(),default);
            }
            return v;
        }
        var a=await At(4);
        var b=await At(2);
        var pr=PrOf(a);
        var intent=MovementIntent(a,b);
        var preview=RevisionValue(await RevisionController(f.Owner).Preview(pr,intent,default));
        var projection=preview.GetProperty("headProjections")[0];
        Assert.Equal(JsonValueKind.Null,projection.GetProperty("resultPrId").ValueKind);
        Assert.Equal(JsonValueKind.Null,projection.GetProperty("resultPrNo").ValueKind);
        Assert.Equal(2,await PrCount(h,"heads"));
        Assert.Equal(0,await PrCount(h,"lineage_edges"));
        var id=Guid.NewGuid();
        var api=RevisionController(PrOwner(h,h.Db,f.Participant),id);
        var input=ConfirmBody(id,intent,preview);
        fault.Armed=true;
        var unknown=RevisionValue(await api.Confirm(pr,input,default),202);
        Assert.Equal(JsonValueKind.Null,unknown.GetProperty("headResults").ValueKind);
        var replay=RevisionValue(await api.Confirm(pr,input,default));
        Assert.True(replay.GetProperty("command").GetProperty("replayed").GetBoolean());
        var query=RevisionValue(await api.Original(id,default,pr));
        Assert.Equal("RESTRUCTURE",query.GetProperty("kind").GetString());
        Assert.True(JsonElement.DeepEquals(replay,query.GetProperty("result")));
        Assert.True(JsonElement.DeepEquals(replay,RevisionValue(await api.Check(pr,id,input,default))));
        Assert.Equal(3,await PrCount(h,"heads"));
        Assert.Equal(2,await PrCount(h,"slots"));
        Assert.Equal(2,await PrCount(h,"roots"));
        foreach (var replaced in new[]{pr,PrOf(b)})
            Assert.Equal("SUPERSEDED_BY_MERGE",(await f.Owner.ReadDraft(replaced,null,default)).GetProperty("documentState").GetString());
        var head=Assert.Single(replay.GetProperty("headResults").EnumerateArray());
        var c=PrOf(head);
        Assert.Equal("head-c",head.GetProperty("targetHeadKey").GetString());
        var merged=RevisionValue(await api.Revision(c,"1",default));
        var shares=merged.GetProperty("lines")[0].GetProperty("sourceShares").EnumerateArray()
            .ToDictionary(x=>x.GetProperty("rootKey").GetString()!,x=>x.GetProperty("sourceBusinessVersion").GetString());
        Assert.Equal("4",shares["MERGE-A"]);
        Assert.Equal("2",shares["MERGE-B"]);
        Assert.Equal("DRAFT",RevisionValue(await api.Draft(c,default)).GetProperty("documentState").GetString());
        var owner=PrOwner(h,h.Db,f.Participant,approval:new IsolatedPrApproval(h.Tenant,c,h.User,f.Manual.Lines[0]));
        var send=Guid.NewGuid();
        var ready=RevisionController(owner,send);
        RevisionValue(await ready.Submit(c,SubmitBody(send,RevisionValue(await ready.ApprovalContext(c,default))),default),202);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02c_B3_incompatible_header_date_matrix_and_external_ids_are_rejected()
    {
        await using var h=await Seed();
        var f=await ConfigurePr(h);
        await EnableMovement(h);
        var a=await MovementDraft(f,constraint:"HARD");
        var b=await MovementDraft(f,"9.85000000","2026-12-16","HARD");
        var api=RevisionController(f.Owner);
        var pr=PrOf(a);
        var incompatible=MovementIntent(a,b);
        var error=RevisionFailure(await api.Preview(pr,incompatible,default),422,"FIELD_INVALID");
        Assert.Contains("requiredDate",error.GetRawText());
        async Task Bad(Action<JsonNode> edit)
        {
            var input=JsonNode.Parse(Text(MovementIntent(a)))!;
            edit(input);
            RevisionFailure(await api.Preview(pr,Element(input),default),422,"FIELD_INVALID");
        }
        await Bad(n=>n["sourceHeads"]![0]!["prId"]=pr.ToString("D").ToUpperInvariant());
        await Bad(n=>n["targetHeads"]![1]!["header"]!["siteKey"]="异地");
        await Bad(n=>n["lines"]![0]!["targets"]![0]!["allocations"]![0]!["quantity"]="60.00000001");
        await Bad(n=>n["lines"]![0]!["targets"]![0]!["allocations"]![0]!["grantRef"]!["owner"]="OTHER");
        Assert.Equal(0,await PrCount(h,"previews"));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02c_B4_second_target_failure_rolls_back_consumption_and_numbers()
    {
        await using var h=await Seed();
        var f=await ConfigurePr(h);
        await EnableMovement(h);
        var a=await MovementDraft(f);
        var pr=PrOf(a);
        var id=Guid.NewGuid();
        var api=RevisionController(f.Owner,id);
        var intent=MovementIntent(a);
        var input=ConfirmBody(id,intent,RevisionValue(await api.Preview(pr,intent,default)));
        await h.Db.Database.ExecuteSqlRawAsync("""
            CREATE FUNCTION pg_temp.fail_second() RETURNS trigger LANGUAGE plpgsql AS $f$
            BEGIN IF NEW.business_revision=1 THEN RAISE EXCEPTION 'SIMULATED_SECOND'; END IF; RETURN NEW; END $f$;
            CREATE TRIGGER simulated_second BEFORE INSERT ON cp6_main_owner_v1.pr_heads
                FOR EACH ROW EXECUTE FUNCTION pg_temp.fail_second()
            """);
        RevisionFailure(await api.Confirm(pr,input,default),503,"AUTHORITY_FENCE_UNAVAILABLE");
        Assert.Equal(1,await PrCount(h,"revisions"));
        Assert.Equal(0,await PrCount(h,"lineage_edges"));
        await h.Db.Database.ExecuteSqlRawAsync("ALTER TABLE cp6_main_owner_v1.pr_heads DISABLE TRIGGER simulated_second");
        var result=RevisionValue(await api.Confirm(pr,input,default));
        Assert.EndsWith("-0002",result.GetProperty("headResults")[1].GetProperty("prNo").GetString());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02c_C1_two_connections_consume_once_and_opposite_merge_order_has_one_winner()
    {
        await using var h=await Seed();
        var f=await ConfigurePr(h);
        await EnableMovement(h);
        await using var other=server.Context(new CP6.Core.Services.Common.TenantContext { CurrentTenantId=h.Tenant });
        var restart=PrOwner(h,other,f.Participant);
        async Task Race(bool reverse)
        {
            var a=await MovementDraft(f);
            var b=await MovementDraft(f,"7.55000000");
            var first=MovementIntent(a,b);
            var second=reverse ? MovementIntent(b,a) : first;
            var x=Guid.NewGuid();
            var y=Guid.NewGuid();
            var api=RevisionController(f.Owner,x);
            var peer=RevisionController(restart,y);
            var pr=PrOf(a);
            var target=reverse ? PrOf(b) : pr;
            var p=RevisionValue(await api.Preview(pr,first,default));
            var q=reverse ? RevisionValue(await peer.Preview(target,second,default)) : p;
            var race=await Task.WhenAll(api.Confirm(pr,ConfirmBody(x,first,p),default),peer.Confirm(target,ConfirmBody(y,second,q),default));
            RevisionValue(Assert.Single(race.OfType<JsonResult>()));
            var failed=Assert.Single(race.OfType<ObjectResult>());
            if (reverse) RevisionFailure(failed,412,"VERSION_CHANGED");
            else RevisionFailure(failed,409,"PREVIEW_ALREADY_CONSUMED");
        }
        await Race(false);
        await Race(true);
        Assert.Equal(4,await PrCount(h,"lineage_edges"));
        var original=await MovementDraft(f);
        var same=MovementIntent(original);
        var key=Guid.NewGuid();
        var current=PrOf(original);
        var left=RevisionController(f.Owner,key);
        var right=RevisionController(restart,key);
        var body=ConfirmBody(key,same,RevisionValue(await left.Preview(current,same,default)));
        var results=await Task.WhenAll(left.Confirm(current,body,default),right.Confirm(current,body,default));
        var responses=results.Select(x=>RevisionValue(x)).ToArray();
        Assert.Single(responses,x=>x.GetProperty("command").GetProperty("replayed").GetBoolean());
        Assert.True(JsonElement.DeepEquals(responses[0].GetProperty("headResults"),responses[1].GetProperty("headResults")));
        Assert.Equal(6,await PrCount(h,"lineage_edges"));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02c_C2_expiry_revoke_changed_body_and_stale_heads_never_consume()
    {
        await using var h=await Seed();
        var f=await ConfigurePr(h);
        await EnableMovement(h);
        var a=await MovementDraft(f);
        var b=await MovementDraft(f);
        var pr=PrOf(a);
        var id=Guid.NewGuid();
        var api=RevisionController(f.Owner,id);
        var intent=MovementIntent(a,b);
        var input=ConfirmBody(id,intent,RevisionValue(await api.Preview(pr,intent,default)));
        var altered=JsonNode.Parse(Text(input))!;
        altered["intentDigest"]!["value"]=new string('0',64);
        RevisionFailure(await api.Confirm(pr,Element(altered),default),409,"PREVIEW_MISMATCH");
        var late=RevisionController(PrOwner(h,h.Db,f.Participant,clock:new MovementClock(DateTimeOffset.UtcNow.AddMinutes(15))),id);
        RevisionFailure(await late.Confirm(pr,input,default),410,"PREVIEW_EXPIRED");
        var action=await h.Db.Sys_MenuActions.SingleAsync(m=>m.ActionCode=="restructure");
        action.ActionCode="disabled";
        await h.Db.SaveChangesAsync();
        RevisionFailure(await api.Confirm(pr,input,default),404,"NOT_FOUND");
        action.ActionCode="restructure";
        await h.Db.SaveChangesAsync();
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_manual_options SET availability='BLOCKED' WHERE tenant_id={h.Tenant}
            """);
        RevisionFailure(await api.Confirm(pr,input,default),422,"SOURCE_UNREGISTERED");
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_manual_options SET availability='AVAILABLE' WHERE tenant_id={h.Tenant}
            """);
        foreach (var state in new[]{"PROTECTED","EXECUTED","UNKNOWN","BLOCKED"})
        {
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE cp6_main_owner_v1.pr_shares SET state={state} WHERE tenant_id={h.Tenant}
                """);
            RevisionFailure(await api.Confirm(pr,input,default),409,"SHARE_NOT_MOVABLE");
        }
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_shares SET state='FREE' WHERE tenant_id={h.Tenant}
            """);
        var edit=Guid.NewGuid();
        RevisionValue(await RevisionController(f.Owner,edit).Revise(PrOf(b),RevisionBody(edit,b),default),201);
        RevisionFailure(await api.Confirm(pr,input,default),412,"VERSION_CHANGED");
        Assert.Equal(0,await PrCount(h,"lineage_edges"));
    }

    private sealed class MovementClock(DateTimeOffset at) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow()=>at;
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02c_C3_grandchildren_remerge_without_parent_reuse_or_double_count()
    {
        await using var h=await Seed();
        var f=await ConfigurePr(h);
        await EnableMovement(h);
        var a=await MovementDraft(f);
        var pr=PrOf(a);
        var split=await Move(f.Owner,a);
        var b=PrOf(split.GetProperty("headResults")[1]);
        var again=await Move(f.Owner,await f.Owner.Revision(b,"1",default));
        var c=PrOf(again.GetProperty("headResults")[1]);
        await Move(f.Owner,await f.Owner.Revision(pr,"2",default),await f.Owner.Revision(b,"2",default),
            await f.Owner.Revision(c,"1",default));
        var ledger=RevisionValue(await RevisionController(f.Owner).SourceLedger(pr,default));
        var root=Assert.Single(ledger.GetProperty("roots").EnumerateArray());
        Assert.Equal("100.00000000",root.GetProperty("free").GetString());
        Assert.Equal(3,root.GetProperty("shares").GetArrayLength());
        var parent=a.GetProperty("lines")[0].GetProperty("sourceShares")[0].GetProperty("grantRef").GetProperty("id").GetGuid();
        await using var tx=await h.Db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        Assert.Equal("100.000000",(await f.Owner.RfqLeaf(tx.GetDbTransaction(),pr,parent,1,false,null,default)).Share.Quantity);
        Assert.Equal("PR_SHARE_SUPERSEDED",(await Assert.ThrowsAsync<CP6.Core.Services.Erp.OrderPriceCorrectionException>(()=>
            f.Owner.RfqLeaf(tx.GetDbTransaction(),pr,parent,1,true,Guid.NewGuid(),default))).Message);
        await tx.RollbackAsync();
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02c_C4_retry_whole_move_and_reject_outer_and_savepoint_reads()
    {
        var retry=new PrCommitConflict();
        await using var h=await Seed(retry);
        var f=await ConfigurePr(h);
        await EnableMovement(h);
        var a=await MovementDraft(f);
        retry.Remaining=1;
        var result=await Move(f.Owner,a);
        var command=result.GetProperty("command").GetProperty("commandId").GetGuid();
        Assert.Equal(1,retry.Hits);
        Assert.Equal(2,await PrCount(h,"lineage_edges"));
        await using var tx=await h.Db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        var retained=PrOf(a);
        var grant=await h.Db.Database.SqlQuery<Guid>($"""
            SELECT grant_id AS "Value" FROM cp6_main_owner_v1.pr_assignments
            WHERE tenant_id={h.Tenant} AND pr_id={retained} AND revision=2
            """).SingleAsync();
        async Task StagedApproval()
        {
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE cp6_main_owner_v1.pr_heads SET document_state='APPROVED',approval='APPLIED'
                WHERE tenant_id={h.Tenant} AND pr_id={retained}
                """);
            await Assert.ThrowsAsync<CP6.Core.Services.Erp.OrderPriceCorrectionException>(()=>
                f.Owner.RfqLeaf(tx.GetDbTransaction(),retained,grant,2,true,Guid.NewGuid(),default));
            Assert.Equal(0,await PrCount(h,"claims"));
        }
        async Task Denied()=>Assert.Equal("OWNER_PARTICIPANT_UNPROVEN",(await Assert.ThrowsAsync<CP6.Core.Services.Erp.OrderPriceCorrectionException>(
            ()=>f.Owner.ChangeOriginal(PrOf(a),command,default))).Message);
        await tx.CreateSavepointAsync("original");
        await StagedApproval();
        await Denied();
        await tx.RollbackToSavepointAsync("original");
        await Denied();
        await StagedApproval();
        await tx.ReleaseSavepointAsync("original");
        await Assert.ThrowsAsync<CP6.Core.Services.Erp.OrderPriceCorrectionException>(()=>
            f.Owner.RfqLeaf(tx.GetDbTransaction(),retained,grant,2,true,Guid.NewGuid(),default));
        await Denied();
        await tx.RollbackAsync();
    }

    private static JsonElement CancelInput(Guid id,JsonElement v)=>Element(new { schema=PrIntakeWire.Manual,commandId=id,
        expectedRowVersion=v.GetProperty("rowVersion"),reason="需求已终止" });

    [CurrentPermissionPostgresFact]
    public async Task WP07_02c_D1_manual_owner_returns_once_and_unknown_is_recovered()
    {
        var fault=new PrLostAcknowledgment();
        await using var h=await Seed(fault);
        var f=await ConfigurePr(h);
        await EnableMovement(h);
        var a=await MovementDraft(f);
        var id=Guid.NewGuid();
        var pr=PrOf(a);
        var api=RevisionController(f.Owner,id);
        var input=CancelInput(id,a);
        fault.Armed=true;
        var unknown=RevisionValue(await api.Cancel(pr,input,default),202);
        Assert.Equal("UNKNOWN",unknown.GetProperty("outcome").GetString());
        var saved=RevisionValue(await api.Original(id,default,pr)).GetProperty("result");
        Assert.Equal("SUCCEEDED",saved.GetProperty("outcome").GetString());
        Assert.True(JsonElement.DeepEquals(saved,RevisionValue(await api.Cancel(pr,input,default))));
        var ledger=RevisionValue(await api.SourceLedger(pr,default));
        Assert.Equal("100.00000000",ledger.GetProperty("roots")[0].GetProperty("returned").GetString());
        Assert.Equal("CANCELLED",RevisionValue(await api.Draft(pr,default)).GetProperty("documentState").GetString());
        Assert.Equal(2,await PrCount(h,"revisions"));
        Assert.Equal(1,await PrCount(h,"returns"));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02c_D2_executed_sixty_unknown_forty_never_soft_releases()
    {
        await using var h=await Seed();
        var f=await ConfigurePr(h);
        await EnableMovement(h);
        var body=f.Manual with { Lines=[f.Manual.Lines[0] with { Quantity="60" },f.Manual.Lines[1] with { Quantity="40" }] };
        var pr=(await f.Owner.CreateManual(Element(body),default)).GetProperty("resource").GetProperty("id").GetGuid();
        var v=await f.Owner.Revision(pr,"1",default);
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_shares SET state=CASE WHEN quantity=60 THEN 'EXECUTED' ELSE 'UNKNOWN' END
            WHERE tenant_id={h.Tenant}
            """);
        var id=Guid.NewGuid();
        var api=RevisionController(f.Owner,id);
        RevisionFailure(await api.Cancel(pr,CancelInput(id,v),default),409,"CANCELLATION_REQUIRES_PO_DISPOSITION");
        Assert.Equal(1,await PrCount(h,"revisions"));
        Assert.Equal(0,await PrCount(h,"returns"));
        var ledger=RevisionValue(await api.SourceLedger(pr,default));
        Assert.Equal(JsonValueKind.Null,ledger.GetProperty("roots").ValueKind);
        Assert.NotEqual("COMPLETE",ledger.GetProperty("coverage").GetString());
    }

    private sealed class MovementProof : IPrCancelEvidence
    {
        internal bool Complete;
        internal bool Ended { get; set; }
        public PrCancelProof Observe(PrEffectPlan plan)=>new(plan,Guid.NewGuid(),DateTimeOffset.UtcNow.AddMinutes(10),
            Complete,true,true,Ended,Ended);
        public bool Verify(PrCancelProof proof)=>proof.PoExecute==Complete && proof.DemandEnded==Ended;
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02c_D3_pending_rechecks_fences_without_releasing_unproved_or_returning_live_demand()
    {
        await using var h=await Seed();
        var f=await ConfigurePr(h);
        await EnableMovement(h);
        var a=await MovementDraft(f);
        var pr=PrOf(a);
        var id=Guid.NewGuid();
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_shares SET state='UNKNOWN',version=version+1 WHERE tenant_id={h.Tenant}
            """);
        var api=RevisionController(f.Owner,id);
        var input=CancelInput(id,a);
        RevisionFailure(await api.Cancel(pr,input,default),409,"CANCEL_EVIDENCE_UNAVAILABLE");
        Assert.Equal(0,await PrCount(h,"cancel_work"));
        Assert.Equal("DRAFT",(await f.Owner.ReadDraft(pr,null,default)).GetProperty("documentState").GetString());
        var proof=new MovementProof();
        var owner=PrOwner(h,h.Db,f.Participant,cancel:proof);
        var resume=RevisionController(owner,id);
        var pending=RevisionValue(await resume.Cancel(pr,input,default),202);
        Assert.Equal("CANCEL_PENDING",pending.GetProperty("effect").GetString());
        Assert.Equal(1,await PrCount(h,"revisions"));
        Assert.Equal(1,await PrCount(h,"cancel_work"));
        RevisionValue(await resume.Cancel(pr,input,default),202);
        Assert.Equal(0,await PrCount(h,"returns"));
        proof.Complete=true;
        var released=RevisionValue(await resume.Cancel(pr,input,default));
        Assert.Equal("CANCELLED_NO_EFFECT",released.GetProperty("outcome").GetString());
        var live=RevisionValue(await resume.SourceLedger(pr,default));
        Assert.Equal("100.00000000",live.GetProperty("roots")[0].GetProperty("free").GetString());
        Assert.Equal(id,Assert.Single(live.GetProperty("dispositionRefs").EnumerateArray()).GetProperty("id").GetGuid());
        Assert.Equal(0,await PrCount(h,"returns"));
        Assert.Equal(1,await PrCount(h,"revisions"));
        Assert.Equal("CANCELLED_NO_EFFECT",RevisionValue(await api.Original(id,default,pr)).GetProperty("result").GetProperty("outcome").GetString());
        foreach (var state in new[]{"PROTECTED","BLOCKED"})
        {
            var draft=await MovementDraft(f,"3.95000000");
            var next=PrOf(draft);
            var grant=draft.GetProperty("lines")[0].GetProperty("sourceShares")[0].GetProperty("grantRef").GetProperty("id").GetGuid();
            if (state=="PROTECTED")
                await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO cp6_main_owner_v1.pr_claims VALUES({h.Tenant},{Guid.NewGuid()},{grant},1,{h.User},clock_timestamp()+interval '1 hour')
                    """);
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE cp6_main_owner_v1.pr_shares SET state={state},version=2,
                    provenance=provenance||jsonb_build_object('blockedFromState','FREE')
                WHERE tenant_id={h.Tenant} AND grant_id={grant}
                """);
            var key=Guid.NewGuid();
            var attempt=RevisionController(owner,key);
            var cancel=CancelInput(key,draft);
            proof.Complete=false;
            RevisionValue(await attempt.Cancel(next,cancel,default),202);
            proof.Ended=state=="PROTECTED";
            proof.Complete=true;
            var resolved=RevisionValue(await attempt.Cancel(next,cancel,default));
            Assert.Equal(proof.Ended?"SUCCEEDED":"CANCELLED_NO_EFFECT",resolved.GetProperty("outcome").GetString());
            var resolvedLedger=RevisionValue(await attempt.SourceLedger(next,default));
            var account=resolvedLedger.GetProperty("roots")[0];
            Assert.Equal(key,Assert.Single(resolvedLedger.GetProperty("dispositionRefs").EnumerateArray()).GetProperty("id").GetGuid());
            if (state=="PROTECTED") Assert.Single(resolvedLedger.GetProperty("claimRefs").EnumerateArray());
            Assert.Equal("3.95000000",account.GetProperty(proof.Ended?"returned":"free").GetString());
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02c_D4_line_cancellation_is_exclusive_and_other_line_remains_revisable()
    {
        await using var h=await Seed();
        var f=await ConfigurePr(h);
        await EnableMovement(h);
        var pr=(await f.Owner.CreateManual(Element(f.Manual),default)).GetProperty("resource").GetProperty("id").GetGuid();
        var first=await f.Owner.Revision(pr,"1",default);
        var id=Guid.NewGuid();
        var api=RevisionController(f.Owner,id);
        var cancel=new { kind="CANCEL_LINE",prLineId=first.GetProperty("lines")[0].GetProperty("prLineId"),reason="取消本行" };
        var keep=new { kind="KEEP",prLineId=first.GetProperty("lines")[1].GetProperty("prLineId") };
        RevisionFailure(await api.Revise(pr,RevisionBody(id,first,[cancel,keep]),default),422,"FIELD_INVALID");
        var one=RevisionBody(id,first,[cancel],remarks:null!);
        RevisionValue(await api.Revise(pr,one,default));
        Assert.Equal(1,await PrCount(h,"returns"));
        var next=await f.Owner.Revision(pr,"2",default);
        Assert.Single(next.GetProperty("lines").EnumerateArray());
        var other=Guid.NewGuid();
        RevisionValue(await RevisionController(f.Owner,other).Revise(pr,RevisionBody(other,next),default),201);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02c_A2_direct_acl_group_can_commit_member_loses_access_after_revoke()
    {
        var database=await server.CreateIsolatedDatabaseAsync("20270117100000_QuoteAllocationLedgerV1");
        await using var h=await SeedForDatabase(database);
        var f=await ConfigurePr(h);
        await EnableMovement(h);
        var db=h.Db.Database;
        var group="pr_move_"+Guid.NewGuid().ToString("N");
        var member="pr_member_"+Guid.NewGuid().ToString("N");
        var reader="pr_version_"+Guid.NewGuid().ToString("N");
        string[] names=["Sys_User","Sys_Role","Sys_Dept","Sys_UserRole","Sys_RoleMenu","Sys_Menu","Sys_MenuAction",
            "Sys_RoleAction","Sys_RoleDataScope","Sys_RoleFieldPerm","Sys_Tenant"];
        var tables=h.Db.Model.GetEntityTypes().Where(e=>names.Contains(e.ClrType.Name))
            .Select(e=>"public.\""+e.GetTableName()+"\"").ToArray();
        await using var cmd=db.GetDbConnection().CreateCommand();
        cmd.CommandText=$"""
            CREATE ROLE {group} NOLOGIN;
            CREATE ROLE {member} LOGIN INHERIT;
            CREATE ROLE {reader} NOLOGIN;
            GRANT {group} TO {member};
            GRANT USAGE ON SCHEMA public,cp6_main_owner_v1,cp6_authentication_v1,cp6_platform_admin_guard_v1,cp6_po_v1 TO {group};
            GRANT SELECT ON {string.Join(",",tables)},cp6_authentication_v1.identity_admission_revisions,
                cp6_platform_admin_guard_v1.root,cp6_main_owner_v1.pr_installations,cp6_main_owner_v1.pr_claims,
                cp6_main_owner_v1.pr_po_dispositions,cp6_po_v1.portions TO {group};
            GRANT UPDATE(revision) ON cp6_platform_admin_guard_v1.root TO {group};
            GRANT EXECUTE ON FUNCTION cp6_authentication_v1.acquire(),cp6_platform_admin_guard_v1.acquire(),
                cp6_main_owner_v1.pr_access_for(uuid,uuid),cp6_main_owner_v1.pr_options_for(uuid,uuid,text),
                cp6_main_owner_v1.pr_registry_for(uuid,jsonb) TO {group};
            GRANT SELECT,INSERT ON cp6_main_owner_v1.operations,cp6_main_owner_v1.pr_heads,cp6_main_owner_v1.pr_revisions,
                cp6_main_owner_v1.pr_slots,cp6_main_owner_v1.pr_lines,cp6_main_owner_v1.pr_roots,cp6_main_owner_v1.pr_shares,
                cp6_main_owner_v1.pr_assignments,cp6_main_owner_v1.pr_outbox,cp6_main_owner_v1.pr_changes TO {group};
            GRANT SELECT,INSERT,UPDATE(last_number) ON cp6_main_owner_v1.pr_numbers TO {group};
            GRANT UPDATE(root_id) ON cp6_main_owner_v1.pr_roots TO {group};
            GRANT UPDATE(state,version) ON cp6_main_owner_v1.pr_shares TO {group};
            GRANT UPDATE(business_revision,control_version,approval,document_state) ON cp6_main_owner_v1.pr_heads TO {group};
            GRANT SELECT ON cp6_main_owner_v1.pr_revisions TO {reader};
            """;
        await cmd.ExecuteNonQueryAsync();
        await h.Db.GetService<IMigrator>().MigrateAsync();
        Assert.Equal(0,await db.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace,
              LATERAL aclexplode(c.relacl) a WHERE n.nspname='cp6_main_owner_v1'
              AND c.relname IN ('pr_previews','pr_preview_control','pr_movement_heads','pr_lineage_edges','pr_cancel_work','pr_returns','pr_cancel_results')
              AND (a.grantee=0 OR a.grantee IN (SELECT oid FROM pg_roles WHERE rolname IN ({reader},{member})))
            """).SingleAsync());
        Assert.Equal(0,await db.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM pg_proc p CROSS JOIN LATERAL aclexplode(p.proacl) a
            WHERE p.oid='cp6_pur_gr_v1.committed_tuple(pg_catalog.xid)'::regprocedure AND
              (a.grantee=0 OR a.grantee IN (SELECT oid FROM pg_roles WHERE rolname IN ({member},{reader},'pg_read_all_data')))
            """).SingleAsync());
        cmd.CommandText=$"SET ROLE {member}";
        await cmd.ExecuteNonQueryAsync();
        try
        {
            var first=await MovementDraft(f);
            var split=await Move(f.Owner,first);
            var c=PrOf(split.GetProperty("headResults")[1]);
            var id=Guid.NewGuid();
            var api=RevisionController(f.Owner,id);
            var v=RevisionValue(await api.Revision(c,"1",default));
            RevisionValue(await api.Cancel(c,CancelInput(id,v),default));
            RevisionValue(await api.SourceLedger(c,default));
            cmd.CommandText=$"RESET ROLE; REVOKE {group} FROM {member}; SET ROLE {member}";
            await cmd.ExecuteNonQueryAsync();
            RevisionFailure(await api.SourceLedger(c,default),404,"NOT_FOUND");
        }
        finally { await db.ExecuteSqlRawAsync("RESET ROLE"); }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02c_A3_same_404_hidden_sibling_child_and_revoked_menu()
    {
        await using var h=await Seed();
        var f=await ConfigurePr(h);
        await EnableMovement(h);
        var a=await MovementDraft(f);
        var pr=PrOf(a);
        var api=RevisionController(f.Owner);
        var legacy=new CP6.Entity.DomainModels.Pur.PurchaseRequest { PrNo="LEGACY-REQ",Source="shortage",
            SourceRefNo="AUTO",RequestDate=DateTime.UtcNow,Creator=await h.Db.Sys_Users.Where(u=>u.Id==h.User)
                .Select(u=>u.UserName).SingleAsync() };
        h.Db.PurchaseRequests.Add(legacy);
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        var old=JsonNode.Parse(Text(MovementIntent(a)))!;
        old["sourceHeads"]![0]!["prId"]=legacy.Id;
        RevisionFailure(await api.Preview(legacy.Id,Element(old),default),422,"LEGACY_EVIDENCE_INSUFFICIENT");
        Assert.Equal(0,await PrCount(h,"previews"));
        var moved=await Move(f.Owner,a);
        var id=moved.GetProperty("command").GetProperty("commandId").GetGuid();
        var c=PrOf(moved.GetProperty("headResults")[1]);
        var number=moved.GetProperty("headResults")[1].GetProperty("prNo").GetString();
        Assert.Equal(c,PrOf(RevisionValue(await api.ByNumber(number,default))));
        static byte[] Hidden(IActionResult response)=>Raw(RevisionFailure(response,404,"NOT_FOUND"));
        var missing=Hidden(await api.SourceLedger(Guid.NewGuid(),default));
        Assert.Equal(missing,Hidden(await api.ByNumber("PR-不存在",default)));
        Assert.Equal(missing,Hidden(await api.Revision(pr,"999",default)));
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_heads SET creator={Guid.NewGuid()} WHERE tenant_id={h.Tenant} AND pr_id={c}
            """);
        Assert.Equal(missing,Hidden(await api.SourceLedger(pr,default)));
        Assert.Equal(missing,Hidden(await api.ByNumber(number,default)));
        Assert.Equal(missing,Hidden(await api.Original(id,default,pr)));
        await h.Db.Sys_Menus.Where(m=>m.MenuKey=="pur-pr").ExecuteUpdateAsync(x=>x.SetProperty(m=>m.Enable,false));
        Assert.Equal(missing,Hidden(await api.SourceLedger(c,default)));
        Assert.Equal(missing,Hidden(await api.Original(Guid.NewGuid(),default,pr)));
    }

}
