using System.Data;
using System.Data.Common;
using CP6.Core.EFDbContext;
using CP6.Core.Persistence;
using CP6.Core.Services.Space.Observability;
using CP6.Entity.DomainModels.Integration;
using CP6.Tests.DatabaseCompatibility;
using CP6.WebApi.BackgroundServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Backfill = CP6.WebApi.BackgroundServices.SpaceIntegrationEventOccurredAtUtcBackfill;

namespace CP6.Tests.Space;

[Collection(CoreBusinessRelationalCollection.Name)]
public sealed class SpaceIntegrationEventOccurredAtUtcPostgreSqlTests(CoreBusinessRelationalFixture database)
{
    private readonly Guid _tenant = Guid.NewGuid();
    private static readonly SpaceObservabilityOptions UtcOptions = new() { LegacyIntegrationEventTimeZoneId = "UTC" };

    [CoreBusinessFact]
    public async Task Two_connections_serialize_all_batches_under_session_app_lock()
    {
        await SeedAsync(Backfill.BatchSize + 1);
        var barrier = new FirstCommitBarrier();
        await using var first = database.CreateContext(_tenant, barrier);
        await using var second = database.CreateContext(_tenant);
        await first.Database.OpenConnectionAsync();
        await second.Database.OpenConnectionAsync();
        Assert.NotEqual(Backend(first), Backend(second));

        var firstRun = RunAsync(first);
        Task secondRun;
        try
        {
            // 第一批已提交，行锁全部释放。此时只有会话锁能阻止第二个实例处理最后一行。
            await barrier.Committed.Task.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Equal(1, await PendingAsync());
            Assert.False(await CanLockAsync());
            secondRun = RunAsync(second);
            await Task.Delay(TimeSpan.FromMilliseconds(500));
            Assert.False(firstRun.IsCompleted);
            Assert.False(secondRun.IsCompleted);
            Assert.Equal(1, await PendingAsync());
        }
        finally
        {
            barrier.Resume.TrySetResult();
        }
        await Task.WhenAll(firstRun, secondRun).WaitAsync(TimeSpan.FromSeconds(90));
        Assert.Equal(2, barrier.Commits);
        Assert.Equal(ConnectionState.Open, first.Database.GetDbConnection().State);
        Assert.True(await CanLockAsync());
        await AssertResultAsync(Backfill.BatchSize + 1);
    }

