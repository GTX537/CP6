using System.Text.Json;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Space;
using CP6.Entity.DomainModels.Wms;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Wms;

// SPACE 的外层 Owner 在同一事务内解析已批准的准确版本，锁定当前采用依据。
// 历史读取沿用来源、决定及各关联对象的普通读取判定；不可读返回空。
internal interface ILocationAdoptionDecisionsV1
{
    Task<LocationAdoptionDecisionV1?> ReadOwnedAsync(OperationsAccessV1 access, EngineeringSourceRefV1 decision,
        bool forEffect, CancellationToken ct);
}

internal sealed record LocationAdoptionDecisionV1(Guid OperationId, Guid CanonicalId, Guid TenantId, Guid WarehouseId, Guid SiteId, Guid SourceLocationId,
    Guid OperationalLocationId, EngineeringSourceRefV1 Reference, LocationDraftCommandV1? Creation, string? ExpectedLocationEtag,
    string? ExpectedBusinessRevision)
{
    internal bool UsesWmsTargetDefinition => Reference.Owner == SpaceTargetDefinitionService.MappingOwner;
}

internal sealed record LocationAdoptionResultV1(Guid OperationId, Guid WarehouseId, Guid SiteId, Guid LocationId,
    Guid SourceLocationId, EngineeringSourceRefV1 Decision, string Effect, string Etag, string? BusinessRevision,
    string? HierarchyRevision, Guid CanonicalId);

public sealed partial class LocationDraftOwnerV1
{
    private const string AdoptionOwner = "Main.Wms.LocationInitialization.Space.v1";
    private const string AdoptionContract = "LOCATION-INITIALIZATION-SPACE/1";
    private static CP6.Core.Services.Erp.OrderPriceCorrectionException Hidden() => Error("LOCATION_ORIGINAL_NOT_FOUND", 404);

