using System.Numerics;
using System.Text.Json.Serialization;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.Replenish.ReplenishPlanningValuesV1;
using Store = CP6.Core.Services.Wms.Replenish.ReplenishPlanningStoreV1;

namespace CP6.Core.Services.Wms.Replenish;

// 只接受可信规则 Owner 的完整读本。没有客户端数量、库存可移开关或选中的源区间。
internal sealed record RepRuleBasisV1(Guid TenantId, Guid EnvironmentId, RepRefV1 Approval, RepRefV1? Previous,
    DateTimeOffset ValidTo, RepScopeV1 Scope, Guid? DepartmentId, RepLocationMapV1[] Locations, RepRuleV1[] Rules,
    RepTargetBasisV1[] Targets, RepRootBasisV1[] Sources, RepRefV1 IncomingHead, RepIncomingObservationV1[] Incoming);
internal sealed record RepTargetBasisV1(string Slot, RepRefV1 Initialization, RepCapacityDomainV1[] Capacity,
    [property: JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] ReturnStockDimensionsV1? Dimensions = null)
{
    // 旧读本仍按原字节核摘要。新读本必须给出与库存原池相同的计量依据。
    internal string DemandSlot() => Dimensions is null ? throw Error("REP_BASIS_INCOMPLETE",409)
        : Hash(new { Slot, stockDimension = StockPostingPoolWriterV1.DimensionKey(Dimensions) });
}
internal sealed record RepRootBasisV1(Guid Root, RepRefV1 Location, RepRefV1 SourceRule, RepRefV1 Condition,
    DateTimeOffset? Expiry, DateTimeOffset Received, RepCapacityDeltaV1[] Rates);
internal sealed record RepBasisEvidenceV1(RepRuleBasisV1 Basis, Guid StockCut, string StockDigest);

internal sealed record RepNativeDimensionV1(RepRefV1 Product, RepRefV1 Technical, RepRefV1 Owner, RepRefV1 Unit,
    string StockDimension)
{
    internal static RepNativeDimensionV1 From(ReturnStockDimensionsV1 d)
    {
        if (d.PrecisionPolicyRef is not { } precision || string.IsNullOrWhiteSpace(precision.Id) ||
            string.IsNullOrWhiteSpace(precision.Version) || d.Lot is not { } lot || !(lot.Kind switch
            {
                "TRACKED" => !string.IsNullOrWhiteSpace(lot.LotId) && !string.IsNullOrWhiteSpace(lot.LotCode) && lot.PolicyRef == null,
                "NOT_TRACKED" => lot.LotId == null && lot.LotCode == null && lot.PolicyRef != null,
                _ => false
            })) throw Error("REP_DIMENSION_MISMATCH",409);
        var p = d.ProductRef;
        var t = d.TechnicalIdentity.RevisionRef ?? d.TechnicalIdentity.ApplicabilityRef ?? throw Error("REP_TECHNICAL_REQUIRED",409);
        var o = d.Owner.Reference;
        var u = d.BaseUomRef;
        return new(new(p.Owner,p.Id,p.Version,"STOCK/PRODUCT","1",p.Digest),
            new(t.Owner,t.Id,t.Version,"STOCK/TECHNICAL","1",Hash(d.TechnicalIdentity)),
            new(o.Owner,o.Id,o.Version,"STOCK/OWNER","1",Hash(d.Owner)),
            new("MASTER",u.Id,u.Version,"STOCK/UNIT","1",Hash(u)),StockPostingPoolWriterV1.DimensionKey(d));
    }

    internal bool Matches(RepRuleV1 rule) => rule.ProductRef == Product && rule.TechnicalRef == Technical &&
        rule.OwnerRef == Owner && rule.BaseUomRef == Unit;
}

public sealed partial class ReplenishPlanningOwnerV1
{
    private StockOperationsService NativeStock => stockReads ?? throw Error("REP_STOCK_SOURCE_UNAVAILABLE",503);

    private static void RequireOwner(RepRefV1 reference, string expected)
    {
        Reference(reference);
        if (reference.Owner != expected) throw Error("REP_REFERENCE_INVALID");
    }

