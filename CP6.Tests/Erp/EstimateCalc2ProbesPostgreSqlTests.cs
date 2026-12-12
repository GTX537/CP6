using System.Data.Common;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.ErpIntegration;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task EstimateCalc2_WP0408_self_writes_and_late_commits_do_not_enter_the_committed_cut()
    {
        await using var h = await Seed();
        var id = Guid.NewGuid();
        var draft = new EstimateFullDraftV2(id, 1, "隔离", "BPA", EmptyDraft(new(2026, 12, 12)), [], null, null, []);
        var coverage = new EstimatePriceDraftCoverageV2(id, "隔离", "BPA", null, [], []) { Full = draft };
        var original = new EstimateSheetPriceStoreV2(h.Db);
        await using (var tx = await h.Db.Database.BeginTransactionAsync())
        {
            await tx.CreateSavepointAsync("draft_evidence");
            await original.InsertFullDraft(coverage, draft, h.User, null, false, default);
            var rejected = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                EstimateSheetPriceOwnerV2.CaptureCalculationCut(h.Db, default));
            Assert.Equal("EST_CALCULATION_SOURCE_UNCOMMITTED", rejected.Message);
            await tx.RollbackToSavepointAsync("draft_evidence");
            Assert.Null(await original.ReadDraft(id, 1, default));
        }
        await using var writer = server.ContextForDatabase(TenantManagementPostgresFixture.Database,
            new TenantContext { CurrentTenantId = h.Tenant }, null, []);
        await using var sourceTx = await writer.Database.BeginTransactionAsync();
        await new EstimateSheetPriceStoreV2(writer).InsertFullDraft(coverage, draft, h.User, null, false, default);
        var sourceWriter = await writer.Database.SqlQueryRaw<string>(
            """SELECT pg_catalog.pg_current_xact_id()::text AS "Value" """).SingleAsync();
        var cut = await EstimateSheetPriceOwnerV2.CaptureCalculationCut(h.Db, default);
        await sourceTx.CommitAsync();
        Assert.False(await h.Db.Database.SqlQuery<bool>($"""
            SELECT pg_catalog.pg_visible_in_snapshot(CAST({sourceWriter} AS xid8),CAST({cut} AS pg_snapshot)) AS "Value"
            """).SingleAsync());
        Assert.NotNull(await original.ReadDraft(id, 1, default));
    }

    [CurrentPermissionPostgresFact]
    public async Task EstimateCalc2_WP0408_physical_draft_lock_is_shared_and_reacquired_after_savepoint()
    {
        await using var h = await Seed();
        var fixture = await PrepareEstimateSheetPrices(h, materialCount: 1);
        var estimateId = Guid.NewGuid();
        var lockAddress = $"cp6-sheet-price/v1/{h.Tenant:D}/estimate-draft/{estimateId:D}";
        await using var peer = server.ContextForDatabase(TenantManagementPostgresFixture.Database,
            new TenantContext { CurrentTenantId = h.Tenant }, null, []);
        await using var locker = server.ContextForDatabase(TenantManagementPostgresFixture.Database,
            new TenantContext { CurrentTenantId = h.Tenant }, null, [new CalculationLockProbe()]);
        await locker.Database.OpenConnectionAsync();
        await locker.Database.ExecuteSqlRawAsync("""
            CREATE TEMP TABLE wp0408_lock_calls (calls integer NOT NULL);
            INSERT INTO wp0408_lock_calls VALUES (0);
            CREATE FUNCTION pg_temp.wp0408_count_lock(id bigint) RETURNS void LANGUAGE plpgsql AS $body$
            BEGIN
              UPDATE pg_temp.wp0408_lock_calls SET calls=calls+1;
              PERFORM pg_catalog.pg_advisory_xact_lock(id);
            END $body$;
            """);
        var prices = fixture.SourceFixture.Owner(locker);
        await using var outer = await locker.Database.BeginTransactionAsync();
        await outer.CreateSavepointAsync("before_estimate_lock");
        await prices.LockEstimateDraft(estimateId, default);
        await prices.LockEstimateDraft(estimateId, default);
        Assert.Equal(1, await locker.Database.SqlQueryRaw<int>(
            """SELECT calls AS "Value" FROM pg_temp.wp0408_lock_calls""").SingleAsync());
        Assert.Equal(1, await locker.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM pg_catalog.pg_locks held
            CROSS JOIN LATERAL (SELECT pg_catalog.hashtextextended({lockAddress},0) AS id) target
            WHERE held.pid=pg_catalog.pg_backend_pid() AND held.granted AND held.objsubid=1
              AND held.locktype='advisory' AND held.classid::bigint=(target.id >> 32 & 4294967295)
              AND held.objid::bigint=(target.id & 4294967295)
            """).SingleAsync());
        Assert.False(await PeerCanLock());
        await outer.RollbackToSavepointAsync("before_estimate_lock");
        Assert.True(await PeerCanLock());
        await prices.LockEstimateDraft(estimateId, default);
        Assert.Equal(1, await locker.Database.SqlQueryRaw<int>(
            """SELECT calls AS "Value" FROM pg_temp.wp0408_lock_calls""").SingleAsync());
        Assert.False(await PeerCanLock());

        async Task<bool> PeerCanLock()
        {
            await using var peerTx = await peer.Database.BeginTransactionAsync();
            return await peer.Database.SqlQuery<bool>($"""
                SELECT pg_catalog.pg_try_advisory_xact_lock(pg_catalog.hashtextextended({lockAddress},0)) AS "Value"
                """).SingleAsync();
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task EstimateCalc2_WP0408_other_root_strong_tag_and_missing_cost_yield_zero_runs()
    {
        await using var h = await Seed();
        var fixture = await PrepareEstimateSheetPrices(h, materialCount: 1);
        var owner = fixture.Estimate;
        var body = EmptyDraft(fixture.SourceFixture.Day);
        var first = await owner.CreateFullDraftAsync(Guid.NewGuid(), new("PRICE-L", "BPA", body));
        var other = await owner.CreateFullDraftAsync(Guid.NewGuid(), new("PRICE-L", "BPA", body));
        var draft = await owner.ReadFullDraftAsync(other.EstimateId, null);
        var head = EstimateSheetPriceOwnerV2.DescribeCalculation(draft);
        var request = CalculationRequest(head);
        Assert.Equal(first.DraftRevision, other.DraftRevision);
        Assert.Equal("EST_DRAFT_STALE", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            owner.CalculateFullDraftAsync(other.EstimateId, Guid.NewGuid(), first.ETag, request))).Message);
        Assert.Equal("FORMULA_POLICY_MISMATCH", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            owner.CalculateFullDraftAsync(other.EstimateId, Guid.NewGuid(), other.ETag,
                request with { ExpectedFormulaDigest = new string('f', 64) }))).Message);
        Assert.Equal("INPUT_INCOMPLETE", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            owner.CalculateFullDraftAsync(other.EstimateId, Guid.NewGuid(), other.ETag, request))).Message);
        Assert.Equal(0, await CountCalcRuns(h.Db, h.Tenant, other.EstimateId));
    }

    [CurrentPermissionPostgresFact]
    public async Task EstimateCalc2_WP0408_price_policy_change_blocks_new_run_and_commit_loss_uses_same_key()
    {
        await using var h = await Seed();
        var fixture = await PrepareEstimateSheetPrices(h, materialCount: 1);
        var owner = fixture.Estimate;
        var policy = fixture.Policies[0];
        var body = EmptyDraft(fixture.SourceFixture.Day) with
        {
            Profile = "PAPER_SHEET", ProductType = "STANDARD", Quantities = ["1", "3"],
            Paper = new("WHOLE_SHEET", policy.Composition, null, null)
        };
        var create = await owner.CreateFullDraftAsync(Guid.NewGuid(), new("PRICE-L", "BPA", body));
        var customer = await Bind("CUSTOMER", new(fixture.Versions[0].Customer.Owner, fixture.Versions[0].Customer.Id.ToString("D"),
            fixture.Versions[0].Customer.Version, fixture.Versions[0].Customer.Digest, "CUSTOMER"));
        var currency = await Bind("CURRENCY", policy.Currency);
        var unit = await Bind("UOM", policy.MeasureUnit);
        var material = await Bind("MATERIAL", policy.Material);
        var materialId = Guid.NewGuid();
        var identity = new EstimatePriceMaterialIdentityV2("OWNER_REFERENCE", material.Reference, "隔离整张纸原件", null, null);
        body = body with
        {
            Customer = customer.Reference, Currency = currency.Reference, OutputUnit = unit.Reference, MaterialDisposition = "PRESENT",
            Materials = [new(materialId, identity, "COSTED", null, "NOT_REQUIRED", null, "整张使用", "WHOLE_SHEET")],
            CostLines = [new(Guid.NewGuid(), "原整张价", "MATERIAL", "整张纸", materialId, null, "PER_OUTPUT", "1",
                "隔离模拟毛用量", unit.Reference, null, null, null)]
        };
        await owner.SaveFullDraftAsync(create.EstimateId, Guid.NewGuid(), (await Draft()).ETag, body);
        var published = fixture.Lookups[0];
        var lookup = published with
        {
            EstimateId = create.EstimateId,
            Criteria = published.Criteria with { Material = new(materialId, identity, null, null) },
            DependencyRoles = new(currency.Reference, unit.Reference, unit.Reference, material.Reference, null, null),
            Dependencies = new[] { currency, unit, material }.Select(x => new EstimatePriceDependencyV2(x.Reference, x.Source!)).ToArray()
        };
        var roles = new EstimateDraftDependenciesV2(currency.Reference, unit.Reference, unit.Reference, material.Reference, null, null);
        var match = await owner.LookupDraftSourceAsync(create.EstimateId, new("PAPER_PRICE", null, null, lookup, null, roles));
        await owner.BindDraftSourceAsync(create.EstimateId, Guid.NewGuid(), (await Draft()).ETag,
            new(match.Context, match.Candidate.CandidateId, null));
        var rate = (await Draft()).Bindings.Single(x => x.Kind == "PAPER_PRICE");
        body = body with { CostLines = [body.CostLines[0] with { Rate = rate.Reference }] };
        await owner.SaveFullDraftAsync(create.EstimateId, Guid.NewGuid(), (await Draft()).ETag, body);
        var head = EstimateSheetPriceOwnerV2.DescribeCalculation(await Draft());
        var request = CalculationRequest(head);
        var command = Guid.NewGuid();
        var probe = new SheetPriceCommitProbe { Hold = true, LoseReply = true };
        await using (var writer = server.ContextForDatabase(TenantManagementPostgresFixture.Database,
            new TenantContext { CurrentTenantId = h.Tenant }, null, [probe]))
        {
            var participant = new EstimateSheetPriceOwnerV2(writer, fixture.SourceFixture.Owner(writer),
                fixture.SourceFixture.Protection, TimeProvider.System);
            var pending = participant.CalculateFullDraftAsync(create.EstimateId, command, head.ETag, request);
            try
            {
                await probe.Staged.Task.WaitAsync(TimeSpan.FromSeconds(15));
                var priceId = fixture.Versions[0].Reference.PriceId;
                Assert.False(await h.Db.Database.SqlQuery<bool>($"""
                    SELECT pg_catalog.pg_try_advisory_xact_lock(pg_catalog.hashtextextended(
                      'cp6-sheet-price/v1/' || {h.Tenant}::text || '/identity/' || key_digest,0)) AS "Value"
                    FROM cp6_sheet_price_v1.identities WHERE tenant_id={h.Tenant} AND id={priceId}
                    """).SingleAsync());
            }
            finally { probe.Release.TrySetResult(); }
            var unknown = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => pending);
            Assert.Equal("COMMIT_UNKNOWN", unknown.Message);
        }
        var replay = await owner.CalculateFullDraftAsync(create.EstimateId, command, head.ETag, request);
        Assert.Equal(replay.Receipt, (await owner.RecoverDraftOrCalculationAsync(command)).Receipt);
        Assert.Contains(replay.Run.Guards, guard => guard.Source == rate.Source);
        Assert.Contains(replay.Run.Guards, guard => guard.Source == rate.PaperCoverageEvidence!.CoveragePolicy);
        Assert.Equal(1, await CountCalcRuns(h.Db, h.Tenant, create.EstimateId));

        var updated = await owner.SaveFullDraftAsync(create.EstimateId, Guid.NewGuid(), head.ETag, body with { Title = "新测算说明" });
        var next = EstimateSheetPriceOwnerV2.DescribeCalculation(await Draft());
        var nextRequest = CalculationRequest(next);
        var abort = new CalculationJournalFault("23514", "整笔回滚探针");
        await using (var writer = server.ContextForDatabase(TenantManagementPostgresFixture.Database,
            new TenantContext { CurrentTenantId = h.Tenant }, null, [abort]))
        {
            var participant = new EstimateSheetPriceOwnerV2(writer, fixture.SourceFixture.Owner(writer),
                fixture.SourceFixture.Protection, TimeProvider.System);
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                participant.CalculateFullDraftAsync(create.EstimateId, Guid.NewGuid(), next.ETag, nextRequest));
            Assert.Equal(1, abort.Attempts);
        }
        Assert.Equal(1, await CountCalcRuns(h.Db, h.Tenant, create.EstimateId));
        var serialization = new CalculationJournalFault("40001", "事务重试探针");
        await using (var writer = server.ContextForDatabase(TenantManagementPostgresFixture.Database,
            new TenantContext { CurrentTenantId = h.Tenant }, null, [serialization]))
        {
            var participant = new EstimateSheetPriceOwnerV2(writer, fixture.SourceFixture.Owner(writer),
                fixture.SourceFixture.Protection, TimeProvider.System);
            var retryKey = Guid.NewGuid();
            var retried = await participant.CalculateFullDraftAsync(create.EstimateId, retryKey, next.ETag, nextRequest);
            Assert.Equal(2, serialization.Attempts);
            Assert.Equal(retryKey, retried.Receipt.CommandKey);
        }
        Assert.Equal(2, await CountCalcRuns(h.Db, h.Tenant, create.EstimateId));
        await owner.SaveFullDraftAsync(create.EstimateId, Guid.NewGuid(), updated.ETag, body with { Title = "来源撤销后不得运行" });
        await fixture.Price.RecordEstimateCoverage(policy with { Revision = "2", State = "RETIRED" }, default);
        var stale = EstimateSheetPriceOwnerV2.DescribeCalculation(await Draft());
        var rejected = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            owner.CalculateFullDraftAsync(create.EstimateId, Guid.NewGuid(), stale.ETag, CalculationRequest(stale)));
        Assert.Equal("PAPER_PRICE_COVERAGE_UNPROVEN", rejected.Message);
        Assert.Equal(2, await CountCalcRuns(h.Db, h.Tenant, create.EstimateId));
        Assert.Equal(replay.Run.Reference, (await owner.CalculateFullDraftAsync(create.EstimateId, command, head.ETag, request)).Run.Reference);

        Task<EstimateFullDraftV2> Draft() => owner.ReadFullDraftAsync(create.EstimateId, null);

        async Task<EstimateDraftBindingV2> Bind(string kind, EstimatePriceSourceRefV2 source)
        {
            var observed = await owner.LookupDraftSourceAsync(create.EstimateId,
                new(kind, Guid.Parse(source.Id), source.Version, null, null, null));
            await owner.BindDraftSourceAsync(create.EstimateId, Guid.NewGuid(), (await Draft()).ETag,
                new(observed.Context, observed.Candidate.CandidateId, null));
            return (await Draft()).Bindings.Single(x => x.Kind == kind);
        }
    }

    private static EstimateCalculateV2 CalculationRequest(EstimateCalculationHeadV2 head) =>
        new(head.DraftRevision, head.InputDigest, head.Model.FormulaVersion, head.Model.FormulaDigest, "隔离核对");

    private static Task<int> CountCalcRuns(CP6Context db, Guid tenant, Guid estimateId) => db.Database.SqlQuery<int>($"""
        SELECT count(*)::int AS "Value" FROM cp6_estimate_price_v2.calculation_runs
        WHERE tenant_id={tenant} AND estimate_id={estimateId}
        """).SingleAsync();

    private sealed class CalculationJournalFault(string sqlState, string reason) : DbCommandInterceptor
    {
        internal int Attempts { get; private set; }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("INSERT INTO cp6_main_owner_v1.operations", StringComparison.Ordinal) && ++Attempts == 1)
            {
                await using var abort = new NpgsqlCommand($"DO $$ BEGIN RAISE SQLSTATE '{sqlState}' USING MESSAGE='{reason}'; END $$;",
                    (NpgsqlConnection)command.Connection!, (NpgsqlTransaction)command.Transaction!);
                await abort.ExecuteNonQueryAsync(cancellationToken);
            }
            return result;
        }
    }

    private sealed class CalculationLockProbe : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            command.CommandText = command.CommandText.Replace("pg_catalog.pg_advisory_xact_lock(locks.id)",
                "pg_temp.wp0408_count_lock(locks.id)", StringComparison.Ordinal);
            return ValueTask.FromResult(result);
        }
    }
}
