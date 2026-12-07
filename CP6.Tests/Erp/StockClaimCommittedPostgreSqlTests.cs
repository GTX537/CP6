using System.Data.Common;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CP6.Tests.Erp;

[Collection("TenantManagementPostgres")]
public sealed class StockClaimCommittedPostgreSqlTests(TenantManagementPostgresFixture server)
{
    [CurrentPermissionPostgresFact]
    public async Task StockClaim_same_transaction_savepoint_does_not_publish_a_revision()
    {
        var tenant = new TenantContext { CurrentTenantId = Guid.NewGuid() };
        await using var writer = server.Context(tenant);
        await using var observer = server.Context(tenant);
        await using var transaction = await writer.Database.BeginTransactionAsync();
        await transaction.CreateSavepointAsync("claim");
        var claim = Guid.NewGuid();
        await AddGrant(writer, claim);

        Assert.Equal(0L, await StockQuantityControlV1.CurrentRevision(writer, claim, default));
        Assert.Equal(0L, await StockQuantityControlV1.CurrentRevision(observer, claim, default));
        await transaction.ReleaseSavepointAsync("claim");
        Assert.Equal(0L, await StockQuantityControlV1.CurrentRevision(writer, claim, default));

        await transaction.CommitAsync();
        Assert.Equal(1L, await StockQuantityControlV1.CurrentRevision(observer, claim, default));
        Assert.Equal(1L, await StockQuantityControlV1.CurrentRevision(writer, claim, default));
    }

    [CurrentPermissionPostgresFact]
    public async Task StockClaim_cut_issued_before_commit_excludes_late_grant()
    {
        var tenant = new TenantContext { CurrentTenantId = Guid.NewGuid() };
        await using var writer = server.Context(tenant);
        await using var observer = server.Context(tenant);
        await using var transaction = await writer.Database.BeginTransactionAsync();
        var claim = Guid.NewGuid();
        await AddGrant(writer, claim);
        var before = await StockCommittedCutV1.Capture(observer, default);

        await transaction.CommitAsync();
        Assert.Equal(0L, await StockQuantityControlV1.CurrentRevision(observer, claim, default, before));
        var after = await StockCommittedCutV1.Capture(observer, default);
        Assert.Equal(1L, await StockQuantityControlV1.CurrentRevision(observer, claim, default, after));
    }

    [CurrentPermissionPostgresFact]
    public async Task StockClaim_restriction_union_counts_overlap_once_and_gaps_stay_unknown()
    {
        await using var db = server.Context(new TenantContext { CurrentTenantId = Guid.NewGuid() });
        var cut = await StockCommittedCutV1.Capture(db, default);
        var question = new StockAvailabilityQuestionV1(Guid.NewGuid(), "RESERVE", "PRODUCTION");
        var root = Guid.NewGuid();
        ReturnStockSpanV1 Span(string start, string end) => new(root, start, end);
        var fixture = new FulfilmentRefV1("SIMULATED-RESTRICTION", "完整范围", "1", new string('a', 64));
        var physical = new[] { Span("0", "100") };
        var claims = new[] { Span("0", "30") };
        var coverage = Enum.GetValues<StockRestrictionKindV1>().Select(kind => new StockRestrictionCoverageV1(
            kind, question, cut, fixture, kind == StockRestrictionKindV1.Quality ? [Span("20", "45")] : [])).ToArray();

        var result = StockAvailabilityProjectionV1.Project(question, cut, physical, claims, [], coverage);
        Assert.Equal("COMPLETE", result.Status);
        Assert.Equal("55.00000000", result.FreeForNewClaim);
        Assert.Equal("45.00000000", result.BlockedUnion);
        Assert.Equal("10.00000000", result.Overlap);
        var held = StockAvailabilityProjectionV1.Project(question, cut, physical, claims, [Span("25", "40")], coverage);
        Assert.Equal(result.FreeForNewClaim, held.FreeForNewClaim);
        var gap = StockAvailabilityProjectionV1.Project(question, cut, physical, claims, [], coverage[1..]);
        Assert.Equal("UNKNOWN", gap.Status);
        Assert.Null(gap.FreeForNewClaim);

        // 上游已发出前 20，旧 Claim 投影仍显示全部 30。
        var stale = StockAvailabilityProjectionV1.Project(question, cut, [Span("20", "100")], claims, [], coverage);
        Assert.Equal("UNKNOWN", stale.Status);
        Assert.Null(stale.FreeForNewClaim);
    }

