using System.Data;
using System.Data.Common;
using System.Text.Json;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private sealed class QuoteClock : TimeProvider
    {
        internal DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed record QuoteFixture(EngineeringQuoteOwnerV1 Owner, EngineeringQuoteQueryV1 Query,
        EngineeringQuoteSubmissionV1 Command, EngineeringQuotePolicyV1 Policy, QuoteClock Clock);

    private static EngineeringQuoteOwnerV1 QuoteOwner(Harness harness, QuoteClock clock, ContentStore? files = null,
        Func<CancellationToken, Task<Guid>>? current = null) => new(harness.Db, CandidateAuthority(harness, current),
        ScopeFence(harness), new("DEMO"), Baselines(harness, files ?? new()), Sets(harness), clock);

    private static NpgsqlTransaction QuoteTransaction(Harness harness) =>
        (NpgsqlTransaction)harness.Db.Database.CurrentTransaction!.GetDbTransaction();

    [CurrentPermissionPostgresFact]
    public async Task EngineeringQuote_exact_identity_hidden_sources_and_revoked_reads_are_indistinguishable()
    {
        await using var harness = await Seed();
        var fixture = await ServiceQuote(harness);
        var owner = fixture.Owner;
        var query = fixture.Query;
        var subject = query.Subject;
        var observed = (await owner.QueryAsync(query))!;
        foreach (var wrong in new[] { subject with { TenantId = Guid.NewGuid() }, subject with { EnvironmentId = Guid.NewGuid() },
            subject with { LegalEntityKey = "OTHER" }, subject with { OfferKey = "OTHER" }, subject with { Quantity = 3 },
            subject with { CustomerKey = "OTHER" }, subject with { BodyDigest = new string('c', 64) },
            subject with { Product = subject.Product with { Owner = "ENG.QUOTE" } }, subject with { QuoteId = Guid.NewGuid() } })
            Assert.Null(await owner.QueryAsync(query with { Subject = wrong }));
        foreach (var reference in new[] { query.Policy, query.Decision })
        {
            foreach (var wrong in new[] { reference with { Owner = "OTHER" }, reference with { Owner = null! },
                reference with { Digest = "" }, reference with { Id = Guid.NewGuid() }, reference with { Version = "9" },
                reference with { Digest = new string('d', 64) }, reference with { Purpose = "TECHNICAL_PRECHECK_ONLY" } })
            {
                Assert.Null(await owner.QueryAsync(reference == query.Policy ? query with { Policy = wrong } : query with { Decision = wrong }));
                Assert.Null(await owner.ReadAsync(wrong));
            }
        }
        Assert.Null(await owner.QueryAsync(query with { Policy = null! }));
        Assert.Null(await owner.QueryAsync(query with { Decision = JsonSerializer.Deserialize<EngineeringQuoteRefV1>("{}")! }));
        Assert.Null(await owner.QueryAsync(query with { ActorId = Guid.NewGuid() }));
        Assert.Null(await owner.QueryAsync(query with { Operation = "MANUFACTURE" }));
        var absent = JsonSerializer.Serialize(await owner.RecoverAsync(Guid.NewGuid()));
        var missing = JsonSerializer.Serialize(await owner.ReadAsync(query.Decision with { Version = "2" }));
        var menu = await harness.Db.Sys_Menus.SingleAsync(row => row.MenuKey == "plm-engineering-product");
        await harness.Db.Sys_RoleActions.Where(row => row.MenuId == menu.MenuId && row.RoleId == 72 && row.ActionCode == "query").ExecuteDeleteAsync();
        Assert.Equal(absent, JsonSerializer.Serialize(await owner.RecoverAsync(fixture.Command.OperationId)));
        Assert.Equal(missing, JsonSerializer.Serialize(await owner.ReadAsync(query.Decision)));
        Assert.Null(await owner.QueryAsync(query));
        await using var transaction = await harness.Db.Database.BeginTransactionAsync();
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            owner.RecheckForAdmissionAsync(harness.Db, QuoteTransaction(harness), query, observed))).Status);
    }

    [CurrentPermissionPostgresFact]
    public async Task EngineeringQuote_service_needs_real_spec_explicit_disposition_and_current_policy()
    {
        await using var harness = await Seed();
        var fixture = await ServiceQuote(harness);
        var owner = fixture.Owner;
        var query = fixture.Query;
        var finding = fixture.Command.Finding!;
        var next = fixture.Command with { OperationId = Guid.NewGuid(), Previous = query.Decision };
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.SubmitAsync(next with
            { Finding = finding with { ManufacturingApplicability = "" } }));
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.SubmitAsync(new(Guid.NewGuid(), query.Policy,
            "空规格", Policy: fixture.Policy with { Specification = null! })));
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.SubmitAsync(next with
            { Previous = query.Decision with { Id = Guid.NewGuid() } }));
        var another = await owner.SubmitAsync(next with { Previous = null, Finding = finding with
            { Subject = finding.Subject with { QuoteId = Guid.NewGuid(), OfferKey = "OFFER-28" } } });
        Assert.Equal(query.Decision.Version, another.Reference.Version);
        Assert.Equal(412, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.SubmitAsync(next with
            { OperationId = Guid.NewGuid(), Previous = another.Reference }))).Status);
        var replacement = await owner.SubmitAsync(new(Guid.NewGuid(), query.Policy, "不再豁免估价",
            Policy: fixture.Policy with { AllowsNoEstimate = false }));
        Assert.Null(await owner.QueryAsync(query));
        Assert.Null(await owner.QueryAsync(query with { Policy = replacement.Reference }));
        Assert.Equal(fixture.Policy, (await owner.ReadAsync(query.Policy))!.Policy);
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.SubmitAsync(next with
            { Finding = finding with { Policy = replacement.Reference } }));
        var withdrawal = await owner.SubmitAsync(new(Guid.NewGuid(), replacement.Reference, "撤回政策", Withdraw: true));
        Assert.True(withdrawal.Withdrawn);
        Assert.Null(await owner.QueryAsync(query with { Policy = withdrawal.Reference }));
        Assert.Equal(replacement.Reference, (await owner.ReadAsync(withdrawal.Reference))!.Previous);
    }

    private sealed class QuoteLockProbe : DbCommandInterceptor
    {
        internal int Locks;
        internal Action? AfterLock;
        public override ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
            int result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("pg_advisory_xact_lock(") && command.Parameters.Cast<DbParameter>()
                .Any(parameter => parameter.Value is string key && key.StartsWith("engineering-quote/", StringComparison.Ordinal)))
            {
                Locks++;
                AfterLock?.Invoke();
            }
            return ValueTask.FromResult(result);
        }
    }

    private sealed class QuoteCommitProbe : DbTransactionInterceptor
    {
        internal bool Armed;
        internal int Attempts;
        public override async ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction,
            TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            if (Armed && ++Attempts == 1)
            {
                await using var abort = transaction.Connection!.CreateCommand();
                abort.Transaction = transaction;
                abort.CommandText = "DO $$ BEGIN RAISE SQLSTATE '40001'; END $$";
                await abort.ExecuteNonQueryAsync(cancellationToken);
            }
            return result;
        }

        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            if (!Armed) return Task.CompletedTask;
            Armed = false;
            throw new IOException("模拟工程原件提交成功后回包丢失");
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task EngineeringQuote_confirmed_abort_retries_whole_then_lost_commit_recovers_once()
    {
        var probe = new QuoteCommitProbe();
        await using var harness = await Seed(probe);
        var fixture = await ServiceQuote(harness);
        var command = fixture.Command with { OperationId = Guid.NewGuid(), Previous = fixture.Query.Decision };
        probe.Armed = true;
        Assert.Equal("OPERATIONS_OUTCOME_UNKNOWN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            fixture.Owner.SubmitAsync(command))).Message);
        Assert.Equal(2, probe.Attempts);
        var committed = (await fixture.Owner.RecoverAsync(command.OperationId))!;
        Assert.Equal("2", committed.Reference.Version);
        Assert.Equal(committed, await fixture.Owner.SubmitAsync(command));
        Assert.Equal(409, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            fixture.Owner.SubmitAsync(command with { Reason = "异体" }))).Status);
        Assert.Null(await fixture.Owner.QueryAsync(fixture.Query));
        Assert.NotNull(await fixture.Owner.QueryAsync(fixture.Query with { Decision = committed.Reference }));
    }

    [CurrentPermissionPostgresFact]
    public async Task EngineeringQuote_two_entries_one_lock_per_root_both_orders_and_savepoint_reacquire()
    {
        var probe = new QuoteLockProbe();
        await using var harness = await Seed(probe);
        var fixture = await ServiceQuote(harness);
        var query = fixture.Query;
        var observed = (await fixture.Owner.QueryAsync(query))!;
        await using var transaction = await harness.Db.Database.BeginTransactionAsync();
        var native = QuoteTransaction(harness);
        probe.Locks = 0;
        await transaction.CreateSavepointAsync("prior");
        Assert.NotNull(await fixture.Owner.QueryForAdmissionAsync(harness.Db, native, query));
        await fixture.Owner.RecheckForAdmissionAsync(harness.Db, native, query, observed);
        Assert.Equal(2, probe.Locks);
        await transaction.RollbackToSavepointAsync("prior");
        await fixture.Owner.RecheckForAdmissionAsync(harness.Db, native, query, observed);
        Assert.NotNull(await fixture.Owner.QueryForAdmissionAsync(harness.Db, native, query));
        Assert.Equal(4, probe.Locks);
        await transaction.RollbackAsync();
    }

    [CurrentPermissionPostgresFact]
    public async Task EngineeringQuote_final_time_actor_and_accurate_intent_are_rechecked_under_lock()
    {
        var probe = new QuoteLockProbe();
        await using var harness = await Seed(probe);
        var fixture = await ServiceQuote(harness);
        var actor = harness.User;
        var owner = QuoteOwner(harness, fixture.Clock, current: _ => Task.FromResult(actor));
        var query = fixture.Query;
        var observed = (await owner.QueryAsync(query))!;
        await using (var wrong = await harness.Db.Database.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            await Assert.ThrowsAsync<ScopeAuthorizationExceptionV1>(() => owner.QueryForAdmissionAsync(harness.Db, QuoteTransaction(harness), query));
            await wrong.RollbackAsync();
        }
        await using (var transaction = await harness.Db.Database.BeginTransactionAsync())
        {
            var native = QuoteTransaction(harness);
            await using var foreign = server.Context(new TenantContext { CurrentTenantId = harness.Tenant });
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.QueryForAdmissionAsync(foreign, native, query));
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.RecheckForAdmissionAsync(harness.Db, native,
                query with { Operation = "REVIEW" }, observed));
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.RecheckForAdmissionAsync(harness.Db, native,
                query, observed with { SubjectDigest = "" }));
            await transaction.RollbackAsync();
        }
        await using (var transaction = await harness.Db.Database.BeginTransactionAsync())
        {
            probe.AfterLock = () => actor = Guid.NewGuid();
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.RecheckForAdmissionAsync(harness.Db,
                QuoteTransaction(harness), query, observed));
            await transaction.RollbackAsync();
        }
        actor = harness.User;
        probe.AfterLock = () => fixture.Clock.Now = fixture.Command.Finding!.ValidUntil;
        await using var expired = await harness.Db.Database.BeginTransactionAsync();
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.RecheckForAdmissionAsync(harness.Db,
            QuoteTransaction(harness), query, observed));
    }

    [CurrentPermissionPostgresFact]
    public async Task EngineeringQuote_uncommitted_original_never_supplies_admission_or_recovery()
    {
        await using var harness = await Seed();
        var fixture = await ServiceQuote(harness);
        var operation = Guid.NewGuid();
        await using (var transaction = await harness.Db.Database.BeginTransactionAsync())
        {
            async Task Stage() => await harness.Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_main_owner_v1.operations
                (tenant_id,owner,operation_id,actor_id,contract,state,input_bytes,input_sha256,result_bytes,object_ids,audit_json)
                SELECT tenant_id,owner,{operation},actor_id,contract,state,input_bytes,input_sha256,result_bytes,object_ids,audit_json
                FROM cp6_main_owner_v1.operations WHERE tenant_id={harness.Tenant} AND operation_id={fixture.Command.OperationId}
                """);
            async Task Reject() => Assert.Null(await fixture.Owner.QueryForAdmissionAsync(harness.Db, QuoteTransaction(harness), fixture.Query));
            await transaction.CreateSavepointAsync("original");
            await Stage();
            await Reject();
            await transaction.RollbackToSavepointAsync("original");
            Assert.False(await harness.Db.Database.SqlQuery<bool>($"SELECT EXISTS(SELECT FROM cp6_main_owner_v1.operations WHERE operation_id={operation}) AS \"Value\"").SingleAsync());
            await Stage();
            await Reject();
            await transaction.ReleaseSavepointAsync("original");
            await Reject();
            await transaction.RollbackAsync();
        }
        Assert.Null(await fixture.Owner.RecoverAsync(operation));
        Assert.NotNull(await fixture.Owner.QueryAsync(fixture.Query));
    }

    [CurrentPermissionPostgresFact]
    public async Task EngineeringQuote_withdrawal_waits_for_outer_transaction_and_blocks_new_effects()
    {
        await using var harness = await Seed();
        var fixture = await ServiceQuote(harness);
        var query = fixture.Query;
        var observed = (await fixture.Owner.QueryAsync(query))!;
        await using var other = server.Context(new TenantContext { CurrentTenantId = harness.Tenant });
        var writer = QuoteOwner(harness with { Db = other }, fixture.Clock);
        await using var transaction = await harness.Db.Database.BeginTransactionAsync();
        await fixture.Owner.RecheckForAdmissionAsync(harness.Db, QuoteTransaction(harness), query, observed);
        await other.Database.OpenConnectionAsync();
        var pid = ((NpgsqlConnection)other.Database.GetDbConnection()).ProcessID;
        var withdrawal = writer.SubmitAsync(new(Guid.NewGuid(), query.Decision, "替换前撤回本次用途", Withdraw: true));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (!await harness.Db.Database.SqlQuery<bool>($"SELECT pg_backend_pid() = ANY(pg_blocking_pids({pid})) AS \"Value\"").SingleAsync(timeout.Token))
            await Task.Delay(20, timeout.Token);
        Assert.False(withdrawal.IsCompleted);
        await transaction.CommitAsync();
        Assert.True((await withdrawal).Withdrawn);
        Assert.Null(await fixture.Owner.QueryAsync(query));
        Assert.NotNull(await fixture.Owner.ReadAsync(query.Decision));
    }

    private static async Task QuoteGrants(Harness harness)
    {
        if (!await harness.Db.Sys_RoleDataScopes.AnyAsync(row => row.RoleId == 72 && row.ResourceKey == "product"))
            await GrantProductIdentity(harness);
        await EngineeringAction(harness, "erp-product", "confirm-engineering");
        await SeedMappingLegalScope(harness, "QTN-LEGAL");
    }

    private static async Task<QuoteFixture> ServiceQuote(Harness harness)
    {
        await RegisterScope(harness);
        await GrantEngineering(harness);
        await EngineeringAction(harness, "space-site", "query");
        await QuoteGrants(harness);
        var specification = await MakeEngineering(harness, EngineeringInput() with
        {
            Category = "SERVICE", Name = "现场校准", Definition = "现场校准两台秤，逐台提供可追溯报告",
            IdentificationSource = "校准服务目录第三版第七项"
        });
        return await PublishQuote(harness, specification);
    }

    private static async Task<QuoteFixture> PublishQuote(Harness harness, EngineeringProductVersionV1 specification,
        EngineeringBaselineViewV1? baseline = null, ContentStore? files = null)
    {
        var candidate = await MappingCandidate(harness, specification, "I07");
        var mappings = new EngineeringProductMappingService(harness.Db, CandidateAuthority(harness));
        var draft = await mappings.CommandAsync(MappingDraft(candidate with
        {
            LegalEntity = ProductMappingLegal("QTN-LEGAL"),
            SiteRef = baseline?.Original.Review.Candidate.Original.Definition.Site ?? candidate.SiteRef,
            TechnicalScope = baseline == null ? null : new(baseline.Original.Command.Revision, baseline.Original.Command.Configuration)
        }));
        var mapping = await ConfirmReviewedMapping(mappings, await mappings.ReadAsync(draft.ObjectId, draft.Version));
        var clock = new QuoteClock();
        var owner = QuoteOwner(harness, clock, files);
        var subject = new EngineeringQuoteSubjectV1(harness.Tenant, ScopeEnvironment, "QTN-LEGAL", Guid.NewGuid(),
            "OFFER-27", "CUSTOMER-18", Guid.NewGuid(), 2m, "EA", new(2027, 5, 1), new string('a', 64),
            mapping.Candidate.BusinessRef!, baseline == null ? "SERVICE" : "CUSTOM_MAKE",
            baseline == null ? "STANDARD_FORMAL" : "CONDITIONAL_FORMAL", false);
        var policy = new EngineeringQuotePolicyV1(subject.LegalEntityKey, subject.ProductType, subject.Product,
            mapping.Candidate.EngineeringRef, mapping.Reference, clock.Now.AddDays(-1), clock.Now.AddDays(1), true,
            baseline == null ? null : new("静载", "保持 60 秒", 1000m),
            baseline == null ? null : new("TOOLING", "BEFORE_EXECUTION", "投产前复核工装适用性", "ENG.REV", "MANUFACTURING"));
        var published = await owner.SubmitAsync(new(Guid.NewGuid(), null, "工程确认本产品的报价政策", Policy: policy));
        var finding = new EngineeringQuoteFindingV1(subject, published.Reference, clock.Now.AddHours(2),
            baseline == null ? "NOT_APPLICABLE" : "APPLIES", baseline == null ? null : new(baseline.Reference,
                baseline.Original.Review.Candidate.Original.Definition.RequirementSet, baseline.Original.Command.SourceCandidate,
                baseline.Original.Command.Revision, baseline.Original.Command.Configuration, baseline.Original.Manifest.Digest,
                baseline.Original.Command.ReviewPackageDigest), baseline == null ? null : new(Guid.NewGuid(), "静载", "保持 60 秒",
                1200m, clock.Now, clock.Now.AddHours(1), "试验台 3 号：保持期间无失效，原始读数 1200 N"));
        var command = new EngineeringQuoteSubmissionV1(Guid.NewGuid(), null, "工程核准本要约准确规格与技术用途", Finding: finding);
        var original = await owner.SubmitAsync(command);
        return new(owner, new(subject, harness.User, "SEAL", "QTN-ACTOR-7", published.Reference, original.Reference), command, policy, clock);
    }

    [CurrentPermissionPostgresFact]
    public async Task EngineeringQuote_service_exact_no_estimate_not_applicable_and_outer_rollback()
    {
        await using var harness = await Seed();
        var fixture = await ServiceQuote(harness);
        var query = fixture.Query;
        var observed = Assert.IsType<EngineeringQuoteDecisionV1>(await fixture.Owner.QueryAsync(query));
        Assert.True(observed.AllowedForQuote);
        Assert.False(observed.IsManufacturingPermit);
        Assert.Equal("NOT_APPLICABLE", observed.Basis!.VerificationState);
        Assert.Null(observed.Basis.Technical);
        Assert.Empty(observed.Basis.Conditions);
        Assert.Equal(fixture.Policy.Specification, observed.Basis.Specification);
        Assert.Equal(query.Decision, (await fixture.Owner.SubmitAsync(fixture.Command)).Reference);
        Assert.Equal(query.Decision, (await fixture.Owner.RecoverAsync(fixture.Command.OperationId))!.Reference);
        var uppercase = JsonSerializer.Deserialize<EngineeringQuoteQueryV1>(JsonSerializer.Serialize(query)
            .Replace(query.Subject.QuoteId.ToString(), query.Subject.QuoteId.ToString().ToUpperInvariant()))!;
        await using (var transaction = await harness.Db.Database.BeginTransactionAsync())
        {
            var native = QuoteTransaction(harness);
            var final = await fixture.Owner.RecheckForAdmissionAsync(harness.Db, native, uppercase, observed);
            Assert.Equal(observed.SubjectDigest, final.SubjectDigest);
            Assert.Same(native, QuoteTransaction(harness));
            await harness.Db.Database.ExecuteSqlRawAsync("CREATE TEMP TABLE quote_adoption(id uuid) ON COMMIT DROP");
            await harness.Db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO quote_adoption VALUES ({query.Subject.QuoteId})");
            await transaction.RollbackAsync();
        }
        Assert.True(await harness.Db.Database.SqlQueryRaw<bool>("SELECT to_regclass('pg_temp.quote_adoption') IS NULL AS \"Value\"").SingleAsync());
        await using var retry = await harness.Db.Database.BeginTransactionAsync();
        Assert.True((await fixture.Owner.RecheckForAdmissionAsync(harness.Db, QuoteTransaction(harness), query, observed)).AllowedForQuote);
        await retry.CommitAsync();
    }

    [CurrentPermissionPostgresFact]
    public async Task EngineeringQuote_custom_native_baseline_exact_load_pass_fail_never_defers_failure()
    {
        await using var harness = await Seed();
        var setup = await BaselineSetup(harness, beforeCheck: () => QuoteGrants(harness));
        var files = setup.Review.Source.Files;
        var baselines = Baselines(harness, files);
        var frozen = await baselines.FreezeAsync(setup.Command);
        var baseline = await baselines.ReadAsync(frozen.Baseline.Id);
        var specification = await Engineering(harness).ReadAsync(baseline.Original.Revision.Draft.ProductRef!.Id, null);
        var fixture = await PublishQuote(harness, specification, baseline, files);
        var owner = fixture.Owner;
        var query = fixture.Query;
        var pass = (await owner.QueryAsync(query))!;
        Assert.True(pass.AllowedForQuote);
        Assert.False(pass.IsManufacturingPermit);
        Assert.Equal("PASS", Assert.Single(pass.Basis!.RequiredNow).Result);
        Assert.Equal("MANUFACTURING", Assert.Single(pass.Basis.Conditions).RequiredBefore);
        Assert.Equal("CONDITIONAL", pass.Basis.VerificationState);
        Assert.Equal(setup.Command.TechnicalManifestDigest, pass.Basis.Technical!.TechnicalManifestDigest);
        Assert.NotEqual(pass.Basis.Technical.ReviewPackageDigest, pass.Basis.Technical.TechnicalManifestDigest);
        await using (var transaction = await harness.Db.Database.BeginTransactionAsync())
        {
            Assert.True((await owner.RecheckForAdmissionAsync(harness.Db, QuoteTransaction(harness), query, pass)).AllowedForQuote);
            await transaction.RollbackAsync();
        }
        var finding = fixture.Command.Finding!;
        var next = fixture.Command with { OperationId = Guid.NewGuid(), Previous = query.Decision };
        foreach (var invalid in new[] { finding with { Load = null }, finding with { Technical = null },
            finding with { Technical = finding.Technical! with { Baseline = baseline.Original.Command.SourceCheck } },
            finding with { Technical = finding.Technical! with { TechnicalManifestDigest = setup.Command.ReviewPackageDigest } },
            finding with { Load = finding.Load! with { Method = "预检" } } })
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.SubmitAsync(next with { Finding = invalid }));
        var failed = await owner.SubmitAsync(next with { Finding = finding with { Load = finding.Load! with
            { TestId = Guid.NewGuid(), SustainedNewtons = 990m, Report = "990 N 时断裂" } } });
        Assert.Null(await owner.QueryAsync(query));
        var failedQuery = query with { Decision = failed.Reference };
        var denied = (await owner.QueryAsync(failedQuery))!;
        Assert.False(denied.AllowedForQuote);
        Assert.Null(denied.Basis);
        Assert.Equal("REQUIRED_CURRENT_LOAD_TEST_FAILED", Assert.Single(denied.UnmetConditions));
        Assert.Equal(990m, (await owner.ReadAsync(failed.Reference))!.Finding!.Load!.SustainedNewtons);
        Assert.Equal(1200m, (await owner.ReadAsync(query.Decision))!.Finding!.Load!.SustainedNewtons);
        await using var reject = await harness.Db.Database.BeginTransactionAsync();
        Assert.Equal("REQUIRED_CURRENT_LOAD_TEST_FAILED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            owner.RecheckForAdmissionAsync(harness.Db, QuoteTransaction(harness), failedQuery, denied))).Message);
    }
}
