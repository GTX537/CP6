using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.ErpIntegration;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.Tests.Erp;

[Collection("TenantManagementPostgres")]
public sealed class EstimateDraftMigrationPostgreSqlTests(TenantManagementPostgresFixture server)
{
    [CurrentPermissionPostgresFact]
    public async Task EstimateDraft_migration_preserves_existing_originals_and_native_acl_and_rejects_lineage_bypass()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261204211500_EstimateSheetPriceDraftCoverageV2");
        var tenant = Guid.NewGuid();
        var originalId = Guid.NewGuid();
        var creator = Guid.NewGuid();
        await using var db = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = tenant });
        await using var connection = await server.LocalCluster.OpenOwnerAsync(database);
        var prefix = "est_" + Guid.NewGuid().ToString("N")[..12];
        var group = prefix + "_group";
        var member = prefix + "_member";
        var stranger = prefix + "_reader";
        await Exec($"""
            CREATE ROLE {group}; CREATE ROLE {member} LOGIN; CREATE ROLE {stranger};
            GRANT {group} TO {member};
            GRANT USAGE ON SCHEMA cp6_estimate_price_v2 TO {group},{stranger};
            GRANT SELECT,INSERT ON cp6_estimate_price_v2.estimate_drafts TO {group};
            GRANT SELECT ON cp6_estimate_price_v2.coverage_policies TO {stranger};
            ALTER DEFAULT PRIVILEGES GRANT EXECUTE ON FUNCTIONS TO {member};
            INSERT INTO cp6_estimate_price_v2.estimate_drafts(tenant_id,estimate_id,revision,creator,body)
            VALUES ('{tenant}','{originalId}',1,'{creator}',convert_to('SIMULATED-WP0406','UTF8'));
            """);
        const string digestSql = "SELECT encode(sha256(body),'hex') FROM cp6_estimate_price_v2.estimate_drafts";
        var prior = await Scalar<string>(digestSql);
        await db.Database.MigrateAsync();
        Assert.Equal(prior, await Scalar<string>(digestSql));
        Assert.True(await Scalar<bool>($"""
            SELECT NOT EXISTS (SELECT FROM pg_proc p CROSS JOIN LATERAL aclexplode(p.proacl) a
              WHERE p.oid='cp6_estimate_price_v2.check_full_draft_append()'::regprocedure AND a.grantee<>p.proowner)
              AND NOT EXISTS (SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
              WHERE c.oid='cp6_estimate_price_v2.estimate_drafts'::regclass AND a.grantee IN (0, '{member}'::regrole))
              AND NOT has_table_privilege('{stranger}','cp6_estimate_price_v2.estimate_drafts','SELECT')
            """));

        await Exec($"SET ROLE {member}");
        Assert.Equal(prior, await Scalar<string>(digestSql));
        var id = Guid.NewGuid();
        var original = new EstimateFullDraftV2(id, 1, "SIMULATED-L", "BASE",
            new("迁移模拟原件", "GENERAL_MATERIAL", "UNKNOWN", new(2026, 12, 5), null, null, null, null, null,
                "UNRESOLVED", null, [], [], [], [], new("COST_ONLY", null, null)), [], null, null, []);
        await Append(original);
        await Append(original with { DraftRevision = 2 });
        var forged = original with { DraftRevision = 3, BaseCd = "OTHER" };
        Assert.Equal(PostgresErrorCodes.CheckViolation,
            (await Assert.ThrowsAsync<PostgresException>(() => Append(forged))).SqlState);
        Assert.Equal(PostgresErrorCodes.CheckViolation, (await Assert.ThrowsAsync<PostgresException>(() => Exec($"""
            INSERT INTO cp6_estimate_price_v2.estimate_drafts(tenant_id,estimate_id,revision,creator,body)
              VALUES ('{tenant}','{id}',3,'{creator}',convert_to('SIMULATED-OLD-WRITER','UTF8'))
            """))).SqlState);
        await Exec($"RESET ROLE; REVOKE {group} FROM {member}");
        Assert.False(await Scalar<bool>($"SELECT has_table_privilege('{member}','cp6_estimate_price_v2.estimate_drafts','SELECT')"));
        Assert.Equal(prior, await Scalar<string>(digestSql + $" WHERE estimate_id='{originalId}'"));

        async Task Append(EstimateFullDraftV2 draft)
        {
            var body = CommercialCanonicalV1.Data(new EstimatePriceDraftCoverageV2(draft.EstimateId, draft.LegalEntityKey,
                draft.BaseCd, null, [], []) { Full = draft });
            await using var command = new NpgsqlCommand("""
                INSERT INTO cp6_estimate_price_v2.estimate_drafts(tenant_id,estimate_id,revision,creator,body,full_profile,full_legal,full_base)
                  VALUES (@tenant,@id,@revision,@creator,@body,@profile,@legal,@base)
                """, connection);
            command.Parameters.AddWithValue("tenant", tenant);
            command.Parameters.AddWithValue("id", draft.EstimateId);
            command.Parameters.AddWithValue("revision", draft.DraftRevision);
            command.Parameters.AddWithValue("creator", creator);
            command.Parameters.AddWithValue("body", body);
            command.Parameters.AddWithValue("profile", draft.Body.Profile);
            command.Parameters.AddWithValue("legal", draft.LegalEntityKey);
            command.Parameters.AddWithValue("base", draft.BaseCd);
            await command.ExecuteNonQueryAsync();
        }

        async Task Exec(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }

        async Task<T> Scalar<T>(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            return (T)(await command.ExecuteScalarAsync())!;
        }
    }
}
