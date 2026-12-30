using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Pur;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Core.Services.Wms.StockKernel;

internal enum StockIqcStateV1 { Missing, Unreadable, Inactive, Unapplied, Current }

internal sealed record StockIqcResolutionV1(StockIqcStateV1 State, StockCommittedCutV1 Cut,
    StockIqcChainV1? Chain = null, GoodsReceiptProviderV1.StockScope? Scope = null, StockIqcResultV1? Application = null)
{
    internal string? OriginalExtent => Chain?.Root.Context.Mapping.LocalExtent;
    // 刚重开时还没有新任务，范围仍取采购最新原件，不回退到失效任务的全量。
    internal QualityRangeV1[]? Effective => Scope?.Last is { } change && Chain != null
        ? change.Current.Effective.Length == 0 ? [] : QualityPolicyOwnerV1.LocalEffective(change, Chain.Root)
        : Chain?.Root.Context.LocalRanges;
    internal QualityRangeV1[]? Canonical => Scope?.Last == null ? Chain?.Root.Context.CanonicalRanges :
        Effective is { Length: > 0 } local ? QualityEffectCoordinatesV1.Image(Chain!.Root.Context.Mapping,
            local, value => value, true) : [];

    internal QualityRangeV1[] Excluded()
    {
        if (Chain == null) throw StockIqcChainV1.Conflict();
        if (Effective is { Length: 0 }) return [new("0", OriginalExtent!)];
        var gaps = new List<QualityRangeV1>();
        decimal cursor = 0;
        foreach (var range in QualityPolicyRules.Ranges(Effective))
        {
            if (range.From > cursor) gaps.Add(new(QualityEffectCoordinatesV1.Text(cursor), QualityEffectCoordinatesV1.Text(range.From)));
            cursor = range.To;
        }
        if (cursor < QualityPolicyRules.Quantity(OriginalExtent))
            gaps.Add(new(QualityEffectCoordinatesV1.Text(cursor), OriginalExtent!));
        return gaps.ToArray();
    }
}

