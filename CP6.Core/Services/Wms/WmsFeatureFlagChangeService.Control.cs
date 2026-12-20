using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Oa;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wf;
using CP6.Entity.DomainModels.Wms;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.WmsControl;

namespace CP6.Core.Services.Wms;

public sealed partial class WmsFeatureFlagChangeService : IWmsControlFeatures
{
    private readonly ScopeAuthorizationFenceV1? _controlScope;
    private Task<T> Control<T>(bool write, Func<FeatureStore,CancellationToken,Task<T>> action,CancellationToken ct) =>
        Execute(_db,_administration,_session,"wms-mobile","device-manage",write,async (actor,t) =>
        {
            if (_controlScope?.Owns(_db)!=true) throw Fenced();
            await _controlScope.Root(t);
            await _db.Database.ExecuteSqlRawAsync("""
                LOCK TABLE public."T_WmsRoleScope",public."T_Warehouse" IN SHARE MODE;
                LOCK TABLE public."Wf_FlowInstance",public."Wf_FlowTask" IN SHARE MODE;
                LOCK TABLE public."T_WmsFeatureFlagChange",public."T_WmsFeatureFlag" IN SHARE ROW EXCLUSIVE MODE
                """,t);
            var allowed = await FeatureSources.Allowed(_db,actor,t);
            if (allowed.Length==0) throw Hidden();
            return await action(new(_db,_controlScope.EnvironmentId,actor,allowed),t);
        },_requestCancellation,ct);

    public Task<FeatureContext> FeatureAsync(string warehouse,CancellationToken ct=default) =>
        Control(false,(store,t) => store.Context(warehouse,t),ct);

    public Task<FeatureView> ChangeAsync(Guid id,CancellationToken ct=default) => Control(false,async (store,t) =>
    {
        var change = await store.Read(id,t);
        var context = await store.Context(change.Warehouse,t);
        var decision = change.Approval ?? await FeatureApproval.Exact(_db,_controlScope!,change,t);
        var prerequisites = await store.Sources.Read(change.Request,t);
        var drain = await store.Gate.Inspect(change,t);
        var projection = new { context.EffectiveRevision, observedRevision=(string?)null,coverage="UNKNOWN" };
        return new FeatureView(change,context,prerequisites,decision,drain,projection);
    },ct);

    public Task<FeatureReceipt> OriginalFeatureAsync(Guid operationId,string command,string target,CancellationToken ct=default) =>
        Control(false,async (store,t) =>
        {
            var original = await store.Recover(operationId,command,target,null,t);
            if (original!=null) return original;
            if (command!="apply-feature-change" || !target.StartsWith("feature-changes/",StringComparison.Ordinal)
                || !Guid.TryParseExact(target[16..],"D",out var id)) throw Hidden();
            var change = await store.Read(id,t);
            var prior = await store.LastAttempt(id,operationId,t);
            if (prior==null || prior.Operation!=operationId || prior.Actor!=store.Actor || prior.Change!=id) throw Hidden();
            return new FeatureReceipt(operationId,command,target,HashBytes(prior.Input),id,
                prior.Status=="FAILED_NO_EFFECT" ? prior.Status : "OUTCOME_UNKNOWN",change.Revision,Terminal:false);
        },ct);

    private static ControlCommand<T> Freeze<T>(ControlCommand<T> command,string target)
    {
        Check(command,target);
        return JsonSerializer.Deserialize<ControlCommand<T>>(Bytes(command),Codec)!;
    }
    private static bool Valid(ControlRef? r) => r!=null && Text(r.Owner,100) && Text(r.Id,160) && Text(r.Version,128)
        && r.Digest is { Length:64 } && r.Digest.All(char.IsAsciiHexDigitLower);
    private static bool Dependency(FeatureValues target) => !target.SerialLpnEnabled || target.ProductionMoveEnabled;

