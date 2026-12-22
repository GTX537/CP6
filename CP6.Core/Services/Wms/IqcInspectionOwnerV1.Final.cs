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
        var accepted = entry.Decision.Partition.Where(s => s.Quality == "ACCEPTED").Select(s => s.Range).ToArray();
        // 质量应用只归约本版完整专业事实，不能取子段。普通使用另核已接受段与每个未结义务。
        if (effect.Kind == "QUALITY_APPLY")
        {
            if (!canonical.SequenceEqual(Normalize(current.Task.Context.CanonicalRanges)) ||
                !Normalize(local).SequenceEqual(Normalize(current.Task.Context.LocalRanges)) ||
                businessDigest != entry.Decision.SemanticDigest)
                throw Invalid("IQC_APPLICATION_MISMATCH", 409);
        }
        else if (accepted.Length == 0 || !Covers(accepted, canonical) || current.Admission.Family.Heads
            .SelectMany(h => h.Obligations).Any(o => o.State == "OPEN" && QualityEffectCoordinatesV1.Intersects(o.Ranges, canonical)))
            throw Invalid("IQC_CURRENT_BLOCKED", 409);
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
