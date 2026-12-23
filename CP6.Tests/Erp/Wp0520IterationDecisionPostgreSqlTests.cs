using CP6.Core.Services.Erp;
using CP6.Core.Services.Oa;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Wp0520_fb01_011_submitter_manager_cannot_approve_while_an_independent_cosigner_has_a_pending_task()
    {
        await using var h = await Seed();
        var cosigner = Guid.NewGuid();
        h.Db.Sys_Users.Add(new() { Id = cosigner, UserName = "fb01-011-c", RoleId = 72, ManagerId = h.User });
        await h.Db.SaveChangesAsync();
        var f = await IterationDecisionSetup(h, additionalProjectMember: cosigner,
            beforeCheck: async () => {
                await h.Db.Sys_Users.Where(u => u.Id == cosigner).ExecuteUpdateAsync(u => u.SetProperty(p => p.RoleId, 76));
                await TaskPermission(h, cosigner);
                // 技术检查会记录角色 72 的权限版本，先配齐委派权限，送审后再创建实际委派。
                await GrantManagement(h);
            }, selectReviewers: iteration => [iteration.Reviewer, cosigner]);
        var reviewer = f.Source.Iteration.Reviewer;
        var iterationId = f.Source.Context.IterationId;
        var owner = IterationReviews(h, f.Source.Files);
        var detail = await owner.SubmissionAsync(iterationId, f.Submission);
        var submission = ApprovalSubmissionWireV2.Parse(System.Text.Encoding.UTF8.GetBytes(detail.OriginalSubmission)).Value;
        Assert.Equal(h.User, submission.StarterId);
        Assert.Contains(h.User, submission.SeparationSubjectIds);
        Assert.Equal(new[] { reviewer, cosigner }.Order(), detail.Package.Reviewers.Order());
        Assert.Equal(h.User, await h.Db.Sys_Users.Where(u => u.Id == cosigner).Select(u => u.ManagerId).SingleAsync());

        // B 将自己的待办委派给提出人 A；C 在同一实例中保留自己的独立会签任务。
        await CreateTaskGrant(h, reviewer, h.User, "binding-flow");
        ApprovalTaskDecisionOwnerV2 DecisionsFor(Guid actorId)
        {
            var actor = DecisionActor(h, actorId);
            var tools = ToolApproval(actor);
            return new(h.Db, ScopeFence(h), TaskAuthority(actor), tools, new(tools, null, null, IterationReviews(actor, f.Source.Files)));
        }
        var b = await h.Db.Wf_FlowTasks.AsNoTracking().SingleAsync(t => t.AssigneeId == reviewer && t.Status == 0);
        var c = await h.Db.Wf_FlowTasks.AsNoTracking().SingleAsync(t => t.InstanceId == b.InstanceId && t.AssigneeId == cosigner && t.Status == 0);
        Assert.NotEqual(b.Id, c.Id);
        var bOwner = DecisionsFor(reviewer);
        var cOwner = DecisionsFor(cosigner);
        var bBefore = await bOwner.ContextAsync(b.Id);
        var cBefore = await cOwner.ContextAsync(c.Id);
        var attempt = new ApprovalTaskDecisionInputV2(Guid.NewGuid(), "approve", "提出人兼主管尝试批准自己的送审包",
            bBefore.TaskRowVersion, bBefore.InstanceRowVersion);
        var denied = await Assert.ThrowsAsync<ScopeAuthorizationExceptionV1>(() =>
            DecisionsFor(h.User).DecideAsync(b.Id, attempt, reviewer, "\"" + bBefore.TaskRowVersion + "\""));
        Assert.Equal((403, "SOD_VIOLATION"), (denied.Status, denied.Message));
        Assert.Equal(bBefore, await bOwner.ContextAsync(b.Id));
        Assert.Equal(cBefore, await cOwner.ContextAsync(c.Id));
        Assert.False(await h.Db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM cp6_approval_decision_v2.votes WHERE tenant_id={h.Tenant} AND instance_id={b.InstanceId}").AnyAsync());
        Assert.False(await h.Db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM cp6_approval_decision_v2.decisions WHERE tenant_id={h.Tenant} AND submission_id={f.Submission}").AnyAsync());
        var beforeSign = await owner.ContextAsync(iterationId);
        Assert.Equal("IN_REVIEW", beforeSign.Iteration.Body.Iteration!.Stage);
        WeeklyObservation.Run("97.beforeSign", () =>
        {
            foreach (var frozen in detail.Package.Candidates)
            {
                var live = beforeSign.Candidates.FirstOrDefault(x => x.Reference.Id == frozen.Reference.Id);
                WeeklyObservation.Record("97.beforeSign", new { submitted = frozen.Reference.Version,
                    current = live?.Reference.Version, same = live?.Reference == frozen.Reference,
                    isCurrent = live?.IsCurrent, drift = live?.SourceDrift, findings = live?.Findings.Length,
                    technical = live?.Original.Definition.TechnicalSource.State,
                    manifest = live?.Original.Definition.TechnicalSource.Manifest != null });
            }
        });
        Assert.Null((await owner.ApplicationAsync(iterationId, f.Submission)).Receipt);

        var signed = await cOwner.DecideAsync(c.Id, new(Guid.NewGuid(), "approve", "C 独立签署",
            cBefore.TaskRowVersion, cBefore.InstanceRowVersion), null, "\"" + cBefore.TaskRowVersion + "\"");
        Assert.Equal(c.Id, signed.Result.Task.TaskId);
        Assert.Equal(1, signed.Result.Task.TaskStatus);
        Assert.Null(signed.Result.DecisionId);
        Assert.Equal(0, (await bOwner.ContextAsync(b.Id)).TaskStatus);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0520_submitter_cannot_approve_through_an_independent_cosigners_task_grant()
    {
        await using var h=await Seed();
        var f=await IterationDecisionSetup(h);
        var o=IterationReviews(h,f.Source.Files);
        // 即使专业评审人正式委托提出人签署，独立性仍按实际签署人检查。
        var reviewer=f.Source.Iteration.Reviewer;
        Assert.Equal(1,await h.Db.Sys_Users.Where(u=>u.Id==reviewer)
            .ExecuteUpdateAsync(update=>update.SetProperty(u=>u.ManagerId,h.User)));
        await CreateTaskGrant(h,reviewer,h.User,"binding-flow");
        var reviewerActor=DecisionActor(h,reviewer);
        var reviewerDecisions=new ApprovalTaskDecisionOwnerV2(h.Db,ScopeFence(h),TaskAuthority(reviewerActor),ToolApproval(reviewerActor),
            new(ToolApproval(reviewerActor),null,null,IterationReviews(reviewerActor,f.Source.Files)));
        var task=await h.Db.Wf_FlowTasks.AsNoTracking().SingleAsync(x=>x.AssigneeId==reviewer && x.Status==0);
        var taskContext=await reviewerDecisions.ContextAsync(task.Id);
        var authorDecisions=new ApprovalTaskDecisionOwnerV2(h.Db,ScopeFence(h),TaskAuthority(h),ToolApproval(h),new(ToolApproval(h),null,null,o));
        var selfVote=new ApprovalTaskDecisionInputV2(Guid.NewGuid(),"approve","提出人尝试代签",taskContext.TaskRowVersion,taskContext.InstanceRowVersion);
        var selfError=await Assert.ThrowsAsync<ScopeAuthorizationExceptionV1>(()=>
            authorDecisions.DecideAsync(task.Id,selfVote,reviewer,"\""+taskContext.TaskRowVersion+"\""));
        Assert.Equal((403,"SOD_VIOLATION"),(selfError.Status,selfError.Message));
        Assert.False(await h.Db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM cp6_approval_decision_v2.votes WHERE tenant_id={h.Tenant} AND instance_id={task.InstanceId}").AnyAsync());
        Assert.Equal("IN_REVIEW",(await o.ContextAsync(f.Source.Context.IterationId)).Iteration.Body.Iteration!.Stage);
        Assert.Null((await o.ApplicationAsync(f.Source.Context.IterationId,f.Submission)).Receipt);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0520_named_cosigner_and_missing_professional_role_never_approve_the_authors_round()
    {
        await using var h=await Seed();
        var f=await IterationReviewSetup(h,1);
        var owner=IterationReviews(h,f.Files);
        var id=f.Context.IterationId;
        var submit=IterationSubmit(f);
        var self=submit with { Reviewers=[h.User,f.Iteration.Reviewer] };
        var denied=await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>owner.SubmitAsync(id,f.Context.Etag,self));
        Assert.Equal("ITERATION_REVIEW_SEPARATION_REQUIRED",denied.Message);
        // 角色存在且启用，但没有本轮任一评审人担任。
        h.Db.Sys_Roles.Add(new(){RoleId=497,RoleName="本轮未配员的专业角色"});
        await h.Db.SaveChangesAsync();
        var at=DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        var incompletePolicy = new IterationReviewPolicyCommandV1(Guid.NewGuid(),"ENABLED",[new("SPECIAL","独立专业核验",497,1)],
            "",true,at.AddHours(-1),at.AddHours(1),"缺少退回或拒绝映射");
        denied=await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>owner.PolicyAsync(id,f.Context.Etag,incompletePolicy));
        Assert.Equal((400,"ITERATION_REVIEW_POLICY_INVALID"),(denied.Status,denied.Message));
        await owner.PolicyAsync(id,f.Context.Etag,new(Guid.NewGuid(),"ENABLED",[new("SPECIAL","独立专业核验",497,1)],
            "RETURN",true,at.AddHours(-1),at.AddHours(1),"明确要求独立角色"));
        var context=await owner.ContextAsync(id);
        var missing=IterationSubmit(f with { Context=context });
        denied=await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>owner.SubmitAsync(id,context.Etag,missing));
        Assert.Equal("ITERATION_REVIEW_REVIEWERS_INCOMPLETE",denied.Message);
        Assert.Empty((await owner.ContextAsync(id)).Submissions);
        Assert.Equal("IN_DESIGN",(await owner.ContextAsync(id)).Iteration.Body.Iteration!.Stage);
        foreach(var operation in new[]{self.OperationId,missing.OperationId})
            Assert.Equal("UNKNOWN",(await owner.OperationAsync(operation,false)).State);
        Assert.False(await h.Db.Database.SqlQuery<Guid>($"""
            SELECT id AS "Value" FROM cp6_iteration_review_application_v1.applications WHERE tenant_id={h.Tenant}
            """).AnyAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0520_gap_wire_bytes_retry_and_revocation_preserve_one_decision_across_both_winners()
    {
        foreach (var withdrawalWins in new[] { false, true })
        {
            var hook = new StartWriteHook();
            await using var h = await Seed(hook);
            var f = await IterationDecisionSetup(h);
            var id = f.Source.Context.IterationId;
            var owner = IterationReviews(h, f.Source.Files);
            var original = await owner.SubmissionAsync(id, f.Submission);
            await IterationVote(h, f);
            var (receiver, payload, service) = await IterationReceiver(h, f);
            var gap = FactPayload(payload, body => { body["eventId"] = Guid.NewGuid(); body["sequence"] = "2"; });
            var waiting = await receiver.ReceiveAsync(gap);
            Assert.Equal(202, waiting.Status);
            Assert.Equal("GAP", Assert.IsType<ApprovalFactAckV2>(waiting.Body).ReceiveState);
            var initial = await owner.ApplicationAsync(id, f.Submission);
            Assert.Equal("NOT_RECEIVED", initial.State);
            Assert.Null(initial.Receipt);
            var incomplete = FactPayload(payload, body => { body["eventId"] = Guid.NewGuid(); body["engineering"] = null; });
            Assert.Equal(409, (await receiver.ReceiveAsync(incomplete)).Status);
            var replacedCandidateSet=FactPayload(payload,body=>{
                body["eventId"]=Guid.NewGuid();
                body["engineering"]!["candidateId"]=Guid.NewGuid().ToString("D");
            });
            Assert.Equal(409,(await receiver.ReceiveAsync(replacedCandidateSet)).Status);
            Assert.Null((await owner.ApplicationAsync(id,f.Submission)).DecisionId);

            var withdrawal = new ApprovalUserWithdrawV2(Guid.NewGuid(), "撤回本轮并核对原请求");
            var command = new IterationApplicationCommandV1(Guid.NewGuid(), f.Submission, null, "按原件处理当前或迟到决定");
            IterationReviewDetailV1? successor = null;
            if (withdrawalWins)
            {
                Assert.Equal("WITHDRAWN", (await owner.WithdrawAsync(id,f.Submission,"\"" + initial.ControlRowVersion + "\"",withdrawal)).State);
                var lost=await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>owner.ApplyAsync(id,initial.Etag,command));
                Assert.Equal(412,lost.Status);
                Assert.Equal("UNKNOWN",(await owner.ApplicationOperationAsync(command.OperationId,false)).State);
                Assert.Equal(command.OperationId,await h.Db.Database.SqlQuery<Guid>($"""
                    SELECT operation_id AS "Value" FROM cp6_main_owner_v1.operations
                    WHERE tenant_id={h.Tenant} AND owner='Main.Plm.IterationApplication.cas-conflicts.v1'
                        AND actor_id={h.User} AND object_ids=ARRAY[{id}]
                    """).SingleAsync());
                var context = await owner.ContextAsync(id);
                var submitted = await owner.SubmitAsync(id, context.Etag, IterationSubmit(f.Source with { Context = context }));
                successor = await owner.SubmissionAsync(id, submitted.Submission!.SubmissionId);
            }
            var beforeDelivery = await owner.ContextAsync(id);
            var aborted = 0;
            hook.Before = async cmd =>
            {
                if (!cmd.CommandText.Contains("INSERT INTO cp6_iteration_review_fact_v1.inbox") || aborted >= 2) return;
                aborted++;
                using var fail = cmd.Connection!.CreateCommand();
                fail.Transaction = cmd.Transaction;
                fail.CommandText = "DO $$ BEGIN RAISE serialization_failure; END $$";
                await fail.ExecuteNonQueryAsync();
            };
            var failure = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => receiver.ReceiveAsync(payload));
            Assert.Equal((503, "TECHNICAL_RETRY", 2), (failure.Status, failure.Message, aborted));
            hook.Before = null;
            Assert.Equal("NOT_RECEIVED", (await owner.ApplicationAsync(id, f.Submission)).State);
            var ack = FactAck(await receiver.ReceiveAsync(payload));
            Assert.Equal(withdrawalWins ? "STALE_RECEIPT" : "RECORDED", ack.ReceiveState);
            Assert.Equal(ack with { ReceiveState = "DUPLICATE" }, FactAck(await receiver.ReceiveAsync(payload)));
            byte[] changedWire = [..payload, (byte)' '];
            var conflictAck = await receiver.ReceiveAsync(changedWire);
            Assert.Equal(409, conflictAck.Status);
            Assert.Equal(ApprovalCanonicalV2.Hash(ApprovalCanonicalV2.Bytes(conflictAck.Body)),
                ApprovalCanonicalV2.Hash(ApprovalCanonicalV2.Bytes((await receiver.ReceiveAsync(changedWire)).Body)));
            Assert.Equal(changedWire, await h.Db.Database.SqlQuery<byte[]>($"""
                SELECT raw AS "Value" FROM cp6_iteration_review_fact_v1.conflicts
                WHERE tenant_id={h.Tenant} AND event_id={ack.EventId} AND code='EVENT_ID_PAYLOAD_CONFLICT'
                """).SingleAsync());
            Assert.Equal(ack, FactAck(await receiver.ReceivedAsync(ack.EventId)));
            var gapAck=Assert.IsType<ApprovalFactAckV2>(waiting.Body);
            Assert.Equal(gapAck,Assert.IsType<ApprovalFactAckV2>((await receiver.ReceivedAsync(gapAck.EventId)).Body));
            var current = await owner.ApplicationAsync(id, f.Submission);
            Assert.Null(current.Receipt);
            var saved = await CheckIterationSerialization(hook, IterationReviewApplicationStoreV1.Journal, command.OperationId,
                () => owner.ApplyAsync(id,current.Etag,command), async () => (await owner.ApplicationOperationAsync(command.OperationId,false)).State);
            Assert.Equal(withdrawalWins ? "STALE" : "APPLIED", saved.Receipt.Application);
            if (successor != null)
            {
                Assert.Equal(beforeDelivery.Iteration.OriginalJson, (await owner.ContextAsync(id)).Iteration.OriginalJson);
                Assert.Equal(successor.OriginalSnapshot, (await owner.SubmissionAsync(id,successor.Submission.SubmissionId)).OriginalSnapshot);
            }
            else
            {
                var conflict = await owner.WithdrawAsync(id,f.Submission,"\"" + initial.ControlRowVersion + "\"",withdrawal);
                Assert.Equal(("CONFLICT",saved.Receipt), (conflict.State,conflict.AppliedReceipt));
            }
            Assert.Equal("COMMITTED", (await owner.WithdrawalOperationAsync(withdrawal.CommandId,false)).State);
            Assert.Equal(original.OriginalSubmission,(await owner.SubmissionAsync(id,f.Submission)).OriginalSubmission);
            var stored = await h.Db.Database.SqlQuery<byte[]>($"""
                SELECT payload AS "Value" FROM cp6_iteration_review_application_v1.outbox WHERE tenant_id={h.Tenant}
                """).SingleAsync();
            Assert.Equal(ReceiptBytes(saved.Receipt), stored);
            var alias = FactPayload(payload,body => body["eventId"] = Guid.NewGuid());
            var repeated = FactAck(await receiver.ReceiveAsync(alias));
            Assert.Equal(("DUPLICATE",ack.ReceiptStreamId), (repeated.ReceiveState,repeated.ReceiptStreamId));
            Assert.Equal(saved.Receipt, (await owner.ApplicationAsync(id,f.Submission)).Receipt);
            var projection = new ApprovalReceiptIngestionV2(h.Db,ScopeFence(h),f.Service);
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_approval_receipt_v2.registrations(environment_id,tenant_id,principal_id,owner,revision,enabled,can_receive,can_query,evidence_mode)
                VALUES({ScopeEnvironment},{h.Tenant},{f.Source.Principal},{ApprovalBusinessProfileV2.IterationOwner},{Guid.NewGuid()},true,true,true,'DEMO');
                INSERT INTO cp6_approval_receipt_v2.subject_grants(environment_id,tenant_id,principal_id,submission_id,owner,revision,enabled,can_receive,can_query)
                VALUES({ScopeEnvironment},{h.Tenant},{f.Source.Principal},{f.Submission},{ApprovalBusinessProfileV2.IterationOwner},{Guid.NewGuid()},true,true,true)
                """);
            // 首次接收已经提交，发送方丢失确认，重投相同 Outbox 原文。
            _ = await projection.ReceiveAsync(stored);
            Assert.Equal(200,(await projection.ReceiveAsync(stored)).Status);
            Assert.Equal(saved.Receipt,(await projection.CurrentAsync(saved.Receipt.ReceiptStreamId)).Receipt);
            var businessVersion = await owner.ContextAsync(id);
            Assert.Equal(withdrawalWins ? beforeDelivery.Iteration.Reference : (await owner.ApplicationAsync(id,f.Submission)).Application!.AppliedIteration,
                businessVersion.Iteration.Reference);
            await ReceiptCounts(h,1,1);
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE cp6_iteration_review_fact_v1.subject_grants SET can_query=false,revision={Guid.NewGuid()}
                WHERE tenant_id={h.Tenant} AND principal_id={service.Identity.Principal} AND submission_id={f.Submission}
                """);
            Assert.Equal(404,(await Assert.ThrowsAsync<ScopeAuthorizationExceptionV1>(() => receiver.ReceivedAsync(ack.EventId))).Status);
            Assert.Equal(404,(await Assert.ThrowsAsync<ScopeAuthorizationExceptionV1>(() => receiver.ApplicationAsync(saved.Receipt.ReceiptStreamId))).Status);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0520_ac024_site_action_field_actor_and_tenant_gate_issue_decision_and_conflict_receipts()
    {
        await using var h = await Seed();
        var f = await IterationDecisionSetup(h);
        var id = f.Source.Context.IterationId;
        var owner = IterationReviews(h,f.Source.Files);
        var create = new IterationReviewIssueCommandV1(Guid.NewGuid(),f.Submission,Guid.NewGuid(),"CREATE",null,
            "核对站点范围",new("PROCESS",null,null),h.User,new(2026,12,1),null,"按原角色检查");
        await owner.IssueAsync(id,(await owner.IssuesAsync(id)).Etag,create);
        await IterationVote(h,f,"reject");
        var (receiver,payload,_) = await IterationReceiver(h,f);
        FactAck(await receiver.ReceiveAsync(payload));
        var application = await owner.ApplicationAsync(id,f.Submission);
        var signed = ApprovalDecisionWireV2.Parse(payload).Value;
        Assert.Equal((signed.Reason,signed.DecisionEvidenceSetRef),(application.DecisionReason,application.DecisionEvidence));
        var command = new IterationApplicationCommandV1(Guid.NewGuid(),f.Submission,null,"依冻结映射应用决定");
        var withdraw = new ApprovalUserWithdrawV2(Guid.NewGuid(),"确认竞争的原回执");
        var version = "\"" + application.ControlRowVersion + "\"";
        Func<Guid,Task>[] writes = [
            objectId=>owner.IssueAsync(objectId,application.Etag,create with {OperationId=Guid.NewGuid()}),
            objectId=>owner.ApplyAsync(objectId,application.Etag,command),
            objectId=>owner.WithdrawAsync(objectId,f.Submission,version,withdraw)];
        async Task Denied(Func<Task> operation)
        {
            var denied=await Assert.ThrowsAsync<OrderPriceCorrectionException>(operation);
            Assert.Equal(403,denied.Status);
        }

        var site=await h.Db.Sys_Menus.SingleAsync(x=>x.MenuKey=="space-site");
        await h.Db.Sys_RoleActions.Where(x=>x.RoleId==72 && x.MenuId==site.MenuId && x.ActionCode=="query").ExecuteDeleteAsync();
        foreach(var write in writes) await Denied(()=>write(id));
        await Denied(()=>owner.IssueOperationAsync(create.OperationId,false));
        await EngineeringAction(h,"space-site","query");
        var menu=await h.Db.Sys_Menus.SingleAsync(x=>x.MenuKey=="plm-engineering-iteration");
        foreach(var action in new[]{"review-issue","review-apply","review-withdraw"})
            await h.Db.Sys_RoleActions.Where(x=>x.MenuId==menu.MenuId && x.ActionCode==action).ExecuteDeleteAsync();
        foreach(var write in writes) await Denied(()=>write(id));
        Assert.Equal("UNKNOWN",(await owner.ApplicationOperationAsync(command.OperationId,false)).State);
        foreach(var action in new[]{"review-issue","review-apply","review-withdraw"})
            await EngineeringAction(h,"plm-engineering-iteration",action);

        var saved=await owner.ApplyAsync(id,application.Etag,command);
        var conflict=await owner.WithdrawAsync(id,f.Submission,version,withdraw);
        Assert.Equal(saved.Receipt,conflict.AppliedReceipt);
        var otherActor=IterationReviews(DecisionActor(h,f.Source.Iteration.Reviewer),f.Source.Files);
        await Denied(()=>otherActor.ApplicationOperationAsync(command.OperationId,false));
        await Denied(()=>otherActor.WithdrawalOperationAsync(withdraw.CommandId,false));
        await Denied(()=>otherActor.IssueOperationAsync(create.OperationId,false));
        await using var other=await Seed();
        await RegisterScope(other);
        await GrantIteration(other);
        var foreign=IterationReviews(other,f.Source.Files);
        foreach(var key in new[]{id,Guid.NewGuid()})
            await Denied(()=>foreign.ApplicationAsync(key,f.Submission));
        Assert.Equal("UNKNOWN",(await foreign.ApplicationOperationAsync(command.OperationId,false)).State);
        Assert.Equal("UNKNOWN",(await foreign.WithdrawalOperationAsync(withdraw.CommandId,false)).State);
        Assert.Equal("UNKNOWN",(await foreign.IssueOperationAsync(create.OperationId,false)).State);

        async Task ReceiptsDenied()
        {
            await Denied(()=>owner.ApplicationOperationAsync(command.OperationId,false));
            await Denied(()=>owner.WithdrawalOperationAsync(withdraw.CommandId,false));
            await Denied(()=>owner.IssueOperationAsync(create.OperationId,false));
        }
        h.Db.Sys_RoleFieldPerms.Add(new(){RoleId=72,ResourceKey="plm-engineering-iteration",FieldName="Inputs",Access=3});
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        await ReceiptsDenied();
        await h.Db.Sys_RoleFieldPerms.Where(x=>x.RoleId==72 && x.ResourceKey=="plm-engineering-iteration" && x.FieldName=="Inputs").ExecuteDeleteAsync();
        await h.Db.Sys_RoleActions.Where(x=>x.RoleId==72 && x.MenuId==site.MenuId && x.ActionCode=="query").ExecuteDeleteAsync();
        await ReceiptsDenied();
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0520_issue_occurrence_delegation_revocation_independent_verification_and_original_receipts()
    {
        var hook = new StartWriteHook();
        await using var h = await Seed(hook);
        var f = await IterationDecisionSetup(h);
        var id = f.Source.Context.IterationId;
        var owner = IterationReviews(h,f.Source.Files);
        var reviewerId = f.Source.Iteration.Reviewer;
        var reviewer = IterationReviews(DecisionActor(h,reviewerId),f.Source.Files);
        var delegateActor = await IterationDelegateActor(h,f);
        var delegated = IterationReviews(delegateActor,f.Source.Files);
        await EngineeringAction(h,"plm-engineering-iteration","review-delegate");
        var candidate = (await owner.SubmissionAsync(id,f.Submission)).Package.Candidates.Single();
        var attachment = candidate.Original.Definition.TechnicalSource.Input.Components.Single(x=>x.Kind=="DOCUMENT").SourceRef!;
        var issue = new IterationReviewIssueCommandV1(Guid.NewGuid(),f.Submission,Guid.NewGuid(),"CREATE",null,"核对准确方案内容",
            new("CANDIDATE",candidate.Reference,"/definition/title"),h.User,new(2026,12,1),null,"需要独立复核");
        var opened = await owner.IssueAsync(id,(await owner.IssuesAsync(id)).Etag,issue);
        var response = issue with { OperationId=Guid.NewGuid(), Action="RESPOND",ExpectedRevision=1,Target=null,
            ResponsibleId=null,DueDate=null,Evidence=[attachment],Text="已提供受控证据" };
        await owner.IssueAsync(id,(await owner.IssuesAsync(id)).Etag,response);
        var verify = response with { OperationId=Guid.NewGuid(),Action="VERIFY",ExpectedRevision=2,Evidence=null,Reason="独立核对准确发生位置" };
        var observed = await delegated.IssuesAsync(id);
        Assert.Equal("RESPONDED",observed.Issues.Single().State);
        var ownContext = await owner.IssuesAsync(id);
        Assert.Equal(403,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>owner.IssueAsync(id,ownContext.Etag,verify,behalf:reviewerId))).Status);
        var input = IterationGrantInput(f.Submission,delegateActor.User) with { Actions=["review-issue-verify"] };
        var grant = (await reviewer.GrantBusinessAsync(id,input)).Grant;
        var revoke = input with { OperationId=Guid.NewGuid(),GrantId=grant.GrantId,ExpectedVersion=grant.Version,Enabled=false };
        await reviewer.GrantBusinessAsync(id,revoke);
        observed = await delegated.IssuesAsync(id);
        Assert.Equal("ITERATION_BUSINESS_GRANT_DENIED",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            ()=>delegated.IssueAsync(id,observed.Etag,verify,behalf:reviewerId))).Message);
        Assert.Equal("UNKNOWN",(await delegated.IssueOperationAsync(verify.OperationId,false)).State);
        await reviewer.GrantBusinessAsync(id,input with { OperationId=Guid.NewGuid() });
        observed = await delegated.IssuesAsync(id);
        var closed = await CheckIterationSerialization(hook,"Main.Plm.IterationReviewIssue.operations.v1",verify.OperationId,
            ()=>delegated.IssueAsync(id,observed.Etag,verify,behalf:reviewerId),async ()=>(await delegated.IssueOperationAsync(verify.OperationId,false)).State);
        Assert.Equal(("VERIFIED_CLOSED",3L,delegateActor.User),(closed.Issue.State,closed.Issue.Revision,closed.Issue.VerifiedBy!.Value));
        Assert.Equal(attachment,Assert.Single(Assert.Single(closed.Issue.Responses).Evidence));
        var first = (await owner.IssueOperationAsync(issue.OperationId,false)).Result!;
        Assert.Equal((opened.Issue.Target,"OPEN",1L),(first.Issue.Target,first.Issue.State,first.Issue.Revision));
        Assert.Empty(first.Issue.Responses);
        var advisory=issue with {OperationId=Guid.NewGuid(),IssueId=Guid.NewGuid(),Target=new("PROCESS",null,null),Text="记录非阻塞建议"};
        await owner.IssueAsync(id,(await owner.IssuesAsync(id)).Etag,advisory);
        var downgrade=new IterationReviewIssueCommandV1(Guid.NewGuid(),f.Submission,advisory.IssueId,"DOWNGRADE",1,
            "已核实为建议项",null,null,null,null,"评审人按实保留未关闭的建议");
        var changed=await reviewer.IssueAsync(id,(await reviewer.IssuesAsync(id)).Etag,downgrade);
        Assert.Equal(("NON_BLOCKING","OPEN",2L),(changed.Issue.Severity,changed.Issue.State,changed.Issue.Revision));
        Assert.Equal("BLOCKING",(await owner.IssueOperationAsync(advisory.OperationId,false)).Result!.Issue.Severity);
        var fileMenu=await h.Db.Sys_Menus.SingleAsync(x=>x.MenuKey=="file-content");
        await h.Db.Sys_RoleActions.Where(x=>x.MenuId==fileMenu.MenuId && x.ActionCode=="query").ExecuteDeleteAsync();
        Assert.Equal(403,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>delegated.IssueOperationAsync(verify.OperationId,false))).Status);
    }
}
