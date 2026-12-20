using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Oa;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wf;
using CP6.Core.Services.Wms;
using CP6.Entity.DomainModels.Fin;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Oa.ApprovalBusinessProfileV2;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static readonly Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider AssetApprovalProtection = new();
    private sealed class HistoricalBookConsumer(CP6Context db) : IFinMasterUseConsumerV1
    {
        public FinMasterConsumerIntentsV1 UseIntents { get; } = new(db);
    }

    private sealed class AssetPermissions(CP6Context db, Guid actor) : ICurrentPermissionContext, IPermissionAggregator
    {
        public Task<UserPermissionContext> GetAsync() => BuildAsync(actor);
        public Task<UserPermissionContext> BuildAsync(Guid id) => BuildAsync(id, default);
        public Task<UserPermissionContext> BuildAsync(Guid id, CancellationToken ct) => PostgreSqlPermissionReader.ReadAsync(db, id, ct);
        public Task<UserPermissionContext> PrewarmAsync(Guid id) => BuildAsync(id);
        public void Invalidate(Guid id) { }
        public void InvalidateByRole(int id) { }
    }

    private static AssetControlOwnerV1 AssetService(CP6Context db, Guid actor)
    {
        var iam = new IamAdministrationV1(db, new AssetPermissions(db, actor), AssetApprovalProtection);
        var finance = new ManufacturingFinanceScopeV1(db, ScopeEnvironment.ToString("D"));
        var catalog = new AuthorizationCatalogStoreV1();
        catalog.RegisterScope("mes-machine", "模拟机器", [1, 2, 3, 4, 5], 1);
        catalog.RegisterFields("mes-machine", []);
        catalog.Seal();
        var user = new Microsoft.AspNetCore.Http.DefaultHttpContext
            { User = CurrentPermissionContextTests.Principal(actor, db.CurrentTenantId) };
        var operations = new OperationsOwnerV1(db, new OperationsHttp { HttpContext = user }, _ => Task.FromResult(actor), catalog.Capture);
        return new(db, iam, finance, new(db, iam, finance, operations));
    }

    [CurrentPermissionPostgresFact]
    public Task WP1152_real_OA_category_activation_commit_loss_scope_and_exact_original() =>
        ExerciseAssetApproval(replaceCategory: false);

    [CurrentPermissionPostgresFact]
    public Task WP1152_category_change_invalidates_old_approval_and_same_card_reenters_review() =>
        ExerciseAssetApproval(replaceCategory: true);

    private async Task ExerciseAssetApproval(bool replaceCategory)
    {
        var fault = new CommitFault();
        var probe = new CommandHook();
        await using var h = await Seed(fault, probe);
        var db = h.Db;
        var tenant = h.Tenant;
        var (binding, flows, initial) = await PrepareBinding(h);
        var reviewer = Guid.NewGuid();
        var professional = await GrantDelegate(h, "asset-professional");
        var executor = await GrantDelegate(h, "asset-executor");
        db.Sys_Roles.Add(new() { RoleId = 73, RoleName = "隔离模拟资产审批角色" });
        db.Sys_Users.Add(new() { Id = reviewer, TenantId = tenant, UserName = "SIMULATED-ASSET-REVIEWER", RoleId = 73, Enable = true });
        await db.SaveChangesAsync();
        await TaskPermission(h, reviewer);
        await EngineeringAction(h, "oa-inbox", "query");
        foreach (var menu in new[] { "fin-asset-category", "fin-asset-card", "fin-account", "fin-period" })
        {
            await EngineeringAction(h, menu, "view");
            var key = await db.Sys_Menus.Where(x => x.MenuKey == menu).Select(x => x.MenuId).SingleAsync();
            if (!await db.Sys_RoleMenus.AnyAsync(x => x.MenuId == key && x.RoleId == 72))
                db.Sys_RoleMenus.Add(new() { RoleId = 72, MenuId = key });
            await db.SaveChangesAsync();
            if (menu.StartsWith("fin-asset-"))
                foreach (var action in new[] { "add", "edit", "review", "submit", "publish", "activate", "retire", "review-withdraw" })
                    await EngineeringAction(h, menu, action);
        }
        db.ChangeTracker.Clear();
        await EngineeringAction(h, "fin-account", "center-view");
        var machineAuthority = await GrantMachine(h);
        await SeedMachine(h);
        var machine = Assert.Single(await new ResourceSourceOwnerV1(db, machineAuthority).ListAsync("MACHINE")).Reference;
        var head = await flows.ReadHeadAsync("binding-flow");
        var draft = await flows.CreateNextDraftAsync("binding-flow", NextDraftCommand(head.Version, initial, "asset-next"));
        var edit = await flows.SaveAsync("binding-flow", AuthoringCommand("asset-flow", draft.ResourceVersion, "隔离模拟资产审批", StartSchema));
        var published = await flows.PublishAsync("binding-flow", PublicationCommand(await Preview(flows, "binding-flow", edit), "asset-publish"));
        var flowVersion = published.Result!.Publication!.VersionId;
        var time = BindingTime();
        var submitter = Guid.NewGuid();
        var receiveService = Guid.NewGuid();
        var receiptService = Guid.NewGuid();
        var ledger = Guid.NewGuid();
        var scope = new FinanceScopeV1(ScopeEnvironment.ToString("D"), tenant, "SIMULATED-ASSET-LEGAL", "SIMULATED-ASSET-BOOK", "REAL");
        var day = new DateOnly(2027, 1, 1);
        var calendar = await MakeBudgetCalendar(db, 2027);
        var start = calendar.Periods[2];
        var policyId = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_mfg_v1.ledgers(tenant_id,id,environment_id,mode,legal_entity_key,ledger_key,currency,business_date)
            VALUES ({tenant},{ledger},{scope.EnvironmentId},'REAL',{scope.LegalEntityKey},{scope.LedgerKey},'CNY',{day});
            INSERT INTO cp6_fin_mfg_v1.members(tenant_id,ledger_id,subject_id) VALUES
                ({tenant},{ledger},{h.User}),({tenant},{ledger},{reviewer}),({tenant},{ledger},{professional}),({tenant},{ledger},{executor});
            INSERT INTO cp6_fin_gl_v1.books(tenant_id,ledger_id,scheme,basis_key,roles,currencies,professional_available,policy_from,policy_revision)
                VALUES ({tenant},{ledger},'CN-GAAP','SIMULATED',ARRAY['REVENUE','EXPENSE'],ARRAY['CNY'],true,{day},{Guid.NewGuid()});
            INSERT INTO cp6_fin_gl_v1.use_registrations
                (tenant_id,ledger_id,id,consumer_owner,service_type,purpose,journal_prefix,result_contract,revision,enabled)
                VALUES ({tenant},{ledger},{Guid.NewGuid()},{AssetOwner},{typeof(AssetControlOwnerV1).FullName},'GL_AUTO',
                    {AssetControlOwnerV1.UsePrefix},{AssetControlOwnerV1.UseContract},1,true);
            INSERT INTO cp6_fin_asset_v1.writers(tenant_id,ledger_id,mode) VALUES({tenant},{ledger},'CONTROLLED');
            INSERT INTO cp6_asset_approval_fact_v1.registrations(environment_id,tenant_id,principal_id,revision,enabled,can_receive,can_query,evidence_mode)
                VALUES ({ScopeEnvironment},{tenant},{receiveService},{Guid.NewGuid()},true,true,true,'DEMO');
            INSERT INTO cp6_approval_receipt_v2.registrations(environment_id,tenant_id,principal_id,owner,revision,enabled,can_receive,can_query,can_recover,evidence_mode)
                VALUES ({ScopeEnvironment},{tenant},{receiptService},{AssetOwner},{Guid.NewGuid()},true,true,true,false,'DEMO');
            """);
        foreach (var kind in new[] { AssetCategoryKind, AssetCardKind })
        {
            var policy = new AssetApprovalPolicyV1(1, 8, "HALF_UP", day, day.AddYears(1), policyId, "CNY", calendar.Id,
                start, DateTimeOffset.UtcNow.AddDays(1));
            var bytes = ApprovalCanonicalV2.Bytes(policy);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_approval_binding_v2.registrations(tenant_id,environment_id,biz_type,subject_kind,owner,revision,snapshot_schema,snapshot_fields,enabled,service_principal,audience,fixed_route,evidence_mode)
                VALUES ({tenant},{ScopeEnvironment},{AssetBizType},{kind},{AssetOwner},{Guid.NewGuid()},{AssetSnapshotSchema},'[]',true,{submitter},'CP6.Services',{AssetDecisionRoute},'DEMO');
                INSERT INTO cp6_asset_approval_v1.policies(environment_id,tenant_id,ledger_id,subject_kind,id,version,payload,digest)
                VALUES ({ScopeEnvironment},{tenant},{ledger},{kind},'SIMULATED-ASSET','1',{bytes},{ApprovalCanonicalV2.Hash(bytes)});
                INSERT INTO cp6_asset_approval_v1.policy_heads(environment_id,tenant_id,ledger_id,subject_kind,id,version)
                VALUES ({ScopeEnvironment},{tenant},{ledger},{kind},'SIMULATED-ASSET','1');
                """);
            var bound = await binding.SaveAsync(null, null, BindingBytes(BindingInput(flowVersion, time) with
                { BizType = AssetBizType, SubjectKind = kind, DetailRoute = kind == AssetCategoryKind ? "/fin/asset-category" : "/fin/asset-card" }));
            Assert.Equal(AssetOwner, bound.Result.Owner);
        }
        var context = new ManufacturingFinanceScopeV1(db, scope.EnvironmentId);
        var makerContext = await context.IssueContextAsync(ledger, h.User, default);
        var reviewContext = await context.IssueContextAsync(ledger, professional, default);
        var applyContext = await context.IssueContextAsync(ledger, executor, default);
        await using (var lockTx = await db.Database.BeginTransactionAsync())
        {
            var locks = 0;
            probe.Before = sql =>
            {
                if (sql.CommandText.Contains("cp6_fin_asset_v1.pin_writer(")) locks++;
                return Task.CompletedTask;
            };
            await lockTx.CreateSavepointAsync("asset_gate");
            await AssetControlGateV1.Lock(db, ledger, default);
            await AssetControlGateV1.Lock(db, ledger, default);
            Assert.Equal(1, locks);
            await lockTx.RollbackToSavepointAsync("asset_gate");
            await AssetControlGateV1.Lock(db, ledger, default);
            await AssetControlGateV1.Lock(db, ledger, default);
            Assert.Equal(2, locks);
            probe.Before = null;
            await lockTx.RollbackAsync();
        }
        var maker = AssetService(db, h.User);
        var submit = AssetService(db, professional);
        var apply = AssetService(db, executor);
        var asset = await AddAccount("SIM-ASSET", AccountType.Asset, 1);
        var accumulated = await AddAccount("SIM-ACC", AccountType.Asset, 2);
        var expense = await AddAccount("SIM-EXPENSE", AccountType.Expense, 1);
        var machineRef = new FinancialSourceRefV1(machine.Owner, machine.Id, machine.Version, machine.Digest, "COST_ATTRIBUTION");
        var center = await AddAccount("SIM-CENTER", AccountType.Expense, 1,
            new CostCenterContentV1("隔离模拟设备中心", "MACHINE", null, machineRef, null, day, null));
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_gl_v1.center_sources VALUES({tenant},{ledger},{machine.Owner},{machine.Id},daterange({day},null,'[)'),true)
            """);
        var category = await Create("category", new("A", "模拟资产类别", new(null, 1, 60, "0.1",
            asset.Id, accumulated.Id, expense.Id, policyId, day), null));
        var release = await Review("category", category);
        var released = await Apply("category", "publish", release);
        Assert.Equal("PUBLISHED", released.State);
        Assert.Equal("1", released.TreeRevision);
        var card = new AssetCardDraftV1
        {
            CategoryId = category.Id, MachineId = machine.Id, Registration = "NEW_REGISTER", AcquisitionDate = day, EffectiveDate = day,
            CalendarId = calendar.Id, StartPolicyId = policyId, OriginalValue = "12000.00000001", Currency = "CNY",
            MethodMode = "INHERIT", LifeMode = "INHERIT", SalvageMode = "RATE", SalvageRate = "0", ExpenseMode = "INHERIT",
            Recognition = new("NO_NEW_ACCOUNTING_POLICY", "SIM-NO-GL")
        };
        var saved = await Create("card", new("A1", "模拟设备", null, card));
        var missing = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            submit.Preview(reviewContext, "card", saved.Id, _ => Task.FromResult(professional), default));
        Assert.Equal("RECOGNITION_UNPROVEN", missing.Message);
        var source = new AssetSourceOriginalV1(scope, saved.Id, "A1", card.Recognition.Kind!, card.Recognition.Locator!, "1",
            policyId, category.Id, "CNY", card.OriginalValue, "0.00000000", day, calendar.Id, start, null, null, null, 1, 60, null, null, machine.Id, center.Id);
        var sourceId = Guid.NewGuid();
        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            await new MainOwnerOperationJournalV1(db).Store("FinancePolicy", "FIN-ASSET-01.source.v1", sourceId,
                Guid.NewGuid(), [1], source, [saved.Id], new { simulated = true }, default);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_fin_asset_v1.source_heads
                VALUES({tenant},{ledger},'SIM-NO-GL','FinancePolicy',{sourceId},1,
                   {MainOwnerOperationJournalV1.Digest(MainOwnerOperationJournalV1.Encode(source))},
                   daterange({day},null,'[)'),clock_timestamp()+interval '1 day',true)
                """);
            await tx.CommitAsync();
        }
        var activation = await Review("card", saved);
        Assert.Equal(machineRef, activation.Basis!.Machine);
        Assert.Equal(center, activation.Basis.Center!.Version);
        // 第二个用途未登记，首批科目意图、证明、回执和应用必须全部回滚。
        var unregistered = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            apply.Execute(applyContext, "card", "activate", ApplyCommand(activation), _ => Task.FromResult(executor), default));
        Assert.Equal("CONSUMER_REGISTRATION_UNPROVEN", unregistered.Message);
        Assert.Equal(1, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_fin_gl_v1.use_intents WHERE tenant_id={tenant}
            """).SingleAsync());
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_gl_v1.use_registrations
                (tenant_id,ledger_id,id,consumer_owner,service_type,purpose,journal_prefix,result_contract,revision,enabled)
                VALUES ({tenant},{ledger},{Guid.NewGuid()},{AssetOwner},{typeof(AssetControlOwnerV1).FullName},'COST_ATTRIBUTION',
                    {AssetControlOwnerV1.UsePrefix},{AssetControlOwnerV1.UseContract},1,true)
            """);
        Assert.Equal(0, await Count());
        Assert.Equal("0.00000000", activation.Basis!.Residual);
        Assert.Equal(start, activation.Basis.StartPeriod);
        if (replaceCategory)
        {
            await ReissueAfterCategoryChange();
            return;
        }
        // 政策不匹配只登记阻断。恢复原政策后才允许同一决定产生后版回执。
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_asset_approval_v1.policies(environment_id,tenant_id,ledger_id,subject_kind,id,version,owner,payload,digest)
            SELECT environment_id,tenant_id,ledger_id,subject_kind,'SIMULATED-OTHER',version,owner,payload,digest
            FROM cp6_asset_approval_v1.policies WHERE tenant_id={tenant} AND subject_kind={AssetCardKind};
            UPDATE cp6_asset_approval_v1.policy_heads SET id='SIMULATED-OTHER' WHERE tenant_id={tenant} AND subject_kind={AssetCardKind};
            """);
        var blocked = await apply.Execute(applyContext, "card", "activate", ApplyCommand(activation), _ => Task.FromResult(executor), default);
        Assert.Equal("BLOCKED", blocked.State);
        Assert.Equal(0, await Count());
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_asset_approval_v1.policy_heads SET id='SIMULATED-ASSET' WHERE tenant_id={tenant} AND subject_kind={AssetCardKind};
            """);
        var command = ApplyCommand(activation);
        fault.Armed = true;
        var lost = await Assert.ThrowsAsync<IamAdministrationExceptionV1>(() =>
            apply.Execute(applyContext, "card", "activate", command, _ => Task.FromResult(executor), default));
        Assert.Equal("IAM_OPERATION_UNKNOWN", lost.Message);
        var result = await apply.Recover(applyContext, "card", "activate", command.CommandId, _ => Task.FromResult(executor), default);
        Assert.Equal("IN_USE", result.State);
        Assert.Equal("12000.00000001", result.Basis!.Net);
        Assert.Equal(1, await Count());
        var replay = await apply.Execute(applyContext, "card", "activate", command, _ => Task.FromResult(executor), default);
        Assert.Equal(JsonSerializer.Serialize(result), JsonSerializer.Serialize(replay));
        var conflict = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            apply.Execute(applyContext, "card", "activate", command with { Reason = "异体" }, _ => Task.FromResult(executor), default));
        Assert.Equal(409, conflict.Status);
        await RecoverGap(result, blocked);
        Assert.Equal(1, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_fin_asset_v1.balance_facts WHERE tenant_id={tenant}
              AND original=12000.00000001 AND accumulated=0 AND residual=0 AND net=12000.00000001
            """).SingleAsync());
        Assert.False(await db.JournalEntries.AnyAsync(x => x.TenantId == tenant));
        Assert.Equal(3, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_fin_gl_v1.use_results WHERE tenant_id={tenant}
            """).SingleAsync());

        var history = JsonSerializer.SerializeToElement(await apply.List(applyContext, "card", saved.Id, null, 1,
            _ => Task.FromResult(executor), default), JsonSerializerOptions.Web);
        var currentItem = history.GetProperty("items")[0];
        Assert.Equal(result.ReceiptId, currentItem.GetProperty("receiptId").GetGuid());
        Assert.Equal(result.ActivationId, replay.ActivationId);
        Assert.Equal("IN_USE", currentItem.GetProperty("state").GetString());
        Assert.Equal(result.Basis.Original, currentItem.GetProperty("basis").GetProperty("original").GetString());
        var proposal = await maker.Execute(makerContext, "card", "revise", new(Guid.NewGuid(), scope, saved.Id, result.Rv,
            "模拟后续财务提案", new("A1", "模拟设备", null, card with { EffectiveDate = day.AddDays(5),
                LifeMode = "OVERRIDE", LifeMonths = 48 })), _ => Task.FromResult(h.User), default);
        Assert.Equal("PROPOSED", proposal.State);
        Assert.Equal(result.Rv, proposal.Rv);
        Assert.Equal(1, await Count());
        var external = Environment.GetEnvironmentVariable("CP6_ASSET_REPLAY_OUTPUT");
        if (!string.IsNullOrWhiteSpace(external))
        {
            await using var output = new FileStream(Path.Combine(external, "asset-replay.json"), FileMode.CreateNew);
            await JsonSerializer.SerializeAsync(output, new { history, result, released }, JsonSerializerOptions.Web);
        }

        // 模拟提供方预先持有旧账簿的真实 FM15 原回执。资产链只回读，不为导入补签旧使用。
        var creation = JsonSerializer.SerializeToElement(await maker.Creation(makerContext, "card", _ => Task.FromResult(h.User), default));
        var openingId = creation.GetProperty("id").GetGuid();
        var historical = new HistoricalBookConsumer(db);
        const string historicalOwner = "SIMULATED.OpeningBook";
        const string historicalPrefix = "SIMULATED.OpeningBook/";
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_gl_v1.use_registrations
                (tenant_id,ledger_id,id,consumer_owner,service_type,purpose,journal_prefix,result_contract,revision,enabled)
                VALUES ({tenant},{ledger},{Guid.NewGuid()},{historicalOwner},{typeof(HistoricalBookConsumer).FullName},'GL_AUTO',
                    {historicalPrefix},'SIMULATED.OpeningBook.result',1,true)
            """);
        FinancialSourceRefV1 oldUse;
        await using (var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable))
        {
            var gl = new GlAccountWorkflowOwnerV1(db, new(db, new AssetPermissions(db, h.User), AssetApprovalProtection), context);
            var participant = await gl.JoinConsumerAsync(historical, "GL_AUTO", makerContext, _ => Task.FromResult(h.User),
                (_, _) => throw new InvalidOperationException("测试预置原件不能回放其他意图"), default);
            var use = new FinMasterUseSubjectV1(scope, "simulated/" + openingId, "simulated-book/" + openingId,
                day, "CNY", "GL_AUTO", [new("asset", asset.Id, asset, "GL_AUTO"), new("accumulated", accumulated.Id, accumulated, "GL_AUTO")]);
            var intent = await participant.StageIntentAsync(use, default);
            oldUse = (await participant.EnlistAsync(intent, use, default)).ReceiptRef;
            var operation = Guid.NewGuid();
            await new MainOwnerOperationJournalV1(db).Store(historicalPrefix + ledger.ToString("N"), "SIMULATED.OpeningBook.result",
                operation, h.User, [1], new { MasterUseReceipts = new[] { oldUse } }, [openingId], new { simulated = true }, default);
            await participant.FinalizeAsync(intent, use, oldUse, operation, openingId, default);
            await tx.CommitAsync();
        }
        var opening = new AssetOpeningDraftV1(new DateOnly(2027,2,28), "12000.00000001", 2,
            calendar.Periods[1].ToString("D"), "sim-book", "sim-review", "sim-history");
        var imported = card with { Opening = opening, Recognition = null, Registration = "OPENING_IMPORT",
            EffectiveDate = new DateOnly(2027,3,1) };
        var initialOpening = new AssetCommandV1(Guid.NewGuid(), scope, openingId, creation.GetProperty("expectedHead").GetString()!,
            "隔离模拟历史期初", new("A2", "模拟期初设备", null, imported));
        var openingDraft = await maker.Execute(makerContext, "card", "create", initialOpening, _ => Task.FromResult(h.User), default);
        var openingReviewer = Guid.NewGuid();
        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            foreach (var (owner, kind, locator) in new[] {
                ("Finance.Asset.OpeningBook", "OPENING_BOOK", opening.BookLocator!),
                ("Finance.Asset.OpeningReview", "OPENING_REVIEW", opening.ReviewLocator!),
                ("Finance.Asset.Fulfillment", "FULFILLMENT", opening.FulfillmentLocator!) })
            {
                var proof = source with { CardId = openingId, AssetNo = "A2", Kind = kind, Locator = locator, Opening = opening,
                    OriginalUse = kind == "OPENING_BOOK" ? oldUse : null, ReviewerId = kind == "OPENING_REVIEW" ? openingReviewer : null };
                var operation = Guid.NewGuid();
                await new MainOwnerOperationJournalV1(db).Store(owner, "FIN-ASSET-01.source.v1", operation,
                    proof.ReviewerId ?? Guid.NewGuid(), [1], proof, [openingId], new { simulated = true }, default);
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO cp6_fin_asset_v1.source_heads
                    VALUES({tenant},{ledger},{locator},{owner},{operation},1,
                        {MainOwnerOperationJournalV1.Digest(MainOwnerOperationJournalV1.Encode(proof))},
                        daterange({day},null,'[)'),clock_timestamp()+interval '1 day',true)
                    """);
            }
            await tx.CommitAsync();
        }
        var openingPlan = await Review("card", openingDraft);
        Assert.Equal(oldUse, openingPlan.Basis!.Sources[0]);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_fin_asset_v1.source_heads SET enabled=false WHERE tenant_id={tenant} AND locator='sim-review'
            """);
        var revoked = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => apply.Execute(applyContext, "card", "activate",
            ApplyCommand(openingPlan), _ => Task.FromResult(executor), default));
        Assert.Equal("LEGACY_UNPROVEN", revoked.Message);
        Assert.Equal(1, await Count());
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_fin_asset_v1.source_heads SET enabled=true WHERE tenant_id={tenant} AND locator='sim-review'
            """);
        var parallel = await Task.WhenAll(Race("card", openingPlan), Race("card", openingPlan));
        Assert.Single(parallel, x => x == "FULLY_DEPRECIATED");
        Assert.Equal(2, await Count());
        Assert.Equal(1, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_fin_asset_v1.balance_facts WHERE tenant_id={tenant} AND root_id={openingId}
              AND accumulated=12000.00000001 AND fulfilled=2 AND last_period={calendar.Periods[1]} AND net=0
            """).SingleAsync());

        // 两个类别在同一树头冻结相反的父链。第二笔只能失效或整笔回滚，不得形成环。
        var secondCategory = await Create("category", new("B", "第二模拟类别", category.Intent.Draft!.Category, null));
        var b = await Apply("category", "publish", await Review("category", secondCategory));
        var switched = await Revise(released, category.Intent.Draft!, b.Id);
        var reversed = await Revise(b, secondCategory.Intent.Draft!, released.Id);
        var planA = await Review("category", switched);
        var planB = await Review("category", reversed);
        var outcomes = await Task.WhenAll(Race("category", planA), Race("category", planB));
        Assert.Single(outcomes, item => item == "PUBLISHED");
        Assert.Equal(3, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_fin_asset_v1.tree_versions WHERE tenant_id={tenant}
            """).SingleAsync());
        async Task ReissueAfterCategoryChange()
        {
            Assert.Equal("3", activation.Basis!.CategoryRevision);
            var frozen = ApplyCommand(activation);
            var maintenance = new AssetMetadataV1("隔离模拟新位置", null, null);
            var denied = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                maker.Execute(makerContext, "card", "metadata", new(Guid.NewGuid(), scope, saved.Id, activation.Rv,
                    "送审中禁止维护", Metadata: maintenance), _ => Task.FromResult(h.User), default));
            Assert.Equal("METADATA_INVALID", denied.Message);
            var amended = await maker.Execute(makerContext, "category", "revise",
                new(Guid.NewGuid(), scope, released.Id, released.Rv, "类别换版", category.Intent.Draft! with { Name = "新类别版本" }),
                _ => Task.FromResult(h.User), default);
            var latest = await Apply("category", "publish", await Review("category", amended));
            Assert.Equal("6", latest.Revision);
            Assert.Equal("PUBLISHED", latest.State);
            var stale = await apply.Execute(applyContext, "card", "activate", frozen, _ => Task.FromResult(executor), default);
            Assert.Equal("STALE", stale.State);
            Assert.Equal("3", stale.Revision);
            Assert.Equal(activation.SubmissionId, stale.SubmissionId);
            Assert.Equal(activation.DecisionId, stale.DecisionId);
            Assert.Null(stale.ActivationId);
            Assert.Empty(stale.MasterUseReceipts);
            await Receipt(stale);
            var historyBefore = await CurrentCards();
            var oldDecision = await new AssetApprovalStoreV1(db, ScopeEnvironment)
                .CommittedDecision(stale.SubmissionId!.Value, default);
            var previous = stale;
            var evidence = new List<object>();
            foreach (var state in new[] { "STALE", "REJECTED", "WITHDRAWN" })
            {
                Assert.Equal(state, previous.State);
                var metadata = new AssetCommandV1(Guid.NewGuid(), scope, saved.Id, previous.Rv, "隔离模拟位置变更",
                    Metadata: maintenance with { Location = "隔离模拟新位置-" + state });
                var updated = await maker.Execute(makerContext, "card", "metadata", metadata, _ => Task.FromResult(h.User), default);
                var recovered = await maker.Recover(makerContext, "card", "metadata", metadata.CommandId, _ => Task.FromResult(h.User), default);
                Assert.Equal(JsonSerializer.Serialize(updated), JsonSerializer.Serialize(recovered));
                Assert.Equal(state, updated.State);
                Assert.Equal(previous.ReceiptId, updated.ReceiptId);
                var current = await CurrentCards();
                var row = Assert.Single(current.GetProperty("items").EnumerateArray()).Deserialize<AssetItemV1>(JsonSerializerOptions.Web)!;
                Assert.Equal((saved.Id, updated.Rv, state), (row.Id, row.Rv, row.State));
                Assert.Equal(card with { Location = metadata.Metadata!.Location }, row.Draft.Card);
                var revised = await maker.Execute(makerContext, "card", "revise",
                    new(Guid.NewGuid(), scope, row.Id, row.Rv, "按现行类别修订", row.Draft), _ => Task.FromResult(h.User), default);
                Assert.Equal("DRAFT", revised.State);
                Assert.Null(revised.SubmissionId);
                evidence.Add(new { updated, recovered, current, revised });
                var review = await Review("card", revised, state switch
                {
                    "STALE" => "reject", "REJECTED" => "withdraw", _ => "approve"
                });
                Assert.Equal("6", review.Basis!.CategoryRevision);
                Assert.NotEqual(previous.SubmissionId, review.SubmissionId);
                Assert.NotEqual(previous.DecisionId, review.DecisionId);
                Assert.Equal(0, await Count());
                if (state != "WITHDRAWN")
                {
                    previous = await Apply("card", "activate", review);
                    continue;
                }

                // 原审批重复投递及旧申请竞争，不得覆盖新申请或产生第二份余额。
                Assert.Equal(200, (await Receiver().ReceiveAsync(oldDecision!.Payload)).Status);
                var staleReplay = await apply.Recover(applyContext, "card", "activate", frozen.CommandId, _ => Task.FromResult(executor), default);
                Assert.Equal(JsonSerializer.Serialize(stale), JsonSerializer.Serialize(staleReplay));
                var race = await Task.WhenAll(Race("card", activation), Race("card", review));
                Assert.Equal(new[] { "HEAD_STALE", "IN_USE" }, race);
                Assert.Equal(1, await Count());
                Assert.Equal(review.DecisionId, await db.Database.SqlQuery<Guid>($"""
                    SELECT a.decision_id AS "Value" FROM cp6_fin_asset_v1.activations a JOIN cp6_fin_asset_v1.balance_facts b
                    ON (a.tenant_id,a.ledger_id,a.root_id,a.id)=(b.tenant_id,b.ledger_id,b.root_id,b.activation_id)
                    WHERE a.tenant_id={tenant} AND a.root_id={saved.Id}
                    """).SingleAsync());
            }
            var outputPath = Environment.GetEnvironmentVariable("CP6_ASSET_REPLAY_OUTPUT");
            if (!string.IsNullOrWhiteSpace(outputPath))
            {
                await using var file = new FileStream(Path.Combine(outputPath, "asset-reissue.json"), FileMode.CreateNew);
                await JsonSerializer.SerializeAsync(file, new { historyBefore, stale, latest, evidence, final = await CurrentCards() },
                    JsonSerializerOptions.Web);
            }

            async Task<JsonElement> CurrentCards() => JsonSerializer.SerializeToElement(
                await maker.List(makerContext, "card", null, null, 1, _ => Task.FromResult(h.User), default), JsonSerializerOptions.Web);
        }

        async Task<AssetResultV1> Revise(AssetResultV1 previous, AssetInputV1 body, Guid parent)
        {
            var cmd = new AssetCommandV1(Guid.NewGuid(), scope, previous.Id, previous.Rv, "隔离模拟改版",
                body with { Category = body.Category! with { ParentId = parent } });
            return await maker.Execute(makerContext, "category", "revise", cmd, _ => Task.FromResult(h.User), default);
        }
        async Task<string> Race(string kind, AssetResultV1 pending)
        {
            await using var other = server.Context(new TenantContext { CurrentTenantId = tenant });
            var service = AssetService(other, executor);
            try
            {
                return (await service.Execute(applyContext, kind, kind == "category" ? "publish" : "activate",
                    ApplyCommand(pending), _ => Task.FromResult(executor), default)).State;
            }
            catch (OrderPriceCorrectionException e) when (e.Status is 409 or 412 or 422 or 503) { return e.Message; }
            catch (Npgsql.PostgresException e) when (e.SqlState == "23505") { return e.SqlState; }
        }

        Task<int> Count() => db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_fin_asset_v1.activations WHERE tenant_id={tenant}
            """).SingleAsync();
        AssetCommandV1 ApplyCommand(AssetResultV1 submitted) => new(Guid.NewGuid(), scope, submitted.Id, submitted.Rv,
            "隔离模拟应用", SubmissionId: submitted.SubmissionId, DecisionId: submitted.DecisionId);
        async Task<AssetResultV1> Apply(string kind, string action, AssetResultV1 submitted)
        {
            var result = await apply.Execute(applyContext, kind, action, ApplyCommand(submitted), _ => Task.FromResult(executor), default);
            await Receipt(result);
            return result;
        }
        async Task<AssetResultV1> Create(string kind, AssetInputV1 input)
        {
            var json = JsonSerializer.SerializeToElement(await maker.Creation(makerContext, kind, _ => Task.FromResult(h.User), default));
            var command = new AssetCommandV1(Guid.NewGuid(), scope, json.GetProperty("id").GetGuid(),
                json.GetProperty("expectedHead").GetString()!, "隔离模拟草稿", input);
            return await maker.Execute(makerContext, kind, "create", command, _ => Task.FromResult(h.User), default);
        }

        IntakeAuthority Authority(Guid principal) => new(new(ScopeEnvironment, tenant, principal, "SIMULATED-ASSET",
            "CP6.Services", "1", true, "DEMO"));

        AssetApprovalFactReceiverV1 Receiver() => new(db, ScopeFence(h), Authority(receiveService),
            new(db, ScopeFence(h)), AssetApprovalProtection);

        async Task<AssetResultV1> Review(string kind, AssetResultV1 row, string action = "approve")
        {
            var view = JsonSerializer.SerializeToElement(await submit.Preview(reviewContext, kind, row.Id,
                _ => Task.FromResult(professional), default));
            var input = new AssetCommandV1(Guid.NewGuid(), scope, row.Id, row.Rv, "隔离模拟专业复核",
                Preview: view.GetProperty("preview").GetString());
            var self = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                maker.Execute(makerContext, kind, "review", input, _ => Task.FromResult(h.User), default));
            Assert.Equal("SEPARATION_REQUIRED", self.Message);
            var pending = await submit.Execute(reviewContext, kind, "review", input, _ => Task.FromResult(professional), default);
            var payload = await db.Database.SqlQuery<byte[]>($"""
                SELECT payload AS "Value" FROM cp6_asset_approval_v1.outbox WHERE tenant_id={tenant}
                    AND submission_id={pending.SubmissionId}
                """).SingleAsync();
            var original = ApprovalSubmissionWireV2.Parse(payload).Value;
            var permissions = new AssetPermissions(db, professional);
            var fence = ScopeFence(h);
            var tool = ToolApproval(h);
            var intake = new ApprovalIntakeOwnerV2(db, fence, Authority(submitter), tool, flows,
                new(tool, asset: new(db, fence, submit, permissions, permissions))) { ReceiveClock = () => time.AddSeconds(1) };
            var accepted = await intake.SubmitAsync(payload);
            Assert.Equal(original.SubmissionId, accepted.Ack.SubmissionId);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_asset_approval_fact_v1.subject_grants(environment_id,tenant_id,principal_id,submission_id,revision,enabled,can_receive,can_query)
                VALUES ({ScopeEnvironment},{tenant},{receiveService},{original.SubmissionId},{Guid.NewGuid()},true,true,true);
                INSERT INTO cp6_approval_receipt_v2.subject_grants(environment_id,tenant_id,principal_id,submission_id,owner,revision,enabled,can_receive,can_query,can_recover)
                VALUES ({ScopeEnvironment},{tenant},{receiptService},{original.SubmissionId},{AssetOwner},{Guid.NewGuid()},true,true,true,false);
                """);
            Assert.Equal("RUNNING", (await Starter(h).RunAsync(tenant)).State);
            if (action == "withdraw")
            {
                var id = original.SubmissionId;
                var requested = await submit.Execute(reviewContext, kind, "withdraw",
                    new(Guid.NewGuid(), scope, row.Id, pending.Rv, "隔离模拟撤回", SubmissionId: id),
                    _ => Task.FromResult(professional), default);
                Assert.Equal("WITHDRAW_PENDING", requested.State);
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO cp6_approval_withdraw_v2.registrations(environment_id,tenant_id,principal_id,owner,fact_owner,revision,enabled,can_query,can_relay,evidence_mode)
                    VALUES ({ScopeEnvironment},{tenant},{submitter},{AssetOwner},{AssetWithdrawalOwner},{Guid.NewGuid()},true,true,true,'DEMO');
                    INSERT INTO cp6_approval_withdraw_v2.subject_grants(environment_id,tenant_id,principal_id,owner,submission_id,revision,enabled,can_query,can_relay)
                    VALUES ({ScopeEnvironment},{tenant},{submitter},{AssetOwner},{id},{Guid.NewGuid()},true,true,true);
                    """);
                var workflow = new ApprovalWithdrawalOwnerV2(db, fence, Authority(submitter),
                    new(tool, asset: new(db, fence, submit, permissions, permissions)));
                var prior = await workflow.ContextAsync(id);
                var withdrawal = await new AssetApprovalStoreV1(db, ScopeEnvironment).Withdrawal(id, default);
                var withdrawn = await workflow.WithdrawAsync(id, $"\"{prior.SubmissionRowVersion}\"", withdrawal!.Canonical);
                Assert.Equal("WITHDRAWN", withdrawn.Ack.State);
            }
            else
            {
                var actor = DecisionActor(h, reviewer);
                var proof = new AssetPermissions(db, reviewer);
                var decisions = new ApprovalTaskDecisionOwnerV2(db, fence, TaskAuthority(actor), tool,
                    new(tool, asset: new(db, fence, submit, proof, proof)));
                var task = await db.Wf_FlowTasks.AsNoTracking().SingleAsync(x => x.AssigneeId == reviewer && x.Status == 0);
                var detail = await decisions.ContextAsync(task.Id);
                var result = await decisions.DecideAsync(task.Id, new(Guid.NewGuid(), action, "隔离模拟独立审批",
                    detail.TaskRowVersion, detail.InstanceRowVersion), null, "\"" + detail.TaskRowVersion + "\"");
                Assert.NotNull(result.Result.DecisionId);
            }
            var raw = await db.Database.SqlQuery<byte[]>($"""
                SELECT payload AS "Value" FROM cp6_approval_decision_v2.outbox WHERE tenant_id={tenant}
                    AND consumer_owner={AssetOwner} AND submission_id={original.SubmissionId}
                """).SingleAsync();
            var envelope = ApprovalDecisionWireV2.Parse(raw).Value;
            var receiver = Receiver();
            Assert.Equal(202, (await receiver.ReceiveAsync(raw)).Status);
            Assert.Equal(200, (await receiver.ReadAsync(envelope.EventId)).Status);
            var fact = await new AssetApprovalStoreV1(db, ScopeEnvironment).CommittedDecision(original.SubmissionId, default);
            Assert.Equal("RECORDED", fact?.Disposition);
            Assert.Null(await new AssetApprovalStoreV1(db, ScopeEnvironment).Latest(fact!.Stream, default));
            return pending with { DecisionId = envelope.DecisionId };
        }

        async Task RecoverGap(AssetResultV1 result, AssetResultV1 blocked)
        {
            var store = new AssetApprovalStoreV1(db, ScopeEnvironment);
            var fact = await store.CommittedDecision(result.SubmissionId!.Value, default);
            var stream = fact!.Stream;
            var chain = await store.Receipts(stream, 0, 3, default);
            Assert.Equal(2, chain.Length);
            var first = chain[0];
            var second = chain[1];
            Assert.Equal(blocked.ReceiptId, first.ReceiptId);
            Assert.Equal(result.ReceiptId, second.ReceiptId);
            Assert.Equal(first.ReceiptId, second.PreviousReceiptId);
            var identity = Authority(receiptService).Identity;
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE cp6_approval_receipt_v2.registrations SET can_recover=true,revision={Guid.NewGuid()}
                WHERE (environment_id,tenant_id,principal_id)=({ScopeEnvironment},{tenant},{identity.Principal});
                UPDATE cp6_approval_receipt_v2.subject_grants SET can_recover=true,revision={Guid.NewGuid()}
                WHERE (environment_id,tenant_id,principal_id,submission_id)=({ScopeEnvironment},{tenant},{identity.Principal},{result.SubmissionId});
                INSERT INTO cp6_asset_approval_fact_v1.registrations(environment_id,tenant_id,principal_id,revision,enabled,can_receive,can_query,evidence_mode)
                VALUES ({ScopeEnvironment},{tenant},{identity.Principal},{Guid.NewGuid()},true,false,true,'DEMO');
                INSERT INTO cp6_asset_approval_fact_v1.subject_grants(environment_id,tenant_id,principal_id,submission_id,revision,enabled,can_receive,can_query)
                VALUES ({ScopeEnvironment},{tenant},{identity.Principal},{result.SubmissionId},{Guid.NewGuid()},true,false,true);
                """);
            var fence = ScopeFence(h);
            var ingestion = new ApprovalReceiptIngestionV2(db, fence, Authority(receiptService));
            var delivered = await ingestion.ReceiveAsync(ApprovalCanonicalV2.Bytes(second));
            Assert.Equal(202, delivered.Status);
            var pending = Assert.IsType<ApprovalReceiptPendingV2>(delivered.Body);
            Assert.Equal(("0", "1"), (pending.HighestContinuousRevision, pending.ExpectedNextRevision));

            var chainReader = new AssetApprovalFactReceiverV1(db, fence, Authority(receiptService), new(db, fence), AssetApprovalProtection);
            var route = new ApprovalDecisionDeliveryRouteV2(identity.Environment, identity.Tenant, identity.Principal,
                identity.Client, "https://simulated-issuer.invalid", "https://simulated-asset.invalid", "1", identity.EvidenceMode, AssetOwner);
            var transport = new ReceiptChainTransport(route, async (id, after, limit, cursor, ct) =>
            {
                Assert.Null(db.Database.CurrentTransaction);
                var page = await chainReader.ChainAsync(id, after, limit, cursor, ct);
                return new(200, AssetApprovalFactReceiverV1.ResponseBytes(page));
            });
            var recovery = new ApprovalReceiptRecoveryV2(db, fence, transport, AssetOwner) { PageLimit = 1 };
            Assert.Equal("RECOVERED", (await recovery.RunAsync(tenant)).State);
            Assert.Collection(transport.Queries,
                query => Assert.Equal(("0", (string?)null), query),
                query => { Assert.Equal("0", query.After); Assert.NotNull(query.Cursor); });

            var history = await db.Database.SqlQuery<Guid>($"""
                SELECT receipt_id AS "Value" FROM cp6_approval_receipt_v2.history
                WHERE (environment_id,tenant_id,stream_id)=({ScopeEnvironment},{tenant},{stream}) ORDER BY revision
                """).ToArrayAsync();
            Assert.Equal(new[] { first.ReceiptId, second.ReceiptId }, history);
            var current = await ingestion.CurrentAsync(stream);
            Assert.Equal("2", current.HighestContinuousRevision);
            Assert.False(current.PendingGap);
            Assert.Equal(second, current.Receipt);

        }

        async Task Receipt(AssetResultV1 result)
        {
            var fact = await new AssetApprovalStoreV1(db, ScopeEnvironment).CommittedDecision(result.SubmissionId!.Value, default);
            var receipt = Assert.IsType<ApprovalApplicationFoundV2>(await Receiver().ApplicationAsync(fact!.Stream)).Receipt;
            Assert.Equal(result.ReceiptId, receipt.ReceiptId);
            Assert.Equal(result.State == "STALE" ? "STALE" : "APPLIED", receipt.Application);
            var ingress = new ApprovalReceiptIngestionV2(db, ScopeFence(h), Authority(receiptService));
            Assert.Equal(200, (await ingress.ReceiveAsync(ApprovalCanonicalV2.Bytes(receipt))).Status);
        }

        async Task<FinancialSourceRefV1> AddAccount(string code, AccountType type, int side, CostCenterContentV1? machineCenter = null)
        {
            var id = Guid.NewGuid();
            var release = Guid.NewGuid();
            var decision = Guid.NewGuid();
            var masterKind = machineCenter == null ? FinanceMasterRulesV1.Gl : FinanceMasterRulesV1.Center;
            var gl = new GlAccountWorkflowStoreV1(db, masterKind);
            const string empty = "{}";
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_fin_gl_v1.roots(tenant_id,ledger_id,id,code,control_state,master_kind)
                VALUES ({tenant},{ledger},{id},{code},'ENABLED',{masterKind})
                """);
            var version = await gl.AppendVersion(ledger, id, h.User,
                machineCenter is not null ? machineCenter : new GlAccountContentV1("SIMULATED " + code, (int)type, side, null, "POSTABLE", false, null, false, null,
                    new("BASE_ONLY", []), day, null), default);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_fin_gl_v1.decisions(tenant_id,ledger_id,root_id,id,kind,reviewer,snapshot)
                VALUES ({tenant},{ledger},{id},{decision},'APPROVE',{Guid.NewGuid()},{empty});
                INSERT INTO cp6_fin_gl_v1.timelines(tenant_id,ledger_id,root_id,revision,release_id,version_id,decision_id,release_proof)
                VALUES ({tenant},{ledger},{id},1,{release},{version.Id},{decision},{empty});
                INSERT INTO cp6_fin_gl_v1.segments(tenant_id,ledger_id,root_id,revision,valid_from,version_id,release_id)
                VALUES ({tenant},{ledger},{id},1,{day},{version.Id},{release});
                UPDATE cp6_fin_gl_v1.roots SET timeline_revision=1 WHERE (tenant_id,ledger_id,id)=({tenant},{ledger},{id});
                """);
            return new("FIN-MASTER", id, version.Id.ToString("D"), version.Digest, "FIN_MASTER_VERSION");
        }
    }

}
