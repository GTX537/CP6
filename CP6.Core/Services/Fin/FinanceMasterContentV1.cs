using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using CP6.Core.Services.Sys;
using static CP6.Core.Services.Fin.GlAccountWorkflowStoreV1;

namespace CP6.Core.Services.Fin;

[JsonConverter(typeof(FinanceMasterContentConverterV1))]
public interface IFinanceMasterContentV1
{
    string Name { get; }
    Guid? ParentRootId { get; }
    DateOnly From { get; }
    DateOnly? ToExclusive { get; }
}

// 科目保留既有 JSON 与原操作摘要。新增两类使用各自的封闭业务字段。
public sealed class FinanceMasterContentConverterV1 : JsonConverter<IFinanceMasterContentV1>
{
    public override IFinanceMasterContentV1 Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        using var doc = JsonDocument.ParseValue(ref reader);
        var body = doc.RootElement;
        if (body.ValueKind != JsonValueKind.Object) throw new JsonException();
        var names = body.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (names.Contains("supplierBpId")) return body.Deserialize<SupplierBankVersionV1>(options)!;
        if (names.Contains("direction")) return body.Deserialize<TaxCodeContentV1>(options)!;
        if (names.Contains("centerType")) return body.Deserialize<CostCenterContentV1>(options)!;
        return body.Deserialize<GlAccountContentV1>(options)!;
    }

    public override void Write(Utf8JsonWriter writer, IFinanceMasterContentV1 value, JsonSerializerOptions options)
        => JsonSerializer.Serialize(writer, value, value.GetType(), options);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TaxCodeContentV1(string Name, string Rate, string Direction, [property: JsonRequired] bool Recoverable,
    string JurisdictionKey, string TaxCategoryKey, string[] AllowedUses, Guid PolicyId, DateOnly From,
    DateOnly? ToExclusive) : IFinanceMasterContentV1
{
    Guid? IFinanceMasterContentV1.ParentRootId => null;
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FinancialSourceRefV1(string Owner, Guid Id, string Version, string Digest, string Purpose);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CostCenterContentV1(string Name, string CenterType, Guid? ParentRootId, FinancialSourceRefV1? Source,
    Guid? OccurrenceId, DateOnly From, DateOnly? ToExclusive) : IFinanceMasterContentV1;

internal static partial class FinanceMasterRulesV1
{
    internal const string Gl = "GL_ACCOUNT", Tax = "TAX_CODE", Center = "COST_CENTER", Bank = "SUPPLIER_BANK";
    internal static string ActionPrefix(string kind) => kind switch { Bank => "bank-", Tax => "tax-", Center => "center-", _ => "" };
    internal static string Qualification(string kind) => kind switch { Bank => "supplier-bank", Tax => "tax-code", Center => "center", _ => "gl-account" };
    internal static IReadOnlyList<FieldRegistry.Field> Fields(string kind) => kind switch
    {
        Bank => BankFields, Tax => TaxFields, Center => CenterFields, _ => GlAccountWorkflowOwnerV1.Fields
    };
    internal static readonly FieldRegistry.Field[] TaxFields = [new("Code","编码"), new("Name","名称"),
        new("Rate","税率"),new("Direction","方向"),new("Recoverable","可抵扣"),new("JurisdictionKey","法域"),
        new("TaxCategoryKey","税务分类"),new("AllowedUses","允许用途"),new("PolicyId","专业政策"),
        new("EffectiveInterval","有效区间"),new("ControlState","控制状态")];
    internal static readonly FieldRegistry.Field[] CenterFields = [new("Code","编码"),new("Name","名称"),
        new("CenterType","成本中心类型"),new("ParentRootId","上级中心"),new("Source","来源身份"),
        new("OccurrenceId","工序发生项"),new("EffectiveInterval","有效区间"),new("ControlState","控制状态")];

    internal static readonly FieldRegistry.Field[] BankFields = [new("Code","编码"),new("Name","名称"),
        new("SupplierBpId","供应商"),new("BeneficiaryBpId","实际受益人"),new("Purpose","付款用途"),
        new("Currency","币种"),new("Country","国家"),new("IdentifierType","标识类型"),
        new("EffectiveInterval","有效区间"),new("ControlState","控制状态")];

    [GeneratedRegex(@"^(0|[1-9][0-9]{0,2})\.[0-9]{6}\z", RegexOptions.CultureInvariant)]
    private static partial Regex RatePattern();

    internal static IFinanceMasterContentV1 Normalize(string kind, IFinanceMasterContentV1? value, DateOnly day, GlBookV1 book)
    {
        if (kind == Gl && value is GlAccountContentV1 gl) return GlAccountContentRulesV1.Normalize(gl, day, book);
        if (value is null || string.IsNullOrWhiteSpace(value.Name) || value.Name.Trim().Length > 100 ||
            value.Name.Any(char.IsControl) || value.ParentRootId == Guid.Empty) throw Error("INVALID_INPUT",422);
        if (value.From < day || value.ToExclusive <= value.From) throw Error("INVALID_EFFECTIVE_INTERVAL",422);
        if (kind == Bank && value is SupplierBankVersionV1 bank &&
            bank.SupplierBpId != Guid.Empty && bank.BeneficiaryBpId != Guid.Empty &&
            bank.Purpose == "SUPPLIER_PAYMENT" && bank.Currency is {Length:3} && bank.Currency.All(char.IsAsciiLetterUpper) &&
            bank.Country is {Length:2} && bank.Country.All(char.IsAsciiLetterUpper) &&
            bank.IdentifierType is "LOCAL" or "IBAN" or "BIC")
            return bank with { Name = bank.Name.Trim() };
        if (kind == Tax && value is TaxCodeContentV1 tax)
        {
            if (tax.Rate is null || !RatePattern().IsMatch(tax.Rate)) throw Error("INVALID_INPUT",422);
            if (tax.PolicyId == Guid.Empty ||
                !Key(tax.JurisdictionKey) || !Key(tax.TaxCategoryKey) || tax.AllowedUses is not { Length: >0 and <=2 } uses ||
                uses.Distinct(StringComparer.Ordinal).Count() != uses.Length ||
                !(tax.Direction switch {
                    "INPUT" => uses.All(x => x is "AP_INPUT" or "PURCHASE_QUOTE"),
                    "OUTPUT" => !tax.Recoverable && uses.All(x => x is "AR_OUTPUT" or "SALES_QUOTE"),
                    _ => false
                })) throw Error("TAX_COMBINATION_INVALID",422);
            return tax with { Name=tax.Name.Trim(), AllowedUses=uses.Order(StringComparer.Ordinal).ToArray() };
        }
        if (kind == Center && value is CostCenterContentV1 center &&
            center.CenterType is "DEPARTMENT" or "PROCESS" or "MACHINE" &&
            (center.CenterType == "PROCESS" || center.OccurrenceId is null))
            return center with { Name=center.Name.Trim() };
        throw Error("MASTER_KIND_INVALID",422);
    }

    private static bool Key(string? key) => key is {Length: >0 and <=64} && !key.Any(char.IsControl) && key.Trim() == key;

    internal static bool CanParent(IFinanceMasterContentV1 parent, IFinanceMasterContentV1 child) => (parent, child) switch
    {
        (GlAccountContentV1 {PostingClass:"GROUP"}, GlAccountContentV1) => true,
        (CostCenterContentV1 {CenterType:"DEPARTMENT"}, CostCenterContentV1) => true,
        (CostCenterContentV1 {CenterType:"PROCESS"}, CostCenterContentV1 {CenterType:"PROCESS" or "MACHINE"}) => true,
        _ => false
    };

    internal static bool MayHaveChildren(IFinanceMasterContentV1? value) =>
        value is GlAccountContentV1 {PostingClass:"GROUP"} or CostCenterContentV1 {CenterType:"PROCESS" or "DEPARTMENT"};
}
