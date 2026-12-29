using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Wms;
using static CP6.Core.Services.Mes.QualityPolicyRules;

namespace CP6.Core.Services.Mes;

public sealed partial class QualityPolicyOwnerV1
{
    internal sealed record PurchaseAdmissionEvidence(PurchaseQualityBasisV1 Commercial, QualityMappedSourceCutV1 Mapped,
        QualityPolicySourceCutV1 Population);

    internal sealed record EnlistedPurchaseAdmission(PurchaseAdmissionEvidence Evidence, Mapped Selection,
        QualityFamilyCutV1 Family, bool FamilyWriter);

    internal async Task<EnlistedPurchaseAdmission> EnlistPurchaseAdmissionAsync(CP6Context transaction, OperationsAccessV1 caller,
        GoodsReceiptProviderV1.ReceiptAdmission admission, EngineeringSourceRefV1 source, EngineeringSourceRefV1 expectedControl,
        ReturnStockWireSourceV1 receiptSource, Guid part, string? expectedContext, bool registerRequired, CancellationToken ct,
        Func<QualityPolicyResolutionV1, CancellationToken, Task>? holdInspectionEvidence = null, bool familyWriter = false)
    {
        var (original, writer, plan) = await PreparePurchase(transaction, caller, admission, source, expectedControl,
            receiptSource, part, registerRequired, ct);
        if (holdInspectionEvidence != null) await holdInspectionEvidence(plan.Resolution, ct);
        // 处置和观察更正预取目录的最强模式，不在任务头之后升级共享锁。
        if (familyWriter) await CurrentStore().HoldDirectory(plan.Cut.Key, true, ct);
        var selected = await DecideMapping(writer, plan, expectedContext, registerRequired, ct);
        return new(original, selected, plan.Cut, familyWriter);
    }

    // 商业验收必须先收齐所有叶的来源和专业资格，再成组持目录及唯一政策头。
    internal async Task<EnlistedPurchaseAdmission[]> HoldCommercialDecisionsAsync(OperationsAccessV1 caller,
        IqcPurchaseSourceV1.Held[] leaves, Func<int, QualityPolicyResolutionV1, CancellationToken, Task> professional,
        CancellationToken ct)
    {
        var batch = new List<(PurchaseAdmissionEvidence Evidence, OperationsAccessV1 Reader, MappedPlan Plan)>();
        foreach (var leaf in leaves)
        {
            var basis = leaf.Basis.Population;
            batch.Add(await PreparePurchase(db, caller, leaf.Admission, basis.Source, basis.Control, leaf.Leaf.Part.Source,
                leaf.Leaf.Part.Id, false, ct));
        }
        for (var i = 0; i < batch.Count; ++i) await professional(i, batch[i].Plan.Resolution, ct);
        foreach (var key in batch.Select(b => b.Plan.Cut.Key).Distinct()
            .OrderBy(k => k.Domain.Owner, StringComparer.Ordinal).ThenBy(k => k.Domain.Id).ThenBy(k => k.Stage, StringComparer.Ordinal))
            await CurrentStore().HoldDirectory(key, false, ct);
        if (batch.Select(b => b.Plan.Resolution.Catalog).Distinct().Count() != 1) throw Error("EXPECTED_MISMATCH", 409);
        await HoldCatalog(batch[0].Reader, Store(), batch[0].Plan.Resolution.Catalog, ct);
        var result = new List<EnlistedPurchaseAdmission>();
        foreach (var (evidence, reader, plan) in batch)
            result.Add(new(evidence, await ApplyMapping(reader, plan, null, false, ct), plan.Cut, false));
        return result.ToArray();
    }

    private async Task<(PurchaseAdmissionEvidence, OperationsAccessV1, MappedPlan)> PreparePurchase(
        CP6Context transaction, OperationsAccessV1 caller, GoodsReceiptProviderV1.ReceiptAdmission admission,
        EngineeringSourceRefV1 source, EngineeringSourceRefV1 expectedControl, ReturnStockWireSourceV1 receiptSource,
        Guid part, bool registerRequired, CancellationToken ct)
    {
        RequireParticipant(transaction, caller);
        CurrentStore().RequireSourcePrefix();
        await fence.ValidateAsync(admission.Lease, ct);
        var adapter = PurchaseAdapter(source, expectedControl, part, admission.Actor, caller);
        await EngineeringBaselineSourceFenceV1.Begin(db, ct);
        var reader = await caller.SourceAsync(OperationsOwnerV1.Quality, ct);
        var original = await Read(reader, ct);
        var originalDigest = AdmissionDigest(original);
        caller.AtCommit(async t =>
        {
            await fence.ValidateAsync(admission.Lease, t);
            // 提交前复读沿用同一主体、连接和已持采购准入，避免向正在执行的回调集合登记新检查。
            var current = await Read(reader.ForStockRead(db), t);
            if (AdmissionDigest(current) != originalDigest)
                throw Error("EXPECTED_MISMATCH", 409);
        });

        var (writer, plan) = await PlanPurchase(caller, reader, original, source, expectedControl, part, registerRequired, ct);
        return (original, writer, plan);

        async Task<PurchaseAdmissionEvidence> Read(OperationsAccessV1 access, CancellationToken cancellation)
        {
            var partId = part.ToString("D");
            var commercial = RequireCommercial(await adapter.HoldPurchaseForAdmissionAsync(admission, access,
                receiptSource, partId, cancellation), source, expectedControl);
            var mapped = await adapter.HoldMappingForAdmissionAsync(admission, access, source, partId, cancellation);
            var population = await adapter.ReadAuthorizedCurrentForAdmissionAsync(admission, access, source, cancellation);
            return PurchaseEvidence(commercial, mapped, population, source, expectedControl, partId);
        }
    }

