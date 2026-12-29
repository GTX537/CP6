using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Mes.QualityPolicyRules;

namespace CP6.Core.Services.Wms;

public sealed partial class IqcInspectionOwnerV1
{
    private sealed record MoveLeaf(IqcPurchaseSourceV1.Held Source, ReturnStockQualityV1 Original,
        QualityResolutionOriginalV1? Saved);

    internal async Task<StockMoveAdmissionV1?> HoldPurchaseMoveAsync(CP6Context transaction, OperationsAccessV1 reader,
        StockMoveAdmissionV1.Birth[] births, Func<CancellationToken, Task<StockPostingSourceCutV1>> execution, CancellationToken ct,
        StockMoveBatchV1? move = null)
    {
        if (!ReferenceEquals(transaction, db) || !owner.Owns(db) || !reader.OwnsContext(db) || !scope.Owns(db))
            throw Hidden();
        var lease = await scope.AcquireAsync(ct);
        var gate = await owner.AuthorityAsync(Resource, "query", ct);
        if (gate.Actor.UserId != reader.ActorId) throw Hidden();
        RequireTaskScope(gate);
        if (move != null) await move.HoldAsync(ct);
        var receipts = await purchase.HoldMoveReceiptsAsync(reader, scope, lease, births.Select(b => b.Receipt).ToArray(), ct);
        var batch = await inbound.HoldMoveOriginalsAsync(reader, purchase, receipts, execution, ct);
        if (move != null && await move.ObserveLockedAsync(ct)) return null;
        // 读取收货时的质量原件也会访问受控文档，须在首次读取前启用原生工程来源锁。
        await EngineeringBaselineSourceFenceV1.Begin(db, ct);
        if (move != null) await move.HoldEngineeringAsync(ct);
        var byReceipt = receipts.ToDictionary(r => r.Receipt);
        var leaves = new List<MoveLeaf>();
        foreach (var birth in births.OrderBy(b => Guid.Parse(b.Line)))
        {
            var part = Guid.Parse(birth.Line);
            var receipt = byReceipt[birth.Receipt];
            var posted = IqcPurchaseSourceV1.Posted(batch.Results[birth.Receipt], part) ?? throw Hidden();
            var leaf = await purchase.ReadPostedLeafForAdmissionAsync(receipt, reader, part, ct);
            if (posted.Root.RootId != birth.Root || posted.Operation != birth.Operation ||
                !posted.Matches(leaf.StockOperation, leaf.Amount)) throw Hidden();
            var basis = await purchase.HoldActualQualityBasisForAdmissionAsync(receipt, reader, part, ct) ?? throw Hidden();
            if (basis.Part != part) throw Hidden();
            var original = await purchase.MoveQualityAsync(receipt, reader, part, birth.Basis, ct);
            QualityResolutionOriginalV1? saved = null;
            if (original.Kind == "EXPLICIT_SKIP")
            {
                if (!MatchesMovePolicy(original.PolicyRef, original.PolicyRef.Digest)) throw Hidden();
                saved = await quality.ReadResolutionOriginalAsync(db, reader, original.PolicyRef.Digest, ct) ?? throw Hidden();
            }
            leaves.Add(new(new(receipt, basis, leaf, posted.Request, posted.Operation, posted.Root), original, saved));
        }

        // 一批只解析一次当前目录和政策。任务空位也要防止首次登记；取得任务后不再申请专业来源。
        var inspections = new MoveInspection?[leaves.Count];
        var policies = await quality.HoldCommercialDecisionsAsync(reader, leaves.Select(l => l.Source).ToArray(),
            async (i, policy, token) =>
            {
                var leaf = leaves[i];
                if (move?.OrdinaryMove == true && policy.Mode == "REQUIRED" &&
                    leaf.Original.Kind == "REQUIRES_INSPECTION" && leaf.Source.Leaf.Amount.Quality == "PENDING")
                    inspections[i] = await PrepareInspection(reader, gate, leaf.Source, policy, move, token);
            }, ct);
        foreach (var leaf in leaves) await Store.HoldTask(leaf.Source.Leaf.Part.Id, ct);
        for (var i = 0; i < leaves.Count; i++)
        {
            var leaf = leaves[i];
            if (inspections[i] is { } inspection)
            {
                await AdmitInspection(reader, gate, inspection, policies[i], move!, ct);
                continue;
            }
            var held = leaf.Source;
            var row = await Store.LeafAsync(held.Admission.Receipt, held.Leaf.Part.Id, ct);
            if (row != null)
            {
                var task = TaskFrom(row);
                RequireMoveTask(held, task);
                await RequireReadable(reader, gate, task, await Store.Read(task, ct), ct);
            }
        }
        for (var i = 0; i < leaves.Count; i++)
            if (inspections[i] == null) RequireMoveQuality(leaves[i], policies[i]);
        // 先按采购原件裁决需检段，再独立核对计划质态，避免把待检误报为锁计划不明。
        move?.RequireReleased();
        move?.HoldQualityWindow(policies, inspections.Select(i => i != null).ToArray());

        var evidence = leaves.Select((leaf, i) => new StockMoveAdmissionV1.QualityBasis(
            leaf.Source.StockRoot.RootId, leaf.Source.Leaf.Part.Id, inspections[i]?.Check.Task.Id, leaf.Original.PolicyRef,
            inspections[i] is { } held ? Digest(held.Check.Task.Context.Mapping) : Digest(policies[i].Selection.Context!),
            inspections[i] is { } used ? IqcEvidenceV1.Digest(used.Check.Entry.Decision!) : Digest(policies[i].Selection.Resolution),
            Digest(policies[i].Family))).ToArray();
        return await StockMoveAdmissionV1.CompleteAsync(db, reader, births, batch, evidence, async (cut, t) =>
        {
            var current = await owner.AuthorityAsync(Resource, "query", t);
            if (current.Actor.UserId != reader.ActorId) throw Hidden();
            RequireTaskScope(current);
            foreach (var inspection in inspections.OfType<MoveInspection>())
                RequireTaskScope(current, inspection.Check.Task, inspection.Assignee);
            await VerifyMoveQuality(leaves, policies, inspections, cut, t);
        }, ct);
    }

