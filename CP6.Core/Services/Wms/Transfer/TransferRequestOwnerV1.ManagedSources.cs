using System.Globalization;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.Transfer.TransferEnvironmentStoreV1;
using Store = CP6.Core.Services.Wms.Transfer.TransferRequestStoreV1;

namespace CP6.Core.Services.Wms.Transfer;

public sealed partial class TransferRequestOwnerV1
{
    private const string Zero = "0.00000000";
    private static InventoryCodeRefV1 CanonicalManagedUnit(InventoryCodeRefV1 unit)
    {
        // 只折叠 D 形 UUID 的大小写。其他写法保留原文，仍由原有的坐标和重放检查拒绝。
        if (unit.Id is not { Length: 36 } text || !Guid.TryParseExact(text, "D", out var id)) return unit;
        var canonical = id.ToString("D");
        return string.Equals(text, canonical, StringComparison.OrdinalIgnoreCase) ? unit with { Id = canonical } : unit;
    }

    private static TransferManagedRouteV1 CanonicalManagedRoute(TransferManagedRouteV1 route)
    {
        static TransferCoordinateV1 Normalize(TransferCoordinateV1 point) =>
            point is { Unit: { } unit } ? point with { Unit = CanonicalManagedUnit(unit) } : point;
        return route with
        {
            Origin = Normalize(route.Origin), Destination = Normalize(route.Destination), Transit = Normalize(route.Transit)
        };
    }

    private static bool ManagedDigest(string? value) => value is { Length: 64 }
        && value.All(c => c is >= 'a' and <= 'f' or >= '0' and <= '9');
    private static void ManagedReference(EngineeringSourceRefV1? r)
    {
        if (r is not { Owner: "WMS_TRANSFER" } || r.Id == Guid.Empty || !ManagedDigest(r.Digest)
            || !long.TryParse(r.Version, NumberStyles.None, CultureInfo.InvariantCulture, out var n)
            || n < 1 || r.Version != n.ToString(CultureInfo.InvariantCulture)) throw Error("TRANSFER_REFERENCE_INVALID", 400);
    }

    private async Task<TransferManagedRuleV1> CurrentManagedRule(OperationsAccessV1 a,
        TransferEnvironmentRegistrationV1 registration, Guid id, CancellationToken ct)
    {
        var issuer = ManagedRules ?? throw Error("TRANSFER_SOURCE_UNAVAILABLE");
        var rule = await issuer.CurrentAsync(db, a, id, ct) ?? throw HiddenManaged();
        if (rule.Tenant != db.CurrentTenantId || rule.Deployment != registration.Original.Deployment
            || rule.Route?.SourceRef?.Id != id || rule.StockRows is not { Length: > 0 }
            || !rule.StockRows.Contains(rule.Route.StockId) || rule.StockRows.Contains(Guid.Empty)
            || rule.StockRows.Distinct().Count() != rule.StockRows.Length) throw HiddenManaged();
        ManagedReference(rule.Route.SourceRef);
        var frozen = OperationsOwnerV1.Freeze(rule);
        return frozen.Kind == "LOCAL" ? frozen with { Route = CanonicalManagedRoute(frozen.Route) } : frozen;
    }

    private async Task ValidateManagedRules(OperationsAccessV1 a, TransferEnvironmentRegistrationV1 registration,
        TransferManagedRuleV1[] rules, CancellationToken ct)
    {
        async Task CheckTime(TransferManagedRuleV1[] all, CancellationToken t)
        {
            var now = await db.Database.SqlQueryRaw<DateTimeOffset>("""SELECT clock_timestamp() AS "Value" """).SingleAsync(t);
            if (all.Any(r => r.ValidUntil <= now)) throw Error("TRANSFER_RULE_EXPIRED", 409);
        }
        await CheckTime(rules, ct);
        a.TransferFinalCheck = async t =>
        {
            var current = new TransferManagedRuleV1[rules.Length];
            for (var i = 0; i < rules.Length; i++)
                current[i] = await CurrentManagedRule(a, registration, rules[i].Route.SourceRef.Id, t);
            await CheckTime(current, t);
            if (Store.Digest(rules) != Store.Digest(current)) throw Error("TRANSFER_SOURCE_CHANGED", 412);
        };
    }

    private sealed record ManagedSource(ResolvedLine Line, TransferManagedRuleV1 Rule, EngineeringSourceRefV1 Transit)
    {
        internal string BudgetKey => $"WMS_TRANSFER/{Rule.Route.SourceRef.Id:D}";
    }

