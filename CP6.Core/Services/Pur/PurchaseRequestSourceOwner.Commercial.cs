using System.Globalization;
using System.Numerics;
using System.Text.Json;
using CP6.Core.Services.Erp;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Pur.PrIntakeWire;

namespace CP6.Core.Services.Pur;

public sealed partial class PurchaseRequestSourceOwner
{
    private const string SelectionOwner="PR_COMMERCIAL_SELECTION", Unresolved="COMMERCIAL_BASIS_UNRESOLVED";
    private static readonly string[] ProfessionalOwners=["SUPPLIER_QUALIFICATION","FINANCE_POLICY","TECHNICAL_USE","UOM_MAPPING"];
    private sealed record SelectionDocument(PrNativeRef SelectionRef,PrNativeRef BasisRef,PrNativeDigest BasisDigest,
        PrNativeRef[] Proofs,Guid TenantId,string EnvironmentId,string LegalEntityKey,string SiteKey,Guid PrId,
        string BusinessRevision,Guid PrLineId,PrNativeRef GrantRef,string Quantity,string UomCode,Guid Subject,
        DateTimeOffset ValidFrom,DateTimeOffset ValidUntil,PrNativeRef SelectionAuthorityRef,
        string SupplierKey,Guid BuyerKey,string OrderKind);
    private sealed record OfferDocument(PrNativeRef BasisRef,RfqGroupKey Group,Guid BuyerKey,string OrderKind,
        string ItemKey,PrTechnicalBasis TechnicalBasis,RfqTerms Terms,RfqRatio ToQuoteUom,RfqRatio ToThresholdUom,
        RfqRounding Rounding,PrNativeRef CurrencyRef,PrNativeRef SupplierRef,string ApprovedQuantity,string UomCode);
    private sealed record ProfessionalDocument(PrNativeRef Reference,PrNativeRef BasisRef,PrNativeDigest ContentDigest,
        string LegalEntityKey,string SiteKey,string Decision,DateTimeOffset ValidFrom,DateTimeOffset ValidUntil);
    private sealed record EvidenceRecord(string Kind,string Id,string Version,byte[] Body,DateTimeOffset? Until);
    private sealed record IssuedChoice(SelectionDocument Document,byte[] Original,bool Current=true);
    private sealed record Resolution(IssuedChoice Choice,OfferDocument? Offer,RfqPricedLine? Price,
        byte[][] Originals,string? Issue,DateTimeOffset Until);
    private sealed record CommercialCursor(Guid Snapshot,string Query,string Last,DateTimeOffset At,DateTimeOffset Until);
    private static string Fingerprint<T>(T value)=>Digest(Canonical(Element(value))).Value;

