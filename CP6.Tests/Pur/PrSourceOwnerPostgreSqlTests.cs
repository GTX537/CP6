using System.Data;
using System.Data.Common;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Sys;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using static CP6.Core.Services.Pur.PrIntakeWire;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private sealed record PrFixture(Harness H, PurchaseRequestSourceOwner Owner, PrPlanningCaller Caller,
        PrManualCommand Manual, PrPlanIntakeCommand Plan, PlanSource Participant, Guid Option, Guid Policy);
    private sealed class PlanSource : IPrPlanningParticipant
    {
        internal required PrPlanIntakeCommand Original { get; set; }
        internal byte[] Portion { get; set; } = Encoding.UTF8.GetBytes("""{"portionId":"原份额-1","quantity":"3.00000000","partitionGeneration":"7"}""");
        internal JsonElement? ArchivedDigest { get; set; }
        internal int Calls { get; private set; }
        internal bool Misbind { get; set; }
        internal bool Unbound { get; set; }
        public async Task<PrPlanningSource> HoldAndConsumeAsync(DbTransaction tx,Guid tenant,string environment,PrPlanIntakeCommand command,CancellationToken ct)
        {
            Calls++;
            // SIMULATED 计划服务在原生事务内写下自己的消费凭证；用于核对后段失败与重试的回滚。
            await using var insert = tx.Connection!.CreateCommand();
            insert.Transaction = tx;
            insert.CommandText = "INSERT INTO pg_temp.plan_use VALUES(@p)";
            var p = insert.CreateParameter(); p.ParameterName = "p"; p.Value = Guid.Parse(command.ConvertRequestId); insert.Parameters.Add(p);
            await insert.ExecuteNonQueryAsync(ct);
            return new(tx,Unbound ? Guid.Empty : tenant,environment,"FIRMED_PURCHASE",DateTimeOffset.UtcNow.AddHours(1),Raw(Element(Misbind ? Original with { SiteKey = "异地" } : Original)),
                Portion, ArchivedDigest ?? Element(new PrNativeDigest("sha256","PLAN-PORTION-FIXTURE/1",Digest(Portion).Value)),Original.Pegging.Select(x =>
                    new PrPegConversion(x.SourceDemandRef,x.SourceLineKey,Quantity(x.Quantity),1,1,x.MappingEvidenceRef)).ToArray());
        }
    }
    private static PurchaseRequestSourceOwner PrOwner(Harness h, CP6Context db, IPrPlanningParticipant? plan,
        IDataProtectionProvider? protection = null, TimeProvider? clock = null, IPrApprovalSource? approval = null, IPrCancelEvidence? cancel = null)
    {
        var http = new HttpContextAccessor { HttpContext=h.Http };
        var catalog = new AuthorizationCatalogStoreV1();
        catalog.RegisterFields("pur-pr",PurchaseRequestSourceOwner.PermissionFields);
        catalog.RegisterFields("pur-po",PurchaseOrderCommercialOwner.PermissionFields);
        catalog.RegisterScope("pur-po","采购订单",[1,2,3,4,5],1);
        catalog.RegisterScope("pur-pr","采购申请",[1,2,3,4,5],1); catalog.Seal();
        return new(db,new OperationsOwnerV1(db,http,_=>Task.FromResult(h.User),h.Catalog.Capture),
            protection ?? new EphemeralDataProtectionProvider(),clock ?? TimeProvider.System,http,plan) { FieldCatalog=catalog.Capture, ApprovalSource=approval, CancelEvidence=cancel };
    }

    private static async Task<PrFixture> ConfigurePr(Harness h, PrNativeRef? supplier = null, IDataProtectionProvider? protector = null,
        string environment = "SIMULATED", TimeProvider? clock = null, string item = "轴承")
    {
        await h.Db.Database.OpenConnectionAsync();
        var policy=Guid.NewGuid(); var option=Guid.NewGuid(); var call=new PrPlanningCaller(h.Tenant,"SIMULATED-PR","plan",Guid.NewGuid(),DateTimeOffset.UtcNow.AddHours(2));
        var menu=await h.Db.Sys_Menus.SingleOrDefaultAsync(x=>x.MenuKey=="pur-pr");
        if(menu==null)
        {
            menu=new(){MenuId=await h.Db.Sys_Menus.MaxAsync(x=>x.MenuId)+1,MenuKey="pur-pr",MenuName="采购申请",Enable=true};
            h.Db.Sys_Menus.Add(menu);
        }
        foreach(var action in new[]{"query","add","convert"})
        {
            h.Db.Sys_MenuActions.Add(new(){MenuId=menu.MenuId,ActionCode=action,ActionName=action});
            h.Db.Sys_RoleActions.Add(new(){RoleId=72,MenuId=menu.MenuId,ActionCode=action});
        }
        h.Db.CrmServiceTokenRecords.Add(new(){Issuer=call.Issuer,ClientId=call.Client,Jti=call.Token.ToString("D"),TenantId=h.Tenant,ExpiresAtUtc=call.Expires});
        await h.Db.SaveChangesAsync(); h.Db.ChangeTracker.Clear();
        var tech=new PrTechnicalBasis(item,new("ITEM",item,"A"),"PURCHASE","BPA","APPLICABLE",new("PLM","专业依据","v3"));
        var estimate=Element(new{kind="UNKNOWN",reasonCode="PLAN_ESTIMATE_NOT_PROVIDED"});
        var line=new PrDraftLine("人工材料义务-1",item,"3.00000000","EA","2026-12-15","REQUESTED",tech,estimate,supplier,"PURCHASE");
        var manual=new PrManualCommand(PrIntakeWire.Manual,Guid.NewGuid().ToString("D"),"人工提交键",UseLegal,"BPA",null,null,
            "2026-12-01",null,[line,line with{ClientLineKey="人工材料义务-2"}]);
        PrPeg Peg(string id,string qty)=>new(new("PLAN-PO",id,"opaque-v9"),id,qty,"EA",new("PLAN-PO","map-"+id,"1"));
        var plan=new PrPlanIntakeCommand(PlanSchema,Guid.NewGuid().ToString("D"),Guid.NewGuid().ToString("D"),"version-A",
            "AAAAAAAAAAI=",new("PLAN-PO","allocation-A","v7"),"root-A","7",UseLegal,"BPA",null,null,"2026-12-01",item,"PURCHASE",
            "3.00000000","EA","2026-12-15","HARD",[Peg("material-A","1.00000000"),Peg("material-B","2.00000000")],tech,estimate,
            new("PLAN-POL","权威","p3"),new("PLAN-PO","Firm","f2"));
        object Evidence(string owner,string id,string version)=>new{owner,id,version,digest=new string('a',64)};
        var ns=Element(new{schema="plan.po.owner-namespace-observation/1.0-proposed",environmentId="SIMULATED",tenantId=h.Tenant,
            nativeOwner="PUR-PR",planningSiteRef=Evidence("SITE","BPA","1"),planningLegalEntityRef=Evidence("LE",UseLegal,"1"),
            planningItemRef=Evidence("ITEM",item,"A"),planningUomRef=Evidence("UOM","EA","1"),mappingMode="IDENTITY",sourceSiteId="BPA",
            requiredIssuer="PUR-PR",capturedAt="2026-12-01T10:00:00.000Z"});
        var cut=Element(new{schema="plan.po.pur-source-registry-cut/1.0-proposed",environmentId="SIMULATED",tenantId=h.Tenant,
            nativeOwner="PUR-PR",supportedSchema=PlanSchema,canonicalizationVersion=Jcs,plan.SourceAllocationRef,plan.SourceAuthorizationRef,
            technicalBasisRef=Evidence("PLM","专业依据","v3"),namespaceDigest=Digest(Canonical(ns)).Value,supportedUomCode="EA",
            registryState="CURRENT",scopeComplete=true,capturedAt="2026-12-01T10:00:00.000Z"});
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            CREATE TEMP TABLE plan_use(command_id uuid PRIMARY KEY);
            INSERT INTO cp6_main_owner_v1.pr_installations VALUES({h.Tenant},{environment});
            INSERT INTO cp6_main_owner_v1.pr_access VALUES({h.Tenant},{h.User},{UseLegal},'BPA',{policy},'v1',NULL,NULL,
              DATE '2026-12-01',clock_timestamp()+interval '2 hours',true,true,true);
            INSERT INTO cp6_main_owner_v1.pr_manual_options VALUES({h.Tenant},{policy},'v1',{option},{item},'EA','PURCHASE',
              CAST({Text(tech)} AS jsonb),CAST({Text(estimate)} AS jsonb),CAST({(supplier==null?null:Text(supplier))} AS jsonb),NULL);
            INSERT INTO cp6_main_owner_v1.pr_planning_routes VALUES({h.Tenant},{call.Issuer},{call.Client},{h.User},true);
            INSERT INTO cp6_main_owner_v1.pr_source_registry VALUES({h.Tenant},CAST({Text(plan.SourceAllocationRef)} AS jsonb),{UseLegal},'BPA',
              {Text(cut)},{Text(ns)},clock_timestamp()+interval '2 hours');
            """);
        var participant=new PlanSource{Original=plan};
        return new(h,PrOwner(h,h.Db,participant,protector,clock),call,manual,plan,participant,option,policy);
    }
    private static Task<int> PrCount(Harness h,string table) => h.Db.Database.SqlQueryRaw<int>(
        $"SELECT count(*)::integer AS \"Value\" FROM cp6_main_owner_v1.pr_{table} WHERE tenant_id={{0}}", h.Tenant).SingleAsync();

    [CurrentPermissionPostgresFact]
    public async Task WP07_01_Manual_authority_creates_one_draft_with_all_obligations_and_rechecks_disclosure()
    {
        await using var h=await Seed(); var p=await ConfigurePr(h);
        var choices=await p.Owner.Choices(default);
        Assert.Contains("pur-pr.draft",choices.GetProperty("capabilities").EnumerateArray().Select(x=>x.GetString()));
        var pick=await p.Owner.Lookup(new("ITEM",UseLegal,"BPA",null,null,null,null,20),default);
        var r=pick.GetProperty("items")[0].GetProperty("ownerRef");
        var proof=await p.Owner.Resolve(Element(new { legalEntityKey=UseLegal,siteKey="BPA",requestDate=p.Manual.RequestDate,
            requesterRef=(object?)null,departmentRef=(object?)null,lines=new[]{new{clientLineKey="行",itemOptionRef=r,uomOptionRef=r,
            technicalOptionRef=r,estimateOptionRef=r,purpose="PURCHASE"}}}),default);
        Assert.False(proof.GetProperty("isExecutionPermit").GetBoolean()); Assert.Equal(0,await PrCount(h,"heads"));
        var body=Element(p.Manual); var id=Guid.Parse(p.Manual.CommandId);
        var result=await p.Owner.CreateManual(body,default); var pr=result.GetProperty("resource").GetProperty("id").GetGuid();
        var replay=await p.Owner.CreateManual(body,default);
        Assert.Equal(pr,replay.GetProperty("resource").GetProperty("id").GetGuid()); Assert.True(replay.GetProperty("replayed").GetBoolean());
        foreach(var table in new[]{"heads","revisions","slots"}) Assert.Equal(1,await PrCount(h,table));
        foreach(var table in new[]{"lines","roots","shares","assignments"}) Assert.Equal(2,await PrCount(h,table));
        Assert.Equal("DRAFT",(await p.Owner.ReadDraft(pr,null,default)).GetProperty("documentState").GetString());
        Assert.Equal(409,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>p.Owner.CreateManual(Element(p.Manual with{Remarks="改体"}),default))).Status);
        Assert.Equal(409,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>p.Owner.CreateManual(Element(p.Manual with{CommandId=Guid.NewGuid().ToString()}),default))).Status);
        await h.Db.Sys_RoleActions.Where(x=>x.ActionCode=="add").ExecuteDeleteAsync();
        Assert.True((await p.Owner.CreateManual(body,default)).GetProperty("replayed").GetBoolean());
        Assert.Equal(403,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>p.Owner.CreateManual(Element(p.Manual with{
            CommandId=Guid.NewGuid().ToString(),ManualSubmissionKey="另一需求"}),default))).Status);
        h.Db.Sys_RoleFieldPerms.Add(new(){RoleId=72,ResourceKey="pur-pr",FieldName="Result",Access=3});
        await h.Db.SaveChangesAsync();
        Assert.Equal(403,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>p.Owner.ByCommand(id,null,default))).Status);
        Assert.Equal(1,await PrCount(h,"heads"));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_01_CP22_preserves_portion_digest_pegs_original_slot_and_transactional_claim()
    {
        await using var h=await Seed(); var p=await ConfigurePr(h); var body=Element(p.Plan);
        var result=await p.Owner.Receive(p.Caller,body,default);
        var pr=result.GetProperty("prId").GetGuid(); var key=Guid.Parse(p.Plan.ConvertRequestId);
        Assert.Equal("SUCCEEDED",result.GetProperty("outcome").GetString());
        Assert.Equal(Jcs,result.GetProperty("requestDigest").GetProperty("canonicalizationVersion").GetString());
        var mappings=result.GetProperty("lineMappings");
        Assert.Equal(2,mappings.GetArrayLength()); Assert.NotEqual(mappings[0].GetProperty("grantRef").GetProperty("id").GetString(),
            mappings[1].GetProperty("grantRef").GetProperty("id").GetString());
        Assert.True((await p.Owner.Receive(p.Caller,body,default)).GetProperty("replayed").GetBoolean());
        Assert.Equal(pr,(await p.Owner.ByCommand(key,p.Caller,default)).GetProperty("prId").GetGuid());
        Assert.Equal(pr,(await p.Owner.ByAllocation(p.Caller,Element(new{p.Plan.SourceAllocationRef,p.Plan.SourceAllocationRootKey,p.Plan.AllocationGeneration}),default)).GetProperty("prId").GetGuid());
        Assert.Equal(409,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>p.Owner.Receive(p.Caller,Element(p.Plan with{Purpose="变更",TechnicalBasis=p.Plan.TechnicalBasis with {Purpose="变更"}}),default))).Status);
        Assert.Equal(409,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>p.Owner.Receive(p.Caller,Element(p.Plan with{ConvertRequestId=Guid.NewGuid().ToString()}),default))).Status);
        var row=await p.Owner.ReadDraft(pr,p.Caller,default);
        var share=row.GetProperty("shares")[0];
        Assert.Equal(p.Participant.Portion,share.GetProperty("sourcePortion").GetBytesFromBase64());
        Assert.Equal("PLAN-PORTION-FIXTURE/1",share.GetProperty("sourceDigest").GetProperty("canonicalizationVersion").GetString());
        Assert.Equal(1,await PrCount(h,"outbox")); Assert.Equal(1,p.Participant.Calls);
        var grant=share.GetProperty("grantRef").GetProperty("id").GetGuid(); var claim=Guid.NewGuid();
        await using(var draft=await h.Db.Database.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            Assert.Equal("PR_APPROVAL_REQUIRED",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>
                p.Owner.HoldClaim(draft.GetDbTransaction(),p.Caller,pr,grant,1,claim,default))).Message);
            await draft.RollbackAsync();
        }
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"UPDATE cp6_main_owner_v1.pr_heads SET approval='APPLIED',document_state='APPROVED' WHERE tenant_id={h.Tenant} AND pr_id={pr}");
        await using(var tx=await h.Db.Database.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            await p.Owner.HoldClaim(tx.GetDbTransaction(),p.Caller,pr,grant,1,claim,default);
            await p.Owner.HoldClaim(tx.GetDbTransaction(),p.Caller,pr,grant,1,claim,default);
            Assert.Equal(1,await PrCount(h,"claims")); await tx.RollbackAsync();
        }
        Assert.Equal(0,await PrCount(h,"claims"));
        await using(var expired=await h.Db.Database.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            var deadline=DateTimeOffset.UtcNow.AddSeconds(3);
            await p.Owner.HoldClaim(expired.GetDbTransaction(),p.Caller with { Expires=deadline },pr,grant,1,claim,default);
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_sleep(GREATEST(0,EXTRACT(epoch FROM ({deadline}-clock_timestamp()))::double precision)+0.02)");
            var error=await Assert.ThrowsAsync<PostgresException>(()=>expired.CommitAsync());
            Assert.Equal("SOURCE_AUTHORITY_EXPIRED",error.MessageText);
        }
        Assert.Equal(0,await PrCount(h,"claims"));
        await using(var tx=await h.Db.Database.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            await p.Owner.HoldClaim(tx.GetDbTransaction(),p.Caller,pr,grant,1,claim,default);
            await tx.CommitAsync();
        }
        Assert.Equal("PROTECTED",(await p.Owner.ReadDraft(pr,p.Caller,default)).GetProperty("shares")[0].GetProperty("state").GetString());
        Assert.Equal(pr,(await p.Owner.ByCommand(key,p.Caller,default)).GetProperty("prId").GetGuid());
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"UPDATE cp6_main_owner_v1.pr_access SET can_draft=false WHERE tenant_id={h.Tenant}");
        Assert.True((await p.Owner.Receive(p.Caller,body,default)).GetProperty("replayed").GetBoolean());
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"UPDATE crm_identity.\"ServiceToken\" SET \"RevokedAtUtc\"=clock_timestamp() WHERE \"Jti\"={p.Caller.Token.ToString("D")}");
        Assert.Equal(403,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>p.Owner.ByCommand(key,p.Caller,default))).Status);
        Assert.Equal(1,await PrCount(h,"heads"));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP07_01_incomplete_sources_cross_tenant_and_late_rejection_leave_no_effect()
    {
        await using var h=await Seed(); var p=await ConfigurePr(h); var raw=Element(p.Plan);
        var missing=await p.Owner.ByCommand(Guid.Parse(p.Plan.ConvertRequestId),p.Caller,default);
        Assert.Equal("NOT_OBSERVED",missing.GetProperty("outcome").GetString()); Assert.False(missing.GetProperty("provesNoEffect").GetBoolean());
        Assert.Equal(403,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>p.Owner.Receive(p.Caller with{Tenant=Guid.NewGuid()},raw,default))).Status);
        Assert.Equal("NOT_CONFIGURED",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>PrOwner(h,h.Db,null).Receive(p.Caller,raw,default))).Message);
        p.Participant.Unbound=true;
        Assert.Equal("OWNER_PARTICIPANT_UNPROVEN",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>p.Owner.Receive(p.Caller,raw,default))).Message);
        p.Participant.Unbound=false;
        p.Participant.Misbind=true;
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>p.Owner.Receive(p.Caller,raw,default));
        Assert.Equal(0,await h.Db.Database.SqlQueryRaw<int>("SELECT count(*)::integer AS \"Value\" FROM pg_temp.plan_use").SingleAsync());
        var invalid=Element(p.Manual with {Lines=[p.Manual.Lines[0],p.Manual.Lines[1] with {ItemKey="另一物料"}]});
        Assert.Equal("FIELD_INVALID",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>p.Owner.CreateManual(invalid,default))).Message);
        var unsigned=Element(new{quantity="2.00000000",itemKey="轴承"});
        Assert.Equal(400,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>p.Owner.CreateManual(unsigned,default))).Status);
        Assert.Equal(400,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>p.Owner.Receive(p.Caller,unsigned,default))).Status);
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"UPDATE cp6_main_owner_v1.pr_access SET can_draft=false WHERE tenant_id={h.Tenant}");
        Assert.Equal(403,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>p.Owner.Receive(p.Caller,raw,default))).Status);
        foreach(var table in new[]{"heads","revisions","lines","roots","shares","assignments","slots","outbox"})
            Assert.Equal(0,await PrCount(h,table));
    }
}
