using System.Data.Common;
using System.Text.Json;
using CP6.Core.Services.Erp;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using static CP6.Core.Services.Pur.PrIntakeWire;
using Po=CP6.Core.Services.Pur.PurchaseOrderCommercialOwner;

namespace CP6.Core.Services.Pur;

public sealed partial class PurchaseRequestSourceOwner
{
    private static JsonElement VerifyBundle(UnitOfConversion u,Po.DirectProof proof)
    {
        var basis=RfqCommercialWire.Parse<PoAuthorizedBundle>(proof.Bundle);
        var plan=u.Plan;
        var original=plan.View;
        var supplier=original.GetProperty("supplierKey").GetString();
        Need(basis.CreationKey==proof.Creation && basis.Buyer==u.Batch.Actor && basis.SupplierKey==supplier &&
            basis.SiteKey==original.GetProperty("siteKey").GetString() && basis.OrderKind==original.GetProperty("orderKind").GetString() &&
            basis.Lines.Length==plan.Rows.Length && basis.Lines.Select(l=>l.DraftLineId).Distinct().Count()==plan.Rows.Length &&
            basis.ControlUseRef.Owner=="PO_SOURCE_CONTROL","GROUP_IDENTITY_CONFLICT",409);
        foreach(var row in plan.Rows)
        {
            var line=basis.Lines.SingleOrDefault(l=>l.DraftLineId==row.DraftLine)??throw Error("GROUP_IDENTITY_CONFLICT",409);
            var offer=Parse<OfferDocument>(row.Offer);
            var target=row.Target;
            var required=target.GetProperty("requiredDelivery");
            var tech=offer.TechnicalBasis;
            Need(line.Grants is [var grant] && grant.PrId==u.Batch.Pr && grant.PrRevision==u.Batch.Revision &&
                grant.GrantId==row.Grant && grant.ExpectedVersion==row.Version && grant.Quantity==row.Quantity &&
                grant.UomCode==row.Uom && line.ItemKey==offer.ItemKey && line.Quantity==row.Quantity && line.UomCode==row.Uom &&
                line.GoodsAmount==target.GetProperty("goodsAmount").GetString() &&
                line.RequiredDate==required.GetProperty("requiredDate").Deserialize<DateOnly?>() &&
                line.RequirementKind==required.GetProperty("constraint").GetString() &&
                tech.EvidenceRef!=null && line.TechnicalRef==PoReference(tech.EvidenceRef) &&
                basis.CommercialRefs.Contains(PoReference(row.Selection)) && basis.CommercialRefs.Contains(PoReference(row.Basis)) &&
                basis.Currency==offer.Group.SettlementCurrency && basis.Supplier.Version==offer.SupplierRef.Version &&
                basis.CurrencyRef.Version==offer.CurrencyRef.Version &&
                Po.Canonical(line.Terms).AsSpan().SequenceEqual(Po.Canonical(offer.Terms)) &&
                Po.Canonical(line.AppliedTiers).AsSpan().SequenceEqual(Po.Canonical(target.GetProperty("appliedTiers"))),
                "GROUP_IDENTITY_CONFLICT",409);
        }
        var fields=original.Deserialize<Dictionary<string,JsonElement>>()!;
        fields["stage"]=Element("BOUND");
        fields["preparationVersion"]=Element(proof.Version);
        fields["authorizedBundleRef"]=Element(proof.Reference);
        fields["authorizedBundleHash"]=Element(RfqCommercialWire.Hash(proof.Bundle));
        fields["manifestHash"]=Element(proof.Hash);
        fields["controlUseRef"]=Element(basis.ControlUseRef);
        fields["contractRef"]=Element(new RfqRef("PUR-PO","PUR-PR","1.1"));
        fields["evidenceMode"]=Element(basis.Mode=="REAL"?"REAL":"DEMO");
        fields["poAuthorizedBundleCanonicalBytesBase64"]=Element(proof.Bundle);
        return Element(fields);
    }

