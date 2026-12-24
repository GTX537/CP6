using System.Collections.Immutable;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms.StockKernel;
using static CP6.Core.Services.Wms.SlottingValuesV1;

namespace CP6.Core.Services.Wms;

public partial class SlottingService
{
    private sealed record KindRequest(LocationKindOwnerV1 Master, ImmutableArray<LocationKindAddressV1> Addresses);

    internal Task<SlottingPreviewV1> PreviewLocationKindsAsync(LocationKindOwnerV1 master, SlottingInputV1 input,
        SlottingSelectionV1 selection, ImmutableArray<LocationKindAddressV1> addresses,
        SlottingDraftV1? previous = null, CancellationToken ct = default) =>
        PreviewCoreAsync(input, selection, previous, new(master, addresses), ct);

    private static bool Formal(SlottingMoveV1 move) =>
        new[] { move.Stock.Source, move.Target }.Any(p => p.LocationRef?.Owner == LocationKindOwnerV1.LocationOwner
            || p.KindRef?.Owner == LocationKindOwnerV1.Owner);

    private static async Task<SlottingPreviewV1> ResolveKinds(OperationsAccessV1 access, SlottingAnalysisV1 analysis,
        SlottingScopeV1 scope, SlottingSelectionV1 selection, SlottingDraftV1? previous, KindRequest request,
        CancellationToken ct)
    {
        var addresses = request.Addresses;
        if (addresses.IsDefaultOrEmpty || addresses.Any(a => a == null || a.TenantId != scope.TenantId
            || a.EnvironmentId != scope.EnvironmentId) || addresses.Select(a => a.LocationId).Distinct().Count() != addresses.Length)
            throw Error("OBJECT_NOT_FOUND", 404);
        var evidence = await request.Master.ResolveOwnedAsync(access, addresses, ct);
        if (evidence.Any(v => v.WarehouseCode != scope.WarehouseCd)) throw Error("OBJECT_NOT_FOUND", 404);
        if (analysis.State != "COMPLETE") return new(analysis, null, analysis.State);
        if (selection.Moves.IsDefault || previous is { Moves.IsDefault: true }) throw Error("SLOT_SELECTION_INVALID", 400);
        var byId = evidence.ToDictionary(v => v.LocationRef.Id, StringComparer.Ordinal);
        var used = new HashSet<string>(StringComparer.Ordinal);
        string? reason = null;
        SlottingPlaceV1 Bind(SlottingPlaceV1 place, bool frozen)
        {
            if (!CompleteReferences(place.LocationRef) || !byId.TryGetValue(Normalize(place.LocationRef).Id, out var v))
                throw Error("OBJECT_NOT_FOUND", 404);
            used.Add(v.LocationRef.Id);
            if (v.Current == null) { reason ??= v.State; return place; }
            var kind = v.Current.Reference;
            if (Normalize(place.LocationRef) != v.LocationRef || frozen && place.KindRef == null
                || place.KindRef != null && (!CompleteReferences(place.KindRef) || Normalize(place.KindRef) != kind))
                reason ??= "STALE";
            // 独立的条件、库存观察、被阻止标记与容量仍交原冻结逻辑逐项检查。
            return place with { LocationRef = v.LocationRef, KindRef = kind };
        }
        if (previous != null)
            foreach (var old in previous.Moves)
            {
                Bind(old.Selection.Stock.Source, true);
                Bind(old.Selection.Target, true);
            }
        var moves = selection.Moves.Select(move => move with
        {
            Stock = move.Stock with { Source = Bind(move.Stock.Source, false) },
            Target = Bind(move.Target, false)
        }).ToImmutableArray();
        if (used.Count != byId.Count) throw Error("OBJECT_NOT_FOUND", 404);
        return reason != null ? new(analysis, null, reason)
            : SlottingProposalV1.Freeze(analysis, selection with { Moves = moves }, previous);
    }
}
