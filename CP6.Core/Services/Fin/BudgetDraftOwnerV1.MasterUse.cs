using System.Text.Json;
using CP6.Core.Services.Integration;
using static CP6.Core.Services.Fin.BudgetDraftRulesV1;

namespace CP6.Core.Services.Fin;

public sealed partial class BudgetDraftOwnerV1
{
    public const string CenterUsePurpose = "BUDGET_DIMENSION";
    public const string CenterJournalPrefix = "Main.Fin.Budget.CenterUse.v1/";
    public const string CenterResultContract = "Main.Fin.Budget.CenterUse.result.v1";

    private sealed record CenterUse(FinMasterUseParticipantV1 Participant, FinMasterUseSubjectV1 Subject,
        FinancialSourceRefV1 Intent, FinancialSourceRefV1 Receipt);

    private async Task<CenterUse[]> StageCenters(Frame frame, string route, Guid command, Guid version,
        IEnumerable<BudgetDraftLineV1> lines, CancellationToken ct)
    {
        var centers = lines.Where(line => line.Bucket.Center is not null)
            .OrderBy(line => line.Bucket.Center!.Id).ThenBy(line => line.Id)
            .Select(line => new FinMasterUseItemV1(line.Id.ToString("D"), line.Bucket.Center!.Id, line.Bucket.Center, CenterUsePurpose))
            .ToArray();
        if (centers.Length == 0) return [];
        var member = await masters.JoinBudgetCenters(this, frame.Ledger, frame.Subject, async (operation, token) =>
        {
            var entry = await journal.Read(CenterJournalPrefix + frame.Ledger.Id.ToString("N"), operation, token) ?? throw Hidden();
            if (entry.Actor != frame.Subject || entry.Contract != CenterResultContract) throw Hidden();
            using var document = JsonDocument.Parse(entry.Result);
            var result = document.RootElement.GetProperty("Result").Deserialize<BudgetCommandResultV1>() ?? throw Hidden();
            _ = await CommandOriginal(frame, result.Route, result.CommandId, token);
        }, ct);
        var staged = new List<CenterUse>();
        var batchNo = 0;
        foreach (var batch in centers.Chunk(64))
        {
            var useKey = $"{route}/{command:D}/{++batchNo}";
            var subject = new FinMasterUseSubjectV1(member.Scope, useKey, $"{version:D}/{useKey}", frame.Ledger.BusinessDate,
                frame.Ledger.Currency, CenterUsePurpose, batch);
            var intent = await member.StageIntentAsync(subject, ct);
            var receipt = await member.EnlistAsync(intent, subject, ct);
            if (receipt.Replayed) throw Error("BUDGET_MASTER_USE_ALREADY_COMMITTED", 409);
            staged.Add(new(member, subject, intent, receipt.ReceiptRef));
        }
        return staged.ToArray();
    }

    private async Task FinalizeCenters(Frame frame, BudgetCommandResultV1 result, CenterUse[] uses, CancellationToken ct)
    {
        if (uses.Length == 0) return;
        var version = result.VersionId ?? throw Error("BUDGET_MASTER_USE_UNPROVEN", 503);
        var operation = Guid.NewGuid();
        await journal.Store(CenterJournalPrefix + frame.Ledger.Id.ToString("N"), CenterResultContract, operation, frame.Subject,
            MainOwnerOperationJournalV1.Encode(new { result.Route, result.CommandId }),
            new { Result = result, MasterUseReceipts = uses.Select(use => use.Receipt).ToArray() }, [version],
            new { action = CenterUsePurpose, result.RootId, version, result.Revision }, ct);
        foreach (var use in uses)
            await use.Participant.FinalizeAsync(use.Intent, use.Subject, use.Receipt, operation, version, ct);
    }
}
