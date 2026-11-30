using System.Diagnostics;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Plm;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Wp0512_source_readers_share_and_raw_writers_wait_or_precede_a_full_transaction_retry()
    {
        await using var h = await Seed();
        var key = Guid.NewGuid().ToString("N");
        var readerRole = "eng_read_" + key;
        var writerRole = "eng_write_" + key;
        var password = Guid.NewGuid().ToString("N");
        await h.Db.Database.ExecuteSqlRawAsync($"""
            CREATE ROLE {readerRole} LOGIN NOSUPERUSER NOBYPASSRLS PASSWORD '{password}';
            CREATE ROLE {writerRole} LOGIN NOSUPERUSER NOBYPASSRLS PASSWORD '{password}';
            GRANT USAGE ON SCHEMA main_bp TO {readerRole},{writerRole};
            GRANT SELECT ON main_bp.scopes TO {readerRole};
            GRANT INSERT(tenant_id,legal_entity_key,label,enabled,revision,norm_version,coverage_complete) ON main_bp.scopes TO {writerRole};
            GRANT SELECT(tenant_id) ON main_bp.use_writer_scopes TO {writerRole};
            GRANT USAGE ON SCHEMA cp6_engineering_baseline_v1 TO {readerRole};
            GRANT EXECUTE ON FUNCTION cp6_engineering_baseline_v1.hold_source(text) TO {readerRole};
            """);
        await using var reader = ReviewLoginContext(h, readerRole, password);
        await using var secondReader = ReviewLoginContext(h, readerRole, password);
        await using var writer = ReviewLoginContext(h, writerRole, password);
        await using var secondWriter = ReviewLoginContext(h, writerRole, password);
        async Task Hold(CP6Context connection)
        {
            await EngineeringBaselineSourceFenceV1.Begin(connection, default);
            Assert.True(await EngineeringBaselineSourceFenceV1.Hold(connection, "legal_scope", default));
        }
        Task<int> Insert(CP6Context connection, string entity) => connection.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO main_bp.scopes(tenant_id,legal_entity_key,label,enabled,revision,norm_version,coverage_complete)
            VALUES({h.Tenant},{entity},'模拟法人',true,1,'1',true)
            """);
        await using (var first = await reader.Database.BeginTransactionAsync())
        await using (var second = await secondReader.Database.BeginTransactionAsync())
        await using (var write = await writer.Database.BeginTransactionAsync())
        {
            await Hold(reader);
            await Hold(secondReader);
            var pid = await writer.Database.SqlQueryRaw<int>("SELECT pg_backend_pid() AS \"Value\"").SingleAsync();
            var waiting = Insert(writer, key);
            Task<bool> Waiting() => h.Db.Database.SqlQuery<bool>($"""
                SELECT EXISTS (SELECT FROM pg_locks WHERE pid={pid} AND NOT granted AND mode='RowExclusiveLock'
                    AND relation='cp6_engineering_baseline_v1.source_guard_legal_scope'::regclass) AS "Value"
                """).SingleAsync();
            try
            {
                var timeout = Stopwatch.StartNew();
                while (!await Waiting() && !waiting.IsCompleted && timeout.Elapsed < TimeSpan.FromSeconds(5))
                    await Task.Delay(20);
                Assert.True(await Waiting());
                await first.CommitAsync();
                Assert.True(await Waiting());
                await second.CommitAsync();
            }
            finally
            {
                if (reader.Database.CurrentTransaction != null) await first.RollbackAsync();
                if (secondReader.Database.CurrentTransaction != null) await second.RollbackAsync();
                Assert.Equal(1, await waiting);
            }
            await write.CommitAsync();
        }

        await using var preceding = await writer.Database.BeginTransactionAsync();
        var next = key + "-2";
        Assert.Equal(1, await Insert(writer, next));
        await using (var compatible = await secondWriter.Database.BeginTransactionAsync())
        {
            Assert.Equal(1, await Insert(secondWriter, key + "-3"));
            await compatible.CommitAsync();
        }
        var attempts = 0;
        var visible = await EngineeringIterationService.RetrySerialization(async () =>
        {
            ++attempts;
            await using var read = await reader.Database.BeginTransactionAsync();
            try
            {
                await Hold(reader);
                var found = await reader.Database.SqlQuery<bool>($"""
                    SELECT EXISTS(SELECT FROM main_bp.scopes WHERE tenant_id={h.Tenant} AND legal_entity_key={next}) AS "Value"
                    """).SingleAsync();
                await read.CommitAsync();
                return found;
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.SerializationFailure && attempts == 1)
            {
                await read.RollbackAsync();
                await preceding.CommitAsync();
                throw;
            }
        }, default);
        Assert.Equal(2, attempts);
        Assert.True(visible);
    }
}
