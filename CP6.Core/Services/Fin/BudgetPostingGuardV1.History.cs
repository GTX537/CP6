using System.Text.Json;
using System.Text.Json.Serialization;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Entity.DomainModels.Fin;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Fin;

internal static partial class BudgetPostingGuardV1
{
    private sealed record Posting(Guid PolicyId, string Applicability, Guid? Submission, byte[] Payload, string Digest);
    private sealed record PostedInput(Guid Id, VoucherSource Source, Guid PeriodId,
        [property: JsonPropertyName("reverse")] Guid? ReverseOf,
        [property: JsonPropertyName("ledger")] Guid Ledger,
        [property: JsonPropertyName("legs")] Leg[] Lines,
        string Reference, FinancePolicyGuardV1 Requirement,
        [property: JsonPropertyName("submission")] Guid? Submission, BudgetPostingSourceV1 Origin);

    private static readonly JsonSerializerOptions EvidenceJson = new()
    {
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
    };

    private static async Task<bool?> RequiredWhenPosted(CP6Context db, Guid ledger, JournalEntry journal)
    {
        var proof = await db.Database.SqlQuery<Posting>($"""
            SELECT policy_id AS "PolicyId",applicability AS "Applicability",submission_id AS "Submission",
                payload AS "Payload",digest AS "Digest"
            FROM cp6_budget_approval_v1.postings
            WHERE tenant_id={db.CurrentTenantId} AND ledger_id={ledger} AND journal_id={journal.Id}
              AND period_id={journal.PeriodId} AND reversal_of IS NOT DISTINCT FROM {journal.ReverseOfId}
              AND cp6_budget_approval_v1.is_committed(xmin)
            """).SingleOrDefaultAsync();
        if (proof is null || MainOwnerOperationJournalV1.Digest(proof.Payload) != proof.Digest) return null;
        try
        {
            var input = JsonSerializer.Deserialize<PostedInput>(proof.Payload, EvidenceJson);
            if (input is null || input.Id != journal.Id || input.Ledger != ledger ||
                input.Source != journal.Source || input.PeriodId != journal.PeriodId ||
                input.ReverseOf != journal.ReverseOfId || input.Submission != proof.Submission ||
                input.Requirement.Applicability != proof.Applicability || !input.Lines.SequenceEqual(Legs(journal)) ||
                !input.Origin.Matches(journal)) return null;
            var signed = await PolicyFor(db, ledger, journal.Source, DateOnly.FromDateTime(journal.VoucherDate), proof.PolicyId);
            if (signed is null || signed.Value.Requirement != input.Requirement ||
                signed.Value.Policy.Reference != input.Reference) return null;
            return proof.Applicability == "REQUIRED";
        }
        catch (JsonException) { return null; }
    }

    private sealed record MirrorLine(Guid Account, Guid? Center, string? ObjectType, string? ObjectId,
        decimal Debit, decimal Credit, string? Partner, string? Currency, decimal? Rate, decimal? OriginalAmount);

    private static bool Mirrors(JournalEntry source, JournalEntry mirror)
    {
        if (source.Id == mirror.Id || source.ReverseOfId != null || source.Source == VoucherSource.Reversal ||
            source.Id != mirror.ReverseOfId || mirror.Source != VoucherSource.Reversal || mirror.ReversedById != null ||
            string.IsNullOrWhiteSpace(source.No) || source.No != mirror.SourceDocNo ||
            source.Lines.Count != mirror.Lines.Count || source.Lines.Count == 0) return false;
        var expected = source.Lines.Select(line => Shape(line, true)).CountBy(line => line).ToDictionary();
        return mirror.Lines.Select(line => Shape(line, false)).CountBy(line => line)
            .All(pair => expected.GetValueOrDefault(pair.Key) == pair.Value);

        static MirrorLine Shape(JournalLine line, bool invert) =>
            new(line.AccountId, line.CostCenterId, line.CostObjectType, line.CostObjectId,
                invert ? line.Credit : line.Debit, invert ? line.Debit : line.Credit,
                line.PartnerId, line.CurrencyCd, line.FxRate, line.OrigAmount);
    }

    internal static async Task<bool> CanStartReversal(CP6Context db, JournalEntry mirror)
    {
        var ledgers = await db.Database.SqlQuery<Guid>($"""
            SELECT ledger_id AS "Value" FROM cp6_budget_approval_v1.postings
            WHERE tenant_id={db.CurrentTenantId} AND journal_id={mirror.ReverseOfId}
              AND cp6_budget_approval_v1.is_committed(xmin)
            """).ToArrayAsync();
        return ledgers is [var ledger] && await VerifiedOrigin(db, ledger, mirror, creating: true) is not null;
    }

    private static async Task<bool?> VerifiedOrigin(CP6Context db, Guid ledger, JournalEntry mirror, bool creating)
    {
        var source = await db.JournalEntries.AsNoTracking().Include(row => row.Lines)
            .SingleOrDefaultAsync(row => row.Id == mirror.ReverseOfId);
        if (source is null || !Mirrors(source, mirror)) return null;
        if (creating)
        {
            if (source.Status != JournalStatus.Posted || source.ReversedById != null ||
                source.PeriodId != mirror.PeriodId || source.VoucherDate != mirror.VoucherDate) return null;
        }
        else if (source.Status != JournalStatus.Reversed || source.ReversedById != mirror.Id) return null;
        if (await db.JournalEntries.AsNoTracking().AnyAsync(row => row.ReverseOfId == source.Id && row.Id != mirror.Id &&
                (row.Status == JournalStatus.Posted || row.Status == JournalStatus.Reversed || row.Status == JournalStatus.PendingReview)))
            return null;
        return await RequiredWhenPosted(db, ledger, source);
    }

    private static async Task<bool?> CanRelease(CP6Context db, Guid ledger, JournalEntry journal)
    {
        if (journal.ReverseOfId is null) return false;
        if (journal.Status != JournalStatus.Posted || journal.Source != VoucherSource.Reversal) return null;
        var required = await RequiredWhenPosted(db, ledger, journal);
        if (required != true) return required;
        return await VerifiedOrigin(db, ledger, journal, creating: false);
    }
}
