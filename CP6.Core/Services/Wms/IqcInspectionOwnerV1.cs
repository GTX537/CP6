using System.Data;
using System.Globalization;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using static CP6.Core.Services.Mes.QualityPolicyRules;

namespace CP6.Core.Services.Wms;

public sealed partial class IqcInspectionOwnerV1
{
    internal const string Protocol = "Main.Wms.Iqc.Purchase.v1";
    private const string Resource = OperationsOwnerV1.InboundQc;
    private readonly CP6Context db;
    private readonly OperationsOwnerV1 owner;
    private readonly ScopeAuthorizationFenceV1 scope;
    private readonly GoodsReceiptProviderV1 purchase;
    private readonly InboundReceiptProtocolV1 inbound;
    private readonly QualityPolicyOwnerV1 quality;
    private readonly IIqcProfessionalSourceV1? professional;

    internal IqcInspectionOwnerV1(CP6Context db, OperationsOwnerV1 owner, ScopeAuthorizationFenceV1 scope,
        GoodsReceiptProviderV1 purchase, InboundReceiptProtocolV1 inbound, QualityPolicyOwnerV1 quality,
        IIqcProfessionalSourceV1? professional)
    {
        this.db = db;
        this.owner = owner;
        this.scope = scope;
        this.purchase = purchase;
        this.inbound = inbound;
        this.quality = quality;
        this.professional = professional;
    }

    public static void Register(IServiceCollection services)
    {
        services.AddScoped<IQualityConsumerResultSourceV1, IqcQualityResultReaderV1>();
        services.AddScoped<IQualityConsumerResultSourceV1, StockIqcResultSourceV1>();
        services.AddScoped<StockIqcApplicationV1>();
        services.AddScoped(sp => new StockKernel.StockIqcUseV1(sp.GetRequiredService<CP6Context>(),
            sp.GetRequiredService<ScopeAuthorizationFenceV1>(), sp.GetRequiredService<IqcInspectionOwnerV1>(),
            sp.GetService<StockKernel.IStockNonQualityRestrictionsV1>()));
        services.AddScoped(sp => new IqcInspectionOwnerV1(sp.GetRequiredService<CP6Context>(),
            sp.GetRequiredService<OperationsOwnerV1>(), sp.GetRequiredService<ScopeAuthorizationFenceV1>(),
            sp.GetRequiredService<GoodsReceiptProviderV1>(),
            ((InboundService)sp.GetRequiredService<IInboundService>()).ReceiptProtocol,
            sp.GetRequiredService<QualityPolicyOwnerV1>(), sp.GetServices<IIqcProfessionalSourceV1>().SingleOrDefault()));
    }

    private IqcInspectionStoreV1 Store => new(db, scope.EnvironmentId);
    private MainOwnerOperationJournalV1 Journal => new(db);
    internal static string JournalOwner(Guid actor) => $"{Protocol}/{actor:D}";