    private async Task<JsonElement> BindGroup(Access a,UnitOfConversion u,Po po,JsonElement data,CancellationToken ct)
    {
        var reference=Parse<RfqRef>(data.GetProperty("authorizedBundleRef"));
        var proof=await po.DirectAuthorization(db.Database.CurrentTransaction!.GetDbTransaction(),u.Head.Preparation!.Value,
            a.Actor.UserId,u.Plan.PreparationBody,data.GetProperty("version").GetString()!,
            data.GetProperty("creationKey").GetGuid(),data.GetProperty("validatedSnapshotHash").GetString()!,ct);
        Need(proof.Reference==reference && u.Head.Bound==null && u.Head.Creation==null,"GROUP_IDENTITY_CONFLICT",409);
        a.RequireUntil(proof.Until);
        var view=VerifyBundle(u,proof);
        await CurrentGroup(a,u,true,ct);
        return view;
    }

    private Task<bool> ClaimGroup(UnitOfConversion before,Po po,bool resume,CancellationToken ct)=>Run(null,true,async(a,t)=>
    {
        var u=await Unit(a,before.Group.Id,t,true,resume);
        Need(u.Group.Version==before.Group.Version && u.Head is {Bound:not null,Creation:not null,Claims:null},"VERSION_CHANGED",412);
        var frozen=u.Head.Bound!.Value;
        var proof=await po.DirectAuthorization(db.Database.CurrentTransaction!.GetDbTransaction(),u.Head.Preparation!.Value,
            a.Actor.UserId,u.Plan.PreparationBody,frozen.GetProperty("preparationVersion").GetString()!,
            u.Head.Creation!.Value,frozen.GetProperty("manifestHash").GetString()!,t);
        Need(JsonElement.DeepEquals(VerifyBundle(u,proof),frozen),"GROUP_IDENTITY_CONFLICT",409);
        a.RequireUntil(proof.Until);
        var f=await CurrentGroup(a,u,true,t);
        var claims=new Dictionary<Guid,Guid>();
        foreach(var row in u.Plan.Rows.OrderBy(r=>r.Grant))
        {
            var id=Guid.NewGuid();
            await ProtectLeaf(a,f.Head,f.Pr,row.Grant,row.Version,id,t,verified:true,conversion:true);
            claims.Add(row.Grant,id);
        }
        await Advance(u,u.Head with {Claims=claims,ClaimActor=a.Actor.UserId,State="CLAIMING",Error=null},t);
        return true;
    },ct);

    internal sealed record BoundClaims(Dictionary<Guid,Guid> Ids,DateTimeOffset Until,JsonElement Source);

    // 发出前检查与订单提交分属两笔事务。准备和校验在自己的认证围栏内重核当前人、原文及批准。
    internal async Task<DateTimeOffset> EnlistPreparation(DbTransaction transaction,Guid actor,Guid command,
        Guid? preparation,byte[] raw,CancellationToken ct)
    {
        BpUseScopeGate.RequireTransaction(db,transaction,serializable:true);
        var a=await ReadAccess(null,ct);
        Need(a.Actor.UserId==actor,"NOT_FOUND",404);
        var step=preparation==null?"PREPARATION":"VALIDATE";
        var group=await db.Database.SqlQuery<Guid?>($"""
            SELECT group_id AS "Value" FROM cp6_main_owner_v1.pr_conversion_transport WHERE tenant_id={Tenant}
              AND command_id={command} AND step={step} AND cp6_pur_gr_v1.committed_tuple(xmin)
            """).SingleOrDefaultAsync(ct)??throw Error("GROUP_IDENTITY_CONFLICT",409);
        var u=await Unit(a,group,ct,true);
        RequireSender(a,u);
        var sent=u.Head.Steps[preparation==null?0:1];
        Need(sent.State=="SENT" && sent.Key==command && sent.Request!=null && sent.Request.AsSpan().SequenceEqual(raw)
            && u.Head.Preparation==preparation && u.Head.Creation==null && u.Head.Claims==null,"GROUP_IDENTITY_CONFLICT",409);
        await CurrentGroup(a,u,false,ct);
        await HoldGroupVersion(u,ct);
        return a.Expires;
    }

