using System.Globalization;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Wms.Reservations;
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

    private sealed record StockBirth(Guid Root, byte[] Body);

    private async Task<Dictionary<Guid, ReturnStockDimensionsV1>> StockBirths(OperationsAccessV1 reader,
        TransferDeploymentV1 space, Guid[] roots, CancellationToken ct)
    {
        var cut = await StockCommittedCutV1.Capture(db, ct);
        var rows = await db.Database.SqlQuery<StockBirth>($"""
            SELECT b.root_id AS "Root", b.dimensions AS "Body"
            FROM cp6_stock_posting_v1.root_identities b
            JOIN cp6_stock_posting_v1.executions e USING(tenant_id,terminal_owner,terminal_id)
            WHERE b.tenant_id={db.CurrentTenantId} AND b.root_id=ANY({roots})
              AND e.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
              AND pg_visible_in_snapshot(e.writer_xid,{cut.For(db)}::pg_snapshot)
            """).ToArrayAsync(ct);
        // 模拟需求可以先于实物登记。正式本地移动必须有已提交的出生原件。
        if (space.Mode == "PRODUCTION" && rows.Length != roots.Length) throw HiddenManaged();
        if (rows.Length != 0)
            await StockIqcStoreV1.RequireReadableHistory(db, reader, rows.Select(r => r.Root).ToArray(), cut, ct);
        return rows.ToDictionary(r => r.Root, r => System.Text.Json.JsonSerializer.Deserialize<ReturnStockDimensionsV1>(
            r.Body, RmaFormalStoreV1.Json) ?? throw HiddenManaged());
    }

    private static bool SameIdentity(string left, string right) =>
        Guid.TryParse(left, out var id) ? id != Guid.Empty && Guid.TryParse(right, out var other) && id == other
            : string.Equals(left, right, StringComparison.Ordinal);

    private static ReturnStockOwnerV1 CatalogueOwner(InventoryOwnerIdentityV1 owner) =>
        new(owner.Kind, new(owner.Reference.Owner, owner.Reference.Id.ToString("D"),
            owner.Reference.Version, owner.Reference.Digest));

    private static bool SameOwner(ReturnStockOwnerV1? left, ReturnStockOwnerV1? right) =>
        left is { Kind: "SELF" or "CUSTOMER" } && right != null && left.Kind == right.Kind &&
        RsvRules.Ref(left.Reference) && RsvRules.Ref(right.Reference) &&
        left.Reference.Owner == right.Reference.Owner && SameIdentity(left.Reference.Id, right.Reference.Id) &&
        (left.Reference.Version != right.Reference.Version || left.Reference.Digest == right.Reference.Digest);

    private static OrderPriceCorrectionException OwnerMismatch(int number) =>
        Error($"TRANSFER_OWNER_MISMATCH（第 {number} 行货主不对应）", 409);
    private static OrderPriceCorrectionException PurposeMismatch(int number) =>
        Error($"TRANSFER_PURPOSE_MISMATCH（第 {number} 行用途不对应）", 409);

    // 目录读的是法人或客户身份和用途 UUID，收货保留专业来源的原始编号。异构编号只认同一规则签发的两端。
    internal static void RequireStockIdentity(InventoryProductOptionV1 product, TransferStockIdentityV1? link,
        ReturnStockDimensionsV1 dimensions, int number)
    {
        var approved = CatalogueOwner(product.Owner);
        var actual = dimensions.Owner;
        if (actual == null || actual.Kind != approved.Kind || !RsvRules.Ref(actual.Reference) ||
            (link == null || actual.Reference.Owner == approved.Reference.Owner) && !SameOwner(approved, actual) ||
            link != null && (link.CatalogueOwner?.Reference == null ||
                !SameOwner(approved, CatalogueOwner(link.CatalogueOwner)) || !SameOwner(link.StockOwner, actual)))
            throw OwnerMismatch(number);
        var purpose = dimensions.OriginPurposeRef;
        if (!RsvRules.Code(purpose) || (link == null ? !SameIdentity(product.OriginPurposeRef.Id, purpose.Id)
            : link.CataloguePurpose == null || string.IsNullOrWhiteSpace(link.CataloguePurpose.Version) ||
              !SameIdentity(product.OriginPurposeRef.Id, link.CataloguePurpose.Id) ||
              !RsvRules.Code(link.StockPurpose) || !SameIdentity(link.StockPurpose.Id, purpose.Id)))
            throw PurposeMismatch(number);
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
            var predecessor = long.Parse(rule.Route.SourceRef.Version, CultureInfo.InvariantCulture) - 1;
            if (rule.PreviousVersion != predecessor.ToString(CultureInfo.InvariantCulture))
                throw Error("TRANSFER_SOURCE_STALE", 409);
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
        var births = await StockBirths(reader, registration.Original.Deployment,
            lines.Select(l => l.Route.Origin.RootId).Distinct().ToArray(), ct);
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
                || row.UnitCd != l.BaseUnitCode || row.ProductCd != code)
                throw Error("TRANSFER_COORDINATE_MISMATCH", 422);
            if (row.OwnerType != l.Product.Owner.Kind || row.OwnerCd != customer) throw OwnerMismatch(i + 1);
            if (births.TryGetValue(r.Origin.RootId, out var birth))
                RequireStockIdentity(l.Product, rules[i].Identity, birth, i + 1);
            else if (rules[i].Identity != null) throw HiddenManaged();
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
        await RequireManagedDepartment(a, command.DepartmentId, ct);
        var id = Guid.NewGuid();
        var resolved = await ResolveManaged(a, registration, command.Lines, id, [], ct);
        var space = registration.Original.Deployment;
        var budget = await Budget(space, resolved.Select(r => r.BudgetKey), ct);
        var lines = await BindManaged(budget, id, command.Lines, resolved, [], ct);
        var digest = Store.Digest(new { schema = "TF_LOCAL_1", space, id, command.DepartmentId, version = "1", lines });
        var view = SealManaged(new(id, command.DraftKey, a.ActorId, command.DepartmentId, space, "1", "1", "DRAFT",
            digest, "", lines, null, null, [], Zero, Zero, Zero));
        await ManagedVisible(a, view, ct);
        return view;
    }

    private static async Task RequireManagedDepartment(OperationsAccessV1 a, Guid? department, CancellationToken ct)
    {
        var allowed = await a.TransferDepartments(ct);
        if (department is { } dept ? !allowed.Departments.Any(d => d.Id == dept) : !allowed.AllowsUnbound)
            throw HiddenManaged();
    }

    private static void ExpectedManaged(TransferManagedViewV1 v, string revision, string etag, string digest)
    {
        if (string.IsNullOrEmpty(revision) || string.IsNullOrEmpty(etag)) throw Error("TRANSFER_EXPECTED_REQUIRED", 428);
        if (v.Revision != revision || v.Etag != etag) throw Error("TRANSFER_REQUEST_CHANGED", 412);
        if (v.ContentDigest != digest) throw Error("TRANSFER_CONTENT_CHANGED", 412);
    }

    private async Task<TransferManagedResultV1> EditManagedDraft(OperationsAccessV1 a, TransferEnvironmentRegistrationV1 registration,
        TransferManagedStoreV1 store, Guid id, TransferManagedEditV1 command, CancellationToken ct)
    {
        var v = await store.Current(id, ct);
        await ManagedVisible(a, v, ct);
        await RequireUnreserved(a, store, command.OperationId, ct);
        ExpectedManaged(v, command.ExpectedRevision, command.Etag, command.ContentDigest);
        if (string.IsNullOrEmpty(command.ExpectedVersion)) throw Error("TRANSFER_EXPECTED_REQUIRED", 428);
        if (command.ExpectedVersion != v.Version) throw Error("TRANSFER_REQUEST_CHANGED", 412);
        if (v.State != "DRAFT" || v.Stages.Length != 0 || v.Approval != null || v.SubmitterId != null)
            throw Error("TRANSFER_STATE_CONFLICT", 409);
        await RequireManagedDepartment(a, command.DepartmentId, ct);
        var previous = v.Lines.Select(l => l.Request).ToArray();
        var resolved = await ResolveManaged(a, registration, command.Lines, id, previous, ct);
        var space = v.Deployment;
        var budget = await Budget(space, previous.Select(l => l.BudgetKey).Concat(resolved.Select(r => r.BudgetKey)), ct);
        foreach (var line in previous) await budget.RequireBinding(id, line, ct);
        if (v.DepartmentId == command.DepartmentId && command.Lines.SequenceEqual(
            v.Lines.Select(l => new TransferManagedLineInputV1(l.Request.Input, CanonicalManagedRoute(l.Route)))))
        {
            RequireCurrentLines(v, resolved);
            foreach (var line in previous)
            {
                var head = await budget.CurrentLocal(line.BudgetKey, ct);
                if (head.Body != line.DemandOriginalJson || head.Ref.Digest != line.DemandRef.Digest)
                    throw Error("TRANSFER_SOURCE_STALE", 409);
            }
            return new(command.OperationId, v, "NO_CHANGE");
        }
        var version = Next(v.Version);
        var lines = await BindManaged(budget, id, command.Lines, resolved, previous, ct);
        var digest = Store.Digest(new { schema = "TF_LOCAL_1", space, id, command.DepartmentId, version, lines });
        var changed = SealManaged(v with { AuthorId = a.ActorId, DepartmentId = command.DepartmentId,
            Version = version, Revision = Next(v.Revision), ContentDigest = digest, Lines = lines });
        await ManagedVisible(a, changed, ct);
        return new(command.OperationId, changed, "CHANGED");
    }

    private static async Task<TransferManagedLineV1[]> BindManaged(TransferDemandBudgetV1 budget, Guid id,
        TransferManagedLineInputV1[] inputs, ManagedSource[] resolved, TransferRequestLineV1[] previous, CancellationToken ct)
    {
        // 必须先用全部旧绑定校验每一份新授权，再在同一锁集内替换。缩量不能先撤掉待核的旧份额。
        var demands = new List<TransferDemandBudgetV1.SavedDemand>();
        foreach (var source in resolved)
        {
            var l = source.Line;
            var p = l.Product;
            var origin = source.Rule.Route.SourceRef;
            var start = source.Rule.Route.DemandFrom;
            var full = new TransferDemandBudgetV1.Interval(start, Amount(Q(N(start) + N(source.Rule.Quantity))));
            var demand = new TransferDemandBudgetV1.LocalDemand(origin.Id, source.BudgetKey, origin.Version, origin.Id, origin.Id,
                new(p.ProductRef.Owner, p.ProductRef.Id, p.ProductRef.Version, p.ProductRef.Digest),
                new(p.BaseUomRef.Id, p.BaseUomRef.Version), l.SourceSiteRef.Id, l.DestinationSiteRef.Id,
                new(p.OriginPurposeRef.Id, p.OriginPurposeRef.Version),
                [new(l.Input.DestinationWarehouseId, l.Input.DestinationLocationId)], source.Rule.Quantity, [full], "OPEN",
                new(origin.Owner, origin.Id, origin.Version, origin.Digest));
            demands.Add(await budget.RegisterLocal(demand, source.Rule.PreviousVersion, ct));
        }
        foreach (var line in previous) await budget.Release(line.BudgetKey, line.BindingId, id, line.Id, ct);
        var lines = new List<TransferManagedLineV1>();
        foreach (var source in resolved)
        {
            var l = source.Line;
            var p = l.Product;
            var route = inputs[lines.Count].Route;
            var saved = demands[lines.Count];
            var range = new TransferDemandBudgetV1.Interval(route.DemandFrom, Q(N(route.DemandFrom) + N(l.BaseQuantity)));
            var binding = Guid.NewGuid();
            var original = await budget.Bind(source.BudgetKey, new(binding, id, l.Id, saved.Ref, l.BaseQuantity,
                [new("whole", new(Zero, l.BaseQuantity), range)]), ct);
            lines.Add(new(new(l.Id, l.Input, p, l.SourceSiteRef, l.DestinationSiteRef, l.BaseQuantity, source.BudgetKey,
                new(saved.Ref.Owner, saved.Ref.Id, saved.Ref.Version, saved.Ref.Digest), saved.Body, binding, original),
                route, source.Transit, source.Rule.StockRows, source.Rule.Identity));
        }
        return [.. lines];
    }
}
