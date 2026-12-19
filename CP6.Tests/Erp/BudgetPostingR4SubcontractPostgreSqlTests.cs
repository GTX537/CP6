using CP6.Core.Services.Common;
using CP6.Entity.DomainModels.Pur;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [TenantManagementPostgresTheory]
    [InlineData("price", true)]
    [InlineData("price", false)]
    [InlineData("material", true)]
    [InlineData("material", false)]
    [InlineData("header", true)]
    [InlineData("added", true)]
    [InlineData("deleted", true)]
    [InlineData("moved", true)]
    public async Task WP1113R4_pending_subcontract_inputs_never_flush_with_voucher(string change, bool commit)
    {
        await using var harness = await Seed();
        var (line, probe, service) = await CostSetup(harness, "none");
        var db = harness.Db;
        await using var outer = await db.Database.BeginTransactionAsync();
        var material = db.PoConsignMaterials.Local.Single();
        var order = db.PurchaseOrders.Local.Single();
        switch (change)
        {
            case "price": line.UnitPrice = 25m; break;
            case "material": material.ConsignQty = 8m; break;
            case "header": order.Type = 1; break;
            case "added":
                db.PoConsignMaterials.Add(new PoConsignMaterial
                {
                    PoNo = line.PoNo, LineNo = line.LineNo, ConsignItemId = "EXTRA", ConsignQty = 1m, ConsignUnitCost = 60m,
                });
                break;
            case "deleted": db.PoConsignMaterials.Remove(material); break;
            case "moved": material.LineNo++; break;
            default: throw new ArgumentOutOfRangeException(nameof(change));
        }
        var error = await Record.ExceptionAsync(() => service.CalcFinishedCostAsync(line.PoNo, 1, 4m, "SIMULATED"));
        var writes = await PostingCount(db);
        if (commit) await outer.CommitAsync();
        else await outer.RollbackAsync();
        await using var fresh = server.Context(new TenantContext { CurrentTenantId = harness.Tenant });
        Assert.Equal(10m, (await fresh.PurchaseOrderLines.AsNoTracking().SingleAsync(row => row.Id == line.Id)).UnitPrice);
        Assert.Equal(2, (await fresh.PurchaseOrders.AsNoTracking().SingleAsync(row => row.Id == order.Id)).Type);
        var saved = await fresh.PoConsignMaterials.AsNoTracking().SingleAsync();
        Assert.Equal((material.Id, 1, 2m, 10m), (saved.Id, saved.LineNo, saved.ConsignQty, saved.ConsignUnitCost));
        Assert.False(await fresh.JournalEntries.AnyAsync());
        Assert.False(await fresh.JournalLines.AnyAsync());
        Assert.Equal(0, await PostingCount(fresh));
        Assert.Equal(0, writes);
        Assert.Equal("E-PUR-078", Assert.IsType<InvalidOperationException>(error).Message);
        Assert.Null(probe.Decision);
    }
}
