using System.Text.Json.Serialization;
using CP6.Core.EFDbContext;
using CP6.Core.Services.ErpIntegration;
using Npgsql;

namespace CP6.Core.Services.Erp;

// 原键在同一主体下跨动作去重。业务效果、伙伴用途另有独立标识，调用方不得指定租户或主体。
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record QuotePartnerCommandV1(Guid CommandKey, Guid QuoteId, long VersionNo, string SealDigest,
    string IfMatch, string Action, Guid UseKey, Guid EffectId)
{
    // 未选证的历史命令必须仍能逐字节核对原输入及用途指纹。
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? MappingRenewalId { get; init; }

    internal string Purpose => Action switch
    {
        "ISSUE" => "SALES_NEW_SOURCE",
        "ACCEPT" => "SALES_CONFIRM",
        _ => throw FormalQuoteRulesV1.Invalid("QUOTE_COMMAND_INVALID", 400)
    };
}

// 内部续段只定位本域消费原件。由报价直接写入并读回，不能由回调返回成功或把用途当作客户决定。
internal sealed record QuotePartnerContinuationV1(Guid QuoteId, long VersionNo, string SealDigest, string Action, Guid EffectId);

internal sealed record QuotePartnerCheckV1(string State, string? Reason, QuotePartnerResultV1? Original);

internal sealed record QuotePartnerOriginV1(string Owner, Guid Id, long Version, string Digest, string Kind,
    Guid Tenant, Guid Environment, string Mode, string Legal, Guid Quote, string Offer, Guid Creation, Guid Creator,
    string ReasonDigest, Guid Customer, DateTimeOffset ValidUntil, string? IntakeId = null, Guid? AccountId = null)
{
    // 沿用创建原件的 JSON 字段。受理号是 OPP-INTAKE/1 文本业务键，交接根和账户才是 UUID。
    internal bool IsManual => Kind == "MANUAL" && Owner == "Main.QTN" && IntakeId == null && AccountId == null;
    internal bool IsIntake => Kind == "INTAKE" && Owner == "MAIN_INTAKE" && Id != Guid.Empty && Version > 0 &&
        AccountId is { } account && account != Guid.Empty && ValidIntakeNumber(IntakeId) && FormalQuoteRulesV1.Hash(Digest);

    private static bool ValidIntakeNumber(string? number)
    {
        try { return CommercialWireV1.RequireKey(number) == number; }
        catch (CommercialProtocolException error) when (error.Code == "DOMAIN_TYPE_MISMATCH") { return false; }
    }

    internal static string IntakeDigest(string creation, string request, string result) =>
        FormalQuoteRulesV1.Digest(new { creation, request, result });
}

// 仅有创建时已登记、能在原连接上持续保护的权威材料可用。普通商业查询没有此能力。
internal interface IQuotePartnerOriginV1
{
    QuotePartnerOriginV1? AtCreation(Guid operation);
    Task<QuotePartnerOriginV1?> HoldOriginAsync(CP6Context db, NpgsqlTransaction transaction,
        Guid quote, Guid creation, CancellationToken ct);
}

internal sealed record QuotePartnerResultV1(Guid Tenant, Guid Environment, string Mode, Guid Actor,
    QuotePartnerCommandV1 Command, QuotePartnerContinuationV1 Effect, QuotePartnerOriginV1 Origin,
    string EvidenceDigest, BpUseReceipt Receipt, DateTimeOffset RecordedAt)
{
    internal const string Owner = "Main.Erp.QuotePartnerConsumption.v1";
    internal const string Contract = "QTN-BP-CONSUMPTION/1";
}
