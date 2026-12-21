using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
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
    [CurrentPermissionPostgresFact]
    public Task WP1025_disabled_or_replaced_workflow_mapping_blocks_prepare() => ControlFlow("mapping-prepare");
    [CurrentPermissionPostgresFact]
    public Task WP1025_disabled_or_replaced_workflow_mapping_blocks_apply() => ControlFlow("mapping-apply");
    [CurrentPermissionPostgresFact]
    public Task WP1025_mapping_change_at_final_validation_rolls_back_and_resumes() => ControlFlow("lease");
    [CurrentPermissionPostgresFact]
    public Task WP1025_stale_prepared_release_requires_original_closed_attempt_and_exact_head() => ControlFlow("release");
    [CurrentPermissionPostgresFact]
    public Task WP1025_expiry_during_final_write_records_known_rollback() => ControlFlow("expiry");
    [CurrentPermissionPostgresFact]
    public Task WP1025_unknown_admission_keeps_original_prepared_gate() => ControlFlow("unknown");
    [CurrentPermissionPostgresFact]
    public Task WP1025_master_original_scope_action_dependencies_and_current_head() => ControlFlow("master");

    [CurrentPermissionPostgresFact]
    public async Task WP1025_business_abort_only_finishes_the_registered_attempt()
    {
        var tenant = new TenantContext { CurrentTenantId = Guid.NewGuid() };
        await using var db = server.Context(tenant);
        var store = new FeatureStore(db, Guid.NewGuid(), new() { UserId = Guid.NewGuid() }, ["W1"]);
        var change = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var input = Bytes(new { warehouse = "W1", reason = "模拟保留期变更" });
        var ct = CancellationToken.None;
        Assert.Equal(0, await store.Mark(change, operation, 1, "FAILED_NO_EFFECT", input, ct));
        Assert.Null(await store.LastAttempt(change, operation, ct));
        await store.Mark(change, operation, 1, "RUNNING", input, ct);
        await using (var effect = await db.Database.BeginTransactionAsync(ct))
        {
            try
            {
                await store.Mark(change, operation, 1, "CLOSED", input, ct);
                throw Conflict("FEATURE-APPROVAL-MISMATCH");
            }
            catch (OrderPriceCorrectionException e) when (WmsFeatureFlagChangeService.IsAttemptRejection(e))
            {
                await effect.RollbackAsync(ct);
            }
        }
        Assert.Equal(1, await store.Mark(change, operation, 1, "FAILED_NO_EFFECT", input, ct));
        Assert.Equal("FAILED_NO_EFFECT", (await store.LastAttempt(change, operation, ct))!.Status);
        await store.Mark(change, operation, 2, "RUNNING", input, ct);
        Assert.False(WmsFeatureFlagChangeService.IsAttemptRejection(Conflict("FEATURE-OUTCOME-UNKNOWN")));
        Assert.False(WmsFeatureFlagChangeService.IsAttemptRejection(new OrderPriceCorrectionException("WMS_CONTROL_OUTCOME_UNKNOWN", 503)));
        Assert.Equal(0, await store.Mark(change, operation, 1, "FAILED_NO_EFFECT", input, ct));
        Assert.Equal(0, await store.Mark(change, operation, 3, "FAILED_NO_EFFECT", input, ct));
        Assert.Equal(0, await store.Mark(change, operation, 2, "FAILED_NO_EFFECT", Bytes(new { reason = "另一份草稿" }), ct));
        Assert.Equal(0, await store.Mark(Guid.NewGuid(), operation, 2, "FAILED_NO_EFFECT", input, ct));
        Assert.Equal(0, await store.Mark(change, Guid.NewGuid(), 2, "FAILED_NO_EFFECT", input, ct));
        var pending = await store.LastAttempt(change, operation, ct);
        Assert.Equal(2, pending!.Number);
        Assert.Equal("RUNNING", pending.Status);
        await store.Mark(change, operation, 2, "CLOSED", input, ct);
        Assert.Equal(0, await store.Mark(change, operation, 2, "FAILED_NO_EFFECT", input, ct));
        Assert.Equal("CLOSED", (await store.LastAttempt(change, operation, ct))!.Status);
        Assert.Equal(1, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_wms_ctrl_v3.attempts
            WHERE tenant_id={tenant.CurrentTenantId} AND operation_id={operation} AND status='FAILED_NO_EFFECT'
            """).SingleAsync(ct));
    }

    private static WmsFeatureFlagChangeService Features(Harness h, Guid actor)
        => new(h.Db, null!, null!, new(h.Db, new AssetPermissions(h.Db, actor),
            new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider()),
            new(_ => Task.FromResult(actor), _ => Task.CompletedTask), default, ScopeFence(h));

    private static async Task SimulateFeatureInputs(Harness h, FeatureContext basis, string scenario)
    {
        foreach (var (kind, owner) in FeatureSources.RequiredOwners)
        {
            if (kind is "MASTER_ACTION" or "MASTER_CONDITIONS") continue;
            var bytes = Bytes(new FeatureQualification(ScopeEnvironment, h.Tenant, "W1", kind, owner, "1",
                "SIMULATED-WP10-25", kind == "SINGLE_WRITER" ? FeatureGate.Writers : []));
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_wms_ctrl_v3.inputs(tenant_id,environment_id,warehouse,kind,owner,id,revision,status,
                    valid_from,valid_until,payload,digest)
                VALUES ({h.Tenant},{ScopeEnvironment},'W1',{kind},{owner},{Guid.NewGuid()},1,'SATISFIED',
                    clock_timestamp()-interval '1 day',clock_timestamp()+interval '1 day',{bytes},{HashBytes(bytes)})
                """);
        }
        // 两份独立的专业签发输入。只在隔离库明确登记模拟动作，生产没有默认操作码。
        const string master = "WMS-MASTER-01", source = "SIMULATED-WP10-25-MASTER";
        var scope = new MasterScopeReference("warehouse/" + basis.WarehouseRef.Id, null,
            Hash(new { h.Tenant, members = new[] { basis.WarehouseRef.Id } }));
        var binding = new MasterActionBinding(ScopeEnvironment,h.Tenant,"W1",master,"1.1.1",source,
            WmsFeatureFlagChangeService.ApprovalBizType,"SIMULATED-WAREHOUSE-FEATURE",basis.WarehouseRef,scope,[basis.WarehouseRef]);
        var actionId = Guid.NewGuid();
        var actionRef = Reference(actionId.ToString("D"),"1",binding,master);
        var request = new MasterEligibilityRequest("MASTER_CONDITIONS",scope,binding.OperationCode,new("CURRENT"));
        var response = new MasterEligibilityResponse("CONDITIONS_SATISFIED",binding.Dependencies,[],false,true);
        var eligibility = new MasterConditionsOriginal(ScopeEnvironment,h.Tenant,"W1",master,"1.1.1",source,actionRef,request,response);
        var conditionId = Guid.NewGuid();
        async Task Issue(string kind, Guid id, object original)
        {
            var bytes = Bytes(original);
            var validFor = scenario=="expiry" && kind=="MASTER_CONDITIONS" ? 15 : 86400;
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_wms_ctrl_v3.inputs(tenant_id,environment_id,warehouse,kind,owner,id,revision,status,
                    valid_from,valid_until,payload,digest)
                VALUES ({h.Tenant},{ScopeEnvironment},'W1',{kind},{master},{id},1,'SATISFIED',
                    clock_timestamp()-interval '1 day',clock_timestamp()+make_interval(secs=>{validFor}),{bytes},{HashBytes(bytes)})
                ON CONFLICT (tenant_id,environment_id,kind,id) DO UPDATE SET revision=cp6_wms_ctrl_v3.inputs.revision+1,
                    payload=excluded.payload,digest=excluded.digest
                """);
        }
        if (scenario == "master")
        {
            var store = Features(h,h.User);
            async Task Unproven(string missing)
            {
                var active = (await store.FeatureAsync("W1")).ActiveChangeRef!;
                var proof = (await store.ChangeAsync(Guid.Parse(active.Id))).Prerequisites;
                Assert.Equal("UNKNOWN",proof.Coverage);
                Assert.Contains(missing,proof.Missing);
            }
            await Unproven("MASTER_ACTION");
            await Issue("MASTER_CONDITIONS",conditionId,eligibility);
            await Unproven("MASTER_ACTION");
        }
        await Issue("MASTER_ACTION",actionId,binding);
        if (scenario == "master")
        {
            var id = Guid.Parse((await Features(h,h.User).FeatureAsync("W1")).ActiveChangeRef!.Id);
            async Task Bad(object damaged)
            {
                await Issue("MASTER_CONDITIONS",conditionId,damaged);
                var proof = (await Features(h,h.User).ChangeAsync(id)).Prerequisites;
                Assert.Equal("UNKNOWN",proof.Coverage);
                Assert.Contains("MASTER_CONDITIONS",proof.Missing);
            }
            await Bad(eligibility with { Request=request with { OperationCode="configure" } });
            await Bad(eligibility with { Request=request with { Evaluation=new("PLANNED") } });
            await Bad(eligibility with { Request=request with { Scope=scope with { MemberDigest=Hash("other") } } });
            await Bad(eligibility with { Source="SIMULATED-OTHER" });
            await Bad(eligibility with { ActionRef=actionRef with { Owner="WMS-CTRL-01" } });
            await Bad(eligibility with { ActionRef=actionRef with { Version="" } });
            var malformed = JsonSerializer.SerializeToNode(eligibility,Codec)!;
            malformed["actionRef"]!["digest"]=null;
            await Bad(malformed);
            malformed.AsObject().Remove("actionRef");
            await Bad(malformed);
            await Bad(eligibility with { Response=response with { Dependencies=[] } });
            await Bad(eligibility with { Response=response with { Dependencies=[basis.WarehouseRef with { Version="2" }] } });
            await Bad(eligibility with { Response=response with { UnknownCoverage=["SIMULATED-GAP"] } });
            await Bad(eligibility with { Response=response with { AdmissionGrant=true } });
            await Bad(eligibility with { Response=response with { RequiresFinalEffectRecheck=false } });
            await Bad(eligibility with { Response=response with { Kind="INELIGIBLE" } });
            var extra = JsonSerializer.SerializeToNode(eligibility,Codec)!;
            extra["request"]!["effect"]=null;
            await Bad(extra);
        }
        await Issue("MASTER_CONDITIONS",conditionId,eligibility);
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
        var closing = scenario is "drain" or "release" or "mapping-prepare" or "unknown";
        if (closing)
            db.WmsFeatureFlags.Add(new() { WarehouseCd = "W1", ProductionMoveEnabled = true, SerialLpnEnabled = true });
        await db.SaveChangesAsync();
        await TaskPermission(h, reviewer);
        await EngineeringAction(h, "oa-inbox", "query");
        await EngineeringAction(h, "wms-mobile", "device-manage");
        if (closing) await EngineeringAction(h,"wms-mobile","label-print");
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
        if (!closing)
        {
            Assert.Equal("ABSENT/0", basis.EffectiveRevision);
            Assert.Equal(new FeatureValues(false, false, 180), basis.EffectiveValues);
            Assert.Null(basis.EffectiveRef);
            Assert.Equal(basis.ContextRef.Digest, HashBytes(Convert.FromBase64String(basis.BaseContextOriginal.BodyBase64)));
        }
        var create = new ControlCommand<CreateFeature>(Contract, Guid.NewGuid(), basis.TargetKey, null,
            new(basis.WarehouseRef, "W1", basis.ContextRef, basis.EffectiveRevision, new(true, !closing, 365),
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
        await SimulateFeatureInputs(h,basis,scenario);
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
        async Task Mapping(bool enabled) => Assert.Equal(1,await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_scope_authorization_v1.fences SET enabled={enabled}
            WHERE tenant_id={h.Tenant} AND environment_id={ScopeEnvironment} AND logical_domain='WF_AUTH'
            """));
        if (scenario is "mapping-prepare" or "mapping-apply")
        {
            var preparation = Command(new PrepareDrain(approvalRef,requestRef,basis.EffectiveRevision,
                basis.FeaturePolicyRef,view.Prerequisites.ParticipantManifestRef));
            var application = Apply();
            Task<FeatureReceipt> Effect() => closing ? service.PrepareDrainAsync(id,preparation) : service.ApplyFeatureAsync(id,application);
            await Mapping(false);
            Assert.Equal("SCOPE_MAPPING_DISABLED",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(Effect)).Message);
            Assert.Equal(sent,await service.OriginalFeatureAsync(approval.OperationId,sent.Command,sent.TargetKey));
            await Mapping(true);
            Assert.Equal("SCOPE_AUTHORITY_CHANGED",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(Effect)).Message);
            Assert.Equal(basis.EffectiveRevision,(await service.FeatureAsync("W1")).EffectiveRevision);
            Assert.Null((await service.ChangeAsync(id)).Change.DrainRef);
            Assert.False(await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_wms_ctrl_v3.attempts WHERE change_id={id}) AS "Value"
                """).SingleAsync());
            return;
        }
        if (closing)
        {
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
        if (scenario=="unknown")
        {
            fault.Armed=true;
            Assert.Equal("WMS_CONTROL_OUTCOME_UNKNOWN",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                ()=>service.ApplyFeatureAsync(id,apply))).Message);
            Assert.Equal("OUTCOME_UNKNOWN",(await service.OriginalFeatureAsync(apply.OperationId,"apply-feature-change",apply.TargetKey)).Code);
            Assert.Equal("OUTCOME_UNKNOWN",(await service.ApplyFeatureAsync(id,apply)).Code);
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>service.ApplyFeatureAsync(id,Apply()));
            var gate = view.Change.DrainRef!;
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>service.ReleaseDrainAsync(id,
                Command(new ReleaseDrain(view.Change.DrainKey!,gate,basis.BaseContextOriginal,gate))));
            Assert.True(await FeatureGate.Blocks(db,"W1",false,default));
            Assert.Equal("PREPARED",(await service.ChangeAsync(id)).Drain.State);
            return;
        }
        if (scenario == "stale")
        {
            db.WmsFeatureFlags.Add(new() { WarehouseCd = "W1", ProductionMoveEnabled = true, SerialLpnEnabled = true, ScanRetentionDays = 365 });
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
        }
        if (scenario is "head" or "release" or "master")
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE cp6_wms_ctrl_v3.inputs SET revision=revision+1 WHERE tenant_id={h.Tenant}
                AND kind={(scenario=="master" ? "MASTER_ACTION" : "SINGLE_WRITER")}
                """);
        if (scenario is "head" or "stale" or "master" or "release")
        {
            var stale = await service.ApplyFeatureAsync(id, apply);
            Assert.Equal("STALE", stale.Code);
            Assert.Null(stale.NewRevision);
            Assert.Equal(stale, await service.ApplyFeatureAsync(id,apply));
            view = await service.ChangeAsync(id);
            Assert.Equal("STALE", view.Change.Application);
            if (scenario=="release")
            {
                Assert.True(await FeatureGate.Blocks(db,"W1",false,default));
                Assert.NotNull(view.Effective.ActiveChangeRef);
                // 旧入口也须识别未收尾的准备门。用无效版本证明释放后能到达原版本校验，不提交旧业务。
                async Task<string> LegacyAdmission() => (await Assert.ThrowsAsync<WmsFeatureFlagChangeException>(()=>
                    service.SubmitAsync(new() { OperationId=Guid.NewGuid(),WarehouseCd="W1",RowVersion="!" },h.User,null))).Code;
                Assert.Equal("WM-FEATURE-CHANGE-ACTIVE",await LegacyAdmission());
                var gate = view.Change.DrainRef!;
                var close = new ReleaseDrain(view.Change.DrainKey!,gate,view.ClosureOriginal!,gate);
                async Task Denied(ReleaseDrain wrong)
                {
                    await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>service.ReleaseDrainAsync(id,Command(wrong)));
                    Assert.True(await FeatureGate.Blocks(db,"W1",false,default));
                }
                await Denied(close with { OriginalDrainKey=close.OriginalDrainKey with { OperationId=Guid.NewGuid() } });
                await Denied(close with { OriginalDrainKey=close.OriginalDrainKey with { TargetKey=$"feature-changes/{Guid.NewGuid():D}" } });
                await Denied(close with { ExpectedGateHead=gate with { Version="2" } });
                await Denied(close with { DrainBindingRef=gate with { Id=Guid.NewGuid().ToString("D") } });
                await Denied(close with { ClosureOriginal=close.ClosureOriginal with { BodyBase64="AA==" } });
                var release = Command(close);
                fault.Armed=true;
                Assert.Equal("WMS_CONTROL_OUTCOME_UNKNOWN",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                    ()=>service.ReleaseDrainAsync(id,release))).Message);
                var closed = await service.OriginalFeatureAsync(release.OperationId,"release-feature-drain",release.TargetKey);
                Assert.Equal("RELEASED",closed.Code);
                Assert.Equal(closed,await service.ReleaseDrainAsync(id,release));
                Assert.False(await FeatureGate.Blocks(db,"W1",false,default));
                Assert.Equal(stale,await service.ApplyFeatureAsync(id,apply));
                Assert.Null((await service.FeatureAsync("W1")).ActiveChangeRef);
                Assert.Equal("WM-FEATURE-ROWVERSION-INVALID",await LegacyAdmission());
                await ApproveSuccessor(basis,create.Body.TargetValues);
                Assert.Equal(closed,await service.ReleaseDrainAsync(id,release));
                await Denied(close);
            }
            return;
        }
        if (scenario=="expiry")
        {
            var reached = false;
            hook.Before = async command =>
            {
                if (!command.CommandText.Contains("final_feature_guard")) return;
                reached=true;
                await using var wait=command.Connection!.CreateCommand();
                wait.Transaction=command.Transaction;
                wait.CommandText="SELECT pg_sleep(greatest(0,extract(epoch FROM (min(valid_until)-clock_timestamp())))+0.02) FROM cp6_wms_ctrl_v3.inputs WHERE kind='MASTER_CONDITIONS'";
                await wait.ExecuteNonQueryAsync();
            };
            var failed = await service.ApplyFeatureAsync(id,apply);
            hook.Before = null;
            Assert.True(reached);
            Assert.Equal("FAILED_NO_EFFECT",failed.Code);
            Assert.False(failed.Terminal);
            Assert.NotNull(failed.RollbackRef);
            Assert.Equal(failed,await service.OriginalFeatureAsync(apply.OperationId,failed.Command,apply.TargetKey));
            Assert.Empty(await db.WmsFeatureFlags.AsNoTracking().ToArrayAsync());
            Assert.Equal("STALE",(await service.ApplyFeatureAsync(id,apply)).Code);
            Assert.False(await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_wms_ctrl_v3.outbox WHERE change_id={id} AND kind='APPLIED') AS "Value"
                """).SingleAsync());
            return;
        }
        if (scenario=="lease")
        {
            // 写入之后使本事务的租约失效。确认回滚也撤掉这次模拟变动，同键再执行必须重新取证。
            var wrote = false;
            var invalidated = false;
            hook.Before=async statement =>
            {
                if (statement.CommandText.Contains("INSERT INTO") && statement.CommandText.Contains("\"T_WmsFeatureFlag\""))
                    wrote=true;
                if (!wrote || invalidated || !statement.CommandText.Contains("FROM cp6_scope_authorization_v1.fences")) return;
                await using var change=statement.Connection!.CreateCommand();
                change.Transaction=statement.Transaction;
                change.CommandText="UPDATE cp6_scope_authorization_v1.fences SET enabled=false WHERE tenant_id=@tenant AND logical_domain='WF_AUTH'";
                var parameter=change.CreateParameter();
                parameter.ParameterName="tenant";
                parameter.Value=h.Tenant;
                change.Parameters.Add(parameter);
                Assert.Equal(1,await change.ExecuteNonQueryAsync());
                invalidated=true;
            };
            var aborted=await service.ApplyFeatureAsync(id,apply);
            hook.Before=null;
            Assert.True(invalidated);
            Assert.Equal("FAILED_NO_EFFECT",aborted.Code);
            Assert.Equal(aborted,await service.OriginalFeatureAsync(apply.OperationId,aborted.Command,apply.TargetKey));
            Assert.Empty(await db.WmsFeatureFlags.AsNoTracking().ToArrayAsync());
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
            await ApproveSuccessor(view.Effective,basis.EffectiveValues);
            await Mapping(false);
            Assert.Equal(receipt,await service.OriginalFeatureAsync(apply.OperationId,"apply-feature-change",apply.TargetKey));
            Assert.Equal(receipt,await service.ApplyFeatureAsync(id,apply));
        }
        async Task ApproveSuccessor(FeatureContext live,FeatureValues target)
        {
            var reversal = create with { OperationId=Guid.NewGuid(),Body=create.Body with {
                BaseContextRef=live.ContextRef,BaseRevision=live.EffectiveRevision,TargetValues=target,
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
            Assert.Equal(live.EffectiveRef,back.Before);
            Assert.NotEqual(live.EffectiveRef,back.After);
            Assert.Equal(target,(await service.FeatureAsync("W1")).EffectiveValues);
        }
        await db.WmsRoleScopes.Where(x => x.RoleId==72).ExecuteDeleteAsync();
        foreach (var key in new[]{apply.OperationId,Guid.NewGuid()})
            Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                service.OriginalFeatureAsync(key,"apply-feature-change",apply.TargetKey))).Status);
    }
}
