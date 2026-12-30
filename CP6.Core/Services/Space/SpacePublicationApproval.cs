using System.Data.Common;
using System.Globalization;
using System.Text.Json.Serialization;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Wms;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Core.Services.Space;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PublicationDecisionRef(string Owner, Guid Id, string Version, string Digest);

public sealed record PublicationFrontier(long Revision, Guid? PublicationId);
public sealed record PublicationPredecessor(Guid TargetId, string DefinitionVersion, string DefinitionDigest,
    string CutDigest, string Layout, Guid? ReceiptId, string? ReceiptVersion, string? ReceiptDigest);
public sealed record PublicationApprovalBinding(Guid TenantId, Guid SiteId, Guid ModelId, PublicationReservation Identity,
    string ContextRef, string PreviewDigest, string SourceIntentDigest, PublicationFrontier Frontier,
    PublicationPredecessor[] Targets);
public sealed record PublicationApproval(string Issuer, PublicationDecisionRef Decision, string Audience,
    PublicationApprovalBinding Binding, string CommitProof, string CommittedXact,
    DateTimeOffset ValidFrom, DateTimeOffset ExpiresAt, bool Revoked);

// 签发方实现必须持有本地已提交原件与撤销围栏直到外层提交。禁止联网、写入批准或自行提交。
public interface IPublicationApprovalSource
{
    Task<PublicationApproval?> HoldAsync(DbTransaction transaction, Guid tenant,
        PublicationDecisionRef decision, CancellationToken ct);
}

public sealed class UnavailablePublicationApprovalSource : IPublicationApprovalSource
{
    public Task<PublicationApproval?> HoldAsync(DbTransaction transaction, Guid tenant,
        PublicationDecisionRef decision, CancellationToken ct) =>
        throw new OrderPriceCorrectionException("SOURCE_APPROVAL_UNAVAILABLE", 503);
}

public sealed partial class SpacePublicationParticipant
{
    public async Task<PublicationFrontier> FrontierAsync(Guid model, CancellationToken ct)
    {
        var row = await db.Database.SqlQuery<FrontierRow>($"""
            SELECT source_revision AS "Revision",publication_id AS "PublicationId",
                recorded_xact IS DISTINCT FROM pg_current_xact_id_if_assigned() AS "Committed"
            FROM cp6_space_publication_v1.seals WHERE tenant_id={Tenant} AND model_id={model}
            ORDER BY source_revision DESC LIMIT 1
            """).SingleOrDefaultAsync(ct);
        if (row == null) return new(0, null);
        if (!row.Committed || row.Revision == long.MaxValue) throw Unknown();
        return new(row.Revision, row.PublicationId);
    }

    private sealed record FrontierRow(long Revision, Guid PublicationId, bool Committed);

    public static string ContextRef(Guid tenant, PublicationReservation identity, string digest) =>
        Digest(Encode(new { format = "space-freeze-context-v1", TenantId = tenant, identity,
            target = TargetKey(identity.VersionId), expectedDigest = digest }));

    public static PublicationApprovalBinding? ApprovalBinding(PublicationEvidence evidence, PublicationReservation identity,
        string previewDigest, PublicationFrontier frontier)
    {
        if (evidence.Candidate is not { } manifest) return null;
        var design = manifest.Design;
        var definition = manifest.Definition.Definition;
        var receipt = manifest.Base?.Receipt;
        var predecessor = new PublicationPredecessor(definition.Id, definition.Version, definition.Digest,
            manifest.Cut.CutDigest!, manifest.Base?.Layout ?? "INITIAL", receipt?.Id, receipt?.Version, receipt?.Digest);
        var intent = ApprovalIntentDigest(identity, frontier, predecessor, manifest.SnapshotDigest,
            manifest.ManifestDigest, manifest.MemberManifestDigest);
        return new(design.TenantId, design.SiteId, design.ModelId, identity, ContextRef(design.TenantId, identity, previewDigest),
            previewDigest, intent, frontier, [predecessor]);
    }

    // 登记交付时用封存原件复核同一摘要，字段名和顺序须与签发时一致。
    private static string ApprovalIntentDigest(PublicationReservation identity, PublicationFrontier frontier,
        PublicationPredecessor predecessor, string snapshotDigest, string manifestDigest, string memberManifestDigest) =>
        Digest(Encode(new { version = "space-source-approval-v1", identity, frontier, predecessor,
            SnapshotDigest = snapshotDigest, ManifestDigest = manifestDigest, MemberManifestDigest = memberManifestDigest }));

    private async Task<PublicationApproval> RequireApprovalAsync(IPublicationApprovalSource source,
        PublicationDecisionRef decision, PublicationApprovalBinding expected, byte[]? previous, CancellationToken ct)
    {
        if (decision == null || !SpaceAdoptionWireV1.Ref(new(decision.Owner, decision.Id, decision.Version, decision.Digest),
                SpaceAdoptionWireV1.SourceOwner))
            throw new OrderPriceCorrectionException("SOURCE_APPROVAL_REQUIRED", 422);
        var approval = await source.HoldAsync(db.Database.CurrentTransaction!.GetDbTransaction(), Tenant, decision, ct)
            ?? throw new OrderPriceCorrectionException("SOURCE_APPROVAL_REQUIRED", 422);
        if (approval.Decision != decision || approval.Audience != "SOURCE_FREEZE" || approval.Revoked ||
            string.IsNullOrWhiteSpace(approval.Issuer) || string.IsNullOrWhiteSpace(approval.CommitProof) ||
            !Encode(approval.Binding).AsSpan().SequenceEqual(Encode(expected)) ||
            previous != null && !Encode(approval).AsSpan().SequenceEqual(previous) ||
            !ulong.TryParse(approval.CommittedXact, NumberStyles.None, CultureInfo.InvariantCulture, out var xid) ||
            xid < 3 || xid.ToString(CultureInfo.InvariantCulture) != approval.CommittedXact ||
            !await db.Database.SqlQuery<bool>($"""
                SELECT coalesce(pg_xact_status(x)='committed' AND x<>pg_current_xact_id()
                    AND pg_visible_in_snapshot(x,pg_current_snapshot())
                    AND {approval.ValidFrom.ToUniversalTime()}<=clock_timestamp()
                    AND {approval.ExpiresAt.ToUniversalTime()}>clock_timestamp(),false) AS "Value"
                FROM (SELECT CAST({approval.CommittedXact} AS xid8) AS x) proof
                """).SingleAsync(ct))
            throw new OrderPriceCorrectionException("SOURCE_APPROVAL_INVALID", 422);
        return approval;
    }
}
