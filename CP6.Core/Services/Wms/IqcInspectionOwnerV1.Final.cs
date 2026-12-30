using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Mes.QualityEffectCoordinatesV1;
using static CP6.Core.Services.Mes.QualityPolicyRules;

namespace CP6.Core.Services.Wms;

public sealed partial class IqcInspectionOwnerV1 : IPurchaseQualityNoticeSourceV1
{
    internal sealed record StockGuard(Guid TaskId, EngineeringSourceRefV1 Decision, QualityPolicyOwnerV1.FinalGuard Policy)
    {
        internal IqcEffectUseV1 Index(QualityUseFactV1 fact) => new(fact.Guard.UseKey, Decision, fact.Effect,
            fact.Result.LocalRanges, fact.Result.OriginalResults, fact.GuardDigest);
    }

    // IF03 由原库存事务在持有原来源叶和 Scope 后进入。没有正式应用、专业当前决定或原结果端口时禁止普通使用。
    internal async Task<StockGuard> FinalCurrentGuardAsync(CP6Context transaction, OperationsAccessV1 caller,
        ScopeAuthorizationLeaseV1 lease, Guid id, QualityEffectIdentityV1 effect, QualityRangeV1[] local,
        string businessDigest, CancellationToken ct, StockKernel.StockPostingSourceCutV1? participant = null)
    {
        if (!ReferenceEquals(db, transaction) || !caller.OwnsContext(db) || !scope.Owns(db) ||
            db.Database.CurrentTransaction == null || db.CurrentTenantId == Guid.Empty)
            throw Invalid("IQC_OWNER_CONTEXT_UNAVAILABLE", 503);
        await scope.ValidateAsync(lease, ct);
        caller.AtCommit(t => scope.ValidateAsync(lease, t));
        var gate = await owner.AuthorityAsync(Resource, "query", ct);
        if (caller.ActorId != gate.Actor.UserId) throw Hidden();
        var reader = await caller.SourceAsync(Resource, ct);
        var source = GoodsReceiptProviderV1.CanonicalPurchaseSource(effect.Source) ?? throw Hidden();
        if (!Guid.TryParse(effect.PartKey, out var part)) throw Hidden();
        effect = effect with { Source = source, PartKey = part.ToString("D") };
        var stock = await quality.HoldIqcStockWriterAsync(caller, effect, local, ct);
        var current = await HoldDisposition(reader, gate, lease, id, "FINAL_CURRENT", null, null,
            new { effect, local, businessDigest }, ct, participant);
        var entry = effect.Kind == "QUALITY_APPLY" ? current.History.Application : current.History.Current;
        if (entry?.Decision == null || entry.Packet == null || entry.Review == null ||
            entry.Decision.Reference != stock.Disposition || !MatchesDisposition(entry, current.Snapshot, current.Head, current.Cut) ||
            !GoodsReceiptProviderV1.MatchesPurchaseSource(current.Task.Source, source) || part != current.Task.Part)
            throw Invalid("IQC_CURRENT_BLOCKED", 409);
        var map = current.Task.Context.Mapping;
        if (map.CanonicalUnit != map.LocalUnit) throw Invalid("UNIT_NOT_EXACT", 409);
        var canonical = Image(map, local, n => n, current.Admission.Evidence.Population.Population.UnitKind == "DISCRETE");
        // 质量应用只归约本版完整专业事实，不能取子段。普通使用另核已接受段与每个未结义务。
        if (effect.Kind == "QUALITY_APPLY")
        {
            if (!canonical.SequenceEqual(Normalize(current.Task.Context.CanonicalRanges)) ||
                !Normalize(local).SequenceEqual(Normalize(current.Task.Context.LocalRanges)) ||
                businessDigest != entry.Decision.SemanticDigest)
                throw Invalid("IQC_APPLICATION_MISMATCH", 409);
        }
        else RequireAccepted(entry.Decision, current.Admission, canonical);
        var policy = await quality.BeginIqcStockUseAsync(caller, current.Admission, stock, canonical, businessDigest, ct);
        var guard = new StockGuard(id, entry.Decision.Reference, policy);
        reader.AtCommit(async t =>
        {
            var latest = await Dispositions.Read(id, t);
            var observations = await Store.Read(current.Task, t);
            if (latest.Application?.Decision?.Reference != stock.Disposition || observations.Snapshot().Digest != entry.Packet.SnapshotRef)
                throw Invalid("IQC_CURRENT_BLOCKED", 409);
            if (policy.ExpectedUse is not { } fact || !await Dispositions.MatchesWrittenUse(id, guard.Index(fact), t))
                throw Invalid("CONSUMER_RESULT_REQUIRED");
        });
        return guard;
    }

