using CP6.Core.Services.Common;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using System.Text.Json;
using CP6.Core.Services.Pur;
using CP6.WebApi.Controllers.Pur;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static CP6.Core.Services.Pur.PrIntakeWire;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task WP07_02b1_source_validation_explains_closed_production_and_preserves_legacy_dto()
    {
        await using var h = await Seed();
        var f = await ConfigurePr(h);
        await using var services = new ServiceCollection().AddSingleton(f.Owner).BuildServiceProvider();
        var http = new DefaultHttpContext { RequestServices = services };
        var controller = new PrSourceController { ControllerContext = new() { HttpContext = http } };
        var forged = System.Text.Json.Nodes.JsonNode.Parse(Text(f.Manual))!;
        forged["policyLocator"] = Guid.NewGuid();
        var invalid = Assert.IsType<ObjectResult>(await controller.Create(Element(forged), default));
        Assert.Equal(400, invalid.StatusCode);
        Assert.Equal("FIELD_INVALID", Element(invalid.Value).GetProperty("code").GetString());
        var created = Assert.IsType<JsonResult>(await controller.Create(Element(f.Manual), default));
        var pr = Assert.IsType<JsonElement>(created.Value).GetProperty("resource").GetProperty("id").GetGuid();
        var result = Assert.IsType<JsonResult>(await controller.Validation(pr,default));
        var view = Assert.IsType<JsonElement>(result.Value);
        Assert.False(view.GetProperty("canSubmit").GetBoolean());
        Assert.Contains("APPROVAL_SOURCE_MISSING",view.GetRawText());
        Assert.Equal(8,Convert.FromBase64String(view.GetProperty("rowVersion").GetString()!).Length);
        Assert.Equal(0, await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_main_owner_v1.pr_outbox WHERE pr_id={pr}
            """).SingleAsync());
    }
    private static async Task EnableRevision(Harness h)
    {
        var menu = await h.Db.Sys_Menus.SingleAsync(x => x.MenuKey == "pur-pr");
        foreach (var action in new[] { "revise", "history.read", "approval.read", "approval.submit", "withdraw", "approval.apply" })
        {
            h.Db.Sys_MenuActions.Add(new() { MenuId = menu.MenuId, ActionCode = action, ActionName = action });
            h.Db.Sys_RoleActions.Add(new() { MenuId = menu.MenuId, RoleId = 72, ActionCode = action });
        }
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
    }

    private static PrSourceController RevisionController(PurchaseRequestSourceOwner owner, Guid command = default)
    {
        var http = new DefaultHttpContext { RequestServices = new ServiceCollection().AddSingleton(owner).BuildServiceProvider() };
        if (command != Guid.Empty) http.Request.Headers["Idempotency-Key"] = command.ToString("D");
        return new PrSourceController { ControllerContext = new() { HttpContext = http } };
    }

    private static JsonElement RevisionBody(Guid command, JsonElement version, object[]? mutations = null, string remarks = "复核交期")
        => Element(new { schema = PrIntakeWire.Manual, commandId = command, expectedRowVersion = version.GetProperty("rowVersion"),
            expectedBusinessRevision = version.GetProperty("businessRevision"), reason = "更新申请",
            content = new { requesterRef = (object?)null, departmentRef = (object?)null, requestDate = "2026-12-01", remarks,
                lines = mutations ?? version.GetProperty("lines").EnumerateArray()
                    .Select(x => (object)new { kind = "KEEP", prLineId = x.GetProperty("prLineId") }).ToArray() } });

    private static JsonElement RevisionValue(IActionResult result, int status = 200)
    {
        var json = Assert.IsType<JsonResult>(result);
        Assert.Equal(status, json.StatusCode);
        return Assert.IsType<JsonElement>(json.Value);
    }

    private static JsonElement RevisionFailure(IActionResult result, int status, string code)
    {
        var problem = Assert.IsType<ObjectResult>(result);
        Assert.Equal(status, problem.StatusCode);
        var body = Element(problem.Value);
        Assert.Equal(code, body.GetProperty("code").GetString());
        return body;
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02b1_revision_CAS_retries_once_and_keeps_exact_history_and_protected_leaves()
    {
        var conflict = new PrCommitConflict();
        await using var h = await Seed(conflict);
        var f = await ConfigurePr(h);
        await EnableRevision(h);
        var pr = (await f.Owner.CreateManual(Element(f.Manual),default)).GetProperty("resource").GetProperty("id").GetGuid();
        var id = Guid.NewGuid();
        var api = RevisionController(f.Owner,id);
        var first = RevisionValue(await api.Revision(pr,"1",default));
        var cmd = RevisionBody(id,first);
        var keep = cmd.GetProperty("content").GetProperty("lines")[0];
        var line = keep.GetProperty("prLineId").GetGuid();
        Task<IActionResult> Revise(params object[] lines) => api.Revise(pr,RevisionBody(id,first,lines),default);
        RevisionFailure(await Revise(keep),422,"FIELD_INVALID");
        RevisionFailure(await Revise(keep,keep),422,"FIELD_INVALID");
        RevisionFailure(await Revise(keep,new { kind="CANCEL_LINE",prLineId=line,reason="取消" }),422,"FIELD_INVALID");
        var error = RevisionFailure(await Revise(new { kind="EDIT_METADATA",prLineId=line,purpose="OTHER" },keep),422,"FIELD_INVALID");
        Assert.Contains("content.lines[0].technicalBasis.purpose",error.GetRawText());
        RevisionFailure(await Revise(new { kind="KEEP",prLineId=line.ToString("D").ToUpperInvariant() },keep),422,"FIELD_INVALID");
        RevisionFailure(await RevisionController(f.Owner).Revise(pr,cmd,default),400,"IDEMPOTENCY_KEY_INVALID");
        Assert.Equal(1,await PrCount(h,"revisions"));
        conflict.Remaining = 1;
        var result = RevisionValue(await api.Revise(pr,cmd,default),201);
        Assert.Equal(1,conflict.Hits);
        Assert.Equal("2",result.GetProperty("resource").GetProperty("businessRevision").GetString());
        Assert.True(RevisionValue(await api.Revise(pr,cmd,default)).GetProperty("replayed").GetBoolean());
        RevisionFailure(await api.Revise(pr,RevisionBody(id,first,remarks:"异文"),default),409,"INTENT_PAYLOAD_CONFLICT");
        var second = RevisionValue(await api.Revision(pr,"2",default));
        Assert.Equal("复核交期",second.GetProperty("remarks").GetString());
        Assert.True(JsonElement.DeepEquals(first.GetProperty("lines"),second.GetProperty("lines")));
        Assert.Equal(first.GetProperty("canonicalBytesBase64").GetString(),
            RevisionValue(await api.Revision(pr,"1",default)).GetProperty("canonicalBytesBase64").GetString());
        Assert.NotEqual(first.GetProperty("canonicalBytesBase64").GetString(),second.GetProperty("canonicalBytesBase64").GetString());
        var next = Guid.NewGuid();
        var stale = RevisionFailure(await RevisionController(f.Owner,next).Revise(pr,RevisionBody(next,first),default),412,"VERSION_CHANGED");
        Assert.Equal(second.GetProperty("rowVersion").GetString(),stale.GetProperty("currentRowVersion").GetString());
        foreach (var state in new[]{"PROTECTED","EXECUTED","UNKNOWN"})
        {
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"UPDATE cp6_main_owner_v1.pr_shares SET state={state} WHERE tenant_id={h.Tenant}");
            RevisionFailure(await RevisionController(f.Owner,next).Revise(pr,RevisionBody(next,second,remarks:"不得覆盖"),default),409,"SHARE_NOT_MOVABLE");
        }
        Assert.Equal(2,await PrCount(h,"revisions"));
        Assert.Equal(1,await PrCount(h,"changes"));
    }
    private sealed class IsolatedPrApproval(Guid tenant, Guid pr, Guid actor, PrDraftLine original) : IPrApprovalSource
    {
        internal string Mode { get; init; } = "SIMULATED";
        internal Guid Reviewer { get; set; } = Guid.NewGuid();
        internal bool Enabled { get; set; } = true;
        internal bool RevokeAtFinalCheck { get; set; }
        internal bool? AllowSourcing { get; set; } = true;
        internal bool Technical { get; set; } = true;
        internal DateTimeOffset Until { get; set; } = DateTimeOffset.UtcNow.AddHours(1);
        internal string OwnerName { get; set; } = "MainProcurement";
        internal Guid Policy { get; } = Guid.NewGuid();
        public PrApprovalProof? Resolve(PrApprovalRequest subject)
        {
            if (!Enabled || subject.Tenant != tenant || subject.Environment != Mode || subject.Pr != pr
                || subject.Actor != actor || subject.Subject.BusinessOwner != OwnerName) return null;
            if (RevokeAtFinalCheck) Enabled=false;
            return new(subject, Reviewer, Policy, "rev-1", Until, AllowSourcing,
                subject.Lines.Select(x => new PrApprovalLineProof(x.Id,
                    Technical ? original.TechnicalBasis : null, true, false)).ToArray(), "PURCHASE_REQUEST_APPROVAL");
        }
    }

    private static JsonElement SubmitBody(Guid id, JsonElement context) =>
        Element(new { schema = PrIntakeWire.Manual, commandId = id, expectedRowVersion = context.GetProperty("rowVersion"),
            expectedBusinessRevision = context.GetProperty("businessRevision"), policyLocator = context.GetProperty("policyLocator"),
            reason = "申请审批" });

    [CurrentPermissionPostgresFact]
    public async Task WP07_02b1_submission_freezes_OA_bytes_once_and_recovers_after_commit_loss_and_revocation()
    {
        var fault = new PrLostAcknowledgment();
        await using var h = await Seed(fault);
        var f = await ConfigurePr(h);
        await EnableRevision(h);
        var pr = (await f.Owner.CreateManual(Element(f.Manual),default)).GetProperty("resource").GetProperty("id").GetGuid();
        var source = new IsolatedPrApproval(h.Tenant,pr,h.User,f.Manual.Lines[0]);
        var owner = PrOwner(h,h.Db,f.Participant,approval:source);
        var id = Guid.NewGuid();
        var api = RevisionController(owner,id);
        var first = RevisionValue(await api.Revision(pr,"1",default));
        var context = RevisionValue(await api.ApprovalContext(pr,default));
        var command = SubmitBody(id,context);
        RevisionFailure(await RevisionController(f.Owner,id).Submit(pr,command,default),503,"NOT_CONFIGURED");
        async Task Reject(int status, string code)
        {
            Assert.False(RevisionValue(await api.Validation(pr,default)).GetProperty("canSubmit").GetBoolean());
            RevisionFailure(await api.Submit(pr,command,default),status,code);
            Assert.Equal(0,await PrCount(h,"submissions"));
            Assert.Equal(0,await PrCount(h,"outbox"));
        }
        source.OwnerName = "Main Procurement";
        await Reject(503,"NOT_CONFIGURED");
        source.OwnerName = "MainProcurement";
        source.AllowSourcing = false;
        await Reject(422,"SUPPLY_BASIS_REQUIRED");
        source.AllowSourcing = null;
        await Reject(422,"SUPPLY_POLICY_UNKNOWN");
        source.AllowSourcing = true;
        source.Technical = false;
        await Reject(422,"TECHNICAL_BASIS_UNRESOLVED");
        source.Technical = true;
        source.Reviewer = h.User;
        await Reject(422,"INDEPENDENT_APPROVER_REQUIRED");
        source.Reviewer = Guid.NewGuid();
        source.Until = DateTimeOffset.UtcNow.AddSeconds(-1);
        await Reject(422,"APPROVAL_AUTHORITY_EXPIRED");
        source.Until = DateTimeOffset.UtcNow.AddHours(1);
        var validation = RevisionValue(await api.Validation(pr,default));
        Assert.True(validation.GetProperty("canSubmit").GetBoolean());
        Assert.Contains("SOURCING_REQUIRED",validation.GetRawText());
        fault.Armed = true;
        var unknown = RevisionValue(await api.Submit(pr,command,default),202);
        Assert.Equal("UNKNOWN",unknown.GetProperty("outcome").GetString());
        source.Enabled = false;
        var found = RevisionValue(await api.Original(id,default,pr)).GetProperty("result");
        Assert.Equal("PENDING",found.GetProperty("outcome").GetString());
        var submission = found.GetProperty("submissionId").GetGuid();
        var frozen = await owner.Submission(pr,submission,default);
        var oa = CP6.Core.Services.Oa.ApprovalSubmissionWireV2.Parse(frozen).Value;
        Assert.Equal("MainProcurement",oa.Subject.BusinessOwner);
        Assert.Equal("PURCHASE_REQUEST_APPROVAL",oa.Subject.SubjectKind);
        Assert.Equal("PUR_PR",oa.Subject.BizType);
        Assert.Equal(pr.ToString("D"),oa.Subject.SubjectId);
        Assert.Equal("pur.pr.snapshot/1.0",oa.Snapshot.Schema);
        Assert.Equal(first.GetProperty("canonicalBytesBase64").GetString(),oa.Snapshot.CanonicalBytesBase64);
        Assert.Equal(oa.Subject.ContentDigest,oa.Snapshot.Digest);
        Assert.Equal(id,oa.CommandId);
        Assert.Equal(submission,oa.SubmissionId);
        Assert.Equal("1",oa.RoundId);
        Assert.Equal(frozen,await h.Db.Database.SqlQuery<byte[]>($"""
            SELECT body AS "Value" FROM cp6_main_owner_v1.pr_outbox WHERE tenant_id={h.Tenant} AND event_id={oa.OwnerOutboxId}
            """).SingleAsync());
        Assert.True(RevisionValue(await api.Submit(pr,command,default),202).GetProperty("replayed").GetBoolean());
        Assert.Equal(1,await PrCount(h,"submissions"));
        Assert.Equal(1,await PrCount(h,"outbox"));
        Assert.Equal(0,await PrCount(h,"claims"));
        Assert.Equal("SUBMITTED",RevisionValue(await api.Validation(pr,default)).GetProperty("documentState").GetString());
        var missing = RevisionFailure(await api.Revision(pr,"88",default),404,"NOT_FOUND");
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"UPDATE cp6_main_owner_v1.pr_access SET can_read=false WHERE tenant_id={h.Tenant}");
        foreach (var reply in new[]{await api.Revision(pr,"1",default),await api.Original(id,default,pr),
                     await api.Original(Guid.NewGuid(),default,pr),await api.Validation(pr,default),await api.ApprovalContext(pr,default)})
            Assert.Equal(Raw(missing),Raw(RevisionFailure(reply,404,"NOT_FOUND")));
    }
    [CurrentPermissionPostgresFact]
    public async Task WP07_02b1_two_authorized_editors_cannot_replace_one_revision_or_rebind_a_late_command()
    {
        await using var h = await Seed();
        var f = await ConfigurePr(h);
        await EnableRevision(h);
        var second = Guid.NewGuid();
        h.Db.Sys_Users.Add(new() { Id = second, UserName = "revision-buyer", RoleId = 72 });
        h.Db.Sys_RoleDataScopes.Add(new() { RoleId = 72, ResourceKey = "pur-pr", ScopeType = 5 });
        await h.Db.SaveChangesAsync();
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_main_owner_v1.pr_access SELECT tenant_id,{second},legal,site,policy_id,revision,requester,
                department,business_date,valid_until,can_read,can_draft,can_claim
            FROM cp6_main_owner_v1.pr_access WHERE tenant_id={h.Tenant} AND subject={h.User}
            """);
        var pr = (await f.Owner.CreateManual(Element(f.Manual),default)).GetProperty("resource").GetProperty("id").GetGuid();
        await using var other = server.Context(new TenantContext { CurrentTenantId=h.Tenant });
        var buyer = PrOwner(h with { User=second,Http=new DefaultHttpContext { User=CurrentPermissionContextTests.Principal(second,h.Tenant) } },
            other, f.Participant);
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var first = RevisionController(f.Owner,a);
        var later = RevisionController(buyer,b);
        var initial = RevisionValue(await first.Revision(pr,"1",default));
        var otherPr=(await f.Owner.CreateManual(Element(f.Manual with { CommandId=Guid.NewGuid().ToString("D"),
            ManualSubmissionKey="另一个申请" }),default)).GetProperty("resource").GetProperty("id").GetGuid();
        var otherHead=RevisionValue(await first.Revision(otherPr,"1",default));
        var cross=System.Text.Json.Nodes.JsonNode.Parse(RevisionBody(a,initial).GetRawText())!;
        cross["expectedRowVersion"]=otherHead.GetProperty("rowVersion").GetString();
        RevisionFailure(await first.Revise(pr,Element(cross),default),412,"VERSION_CHANGED");
        var x = RevisionBody(a,initial,remarks:"采购一");
        var y = RevisionBody(b,initial,remarks:"采购二");
        var race = await Task.WhenAll(first.Revise(pr,x,default),later.Revise(pr,y,default));
        RevisionValue(Assert.Single(race.OfType<JsonResult>()),201);
        RevisionFailure(Assert.Single(race.OfType<ObjectResult>()),412,"VERSION_CHANGED");
        var winner = race[0] is JsonResult ? await first.Revise(pr,x,default) : await later.Revise(pr,y,default);
        Assert.True(RevisionValue(winner).GetProperty("replayed").GetBoolean());
        var current=(await f.Owner.ReadDraft(pr,null,default)).GetProperty("revision").GetProperty("value");
        Assert.Equal(race[0] is JsonResult ? h.User : second,current.GetProperty("createdBy").GetGuid());
        Assert.Equal("1",current.GetProperty("predecessorRevision").GetString());
        Assert.Equal(3,await PrCount(h,"revisions"));
        Assert.Equal(1,await PrCount(h,"changes"));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02b1_plan_constraints_and_manual_additions_keep_the_exact_parent_shares()
    {
        await using var h = await Seed();
        var f = await ConfigurePr(h);
        await EnableRevision(h);
        var pr = (await f.Owner.Receive(f.Caller,Element(f.Plan),default)).GetProperty("prId").GetGuid();
        var id = Guid.NewGuid();
        var api = RevisionController(f.Owner,id);
        var v = RevisionValue(await api.Revision(pr,"1",default));
        var prLineId = v.GetProperty("lines")[0].GetProperty("prLineId");
        object Edit(string constraint) => new { kind="EDIT_METADATA",prLineId,requiredDate="2026-12-10",
            requiredDateConstraint=constraint,estimate=f.Plan.Estimate,suggestedSupplierRef=(object?)null };
        object add = new { kind="ADD_MANUAL",line=f.Manual.Lines[0] };
        RevisionFailure(await api.Revise(pr,RevisionBody(id,v,[Edit("REQUESTED"),add]),default),422,"PLAN_HEADER_AUTHORITY_UNRESOLVED");
        var bad = f.Manual.Lines[0] with { Purpose="OTHER" };
        RevisionFailure(await api.Revise(pr,RevisionBody(id,v,[Edit("HARD"),new{kind="ADD_MANUAL",line=bad}]),default),422,"FIELD_INVALID");
        Assert.Equal(1,await PrCount(h,"roots"));
        RevisionValue(await api.Revise(pr,RevisionBody(id,v,[Edit("HARD"),add]),default),201);
        var next = RevisionValue(await api.Revision(pr,"2",default));
        Assert.Equal(2,next.GetProperty("lines").GetArrayLength());
        Assert.True(JsonElement.DeepEquals(v.GetProperty("lines")[0].GetProperty("sourceShares"),
            next.GetProperty("lines")[0].GetProperty("sourceShares")));
        Assert.Equal(2,await PrCount(h,"roots"));
        Assert.Equal(3,await PrCount(h,"shares"));
        Assert.Equal(5,await PrCount(h,"assignments"));
        Assert.Equal(1,f.Participant.Calls);
        var field = new CP6.Entity.DomainModels.Sys.Sys_RoleFieldPerm { RoleId=72,ResourceKey="pur-pr",FieldName="Source",Access=3 };
        h.Db.Sys_RoleFieldPerms.Add(field);
        await h.Db.SaveChangesAsync();
        RevisionFailure(await api.Revision(pr,"2",default),403,"FIELD_READ_FORBIDDEN");
        RevisionFailure(await api.Original(id,default,pr),404,"NOT_FOUND");
    }
    [CurrentPermissionPostgresFact]
    public async Task WP07_02b1_forward_preserves_originals_and_only_direct_business_group_gets_change_rights()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20270108100000_QuoteAcceptanceCorrectionV1");
        await using var h = await SeedForDatabase(database);
        var f = await ConfigurePr(h);
        await EnableRevision(h);
        var pr = (await f.Owner.CreateManual(Element(f.Manual),default)).GetProperty("resource").GetProperty("id").GetGuid();
        var db = h.Db.Database;
        Task<string[]> Originals() => db.SqlQuery<string>($"""
            SELECT encode(sha256(convert_to(rowdata,'UTF8')),'hex') AS "Value" FROM (
                SELECT to_jsonb(x)::text rowdata FROM cp6_main_owner_v1.pr_revisions x WHERE tenant_id={h.Tenant}
                UNION ALL SELECT to_jsonb(x)::text FROM cp6_main_owner_v1.pr_lines x WHERE tenant_id={h.Tenant}
                UNION ALL SELECT to_jsonb(x)::text FROM cp6_main_owner_v1.pr_slots x WHERE tenant_id={h.Tenant}
                UNION ALL SELECT to_jsonb(x)::text FROM cp6_main_owner_v1.pr_roots x WHERE tenant_id={h.Tenant}
                UNION ALL SELECT to_jsonb(x)::text FROM cp6_main_owner_v1.pr_shares x WHERE tenant_id={h.Tenant}
                UNION ALL SELECT to_jsonb(x)::text FROM cp6_main_owner_v1.pr_assignments x WHERE tenant_id={h.Tenant}
                UNION ALL SELECT to_jsonb(x)::text FROM cp6_main_owner_v1.operations x WHERE tenant_id={h.Tenant}
            ) s ORDER BY 1
            """).ToArrayAsync();
        var before = await Originals();
        var group = "pr_chg_" + Guid.NewGuid().ToString("N");
        var member = "pr_login_" + Guid.NewGuid().ToString("N");
        var version = "pr_version_" + Guid.NewGuid().ToString("N");
        string[] names = ["Sys_User","Sys_Role","Sys_Dept","Sys_UserRole","Sys_RoleMenu","Sys_Menu","Sys_MenuAction",
            "Sys_RoleAction","Sys_RoleDataScope","Sys_RoleFieldPerm","Sys_Tenant"];
        var tables = h.Db.Model.GetEntityTypes().Where(e => names.Contains(e.ClrType.Name))
            .Select(e => "public.\"" + e.GetTableName() + "\"").ToArray();
        await using var roles = db.GetDbConnection().CreateCommand();
        roles.CommandText = $"""
            CREATE ROLE {group} NOLOGIN;
            CREATE ROLE {member} LOGIN INHERIT;
            CREATE ROLE {version} NOLOGIN;
            GRANT {group} TO {member};
            GRANT USAGE ON SCHEMA public,cp6_main_owner_v1,cp6_authentication_v1,cp6_platform_admin_guard_v1 TO {group};
            GRANT SELECT ON {string.Join(",",tables)},cp6_authentication_v1.identity_admission_revisions,
                cp6_platform_admin_guard_v1.root,cp6_main_owner_v1.pr_installations,cp6_main_owner_v1.pr_claims TO {group};
            GRANT UPDATE(revision) ON cp6_platform_admin_guard_v1.root TO {group};
            GRANT EXECUTE ON FUNCTION cp6_authentication_v1.acquire(),cp6_platform_admin_guard_v1.acquire(),
                cp6_main_owner_v1.pr_access_for(uuid,uuid),cp6_main_owner_v1.pr_options_for(uuid,uuid,text),
                cp6_main_owner_v1.pr_registry_for(uuid,jsonb) TO {group};
            GRANT SELECT,INSERT ON cp6_main_owner_v1.operations,cp6_main_owner_v1.pr_heads,cp6_main_owner_v1.pr_revisions,
                cp6_main_owner_v1.pr_slots,cp6_main_owner_v1.pr_lines,cp6_main_owner_v1.pr_roots,cp6_main_owner_v1.pr_shares,
                cp6_main_owner_v1.pr_assignments,cp6_main_owner_v1.pr_outbox TO {group};
            GRANT SELECT ON cp6_main_owner_v1.pr_revisions TO {version};
            """;
        await roles.ExecuteNonQueryAsync();
        await h.Db.GetService<IMigrator>().MigrateAsync();
        Assert.Equal(before,await Originals());
        Assert.Equal(0,await db.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM pg_class c JOIN pg_namespace n ON c.relnamespace=n.oid,
                LATERAL aclexplode(c.relacl) a
            WHERE n.nspname='cp6_main_owner_v1' AND c.relname IN ('pr_changes','pr_submissions','pr_decision_streams','pr_decision_inbox',
                'pr_approval_quarantine','pr_application_receipts','pr_withdrawals')
                AND (a.grantee=0 OR a.grantee IN (SELECT oid FROM pg_roles WHERE rolname IN ({version},{member})))
            """).SingleAsync());
        var id = Guid.NewGuid();
        var source = new IsolatedPrApproval(h.Tenant,pr,h.User,f.Manual.Lines[0]);
        var workflow=new DecisionRegistry(source,h.Tenant,pr,h.User);
        var owner=PrOwner(h,h.Db,f.Participant,approval:workflow);
        var api=RevisionController(owner,id);
        workflow.Trusted=api.HttpContext;
        roles.CommandText = $"SET ROLE {member}";
        await roles.ExecuteNonQueryAsync();
        try
        {
            var first = RevisionValue(await api.Revision(pr,"1",default));
            RevisionValue(await api.Validation(pr,default));
            RevisionValue(await api.Revise(pr,RevisionBody(id,first),default),201);
            var context = RevisionValue(await api.ApprovalContext(pr,default));
            var submit = Guid.NewGuid();
            api.Request.Headers["Idempotency-Key"] = submit.ToString("D");
            var accepted=RevisionValue(await api.Submit(pr,SubmitBody(submit,context),default),202);
            RevisionValue(await api.Original(submit,default,pr));
            var sent=CP6.Core.Services.Oa.ApprovalSubmissionWireV2.Parse(await owner.Submission(pr,
                accepted.GetProperty("submissionId").GetGuid(),default)).Value;
            var example=new DecisionCase(f,pr,owner,source,workflow,sent,api);
            var raw=example.Issue();
            RevisionValue(await example.Receive(raw));
            source.Technical=false;
            var blocked=await example.Apply(raw);
            Assert.Equal("BLOCKED",blocked.GetProperty("application").GetString());
            var voidId=Guid.NewGuid();
            RevisionValue(await VoidRound(api,pr,VoidBody(voidId,blocked),example.Tag),201);
            RevisionValue(await api.Original(voidId,default,pr));
            Assert.Equal("STALE",(await example.Apply(raw)).GetProperty("application").GetString());
            source.Technical=true;
            var second=RevisionValue(await api.Revision(pr,"2",default));
            await ReviseFrom(owner,pr,second,"重新核对技术依据");
            var again=Guid.NewGuid();
            api.Request.Headers["Idempotency-Key"]=again.ToString("D");
            var resubmitted=RevisionValue(await api.Submit(pr,SubmitBody(again,RevisionValue(
                await api.ApprovalContext(pr,default))),default),202);
            var replacement=CP6.Core.Services.Oa.ApprovalSubmissionWireV2.Parse(await owner.Submission(pr,
                resubmitted.GetProperty("submissionId").GetGuid(),default)).Value;
            Assert.Equal(sent.SubmissionId,replacement.ReplacesSubmissionId);
            example=example with { Sent=replacement };
            // 模拟来源默认固定实例。下一轮须由新的 OA 实例签发，不能复用已作废轮的实例。
            var issued=CP6.Core.Services.Oa.ApprovalDecisionWireV2.Parse(example.Issue()).Value;
            raw=workflow.Sign(issued with { InstanceId=Guid.NewGuid() });
            RevisionValue(await example.Receive(raw));
            Assert.Equal("APPLIED",(await example.Apply(raw)).GetProperty("application").GetString());
            Assert.Equal("APPLIED",(await example.View()).GetProperty("application").GetString());
            roles.CommandText = $"RESET ROLE; REVOKE {group} FROM {member}; SET ROLE {member}";
            await roles.ExecuteNonQueryAsync();
            RevisionFailure(await api.Revision(pr,"1",default),404,"NOT_FOUND");
            RevisionFailure(await api.ApprovalView(pr,default),404,"NOT_FOUND");
            RevisionFailure(await api.Original(submit,default,pr),404,"NOT_FOUND");
        }
        finally { await db.ExecuteSqlRawAsync("RESET ROLE"); }
    }
    [CurrentPermissionPostgresFact]
    public async Task WP07_02b1_original_submission_round_stays_bound_after_simulated_rejection_and_new_revision()
    {
        await using var h=await Seed();
        var f=await ConfigurePr(h);
        await EnableRevision(h);
        var pr=(await f.Owner.CreateManual(Element(f.Manual),default)).GetProperty("resource").GetProperty("id").GetGuid();
        var source=new IsolatedPrApproval(h.Tenant,pr,h.User,f.Manual.Lines[0]);
        var owner=PrOwner(h,h.Db,f.Participant,approval:source);
        async Task<Guid> Send()
        {
            var id=Guid.NewGuid();
            var api=RevisionController(owner,id);
            var context=RevisionValue(await api.ApprovalContext(pr,default));
            var result=RevisionValue(await api.Submit(pr,SubmitBody(id,context),default),202);
            return result.GetProperty("submissionId").GetGuid();
        }
        var first=await Send();
        var original=await owner.Submission(pr,first,default);
        var old=new PurchaseRequestService(h.Db,null!,null!,null!);
        var number=RevisionValue(await RevisionController(owner).Revision(pr,"1",default)).GetProperty("prNo").GetString()!;
        Assert.Equal("UNVERIFIED_LEGACY",(await Assert.ThrowsAsync<InvalidOperationException>(
            ()=>old.ApproveFromApprovalAsync(number,Guid.NewGuid(),"旧流程"))).Message);
        Assert.Equal("UNVERIFIED_LEGACY",(await Assert.ThrowsAsync<InvalidOperationException>(
            ()=>old.RejectFromApprovalAsync(pr.ToString("D"),Guid.NewGuid(),"旧流程"))).Message);
        // 乙二尚未接入，只在隔离库构造被驳回后的起点。
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_heads SET document_state='REJECTED',approval='REJECTED',control_version=control_version+1
            WHERE tenant_id={h.Tenant} AND pr_id={pr}
            """);
        var change=Guid.NewGuid();
        var editor=RevisionController(owner,change);
        var v=RevisionValue(await editor.Revision(pr,"1",default));
        RevisionValue(await editor.Revise(pr,RevisionBody(change,v),default),201);
        var next=await Send();
        var command=CP6.Core.Services.Oa.ApprovalSubmissionWireV2.Parse(await owner.Submission(pr,next,default)).Value;
        Assert.Equal(first,command.ReplacesSubmissionId);
        Assert.Equal("2",command.RoundId);
        Assert.Equal("2",command.Subject.BusinessRevision);
        Assert.Equal("2",Assert.Single(command.Snapshot.ImmutableEvidenceRefs).Version);
        Assert.NotEqual(CP6.Core.Services.Oa.ApprovalSubmissionWireV2.Parse(original).Value.Snapshot.Digest,command.Snapshot.Digest);
        Assert.Equal(original,await owner.Submission(pr,first,default));
        Assert.Equal(2,await PrCount(h,"submissions"));
    }
    [CurrentPermissionPostgresFact]
    public async Task WP07_02b1_follow_returned_lookup_after_rollback_lost_reply_and_staged_original()
    {
        var fault=new PrLostAcknowledgment();
        await using var h=await Seed(fault);
        var f=await ConfigurePr(h);
        await EnableRevision(h);
        var pr=(await f.Owner.CreateManual(Element(f.Manual),default)).GetProperty("resource").GetProperty("id").GetGuid();
        var source=new IsolatedPrApproval(h.Tenant,pr,h.User,f.Manual.Lines[0]);
        var owner=PrOwner(h,h.Db,f.Participant,approval:source);
        var id=Guid.NewGuid();
        var api=RevisionController(owner,id);
        var context=RevisionValue(await api.ApprovalContext(pr,default));
        var cmd=SubmitBody(id,context);
        var check=RevisionValue(await api.Check(pr,id,cmd,default));
        Assert.Equal("NOT_OBSERVED",check.GetProperty("outcome").GetString());
        Assert.False(check.GetProperty("provesNoEffect").GetBoolean());
        var before=RevisionValue(await api.Revision(pr,"1",default));
        var validation=RevisionValue(await api.Validation(pr,default));
        source.RevokeAtFinalCheck=true;
        RevisionFailure(await api.Submit(pr,cmd,default),409,"APPROVAL_AUTHORITY_CHANGED");
        Assert.Equal(0,await PrCount(h,"changes"));
        Assert.Equal(0,await PrCount(h,"submissions"));
        Assert.Equal(0,await PrCount(h,"outbox"));
        Assert.Equal("DRAFT",RevisionValue(await api.Validation(pr,default)).GetProperty("documentState").GetString());
        source.Enabled=true;
        source.RevokeAtFinalCheck=false;
        await using (var tx=await h.Db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable))
        {
            await tx.CreateSavepointAsync("observe");
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_main_owner_v1.pr_changes VALUES({h.Tenant},{id},{h.User},{pr},1,'SUBMIT',{Raw(cmd)},clock_timestamp())
                """);
            async Task RefuseAmbient()
            {
                RevisionFailure(await api.Original(id,default,pr),503,"OWNER_PARTICIPANT_UNPROVEN");
            }
            await RefuseAmbient();
            await tx.RollbackToSavepointAsync("observe");
            await RefuseAmbient();
            await tx.ReleaseSavepointAsync("observe");
            await RefuseAmbient();
            await tx.RollbackAsync();
        }
        Assert.Equal(0,await PrCount(h,"changes"));
        fault.Armed=true;
        var unknown=RevisionValue(await api.Submit(pr,cmd,default),202);
        var result=RevisionValue(await api.Original(id,default,pr)).GetProperty("result");
        // 仅输出隔离建样的合同值，用于组件逐字段回放，不含环境配置或用户资料。
        output.WriteLine("PR_B1_FIXTURE "+Text(new { before,validation,context,result }));
        var link=unknown.GetProperty("queryRef").GetString();
        Assert.Equal(result.GetProperty("queryRef").GetString(),link);
        var url=new Uri("https://example.invalid"+link);
        var requestId=Guid.Parse(url.Segments[^1]);
        var target=Guid.Parse(Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(url.Query)["prId"].ToString());
        Assert.True(JsonElement.DeepEquals(result,RevisionValue(await api.Original(requestId,default,target)).GetProperty("result")));
        Assert.True(JsonElement.DeepEquals(result,RevisionValue(await api.Check(pr,id,cmd,default))));
        var frozen=await owner.Submission(pr,result.GetProperty("submissionId").GetGuid(),default);
        var oa=CP6.Core.Services.Oa.ApprovalSubmissionWireV2.Parse(frozen).Value;
        Assert.Equal(id,oa.CommandId);
        Assert.Equal(pr.ToString("D"),oa.Subject.SubjectId);
    }
    private sealed class InterruptedPrReceiver(byte[] expected) : HttpMessageHandler
    {
        internal int Calls { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Post,request.Method);
            Assert.Equal("/internal/oa/app/v2/submissions",request.RequestUri!.AbsolutePath);
            Assert.Equal(expected,await request.Content!.ReadAsByteArrayAsync(ct));
            Calls++;
            throw new HttpRequestException("隔离收件端已中断，未确认送达");
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02b1_committed_outbox_interruption_reuses_fixed_OA_route_and_exact_round()
    {
        await using var h=await Seed();
        var f=await ConfigurePr(h);
        await EnableRevision(h);
        var pr=(await f.Owner.CreateManual(Element(f.Manual),default)).GetProperty("resource").GetProperty("id").GetGuid();
        var source=new IsolatedPrApproval(h.Tenant,pr,h.User,f.Manual.Lines[0]);
        var owner=PrOwner(h,h.Db,f.Participant,approval:source);
        var id=Guid.NewGuid();
        var api=RevisionController(owner,id);
        var cmd=SubmitBody(id,RevisionValue(await api.ApprovalContext(pr,default)));
        var accepted=RevisionValue(await api.Submit(pr,cmd,default),202);
        var submission=accepted.GetProperty("submissionId").GetGuid();
        await using var other=server.Context(new TenantContext { CurrentTenantId=h.Tenant });
        var reader=PrOwner(h,other,f.Participant);
        var original=await reader.Submission(pr,submission,default);
        var wire=CP6.Core.Services.Oa.ApprovalSubmissionWireV2.Parse(original).Value;
        Assert.Equal(id,wire.CommandId);
        var provider=typeof(CP6.WebApi.Controllers.Internal.ApprovalIntakeControllerV2);
        var route=Assert.Single(provider.GetCustomAttributes(typeof(RouteAttribute),false).Cast<RouteAttribute>()).Template;
        var endpoint=Assert.Single(provider.GetMethod("Submit")!.GetCustomAttributes(typeof(HttpPostAttribute),false).Cast<HttpPostAttribute>()).Template;
        Assert.Equal("/internal/oa/app/v2/submissions",route+"/"+endpoint);
        using var receiver=new InterruptedPrReceiver(original);
        // 模拟处理器没有网络传输能力，路由只来自已交付的 OA 控制器。
        using var transport=new HttpClient(receiver) { BaseAddress=new Uri("https://example.invalid") };
        for (var delivery=0;delivery<2;delivery++)
        {
            var bytes=await other.Database.SqlQuery<byte[]>($"""
                SELECT body AS "Value" FROM cp6_main_owner_v1.pr_outbox
                WHERE tenant_id={h.Tenant} AND event_id={wire.OwnerOutboxId} AND pr_id={pr}
                """).SingleAsync();
            using var payload=new ByteArrayContent(bytes);
            await Assert.ThrowsAsync<HttpRequestException>(()=>transport.PostAsync(route+"/"+endpoint,payload));
            var found=RevisionValue(await RevisionController(reader).Original(id,default,pr)).GetProperty("result");
            Assert.Equal(submission,found.GetProperty("submissionId").GetGuid());
            Assert.Equal("1",found.GetProperty("round").GetString());
            Assert.Equal("PENDING",found.GetProperty("outcome").GetString());
        }
        Assert.Equal(2,receiver.Calls);
        Assert.Equal(1,await PrCount(h,"submissions"));
        Assert.Equal(1,await PrCount(h,"outbox"));
        Assert.Equal(0,await PrCount(h,"claims"));
        var late=Guid.NewGuid();
        RevisionFailure(await RevisionController(owner,late).Submit(pr,
            SubmitBody(late,RevisionValue(await api.ApprovalContext(pr,default))),default),409,"DOCUMENT_NOT_DRAFT");
        Assert.Equal(1,await PrCount(h,"changes"));
    }
}
