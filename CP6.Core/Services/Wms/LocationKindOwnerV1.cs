using System.Collections.Immutable;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Space;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Entity.DomainModels.Wms;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;
using static CP6.Core.Services.Wms.LocationKindStoreV1;

namespace CP6.Core.Services.Wms;

// 只由受信部署组合。没有专业来源时仍可查历史，但不签发新的当前资格。
internal sealed class LocationKindOwnerV1(CP6Context db, OperationsOwnerV1 owner, ScopeAuthorizationFenceV1 scope,
    Guid? sandbox = null, ILocationKindSourceV1? source = null)
{
    internal const string Owner = "Main.Wms.LocationKind.v1";
    internal const string LocationOwner = "Main.Wms.Location.v1";
    private const string Contract = "LOCATION-KIND/1";
    private LocationKindStoreV1 Store => new(db);
    private static OrderPriceCorrectionException Hidden() => new("OBJECT_NOT_FOUND", 404);
    private static OrderPriceCorrectionException Invalid() => new("LOCATION_KIND_INPUT_INVALID", 400);
    private static OrderPriceCorrectionException Stale() => new("LOCATION_KIND_PREDECESSOR_CHANGED", 412);

    private async Task<T> Run<T>(bool write, Func<OperationsAccessV1, CancellationToken, Task<T>> body, CancellationToken ct)
    {
        if (!owner.Owns(db) || !scope.Owns(db)) throw Unavailable();
        try
        {
            return await EngineeringIterationService.RetrySerialization(
                () => owner.ExecuteAsync(OperationsOwnerV1.Location, "query", write, body, ct), ct, retryDeadlock: true);
        }
        catch (OrderPriceCorrectionException e) when (e.Status is 403 or 404) { throw Hidden(); }
        catch (ScopeAuthorizationExceptionV1) { throw Hidden(); }
    }

    private void RequireScope(OperationsAccessV1 access, LocationKindAddressV1 a)
    {
        access.RequireLocationTransaction(db);
        if (!scope.Owns(db) || !owner.Owns(db) || !scope.HasDeploymentEnvironment || sandbox == Guid.Empty
            || a == null || a.TenantId != db.CurrentTenantId || a.EnvironmentId != scope.EnvironmentId
            || a.SandboxId != sandbox || a.SiteId == Guid.Empty || a.WarehouseId == Guid.Empty || a.LocationId == Guid.Empty)
            throw Hidden();
    }

    private sealed record Native(string State, string WarehouseCode, StockRefV1 LocationRef);
    private async Task<Native> Inspect(OperationsAccessV1 access, LocationKindAddressV1 a, CancellationToken ct)
    {
        RequireScope(access, a);
        var locations = await access.SourceAsync(OperationsOwnerV1.Location, ct);
        var warehouses = await access.SourceAsync(OperationsOwnerV1.Warehouse, ct);
        var sites = await access.SourceAsync(OperationsOwnerV1.PhysicalSite, ct);
        sites.RequirePhysicalSiteSourceAccess(db);
        if (!locations.KindFieldsReadable || !warehouses.KindFieldsReadable) throw Hidden();
        var warehouse = (Warehouse)await warehouses.RequireMaster("warehouses", a.WarehouseId, ct);
        var location = await (await locations.MasterLocations(ct, includeInitialization: true))
            .SingleOrDefaultAsync(l => l.Id == a.LocationId && l.WarehouseCd == warehouse.WarehouseCd, ct) ?? throw Hidden();

        // Site 原件先于草稿、层级、控制及类型表。旧仓只看显式关联，不使用 SiteCode 回退。
        var registered = await db.Database.SqlQuery<Guid>($"""
            SELECT site_id AS "Value" FROM cp6_warehouse_draft_v1.warehouses
            WHERE tenant_id={db.CurrentTenantId} AND id={a.WarehouseId}
            """).SingleOrDefaultAsync(ct);
        async Task<Guid[]> Sites() => registered != Guid.Empty ? [registered] :
            await db.Space_Sites.AsNoTracking().Where(s => s.TenantId == db.CurrentTenantId && !s.IsDeleted
                && s.WarehouseCd != null && s.WarehouseCd != "" && s.WarehouseCd == warehouse.WarehouseCd)
                .Select(s => s.Id).Take(2).ToArrayAsync(ct);
        var ids = await Sites();
        if (ids.Length == 1 && ids[0] != a.SiteId) throw Hidden();
        EngineeringSiteChoiceV1? site = null;
        if (ids.Length == 1)
        {
            try
            {
                site = await PhysicalSiteIdentityReaderV1.ReadOwnedAsync(db, sites, a.SiteId, ct, forWmsTargetAdoption: true);
            }
            catch (OrderPriceCorrectionException e) when (e.Message == "PHYSICAL_SITE_UNAVAILABLE") { }
            if (!(await Sites()).SequenceEqual(ids)) site = null;
        }
        await Store.Fence(access.HoldsWriteFence, ct);
        var control = await db.Database.SqlQuery<long>($"""
            SELECT revision AS "Value" FROM cp6_location_control_v1.controls
            WHERE tenant_id={db.CurrentTenantId} AND location_id={a.LocationId}
            """).SingleOrDefaultAsync(ct);
        var restricted = location.IsBlocked || location.IsInitializationQuarantined || site is { Enabled: false }
            || await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_warehouse_draft_v1.warehouses WHERE tenant_id={db.CurrentTenantId}
                    AND id={a.WarehouseId} AND lifecycle<>'ACTIVE')
                  OR EXISTS(SELECT FROM cp6_location_draft_v1.locations WHERE tenant_id={db.CurrentTenantId}
                    AND id={a.LocationId} AND (warehouse_id<>{a.WarehouseId} OR lifecycle<>'ACTIVE'))
                  OR EXISTS(SELECT FROM cp6_location_control_v1.controls WHERE tenant_id={db.CurrentTenantId}
                    AND location_id={a.LocationId} AND other_blocked)
                  OR cp6_location_control_v1.open_blocks({db.CurrentTenantId},{a.LocationId}) AS "Value"
                """).SingleAsync(ct);
        var hierarchy = new LocationHierarchyStoreV1(db);
        var policy = await hierarchy.Read(a.WarehouseId, null, ct);
        var state = restricted || policy is { Original.Enabled: false } ? "NO_ELIGIBLE_TARGET"
            : site == null || policy == null || !await hierarchy.Compatible(warehouse, policy.Original.RootLevels, policy.Original.Edges, ct)
                ? "UNKNOWN" : "CURRENT";
        var row = OperationsAccessV1.MasterEtag(location);
        var reference = new StockRefV1(LocationOwner, location.Id.ToString("D"), row, "WMS-LOCATION/1", "1",
            Digest(Encode(new { a, row, control, warehouse.WarehouseCd, location.LocationCd,
                Site = site?.Reference, Policy = policy?.Reference })));
        return new(state, warehouse.WarehouseCd, reference);
    }

    private async Task<Native> Guard(OperationsAccessV1 access, LocationKindAddressV1 a, CancellationToken ct)
    {
        var original = await Inspect(access, a, ct);
        access.AtCommit(async t =>
        {
            if (await Inspect(access, a, t) != original) throw Stale();
        });
        return original;
    }

    private static bool Valid(EngineeringSourceRefV1? r, string expected) =>
        r != null && !string.IsNullOrWhiteSpace(expected) && r.Owner == expected && r.Id != Guid.Empty
        && !string.IsNullOrWhiteSpace(r.Version) && r.Digest is { Length: 64 }
        && r.Digest.All(Uri.IsHexDigit) && r.Digest.Any(c => c != '0');

    private async Task<string?> SourceFailure(Guid operation, LocationKindChangeV1 c, CancellationToken ct)
    {
        const string unproven = "LOCATION_KIND_SOURCE_UNPROVEN";
        if (source == null || source.SandboxId != sandbox) return unproven;
        if (!Valid(c.Decision, source.DecisionOwner) || !Valid(c.Dictionary, source.DictionaryOwner))
            return "LOCATION_KIND_REFERENCE_INVALID";
        if (c.From >= c.Until || c.From.Offset != TimeSpan.Zero || c.Until.Offset != TimeSpan.Zero)
            return "LOCATION_KIND_WINDOW_INVALID";
        var held = await source.HoldAsync(db, c.Decision.Id, ct);
        if (held == null || held.TransactionId != db.Database.CurrentTransaction?.TransactionId
            || !ulong.TryParse(held.DictionaryWriter, out var d) || d <= 2
            || !ulong.TryParse(held.DecisionWriter, out var v) || v <= 2
            || !await Store.CommittedSource(held, ct)) return unproven;
        if (held.Approval != new LocationKindApprovalV1(operation, c)) return "LOCATION_KIND_DECISION_MISMATCH";
        return await Store.ValidWindow(c, ct) ? null : "LOCATION_KIND_OUTSIDE_WINDOW";
    }

    internal Task<LocationKindViewV1> CurrentAsync(LocationKindAddressV1 a, CancellationToken ct = default) =>
        Run(false, async (access, t) => (await ResolveOwnedAsync(access, [a], t)).Single(), ct);

    internal async Task<LocationKindViewV1[]> ResolveOwnedAsync(OperationsAccessV1 access,
        ImmutableArray<LocationKindAddressV1> addresses, CancellationToken ct)
    {
        access.RequireLocationKindRoot();
        var targets = new Dictionary<LocationKindAddressV1, Native>();
        foreach (var a in addresses.Distinct().OrderBy(x => x.LocationId))
            targets[a] = await Guard(access, a, ct);
        var values = new Dictionary<LocationKindAddressV1, LocationKindViewV1>();
        foreach (var (a, native) in targets)
        {
            var state = native.State;
            var version = await Store.Load(a, null, ct);
            if (state == "CURRENT")
            {
                if (version == null || version.Change.Address != a) state = "UNKNOWN";
                else if (version.Change.Action == "REVOKE") state = "NO_ELIGIBLE_TARGET";
                else if (await SourceFailure(version.OperationId, version.Change, ct) != null) state = "UNKNOWN";
                else access.AtCommit(async t =>
                {
                    if (await Store.Load(a, null, t) != version || await SourceFailure(version.OperationId, version.Change, t) != null)
                        throw Stale();
                    access.RequireLocationKindWindow(version.Change);
                });
            }
            values[a] = new(state, native.WarehouseCode, native.LocationRef, state == "CURRENT" ? version : null);
        }
        return addresses.Select(a => values[a]).ToArray();
    }

    internal Task<LocationKindVersionV1> HistoryAsync(LocationKindAddressV1 a, long revision, CancellationToken ct = default) =>
        Run(false, (access, t) => HistoryOwnedAsync(access, a, revision, t), ct);

    internal async Task<LocationKindVersionV1> HistoryOwnedAsync(OperationsAccessV1 access, LocationKindAddressV1 a,
        long revision, CancellationToken ct)
    {
        await Guard(access, a, ct);
        var version = await Store.Load(a, revision, ct);
        return version?.Change.Address == a ? version : throw Hidden();
    }

    private async Task<LocationKindResultV1> Disclose(OperationsAccessV1 access, Guid operation,
        Original original, CancellationToken ct)
    {
        if (original.Actor != access.ActorId || original.State != "COMMITTED" || original.Contract != Contract) throw Hidden();
        var result = JsonSerializer.Deserialize<LocationKindResultV1>(original.Result) ?? throw Unavailable();
        if (result.OperationId != operation || result.Versions.IsDefaultOrEmpty
            || !result.Versions.Select(v => v.Change.Address.LocationId).SequenceEqual(original.Objects))
            throw Unavailable();
        foreach (var version in result.Versions.OrderBy(v => v.Change.Address.LocationId))
        {
            var a = version.Change.Address;
            await Guard(access, a, ct);
            if (version.OperationId != operation || version.ActorId != original.Actor
                || await Store.Load(a, version.Revision, ct) != version) throw Unavailable();
        }
        if (!Matches(original, Encode(new LocationKindCommandV1(operation, [.. result.Versions.Select(v => v.Change)]))))
            throw Unavailable();
        return result;
    }

    internal Task<LocationKindResultV1> RecoverAsync(LocationKindAddressV1 a, Guid operation, CancellationToken ct = default) =>
        Run(false, async (access, t) =>
        {
            await Guard(access, a, t);
            var original = await Store.Committed(operation, t) ?? throw Hidden();
            if (!original.Objects.Contains(a.LocationId)) throw Hidden();
            var result = await Disclose(access, operation, original, t);
            return result.Versions.Any(v => v.Change.Address == a) ? result : throw Hidden();
        }, ct);

    internal Task<LocationKindResultV1> ApplyAsync(LocationKindCommandV1 command, CancellationToken ct = default) =>
        Run(true, (access, t) => ApplyOwnedAsync(access, command, t), ct);

    internal async Task<LocationKindCheckV1> CheckAsync(LocationKindCommandV1 command, CancellationToken ct = default)
    {
        try
        {
            return await Run(false, async (access, t) =>
            {
                try { return await Process(access, command, false, t); }
                catch (OrderPriceCorrectionException e) when (e.Status is 400 or 409 or 412 or 422)
                { return new LocationKindCheckV1("REJECTED", null, e.Message); }
            }, ct);
        }
        catch (OrderPriceCorrectionException e) when (e is { Status: 412, Message: "LOCATION_KIND_OUTSIDE_WINDOW" })
        { return new("REJECTED", null, e.Message); }
    }

    internal async Task<LocationKindResultV1> ApplyOwnedAsync(OperationsAccessV1 access,
        LocationKindCommandV1 command, CancellationToken ct)
    {
        access.RequireLocationTransaction(db, write: true);
        return (await Process(access, command, true, ct)).Result ?? throw Unavailable();
    }

    private async Task<LocationKindCheckV1> Process(OperationsAccessV1 access, LocationKindCommandV1 command,
        bool persist, CancellationToken ct)
    {
        if (command == null || command.OperationId == Guid.Empty || command.Changes.IsDefaultOrEmpty
            || command.Changes.Any(c => c?.Address == null)
            || command.Changes.Select(c => c.Address.LocationId).Distinct().Count() != command.Changes.Length)
            throw Invalid();
        var changes = command.Changes.Select(c => c.Previous == null ? c :
            c with { Previous = SlottingValuesV1.Normalize(c.Previous) }).ToImmutableArray();
        access.RequireLocationKindRoot();
        var sorted = changes.OrderBy(c => c.Address.LocationId).ToArray();
        foreach (var c in sorted) RequireScope(access, c.Address);
        var lease = await scope.AcquireAsync(ct);
        access.AtCommit(t => scope.ValidateAsync(lease, t));
        var targets = new Dictionary<Guid, Native>();
        foreach (var c in sorted)
            targets[c.Address.LocationId] = await Guard(access, c.Address, ct);
        var op = command.OperationId;
        var bytes = Encode(command with { Changes = changes });
        if (await Store.Committed(op, ct) is { } original)
        {
            var recovered = await Disclose(access, op, original, ct);
            if (!Matches(original, bytes)) throw new OrderPriceCorrectionException("ORIGINAL_OPERATION_INPUT_CONFLICT", 409);
            return new("REGISTERED", recovered, null);
        }

        var journal = new MainOwnerOperationJournalV1(db);
        if (await journal.Read(Owner, op, ct) != null) throw Unavailable();
        var next = new Dictionary<Guid, LocationKindVersionV1>();
        foreach (var c in sorted)
        {
            if (c.Action is not ("REGISTER" or "REVOKE") || string.IsNullOrWhiteSpace(c.Code)
                || c.Code.Trim() != c.Code || c.Code.Any(char.IsControl)) throw Invalid();
            var grant = await access.ActionAsync(OperationsOwnerV1.Location,
                c.Action == "REVOKE" ? "kind-revoke" : "kind-register", ct);
            await grant.RequireMasterNameTarget("locations", c.Address.LocationId, ct);
            access.AtCommit(async t => { await grant.RequireMasterNameTarget("locations", c.Address.LocationId, t); });
            var target = targets[c.Address.LocationId];
            if (target.State != "CURRENT" && (target.State == "UNKNOWN" || c.Action != "REVOKE"))
                throw new OrderPriceCorrectionException("LOCATION_KIND_NOT_ELIGIBLE", 422);
            var prior = await Store.Load(c.Address, null, ct);
            if (prior?.Reference != c.Previous || prior != null && prior.Change.Address != c.Address
                || c.Action == "REVOKE" && (prior?.Change.Action != "REGISTER" || prior.Change.Code != c.Code
                    || prior.Change.Dictionary != c.Dictionary)) throw Stale();
            if (prior?.Revision == long.MaxValue) throw Unavailable();
            if (await SourceFailure(op, c, ct) is { } failure) throw new OrderPriceCorrectionException(failure, 422);
            next.Add(c.Address.LocationId, new(op, access.ActorId, (prior?.Revision ?? 0) + 1, c));
        }
        if (!persist)
        {
            foreach (var change in sorted) access.RequireLocationKindWindow(change);
            return new("NOT_REGISTERED", null, null);
        }

        var result = new LocationKindResultV1(op, [.. changes.Select(c => next[c.Address.LocationId])]);
        foreach (var v in next.Values) await Store.Append(v, ct);
        var objects = changes.Select(c => c.Address.LocationId).ToArray();
        await journal.Store(Owner, Contract, op, access.ActorId, bytes, result, objects,
            new { access.ActorId, access.ReadScopeVersion, Versions = result.Versions.Select(v => new
                { v.Change.Address, v.Change.Action, v.Change.Decision, v.Change.Dictionary, v.Reference }) }, ct);
        access.AtCommit(async t =>
        {
            var actual = await journal.Read(Owner, op, t);
            if (actual == null || !Matches(actual, bytes) || !actual.Result.SequenceEqual(Encode(result))
                || actual.Actor != access.ActorId || !actual.Objects.SequenceEqual(objects)) throw Unavailable();
            foreach (var v in next.Values)
            {
                if (await Store.Load(v.Change.Address, null, t, staged: true) != v || await SourceFailure(op, v.Change, t) != null)
                    throw Stale();
                // 撤销也有独立批准。核对本次变更的窗口，不要求被撤销的旧版仍在有效期内。
                access.RequireLocationKindWindow(v.Change);
            }
        });
        return new("REGISTERED", result, null);
    }
}
