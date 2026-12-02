using System.Data;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Sys;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Pur.PrIntakeWire;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static string NativeFixture([CallerFilePath] string source = "") =>
        Path.Combine(Path.GetDirectoryName(source)!,"Fixtures","PrCp22Native.json");

    [CurrentPermissionPostgresFact]
    public async Task WP07_01_CP22_archived_native_request_namespace_portion_and_original_lineage_digest_round_trip()
    {
        using var fixture = JsonDocument.Parse(await File.ReadAllBytesAsync(NativeFixture()));
        var native = fixture.RootElement;
        var cut = native.GetProperty("registry");
        var tenant = cut.GetProperty("tenantId").GetGuid();
        var environment = cut.GetProperty("environmentId").GetString()!;
        var db = server.Context(new TenantContext {CurrentTenantId=tenant});
        var user = new Sys_User { UserName="SIMULATED-CP22",Password="SIMULATED",RoleId=72 };
        db.Sys_Tenants.Add(new() {Id=tenant,TenantCode="SIMULATED-CP22",TenantName="隔离计划"});
        db.Sys_Roles.Add(new() {RoleId=72,RoleName="计划接收"});
        db.Sys_Users.Add(user);
        await db.SaveChangesAsync();
        var catalog = new AuthorizationCatalogStoreV1(); catalog.Seal();
        await using var h = new Harness(db,tenant,user.Id,"SIMULATED",new DefaultHttpContext(),catalog,new Workflow());
        var f = await ConfigurePr(h,environment:environment);
        var body = JsonDocument.Parse(native.GetProperty("requestCanonical").GetString()!).RootElement;
        f.Participant.Original = PlanRequest(body);
        f.Participant.Portion = Encoding.UTF8.GetBytes(native.GetProperty("sourcePortion").GetString()!);
        f.Participant.ArchivedDigest = native.GetProperty("sourceLineageDigest").Clone();
        var plan=f.Participant.Original;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_access SET legal={plan.LegalEntityKey},site={plan.SiteKey} WHERE tenant_id={tenant};
            INSERT INTO cp6_main_owner_v1.pr_source_registry VALUES({tenant},CAST({Text(plan.SourceAllocationRef)} AS jsonb),
              {plan.LegalEntityKey},{plan.SiteKey},{cut.GetRawText()},{native.GetProperty("namespace").GetRawText()},clock_timestamp()+interval '1 hour')
            """);
        var result = await f.Owner.Receive(f.Caller,body,default);
        Assert.Equal(native.GetProperty("requestDigest").GetString(),result.GetProperty("requestDigest").GetProperty("value").GetString());
        var state = await f.Owner.ReadDraft(result.GetProperty("prId").GetGuid(),f.Caller,default);
        foreach (var share in state.GetProperty("shares").EnumerateArray())
        {
            Assert.Equal(f.Participant.Portion,share.GetProperty("sourcePortion").GetBytesFromBase64());
            Assert.Equal(native.GetProperty("sourceLineageDigest").GetString(),share.GetProperty("sourceDigest").GetString());
        }
        var saved = state.GetProperty("content").GetProperty("lines")[0];
        Assert.Equal("HARD",saved.GetProperty("requiredDateConstraint").GetString());
        Assert.Equal("NO_ACCEPTED_ESTIMATE",saved.GetProperty("estimate").GetProperty("reasonCode").GetString());
        Assert.Equal(2,saved.GetProperty("sourceShares").GetArrayLength());
        Assert.Equal(2,result.GetProperty("lineMappings").GetArrayLength());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_01_header_authority_preserves_requested_and_hard_dates_and_identifies_mismatched_fields()
    {
        await using var h=await Seed();
        var f=await ConfigurePr(h);
        var first=await f.Owner.Receive(f.Caller,Element(f.Plan),default);
        var next=f.Plan with { ConvertRequestId=Guid.NewGuid().ToString("D"),SourceAllocationRootKey="root-B",
            SourceAllocationRef=f.Plan.SourceAllocationRef with { Id="allocation-B" },RequiredDateConstraint="REQUESTED",
            PlanHeaderAuthorityRef=f.Plan.PlanHeaderAuthorityRef with { Version="f3" },DepartmentRef=new("Main IAM","计划采购部","v2") };
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_main_owner_v1.pr_source_registry
            SELECT tenant_id,CAST({Text(next.SourceAllocationRef)} AS jsonb),legal,site,
              jsonb_set(registry_body::jsonb,ARRAY['sourceAllocationRef'],CAST({Text(next.SourceAllocationRef)} AS jsonb))::text,namespace_body,valid_until
            FROM cp6_main_owner_v1.pr_source_registry WHERE tenant_id={h.Tenant} AND allocation=CAST({Text(f.Plan.SourceAllocationRef)} AS jsonb)
            """);
        f.Participant.Original=next;
        var invalid=next with { TechnicalBasis=next.TechnicalBasis with {ItemKey="错料",SiteKey="错站",Purpose="错用途"} };
        var error=await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>f.Owner.Receive(f.Caller,Element(invalid),default));
        Assert.Equal("FIELD_INVALID",error.Message);
        Assert.Equal(6,Assert.IsType<PrFieldConflicts>(error.InnerException).Paths.Length);
        Assert.Equal(1,await PrCount(h,"heads"));
        var second=await f.Owner.Receive(f.Caller,Element(next),default);
        foreach (var (receipt,expected) in new[]{(first,f.Plan),(second,next)})
        {
            var doc=(await f.Owner.ReadDraft(receipt.GetProperty("prId").GetGuid(),f.Caller,default)).GetProperty("content");
            var line=doc.GetProperty("lines")[0];
            Assert.Equal(expected.RequiredDateConstraint,line.GetProperty("requiredDateConstraint").GetString());
            Assert.Equal(expected.RequiredDate,line.GetProperty("requiredDate").GetString());
            Assert.Equal(expected.RequestDate,doc.GetProperty("requestDate").GetString());
            Assert.True(JsonElement.DeepEquals(Element(expected.DepartmentRef),doc.GetProperty("departmentRef")));
            Assert.True(JsonElement.DeepEquals(Element(expected.TechnicalBasis),line.GetProperty("technicalBasis")));
            Assert.True(JsonElement.DeepEquals(expected.Estimate,line.GetProperty("estimate")));
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_01_cross_tenant_originals_stay_private_and_expired_or_redacted_manual_authority_cannot_write()
    {
        await using var first=await Seed();
        await using var second=await Seed();
        var f=await ConfigurePr(first);
        var other=await ConfigurePr(second);
        var saved=await f.Owner.CreateManual(Element(f.Manual),default);
        var pr=saved.GetProperty("resource").GetProperty("id").GetGuid();
        var key=Guid.Parse(f.Manual.CommandId);
        Assert.Equal("NOT_OBSERVED",(await other.Owner.ByCommand(key,null,default)).GetProperty("outcome").GetString());
        Assert.Equal(404,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>other.Owner.ReadDraft(pr,null,default))).Status);
        await first.Db.Database.ExecuteSqlInterpolatedAsync($"UPDATE cp6_main_owner_v1.pr_manual_options SET disclose_value=false WHERE tenant_id={first.Tenant}");
        var page=await f.Owner.Lookup(new("ITEM",UseLegal,"BPA",null,null,null,null,20),default);
        Assert.Equal("REDACTED",page.GetProperty("items")[0].GetProperty("fieldProjection").GetProperty("kind").GetString());
        Assert.DoesNotContain("轴承",page.GetRawText());
        var next=Element(f.Manual with { CommandId=Guid.NewGuid().ToString(),ManualSubmissionKey="补充" });
        Assert.Equal("MANUAL_SOURCE_AUTHORITY_UNRESOLVED",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>f.Owner.CreateManual(next,default))).Message);
        await first.Db.Database.ExecuteSqlInterpolatedAsync($"UPDATE cp6_main_owner_v1.pr_access SET valid_until=clock_timestamp()-interval '1 minute' WHERE tenant_id={first.Tenant}");
        Assert.Equal(403,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>f.Owner.CreateManual(next,default))).Status);
        Assert.Equal(404,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>f.Owner.ByCommand(key,null,default))).Status);
        Assert.Equal(1,await PrCount(first,"heads"));
        Assert.Equal(0,await PrCount(second,"heads"));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_01_parallel_identical_manual_and_plan_requests_return_a_single_committed_slot_each()
    {
        await using var h=await Seed();
        var f=await ConfigurePr(h);
        await using var other=server.Context(new TenantContext {CurrentTenantId=h.Tenant});
        await other.Database.OpenConnectionAsync();
        await other.Database.ExecuteSqlRawAsync("CREATE TEMP TABLE plan_use(command_id uuid PRIMARY KEY)");
        var second=PrOwner(h,other,new PlanSource {Original=f.Plan});
        foreach (var plan in new[]{false,true})
        {
            Task<JsonElement> Create(PurchaseRequestSourceOwner o) => plan ? o.Receive(f.Caller,Element(f.Plan),default) : o.CreateManual(Element(f.Manual),default);
            var outcomes=await Task.WhenAll(Create(f.Owner),Create(second));
            Assert.Single(outcomes.Where(x=>!x.GetProperty("replayed").GetBoolean()));
            Guid IdOf(JsonElement x)=>plan ? x.GetProperty("prId").GetGuid() : x.GetProperty("resource").GetProperty("id").GetGuid();
            Assert.Equal(IdOf(outcomes[0]),IdOf(outcomes[1]));
        }
        Assert.Equal(2,await PrCount(h,"heads"));
        Assert.Equal(2,await PrCount(h,"slots"));
        Assert.Equal(1,await PrCount(h,"outbox"));
    }
}