    private static void RequireAccepted(IqcDecisionV1 decision, QualityPolicyOwnerV1.EnlistedPurchaseAdmission admission,
        QualityRangeV1[] canonical)
    {
        var accepted = decision.Partition.Where(s => s.Quality == "ACCEPTED").Select(s => s.Range).ToArray();
        if (accepted.Length == 0 || !Covers(accepted, canonical) || admission.Family.Heads
            .SelectMany(h => h.Obligations).Any(o => o.State == "OPEN" && QualityEffectCoordinatesV1.Intersects(o.Ranges, canonical)))
            throw Invalid("IQC_CURRENT_BLOCKED", 409);
    }

    private sealed record MoveInspection(CommercialCheck Check, Guid? Assignee, IqcObservationProgramV1 Program,
        IqcProfessionalCutV1 Permission, QualityStockAdmissionV1 Stock);

    // 在批量目录、政策头之前取得所有可能回到专业来源的证据。任务锁后须再核这份快照。
    private async Task<MoveInspection> PrepareInspection(OperationsAccessV1 reader, OperationsOwnerV1.Authority gate,
        IqcPurchaseSourceV1.Held held, QualityPolicyResolutionV1 policy, StockKernel.StockMoveBatchV1 move, CancellationToken ct)
    {
        var row = await Store.LeafAsync(held.Admission.Receipt, held.Leaf.Part.Id, ct)
            ?? throw Invalid("STOCK_MOVE_QUALITY_USE_REQUIRED", 409);
        var task = TaskFrom(row);
        RequireMoveTask(held, task);
        var state = await Store.Read(task, ct);
        await RequireReadable(reader, gate, task, state, ct);
        var history = await ReadDispositionHistory(reader, task, ct);
        if (history.Current is not { Decision: { } decision, Packet: { } packet, Review: { } review } entry ||
            packet.BasisDigest != IqcEvidenceV1.Digest(task)) throw Invalid("IQC_CURRENT_BLOCKED", 409);
        var snapshot = state.Snapshot();
        RequireSubmitted(state, snapshot);
        var (effect, local) = move.SelectUse(task, decision, held.Leaf.Amount);
        var program = await HoldProgram(reader, held, policy, ct);
        // 当前决定仍可能是上一笔已应用的合格决定。待办撤回必须另核，不能仅凭 Current 放行。
        if (history.Latest is { State: "FROZEN" or "APPROVED", Packet: { Kind: "WITHDRAW" } withdrawal } pending)
        {
            var status = await HoldAction(reader, DispositionRequest(task, snapshot, "MOVE_WITHDRAWAL",
                withdrawal, pending.Review, decision.Reference), ct);
            if (withdrawal.Previous != decision.Reference || status.Authority != withdrawal.Authority ||
                !status.EvaluationUsable || status.WithdrawalState is not ("EXPIRED" or "REVOKED" or "REJECTED"))
                throw Invalid("IQC_CURRENT_BLOCKED", 409);
        }
        var permission = await HoldAction(reader, DispositionRequest(task, snapshot, "FINAL_CURRENT", packet, review,
            new { effect, local, businessDigest = move.BusinessDigest }), ct);
        var stock = await quality.HoldIqcStockWriterAsync(reader, effect, local, ct);
        if (stock.Disposition != decision.Reference || !permission.EvaluationUsable) throw Invalid("IQC_CURRENT_BLOCKED", 409);
        return new(new(task, entry, snapshot, held, history.Revision), state.Assignee, program, permission, stock);
    }

