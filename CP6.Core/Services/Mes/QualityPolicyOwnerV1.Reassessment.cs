using System.Numerics;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Wms;
using static CP6.Core.Services.Mes.QualityEffectCoordinatesV1;
using static CP6.Core.Services.Mes.QualityPolicyRules;

namespace CP6.Core.Services.Mes;

public sealed partial class QualityPolicyOwnerV1
{
    internal sealed record ReassessmentPlan(QualityPopulationV1 Population, QualityMembershipV1 OriginalMembership,
        QualityTaskContextV1 Context, QualityPolicyResolutionV1 Policy, QualityFamilyHeadV1 Head, string SourceDigest,
        EnlistedPurchaseAdmission Admission);

    // 整单验收先为全部叶准备专业依据，最后统一持目录和政策头。单叶重评仍按原顺序立即持锁。
    // Preview 只供锁前筛选，不取锁。Confirm 在锁内核对目录未变，再返回相同内容的准入。
    internal sealed record PendingPolicy(OperationsAccessV1 Reader, QualityFamilyCutV1 Family,
        QualityPolicyResolutionV1 Resolution, Func<CancellationToken, Task<EnlistedPurchaseAdmission>> Preview,
        Func<CancellationToken, Task<EnlistedPurchaseAdmission>> Confirm);

    internal async Task<(ReassessmentPlan Plan, PendingPolicy Pending)> PlanReassessment(OperationsAccessV1 caller,
        GoodsReceiptProviderV1.ReceiptAdmission held, GoodsReceiptProviderV1.ReassessmentSource corrected,
        IqcFrozenTaskV1 task, long directory, Func<ReassessmentPlan, CancellationToken, Task> qualify, CancellationToken ct,
        bool familyWriter = false, long? activeDirectory = null)
    {
        RequireParticipant(db, caller);
        CurrentStore().RequireSourcePrefix();
        await fence.ValidateAsync(held.Lease, ct);
        var basis = corrected.Basis;
        if (task.Context.Mapping.Origin is not { } origin || task.Environment != fence.EnvironmentId ||
            runtime.EvidenceMode != "REAL" || task.Part != basis.Part || task.Receipt != corrected.Range.Receipt ||
            corrected.Range.Part != task.Part || !ReferenceEquals(held.Provider,
                PurchaseAdapter(origin.Source, origin.Control, task.Part, held.Actor, caller))) throw Hidden();
        var reader = await caller.SourceAsync(OperationsOwnerV1.Quality, ct);
        var commercial = RequireCommercial(basis.Commercial, origin.Source, origin.Control);
        var evidence = PurchaseEvidence(commercial, new(basis.Population, basis.Mapping, commercial.Transaction),
            basis.Population, origin.Source, origin.Control, task.Part.ToString("D"));
        var map = PurchaseMapping(evidence, origin.Source, origin.Control, task.Part);
        if (Digest(map) != Digest(task.Context.Mapping)) throw Error("QAP_SOURCE_MISMATCH", 409);
        await ReadEvidence(reader, Store(), [commercial.CommercialPolicy], ct);
        await ReadMapEvidence(reader, map, ct);
        var convert = await Converter(reader, map, ct);
        var original = evidence.Population.Population;
        var full = Population(original, map, convert);
        if (original.UnitKind != "DISCRETE" || !CompleteMembers(original)) throw Error("INCOMPLETE_POPULATION");
        if (original.Members.DistinctBy(m => m.MemberId).Count() != original.Members.Length ||
            original.Members.DistinctBy(m => m.Range).Count() != original.Members.Length)
            throw Error("MEMBER_SET_CONFLICT", 409);
        if (PopulationMembers(original).Length != original.Members.Length ||
            !Normalize(full.Ranges).SequenceEqual(task.Context.CanonicalRanges) ||
            Digest(original.Binding) != Digest(task.Context.Binding) || task.Policy.Plan == null ||
            Digest(Sample(full, task.Policy.Plan, task.Policy.Instructions)) != Digest(task.Policy.Sampling))
            throw Error("QAP_SOURCE_MISMATCH", 409);

        // GR 记录的是原许可的基准数量。按同一行输入与实收的精确比例反投影，不能按净量重编号。
        var local = LocalEffective(corrected.Range, task);
        var canonical = Image(map, local, convert, true);
        if (!Covers(full.Ranges, canonical)) throw Error("SCOPE_NOT_COVERED");
        if (map.Deviation is { } deviation)
            await HoldQualityDeviationAsync(db, reader, deviation, original.Binding.UseAuthorization, canonical, ct);
        var population = full with { Ranges = canonical, PopulationQuantity = Text(Ranges(canonical).Sum(r => r.To - r.From)) };
        var members = PopulationMembers(population);
        var live = await ReadDirectory(reader, new(map.Domain, map.Stage), null, ct);
        if (live.Revision != (activeDirectory ?? directory)) throw Error("STALE_FAMILY_PROOF", 409);
        // 复用依据固定在来源重开版。已经签发的周期另核本任务最近一次推进的当前目录。
        var cut = live.Revision == directory ? live : await ReadDirectory(reader, live.Key, directory, ct);
        var head = cut.Heads.SingleOrDefault(h => h.FamilyId == task.Context.FamilyId);
        if (cut.Key.Domain != map.Domain || cut.Unit != map.CanonicalUnit || cut.Revision != directory ||
            head is not { State: "OPEN", Disposition: null } || head.Cause != map.SourceMapping ||
            !head.Obligations.Any(o => o is { State: "OPEN", Kind: "SOURCE_REASSESS" } && Covers(o.Ranges, canonical)) ||
            head.Obligations.Any(o => o.State == "TRANSFERRED" && Intersects(o.Ranges, canonical)))
            throw Error("STALE_FAMILY_PROOF", 409);

        // Q48 先验证签发方全集，再按有效坐标选取实际成员。两份证明随重评原件保留。
        var policy = await ResolveCurrent(reader, Store(), population, ct, planned: true);
        if (policy.Mode != "REQUIRED" || policy.Plan == null || policy.Policy == null)
        {
            // 保留解析结论的来源。预留逐批取证要区分已返回的未知和同码的直接异常。
            var error = Error(policy.Reason ?? "IQC_INSPECTION_NOT_REQUIRED");
            if (policy.Mode == "UNKNOWN") error.Data[typeof(QualityPolicyResolutionV1)] = policy.Mode;
            throw error;
        }
        var context = task.Context with { PopulationQuantity = population.PopulationQuantity, PopulationRanges = canonical,
            LocalRanges = local, CanonicalRanges = canonical, DirectoryRevision = directory, DirectoryDigest = Digest(cut) };
        var current = context with { DirectoryRevision = live.Revision, DirectoryDigest = Digest(live) };
        var plan = new ReassessmentPlan(population with { Members = members, Membership = Membership(members) },
            original.Membership!, context, policy, head, AdmissionDigest(evidence),
            new(evidence, new(policy, current), live, familyWriter));
        await qualify(plan, ct);
        return (plan, new(reader, live, policy, _ => Task.FromResult(plan.Admission), async t =>
        {
            await Check(t, false);
            caller.AtCommit(final => Check(final, familyWriter));
            return plan.Admission;
        }));

        async Task Check(CancellationToken t, bool allowAppend)
        {
            var row = await CurrentStore().Directory(cut.Key, null, t);
            if (row?.Digest == current.DirectoryDigest) return;
            // 签发在本事务追加下一版。自写行由 ApplyIqcFamilyAsync 按完整预期摘要单独验回。
            if (!allowAppend || row == null || (await CurrentStore().Directory(cut.Key, live.Revision, t))?.Digest != current.DirectoryDigest)
                throw Error("STALE_FAMILY_PROOF", 409);
        }
    }

