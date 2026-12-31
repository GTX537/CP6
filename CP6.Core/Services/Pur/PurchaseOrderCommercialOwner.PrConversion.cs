using System.Data.Common;
using System.Text.Json;
using CP6.Core.Services.Erp;
using static CP6.Core.Services.Pur.RfqCommercialWire;

namespace CP6.Core.Services.Pur;

public sealed partial class PurchaseOrderCommercialOwner
{
    internal sealed record DirectProof(Guid Creation,byte[] Bundle,RfqRef Reference,string Version,string Hash,
        DateTimeOffset Until);

    // PR 只消费 PO 已登记的解析和授权决定。没有专业签发者时不得本地编造授权包或控制结果。
    internal async Task<DirectProof> DirectAuthorization(DbTransaction transaction,Guid id,Guid actor,
        byte[] draft,string expectedVersion,Guid creation,string snapshot,CancellationToken ct)
    {
        BpUseScopeGate.RequireTransaction(db,transaction,serializable:true);
        var a=await AccessNow(ct,true);
        if(a.Actor.UserId!=actor || !a.Can("command.read") || !a.Can("create.execute")) throw Missing();
        var row=await ReadPreparation(a,id,ct);
        Require(row.Creator==actor && row.State=="VALIDATED" && row.Generation==2 && row.Bundle!=null &&
            row.Body.AsSpan().SequenceEqual(draft) && row.CreationKey==creation && Version(row.VersionId)==expectedVersion &&
            row.SnapshotHash==snapshot,"GROUP_IDENTITY_CONFLICT",409);
        var site=a.At(row.Site);
        var resolution=Parse<PreparationResolution>((await EvidenceAt(a,site,"PO_PREPARATION_RESOLUTION",id.ToString("D"),null,ct)).Body);
        var reference=Parse<RfqRef>(row.Bundle!);
        Require(resolution.Permitted && resolution.InputHash==Hash(draft) && resolution.PreparationId==id &&
            reference.Owner=="PO_AUTHORIZED_BUNDLE" && resolution.BundleRef==reference,"GROUP_IDENTITY_CONFLICT",409);
        var bytes=(await ReadEvidence(a,site,reference,true,ct)).Body;
        var basis=Parse<PoAuthorizedBundle>(bytes);
        Require(creation!=Guid.Empty && creation==basis.CreationKey && snapshot==BundleHash(basis)
            && bytes.AsSpan().SequenceEqual(Canonical(basis)),"GROUP_IDENTITY_CONFLICT",409);
        await CheckAuthorized(a,site,basis,true,ct);
        await VerifyPrTaxMappings(a,site,basis,ct);
        Require(partners!=null && protection!=null && (basis.Fx==null || fx!=null)
            && (basis.Lines.All(l=>l.Terms.Tax.Mode=="EXEMPT_WITH_BASIS") || financial!=null && site.FinanceContext!=null),
            "OWNER_PARTICIPANT_UNPROVEN",503);
        foreach(var final in a.FinalChecks) await final(ct);
        if(a.Until<=clock.GetUtcNow() || await authority.CurrentSubjectAsync(ct)!=actor) throw Missing();
        return new(creation,bytes,reference,expectedVersion,snapshot,a.Until);
    }

    // FIN 的来源声明不能自行取得订单税务映射身份。授权包须同时列出同版的正式映射，逐字段核实两份原件。
    private async Task<Dictionary<Guid,PoTaxSource>> VerifyPrTaxMappings(Access a,Site site,
        PoAuthorizedBundle basis,CancellationToken ct)
    {
        var result=new Dictionary<Guid,PoTaxSource>();
        foreach(var line in basis.Lines.Where(l=>l.Terms.Tax.Mode!="EXEMPT_WITH_BASIS"))
        {
            var source=line.Terms.Tax.PolicyRef??throw Error("PO_TAX_USE_REQUIRED");
            var target=new RfqRef("PO_TAX_MAPPING",source.Id,source.Version);
            Require(source.Owner=="FIN" && basis.CommercialRefs.Contains(source) && basis.CommercialRefs.Contains(target),
                "PO_TAX_USE_REQUIRED");
            var original=Parse<RfqTaxMapping>((await ReadEvidence(a,site,source,true,ct)).Body);
            var mapping=Parse<RfqTaxMapping>((await ReadEvidence(a,site,target,true,ct)).Body);
            Require(original==mapping && result.TryAdd(line.DraftLineId,new(line.DraftLineId,target,mapping)),"PO_TAX_USE_REQUIRED");
        }
        return result;
    }
}
