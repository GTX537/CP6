using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Entity.DomainModels.Fin;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Fin;

internal static partial class BudgetPostingGuardV1
{
    internal sealed record SubcontractPosting(Guid Journal, Guid Ledger, Guid PolicyId, Guid? Submission,
        BudgetPostingSourceV1 Origin, string Digest)
    {
        internal async Task<bool> VerifySaved(CP6Context db, JournalEntry journal)
        {
            if (journal.Id != Journal || journal.Source != VoucherSource.Cost || Origin.RuleId is null ||
                !Origin.Matches(journal)) return false;
            var saved = await db.Database.SqlQuery<Posting>($"""
                SELECT policy_id AS "PolicyId", applicability AS "Applicability", submission_id AS "Submission",
                    payload AS "Payload", digest AS "Digest"
                FROM cp6_budget_approval_v1.postings
                WHERE tenant_id={db.CurrentTenantId} AND ledger_id={Ledger} AND journal_id={Journal}
                  AND period_id={journal.PeriodId} AND reversal_of IS NULL
                  AND NOT cp6_budget_approval_v1.is_committed(xmin)
                """).SingleOrDefaultAsync();
            if (saved is null || saved.PolicyId != PolicyId || saved.Submission != Submission ||
                saved.Digest != Digest || MainOwnerOperationJournalV1.Digest(saved.Payload) != Digest) return false;

            var period = await FiscalPeriodWriteGateV1.ForIdAsync(db, journal.PeriodId);
            if (period is null || !FiscalPeriodWriteGateV1.Check(period, journal.VoucherDate,
                    FiscalPeriodWriteGateV1.Purpose.LegacySubcontractCostDate).Ok) return false;
            var accounts = journal.Lines.Select(row => row.AccountId).Distinct().ToArray();
            var mappings = await Bind(db, accounts, Origin.Date);
            if (mappings.Length != accounts.Length || mappings.Any(row => row.Ledger != Ledger) ||
                await PolicyFor(db, Ledger, journal.Source, Origin.Date) is not { } policy ||
                policy.Policy.Id != PolicyId || policy.Requirement.Applicability != saved.Applicability) return false;
            using var payload = JsonDocument.Parse(saved.Payload);
            var original = payload.RootElement;
            if (!mappings.SequenceEqual(original.GetProperty("mappings").Deserialize<Binding[]>(EvidenceJson)!) ||
                policy.Requirement != original.GetProperty("Requirement").Deserialize<FinancePolicyGuardV1>(EvidenceJson) ||
                policy.Policy.Reference != original.GetProperty("Reference").GetString()) return false;
            var charges = original.GetProperty("matches").Deserialize<Match[]>(EvidenceJson)!;
            if (!Submission.HasValue) return saved.Applicability == "NOT_APPLICABLE" && charges.Length == 0;
            var roots = await new BudgetDraftStoreV1(db, Ledger).Roots(default);
            if (roots.Where(root => root.FiscalYear == period.FiscalYear).ToArray() is not [var active] ||
                await new BudgetApprovalStoreV1(db, Guid.Empty).Active(Ledger, active.Id, default) != Submission)
                return false;
            var revision = await db.Database.SqlQuery<string>($"""
                SELECT r.body::text AS "Value" FROM cp6_budget_approval_v1.submissions s
                JOIN cp6_fin_budget_v1.revisions r USING(tenant_id,ledger_id,version_id,revision)
                JOIN cp6_budget_approval_v1.activations a ON (a.tenant_id,a.environment_id,a.submission_id)=(s.tenant_id,s.environment_id,s.id)
                WHERE s.tenant_id={db.CurrentTenantId} AND s.ledger_id={Ledger} AND s.root_id={active.Id} AND s.id={Submission}
                  AND cp6_budget_approval_v1.is_committed(a.xmin)
                """).SingleOrDefaultAsync();
            if (revision is null || JsonSerializer.Deserialize<BudgetVersionBodyV1>(revision) is not { } body ||
                body.Calendar.CalendarId != active.CalendarId || !body.Calendar.Periods.Contains(new BudgetCalendarPeriodV1(
                    period.Id, period.PeriodNo, DateOnly.FromDateTime(period.PeriodStart), DateOnly.FromDateTime(period.PeriodEnd))))
                return false;
            var recalculated = new List<Match>();
            var check = await Evaluate(db, journal, period, body, mappings, recalculated, this);
            return check.Ok && charges.SequenceEqual(recalculated);
        }
    }
}
