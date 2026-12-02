using System.Net;
using System.Text;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Common;
using CP6.Core.Services.Plm;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task QualityPolicy_Frozen_origin_pins_actual_engineering_member_and_independent_quality_document()
    {
        await using var h=await Seed();
        UomProfileRefV1? populationUnit=null;
        var fixture=await BaselineSetup(h,beforeCheck:async()=>
        {
            await EngineeringAction(h,OperationsOwnerV1.Quality,"query");await EngineeringAction(h,OperationsOwnerV1.Quality,"policy-draft");
            await GrantUomProfile(h);populationUnit=(await MakeUnit(Units(h),BaseUnit("QA-FROZEN-EA","COUNT",0))).Reference;
        });
        var files=fixture.Review.Source.Files;
        var engineering=Baselines(h,files);var receipt=await engineering.FreezeAsync(fixture.Command);
        var frozen=await engineering.ReadAsync(receipt.Baseline.Id);
        Assert.True(frozen.SourceStatus=="CURRENT",string.Join("、",frozen.Changes));
        var pin=frozen.Original.Check.Sources.First(s=>s.NativeSchema=="cp6_quality_specification_v1");
        var spec=await Specifications(h,files).ReadAsync(pin.Reference.Id);
        var s=spec.Version.Body;var requirement=s.Requirements.Single();var doc=requirement.StandardDocument;
        var at=DateTimeOffset.UtcNow;
        var scope=new QualityPolicyScopeV1(s.Product,s.Site,s.Stage,"PURCHASE_RECEIPT",s.Purposes.Single(),populationUnit!,
            "1","10",at.AddMinutes(-1),at.AddHours(1),null,doc,null,null,null);
        var rule=new QualityCharacteristicV1(requirement.Id,"FULL_COUNT",doc,"ALL",[],null);
        var terms=await PublishedQualitySource(h,"QUALITY","QAP-STANDARD-1",new(scope.Product,scope.Site,scope.Stage,scope.SourceKind,
            scope.Purpose,at.AddHours(-2),at.AddHours(2),[doc],doc,doc,"NONCONSUMPTIVE",[rule],null,scope));
        var binding=new QualityTechnicalBindingV1(scope,spec.Version.Reference,spec.ControlReference,receipt.Baseline,null,null,null);
        var input=new QualityPolicyInputV1("冻结工程的完整要求","REQUIRED",[binding],terms,[rule],null,null,null);
        var owner=Policies(h,files,false);var context=await owner.ContextAsync(default);
        var create=new QualityPolicyCommandV1(Guid.NewGuid(),Guid.NewGuid(),1,"PLAN","CREATE",new(0,0,context.Catalog),null,null,input,"采用准确冻结技术原件");
        var original=await owner.CommandAsync(create,default);var draft=await owner.ReadAsync(create.ObjectId,1,null,default);
        var submitted=await owner.CommandAsync(PolicyChange(draft,"SUBMIT"),default);Assert.Equal("IN_REVIEW",submitted.State);
        Assert.Equal(receipt.Baseline,draft.Original.Input.Bindings.Single().Baseline);
        var fake=binding with {Baseline=receipt.Baseline with {Digest=new string('0',64)}};
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>owner.CommandAsync(create with {OperationId=Guid.NewGuid(),
            ObjectId=Guid.NewGuid(),Input=input with {Bindings=[fake]}},default));
        Assert.Equal(original,await owner.OperationAsync(create.ObjectId,1,create.OperationId,default));
    }

    [CurrentPermissionPostgresFact]
    public async Task QualityPolicy_draft_prepares_without_plan_and_old_packet_cannot_approve_successive_content()
    {
        await using var h=await Seed();var f=await QualityPolicySetup(h);
        var partial=f.Plan with {Name="待补检验计划",Characteristics=null,ProfessionalTerms=null};
        var policy=await PolicyOpen(f,"POLICY",partial);
        var validation=await f.Author.ValidateAsync(policy.Reference.Id,1,default);
        Assert.False(validation.Complete);Assert.Equal("PLAN_MISSING",validation.Reason);
        Assert.Equal("PLAN_MISSING",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>
            f.Author.CommandAsync(PolicyChange(policy,"SUBMIT"),default))).Message);
        Assert.Equal("DRAFT",(await f.Author.ReadAsync(policy.Reference.Id,1,null,default)).Original.State);
        var first=await PolicyOpen(f,"PLAN",f.Plan);var submitted=await PolicyStep(f.Author,first,"SUBMIT");
        var returned=await PolicyStep(f.Reviewer,submitted,"RETURN");
        var edit=PolicyChange(returned,"REVISE") with {Input=f.Plan with {Name="新版独立要求"}};
        var changed=await f.Author.CommandAsync(edit,default);
        Assert.Equal("EXPECTED_MISMATCH",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>
            f.Author.CommandAsync(edit with {OperationId=Guid.NewGuid()},default))).Message);
        var current=await f.Author.ReadAsync(changed.Reference.Id,1,null,default);
        var review=await PolicyStep(f.Author,current,"SUBMIT");
        Assert.Equal("SUBJECT_MISMATCH",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>
            f.Reviewer.CommandAsync(PolicyChange(review,"APPROVE") with {ReviewPacketId=submitted.Original.Packet!.Id},default))).Message);
        var old=await f.Author.ReadAsync(first.Reference.Id,1,first.Reference.Revision,default);
        Assert.Equal(f.Plan.Name,old.Original.Input.Name);
        await using var foreign=await Seed();
        var other=(await QualityPolicySetup(foreign)).Author;
        Assert.Equal(404,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>
            other.OperationAsync(first.Reference.Id,1,first.Original.OperationId,default))).Status);
    }

    [TenantManagementPostgresTheory]
    [InlineData("NONE")]
    [InlineData("EXEMPT")]
    public async Task QualityPolicy_ground_creation_replay_independent_approval_stale_expectation_and_revocation(string mode)
    {
        await using var h=await Seed();var f=await QualityPolicySetup(h,mode);var doc=f.Professional.Document.Reference;
        var decision=new QualityGroundDecisionV1("label-original",mode=="NONE"?"NOT_APPLICABLE":"WAIVED",doc,mode=="EXEMPT"?doc:null);
        var terms=await PublishedQualitySource(h,"QUALITY","QAP-GROUND-BASIS-1",f.Source with {Decisions=[decision],Characteristics=null});
        var input=f.Plan with {Name="专业依据",Mode=mode,ProfessionalTerms=terms,Characteristics=null,Decisions=[decision]};
        var draft=await PolicyOpen(f,"GROUND",input);Assert.Equal("DRAFT",draft.Original.State);Assert.Null(draft.Original.Approval);
        var approval=PolicyChange(draft,"APPROVE");
        Assert.Equal("INDEPENDENT_APPROVAL_REQUIRED",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>f.Author.CommandAsync(approval,default))).Message);
        var decided=await f.Reviewer.CommandAsync(approval,default);Assert.Equal("APPROVED",decided.State);
        Assert.Equal("DRAFT",(await f.Author.OperationAsync(draft.Reference.Id,1,draft.Original.OperationId,default)).State);
        Assert.Equal("EXPECTED_MISMATCH",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>
            f.Reviewer.CommandAsync(approval with {OperationId=Guid.NewGuid()},default))).Message);
        var policy=input with {Name="采用批准依据",Ground=decided.Reference,ProfessionalTerms=null,Decisions=null};
        var active=await PolicyStep(f.Author,await PolicyApproved(f,"POLICY",policy),"ACTIVATE");
        var ground=await f.Author.ReadAsync(draft.Reference.Id,1,null,default);
        var revoked=await PolicyStep(f.Author,ground,"WITHDRAW");Assert.Equal("WITHDRAWN",revoked.Original.State);
        Assert.Equal(active.Reference,(await f.Author.ReadAsync(active.Reference.Id,1,null,default)).Reference);
        var monetary=await PublishedQualitySource(h,"QUALITY","QAP-GROUND-BASIS-1",f.Source with {Decisions=[decision],Characteristics=null,BudgetKind="累计前一百件"});
        var unapproved=await PolicyOpen(f,"GROUND",input with {ProfessionalTerms=monetary});
        Assert.Equal("UNSUPPORTED_BUDGET",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>PolicyStep(f.Reviewer,unapproved,"APPROVE"))).Message);
    }

    [CurrentPermissionPostgresFact]
    public async Task QualityPolicy_competing_activations_leave_one_active_and_revoked_NA_blocks_new_effect()
    {
        await using var h=await Seed();var f=await QualityPolicySetup(h);
        var plan=await PolicyStep(f.Author,await PolicyApproved(f,"PLAN",f.Plan),"FREEZE");
        var input=f.Plan with {ProfessionalTerms=null,Characteristics=null,Plan=plan.Reference};
        var a=await PolicyApproved(f,"POLICY",input);
        var b=await PolicyApproved(f,"POLICY",input);
        await using var independent=server.Context(new TenantContext { CurrentTenantId=h.Tenant });
        var other=Policies(h with {Db=independent},f.Professional.Files);
        async Task<string> Activate(QualityPolicyOwnerV1 o,QualityPolicyViewV1 row)
        {
            try{return (await o.CommandAsync(PolicyChange(row,"ACTIVATE"),default)).State;}
            catch(OrderPriceCorrectionException e) when(e.Status==409){return e.Message;}
        }
        var both=await Task.WhenAll(Activate(f.Author,a),Activate(other,b));
        Assert.Single(both,x=>x=="ACTIVE");Assert.Single(both,x=>x is "RULE_OVERLAP" or "EXPECTED_MISMATCH");
        var loser=await f.Author.ReadAsync((both[0]=="ACTIVE"?b:a).Reference.Id,1,null,default);
        Assert.Equal("RULE_OVERLAP",await Activate(f.Author,loser));
        var na=f.Plan.Bindings[0].TechnicalNa!;
        await PublishedQualitySource(h,"MASTER","QAP-REQ-TECHNICAL-NA-1",f.Source,na.Id,2,false);
        Assert.Equal("TECHNICAL_NA_UNPROVEN",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>f.Author.CommandAsync(PolicyChange(loser,"ACTIVATE"),default))).Message);
        Assert.Equal("FROZEN",(await f.Author.ReadAsync(plan.Reference.Id,1,plan.Reference.Revision,default)).Original.State);
    }
    [CurrentPermissionPostgresFact]
    public async Task QualityPolicy_second_binding_rolls_back_and_confirmed_40001_retries_whole_command()
    {
        var hook=new CommandHook();await using var h=await Seed(hook);var f=await QualityPolicySetup(h);
        var first=f.Plan.Bindings.Single();
        var second=first with { TechnicalNaControl=first.TechnicalNaControl! with { Version="2" } };
        var draft=await PolicyOpen(f,"PLAN",f.Plan with {Bindings=[first,second]});
        var bad=PolicyChange(draft,"SUBMIT");
        Assert.Equal("TECHNICAL_NA_UNPROVEN",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>f.Author.CommandAsync(bad,default))).Message);
        var retained=await f.Author.ReadAsync(draft.Reference.Id,1,null,default);
        Assert.Equal(draft.Reference,retained.Reference);Assert.Null(retained.Original.Packet);
        Assert.Equal(0,await h.Db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM cp6_main_owner_v1.operations WHERE tenant_id={h.Tenant} AND operation_id={bad.OperationId}").SingleAsync());
        var attempts=0;
        hook.Before=async command=>{
            if (!command.CommandText.Contains("FROM cp6_main_owner_v1.operations") || ++attempts != 1) return;
            await using var injected=command.Connection!.CreateCommand();injected.Transaction=command.Transaction;
            injected.CommandText="DO $$ BEGIN RAISE EXCEPTION '模拟决定点序列化失败' USING ERRCODE='40001'; END $$";
            await injected.ExecuteNonQueryAsync();
        };
        var good=PolicyChange(retained,"REVISE") with {Input=f.Plan};
        var result=await f.Author.CommandAsync(good,default);hook.Before=null;
        Assert.True(attempts>=2);Assert.Equal(retained.Original.Draft+1,result.Draft);
        Assert.Equal(result,await f.Author.OperationAsync(good.ObjectId,1,good.OperationId,default));
    }

    [CurrentPermissionPostgresFact]
    public async Task QualityPolicy_authorized_HTTP_hidden_objects_and_original_keys_share_identical_bytes()
    {
        await using var h=await Seed();var f=await QualityPolicySetup(h);
        var binding=f.Plan.Bindings.Single() with { TechnicalNa=null,TechnicalNaControl=null };
        var draft=await PolicyOpen(f,"PLAN",f.Plan with {Bindings=[binding]});
        var settings=await DocumentHostSettings(f.Professional.Files);
        settings["QualitySpecification__EvidenceMode"]="DEMO";
        await using var host=await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!,settings);
        var cookies=await Login(host,h);
        const string root="api/mes/inspections/policy/versions/";
        var url=root+draft.Reference.Id.ToString("D").ToUpperInvariant()+"/1";
        async Task<(HttpStatusCode Status,byte[] Bytes)> Get(string path)
        {
            using var response=await host.Send(OperationsRequest(cookies,HttpMethod.Get,path));
            return (response.StatusCode,await response.Content.ReadAsByteArrayAsync());
        }
        Assert.Equal(HttpStatusCode.OK,(await Get(url)).Status);
        Assert.Equal(HttpStatusCode.OK,(await Get(url+"/operations/"+draft.Original.OperationId)).Status);
        var absent=await Get(root+Guid.NewGuid()+"/1");
        var missingKey=await Get(url+"/operations/"+Guid.NewGuid());
        Assert.Equal(HttpStatusCode.NotFound,absent.Status);Assert.Equal(absent.Bytes,missingKey.Bytes);
        async Task BothHidden(string boundary)
        {
            foreach (var path in new[]{url,url+"/operations/"+draft.Original.OperationId,root+Guid.NewGuid()+"/1"})
            {
                var actual=await Get(path);
                var body=Encoding.UTF8.GetString(actual.Bytes);
                Assert.True(absent.Status==actual.Status,$"{boundary}，HTTP {(int)actual.Status}，{body[..Math.Min(220,body.Length)]}");
                Assert.Equal(absent.Bytes,actual.Bytes);
            }
        }
        var valid=System.Text.Json.JsonSerializer.Serialize(PolicyChange(draft,"REVISE") with {Input=draft.Original.Input},
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        foreach (var extra in new[]{""","kind":"PLAN"}""",""","hiddenSkip":true}"""})
        {
            using var request=OperationsRequest(cookies,HttpMethod.Post,"api/mes/inspections/policy/commands");
            request.Content=new StringContent(valid[..^1]+extra,Encoding.UTF8,"application/json");
            using var response=await host.Send(request);Assert.Equal(HttpStatusCode.BadRequest,response.StatusCode);
        }
        var menu=await h.Db.Sys_Menus.SingleAsync(x=>x.MenuKey==OperationsOwnerV1.Quality);
        await h.Db.Sys_RoleActions.Where(x=>x.RoleId==72 && x.MenuId==menu.MenuId && x.ActionCode=="query").ExecuteDeleteAsync();
        await BothHidden("菜单动作撤权");
        await EngineeringAction(h,OperationsOwnerV1.Quality,"query");
        var departments=await MappingAdmin(h);
        await h.Db.Sys_Users.Where(x=>x.Id==h.User).ExecuteUpdateAsync(x=>x.SetProperty(v=>v.DeptId,departments.Child));
        var scoped=await h.Db.Sys_RoleDataScopes.SingleOrDefaultAsync(r=>r.RoleId==72&&r.ResourceKey==OperationsOwnerV1.Quality);
        if(scoped==null) h.Db.Sys_RoleDataScopes.Add(new(){RoleId=72,ResourceKey=OperationsOwnerV1.Quality,ScopeType=2});
        else scoped.ScopeType=2;
        await h.Db.SaveChangesAsync();h.Db.ChangeTracker.Clear();await BothHidden("有权部门零映射");
        await h.Db.Sys_RoleDataScopes.Where(r=>r.RoleId==72&&r.ResourceKey==OperationsOwnerV1.Quality)
            .ExecuteUpdateAsync(s=>s.SetProperty(p=>p.ScopeType,5));
        var specMenu=await h.Db.Sys_Menus.SingleAsync(x=>x.MenuKey==OperationsOwnerV1.QualitySpecification);
        await h.Db.Sys_RoleActions.Where(x=>x.RoleId==72 && x.MenuId==specMenu.MenuId && x.ActionCode=="query").ExecuteDeleteAsync();
        await BothHidden("来源动作撤权");
        await EngineeringAction(h,OperationsOwnerV1.QualitySpecification,"query");
        h.Db.Sys_RoleFieldPerms.Add(new(){RoleId=72,ResourceKey=OperationsOwnerV1.QualitySpecification,FieldName="Requirements",Access=3});
        await h.Db.SaveChangesAsync();h.Db.ChangeTracker.Clear();await BothHidden("专业字段撤权");
        await DeviceEvidence("wp09-01-http-hidden.json",new { code=(int)absent.Status,body=Encoding.UTF8.GetString(absent.Bytes),
            absent=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(absent.Bytes)),uppercaseAccepted=true,
            roleRevoked=true,scopeEmpty=true,sourceActionRevoked=true,fieldRevoked=true });
    }
}
