using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Oa;
using CP6.Entity.DomainModels.Fin;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Fin.BudgetDraftRulesV1;

namespace CP6.Core.Services.Fin;

internal static partial class BudgetPostingGuardV1
{
    private sealed record Binding(Guid Account, Guid Ledger, Guid Root, Guid Version, string Digest, int Type);
    private sealed record Policy(Guid Id, Guid Root, long Version, string Body, string Original, string Reference);
    private sealed record Match(Guid Id, Guid PeriodId, string Mode, string Basis, string Limit, string Used, string Incoming, bool Exceeded);
    private sealed record Leg(Guid Account, Guid? Center, string? ObjectType, string? ObjectId, decimal Debit, decimal Credit);
    private static Leg[] Legs(JournalEntry entry) => entry.Lines.OrderBy(line => line.LineNo)
        .Select(line => new Leg(line.AccountId, line.CostCenterId, line.CostObjectType, line.CostObjectId, line.Debit, line.Credit)).ToArray();

    private static async Task<Binding[]> Bind(CP6Context db, Guid[] ids, DateOnly date)
    {
        return await db.Database.SqlQuery<Binding>($"""
            SELECT a."Id" AS "Account",d.ledger_id AS "Ledger",c.root_id AS "Root",
                s.version_id AS "Version",v.digest AS "Digest",a."Type"::integer AS "Type"
            FROM public."Fin_GlAccount" a JOIN cp6_fin_gl_v1.legacy_gl_decisions d
              ON d.tenant_id=a."TenantId" AND d.source_id=a."Id"
             AND d.row_digest=encode(sha256(convert_to(jsonb_build_object('table','Fin_GlAccount','row',to_jsonb(a),
                 'sourceRevision',a.xmin::text)::text,'UTF8')),'hex')
            JOIN cp6_fin_gl_v1.legacy_gl_candidates c
              ON (c.tenant_id,c.ledger_id,c.source_id,c.decision_id,c.row_digest)=(d.tenant_id,d.ledger_id,d.source_id,d.decision_id,d.row_digest)
            JOIN cp6_fin_gl_v1.roots r ON (r.tenant_id,r.ledger_id,r.id)=(c.tenant_id,c.ledger_id,c.root_id)
            JOIN cp6_fin_gl_v1.segments s ON (s.tenant_id,s.ledger_id,s.root_id,s.revision)=(r.tenant_id,r.ledger_id,r.id,r.timeline_revision)
            JOIN cp6_fin_gl_v1.versions v ON (v.tenant_id,v.ledger_id,v.root_id,v.id)=(s.tenant_id,s.ledger_id,s.root_id,s.version_id)
            WHERE a."TenantId"={db.CurrentTenantId} AND a."Id"=ANY({ids}) AND r.control_state='ENABLED'
              AND s.valid_from<={date} AND (s.to_exclusive IS NULL OR {date}<s.to_exclusive)
            ORDER BY a."Id" FOR SHARE OF a,d,r
            """).ToArrayAsync();
    }

