using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Entity.DomainModels.Plm;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;
using static CP6.Core.Services.Mes.WorkOrderTechnicalNoticeV1;

namespace CP6.Core.Services.Plm;

public sealed partial class TechnicalReleaseDeliveryService
{
    private static WorkOrderTechnicalNoticeV1 Target(TechnicalReleaseRevisionV1 r, Guid target, Guid delivery) =>
        r.Targets.SingleOrDefault(x => x.TargetId == target && x.DeliveryId == delivery) ?? throw Missing();

    private static TechnicalDeliveryAttemptV1 DecodeAttempt(Original row, Guid id, WorkOrderTechnicalNoticeV1 n, Guid actor)
    {
        if (row.Actor != actor || !row.Objects.SequenceEqual([n.ReleaseId, n.DeliveryId])) throw Missing();
        if (row.State != "COMMITTED" || row.Contract != AttemptOwner ||
            JsonSerializer.Deserialize<TechnicalDeliveryAttemptV1>(row.Result) is not { } result || result.ActorId != actor ||
            result.Attempt < 1 || result.Command is not { } c || c.OperationId != id || c.DeliveryId != n.DeliveryId ||
            c.TargetId != n.TargetId || c.ReleaseId != n.ReleaseId || c.Revision != n.Revision ||
            c.ScopeVersion != n.ScopeVersion || c.PayloadDigest != Digest(Encode(n)) || !Matches(row, Encode(c))) throw Unknown();
        return result;
    }

    private async Task<TechnicalDeliveryAttemptV1[]> Attempts(WorkOrderTechnicalNoticeV1 n, Guid actor, CancellationToken ct)
    {
        var ids = await db.Database.SqlQuery<Guid>($"""
            SELECT operation_id AS "Value" FROM cp6_main_owner_v1.operations
            WHERE tenant_id={db.CurrentTenantId} AND owner={AttemptOwner} AND object_ids=ARRAY[{n.ReleaseId},{n.DeliveryId}]
            """).ToArrayAsync(ct);
        var results = new List<TechnicalDeliveryAttemptV1>();
        foreach (var id in ids)
            results.Add(DecodeAttempt(await Journal.ReadCommitted(AttemptOwner, id, ct) ?? throw Unknown(), id, n, actor));
        var ordered = results.OrderBy(x => x.Attempt).ToArray();
        if (ordered.Where((x, i) => x.Attempt != i + 1).Any()) throw Unknown();
        return ordered;
    }

    public Task<TechnicalReleaseViewV1> ReadAsync(Guid release, int revision, CancellationToken ct) =>
        permits.DeliveryTransaction(db, false, async (access, t) =>
        {
            var mes = await access.SourceAsync(OperationsOwnerV1.Mes, t);
            var r = await Load(access, release, await Find(release, revision, null, t), t);
            var targets = new List<TechnicalTargetViewV1>();
            foreach (var n in r.Targets)
            {
                var original = await inbox.ReadWithin(mes, n.Scope.RootId, n.DeliveryId, n, t);
                if (original == null) await Authorize(mes, n, t);
                var raw = await TechnicalReleaseOutboxV1.Original(db, r.OperationId, n, t);
                targets.Add(new(n, Digest(raw), await Attempts(n, access.ActorId, t), original, "UNKNOWN"));
            }
            foreach (var n in r.Outstanding) await Authorize(mes, n, t);
            return new TechnicalReleaseViewV1(r, r.Targets.Count(x => x.Adoption.Required), targets.ToArray());
        }, ct);

    internal sealed record Pending(TechnicalDeliveryAttemptV1 Attempt, byte[]? Raw, WorkOrderTechnicalReceiptV1? Receipt);

