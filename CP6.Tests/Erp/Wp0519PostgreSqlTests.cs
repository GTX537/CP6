using System.Text;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Oa;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static async Task<Guid> RegisterReviewIdentity(Harness h, IterationReviewFixture f, string kind, object original,
        string? otherSchema = null)
    {
        var target = kind == "POLICY" ? f.Context.Policies.Single().Reference : f.Context.Iteration.Reference;
        var bytes = IterationReviewCanonicalV1.Bytes(original);
        var schema = otherSchema == null ? IterationReviewIdentitiesV1.RegisteredSchema(kind) : Encoding.UTF8.GetBytes(otherSchema);
        var id = Guid.NewGuid();
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_iteration_review_v1.native_identities(environment_id,tenant_id,id,registration_id,kind,local_id,revision,local_digest,schema_bytes,schema_hash,original)
            SELECT environment_id,tenant_id,{id},revision,{kind},{target.Id},{long.Parse(target.Version)},{target.Digest},
                   {schema},{IterationReviewCanonicalV1.Hash(schema)},{bytes}
            FROM cp6_approval_binding_v2.registrations WHERE environment_id={ScopeEnvironment} AND tenant_id={h.Tenant} AND biz_type='PLM_ITER_REVIEW'
            """);
        return id;
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0519_registered_originals_complete_set_replay_and_lost_engine_start_keep_one_round()
    {
        var fault = new CommitFault();
        await using var h = await Seed(fault);
        var f = await IterationReviewSetup(h);
        await PrepareIterationFlow(h, f);
        var owner = IterationReviews(h, f.Files);
        var command = IterationSubmit(f);
        var nativeRound = "工程轮次/" + new string('轮', 101);
        var nativePackage = new ApprovalRefV2(IterationReviewStoreV1.PackageOwner, "准确包/" + new string('件', 101), "版本甲");
        var nativePolicy = new ApprovalRefV2(IterationReviewStoreV1.PolicyOwner, "审批规则/甲", "1");
        var roundAlias = await RegisterReviewIdentity(h, f, "ROUND", nativeRound);
        var packageAlias = await RegisterReviewIdentity(h, f, "PACKAGE", nativePackage);
        await RegisterReviewIdentity(h, f, "POLICY", nativePolicy);
        var id = command.Iteration.Id;
        foreach (var incomplete in new[]{ command.Candidates[..1], new[]{command.Candidates[0], command.Candidates[0] with { Version="2" }} })
        {
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.SubmitAsync(id,f.Context.Etag,command with { Candidates=incomplete }));
            Assert.Empty((await owner.ContextAsync(id)).Submissions);
            Assert.Equal("UNKNOWN",(await owner.OperationAsync(command.OperationId,false)).State);
        }
        var saved = await owner.SubmitAsync(id,f.Context.Etag,command);
        var submission = saved.Submission!.SubmissionId;
        var detail = await owner.SubmissionAsync(id,submission);
        var body = Encoding.UTF8.GetBytes(detail.OriginalSubmission);
        var envelope = ApprovalSubmissionWireV2.Parse(body).Value;
        var binding = detail.Snapshot.Binding;
        Assert.Equal((nativeRound,nativeRound,nativeRound), (detail.Package.RoundId,binding.RoundId,detail.Snapshot.Aggregate.RoundId));
        Assert.Equal((roundAlias.ToString(),roundAlias.ToString()),(envelope.RoundId,envelope.Subject.SubjectId));
        Assert.Equal(envelope.RoundId,envelope.Engineering!.Value.GetProperty("roundId").GetString());
        Assert.Equal(binding.RoundBindingId.ToString(),envelope.Subject.BusinessRevision);
        Assert.Equal(nativePolicy,envelope.Policy.Ref);
        Assert.Equal(IterationReviewCanonicalV1.Bytes(nativePolicy),Convert.FromBase64String(binding.OriginalPolicyRef.CanonicalReferenceBase64));
        Assert.Equal(IterationReviewCanonicalV1.Bytes(nativePackage),Convert.FromBase64String(binding.OriginalReviewPackageRef.CanonicalReferenceBase64));
        Assert.Equal(new ApprovalRefV2(IterationReviewIdentitiesV1.AliasOwner,packageAlias.ToString(),"1"),envelope.Snapshot.ImmutableEvidenceRefs[0]);
        Assert.Equal(command.Candidates.Select(x=>(x.Id.ToString(),x.Version)),detail.Snapshot.Aggregate.Members.Select(x=>(x.CandidateId,x.CandidateVersion)));
        Assert.Equal(f.Context.Candidates.Select(x=>x.OriginalJson),detail.Package.Candidates.Select(x=>x.OriginalJson));
        Assert.Equal(4,new[]{binding.ReviewPackageDigest.Value,detail.Snapshot.Aggregate.AggregateDigest,
            envelope.Subject.ContentDigest.Value,f.Check.Original.Manifest!.Digest}.Distinct().Count());
        Assert.False(envelope.Engineering.Value.TryGetProperty("rejectDisposition",out _));
        Assert.Equal("RETURN",binding.RejectDisposition);
        Assert.Equal(saved,await owner.SubmitAsync(id,f.Context.Etag,command));
        Assert.Equal(saved,(await owner.OperationAsync(command.OperationId,false)).Result);
        var service = new IntakeAuthority(new(ScopeEnvironment,h.Tenant,f.Principal,"fixture-service","CP6.Services","test-registration",true,"DEMO"));
        var intake = new ApprovalIntakeOwnerV2(h.Db,ScopeFence(h),service,ToolApproval(h),Authoring(h),new(ToolApproval(h),null,null,owner))
            {ReceiveClock=()=>BindingTime().AddSeconds(2)};
        await intake.SubmitAsync(body);
        fault.Armed=true;
        Assert.Equal("START_UNKNOWN",(await Assert.ThrowsAsync<ScopeAuthorizationExceptionV1>(()=>Starter(h).RunAsync(h.Tenant))).Message);
        await using var db=server.Context(new TenantContext{CurrentTenantId=h.Tenant});
        Assert.Equal("IDLE",(await Starter(h with { Db=db }).RunAsync(h.Tenant)).State);
        var current=await intake.CurrentAsync(submission);
        var expectedInstance = CP6.Core.Services.Wf.FlowEngine.ApprovalInstanceId(envelope);
        Assert.Equal(expectedInstance,current.InstanceId);
        Assert.Equal(1,await db.Wf_FlowInstances.CountAsync(x=>x.Id==expectedInstance));
        Assert.Equal(submission,await db.Database.SqlQuery<Guid>($"SELECT engine_start_id AS \"Value\" FROM cp6_approval_start_v2.starts WHERE tenant_id={h.Tenant} AND instance_id={current.InstanceId}").SingleAsync());
        Assert.Equal(detail.OriginalSubmission,(await owner.SubmissionAsync(id,submission)).OriginalSubmission);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0519_native_round_and_registered_policy_alias_preserve_both_domains()
    {
        await using var h = await Seed();
        var f = await IterationReviewSetup(h,1);
        var command = IterationSubmit(f);
        var owner = IterationReviews(h,f.Files);
        var nativeRound = string.Concat(Enumerable.Repeat("🔧",100));
        var policy = new ApprovalRefV2(IterationReviewStoreV1.PolicyOwner,new string('策',101),"1");
        await RegisterReviewIdentity(h,f,"ROUND",nativeRound);
        var alias = await RegisterReviewIdentity(h,f,"POLICY",policy);
        var result = await owner.SubmitAsync(command.Iteration.Id,f.Context.Etag,command);
        var detail = await owner.SubmissionAsync(command.Iteration.Id,result.Submission!.SubmissionId);
        var envelope = ApprovalSubmissionWireV2.Parse(Encoding.UTF8.GetBytes(detail.OriginalSubmission)).Value;
        Assert.Equal(nativeRound,envelope.RoundId);
        Assert.Equal(nativeRound,detail.Submission.OaRoundKey);
        Assert.Equal(nativeRound,detail.Snapshot.Binding.RoundId);
        Assert.Equal(new ApprovalRefV2(IterationReviewIdentitiesV1.AliasOwner,alias.ToString(),"1"),envelope.Policy.Ref);
        Assert.Contains(envelope.Policy.Ref,envelope.Snapshot.ImmutableEvidenceRefs);
        var raw = IterationReviewCanonicalV1.Bytes(policy);
        var original = detail.Snapshot.Binding.OriginalPolicyRef;
        Assert.Equal(raw,Convert.FromBase64String(original.CanonicalReferenceBase64));
        Assert.Equal((raw.Length,IterationReviewCanonicalV1.Hash(raw)),(original.ByteLength,original.RawSha256));
        var candidate = Assert.Single(detail.Package.Candidates);
        var definition = candidate.Original.Definition;
        var check = definition.TechnicalSource;
        var manifest = check.Manifest!;
        foreach (var invalid in new[]{manifest with { Algorithm="SHA-512" },manifest with { Digest=new string('a',64) }})
        {
            var invalidCandidate = candidate with { Original=candidate.Original with {
                Definition=definition with { TechnicalSource=check with { Manifest=invalid } } } };
            var error = Assert.Throws<OrderPriceCorrectionException>(() => IterationReviewMappingV1.Aggregate(
                detail.Package with { Candidates=[invalidCandidate] },detail.Snapshot.Aggregate.AggregateId));
            Assert.Equal((422,"ITERATION_REVIEW_TECHNICAL_DIGEST_UNAVAILABLE"),(error.Status,error.Message));
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0519_unregistered_schema_and_changed_version_leave_no_dispatch_or_original()
    {
        await using var h=await Seed();
        var f=await IterationReviewSetup(h,1);
        var owner=IterationReviews(h,f.Files);
        var command=IterationSubmit(f);
        var id=command.Iteration.Id;
        await RegisterReviewIdentity(h,f,"ROUND","指定外部轮次","""{"type":"string","title":"其他登记"}""");
        foreach(var input in new[]{ command with {Candidates=[command.Candidates.Single() with { Digest=new string('b',64) }]},command })
        {
            var error=await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>owner.SubmitAsync(id,f.Context.Etag,input));
            Assert.Contains(error.Message,new[]{"ITERATION_CANDIDATE_REFERENCE_CHANGED","ITERATION_REVIEW_IDENTITY_NOT_REGISTERED"});
            Assert.Equal("UNKNOWN",(await owner.OperationAsync(command.OperationId,false)).State);
            Assert.Equal(f.Context.Iteration.OriginalJson,(await Iterations(h,f.Files).ReadAsync(id)).OriginalJson);
        }
        Assert.Empty((await owner.ContextAsync(id)).Submissions);
        Assert.False(await h.Db.Database.SqlQuery<Guid>($"SELECT id AS \"Value\" FROM cp6_iteration_review_v1.outbox WHERE tenant_id={h.Tenant}").AnyAsync());
        await h.Db.Database.ExecuteSqlRawAsync("ALTER TABLE cp6_iteration_review_v1.native_identities DISABLE TRIGGER native_identity_immutable");
        try
        {
            var unavailable=await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>owner.ContextAsync(id));
            Assert.Equal((503,"ITERATION_REVIEW_STORE_UNAVAILABLE"),(unavailable.Status,unavailable.Message));
        }
        finally
        {
            await h.Db.Database.ExecuteSqlRawAsync("ALTER TABLE cp6_iteration_review_v1.native_identities ENABLE TRIGGER native_identity_immutable");
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0519_returned_round_keeps_frozen_issue_original_and_branch_after_requirement_successor()
    {
        var hook=new StartWriteHook();
        await using var h=await Seed(hook);
        var f=await IterationDecisionSetup(h);
        var o=IterationReviews(h,f.Source.Files);
        var id=f.Source.Context.IterationId;
        var first=await o.SubmissionAsync(id,f.Submission);
        var candidate=Assert.Single(first.Package.Candidates);
        // 既有轮次已按原生 UUID 冻结。之后登记的身份不能改变历史回读或审批比对。
        await RegisterReviewIdentity(h,f.Source,"ROUND","后续登记但未被原轮采用");
        Assert.Equal(first.OriginalSubmission,(await o.SubmissionAsync(id,f.Submission)).OriginalSubmission);
        var attachment=Assert.Single(candidate.Original.Definition.TechnicalSource.Input.Components,x=>x.Kind=="DOCUMENT").SourceRef!;
        var documents=Documents(h,f.Source.Files);
        var document=await documents.ReadAsync(attachment.Id,attachment.Version);
        var issueId=Guid.NewGuid();
        var issue=await o.IssueAsync(id,(await o.IssuesAsync(id)).Etag,new(Guid.NewGuid(),f.Submission,issueId,"CREATE",null,
            "原方案的技术依据待复核",new("CANDIDATE",candidate.Reference,"/definition/title"),h.User,new(2026,12,1),null,"保留原方案及理由"));
        Assert.Equal(1,issue.Issue.Revision);
        await IterationVote(h,f,"reject");
        var receiver=await IterationReceiver(h,f);
        FactAck(await receiver.Receiver.ReceiveAsync(receiver.Payload));
        var state=await o.ApplicationAsync(id,f.Submission);
        var apply=new IterationApplicationCommandV1(Guid.NewGuid(),f.Submission,null,"按已冻结策略退回");
        await CheckIterationSerialization(hook,IterationReviewApplicationStoreV1.Journal,apply.OperationId,
            ()=>o.ApplyAsync(id,state.Etag,apply),async ()=>(await o.ApplicationOperationAsync(apply.OperationId,false)).State);
        var c=await o.ContextAsync(id);
        Assert.Equal("IN_DESIGN",c.Iteration.Body.Iteration!.Stage);
        var revise=f.Source.Candidate with { OperationId=Guid.NewGuid(),CandidateId=candidate.Reference.Id,Action="REVISE",
            ExpectedIteration=c.Iteration.Reference,ExpectedIterationEtag=c.Iteration.Etag,ExpectedVersion=candidate.Reference.Version,
            ExpectedEtag=candidate.Original.Etag,ChangeSummary="记录退回后的修改与风险" };
        await f.Source.Candidates.CommandAsync(revise);
        await f.Source.Candidates.CommandAsync(f.Source.Candidate with {OperationId=Guid.NewGuid(),CandidateId=Guid.NewGuid(),
            ExpectedIteration=c.Iteration.Reference,ExpectedIterationEtag=c.Iteration.Etag,ParentCandidate=candidate.Reference,Title="保留原版的替代方案"});
        var beforeNote=await o.ContextAsync(id);
        await o.IssueAsync(id,(await o.IssuesAsync(id)).Etag,new(Guid.NewGuid(),f.Submission,issueId,"NOTE",1,
            "补充原否决意见",null,null,null,[attachment],"保留技术意见"));
        var secondCommand=IterationSubmit(f.Source with { Context=beforeNote });
        Assert.Equal(412,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>o.SubmitAsync(id,beforeNote.Etag,secondCommand))).Status);
        c=await o.ContextAsync(id);
        var staleCommand=secondCommand with { Candidates=secondCommand.Candidates.Select(x=>x.Id==candidate.Reference.Id?candidate.Reference:x).ToArray() };
        var stale=await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>o.SubmitAsync(id,c.Etag,staleCommand));
        Assert.Equal((422,"ITERATION_REVIEW_CANDIDATE_NOT_READY"),(stale.Status,stale.Message));
        Assert.Equal("UNKNOWN",(await o.OperationAsync(secondCommand.OperationId,false)).State);
        var second=await o.SubmitAsync(id,c.Etag,secondCommand);
        var frozen=await o.SubmissionAsync(id,second.Submission!.SubmissionId);
        Assert.NotEqual(first.Package.RoundId,frozen.Package.RoundId);
        Assert.Equal("2",Assert.Single(frozen.Package.Issues).GetProperty("revision").GetString());
        Assert.Equal(candidate.OriginalJson,(await f.Source.Candidates.ReadAsync(id,candidate.Reference.Id,candidate.Reference.Version)).OriginalJson);
        Assert.Equal(2,frozen.Package.Candidates.Length);
        var oldIssue=Assert.Single((await o.IssuesAsync(id)).Issues);
        Assert.Equal((f.Submission,"补充原否决意见",attachment),
            (oldIssue.SubmissionId,Assert.Single(oldIssue.Responses).Text,Assert.Single(oldIssue.Responses[0].Evidence)));
        Assert.Equal(document.OriginalJson,(await documents.ReadAsync(attachment.Id,attachment.Version)).OriginalJson);
        var historicalDecision=await o.ApplicationAsync(id,f.Submission);
        Assert.Equal("REJECTED",historicalDecision.Decision);
        var signed=ApprovalDecisionWireV2.Parse(receiver.Payload).Value;
        Assert.False(string.IsNullOrWhiteSpace(signed.Reason));
        Assert.NotNull(signed.DecisionEvidenceSetRef);
        var evidence=await h.Db.Database.SqlQuery<string>($"""
            SELECT evidence_json AS "Value" FROM cp6_approval_decision_v2.decisions
            WHERE tenant_id={h.Tenant} AND id={signed.DecisionId} AND submission_id={f.Submission}
            """).SingleAsync();
        Assert.Equal(ApprovalCanonicalV2.Digest(System.Text.Encoding.UTF8.GetBytes(evidence)),signed.DecisionEvidenceDigest);
        using var signature=System.Text.Json.JsonDocument.Parse(evidence);
        var rejectedVote=Assert.Single(signature.RootElement.GetProperty("votes").EnumerateArray(),vote=>!vote.GetProperty("approved").GetBoolean());
        Assert.Equal(signed.Reason,rejectedVote.GetProperty("comment").GetString());
        Assert.Equal((signed.Reason,signed.DecisionEvidenceSetRef,signed.DecisionEvidenceDigest),
            (historicalDecision.DecisionReason,historicalDecision.DecisionEvidence,historicalDecision.DecisionEvidenceDigest));
        var branch=Assert.Single(frozen.Package.Candidates,x=>x.Reference.Id!=candidate.Reference.Id);
        Assert.Equal(candidate.Reference,branch.Original.Definition.ParentCandidate);
        Assert.NotEmpty(branch.Original.ParentChanges);
        var successor=await ImpactSuccessor(h,f.Source.Iteration);
        Assert.NotEqual(candidate.Original.Definition.RequirementSet,successor.Reference);
        Assert.True((await o.ContextAsync(id)).HasRequirementSuccessor);
        var reread=await o.SubmissionAsync(id,second.Submission.SubmissionId);
        Assert.Equal(frozen.OriginalSubmission,reread.OriginalSubmission);
        Assert.Equal(IterationReviewCanonicalV1.Bytes(frozen.Package),IterationReviewCanonicalV1.Bytes(reread.Package));
        Assert.All(reread.Package.Candidates,x=>Assert.Equal(candidate.Original.Definition.RequirementSet,x.Original.Definition.RequirementSet));
        Assert.Equal(first.OriginalSnapshot,(await o.SubmissionAsync(id,f.Submission)).OriginalSnapshot);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0519_concurrent_hold_and_submit_share_iteration_CAS_and_one_original()
    {
        await using var h=await Seed();
        var f=await IterationReviewSetup(h,1);
        await using var db=server.Context(new TenantContext{CurrentTenantId=h.Tenant});
        var iterations=Iterations(h with{Db=db},f.Files);
        var reviews=IterationReviews(h,f.Files);
        var command=IterationSubmit(f);
        var hold=IterationChange(f.Context.Iteration,"HOLD");
        async Task<bool> Try(Func<Task> write)
        {
            try { await write(); return true; }
            catch(OrderPriceCorrectionException error) when(error.Status is 409 or 412){return false;}
        }
        var results=await Task.WhenAll(Try(()=>iterations.CommandAsync(hold)),Try(()=>reviews.SubmitAsync(command.Iteration.Id,f.Context.Etag,command)));
        Assert.Single(results,x=>x);
        var current=await reviews.ContextAsync(command.Iteration.Id);
        Assert.Equal(results[0]?"HELD":"NORMAL",current.Iteration.Body.Iteration!.HoldState);
        Assert.Equal(results[1]?"IN_REVIEW":"IN_DESIGN",current.Iteration.Body.Iteration.Stage);
        Assert.Equal(results[1]?1:0,current.Submissions.Length);
        Assert.Equal(results[1]?"COMMITTED":"UNKNOWN",(await reviews.OperationAsync(command.OperationId,false)).State);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0519_issue_grant_withdrawal_and_unknown_closures_recheck_whole_transaction()
    {
        var hook=new StartWriteHook();
        await using var h=await Seed(hook);
        var f=await IterationDecisionSetup(h);
        await GrantIterationWithdrawRelay(h,f);
        await EngineeringAction(h,"plm-engineering-iteration","review-delegate");
        var id=f.Source.Context.IterationId;
        var owner=IterationReviews(h,f.Source.Files);
        const string issueJournal="Main.Plm.IterationReviewIssue.operations.v1";
        const string grantJournal="Main.Plm.IterationBusinessGrant.operations.v1";
        const string withdrawalJournal="Main.Plm.IterationWithdrawal.operations.v1";
        var grant=IterationGrantInput(f.Submission,f.Source.Iteration.Reviewer);
        await CheckIterationSerialization(hook,grantJournal,grant.OperationId,()=>owner.GrantBusinessAsync(id,grant),
            async ()=>(await owner.BusinessGrantOperationAsync(grant.OperationId,false)).State);
        var etag=(await owner.IssuesAsync(id)).Etag;
        var issue=new IterationReviewIssueCommandV1(Guid.NewGuid(),f.Submission,Guid.NewGuid(),"CREATE",null,"核查原图纸",
            new("PROCESS",null,null),h.User,new(2026,12,1),null,"记录首次核查");
        await CheckIterationSerialization(hook,issueJournal,issue.OperationId,()=>owner.IssueAsync(id,etag,issue),
            async ()=>(await owner.IssueOperationAsync(issue.OperationId,false)).State);
        var application=await owner.ApplicationAsync(id,f.Submission);
        var withdraw=new ApprovalUserWithdrawV2(Guid.NewGuid(),"准备重新提交完整证据");
        await CheckIterationSerialization(hook,withdrawalJournal,withdraw.CommandId,
            ()=>owner.WithdrawAsync(id,f.Submission,'"'+application.ControlRowVersion+'"',withdraw),
            async ()=>(await owner.WithdrawalOperationAsync(withdraw.CommandId,false)).State);
        async Task Close(string journal,Func<Guid,bool,Task<string>> operation)
        {
            var key=Guid.NewGuid();
            await CheckIterationSerialization(hook,journal,key,()=>operation(key,true),()=>operation(key,false),"CLOSED");
        }
        await Close(issueJournal,async (key,close)=>(await owner.IssueOperationAsync(key,close)).State);
        await Close(grantJournal,async (key,close)=>(await owner.BusinessGrantOperationAsync(key,close)).State);
        await Close(withdrawalJournal,async (key,close)=>(await owner.WithdrawalOperationAsync(key,close)).State);
        await Close(IterationReviewApplicationStoreV1.Journal,async (key,close)=>(await owner.ApplicationOperationAsync(key,close)).State);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0519_policy_and_submission_serialization_exhaustion_preserve_original_key()
    {
        var hook=new StartWriteHook();
        await using var h=await Seed(hook);
        var f=await IterationReviewSetup(h,1);
        var owner=IterationReviews(h,f.Files);
        var id=f.Context.IterationId;
        foreach(var action in new[]{"POLICY","SUBMIT"})
        {
            var c=await owner.ContextAsync(id);
            var policy=c.Policies.Last().Fact.Body with { OperationId=Guid.NewGuid() };
            var submit=IterationSubmit(f with{Context=c});
            var key=action=="POLICY"?policy.OperationId:submit.OperationId;
            var table=action=="POLICY"?"policies":"submissions";
            var attempts=0;
            hook.Before=cmd=>{
                if(cmd.CommandText.Contains("INSERT INTO cp6_iteration_review_v1."+table))
                {
                    attempts++;
                    cmd.CommandText="DO $$ BEGIN RAISE serialization_failure; END $$";
                }
                return Task.CompletedTask;
            };
            Task<IterationReviewResultV1> Write()=>action=="POLICY"?owner.PolicyAsync(id,c.Etag,policy):owner.SubmitAsync(id,c.Etag,submit);
            var error=await Assert.ThrowsAsync<OrderPriceCorrectionException>(Write);
            Assert.Equal((503,"TECHNICAL_RETRY",2),(error.Status,error.Message,attempts));
            hook.Before=null;
            Assert.Equal("UNKNOWN",(await owner.OperationAsync(key,false)).State);
            var saved=await Write();
            Assert.Equal(saved,(await owner.OperationAsync(key,false)).Result);
        }
    }
}