    internal async Task<LocationAdoptionResultV1> EnlistSpaceAsync(OperationsAccessV1 outer, Guid operation,
        EngineeringSourceRefV1 decision, ILocationAdoptionDecisionsV1 source, CancellationToken ct)
    {
        outer.RequireLocationTransaction(db,write:true);
        if (operation == Guid.Empty || !ValidReference(decision)) throw Error("LOCATION_ADOPTION_COMMAND_INVALID", 400);
        var read = await outer.SourceAsync(OperationsOwnerV1.Location, ct);
        var plan = await ReadDecision(read, source, decision, false, ct);
        var journal = new MainOwnerOperationJournalV1(db);
        var bytes = MainOwnerOperationJournalV1.Encode(new { operation, decision });
        var original = await journal.Read(AdoptionOwner, operation, ct);
        if (original != null)
        {
            var recovered = await ReadOriginal(()=>DiscloseAdoption(read, operation, original, source, ct));
            if (!MainOwnerOperationJournalV1.Matches(original, bytes)) throw Error("ORIGINAL_OPERATION_INPUT_CONFLICT", 409);
            return recovered;
        }
        if (plan.OperationId != operation) throw Error("LOCATION_ADOPTION_OPERATION_MISMATCH", 409);
        var current = await ReadDecision(read, source, decision, true, ct);
        if (current != plan) throw Error("LOCATION_ADOPTION_DECISION_STALE", 412);
        LocationAdoptionResultV1 result;
        if (plan.Creation is { } creation)
        {
            if (creation.OperationId != operation || plan.ExpectedLocationEtag != null || plan.ExpectedBusinessRevision != null)
                throw Error("LOCATION_ADOPTION_COMMAND_INVALID", 422);
            var add = await outer.ActionAsync(OperationsOwnerV1.Location, "add", ct);
            if (plan.UsesWmsTargetDefinition)
                creation = creation with { AuthorityVersion = (await add.LocationDraftCreationContext(ct)).AuthorityVersion };
            var initialized = await InitializeOwnedAsync(add, plan.WarehouseId, Normalize(plan.WarehouseId, creation),
                plan.OperationalLocationId, true, ct, forWmsTargetAdoption: plan.UsesWmsTargetDefinition);
            var row = initialized.Result;
            if (row.SiteId != plan.SiteId) throw Error("LOCATION_ADOPTION_DECISION_STALE", 412);
            result = new(operation, row.WarehouseId, row.SiteId, row.LocationId, plan.SourceLocationId,
                decision, "CREATED_QUARANTINED_DRAFT", row.Etag, row.BusinessRevision, row.HierarchyRevision, plan.CanonicalId);
        }
        else
        {
            if (string.IsNullOrEmpty(plan.ExpectedLocationEtag)
                || (!PositiveRevision(plan.ExpectedBusinessRevision)
                    && !(plan.UsesWmsTargetDefinition && plan.ExpectedBusinessRevision == null)))
                throw Error("LOCATION_ADOPTION_VERSION_REQUIRED", 428);
            // 映射授权由决定 Owner 核实。MASTER 只按准确身份读取旧锚，复用没有库位 UPDATE。
            var location = await Existing(read, plan, ct);
            var etag = OperationsAccessV1.MasterEtag(location);
            var revision = await Rows().Where(x => x.Id == location.Id && x.Warehouse == plan.WarehouseId)
                .Select(x => (long?)x.Revision).SingleOrDefaultAsync(ct);
            if (etag != plan.ExpectedLocationEtag
                || (revision.HasValue && Rev(revision.Value) != plan.ExpectedBusinessRevision)
                || (plan.UsesWmsTargetDefinition && !revision.HasValue && plan.ExpectedBusinessRevision != null))
                throw Error("LOCATION_ADOPTION_DECISION_STALE", 412);
            read.AtCommit(async token =>
            {
                if (OperationsAccessV1.MasterEtag(await Existing(read, plan, token)) != etag)
                    throw Error("LOCATION_ADOPTION_DECISION_STALE", 412);
            });
            result = new(operation, plan.WarehouseId, plan.SiteId, location.Id, plan.SourceLocationId,
                decision, "REUSED_EXISTING", etag, plan.ExpectedBusinessRevision, null, plan.CanonicalId);
        }
        await journal.Store(AdoptionOwner, AdoptionContract, operation, outer.ActorId, bytes, result, [result.LocationId],
            new { action = result.Effect, decision, source = plan.SourceLocationId, result }, ct);
        return result;
    }

    private async Task<LocationAdoptionDecisionV1> ReadDecision(OperationsAccessV1 read, ILocationAdoptionDecisionsV1 source,
        EngineeringSourceRefV1 reference, bool forEffect, CancellationToken ct)
    {
        var plan = await source.ReadOwnedAsync(read, reference, forEffect, ct);
        if (plan == null || plan.Reference != reference || plan.TenantId != db.CurrentTenantId
            || plan.CanonicalId == Guid.Empty || plan.OperationalLocationId == Guid.Empty || plan.SourceLocationId == Guid.Empty) throw Hidden();
        var warehouse = await read.SourceAsync(OperationsOwnerV1.Warehouse, ct);
        await warehouse.RequireMaster("warehouses", plan.WarehouseId, ct);
        var registeredSite = await db.Database.SqlQuery<Guid>($"""
            SELECT site_id AS "Value" FROM cp6_warehouse_draft_v1.warehouses
            WHERE tenant_id={db.CurrentTenantId} AND id={plan.WarehouseId}
            """).SingleOrDefaultAsync(ct);
        if (registeredSite != Guid.Empty && registeredSite != plan.SiteId) throw Hidden();
        var site = await read.SourceAsync(OperationsOwnerV1.PhysicalSite, ct);
        await PhysicalSiteIdentityReaderV1.ReadOwnedAsync(db, site, plan.SiteId, ct,
            forWmsTargetAdoption: plan.UsesWmsTargetDefinition);
        return plan;
    }

