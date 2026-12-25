using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Common;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using CP6.Core.Services.Oa;
using CP6.Core.Services.Plm;
using CP6.Entity.DomainModels.Sys;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private const string DirectLegal = "PRICE-L";

    private static QuotePartnerCommandV1 DirectCommand(DirectQuote f, string action = "ISSUE") =>
        new(Guid.NewGuid(), f.Quote.Root, f.Seal.State.VersionNo, f.Seal.State.Version!.Digest, f.Seal.ETag,
            action, Guid.NewGuid(), Guid.NewGuid());

    private static Task<QuotePartnerResultV1> Consume(FormalQuoteOwnerV1 owner, QuotePartnerCommandV1 command) =>
        owner.ConsumePartnerAsync(command, new(command.QuoteId, command.VersionNo, command.SealDigest, command.Action, command.EffectId));

    private static Task<string[]> QuoteEffects(CP6Context db, Guid key) => db.Database.SqlQuery<string>($"""
        SELECT xmin::text AS "Value" FROM main_bp.use_receipts
        WHERE tenant_id={db.CurrentTenantId} AND consumer_owner='Main.QTN' AND use_key={key}
        UNION ALL
        SELECT xmin::text AS "Value" FROM cp6_main_owner_v1.operations
        WHERE tenant_id={db.CurrentTenantId} AND owner={QuotePartnerResultV1.Owner}
          AND object_ids[3]={key} AND state='COMMITTED' AND audit_json->>'receiptHash' IS NOT NULL
        """).ToArrayAsync();

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Core_two_real_uses_commit_together_and_restore_after_freeze()
    {
        await using var h = await Seed();
        var f = await DirectSeal(h);
        var owner = f.Quote.Owner;
        var issue = DirectCommand(f);
        var accept = DirectCommand(f, "ACCEPT");
        await using var observer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await observer.Database.ExecuteSqlRawAsync("CREATE EXTENSION IF NOT EXISTS pg_walinspect SCHEMA public");
        foreach (var cmd in new[] { issue, accept })
        {
            var check = await owner.CheckPartnerAsync(cmd, new(cmd.QuoteId, cmd.VersionNo, cmd.SealDigest, cmd.Action, cmd.EffectId));
            Assert.Equal("NOT_OBSERVED", check.State);
            Assert.Null(check.Original);
            Assert.Empty(await QuoteEffects(observer, cmd.UseKey));
            var before = await observer.Database.SqlQueryRaw<string>("""SELECT pg_current_wal_insert_lsn()::text AS "Value" """).SingleAsync();
            var result = await Consume(owner, cmd);
            Assert.Equal(cmd.Action == "ISSUE" ? "SALES_NEW_SOURCE" : "SALES_CONFIRM", result.Receipt.Purpose);
            Assert.Equal("Main.QTN", result.Receipt.Consumer.Owner);
            Assert.Null(result.Receipt.Mapping);
            Assert.Null(result.Receipt.AccountId);
            Assert.False(result.Receipt.IsReusablePermit);
            Assert.Equal(cmd, result.Command);
            var rows = await QuoteEffects(observer, cmd.UseKey);
            Assert.Equal(2, rows.Length);
            Assert.NotEmpty(await UseOuterCommit(observer, before, rows));
            Assert.Equal(Digest(result), Digest(await owner.RecoverPartnerAsync(cmd.CommandKey)));
            var read = await owner.CheckPartnerAsync(cmd, null);
            Assert.Equal("REGISTERED", read.State);
            Assert.Equal(Digest(result), Digest(read.Original));
            Assert.Equal("CONFLICT", (await owner.CheckPartnerAsync(cmd with { EffectId = Guid.NewGuid() }, null)).State);
        }
        Assert.Equal("SEALED", (await owner.ReadAsync(issue.QuoteId)).State.Phase);
        var workspace = UseWorkspace(h, h.Db, f.Quote.Protection);
        var id = f.Quote.Body.Customer!.Id;
        await ApplyUseStatus(workspace, await PrepareUseStatus(workspace, id, "FROZEN"), Guid.NewGuid());
        var history = UseElement((await workspace.PostAsync("HISTORY", UseElement(new
        {
            legalEntityKey = DirectLegal, bpId = id, kind = "USE", beforeSequence = (string?)null, limit = 10
        }), null, null, null, default)).Body);
        Assert.Equal(2, history.GetProperty("items").GetArrayLength());
        Assert.DoesNotContain(issue.QuoteId.ToString("D"), history.GetRawText());
        foreach (var cmd in new[] { issue, accept })
            Assert.Equal(Digest(await owner.RecoverPartnerAsync(cmd.CommandKey)), Digest(await Consume(owner, cmd)));
        Assert.Equal(2, await UseReceiptCount(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Core_missing_continuation_or_unproven_direct_origin_never_consumes()
    {
        await using var h = await Seed();
        var f = await DirectSeal(h);
        var cmd = DirectCommand(f);
        var owner = f.Quote.Owner;
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.ConsumePartnerAsync(cmd, null));
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.ConsumePartnerAsync(cmd,
            new(cmd.QuoteId, cmd.VersionNo, cmd.SealDigest, cmd.Action, Guid.Empty)));
        var origin = f.Quote.Host.Origin!;
        foreach (var bad in new QuotePartnerOriginV1?[] { null, origin with { Kind = "INTAKE" },
            origin with { AccountId = Guid.NewGuid() }, origin with { IntakeId = Guid.NewGuid() },
            origin with { Owner = "Main.Sales" }, origin with { Id = Guid.Empty }, origin with { Version = 0 },
            origin with { Digest = "" }, origin with { Digest = null! }, origin with { Tenant = Guid.NewGuid() },
            origin with { Environment = Guid.NewGuid() }, origin with { Legal = "OTHER" }, origin with { Mode = "DEMO" } })
        {
            f.Quote.Host.Origin = bad;
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Consume(owner, cmd));
            Assert.Empty(await QuoteEffects(h.Db, cmd.UseKey));
        }
    }

    private sealed record DirectCustomer(Guid Id, string Code, BusinessPartnerIdentityRefV1 Identity, LocalLedger? Finance);

    private sealed class LocalLedger(Harness h, Guid context) : IQuoteFinanceContextV1
    {
        public Task<Guid> CurrentAsync(CP6Context db, NpgsqlTransaction transaction, Guid actor, string legalEntityKey,
            CancellationToken ct) => Task.FromResult(db.CurrentTenantId == h.Tenant && actor == h.User && legalEntityKey == DirectLegal &&
                transaction == db.Database.CurrentTransaction?.GetDbTransaction() ? context : Guid.Empty);
    }

    private static async Task<DirectCustomer> DirectIdentity(Harness h, (Guid Id, string Code) customer, LocalLedger? ledger = null)
    {
        var source = new BusinessPartnerIdentityOwnerV1(h.Db, OwnedUseAuthority(h, h.Db));
        return new(customer.Id, customer.Code, (await source.ReadAsync(customer.Id)).Reference, ledger);
    }

    private async Task<(DirectQuote Quote, Guid Bank, Guid Ledger)> BankQuote(Harness h)
    {
        Guid bank = default, ledger = default;
        var f = await DirectSeal(h, async estimate =>
        {
            var protection = estimate.SourceFixture.Protection;
            await GrantPartnerActions(h, BusinessPartnerFinanceReferenceReader.ReadAction);
            bank = await CreateLegacyFundsBank(h, "0000000000004040");
            ledger = (await SeedGlBoard(h, "quote-use", legal: DirectLegal)).Ledger;
            var environment = ScopeEnvironment.ToString("D");
            var scope = new ManufacturingFinanceScopeV1(h.Db, environment);
            var context = await scope.IssueContextAsync(ledger, h.User, default);
            var partner = await CreateUsePartner(h, protection, legal: DirectLegal);
            // 隔离部署用 20261027230000 的原始回填语句重新采集实际根。档案版本和身份版独立递增。
            await using (var tx = await h.Db.Database.BeginTransactionAsync())
            {
                await BpUseScopeGate.LockAsync(h.Db, DirectLegal, true, default);
                await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                    SELECT cp6_business_partner_identity_v1.capture(to_jsonb(p),true)
                    FROM public."T_WebBusinessPartner" p
                    WHERE p."TenantId"={h.Tenant} AND p."Id"={partner.Id} FOR SHARE OF p
                    """);
                await tx.CommitAsync();
            }
            var reference = await NativeFinanceReference(h, BusinessPartnerFinanceReferenceReader.LegacyBankOwner, bank);
            await RegisterFinanceScope(h, ledger, reference, null);
            await StoreFinanceLink(h, partner.Id, ledger, BusinessPartnerFinanceReferenceReader.ReceiptBank, reference, 2);
            var ws = UseWorkspace(h, h.Db, protection, environment);
            var preview = await ws.PostAsync("PROFILE_PREVIEW", UseElement(new
            {
                bpId = partner.Id, expectedRevision = "1", changes = Array.Empty<object>(), relationChanges = Array.Empty<object>(),
                financeLinkChanges = new[] { new { kind = "RECEIPT_BANK", reference } }, reason = "隔离账套收款引用"
            }), null, null, context, default);
            Assert.True(UseElement(preview.Body).GetProperty("canApply").GetBoolean());
            await ws.PostAsync("PROFILE_APPLY", UseElement(new { preview = UseElement(preview.Body).GetProperty("reference") }),
                preview.ETag, Guid.NewGuid().ToString("D"), context, default);
            return await DirectIdentity(h, partner, new(h, context));
        });
        return (f, bank, ledger);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Gates_real_bank_distinct_identity_and_profile_current_ledger_and_revocation()
    {
        await using var h = await Seed();
        var (f, bank, ledger) = await BankQuote(h);
        var issue = DirectCommand(f);
        var accept = DirectCommand(f, "ACCEPT");
        var owner = f.Quote.Owner;
        var result = await Consume(owner, issue);
        Assert.Equal("2", result.Receipt.Bp.Revision);
        Assert.Equal("3", Assert.Single(result.Receipt.DependencyRefs, x => x.Purpose == "BP_IDENTITY").Version);
        Assert.Contains(result.Receipt.DependencyRefs, x => x.Owner == BusinessPartnerFinanceReferenceReader.LegacyBankOwner);
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_fin_mfg_v1.members SET enabled=false WHERE tenant_id={h.Tenant} AND ledger_id={ledger} AND subject_id={h.User}
            """);
        await HiddenQuote(() => owner.RecoverPartnerAsync(issue.CommandKey));
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Consume(owner, accept));
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_fin_mfg_v1.members SET enabled=true WHERE tenant_id={h.Tenant} AND ledger_id={ledger} AND subject_id={h.User}
            """);
        await h.Db.BankAccounts.Where(x => x.Id == bank).ExecuteUpdateAsync(set => set.SetProperty(x => x.IsActive, false));
        Assert.Equal(Digest(result), Digest(await owner.RecoverPartnerAsync(issue.CommandKey)));
        Assert.Equal("OWNER_PARTICIPANT_UNPROVEN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => Consume(owner, accept))).Message);
        Assert.Empty(await QuoteEffects(h.Db, accept.UseKey));
        Assert.Equal(1, await UseReceiptCount(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Gates_closure_rechecks_second_partner_and_actual_site()
    {
        await using var h = await Seed();
        Guid dependency = default;
        var f = await DirectSeal(h, async estimate =>
        {
            var protection = estimate.SourceFixture.Protection;
            var ar = await CreateUsePartner(h, protection, ["AccountsReceivable", "Billing", "Receipt"],
                ["AR_BILLING", "BILLING_RECEIPT"], legal: DirectLegal);
            dependency = ar.Id;
            var partner = await CreateUsePartner(h, protection, ["Customer"], [],
                new Dictionary<string, Guid> { ["CUSTOMER_AR"] = ar.Id }, legal: DirectLegal);
            return await DirectIdentity(h, partner);
        });
        var workspace = UseWorkspace(h, h.Db, f.Quote.Protection);
        await ApplyUseStatus(workspace, await PrepareUseStatus(workspace, dependency, "FROZEN"), Guid.NewGuid());
        var cmd = DirectCommand(f);
        var check = await f.Quote.Owner.CheckPartnerAsync(cmd,
            new(cmd.QuoteId, cmd.VersionNo, cmd.SealDigest, cmd.Action, cmd.EffectId));
        Assert.Equal(("REJECTED", "BP_FROZEN"), (check.State, check.Reason));
        Assert.Equal("BP_FROZEN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => Consume(f.Quote.Owner, cmd))).Message);
        await h.Db.MasterBases.Where(x => x.BaseCd == "BPA").ExecuteUpdateAsync(s => s.SetProperty(x => x.IsDeleted, true));
        await HiddenQuote(() => Consume(f.Quote.Owner, cmd));
        Assert.Empty(await QuoteEffects(h.Db, cmd.UseKey));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Gates_estimate_withdrawn_and_engineering_withdrawn_leave_no_effects()
    {
        await using var h = await Seed();
        var f = await DirectSeal(h);
        var q = f.Quote;
        var version = f.Seal.State.Version!;
        var target = Assert.Single(version.Usages).Version;
        var cmd = DirectCommand(f);
        await f.Estimate.Estimate.WithdrawAsync(target.EstimateId, target.VersionNo, Guid.NewGuid(),
            EstimateVersionRulesV2.Tag(target, 1), new(target, 1, "WITHDRAW", "停止新采用"));
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Consume(q.Owner, cmd));
        await RealEngineering(h, q.Clock).SubmitAsync(new(Guid.NewGuid(), q.Technical.Finding, "撤回工程裁定", Withdraw: true));
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Consume(q.Owner, cmd with { Action = "ACCEPT" }));
        Assert.Empty(await QuoteEffects(h.Db, cmd.UseKey));
        Assert.Equal(Digest(version), Digest((await q.Owner.ReadAsync(q.Root, 1)).State.Version));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Approval_new_sealed_number_uses_actual_predecessor_and_current_voter()
    {
        await using var h = await Seed();
        var f = await DirectSeal(h);
        var q = f.Quote;
        var first = await Consume(q.Owner, DirectCommand(f));
        var draft = await q.Owner.ExecuteAsync(q.Command(f.Seal, "REVISE"));
        var selection = await q.Owner.SelectAsync(q.Root, draft.ETag, q.Body);
        var saved = await q.Owner.ExecuteAsync(q.Command(draft, "SAVE") with { Body = q.Body, Context = selection.Context });
        var next = await f.Approve(await q.Owner.ExecuteAsync(q.Command(saved, "SUBMIT") with { Engineering = q.Technical }));
        Assert.Equal(2, next.State.VersionNo);
        var second = f with { Seal = next };
        Assert.Equal(first.Command, (await q.Owner.RecoverPartnerAsync(first.Command.CommandKey)).Command);
        await Consume(q.Owner, DirectCommand(second));
        var accept = DirectCommand(second, "ACCEPT");
        await h.Db.Sys_Users.Where(u => u.Id == q.Reviewer).ExecuteUpdateAsync(s => s.SetProperty(u => u.Enable, false));
        await HiddenQuote(() => Consume(q.Owner, accept));
        Assert.Empty(await QuoteEffects(h.Db, accept.UseKey));
        Assert.Equal(2, await UseReceiptCount(h));
    }


    private sealed record DirectFx(QuoteFxBasisV1 Basis, LocalLedger Ledger, FxPublicationOwnerV1 Owner);

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Gates_real_quote_rate_is_read_exactly_and_suspension_blocks_new_use()
    {
        await using var h = await Seed();
        var board = await FxSetup(h, "qtn-bp", legal: DirectLegal);
        await using var host = board.Host;
        var root = await FxCreate(board, "SIM-A");
        await FxPublish(board, root);
        var store = new FxPublicationStoreV1(h.Db, board.Ledger);
        var rate = await store.Latest<FxVersion>(root, "RATE", null, default);
        Assert.NotNull(rate);
        var reference = new QuoteRefV1("FIN-FX-01", rate.Id, rate.Sequence,
            MainOwnerOperationJournalV1.Digest(BusinessPartnerWorkspaceV1.Canonical(rate)), "RATE_VERSION");
        var basis = new QuoteFxBasisV1(root, reference, rate.Content.Rate, "CNY", "USD", GlBusinessDay);
        var scope = new ManufacturingFinanceScopeV1(h.Db, ScopeEnvironment.ToString("D"));
        var context = await scope.IssueContextAsync(board.Ledger, h.User, default);
        var f = await DirectSeal(h, fx: new(basis, new(h, context), new(h.Db, null!, scope)));
        var first = await Consume(f.Quote.Owner, DirectCommand(f));
        Assert.Equal(basis, f.Seal.State.Version!.Content.Sources.Fx);
        await board.Maker.Write($"/rates/{root}/control", FxInput(await FxHead(board.Maker, root), new { action = "SUSPEND" }));
        var second = DirectCommand(f, "ACCEPT");
        Assert.Equal("QUOTE_RATE_CHANGED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => Consume(f.Quote.Owner, second))).Message);
        Assert.Empty(await QuoteEffects(h.Db, second.UseKey));
        Assert.Equal(Digest(first), Digest(await f.Quote.Owner.RecoverPartnerAsync(first.Command.CommandKey)));
        Assert.Equal(0L, await UseCount(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Gates_supplier_only_is_hidden_before_it_can_become_a_sealed_customer()
    {
        await using var h = await Seed();
        Guid supplier = default;
        await HiddenQuote(() => DirectSeal(h, async estimate =>
        {
            foreach (var field in new[] { "purchaseFractionDiv", "purchaseTaxFractionDiv", "supplyConsignDiv", "purchaseLotSplitDiv" })
            {
                var digest = Digest(field);
                await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO main_bp.option_values VALUES({h.Tenant},{DirectLegal},{field},'1','模拟采购选项',
                      {BusinessPartnerWorkspaceV1.DirectoryOwner},{field},'1',{digest},true)
                    """);
            }
            var partner = await CreateUsePartner(h, estimate.SourceFixture.Protection,
                ["Supplier", "AccountsPayable", "PaymentSchedule", "Payment"],
                ["SUPPLIER_AP", "AP_SCHEDULE", "SCHEDULE_PAYEE"], values: new()
                {
                    ["supplierPattern"] = "5", ["deliveryConfirmFlg"] = true, ["purchaseFractionDiv"] = "1",
                    ["purchaseTaxFractionDiv"] = "1", ["supplyConsignDiv"] = "1", ["purchaseLotSplitDiv"] = "1",
                    ["paymentScheduleDeptCd"] = "DEP", ["paymentClosingDay1"] = 99
                }, legal: DirectLegal);
            supplier = partner.Id;
            return await DirectIdentity(h, partner);
        }));
        Assert.NotEqual(Guid.Empty, supplier);
        Assert.False(await h.Db.BusinessPartners.Where(p => p.Id == supplier).Select(p => p.CustomerFlg).SingleAsync());
        Assert.Equal(0, await UseReceiptCount(h));
    }

    private static EngineeringQuoteOwnerV1 RealEngineering(Harness h, QuoteClock clock) =>
        new(h.Db, CandidateAuthority(h), ScopeFence(h), new("REAL"), Baselines(h, new()), Sets(h), clock);

    private sealed record DirectQuote(DemoQuote Quote, EstimateSheetPriceFixture Estimate, QuoteReceiptV1 Seal,
        Func<QuoteReceiptV1, Task<QuoteReceiptV1>> Approve);

    private enum DirectPath { Standard, Legacy, Intake, Deadline, Pending, Rejected, PendingRejected, Returned, Withdrawn, Decided, Revised, Copy }

    private static async Task<Guid> WithdrawDirect(Harness h, DemoQuote quote, QuoteReceiptV1 pending, Guid principal, bool returned)
    {
        var review = pending.State.Review!;
        var id = review.SubmissionId;
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_approval_withdraw_v2.registrations(environment_id,tenant_id,principal_id,owner,fact_owner,revision,enabled,can_query,can_relay,evidence_mode)
            VALUES({ScopeEnvironment},{h.Tenant},{principal},'Main.QTN','Main.QTN',{Guid.NewGuid()},true,true,true,'REAL');
            INSERT INTO cp6_approval_withdraw_v2.subject_grants(environment_id,tenant_id,principal_id,owner,submission_id,revision,enabled,can_query,can_relay)
            VALUES({ScopeEnvironment},{h.Tenant},{principal},'Main.QTN',{id},{Guid.NewGuid()},true,true,true)
            """);
        var workflow = new ApprovalWithdrawalOwnerV2(h.Db, ScopeFence(h),
            new IntakeAuthority(new(ScopeEnvironment, h.Tenant, principal, "SIM-QTN", "CP6.Services", "1", true, "REAL")),
            new(ToolApproval(h), quotes: quote.Approval));
        var context = await workflow.ContextAsync(id);
        Assert.Equal(returned ? "RETURNED" : "RUNNING", context.WorkflowState);
        Assert.True(context.CanRelayWithdraw);
        var result = await workflow.WithdrawAsync(id, "\"" + context.SubmissionRowVersion + "\"",
            ApprovalCanonicalV2.Bytes(review.Withdrawal!));
        Assert.Equal("WITHDRAWN", result.Ack.State);
        return result.Ack.DecisionId!.Value;
    }

    // 仅模拟商业目录、组织输入和部署登记。审批走绑定、入站、工作流、实际任务投票及原件应用。
    private async Task<DirectQuote> DirectSeal(Harness h, Func<EstimateSheetPriceFixture, Task<DirectCustomer>>? customer = null,
        DirectFx? fx = null, DirectPath path = DirectPath.Standard, CP6Context? restricted = null)
    {
        var (binding, flows, initial) = await PrepareBinding(h);
        var estimate = await PrepareEstimateSheetPrices(h, materialCount: 1);
        var selected = customer == null ? null : await customer(estimate);
        var policy = await QuoteWithEstimatePolicy(h, realWithRegisteredScope: true, allowsNoEstimate: customer != null);
        await EnablePartnerUse(h.Db, h.Tenant, DirectLegal);
        var q = await FormalService(h, estimate, policy, real: true, direct: selected, fx: fx, path: path);
        foreach (var action in new[] { "issue", "customer.decide", "command.read", "price.read", "source.read", "costbasis.read" })
            await EngineeringAction(h, FormalQuoteOwnerV1.Resource, action);
        h.Db.Sys_Roles.Add(new() { RoleId = 73, RoleName = "独立报价审批" });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        await h.Db.Sys_Users.Where(x => x.Id == q.Reviewer).ExecuteUpdateAsync(set => set.SetProperty(x => x.RoleId, 73));
        await TaskPermission(h, q.Reviewer);
        await EngineeringAction(h, "oa-inbox", "query");
        var draft = await flows.CreateNextDraftAsync("binding-flow",
            NextDraftCommand((await flows.ReadHeadAsync("binding-flow")).Version, initial, "direct-next"));
        var edit = await flows.SaveAsync("binding-flow", AuthoringCommand("direct-flow", draft.ResourceVersion, "报价审批", StartSchema));
        var published = await flows.PublishAsync("binding-flow",
            PublicationCommand(await Preview(flows, "binding-flow", edit), "direct-publish"));
        var at = BindingTime();
        var submitter = Guid.NewGuid();
        var profile = ApprovalBusinessProfileV2.For("Main.QTN");
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_approval_binding_v2.registrations(tenant_id,environment_id,biz_type,subject_kind,owner,revision,
                snapshot_schema,snapshot_fields,enabled,service_principal,audience,fixed_route,evidence_mode)
            VALUES ({h.Tenant},{ScopeEnvironment},{profile.BizType},{profile.SubjectKind},{profile.Owner},{Guid.NewGuid()},
                'erp.qtn.review/1.0','[]',true,{submitter},'CP6.Services',{profile.DecisionRoute},'REAL')
            """);
        await binding.SaveAsync(null, null, BindingBytes(BindingInput(published.Result!.Publication!.VersionId, at) with
            { BizType = profile.BizType, SubjectKind = profile.SubjectKind, DetailRoute = "/erp/quotations" }));
        var fence = ScopeFence(h);
        var tool = ToolApproval(h);
        var intake = new ApprovalIntakeOwnerV2(h.Db, fence,
            new IntakeAuthority(new(ScopeEnvironment, h.Tenant, submitter, "SIM-QTN", "CP6.Services", "1", true, "REAL")),
            tool, flows, new(tool, quotes: q.Approval)) { ReceiveClock = () => at.AddSeconds(1) };
        var reviewer = DecisionActor(h, q.Reviewer);
        var auth = new OperationsOwnerV1(h.Db, new OperationsHttp { HttpContext = reviewer.Http },
            _ => Task.FromResult(reviewer.User), q.Catalog.Capture);
        var participant = new QuoteApprovalParticipantV1(h.Db, fence, auth, q.Protection, new("REAL"),
            new QuoteDecisionSourceV1(new(h.Db, fence)), q.Host);
        var decisions = new ApprovalTaskDecisionOwnerV2(h.Db, fence, TaskAuthority(reviewer), tool, new(tool, quotes: participant));

        var first = true;
        async Task<QuoteReceiptV1> Approve(QuoteReceiptV1 review)
        {
            var step = first ? path : DirectPath.Standard;
            first = false;
            var submission = review.State.Review!.Submission!;
            var accepted = await intake.SubmitAsync(ApprovalCanonicalV2.Bytes(submission));
            Assert.Equal(submission.SubmissionId, accepted.Ack.SubmissionId);
            Assert.Equal("RUNNING", (await Starter(h).RunAsync(h.Tenant)).State);
            Guid decisionId;
            if (step is DirectPath.Returned or DirectPath.Withdrawn)
            {
                if (step == DirectPath.Returned)
                {
                    await ReturnApprovalToStarter(h, decisions, q.Reviewer);
                    Assert.Equal("REVIEW", (await q.Owner.ReadAsync(q.Root)).State.Phase);
                    Assert.Equal("QUOTE_NOT_EDITABLE", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                        () => q.Owner.SelectAsync(q.Root, review.ETag, q.Body))).Message);
                }
                review = await q.Owner.ExecuteAsync(q.Command(review, "WITHDRAW"));
                decisionId = await WithdrawDirect(h, q, review, submitter, step == DirectPath.Returned);
            }
            else
            {
                var task = await h.Db.Wf_FlowTasks.AsNoTracking().SingleAsync(x => x.AssigneeId == q.Reviewer && x.Status == 0);
                var view = await decisions.ContextAsync(task.Id);
                var vote = step is DirectPath.Rejected or DirectPath.PendingRejected ? "reject" : "approve";
                var decision = await decisions.DecideAsync(task.Id, new(Guid.NewGuid(), vote, "独立审批",
                    view.TaskRowVersion, view.InstanceRowVersion), null, "\"" + view.TaskRowVersion + "\"");
                decisionId = decision.Result.DecisionId!.Value;
                if (step is DirectPath.Pending or DirectPath.PendingRejected)
                {
                    review = await q.Owner.ExecuteAsync(q.Command(review, "WITHDRAW"));
                    Assert.Equal("WITHDRAW_PENDING", review.State.Phase);
                }
            }
            var decided = await q.Owner.ExecuteAsync(q.Command(review, "RECEIVE") with
                { SubmissionId = submission.SubmissionId, DecisionId = decisionId });
            if (step == DirectPath.Decided)
                return await Resubmit(await q.Owner.ExecuteAsync(q.Command(decided, "REVISE")));
            var applied = await q.Apply(decided);
            Assert.NotNull(applied.State.Review!.Application);
            if (step is DirectPath.Returned or DirectPath.Withdrawn or DirectPath.Rejected or DirectPath.PendingRejected)
            {
                Assert.Equal(step is DirectPath.Returned or DirectPath.Withdrawn ? "WITHDRAWN" : "REJECTED", applied.State.Phase);
                Assert.Null(applied.State.Version);
                Assert.Equal("QUOTE_PHASE_CONFLICT", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                    () => q.Owner.ExecuteAsync(q.Command(applied, "SEAL")))).Message);
                return await Resubmit(applied);
            }
            if (step == DirectPath.Revised)
                return await Resubmit(await q.Owner.ExecuteAsync(q.Command(applied, "REVISE")));
            if (restricted != null)
                q = q with { Owner = DirectOwner(h with { Db = restricted }, new(q, estimate, applied, Approve)) };
            return await q.Owner.ExecuteAsync(q.Command(applied, "SEAL"));
        }

        async Task<QuoteReceiptV1> Resubmit(QuoteReceiptV1 editable)
        {
            var selection = await q.Owner.SelectAsync(q.Root, editable.ETag, q.Body);
            var saved = await q.Owner.ExecuteAsync(q.Command(editable, "SAVE") with { Body = q.Body, Context = selection.Context });
            return await Approve(await q.Owner.ExecuteAsync(q.Command(saved, "SUBMIT") with { Engineering = q.Technical }));
        }

        var seal = await Approve(await q.Submit());
        if (path == DirectPath.Copy)
        {
            var copy = await q.Owner.ExecuteAsync(new(Guid.NewGuid(), Guid.NewGuid(), "COPY", seal.ETag,
                "原版重新报价", CopyFrom: q.Root, CopyVersion: 1));
            var id = copy.State.Body.Lines.Single().LineId;
            var body = q.Body with { OfferKey = copy.State.Body.OfferKey, EngineeringLineId = id,
                Lines = [q.Body.Lines.Single() with { LineId = id }] };
            var sources = q.Host.Sources with { Lines = [q.Host.Sources.Lines.Single() with { LineId = id }] };
            var host = new DemoQuoteHost(h.Tenant, h.User, q.Reviewer, ScopeEnvironment, copy.State.QuoteId, body, sources, "REAL");
            var approval = new QuoteApprovalParticipantV1(h.Db, fence, q.Authority, q.Protection, new("REAL"),
                new QuoteDecisionSourceV1(new(h.Db, fence)), host);
            var owner = new FormalQuoteOwnerV1(h.Db, q.Authority, fence, new("REAL"), policy.Owner, approval,
                q.Protection, q.Clock, host, estimate.Estimate, partners: UseWorkspace(h, h.Db, q.Protection, ScopeEnvironment.ToString("D")));
            var selection = await owner.SelectAsync(copy.State.QuoteId, copy.ETag, body);
            var proof = await policy.Owner.SubmitAsync(new(Guid.NewGuid(), null, "复制报价工程复核",
                Finding: policy.Command.Finding! with { Subject = selection.Subject }));
            q = q with { Owner = owner, Host = host, Created = copy, Body = body, Approval = approval,
                Technical = new(policy.Query.Policy, proof.Reference) };
            seal = await Resubmit(copy);
        }
        return new(q, estimate, seal, Approve);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Core_committed_seal_combines_customer_engineering_approval_and_estimate()
    {
        await using var h = await Seed();
        var direct = await DirectSeal(h);
        var receipt = await direct.Quote.Owner.ReadAsync(direct.Quote.Root, 1);
        Assert.Equal(direct.Seal.ETag, receipt.ETag);
        Assert.Equal("REAL", receipt.State.EvidenceMode);
        Assert.Equal("SEALED", receipt.State.Phase);
        Assert.Equal(direct.Estimate.Versions[0].Customer.Id, receipt.State.Body.Customer!.Id);
        Assert.Equal(receipt.State.Version!.Digest, Assert.Single(receipt.State.Version.Usages).Consumer.Digest);
        Assert.NotNull(receipt.State.Review!.Application);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Approval_Pending_withdrawal_after_OA_approval_before_RECEIVE()
    {
        await using var h = await Seed();
        var f = await DirectSeal(h, path: DirectPath.Pending);
        Assert.Equal("SEALED", f.Seal.State.Phase);
        Assert.Equal("APPROVED", f.Seal.State.Review!.Decision);
        Assert.NotNull(f.Seal.State.Review.Withdrawal);
        Assert.Equal("APPLIED", f.Seal.State.Review.Application!.Application);
        var q = f.Quote;
        Assert.Equal(f.Seal.ETag, (await q.Owner.ReadAsync(q.Root, 1)).ETag);
        var actions = await h.Db.Database.SqlQuery<string>($"""
            SELECT audit_json->>'action' AS "Value" FROM cp6_main_owner_v1.operations
            WHERE tenant_id={h.Tenant} AND owner={FormalQuoteStoreV1.Journal} AND object_ids[1]={q.Root}
            ORDER BY (audit_json->>'revision')::bigint
            """).ToArrayAsync();
        Assert.Equal(new[] { "CREATE", "SAVE", "SUBMIT", "WITHDRAW", "RECEIVE", "APPLY", "SEAL" }, actions);
        var errors = new List<string>();
        foreach (var action in new[] { "ISSUE", "ACCEPT" })
        {
            var cmd = DirectCommand(f, action);
            try
            {
                var accepted = await Consume(q.Owner, cmd);
                Assert.Equal(cmd, accepted.Command);
                Assert.Equal(2, (await QuoteEffects(h.Db, cmd.UseKey)).Length);
                Assert.Equal(Digest(accepted), Digest(await q.Owner.RecoverPartnerAsync(cmd.CommandKey)));
            }
            catch (OrderPriceCorrectionException e)
            {
                errors.Add($"{action} {e.Status} {e.Message}");
                Assert.Empty(await QuoteEffects(h.Db, cmd.UseKey));
            }
        }
        Assert.Empty(errors);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Gates_Legacy_no_origin_unchanged_bytes_revision_and_no_backfill()
    {
        await using var h = await Seed();
        var f = await DirectSeal(h, path: DirectPath.Legacy);
        var q = f.Quote;
        var store = new FormalQuoteStoreV1(h.Db, ScopeEnvironment, "REAL", q.Protection);
        var op = q.Created.OperationId;
        var creation = (await store.Operation(op, default))!;
        Assert.Null(creation.Origin);
        var old = MainOwnerOperationJournalV1.Encode(new {creation.Actor, creation.Command, creation.Receipt, creation.Authority, creation.At });
        var compatible = MainOwnerOperationJournalV1.Encode(creation);
        Assert.True(old.AsSpan().SequenceEqual(compatible));
        Assert.Equal(MainOwnerOperationJournalV1.Digest(old), MainOwnerOperationJournalV1.Digest(compatible));
        async Task<byte[]> Bytes() => await h.Db.Database.SqlQuery<byte[]>($"""
            SELECT result_bytes AS "Value" FROM cp6_main_owner_v1.operations
            WHERE tenant_id={h.Tenant} AND owner={FormalQuoteStoreV1.Journal} AND operation_id={op}
            """).SingleAsync();
        var before = await Bytes();
        Assert.Equal(q.Created.ETag, (await q.Owner.RecoverAsync(op)).ETag);
        async Task Deny(DirectQuote input)
        {
            var cmd = DirectCommand(input);
            var err = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Consume(q.Owner, cmd));
            var check = await q.Owner.CheckPartnerAsync(cmd, new(cmd.QuoteId, cmd.VersionNo, cmd.SealDigest, cmd.Action, cmd.EffectId));
            Assert.Equal((503, "QUOTE_SOURCE_UNAVAILABLE", "UNKNOWN", err.Message), (err.Status, err.Message, check.State, check.Reason));
            Assert.Empty(await QuoteEffects(h.Db, cmd.UseKey));
        }
        await Deny(f);
        var draft = await q.Owner.ExecuteAsync(q.Command(f.Seal, "REVISE"));
        var selection = await q.Owner.SelectAsync(q.Root, draft.ETag, q.Body);
        var saved = await q.Owner.ExecuteAsync(q.Command(draft, "SAVE") with { Body = q.Body, Context = selection.Context });
        var next = await f.Approve(await q.Owner.ExecuteAsync(q.Command(saved, "SUBMIT") with { Engineering = q.Technical }));
        Assert.Equal(2, next.State.VersionNo);
        Assert.Equal(f.Seal.ETag, (await q.Owner.ReadAsync(q.Root, 1)).ETag);
        await Deny(f with { Seal = next });
        var after = await Bytes();
        Assert.True(before.AsSpan().SequenceEqual(after));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Gates_Engineering_only_withdrawal_keeps_issued_fact_and_rejects_acceptance()
    {
        await using var h = await Seed();
        var f = await DirectSeal(h);
        var q = f.Quote;
        var issued = await Consume(q.Owner, DirectCommand(f));
        await RealEngineering(h, q.Clock).SubmitAsync(new(Guid.NewGuid(), q.Technical.Finding, "工程单独撤回", Withdraw: true));
        var cmd = DirectCommand(f, "ACCEPT");
        var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Consume(q.Owner, cmd));
        output.WriteLine($"工程单独撤回 {error.Status} {error.Message}");
        Assert.Empty(await QuoteEffects(h.Db, cmd.UseKey));
        Assert.Equal(Digest(issued), Digest(await q.Owner.RecoverPartnerAsync(issued.Command.CommandKey)));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Gates_Estimate_after_issue_recover_on_second_connection_and_hide_after_cost_revocation()
    {
        await using var h = await Seed();
        var f = await DirectSeal(h);
        var issued = await Consume(f.Quote.Owner, DirectCommand(f));
        var v = Assert.Single(f.Seal.State.Version!.Usages).Version;
        await f.Estimate.Estimate.WithdrawAsync(v.EstimateId, v.VersionNo, Guid.NewGuid(),
            EstimateVersionRulesV2.Tag(v, 1), new(v, 1, "WITHDRAW", "停止新采用"));
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        var reader = DirectOwner(h with { Db = other }, f);
        Assert.Equal(Digest(issued), Digest(await reader.RecoverPartnerAsync(issued.Command.CommandKey)));
        var accept = DirectCommand(f, "ACCEPT");
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Consume(reader, accept));
        Assert.Empty(await QuoteEffects(h.Db, accept.UseKey));
        var menu = await h.Db.Sys_Menus.SingleAsync(m => m.MenuKey == FormalQuoteOwnerV1.Resource);
        Assert.True(await h.Db.Sys_RoleActions.Where(a => a.MenuId==menu.MenuId && a.ActionCode=="costbasis.read").ExecuteDeleteAsync() > 0);
        async Task<byte[]> FailureBody(Guid key)
        {
            var ex = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => reader.RecoverPartnerAsync(key));
            Assert.Equal((404, "OBJECT_FORBIDDEN"), (ex.Status, ex.Message));
            return JsonSerializer.SerializeToUtf8Bytes(new { ex.Status, ex.Message });
        }
        Assert.Equal(await FailureBody(Guid.NewGuid()), await FailureBody(issued.Command.CommandKey));
        await HiddenQuote(() => reader.CheckPartnerAsync(issued.Command with { EffectId = Guid.NewGuid()}, null));
        Assert.Equal(2, (await QuoteEffects(other, issued.Command.UseKey)).Length);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Gates_Different_purposes_may_not_share_effect_or_use()
    {
        await using var h = await Seed();
        var f = await DirectSeal(h);
        var first = await Consume(f.Quote.Owner, DirectCommand(f));
        foreach (var next in new[] { DirectCommand(f, "ACCEPT") with { EffectId = first.Command.EffectId },
                                     DirectCommand(f,"ACCEPT") with { UseKey = first.Command.UseKey } })
        {
            var e = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Consume(f.Quote.Owner, next));
            Assert.Equal("USE_IDEMPOTENCY_CONFLICT", e.Message);
            await HiddenQuote(() => f.Quote.Owner.RecoverPartnerAsync(next.CommandKey));
        }
        Assert.Equal(1, await UseReceiptCount(h));
        var ok = DirectCommand(f, "ACCEPT");
        Assert.Equal(ok, (await Consume(f.Quote.Owner, ok)).Command);
    }

    private sealed class SlowQuoteClock : TimeProvider
    {
        // 模拟应用机与数据库相差三秒，时间持续流逝，来源和报价均不改变。
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow.AddSeconds(-3);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Race_Final_root_wait_crosses_database_deadline()
    {
        await using var h = await Seed();
        var f = await DirectSeal(h, path: DirectPath.Deadline);
        var q = f.Quote;
        var due = q.Host.Origin!.ValidUntil;
        var cmd = DirectCommand(f);
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await using var observer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await other.Database.OpenConnectionAsync();
        await h.Db.Database.OpenConnectionAsync();
        async Task<DateTimeOffset> DbTime() => await observer.Database.SqlQueryRaw<DateTimeOffset>(
            "SELECT clock_timestamp() AS \"Value\"").SingleAsync();
        var appClock = new SlowQuoteClock();
        var owner = new FormalQuoteOwnerV1(h.Db, q.Authority, ScopeFence(h), new("REAL"), RealEngineering(h, q.Clock),
            q.Approval, q.Protection, appClock, q.Host, f.Estimate.Estimate,
            partners:UseWorkspace(h, h.Db, q.Protection, ScopeEnvironment.ToString("D")));
        var delay = due - (await DbTime()) - TimeSpan.FromSeconds(4);
        if (delay > TimeSpan.Zero) await Task.Delay(delay);
        await using var blocked = await other.Database.BeginTransactionAsync();
        var root = new FormalQuoteStoreV1(other, ScopeEnvironment, "REAL", q.Protection);
        await root.Hold("root", q.Root, default);
        var start = await DbTime();
        Assert.True(start < due);
        var pending = Consume(owner, cmd);
        var beforeRelease = start;
        try
        {
            await WaitForQuoteWriter(observer, ((NpgsqlConnection)other.Database.GetDbConnection()).ProcessID,
                ((NpgsqlConnection)h.Db.Database.GetDbConnection()).ProcessID, "advisory");
            Assert.True(await DbTime() < due);
            Assert.Empty(await QuoteEffects(observer, cmd.UseKey));
            while (await DbTime() <= due) await Task.Delay(30);
            beforeRelease = await DbTime();
        }
        finally { await blocked.RollbackAsync(); }
        var error = await Record.ExceptionAsync(async () => {await pending;});
        var effects = await QuoteEffects(observer, cmd.UseKey);
        output.WriteLine($"开始 {start:o}，来源截止 {due:o}，释放前数据库 {beforeRelease:o}，应用 {appClock.GetUtcNow():o}，双方行数 {effects.Length}，错误 {error?.Message??"无"}");
        Assert.True(beforeRelease >= due);
        Assert.Empty(effects);
        Assert.Equal("QUOTE_SOURCE_UNAVAILABLE", Assert.IsType<OrderPriceCorrectionException>(error).Message);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Gates_Bank_reference_past_fact_and_context_expired()
    {
        await using var h = await Seed();
        var (f, _, ledger) = await BankQuote(h);
        var q = f.Quote;
        var sent = await Consume(q.Owner, DirectCommand(f));
        var cmd = DirectCommand(f, "ACCEPT");
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        var count = await other.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_fin_mfg_v1.contexts SET expires_at=clock_timestamp()-interval '1 second'
            WHERE tenant_id={h.Tenant} AND ledger_id={ledger} AND subject_id={h.User}
            """);
        Assert.True(count > 0);
        var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Consume(q.Owner, cmd));
        output.WriteLine($"账套上下文过期后 {error.Status} {error.Message}");
        Assert.Empty(await QuoteEffects(other, cmd.UseKey));
        Assert.Equal(2, (await QuoteEffects(other, sent.Command.UseKey)).Length);
        await HiddenQuote(() => q.Owner.RecoverPartnerAsync(sent.Command.CommandKey));
        await HiddenQuote(() => q.Owner.RecoverPartnerAsync(Guid.NewGuid()));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Gates_Copy_reselect_resubmit_and_trace_without_origin()
    {
        await using var h = await Seed();
        var f = await DirectSeal(h, path: DirectPath.Copy);
        var store = new FormalQuoteStoreV1(h.Db, ScopeEnvironment, "REAL", f.Quote.Protection);
        var seal = (await store.Version(f.Quote.Root, 1, default))!;
        var chain = await store.Trace(seal, default);
        Assert.Equal("COPY", chain.Creation.Command.Action);
        Assert.Equal("SAVE", chain.Draft.Command.Action);
        Assert.NotNull(chain.Creation.Receipt.State.CopiedFrom);
        Assert.Null(chain.Creation.Origin);
        foreach (var action in new[] { "ISSUE", "ACCEPT" })
        {
            var cmd = DirectCommand(f, action);
            var err = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Consume(f.Quote.Owner, cmd));
            Assert.Equal("QUOTE_SOURCE_UNAVAILABLE", err.Message);
            Assert.Empty(await QuoteEffects(h.Db, cmd.UseKey));
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Gates_fx_sealed_business_day_equals_end_exclusive()
    {
        await using var h = await Seed();
        var board = await FxSetup(h, "qtn-bp", legal: DirectLegal);
        await using var host = board.Host;
        var identity = FxIdentity("SIM-A");
        var obs = await board.Maker.Write("/rate-creation-contexts", new { seriesIdentity = identity, policyId = board.Policy });
        var draft = JsonSerializer.SerializeToNode(FxContent(GlBusinessDay, true))!.AsObject();
        draft["toExclusive"] = GlBusinessDay.AddDays(1).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var command = FxInput(obs, new { seriesIdentity = identity, draft });
        var root = (await board.Maker.Write("/rates/drafts", command)).GetProperty("seriesId").GetGuid();
        await FxPublish(board, root);
        var store = new FxPublicationStoreV1(h.Db, board.Ledger);
        var rate = await store.Latest<FxVersion>(root, "RATE", null, default);
        Assert.NotNull(rate);
        Assert.Equal(GlBusinessDay.AddDays(1), rate.Content.ToExclusive);
        var reference = new QuoteRefV1("FIN-FX-01", rate.Id, rate.Sequence,
            MainOwnerOperationJournalV1.Digest(BusinessPartnerWorkspaceV1.Canonical(rate)), "RATE_VERSION");
        var basis = new QuoteFxBasisV1(root, reference, rate.Content.Rate, "CNY", "USD", GlBusinessDay.AddDays(1));
        var scope = new ManufacturingFinanceScopeV1(h.Db, ScopeEnvironment.ToString("D"));
        var context = await scope.IssueContextAsync(board.Ledger, h.User, default);
        var f = await DirectSeal(h, fx: new(basis, new(h, context), new(h.Db, null!, scope)));
        Assert.Equal(basis, f.Seal.State.Version!.Content.Sources.Fx);
        foreach (var action in new[] { "ISSUE", "ACCEPT" })
        {
            var cmd = DirectCommand(f, action);
            var err = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Consume(f.Quote.Owner, cmd));
            Assert.Equal((412, "QUOTE_RATE_CHANGED"), (err.Status, err.Message));
            Assert.Empty(await QuoteEffects(h.Db, cmd.UseKey));
        }
        Assert.Equal(0L, await UseCount(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0440_Gates_consistent_intake_origin_already_present_at_creation()
    {
        await using var h = await Seed();
        var f = await DirectSeal(h, path: DirectPath.Intake);
        var q = f.Quote;
        var store = new FormalQuoteStoreV1(h.Db, ScopeEnvironment, "REAL", q.Protection);
        var creation = await store.Operation(q.Created.OperationId, default);
        Assert.Equal(q.Host.Origin, creation!.Origin);
        Assert.NotNull(creation.Origin!.IntakeId);
        foreach (var action in new[] { "ISSUE", "ACCEPT" })
        {
            var cmd = DirectCommand(f, action);
            var e = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Consume(q.Owner, cmd));
            Assert.Equal((503, "QUOTE_SOURCE_UNAVAILABLE"), (e.Status, e.Message));
            Assert.Empty(await QuoteEffects(h.Db, cmd.UseKey));
        }
    }
}