    private async Task<Guid[]> BasisPools(OperationsAccessV1 access, RepRuleBasisV1 basis, CancellationToken ct)
    {
        if (basis.TenantId != db.CurrentTenantId || basis.EnvironmentId != scope.EnvironmentId) throw Hidden();
        RequireOwner(basis.Scope.SiteRef,"MASTER");
        RequireOwner(basis.Scope.WarehouseRef,"MASTER");
        RequireOwner(basis.Approval,"MASTER");
        RequireOwner(basis.IncomingHead,"WMS-TRANSFER-01");
        if (!Guid.TryParse(basis.Scope.WarehouseRef.Id,out var warehouseId) ||
            !Guid.TryParse(basis.Scope.SiteRef.Id,out var site) || site == Guid.Empty ||
            basis.ValidTo <= DateTimeOffset.UtcNow || basis.Rules.Length is 0 or > 200 ||
            basis.Locations.Length == 0 || basis.Sources.Length == 0) throw Error("REP_BASIS_STALE",412);
        var warehouse = await db.Warehouses.AsNoTracking().Where(w => !w.IsDeleted && w.Id == warehouseId)
            .Select(w => w.WarehouseCd).SingleOrDefaultAsync(ct) ?? throw Hidden();
        foreach (var map in basis.Locations)
        {
            RequireOwner(map.Ref,"MASTER");
            if (!Guid.TryParse(map.Ref.Id,out var location) || location != map.NativeLocationId) throw Hidden();
        }
        var ids = basis.Locations.Select(l => l.NativeLocationId).ToArray();
        var rows = await access.ReplenishPlanningLocations().Where(l => ids.Contains(l.Id) && l.WarehouseCd == warehouse &&
            !l.IsBlocked && !l.IsInitializationQuarantined).Select(l => new {l.Id,l.LocationCd,l.IsPickable}).ToArrayAsync(ct);
        if (rows.Length != ids.Length || rows.Select(x => x.LocationCd).Distinct().Count() != ids.Length) throw Hidden();
        var slots = new HashSet<string>();
        foreach (var rule in basis.Rules)
        {
            RequireOwner(rule.Ref,"MASTER");
            RequireOwner(rule.SourceRuleRef,"MASTER");
            if (rule.Coverage != "COMPLETE" || rule.ValidFrom > DateTimeOffset.UtcNow || rule.ValidTo <= DateTimeOffset.UtcNow)
                throw Error("REP_RULE_NOT_CURRENT",412);
            foreach (var target in rule.TargetLocationRefs)
            {
                RequireOwner(target,"MASTER");
                if (!basis.Locations.Any(m => SameReference(m.Ref,target) && rows.Any(l => l.Id == m.NativeLocationId && l.IsPickable)) ||
                    basis.Sources.Any(s => SameRoot(s.Location,target)) || !slots.Add(Slot(rule,target))) throw Error("REP_RULE_INVALID",422);
            }
        }
        if (slots.Count != basis.Targets.Length || !slots.SetEquals(basis.Targets.Select(t => t.Slot)) ||
            basis.Sources.Select(s => (s.Root,s.Location.Owner,Identity(s.Location.Id))).Distinct().Count() != basis.Sources.Length)
            throw Error("REP_BASIS_INCOMPLETE",409);
        var demands = new HashSet<string>();
        var proofs = basis.Targets.ToDictionary(x => x.Slot);
        foreach (var rule in basis.Rules)
        foreach (var location in rule.TargetLocationRefs)
        {
            var target = proofs[Slot(rule,location)];
            RequireOwner(target.Initialization,"WMS-STOCK-01");
            if (target.Capacity.Length == 0 || target.Dimensions is not { } dimensions || dimensions.SiteId != site ||
                !RepNativeDimensionV1.From(dimensions).Matches(rule)) throw Error("REP_BASIS_INCOMPLETE",409);
            demands.Add(target.DemandSlot());
        }
        if (basis.Incoming.Any(i => !demands.Contains(i.DemandSlotKey))) throw Error("REP_BASIS_INCOMPLETE",409);
        foreach (var source in basis.Sources)
        {
            RequireOwner(source.Condition,"MASTER");
            RequireOwner(source.Location,"MASTER");
            if (source.Root == Guid.Empty || !basis.Locations.Any(m => SameReference(m.Ref,source.Location)) ||
                !basis.Rules.Any(r => r.SourceRuleRef == source.SourceRule) || source.Received > DateTimeOffset.UtcNow ||
                source.Expiry <= DateTimeOffset.UtcNow) throw Error("REP_BASIS_STALE",412);
        }
        // 全部映射地点的原池都必须过普通读门，不能从已过滤子集反推空库位。
        var codes = rows.Select(l => l.LocationCd).ToArray();
        var pools = await db.Stocks.AsNoTracking().Where(p => !p.IsDeleted && p.WarehouseCd == warehouse &&
            codes.Contains(p.LocationCd)).Select(p => p.Id).Take(201).ToArrayAsync(ct);
        if (pools.Length is 0 or > 200) throw Error("REP_COMPLETE_CUT_REQUIRED",409);
        return pools.Order().ToArray();
    }