    private IQualityPurchaseAdmissionSourceV1 PurchaseAdapter(EngineeringSourceRefV1 source,
        EngineeringSourceRefV1 expectedControl, Guid part, Guid actor, OperationsAccessV1 caller)
    {
        if (!Evidence(source) || !Evidence(expectedControl) || source.Id != part || actor != caller.ActorId)
            throw Error("QAP_SOURCE_UNAVAILABLE");
        var providers = populations.Where(p => p.SourceOwner == source.Owner).Take(2).ToArray();
        if (providers.Length != 1 || providers[0] is not IQualityPurchaseAdmissionSourceV1 adapter)
            throw Error("OWNER_PROTOCOL_NOT_READY");
        return adapter;
    }

    private PurchaseQualityBasisV1 RequireCommercial(PurchaseQualityBasisV1? commercial, EngineeringSourceRefV1 source,
        EngineeringSourceRefV1 expectedControl)
    {
        if (commercial == null || !ReferenceEquals(commercial.Transaction, db.Database.CurrentTransaction) ||
            commercial.Tenant != db.CurrentTenantId || commercial.Environment != fence.EnvironmentId ||
            commercial.Mode != runtime.EvidenceMode || commercial.Source != source || commercial.Control != expectedControl)
            throw Error("QAP_SOURCE_UNAVAILABLE");
        return commercial;
    }

    private PurchaseAdmissionEvidence PurchaseEvidence(PurchaseQualityBasisV1 commercial, QualityMappedSourceCutV1? mapped,
        QualityPolicySourceCutV1? population, EngineeringSourceRefV1 source, EngineeringSourceRefV1 expectedControl, string partId)
    {
        var checkedMapping = ValidateSourceMapping(mapped, source, expectedControl, partId);
        if (population == null || Digest(population) != Digest(checkedMapping.SourceCut))
            throw Error("QAP_SOURCE_UNAVAILABLE");
        return new(commercial, mapped!, population);
    }

    // 只读取当前专业资格。登记所需的动作授权仍在商业原件披露之后、解析映射之前取得。
    private async Task<(OperationsAccessV1 Access, MappedPlan Plan)> PlanPurchase(OperationsAccessV1 caller,
        OperationsAccessV1 reader, PurchaseAdmissionEvidence original, EngineeringSourceRefV1 source,
        EngineeringSourceRefV1 expectedControl, Guid part, bool registerRequired, CancellationToken ct)
    {
        var mapping = PurchaseMapping(original, source, expectedControl, part);
        await ReadEvidence(reader, Store(), [original.Commercial.CommercialPolicy], ct);
        var access = registerRequired ? await caller.ActionAsync(OperationsOwnerV1.Quality, "add", ct) : reader;
        var plan = await PlanMapping(access, original.Population.Population, mapping, [new("0", mapping.LocalExtent)], ct);
        return (access, plan);
    }

    private QualityEffectMappingV1 PurchaseMapping(PurchaseAdmissionEvidence original, EngineeringSourceRefV1 source,
        EngineeringSourceRefV1 expectedControl, Guid part)
    {
        var request = original.Commercial.Original;
        var mapping = ValidateSourceMapping(original.Mapped, source, expectedControl, part.ToString("D")).Mapping;
        if (mapping.Stage != "IQC" || original.Population.Population.Binding.Scope.SourceKind != "PURCHASE_RECEIPT" ||
            mapping.Source != request.ReceiptSource || original.Population.Population.OccurredAt != request.At)
            throw Error("QAP_SOURCE_MISMATCH");
        if (mapping.LocalUnit != original.Commercial.SourceUnit ||
            Quantity(mapping.LocalExtent) != InboundReceiptContractV1.Quantity(request.ReceiptQuantity))
            throw Error("SOURCE_QUANTITY_MISMATCH");
        if (!Evidence(original.Commercial.CommercialPolicy) || original.Commercial.ValidFrom >= original.Commercial.ValidTo ||
            request.At < original.Commercial.ValidFrom || request.At >= original.Commercial.ValidTo)
            throw Error("COMMERCIAL_POLICY_UNAVAILABLE");
        return mapping;
    }

