using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Space;
using CP6.Core.Services.Wms.Reservations;
using static CP6.Core.Services.Wms.RmaFormalStoreV1;
using static CP6.Core.Services.Wms.StockKernel.StockProfileRegistryV1;

namespace CP6.Core.Services.Wms.StockKernel;

// 一个批次只服务于一次真实外层调用。锁、复读函数和访问器不进入原件。
internal sealed partial class StockMoveBatchV1
{
    private readonly CP6Context db;
    private readonly OperationsAccessV1 parent;
    private readonly OperationsAccessV1 access;
    private readonly IStockMoveOwnerV1 owner;
    private readonly StockMoveKeyV1 key;
    private readonly string keyDigest;
    private readonly StockMoveSourceHoldV1<StockMoveWarehouseV1> warehouses;
    private readonly StockMoveSourceHoldV1<StockMoveRouteV1> routes;
    private readonly StockMoveSourceHoldV1<StockMoveIsolationV1> isolation;
    private readonly StockMoveSourceHoldV1<StockMoveReleaseV1> releases;
    private readonly Func<CancellationToken, Task<ReturnStockResponseV1?>> observe;
    private readonly StockPostingSourceCutV1 address;
    private readonly StockPostingAuthorityV1 plan;
    private readonly StockPostingLineEffectV1[] effects;
    private readonly StockMoveGrantV1[] grants;
    private readonly Dictionary<Guid, string> sites = [];
    private OperationsAccessV1? siteReader;
    internal StockCapacityGroupV1 Capacity { get; }
    internal ReturnStockResponseV1? Recorded { get; private set; }
    internal StockSourceRejectionV1? Rejection { get; private set; }
    internal StockPostingAuthorityV1 Held { get; private set; } = null!;
    internal StockMoveAdmissionV1 Purchase { get; set; } = null!;

    private StockMoveBatchV1(CP6Context db, OperationsAccessV1 parent, OperationsAccessV1 access,
        IStockMoveOwnerV1 owner, StockPostingAuthorityV1 plan, StockPostingSourceCutV1 address,
        StockMoveRegistrationV1 registration, StockCapacityGroupV1 capacity, StockPostingLineEffectV1[] effects,
        StockMoveGrantV1[] grants, Func<CancellationToken, Task<ReturnStockResponseV1?>> observe)
    {
        (this.db, this.parent, this.access, this.owner, this.plan, this.address, Capacity, this.effects,
            this.grants, this.observe) = (db, parent, access, owner, plan, address, capacity, effects, grants, observe);
        key = Key(plan, registration, capacity.Proof, grants);
        keyDigest = Digest(key);
        var sources = owner.Sources ?? throw StockMoveAdmissionV1.Hidden();
        warehouses = new(sources.Warehouses);
        routes = new(sources.Routes);
        isolation = new(sources.Isolation);
        releases = new(sources.Release);
    }

    internal static StockMoveKeyV1 Key(StockPostingAuthorityV1 plan, StockMoveRegistrationV1 registration,
        StockCapacityProofV1 capacity, StockMoveGrantV1[] grants) => new(plan.Scope.Tenant, plan.Scope.Environment, plan.Scope.Mode,
        plan.Scope.Sandbox, plan.Scope.Actor, registration, PlanDigest(plan), CapacityOccupancyStoreV1.GroupDigest(capacity), Digest(grants));

    internal static string PlanDigest(StockPostingAuthorityV1 plan) => Digest(new
        {
            plan.Intent, plan.Canonical, plan.Manifest, plan.Request, plan.Authority, plan.Lines, plan.Alias,
            plan.CapacityGroup, Conversions = plan.Conversions.Select(p => new { p.Key, p.Value })
                .OrderBy(p => Digest(p.Key), StringComparer.Ordinal)
        });

