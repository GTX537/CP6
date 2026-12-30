using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Wms;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Core.Services.Space;

// 这些材料只能从同一决定事务取得。序列化不验证批准效力，也不签发批准。
internal sealed record PublicationEnvelopeInput(PublicationReservation Identity, EngineeringSourceRefV1 Approval,
    string SourceRevision, string ContextRef, string PreviewDigest, string Reason);

internal sealed record PublicationWireImage(SpacePublicationEnvelopeV1 Envelope, byte[] Raw, string RawSha)
{
    internal string WireVersion => "1";
    internal string RawAlgorithm => "SHA-256";
    internal string ContentVersion => "SpaceAdoptionWireV1.Source/1";
    internal string ManifestVersion => "SpaceAdoptionWireV1.Source.Items/1";
    internal string MemberVersion => "SpaceAdoptionWireV1.Source.Members/1";
    internal string ProducerRequestVersion => PublicationWire.RequestVersion;
    internal string ProducerIntentVersion => PublicationWire.IntentVersion;
}

internal static class PublicationWire
{
    internal const int MaxItems = 2000;
    internal const int MaxBytes = 2 * 1024 * 1024;
    internal const string SystemName = "CP6.Space", Namespace = "space-location-publication";
    internal const string RequestVersion = "space-producer-request-v1", IntentVersion = "space-producer-intent-v1";
    private static OrderPriceCorrectionException TooLarge() => new("SPACE_ADOPTION_TOO_LARGE", 413);

    // 未预留或未批准时只能给出已知字段的字节下界，不构造替代批准。最终限制以完整线字节为准。
    internal static int MinimumBytes(PublicationManifest candidate) =>
        JsonSerializer.SerializeToUtf8Bytes(new
        {
            publication = new
            {
                schemaVersion = "1", candidate.Design.TenantId, system = SystemName, @namespace = Namespace,
                candidate.Definition.Site, layout = candidate.Design.VersionId.ToString("D"),
                baseLayout = candidate.Base?.Layout ?? "INITIAL", baseReceipt = candidate.Base?.Receipt.Id,
                candidate.Definition.Definition, partition = (EngineeringSourceRefV1?)null,
                members = candidate.Definition.MemberIds, candidate.Dependencies, candidate.Design.Kind,
                candidate.Items, candidate.Design.PlanHash
            },
            candidate.ManifestDigest, candidate.MemberManifestDigest
        }, JsonSerializerOptions.Web).Length;

    internal static PublicationWireImage Write(SpacePublicationV1 publication, Guid precheck)
    {
        if (publication.Members.Length > MaxItems || publication.Items.Length > MaxItems) throw TooLarge();
        var envelope = SpaceAdoptionWireV1.Source(publication);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(envelope, JsonSerializerOptions.Web);
        if (bytes.Length > MaxBytes) throw TooLarge();
        // 只在内存中回读整份线型。没有运输命令、分批持久化或接收端副作用。
        var result = Read(new(publication.SourceId, precheck, publication.PublicationRef, Digest(bytes), [new(1, 1, bytes)]));
        if (!result.Raw.AsSpan().SequenceEqual(bytes) || !Encode(result.Envelope).AsSpan().SequenceEqual(Encode(envelope)))
            throw SpaceAdoptionWireV1.Conflict();
        return result;
    }

    internal static PublicationWireImage Read(SpaceDeliveryV1 delivery)
    {
        var (envelope, raw) = SpaceAdoptionWireV1.Decode(delivery);
        // 接收端还兼容旧版零号。新源线型只允许规范的正十进制字符串。
        if (envelope.Publication.Items.Any(x => SpaceAdoptionWireV1.Number(x.Revision) == 0))
            throw SpaceAdoptionWireV1.Invalid();
        return new(envelope, raw, Digest(raw));
    }
}

internal sealed partial class PublicationManifest
{
    internal PublicationWireImage Render(PublicationEnvelopeInput input)
    {
        var identity = input.Identity;
        if (identity.Abandoned || identity.VersionId != Design.VersionId || identity.PublicationId == Guid.Empty ||
            identity.ReservationRef == Guid.Empty || !SpaceAdoptionWireV1.Text(identity.ReservationVersion) ||
            !SpaceAdoptionWireV1.Hash(input.ContextRef) || !SpaceAdoptionWireV1.Hash(input.PreviewDigest) ||
            string.IsNullOrWhiteSpace(input.Reason) || input.Reason.Length > 1000 ||
            !SpaceAdoptionWireV1.Ref(input.Approval, SpaceAdoptionWireV1.SourceOwner))
            throw SpaceAdoptionWireV1.Invalid();
        var (request, intent) = ProducerDigests(input);
        var publication = new SpacePublicationV1("1", Design.TenantId, PublicationWire.SystemName, PublicationWire.Namespace,
            Definition.Site, identity.PublicationId, identity.PublicationRef, identity.PublicationVersion,
            input.SourceRevision, Design.VersionId.ToString("D"), Base?.Layout ?? "INITIAL", Base?.Receipt.Id,
            Definition.Definition, input.Approval, null, Definition.MemberIds, Dependencies, Design.Kind, Items,
            Design.PlanHash!, request, intent);
        var result = PublicationWire.Write(publication, Cut.OperationId);
        if (result.Envelope.ManifestDigest != ManifestDigest || result.Envelope.MemberManifestDigest != MemberManifestDigest ||
            Digest(Snapshot()) != SnapshotDigest) throw SpaceAdoptionWireV1.Conflict();
        return result;
    }

    // 重核原生产者摘要时不重绘信封。技术前检操作号只属于原请求，意图只绑定准确截点和决定。
    internal (string Request, string Intent) ProducerDigests(PublicationEnvelopeInput input)
    {
        var identity = input.Identity;
        var request = Digest(Encode(new { version = PublicationWire.RequestVersion, input, SnapshotDigest }));
        var intent = Digest(Encode(new { version = PublicationWire.IntentVersion, identity, input.Approval,
            input.SourceRevision, Design, Definition, Cut.CutDigest, Cut.Members, WarehouseCode, Bindings, Base,
            ManifestDigest, MemberManifestDigest }));
        return (request, intent);
    }
}
