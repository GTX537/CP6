using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.Reservations.RsvRules;
using static CP6.Core.Services.Wms.RmaFormalStoreV1;

namespace CP6.Core.Services.Wms.Reservations;

internal sealed partial class ReservationSessionV1
{
    // 外层已核对原号和现权。只有 OUT 的准确登记和同请求解析的正式名册可以参加采购拣货。
    internal static async Task<(StockIqcUseV1, IqcInspectionOwnerV1.ReservationBatch)> HoldPick(
        CP6Context db, OperationsAccessV1 parent, OperationsAccessV1 reader, OperationsAccessV1 actor,
        IStockControlSourceV1 provider, StockControlAdmissionV1 plan, StockActionInputV1 request,
        StockPostingSourceCutV1 address, Guid command, CancellationToken ct)
    {
        if (address.RootIds is not [var root]) throw Error("CROSS_ROOT_NOT_SUPPORTED",409);
        if (provider is not IReservationUseParticipantV1 { ReservationAuthority: ReservationAuthorityV1 authority } ||
            plan.ReservationPool != null || plan.Mode != "REAL") throw Error("USE_REGISTRATION_REQUIRED",409);
        if (plan.OriginalCommand != command) throw Error("STOCK_ORIGINAL_COMMAND_REQUIRED",409);
        var input = request.Input;
        var spans = input.GetProperty("spans").Deserialize<ReturnStockSpanV1[]>(RmaFormalStoreV1.Json)!;
        var allocation = input.GetProperty("allocationId").GetGuid();
        var revision = input.GetProperty("expectedClaimRevision").GetString()!;
        var identity = input.GetProperty("pickExecutionRef").Deserialize<FulfilmentRefV1>(RmaFormalStoreV1.Json);
        var locator = address.Canonical;
        await ReservationUseGateV1.Posting(db, actor, provider, locator, "PICK", address.Authority,
            plan.Source.Action.Scope, [new(plan.Subject, allocation, revision, spans, "ALLOCATED")], ct, identity);

        var store = new ReservationStoreV1(db, actor);
        var entry = await store.Entries.SingleOrDefaultAsync(x => x.Step == "use" && x.ClaimId == plan.Subject &&
            x.Producer == locator.Producer && x.SourceId == locator.ExecutionKey, ct) ?? throw Error("USE_REGISTRATION_REQUIRED",409);
        var use = entry.Value<RsvUse>();
        var r = await store.Request(entry.RequestId, ct);
        var s = r.Source;
        if (plan.Environment != r.Environment || plan.Mode != r.Mode || plan.Grant != r.Grant.Reference ||
            plan.Unit != r.Grant.Unit || plan.Ceiling != r.Grant.Granted || !Ref(use.Roster) ||
            use.Input.Legs.Any(l => l.AllocationId != allocation || l.BindingId != allocation || l.DemandSourceLineage != s.DemandRef))
            throw Error("SOURCE_BINDING_MISMATCH",409);
        var effect = await store.Latest(r.Id, ct) ?? throw Hidden();
        var position = await ReservationRangesV1.Position(db, effect, ct);
        if (effect.Stock.Subject != plan.Subject || !UseRanges(r, position, use.Input).SequenceEqual(use.Demand) ||
            position.Picked.Any(p => spans.Any(span => Overlap(span, p.Span!)))) throw Error("USE_BINDING_MISMATCH",409);

        var heads = await new ReservationRosterStoreV1(db).Heads(ReservationRosterStoreV1.ScopeId(db.CurrentTenantId, r, null), ct);
        if (!heads.TryGetValue("ROSTER", out var signed) || signed.Reference != use.Roster) throw Error("USE_FENCE_CHANGED",409);
        var until = signed.Members.Select(m => heads[m.Channel].Change.Until).Append(signed.Change.Until).Min();
        void CheckWindow(DateTimeOffset now)
        {
            if (!Valid(s.Validity, now)) throw Error("RESERVATION_EXPIRED");
            if (now >= until) throw Error("SOURCE_CURRENT_UNKNOWN",409);
        }

        var participant = authority.PickQuality(db);
        var source = participant?.ReservationSource(db, r.Environment);
        if (participant == null || source == null) throw Error("STOCK_RESTRICTION_COVERAGE_UNKNOWN",409);
        var original = new ReturnStockUseV1("RESERVE", s.Dimensions.OriginPurposeRef, s.DemandRef,
            s.Dimensions.TechnicalIdentity.RevisionRef);
        var batch = await participant.HoldReservation(reader, [root], original, address, command, spans, ct, CheckWindow);
        if (batch.Unknown.TryGetValue(root, out var reason))
        {
            if (reason == "IQC_CYCLE_EXPIRED") throw Error(reason,409);
            if (reason == "IQC_CURRENT_BLOCKED") throw Error("STOCK_QUALITY_NOT_RELEASED",422);
            throw Error("STOCK_RESTRICTION_COVERAGE_UNKNOWN",409);
        }
        if (batch.Voided.Contains(root)) throw Error("STOCK_QUALITY_NOT_RELEASED",422);
        var requested = new StockRequestedUseV1("PICK", original.PurposeRef, original.DemandRef, original.TechnicalRequirementRef);
        async Task<string> Verify(CancellationToken t)
        {
            var cut = await StockCommittedCutV1.Capture(db, t);
            if (await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_reservation_v1.entries WHERE tenant_id={db.CurrentTenantId}
                  AND request_id={r.Id} AND writer_xid=pg_current_xact_id_if_assigned()) AS "Value"
                """).SingleAsync(t)) throw Error("USE_FENCE_CHANGED",409);
            var pool = await StockReservationPoolV1.Capture(db, reader, s.Dimensions, t, cut);
            var evidence = await authority.ResolveAsync(db, actor, r.Reference, "use", null, false, t);
            ReservationAuthorityV1.RequireIdentity(db, actor, r, evidence);
            if (evidence!.Grant != r.Grant) throw Error("SOURCE_CURRENT_UNKNOWN",409);
            var checks = new List<object>();
            var positions = new List<ReturnStockSpanV1>();
            foreach (var (id, dimensions) in plan.Pools.OrderBy(x => x.Key))
            {
                var row = pool.Members.SingleOrDefault(x => x.RowId == id);
                if (row == null || row.Dimensions != dimensions || !row.Roots.Contains(root) || row.Blocked)
                    throw Error("STOCK_POOL_VERSION_CONFLICT",409);
                var eligible = evidence.Eligibility.SingleOrDefault(x => x.Root == root && x.Row == id);
                if (eligible == null || !eligible.LocationReady || !eligible.TechnicalUseAllowed ||
                    eligible.Warehouse != row.WarehouseId || eligible.Location != row.LocationId ||
                    eligible.Site != dimensions.SiteId || eligible.LotId != dimensions.Lot.LotId ||
                    eligible.Purpose != requested.PurposeRef) throw Error("STOCK_RANGE_RESTRICTED",422);
                var local = new List<ReturnStockSpanV1>();
                foreach (var item in await StockAvailabilityProjectionV1.Physical(db, id, cut, t))
                {
                    if (item.Root != root || item.Pool != id) continue;
                    if (item.Balance != 1) throw Error("STOCK_ROOT_POSITION_MISMATCH",409);
                    foreach (var span in spans)
                    {
                        var left = Math.Max(item.Start, Qty(span.From));
                        var right = Math.Min(item.End, Qty(span.To));
                        if (left < right) local.Add(new(root, Text(left), Text(right)));
                    }
                }
                if (local.Count == 0) throw Error("STOCK_ROOT_POSITION_MISMATCH",409);
                positions.AddRange(local);
                var question = new StockAvailabilityQuestionV1(id, "PICK", requested.PurposeRef.Id, requested);
                var answers = await source.ReadCoverage(db, reader, question, cut, batch, t, root);
                if (answers.Length == 0) throw Error("STOCK_RESTRICTION_COVERAGE_UNKNOWN",409);
                if (answers.Any(a => a.Blocked.Any(b => local.Any(l => Overlap(l, b)))))
                    throw Error("STOCK_RANGE_RESTRICTED",422);
                checks.Add(new { row, eligible.LocationRef, eligible.UseRef, ranges = SpanDigest(local.ToArray()),
                    restrictions = answers.OrderBy(a => a.Kind).Select(a => new { a.Kind, a.NativeHead, a.Blocked }) });
            }
            batch.RequireEffect(positions.ToArray());
            return Digest(checks);
        }
        var held = await Verify(ct);
        await batch.Select(root, ct);
        // 派生读门的提交回调先于外层最后一次授权等待，期限核对必须挂在真正的库存根上。
        if (parent.CheckReservationWindow != null || reader.CheckReservationWindow == null)
            throw StockProfileRegistryV1.Unproven();
        parent.CheckReservationWindow = reader.CheckReservationWindow;
        parent.AtCommit(async t =>
        {
            if (held != await Verify(t)) throw Error("USE_FENCE_CHANGED",409);
        });
        return (participant, batch);
    }
}

// 每次外层事务新建。仅在完整候选池确有采购待检根时解析请求中的质量参加者。
internal sealed class ReservationPurchaseQualityV1(CP6Context db, OperationsAccessV1 reader,
    IReservationAuthorityV1 original, Func<StockIqcUseV1?>? resolve, string step) : IStockRestrictionSourceV1
{
    private HashSet<Guid>? inspected;
    private readonly HashSet<Guid> pools = [];
    private readonly HashSet<Guid> mixed = [];
    private readonly HashSet<Guid> empty = [];
    private StockIqcRestrictionsV1? source;
    internal StockIqcUseV1? Participant { get; private set; }
    internal IqcInspectionOwnerV1.ReservationBatch? Batch { get; private set; }
    internal bool Active => inspected is { Count: > 0 };
    internal bool Inspected(Guid root) => inspected?.Contains(root) == true;
    internal bool PurchaseRow(Guid row) => pools.Contains(row) || empty.Contains(row);
    internal bool Mixed(Guid row) => mixed.Contains(row);
    // 冻结时有检验依据的行，限制来源仍接着却答不全，才是依据暂缺，重算的不同不能当成确定变化。
    // 冻结时就没有依据的行，缺来源与变化无关。来源已不再接入的，也不会自己恢复。
    private HashSet<string> relied = [];
    internal bool Incomplete { get; private set; }
    internal void Recheck(RsvPlan frozen)
    {
        relied = frozen.Dependencies.Where(x => x.Kind == "IQC").Select(x => x.Key).ToHashSet();
        Incomplete = false;
    }
    internal bool Unproven(Guid root) => Batch == null || Batch.Unknown.ContainsKey(root);
    private static OrderPriceCorrectionException Unknown() => new("STOCK_RESTRICTION_COVERAGE_UNKNOWN", 409);

    // 单独冻结已披露的采购质量头。整行资格还含路由、位置和外部限制，不能用它推断质量变化。
    internal static RsvDependency? Inspection(StockReservationRowV1 row, StockRestrictionCoverageV1[] coverage)
    {
        var proof = coverage.SingleOrDefault(x => x.Kind == StockRestrictionKindV1.Quality);
        if (proof?.CompleteSource is not { Owner: StockIqcStoreV1.Consumer } reference ||
            !RsvRules.Ref(reference) || proof.NativeHead?.NativeRef != reference) return null;
        return new("IQC", row.RowId.ToString("D"), row.Revision, RsvRules.Hash("RSV-IQC-1",
            new { reference, proof.Blocked, proof.NativeHead }));
    }

    internal async Task Hold(RsvRequest request, StockReservationPoolV1 pool, CancellationToken ct,
        RsvPreparation? preparation = null, StockPostingSourceCutV1? address = null)
    {
        if (inspected != null) return;
        var roots = pool.Members.SelectMany(m => m.Roots).Distinct().ToArray();
        inspected = [];
        if (roots.Length == 0) return;
        var cut = await StockCommittedCutV1.Capture(db, ct);
        var pending = await StockQuantityControlV1.PendingPurchaseRoots(db, cut)
            .Where(id => roots.Contains(id)).ToHashSetAsync(ct);
        // 成员向量包含历史根，只有当前在本行的实物才参加采购准入。整池账实校验仍由 Inspect 执行。
        foreach (var member in pool.Members.Where(m => m.Roots.Any(pending.Contains)))
        {
            var positions = await StockAvailabilityProjectionV1.Physical(db, member.RowId, cut, ct);
            var live = positions.Where(x => x.Pool == member.RowId).Select(x => x.Root).ToHashSet();
            if (live.Count == 0) empty.Add(member.RowId);
            if (!live.Overlaps(pending)) continue;
            pools.Add(member.RowId);
            if (!live.IsSubsetOf(pending)) mixed.Add(member.RowId);
            inspected.UnionWith(live.Where(pending.Contains));
        }
        if (!Active) return;
        Participant = resolve?.Invoke();
        source = request.Mode == "REAL" ? Participant?.ReservationSource(db, request.Environment) : null;
        if (step == "reservation" || source == null || Participant == null) return;
        var input = request.Source;
        var use = new ReturnStockUseV1("RESERVE", input.Dimensions.OriginPurposeRef, input.DemandRef,
            input.Dimensions.TechnicalIdentity.RevisionRef);
        try
        {
            Batch = await Participant.HoldReservation(reader, inspected.Order().ToArray(), use, address, preparation?.Command,
                preparation?.Plan.Spans ?? [], ct);
        }
        catch (OrderPriceCorrectionException e) when (step == "plan" && e.Message == "IQC_CYCLE_EXPIRED")
        {
            throw Unknown();
        }
    }

    internal Task<StockRestrictionCoverageV1[]> Current(Guid root, StockAvailabilityQuestionV1 question,
        StockCommittedCutV1 cut, CancellationToken ct) =>
        !Inspected(root) ? original.ReadAsync(db, reader, question, cut, ct) :
        source == null ? Task.FromResult<StockRestrictionCoverageV1[]>([]) :
        source.ReadCoverage(db, reader, question, cut, null, ct, root);

    public async Task<StockRestrictionCoverageV1[]> ReadAsync(CP6Context context, OperationsAccessV1 actor,
        StockAvailabilityQuestionV1 question, StockCommittedCutV1 cut, CancellationToken ct)
    {
        if (!ReferenceEquals(db, context) || !ReferenceEquals(reader, actor)) throw RsvRules.Hidden();
        if (empty.Contains(question.PoolId)) return [];
        if (!pools.Contains(question.PoolId)) return await original.ReadAsync(db, reader, question, cut, ct);
        if (source != null && Batch == null) throw Unknown();
        var coverage = source == null ? [] : await source.ReadCoverage(db, reader, question, cut, Batch, ct);
        Incomplete |= source != null && coverage.Length == 0 && relied.Contains(question.PoolId.ToString("D"));
        return coverage;
    }
}
