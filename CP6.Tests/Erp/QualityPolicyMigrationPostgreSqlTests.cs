using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task QualityFinal_migration_preserves_prior_policy_records_and_group_revocation_and_mapping_history()
    {
        var database=await server.CreateIsolatedDatabaseAsync("20261203010000_LocationInitializationV1");
        await using var h=await SeedForDatabase(database);
        var fixture=await QualityPolicySetup(h);
        var plan=await PolicyOpen(fixture,"PLAN",fixture.Plan);
        await using var cn=new NpgsqlConnection(h.Db.Database.GetConnectionString());await cn.OpenAsync();
        async Task Exec(string sql){await using var command=new NpgsqlCommand(sql,cn);await command.ExecuteNonQueryAsync();}
        async Task<string> Value(string sql){await using var command=new NpgsqlCommand(sql,cn);return (await command.ExecuteScalarAsync())!.ToString()!;}
        var order=Guid.NewGuid();
        async Task Source(int revision,string body,bool active=true)
        {
            await using var q=new NpgsqlCommand("""
                INSERT INTO cp6_quality_policy_v1.inspection_sources VALUES(@t,@env,'DEMO',@id,@rev,@active,convert_to(@body,'UTF8'),
                  encode(sha256(convert_to(@body,'UTF8')),'hex'))
                """,cn);
            q.Parameters.AddWithValue("t",h.Tenant);q.Parameters.AddWithValue("env",ScopeEnvironment);
            q.Parameters.AddWithValue("id",order);q.Parameters.AddWithValue("rev",revision);
            q.Parameters.AddWithValue("active",active);q.Parameters.AddWithValue("body",body);await q.ExecuteNonQueryAsync();
        }
        await Source(1,"{}");
        async Task<string[]> Originals()
        {
            var all=new List<string>();
            foreach(var table in new[]{"revisions","source_originals","inspection_sources","inspection_adoptions"})
            {
                await using var command=new NpgsqlCommand($"SELECT digest FROM cp6_quality_policy_v1.{table} ORDER BY digest",cn);
                await using var r=await command.ExecuteReaderAsync();
                while(await r.ReadAsync())all.Add(table+"/"+r.GetString(0));
            }
            return all.ToArray();
        }
        var before=await Originals();Assert.Contains("revisions/"+plan.Reference.Digest,before);
        var tag=Guid.NewGuid().ToString("N");
        var group="qap_write_"+tag;var member="qap_login_"+tag;var versions="qap_versions_"+tag;var extra="qap_defaults_"+tag;
        await Exec($"""
            CREATE ROLE {group}; CREATE ROLE {member} LOGIN INHERIT; CREATE ROLE {versions}; CREATE ROLE {extra};
            GRANT USAGE ON SCHEMA cp6_quality_policy_v1 TO {group},{versions};
            GRANT SELECT,INSERT ON cp6_quality_policy_v1.inspection_adoptions TO {group}; GRANT {group} TO {member};
            GRANT SELECT ON cp6_quality_policy_v1.revisions TO {versions};
            ALTER DEFAULT PRIVILEGES GRANT ALL ON TABLES TO {extra}; ALTER DEFAULT PRIVILEGES GRANT EXECUTE ON FUNCTIONS TO {extra};
            """);
        await h.Db.GetService<IMigrator>().MigrateAsync();var after=await Originals();Assert.Equal(before,after);
        string[] tables=["family_cuts","family_outbox","task_contexts","effect_uses"];
        foreach(var table in tables)
        {
            var full="cp6_quality_policy_v1."+table;
            Assert.Equal("True",await Value($"SELECT has_table_privilege('{member}','{full}','SELECT') AND has_table_privilege('{member}','{full}','INSERT')"));
            Assert.Equal("False",await Value($"SELECT has_table_privilege('{versions}','{full}','SELECT') OR has_table_privilege('{extra}','{full}','SELECT')"));
            Assert.Equal("0",await Value($"SELECT count(*) FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a WHERE c.oid='{full}'::regclass AND (a.grantee=0 OR a.grantee='{member}'::regrole)"));
        }
        await Exec($"SET ROLE {member}");
        await Exec($"""
            INSERT INTO cp6_quality_policy_v1.family_cuts(tenant_id,environment_id,mode,domain_owner,domain_id,stage,revision,actor_id,
                signer,request_key,input_digest,authority_body,body,digest)
              VALUES('{h.Tenant}','{ScopeEnvironment}','DEMO','模拟','{order}','IQC',1,'{h.User}','QA-IQC','注册','原件','a','b',encode(sha256('b'::bytea),'hex'))
            """);
        Assert.Equal("1",await Value("SELECT count(*) FROM cp6_quality_policy_v1.family_cuts"));
        await Exec($"RESET ROLE; REVOKE {group} FROM {member}");
        foreach(var table in tables) Assert.Equal("False",await Value($"SELECT has_table_privilege('{member}','cp6_quality_policy_v1.{table}','SELECT,INSERT')"));
        await Source(2,"{\"effectMapping\":{\"revision\":1,\"partKey\":\"A\"}}");
        Assert.Equal("23514",(await Assert.ThrowsAsync<PostgresException>(()=>Source(3,"{}"))).SqlState);
        Assert.Equal("23514",(await Assert.ThrowsAsync<PostgresException>(()=>Source(3,"{\"effectMapping\":{\"revision\":1,\"partKey\":\"B\"}}"))).SqlState);
        await Source(3,"{}",false);
        await Source(4,"{\"effectMapping\":{\"revision\":2,\"partKey\":\"B\"}}");
        await DeviceEvidence("wp09-02-migration.json",new{baseline="20261203010000_LocationInitializationV1",before,after,
            groupTables=tables,memberRevoked=true,defaultResidual=0,sourceRevisions=new[]{1,2,3,4}});
    }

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
