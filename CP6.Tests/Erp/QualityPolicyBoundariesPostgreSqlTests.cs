using System.Net;
using System.Text;
using System.Text.Json;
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
    public async Task QualityPolicy_signed_REL_permit_qualifies_exact_trial_and_suspension_blocks_new_review()
    {
        await using var h=await SeedPolicy();
        CP6.WebApi.Seed.MesMenuSeed.EnsureSeeded(h.Db);
        await EngineeringAction(h,OperationsOwnerV1.Quality,"query");
        await EngineeringAction(h,OperationsOwnerV1.Quality,"policy-draft");
        await GrantUomProfile(h);
        var unit=(await MakeUnit(Units(h),BaseUnit("QA-TRIAL-EA","COUNT",0))).Reference;
        var permit=await SignedReservationSource(h);
        var frozen=await Baselines(h,permit.Files).ReadAsync(permit.Scope.Baseline.Id);
        var specs=Specifications(h,permit.Files);
        QualitySpecificationViewV1? pinned=null;
        foreach(var pin in frozen.Original.Check.Sources.Where(p=>p.NativeSchema=="cp6_quality_specification_v1").DistinctBy(p=>p.Reference))
        {
            var member=await specs.ReadAsync(pin.Reference.Id);
            if(member.Version.Body.Product==frozen.Original.Check.Input.ProductRef) { pinned=member;break; }
        }
        Assert.NotNull(pinned);
        var site=permit.Scope.Site;
        var body=pinned.Version.Body with {Name="受许可试制的独立检查",Site=new(site.Owner,site.Id,site.Version,site.Digest),
            Stage="TRIAL_INSPECTION",Purposes=[permit.Scope.Purpose]};
        var specCommand=new QualitySpecificationCommandV1(Guid.NewGuid(),Guid.NewGuid(),"CREATE",null,"编制试制用途独立规格",body);
        await QualityReady(specs,specCommand);
        foreach(var actor in pinned.Votes.Select(v=>v.Body.ActorId).Distinct())
        {
            var reviewer=Specifications(DecisionActor(h,actor),permit.Files);
            await reviewer.CommandAsync(QualityCommand(await reviewer.ReadAsync(specCommand.SpecificationId),"APPROVE"));
        }
        var approved=await specs.ReadAsync(specCommand.SpecificationId);
        Assert.NotNull(approved.CurrentApproval);
        var now=DateTimeOffset.UtcNow;
        var scope=new QualityPolicyScopeV1(body.Product,body.Site,body.Stage,"TRIAL_OUTPUT",permit.Scope.Purpose,unit,
            "1","10",now.AddMinutes(-1),now.AddMinutes(15),null,body.CompletenessDocument,null,permit.Scope.Meter.OccurrenceId,null);
        var rules=body.Requirements.Select(r=>new QualityCharacteristicV1(r.Id,"FULL_COUNT",r.StandardDocument,"ALL",[],null)).ToArray();
        var evidence=rules.Select(r=>r.StandardDocument).Append(body.CompletenessDocument).Distinct().ToArray();
        var terms=await PublishedQualitySource(h,"QUALITY","QAP-STANDARD-1",new(body.Product,body.Site,body.Stage,scope.SourceKind,
            scope.Purpose,now.AddHours(-1),now.AddHours(1),evidence,body.CompletenessDocument,body.CompletenessDocument,"NONCONSUMPTIVE",rules,null,scope));
        var binding=new QualityTechnicalBindingV1(scope,approved.Version.Reference,approved.ControlReference,frozen.Reference,null,
            permit.Scope.DispatchId,permit.Signed.Authorization);
        var plan=new QualityPolicyInputV1("试制受限用途计划","REQUIRED",[binding],terms,rules,null,null,null);
        var qap=Policies(h,permit.Files,false);
        var context=await qap.ContextAsync(default);
        var create=new QualityPolicyCommandV1(Guid.NewGuid(),Guid.NewGuid(),1,"PLAN","CREATE",new(0,0,context.Catalog),
            null,null,plan,"选择原签署许可");
        await qap.CommandAsync(create,default);
        var draft=await qap.ReadAsync(create.ObjectId,1,null,default);
        var submit=PolicyChange(draft,"SUBMIT");
        var receipt=await qap.CommandAsync(submit,default);
        Assert.Equal("IN_REVIEW",receipt.State);
        var different=binding with {UseAuthorization=permit.Signed.Authorization! with {Digest=new string('0',64)}};
        var wrong=create with {ObjectId=Guid.NewGuid(),OperationId=Guid.NewGuid(),Input=plan with {Bindings=[different]}};
        await qap.CommandAsync(wrong,default);
        var mismatched=await qap.ValidateAsync(wrong.ObjectId,1,default);
        Assert.False(mismatched.Complete);
        Assert.Equal("PURPOSE_UNPROVEN",mismatched.Reason);
        await PermitOwner(h,permit.Files,permit.Clock).Command(new(Guid.NewGuid(),permit.Scope.DispatchId,3,"SUSPEND","暂停试制许可"),default);
        var invalid=await qap.ValidateAsync(create.ObjectId,1,default);
        Assert.False(invalid.Complete);
        Assert.Equal("PURPOSE_UNPROVEN",invalid.Reason);
        Assert.Equal(receipt,await qap.OperationAsync(create.ObjectId,1,submit.OperationId,default));
        Assert.Equal(0,await h.Db.Database.SqlQueryRaw<int>(
            """SELECT count(*)::int AS "Value" FROM cp6_main_owner_v1.release_reservation_shares""").SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task QualityPolicy_Frozen_origin_pins_actual_engineering_member_and_independent_quality_document()
    {
        await using var h=await SeedPolicy();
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
        await using var h=await SeedPolicy();var f=await QualityPolicySetup(h);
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
        await using var foreign=await SeedForDatabase(h.Db.Database.GetDbConnection().Database);
        var other=(await QualityPolicySetup(foreign)).Author;
        Assert.Equal(404,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>
            other.OperationAsync(first.Reference.Id,1,first.Original.OperationId,default))).Status);
    }

    [TenantManagementPostgresTheory]
    [InlineData("NONE")]
    [InlineData("EXEMPT")]
    public async Task QualityPolicy_ground_creation_replay_independent_approval_stale_expectation_and_revocation(string mode)
    {
        await using var h=await SeedPolicy();var f=await QualityPolicySetup(h,mode);var doc=f.Professional.Document.Reference;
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
        await using var h=await SeedPolicy();var f=await QualityPolicySetup(h);
        var plan=await PolicyStep(f.Author,await PolicyApproved(f,"PLAN",f.Plan),"FREEZE");
        var input=f.Plan with {ProfessionalTerms=null,Characteristics=null,Plan=plan.Reference};
        var a=await PolicyApproved(f,"POLICY",input);
        var b=await PolicyApproved(f,"POLICY",input);
        await using var independent=server.ContextForDatabase(h.Db.Database.GetDbConnection().Database,new TenantContext { CurrentTenantId=h.Tenant });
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
        var hook=new CommandHook();await using var h=await SeedPolicy(hook);var f=await QualityPolicySetup(h);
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
    public async Task QualityPolicy_inspection_original_checks_frozen_plan_scope_and_recovers_exact_HTTP_receipt_after_restore()
        => await CheckInspectionReceipt(false);

    [CurrentPermissionPostgresFact]
    public async Task QualityPolicy_inspection_mapping_and_independent_population_owners_share_preview_and_historical_HTTP_gates()
        => await CheckInspectionReceipt(true);

    private static async Task PolicyReadScope(Harness h,string resource,int scope)
    {
        var row = await h.Db.Sys_RoleDataScopes.SingleOrDefaultAsync(s => s.RoleId == 72 && s.ResourceKey == resource);
        if (row == null) h.Db.Sys_RoleDataScopes.Add(new() { RoleId=72,ResourceKey=resource,ScopeType=scope });
        else row.ScopeType = scope;
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
    }

    private static async Task<(EngineeringSourceRefV1 Domain, EngineeringSourceRefV1 Lot,
        EngineeringSourceRefV1 MemberSet, EngineeringSourceRefV1 Member)> SeedInspectionPopulationEvidence(Harness h,Guid otherId)
    {
        await PolicyReadScope(h,OperationsOwnerV1.Product,5);
        await EngineeringAction(h,OperationsOwnerV1.BusinessPartner,"query");
        await PolicyReadScope(h,OperationsOwnerV1.BusinessPartner,5);
        var partner = (await Partners(h).ReadAsync(await SeedIdentityPartner(h,"其他成员证据负责人"))).Reference;
        var other = DecisionActor(h,otherId);
        await EngineeringAction(h,OperationsOwnerV1.EngineeringProduct,"add");
        var lot = (await MakeEngineering(other,EngineeringInput() with {Code="R2-LOT"})).Reference;
        var memberSet = (await MakeUnit(Units(other),BaseUnit("R2-SET","R2-SET",0))).Reference;
        await EngineeringAction(h,OperationsOwnerV1.ConfigurationRule,"add");
        await EngineeringAction(h,OperationsOwnerV1.ConfigurationRule,"query");
        await PolicyReadScope(h,OperationsOwnerV1.ConfigurationRule,5);
        var domainBasis = (await MakeEngineering(h,EngineeringInput() with {Code="R2-DOMAIN"})).Reference;
        var domainOwner = ConfigurationRules(other);
        var createDomain = await NewConfiguration(domainOwner,domainBasis);
        await domainOwner.CommandAsync(createDomain);
        var domain = (await domainOwner.ReadAsync(createDomain.RuleId,null)).Reference;
        return (domain,new(lot.Owner,lot.Id,lot.Version,lot.Digest),new(memberSet.Owner,memberSet.Id,memberSet.Version,memberSet.Digest),
            new(partner.Owner,partner.Id,partner.Version,partner.Digest));
    }

    [CurrentPermissionPostgresFact]
    public async Task QualityFinal_mapped_MES_original_HTTP_scope_restore_lost_commit_and_legacy_QC_fence()
        => await CheckInspectionReceipt(false,true);

    private async Task CheckInspectionReceipt(bool checkSources,bool mapped=false)
    {
        var commitFault = new CommitFault();
        var disclosureQueries = new CommandHook();
        await using var h = mapped ? await SeedPolicy(commitFault,disclosureQueries) : await SeedPolicy();
        var settings = await DocumentHostSettings(new ContentStore());
        settings["RequirementEvaluation__EvidenceMode"] = "DEMO";
        settings["QualitySpecification__EvidenceMode"] = "DEMO";
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!,settings,
            requestTimeout:TimeSpan.FromSeconds(60));
        var cookies = await Login(host,h);
        var plannerId = await GrantDelegate(h,"r1-inspection-plan-owner");
        UomProfileRefV1? unit = null;
        (EngineeringSourceRefV1 Domain,EngineeringSourceRefV1 Lot,EngineeringSourceRefV1 MemberSet,EngineeringSourceRefV1 Member)? population = null;
        var fixture = await BaselineSetup(h,beforeCheck:async () =>
        {
            foreach (var action in new[] { "query","add","policy-draft","plan-approve","policy-approve","policy-control" })
                await EngineeringAction(h,OperationsOwnerV1.Quality,action);
            await EngineeringAction(h,OperationsOwnerV1.Mes,"query");
            foreach (var (resource,action) in new[] { ("erp-product","query"),("erp-product","confirm-engineering"),
                ("plm-engineering-product","edit"),("plm-engineering-product","confirm") })
                await EngineeringAction(h,resource,action);
            var scopeRow = await h.Db.Sys_RoleDataScopes.SingleOrDefaultAsync(s => s.RoleId == 72 && s.ResourceKey == OperationsOwnerV1.Quality);
            if (scopeRow == null)
                h.Db.Sys_RoleDataScopes.Add(new() { RoleId=72,ResourceKey=OperationsOwnerV1.Quality,ScopeType=5 });
            else scopeRow.ScopeType = 5;
            await h.Db.SaveChangesAsync();
            h.Db.ChangeTracker.Clear();
            await GrantUomProfile(h);
            unit = (await MakeUnit(Units(h),BaseUnit("QA-RECEIPT-EA","COUNT",0))).Reference;
            if (checkSources || mapped) population = await SeedInspectionPopulationEvidence(h,plannerId);
        },additionalProjectMember:plannerId);
        var files = fixture.Review.Source.Files;
        var storage = new CP6.Core.Services.Pub.LocalFileStore(settings["Storage__LocalRoot"]);
        foreach (var entry in files.Bytes) await storage.SaveAsync(new MemoryStream(entry.Value),entry.Key);
        var baselines = Baselines(h,files);
        var frozen = await baselines.FreezeAsync(fixture.Command);
        var baseline = await baselines.ReadAsync(frozen.Baseline.Id);
        var pin = baseline.Original.Check.Sources.First(s => s.NativeSchema == "cp6_quality_specification_v1");
        var specification = await Specifications(h,files).ReadAsync(pin.Reference.Id);
        var body = specification.Version.Body;
        var requirement = Assert.Single(body.Requirements);
        var document = requirement.StandardDocument;
        var now = DateTimeOffset.UtcNow;
        var scope = new QualityPolicyScopeV1(body.Product,body.Site,body.Stage,"PURCHASE_RECEIPT",Assert.Single(body.Purposes),unit!,
            "1","10",now.AddMinutes(-1),now.AddHours(1),null,document,null,null,null);
        var rules = new QualityCharacteristicV1[] { new(requirement.Id,"FULL_COUNT",document,"ALL",[],null) };
        var evidence = new QualitySourceOriginalV1(scope.Product,scope.Site,scope.Stage,scope.SourceKind,scope.Purpose,
            now.AddHours(-2),now.AddHours(2),[document],document,document,"NONCONSUMPTIVE",rules,null,scope);
        var terms = await PublishedQualitySource(h,"QUALITY","QAP-STANDARD-1",evidence);
        var binding = new QualityTechnicalBindingV1(scope,specification.Version.Reference,specification.ControlReference,
            frozen.Baseline,null,null,null);
        var author = Policies(h,files,registeredMaster:false);
        var planner = Policies(DecisionActor(h,plannerId),files,registeredMaster:false);

        async Task<QualityPolicyViewV1> Approve(QualityPolicyOwnerV1 creator,QualityPolicyOwnerV1 approver,
            string kind,QualityPolicyInputV1 input)
        {
            var context = await creator.ContextAsync(default);
            var command = new QualityPolicyCommandV1(Guid.NewGuid(),Guid.NewGuid(),1,kind,"CREATE",new(0,0,context.Catalog),
                null,null,input,"编制有完整原件的检验规则");
            var created = await creator.CommandAsync(command,default);
            var draft = await creator.ReadAsync(created.Reference.Id,created.Reference.Version,created.Reference.Revision,default);
            return await PolicyStep(approver,await PolicyStep(creator,draft,"SUBMIT"),"APPROVE");
        }
        var planInput = new QualityPolicyInputV1("独立持有的冻结计划","REQUIRED",[binding],terms,rules,null,null,null);
        var plan = await PolicyStep(planner,await Approve(planner,author,"PLAN",planInput),"FREEZE");
        var policyInput = planInput with { Name="检验执行人拥有的策略",ProfessionalTerms=null,Characteristics=null,Plan=plan.Reference };
        var policy = await PolicyStep(author,await Approve(author,planner,"POLICY",policyInput),"ACTIVATE");
        Assert.Equal(plannerId,plan.Original.Creator);
        Assert.Equal(h.User,policy.Original.Creator);

        var product = await SeedIdentityProduct(h,"QAP",checkSources ? "其他物料负责人" : "price-owner");
        var productCode = await h.Db.ProductMasters.Where(p => p.Id == product).Select(p => p.ProductCd).SingleAsync();
        var mappings = EngineeringMappings(h);
        var business = Assert.Single(await mappings.BusinessChoicesAsync(productCode));
        var mapping = await MakeMapping(h,new() { EngineeringRef=scope.Product,BusinessRef=business.Reference,SiteRef=scope.Site,
            Purpose="质检工单的物料与厂区",Evidence="模拟资料中的两个 Owner 对应原件",ConflictsResolved=true });
        await mappings.CommandAsync(MappingAction(mapping,"CONFIRM"));
        var confirmed = await mappings.ReadAsync(mapping.Reference.Id,null);
        var workOrder = new CP6.Entity.DomainModels.Mes.WorkOrder { WorkOrderNo="QAP-R1-RECEIPT",ProductCd=productCode,
            BaseCd="QUALITY",ProductionQty=1,Status=4,Creator="price-owner" };
        h.Db.WorkOrders.Add(workOrder);
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();

        var source = new QualityInspectionSourceV1(confirmed.Reference,binding,workOrder.WorkOrderNo,null,1,
            DateTimeOffset.UtcNow,"1",document,[new("0","1")],"DISCRETE",document,[new("A",new("0","1"),document)],document,
            RequiresReleaseUse:false);
        if (checkSources && population is { } refs)
            source = source with { Domain=refs.Domain,Lot=refs.Lot,MemberSet=refs.MemberSet,
                Members=[new("A",new("0","1"),refs.Member)] };
        source = source with { Membership=QualityPolicyOwnerV1.Membership(source.Members) };
        if (mapped)
        {
            var proof = population!.Value;
            var map = Leaf(binding,document,document,"PART-1","0","1") with {SourceMapping=proof.Member,
                EffectMapping=proof.MemberSet,AliasHead=proof.Lot};
            source = source with {EffectMapping=map};
            var professional = new FinalSources(h,binding.Scope.Stage) {Change=RegisterEmpty(map,proof.Domain)};
            var registrar = Policies(h,files,registeredMaster:false,familySource:professional);
            await QualityNative(h,(a,t)=>registrar.CommitFamilyControlAsync(h.Db,a,professional.Owner,professional.Change,t));
        }
        var sourceOriginal = EngineeringProductStoreV1.Encode(source);
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_quality_policy_v1.inspection_sources(tenant_id,environment_id,mode,work_order_id,revision,active,body,digest)
            VALUES({h.Tenant},{ScopeEnvironment},'DEMO',{workOrder.Id},1,true,{sourceOriginal},{EngineeringProductStoreV1.Digest(sourceOriginal)})
            """);
        var service = new QualityInspectionService(h.Db,new MesSequenceService(h.Db),owner:PolicyAuthority(h),policy:author);
        var inspection = new CP6.Entity.DTOs.Mes.QualityInspectionDto { WorkOrderNo=workOrder.WorkOrderNo,InspectorCd="QC",
            InspectionType=1,InspectionQty=1,InspectionDate=DateTime.Today,Items=[] };
        var command = new QualityPolicyInspectionCommandV1(Guid.NewGuid(),null,1,policy.Expected.Catalog,policy.Reference,inspection);
        QualityPolicyInspectionReceiptV1 saved;
        QualityMappedInspectionCommandV1? mappedCommand = null;
        if (mapped)
        {
            var preview = await author.PreviewAsync(workOrder.WorkOrderNo,null,default);
            Assert.NotNull(preview.ContextStamp);
            mappedCommand = new(command,preview.ContextStamp);
            var deniedLegacy = await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>service.RecordPolicyAsync(command,default));
            Assert.Equal("QAP_MAPPED_COMMAND_REQUIRED",deniedLegacy.Message);
            await h.Db.Database.ExecuteSqlRawAsync("ALTER TABLE cp6_quality_policy_v1.effect_uses ADD CONSTRAINT wp0902_reject_use CHECK (false) NOT VALID");
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>service.RecordMappedPolicyAsync(mappedCommand,default));
            Assert.False(await h.Db.QualityInspections.AnyAsync(i=>i.WorkOrderNo==workOrder.WorkOrderNo));
            Assert.Equal(1L,await h.Db.Database.SqlQueryRaw<long>("SELECT max(revision) AS \"Value\" FROM cp6_quality_policy_v1.family_cuts").SingleAsync());
            await h.Db.Database.ExecuteSqlRawAsync("ALTER TABLE cp6_quality_policy_v1.effect_uses DROP CONSTRAINT wp0902_reject_use");
            commitFault.Armed = true;
            var unknown = await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>service.RecordMappedPolicyAsync(mappedCommand,default));
            Assert.Equal("OPERATIONS_OUTCOME_UNKNOWN",unknown.Message);
            saved = await author.InspectionOperationAsync(workOrder.WorkOrderNo,command.OperationId,default);
            Assert.Equal(mappedCommand.ExpectedTaskContext,saved.SubmittedContext);
            Assert.Equal(2,saved.TaskContext!.DirectoryRevision);
        }
        else saved = await service.RecordPolicyAsync(command,default);
        Assert.Equal(plan.Reference,saved.Resolution.Plan);
        Assert.Single(saved.Resolution.Instructions);
        Assert.Single(Assert.Single(saved.Resolution.Sampling!).Members);

        async Task<(HttpStatusCode Status,byte[] Body,double Milliseconds)> Get(string path)
        {
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            using var request = OperationsRequest(cookies,HttpMethod.Get,path);
            using var response = await host.Send(request);
            return (response.StatusCode,await response.Content.ReadAsByteArrayAsync(),
                System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
        const string root = "api/mes/inspections/policy/";
        string VersionUrl(QualityPolicyRefV1 r) => $"{root}versions/{r.Id:D}/{r.Version}?revision={r.Revision}";
        string OperationUrl(Guid key) => $"{root}entries/operations/{key:D}?workOrder={workOrder.WorkOrderNo}";
        var before = await Get(OperationUrl(command.OperationId));
        Assert.True(before.Status == HttpStatusCode.OK,Encoding.UTF8.GetString(before.Body));
        using var complete = JsonDocument.Parse(before.Body);
        var payload = complete.RootElement.GetProperty("data").Deserialize<QualityPolicyInspectionReceiptV1>(
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.NotNull(payload);
        Assert.Equal(MainOwnerOperationJournalV1.Encode(saved),MainOwnerOperationJournalV1.Encode(payload));

        Task<byte[]> OriginalJournal() => h.Db.Database.SqlQuery<byte[]>($"""
            SELECT result_bytes AS "Value" FROM cp6_main_owner_v1.operations
            WHERE tenant_id={h.Tenant} AND operation_id={command.OperationId}
            """).SingleAsync();
        var journalBefore = await OriginalJournal();
        if (mapped)
        {
            var observations = new List<object>();
            var purchase=new PurchaseInspectionPolicyRequestV1("GR1","L1","PO1","R1","ITEM",null,"SITE","SUPPLIER","1",
                new("EA","1"),source.EffectMapping!.Source,"PART-1",source.OccurredAt,null);
            using var gr=OperationsRequest(cookies,HttpMethod.Post,"purchase-inspection-policies/resolve",purchase);
            using var grResponse=await host.Send(gr);
            Assert.Equal(HttpStatusCode.OK,grResponse.StatusCode);
            using var grBody=JsonDocument.Parse(await grResponse.Content.ReadAsByteArrayAsync());
            Assert.Equal("UNKNOWN",grBody.RootElement.GetProperty("mode").GetString());
            Assert.Equal(JsonValueKind.Null,grBody.RootElement.GetProperty("policyRef").ValueKind);
            var current = await author.PreviewAsync(workOrder.WorkOrderNo,null,default);
            Assert.True(current.ContextStamp!=null,current.Resolution.Reason);
            var duplicate = mappedCommand! with {ExpectedTaskContext=current.ContextStamp!,Entry=command with {OperationId=Guid.NewGuid()}};
            Assert.Equal("QAP_ORIGINAL_COMMAND_REQUIRED",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>
                service.RecordMappedPolicyAsync(duplicate,default))).Message);
            foreach (var resource in new[] {OperationsOwnerV1.BusinessPartner,OperationsOwnerV1.UomProfile,
                OperationsOwnerV1.EngineeringProduct,OperationsOwnerV1.ConfigurationRule})
            {
                await PolicyReadScope(h,resource,1);
                int? sameReadCount = null;
                if (resource==OperationsOwnerV1.BusinessPartner)
                {
                    async Task<string[]> DenialReads(Guid operation)
                    {
                        var reads = new List<string>();
                        disclosureQueries.Before = q => { reads.Add(q.CommandText); return Task.CompletedTask; };
                        try
                        {
                            Assert.Equal(404,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                                author.InspectionOperationAsync(workOrder.WorkOrderNo,operation,default))).Status);
                        }
                        finally { disclosureQueries.Before=null; }
                        return reads.ToArray();
                    }
                    // 权限修订变化后先填充普通读取的编译缓存，再比较同一修订下的两个完整查询。
                    await DenialReads(Guid.NewGuid());
                    var miss = await DenialReads(Guid.NewGuid());
                    var unreadableReads = await DenialReads(command.OperationId);
                    Assert.Contains(miss,q=>q.Contains("inspection_adoptions",StringComparison.Ordinal));
                    Assert.Contains(miss,q=>q.Contains("result_bytes",StringComparison.Ordinal));
                    Assert.Equal(miss,unreadableReads);
                    sameReadCount=miss.Length;
                }
                var absent = await Get(OperationUrl(Guid.NewGuid()));
                var mappedHidden = await Get(OperationUrl(command.OperationId));
                var preview = await Get(root+"preview?workOrder="+workOrder.WorkOrderNo);
                using var post = OperationsRequest(cookies,HttpMethod.Post,root+"mapped-entries",mappedCommand!);
                using var replay = await host.Send(post);
                Assert.Equal(HttpStatusCode.NotFound,absent.Status);
                Assert.Equal(absent.Status,mappedHidden.Status);Assert.Equal(absent.Body,mappedHidden.Body);
                Assert.True(absent.Status==preview.Status,$"{resource} 预览 {(int)preview.Status}");Assert.Equal(absent.Body,preview.Body);
                Assert.Equal(absent.Status,replay.StatusCode);Assert.Equal(absent.Body,await replay.Content.ReadAsByteArrayAsync());
                await PolicyReadScope(h,resource,5);
                var mappedRestored = await Get(OperationUrl(command.OperationId));
                Assert.Equal(HttpStatusCode.OK,mappedRestored.Status);Assert.Equal(before.Body,mappedRestored.Body);
                observations.Add(new {resource,hidden=404,restored=200,sameBytes=true,sameReadCount,
                    absentMilliseconds=absent.Milliseconds,hiddenMilliseconds=mappedHidden.Milliseconds});
            }
            using var same = OperationsRequest(cookies,HttpMethod.Post,root+"mapped-entries",mappedCommand!);
            using var response = await host.Send(same);
            Assert.Equal(HttpStatusCode.OK,response.StatusCode);
            Assert.Equal(before.Body,await response.Content.ReadAsByteArrayAsync());
            Assert.Equal(1,await h.Db.QualityInspections.CountAsync(i=>i.WorkOrderNo==workOrder.WorkOrderNo));
            Assert.Equal(1L,await h.Db.Database.SqlQueryRaw<long>("SELECT count(*) AS \"Value\" FROM cp6_quality_policy_v1.effect_uses").SingleAsync());
            Assert.Equal(journalBefore,await OriginalJournal());
            var upstream=new FinalSources(h,binding.Scope.Stage,document.Owner);
            var origin=new QualityMapOriginV1(document,document);
            var currentPopulation=new QualityPopulationV1(source.Binding,source.OccurredAt,source.PopulationQuantity,source.Domain,
                source.Ranges,source.UnitKind,source.MemberSet,source.Members,source.Lot,source.RequiresReleaseUse,source.Membership);
            upstream.Source=new(new(h.Tenant,ScopeEnvironment,"DEMO",document,document,currentPopulation),
                source.EffectMapping! with {Revision=2},null!);
            var registrar=Policies(h,files,registeredMaster:false,mappedSource:upstream);
            Task<long> Register() => QualityNative(h,(a,t)=>registrar.RegisterInspectionMappingAsync(h.Db,a,workOrder.WorkOrderNo,1,
                origin,upstream.Source.Mapping.PartKey,t));
            Assert.Equal(2L,await Register());Assert.Equal(2L,await Register());
            Assert.Equal(2L,(await registrar.PreviewAsync(workOrder.WorkOrderNo,null,default)).SourceRevision);
            upstream.OwnerEnabled=false;
            Assert.Equal("QAP_SOURCE_UNAVAILABLE",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>
                registrar.PreviewAsync(workOrder.WorkOrderNo,null,default))).Message);
            var historic=await Get(OperationUrl(command.OperationId));
            Assert.Equal(before.Body,historic.Body);
            await DeviceEvidence("wp09-02-mes.json",new {observations,useCount=1,inspectionCount=1,
                receiptSha256=MainOwnerOperationJournalV1.Digest(before.Body),lostCommit=true,oldWriterRefused=true});
            return;
        }
        if (checkSources)
        {
            var results = new List<object>();
            foreach (var (field,resource,menu) in new[] {
                ("登记映射的商业物料",OperationsOwnerV1.Product,(string?)null),("独立成员证据",OperationsOwnerV1.BusinessPartner,null),
                ("总体物理域",OperationsOwnerV1.ConfigurationRule,null),
                ("成员集单位",OperationsOwnerV1.UomProfile,null),("批次指向的工程对象",OperationsOwnerV1.EngineeringProduct,null),
                ("登记厂区",OperationsOwnerV1.PhysicalSite,"space-site"),
                ("工程修订",OperationsOwnerV1.EngineeringRevision,OperationsOwnerV1.EngineeringRevision),
                ("独立质量规格",OperationsOwnerV1.QualitySpecification,OperationsOwnerV1.QualitySpecification),
                ("专业文档",OperationsOwnerV1.ControlledDocument,OperationsOwnerV1.ControlledDocument),
                ("冻结技术基线",OperationsOwnerV1.EngineeringBaseline,OperationsOwnerV1.EngineeringBaseline) })
            {
                async Task SetRead(bool enabled)
                {
                    if (menu == null) { await PolicyReadScope(h,resource,enabled ? 5 : 1); return; }
                    var grants = h.Db.Sys_RoleActions.Where(a=>a.RoleId==72 && a.ActionCode=="query" &&
                        h.Db.Sys_Menus.Any(m=>m.MenuId==a.MenuId && m.MenuKey==menu));
                    if (enabled) await EngineeringAction(h,menu,"query");
                    else Assert.Equal(1,await grants.ExecuteDeleteAsync());
                }
                await SetRead(false);
                var absent = await Get(OperationUrl(Guid.NewGuid()));
                var denied = await Get(OperationUrl(command.OperationId));
                var preview = await Get(root+"preview?workOrder="+workOrder.WorkOrderNo);
                Assert.Equal(HttpStatusCode.NotFound,absent.Status);
                Assert.True(denied.Status==HttpStatusCode.NotFound,field);
                Assert.Equal(absent.Body,denied.Body);
                Assert.True(preview.Status==HttpStatusCode.NotFound,$"{field}，预览 {(int)preview.Status}");
                Assert.Equal(absent.Body,preview.Body);
                using var replayRequest = OperationsRequest(cookies,HttpMethod.Post,root+"entries",command);
                using var repeat = await host.Send(replayRequest);
                Assert.Equal(HttpStatusCode.NotFound,repeat.StatusCode);
                Assert.Equal(absent.Body,await repeat.Content.ReadAsByteArrayAsync());
                if (resource == OperationsOwnerV1.Product || resource == OperationsOwnerV1.BusinessPartner)
                    Assert.Equal(HttpStatusCode.OK,(await Get(VersionUrl(policy.Reference))).Status);
                await SetRead(true);
                var recovered = await Get(OperationUrl(command.OperationId));
                Assert.Equal(HttpStatusCode.OK,recovered.Status);
                Assert.Equal(before.Body,recovered.Body);
                results.Add(new {field,resource,missing=(int)absent.Status,hidden=(int)denied.Status,preview=(int)preview.Status,
                    replay=(int)repeat.StatusCode,restored=(int)recovered.Status,sameDeniedBody=true,sameReceipt=true,
                    missingMs=absent.Milliseconds,hiddenMs=denied.Milliseconds});
            }
            // 当前来源、物料身份和映射都前移，仍须按采用时的准确三个版本恢复。
            var newer = EngineeringProductStoreV1.Encode(source with {PopulationQuantity="2"});
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_quality_policy_v1.inspection_sources(tenant_id,environment_id,mode,work_order_id,revision,active,body,digest)
                VALUES({h.Tenant},{ScopeEnvironment},'DEMO',{workOrder.Id},2,false,{newer},{EngineeringProductStoreV1.Digest(newer)})
                """);
            await mappings.CommandAsync(MappingAction(confirmed,"DISABLE"));
            await h.Db.ProductMasters.Where(p=>p.Id==product).ExecuteUpdateAsync(p=>p.SetProperty(v=>v.QtyUnit,"R2"));
            Assert.NotEqual(business.Reference.Version,(await ProductIdentity(h).ReadAsync(product)).Version);
            var historical = await Get(OperationUrl(command.OperationId));
            Assert.Equal(HttpStatusCode.OK,historical.Status);
            Assert.Equal(before.Body,historical.Body);
            Assert.Equal(journalBefore,await OriginalJournal());
            var adoptions = await h.Db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM cp6_quality_policy_v1.inspection_adoptions WHERE adoption_id={command.OperationId}
                """).SingleAsync();
            Assert.Equal(1,adoptions);
            await DeviceEvidence("wp09-01-r2-inspection-gates.json",new {results,sourceRevision=saved.SourceRevision,
                historicalStatus=(int)historical.Status,receiptSha256=MainOwnerOperationJournalV1.Digest(historical.Body),
                journalSha256=MainOwnerOperationJournalV1.Digest(journalBefore),adoptions});
            return;
        }
        var scopes = h.Db.Sys_RoleDataScopes.Where(s => s.RoleId == 72 && s.ResourceKey == OperationsOwnerV1.Quality);
        Assert.Equal(1,await scopes.ExecuteUpdateAsync(s => s.SetProperty(row => row.ScopeType,1)));

        var policyAfter = await Get(VersionUrl(policy.Reference));
        var planAfter = await Get(VersionUrl(plan.Reference));
        var inspectionStillVisible = (await service.GetByNoAsync(saved.InspectionNo)) != null;
        var missing = await Get(OperationUrl(Guid.NewGuid()));
        var hidden = await Get(OperationUrl(command.OperationId));
        int replayStatus;
        try
        {
            await service.RecordPolicyAsync(command,default);
            replayStatus = 200;
        }
        catch (OrderPriceCorrectionException ex)
        {
            replayStatus = ex.Status;
        }
        var journalWhileHidden = await OriginalJournal();

        Assert.Equal(1,await scopes.ExecuteUpdateAsync(s => s.SetProperty(row => row.ScopeType,5)));
        var restored = await Get(OperationUrl(command.OperationId));
        var journalAfter = await OriginalJournal();
        var adoptionCount = await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_quality_policy_v1.inspection_adoptions
            WHERE tenant_id={h.Tenant} AND adoption_id={command.OperationId}
            """).SingleAsync();
        await DeviceEvidence("wp09-01-r1-inspection-receipt.json",new {
            policyStatus=(int)policyAfter.Status,planStatus=(int)planAfter.Status,inspectionStillVisible,
            missingStatus=(int)missing.Status,hiddenStatus=(int)hidden.Status,replayStatus,restoredStatus=(int)restored.Status,
            missingBody=Encoding.UTF8.GetString(missing.Body),hiddenBody=hidden.Status==HttpStatusCode.NotFound ? Encoding.UTF8.GetString(hidden.Body) : null,
            sameDeniedBody=missing.Body.AsSpan().SequenceEqual(hidden.Body),sameCompleteReceipt=before.Body.AsSpan().SequenceEqual(restored.Body),
            completeReceiptSha256=MainOwnerOperationJournalV1.Digest(before.Body),
            journalBeforeSha256=MainOwnerOperationJournalV1.Digest(journalBefore),journalWhileHiddenSha256=MainOwnerOperationJournalV1.Digest(journalWhileHidden),
            journalAfterSha256=MainOwnerOperationJournalV1.Digest(journalAfter),adoptionCount,
            instructions=saved.Resolution.Instructions.Length,sampling=saved.Resolution.Sampling!.Length,
            observedAt=DateTimeOffset.UtcNow,missingMilliseconds=missing.Milliseconds,hiddenMilliseconds=hidden.Milliseconds
        });
        Assert.Equal(HttpStatusCode.OK,policyAfter.Status);
        Assert.True(inspectionStillVisible);
        Assert.Equal(HttpStatusCode.NotFound,planAfter.Status);
        Assert.Equal(HttpStatusCode.NotFound,missing.Status);
        Assert.Equal(HttpStatusCode.NotFound,hidden.Status);
        Assert.Equal(missing.Body,hidden.Body);
        Assert.Equal(404,replayStatus);
        Assert.Equal(HttpStatusCode.OK,restored.Status);
        Assert.Equal(before.Body,restored.Body);
        Assert.Equal(journalBefore,journalWhileHidden);
        Assert.Equal(journalBefore,journalAfter);
        Assert.Equal(1,adoptionCount);
    }

    private sealed class SimulatedPolicyEvidence(Guid actor, EngineeringSourceRefV1 reference) : IQualityPolicyEvidenceSourceV1
    {
        public string SourceOwner => reference.Owner;
        public bool Readable { get; set; } = true;
        public Task<bool> CanReadOriginalAsync(CP6.Core.EFDbContext.CP6Context transaction,Guid subject,Guid environment,
            string mode,EngineeringSourceRefV1 requested,CancellationToken ct) =>
            Task.FromResult(transaction.Database.CurrentTransaction != null && environment==ScopeEnvironment &&
                mode=="DEMO" && subject==actor && requested==reference && Readable);
    }

    [CurrentPermissionPostgresFact]
    public async Task QualityPolicy_registered_evidence_owner_must_read_exact_original_and_missing_or_duplicate_readers_hide_it()
    {
        await using var h = await SeedPolicy();
        var f = await QualityPolicySetup(h);
        var reference = new EngineeringSourceRefV1("DEMO.质量证据签发方",Guid.NewGuid(),"1",new string('a',64));
        var source = new SimulatedPolicyEvidence(h.User,reference);
        var input = f.Plan with {Characteristics=[f.Plan.Characteristics![0] with {Method=reference}]};
        var catalog = (await f.Author.ContextAsync(default)).Catalog;
        var command = new QualityPolicyCommandV1(Guid.NewGuid(),Guid.NewGuid(),1,"PLAN","CREATE",new(0,0,catalog),null,null,input,"模拟独立签发方");
        QualityPolicyOwnerV1 Reader(params IQualityPolicyEvidenceSourceV1[] adapters)
        {
            var files = f.Professional.Files;
            var owner = PolicyAuthority(h);
            var fence = ScopeFence(h);
            var baseline = Baselines(h,files);
            return new(h.Db,owner,fence,new("DEMO"),Specifications(h,files),baseline,new(h.Db,owner,fence,baseline,new("DEMO")),
                Documents(h,files),technicalAuthorities:[new SimulatedMasterNa()],evidenceSources:adapters);
        }
        var reader = Reader(source);
        var saved = await reader.CommandAsync(command,default);
        var missing = await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>reader.OperationAsync(command.ObjectId,1,Guid.NewGuid(),default));
        Assert.Equal(404,missing.Status);
        source.Readable = false;
        foreach (var candidate in new[] { reader,Reader(),Reader(source,source) })
        {
            var denied = await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>candidate.OperationAsync(command.ObjectId,1,command.OperationId,default));
            Assert.Equal((missing.Status,missing.Message),(denied.Status,denied.Message));
        }
        source.Readable = true;
        Assert.Equal(saved,await reader.OperationAsync(command.ObjectId,1,command.OperationId,default));
        var wrong = input with {Characteristics=[input.Characteristics![0] with {Method=reference with {Digest=new string('b',64)}}]};
        Assert.Equal(404,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>reader.CommandAsync(command with {
            OperationId=Guid.NewGuid(),ObjectId=Guid.NewGuid(),Input=wrong},default))).Status);
    }

    [CurrentPermissionPostgresFact]
    public async Task QualityPolicy_version_ground_rules_scope_and_professional_source_read_the_same_independent_evidence()
    {
        await using var h = await SeedPolicy();
        var f = await QualityPolicySetup(h);
        await EngineeringAction(h,"erp-product","query");
        await PolicyReadScope(h,OperationsOwnerV1.Product,5);
        var business = (await ProductIdentity(h).ReadAsync(await SeedIdentityProduct(h,"TERMS","其他专业依据负责人"))).Reference;
        var binding = f.Plan.Bindings[0] with {TechnicalNa=null,TechnicalNaControl=null};
        var plain = f.Plan with {Bindings=[binding],ProfessionalTerms=null};
        var rule = Assert.Single(plain.Characteristics!);
        var doc = f.Professional.Document.Reference;
        var ground = plain with {Mode="EXEMPT",Characteristics=null};
        var basis = new QualityGroundDecisionV1(rule.RequirementId,"WAIVED",doc,doc);
        var cases = new List<(string Field,string Kind,QualityPolicyInputV1 Input)>();
        void Rule(string field,QualityCharacteristicV1 edited) => cases.Add((field,"PLAN",plain with {Characteristics=[edited]}));
        void Scope(string field,QualityPolicyScopeV1 edited) => cases.Add((field,"PLAN",plain with {Bindings=[binding with {Scope=edited}]}));
        Rule("标准",rule with {StandardDocument=business});
        Rule("测点模板",rule with {PointTemplate=business});
        Rule("抽样表",rule with {SamplingTable=business});
        Rule("同质性",rule with {Homogeneity=business});
        Rule("方法",rule with {Method=business});
        Scope("供应商",binding.Scope with {Supplier=business,SupplierNotApplicable=null});
        Scope("供应商不适用依据",binding.Scope with {SupplierNotApplicable=business});
        Scope("配置依据",binding.Scope with {Configuration=business});
        Scope("物理域",binding.Scope with {Domains=[new(business,[new("0","1")])]});
        cases.Add(("Ground 依据","GROUND",ground with {Decisions=[basis with {Basis=business}]}));
        cases.Add(("Ground 豁免授权","GROUND",ground with {Decisions=[basis with {WaiverAuthority=business}]}));
        foreach (var (field,original) in new[] { ("原件理由",f.Source with {Reason=business}),
            ("原件范围授权",f.Source with {ScopeAuthority=business}),("原件内规则",f.Source with {Characteristics=[rule with {Method=business}]}),
            ("原件内决定",f.Source with {Decisions=[basis with {Basis=business}]}),
            ("原件内范围",f.Source with {AuthorizedScope=binding.Scope with {SupplierNotApplicable=business}}) })
        {
            var reference = await PublishedQualitySource(h,"QUALITY","QAP-STANDARD-1",original);
            cases.Add((field,"PLAN",plain with {ProfessionalTerms=reference}));
        }

        var settings = await DocumentHostSettings(f.Professional.Files);
        settings["QualitySpecification__EvidenceMode"] = "DEMO";
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!,settings,
            requestTimeout:TimeSpan.FromSeconds(60));
        var cookies = await Login(host,h);
        const string api = "api/mes/inspections/policy/";
        async Task<(HttpStatusCode Status,byte[] Body)> Get(string path)
        {
            using var request = OperationsRequest(cookies,HttpMethod.Get,api+path);
            using var response = await host.Send(request);
            return (response.StatusCode,await response.Content.ReadAsByteArrayAsync());
        }
        var spec = binding.Specification;
        var options = $"options?owner={spec.Owner}&id={spec.Id:D}&version={spec.Version}&digest={spec.Digest}";
        var missing = await Get($"versions/{Guid.NewGuid():D}/1/operations/{Guid.NewGuid():D}");
        Assert.Equal(HttpStatusCode.NotFound,missing.Status);
        var catalog = (await f.Author.ContextAsync(default)).Catalog;
        var rows = new List<(string Field,string Path,byte[] Body,QualityPolicyCommandV1 Command)>();
        foreach (var (field,kind,input) in cases)
        {
            var create = new QualityPolicyCommandV1(Guid.NewGuid(),Guid.NewGuid(),1,kind,"CREATE",new(0,0,catalog),null,null,input,field);
            var receipt = await f.Author.CommandAsync(create,default);
            var path = $"versions/{receipt.Reference.Id:D}/1/operations/{create.OperationId:D}";
            var before = await Get(path);
            Assert.True(before.Status==HttpStatusCode.OK,field);
            rows.Add((field,path,before.Body,create));
        }
        var first = new QualityPolicyCommandV1(Guid.NewGuid(),Guid.NewGuid(),1,"PLAN","CREATE",new(0,0,catalog),null,null,plain,"准确旧版");
        var originalReceipt = await f.Author.CommandAsync(first,default);
        var firstView = await f.Author.ReadAsync(first.ObjectId,1,null,default);
        await f.Author.CommandAsync(PolicyChange(firstView,"REVISE") with { Input=plain with {Characteristics=[rule with {Method=business}]} },default);
        var firstPath = $"versions/{first.ObjectId:D}/1/operations/{first.OperationId:D}";
        var beforeRevision = await Get(firstPath);
        Assert.Equal(HttpStatusCode.OK,beforeRevision.Status);
        var alternatives = await Get(options);
        Assert.Equal(HttpStatusCode.OK,alternatives.Status);
        Assert.Contains(cases.Last().Input.ProfessionalTerms!.Id.ToString("D"),Encoding.UTF8.GetString(alternatives.Body));
        await PolicyReadScope(h,OperationsOwnerV1.Product,1);
        var deniedOld = await Get(firstPath);
        Assert.Equal(HttpStatusCode.NotFound,deniedOld.Status);
        Assert.Equal(missing.Body,deniedOld.Body);
        Assert.Equal(404,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>f.Author.CommandAsync(first,default))).Status);
        var deniedOptions = await Get(options);
        Assert.Equal(HttpStatusCode.NotFound,deniedOptions.Status);
        Assert.Equal(missing.Body,deniedOptions.Body);
        foreach (var row in rows)
        {
            var denied = await Get(row.Path);
            Assert.True(denied.Status==HttpStatusCode.NotFound,row.Field);
            Assert.Equal(missing.Body,denied.Body);
            var version = await Get($"versions/{row.Command.ObjectId:D}/1?revision=1");
            Assert.Equal(HttpStatusCode.NotFound,version.Status);
            Assert.Equal(missing.Body,version.Body);
            using var replayRequest = OperationsRequest(cookies,HttpMethod.Post,api+"commands",row.Command);
            using var replay = await host.Send(replayRequest);
            Assert.Equal(HttpStatusCode.NotFound,replay.StatusCode);
            Assert.Equal(missing.Body,await replay.Content.ReadAsByteArrayAsync());
        }
        await PolicyReadScope(h,OperationsOwnerV1.Product,5);
        Assert.Equal(beforeRevision.Body,(await Get(firstPath)).Body);
        Assert.Equal(originalReceipt,await f.Author.CommandAsync(first,default));
        foreach (var row in rows)
        {
            var restored = await Get(row.Path);
            Assert.Equal(HttpStatusCode.OK,restored.Status);
            Assert.Equal(row.Body,restored.Body);
        }
        Assert.Equal(alternatives.Body,(await Get(options)).Body);
        await DeviceEvidence("wp09-01-r2-policy-gates.json",new {fields=rows.Select(r=>r.Field),hidden=404,restored=200,
            identicalHiddenBodies=true,identicalOriginalReceipts=true,optionsRestored=true,currentRevisionGatesOlderReplay=true});
    }

    [CurrentPermissionPostgresFact]
    public async Task QualityPolicy_authorized_HTTP_hidden_objects_and_original_keys_share_identical_bytes()
    {
        await using var h=await SeedPolicy();var f=await QualityPolicySetup(h);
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
        var recoveryTimings=new List<object>();
        async Task BothHidden(string boundary)
        {
            var unknown=Guid.NewGuid();
            foreach (var (kind,path) in new[]{("现有对象",url),("现有原键",url+"/operations/"+draft.Original.OperationId),
                ("缺失原键",url+"/operations/"+unknown),("缺失对象",root+unknown+"/1")})
            {
                var started=System.Diagnostics.Stopwatch.GetTimestamp();
                var actual=await Get(path);
                recoveryTimings.Add(new {boundary,kind,elapsedMilliseconds=System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds});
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
        var enabledMenu=h.Db.Sys_Menus.Where(x=>x.MenuId==menu.MenuId);
        await enabledMenu.ExecuteUpdateAsync(s=>s.SetProperty(m=>m.Enable,false));
        try { await BothHidden("质检菜单停用"); }
        finally { await enabledMenu.ExecuteUpdateAsync(s=>s.SetProperty(m=>m.Enable,menu.Enable)); }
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
            menuDisabled=true,roleRevoked=true,scopeEmpty=true,sourceActionRevoked=true,fieldRevoked=true,recoveryTimings });
    }
}
