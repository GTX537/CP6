using System.Security.Cryptography;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Pub;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Fin.BudgetDraftRulesV1;

namespace CP6.Core.Services.Fin;

internal sealed class BudgetDraftSourcesV1(CP6Context db, FiscalPeriodReadGateV1 periods,
    GlAccountWorkflowOwnerV1 masters, FileContentOwnerV1 files, IEnumerable<IBudgetActualSourceOwnerV1> actual,
    IEnumerable<IBudgetCostObjectOwnerV1> objects, IBudgetWorkbookOriginalV1? isolatedFileOriginal = null)
{
    internal const string PeriodSetOwner = "Finance.FiscalCalendar.BudgetPeriods";
    internal const string PeriodSetContract = "Finance.FiscalCalendar.BudgetPeriods.v1";
    internal const string PlanningPolicyOwner = "Finance.Budget.PlanningPolicy";
    internal const string PlanningPolicyContract = "Finance.Budget.PlanningPolicy.v1";
    internal sealed record PeriodSetEvidence(FinanceScopeV1 Scope, Guid CalendarId, int FiscalYear, BudgetCalendarPeriodV1[] Periods);
    internal sealed record PlanningPolicyEvidence(FinanceScopeV1 Scope, string Currency, int Scale, string Rounding, bool AllowsContra);
    private readonly IBudgetActualSourceOwnerV1? actualOwner = actual.SingleOrDefault();
    private readonly Dictionary<string, IBudgetCostObjectOwnerV1> objectOwners = objects.ToDictionary(x => x.Owner, StringComparer.Ordinal);

    internal async Task<BudgetCalendarV1> Calendar(GlLedgerV1 ledger, int year, CancellationToken ct)
    {
        if (year is < 1 or > 9998) throw Error("BUDGET_CALENDAR_UNPROVEN");
        var allowed = await periods.OpenAsync(null, ct);
        var rows = await allowed.Where(row => row.FiscalYear == year)
            .OrderBy(row => row.PeriodNo).ToArrayAsync(ct);
        if (rows.Length is < 1 or > 53) throw Error("BUDGET_CALENDAR_UNPROVEN");
        // 期间 Owner 的行锁与原共同门相同，按实际开始日期取得。预算只读取日期和身份。
        foreach (var expected in rows.OrderBy(row => row.PeriodStart).ThenBy(row => row.Id))
        {
            var locked = await FiscalPeriodWriteGateV1.ForIdAsync(db, expected.Id);
            if (locked is null || locked.FiscalYear != year || locked.PeriodStart != expected.PeriodStart ||
                locked.PeriodEnd != expected.PeriodEnd || locked.PeriodNo != expected.PeriodNo)
                throw Error("BUDGET_CALENDAR_UNPROVEN");
        }
        var exact = rows.Select(row => new BudgetCalendarPeriodV1(row.Id, row.PeriodNo, DateOnly.FromDateTime(row.PeriodStart),
            DateOnly.FromDateTime(row.PeriodEnd))).ToArray();
        for (var i = 0; i < exact.Length; i++)
            if (exact[i].Number != i + 1 || exact[i].End < exact[i].Start ||
                i > 0 && (exact[i].Start.DayNumber - exact[i - 1].End.DayNumber != 1))
                throw Error("BUDGET_CALENDAR_UNPROVEN");

        var journal = new MainOwnerOperationJournalV1(db);
        var opening = await journal.Read(FiscalCalendarOpeningV1.Owner, exact[0].Id, ct);
        if (opening is not { Contract: FiscalCalendarOpeningV1.Contract, State: "COMMITTED",
                Objects: [var period, var fact] } || opening.Actor == Guid.Empty || period != exact[0].Id || fact == Guid.Empty)
            throw Error("BUDGET_CALENDAR_UNPROVEN");
        var approval = JsonSerializer.Deserialize<FiscalCalendarOpeningV1.Approval>(opening.Result);
        if (approval is null || approval.TenantId != db.CurrentTenantId || approval.PeriodId != period ||
            approval.OpeningFactId != fact || approval.PeriodStart != exact[0].Start || approval.CalendarId == Guid.Empty)
            throw Error("BUDGET_CALENDAR_UNPROVEN");
        var scope = ledger.Scope(db.CurrentTenantId);
        if (!IsCompleteMonthly(exact))
        {
            var certificate = await journal.Read(PeriodSetOwner, exact[0].Id, ct);
            var complete = certificate is { Contract: PeriodSetContract, State: "COMMITTED" } && certificate.Actor != Guid.Empty
                ? JsonSerializer.Deserialize<PeriodSetEvidence>(certificate.Result) : null;
            if (complete is null || complete.Scope != scope || complete.CalendarId != approval.CalendarId ||
                complete.FiscalYear != year || !complete.Periods.SequenceEqual(exact))
                throw Error("BUDGET_CALENDAR_UNPROVEN");
        }
        var digest = MainOwnerOperationJournalV1.Digest(MainOwnerOperationJournalV1.Encode(new
        {
            Scope = scope, approval.CalendarId, year, ledger.Currency, Opening = fact, Periods = exact,
        }));
        return new(approval.CalendarId, year, ledger.Currency, digest, exact);
    }

    private static bool IsCompleteMonthly(BudgetCalendarPeriodV1[] periods) =>
        periods.Length == 12 && periods.All(period => period.Start.Day == 1 &&
            period.End.Day == DateTime.DaysInMonth(period.Start.Year, period.Start.Month) &&
            period.End.Year == period.Start.Year && period.End.Month == period.Start.Month);

    internal Task<BudgetMasterChoicesV1> Choices(GlLedgerV1 ledger, UserPermissionContext actor, CancellationToken ct) =>
        masters.BudgetChoices(ledger, actor, ledger.BusinessDate, ct);

    internal async Task<BudgetPlanningPolicyV1> PlanningPolicy(GlLedgerV1 ledger, CancellationToken ct)
    {
        var anchor = await masters.BudgetPolicyAnchor(ledger, ct);
        var original = await new MainOwnerOperationJournalV1(db).Read(PlanningPolicyOwner, anchor, ct);
        var policy = original is { Contract: PlanningPolicyContract, State: "COMMITTED", Objects: [var book, var proof] }
            && original.Actor != Guid.Empty && book == ledger.Id && proof != Guid.Empty
            ? JsonSerializer.Deserialize<PlanningPolicyEvidence>(original.Result) : null;
        if (policy is not { Scale: >= 0 and <= BudgetDraftRulesV1.MaxScale, Rounding: "HALF_UP" or "HALF_EVEN" } ||
            policy.Scope != ledger.Scope(db.CurrentTenantId) || policy.Currency != ledger.Currency)
            throw Error("BUDGET_POLICY_UNPROVEN");
        return new(policy.Scope, policy.Currency, policy.Scale, policy.Rounding, policy.AllowsContra,
            MainOwnerOperationJournalV1.Digest(MainOwnerOperationJournalV1.Encode(new { anchor, policy })));
    }

    internal async Task RequireCurrent(GlLedgerV1 ledger, UserPermissionContext actor, BudgetMasterChoicesV1 choices,
        BudgetBucketV1 bucket, CancellationToken ct)
    {
        if (!choices.Accounts.Any(x => x.Reference == bucket.Account) ||
            bucket.Center is { } center && !choices.Centers.Any(x => x.Reference == center))
            throw Error("BUDGET_MASTER_UNPROVEN");
        if (bucket.CostObject is { } cost && (!objectOwners.TryGetValue(cost.Owner, out var owner) ||
            !await owner.CanUseAsync(ledger.Scope(db.CurrentTenantId), actor.UserId, cost, ledger.BusinessDate, ct)))
            throw Error("BUDGET_COST_OBJECT_UNPROVEN");
    }

    internal async Task RequireHistory(GlLedgerV1 ledger, UserPermissionContext actor, IEnumerable<BudgetBucketV1> buckets,
        CancellationToken ct)
    {
        foreach (var bucket in buckets.Distinct())
        {
            try { await masters.RequireBudgetMasterHistory(ledger, actor, bucket, ct); }
            catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404) { throw Hidden(); }
            if (bucket.CostObject is { } cost && (!objectOwners.TryGetValue(cost.Owner, out var owner) ||
                !await owner.CanReadAsync(ledger.Scope(db.CurrentTenantId), actor.UserId, cost, ct))) throw Hidden();
        }
    }

    internal async Task<FinancialSourceRefV1?> ResolveObject(GlLedgerV1 ledger, Guid actor, string owner, string code,
        CancellationToken ct) => objectOwners.TryGetValue(owner, out var source)
            ? await source.ResolveAsync(ledger.Scope(db.CurrentTenantId), actor, owner, code, ledger.BusinessDate, ct)
            : null;

    internal async Task<FileContentSnapshotV1> File(Guid actor, Guid id, CancellationToken ct)
    {
        try
        {
            if (isolatedFileOriginal is not null) return await isolatedFileOriginal.ReadAsync(actor, id, ct);
            var store = new FileContentStoreV1(db);
            await store.Fence(false, ct);
            return await files.ReadActReferenceAsync(store, id, actor, "DOWNLOAD", ct);
        }
        catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404) { throw Hidden(); }
    }

    internal async Task<byte[]> VerifiedFile(FileContentSnapshotV1 original, CancellationToken ct)
    {
        if (original.Availability != "AVAILABLE" || !original.FileName.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase)
            || original.ContentRef.ByteLength is < 1 or > BudgetWorkbookV1.FileLimit)
            throw Error("BUDGET_FILE_UNSUPPORTED");
        var bytes = await ReadBytes()
            ?? throw Error("BUDGET_FILE_INTEGRITY_UNAVAILABLE", 503);
        if (bytes.LongLength == original.ContentRef.ByteLength && MainOwnerOperationJournalV1.Digest(bytes) == original.ContentRef.Digest)
            return bytes;
        CryptographicOperations.ZeroMemory(bytes);
        throw Error("BUDGET_FILE_INTEGRITY_UNAVAILABLE", 503);

        async Task<byte[]?> ReadBytes()
        {
            if (isolatedFileOriginal is not null) return await isolatedFileOriginal.ReadBytesAsync(original.ContentRef, ct);
            var store = new FileContentStoreV1(db);
            await store.Fence(false, ct);
            return await files.ReadVerifiedDownloadAsync(store, original.ContentRef.Id, ct);
        }
    }

    internal async Task<BudgetActualEvidenceV1> CommittedActual(BudgetActualSelectionV1 selection, CancellationToken ct)
    {
        var facts = actualOwner is null ? null : await actualOwner.ReadCommittedAsync(selection, ct);
        if (facts is null || !facts.Complete || facts.Scope != selection.Scope || facts.Policy != selection.Policy ||
            facts.CalendarDigest != selection.Calendar.Digest || facts.Currency != selection.Calendar.Currency ||
            !Exact(facts.Cut) || !Exact(facts.FactManifest) || !Exact(facts.MasterClassification) ||
            selection.ExactCut is { } cut && cut != facts.Cut)
            throw Error("BUDGET_ACTUAL_CUT_UNPROVEN");
        return facts;
    }

    internal async Task RequireActualHistory(BudgetActualSelectionV1 selection, BudgetActualEvidenceV1 evidence, CancellationToken ct)
    {
        if (actualOwner is null || !await actualOwner.CanReadOriginalAsync(selection, evidence, ct)) throw Hidden();
    }

    internal static bool Exact(FinancialSourceRefV1? value) =>
        value is { Id: var id, Owner.Length: > 0 and <= 100, Version.Length: > 0 and <= 100,
            Digest.Length: 64, Purpose.Length: > 0 and <= 100 } && id != Guid.Empty &&
        value.Digest.All(c => char.IsAsciiHexDigitLower(c));
}

// 内部原件端口仅由实际 FILE 适配器或隔离测试构造。外部请求不得选择或替换端口。
internal interface IBudgetWorkbookOriginalV1
{
    Task<FileContentSnapshotV1> ReadAsync(Guid actor, Guid file, CancellationToken ct);
    Task<byte[]?> ReadBytesAsync(FileContentRefV1 file, CancellationToken ct);
}
