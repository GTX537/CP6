using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Wms;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Pur;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    public sealed partial class PurchaseReceiptAdmissionPostgreSqlTests
    {
        [CurrentPermissionPostgresFact]
        public async Task Wp0707_stock_first_http_recovery_and_identical_hidden_subkeys()
        {
            await using var f = await InspectedPurchase();
            var task = f.Task;
            var id = task.Receipt;
            var h = f.Purchase.H;
            var stock = Consumer(f);
            var key = (await f.Author.DispositionAsync(task.Id, default)).Stock.Key!.Value;
            await stock.IngestAsync(task.Id, key, default);
            Assert.Equal("APPLIED", (await stock.ResumeAsync(task.Id, key, default)).State);
            var owner = Acceptance(f);
            var notice = await GrNotice(f);
            await VerifyCommittedInbox(f, notice);
            var before = await owner.ReadAsync(id, default);
            Assert.Equal(("READY","APPLIED"), (before.Commercial,before.Stock));
            Assert.Null(before.PoAccepted);
            var controls = new SimulatedOtherRestrictions(h, await StockPool(f), task.StockRoot);
            var proven = new GoodsReceiptAcceptanceV1(h.Db, f.Authority, ScopeFence(h), f.Purchase.Gr, f.Author)
                { Controls = controls };
            Assert.Equal("90.00000000", (await proven.ReadAsync(id, default)).Available);
            controls.Change("0", "5");
            Assert.Equal("85.00000000", (await proven.ReadAsync(id, default)).Available);
            controls.Complete = false;
            Assert.Null((await proven.ReadAsync(id, default)).Available);
            var stale = await owner.ClaimAsync(id, default);
            var current = await owner.ClaimAsync(id, default);
            Assert.Equal("GR_LEASE_STALE", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                owner.ResumeClaimAsync(stale, before, default))).Message);
            var root = Environment.GetEnvironmentVariable("CP6_GR_ACCEPTANCE_BROWSER_ROOT");
            var url = OwnedHttpPort.Url();
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls(url);
            builder.Logging.ClearProviders();
            builder.Services.AddControllers().AddApplicationPart(typeof(GoodsReceiptController).Assembly);
            builder.Services.AddAuthorization();
            builder.Services.AddSingleton(owner);
            builder.Services.AddSingleton(f.Purchase.Gr);
            var legacy = new GoodsReceiptService(h.Db, null!, null!, null!, null!, f.Authority);
            builder.Services.AddSingleton<IGoodsReceiptService>(legacy);
            await using var app = builder.Build();
            using var files = root == null ? null : new PhysicalFileProvider(Path.Combine(root, "site"));
            if (files != null) app.UseStaticFiles(new StaticFileOptions { FileProvider = files });
            using var serial = new SemaphoreSlim(1);
            app.Use(async (context, next) =>
            {
                if (!(context.Request.Path.StartsWithSegments("/api/pur/gr/v1") ||
                      context.Request.Path.StartsWithSegments("/internal/pur/gr/v1")) ||
                    context.Request.Headers.Origin.Count > 0 && context.Request.Headers.Origin != url)
                {
                    context.Response.StatusCode = 404;
                    return;
                }
                await serial.WaitAsync(context.RequestAborted);
                try
                {
                    context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "隔离收货员")], "SIMULATED"));
                    await next();
                }
                finally { serial.Release(); }
            });
            app.UseAuthorization();
            app.MapControllers();
            await app.StartAsync();
            using var http = new HttpClient { BaseAddress = new Uri(url), Timeout = TimeSpan.FromMinutes(1) };
            var path = $"/api/pur/gr/v1/receipts/{id:D}";
            using var ingress = await http.PostAsJsonAsync("/internal/pur/gr/v1/quality-notices", notice.Envelope);
            Assert.Equal(HttpStatusCode.Accepted, ingress.StatusCode);
            Assert.Equal(notice.OriginalId, (await ingress.Content.ReadFromJsonAsync<GrIngressV1>())!.OriginalId);
            var view = await http.GetFromJsonAsync<GrAcceptanceViewV1>(path + "/acceptance");
            Assert.Equal(before.Tag, view!.Tag);
            Assert.Equal(before.TargetApplicationId, view.TargetApplicationId);
            var missing = await Denial($"{path}/acceptance/commands/{Guid.NewGuid():D}");
            Assert.Equal(missing, await Denial($"{path}/scope-sets/99"));
            Assert.Equal(missing, await Denial($"/api/pur/gr/v1/receipts/{Guid.NewGuid():D}/acceptance"));
            Assert.Equal(missing, await Denial($"/internal/pur/gr/v1/ingress/{Guid.NewGuid():D}"));
            Assert.Equal(missing, await Denial($"/internal/pur/gr/v1/facts/{id:D}/ACCEPTANCE/34"));
            await Post(Guid.NewGuid(), before.Tag + ", " + before.Tag, HttpStatusCode.PreconditionFailed);
            await Post(Guid.NewGuid(), before.Tag, HttpStatusCode.BadRequest, new { heads = before.Heads, rate = 1 });
            var request = Guid.NewGuid();
            if (root != null)
            {
                await File.WriteAllTextAsync(Path.Combine(root, "ready.json"), JsonSerializer.Serialize(new { url, id }));
                using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(5));
                while (!File.Exists(Path.Combine(root, "observed.txt"))) await Task.Delay(400, deadline.Token);
                Assert.Equal("APPLIED", (await owner.ReadAsync(id, default)).Commercial);
            }
            var result = await Post(request, before.Tag, HttpStatusCode.OK);
            Assert.Equal(before.TargetApplicationId, result!.ApplicationId);
            Assert.Equal(result, await http.GetFromJsonAsync<GrAcceptanceResultV1>($"{path}/acceptance/commands/{request:D}"));
            Assert.Equal(result.ApplicationId, (await owner.ResumeClaimAsync(current, before, default)).ApplicationId);
            await Post(request, before.Tag, HttpStatusCode.Conflict, new GrApplyV1(new string('a',64)));
            var after = await owner.ReadAsync(id, default);
            Assert.Equal(("90.00000000","90.000000","APPLIED"), (after.Accepted, after.PoAccepted, after.Stock));
            Assert.Null(after.Available);
            if (root != null)
            {
                var receipt = await f.Purchase.Gr.ReadReceiptAsync(id, default);
                var sample = new
                {
                    receipt = new { receipt.Id, receipt.ScopeVersion, receipt.ScopeTag, receipt.Physical,
                        amounts = receipt.Amounts.Select(a => new { a.PartId, a.CoordinateUnit, a.EffectiveQuantity, a.OriginalPhysicalQuantity }) },
                    ready = view, result, applied = after
                };
                await File.WriteAllBytesAsync(Path.Combine(root, "server-wire.json"),
                    JsonSerializer.SerializeToUtf8Bytes(sample, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
            }
            var original = await owner.FactAsync(id, 1, default);
            Assert.Equal(1, original.Revision);
            Assert.Equal("E-PUR-035", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
                legacy.ApplyQcResultAsync(id.ToString("D").ToUpperInvariant(), null))).Message);
            await using (var other = server.ContextForDatabase(h.Db.Database.GetDbConnection().Database,
                new TenantContext { CurrentTenantId = Guid.NewGuid() }))
            {
                var store = new GoodsReceiptAcceptanceStoreV1(other);
                await using var tx = await other.Database.BeginTransactionAsync();
                var cut = await new GoodsReceiptStoreV1(other).Capture(default);
                Assert.Null(await store.Command(h.User, request, id, cut, default));
                Assert.Null(await store.Fact(id, 1, cut, default));
                Assert.Empty(await store.Inbox(GoodsReceiptAcceptanceStoreV1.Quality, cut).ToArrayAsync());
                await tx.RollbackAsync();
            }
            var menu = await h.Db.Sys_Menus.Where(m => m.MenuKey == "pur-gr").Select(m => m.MenuId).SingleAsync();
            var actions = h.Db.Sys_RoleActions.Where(a => a.MenuId == menu && a.RoleId == 72);
            await actions.Where(a => a.ActionCode == "acceptance.apply").ExecuteDeleteAsync();
            await Post(Guid.NewGuid(), before.Tag, HttpStatusCode.NotFound);
            Assert.Equal(result, await owner.QueryAsync(id, request, default));
            await actions.Where(a => a.ActionCode == "inspection.read").ExecuteDeleteAsync();
            foreach (var target in new[] { path + "/acceptance", $"{path}/acceptance/commands/{request:D}",
                $"{path}/acceptance/commands/{Guid.NewGuid():D}", $"{path}/scope-sets/1", $"{path}/inspection-sources",
                $"/internal/pur/gr/v1/ingress/{notice.MessageId:D}", $"/internal/pur/gr/v1/facts/{id:D}/ACCEPTANCE/1",
                $"/internal/pur/gr/v1/receipts/{id:D}/supply-acceptance" })
                Assert.Equal(missing, await Denial(target));
            await Post(request, before.Tag, HttpStatusCode.NotFound, new GrApplyV1(new string('a',64)));
            await app.StopAsync();

            async Task<byte[]> Denial(string route)
            {
                using var response = await http.GetAsync(route);
                Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
                Assert.True(response.Headers.CacheControl?.NoStore);
                var data = await response.Content.ReadAsByteArrayAsync();
                Assert.NotEmpty(data);
                return data;
            }

            async Task<GrAcceptanceResultV1?> Post(Guid operation, string tag, HttpStatusCode status, object? body = null)
            {
                using var message = new HttpRequestMessage(HttpMethod.Post, path + "/acceptance/apply");
                message.Headers.Add("Idempotency-Key", operation.ToString("D"));
                message.Headers.TryAddWithoutValidation("If-Match", tag);
                message.Content = JsonContent.Create(body ?? new GrApplyV1(before.Heads));
                using var response = await http.SendAsync(message);
                Assert.Equal(status, response.StatusCode);
                Assert.True(response.Headers.CacheControl?.NoStore);
                if (status == HttpStatusCode.NotFound) Assert.Equal(missing, await response.Content.ReadAsByteArrayAsync());
                return status == HttpStatusCode.OK ? await response.Content.ReadFromJsonAsync<GrAcceptanceResultV1>() : null;
            }
        }
    }
}