    // 只按授权主体读采购单原件。先取同一原件的现行代次，再匹配精确版本，不能从旧代次兜底。
    private async Task<IssuedChoice[]> ChoicesFor(Access a,Frame f,Guid[]? ids,Guid? line,Guid? grant,CancellationToken ct,
        string? search=null,Guid? originalBuyer=null)
    {
        var keys=ids?.Select(x=>x.ToString("D")).ToArray();
        var filter=search?.Trim()??"";
        var rows=await db.Database.SqlQuery<EvidenceRecord>($"""
            WITH latest AS (
              SELECT DISTINCT ON (e.source_key) e.source_key,e.version,e.body,r.valid_until,
                cp6_main_owner_v1.pr_selection_document(e.body) doc
              FROM cp6_po_v1.evidence e JOIN cp6_po_v1.evidence_readers r USING(tenant_id,site,kind,source_key)
              WHERE e.tenant_id={Tenant} AND e.site={f.Head.Site} AND e.legal={f.Head.Legal} AND e.mode={a.Environment}
                AND e.kind='PR_COMMERCIAL_SELECTION' AND r.subject={a.Actor.UserId} AND r.valid_until>clock_timestamp()
                AND cp6_main_owner_v1.pr_selection_document(e.body)->>'prId'={f.Pr.ToString("D")}
                AND NOT EXISTS(SELECT FROM cp6_po_v1.evidence n WHERE n.tenant_id=e.tenant_id AND n.site=e.site
                  AND n.kind=e.kind AND n.source_key=e.source_key AND n.generation>e.generation
                  AND cp6_pur_gr_v1.committed_tuple(n.xmin))
                AND (CAST({keys} AS text[]) IS NULL OR e.source_key=ANY(CAST({keys} AS text[])))
                AND cp6_pur_gr_v1.committed_tuple(e.xmin) AND cp6_pur_gr_v1.committed_tuple(r.xmin)
              ORDER BY e.source_key,e.generation DESC)
            SELECT 'PR_COMMERCIAL_SELECTION' AS "Kind",source_key AS "Id",version AS "Version",body AS "Body",valid_until AS "Until"
            FROM latest WHERE doc->>'prId'={f.Pr.ToString("D")} AND doc->>'subject'={(originalBuyer??a.Actor.UserId).ToString("D")}
              AND (CAST({line} AS uuid) IS NULL OR doc->>'prLineId'=CAST({line} AS text))
              AND (CAST({grant} AS uuid) IS NULL OR doc->'grantRef'->>'id'=CAST({grant} AS text))
              AND (strpos(lower(doc->>'supplierKey'),lower({filter}))>0 OR
                strpos(lower(doc->'basisRef'->>'id'),lower({filter}))>0)
            ORDER BY source_key COLLATE "C" LIMIT 1001
            """).ToArrayAsync(ct);
        Need(rows.Length<=1000,"COMMERCIAL_SEARCH_TOO_BROAD");
        var result=new List<IssuedChoice>();
        foreach (var r in rows)
        {
            try
            {
                var doc=ReadCommercial<SelectionDocument>(r.Body);
                Need(MatchesDocument(a,f,r,doc,originalBuyer),"NOT_FOUND",404);
                Key(doc.BasisRef.Id);
                foreach(var proof in doc.Proofs) Key(proof.Id);
                a.RequireUntil(r.Until!.Value);
                result.Add(new(doc,r.Body));
            }
            catch(OrderPriceCorrectionException e) when(ids==null && BadCandidate(e))
            { CountSkippedChoice(); }
        }
        return result.ToArray();
    }

    private static readonly System.Diagnostics.Metrics.Counter<long> SkippedChoices=
        new System.Diagnostics.Metrics.Meter("CP6.Pur.Pr").CreateCounter<long>("pr.commercial.skipped");
    private static void CountSkippedChoice()=>SkippedChoices.Add(1);
    private static bool BadCandidate(OrderPriceCorrectionException e) =>
        e.Status==404 || e.Message is "COMMERCIAL_ORIGINAL_UNAVAILABLE" or "FIELD_INVALID";

    private bool MatchesDocument(Access a,Frame f,EvidenceRecord r,SelectionDocument doc,Guid? originalBuyer=null) =>
        doc.TenantId==Tenant && doc.Subject==(originalBuyer??a.Actor.UserId) && doc.EnvironmentId==a.Environment &&
        doc.LegalEntityKey==f.Head.Legal && doc.SiteKey==f.Head.Site && doc.PrId==f.Pr &&
        doc.SelectionRef==new PrNativeRef(SelectionOwner,r.Id,r.Version) && Id(r.Id)!=Guid.Empty &&
        doc.BasisRef.Owner is "RFQ_QUOTE" or "PRICE_VERSION" or "AUTHORIZED_EXCEPTION" &&
        doc.Proofs.Length<=ProfessionalOwners.Length && doc.Proofs.All(p=>p!=null && ProfessionalOwners.Contains(p.Owner))
        && doc.Proofs.DistinctBy(p=>p.Owner).Count()==doc.Proofs.Length && doc.BuyerKey!=Guid.Empty
        && !string.IsNullOrWhiteSpace(doc.SupplierKey) && doc.OrderKind is "STANDARD" or "SUBCONTRACT";

