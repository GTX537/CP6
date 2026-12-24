using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Legacy_reservation_gate_forward_preserves_stock_and_only_grants_existing_direct_writers()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261223140000_ReportAnalyticsActionsV1");
        await using var h = await SeedForDatabase(database);
        await SeedInventory(h);
        await using var connection = await server.LocalCluster.OpenOwnerAsync(database);
        var suffix = Guid.NewGuid().ToString("N")[..12];
        var writer = "move_writer_" + suffix;
        var member = "move_member_" + suffix;
        var reader = "move_reader_" + suffix;
        var partial = "move_partial_" + suffix;
        const string gate = "cp6_stock_move_v1.has_reservation_pool(uuid,uuid)";
        async Task Sql(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }
        async Task<T> Scalar<T>(string sql)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            return Assert.IsType<T>(await command.ExecuteScalarAsync());
        }

        // 复原前一版移库安装器的直接 ACL 和更新策略，成员及不完整角色不能获得持久副本。
        await Sql($"""
            CREATE ROLE {writer} LOGIN;
            CREATE ROLE {member} LOGIN;
            CREATE ROLE {reader} LOGIN;
            CREATE ROLE {partial} LOGIN;
            GRANT {writer} TO {member};
            GRANT USAGE ON SCHEMA public,cp6_stock_move_v1 TO {writer},{reader},{partial};
            GRANT SELECT ON public."T_Stock" TO {writer},{reader};
            GRANT EXECUTE ON FUNCTION cp6_stock_move_v1.has_pending_purchase_pool(uuid,uuid[],pg_snapshot)
              TO {writer},{reader},{partial};
            CREATE POLICY cp6_stock_movement_update_v1 ON public."T_Stock" FOR UPDATE TO {writer},{member},{partial} USING (false);
            ALTER DEFAULT PRIVILEGES IN SCHEMA cp6_stock_move_v1 GRANT EXECUTE ON FUNCTIONS TO PUBLIC,{member},{reader},{partial};
            """);
        const string stock = """
            SELECT jsonb_object_agg("Id",encode(sha256(convert_to(to_jsonb(s)::text,'UTF8')),'hex'))::text
            FROM public."T_Stock" s
            """;
        var before = await Scalar<string>(stock);
        await h.Db.Database.MigrateAsync();
        Assert.Equal(before, await Scalar<string>(stock));
        Assert.True(await Scalar<bool>($"""
            SELECT p.prosecdef AND p.proconfig=ARRAY['search_path=pg_catalog, pg_temp'] AND p.prorettype='boolean'::regtype
              AND (SELECT array_agg(a.grantee) FROM aclexplode(p.proacl) a WHERE a.grantee<>p.proowner)
                  = ARRAY['{writer}'::regrole::oid]
            FROM pg_proc p WHERE p.oid='{gate}'::regprocedure
            """));
        Assert.True(await Scalar<bool>($"SELECT has_function_privilege('{member}','{gate}','EXECUTE')"));
        await Sql($"REVOKE {writer} FROM {member}");
        Assert.False(await Scalar<bool>($"SELECT has_function_privilege('{member}','{gate}','EXECUTE')"));
    }
}
