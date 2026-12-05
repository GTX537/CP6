using System.Globalization;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [TenantManagementPostgresTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StockReceipt_policy_uses_native_movement_and_rolls_back_equal_quantity_at_wrong_coordinates(bool shifted)
    {
        await using var h = await SeedPolicy();
        var physical = await PhysicalReturnSetup(h,quantity:100m);
        var originalUnit = physical.Case.Dimensions.BaseUomRef;
        var unit = Assert.Single((await Units(h).ListAsync(originalUnit.Id)).Where(u =>
            u.Profile.Code == originalUnit.Id && u.Reference.Version == originalUnit.Version));
        var f = await QualityPolicySetup(h,minimum:"1",maximum:"100",stockUnit:unit);
        var writer = new FinalSources(h,"IQC");
        var stock = new StockReceiptQualityV1(h.Db,FormalRmaAuthority(h,true),ScopeFence(h),new("DEMO"));
        var policy = Policies(h,f.Professional.Files,mappedSource:writer,familySource:writer,results:stock);
        var plan = await PolicyStep(f.Author,await PolicyApproved(f,"PLAN",f.Plan),"FREEZE");
        var active = await PolicyStep(f.Author,await PolicyApproved(f,"POLICY",f.Plan with
            { ProfessionalTerms=null,Characteristics=null,Plan=plan.Reference }),"ACTIVATE");
        var binding = f.Plan.Bindings.Single();
        var doc = f.Professional.Document.Reference;
        var map = Leaf(binding,doc,doc,"D","40","100");
        var source = new EngineeringSourceRefV1(writer.SourceOwner,Guid.NewGuid(),"1",doc.Digest);
        var members = Enumerable.Range(0,100).Select(i => new QualityMemberV1("成员-" + i,
            new(i.ToString(CultureInfo.InvariantCulture),(i + 1).ToString(CultureInfo.InvariantCulture)),doc)).ToArray();
        var population = new QualityPopulationV1(binding,DateTimeOffset.UtcNow,"100",doc,[new("0","100")],"DISCRETE",
            doc,members,doc,false,QualityPolicyOwnerV1.Membership(members));
        writer.Source = new(new(h.Tenant,ScopeEnvironment,"DEMO",source,doc,population),map,null!);
        writer.Batch = [writer.Source];
        writer.Change = RegisterEmpty(map,doc) with { Authority = source };
        await QualityNative(h,(a,t) => policy.CommitFamilyControlAsync(h.Db,a,writer.Owner,writer.Change,t));
        var selected = await QualityNative(h,(a,t) => policy.ResolveMappedSourceAsync(h.Db,a,source,doc,map.PartKey,
            [new("10","60")],null,true,t));
        var range = physical.Case.RootMap.Single();
        var start = shifted ? 0 : 50;
        var scenario = physical.Case with
        {
            RootMap = [range with { RootId=doc.Id,RmaFrom="10",RmaTo="60",RootFrom=start.ToString(CultureInfo.InvariantCulture),
                RootTo=RmaRangeSetV1.Text(start + 50) }],
            QualityPosting = new(new(source,doc,map.PartKey),map.Source,doc.Id,unit.Reference,
                QualityPolicyRules.Digest(selected.Context!),active.Reference,selected.Resolution.Catalog)
        };
        var owner = FormalRma(h,physical.Approval.Keys,
            sources:new RmaSimulatedReturnSourcesV1(Options.Create(physical.Approval.Simulation)),
            inboundSources:new RmaSimulatedInboundSourcesV1(h.Db,Options.Create(new RmaInboundSimulationOptionsV1
                { Enabled=true,CasesJson=FormalJson(new[] { scenario }) })),quality:policy);
        var work = await PreparePhysical(physical with { Owner=owner,Case=scenario },"10","60");
        var app = physical.Approval.Application.ApplicationId;
        var key = Guid.NewGuid();
        var input = PhysicalAction(work);
        var movements = await h.Db.StockTransactions.CountAsync();
        var receipts = await h.Db.InboundReceipts.CountAsync();
        Task<RmaPhysicalWorkViewV1> Post() => owner.CommitPhysicalReturnAsync(app,work.Work.WorkId,key,input);
        var effect = new QualityEffectIdentityV1(StockReceiptQualityV1.ConsumerName,
            work.Preparations.Single().StockPostingPlanRef.Id.ToString("D"),"PHYSICAL_RECEIPT",map.Source,map.PartKey);
        if (shifted)
        {
            Assert.Equal("CONSUMER_RESULT_MISMATCH",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(Post)).Message);
            Assert.Equal(movements,await h.Db.StockTransactions.CountAsync());
            Assert.Equal(receipts,await h.Db.InboundReceipts.CountAsync());
            Assert.Null(await QualityNative(h,(a,t) => policy.OriginalUseAsync(h.Db,a,effect,t)));
            return;
        }
        var posted = await Post();
        var result = Assert.Single(posted.Results);
        Assert.Equal(effect,Assert.Single(result.StockQualityUses!));
        var use = await QualityNative(h,(a,t) => policy.OriginalUseAsync(h.Db,a,effect,t));
        Assert.NotNull(use);
        Assert.Equal(new QualityRangeV1("50","100"),Assert.Single(use.Result.CanonicalRanges));
        Assert.Equal(Assert.Single(result.StockResult.Result!.RelatedMovementIds),Assert.Single(use.Result.OriginalResults).Id);
        Assert.Equal(FormalJson(posted),FormalJson(await Post()));
        Assert.Equal(movements+1,await h.Db.StockTransactions.CountAsync());
    }
}
