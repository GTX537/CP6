using System.Text.Json;
using static CP6.Core.Services.Pur.PrIntakeWire;

namespace CP6.Core.Services.Pur;

public sealed partial class PurchaseRequestSourceOwner
{
    private sealed record ResolvedAllocation(int Index,ConversionAllocation Input,ConversionLeaf Source,Resolution Commercial);
    private sealed record GroupProjection(JsonElement View,JsonElement Evidence);
    private sealed record FrozenPreview(JsonElement Output,byte[] Evidence,DateTimeOffset Expires);

    private static string Compatibility(ResolvedAllocation row)
    {
        var result=row.Commercial;
        var s=result.Choice.Document;
        if (result.Issue!=null) return "blocked/"+row.Input.GrantRef.Id;
        var offer=result.Offer!;
        return Fingerprint(new { s.LegalEntityKey,offer.Group,offer.SupplierRef,offer.BuyerKey,offer.OrderKind,
            offer.CurrencyRef,offer.Terms.Tax,offer.Rounding,offer.Terms.Delivery,offer.TechnicalBasis.Purpose,
            offer.TechnicalBasis.Result,offer.Terms.BillingMode,offer.Terms.QuantityBasis,
            required=row.Source.Line.GetProperty("requiredDate"),constraint=row.Source.Line.GetProperty("requiredDateConstraint") });
    }

    private static object TargetLine(ResolvedAllocation row)
    {
        var result=row.Commercial;
        var price=result.Price!;
        var offer=result.Offer!;
        var terms=offer.Terms;
        var line=price.Source;
        var source=row.Source.Leaf;
        var promised=terms.Delivery.PromisedDate;
        var required=line.RequiredDate;
        var check=required==null ? "NOT_REQUIRED" : promised<=required ? "MEETS" : "LATE";
        return new { manifestRowId=source.Row.Grant,offer.ItemKey,line.Quantity,line.UomCode,
            offer.Group.SettlementCurrency,terms.BillingMode,terms.QuoteUom,terms.PriceBasisQty,price.AppliedTiers,
            price.GoodsAmount,terms.Tax,roundingEvidenceRefs=new[]{offer.Rounding.Evidence},
            sourceTermsRef=terms.TermsEvidenceRef,sourceShareRefs=new[]{row.Input.GrantRef},
            requiredDelivery=new { requiredDate=required,constraint=line.RequirementKind,offer.Group.DestinationKey,
                requirementEvidenceRefs=new[]{new PrNativeRef(Owner,row.Input.PrLineId,Sequence(source.Row.Revision!.Value))} },
            supplierDelivery=terms.Delivery,deliveryResolution=new { mode="FIXED_DATE",anchorStatus="NOT_APPLICABLE",
                anchorDate=(string?)null,anchorEvidenceRef=(PrNativeRef?)null,resolvedDate=promised,calendarSnapshotRef=terms.Delivery.CalendarRef,
                calendarRuleHash=(string?)null,calculationEvidenceRef=terms.TermsEvidenceRef,requiredDateCheck=check,
                combinedCheck="NOT_APPLICABLE",admission="ALLOWED",reasonCodes=Array.Empty<string>() } };
    }

