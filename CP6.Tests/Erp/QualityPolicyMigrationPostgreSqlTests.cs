using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task QualityPolicy_migration_preserves_every_original_and_grants_only_direct_holders()
    {
        var database=await server.CreateIsolatedDatabaseAsync("20261202080000_FinanceMasterUseV1");
        await using var h=await SeedForDatabase(database);
        var f=await QualitySetup(h);await QualityApprove(h,f);
        await using var admin=new NpgsqlConnection(h.Db.Database.GetConnectionString());await admin.OpenAsync();
        async Task<string[]> Originals()
        {
            await using var query=new NpgsqlCommand("""
                SELECT array_agg(src || '/' || id || '/' || encode(sha256(convert_to(payload,'UTF8')),'hex') ORDER BY src,id) FROM (
                    SELECT '规格' src,specification_id::text || '/' || revision AS id,encode(body,'hex') AS payload
                        FROM cp6_quality_specification_v1.versions WHERE tenant_id=@tenant
                    UNION ALL SELECT '签署',id::text,encode(body,'hex') FROM cp6_quality_specification_v1.records WHERE tenant_id=@tenant
                    UNION ALL SELECT '命令',owner || '/' || operation_id::text,to_jsonb(o)::text FROM cp6_main_owner_v1.operations o WHERE tenant_id=@tenant
                ) q
                """,admin);
            query.Parameters.AddWithValue("tenant",h.Tenant);
            return Assert.IsType<string[]>(await query.ExecuteScalarAsync());
        }
        async Task Exec(string sql){await using var q=new NpgsqlCommand(sql,admin);await q.ExecuteNonQueryAsync();}
        var old=await Originals();Assert.NotEmpty(old);
        var suffix=Guid.NewGuid().ToString("N");
        var group="qap_full_"+suffix;var version="qap_versions_"+suffix;var member="qap_member_"+suffix;var extra="qap_defaults_"+suffix;
        await Exec($"""
            CREATE ROLE {group} NOLOGIN;
            CREATE ROLE {version} NOLOGIN;
            CREATE ROLE {member} LOGIN INHERIT;
            CREATE ROLE {extra} NOLOGIN;
            GRANT USAGE ON SCHEMA cp6_quality_specification_v1 TO {group},{version};
            GRANT USAGE ON SCHEMA cp6_main_owner_v1, public TO {group};
            GRANT SELECT ON cp6_quality_specification_v1.versions,cp6_quality_specification_v1.records TO {group},{version};
            GRANT INSERT ON cp6_quality_specification_v1.records TO {group};
            GRANT SELECT,INSERT ON cp6_main_owner_v1.operations,public."T_QualityInspection" TO {group};
            GRANT SELECT ON public."T_WorkOrder" TO {group};
            GRANT {group} TO {member};
            ALTER DEFAULT PRIVILEGES GRANT ALL ON TABLES TO {extra};
            ALTER DEFAULT PRIVILEGES GRANT EXECUTE ON FUNCTIONS TO {extra};
            """);
        await h.Db.GetService<IMigrator>().MigrateAsync();
        var after=await Originals();Assert.Equal(old,after);
        async Task<bool[]> Rights(string role)
        {
            await using var q=new NpgsqlCommand("""
                SELECT ARRAY[has_table_privilege(@r,'cp6_quality_policy_v1.source_originals','SELECT'),
                    has_table_privilege(@r,'cp6_quality_policy_v1.revisions','SELECT'),
                    has_table_privilege(@r,'cp6_quality_policy_v1.revisions','INSERT'),
                    has_table_privilege(@r,'cp6_quality_policy_v1.inspection_sources','SELECT'),
                    has_table_privilege(@r,'cp6_quality_policy_v1.inspection_adoptions','INSERT'),
                    has_function_privilege(@r,'cp6_quality_policy_v1.inspection_registered(uuid,uuid,text,text,text)','EXECUTE'),
                    has_table_privilege(@r,'cp6_quality_policy_v1.source_originals','INSERT')]
                """,admin);
            q.Parameters.AddWithValue("r",role);
            return Assert.IsType<bool[]>(await q.ExecuteScalarAsync());
        }
        Assert.Equal(new[]{true,true,true,true,true,true,false},await Rights(member));
        Assert.Equal(new[]{true,false,false,false,false,false,false},await Rights(version));
        Assert.Equal(new bool[7],await Rights(extra));
        await using var acl=new NpgsqlCommand("""
            SELECT count(*) FROM (
                SELECT a.grantee FROM pg_class c CROSS JOIN LATERAL aclexplode(coalesce(c.relacl,acldefault('r',c.relowner))) a
                    WHERE c.relnamespace='cp6_quality_policy_v1'::regnamespace
                UNION ALL SELECT a.grantee FROM pg_proc f CROSS JOIN LATERAL aclexplode(coalesce(f.proacl,acldefault('f',f.proowner))) a
                    WHERE f.pronamespace='cp6_quality_policy_v1'::regnamespace
            ) q WHERE grantee=0 OR pg_get_userbyid(grantee)=ANY(@names)
            """,admin);
        acl.Parameters.AddWithValue("names",new[]{member,extra});
        Assert.Equal(0L,await acl.ExecuteScalarAsync());
        await Exec($"REVOKE {group} FROM {member}");
        Assert.Equal(new bool[7],await Rights(member));
        await DeviceEvidence("wp09-01-migration.json",new { old,after,directResidual=0,memberRevoked=true,
            granted=new[]{"专业原件只读","版本和回执随完整业务组","签发写权独立"} });
    }
}