    // 规则发布者的内部接合点。原件、库存页、规则头和审计跟随同一个 Main 事务。
    internal Task<RepObservationV1> AdoptBasisAsync(RepRuleBasisV1 input, CancellationToken ct = default)
    {
        var basis = Store.Decode<RepRuleBasisV1>(Bytes(input));
        return Authority.ExecuteAsync(OperationsOwnerV1.Replenish,"generate",true,async (access,t) =>
        {
            await Lease(access,t);
            var store = Persistence;
            await store.Fence(true,t);
            await access.SourceAsync(OperationsOwnerV1.Replenish,t);
            await access.RequireReplenishPlanningDocument(access.ActorId,basis.DepartmentId,t);
            var ids = await BasisPools(access,basis,t);
            var key = Hash(basis.Scope);
            if (await store.HasObservation(key,t))
            {
                var prior = await store.Observation(key,t);
                if (prior.DataKind != "OBSERVED") throw Error("REP_BASIS_CONFLICT",409);
                var old = await Evidence(store, prior,t);
                if (old.Basis.Approval == basis.Approval && Hash(old.Basis) == Hash(basis))
                {
                    await Visible(access,prior,access.ActorId,prior.DepartmentId,t);
                    await DiscloseBasis(access,store,prior,t);
                    return prior;
                }
                if (basis.Previous != old.Basis.Approval || basis.Approval.Id != old.Basis.Approval.Id ||
                    !long.TryParse(old.Basis.Approval.Version,out var revision) ||
                    basis.Approval.Version != (revision+1).ToString(System.Globalization.CultureInfo.InvariantCulture))
                    throw Error("REP_BASIS_STALE",412);
                foreach (var rule in basis.Rules)
                    if (old.Basis.Rules.Any(r => r.Ref.Id == rule.Ref.Id && r.Ref.Version == rule.Ref.Version && Hash(r) != Hash(rule)))
                        throw Error("REP_RULE_STALE",412);
            }
            else if (basis.Previous != null || basis.Approval.Version != "1") throw Error("REP_BASIS_STALE",412);
            var reader = await access.SourceAsync(OperationsOwnerV1.Stock,t);
            var use = new StockRequestedUseV1("MOVE",new("WMS_REPLENISH","1"),
                new(basis.Approval.Owner,basis.Approval.Id,basis.Approval.Version,basis.Approval.Digest),null);
            var captured = await NativeStock.CaptureReplenish(reader,ids,use,t);
            var evidence = new RepBasisEvidenceV1(basis,captured.Manifest.CutId,captured.Manifest.ContentDigest);
            var id = Guid.NewGuid();
            var cut = Ref("basis",id,evidence);
            var observation = await ProjectBasis(basis,captured,cut,t);
            await store.Save(id,"rule-basis",access.ActorId,basis.DepartmentId,key,evidence,t);
            await store.Publish(observation,t);
            await new MainOwnerOperationJournalV1(db).Store(Owner,"REP/BASIS/1",id,access.ActorId,Bytes(basis),
                cut,[id],new { basis.Approval, captured.Manifest.CutId, captured.Manifest.ContentDigest },t);
            access.AtCommit(token => CheckCurrent(access,reader,basis,captured.Manifest,token));
            return observation;
        },ct);
    }

