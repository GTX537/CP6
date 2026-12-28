using System.Globalization;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Mes.MaterialValuesV1;

namespace CP6.Core.Services.Mes;

// 产出签发时只为有现场范围登记的来源查真实最终检验策略。无登记的旧产出仍保留原待核路径。
public sealed class IpqcOutputPolicyV1(CP6Context db, OperationsOwnerV1 owner, ScopeAuthorizationFenceV1 fence,
    QualitySpecificationRuntimeV1 runtime, QualityPolicyOwnerV1 quality) : IOutputInspectionSourceV1
{
    public async Task<OutputInspectionProofV1?> HoldAsync(CP6Context transaction, Guid actor, OutputInspectionBindingV1 binding,
        CancellationToken ct)
    {
        if (!Owns(transaction, actor, binding)) return null;
        var ledger = new ProductionExecutionLedgerV1(db);
        var start = await ledger.ForWorkOrder(actor, binding.Root, binding.Generation, 1, ct);
        if (start?.Evidence.ScopeMapping == null) return null;
        var access = new OperationsAccessV1(db, owner, await owner.AuthorityAsync(OperationsOwnerV1.Quality, "query", ct));
        if (access.ActorId != actor) throw Hidden();
        await access.RequireWorkOrderIdentity(binding.Root, ct);
        // 产出声明可能晚于完工。取本代次已提交的完工原件，不能把声明时刻当作发生时刻。
        var head = await ledger.Head(binding.Root, start.Evidence.Scope.OccurrenceId, ct);
        if (head?.Evidence.Action != "COMPLETE" || head.Evidence.Generation != binding.Generation ||
            !Version(head.Receipt.Revision)) return null;
        var completed = await ledger.ForWorkOrder(actor, binding.Root, binding.Generation,
            long.Parse(head.Receipt.Revision, CultureInfo.InvariantCulture), ct);
        if (completed?.Evidence.Action != "COMPLETE" || completed.Evidence.Scope != start.Evidence.Scope ||
            completed.Evidence.IdentityDomain != binding.IdentityDomain || completed.Evidence.StableOccurrenceId != binding.ActualId ||
            completed.Receipt.Outputs is not [var output] || output.OutputId != binding.TechnicalOutput ||
            output.Basis != binding.Candidate) return null;
        var scope = completed.Evidence.Scope;
        var journal = new MainOwnerOperationJournalV1(db);
        var intake = await journal.ReadCommitted(WorkOrderService.IntakeJournal, binding.Root, ct);
        if (intake == null) return null;
        var receipt = WorkOrderService.DecodeIntake(intake, binding.Root, intake.Actor);
        if (receipt.SnapshotId != scope.SnapshotId || receipt.SnapshotDigest != scope.SnapshotDigest) return null;
        var snapshot = await WorkOrderService.ReadIntakeSnapshot(journal, receipt, intake.Actor, ct, committedOnly: true);
        if (snapshot.Source.ExpectedScope != scope.Authority || snapshot.Reservation.Reference != scope.Reservation) return null;
        var result = await quality.HoldIpqcOutputPolicy(access, binding, snapshot, completed.Evidence.Time.Instant(), ct);
        await owner.ValidateFinalAuthorityAsync(access, actor, ct);
        return result;
    }

    public async Task<bool> CanReadAsync(CP6Context transaction, Guid actor, OutputInspectionProofV1 proof, CancellationToken ct)
    {
        if (!Owns(transaction, actor, proof.Binding)) return false;
        var access = new OperationsAccessV1(db, owner, await owner.AuthorityAsync(OperationsOwnerV1.Quality, "query", ct));
        if (access.ActorId != actor) return false;
        await access.RequireWorkOrderIdentity(proof.Binding.Root, ct);
        await quality.IpqcOutputOriginal(access, proof, ct);
        await owner.ValidateFinalAuthorityAsync(access, actor, ct);
        return true;
    }

    private bool Owns(CP6Context transaction, Guid actor, OutputInspectionBindingV1 b) =>
        ReferenceEquals(transaction, db) && db.Database.CurrentTransaction != null && owner.Owns(db) && fence.Owns(db) &&
        b.Tenant == db.CurrentTenantId && b.Environment == fence.EnvironmentId && b.Mode == runtime.EvidenceMode && actor == b.Actor;
}

public sealed partial class QualityPolicyOwnerV1
{
    internal static EngineeringSourceRefV1 IpqcReference(string issuer, QualityPolicyRefV1 value) =>
        new(issuer, value.Id, value.Version.ToString(CultureInfo.InvariantCulture), value.Digest);

    internal static bool MatchesIpqcRelease(QualityTechnicalBindingV1 binding, WorkOrderManufacturingSnapshotV1 snapshot) =>
        binding.DispatchId == snapshot.Source.DispatchId && binding.UseAuthorization == snapshot.Reservation.Authorization;

    // 原件读取按签发时保存的字段核对，不因当前准入条件变化而隐藏历史。
    private static bool OutputAxes(QualityTechnicalBindingV1 binding, OutputInspectionBindingV1 b)
    {
        var s = binding.Scope;
        var quantity = Number(b.Range.To) - Number(b.Range.From);
        return s.Stage == b.Stage && s.SourceKind == (b.Stage == "FQC" ? "OUTPUT" : "TRIAL_OUTPUT") &&
            s.Product == b.Product && s.Site == b.Site && s.PopulationUnit == b.Unit && s.Configuration == b.Configuration &&
            binding.Baseline == b.Baseline && s.Purpose == b.Purpose && s.Operation == null && s.Supplier == null &&
            quantity >= Number(s.Minimum) && (s.Maximum == null || quantity <= Number(s.Maximum));
    }