    private void RequireMoveTask(IqcPurchaseSourceV1.Held held, IqcFrozenTaskV1 task)
    {
        if (task.Receipt != held.Admission.Receipt || task.Part != held.Leaf.Part.Id || task.Environment != scope.EnvironmentId ||
            task.StockRoot != held.StockRoot.RootId || task.StockOperation != held.StockOperation ||
            task.InboundRequest != held.InboundRequest || task.ScopeTag != held.Leaf.ScopeTag ||
            !GoodsReceiptProviderV1.MatchesPurchaseSource(held.Leaf.Part.Source, task.Source)) throw Hidden();
    }

    internal static bool MatchesMovePolicy(FulfilmentRefV1? reference, string digest) =>
        reference is { Owner: "MAIN_QUALITY", Version: "1" } && digest is { Length: 64 } &&
        digest.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f') && reference.Id == digest && reference.Digest == digest;

    private static void RequireMoveQuality(MoveLeaf leaf, QualityPolicyOwnerV1.EnlistedPurchaseAdmission policy)
    {
        var resolution = policy.Selection.Resolution;
        if (resolution.Mode == "REQUIRED" || leaf.Original.Kind == "REQUIRES_INSPECTION")
            throw Invalid("STOCK_MOVE_QUALITY_USE_REQUIRED", 409);
        var context = policy.Selection.Context;
        if (resolution.Mode is not ("NONE" or "EXEMPT") || resolution.Policy == null || resolution.Ground == null ||
            leaf.Original.Kind != "EXPLICIT_SKIP" || leaf.Source.Leaf.Amount.Quality != "EXPLICIT_SKIP" ||
            context?.FamilyId == null || leaf.Saved is not { } saved ||
            !MatchesMovePolicy(leaf.Original.PolicyRef, Digest(new { context = saved.Context, resolution = saved.Resolution })) ||
            Digest(saved.Context) != Digest(context) ||
            Digest(saved.Resolution with { Catalog = resolution.Catalog }) != Digest(resolution) ||
            policy.Family.Heads.Count(h => h.FamilyId == context.FamilyId) != 1 ||
            !policy.Family.Heads.Any(h => h.FamilyId == context.FamilyId && h.State == "REGISTERED_NO_TASK" &&
                h.Ranges.SequenceEqual(context.PopulationRanges) && h.Obligations.Length == 0))
            throw Invalid("STOCK_MOVE_QUALITY_UNPROVEN", 409);
    }