    private static async Task<Location> Existing(OperationsAccessV1 read, LocationAdoptionDecisionV1 plan, CancellationToken ct)
    {
        var warehouse = (Warehouse)await (await read.SourceAsync(OperationsOwnerV1.Warehouse, ct))
            .RequireMaster("warehouses", plan.WarehouseId, ct);
        var row = (Location)await read.RequireMasterNameTarget("locations", plan.OperationalLocationId, ct);
        if (row.WarehouseCd != warehouse.WarehouseCd) throw Hidden();
        return row;
    }

    internal async Task<LocationAdoptionResultV1> ReadSpaceOperationOwnedAsync(OperationsAccessV1 outer, Guid operation,
        EngineeringSourceRefV1 decision, ILocationAdoptionDecisionsV1 source, CancellationToken ct)
    {
        outer.RequireLocationTransaction(db);
        return await ReadOriginal(async () =>
        {
            var read = await outer.SourceAsync(OperationsOwnerV1.Location, ct);
            var plan = await ReadDecision(read, source, decision, false, ct);
            await Existing(read, plan, ct);
            var original = await new MainOwnerOperationJournalV1(db).Read(AdoptionOwner, operation, ct) ?? throw Hidden();
            var result = await DiscloseAdoption(read, operation, original, source, ct);
            return result.Decision == decision ? result : throw Hidden();
        });
    }

    private async Task<LocationAdoptionResultV1> DiscloseAdoption(OperationsAccessV1 read, Guid operation,
        MainOwnerOperationJournalV1.Original original, ILocationAdoptionDecisionsV1 source, CancellationToken ct)
    {
        if (original.Actor != read.ActorId || original.Contract != AdoptionContract) throw Hidden();
        var r = JsonSerializer.Deserialize<LocationAdoptionResultV1>(original.Result) ?? throw Hidden();
        var plan = await ReadDecision(read, source, r.Decision, false, ct);
        if (r.OperationId != operation || plan.OperationId != operation || !original.Objects.SequenceEqual([r.LocationId]) || r.WarehouseId != plan.WarehouseId
            || r.SourceLocationId != plan.SourceLocationId || r.SiteId != plan.SiteId || r.LocationId != plan.OperationalLocationId
            || r.CanonicalId != plan.CanonicalId)
            throw Hidden();
        await Existing(read, plan, ct);
        if (plan.Creation != null)
        {
            var view = await Read(read, r.WarehouseId, r.LocationId, ct, forWmsTargetAdoption: plan.UsesWmsTargetDefinition);
            if (r.Effect != "CREATED_QUARANTINED_DRAFT" || r.BusinessRevision != "1" || plan.Creation.OperationId != operation
                || view.SiteRef.Id != r.SiteId || view.ParentId != plan.Creation.ParentLocationId
                || view.ParentState == "SOURCE_DISCLOSURE_UNAVAILABLE") throw Hidden();
            await ReadCreationPolicy(r.WarehouseId, r.LocationId, ct,
                forWmsTargetAdoption: plan.UsesWmsTargetDefinition && read.HoldsWriteFence);
        }
        else if (r.Effect != "REUSED_EXISTING" || r.Etag != plan.ExpectedLocationEtag
            || r.BusinessRevision != plan.ExpectedBusinessRevision) throw Hidden();
        return r;
    }

    private static bool PositiveRevision(string? value) =>
        long.TryParse(value, out var revision) && revision > 0 && Rev(revision) == value;

    private static async Task<T> ReadOriginal<T>(Func<Task<T>> read)
    {
        try { return await read(); }
        catch (CP6.Core.Services.Erp.OrderPriceCorrectionException e) when (e.Status is 403 or 404
            || e.Message is "PHYSICAL_SITE_UNAVAILABLE" or "INITIALIZATION_FENCE_UNSUPPORTED")
        { throw Hidden(); }
    }
}