// 周期按实物叶排序。只有实际发出的决定才占流位，撤回也占一位。
internal sealed record StockIqcChainV1(IqcFrozenTaskV1[] Tasks, IqcDispositionHistoryV1 History,
    StockIqcNoticeV1[] Notices)
{
    internal IqcFrozenTaskV1 Root => Tasks[0];
    internal IqcFrozenTaskV1 Latest => Tasks[^1];
    internal StockIqcNoticeV1? Head => History.Application?.Decision is { } decision &&
        Notices.LastOrDefault() is { } last && last.Decision.Reference == decision.Reference ? last : null;

    internal static OrderPriceCorrectionException Conflict() => new("STOCK_QUALITY_INPUT_CONFLICT", 409);

    internal static async Task<StockIqcResolutionV1> Resolve(CP6Context db, OperationsAccessV1 reader,
        IqcInspectionOwnerV1 iqc, Guid root, StockCommittedCutV1 cut, CancellationToken ct)
    {
        var store = new StockIqcStoreV1(db, iqc.StockEnvironment);
        try
        {
            if (!reader.OwnsContext(db) || cut.For(db) != (await StockCommittedCutV1.Capture(db, ct)).For(db))
                return new(StockIqcStateV1.Missing, cut);
            var ids = await store.ReceivedTasks(root, cut, ct);
            if (ids.Length == 0) return new(StockIqcStateV1.Unapplied, cut);
            await StockIqcStoreV1.RequireReadableHistory(db, reader, [root], cut, ct);
            var (anchor, _) = await iqc.StockHistoryAsync(db, reader, ids[0], ct);
            if (anchor.StockRoot != root) return new(StockIqcStateV1.Missing, cut);
            var chain = await iqc.StockChainAsync(reader, anchor, cut, ct);
            if (ids.Except(chain.Tasks.Select(t => t.Id)).Any()) return new(StockIqcStateV1.Missing, cut);
            var scope = await iqc.StockScopeAsync(reader, chain.Root, cut, ct);
            foreach (var task in chain.Tasks.Skip(1))
                if (!scope.Changes.Any(change => change.ChangedAt == task.Cycle!.Range.ChangedAt &&
                    IqcEvidenceV1.Digest(change) == IqcEvidenceV1.Digest(task.Cycle.Range)))
                    return new(StockIqcStateV1.Missing, cut);
            if (chain.History.Current is not { } entry || chain.Head is not { } notice)
                return new(StockIqcStateV1.Inactive, cut, chain, scope);
            if (scope.Last?.ChangedAt != chain.Latest.Cycle?.Range.ChangedAt)
                return new(StockIqcStateV1.Missing, cut);
            if (await store.Received(notice.Delivery.Key, ct, cut) is not { } received)
                return new(StockIqcStateV1.Unapplied, cut, chain, scope);
            chain.Require(received);
            if (await chain.Processed(db, reader, notice, cut, ct) is not { } result)
                return new(StockIqcStateV1.Unapplied, cut, chain, scope);
            if (result.Receipt.ApplicationId == null || !await chain.Ready(db, reader, notice, cut, ct))
                return new(StockIqcStateV1.Missing, cut);
            var usable = await iqc.StockDecisionCurrentAsync(reader, chain, scope, entry, ct);
            return new(usable switch { true => StockIqcStateV1.Current, false => StockIqcStateV1.Inactive,
                null => StockIqcStateV1.Missing }, cut, chain, scope, result);
        }
        catch (OrderPriceCorrectionException e) when (e.Status is 403 or 404)
        {
            return new(StockIqcStateV1.Unreadable, cut);
        }
        catch (OrderPriceCorrectionException e) when (e.Status is 400 or 409 or 412 or 422 ||
            e.Message is "IQC_ORIGINAL_UNPROVEN" or "STOCK_QUALITY_ORIGINAL_UNPROVEN" or "IQC_OBSERVATION_HISTORY_UNPROVEN")
        {
            return new(StockIqcStateV1.Missing, cut);
        }
    }

    internal static void RequireLeaf(IqcFrozenTaskV1 root, IqcFrozenTaskV1 other)
    {
        if (root.Environment != other.Environment || root.Receipt != other.Receipt || root.Part != other.Part ||
            root.StockRoot != other.StockRoot || root.StockOperation != other.StockOperation ||
            root.InboundRequest != other.InboundRequest || root.Unit != other.Unit ||
            root.Context.FamilyId != other.Context.FamilyId || (root.Cycle?.Root ?? root.Id) != (other.Cycle?.Root ?? other.Id) ||
            !GoodsReceiptProviderV1.MatchesPurchaseSource(root.Source, other.Source) ||
            IqcEvidenceV1.Digest(root.Context.Mapping) != IqcEvidenceV1.Digest(other.Context.Mapping))
            throw Conflict();
    }

    internal static void RequireLink(StockIqcNoticeV1? prior, StockIqcNoticeV1 next)
    {
        var decision = next.Decision;
        if (decision.Sequence != (prior?.Decision.Sequence ?? 0) + 1 || decision.Previous != prior?.Decision.Reference ||
            decision.ScopeProof.ReplacementOfDecisionRef != (prior == null ? null : IqcQualityNoticeV1.Wire(prior.Decision.Reference)) ||
            decision.StockKey != IqcQualityNoticeV1.MessageId(decision.Stream, decision.Epoch, decision.Sequence, "STOCK") ||
            decision.GrKey != IqcQualityNoticeV1.MessageId(decision.Stream, decision.Epoch, decision.Sequence, "GR") ||
            next.Delivery.Key != decision.StockKey || next.Delivery.TaskId != next.Task.Id ||
            next.Delivery.DecisionId != decision.Reference.Id || next.Delivery.Leg != "STOCK") throw Conflict();
        if (prior == null) return;
        RequireLeaf(prior.Task, next.Task);
        if (prior.Scale != next.Scale || prior.Position != next.Position with { Sequence = decision.Sequence - 1 } ||
            prior.Decision.ScopeProof.DecisionFamilyRef != decision.ScopeProof.DecisionFamilyRef ||
            prior.Decision.ScopeProof.InspectionSourceRef != decision.ScopeProof.InspectionSourceRef ||
            prior.Decision.Epoch != decision.Epoch) throw Conflict();
    }

    internal StockIqcNoticeV1 Require(StockIqcNoticeV1 supplied)
    {
        var index = supplied.Decision.Sequence - 1;
        if (index < 0 || index >= Notices.Length || Notices[index].Scale != supplied.Scale ||
            !Notices[index].Intent.AsSpan().SequenceEqual(supplied.Intent))
            throw Conflict();
        return Notices[index];
    }

    internal static StockPostingOriginalV1 Terminal(StockIqcResultV1 result) =>
        new(StockIqcStoreV1.Consumer, result.Receipt.MessageId, Digest(Encode(result)));

    // 只读观察不登记别名。要求同一切点的执行、原包、业务摘要、作用域、结果和出站全部相符。
    internal async Task<StockIqcResultV1?> Processed(CP6Context db, OperationsAccessV1 reader,
        StockIqcNoticeV1 notice, StockCommittedCutV1 cut, CancellationToken ct)
    {
        var store = new StockIqcStoreV1(db, notice.Task.Environment);
        var result = await store.Result(notice, cut, ct);
        if (result == null) return null;
        if (result.Receipt.State == "SUPERSEDED" && notice.Decision.Sequence >= Notices.Length) throw Conflict();
        var address = notice.Address(db, reader);
        var terminal = Terminal(result);
        if (!await StockPostingSourceLedgerV1.HasCommittedApplication(db, address.Canonical, address.ScopeDigest, ct) ||
            await StockPostingSourceLedgerV1.Observe(db, address, (found, _) => Task.FromResult(found == terminal), ct) != terminal)
            throw Conflict();
        await RequireUses(db, notice, result, terminal, cut, ct);
        return result;
    }

    private static async Task RequireUses(CP6Context db, StockIqcNoticeV1 notice, StockIqcResultV1 result,
        StockPostingOriginalV1 terminal, StockCommittedCutV1 cut, CancellationToken ct)
    {
        var task = notice.Task;
        var effect = notice.Effect;
        var useKey = QualityCurrentStoreV1.UseKey(effect);
        var uses = new IqcDispositionStoreV1(db, task.Environment);
        var index = (await uses.Uses(task.Id, ct)).SingleOrDefault(i => i.UseKey == useKey);
        var quality = new QualityCurrentStoreV1(db, task.Environment, "REAL");
        var row = await quality.Use(effect, ct);
        if (result.Receipt.ApplicationId == null)
        {
            if (row != null || index != null) throw Conflict();
            return;
        }
        if (row == null || index == null) throw Conflict();
        var fact = QualityPolicyStoreV1.Decode<QualityUseFactV1>(row.Body, row.Digest);
        var expected = new QualityConsumerProofV1(effect, notice.Decision.SemanticDigest, task.Context.Mapping.LocalUnit,
            task.Context.LocalRanges, task.Context.CanonicalRanges, [new(terminal.Owner, terminal.Id, "1", terminal.Digest)]);
        var indexed = new IqcEffectUseV1(useKey, notice.Decision.Reference, effect, expected.LocalRanges,
            expected.OriginalResults, fact.GuardDigest);
        if (fact.Effect != effect || fact.Guard.Actor != result.Actor || fact.Guard.Tenant != db.CurrentTenantId ||
            fact.Guard.Environment != task.Environment || fact.Guard.Mode != "REAL" || fact.Guard.UseKey != useKey ||
            fact.BusinessDigest != expected.BusinessDigest || fact.Guard.BusinessDigest != expected.BusinessDigest ||
            fact.StockOriginals is not [var original] || original != notice.Decision.Reference ||
            QualityPolicyRules.Digest(fact.Guard) != fact.GuardDigest ||
            QualityPolicyRules.Digest(fact.Result) != QualityPolicyRules.Digest(expected) ||
            IqcEvidenceV1.Digest(index) != IqcEvidenceV1.Digest(indexed) ||
            !await quality.MatchesUse(fact, result.Actor, ct)) throw Conflict();
        // QAP 表没有单独的提交序号。与执行同写的两份索引必须属于同一原生事务。
        if (!await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_stock_posting_v1.executions e
            JOIN cp6_wms_iqc_v1.effect_uses i ON i.tenant_id=e.tenant_id AND i.writer_xid=e.writer_xid
            JOIN cp6_quality_policy_v1.effect_uses q ON q.tenant_id=i.tenant_id AND q.environment_id=i.environment_id
                AND q.use_key=i.use_key AND q.mode='REAL' AND q.xmin=e.xmin
            WHERE e.tenant_id={db.CurrentTenantId} AND e.terminal_owner={terminal.Owner} AND e.terminal_id={terminal.Id}
              AND i.environment_id={task.Environment} AND i.task_id={task.Id} AND i.use_key={useKey}
              AND i.decision_id={notice.Decision.Reference.Id} AND pg_visible_in_snapshot(e.writer_xid,{cut.For(db)}::pg_snapshot))
            AS "Value"
            """).SingleAsync(ct)) throw Conflict();
    }

    internal async Task<bool> Ready(CP6Context db, OperationsAccessV1 reader, StockIqcNoticeV1 target,
        StockCommittedCutV1 cut, CancellationToken ct)
    {
        Require(target);
        var store = new StockIqcStoreV1(db, target.Task.Environment);
        var scope = target.Address(db, reader).ScopeDigest;
        foreach (var prior in Notices.TakeWhile(n => n.Decision.Sequence < target.Decision.Sequence))
        {
            if (prior.Address(db, reader).ScopeDigest != scope) throw Conflict();
            if (await store.Received(prior.Delivery.Key, ct, cut) is not { } received) return false;
            Require(received);
            if (await Processed(db, reader, prior, cut, ct) == null) return false;
        }
        return true;
    }
}