    internal async Task<RepObservationV1> ProjectBasis(RepRuleBasisV1 basis, StockSourceCutStoreV1.Capture capture,
        RepRefV1 cut, CancellationToken ct)
    {
        var ids = basis.Locations.Select(x => x.NativeLocationId).ToArray();
        var codes = await db.Locations.AsNoTracking().Where(x => ids.Contains(x.Id)).ToDictionaryAsync(x => x.LocationCd,x => x.Id,ct);
        var sums = new Dictionary<string,BigInteger>();
        var dimensions = basis.Targets.ToDictionary(x => x.Slot, x => StockPostingPoolWriterV1.DimensionKey(
            x.Dimensions ?? throw Error("REP_BASIS_INCOMPLETE",409)));
        var roots = new List<RepRootObservationV1>();
        var matched = new HashSet<RepRootBasisV1>();
        foreach (var pool in capture.Facts.GroupBy(x => x.PoolId))
        {
            var book = pool.Single(x => x.Pool != null).Pool!;
            if (book.BookCoverage != "COMPLETE" || book.Availability.Status != "COMPLETE" ||
                !codes.TryGetValue(book.Location,out var native)) throw Error("REP_COMPLETE_CUT_REQUIRED",409);
            var location = basis.Locations.Single(m => m.NativeLocationId == native).Ref;
            var originals = pool.Where(x => x.Root != null).ToDictionary(x => x.Root!.RootId,x => x.Root!);
            var exclusions = pool.Where(x => x.Restriction != null).SelectMany(x => x.Restriction!.Spans).ToArray();
            foreach (var slice in pool.Where(x => x.Slice != null).Select(x => x.Slice!))
            {
                if (!originals.TryGetValue(slice.Span.RootId,out var original) ||
                    original.Dimensions.SiteId != Guid.Parse(basis.Scope.SiteRef.Id)) throw Error("REP_DIMENSION_MISMATCH",409);
                var d = RepNativeDimensionV1.From(original.Dimensions);
                var root = StockRoot(original);
                var span = new RepSpanV1(root,slice.Span.From,slice.Span.To);
                var slot = Slot(location,d.Product,d.Technical,d.Owner,d.Unit);
                if (dimensions.TryGetValue(slot,out var expected))
                {
                    if (expected != d.StockDimension) throw Error("REP_DIMENSION_MISMATCH",409);
                    sums[slot] = sums.GetValueOrDefault(slot) + SpanAmount(span);
                }
                var source = basis.Sources.SingleOrDefault(s => s.Root == original.RootId && SameReference(s.Location,location));
                if (source == null) continue;
                var eligible = basis.Rules.Where(r => r.SourceRuleRef == source.SourceRule && d.Matches(r)).ToArray();
                if (eligible.Length == 0 || eligible.Any(r => r.TargetLocationRefs.Any(t => dimensions[Slot(r,t)] != d.StockDimension)))
                    throw Error("REP_DIMENSION_MISMATCH",409);
                matched.Add(source);
                if (slice.Controls.Any(c => c.State == "HOLD")) continue;
                var blocked = exclusions.Where(x => x.RootId == original.RootId).Select(x => new RepSpanV1(root,x.From,x.To));
                foreach (var available in ReplenishPlanningCalculatorV1.Subtract(span,blocked))
                    roots.Add(new(location,d.Product,d.Technical,d.Owner,d.Unit,available,cut,source.Condition,
                        source.Expiry,source.Received,[source.SourceRule],source.Rates,true,[]));
            }
        }
        if (matched.Count != basis.Sources.Length) throw Error("REP_SOURCE_CHANGED",412);
        var targets = basis.Rules.SelectMany(r => r.TargetLocationRefs.Select(location =>
        {
            var slot = Slot(r,location);
            var proof = basis.Targets.Single(x => x.Slot == slot);
            return new RepTargetObservationV1(location,r.ProductRef,r.TechnicalRef,r.OwnerRef,r.BaseUomRef,
                Q(sums.GetValueOrDefault(slot),r.BaseUomRef),true,"COMPLETE",true,proof.Capacity);
        })).ToArray();
        return new(cut,basis.Scope,basis.DepartmentId,capture.Manifest.ObservedAt,"OBSERVED","COMPLETE",
            basis.Locations,basis.Rules,targets,roots.ToArray(),basis.Incoming);
    }

