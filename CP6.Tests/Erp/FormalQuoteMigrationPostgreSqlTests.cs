using CP6.Core.Services.Common;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace CP6.Tests.Erp;

[Collection("TenantManagementPostgres")]
public sealed class FormalQuoteMigrationPostgreSqlTests(TenantManagementPostgresFixture server)
{
    [CurrentPermissionPostgresFact]
    public async Task FormalQuote_forward_preserves_original_bytes_and_receipt_acl()
    {
        const string target = "20261222163000_FormalQuoteReceiptV1";
        var tenant = new TenantContext { CurrentTenantId = Guid.NewGuid() };
        await using var installed = server.Context(tenant);
        var database = await server.CreateIsolatedDatabaseAsync(installed.Database.GetMigrations().TakeWhile(id => id != target).Last());
        await using var db = server.ContextForDatabase(database, tenant);
        await using var connection = await server.LocalCluster.OpenOwnerAsync(database);
        await using var seed = new NpgsqlCommand("""
            INSERT INTO cp6_main_owner_v1.operations
              (tenant_id,owner,operation_id,actor_id,contract,state,result_bytes,object_ids,audit_json)
            VALUES (gen_random_uuid(),'SIMULATED',gen_random_uuid(),gen_random_uuid(),'SIMULATED','CLOSED',
                convert_to('{"simulated":true}','UTF8'),ARRAY[gen_random_uuid()],jsonb_build_object());
            """, connection);
        await seed.ExecuteNonQueryAsync();
        async Task<string[]> Originals()
        {
            await using var command = new NpgsqlCommand("""
                SELECT ARRAY(
                  SELECT encode(sha256(convert_to(to_jsonb(r)::text,'UTF8')),'hex')
                  FROM cp6_main_owner_v1.operations r ORDER BY operation_id
                ) || ARRAY(
                  SELECT coalesce(proacl::text,'DEFAULT') FROM pg_proc
                  WHERE oid='cp6_approval_receipt_v2.complete()'::regprocedure
                )
                """, connection);
            return (string[])(await command.ExecuteScalarAsync())!;
        }
        var snapshot = await Originals();
        await db.GetService<IMigrator>().MigrateAsync(target);
        Assert.Equal(snapshot, await Originals());
        await using var constraints = new NpgsqlCommand("""
            SELECT count(*) FROM pg_constraint
            WHERE conrelid IN ('cp6_approval_receipt_v2.registrations'::regclass,'cp6_approval_receipt_v2.subject_grants'::regclass)
              AND conname LIKE '%owner_check' AND pg_get_constraintdef(oid) LIKE '%Main.QTN%'
              AND pg_get_constraintdef(oid) LIKE '%Finance Asset%' AND pg_get_constraintdef(oid) LIKE '%Main Finance%'
              AND pg_get_constraintdef(oid) LIKE '%Main.Wms.LocationRuleProposal.v1%'
            """, connection);
        Assert.Equal(2L, await constraints.ExecuteScalarAsync());
    }
}
