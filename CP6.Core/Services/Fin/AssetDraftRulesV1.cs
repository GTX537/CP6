using System.Globalization;
using System.Numerics;
using CP6.Core.Services.Mes;
using CP6.Entity.DomainModels.Fin;

namespace CP6.Core.Services.Fin;

internal static class AssetDraftRulesV1
{
    private const int Scale = 100_000_000;

    // 用 10^-8 为单位。原值乘残值率最多有 16 位小数，比较累计上限时不提前舍入。
    private static BigInteger? Units(string? text)
    {
        if (text is not { Length: > 0 and <= 29 }) return null;
        var dot = text.IndexOf('.');
        var whole = dot < 0 ? text : text[..dot];
        var fraction = dot < 0 ? "" : text[(dot + 1)..];
        if (whole.Length is 0 or > 20 || fraction.Length > 8 || dot >= 0 && fraction.Length == 0 ||
            !whole.All(char.IsAsciiDigit) || !fraction.All(char.IsAsciiDigit)) return null;
        return BigInteger.Parse(whole + fraction.PadRight(8, '0'), NumberStyles.None, CultureInfo.InvariantCulture);
    }

    private static bool Key(string? value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 128;
    private static bool Present(Guid? id) => id.HasValue && id != Guid.Empty;
    private static bool Rate(string? text) => Units(text) is { } value && value <= Scale;
    private static bool Method(int? value) => value is >= 1 and <= 4;
    private static bool Life(int? value) => value is >= 1 and <= 1200;

    internal static bool ValidMachine(ResourceSourceRefV1? source, Guid requested) =>
        source is { Owner: ResourceSourceStoreV1.Owner, Kind: "MACHINE", Digest.Length: 64 }
        && source.Id != Guid.Empty && source.Id == requested
        && long.TryParse(source.Version, NumberStyles.None, CultureInfo.InvariantCulture, out var revision)
        && revision > 0 && revision.ToString(CultureInfo.InvariantCulture) == source.Version
        && source.Digest.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    internal static string? ParentIssue(Guid tenant, Guid? id, Guid? parentId, IReadOnlyDictionary<Guid, AssetCategory> tree)
    {
        var visited = new HashSet<Guid>();
        if (id.HasValue) visited.Add(id.Value);
        while (parentId is Guid parent)
        {
            if (!visited.Add(parent)) return "PARENT_CYCLE";
            if (parent == Guid.Empty || !tree.TryGetValue(parent, out var node) || node.TenantId != tenant)
                return "PARENT_MISSING";
            if (!node.IsActive) return "PARENT_UNAVAILABLE";
            parentId = node.ParentId;
        }
        return null;
    }

    internal static AssetDraftResultV1 Category(AssetCategoryDraftV1 input, string? parentIssue)
    {
        List<string> issues = [];
        if (parentIssue != null) issues.Add(parentIssue);
        if (!Method(input.Method)) issues.Add("METHOD_INVALID");
        if (!Life(input.LifeMonths)) issues.Add("LIFE_INVALID");
        if (!Rate(input.SalvageRate)) issues.Add("SALVAGE_INVALID");
        return Blocked(issues);
    }

    private static AssetDraftResultV1 Blocked(List<string> issues, string? history = null) =>
        new(issues.Count == 0 ? 503 : 422, [.. issues, "SHARED_PARTICIPANTS_UNPROVEN"], History: history);

    private static int? Choice(string? mode, int? proposed, int inherited) => (mode, proposed) switch
    {
        ("INHERIT", null) => inherited,
        ("OVERRIDE", int value) => value,
        _ => null
    };

    internal static AssetDraftResultV1 Card(AssetCardDraftV1 input, AssetCategory category, AssetCard? existing = null)
    {
        List<string> issues = [];
        // 旧状态、累计、期初标志、旧单号及本次提交的引用均不证明历史批准。
        var history = existing != null || input.Registration == "OPENING_IMPORT" ? "LEGACY_UNPROVEN" : null;
        if (input.Id != existing?.Id || input.CategoryId != category.Id || existing != null && existing.CategoryId != input.CategoryId
            || input.AssetNo != null && input.AssetNo != existing?.AssetNo) issues.Add("IDENTITY_IMMUTABLE");
        if (input.Location?.Length > 200 || input.Custodian?.Length > 100 || input.Remarks?.Length > 500)
            issues.Add("METADATA_INVALID");
        if (input.ChangeKind == "METADATA")
        {
            // 明确白名单。今后新增财务字段也不能通过维护信息入口带入。
            var allowed = new AssetCardDraftV1 { Scope = input.Scope, Id = input.Id, CategoryId = input.CategoryId,
                AssetNo = input.AssetNo, ExpectedHead = input.ExpectedHead, ChangeKind = "METADATA",
                Location = input.Location, Custodian = input.Custodian, Remarks = input.Remarks };
            if (existing == null || input != allowed) issues.Add("FINANCIAL_REVISION_REQUIRED");
            return Blocked(issues, history);
        }
        if (input.ChangeKind != "FINANCIAL" || existing is { Status: not AssetStatus.Draft })
            issues.Add("FINANCIAL_REVISION_REQUIRED");
        if (!category.IsActive) issues.Add("CATEGORY_INACTIVE");
        if ((input.ExpenseMode, input.ExpenseAccountId) is not ((null or "INHERIT", null) or ("OVERRIDE", Guid))
            || input.ExpenseAccountId == Guid.Empty) issues.Add("EXPENSE_OVERRIDE_INVALID");
        var method = Choice(input.MethodMode, input.Method, (int)category.DefaultMethod);
        var life = Choice(input.LifeMode, input.LifeMonths, category.DefaultUsefulLifeMonths);
        if (!Method(method)) issues.Add("METHOD_INVALID");
        if (!Life(life)) issues.Add("LIFE_INVALID");
        var total = Units(input.TotalWorkload);
        if (method == (int)DepreciationMethod.UnitsOfProduction
                ? total == null || total <= 0 || !Key(input.WorkloadUnit) || input.WorkloadUnit!.Length > 20
                : input.WorkloadUnit != null || input.TotalWorkload != null) issues.Add("WORKLOAD_INVALID");

        var original = Units(input.OriginalValue);
        if (original == null || original <= 0) issues.Add("ORIGINAL_VALUE_INVALID");
        if (input.Currency is not { Length: 3 } || !input.Currency.All(char.IsAsciiLetterUpper)) issues.Add("CURRENCY_REQUIRED");
        if (input.AcquisitionDate == null || input.AcquisitionDate == DateOnly.MinValue) issues.Add("ACQUISITION_DATE_REQUIRED");
        if (!Present(input.CalendarId)) issues.Add("CALENDAR_REQUIRED");
        if (!Present(input.StartPolicyId)) issues.Add("START_POLICY_REQUIRED");
        if (input.MachineId == Guid.Empty || input.CostCenterId == Guid.Empty ||
            (input.MachineId != null || input.CostCenterId != null) &&
            (input.EffectiveDate == null || input.EffectiveDate == DateOnly.MinValue || input.EffectiveDate == DateOnly.MaxValue))
            issues.Add("DIMENSION_INVALID");

        string? rate = null, amount = null;
        switch (input.SalvageMode, input.SalvageRate, input.SalvageAmount)
        {
            case ("INHERIT", null, null) when category.DefaultSalvageRate is >= 0 and <= 1:
                rate = category.DefaultSalvageRate.ToString("0.########", CultureInfo.InvariantCulture);
                break;
            case ("RATE", string proposed, null) when Rate(proposed):
                rate = proposed;
                break;
            case ("AMOUNT", null, string proposed) when Units(proposed) is { } value && value <= original:
                amount = proposed;
                break;
            default:
                issues.Add("SALVAGE_INVALID");
                break;
        }

        if (input.Registration == "NEW_REGISTER")
        {
            if (input.Recognition is not { Kind: "RECOGNITION_FACT" or "NO_NEW_ACCOUNTING_POLICY" } proof || !Key(proof.Locator))
                issues.Add("RECOGNITION_REQUIRED");
            if (input.Opening != null) issues.Add("EVIDENCE_CONFLICT");
        }
        else if (input.Registration == "OPENING_IMPORT")
        {
            if (input.Recognition != null) issues.Add("EVIDENCE_CONFLICT");
            var cap = amount != null ? (original - Units(amount)) * Scale : original * (Scale - Units(rate));
            CheckOpening(input, cap, method, total, issues);
        }
        else issues.Add("REGISTRATION_INVALID");

        return Blocked(issues, history) with { Method = method, LifeMonths = life, SalvageRate = rate, SalvageAmount = amount };
    }

    private static void CheckOpening(AssetCardDraftV1 input, BigInteger? cap, int? method, BigInteger? total, List<string> issues)
    {
        var basis = input.Opening;
        var accumulated = Units(basis?.Accumulated);
        if (basis?.AsOf == null || basis.AsOf == DateOnly.MinValue || basis.AsOf < input.AcquisitionDate ||
            accumulated == null || basis.FulfilledPeriods is null or < 0 || !Key(basis.BookLocator)
            || !Key(basis.ReviewLocator) || !Key(basis.FulfillmentLocator)) issues.Add("OPENING_INCOMPLETE");
        if (!Key(basis?.LastPeriod)) issues.Add("LAST_PERIOD_REQUIRED");
        if (accumulated * Scale > cap) issues.Add("OPENING_EXCEEDS_BASIS");
        if (method == (int)DepreciationMethod.UnitsOfProduction)
        {
            if (Units(basis?.AccumulatedWorkload) is not { } done || done > total || !Key(basis?.WorkloadLocator))
                issues.Add("OPENING_WORKLOAD_REQUIRED");
        }
        else if (basis?.AccumulatedWorkload != null || basis?.WorkloadLocator != null) issues.Add("WORKLOAD_INVALID");
    }
}