    internal static async Task<StockMoveBatchV1> LocateAsync(CP6Context db, OperationsAccessV1 parent,
        OperationsAccessV1 access, IStockMoveOwnerV1 owner, StockPostingAuthorityV1 plan,
        StockPostingSourceCutV1 address, Func<CancellationToken, Task<ReturnStockResponseV1?>> observe,
        CancellationToken ct)
    {
        OperationsOwnerV1.RequireStockRoot(db, parent);
        var registration = await owner.RegistrationAsync(db, access, plan.Intent, ct);
        if (registration == null || registration.Intent != plan.Intent || registration.Canonical != address.Canonical ||
            registration.Transport != address.Transport || registration.Kind != plan.Manifest.PostingKind ||
            registration.Kind is not ("MOVE" or "TRANSIT_DISPATCH" or "TRANSIT_RECEIVE") || registration.Scope != plan.Manifest.Scope ||
            registration.Approval != plan.Authority || registration.Operation is not ("MOVE" or "ISOLATE") ||
            registration.ProductionMode is not ("TRIAL" or "PRODUCTION") || owner.Purchase == null ||
            plan.Scope.Mode != "REAL" || plan.Scope.Sandbox != null || plan.Scope.Environment != owner.Purchase.StockEnvironment)
            throw StockMoveAdmissionV1.Hidden();

        var effects = StockPostingLegsV1.Plan(plan.Manifest, plan.Request, plan.Conversions);
        var capacity = await StockCapacityGroupV1.Collect(db, access, owner, plan, ct)
            ?? throw Error("STOCK_CAPACITY_SOURCE_REQUIRED");
        RequireTransitPlan(registration, plan, effects);
        var grants = await GrantsAsync(db, access, plan, address, effects, registration, ct);
        var batch = new StockMoveBatchV1(db, parent, access, owner, plan, address, registration, capacity, effects, grants, observe);
        batch.RequirePlan(plan, address);
        if (registration.Kind == "TRANSIT_RECEIVE")
            await batch.RequireDispatchAsync(await StockCommittedCutV1.Capture(db, ct), true, ct);
        await batch.ReadAsync(StockMovePhaseV1.Locate, null, ct);
        return batch;
    }

    internal void RequirePlan(StockPostingAuthorityV1 current, StockPostingSourceCutV1 located)
    {
        OperationsOwnerV1.RequireStockRoot(db, parent);
        if (current.Scope != plan.Scope || !ReferenceEquals(current.Scope.Transaction, db.Database.CurrentTransaction) ||
            Digest(Key(current, key.Registration, Capacity.Proof, grants)) != keyDigest || Digest(located) != Digest(address))
            throw Unproven();
    }

    private async Task ReadAsync(StockMovePhaseV1 phase, StockCommittedCutV1? cut, CancellationToken ct)
    {
        await warehouses.ReadAsync(db, access, key, phase, cut, ct);
        await routes.ReadAsync(db, access, key, phase, cut, ct);
        await isolation.ReadAsync(db, access, key, phase, cut, ct);
        await releases.ReadAsync(db, access, key, phase, cut, ct);
    }

    internal async Task HoldAsync(CancellationToken ct)
    {
        OperationsOwnerV1.RequireStockRoot(db, parent);
        await warehouses.ReadAsync(db, access, key, StockMovePhaseV1.Hold, null, ct);
        siteReader = await access.SourceAsync(OperationsOwnerV1.PhysicalSite, ct);
        await SitesAsync(true, ct);
        await HoldLocationsAsync(ct);
        Held = await owner.HoldCurrentAsync(db, access, plan.Intent, ct) ?? throw StockMoveAdmissionV1.Hidden();
        RequirePlan(Held, StockPostingProviderV1.Validate(db, access, owner, plan.Intent, Held));
        Rejection = await owner.HoldFinalRejectionAsync(db, access, Held, ct);
        await routes.ReadAsync(db, access, key, StockMovePhaseV1.Hold, null, ct);
        await isolation.ReadAsync(db, access, key, StockMovePhaseV1.Hold, null, ct);
    }

    internal async Task<bool> ObserveLockedAsync(CancellationToken ct)
    {
        Recorded = await observe(ct);
        return Recorded != null || Rejection != null;
    }

    internal async Task HoldEngineeringAsync(CancellationToken ct)
    {
        await releases.ReadAsync(db, access, key, StockMovePhaseV1.Hold, null, ct);
        CheckEvidence();
    }

    private async Task SitesAsync(bool initial, CancellationToken ct)
    {
        foreach (var id in plan.Lines.SelectMany(l => l.Places).Select(p => p.Site)
            .Concat((key.Registration.Transit ?? []).SelectMany(p => new[] { p.Origin.Site, p.Destination.Site })).Distinct().Order())
        {
            var site = await PhysicalSiteIdentityReaderV1.ReadOwnedAsync(db, siteReader!, id, ct, forWmsTargetAdoption: true);
            if (!site.Enabled) throw StockMoveAdmissionV1.Hidden();
            if (initial) sites.Add(id, Digest(site.Reference));
            else if (sites.GetValueOrDefault(id) != Digest(site.Reference)) throw Unproven();
        }
    }