    private static void RequireSender(Access a,UnitOfConversion u)
    {
        Need((u.Head.Sender??u.Batch.Actor)==a.Actor.UserId &&
            (!(u.Head.Recover || u.Batch.Actor!=a.Actor.UserId) || Can(a,"convert.recover")),"NOT_FOUND",404);
    }

    private async Task HoldGroupVersion(UnitOfConversion u,CancellationToken ct)
    {
        var version=await db.Database.SqlQuery<long>($"""
            SELECT version AS "Value" FROM cp6_main_owner_v1.pr_conversion_groups
              WHERE tenant_id={Tenant} AND group_id={u.Group.Id} FOR UPDATE
            """).SingleAsync(ct);
        Need(version==u.Group.Version,"VERSION_CHANGED",412);
    }

    // 此入口只在 PO 的外层事务调用。先复核整组来源，最后锁定组版本，之后由 PO 一次消费这些原 Claim。
    internal async Task<BoundClaims> EnlistDirectClaims(DbTransaction transaction,Guid actor,Guid command,Guid preparation,
        Guid creation,byte[] bundle,Dictionary<Guid,RfqShare> sources,CancellationToken ct)
    {
        BpUseScopeGate.RequireTransaction(db,transaction,serializable:true);
        var a=await ReadAccess(null,ct);
        Need(actor==a.Actor.UserId,"NOT_FOUND",404);
        var id=await db.Database.SqlQuery<Guid?>($"""
            SELECT group_id AS "Value" FROM cp6_main_owner_v1.pr_conversion_transport WHERE tenant_id={Tenant}
              AND command_id={command} AND step='CREATE_ORDER' AND cp6_pur_gr_v1.committed_tuple(xmin)
            """).SingleOrDefaultAsync(ct)??throw Error("GROUP_IDENTITY_CONFLICT",409);
        var u=await Unit(a,id,ct,true);
        RequireSender(a,u);
        var h=u.Head;
        Need(h.Creation==creation && h.Preparation==preparation && h.Steps[2].Key==command &&
            h.Steps[2].State=="SENT" && h.State=="EXECUTING" && h.Bound!=null && h.Claims!=null &&
            h.Bound.Value.GetProperty("poAuthorizedBundleCanonicalBytesBase64").GetBytesFromBase64().AsSpan().SequenceEqual(bundle) &&
            h.Claims.Count==sources.Count && u.Plan.Rows.Length==sources.Count,"GROUP_IDENTITY_CONFLICT",409);
        await CurrentGroup(a,u,true,ct);
        foreach(var row in u.Plan.Rows.OrderBy(r=>r.Grant))
        {
            Need(sources.TryGetValue(row.Grant,out var share) && share.PrId==u.Batch.Pr && share.LineId==row.Line &&
                share.PrRevision==u.Batch.Revision && share.ExpectedVersion==row.Version+1 &&
                share.Quantity==row.Quantity && share.UomCode==row.Uom && h.Claims!.ContainsKey(row.Grant),
                "SOURCE_VERSION_CONFLICT",409);
            sources[row.Grant]=share! with {ExpectedVersion=row.Version};
        }
        await HoldGroupVersion(u,ct);
        var auth=ReadCommercial<JsonElement>(u.Plan.Authorization);
        var source=Element(new {groupId=id,creationKey=creation,sourceType="PR",sourceId=u.Batch.Pr,
            authorizationScopeId=auth.GetProperty("unit"),submissionId=auth.GetProperty("submission"),
            applicationReceiptId=auth.GetProperty("receiptId"),u.Batch.Revision,
            // PO 规范化按清单行标识排序。直接采购的清单行就是已校验的准备行。
            rows=u.Plan.Rows.Select(r=>new {manifestRowId=r.DraftLine,sourceLineId=r.Line,grantId=r.Grant,r.DraftLine,claimId=h.Claims![r.Grant],
                sourceShareCanonicalBytesBase64=Canonical(r.Share)})});
        return new(h.Claims!,a.Expires,source);
    }
}
