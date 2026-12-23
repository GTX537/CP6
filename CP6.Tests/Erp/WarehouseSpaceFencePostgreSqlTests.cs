using CP6.Core.Services.Common;
using CP6.Space.Domain;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private const string PreviousWarehouseCore = "20261213140000_OaConnectorFailureRecoveryV1";
    private const string PreviousWarehouseSpace = "20261002161945_PostgreSqlSpaceBaselineV1";

    [TenantManagementPostgresTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WarehouseSpaceFence_both_install_orders_guard_drafts_and_reject_drift(bool spaceFirst)
    {
        var database = await server.CreateIsolatedDatabaseAsync(spaceFirst ? Migration.InitialDatabase : null);
        await using var core = server.ContextForDatabase(database, new TenantContext());
        await using var space = SpaceDesignContext(core.Database.GetConnectionString()!, new(Guid.NewGuid(), Guid.NewGuid()));
        if (spaceFirst) Assert.Empty(await core.Database.GetAppliedMigrationsAsync());
        await space.Database.MigrateAsync();
        if (spaceFirst) await core.Database.MigrateAsync();
        Assert.Empty(await space.Database.GetPendingMigrationsAsync());
        Assert.Empty(await core.Database.GetPendingMigrationsAsync());

        await using var h = await SeedForDatabase(database);
        var draft = await LocationDraftSetup(h);
        await LocationDrafts(h).CreateAsync(draft.Warehouse, draft.Command);
        foreach (var table in new[] { "Space_DispatchRecommendation", "Space_LocationExternalBinding", "Space_PutawayRecommendation" })
        {
            // 只给仓库键，其余列不全。若先报非空或外键错误，说明未在写入前拒绝未激活仓。
            var sql = "INSERT INTO public.\"" + table + "\" (\"TenantId\",\"WarehouseCode\") VALUES ({0},{1})";
            var denied = await Assert.ThrowsAsync<PostgresException>(() =>
                h.Db.Database.ExecuteSqlRawAsync(sql, h.Tenant, draft.WarehouseCommand.WarehouseCode));
            Assert.Equal("23514", denied.SqlState);
            Assert.Equal("WAREHOUSE_NOT_ACTIVATED", denied.MessageText);
        }

        // 分别记录两个入口的结果，避免 ready 的误放行掩盖 reserve_code 的误放行。
        var unexpected = new List<string>();
        foreach (var corruption in new[]
        {
            """ALTER TABLE public."T_WmsBin" DISABLE TRIGGER warehouse_draft_use""",
            """ALTER TABLE public."T_WmsBin" DISABLE TRIGGER location_initialization_bin""",
            """ALTER TABLE public."T_WmsBin" DISABLE TRIGGER cp6_rowversion_v1""",
            """ALTER TABLE public."T_WmsBin" DISABLE TRIGGER space_bin_anchor""",
            """DROP TRIGGER space_bin_delete ON public."T_WmsBin" """,
            """DROP TRIGGER space_bin_truncate ON public."T_WmsBin" """,
            """ALTER TABLE cp6_space_bin_v1.batches DISABLE TRIGGER space_bin_complete""",
            """ALTER TABLE cp6_space_bin_v1.members DISABLE TRIGGER space_bin_immutable""",
            """ALTER TABLE public."T_WmsBin" RENAME COLUMN "WarehouseCd" TO "Lost" """,
            """
            DROP TRIGGER warehouse_draft_use ON public."T_WmsBin";
            CREATE TRIGGER warehouse_draft_use BEFORE INSERT OR UPDATE ON public."T_WmsBin"
              FOR EACH ROW EXECUTE FUNCTION cp6_warehouse_draft_v1.use_guard('WarehouseCd')
            """,
            """
            DROP TRIGGER warehouse_draft_use ON public."T_WmsBin";
            CREATE TRIGGER warehouse_draft_use BEFORE INSERT OR UPDATE ON public."T_WmsBin"
              FOR EACH ROW EXECUTE FUNCTION cp6_space_bin_v1.use_guard('WarehouseCode')
            """,
            """ALTER TABLE public."Space_PutawayRecommendation" RENAME COLUMN "WarehouseCode" TO "LegacyCode" """,
            """ALTER TABLE public."Space_DispatchRecommendation" RENAME COLUMN "TenantId" TO "LegacyTenant" """,
            """ALTER TABLE public."Space_LocationExternalBinding" DROP COLUMN "WarehouseCode" """,
            """DROP TABLE public."Space_PutawayRecommendation" """,
            """ALTER TABLE public."Space_DispatchRecommendation" ALTER COLUMN "TenantId" DROP NOT NULL""",
            """
            ALTER TABLE public."Space_DispatchRecommendation" RENAME COLUMN "WarehouseCode" TO "WarehouseCd";
            UPDATE cp6_warehouse_draft_v1.consumer_fences SET columns=ARRAY['WarehouseCd'] WHERE table_name='Space_DispatchRecommendation';
            DROP TRIGGER warehouse_draft_use ON public."Space_DispatchRecommendation";
            CREATE TRIGGER warehouse_draft_use BEFORE INSERT OR UPDATE ON public."Space_DispatchRecommendation"
              FOR EACH ROW EXECUTE FUNCTION cp6_warehouse_draft_v1.use_guard('WarehouseCd')
            """,
            """DELETE FROM cp6_warehouse_draft_v1.consumer_fences WHERE table_name='Space_DispatchRecommendation'""",
            """UPDATE cp6_warehouse_draft_v1.consumer_fences SET columns=ARRAY['WarehouseCd'] WHERE table_name='Space_LocationExternalBinding'""",
            """DROP TRIGGER warehouse_draft_use ON public."Space_PutawayRecommendation" """,
            """ALTER TABLE public."Space_DispatchRecommendation" DISABLE TRIGGER warehouse_draft_use""",
            """
            DROP TRIGGER warehouse_draft_use ON public."Space_LocationExternalBinding";
            CREATE TRIGGER warehouse_draft_use BEFORE INSERT OR UPDATE ON public."Space_LocationExternalBinding"
              FOR EACH ROW EXECUTE FUNCTION cp6_warehouse_draft_v1.use_guard('WarehouseCd')
            """,
            """ALTER TABLE public."Space_DispatchRecommendation" ADD COLUMN "ToWarehouseId" uuid""",
            """CREATE TABLE public."Space_Unexpected" ("TenantId" uuid, "WarehouseCode" text)"""
        })
        {
            await using var tx = await core.Database.BeginTransactionAsync();
            await core.Database.ExecuteSqlRawAsync(corruption);
            if (await core.Database.SqlQueryRaw<bool>("""SELECT cp6_location_draft_v1.ready() AS "Value" """).SingleAsync())
                unexpected.Add($"ready=true {corruption}");
            try
            {
                var accepted = await core.Database
                    .SqlQuery<bool>($"""SELECT cp6_warehouse_draft_v1.reserve_code({h.Tenant},'FREE') AS "Value" """).SingleAsync();
                unexpected.Add($"reserve_code={accepted} {corruption}");
            }
            catch (PostgresException failure)
            {
                Assert.Equal("23514", failure.SqlState);
                Assert.Equal("WAREHOUSE_USE_FENCE_UNAVAILABLE", failure.MessageText);
            }
            await tx.RollbackAsync();
        }
        foreach (var corruption in new[]
        {
            """ALTER TABLE public."Space_WmsReceipt" ADD COLUMN "ToLocationCode" text""",
            """ALTER TABLE public."Space_LocationRevision" RENAME COLUMN "LocationCode" TO "LegacyCode" """
        })
        {
            await using var drift = await core.Database.BeginTransactionAsync();
            await core.Database.ExecuteSqlRawAsync(corruption);
            Assert.False(await core.Database.SqlQueryRaw<bool>("""SELECT cp6_location_draft_v1.ready() AS "Value" """).SingleAsync());
            await drift.RollbackAsync();
        }
        Assert.True(unexpected.Count == 0, string.Join(Environment.NewLine, unexpected));
    }

    [CurrentPermissionPostgresFact]
    public async Task WarehouseSpaceFence_forward_upgrade_preserves_originals_and_checks_legacy_codes_per_tenant()
    {
        var database = await server.CreateIsolatedDatabaseAsync(PreviousWarehouseCore);
        await using var h = await SeedForDatabase(database);
        var initial = await LocationDraftSetup(h);
        await LocationDrafts(h).CreateAsync(initial.Warehouse, initial.Command);
        var actor = new SpaceDesignExecution(h.Tenant, h.User);
        await using var space = SpaceDesignContext(h.Db.Database.GetConnectionString()!, actor);
        await space.GetService<IMigrator>().MigrateAsync(PreviousWarehouseSpace);
        var site = Guid.NewGuid();
        var (_, version) = await SeedSpaceDesignPublished(space, actor, site);
        space.PutawayRecommendations.Add(SpacePutawayRecommendation.Create(h.Tenant, Guid.NewGuid(),
            new(site, version.Id, "LEGACY", DateTime.UtcNow, h.User, "v1", "NoCandidate", 0, 0, 0,
                false, false, "{}", "{}", "{}", "[]", "[]", "[]", SpaceDesignSampleHash)));
        await space.SaveChangesAsync();
        var before = await Originals();
        var error = await Assert.ThrowsAsync<PostgresException>(() => Reserve(h.Tenant));
        Assert.Equal("WAREHOUSE_USE_FENCE_UNAVAILABLE", error.MessageText);
        await h.Db.Database.MigrateAsync();
        await space.Database.MigrateAsync();
        Assert.Equal(before, await Originals());
        Assert.False(await Reserve(h.Tenant));
        Assert.True(await Reserve(Guid.NewGuid()));
        Assert.True(await h.Db.Database.SqlQueryRaw<bool>("""SELECT cp6_location_draft_v1.ready() AS "Value" """).SingleAsync());
        foreach (var corruption in new[]
        {
            """ALTER TABLE public."Space_PutawayRecommendation" RENAME COLUMN "WarehouseCode" TO "LegacyCode" """,
            // 先命中 LEGACY，仍须检查排序在后的消费者。
            """DELETE FROM cp6_warehouse_draft_v1.consumer_fences WHERE table_name='T_Stock'"""
        })
        {
            await using var drift = await h.Db.Database.BeginTransactionAsync();
            await h.Db.Database.ExecuteSqlRawAsync(corruption);
            var failure = await Assert.ThrowsAsync<PostgresException>(() => Reserve(h.Tenant));
            Assert.Equal("23514", failure.SqlState);
            Assert.Equal("WAREHOUSE_USE_FENCE_UNAVAILABLE", failure.MessageText);
            await drift.RollbackAsync();
        }
        Assert.False(await Reserve(h.Tenant));
        Assert.True(await Reserve(Guid.NewGuid()));

        Task<bool> Reserve(Guid tenant) => h.Db.Database.SqlQuery<bool>($"""
            SELECT cp6_warehouse_draft_v1.reserve_code({tenant},'legacy') AS "Value"
            """).SingleAsync();

        Task<string[]> Originals() => h.Db.Database.SqlQueryRaw<string>("""
            SELECT encode(sha256(convert_to(row_data::text,'UTF8')),'hex') AS "Value" FROM (
              SELECT to_jsonb(w) FROM cp6_warehouse_draft_v1.warehouses w
              UNION ALL SELECT to_jsonb(l) FROM cp6_location_draft_v1.locations l
              UNION ALL SELECT to_jsonb(o) FROM cp6_main_owner_v1.operations o
              UNION ALL SELECT to_jsonb(s) FROM public."Space_PutawayRecommendation" s
              UNION ALL SELECT to_jsonb(f) FROM cp6_warehouse_draft_v1.consumer_fences f
                WHERE table_name NOT IN ('Space_DispatchRecommendation','Space_LocationExternalBinding','Space_PutawayRecommendation')
              UNION ALL SELECT jsonb_build_array(oid, proacl) FROM pg_proc
                WHERE oid IN ('cp6_location_draft_v1.ready()'::regprocedure,'cp6_warehouse_draft_v1.reserve_code(uuid,text)'::regprocedure,
                              'cp6_warehouse_draft_v1.use_guard()'::regprocedure)
            ) originals(row_data) ORDER BY 1
            """).ToArrayAsync();
    }
}
