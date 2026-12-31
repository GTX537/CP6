using System.Data;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace CP6.Core.Services.Wms.StockKernel;

internal interface IStockNonQualityRestrictionsV1 : IStockRestrictionCutSourceV1;

internal sealed class StockIqcRestrictionsV1(IqcInspectionOwnerV1 iqc, IStockRestrictionCutSourceV1 controls)
    : IStockRestrictionCutSourceV1
{
    private const string Schema = "STOCK-IQC-COVERAGE/1";

    internal static bool Complete(StockRestrictionCoverageV1[] facts, StockAvailabilityQuestionV1 question, StockCommittedCutV1 cut) =>
        facts.Length == 4 && facts.Select(fact => fact.Kind).ToHashSet().SetEquals(
            Enum.GetValues<StockRestrictionKindV1>().Where(kind => kind != StockRestrictionKindV1.Quality)) &&
        facts.All(fact => fact.Question == question && fact.Cut == cut && fact.Blocked != null &&
            fact.NativeHead is { } head && head.NativeRef == fact.CompleteSource &&
            InboundReceiptContractV1.Reference(head.NativeRef) && head.NativeRef.Owner != StockIqcStoreV1.Consumer &&
            !string.IsNullOrWhiteSpace(head.Schema) && !string.IsNullOrWhiteSpace(head.DigestDomain) &&
            !string.IsNullOrWhiteSpace(head.Stream) && !string.IsNullOrWhiteSpace(head.Frontier));

    public Task<bool> CanUseAsync(CP6Context db, OperationsAccessV1 reader, StockRequestedUseV1 use,
        Guid[] poolIds, CancellationToken ct) => controls.CanUseAsync(db, reader, use, poolIds, ct);

    public async Task<bool> CanDiscloseAsync(CP6Context db, OperationsAccessV1 reader,
        StockNativeSourceHeadV1 source, CancellationToken ct)
    {
        if (source.NativeRef.Owner != StockIqcStoreV1.Consumer)
            return await controls.CanDiscloseAsync(db, reader, source, ct);
        if (source.Schema != Schema || source.DigestDomain != Schema || !reader.OwnsContext(db)) return false;
        if (source.NativeRef.Id == "PENDING") return true;
        // 旧切点的关联池只覆盖同笔流水。按原任务找回库存根，多个周期共用一份历史池检查。
        var roots = new HashSet<Guid>();
        foreach (var value in source.NativeRef.Id.Split('/'))
        {
            if (!Guid.TryParseExact(value, "D", out var task)) return false;
            var history = await iqc.StockHistoryAsync(db, reader, task, ct);
            roots.Add(history.Task.StockRoot);
        }
        await StockIqcStoreV1.RequireReadableHistory(db, reader, roots.ToArray(),
            await StockCommittedCutV1.Capture(db, ct), ct);
        return true;
    }

    public async Task<StockRestrictionCoverageV1[]> ReadAsync(CP6Context db, OperationsAccessV1 reader,
        StockAvailabilityQuestionV1 question, StockCommittedCutV1 cut, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction?.GetDbTransaction().IsolationLevel != IsolationLevel.Serializable ||
            !reader.OwnsContext(db)) return [];
        return await ReadCoverage(db, reader, question, cut, null, ct);
    }

    // 预留写事务只能消费本次已取锁的参加者，不能直接使用快照读取端口。
    internal async Task<StockRestrictionCoverageV1[]> ReadCoverage(CP6Context db, OperationsAccessV1 reader,
        StockAvailabilityQuestionV1 question, StockCommittedCutV1 cut, IqcInspectionOwnerV1.ReservationBatch? held,
        CancellationToken ct, Guid? reservationRoot = null)
    {
        if (!reader.OwnsContext(db) || (held == null &&
            db.Database.CurrentTransaction?.GetDbTransaction().IsolationLevel != IsolationLevel.Serializable)) return [];
        var pool = question.PoolId;
        var use = question.RequestedUse ?? new StockRequestedUseV1(question.Action, new(question.Purpose, "1"), null, null);
        if (!await controls.CanUseAsync(db, reader, use, [pool], ct)) throw StockBirthDisclosureV1.Hidden();
        var others = await controls.ReadAsync(db, reader, question, cut, ct);
        if (!Complete(others, question, cut)) return [];
        var physical = await StockAvailabilityProjectionV1.Physical(db, pool, cut, ct);
        var groups = physical.Where(item => item.Pool == pool).GroupBy(item => item.Root).OrderBy(group => group.Key).ToArray();
        var roots = groups.Select(group => group.Key).ToArray();
        var pending = await StockQuantityControlV1.PendingPurchaseRoots(db, cut)
            .Where(root => roots.Contains(root)).Distinct().ToArrayAsync(ct);
        if (reservationRoot is { } requested)
        {
            if (!pending.Contains(requested)) return [];
            groups = groups.Where(g => g.Key == requested).ToArray();
        }
        else if (held != null)
        {
            // 同行免检货由原预留来源核对，不能把采购决定当成它的质量依据。
            groups = groups.Where(g => pending.Contains(g.Key)).ToArray();
            if (groups.Length == 0) return [];
        }
        else if (pending.Length != roots.Length) return [];
        var blocked = new List<ReturnStockSpanV1>();
        var tasks = new List<Guid>();
        var heads = new List<object>();
        var corrected = false;
        foreach (var group in groups)
        {
            var root = group.Key;
            var proof = held == null ? await StockIqcChainV1.Resolve(db, reader, iqc, root, cut, ct)
                : await held.Resolve(root, cut, ct);
            if (proof.State == StockIqcStateV1.Unreadable) throw StockBirthDisclosureV1.Hidden();
            if (proof.State == StockIqcStateV1.Missing && held == null) return [];
            // 原因变化也是质量依据变化，冻结方案据此可以辨认。
            if (held?.Unknown.GetValueOrDefault(root) is { } reason) heads.Add(new { root, state = "UNKNOWN", reason });
            if (proof.Chain is { } chain)
            {
                tasks.AddRange(chain.Tasks.Select(t => t.Id));
                var task = chain.Latest;
                var history = chain.History;
                heads.Add(new { root, task.Id, history.Revision, decision = history.Current?.Decision?.Reference });
                if (proof.Scope is { Revision: > 1 } scope)
                {
                    corrected = true;
                    // 更正原件已有库存坐标。重开后未必能把边界反算成整数检验单位。
                    var domain = scope.Last?.Current ?? scope.Leaf.Scope;
                    heads.Add(new { scope.Revision, scope.Digest, scope.Leaf.Amount.OriginalPhysicalQuantity,
                        domain.Effective, domain.Excluded, state = proof.State.ToString(),
                        chain = chain.Notices.Select(n => new { n.Task.Id, n.Decision.Reference, n.Delivery.Digest }),
                        result = proof.Application == null ? null : StockIqcChainV1.Terminal(proof.Application).Digest });
                }
                if (proof is { State: StockIqcStateV1.Current, Application: { } result } && chain.Head is { } notice &&
                    chain.History.Latest is not { State: "FROZEN" or "APPROVED", Packet.Kind: "WITHDRAW" })
                {
                    heads.Add(new { result.Receipt.ApplicationId, result.InputDigest });
                    foreach (var span in StockIqcStoreV1.Split(notice, group.ToArray()))
                        if (span.PoolId == pool && span.Quality != "ACCEPTED")
                            blocked.Add(new(root, span.From, span.To));
                    // 被排除但仍在库的实物不属于决定分区，须单独阻断，不能计作已发数量。
                    foreach (var gap in proof.Scope?.Last?.Current.Excluded ?? [])
                    foreach (var item in group)
                    {
                        var start = Math.Max(item.Start, InboundReceiptContractV1.Quantity(gap.From));
                        var end = Math.Min(item.End, InboundReceiptContractV1.Quantity(gap.To));
                        if (start < end) blocked.Add(new(root, RmaRangeSetV1.Text(start), RmaRangeSetV1.Text(end)));
                    }
                    continue;
                }
            }
            else heads.Add(new { root, state = "PENDING" });
            blocked.AddRange(group.Select(item => new ReturnStockSpanV1(root, RmaRangeSetV1.Text(item.Start), RmaRangeSetV1.Text(item.End))));
        }
        var identity = tasks.Count == 0 ? "PENDING" : string.Join("/", tasks.Select(task => task.ToString("D")));
        var version = corrected ? IqcEvidenceV1.Digest(new { heads, blocked }) : IqcEvidenceV1.Digest(heads);
        var reference = new FulfilmentRefV1(StockIqcStoreV1.Consumer, identity, version,
            IqcEvidenceV1.Digest(new { db.CurrentTenantId, iqc.StockEnvironment, question, version, blocked }));
        var quality = new StockRestrictionCoverageV1(StockRestrictionKindV1.Quality, question, cut, reference, blocked.ToArray(),
            new(reference, Schema, Schema, pool.ToString("D"), version));
        async Task Check(CancellationToken token)
        {
            if (!await controls.CanUseAsync(db, reader, use, [pool], token)) throw StockBirthDisclosureV1.Hidden();
            foreach (var item in others)
                if (!await controls.CanDiscloseAsync(db, reader, item.NativeHead!, token)) throw StockBirthDisclosureV1.Hidden();
        }
        await Check(ct);
        // 预留在末检重算整份方案，不能在运行回调时追加回调。
        if (held == null) reader.AtCommit(Check);
        return [.. others, quality];
    }
}
