using System.Data;
using System.Text.Json;
using System.Text.Json.Serialization;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Entity.DomainModels.Fin;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Fin;

/// <summary>按当前租户及准确期间读取专业 Owner 已批准的首次期初原件。</summary>
internal static class FiscalCalendarOpeningV1
{
    internal const string Owner = "Finance.FiscalCalendar";
    internal const string Contract = "Finance.FiscalCalendar.Opening.v1";

    internal sealed record Approval(
        [property: JsonRequired] Guid TenantId, [property: JsonRequired] Guid CalendarId,
        [property: JsonRequired] Guid PeriodId, [property: JsonRequired] DateOnly PeriodStart,
        [property: JsonRequired] Guid OpeningFactId);

    internal static async Task<bool> IsApprovedAsync(CP6Context db, FiscalPeriod period)
    {
        if (!db.Database.IsNpgsql() || period.PeriodNo != 1) return false;
        await using var transaction = db.Database.CurrentTransaction is null
            ? await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted) : null;
        var original = await new MainOwnerOperationJournalV1(db).Read(Owner, period.Id, default);
        if (original is not { Contract: Contract, State: "COMMITTED", Objects: [var periodId, var factId] }
            || original.Actor == Guid.Empty || periodId != period.Id || factId == Guid.Empty) return false;

        Approval? approval;
        try { approval = JsonSerializer.Deserialize<Approval>(original.Result); }
        catch (JsonException) { return false; }
        return approval is not null && approval.TenantId == db.CurrentTenantId && approval.CalendarId != Guid.Empty
            && approval.PeriodId == period.Id && approval.OpeningFactId == factId
            && approval.PeriodStart == DateOnly.FromDateTime(period.PeriodStart);
    }
}
