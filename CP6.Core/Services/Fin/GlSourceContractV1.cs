using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Oa;

namespace CP6.Core.Services.Fin;

public sealed record GlSourceAmountV1(string Kind, string Currency,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Value = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CostPolicyRefV1[]? BasisRefs = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string[]? MissingKeys = null);

public sealed record GlSourceLineV1(string LineId, string Version, CostPolicyRefV1 OriginalRef,
    string Quantity, GlSourceAmountV1 UnitPrice, GlSourceAmountV1 Amount, string OwnershipKey, CostPolicyRefV1[] ValuationRefs);

public sealed record GlSourceEvidenceV1(string RequirementKey, CostPolicyRefV1 Reference);

public sealed record GlSourceEnvelopeV1(string Schema, FinanceScopeV1 Scope, Guid TransportEventId, string ProducerOwner,
    string SourceFactId, string SourceLineId, string SourceVersion, string SourceDocNo, string EventType,
    CostPolicyRefV1 SourceRef, GlSourceLineV1[] SourceLines, string Coverage, DateOnly BusinessDate, string Currency,
    CostPolicyRefV1 PolicyRef, CostPolicyRefV1 SourceContractRef, GlSourceEvidenceV1[] Evidence,
    CostPolicyRefV1[] PriorLegResults, CostPolicyRefV1? CorrectionOf, CostPolicyRefV1? SupersedesUnposted, string PayloadDigest);

public sealed record GlSourceAllocationV1(string AllocationKey, CostPolicyRefV1 SourceRef, string SourceLineId,
    string SourceLineVersion, string Quantity, string Amount, string Purpose);

public sealed record GlPlannedLineV1(string LineKey, CostPolicyRefV1 AccountRef, string Side, string OriginalAmount,
    string BaseAmount, string Currency, string Rate, CostPolicyRefV1 RateEvidenceRef,
    GlSourceAllocationV1[] Allocations, string? Memo);

/// <summary>由登记 Owner 从其当前持久原件和专业规则得出的单腿依据。</summary>
public sealed record GlOwnerLegEvidenceV1(string LegKey, GlSourceAmountV1 Amount, CostPolicyRefV1[] MappingRefs,
    CostPolicyRefV1? DecisionRef, CostPolicyRefV1[] EvidenceRefs, GlPlannedLineV1[] Lines, string? NotApplicableReason = null);

public sealed record GlSourceOriginalV1(byte[] BusinessCore, CostPolicyRefV1 PolicyReference, CostPolicyRefV1 ContractReference,
    FinanceAccountingPolicyInputV1 Policy, FinanceSourceContractInputV1 Contract, GlOwnerLegEvidenceV1[] Legs);

/// <summary>仅由注册的来源 Owner 在同一 PostgreSQL 事务读取原件。原件暂不可核定时返回空。</summary>
public interface IGlSourceOriginalOwnerV1
{
    string Owner { get; }
    Task<GlSourceOriginalV1?> ResolveInUowAsync(CP6Context context, GlSourceEnvelopeV1 envelope, CancellationToken ct);
    Task<bool> CanReadInUowAsync(CP6Context context, GlSourceEnvelopeV1 envelope, Guid actor, CancellationToken ct);
}

/// <summary>来源事实和审批发布各由原 Owner 独立核验。</summary>
public interface IGlAccountingPolicyOwnerV1
{
    Task<GlPolicyAdoptionV1?> PinInUowAsync(CP6Context context, Guid ledger, GlSourceEnvelopeV1 envelope,
        GlSourceOriginalV1 original, CancellationToken ct);
}

public sealed record GlPolicyAdoptionV1(Func<CancellationToken, Task<bool>> StillCurrent);

public sealed record GlSourceProducerV1(Guid PrincipalId, FinanceScopeV1 Scope, string Owner);
public sealed record GlSourceReceiveResultV1(string Kind, Guid TransportEventId, Guid? EventId,
    Guid? ReceiptId, Guid? CanonicalReceiptId, Guid? AliasReceiptId)
{
    [JsonIgnore]
    public bool IsReplay { get; init; }
    [JsonIgnore]
    public string? ConflictCode { get; init; }
    public CostPolicyRefV1? SourceReceiptRef { get; init; }
    public CostPolicyRefV1? CanonicalReceiptRef { get; init; }
    public CostPolicyRefV1? AliasReceiptRef { get; init; }
}

