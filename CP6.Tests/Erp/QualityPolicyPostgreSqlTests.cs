using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using CP6.Tests.Platform;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private async Task<Harness> SeedPolicy(params IInterceptor[] interceptors) =>
        await SeedForDatabase(await server.CreateIsolatedDatabaseAsync(),interceptors);

    private static OperationsOwnerV1 PolicyAuthority(Harness h)
    {
        var catalog = new AuthorizationCatalogStoreV1();
        RegisterQualityPolicyCatalog(catalog);
        catalog.Seal();
        return new(h.Db,new OperationsHttp { HttpContext=h.Http },_ => Task.FromResult(h.User),catalog.Capture);
    }

    private static void RegisterQualityPolicyCatalog(AuthorizationCatalogStoreV1 catalog)
    {
        foreach (var resource in new[] { OperationsOwnerV1.Quality,OperationsOwnerV1.Mes,OperationsOwnerV1.Product,OperationsOwnerV1.BusinessPartner,
            OperationsOwnerV1.EngineeringProduct,OperationsOwnerV1.EngineeringRevision,OperationsOwnerV1.PhysicalSite,
            OperationsOwnerV1.UomProfile,OperationsOwnerV1.QualitySpecification,OperationsOwnerV1.ControlledDocument,OperationsOwnerV1.FileContent,
            "plm-engineering-baseline","plm-engineering-output-relations","plm-engineering-manufacturing","wms-plate-mold","plm-engineering-iteration",
            "plm-configuration-rule","plm-engineering-bom","plm-engineering-routing","plm-tool-specification","erp-plate-mold","mes-machine",
            "mes-work-center","product","plm-requirement-set","plm-engineering-requirement",ReleaseUsePolicy.Resource }.Distinct())
        {
            catalog.RegisterScope(resource,resource,resource == OperationsOwnerV1.PhysicalSite ? [5] : [1,2,3,4,5],5);
            catalog.RegisterFields(resource,resource switch
            {
                OperationsOwnerV1.QualitySpecification => [new("Metadata","规格资料"),new("Requirements","完整质量要求")],
                OperationsOwnerV1.ControlledDocument => [new("Metadata","文档资料"),new("Content","文档内容")],
                OperationsOwnerV1.FileContent => [new("Content","文件内容"),new("FileName","文件名称")],
                OperationsOwnerV1.BusinessPartner => [new("BpName","往来单位名称")],
                ReleaseUsePolicy.Resource => [new("Decision","政策与签署依据"),new("Meter","计量上限"),new("Scope","技术与使用范围")],
                "plm-engineering-iteration" => [new("Metadata","项目计划"),new("Inputs","准确输入"),new("Tasks","任务交付")],
                "plm-requirement-set" => [new("Scope","适用范围"),new("Members","准确成员")],
                "plm-engineering-requirement" => [new("Definition","需求定义"),new("Source","需求来源")],
                "wms-plate-mold" => ToolFields.Select(field=>new FieldRegistry.Field(field,field)).ToArray(),
                _ => []
            });
        }
    }

    private static QualityPolicyOwnerV1 Policies(Harness h,ContentStore files,bool registeredMaster = true,
        IQualityMappedSourceV1? mappedSource=null,IQualityFamilyChangeSourceV1? familySource=null,IQualityConsumerResultSourceV1? results=null,
        DeviationClaimService? claims=null)
    {
        var owner = PolicyAuthority(h); var fence = ScopeFence(h); var baseline = Baselines(h,files);
        return new(h.Db,owner,fence,new("DEMO"),Specifications(h,files),baseline,new(h.Db,owner,fence,baseline,new("DEMO")),
            Documents(h,files),technicalAuthorities:registeredMaster ? [new SimulatedMasterNa()] : [],
            populationSources:mappedSource == null ? [] : [mappedSource],familySources:familySource == null ? [] : [familySource],
            consumerResults:results == null ? [] : [results],evidenceSources:mappedSource is IQualityPolicyEvidenceSourceV1 evidence ? [evidence] : [],
            deviationClaims:claims);
    }

    private sealed class SimulatedMasterNa(string mode = "DEMO") : IQualityTechnicalNaSourceV1
    {
        public string AuthorityOwner => "MASTER";
        public async Task<QualityTechnicalNaReadV1?> ReadAuthorizedAsync(CP6.Core.EFDbContext.CP6Context db,Guid reader,Guid environment,
            string evidenceMode,EngineeringSourceRefV1 reference,bool holdCurrent,CancellationToken ct)
        {
            if (db.Database.CurrentTransaction == null || environment != ScopeEnvironment || evidenceMode != mode || reader == Guid.Empty ||
                reference.Owner != AuthorityOwner) return null;
            var store = new QualityPolicyStoreV1(db,environment,evidenceMode);
            var head = await store.Source(reference,ct);
            if (head == null || head.SchemaName != "QAP-REQ-TECHNICAL-NA-1") return null;
            var original = await db.Database.SqlQuery<byte[]>($"""
                SELECT body AS "Value" FROM cp6_quality_policy_v1.source_originals WHERE tenant_id={db.CurrentTenantId} AND environment_id={environment}
                AND mode={evidenceMode} AND issuer={AuthorityOwner} AND source_id={reference.Id} AND version={reference.Version}
                AND digest={reference.Digest} ORDER BY control LIMIT 1
                """).SingleOrDefaultAsync(ct);
            return original == null ? null : new(AuthorityOwner,db.CurrentTenantId,environment,evidenceMode,reference,
                NaControl(reference,head.Control,head.Active),head.Active,QualityPolicyStoreV1.Decode<QualitySourceOriginalV1>(original,reference.Digest));
        }
    }
    private static EngineeringSourceRefV1 NaControl(EngineeringSourceRefV1 reference,long revision,bool active) =>
        new(reference.Owner,reference.Id,revision.ToString(System.Globalization.CultureInfo.InvariantCulture),QualityPolicyRules.Digest(new {reference,revision,active}));

    private static async Task<EngineeringSourceRefV1> PublishedQualitySource(Harness h,string issuer,string schema,
        QualitySourceOriginalV1 original,Guid? id=null,int control=1,bool active=true,string mode="DEMO")
    {
        // 隔离库由模拟签发方发布独立原件。质量业务接口与运行角色均不能签发这些证明。
        var bytes = EngineeringProductStoreV1.Encode(original);
        var reference = new EngineeringSourceRefV1(issuer,id ?? Guid.NewGuid(),"1",EngineeringProductStoreV1.Digest(bytes));
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_quality_policy_v1.source_originals(tenant_id,environment_id,mode,issuer,source_id,version,control,schema_name,active,body,digest)
            VALUES({h.Tenant},{ScopeEnvironment},{mode},{issuer},{reference.Id},'1',{control},{schema},{active},{bytes},{reference.Digest})
            """);
        return reference;
    }

    private sealed record PolicyFixture(QualityFixture Professional,QualityPolicyInputV1 Plan,QualitySourceOriginalV1 Source,QualityPolicyOwnerV1 Author,QualityPolicyOwnerV1 Reviewer);
    private async Task<PolicyFixture> QualityPolicySetup(Harness h,string? groundMode=null,string stage="IQC",string minimum="1",string maximum="10",UomProfileVersionV1? stockUnit=null)
    {
        var f = await QualitySetup(h);
        if (stage != "IQC") f=f with {Create=f.Create with {Body=f.Create.Body! with {Stage=stage,Purposes=["PRODUCTION"]}}};
        if (groundMode != null)
        {
            var initial=f.Create.Body!;
            var r=initial.Requirements.Single() with { Applicability=groundMode=="NONE"?"NOT_APPLICABLE":"APPLIES",
                ApplicabilityBasis=groundMode=="NONE"?f.Document.Reference:null,Waivable=groundMode=="EXEMPT",
                WaiverBasis=groundMode=="EXEMPT"?f.Document.Reference:null };
            f=f with {Create=f.Create with {Body=initial with {Requirements=[r]}}};
        }
        var spec = await QualityApprove(h,f);
        foreach (var action in new[] { "query","add","edit","policy-draft","plan-approve","ground-approve","policy-approve","policy-control" })
            await EngineeringAction(h,OperationsOwnerV1.Quality,action);
        await EngineeringAction(h,OperationsOwnerV1.Mes,"query");
        await GrantUomProfile(h);
        var unit = stockUnit ?? await MakeUnit(Units(h),BaseUnit("QA-EA","COUNT",0));
        var body = spec.Version.Body; var document = f.Document.Reference;
        var now = DateTimeOffset.UtcNow;
        var scope = new QualityPolicyScopeV1(body.Product,body.Site,body.Stage,stage=="IQC"?"PURCHASE_RECEIPT":"OUTPUT",body.Purposes.Single(),unit.Reference,
            minimum,maximum,now.AddHours(-1),now.AddHours(3),null,document,null,null,null);
        var term = new QualityCharacteristicV1(body.Requirements.Single().Id,"FULL_COUNT",document,"ALL",[],null);
        var original = new QualitySourceOriginalV1(scope.Product,scope.Site,scope.Stage,scope.SourceKind,scope.Purpose,
            now.AddDays(-1),now.AddDays(1),[document],document,document,"NONCONSUMPTIVE",[term],null,scope);
        var na = await PublishedQualitySource(h,"MASTER","QAP-REQ-TECHNICAL-NA-1",original);
        var basis = await PublishedQualitySource(h,"QUALITY","QAP-STANDARD-1",original);
        var binding = new QualityTechnicalBindingV1(scope,spec.Version.Reference,spec.ControlReference,null,na,null,null,NaControl(na,1,true));
        return new(f,new("进货标签抽检","REQUIRED",[binding],basis,[term],null,null,null),original,
            Policies(h,f.Files),Policies(DecisionActor(h,f.First),f.Files));
    }

    private static async Task<QualityPolicyViewV1> PolicyOpen(PolicyFixture f,string kind,QualityPolicyInputV1 input,
        QualityPolicyRefV1? previous=null, bool verifyCreateReplay = true)
    {
        var author=f.Author;var context=await author.ContextAsync(default);
        var command=new QualityPolicyCommandV1(Guid.NewGuid(),previous?.Id ?? Guid.NewGuid(),(previous?.Version ?? 0)+1,kind,"CREATE",
            new(0,0,context.Catalog),previous,null,input,"建立准确版本");
        var created=await author.CommandAsync(command,default);
        if (verifyCreateReplay)
            Assert.Equal(created,await author.CommandAsync(command,default));
        return await author.ReadAsync(created.Reference.Id,created.Reference.Version,null,default);
    }

    private static QualityPolicyCommandV1 PolicyChange(QualityPolicyViewV1 view,string action) => new(Guid.NewGuid(),view.Reference.Id,
        view.Reference.Version,view.Original.Kind,action,view.Expected,null,action is "APPROVE" or "RETURN" ? view.Original.Packet?.Id : null,null,"执行独立质量决定");

    private static async Task<QualityPolicyViewV1> PolicyStep(QualityPolicyOwnerV1 actor,QualityPolicyViewV1 view,string action)
    {
        var receipt=await actor.CommandAsync(PolicyChange(view,action),default);
        return await actor.ReadAsync(receipt.Reference.Id,receipt.Reference.Version,null,default);
    }

    private static async Task<QualityPolicyViewV1> PolicyApproved(PolicyFixture f,string kind,QualityPolicyInputV1 input,
        QualityPolicyRefV1? previous=null, bool verifyCreateReplay = true)
    {
        var view=await PolicyOpen(f,kind,input,previous,verifyCreateReplay);
        if (kind!="GROUND") view=await PolicyStep(f.Author,view,"SUBMIT");
        return await PolicyStep(f.Reviewer,view,"APPROVE");
    }

    [CurrentPermissionPostgresFact]
    public async Task QualityPolicy_technical_NA_requires_original_label_successor_replaces_active_and_recovery_reads_original()
    {
        var fault=new CommitFault();
        await using var h=await SeedPolicy(fault);var f=await QualityPolicySetup(h);
        var first=await PolicyOpen(f,"PLAN",f.Plan);
        // 模拟签发原件仍在库内，移除签发方合同后不得采用其哈希。
        var noIssuer=Policies(h,f.Professional.Files,registeredMaster:false);
        Assert.Equal(404,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>
            noIssuer.ReadAsync(first.Reference.Id,1,null,default))).Status);
        Assert.DoesNotContain(await noIssuer.OptionsAsync(f.Plan.Bindings[0].Specification,default),
            x=>x.Schema=="QAP-REQ-TECHNICAL-NA-1");
        var inReview=await PolicyStep(f.Author,first,"SUBMIT");
        Assert.Equal("INDEPENDENT_APPROVAL_REQUIRED",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>
            f.Author.CommandAsync(PolicyChange(inReview,"APPROVE"),default))).Message);
        var frozen=await PolicyStep(f.Author,await PolicyStep(f.Reviewer,inReview,"APPROVE"),"FREEZE");
        Assert.Equal("IMMUTABLE_VERSION",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>
            f.Author.CommandAsync(PolicyChange(frozen,"REVISE") with {Input=f.Plan},default))).Message);
        var input=f.Plan with { Name="进货检验策略",ProfessionalTerms=null,Characteristics=null,Plan=frozen.Reference };
        var active=await PolicyStep(f.Author,await PolicyApproved(f,"POLICY",input),"ACTIVATE");
        var next=await PolicyApproved(f,"POLICY",input,active.Reference);
        var command=PolicyChange(next,"ACTIVATE");
        fault.Armed=true;
        Assert.Equal("OPERATIONS_OUTCOME_UNKNOWN",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>f.Author.CommandAsync(command,default))).Message);
        var receipt=await f.Author.OperationAsync(command.ObjectId,command.Version,command.OperationId,default);
        Assert.Equal("ACTIVE",receipt.State);
        Assert.Equal(receipt,await f.Author.CommandAsync(command,default));
        var old=await f.Author.ReadAsync(active.Reference.Id,1,null,default);
        Assert.Equal("SUSPENDED",old.Original.State);Assert.Equal(receipt.Catalog,old.Original.Catalog);
        Assert.Equal("ACTIVE",(await f.Author.ReadAsync(active.Reference.Id,1,active.Reference.Revision,default)).Original.State);
        Assert.Equal("SAME_KEY_DIFFERENT_PAYLOAD",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>
            f.Author.CommandAsync(command with { Reason="另一意图" },default))).Message);
        var without=f.Plan with { Characteristics=[] };
        var invalid=await PolicyOpen(f,"PLAN",without);
        Assert.Equal("QUALITY_REQUIREMENTS_INCOMPLETE",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>PolicyStep(f.Author,invalid,"SUBMIT"))).Message);
        var qualityMenu=await h.Db.Sys_Menus.SingleAsync(m=>m.MenuKey==OperationsOwnerV1.Quality);
        await h.Db.Sys_RoleActions.Where(a=>a.RoleId==72 && a.MenuId==qualityMenu.MenuId && a.ActionCode=="policy-control").ExecuteDeleteAsync();
        Assert.Equal(receipt,await f.Author.CommandAsync(command,default));
        var stillActive=await f.Author.ReadAsync(receipt.Reference.Id,receipt.Reference.Version,null,default);
        Assert.Equal(403,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>
            f.Author.CommandAsync(PolicyChange(stillActive,"SUSPEND"),default))).Status);
    }
    [CurrentPermissionPostgresFact]
    public async Task QualityPolicy_real_inspection_adopts_in_one_transaction_registered_legacy_writers_and_original_key()
    {
        var failure=new CommitFault();await using var h=await SeedPolicy(failure);var f=await QualityPolicySetup(h);
        var scope=f.Plan.Bindings.Single().Scope;
        await EngineeringAction(h,"erp-product","query");
        await EngineeringAction(h,"erp-product","confirm-engineering");
        await EngineeringAction(h,"plm-engineering-product","edit");
        await EngineeringAction(h,"plm-engineering-product","confirm");
        var businessId=await SeedIdentityProduct(h,"QAP");
        var mapping=EngineeringMappings(h);
        var code=await h.Db.ProductMasters.Where(p=>p.Id==businessId).Select(p=>p.ProductCd).SingleAsync();
        var business=(await mapping.BusinessChoicesAsync(code)).Single();
        var draft=await MakeMapping(h,new(){EngineeringRef=scope.Product,BusinessRef=business.Reference,SiteRef=scope.Site,
            Purpose="检验工单物料及厂区",Evidence="模拟业务资料中两位 Owner 的原始对应关系",ConflictsResolved=true});
        await mapping.CommandAsync(MappingAction(draft,"CONFIRM"));
        var confirmed=await mapping.ReadAsync(draft.Reference.Id,null);
        var wo=new CP6.Entity.DomainModels.Mes.WorkOrder{WorkOrderNo="QAP-"+Guid.NewGuid().ToString("N")[..12],
            ProductCd=code,BaseCd="QUALITY",ProductionQty=2,Status=4,Creator="price-owner"};
        h.Db.WorkOrders.Add(wo);await h.Db.SaveChangesAsync();h.Db.ChangeTracker.Clear();
        var dto=new CP6.Entity.DTOs.Mes.QualityInspectionDto{WorkOrderNo=wo.WorkOrderNo,InspectorCd="QAP",InspectionType=1,
            InspectionQty=2,InspectionDate=DateTime.Today,Items=[]};
        var legacy=new QualityInspectionService(h.Db,new MesSequenceService(h.Db),owner:PolicyAuthority(h),policy:f.Author);
        var previous=await legacy.CreateAsync(dto,null);Assert.NotEmpty(previous);
        var doc=f.Professional.Document.Reference;
        var source=new QualityInspectionSourceV1(confirmed.Reference,f.Plan.Bindings.Single(),wo.WorkOrderNo,null,1,
            DateTimeOffset.UtcNow,"2",doc,[new("0","2")],"DISCRETE",doc,[new("A",new("0","1"),doc),new("B",new("1","2"),doc)],doc);
        source=source with {Membership=QualityPolicyOwnerV1.Membership(source.Members)};
        var body=EngineeringProductStoreV1.Encode(source);
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_quality_policy_v1.inspection_sources(tenant_id,environment_id,mode,work_order_id,revision,active,body,digest)
            VALUES({h.Tenant},{ScopeEnvironment},'REAL',{wo.Id},1,true,{body},{EngineeringProductStoreV1.Digest(body)})
            """);
        Assert.False(await QualityPolicyOwnerV1.Registered(h.Db,f.Author,wo.WorkOrderNo,previous,default));
        await legacy.UpdateAsync(previous,dto,null);
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_quality_policy_v1.inspection_sources(tenant_id,environment_id,mode,work_order_id,revision,active,body,digest)
            VALUES({h.Tenant},{ScopeEnvironment},'DEMO',{wo.Id},1,true,{body},{EngineeringProductStoreV1.Digest(body)})
            """);
        Assert.Equal("QAP_ORIGINAL_COMMAND_REQUIRED",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>legacy.CreateAsync(dto,null))).Message);
        Assert.Equal("QAP_ORIGINAL_COMMAND_REQUIRED",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>legacy.UpdateAsync(previous,dto,null))).Message);
        var empty=await f.Author.PreviewAsync(wo.WorkOrderNo,Guid.NewGuid(),default);
        Assert.Equal("NO_RULE",empty.Resolution.Reason);
        var plan=await PolicyStep(f.Author,await PolicyApproved(f,"PLAN",f.Plan),"FREEZE");
        var input=f.Plan with { ProfessionalTerms=null,Characteristics=null,Plan=plan.Reference };
        var active=await PolicyStep(f.Author,await PolicyApproved(f,"POLICY",input),"ACTIVATE");
        var preview=await f.Author.PreviewAsync(wo.WorkOrderNo,Guid.NewGuid(),default);
        Assert.Equal(active.Reference,preview.Resolution.Policy);
        var instruction=Assert.Single(preview.Resolution.Sampling!);
        Assert.Equal(2,instruction.RequiredCount);Assert.False(instruction.MeasuredFactsPresent);Assert.False(instruction.DecisionPresent);
        var service=new QualityInspectionService(h.Db,new MesSequenceService(h.Db),owner:PolicyAuthority(h),policy:f.Author);
        var command=new QualityPolicyInspectionCommandV1(Guid.NewGuid(),null,1,preview.Resolution.Catalog,active.Reference,dto);
        var rejected=command with {OperationId=Guid.Parse("a259dee4-ba2c-4f16-b5d2-1ed3c4134c23")};
        await h.Db.Database.ExecuteSqlRawAsync("""
            ALTER TABLE cp6_quality_policy_v1.inspection_adoptions ADD CONSTRAINT wp0901_rejected_consumer
            CHECK(adoption_id <> 'a259dee4-ba2c-4f16-b5d2-1ed3c4134c23'::uuid) NOT VALID
            """);
        try
        {
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>service.RecordPolicyAsync(rejected,default));
            Assert.Equal(1,await h.Db.QualityInspections.CountAsync(q=>q.WorkOrderNo==wo.WorkOrderNo));
            Assert.Equal(0,await h.Db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM cp6_quality_policy_v1.inspection_adoptions WHERE adoption_id={rejected.OperationId}").SingleAsync());
            Assert.Equal(0,await h.Db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM cp6_main_owner_v1.operations WHERE operation_id={rejected.OperationId}").SingleAsync());
        }
        finally {await h.Db.Database.ExecuteSqlRawAsync("ALTER TABLE cp6_quality_policy_v1.inspection_adoptions DROP CONSTRAINT wp0901_rejected_consumer");}
        failure.Armed=true;
        Assert.Equal("OPERATIONS_OUTCOME_UNKNOWN",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>service.RecordPolicyAsync(command,default))).Message);
        var original=await f.Author.InspectionOperationAsync(wo.WorkOrderNo,command.OperationId,default);
        var replay=await service.RecordPolicyAsync(command,default);
        Assert.Equal(original.InspectionNo,replay.InspectionNo);
        Assert.Equal(9,(await legacy.GetByNoAsync(original.InspectionNo))!.OverallResult);
        Assert.Equal(1,await h.Db.Database.SqlQuery<int>($"SELECT count(*)::integer AS \"Value\" FROM cp6_quality_policy_v1.inspection_adoptions WHERE tenant_id={h.Tenant}").SingleAsync());
        dto.OverallResult=1;
        Assert.Equal("QAP_MEASUREMENT_RECEIPT_REQUIRED",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>
            service.RecordPolicyAsync(command with {OperationId=Guid.NewGuid(),InspectionNo=original.InspectionNo},default))).Message);
        var old=await legacy.GetByNoAsync(original.InspectionNo);Assert.Equal(9,old!.OverallResult);
        dto.OverallResult=null;
        var correction=await service.RecordPolicyAsync(command with {OperationId=Guid.NewGuid(),InspectionNo=original.InspectionNo},default);
        Assert.Equal(original.InspectionNo,correction.InspectionNo);

        // 模拟交接前已存在冲突的权威目录。常规启用命令拒绝制造这种状态。
        var conflicting=active.Original with {Id=Guid.NewGuid(),Creator=f.Professional.First,OperationId=Guid.NewGuid(),Catalog=active.Original.Catalog+1};
        await using(var tx=await h.Db.Database.BeginTransactionAsync())
        {
            var store=new QualityPolicyStoreV1(h.Db,ScopeEnvironment,"DEMO");
            await store.Lock(true,default);
            const string journal="SIMULATED-PREVIOUS-CATALOG";
            await store.Append(conflicting,journal,default);
            await new MainOwnerOperationJournalV1(h.Db).Store(journal,journal,conflicting.OperationId,h.User,
                MainOwnerOperationJournalV1.Encode(conflicting.Id),conflicting.Id,[conflicting.Id],new {simulated=true},default);
            await tx.CommitAsync();
        }
        foreach(var hint in new[]{active.Reference.Id,conflicting.Id,Guid.NewGuid()})
        {var conflict=await f.Author.PreviewAsync(wo.WorkOrderNo,hint,default);Assert.Equal("CONFLICT",conflict.Resolution.Reason);Assert.Null(conflict.Resolution.Policy);}
        var qualityScope=await h.Db.Sys_RoleDataScopes.SingleOrDefaultAsync(s=>s.RoleId==72 && s.ResourceKey==OperationsOwnerV1.Quality);
        if(qualityScope==null)h.Db.Sys_RoleDataScopes.Add(new(){RoleId=72,ResourceKey=OperationsOwnerV1.Quality,ScopeType=1});
        else qualityScope.ScopeType=1;
        await h.Db.SaveChangesAsync();h.Db.ChangeTracker.Clear();
        var restricted=await f.Author.PreviewAsync(wo.WorkOrderNo,active.Reference.Id,default);
        Assert.Equal("INCOMPLETE_RULE_SET",restricted.Resolution.Reason);Assert.Null(restricted.Resolution.Policy);
    }

    [CurrentPermissionPostgresFact]
    public async Task QualityPolicy_empty_catalog_has_no_authored_policy_or_adoption()
    {
        await using var h = await SeedPolicy();
        var f=await QualityPolicySetup(h);
        var context=await f.Author.ContextAsync(default);
        Assert.Equal(1,context.Catalog);
        Assert.Empty(await f.Author.ListAsync(f.Plan.Bindings[0].Specification.Id,1,default));
        Assert.Contains(await f.Author.OptionsAsync(f.Plan.Bindings[0].Specification,default),
            choice=>choice.Reference==f.Plan.Bindings[0].TechnicalNa);
        Assert.True(await h.Db.Database.SqlQueryRaw<bool>("""
            SELECT pg_catalog.to_regclass('cp6_quality_policy_v1.revisions') IS NOT NULL AS "Value"
            """).SingleAsync());
        Assert.False(await h.Db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT FROM cp6_quality_policy_v1.revisions WHERE tenant_id={h.Tenant})
              OR EXISTS (SELECT FROM cp6_quality_policy_v1.inspection_adoptions WHERE tenant_id={h.Tenant}) AS "Value"
            """).SingleAsync());
    }
}
