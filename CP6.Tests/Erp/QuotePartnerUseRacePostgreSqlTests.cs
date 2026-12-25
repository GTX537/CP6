using System.Data;
using System.Data.Common;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Oa;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Pur;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static FormalQuoteOwnerV1 DirectOwner(Harness h, DirectQuote f, IQuoteFinanceContextV1? finance = null)
    {
        var q = f.Quote;
        var authority = new OperationsOwnerV1(h.Db, new OperationsHttp { HttpContext = h.Http },
            _ => Task.FromResult(h.User), q.Catalog.Capture);
        var scope = ScopeFence(h);
        var approval = new QuoteApprovalParticipantV1(h.Db, scope, authority, q.Protection, new("REAL"),
            new QuoteDecisionSourceV1(new(h.Db, scope)), q.Host);
        var est = new EstimateSheetPriceOwnerV2(h.Db, f.Estimate.SourceFixture.Owner(h.Db), q.Protection, TimeProvider.System);
        return new(h.Db, authority, scope, new("REAL"), RealEngineering(h, q.Clock), approval, q.Protection, q.Clock,
            q.Host, est, partners: UseWorkspace(h, h.Db, q.Protection, ScopeEnvironment.ToString("D")), financeContext: finance);
    }

    private static async Task HiddenQuote(Func<Task> attempt)
    {
        var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(attempt);
        Assert.Equal((404, "OBJECT_FORBIDDEN"), (error.Status, error.Message));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Race_freeze_and_consumer_both_orders_commit_exactly_the_winner()
    {
        foreach (var freezeFirst in new[] { true, false })
        {
            var hold = new HoldUseCommit();
            await using var h = await Seed(hold);
            var f = await DirectSeal(h);
            var cmd = DirectCommand(f);
            await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
            await using var observer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
            await h.Db.Database.OpenConnectionAsync();
            await other.Database.OpenConnectionAsync();
            var workspace = UseWorkspace(h, freezeFirst ? h.Db : other, f.Quote.Protection);
            var quote = freezeFirst ? DirectOwner(h with { Db = other }, f) : f.Quote.Owner;
            var status = await PrepareUseStatus(workspace, f.Quote.Body.Customer!.Id, "FROZEN");
            var pid = ((NpgsqlConnection)h.Db.Database.GetDbConnection()).ProcessID;
            var second = ((NpgsqlConnection)other.Database.GetDbConnection()).ProcessID;
            hold.Enabled = true;
            Task first = freezeFirst ? ApplyUseStatus(workspace, status, Guid.NewGuid()) : Consume(quote, cmd);
            if (await Task.WhenAny(hold.Staged.Task, first) == first) await first;
            Task later = freezeFirst ? Consume(quote, cmd) : ApplyUseStatus(workspace, status, Guid.NewGuid());
            try
            {
                await WaitForQuoteWriter(observer, pid, second, "transactionid");
                Assert.Empty(await QuoteEffects(observer, cmd.UseKey));
            }
            finally { hold.Release.TrySetResult(); }
            await first;
            if (freezeFirst)
            {
                Assert.Equal("BP_FROZEN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => later)).Message);
                Assert.Empty(await QuoteEffects(observer, cmd.UseKey));
            }
            else
            {
                await later;
                Assert.Equal(cmd, (await quote.RecoverPartnerAsync(cmd.CommandKey)).Command);
                Assert.Equal(2, (await QuoteEffects(observer, cmd.UseKey)).Length);
                await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Consume(quote, DirectCommand(f, "ACCEPT")));
            }
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Locks_shared_legal_gate_blocks_same_scope_X_but_not_a_distinct_legal()
    {
        await using var h = await Seed();
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await using var observer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        foreach (var exclusiveFirst in new[] { false, true })
        {
            await using var left = await h.Db.Database.BeginTransactionAsync();
            await using var right = await other.Database.BeginTransactionAsync();
            await BpUseScopeGate.LockAsync(h.Db, DirectLegal, exclusiveFirst, default);
            await BpUseScopeGate.LockAsync(other, "OTHER", !exclusiveFirst, default);
            var wait = BpUseScopeGate.LockAsync(other, DirectLegal, !exclusiveFirst, default);
            try
            {
                await WaitForQuoteWriter(observer, ((NpgsqlConnection)h.Db.Database.GetDbConnection()).ProcessID,
                    ((NpgsqlConnection)other.Database.GetDbConnection()).ProcessID, "advisory");
            }
            finally { await left.RollbackAsync(); }
            await wait;
            await right.RollbackAsync();
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Approval_wrong_frozen_predecessor_actor_application_and_voters_are_rejected()
    {
        await using var h = await Seed();
        var f = await DirectSeal(h);
        var q = f.Quote;
        await using var tx = await h.Db.Database.BeginTransactionAsync();
        var store = new FormalQuoteStoreV1(h.Db, ScopeEnvironment, "REAL", q.Protection);
        var original = (await store.Version(q.Root, 1, default))!;
        var chain = await store.Trace(original, default);
        var access = new OperationsAccessV1(h.Db, q.Authority, await q.Authority.AuthorityAsync(
            FormalQuoteOwnerV1.Resource, "issue", default)) { HoldsWriteFence = true };
        await q.Approval.RecheckSealed(access, store, chain, f.Seal.State, default);
        var state = chain.Applied.Receipt.State;
        var review = state.Review!;
        FormalQuoteStoreV1.Original Replace(QuoteReviewV1 wrong) => chain.Applied with
        {
            Receipt = chain.Applied.Receipt with { State = state with { Review = wrong } }
        };
        foreach (var mutation in new[]
        {
            chain with { Draft = chain.Submission },
            chain with { Submission = chain.Submission with { Actor = q.Reviewer } },
            chain with { Applied = Replace(review with { Application = null }) },
            chain with { Applied = Replace(review with { Approvers = [h.User] }) },
            chain with { Applied = Replace(review with { Subject = review.Subject with { SubjectId = Guid.NewGuid().ToString("D") } }) },
            chain with { Applied = Replace(review with { Application = review.Application! with { DecisionId = Guid.NewGuid() } }) }
        })
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                q.Approval.RecheckSealed(access, store, mutation, f.Seal.State, default));
        await tx.RollbackAsync();
        Assert.Equal(0, await UseReceiptCount(h));
    }

    private sealed class QuoteWriteProbe : DbCommandInterceptor
    {
        internal int AbortCount;
        internal int Inserts;
        internal string? Omit;
        internal Guid? DisableVoter;
        internal Action? Late;
        internal DateTimeOffset? FinalClock;
        internal int ClockReads;
        internal List<string> Order { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand cmd,
            CommandEventData data, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            // 只替换两侧暂写后的最后一次取时，保留真实授权、原件查回和提交边界。
            if (Inserts > 0 && FinalClock is { } at && cmd.CommandText.Contains("SELECT pg_catalog.clock_timestamp() AS \"Value\""))
            {
                ClockReads++;
                var parameter = cmd.CreateParameter();
                parameter.ParameterName = "quoteBoundary";
                parameter.Value = at;
                cmd.Parameters.Add(parameter);
                cmd.CommandText = cmd.CommandText.Replace("pg_catalog.clock_timestamp()", "@quoteBoundary::timestamptz");
            }
            return ValueTask.FromResult(result);
        }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand cmd,
            CommandEventData data, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (cmd.CommandText.Contains("LOCK TABLE public.\"T_WebBusinessPartner\" IN SHARE MODE;")) Order.Add("BP");
            if (cmd.CommandText.Contains("LOCK TABLE") && cmd.CommandText.Contains("T_OrderDetail")) Order.Add("图");
            foreach (var item in cmd.Parameters.Cast<DbParameter>().Select(p => p.Value).OfType<string>())
            {
                if (item.StartsWith("formal-quote/") && item.Contains("/root/")) Order.Add("报价");
                if (item.StartsWith("engineering-quote/")) Order.Add("工程");
                if (item.StartsWith("estimate-draft/") || item.StartsWith("est-draft/")) Order.Add("估算");
            }
            if (Omit != null && cmd.CommandText.Contains("INSERT INTO " + Omit))
                return InterceptionResult<int>.SuppressWithResult(1);
            if (!cmd.CommandText.Contains("INSERT INTO main_bp.use_receipts")) return result;
            Inserts++;
            if (AbortCount > 0)
            {
                AbortCount--;
                await using var abort = cmd.Connection!.CreateCommand();
                abort.Transaction = cmd.Transaction;
                abort.CommandText = "DO $$ BEGIN RAISE EXCEPTION '报价整笔回滚' USING ERRCODE='40001'; END $$;";
                await abort.ExecuteNonQueryAsync(cancellationToken);
            }
            if (DisableVoter is { } voter)
            {
                await using var revoke = cmd.Connection!.CreateCommand();
                revoke.Transaction = cmd.Transaction;
                revoke.CommandText = """UPDATE public."Sys_Users" SET "Enable"=false WHERE "Id"=@voter""";
                var parameter = revoke.CreateParameter();
                parameter.ParameterName = "voter";
                parameter.Value = voter;
                revoke.Parameters.Add(parameter);
                Assert.Equal(1, await revoke.ExecuteNonQueryAsync(cancellationToken));
            }
            Late?.Invoke();
            return result;
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Race_apparent_success_with_either_half_missing_rolls_back()
    {
        var probe = new QuoteWriteProbe();
        await using var h = await Seed(probe);
        var f = await DirectSeal(h);
        var cmd = DirectCommand(f);
        foreach (var missing in new[] { "cp6_main_owner_v1.operations", "main_bp.use_receipts" })
        {
            probe.Omit = missing;
            Assert.Equal("OWNER_PARTICIPANT_UNPROVEN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                () => Consume(f.Quote.Owner, cmd))).Message);
            await HiddenQuote(() => f.Quote.Owner.RecoverPartnerAsync(cmd.CommandKey));
            Assert.Empty(await QuoteEffects(h.Db, cmd.UseKey));
        }
        probe.Omit = null;
        probe.DisableVoter = f.Quote.Reviewer;
        await HiddenQuote(() => Consume(f.Quote.Owner, cmd));
        Assert.Empty(await QuoteEffects(h.Db, cmd.UseKey));
        Assert.True(await h.Db.Sys_Users.Where(x => x.Id == f.Quote.Reviewer).Select(x => x.Enable).SingleAsync());
        probe.DisableVoter = null;
        Assert.Equal(cmd, (await Consume(f.Quote.Owner, cmd)).Command);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Race_confirmed_abort_restarts_whole_attempt_and_late_change_rolls_back()
    {
        var probe = new QuoteWriteProbe();
        await using var h = await Seed(probe);
        var f = await DirectSeal(h);
        var cmd = DirectCommand(f);
        var q = f.Quote;
        probe.Order.Clear();
        probe.AbortCount = 2;
        var exhausted = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Consume(q.Owner, cmd));
        Assert.Equal("TECHNICAL_RETRY", exhausted.Message);
        Assert.Equal(2, probe.Inserts);
        Assert.Empty(await QuoteEffects(h.Db, cmd.UseKey));
        probe.Late = () => q.Host.IsCurrent = false;
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Consume(q.Owner, cmd));
        Assert.Empty(await QuoteEffects(h.Db, cmd.UseKey));
        q.Host.IsCurrent = true;
        probe.Late = null;
        probe.AbortCount = 1;
        var result = await Consume(q.Owner, cmd);
        Assert.Equal(5, probe.Inserts);
        Assert.Equal(5, probe.Order.Count(item => item == "报价"));
        Assert.Equal(5, probe.Order.Count(item => item == "BP"));
        Assert.True(probe.Order.IndexOf("BP") < probe.Order.IndexOf("图"));
        Assert.True(probe.Order.IndexOf("图") < probe.Order.IndexOf("工程"));
        Assert.True(probe.Order.IndexOf("工程") < probe.Order.IndexOf("报价"));
        Assert.Equal(Digest(result), Digest(await q.Owner.RecoverPartnerAsync(cmd.CommandKey)));
        Assert.Equal(2, (await QuoteEffects(h.Db, cmd.UseKey)).Length);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Race_lost_commit_is_unknown_then_recovers_on_a_new_connection()
    {
        var lost = new CommitFault();
        await using var h = await Seed(lost);
        var f = await DirectSeal(h);
        var cmd = DirectCommand(f, "ACCEPT");
        lost.Armed = true;
        Assert.Equal("OPERATIONS_OUTCOME_UNKNOWN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => Consume(f.Quote.Owner, cmd))).Message);
        await using var observer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        var read = DirectOwner(h with { Db = observer }, f);
        var saved = await read.RecoverPartnerAsync(cmd.CommandKey);
        Assert.Equal(cmd, saved.Command);
        Assert.Equal(Digest(saved), Digest(await Consume(read, cmd)));
        Assert.Equal(2, (await QuoteEffects(observer, cmd.UseKey)).Length);
        Assert.Equal(1, await UseReceiptCount(h));
    }

    private async Task WaitForQuoteWriter(CP6Context observer, int blocker, int waiting, string expected)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        while (true)
        {
            var address = await observer.Database.SqlQuery<string>($"""
                SELECT COALESCE(l.relation::regclass::text,l.transactionid::text,l.classid::text||'/'||l.objid::text)
                    ||' '||l.locktype||' '||l.mode AS "Value"
                FROM pg_locks l WHERE l.pid={waiting} AND NOT l.granted AND {blocker}=ANY(pg_blocking_pids(l.pid))
                """).FirstOrDefaultAsync(limit.Token);
            if (address != null)
            {
                output.WriteLine($"阻塞进程 {blocker}，等待进程 {waiting}，首等 {address}");
                Assert.Contains(expected, address);
                return;
            }
            await Task.Delay(15, limit.Token);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Race_same_command_waits_on_real_IAM_before_partner()
    {
        var hold = new HoldUseCommit();
        await using var h = await Seed(hold);
        var f = await DirectSeal(h);
        var cmd = DirectCommand(f);
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await using var observer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await h.Db.Database.OpenConnectionAsync();
        await other.Database.OpenConnectionAsync();
        var another = DirectOwner(h with { Db = other }, f);
        var pid = ((NpgsqlConnection)h.Db.Database.GetDbConnection()).ProcessID;
        var second = ((NpgsqlConnection)other.Database.GetDbConnection()).ProcessID;
        hold.Enabled = true;
        var first = Consume(f.Quote.Owner, cmd);
        var ready = await Task.WhenAny(hold.Staged.Task, first);
        if (ready == first) await first;
        var concurrent = Consume(another, cmd);
        try
        {
            await WaitForQuoteWriter(observer, pid, second, "transactionid");
            Assert.Empty(await QuoteEffects(observer, cmd.UseKey));
        }
        finally { hold.Release.TrySetResult(); }
        Assert.Equal(Digest(await first), Digest(await concurrent));
        Assert.Equal(1, await UseReceiptCount(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Locks_native_identity_order_and_savepoint_generation_are_mandatory()
    {
        var counter = new QuoteRootCounter();
        await using var h = await Seed(counter);
        var f = await DirectSeal(h);
        var cmd = DirectCommand(f);
        var q = f.Quote;
        var store = new FormalQuoteStoreV1(h.Db, ScopeEnvironment, "REAL", q.Protection);
        var ws = UseWorkspace(h, h.Db, q.Protection);
        var bp = new BpUseParticipant(h.Db, q.Protection, q.Clock);
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await using var foreign = await other.Database.BeginTransactionAsync();
        foreach (var level in new[] { IsolationLevel.Serializable, IsolationLevel.ReadCommitted })
        {
            await using var tx = await h.Db.Database.BeginTransactionAsync(level);
            var native = (NpgsqlTransaction)tx.GetDbTransaction();
            var access = new OperationsAccessV1(h.Db, q.Authority,
                await q.Authority.AuthorityAsync(FormalQuoteOwnerV1.Resource, "issue", default)) { HoldsWriteFence = true };
            var original = (await store.Version(q.Root, 1, default))!;
            Task<BpUseParticipant.QuotePreparation> Prepare(NpgsqlTransaction connection) =>
                bp.PrepareQuote(connection, access, ws, original, cmd, null, new(h.Db), default);
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Prepare((NpgsqlTransaction)foreign.GetDbTransaction()));
            if (level == IsolationLevel.Serializable)
            {
                await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Prepare(native));
                await tx.RollbackAsync();
                continue;
            }
            await BpUseScopeGate.HoldIamAsync(h.Db, default);
            await tx.CreateSavepointAsync("before_bp");
            await h.Db.Database.ExecuteSqlRawAsync("""LOCK TABLE public."T_Quotation" IN ROW SHARE MODE""");
            Assert.Equal("LOCK_PLAN_UNPROVEN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Prepare(native))).Message);
            await tx.RollbackToSavepointAsync("before_bp");
            var stale = await Prepare(native);
            await stale.Verify(default);
            await tx.RollbackToSavepointAsync("before_bp");
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => stale.Verify(default));
            var current = await Prepare(native);
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => stale.Verify(default));
            await current.Verify(default);
            var second = new FormalQuoteStoreV1(h.Db, ScopeEnvironment, "REAL", q.Protection);
            foreach (var reverse in new[] { false, true })
            {
                counter.Count = 0;
                await tx.CreateSavepointAsync("before_root");
                await (reverse ? second : store).Hold("root", q.Root, default);
                await (reverse ? store : second).Hold("root", q.Root, default);
                Assert.Equal(1, counter.Count);
                await tx.RollbackToSavepointAsync("before_root");
                await store.Hold("root", q.Root, default);
                Assert.Equal(2, counter.Count);
                await tx.RollbackToSavepointAsync("before_root");
            }
            await tx.RollbackAsync();
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => current.Verify(default));
        }
        Assert.Empty(await QuoteEffects(h.Db, cmd.UseKey));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Locks_uncommitted_journal_is_not_an_original_even_after_release()
    {
        await using var h = await Seed();
        var f = await DirectSeal(h);
        var cmd = DirectCommand(f);
        await using var observer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        var owner = DirectOwner(h with { Db = observer }, f);
        await using var tx = await h.Db.Database.BeginTransactionAsync();
        await tx.CreateSavepointAsync("original");
        await tx.CreateSavepointAsync("nested");
        await new MainOwnerOperationJournalV1(h.Db).Store("Main.QTN.IsolationProbe", "PROBE/1", cmd.CommandKey,
            h.User, [1], new { action = "probe" }, [cmd.QuoteId], new { }, default);
        async Task RejectStaged()
        {
            var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => EngineeringQuoteStoreV1.RequireCommitted(h.Db, default));
            Assert.Equal("ENGINEERING_QUOTE_UNCOMMITTED", error.Message);
            Assert.Equal("EST_CALCULATION_SOURCE_UNCOMMITTED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                () => EstimateSheetPriceOwnerV2.CaptureCalculationCut(h.Db, default))).Message);
            // 原件插入触发 IAM 根更新。此处只做第二连接的原件可见性观察，不能抢先等待同一根。
            await using var read = await observer.Database.BeginTransactionAsync();
            Assert.Null(await new MainOwnerOperationJournalV1(observer).Read("Main.QTN.IsolationProbe", cmd.CommandKey, default));
            await read.CommitAsync();
        }
        await RejectStaged();
        await tx.ReleaseSavepointAsync("nested");
        await RejectStaged();
        await tx.RollbackToSavepointAsync("original");
        Assert.Null(await new MainOwnerOperationJournalV1(h.Db).Read("Main.QTN.IsolationProbe", cmd.CommandKey, default));
        await tx.RollbackAsync();
        await HiddenQuote(() => owner.RecoverPartnerAsync(cmd.CommandKey));
        Assert.Empty(await QuoteEffects(observer, cmd.UseKey));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Locks_same_key_different_body_duplicate_business_and_hidden_subkeys()
    {
        await using var h = await Seed();
        var f = await DirectSeal(h);
        var cmd = DirectCommand(f);
        var owner = f.Quote.Owner;
        await HiddenQuote(() => owner.RecoverPartnerAsync(cmd.CommandKey));
        await HiddenQuote(() => Consume(owner, cmd with { VersionNo = long.MaxValue }));
        await using var second = await Seed();
        var other = await DirectSeal(second);
        Assert.Equal(f.Seal.State.VersionNo, other.Seal.State.VersionNo);
        Assert.Equal(f.Seal.State.Revision, other.Seal.State.Revision);
        var foreign = cmd with { IfMatch = other.Seal.ETag };
        await HiddenQuote(() => owner.ReadAsync(other.Quote.Root, other.Seal.State.VersionNo));
        await HiddenQuote(() => owner.ReadAsync(Guid.NewGuid(), other.Seal.State.VersionNo));
        Assert.Equal(412, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Consume(owner, foreign))).Status);
        Assert.Empty(await QuoteEffects(h.Db, cmd.UseKey));
        var result = await Consume(owner, cmd);
        var upper = Guid.ParseExact(cmd.CommandKey.ToString("D").ToUpperInvariant(), "D");
        Assert.Equal(Digest(result), Digest(await owner.RecoverPartnerAsync(upper)));
        foreach (var changed in new[] { cmd with { Action = "ACCEPT" }, cmd with { UseKey = Guid.NewGuid() },
            cmd with { EffectId = Guid.NewGuid() }, cmd with { SealDigest = new string('a', 64) } })
            Assert.Equal("ORIGINAL_OPERATION_INPUT_CONFLICT", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                () => Consume(owner, changed))).Message);
        var duplicate = DirectCommand(f);
        Assert.Equal("USE_IDEMPOTENCY_CONFLICT", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => Consume(owner, duplicate))).Message);
        var menu = await h.Db.Sys_Menus.SingleAsync(m => m.MenuKey == FormalQuoteOwnerV1.Resource);
        await h.Db.Sys_RoleActions.Where(a => a.MenuId == menu.MenuId && a.ActionCode == "issue").ExecuteDeleteAsync();
        Assert.Equal(Digest(result), Digest(await Consume(owner, cmd)));
        await h.Db.Sys_RoleActions.Where(a => a.MenuId == menu.MenuId && a.ActionCode == "command.read").ExecuteDeleteAsync();
        await HiddenQuote(() => owner.RecoverPartnerAsync(cmd.CommandKey));
        await HiddenQuote(() => owner.RecoverPartnerAsync(Guid.NewGuid()));
        await HiddenQuote(() => Consume(owner, foreign));
        Assert.Equal(1, await UseReceiptCount(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Compatibility_legacy_serializable_enlistment_never_accepts_quote_identity()
    {
        await using var h = await Seed();
        await ProvisionWorkspace(h);
        await EnablePartnerUse(h.Db, h.Tenant);
        var protection = new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider();
        var partner = await CreateUsePartner(h, protection);
        var participant = new BpUseParticipant(h.Db, protection, TimeProvider.System);
        foreach (var isolation in new[] { IsolationLevel.ReadCommitted, IsolationLevel.Serializable })
        {
            await using var tx = await h.Db.Database.BeginTransactionAsync(isolation);
            foreach (var purpose in new[] { "SALES_NEW_SOURCE", "SALES_CONFIRM", "PURCHASE_NEW_SOURCE" })
            {
                var command = DirectUse(h, partner, purpose);
                var wrong = command with { Consumer = command.Consumer with { Owner = "Main.QTN" } };
                foreach (var attempt in isolation == IsolationLevel.Serializable ? new[] { wrong } : new[] { command, wrong })
                    Assert.Equal("OWNER_PARTICIPANT_UNPROVEN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                        () => participant.EnlistAsync(tx.GetDbTransaction(), attempt, default))).Message);
            }
            await tx.RollbackAsync();
        }
        Assert.Equal(0, await UseReceiptCount(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Gates_extra_bank_writer_both_orders_and_ledger_upgrade_rejected()
    {
        var hold = new HoldUseCommit();
        await using var h = await Seed(hold);
        var (f, bank, ledger) = await BankQuote(h);
        var cmd = DirectCommand(f);
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await using var observer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await h.Db.Database.OpenConnectionAsync();
        await other.Database.OpenConnectionAsync();
        var first = ((NpgsqlConnection)h.Db.Database.GetDbConnection()).ProcessID;
        var second = ((NpgsqlConnection)other.Database.GetDbConnection()).ProcessID;
        // 同一账套上的两种顺序都必须及时返回，读者不能在持有共享门后升级。
        foreach (var exclusive in new[] { true, false })
        {
            await using var left = await h.Db.Database.BeginTransactionAsync();
            await using var right = await other.Database.BeginTransactionAsync();
            await GlAccountScopeGateV1.Enter(h.Db, ledger, exclusive, default);
            Assert.Equal("TECHNICAL_RETRY", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                GlAccountScopeGateV1.Enter(other, ledger, !exclusive, default))).Message);
            if (!exclusive)
                Assert.Equal("FM_SCOPE_UPGRADE_DENIED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                    GlAccountScopeGateV1.Enter(h.Db, ledger, true, default))).Message);
            await right.RollbackAsync();
            await left.RollbackAsync();
        }

        Task<int> Deactivate() => other.BankAccounts.Where(x => x.Id == bank)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.IsActive, false));
        // 旧写者已进入银行表，资格读的 SHARE NOWAIT 必须退出。回滚后原意图可重试。
        await using (var writer = await other.Database.BeginTransactionAsync())
        {
            await other.Database.ExecuteSqlRawAsync("""LOCK TABLE public."Fin_BankAccount" IN ROW EXCLUSIVE MODE""");
            Assert.Equal("OWNER_PARTICIPANT_UNPROVEN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                () => Consume(f.Quote.Owner, cmd))).Message);
            Assert.Empty(await QuoteEffects(observer, cmd.UseKey));
            await writer.RollbackAsync();
        }
        // 资格先赢，实际停用写者必须等到报价提交，停用不改变已提交的原件。
        hold.Enabled = true;
        var consume = Consume(f.Quote.Owner, cmd);
        if (await Task.WhenAny(hold.Staged.Task, consume) == consume) await consume;
        var stop = Deactivate();
        try
        {
            await WaitForQuoteWriter(observer, first, second, "Fin_BankAccount");
            Assert.Empty(await QuoteEffects(observer, cmd.UseKey));
        }
        finally { hold.Release.TrySetResult(); }
        var original = await consume;
        Assert.Equal(1, await stop);
        Assert.Equal(Digest(original), Digest(await f.Quote.Owner.RecoverPartnerAsync(cmd.CommandKey)));
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Consume(f.Quote.Owner, DirectCommand(f, "ACCEPT")));
        Assert.Equal(1, await UseReceiptCount(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Gates_extra_read_only_incomplete_and_late_same_key_after_write_revocation()
    {
        await using var h = await Seed();
        var f = await DirectSeal(h);
        var cmd = DirectCommand(f);
        var owner = f.Quote.Owner;
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        var next = DirectOwner(h with { Db = other }, f);
        async Task Register(bool coverage, string writer)
        {
            await using var tx = await other.Database.BeginTransactionAsync();
            await BpUseScopeGate.LockAsync(other, DirectLegal, true, default);
            await other.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE main_bp.scopes SET coverage_complete={coverage}
                 WHERE tenant_id={h.Tenant} AND legal_entity_key={DirectLegal};
                UPDATE main_bp.use_writer_scopes SET primary_writer={writer}
                 WHERE tenant_id={h.Tenant} AND legal_entity_key={DirectLegal}
                """);
            await tx.CommitAsync();
        }
        foreach (var invalid in new[] { (true, "READ_ONLY"), (false, "WORKSPACE") })
        {
            await Register(invalid.Item1, invalid.Item2);
            Assert.Equal("OWNER_PARTICIPANT_UNPROVEN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                () => Consume(owner, cmd))).Message);
            Assert.Empty(await QuoteEffects(other, cmd.UseKey));
        }
        await Register(true, "WORKSPACE");
        await HiddenQuote(() => owner.RecoverPartnerAsync(cmd.CommandKey));
        var committed = await Consume(next, cmd);
        var menu = await other.Sys_Menus.SingleAsync(m => m.MenuKey == FormalQuoteOwnerV1.Resource);
        await other.Sys_RoleActions.Where(a => a.MenuId == menu.MenuId && a.ActionCode == "issue").ExecuteDeleteAsync();
        Assert.Equal(Digest(committed), Digest(await Consume(owner, cmd)));
        await HiddenQuote(() => Consume(owner, DirectCommand(f)));
        Assert.Equal(1, await UseReceiptCount(h));
    }

    // R8 对照。RFQ 原件以三元组排序，不能把撤回行的输入下标当成返回下标。
    [Fact]
    public void WP0440_Compatibility_Rfq_canonical_candidates_keep_withdrawal_on_the_same_business_line()
    {
        var low = Guid.Parse("10000000-0000-0000-0000-000000000001");
        var high = Guid.Parse("f0000000-0000-0000-0000-000000000002");
        var quote = Guid.NewGuid();
        foreach (var withdrawn in new[] { low, high })
        {
            var other = withdrawn == low ? high : low;
            var rows = new[]
            {
                new RfqCompared(withdrawn, quote, Guid.NewGuid(), "SUPPLIER", false, null, null, ["RFQ_QUOTE_WITHDRAWN"], null, []),
                new RfqCompared(other, quote, Guid.NewGuid(), "SUPPLIER", true, "1", "1", [], 1, [])
            };
            var compare = new RfqCompare(Guid.NewGuid().ToString("D"), "PROCUREMENT", DateTimeOffset.UtcNow,
                "CNY", new("POLICY", "1", "1"), rows.Select(r =>
                    new RfqComparisonLine(r.RfqLineId.ToString("D"), "1", "EA", [quote.ToString("D")])).ToArray());
            var bytes = RfqCommercialWire.CanonicalContent(new RfqComparisonBody(compare, rows, null), []);
            var read = RfqCommercialWire.Parse<RfqContent<RfqComparisonBody>>(bytes).Data;
            Assert.Equal(withdrawn.ToString("D"), read.Input.Lines[0].RfqLineId);
            Assert.Equal(low, read.Candidates[0].RfqLineId);
            var target = Assert.Single(read.Candidates, c => c.RfqLineId == withdrawn &&
                c.QuoteVersionId == quote && c.QuoteLineId == rows[0].QuoteLineId);
            Assert.Equal("RFQ_QUOTE_WITHDRAWN", Assert.Single(target.Reasons));
            Assert.False(target.Comparable);
            Assert.True(Assert.Single(read.Candidates, c => c.RfqLineId == other).Comparable);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Gates_ordinary_role_seals_issues_accepts_and_recovers_without_table_update()
    {
        await using var h = await Seed();
        var role = "qtn40_" + Guid.NewGuid().ToString("N");
        var admin = h.Db;
        await admin.Database.OpenConnectionAsync();
        // 配置、建单和审批均用另一条连接，业务连接切换身份后才进入封存、消费和查回。
        var sql = $"""
            CREATE ROLE {role} NOLOGIN NOSUPERUSER NOBYPASSRLS;
            DO $block$ DECLARE ns text; BEGIN
            FOR ns IN SELECT nspname FROM pg_namespace WHERE nspname='public' OR left(nspname,4)='cp6_' OR nspname='main_bp' LOOP
              EXECUTE format('GRANT USAGE ON SCHEMA %I TO {role}',ns);
              EXECUTE format('GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA %I TO {role}',ns);
              EXECUTE format('GRANT USAGE,SELECT ON ALL SEQUENCES IN SCHEMA %I TO {role}',ns);
              EXECUTE format('GRANT SELECT ON ALL TABLES IN SCHEMA %I TO {role}',ns);
              IF ns NOT IN ('main_bp','cp6_main_owner_v1') THEN
                EXECUTE format('GRANT INSERT,UPDATE ON ALL TABLES IN SCHEMA %I TO {role}',ns);
              END IF;
            END LOOP;
            END $block$;
            REVOKE INSERT,UPDATE ON public."M_Staff" FROM {role};
            GRANT INSERT ON main_bp.use_receipts,cp6_main_owner_v1.operations TO {role};
            GRANT UPDATE(revision) ON main_bp.scopes TO {role};
            GRANT UPDATE(base_cd) ON main_bp.bases,main_bp.base_grants TO {role};
            GRANT UPDATE(primary_writer) ON main_bp.use_writer_scopes TO {role};
            GRANT UPDATE(code) ON main_bp.option_values TO {role};

            """;
        await admin.Database.ExecuteSqlRawAsync(sql);
        await using var business = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await business.Database.OpenConnectionAsync();
        Assert.NotEqual(((NpgsqlConnection)admin.Database.GetDbConnection()).ProcessID,
            ((NpgsqlConnection)business.Database.GetDbConnection()).ProcessID);
        var change = $"SET ROLE {role}";
        await business.Database.ExecuteSqlRawAsync(change);
        async Task Ordinary()
        {
            Assert.True(await business.Database.SqlQuery<bool>($"""
                SELECT current_user={role} AND NOT rolsuper AND NOT rolbypassrls
                  AND current_user<>session_user AS "Value" FROM pg_roles WHERE rolname=current_user
                """).SingleAsync());
        }
        try
        {
            await Ordinary();
            foreach (var name in new[] { "main_bp.use_writer_scopes", "main_bp.scopes", "main_bp.bases",
                "main_bp.base_grants", "main_bp.option_values", "main_bp.heads", "main_bp.relations",
                "main_bp.profile_revisions", "public.\"M_Staff\"" })
            {
                await using var tx = await business.Database.BeginTransactionAsync();
                var statement = $"LOCK TABLE {name} IN SHARE MODE";
                var denied = await Assert.ThrowsAsync<PostgresException>(() => business.Database.ExecuteSqlRawAsync(statement));
                Assert.Equal("42501", denied.SqlState);
                await tx.RollbackAsync();
            }
            var f = await DirectSeal(h, restricted: business);
            await Ordinary();
            Assert.Equal(f.Seal.ETag, (await f.Quote.Owner.ReadAsync(f.Quote.Root, 1)).ETag);
            foreach (var action in new[] { "ISSUE", "ACCEPT" })
            {
                var cmd = DirectCommand(f, action);
                await Ordinary();
                var result = await Consume(f.Quote.Owner, cmd);
                Assert.Equal(cmd, result.Command);
                await Ordinary();
                Assert.Equal(Digest(result), Digest(await f.Quote.Owner.RecoverPartnerAsync(cmd.CommandKey)));
                Assert.Equal(2, (await QuoteEffects(admin, cmd.UseKey)).Length);
            }
            Assert.Equal(2, await UseReceiptCount(h));
        }
        finally { await business.Database.ExecuteSqlRawAsync("RESET ROLE"); }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Locks_committed_previous_transaction_is_not_a_self_write_on_the_same_backend()
    {
        await using var h = await Seed();
        var f = await DirectSeal(h);
        var owner = f.Quote.Owner;
        var issued = await Consume(owner, DirectCommand(f));
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await h.Db.Database.OpenConnectionAsync();
        var backend = (NpgsqlConnection)h.Db.Database.GetDbConnection();
        var pid = backend.ProcessID;
        var journal = new MainOwnerOperationJournalV1(h.Db);
        const string probe = "Main.QTN.IsolationProbe";
        // 只在隔离库设置统计刷新起点，使紧随的独立提交仍可在旧统计视图中观察。
        async Task Previous()
        {
            await h.Db.Database.ExecuteSqlRawAsync("SELECT pg_stat_force_next_flush()");
            var id = Guid.NewGuid();
            await using (var prior = await h.Db.Database.BeginTransactionAsync())
            {
                await journal.Store(probe, "PROBE/1", id, h.User, [1], new { action = "probe" }, [f.Quote.Root], new { }, default);
                await prior.CommitAsync();
            }
            await using (var read = await other.Database.BeginTransactionAsync())
            {
                Assert.NotNull(await new MainOwnerOperationJournalV1(other).Read(probe, id, default));
                await read.CommitAsync();
            }
            var pending = await h.Db.Database.SqlQueryRaw<long>("""
                SELECT n_tup_ins AS "Value" FROM pg_catalog.pg_stat_xact_all_tables
                WHERE relid='cp6_main_owner_v1.operations'::regclass
                """).SingleAsync();
            output.WriteLine($"异连接已读到上笔原件，复用后端的插入计数 {pending}");
            Assert.True(pending > 0);
            Assert.False(await h.Db.Database.SqlQueryRaw<bool>("""
                SELECT EXISTS(SELECT FROM pg_locks WHERE pid=pg_backend_pid() AND granted
                    AND relation='cp6_main_owner_v1.operations'::regclass AND mode='RowExclusiveLock') AS "Value"
                """).SingleAsync());
        }
        await Previous();
        Assert.Equal(Digest(issued), Digest(await owner.RecoverPartnerAsync(issued.Command.CommandKey)));
        await Previous();
        var next = DirectCommand(f, "ACCEPT");
        Assert.Equal(next, (await Consume(owner, next)).Command);
        Assert.Equal(pid, backend.ProcessID);
        var reader = DirectOwner(h with { Db = other }, f);
        Assert.Equal(Digest(issued), Digest(await reader.RecoverPartnerAsync(issued.Command.CommandKey)));
        Assert.Equal(2, (await QuoteEffects(other, issued.Command.UseKey)).Length);
        Assert.Equal(2, (await QuoteEffects(other, next.UseKey)).Length);
        await Previous();
        Assert.NotEmpty(await EstimateSheetPriceOwnerV2.CaptureCalculationCut(h.Db, default));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Locks_parent_transaction_self_write_rejected_by_both_owners()
    {
        await using var h = await Seed();
        await using var tx = await h.Db.Database.BeginTransactionAsync();
        await new MainOwnerOperationJournalV1(h.Db).Store("Main.QTN.IsolationProbe", "PROBE/1", Guid.NewGuid(),
            h.User, [1], new { action = "probe" }, [Guid.NewGuid()], new { }, default);
        Assert.Equal("ENGINEERING_QUOTE_UNCOMMITTED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => EngineeringQuoteStoreV1.RequireCommitted(h.Db, default))).Message);
        Assert.Equal("EST_CALCULATION_SOURCE_UNCOMMITTED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => EstimateSheetPriceOwnerV2.CaptureCalculationCut(h.Db, default))).Message);
        await tx.RollbackAsync();
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Approval_rejected_withdrawn_and_abandoned_approval_require_new_round()
    {
        foreach (var path in new[] { DirectPath.Rejected, DirectPath.PendingRejected, DirectPath.Withdrawn, DirectPath.Returned,
            DirectPath.Decided, DirectPath.Revised })
        {
            output.WriteLine($"重送路径 {path}");
            await using var h = await Seed();
            var f = await DirectSeal(h, path: path);
            var q = f.Quote;
            Assert.Equal(path is DirectPath.Rejected or DirectPath.Decided ? 10 : 11, f.Seal.State.Revision);
            Assert.Equal("APPROVED", f.Seal.State.Review!.Decision);
            Assert.Null(f.Seal.State.Review.Withdrawal);
            var replay = await q.Owner.ExecuteAsync(f.Seal.OriginalRequest! with { OperationId = Guid.NewGuid() });
            Assert.Equal("NO_CHANGE", replay.Outcome);
            foreach (var action in new[] { "ISSUE", "ACCEPT" })
            {
                var cmd = DirectCommand(f, action);
                var result = await Consume(q.Owner, cmd);
                Assert.Equal(cmd, result.Command);
                Assert.Equal(2, (await QuoteEffects(h.Db, cmd.UseKey)).Length);
                Assert.Equal(Digest(result), Digest(await q.Owner.RecoverPartnerAsync(cmd.CommandKey)));
            }
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Gates_fast_application_clock_does_not_expire_live_database_evidence()
    {
        await using var h = await Seed();
        var f = await DirectSeal(h);
        var q = f.Quote;
        q.Clock.Now = q.Host.Origin!.ValidUntil.AddDays(2);
        var cmd = DirectCommand(f);
        var before = await h.Db.Database.SqlQueryRaw<DateTimeOffset>("""SELECT clock_timestamp() AS "Value" """).SingleAsync();
        var result = await Consume(q.Owner, cmd);
        var after = await h.Db.Database.SqlQueryRaw<DateTimeOffset>("""SELECT clock_timestamp() AS "Value" """).SingleAsync();
        Assert.InRange(result.RecordedAt, before, after);
        Assert.Equal(result.RecordedAt.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture),
            result.Receipt.ValidatedAt);
        Assert.Equal(2, (await QuoteEffects(h.Db, cmd.UseKey)).Length);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Race_base_grant_revocation_and_quote_observe_the_legal_gate_in_both_orders()
    {
        foreach (var revokeFirst in new[] { true, false })
        {
            var hold = new HoldUseCommit();
            await using var h = await Seed(hold);
            var f = await DirectSeal(h);
            var cmd = DirectCommand(f);
            await using var writer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
            await using var observer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
            await h.Db.Database.OpenConnectionAsync();
            await using var tx = await writer.Database.BeginTransactionAsync();
            var consumerPid = ((NpgsqlConnection)h.Db.Database.GetDbConnection()).ProcessID;
            var writerPid = ((NpgsqlConnection)writer.Database.GetDbConnection()).ProcessID;
            async Task Revoke()
            {
                await BpUseScopeGate.LockAsync(writer, DirectLegal, true, default);
                Assert.Equal(1, await writer.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE main_bp.base_grants SET can_read=false,can_manage=false
                    WHERE tenant_id={h.Tenant} AND legal_entity_key={DirectLegal} AND role_id=72 AND base_cd='BPA'
                    """));
            }
            if (revokeFirst)
            {
                await Revoke();
                var pending = Consume(f.Quote.Owner, cmd);
                try { await WaitForQuoteWriter(observer, writerPid, consumerPid, "advisory"); }
                finally { await tx.CommitAsync(); }
                await HiddenQuote(() => pending);
                Assert.Empty(await QuoteEffects(observer, cmd.UseKey));
            }
            else
            {
                hold.Enabled = true;
                var consuming = Consume(f.Quote.Owner, cmd);
                if (await Task.WhenAny(consuming, hold.Staged.Task) == consuming) await consuming;
                var pending = Revoke();
                try
                {
                    await WaitForQuoteWriter(observer, consumerPid, writerPid, "advisory");
                    Assert.Empty(await QuoteEffects(observer, cmd.UseKey));
                }
                finally { hold.Release.TrySetResult(); }
                Assert.Equal(cmd, (await consuming).Command);
                await pending;
                await tx.CommitAsync();
                Assert.Equal(2, (await QuoteEffects(observer, cmd.UseKey)).Length);
                await HiddenQuote(() => Consume(f.Quote.Owner, DirectCommand(f, "ACCEPT")));
            }
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Race_staff_change_before_and_after_final_version_check()
    {
        foreach (var disableFirst in new[] { true, false })
        {
            var hold = new HoldUseCommit();
            await using var h = await Seed(hold);
            var f = await DirectSeal(h);
            var q = f.Quote;
            var cmd = DirectCommand(f);
            await using var writer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
            async Task Disable()
            {
                Assert.Equal(1, await writer.MasterStaffs.Where(s => s.TenantId == h.Tenant &&
                    s.StaffCd == q.Body.StaffCd && s.BaseCd == q.Body.BaseCd).ExecuteUpdateAsync(
                    set => set.SetProperty(s => s.IsDeleted, true)));
            }
            if (disableFirst)
            {
                // 第三次商业读取位于两侧暂写后的终检。另一连接提交停用，必须整笔撤销。
                var count = 0;
                q.Host.AtObservation = async () =>
                {
                    if (++count == 3) await Disable();
                };
                await HiddenQuote(() => Consume(q.Owner, cmd));
                Assert.True(count >= 3);
                Assert.Empty(await QuoteEffects(writer, cmd.UseKey));
            }
            else
            {
                // 最终版本复核已完成，提交回包还未返回。后来的停用只影响下一笔。
                hold.Enabled = true;
                var consuming = Consume(q.Owner, cmd);
                if (await Task.WhenAny(consuming, hold.Staged.Task) == consuming) await consuming;
                var disabling = Disable();
                hold.Release.TrySetResult();
                await disabling;
                Assert.Equal(cmd, (await consuming).Command);
                Assert.Equal(2, (await QuoteEffects(writer, cmd.UseKey)).Length);
                var next = DirectCommand(f, "ACCEPT");
                await HiddenQuote(() => Consume(q.Owner, next));
                Assert.Empty(await QuoteEffects(writer, next.UseKey));
                Assert.Equal(cmd, (await q.Owner.RecoverPartnerAsync(cmd.CommandKey)).Command);
            }
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Race_final_clock_exactly_at_origin_deadline_rolls_back_both_staged_writes()
    {
        var probe = new QuoteWriteProbe();
        await using var h = await Seed(probe);
        var f = await DirectSeal(h);
        probe.FinalClock = f.Quote.Host.Origin!.ValidUntil;
        foreach (var action in new[] { "ISSUE", "ACCEPT" })
        {
            probe.Inserts = probe.ClockReads = 0;
            var cmd = DirectCommand(f, action);
            var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Consume(f.Quote.Owner, cmd));
            Assert.Equal((503, "QUOTE_SOURCE_UNAVAILABLE"), (error.Status, error.Message));
            Assert.Equal(1, probe.Inserts);
            Assert.Equal(1, probe.ClockReads);
            Assert.Empty(await QuoteEffects(h.Db, cmd.UseKey));
            await HiddenQuote(() => f.Quote.Owner.RecoverPartnerAsync(cmd.CommandKey));
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Race_ledger_expires_only_after_final_authority_check()
    {
        var probe = new QuoteWriteProbe();
        await using var h = await Seed(probe);
        var (f, _, ledger) = await BankQuote(h);
        var cmd = DirectCommand(f);
        probe.FinalClock = await h.Db.Database.SqlQuery<DateTimeOffset>($"""
            SELECT expires_at AS "Value" FROM cp6_fin_mfg_v1.contexts
            WHERE tenant_id={h.Tenant} AND ledger_id={ledger} AND subject_id={h.User}
            """).SingleAsync();
        probe.Inserts = 0;
        await HiddenQuote(() => Consume(f.Quote.Owner, cmd));
        Assert.Equal(1, probe.Inserts);
        Assert.Equal(1, probe.ClockReads);
        Assert.Empty(await QuoteEffects(h.Db, cmd.UseKey));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Approval_pending_rejects_wrong_person_version_round_and_unknown_event()
    {
        await using var h = await Seed();
        var f = await DirectSeal(h, path: DirectPath.Pending);
        var q = f.Quote;
        await using var tx = await h.Db.Database.BeginTransactionAsync();
        var store = new FormalQuoteStoreV1(h.Db, ScopeEnvironment, "REAL", q.Protection);
        var chain = await store.Trace((await store.Version(q.Root, 1, default))!, default);
        var access = new OperationsAccessV1(h.Db, q.Authority, await q.Authority.AuthorityAsync(
            FormalQuoteOwnerV1.Resource, "issue", default)) { HoldsWriteFence = true };
        await q.Approval.RecheckSealed(access, store, chain, f.Seal.State, default);
        var pending = chain.Withdrawal!;
        var state = pending.Receipt.State;
        var review = state.Review!;
        var request = review.Withdrawal!;
        var altered = request.Fact with { BusinessBeforeRowVersion = request.Fact.BusinessAfterRowVersion };
        var wrong = review with { Withdrawal = request with { Fact = altered,
            FactDigest = ApprovalCanonicalV2.Digest(ApprovalCanonicalV2.Bytes(altered)) } };
        foreach (var mutation in new[]
        {
            chain with { Withdrawal = null },
            chain with { Withdrawal = pending with { Actor = q.Reviewer } },
            chain with { Withdrawal = pending with { Command = pending.Command with { Action = "UNKNOWN" } } },
            chain with { Withdrawal = pending with { Receipt = pending.Receipt with { State = state with { Review = wrong } } } },
            chain with { Received = chain.Received with { Command = chain.Received.Command with { SubmissionId = Guid.NewGuid() } } },
            chain with { Submission = chain.Submission with { Command = chain.Submission.Command with { OperationId = Guid.NewGuid() } } }
        })
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                q.Approval.RecheckSealed(access, store, mutation, f.Seal.State, default));
        await tx.RollbackAsync();
        Assert.Equal(0, await UseReceiptCount(h));
    }
}
