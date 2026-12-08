using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using static CP6.Core.Services.Plm.EngineeringProductValuesV1;

namespace CP6.Core.Services.Plm;

public sealed partial class EngineeringBomOwnerV1
{
    internal async Task<EngineeringBomSnapshotV1> ObserveSubstitutionBom(OperationsAccessV1 root,
        EngineeringSourceRefV1 reference, CancellationToken ct, EngineeringSourceCutV1? cut = null)
    {
        var access = await root.SourceAsync(OperationsOwnerV1.EngineeringBom, ct);
        var store = new EngineeringBomStoreV1(db, cut);
        await store.Fence(false, ct);
        await access.RequireEngineeringBom(reference.Id, ct);
        var original = await Observe(access, await store.Read(reference.Id, Revision(reference.Version), ct), ct, cut);
        if (original.Reference != reference) throw Error("RESOURCE_NOT_FOUND", 404);
        return original;
    }

    internal async Task<bool> ObserveSubstitutionMember(OperationsAccessV1 root, SubstitutionMaterialV1 member,
        CancellationToken ct, EngineeringSourceCutV1? cut = null)
    {
        var current = await ItemSource(root, member.Item, ct, cut);
        await MaterialUnit(root, member.Unit, ct, cut);
        return current;
    }

    internal async Task<BomMaterialQuantityV1[]?> ReadSubstitutionBasis(OperationsAccessV1 root,
        EngineeringBomSnapshotV1 bom, SubstitutionRuleV1 rule, DateTimeOffset? at, bool current, CancellationToken ct,
        EngineeringSourceCutV1? cut = null)
    {
        var store = new EngineeringBomMaterialStoreV1(db, cut);
        await store.Fence(ct);
        var approval = await store.Approval(bom.Reference, ct);
        if (approval is null || approval.OperationId != rule.BasisApproval)
            return null;
        var originalBoms = new EngineeringBomStoreV1(db, cut);
        await originalBoms.Fence(false, ct);
        await AuthorizeApproval(root, originalBoms, approval, ct, cut);
        if (!current) return [];
        if (bom.Body.MaterialScope is not { } scope || !bom.MaterialConfigurationQualified)
            return null;
        var windows = await store.OverlappingWindows(bom.Reference, scope, true, ct);
        var from = EngineeringBomValuesV1.MaterialTime(rule.Scope.ValidFrom);
        var to = EngineeringBomValuesV1.MaterialTime(rule.Scope.ValidTo);
        if (windows.Any(window => at is { } instant ? window.From <= instant && instant < window.To
                : window.From < to && from < window.To))
            return null;

        var row = approval.Occurrences.SingleOrDefault(occurrence => occurrence.OccurrenceId == rule.Required.OccurrenceId);
        if (row is null || row.Required.Item != rule.Required.Material.Item || row.Required.From != rule.Required.Material.Unit ||
            row.EffectiveMaterials.Length != rule.Provided.Length ||
            !rule.Provided.ToHashSet().SetEquals(row.EffectiveMaterials.Select(member => new SubstitutionMaterialV1(member.Item, member.From))))
            return null;
        try
        {
            var observed = await MaterialEvidence(root, bom, ct, cut);
            if (!EngineeringProductStoreV1.Encode(observed).AsSpan().SequenceEqual(EngineeringProductStoreV1.Encode(approval.Occurrences)))
                return null;
        }
        catch (OrderPriceCorrectionException error) when (error.Status is 412 or 422)
        {
            return null;
        }
        return [row.Required, .. row.EffectiveMaterials];
    }
}
