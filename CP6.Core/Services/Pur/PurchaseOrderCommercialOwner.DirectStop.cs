using System.Data.Common;
using System.Text.Json;
using CP6.Core.Services.Erp;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Pur.RfqCommercialWire;

namespace CP6.Core.Services.Pur;

public sealed partial class PurchaseOrderCommercialOwner
{
    private sealed record DirectStopProof(Guid GroupId,Guid PreparationId,Guid CreationKey,string ManifestHash,
        string Generation,Guid TransportCommandKey,string RequestHash,Guid[] GrantIds,string[] CoveredPaths,
        string Terminal,DateTimeOffset ValidThrough);

    // 两方签发的终止原件与真实准备、创建键、完整清单和唯一路径逐项相符时，才可与 PR 在同一事务封闭。
    internal async Task<DateTimeOffset?> FenceDirect(DbTransaction transaction,Guid actor,Guid group,Guid preparation,
        Guid creation,string manifest,Guid command,byte[] request,Guid[] grants,CancellationToken ct)
    {
        BpUseScopeGate.RequireTransaction(db,transaction,serializable:true);
        var key=group.ToString("D");
        var a=await AccessNow(ct,true);
        if(actor!=a.Actor.UserId || !a.Can("command.read")) throw Missing();
        await Lock("command",command,ct);
        if(await FindKey(command,ct)!=null) return null;
        await Lock("preparation",preparation,ct);
        var row=await ReadPreparation(a,preparation,ct);
        await Lock("creation",creation,ct);
        if(await Headers().AnyAsync(h=>h.CreationKey==creation,ct)) return null;
        Require(row.State=="VALIDATED" && row.CreationKey==creation && row.SnapshotHash==manifest
            && row.Generation==2 && row.Bundle!=null,"GROUP_IDENTITY_CONFLICT",409);
        var site=a.At(row.Site);
        var owners=new[]{"PR_DIRECT_REVOKE","PO_DIRECT_REVOKE"};
        var signed=await db.Database.SqlQuery<int>($"""
            SELECT count(DISTINCT kind)::int AS "Value" FROM cp6_po_v1.evidence
            WHERE tenant_id={Tenant} AND legal={site.Legal} AND site={site.SiteKey} AND mode={site.Mode}
              AND kind=ANY({owners}) AND source_key={key} AND cp6_pur_gr_v1.committed_tuple(xmin)
            """).SingleAsync(ct);
        if(signed==0) return null;
        Require(signed==owners.Length,"PO_REVOKE_UNPROVEN",409);
        Require(a.Can("creation.revoke") && a.CanWrite("Source") && a.CanWrite("Commercial"),"PO_REVOKE_UNPROVEN",409);
        await RequireWriteCatalog(db,ct);
        var draft=Parse<PreparationInput>(row.Body);
        var path=Api+$"preparations/{preparation:D}/create-order";
        var input=CommandInput("POST",path,request);
        var hash=Hash(input);
        Require(draft.Lines.Length==grants.Length && grants.Length>0 && grants.Distinct().Count()==grants.Length &&
            draft.Lines.All(l=>l.SourceAuthorizationRef?.Owner=="PR_COMMERCIAL_SELECTION") &&
            request.AsSpan().SequenceEqual(Canonical(new PreparationExecution(Version(row.VersionId),manifest))),
            "GROUP_IDENTITY_CONFLICT",409);
        var refs=new List<RfqRef>();
        foreach(var owner in owners)
        {
            var evidence=await EvidenceAt(a,site,owner,key,null,ct);
            var proof=Parse<DirectStopProof>(evidence.Body);
            Require(proof.GroupId==group && proof.PreparationId==preparation && proof.CreationKey==creation &&
                proof.ManifestHash==manifest && proof.Generation=="1" && proof.TransportCommandKey==command &&
                proof.RequestHash==hash && proof.GrantIds.Order().SequenceEqual(grants.Order()) &&
                proof.CoveredPaths is [var covered] && covered==path && proof.Terminal=="CANCELLED_NO_EFFECT" &&
                proof.ValidThrough>clock.GetUtcNow(),"PO_REVOKE_UNPROVEN",409);
            a.Pin(proof.ValidThrough);
            refs.Add(new(owner,key,evidence.Version));
        }
        var authorityRef=new RfqRef("PUR-PO",command.ToString("D"),"1");
        var fence=new { @ref=authorityRef,preparationId=preparation,canonicalGroupKey=creation,manifestHash=manifest,
            generation="1",terminal="CANCELLED_NO_EFFECT",grantIds=grants.Order(),coveredPaths=new[]{path},evidence=refs };
        var result=new {groupId=group,canonicalGroupKey=creation,manifestHash=manifest,generation="1",
            outcome="CANCELLED_NO_EFFECT",terminal=true,completeForManifest=true,poLines=Array.Empty<object>(),
            possibleEffects=Array.Empty<object>(),fence,authorityRef};
        var bytes=Canonical(result);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_po_v1.group_stops VALUES({Tenant},{creation},{manifest},{Canonical(refs[1])},{bytes})
            """,ct);
        var response=Canonical(new {commandId=command,targetId=preparation,requestHash=hash,outcome="CANCELLED_NO_EFFECT",
            effect="PO_CREATION_FENCED",data=result});
        await Store(a,command,input,site.SiteKey,creation,null,200,response,refs.ToArray(),null,null,ct,preparation:preparation);
        foreach(var final in a.FinalChecks) await final(ct);
        return a.Until;
    }

    private async Task<JsonElement> ReadDirectStop(Access a,Guid creation,GroupStop stop,CancellationToken ct)
    {
        var execution=Parse<JsonElement>(stop.Execution);
        var fence=execution.GetProperty("fence");
        var row=await ReadPreparation(a,fence.GetProperty("preparationId").GetGuid(),ct);
        if(row.CreationKey!=creation || row.SnapshotHash!=stop.Hash) throw Missing();
        foreach(var reference in fence.GetProperty("evidence").Deserialize<RfqRef[]>(RfqCommercialWire.Json)!)
            await ReadEvidence(a,a.At(row.Site),reference,false,ct);
        return execution;
    }
}
