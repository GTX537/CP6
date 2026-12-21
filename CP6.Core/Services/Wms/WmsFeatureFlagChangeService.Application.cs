using CP6.Core.Services.Erp;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Wms;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.WmsControl;

namespace CP6.Core.Services.Wms;

public sealed partial class WmsFeatureFlagChangeService
{
    // 准入和最终效果各自有明确提交点。开始后只允许原意图恢复，未证明回滚的尝试绝不重新执行。
    public async Task<FeatureReceipt> ApplyFeatureAsync(Guid id,ControlCommand<ApplyFeature> command,CancellationToken ct=default)
    {
        const string action = "apply-feature-change";
        var frozen = Freeze(command,$"feature-changes/{id:D}");
        var number = 0;
        var admission = await Advance(id,action,frozen,async (step,b,t) =>
        {
            var c = step.Change;
            var store = step.Store;
            var prior = await store.LastAttempt(id,step.Op,t);
            if (prior?.Operation==step.Op && prior.Status!="FAILED_NO_EFFECT")
                return step.Receipt("OUTCOME_UNKNOWN",terminal:false);
            var lease = await _controlScope!.AcquireAsync(t);
            var d = await FeatureApproval.Exact(_db,_controlScope,c,t,lease);
            if (d==null) throw Conflict("FEATURE-OUTCOME-UNKNOWN");
            if (d.Reference!=b.DecisionRef || b.RequestSnapshotRef!=c.Request.SnapshotRef || b.BaseRevision!=c.Request.Body.BaseRevision
                || c.Prerequisite==null || b.PrerequisiteSnapshotRef!=c.Prerequisite.SnapshotRef
                || b.ExpectedPrerequisiteHeads==null || !b.ExpectedPrerequisiteHeads.SequenceEqual(c.Prerequisite.Heads)
                || b.DrainBindingRef!=c.DrainRef) throw Conflict("FEATURE-APPROVAL-MISMATCH");
            if (d.State!="APPROVED")
                return await step.Save("REJECTED_NO_EFFECT",c with { Sequence=c.Sequence+1, Decision=d.State,
                    Approval=d,Application="FAILED_NO_EFFECT" },d,t);
            if (c.Closing && !Drained(await store.Gate.Inspect(c,t)))
                return await step.Save("FEATURE-DRAIN-REQUIRED",null,new { c.DrainRef },t);
            number = (prior?.Number??0)+1;
            await store.Mark(id,step.Op,number,"RUNNING",step.Input,t);
            await _controlScope.ValidateAsync(lease,t);
            return step.Receipt("ACCEPTED_PENDING",terminal:false);
        },ct);
        if (admission.Code!="ACCEPTED_PENDING") return admission;
        try
        {
            return await Advance(id,action,frozen,async (step,b,t) =>
            {
                var c = step.Change;
                var store = step.Store;
                var attempt = await store.LastAttempt(id,step.Op,t);
                if (attempt?.Number!=number || attempt.Status!="RUNNING" || attempt.Operation!=step.Op ||
                    attempt.Actor!=store.Actor || !attempt.Input.AsSpan().SequenceEqual(step.Input)) throw Fenced();
                var lease = await _controlScope!.AcquireAsync(t);
                var before = await store.Context(c.Warehouse,t);
                var decision = await FeatureApproval.Exact(_db,_controlScope,c,t,lease);
                if (decision?.State!="APPROVED" || decision.Reference!=b.DecisionRef) throw Fenced();
                var proof = await store.Sources.Read(c.Request,t);
                var target = c.Request.Body.TargetValues;
                if (!Dependency(target)) return await Reject("FEATURE-DEPENDENCY");
                if (before.ContextRef!=c.Request.Body.BaseContextRef || before.EffectiveRevision!=b.BaseRevision
                    || proof.SnapshotRef!=b.PrerequisiteSnapshotRef || !proof.Heads.SequenceEqual(b.ExpectedPrerequisiteHeads))
                    return await Reject("STALE");
                if (proof.Coverage!="COMPLETE" || !await store.Gate.Installed(t)) return await Reject("FEATURE-EVIDENCE-UNPROVEN");
                var drain = await store.Gate.Inspect(c,t);
                if (c.Closing && !Drained(drain)) return await Reject("FEATURE-DRAIN-REQUIRED");
                var row = await _db.WmsFeatureFlags.SingleOrDefaultAsync(f => f.WarehouseCd==c.Warehouse && !f.IsDeleted,t);
                if (row==null)
                {
                    row = new WmsFeatureFlag { TenantId=_db.CurrentTenantId,WarehouseCd=c.Warehouse,Creator=store.Actor.ToString("D") };
                    _db.WmsFeatureFlags.Add(row);
                }
                row.ProductionMoveEnabled=target.ProductionMoveEnabled;
                row.SerialLpnEnabled=target.SerialLpnEnabled;
                row.ScanRetentionDays=target.ScanRetentionDays;
                row.Modifier=store.Actor.ToString("D");
                row.ModifyDate=DateTime.UtcNow;
                await _db.SaveChangesAsync(t);
                var after = await store.Context(c.Warehouse,t);
                if (after.EffectiveValues!=target || after.EffectiveRef==null || after.EffectiveRevision==before.EffectiveRevision) throw Fenced();
                var gate = await store.Gate.Install(c,step.Op,"SUCCESSOR_CONTROL_BOUND",target,
                    new { c.DrainRef,after.ConfigurationEpoch,after.EffectiveRef,decision.Reference },t);
                var next = c with { Sequence=c.Sequence+1,Decision="APPROVED",Approval=decision,Application="APPLIED" };
                var receipt = step.Receipt("APPLIED",next) with { NewRevision=after.EffectiveRevision,
                    Before=before.EffectiveRef,After=after.EffectiveRef, ConfigurationEpoch=after.ConfigurationEpoch,
                    DrainOutcome=c.Closing ? "DRAINED" : "NOT_REQUIRED", Successor=gate };
                next = next with { ApplicationReceipt=receipt };
                var guard = new { before.BaseContextOriginal,after=after.BaseContextOriginal,decision,proof,gate,drain,
                    drained=c.Closing,attempt.Number,store.Actor,store.Environment,lease.Snapshot };
                await store.Record(receipt,c.Warehouse,step.Input,next,guard,t);
                await store.Outbox(Guid.NewGuid(),id,"APPLIED",null,Bytes(new { receipt,guard }),t);
                await store.Mark(id,step.Op,number,"CLOSED",step.Input,t);
                var final = await store.Sources.Read(c.Request,t);
                if (final.Coverage!="COMPLETE" || final.SnapshotRef!=proof.SnapshotRef || final.ValidUntil==null ||
                    !await store.Gate.FinalCoverage(c,gate,t) ||
                    (await FeatureApproval.Exact(_db,_controlScope,c,t,lease))!=decision ||
                    (await store.Context(c.Warehouse,t)).ContextRef!=after.ContextRef) throw Fenced();
                await _controlScope.ValidateAsync(lease,t);
                if (!await _db.Database.SqlQuery<bool>($"""
                        SELECT clock_timestamp()<{final.ValidUntil.Value} AND EXISTS(
                            SELECT FROM cp6_wms_ctrl_v3.gates WHERE tenant_id={_db.CurrentTenantId}
                            AND environment_id={store.Environment} AND head={Guid.Parse(gate.Id)}
                            AND writer_xid=pg_current_xact_id()) AS "Value" /* final_feature_guard */
                        """).SingleAsync(t)) throw Fenced();
                return receipt;

                async Task<FeatureReceipt> Reject(string reason)
                {
                    var end = c with { Sequence=c.Sequence+1,Decision="APPROVED",Approval=decision,
                        Application=reason=="STALE" ? "STALE" : "WAITING_PREREQUISITES" };
                    var result = step.Receipt(reason,end) with { Before=before.EffectiveRef };
                    await store.Mark(id,step.Op,number,"CLOSED",step.Input,t);
                    return await store.Record(result,c.Warehouse,step.Input,end with { ApplicationReceipt=result },
                        new { decision,proof,before.BaseContextOriginal,reason },t);
                }
            },ct);
        }
        catch (OrderPriceCorrectionException e) when (e.InnerException is ScopeAuthorizationExceptionV1 ||
            e.Message is "TECHNICAL_RETRY" or "REQUIRED_FENCED" or "NEWER_CONTROL_CONFLICT"
                or "RESOURCE_NOT_FOUND" or "FEATURE-SELF-APPROVAL")
        {
            // IAM 外层事务已明确回滚，此处才可追加尝试失败证明。提交未知不进入本分支。
            return await Advance(id,action,frozen,async (step,_,t) =>
            {
                var last = await step.Store.LastAttempt(id,step.Op,t);
                if (last?.Operation!=step.Op || last.Number!=number || last.Status!="RUNNING" || last.Change!=id ||
                    last.Actor!=step.Store.Actor || !last.Input.AsSpan().SequenceEqual(step.Input)) throw Fenced();
                await step.Store.Mark(id,step.Op,number,"FAILED_NO_EFFECT",step.Input,t);
                return AttemptReceipt(step.Change,last with { Status="FAILED_NO_EFFECT" });
            },ct);
        }
    }

    private static FeatureReceipt AttemptReceipt(FeatureChange change,FeatureStore.Attempt attempt)
    {
        var failed = attempt.Status=="FAILED_NO_EFFECT";
        return new(attempt.Operation,"apply-feature-change",$"feature-changes/{change.Id:D}",HashBytes(attempt.Input),
            change.Id,failed ? attempt.Status : "OUTCOME_UNKNOWN",change.Revision,change.SubmissionId,
            DrainRef:change.DrainRef,Terminal:false,RollbackRef:failed
                ? Reference(attempt.Operation.ToString("D"),attempt.Number.ToString(),attempt) : null);
    }

    private static bool Drained(DrainView d) => d.State=="PREPARED" && d.Coverage=="COMPLETE"
        && d.GateRef!=null && d.OpenIntents is { Length:0 };
}