    // 换代后只用旧版原件解释失效。新原件不能改写旧选择的供应商、价格版本或授权引用。
    private async Task<IssuedChoice[]> SelectedVersions(Access a,Frame f,ConversionInput input,CancellationToken ct)
    {
        var selected=input.Allocations.Select(x=>x.CommercialSelection).ToArray();
        var ids=selected.Select(x=>Id(x.CommercialResolutionId)).ToArray();
        var current=(await ChoicesFor(a,f,ids,null,null,ct)).ToDictionary(x=>x.Document.SelectionRef.Id);
        Need(ids.Distinct().Count()==ids.Length,"COMMERCIAL_SELECTION_MISMATCH");
        Need(current.Count==ids.Length,"NOT_FOUND",404);
        foreach (var item in selected)
            Need(item.SelectionRef.Owner==SelectionOwner && item.SelectionRef.Id==item.CommercialResolutionId,
                "COMMERCIAL_SELECTION_MISMATCH");
        var stale=selected.Where(x=>current[x.CommercialResolutionId].Document.SelectionRef!=x.SelectionRef)
            .Select(x=>new { id=x.CommercialResolutionId,version=x.SelectionRef.Version }).ToArray();
        if (stale.Length==0) return current.Values.ToArray();
        var old=await db.Database.SqlQuery<EvidenceRecord>($"""
            SELECT e.kind AS "Kind",e.source_key AS "Id",e.version AS "Version",e.body AS "Body",r.valid_until AS "Until"
            FROM jsonb_to_recordset(CAST({Text(stale)} AS jsonb)) q(id text,version text)
            JOIN cp6_po_v1.evidence e ON e.source_key=q.id AND e.version=q.version
            JOIN cp6_po_v1.evidence_readers r ON r.tenant_id=e.tenant_id AND r.site=e.site AND r.kind=e.kind AND r.source_key=e.source_key
            WHERE e.tenant_id={Tenant} AND e.legal={f.Head.Legal} AND e.site={f.Head.Site} AND e.mode={a.Environment}
              AND e.kind='PR_COMMERCIAL_SELECTION' AND r.subject={a.Actor.UserId} AND r.valid_until>clock_timestamp()
              AND cp6_pur_gr_v1.committed_tuple(e.xmin) AND cp6_pur_gr_v1.committed_tuple(r.xmin)
            """).ToArrayAsync(ct);
        Need(old.Length==stale.Length,"COMMERCIAL_SELECTION_MISMATCH");
        foreach (var r in old)
        {
            var doc=ReadCommercial<SelectionDocument>(r.Body);
            Need(MatchesDocument(a,f,r,doc),"COMMERCIAL_SELECTION_MISMATCH");
            current[r.Id]=new(doc,r.Body,false);
        }
        return current.Values.ToArray();
    }

    private static T ReadCommercial<T>(byte[] raw)
    {
        try
        {
            var document=JsonSerializer.Deserialize<JsonElement>(raw,WireJson);
            Need(raw.AsSpan().SequenceEqual(Canonical(document)),"COMMERCIAL_ORIGINAL_UNAVAILABLE",503);
            return document.Deserialize<T>(WireJson) ?? throw Error("COMMERCIAL_ORIGINAL_UNAVAILABLE",503);
        }
        catch(JsonException) { throw Error("COMMERCIAL_ORIGINAL_UNAVAILABLE",503); }
    }

    private async Task<Dictionary<(string,string),EvidenceRecord>> CommercialRecords(Access a,Frame f,
        IssuedChoice[] choices,CancellationToken ct)
    {
        var locators=choices.SelectMany(x=>x.Document.Proofs.Append(x.Document.BasisRef))
            .Select(p=>new { kind=p.Owner,id=Key(p.Id) }).Distinct().ToArray();
        if (locators.Length==0) return [];
        var rows=await db.Database.SqlQuery<EvidenceRecord>($"""
            SELECT DISTINCT ON(e.kind,e.source_key) e.kind AS "Kind",e.source_key AS "Id",e.version AS "Version",
              CASE WHEN r.valid_until>clock_timestamp() THEN e.body ELSE ''::bytea END AS "Body",r.valid_until AS "Until"
            FROM jsonb_to_recordset(CAST({Text(locators)} AS jsonb)) q(kind text,id text)
            JOIN cp6_po_v1.evidence e ON e.kind=q.kind AND e.source_key=q.id
            LEFT JOIN cp6_po_v1.evidence_readers r ON r.tenant_id=e.tenant_id AND r.site=e.site AND r.kind=e.kind
              AND r.source_key=e.source_key AND r.subject={a.Actor.UserId} AND cp6_pur_gr_v1.committed_tuple(r.xmin)
            WHERE e.tenant_id={Tenant} AND e.legal={f.Head.Legal} AND e.site={f.Head.Site} AND e.mode={a.Environment}
              AND cp6_pur_gr_v1.committed_tuple(e.xmin)
            ORDER BY e.kind,e.source_key,e.generation DESC
            """).ToArrayAsync(ct);
        return rows.ToDictionary(x=>(x.Kind,x.Id));
    }

