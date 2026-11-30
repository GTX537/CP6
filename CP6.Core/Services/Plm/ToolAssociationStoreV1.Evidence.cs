using System.Text;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Plm.EngineeringProductStoreV1;
using static CP6.Core.Services.Plm.EngineeringProductValuesV1;

namespace CP6.Core.Services.Plm;

internal sealed partial class ToolAssociationStoreV1
{
    internal const string EvidenceContract = "Main.ToolInstanceAssociation.NativeEvidence";
    internal const string EvidenceSchemaRevision = "1";
    // 封闭的本地 Owner wire；原决定 bytes 独立保存，不能用重新序列化的结果代替。
    internal const string EvidenceSchema = """
        {"contractId":"Main.ToolInstanceAssociation.NativeEvidence","schemaRevision":"1","additionalProperties":false,"fields":{"tenantId":"uuid","proposalId":"uuid","subjectDigest":"sha256","roundId":"uuid","controlRevision":"positive-int-string","generation":"positive-int-string","queryDigest":"sha256-of-original-round","role":"ENG_SPEC_CONFIRMATION|PHYSICAL_INSTANCE_ASSOCIATION","owner":"bound-native-owner","contractId":"constant","schemaRevision":"constant","schemaDigest":"sha256-of-this-schema","ownerAdoptionRef":"native-owner/postgresql/1","nativeReceipt":"owner+uuid+version+sha256","nativeBody":"base64-exact-owner-bytes","actorId":"uuid","decision":"CONFIRM|REJECT|WITHDRAW"}}
        """;
    internal static readonly string EvidenceSchemaDigest = Digest(Encoding.UTF8.GetBytes(EvidenceSchema));

    private async Task FenceEvidence(bool write, CancellationToken ct)
    {
        await EngineeringBaselineSourceFenceV1.Lock(db, "tool_association", "LOCK TABLE cp6_tool_association_v1.rounds,cp6_tool_association_v1.native_evidence,"
            + "cp6_tool_association_v1.evidence_inbox,cp6_tool_association_v1.applications "
            + (write ? "IN SHARE ROW EXCLUSIVE MODE" : "IN SHARE MODE"), ct);
        if (!await db.Database.SqlQueryRaw<bool>("""
            SELECT count(*)=8 AS "Value" FROM pg_catalog.pg_trigger WHERE tgrelid IN
              ('cp6_tool_association_v1.rounds'::regclass,'cp6_tool_association_v1.native_evidence'::regclass,
               'cp6_tool_association_v1.evidence_inbox'::regclass,'cp6_tool_association_v1.applications'::regclass)
              AND tgname IN ('tool_evidence_validate','tool_evidence_immutable') AND tgenabled IN ('O','A') AND NOT tgisinternal
            """).SingleAsync(ct)) throw Error("OWNER_PARTICIPANT_UNPROVEN", 503);
    }

    internal static ToolAssociationAuthorityV1[] Witnesses(OperationsAccessV1 access) => access.Authorities
        .DistinctBy(x => (x.Resource, x.Action)).OrderBy(x => x.Resource, StringComparer.Ordinal).ThenBy(x => x.Action, StringComparer.Ordinal)
        .Select(x => new ToolAssociationAuthorityV1(x.Resource, x.Action, x.Source.SourcePermissionVersion, x.OrganizationVersion, x.Source.RegistryVersion)).ToArray();