    internal async Task VerifyAsync(StockCommittedCutV1 committed, bool final, CancellationToken ct)
    {
        OperationsOwnerV1.RequireStockRoot(db, parent);
        if (Digest(await owner.RegistrationAsync(db, access, plan.Intent, ct)) != Digest(key.Registration) ||
            Digest(await GrantsAsync(db, access, plan, address, effects, key.Registration, ct)) != key.GrantsDigest) throw Unproven();
        RequirePlan(Held, StockPostingProviderV1.Validate(db, access, owner, plan.Intent, Held));
        await SitesAsync(false, ct);
        await CheckLocationsAsync(committed, ct);
        await ReadAsync(final ? StockMovePhaseV1.Final : StockMovePhaseV1.Recheck, committed, ct);
        if (key.Registration.Kind == "TRANSIT_RECEIVE") await RequireDispatchAsync(committed, false, ct);
        CheckEvidence();
        RequireReleased();
        OperationsOwnerV1.RequireStockRoot(db, parent);
    }

    internal object Original => WithQualityUse(new
    {
        key, sites, grants, transitMetadata, locationStamp, Quality = Purchase.Quality, Warehouses = warehouses.Evidence,
        Routes = routes.Evidence, Isolation = isolation.Evidence, Release = releases.Evidence
    });

    internal static async Task<StockMoveGrantV1[]> GrantsAsync(CP6Context db, OperationsAccessV1 access,
        StockPostingAuthorityV1 plan, StockPostingSourceCutV1 address, StockPostingLineEffectV1[] effects,
        StockMoveRegistrationV1 registration, CancellationToken ct)
    {
        var claims = plan.Lines.SelectMany(l => l.Claims).ToArray();
        var store = new ReservationStoreV1(db, access);
        var header = await ReservationUseGateV1.PostingGroup(store, address.Canonical, address.Transport,
            plan.Manifest.PostingKind, plan.Authority, claims, effects, ct);
        if (header == null)
        {
            if (claims.Length != 0) throw Error("USE_REGISTRATION_REQUIRED", 409);
            return [];
        }

        var members = await ReservationUseGateV1.Members(store, header, ct);
        var result = new List<StockMoveGrantV1>();
        foreach (var (request, use) in members.OrderBy(m => m.Request.Id).ThenBy(m => m.Use.Input.ClaimId))
        {
            if (request.Environment != plan.Scope.Environment || request.Mode != "REAL" || use.Roster == null ||
                request.Scope != plan.Manifest.Scope || request.Grant == null || request.Grant.Reference != request.Source.SourceGrantRef ||
                request.Grant.Demand != request.Source.DemandShare.Identity || use.Input.Action != "MOVE" ||
                use.Input.Legs.Any(l => l.DemandSourceLineage != request.Source.DemandRef))
                throw StockMoveAdmissionV1.Hidden();
            foreach (var line in plan.Lines.OrderBy(l => l.LineKey, StringComparer.Ordinal))
            foreach (var claim in line.Claims.Where(c => c.ClaimId == use.Input.ClaimId).OrderBy(c => c.BindingId))
            {
                var from = effects.Single(e => e.LineKey == line.LineKey).From;
                var site = from.Kind == "TRANSIT" ? registration.Transit!.Single(t => t.Line == line.LineKey).Origin.Site :
                    line.Places.Single(p => p.Location == from.Location && p.Warehouse == from.Warehouse).Site;
                if (request.Source.Dimensions != StockReservationDomainV1.From(line.Dimensions with { SiteId = site }) ||
                    request.Grant.Unit != line.Unit) throw StockMoveAdmissionV1.Hidden();
                result.Add(new(line.LineKey, claim.ClaimId, claim.BindingId, claim.Revision, use.Input.ReservationId,
                    request.Reference, request.Source.DemandRef, request.Grant, use.Demand, claim.Spans,
                    use.Input.SourceDecisionRef, use.Roster));
            }
        }
        if (result.Count != claims.Length) throw Unproven();
        return result.ToArray();
    }

