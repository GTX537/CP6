using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Plm;
using CP6.Entity.Contracts.Wire;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Core.Services.Wms;

internal static class SpaceAdoptionWireV1
{
    internal const string SourceOwner = "SPACE-PUB-01", Owner = "WMS-MASTER-01";
    internal static OrderPriceCorrectionException Invalid() => new("SPACE_ADOPTION_INVALID", 400);
    internal static OrderPriceCorrectionException Conflict() => new("SPACE_ADOPTION_CONFLICT", 409);
    internal static OrderPriceCorrectionException Stale() => new("STALE_PREDECESSOR", 412);
    internal static OrderPriceCorrectionException Unproven() => new("SPACE_ADOPTION_UNPROVEN", 503);
    internal static OrderPriceCorrectionException StaleAction() => new("RECOVERY_VERSION_STALE", 412);
    private static OrderPriceCorrectionException TooLarge() => new("SPACE_ADOPTION_TOO_LARGE", 413);
    internal static bool Hash(string? s) => s is { Length: 64 } && s.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    internal static bool Text(string? s, int limit = 100) => s != null && WmsControl.Text(s, limit) && !s.Any(char.IsControl) && s.IsNormalized();
    internal static string Rev(long n) => n.ToString(CultureInfo.InvariantCulture);
    internal static long Number(string s)
        => long.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n >= 0 && Rev(n) == s
            ? n : throw Invalid();
    internal static bool Ref(EngineeringSourceRefV1? value, string owner) =>
        SpaceTargetDefinitionService.ValidReference(value, owner);
    internal static string Slot(SpacePublicationV1 p) => Digest(Encode(new { p.TenantId, p.System, p.Namespace,
        site = p.Site.Id, p.PublicationRef, p.PublicationVersion, target = p.Definition.Id }));
    internal static SpacePublicationEnvelopeV1 Source(SpacePublicationV1 p) => new(p,
        Digest(Encode(p)), Digest(Encode(p.Items)), Digest(Encode(new { p.Definition, p.Members, p.Dependencies, p.Partition })));

    private static readonly JsonSerializerOptions Strict = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true
    };

    internal static (SpacePublicationEnvelopeV1 Envelope, byte[] Raw) Decode(SpaceDeliveryV1 delivery)
    {
        if (delivery == null || delivery.OperationId == Guid.Empty || delivery.PrecheckId == Guid.Empty
            || !Text(delivery.Alias, 160) || !Hash(delivery.RawDigest) || delivery.Parts is not { Length: > 0 } parts)
            throw Invalid();
        using var buffer = new MemoryStream();
        for (var i = 0; i < parts.Length; ++i)
        {
            var part = parts[i];
            if (part?.Bytes is not { Length: > 0 } || part.Ordinal != i + 1 || part.Total != parts.Length)
                throw Conflict();
            if (buffer.Length + part.Bytes.Length > 2097152) throw TooLarge();
            buffer.Write(part.Bytes);
        }
        var raw = buffer.ToArray();
        if (Digest(raw) != delivery.RawDigest) throw Conflict();
        try
        {
            var e = StrictJson.Deserialize<SpacePublicationEnvelopeV1>(raw, Strict) ?? throw Invalid();
            var p = e.Publication;
            if (p.Members.Length > 2000 || p.Items.Length > 2000) throw TooLarge();
            if (p.SchemaVersion != "1" || p.TenantId == Guid.Empty || p.SourceId == Guid.Empty
                || !Text(p.System) || !Text(p.Namespace) || !Text(p.PublicationRef) || !Text(p.PublicationVersion)
                || !Text(p.Layout) || !Text(p.BaseLayout) || Number(p.SourceRevision) == 0
                || p.BaseReceipt == Guid.Empty || (p.BaseLayout == "INITIAL") != (p.BaseReceipt == null)
                || p.Kind is not ("FULL_SNAPSHOT" or "DELTA") || p.Kind == "DELTA" && p.BaseReceipt == null
                || !Ref(p.Site, EngineeringProductValuesV1.SiteOwner) || !Ref(p.Definition, SpaceTargetDefinitionService.DefinitionOwner)
                || !Ref(p.Approval, SourceOwner) || p.Partition != null && !Ref(p.Partition, SourceOwner)
                || !Hash(p.PlanHash) || !Hash(p.ProducerRequestDigest) || !Hash(p.ProducerIntentDigest)
                || p.Members.Length == 0 || p.Members.Contains(Guid.Empty) || p.Members.Distinct().Count() != p.Members.Length
                || p.Dependencies.Length == 0 || p.Dependencies.Any(x => !Text(x, 160))
                || p.Dependencies.Distinct(StringComparer.Ordinal).Count() != p.Dependencies.Length)
                throw Invalid();
            if (e != Source(p)) throw Conflict();
            var members = p.Members.ToHashSet();
            var seen = new HashSet<Guid>();
            foreach (var item in p.Items)
            {
                if (item == null || !members.Contains(item.SourceId) || !seen.Add(item.SourceId)) throw Conflict();
                // 停复用及移除需要单独的生命周期决定，不能用目录变更隐式完成。
                if (item.Action != "UPSERT") throw new OrderPriceCorrectionException("SPACE_ADOPTION_CONTROL_REQUIRED", 422);
                if (!Text(item.Code) || string.IsNullOrWhiteSpace(item.Path) || string.IsNullOrWhiteSpace(item.Attributes))
                    throw Invalid();
                _ = Number(item.Revision);
                using var path = StrictJson.Parse(System.Text.Encoding.UTF8.GetBytes(item.Path));
                using var attributes = StrictJson.Parse(System.Text.Encoding.UTF8.GetBytes(item.Attributes));
                if (path.RootElement.ValueKind is not (JsonValueKind.Array or JsonValueKind.Object)
                    || attributes.RootElement.ValueKind != JsonValueKind.Object) throw Invalid();
            }
            return (e, raw);
        }
        catch (JsonException) { throw Invalid(); }
    }

    internal static string Semantic(SpacePublicationV1 p, SpaceTargetPrecheckV1 cut) =>
        Digest(Encode(new
        {
            version = "wms-intent-v1", p.System, p.Namespace, p.Site, p.PublicationRef, p.PublicationVersion,
            p.SourceId, p.SourceRevision, p.Layout, p.BaseLayout, p.BaseReceipt, p.Definition, p.Approval, p.Partition,
            members = p.Members.Order(), dependencies = p.Dependencies.Order(StringComparer.Ordinal),
            p.Kind, p.Items, p.PlanHash, p.ProducerIntentDigest, cut.WarehouseId, cut.CutDigest, cut.Members
        }));
}
