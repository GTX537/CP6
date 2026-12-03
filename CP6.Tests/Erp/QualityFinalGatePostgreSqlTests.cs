using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Wms;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using CP6.Core.Services.Common;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    // 模拟上游服务只在当前测试租户、DEMO 环境和同一条事务连接内提供已签发原件。
    private sealed class FinalSources(Harness h,string stage,string sourceOwner="SIMULATED-SOURCE") : IQualityPurchaseSourceV1,IQualityMappedBatchSourceV1,
        IQualityFamilyChangeSourceV1,IQualityOrdinaryStockCurrentV1,IQualityPolicyEvidenceSourceV1
    {
        public string SourceOwner => sourceOwner;
        public string Owner => stage == "IQC" ? "QA-IQC" : "QA-IPQC";
        public string Consumer => "SIMULATED-STOCK";
        public string EffectContract => StockR5 ? "QA-IQC-01/R5" : "QA-POL-01/R1";
        internal bool StockR5;
        internal bool EffectWriterEnabled=true;
        internal EngineeringSourceRefV1? Disposition;
        public string Producer => "PUR_GR";
        internal PurchaseQualityBasisV1? Purchase;
        internal QualityMappedSourceCutV1[] Batch = [];
        internal QualityMappedSourceCutV1? Source;
        internal QualityFamilyChangeV1? Change;
        internal QualityConsumerProofV1? Result;
        internal bool OwnerEnabled = true;
        internal bool EvidenceReadable = true;
        internal readonly List<EngineeringSourceRefV1> EvidenceReads=[];
        internal readonly List<QualityEffectIdentityV1> ResultReads=[];
        private bool Caller(CP6Context db,Guid actor,Guid env,string mode) => db.Database.CurrentTransaction!=null &&
            ReferenceEquals(db,h.Db) && db.CurrentTenantId==h.Tenant && actor==h.User && env==ScopeEnvironment && mode=="DEMO";
        private bool Available(CP6Context db,Guid actor,Guid environment,string mode) =>
            OwnerEnabled && Caller(db,actor,environment,mode);
        public Task<bool> CanReadOriginalAsync(CP6Context db,Guid actor,Guid env,string mode,EngineeringSourceRefV1 reference,CancellationToken ct)
        {
            EvidenceReads.Add(reference);
            return Task.FromResult(EvidenceReadable && Caller(db,actor,env,mode) && Source?.SourceCut.Source==reference);
        }
        public Task<QualityPolicySourceCutV1?> ReadAuthorizedCurrentAsync(CP6Context db,Guid actor,Guid env,string mode,
            EngineeringSourceRefV1 source,CancellationToken ct) => Task.FromResult(Available(db,actor,env,mode) && Source?.SourceCut.Source == source ? Source.SourceCut : null);
        public Task<QualityMappedSourceCutV1?> HoldMappingAsync(CP6Context db,Guid actor,Guid env,string mode,
            EngineeringSourceRefV1 source,string part,CancellationToken ct) =>
            Task.FromResult(Available(db,actor,env,mode) && Source?.SourceCut.Source == source && Source.Mapping.PartKey == part
                ? Source with {Transaction=db.Database.CurrentTransaction!} : null);
        public Task<QualityAuthorizedFamilyChangeV1?> HoldAuthorizedChangeAsync(CP6Context db,Guid actor,Guid env,string mode,Guid key,CancellationToken ct) =>
            Task.FromResult(Available(db,actor,env,mode) && Change?.RequestKey == key
                ? new QualityAuthorizedFamilyChangeV1(Change,db.Database.CurrentTransaction!,h.Tenant,env,mode) : null);
        public Task<QualityMappedSourceCutV1[]> HoldMappingsAsync(CP6Context db,Guid actor,Guid env,string mode,
            QualityMappedLocatorV1[] locators,CancellationToken ct) => Task.FromResult(Available(db,actor,env,mode)
                ? Batch.Select(b=>b with {Transaction=db.Database.CurrentTransaction!}).ToArray() : []);
        public Task<PurchaseQualityBasisV1?> HoldPurchaseAsync(CP6Context db,Guid actor,Guid env,string mode,
            ReturnStockWireSourceV1 source,string partKey,CancellationToken ct) => Task.FromResult(Available(db,actor,env,mode) &&
                Purchase?.Original.ReceiptSource==source && Purchase.Original.PartKey==partKey
                ? Purchase with {Transaction=db.Database.CurrentTransaction!} : null);
        public Task<QualityConsumerResultCutV1?> ReadAuthorizedResultAsync(CP6Context db,Guid actor,Guid env,string mode,
            QualityEffectIdentityV1 effect,CancellationToken ct)
        {
            ResultReads.Add(effect);
            return Task.FromResult(Caller(db,actor,env,mode) && Result?.Effect == effect
                ? new QualityConsumerResultCutV1(Result,db.Database.CurrentTransaction!,h.Tenant,env,mode) : null);
        }
        public Task<bool> HoldEffectWriterAsync(CP6Context db,Guid actor,Guid env,string mode,QualityEffectIdentityV1 effect,CancellationToken ct) =>
            Task.FromResult(EffectWriterEnabled && ReferenceEquals(db,h.Db) && db.Database.CurrentTransaction!=null &&
                actor==h.User && db.CurrentTenantId==h.Tenant && env==ScopeEnvironment && mode=="DEMO" && effect.Consumer==Consumer);
        public Task<QualityStockAdmissionV1?> HoldStockAdmissionAsync(CP6Context db,Guid actor,Guid env,string mode,
            QualityEffectIdentityV1 effect,QualityRangeV1[] local,CancellationToken ct) =>
            Task.FromResult(Available(db,actor,env,mode) && Disposition!=null
                ? new QualityStockAdmissionV1(db.Database.CurrentTransaction!,effect,local,Disposition,[Disposition]) : null);
    }

    private static QualityEffectMappingV1 Leaf(QualityTechnicalBindingV1 binding,EngineeringSourceRefV1 domain,
        EngineeringSourceRefV1 evidence,string part,string start,string end)
    {
        string extent = QualityEffectCoordinatesV1.Text(QualityPolicyRules.Quantity(end)-QualityPolicyRules.Quantity(start));
        var purchase = binding.Scope.Stage == "IQC";
        var wire = new ReturnStockWireSourceV1(purchase?"PUR_GR":"MES_OUTPUT",purchase?"GR_RECEIPT":"OUTPUT",
            "SIMULATED-100","LINE-1","EXECUTE-1","1");
        return new(wire,part,binding.Scope.Stage,domain,binding.Scope.PopulationUnit,binding.Scope.PopulationUnit,extent,
            [new(new("0",extent),new(start,end))],evidence,evidence,evidence,1,[evidence],null,evidence,null);
    }

    private static Task<T> QualityNative<T>(Harness h, Func<OperationsAccessV1,CancellationToken,Task<T>> body) =>
        PolicyAuthority(h).ExecuteAsync(OperationsOwnerV1.Quality,"query",true,body);

    private static QualityFamilyChangeV1 RegisterEmpty(QualityEffectMappingV1 map,EngineeringSourceRefV1 evidence) =>
        new(Guid.NewGuid(),new(map.Domain,map.Stage),map.CanonicalUnit,0,"REGISTER",evidence,evidence,[],"NOT_REQUIRED_PROVEN");

    private static QualityFamilyHeadV1 Reinspection(string id,QualityRangeV1[] ranges,EngineeringSourceRefV1 cause) =>
        new(id,1,null,"OPEN",ranges,cause,null,[new(id,"REINSPECTION","OPEN",ranges,cause,null,[])]);

    [CurrentPermissionPostgresFact]
    public async Task QualityFinal_prerequisite_product_menu_preserves_prior_Owner_at_preferred_id()
    {
        await using var h=await SeedPolicy();
        await EngineeringAction(h,"pub-role-perm","edit");
        var occupied=await h.Db.Sys_Menus.AsNoTracking().SingleAsync(m=>m.MenuId==9144);
        Assert.Equal("pub-role-perm",occupied.MenuKey);
        await GrantProductIdentity(h);
        var product=await h.Db.Sys_Menus.AsNoTracking().SingleAsync(m=>m.MenuKey=="erp-product");
        Assert.NotEqual(occupied.MenuId,product.MenuId);
        Assert.Equal(occupied.MenuKey,await h.Db.Sys_Menus.Where(m=>m.MenuId==occupied.MenuId)
            .Select(m=>m.MenuKey).SingleAsync());
        Assert.True(await h.Db.Sys_RoleActions.AnyAsync(a=>a.RoleId==72 && a.MenuId==product.MenuId && a.ActionCode=="query"));
    }

    [Fact]
    public void QualityFinal_transfer_keeps_original_obligation_and_covers_every_coordinate()
    {
        var doc=new EngineeringSourceRefV1("模拟原件",Guid.NewGuid(),"1",new string('a',64));
        var unit=new UomProfileRefV1("计数单位",Guid.NewGuid(),"1",doc.Digest);
        var head=Reinspection("原族",[new("0","100")],doc);
        var first=new QualityFamilyChangeV1(Guid.NewGuid(),new(doc,"IQC"),unit,0,"REGISTER",doc,doc,[head],"COMPLETE");
        var cut=QualityPolicyOwnerV1.ApplyFamilyChange(null,first);
        var transferred=head with {Revision=2,PreviousDigest=QualityPolicyRules.Digest(head),State="WITHDRAWN",
            Obligations=[head.Obligations[0] with {State="TRANSFERRED",Successors=["接收一","接收二"]}]};
        var a=Reinspection("接收一",[new("0","60")],doc);
        var b=Reinspection("接收二",[new("65","100")],doc);
        var transfer=first with {ExpectedDirectory=1,Kind="TRANSFER",Replacements=[transferred,a,b]};
        Assert.Equal("FAMILY_TRANSFER_INCOMPLETE",Assert.Throws<OrderPriceCorrectionException>(()=>
            QualityPolicyOwnerV1.ApplyFamilyChange(cut,transfer)).Message);
        b=Reinspection("接收二",[new("55","100")],doc);
        var next=QualityPolicyOwnerV1.ApplyFamilyChange(cut,transfer with {Replacements=[transferred,a,b]});
        Assert.Equal(3,next.Heads.Length);Assert.Equal(2,next.Revision);
    }

    [CurrentPermissionPostgresFact]
    public async Task QualityFinal_family_writer_and_guard_share_native_lock_in_both_winning_orders()
    {
        var name=await server.CreateIsolatedDatabaseAsync();
        await using var h=await SeedForDatabase(name);
        await using var other=server.ContextForDatabase(name,new TenantContext{CurrentTenantId=h.Tenant});
        var key=new QualityFamilyKeyV1(new("模拟物理域",Guid.NewGuid(),"1",new string('a',64)),"IQC");
        foreach(var writerFirst in new[]{false,true})
        {
            await using var a=await h.Db.Database.BeginTransactionAsync();
            await using var b=await other.Database.BeginTransactionAsync();
            var first=new QualityCurrentStoreV1(h.Db,ScopeEnvironment,"DEMO");
            var second=new QualityCurrentStoreV1(other,ScopeEnvironment,"DEMO");
            var pid=await other.Database.SqlQueryRaw<int>("SELECT pg_backend_pid() AS \"Value\"").SingleAsync();
            await first.HoldDirectory(key,writerFirst,default);
            await new QualityPolicyStoreV1(h.Db,ScopeEnvironment,"DEMO").Lock(false,default);
            var next=key with {Stage="FQC"};
            Assert.Equal("QAP_LOCK_PLAN_REQUIRED",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>
                first.HoldDirectory(next,true,default))).Message);
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var waiting=second.HoldDirectory(key,!writerFirst,timeout.Token);
            while(!await h.Db.Database.SqlQuery<bool>($"SELECT pg_backend_pid()=ANY(pg_blocking_pids({pid})) AS \"Value\"").SingleAsync(timeout.Token))
                await Task.Delay(20,timeout.Token);
            Assert.False(waiting.IsCompleted);
            await a.CommitAsync();
            await waiting;
            await b.CommitAsync();
        }
        await DeviceEvidence("wp09-02-locks.json",new{writerFirst=true,guardFirst=true,databaseBlockingPidsObserved=true,lateDirectoryRefused=true});
    }

    [CurrentPermissionPostgresFact]
    public async Task QualityFinal_actual_DEV_and_REL_claim_seals_and_coordinate_scope_enlist_in_outer_transaction()
    {
        await using var h=await SeedPolicy();
        var f=await SignedReservationSource(h,async()=>
        {
            await EnableClaims(h);
            await EngineeringAction(h,OperationsOwnerV1.Quality,"query");
        },TimeSpan.FromHours(8));
        var reserved=await ReserveForClaim(h,f,"QAP-CLAIM",6,6,"2.125");
        await ClaimPolicy(h,f,f.Scope.Meter,"AFFECTED_UNIT","10");
        await ClaimPolicy(h,f,f.Scope.AdditionalMeters![0],"DEVIATING_MATERIAL_INPUT","4.5");
        await ClaimPolicy(h,f,f.Scope.AdditionalMeters[1],"DEVIATION_OPERATION_COUNT","2");
        f.Clock.Current=DateTimeOffset.UtcNow;
        var claims=Claims(h,f);
        var claim=await claims.ClaimAsync(ClaimBytes((await claims.PreviewAsync(reserved.Intent,default)).Command),default);
        Assert.Equal("HELD",claim.Receipt.State);
        var owner=Policies(h,f.Files,claims:claims);
        var path=new QualityDeviationPathV1(new(reserved.Intent,reserved.Rel.Reference),claim.Receipt.Seals);
        Task<bool> Check(QualityDeviationPathV1 p,QualityRangeV1 range) => QualityNative(h,async(a,t)=>
        {
            await owner.HoldQualityDeviationAsync(h.Db,a,p,reserved.Rel.Authorization,[range],t);
            return true;
        });
        Assert.True(await Check(path,new("6","12")));
        Assert.Equal("DEV_CLAIM_SCOPE_MISMATCH",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Check(path,new("0","6")))).Message);
        Assert.Equal("DEV_CLAIM_NOT_CONFIRMED",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>
            Check(path with {Seals=path.Seals[..^1]},new("6","12")))).Message);
    }

    [TenantManagementPostgresTheory]
    [InlineData("NONE")]
    [InlineData("EXEMPT")]
    public async Task QualityFinal_skip_requires_ground_and_complete_current_family_and_preserves_committed_use(string mode)
    {
        await using var h=await SeedPolicy();
        var f=await QualityPolicySetup(h,mode);
        var doc=f.Professional.Document.Reference;
        var decision=new QualityGroundDecisionV1("label-original",mode=="NONE"?"NOT_APPLICABLE":"WAIVED",doc,mode=="EXEMPT"?doc:null);
        var terms=await PublishedQualitySource(h,"QUALITY","QAP-GROUND-BASIS-1",f.Source with {Decisions=[decision],Characteristics=null});
        var input=f.Plan with {Name="任务族免检依据",Mode=mode,ProfessionalTerms=terms,Characteristics=null,Decisions=[decision]};
        var ground=await PolicyApproved(f,"GROUND",input);
        var active=await PolicyStep(f.Author,await PolicyApproved(f,"POLICY",input with
            {Ground=ground.Reference,ProfessionalTerms=null,Decisions=null}),"ACTIVATE");
        var binding=f.Plan.Bindings[0];
        var map=Leaf(binding,doc,doc,"A","0","1");
        var members=new[]{new QualityMemberV1("一",new("0","1"),doc)};
        var pop=new QualityPopulationV1(binding,DateTimeOffset.UtcNow,"1",doc,[new("0","1")],"DISCRETE",doc,
            members,doc,false,QualityPolicyOwnerV1.Membership(members));
        var writer=new FinalSources(h,"IQC");
        var source=new EngineeringSourceRefV1(writer.SourceOwner,Guid.NewGuid(),"1",doc.Digest);
        writer.Source=new(new(h.Tenant,ScopeEnvironment,"DEMO",source,doc,pop),map,null!);
        var q=Policies(h,f.Professional.Files,mappedSource:writer,familySource:writer,results:writer);
        async Task<QualityFamilyCutV1> Change(QualityFamilyChangeV1 change)
        {
            writer.Change=change;
            return await QualityNative(h,(a,t)=>q.CommitFamilyControlAsync(h.Db,a,writer.Owner,change,t));
        }
        var registration=RegisterEmpty(map,doc);
        await Change(registration);
        var resolved=await QualityNative(h,(a,t)=>q.ResolveMappedSourceAsync(h.Db,a,source,doc,"A",[new("0","1")],null,true,t));
        Assert.Equal(mode,resolved.Resolution.Mode);Assert.Equal(ground.Reference,resolved.Resolution.Ground);
        var ctx=resolved.Context!;
        var effect=new QualityEffectIdentityV1(writer.Consumer,"跳检意图","QUALITY_SKIP_APPLICATION",map.Source,"A");
        var business=QualityPolicyRules.Digest(effect);
        writer.Result=new(effect,business,map.LocalUnit,ctx.LocalRanges,ctx.CanonicalRanges,[doc]);
        Task<QualityUseFactV1> Skip(QualityEffectIdentityV1 intent) => QualityNative(h,async(a,t)=>
        {
            var guard=await q.PolicyFinalGuardAsync(h.Db,a,source,doc,intent,ctx.LocalRanges,QualityPolicyRules.Digest(ctx),
                active.Reference,resolved.Resolution.Catalog,business,t);
            return await q.RecordUseAsync(h.Db,a,guard,t);
        });
        var use=await Skip(effect);
        var reopen=registration with {RequestKey=Guid.NewGuid(),ExpectedDirectory=ctx.DirectoryRevision,
            Replacements=[Reinspection("专业复检",ctx.CanonicalRanges,doc)]};
        await Change(reopen);
        var denied=await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>QualityNative(h,(a,t)=>
            q.ResolveMappedSourceAsync(h.Db,a,source,doc,"A",ctx.LocalRanges,null,true,t)));
        Assert.Equal("FAMILY_OBLIGATION_OPEN",denied.Message);
        await PolicyStep(f.Author,await f.Author.ReadAsync(ground.Reference.Id,1,null,default),"WITHDRAW");
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Skip(effect with {OwnerIntentKey="新跳检"}));
        var historic=await QualityNative(h,(a,t)=>q.OriginalUseAsync(h.Db,a,effect,t));
        Assert.Equal(QualityPolicyRules.Digest(use),QualityPolicyRules.Digest(historic));
        Assert.Equal(1,await h.Db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM cp6_quality_policy_v1.effect_uses").SingleAsync());
        Assert.Equal(3,await h.Db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM cp6_quality_policy_v1.family_outbox").SingleAsync());
    }

    [TenantManagementPostgresTheory]
    [InlineData("IQC","40","100")]
    [InlineData("FQC","100","100")]
    public async Task QualityFinal_population_original_leaf_or_full_population_exact_effect_and_native_rollback(
        string stage,string min,string max)
    {
        await using var h=await SeedPolicy();
        var f=await QualityPolicySetup(h,stage:stage,minimum:min,maximum:max);
        var writer=new FinalSources(h,stage);
        var policy=Policies(h,f.Professional.Files,mappedSource:writer,familySource:writer,results:writer);
        QualityPolicyViewV1? oldPlan=null,oldPolicy=null;
        if(stage=="IQC")
        {
            var originalBinding=f.Plan.Bindings[0];
            var narrow=originalBinding.Scope with {Minimum="100",Maximum="100"};
            var evidence=f.Source with {AuthorizedScope=narrow};
            var na=await PublishedQualitySource(h,"MASTER","QAP-REQ-TECHNICAL-NA-1",evidence);
            var standard=await PublishedQualitySource(h,"QUALITY","QAP-STANDARD-1",evidence);
            var initial=f.Plan with {ProfessionalTerms=standard,Bindings=[originalBinding with
                {Scope=narrow,TechnicalNa=na,TechnicalNaControl=NaControl(na,1,true)}]};
            oldPlan=await PolicyStep(f.Author,await PolicyApproved(f,"PLAN",initial),"FREEZE");
            oldPolicy=await PolicyStep(f.Author,await PolicyApproved(f,"POLICY",initial with
                {ProfessionalTerms=null,Characteristics=null,Plan=oldPlan.Reference}),"ACTIVATE");
        }
        var plan=await PolicyStep(f.Author,await PolicyApproved(f,"PLAN",f.Plan,oldPlan?.Reference),"FREEZE");
        var input=f.Plan with {ProfessionalTerms=null,Characteristics=null,Plan=plan.Reference};
        var active=await PolicyStep(f.Author,await PolicyApproved(f,"POLICY",input,oldPolicy?.Reference),"ACTIVATE");
        if(oldPolicy!=null)
        {
            Assert.Equal(2,active.Reference.Version);Assert.Equal(2,plan.Reference.Version);
            Assert.Equal("100",(await f.Author.ReadAsync(oldPolicy.Reference.Id,1,oldPolicy.Reference.Revision,default))
                .Original.Input.Bindings.Single().Scope.Minimum);
        }
        var binding=f.Plan.Bindings[0];
        var doc=f.Professional.Document.Reference;
        var members=Enumerable.Range(0,100).Select(i=>new QualityMemberV1($"成员-{i}",new(i.ToString(),(i+1).ToString()),doc)).ToArray();
        var whole=new QualityPopulationV1(binding,DateTimeOffset.UtcNow,"100",doc,[new("0","100")],"DISCRETE",doc,
            members,doc,false,QualityPolicyOwnerV1.Membership(members));
        var source=new EngineeringSourceRefV1(writer.SourceOwner,Guid.NewGuid(),"1",doc.Digest);
        var sourceCut=new QualityPolicySourceCutV1(h.Tenant,ScopeEnvironment,"DEMO",source,doc,whole);
        var map=Leaf(binding,doc,doc,"C","0","40");
        writer.Source=new(sourceCut,map,null!);
        Task<QualityPolicyOwnerV1.Mapped> Resolve(bool register=false) => QualityNative(h,(a,t) =>
            policy.ResolveMappedSourceAsync(h.Db,a,source,doc,map.PartKey,[new("0",map.LocalExtent)],null,register,t));
        Assert.Equal("FAMILY_CURRENT_UNAVAILABLE",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Resolve())).Message);
        writer.Change=RegisterEmpty(map,doc) with {Authority=source};
        Task<QualityFamilyCutV1> Change() => QualityNative(h,(a,t)=>policy.CommitFamilyControlAsync(h.Db,a,writer.Owner,writer.Change,t));
        var directory=await Change();
        Assert.Equal(1,directory.Revision);
        Assert.Equal(QualityPolicyRules.Digest(directory),QualityPolicyRules.Digest(await Change()));
        var c=await Resolve(true);
        async Task Purchase(QualityEffectMappingV1 leaf)
        {
            var request=new PurchaseInspectionPolicyRequestV1("SIMULATED-100","LINE-1","PO1","PO1-R1","ITEM",
                null,"SITE","SUPPLIER",leaf.LocalExtent,new("EA","1"),leaf.Source,leaf.PartKey,whole.OccurredAt,null);
            writer.Purchase=new(h.Tenant,ScopeEnvironment,"DEMO",request,source,doc,doc,leaf.LocalUnit,true,whole.OccurredAt.AddHours(-1),
                whole.OccurredAt.AddHours(1),null!);
            var selected=await policy.ResolvePurchaseAsync(request with {Hint=new("旧提示","忽略","1")},default);
            Assert.Equal("REQUIRED",selected.Mode);Assert.Equal(leaf.LocalExtent,selected.AppliesToQuantity);
            Assert.NotNull(selected.PolicyRef);Assert.NotNull(selected.DecisionFamilyRef);Assert.True(selected.RequiresValuationBeforePhysical);
            var saved=await QualityNative(h,(a,t)=>policy.ReadResolutionOriginalAsync(h.Db,a,selected.PolicyRef.Digest,t));
            Assert.Equal(leaf.PartKey,saved!.Context.Mapping.PartKey);
            Assert.Equal("SOURCE_QUANTITY_MISMATCH",Assert.Single((await policy.ResolvePurchaseAsync(request with {ReceiptQuantity="1"},default)).Missing));
            var unknown=await policy.ResolvePurchaseAsync(request with {PoRevisionId="旧采购修订"},default);
            Assert.Equal("UNKNOWN",unknown.Mode);Assert.Null(unknown.PolicyRef);Assert.Null(unknown.DecisionFamilyRef);
        }
        if (stage=="IQC") await Purchase(map);
        var firstLeaf=writer.Source;
        Assert.Equal(stage=="IQC"?"40":"100",c.Context!.PopulationQuantity);
        Assert.Equal(active.Reference,c.Resolution.Policy);
        Assert.Equal(new QualityRangeV1("0","40"),Assert.Single(c.Context.CanonicalRanges));
        map=Leaf(binding,doc,doc,"D","40","100");
        writer.Source=new(sourceCut,map,null!);
        var d=await Resolve(true);
        var ctx=d.Context!;
        if (stage=="IQC") await Purchase(map);
        Assert.Equal(stage=="IQC"?"60":"100",ctx.PopulationQuantity);
        Assert.Equal(new QualityRangeV1("40","100"),Assert.Single(ctx.CanonicalRanges));
        Assert.Equal(stage=="FQC",c.Context.FamilyId==ctx.FamilyId);
        Assert.Equal(int.Parse(ctx.PopulationQuantity),Assert.Single(d.Resolution.Sampling!).Members.Length);
        var effect=new QualityEffectIdentityV1(writer.Consumer,"原业务意图","TASK_CONTEXT_BIND",map.Source,map.PartKey);
        var business=QualityPolicyRules.Digest(new { effect,quantity="60" });
        var expected=QualityPolicyRules.Digest(ctx);
        Task<QualityUseFactV1> Apply(bool omitResult=false,bool omitF02=false) => QualityNative(h,async(a,t)=>
        {
            var guard=await policy.PolicyFinalGuardAsync(h.Db,a,source,doc,effect,[new("0","60")],expected,active.Reference,
                d.Resolution.Catalog,business,t);
            await h.Db.Database.ExecuteSqlRawAsync("INSERT INTO wp0902_effects DEFAULT VALUES",t);
            if (omitF02) return null!;
            if (omitResult) writer.Result=null;
            return await policy.RecordUseAsync(h.Db,a,guard,t);
        });
        await h.Db.Database.ExecuteSqlRawAsync("CREATE TABLE wp0902_effects(id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY)");
        async Task<int> CountEffects() => await h.Db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM wp0902_effects").SingleAsync();
        async Task<int> CountUses() => await h.Db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM cp6_quality_policy_v1.effect_uses").SingleAsync();
        writer.OwnerEnabled=false;
        Assert.Equal("QAP_SOURCE_UNAVAILABLE",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Apply())).Message);
        writer.OwnerEnabled=true;
        writer.Source=new(sourceCut with {TenantId=Guid.NewGuid()},map,null!);
        Assert.Equal("QAP_SOURCE_UNAVAILABLE",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Apply())).Message);
        writer.Source=new(sourceCut,map,null!);
        var foreign=writer.Source;
        writer.Source=firstLeaf;
        map=firstLeaf!.Mapping;
        var firstCurrent=await Resolve();
        writer.Source=foreign;
        map=foreign.Mapping;
        var firstEffect=effect with {PartKey=firstLeaf.Mapping.PartKey,OwnerIntentKey="模拟批次一"};
        var firstRequest=new QualityFinalRequestV1(new(source,doc,firstEffect.PartKey),firstEffect,[new("0","40")],
            QualityPolicyRules.Digest(firstCurrent.Context),active.Reference,d.Resolution.Catalog,business);
        var secondRequest=new QualityFinalRequestV1(new(source,doc,map.PartKey),effect,[new("0","60")],expected,
            active.Reference,d.Resolution.Catalog,business);
        writer.Batch=[firstLeaf,foreign];
        var secondError=await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>QualityNative(h,async (a,t)=>
        {
            var guards=await policy.PolicyFinalGuardsAsync(h.Db,a,[firstRequest,secondRequest],t);
            await h.Db.Database.ExecuteSqlRawAsync("INSERT INTO wp0902_effects DEFAULT VALUES",t);
            writer.Result=new(firstEffect,business,map.LocalUnit,[new("0","40")],[new("0","40")],[doc]);
            await policy.RecordUseAsync(h.Db,a,guards[0],t);
            await h.Db.Database.ExecuteSqlRawAsync("INSERT INTO wp0902_effects DEFAULT VALUES",t);
            writer.Result=new(effect,business,map.LocalUnit,[new("0","60")],[new("0","60")],[doc]);
            return await policy.RecordUseAsync(h.Db,a,guards[1],t);
        }));
        Assert.Equal("CONSUMER_RESULT_MISMATCH",secondError.Message);
        Assert.Equal(0,await CountEffects());Assert.Equal(0,await CountUses());
        Assert.Equal("CONSUMER_RESULT_REQUIRED",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Apply(omitF02:true))).Message);
        Assert.Equal("CONSUMER_RESULT_REQUIRED",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Apply(omitResult:true))).Message);
        writer.Result=new(effect,business,map.LocalUnit,[new("0","60")],[new("0","60")],[doc]);
        Assert.Equal("CONSUMER_RESULT_MISMATCH",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Apply())).Message);
        Assert.Equal(0,await CountEffects());Assert.Equal(0,await CountUses());
        writer.Result=writer.Result with {CanonicalRanges=[new("40","100")]};
        var use=await Apply();
        Assert.Equal(1,await CountEffects());Assert.Equal(1,await CountUses());
        var original=await QualityNative(h,(a,t)=>policy.OriginalUseAsync(h.Db,a,effect,t));
        Assert.Equal(QualityPolicyRules.Digest(use),QualityPolicyRules.Digest(original));
        writer.EffectWriterEnabled=false;
        Assert.Equal(404,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Apply())).Status);
        Assert.NotNull(await QualityNative(h,(a,t)=>policy.OriginalUseAsync(h.Db,a,effect,t)));
        writer.EffectWriterEnabled=true;
        writer.OwnerEnabled=false;
        Assert.NotNull(await QualityNative(h,(a,t)=>policy.OriginalUseAsync(h.Db,a,effect,t)));
        writer.EvidenceReadable=false;
        writer.ResultReads.Clear();
        Assert.Null(await QualityNative(h,(a,t)=>policy.OriginalUseAsync(h.Db,a,effect,t)));
        Assert.Equal(effect,Assert.Single(writer.ResultReads));
        writer.ResultReads.Clear();
        Assert.Null(await QualityNative(h,(a,t)=>policy.OriginalUseAsync(h.Db,a,effect with {OwnerIntentKey="没有原件"},t)));
        Assert.Equal(effect,Assert.Single(writer.ResultReads));
        Task<QualityFamilyCutV1?> FamilyOriginal(Guid id) => QualityNative(h,(a,t)=>
            policy.OriginalFamilyChangeAsync(h.Db,a,writer.Owner,id,writer.Change!.Key,t));
        writer.EvidenceReads.Clear();
        Assert.Null(await FamilyOriginal(writer.Change!.RequestKey));
        var hiddenReads=writer.EvidenceReads.ToArray();
        Assert.Contains(source,hiddenReads);
        writer.EvidenceReads.Clear();
        Assert.Null(await FamilyOriginal(Guid.NewGuid()));
        Assert.Equal(hiddenReads,writer.EvidenceReads.ToArray());
        writer.EvidenceReadable=true;writer.OwnerEnabled=true;
        Assert.Equal(QualityPolicyRules.Digest(directory),QualityPolicyRules.Digest(await FamilyOriginal(writer.Change!.RequestKey)));
        writer.Change=writer.Change with {RequestKey=Guid.NewGuid(),ExpectedDirectory=ctx.DirectoryRevision,
            Replacements=[Reinspection("复检",[new("0","100")],doc)]};
        await Change();
        Assert.Equal("EXPECTED_MISMATCH",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Apply())).Message);
        Assert.Equal(1,await CountEffects());Assert.Equal(1,await CountUses());
        var historical=await QualityNative(h,(a,t)=>policy.OriginalUseAsync(h.Db,a,effect,t));
        Assert.Equal(QualityPolicyRules.Digest(use),QualityPolicyRules.Digest(historical));
        var corrected=whole with {PopulationQuantity="90",Ranges=[new("0","40"),new("50","100")]};
        writer.Source=new(sourceCut with {Population=corrected},map,null!);
        Assert.Equal("SCOPE_NOT_COVERED",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>
            QualityNative(h,(a,t)=>policy.ResolveMappedSourceAsync(h.Db,a,source,doc,"D",[new("0","10")],null,false,t)))).Message);
        Assert.Equal(new QualityRangeV1("50","100"),Assert.Single(QualityEffectCoordinatesV1.Image(map,[new("10","60")],n=>n,true)));
        Assert.Throws<OrderPriceCorrectionException>(()=>QualityEffectCoordinatesV1.Text(0.000000001m));
        Assert.Equal(1,await CountEffects());Assert.Equal(1,await CountUses());
        await DeviceEvidence($"wp09-02-{stage}.json",new {stage,source=source.Id,
            cPopulation=c.Context.PopulationQuantity,dPopulation=ctx.PopulationQuantity,
            cFamily=c.Context.FamilyId,dFamily=ctx.FamilyId,local=ctx.LocalRanges,canonical=ctx.CanonicalRanges,
            useKey=QualityCurrentStoreV1.UseKey(effect),effects=await CountEffects(),uses=await CountUses(),
            invisibleAndMissingUseReadSameResult=true,invisibleAndMissingFamilyEvidenceCount=hiddenReads.Length});
        if (stage=="IQC")
        {
            writer.Source=foreign;
            var stock=effect with {OwnerIntentKey="库存原移出段",Kind="ORDINARY_STOCK_USE",StockAction="MOVE_OUT"};
            var current=(await Resolve()).Context!;
            Task<QualityUseFactV1> Stock() => QualityNative(h,async(a,t)=>
            {
                var guard=await policy.PolicyFinalGuardAsync(h.Db,a,source,doc,stock,current.LocalRanges,QualityPolicyRules.Digest(current),
                    active.Reference,d.Resolution.Catalog,business,t);
                await h.Db.Database.ExecuteSqlRawAsync("INSERT INTO wp0902_effects DEFAULT VALUES",t);
                return await policy.RecordUseAsync(h.Db,a,guard,t);
            });
            Assert.Equal("OWNER_PROTOCOL_NOT_READY",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Stock())).Message);
            writer.StockR5=true;
            Assert.Equal("QAP_EFFECT_NOT_AUTHORIZED",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Stock())).Message);
            writer.Disposition=doc;
            Assert.Equal("FAMILY_OBLIGATION_OPEN",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Stock())).Message);
            var latest=await QualityNative(h,(a,t)=>policy.ReadCurrentFamilyCutAsync(h.Db,a,new(map.Domain,map.Stage),t));
            var closing=latest.Heads.Where(head=>QualityEffectCoordinatesV1.Intersects(head.Ranges,current.CanonicalRanges)).Select(head=>head with
                {Revision=head.Revision+1,PreviousDigest=QualityPolicyRules.Digest(head),State="DISPOSED",Disposition=doc,
                    Obligations=head.Obligations.Select(o=>o with {State="CLOSED",Disposition=doc}).ToArray()}).ToArray();
            writer.Change=writer.Change with {Kind="DISPOSE",RequestKey=Guid.NewGuid(),ExpectedDirectory=latest.Revision,Replacements=closing};
            await Change();
            current=(await Resolve()).Context!;
            writer.Result=new(stock,business,map.LocalUnit,current.LocalRanges,current.CanonicalRanges,[doc]);
            var applied=await Stock();
            Assert.Contains(doc,applied.StockOriginals!);
            Assert.Equal(2,await CountEffects());Assert.Equal(2,await CountUses());
            await DeviceEvidence("wp09-02-r5.json",new{simulatedConsumer=writer.Consumer,action=stock.StockAction,missingProtocolRejected=true,
                missingDispositionRejected=true,oldOpenRejected=true,guard=applied.GuardDigest,uses=await CountUses()});
        }
    }
}
