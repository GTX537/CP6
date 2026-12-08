using CP6.Core.Persistence.Tenancy;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task StockPurchasePoolQualityMigration_preserves_old_inventory_and_derives_only_direct_writer_grants()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261208061000_GoodsReceiptProviderV1");
        await using var h = await SeedForDatabase(database);
        await SeedInventory(h);
        await using var control = await server.LocalCluster.OpenOwnerAsync(database);
        const string writer = "wp1014_r1_previous_writer";
        const string noSchema = "wp1014_r1_writer_without_schema";
        const string noStockRead = "wp1014_r1_writer_without_stock_read";
        const string member = "wp1014_r1_member";
        const string function = "cp6_stock_move_v1.has_pending_purchase_pool(uuid,uuid[],pg_snapshot)";
        await CurrentPermissionPostgresFixture.Sql(control, $"""
            CREATE ROLE {writer} LOGIN;
            CREATE ROLE {noSchema} LOGIN;
            CREATE ROLE {noStockRead} LOGIN;
            CREATE ROLE {member} LOGIN;
            """);
        await using (var install = await control.BeginTransactionAsync())
        {
            await StockReadStorageV1.InstallAsync(control, install, [new(h.Tenant, writer), new(Guid.NewGuid(), noSchema),
                new(Guid.NewGuid(), noStockRead)]);
            await install.CommitAsync();
        }
        // 隔离夹具恢复旧移库安装器里参与派生的原权限与策略。
        await CurrentPermissionPostgresFixture.Sql(control, $"""
            CREATE POLICY cp6_stock_movement_update_v1 ON public."T_Stock" FOR UPDATE TO {writer},{noSchema},{noStockRead}
                USING ("TenantId"=(SELECT cp6_tenancy_v1.current_tenant_id()))
                WITH CHECK ("TenantId"=(SELECT cp6_tenancy_v1.current_tenant_id()));
            GRANT USAGE ON SCHEMA cp6_stock_move_v1 TO {writer},{noStockRead};
            REVOKE SELECT ON public."T_Stock" FROM {noStockRead};
            GRANT {writer} TO {member};
            """);
        var before = await InventoryDigest();
        await h.Db.Database.MigrateAsync();
        Assert.Equal(before, await InventoryDigest());
        Assert.Equal(true, await CurrentPermissionPostgresFixture.Scalar(control, $"""
            SELECT p.prosecdef AND p.proconfig=ARRAY['search_path=pg_catalog, pg_temp']
                AND ARRAY(SELECT a.grantee FROM pg_catalog.aclexplode(p.proacl) a
                    WHERE a.grantee<>p.proowner AND a.privilege_type='EXECUTE')=ARRAY['{writer}'::regrole::oid]
            FROM pg_catalog.pg_proc p WHERE p.oid='{function}'::regprocedure
            """));
        Assert.Equal(false, await CurrentPermissionPostgresFixture.Scalar(control, $"""
            SELECT has_schema_privilege('{writer}','cp6_stock_posting_v1','USAGE')
                OR has_function_privilege('{noSchema}','{function}','EXECUTE')
                OR has_function_privilege('{noStockRead}','{function}','EXECUTE')
            """));
        await CurrentPermissionPostgresFixture.Sql(control, $"REVOKE {writer} FROM {member}");
        Assert.Equal(false, await CurrentPermissionPostgresFixture.Scalar(control,
            $"SELECT has_function_privilege('{member}','{function}','EXECUTE')"));

        Task<object?> InventoryDigest() => CurrentPermissionPostgresFixture.Scalar(control, $"""
            SELECT encode(sha256(convert_to(string_agg(to_jsonb(s)::text, ',' ORDER BY s."Id"), 'UTF8')), 'hex')
            FROM public."T_Stock" s WHERE s."TenantId"='{h.Tenant}'
            """);
    }
}
