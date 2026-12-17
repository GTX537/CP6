using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Wms;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Wms;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [Fact]
    public void Wp0904_H6_original_coordinates_reject_crossing_void_rounding_and_signed_zero()
    {
        QualityRangeV1[] valid = [new("0", "20"), new("40", "100")];
        IqcPartitionV1.Complete(valid, [new("0", "20", "ACCEPTED"), new("40", "90", "ACCEPTED"),
            new("90", "100", "REJECTED")]);
        Assert.Equal("CROSSES_VOID", Assert.Throws<OrderPriceCorrectionException>(() =>
            IqcPartitionV1.Complete(valid, [new("0", "100", "ACCEPTED")])).Message);
        Assert.Equal("RANGE_GAP", Assert.Throws<OrderPriceCorrectionException>(() =>
            IqcPartitionV1.Complete([new("0", "100")], [new("0", "90", "ACCEPTED"), new("95", "100", "REJECTED")])).Message);
        Assert.Equal("RANGE_OVERLAP", Assert.Throws<OrderPriceCorrectionException>(() =>
            IqcPartitionV1.Complete([new("0", "100")], [new("0", "90", "ACCEPTED"), new("85", "100", "REJECTED")])).Message);
        foreach (var value in new[] { "-0", "1.000000001", "01", "1e-8" })
            Assert.Equal(400, Assert.Throws<OrderPriceCorrectionException>(() =>
                IqcPartitionV1.Complete([new("0", "1")], [new(value, "1", "ACCEPTED")])).Status);
        IqcPartitionV1.Complete([new("0", "1")], [new("0", "0.00000001", "HOLD"), new("0.00000001", "1", "PENDING")]);
    }

    public sealed partial class PurchaseReceiptAdmissionPostgreSqlTests
    {
        [CurrentPermissionPostgresFact]
        public async Task Wp0904_H2_http_original_delivery_and_hidden_children_have_identical_denials()
        {
            await using var f = await SubmittedLeaf();
            var root = Environment.GetEnvironmentVariable("CP6_IQC_BROWSER_ROOT");
            var url = OwnedHttpPort.Url();
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls(url);
            builder.Logging.ClearProviders();
            builder.Services.AddControllers().AddApplicationPart(typeof(QcInspectionController).Assembly);
            builder.Services.AddAuthorization();
            builder.Services.AddHttpContextAccessor();
            // 只在回环隔离库使用已建立好各自 IAM 权限和租约的两位合成人员。
            builder.Services.AddScoped(sp => sp.GetRequiredService<IHttpContextAccessor>().HttpContext!
                .Request.Headers["X-Iqc-Fixture"] == "review" ? f.Reviewer : f.Author);
            builder.Services.AddScoped<IQcInspectionService>(_ => new QcInspectionService(f.Purchase.H.Db,
                new WmsSequenceService(f.Purchase.H.Db), null!, f.Authority));
            await using var app = builder.Build();
            using var files = root == null ? null : new PhysicalFileProvider(Path.Combine(root, "site"));
            if (files != null) app.UseStaticFiles(new StaticFileOptions { FileProvider = files });
            const string prefix = "/api/wms/qc-inspection/purchase/v1";
            using var serial = new SemaphoreSlim(1);
            app.Use(async (context, next) =>
            {
                if (!context.Request.Path.StartsWithSegments(prefix) ||
                    context.Request.Headers.Origin.Count > 0 && context.Request.Headers.Origin != url)
                {
                    context.Response.StatusCode = 404;
                    return;
                }
                await serial.WaitAsync(context.RequestAborted);
                try
                {
                    context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "隔离检验")], "SIMULATED"));
                    await next();
                }
                finally { serial.Release(); }
            });
            app.UseAuthorization();
            app.MapControllers();
            await app.StartAsync();
            using var http = new HttpClient { BaseAddress = new Uri(url), Timeout = TimeSpan.FromMinutes(1) };
            var id = f.Task.Id;
            var path = $"{prefix}/tasks/{id:D}/disposition";
            if (root != null)
            {
                // 浏览器先核对一份真实转移包并退回，再走完整决定与双交接。
                var transfer = await Freeze(f, "TRANSFER", [new("0", "40", "PENDING")], [new("0", "10")],
                    IqcEvidenceV1.Digest(new { id, basis = "隔离复检" }));
                Assert.Equal("FROZEN", transfer.State);
                await File.WriteAllTextAsync(Path.Combine(root, "ready.json"), JsonSerializer.Serialize(new { url, id }));
                using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(12));
                while (!File.Exists(Path.Combine(root, "continue"))) await Task.Delay(500, deadline.Token);
                Assert.Equal("DECIDED", (await f.Author.DispositionAsync(id, default)).State);
            }
            var result = root == null ? await Decide(f, await Approve(f, await Freeze(f))) : null;
            var view = await http.GetFromJsonAsync<IqcDispositionViewV1>(path);
            Assert.NotNull(view);
            var leg = $"{path}/deliveries/{view.Gr.Key:D}";
            var wire = await http.GetByteArrayAsync(leg);
            Assert.Equal((await f.Author.DeliveryAsync(id, view.Gr.Key!.Value, default)).Body, wire);
            var proof = $"{path}/decisions/{view.LastDecision!.Reference.Id:D}/scope-proof";
            Assert.Equal(view.LastDecision.ScopeProof, await http.GetFromJsonAsync<IqcScopeProofV1>(proof));
            var missing = await Denial($"{path}/deliveries/{Guid.NewGuid():D}");
            Assert.Equal(missing, await Denial($"{path}/decisions/{Guid.NewGuid():D}/scope-proof"));
            Assert.Equal(missing, await Denial($"{prefix}/tasks/{Guid.NewGuid():D}/disposition"));
            Assert.Equal(missing, await Denial($"{prefix}/operations/{Guid.NewGuid():D}"));
            f.Evidence.HideDisposition = true;
            Assert.Equal(missing, await Denial(leg));
            Assert.Equal(missing, await Denial(proof));
            Assert.Equal(missing, await Denial(path));
            if (result != null)
            {
                http.DefaultRequestHeaders.Add("X-Iqc-Fixture", "review");
                Assert.Equal(missing, await Denial($"{prefix}/operations/{result.RequestKey:D}"));
                f.Evidence.HideDisposition = false;
                Assert.Equal(result, await http.GetFromJsonAsync<IqcTaskReceiptV1>($"{prefix}/operations/{result.RequestKey:D}"));
            }
            var h = f.Purchase.H;
            await using (var other = server.Context(new CP6.Core.Services.Common.TenantContext { CurrentTenantId = Guid.NewGuid() }))
            {
                var foreign = new IqcDispositionStoreV1(other, ScopeEnvironment);
                Assert.Null(await foreign.Delivery(id, view.Gr.Key.Value, default));
                Assert.Null((await foreign.Read(id, default)).Latest);
                Assert.Null(await foreign.DecisionTask(view.LastDecision.Reference.Id, default));
            }
            f.Evidence.HideDisposition = false;
            // 多个测试租户共享菜单目录。撤权只在本探针内生效，断言中断时也必须恢复原始值。
            var menu = h.Db.Sys_Menus.Where(m => m.MenuKey == "wms-qc-inspection");
            var enabled = await menu.Select(m => m.Enable).SingleAsync();
            Assert.True(enabled);
            try
            {
                Assert.Equal(1, await menu.ExecuteUpdateAsync(set => set.SetProperty(m => m.Enable, false)));
                Assert.Equal(missing, await Denial(path));
                Assert.Equal(missing, await Denial(proof));
                Assert.Equal(missing, await Denial(leg));
            }
            finally
            {
                await menu.ExecuteUpdateAsync(set => set.SetProperty(m => m.Enable, enabled));
            }
            Assert.Equal(wire, await http.GetByteArrayAsync(leg));
            await app.StopAsync();

            async Task<byte[]> Denial(string route)
            {
                using var response = await http.GetAsync(route);
                Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
                var bytes = await response.Content.ReadAsByteArrayAsync();
                Assert.NotEmpty(bytes);
                return bytes;
            }
        }
    }
}