    private async Task<ManagedSource[]> ResolveManaged(OperationsAccessV1 a, TransferEnvironmentRegistrationV1 registration,
        TransferManagedLineInputV1[] lines, Guid request, TransferRequestLineV1[] previous, CancellationToken ct)
    {
        if (lines.Any(l => l.Request.InputUomRef != lines[0].Request.InputUomRef)) throw Error("TRANSFER_MIXED_UNIT", 422);
        var rules = new List<TransferManagedRuleV1>();
        foreach (var input in lines)
        {
            var route = input.Route;
            ManagedReference(route.SourceRef);
            var rule = await CurrentManagedRule(a, registration, route.SourceRef.Id, ct);
            if (rule.MatLink != null || rule.Kind is "WO" or "MATERIAL_OBLIGATION" or "MAT_ISSUE" or "MAT_RETURN")
                throw Error("TRANSFER_MAT_REFERENCE_ONLY", 422);
            if (rule.Kind != "LOCAL") throw Error("TRANSFER_SOURCE_UNAVAILABLE");
            if (rule.Route with { DemandFrom = route.DemandFrom, RootFrom = route.RootFrom } != route
                || rule.Catalogue != input.Request.ProductCatalogueRef
                || route.Origin == null || route.Destination == null || route.Transit == null
                || route.Origin.RootId == Guid.Empty || string.IsNullOrWhiteSpace(route.Origin.Lot)
                || route.Origin.WarehouseId != input.Request.SourceWarehouseId || route.Origin.LocationId != input.Request.SourceLocationId
                || route.Destination.WarehouseId != input.Request.DestinationWarehouseId
                || route.Destination.LocationId != input.Request.DestinationLocationId
                || route.Transit.LocationId == route.Origin.LocationId || route.Transit.LocationId == route.Destination.LocationId
                || new[] { route.Destination, route.Transit }.Any(p => p.RootId != route.Origin.RootId
                    || p.Unit != route.Origin.Unit || p.Lot != route.Origin.Lot))
                throw Error("TRANSFER_COORDINATE_MISMATCH", 422);
            if (route.DemandFrom == null || !Quantity.IsMatch(route.DemandFrom) || route.RootFrom == null || !Quantity.IsMatch(route.RootFrom)
                || rule.Route.DemandFrom == null || !Quantity.IsMatch(rule.Route.DemandFrom)
                || rule.Route.RootFrom == null || !Quantity.IsMatch(rule.Route.RootFrom))
                throw Error("TRANSFER_QUANTITY_INVALID", 422);
            rules.Add(rule);
        }
        if (rules.DistinctBy(r => r.Route.SourceRef.Id).Count() != rules.Count) throw Error("SOURCE_BUDGET_CONFLICT", 409);
        var resolved = await Resolve(a, registration, lines.Select(l => l.Request).ToArray(), request, "1", previous, ct);
        var baseUnit = CanonicalManagedUnit(resolved[0].Product.BaseUomRef);
        if (resolved.Any(l => CanonicalManagedUnit(l.Product.BaseUomRef) != baseUnit)) throw Error("TRANSFER_MIXED_UNIT", 422);
        var transitSites = await Sites(a, EnvironmentStore(), rules.Select(r => r.Route.Transit.WarehouseId), ct);
        var reader = await a.SourceAsync(OperationsOwnerV1.Stock, ct);
        var pools = rules.SelectMany(r => r.StockRows).Distinct().ToArray();
        await StockQuantityControlV1.RequireReadablePools(reader, pools, ct);
        var result = new List<ManagedSource>();
        for (var i = 0; i < resolved.Length; i++)
        {
            var l = resolved[i];
            var r = lines[i].Route;
            var offset = N(r.DemandFrom) - N(rules[i].Route.DemandFrom);
            var transit = transitSites[r.Transit.WarehouseId];
            if (l.SourceSiteRef.Id != r.Origin.SiteId || l.DestinationSiteRef.Id != r.Destination.SiteId
                || transit.Id != r.Transit.SiteId || r.Origin.Unit != baseUnit || offset < 0
                || offset != N(r.RootFrom) - N(rules[i].Route.RootFrom)
                || offset + N(l.BaseQuantity) > N(Amount(rules[i].Quantity))
                || !await (from location in a.TransferLocations()
                    join wh in db.Warehouses.AsNoTracking() on location.WarehouseCd equals wh.WarehouseCd
                    where !wh.IsDeleted && !location.IsBlocked && location.Id == r.Transit.LocationId
                        && wh.Id == r.Transit.WarehouseId select location.Id).AnyAsync(ct))
                throw Error("TRANSFER_COORDINATE_MISMATCH", 422);
            var source = await a.TransferLocations().SingleAsync(x => x.Id == r.Origin.LocationId, ct);
            var row = await reader.InventoryStocks().SingleOrDefaultAsync(x => x.Id == r.StockId, ct) ?? throw HiddenManaged();
            var code = await db.ProductMasters.AsNoTracking().Where(x => x.Id == l.Product.ProductRef.Id && !x.IsDeleted)
                .Select(x => x.ProductCd).SingleAsync(ct);
            var customer = l.Product.Owner.Kind == "CUSTOMER" ? await db.BusinessPartners.AsNoTracking()
                .Where(x => x.Id == l.Product.Owner.Reference.Id && !x.IsDeleted).Select(x => x.BpCd).SingleAsync(ct) : null;
            if (row.WarehouseCd != source.WarehouseCd || row.LocationCd != source.LocationCd || row.LotNo != r.Origin.Lot
                || row.UnitCd != l.BaseUnitCode || row.ProductCd != code || row.OwnerType != l.Product.Owner.Kind || row.OwnerCd != customer)
                throw Error("TRANSFER_COORDINATE_MISMATCH", 422);
            Amount(Q(N(r.DemandFrom) + N(l.BaseQuantity)));
            Amount(Q(N(r.RootFrom) + N(l.BaseQuantity)));
            result.Add(new(l, rules[i], transit));
        }
        await ValidateManagedRules(a, registration, [.. rules], ct);
        return [.. result];
    }