    // 快照只解析已有族。没有任务或写入租约，不能从这里取得 FinalGuard。
    internal async Task<(Mapped Selection, QualityFamilyCutV1 Family, PurchaseQualityBasisV1 Commercial, string SourceDigest)?> CurrentIqcStockBasisAsync(
        OperationsAccessV1 caller, GoodsReceiptProviderV1 purchase, IqcFrozenTaskV1 root, IqcFrozenTaskV1 task,
        GoodsReceiptProviderV1.StockScope proof, CancellationToken ct)
    {
        RequireParticipant(db, caller);
        if (runtime.EvidenceMode != "REAL" || task.Environment != fence.EnvironmentId ||
            task.Context.Mapping.Origin is not { } origin ||
            !ReferenceEquals(PurchaseAdapter(origin.Source, origin.Control, task.Part, caller.ActorId, caller), purchase))
            return null;

        async Task<PurchaseAdmissionEvidence?> ReadBasis(CancellationToken t)
        {
            var leaf = proof.Revision == 1
                ? await purchase.HoldActualQualityBasisWithinOwnerAsync(caller, task.Environment, task.Receipt, task.Part, t)
                : await purchase.ReadStockBasisAsync(caller, root, proof, t);
            if (leaf == null || leaf.Part != task.Part) return null;
            var commercial = RequireCommercial(leaf.Commercial, origin.Source, origin.Control);
            return PurchaseEvidence(commercial, new(leaf.Population, leaf.Mapping, commercial.Transaction),
                leaf.Population, origin.Source, origin.Control, task.Part.ToString("D"));
        }

        var snapshot = await caller.ForStockQualitySnapshot(fence, ct);
        var basis = await ReadBasis(ct);
        if (basis == null || basis.Mapped.Mapping.Deviation != null) return null;
        var reader = await snapshot.SourceAsync(OperationsOwnerV1.Quality, ct);
        var (_, plan) = await PlanPurchase(snapshot, reader, basis, origin.Source, origin.Control, task.Part, false, ct);
        var selected = await ApplyMapping(reader, plan, null, false, ct);
        if (selected.Context == null || Digest(selected.Context) != Digest(root.Context with
            { DirectoryDigest = Digest(plan.Cut), DirectoryRevision = plan.Cut.Revision })) return null;

        var digest = AdmissionDigest(basis);
        if (task.Cycle is { } cycle)
        {
            // 原任务决定族和全集。只在同一映射上按最后一次改变本叶的 GR 原件重算新周期总体。
            if (proof.Last is not { } changed || Digest(changed) != Digest(cycle.Range) ||
                plan.Population.UnitKind != "DISCRETE" || plan.Mapping.LocalUnit != plan.Mapping.CanonicalUnit ||
                Digest(selected.Resolution.Sampling) != Digest(root.Policy.Sampling)) return null;
            var local = LocalEffective(changed, root);
            var canonical = QualityEffectCoordinatesV1.Image(plan.Mapping, local, value => value, true);
            var quantity = QualityEffectCoordinatesV1.Text(Ranges(canonical).Sum(r => r.To - r.From));
            var live = plan.Population with { Ranges = canonical, PopulationQuantity = quantity };
            var policy = await ResolveCurrent(reader, Store(), live, ct, planned: true);
            var context = selected.Context with { LocalRanges = local, CanonicalRanges = canonical,
                PopulationRanges = canonical, PopulationQuantity = quantity };
            if (Digest(context) != Digest(task.Context with
                { DirectoryDigest = context.DirectoryDigest, DirectoryRevision = context.DirectoryRevision }) ||
                Digest(policy) != Digest(task.Policy)) return null;
            selected = new(policy, context);
        }
        else if (proof.Last != null) return null;
        caller.AtCommit(async t =>
        {
            if (await ReadBasis(t) is not { } final || AdmissionDigest(final) != digest) throw Hidden();
        });
        return (selected, plan.Cut, basis.Commercial, digest);
    }

    internal async Task<FinalGuard> BeginPurchaseTaskBindingAsync(OperationsAccessV1 caller, EnlistedPurchaseAdmission admission,
        QualityEffectIdentityV1 effect, string businessDigest, CancellationToken ct)
    {
        RequireParticipant(db, caller);
        if (effect.Kind != "TASK_CONTEXT_BIND" || effect.Consumer != IqcInspectionOwnerV1.Protocol ||
            !ReferenceEquals(db.Database.CurrentTransaction, admission.Evidence.Commercial.Transaction))
            throw Error("QAP_EFFECT_NOT_AUTHORIZED");
        await RequireResultWriter(caller, effect, ct);
        return await BeginGuard(caller, admission.Selection, effect, businessDigest, ct);
    }

    private static string AdmissionDigest(PurchaseAdmissionEvidence evidence)
    {
        var commercial = evidence.Commercial;
        return Digest(new
        {
            commercial.Tenant, commercial.Environment, commercial.Mode, commercial.Original, commercial.Source,
            commercial.Control, commercial.CommercialPolicy, commercial.SourceUnit, commercial.RequiresValuationBeforePhysical,
            commercial.ValidFrom, commercial.ValidTo, evidence.Mapped.Mapping, evidence.Population
        });
    }
}
