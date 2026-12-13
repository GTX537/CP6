using System.Data;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Entity.DomainModels.Mes;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Wp0804_engineering_reader_with_shared_journal_cannot_write_release_tables()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261129211500_FinanceMasterProfessionalVersions");
        await using var h = await SeedForDatabase(database);
        var role = "wp0804_engineering_" + Guid.NewGuid().ToString("N");
        await using var connection = await server.LocalCluster.OpenOwnerAsync(database);
        async Task Execute(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }

        // 沿用 WP05-12 的工单读取、共用日志写入与工程原件写入组合。
        await Execute($"""
            CREATE ROLE {role} NOSUPERUSER NOBYPASSRLS;
            DO $$ DECLARE ns text; BEGIN
              FOR ns IN SELECT nspname FROM pg_namespace WHERE nspname='public' OR left(nspname,4)='cp6_' LOOP
                EXECUTE format('GRANT USAGE ON SCHEMA %I TO {role}',ns);
                EXECUTE format('GRANT SELECT ON ALL TABLES IN SCHEMA %I TO {role}',ns);
              END LOOP;
            END $$;
            GRANT UPDATE(revision) ON cp6_platform_admin_guard_v1.root TO {role};
            GRANT UPDATE(epoch) ON cp6_scope_authorization_v1.fences TO {role};
            GRANT INSERT ON cp6_main_owner_v1.operations,cp6_engineering_baseline_v1.baselines,
              cp6_engineering_baseline_v1.members,cp6_engineering_baseline_v1.intents,cp6_engineering_baseline_v1.successors TO {role};
            """);
        var graph = OperationsOwnerV1.GraphTableNames(h.Db, OperationsOwnerV1.EngineeringBaseline, true);
        foreach (var table in graph.Business.Concat(graph.Masters).Distinct())
            await Execute($"GRANT MAINTAIN ON TABLE {table} TO {role}");

        async Task<string[]> Grants(string stage)
        {
            var rows = await h.Db.Database.SqlQuery<string>($"""
                SELECT t.name || ':' || coalesce(
                    (SELECT string_agg(a.privilege_type, ',' ORDER BY a.privilege_type)
                       FROM aclexplode(c.relacl) a WHERE a.grantee={role}::regrole),'-')
                    || ':' || coalesce(has_table_privilege({role}::name,c.oid,'SELECT')::text,'-')
                    || ':' || coalesce(has_table_privilege({role}::name,c.oid,'INSERT')::text,'-') AS "Value"
                FROM (VALUES ('handoffs'),('copy_applications')) t(name)
                LEFT JOIN pg_catalog.pg_class c ON c.oid=to_regclass('cp6_mes_work_order_release_v1.' || t.name)
                ORDER BY t.name
                """).ToArrayAsync();
            output.WriteLine($"{stage} 表、直接权限、有效 SELECT、有效 INSERT 为 {string.Join(" / ", rows)}");
            return rows;
        }

        Assert.Equal(["copy_applications:-:-:-", "handoffs:-:-:-"], await Grants("旧库"));
        await h.Db.Database.MigrateAsync("20261212015000_EstimateCalculationV2");
        Assert.Equal(["copy_applications:-:-:-", "handoffs:-:-:-"], await Grants("下达迁移前"));
        await h.Db.Database.MigrateAsync();
        var after = await Grants("前滚后");
        Assert.Equal(["copy_applications:SELECT:true:false", "handoffs:SELECT:true:false"], after);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0804_forward_keeps_old_rows_and_derives_original_direct_grants()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261212002000_ResourceFactV1");
        await using var h = await SeedForDatabase(database);
        var legacy = Guid.NewGuid();
        var controlled = Guid.NewGuid();
        h.Db.WorkOrders.AddRange(new WorkOrder { Id = legacy, WorkOrderNo = "LEGACY-0804", ProductCd = "P" },
            new WorkOrder { Id = controlled, WorkOrderNo = "MANAGED-0804", ProductCd = "P" });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();

        await using var owner = await server.LocalCluster.OpenOwnerAsync(database);
        var stem = "wp0804_" + Guid.NewGuid().ToString("N")[..12];
        var writer = stem + "_writer";
        var member = stem + "_member";
        var legacyWriter = stem + "_legacy";
        await Execute($"""
            CREATE ROLE {writer};
            CREATE ROLE {member} LOGIN;
            CREATE ROLE {legacyWriter};
            GRANT {writer} TO {member};
            GRANT USAGE ON SCHEMA public,cp6_main_owner_v1 TO {writer};
            GRANT SELECT,UPDATE ON public."T_WorkOrder" TO {writer};
            GRANT SELECT,INSERT ON cp6_main_owner_v1.operations TO {writer};
            GRANT USAGE ON SCHEMA public,cp6_storage_core,cp6_scheduling_v1 TO {legacyWriter};
            GRANT USAGE ON SEQUENCE cp6_storage_core.rowversion_v1 TO {legacyWriter};
            GRANT SELECT ON cp6_scheduling_v1.openings TO {legacyWriter};
            GRANT SELECT,UPDATE ON public."T_WorkOrder" TO {legacyWriter};
            ALTER DEFAULT PRIVILEGES GRANT USAGE ON SCHEMAS TO {member};
            ALTER DEFAULT PRIVILEGES GRANT SELECT ON TABLES TO {member};
            ALTER DEFAULT PRIVILEGES GRANT EXECUTE ON FUNCTIONS TO {member};
            """);

        string OriginalRowsSql() => $"""
            SELECT encode(sha256(convert_to(jsonb_agg(to_jsonb(w) ORDER BY "Id")::text,'UTF8')),'hex')
            FROM public."T_WorkOrder" w WHERE "Id" IN ('{legacy:D}','{controlled:D}')
            """;
        var before = await Scalar<string>(OriginalRowsSql());
        await h.Db.Database.MigrateAsync();
        Assert.Equal(before, await Scalar<string>(OriginalRowsSql()));
        Assert.True(await Scalar<bool>($"""
            SELECT NOT EXISTS(SELECT FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) a
                WHERE n.oid='cp6_mes_work_order_release_v1'::regnamespace AND a.grantee IN (0,'{member}'::regrole))
             AND NOT EXISTS(SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                WHERE c.relnamespace='cp6_mes_work_order_release_v1'::regnamespace AND a.grantee IN (0,'{member}'::regrole))
             AND NOT EXISTS(SELECT FROM pg_proc p CROSS JOIN LATERAL aclexplode(p.proacl) a
                WHERE p.pronamespace='cp6_mes_work_order_release_v1'::regnamespace AND a.grantee IN (0,'{member}'::regrole))
             AND NOT has_schema_privilege('{legacyWriter}','cp6_mes_work_order_release_v1','USAGE')
            """));

        // 模拟登录映射只在此隔离库使用，迁移仍调用部署使用的可信映射函数。
        await Execute($"""
            CREATE SCHEMA cp6_tenancy_v1;
            CREATE FUNCTION cp6_tenancy_v1.current_tenant_id() RETURNS uuid LANGUAGE sql
            SET search_path=pg_catalog AS $mapping$
                SELECT CASE WHEN session_user='{member}' THEN '{h.Tenant:D}'::uuid END
            $mapping$;
            REVOKE ALL ON FUNCTION cp6_tenancy_v1.current_tenant_id() FROM PUBLIC;
            SET SESSION AUTHORIZATION {member};
            """);
        try
        {
            string Append(Guid tenant) => $"""
                INSERT INTO cp6_mes_work_order_release_v1.handoffs(tenant_id,root_id,operation_id,snapshot_id,target,kind)
                VALUES ('{tenant:D}','{controlled:D}',gen_random_uuid(),gen_random_uuid(),'EXEC','RELEASED')
                """;
            await Execute(Append(h.Tenant));
            Assert.Equal(1L, await Scalar<long>("SELECT count(*) FROM cp6_mes_work_order_release_v1.handoffs"));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege,
                (await Assert.ThrowsAsync<PostgresException>(() => Execute(Append(Guid.NewGuid())))).SqlState);
        }
        finally { await Execute("RESET SESSION AUTHORIZATION"); }
        await Execute($"REVOKE {writer} FROM {member}");
        Assert.False(await Scalar<bool>($"SELECT has_table_privilege('{member}','cp6_mes_work_order_release_v1.handoffs','SELECT')"));

        await using (var tx = await h.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
        {
            // 只模拟已登记的边界标记。真实下达写原件由组合用例验证。
            var journal = new MainOwnerOperationJournalV1(h.Db);
            await journal.Store(WorkOrderReleaseOwnerV1.RootJournal, WorkOrderReleaseOwnerV1.RootJournal, controlled, h.User,
                MainOwnerOperationJournalV1.Encode(controlled), Guid.NewGuid(), [controlled], new { simulated = true }, default);
            await tx.CommitAsync();
        }

        await Execute($"SET ROLE {legacyWriter}");
        try
        {
            await Execute($"UPDATE public.\"T_WorkOrder\" SET \"Status\"=2 WHERE \"Id\"='{legacy:D}'");
            var denied = await Assert.ThrowsAsync<PostgresException>(() =>
                Execute($"UPDATE public.\"T_WorkOrder\" SET \"Status\"=2 WHERE \"Id\"='{controlled:D}'"));
            Assert.Equal("mes_work_order_current_admission", denied.ConstraintName);
        }
        finally { await Execute("RESET ROLE"); }

        async Task Execute(string sql)
        {
            await using var command = new NpgsqlCommand(sql, owner);
            await command.ExecuteNonQueryAsync();
        }

        async Task<T> Scalar<T>(string sql)
        {
            await using var command = new NpgsqlCommand(sql, owner);
            return (T)(await command.ExecuteScalarAsync())!;
        }
    }
}
