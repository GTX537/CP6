using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Sys;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Erp;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private async Task<LedgerSample> IntentSample(Harness h)
    {
        var f = await LedgerOffer(h);
        await EngineeringAction(h, FormalQuoteOwnerV1.Resource, "order-source.prepare");
        await EngineeringAction(h, FormalQuoteOwnerV1.Resource, "order-source.read");
        return f;
    }

    private static QuoteOrderIntentInputV1 IntentInput(LedgerSample f, string reference = "首批") =>
        new(reference, f.Seal.Content.Body.Lines.Select(x => new QuoteIntentLineV1(x.LineId, x.Unit!, x.Quantity!)).ToArray());

    private static QuoteOfferHeadersV1 IntentHeaders(Guid key, string? tag = null) =>
        new([], tag == null ? [] : [tag], [], [key.ToString("D").ToUpperInvariant()]);

    private static QuoteAcceptanceController IntentApi(FormalQuoteOwnerV1 owner, Guid key, params string[] tags)
    {
        var api = AcceptanceApi(owner, key, "");
        api.Request.Headers.Remove("If-Match");
        if (tags.Length > 0) api.Request.Headers["X-Intent-If-Match"] = tags;
        return api;
    }

    private static FormalQuoteOwnerV1 IntentOwner(Harness h, LedgerSample f) =>
        DirectOwner(h, f.Offer.Fixture, evidence: f.Offer.Source);

    private static async Task DropIntentAction(Harness h, string action)
    {
        var menu = await h.Db.Sys_Menus.SingleAsync(x => x.MenuKey == FormalQuoteOwnerV1.Resource);
        Assert.Equal(1, await h.Db.Sys_RoleActions.Where(x => x.MenuId == menu.MenuId && x.RoleId == 72 &&
            x.ActionCode == action).ExecuteDeleteAsync());
    }

    private sealed class IntentProbe : DbCommandInterceptor
    {
        internal bool OmitAdoption;
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData data, InterceptionResult<int> result, CancellationToken ct = default)
        {
            if (OmitAdoption && command.CommandText.Contains("INSERT INTO cp6_main_owner_v1.operations") &&
                command.Parameters.Cast<DbParameter>().Any(p => p.Value is string owner && owner == "Main.Erp.QuoteSources.v1"))
                return ValueTask.FromResult(InterceptionResult<int>.SuppressWithResult(1));
            return ValueTask.FromResult(result);
        }

        internal bool FailAudit;
        internal bool Hold;
        internal readonly TaskCompletionSource Held = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData data,
            int result, CancellationToken ct = default)
        {
            if (!command.CommandText.Contains("INSERT INTO cp6_main_owner_v1.operations") ||
                !command.Parameters.Cast<DbParameter>().Any(p => p.Value is string s && s == "Main.Erp.QuoteIntent.v1"))
                return result;
            if (FailAudit) throw new OrderPriceCorrectionException("AUDIT_UNAVAILABLE", 503);
            if (Hold)
            {
                Held.TrySetResult();
                await Release.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);
            }
            return result;
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412B2_A1_Same_reference_two_connections_one_intent_and_two_receipts()
    {
        var probe = new IntentProbe();
        await using var h = await Seed(probe);
        var f = await IntentSample(h);
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await using var monitor = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await h.Db.Database.OpenConnectionAsync();
        await other.Database.OpenConnectionAsync();
        var left = IntentOwner(h, f);
        var right = IntentOwner(h with { Db = other }, f);
        var body = IntentInput(f);
        var first = Guid.NewGuid();
        var next = Guid.NewGuid();
        probe.Hold = true;
        var lead = left.PrepareOrderIntent(f.Root, 1, body, IntentHeaders(first), default);
        Task<QuoteIntentCommandV1> follow;
        try
        {
            if (await Task.WhenAny(lead, probe.Held.Task) == lead) await lead;
            await using (var tx = await monitor.Database.BeginTransactionAsync())
            {
                Assert.Null(await new MainOwnerOperationJournalV1(monitor).ReadCommitted("Main.Erp.QuoteIntent.v1",
                    QuoteIssueStoreV1.Address(h.User, first), default));
                await tx.RollbackAsync();
            }
            follow = right.PrepareOrderIntent(f.Root, 1, body with { Lines = body.Lines.Reverse().ToArray() }, IntentHeaders(next), default);
            await WaitForQuoteWriter(monitor, ((NpgsqlConnection)h.Db.Database.GetDbConnection()).ProcessID,
                ((NpgsqlConnection)other.Database.GetDbConnection()).ProcessID, "");
        }
        finally { probe.Release.TrySetResult(); }
        var results = await Task.WhenAll(lead, follow);
        Assert.Equal(Digest(results[0].Intent), Digest(results[1].Intent));
        Assert.Equal(first, results[0].CommandKey);
        Assert.Equal(next, results[1].CommandKey);
        Assert.Equal("PREPARED", results[0].Intent.State);
        Assert.Equal(Digest(results[0]), Digest(await right.RecoverCommand(first, default)));
        Assert.Equal(Digest(results[1]), Digest(await left.RecoverCommand(next, default)));
        var book = (await LedgerTransaction(h.Db, () => f.Store(h.Db).Read(f.Root, default)))!;
        Assert.Single(book.Intents);
        Assert.Empty(book.Set.Allocations);
        Assert.Equal(2, await UseReceiptCount(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412B2_A2_Reference_binds_version_line_unit_quantity_and_full_command()
    {
        await using var h = await Seed();
        var f = await IntentSample(h);
        var owner = IntentOwner(h, f);
        var body = IntentInput(f);
        var line = body.Lines[0];
        var key = Guid.NewGuid();
        var c = IntentApi(owner, key);
        var saved = AcceptanceData<QuoteIntentCommandV1>(c, await c.PrepareIntent(f.Root, 1, body, default));
        Assert.Equal(Digest(saved), Digest(AcceptanceData<QuoteIntentCommandV1>(c, await c.PrepareIntent(f.Root, 1, body, default))));
        Assert.Contains("COMMAND_KEY_REUSED", AcceptanceRefusal(c,
            await c.PrepareIntent(f.Root, 1, body with { ClientIntentRef = "第二批" }, default), 409));
        var other = IntentApi(owner, Guid.NewGuid());
        var control = IntentApi(owner, Guid.NewGuid());
        control.Request.Headers.IfMatch = f.Decision.IfMatch;
        AcceptanceRefusal(control, await control.PrepareIntent(f.Root, 1, body, default), 412);
        control.Request.Headers.IfMatch = f.Decision.ControlTag;
        var located = AcceptanceData<QuoteIntentCommandV1>(control, await control.PrepareIntent(f.Root, 1, body, default));
        Assert.Equal(saved.Intent.OrderIntentId, located.Intent.OrderIntentId);
        control.Request.Headers.Remove("If-Match");
        AcceptanceRefusal(control, await control.PrepareIntent(f.Root, 1, body, default), 409);
        foreach (var changed in new[] { line with { LineId = Guid.NewGuid() }, line with { Unit = "错误单位" },
                     line with { RequestedQuantity = line.RequestedQuantity == "1" ? "2" : "1" } })
            Assert.Contains("QUOTE_INTENT_CONFLICT", AcceptanceRefusal(other, await other.PrepareIntent(f.Root, 1,
                body with { Lines = [changed] }, default), 409));
        AcceptanceRefusal(other, await other.PrepareIntent(f.Root, 99, body, default), 404);
        foreach (var invalid in new[] { line with { RequestedQuantity = "0" }, line with { RequestedQuantity = "0.0000001" },
                     line with { Unit = "错" }, line with { LineId = Guid.NewGuid() }, line with { RequestedQuantity = "99999999999999" } })
            AcceptanceRefusal(other, await other.PrepareIntent(f.Root, 1, new("新引用", [invalid]), default), 422);
        AcceptanceRefusal(other, await other.PrepareIntent(f.Root, 1, new("新引用", [line, line]), default), 422);
        var result = AcceptanceData<QuoteIntentCommandV1>(other, await other.PrepareIntent(f.Root, 1,
            body with { ClientIntentRef = "第二批" }, default));
        Assert.NotEqual(saved.Intent.OrderIntentId, result.Intent.OrderIntentId);
    }

    // 只模拟销售侧在同一连接持有业务槽至提交的证明。生产入口没有该提供者。
    private sealed class IntentProof : IQuoteOrderAbsenceV1
    {
        internal string State = "ABSENT";
        internal bool LoseAtEnd;
        internal int Calls;
        internal Func<QuoteOrderAbsenceV1, QuoteOrderAbsenceV1>? Change;
        private readonly Guid id = Guid.NewGuid();
        public Task<QuoteOrderAbsenceV1?> Hold(CP6Context db, QuoteIntentSubjectV1 subject, CancellationToken ct)
        {
            Assert.NotNull(db.Database.CurrentTransaction);
            var proof = new QuoteOrderAbsenceV1(subject, SalesOrderDraftOwnerV1.Owner, id, "1", Digest(subject), State);
            Calls++;
            return Task.FromResult<QuoteOrderAbsenceV1?>(LoseAtEnd && Calls > 1 ? null : Change?.Invoke(proof) ?? proof);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412B2_A3_Cancel_wins_under_root_invalidates_plan_keeps_history_and_original()
    {
        var probe = new IntentProbe();
        await using var h = await Seed(probe);
        var f = await IntentSample(h);
        var owner = IntentOwner(h, f);
        var input = IntentInput(f);
        var first = await owner.PrepareOrderIntent(f.Root, 1, input, IntentHeaders(Guid.NewGuid()), default);
        var id = first.Intent.OrderIntentId;
        var previous = (await LedgerTransaction(h.Db, () => f.Store(h.Db).Read(f.Root, default)))!;
        var plan = f.Preview(previous.Intents.Single().Intent, previous.Set);
        await LedgerTransaction(h.Db, () => f.Store(h.Db).SavePreview(h.User, f.Root, plan, default));
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await using var monitor = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await h.Db.Database.OpenConnectionAsync();
        await other.Database.OpenConnectionAsync();
        var key = Guid.NewGuid();
        var proof = new IntentProof();
        probe.Hold = true;
        var cancel = owner.CancelOrderIntent(f.Root, id, new("客户调整批次"), IntentHeaders(key, first.Intent.ETag), default, proof);
        Task<QuoteOrderBookV1> contender;
        try
        {
            if (await Task.WhenAny(cancel, probe.Held.Task) == cancel) await cancel;
            contender = LedgerTransaction(other, () => f.Store(other).AppendAllocation(h.User, f.Root,
                new(Guid.NewGuid(), plan.PlanId, Guid.NewGuid(), Guid.NewGuid(), Digest(plan)), default));
            await WaitForQuoteWriter(monitor, ((NpgsqlConnection)h.Db.Database.GetDbConnection()).ProcessID,
                ((NpgsqlConnection)other.Database.GetDbConnection()).ProcessID, "advisory");
        }
        finally { probe.Release.TrySetResult(); }
        var cancelled = await cancel;
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => contender);
        Assert.Equal(("CANCELLED", 2L), (cancelled.Intent.State, cancelled.Intent.Revision));
        Assert.True(proof.Calls >= 2);
        var current = await owner.ReadOrderIntent(f.Root, id, default);
        Assert.Equal(Digest(cancelled.Intent), Digest(current));
        Assert.Equal(Digest(cancelled), Digest(await owner.RecoverCommand(key, default)));
        Assert.Equal(Digest(first), Digest(await owner.RecoverCommand(first.CommandKey, default)));
        Assert.Equal(Digest(cancelled), Digest(await owner.CancelOrderIntent(f.Root, id, new("客户调整批次"),
            IntentHeaders(key, first.Intent.ETag), default)));
        Assert.Equal(Digest(current), Digest((await owner.PrepareOrderIntent(f.Root, 1, input,
            IntentHeaders(Guid.NewGuid()), default)).Intent));
        var book = (await LedgerTransaction(h.Db, () => f.Store(h.Db).Read(f.Root, default)))!;
        Assert.Single(book.Previews);
        Assert.Empty(book.Claims);
        Assert.Equal(Digest(previous.Set), Digest(book.Set));
        Assert.Equal(2, await UseReceiptCount(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412B2_A4_Only_a_single_bound_tag_and_stable_independent_absence_can_cancel()
    {
        await using var h = await Seed();
        var f = await IntentSample(h);
        var owner = IntentOwner(h, f);
        async Task<QuoteOrderIntentReadV1> Prepare(string reference) => (await owner.PrepareOrderIntent(f.Root, 1,
            IntentInput(f, reference), IntentHeaders(Guid.NewGuid()), default)).Intent;
        var a = await Prepare("甲");
        var b = await Prepare("乙");
        var key = Guid.NewGuid();
        async Task<string> Reject(int status, params string[] tags)
        {
            var c = IntentApi(owner, key, tags);
            return AcceptanceRefusal(c, await c.CancelIntent(f.Root, a.OrderIntentId, new("客户调整"), default), status);
        }
        await Reject(428);
        await Reject(412, b.ETag);
        await Reject(400, a.ETag, a.ETag);
        foreach (var tag in new[] { "*", "W/" + a.ETag, a.ETag + "," + b.ETag, "\"\"" }) await Reject(400, tag);
        Assert.Contains("QUOTE_ORDER_ABSENCE_UNPROVEN", await Reject(503, a.ETag));
        foreach (var proof in new IntentProof[]
        {
            new() { State = "UNKNOWN" }, new() { State = "COMMITTED" }, new() { LoseAtEnd = true },
            new() { Change = p => p with { Owner = "Main.QTN" } }, new() { Change = p => p with { ProofId = Guid.Empty } },
            new() { Change = p => p with { Version = "" } }, new() { Change = p => p with { Digest = null! } },
            new() { Change = p => p with { Subject = p.Subject with { IntentId = b.OrderIntentId } } }
        })
        {
            var refusal = await Assert.ThrowsAsync<FormalQuoteOwnerV1.OfferRolledBack>(() => owner.CancelOrderIntent(f.Root,
                a.OrderIntentId, new("客户调整"), IntentHeaders(key, a.ETag), default, proof));
            Assert.Equal("QUOTE_ORDER_ABSENCE_UNPROVEN", refusal.Refusal.Message);
        }
        Assert.Equal("PREPARED", (await owner.ReadOrderIntent(f.Root, a.OrderIntentId, default)).State);
        var store = f.Store(h.Db);
        var book = (await LedgerTransaction(h.Db, () => store.Read(f.Root, default)))!;
        var plan = f.Preview(book.Intents.Single(x => x.Intent.IntentId == a.OrderIntentId).Intent, book.Set);
        await LedgerTransaction(h.Db, () => store.SavePreview(h.User, f.Root, plan, default));
        await LedgerTransaction(h.Db, () => store.AppendAllocation(h.User, f.Root,
            new(Guid.NewGuid(), plan.PlanId, Guid.NewGuid(), Guid.NewGuid(), Digest(plan)), default));
        var committed = await owner.ReadOrderIntent(f.Root, a.OrderIntentId, default);
        Assert.Equal("COMMITTED", committed.State);
        await Reject(412, a.ETag);
        await Reject(409, committed.ETag);
        await owner.CancelOrderIntent(f.Root, b.OrderIntentId, new("仅取消乙"), IntentHeaders(key, b.ETag), default, new IntentProof());
        var after = (await LedgerTransaction(h.Db, () => store.Read(f.Root, default)))!;
        Assert.Single(after.Claims);
        Assert.Empty(after.Releases);
        Assert.Equal(2, after.Set.AllocationSetRevision);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412B2_B1_Bidirectional_command_collisions_do_not_bypass_hidden_receipts()
    {
        await using var h = await Seed();
        var f = await IntentSample(h);
        var owner = IntentOwner(h, f);
        var key = Guid.NewGuid();
        var input = IntentInput(f);
        var saved = await owner.PrepareOrderIntent(f.Root, 1, input, IntentHeaders(key), default);
        async Task NewHitsOld(Guid old, int status)
        {
            var c = IntentApi(owner, old);
            var body = AcceptanceRefusal(c, await c.PrepareIntent(f.Root, 1, IntentInput(f, "另一引用"), default), status);
            if (status == 409) Assert.Contains("COMMAND_KEY_REUSED", body);
        }
        async Task OldHitsNew(int status)
        {
            var old = AcceptanceApi(owner, key, f.Decision.IfMatch);
            var body = AcceptanceRefusal(old, await old.Accept(f.Root, 1, f.Decision.Request, default), status);
            if (status == 409) Assert.Contains("COMMAND_KEY_REUSED", body);
        }
        await NewHitsOld(f.Decision.CommandKey, 409);
        await NewHitsOld(f.Offer.Issued.CommandKey, 409);
        await OldHitsNew(409);
        Assert.Equal(f.Decision, await owner.RecoverCommand(f.Decision.CommandKey, default));
        await DropIntentAction(h, "customer.evidence.read");
        await NewHitsOld(f.Decision.CommandKey, 404);
        Assert.Equal(Digest(saved), Digest(await owner.RecoverCommand(key, default)));
        await EngineeringAction(h, FormalQuoteOwnerV1.Resource, "customer.evidence.read");
        await DropIntentAction(h, "order-source.read");
        await OldHitsNew(404);
        Assert.Single((await LedgerTransaction(h.Db, () => f.Store(h.Db).Read(f.Root, default)))!.Intents);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412B2_B2_Serialization_commit_loss_replay_and_revocation_keep_one_original()
    {
        var probe = new QuoteCommitProbe();
        await using var h = await Seed(probe);
        var f = await IntentSample(h);
        var owner = IntentOwner(h, f);
        var key = Guid.NewGuid();
        var c = IntentApi(owner, key);
        var input = IntentInput(f);
        probe.Armed = true;
        var failure = AcceptanceRefusal(c, await c.PrepareIntent(f.Root, 1, input, default), 503);
        Assert.Contains("OPERATIONS_OUTCOME_UNKNOWN", failure);
        Assert.DoesNotContain("noEffectProven", failure);
        Assert.Equal(2, probe.Attempts);
        await DropIntentAction(h, "order-source.prepare");
        var saved = Assert.IsType<QuoteIntentCommandV1>(await owner.RecoverCommand(key, default));
        Assert.Equal(Digest(saved), Digest(AcceptanceData<QuoteIntentCommandV1>(c, await c.PrepareIntent(f.Root, 1, input, default))));
        var empty = IntentApi(owner, Guid.NewGuid());
        AcceptanceRefusal(empty, await empty.PrepareIntent(f.Root, 1, input, default), 404);
        Assert.Equal(2, await UseReceiptCount(h));
        Assert.Single((await LedgerTransaction(h.Db, () => f.Store(h.Db).Read(f.Root, default)))!.Intents);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412B2_B3_Read_gate_hides_missing_subkeys_scope_actor_fields_and_conflicts()
    {
        await using var h = await Seed();
        var f = await IntentSample(h);
        var owner = IntentOwner(h, f);
        var key = Guid.NewGuid();
        var input = IntentInput(f);
        var saved = await owner.PrepareOrderIntent(f.Root, 1, input, IntentHeaders(key), default);
        var id = saved.Intent.OrderIntentId;
        var c = IntentApi(owner, key);
        var missing = AcceptanceRefusal(c, await c.Intent(f.Root, Guid.NewGuid(), default), 404);
        Assert.Equal(missing, AcceptanceRefusal(c, await c.Intent(Guid.NewGuid(), id, default), 404));
        Assert.Equal(missing, AcceptanceRefusal(c, await c.PrepareIntent(f.Root, 2, input, default), 404));
        async Task HiddenCommand(FormalQuoteOwnerV1 target, Guid command)
        {
            var api = OfferController(f.Offer.Fixture.Quote with { Owner = target }, command, "");
            var absent = Assert.IsType<ObjectResult>(await api.Recover(command, default));
            Assert.Equal(404, absent.StatusCode);
            Assert.Equal("no-store", api.Response.Headers.CacheControl.ToString());
            Assert.Equal(missing, JsonSerializer.Serialize(absent.Value));
        }
        await HiddenCommand(owner, Guid.NewGuid());
        await HiddenCommand(IntentOwner(h with { User = f.Offer.Fixture.Quote.Reviewer }, f), key);
        await using var other = await Seed();
        await HiddenCommand(IntentOwner(other, f), key);
        async Task Hidden()
        {
            await HiddenCommand(owner, key);
            await HiddenCommand(owner, Guid.NewGuid());
            Assert.Equal(missing, AcceptanceRefusal(c, await c.Intent(f.Root, id, default), 404));
            Assert.Equal(missing, AcceptanceRefusal(c, await c.Intent(f.Root, Guid.NewGuid(), default), 404));
            Assert.Equal(missing, AcceptanceRefusal(c, await c.PrepareIntent(f.Root, 1,
                input with { ClientIntentRef = "不同" }, default), 404));
            var cancel = IntentApi(owner, Guid.NewGuid(), $"\"QTN-INTENT:{id:D}:99\"");
            Assert.Equal(missing, AcceptanceRefusal(cancel, await cancel.CancelIntent(f.Root, id, new("取消"), default), 404));
        }
        f.Offer.Fixture.Quote.Host.Enabled = false;
        await Hidden();
        f.Offer.Fixture.Quote.Host.Enabled = true;
        await DropIntentAction(h, "command.read");
        await HiddenCommand(owner, key);
        Assert.Equal(id, (await owner.ReadOrderIntent(f.Root, id, default)).OrderIntentId);
        await EngineeringAction(h, FormalQuoteOwnerV1.Resource, "command.read");
        foreach (var action in new[] { "order-source.read", "source.read", "query" })
        {
            await DropIntentAction(h, action);
            await Hidden();
            await EngineeringAction(h, FormalQuoteOwnerV1.Resource, action);
        }
        var scopes = h.Db.Sys_RoleDataScopes.Where(x => x.RoleId == 72 && x.ResourceKey == FormalQuoteOwnerV1.Resource);
        Assert.Equal(1, await scopes.ExecuteUpdateAsync(s => s.SetProperty(x => x.ScopeType, 4)));
        await Hidden();
        Assert.Equal(1, await scopes.ExecuteUpdateAsync(s => s.SetProperty(x => x.ScopeType, 5)));
        h.Db.Sys_RoleFieldPerms.Add(new() { RoleId = 72, ResourceKey = FormalQuoteOwnerV1.Resource,
            FieldName = "Amount", Access = 3 });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        await Hidden();
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412B2_B4_Audit_failure_rolls_back_and_staged_commands_are_not_observed()
    {
        var probe = new IntentProbe();
        await using var h = await Seed(probe);
        var f = await IntentSample(h);
        var owner = IntentOwner(h, f);
        var key = Guid.NewGuid();
        var c = IntentApi(owner, key);
        var input = IntentInput(f);
        probe.FailAudit = true;
        Assert.Contains("noEffectProven", AcceptanceRefusal(c, await c.PrepareIntent(f.Root, 1, input, default), 503));
        Assert.Null(await LedgerTransaction(h.Db, () => f.Store(h.Db).Read(f.Root, default)));
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.RecoverCommand(key, default))).Status);
        probe.FailAudit = false;
        var vault = new QuoteIssueStoreV1(h.Db, ScopeEnvironment, "REAL", f.Offer.Fixture.Quote.Protection);
        await using (var tx = await h.Db.Database.BeginTransactionAsync())
        {
            await tx.CreateSavepointAsync("before");
            await tx.CreateSavepointAsync("staged");
            await new MainOwnerOperationJournalV1(h.Db).Store("Main.Erp.QuoteIntent.v1", "QTN-INTENT/1",
                QuoteIssueStoreV1.Address(h.User, key), h.User, [1], "隔离暂写", [f.Root, ScopeEnvironment], new { }, default);
            async Task Uncommitted() => Assert.Equal("ENGINEERING_QUOTE_UNCOMMITTED",
                (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => vault.OriginalIntent(h.User, key, default))).Message);
            await Uncommitted();
            await tx.ReleaseSavepointAsync("staged");
            await Uncommitted();
            await tx.RollbackToSavepointAsync("before");
            Assert.Null(await vault.OriginalIntent(h.User, key, default));
            await tx.RollbackAsync();
        }
        var saved = await owner.PrepareOrderIntent(f.Root, 1, input, IntentHeaders(key), default);
        Assert.Equal(Digest(saved), Digest(await owner.RecoverCommand(key, default)));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412B2_D2_Revoked_acceptance_blocks_new_work_and_successor_cannot_reuse_reference()
    {
        await using var h = await Seed();
        var f = await IntentSample(h);
        var owner = IntentOwner(h, f);
        var q = f.Offer.Fixture.Quote;
        var body = IntentInput(f);
        var saved = await owner.PrepareOrderIntent(f.Root, 1, body, IntentHeaders(Guid.NewGuid()), default);
        f.Offer.Source.Reply("REVOKE_ACCEPTANCE", f.Decision.RecordedAt.AddTicks(10));
        var stop = AcceptanceApi(owner, Guid.NewGuid(), f.Decision.ControlTag);
        var request = (await AcceptancePlan(f.Offer, stop)).Request;
        Assert.Equal("WITHDRAWN", AcceptanceData<QuoteActionReceiptV1>(stop, await stop.Accept(f.Root, 1, request, default)).Status);
        var other = IntentApi(owner, Guid.NewGuid());
        Assert.Contains("QUOTE_NOT_ACCEPTED", AcceptanceRefusal(other,
            await other.PrepareIntent(f.Root, 1, IntentInput(f, "后批"), default), 409));
        var next = AcceptanceApi(owner, Guid.NewGuid(), f.Offer.Fixture.Seal.ETag);
        AcceptanceData<QuoteActionReceiptV1>(next, await next.Negotiate(f.Root, 1, new("重新协商"), default));
        var draft = await SaveOffer(q with { Created = await owner.ReadAsync(f.Root) });
        var review = await owner.ExecuteAsync(q.Command(draft, "SUBMIT") with { Engineering = q.Technical });
        Assert.Equal(2, (await f.Offer.Fixture.Approve(review)).State.VersionNo);
        Assert.Contains("QUOTE_INTENT_CONFLICT", AcceptanceRefusal(other,
            await other.PrepareIntent(f.Root, 2, body, default), 409));
        Assert.Equal(Digest(saved), Digest(await owner.RecoverCommand(saved.CommandKey, default)));
        Assert.Equal(Digest(saved.Intent), Digest(await owner.ReadOrderIntent(f.Root, saved.Intent.OrderIntentId, default)));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412B2_D3_Empty_observation_then_late_commit_and_waiting_same_key_have_one_effect()
    {
        var probe = new IntentProbe();
        await using var h = await Seed(probe);
        var f = await IntentSample(h);
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await using var monitor = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await h.Db.Database.OpenConnectionAsync();
        await other.Database.OpenConnectionAsync();
        var owner = IntentOwner(h, f);
        var follow = IntentOwner(h with { Db = other }, f);
        var key = Guid.NewGuid();
        var body = IntentInput(f);
        var headers = IntentHeaders(key);
        probe.Hold = true;
        var lead = owner.PrepareOrderIntent(f.Root, 1, body, headers, default);
        Task<QuoteIntentCommandV1> retry;
        try
        {
            if (await Task.WhenAny(lead, probe.Held.Task) == lead) await lead;
            var vault = new QuoteIssueStoreV1(monitor, ScopeEnvironment, "REAL", f.Offer.Fixture.Quote.Protection);
            Assert.Null(await LedgerTransaction(monitor, () => vault.OriginalIntent(h.User, key, default)));
            retry = follow.PrepareOrderIntent(f.Root, 1, body, headers, default);
            await WaitForQuoteWriter(monitor, ((NpgsqlConnection)h.Db.Database.GetDbConnection()).ProcessID,
                ((NpgsqlConnection)other.Database.GetDbConnection()).ProcessID, "");
        }
        finally { probe.Release.TrySetResult(); }
        var pair = await Task.WhenAll(lead, retry);
        Assert.Equal(Digest(pair[0]), Digest(pair[1]));
        Assert.Single((await LedgerTransaction(h.Db, () => f.Store(h.Db).Read(f.Root, default)))!.Intents);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412B2_D4_Previous_envelope_bytes_and_digest_survive_cancellation()
    {
        await using var h = await Seed();
        var f = await IntentSample(h);
        var intent = f.Intent();
        var store = f.Store(h.Db);
        await LedgerTransaction(h.Db, () => store.Prepare(h.User, intent, default));
        var vault = new QuoteIssueStoreV1(h.Db, ScopeEnvironment, "REAL", f.Offer.Fixture.Quote.Protection);
        await using (var tx = await h.Db.Database.BeginTransactionAsync())
        {
            const string ledger = "Main.Erp.QuoteAllocation.v1";
            var id = await h.Db.Database.SqlQuery<Guid>($"""
                SELECT operation_id AS "Value" FROM cp6_main_owner_v1.operations WHERE tenant_id={h.Tenant}
                    AND owner={ledger} AND object_ids[1]={f.Root}
                """).SingleAsync();
            var row = (await new MainOwnerOperationJournalV1(h.Db).ReadCommitted(ledger, id, default))!;
            var legacy = new { Tenant = h.Tenant, Environment = ScopeEnvironment, Root = f.Root, Sequence = 1L,
                Previous = (string?)null, Actor = h.User, Id = id, Intent = intent, Preview = (QuoteOrderPreviewV1?)null,
                Claim = (QuoteOrderClaimV1?)null, Release = (QuoteReleaseHistoryV1?)null };
            var original = vault.Open<JsonDocument>($"allocation/{id:D}", row.Input!);
            using (original) Assert.Equal(JsonSerializer.Serialize(legacy), original.RootElement.GetRawText());
            Assert.Equal(MainOwnerOperationJournalV1.Encode(Digest(legacy)), row.Result);
            await tx.CommitAsync();
        }
        var owner = IntentOwner(h, f);
        var current = await owner.ReadOrderIntent(f.Root, intent.IntentId, default);
        await owner.CancelOrderIntent(f.Root, intent.IntentId, new("结束准备"), IntentHeaders(Guid.NewGuid(), current.ETag),
            default, new IntentProof());
        var after = (await LedgerTransaction(h.Db, () => store.Read(f.Root, default)))!;
        Assert.Equal("CANCELLED", Assert.Single(after.Intents).State);
    }

    private sealed class IntentHttpPermissions(Harness h) : IPermissionService
    {
        public Task<bool> HasMenuAsync(string menu) => h.Db.Sys_Menus.AnyAsync(x => x.MenuKey == menu);
        public Task<bool> HasActionAsync(string menu, string action) => h.Db.Sys_RoleActions.AnyAsync(x =>
            x.RoleId == 72 && x.ActionCode == action && h.Db.Sys_Menus.Any(m => m.MenuId == x.MenuId && m.MenuKey == menu));
    }

    private sealed class IntentClockOrder : DbCommandInterceptor
    {
        internal bool Observe;
        internal readonly List<string> Reads = [];
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken ct = default)
        {
            if (Observe && command.CommandText.Contains("Sys_MenuAction")) Reads.Add("权限");
            if (Observe && command.CommandText.Contains("pg_catalog.clock_timestamp()")) Reads.Add("期限");
            return ValueTask.FromResult(result);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412B2_Source_intake_expiry_after_authorization_hides_current_and_original()
    {
        var order = new IntentClockOrder();
        var clock = new QuoteWriteProbe();
        await using var h = await Seed(order, clock);
        await using var bridge = await MappingOwnerFixture.Start(h.Tenant, DirectLegal, new Uri(OwnedHttpPort.Url()).Port);
        using var http = new HttpClient();
        var intake = new QuoteIntake(bridge, http);
        var offer = await PublishOffer(h, await DirectSeal(h, intake: intake, saveOffer: SaveOffer, sealOffer: SealOffer), new());
        var owner = DirectOwner(h, offer.Fixture, source: intake, evidence: offer.Source);
        var c = AcceptanceApi(owner, Guid.NewGuid(), offer.Issued.IssuedTag);
        var accepted = AcceptanceData<QuoteAcceptanceReceiptV1>(c,
            await c.Accept(offer.Root, 1, (await AcceptancePlan(offer, c)).Request, default));
        await EngineeringAction(h, FormalQuoteOwnerV1.Resource, "order-source.prepare");
        await EngineeringAction(h, FormalQuoteOwnerV1.Resource, "order-source.read");
        var body = IntentInput(new(offer, accepted));
        var reply = await owner.PrepareOrderIntent(offer.Root, 1, body, IntentHeaders(Guid.NewGuid()), default);
        order.Observe = true;
        var id = reply.Intent.OrderIntentId;
        Assert.Equal(id, (await owner.ReadOrderIntent(offer.Root, id, default)).OrderIntentId);
        Assert.Contains("权限", order.Reads);
        Assert.Equal("期限", order.Reads.Last());
        clock.BeforeFirstUse = true;
        clock.FinalClock = intake.Until.AddMinutes(1);
        var api = IntentApi(owner, Guid.NewGuid());
        var absent = AcceptanceRefusal(api, await api.Intent(offer.Root, Guid.NewGuid(), default), 404);
        Assert.Equal(absent, AcceptanceRefusal(api, await api.Intent(offer.Root, id, default), 404));
        var recovery = OfferController(offer.Fixture.Quote with { Owner = owner }, reply.CommandKey, "");
        var hidden = Assert.IsType<ObjectResult>(await recovery.Recover(reply.CommandKey, default));
        Assert.Equal(404, hidden.StatusCode);
        Assert.Equal(absent, JsonSerializer.Serialize(hidden.Value));
        Assert.Equal(absent, AcceptanceRefusal(api, await api.PrepareIntent(offer.Root, 1,
            body with { ClientIntentRef = "过期时准备" }, default), 404));
        clock.FinalClock = null;
        Assert.Equal(Digest(reply), Digest(await owner.RecoverCommand(reply.CommandKey, default)));
        Assert.Equal(2, await UseReceiptCount(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412B2_D1_Http_member_round_trip_strict_body_no_store_and_same_hidden_bytes()
    {
        await using var h = await Seed();
        var f = await IntentSample(h);
        var group = "intent_group_" + Guid.NewGuid().ToString("N");
        var member = "intent_member_" + Guid.NewGuid().ToString("N");
        await h.Db.Database.ExecuteSqlRawAsync(QuoteGroupGrants(group, member));
        await using var db = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await db.Database.OpenConnectionAsync();
        var role = $"SET ROLE {member}";
        await db.Database.ExecuteSqlRawAsync(role);
        try
        {
            var scoped = h with { Db = db };
            var url = OwnedHttpPort.Url();
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls(url);
            builder.Logging.ClearProviders();
            builder.Services.AddControllers().AddApplicationPart(typeof(QuoteAcceptanceController).Assembly);
            builder.Services.AddAuthorization();
            builder.Services.AddSingleton(IntentOwner(scoped, f));
            builder.Services.AddSingleton<IPermissionService>(new IntentHttpPermissions(scoped));
            await using var app = builder.Build();
            app.Use(async (context, next) =>
            {
                context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier,
                    h.User.ToString("D"))], "SIMULATED"));
                await next();
            });
            app.UseAuthorization();
            app.MapControllers();
            await app.StartAsync();
            using var client = new HttpClient { BaseAddress = new Uri(url + "/api/main/v1/quotations/") };
            var key = Guid.NewGuid();
            var root = f.Root.ToString("D").ToUpperInvariant();
            var uri = $"{root}/versions/1/order-intents";
            var body = IntentInput(f);
            async Task<byte[]> Send(string route, HttpStatusCode expected, object? input = null, string? tag = null)
            {
                using var request = new HttpRequestMessage(input == null ? HttpMethod.Get : HttpMethod.Post, route);
                if (input != null)
                {
                    request.Headers.Add("Idempotency-Key", (tag == null ? key : Guid.NewGuid()).ToString("D").ToUpperInvariant());
                    if (tag != null) request.Headers.Add("X-Intent-If-Match", tag);
                    request.Content = JsonContent.Create(input);
                }
                using var response = await client.SendAsync(request);
                Assert.Equal(expected, response.StatusCode);
                Assert.True(response.Headers.CacheControl?.NoStore);
                return await response.Content.ReadAsByteArrayAsync();
            }
            await Send(uri, HttpStatusCode.BadRequest, new { body.ClientIntentRef, body.Lines, actor = h.User });
            await Send(uri, HttpStatusCode.BadRequest, new { body.ClientIntentRef, lines = new[] {
                new { body.Lines[0].LineId, body.Lines[0].Unit, body.Lines[0].RequestedQuantity, amount = "1" } } });
            var prepared = await Send(uri, HttpStatusCode.OK, body);
            var result = JsonSerializer.Deserialize<JsonElement>(prepared).GetProperty("data")
                .Deserialize<QuoteIntentCommandV1>(JsonSerializerOptions.Web)!;
            var target = $"{root}/order-intents/{result.Intent.OrderIntentId:D}";
            var read = await Send(target, HttpStatusCode.OK);
            Assert.Equal(Digest(result.Intent), Digest(JsonSerializer.Deserialize<JsonElement>(read).GetProperty("data")
                .Deserialize<QuoteOrderIntentReadV1>(JsonSerializerOptions.Web)));
            Assert.Equal(prepared, await Send($"commands/{key:D}", HttpStatusCode.OK));
            await Send(target + "/cancel", HttpStatusCode.ServiceUnavailable, new { reason = "调整" }, result.Intent.ETag);
            var missing = await Send($"{root}/order-intents/{Guid.NewGuid():D}", HttpStatusCode.NotFound);
            Assert.Equal(missing, await Send($"commands/{Guid.NewGuid():D}", HttpStatusCode.NotFound));
            await DropIntentAction(h, "order-source.prepare");
            Assert.Equal(prepared, await Send(uri, HttpStatusCode.OK, body));
            await DropIntentAction(h, "order-source.read");
            Assert.Equal(missing, await Send(target, HttpStatusCode.NotFound));
            Assert.Equal(missing, await Send($"commands/{key:D}", HttpStatusCode.NotFound));
            Assert.Equal(missing, await Send(uri, HttpStatusCode.NotFound, body));
            Assert.Equal(2, await UseReceiptCount(h));
            await app.StopAsync();
        }
        finally { await db.Database.ExecuteSqlRawAsync("RESET ROLE"); }
    }
}
