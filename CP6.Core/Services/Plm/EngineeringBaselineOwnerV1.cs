using System.Text;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Plm.EngineeringProductValuesV1;
using static CP6.Core.Services.Plm.EngineeringBaselineValuesV1;
namespace CP6.Core.Services.Plm;

public sealed partial class EngineeringBaselineOwnerV1(CP6Context db,OperationsOwnerV1 owner,ScopeAuthorizationFenceV1 scope,
    QualitySpecificationRuntimeV1 runtime,EngineeringSourceCheckService checks,IterationReviewOwnerV1 reviews,EngineeringOutputRelationsOwnerV1 relations,
    IEngineeringReleaseReceiptSourceV1? releaseSource = null)
{
    internal bool Owns(CP6Context context)=>ReferenceEquals(db,context) && owner.Owns(db) && checks.Owns(db) && reviews.Owns(db) && relations.Owns(db);
    internal async Task<EngineeringBaselineViewV1> Source(OperationsAccessV1 root, EngineeringSourceRefV1 reference, bool current, CancellationToken ct)
    {
        if (!Owns(db) || reference.Owner!="Main.Plm.EngineeringBaseline.v1") throw Error("AUTHORITY_FENCE_UNAVAILABLE",503);
        var a=await root.SourceAsync(OperationsOwnerV1.EngineeringBaseline,ct);
        var value=await View(a,await Store(a,false,ct),reference.Id,ct,current);
        if(value.Reference!=reference)throw Error("ENGINEERING_BASELINE_REFERENCE_CHANGED",412);
        if(current && value.SourceStatus!="CURRENT")throw Error("ENGINEERING_BASELINE_SOURCES_CHANGED",412);
        return value;
    }
    private OperationsOwnerV1 Authority=>owner.Owns(db) && checks.Owns(db) && reviews.Owns(db) && relations.Owns(db)?owner:throw Error("AUTHORITY_FENCE_UNAVAILABLE",503);
    private async Task<EngineeringBaselineStoreV1> Store(OperationsAccessV1 a,bool write,CancellationToken ct)
    {
        if(runtime.EvidenceMode is not("REAL" or "DEMO"))throw Error("ENGINEERING_BASELINE_ENVIRONMENT_UNAVAILABLE",503);
        await scope.Root(ct);var lease=await scope.AcquireAsync(ct);a.AtCommit(t=>scope.ValidateAsync(lease,t));
        var s=new EngineeringBaselineStoreV1(db,scope.EnvironmentId);await s.Fence(write,ct);return s;
    }
    private async Task<EngineeringBaselineViewV1> View(OperationsAccessV1 a,EngineeringBaselineStoreV1 s,Guid id,CancellationToken ct,bool observeQualification=true)
    {
        await a.RequireEngineeringBaseline(scope.EnvironmentId,id,ct);a.AtCommit(t=>a.RequireEngineeringBaseline(scope.EnvironmentId,id,t));
        var v=await s.Read(id,ct);if(v.Original.EvidenceMode!=runtime.EvidenceMode)throw Error("ENGINEERING_BASELINE_MODE_MISMATCH",403);
        // 原件始终核当前读权。需要显示现行资格时，同一次完整核验已经包含原件的读取检查。
        var check=await checks.CandidateSource(a,v.Original.Command.SourceCheck,ct);
        var command = v.Original.Command;
        EngineeringFreezeReviewV1? review = null;
        var changes=check.Changes.ToList();
        if(observeQualification)
        {
            try
            {
                review = await a.EngineeringObservation((observation, token) => reviews.FreezeSource(observation,
                    command.IterationId, command.ReviewSubmissionId, command.SourceCandidate, true, token), ct, mergeCheckAuthorities: true);
            }
            catch(OrderPriceCorrectionException ex)when(ex.Status is 403 or 412 or 422){changes.Add(ex.Message);}
        }
        review ??= await reviews.FreezeSource(a, command.IterationId, command.ReviewSubmissionId, command.SourceCandidate, false, ct);
        if(review.Package!=v.Original.Review.Package || check.OriginalJson!=v.Original.CheckOriginal)throw Error("ENGINEERING_BASELINE_ORIGINAL_UNAVAILABLE",503);
        if (v.Original.OutputRelations is { } r)
        {
            var relation = await relations.Source(a, r, false, ct);
            var binding = Binding(v.Reference, v.Original, relation.Version);
            if (Encoding.UTF8.GetString(Bytes(binding)) != v.OutputBindingOriginal)
                throw Error("ENGINEERING_BASELINE_OUTPUT_BINDING_MISMATCH", 422);
        }
        else if (v.OutputBinding != null || v.Original.OutputRelationsOriginal != null || v.Original.OutputApplicability == "APPLIES")
            throw Error("ENGINEERING_BASELINE_OUTPUT_BINDING_MISMATCH", 422);
        var frozenRevision = v.Original.Command.Revision;
        var frozenVersion = Revision(frozenRevision.Version);
        var mayStart = await EngineeringRevisionStoreV1.Heads(db).AnyAsync(head => head.Id == frozenRevision.Id && head.Revision == frozenVersion, ct);
        var requested = s.SupportsRelease && await ReleaseRows().AnyAsync(row => row.BaselineId == id, ct);
        return v with{Release = requested ? "REQUESTED" : "NOT_REQUESTED", SourceStatus=changes.Count==0?"CURRENT":"CHANGED",Changes=changes.Distinct().ToArray(),
            ReadActions = a.EngineeringQueryReadActions(),
            CanStartSuccessor = mayStart};
    }
    public Task<QualitySpecificationScopeV1> ScopeAsync(CancellationToken ct=default)=>Authority.ExecuteAsync(OperationsOwnerV1.EngineeringBaseline,"query",false,
        async(a,t)=>{_ = await Store(a,false,t);return new QualitySpecificationScopeV1(db.CurrentTenantId,a.ActorId,scope.EnvironmentId,runtime.EvidenceMode);},ct);
    public Task<EngineeringBaselineViewV1[]> ListAsync(Guid? revision=null,int page=1,CancellationToken ct=default)
    {
        if(page is <1 or >100000 || revision==Guid.Empty)throw Error("ENGINEERING_BASELINE_QUERY_INVALID",400);
        return Authority.ExecuteAsync(OperationsOwnerV1.EngineeringBaseline,"query",false,async(a,t)=>{
            var s=await Store(a,false,t);var rows=a.EngineeringBaselines(scope.EnvironmentId);if(revision!=null)rows=rows.Where(x=>x.RevisionId==revision);
            var ids=await rows.OrderBy(x=>x.Id).Skip((page-1)*20).Take(20).Select(x=>x.Id).ToArrayAsync(t);
            var result=new List<EngineeringBaselineViewV1>();foreach(var id in ids)result.Add(await View(a,s,id,t));return result.ToArray();
        },ct);
    }
    public Task<EngineeringBaselineViewV1> ReadAsync(Guid id,CancellationToken ct=default, bool requireOutputs=false)=>Authority.ExecuteAsync(OperationsOwnerV1.EngineeringBaseline,"query",false,
        async(a,t)=>{
            var view = await View(a,await Store(a,false,t),id,t);
            if (requireOutputs && view.OutputBinding == null) throw Error("REQUIRED_OUTPUT_MAPPING", 422);
            return view;
        },ct);
    public Task<EngineeringFreezeChoiceV1[]> ChoicesAsync(Guid iteration,CancellationToken ct=default)=>Authority.ExecuteAsync(OperationsOwnerV1.EngineeringBaseline,"query",false,
        async(a,t)=>{
            _ = await Store(a,false,t);
            var choices = await reviews.FreezeChoices(a, iteration, t);
            var observed = new Dictionary<EngineeringSourceRefV1, EngineeringCheckViewV1>();
            foreach (var choice in choices)
                foreach (var candidate in choice.Candidates)
                {
                    var reference = candidate.Original.Definition.SourceCheck;
                    if (!observed.ContainsKey(reference)) observed[reference] = await checks.CandidateSource(a, reference, t);
                }
            var actions = a.EngineeringQueryReadActions();
            return choices.Select(choice => choice with
            {
                ReadActions = actions,
                Candidates = choice.Candidates.Select(candidate => Preview(candidate, observed[candidate.Original.Definition.SourceCheck])).ToArray()
            }).ToArray();
        },ct);

    internal static IterationCandidateSnapshotV1 Preview(IterationCandidateSnapshotV1 candidate, EngineeringCheckViewV1 check)
    {
        var definition = candidate.Original.Definition;
        if (definition.SourceCheck != check.Reference || definition.TechnicalSourceOriginal != check.OriginalJson)
            throw Error("ENGINEERING_FREEZE_CHECK_ORIGINAL_CHANGED", 412);
        return check.Freshness == "CURRENT" ? candidate : candidate with
        {
            SourceDrift = "CHANGED",
            Findings = candidate.Findings.Concat(check.Changes).Distinct(StringComparer.Ordinal).ToArray()
        };
    }
    public Task<EngineeringFreezeResultV1> FreezeAsync(EngineeringFreezeCommandV1 input,CancellationToken ct=default)
    {
        Command(input);var c=OperationsOwnerV1.Freeze(input);var bytes=MainOwnerOperationJournalV1.Encode(c);
        var journal=new MainOwnerOperationJournalV1(db);MainOwnerOperationJournalV1.Original? original=null;
        return Authority.ExecuteAsync(OperationsOwnerV1.EngineeringBaseline,"freeze",true,async(a,t)=>{
            var s=await Store(a,true,t);if(original!=null)return await Disclose(a,s,original,c.OperationId,bytes,t);
            await a.RequireEngineeringFreeze(c.Revision.Id,t);a.AtCommit(token=>a.RequireEngineeringFreeze(c.Revision.Id,token));
            var existing=await EngineeringBaselineStoreV1.Heads(db,scope.EnvironmentId).SingleOrDefaultAsync(x=>x.CandidateId==c.EngineeringCandidate.Id
                && x.CandidateVersion==c.EngineeringCandidate.Version && x.ConfigurationId==c.Configuration.Id && x.ConfigurationVersion==c.Configuration.Version,t);
            EngineeringFreezeResultV1 result;
            if(existing!=null)
            {
                var query=await a.SourceAsync(OperationsOwnerV1.EngineeringBaseline,t);var saved=await View(query,s,existing.Id,t,false);
                if(Hash(Bytes(saved.Original.Command with{OperationId=c.OperationId,Reason=c.Reason}))!=Hash(Bytes(c)))throw Error("ENGINEERING_BASELINE_ALREADY_FROZEN",409);
                result=new(c.OperationId,saved.Reference,existing.OperationId,"ACCEPTED",saved.Original.Manifest.Digest,saved.OutputBinding?.BodyDigest,existing.IntentId);
            }
            else
            {
                var review=await reviews.FreezeSource(a,c.IterationId,c.ReviewSubmissionId,c.SourceCandidate,true,t);
                var definition=review.Candidate.Original.Definition;
                if(review.RoundId!=c.ReviewRoundId || review.Receipt.ReceiptId!=c.ApplicationReceiptId || review.Package.Digest!=c.ReviewPackageDigest
                    || definition.EngineeringRevision!=c.Revision || definition.EngineeringCandidate!=c.EngineeringCandidate || definition.SourceCheck!=c.SourceCheck)
                    throw Error("ENGINEERING_FREEZE_REVIEW_BINDING_MISMATCH",422);
                var (actual, checkOriginal) = await checks.HoldFreezeInput(a, c.SourceCheck, t);
                if(actual.Command.Revision!=c.Revision || actual.Command.Candidate!=c.EngineeringCandidate
                    || actual.Command.ExpectedEtag!=c.ExpectedEtag || actual.Input.Configuration?.Reference!=c.Configuration
                    || actual.Manifest==null || actual.Manifest.Digest!=c.TechnicalManifestDigest || definition.TechnicalSourceOriginal!=checkOriginal)
                    throw Error("ENGINEERING_FREEZE_TECHNICAL_BINDING_MISMATCH",422);
                var revisions=new EngineeringRevisionStoreV1(db);await revisions.Fence(true,t);var revision=await revisions.Read(c.Revision.Id,Revision(c.Revision.Version),t);
                if(!revision.IsCurrent || revision.Reference!=c.Revision || revision.CandidateRef!=c.EngineeringCandidate || revision.Etag!=c.ExpectedEtag)
                    throw Error("ENGINEERING_FREEZE_CANDIDATE_CHANGED",412);
                OutputRelationsVersionV1? relation=null;
                if (actual.Command.OutputRelations is { } relationRef)
                {
                    relation = (await relations.Source(a, relationRef, true, t)).Version;
                    var pins = actual.Sources.Where(pin => pin.Path == "outputRelations" && pin.Reference == relationRef).ToArray();
                    if (pins.Length != 1) throw Error("ENGINEERING_BASELINE_OUTPUT_BINDING_MISMATCH", 422);
                    using var pinned = JsonDocument.Parse(pins[0].OriginalJson);
                    if (!pinned.RootElement.TryGetProperty("versionOriginalJson", out var checkedOriginal)
                        || checkedOriginal.GetString() != relation.OriginalJson)
                        throw Error("ENGINEERING_BASELINE_OUTPUT_BINDING_MISMATCH", 422);
                }
                if(actual.PolicyBody?.EngineeringChecks == null)throw Error("ENGINEERING_CHECK_NOT_CURRENT_PASS",412);
                if(actual.PolicyBody.EngineeringChecks.Manufacturing=="INTERNAL" && relation==null)throw Error("ENGINEERING_FREEZE_OUTPUT_RELATIONS_REQUIRED",422);
                var o=new EngineeringBaselineOriginalV1(Schema,scope.EnvironmentId,db.CurrentTenantId,Guid.NewGuid(),"1",a.ActorId,DateTimeOffset.UtcNow,
                    runtime.EvidenceMode,c,revision,actual,checkOriginal,review,actual.Manifest,relation?.Reference,relation?.Original.WireOriginal,
                    relation==null?"NOT_APPLICABLE_BY_APPROVED_POLICY":"APPLIES");
                result=await s.Save(o,relation,t);
            }
            await journal.Store(Journal,Contract,c.OperationId,a.ActorId,bytes,result,[result.Baseline.Id],new{c.Reason,result.Baseline,c.SourceCandidate,c.EngineeringCandidate,c.Configuration},t);
            return result;
        },ct,actionAtFence:async t=>{original=await journal.Read(Journal,c.OperationId,t);return original==null?"freeze":"query";});
    }
    private async Task<EngineeringFreezeResultV1> Disclose(OperationsAccessV1 a,EngineeringBaselineStoreV1 s,MainOwnerOperationJournalV1.Original o,Guid id,byte[]? input,CancellationToken ct)
    {
        if(o.Actor!=a.ActorId || o.Contract!=Contract)throw Error("ORIGINAL_OPERATION_FORBIDDEN",403);
        if(o.State=="CLOSED")throw Error("ORIGINAL_OPERATION_CLOSED",409);
        if(input!=null && !MainOwnerOperationJournalV1.Matches(o,input))throw Error("ORIGINAL_OPERATION_INPUT_CONFLICT",409);
        var r=JsonSerializer.Deserialize<EngineeringFreezeResultV1>(o.Result);
        if(r==null || r.OperationId!=id || !o.Objects.SequenceEqual(new[]{r.Baseline.Id}))throw Error("ORIGINAL_OPERATION_UNAVAILABLE",503);
        if((await View(a,s,r.Baseline.Id,ct,false)).Reference!=r.Baseline)throw Error("ORIGINAL_OPERATION_UNAVAILABLE",503);return r;
    }
    private async Task<EngineeringFreezeOperationV1> Original(OperationsAccessV1 a,EngineeringBaselineStoreV1 s,Guid id,CancellationToken ct)
    {
        var o=await new MainOwnerOperationJournalV1(db).Read(Journal,id,ct);if(o==null)return new(id,"UNKNOWN");
        if(o.Actor!=a.ActorId || o.Contract!=Contract)throw Error("ORIGINAL_OPERATION_FORBIDDEN",403);
        return o.State=="CLOSED"?new(id,"CLOSED"):new(id,"COMMITTED",await Disclose(a,s,o,id,null,ct));
    }
    public Task<EngineeringFreezeOperationV1> OperationAsync(Guid id,CancellationToken ct=default)=>Authority.ExecuteAsync(OperationsOwnerV1.EngineeringBaseline,"query",false,
        async(a,t)=>await Original(a,await Store(a,false,t),id,t),ct);
    public Task<EngineeringFreezeCancelOperationV1> CancelOperationAsync(Guid id, CancellationToken ct = default)
        => Authority.ExecuteAsync<EngineeringFreezeCancelOperationV1>(OperationsOwnerV1.EngineeringBaseline, "query", false, async (a, t) =>
        {
            var store = await Store(a, false, t);
            var entry = await new MainOwnerOperationJournalV1(db).Read(CancelJournal, id, t);
            return entry == null ? new(id, "UNKNOWN") : new(id, "COMMITTED", await ReadCancellation(a, store, id, entry, null, t));
        }, ct);

    private async Task<EngineeringFreezeCancellationV1> ReadCancellation(OperationsAccessV1 access, EngineeringBaselineStoreV1 store,
        Guid id, MainOwnerOperationJournalV1.Original entry, byte[]? replayInput, CancellationToken ct)
    {
        if (entry.Actor != access.ActorId || entry.Contract != CancelJournal) throw Error("ORIGINAL_OPERATION_FORBIDDEN", 403);
        if (replayInput != null && !MainOwnerOperationJournalV1.Matches(entry, replayInput)) throw Error("ORIGINAL_OPERATION_INPUT_CONFLICT", 409);
        if (entry.State != "COMMITTED" || entry.Input == null || !MainOwnerOperationJournalV1.Matches(entry, entry.Input))
            throw Error("ORIGINAL_OPERATION_UNAVAILABLE", 503);
        var command = JsonSerializer.Deserialize<EngineeringFreezeCancelV1>(entry.Input);
        var result = JsonSerializer.Deserialize<EngineeringFreezeCancellationV1>(entry.Result);
        if (command == null || result == null || command.OperationId != id || result.OperationId != id || command.TargetOperationId != result.TargetOperationId)
            throw Error("ORIGINAL_OPERATION_UNAVAILABLE", 503);
        var target = await Original(access, store, command.TargetOperationId, ct);
        if (target.State == "UNKNOWN" || result.Outcome != target || !entry.Objects.SequenceEqual(target.Result == null ? Array.Empty<Guid>() : new[] { target.Result.Baseline.Id }))
            throw Error("ORIGINAL_OPERATION_UNAVAILABLE", 503);
        return result;
    }

    public Task<EngineeringFreezeCancellationV1> CancelAsync(EngineeringFreezeCancelV1 input,CancellationToken ct=default)
    {
        if(input==null || input.OperationId==Guid.Empty || input.TargetOperationId==Guid.Empty || input.OperationId==input.TargetOperationId || input.ExpectedState!="UNKNOWN")
            throw Error("ENGINEERING_FREEZE_CANCEL_INVALID",400);
        EngineeringRevisionValuesV1.Text(input.Reason);var c=OperationsOwnerV1.Freeze(input);var bytes=MainOwnerOperationJournalV1.Encode(c);
        var journal=new MainOwnerOperationJournalV1(db);MainOwnerOperationJournalV1.Original? original=null;
        return Authority.ExecuteAsync(OperationsOwnerV1.EngineeringBaseline,"cancel",true,async(a,t)=>{
            var s=await Store(a,true,t);var query=await a.SourceAsync(OperationsOwnerV1.EngineeringBaseline,t);
            if(original!=null)
                return await ReadCancellation(query,s,c.OperationId,original,bytes,t);
            var state=await Original(query,s,c.TargetOperationId,t);
            if(state.State=="UNKNOWN")
            {state=new(c.TargetOperationId,"CLOSED");await journal.Store(Journal,Contract,c.TargetOperationId,a.ActorId,null,state,[],new{c.OperationId,c.Reason},t);}
            var result=new EngineeringFreezeCancellationV1(c.OperationId,c.TargetOperationId,state);
            await journal.Store(CancelJournal,CancelJournal,c.OperationId,a.ActorId,bytes,result,state.Result==null?[]:[state.Result.Baseline.Id],new{c.Reason},t);return result;
        },ct,actionAtFence:async t=>{original=await journal.Read(CancelJournal,c.OperationId,t);return original==null?"cancel":"query";});
    }
    public Task<EngineeringBaselineDiffV1> DiffAsync(Guid before,Guid after,CancellationToken ct=default)=>Authority.ExecuteAsync(OperationsOwnerV1.EngineeringBaseline,"query",false,async(a,t)=>{
        // Diff compares immutable originals. It still checks every current source read right,
        // but does not need the separate, expensive current professional-qualification status.
        var s=await Store(a,false,t);var x=await View(a,s,before,t,false);var y=before==after?x:await View(a,s,after,t,false);
        if(x.Original.Command.Revision.Id!=y.Original.Command.Revision.Id)throw Error("ENGINEERING_BASELINE_DIFF_PARENT_MISMATCH",422);
        var result=new List<EngineeringWorkingChangeV1>();
        void Compare(string path,object? l,object? r){if(Hash(Bytes(l!))!=Hash(Bytes(r!)))result.Add(new(path,JsonSerializer.SerializeToElement(l,EngineeringProductStoreV1.Json),JsonSerializer.SerializeToElement(r,EngineeringProductStoreV1.Json)));}
        Compare("composition",x.Original.Revision.Draft,y.Original.Revision.Draft);Compare("manifest",x.Original.Manifest,y.Original.Manifest);
        Compare("review",x.Original.Review,y.Original.Review);Compare("outputRelations",x.Original.OutputRelationsOriginal,y.Original.OutputRelationsOriginal);
        return new EngineeringBaselineDiffV1(x.Reference,y.Reference,result.ToArray(),a.EngineeringQueryReadActions());
    },ct);
    public Task<EngineeringBaselineUsageV1[]> WhereUsedAsync(Guid id,CancellationToken ct=default)=>Authority.ExecuteAsync(OperationsOwnerV1.EngineeringBaseline,"query",false,async(a,t)=>{
        var store = await Store(a, false, t);
        await View(a, store, id, t, false);
        var successors = await store.Successors(id, t);
        var revisions = await a.SourceAsync(OperationsOwnerV1.EngineeringRevision, t);
        foreach (var revision in successors.Select(row => row.Id).Distinct())
        {
            await revisions.RequireEngineeringRevision(revision, t);
            revisions.AtCommit(token => revisions.RequireEngineeringRevision(revision, token));
        }
        var actions = a.EngineeringQueryReadActions();
        var result = new List<EngineeringBaselineUsageV1>
        {
            new("Main.Plm.EngineeringRevision.v1", "COMPLETE_FOR_NATIVE_SUCCESSORS", successors, "已核对该基线的原生后继记录。", actions)
        };
        if (store.SupportsRelease && releaseSource != null)
        {
            var links = await ReleaseRows().Where(row => row.BaselineId == id && row.Link != null)
                .OrderBy(row => row.OperationId).Take(20).ToArrayAsync(t);
            foreach (var row in links)
            {
                try
                {
                    var verified = await a.EngineeringObservation(async (reader, token) =>
                    {
                        (await reader.SourceAsync(OperationsOwnerV1.PhysicalSite, token)).RequirePhysicalSiteSourceAccess(db);
                        return await ReleaseView(reader, row, false, token);
                    }, t, mergeCheckAuthorities: true);
                    if (verified.Link is { } link)
                        result.Add(new(link.Release.Owner, "VERIFIED_RELEASE_LINK", [link.Release],
                            "REL 已核对该委托的发布关联，逐目标采用仍由消费方记录。", actions.Concat(verified.ReadActions).Distinct().ToArray()));
                }
                catch (OrderPriceCorrectionException ex) when (ex.Status is 403 or 503)
                {
                    // 此处只列可独立披露的准确关联，缺失来源由下面的覆盖状态表达。
                }
            }
        }
        result.Add(new("REL/VER/WO/SCHED", "UNKNOWN", [], "最多列出二十条已核对的发布关联。下游权威引用覆盖尚待确认。", actions));
        return result.ToArray();
    },ct);
}
