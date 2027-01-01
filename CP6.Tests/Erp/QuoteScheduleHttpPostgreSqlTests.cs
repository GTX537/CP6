using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Pub;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Erp;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task WP0412D2R1_Sales_put_rejects_pack_before_recording_and_accepts_exact_quantities()
    {
        await using var h = await Seed();
        var fixture = await DirectSeal(h, estimate => DirectIdentity(h,
            (estimate.Versions[0].Customer.Id, estimate.SourceFixture.Customer)),
            saveOffer: SaveOffer, sealOffer: SealOffer, configure: (body, sources) =>
                (body with { Lines = [body.Lines.Single() with { Quantity = "2" }] }, sources));
        var f = await ReadyOrder(h, fixture);
        var owner = SalesQuote(h, f);
        var order = (await CommitOrder(owner, f, await SourcePlan(owner, f))).Order!;
        var line = Assert.Single(order.Source.Lines);
        Assert.Equal("2", line.Allocation.RequestedQuantity);

        await GrantEngineeringRevision(h);
        await RevisionRule(h);
        var parent = await MakeRevision(Revisions(h));
        foreach (var action in new[] { "query", "add", "edit" }) await EngineeringAction(h, "file-content", action);
        h.Db.Sys_RoleDataScopes.Add(new() { RoleId = 72, ResourceKey = "file-content", ScopeType = 5 });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        var bytes = "交期日历"u8.ToArray();
        var file = new FileUploadV1(Guid.NewGuid(), Guid.NewGuid(), parent.Reference, "日历.txt",
            bytes.Length, FileContentBytesV1.Digest(bytes), "交期日历原件");
        var files = ContentOwner(h, new ContentStore(), new ContentInspector());
        await files.UploadAsync(file, new MemoryStream(bytes));
        var proof = (await files.ReadAsync(file.FileId)).ContentRef;
        var date = new SalesDraftDateV1("DATE", new(2027, 7, 1), null, "收货", "UTC",
            DraftRef(proof.Owner, proof.Id, proof.Version, proof.Digest));
        var sales = SalesDraftOwnerFor(h, files: files, protection: f.Offer.Fixture.Quote.Protection);
        await GrantUomProfile(h);
        var units = Units(h);
        var first = (await MakeUnit(units, BaseUnit(line.Unit.UnitKey, line.Unit.Dimension, 0)
            with { PackMultiple = "2" })).Reference;

        // 与建单 HTTP 夹具一样仅模拟入口主体，使用正式控制器、过滤器、销售 Owner 和隔离库。
        var url = OwnedHttpPort.Url();
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls(url);
        builder.Logging.ClearProviders();
        builder.Services.AddControllers().AddApplicationPart(typeof(SalesOrderDraftController).Assembly);
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton(sales);
        await using var app = builder.Build();
        app.Use(async (context, next) =>
        {
            context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier,
                h.User.ToString("D"))], "SIMULATED"));
            await next();
        });
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(url + "/api/main/v1/sales-orders/") };
        var path = $"{order.OrderId:D}/draft";
        var head = await sales.ReadAsync(order.OrderId);
        var journal = new MainOwnerOperationJournalV1(h.Db);
        async Task Put(string quantity, int scale, string? pack, string? rejection = null)
        {
            var old = await units.ReadAsync(first.Id, null);
            if (old.Profile.QuantityScale != scale || old.Profile.PackMultiple != pack)
                await units.CommandAsync(Revise(old, old.Profile with { QuantityScale = scale, PackMultiple = pack }));
            var current = (await units.ReadAsync(first.Id, null)).Reference;
            var uom = DraftRef(current.Owner, current.Id, current.Version, current.Digest);
            var locator = new SalesDraftLocatorV1(SalesOrderDraftOwnerV1.SaveOperation, Guid.NewGuid().ToString("D"));
            using var request = new HttpRequestMessage(HttpMethod.Put, path);
            request.Headers.Add("Idempotency-Key", locator.CommandKey);
            request.Headers.Add("If-Match", head.Etag);
            request.Content = JsonContent.Create(head.Draft! with
            {
                Schedules = [new(null, line.OrderLineId, new(quantity, uom), date, null, null)]
            });
            using var response = await client.SendAsync(request);
            Assert.True(response.Headers.CacheControl?.NoStore);
            var after = await sales.ReadAsync(order.OrderId);
            var row = await LedgerTransaction(h.Db, () => journal.Read(SalesOrderDraftOwnerV1.Owner,
                SalesOrderDraftOwnerV1.StorageKey(locator), default));
            if (rejection != null)
            {
                Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
                Assert.Equal(rejection, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString());
                Assert.Null(row);
                Assert.Equal(head.Etag, after.Etag);
                Assert.Equal(head.EditingVersion, after.EditingVersion);
                return;
            }
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var result = await response.Content.ReadFromJsonAsync<SalesDraftReceiptV1>();
            Assert.Equal(locator, result!.Locator);
            Assert.Equal("COMMITTED", row!.State);
            Assert.Equal(int.Parse(head.EditingVersion!) + 1, int.Parse(after.EditingVersion!));
            Assert.Equal(after.EditingVersion, result.TargetVersion);
            var schedule = Assert.Single(after.Draft!.Schedules);
            Assert.Equal(quantity, schedule.Quantity.Value);
            Assert.Equal(uom, schedule.Quantity.Uom);
            Assert.Equal(date, schedule.RequiredDate);
            head = after;
        }

        await Put("1", 0, "2", "UOM_PACK_MULTIPLE_VIOLATION");
        await Put("2", 0, "2");
        Assert.Equal("2", head.EditingVersion);
        await Put("1.0", 0, null, "UOM_PRECISION_EXCEEDED");
        await Put("1.1", 0, null, "UOM_PRECISION_EXCEEDED");
        foreach (var scale in new[] { 0, 18, 19, 1024 }) await Put("1", scale, null);
        await app.StopAsync();
    }
}
