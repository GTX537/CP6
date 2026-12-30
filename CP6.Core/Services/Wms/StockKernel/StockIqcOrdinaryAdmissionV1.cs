using System.Data;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using static CP6.Core.Services.Mes.QualityEffectCoordinatesV1;

namespace CP6.Core.Services.Wms;

public sealed partial class IqcInspectionOwnerV1
{
    private enum ReservationCheck { Application, Basis, Program, Current }

    // 仅在逐根取证处过滤。共享锁、确认头、实际使用和提交复核不走此表，未知原因原样中止。
    private static bool LeafUnproven(ReservationCheck check, OrderPriceCorrectionException error)
    {
        if (error.Status is 400 or 401 or 403 or 404) return false;
        if (error.Status >= 500)
            return error.Status == 503 && error.Message is
                "IQC_ORIGINAL_UNPROVEN" or "STOCK_QUALITY_ORIGINAL_UNPROVEN" or "IQC_OBSERVATION_HISTORY_UNPROVEN";
        return error.Message switch
        {
            "STOCK_QUALITY_INPUT_CONFLICT" or "IQC_APPLICATION_MISMATCH" or "IQC_MAPPING_INCOMPLETE" or
                "UNIT_NOT_EXACT" or "SCOPE_NOT_COVERED" => true,

            // 初检按解析结果返回原因，重检直接抛出同一原因。停用后可能查不到任何适用规则。
            "EXPIRED" or "NO_RULE" or "CONFLICT" or "INCOMPLETE_RULE_SET" or "IQC_INSPECTION_NOT_REQUIRED" or
                "POLICY_SCOPE_MISMATCH" or "PLAN_NOT_FROZEN" or "PLAN_MISSING" or "PLAN_COVERAGE_GAP" or
                "GROUND_MISSING" or "GROUND_NOT_APPROVED" or "GROUND_BASIS_MISSING" or "UNSUPPORTED_PLAN" or
                "UNSUPPORTED_BUDGET" or "MANDATORY_NOT_WAIVABLE" or "NO_APPLICABLE_WAIVER" or
                "WAIVER_AUTHORITY_MISSING" or "REQUIREMENT_NOT_APPLICABLE_UNPROVEN" => check == ReservationCheck.Basis,

            "PROFESSIONAL_BASIS_MISSING" or "PROFESSIONAL_SCOPE_MISMATCH" or "PURPOSE_UNPROVEN" or
                "SUPPLIER_SCOPE_UNPROVEN" or "QUALITY_REQUIREMENTS_INCOMPLETE" or "QUALITY_REQUIREMENT_SCOPE_MISMATCH" or
                "QUALITY_REQUIREMENT_CONFLICT" or "TECHNICAL_BINDING_MISMATCH" or "TECHNICAL_MEMBER_CHANGED" or
                "TECHNICAL_NA_UNPROVEN" or "TECHNICAL_NA_AUTHORITY_UNREGISTERED" => check == ReservationCheck.Basis,

            "QAP_SOURCE_MISMATCH" or "QAP_SOURCE_UNAVAILABLE" or "SOURCE_QUANTITY_MISMATCH" or
                "COMMERCIAL_POLICY_UNAVAILABLE" or "EFFECT_MAPPING_INCOMPLETE" or "EFFECT_MAPPING_UNAVAILABLE" or
                "COORDINATE_NOT_AUTHORIZED" or "UNIT_SOURCE_CHANGED" or "DEV_CLAIM_SCOPE_MISMATCH" or
                "INCOMPLETE_POPULATION" or "MEMBER_SET_INCOMPLETE" or "MEMBER_SET_CONFLICT" or
                "FAMILY_CURRENT_UNAVAILABLE" => check == ReservationCheck.Basis,

            "IQC_PROFESSIONAL_PROGRAM_UNPROVEN" or "IQC_OBSERVATION_PROGRAM_UNPROVEN" or
                "IQC_SAMPLING_POPULATION_UNPROVEN" or "IQC_POINT_TEMPLATE_UNPROVEN" or "IQC_MEMBER_UNPROVEN" or
                "IQC_REASSESSMENT_PREDECESSOR_REQUIRED" or "IQC_REASSESSMENT_INCOMPLETE" or "IQC_RESULT_INCOMPLETE" or
                "IQC_REUSE_METHOD_MISMATCH" or "IQC_FAILED_OBSERVATION_REQUIRED" or "IQC_FAILED_REVIEW_REQUIRED"
                => check is ReservationCheck.Basis or ReservationCheck.Program,
            "STALE_FAMILY_PROOF" => check is ReservationCheck.Basis or ReservationCheck.Current,
            "IQC_TASK_BASIS_CHANGED" or "IQC_REASSESSMENT_CHANGED" => check == ReservationCheck.Current,
            _ => false
        };
    }

