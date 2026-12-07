using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Fin;
using Microsoft.EntityFrameworkCore;
using Ledger = CP6.Core.Services.Fin.ManufacturingFinanceScopeV1.LedgerRow;

namespace CP6.Core.Services.Fin;

public sealed partial class GlAccountWorkflowOwnerV1
{
    internal async Task<Guid> BudgetPolicyAnchor(GlLedgerV1 ledger, CancellationToken ct)
    {
        await PinJournalAccountSelections(ledger.Id, ct);
        var book = await store.Book(ledger.Id, ct) ?? throw BudgetDraftRulesV1.Error("BUDGET_POLICY_UNPROVEN");
        GlAccountContentRulesV1.RequireProfessional(book, ledger.Currency, ledger.BusinessDate, EndingDate(ledger.BusinessDate));
        return book.PolicyRevision;
    }

    internal async Task<FinMasterUseParticipantV1> JoinBudgetCenters(BudgetDraftOwnerV1 consumer, GlLedgerV1 ledger,
        Guid actor, Func<Guid, CancellationToken, Task> originalRead, CancellationToken ct)
    {
        const string purpose = BudgetDraftOwnerV1.CenterUsePurpose;
        var registration = await Registration(ledger.Id, consumer.GetType(), purpose, ct);
        if (registration is not { Enabled: true, JournalPrefix: BudgetDraftOwnerV1.CenterJournalPrefix,
                ResultContract: BudgetDraftOwnerV1.CenterResultContract })
            throw BudgetDraftRulesV1.Error("CONSUMER_REGISTRATION_UNPROVEN");
        var context = await scope.IssueContextAsync(ledger.Id, actor, ct);
        return await JoinConsumerAsync(consumer, purpose, context, _ => Task.FromResult(actor), originalRead, ct);
    }

    internal async Task<BudgetMasterChoicesV1> BudgetChoices(GlLedgerV1 ledger, UserPermissionContext actor,
        DateOnly date, CancellationToken ct)
    {
        await PinJournalAccountSelections(ledger.Id, ct);
        var accounts = await ChoicesFor(ledger, actor, date, ct);
        BudgetMasterChoiceV1[] centers;
        try { centers = await ForProfessional("center").ChoicesFor(ledger, actor, date, ct); }
        catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404) { centers = []; }
        var book = await store.Book(ledger.Id, ct);
        var heads = MainOwnerOperationJournalV1.Digest(MainOwnerOperationJournalV1.Encode(new
        {
            PolicyRevision = book?.PolicyRevision, ScopeRevision = book?.ScopeRevision, date,
        }));
        return new(accounts, centers, heads);
    }

    private async Task<BudgetMasterChoiceV1[]> ChoicesFor(GlLedgerV1 ledger, UserPermissionContext actor,
        DateOnly date, CancellationToken ct)
    {
        if (date == DateOnly.MaxValue) throw BudgetDraftRulesV1.Error("BUDGET_BUSINESS_DATE_INVALID");
        await RequireJournalAccountRead(actor, ct);
        var book = await store.Book(ledger.Id, ct);
        if (book is null || !book.ProfessionalAvailable) return [];
        GlAccountContentRulesV1.RequireProfessional(book, ledger.Currency, date, date.AddDays(1));
        var roots = await store.Roots(ledger.Id).ToArrayAsync(ct);
        var graph = new GlAccountGraphV1(roots, await store.Graph(ledger.Id, ct));
        var parts = graph.AsOf(date);
        var frame = new Frame(actor, new Ledger
        {
            Id = ledger.Id, EnvironmentId = ledger.EnvironmentId, LegalEntityKey = ledger.LegalEntityKey,
            LedgerKey = ledger.LedgerKey, Currency = ledger.Currency, BusinessDate = ledger.BusinessDate,
        }, book);
        var choices = new List<BudgetMasterChoiceV1>();
        foreach (var root in roots.OrderBy(x => x.Code, StringComparer.Ordinal))
        {
            if (root.ControlState != "ENABLED" || !parts.TryGetValue(root.Id, out var part)) continue;
            if (part.Content is GlAccountContentV1 account)
            {
                if (account.Type is not ((int)AccountType.Expense or (int)AccountType.Revenue) ||
                    graph.Screen(root, date, "BUDGET", ledger.Currency, ledger.Currency).Status != "OBSERVED_AS_OF") continue;
            }
            else if (part.Content is CostCenterContentV1)
            {
                try
                {
                    foreach (var ancestor in graph.Ancestors(part, date))
                        await RequireProfessionalSource(frame, ancestor.Content, date, date.AddDays(1), ct);
                }
                catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404 or 422)
                {
                    continue;
                }
            }
            else continue;
            choices.Add(new(root.Code, part.Content.Name, VersionReference(root.Id, part)));
        }
        foreach (var check in frame.FinalChecks) await check(ct);
        return choices.ToArray();
    }

    internal async Task RequireBudgetMasterHistory(GlLedgerV1 ledger, UserPermissionContext actor,
        BudgetBucketV1 bucket, CancellationToken ct)
    {
        await PinJournalAccountSelections(ledger.Id, ct);
        await JournalAccountHistory(ledger.Id, actor, bucket.Account, ct);
        if (bucket.Center is not { } reference) return;

        var center = ForProfessional("center");
        await center.RequireJournalAccountRead(actor, ct);
        if (reference is not { Owner: "FIN-MASTER", Purpose: "FIN_MASTER_VERSION" } ||
            !Guid.TryParseExact(reference.Version, "D", out var versionId)) throw BudgetDraftRulesV1.Hidden();
        var version = await center.store.Version(ledger.Id, reference.Id, versionId, ct);
        var book = await center.store.Book(ledger.Id, ct) ?? throw BudgetDraftRulesV1.Hidden();
        if (version.Digest != reference.Digest || version.Content is not CostCenterContentV1)
            throw BudgetDraftRulesV1.Hidden();
        var frame = new Frame(actor, new Ledger
        {
            Id = ledger.Id, EnvironmentId = ledger.EnvironmentId, LegalEntityKey = ledger.LegalEntityKey,
            LedgerKey = ledger.LedgerKey, Currency = ledger.Currency, BusinessDate = ledger.BusinessDate,
        }, book);
        await center.RequireSourceDisclosure(frame, version.Content, ct);
        foreach (var check in frame.FinalChecks) await check(ct);
    }
}