    private static async Task<(Policy Policy, FinancePolicyGuardV1 Requirement)?> PolicyFor(
        CP6Context db, Guid ledger, VoucherSource source, DateOnly date, Guid? historicalId = null)
    {
        var eventType = "LEGACY_GL_" + source.ToString().ToUpperInvariant();
        var rows = await db.Database.SqlQuery<Policy>($"""
            SELECT v.id AS "Id",v.root_id AS "Root",v.version AS "Version",v.body::text AS "Body",
                o.original AS "Original",o.reference::text AS "Reference"
            FROM cp6_fin_policy_v1.versions v JOIN cp6_fin_policy_v1.controls c USING(tenant_id,ledger_id,id)
            JOIN cp6_fin_policy_v1.originals o USING(tenant_id,ledger_id,id)
            JOIN cp6_fin_mfg_v1.ledgers l ON (l.tenant_id,l.id)=(v.tenant_id,v.ledger_id)
            WHERE v.tenant_id={db.CurrentTenantId} AND v.ledger_id={ledger} AND v.kind='ACCOUNTING_POLICY'
              AND (({historicalId.HasValue} AND v.id={historicalId}) OR (NOT {historicalId.HasValue} AND c.state='PUBLISHED'))
              AND v.valid_from<={date} AND (v.to_exclusive IS NULL OR v.to_exclusive>{date})
              AND v.body->'eventTypes' ? {eventType} AND l.enabled AND l.mode='REAL'
              AND v.body->>'baseCurrency'=l.currency
              AND o.original::jsonb->'scope'->>'tenantId'=v.tenant_id::text
              AND o.original::jsonb->'scope'->>'environmentId'=l.environment_id
              AND o.original::jsonb->'scope'->>'legalEntityKey'=l.legal_entity_key
              AND o.original::jsonb->'scope'->>'ledgerKey'=l.ledger_key
              AND cp6_budget_approval_v1.is_committed(o.xmin)
              AND EXISTS (SELECT FROM cp6_fin_policy_v1.approvals a
                WHERE (a.tenant_id,a.ledger_id,a.id,a.role)=(v.tenant_id,v.ledger_id,v.id,'GL') AND a.actor<>v.maker)
            FOR SHARE OF l,c
            """).ToArrayAsync();
        if (rows is not [var row]) return null;
        var body = JsonNode.Parse(row.Original)!.AsObject();
        var reference = JsonSerializer.Deserialize<CostPolicyRefV1>(row.Reference, FinancePolicyValuesV1.Wire);
        if (body["ref"]?.Deserialize<CostPolicyRefV1>(FinancePolicyValuesV1.Wire) != reference || !body.Remove("ref") ||
            body["state"]?.GetValue<string>() != "APPROVED" || body["mode"]?.GetValue<string>() != "REAL") return null;
        var version = row.Version.ToString(CultureInfo.InvariantCulture);
        var digest = ApprovalCanonicalV2.Hash([.."FINANCE-POLICY-CONTENT-1\n"u8,
            ..ApprovalCanonicalV2.Bytes(new { id = row.Root, version, content = body })]);
        if (reference != new CostPolicyRefV1("FinancePolicy", row.Root.ToString("D"), version, digest, "ACCOUNTING_POLICY")) return null;
        var values = JsonNode.Parse(row.Body)!.AsObject();
        if (values.Any(pair => !JsonNode.DeepEquals(pair.Value, body[pair.Key]))) return null;
        var guards = values["guardRequirements"]?.Deserialize<FinancePolicyGuardV1[]>(FinancePolicyValuesV1.Wire);
        if (guards?.Where(guard => guard.Kind == "BUDGET").ToArray() is not [var requirement] ||
            requirement.Applicability is not ("REQUIRED" or "NOT_APPLICABLE") ||
            !Exact(requirement.PolicyRef) || !Exact(requirement.BasisRef)) return null;
        return (row, requirement);

        static bool Exact(CostPolicyRefV1? value) => value is not null && FinancePolicyValuesV1.Key(value.Id) &&
            FinancePolicyValuesV1.Key(value.Owner) && FinancePolicyValuesV1.Key(value.Version) &&
            FinancePolicyValuesV1.Key(value.Purpose) && FinancePolicyValuesV1.Hash(value.Digest);
    }

