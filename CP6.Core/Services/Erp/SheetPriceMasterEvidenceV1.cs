using System.Text.Json;
using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Erp.SheetPriceProfileCatalogV1;

namespace CP6.Core.Services.Erp;

internal sealed record SheetPriceMasterEvidenceV1(bool BusinessDateProven,
    IReadOnlyDictionary<string, SheetPriceSourceV1> Staff, IReadOnlyDictionary<string, SheetPriceSourceV1> Flutes,
    IReadOnlyDictionary<string, SheetPriceSourceV1> Prints, IReadOnlyDictionary<string, SheetPriceSourceV1> Emboss)
{
    private static readonly IReadOnlyDictionary<string, SheetPriceSourceV1> Empty =
        new Dictionary<string, SheetPriceSourceV1>(StringComparer.Ordinal);

    internal static readonly SheetPriceMasterEvidenceV1 Unproven = new(false, Empty, Empty, Empty, Empty);

    internal static async Task<SheetPriceMasterEvidenceV1> ReadAsync(CP6Context db, SheetPriceProfileDefinitionV1 profile,
        DateOnly basisDate, DateTimeOffset observedAt, CancellationToken ct)
    {
        // 旧主档只提供当前状态。以租户明确登记的时区核对业务日，缺时区或其他日期均缺乏当日原件证据。
        var zoneId = await db.Sys_Tenants.AsNoTracking()
            .Where(x => x.Id == profile.Scope.TenantId)
            .Select(x => x.TimeZoneId).SingleOrDefaultAsync(ct);
        if (string.IsNullOrWhiteSpace(zoneId) ||
            !TimeZoneInfo.TryFindSystemTimeZoneById(zoneId.TrimEnd(' '), out var zone) ||
            DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(observedAt, zone).DateTime) != basisDate)
            return Unproven;

        var staffRows = await MasterDataService.ActiveStaffs(db)
            .Where(x => x.BaseCd == profile.Scope.BaseCd && profile.SalesStaff.Contains(x.StaffCd))
            .Select(x => new { x.Id, x.TenantId, x.BaseCd, x.StaffCd, x.RowVersion }).ToArrayAsync(ct);
        var staffAllowance = profile.SalesStaff.ToHashSet(StringComparer.Ordinal);
        var staff = staffRows.Where(x => x.RowVersion is { Length: > 0 } && x.BaseCd.TrimEnd(' ') == profile.Scope.BaseCd &&
            staffAllowance.Contains(x.StaffCd.TrimEnd(' ')))
            .ToDictionary(x => x.StaffCd.TrimEnd(' '), x => Proof("Main.Erp.M_Staff", x.Id, x.RowVersion!,
                new { x.TenantId, x.BaseCd, x.StaffCd }), StringComparer.Ordinal);

        // M067 由 EST 和制造现用，M014 是现用印刷字典。没有已交付的压纹码组映射。
        var flutes = await ReadCodes("M067", profile.Flutes);
        var prints = await ReadCodes("M014", profile.PrintCodes);
        return new(true, staff, flutes, prints, Empty);

        async Task<IReadOnlyDictionary<string, SheetPriceSourceV1>> ReadCodes(string group, string[] allowed)
        {
            var rows = await MasterDataService.ActiveCodes(db, group).Where(x => allowed.Contains(x.Code))
                .Select(x => new { x.Id, x.TenantId, x.GroupCode, x.Code, x.RowVersion }).ToArrayAsync(ct);
            var allowance = allowed.ToHashSet(StringComparer.Ordinal);
            // PostgreSQL 主档沿用不区分大小写的排序规则，Profile 仍按原合同精确比对。
            return rows.Where(x => x.RowVersion is { Length: > 0 } && x.GroupCode.TrimEnd(' ') == group &&
                allowance.Contains(x.Code.TrimEnd(' ')))
                .ToDictionary(x => x.Code.TrimEnd(' '), x => Proof("Main.Erp.M_GenericCode", x.Id, x.RowVersion!,
                    new { x.TenantId, x.GroupCode, x.Code }), StringComparer.Ordinal);
        }
    }

    private static SheetPriceSourceV1 Proof(string owner, Guid id, byte[] version, object fields)
    {
        var body = JsonSerializer.Serialize(fields, Wire);
        return new(owner, id.ToString("D"), Convert.ToBase64String(version), RawDigest(body), body);
    }
}
