using CP6.Core.Services.Common;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace CP6.Tests;

[Collection("TenantManagementPostgres")]
public sealed class SupplyCutMigrationPostgreSqlTests(TenantManagementPostgresFixture server)
{
    [CurrentPermissionPostgresFact]
    public async Task SupplyCut_R1_native_primary_key_enforces_one_original_per_tenant_owner_object_line_version()
    {
        var tenant = Guid.NewGuid();
        await using var db = server.Context(new TenantContext { CurrentTenantId = tenant });
        await using var tx = await db.Database.BeginTransactionAsync();
        var id = Guid.NewGuid();
        var line = Guid.NewGuid();
        Task<int> Insert(Guid company, string owner, Guid document, Guid row, int version, string body) =>
            db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_plan_supply_v1.native_facts(tenant_id,owner,object_id,line_id,version,body,digest)
                VALUES ({company},{owner},{document},{row},{version},convert_to({body},'UTF8'),
                        encode(sha256(convert_to({body},'UTF8')),'hex'))
                """);
        Assert.Equal(1, await Insert(tenant, "WMS", id, line, 1, "80"));
        Assert.Equal(1, await Insert(Guid.NewGuid(), "WMS", id, line, 1, "100"));
        Assert.Equal(1, await Insert(tenant, "PUR", id, line, 1, "100"));
        Assert.Equal(1, await Insert(tenant, "WMS", Guid.NewGuid(), line, 1, "100"));
        Assert.Equal(1, await Insert(tenant, "WMS", id, Guid.NewGuid(), 1, "100"));
        Assert.Equal(1, await Insert(tenant, "WMS", id, line, 2, "100"));
        var duplicate = await Assert.ThrowsAsync<PostgresException>(() => Insert(tenant, "WMS", id, line, 1, "100"));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, duplicate.SqlState);
        await tx.RollbackAsync();
    }

    [CurrentPermissionPostgresFact]
    public async Task SupplyCut_forward_only_run_acl_direct_grantee_and_revocation()
    {
        var isolated = await server.CreateIsolatedDatabaseAsync("20261213140000_OaConnectorFailureRecoveryV1");
        await using var db = server.ContextForDatabase(isolated, new TenantContext { CurrentTenantId = Guid.NewGuid() });
        db.MrpRuns.Add(new() { RunNo = "SIMULATED-04", RunAt = DateTime.Now, Status = (int)MrpRunStatus.Completed });
        db.ItemPlanningPolicies.Add(new() { ItemCd = "A", SafetyStock = 2.00000001m });
        await db.SaveChangesAsync();
        await db.Database.OpenConnectionAsync();
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        async Task<object?> Sql(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            return await command.ExecuteScalarAsync();
        }

        var suffix = Guid.NewGuid().ToString("N");
        var group = "sup_group_" + suffix;
        var member = "sup_member_" + suffix;
        var master = "sup_master_" + suffix;
        var noSchema = "sup_limited_" + suffix;
        await Sql($"""
            CREATE ROLE {group}; CREATE ROLE {member}; CREATE ROLE {master}; CREATE ROLE {noSchema};
            GRANT {group} TO {member};
            REVOKE ALL ON SCHEMA public FROM PUBLIC;
            GRANT USAGE ON SCHEMA public TO {group},{master};
            GRANT SELECT,INSERT ON public."Plan_MrpRun" TO {group},{noSchema};
            GRANT SELECT ON public."Plan_ItemPlanningPolicy",cp6_plan_policy_v1.revisions TO {master};
            """);
        const string originals = """
            SELECT jsonb_build_array(
              (SELECT jsonb_agg(md5(to_jsonb(r)::text) ORDER BY r."Id") FROM public."Plan_MrpRun" r),
              (SELECT jsonb_agg(md5(to_jsonb(p)::text) ORDER BY p."Id") FROM public."Plan_ItemPlanningPolicy" p))::text
            """;
        var before = Assert.IsType<string>(await Sql(originals));
        await db.GetService<IMigrator>().MigrateAsync();
        Assert.Equal(before, await Sql(originals));
        Assert.Equal(true, await Sql("SELECT to_regclass('cp6_plan_supply_v1.pages') IS NOT NULL"));
        Assert.Equal(0L, await Sql($"""
            SELECT count(*) FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) a
            WHERE n.nspname='cp6_plan_supply_v1' AND a.grantee IN (0,'{member}'::regrole,'{master}'::regrole,'{noSchema}'::regrole)
            """));
        foreach (var table in new[] { "pages", "cuts", "native_facts", "page_facts" })
        {
            var name = "cp6_plan_supply_v1." + table;
            Assert.Equal(0L, await Sql($"""
                SELECT count(*) FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                WHERE c.oid='{name}'::regclass AND a.grantee IN (0,'{member}'::regrole,'{master}'::regrole,'{noSchema}'::regrole)
                """));
            Assert.Equal(true, await Sql($"SELECT has_table_privilege('{member}','{name}','SELECT') AND has_table_privilege('{member}','{name}','INSERT')"));
            Assert.Equal(false, await Sql($"SELECT has_table_privilege('{member}','{name}','DELETE,UPDATE,TRUNCATE')"));
        }
        await Sql($"SET ROLE {member}");
        await Sql($"""
            INSERT INTO cp6_plan_supply_v1.pages(tenant_id,id,scope_key,item_cd,body,digest)
            VALUES ('{db.CurrentTenantId:D}',gen_random_uuid(),repeat('0',64),'A','\x01',repeat('1',64))
            """);
        Assert.Equal(1L, await Sql("SELECT count(*) FROM cp6_plan_supply_v1.pages"));
        await Sql($"RESET ROLE; REVOKE {group} FROM {member}; SET ROLE {member}");
        var denied = await Assert.ThrowsAsync<PostgresException>(() => Sql("SELECT count(*) FROM cp6_plan_supply_v1.pages"));
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, denied.SqlState);
        await Sql("RESET ROLE");
    }
}
