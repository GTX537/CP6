using System.Collections.Immutable;
using System.Text.Json.Serialization;
using CP6.Core.EFDbContext;
using Npgsql;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;

namespace CP6.Core.Services.Erp;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record QuoteOrderSourcePreviewInputV1(Guid OrderIntentId, string SalesOrganization, Guid? ExpectedPlanId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? MappingRenewalId = null);

public sealed record QuoteOrderSourcePreviewV1(Guid PlanId, string SalesOrganization, string Currency,
    long AllocationSetRevision, ImmutableArray<QuoteAllocatedLineV1> Lines,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ControlTag = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? ValidUntil = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? FactDigest = null)
{
    // 原号查到的是当时的计划，不能据此直接建单。
    public bool RequiresRevalidation => true;

    internal static QuoteOrderSourcePreviewV1 From(Guid planId, string organization, QuoteVersionV1 version,
        QuoteAllocationPlanV1 plan, QuoteOrderPreviewV1? original = null) => new(planId, organization, version.Sources.CurrencyCode,
            plan.Vector.AllocationSetRevision, plan.Lines, original?.Expected.ControlTag,
            original?.Sales is { } sales && version.Body.ValidUntilUtc is { } expiry
                ? (sales.ValidUntil < expiry ? sales.ValidUntil : expiry) : null, original?.Expected.FactDigest);

    internal static void RequireSameAllocation(QuoteAllocationPlanV1 prior, QuoteAllocationPlanV1 current)
    {
        if (!prior.Vector.Matches(current.Vector) || Digest(prior.Lines) != Digest(current.Lines))
            throw Invalid("QUOTE_PREVIEW_ALLOCATION_CHANGED", 412);
    }
}

// 销售方必须按本次准确对象核实建单资格，持有同连接的保护直到外层完成。未登记时不得签发。
public sealed record QuoteSalesSubjectV1(Guid Tenant, Guid Environment, Guid Actor, Guid QuoteId, long VersionNo,
    string SealDigest, Guid IntentId, long IntentRevision, string IntentDigest, string SalesOrganization,
    Guid DepartmentId, string PlanDigest);
public sealed record QuoteSalesProofV1(QuoteSalesSubjectV1 Subject, string Owner, Guid ProofId, string Version,
    string Digest, DateTimeOffset ValidUntil, bool Eligible, bool HeldUntilCommit)
{
    // 跨请求只比较资格依据。本次持有的最早截止仍由共同门在使用和提交时检查。
    internal bool SameBasis(QuoteSalesProofV1? prior) =>
        prior != null && this == (prior with { ValidUntil = ValidUntil });
}

public interface IQuoteSalesCreationV1
{
    Task<QuoteSalesProofV1?> ReadAsync(CP6Context context, NpgsqlTransaction transaction, QuoteSalesSubjectV1 subject,
        bool hold, CancellationToken ct);
}
