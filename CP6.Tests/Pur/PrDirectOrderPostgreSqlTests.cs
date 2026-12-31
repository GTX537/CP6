using System.Data.Common;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;
using CP6.WebApi.Controllers.Pur;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Po = CP6.Core.Services.Pur.PurchaseOrderCommercialOwner;
using static CP6.Core.Services.Pur.PrIntakeWire;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private sealed record DirectMasters(string SupplierCode,RfqMapping Supplier,RfqMapping Product,RfqMapping Currency,
        RfqRef Exemption,IDataProtectionProvider Protection);

    private sealed record DirectCase(ConversionCase Case,DirectMasters Masters,PrSourceController Api,Po Orders,
        JsonElement Intent,JsonElement Preview,JsonElement Start,JsonElement Batch)
    {
        internal Harness H=>Case.H;
        internal Guid Id=>Batch.GetProperty("batchId").GetGuid();
        internal JsonElement Group(int quantity)=>Batch.GetProperty("groups").EnumerateArray().Single(g=>
            g.GetProperty("frozen").GetProperty("value").GetProperty("allocations").EnumerateArray()
                .Sum(r=>Quantity(r.GetProperty("quantity").GetString()!))==quantity);
        internal async Task<JsonElement> Read()=>RevisionValue(await Api.ConversionBatch(Id,default));
    }

    private static async Task<JsonElement> ContinueDirect(PrSourceController api,JsonElement group)
    {
        var id=Guid.NewGuid();
        api.Request.Headers["Idempotency-Key"]=id.ToString("D");
        var reply=await api.ResumeConversion(group.GetProperty("groupId").GetGuid(),Element(new {
            schema=PrIntakeWire.Manual,commandId=id,expectedGroupState=group.GetProperty("state"),
            expectedGroupRowVersion=group.GetProperty("rowVersion"),reason="按原组核对采购单依据和办理结果"}),default);
        if(reply is Microsoft.AspNetCore.Mvc.ObjectResult failure)
            Assert.Fail($"续办返回 {failure.StatusCode}，原因 {Element(failure.Value).GetProperty("code")}。");
        return RevisionValue(reply);
    }

    private static void ExpectDirect(JsonElement group,string expected)
    {
        var actual=group.GetProperty("state").GetString();
        Assert.True(actual==expected,$"预期 {expected}，收到 {actual}，原因 {group.GetProperty("errorCode")}。");
    }

    // 仅模拟隔离库的外部专业签发。不可写入申请状态、准备、占用、采购单、处置或结果。
    private static async Task IssueExternal(Harness h,RfqRef reference,object body,long generation=1)
    {
        var bytes=Po.Canonical(body);
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_po_v1.evidence VALUES ({h.Tenant},{UseLegal},'BPA','REAL',{reference.Owner},
                {reference.Id},{reference.Version},{generation},{bytes});
            INSERT INTO cp6_po_v1.evidence_readers VALUES ({h.Tenant},'BPA',{reference.Owner},{reference.Id},
                {h.User},clock_timestamp()+interval '2 hours') ON CONFLICT DO NOTHING
            """);
    }

    private static (PrSourceController Api,Po Orders) DirectController(ConversionCase c,DirectMasters masters,TimeProvider? clock=null)
    {
        var h=c.H;
        var catalog=new AuthorizationCatalogStoreV1();
        catalog.RegisterScope("pur-po","采购订单",[1,2,3,4,5],1);
        catalog.RegisterFields("pur-po",Po.PermissionFields);
        foreach(var menu in new[]{"product","currency-policy","erp-business-partner","wms-stock","wms-inbound-receipt"})
        {
            catalog.RegisterScope(menu,menu,[1,2,3,4,5],5);
            catalog.RegisterFields(menu,menu.StartsWith("wms-")?[new("UnitPrice","单价")]:
                menu=="erp-business-partner"?BusinessPartnerWorkspaceV1.PermissionFields:[]);
        }
        catalog.Seal();
        var http=new OperationsHttp { HttpContext=h.Http };
        var authority=new OperationsOwnerV1(h.Db,http,_=>Task.FromResult(h.User),catalog.Capture);
        PoWorkParticipants? ports=null;
        var po=new Po(h.Db,authority,http,null!,c.Approval.Owner,clock??TimeProvider.System,
            UseWorkspace(h,h.Db,masters.Protection),masters.Protection,workParticipants:()=>ports!) { Catalog=catalog.Capture };
        var gr=new GoodsReceiptProviderV1(h.Db,authority,po,null);
        var sequence=new WmsSequenceService(h.Db);
        var inbound=new InboundService(h.Db,sequence,new StockMovementService(h.Db,sequence,owner:authority),
            owner:authority,receiptSources:new([gr])).ReceiptProtocol;
        ports=new(gr,inbound);
        var services=new ServiceCollection().AddSingleton(c.Approval.Owner).AddSingleton(po).BuildServiceProvider();
        return (new PrSourceController { ControllerContext=new(){ HttpContext=new DefaultHttpContext { RequestServices=services } } },po);
    }

    private async Task<DirectCase> StartDirect(Harness h,bool together=false,Func<Task>? beforeStart=null,bool pending=false)
    {
        var db=h.Db;
        var physical=await PhysicalReturnSetup(h,false);
        var item=await db.OutboundOrderDetails.AsNoTracking().Where(l=>l.Id==Guid.Parse(physical.Case.ShipmentLineId))
            .Select(l=>l.ProductCd).SingleAsync();
        await ProvisionWorkspaceAfterIdentity(h,false,false,UseLegal);
        foreach(var field in new[]{"purchaseFractionDiv","purchaseTaxFractionDiv","supplyConsignDiv","purchaseLotSplitDiv"})
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO main_bp.option_values VALUES({h.Tenant},{UseLegal},{field},'1','模拟采购值',
                    {BusinessPartnerWorkspaceV1.DirectoryOwner},{field},'1',{RfqCommercialWire.Hash(System.Text.Encoding.UTF8.GetBytes(field))},true)
                """);
        await EnablePartnerUse(db,h.Tenant);
        var protection=new EphemeralDataProtectionProvider();
        var supplier=await CreateUsePartner(h,protection,["Supplier","AccountsPayable","PaymentSchedule","Payment"],
            ["SUPPLIER_AP","AP_SCHEDULE","SCHEDULE_PAYEE"],values:new()
            {
                ["supplierPattern"]="5",["deliveryConfirmFlg"]=true,["purchaseFractionDiv"]="1",["purchaseTaxFractionDiv"]="1",
                ["supplyConsignDiv"]="1",["purchaseLotSplitDiv"]="1",["paymentScheduleDeptCd"]="DEP",["paymentClosingDay1"]=99
            });
        var product=await ProductIdentity(h).ReadAsync(await db.ProductMasters.Where(p=>p.ProductCd==item).Select(p=>p.Id).SingleAsync());
        await GrantCurrencyPolicy(h);
        var currency=await MakeCurrency(Currencies(h),CurrencyInput("CNY"));
        var supplierHash=await db.Database.SqlQuery<string>($"""
            SELECT content_hash AS "Value" FROM main_bp.profile_revisions WHERE tenant_id={h.Tenant} AND bp_id={supplier.Id} AND revision=1
            """).SingleAsync();
        var masters=new DirectMasters(supplier.Code,new(BusinessPartnerWorkspaceV1.DirectoryOwner,supplier.Id,"1",supplierHash),
            new(product.Reference.Owner,product.ProductId,product.Version,product.Digest),
            new(currency.Reference.Owner,currency.Reference.Id,currency.Reference.Version,currency.Reference.Digest),
            new("FIN",Guid.NewGuid().ToString("D"),"1"),protection);
        var f=await ConfigurePr(h,protector:protection,environment:"REAL",item:item);
        await EnableMovement(h);
        await EnableConversion(h,"REAL");
        if(!await db.Pub_DocSequences.AnyAsync(s=>s.BizKey=="PO"))
        {
            db.Pub_DocSequences.Add(new(){BizKey="PO",Prefix="PO",DateFormat="yyyyMMdd",SeqLength=4,ResetCycle=0});
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
        }
        var request=f.Manual with { Lines=[f.Manual.Lines[0] with {Quantity="60.00000000"},
            f.Manual.Lines[1] with {Quantity="40.00000000",RequiredDate="2026-12-19"}] };
        var pr=(await f.Owner.CreateManual(Element(request),default)).GetProperty("resource").GetProperty("id").GetGuid();
        var c=await ApproveForConversion(h,f,pr,"1","REAL");
        await ConversionController(c);
        var (api,orders)=DirectController(c,masters);
        var tech=request.Lines[0].TechnicalBasis;
        var revision=tech.RevisionRef!;
        var proof=tech.EvidenceRef!;
        var authority=new RfqRef("SIMULATED_PLM",Guid.NewGuid().ToString("D"),"1");
        await IssueExternal(h,authority,new { purpose="隔离模拟技术签发" });
        await IssueExternal(h,new(revision.Owner,revision.Id,revision.Version),new {item});
        await IssueExternal(h,new(proof.Owner,proof.Id,proof.Version),new RfqTechnicalProof(item,"BPA","PURCHASE",
            new(revision.Owner,revision.Id,revision.Version),tech.Result,DateTimeOffset.UtcNow.AddDays(-1),DateTimeOffset.UtcNow.AddDays(1),authority));
        await IssueExternal(h,masters.Exemption,new { purpose="隔离模拟免税依据" });
        var intent=c.Intent(await c.Issue(masters:masters),await c.Issue(1,together?"30天":"90天",masters:masters));
        if(beforeStart!=null) await beforeStart();
        var view=RevisionValue(await api.ConversionPreview(pr,intent,default));
        var command=Guid.NewGuid();
        api.Request.Headers["Idempotency-Key"]=command.ToString("D");
        var start=ConversionCommand(c,view,command);
        var batch=RevisionValue(await api.StartConversion(pr,start,default),pending?202:201);
        Assert.Equal(pending?"PENDING":"BLOCKED",batch.GetProperty("state").GetString());
        return new(c,masters,api,orders,intent,view,start,batch);
    }

    private static async Task<PoAuthorizedBundle> AuthorizeDirect(DirectCase d,JsonElement group,
        Func<PoAuthorizedBundle,PoAuthorizedBundle>? change=null)
    {
        var h=d.H;
        var prepared=group.GetProperty("preparationId").GetGuid();
        var raw=await h.Db.Database.SqlQuery<byte[]>($"""
            SELECT body AS "Value" FROM cp6_po_v1.preparations WHERE tenant_id={h.Tenant} AND id={prepared} AND generation=1
            """).SingleAsync();
        var draft=RfqCommercialWire.Parse<Po.PreparationInput>(raw);
        var frozen=group.GetProperty("frozen").GetProperty("value");
        var targets=JsonSerializer.Deserialize<JsonElement>(frozen.GetProperty("targetCommercialPayloadCanonicalBytesBase64")
            .GetBytesFromBase64()).GetProperty("lines");
        var creation=Guid.NewGuid();
        RfqRef Ref(string owner)=>new(owner,creation.ToString("D"),"1");
        var refs=new HashSet<RfqRef>();
        var lines=new List<PoAuthorizedLine>();
        foreach(var line in draft.Lines)
        {
            var index=lines.Count;
            var allocation=frozen.GetProperty("allocations")[index];
            var mapping=JsonSerializer.Deserialize<JsonElement>(frozen.GetProperty("mappingEvidenceCanonicalBytesBase64")[index].GetBytesFromBase64());
            var target=targets[index];
            var basis=line.CommercialEvidenceRef!;
            var offer=JsonSerializer.Deserialize<JsonElement>(await h.Db.Database.SqlQuery<byte[]>($"""
                SELECT body AS "Value" FROM cp6_po_v1.evidence WHERE tenant_id={h.Tenant} AND kind={basis.Owner}
                    AND source_key={basis.Id} AND version={basis.Version}
                """).SingleAsync());
            var terms=Parse<RfqTerms>(offer.GetProperty("terms"));
            var tech=offer.GetProperty("technicalBasis").GetProperty("evidenceRef").Deserialize<RfqRef>(RfqCommercialWire.Json)!;
            var delivery=target.GetProperty("requiredDelivery").Deserialize<Po.RequiredDelivery>(RfqCommercialWire.Json)!;
            refs.UnionWith([basis,line.SourceAuthorizationRef!,terms.Tax.PolicyRef!]);
            var grant=allocation.GetProperty("grantRef").GetProperty("id").GetGuid();
            Assert.Equal(grant,target.GetProperty("manifestRowId").GetGuid());
            lines.Add(new(Guid.Parse(line.DraftLineId!),line.ItemKey!,d.Masters.Product,line.Quantity!,line.UomCode!,
                target.GetProperty("goodsAmount").GetString()!,target.GetProperty("appliedTiers").Deserialize<RfqAppliedTier[]>(RfqCommercialWire.Json)!,
                terms,delivery.RequiredDate,delivery.Constraint,tech,[new(d.Case.Pr,grant,
                    long.Parse(mapping.GetProperty("businessRevision").GetString()!),long.Parse(mapping.GetProperty("sourceVersion").GetString()!),
                    line.Quantity!,line.UomCode!)],DeliveryRequirement:delivery));
        }
        var bundle=new PoAuthorizedBundle(creation,draft.SupplierKey!,d.Masters.Supplier,draft.SiteKey,UseLegal,"REAL",
            "CNY",d.Masters.Currency,draft.OrderKind,Guid.Parse(draft.BuyerKey),null,DateTimeOffset.UtcNow.AddHours(1),
            Ref("PO_SOURCE_CONTROL"),lines.ToArray(),refs.ToArray(),"CNY");
        if(change!=null) bundle=change(bundle);
        await IssueExternal(h,Ref("PO_AUTHORIZED_BUNDLE"),bundle);
        await IssueExternal(h,bundle.ControlUseRef,new PoControlUse(creation,h.User,draft.SiteKey,bundle.SupplierKey,
            RfqCommercialWire.Hash(Po.Canonical(bundle.Lines)),true,bundle.ValidUntil));
        await IssueExternal(h,new("PO_PREPARATION_RESOLUTION",prepared.ToString("D"),"1"),
            new Po.PreparationResolution(prepared,RfqCommercialWire.Hash(raw),Ref("PO_AUTHORIZED_BUNDLE"),true));
        return bundle;
    }

    private sealed class DirectFault(PrLostAcknowledgment loss):DbCommandInterceptor
    {
        internal string? On;
        internal int Hits;
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData data,InterceptionResult<int> result,CancellationToken ct=default)
        {
            if(On!=null && command.CommandText.Contains(On))
            {
                On=null;
                Hits++;
                loss.Armed=true;
            }
            return base.NonQueryExecutingAsync(command,data,result,ct);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02f_R1_01_sixty_forty_real_orders_commit_loss_replay_and_atomic_effects()
    {
        var loss=new PrLostAcknowledgment();
        var fault=new DirectFault(loss);
        await using var h=await Seed(loss,fault);
        var d=await StartDirect(h);
        var first=d.Group(60);
        var second=d.Group(40);
        var a=await AuthorizeDirect(d,first);
        var b=await AuthorizeDirect(d,second);
        var success=await ContinueDirect(d.Api,first);
        ExpectDirect(success,"SUCCEEDED");
        Assert.Equal(a.CreationKey,success.GetProperty("creationKey").GetGuid());
        var partial=await d.Read();
        Assert.Equal("PARTIAL",partial.GetProperty("state").GetString());
        fault.On="INSERT INTO cp6_po_v1.orders";
        var unknown=await ContinueDirect(d.Api,second);
        ExpectDirect(unknown,"UNKNOWN");
        Assert.Equal(1,fault.Hits);
        Assert.Equal(b.CreationKey,unknown.GetProperty("creationKey").GetGuid());
        var pending=await d.Read();
        Assert.Equal("PENDING",pending.GetProperty("state").GetString());
        Assert.Equal(Text(success),Text(pending.GetProperty("groups").EnumerateArray().Single(g=>g.GetProperty("state").GetString()=="SUCCEEDED")));
        Assert.Equal("40.00000000",unknown.GetProperty("frozen").GetProperty("value").GetProperty("allocations")[0].GetProperty("quantity").GetString());
        Assert.Equal("VALUE",unknown.GetProperty("possibleEffectGrantRefs").GetProperty("kind").GetString());
        Assert.Equal(1,await PrCount(h,"conversion_inbox"));
        var original=await h.Db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM cp6_po_v1.orders WHERE tenant_id={h.Tenant} AND creation_key={b.CreationKey}
            """).SingleAsync();
        var recovered=await ContinueDirect(d.Api,unknown);
        ExpectDirect(recovered,"SUCCEEDED");
        Assert.Equal(original,recovered.GetProperty("poId").GetGuid());
        Assert.Equal(1,recovered.GetProperty("transportSteps")[2].GetProperty("attempt").GetInt32());
        var complete=await d.Read();
        Assert.Equal("COMPLETE",complete.GetProperty("state").GetString());
        var ledger=await d.Case.Approval.Owner.SourceLedger(d.Case.Pr,default);
        Assert.Equal("COMPLETE",ledger.GetProperty("coverage").GetString());
        Assert.Equal(100m,ledger.GetProperty("roots").EnumerateArray().Sum(r=>Quantity(r.GetProperty("executed").GetString()!)));
        Assert.Equal(2,ledger.GetProperty("executionRefs").GetArrayLength());
        foreach(var group in complete.GetProperty("groups").EnumerateArray())
        {
            var order=UseElement(await d.Orders.Order(group.GetProperty("poId").GetGuid(),default));
            var source=order.GetProperty("content").GetProperty("original").GetProperty("prSource");
            Assert.Equal("PR",source.GetProperty("sourceType").GetString());
            Assert.Equal(d.Case.Pr,source.GetProperty("sourceId").GetGuid());
            Assert.Equal(d.Case.Approval.Sent.SubmissionId,source.GetProperty("submissionId").GetGuid());
            Assert.Equal(order.GetProperty("content").GetProperty("lines")[0].GetProperty("manifestRowId").GetGuid(),
                source.GetProperty("rows")[0].GetProperty("manifestRowId").GetGuid());
        }
        var delivered=d.Case.Approval.Registry.Predecessor(d.Case.Approval.Sent.SubmissionId,"1")!;
        RevisionValue(await d.Case.Approval.Receive(delivered));
        await d.Case.Approval.Apply(delivered);
        d.Api.Request.Headers["Idempotency-Key"]=d.Start.GetProperty("commandId").GetString();
        Assert.Equal(Text(complete),Text(RevisionValue(await d.Api.StartConversion(d.Case.Pr,d.Start,default),201)));
        Assert.Equal(2,await PrCount(h,"claims"));
        Assert.Equal(2,await PrCount(h,"conversion_inbox"));
        Assert.Equal(1,await PrCount(h,"application_receipts"));
        Assert.Equal(new decimal[]{40,60},await h.Db.Database.SqlQuery<decimal>($"""
            SELECT p.qty AS "Value" FROM cp6_po_v1.orders o
            JOIN cp6_po_v1.lines l ON l.tenant_id=o.tenant_id AND l.po_id=o.id
            JOIN cp6_po_v1.schedules s ON s.tenant_id=o.tenant_id AND s.line_id=l.id
            JOIN cp6_po_v1.portions p ON p.tenant_id=o.tenant_id AND p.schedule_id=s.id
            JOIN cp6_main_owner_v1.pr_shares r ON r.tenant_id=o.tenant_id AND r.grant_id=p.grant_id
            JOIN cp6_main_owner_v1.pr_outbox x ON x.tenant_id=o.tenant_id AND x.event_id=p.effect_id
            JOIN cp6_po_v1.events e ON e.tenant_id=o.tenant_id AND e.po_id=o.id AND e.kind='PO_CREATED'
            JOIN cp6_po_v1.outbox b ON b.tenant_id=o.tenant_id AND b.event_id=e.id AND b.body=e.body
            JOIN cp6_po_v1.commands c ON c.tenant_id=o.tenant_id AND c.po_id=o.id
            WHERE o.tenant_id={h.Tenant} AND r.state='EXECUTED' AND p.qty=s.quantity AND p.qty=l.qty
              AND o.xmin=l.xmin AND o.xmin=s.xmin AND o.xmin=p.xmin AND o.xmin=r.xmin
              AND o.xmin=x.xmin AND o.xmin=e.xmin AND o.xmin=b.xmin AND o.xmin=c.xmin ORDER BY p.qty
            """).ToArrayAsync());
        if(Environment.GetEnvironmentVariable("CP6_PR_DIRECT_SAMPLE") is {} path)
        {
            await using var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write);
            await file.WriteAsync(Canonical(Element(new {d.Intent,d.Preview,d.Start,d.Batch,partial,pending,complete})));
        }
    }
    [CurrentPermissionPostgresFact]
    public async Task WP07_02f_R1_02_validation_loss_wrong_hash_and_creation_then_query_original()
    {
        var loss=new PrLostAcknowledgment();
        var fault=new DirectFault(loss);
        await using var h=await Seed(loss,fault);
        var d=await StartDirect(h);
        var group=d.Group(60);
        var basis=await AuthorizeDirect(d,group);
        fault.On="INSERT INTO cp6_po_v1.preparations";
        var unknown=await ContinueDirect(d.Api,group);
        ExpectDirect(unknown,"UNKNOWN");
        Assert.Equal(1,fault.Hits);
        Assert.Equal("UNBOUND",unknown.GetProperty("identityBindingState").GetString());
        Assert.Equal(0,await PrCount(h,"claims"));
        var prepared=unknown.GetProperty("preparationId").GetGuid();
        var command=unknown.GetProperty("transportSteps")[1].GetProperty("transportCommandKey").GetGuid();
        var data=RfqCommercialWire.Parse<JsonElement>((await d.Orders.Original(command,default)).Body).GetProperty("data");
        var tag=data.GetProperty("version").GetString()!;
        var hash=data.GetProperty("validatedSnapshotHash").GetString()!;
        Assert.Equal(RfqCommercialWire.Hash(Po.Canonical(basis)),hash);
        await using(var tx=await h.Db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable))
        {
            async Task Reject(Guid creation,string digest)
            {
                var error=await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>d.Orders.DirectAuthorization(
                    tx.GetDbTransaction(),prepared,h.User,Po.Canonical(data.GetProperty("input")),tag,creation,digest,default));
                Assert.Equal("GROUP_IDENTITY_CONFLICT",error.Message);
            }
            await Reject(basis.CreationKey,new string('0',64));
            await Reject(Guid.NewGuid(),hash);
            await tx.RollbackAsync();
        }
        var success=await ContinueDirect(d.Api,unknown);
        ExpectDirect(success,"SUCCEEDED");
        Assert.Equal(unknown.GetProperty("transportSteps")[1].GetProperty("attempt").GetInt32(),
            success.GetProperty("transportSteps")[1].GetProperty("attempt").GetInt32());
        Assert.Equal(1,await PrCount(h,"claims"));
    }

    private sealed class AbortClaim:DbCommandInterceptor
    {
        internal int Inserts;
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData data,InterceptionResult<int> result,CancellationToken ct=default)
        {
            if(command.CommandText.Contains("INSERT INTO cp6_main_owner_v1.pr_claims") && ++Inserts==2)
                throw new OrderPriceCorrectionException("TECHNICAL_RETRY",503);
            return base.NonQueryExecutingAsync(command,data,result,ct);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02f_R1_03_second_claim_failure_rolls_back_all_then_reuses_binding()
    {
        var fault=new AbortClaim();
        await using var h=await Seed(fault);
        var d=await StartDirect(h,true);
        var group=d.Group(100);
        var bundle=await AuthorizeDirect(d,group);
        var blocked=await ContinueDirect(d.Api,group);
        ExpectDirect(blocked,"BLOCKED");
        Assert.Equal(2,fault.Inserts);
        Assert.Equal("BOUND",blocked.GetProperty("identityBindingState").GetString());
        Assert.Equal("TECHNICAL_RETRY",blocked.GetProperty("errorCode").GetString());
        Assert.Equal(bundle.CreationKey,blocked.GetProperty("creationKey").GetGuid());
        await d.Case.Clean();
        Assert.Equal(2,await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_main_owner_v1.pr_shares WHERE tenant_id={h.Tenant} AND state='FREE'
            """).SingleAsync());
        var success=await ContinueDirect(d.Api,blocked);
        ExpectDirect(success,"SUCCEEDED");
        Assert.Equal(2,success.GetProperty("poLines").GetProperty("value").GetArrayLength());
        Assert.Equal(2,await PrCount(h,"claims"));
        Assert.Equal(1,await PrCount(h,"conversion_inbox"));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02f_R1_04_rfq_and_direct_order_compete_for_same_approved_leaf()
    {
        await using var h=await Seed();
        var d=await StartDirect(h);
        var c=d.Case;
        var group=d.Group(60);
        var bundle=await AuthorizeDirect(d,group);
        var grant=bundle.Lines.Single().Grants.Single().GrantId;
        await using var peer=server.Context(new CP6.Core.Services.Common.TenantContext {CurrentTenantId=h.Tenant});
        var rfq=PrOwner(h,peer,c.Approval.Data.Participant);
        await using var tx=await peer.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        await rfq.RfqLeaf(tx.GetDbTransaction(),c.Pr,grant,1,true,Guid.NewGuid(),default);
        var contender=ContinueDirect(d.Api,group);
        await tx.CommitAsync();
        var refused=await contender;
        ExpectDirect(refused,"REJECTED_NO_EFFECT");
        Assert.Equal("SOURCE_VERSION_CONFLICT",refused.GetProperty("errorCode").GetString());
        Assert.Equal(1,await PrCount(h,"claims"));
        Assert.Equal(0,await PrCount(h,"conversion_inbox"));
        var sibling=d.Group(40);
        await AuthorizeDirect(d,sibling);
        ExpectDirect(await ContinueDirect(d.Api,sibling),"SUCCEEDED");
        Assert.Equal("PARTIAL",(await d.Read()).GetProperty("state").GetString());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02f_R1_05_ordinary_member_from_preview_to_order_and_revocation()
    {
        var database=await server.CreateIsolatedDatabaseAsync("20270119100000_PurchaseRequestMovementsV1");
        await using var h=await SeedForDatabase(database);
        var db=h.Db.Database;
        string group="",member="";
        async Task Sql(string sql)
        {
            await using var command=db.GetDbConnection().CreateCommand();
            command.CommandText=sql;
            await command.ExecuteNonQueryAsync();
        }
        async Task Install()
        {
            (group,member)=await InstallConversionRole(h,true);
            var bp=h.Db.Model.GetEntityTypes().Single(t=>t.ClrType.Name=="BusinessPartner").GetTableName();
            await Sql($"""
                GRANT USAGE ON SCHEMA main_bp,cp6_currency_policy_v1,cp6_product_identity_v1,cp6_number_allocation_v1 TO {group};
                GRANT SELECT ON ALL TABLES IN SCHEMA main_bp,cp6_product_identity_v1 TO {group};
                GRANT UPDATE(tenant_id) ON main_bp.bases,main_bp.base_grants,main_bp.scopes,main_bp.option_values TO {group};
                GRANT SELECT,UPDATE("BaseCd") ON public."M_Base" TO {group};
                GRANT EXECUTE ON FUNCTION cp6_product_identity_v1.payload(jsonb) TO {group};
                GRANT SELECT ON public."{bp}",public."T_ProductMaster",public."Pur_PurchaseOrder",
                    cp6_number_allocation_v1.scopes,cp6_scope_authorization_v1.environment,cp6_scope_authorization_v1.fences,
                    cp6_po_v1.group_stops,cp6_po_v1.rates,cp6_po_v1.tax_uses TO {group};
                GRANT UPDATE ON cp6_scope_authorization_v1.fences TO {group};
                GRANT SELECT,UPDATE ON public."Pub_DocSequence" TO {group};
                GRANT SELECT,UPDATE ON cp6_currency_policy_v1.heads,cp6_currency_policy_v1.versions TO {group};
                GRANT UPDATE(claim_id) ON cp6_main_owner_v1.pr_claims TO {group};
                GRANT SELECT,INSERT ON cp6_po_v1.orders,cp6_po_v1.revisions,cp6_po_v1.events,cp6_po_v1.outbox,
                    cp6_po_v1.lines,cp6_po_v1.schedules,cp6_po_v1.portions,cp6_po_v1.tiers TO {group};
                SET ROLE {member}
                """);
        }
        try
        {
            var d=await StartDirect(h,beforeStart:Install);
            var first=d.Group(60);
            // 外部原件只由签发身份登记，普通成员在每次业务入口之前就已切换。
            await Sql("RESET ROLE");
            await AuthorizeDirect(d,first);
            await Sql($"SET ROLE {member}");
            ExpectDirect(await ContinueDirect(d.Api,first),"SUCCEEDED");
            Assert.Equal("PARTIAL",(await d.Read()).GetProperty("state").GetString());
            await Sql($"RESET ROLE; REVOKE {group} FROM {member}; SET ROLE {member}");
            RevisionFailure(await d.Api.ConversionBatch(d.Id,default),404,"NOT_FOUND");
        }
        finally { if(member.Length>0) await Sql("RESET ROLE"); }
    }

    private sealed class RootCounter:DbCommandInterceptor
    {
        internal int Hits;
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,CommandEventData data,
            InterceptionResult<int> result,CancellationToken ct=default)
        {
            if(command.CommandText.Contains("ORDER BY r.root_id FOR UPDATE")) Hits++;
            return base.NonQueryExecutingAsync(command,data,result,ct);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02f_R1_06_split_siblings_single_and_batch_participants_lock_root_once_per_savepoint()
    {
        var counter=new RootCounter();
        await using var h=await Seed(counter);
        var fixture=await ConfigurePr(h);
        await EnableMovement(h);
        await EnableConversion(h);
        var draft=await MovementDraft(fixture);
        var before=await ApproveForConversion(h,fixture,PrOf(draft),"1");
        var split=await Move(before.Approval.Owner,before.Version);
        var left=await ApproveForConversion(h,fixture,before.Pr,"2");
        var right=await ApproveForConversion(h,fixture,PrOf(split.GetProperty("headResults")[1]),"1");
        var leftId=left.Search().GetProperty("grantRef").GetProperty("id").GetGuid();
        var rightId=right.Search().GetProperty("grantRef").GetProperty("id").GetGuid();
        await using var tx=await h.Db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
        var native=tx.GetDbTransaction();
        var one=left.Approval.Owner;
        var many=right.Approval.Owner;
        var a=await one.RfqLeaf(native,left.Pr,leftId,2,false,null,default);
        var b=await many.RfqLeaf(native,right.Pr,rightId,1,false,null,default);
        Assert.Equal(a.Share.Responsibility,b.Share.Responsibility);
        Task Single()=>one.RfqLeaf(native,left.Pr,leftId,2,true,Guid.NewGuid(),default);
        Task Batch()=>many.RfqBatch(native,[b.Share with { NativeGrant=rightId,PrRevision=1 }],UseLegal,"BPA",_=>Guid.NewGuid(),default);
        counter.Hits=0;
        await tx.CreateSavepointAsync("source_pair");
        await Single();
        await Batch();
        Assert.Equal(1,counter.Hits);
        await tx.RollbackToSavepointAsync("source_pair");
        await Batch();
        await Single();
        Assert.Equal(2,counter.Hits);
        await tx.RollbackAsync();
        await left.Clean();
    }

    private sealed class LoseOrderBeforeCommit(string statement="INSERT INTO cp6_po_v1.orders"):DbCommandInterceptor
    {
        internal bool Armed;
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,CommandEventData data,
            InterceptionResult<int> result,CancellationToken ct=default)
        {
            if(Armed && command.CommandText.Contains(statement))
            {
                Armed=false;
                throw new Npgsql.NpgsqlException("模拟建单连接中断，调用方无法确认提交结果。");
            }
            return base.NonQueryExecutingAsync(command,data,result,ct);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02f_R1_08_both_owners_cover_every_path_before_releasing_and_regrouping()
    {
        var loss=new LoseOrderBeforeCommit();
        await using var h=await Seed(loss);
        var d=await StartDirect(h);
        await GrantLegacyAuthorityAction(h,"pur-po","creation.revoke");
        var first=d.Group(60);
        var bundle=await AuthorizeDirect(d,first);
        loss.Armed=true;
        var pending=await ContinueDirect(d.Api,first);
        ExpectDirect(pending,"UNKNOWN");
        var group=pending.GetProperty("groupId").GetGuid();
        var preparation=pending.GetProperty("preparationId").GetGuid();
        var step=pending.GetProperty("transportSteps")[2];
        var manifestHash=pending.GetProperty("frozen").GetProperty("value").GetProperty("manifestHash").GetString();
        var grant=bundle.Lines.Single().Grants.Single().GrantId;
        var proof=new { groupId=group,preparationId=preparation,creationKey=bundle.CreationKey,manifestHash,generation="1",
            transportCommandKey=step.GetProperty("transportCommandKey"),requestHash=step.GetProperty("requestHash"),
            grantIds=new[]{grant},coveredPaths=new[]{$"/api/pur/po/v1/preparations/{preparation:D}/create-order"},
            terminal="CANCELLED_NO_EFFECT",validThrough=DateTimeOffset.UtcNow.AddHours(1) };
        await IssueExternal(h,new("PR_DIRECT_REVOKE",group.ToString("D"),"1"),proof);
        var still=await ContinueDirect(d.Api,pending);
        ExpectDirect(still,"UNKNOWN");
        Assert.Equal("PROTECTED",await ShareState());
        await IssueExternal(h,new("PO_DIRECT_REVOKE",group.ToString("D"),"1"),proof);
        var ended=await ContinueDirect(d.Api,still);
        ExpectDirect(ended,"REJECTED_NO_EFFECT");
        Assert.Equal("CANCELLED_NO_EFFECT",ended.GetProperty("errorCode").GetString());
        Assert.Equal("FREE",await ShareState());
        Assert.Equal(0,await PrCount(h,"returns"));
        Assert.Equal(1,await PrCount(h,"claims"));
        Assert.Equal(Text(pending.GetProperty("frozen")),Text(ended.GetProperty("frozen")));
        var original=Assert.IsType<JsonElement>(await d.Orders.CreationResult(bundle.CreationKey,default));
        Assert.Equal("CANCELLED_NO_EFFECT",original.GetProperty("outcome").GetString());
        var late=await d.Orders.Write("create.execute",preparation,proof.coveredPaths.Single(),
            step.GetProperty("transportCommandKey").GetGuid(),Po.Canonical(new {
                expectedVersion=pending.GetProperty("frozen").GetProperty("value").GetProperty("preparationVersion"),
                expectedValidatedSnapshotHash=manifestHash}),default);
        Assert.Equal("CANCELLED_NO_EFFECT",RfqCommercialWire.Parse<JsonElement>(late.Body).GetProperty("outcome").GetString());
        Assert.Equal("FREE",await ShareState());
        var choice=await d.Case.Issue(masters:d.Masters);
        var preview=RevisionValue(await d.Api.ConversionPreview(d.Case.Pr,d.Case.Intent(choice),default));
        var key=Guid.NewGuid();
        d.Api.Request.Headers["Idempotency-Key"]=key.ToString("D");
        var next=RevisionValue(await d.Api.StartConversion(d.Case.Pr,ConversionCommand(d.Case,preview,key),default),201);
        Assert.NotEqual(d.Id,next.GetProperty("batchId").GetGuid());
        var another=next.GetProperty("groups")[0];
        await AuthorizeDirect(d,another);
        ExpectDirect(await ContinueDirect(d.Api,another),"SUCCEEDED");
        Assert.Equal("EXECUTED",await ShareState());
        Assert.Equal(2,await PrCount(h,"claims"));
        async Task<string> ShareState()=>await h.Db.Database.SqlQuery<string>($"""
            SELECT state AS "Value" FROM cp6_main_owner_v1.pr_shares WHERE tenant_id={h.Tenant} AND grant_id={grant}
            """).SingleAsync();
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02f_R1_07_event_redelivery_races_original_query_one_inbox_one_version()
    {
        var loss=new PrLostAcknowledgment();
        var fault=new DirectFault(loss);
        await using var h=await Seed(loss,fault);
        var d=await StartDirect(h);
        var group=d.Group(60);
        var basis=await AuthorizeDirect(d,group);
        fault.On="INSERT INTO cp6_po_v1.orders";
        var unknown=await ContinueDirect(d.Api,group);
        ExpectDirect(unknown,"UNKNOWN");
        var eventId=await h.Db.Database.SqlQuery<Guid>($"""
            SELECT e.id AS "Value" FROM cp6_po_v1.events e JOIN cp6_po_v1.orders o ON o.tenant_id=e.tenant_id AND o.id=e.po_id
            WHERE o.tenant_id={h.Tenant} AND o.creation_key={basis.CreationKey} AND e.kind='PO_CREATED'
            """).SingleAsync();
        var bytes=await h.Db.Database.SqlQuery<byte[]>($"""
            SELECT body AS "Value" FROM cp6_po_v1.outbox WHERE tenant_id={h.Tenant} AND event_id={eventId} AND topic='PO_EXECUTION'
            """).SingleAsync();
        await using var peer=server.Context(new CP6.Core.Services.Common.TenantContext {CurrentTenantId=h.Tenant});
        var c=d.Case;
        var owner=PrOwner(h,peer,c.Approval.Data.Participant,d.Masters.Protection);
        var recipient=DirectController(c with {H=h with {Db=peer},Approval=c.Approval with {Owner=owner}},d.Masters);
        Task<JsonElement> Send(Guid id,byte[] body)=>owner.ReceiveDirectExecution(recipient.Orders,id,body,default);
        var before=await PrCount(h,"conversion_versions");
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Send(eventId,[..bytes,32]));
        Assert.Equal(0,await PrCount(h,"conversion_inbox"));
        var read=ContinueDirect(d.Api,unknown);
        var receipt=Send(eventId,bytes);
        await Task.WhenAll(read,receipt);
        ExpectDirect(await read,"SUCCEEDED");
        var replay=await Send(eventId,bytes);
        Assert.Equal("DUPLICATE",replay.GetProperty("outcome").GetString());
        Assert.Equal(1,await PrCount(h,"conversion_inbox"));
        Assert.Equal(1,await PrCount(h,"claims"));
        Assert.Equal(before+1,await PrCount(h,"conversion_versions"));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02f_R1_09_executed_cancellation_disposes_once_and_late_execution_preserves_use()
    {
        await using var h=await Seed();
        var d=await StartDirect(h);
        var first=d.Group(60);
        var basis=await AuthorizeDirect(d,first);
        var success=await ContinueDirect(d.Api,first);
        ExpectDirect(success,"SUCCEEDED");
        foreach(var action in new[]{"approval.submit","attachment.disclose","release","confirmation.record",
            "confirmation.apply","work.read","cancel.apply"}) await EngineeringAction(h,"pur-po",action);
        foreach(var menu in new[]{"pur-gr","wms-stock","wms-inbound-receipt"}) await EngineeringAction(h,menu,"query");
        if(!await h.Db.Database.SqlQueryRaw<bool>("""SELECT EXISTS(SELECT FROM cp6_scope_authorization_v1.environment WHERE singleton) AS "Value" """).SingleAsync())
            await RegisterScope(h);
        var po=d.Orders;
        var order=success.GetProperty("poId").GetGuid();
        var until=DateTimeOffset.UtcNow.AddHours(1);
        var external=d.Masters.Exemption;
        string supplier=basis.SupplierKey;
        var unit=basis.Lines.Single().UomCode;
        RfqRef Ref(string kind)=>new(kind,order.ToString("D"),"1");
        async Task<JsonElement> Send(string action,Guid? target,string path,object body,Guid? command=null)=>
            RfqCommercialWire.Parse<JsonElement>((await po.Write(action,target,"/api/pur/po/v1/"+path,
                command??Guid.NewGuid(),Po.Canonical(body),default)).Body);
        async Task<JsonElement> View()=>UseElement(await po.Order(order,default));
        var original=await View();
        var revision=original.GetProperty("initialRevisionId").GetGuid();
        var hash=original.GetProperty("contentHash").GetString()!;
        var content=original.GetProperty("content").Deserialize<PoCommercialContent>(RfqCommercialWire.Json)!;
        var schedule=content.Lines.Single().Schedules.Single();
        var portion=schedule.Portions.Single();
        await PoEvidence(h,Ref("PO_RELEASE_POLICY"),new Po.ApprovalProof(revision,hash,"APPROVED",external,until));
        var approval=await Send("approval.submit",null,"approvals",new Po.ApprovalInput("PO_RELEASE",revision.ToString("D"),
            original.GetProperty("revisionVersion").GetString()!,Ref("PO_RELEASE_POLICY"),"隔离库发行",null));
        await PoEvidence(h,Ref("PO_DISCLOSURE"),new Po.Disclosure(revision,hash,supplier,"模拟供应商",true,true,until));
        var path=$"orders/{order:D}/";
        await Send("release",order,path+$"revisions/{revision:D}/release",new Po.ReleaseInput(
            (await View()).GetProperty("version").GetString()!,original.GetProperty("revisionVersion").GetString()!,
            approval.GetProperty("resource").GetProperty("id").GetString()!,"模拟供应商",Ref("PO_DISCLOSURE")));
        var statement=new Po.Statement(schedule.Id,external,null,"SIM",1,"ACCEPTED",schedule.Quantity,unit,"",
            DateTimeOffset.UnixEpoch,external,null);
        statement=statement with {SemanticHash=Po.ResponseHash(supplier,revision,hash,statement)};
        var declaration=new RfqRef("PO_SUPPLIER_CURRENT",schedule.Id.ToString("D"),"1");
        await PoEvidence(h,declaration,new Po.CurrentDeclaration(order,supplier,revision,hash,[statement],declaration,
            statement.EffectiveAt,until,[schedule.Id]));
        await PoEvidence(h,Ref("PO_SUPPLIER_RESPONSE"),new Po.SupplierProof(order,revision,supplier,hash,[statement],until));
        var ack=(await Send("confirmation.record",order,path+"acknowledgements",new Po.AckInput(revision.ToString("D"),hash,
            Ref("PO_SUPPLIER_RESPONSE"),[new(schedule.Id.ToString("D"),schedule.Quantity,unit,"ACCEPTED",null,null)],null))).GetProperty("resource");
        await PoEvidence(h,Ref("PO_CONFIRMATION_POLICY"),new Po.ConfirmPolicy(revision,hash,"UTC",true,until,true,[schedule.Id]));
        var view=await View();
        var head=view.GetProperty("responseHeads")[0];
        await Send("confirmation.apply",order,path+"confirmations",new Po.ConfirmInput(
            view.GetProperty("version").GetString()!,revision.ToString("D"),ack.GetProperty("id").GetString()!,ack.GetProperty("version").GetString()!,
            [schedule.Id.ToString("D")],[new(schedule.Id.ToString("D"),head.GetProperty("headId").GetString()!,"1",external)],Ref("PO_CONFIRMATION_POLICY")));
        var state=await po.Fulfilment(order,default);
        var workId=Guid.NewGuid();
        var proposal=new PoWorkInput("START","CANCEL",workId.ToString("D"),revision.ToString("D"),state.Version,
            "隔离库取消未收的整行",[new(schedule.Id.ToString("D"),portion.EffectId.ToString("D"),schedule.Quantity,[])]);
        var proposalHash=Po.ProposalDigest(order,revision,state.ReleaseId,proposal);
        async Task Prove(string owner,string scope)
        {
            var reference=new RfqRef(owner,proposal.WorkId,"1");
            await PoEvidence(h,reference,new PoWorkProof(reference,Po.ProposalReference(workId,proposalHash),order,revision,
                state.ReleaseId,proposalHash,scope,"SATISFIED","隔离模拟外部专业签发",until));
        }
        await Prove("PO_WORK_APPROVAL",Po.ScopeDigest(proposal,state));
        await Send("work",order,path+"fulfilment",proposal);
        var held=(await po.Fulfilment(order,default)).Works.Single();
        foreach(var owner in held.Dependencies.Where(x=>held.Proofs.All(p=>p.Owner!=x))) await Prove(owner,held.ScopeHash);
        var resume=new PoWorkInput("RESUME","CANCEL",proposal.WorkId,proposal.RevisionId,held.Version,"核实原处置",[]);
        var key=Guid.NewGuid();
        var result=await Send("work",order,path+"fulfilment",resume,key);
        Assert.Equal(Text(result),Text(await Send("work",order,path+"fulfilment",resume,key)));
        var after=await po.Fulfilment(order,default);
        Assert.Equal("60.000000",after.Items.Single().Disposed);
        var disposition=Assert.Single(after.Works.Single().Dispositions);
        Assert.Equal(portion.ClaimId,disposition.ClaimId);
        Assert.Equal(portion.EffectId,disposition.EffectId);
        var originalEvent=original.GetProperty("events").EnumerateArray().Single(e=>e.GetProperty("kind").GetString()=="PO_CREATED");
        var replay=await d.Case.Approval.Owner.ReceiveDirectExecution(po,originalEvent.GetProperty("id").GetGuid(),
            Po.Canonical(originalEvent.GetProperty("data")),default);
        Assert.Equal("DUPLICATE",replay.GetProperty("outcome").GetString());
        Assert.Equal(1,await PrCount(h,"po_dispositions"));
        Assert.Equal(1,await PrCount(h,"conversion_inbox"));
        var ledger=await d.Case.Approval.Owner.SourceLedger(d.Case.Pr,default);
        Assert.Equal("COMPLETE",ledger.GetProperty("coverage").GetString());
        Assert.Single(ledger.GetProperty("executionRefs").EnumerateArray());
        Assert.Single(ledger.GetProperty("dispositionRefs").EnumerateArray());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02f_R1_10_N01_reapproval_keeps_split_lineage_through_order_and_original_recovery()
    {
        var loss=new PrLostAcknowledgment();
        var fault=new DirectFault(loss);
        await using var h=await Seed(loss,fault);
        var other=await StartDirect(h);
        var f=other.Case.Approval.Data;
        var draft=await MovementDraft(f);
        var initial=await ApproveForConversion(h,f,PrOf(draft),"1","REAL");
        var split=await Move(initial.Approval.Owner,initial.Version);
        Assert.Equal("STALE",split.GetProperty("headResults")[0].GetProperty("approval").GetString());
        var left=await ApproveForConversion(h,f,initial.Pr,"2","REAL");
        var right=await ApproveForConversion(h,f,PrOf(split.GetProperty("headResults")[1]),"1","REAL");
        var orders=new HashSet<Guid>();
        var parent=initial.Search().GetProperty("grantRef").GetProperty("id").GetGuid();
        foreach(var c in new[]{left,right})
        {
            var (api,po)=DirectController(c,other.Masters);
            var intent=c.Intent(await c.Issue(masters:other.Masters));
            var view=RevisionValue(await api.ConversionPreview(c.Pr,intent,default));
            var key=Guid.NewGuid();
            api.Request.Headers["Idempotency-Key"]=key.ToString("D");
            var start=ConversionCommand(c,view,key);
            var batch=RevisionValue(await api.StartConversion(c.Pr,start,default),201);
            var d=new DirectCase(c,other.Masters,api,po,intent,view,start,batch);
            var current=d.Group(c==left?60:40);
            var bundle=await AuthorizeDirect(d,current);
            Assert.NotEqual(parent,bundle.Lines.Single().Grants.Single().GrantId);
            Assert.Equal(c==left?2L:1L,bundle.Lines.Single().Grants.Single().PrRevision);
            if(c==right) fault.On="INSERT INTO cp6_po_v1.orders";
            var group=await ContinueDirect(api,current);
            if(c==right)
            {
                ExpectDirect(group,"UNKNOWN");
                group=await ContinueDirect(api,group);
            }
            ExpectDirect(group,"SUCCEEDED");
            Assert.True(orders.Add(group.GetProperty("poId").GetGuid()));
            Assert.Equal("COMPLETE",(await d.Read()).GetProperty("state").GetString());
        }
        var ledger=await left.Approval.Owner.SourceLedger(left.Pr,default);
        Assert.Equal("COMPLETE",ledger.GetProperty("coverage").GetString());
        var root=Assert.Single(ledger.GetProperty("roots").EnumerateArray());
        Assert.Equal("100.00000000",root.GetProperty("executed").GetString());
        Assert.All(root.GetProperty("shares").EnumerateArray(),s=>Assert.Equal(parent,s.GetProperty("parentGrantRef").GetProperty("id").GetGuid()));
        Assert.Equal(2,await PrCount(h,"claims"));
        Assert.Equal(Text(other.Batch),Text(await other.Read()));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02f_R1_11_unobserved_preparation_requires_exact_local_fence_before_ending()
    {
        var loss=new LoseOrderBeforeCommit("INSERT INTO cp6_po_v1.preparations");
        await using var h=await Seed(loss);
        var c=await ConversionReady(h);
        var api=await ConversionController(c);
        await GrantLegacyAuthorityAction(h,"pur-po","command.fence");
        var view=RevisionValue(await api.ConversionPreview(c.Pr,c.Intent(await c.Issue()),default));
        var key=Guid.NewGuid();
        api.Request.Headers["Idempotency-Key"]=key.ToString("D");
        loss.Armed=true;
        var batch=RevisionValue(await api.StartConversion(c.Pr,ConversionCommand(c,view,key),default),202);
        var group=batch.GetProperty("groups")[0];
        ExpectDirect(group,"UNKNOWN");
        var step=group.GetProperty("transportSteps")[0];
        var po=api.HttpContext.RequestServices.GetRequiredService<Po>();
        var command=step.GetProperty("transportCommandKey").GetGuid();
        var missing=await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>po.Original(command,default));
        Assert.Equal("PO_NOT_FOUND",missing.Message);
        // 只读未命中仍要保留原组。显式续办现在可以核实后沿原号重入，故先由有权者封闭原步骤。
        var absent=RevisionValue(await api.ConversionGroup(group.GetProperty("groupId").GetGuid(),default));
        ExpectDirect(absent,"UNKNOWN");
        Assert.Equal(1,await ActiveConversions(h));
        var fence=await po.Fence(command,Guid.NewGuid(),Po.Canonical(new {originalMethod="POST",
            originalPath="/api/pur/po/v1/preparations",originalRequestHash=step.GetProperty("requestHash")}),default);
        Assert.Equal("CANCELLED_NO_EFFECT",RfqCommercialWire.Parse<JsonElement>(fence.Body).GetProperty("outcome").GetString());
        var ended=await ContinueDirect(api,absent);
        ExpectDirect(ended,"REJECTED_NO_EFFECT");
        Assert.Equal("CANCELLED_NO_EFFECT",ended.GetProperty("errorCode").GetString());
        Assert.Equal("FAILED_NO_EFFECT",RevisionValue(await api.ConversionBatch(batch.GetProperty("batchId").GetGuid(),default))
            .GetProperty("state").GetString());
        await c.Clean();
    }

    private sealed class BindingCommit:DbTransactionInterceptor
    {
        internal bool Binding;
        internal Func<Task>? After;
        public override async Task TransactionCommittedAsync(DbTransaction transaction,TransactionEndEventData eventData,
            CancellationToken ct=default)
        {
            if(!Binding || After==null) return;
            var run=After;
            After=null;
            await run();
        }
    }

    private sealed class ObserveBinding(BindingCommit commit):DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,CommandEventData data,
            InterceptionResult<int> result,CancellationToken ct=default)
        {
            if(commit.After!=null && command.CommandText.Contains("INSERT INTO cp6_main_owner_v1.pr_conversion_versions"))
                commit.Binding=command.Parameters.Cast<DbParameter>().Select(p=>p.Value).OfType<byte[]>().Any(raw=>
                    JsonSerializer.Deserialize<JsonElement>(raw).GetProperty("state").GetString()=="BOUND");
            return base.NonQueryExecutingAsync(command,data,result,ct);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_02f_R1_12_withdraw_execute_after_binding_prevents_claim_and_allows_current_read()
    {
        var commit=new BindingCommit();
        await using var h=await Seed(commit,new ObserveBinding(commit));
        var d=await StartDirect(h);
        var group=d.Group(60);
        var basis=await AuthorizeDirect(d,group);
        await using var peer=server.Context(new CP6.Core.Services.Common.TenantContext {CurrentTenantId=h.Tenant});
        var menu=await peer.Sys_Menus.Where(x=>x.MenuKey=="pur-pr").Select(x=>x.MenuId).SingleAsync();
        commit.After=async()=>
        {
            Assert.Equal(1,await peer.Sys_MenuActions.Where(x=>x.MenuId==menu && x.ActionCode=="convert.execute")
                .ExecuteUpdateAsync(s=>s.SetProperty(x=>x.ActionCode,"paused.direct")));
        };
        var id=Guid.NewGuid();
        d.Api.Request.Headers["Idempotency-Key"]=id.ToString("D");
        RevisionFailure(await d.Api.ResumeConversion(group.GetProperty("groupId").GetGuid(),Element(new {
            schema=PrIntakeWire.Manual,commandId=id,expectedGroupState=group.GetProperty("state"),
            expectedGroupRowVersion=group.GetProperty("rowVersion"),reason="核对绑定后撤权"}),default),404,"NOT_FOUND");
        Assert.Null(commit.After);
        var bound=await d.Read();
        var current=bound.GetProperty("groups").EnumerateArray().Single(g=>g.GetProperty("state").GetString()=="BOUND");
        Assert.Equal(basis.CreationKey,current.GetProperty("creationKey").GetGuid());
        Assert.Equal("EMPTY",current.GetProperty("claimBundleRef").GetProperty("kind").GetString());
        await d.Case.Clean();
        if(Environment.GetEnvironmentVariable("CP6_PR_BOUND_SAMPLE") is {} path)
        {
            await using var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write);
            await file.WriteAsync(Canonical(Element(new {d.Preview,bound})));
        }
        Assert.Equal(1,await peer.Sys_MenuActions.Where(x=>x.MenuId==menu && x.ActionCode=="paused.direct")
            .ExecuteUpdateAsync(s=>s.SetProperty(x=>x.ActionCode,"convert.execute")));
        ExpectDirect(await ContinueDirect(d.Api,current),"SUCCEEDED");
    }
}
