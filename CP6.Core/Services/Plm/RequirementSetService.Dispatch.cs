using System.Text.Json;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Plm.EngineeringProductValuesV1;

namespace CP6.Core.Services.Plm;

public sealed partial class RequirementSetService
{
    private readonly Dictionary<string,IRequirementImpactParticipantV1> participants =
        (impactParticipants??[]).ToDictionary(p=>p.Owner,StringComparer.Ordinal);

    private static RequirementImpactDispatchV1 DecodeDispatch(byte[] bytes)=>
        JsonSerializer.Deserialize<RequirementImpactDispatchV1>(bytes,EngineeringProductStoreV1.Json)
        ??throw Error("REQUIREMENT_IMPACT_ORIGINAL_UNAVAILABLE",503);

    private async Task<RequirementHandoffViewV1[]> ReadDispatch(OperationsAccessV1 access,RequirementImpactDispatchV1 dispatch,CancellationToken ct)
    {
        var rows=new List<RequirementHandoffViewV1>();
        var disclosed=new HashSet<EngineeringSourceRefV1>();
        foreach(var intent in dispatch.Intents)
        {
            var use=intent.Adoption;
            // 差分原文仍按旧需求集成员和当下来源权限披露。
            if(disclosed.Add(use.Adopted))await ReviewSource(access,use.Adopted,false,ct);
            RequirementHandoffReceiptV1? receipt=null;
            if(use.Consumer.Owner==EngineeringIterationValuesV1.Owner)
            {
                var iteration=await access.SourceAsync(OperationsOwnerV1.EngineeringIteration,ct);
                var id=Guid.Parse(use.Consumer.Id);
                await iteration.RequireEngineeringIteration(id,ct);
                iteration.AtCommit(token=>iteration.RequireEngineeringIteration(id,token));
                receipt=(await new IterationWithdrawalInboxV1(db).Read(id,intent.OperationId,ct)).Single().Receipt;
            }
            else
            {
                if(!participants.TryGetValue(use.Consumer.Owner,out var participant))
                    throw Error("REQUIREMENT_IMPACT_AUTHORITY_UNAVAILABLE",503);
                receipt=await participant.ReadAsync(db,access.ActorId,intent,ct);
                if(receipt!=null && (receipt.OperationId!=intent.OperationId || receipt.Candidate!=intent.Candidate ||
                    receipt.Adoption!=use || receipt.Original.Owner!=participant.Owner || !ValidReference(receipt.Original) ||
                    receipt.State is not ("RECEIVED" or "BLOCKED" or "KEEP_CURRENT" or "READY_TO_ADOPT")))
                    throw Error("REQUIREMENT_IMPACT_RECEIPT_MISMATCH",422);
                var observed=receipt;
                access.AtCommit(async token=>{
                    if(await participant.ReadAsync(db,access.ActorId,intent,token)!=observed)
                        throw Error("REQUIREMENT_IMPACT_COVERAGE_CHANGED",412);
                });
            }
            rows.Add(new(intent,receipt));
        }
        return rows.ToArray();
    }

    private static bool ValidReference(RequirementProfessionalRefV1 reference)=>
        !string.IsNullOrWhiteSpace(reference.Owner) && !string.IsNullOrWhiteSpace(reference.Id) &&
        !string.IsNullOrWhiteSpace(reference.Version) && ValidDigest(reference.Digest);

