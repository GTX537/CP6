using System.Text.Json;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Sys;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Po = CP6.Core.Services.Pur.PurchaseOrderCommercialOwner;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Po_write_catalog_allows_preparation_and_fence_after_all_migrations()
    {
        await using var h = await Seed();
        Assert.Empty(await h.Db.Database.GetPendingMigrationsAsync());
        foreach (var action in new[] { "query", "source.read", "commercial.read", "command.read", "create.prepare", "command.fence" })
            await EngineeringAction(h, Po.Menu, action);
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_po_v1.site_access VALUES ({h.Tenant},{h.User},{UseLegal},'BPA','REAL',clock_timestamp()+interval '1 hour',NULL)
            """);
        var catalog = new AuthorizationCatalogStoreV1();
        catalog.RegisterScope(Po.Menu, "采购订单", [1, 2, 3, 4, 5], 1);
        catalog.RegisterFields(Po.Menu, Po.PermissionFields);
        catalog.Seal();
        var http = new OperationsHttp { HttpContext = h.Http };
        var authority = new OperationsOwnerV1(h.Db, http, _ => Task.FromResult(h.User), catalog.Capture);
        var po = new Po(h.Db, authority, http, null!, null!, TimeProvider.System) { Catalog = catalog.Capture };
        const string path = "/api/pur/po/v1/preparations";
        var draft = Po.Canonical(new Po.PreparationInput(null, "BPA", h.User.ToString("D"), "STANDARD", GlBusinessDay, null, null, []));
        var command = Guid.NewGuid();
        Task<RfqReply> Create(Guid id) => po.Write("preparation.create", null, path, id, draft, default);

        var created = await Create(command);
        Assert.Equal(201, created.Status);
        Assert.Equal("PREPARATION_CREATED", RfqCommercialWire.Parse<JsonElement>(created.Body).GetProperty("effect").GetString());
        Assert.Equal(created.Body, (await po.Original(command, default)).Body);

        var original = Guid.NewGuid();
        var fence = await po.Fence(original, Guid.NewGuid(), Po.Canonical(new
        {
            originalMethod = "POST", originalPath = path,
            originalRequestHash = RfqCommercialWire.Hash(RfqCommercialWire.CommandInput("POST", path, draft))
        }), default);
        Assert.Equal(200, fence.Status);
        Assert.Equal("LOCAL_COMMAND_FENCED", RfqCommercialWire.Parse<JsonElement>(fence.Body).GetProperty("effect").GetString());
        var rejected = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Create(original));
        Assert.Equal((410, "PO_COMMAND_FENCED"), (rejected.Status, rejected.Message));
        Assert.Equal(1, await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_po_v1.preparations WHERE tenant_id={h.Tenant}
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task Po_write_catalog_rejects_missing_acceptance_unknown_trigger_and_changed_definition()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261223060000_SpaceTargetAdoptionV1");
        await using var db = server.ContextForDatabase(database, new TenantContext());
        async Task Reject()
        {
            var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Po.RequireWriteCatalog(db, default));
            Assert.Equal((503, "PO_WRITE_CATALOG_UNPROVEN"), (error.Status, error.Message));
        }

        await Reject();
        await db.Database.MigrateAsync();
        await Po.RequireWriteCatalog(db, default);
        foreach (var change in new[]
        {
            "CREATE TRIGGER extra BEFORE UPDATE ON cp6_po_v1.orders EXECUTE FUNCTION cp6_pur_gr_v1.immutable()",
            "ALTER TABLE cp6_po_v1.acceptance_snapshots DISABLE TRIGGER gr_immutable",
            "CREATE OR REPLACE TRIGGER gr_immutable BEFORE UPDATE ON cp6_po_v1.acceptance_snapshots EXECUTE FUNCTION cp6_pur_gr_v1.immutable()",
            "CREATE OR REPLACE TRIGGER gr_immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_po_v1.acceptance_snapshots EXECUTE FUNCTION cp6_scope_authorization_v1.immutable()",
            "ALTER FUNCTION cp6_pur_gr_v1.immutable() SECURITY DEFINER",
            "ALTER FUNCTION cp6_pur_gr_v1.immutable() SET search_path = pg_catalog",
            "CREATE OR REPLACE FUNCTION cp6_pur_gr_v1.immutable() RETURNS trigger LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp AS $$ BEGIN RETURN NULL; END $$"
        })
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            await db.Database.ExecuteSqlRawAsync(change);
            await Reject();
            await tx.RollbackAsync();
        }
    }
}
