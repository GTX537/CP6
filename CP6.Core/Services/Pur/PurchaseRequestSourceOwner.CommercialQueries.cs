using System.Security.Cryptography;
using System.Text.Json;
using CP6.Core.Services.Erp;
using Microsoft.AspNetCore.DataProtection;
using static CP6.Core.Services.Pur.PrIntakeWire;

namespace CP6.Core.Services.Pur;

public sealed partial class PurchaseRequestSourceOwner
{
    private sealed record ConversionIssue(string Field,string Code,string MessageKey);
    private static ConversionIssue[] ResolutionIssues(string? code,string field) =>
        code==null ? [] : [new(field,code,code)];

    private static JsonElement Candidate(Resolution r,bool detail)
    {
        var s=r.Choice.Document;
        var terms=r.Offer?.Terms;
        var display=r.Issue==null && terms!=null
            ? Element(new { kind="VALUE",value=new { terms.CurrencyCode,priceUom=terms.QuoteUom,
                deliverySummary=$"{terms.Delivery.PromisedDate:yyyy-MM-dd} · {r.Offer!.Group.DestinationKey} · {r.Offer.Group.PaymentTermsRef.Id}" } })
            : Element(new { kind="UNKNOWN" });
        var candidate=Element(new { commercialResolutionId=s.SelectionRef.Id,kind=s.BasisRef.Owner,s.BasisRef,
            s.SelectionRef,s.SupplierKey,s.SiteKey,s.BuyerKey,s.OrderKind,version=s.SelectionRef.Version,
            availability=r.Issue==null ? "AVAILABLE" : r.Issue==Unresolved ? "STALE" : "BLOCKED",
            unavailableReason=r.Issue,validUntil=Now(r.Until),displayTerms=display });
        if (!detail) return candidate;
        var values=candidate.Deserialize<Dictionary<string,JsonElement>>()!;
        values["sourceOwner"]=Element(s.BasisRef.Owner);
        values["authorizationRevision"]=Element(s.SelectionAuthorityRef.Version);
        values["selectionAuthorityRef"]=Element(s.SelectionAuthorityRef);
        values["issues"]=Element(ResolutionIssues(r.Issue,"commercialSelection"));
        values["isExecutionPermit"]=Element(false);
        return Element(values);
    }

    internal Task<JsonElement> CommercialSearch(Guid pr,JsonElement raw,CancellationToken ct)=>Run(null,false,async (a,t)=>
    {
        var f=await ConversionFrame(a,pr,t);
        var query=Parse<ResolutionQuery>(raw);
        CheckAllocation(query.PrLineId,query.GrantRef,query.Quantity,query.UomCode);
        Need(query.PageSize is 20 or 50 && query.Search?.Length is not >128 && query.Cursor?.Length is not >8192);
        var grant=Id(query.GrantRef.Id);
        var source=await ConversionSources(a,f,[grant],false,t);
        var leaf=WholeLeaf(source,query.PrLineId,query.GrantRef,query.Quantity,query.UomCode);
        var at=clock.GetUtcNow();
        var choices=await ChoicesFor(a,f,null,Id(query.PrLineId),grant,t,query.Search);
        var records=await CommercialRecords(a,f,choices,t);
        var candidates=new List<JsonElement>();
        foreach (var choice in choices)
        {
            try
            {
                var r=ResolveChoice(a,source,leaf,choice,records,at);
                if (r.Issue==null) a.RequireUntil(r.Until);
                candidates.Add(Candidate(r,false));
            }
            catch (OrderPriceCorrectionException e) when (e.Status==404)
            { /* 无权读取某一组原件，不向其他候选泄露该组。 */ }
        }
        var hash=Fingerprint(new { source.Authorization,source.LedgerDigest,query=query with { Cursor=null },candidates });
        var protector=protection.CreateProtector("CP6.Pr.CommercialPage.v1");
        var page=new CommercialCursor(Guid.NewGuid(),hash,"",at,at.AddMinutes(10));
        if (query.Cursor!=null)
        {
            try
            {
                page=JsonSerializer.Deserialize<CommercialCursor>(protector.Unprotect(query.Cursor),WireJson)!;
                Need(page!=null && page.Query==hash && page.Until>at,"CURSOR_EXPIRED",409);
            }
            catch (Exception e) when (e is CryptographicException or JsonException or FormatException)
            { throw Error("CURSOR_EXPIRED",409); }
        }
        static string Identity(JsonElement item)=>item.GetProperty("commercialResolutionId").GetString()!;
        var items=candidates.Where(x=>string.CompareOrdinal(Identity(x),page!.Last)>0).Take(query.PageSize+1).ToArray();
        var next=items.Length>query.PageSize ? protector.Protect(Text(page! with { Last=Identity(items[query.PageSize-1]) })) : null;
        return Element(new { items=items.Take(query.PageSize),nextCursor=next,asOf=Now(page!.At),snapshotId=page.Snapshot,
            coverage=next==null?"COMPLETE":"PARTIAL" });
    },ct);

    internal Task<JsonElement> CommercialDetail(Guid pr,Guid resolution,CancellationToken ct)=>Run(null,false,async (a,t)=>
    {
        var f=await ConversionFrame(a,pr,t);
        var choice=(await ChoicesFor(a,f,[resolution],null,null,t)).SingleOrDefault() ?? throw Error("NOT_FOUND",404);
        var s=choice.Document;
        var grant=Id(s.GrantRef.Id);
        var source=await ConversionSources(a,f,[grant],false,t);
        var leaf=WholeLeaf(source,s.PrLineId.ToString("D"),s.GrantRef,s.Quantity,s.UomCode);
        var records=await CommercialRecords(a,f,[choice],t);
        var resolved=ResolveChoice(a,source,leaf,choice,records,clock.GetUtcNow());
        if (resolved.Issue==null) a.RequireUntil(resolved.Until);
        return Candidate(resolved,true);
    },ct);
}
