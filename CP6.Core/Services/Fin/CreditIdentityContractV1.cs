using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CP6.Core.Services.Erp;

namespace CP6.Core.Services.Fin;

public sealed record CreditScopeV1(string TenantId, string LegalEntityId, string LedgerId, string EnvironmentId, string Mode);
public sealed record CreditRefV1(string Owner, string Type, string Id, string Version, string Purpose, string Digest);
public sealed record CreditIdentityProofV1(string Owner, string Id, string Version, string Digest, string Contract);
public sealed record CreditIdentityAliasV1(string Axis, string Source, string Target, CreditIdentityProofV1 Assignment);

public sealed record CreditScopeBindingBodyV1(Guid BindingId, string Revision, string State, CreditScopeV1 Source,
    FinanceScopeV1 Target, CreditIdentityAliasV1[] Aliases, CreditIdentityProofV1 SourceAuthority,
    CreditIdentityProofV1 TargetAuthority, string ValidFrom, CreditIdentityProofV1? Predecessor)
{
    public string Contract => CreditIdentityWireV1.ScopeContract;
}

public sealed record CreditScopeBindingV1(CreditScopeBindingBodyV1 Body, string Digest);

public sealed record CreditRefBindingBodyV1(Guid BindingId, string Revision, CreditIdentityProofV1 ScopeBinding,
    CreditRefV1 Original, string OriginalWireUtf8Base64, string OriginalWireDigest, CreditIdentityProofV1 OriginalContentProof,
    string ConsumerContract, string AllowedType, string AllowedPurpose, string AdapterId, string AdapterVersion,
    string AdapterPurpose, CreditIdentityAliasV1[] Aliases)
{
    public string Contract => CreditIdentityWireV1.RefContract;
    public string AdapterOwner => CreditIdentityWireV1.AdapterOwner;
    public string AccountingAuthority => "NONE";
}

public sealed record CreditGlRefV1(string Owner, string Id, string Version, string Digest, string Purpose);
public sealed record CreditRefBindingV1(CreditRefBindingBodyV1 Body, string Digest, CreditGlRefV1 Target);

public sealed record CreditBindingUseV1(CreditIdentityProofV1 ScopeBinding, CreditIdentityProofV1 RefBinding,
    string OperationKey, string RequestDigest, CreditScopeV1 SourceScope, FinanceScopeV1 TargetScope,
    CreditRefV1 SourceRef, CreditGlRefV1 TargetRef, CreditIdentityProofV1 Receipt)
{
    public string Contract => CreditIdentityWireV1.UseContract;
    public string Purpose => "IDENTITY_ADAPTATION_ONLY";
}