    internal Task<Pending> PrepareAttemptAsync(TechnicalAttemptCommandV1 c, CancellationToken ct)
    {
        if (c == null || c.OperationId == Guid.Empty || c.ReleaseId == Guid.Empty || c.DeliveryId == Guid.Empty ||
            c.TargetId == Guid.Empty || c.Revision < 1 || c.ScopeVersion < 1 || !EngineeringProductValuesV1.ValidDigest(c.PayloadDigest))
            throw Fail("TECHNICAL_ATTEMPT_INVALID", 400);
        return permits.DeliveryTransaction(db, true, async (access, t) =>
        {
            var mes = await access.SourceAsync(OperationsOwnerV1.Mes, t);
            await Lock("attempt", c.OperationId, t);
            await Lock("release", c.ReleaseId, t);
            var r = await Load(access, c.ReleaseId, await Find(c.ReleaseId, c.Revision, null, t), t);
            var n = Target(r, c.TargetId, c.DeliveryId);
            var body = Encode(c);
            var prior = await Journal.ReadCommitted(AttemptOwner, c.OperationId, t);
            TechnicalDeliveryAttemptV1? saved = null;
            if (prior != null)
            {
                var original = await inbox.ReadWithin(mes, n.Scope.RootId, n.DeliveryId, n, t);
                if (original == null) await Authorize(mes, n, t);
                saved = DecodeAttempt(prior, c.OperationId, n, access.ActorId);
                if (!Matches(prior, body)) throw Fail("ORIGINAL_OPERATION_INPUT_CONFLICT");
                if (original != null) return new Pending(saved, null, original.History[0]);
            }
            else await Authorize(mes, n, t);
            if (n.ScopeVersion != c.ScopeVersion || Digest(Encode(n)) != c.PayloadDigest)
                throw Fail("TECHNICAL_TARGET_MISMATCH");
            if ((await Find(c.ReleaseId, null, null, t))?.OperationId != r.OperationId)
                throw Fail("TECHNICAL_RELEASE_SUPERSEDED");
            var receiver = await mes.ActionAsync(OperationsOwnerV1.Mes, "technical.receive", t);
            await receiver.RequireWorkOrderIdentity(n.Scope.RootId, t);
            receiver.AtCommit(last => receiver.RequireWorkOrderIdentity(n.Scope.RootId, last));
            await permits.TechnicalSource(access, n.Scope, n.From, n.Until, "technical.send", t);
            var bytes = await TechnicalReleaseOutboxV1.Original(db, r.OperationId, n, t);
            if (saved != null) return new Pending(saved, bytes, null);
            var history = await Attempts(n, access.ActorId, t);
            var attempt = new TechnicalDeliveryAttemptV1(c, checked(history.Length + 1), access.ActorId, clock.GetUtcNow());
            await Journal.Store(AttemptOwner, AttemptOwner, c.OperationId, access.ActorId, body, attempt,
                [c.ReleaseId, c.DeliveryId], new { action = "technical.send", access.ReadScopeVersion, c.PayloadDigest }, t);
            return new Pending(attempt, bytes, null);
        }, ct);
    }

    public Task<TechnicalDeliveryOutcomeV1> AttemptAsync(Guid release, int revision, Guid operation, CancellationToken ct) =>
        permits.DeliveryTransaction(db, false, async (access, t) =>
        {
            var mes = await access.SourceAsync(OperationsOwnerV1.Mes, t);
            var r = await Load(access, release, await Find(release, revision, null, t), t);
            var row = await Journal.ReadCommitted(AttemptOwner, operation, t);
            if (row?.Actor != access.ActorId || row.Objects.Length != 2) throw Missing();
            var n = r.Targets.SingleOrDefault(x => x.DeliveryId == row.Objects[1]) ?? throw Missing();
            var original = await inbox.ReadWithin(mes, n.Scope.RootId, n.DeliveryId, n, t);
            if (original == null) await Authorize(mes, n, t);
            return new TechnicalDeliveryOutcomeV1(DecodeAttempt(row, operation, n, access.ActorId), original?.History[0]);
        }, ct);
}

// 按当前授权显式调度一项，不用后台身份冒充工单责任人。发件提交后才开启独立的 MES 事务。
public sealed class TechnicalDeliveryWorkerV1(TechnicalReleaseDeliveryService sender, WorkOrderTechnicalInboxV1 inbox)
{
    public async Task<TechnicalDeliveryOutcomeV1> RunAsync(TechnicalAttemptCommandV1 command, CancellationToken ct)
    {
        var pending = await sender.PrepareAttemptAsync(command, ct);
        if (pending.Receipt != null) return new(pending.Attempt, pending.Receipt);
        var raw = pending.Raw!;
        var n = Decode(raw);
        WorkOrderTechnicalReceiptV1 result;
        try { result = await inbox.ReceiveAsync(raw, ct); }
        catch (OrderPriceCorrectionException error) when (error.Message == "TECHNICAL_RETRY")
        {
            // 只确认了收件事务回滚。尝试已经提交，后续按该尝试原键继续。
            return new(pending.Attempt, null);
        }
        if (result.Contract != H46 || result.Owner != Receiver || result.OperationId != n.DeliveryId ||
            result.ReleaseId != n.ReleaseId || result.Revision != n.Revision || result.TargetId != n.TargetId ||
            result.ScopeVersion != n.ScopeVersion || result.DeliveryId != n.DeliveryId || result.RootId != n.Scope.RootId ||
            result.PayloadDigest != command.PayloadDigest || result.Version != 1 || result.State != "RECEIVED" ||
            result.ActorId != pending.Attempt.ActorId || !ReleaseUsePolicy.Text(result.Reason))
            throw ReleaseUsePolicy.Fail("OPERATIONS_OUTCOME_UNKNOWN", 503);
        return new(pending.Attempt, result);
    }
}