    private async Task<TransferManagedViewV1> CreateManagedDraft(OperationsAccessV1 a, TransferEnvironmentRegistrationV1 registration,
        TransferManagedCreateV1 command, CancellationToken ct)
    {
        var allowed = await a.TransferDepartments(ct);
        if (command.DepartmentId is { } dept ? !allowed.Departments.Any(d => d.Id == dept) : !allowed.AllowsUnbound)
            throw HiddenManaged();
        var id = Guid.NewGuid();
        var resolved = await ResolveManaged(a, registration, command.Lines, id, [], ct);
        var space = registration.Original.Deployment;
        var budget = await Budget(space, resolved.Select(r => r.BudgetKey), ct);
        var lines = new List<TransferManagedLineV1>();
        foreach (var source in resolved)
        {
            var l = source.Line;
            var p = l.Product;
            var route = command.Lines[lines.Count].Route;
            var origin = route.SourceRef;
            // 预算身份取签发的来源，不能随申请、草稿、操作号或重试改变。
            var start = source.Rule.Route.DemandFrom;
            var full = new TransferDemandBudgetV1.Interval(start, Amount(Q(N(start) + N(source.Rule.Quantity))));
            var range = new TransferDemandBudgetV1.Interval(route.DemandFrom, Q(N(route.DemandFrom) + N(l.BaseQuantity)));
            var demand = new TransferDemandBudgetV1.LocalDemand(origin.Id, source.BudgetKey, "1", origin.Id, origin.Id,
                new(p.ProductRef.Owner, p.ProductRef.Id, p.ProductRef.Version, p.ProductRef.Digest),
                new(p.BaseUomRef.Id, p.BaseUomRef.Version), l.SourceSiteRef.Id, l.DestinationSiteRef.Id,
                new(p.OriginPurposeRef.Id, p.OriginPurposeRef.Version),
                [new(l.Input.DestinationWarehouseId, l.Input.DestinationLocationId)], source.Rule.Quantity, [full], "OPEN",
                new(origin.Owner, origin.Id, origin.Version, origin.Digest));
            var saved = await budget.RegisterLocal(demand, "0", ct);
            var binding = Guid.NewGuid();
            var original = await budget.Bind(source.BudgetKey, new(binding, id, l.Id, saved.Ref, l.BaseQuantity,
                [new("whole", new(Zero, l.BaseQuantity), range)]), ct);
            lines.Add(new(new(l.Id, l.Input, p, l.SourceSiteRef, l.DestinationSiteRef, l.BaseQuantity, source.BudgetKey,
                new(saved.Ref.Owner, saved.Ref.Id, saved.Ref.Version, saved.Ref.Digest), saved.Body, binding, original),
                route, source.Transit, source.Rule.StockRows));
        }
        var digest = Store.Digest(new { schema = "TF_LOCAL_1", space, id, command.DepartmentId, version = "1", lines });
        var view = SealManaged(new(id, command.DraftKey, a.ActorId, command.DepartmentId, space, "1", "1", "DRAFT",
            digest, "", [.. lines], null, null, [], Zero, Zero, Zero));
        await ManagedVisible(a, view, ct);
        return view;
    }
}