    private async Task AdmitInspection(OperationsAccessV1 reader, OperationsOwnerV1.Authority gate,
        MoveInspection inspection, QualityPolicyOwnerV1.EnlistedPurchaseAdmission admission,
        StockKernel.StockMoveBatchV1 move, CancellationToken ct)
    {
        var check = inspection.Check;
        var task = check.Task;
        var decision = check.Entry.Decision!;
        RequireCurrent(task, check.Held, admission, inspection.Program);
        var head = admission.Family.Heads.SingleOrDefault(h => h.FamilyId == task.Context.FamilyId);
        if (head == null || !MatchesDisposition(check.Entry, check.Snapshot, head, inspection.Permission))
            throw Invalid("IQC_CURRENT_BLOCKED", 409);
        await RecheckAtCommit(reader, gate, check, ct);
        var map = task.Context.Mapping;
        if (map.CanonicalUnit != map.LocalUnit) throw Invalid("UNIT_NOT_EXACT", 409);
        var canonical = Image(map, inspection.Stock.Local, n => n,
            admission.Evidence.Population.Population.UnitKind == "DISCRETE");
        RequireAccepted(decision, admission, canonical);
        var policy = await quality.BeginIqcStockUseAsync(move.Results, admission, inspection.Stock, canonical,
            move.BusinessDigest, ct);
        var guard = new StockGuard(task.Id, decision.Reference, policy);
        move.AddInspection(task.StockRoot, guard);
        move.Results.AtCommit(async t =>
        {
            if (policy.ExpectedUse is not { } fact || !await Dispositions.MatchesWrittenUse(task.Id, guard.Index(fact), t))
                throw Invalid("CONSUMER_RESULT_REQUIRED");
        });
    }

    private static bool MatchesDisposition(IqcDispositionEventV1 entry, IqcObservationSnapshotV1 snapshot,
        QualityFamilyHeadV1 head, IqcProfessionalCutV1 cut) =>
        entry.Packet!.SnapshotRef == snapshot.Digest &&
        (entry.State == "WITHDRAWN" ? head.Disposition == null && entry.DirectoryRevision != null :
            head.Disposition == entry.Decision!.Reference) &&
        cut.ContentAuthor == entry.Packet.Author && cut.ContentApprover == entry.Review!.Actor &&
        cut.Authority == entry.Review.Authority;

    internal async Task RecordEffectUseAsync(CP6Context transaction, OperationsAccessV1 caller, StockGuard guard, CancellationToken ct)
    {
        if (!ReferenceEquals(db, transaction) || !caller.OwnsContext(db) ||
            guard.Policy.StockOriginals?.Contains(guard.Decision) != true ||
            await Dispositions.DecisionTask(guard.Decision.Id, ct) != guard.TaskId)
            throw Invalid("IQC_OWNER_CONTEXT_UNAVAILABLE", 503);
        var fact = await quality.RecordUseAsync(db, caller, guard.Policy, ct);
        await Dispositions.Record(guard.TaskId, guard.Index(fact), ct);
    }

    async Task<PurchaseQualityNoticeOriginalV1?> IPurchaseQualityNoticeSourceV1.HoldReadableOriginalAsync(
        CP6Context transaction, OperationsAccessV1 reader, FulfilmentRefV1 decision, CancellationToken ct)
    {
        if (!ReferenceEquals(db, transaction) || !reader.OwnsContext(db) || db.Database.CurrentTransaction == null ||
            !Guid.TryParse(decision.Id, out var id) || decision.Owner != IqcQualityNoticeV1.Owner) return null;
        var gate = await owner.AuthorityAsync(Resource, "query", ct);
        if (reader.ActorId != gate.Actor.UserId) throw Hidden();
        RequireTaskScope(gate);
        var access = await reader.SourceAsync(Resource, ct);
        if (await Dispositions.DecisionTask(id, ct) is not { } taskId) return null;
        var task = await DisclosedTask(access, gate, taskId, ct);
        _ = await View(access, task, await Store.Read(task, ct), ct);
        var history = await ReadDispositionHistory(access, task, ct);
        if (history.Find(id)?.Decision is not { } original ||
            !InboundReceiptContractV1.SameReference(IqcQualityNoticeV1.Wire(original.Reference), decision)) return null;
        var notice = await Dispositions.Delivery(taskId, original.GrKey, ct);
        if (notice?.DecisionId != id || notice.Leg != "GR") return null;
        return new(db.CurrentTenantId, task.Environment, db.Database.CurrentTransaction!, task.Receipt, task.Part,
            task.Source, IqcQualityNoticeV1.Wire(original.Reference), notice.Body);
    }
}
