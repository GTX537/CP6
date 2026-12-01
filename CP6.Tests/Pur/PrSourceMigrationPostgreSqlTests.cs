using System.Data;
using System.Security.Cryptography;
using CP6.Core.Services.Common;
using CP6.Core.Services.Integration;
using CP6.Entity.DomainModels.Pur;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using static CP6.Core.Services.Pur.PrIntakeWire;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task WP07_01_forward_from_main_preserves_old_facts_and_allows_minimum_source_reader_login()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261201110000_FxRatePublicationV1");
        await using var h = await SeedForDatabase(database);
        var role = "pr_sim_" + Guid.NewGuid().ToString("N");
        var secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var old = new PurchaseRequest { PrNo = "SIMULATED-PR-OLD", RequestDate = new DateTime(2026,12,1) };
        h.Db.PurchaseRequests.Add(old);
        await h.Db.SaveChangesAsync();
        var history = Guid.NewGuid();
        await using (var tx = await h.Db.Database.BeginTransactionAsync())
        {
            await new MainOwnerOperationJournalV1(h.Db).Store("SIMULATED-legacy","legacy/1",history,h.User,[1,2,3],
                new { old.PrNo },[old.Id],new { old.PrNo },default);
            await tx.CommitAsync();
        }
        Task<string> OriginalRow() => h.Db.Database.SqlQuery<string>($"""
            SELECT to_jsonb(o)::text AS "Value" FROM cp6_main_owner_v1.operations o WHERE tenant_id={h.Tenant} AND operation_id={history}
            """).SingleAsync();
        var original = await OriginalRow();
        string[] sources = ["Sys_User","Sys_Role","Sys_Dept","Sys_UserRole","Sys_RoleMenu","Sys_Menu","Sys_MenuAction",
            "Sys_RoleAction","Sys_RoleDataScope","Sys_RoleFieldPerm","Sys_Tenant"];
        var names = h.Db.Model.GetEntityTypes().Where(e => sources.Contains(e.ClrType.Name))
            .Select(e => "public.\"" + e.GetTableName() + "\"").ToArray();
        Assert.Equal(sources.Length,names.Length);
        // 角色名和密码由本进程随机生成。授权仅涉及本轮隔离库。
        await h.Db.Database.ExecuteSqlRawAsync($"""
            CREATE ROLE {role} LOGIN PASSWORD '{secret}';
            GRANT USAGE ON SCHEMA public,cp6_main_owner_v1,cp6_authentication_v1,cp6_platform_admin_guard_v1 TO {role};
            GRANT SELECT ON {string.Join(",",names)},cp6_authentication_v1.identity_admission_revisions,
              cp6_platform_admin_guard_v1.root TO {role};
            GRANT UPDATE(revision) ON cp6_platform_admin_guard_v1.root TO {role};
            GRANT EXECUTE ON FUNCTION cp6_authentication_v1.acquire(),cp6_platform_admin_guard_v1.acquire() TO {role};
            GRANT SELECT,INSERT ON cp6_main_owner_v1.operations TO {role};
            """);
        Task<string> PriorPrivileges() => h.Db.Database.SqlQuery<string>($"""
            SELECT jsonb_build_array(has_table_privilege({role},'public."Sys_Users"','SELECT'),
              has_table_privilege({role},'public."Sys_Users"','UPDATE'),has_table_privilege({role},'public."Pur_PurchaseRequest"','INSERT'),
              has_table_privilege({role},'cp6_main_owner_v1.operations','INSERT'),
              has_function_privilege({role},'cp6_authentication_v1.acquire()','EXECUTE'))::text AS "Value"
            """).SingleAsync();
        var privileges = await PriorPrivileges();
        await h.Db.GetService<IMigrator>().MigrateAsync();
        Assert.Equal(original,await OriginalRow());
        Assert.Equal(privileges,await PriorPrivileges());
        Assert.Equal("SIMULATED-PR-OLD",(await h.Db.PurchaseRequests.AsNoTracking().SingleAsync(x=>x.Id==old.Id)).PrNo);
        var f = await ConfigurePr(h);
        await using var ordinary = server.ContextForDatabase(database,new TenantContext { CurrentTenantId=h.Tenant });
        var settings = new NpgsqlConnectionStringBuilder(ordinary.Database.GetConnectionString()) { Username=role, Password=secret, Pooling=false };
        ordinary.Database.SetConnectionString(settings.ConnectionString);
        await ordinary.Database.OpenConnectionAsync();
        Assert.Equal(role,await ordinary.Database.SqlQueryRaw<string>("SELECT current_user::text AS \"Value\"").SingleAsync());
        Assert.False(await ordinary.Database.SqlQueryRaw<bool>("""
            SELECT rolsuper OR rolbypassrls OR has_table_privilege(current_user,'public."Pur_PurchaseRequest"','INSERT')
              OR has_table_privilege(current_user,'cp6_main_owner_v1.pr_access','UPDATE')
              OR has_table_privilege(current_user,'public."Sys_Users"','UPDATE') AS "Value"
            FROM pg_roles WHERE rolname=current_user
            """).SingleAsync());
        await ordinary.Database.ExecuteSqlRawAsync("CREATE TEMP TABLE plan_use(command_id uuid PRIMARY KEY)");
        var owner = PrOwner(h,ordinary,f.Participant);
        await owner.Choices(default);
        var page = await owner.Lookup(new("ITEM",UseLegal,"BPA",null,null,null,null,20),default);
        var r = page.GetProperty("items")[0].GetProperty("ownerRef");
        await owner.Resolve(Element(new { legalEntityKey=UseLegal,siteKey="BPA",requestDate=f.Manual.RequestDate,
            requesterRef=(object?)null,departmentRef=(object?)null,lines=new[]{new{clientLineKey="行",itemOptionRef=r,uomOptionRef=r,
                technicalOptionRef=r,estimateOptionRef=r,purpose="PURCHASE"}}}),default);
        var manual = await owner.CreateManual(Element(f.Manual),default);
        await owner.ByCommand(Guid.Parse(f.Manual.CommandId),null,default);
        await owner.ReadDraft(manual.GetProperty("resource").GetProperty("id").GetGuid(),null,default);
        await owner.ReadRegistry(f.Caller,Element(new{ f.Plan.LegalEntityKey,f.Plan.SiteKey,f.Plan.SourceAllocationRef }),default);
        var plan = await owner.Receive(f.Caller,Element(f.Plan),default);
        var pr = plan.GetProperty("prId").GetGuid();
        await owner.ByCommand(Guid.Parse(f.Plan.ConvertRequestId),f.Caller,default);
        await owner.ByAllocation(f.Caller,Element(new{f.Plan.SourceAllocationRef,f.Plan.SourceAllocationRootKey,f.Plan.AllocationGeneration}),default);
        var state = await owner.ReadDraft(pr,f.Caller,default);
        var grant = state.GetProperty("shares")[0].GetProperty("grantRef").GetProperty("id").GetGuid();
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"UPDATE cp6_main_owner_v1.pr_heads SET approval='APPLIED',document_state='APPROVED' WHERE tenant_id={h.Tenant} AND pr_id={pr}");
        await using (var tx = await ordinary.Database.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            await owner.HoldClaim(tx.GetDbTransaction(),f.Caller,pr,grant,1,Guid.NewGuid(),default);
            await tx.CommitAsync();
        }
        Assert.Equal(original,await OriginalRow());
    }
}
