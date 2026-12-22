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
        foreach (var value in source.NativeRef.Id.Split('/'))
        {
            if (!Guid.TryParseExact(value, "D", out var task)) return false;
            await iqc.StockHistoryAsync(db, reader, task, ct);
        }
        return true;
    }

    public async Task<StockRestrictionCoverageV1[]> ReadAsync(CP6Context db, OperationsAccessV1 reader,
        StockAvailabilityQuestionV1 question, StockCommittedCutV1 cut, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction?.GetDbTransaction().IsolationLevel != IsolationLevel.Serializable ||
            !reader.OwnsContext(db)) return [];
        var pool = question.PoolId;
        var use = question.RequestedUse ?? new StockRequestedUseV1(question.Action, new(question.Purpose, "1"), null, null);
        if (!await controls.CanUseAsync(db, reader, use, [pool], ct)) throw StockBirthDisclosureV1.Hidden();
        var others = await controls.ReadAsync(db, reader, question, cut, ct);
        if (!Complete(others, question, cut)) return [];
        var store = new StockIqcStoreV1(db, iqc.StockEnvironment);
        var physical = await StockAvailabilityProjectionV1.Physical(db, pool, cut, ct);
        var groups = physical.Where(item => item.Pool == pool).GroupBy(item => item.Root).OrderBy(group => group.Key).ToArray();
        var roots = groups.Select(group => group.Key).ToArray();
        var pending = await StockQuantityControlV1.PendingPurchaseRoots(db, cut)
            .Where(root => roots.Contains(root)).Distinct().ToArrayAsync(ct);
        if (pending.Length != roots.Length) return [];
        var blocked = new List<ReturnStockSpanV1>();
        var tasks = new List<Guid>();
        var heads = new List<object>();
        foreach (var group in groups)
        {
            var root = group.Key;
            var id = await store.ReceivedTask(root, cut, ct);
            if (id != null)
            {
                var (task, history) = await iqc.StockHistoryAsync(db, reader, id.Value, ct);
                if (task.StockRoot != root) return [];
                tasks.Add(task.Id);
                var current = history.Current;
                heads.Add(new { root, task.Id, history.Revision, decision = current?.Decision?.Reference });
                if (current?.Decision is { } decision && await store.Received(decision.StockKey, ct) is { } notice &&
                    notice.Task.Id == task.Id && notice.Decision.Reference == decision.Reference &&
                    await store.Result(notice, cut, ct) is { Receipt.State: "APPLIED" or "APPLIED_WITH_NONCURRENT_SUBJECTS" } result)
                {
                    var usable = await iqc.StockDecisionCurrentAsync(reader, task, current, ct);
                    if (usable == null) return [];
                    if (usable.Value)
                    {
                        heads.Add(new { result.Receipt.ApplicationId, result.InputDigest });
                        foreach (var span in StockIqcStoreV1.Split(notice, group.ToArray()))
                            if (span.PoolId == pool && span.Quality != "ACCEPTED")
                                blocked.Add(new(root, span.From, span.To));
                        continue;
                    }
                }
            }
            else heads.Add(new { root, state = "PENDING" });
            blocked.AddRange(group.Select(item => new ReturnStockSpanV1(root, RmaRangeSetV1.Text(item.Start), RmaRangeSetV1.Text(item.End))));
        }
        var identity = tasks.Count == 0 ? "PENDING" : string.Join("/", tasks.Select(task => task.ToString("D")));
        var version = IqcEvidenceV1.Digest(heads);
        var proof = new FulfilmentRefV1(StockIqcStoreV1.Consumer, identity, version,
            IqcEvidenceV1.Digest(new { db.CurrentTenantId, iqc.StockEnvironment, question, version, blocked }));
        var quality = new StockRestrictionCoverageV1(StockRestrictionKindV1.Quality, question, cut, proof, blocked.ToArray(),
            new(proof, Schema, Schema, pool.ToString("D"), version));
        async Task Check(CancellationToken token)
        {
            if (!await controls.CanUseAsync(db, reader, use, [pool], token)) throw StockBirthDisclosureV1.Hidden();
            foreach (var item in others)
                if (!await controls.CanDiscloseAsync(db, reader, item.NativeHead!, token)) throw StockBirthDisclosureV1.Hidden();
        }
        await Check(ct);
        reader.AtCommit(Check);
        return [.. others, quality];
    }
}