    internal static StockMoveSegmentV1[] Segments(StockPostingAuthorityV1 plan, StockPostingLineEffectV1[] effects,
        StockMoveRegistrationV1 registration)
    {
        var lines = plan.Lines.ToDictionary(l => l.LineKey, StringComparer.Ordinal);
        return effects.SelectMany(e =>
        {
            var line = lines[e.LineKey];
            Guid? Site(StockPostingLegV1 leg) => line.Places.SingleOrDefault(p =>
                p.Warehouse == leg.Warehouse && p.Location == leg.Location)?.Site;
            var transit = registration.Transit?.Single(t => t.Line == e.LineKey);
            return e.Spans.Select(s => new StockMoveSegmentV1(e.LineKey, s, e.From, e.To,
                Site(e.From) ?? transit?.Origin.Site, Site(e.To) ?? transit?.Destination.Site,
                line.Dimensions, line.Use));
        }).ToArray();
    }

    internal static StockMovePlaceV1[] Places(StockPostingAuthorityV1 plan, StockCapacityProofV1 proof)
    {
        var sites = plan.Lines.SelectMany(l => l.Places).GroupBy(p => p.Warehouse)
            .ToDictionary(g => g.Key, g => g.Select(p => p.Site).Distinct().ToArray());
        if (sites.Values.Any(s => s.Length != 1) || proof.Sets.Any(s => s == null || !sites.ContainsKey(s.Warehouse)))
            throw Unproven();
        return proof.Sets.Select(s => new StockMovePlaceV1(s.Warehouse, s.Location, s.Parent, sites[s.Warehouse][0])).ToArray();
    }

    private static void Exact<T>(IEnumerable<T> expected, IEnumerable<T> observed)
    {
        var wanted = expected.Select(x => Digest(x)).Order(StringComparer.Ordinal).ToArray();
        if (wanted.Distinct().Count() != wanted.Length ||
            !wanted.SequenceEqual(observed.Select(x => Digest(x)).Order(StringComparer.Ordinal))) throw Unproven();
    }

    internal void RequireReleased()
    {
        if (plan.Lines.Any(l => l.QualityState != "RELEASED")) throw Unproven();
    }

    private void CheckEvidence()
    {
        var supplied = warehouses.Evidence.Document.Members;
        if (supplied.Any(w => !RsvRules.Ref(w.Mapping) || !RsvRules.Ref(w.EnabledVersion) ||
            !RsvRules.Ref(w.AncestorVersion))) throw Unproven();
        Exact(Places(plan, Capacity.Proof), supplied.Select(w => w.Place));
        var segments = Segments(plan, effects, key.Registration);
        if (segments.Any(s => s.FromSite == null || s.ToSite == null ||
            s.Use.PurposeRef != s.Dimensions.OriginPurposeRef) ||
            segments.Where(s => s.Dimensions.SerialRef != null).GroupBy(s => s.Dimensions.SerialRef)
                .Any(g => g.Count() != 1 || !RsvRules.Ref(g.Key))) throw Unproven();
        Exact(RequiredRoutes(segments, grants), routes.Evidence.Document.Members);
        var decisions = releases.Evidence.Document.Members;
        Exact(segments, decisions.Select(r => r.Segment));
        var required = new List<StockMoveIsolationV1>();
        foreach (var decision in decisions)
        {
            if (decision.ProductionMode != key.Registration.ProductionMode ||
                decision.Disposition is not ("AUTHORIZED" or "NOT_APPLICABLE") ||
                !RsvRules.Ref(decision.Basis) || !RsvRules.Ref(decision.Delegation)) throw Unproven();
            var kinds = Enum.GetValues<StockRestrictionKindV1>();
            if (decision.Restrictions == null || decision.Restrictions.Length != kinds.Length ||
                decision.Restrictions.Any(r => r == null || !RsvRules.Ref(r.CompleteSource)) ||
                !decision.Restrictions.Select(r => r.Kind).ToHashSet().SetEquals(kinds)) throw Unproven();
            foreach (var limit in decision.Restrictions)
            {
                if (limit.State == "CLEAR" && limit.Restriction == null) continue;
                if (key.Registration.Operation != "ISOLATE" || limit.Kind != StockRestrictionKindV1.Technical ||
                    limit.State != "CARRY_ONLY" || !RsvRules.Ref(limit.Restriction) ||
                    decision.Segment.To.Location is not { } destination) throw Unproven();
                required.Add(new(decision.Segment, limit.Restriction!, destination, "ISOLATE"));
            }
        }
        if (key.Registration.Operation == "ISOLATE" && required.Count != segments.Length) throw Unproven();
        Exact(required, isolation.Evidence.Document.Members);
    }
}
