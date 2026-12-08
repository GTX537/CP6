using System.Text.Json;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Mes.ResourceSourceStoreV1;

namespace CP6.Core.Services.Mes;

public sealed record ResourceClaimProofV1(Guid ProofId, Guid ClaimId, string OwnerIntentKey, string CandidateDigest,
    string ExpectedRevision, string Action, EngineeringSourceRefV1 Evidence, EngineeringSourceRefV1? OwnerReference,
    DateTimeOffset? OwnerCommittedAt, long? OwnerCommitSequence, ResourceScopeSubjectV1[] Subjects,
    DateTimeOffset UseFrom, DateTimeOffset? UseTo);

public sealed record ResourceClaimDecisionResultV1(string Revision, string State, ResourceClaimProofV1 Proof);

// 读取者隶属于实际 Owner，须在本事务内核对权限、原消息和已提交水位。
internal delegate Task<ResourceClaimProofV1?> ResourceClaimProofReaderV1(OperationsAccessV1 caller, EngineeringSourceRefV1 reference,
    CancellationToken ct);

public sealed partial class ResourceWriteGateV1
{
    internal async Task<ResourceClaimDecisionResultV1> DecideClaimWithinOwnerAsync(OperationsAccessV1 access, string ownerIntentKey,
        string relationPurpose, EngineeringSourceRefV1 reference, ResourceClaimProofReaderV1 read, CancellationToken ct)
    {
        var caller = access.RequireResourceAdmissionCaller(db);
        ResourceCapabilityValuesV1.Text(ownerIntentKey, 128);
        ResourceCapabilityValuesV1.Text(relationPurpose, 64);
        if (reference is null || reference.Id == Guid.Empty) throw Error("RESOURCE_CLAIM_PROOF_REQUIRED", 428);
        await ResourceGateLocksV1.Intent(db, caller, ownerIntentKey, relationPurpose, ct);
        await ResourceGateStoreV1.RequireNoLocalWrites(db,
            ["cp6_resource_control_v1.claims", "cp6_resource_control_v1.claim_decisions"], ct);
        var store = new ResourceGateStoreV1(db);
        var claim = await store.Claim(caller, ownerIntentKey, relationPurpose, ct) ?? throw ResourceGateStoreV1.NotFound();
        await store.Fence(ct);
        await ResourceGateLocksV1.Roots(db, claim.Subjects.Select(subject => (subject.Resource.Kind, subject.Resource.Id)), ct);
        await DiscloseClaim(access, store, claim, ct);
        var proof = await read(access, reference, ct);
        if (proof is null || proof.Evidence != reference || proof.ProofId != reference.Id || proof.ClaimId != claim.CommandId ||
            proof.OwnerIntentKey != claim.OwnerIntentKey || proof.CandidateDigest != claim.CandidateDigest ||
            proof.Subjects is null || proof.Subjects.Length != claim.Subjects.Length ||
            !claim.Subjects.ToHashSet().SetEquals(proof.Subjects) ||
            proof.UseFrom != claim.Original.UseFrom || proof.UseTo != claim.Original.UseTo)
            throw Error("RESOURCE_CLAIM_PROOF_CHANGED", 412);
        proof = proof with { Subjects = claim.Subjects };
        var previousByKey = await store.ReadClaimDecision(claim.CommandId, proof.ProofId, ct);
        if (previousByKey is not null)
        {
            if (ResourceGateStoreV1.Digest(previousByKey.Proof) != ResourceGateStoreV1.Digest(proof))
                throw Error("ORIGINAL_OPERATION_INPUT_CONFLICT", 409);
            return previousByKey;
        }

        var head = await store.ReadClaimDecision(claim.CommandId, null, ct);
        var revision = head?.Revision ?? "1";
        var previous = head?.State ?? claim.State;
        var lateConflict = previous == "RELEASED" && head?.Proof.Action == "NO_EFFECT_FENCED" && proof.Action == "COMMITTED";
        if (proof.ExpectedRevision != revision && !lateConflict)
            throw Error("RESOURCE_CLAIM_REVISION_CHANGED", 412);

        var state = proof.Action switch
        {
            "UNKNOWN" when previous is "ADMITTED_PENDING_OWNER" or "OWNER_UNKNOWN" => "OWNER_UNKNOWN",
            "COMMITTED" when HasCommit(proof) && lateConflict => "OUTCOME_CONFLICT",
            "COMMITTED" when HasCommit(proof) && previous is "ADMITTED_PENDING_OWNER" or "OWNER_UNKNOWN" => "OWNER_COMMITTED",
            "REJECTED_NO_EFFECT" when previous is "ADMITTED_PENDING_OWNER" or "OWNER_UNKNOWN" => "REJECTED_NO_EFFECT",
            "NO_EFFECT_FENCED" when previous == "REJECTED_NO_EFFECT" && head?.Proof.Evidence == proof.OwnerReference => "RELEASED",
            "RELATION_ENDED" when previous == "OWNER_COMMITTED" && head?.Proof.Evidence == proof.OwnerReference => "RELEASED",
            _ => throw Error("RESOURCE_CLAIM_PROOF_STATE_INVALID", 422)
        };
        var next = checked(Revision(revision) + 1);
        var result = new ResourceClaimDecisionResultV1(next.ToString(System.Globalization.CultureInfo.InvariantCulture), state, proof);
        await store.AppendClaimDecision(claim.CommandId, result, ct);
        await new MainOwnerOperationJournalV1(db).Store(WriteJournal, "Main.Mes.ResourceControl.claim-decision.v1", proof.ProofId,
            access.ActorId, MainOwnerOperationJournalV1.Encode(proof), result,
            claim.Subjects.Select(subject => subject.Resource.Id).Distinct().ToArray(),
            new { action = "record-resource-claim-decision", caller, before = previous, after = state, claim.CommandId }, ct);
        return result;
    }

    private static bool HasCommit(ResourceClaimProofV1 proof) => proof.OwnerReference is { Id: var id } && id != Guid.Empty
        && proof.OwnerCommittedAt.HasValue && proof.OwnerCommitSequence > 0;
}

internal sealed partial class ResourceGateStoreV1
{
    internal async Task<ResourceClaimDecisionResultV1?> ReadClaimDecision(Guid id, Guid? proof, CancellationToken ct)
    {
        var body = await db.Database.SqlQuery<byte[]>($"""
            SELECT body_bytes AS "Value" FROM cp6_resource_control_v1.claim_decisions d
            WHERE tenant_id={db.CurrentTenantId} AND claim_id={id} AND proof_id=coalesce({proof},proof_id)
              AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
            ORDER BY revision DESC LIMIT 1
            """).SingleOrDefaultAsync(ct);
        return body is null ? null : JsonSerializer.Deserialize<ResourceClaimDecisionResultV1>(body, EngineeringProductStoreV1.Json)
            ?? throw Error("RESOURCE_CLAIM_ORIGINAL_UNAVAILABLE", 503);
    }

    internal async Task AppendClaimDecision(Guid id, ResourceClaimDecisionResultV1 result, CancellationToken ct)
    {
        var revision = Revision(result.Revision);
        var body = EngineeringProductStoreV1.Encode(result);
        var digest = EngineeringProductStoreV1.Digest(body);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_resource_control_v1.claim_decisions(tenant_id,claim_id,revision,proof_id,state,body_bytes,body_digest)
            VALUES({db.CurrentTenantId},{id},{revision},{result.Proof.ProofId},{result.State},{body},{digest})
            """, ct);
    }
}
