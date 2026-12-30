using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;

namespace CP6.Core.Services.Pur;

public sealed record PrNativeRef(string Owner, string Id, string Version);
public sealed record PrNativeDigest(string Algorithm, string CanonicalizationVersion, string Value);
public sealed record PrTechnicalBasis(string ItemKey, PrNativeRef? RevisionRef, string Purpose, string SiteKey,
    string Result, PrNativeRef? EvidenceRef);
public sealed record PrDraftLine(string ClientLineKey, string ItemKey, string Quantity, string UomCode, string? RequiredDate,
    string RequiredDateConstraint, PrTechnicalBasis TechnicalBasis, JsonElement Estimate, PrNativeRef? SuggestedSupplierRef, string Purpose);
internal sealed record PrManualCommand(string Schema, string CommandId, string ManualSubmissionKey, string LegalEntityKey,
    string SiteKey, PrNativeRef? RequesterRef, PrNativeRef? DepartmentRef, string RequestDate, string? Remarks, PrDraftLine[] Lines);
public sealed record PrPeg(PrNativeRef SourceDemandRef, string SourceLineKey, string Quantity, string UomCode, PrNativeRef MappingEvidenceRef);
public sealed record PrPlanIntakeCommand(string Schema, string ConvertRequestId, string PlannedOrderId,
    string PlannedOrderBusinessVersion, string ExpectedSourceRowVersion, PrNativeRef SourceAllocationRef,
    string SourceAllocationRootKey, string AllocationGeneration, string LegalEntityKey, string SiteKey,
    PrNativeRef? RequesterRef, PrNativeRef? DepartmentRef, string RequestDate, string ItemKey, string Purpose,
    string Quantity, string UomCode, string? RequiredDate, string RequiredDateConstraint, PrPeg[] Pegging,
    PrTechnicalBasis TechnicalBasis, JsonElement Estimate, PrNativeRef SourceAuthorizationRef, PrNativeRef PlanHeaderAuthorityRef);
internal sealed record PrAllocationQuery(PrNativeRef SourceAllocationRef, string SourceAllocationRootKey, string AllocationGeneration);
internal sealed class PrFieldConflicts(string[] paths) : Exception("FIELD_INVALID")
{
    internal string[] Paths { get; } = paths;
}

