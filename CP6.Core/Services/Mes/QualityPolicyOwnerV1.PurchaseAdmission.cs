using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Wms;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using static CP6.Core.Services.Mes.QualityEffectCoordinatesV1;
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
        RequireParticipant(transaction, caller);
        CurrentStore().RequireSourcePrefix();
        await fence.ValidateAsync(admission.Lease, ct);
        if (!Evidence(source) || !Evidence(expectedControl) || source.Id != part || admission.Actor != caller.ActorId)
            throw Error("QAP_SOURCE_UNAVAILABLE");
        var providers = populations.Where(p => p.SourceOwner == source.Owner).Take(2).ToArray();
        if (providers.Length != 1 || providers[0] is not IQualityPurchaseAdmissionSourceV1 adapter)
            throw Error("OWNER_PROTOCOL_NOT_READY");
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

        var mapping = PurchaseMapping(original, source, expectedControl, part);
        await ReadEvidence(reader, Store(), [original.Commercial.CommercialPolicy], ct);
        var writer = registerRequired ? await caller.ActionAsync(OperationsOwnerV1.Quality, "add", ct) : reader;
        var plan = await PlanMapping(writer, original.Population.Population, mapping, [new("0", mapping.LocalExtent)], ct);
        if (holdInspectionEvidence != null) await holdInspectionEvidence(plan.Resolution, ct);
        // 处置和观察更正预取目录的最强模式，不在任务头之后升级共享锁。
        if (familyWriter) await CurrentStore().HoldDirectory(plan.Cut.Key, true, ct);
        var selected = await DecideMapping(writer, plan, expectedContext, registerRequired, ct);
        return new(original, selected, plan.Cut, familyWriter);

        async Task<PurchaseAdmissionEvidence> Read(OperationsAccessV1 access, CancellationToken cancellation)
        {
            var partId = part.ToString("D");
            var commercial = await adapter.HoldPurchaseForAdmissionAsync(admission, access, receiptSource, partId, cancellation);
            if (commercial == null || !ReferenceEquals(commercial.Transaction, db.Database.CurrentTransaction) ||
                commercial.Tenant != db.CurrentTenantId || commercial.Environment != fence.EnvironmentId ||
                commercial.Mode != runtime.EvidenceMode || commercial.Source != source || commercial.Control != expectedControl)
                throw Error("QAP_SOURCE_UNAVAILABLE");
            var mapped = await adapter.HoldMappingForAdmissionAsync(admission, access, source, partId, cancellation);
            var population = await adapter.ReadAuthorizedCurrentForAdmissionAsync(admission, access, source, cancellation);
            var checkedMapping = ValidateSourceMapping(mapped, source, expectedControl, partId);
            if (population == null || Digest(population) != Digest(checkedMapping.SourceCut))
                throw Error("QAP_SOURCE_UNAVAILABLE");
            return new(commercial, mapped!, population);
        }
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

    // 库存切点只核验已有的专业决定。复用原叶和目录，绝不在读取时登记新族或创建 Use。
    internal async Task<bool> CurrentIqcStockBasisAsync(OperationsAccessV1 caller, GoodsReceiptProviderV1 purchase,
        IqcFrozenTaskV1 task, IqcDecisionV1 decision, CancellationToken ct)
    {
        RequireParticipant(db, caller);
        var context = task.Context;
        if (db.Database.CurrentTransaction?.GetDbTransaction().IsolationLevel != System.Data.IsolationLevel.Serializable ||
            runtime.EvidenceMode != "REAL" || task.Environment != fence.EnvironmentId ||
            context.Mapping.Origin is not { } origin || origin.Source.Id != task.Part ||
            populations.Where(p => p.SourceOwner == origin.Source.Owner).Take(2).ToArray() is not [var provider] ||
            !ReferenceEquals(provider, purchase) || task.Policy is not { Mode: "REQUIRED", Policy: { } policy, Plan: { } plan })
            return false;

        async Task<PurchaseAdmissionEvidence?> ReadBasis(CancellationToken t)
        {
            var leaf = await purchase.HoldActualQualityBasisWithinOwnerAsync(caller, task.Environment, task.Receipt, task.Part, t);
            if (leaf == null || leaf.Part != task.Part || leaf.Population.Source != origin.Source ||
                leaf.Population.Control != origin.Control) return null;
            return new(leaf.Commercial, new(leaf.Population, leaf.Mapping, leaf.Commercial.Transaction), leaf.Population);
        }

        var basis = await ReadBasis(ct);
        if (basis == null) return false;
        var map = PurchaseMapping(basis, origin.Source, origin.Control, task.Part);
        if (Digest(map) != Digest(context.Mapping) || map.LocalUnit != map.CanonicalUnit || map.Deviation != null) return false;
        var population = Population(basis.Population.Population, map, n => n);
        if (Digest(population.Binding) != Digest(context.Binding) ||
            Digest(Sample(population, plan, task.Policy.Instructions)) != Digest(task.Policy.Sampling)) return false;

        var reader = await caller.SourceAsync(OperationsOwnerV1.Quality, ct);
        var store = Store();
        var catalog = await store.Catalog(ct);
        var visible = await Visible(reader, store, ct);
        var rules = await visible.Where(r => r.Id == policy.Id && r.Version == policy.Version ||
            r.Id == plan.Id && r.Version == plan.Version).ToArrayAsync(ct);
        if (rules.Length != 2) throw Hidden();
        var active = rules.Select(r => QualityPolicyStoreV1.View(r, catalog)).SingleOrDefault(v => v.Reference == policy);
        if (active?.Original is not { State: "ACTIVE", Kind: "POLICY" } current || current.Input.Plan != plan ||
            !rules.Any(r => r.Kind == "PLAN" && r.State == "FROZEN" && QualityPolicyStoreV1.View(r, catalog).Reference == plan))
            return false;
        var matching = current.Input.Bindings.Where(b => b.Specification == context.Binding.Specification &&
            b.SpecificationControl == context.Binding.SpecificationControl && b.DispatchId == context.Binding.DispatchId &&
            b.UseAuthorization == context.Binding.UseAuthorization && Matches(b, population)).ToArray();
        bool ValidAt(DateTimeOffset now) => matching.Any(b => b.Scope.From <= now && now < b.Scope.Until);
        if (!ValidAt(clock.GetUtcNow())) return false;

        await specifications.AuthorizeCheckOriginal(reader, context.Binding.Specification.Id, ct);
        var specs = new QualitySpecificationStoreV1(db, task.Environment);
        await specs.Fence(false, ct);
        if ((await specs.Control(context.Binding.Specification.Id, ct)).Reference != context.Binding.SpecificationControl) return false;
        ValidateMapping(map);
        var family = await DirectoryOriginal(new(map.Domain, map.Stage), null, ct);
        var evidence = MapReferences(map).Concat(CutReferences(family)).Append(basis.Commercial.CommercialPolicy)
            .Concat(population.Members.Select(m => m.Evidence)).Append(population.Domain).Append(population.Lot).Append(population.MemberSet);
        await ReadIqcStockEvidence(reader, store, evidence, ct);
        var accepted = decision.Partition.Where(s => s.Quality == "ACCEPTED").Select(s => s.Range).ToArray();
        if (family.Unit != map.CanonicalUnit || family.Heads.SingleOrDefault(h => h.FamilyId == context.FamilyId)?.Disposition != decision.Reference ||
            accepted.Length != 0 && HasOpen(family, accepted)) return false;
        var selected = await ApplyMapping(reader, new(map, population, Normalize([new("0", map.LocalExtent)]), population.Ranges,
            task.Policy, family), null, false, ct);
        if (selected.Context == null || Digest(selected.Context) != Digest(context with
            { DirectoryDigest = Digest(family), DirectoryRevision = family.Revision })) return false;
        var digest = AdmissionDigest(basis);
        caller.AtCommit(async t =>
        {
            if (!ValidAt(clock.GetUtcNow()) || await ReadBasis(t) is not { } final || AdmissionDigest(final) != digest) throw Hidden();
        });
        return true;
    }

    private async Task ReadIqcStockEvidence(OperationsAccessV1 reader, QualityPolicyStoreV1 store,
        IEnumerable<EngineeringSourceRefV1?> references, CancellationToken ct)
    {
        // 库存读取须核原件披露，不能在 Serializable 内进入要求 Read Committed 的文档送审门。
        var originals = references.OfType<EngineeringSourceRefV1>().Distinct().ToArray();
        var docs = originals.Where(r => r.Owner == ControlledDocumentValuesV1.Owner).ToArray();
        if (docs.Length != 0)
        {
            if (!documents.Owns(db)) throw Hidden();
            var source = new ControlledDocumentStoreV1(db);
            await source.Fence(false, ct);
            foreach (var reference in docs)
            {
                ControlledDocumentValuesV1.Ref(reference);
                var saved = await source.Read(reference.Id, EngineeringProductValuesV1.Revision(reference.Version), ct);
                if (saved.Reference != reference) throw Hidden();
                await documents.AuthorizeCheckOriginal(reader, reference, saved.Body, ct);
            }
        }
        await ReadEvidence(reader, store, originals.Except(docs), ct);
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