    internal async Task StartRound(ToolAssociationSubjectV1 subject, ToolAssociationProjectionV1 p, OperationsAccessV1 access, CancellationToken ct)
    {
        Require();
        var round = new ToolAssociationRoundV1(db.CurrentTenantId, subject.ProposalId, p.SubjectDigest, p.RoundId,
            p.ControlRevision, p.Generation, [EngineeringRole, PhysicalRole], subject, access.ActorId, Witnesses(access), DateTimeOffset.UtcNow);
        var bytes = Encode(round); var digest = Digest(bytes);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_tool_association_v1.rounds(tenant_id,proposal_id,round_id,control_revision,generation,body_bytes,body_digest)
            VALUES({db.CurrentTenantId},{subject.ProposalId},{p.RoundId},{Revision(p.ControlRevision)},{Revision(p.Generation)},{bytes},{digest})
            """, ct);
    }

    internal async Task<ToolAssociationRoundV1?> Round(Guid roundId, CancellationToken ct)
    {
        Require();
        var original = await db.Database.SqlQuery<Original>($"""
            SELECT body_bytes AS "Body",body_digest AS "Hash" FROM cp6_tool_association_v1.rounds
            WHERE tenant_id={db.CurrentTenantId} AND round_id={roundId}
            """).SingleOrDefaultAsync(ct);
        if (original == null) return null;
        var round = Decode<ToolAssociationRoundV1>(original);
        if (round.TenantId != db.CurrentTenantId || round.RoundId != roundId
            || !round.RequiredRoles.SequenceEqual(new[] { EngineeringRole, PhysicalRole })) throw Error("TOOL_ROUND_UNAVAILABLE", 503);
        return round;
    }

    internal async Task AddNativeEvidence(ToolAssociationDecisionRefV1 reference, ToolAssociationProjectionV1 p, CancellationToken ct)
    {
        Require();
        var original = await db.Database.SqlQuery<Original>($"""
            SELECT body_bytes AS "Body",body_digest AS "Hash" FROM cp6_tool_association_v1.decisions
            WHERE tenant_id={db.CurrentTenantId} AND receipt_id={reference.Id}
            """).SingleAsync(ct);
        var decision = await Decision(reference, ct);
        var envelope = new ToolAssociationNativeEvidenceV1(db.CurrentTenantId, decision.ProposalId, decision.SubjectDigest,
            decision.RoundId, p.ControlRevision, decision.Generation, await RoundDigest(p.RoundId, ct), decision.Role, decision.Owner,
            EvidenceContract, EvidenceSchemaRevision, EvidenceSchemaDigest, decision.Owner + "/postgresql/1",
            reference, original.Body, decision.ActorId, decision.Decision);
        var bytes = Encode(envelope); var digest = Digest(bytes);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_tool_association_v1.native_evidence(tenant_id,proposal_id,round_id,receipt_id,owner,body_bytes,body_digest)
            VALUES({db.CurrentTenantId},{p.ProposalId},{p.RoundId},{reference.Id},{reference.Owner},{bytes},{digest})
            """, ct);
    }

    internal async Task<(ToolAssociationNativeEvidenceV1 Envelope, Original Original)> NativeEvidence(ToolAssociationDecisionRefV1 reference, CancellationToken ct)
    {
        Require();
        var decision = await Decision(reference, ct);
        var original = await db.Database.SqlQuery<Original>($"""
            SELECT body_bytes AS "Body",body_digest AS "Hash" FROM cp6_tool_association_v1.native_evidence
            WHERE tenant_id={db.CurrentTenantId} AND receipt_id={reference.Id}
            """).SingleOrDefaultAsync(ct) ?? throw Error("OWNER_PARTICIPANT_UNPROVEN", 503);
        var envelope = Decode<ToolAssociationNativeEvidenceV1>(original);
        var role = reference.Owner == EngineeringOwner ? EngineeringRole : reference.Owner == PhysicalOwner ? PhysicalRole : "";
        var native = await db.Database.SqlQuery<byte[]>($"""
            SELECT body_bytes AS "Value" FROM cp6_tool_association_v1.decisions WHERE tenant_id={db.CurrentTenantId} AND receipt_id={reference.Id}
            """).SingleAsync(ct);
        if (role.Length == 0 || envelope.TenantId != db.CurrentTenantId || envelope.NativeReceipt != reference
            || envelope.Owner != reference.Owner || envelope.Role != role || envelope.ContractId != EvidenceContract
            || envelope.SchemaRevision != EvidenceSchemaRevision || envelope.SchemaDigest != EvidenceSchemaDigest
            || envelope.OwnerAdoptionRef != reference.Owner + "/postgresql/1" || !envelope.NativeBody.AsSpan().SequenceEqual(native)
            || Digest(envelope.NativeBody) != reference.Digest || envelope.ProposalId != decision.ProposalId
            || envelope.RoundId != decision.RoundId || envelope.Generation != decision.Generation
            || envelope.SubjectDigest != decision.SubjectDigest || envelope.ActorId != decision.ActorId || envelope.Decision != decision.Decision)
            throw Error("OWNER_PARTICIPANT_UNPROVEN", 503);
        var round = await Round(envelope.RoundId, ct);
        if (round == null || round.ProposalId != envelope.ProposalId || round.SubjectDigest != envelope.SubjectDigest
            || round.ControlRevision != envelope.ControlRevision || round.Generation != envelope.Generation
            || envelope.QueryDigest != await RoundDigest(envelope.RoundId, ct))
            throw Error("OWNER_PARTICIPANT_UNPROVEN", 503);
        return (envelope, original);
    }

    private Task<string> RoundDigest(Guid round, CancellationToken ct) => db.Database.SqlQuery<string>($"""
        SELECT body_digest AS "Value" FROM cp6_tool_association_v1.rounds WHERE tenant_id={db.CurrentTenantId} AND round_id={round}
        """).SingleAsync(ct);

    internal Task<bool> OwnsNative(Guid proposal, ToolAssociationDecisionRefV1 reference, CancellationToken ct) => db.Database.SqlQuery<bool>($"""
        SELECT EXISTS(SELECT FROM cp6_tool_association_v1.decisions WHERE tenant_id={db.CurrentTenantId}
          AND proposal_id={proposal} AND receipt_id={reference.Id} AND owner={reference.Owner} AND body_digest={reference.Digest}) AS "Value"
        """).SingleAsync(ct);

    internal sealed class EvidenceRow
    {
        public byte[] Body { get; init; } = [];
        public string Hash { get; init; } = "";
        public byte[] Receipt { get; init; } = [];
        public string ReceiptHash { get; init; } = "";
    }
    private static T Receipt<T>(EvidenceRow row) => Decode<T>(new Original { Body = row.Receipt, Hash = row.ReceiptHash });

    internal async Task<(ToolAssociationInboxReceiptV1 Receipt, Guid[] Conflicts)> Receive(Guid delivery,
        ToolAssociationNativeEvidenceV1 envelope, Original original, ToolAssociationProjectionV1 current, CancellationToken ct, bool applicationConflict = false)
    {
        Require();
        var prior = await db.Database.SqlQuery<EvidenceRow>($"""
            SELECT body_bytes AS "Body",body_digest AS "Hash",receipt_bytes AS "Receipt",receipt_digest AS "ReceiptHash"
            FROM cp6_tool_association_v1.evidence_inbox WHERE tenant_id={db.CurrentTenantId} AND owner={envelope.Owner}
              AND (delivery_id={delivery} OR native_receipt_id={envelope.NativeReceipt.Id}) ORDER BY inbox_id
            """).ToArrayAsync(ct);
        var previous = prior.Select(row => (Row: row, Receipt: Receipt<ToolAssociationInboxReceiptV1>(row))).ToArray();
        foreach (var item in previous)
            if (Digest(item.Row.Body) != item.Row.Hash || item.Receipt.BodyDigest != item.Row.Hash) throw Error("TOOL_INBOX_UNAVAILABLE", 503);
        var sameDelivery = previous.FirstOrDefault(item => item.Receipt.DeliveryId == delivery && item.Row.Body.AsSpan().SequenceEqual(original.Body));
        if (sameDelivery.Receipt != null)
            return (sameDelivery.Receipt, []);
        var conflicting = previous.Where(item => !item.Row.Body.AsSpan().SequenceEqual(original.Body)).ToArray();
        var duplicate = previous.FirstOrDefault(item => item.Row.Body.AsSpan().SequenceEqual(original.Body));
        var stale = current.RoundId != envelope.RoundId || current.Generation != envelope.Generation
            || current.ControlRevision != envelope.ControlRevision || current.State is "REJECTED" or "REVOKED";
        var outcome = conflicting.Length > 0 || applicationConflict ? "CONFLICT" : duplicate.Receipt != null ? "DUPLICATE" : stale ? "STALE_OBSERVATION" : "RECORDED";
        var receipt = new ToolAssociationInboxReceiptV1(Guid.NewGuid(), delivery, envelope.ProposalId, envelope.RoundId,
            envelope.NativeReceipt, original.Hash, outcome, duplicate.Receipt?.Id, DateTimeOffset.UtcNow);
        var bytes = Encode(receipt); var digest = Digest(bytes);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_tool_association_v1.evidence_inbox(tenant_id,proposal_id,round_id,inbox_id,owner,delivery_id,native_receipt_id,
              outcome,body_bytes,body_digest,receipt_bytes,receipt_digest)
            VALUES({db.CurrentTenantId},{envelope.ProposalId},{envelope.RoundId},{receipt.Id},{envelope.Owner},{delivery},{envelope.NativeReceipt.Id},
              {outcome},{original.Body},{original.Hash},{bytes},{digest})
            """, ct);
        return (receipt, outcome == "CONFLICT" ? conflicting.Select(item => item.Receipt.ProposalId).Append(envelope.ProposalId).Distinct().ToArray() : []);
    }

    internal async Task<ToolAssociationInboxReceiptV1[]> Inbox(Guid proposal, int page, CancellationToken ct)
    {
        Require();
        var rows = await db.Database.SqlQuery<EvidenceRow>($"""
            SELECT body_bytes AS "Body",body_digest AS "Hash",receipt_bytes AS "Receipt",receipt_digest AS "ReceiptHash"
            FROM cp6_tool_association_v1.evidence_inbox WHERE tenant_id={db.CurrentTenantId} AND proposal_id={proposal}
            ORDER BY inbox_id LIMIT 20 OFFSET {(page - 1) * 20}
            """).ToArrayAsync(ct);
        return rows.Select(Receipt<ToolAssociationInboxReceiptV1>).ToArray();
    }

    private async Task<EvidenceRow?> ApplicationOriginal(Guid round, CancellationToken ct)
    {
        Require();
        return await db.Database.SqlQuery<EvidenceRow>($"""
            SELECT body_bytes AS "Body",body_digest AS "Hash",receipt_bytes AS "Receipt",receipt_digest AS "ReceiptHash"
            FROM cp6_tool_association_v1.applications WHERE tenant_id={db.CurrentTenantId} AND round_id={round}
            """).SingleOrDefaultAsync(ct);
    }
    internal async Task<ToolAssociationApplicationV1?> Application(Guid round, CancellationToken ct)
    {
        var original = await ApplicationOriginal(round, ct);
        if (original == null) return null;
        var receipt = Receipt<ToolAssociationApplicationV1>(original);
        if (Digest(original.Body) != original.Hash || receipt.BodyDigest != original.Hash || receipt.RoundId != round || !receipt.RoundApplied)
            throw Error("TOOL_APPLICATION_UNAVAILABLE", 503);
        return receipt;
    }

    internal async Task<ToolAssociationApplicationV1?> ApplicationAtProjection(ToolAssociationProjectionV1 projection, CancellationToken ct)
    {
        if (projection.State != "CONFIRMED") return null;
        var receipt = await Application(projection.RoundId, ct);
        return receipt != null && receipt.ProposalId == projection.ProposalId && receipt.ProjectionRevision == projection.Revision
            && receipt.ControlRevision == projection.ControlRevision && receipt.Generation == projection.Generation
            && receipt.Engineering == projection.Engineering && receipt.Physical == projection.Physical ? receipt : null;
    }

    internal async Task<ToolAssociationApplicationV1> Apply(ToolAssociationProjectionV1 p, string projectionDigest, CancellationToken ct)
    {
        Require();
        if (p.State != "CONFIRMED" || p.Engineering == null || p.Physical == null) throw Error("TOOL_APPLICATION_INCOMPLETE", 409);
        var input = new ToolAssociationApplicationInputV1(db.CurrentTenantId, p.ProposalId, p.SubjectDigest,
            p.RoundId, p.ControlRevision, p.Generation, p.Engineering, p.Physical);
        var bytes = Encode(input); var digest = Digest(bytes);
        var prior = await ApplicationOriginal(p.RoundId, ct);
        if (prior != null)
        {
            if (!prior.Body.AsSpan().SequenceEqual(bytes)) throw Error("TOOL_APPLICATION_BODY_CONFLICT", 409);
            return await Application(p.RoundId, ct) ?? throw Error("TOOL_APPLICATION_UNAVAILABLE", 503);
        }
        var receipt = new ToolAssociationApplicationV1(Guid.NewGuid(), p.ProposalId, p.RoundId, p.ControlRevision, p.Generation,
            digest, p.Revision, projectionDigest, p.Engineering, p.Physical, true, DateTimeOffset.UtcNow);
        var result = Encode(receipt); var resultDigest = Digest(result);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_tool_association_v1.applications(tenant_id,proposal_id,round_id,projection_revision,body_bytes,body_digest,receipt_bytes,receipt_digest)
            VALUES({db.CurrentTenantId},{p.ProposalId},{p.RoundId},{Revision(p.Revision)},{bytes},{digest},{result},{resultDigest})
            """, ct);
        return receipt;
    }
}