internal static class PrIntakeWire
{
    internal const string Manual = "pur.pr/1.0", PlanSchema = "pur.pr.plan-intake/1.0", Jcs = "PUR-PR-JCS-1", Owner = "Main Procurement";
    internal const string ByAllocationRoute = "/internal/pur/pr/v1/plan-intakes/by-source-allocation";
    internal static readonly JsonSerializerOptions WireJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false, RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true
    };

    internal static OrderPriceCorrectionException Error(string code, int status = 422) => new(code, status);
    internal static void Need(bool valid, string code = "FIELD_INVALID", int status = 422)
    {
        if (!valid) throw Error(code, status);
    }
    internal static T Parse<T>(JsonElement body)
    {
        try { return body.Deserialize<T>(WireJson) ?? throw Error("FIELD_INVALID", 400); }
        catch (JsonException) { throw Error("FIELD_INVALID", 400); }
    }
    internal static JsonElement Element<T>(T value) => JsonSerializer.SerializeToElement(value, WireJson);
    internal static string Text<T>(T value) => JsonSerializer.Serialize(value, WireJson);
    internal static byte[] Raw(JsonElement body) => Encoding.UTF8.GetBytes(body.GetRawText());
    internal static string Key(string? value)
    {
        Need(value is { Length: > 0 and <= 128 } && value == value.Trim() && value.IsNormalized() && !value.Any(char.IsControl));
        return value!;
    }
    internal static Guid Id(string value)
    {
        Need(Guid.TryParseExact(value, "D", out var id) && id != Guid.Empty && id.ToString("D") == value);
        return id;
    }
    private static void Ref(PrNativeRef? r)
    {
        if (r == null) return;
        Key(r.Owner); Key(r.Id); Key(r.Version);
    }
    internal static decimal Quantity(string text)
    {
        Need(Regex.IsMatch(text, @"^(0|[1-9][0-9]{0,12})(\.[0-9]{1,8})?\z", RegexOptions.CultureInvariant));
        var value = decimal.Parse(text, CultureInfo.InvariantCulture);
        Need(value > 0);
        return value;
    }
    private static void Uom(string uom) => Need(Regex.IsMatch(uom, @"^[A-Z0-9._-]{1,16}\z"));
    private static void Day(string value) => Need(DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _));

    internal static PrManualCommand ManualRequest(JsonElement body)
    {
        var c = Parse<PrManualCommand>(body);
        Need(c.Schema == Manual && c.Lines is { Length: > 0 and <= 500 } && c.Remarks?.Length is not > 500);
        Id(c.CommandId); Key(c.ManualSubmissionKey); Key(c.LegalEntityKey); Key(c.SiteKey); Day(c.RequestDate);
        Ref(c.RequesterRef); Ref(c.DepartmentRef);
        var keys = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < c.Lines.Length; i++)
        {
            var line = c.Lines[i];
            Need(line != null && keys.Add(Key(line.ClientLineKey)));
            ValidateLine(line!, c.SiteKey, $"lines[{i}].");
        }
        return c;
    }
    internal static PrPlanIntakeCommand PlanRequest(JsonElement body)
    {
        var c = Parse<PrPlanIntakeCommand>(body);
        Need(c.Schema == PlanSchema && c.Pegging is { Length: > 0 and <= 1000 });
        Id(c.ConvertRequestId); Id(c.PlannedOrderId); Key(c.PlannedOrderBusinessVersion); Key(c.SourceAllocationRootKey);
        Need(long.TryParse(c.AllocationGeneration, NumberStyles.None, CultureInfo.InvariantCulture, out var g)
            && g > 0 && g.ToString(CultureInfo.InvariantCulture) == c.AllocationGeneration);
        Span<byte> token = stackalloc byte[8];
        Need(Convert.TryFromBase64String(c.ExpectedSourceRowVersion, token, out var length) && length == 8
            && Convert.ToBase64String(token) == c.ExpectedSourceRowVersion);
        Key(c.LegalEntityKey); Key(c.SiteKey); Day(c.RequestDate);
        Ref(c.SourceAllocationRef); Ref(c.SourceAuthorizationRef); Ref(c.PlanHeaderAuthorityRef); Ref(c.RequesterRef); Ref(c.DepartmentRef);
        ValidateLine(PlanLine(c), c.SiteKey, "");
        Need(c.TechnicalBasis.Result is "APPLICABLE" or "NOT_APPLICABLE_WITH_BASIS","TECHNICAL_BASIS_UNRESOLVED");
        var obligations = new HashSet<(PrNativeRef, string)>();
        foreach (var peg in c.Pegging)
        {
            Need(peg != null && peg.SourceDemandRef != null && peg.MappingEvidenceRef != null);
            Ref(peg!.SourceDemandRef); Ref(peg.MappingEvidenceRef);
            Need(obligations.Add((peg.SourceDemandRef!, Key(peg.SourceLineKey)))); Quantity(peg.Quantity); Uom(peg.UomCode);
        }
        return c;
    }
    internal static PrDraftLine PlanLine(PrPlanIntakeCommand c) => new(c.SourceAllocationRootKey, c.ItemKey, c.Quantity,
        c.UomCode, c.RequiredDate, c.RequiredDateConstraint, c.TechnicalBasis, c.Estimate, null, c.Purpose);

    internal static void ValidateLine(PrDraftLine line, string site, string path)
    {
        Key(line.ItemKey); Key(line.Purpose); Need(line.ItemKey.Length <= 40 && line.Purpose.Length <= 100);
        Quantity(line.Quantity); Uom(line.UomCode); Ref(line.SuggestedSupplierRef);
        if (line.RequiredDate != null) Day(line.RequiredDate);
        Need(line.RequiredDateConstraint switch
        {
            "NONE" => line.RequiredDate == null, "HARD" or "REQUESTED" => line.RequiredDate != null, "UNKNOWN" => true, _ => false
        });
        var t = line.TechnicalBasis;
        var mismatches = new List<string>();
        if (t.ItemKey != line.ItemKey) mismatches.AddRange([path+"itemKey",path+"technicalBasis.itemKey"]);
        if (t.SiteKey != site) mismatches.AddRange(["siteKey",path+"technicalBasis.siteKey"]);
        if (t.Purpose != line.Purpose) mismatches.AddRange([path+"purpose",path+"technicalBasis.purpose"]);
        if (mismatches.Count > 0) throw new OrderPriceCorrectionException("FIELD_INVALID",422,new PrFieldConflicts(mismatches.ToArray()));
        Need(t.Result switch { "APPLICABLE" => t.RevisionRef != null && t.EvidenceRef != null,
            "NOT_APPLICABLE_WITH_BASIS" or "BLOCKED" => t.EvidenceRef != null, "UNKNOWN" => t.EvidenceRef == null, _ => false },
            "TECHNICAL_BASIS_UNRESOLVED");
        Ref(t.RevisionRef); Ref(t.EvidenceRef);
        Need(line.Estimate.ValueKind == JsonValueKind.Object && line.Estimate.TryGetProperty("kind", out _));
        switch (line.Estimate.GetProperty("kind").ValueKind == JsonValueKind.String ? line.Estimate.GetProperty("kind").GetString() : null)
        {
            case "UNKNOWN": Key(Parse<UnknownEstimate>(line.Estimate).ReasonCode); break;
            case "NOT_APPLICABLE_WITH_BASIS": Ref(Parse<AbsentEstimate>(line.Estimate).BasisRef); break;
            case "KNOWN":
                var e = Parse<KnownEstimate>(line.Estimate);
                Need(Regex.IsMatch(e.Amount, @"^(0|[1-9][0-9]{0,14})(\.[0-9]{1,4})?\z")
                    && Regex.IsMatch(e.CurrencyCode, @"^[A-Z]{3,8}\z") && DateTimeOffset.TryParseExact(e.AsOf,
                    ["yyyy-MM-dd'T'HH:mm:ss'Z'", "yyyy-MM-dd'T'HH:mm:ss.fff'Z'"], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out _));
                Uom(e.PriceUom); Ref(e.BasisRef); break;
            default: throw Error("FIELD_INVALID");
        }
    }
    private sealed record UnknownEstimate(string Kind, string ReasonCode);
    private sealed record AbsentEstimate(string Kind, PrNativeRef BasisRef);
    private sealed record KnownEstimate(string Kind, string Amount, string CurrencyCode, string PriceUom, PrNativeRef BasisRef, string AsOf);

    // 原生摘要按 UTF-8 规范 JSON；不把有效 Unicode 标量转成代理对转义或改变业务数字字符串。
    internal static byte[] Canonical(JsonElement element)
    {
        var result = new StringBuilder();
        Write(element);
        return Encoding.UTF8.GetBytes(result.ToString());
        void Write(JsonElement v)
        {
            switch (v.ValueKind)
            {
                case JsonValueKind.Object:
                    result.Append('{');
                    var first = true;
                    foreach (var p in v.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                    {
                        if (!first) result.Append(',');
                        first = false; Quote(p.Name); result.Append(':'); Write(p.Value);
                    }
                    result.Append('}'); break;
                case JsonValueKind.Array:
                    result.Append('[');
                    var separator = false;
                    foreach (var item in v.EnumerateArray()) { if (separator) result.Append(','); separator = true; Write(item); }
                    result.Append(']'); break;
                case JsonValueKind.String: Quote(v.GetString()!); break;
                default: result.Append(v.GetRawText()); break;
            }
        }
        void Quote(string value)
        {
            result.Append('"');
            foreach (var ch in value)
            {
                switch (ch)
                {
                    case '"': result.Append("\\\""); break;
                    case '\\': result.Append("\\\\"); break;
                    case '\b': result.Append("\\b"); break;
                    case '\f': result.Append("\\f"); break;
                    case '\n': result.Append("\\n"); break;
                    case '\r': result.Append("\\r"); break;
                    case '\t': result.Append("\\t"); break;
                    default: if (ch < 0x20) result.Append("\\u").Append(((int)ch).ToString("x4")); else result.Append(ch); break;
                }
            }
            result.Append('"');
        }
    }
    internal static PrNativeDigest Digest(byte[] canonical) => new("sha256", Jcs, MainOwnerOperationJournalV1.Digest(canonical));
    internal static string Now(DateTimeOffset instant) => instant.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
}
