using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Fin;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Fin.GlAccountWorkflowStoreV1;
using Ledger = CP6.Core.Services.Fin.ManufacturingFinanceScopeV1.LedgerRow;

namespace CP6.Core.Services.Fin;

public sealed partial class GlAccountWorkflowOwnerV1
{
    internal async Task<(AssetMasterV1[] Accounts, AssetMasterV1? Center, FinancialSourceRefV1? Machine)> AssetMasters(
        Ledger ledger, UserPermissionContext actor, AssetClassInputV1 category, AssetCardDraftV1? card, DateOnly date,
        CancellationToken ct)
    {
        await GlAccountScopeGateV1.Enter(db, ledger.Id, false, ct);
        var book = await store.Book(ledger.Id, ct) ?? throw Error("LEDGER_CONTEXT_UNPROVEN", 404);
        GlAccountContentRulesV1.RequireProfessional(book, ledger.Currency, date, date.AddDays(1));
        var frame = new Frame(actor, ledger, book);
        await RequireJournalAccountRead(actor, ct);
        var graph = await Graph(frame, ct);
        var current = graph.AsOf(date);
        var ids = new[] { category.AssetAccount, category.AccumulatedAccount,
            card?.ExpenseAccountId ?? category.ExpenseAccount };
        if (ids.Distinct().Count() != 3) throw Error("ACCOUNT_PURPOSE_INVALID", 422);
        var accounts = new List<AssetMasterV1>();
        for (var n = 0; n < ids.Length; n++)
        {
            var id = ids[n];
            var root = await store.Root(ledger.Id, id, ct);
            if (!current.TryGetValue(id, out var part) || part.Content is not GlAccountContentV1 account
                || account.Type != (int)(n == 2 ? AccountType.Expense : AccountType.Asset)
                || account.NormalSide != (int)(n == 1 ? AccountSide.Credit : AccountSide.Debit)
                || current.Values.Any(p => p.Content is GlAccountContentV1 child && child.ParentRootId == id)
                || graph.Screen(root, date, "GL_AUTO", ledger.Currency, ledger.Currency).Status != "OBSERVED_AS_OF")
                throw Error("ACCOUNT_PURPOSE_INVALID", 422);
            accounts.Add(await Pin(this, graph, part));
        }

        if (card is null || card.MachineId == null && card.CostCenterId == null) return (accounts.ToArray(), null, null);
        var centers = ForProfessional("center");
        await centers.RequireJournalAccountRead(actor, ct);
        var centerGraph = await centers.Graph(frame, ct);
        var pieces = centerGraph.AsOf(date);
        var selected = card.CostCenterId is Guid supplied ? pieces.GetValueOrDefault(supplied) : null;
        var machine = card.MachineId ?? (selected?.Content as CostCenterContentV1 is { CenterType: "MACHINE" } explicitCenter
            ? explicitCenter.Source?.Id : null);
        if (machine is Guid machineId)
        {
            var matches = pieces.Values.Where(p => p.Content is CostCenterContentV1
                { CenterType: "MACHINE", Source: { Owner: ResourceSourceStoreV1.Owner } source } && source.Id == machineId).ToArray();
            if (matches.Length != 1 || card.CostCenterId.HasValue && selected?.Root != matches[0].Root)
                throw Error(matches.Length > 1 ? "MACHINE_INTERVAL_CONFLICT" : "CENTER_SOURCE_UNPROVEN", 422);
            selected = matches[0];
        }
        if (selected?.Content is not CostCenterContentV1 center) throw Error("CENTER_SOURCE_UNPROVEN", 422);
        foreach (var part in centerGraph.Ancestors(selected, date))
            await centers.RequireProfessionalSource(frame, part.Content, date, date.AddDays(1), ct);
        var chosen = await Pin(centers, centerGraph, selected);
        foreach (var check in frame.FinalChecks) await check(ct);
        return (accounts.ToArray(), chosen, machine.HasValue ? center.Source : null);

        async Task<AssetMasterV1> Pin(GlAccountWorkflowOwnerV1 professional, GlAccountGraphV1 tree, GlAccountGraphV1.Piece part)
        {
            var root = await professional.store.Root(ledger.Id, part.Root, ct);
            var chain = new List<object>();
            foreach (var parent in tree.Ancestors(part, date))
            {
                var row = await professional.store.Root(ledger.Id, parent.Root, ct);
                if (row.ControlState != "ENABLED" || row.TimelineRevision == null) throw Error("PARENT_UNAVAILABLE", 422);
                chain.Add(new { parent.Root, parent.Segment, parent.Digest, row.ControlRevision, row.TimelineRevision });
            }
            return new(VersionReference(root.Id, part), root.ControlRevision, root.TimelineRevision!.Value, part.Segment.ReleaseId,
                MainOwnerOperationJournalV1.Digest(MainOwnerOperationJournalV1.Encode(new { book.PolicyRevision, chain })));
        }
    }

    internal async Task<FinMasterUseParticipantV1> AssetParticipant(AssetControlOwnerV1 owner, Guid context, Guid ledger,
        string purpose, Func<CancellationToken, Task<Guid>> current, Func<Guid, CancellationToken, Task> read, CancellationToken ct)
    {
        var registration = await Registration(ledger, owner.GetType(), purpose, ct);
        if (registration is not { Enabled: true, ConsumerOwner: AssetControlOwnerV1.Consumer,
            JournalPrefix: AssetControlOwnerV1.UsePrefix, ResultContract: AssetControlOwnerV1.UseContract })
            throw Error("CONSUMER_REGISTRATION_UNPROVEN", 422);
        return await JoinConsumerAsync(owner, purpose, context, current, read, ct);
    }
}
