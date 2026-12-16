using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static CP6.Tests.CurrentPermissionPostgresFixture;

namespace CP6.Tests;

[Collection("CurrentPermissionPostgres")]
public sealed class OwnedChildPoolTests(CurrentPermissionPostgresFixture server)
{
    private string Connection()
    {
        using var db = server.Context(Guid.NewGuid(), Database);
        return db.Database.GetConnectionString()!;
    }

    [CurrentPermissionPostgresFact]
    public async Task Reborrow_resets_role_path_tenant_temp_table_and_lock_and_rolls_back_open_transaction()
    {
        var pool = new OwnedChildPool(Connection());
        await using var source = NpgsqlDataSource.Create(pool.ConnectionString);
        await using var observer = await server.OpenOwnerAsync();
        var table = "public.probe_" + Guid.NewGuid().ToString("N");
        await Sql(observer, $"CREATE TABLE {table} (id int)");
        try
        {
            int pid;
            await using (var dirty = await source.OpenConnectionAsync())
            {
                pid = dirty.ProcessID;
                await Sql(dirty, """
                    SET search_path = pg_catalog;
                    SET cp6.tenant_id = 'tenant-a';
                    SET app.tenant_id = 'tenant-a';
                    CREATE TEMP TABLE cp6_probe_temp(id int);
                    SELECT pg_advisory_lock(226, pg_backend_pid());
                    SET ROLE pg_read_all_data;
                    """);
                Assert.Equal("pg_read_all_data", await Scalar(dirty, "SELECT current_user"));
                await using var tx = await dirty.BeginTransactionAsync();
                await Sql(dirty, $"SET LOCAL ROLE NONE; INSERT INTO {table} VALUES (1)");
                await dirty.CloseAsync();
            }

            await using (var next = await source.OpenConnectionAsync())
            {
                Assert.Equal(pid, next.ProcessID);
                Assert.Equal("public", await Scalar(next, "SHOW search_path"));
                Assert.Equal(true, await Scalar(next, "SELECT current_user = session_user"));
                Assert.Equal("", await Scalar(next, "SELECT coalesce(current_setting('cp6.tenant_id', true), '')"));
                Assert.Equal("", await Scalar(next, "SELECT coalesce(current_setting('app.tenant_id', true), '')"));
                Assert.Equal(true, await Scalar(next, "SELECT to_regclass('pg_temp.cp6_probe_temp') IS NULL"));
                Assert.Equal(0L, await Scalar(next, "SELECT count(*) FROM pg_locks WHERE pid=pg_backend_pid() AND locktype='advisory'"));
                Assert.Equal(0L, await Scalar(next, $"SELECT count(*) FROM {table}"));
            }
            source.Clear();
            await pool.WaitForDrainAsync();
        }
        finally { await Sql(observer, $"DROP TABLE {table}"); }
    }

    [CurrentPermissionPostgresFact]
    public async Task Cancelled_command_can_be_reborrowed_and_a_disconnected_backend_is_replaced()
    {
        var pool = new OwnedChildPool(Connection());
        await using var source = NpgsqlDataSource.Create(pool.ConnectionString);
        await using var observer = await server.OpenOwnerAsync();
        int pid;
        await using (var busy = await source.OpenConnectionAsync())
        {
            pid = busy.ProcessID;
            Assert.NotEqual(observer.ProcessID, pid);
            using var cancel = new CancellationTokenSource();
            var sleep = Sql(busy, "SELECT pg_sleep(20)", cancel.Token);
            try
            {
                await OwnedTestTimeout.WaitForDatabaseAsync(async ct => (bool)(await Scalar(observer,
                    $"SELECT EXISTS(SELECT FROM pg_stat_activity WHERE pid={pid} AND wait_event='PgSleep')", ct))!,
                    "池化查询进入等待", sleep);
            }
            finally { cancel.Cancel(); }
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sleep);
        }
        await using (var next = await source.OpenConnectionAsync())
        {
            Assert.Equal(pid, await Scalar(next, "SELECT pg_backend_pid()"));
            Assert.Equal(true, await Scalar(observer, $"SELECT pg_terminate_backend({pid}, 5000)"));
            await Assert.ThrowsAnyAsync<NpgsqlException>(() => Scalar(next, "SELECT 1"));
        }
        await using var replacement = await source.OpenConnectionAsync();
        Assert.NotEqual(pid, replacement.ProcessID);
        Assert.Equal(1, await Scalar(replacement, "SELECT 1"));
    }

    [CurrentPermissionPostgresFact]
    public async Task Each_instance_has_an_independent_bounded_pool_with_room_for_an_observer()
    {
        var connection = Connection();
        var pool = new OwnedChildPool(connection);
        var other = new OwnedChildPool(connection);
        await using var first = NpgsqlDataSource.Create(pool.ConnectionString);
        await using var second = NpgsqlDataSource.Create(other.ConnectionString);
        var held = new List<NpgsqlConnection>();
        try
        {
            for (var i = 0; i < OwnedChildPool.Capacity; i++) held.Add(await first.OpenConnectionAsync());
            using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(250));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            {
                await using var unexpected = await first.OpenConnectionAsync(cancel.Token);
            });
            await using var independent = await second.OpenConnectionAsync();
            await using var observer = await server.OpenOwnerAsync();
            Assert.Equal(held.Count + 2, held.Append(independent).Append(observer).Select(c => c.ProcessID).Distinct().Count());
            Assert.True(2 * OwnedChildPool.Capacity + 1 < (int)(await Scalar(observer, "SELECT current_setting('max_connections')::int"))!);
            Assert.NotEqual(await Scalar(independent, "SHOW application_name"), await Scalar(held[0], "SHOW application_name"));
        }
        finally { foreach (var connectionToReturn in held) await connectionToReturn.DisposeAsync(); }
        first.Clear();
        await pool.WaitForDrainAsync();
    }

    [CurrentPermissionPostgresFact]
    public async Task Retired_instance_cannot_keep_old_credentials_alive_across_rotation()
    {
        await using var owner = await server.OpenOwnerAsync();
        var role = "probe_" + Guid.NewGuid().ToString("N");
        var settings = new NpgsqlConnectionStringBuilder(Connection())
        {
            Username = role, Password = Convert.ToHexString(RandomNumberGenerator.GetBytes(32))
        };
        await Sql(owner, $"CREATE ROLE {role} LOGIN PASSWORD '{settings.Password}'");
        try
        {
            var old = new OwnedChildPool(settings.ConnectionString);
            await using var source = NpgsqlDataSource.Create(old.ConnectionString);
            await using (var first = await source.OpenConnectionAsync())
                Assert.Equal(role, await Scalar(first, "SELECT current_user"));
            source.Clear();
            await old.WaitForDrainAsync();
            settings.Password = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            await Sql(owner, $"ALTER ROLE {role} PASSWORD '{settings.Password}'");
            var denied = await Assert.ThrowsAsync<PostgresException>(async () =>
            {
                await using var unexpected = await source.OpenConnectionAsync();
            });
            Assert.Equal(PostgresErrorCodes.InvalidPassword, denied.SqlState);
            var current = new OwnedChildPool(settings.ConnectionString);
            await using var updated = NpgsqlDataSource.Create(current.ConnectionString);
            await using var fresh = await updated.OpenConnectionAsync();
            Assert.Equal(role, await Scalar(fresh, "SELECT current_user"));
        }
        finally { await Sql(owner, $"DROP ROLE {role}"); }
    }
}