    public Task<FeatureReceipt> CreateFeatureAsync(ControlCommand<CreateFeature> command,CancellationToken ct=default)
    {
        const string action = "create-feature-change";
        if (command?.Body?.WarehouseRef==null) throw Invalid();
        var frozen = Freeze(command,$"warehouse/{command.Body.WarehouseRef.Id}/feature-changes");
        var b = frozen.Body;
        if (frozen.ExpectedRevision!=null || !Text(b.WarehouseCd,10) || !Text(b.Reason,500) || !Text(b.ChangeTicket,100)
            || b.TargetValues==null || b.TargetValues.ScanRetentionDays is <30 or >3650 || b.ShutdownPolicy!="DRAIN"
            || b.EvidenceRefs is not { Length:<=500 } || b.EvidenceRefs.Any(r=>!Valid(r))
            || b.EvidenceUri!=null && (!Text(b.EvidenceUri,1000) || !IsEvidenceUri(b.EvidenceUri))
            || !Valid(b.BaseContextRef) || !Valid(b.WarehouseRef) || !Text(b.BaseRevision,128)) throw Invalid();
        return Control(true,async (store,t) =>
        {
            store.Require(b.WarehouseCd);
            var input = store.Input(b.WarehouseCd,action,frozen);
            var previous = await store.Recover(frozen.OperationId,action,frozen.TargetKey,input,t);
            if (previous!=null) return previous;
            if (!await store.HasContext(b.WarehouseCd,b.BaseContextRef,t)) throw Hidden();
            var context = await store.Context(b.WarehouseCd,t);
            var id = Guid.NewGuid();
            FeatureReceipt Receipt(string code,string? revision=null) =>
                new(frozen.OperationId,action,frozen.TargetKey,HashBytes(input),id,code,revision);
            Task<FeatureReceipt> Reject(string code) => store.Record(Receipt(code),b.WarehouseCd,input,null,new { code },t);
            if (context.ContextRef!=b.BaseContextRef || b.WarehouseRef!=context.WarehouseRef || b.BaseRevision!=context.EffectiveRevision
                || b.FeaturePolicyRef!=context.FeaturePolicyRef) return await Reject("FEATURE-BASE-STALE");
            if (!Dependency(b.TargetValues)) return await Reject("FEATURE-DEPENDENCY");
            if (b.TargetValues==context.EffectiveValues) return await Reject("FEATURE-NO-CHANGE");
            if (context.ActiveChangeRef!=null || await _db.WmsFeatureFlagChanges.AsNoTracking().AnyAsync(x =>
                !x.IsDeleted && x.WarehouseCd==b.WarehouseCd && x.Status==WmsFeatureFlagChangeStatus.Pending,t))
                return await Reject("FEATURE-CHANGE-ACTIVE");
            var now = await Now(_db,t);
            var snapshotRef = Reference(id.ToString("D"),"1",new { id, frozen, context.BaseContextOriginal,store.Actor,now });
            var snapshot = new FeatureSnapshot(snapshotRef,id,frozen.OperationId,b,context.BaseContextOriginal,
                context.EffectiveValues,store.Actor,Hash(new { store.Environment,_db.CurrentTenantId,b.WarehouseRef,context.ScopeRevision }),
                HashBytes(input),now);
            var change = new FeatureChange(snapshot,1,"NOT_REQUESTED","NOT_STARTED");
            return await store.Record(Receipt("DRAFT",change.Revision),b.WarehouseCd,input,change,snapshot,t);
        },ct);
    }

    private sealed record Step(FeatureStore Store,FeatureChange Change,Guid Op,string Action,string Target,byte[] Input)
    {
        public FeatureReceipt Receipt(string code,FeatureChange? next=null,bool terminal=true) =>
            new(Op,Action,Target,HashBytes(Input),Change.Id,code,(next??Change).Revision,(next??Change).SubmissionId,
                DrainRef:(next??Change).DrainRef,Terminal:terminal);
        public Task<FeatureReceipt> Save(string code,FeatureChange? next,object evidence,CancellationToken ct) =>
            Store.Record(Receipt(code,next),Change.Warehouse,Input,next,evidence,ct);
    }
    private Task<FeatureReceipt> Advance<T>(Guid id,string action,ControlCommand<T> command,
        Func<Step,T,CancellationToken,Task<FeatureReceipt>> body,CancellationToken ct)
    {
        var frozen = Freeze(command,$"feature-changes/{id:D}");
        return Control(true,async (store,t) =>
        {
            var change = await store.Read(id,t);
            var input = store.Input(change.Warehouse,action,frozen);
            var previous = await store.Recover(frozen.OperationId,action,frozen.TargetKey,input,t);
            if (previous!=null) return previous;
            if (change.Request.RequesterId!=store.Actor) throw Hidden();
            if (change.Revision!=frozen.ExpectedRevision || change.Terminal) throw Conflict("FEATURE-REVISION-CONFLICT");
            var pending = await store.LastAttempt(change.Id,frozen.OperationId,t);
            if (pending!=null && pending.Status!="CLOSED" && (pending.Operation!=frozen.OperationId ||
                !pending.Input.AsSpan().SequenceEqual(input))) throw Conflict("FEATURE-OUTCOME-UNKNOWN");
            return await body(new(store,change,frozen.OperationId,action,frozen.TargetKey,input),frozen.Body,t);
        },ct);
    }