public sealed record GlSourceViewV1(Guid ReceiptId, Guid EventId, string SourceOwner, string EventType, string SourceDocNo,
    string SourceFactId, string SourceLineId, string SourceVersion, DateOnly BusinessDate, string State);

public sealed record GlPlanLegV1(string LegKey, string[] DependsOn, string Applicability, Guid JournalId, Guid ResultId,
    GlSourceAmountV1? Amount, CostPolicyRefV1? RuleRef, CostPolicyRefV1? DecisionRef, CostPolicyRefV1[] EvidenceRefs,
    string? NotApplicableReason, string[] MissingKeys, Guid? NoEffectReceiptId = null);

public sealed record GlEventPlanV1(Guid EventId, long Revision, Guid PeriodId, FinanceScopeV1 Scope,
    CostPolicyRefV1 SourceRef, CostPolicyRefV1? PolicyRef, string Readiness, string State, GlPlanLegV1[] Legs,
    Guid? NoEffectReceiptId, DateTimeOffset FrozenAt,
    FinanceAccountingPolicyInputV1? PolicySnapshot = null, string? SourceBusinessCoreDigest = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GlPrepareCommandV1(Guid CommandId, long ExpectedRevision, Guid SourceReceiptId,
    CostPolicyRefV1 PolicyRef, string Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GlDraftLineV1(Guid LineId, string Side, string OriginalAmount, string? Rate,
    string? Memo, GlDraftAccountEditV1? Account = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GlDraftAccountEditV1(string Kind, string? Locator);

public sealed record GlDraftAccountChoiceV1(string Code, string Name, string Locator);
public sealed record GlDraftAccountViewV1(Guid LineId, string State, string? Code, string? Name);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GlDraftContentV1(DateOnly VoucherDate, string Currency, string Description, GlDraftLineV1[] Lines);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record GlDraftCommandV1(Guid CommandId, long ExpectedRevision, GlDraftContentV1 Draft);

public sealed record GlDraftRevisionV1(Guid JournalId, Guid EventId, long Revision, Guid PeriodId,
    GlDraftContentV1 Draft, Guid[] Makers, string State, DateTimeOffset RecordedAt)
{
    public GlDraftAccountViewV1[] Accounts { get; init; } = [];
}

internal sealed record GlDraftAccountV1(Guid LineId, FinancialSourceRefV1 Reference);
internal sealed record GlStoredDraftV1(GlDraftRevisionV1 Revision, GlDraftAccountV1[] Accounts);

public sealed record GlCommandResultV1(string Kind, Guid CommandId, Guid EventId, Guid? JournalId,
    long Revision, string State)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public GlApprovalCommandIdentityV1? Approval { get; init; }
}

internal static partial class GlSourceWireV1
{
    internal const int OriginalLimit = 1_048_576;
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    internal static OrderPriceCorrectionException Error(string code, int status = 422) => new(code, status);
    internal static OrderPriceCorrectionException Hidden() => Error("NOT_FOUND_OR_NOT_VISIBLE", 404);
    internal static byte[] Bytes(object value) => ApprovalCanonicalV2.Bytes(value);
    internal static string Hash(byte[] bytes) => ApprovalCanonicalV2.Hash(bytes);
    internal static T Read<T>(byte[] original) where T : class => JsonSerializer.Deserialize<T>(original, Json)
        ?? throw new InvalidOperationException("GL 持久原件无法读取。");

    internal static (GlSourceEnvelopeV1 Envelope, byte[] Core) Envelope(byte[] original)
    {
        Ensure(original.Length is > 0 and <= OriginalLimit, "SOURCE_ENVELOPE_INVALID");
        try
        {
            using var document = JsonDocument.Parse(original, new JsonDocumentOptions { MaxDepth = 32 });
            var root = document.RootElement;
            UniqueProperties(root);
            var envelope = root.Deserialize<GlSourceEnvelopeV1>(Json) ?? throw Error("SOURCE_ENVELOPE_INVALID");
            Ensure(envelope.Schema == "gl.source/1.0" && envelope.Coverage == "COMPLETE"
                && envelope.TransportEventId != Guid.Empty
                && root.GetProperty("transportEventId").GetString() == envelope.TransportEventId.ToString("D")
                && root.GetProperty("scope").GetProperty("tenantId").GetString() == envelope.Scope.TenantId.ToString("D")
                && envelope.BusinessDate != default && envelope.SourceDocNo.Length <= 256
                && envelope.SourceLines.Length is > 0 and <= 1000 && envelope.Evidence.Length <= 256
                && envelope.PriorLegResults.Length <= 256 && (envelope.CorrectionOf is null || envelope.SupersedesUnposted is null),
                "SOURCE_ENVELOPE_INVALID");
            Ensure(Key(envelope.Scope.EnvironmentId) && Key(envelope.Scope.LegalEntityKey) && Key(envelope.Scope.LedgerKey)
                && envelope.Scope.TenantId != Guid.Empty && envelope.Scope.Mode is "REAL" or "DEMO"
                && Key(envelope.SourceFactId) && Key(envelope.SourceLineId) && Key(envelope.SourceVersion)
                && Currency(envelope.Currency), "SOURCE_ENVELOPE_INVALID");
            Ensure(Allowed(envelope.ProducerOwner, envelope.EventType), "SOURCE_EVENT_UNSUPPORTED");
            Reference(envelope.SourceRef);
            Ensure(envelope.SourceRef.Owner == envelope.ProducerOwner && envelope.SourceRef.Id == envelope.SourceFactId
                && envelope.SourceRef.Version == envelope.SourceVersion && envelope.SourceRef.Purpose == "SOURCE_FACT",
                "SOURCE_REFERENCE_MISMATCH");
            Reference(envelope.PolicyRef);
            Reference(envelope.SourceContractRef);
            if (envelope.CorrectionOf is not null) Reference(envelope.CorrectionOf);
            if (envelope.SupersedesUnposted is not null) Reference(envelope.SupersedesUnposted);
            foreach (var reference in envelope.PriorLegResults) Reference(reference);
            Ensure(envelope.SourceLines.All(line => line is not null)
                && envelope.SourceLines.Select(line => line.LineId).Distinct(StringComparer.Ordinal).Count() == envelope.SourceLines.Length,
                "SOURCE_LINES_INVALID");
            foreach (var (line, json) in envelope.SourceLines.Zip(root.GetProperty("sourceLines").EnumerateArray()))
            {
                Ensure(Key(line.LineId) && Key(line.Version) && Key(line.OwnershipKey), "SOURCE_LINES_INVALID");
                Reference(line.OriginalRef);
                foreach (var reference in line.ValuationRefs) Reference(reference);
                _ = Number(line.Quantity, 8);
                Amount(line.UnitPrice, envelope.Currency, json.GetProperty("unitPrice"));
                Amount(line.Amount, envelope.Currency, json.GetProperty("amount"));
            }
            Ensure(envelope.Evidence.All(evidence => evidence is not null && Key(evidence.RequirementKey))
                && envelope.Evidence.Select(e => e.RequirementKey).Distinct(StringComparer.Ordinal).Count() == envelope.Evidence.Length,
                "SOURCE_EVIDENCE_INVALID");
            foreach (var item in envelope.Evidence) Reference(item.Reference);
            Ensure(envelope.PayloadDigest == Hash(Excluding(root, false)), "SOURCE_DIGEST_MISMATCH");
            return (envelope, Excluding(root, true));
        }
        catch (JsonException)
        {
            throw Error("SOURCE_ENVELOPE_INVALID", 400);
        }
    }

    private static byte[] Excluding(JsonElement element, bool businessCore) =>
        Bytes(element.EnumerateObject().Where(p => p.Name != "payloadDigest" && (!businessCore || p.Name != "transportEventId"))
            .ToDictionary(p => p.Name, p => p.Value, StringComparer.Ordinal));

    // 源事件拒绝任意字符串。额外专业事件需要按原 Owner 合同显式登记。
    internal static bool Allowed(string owner, string type) => (owner, type) switch
    {
        ("Finance Inventory", "RECEIPT_VALUE" or "COGS" or "INVENTORY_VALUE") => true,
        ("Finance Costing", "COST_SETTLEMENT") => true,
        ("Finance AP", "AP_CLEARING" or "AP_RECOGNITION" or "MATCH_FORWARD" or "MATCH_CORRECTION"
            or "RETURN" or "PAYMENT" or "ALLOCATION" or "REVERSAL" or "REFUND") => true,
        ("Finance AR", "INVOICE" or "RECEIPT" or "ALLOCATION" or "REVERSAL" or "REFUND") => true,
        _ => false,
    };

    internal static void Amount(GlSourceAmountV1 amount, string currency, JsonElement json = default)
    {
        Ensure(amount is not null && amount.Currency == currency, "SOURCE_AMOUNT_INVALID");
        if (amount!.Kind == "KNOWN")
        {
            Ensure(amount.Value is not null && amount.BasisRefs is { Length: > 0 } && amount.MissingKeys is null
                && (json.ValueKind == JsonValueKind.Undefined || !json.TryGetProperty("missingKeys", out _)), "SOURCE_AMOUNT_INVALID");
            _ = Number(amount.Value!, 8);
            foreach (var basis in amount.BasisRefs!) Reference(basis);
            return;
        }
        Ensure(amount.Kind == "MISSING" && amount.Value is null && amount.BasisRefs is null
            && amount.MissingKeys is { Length: > 0 } && amount.MissingKeys.All(Key)
            && (json.ValueKind == JsonValueKind.Undefined || !json.TryGetProperty("value", out _) && !json.TryGetProperty("basisRefs", out _)),
            "SOURCE_AMOUNT_INVALID");
    }

    internal static void Draft(GlDraftCommandV1 command, bool create)
    {
        var draft = command.Draft;
        Ensure(command.CommandId != Guid.Empty && (create ? command.ExpectedRevision == 0 : command.ExpectedRevision > 0)
            && draft is not null && draft.VoucherDate != default && Currency(draft.Currency) && draft.Description is { Length: <= 500 }
            && draft.Lines is { Length: > 0 and <= 500 }, "GL_DRAFT_INVALID");
        var ids = new HashSet<Guid>();
        foreach (var line in draft!.Lines)
        {
            Ensure(line is not null && line.LineId != Guid.Empty && ids.Add(line.LineId)
                && line.Side is "DEBIT" or "CREDIT" && (line.Memo?.Length ?? 0) <= 500, "GL_DRAFT_LINE_INVALID");
            Ensure(Number(line!.OriginalAmount, 8) >= 0 && (line.Rate is null || Number(line.Rate, 12) > 0), "GL_DRAFT_LINE_INVALID");
            if (line.Account is { } edit)
                Ensure(edit.Kind switch
                {
                    "SELECT" or "KEEP" => edit.Locator is { Length: > 0 and <= 4096 },
                    "CLEAR" => edit.Locator is null,
                    _ => false,
                }, "GL_ACCOUNT_SELECTION_INVALID");
        }
    }

    internal static BigInteger Number(string text, int scale)
    {
        Ensure(text is not null && DecimalText().IsMatch(text), "GL_DECIMAL_INVALID");
        var sign = text![0] == '-' ? -1 : 1;
        var parts = text.TrimStart('-').Split('.');
        var fraction = parts.Length == 2 ? parts[1] : "";
        Ensure(parts[0].Length <= 28 - scale && fraction.Length <= scale, "GL_DECIMAL_INVALID");
        return sign * BigInteger.Parse(parts[0] + fraction.PadRight(scale, '0'), CultureInfo.InvariantCulture);
    }

    internal static void Reference(CostPolicyRefV1 reference) =>
        Ensure(reference is not null && Key(reference.Owner) && Key(reference.Id) && Key(reference.Version)
            && Key(reference.Purpose) && reference.Digest is not null && DigestText().IsMatch(reference.Digest), "GL_REFERENCE_INVALID");

    internal static bool Key(string? value) => value is { Length: > 0 and <= 128 }
        && value.Trim().Length == value.Length && value.All(c => !char.IsControl(c));
    internal static bool Currency(string? currency) => currency is { Length: 3 } && currency.All(c => c is >= 'A' and <= 'Z');
    internal static void Ensure(bool condition, string code)
    {
        if (!condition) throw Error(code);
    }

    internal static void UniqueProperties(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in value.EnumerateObject())
            {
                if (!names.Add(property.Name)) throw Error("GL_DUPLICATE_PROPERTY", 400);
                UniqueProperties(property.Value);
            }
        }
        if (value.ValueKind == JsonValueKind.Array)
            foreach (var item in value.EnumerateArray()) UniqueProperties(item);
    }

    [GeneratedRegex(@"^-?(?:0|[1-9][0-9]{0,19})(?:\.[0-9]{1,12})?\z", RegexOptions.CultureInvariant)]
    private static partial Regex DecimalText();

    [GeneratedRegex(@"\A[0-9a-f]{64}\z", RegexOptions.CultureInvariant)]
    private static partial Regex DigestText();
}
