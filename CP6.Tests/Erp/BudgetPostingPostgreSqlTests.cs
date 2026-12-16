using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Oa;
using CP6.Entity.DomainModels.Fin;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static async Task BindBudgetAccounts(Harness harness, BudgetApprovalFixture fixture)
    {
        await harness.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_gl_v1.legacy_gl_decisions(tenant_id,ledger_id,source_id,decision_id,row_digest)
            SELECT a."TenantId",{fixture.Ledger},a."Id",gen_random_uuid(),
                encode(sha256(convert_to(jsonb_build_object('table','Fin_GlAccount','row',to_jsonb(a),
                'sourceRevision',a.xmin::text)::text,'UTF8')),'hex')
            FROM public."Fin_GlAccount" a WHERE a."TenantId"={harness.Tenant} AND a."Code" IN ('SIM-A','SIM-B','SIM-CASH');
            INSERT INTO cp6_fin_gl_v1.legacy_gl_candidates(tenant_id,ledger_id,source_id,root_id,initial_version_id,
                row_digest,original_cipher,decision_id,operation_id)
            SELECT d.tenant_id,d.ledger_id,d.source_id,r.id,s.version_id,d.row_digest,sha256(d.source_id::text::bytea),d.decision_id,gen_random_uuid()
            FROM cp6_fin_gl_v1.legacy_gl_decisions d JOIN public."Fin_GlAccount" a ON (a."TenantId",a."Id")=(d.tenant_id,d.source_id)
            JOIN cp6_fin_gl_v1.roots r ON (r.tenant_id,r.ledger_id,r.code)=(d.tenant_id,d.ledger_id,a."Code" COLLATE "C")
            JOIN cp6_fin_gl_v1.segments s ON (s.tenant_id,s.ledger_id,s.root_id)=(r.tenant_id,r.ledger_id,r.id)
            WHERE d.tenant_id={harness.Tenant} AND d.ledger_id={fixture.Ledger};
            """);
    }

    private static Task<Guid> PublishBudgetPolicy(Harness harness, BudgetApprovalFixture fixture, string applicable,
        params string[] events) => PublishBudgetPolicyOriginal(harness, fixture, applicable, events);

    private static async Task<Guid> PublishBudgetPolicyOriginal(Harness harness, BudgetApprovalFixture fixture, string applicable,
        string[] events, Action<JsonObject>? adjustReference = null)
    {
        var id = Guid.NewGuid();
        var maker = Guid.NewGuid();
        var qualification = Guid.NewGuid();
        var scope = new FinanceScopeV1(ScopeEnvironment.ToString("D"), harness.Tenant, "SIMULATED-BUDGET-LEGAL", "SIMULATED-BUDGET-LEDGER", "REAL");
        var basis = new CostPolicyRefV1("SIMULATED", "BUDGET", "1", new('f', 64), "BUDGET_POLICY");
        var policy = new FinanceAccountingPolicyInputV1(events.Length == 0 ? ["LEGACY_GL_AP","LEGACY_GL_MANUAL","LEGACY_GL_REVERSAL"] : events,
            new(BudgetApprovalDate, null), "SIMULATED", "CN-GAAP", 2, "CNY", 2, 8, "HALF_UP", "LINE", "NO_EFFECT",
            "OA_DECISION", fixture.Original.Policy, [], [new("BUDGET", "SIMULATED", basis, applicable, basis)], basis, basis);
        var options = FinancePolicyValuesV1.Wire;
        var json = JsonSerializer.Serialize(policy, options);
        var original = JsonNode.Parse(json)!.AsObject();
        original["scope"] = JsonSerializer.SerializeToNode(scope, options);
        original["state"] = "APPROVED";
        original["mode"] = "REAL";
        original["controlRevision"] = "1";
        original["qualificationRef"] = JsonSerializer.SerializeToNode(basis, options);
        var hash = ApprovalCanonicalV2.Hash([.."FINANCE-POLICY-CONTENT-1\n"u8,
            ..ApprovalCanonicalV2.Bytes(new { id, version = "1", content = original })]);
        var reference = new CostPolicyRefV1("FinancePolicy", id.ToString("D"), "1", hash, "ACCOUNTING_POLICY");
        original["ref"] = JsonSerializer.SerializeToNode(reference, options);
        adjustReference?.Invoke(original["ref"]!.AsObject());
        var encoded = original.ToJsonString(options);
        var referenceJson = original["ref"]!.ToJsonString(options);
        await harness.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_policy_v1.versions(tenant_id,ledger_id,id,root_id,version,kind,maker,body,evidence,reason,valid_from)
            VALUES ({harness.Tenant},{fixture.Ledger},{id},{id},1,'ACCOUNTING_POLICY',{maker},CAST({json} AS jsonb),
                CAST({referenceJson} AS jsonb),'SIMULATED',{BudgetApprovalDate});
            INSERT INTO cp6_fin_policy_v1.controls VALUES ({harness.Tenant},{fixture.Ledger},{id},'PUBLISHED',3);
            INSERT INTO cp6_fin_policy_v1.approvals VALUES ({harness.Tenant},{fixture.Ledger},{id},'GL',{fixture.Reviewer},
                {qualification},'SIMULATED','SIMULATED','SIMULATED');
            INSERT INTO cp6_fin_policy_v1.originals VALUES ({harness.Tenant},{fixture.Ledger},{id},CAST({referenceJson} AS jsonb),
                {encoded},{harness.User},{qualification});
            """);
        return id;
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1113_legacy_callback_cannot_activate_after_registration_and_NA_requires_the_original_policy()
    {
        await using var harness = await Seed();
        var db = harness.Db;
        var budget = new Budget { FiscalYear = 2027, No = "BUDGET-SIM", Name = "隔离模拟旧预算" };
        db.Budgets.Add(budget);
        await db.SaveChangesAsync();
        var pending = new BudgetVersion { BudgetId = budget.Id, VersionNo = 1, Name = "模拟旧版", Status = BudgetVersionStatus.PendingApproval };
        db.BudgetVersions.Add(pending);
        await db.SaveChangesAsync();
        var fixture = await SetupBudgetApproval(harness);
        var service = new BudgetService(db, new FinSequenceService(db), null!);
        using var services = new ServiceCollection().AddSingleton<IBudgetService>(service).BuildServiceProvider();
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            await new BudgetApprovalCallback(services).OnApprovedAsync(new()
            {
                BizType = "A5_Budget", BizId = pending.Id.ToString("D").ToUpperInvariant(), InstanceId = Guid.NewGuid(),
                DecidedById = fixture.Reviewer,
            });
            await db.SaveChangesAsync();
            await transaction.CommitAsync();
        }
        var retained = await db.BudgetVersions.AsNoTracking().SingleAsync(row => row.Id == pending.Id);
        Assert.False(retained.IsActive);
        Assert.Equal(BudgetVersionStatus.PendingApproval, retained.Status);
        await BindBudgetAccounts(harness, fixture);
        var policy = await PublishBudgetPolicy(harness, fixture, "NOT_APPLICABLE");
        var accounts = await db.GlAccounts.Where(row => row.Code == "SIM-A" || row.Code == "SIM-CASH")
            .ToDictionaryAsync(row => row.Code, row => row.Id);
        var writer = new JournalEntryService(db, new FiscalPeriodService(db, 1), new FinSequenceService(db));
        var entry = new JournalEntry
        {
            Source = VoucherSource.Manual, VoucherDate = BudgetApprovalDate.ToDateTime(TimeOnly.MinValue),
            Lines = [new() { AccountId = accounts["SIM-A"], Debit = 60 }, new() { AccountId = accounts["SIM-CASH"], Credit = 60 }],
        };
        var id = await writer.CreateDraftAsync(entry, "模拟制单人", harness.User);
        Assert.True((await writer.SubmitForReviewAsync(id)).Ok);
        Assert.True((await writer.PostAsync(id, "模拟复核人", fixture.Reviewer)).Ok);
        Assert.Equal(policy, await db.Database.SqlQuery<Guid>($"""
            SELECT policy_id AS "Value" FROM cp6_budget_approval_v1.postings
            WHERE tenant_id={harness.Tenant} AND journal_id={id} AND applicability='NOT_APPLICABLE'
            """).SingleAsync());
    }

    private static async Task AddBudgetInvoiceOriginal(CP6Context db, JournalEntry entry, Guid cash)
    {
        var credit = entry.Lines.Single(line => line.AccountId == cash).Debit > 0;
        var kind = credit ? "AP.CreditMemo" : "AP.InvoicePosted";
        if (!await db.PostingRules.AnyAsync(row => row.EventType == kind))
            db.PostingRules.Add(new PostingRule
            {
                EventType = kind, VoucherSource = VoucherSource.AP, Name = "隔离模拟 AP 来源规则",
                Lines = [
                    new() { LineNo = 1, Source = RuleLineSource.DocumentLines, LineAccountField = "ExpenseAccountId",
                        Side = credit ? PostingSide.Credit : PostingSide.Debit, LineAmountField = "Amount" },
                    new() { LineNo = 2, Source = RuleLineSource.FixedRole, AccountRole = "SIM-CASH", AmountField = "GrossAmount",
                        Side = credit ? PostingSide.Debit : PostingSide.Credit, FallbackAccountId = cash },
                ],
            });
        var total = entry.Lines.Sum(line => line.Debit);
        var invoice = new ApInvoice
        {
            No = Guid.NewGuid().ToString("N")[..24], InvoiceDate = entry.VoucherDate, DueDate = entry.VoucherDate,
            SupplierId = "SIMULATED", IsCreditMemo = credit, NetAmount = total, GrossAmount = total,
            Lines = entry.Lines.Where(line => line.AccountId != cash).Select((line, index) => new ApInvoiceLine
                { LineNo = index + 1, ExpenseAccountId = line.AccountId, Amount = line.Debit + line.Credit }).ToList(),
        };
        db.ApInvoices.Add(invoice);
        await db.SaveChangesAsync();
        entry.SourceDocNo = invoice.No;
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1113_second_bucket_or_split_debit_exceeds_limit_and_neither_evidence_nor_voucher_survives()
    {
        await using var harness = await Seed();
        var fixture = await SetupBudgetApproval(harness, secondExpense: true);
        await BindBudgetAccounts(harness, fixture);
        await PublishBudgetPolicy(harness, fixture, "REQUIRED");
        var decision = await BudgetVote(harness, fixture, "approve");
        await DeliverBudgetDecision(harness, fixture);
        await ApplyBudget(harness, fixture, new(Guid.NewGuid(), fixture.Original.SubmissionId, decision.Value.DecisionId,
            fixture.Pending.Rv!, null, "多桶测试激活"));
        var db = harness.Db;
        var accounts = await db.GlAccounts.Where(row => row.Code == "SIM-A" || row.Code == "SIM-B" || row.Code == "SIM-CASH")
            .ToDictionaryAsync(row => row.Code, row => row.Id);
        var writer = new JournalEntryService(db, new FiscalPeriodService(db, 1), new FinSequenceService(db));
        foreach (var second in new[] { "SIM-A", "SIM-B" })
        {
            var entry = new JournalEntry
            {
                Id = Guid.NewGuid(), Source = VoucherSource.AP, No = "MULTI-" + second,
                VoucherDate = BudgetApprovalDate.ToDateTime(TimeOnly.MinValue),
                Lines = [new() { AccountId = accounts["SIM-A"], Debit = 60 },
                    new() { AccountId = accounts[second], Debit = 60 },
                    new() { AccountId = accounts["SIM-B"], Debit = 60 },
                    new() { AccountId = accounts["SIM-CASH"], Credit = 180 }],
            };
            await AddBudgetInvoiceOriginal(db, entry, accounts["SIM-CASH"]);
            var result = await writer.AutoPostAsync(entry);
            Assert.Equal("E-A5-BUDGET-EXCEEDED", result.Code);
            Assert.False(await db.JournalEntries.AnyAsync(row => row.Id == entry.Id));
            Assert.False(await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_budget_approval_v1.postings
                    WHERE tenant_id={harness.Tenant} AND journal_id={entry.Id}) AS "Value"
                """).SingleAsync());
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1113_two_automatic_sixties_compete_for_one_hundred_and_only_a_real_mirror_releases_it()
    {
        await using var harness = await Seed();
        var fixture = await SetupBudgetApproval(harness);
        await BindBudgetAccounts(harness, fixture);
        var accounts = await harness.Db.GlAccounts.Where(row => row.Code == "SIM-A" || row.Code == "SIM-CASH")
            .ToDictionaryAsync(row => row.Code, row => row.Id);
        var entry = Entry();
        await AddBudgetInvoiceOriginal(harness.Db, entry, accounts["SIM-CASH"]);
        Assert.Equal("BUDGET_ACCOUNTING_POLICY_UNPROVEN", (await Service(harness.Db).AutoPostAsync(entry)).Code);
        await PublishBudgetPolicy(harness, fixture, "REQUIRED");
        var withoutActive = Entry();
        await AddBudgetInvoiceOriginal(harness.Db, withoutActive, accounts["SIM-CASH"]);
        Assert.Equal("BUDGET_ACTIVE_UNPROVEN", (await Service(harness.Db).AutoPostAsync(withoutActive)).Code);
        var decision = await BudgetVote(harness, fixture, "approve");
        await DeliverBudgetDecision(harness, fixture);
        await ApplyBudget(harness, fixture, new(Guid.NewGuid(), fixture.Original.SubmissionId, decision.Value.DecisionId,
            fixture.Pending.Rv!, null, "独立激活预算"));
        var results = await Task.WhenAll(Post(), Post());
        var winner = Assert.Single(results, item => item.Result.Ok);
        Assert.Equal("E-A5-BUDGET-EXCEEDED", Assert.Single(results, item => !item.Result.Ok).Result.Code);
        var fake = Entry();
        fake.Lines[0].Debit = 0;
        fake.Lines[0].Credit = 60;
        fake.Lines[1].Debit = 60;
        fake.Lines[1].Credit = 0;
        await AddBudgetInvoiceOriginal(harness.Db, fake, accounts["SIM-CASH"]);
        Assert.Equal("BUDGET_MIRROR_UNPROVEN", (await Service(harness.Db).AutoPostAsync(fake)).Code);
        Assert.True((await Service(harness.Db).ReverseAsync(winner.Id, "SIMULATED", "模拟红冲", true)).Ok);
        Assert.True((await Post()).Result.Ok);

        async Task<(Guid Id, FinResult Result)> Post()
        {
            await using var db = server.Context(new TenantContext { CurrentTenantId = harness.Tenant });
            var journal = Entry();
            await AddBudgetInvoiceOriginal(db, journal, accounts["SIM-CASH"]);
            var result = await Service(db).AutoPostAsync(journal);
            return (journal.Id, result);
        }

        static JournalEntryService Service(CP6Context db) => new(db, new FiscalPeriodService(db, 1), new FinSequenceService(db));

        JournalEntry Entry() => new()
        {
            Id = Guid.NewGuid(), No = Guid.NewGuid().ToString("N")[..24], Source = VoucherSource.AP,
            VoucherDate = BudgetApprovalDate.ToDateTime(TimeOnly.MinValue),
            Lines = [new() { AccountId = accounts["SIM-A"], Debit = 60 }, new() { AccountId = accounts["SIM-CASH"], Credit = 60 }],
        };
    }
}