    [CoreBusinessFact]
    public async Task Invalid_time_zone_after_lock_releases_for_next_context()
    {
        await SeedAsync(1);
        await using var invalid = database.CreateContext(_tenant);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Backfill.RunAsync(invalid, new SpaceObservabilityOptions
            {
                LegacyIntegrationEventTimeZoneId = "Definitely/Not/A/TimeZone",
            }, NullLogger.Instance));
        Assert.Equal("SPACE_LEGACY_TIME_ZONE_INVALID", error.Message);
        Assert.Equal(ConnectionState.Closed, invalid.Database.GetDbConnection().State);
        Assert.True(await CanLockAsync());
        await using var valid = database.CreateContext(_tenant);
        await RunAsync(valid).WaitAsync(TimeSpan.FromSeconds(15));
        Assert.Equal(0, await PendingAsync());
        Assert.True(await CanLockAsync());
        await AssertResultAsync(1);
    }

    [CoreBusinessFact]
    public async Task Disconnected_session_releases_lock_and_rerun_finishes_only_pending_batch()
    {
        await SeedAsync(Backfill.BatchSize + 1);
        var barrier = new FirstCommitBarrier();
        await using var first = database.CreateContext(_tenant, barrier);
        await first.Database.OpenConnectionAsync();
        var pid = Backend(first);
        var firstRun = RunAsync(first);
        try
        {
            await barrier.Committed.Task.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.False(await CanLockAsync());
            // 只终止本用例在同一隔离库中持锁的物理会话。
            await using var probe = database.CreateContext(_tenant);
            var stopped = await probe.Database.SqlQuery<bool>($"""
                SELECT pg_terminate_backend(pid, 5000) AS "Value"
                FROM pg_catalog.pg_stat_activity
                WHERE pid = {pid} AND datname = current_database() AND usename = current_user
                """).SingleAsync();
            Assert.True(stopped);
            Assert.True(await CanLockAsync());
            Assert.Equal(1, await PendingAsync());
        }
        finally
        {
            barrier.Resume.TrySetResult();
        }
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => firstRun);
        Assert.Equal("SPACE_OCCURRED_AT_UTC_BACKFILL_FAILED", failure.Message);
        await using var retry = database.CreateContext(_tenant);
        await RunAsync(retry);
        await Backfill.RunAsync(retry, new SpaceObservabilityOptions(), NullLogger.Instance);
        await AssertResultAsync(Backfill.BatchSize + 1);
        Assert.True(await CanLockAsync());
    }

    private static int Backend(CP6Context db) => ((NpgsqlConnection)db.Database.GetDbConnection()).ProcessID;

    private static Task RunAsync(CP6Context db) => Backfill.RunAsync(db, UtcOptions, NullLogger.Instance);

    private async Task<bool> CanLockAsync()
    {
        await using var db = database.CreateContext(_tenant);
        await db.Database.OpenConnectionAsync();
        await using var handle = await DatabaseResourceLocks.TryAcquireSessionAsync(
            db.Database.GetDbConnection(), DatabaseProvider.PostgreSql, Backfill.LockResource, 0);
        return handle is not null;
    }

    private async Task<int> PendingAsync()
    {
        await using var db = database.CreateContext(_tenant);
        return await db.IntegrationEvents.CountAsync(x => x.SourceModule == "SPACE" && x.OccurredAtUtc == null);
    }

    private async Task SeedAsync(int count)
    {
        Assert.Equal(DatabaseProvider.PostgreSql, database.Database.Provider);
        await using var db = database.CreateContext(_tenant);
        var start = new DateTime(2026, 7, 25, 12, 0, 0, DateTimeKind.Unspecified);
        for (var i = 0; i <= count; i++)
        {
            var id = Guid.NewGuid();
            db.IntegrationEvents.Add(new IntegrationEvent
            {
                Id = id, TenantId = _tenant, SourceModule = i == count ? "ERP" : "SPACE", TargetModule = "WMS",
                HookName = i == count ? "ErpBridgeHook.OnTestAsync" : "SpaceBridgeHook.OnLocationPublishedAsync",
                SourceNo = $"LEG-{i:D4}", Status = IntegrationEventStatus.Failed, Attempts = 1,
                CorrelationId = Guid.NewGuid(), JobId = id, PublishAttemptId = Guid.NewGuid(),
                PayloadJson = "{}", Creator = "pg-test", CreateDate = start.AddMicroseconds(i),
            });
        }
        await db.SaveChangesAsync();
    }

    private async Task AssertResultAsync(int count)
    {
        await using var db = database.CreateContext(_tenant);
        var rows = await db.IntegrationEvents.AsNoTracking().Where(x => x.SourceModule == "SPACE").ToListAsync();
        Assert.Equal(count, rows.Count);
        Assert.Equal(count, rows.Select(x => x.Id).Distinct().Count());
        Assert.All(rows, row =>
        {
            Assert.NotNull(row.OccurredAtUtc);
            Assert.Equal(row.CreateDate.Ticks, row.OccurredAtUtc.Value.Ticks);
            Assert.Equal(DateTimeKind.Utc, row.OccurredAtUtc.Value.Kind);
        });
        Assert.Null((await db.IntegrationEvents.SingleAsync(x => x.SourceModule == "ERP")).OccurredAtUtc);
    }

    private sealed class FirstCommitBarrier : DbTransactionInterceptor
    {
        public TaskCompletionSource Committed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Commits { get; private set; }

        public override async Task TransactionCommittedAsync(
            DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            if (++Commits != 1) return;
            Committed.SetResult();
            await Resume.Task.WaitAsync(TimeSpan.FromSeconds(45), cancellationToken);
        }
    }
}