    // QA 来源号尚未生成，不能推测限定域。先按建单也能复核的原件唯一定位，再检查时间窗。
    internal static QualityTechnicalBindingV1? SelectIpqcOutputBinding(QualityTechnicalBindingV1[] bindings,
        OutputInspectionBindingV1 output, WorkOrderManufacturingSnapshotV1 snapshot) =>
        bindings.Where(b => OutputAxes(b, output) && MatchesIpqcRelease(b, snapshot) && b.Scope.Domains == null)
            .Take(2).ToArray() is [var selected] ? selected : null;

    internal async Task<OutputInspectionProofV1?> HoldIpqcOutputPolicy(OperationsAccessV1 access,
        OutputInspectionBindingV1 binding, WorkOrderManufacturingSnapshotV1 snapshot, DateTimeOffset occurredAt, CancellationToken ct)
    {
        RequireParticipant(db, access);
        var store = Store();
        await ResourceGateStoreV1.RequireNoLocalWrites(db,
            ["cp6_quality_policy_v1.revisions", "cp6_quality_policy_v1.source_originals"], ct);
        await store.Lock(false, ct);
        var catalog = await store.Catalog(ct);
        var now = clock.GetUtcNow();
        var matches = (await store.Heads().Where(r => r.Kind == "POLICY" && r.State == "ACTIVE").ToListAsync(ct))
            .Select(r => QualityPolicyStoreV1.View(r, catalog))
            .Where(v => SelectIpqcOutputBinding(v.Original.Input.Bindings, binding, snapshot) is { Scope: var scope } &&
                scope.From <= occurredAt && occurredAt < scope.Until &&
                scope.From <= now && now < scope.Until).ToArray();
        if (matches.Length != 1 || matches[0].Original.Input is not { Mode: "REQUIRED", Plan: { } plan }) return null;
        var policy = matches[0];
        var original = await Read(access, store, policy.Reference.Id, policy.Reference.Version, null, ct);
        if (original.Reference != policy.Reference) throw Error("QUALITY_POLICY_UNKNOWN");
        await Qualify(access, store, "POLICY", original.Original.Input, ct);
        var kind = await IpqcUnitKind(access, binding.Unit, ct);
        return new(binding, IpqcReference("QA-POL", policy.Reference), IpqcReference("QA-PLAN", plan), "REQUIRED", kind);
    }

    internal async Task<(QualityTechnicalBindingV1[] Bindings, QualityPolicyRefV1 Policy, QualityPolicyRefV1 Plan)>
        IpqcOutputOriginal(OperationsAccessV1 access, OutputInspectionProofV1 proof, CancellationToken ct)
    {
        RequireParticipant(db, access);
        var reader = await access.SourceAsync(OperationsOwnerV1.Quality, ct);
        var store = Store();
        if (!Exact(proof.Policy, "QA-POL") || !Exact(proof.Plan, "QA-PLAN") ||
            !int.TryParse(proof.Policy.Version, NumberStyles.None, CultureInfo.InvariantCulture, out var version))
            throw Hidden();
        var reference = proof.Policy;
        var revision = await db.Database.SqlQuery<long>($"""
            SELECT revision AS "Value" FROM cp6_quality_policy_v1.revisions
            WHERE tenant_id={db.CurrentTenantId} AND environment_id={fence.EnvironmentId} AND mode={runtime.EvidenceMode}
                AND object_id={reference.Id} AND version={version} AND digest={reference.Digest} AND state='ACTIVE'
            """).SingleOrDefaultAsync(ct);
        if (revision == 0) throw Hidden();
        var view = await Read(reader, store, reference.Id, version, revision, ct);
        if (view.Original.Input is not { Mode: "REQUIRED", Plan: { } plan } ||
            IpqcReference("QA-POL", view.Reference) != reference || IpqcReference("QA-PLAN", plan) != proof.Plan ||
            (await Read(reader, store, plan.Id, plan.Version, plan.Revision, ct)).Reference != plan ||
            !view.Original.Input.Bindings.Any(b => OutputAxes(b, proof.Binding)))
            throw Hidden();
        return (view.Original.Input.Bindings, view.Reference, plan);
    }

    internal async Task<string> IpqcUnitKind(OperationsAccessV1 access, UomProfileRefV1 unit, CancellationToken ct)
    {
        var reader = await access.SourceAsync(OperationsOwnerV1.UomProfile, ct);
        var original = await UomProfileOwnerV1.ReadOwnedAsync(db, reader, unit.Id,
            EngineeringProductValuesV1.Revision(unit.Version), ct);
        if (original.Reference != unit) throw Hidden();
        // 存储小数位数不表示实物可以分割。计数单位的每个实际端点还须在总体入口逐一验整。
        return original.Profile.DimensionKey == "COUNT" ? "DISCRETE" : "CONTINUOUS";
    }

    internal async Task<QualityRequirementV1[]> IpqcRequirements(OperationsAccessV1 access,
        QualityTechnicalBindingV1 binding, CancellationToken ct) =>
        await Requirements(await access.SourceAsync(OperationsOwnerV1.Quality, ct), Store(), binding, false, ct);
}