    private static bool RatioAllowed(RfqRatio ratio)
    {
        if (ratio.Numerator<=0 || ratio.Denominator<=0) return false;
        var divisor=BigInteger.GreatestCommonDivisor(ratio.Numerator,ratio.Denominator);
        return ratio.Numerator/divisor<=1000000000000 && ratio.Denominator/divisor<=1000000000000;
    }

    private Resolution ResolveChoice(Access a,ConversionSource source,ConversionLeaf leaf,IssuedChoice choice,
        Dictionary<(string,string),EvidenceRecord> records,DateTimeOffset at)
    {
        var s=choice.Document;
        var f=source.Frame;
        var until=s.ValidUntil;
        var originals=new List<byte[]>{choice.Original};
        var row=leaf.Leaf.Row;
        OfferDocument? offer=null;
        Resolution Block(string code=Unresolved)=>new(choice,offer,null,originals.ToArray(),code,until);
        byte[]? Original(PrNativeRef reference)
        {
            if (!records.TryGetValue((reference.Owner,reference.Id),out var r)) return null;
            Need(r.Until>at && r.Body.Length>0,"NOT_FOUND",404);
            a.RequireUntil(r.Until!.Value);
            if (r.Version!=reference.Version) return null;
            originals.Add(r.Body);
            return r.Body;
        }
        var basis=Original(s.BasisRef);
        var proofs=s.Proofs.ToDictionary(x=>x.Owner,x=>(Ref:x,Bytes:Original(x)));
        if (!choice.Current || basis==null || Digest(basis)!=s.BasisDigest) return Block();
        offer=ReadCommercial<OfferDocument>(basis);
        if (offer.BasisRef!=s.BasisRef || s.SelectionAuthorityRef!=PolicyRef(f.Grant) ||
            s.BusinessRevision!=Sequence(f.Head.Revision) || s.PrLineId!=row.Line || s.GrantRef!=Local(row.Grant)
            || Quantity(s.Quantity)!=row.Quantity || s.UomCode!=row.Uom || s.ValidFrom>at || until<=at) return Block();
        foreach (var owner in ProfessionalOwners)
        {
            var code=owner=="TECHNICAL_USE" ? "TECHNICAL_BASIS_UNRESOLVED" : Unresolved;
            if (!proofs.TryGetValue(owner,out var fact) || fact.Bytes==null) return Block(code);
            var proof=ReadCommercial<ProfessionalDocument>(fact.Bytes);
            if (proof.Reference!=fact.Ref || proof.BasisRef!=s.BasisRef || proof.ContentDigest!=s.BasisDigest
                || proof.SiteKey!=f.Head.Site || proof.LegalEntityKey!=f.Head.Legal || proof.Decision!="VALID"
                || proof.ValidFrom>at || proof.ValidUntil<=at) return Block(code);
            if (proof.ValidUntil<until) until=proof.ValidUntil;
        }
        var line=leaf.Line;
        var tech=offer.TechnicalBasis;
        if (tech!=Parse<PrTechnicalBasis>(line.GetProperty("technicalBasis")) || tech.ItemKey!=offer.ItemKey
            || offer.ItemKey!=line.GetProperty("itemKey").GetString() || tech.Purpose!=line.GetProperty("purpose").GetString()
            || tech.SiteKey!=f.Head.Site || tech.EvidenceRef==null || tech.Result is not ("APPLICABLE" or "NOT_APPLICABLE_WITH_BASIS")
            || tech.Result=="APPLICABLE" && tech.RevisionRef==null) return Block("TECHNICAL_BASIS_UNRESOLVED");
        var terms=offer.Terms;
        var group=offer.Group;
        if (group.SiteKey!=f.Head.Site || offer.OrderKind!=s.OrderKind || offer.BuyerKey!=s.BuyerKey || group.SupplierKey!=s.SupplierKey
            || offer.UomCode!=row.Uom || Quantity(offer.ApprovedQuantity)!=row.Quantity || terms.QuantityBasis!="PER_ALLOCATION"
            || terms.TermsEvidenceRef!=new RfqRef(s.BasisRef.Owner,s.BasisRef.Id,s.BasisRef.Version)
            || terms.Tax.PolicyRef is not { Owner:"FIN" } || offer.Rounding.Evidence.Owner!="FIN"
            || offer.CurrencyRef.Owner!="FIN" || offer.CurrencyRef.Id!=group.SettlementCurrency
            || group.PaymentTermsRef.Owner!="PAYMENT" || group.PricingScopeRef.Owner!="PRICING"
            || group.AdapterContractRef!=new RfqRef("PUR-PO","PUR-PR","1.1")
            || offer.ToQuoteUom.Evidence.Owner!="UOM" || offer.ToThresholdUom.Evidence.Owner!="UOM"
            || string.IsNullOrWhiteSpace(terms.QuoteUom) || string.IsNullOrWhiteSpace(terms.ThresholdUom)
            || terms.QuoteUom==row.Uom && offer.ToQuoteUom.Numerator!=offer.ToQuoteUom.Denominator
            || terms.ThresholdUom==row.Uom && offer.ToThresholdUom.Numerator!=offer.ToThresholdUom.Denominator
            || offer.SupplierRef.Owner!="BP" || offer.SupplierRef.Id!=group.SupplierKey
            || terms.Charges.Length!=0 || terms.Delivery.FreightResponsibility is not ("SUPPLIER" or "BUYER")) return Block();
        var required=line.GetProperty("requiredDate").Deserialize<DateOnly?>();
        var constraint=line.GetProperty("requiredDateConstraint").GetString();
        if (terms.Delivery.PromisedDate is not { } promise || terms.Delivery.LeadDays!=null || constraint=="UNKNOWN"
            || constraint=="HARD" && (required==null || promise>required)) return Block("DELIVERY_UNPROVEN");
        if (!ExactPoQuantity(row.Quantity) || !RatioAllowed(offer.ToQuoteUom) || !RatioAllowed(offer.ToThresholdUom))
            return Block("QUANTITY_NOT_EXACT");
        if (terms.Validity.To is { } deadline && deadline<until) until=deadline;
        try
        {
            Key(group.SupplierKey); Key(group.DestinationKey); Key(group.SettlementCurrency);
            group.PaymentTermsRef.Checked(); group.PricingScopeRef.Checked(); group.AdapterContractRef.Checked();
            Key(offer.CurrencyRef.Version); Key(offer.SupplierRef.Version); terms.Tax.PolicyRef.Checked();
            var qty=row.Quantity.ToString("F6",CultureInfo.InvariantCulture);
            var basisLine=new RfqBasisLine(f.Pr,s.PrLineId,row.Grant,Id(s.SelectionRef.Id),row.Grant,offer.ItemKey,qty,row.Uom,
                group,terms,[],required,offer.ToQuoteUom,offer.ToThresholdUom,offer.Rounding,RequirementKind:constraint);
            var price=RfqCommercialBasis.Evaluate(basisLine,at);
            return new(choice,offer,price,originals.ToArray(),null,until);
        }
        catch (OrderPriceCorrectionException e) when (e.Status==422)
        { return Block(e.Message=="RFQ_UOM_UNPROVEN" ? "QUANTITY_NOT_EXACT" : Unresolved); }
    }
}