    private static async Task<RepBasisEvidenceV1> Evidence(Store store, RepObservationV1 o, CancellationToken ct)
    {
        if (o.CutRef.Owner != Owner || o.CutRef.DigestDomain != "REP/basis") throw Hidden();
        var doc = await store.Read(Id(o.CutRef),"rule-basis",ct);
        var evidence = Store.Decode<RepBasisEvidenceV1>(doc.Body);
        if (Ref("basis",doc.Id,evidence) != o.CutRef || doc.ScopeKey != Hash(o.Scope)) throw Hidden();
        return evidence;
    }

    private async Task CheckCurrent(OperationsAccessV1 access, OperationsAccessV1 reader, RepRuleBasisV1 basis,
        StockSourceManifestV1 manifest, CancellationToken ct)
    {
        var ids = await BasisPools(access,basis,ct);
        if (!ids.SequenceEqual(manifest.PoolIds)) throw Error("REP_SOURCE_CHANGED",412);
        await NativeStock.RequireReplenishCurrent(reader,manifest,ct);
    }

    private async Task<(RepRuleBasisV1 Basis, StockSourceCutStoreV1.Capture Stock)?> DiscloseBasis(
        OperationsAccessV1 access, Store store, RepObservationV1 o, CancellationToken ct,
        bool current = false)
    {
        if (o.DataKind == "SIMULATED")
        {
            if (current && !simulation.Value.Enabled) throw Error("REP_SIMULATION_DISABLED",404);
            return null;
        }
        var evidence = await Evidence(store,o,ct);
        var doc = await store.Read(Id(o.CutRef),"rule-basis",ct);
        var reader = await access.SourceAsync(OperationsOwnerV1.Stock,ct);
        var capture = await NativeStock.ReplenishOriginal(reader,doc.CreatorId,evidence.StockCut,evidence.StockDigest,ct);
        if (current)
        {
            await CheckCurrent(access,reader,evidence.Basis,capture.Manifest,ct);
            access.AtCommit(t => CheckCurrent(access,reader,evidence.Basis,capture.Manifest,t));
        }
        return (evidence.Basis,capture);
    }

    // 旧槽未绑定批号和精度。只用原订单切点中能逐根复核的库存事实补证，不回写旧槽或旧摘要。
    private async Task<bool> LegacyCompatible(OperationsAccessV1 access, Store store, Store.Document doc,
        RepOrderInputV1 input, RepIntentV1 intent, RepTargetBasisV1 target, CancellationToken ct)
    {
        var prior = await store.ObservationAt(doc.ScopeKey,input.Source.StockObservationRef,ct);
        if (prior.DataKind != "OBSERVED" || target.Dimensions == null) return false;
        await Visible(access,prior,doc.CreatorId,doc.DepartmentId,ct);
        var original = await DiscloseBasis(access,store,prior,ct);
        if (original == null) return false;
        var roots = original.Value.Stock.Facts.Where(f => f.Root != null).Select(f => f.Root!).ToLookup(r => r.RootId);
        var expected = StockPostingPoolWriterV1.DimensionKey(target.Dimensions);
        foreach (var span in intent.Outstanding)
        {
            if (!Guid.TryParse(span.RootRef.Id,out var id) || !roots[id].Any() || roots[id].Any(root =>
                !SameReference(span.RootRef,StockRoot(root)) || StockPostingPoolWriterV1.DimensionKey(root.Dimensions) != expected))
                return false;
        }
        return intent.Outstanding.Length > 0;
    }

    private static RepRefV1 StockRoot(StockSourceRootV1 root) =>
        new("WMS-STOCK-01",root.RootId.ToString("D"),"1","STOCK/ROOT","1",Hash(root));
}
