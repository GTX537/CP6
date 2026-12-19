using CP6.Core.Services.Common;
using CP6.Core.Services.Oa;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace CP6.Tests.Fin;

[Collection("TenantManagementPostgres")]
public sealed class BudgetApprovalMigrationPostgreSqlTests(TenantManagementPostgresFixture server)
{
    [Fact]
    public void WP1113_budget_profile_is_exact_and_independent_of_gl()
    {
        var profile = ApprovalBusinessProfileV2.For("Main Finance");
        var subject = new ApprovalSubjectV2("Main Finance", "A5_Budget", "BUDGET_VERSION",
            Guid.NewGuid().ToString("D"), "1", new("sha256", "CANONICAL-JSON-1", new('a', 64)));
        Assert.True(profile.Accepts(subject));
        Assert.False(profile.Accepts(subject with { BusinessOwner = "Finance GL" }));
        Assert.False(profile.Accepts(subject with { SubjectKind = "BUDGET_CONTROL" }));
        Assert.False(profile.Accepts(subject with { BizType = "FinJournalPost" }));
        Assert.Equal(subject.SubjectId, profile.ApplicationUnit(subject));
        Assert.Equal("A5_Budget", profile.ReceiptAction(subject));
        Assert.Equal("/internal/finance-budget/approval-results/v2", profile.DecisionRoute);
        Assert.Equal("/internal/finance-budget/approval-application-streams/", profile.ApplicationRoute);
        Assert.Throws<CP6.Core.Services.Sys.ScopeAuthorizationExceptionV1>(() => ApprovalBusinessProfileV2.For("main finance"));
        foreach (var owner in new[] { ApprovalBusinessProfileV2.ToolOwner, ApprovalBusinessProfileV2.DocumentOwner,
                     ApprovalBusinessProfileV2.RequirementSetOwner, ApprovalBusinessProfileV2.IterationOwner,
                     ApprovalBusinessProfileV2.LocationRuleOwner, ApprovalBusinessProfileV2.GlOwner })
        {
            var other = ApprovalBusinessProfileV2.For(owner);
            Assert.False(other.Accepts(subject));
            Assert.NotEqual(profile.DecisionRoute, other.DecisionRoute);
            Assert.NotEqual(profile.ApplicationRoute, other.ApplicationRoute);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1113_original_OA_routes_grants_and_receipt_proof_survive_forward_and_down()
    {
        const string target = "20261216150000_BudgetApprovalV1";
        await using var installed = server.Context(new TenantContext { CurrentTenantId = Guid.NewGuid() });
        var previous = installed.Database.GetMigrations().TakeWhile(id => id != target).Last();
        var database = await server.CreateIsolatedDatabaseAsync(previous);
        await using var db = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = Guid.NewGuid() });
        await using var connection = await server.LocalCluster.OpenOwnerAsync(database);
        var suffix = Guid.NewGuid().ToString("N");
        var writers = "budget_writers_" + suffix;
        var reader = "budget_reader_" + suffix;
        var member = "budget_member_" + suffix;
        await Execute($"""
            CREATE ROLE {writers}; CREATE ROLE {reader}; CREATE ROLE {member} LOGIN;
            GRANT {writers} TO {member};
            GRANT USAGE ON SCHEMA cp6_fin_budget_v1 TO {writers},{reader};
            GRANT SELECT ON cp6_fin_budget_v1.revisions TO {writers},{reader};
            GRANT SELECT,INSERT ON cp6_fin_budget_v1.originals TO {writers};
            ALTER DEFAULT PRIVILEGES GRANT USAGE ON SCHEMAS TO {member};
            ALTER DEFAULT PRIVILEGES GRANT SELECT,INSERT,UPDATE ON TABLES TO {member};
            ALTER DEFAULT PRIVILEGES GRANT EXECUTE ON FUNCTIONS TO {member};
            """);
        string[] owners = [ApprovalBusinessProfileV2.ToolOwner, ApprovalBusinessProfileV2.DocumentOwner,
            ApprovalBusinessProfileV2.RequirementSetOwner, ApprovalBusinessProfileV2.IterationOwner,
            ApprovalBusinessProfileV2.LocationRuleOwner, ApprovalBusinessProfileV2.GlOwner];
        foreach (var owner in owners) await Register(owner);
        var before = await Snapshot();
        var rejected = await Assert.ThrowsAsync<PostgresException>(() => Register("Main Finance"));
        Assert.Equal("registrations_owner_check", rejected.ConstraintName);
        await db.GetService<IMigrator>().MigrateAsync(target);
        var after = await Snapshot();
        Assert.Contains("'Main Finance'", after.Route);
        Assert.Contains("'Main Finance'", after.Complete);
        Assert.Equal(before.Route, after.Route.Replace(",'Main Finance'", "", StringComparison.Ordinal));
        var start = after.Complete.IndexOf("ELSIF s.owner='Main Finance'", StringComparison.Ordinal);
        var end = after.Complete.IndexOf("ELSE\n", start, StringComparison.Ordinal);
        Assert.Equal(before.Complete, after.Complete.Remove(start, end - start));
        Assert.Equal(before.Registrations, after.Registrations);
        Assert.Equal(before.Checks, after.Checks.Replace(", 'Main Finance'::text", "", StringComparison.Ordinal));
        Assert.Equal(2, after.Checks.Split("'Main Finance'").Length - 1);
        await using (var grants = new NpgsqlCommand($"""
            SELECT NOT EXISTS (SELECT FROM pg_namespace ns CROSS JOIN LATERAL aclexplode(ns.nspacl) acl
                WHERE ns.nspname LIKE 'cp6_budget_approval%' AND acl.grantee IN (0,'{member}'::regrole))
              AND NOT EXISTS (SELECT FROM pg_class entry JOIN pg_namespace ns ON ns.oid=entry.relnamespace
                CROSS JOIN LATERAL aclexplode(entry.relacl) acl
                WHERE ns.nspname LIKE 'cp6_budget_approval%' AND acl.grantee IN (0,'{member}'::regrole))
              AND NOT EXISTS (SELECT FROM pg_proc fn JOIN pg_namespace ns ON ns.oid=fn.pronamespace
                CROSS JOIN LATERAL aclexplode(fn.proacl) acl
                WHERE ns.nspname LIKE 'cp6_budget_approval%' AND acl.grantee IN (0,'{member}'::regrole))
              AND has_table_privilege('{member}','cp6_budget_approval_application_v1.receipts','SELECT')
              AND has_table_privilege('{member}','cp6_budget_approval_application_v1.receipts','INSERT')
              AND NOT has_table_privilege('{member}','cp6_budget_approval_application_v1.receipts','UPDATE')
              AND NOT has_table_privilege('{reader}','cp6_budget_approval_application_v1.receipts','SELECT')
            """, connection))
            Assert.Equal(true, await grants.ExecuteScalarAsync());
        await Execute($"REVOKE {writers} FROM {member}");
        await using (var revoked = new NpgsqlCommand(
            $"SELECT has_table_privilege('{member}','cp6_budget_approval_application_v1.receipts','SELECT')", connection))
            Assert.Equal(false, await revoked.ExecuteScalarAsync());
        await using (var transaction = await connection.BeginTransactionAsync())
        {
            await Register("Main Finance");
            await transaction.RollbackAsync();
        }
        var invalid = await Assert.ThrowsAsync<PostgresException>(() => Register("Main Finance unknown"));
        Assert.Equal("registrations_owner_check", invalid.ConstraintName);
        await db.GetService<IMigrator>().MigrateAsync(previous);
        Assert.Equal(before, await Snapshot());

        async Task Execute(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }

        async Task Register(string owner)
        {
            await using var command = new NpgsqlCommand("""
                INSERT INTO cp6_approval_receipt_v2.registrations
                    (environment_id,tenant_id,principal_id,owner,revision,enabled,can_receive,can_query,evidence_mode)
                VALUES(gen_random_uuid(),gen_random_uuid(),gen_random_uuid(),@owner,gen_random_uuid(),true,true,true,'DEMO')
                """, connection);
            command.Parameters.AddWithValue("owner", owner);
            await command.ExecuteNonQueryAsync();
        }

        async Task<(string Route, string Complete, string Checks, string Registrations)> Snapshot()
        {
            await using var command = new NpgsqlCommand("""
                SELECT pg_get_functiondef('cp6_approval_delivery_v2.validate()'::regprocedure),
                    pg_get_functiondef('cp6_approval_receipt_v2.complete()'::regprocedure),
                    (SELECT string_agg(pg_get_constraintdef(oid),';' ORDER BY conname) FROM pg_constraint
                     WHERE connamespace='cp6_approval_receipt_v2'::regnamespace
                       AND conname IN ('registrations_owner_check','subject_grants_owner_check')),
                    (SELECT encode(sha256(convert_to(jsonb_agg(to_jsonb(r) ORDER BY owner)::text,'UTF8')),'hex')
                     FROM cp6_approval_receipt_v2.registrations r)
                """, connection);
            await using var reader = await command.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            return (reader.GetString(0).ReplaceLineEndings("\n"), reader.GetString(1).ReplaceLineEndings("\n"),
                reader.GetString(2), reader.GetString(3));
        }
    }
}
