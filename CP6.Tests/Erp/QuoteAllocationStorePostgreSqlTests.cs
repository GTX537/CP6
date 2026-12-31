using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private sealed record LedgerSample(PublishedOffer Offer, QuoteAcceptanceReceiptV1 Decision)
    {
        internal Guid Root => Offer.Root;
        internal QuoteSealedV1 Seal => Offer.Fixture.Seal.State.Version!;
        internal QuoteAllocationStoreV1 Store(CP6Context db) =>
            new(db, ScopeEnvironment, "REAL", Offer.Fixture.Quote.Protection);
        internal QuoteOrderIntentV1 Intent(string reference = "项目一") =>
            new(Root, 1, Seal.Digest, Decision.DecisionId, Decision.DecisionDigest, Guid.NewGuid(), reference,
                [new(Seal.Content.Body.Lines[0].LineId, Seal.Content.Body.Lines[0].Quantity!)]);
        internal QuoteOrderPreviewV1 Preview(QuoteOrderIntentV1 intent, QuoteAllocationSetV1 set)
        {
            var v = Seal.Content;
            // 只模拟尚未派工的共同门水位，不签发可执行计划。
            var proof = Digest(Root);
            var expected = new QuoteOrderVectorV1(Offer.Fixture.Seal.State.Revision, 1, Decision.ControlTag,
                1, Digest(intent), 1, Decision.Fact.Digest, v.Review.SubmissionId,
                [new(v.Review.SubmissionId, 1, proof)], proof, proof,
                [new("测试来源", "1", 1, proof)], 1, proof);
            return new(Guid.NewGuid(), intent.IntentId, expected, Allocate(v, set, intent.Lines));
        }
    }

    private async Task<LedgerSample> LedgerOffer(Harness h)
    {
        var offer = await PublishOffer(h, await DirectSeal(h, saveOffer: SaveOffer, sealOffer: SealOffer), new());
        var owner = DirectOwner(h, offer.Fixture, evidence: offer.Source);
        var c = AcceptanceApi(owner, Guid.NewGuid(), offer.Issued.IssuedTag);
        var request = (await AcceptancePlan(offer, c)).Request;
        return new(offer, AcceptanceData<QuoteAcceptanceReceiptV1>(c, await c.Accept(offer.Root, 1, request, default)));
    }

    private static async Task<T> LedgerTransaction<T>(CP6Context db, Func<Task<T>> action)
    {
        await using var tx = await db.Database.BeginTransactionAsync();
        var result = await action();
        await tx.CommitAsync();
        return result;
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412B1_Ordinary_member_writes_under_root_then_loses_access()
    {
        const string migration = "20270117100000_QuoteAllocationLedgerV1";
        await using var installed = server.Context(new TenantContext());
        var prior = installed.Database.GetMigrations().TakeWhile(x => x != migration).Last();
        var database = await server.CreateIsolatedDatabaseAsync(prior);
        await using var h = await SeedForDatabase(database);
        var group = "ledger_group_" + Guid.NewGuid().ToString("N");
        var member = "ledger_member_" + Guid.NewGuid().ToString("N");
        var grants = $"""
            CREATE ROLE {group} NOLOGIN;
            CREATE ROLE {member} LOGIN INHERIT;
            GRANT {group} TO {member};
            GRANT USAGE ON SCHEMA cp6_quote_v1,cp6_main_owner_v1 TO {group};
            GRANT USAGE ON SCHEMA cp6_authentication_v1,cp6_platform_admin_guard_v1 TO {group};
            GRANT EXECUTE ON FUNCTION cp6_authentication_v1.acquire(),cp6_platform_admin_guard_v1.acquire() TO {group};
            GRANT SELECT,UPDATE(revision) ON cp6_platform_admin_guard_v1.root TO {group};
            GRANT SELECT,INSERT ON cp6_main_owner_v1.operations,cp6_quote_v1.customer_decisions,
                cp6_quote_v1.acceptance_facts,cp6_quote_v1.active_acceptances,cp6_quote_v1.controls,
                cp6_quote_v1.acceptance_plans,cp6_quote_v1.seals TO {group};
            """;
        await h.Db.Database.ExecuteSqlRawAsync(grants);
        await h.Db.GetService<IMigrator>().MigrateAsync();
        var f = await LedgerOffer(h);
        var store = f.Store(h.Db);
        var intent = f.Intent();
        await h.Db.Database.OpenConnectionAsync();
        var change = $"SET ROLE {member}";
        await h.Db.Database.ExecuteSqlRawAsync(change);
        try
        {
            var first = await LedgerTransaction(h.Db, () => store.Prepare(h.User, intent, default));
            var plan = f.Preview(intent, first.Set);
            var second = await LedgerTransaction(h.Db, () => store.SavePreview(h.User, f.Root, plan, default));
            Assert.Empty(second.Set.Allocations);
            var claim = new QuoteOrderClaimV1(Guid.NewGuid(), plan.PlanId, Guid.NewGuid(), Guid.NewGuid(), Digest(plan));
            await LedgerTransaction(h.Db, () => store.AppendAllocation(h.User, f.Root, claim, default));
            var read = await LedgerTransaction(h.Db, () => store.Read(f.Root, default));
            Assert.Equal(2, read!.Set.AllocationSetRevision);
            Assert.Equal("COMMITTED", Assert.Single(read.Intents).State);
            Assert.Equal(claim.AllocationId, Assert.Single(read.Set.Allocations).AllocationId);
            Assert.Equal(Digest(plan), Digest(Assert.Single(read.Previews)));
            await using var admin = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = h.Tenant });
            var revoke = $"REVOKE {group} FROM {member}";
            await admin.Database.ExecuteSqlRawAsync(revoke);
            var error = await Assert.ThrowsAsync<PostgresException>(() =>
                LedgerTransaction(h.Db, () => store.Read(f.Root, default)));
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, error.SqlState);
        }
        finally { await h.Db.Database.ExecuteSqlRawAsync("RESET ROLE"); }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412B1_Root_is_shared_and_savepoints_never_publish_staged_rows()
    {
        var probe = new QuoteWriteProbe();
        await using var h = await Seed(probe);
        var f = await LedgerOffer(h);
        var ledger = f.Store(h.Db);
        var formal = new FormalQuoteStoreV1(h.Db, ScopeEnvironment, "REAL", f.Offer.Fixture.Quote.Protection);
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        foreach (var reverse in new[] { false, true })
        {
            probe.Order.Clear();
            await using var tx = await h.Db.Database.BeginTransactionAsync();
            await tx.CreateSavepointAsync("before");
            async Task TakeBoth(bool ledgerFirst)
            {
                if (!ledgerFirst) await formal.Hold("root", f.Root, default);
                Assert.Null(await ledger.Read(f.Root, default));
                if (ledgerFirst) await formal.Hold("root", f.Root, default);
            }
            await TakeBoth(reverse);
            Assert.Equal(1, probe.Order.Count(x => x == "报价"));
            await tx.CreateSavepointAsync("record");
            await ledger.Prepare(h.User, f.Intent(), default);
            async Task Uncommitted()
            {
                var failure = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => ledger.Read(f.Root, default));
                Assert.Equal("ENGINEERING_QUOTE_UNCOMMITTED", failure.Message);
                Assert.Equal(0, await other.Database.SqlQuery<int>($"""
                    SELECT count(*)::int AS "Value" FROM cp6_quote_v1.order_intents WHERE tenant_id={h.Tenant}
                    """).SingleAsync());
            }
            await Uncommitted();
            await tx.ReleaseSavepointAsync("record");
            await Uncommitted();
            await tx.RollbackToSavepointAsync("before");
            await TakeBoth(!reverse);
            Assert.Equal(2, probe.Order.Count(x => x == "报价"));
            await ledger.Prepare(h.User, f.Intent(), default);
            await tx.RollbackAsync();
            Assert.Null(await LedgerTransaction(other, () => f.Store(other).Read(f.Root, default)));
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412B1_Two_connections_share_reference_and_cannot_reuse_an_occupied_plan()
    {
        await using var h = await Seed();
        var f = await LedgerOffer(h);
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        var a = f.Store(h.Db);
        var b = f.Store(other);
        var first = f.Intent();
        await other.Database.OpenConnectionAsync();
        var secondPid = ((NpgsqlConnection)other.Database.GetDbConnection()).ProcessID;
        async Task WaitForRoot(Task contender)
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            while (!await h.Db.Database.SqlQuery<bool>($"""
                SELECT pg_backend_pid()=ANY(pg_blocking_pids({secondPid})) AS "Value"
                """).SingleAsync(limit.Token))
            {
                Assert.False(contender.IsCompleted);
                await Task.Delay(20, limit.Token);
            }
        }
        await using (var tx = await h.Db.Database.BeginTransactionAsync())
        {
            await a.Prepare(h.User, first, default);
            var waiting = LedgerTransaction(other, () => b.Prepare(h.User, f.Intent(), default));
            await WaitForRoot(waiting);
            await tx.CommitAsync();
            var duplicate = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => waiting);
            Assert.Equal("QUOTE_INTENT_CONFLICT", duplicate.Message);
        }
        var second = f.Intent("项目二");
        var book = await LedgerTransaction(h.Db, () => a.Prepare(h.User, second, default));
        var left = f.Preview(first, book.Set);
        var right = f.Preview(second, book.Set);
        var bad = left.Plan.Lines[0] with { Net = "9999999999" };
        foreach (var changed in new[]
        {
            left with { Plan = left.Plan with { Lines = [bad] } },
            left with { Expected = left.Expected with { FactDigest = Digest(first) } },
            left with { Expected = left.Expected with { Sources = [] } },
            left with { IntentId = second.IntentId },
            left with { Plan = left.Plan with { Vector = left.Plan.Vector with { AllocationSetRevision = 2 } } }
        })
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                LedgerTransaction(h.Db, () => a.SavePreview(h.User, f.Root, changed, default)));
        await LedgerTransaction(h.Db, () => a.SavePreview(h.User, f.Root, left, default));
        var frozen = await LedgerTransaction(other, () => b.SavePreview(h.User, f.Root, right, default));
        Assert.Equal(2, frozen.Previews.Length);
        Assert.Empty(frozen.Set.Allocations);
        Assert.Equal(1, frozen.Set.AllocationSetRevision);
        static QuoteOrderClaimV1 Claim(QuoteOrderPreviewV1 plan) =>
            new(Guid.NewGuid(), plan.PlanId, Guid.NewGuid(), Guid.NewGuid(), Digest(plan));
        await using (var tx = await h.Db.Database.BeginTransactionAsync())
        {
            await a.AppendAllocation(h.User, f.Root, Claim(left), default);
            var blocked = LedgerTransaction(other, () => b.AppendAllocation(h.User, f.Root, Claim(right), default));
            await WaitForRoot(blocked);
            await tx.CommitAsync();
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => blocked);
        }
        var result = await LedgerTransaction(other, () => b.Read(f.Root, default));
        var used = Assert.Single(result!.Set.Allocations);
        Assert.Equal("COMMITTED", used.State);
        Assert.Equal("0", Assert.Single(used.Ranges).From);
        Assert.Equal(first.Lines[0].RequestedQuantity, used.Ranges[0].To);
        Assert.Equal(2, result.Intents.Length);
        Assert.Throws<OrderPriceCorrectionException>(() => Allocate(f.Seal.Content, result.Set, second.Lines));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412B1_Broken_journal_ranges_revisions_and_unproved_release_are_never_empty()
    {
        var probe = new QuoteWriteProbe();
        await using var h = await Seed(probe);
        var f = await LedgerOffer(h);
        var store = f.Store(h.Db);
        var intent = f.Intent();
        Task<QuoteOrderBookV1?> Read() => LedgerTransaction(h.Db, () => store.Read(f.Root, default));
        Assert.Null(await Read());
        foreach (var wrong in new[]
        {
            intent with { DecisionId = Guid.NewGuid() }, intent with { DecisionDigest = Digest(f.Root) },
            intent with { VersionNo = 2 }, intent with { SealDigest = Digest(f.Root) },
            intent with { Lines = [intent.Lines[0], intent.Lines[0]] }
        })
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                LedgerTransaction(h.Db, () => store.Prepare(h.User, wrong, default)));
        var initial = await LedgerTransaction(h.Db, () => store.Prepare(h.User, intent, default));
        var wrongEnvironment = new QuoteAllocationStoreV1(h.Db, Guid.NewGuid(), "REAL", f.Offer.Fixture.Quote.Protection);
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            LedgerTransaction(h.Db, () => wrongEnvironment.Read(f.Root, default)));
        await using var stranger = server.Context(new TenantContext { CurrentTenantId = Guid.NewGuid() });
        Assert.Null(await LedgerTransaction(stranger, () => f.Store(stranger).Read(f.Root, default)));
        var plan = f.Preview(intent, initial.Set);
        await LedgerTransaction(h.Db, () => store.SavePreview(h.User, f.Root, plan, default));
        var claim = new QuoteOrderClaimV1(Guid.NewGuid(), plan.PlanId, Guid.NewGuid(), Guid.NewGuid(), Digest(plan));
        probe.Omit = "cp6_quote_v1.allocation_ranges";
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            LedgerTransaction(h.Db, () => store.AppendAllocation(h.User, f.Root, claim, default)));
        probe.Omit = null;
        Assert.Empty((await Read())!.Set.Allocations);
        var saved = await LedgerTransaction(h.Db, () => store.AppendAllocation(h.User, f.Root, claim, default));
        // 隔离库仅在持表锁的注入事务内暂停不可变触发器，提交之前恢复。
        async Task Inject(FormattableString sql)
        {
            await using var tx = await h.Db.Database.BeginTransactionAsync();
            var table = new[] { "cp6_quote_v1.allocation_ranges", "cp6_quote_v1.order_intent_revisions",
                "cp6_main_owner_v1.operations", "cp6_quote_v1.allocation_releases" }.Single(sql.Format.Contains);
            var disable = $"ALTER TABLE {table} DISABLE TRIGGER immutable";
            var enable = $"ALTER TABLE {table} ENABLE TRIGGER immutable";
            await h.Db.Database.ExecuteSqlRawAsync(disable);
            Assert.Equal(1, await h.Db.Database.ExecuteSqlInterpolatedAsync(sql));
            await h.Db.Database.ExecuteSqlRawAsync(enable);
            await tx.CommitAsync();
        }
        async Task Damage(FormattableString damage, FormattableString restore)
        {
            await Inject(damage);
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(Read);
            await Inject(restore);
            Assert.Equal(Digest(saved), Digest(await Read()));
        }
        await Damage(
            $"UPDATE cp6_quote_v1.allocation_ranges SET upper_bound=upper_bound+1 WHERE tenant_id={h.Tenant}",
            $"UPDATE cp6_quote_v1.allocation_ranges SET upper_bound=upper_bound-1 WHERE tenant_id={h.Tenant}");
        await Damage(
            $"UPDATE cp6_quote_v1.order_intent_revisions SET revision=3 WHERE tenant_id={h.Tenant} AND revision=2",
            $"UPDATE cp6_quote_v1.order_intent_revisions SET revision=2 WHERE tenant_id={h.Tenant} AND revision=3");
        await Damage(
            $"UPDATE cp6_main_owner_v1.operations SET result_bytes=decode('00','hex') || result_bytes WHERE tenant_id={h.Tenant} AND owner='Main.Erp.QuoteAllocation.v1' AND audit_json->>'Sequence'='2'",
            $"UPDATE cp6_main_owner_v1.operations SET result_bytes=substring(result_bytes from 2) WHERE tenant_id={h.Tenant} AND owner='Main.Erp.QuoteAllocation.v1' AND audit_json->>'Sequence'='2'");
        // I11 的反向外键在提交时直接拒绝缺少销售证明的释放，原账须完整可读。
        var orphan = await Assert.ThrowsAsync<PostgresException>(() => h.Db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO cp6_quote_v1.allocation_releases(tenant_id,quote_id,allocation_id,revision,set_revision,proof_id) VALUES({h.Tenant},{f.Root},{claim.AllocationId},2,2,{Guid.NewGuid()})"));
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, orphan.SqlState);
        Assert.Equal(Digest(saved), Digest(await Read()));
        var immutable = await Assert.ThrowsAsync<PostgresException>(() => h.Db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE cp6_quote_v1.allocation_ranges SET lower_bound=lower_bound WHERE tenant_id={h.Tenant}"));
        Assert.Equal("MAIN_ORIGINAL_OPERATION_IMMUTABLE", immutable.MessageText);
        var invalid = await Assert.ThrowsAsync<PostgresException>(() => Inject(
            $"UPDATE cp6_quote_v1.allocation_ranges SET lower_bound=upper_bound WHERE tenant_id={h.Tenant}"));
        Assert.Equal(PostgresErrorCodes.CheckViolation, invalid.SqlState);
        await Inject(
            $"DELETE FROM cp6_quote_v1.allocation_ranges WHERE tenant_id={h.Tenant}");
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(Read);
    }
}
