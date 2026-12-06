using CP6.Core.Services.Erp;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Fin;

public sealed partial class GlAccountWorkflowOwnerV1
{
    internal Task PinJournalAccountSelections(Guid ledger, CancellationToken ct) =>
        GlAccountScopeGateV1.Enter(db, ledger, false, ct);

    internal async Task<IReadOnlyList<(FinancialSourceRefV1 Ref, string Code, string Name)>> JournalAccountChoices(
        GlLedgerV1 ledger, UserPermissionContext actor, DateOnly date, CancellationToken ct)
    {
        await RequireJournalAccountRead(actor, ct);
        await PinJournalAccountSelections(ledger.Id, ct);
        var book = await store.Book(ledger.Id, ct);
        if (book is null || !book.ProfessionalAvailable) return [];
        GlAccountContentRulesV1.RequireProfessional(book, ledger.Currency, date, EndingDate(date));
        var roots = await store.Roots(ledger.Id).ToArrayAsync(ct);
        var graph = new GlAccountGraphV1(roots, await store.Graph(ledger.Id, ct));
        var current = graph.AsOf(date);
        var results = new List<(FinancialSourceRefV1 Ref, string Code, string Name)>();
        foreach (var root in roots.OrderBy(row => row.Code, StringComparer.Ordinal))
        {
            if (!current.TryGetValue(root.Id, out var piece) || piece.Content is not GlAccountContentV1 content
                || graph.Screen(root, date, "GL_MANUAL", ledger.Currency, ledger.Currency).Status != "OBSERVED_AS_OF") continue;
            results.Add((VersionReference(root.Id, piece), root.Code, content.Name));
            if (results.Count == 100) break;
        }
        return results;
    }

    internal async Task RequireJournalAccountSelection(GlLedgerV1 ledger, UserPermissionContext actor, DateOnly date,
        FinancialSourceRefV1 reference, CancellationToken ct)
    {
        await RequireJournalAccountRead(actor, ct);
        var book = await store.Book(ledger.Id, ct) ?? throw GlSourceWireV1.Hidden();
        GlAccountContentRulesV1.RequireProfessional(book, ledger.Currency, date, EndingDate(date));
        var roots = await store.Roots(ledger.Id).ToArrayAsync(ct);
        var root = roots.SingleOrDefault(item => item.Id == reference.Id) ?? throw GlSourceWireV1.Hidden();
        var graph = new GlAccountGraphV1(roots, await store.Graph(ledger.Id, ct));
        var piece = graph.Current(root.Id, date);
        if (piece is null || VersionReference(root.Id, piece) != reference
            || graph.Screen(root, date, "GL_MANUAL", ledger.Currency, ledger.Currency).Status != "OBSERVED_AS_OF")
            throw GlSourceWireV1.Error("GL_ACCOUNT_SELECTION_STALE", 412);
    }

    internal async Task<(string Code, string Name)> JournalAccountHistory(Guid ledger, UserPermissionContext actor,
        FinancialSourceRefV1 reference, CancellationToken ct)
    {
        await RequireJournalAccountRead(actor, ct);
        if (reference.Owner != "FIN-MASTER" || reference.Purpose != "FIN_MASTER_VERSION"
            || !Guid.TryParseExact(reference.Version, "D", out var id)) throw GlSourceWireV1.Hidden();
        var root = await store.Root(ledger, reference.Id, ct);
        var version = await store.Version(ledger, root.Id, id, ct);
        if (version.Digest != reference.Digest || version.Content is not GlAccountContentV1 account)
            throw GlSourceWireV1.Hidden();
        return (root.Code, account.Name);
    }

    private async Task RequireJournalAccountRead(UserPermissionContext actor, CancellationToken ct)
    {
        try
        {
            RequireAction(actor, "view");
            RequireDisclosure(actor);
            await RequireDeclared(actor, Resource, FinanceMasterRulesV1.ActionPrefix(masterKind) + "view", ct);
        }
        catch (OrderPriceCorrectionException error) when (error.Status == 403)
        {
            throw GlSourceWireV1.Hidden();
        }
    }

    private static DateOnly? EndingDate(DateOnly date) => date == DateOnly.MaxValue ? null : date.AddDays(1);
}