    private static GroupProjection FreezeGroup(string compatibility,ResolvedAllocation[] rows,DateTimeOffset verifiedAt)
    {
        var first=rows[0].Commercial;
        var s=first.Choice.Document;
        var eligible=rows.All(r=>r.Commercial.Issue==null);
        var issues=rows.SelectMany(r=>ResolutionIssues(r.Commercial.Issue,$"allocations[{r.Index}].commercialSelection")).ToArray();
        var sourceHash=Fingerprint(rows.Select(r=>new { r.Input.GrantRef,quantity=Qty(r.Source.Leaf.Row.Quantity),r.Input.UomCode,
            source=r.Source.Leaf.Share,originals=r.Commercial.Originals.Select(Digest) }));
        byte[]? payload=null;
        string hash;
        if (eligible)
        {
            var g=first.Offer!.Group;
            var value=Element(new { g.SupplierKey,g.SiteKey,g.DestinationKey,g.SettlementCurrency,g.PaymentTermsRef,
                g.PricingScopeRef,lines=rows.Select(TargetLine),charges=Array.Empty<object>(),sourceHash,g.AdapterContractRef });
            hash=Fingerprint(value);
            var fields=value.Deserialize<Dictionary<string,JsonElement>>()!;
            fields["payloadHash"]=Element(hash);
            payload=Canonical(Element(fields));
        }
        else
        {
            // 负结果只冻结未解析的输入和原因，不生成可提交的采购单载荷。
            hash=Fingerprint(new { sourceHash,issues,eligible });
        }
        var mappings=new List<byte[]>();
        var refs=new List<PrNativeRef>();
        var allocations=new List<JsonElement>();
        foreach (var row in rows)
        {
            var current=row.Commercial;
            var choice=current.Choice.Document;
            var input=row.Input;
            var source=row.Source.Leaf;
            var sourceRefs=new[]{input.GrantRef,choice.SelectionRef,choice.BasisRef,choice.SelectionAuthorityRef,
                Parse<PrNativeRef>(source.Share.GetProperty("conversionEvidenceRef"))}.Concat(choice.Proofs).ToArray();
            var target=$"lines[{allocations.Count}]";
            object Map(string from,string to,PrNativeRef reference,RfqRef? policy=null)=>new {
                sourcePath=from,targetPath=to,sourceRef=reference,
                disposition=!eligible?"BLOCKED":policy==null?"PRESERVED":"EXPLICIT_TRANSFORMATION",
                transformationPolicyRef=policy,reasonCode=current.Issue };
            var mapping=Canonical(Element(new {
                inputHash=Fingerprint(new { input,source.Share,originals=current.Originals.Select(Digest) }),sourceRefs,
                adapterContractRef=current.Offer?.Group.AdapterContractRef,targetHash=eligible?hash:null,
                sourceVersion=Sequence(source.Row.Version),businessRevision=Sequence(source.Row.Revision!.Value),
                mappingItems=new[] {
                    Map("canonicalQuantity",target+".quantity",input.GrantRef),
                    Map("canonicalUom",target+".uomCode",input.GrantRef),
                    Map("itemKey",target+".itemKey",choice.BasisRef),
                    Map("terms.tiers",target+".appliedTiers",choice.BasisRef,current.Offer?.ToQuoteUom.Evidence),
                    Map("terms.delivery",target+".supplierDelivery",choice.BasisRef),
                    Map("terms.tax",target+".tax",choice.BasisRef),
                    Map("rounding.evidence",target+".roundingEvidenceRefs[0]",choice.BasisRef),
                    Map("terms",target+".goodsAmount",choice.BasisRef,current.Offer?.Rounding.Evidence),
                    Map("group.paymentTermsRef","paymentTermsRef",choice.BasisRef),
                    Map("group.settlementCurrency","settlementCurrency",choice.BasisRef),
                    Map("technicalBasis","sourceHash",choice.BasisRef,current.Offer?.Group.AdapterContractRef) },
                verifiedAt=Now(verifiedAt) }));
            var mappingRef=new PrNativeRef(Owner,Digest(mapping).Value,"1");
            mappings.Add(mapping);
            refs.Add(mappingRef);
            allocations.Add(Element(new { input.PrLineId,input.GrantRef,input.Quantity,input.UomCode,
                commercialBasis=new { kind=choice.BasisRef.Owner,choice.BasisRef,choice.SelectionRef,mappingRef,
                    targetPayloadHash=hash,choice.SupplierKey,choice.SiteKey,choice.BuyerKey,choice.OrderKind } }));
        }
        // 经济身份只取有序份额和商业原意。映射核验时刻与临时预览编号不产生新份额。
        var previewGroupKey=Fingerprint(new { compatibility,commercialPayloadHash=hash,
            grants=rows.Select(r=>new { r.Input.GrantRef,quantity=Qty(r.Source.Leaf.Row.Quantity),r.Input.UomCode }) });
        var view=Element(new { previewGroupKey,s.SupplierKey,s.SiteKey,s.BuyerKey,s.OrderKind,allocations,
            commercialPayloadHash=hash,mappingRefs=refs,eligible,issues });
        var evidence=Element(new { previewGroupKey,compatibility,sourceHash,eligible,
            targetCommercialPayloadCanonicalBytesBase64=payload,mappingEvidenceCanonicalBytesBase64=mappings,
            originals=rows.Select(r=>new { r.Source.Leaf.Share,r.Commercial.Originals,r.Input }) });
        return new(view,evidence);
    }

    private async Task<FrozenPreview> FreezeConversion(Access a,ConversionSource source,ConversionInput input,
        Guid preview,PrNativeDigest digest,DateTimeOffset created,CancellationToken ct)
    {
        var f=source.Frame;
        var choices=await SelectedVersions(a,f,input,ct);
        var byId=choices.ToDictionary(x=>x.Document.SelectionRef.Id);
        var records=await CommercialRecords(a,f,choices,ct);
        var rows=new List<ResolvedAllocation>();
        var expires=created.AddMinutes(10);
        for (var i=0;i<input.Allocations.Length;i++)
        {
            var row=input.Allocations[i];
            var leaf=WholeLeaf(source,row.PrLineId,row.GrantRef,row.Quantity,row.UomCode);
            var selected=row.CommercialSelection;
            var choice=byId.GetValueOrDefault(selected.CommercialResolutionId) ?? throw Error("NOT_FOUND",404);
            var document=choice.Document;
            Need(document.GrantRef==row.GrantRef && document.PrLineId==Id(row.PrLineId),"COMMERCIAL_SELECTION_MISMATCH");
            var resolved=ResolveChoice(a,source,leaf,choice,records,created);
            if (resolved.Issue==null && resolved.Until<expires) expires=resolved.Until;
            rows.Add(new(i,row,leaf,resolved));
        }
        var groups=rows.OrderBy(x=>x.Input.GrantRef.Id,StringComparer.Ordinal).GroupBy(Compatibility,StringComparer.Ordinal)
            .Select(group=>FreezeGroup(group.Key,group.ToArray(),created)).ToArray();
        if (a.Expires<expires) expires=a.Expires;
        expires=DateTimeOffset.FromUnixTimeMilliseconds(expires.ToUnixTimeMilliseconds());
        var output=Element(new { previewToken=preview,prId=f.Pr,businessRevision=Sequence(f.Head.Revision),
            intentDigest=digest,groups=groups.Select(g=>g.View),sourceLedgerDigest=source.LedgerDigest,
            expiresAt=Now(expires),isExecutionPermit=false });
        var evidence=Canonical(Element(new { version="pur.pr.conversion-preview/1",source.Submission,source.Receipt,
            groups=groups.Select(g=>g.Evidence) }));
        return new(output,evidence,expires);
    }
}
