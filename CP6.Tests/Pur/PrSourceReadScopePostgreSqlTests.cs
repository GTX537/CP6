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
    [CurrentPermissionPostgresFact]
    public async Task WP07_01_plan_original_queries_require_current_site_and_department_for_both_keys()
    {
        await using var h = await Seed();
        var f = await ConfigurePr(h);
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
        var created = await f.Owner.Receive(f.Caller, Element(plan), default);
        var storedId = Guid.Parse(plan.ConvertRequestId);
        var absentId = Guid.NewGuid();
        var storedAllocation = new PrAllocationQuery(plan.SourceAllocationRef, plan.SourceAllocationRootKey, plan.AllocationGeneration);
        var absentAllocation = storedAllocation with { AllocationGeneration = "8" };
        var unregistered = storedAllocation with { SourceAllocationRef = plan.SourceAllocationRef with { Id = "SIMULATED-NEW" } };
        var receipt = await f.Owner.ByCommand(storedId, f.Caller, default);
        Assert.Equal(created.GetProperty("prId").GetGuid(), receipt.GetProperty("prId").GetGuid());
        var before = await PrOriginalBusinessVersions(h);

        async Task<IActionResult[]> ReadBoth(string? legal = null, string? site = null) =>
        [
            await machine.Call(c => c.PlanOriginal(storedId, default, legal, site), bearer),
            await machine.Call(c => c.PlanOriginal(absentId, default, legal, site), bearer),
            await machine.Call(c => c.Allocation(Element(storedAllocation), default, legal, site), bearer),
            await machine.Call(c => c.Allocation(Element(absentAllocation), default, legal, site), bearer),
            await machine.Call(c => c.Allocation(Element(unregistered), default, legal, site), bearer)
        ];

        async Task RequireDenied()
        {
            var responses = (await ReadBoth()).Concat(await ReadBoth(plan.LegalEntityKey, plan.SiteKey));
            byte[]? expected = null;
            foreach (var response in responses)
            {
                var error = Assert.IsType<ObjectResult>(response);
                Assert.Equal(404, error.StatusCode);
                var body = JsonSerializer.SerializeToNode(error.Value, WireJson)!.AsObject();
                Assert.Equal("NOT_FOUND", body["code"]!.GetValue<string>());
                Assert.True(body.Remove("traceId"));
                var bytes = JsonSerializer.SerializeToUtf8Bytes(body, WireJson);
                expected ??= bytes;
                Assert.Equal(expected, bytes);
            }
        }

        async Task RequireReadable()
        {
            foreach (var group in new[] { await ReadBoth(), await ReadBoth(plan.LegalEntityKey, plan.SiteKey) })
            {
                var bodies = group.Select(response =>
                {
                    var ok = Assert.IsType<JsonResult>(response);
                    Assert.Equal(200, ok.StatusCode);
                    return Assert.IsType<JsonElement>(ok.Value);
                }).ToArray();
                Assert.True(JsonElement.DeepEquals(receipt, bodies[0]));
                Assert.True(JsonElement.DeepEquals(receipt, bodies[2]));
                foreach (var missing in new[] { bodies[1], bodies[3], bodies[4] })
                {
                    Assert.Equal("NOT_OBSERVED", missing.GetProperty("outcome").GetString());
                    Assert.False(missing.GetProperty("provesNoEffect").GetBoolean());
                }
                Assert.Equal(absentId, bodies[1].GetProperty("convertRequestId").GetGuid());
                Assert.Equal(Guid.Empty, bodies[3].GetProperty("convertRequestId").GetGuid());
                Assert.Equal(Guid.Empty, bodies[4].GetProperty("convertRequestId").GetGuid());
            }
        }

        await RequireReadable();
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_access SET can_read=false WHERE tenant_id={h.Tenant} AND site={plan.SiteKey}
            """);
        await RequireDenied();
        // 另一个基地的许可只覆盖它自己的查询范围。
        var other = Assert.IsType<JsonResult>(await machine.Call(c => c.PlanOriginal(absentId, default, plan.LegalEntityKey, otherSite), bearer));
        Assert.Equal("NOT_OBSERVED", Assert.IsType<JsonElement>(other.Value).GetProperty("outcome").GetString());
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_access SET can_read=true, valid_until=clock_timestamp()-interval '1 minute'
            WHERE tenant_id={h.Tenant} AND site={plan.SiteKey}
            """);
        await RequireDenied();
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_access SET valid_until=clock_timestamp()+interval '1 hour'
            WHERE tenant_id={h.Tenant} AND site={plan.SiteKey}
            """);
        await RequireReadable();

        h.Db.Sys_RoleDataScopes.Add(new() { RoleId=72, ResourceKey="pur-pr", ScopeType=2, CustomDeptIds=department.Id.ToString("D") });
        await h.Db.SaveChangesAsync();
        await h.Db.Sys_Users.Where(u => u.Id == h.User).ExecuteUpdateAsync(s => s.SetProperty(u => u.DeptId, otherDepartment.Id));
        await RequireDenied();
        // 当前 grant 的部门已被允许，原件仍属于旧部门。缺失观测也须受历史披露范围约束。
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_access SET department=CAST({Text(otherDeptRef)} AS jsonb)
            WHERE tenant_id={h.Tenant} AND site={plan.SiteKey}
            """);
        await RequireDenied();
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