    private async Task<(RequirementUseV1[] Uses,RequirementImpactDispatchV1[] Dispatches,RequirementHandoffViewV1[] Handoffs)>
        DispatchContext(OperationsAccessV1 access,EngineeringSourceRefV1 candidate,CancellationToken ct)
    {
        var uses=new List<RequirementUseV1>();
        var disclosed=new HashSet<EngineeringSourceRefV1>();
        foreach(var participant in participants.Values.OrderBy(p=>p.Owner,StringComparer.Ordinal))
        {
            var current=await participant.CurrentAsync(db,access.ActorId,candidate,ct);
            var observed=current.ToHashSet();
            access.AtCommit(async token=>{
                var final=await participant.CurrentAsync(db,access.ActorId,candidate,token);
                if(final.Length!=observed.Count || !observed.SetEquals(final))
                    throw Error("REQUIREMENT_IMPACT_COVERAGE_CHANGED",412);
            });
            foreach(var use in current)
            {
                if(use.Consumer.Owner!=participant.Owner || use.Consumer.Owner==EngineeringIterationValuesV1.Owner ||
                    !ValidReference(use.Consumer) || string.IsNullOrWhiteSpace(use.Use) || use.Adopted.Id!=candidate.Id ||
                    Revision(use.Adopted.Version)>Revision(candidate.Version))
                    throw Error("REQUIREMENT_IMPACT_ADOPTION_MISMATCH",422);
                RequirementSetValuesV1.Ref(use.Adopted);
                if(disclosed.Add(use.Adopted))await ReviewSource(access,use.Adopted,false,ct);
                uses.Add(use);
            }
        }
        var sorted=uses.OrderBy(u=>u.Consumer.Owner,StringComparer.Ordinal).ThenBy(u=>u.Consumer.Id,StringComparer.Ordinal)
            .ThenBy(u=>u.Consumer.Version,StringComparer.Ordinal).ThenBy(u=>u.Use,StringComparer.Ordinal).ToArray();
        if(sorted.GroupBy(u=>(u.Consumer.Owner,u.Consumer.Id,u.Consumer.Version,u.Use)).Any(g=>g.Count()>1))
            throw Error("REQUIREMENT_IMPACT_ADOPTION_MISMATCH",422);
        var bodies=await db.Database.SqlQuery<byte[]>($"""
            SELECT body AS "Value" FROM cp6_requirement_impact_v1.dispatches WHERE tenant_id={db.CurrentTenantId}
              AND set_id={candidate.Id} AND revision={Revision(candidate.Version)} ORDER BY sequence
            """).ToArrayAsync(ct);
        var dispatches=bodies.Select(DecodeDispatch).ToArray();
        var handoffs=new List<RequirementHandoffViewV1>();
        foreach(var dispatch in dispatches)
        {
            if(dispatch.Candidate!=candidate)throw Error("REQUIREMENT_IMPACT_ORIGINAL_UNAVAILABLE",503);
            handoffs.AddRange(await ReadDispatch(access,dispatch,ct));
        }
        return (sorted,dispatches,handoffs.ToArray());
    }

    private async Task<bool> Dispatch(OperationsAccessV1 access,RequirementImpactRequestCommandV1 command,
        RequirementSetSnapshotV1 candidate,RequirementImpactContextV1 context,CancellationToken ct)
    {
        var withdrawal=command.Action=="PROPOSE_WITHDRAWAL";
        var uses=context.OtherAdoptions!.Where(x=>withdrawal?x.Adopted==candidate.Reference:x.Adopted!=candidate.Reference).ToList();
        if(command.Action=="WITHDRAW")
            uses=context.Dispatches!.Where(d=>d.OperationId==context.Request?.Id).SelectMany(d=>d.Intents.Select(i=>i.Adoption)).ToList();
        if(withdrawal)uses.AddRange(context.CurrentIterationUses!);
        if(!withdrawal && uses.Count==0)return false;
        var intents=new List<RequirementHandoffV1>();
        var differences=new Dictionary<EngineeringSourceRefV1,RequirementSuccessorChangeV1[]>();
        foreach(var use in uses)
        {
            if(!differences.TryGetValue(use.Adopted,out var changes))
            {
                var previous=await ReviewSource(access,use.Adopted,false,ct);
                differences[use.Adopted]=changes=Difference(previous,candidate).Changes;
            }
            var intent=new RequirementHandoffV1(command.OperationId,command.Action,candidate.Reference,use,changes,command.Reason);
            if(use.Consumer.Owner!=EngineeringIterationValuesV1.Owner)
                await participants[use.Consumer.Owner].EnlistAsync(db,access.ActorId,intent,ct);
            else
                await new IterationWithdrawalInboxV1(db).Receive(intent,access.ActorId,ct);
            intents.Add(intent);
        }
        var dispatch=new RequirementImpactDispatchV1(command.OperationId,command.Action,candidate.Reference,access.ActorId,command.Reason,intents.ToArray());
        await ReadDispatch(access,dispatch,ct);
        var bytes=EngineeringProductStoreV1.Encode(dispatch);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_requirement_impact_v1.dispatches(tenant_id,operation_id,set_id,revision,body,digest)
            VALUES({db.CurrentTenantId},{command.OperationId},{candidate.Reference.Id},{Revision(candidate.Reference.Version)},
                {bytes},{EngineeringProductStoreV1.Digest(bytes)})
            """,ct);
        return true;
    }
}
