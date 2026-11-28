using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Plm;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Wp0514_device_resolution_in_method_does_not_supply_missing_source_precision()
    {
        await using var h = await Seed();
        var f = await EvaluationSetup(h);
        var drafts = EvaluationDrafts(h);
        var evaluation = Evaluations(h);
        var unit = await MakeUnit(Units(h), BaseUnit("N", "FORCE", 1));
        var criterion = new RequirementCriterionV1("force", "QUANTITATIVE", "试件", "室温", "SIMULATED 测力仪显示分辨率 0.1 N",
            Lower: "11.125", LowerInclusive: true, Upper: "12.875", UpperInclusive: false,
            ProposedUnit: "N", UnitBasis: "原来源条款", Precision: null,
            Evaluation: new("requirement-evaluation/1", unit.Reference, false, false));
        await drafts.CommandAsync(ReviseRequirement(f.Definition, f.Definition.Body with {
            Requirement = f.Definition.Body.Requirement! with { Criteria = [criterion] }
        }));
        var draft = await evaluation.ReadAsync(f.Definition.Reference.Id);
        await evaluation.CommandAsync(EvaluationCommand(draft, "POLICY") with { Policy = EvaluationPolicy() });
        var ready = await evaluation.ReadAsync(f.Definition.Reference.Id);
        Assert.Contains("PRECISION_REQUIRED:force", ready.Missing);
        var failure = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            evaluation.CommandAsync(EvaluationCommand(ready, "SUBMIT") with { Requirement = ready.Requirement.Reference }));
        Assert.Equal("REQUIREMENT_REVIEW_SOURCE_INCOMPLETE", failure.Message);
        var after = await evaluation.ReadAsync(f.Definition.Reference.Id);
        Assert.Equal(ready.Requirement.OriginalJson, after.Requirement.OriginalJson);
        Assert.Equal(criterion, Assert.Single(after.Requirement.Body.Requirement!.Criteria));
        Assert.Null(after.CurrentApproval);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0514_unconfirmed_member_with_borrowed_approval_remains_visible_and_cannot_be_submitted_as_approved()
    {
        await using var h = await Seed();
        var f = await SetSetup(h);
        var drafts = EvaluationDrafts(h);
        var unresolved = await CreateRequirement(drafts, SourceBody("UNRESOLVED"));
        var definition = await CreateRequirement(drafts, DefinitionBody(unresolved.Reference));
        var approved = Assert.Single(f.Set.Body.Members);
        var forged = approved with { Requirement = definition.Reference,
            EvaluationControl = approved.EvaluationControl! with { Id = definition.Reference.Id } };
        var sets = Sets(h);
        var id = Guid.NewGuid();
        await sets.CommandAsync(new RequirementSetCommandV1 {
            OperationId = Guid.NewGuid(), ObjectId = id, Action = "CREATE", Reason = "SIMULATED 夹带其他需求的批准",
            ExpectedAuthorityVersion = (await sets.CreationContextAsync()).AuthorityVersion,
            Body = f.Set.Body with { Members = [forged] }
        });
        var observed = await sets.ReadAsync(id);
        Assert.Equal(forged.Approval, Assert.Single(observed.Body.Members).Approval);
        var actual = Assert.Single(observed.MemberStatus!);
        Assert.Equal("UNRESOLVED", actual.Source.Body.Source!.Kind);
        Assert.Null(actual.Evaluation.Approval);
        Assert.Contains("MEMBER_APPROVAL_CHANGED:" + definition.Reference.Id, observed.Missing!);
        var ready = await SetReady(h, id);
        var reviews = SetReviews(h);
        var failure = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => reviews.SubmitAsync(id, ready.Etag, SetSubmit(ready)));
        Assert.Equal((422, "REQUIREMENT_REVIEW_SOURCE_INCOMPLETE"), (failure.Status, failure.Message));
        Assert.Empty((await reviews.ContextAsync(id)).Submissions);
        Assert.Equal("DRAFT", (await sets.ReadAsync(id)).State);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0514_frozen_members_criteria_and_signatures_recover_original_without_ENG_or_REL_effect()
    {
        await using var h=await Seed();
        var f=await SetApplicationSetup(h);
        var reviews=SetReviews(h);
        var set=f.Set.Source.Set;
        FactAck(await f.Receiver.ReceiveAsync(f.Payload));
        var before=await reviews.SubmissionAsync(set.Reference.Id,f.Set.Submission);
        var basis=Assert.Single(before.Package.Members!);
        Assert.Equal(f.Set.Source.Member.Source.Reference,basis.Source);
        Assert.Equal(f.Set.Source.Member.Definition.Reference,basis.Requirement);
        Assert.Equal("appearance",Assert.Single(basis.Criteria).Id);
        Assert.Equal(set.Body.Members.Single().Approval,before.Package.Body.Members.Single().Approval);
        Assert.NotEmpty(before.Package.ReviewBasis);
        Assert.False(before.Submission.IsApproved);
        Assert.Equal("APPROVED",before.Application.Decision);
        var command=new RequirementSetApplicationCommandV1(Guid.NewGuid(),f.Set.Submission,null,"SIMULATED 原集合批准");
        var original=await reviews.ApplyAsync(set.Reference.Id,before.Application.Etag,command);
        Assert.Equal("REQUIREMENT_SET_APPROVED",original.Receipt.OutcomeCode);
        Assert.Equal(original,(await reviews.ApplicationOperationAsync(command.OperationId,false)).Result);
        var proof=await Sets(h).SourceAsync(set.Reference);
        Assert.Equal("REQUIREMENT_DEFINITION_SET",proof.Purpose);
        Assert.Equal(f.Decision.DecisionId,proof.DecisionId);
        Assert.False(await h.Db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_engineering_baseline_v1.baselines WHERE tenant_id={h.Tenant}) AS "Value"
            """).SingleAsync());
        Assert.Empty(await h.Db.WorkOrders.AsNoTracking().ToArrayAsync());
        Assert.False(await h.Db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_engineering_manufacturing_v1.heads WHERE tenant_id={h.Tenant}) AS "Value"
            """).SingleAsync());
        await Sets(h).CommandAsync(SetRevise(set,set.Body with{Scope="SIMULATED 新范围"}));
        Assert.Equal("DRAFT",(await Sets(h).ReadAsync(set.Reference.Id)).State);
        Assert.Equal(set.OriginalJson,(await Sets(h).ReadAsync(set.Reference.Id,set.Reference.Version)).OriginalJson);
        var history=await reviews.SubmissionAsync(set.Reference.Id,f.Set.Submission);
        Assert.Equal(JsonSerializer.Serialize(before.Package),JsonSerializer.Serialize(history.Package));
        Assert.Equal(original,await reviews.ApplyAsync(set.Reference.Id,before.Application.Etag,command));
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0514_frozen_open_items_reach_real_FLOW_for_return_and_cannot_be_signed_as_approved()
    {
        await using var h=await Seed();
        var f=await SetDecisionSetup(h,reviewOpenItems:true);
        var reviews=SetReviews(h);
        var detail=await reviews.SubmissionAsync(f.Source.Set.Reference.Id,f.Submission);
        Assert.Contains("MEMBER_APPROVAL_CHANGED:"+f.Source.Member.Definition.Reference.Id,detail.Package.OpenItems!);
        Assert.Equal("SIMULATED 核对图册页码",Assert.Single(detail.Package.AdvisoryItems!));
        Assert.Single(detail.Package.Members!);
        Assert.Contains("EVALUATION_UNIT_AND_BOUNDARY_REQUIRED:force",detail.Package.Members![0].Missing);
        Assert.Null(Assert.Single(detail.Package.Body.Members).Approval);
        var reviewer=DecisionActor(h,f.Source.Member.First);
        var denied=await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>SetVote(reviewer));
        Assert.Equal("REQUIREMENT_SET_FROZEN_ITEMS_OPEN",denied.Message);
        Assert.NotNull((await SetVote(reviewer,"reject")).Result.DecisionId);
        var(receiver,bytes,_)=await SetReceiver(h,f);
        FactAck(await receiver.ReceiveAsync(bytes));
        detail=await reviews.SubmissionAsync(f.Source.Set.Reference.Id,f.Submission);
        var returned=await reviews.ApplyAsync(f.Source.Set.Reference.Id,detail.Application.Etag,new(Guid.NewGuid(),f.Submission,null,"SIMULATED 缺项退回"));
        Assert.Equal("REQUIREMENT_SET_REJECTED",returned.Receipt.OutcomeCode);
        Assert.False((await reviews.SubmissionAsync(f.Source.Set.Reference.Id,f.Submission)).Submission.IsApproved);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0514_new_required_scope_after_FLOW_decision_rejects_owner_application_preserving_signed_original()
    {
        await using var h=await Seed();
        var f=await SetApplicationSetup(h);
        FactAck(await f.Receiver.ReceiveAsync(f.Payload));
        var set=f.Set.Source.Set;
        var reviews=SetReviews(h);
        var prior=await reviews.SubmissionAsync(set.Reference.Id,f.Set.Submission);
        await Sets(h).CommandAsync(SetRevise(set,set.Body with{Scope="SIMULATED 客户新增必需要求"}));
        var now=await reviews.SubmissionAsync(set.Reference.Id,f.Set.Submission);
        var cmd=new RequirementSetApplicationCommandV1(Guid.NewGuid(),f.Set.Submission,null,"SIMULATED 应用旧签署");
        Assert.Equal("REQUIREMENT_SET_SIGNED_SCOPE_CHANGED",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            ()=>reviews.ApplyAsync(set.Reference.Id,now.Application.Etag,cmd))).Message);
        Assert.Equal("UNKNOWN",(await reviews.ApplicationOperationAsync(cmd.OperationId,false)).State);
        Assert.Equal(JsonSerializer.Serialize(prior.Package),JsonSerializer.Serialize(now.Package));
        Assert.Null(now.Application.Application);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0514_native_sales_confirmation_qualifies_only_selected_line_fields_and_current_source()
    {
        await using var h=await Seed();
        var f=await EvaluationSetup(h);
        await GrantOrderReads(h);
        var reader=SalesReader(h);
        var orderId=await h.Db.Orders.Select(o=>o.Id).SingleAsync();
        var native=(await OrderSourceFacts.ReadNative(h.Db,orderId,default))!;
        var line=native.Lines[0];
        var salesScope=new OrderSourceScope(orderId,line.Id,"SIMULATED-1","SIMULATED-PLAN");
        var schedule=JsonSerializer.SerializeToUtf8Bytes(new{scheduleId=salesScope.ScheduleId,orderLineId=line.Id,
            quantity=TestQuantity(),requiredDate=TestDate(),promisedDate=(object?)null,supplyTarget=TestTarget()});
        var proof=JsonSerializer.SerializeToUtf8Bytes(new{id="SIMULATED 销售确认",order=SalesOrderRef(salesScope),scheduleSha256=SalesDigest(schedule)});
        await using(var tx=await h.Db.Database.BeginTransactionAsync())
        {
            await new OrderSourceParticipant(h.Db).EnlistConfirm(tx.GetDbTransaction(),h.User,"SIMULATED-CONFIRM",salesScope,
                native.NativeVersion!,line.NativeVersion!,schedule,proof);
            await tx.CommitAsync();
        }
        var sales=await reader.ReadLegacyAsync(orderId);
        var origin=new RequirementOriginV1(new(OrderSourceReader.RequirementSourceOwner,orderId,sales.OriginalRevision!.Value.ToString(),sales.OriginalDigest!),null,
            SalesConfirmation:new(line.Id,salesScope.OrderVersion,salesScope.ScheduleId,SalesDigest(proof)));
        var owner=RequirementOriginals(h,new ContentStore());
        var source=await CreateRequirement(owner,new("SOURCE","SIMULATED 销售确认行",
            new("OWNER_ORIGINAL","销售原件","原订单版","原确认回执",[new("strength",line.ProductCode,"JSON:/Lines/0/ProductCode")],origin)));
        var def=f.Definition.Body.Requirement!;
        var definition=await CreateRequirement(owner,f.Definition.Body with{Requirement=def with{Source=source.Reference,ClauseIds=["strength"],
            Criteria=def.Criteria.Select(c=>c with{SourceClauseIds=["strength"]}).ToArray()}});
        var evaluations=new RequirementEvaluationService(h.Db,EvaluationAuthority(h),ScopeFence(h),new("DEMO"),owner);
        var view=await evaluations.ReadAsync(definition.Reference.Id);
        Assert.Empty(view.Missing);
        await evaluations.CommandAsync(EvaluationCommand(view,"POLICY") with{Policy=EvaluationPolicy()});
        view=await evaluations.ReadAsync(definition.Reference.Id);
        await evaluations.CommandAsync(EvaluationCommand(view,"SUBMIT") with{Requirement=definition.Reference});
        var submitted=await evaluations.ReadAsync(definition.Reference.Id);
        Assert.Equal(source.Reference,Assert.Single(submitted.Packet!.Body.Inputs.RelatedOriginals).Reference);
        var confirmedSource=source.Body.Source!;
        foreach(var mismatch in new[]{
            confirmedSource with{Clauses=[new("strength",native.Number,"JSON:/Number")]},
            confirmedSource with{Origin=origin with{SalesConfirmation=origin.SalesConfirmation! with{LineId=Guid.NewGuid()}}},
            confirmedSource with{Origin=origin with{SalesConfirmation=origin.SalesConfirmation! with{ConfirmationSha256=new string('e',64)}}}})
        {
            var separate=await CreateRequirement(owner,source.Body with{Source=mismatch});
            var target=await CreateRequirement(owner,definition.Body with{Requirement=definition.Body.Requirement! with{Source=separate.Reference}});
            Assert.Contains("ORIGIN_CONFIRMATION_REQUIRED",(await evaluations.ReadAsync(target.Reference.Id)).Missing);
        }
        await h.Db.Orders.Where(o=>o.Id==orderId).ExecuteUpdateAsync(x=>x.SetProperty(o=>o.CancelledAt,DateTime.UtcNow));
        Assert.Contains("ORIGIN_CONFIRMATION_REQUIRED",(await evaluations.ReadAsync(definition.Reference.Id)).Missing);
        Assert.Equal(source.OriginalJson,(await owner.ReadAsync(source.Reference.Id,source.Reference.Version)).OriginalJson);
    }

    [CurrentPermissionPostgresFact]
    public Task Wp0514_submission_waits_for_source_writer_and_rechecks_at_final_gate()=>SourceRace(false);

    [CurrentPermissionPostgresFact]
    public Task Wp0514_approval_waits_for_source_writer_and_preserves_frozen_package()=>SourceRace(true);

    private async Task SourceRace(bool application)
    {
        var hook=new StartWriteHook();
        await using var h=await Seed(hook);
        var decided=application?await SetApplicationSetup(h):null;
        if(decided!=null)FactAck(await decided.Receiver.ReceiveAsync(decided.Payload));
        var f=decided?.Set.Source??await SetSetup(h);
        var id=f.Set.Reference.Id;
        var ready=decided==null?await SetReady(h,id):null;
        var detail=decided==null?null:await SetReviews(h).SubmissionAsync(id,decided.Set.Submission);
        await using var other=server.Context(new TenantContext{CurrentTenantId=h.Tenant});
        await other.Database.OpenConnectionAsync();
        var pid=((NpgsqlConnection)other.Database.GetDbConnection()).ProcessID;
        var reviews=SetReviews(h with{Db=other});
        var op=Guid.NewGuid();
        var staged=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        hook.Before=async command=>{
            if(!command.CommandText.Contains("INSERT INTO cp6_main_owner_v1.operations",StringComparison.Ordinal))return;
            staged.TrySetResult();
            await release.Task.WaitAsync(TimeSpan.FromSeconds(30));
        };
        var writing=Requirements(h).CommandAsync(ReviseRequirement(f.Member.Source,f.Member.Source.Body with{Name="SIMULATED 新来源约束"}));
        await staged.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Task attempt=application?reviews.ApplyAsync(id,detail!.Application.Etag,new(op,decided!.Set.Submission,null,"SIMULATED 确认")):
            reviews.SubmitAsync(id,ready!.Etag,SetSubmit(ready) with{OperationId=op});
        var waiting=false;
        try
        {
            await using var observer=server.Context(new TenantContext{CurrentTenantId=h.Tenant});
            for(var i=0;i<200 && !waiting;i++)
            {
                waiting=await observer.Database.SqlQuery<bool>($"SELECT EXISTS(SELECT FROM pg_locks WHERE pid={pid} AND NOT granted) AS \"Value\"").SingleAsync();
                if(!waiting)await Task.Delay(25);
            }
        }
        finally{release.TrySetResult();}
        await writing;
        hook.Before=null;
        var error=await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>attempt);
        Assert.True(waiting);
        Assert.Contains(error.Message,new[]{"REQUIREMENT_REVIEW_SOURCE_INCOMPLETE","REQUIREMENT_APPROVAL_INPUT_CHANGED","REQUIREMENT_SET_SOURCE_INCOMPLETE","REQUIREMENT_APPROVAL_SOURCE_UNAVAILABLE"});
        if(application)
        {
            Assert.Equal("UNKNOWN",(await reviews.ApplicationOperationAsync(op,false)).State);
            var after=await reviews.SubmissionAsync(id,decided!.Set.Submission);
            Assert.Null(after.Application.Application);
            Assert.Equal(JsonSerializer.Serialize(detail!.Package),JsonSerializer.Serialize(after.Package));
        }
        else Assert.Equal("UNKNOWN",(await reviews.OperationAsync(op,false)).State);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0514_professional_outcome_binds_exact_scope_sources_and_current_ECM_or_limited_DEV()
    {
        await using var h=await Seed();
        var f=await ConflictSetup(h,"A");
        var original=f.Set;
        var proposal=ConflictDecision(original,"ECM");
        var conflict=proposal.Conflicts.Single();
        var reference=new RequirementProfessionalRefV1("SIMULATED.ECM","变更/原键","修订-A",new string('c',64));
        var observation=original.ConflictStatus!.Single();
        var expected=new RequirementConflictCaseV1(ScopeEnvironment,h.Tenant,original.Reference.Id,original.Body.Scope,conflict.Id,
            "ECM",conflict.Left,conflict.Right,observation.LeftSource,observation.RightSource);
        var provider=new SimulatedConflictOutcome(new(reference,expected,"IMPLEMENTED_PRESERVING_REQUIREMENTS",null));
        var owner=new RequirementSetService(h.Db,SetAuthority(h),Evaluations(h),ScopeFence(h),provider);
        var cmd=SetRevise(original,proposal with{Conflicts=[conflict with{Decision=conflict.Decision! with{Outcome=reference}}]});
        Assert.Equal("REQUIREMENT_CONFLICT_AUTHORITY_UNAVAILABLE",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            ()=>Sets(h).CommandAsync(cmd))).Message);
        provider.Outcome=provider.Outcome with{Case=expected with{Scope="SIMULATED 另一范围"}};
        Assert.Equal("REQUIREMENT_CONFLICT_OUTCOME_MISMATCH",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>owner.CommandAsync(cmd))).Message);
        Assert.Equal("UNKNOWN",(await owner.OperationAsync(cmd.OperationId,false)).State);
        provider.Outcome=provider.Outcome with{Case=expected};
        var receipt=await owner.CommandAsync(cmd);
        var resolved=await owner.ReadAsync(original.Reference.Id);
        Assert.Equal("RESOLVED",Assert.Single(resolved.ConflictStatus!).State);
        Assert.Equal(original.Body.Members,resolved.Body.Members);
        Assert.Equal(receipt,(await owner.OperationAsync(cmd.OperationId,false)).Result);
        provider.Outcome=provider.Outcome with{Disposition="REVOKED"};
        Assert.Contains("CONFLICT_SOURCE_DECISION_REQUIRED",(await owner.ReadAsync(original.Reference.Id)).Missing);
        Assert.Equal(original.OriginalJson,(await owner.ReadAsync(original.Reference.Id,"1")).OriginalJson);
        Assert.Equal("REQUIREMENT_CONFLICT_DEVIATION_NOT_ALLOWED",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            ()=>owner.CommandAsync(SetRevise(resolved,ConflictDecision(resolved,"DEV"))))).Message);
    }

    private sealed class SimulatedConflictOutcome(RequirementConflictOutcomeV1 outcome):IRequirementConflictAuthorityV1
    {
        internal RequirementConflictOutcomeV1 Outcome=outcome;
        public Task<RequirementConflictOutcomeV1?> ReadAsync(CP6Context transaction,Guid actor,RequirementProfessionalRefV1 reference,CancellationToken ct)
        {
            Assert.NotNull(transaction.Database.CurrentTransaction);
            Assert.NotEqual(Guid.Empty,actor);
            return Task.FromResult(Outcome.Case.TenantId==transaction.CurrentTenantId && reference==Outcome.Reference?Outcome:null);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0514_forward_migration_preserves_REQ_bytes_original_operation_and_current_authorization()
    {
        var database=await server.CreateIsolatedDatabaseAsync("20261127190000_EngineeringIntakeV1");
        await using var h=await SeedForDatabase(database);
        var existing=(await SetSetup(h)).Set;
        var setOperation=await h.Db.Database.SqlQuery<Guid>($"""
            SELECT operation_id AS "Value" FROM cp6_requirement_set_v1.versions WHERE tenant_id={h.Tenant} AND object_id={existing.Reference.Id}
            """).SingleAsync();
        var setReceipt=(await Sets(h).OperationAsync(setOperation,false)).Result;
        var owner=Requirements(h);
        var command=await NewRequirement(owner,SourceBody());
        var receipt=await owner.CommandAsync(command);
        var original=await owner.ReadAsync(receipt.ObjectId);
        var grants=await h.Db.Sys_RoleActions.Where(x=>x.RoleId==72).OrderBy(x=>x.MenuId).ThenBy(x=>x.ActionCode)
            .Select(x=>new{x.MenuId,x.ActionCode}).ToArrayAsync();
        await h.Db.GetService<IMigrator>().MigrateAsync();
        Assert.Empty(await h.Db.Database.GetPendingMigrationsAsync());
        Assert.Empty(await h.Db.Database.SqlQueryRaw<Guid>("SELECT operation_id AS \"Value\" FROM cp6_requirement_impact_v1.dispatches").ToArrayAsync());
        Assert.Equal(original.OriginalJson,(await owner.ReadAsync(receipt.ObjectId)).OriginalJson);
        Assert.Equal(receipt,(await owner.OperationAsync(command.OperationId,false)).Result);
        Assert.Equal(existing.OriginalJson,(await Sets(h).ReadAsync(existing.Reference.Id)).OriginalJson);
        Assert.Equal(setReceipt,(await Sets(h).OperationAsync(setOperation,false)).Result);
        Assert.Equal(grants,await h.Db.Sys_RoleActions.Where(x=>x.RoleId==72).OrderBy(x=>x.MenuId).ThenBy(x=>x.ActionCode)
            .Select(x=>new{x.MenuId,x.ActionCode}).ToArrayAsync());
        var menu=await h.Db.Sys_Menus.SingleAsync(x=>x.MenuKey=="plm-requirement-set");
        await h.Db.Sys_RoleActions.Where(x=>x.RoleId==72 && x.MenuId==menu.MenuId && x.ActionCode=="query").ExecuteDeleteAsync();
        Assert.Equal(403,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>Sets(h).OperationAsync(setOperation,false))).Status);
    }
}
