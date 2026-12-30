using System.Text.Json;
using CP6.Core.Services.Common;
using CP6.Core.Services.Oa;
using CP6.Core.Services.Pur;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Pur.PrIntakeWire;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static object Metadata(JsonElement line, JsonElement estimate, string date = "2026-12-15") => new
    {
        kind = "EDIT_METADATA", prLineId = line.GetProperty("prLineId"), requiredDate = date,
        requiredDateConstraint = "REQUESTED", estimate, suggestedSupplierRef = (object?)null
    };

    private static async Task<JsonElement> ReviseFrom(PurchaseRequestSourceOwner owner, Guid pr, JsonElement before,
        string remarks, params object[] lines)
    {
        var id = Guid.NewGuid();
        var api = RevisionController(owner,id);
        var body = RevisionBody(id,before,lines.Length == 0 ? null : lines,remarks);
        var result = RevisionValue(await api.Revise(pr,body,default),201);
        var next = result.GetProperty("resource").GetProperty("businessRevision").GetString()!;
        var old = RevisionValue(await api.Revision(pr,before.GetProperty("businessRevision").GetString()!,default));
        Assert.Equal(before.GetProperty("canonicalBytesBase64").GetString(),old.GetProperty("canonicalBytesBase64").GetString());
        return RevisionValue(await api.Revision(pr,next,default));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02y_next_day_preserves_header_and_history_for_draft_rejection_and_plan_addition()
    {
        await using var h = await Seed();
        var f = await ConfigurePr(h);
        await EnableRevision(h);
        var pr = (await f.Owner.CreateManual(Element(f.Manual with { Lines = [f.Manual.Lines[0]] }),default))
            .GetProperty("resource").GetProperty("id").GetGuid();
        var plan = (await f.Owner.Receive(f.Caller,Element(f.Plan),default)).GetProperty("prId").GetGuid();
        var api = RevisionController(f.Owner);
        var first = RevisionValue(await api.Revision(pr,"1",default));
        var originalPlan = RevisionValue(await api.Revision(plan,"1",default));
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_access SET business_date=DATE '2026-12-02'
            WHERE tenant_id={h.Tenant} AND subject={h.User}
            """);
        var second = await ReviseFrom(f.Owner,pr,first,"隔天补充备注");
        var third = await ReviseFrom(f.Owner,pr,second,"隔天补充备注",
            Metadata(second.GetProperty("lines")[0],f.Manual.Lines[0].Estimate,"2026-12-12"));
        Assert.Equal("2026-12-12",third.GetProperty("lines")[0].GetProperty("requiredDate").GetString());
        // 乙二尚未接入，只模拟驳回后的头状态。
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_heads SET document_state='REJECTED',approval='REJECTED',control_version=control_version+1
            WHERE tenant_id={h.Tenant} AND pr_id={pr}
            """);
        var rejected = RevisionValue(await api.Revision(pr,"3",default));
        var fourth = await ReviseFrom(f.Owner,pr,rejected,"驳回后修订");
        Assert.Equal("2026-12-01",fourth.GetProperty("requestDate").GetString());
        var mixed = await ReviseFrom(f.Owner,plan,originalPlan,"增加人工行",
            new { kind="KEEP",prLineId=originalPlan.GetProperty("lines")[0].GetProperty("prLineId") },
            new { kind="ADD_MANUAL",line=f.Manual.Lines[0] });
        Assert.Equal("2026-12-01",mixed.GetProperty("requestDate").GetString());
        var root = mixed.GetProperty("lines")[1].GetProperty("sourceShares")[0].GetProperty("rootKey").GetGuid();
        var portion = await h.Db.Database.SqlQuery<byte[]>($"""
            SELECT source_portion AS "Value" FROM cp6_main_owner_v1.pr_roots WHERE tenant_id={h.Tenant} AND root_id={root}
            """).SingleAsync();
        var added = JsonSerializer.Deserialize<JsonElement>(portion);
        Assert.Equal("2026-12-02",added.GetProperty("requestDate").GetString());
        Assert.Equal(h.User,added.GetProperty("actor").GetGuid());
        var wrong = Guid.NewGuid();
        var forged = System.Text.Json.Nodes.JsonNode.Parse(RevisionBody(wrong,fourth).GetRawText())!;
        forged["content"]!["requestDate"] = "2026-12-02";
        RevisionFailure(await RevisionController(f.Owner,wrong).Revise(pr,Element(forged),default),422,"HEADER_AUTHORITY_UNRESOLVED");
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02y_stale_quote_can_be_kept_or_replaced_but_blocked_original_still_stops_submission()
    {
        await using var h = await Seed();
        var f = await ConfigurePr(h);
        await EnableRevision(h);
        JsonElement Quote(string amount) => Element(new { kind="KNOWN", amount, currencyCode="CNY", priceUom="EA",
            basisRef=new PrNativeRef("SIMULATED","采购估价",amount), asOf="2026-12-01T10:00:00.000Z" });
        var before = Quote("1.2500");
        var after = Quote("1.3500");
        var line = f.Manual.Lines[0] with { Estimate=before };
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_manual_options SET estimate=CAST({Text(before)} AS jsonb) WHERE tenant_id={h.Tenant}
            """);
        var pr = (await f.Owner.CreateManual(Element(f.Manual with { Lines=[line] }),default))
            .GetProperty("resource").GetProperty("id").GetGuid();
        var owner = PrOwner(h,h.Db,f.Participant,approval:new IsolatedPrApproval(h.Tenant,pr,h.User,line));
        var id = Guid.NewGuid();
        var api = RevisionController(owner,id);
        var first = RevisionValue(await api.Revision(pr,"1",default));
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_manual_options SET availability='STALE' WHERE tenant_id={h.Tenant};
            INSERT INTO cp6_main_owner_v1.pr_manual_options
            SELECT tenant_id,policy_id,policy_revision,{Guid.NewGuid()},item,uom,purpose,technical,CAST({Text(after)} AS jsonb),NULL,NULL
            FROM cp6_main_owner_v1.pr_manual_options WHERE tenant_id={h.Tenant}
            """);
        var second = await ReviseFrom(owner,pr,first,"只改备注");
        Assert.Contains("ESTIMATE_STALE",RevisionValue(await api.Validation(pr,default)).GetRawText());
        var old = SubmitBody(id,RevisionValue(await api.ApprovalContext(pr,default)));
        RevisionFailure(await api.Submit(pr,old,default),422,"ESTIMATE_STALE");
        var third = await ReviseFrom(owner,pr,second,"替换估价",Metadata(second.GetProperty("lines")[0],after));
        Assert.True(JsonElement.DeepEquals(first.GetProperty("lines")[0].GetProperty("sourceShares"),
            third.GetProperty("lines")[0].GetProperty("sourceShares")));
        var send = SubmitBody(id,RevisionValue(await api.ApprovalContext(pr,default)));
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_manual_options SET availability='BLOCKED'
            WHERE tenant_id={h.Tenant} AND option_id={f.Option}
            """);
        RevisionFailure(await api.Submit(pr,send,default),422,"SOURCE_UNREGISTERED");
        Assert.Equal(0,await PrCount(h,"submissions"));
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_manual_options SET availability='STALE'
            WHERE tenant_id={h.Tenant} AND option_id={f.Option}
            """);
        // 原请求迟到和用户重试使用两条连接，无论抵达顺序如何都只能登记同一轮。
        await using var other = server.Context(new TenantContext { CurrentTenantId=h.Tenant });
        var retry = RevisionController(PrOwner(h,other,f.Participant,approval:owner.ApprovalSource),id);
        var results = await Task.WhenAll(api.Submit(pr,send,default),retry.Submit(pr,send,default));
        var replies = results.Select(r=>RevisionValue(r,202)).ToArray();
        Assert.Single(replies,r=>r.GetProperty("replayed").GetBoolean());
        Assert.Single(replies.Select(r=>r.GetProperty("submissionId").GetGuid()).Distinct());
        Assert.Equal(1,await PrCount(h,"submissions"));
        Assert.Equal(1,await PrCount(h,"outbox"));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02y_policy_upgrade_checks_current_terms_and_freezes_review_without_rewriting_original()
    {
        await using var h = await Seed();
        var f = await ConfigurePr(h);
        await EnableRevision(h);
        var pr = (await f.Owner.CreateManual(Element(f.Manual),default)).GetProperty("resource").GetProperty("id").GetGuid();
        var source = new IsolatedPrApproval(h.Tenant,pr,h.User,f.Manual.Lines[0]);
        var owner = PrOwner(h,h.Db,f.Participant,approval:source);
        var id = Guid.NewGuid();
        var api = RevisionController(owner,id);
        var first = RevisionValue(await api.Revision(pr,"1",default));
        var change = RevisionBody(id,first);
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_access SET revision='v2',policy_id={Guid.NewGuid()} WHERE tenant_id={h.Tenant};
            INSERT INTO cp6_main_owner_v1.pr_manual_options
            SELECT tenant_id,policy_id,'v2',{Guid.NewGuid()},item,'BOX',purpose,technical,estimate,supplier,finance_context
            FROM cp6_main_owner_v1.pr_manual_options WHERE tenant_id={h.Tenant}
            """);
        RevisionFailure(await api.Revise(pr,change,default),422,"SOURCE_VERIFICATION_RESTRICTED");
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_access SET policy_id={f.Policy} WHERE tenant_id={h.Tenant}
            """);
        RevisionFailure(await api.Revise(pr,change,default),422,"SOURCE_POLICY_MISMATCH");
        Assert.Contains("SOURCE_POLICY_MISMATCH",RevisionValue(await api.Validation(pr,default)).GetRawText());
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_manual_options SET uom='EA' WHERE tenant_id={h.Tenant} AND policy_revision='v2'
            """);
        var next = await ReviseFrom(owner,pr,first,"按现行政策复核");
        Assert.True(JsonElement.DeepEquals(first.GetProperty("lines"),next.GetProperty("lines")));
        var cmd = SubmitBody(id,RevisionValue(await api.ApprovalContext(pr,default)));
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_manual_options SET availability='BLOCKED'
            WHERE tenant_id={h.Tenant} AND policy_revision='v1'
            """);
        RevisionFailure(await api.Submit(pr,cmd,default),422,"SOURCE_UNREGISTERED");
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_manual_options SET availability='STALE'
            WHERE tenant_id={h.Tenant} AND policy_revision='v1'
            """);
        var submission = RevisionValue(await api.Submit(pr,cmd,default),202).GetProperty("submissionId").GetGuid();
        var original = ApprovalSubmissionWireV2.Parse(await owner.Submission(pr,submission,default)).Value;
        Assert.Contains(new ApprovalRefV2("Main Procurement Policy",f.Policy.ToString("D"),"v2"),original.Snapshot.ImmutableEvidenceRefs);
        Assert.Equal("v1",next.GetProperty("lines")[0].GetProperty("sourceShares")[0]
            .GetProperty("conversionEvidenceRef").GetProperty("version").GetString());
        Assert.Equal("v1",await h.Db.Database.SqlQuery<string>($"""
            SELECT DISTINCT provenance->'authorizationRef'->>'version' AS "Value"
            FROM cp6_main_owner_v1.pr_shares WHERE tenant_id={h.Tenant}
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02y_authorized_colleague_can_revise_but_cannot_approve_their_revision()
    {
        await using var h = await Seed();
        var f = await ConfigurePr(h);
        await EnableRevision(h);
        var colleague = Guid.NewGuid();
        h.Db.Sys_Users.Add(new() { Id=colleague,UserName="revision-colleague",RoleId=72 });
        h.Db.Sys_RoleDataScopes.Add(new() { RoleId=72,ResourceKey="pur-pr",ScopeType=5 });
        await h.Db.SaveChangesAsync();
        var requester = new PrNativeRef("Main IAM",colleague.ToString("D"),"1");
        var department = new PrNativeRef("Main IAM",Guid.NewGuid().ToString("D"),"1");
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_main_owner_v1.pr_access
            SELECT tenant_id,{colleague},legal,site,policy_id,revision,CAST({Text(requester)} AS jsonb),
                CAST({Text(department)} AS jsonb),DATE '2026-12-02',valid_until,true,true,false
            FROM cp6_main_owner_v1.pr_access WHERE tenant_id={h.Tenant} AND subject={h.User}
            """);
        var pr = (await f.Owner.CreateManual(Element(f.Manual),default)).GetProperty("resource").GetProperty("id").GetGuid();
        var http = new DefaultHttpContext { User=CurrentPermissionContextTests.Principal(colleague,h.Tenant) };
        var other = PrOwner(h with { User=colleague,Http=http },h.Db,f.Participant);
        var first = RevisionValue(await RevisionController(other).Revision(pr,"1",default));
        var second = await ReviseFrom(other,pr,first,"同事代为修订");
        Assert.Equal(colleague,second.GetProperty("createdBy").GetGuid());
        Assert.Equal(JsonValueKind.Null,second.GetProperty("requesterRef").ValueKind);
        Assert.Equal(JsonValueKind.Null,second.GetProperty("departmentRef").ValueKind);
        // 另一人再改一版，上一版同事仍不能批准其中保留的修改。
        await ReviseFrom(f.Owner,pr,second,"后续修订");
        var source = new IsolatedPrApproval(h.Tenant,pr,h.User,f.Manual.Lines[0]) { Reviewer=colleague };
        var owner = PrOwner(h,h.Db,f.Participant,approval:source);
        var id = Guid.NewGuid();
        var api = RevisionController(owner,id);
        var cmd = SubmitBody(id,RevisionValue(await api.ApprovalContext(pr,default)));
        RevisionFailure(await api.Submit(pr,cmd,default),422,"INDEPENDENT_APPROVER_REQUIRED");
        source.Reviewer = Guid.NewGuid();
        var sent = RevisionValue(await api.Submit(pr,cmd,default),202).GetProperty("submissionId").GetGuid();
        var original = ApprovalSubmissionWireV2.Parse(await owner.Submission(pr,sent,default)).Value;
        Assert.Contains(colleague,original.SeparationSubjectIds);
        Assert.Contains(h.User,original.SeparationSubjectIds);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02y_unmapped_requester_is_distinct_from_an_ineligible_reviewer()
    {
        await using var h = await Seed();
        var f = await ConfigurePr(h);
        await EnableRevision(h);
        var requester = new PrNativeRef("Main IAM","员工甲","1");
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_access SET requester=CAST({Text(requester)} AS jsonb) WHERE tenant_id={h.Tenant}
            """);
        var pr = (await f.Owner.CreateManual(Element(f.Manual with { RequesterRef=requester }),default))
            .GetProperty("resource").GetProperty("id").GetGuid();
        var owner = PrOwner(h,h.Db,f.Participant,approval:new IsolatedPrApproval(h.Tenant,pr,h.User,f.Manual.Lines[0]));
        var id = Guid.NewGuid();
        var api = RevisionController(owner,id);
        var report = RevisionValue(await api.Validation(pr,default)).GetRawText();
        Assert.Contains("REQUESTER_ID_UNRESOLVED",report);
        Assert.DoesNotContain("INDEPENDENT_APPROVER_REQUIRED",report);
        var cmd = SubmitBody(id,RevisionValue(await api.ApprovalContext(pr,default)));
        RevisionFailure(await api.Submit(pr,cmd,default),422,"REQUESTER_ID_UNRESOLVED");
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02y_read_only_group_can_review_a_revised_request_without_command_disclosure()
    {
        await using var h = await Seed();
        var f = await ConfigurePr(h);
        await EnableRevision(h);
        var pr = (await f.Owner.CreateManual(Element(f.Manual),default)).GetProperty("resource").GetProperty("id").GetGuid();
        var api = RevisionController(f.Owner);
        var first = RevisionValue(await api.Revision(pr,"1",default));
        await ReviseFrom(f.Owner,pr,first,"只读人员可核对本版");
        api.Request.QueryString = new QueryString("?view=readiness");
        var absent = RevisionFailure(await api.Draft(Guid.NewGuid(),default),404,"NOT_FOUND");
        await CheckPrReaderGroup(h,async () =>
        {
            Assert.False(await h.Db.Database.SqlQueryRaw<bool>("""
                SELECT has_table_privilege(current_user,'cp6_main_owner_v1.pr_changes','SELECT') AS "Value"
                """).SingleAsync());
            var view = RevisionValue(await api.Draft(pr,default));
            Assert.Equal("2",view.GetProperty("businessRevision").GetString());
            Assert.Contains("APPROVAL_SOURCE_MISSING",view.GetRawText());
        },async () => Assert.Equal(Raw(absent),Raw(RevisionFailure(await api.Draft(pr,default),404,"NOT_FOUND"))));
    }
}
