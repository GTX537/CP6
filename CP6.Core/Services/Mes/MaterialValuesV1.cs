using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Wms;

namespace CP6.Core.Services.Mes;

internal static class MaterialValuesV1
{
    internal const string Mapping = "1.0.0", ReadPermission = "MAT_MRP_BASIS_READ", ViewPermission = "material.read";
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false, AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true,
        NumberHandling = JsonNumberHandling.Strict
    };

    internal static OrderPriceCorrectionException Error(string code, int status = 409) => new(code, status);
    internal static OrderPriceCorrectionException Hidden() => Error("NOT_FOUND", 404);
    internal static OrderPriceCorrectionException Unavailable() => Error("OWNER_CUT_UNAVAILABLE", 503);
    internal static byte[] Bytes<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, Json);
    internal static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    internal static string Digest<T>(T value) => Hash(Bytes(value));
    internal static T Decode<T>(byte[] bytes) where T : class =>
        JsonSerializer.Deserialize<T>(bytes, Json) ?? throw Unavailable();
    internal static bool Equal<T>(T a, T b) => Bytes(a).AsSpan().SequenceEqual(Bytes(b));
    internal static bool Text(string? value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 160 &&
        value.All(c => !char.IsControl(c));
    internal static bool Version(string? value) => long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var n)
        && n > 0 && n.ToString(CultureInfo.InvariantCulture) == value;
    internal static bool Hex(string? value) => value is { Length: 64 } && value.All(c => c is >= 'a' and <= 'f' or >= '0' and <= '9');
    internal static bool Valid(MatRef? r, string? owner = null) =>
        r != null && Text(r.Owner) && Text(r.Id) && Text(r.Version) && (owner == null || r.Owner == owner);
    internal static bool Proof(MatEvidence? e, string? owner = null) =>
        e != null && Valid(e.Ref, owner) && Hex(e.Digest);
    internal static bool Exact(EngineeringSourceRefV1? r, string owner) =>
        r != null && r.Owner == owner && r.Id != Guid.Empty && Text(r.Version) && Hex(r.Digest);
    internal static MatRef Ref(EngineeringSourceRefV1 r) => new(r.Owner, r.Id.ToString("D"), r.Version);
    internal static MatEvidence Evidence(FulfilmentRefV1 r) => new(new(r.Owner, r.Id, r.Version), r.Digest);
    internal static FulfilmentRefV1 Flat(MatEvidence e) => new(e.Ref.Owner, e.Ref.Id, e.Ref.Version, e.Digest);
    internal static MatEvidence BindingProof(MatBinding binding) =>
        new(new("MAT", binding.MaterialObligationId.ToString("D"), binding.TransitionRef.Ref.Version), Digest(binding));
    internal static FulfilmentRefV1 Demand(MatBinding binding) =>
        new("MES_MAT", binding.MaterialObligationId.ToString("D"), binding.TransitionRef.Ref.Version, Digest(binding));
    internal static FulfilmentRefV1 Technical(MaterialLineV1 line) =>
        Flat(new(Ref(line.Plan.Specification), line.Plan.Specification.Digest));
    internal static decimal Number(string? value)
    {
        if (value is not { Length: > 0 and <= 22 } || !Regex.IsMatch(value, @"\A[0-9]{1,13}(\.[0-9]{1,8})?\z",
            RegexOptions.CultureInvariant | RegexOptions.NonBacktracking))
            throw Error("INVALID_QUANTITY", 400);
        return decimal.Parse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
    }
    internal static string Format(decimal value) => value is >= 0 and < 10000000000000m && decimal.Round(value, 8) == value
        ? value.ToString("0.########", CultureInfo.InvariantCulture) : throw Error("INVALID_QUANTITY", 400);
    internal static bool RatioTerm(string? value) => value is { Length: > 0 and <= 1024 } && value[0] != '0' &&
        value.All(c => c is >= '0' and <= '9');

    // 工程原件指定每个库存基准单位对应的材料单位数。精确到最小刻度后仍有余数时不做截断。
    internal static decimal ConvertStock(decimal value, WorkOrderMaterialPlanV1 plan)
    {
        const decimal scale = 100000000m;
        var numerator = BigInteger.Parse(plan.StockNumerator, CultureInfo.InvariantCulture);
        var denominator = BigInteger.Parse(plan.StockDenominator, CultureInfo.InvariantCulture);
        var ticks = BigInteger.DivRem(new BigInteger(value * scale) * numerator, denominator, out var remainder);
        if (!remainder.IsZero || ticks.Sign < 0 || ticks >= BigInteger.Pow(10, 21))
            throw Error("MATERIAL_CONVERSION_UNPROVEN", 409);
        return (decimal)ticks / scale;
    }
    internal static bool ValidScope(MatScope? scope) => scope != null && Text(scope.ScopeId) && Version(scope.ScopeVersion)
        && scope.Ranges is { Length: > 0 and <= 500 } && scope.Ranges.All(r => r != null &&
            Text(r.PortionId) && Number(r.From) < Number(r.To)) && scope.Ranges.GroupBy(r => r.PortionId)
            .All(group => !Overlaps(group.Select(r => (Number(r.From), Number(r.To)))));
    internal static bool Overlaps(IEnumerable<(decimal From, decimal To)> segments)
    {
        decimal end = 0;
        foreach (var range in segments.OrderBy(x => x.From))
        {
            if (range.From < end || range.From >= range.To) return true;
            end = range.To;
        }
        return false;
    }
    internal static bool SameScope(MatScope a, MatScope b) => a.ScopeId == b.ScopeId && a.ScopeVersion == b.ScopeVersion &&
        Canonical(a).SequenceEqual(Canonical(b));
    private static IEnumerable<(string, decimal, decimal)> Canonical(MatScope s) =>
        s.Ranges.Select(r => (r.PortionId, Number(r.From), Number(r.To))).OrderBy(r => r.PortionId, StringComparer.Ordinal)
            .ThenBy(r => r.Item2).ThenBy(r => r.Item3);
    internal static bool Key(string? key) => Text(key) && !key!.Contains('/') && !key.Contains('\\') && key is not "." and not "..";
    internal static void Validate(MaterialReadRequestV1? request)
    {
        if (request is not { Schema: "MAT-MRP-RESIDUAL-READ/1", MappingVersion: Mapping,
                BasisKind: "NET_RESIDUAL" or "GROSS_WITH_EXPLICIT_OFFSETS" } ||
            !Key(request.RequestKey) || !Proof(request.BindingRef) || !Version(request.ExpectedMaterialRevision)
            || !ValidScope(request.RequestedScope) || !ValidCut(request.AsKnownCut))
            throw Error("INVALID_WIRE", 400);
    }
    internal static bool ValidCut(MatEvidence[]? cut) => cut is { Length: > 0 and <= 1024 } && cut.All(p => Proof(p)) &&
        cut.DistinctBy(p => p.Ref).Count() == cut.Length;
}
