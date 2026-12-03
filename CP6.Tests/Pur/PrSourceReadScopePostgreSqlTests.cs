using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.Core.Services.Pur;
using CP6.Entity.DomainModels.Sys;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Pur.PrIntakeWire;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private sealed class PrObservationClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_01_plan_original_queries_require_current_site_and_department_for_both_keys()
    {
        await using var h = await Seed();
        var f = await ConfigurePr(h, clock: new PrObservationClock(DateTimeOffset.UtcNow));
        await using var machine = new PrMachineHttp(f);
        var bearer = machine.Bearer(h.Tenant.ToString("D"), f.Caller.Token.ToString("D"));
        var department = Department("采购一部");
        var otherDepartment = Department("采购二部");
        h.Db.Sys_Depts.AddRange(department, otherDepartment);
        await h.Db.SaveChangesAsync();
        await h.Db.Sys_Users.Where(u => u.Id == h.User).ExecuteUpdateAsync(s => s.SetProperty(u => u.DeptId, department.Id));
        var deptRef = new PrNativeRef("Main IAM", department.Id.ToString("D"), "1");
        var otherDeptRef = new PrNativeRef("Main IAM", otherDepartment.Id.ToString("D"), "1");
        var plan = f.Plan with { DepartmentRef = deptRef };
        f.Participant.Original = plan;
        const string otherSite = "SIMULATED-SECOND";
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_access SET department=CAST({Text(deptRef)} AS jsonb) WHERE tenant_id={h.Tenant};
            INSERT INTO cp6_main_owner_v1.pr_access
            SELECT tenant_id,subject,legal,{otherSite},policy_id,revision,requester,CAST({Text(otherDeptRef)} AS jsonb),
                   business_date,valid_until,can_read,can_draft,can_claim
            FROM cp6_main_owner_v1.pr_access WHERE tenant_id={h.Tenant} AND subject={h.User} AND site={plan.SiteKey}
            """);
        var storedId = Guid.Parse(plan.ConvertRequestId);
        var absentId = Guid.NewGuid();
        var storedAllocation = new PrAllocationQuery(plan.SourceAllocationRef, plan.SourceAllocationRootKey, plan.AllocationGeneration);
        var absentAllocation = storedAllocation with { AllocationGeneration = "8" };
        var unregistered = storedAllocation with { SourceAllocationRef = plan.SourceAllocationRef with { Id = "SIMULATED-NEW" } };

        async Task<IActionResult[]> ReadBoth(string? legal = null, string? site = null) =>
        [
            await machine.Call(c => c.PlanOriginal(storedId, default, legal, site), bearer),
            await machine.Call(c => c.PlanOriginal(absentId, default, legal, site), bearer),
            await machine.Call(c => c.Allocation(Element(storedAllocation), default, legal, site), bearer),
            await machine.Call(c => c.Allocation(Element(absentAllocation), default, legal, site), bearer),
            await machine.Call(c => c.Allocation(Element(unregistered), default, legal, site), bearer)
        ];

        async Task SetSiteRead(bool enabled)
        {
            Assert.Equal(1, await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE cp6_main_owner_v1.pr_access SET can_read={enabled}
                WHERE tenant_id={h.Tenant} AND subject={h.User} AND legal={plan.LegalEntityKey} AND site={plan.SiteKey}
                """));
        }

        byte[][] Observations(IActionResult[] responses) =>
        [
            PrObservationBytes(responses[0], storedId), PrObservationBytes(responses[1], absentId),
            PrObservationBytes(responses[2]), PrObservationBytes(responses[3]), PrObservationBytes(responses[4])
        ];

        // A 尚无原件且已撤权，B 仍可读。保留每一个键的完整响应字节，含固定时钟产生的 observedAt。
        await SetSiteRead(false);
        var baseline = Observations(await ReadBoth());
        await SetSiteRead(true);
        var created = await f.Owner.Receive(f.Caller, Element(plan), default);
        var receipt = await f.Owner.ByCommand(storedId, f.Caller, default);
        Assert.Equal(created.GetProperty("prId").GetGuid(), receipt.GetProperty("prId").GetGuid());
        var before = await PrOriginalBusinessVersions(h);

        void RequireSameObservations(IActionResult[] responses)
        {
            var current = Observations(responses);
            for (var i = 0; i < current.Length; i++)
                Assert.Equal(baseline[i], current[i]);
        }

        async Task RequireHiddenOriginal(bool canReadExplicitScope = false)
        {
            RequireSameObservations(await ReadBoth());
            var responses = await ReadBoth(plan.LegalEntityKey, plan.SiteKey);
            if (canReadExplicitScope)
            {
                RequireSameObservations(responses);
                return;
            }
            byte[]? expected = null;
            foreach (var response in responses)
            {
                var bytes = PrRecoveryErrorBytes(response, 404, "NOT_FOUND");
                expected ??= bytes;
                Assert.Equal(expected, bytes);
            }
        }

        async Task RequireReadable()
        {
            foreach (var group in new[] { await ReadBoth(), await ReadBoth(plan.LegalEntityKey, plan.SiteKey) })
            {
                foreach (var response in new[] { group[0], group[2] })
                {
                    var ok = Assert.IsType<JsonResult>(response);
                    Assert.Equal(200, ok.StatusCode);
                    Assert.True(JsonElement.DeepEquals(receipt, Assert.IsType<JsonElement>(ok.Value)));
                }
                Assert.Equal(baseline[1], PrObservationBytes(group[1], absentId));
                Assert.Equal(baseline[3], PrObservationBytes(group[3]));
                Assert.Equal(baseline[4], PrObservationBytes(group[4]));
            }
        }

        await RequireReadable();
        await SetSiteRead(false);
        await RequireHiddenOriginal();
        RequireSameObservations(await ReadBoth(plan.LegalEntityKey, otherSite));
        var replay = Assert.IsType<ObjectResult>(await machine.Call(c => c.Receive(Element(plan), default), bearer));
        Assert.Equal(404, replay.StatusCode);
        Assert.Equal("NOT_FOUND", Element(replay.Value).GetProperty("code").GetString());
        var afterReplay = await PrOriginalBusinessVersions(h);
        Assert.Equal(before, afterReplay);
        Assert.Equal(1, await PrCount(h, "heads"));
        Assert.Equal(1, f.Participant.Calls);
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_access SET can_read=true, valid_until=clock_timestamp()-interval '1 minute'
            WHERE tenant_id={h.Tenant} AND site={plan.SiteKey}
            """);
        await RequireHiddenOriginal();
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_access SET valid_until=clock_timestamp()+interval '1 hour'
            WHERE tenant_id={h.Tenant} AND site={plan.SiteKey}
            """);
        await RequireReadable();

        h.Db.Sys_RoleDataScopes.Add(new() { RoleId=72, ResourceKey="pur-pr", ScopeType=2, CustomDeptIds=department.Id.ToString("D") });
        await h.Db.SaveChangesAsync();
        await h.Db.Sys_Users.Where(u => u.Id == h.User).ExecuteUpdateAsync(s => s.SetProperty(u => u.DeptId, otherDepartment.Id));
        await RequireHiddenOriginal();
        // 显式基地的授权已转到可读部门，原件的旧部门仍不可读。
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_access SET department=CAST({Text(otherDeptRef)} AS jsonb)
            WHERE tenant_id={h.Tenant} AND site={plan.SiteKey}
            """);
        await RequireHiddenOriginal(canReadExplicitScope: true);
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_access SET department=CAST({Text(deptRef)} AS jsonb)
            WHERE tenant_id={h.Tenant} AND site={plan.SiteKey}
            """);
        await h.Db.Sys_Users.Where(u => u.Id == h.User).ExecuteUpdateAsync(s => s.SetProperty(u => u.DeptId, department.Id));
        foreach (var scope in new[] { 2, 3, 4, 5 })
        {
            await h.Db.Sys_RoleDataScopes.Where(s => s.ResourceKey == "pur-pr").ExecuteUpdateAsync(s => s.SetProperty(d => d.ScopeType, scope));
            await RequireReadable();
        }
        Assert.Equal(before, await PrOriginalBusinessVersions(h));
        Assert.Equal(1, f.Participant.Calls);

        static Sys_Dept Department(string name)
        {
            var id = Guid.NewGuid();
            return new() { Id=id, DeptCode=id.ToString("N"), DeptName=name, Path=$"/{id:D}/", Enable=true };
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_01_plan_recovery_requires_credentials_action_and_fields_even_without_readable_sites()
    {
        await using var h = await Seed();
        var f = await ConfigurePr(h);
        await using var machine = new PrMachineHttp(f);
        var bearer = machine.Bearer(h.Tenant.ToString("D"), f.Caller.Token.ToString("D"));
        await f.Owner.Receive(f.Caller, Element(f.Plan), default);
        var hit = Guid.Parse(f.Plan.ConvertRequestId);
        var miss = Guid.NewGuid();
        var natural = new PrAllocationQuery(f.Plan.SourceAllocationRef, f.Plan.SourceAllocationRootKey, f.Plan.AllocationGeneration);
        var before = await PrOriginalBusinessVersions(h);
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_access SET can_read=false WHERE tenant_id={h.Tenant} AND subject={h.User}
            """);

        async Task<IActionResult[]> Read(string? credential, string? legal = null, string? site = null) =>
        [
            await machine.Call(c => c.PlanOriginal(hit, default, legal, site), credential),
            await machine.Call(c => c.PlanOriginal(miss, default, legal, site), credential),
            await machine.Call(c => c.Allocation(Element(natural), default, legal, site), credential),
            await machine.Call(c => c.Allocation(Element(natural with { AllocationGeneration = "8" }), default, legal, site), credential)
        ];

        async Task RequireRejection(string? credential, int status, string code)
        {
            var responses = (await Read(credential)).Concat(await Read(credential, f.Plan.LegalEntityKey, f.Plan.SiteKey));
            byte[]? expected = null;
            foreach (var response in responses)
            {
                var bytes = PrRecoveryErrorBytes(response, status, code);
                expected ??= bytes;
                Assert.Equal(expected, bytes);
            }
        }

        await RequireRejection(bearer, 404, "NOT_FOUND");
        await RequireRejection(null, 401, "AUTHENTICATION_REQUIRED");

        var hidden = new Sys_RoleFieldPerm { RoleId = 72, ResourceKey = "pur-pr", FieldName = "Result", Access = 3 };
        h.Db.Sys_RoleFieldPerms.Add(hidden);
        await h.Db.SaveChangesAsync();
        await RequireRejection(bearer, 403, "FIELD_READ_FORBIDDEN");
        h.Db.Sys_RoleFieldPerms.Remove(hidden);
        // 基地授权有效，但其部门不在当前组织读权内，可读范围仍为空。
        h.Db.Sys_RoleDataScopes.Add(new() { RoleId = 72, ResourceKey = "pur-pr", ScopeType = 2 });
        await h.Db.SaveChangesAsync();
        Assert.Equal(1, await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_access SET can_read=true
            WHERE tenant_id={h.Tenant} AND subject={h.User} AND department IS NULL AND valid_until>clock_timestamp()
            """));
        await RequireRejection(bearer, 404, "NOT_FOUND");
        var menu = await h.Db.Sys_Menus.SingleAsync(m => m.MenuKey == "pur-pr");
        Assert.Equal(1, await h.Db.Sys_RoleActions.Where(a => a.RoleId == 72 && a.MenuId == menu.MenuId && a.ActionCode == "query")
            .ExecuteDeleteAsync());
        await RequireRejection(bearer, 403, "NOT_AUTHORIZED");
        var after = await PrOriginalBusinessVersions(h);
        Assert.Equal(before, after);
        Assert.Equal(1, f.Participant.Calls);
    }

    private static byte[] PrRecoveryErrorBytes(IActionResult response, int status, string code)
    {
        var error = Assert.IsType<ObjectResult>(response);
        Assert.Equal(status, error.StatusCode);
        var body = JsonSerializer.SerializeToNode(error.Value, WireJson)!.AsObject();
        Assert.Equal(code, body["code"]!.GetValue<string>());
        Assert.True(body.Remove("traceId"));
        return JsonSerializer.SerializeToUtf8Bytes(body, WireJson);
    }

    private static byte[] PrObservationBytes(IActionResult response, Guid? requestKey = null)
    {
        var ok = Assert.IsType<JsonResult>(response);
        Assert.Equal(200, ok.StatusCode);
        var body = Assert.IsType<JsonElement>(ok.Value);
        Assert.Equal(new[] { "convertRequestId", "observedAt", "outcome", "provesNoEffect", "queryRef", "replayed" },
            body.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal(requestKey ?? Guid.Empty, body.GetProperty("convertRequestId").GetGuid());
        Assert.Equal(requestKey.HasValue ? $"/internal/pur/pr/v1/plan-intakes/by-request/{requestKey.Value:D}" : ByAllocationRoute,
            body.GetProperty("queryRef").GetString());
        Assert.Equal("NOT_OBSERVED", body.GetProperty("outcome").GetString());
        Assert.False(body.GetProperty("provesNoEffect").GetBoolean());
        Assert.False(body.GetProperty("replayed").GetBoolean());
        Assert.Equal(TimeSpan.Zero, body.GetProperty("observedAt").GetDateTimeOffset().Offset);
        return JsonSerializer.SerializeToUtf8Bytes(body, WireJson);
    }

    private static async Task<string[]> PrOriginalBusinessVersions(Harness h)
    {
        // 对固定业务表逐行比较 PostgreSQL xmin，覆盖计数相同的 UPDATE，以及命令审计和计划消费凭证。
        string[] tables = ["pr_numbers", "pr_heads", "pr_revisions", "pr_lines", "pr_roots", "pr_shares",
            "pr_assignments", "pr_slots", "pr_claims", "pr_outbox", "operations"];
        var versions = new List<string>();
        foreach (var table in tables)
        {
            versions.Add(await h.Db.Database.SqlQueryRaw<string>(
                $"SELECT COALESCE(string_agg(xmin::text, ',' ORDER BY xmin::text), '') AS \"Value\" FROM cp6_main_owner_v1.{table} WHERE tenant_id={{0}}",
                h.Tenant).SingleAsync());
        }
        versions.Add(await h.Db.Database.SqlQueryRaw<string>(
            """SELECT COALESCE(string_agg(xmin::text, ',' ORDER BY xmin::text), '') AS "Value" FROM pg_temp.plan_use""").SingleAsync());
        return versions.ToArray();
    }
}
