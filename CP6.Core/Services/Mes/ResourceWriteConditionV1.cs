using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using CP6.Core.Services.Erp;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;

namespace CP6.Core.Services.Mes;

internal sealed record ResourceEffectWitnessV1(string PlanRevision, int? SegmentOrdinal, string? Lifecycle, string? State = null);
internal sealed record ResourceAssignmentWitnessV1(string State, string? PlanRevision = null, int? SegmentOrdinal = null,
    Guid? WorkCenterId = null, Guid? SiteId = null);
internal sealed record ResourceWorkCenterWitnessV1(string State, Guid? ResourceId = null, string? EffectPlanRevision = null,
    int? SegmentOrdinal = null, string? Lifecycle = null);

internal sealed record ResourceWriteConditionV1(Guid TenantId, Guid ActorId, Guid ResourceId, string RowVersionBase64,
    string MasterRevision, string CapabilityRevision, string AssignmentPlanRevision, string EffectPlanRevision,
    string AuthorizationVersion, ResourceEffectWitnessV1 ResourceEffect, ResourceAssignmentWitnessV1 AssignmentAtNow,
    ResourceWorkCenterWitnessV1 WorkCenterEffect)
{
    private static readonly JsonSerializerOptions CanonicalJson = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    internal byte[] Encode() => JsonSerializer.SerializeToUtf8Bytes(new
    {
        Schema = "RES-WRITE-1",
        TenantId,
        ActorId,
        ActorType = "USER",
        ResourceId,
        RowVersionBase64,
        MasterRevision,
        CapabilityRevision,
        AssignmentPlanRevision,
        EffectPlanRevision,
        AuthorizationVersion,
        ResourceEffect,
        AssignmentAtNow,
        WorkCenterEffect
    }, CanonicalJson);
}

internal sealed class ResourceWriteSigningV1
{
    private const string Format = "rwt1";
    private readonly Func<string?> currentKey;
    private readonly Func<string, byte[]?> loadKey;

    internal ResourceWriteSigningV1(IConfiguration options)
    {
        var section = options.GetSection("Security:ResourceWrite");
        currentKey = () => section["ActiveKeyId"];
        loadKey = kid =>
        {
            var encoded = section.GetSection("Keys")[kid];
            if (string.IsNullOrEmpty(encoded)) return null;
            try { return Convert.FromBase64String(encoded); }
            catch (FormatException) { throw SigningUnavailable(); }
        };
    }

    internal ResourceWriteSigningV1(string activeKeyId, IReadOnlyDictionary<string, byte[]> keys)
    {
        currentKey = () => activeKeyId;
        loadKey = kid => keys.GetValueOrDefault(kid)?.ToArray();
    }

    internal string Issue(ResourceWriteConditionV1 authority)
    {
        var kid = currentKey();
        if (kid is null || !ValidKeyId(kid))
            throw SigningUnavailable();
        var mac = Mac(kid, authority) ?? throw SigningUnavailable();
        return $"{Format}.{kid}.{WebEncoders.Base64UrlEncode(mac)}";
    }

    internal void Require(string? supplied, ResourceWriteConditionV1 authority)
    {
        if (supplied is null)
            throw new OrderPriceCorrectionException("WRITE_TOKEN_REQUIRED", 428);
        if (supplied.Length is < 50 or > 65)
            throw BadFormat();
        var parts = supplied.Split('.');
        if (parts.Length != 3 || parts[0] != Format || !ValidKeyId(parts[1])
            || parts[2].Length != 43 || !parts[2].All(UrlCharacter))
            throw BadFormat();
        var suppliedMac = WebEncoders.Base64UrlDecode(parts[2]);
        if (suppliedMac.Length != 32 || WebEncoders.Base64UrlEncode(suppliedMac) != parts[2])
            throw BadFormat();
        var expectedMac = Mac(parts[1], authority);
        if (expectedMac is null || !CryptographicOperations.FixedTimeEquals(expectedMac, suppliedMac))
            throw new OrderPriceCorrectionException("RESOURCE_CONDITION_CHANGED", 412);
    }

    private byte[]? Mac(string kid, ResourceWriteConditionV1 authority)
    {
        var key = loadKey(kid);
        if (key is null) return null;
        try
        {
            if (key.Length < 32) throw SigningUnavailable();
            return HMACSHA256.HashData(key, authority.Encode());
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    private static bool ValidKeyId(string value) => value.Length is > 0 and <= 16 && value.All(UrlCharacter);

    private static bool UrlCharacter(char letter) =>
        letter is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '_' or '-';

    private static OrderPriceCorrectionException BadFormat() => new("WRITE_TOKEN_INVALID", 400);

    private static OrderPriceCorrectionException SigningUnavailable() => new("RESOURCE_WRITE_SIGNING_UNAVAILABLE", 503);
}
