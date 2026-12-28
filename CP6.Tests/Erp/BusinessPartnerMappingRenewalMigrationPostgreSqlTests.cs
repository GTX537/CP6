using CP6.Core.Services.Common;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace CP6.Tests.Erp;

[Collection("TenantManagementPostgres")]
public sealed class BusinessPartnerMappingRenewalMigrationPostgreSqlTests(TenantManagementPostgresFixture server)
{
    [CurrentPermissionPostgresFact]
    public async Task WP0442_Migration_preserves_originals_and_separates_direct_grants()
    {
        const string target = "20270104100000_BusinessPartnerMappingRenewalV1";
        var tenant = new TenantContext { CurrentTenantId = Guid.NewGuid() };
        await using var installed = server.Context(tenant);
        Assert.Contains(target, installed.Database.GetMigrations());
        var name = await server.CreateIsolatedDatabaseAsync(installed.Database.GetMigrations().TakeWhile(x => x != target).Last());
        await using var db = server.ContextForDatabase(name, tenant);
        await using var connection = await server.LocalCluster.OpenOwnerAsync(name);
        async Task<object?> Query(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            return await command.ExecuteScalarAsync();
        }

        var writer = "renew_write_" + Guid.NewGuid().ToString("N");
        var reader = "renew_use_" + Guid.NewGuid().ToString("N");
        var master = "renew_profile_" + Guid.NewGuid().ToString("N");
        var member = "renew_member_" + Guid.NewGuid().ToString("N");
        await Query($"""
            CREATE ROLE {writer} NOLOGIN;
            CREATE ROLE {reader} NOLOGIN;
            CREATE ROLE {master} NOLOGIN;
            CREATE ROLE {member} LOGIN INHERIT;
            GRANT {writer} TO {member};
            GRANT USAGE ON SCHEMA main_bp TO {writer},{reader},{master};
            GRANT SELECT ON main_bp.heads,main_bp.profile_revisions,main_bp.mapping_revisions TO {master};
            GRANT SELECT ON main_bp.mapping_account_observations,main_bp.mapping_owner_decisions,
                main_bp.mapping_revisions TO {reader},{writer};
            GRANT SELECT ON main_bp.use_receipts TO {reader};
            GRANT SELECT,INSERT ON main_bp.mapping_account_observations,main_bp.commands,main_bp.mapping_audit TO {writer};
            DO $$
            DECLARE t uuid:=gen_random_uuid(); a uuid:=gen_random_uuid(); o uuid:=gen_random_uuid();
                    k uuid:=gen_random_uuid(); u uuid:=gen_random_uuid();
            BEGIN
              PERFORM main_bp.lock_use_scope(t,'L',true);
              INSERT INTO main_bp.scopes VALUES(t,'L','已有法人',true,1,'BP-NORM-U15.0-1',true);
              INSERT INTO main_bp.mapping_account_observations VALUES(t,o,u,'L',a,'AC','ACTIVE','1','I','B',
                  'original','trust','A',now(),now(),now()+interval '10 minutes');
              INSERT INTO main_bp.mapping_slots(tenant_id,legal_entity_key,account_id,scope_identity)
                  VALUES(t,'L',a,gen_random_uuid());
              INSERT INTO main_bp.commands(tenant_id,command_id,actor_id,legal_entity_key,account_id,operation,fingerprint,receipt)
                  VALUES(t,k,u,'L',a,'MAPPING_APPLY',sha256('prior'),jsonb_build_object('commandId',k)::text);
              INSERT INTO main_bp.mapping_revisions(tenant_id,legal_entity_key,account_id,revision,semantic_hash,
                  identity_observation_id,command_id,recorded_at,action) VALUES(t,'L',a,1,'S',o,k,now(),'UNLINK');
              INSERT INTO main_bp.mapping_owner_decisions VALUES(t,'L',a,1,gen_random_uuid(),'A',1,'1','D','whole','signed');
              INSERT INTO main_bp.mapping_events VALUES(t,'L',a,gen_random_uuid(),1,1,k,'body','hash',now());
              UPDATE main_bp.mapping_slots SET revision=1,decision_position=1 WHERE tenant_id=t;
            END $$;
            """);
        const string originals = """
            SELECT array_agg(encode(sha256(convert_to(body,'UTF8')),'hex') ORDER BY body) FROM (
              SELECT to_jsonb(o)::text body FROM main_bp.mapping_account_observations o
              UNION ALL SELECT to_jsonb(o)::text FROM main_bp.mapping_slots o
              UNION ALL SELECT to_jsonb(o)::text FROM main_bp.mapping_revisions o
              UNION ALL SELECT to_jsonb(o)::text FROM main_bp.mapping_owner_decisions o
              UNION ALL SELECT to_jsonb(o)::text FROM main_bp.mapping_events o
              UNION ALL SELECT to_jsonb(o)::text FROM main_bp.commands o
            ) prior
            """;
        var before = (string[])(await Query(originals))!;
        Assert.Equal(6, before.Length);
        await db.GetService<IMigrator>().MigrateAsync(target);
        Assert.Equal(before, (string[])(await Query(originals))!);
        Assert.Equal(0L, await Query($"""
            SELECT count(*) FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
            WHERE c.relnamespace='main_bp'::regnamespace AND c.relname LIKE 'mapping_renewal%'
              AND a.grantee IN (0,'{member}'::regrole,'{master}'::regrole)
            """));
        foreach (var table in new[] { "mapping_renewals", "mapping_renewal_commands", "mapping_renewal_audit" })
        {
            Assert.True((bool)(await Query($"""
                SELECT has_table_privilege('{member}','main_bp.{table}','SELECT')
                    AND has_table_privilege('{member}','main_bp.{table}','INSERT')
                    AND NOT has_table_privilege('{member}','main_bp.{table}','UPDATE,DELETE,TRUNCATE')
                    AND NOT has_table_privilege('{reader}','main_bp.{table}','INSERT,UPDATE,DELETE,TRUNCATE')
                """))!);
            Assert.Equal(table == "mapping_renewals",
                (bool)(await Query($"SELECT has_table_privilege('{reader}','main_bp.{table}','SELECT')"))!);
        }
        await Query($"REVOKE {writer} FROM {member}");
        Assert.False((bool)(await Query($"SELECT has_table_privilege('{member}','main_bp.mapping_renewals','SELECT,INSERT')"))!);
    }
}
