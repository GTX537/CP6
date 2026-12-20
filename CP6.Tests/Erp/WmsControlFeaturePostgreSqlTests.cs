using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Oa;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;
using CP6.Entity.DomainModels.Wms;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.WmsControl;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public Task WP1025_create_exact_OA_lost_commit_version_chain() => ControlFlow("apply");
    [CurrentPermissionPostgresFact]
    public Task WP1025_precise_drain_blocks_new_keeps_unknown_then_closes() => ControlFlow("drain");
    [CurrentPermissionPostgresFact]
    public Task WP1025_stale_same_value_never_credits_other_change() => ControlFlow("stale");
    [CurrentPermissionPostgresFact]
    public Task WP1025_prerequisite_change_and_terminal_rejection() => ControlFlow("head");

    private static WmsFeatureFlagChangeService Features(Harness h, Guid actor)
        => new(h.Db, null!, null!, new(h.Db, new AssetPermissions(h.Db, actor),
            new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider()),
            new(_ => Task.FromResult(actor), _ => Task.CompletedTask), default, ScopeFence(h));

    private static async Task SimulateFeatureInputs(Harness h)
    {
        foreach (var (kind, owner) in FeatureSources.RequiredOwners)
        {
            var bytes = Bytes(new FeatureQualification(ScopeEnvironment, h.Tenant, "W1", kind, owner, "1",
                "SIMULATED-WP10-25", kind == "SINGLE_WRITER" ? FeatureGate.Writers : []));
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_wms_ctrl_v3.inputs(tenant_id,environment_id,warehouse,kind,owner,id,revision,status,
                    valid_from,valid_until,payload,digest)
                VALUES ({h.Tenant},{ScopeEnvironment},'W1',{kind},{owner},{Guid.NewGuid()},1,'SATISFIED',
                    clock_timestamp()-interval '1 day',clock_timestamp()+interval '1 day',{bytes},{HashBytes(bytes)})
                """);
        }
    }

    private async Task ControlFlow(string scenario)
    {
        var fault = new CommitFault();
        var hook = new CommandHook();
        await using var h = await Seed(fault, hook);
        var db = h.Db;
        var (binding, flows, initial) = await PrepareBinding(h);
        var reviewer = Guid.NewGuid();
        db.Sys_Roles.Add(new() { RoleId = 73, RoleName = "模拟仓库审批" });
        db.Sys_Users.Add(new() { Id = reviewer, TenantId = h.Tenant, UserName = "SIMULATED-WMS-REVIEWER", RoleId = 73, Enable = true });
        db.Warehouses.Add(new() { WarehouseCd = "W1", WarehouseName = "隔离模拟仓库" });
        // 与已登记移动作业共用同一菜单标识，不能让通用测试夹具分配临时编号。
        if (!await db.Sys_Menus.AnyAsync(x => x.MenuKey == "wms-mobile"))
            db.Sys_Menus.Add(new() { MenuId=461,MenuKey="wms-mobile",MenuName="模拟移动作业" });
        db.WmsRoleScopes.Add(new() { RoleId = 72, WarehouseCd = "W1", AreaCd = "*" });
        if (scenario == "drain")
            db.WmsFeatureFlags.Add(new() { WarehouseCd = "W1", ProductionMoveEnabled = true, SerialLpnEnabled = true });
        await db.SaveChangesAsync();
        await TaskPermission(h, reviewer);
        await EngineeringAction(h, "oa-inbox", "query");
        await EngineeringAction(h, "wms-mobile", "device-manage");
        var head = await flows.ReadHeadAsync("binding-flow");
        var draft = await flows.CreateNextDraftAsync("binding-flow", NextDraftCommand(head.Version, initial, "ctrl-next"));
        var edit = await flows.SaveAsync("binding-flow", AuthoringCommand("ctrl-flow", draft.ResourceVersion, "隔离模拟功能审批", StartSchema));
        var published = await flows.PublishAsync("binding-flow", PublicationCommand(await Preview(flows, "binding-flow", edit), "ctrl-publish"));
        var time = BindingTime();
        var submitter = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_approval_binding_v2.registrations(tenant_id,environment_id,biz_type,subject_kind,owner,revision,snapshot_schema,
                snapshot_fields,enabled,service_principal,audience,fixed_route,evidence_mode)
            VALUES ({h.Tenant},{ScopeEnvironment},{WmsFeatureFlagChangeService.ApprovalBizType},{FeatureApproval.Kind},
                {FeatureApproval.BusinessOwner},{Guid.NewGuid()},{FeatureApproval.Schema},'[]',true,{submitter},'CP6.Services',{FeatureApproval.Route},'DEMO')
            """);
        var registration = await binding.SaveAsync(null, null, BindingBytes(BindingInput(published.Result!.Publication!.VersionId, time) with
            { BizType = WmsFeatureFlagChangeService.ApprovalBizType, SubjectKind = FeatureApproval.Kind, DetailRoute = "/wms/production" }));
        Assert.Equal(FeatureApproval.BusinessOwner, registration.Result.Owner);
        var service = Features(h, h.User);
        var basis = await service.FeatureAsync("W1");
        if (scenario != "drain")
        {
            Assert.Equal("ABSENT/0", basis.EffectiveRevision);
            Assert.Equal(new FeatureValues(false, false, 180), basis.EffectiveValues);
            Assert.Null(basis.EffectiveRef);
            Assert.Equal(basis.ContextRef.Digest, HashBytes(Convert.FromBase64String(basis.BaseContextOriginal.BodyBase64)));
        }
        var create = new ControlCommand<CreateFeature>(Contract, Guid.NewGuid(), basis.TargetKey, null,
            new(basis.WarehouseRef, "W1", basis.ContextRef, basis.EffectiveRevision, new(true, scenario != "drain", 365),
                "模拟审批", "SIMULATED-25", "https://example.invalid/proof", [], basis.FeaturePolicyRef, "DRAIN"));
        var illegal = create with { OperationId = Guid.NewGuid(), Body = create.Body with { TargetValues = new(false,true,180) } };
        Assert.Equal("FEATURE-DEPENDENCY", (await service.CreateFeatureAsync(illegal)).Code);
        fault.Armed = true;
        Assert.Equal("WMS_CONTROL_OUTCOME_UNKNOWN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => service.CreateFeatureAsync(create))).Message);
        var first = await service.OriginalFeatureAsync(create.OperationId, "create-feature-change", create.TargetKey);
        var id = first.ChangeId;
        Assert.Equal(first, await service.CreateFeatureAsync(create));
        Assert.Equal(409, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            service.CreateFeatureAsync(create with { Body = create.Body with { Reason = "异体" } }))).Status);
        var view = await service.ChangeAsync(id);
        Assert.Equal("UNKNOWN", view.Prerequisites.Coverage);
        Assert.Equal("NOT_REQUESTED", view.Change.Decision);
        var unsupported = new ControlCommand<SubmitFeature>(Contract,Guid.NewGuid(),$"feature-changes/{id:D}",view.Change.Revision,
            new(view.Change.Request.SnapshotRef, view.Prerequisites.SnapshotRef,basis.EffectiveRevision,basis.FeaturePolicyRef));
        var rejected = await service.SubmitFeatureAsync(id,unsupported);
        Assert.Equal("FEATURE-EVIDENCE-UNPROVEN",rejected.Code);
        Assert.Equal(basis.EffectiveRevision,(await service.FeatureAsync("W1")).EffectiveRevision);
        await SimulateFeatureInputs(h);
        Assert.Equal(rejected,await service.SubmitFeatureAsync(id,unsupported));
        view = await service.ChangeAsync(id);
        Assert.Equal("COMPLETE", view.Prerequisites.Coverage);
        ControlCommand<T> Command<T>(T body) => new(Contract, Guid.NewGuid(), $"feature-changes/{id:D}", view.Change.Revision, body);
        var approval = Command(new SubmitFeature(view.Change.Request.SnapshotRef, view.Prerequisites.SnapshotRef,
            basis.EffectiveRevision, basis.FeaturePolicyRef));
        var sent = await service.SubmitFeatureAsync(id, approval);
        var payload = await db.Database.SqlQuery<byte[]>($"""
            SELECT payload AS "Value" FROM cp6_wms_ctrl_v3.outbox WHERE tenant_id={h.Tenant} AND submission_id={sent.SubmissionId}
            """).SingleAsync();
        var original = ApprovalSubmissionWireV2.Parse(payload).Value;
        var tool = ToolApproval(h);
        var fence = ScopeFence(h);
        ApprovalBusinessEvidenceV2 Evidence(Guid actor) => new(tool, feature: new(db, fence, new AssetPermissions(db, actor)));
        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            await fence.Root(default);
            var denial = await Assert.ThrowsAsync<ScopeAuthorizationExceptionV1>(() =>
                Evidence(h.User).Decision(original,h.User,true,default));
            Assert.Equal("FEATURE-SELF-APPROVAL",denial.Message);
            await tx.RollbackAsync();
        }
        var intake = new ApprovalIntakeOwnerV2(db, fence, new IntakeAuthority(new(ScopeEnvironment,h.Tenant,submitter,
            "SIMULATED-WMS","CP6.Services","1",true,"DEMO")), tool, flows, Evidence(h.User)) { ReceiveClock = () => time.AddSeconds(1) };
        var accepted = await intake.SubmitAsync(payload);
        Assert.Equal(sent.SubmissionId, accepted.Ack.SubmissionId);
        Assert.Equal("RUNNING", (await Starter(h).RunAsync(h.Tenant)).State);
        var decisions = new ApprovalTaskDecisionOwnerV2(db, fence, TaskAuthority(DecisionActor(h,reviewer)),tool,Evidence(reviewer));
        var task = await db.Wf_FlowTasks.AsNoTracking().SingleAsync(x => x.AssigneeId == reviewer && x.Status == 0);
        var detail = await decisions.ContextAsync(task.Id);
        var decision = await decisions.DecideAsync(task.Id, new(Guid.NewGuid(),"approve","隔离模拟独立办理",
            detail.TaskRowVersion, detail.InstanceRowVersion), null, "\"" + detail.TaskRowVersion + "\"");
        Assert.NotNull(decision.Result.DecisionId);
        view = await service.ChangeAsync(id);
        Assert.Equal("APPROVED", view.Decision!.State);
        Assert.Equal(reviewer, view.Decision.Handler);
        Assert.Equal(original.SubmissionId, view.Decision.SubmissionId);
        Assert.Equal(basis.EffectiveRevision, view.Effective.EffectiveRevision);
        var approvalRef = view.Decision.Reference;
        var requestRef = view.Change.Request.SnapshotRef;
        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            await fence.Root(default);
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                FeatureApproval.Exact(db,fence,view.Change with { RequestedInstance=Guid.NewGuid() },default));
            await tx.RollbackAsync();
        }
        if (scenario == "drain")
        {
            await EngineeringAction(h,"wms-mobile","label-print");
            db.ClientDevices.Add(new() { DeviceId=LabelDevice(h),Platform="Windows",Status=ClientDeviceStatus.Active,WarehouseCd="W1" });
            db.LabelTemplates.Add(new() { TemplateName=LabelTemplateName(h),Format="ZPL",TemplateBody="模拟打印原件",IsEnabled=true });
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            var labels = new LabelJobService(db, new(db,new AssetPermissions(db,h.User),
                new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider()),
                new(_ => Task.FromResult(h.User),_ => Task.CompletedTask));
            var createJob = LabelCreateInput(h,Guid.NewGuid());
            var job = await labels.CreateJobAsync(createJob,null);
            var claim = new LabelJobCommand { OperationId=Guid.NewGuid(),DeviceId=LabelDevice(h),RowVersion=job.RowVersion };
            var printing = await labels.ClaimAsync(job.JobNo,claim,null);
            var prepare = Command(new PrepareDrain(approvalRef, requestRef, basis.EffectiveRevision,
                basis.FeaturePolicyRef, view.Prerequisites.ParticipantManifestRef));
            fault.Armed = true;
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => service.PrepareDrainAsync(id,prepare));
            var gate = await service.OriginalFeatureAsync(prepare.OperationId, "prepare-feature-drain", prepare.TargetKey);
            Assert.Equal("PREPARED", gate.Code);
            view = await service.ChangeAsync(id);
            Assert.Equal("UNKNOWN", Assert.Single(view.Drain.OpenIntents!).Status);
            Assert.True(view.Effective.EffectiveValues.SerialLpnEnabled);
            var denied = await service.ApplyFeatureAsync(id, Apply());
            Assert.Equal("FEATURE-DRAIN-REQUIRED", denied.Code);
            Assert.True((await db.LabelJobs.AsNoTracking().SingleAsync()).Status == LabelJobStatus.Printing);
            await Assert.ThrowsAsync<Npgsql.PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE public."T_LabelJob" SET "AttemptCount"=2 WHERE "TenantId"={h.Tenant}
                """));
            Assert.Equal(job.JobNo,(await labels.CreateJobAsync(createJob,null)).JobNo);
            await Assert.ThrowsAsync<MobileTaskConflictException>(() => labels.CreateJobAsync(LabelCreateInput(h,Guid.NewGuid()),null));
            await labels.CompleteAsync(job.JobNo,new LabelJobCommand { OperationId=Guid.NewGuid(),DeviceId=LabelDevice(h),
                RowVersion=printing.RowVersion },true,null);
            view = await service.ChangeAsync(id);
            Assert.Empty(view.Drain.OpenIntents!);
        }
        ControlCommand<ApplyFeature> Apply() => Command(new ApplyFeature(requestRef, approvalRef, view.Change.Prerequisite!.SnapshotRef,
            basis.EffectiveRevision, view.Change.Prerequisite.Heads, view.Change.DrainRef));
        var apply = Apply();
        if (scenario == "stale")
        {
            db.WmsFeatureFlags.Add(new() { WarehouseCd = "W1", ProductionMoveEnabled = true, SerialLpnEnabled = true, ScanRetentionDays = 365 });
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
        }
        if (scenario == "head")
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE cp6_wms_ctrl_v3.inputs SET revision=2 WHERE tenant_id={h.Tenant} AND kind='SINGLE_WRITER'
                """);
        if (scenario is "head" or "stale")
        {
            var stale = await service.ApplyFeatureAsync(id, apply);
            Assert.Equal("STALE", stale.Code);
            Assert.Null(stale.NewRevision);
            Assert.Equal(stale, await service.ApplyFeatureAsync(id,apply));
            Assert.Equal("STALE", (await service.ChangeAsync(id)).Change.Application);
            return;
        }
        if (scenario == "apply")
        {
            var fail = true;
            hook.Before = statement =>
            {
                if (fail && statement.CommandText.Contains("SELECT") && statement.CommandText.Contains("final_feature_guard"))
                { fail = false; throw new Npgsql.PostgresException("模拟确定回滚","ERROR","ERROR","23514"); }
                return Task.CompletedTask;
            };
            var rollback = await service.ApplyFeatureAsync(id, apply);
            Assert.Equal("FAILED_NO_EFFECT", rollback.Code);
            Assert.Empty(await db.WmsFeatureFlags.AsNoTracking().ToArrayAsync());
            Assert.False(fail);
            hook.Before = statement =>
            {
                if (statement.CommandText.Contains("final_feature_guard")) fault.Armed = true;
                return Task.CompletedTask;
            };
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => service.ApplyFeatureAsync(id, apply));
            hook.Before = null;
        }
        else Assert.Equal("APPLIED", (await service.ApplyFeatureAsync(id, apply)).Code);
        var receipt = await service.OriginalFeatureAsync(apply.OperationId,"apply-feature-change",apply.TargetKey);
        Assert.Equal("APPLIED", receipt.Code);
        Assert.Equal(scenario=="drain" ? "DRAINED" : "NOT_REQUIRED", receipt.DrainOutcome);
        Assert.NotNull(receipt.Successor);
        Assert.Equal(receipt, await service.ApplyFeatureAsync(id,apply));
        view = await service.ChangeAsync(id);
        Assert.Equal(receipt.NewRevision, view.Effective.EffectiveRevision);
        Assert.Equal(create.Body.TargetValues, view.Effective.EffectiveValues);
        Assert.Equal("APPLIED", view.Change.Application);
        Assert.Equal(scenario=="drain" ? "SUCCESSOR_CONTROL_BOUND" : "NOT_REQUIRED", view.Drain.State);
        Assert.Equal(1, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_wms_ctrl_v3.outbox WHERE tenant_id={h.Tenant} AND kind='APPLIED'
            """).SingleAsync());
        if (scenario=="apply")
        {
            var live = view.Effective;
            var reversal = create with { OperationId=Guid.NewGuid(),Body=create.Body with {
                BaseContextRef=live.ContextRef,BaseRevision=live.EffectiveRevision,TargetValues=basis.EffectiveValues,
                Reason="按历史版本新申请回滚",ChangeTicket="SIMULATED-ROLLBACK" } };
            var draft2 = await service.CreateFeatureAsync(reversal);
            var nextId = draft2.ChangeId;
            Assert.NotEqual(id,nextId);
            var next = await service.ChangeAsync(nextId);
            ControlCommand<T> Reversal<T>(T body) => new(Contract,Guid.NewGuid(),$"feature-changes/{nextId:D}",next.Change.Revision,body);
            var nextSnapshot = next.Change.Request.SnapshotRef;
            var request2 = await service.SubmitFeatureAsync(nextId,Reversal(new SubmitFeature(nextSnapshot,
                next.Prerequisites.SnapshotRef,live.EffectiveRevision,live.FeaturePolicyRef)));
            Assert.NotEqual(sent.SubmissionId,request2.SubmissionId);
            var payload2 = await db.Database.SqlQuery<byte[]>($"""
                SELECT payload AS "Value" FROM cp6_wms_ctrl_v3.outbox WHERE tenant_id={h.Tenant} AND submission_id={request2.SubmissionId}
                """).SingleAsync();
            await intake.SubmitAsync(payload2);
            Assert.Equal("RUNNING",(await Starter(h).RunAsync(h.Tenant)).State);
            var task2 = await db.Wf_FlowTasks.AsNoTracking().SingleAsync(x=>x.AssigneeId==reviewer && x.Status==0);
            var detail2 = await decisions.ContextAsync(task2.Id);
            var decided2 = await decisions.DecideAsync(task2.Id,new(Guid.NewGuid(),"approve","独立复核回滚",
                detail2.TaskRowVersion,detail2.InstanceRowVersion),null,"\"" + detail2.TaskRowVersion + "\"");
            Assert.NotEqual(decision.Result.DecisionId,decided2.Result.DecisionId);
            next = await service.ChangeAsync(nextId);
            var approved2 = next.Decision!.Reference;
            var p2 = next.Change.Prerequisite!;
            await service.PrepareDrainAsync(nextId,Reversal(new PrepareDrain(approved2,nextSnapshot,live.EffectiveRevision,
                live.FeaturePolicyRef,p2.ParticipantManifestRef)));
            next = await service.ChangeAsync(nextId);
            var back = await service.ApplyFeatureAsync(nextId,Reversal(new ApplyFeature(nextSnapshot,approved2,
                p2.SnapshotRef,live.EffectiveRevision,p2.Heads,next.Change.DrainRef)));
            Assert.Equal("APPLIED",back.Code);
            Assert.Equal("DRAINED",back.DrainOutcome);
            Assert.Equal(receipt.After,back.Before);
            Assert.NotEqual(receipt.After,back.After);
            Assert.Equal(basis.EffectiveValues,(await service.FeatureAsync("W1")).EffectiveValues);
            Assert.Equal(receipt,await service.OriginalFeatureAsync(apply.OperationId,"apply-feature-change",apply.TargetKey));
        }
        await db.WmsRoleScopes.Where(x => x.RoleId==72).ExecuteDeleteAsync();
        foreach (var key in new[]{apply.OperationId,Guid.NewGuid()})
            Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                service.OriginalFeatureAsync(key,"apply-feature-change",apply.TargetKey))).Status);
    }
}
