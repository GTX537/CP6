using System.Diagnostics;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Wp0512_source_functions_use_the_installed_catalog_and_guard_with_a_same_named_temp_table()
    {
        await using var h = await Seed();
        var role = "eng_temp_" + Guid.NewGuid().ToString("N");
        var password = Guid.NewGuid().ToString("N");
        await h.Db.Database.ExecuteSqlRawAsync($"""
            CREATE ROLE {role} LOGIN NOSUPERUSER NOBYPASSRLS PASSWORD '{password}';
            GRANT USAGE ON SCHEMA cp6_engineering_baseline_v1,main_bp TO {role};
            GRANT EXECUTE ON FUNCTION cp6_engineering_baseline_v1.hold_source(text) TO {role};
            GRANT INSERT(tenant_id,legal_entity_key,label,enabled,revision,norm_version,coverage_complete) ON main_bp.scopes TO {role};
            GRANT SELECT(tenant_id) ON main_bp.use_writer_scopes TO {role};
            """);
        await using var caller = ReviewLoginContext(h, role, password);
        await using var tx = await caller.Database.BeginTransactionAsync();
        Assert.Equal(2, await caller.Database.SqlQueryRaw<int>("""
            SELECT count(*)::int AS "Value" FROM pg_catalog.pg_proc
            WHERE oid IN ('cp6_engineering_baseline_v1.hold_source(text)'::pg_catalog.regprocedure,
                          'cp6_engineering_baseline_v1.source_before_write()'::pg_catalog.regprocedure)
              AND prosecdef AND proconfig = ARRAY['search_path=pg_catalog, pg_temp']
              AND (proname <> 'hold_source' OR prosrc LIKE '%FROM pg_catalog.pg_trigger %')
            """).SingleAsync());
        await caller.Database.ExecuteSqlRawAsync("CREATE TEMP TABLE source_guard_legal_scope (marker int) ON COMMIT DROP");
        await caller.Database.ExecuteSqlRawAsync("SELECT cp6_engineering_baseline_v1.hold_source('legal_scope')");
        var key = Guid.NewGuid().ToString("N");
        await caller.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO main_bp.scopes(tenant_id,legal_entity_key,label,enabled,revision,norm_version,coverage_complete)
            VALUES({h.Tenant},{key},'模拟主体',true,1,'1',true)
            """);
        Assert.Equal(2, await caller.Database.SqlQueryRaw<int>("""
            SELECT count(*)::int AS "Value" FROM pg_catalog.pg_locks
            WHERE pid=pg_catalog.pg_backend_pid() AND granted AND mode IN ('ShareLock','RowExclusiveLock')
              AND relation='cp6_engineering_baseline_v1.source_guard_legal_scope'::pg_catalog.regclass
            """).SingleAsync());
        await tx.RollbackAsync();
    }

    [TenantManagementPostgresTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Wp0512_routing_source_checks_store_before_missing_object(bool baseline)
    {
        await using var h = await Seed();
        var parent = await RoutingParent(h);
        var reference = new EngineeringSourceRefV1(EngineeringRoutingValuesV1.Owner, Guid.NewGuid(), "1", new string('a', 64));
        var authority = RoutingAuthority(h);
        var owner = new EngineeringRoutingOwnerV1(h.Db, authority);
        var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            authority.ExecuteAsync(OperationsOwnerV1.EngineeringRouting, "query", false, async (access, ct) =>
            {
                // 本次事务结束时回滚模拟的就绪故障。
                await h.Db.Database.ExecuteSqlRawAsync("ALTER TABLE cp6_engineering_routing_v1.versions DISABLE TRIGGER routing_validate", ct);
                if (baseline) await EngineeringBaselineSourceFenceV1.Begin(h.Db, ct);
                return await owner.Source(access, reference, parent.Reference.Id, parent.Draft.ProductRef, false, ct);
            }));
        Assert.Equal(("ROUTING_STORE_UNAVAILABLE", 503), (error.Message, error.Status));
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0512_revision_zero_row_CAS_is_decided_by_the_frozen_successor_only()
    {
        var hook = new ToolAssociationSqlHook();
        await using var h = await Seed(hook);
        var before = await BomParent(h);
        foreach (var successor in new[] { false, true })
        {
            await using var transaction = await h.Db.Database.BeginTransactionAsync();
            if (successor) await EngineeringBaselineSourceFenceV1.Begin(h.Db, default);
            var store = new EngineeringRevisionStoreV1(h.Db);
            await store.Fence(true, default);
            var sawUpdate = false;
            var beforeInsert = new IOException("记录普通修订进入下一步");
            hook.Before = command =>
            {
                if (command.CommandText.StartsWith("UPDATE cp6_engineering_revision_v1.heads", StringComparison.Ordinal))
                {
                    command.CommandText += " AND FALSE";
                    sawUpdate = true;
                }
                if (command.CommandText.StartsWith("INSERT INTO cp6_engineering_revision_v1.working_versions", StringComparison.Ordinal))
                    throw beforeInsert;
                return Task.CompletedTask;
            };
            try
            {
                var error = await Record.ExceptionAsync(() => store.Append(before.Reference.Id, h.User, before.Draft, "确认语义",
                    long.Parse(before.Reference.Version), before.Etag, null, null, null, default, allowFrozenSuccessor: successor));
                Assert.True(sawUpdate);
                if (successor)
                {
                    var conflict = Assert.IsType<OrderPriceCorrectionException>(error);
                    Assert.Equal(("ENGINEERING_WORKING_VERSION_CHANGED", 412), (conflict.Message, conflict.Status));
                }
                else Assert.Same(beforeInsert, error);
            }
            finally
            {
                hook.Before = null;
                await transaction.RollbackAsync();
            }
        }
    }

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