    public Task<IqcTaskReceiptV1> RegisterAsync(Guid key, IqcRegistrationV1 input, CancellationToken ct)
    {
        if (input.ReceiptId == Guid.Empty || input.PartId == Guid.Empty || input.Source == null ||
            string.IsNullOrEmpty(input.ScopeTag)) throw Invalid("IQC_REGISTRATION_INVALID", 400);
        if (GoodsReceiptProviderV1.CanonicalPurchaseSource(input.Source) is { } normalized) input = input with { Source = normalized };
        return Execute(key, "REGISTER", input, null, null, "add", async (reader, query, lease, bytes, token) =>
        {
            var held = await Hold(reader, lease, input.ReceiptId, input.PartId, token);
            if (!GoodsReceiptProviderV1.MatchesPurchaseSource(held.Leaf.Part.Source, input.Source)) throw Hidden();
            // 先经过现行 GR、IN 和 IQC 读门，再判断版本及可重用的义务。
            var prior = await Store.LeafAsync(input.ReceiptId, input.PartId, token);
            if (prior != null)
            {
                var task = TaskFrom(prior);
                RequireTaskScope(query, task, (await Store.Read(task, token)).Assignee);
            }
            if (!string.Equals(input.ScopeTag, held.Leaf.ScopeTag, StringComparison.Ordinal))
                throw Invalid("IQC_SOURCE_SCOPE_CHANGED", 412);
            IqcObservationProgramV1? program = null;
            var context = await Enlist(reader, held, prior == null, async (policy, t) =>
            {
                if (policy.Mode == "REQUIRED")
                {
                    if (held.Leaf.Amount.Quality != "PENDING") throw Invalid("IQC_RECEIPT_QUALITY_SCOPE_CHANGED", 409);
                    program = await HoldProgram(reader, held, policy, t);
                }
            }, token);
            await Store.HoldTask(input.PartId, token);
            var current = await Store.LeafAsync(input.ReceiptId, input.PartId, token);
            if (current != null)
            {
                var task = TaskFrom(current);
                var state = await Store.Read(task, token);
                RequireTaskScope(query, task, state.Assignee);
                RequireCurrent(task, held, context, program);
                return await Save(key, "REGISTER", reader, bytes, task, new(task, []), "CREATED", token);
            }
            if (context.Selection.Resolution.Mode != "REQUIRED" || context.Selection.Context is not { } taskContext ||
                string.IsNullOrEmpty(taskContext.FamilyId) || program == null)
                throw Invalid(context.Selection.Resolution.Reason ?? "IQC_INSPECTION_NOT_REQUIRED");
            var slots = IqcObservationStateV1.CreateSlots(program, context.Selection.Resolution, taskContext);
            var created = new IqcFrozenTaskV1(Guid.NewGuid(), reader.ActorId, input.ReceiptId, input.PartId, scope.EnvironmentId,
                held.Leaf.Part.Source, held.Leaf.Site, held.Leaf.Part.Quantity, held.Leaf.Part.Unit, held.Leaf.ScopeTag,
                held.StockOperation, held.StockRoot.RootId, held.InboundRequest, taskContext, context.Selection.Resolution, program, slots);
            var effect = new QualityEffectIdentityV1(Protocol, key.ToString("D"), "TASK_CONTEXT_BIND",
                created.Source, created.Part.ToString("D"));
            var guard = await quality.BeginPurchaseTaskBindingAsync(reader, context, effect, MainOwnerOperationJournalV1.Digest(bytes), token);
            await Store.AppendTask(created, token);
            var result = await Save(key, "REGISTER", reader, bytes, created, new(created, []), "CREATED", token);
            _ = await quality.RecordUseAsync(db, reader, guard, token);
            return result;
        }, ct);
    }

    public Task<IqcTaskViewV1> ReadAsync(Guid task, CancellationToken ct) => ReadHistory(async (reader, gate, token) =>
    {
        var original = await DisclosedTask(reader, gate, task, token);
        var state = await Store.Read(original, token);
        var view = await View(reader, original, state, token);
        if (state.Submission == null) return view;
        var decisions = await ReadDispositionHistory(reader, original, token);
        return decisions.Current == null ? view : view with { ExecutionState = "DISPOSITION_RECORDED" };
    }, ct);

    public Task<IqcTaskReceiptV1> QueryAsync(Guid key, CancellationToken ct) =>
        ReadHistory((reader, gate, token) => Original(key, reader, gate, null, token), ct);

    private async Task<IqcTaskReceiptV1> Original(Guid key, OperationsAccessV1 reader, OperationsOwnerV1.Authority gate,
        byte[]? input, CancellationToken ct)
    {
        RequireTaskScope(gate);
        var saved = await Journal.ReadCommitted(JournalOwner(reader.ActorId), key, ct) ?? throw Hidden();
        if (saved.Actor != reader.ActorId || saved.Contract != Protocol || saved.State != "COMMITTED" ||
            saved.Objects is not [var taskId] || saved.Input == null || saved.Digest != MainOwnerOperationJournalV1.Digest(saved.Input))
            throw Hidden();
        var task = await DisclosedTask(reader, gate, taskId, ct);
        var receipt = JsonSerializer.Deserialize<IqcTaskReceiptV1>(saved.Result) ?? throw Hidden();
        if (receipt.RequestKey != key || receipt.TaskId != task.Id || receipt.ReceiptId != task.Receipt || receipt.PartId != task.Part ||
            receipt.Revision <= 0) throw Hidden();
        // 当前专业原件读门与普通历史详情一致，冲突检查在输出授权之后。
        var state = await Store.Read(task, ct, receipt.Revision);
        _ = await View(reader, task, state, ct);
        if (state.Revision != receipt.Revision || state.Snapshot().Digest != receipt.ObservationSnapshotRef) throw Hidden();
        if (receipt.Action == "SUBMIT" && (receipt.Submission == null || state.Submission == null ||
            IqcEvidenceV1.Digest(receipt.Submission) != IqcEvidenceV1.Digest(state.Submission))) throw Hidden();
        if (receipt.Disposition is { } detail)
        {
            var history = await ReadDispositionHistory(reader, task, ct, detail.Revision);
            if (history.Latest is not { } item || item.Actor != reader.ActorId ||
                (item.State == "WITHDRAWN" ? "DECIDED" : item.State) != receipt.State ||
                Detail(item) != detail) throw Hidden();
        }
        if (input != null && !MainOwnerOperationJournalV1.Matches(saved, input)) throw Invalid("IQC_COMMAND_CONFLICT", 409);
        return receipt;
    }