    [CurrentPermissionPostgresFact]
    public async Task StockClaim_root_and_claim_locks_are_reused_and_reacquired_after_savepoint()
    {
        var tenant = new TenantContext { CurrentTenantId = Guid.NewGuid() };
        var counts = new AdvisoryCount();
        await using var db = server.Context(tenant, null, counts);
        await using var tx = await db.Database.BeginTransactionAsync();
        var root = Guid.NewGuid();
        var claim = Guid.NewGuid();
        var digest = new string('a', 64);
        StockPostingSourceCutV1 Cut(string key)
        {
            var locator = new StockSourceCanonicalV1("SIMULATED-CLAIM", key);
            return new(locator, locator, "CLAIM_RELEASE", new FulfilmentRefV1(locator.Producer, key, "1", digest),
                digest, digest, [], [root], [claim]);
        }
        var first = Cut("A");
        var second = Cut("B");
        await tx.CreateSavepointAsync("controls");
        await StockPostingSourceLedgerV1.Precollect(db, [first, second], default);
        Assert.Equal(4, counts.Total);
        await StockPostingSourceLedgerV1.Precollect(db, [first], default);
        await StockPostingSourceLedgerV1.Precollect(db, [second], default);
        Assert.Equal(4, counts.Total);
        await tx.RollbackToSavepointAsync("controls");
        await StockPostingSourceLedgerV1.Precollect(db, [second], default);
        Assert.Equal(7, counts.Total);
    }

    [CurrentPermissionPostgresFact]
    public async Task StockClaim_forward_migration_preserves_original_bytes_and_direct_acl()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261207071000_CreditExposureDirectoryV1");
        await using var db = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = Guid.NewGuid() });
        var claim = Guid.NewGuid();
        await AddGrant(db, claim);

        Task<string> Original() => db.Database.SqlQuery<string>($"""
            SELECT encode(sha256(a.body||a.original_intent||convert_to((to_jsonb(e)-'writer_xid')::text,'UTF8')),'hex') AS "Value"
            FROM cp6_stock_posting_v1.action_results a
            JOIN cp6_stock_posting_v1.executions e USING(tenant_id,terminal_owner,terminal_id)
            WHERE a.tenant_id={db.CurrentTenantId} AND a.subject_id={claim}
            """).SingleAsync();
        Task<string> Acl() => db.Database.SqlQueryRaw<string>("""
            SELECT string_agg(c.relname || '/' || coalesce(c.relacl::text,'') || '/' ||
                coalesce(n.nspacl::text,''), '|' ORDER BY c.relname) AS "Value"
            FROM pg_catalog.pg_class c JOIN pg_catalog.pg_namespace n ON n.oid=c.relnamespace
            WHERE c.oid IN ('cp6_stock_posting_v1.executions'::regclass,'cp6_stock_posting_v1.claim_spends'::regclass)
            """).SingleAsync();
        var original = await Original();
        var acl = await Acl();
        await db.Database.MigrateAsync();
        Assert.Equal(original, await Original());
        Assert.Equal(acl, await Acl());
        Assert.Equal(1L, await StockQuantityControlV1.CurrentRevision(db, claim, default));
    }

    private sealed class AdvisoryCount : DbCommandInterceptor
    {
        internal int Total { get; private set; }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("SELECT pg_advisory_xact_lock(", StringComparison.Ordinal)) Total++;
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    // 仅为提交可见性验证登记隔离模拟 Grant，数据库使用正式 PostgreSQL 迁移。
    private static async Task AddGrant(CP6Context db, Guid claim)
    {
        var operation = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_stock_posting_v1.executions
                (tenant_id,producer,execution_key,write_kind,business_digest,scope_digest,terminal_owner,terminal_id,result_digest)
            VALUES ({db.CurrentTenantId},'SIMULATED-CLAIM',{operation.ToString("D")},'CLAIM_CREATE',
                repeat('a',64),repeat('b',64),'WMS-STOCK-01',{operation},repeat('c',64));
            INSERT INTO cp6_stock_posting_v1.action_results
                (tenant_id,subject_id,revision,terminal_owner,terminal_id,actor_id,command_id,body,original_intent)
            VALUES ({db.CurrentTenantId},{claim},1,'WMS-STOCK-01',{operation},{Guid.NewGuid()},{Guid.NewGuid()},
                convert_to(jsonb_build_object()::text,'UTF8'),convert_to(jsonb_build_object()::text,'UTF8'));
            """);
    }
}