    internal static async Task<FinResult> Check(CP6Context db, JournalEntry entry, bool manual,
        FinBizEvent? generated = null, PostingRule? rule = null,
        PeriodCloseService.AdmittedJournalEffect? admitted = null, bool creatingMirror = false,
        JournalEntryService? writer = null)
    {
        if (!await BudgetApprovalGateV1.Registered(db, default))
            return manual ? await BudgetGuard.CheckPostingAsync(db, entry) : FinResult.Pass();
        if (db.Database.CurrentTransaction is null || entry.TenantId != Guid.Empty && entry.TenantId != db.CurrentTenantId)
            return FinResult.Fail("BUDGET_NATIVE_TRANSACTION_REQUIRED");
        if (entry.Lines.Any(line => line.TenantId != Guid.Empty && line.TenantId != db.CurrentTenantId ||
            decimal.Round(line.Debit, 2) != line.Debit || decimal.Round(line.Credit, 2) != line.Credit))
            return FinResult.Fail("BUDGET_LEGACY_SCOPE_UNPROVEN");
        var period = await FiscalPeriodWriteGateV1.ForIdAsync(db, entry.PeriodId);
        if (period is null) return FinResult.Fail("BUDGET_CALENDAR_UNPROVEN");
        var date = DateOnly.FromDateTime(entry.VoucherDate);
        var ids = entry.Lines.Select(line => line.AccountId).Distinct().ToArray();
        var mappings = await Bind(db, ids, date);
        if (mappings.Length != ids.Length || mappings.Select(row => row.Account).Distinct().Count() != ids.Length ||
            mappings.Select(row => row.Ledger).Distinct().ToArray() is not [var ledger])
            return FinResult.Fail("BUDGET_LEGACY_SCOPE_UNPROVEN");
        var reverse = entry.ReverseOfId;
        if (entry.ReversedById != null || reverse.HasValue != (entry.Source == VoucherSource.Reversal)
            || reverse.HasValue && !manual && !creatingMirror)
            return FinResult.Fail("BUDGET_MIRROR_UNPROVEN");
        if (manual && entry.AutoPosted) return FinResult.Fail("BUDGET_SOURCE_UNPROVEN");
        var origin = reverse.HasValue ? BudgetPostingSourceV1.Mirror(entry)
            : manual ? BudgetPostingSourceV1.Manual(entry)
            : await BudgetPostingSourceV1.Automatic(db, entry, period, generated, rule, admitted, writer);
        if (origin is null || !origin.Matches(entry)) return FinResult.Fail("BUDGET_SOURCE_UNPROVEN");
        await FinancePolicyOwnerV1.LockBudgetPolicy(db, default);
        if (await PolicyFor(db, ledger, origin.Source, date) is not { } policy)
            return FinResult.Fail("BUDGET_ACCOUNTING_POLICY_UNPROVEN");
        Guid? submission = null;
        List<Match> matches = [];
        if (policy.Requirement.Applicability == "REQUIRED")
        {
            var store = new BudgetDraftStoreV1(db, ledger);
            if ((await store.Roots(default)).Where(root => root.FiscalYear == period.FiscalYear).ToArray() is not [var root])
                return FinResult.Fail("BUDGET_ACTIVE_UNPROVEN");
            await BudgetApprovalGateV1.Lock(db, ledger, root.Id, default);
            var approval = new BudgetApprovalStoreV1(db, Guid.Empty);
            submission = await approval.Active(ledger, root.Id, default);
            if (submission is null) return FinResult.Fail("BUDGET_ACTIVE_UNPROVEN");
            var active = await db.Database.SqlQuery<string>($"""
                SELECT r.body::text AS "Value" FROM cp6_budget_approval_v1.submissions s
                JOIN cp6_fin_budget_v1.revisions r USING(tenant_id,ledger_id,version_id,revision)
                JOIN cp6_budget_approval_v1.activations a ON (a.tenant_id,a.environment_id,a.submission_id)=(s.tenant_id,s.environment_id,s.id)
                WHERE s.tenant_id={db.CurrentTenantId} AND s.ledger_id={ledger} AND s.root_id={root.Id} AND s.id={submission}
                  AND cp6_budget_approval_v1.is_committed(a.xmin)
                """).SingleOrDefaultAsync();
            if (active is null) return FinResult.Fail("BUDGET_ACTIVE_UNPROVEN");
            var body = JsonSerializer.Deserialize<BudgetVersionBodyV1>(active)!;
            if (body.Calendar.CalendarId != root.CalendarId || !body.Calendar.Periods.Contains(new BudgetCalendarPeriodV1(
                period.Id, period.PeriodNo, DateOnly.FromDateTime(period.PeriodStart), DateOnly.FromDateTime(period.PeriodEnd))))
                return FinResult.Fail("BUDGET_CALENDAR_UNPROVEN");
            if (reverse.HasValue && await VerifiedOrigin(db, ledger, entry, creatingMirror) is null)
                return FinResult.Fail("BUDGET_MIRROR_UNPROVEN");
            var result = await Evaluate(db, entry, period, body, mappings, matches);
            if (!result.Ok) return result;
            await BudgetApprovalGateV1.AdvanceFence(db, ledger, root.Id, default);
        }
        else if (reverse.HasValue && await VerifiedOrigin(db, ledger, entry, creatingMirror) is null)
            return FinResult.Fail("BUDGET_MIRROR_UNPROVEN");
        var payload = MainOwnerOperationJournalV1.Encode(new { entry.Id, entry.Source, entry.PeriodId, reverse, Origin = origin,
            ledger, legs = Legs(entry), mappings, policy.Policy.Reference, policy.Requirement, submission, matches });
        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_budget_approval_v1.postings(tenant_id,ledger_id,journal_id,period_id,reversal_of,
                policy_id,applicability,submission_id,payload,digest)
            VALUES ({db.CurrentTenantId},{ledger},{entry.Id},{entry.PeriodId},{reverse},{policy.Policy.Id},
                {policy.Requirement.Applicability},{submission},{payload},{MainOwnerOperationJournalV1.Digest(payload)})
            ON CONFLICT DO NOTHING
            """);
        if (inserted == 1 && generated is Pur.Contracts.FinCostServiceAdapter.CostEvent { Admission: { } cost })
            cost.Posting = new SubcontractPosting(entry.Id, ledger, policy.Policy.Id, submission, origin,
                MainOwnerOperationJournalV1.Digest(payload));
        return inserted == 1 ? FinResult.Pass() : FinResult.Fail("BUDGET_POSTING_CONFLICT");
    }

    private static async Task<FinResult> Evaluate(CP6Context db, JournalEntry entry, FiscalPeriod period,
        BudgetVersionBodyV1 body, Binding[] bindings, List<Match> matches, SubcontractPosting? savedCost = null)
    {
        var account = bindings.ToDictionary(item => item.Account);
        var financial = bindings.Where(item => item.Type is (int)AccountType.Expense or (int)AccountType.Revenue)
            .Select(item => item.Account).ToArray();
        var amounts = new Dictionary<Guid, BigInteger>();
        foreach (var leg in Legs(entry).Where(leg => financial.Contains(leg.Account)))
        {
            var mapping = account[leg.Account];
            var selected = Select(leg, mapping);
            if (selected is null || selected.Bucket.Account != new FinancialSourceRefV1("FIN-MASTER", mapping.Root,
                mapping.Version.ToString("D"), mapping.Digest, "FIN_MASTER_VERSION"))
                return FinResult.Fail("BUDGET_BUCKET_UNPROVEN");
            amounts[selected.Id] = amounts.GetValueOrDefault(selected.Id) + Net(leg, mapping);
        }
        if (entry.ReverseOfId is null && amounts.Values.Any(amount => amount.Sign < 0))
            return FinResult.Fail("BUDGET_MIRROR_UNPROVEN");
        var affected = body.Lines.Where(line => amounts.ContainsKey(line.Id)).OrderBy(line => line.Id).ToArray();
        var forward = affected.Where(line => (line.ControlBasis ?? body.DefaultControlBasis) == "YTD" &&
            amounts[line.Id].Sign > 0).Select(line => line.Id).ToHashSet();
        var calendar = body.Calendar.Periods.Where(row => row.Number <= period.PeriodNo || forward.Count != 0)
            .OrderBy(row => row.Number).ToArray();
        var periods = calendar.Select(row => row.Id).ToArray();
        var history = await db.JournalEntries.AsNoTracking().Include(journal => journal.Lines)
            .Where(journal => (journal.Status == JournalStatus.Posted || journal.Status == JournalStatus.Reversed)
                && periods.Contains(journal.PeriodId) && journal.Lines.Any(line => financial.Contains(line.AccountId)))
            .ToArrayAsync();
        if (savedCost != null) history = history.Where(item => item.Id != savedCost.Journal).ToArray();
        if (history.Any(item => item.Id == entry.Id)) return FinResult.Fail("BUDGET_POSTING_CONFLICT");
        var used = new Dictionary<(Guid Bucket, Guid Period), BigInteger>();
        foreach (var row in history)
        {
            var booked = calendar.Single(item => item.Id == row.PeriodId);
            var date = DateOnly.FromDateTime(row.VoucherDate);
            if (date < booked.Start || date > booked.End) return FinResult.Fail("BUDGET_CALENDAR_UNPROVEN");
            var byBucket = new Dictionary<Guid, BigInteger>();
            foreach (var leg in Legs(row).Where(leg => financial.Contains(leg.Account)))
            {
                var mapping = account[leg.Account];
                var selected = Select(leg, mapping);
                if (selected is null) return FinResult.Fail("BUDGET_BUCKET_UNPROVEN");
                if (booked.Number > period.PeriodNo && !forward.Contains(selected.Id)) continue;
                if ((selected.ControlBasis ?? body.DefaultControlBasis) == "PERIOD" && row.PeriodId != entry.PeriodId) continue;
                byBucket[selected.Id] = byBucket.GetValueOrDefault(selected.Id) + Net(leg, mapping);
            }
            var releases = byBucket.Values.Any(value => value.Sign < 0)
                ? await CanRelease(db, bindings[0].Ledger, row) : false;
            if (releases is null) return FinResult.Fail("BUDGET_HISTORY_UNPROVEN");
            foreach (var (bucket, amount) in byBucket)
            {
                var key = (bucket, row.PeriodId);
                if (amount.Sign >= 0 || releases.Value) used[key] = used.GetValueOrDefault(key) + amount;
            }
        }
        foreach (var line in affected)
        {
            var basis = line.ControlBasis ?? body.DefaultControlBasis;
            var mode = line.ControlMode ?? body.DefaultControlMode;
            var incoming = amounts[line.Id];
            var limits = line.PeriodAmounts.ToDictionary(item => item.PeriodId, item => Amount(item.Value, body.Policy));
            var limit = BigInteger.Zero;
            var prior = BigInteger.Zero;
            foreach (var check in calendar)
            {
                if (basis == "PERIOD" && check.Id != entry.PeriodId) continue;
                if (check.Number > period.PeriodNo && !forward.Contains(line.Id)) break;
                limit += limits[check.Id];
                prior += used.GetValueOrDefault((line.Id, check.Id));
                if (check.Number < period.PeriodNo) continue;
                var exceeded = prior + incoming > limit;
                matches.Add(new(line.Id, check.Id, mode, basis, ActualMoney(limit), ActualMoney(prior), ActualMoney(incoming), exceeded));
                if (mode == "BLOCK" && exceeded && incoming.Sign > 0)
                    return FinResult.Fail("E-A5-BUDGET-EXCEEDED", line.Id, ActualMoney(limit), ActualMoney(prior),
                        ActualMoney(incoming), ActualMoney(prior + incoming - limit));
            }
        }
        return FinResult.Pass();

        BudgetDraftLineV1? Select(Leg leg, Binding mapping)
        {
            var candidates = body.Lines.Where(line => line.Bucket.Account.Id == mapping.Root).ToArray();
            if (leg.Center.HasValue && candidates.Any(line => line.Bucket.Center != null) ||
                (leg.ObjectId != null || leg.ObjectType != null) && candidates.Any(line => line.Bucket.CostObject != null))
                return null;
            var all = candidates.Where(line => line.Bucket is { Center: null, CostObject: null }).ToArray();
            return all is [var selected] ? selected : null;
        }

        static BigInteger Net(Leg line, Binding mapping) =>
            new BigInteger((line.Debit - line.Credit) * 100000000m) * (mapping.Type == (int)AccountType.Expense ? 1 : -1);
    }
}
