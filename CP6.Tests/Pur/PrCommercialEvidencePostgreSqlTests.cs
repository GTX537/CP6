using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Oa;
using CP6.WebApi.Controllers.Pur;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;
using static CP6.Core.Services.Pur.PrIntakeWire;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private sealed record ConversionCase(Harness H,DecisionCase Approval,JsonElement Version)
    {
        internal Guid Pr=>Approval.Pr;
        internal PrSourceController Api=>Approval.Api;
        internal JsonElement Search(int index=0,string? cursor=null,int size=20)
        {
            var line=Version.GetProperty("lines")[index];
            var share=line.GetProperty("sourceShares")[0];
            return Element(new { prLineId=line.GetProperty("prLineId"),grantRef=share.GetProperty("grantRef"),
                quantity=share.GetProperty("canonicalQuantity"),uomCode=share.GetProperty("canonicalUom"),
                search=(string?)null,cursor,pageSize=size });
        }

        internal JsonElement Intent(params JsonElement[] choices)=>Element(new {
            commandDraftId=Guid.NewGuid(),expectedBusinessRevision=Version.GetProperty("businessRevision"),
            expectedRowVersion=Version.GetProperty("rowVersion"), allocations=choices.Select((commercialSelection,i)=>{
                var s=Search(i);
                return new { prLineId=s.GetProperty("prLineId"),grantRef=s.GetProperty("grantRef"),
                    quantity=s.GetProperty("quantity"),uomCode=s.GetProperty("uomCode"),commercialSelection };
            }) });

        // 只写采购单来源登记的隔离签发原件。申请、审批、查价、分组和定价全部走产品代码。
        internal async Task<JsonElement> Issue(int line=0,string payment="30天",string kind="PRICE_VERSION",
            string? missing=null,int generation=1,Guid? id=null,int days=20,int? deliveryOffset=null,
            string freight="SUPPLIER",bool malformed=false,DirectMasters? masters=null)
        {
            var resolution=id??Guid.NewGuid();
            var search=Search(line);
            var grant=Parse<PrNativeRef>(search.GetProperty("grantRef"));
            var lineId=search.GetProperty("prLineId").GetGuid();
            var basis=new PrNativeRef(kind,Guid.NewGuid().ToString("D"),"3");
            var selection=new PrNativeRef("PR_COMMERCIAL_SELECTION",resolution.ToString("D"),generation.ToString());
            var from=DateTimeOffset.UtcNow.AddDays(-2);
            var until=DateTimeOffset.UtcNow.AddDays(days);
            var tech=Approval.Data.Manual.Lines[0].TechnicalBasis;
            var group=new RfqGroupKey(masters?.SupplierCode??"供应甲","BPA","CNY","入库甲",new("PAYMENT",payment,"2"),
                new("PRICING","按行","3"),new("PUR-PO","PUR-PR","1.1"));
            var ratio=new RfqRatio(1,1,new("UOM","EA","1"));
            var rounding=new RfqRounding(4,"HALF_EVEN",new("FIN","ROUND","2"));
            var terms=new RfqTerms("ALL_UNITS","PER_ALLOCATION","CNY","EA","EA","1.000000",
                [new("1","0.000000",null,"12.30450000")],null,null,masters==null
                    ?new("INCLUDED","T1",new("FIN","TAX","3")):new("EXEMPT_WITH_BASIS",null,masters.Exemption),[],
                new(null,null,new DateOnly(2026,12,14).AddDays(deliveryOffset??line),null,"SPECIFIED_DATE",new DateOnly(2026,12,1),null,freight),
                new("END_AT",from,until,null,null),null,new(kind,basis.Id,basis.Version));
            var offer=Element(new { basisRef=basis,group,buyerKey=H.User,orderKind="STANDARD",itemKey=tech.ItemKey,
                technicalBasis=tech,terms,toQuoteUom=ratio,toThresholdUom=ratio,rounding,currencyRef=new PrNativeRef("FIN","CNY",masters?.Currency.Version??"3"),
                supplierRef=new PrNativeRef("BP",group.SupplierKey,masters?.Supplier.Version??"7"),approvedQuantity=search.GetProperty("quantity"),uomCode="EA" });
            var hash=Digest(Canonical(offer));
            var refs=new List<PrNativeRef>();
            async Task Register(PrNativeRef reference,JsonElement value,long seq=1)
            {
                var key=reference.Id;
                await H.Db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO cp6_po_v1.evidence VALUES({H.Tenant},{UseLegal},'BPA',{Approval.Eligibility.Mode},{reference.Owner},{key},
                        {reference.Version},{seq},{Canonical(value)});
                    INSERT INTO cp6_po_v1.evidence_readers VALUES({H.Tenant},'BPA',{reference.Owner},{key},{H.User},{until})
                        ON CONFLICT DO NOTHING
                    """);
            }
            foreach(var issuer in new[]{"SUPPLIER_QUALIFICATION","FINANCE_POLICY","TECHNICAL_USE","UOM_MAPPING"})
            {
                var reference=new PrNativeRef(issuer,Guid.NewGuid().ToString("D"),"2");
                refs.Add(reference);
                if(missing!=issuer) await Register(reference,Element(new { reference,basisRef=basis,contentDigest=hash,
                    legalEntityKey=UseLegal,siteKey="BPA",decision="VALID",validFrom=from,validUntil=until }));
            }
            if(missing!="BASIS") await Register(basis,offer);
            var body=Element(new { selectionRef=selection,basisRef=basis,basisDigest=hash,proofs=refs,
                tenantId=H.Tenant,environmentId=Approval.Eligibility.Mode,legalEntityKey=UseLegal,siteKey="BPA",prId=Pr,
                businessRevision=Version.GetProperty("businessRevision"),prLineId=lineId,grantRef=grant,
                quantity=search.GetProperty("quantity"),uomCode="EA",subject=H.User,validFrom=from,validUntil=until,
                group.SupplierKey,buyerKey=H.User,orderKind="STANDARD",
                selectionAuthorityRef=new PrNativeRef("Main Procurement Policy",Approval.Data.Policy.ToString("D"),"v1") });
            if(malformed)
            {
                var invalid=JsonNode.Parse(Text(body))!.AsObject();
                invalid["proofs"]="非清单";
                body=Element(invalid);
            }
            await Register(selection,body,generation);
            return Element(new { commercialResolutionId=resolution,selectionRef=selection });
        }
        internal async Task Clean()
        {
            Assert.Equal(0,await PrCount(H,"claims"));
            Assert.Equal(0,await H.Db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM cp6_po_v1.orders WHERE tenant_id={H.Tenant}
                """).SingleAsync());
            Assert.Equal(0,await H.Db.PurchaseOrders.CountAsync());
        }
    }

    private static async Task EnableConversion(Harness h,string mode="SIMULATED")
    {
        foreach(var action in new[]{"convert.prepare","commercial.read"}) await GrantLegacyAuthorityAction(h,"pur-pr",action);
        foreach(var action in new[]{"query","source.read","commercial.read"}) await GrantLegacyAuthorityAction(h,"pur-po",action);
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_po_v1.site_access VALUES({h.Tenant},{h.User},{UseLegal},'BPA',{mode},clock_timestamp()+interval '2 hours',NULL)
            """);
    }
    private static async Task<ConversionCase> ConversionReady(Harness h)
    {
        var x=await PrepareDecision(h);
        await EnableMovement(h,true);
        await EnableConversion(h);
        var raw=x.Issue();
        RevisionValue(await x.Receive(raw));
        Assert.Equal("APPLIED",(await x.Apply(raw)).GetProperty("application").GetString());
        return new(h,x,await x.Owner.Revision(x.Pr,"1",default));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02f_dates_stay_on_lines_but_freight_still_splits()
    {
        await using var h=await Seed();
        var c=await ConversionReady(h);
        var first=await c.Issue();
        var same=RevisionValue(await c.Api.ConversionPreview(c.Pr,c.Intent(first,await c.Issue(1)),default));
        Assert.Equal(2,Assert.Single(same.GetProperty("groups").EnumerateArray()).GetProperty("allocations").GetArrayLength());
        var bytes=await h.Db.Database.SqlQuery<byte[]>($"""
            SELECT evidence_bytes AS "Value" FROM cp6_main_owner_v1.pr_conversion_previews WHERE tenant_id={h.Tenant}
            """).SingleAsync();
        var payload=JsonSerializer.Deserialize<JsonElement>(JsonSerializer.Deserialize<JsonElement>(bytes)
            .GetProperty("groups")[0].GetProperty("targetCommercialPayloadCanonicalBytesBase64").GetBytesFromBase64());
        Assert.Equal(2,payload.GetProperty("lines").EnumerateArray().Select(l=>
            l.GetProperty("supplierDelivery").GetProperty("promisedDate").GetString()).Distinct().Count());
        var different=RevisionValue(await c.Api.ConversionPreview(c.Pr,c.Intent(first,await c.Issue(1,freight:"BUYER")),default));
        Assert.Equal(2,different.GetProperty("groups").GetArrayLength());
        await c.Clean();
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02f_bad_selection_does_not_hide_good_sibling()
    {
        await using var h=await Seed();
        var c=await ConversionReady(h);
        await c.Issue(malformed:true);
        var good=await c.Issue();
        var page=RevisionValue(await c.Api.CommercialSearch(c.Pr,c.Search(),default));
        Assert.Equal(good.GetProperty("commercialResolutionId").GetGuid(),
            Assert.Single(page.GetProperty("items").EnumerateArray()).GetProperty("commercialResolutionId").GetGuid());
        await c.Clean();
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02e_A3_search_detail_freeze_split_terms_and_recompute_bytes()
    {
        await using var h=await Seed();
        var c=await ConversionReady(h);
        var a=await c.Issue();
        var b=await c.Issue(1,"60天","AUTHORIZED_EXCEPTION");
        var page=RevisionValue(await c.Api.CommercialSearch(c.Pr,c.Search(),default));
        var item=Assert.Single(page.GetProperty("items").EnumerateArray());
        Assert.Equal(a.GetProperty("commercialResolutionId").GetGuid(),item.GetProperty("commercialResolutionId").GetGuid());
        Assert.DoesNotContain("targetPayloadHash",Text(page));
        Assert.DoesNotContain("mappingRef",Text(page));
        var detail=RevisionValue(await c.Api.CommercialDetail(c.Pr,item.GetProperty("commercialResolutionId").GetGuid(),default));
        Assert.False(detail.GetProperty("isExecutionPermit").GetBoolean());
        Assert.Equal("AVAILABLE",detail.GetProperty("availability").GetString());
        Assert.Equal("3",detail.GetProperty("basisRef").GetProperty("version").GetString());
        var intent=c.Intent(a,b);
        var view=RevisionValue(await c.Api.ConversionPreview(c.Pr,intent,default));
        Assert.False(view.GetProperty("isExecutionPermit").GetBoolean());
        Assert.Equal(2,view.GetProperty("groups").GetArrayLength());
        Assert.All(view.GetProperty("groups").EnumerateArray(),g=>Assert.True(g.GetProperty("eligible").GetBoolean()));
        Assert.DoesNotContain("PASS",Text(view));
        Assert.Equal(Digest(Canonical(intent)),Parse<PrNativeDigest>(view.GetProperty("intentDigest")));
        // 仅隔离库样本，供页面按服务端实际序列化结果核对全部叶子字段。
        if (Environment.GetEnvironmentVariable("CP6_PR_CONVERSION_SAMPLE") is { } path)
        {
            var other=RevisionValue(await c.Api.CommercialDetail(c.Pr,b.GetProperty("commercialResolutionId").GetGuid(),default));
            await using var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write);
            await file.WriteAsync(Canonical(Element(new { page,detail,other,intent,view })));
        }
        var bytes=await h.Db.Database.SqlQuery<byte[]>($"""
            SELECT evidence_bytes AS "Value" FROM cp6_main_owner_v1.pr_conversion_previews WHERE tenant_id={h.Tenant}
            """).SingleAsync();
        var frozen=JsonSerializer.Deserialize<JsonElement>(bytes);
        Assert.Equal(bytes,Canonical(frozen));
        foreach(var g in frozen.GetProperty("groups").EnumerateArray())
        {
            var payload=JsonNode.Parse(g.GetProperty("targetCommercialPayloadCanonicalBytesBase64").GetBytesFromBase64())!.AsObject();
            Assert.Equal("36.9135",payload["lines"]![0]!["goodsAmount"]!.GetValue<string>());
            var digest=payload["payloadHash"]!.GetValue<string>();
            payload.Remove("payloadHash");
            Assert.Equal(digest,Digest(Canonical(Element(payload))).Value);
            var mapping=Assert.Single(g.GetProperty("mappingEvidenceCanonicalBytesBase64").EnumerateArray()).GetBytesFromBase64();
            Assert.Equal(digest,JsonSerializer.Deserialize<JsonElement>(mapping).GetProperty("targetHash").GetString());
            var header=view.GetProperty("groups").EnumerateArray().Single(x=>
                x.GetProperty("previewGroupKey").GetString()==g.GetProperty("previewGroupKey").GetString());
            Assert.Equal(Digest(mapping).Value,header.GetProperty("mappingRefs")[0].GetProperty("id").GetString());
        }
        await c.Clean();
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02e_A4_closed_shape_wrong_owner_wrong_target_and_partial_quantity()
    {
        await using var h=await Seed();
        var c=await ConversionReady(h);
        var a=await c.Issue();
        var body=JsonNode.Parse(Text(c.Intent(a)))!;
        var row=body["allocations"]![0]!;
        foreach(var key in new[]{"targetPayloadHash","mappingRef","commercialBasis","permissions"})
        {
            row["commercialSelection"]![key]="伪造";
            RevisionFailure(await c.Api.ConversionPreview(c.Pr,Element(body),default),400,"FIELD_INVALID");
            row["commercialSelection"]!.AsObject().Remove(key);
        }
        var duplicate=JsonDocument.Parse(Text(body).Replace("\"quantity\":","\"quantity\":\"3\",\"quantity\":")).RootElement;
        RevisionFailure(await c.Api.ConversionPreview(c.Pr,duplicate,default),400,"FIELD_INVALID");
        row["quantity"]="1.80000000";
        RevisionFailure(await c.Api.ConversionPreview(c.Pr,Element(body),default),422,"WHOLE_GRANT_REQUIRED");
        row["quantity"]="3.00000000";
        row["grantRef"]!["owner"]="其他";
        RevisionFailure(await c.Api.ConversionPreview(c.Pr,Element(body),default),422,"WHOLE_GRANT_REQUIRED");
        body["commandDraftId"]="ABCDEFAB-0000-4000-8000-000000000001";
        RevisionFailure(await c.Api.ConversionPreview(c.Pr,Element(body),default),422,"FIELD_INVALID");
        RevisionFailure(await c.Api.CommercialSearch(c.Pr,c.Search(size:21),default),422,"FIELD_INVALID");
        Assert.Equal(0,await PrCount(h,"conversion_previews"));
        await c.Clean();
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02e_B1_estimate_and_missing_finance_never_invent_policy_or_drop_lines()
    {
        await using var h=await Seed();
        var c=await ConversionReady(h);
        Assert.Empty(RevisionValue(await c.Api.CommercialSearch(c.Pr,c.Search(),default)).GetProperty("items").EnumerateArray());
        var a=await c.Issue(missing:"BASIS");
        var b=await c.Issue(1,missing:"FINANCE_POLICY");
        var intent=c.Intent(a,b);
        var result=RevisionValue(await c.Api.ConversionPreview(c.Pr,intent,default));
        var groups=result.GetProperty("groups").EnumerateArray().ToArray();
        Assert.Equal(2,groups.Length);
        Assert.All(groups,g=>{
            Assert.False(g.GetProperty("eligible").GetBoolean());
            Assert.Contains("COMMERCIAL_BASIS_UNRESOLVED",Text(g));
        });
        Assert.Contains("allocations[0]",Text(result));
        Assert.Contains("allocations[1]",Text(result));
        Assert.DoesNotContain("PASS",Text(result));
        await c.Clean();
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02e_B2_missing_technical_unrelated_good_and_no_receipt_quality()
    {
        await using var h=await Seed();
        var c=await ConversionReady(h);
        var a=await c.Issue(kind:"RFQ_QUOTE",missing:"TECHNICAL_USE");
        var b=await c.Issue(1);
        var result=RevisionValue(await c.Api.ConversionPreview(c.Pr,c.Intent(a,b),default));
        Assert.Single(result.GetProperty("groups").EnumerateArray(),g=>g.GetProperty("eligible").GetBoolean());
        Assert.Contains("TECHNICAL_BASIS_UNRESOLVED",Text(result));
        Assert.DoesNotContain("PASS",Text(result));
        await c.Clean();
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02e_B3_current_versions_authority_revoke_and_random_child_same_bytes()
    {
        await using var h=await Seed();
        var c=await ConversionReady(h);
        var a=await c.Issue();
        var id=a.GetProperty("commercialResolutionId").GetGuid();
        var unknown=Text(RevisionFailure(await c.Api.CommercialDetail(c.Pr,Guid.NewGuid(),default),404,"NOT_FOUND"));
        var intent=c.Intent(a);
        RevisionValue(await c.Api.ConversionPreview(c.Pr,intent,default));
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_po_v1.evidence_readers SET valid_until=clock_timestamp()-interval '1 day'
              WHERE tenant_id={h.Tenant} AND kind='FINANCE_POLICY'
            """);
        Assert.Equal(unknown,Text(RevisionFailure(await c.Api.CommercialDetail(c.Pr,id,default),404,"NOT_FOUND")));
        Assert.Equal(unknown,Text(RevisionFailure(await c.Api.CheckConversion(c.Pr,intent,default),404,"NOT_FOUND")));
        Assert.Equal("no-store",c.Api.Response.Headers.CacheControl.ToString());
        await h.Db.Sys_MenuActions.Where(x=>x.ActionCode=="convert.prepare").ExecuteUpdateAsync(s=>s.SetProperty(x=>x.ActionCode,"disabled"));
        Assert.Equal(unknown,Text(RevisionFailure(await c.Api.CommercialSearch(c.Pr,c.Search(),default),404,"NOT_FOUND")));
        Assert.Equal(unknown,Text(RevisionFailure(await c.Api.ConversionPreview(c.Pr,intent,default),404,"NOT_FOUND")));
        await c.Clean();
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02e_B4_versions_paging_stale_selection_and_exact_po_scale()
    {
        await using var h=await Seed();
        var c=await ConversionReady(h);
        var first=await c.Issue();
        for(int i=1;i<=20;i++) await c.Issue(payment:i+"天");
        var page=RevisionValue(await c.Api.CommercialSearch(c.Pr,c.Search(),default));
        Assert.Equal(20,page.GetProperty("items").GetArrayLength());
        var cursor=page.GetProperty("nextCursor").GetString();
        var next=RevisionValue(await c.Api.CommercialSearch(c.Pr,c.Search(cursor:cursor),default));
        Assert.Single(next.GetProperty("items").EnumerateArray());
        Assert.Equal(page.GetProperty("snapshotId").GetGuid(),next.GetProperty("snapshotId").GetGuid());
        RevisionFailure(await c.Api.CommercialSearch(c.Pr,c.Search(1,cursor),default),409,"CURSOR_EXPIRED");
        await c.Issue(generation:2,id:first.GetProperty("commercialResolutionId").GetGuid());
        var stale=RevisionValue(await c.Api.ConversionPreview(c.Pr,c.Intent(first),default));
        Assert.Contains("COMMERCIAL_BASIS_UNRESOLVED",Text(stale));
        Assert.False(stale.GetProperty("groups")[0].GetProperty("eligible").GetBoolean());
        Assert.False(CP6.Core.Services.Pur.PurchaseRequestSourceOwner.ExactPoQuantity(1.0000001m));
        Assert.True(CP6.Core.Services.Pur.PurchaseRequestSourceOwner.ExactPoQuantity(1.00000100m));
        await c.Clean();
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02e_probe_changed_version_must_not_substitute_another_selection()
    {
        await using var h=await Seed();
        var c=await ConversionReady(h);
        var original=await c.Issue();
        var id=original.GetProperty("commercialResolutionId").GetGuid();
        var old=RevisionValue(await c.Api.CommercialDetail(c.Pr,id,default));
        var input=c.Intent(original);
        await c.Issue(payment:"90天",generation:2,id:id);
        var actual=RevisionValue(await c.Api.ConversionPreview(c.Pr,input,default));
        Assert.Equal("no-store",c.Api.Response.Headers.CacheControl.ToString());
        var group=Assert.Single(actual.GetProperty("groups").EnumerateArray());
        Assert.False(group.GetProperty("eligible").GetBoolean());
        var evidence=group.GetProperty("allocations")[0].GetProperty("commercialBasis");
        foreach(var field in new[]{"basisRef","selectionRef"})
            Assert.True(JsonElement.DeepEquals(old.GetProperty(field),evidence.GetProperty(field)),field);
        Assert.True(JsonElement.DeepEquals(actual,RevisionValue(await c.Api.CheckConversion(c.Pr,input,default)).GetProperty("preview")));
        var changed=JsonNode.Parse(Text(input))!;
        changed["commandDraftId"]=Guid.NewGuid();
        var selection=changed["allocations"]![0]!["commercialSelection"]!["selectionRef"]!;
        foreach (var field in new[]{"owner","id","version"})
        {
            var prior=selection[field]!.GetValue<string>();
            selection[field]="未签发";
            RevisionFailure(await c.Api.ConversionPreview(c.Pr,Element(changed),default),422,"COMMERCIAL_SELECTION_MISMATCH");
            Assert.Equal("no-store",c.Api.Response.Headers.CacheControl.ToString());
            selection[field]=prior;
        }
        Assert.Equal(1,await PrCount(h,"conversion_previews"));
        await c.Clean();
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02e_probe_same_terms_group_stable_and_field_loss_hides_every_route()
    {
        await using var h=await Seed();
        var c=await ConversionReady(h);
        var first=await c.Issue(kind:"RFQ_QUOTE");
        var second=await c.Issue(1,deliveryOffset:0);
        var intent=c.Intent(first,second);
        var view=RevisionValue(await c.Api.ConversionPreview(c.Pr,intent,default));
        var group=Assert.Single(view.GetProperty("groups").EnumerateArray());
        Assert.True(group.GetProperty("eligible").GetBoolean());
        Assert.Equal(2,group.GetProperty("allocations").GetArrayLength());
        var again=JsonNode.Parse(Text(c.Intent(first,second)))!;
        var allocations=again["allocations"]!.AsArray();
        again["allocations"]=new JsonArray(allocations[1]!.DeepClone(),allocations[0]!.DeepClone());
        var reversed=RevisionValue(await c.Api.ConversionPreview(c.Pr,Element(again),default));
        var next=Assert.Single(reversed.GetProperty("groups").EnumerateArray());
        foreach (var field in new[]{"previewGroupKey","commercialPayloadHash"})
            Assert.Equal(group.GetProperty(field).GetString(),next.GetProperty(field).GetString());
        static string[] Ordered(JsonElement g)=>g.GetProperty("allocations").EnumerateArray()
            .Select(row=>row.GetProperty("grantRef").GetProperty("id").GetString()!).ToArray();
        Assert.Equal(Ordered(group).Order(StringComparer.Ordinal),Ordered(next));
        var invalid=JsonNode.Parse(Text(intent))!;
        invalid["expectedBusinessRevision"]="19";
        RevisionFailure(await c.Api.ConversionPreview(c.Pr,Element(invalid),default),409,"INTENT_PAYLOAD_CONFLICT");
        Assert.Equal("no-store",c.Api.Response.Headers.CacheControl.ToString());
        invalid["commandDraftId"]=Guid.NewGuid();
        RevisionFailure(await c.Api.ConversionPreview(c.Pr,Element(invalid),default),412,"VERSION_CHANGED");
        Assert.Equal("no-store",c.Api.Response.Headers.CacheControl.ToString());
        invalid["authority"]=true;
        RevisionFailure(await c.Api.ConversionPreview(c.Pr,Element(invalid),default),400,"FIELD_INVALID");
        Assert.Equal("no-store",c.Api.Response.Headers.CacheControl.ToString());
        var id=first.GetProperty("commercialResolutionId").GetGuid();
        string NotFound(Microsoft.AspNetCore.Mvc.IActionResult result)
        {
            Assert.Equal("no-store",c.Api.Response.Headers.CacheControl.ToString());
            return Text(RevisionFailure(result,404,"NOT_FOUND"));
        }
        var missing=NotFound(await c.Api.CommercialDetail(Guid.NewGuid(),id,default));
        h.Db.Sys_RoleFieldPerms.Add(new() { RoleId=72,ResourceKey="pur-po",FieldName="Commercial",Access=3 });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        Assert.Equal(missing,NotFound(await c.Api.CommercialDetail(c.Pr,id,default)));
        Assert.Equal(missing,NotFound(await c.Api.CommercialSearch(c.Pr,c.Search(),default)));
        Assert.Equal(missing,NotFound(await c.Api.CheckConversion(c.Pr,intent,default)));
        Assert.Equal(missing,NotFound(await c.Api.ConversionPreview(c.Pr,intent,default)));
        await c.Clean();
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02e_probe_handoff_actor_is_excluded_after_cancel_line()
    {
        await using var h=await Seed();
        var f=await ConfigurePr(h);
        await EnableMovement(h);
        var peer=await MovementPeer(h,"pr-second-handler");
        var proof=new MovementProof { Ended=true };
        var owner=PrOwner(h,h.Db,f.Participant,cancel:proof);
        var pr=(await owner.CreateManual(Element(f.Manual),default)).GetProperty("resource").GetProperty("id").GetGuid();
        var first=await owner.Revision(pr,"1",default);
        var line=first.GetProperty("lines")[0];
        var grant=line.GetProperty("sourceShares")[0].GetProperty("grantRef").GetProperty("id").GetGuid();
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_shares SET state='UNKNOWN',version=version+1
              WHERE tenant_id={h.Tenant} AND grant_id={grant}
            """);
        var id=Guid.NewGuid();
        var input=RevisionBody(id,first,[new { kind="CANCEL_LINE",prLineId=line.GetProperty("prLineId"),reason="取消本行" }],remarks:null!);
        RevisionValue(await RevisionController(owner,id).Revise(pr,input,default),202);
        await using var db=server.Context(new CP6.Core.Services.Common.TenantContext { CurrentTenantId=h.Tenant });
        var other=PrOwner(peer,db,f.Participant,cancel:proof);
        var draft=await other.ReadDraft(pr,null,default);
        proof.Complete=true;
        var resume=Element(new {schema=PrIntakeWire.Manual,commandId=id,action="RESUME",expectedRowVersion=draft.GetProperty("rowVersion")});
        var result=RevisionValue(await RevisionController(other,id).Cancel(pr,resume,default));
        Assert.Equal("LINES_CANCELLED",result.GetProperty("effect").GetString());
        var eligibility=new IsolatedPrApproval(h.Tenant,pr,h.User,f.Manual.Lines[0]){Reviewer=peer.User};
        var check=PrOwner(h,h.Db,f.Participant,approval:eligibility);
        Assert.Contains("INDEPENDENT_APPROVER_REQUIRED",Text(await check.Validation(pr,false,default)));
        eligibility.Reviewer=Guid.NewGuid();
        Assert.DoesNotContain("INDEPENDENT_APPROVER_REQUIRED",Text(await check.Validation(pr,false,default)));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02e_C1_restart_same_draft_race_expiry_and_tamper()
    {
        await using var h=await Seed();
        var c=await ConversionReady(h);
        var intent=c.Intent(await c.Issue());
        await using var db=server.Context(new CP6.Core.Services.Common.TenantContext { CurrentTenantId=h.Tenant });
        var peer=RevisionController(PrOwner(h,db,c.Approval.Data.Participant));
        Assert.Equal("NOT_RECORDED",RevisionValue(await peer.CheckConversion(c.Pr,intent,default)).GetProperty("state").GetString());
        var race=await Task.WhenAll(c.Api.ConversionPreview(c.Pr,intent,default),peer.ConversionPreview(c.Pr,intent,default));
        var saved=RevisionValue(race[0]);
        Assert.True(JsonElement.DeepEquals(saved,RevisionValue(race[1])));
        Assert.Equal(1,await PrCount(h,"conversion_previews"));
        var recovered=RevisionValue(await peer.CheckConversion(c.Pr,intent,default));
        Assert.True(JsonElement.DeepEquals(saved,recovered.GetProperty("preview")));
        var changed=JsonNode.Parse(Text(intent))!;
        changed["allocations"]![0]!["quantity"]="2.10000000";
        RevisionFailure(await c.Api.ConversionPreview(c.Pr,Element(changed),default),409,"INTENT_PAYLOAD_CONFLICT");
        var later=RevisionController(PrOwner(h,db,c.Approval.Data.Participant,clock:new MovementClock(DateTimeOffset.UtcNow.AddMinutes(11))));
        RevisionFailure(await later.ConversionPreview(c.Pr,intent,default),410,"PREVIEW_EXPIRED");
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            ALTER TABLE cp6_main_owner_v1.pr_conversion_previews DISABLE TRIGGER immutable;
            UPDATE cp6_main_owner_v1.pr_conversion_previews SET evidence_bytes=output_bytes WHERE tenant_id={h.Tenant};
            ALTER TABLE cp6_main_owner_v1.pr_conversion_previews ENABLE TRIGGER immutable
            """);
        RevisionFailure(await peer.CheckConversion(c.Pr,intent,default),503,"ORIGINAL_UNAVAILABLE");
        await c.Clean();
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02e_C2_wrong_round_unknown_share_and_pending_cancel()
    {
        await using var h=await Seed();
        var c=await ConversionReady(h);
        var intent=c.Intent(await c.Issue());
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_heads SET approval_round=approval_round+1 WHERE tenant_id={h.Tenant} AND pr_id={c.Pr}
            """);
        RevisionFailure(await c.Api.ConversionPreview(c.Pr,intent,default),409,"PR_APPROVAL_REQUIRED");
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_heads SET approval_round=approval_round-1,approval='WITHDRAW_PENDING'
                WHERE tenant_id={h.Tenant} AND pr_id={c.Pr}
            """);
        RevisionFailure(await c.Api.CommercialSearch(c.Pr,c.Search(),default),409,"PR_APPROVAL_REQUIRED");
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_heads SET approval='APPLIED',document_state='CANCEL_PENDING'
                WHERE tenant_id={h.Tenant} AND pr_id={c.Pr}
            """);
        RevisionFailure(await c.Api.ConversionPreview(c.Pr,intent,default),409,"PR_APPROVAL_REQUIRED");
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_heads SET document_state='APPROVED' WHERE tenant_id={h.Tenant} AND pr_id={c.Pr};
            UPDATE cp6_main_owner_v1.pr_shares SET state='UNKNOWN',version=version+1 WHERE tenant_id={h.Tenant}
            """);
        RevisionFailure(await c.Api.ConversionPreview(c.Pr,intent,default),409,"SOURCE_VERSION_CONFLICT");
        Assert.Equal(0,await PrCount(h,"conversion_previews"));
        await c.Clean();
    }

    private static async Task<ConversionCase> ApproveForConversion(Harness h,PrFixture f,Guid pr,string revision,string mode="SIMULATED")
    {
        var eligibility=new IsolatedPrApproval(h.Tenant,pr,h.User,f.Manual.Lines[0]) { Mode=mode };
        var registry=new DecisionRegistry(eligibility,h.Tenant,pr,h.User);
        var owner=PrOwner(h,h.Db,f.Participant,approval:registry);
        var id=Guid.NewGuid();
        var api=RevisionController(owner,id);
        registry.Trusted=api.HttpContext;
        var context=RevisionValue(await api.ApprovalContext(pr,default));
        var result=RevisionValue(await api.Submit(pr,SubmitBody(id,context),default),202);
        var sent=ApprovalSubmissionWireV2.Parse(await owner.Submission(pr,result.GetProperty("submissionId").GetGuid(),default)).Value;
        var x=new DecisionCase(f,pr,owner,eligibility,registry,sent,api);
        var raw=x.Issue();
        RevisionValue(await x.Receive(raw));
        Assert.Equal("APPLIED",(await x.Apply(raw)).GetProperty("application").GetString());
        return new(h,x,await owner.Revision(pr,revision,default));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02e_probe_real_whole_leaf_seventh_decimal_and_hard_delivery()
    {
        await using var h=await Seed();
        var f=await ConfigurePr(h);
        await EnableMovement(h);
        await EnableConversion(h);
        var v=await MovementDraft(f,"2.00000001","2026-12-15","HARD");
        var c=await ApproveForConversion(h,f,PrOf(v),"1");
        foreach(var (offset,code) in new[]{(0,"QUANTITY_NOT_EXACT"),(4,"DELIVERY_UNPROVEN")})
        {
            var choice=await c.Issue(deliveryOffset:offset);
            var view=RevisionValue(await c.Api.ConversionPreview(c.Pr,c.Intent(choice),default));
            var group=Assert.Single(view.GetProperty("groups").EnumerateArray());
            Assert.False(group.GetProperty("eligible").GetBoolean());
            Assert.Equal(code,group.GetProperty("issues")[0].GetProperty("code").GetString());
            Assert.Equal("2.00000001",group.GetProperty("allocations")[0].GetProperty("quantity").GetString());
        }
        await c.Clean();
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02e_C3_N01_split_retired_parent_and_reapproved_sixty_forty()
    {
        await using var h=await Seed();
        var f=await ConfigurePr(h);
        await EnableMovement(h);
        await EnableConversion(h);
        var first=await MovementDraft(f);
        var before=await ApproveForConversion(h,f,PrOf(first),"1");
        var initial=before.Intent(await before.Issue());
        RevisionValue(await before.Api.ConversionPreview(before.Pr,initial,default));
        var split=await Move(before.Approval.Owner,before.Version);
        RevisionFailure(await before.Api.CommercialSearch(before.Pr,before.Search(),default),409,"PR_APPROVAL_REQUIRED");
        var retained=await ApproveForConversion(h,f,before.Pr,"2");
        var other=await ApproveForConversion(h,f,PrOf(split.GetProperty("headResults")[1]),"1");
        RevisionFailure(await retained.Api.CommercialSearch(before.Pr,before.Search(),default),422,"WHOLE_GRANT_REQUIRED");
        var quantities=new List<string>();
        foreach(var c in new[]{retained,other})
        {
            var intent=c.Intent(await c.Issue(payment:c==retained?"30天":"60天"));
            var view=RevisionValue(await c.Api.ConversionPreview(c.Pr,intent,default));
            var group=Assert.Single(view.GetProperty("groups").EnumerateArray());
            Assert.True(group.GetProperty("eligible").GetBoolean());
            quantities.Add(group.GetProperty("allocations")[0].GetProperty("quantity").GetString()!);
            Assert.Equal(c.Version.GetProperty("businessRevision").GetString(),view.GetProperty("businessRevision").GetString());
        }
        Assert.Equal(new[]{"60.00000000","40.00000000"},quantities);
        await before.Clean();
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02e_C4_two_connections_head_advance_and_no_staged_recovery()
    {
        await using var h=await Seed();
        var c=await ConversionReady(h);
        var intent=c.Intent(await c.Issue());
        await using var peer=server.Context(new CP6.Core.Services.Common.TenantContext { CurrentTenantId=h.Tenant });
        var reader=RevisionController(PrOwner(h,peer,c.Approval.Data.Participant));
        await using(var tx=await h.Db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable))
        {
            await tx.CreateSavepointAsync("staged");
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE cp6_main_owner_v1.pr_heads SET control_version=control_version+1 WHERE tenant_id={h.Tenant} AND pr_id={c.Pr}
                """);
            RevisionFailure(await c.Api.ConversionPreview(c.Pr,intent,default),503,"OWNER_PARTICIPANT_UNPROVEN");
            await tx.RollbackToSavepointAsync("staged");
            RevisionFailure(await c.Api.CheckConversion(c.Pr,intent,default),503,"OWNER_PARTICIPANT_UNPROVEN");
            await tx.ReleaseSavepointAsync("staged");
            RevisionFailure(await c.Api.CheckConversion(c.Pr,intent,default),503,"OWNER_PARTICIPANT_UNPROVEN");
            await tx.RollbackAsync();
        }
        await using(var tx=await h.Db.Database.BeginTransactionAsync())
        {
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE cp6_main_owner_v1.pr_heads SET control_version=control_version+1 WHERE tenant_id={h.Tenant} AND pr_id={c.Pr}
                """);
            var racing=reader.ConversionPreview(c.Pr,intent,default);
            await tx.CommitAsync();
            RevisionFailure(await racing,412,"VERSION_CHANGED");
        }
        Assert.Equal(0,await PrCount(h,"conversion_previews"));
        await c.Clean();
    }

    [CurrentPermissionPostgresFact]
    public Task WP07_02e_D2_direct_group_member_commits_and_loses_read_after_revocation()=>ConversionRole(false);

    [CurrentPermissionPostgresFact]
    public Task WP07_02f_D3_ordinary_member_starts_real_preparation_and_loses_read_after_revocation()=>ConversionRole(true);

    private static async Task<(string Group,string Member)> InstallConversionRole(Harness h,bool execute)
    {
        var db=h.Db.Database;
        var group="pr_prepare_"+Guid.NewGuid().ToString("N");
        var member="pr_member_"+Guid.NewGuid().ToString("N");
        var version="pr_limited_"+Guid.NewGuid().ToString("N");
        string[] names=["Sys_User","Sys_Role","Sys_Dept","Sys_UserRole","Sys_RoleMenu","Sys_Menu","Sys_MenuAction",
            "Sys_RoleAction","Sys_RoleDataScope","Sys_RoleFieldPerm","Sys_Tenant"];
        var tables=h.Db.Model.GetEntityTypes().Where(e=>names.Contains(e.ClrType.Name))
            .Select(e=>"public.\""+e.GetTableName()+"\"").ToArray();
        await using var cmd=db.GetDbConnection().CreateCommand();
        cmd.CommandText=$"""
            CREATE ROLE {group} NOLOGIN;
            CREATE ROLE {member} LOGIN INHERIT;
            CREATE ROLE {version} NOLOGIN;
            GRANT {group} TO {member};
            GRANT USAGE ON SCHEMA public,cp6_main_owner_v1,cp6_authentication_v1,cp6_platform_admin_guard_v1,cp6_po_v1,cp6_pur_gr_v1 TO {group};
            GRANT SELECT ON {string.Join(",",tables)},cp6_authentication_v1.identity_admission_revisions,
                cp6_platform_admin_guard_v1.root,cp6_main_owner_v1.pr_installations,cp6_main_owner_v1.pr_claims,
                cp6_main_owner_v1.pr_po_dispositions,cp6_po_v1.portions,cp6_po_v1.evidence_readers,cp6_po_v1.evidence,
                cp6_po_v1.site_access,cp6_main_owner_v1.pr_lineage_edges,cp6_main_owner_v1.pr_movement_heads,
                cp6_main_owner_v1.pr_cancel_work,cp6_main_owner_v1.pr_returns,cp6_main_owner_v1.pr_cancel_results,
                cp6_main_owner_v1.pr_decision_streams,cp6_main_owner_v1.pr_decision_inbox,cp6_main_owner_v1.pr_submissions,
                cp6_main_owner_v1.pr_application_receipts TO {group};
            GRANT UPDATE(revision) ON cp6_platform_admin_guard_v1.root TO {group};
            GRANT EXECUTE ON FUNCTION cp6_authentication_v1.acquire(),cp6_platform_admin_guard_v1.acquire(),
                cp6_main_owner_v1.pr_access_for(uuid,uuid),cp6_main_owner_v1.pr_options_for(uuid,uuid,text),
                cp6_main_owner_v1.pr_registry_for(uuid,jsonb),cp6_pur_gr_v1.committed_tuple(xid) TO {group};
            GRANT SELECT,INSERT ON cp6_main_owner_v1.operations,cp6_main_owner_v1.pr_heads,cp6_main_owner_v1.pr_revisions,
                cp6_main_owner_v1.pr_slots,cp6_main_owner_v1.pr_lines,cp6_main_owner_v1.pr_roots,cp6_main_owner_v1.pr_shares,
                cp6_main_owner_v1.pr_assignments,cp6_main_owner_v1.pr_outbox,cp6_main_owner_v1.pr_changes,cp6_main_owner_v1.pr_previews TO {group};
            GRANT UPDATE(root_id) ON cp6_main_owner_v1.pr_roots TO {group};
            GRANT UPDATE(state,version) ON cp6_main_owner_v1.pr_shares TO {group};
            GRANT UPDATE(control_version) ON cp6_main_owner_v1.pr_heads TO {group};
            GRANT SELECT ON cp6_main_owner_v1.pr_revisions,cp6_po_v1.evidence TO {version};
            """;
        await cmd.ExecuteNonQueryAsync();
        if(execute)
        {
            cmd.CommandText=$"""
                GRANT USAGE ON SCHEMA cp6_scope_authorization_v1 TO {group};
                GRANT INSERT ON cp6_main_owner_v1.pr_claims TO {group};
                GRANT SELECT,INSERT ON cp6_po_v1.preparations,cp6_po_v1.commands TO {group};
                GRANT SELECT ON cp6_po_v1.orders,cp6_po_v1.events,cp6_po_v1.lines,cp6_po_v1.schedules TO {group};
                """;
            await cmd.ExecuteNonQueryAsync();
        }
        await h.Db.GetService<IMigrator>().MigrateAsync();
        Assert.Equal(0,await db.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
            WHERE c.relnamespace='cp6_main_owner_v1'::regnamespace AND c.relname LIKE 'pr_conversion_%'
              AND (a.grantee=0 OR a.grantee IN (SELECT oid FROM pg_roles WHERE rolname IN ({version},{member})))
            """).SingleAsync());
        return (group,member);
    }

    private async Task ConversionRole(bool execute)
    {
        var database=await server.CreateIsolatedDatabaseAsync("20270119100000_PurchaseRequestMovementsV1");
        await using var h=await SeedForDatabase(database);
        var c=await ConversionReady(h);
        var intent=c.Intent(await c.Issue());
        var api=execute?await ConversionController(c):c.Api;
        var db=h.Db.Database;
        var (group,member)=await InstallConversionRole(h,execute);
        await using var cmd=db.GetDbConnection().CreateCommand();
        cmd.CommandText=$"SET ROLE {member}";
        await cmd.ExecuteNonQueryAsync();
        try
        {
            RevisionValue(await c.Api.CommercialSearch(c.Pr,c.Search(),default));
            var view=RevisionValue(await c.Api.ConversionPreview(c.Pr,intent,default));
            RevisionValue(await c.Api.CheckConversion(c.Pr,intent,default));
            Guid? batch=null;
            if(execute)
            {
                var id=Guid.NewGuid();
                api.Request.Headers["Idempotency-Key"]=id.ToString("D");
                var result=RevisionValue(await api.StartConversion(c.Pr,ConversionCommand(c,view,id),default),201);
                Assert.NotEqual(Guid.Empty,result.GetProperty("groups")[0].GetProperty("preparationId").GetGuid());
                batch=result.GetProperty("batchId").GetGuid();
                RevisionValue(await api.ConversionBatch(batch.Value,default));
            }
            cmd.CommandText=$"RESET ROLE; REVOKE {group} FROM {member}; SET ROLE {member}";
            await cmd.ExecuteNonQueryAsync();
            RevisionFailure(await c.Api.CheckConversion(c.Pr,intent,default),404,"NOT_FOUND");
            if(batch.HasValue) RevisionFailure(await api.ConversionBatch(batch.Value,default),404,"NOT_FOUND");
        }
        finally { await db.ExecuteSqlRawAsync("RESET ROLE"); }
        await c.Clean();
    }

    private sealed class ConversionRetry : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
    {
        internal int Hits;
        internal int Locks;
        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> NonQueryExecutingAsync(
            System.Data.Common.DbCommand command,Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result,CancellationToken cancellationToken=default)
        {
            if(command.CommandText.Contains("ORDER BY r.root_id FOR UPDATE")) Locks++;
            if(command.CommandText.Contains("INSERT INTO cp6_main_owner_v1.pr_conversion_control") && Hits++==0)
                command.CommandText=command.CommandText.Replace("INSERT INTO cp6_main_owner_v1.pr_conversion_control",
                    "DO $$ BEGIN RAISE EXCEPTION '模拟中止' USING ERRCODE='40001'; END $$; INSERT INTO cp6_main_owner_v1.pr_conversion_control");
            return base.NonQueryExecutingAsync(command,eventData,result,cancellationToken);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02e_D4_second_insert_aborts_then_retries_both_and_locks_once_per_attempt()
    {
        var retry=new ConversionRetry();
        await using var h=await Seed(retry);
        var c=await ConversionReady(h);
        var intent=c.Intent(await c.Issue(),await c.Issue(1));
        retry.Locks=0;
        RevisionValue(await c.Api.ConversionPreview(c.Pr,intent,default));
        Assert.Equal(2,retry.Hits);
        Assert.Equal(2,retry.Locks);
        Assert.Equal(1,await PrCount(h,"conversion_previews"));
        Assert.Equal(1,await PrCount(h,"conversion_control"));
        await c.Clean();
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02e_D3_commit_ack_loss_and_same_transaction_inspection()
    {
        var fault=new PrLostAcknowledgment();
        await using var h=await Seed(fault);
        var c=await ConversionReady(h);
        var intent=c.Intent(await c.Issue());
        fault.Armed=true;
        RevisionFailure(await c.Api.ConversionPreview(c.Pr,intent,default),503,"OPERATIONS_OUTCOME_UNKNOWN");
        var answer=RevisionValue(await c.Api.CheckConversion(c.Pr,intent,default));
        var view=answer.GetProperty("preview");
        Assert.Equal("RECORDED",answer.GetProperty("state").GetString());
        await using(var tx=await h.Db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable))
        {
            var bytes=await c.Approval.Owner.ConversionOriginal(tx.GetDbTransaction(),c.Pr,
                view.GetProperty("previewToken").GetGuid(),Parse<PrNativeDigest>(view.GetProperty("intentDigest")),default);
            Assert.NotEmpty(bytes);
            await tx.RollbackAsync();
        }
        Assert.Equal(1,await PrCount(h,"conversion_previews"));
        Assert.True(JsonElement.DeepEquals(view,RevisionValue(await c.Api.ConversionPreview(c.Pr,intent,default))));
        await c.Clean();
    }
}
