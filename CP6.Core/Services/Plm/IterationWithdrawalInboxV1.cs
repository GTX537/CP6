using System.Text.Json;
using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Plm.EngineeringProductValuesV1;

namespace CP6.Core.Services.Plm;

internal sealed class IterationWithdrawalInboxV1(CP6Context db)
{
    private sealed record Original(RequirementHandoffV1 Intent, Guid Actor);

    internal async Task Receive(RequirementHandoffV1 intent, Guid actor, CancellationToken ct)
    {
        var id = Guid.Parse(intent.Adoption.Consumer.Id);
        var store = new EngineeringIterationStoreV1(db);
        await store.Fence(false, ct);
        var current = await store.Read(id, null, ct);
        var work = current.Body.Iteration;
        if (work == null || current.Reference.Version != intent.Adoption.Consumer.Version ||
            current.Reference.Digest != intent.Adoption.Consumer.Digest || work.InputVersion != intent.Adoption.Use ||
            work.Input.Proof.RequirementSet != intent.Candidate || intent.Candidate != intent.Adoption.Adopted)
            throw Error("REQUIREMENT_IMPACT_ADOPTION_MISMATCH", 412);
        var bytes = EngineeringProductStoreV1.Encode(new Original(intent, actor));
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_engineering_iteration_v1.withdrawal_inbox(tenant_id,iteration_id,iteration_revision,operation_id,original,digest)
            VALUES({db.CurrentTenantId},{id},{Revision(current.Reference.Version)},{intent.OperationId},{bytes},{EngineeringProductStoreV1.Digest(bytes)})
            """, ct);
    }

    internal async Task<RequirementHandoffViewV1[]> Read(Guid iteration, Guid? operation, CancellationToken ct)
    {
        var originals = await db.Database.SqlQuery<byte[]>($"""
            SELECT original AS "Value" FROM cp6_engineering_iteration_v1.withdrawal_inbox
            WHERE tenant_id={db.CurrentTenantId} AND iteration_id={iteration}
              AND (CAST({operation} AS uuid) IS NULL OR operation_id={operation}) ORDER BY operation_id
            """).ToArrayAsync(ct);
        return originals.Select(bytes => {
            var original = JsonSerializer.Deserialize<Original>(bytes, EngineeringProductStoreV1.Json)
                ?? throw Error("REQUIREMENT_IMPACT_ORIGINAL_UNAVAILABLE", 503);
            var intent = original.Intent;
            var proof = new RequirementProfessionalRefV1(EngineeringIterationValuesV1.Owner,
                intent.OperationId.ToString("D") + "/" + iteration.ToString("D"), "1", EngineeringProductStoreV1.Digest(bytes));
            return new RequirementHandoffViewV1(intent, new(intent.OperationId, intent.Adoption, intent.Candidate, proof, "RECEIVED"));
        }).ToArray();
    }
}