    internal async Task<PendingPolicy> PlanUnchangedCommercial(OperationsAccessV1 caller,
        IqcPurchaseSourceV1.Held held, CancellationToken ct)
    {
        RequireParticipant(db, caller);
        CurrentStore().RequireSourcePrefix();
        await fence.ValidateAsync(held.Admission.Lease, ct);
        var basis = held.Basis;
        var source = basis.Population.Source;
        var control = basis.Population.Control;
        var part = held.Leaf.Part.Id;
        if (runtime.EvidenceMode != "REAL" || basis.Part != part ||
            !ReferenceEquals(held.Admission.Provider, PurchaseAdapter(source, control, part, held.Admission.Actor, caller)))
            throw Hidden();
        var commercial = RequireCommercial(basis.Commercial, source, control);
        var evidence = PurchaseEvidence(commercial, new(basis.Population, basis.Mapping, commercial.Transaction),
            basis.Population, source, control, part.ToString("D"));
        var reader = await caller.SourceAsync(OperationsOwnerV1.Quality, ct);
        var (_, plan) = await PlanPurchase(caller, reader, evidence, source, control, part, false, ct);
        return new(reader, plan.Cut, plan.Resolution, Admit, Admit);

        async Task<EnlistedPurchaseAdmission> Admit(CancellationToken t) =>
            new(evidence, await ApplyMapping(reader, plan, null, false, t), plan.Cut, false);
    }

    internal async Task<EnlistedPurchaseAdmission[]> HoldPlannedPolicies(PendingPolicy[] plans, bool writer, CancellationToken ct)
    {
        foreach (var key in plans.Select(p => p.Family.Key).Distinct()
            .OrderBy(k => k.Domain.Owner, StringComparer.Ordinal).ThenBy(k => k.Domain.Id).ThenBy(k => k.Stage, StringComparer.Ordinal))
            await CurrentStore().HoldDirectory(key, writer, ct);
        if (plans.Select(p => p.Resolution.Catalog).Distinct().Count() != 1) throw Error("EXPECTED_MISMATCH", 409);
        await HoldCatalog(plans[0].Reader, Store(), plans[0].Resolution.Catalog, ct);
        var result = new EnlistedPurchaseAdmission[plans.Length];
        for (var i = 0; i < plans.Length; i++) result[i] = await plans[i].Confirm(ct);
        return result;
    }

    internal static QualityRangeV1[] LocalEffective(GoodsReceiptRangeResolutionV1 range, IqcFrozenTaskV1 task)
    {
        var physical = range.Physical;
        if (physical.PartId != task.Part || range.Current.PartId != task.Part || range.Current.Effective.Length == 0 ||
            physical.OriginalPhysicalQuantity == null || physical.PhysicalRoot != task.StockRoot)
            throw Error("SCOPE_NOT_COVERED");
        var original = InboundReceiptContractV1.Quantity(physical.OriginalPhysicalQuantity);
        var extent = Quantity(task.Context.Mapping.LocalExtent);
        if (original <= 0 || extent != InboundReceiptContractV1.Quantity(task.Quantity) ||
            physical.CoordinateUnit == task.Unit && original != extent) throw Error("UNIT_NOT_EXACT");
        string Local(string value)
        {
            const decimal scale = 100000000m;
            var units = BigInteger.DivRem(new BigInteger(InboundReceiptContractV1.Quantity(value) * scale) *
                new BigInteger(extent * scale), new BigInteger(original * scale), out var remainder);
            if (!remainder.IsZero || units % 100000000 != 0) throw Error("UNIT_NOT_EXACT");
            return Text((decimal)units / scale);
        }
        return Normalize(range.Current.Effective.Select(r => new QualityRangeV1(Local(r.From), Local(r.To))).ToArray());
    }
}
