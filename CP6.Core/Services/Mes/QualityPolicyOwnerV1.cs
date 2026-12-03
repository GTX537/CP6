using System.Data;
using System.Data.Common;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Mes.QualityPolicyRules;

namespace CP6.Core.Services.Mes;

public sealed partial class QualityPolicyOwnerV1(CP6Context db, OperationsOwnerV1 owner, ScopeAuthorizationFenceV1 fence,
    QualitySpecificationRuntimeV1 runtime, QualitySpecificationAuthorityService specifications,
    EngineeringBaselineOwnerV1 baselines, ReleaseUseAuthorizationService releases, ControlledDocumentOwnerV1 documents, TimeProvider? time = null,
    IEnumerable<IQualityTechnicalNaSourceV1>? technicalAuthorities = null,IEnumerable<IQualityPolicyPopulationSourceV1>? populationSources = null,
    IEnumerable<IQualityPolicyEvidenceSourceV1>? evidenceSources = null,
    IEnumerable<IQualityFamilyChangeSourceV1>? familySources = null,
    IEnumerable<IQualityConsumerResultSourceV1>? consumerResults = null, DeviationClaimService? deviationClaims = null)
{
    private readonly TimeProvider clock = time ?? TimeProvider.System;
    private readonly IQualityTechnicalNaSourceV1[] naReaders = technicalAuthorities?.ToArray() ?? [];
    private readonly IQualityPolicyPopulationSourceV1[] populations = populationSources?.ToArray() ?? [];
    private readonly IQualityPolicyEvidenceSourceV1[] evidenceReaders = evidenceSources?.ToArray() ?? [];
    private readonly IQualityFamilyChangeSourceV1[] familyWriters = familySources?.ToArray() ?? [];
    private readonly IQualityConsumerResultSourceV1[] resultReaders = consumerResults?.ToArray() ?? [];
    private QualityCurrentStoreV1 CurrentStore() => new(db,fence.EnvironmentId,runtime.EvidenceMode);
    private const string Contract = "Main.Quality.Policy.commands.v1";
    private static OrderPriceCorrectionException Hidden() => Error("NOT_FOUND_OR_NOT_VISIBLE",404);
    private QualityPolicyStoreV1 Store() => new(db,fence.EnvironmentId,runtime.EvidenceMode);
    private string Journal(Guid actor) => $"{Contract}/{fence.EnvironmentId:D}/{runtime.EvidenceMode}/{actor:D}";

    private async Task<T> Run<T>(bool write, Func<OperationsAccessV1,QualityPolicyStoreV1,CancellationToken,Task<T>> body,
        CancellationToken ct)
    {
        if (!owner.Owns(db) || !fence.Owns(db) || !specifications.Owns(db) || !baselines.Owns(db) ||
            !db.Database.IsNpgsql() || db.Database.CurrentTransaction != null || db.ChangeTracker.HasChanges() ||
            System.Transactions.Transaction.Current != null || runtime.EvidenceMode is not ("DEMO" or "REAL"))
            throw Error("QUALITY_POLICY_CONTEXT_UNAVAILABLE",503);
        async Task<T> Execute()
        {
            var committing = false;
            try
            {
                await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
                var lease = await fence.AcquireAsync(ct);
                await EngineeringBaselineSourceFenceV1.Begin(db,ct);
                var reader = await owner.AuthorityAsync(OperationsOwnerV1.Quality,"query",ct);
                var access = new OperationsAccessV1(db,owner,reader);
                var result = await body(access,Store(),ct);
                await owner.ValidateFinalAuthorityAsync(access,access.ActorId,ct);
                await fence.ValidateAsync(lease,ct);
                ct.ThrowIfCancellationRequested();
                committing = true;
                await tx.CommitAsync(ct);
                return result;
            }
            catch (OrderPriceCorrectionException e) when (!write && e.Status is 403 or 404) { throw Hidden(); }
            catch (ScopeAuthorizationExceptionV1 e) { throw !write && e.Status is 403 or 404 ? Hidden() : Error(e.Message,e.Status); }
            catch (Exception e) when (e is DbException or DbUpdateException or TimeoutException or CurrentPermissionUnavailableException
                || committing && write)
            {
                throw new OrderPriceCorrectionException(committing && write ? "OPERATIONS_OUTCOME_UNKNOWN" : "AUTHORITY_FENCE_UNAVAILABLE",503,e);
            }
        }
        return write ? await EngineeringIterationService.RetrySerialization(Execute,ct) : await Execute();
    }

    private async Task<IQueryable<QualityPolicyStoreV1.Row>> Visible(OperationsAccessV1 a, QualityPolicyStoreV1 store, CancellationToken ct)
    {
        var source = await a.SourceAsync(OperationsOwnerV1.QualitySpecification,ct);
        var specs = source.QualitySpecifications(fence.EnvironmentId);
        var rows = store.Heads().Where(r => specs.Any(s => s.Id == r.Specification));
        var scope = a.Authorities.First(x => x.Resource == OperationsOwnerV1.Quality && x.Action == "query");
        if (scope.Scope == 1) return rows.Where(r => r.Creator == a.ActorId);
        if (scope.Scope != 5)
        {
            var allowed = StandaloneDepartmentScopeV1.Objects(db,scope,OperationsOwnerV1.EngineeringProduct);
            rows = rows.Where(r => specs.Any(s => s.Id == r.Specification && allowed.Contains(s.ProductId)));
        }
        return rows;
    }

    private async Task<QualityPolicyViewV1> Read(OperationsAccessV1 a, QualityPolicyStoreV1 store, Guid id, int version,
        long? revision, CancellationToken ct)
    {
        var visible = await Visible(a,store,ct);
        var head = await visible.SingleOrDefaultAsync(r => r.Id == id && r.Version == version,ct) ?? throw Hidden();
        var row = revision == null || revision == head.Revision ? head : await store.Exact(id,version,revision.Value,ct) ?? throw Hidden();
        var view = QualityPolicyStoreV1.View(row,await store.Catalog(ct));
        foreach (var binding in view.Original.Input.Bindings) await Requirements(a,store,binding,false,ct);
        await ReadProfessionalTerms(a,store,view.Original.Input,ct);
        return view;
    }

    private async Task<QualityPolicyViewV1> Linked(OperationsAccessV1 a, QualityPolicyStoreV1 store, QualityPolicyRefV1 r,
        string kind, CancellationToken ct)
    {
        var view = await Read(a,store,r.Id,r.Version,null,ct);
        if (r != view.Reference || view.Original.Kind != kind || view.Original.State != (kind == "PLAN" ? "FROZEN" : "APPROVED"))
            throw Error(kind == "PLAN" ? "PLAN_NOT_FROZEN" : "GROUND_NOT_APPROVED");
        return view;
    }

    public Task<QualityPolicyViewV1> ReadAsync(Guid id,int version,long? revision,CancellationToken ct) =>
        Run(false,(a,s,t) => Read(a,s,id,version,revision,t),ct);

    public sealed record Validation(QualityPolicyRefV1 Reference,QualityPolicyExpectedV1 Expected,bool Complete,string? Reason);
    public Task<Validation> ValidateAsync(Guid id,int version,CancellationToken ct) => Run(false,async (access,store,t) =>
    {
        var view=await Read(access,store,id,version,null,t);
        try { await Qualify(access,store,view.Original.Kind,view.Original.Input,t); }
        catch (OrderPriceCorrectionException error) when (error.Status is 409 or 412 or 422)
        { return new Validation(view.Reference,view.Expected,false,error.Message); }
        return new Validation(view.Reference,view.Expected,true,null);
    },ct);

    public Task<QualityPolicyViewV1[]> ListAsync(Guid specification,int page,CancellationToken ct) => Run(false,async (a,s,t) =>
    {
        if (page is < 1 or > 100000) throw Error("QAP_PAGE_INVALID",400);
        var source = await a.SourceAsync(OperationsOwnerV1.QualitySpecification,t);
        await source.RequireQualitySpecification(fence.EnvironmentId,specification,t);
        var rows = await (await Visible(a,s,t)).Where(r => r.Specification == specification)
            .OrderBy(r => r.Id).ThenBy(r => r.Version).Skip((page-1)*50).Take(50).ToArrayAsync(t);
        var result = new List<QualityPolicyViewV1>();
        foreach (var row in rows)
            result.Add(await Read(a,s,row.Id,row.Version,null,t));
        return result.ToArray();
    },ct);

    public sealed record Context(Guid EnvironmentId,Guid TenantId,Guid ActorId,string EvidenceMode,long Catalog);
    public Task<Context> ContextAsync(CancellationToken ct) => Run(false,async (a,s,t) =>
    {
        var source = await a.SourceAsync(OperationsOwnerV1.QualitySpecification,t);
        if (!await source.QualitySpecifications(fence.EnvironmentId).AnyAsync(t)) throw Hidden();
        return new Context(fence.EnvironmentId,db.CurrentTenantId,a.ActorId,runtime.EvidenceMode,await s.Catalog(t));
    },ct);

    private async Task<QualityPolicyReceiptV1> Disclose(OperationsAccessV1 a,QualityPolicyStoreV1 store,
        Guid id,int version,Guid operation,MainOwnerOperationJournalV1.Original? original,byte[]? input,CancellationToken ct,
        QualityPolicyViewV1? current=null)
    {
        if (original?.Actor != a.ActorId || original.Contract != Contract || original.State != "COMMITTED")
            throw Hidden();
        var receipt = JsonSerializer.Deserialize<QualityPolicyReceiptV1>(original.Result) ?? throw Error("QAP_ORIGINAL_UNAVAILABLE",503);
        var reference = receipt.Reference;
        if (receipt.OperationId != operation || !original.Objects.SequenceEqual([reference.Id])) throw Error("QAP_ORIGINAL_UNAVAILABLE",503);
        if (reference.Id != id || reference.Version != version) throw Hidden();
        QualityPolicyViewV1 view;
        try
        {
            current ??= await Read(a,store,id,version,null,ct);
            view = current.Reference.Revision == reference.Revision ? current : await Read(a,store,id,version,reference.Revision,ct);
        }
        catch (OrderPriceCorrectionException e) when (e.Status is 403 or 404 or 412) { throw Hidden(); }
        catch (ScopeAuthorizationExceptionV1 e) when (e.Status is 403 or 404) { throw Hidden(); }
        if (view.Reference != reference || view.Original.OperationId != operation) throw Error("QAP_ORIGINAL_UNAVAILABLE",503);
        if (input != null && !MainOwnerOperationJournalV1.Matches(original,input)) throw Error("SAME_KEY_DIFFERENT_PAYLOAD",409);
        return receipt;
    }

    public Task<QualityPolicyReceiptV1> OperationAsync(Guid id,int version,Guid operation,CancellationToken ct) => Run(false,async (a,s,t) =>
    {
        // 先走普通对象读权，再取该主体的原操作。空范围及无记录均返回相同的隐藏响应。
        var current = await Read(a,s,id,version,null,t);
        var original = await new MainOwnerOperationJournalV1(db).Read(Journal(a.ActorId),operation,t);
        return await Disclose(a,s,id,version,operation,original,null,t,current);
    },ct);

    private static string Permission(string action,string kind) => action switch
    {
        "CREATE" or "REVISE" or "SUBMIT" => "policy-draft",
        "APPROVE" or "RETURN" => kind == "GROUND" ? "ground-approve" : kind == "PLAN" ? "plan-approve" : "policy-approve",
        "FREEZE" or "ACTIVATE" or "SUSPEND" or "RESUME" or "WITHDRAW" => "policy-control",
        _ => throw Error("QAP_COMMAND_INVALID",400)
    };

    public Task<QualityPolicyReceiptV1> CommandAsync(QualityPolicyCommandV1 command,CancellationToken ct)
    {
        if (command == null || command.OperationId == Guid.Empty || command.ObjectId == Guid.Empty || command.Version < 1 ||
            command.Kind is not ("PLAN" or "GROUND" or "POLICY") || command.Expected == null ||
            !EngineeringProductValuesV1.ValidText(command.Reason,2000,true)) throw Error("QAP_COMMAND_INVALID",400);
        var c = OperationsOwnerV1.Freeze(command);
        var action = Permission(c.Action,c.Kind);
        if (c.Action is "CREATE" or "REVISE") Input(c.Kind,c.Input);
        else if (c.Input != null) throw Error("QAP_COMMAND_INVALID",400);
        var bytes = MainOwnerOperationJournalV1.Encode(c);
        return Run(true,async (a,store,t) =>
        {
            var journal = new MainOwnerOperationJournalV1(db);
            var space = Journal(a.ActorId);
            var original = await journal.Read(space,c.OperationId,t);
            if (original != null) return await Disclose(a,store,c.ObjectId,c.Version,c.OperationId,original,bytes,t);
            var writer = await a.ActionAsync(OperationsOwnerV1.Quality,action,t);
            var spec = await a.SourceAsync(OperationsOwnerV1.QualitySpecification,t);
            spec.RequireQualitySpecificationFields(true);
            QualityPolicyViewV1? previous = null;
            if (c.Action != "CREATE") previous = await Read(a,store,c.ObjectId,c.Version,null,t);
            if (previous != null && previous.Original.Kind != c.Kind) throw Error("SUBJECT_MISMATCH",409);
            var input = c.Input ?? previous!.Original.Input;
            if (previous != null && previous.Original.Input.Bindings[0].Specification.Id != input.Bindings[0].Specification.Id)
                throw Error("SUBJECT_MISMATCH",409);
            foreach (var b in input.Bindings)
            {
                await spec.RequireQualitySpecification(fence.EnvironmentId,b.Specification.Id,t);
                var authority = writer.Authorities.Single(x => x.Resource == OperationsOwnerV1.Quality && x.Action == action);
                if (authority.Scope == 1 && previous != null && previous.Original.Creator != a.ActorId ||
                    authority.Scope is 2 or 3 or 4 && !await StandaloneDepartmentScopeV1.Objects(db,authority,OperationsOwnerV1.EngineeringProduct)
                        .ContainsAsync(b.Scope.Product.Id,t)) throw Error("OBJECT_FORBIDDEN",403);
                if (c.Input != null) await Requirements(a,store,b,false,t);
            }
            if (c.Input!=null) await ReadProfessionalTerms(a,store,input,t);
            if (c.Action is "SUBMIT" or "APPROVE" or "ACTIVATE" or "FREEZE" or "RESUME") await Qualify(a,store,c.Kind,input,t);
            await store.Lock(true,t);
            var replay = await journal.Read(space,c.OperationId,t);
            if (replay != null) return await Disclose(a,store,c.ObjectId,c.Version,c.OperationId,replay,bytes,t);
            var head = await store.Heads().SingleOrDefaultAsync(r => r.Id == c.ObjectId && r.Version == c.Version,t);
            var catalog = await store.Catalog(t);
            if (head?.Revision != previous?.Original.Revision || c.Expected != new QualityPolicyExpectedV1(
                previous?.Original.Draft ?? 0,previous?.Original.Control ?? 0,catalog)) throw Error("EXPECTED_MISMATCH",409);
            var before = previous?.Original;
            var previousRef = before?.Previous ?? c.Previous;
            if (c.Action == "CREATE") await CheckPredecessor(a,store,c,ct);
            else if (c.Previous != null) throw Error("QAP_COMMAND_INVALID",400);
            var inheritedControl = c.Action == "CREATE" && previousRef != null
                ? (await Read(a,store,previousRef.Id,previousRef.Version,null,t)).Original.Control : 0;
            var value = Transition(c,before,input,previousRef,catalog,inheritedControl,a,clock.GetUtcNow());
            if (value.Kind == "POLICY" && value.State == "ACTIVE")
                value = await Activate(a,store,value,c.Action == "ACTIVATE",space,t);
            var reference = await store.Append(value,space,t);
            var receipt = new QualityPolicyReceiptV1(c.OperationId,c.Action,reference,value.State,value.Draft,value.Control,value.Catalog);
            await journal.Store(space,Contract,c.OperationId,a.ActorId,bytes,receipt,[value.Id],
                new { c.Action,c.Kind,c.Reason,reference,fence.EnvironmentId,runtime.EvidenceMode },t);
            return receipt;
        },ct);
    }

    private async Task CheckPredecessor(OperationsAccessV1 a,QualityPolicyStoreV1 store,QualityPolicyCommandV1 c,CancellationToken ct)
    {
        if (c.Version == 1)
        {
            if (c.Previous != null) throw Error("SUBJECT_MISMATCH",409);
            return;
        }
        if (c.Previous is not { } p || p.Id != c.ObjectId || p.Version != c.Version-1) throw Error("SUBJECT_MISMATCH",409);
        var old = await Read(a,store,p.Id,p.Version,null,ct);
        if (old.Reference != p || old.Original.Kind != c.Kind || old.Original.Approval == null)
            throw Error("SUBJECT_MISMATCH",409);
    }

    private async Task<QualityPolicySnapshotV1> Activate(OperationsAccessV1 a,QualityPolicyStoreV1 store,QualityPolicySnapshotV1 value,
        bool firstActivation,string journal,CancellationToken ct)
    {
        // 全目录在决定锁内比较。范围过滤或分页只用于页面显示。
        if (firstActivation && value.Previous is { } predecessor)
        {
            var before = await Read(a,store,predecessor.Id,predecessor.Version,null,ct);
            if (before.Reference != predecessor) throw Error("EXPECTED_MISMATCH",409);
        }
        foreach (var row in await store.Heads().Where(r => r.Kind == "POLICY" && r.State == "ACTIVE").ToArrayAsync(ct))
        {
            var old = QualityPolicyStoreV1.View(row,value.Catalog);
            if (old.Reference == value.Previous)
            {
                await Read(a,store,row.Id,row.Version,null,ct);
                await store.Append(old.Original with { Revision=row.Revision+1, Control=old.Original.Control+1, State="SUSPENDED",
                    Catalog=value.Catalog,OperationId=value.OperationId,Actor=value.Actor,RecordedAt=value.RecordedAt,Reason="后继策略已启用" },journal,ct);
                value = value with { Control=old.Original.Control+2 };
            }
            else if (row.Id == value.Id || old.Original.Input.Bindings.Any(x => value.Input.Bindings.Any(y => Intersects(x,y))))
                throw Error("RULE_OVERLAP",409);
        }
        return value;
    }

    private QualityPolicySnapshotV1 Transition(QualityPolicyCommandV1 c,QualityPolicySnapshotV1? old,
        QualityPolicyInputV1 input,QualityPolicyRefV1? previous,long catalog,long inheritedControl,OperationsAccessV1 access,DateTimeOffset now)
    {
        var actor = access.ActorId;
        var state = old?.State;
        var next = (c.Action,state,c.Kind) switch
        {
            ("CREATE",null,_) or ("REVISE","DRAFT" or "RETURNED",_) => "DRAFT",
            ("SUBMIT","DRAFT" or "RETURNED","PLAN" or "POLICY") => "IN_REVIEW",
            ("RETURN","IN_REVIEW","PLAN" or "POLICY") => "RETURNED",
            ("APPROVE","IN_REVIEW","PLAN" or "POLICY") or ("APPROVE","DRAFT","GROUND") => "APPROVED",
            ("FREEZE","APPROVED","PLAN") => "FROZEN",
            ("ACTIVATE","APPROVED","POLICY") or ("RESUME","SUSPENDED","POLICY") => "ACTIVE",
            ("SUSPEND","ACTIVE" or "FROZEN",_) => "SUSPENDED",
            ("WITHDRAW","APPROVED" or "FROZEN" or "ACTIVE" or "SUSPENDED",_) => "WITHDRAWN",
            _ => throw Error(state is "FROZEN" or "WITHDRAWN" ? "IMMUTABLE_VERSION" : "QAP_STATE_INVALID",409)
        };
        var draft = old?.Draft ?? 0; var control = old?.Control ?? inheritedControl;
        var author = old?.Author ?? actor;
        var packet = old?.Packet; var approval = old?.Approval;
        if (next == "DRAFT" || next == "RETURNED")
        {
            draft++; packet=null; approval=null;
            if (next == "DRAFT") author=actor;
        }
        var hash = Digest(input);
        if (next == "IN_REVIEW") packet = new(Guid.NewGuid(),author,actor,hash,draft);
        if (c.Action is "APPROVE" or "RETURN")
        {
            if (actor == author || actor == old?.Packet?.SubmittedBy) throw Error("INDEPENDENT_APPROVAL_REQUIRED",403);
            if (c.Kind != "GROUND" && (c.ReviewPacketId == null || old?.Packet?.Id != c.ReviewPacketId ||
                old.Packet.InputDigest != hash || old.Packet.DraftRevision != old.Draft)) throw Error("SUBJECT_MISMATCH",409);
            if (c.Kind == "GROUND" && c.ReviewPacketId != null) throw Error("SUBJECT_MISMATCH",409);
            if (next == "APPROVED") approval = new(Guid.NewGuid(),actor,access.Authorities.Single(x =>
                x.Resource == OperationsOwnerV1.Quality && x.Action == Permission(c.Action,c.Kind)).Source.SourcePermissionVersion,c.ReviewPacketId,hash,now);
        }
        else if (c.ReviewPacketId != null) throw Error("SUBJECT_MISMATCH",409);
        if (next is "FROZEN" or "ACTIVE" or "SUSPENDED" or "WITHDRAWN" || next == "APPROVED" && c.Kind == "GROUND")
        { control++; catalog++; }
        return new(c.ObjectId,c.Version,(old?.Revision ?? 0)+1,c.Kind,next,draft,control,catalog,old?.Creator ?? actor,author,
            input,previous,packet,approval,c.OperationId,actor,c.Reason,now,db.CurrentTenantId,fence.EnvironmentId,runtime.EvidenceMode);
    }
}