    private async Task VerifyMoveQuality(List<MoveLeaf> leaves, QualityPolicyOwnerV1.EnlistedPurchaseAdmission[] policies,
        MoveInspection?[] inspections, StockCommittedCutV1 cut, CancellationToken ct)
    {
        var parts = leaves.Select(l => l.Source.Leaf.Part.Id).ToArray();
        var tasks = inspections.OfType<MoveInspection>().Select(i => i.Check.Task.Id).ToArray();
        var contexts = leaves.Where(l => l.Saved != null).Select(l => l.Original.PolicyRef.Digest).ToArray();
        var environment = scope.EnvironmentId;
        var catalog = policies[0].Selection.Resolution.Catalog;
        var store = new QualityCurrentStoreV1(db, environment, "REAL");
        foreach (var item in policies)
        {
            var current = await store.Directory(item.Family.Key, null, ct);
            if (current?.Digest != Digest(item.Family)) throw Invalid("STOCK_MOVE_QUALITY_UNPROVEN", 409);
        }
        // 同一时点核整组有效期。只认已提交的签发原件，空任务也检查本事务暂存行。
        var now = await db.Database.SqlQuery<DateTimeOffset>($"""
            SELECT {cut.ObservedAt}::timestamptz AS "Value"
            WHERE (SELECT coalesce(array_agg(id ORDER BY id),ARRAY[]::uuid[]) FROM cp6_wms_iqc_v1.tasks
              WHERE tenant_id={db.CurrentTenantId} AND environment_id={environment} AND part_id=ANY({parts}))={tasks.Order().ToArray()}
            AND NOT EXISTS(SELECT FROM cp6_wms_iqc_v1.dispositions
              WHERE tenant_id={db.CurrentTenantId} AND environment_id={environment} AND task_id=ANY({tasks})
                AND writer_xid=pg_current_xact_id_if_assigned())
            AND NOT EXISTS(SELECT FROM cp6_wms_iqc_v1.observation_events
              WHERE tenant_id={db.CurrentTenantId} AND environment_id={environment} AND task_id=ANY({tasks})
                AND writer_xid=pg_current_xact_id_if_assigned())
            AND (SELECT count(*) FROM cp6_quality_policy_v1.task_contexts
              WHERE tenant_id={db.CurrentTenantId} AND environment_id={environment} AND mode='REAL'
                AND digest=ANY({contexts}) AND cp6_pur_gr_v1.committed_tuple(xmin))={contexts.Length}
            AND NOT EXISTS(SELECT FROM cp6_quality_policy_v1.family_cuts
              WHERE tenant_id={db.CurrentTenantId} AND environment_id={environment} AND mode='REAL'
                AND domain_id=ANY({parts}) AND stage='IQC' AND NOT cp6_pur_gr_v1.committed_tuple(xmin))
            AND (SELECT max(catalog) FROM cp6_quality_policy_v1.revisions
              WHERE tenant_id={db.CurrentTenantId} AND environment_id={environment} AND mode='REAL'
                AND cp6_pur_gr_v1.committed_tuple(xmin))={catalog}
            """).SingleOrDefaultAsync(ct);
        // 只有已通过实际检验、应用和本次普通使用准入的根，才不再受采购商业截止时间限制。
        if (now == default || policies.Where((p, i) => now < p.Evidence.Commercial.ValidFrom ||
            inspections[i] == null && now >= p.Evidence.Commercial.ValidTo ||
            now < p.Selection.Context!.Binding.Scope.From || now >= p.Selection.Context.Binding.Scope.Until).Any())
            throw Invalid("STOCK_MOVE_QUALITY_UNPROVEN", 409);
    }
}