    public Task<FeatureReceipt> SubmitFeatureAsync(Guid id,ControlCommand<SubmitFeature> command,CancellationToken ct=default) =>
        Advance(id,"submit-feature-approval",command,async (step,b,t) =>
        {
            var c = step.Change;
            var store = step.Store;
            if (c.SubmissionId!=null || b.RequestSnapshotRef!=c.Request.SnapshotRef || b.ExpectedBaseRevision!=c.Request.Body.BaseRevision
                || b.ApprovalPolicyRef!=FeatureSources.Policy) throw Conflict("FEATURE-APPROVAL-MISMATCH");
            var context = await store.Context(c.Warehouse,t);
            if (context.ContextRef!=c.Request.Body.BaseContextRef)
                return await step.Save("STALE",c with { Sequence=c.Sequence+1, Application="STALE" },context,t);
            var p = await store.Sources.Read(c.Request,t);
            if (p.Coverage!="COMPLETE" || p.SnapshotRef!=b.PrerequisiteSnapshotRef || !await store.Gate.Installed(t))
                return await step.Save("FEATURE-EVIDENCE-UNPROVEN",c with { Sequence=c.Sequence+1,Application="WAITING_PREREQUISITES" },p,t);
            await FeatureApproval.Registration(_db,store.Environment,t);
            var submission = FeatureApproval.Submission(store.Environment,_db.CurrentTenantId,step.Op,c.Request,p,await Now(_db,t));
            var payload = ApprovalCanonicalV2.Bytes(submission);
            _ = ApprovalSubmissionWireV2.Parse(payload);
            await store.Outbox(submission.OwnerOutboxId,id,"SUBMIT",submission.SubmissionId,payload,t);
            var next = c with { Sequence=c.Sequence+1,Decision="PENDING",Application="NOT_STARTED",Prerequisite=p,
                SubmissionId=submission.SubmissionId,RequestedInstance=FlowEngine.ApprovalInstanceId(submission) };
            return await step.Save("SUBMITTED",next,new { submission.SubmissionId,next.RequestedInstance,p },t);
        },ct);

    public Task<FeatureReceipt> PrepareDrainAsync(Guid id,ControlCommand<PrepareDrain> command,CancellationToken ct=default) =>
        Advance(id,"prepare-feature-drain",command,async (step,b,t) =>
        {
            var c = step.Change;
            var store = step.Store;
            var d = await FeatureApproval.Exact(_db,_controlScope!,c,t);
            if (!c.Closing || c.DrainRef!=null || d?.State!="APPROVED" || b.DecisionRef!=d.Reference
                || b.RequestSnapshotRef!=c.Request.SnapshotRef || b.BaseRevision!=c.Request.Body.BaseRevision
                || b.ShutdownPolicyRef!=FeatureSources.Policy || b.ParticipantManifestRef!=c.Prerequisite?.ParticipantManifestRef)
                throw Conflict("FEATURE-APPROVAL-MISMATCH");
            if ((await store.Context(c.Warehouse,t)).ContextRef!=c.Request.Body.BaseContextRef
                || (await store.Sources.Read(c.Request,t)).SnapshotRef!=c.Prerequisite!.SnapshotRef
                || !await store.Gate.Installed(t)) throw Fenced();
            var gate = await store.Gate.Install(c,step.Op,"PREPARED",c.Request.Body.TargetValues,new { b,d },t);
            var next = c with { Sequence=c.Sequence+1, DrainRef=gate,Decision=d.State,Approval=d };
            var drain = await store.Gate.Inspect(next,t);
            if (drain.Coverage!="COMPLETE") throw Fenced();
            return await step.Save("PREPARED",next,drain,t);
        },ct);

    public Task<FeatureReceipt> CancelFeatureAsync(Guid id,ControlCommand<CancelFeature> command,CancellationToken ct=default) =>
        Advance(id,"cancel-feature-change",command,async (step,b,t) =>
        {
            var c = step.Change;
            if (b.RequestSnapshotRef!=c.Request.SnapshotRef || !Text(b.Reason,500) || b.OriginalApplicationKey!=null) throw Invalid();
            if (c.SubmissionId!=null || c.DrainRef!=null) throw Conflict("FEATURE-WITHDRAWAL-REQUIRED");
            return await step.Save("CANCELLED",c with { Sequence=c.Sequence+1, Decision="CANCELLED" },b,t);
        },ct);
}
