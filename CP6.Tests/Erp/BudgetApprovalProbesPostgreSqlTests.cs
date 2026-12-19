using System.Data.Common;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Oa;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Fin;
using CP6.WebApi.Controllers.Erp;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static async Task<byte[]> RenderBudgetError(OrderPriceCorrectionException error)
    {
        var action = new ActionContext(new Microsoft.AspNetCore.Http.DefaultHttpContext(),
            new Microsoft.AspNetCore.Routing.RouteData(), new Microsoft.AspNetCore.Mvc.Abstractions.ActionDescriptor());
        var executing = new ActionExecutingContext(action, [], new Dictionary<string, object?>(), new object());
        var executed = new ActionExecutedContext(action, [], new object()) { Exception = error };
        await new OrderOwnerResultAttribute().OnActionExecutionAsync(executing, () => Task.FromResult(executed));
        var response = Assert.IsType<ObjectResult>(executed.Result);
        Assert.Equal(404, response.StatusCode);
        return JsonSerializer.SerializeToUtf8Bytes(response.Value);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1113_missing_children_and_existing_revoked_approval_have_identical_404_bytes()
    {
        await using var harness = await Seed();
        var fixture = await SetupBudgetApproval(harness);
        await using var transaction = await harness.Db.Database.BeginTransactionAsync();
        var owner = fixture.Owner;
        var environment = ScopeEnvironment.ToString("D");
        var actor = SimulatedBudgetPermission.ForUser(harness.User);
        var frame = await owner.Open(actor, fixture.Ledger, environment, default);
        var reviewer = await owner.Open(SimulatedBudgetPermission.ForUser(fixture.Reviewer), fixture.Ledger, environment, default);
        var missing = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            owner.Review(frame, ScopeEnvironment, Guid.NewGuid(), default));
        var expected = await RenderBudgetError(missing);
        Func<Task>[] unavailable =
        [
            () => owner.Detail(frame, fixture.Version, long.MaxValue, default),
            () => owner.CommandOriginal(frame, "submit", Guid.NewGuid(), default),
            () => owner.CommandOriginal(reviewer, "submit", fixture.Submit.CommandId, default),
            () => owner.Open(actor, Guid.NewGuid(), environment, default),
            () => owner.Open(actor, fixture.Ledger, Guid.NewGuid().ToString("D"), default),
            () => owner.Open(new UserPermissionContext { UserId = harness.User, ActionKeys = [] }, fixture.Ledger, environment, default),
        ];
        foreach (var action in unavailable)
        {
            var actual = await Assert.ThrowsAsync<OrderPriceCorrectionException>(action);
            Assert.Equal(expected, await RenderBudgetError(actual));
        }
        actor.ActionKeys.Remove("fin-budget:view");
        Assert.Equal(expected, await RenderBudgetError(await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => owner.Open(actor, fixture.Ledger, environment, default))));
    }

    private sealed class BudgetRootCounter : DbCommandInterceptor
    {
        internal int Count { get; private set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("FROM cp6_fin_budget_v1.roots", StringComparison.Ordinal) &&
                command.CommandText.Contains("FOR UPDATE", StringComparison.Ordinal)) Count++;
            return ValueTask.FromResult(result);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1113_root_lock_is_single_and_savepoint_rollback_forgets_it()
    {
        var counter = new BudgetRootCounter();
        await using var harness = await Seed(counter);
        var fixture = await SetupBudgetApproval(harness);
        var db = harness.Db;
        var before = counter.Count;
        await using var transaction = await db.Database.BeginTransactionAsync();
        await transaction.CreateSavepointAsync("budget_root");
        await BudgetApprovalGateV1.Lock(db, fixture.Ledger, fixture.Pending.RootId, default);
        await BudgetApprovalGateV1.Lock(db, fixture.Ledger, fixture.Pending.RootId, default);
        Assert.Equal(before + 1, counter.Count);
        await transaction.RollbackToSavepointAsync("budget_root");
        await BudgetApprovalGateV1.Lock(db, fixture.Ledger, fixture.Pending.RootId, default);
        Assert.Equal(before + 2, counter.Count);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1113_participants_reverse_order_lock_once_and_pending_activation_has_no_spendable_quota()
    {
        var counter = new BudgetRootCounter();
        await using var harness = await Seed(counter);
        var fixture = await SetupBudgetApproval(harness);
        await BindBudgetAccounts(harness, fixture);
        await PublishBudgetPolicy(harness, fixture, "REQUIRED");
        var decision = await BudgetVote(harness, fixture, "approve");
        await DeliverBudgetDecision(harness, fixture);
        var db = harness.Db;
        var accounts = await db.GlAccounts.Where(row => row.Code == "SIM-A" || row.Code == "SIM-CASH")
            .ToDictionaryAsync(row => row.Code, row => row.Id);
        var period = await db.FiscalPeriods.SingleAsync(row => row.FiscalYear == 2027 && row.PeriodNo == 1);
        var entry = new JournalEntry
        {
            Id = Guid.NewGuid(), PeriodId = period.Id, Source = VoucherSource.AP,
            VoucherDate = BudgetApprovalDate.ToDateTime(TimeOnly.MinValue),
            Lines = [new() { AccountId = accounts["SIM-A"], Debit = 60 }, new() { AccountId = accounts["SIM-CASH"], Credit = 60 }],
        };
        await AddBudgetInvoiceOriginal(db, entry, accounts["SIM-CASH"]);
        var intent = new BudgetActivationV1(Guid.NewGuid(), fixture.Original.SubmissionId, decision.Value.DecisionId,
            fixture.Pending.Rv!, null, "同一根两种参与顺序");
        await using var writer = server.Context(new CP6.Core.Services.Common.TenantContext { CurrentTenantId = harness.Tenant });
        const string policyWrite = "LOCK TABLE cp6_fin_policy_v1.controls IN SHARE ROW EXCLUSIVE MODE NOWAIT";
        var baseline = counter.Count;
        await using var transaction = await db.Database.BeginTransactionAsync();
        var frame = await fixture.Owner.Open(SimulatedBudgetPermission.ForUser(harness.User), fixture.Ledger,
            ScopeEnvironment.ToString("D"), default);
        await transaction.CreateSavepointAsync("participation");
        await Activate();
        Assert.Equal("BUDGET_ACTIVE_UNPROVEN", (await BudgetPostingGuardV1.Check(db, entry, false)).Code);
        Assert.Equal(baseline + 1, counter.Count);
        await AssertHidden();
        await transaction.RollbackToSavepointAsync("participation");
        await AssertHidden();
        Assert.Equal("BUDGET_ACTIVE_UNPROVEN", (await BudgetPostingGuardV1.Check(db, entry, false)).Code);
        await Activate();
        Assert.Equal(baseline + 2, counter.Count);
        await using (var competing = await writer.Database.BeginTransactionAsync())
        {
            var busy = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => writer.Database.ExecuteSqlRawAsync(policyWrite));
            Assert.Equal(Npgsql.PostgresErrorCodes.LockNotAvailable, busy.SqlState);
            await competing.RollbackAsync();
        }
        await transaction.ReleaseSavepointAsync("participation");
        await AssertHidden();
        await transaction.RollbackAsync();
        await using (var released = await writer.Database.BeginTransactionAsync())
        {
            await writer.Database.ExecuteSqlRawAsync(policyWrite);
            await released.RollbackAsync();
        }
        await using var check = await db.Database.BeginTransactionAsync();
        await AssertHidden();

        Task<BudgetCommandResultV1> Activate() => fixture.Owner.Apply(frame, ScopeEnvironment, fixture.Version, intent, default);

        async Task AssertHidden()
        {
            var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                fixture.Owner.CommandOriginal(frame, "activate", intent.CommandId, default));
            Assert.Equal(404, error.Status);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1113_intersecting_equal_specificity_and_duplicate_buckets_are_not_ordered_by_text()
    {
        await using var harness = await Seed();
        var fixture = await SetupBudgetApproval(harness);
        await using var transaction = await harness.Db.Database.BeginTransactionAsync();
        var frame = await fixture.Owner.Open(SimulatedBudgetPermission.ForUser(harness.User), fixture.Ledger,
            ScopeEnvironment.ToString("D"), default);
        var row = Assert.Single((await fixture.Owner.Detail(frame, fixture.Version, null, default)).Lines);
        var center = row.Bucket.Account with { Id = Guid.NewGuid() };
        var cost = new FinancialSourceRefV1("SIMULATED-COST-OBJECT", Guid.NewGuid(), "1", new('b', 64), "COST_OBJECT");
        var exactCenter = row with { Bucket = row.Bucket with { Center = center } };
        var exactObject = row with { Id = Guid.NewGuid(), Bucket = row.Bucket with { CostObject = cost } };
        var overlap = Assert.Throws<OrderPriceCorrectionException>(() => BudgetApprovalGateV1.ValidateBuckets([exactCenter, exactObject]));
        Assert.Equal("BUDGET_AMBIGUOUS_BUCKET", overlap.Message);
        var duplicate = Assert.Throws<OrderPriceCorrectionException>(() =>
            BudgetApprovalGateV1.ValidateBuckets([row, row with { Id = Guid.NewGuid() }]));
        Assert.Equal("BUDGET_DUPLICATE_BUCKET", duplicate.Message);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1113_cut_on_second_connection_does_not_import_a_later_committed_fact()
    {
        await using var harness = await Seed();
        var fixture = await SetupBudgetApproval(harness);
        await BudgetVote(harness, fixture, "approve");
        await using var observer = server.Context(new CP6.Core.Services.Common.TenantContext { CurrentTenantId = harness.Tenant });
        await using var cut = await observer.Database.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead);
        var source = new BudgetApprovalStoreV1(observer, ScopeEnvironment);
        Assert.Null(await source.CommittedDecision(fixture.Original.SubmissionId, default));
        await DeliverBudgetDecision(harness, fixture);
        Assert.Null(await source.CommittedDecision(fixture.Original.SubmissionId, default));
        await cut.CommitAsync();
        Assert.NotNull(await source.CommittedDecision(fixture.Original.SubmissionId, default));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1113_uncommitted_decision_in_a_released_savepoint_cannot_authorize_activation()
    {
        await using var harness = await Seed();
        var fixture = await SetupBudgetApproval(harness);
        var decision = await BudgetVote(harness, fixture, "approve");
        var db = harness.Db;
        var source = new BudgetApprovalStoreV1(db, ScopeEnvironment);
        await using var transaction = await db.Database.BeginTransactionAsync();
        await transaction.CreateSavepointAsync("budget_decision");
        await source.Record(decision, Guid.NewGuid(), "RECORDED", new string('a', 64), default);
        Assert.Null(await source.CommittedDecision(fixture.Original.SubmissionId, default));
        await transaction.ReleaseSavepointAsync("budget_decision");
        Assert.Null(await source.CommittedDecision(fixture.Original.SubmissionId, default));
        var frame = await fixture.Owner.Open(SimulatedBudgetPermission.ForUser(harness.User), fixture.Ledger,
            ScopeEnvironment.ToString("D"), default);
        var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            fixture.Owner.Apply(frame, ScopeEnvironment, fixture.Version, new(Guid.NewGuid(), fixture.Original.SubmissionId,
                decision.Value.DecisionId, fixture.Pending.Rv!, null, "暂存决定"), default));
        Assert.Equal(404, error.Status);
        await transaction.RollbackAsync();
        Assert.Null(await source.Decision(fixture.Original.SubmissionId, default));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1113_pending_is_frozen_and_late_approval_cannot_replace_active_after_withdrawal()
    {
        await using var harness = await Seed();
        var fixture = await SetupBudgetApproval(harness);
        var decision = await BudgetVote(harness, fixture, "approve");
        var command = new BudgetWithdrawV1(Guid.NewGuid(), fixture.Original.SubmissionId, fixture.Pending.Rv!, "模拟撤回");
        await using (var transaction = await harness.Db.Database.BeginTransactionAsync())
        {
            var frame = await fixture.Owner.Open(SimulatedBudgetPermission.ForUser(harness.User), fixture.Ledger,
                ScopeEnvironment.ToString("D"), default);
            var frozen = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => fixture.Owner.ReviseVersion(frame,
                fixture.Version, new(Guid.NewGuid(), command.ExpectedRv, "禁止修改冻结版本"), false, default));
            Assert.Equal("BUDGET_DRAFT_REQUIRED", frozen.Message);
            var wrong = command with { ExpectedRv = BudgetDraftRulesV1.Rv(Guid.NewGuid(), fixture.Pending.Revision!.Value) };
            var refused = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                fixture.Owner.Withdraw(frame, ScopeEnvironment, fixture.Version, wrong, default));
            Assert.Equal(412, refused.Status);
            await fixture.Owner.Withdraw(frame, ScopeEnvironment, fixture.Version, command, default);
            await transaction.CommitAsync();
        }
        await DeliverBudgetDecision(harness, fixture);
        var reply = await ApplyBudget(harness, fixture, new(Guid.NewGuid(), fixture.Original.SubmissionId,
            decision.Value.DecisionId, fixture.Pending.Rv!, null, "迟到批准"));
        Assert.Equal("STALE", reply.Outcome);
        Assert.Null(await new BudgetApprovalStoreV1(harness.Db, ScopeEnvironment).Active(fixture.Ledger, fixture.Pending.RootId, default));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1113_wrong_tenant_unregistered_service_and_forged_GL_owner_cannot_deliver_budget_decision()
    {
        await using var harness = await Seed();
        var fixture = await SetupBudgetApproval(harness);
        var decision = await BudgetVote(harness, fixture);
        var expected = fixture.ReceiveService.Identity;
        foreach (var invalid in new[] { expected with { Principal = Guid.NewGuid() }, expected with { Tenant = Guid.NewGuid() } })
        {
            fixture.ReceiveService.Identity = invalid;
            var error = await Assert.ThrowsAsync<ScopeAuthorizationExceptionV1>(() => fixture.Receiver.ReceiveAsync(decision.Canonical));
            Assert.Equal(403, error.Status);
        }
        fixture.ReceiveService.Identity = expected;
        var wrong = ChangeDecision(decision, root =>
        {
            root["consumerOwner"] = ApprovalBusinessProfileV2.GlOwner;
            root["subject"]!["businessOwner"] = ApprovalBusinessProfileV2.GlOwner;
        });
        var denied = await Assert.ThrowsAsync<ScopeAuthorizationExceptionV1>(() => fixture.Receiver.ReceiveAsync(wrong.Canonical));
        Assert.Equal(403, denied.Status);
        await DeliverBudgetDecision(harness, fixture);
        var result = await ApplyBudget(harness, fixture, new(Guid.NewGuid(), fixture.Original.SubmissionId,
            decision.Value.DecisionId, fixture.Pending.Rv!, null, "审批驳回"));
        var source = new BudgetApprovalStoreV1(harness.Db, ScopeEnvironment);
        var fact = await source.CommittedDecision(fixture.Original.SubmissionId, default);
        var receipt = await source.Latest(fact!.Stream, default);
        Assert.Equal(result.ReceiptId, receipt!.ReceiptId);
        var forged = ApprovalApplicationReceiptWireV2.Seal(receipt with { ReceiptId = Guid.NewGuid(), ReceiptEventId = Guid.NewGuid() });
        var ingestion = new ApprovalReceiptIngestionV2(harness.Db, ScopeFence(harness), fixture.ReceiptService);
        var mismatch = await ingestion.ReceiveAsync(ApprovalCanonicalV2.Bytes(forged));
        Assert.Equal(409, mismatch.Status);
        Assert.Equal(200, (await ingestion.ReceiveAsync(ApprovalCanonicalV2.Bytes(receipt))).Status);
    }
}
