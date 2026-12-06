using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using CP6.Entity.DomainModels.Wms;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task LocationInitialization_forward_migration_preserves_each_original_direct_acl_and_group_membership()
    {
        var database=await server.CreateIsolatedDatabaseAsync("20261202162000_QualityPolicyLifecycleV1");
        await using var h=await SeedForDatabase(database);
        var legacy=await SeedMaster(h);
        var oldCommand=await NewWarehouseDraft(h);
        var warehouse=await WarehouseDrafts(h).CreateAsync(oldCommand);
        await EngineeringAction(h,"wms-warehouse","hierarchy-policy");
        var policy=await Hierarchy(h).SaveAsync(warehouse.WarehouseId,Policy());
        // 在前一版数据库按其正式协议提交合成历史原件，原生约束、触发器及延迟外键全开。
        var operation=Guid.NewGuid();
        var row=new Location{Id=Guid.NewGuid(),WarehouseCd=oldCommand.WarehouseCode,LocationCd="OLD-ZONE",LocationLevel=1,
            IsInitializationQuarantined=true,IsBlocked=true,IsPickable=false,Creator="price-owner"};
        LocationDraftResultV1 original;
        await using(var history=await h.Db.Database.BeginTransactionAsync())
        {
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_location_draft_v1.locations(tenant_id,id,warehouse_id,code_key,lifecycle,source_kind,
                initialization_state,provenance,legacy_provenance,business_revision,control_revision,policy_id,policy_revision,
                hierarchy_before,operation_id,actor_id,fence_capability) VALUES({h.Tenant},{row.Id},{warehouse.WarehouseId},
                'OLD-ZONE','DRAFT','MANUAL','QUARANTINED','MANUAL_CREATE','NEW_TECHNICAL_PLACEHOLDER',1,1,
                {policy.Reference.Id},1,1,{operation},{h.User},{LocationDraftOwnerV1.Capability})
                """);
            h.Db.Locations.Add(row);
            await h.Db.SaveChangesAsync();
            original=new(operation,warehouse.WarehouseId,row.Id,warehouse.SiteId,"1","2",OperationsAccessV1.MasterEtag(row));
            await new MainOwnerOperationJournalV1(h.Db).Store(LocationDraftOwnerV1.JournalOwner,LocationDraftOwnerV1.Contract,
                operation,h.User,MainOwnerOperationJournalV1.Encode(new{source="SIMULATED"}),original,[row.Id],new{source="SIMULATED"},default);
            await history.CommitAsync();
        }
        h.Db.ChangeTracker.Clear();
        var setup=await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_main_owner_v1.operations WHERE tenant_id={h.Tenant}
            """).SingleAsync();
        Assert.True(setup>=3);
        const string group="wp1001_originals";
        const string member="wp1001_member";
        const string master="wp1001_master";
        await h.Db.Database.ExecuteSqlRawAsync("""
            CREATE ROLE wp1001_originals NOLOGIN;
            CREATE ROLE wp1001_member LOGIN;
            CREATE ROLE wp1001_master NOLOGIN;
            CREATE ROLE wp1001_migration NOLOGIN;
            CREATE ROLE wp1001_ddl LOGIN;
            GRANT wp1001_migration TO wp1001_ddl;
            -- EF 先尝试 CREATE TABLE IF NOT EXISTS 迁移历史，再执行当前前滚。
            GRANT USAGE,CREATE ON SCHEMA public TO wp1001_migration;
            GRANT USAGE,CREATE ON SCHEMA cp6_location_draft_v1 TO wp1001_migration;
            ALTER TABLE cp6_location_draft_v1.locations OWNER TO wp1001_migration;
            ALTER FUNCTION cp6_location_draft_v1.original() OWNER TO wp1001_migration;
            ALTER FUNCTION cp6_location_draft_v1.protect() OWNER TO wp1001_migration;
            ALTER FUNCTION cp6_location_draft_v1.unscoped_use() OWNER TO wp1001_migration;
            ALTER TABLE public."__EFMigrationsHistory" OWNER TO wp1001_migration;
            GRANT SELECT("Id","TenantId","IsInitializationQuarantined") ON public."T_Location" TO wp1001_migration;
            GRANT TRIGGER ON public."T_WmsBin" TO wp1001_migration;
            GRANT wp1001_originals TO wp1001_member;
            GRANT USAGE ON SCHEMA cp6_location_draft_v1 TO wp1001_master,wp1001_originals;
            GRANT USAGE ON SCHEMA cp6_main_owner_v1 TO wp1001_originals,wp1001_migration;
            GRANT SELECT ON cp6_location_draft_v1.locations TO wp1001_master,wp1001_originals;
            GRANT SELECT,INSERT ON cp6_main_owner_v1.operations TO wp1001_originals;
            GRANT USAGE ON SCHEMA cp6_authentication_v1,cp6_platform_admin_guard_v1 TO wp1001_originals;
            GRANT EXECUTE ON FUNCTION cp6_authentication_v1.acquire(),cp6_platform_admin_guard_v1.acquire() TO wp1001_originals;
            GRANT SELECT,UPDATE(revision) ON cp6_platform_admin_guard_v1.root TO wp1001_originals;
            GRANT EXECUTE ON FUNCTION cp6_location_draft_v1.original(),cp6_location_draft_v1.protect(),cp6_location_draft_v1.unscoped_use() TO wp1001_originals;
            """);
        string[] tables=["public.\"T_Location\"","public.\"T_Warehouse\"","cp6_location_draft_v1.locations",
            "cp6_warehouse_draft_v1.warehouses","cp6_location_hierarchy_v1.heads","cp6_location_hierarchy_v1.versions",
            "cp6_main_owner_v1.operations"];
        async Task<Dictionary<string,string[]>> Originals()
        {
            var result=new Dictionary<string,string[]>();
            foreach(var table in tables)
            {
                var rows=await h.Db.Database.SqlQueryRaw<string>($"SELECT to_jsonb(t)::text AS \"Value\" FROM {table} t ORDER BY to_jsonb(t)::text COLLATE \"C\"").ToArrayAsync();
                Assert.NotEmpty(rows);
                result[table]=rows.Select(x=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(x)))).ToArray();
            }
            result["acl"]=await h.Db.Database.SqlQueryRaw<string>("""
                SELECT entry AS "Value" FROM (
                  SELECT c.oid::regclass::text||'/'||p.grantee::text||'/'||p.privilege_type entry
                  FROM pg_class c CROSS JOIN LATERAL aclexplode(COALESCE(c.relacl,acldefault('r',c.relowner))) p
                  WHERE c.oid IN ('cp6_location_draft_v1.locations'::regclass,'cp6_main_owner_v1.operations'::regclass)
                  UNION ALL SELECT f.oid::regprocedure::text||'/'||p.grantee::text||'/'||p.privilege_type
                  FROM pg_proc f CROSS JOIN LATERAL aclexplode(COALESCE(f.proacl,acldefault('f',f.proowner))) p
                  WHERE f.oid IN ('cp6_location_draft_v1.original()'::regprocedure,'cp6_location_draft_v1.protect()'::regprocedure,
                    'cp6_location_draft_v1.unscoped_use()'::regprocedure)
                ) x ORDER BY entry COLLATE "C"
                """).ToArrayAsync();
            return result;
        }
        var before=await Originals();
        await h.Db.Database.OpenConnectionAsync();
        try
        {
            await h.Db.Database.ExecuteSqlRawAsync("SET ROLE wp1001_ddl");
            var least=await h.Db.Database.SqlQueryRaw<bool>("""
                SELECT current_user='wp1001_ddl' AND NOT has_table_privilege(current_user,'public."T_Location"','UPDATE')
                  AND NOT has_table_privilege(current_user,'public."T_WmsBin"','INSERT')
                  AND NOT has_table_privilege(current_user,'cp6_main_owner_v1.operations','INSERT') AS "Value"
                """).SingleAsync();
            Assert.True(least);
            // 此受限身份仅负责库位前滚。前后其他模块的迁移由测试建库身份运行。
            await h.Db.GetService<IMigrator>().MigrateAsync("20261203010000_LocationInitializationV1");
        }
        finally
        {
            await h.Db.Database.ExecuteSqlRawAsync("RESET ROLE");
            await h.Db.Database.CloseConnectionAsync();
        }
        await h.Db.Database.MigrateAsync();
        var after=await Originals();
        foreach(var key in before.Keys)Assert.Equal(before[key],after[key]);
        var memberId=await h.Db.Database.SqlQueryRaw<long>("SELECT 'wp1001_member'::regrole::oid::bigint AS \"Value\"").SingleAsync();
        Assert.DoesNotContain(after["acl"],x=>x.Contains("/0/")||x.Contains($"/{memberId}/"));
        async Task<string[]> FunctionAcl(string function) => await h.Db.Database.SqlQuery<string>($"""
            SELECT x.grantee::text||'/'||x.privilege_type||'/'||x.is_grantable AS "Value"
            FROM pg_proc p CROSS JOIN LATERAL aclexplode(COALESCE(p.proacl,acldefault('f',p.proowner))) x
            WHERE p.oid=to_regprocedure({function}) ORDER BY x.grantee,x.privilege_type
            """).ToArrayAsync();
        var newAcl=await FunctionAcl("cp6_location_draft_v1.bin_use()");
        Assert.Equal(await FunctionAcl("cp6_location_draft_v1.unscoped_use()"),newAcl);
        var newOwner=await h.Db.Database.SqlQueryRaw<string>("""
            SELECT pg_get_userbyid(proowner)::text AS "Value" FROM pg_proc WHERE oid='cp6_location_draft_v1.bin_use()'::regprocedure
            """).SingleAsync();
        Assert.Equal("wp1001_migration",newOwner);
        Assert.DoesNotContain(newAcl,x=>x.StartsWith("0/")||x.StartsWith($"{memberId}/"));
        async Task<bool> CanExecute(string role) => await h.Db.Database.SqlQuery<bool>($"""
            SELECT has_function_privilege({role},'cp6_location_draft_v1.bin_use()','EXECUTE') AS "Value"
            """).SingleAsync();
        Assert.True(await CanExecute(member));
        Assert.False(await CanExecute(master));
        async Task<bool> Has(string role,string relation,string privilege) =>
            await h.Db.Database.SqlQuery<bool>($"SELECT has_table_privilege({role},{relation},{privilege}) AS \"Value\"").SingleAsync();
        Assert.True(await Has(master,"cp6_location_draft_v1.locations","SELECT"));
        Assert.False(await Has(master,"cp6_main_owner_v1.operations","SELECT"));
        Assert.True(await Has(group,"cp6_main_owner_v1.operations","INSERT"));
        await using(var tx=await h.Db.Database.BeginTransactionAsync())
        {
            await h.Db.Database.ExecuteSqlRawAsync("SET LOCAL ROLE wp1001_member");
            var journal=new MainOwnerOperationJournalV1(h.Db);
            var k=Guid.NewGuid();
            await journal.Store("SIMULATED.WP1001","SIMULATED/1",k,h.User,null,new{state="CLOSED"},[],new{source="SIMULATED"},default);
            Assert.Equal("CLOSED",(await journal.Read("SIMULATED.WP1001",k,default))!.State);
            await tx.RollbackAsync();
        }
        await h.Db.Database.ExecuteSqlRawAsync("REVOKE wp1001_originals FROM wp1001_member");
        Assert.False(await CanExecute(member));
        Assert.False(await Has(member,"cp6_main_owner_v1.operations","SELECT"));
        Assert.False(await Has(member,"cp6_main_owner_v1.operations","INSERT"));
        Assert.Equal(original,(await LocationDrafts(h).OperationAsync(warehouse.WarehouseId,operation)).Result);
        Assert.True(await h.Db.Locations.AnyAsync(x=>x.Id==legacy.location));
        await File.WriteAllTextAsync(Path.Combine(Environment.GetEnvironmentVariable("CP6_PERMISSION_PG_ROOT")!,"migration-originals.json"),
            JsonSerializer.Serialize(new{before,after,newAcl,newOwner,migrationInvoker="wp1001_ddl",ordinaryGroupReadWrite=true,memberRevoked=true,publicAndMemberDirectGrants=0}));
    }
}
