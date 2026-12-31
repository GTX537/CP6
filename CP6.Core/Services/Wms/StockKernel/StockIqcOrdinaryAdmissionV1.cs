using System.Data;
using System.Data.Common;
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
    // 仅用于共享目录和政策锁之前的单根取证。这里只列必须整笔中止的异常。
    private static bool LeafUnproven(OrderPriceCorrectionException error)
    {
        if (error.Status is 400 or 401 or 403 or 404 || error.GetBaseException() is DbException or OperationCanceledException)
            return false;
        if (error.Status >= 500)
            return error.Status == 503 && error.Message is
                "IQC_ORIGINAL_UNPROVEN" or "STOCK_QUALITY_ORIGINAL_UNPROVEN" or "IQC_OBSERVATION_HISTORY_UNPROVEN";
        if (error.Data[typeof(QualityPolicyResolutionV1)] is "UNKNOWN") return true;
        return error.Message is not (
            "NOT_FOUND_OR_NOT_VISIBLE" or "OBJECT_FORBIDDEN" or "QAP_EFFECT_NOT_AUTHORIZED" or
            "IQC_PROFESSIONAL_AUTHORITY_REVOKED" or "OWNER_PROTOCOL_NOT_READY" or "QUALITY_POLICY_CONTEXT_UNAVAILABLE" or
            "QUALITY_SPEC_ORIGINAL_UNAVAILABLE" or "IQC_PROFESSIONAL_PROGRAM_NOT_READY" or
            "IQC_PROFESSIONAL_SOURCE_NOT_READY" or "IQC_REUSE_RULE_UNAVAILABLE" or "TECHNICAL_RETRY" or
            "EXPECTED_MISMATCH" or "POOL_STALE" or "IQC_CURRENT_BLOCKED" or "IQC_TASK_HEAD_CHANGED" or
            "IQC_DISPOSITION_CHANGED" or "IQC_OBSERVATION_SET_CHANGED" or "IQC_CYCLE_CHANGED" or
            "IQC_REASSESSMENT_CHANGED" or "IQC_PROGRAM_CHANGED" or "IQC_PROFESSIONAL_EVIDENCE_CHANGED" or
            "IQC_REUSE_RULE_CHANGED" or "STOCK_POOL_COVERAGE_UNKNOWN" or "CONSUMER_RESULT_REQUIRED");
    }

    // 只在当前预留事务内交接。计划和准备没有动作地址，不能由它们签发使用。
    internal sealed record ReservationBatch(
        Func<Guid, StockCommittedCutV1, CancellationToken, Task<StockIqcResolutionV1>> Resolve,
        Func<OperationsAccessV1, StockPostingSourceCutV1, Guid, ReturnStockUseV1, CancellationToken, Task<StockGuard>> Begin,
        ReturnStockSpanV1[] Selected, IReadOnlyDictionary<Guid, string> Unknown, IReadOnlySet<Guid> Voided,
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
        ReturnStockSpanV1[] spans, CancellationToken ct, Action<DateTimeOffset>? checkUseWindow = null)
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
        var missingHeads = new Dictionary<Guid, string>();
        var unknown = roots.ToDictionary(root => root, _ => "IQC_ORIGINAL_UNPROVEN");
        void Exclude(Guid root, string reason)
        {
            unknown[root] = reason;
            proofs[root] = proofs[root] with { State = StockIqcStateV1.Missing };
        }
        var voided = new HashSet<Guid>();
        var candidates = new List<CommercialCheck>();
        foreach (var receipt in receipts)
        {
            var view = views[receipt.Receipt];
            var originals = new List<GrAcceptanceSourceV1>();
            foreach (var task in anchors.Values.Where(a => a.Receipt == receipt.Receipt).OrderBy(a => a.Part))
            {
                var root = task.StockRoot;
                StockIqcResolutionV1 proof;
                try
                {
                    proof = await Observe(task, cut, ct);
                    if (proof.State == StockIqcStateV1.Unapplied) unknown[root] = "PENDING";
                    if (proof.State == StockIqcStateV1.Inactive) unknown[root] = "IQC_CURRENT_BLOCKED";
                }
                catch (OrderPriceCorrectionException e) when (LeafUnproven(e))
                {
                    unknown[root] = e.Message;
                    missingHeads[root] = await MissingHead(task, cut, ct);
                    proof = new(StockIqcStateV1.Missing, cut);
                }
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
                try
                {
                    var chain = proof.Chain!;
                    var entry = chain.History.Current!;
                    var gr = await Dispositions.Delivery(chain.Latest.Id, entry.Decision!.GrKey, ct) ?? throw Hidden();
                    originals.Add(CommercialOriginal(chain.Latest, chain.History, entry, gr).Source);
                }
                catch (OrderPriceCorrectionException e) when (LeafUnproven(e))
                {
                    Exclude(root, e.Message);
                }
            }
            if (view.Scope.All(s => s.Effective.Length == 0))
            {
                if (originals.Count != 0) throw StockIqcChainV1.Conflict();
                await purchase.RequireEmptyScope(receipt, view, ct);
                continue;
            }
            var (_, batch) = await HoldCommercialOriginals(db, reader, receipt, view, originals.ToArray(), ct,
                (part, reason) => Exclude(anchors.Values.Single(a => a.Receipt == receipt.Receipt && a.Part == part).StockRoot, reason));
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
                    Exclude(task.StockRoot, resolution.Reason ?? "IQC_INSPECTION_NOT_REQUIRED");
                else if (resolution.Policy != task.Policy.Policy || resolution.Plan != task.Policy.Plan ||
                    QualityPolicyRules.Digest(resolution.Sampling) != QualityPolicyRules.Digest(task.Policy.Sampling))
                    Exclude(task.StockRoot, "IQC_TASK_BASIS_CHANGED");
            }
            catch (OrderPriceCorrectionException e) when (LeafUnproven(e))
            {
                Exclude(task.StockRoot, e.Message);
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
                if (QualityPolicyRules.Digest(programs[i]) != QualityPolicyRules.Digest(task.Program))
                    throw Invalid("IQC_TASK_BASIS_CHANGED", 409);
                object intent = decision.Reference;
                if (address != null && selected.Contains(task.StockRoot))
                {
                    var notice = proofs[task.StockRoot].Chain!.Head!;
                    var action = address.WriteKind switch
                    {
                        "CLAIM_ALLOCATE" => "ALLOCATE", "CLAIM_PICK" => "PICK",
                        "CLAIM_CREATE" or "CLAIM_BACKING" or "CLAIM_REBIND" => "RESERVE",
                        _ => throw StockIqcChainV1.Conflict()
                    };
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
            catch (OrderPriceCorrectionException e) when (LeafUnproven(e))
            {
                Exclude(task.StockRoot, e.Message);
            }
        }

        // 共享锁前先用锁后的同一判断筛一遍。不符只排除这一批，并保留原因。
        for (var i = 0; i < checks.Length; i++)
        {
            var root = checks[i].Task.StockRoot;
            if (proofs[root].State != StockIqcStateV1.Current) continue;
            try { await RequireLeaf(i, await plans[i].Preview(ct), prior[i]?.Ready, ct); }
            catch (OrderPriceCorrectionException e) when (LeafUnproven(e) ||
                e.Message is "IQC_REASSESSMENT_CHANGED" or "IQC_CYCLE_CHANGED")
            {
                Exclude(root, e.Message);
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
            // 锁前已筛过，此时仍不符说明其间有变化。确认、复读和实际使用均须整笔成功。
            await RequireLeaf(i, admission, prior[i] is { } pending ? await pending.Confirm(ct) : null, ct);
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

        // 一次读钟判断所有候选，只有实际选中的根参加末次授权等待后的窗口检查。
        var observedAt = await Now(ct);
        foreach (var (root, window) in windows)
            if (observedAt < window.From || observedAt >= window.Until)
            {
                Exclude(root, proofs[root].Chain!.Latest.Cycle is { } cycle &&
                    (observedAt < cycle.From || observedAt >= cycle.Until) ? "IQC_CYCLE_EXPIRED" : "EXPIRED");
            }
        Guid? bound = null;
        reader.AtCommit(async t =>
        {
            await scope.ValidateAsync(lease, t);
            await StockIqcStoreV1.RequireReadableHistory(db, reader, roots, await StockCommittedCutV1.Capture(db, t), t);
            await CheckTime(t);
        });
        return new(Resolve, Begin, spans.ToArray(), unknown, voided, Select);

        async Task RequireLeaf(int i, QualityPolicyOwnerV1.EnlistedPurchaseAdmission admission,
            PreparedReassessment? ready, CancellationToken token)
        {
            var b = checks[i];
            var task = b.Task;
            if (ready != null)
            {
                await VerifyCycle(task, b.Reassessment!.History, ready, false, token);
                if (!MatchesCurrent(task, admission.Selection, programs[i], b.Trace!.Last!.ScopeTag,
                    b.Held.StockOperation, b.Held.StockRoot.RootId, b.Held.InboundRequest))
                    throw Invalid("IQC_TASK_BASIS_CHANGED", 409);
            }
            else RequireCurrent(task, b.Held, admission, programs[i]);
            var head = admission.Family.Heads.SingleOrDefault(h => h.FamilyId == task.Context.FamilyId);
            if (head == null || !MatchesDisposition(b.Entry, b.Snapshot, head, permissions[i])) throw StockIqcChainV1.Conflict();
            var ranges = b.Entry.Decision!.Partition.Where(s => s.Quality == "ACCEPTED").Select(s => s.Range).ToArray();
            if (ranges.Length > 0 && !QualityPolicyOwnerV1.AllowsOrdinaryUse(admission.Family, task.Context.FamilyId,
                b.Entry.Decision.Reference, ranges, true)) throw StockIqcChainV1.Conflict();
        }

        Task<DateTimeOffset> Now(CancellationToken token) => db.Database.SqlQueryRaw<DateTimeOffset>(
            """SELECT pg_catalog.clock_timestamp() AS "Value" """).SingleAsync(token);

        async Task Select(Guid root, CancellationToken token)
        {
            if (bound == root) return;
            if (bound != null || !windows.ContainsKey(root) || unknown.ContainsKey(root) ||
                address != null && !selected.Contains(root)) throw Invalid("POOL_STALE", 409);
            bound = root;
            // 最后一次授权等待之后仍由预留按相同数据库时点和相同原因复核。
            reader.CheckReservationWindow = CheckTime;
            await RecheckAtCommit(reader, gate, checks.Single(b => b.Task.StockRoot == root), token);
        }

        async Task CheckTime(CancellationToken token)
        {
            var now = await Now(token);
            if (windows.Any(x => unknown.ContainsKey(x.Key) && now >= x.Value.From && now < x.Value.Until))
                throw Invalid("POOL_STALE", 409);
            if (bound is not { } root) return;
            var window = windows[root];
            if (now < window.From || now >= window.Until)
                throw Invalid(proofs[root].Chain!.Latest.Cycle is { } cycle && (now < cycle.From || now >= cycle.Until)
                    ? "IQC_CYCLE_EXPIRED" : "STOCK_RESTRICTION_COVERAGE_UNKNOWN", 409);
            checkUseWindow?.Invoke(now);
        }

        async Task<StockIqcResolutionV1> Observe(IqcFrozenTaskV1 anchor, StockCommittedCutV1 snapshot, CancellationToken token)
        {
            var chain = await StockChainAsync(reader, anchor, snapshot, token);
            return await Application(chain, snapshot, token);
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

        // 无法解出原件的根始终不可选。锁后只比对其已提交任务、决定头和收件集合，不再降级异常。
        async Task<string> MissingHead(IqcFrozenTaskV1 task, StockCommittedCutV1 snapshot, CancellationToken token)
        {
            var point = snapshot.For(db);
            var heads = await db.Database.SqlQuery<string>($"""
                SELECT t.digest || '/' || COALESCE(d.digest, '') AS "Value"
                FROM cp6_wms_iqc_v1.tasks t LEFT JOIN cp6_wms_iqc_v1.dispositions d
                  ON (d.tenant_id,d.environment_id,d.task_id)=(t.tenant_id,t.environment_id,t.id)
                 AND d.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
                 AND pg_visible_in_snapshot(d.writer_xid,{point}::pg_snapshot)
                WHERE t.tenant_id={db.CurrentTenantId} AND t.environment_id={task.Environment}
                  AND t.receipt_id={task.Receipt} AND t.part_id={task.Part}
                  AND t.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
                  AND pg_visible_in_snapshot(t.writer_xid,{point}::pg_snapshot)
                ORDER BY t.cycle,d.revision
                """).ToArrayAsync(token);
            var received = await inventory.ReceivedTasks(task.StockRoot, snapshot, token);
            return IqcEvidenceV1.Digest(new { heads, received = received.Order().ToArray() });
        }

        async Task<StockIqcResolutionV1> Resolve(Guid root, StockCommittedCutV1 snapshot, CancellationToken token)
        {
            if (!ReferenceEquals(tx, db.Database.CurrentTransaction) || !roots.Contains(root)) throw Hidden();
            if (!proofs.TryGetValue(root, out var saved))
            {
                if ((await inventory.ReceivedTasks(root, snapshot, token)).Length != 0) throw StockIqcChainV1.Conflict();
                return new(StockIqcStateV1.Unapplied, snapshot);
            }
            if (saved.Chain == null)
            {
                if (await MissingHead(anchors[root], snapshot, token) != missingHeads[root] ||
                    await IqcCycleStoreV1.Staged(db, anchors[root], token)) throw StockIqcChainV1.Conflict();
                return saved with { Cut = snapshot };
            }
            var observed = await Observe(anchors[root], snapshot, token);
            if (observed.Chain is not { } chain || chain.Latest.Id != saved.Chain.Latest.Id ||
                chain.History.Revision != saved.Chain.History.Revision ||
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