    private async Task<T> ReadHistory<T>(Func<OperationsAccessV1, OperationsOwnerV1.Authority, CancellationToken, Task<T>> read,
        CancellationToken ct)
    {
        RequireContext();
        for (var attempt = 1; ; attempt++)
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            await OperationsOwnerV1.HoldReadAuthorityFenceAsync(db, ct);
            var gate = await owner.AuthorityAsync(Resource, "query", ct);
            var reader = new OperationsAccessV1(db, owner, gate);
            var result = await read(reader, gate, ct);
            await owner.ValidateFinalAuthorityAsync(reader, reader.ActorId, ct);
            await transaction.CommitAsync(ct);
            return result;
        }
        catch (Exception error) when (error.GetBaseException() is PostgresException { SqlState: "40001" or "40P01" })
        {
            ct.ThrowIfCancellationRequested();
            if (attempt >= 3) throw Invalid("TECHNICAL_RETRY", 503, error);
        }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.InsufficientPrivilege) { throw Hidden(); }
        catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404) { throw Hidden(); }
    }

    private async Task<IqcFrozenTaskV1> DisclosedTask(OperationsAccessV1 reader, OperationsOwnerV1.Authority gate, Guid id,
        CancellationToken ct)
    {
        RequireTaskScope(gate);
        var task = TaskFrom(await Store.TaskAsync(id, ct) ?? throw Hidden());
        RequireTaskScope(gate, task, (await Store.Read(task, ct)).Assignee);
        var source = await purchase.ReadReceiptHistoryWithinOwnerAsync(reader, task.Receipt, ct);
        var leaf = source.Parts.SingleOrDefault(p => p.Id == task.Part);
        if (task.Id != id || leaf == null || !GoodsReceiptProviderV1.MatchesPurchaseSource(leaf.Source, task.Source))
            throw Hidden();
        return task;
    }

    internal static EngineeringSourceRefV1[] TaskEvidence(IqcFrozenTaskV1 task, IqcObservationStateV1 state,
        IqcObservationSnapshotV1 snapshot) => task.Context.PopulationEvidence.Append(task.Program.Reference)
            .Concat(task.Program.Requirements.SelectMany(r => new[] { r.Method, r.Standard, r.Retest?.Reference, r.PointTemplate }
                .OfType<EngineeringSourceRefV1>().Concat((r.ApprovedPoints ?? []).Select(p => p.Evidence))))
            .Concat(snapshot.SlotEntries.SelectMany(s => s.Sample == null ? [] : new[] { s.Sample.Scan, s.Sample.Location }))
            .Concat(snapshot.SlotEntries.SelectMany(s => s.History).SelectMany(m => MeasurementEvidence(m.Original).Append(m.Qualification)))
            .Concat(snapshot.SlotEntries.SelectMany(s => s.Reviews).Select(r => r.Qualification))
            .Concat(snapshot.Episodes.Select(e => e.Approval))
            .Concat(snapshot.Rulings.SelectMany(r => new[] { r.Approval, r.InvalidityProof }.OfType<EngineeringSourceRefV1>()))
            .Concat(state.Transitions.SelectMany(t => t.Authorities))
        .Concat(task.Cycle is { } cycle ? [cycle.Authority, cycle.Rule] : Array.Empty<EngineeringSourceRefV1>())
            .Distinct().ToArray();

    private async Task<IqcTaskViewV1> View(OperationsAccessV1 reader, IqcFrozenTaskV1 task, IqcObservationStateV1 state,
        CancellationToken ct)
    {
        var snapshot = state.Snapshot();
        if (task.Cycle is { } cycle)
        {
            var prior = TaskFrom(await Store.TaskAsync(cycle.Approval.TaskId, ct) ?? throw Hidden());
            var gate = await owner.AuthorityAsync(Resource, "query", ct);
            if (gate.Actor.UserId != reader.ActorId) throw Hidden();
            RequireTaskScope(gate, prior, (await Store.Read(prior, ct)).Assignee);
            var approved = await Reassessments.Read(prior.Id, cycle.Approval.Revision, ct) ?? throw Hidden();
            if (approved.Receipt != cycle.Approval || approved.Authority != cycle.Authority ||
                approved.Basis.ReuseRule != cycle.Rule) throw Hidden();
            await RequireVersionReader(reader, prior, approved, ct);
        }
        var evidence = TaskEvidence(task, state, snapshot);
        if (professional == null || !await professional.CanReadAsync(db, reader.ActorId, task.Environment, evidence, ct))
            throw Hidden();
        return new(task.Id, task.Receipt, task.Part, task.Source, task.Site, task.Quantity, task.Unit,
            task.StockOperation, task.StockRoot, Tag(task, state), task.Program, task.Context, snapshot, state.Submission,
            state.Revision, state.ExecutionState, state.Assignee, state.Transitions);
    }

    private async Task<IqcTaskReceiptV1> Execute<T>(Guid key, string action, T input, Guid? task, string? tag, string permission,
        Func<OperationsAccessV1, OperationsOwnerV1.Authority, ScopeAuthorizationLeaseV1, byte[], CancellationToken, Task<IqcTaskReceiptV1>> apply,
        CancellationToken ct)
    {
        RequireContext();
        if (key == Guid.Empty) throw Invalid("IQC_REQUEST_KEY_REQUIRED", 400);
        var bytes = IqcEvidenceV1.Encode(new { action, task, tag, input });
        var subject = await owner.CurrentSubjectAsync(ct);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                // 库存先提交时，独立历史门等待授权围栏也可能收到 40001。整笔重试仍先查原键。
                try { return await ReadHistory((reader, gate, t) => Original(key, reader, gate, bytes, t), ct); }
                catch (OrderPriceCorrectionException error) when (error.Status == 404) { }
                await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
                var lease = await scope.AcquireAsync(ct);
                var gate = await owner.AuthorityAsync(Resource, "query", ct);
                RequireTaskScope(gate);
                if (gate.Actor.UserId != subject) throw Hidden();
                var reader = new OperationsAccessV1(db, owner, gate);
                if (await Journal.Read(JournalOwner(subject), key, ct) != null)
                {
                    await tx.RollbackAsync(ct);
                }
                else
                {
                    _ = await reader.ActionAsync(Resource, permission, ct);
                    reader.AtCommit(t => scope.ValidateAsync(lease, t));
                    var result = await apply(reader, gate, lease, bytes, ct);
                    await owner.ValidateFinalAuthorityAsync(reader, subject, ct);
                    if (task is { } id && TaskFrom(await Store.TaskAsync(id, ct) ?? throw Hidden()).Cycle is { } cycle)
                        await IqcCycleStoreV1.CheckTime(db, cycle, ct);
                    ct.ThrowIfCancellationRequested();
                    try { await tx.CommitAsync(ct); }
                    catch (Exception error) when (error.GetBaseException() is not PostgresException)
                    {
                        throw Invalid("IQC_OUTCOME_UNKNOWN", 503, error);
                    }
                    return result;
                }
            }
            catch (Exception error) when (error.GetBaseException() is PostgresException { SqlState: "40001" or "40P01" })
            {
                ct.ThrowIfCancellationRequested();
                if (attempt >= 3) throw Invalid("TECHNICAL_RETRY", 503, error);
                continue;
            }
            catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404 &&
                error.Message != "IQC_PROFESSIONAL_AUTHORITY_REVOKED") { throw Hidden(); }
            return await ReadHistory((reader, gate, t) => Original(key, reader, gate, bytes, t), ct);
        }
    }

    private Task<IqcPurchaseSourceV1.Held> Hold(OperationsAccessV1 reader, ScopeAuthorizationLeaseV1 lease, Guid receipt,
        Guid part, CancellationToken ct) => IqcPurchaseSourceV1.HoldAsync(db, reader, scope, lease, purchase, inbound, receipt, part, ct);

    private async Task<IqcPurchaseSourceV1.Held?> HoldTaskSource(OperationsAccessV1 reader, ScopeAuthorizationLeaseV1 lease,
        IqcFrozenTaskV1 task, string action, CancellationToken ct, object? command = null,
        StockKernel.StockPostingSourceCutV1? participant = null)
    {
        if (task.Cycle != null) return null;
        var first = action switch
        {
            "ASSIGN" or "START" or "SAMPLE" or "MEASURE" or "MEASURE_BATCH" or "REVIEW" or
                "EPISODE" or "RULING" or "SUBMIT" or "CURRENT" => true,
            "FREEZE" => command is IqcFreezeInputV1 { Kind: "FULL_SNAPSHOT" },
            "REVIEW_PACKET" => command is IqcPacketReviewInputV1,
            "DECIDE" => command is IqcDecideInputV1 { Kind: "FULL_SNAPSHOT" },
            _ => false
        };
        if (first && participant == null)
            return await IqcPurchaseSourceV1.HoldFirstInspectionAsync(db, reader, scope, lease, purchase, inbound,
                task, action == "REVIEW_PACKET", ct);
        return await IqcPurchaseSourceV1.HoldAsync(db, reader, scope, lease, purchase, inbound,
            task.Receipt, task.Part, ct, participant);
    }

    // Part 锁后和最后决定点都对照已提交头。写入口自己的新事件不能充当先前的观察或批准。
    private async Task RequireTaskCurrent(OperationsAccessV1 reader, OperationsOwnerV1.Authority gate, IqcFrozenTaskV1 task,
        IqcObservationStateV1 observed, IqcPurchaseSourceV1.Held held, QualityPolicyOwnerV1.EnlistedPurchaseAdmission context,
        IqcObservationProgramV1? program, CancellationToken ct, bool snapshotOnly = false)
    {
        RequireCurrent(task, held, context, program);
        if (held.FirstInspectionRevision is not { } revision) return;
        var original = IqcEvidenceV1.Digest(task);
        var snapshot = observed.Snapshot().Digest;
        await Check(ct, true);
        reader.AtCommit(t => Check(t, snapshotOnly));

        async Task Check(CancellationToken t, bool rejectStaged)
        {
            RequireMoveTask(held, task);
            var latest = await Store.LeafAsync(task.Receipt, task.Part, t) ?? throw Hidden();
            if (latest.Digest != original || IqcEvidenceV1.Digest(TaskFrom(latest)) != original ||
                rejectStaged && (await IqcCycleStoreV1.Staged(db, task, t) || await Reassessments.Staged(task.Id, t)))
                throw Hidden();
            var state = await Store.Read(task, t);
            await RequireReadable(reader, gate, task, state, t);
            var history = await ReadDispositionHistory(reader, task, t);
            if (history.Revision != revision || history.LastDecision != null || history.DirectoryRevision != null ||
                state.Revision != observed.Revision || state.Snapshot().Digest != snapshot)
                throw Invalid("IQC_TASK_HEAD_CHANGED", 412);
        }
    }

    private Task<QualityPolicyOwnerV1.EnlistedPurchaseAdmission> Enlist(OperationsAccessV1 reader,
        IqcPurchaseSourceV1.Held held, bool register, Func<QualityPolicyResolutionV1, CancellationToken, Task> hold,
        CancellationToken ct, bool familyWriter = false) => quality.EnlistPurchaseAdmissionAsync(db, reader, held.Admission,
            held.Basis.Population.Source, held.Basis.Population.Control, held.Leaf.Part.Source, held.Leaf.Part.Id, null, register, ct, hold, familyWriter);

    private Task<IqcObservationProgramV1> HoldProgram(OperationsAccessV1 reader, IqcPurchaseSourceV1.Held held,
        QualityPolicyResolutionV1 policy, CancellationToken ct) =>
        HoldProgram(reader, held.Basis.Population.Population.Binding, policy, ct);

    private async Task<IqcObservationProgramV1> HoldProgram(OperationsAccessV1 reader, QualityTechnicalBindingV1 binding,
        QualityPolicyResolutionV1 policy, CancellationToken ct)
    {
        var provider = professional ?? throw Invalid("IQC_PROFESSIONAL_PROGRAM_NOT_READY", 503);
        var original = await Read(ct);
        var digest = Digest(original);
        reader.AtCommit(async t =>
        {
            if (Digest(await Read(t)) != digest) throw Invalid("IQC_PROGRAM_CHANGED", 409);
        });
        return original;

        async Task<IqcObservationProgramV1> Read(CancellationToken token)
        {
            var cut = await provider.HoldProgramAsync(db, reader.ActorId, scope.EnvironmentId, binding, policy, token);
            if (cut == null || cut.Tenant != db.CurrentTenantId || cut.Environment != scope.EnvironmentId ||
                cut.Actor != reader.ActorId || !ReferenceEquals(cut.Transaction, db.Database.CurrentTransaction) ||
                cut.Program.Plan != policy.Plan) throw Invalid("IQC_PROFESSIONAL_PROGRAM_UNPROVEN");
            return cut.Program;
        }
    }

    private static void RequireCurrent(IqcFrozenTaskV1 task, IqcPurchaseSourceV1.Held held,
        QualityPolicyOwnerV1.EnlistedPurchaseAdmission context, IqcObservationProgramV1? program)
    {
        if (!MatchesCurrent(task, context.Selection, program, held.Leaf.ScopeTag, held.StockOperation, held.StockRoot.RootId,
            held.InboundRequest))
            throw Invalid("IQC_TASK_BASIS_CHANGED", 409);
    }

    private static bool MatchesCurrent(IqcFrozenTaskV1 task, QualityPolicyOwnerV1.Mapped selection,
        IqcObservationProgramV1? program, string scopeTag, Guid operation, Guid root, FulfilmentRefV1 request)
    {
        var current = selection.Context;
        var policy = selection.Resolution;
        return current != null && policy.Mode == "REQUIRED" && current.FamilyId == task.Context.FamilyId &&
            Digest(current.Mapping) == Digest(task.Context.Mapping) && Digest(current.PopulationEvidence) == Digest(task.Context.PopulationEvidence) &&
            Digest(policy.Sampling) == Digest(task.Policy.Sampling) && policy.Policy == task.Policy.Policy && policy.Plan == task.Policy.Plan &&
            program != null && Digest(program) == Digest(task.Program) && scopeTag == task.ScopeTag &&
            operation == task.StockOperation && root == task.StockRoot && request == task.InboundRequest;
    }

    private async Task<IqcTaskReceiptV1> Save(Guid key, string action, OperationsAccessV1 reader, byte[] bytes,
        IqcFrozenTaskV1 task, IqcObservationStateV1 state, string result, CancellationToken ct, IqcDispositionReceiptV1? detail = null)
    {
        var receipt = new IqcTaskReceiptV1(key, action, result, task.Receipt, task.Part, task.Id, state.Revision,
            state.Snapshot().Digest, action == "SUBMIT" ? state.Submission : null, detail);
        await Journal.Store(JournalOwner(reader.ActorId), Protocol, key, reader.ActorId, bytes, receipt, [task.Id],
            new { action, task = task.Id, family = task.Context.FamilyId, receipt.Revision, receipt.ObservationSnapshotRef }, ct);
        return receipt;
    }

    private void RequireContext()
    {
        if (!db.Database.IsNpgsql() || !owner.Owns(db) || !scope.Owns(db) || db.CurrentTenantId == Guid.Empty ||
            db.Database.CurrentTransaction != null || System.Transactions.Transaction.Current != null || db.ChangeTracker.HasChanges())
            throw Invalid("IQC_OWNER_CONTEXT_UNAVAILABLE", 503);
    }

    internal static void RequireTaskScope(OperationsOwnerV1.Authority gate, IqcFrozenTaskV1? task = null, Guid? assignee = null)
    {
        if (gate.Scope is not (1 or 5) ||
            gate.Scope == 1 && task != null && gate.Actor.UserId != task.Actor && gate.Actor.UserId != assignee)
            throw Hidden();
    }

    private static IqcFrozenTaskV1 TaskFrom(IqcInspectionStoreV1.Original row) => IqcInspectionStoreV1.Decode<IqcFrozenTaskV1>(row);
    private static string Tag(IqcFrozenTaskV1 task, IqcObservationStateV1 state) =>
        $"\"IQC1:{task.Id:D}:{state.Revision.ToString(CultureInfo.InvariantCulture)}:{state.Snapshot().Digest}\"";
    private static OrderPriceCorrectionException Hidden() => Invalid("NOT_FOUND_OR_NOT_VISIBLE", 404);
    private static OrderPriceCorrectionException Invalid(string code, int status = 422, Exception? inner = null) =>
        inner == null ? new(code, status) : new(code, status, inner);
}