internal static class CreditIdentityWireV1
{
    internal const string ScopeContract = "FIN-CREDIT-GL-SCOPE-BINDING/1";
    internal const string RefContract = "FIN-CREDIT-GL-REF-BINDING/1";
    internal const string UseContract = "FIN-CREDIT-GL-BINDING-USE/1";
    internal const string AdapterOwner = "CP6-CREDIT-GL-BINDING";
    private const string UtcPattern = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";
    private static readonly UTF8Encoding Utf8 = new(false, true);
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true
    };

    internal static OrderPriceCorrectionException Error(string code, int status = 422) => new(code, status);
    internal static void Require([DoesNotReturnIf(false)] bool condition, string code = "REFERENCE_PROOF_INVALID")
    {
        if (!condition) throw Error(code);
    }

    internal static bool Id(string? value, int limit = 200)
    {
        if (value is null || value.Length == 0 || value.Length > 2 * limit) return false;
        try { _ = Utf8.GetByteCount(value); }
        catch (EncoderFallbackException) { return false; }
        return value.EnumerateRunes().Count() <= limit;
    }

    internal static bool Key(string? value, int limit = 160) => Id(value, limit) && !value!.EnumerateRunes().Any(Rune.IsControl);
    internal static bool GlKey(string? value) => Key(value, 128);
    internal static bool HashText(string? value) => value is { Length: 64 }
        && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    internal static bool Digits(string? value) => value is { Length: > 0 } && value.All(char.IsAsciiDigit)
        && (value.Length == 1 || value[0] != '0');
    internal static bool Seq(string? value) => Digits(value)
        && long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0;
    internal static bool Proof(CreditIdentityProofV1? proof) => proof is not null && Key(proof.Owner)
        && Key(proof.Id) && Seq(proof.Version) && HashText(proof.Digest) && Key(proof.Contract);
    internal static bool Ref(CreditRefV1? reference) => reference is not null && Id(reference.Owner) && Id(reference.Type)
        && Id(reference.Id) && Id(reference.Version) && Id(reference.Purpose) && HashText(reference.Digest);
    internal static bool Scope([NotNullWhen(true)] CreditScopeV1? source) => source is not null
        && Id(source.TenantId) && Id(source.LegalEntityId) && Id(source.LedgerId) && Id(source.EnvironmentId)
        && source.Mode is "PRODUCTION" or "SIMULATION";

    internal static bool Utc(string? value, out DateTimeOffset instant) =>
        DateTimeOffset.TryParseExact(value, UtcPattern, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out instant);
    internal static string UtcText(DateTimeOffset instant) => instant.ToUniversalTime().ToString(UtcPattern, CultureInfo.InvariantCulture);

    internal static CreditIdentityProofV1 ProofFor(CreditScopeBindingV1 binding) =>
        new(AdapterOwner, binding.Body.BindingId.ToString("D"), binding.Body.Revision, binding.Digest, ScopeContract);
    internal static CreditIdentityProofV1 ProofFor(CreditRefBindingV1 binding) =>
        new(AdapterOwner, binding.Body.BindingId.ToString("D"), binding.Body.Revision, binding.Digest, RefContract);

    internal static void Validate(CreditScopeBindingV1 binding)
    {
        var b = binding.Body;
        Require(b is not null && Scope(b.Source) && b.Target is not null && b.BindingId != Guid.Empty && Seq(b.Revision)
            && b.State is "ACTIVE" or "RETIRED" && Utc(b.ValidFrom, out _)
            && b.Target.TenantId != Guid.Empty && GlKey(b.Target.LegalEntityKey) && GlKey(b.Target.LedgerKey)
            && GlKey(b.Target.EnvironmentId) && b.Target.Mode == (b.Source.Mode == "PRODUCTION" ? "REAL" : "DEMO")
            && Proof(b.SourceAuthority) && Proof(b.TargetAuthority) && (b.Predecessor is null || Proof(b.Predecessor))
            && b.Aliases is { Length: 4 });
        var axes = new Dictionary<string, (string Source, string Target)>(StringComparer.Ordinal)
        {
            ["TENANT"] = (b.Source.TenantId, b.Target.TenantId.ToString("D")),
            ["ENVIRONMENT"] = (b.Source.EnvironmentId, b.Target.EnvironmentId),
            ["LEGAL_ENTITY"] = (b.Source.LegalEntityId, b.Target.LegalEntityKey),
            ["LEDGER"] = (b.Source.LedgerId, b.Target.LedgerKey)
        };
        foreach (var alias in b.Aliases)
            Require(alias is not null && axes.Remove(alias.Axis, out var axis)
                && axis == (alias.Source, alias.Target) && Proof(alias.Assignment));

        Require(binding.Digest == Digest(ScopeContract, b));
    }

    internal static byte[] Validate(CreditRefBindingV1 binding, CreditScopeBindingV1 scope)
    {
        var b = binding.Body;
        Require(b is not null && b.BindingId != Guid.Empty && Seq(b.Revision) && b.ScopeBinding == ProofFor(scope)
            && Ref(b.Original) && Proof(b.OriginalContentProof) && b.Original.Digest == b.OriginalContentProof.Digest
            && b.Original.Type == b.AllowedType && b.Original.Purpose == b.AllowedPurpose
            && GlKey(b.ConsumerContract) && GlKey(b.AdapterId) && GlKey(b.AdapterVersion) && GlKey(b.AdapterPurpose)
            && b.Aliases is { Length: <= 5 } && b.OriginalWireUtf8Base64 is { Length: > 0 and <= 65536 });
        byte[] raw;
        try
        {
            raw = Convert.FromBase64String(b.OriginalWireUtf8Base64);
            Require(Convert.ToBase64String(raw) == b.OriginalWireUtf8Base64 && Hash(raw) == b.OriginalWireDigest);
            using var document = JsonDocument.Parse(Utf8.GetString(raw));
            Require(document.RootElement.ValueKind == JsonValueKind.Object);
            var names = document.RootElement.EnumerateObject().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
            Require(names.Count == 6 && document.RootElement.EnumerateObject().Count() == names.Count);
            Require(document.RootElement.Deserialize<CreditRefV1>(Json) == b.Original);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or DecoderFallbackException or InvalidOperationException)
        {
            throw Error("REFERENCE_PROOF_INVALID");
        }

        var axes = new Dictionary<string, (string Source, string? Target)>(StringComparer.Ordinal)
        {
            ["REF_OWNER"] = (b.Original.Owner, null), ["REF_TYPE"] = (b.Original.Type, null),
            ["REF_ID"] = (b.Original.Id, b.AdapterId), ["REF_VERSION"] = (b.Original.Version, b.AdapterVersion),
            ["REF_PURPOSE"] = (b.Original.Purpose, b.AdapterPurpose)
        };
        foreach (var alias in b.Aliases)
            Require(alias is not null && axes.Remove(alias.Axis, out var axis) && axis.Source == alias.Source
                && (axis.Target is null || axis.Target == alias.Target) && GlKey(alias.Target) && Proof(alias.Assignment));

        Require(binding.Digest == Digest(RefContract, b)
            && binding.Target == new CreditGlRefV1(AdapterOwner, b.AdapterId, b.AdapterVersion, binding.Digest, b.AdapterPurpose));
        return raw;
    }

    internal static T Read<T>(byte[] bytes) where T : class =>
        JsonSerializer.Deserialize<T>(bytes, Json) ?? throw new InvalidOperationException("信用原件为空。");

    internal static string Hash(byte[] bytes) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));
    internal static string Digest(string domain, object value) => Hash([.. Utf8.GetBytes(domain + "\0"), .. Bytes(value)]);

    // 财务补充合同用无规范化的 JCS 原值。Credit 政策原合同单独使用 NFC。
    internal static byte[] Bytes(object value, bool normalize = false)
    {
        var builder = new StringBuilder();
        Write(JsonSerializer.SerializeToElement(value, Json));
        return Utf8.GetBytes(builder.ToString());

        void Write(JsonElement element)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Object:
                    builder.Append('{');
                    var first = true;
                    foreach (var property in element.EnumerateObject().OrderBy(property => property.Name, StringComparer.Ordinal))
                    {
                        if (!first) builder.Append(',');
                        first = false;
                        Quote(property.Name);
                        builder.Append(':');
                        Write(property.Value);
                    }
                    builder.Append('}');
                    break;
                case JsonValueKind.Array:
                    builder.Append('[');
                    for (var index = 0; index < element.GetArrayLength(); index++)
                    {
                        if (index != 0) builder.Append(',');
                        Write(element[index]);
                    }
                    builder.Append(']');
                    break;
                case JsonValueKind.String:
                    var text = element.GetString()!;
                    Quote(normalize ? text.Normalize() : text);
                    break;
                default:
                    builder.Append(element.GetRawText());
                    break;
            }
        }

        void Quote(string text)
        {
            builder.Append('"');
            foreach (var c in text)
            {
                switch (c)
                {
                    case '"': builder.Append("\\\""); break;
                    case '\\': builder.Append("\\\\"); break;
                    case '\b': builder.Append("\\b"); break;
                    case '\t': builder.Append("\\t"); break;
                    case '\n': builder.Append("\\n"); break;
                    case '\f': builder.Append("\\f"); break;
                    case '\r': builder.Append("\\r"); break;
                    case < ' ': builder.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture)); break;
                    default: builder.Append(c); break;
                }
            }
            builder.Append('"');
        }
    }
}