    // 只在当前预留事务内交接。计划和准备没有动作地址，不能由它们签发使用。
    internal sealed record ReservationBatch(
        Func<Guid, StockCommittedCutV1, CancellationToken, Task<StockIqcResolutionV1>> Resolve,
        Func<OperationsAccessV1, StockPostingSourceCutV1, Guid, ReturnStockUseV1, CancellationToken, Task<StockGuard>> Begin,
        ReturnStockSpanV1[] Selected, IReadOnlySet<Guid> Unknown, IReadOnlySet<Guid> Voided,
        Func<Guid, CancellationToken, Task> Select)
    {
        internal void RequireEffect(ReturnStockSpanV1[] actual)
        {
            if (Selected.Length == 0 || actual.Length == 0 || Selected.Any(x => x.RootId != Selected[0].RootId) ||
                actual.Any(x => x.RootId != Selected[0].RootId) ||
                !StockIqcUseV1.Local(actual).SequenceEqual(StockIqcUseV1.Local(Selected)))
                throw StockIqcChainV1.Conflict();
        }
    }

    internal async Task<ReservationBatch> HoldReservationAsync(CP6Context context, OperationsAccessV1 reader,
        Guid[] roots, ReturnStockUseV1 requested, StockPostingSourceCutV1? address, Guid? command,
        ReturnStockSpanV1[] spans, CancellationToken ct)
    {
        var tx = db.Database.CurrentTransaction;
        if (!ReferenceEquals(db, context) || !reader.OwnsContext(db) || !scope.Owns(db) || !owner.Owns(db) ||
            tx == null || tx.GetDbTransaction().IsolationLevel != IsolationLevel.ReadCommitted ||
            !reader.HoldsWriteFence || (address == null) != (command == null)) throw Hidden();
        var lease = await scope.AcquireAsync(ct);
        var gate = await owner.AuthorityAsync(Resource, "query", ct);
        if (gate.Actor.UserId != reader.ActorId) throw Hidden();
        RequireTaskScope(gate);
        var inventory = new StockIqcStoreV1(db, scope.EnvironmentId);
        var before = await StockCommittedCutV1.Capture(db, ct);
        await StockIqcStoreV1.RequireReadableHistory(db, reader, roots, before, ct);
        var anchors = new Dictionary<Guid, IqcFrozenTaskV1>();
        foreach (var root in roots)
        {
            var ids = await inventory.ReceivedTasks(root, before, ct);
            if (ids.Length == 0) continue;
            var task = TaskFrom(await Store.TaskAsync(ids[0], ct) ?? throw Hidden());
            if (task.StockRoot != root || task.Environment != scope.EnvironmentId || task.Id != ids[0]) throw Hidden();
            anchors.Add(root, task);
        }

        var receipts = await purchase.HoldMoveReceiptsAsync(reader, scope, lease,
            anchors.Values.Select(t => t.Receipt).ToArray(), ct);
        await inbound.HoldReservationPrefixAsync(reader, receipts, address, ct);
        var cut = await StockCommittedCutV1.Capture(db, ct);
        var views = new Dictionary<Guid, GoodsReceiptViewV1>();
        foreach (var receipt in receipts)
            views.Add(receipt.Receipt, await purchase.LockedScope(receipt, cut.For(db), ct));
        var unchanged = receipts.Where(r => views[r.Receipt].Commercial != "VOID_SUCCESSOR").ToArray();
        if (unchanged.Length != 0)
        {
            var check = await purchase.DiscloseMoveReceiptsAsync(reader, unchanged, ct);
            reader.AtCommit(async t => await check((await StockCommittedCutV1.Capture(db, t)).For(db), t));
        }

        var proofs = new Dictionary<Guid, StockIqcResolutionV1>();
        var unknown = roots.ToHashSet();
        var voided = new HashSet<Guid>();
        var candidates = new List<CommercialCheck>();
        foreach (var receipt in receipts)
        {
            var view = views[receipt.Receipt];
            var originals = new List<GrAcceptanceSourceV1>();
            foreach (var task in anchors.Values.Where(a => a.Receipt == receipt.Receipt).OrderBy(a => a.Part))
            {
                var root = task.StockRoot;
                var proof = await Observe(task, cut, ct);
                proofs.Add(root, proof);
                // 以本叶已锁定的作废范围为准。同单仍有其他有效叶时也要独立排除。
                if (view.Commercial == "VOID_SUCCESSOR" && view.Scope.SingleOrDefault(s => s.PartId == task.Part)
                    is { Effective.Length: 0, Excluded.Length: > 0 })
                {
                    if (proof.State == StockIqcStateV1.Current) throw StockIqcChainV1.Conflict();
                    voided.Add(root);
                    unknown.Remove(root);
                    continue;
                }
                if (proof.State != StockIqcStateV1.Current) continue;
                var chain = proof.Chain!;
                var entry = chain.History.Current!;
                var gr = await Dispositions.Delivery(chain.Latest.Id, entry.Decision!.GrKey, ct) ?? throw Hidden();
                originals.Add(CommercialOriginal(chain.Latest, chain.History, entry, gr).Source);
            }
            if (view.Scope.All(s => s.Effective.Length == 0))
            {
                if (originals.Count != 0) throw StockIqcChainV1.Conflict();
                await purchase.RequireEmptyScope(receipt, view, ct);
                continue;
            }
            var (_, batch) = await HoldCommercialOriginals(db, reader, receipt, view, originals.ToArray(), ct);
            candidates.AddRange(batch);
        }

        await EngineeringBaselineSourceFenceV1.Begin(db, ct);
        var checks = candidates.OrderBy(b => b.Task.Part).ToArray();
        var plans = new QualityPolicyOwnerV1.PendingPolicy[checks.Length];
        var prior = new PendingReassessment?[checks.Length];
        var programs = new IqcObservationProgramV1[checks.Length];
        var permissions = new IqcProfessionalCutV1[checks.Length];
        var selected = spans.Select(s => s.RootId).Distinct().ToArray();
        if (selected.Any(roots.Contains) && selected.Length != 1) throw StockIqcChainV1.Conflict();
        QualityStockAdmissionV1? writer = null;
        var windows = new Dictionary<Guid, (DateTimeOffset From, DateTimeOffset Until)>();
        for (var i = 0; i < checks.Length; i++)
        {
            var b = checks[i];
            var task = b.Task;
            try
            {
                var chain = proofs[task.StockRoot].Chain!;
                if (b.Trace is { } trace)
                {
                    if (chain.Tasks.Skip(1).Any(t => !trace.Changes.Any(c =>
                        IqcEvidenceV1.Digest(c) == IqcEvidenceV1.Digest(t.Cycle!.Range)))) throw StockIqcChainV1.Conflict();
                    proofs[task.StockRoot] = proofs[task.StockRoot] with { Scope = trace };
                }
                if (b.Reassessment is { } corrected)
                {
                    var cycle = task.Cycle ?? throw Hidden();
                    var pending = await PlanReassessment(reader, gate, lease, cycle.Approval.TaskId,
                        "VERIFY", null, ct, null, false, corrected.History.DirectoryRevision ?? throw Hidden(), null, corrected);
                    if (pending.Part != task.Part) throw Hidden();
                    prior[i] = pending;
                    plans[i] = pending.Policy;
                }
                else
                {
                    if (task.Cycle != null) throw StockIqcChainV1.Conflict();
                    plans[i] = await quality.PlanUnchangedCommercial(reader, b.Held, ct);
                }
                var resolution = plans[i].Resolution;
                if (resolution.Mode != "REQUIRED")
                    throw Invalid(resolution.Reason ?? "IQC_INSPECTION_NOT_REQUIRED");
            }
            catch (OrderPriceCorrectionException e) when (LeafUnproven(ReservationCheck.Basis, e))
            {
                proofs[task.StockRoot] = proofs[task.StockRoot] with { State = StockIqcStateV1.Missing };
            }
        }
        for (var i = 0; i < checks.Length; i++)
        {
            var b = checks[i];
            var task = b.Task;
            if (proofs[task.StockRoot].State != StockIqcStateV1.Current) continue;
            var decision = b.Entry.Decision!;
            try
            {
                programs[i] = await HoldProgram(reader, b.Held, plans[i].Resolution, ct);
                object intent = decision.Reference;
                if (address != null && selected.Contains(task.StockRoot))
                {
                    var notice = proofs[task.StockRoot].Chain!.Head!;
                    var action = address.WriteKind == "CLAIM_ALLOCATE" ? "ALLOCATE" : "RESERVE";
                    var effect = StockIqcUseV1.Ordinary(task, decision, command!.Value, action);
                    var physical = StockIqcUseV1.Local(spans);
                    var accepted = proofs[task.StockRoot].Application!.AcceptedOnHand();
                    if (accepted.Length == 0 || !Covers(accepted, physical)) throw StockIqcChainV1.Conflict();
                    var local = notice.Scale.InspectionForUse(task, physical);
                    intent = new { effect, local, businessDigest = address.BusinessDigest };
                    writer = await quality.HoldIqcStockWriterAsync(reader, effect, local, ct);
                    if (writer.Disposition != decision.Reference) throw StockIqcChainV1.Conflict();
                }
                permissions[i] = await HoldAction(reader, DispositionRequest(task, b.Snapshot, "FINAL_CURRENT",
                    b.Entry.Packet, b.Entry.Review, intent), ct);
            }
            catch (OrderPriceCorrectionException e) when (LeafUnproven(ReservationCheck.Program, e))
            {
                proofs[task.StockRoot] = proofs[task.StockRoot] with { State = StockIqcStateV1.Missing };
            }
        }

        var readyIndices = Enumerable.Range(0, checks.Length)
            .Where(i => proofs[checks[i].Task.StockRoot].State == StockIqcStateV1.Current).ToArray();
        var policies = readyIndices.Length == 0 ? [] :
            await quality.HoldPlannedPolicies(readyIndices.Select(i => plans[i]).ToArray(), false, ct);
        foreach (var part in anchors.Values.Select(t => t.Part).Distinct().Order()) await Store.HoldTask(part, ct);
        for (var position = 0; position < readyIndices.Length; position++)
        {
            var i = readyIndices[position];
            var b = checks[i];
            var task = b.Task;
            var admission = policies[position];
            // 锁后重读若发现头已推进或本事务暂存，必须中止。核对原批准是否仍适用才按单根处理。
            var ready = prior[i] is { } pending ? await pending.Confirm(ct) : null;
            try
            {
                if (ready != null)
                {
                    await VerifyCycle(task, b.Reassessment!.History, ready, false, ct);
                    if (!MatchesCurrent(task, admission.Selection, programs[i], b.Trace!.Last!.ScopeTag,
                        b.Held.StockOperation, b.Held.StockRoot.RootId, b.Held.InboundRequest)) throw StockIqcChainV1.Conflict();
                }
                else RequireCurrent(task, b.Held, admission, programs[i]);
                var head = admission.Family.Heads.SingleOrDefault(h => h.FamilyId == task.Context.FamilyId);
                if (head == null || !MatchesDisposition(b.Entry, b.Snapshot, head, permissions[i])) throw StockIqcChainV1.Conflict();
                var ranges = b.Entry.Decision!.Partition.Where(s => s.Quality == "ACCEPTED").Select(s => s.Range).ToArray();
                if (ranges.Length > 0 && !QualityPolicyOwnerV1.AllowsOrdinaryUse(admission.Family, task.Context.FamilyId,
                    b.Entry.Decision.Reference, ranges, true)) throw StockIqcChainV1.Conflict();
                unknown.Remove(task.StockRoot);
                if (!permissions[i].EvaluationUsable)
                {
                    proofs[task.StockRoot] = proofs[task.StockRoot] with { State = StockIqcStateV1.Inactive };
                    continue;
                }
                // 首检已应用后只核商业起日。更正后的重检窗已经包含该次商业依据的起止日。
                var policy = admission.Selection.Context!.Binding.Scope;
                var commercial = admission.Evidence.Commercial;
                var from = commercial.ValidFrom > policy.From ? commercial.ValidFrom : policy.From;
                var until = policy.Until;
                if (task.Cycle is { } cycle)
                {
                    if (cycle.From > from) from = cycle.From;
                    if (cycle.Until < until) until = cycle.Until;
                }
                windows.Add(task.StockRoot, (from, until));
            }
            catch (OrderPriceCorrectionException e) when (LeafUnproven(ReservationCheck.Current, e))
            {
                proofs[task.StockRoot] = proofs[task.StockRoot] with { State = StockIqcStateV1.Missing };
            }
        }

        // 一次读钟判断所有候选，只有实际选中的根参加末次授权等待后的窗口检查。
        var observedAt = await Now(ct);
        foreach (var (root, window) in windows)
            if (observedAt < window.From || observedAt >= window.Until)
            {
                unknown.Add(root);
                proofs[root] = proofs[root] with { State = StockIqcStateV1.Missing };
            }
        Guid? bound = null;
        reader.AtCommit(async t =>
        {
            await scope.ValidateAsync(lease, t);
            await StockIqcStoreV1.RequireReadableHistory(db, reader, roots, await StockCommittedCutV1.Capture(db, t), t);
            await CheckTime(t);
        });
        return new(Resolve, Begin, spans.ToArray(), unknown, voided, Select);

        Task<DateTimeOffset> Now(CancellationToken token) => db.Database.SqlQueryRaw<DateTimeOffset>(
            """SELECT pg_catalog.clock_timestamp() AS "Value" """).SingleAsync(token);

        async Task Select(Guid root, CancellationToken token)
        {
            if (bound == root) return;
            if (bound != null || !windows.ContainsKey(root) || unknown.Contains(root) ||
                address != null && !selected.Contains(root)) throw Invalid("POOL_STALE", 409);
            bound = root;
            // 最后一次授权等待之后仍由预留按相同数据库时点和相同原因复核。
            reader.CheckReservationWindow = CheckTime;
            await RecheckAtCommit(reader, gate, checks.Single(b => b.Task.StockRoot == root), token);
        }

        async Task CheckTime(CancellationToken token)
        {
            var now = await Now(token);
            if (windows.Any(x => unknown.Contains(x.Key) && now >= x.Value.From && now < x.Value.Until))
                throw Invalid("POOL_STALE", 409);
            if (bound is not { } root) return;
            var window = windows[root];
            if (now < window.From || now >= window.Until)
                throw Invalid(proofs[root].Chain!.Latest.Cycle is { } cycle && (now < cycle.From || now >= cycle.Until)
                    ? "IQC_CYCLE_EXPIRED" : "STOCK_RESTRICTION_COVERAGE_UNKNOWN", 409);
        }

        async Task<StockIqcResolutionV1> Observe(IqcFrozenTaskV1 anchor, StockCommittedCutV1 snapshot, CancellationToken token)
        {
            try
            {
                var chain = await StockChainAsync(reader, anchor, snapshot, token);
                return await Application(chain, snapshot, token);
            }
            catch (OrderPriceCorrectionException e) when (LeafUnproven(ReservationCheck.Application, e))
            {
                return new(StockIqcStateV1.Missing, snapshot);
            }
        }

        async Task<StockIqcResolutionV1> Application(StockIqcChainV1 chain, StockCommittedCutV1 snapshot, CancellationToken token)
        {
            var ids = await inventory.ReceivedTasks(chain.Root.StockRoot, snapshot, token);
            if (ids.Length == 0 || ids.Except(chain.Tasks.Select(t => t.Id)).Any()) throw StockIqcChainV1.Conflict();
            if (chain.History.Current == null || chain.Head is not { } notice ||
                chain.History.Latest is { State: "FROZEN" or "APPROVED", Packet.Kind: "WITHDRAW" })
                return new(StockIqcStateV1.Inactive, snapshot, chain);
            if (await inventory.Received(notice.Delivery.Key, token, snapshot) is not { } received)
                return new(StockIqcStateV1.Unapplied, snapshot, chain);
            chain.Require(received);
            var result = await chain.Processed(db, reader, notice, snapshot, token);
            if (result == null) return new(StockIqcStateV1.Unapplied, snapshot, chain);
            if (result.Receipt.ApplicationId == null || !await chain.Ready(db, reader, notice, snapshot, token))
                throw StockIqcChainV1.Conflict();
            return new(StockIqcStateV1.Current, snapshot, chain, Application: result);
        }

        async Task<StockIqcResolutionV1> Resolve(Guid root, StockCommittedCutV1 snapshot, CancellationToken token)
        {
            if (!ReferenceEquals(tx, db.Database.CurrentTransaction) || !roots.Contains(root)) throw Hidden();
            if (!proofs.TryGetValue(root, out var saved))
            {
                if ((await inventory.ReceivedTasks(root, snapshot, token)).Length != 0) throw StockIqcChainV1.Conflict();
                return new(StockIqcStateV1.Unapplied, snapshot);
            }
            var observed = await Observe(anchors[root], snapshot, token);
            if (observed.Chain == null && saved.Chain == null) return observed;
            if (observed.Chain is not { } chain || saved.Chain == null) throw StockIqcChainV1.Conflict();
            if (chain.Latest.Id != saved.Chain!.Latest.Id || chain.History.Revision != saved.Chain.History.Revision ||
                chain.History.Latest?.Id != saved.Chain.History.Latest?.Id || chain.Head?.Decision.Reference != saved.Chain.Head?.Decision.Reference ||
                observed.Application?.InputDigest != saved.Application?.InputDigest ||
                await IqcCycleStoreV1.Staged(db, chain.Latest, token)) throw StockIqcChainV1.Conflict();
            return saved with { Cut = snapshot, Chain = chain, Application = observed.Application };
        }

        async Task<StockGuard> Begin(OperationsAccessV1 actor, StockPostingSourceCutV1 actual, Guid id,
            ReturnStockUseV1 use, CancellationToken token)
        {
            if (writer == null || !actor.OwnsContext(db) || actor.ActorId != reader.ActorId ||
                !ReferenceEquals(tx, db.Database.CurrentTransaction) || command != id || use != requested ||
                address == null || RmaFormalStoreV1.Digest(address) != RmaFormalStoreV1.Digest(actual) ||
                selected.Length != 1 || selected[0] != bound || proofs[selected[0]].State != StockIqcStateV1.Current)
                throw StockIqcChainV1.Conflict();
            var index = Array.FindIndex(readyIndices, i => checks[i].Task.StockRoot == selected[0]);
            var check = checks[readyIndices[index]];
            var map = check.Task.Context.Mapping;
            if (map.LocalUnit != map.CanonicalUnit) throw StockIqcChainV1.Conflict();
            var canonical = Image(map, writer.Local, n => n, policies[index].Evidence.Population.Population.UnitKind == "DISCRETE");
            RequireAccepted(check.Entry.Decision!, policies[index], canonical);
            await CheckTime(token);
            var policy = await quality.BeginIqcStockUseAsync(reader, policies[index], writer, canonical, actual.BusinessDigest, token);
            var guard = new StockGuard(check.Task.Id, check.Entry.Decision!.Reference, policy);
            reader.AtCommit(async t =>
            {
                if (policy.ExpectedUse is not { } fact || !await Dispositions.MatchesWrittenUse(guard.TaskId, guard.Index(fact), t))
                    throw Invalid("CONSUMER_RESULT_REQUIRED");
                await CheckTime(t);
            });
            return guard;
        }
    }
}
