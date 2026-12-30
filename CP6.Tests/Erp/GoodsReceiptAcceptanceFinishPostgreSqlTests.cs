using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Pur;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    public sealed partial class PurchaseReceiptAdmissionPostgreSqlTests
    {
        // 只在读取库存执行与两份使用索引的同事务证据时隐藏结果，保留真实应用、原号和全部原件。
        private sealed class MissingStockProof : DbCommandInterceptor
        {
            internal bool Hide;
            internal int Hits;
            public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
                CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
            {
                if (Hide && command.CommandText.Contains("JOIN cp6_quality_policy_v1.effect_uses q", StringComparison.Ordinal))
                {
                    command.CommandText = command.CommandText.Replace("q.xmin=e.xmin", "q.xmin=e.xmin AND false", StringComparison.Ordinal);
                    Hits++;
                }
                return ValueTask.FromResult(result);
            }
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0707_W_proof_gap_never_hides_commercial_or_certifies_stock()
        {
            var proof = new MissingStockProof();
            await using var f = await CycleSource(null, proof);
            await GrantAcceptance(f);
            var next = await SignStockCycle(f, P80);
            var controls = new SimulatedOtherRestrictions(f.Purchase.H, await StockPool(f), f.Task.StockRoot);
            var gr = WithControls(f, controls);
            var id = f.Task.Receipt;
            await gr.IngestAsync(await GrNotice(f), default);
            await gr.IngestAsync(await GrNotice(next), default);
            var applied = await gr.ResumeAsync(id, default);
            var message = (await IssuedForStock(next)).StockKey;
            var stock = Consumer(next);
            Assert.Equal("GAP", (await stock.IngestAsync(next.Task.Id, message, default)).State);
            Assert.Equal("GAP", (await gr.ReadAsync(id, default)).Stock);
            var original = await stock.RecoverAsync(next.Task.Id, message, default);
            Assert.Equal("70.00000000", (await gr.ReadAsync(id, default)).Available);
            proof.Hide = true;
            var partial = await gr.ReadAsync(id, default);
            Assert.True(proof.Hits > 0);
            Assert.Equal(("APPLIED", "UNKNOWN", applied.ApplicationId, (string?)null),
                (partial.Commercial, partial.Stock, partial.ApplicationId, partial.Available));
            var supply = await gr.SupplyAsync(id, default);
            Assert.Equal(applied.ApplicationId, supply.Fact!.Id);
            Assert.Null(supply.Available);
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => gr.ObserveStockAsync(new(next.Task.Id, message), default));
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => stock.ReadAsync(next.Task.Id, message, default));
            proof.Hide = false;
            Assert.Equal(original, await stock.ReadAsync(next.Task.Id, message, default));
            Assert.Equal("70.00000000", (await gr.ReadAsync(id, default)).Available);
            Assert.Equal(1, await AcceptanceCommands(f));
        }

        private static GoodsReceiptAcceptanceV1 WithControls(DecisionFixture f, SimulatedOtherRestrictions controls) =>
            new(f.Purchase.H.Db, f.Authority, ScopeFence(f.Purchase.H), f.Purchase.Gr, f.Author) { Controls = controls };

        [CurrentPermissionPostgresFact]
        public async Task Wp0707_W_completed_receipt_leaves_scan_until_next_change()
        {
            await using var f = await InspectedPurchase();
            var id = f.Task.Receipt;
            var gr = Acceptance(f);
            var target = await Target(f);
            var gap = new AcceptanceGap();
            await using var host = WorkerHost(f, [target], new BadCandidate(), gap);
            var clock = Assert.IsType<ResumeTime>(host.GetRequiredService<TimeProvider>());
            async Task<Guid[]> Batch()
            {
                await using var db = PeerContext(f);
                var identity = new GrResumeIdentityV1();
                identity.Bind(db, target, null);
                var peer = AcceptancePeer(f, db, worker: identity).Owner;
                return (await peer.CandidatesAsync(identity, target, null, id, 10, default)).Select(c => c.Id).ToArray();
            }
            await gr.IngestAsync(await GrNotice(f), default);
            Assert.Equal(id, Assert.Single(await Batch()));
            foreach (var seconds in new[] { 15, 30 })
            {
                gap.BeforeWrite = () => throw new IOException("隔离异常正文不要写入日志");
                await Worker(host).ScanAsync(null, default);
                var messages = await LogFor(host).Batch("启动");
                Assert.Contains(messages, line => line.Contains(id.ToString("D")) && line.Contains($"{seconds} 秒"));
                Assert.Contains(messages, line => line.Contains("00000000-0000-0000-0000-000000000001"));
                Assert.DoesNotContain(messages, line => line.Contains("隔离异常正文"));
                Assert.Equal((1,0,0,0), await Effects(f));
                clock.Advance(seconds);
            }
            await Worker(host).ScanAsync(null, default);
            Assert.Equal("APPLIED", (await gr.ReadAsync(id, default)).Commercial);
            Assert.Empty(await Batch());
            await ApplyLeafVoid(f, 1, [new("0","20"),new("40","100")], [new("20","40")]);
            Assert.Equal(id, Assert.Single(await Batch()));
            Assert.Equal((1,1,1,1), await Effects(f));
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0707_W_line_handoff_current_version_and_hidden_subkeys()
        {
            await using var f = await InspectedPurchase();
            var id = f.Task.Receipt;
            var h = f.Purchase.H;
            var owner = Acceptance(f);
            var url = OwnedHttpPort.Url();
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls(url);
            builder.Logging.ClearProviders();
            builder.Services.AddControllers().AddApplicationPart(typeof(GoodsReceiptController).Assembly);
            builder.Services.AddAuthorization();
            builder.Services.AddSingleton(owner);
            builder.Services.AddSingleton(f.Purchase.Gr);
            builder.Services.AddSingleton<IGoodsReceiptService>(new GoodsReceiptService(h.Db, null!, null!, null!, null!, f.Authority));
            await using var app = builder.Build();
            app.Use(async (context, next) =>
            {
                context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "隔离收货员")], "SIMULATED"));
                await next();
            });
            app.UseAuthorization();
            app.MapControllers();
            await app.StartAsync();
            using var http = new HttpClient { BaseAddress = new Uri(url) };
            string PathFor(Guid receipt, Guid line) =>
                $"/api/pur/gr/v1/receipts/{receipt:D}/lines/{line.ToString("D").ToUpperInvariant()}/handoff-basis";
            async Task<byte[]> Read(string path, HttpStatusCode status)
            {
                using var response = await http.GetAsync(path);
                Assert.Equal(status, response.StatusCode);
                Assert.True(response.Headers.CacheControl?.NoStore);
                return await response.Content.ReadAsByteArrayAsync();
            }
            var path = PathFor(id, f.Task.Part);
            var conflict = await Read(path, HttpStatusCode.Conflict);
            Assert.Contains("GR_ACCEPTANCE_SCOPE_CONFLICT", System.Text.Encoding.UTF8.GetString(conflict));
            await owner.IngestAsync(await GrNotice(f), default);
            var view = await owner.ResumeAsync(id, default);
            using var basis = JsonDocument.Parse(await Read(path + "?scopeVersion=1&basisRevision=1", HttpStatusCode.OK));
            var body = basis.RootElement;
            Assert.Equal(f.Task.Part, body.GetProperty("receiptLineId").GetGuid());
            Assert.False(body.GetProperty("createsMatchOrReturnPermission").GetBoolean());
            Assert.Equal(view.ApplicationId, body.GetProperty("acceptanceRef").GetProperty("id").GetGuid());
            Assert.Equal("90.00000000", body.GetProperty("acceptedRanges")[0].GetProperty("to").GetString());
            Assert.Equal("PENDING", body.GetProperty("valuation").GetProperty("state").GetString());
            Assert.False(string.IsNullOrEmpty(body.GetProperty("currencyCode").GetString()));
            Assert.False(body.TryGetProperty("returnable", out _));
            Assert.Equal(conflict, await Read(path + "?scopeVersion=2", HttpStatusCode.Conflict));
            Assert.Equal(conflict, await Read(path + "?basisRevision=2", HttpStatusCode.Conflict));
            var missing = await Read(PathFor(id, Guid.NewGuid()), HttpStatusCode.NotFound);
            Assert.Equal(missing, await Read(PathFor(Guid.NewGuid(), f.Task.Part), HttpStatusCode.NotFound));
            await ApplyLeafVoid(f, 1, [new("0","20"),new("40","100")], [new("20","40")]);
            Assert.Equal(conflict, await Read(path, HttpStatusCode.Conflict));
            var menu = await h.Db.Sys_Menus.Where(m => m.MenuKey == "pur-po").Select(m => m.MenuId).SingleAsync();
            await h.Db.Sys_RoleActions.Where(a => a.MenuId == menu && a.RoleId == 72 && a.ActionCode == "commercial.read")
                .ExecuteDeleteAsync();
            Assert.Equal(missing, await Read(path + "?scopeVersion=2", HttpStatusCode.NotFound));
            Assert.Equal(missing, await Read(path, HttpStatusCode.NotFound));
            await app.StopAsync();
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0707_W_boxes_stock_first_reassessment_and_real_claim()
        {
            await using var f = Assert.Single(await SubmitMeasuredBatch(await server.CreateIsolatedDatabaseAsync(), "10", true,
                (h, owner) => new StockIqcResultSourceV1(h.Db, owner, ScopeFence(h)), 9, [],
                currentMove: true, policyMinimum: "8", unitsPerBox: 10));
            await GrantAcceptance(f);
            await Decide(f, await Approve(f, await Freeze(f, split:
                [new("0","9","ACCEPTED"),new("9","10","REJECTED")])));
            var pool = await StockPool(f);
            var controls = new SimulatedOtherRestrictions(f.Purchase.H, pool, f.Task.StockRoot);
            var gr = WithControls(f, controls);
            var id = f.Task.Receipt;
            var initial = await ApplyIssued(f);
            // 库存回执沿用检验任务单位，库存分区和可用量按实收基准单位。
            Assert.Equal(("10.00000000","0.00000000"), (initial.CurrentQuantity, initial.NoncurrentQuantity));
            var stockFirst = await gr.ReadAsync(id, default);
            Assert.Equal(("APPLIED","PENDING","90.00000000"), (stockFirst.Stock, stockFirst.Commercial, stockFirst.Available));
            await gr.IngestAsync(await GrNotice(f), default);
            Assert.Equal("9.000000", (await gr.ResumeAsync(id, default)).PoAccepted);
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => ReserveBeforeCorrection(f, controls, pool, "90", "100"));
            await ReserveBeforeCorrection(f, controls, pool, "50", "80");
            Assert.Equal("60.00000000", (await gr.ReadAsync(id, default)).Available);
            await ApplyLeafVoid(f, 1, [new("0","20"),new("40","100")], [new("20","40")]);
            var next = await SignStockCycle(f,
                [new("0","2","ACCEPTED"),new("4","9","ACCEPTED"),new("9","10","REJECTED")]);
            await gr.IngestAsync(await GrNotice(next), default);
            Assert.Equal("70.00000000", (await gr.ResumeAsync(id, default)).Accepted);
            Assert.Null((await gr.SupplyAsync(id, default)).Available);
            var saved = await ApplyIssued(next);
            Assert.Equal(("8.00000000","0.00000000"), (saved.CurrentQuantity, saved.NoncurrentQuantity));
            var view = await gr.ReadAsync(id, default);
            Assert.Equal(("70.00000000","7.000000","40.00000000"), (view.Accepted, view.PoAccepted, view.Available));
            Assert.Equal(view.Available, (await gr.SupplyAsync(id, default)).Available);
            var basis = await gr.HandoffAsync(id, f.Task.Part, "2", "2", default);
            Assert.Equal(["2.00000000", "6.00000000"], basis.ReceiptSlices.Select(s => s.SourceQuantity).ToArray());
            Assert.All(basis.ReceiptSlices, slice =>
            {
                Assert.Equal(f.Task.StockRoot, slice.RootId);
                Assert.Equal("BOX", slice.SourceUom);
                Assert.NotNull(slice.ConversionRef);
                Assert.Equal(basis.EffectiveScopeRef, slice.EffectiveScopeRef);
            });
            Assert.Equal((await gr.ManifestAsync(id, "RECEIPT", 2, default)).Fact, basis.ReceiptFactRef);
            Assert.Equal((await gr.ManifestAsync(id, "ACCEPTANCE", 2, default)).Fact, basis.AcceptanceRef);
            Assert.Equal(initial, await Consumer(f).ReadAsync(f.Task.Id, initial.MessageId, default));
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0707_W_smaller_inventory_unit_blocks_rejected_tail()
        {
            await using var f = Assert.Single(await SubmitMeasuredBatch(await server.CreateIsolatedDatabaseAsync(), "100", true,
                (h, owner) => new StockIqcResultSourceV1(h.Db, owner, ScopeFence(h)), 90, [],
                currentMove: true, unitsPerBox: 1, purchaseDenominator: 10));
            await GrantAcceptance(f);
            await Decide(f, await Approve(f, await Freeze(f, split:
                [new("0","90","ACCEPTED"),new("90","100","REJECTED")])));
            var pool = await StockPool(f);
            var controls = new SimulatedOtherRestrictions(f.Purchase.H, pool, f.Task.StockRoot);
            var gr = WithControls(f, controls);
            await gr.IngestAsync(await GrNotice(f), default);
            var before = await gr.ResumeAsync(f.Task.Receipt, default);
            Assert.Equal(("9.00000000","90.000000"), (before.Accepted, before.PoAccepted));
            var result = await ApplyIssued(f);
            Assert.Equal(("100.00000000","0.00000000"), (result.CurrentQuantity, result.NoncurrentQuantity));
            Assert.Equal("9.00000000", (await gr.ReadAsync(f.Task.Receipt, default)).Available);
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => ReserveBeforeCorrection(f, controls, pool, "9", "10"));
            await ReserveBeforeCorrection(f, controls, pool, "6", "9");
            Assert.Equal("6.00000000", (await gr.SupplyAsync(f.Task.Receipt, default)).Available);
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0707_W_inexact_boundary_never_claims_or_applies()
        {
            await using var f = Assert.Single(await SubmitMeasuredBatch(await server.CreateIsolatedDatabaseAsync(), "9", true,
                (h, owner) => new StockIqcResultSourceV1(h.Db, owner, ScopeFence(h)), 8, [],
                currentMove: true, policyMinimum: "8", unitsPerBox: 1, purchaseDenominator: 3));
            await GrantAcceptance(f);
            await Decide(f, await Approve(f, await Freeze(f, split:
                [new("0","8","ACCEPTED"),new("8","9","REJECTED")])));
            var gr = Acceptance(f);
            var id = f.Task.Receipt;
            await gr.IngestAsync(await GrNotice(f), default);
            var decision = await IssuedForStock(f);
            var stock = Consumer(f);
            await stock.IngestAsync(f.Task.Id, decision.StockKey, default);
            var view = await gr.ReadAsync(id, default);
            Assert.Equal(("UNIT_NOT_EXACT","UNIT_NOT_EXACT"), (view.Commercial,view.Stock));
            Assert.Null(view.TargetApplicationId);
            Assert.Null(view.Available);
            Assert.Equal("UNIT_NOT_EXACT", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                stock.ResumeAsync(f.Task.Id, decision.StockKey, default))).Message);
            Assert.Null((await stock.ReadAsync(f.Task.Id, decision.StockKey, default)).ApplicationId);
            var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                gr.ApplyAsync(id, Guid.NewGuid(), view.Tag, new(view.Heads), default));
            Assert.Equal((422,"UNIT_NOT_EXACT"), (error.Status,error.Message));
            await using var host = WorkerHost(f, [await Target(f)]);
            await Worker(host).ScanAsync(null, default);
            Assert.Contains(await LogFor(host).Batch("启动"), line =>
                line.Contains(id.ToString("D")) && line.Contains("换算"));
            Assert.IsType<ResumeTime>(host.GetRequiredService<TimeProvider>()).Advance(7200);
            await Worker(host).ScanAsync(null, default);
            Assert.DoesNotContain(await LogFor(host).Batch("启动"), line => line.Contains("换算"));
            Assert.Equal((0,0,0,0), await Effects(f));
            Assert.Equal("UNIT_NOT_EXACT", (await gr.ResumeAsync(id, default)).Commercial);
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0707_W_two_boxes_batches_only_changed_leaf_replaced()
        {
            var leaves = await SubmitMeasuredBatch(await server.CreateIsolatedDatabaseAsync(), "10", true,
                (h, owner) => new StockIqcResultSourceV1(h.Db, owner, ScopeFence(h)), null, [], "4",
                currentMove: true, policyMinimum: "3", unitsPerBox: 10);
            await using var c = leaves.Single(f => f.Task.BaseSlots.Length == 4);
            var d = leaves.Single(f => f.Task.BaseSlots.Length == 6);
            await GrantAcceptance(c);
            var gr = Acceptance(c);
            var id = c.Task.Receipt;
            foreach (var leaf in leaves)
            {
                await Decide(leaf, await Approve(leaf, await Freeze(leaf, split: leaf == c
                    ? [new("0","3","ACCEPTED"),new("3","4","REJECTED")]
                    : [new("0","5","ACCEPTED"),new("5","6","REJECTED")])));
                await gr.IngestAsync(await GrNotice(leaf), default);
            }
            var first = await gr.ResumeAsync(id, default);
            Assert.Equal(("80.00000000","8.000000"), (first.Accepted, first.PoAccepted));
            var unchanged = await ApplyIssued(c);
            await ApplyIssued(d);
            await ApplyLeafVoid(d, 1, [new("0","20"),new("30","60")], [new("20","30")]);
            var next = await SignStockCycle(d,
                [new("0","2","ACCEPTED"),new("3","5","ACCEPTED"),new("5","6","REJECTED")]);
            await ApplyIssued(next);
            await gr.IngestAsync(await GrNotice(next), default);
            var after = await gr.ResumeAsync(id, default);
            Assert.Equal(("70.00000000","7.000000","APPLIED"), (after.Accepted, after.PoAccepted, after.Stock));
            Assert.Equal("30.00000000", after.Lines.Single(l => l.PartId == c.Task.Part).Accepted);
            Assert.Equal("40.00000000", after.Lines.Single(l => l.PartId == d.Task.Part).Accepted);
            var retained = await gr.HandoffAsync(id, c.Task.Part, "2", "2", default);
            var replaced = await gr.HandoffAsync(id, d.Task.Part, "2", "2", default);
            Assert.Equal(retained.ScopeSetRef, replaced.ScopeSetRef);
            Assert.NotEqual(retained.EffectiveScopeRef, replaced.EffectiveScopeRef);
            Assert.Single(retained.ReceiptSlices);
            Assert.Equal(2, replaced.ReceiptSlices.Length);
            Assert.All(replaced.ReceiptSlices, s => Assert.Equal(d.Task.StockRoot, s.RootId));
            Assert.Null(after.Available);
            Assert.Equal(unchanged, await Consumer(c).ReadAsync(c.Task.Id, unchanged.MessageId, default));
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0707_W_received_gap_applied_and_current_free_are_distinct()
        {
            await using var first = Assert.Single(await SubmitMeasuredBatch(await server.CreateIsolatedDatabaseAsync(), "80", true,
                (h, owner) => new StockIqcResultSourceV1(h.Db, owner, ScopeFence(h)), 70, [], currentMove: true));
            await GrantAcceptance(first);
            await Decide(first, await Approve(first, await Freeze(first, split:
                [new("0","70","ACCEPTED"),new("70","80","REJECTED")])));
            var pool = await StockPool(first);
            var controls = new SimulatedOtherRestrictions(first.Purchase.H, pool, first.Task.StockRoot);
            var gr = WithControls(first, controls);
            var id = first.Task.Receipt;
            await gr.IngestAsync(await GrNotice(first), default);
            await gr.ResumeAsync(id, default);
            var stock = Consumer(first);
            var message = (await IssuedForStock(first)).StockKey;
            await stock.IngestAsync(first.Task.Id, message, default);
            var pending = await gr.ReadAsync(id, default);
            Assert.Equal("RECEIVED", pending.Stock);
            Assert.Null(pending.Available);
            await stock.ResumeAsync(first.Task.Id, message, default);
            Assert.Equal("70.00000000", (await gr.ReadAsync(id, default)).Available);
            await ReserveBeforeCorrection(first, controls, pool, "35", "65");
            Assert.Equal("40.00000000", (await gr.SupplyAsync(id, default)).Available);
            await ApplyLeafVoid(first, 1, [new("0","20"),new("25","80")], [new("20","25")]);
            Assert.Null((await gr.ReadAsync(id, default)).Available);
            var second = await SignStockCycle(first,
                [new("0","20","ACCEPTED"),new("25","70","ACCEPTED"),new("70","80","REJECTED")]);
            await gr.IngestAsync(await GrNotice(second), default);
            await ApplyIssued(second);
            var before = await gr.ReadAsync(id, default);
            Assert.Equal(("READY","APPLIED","35.00000000"), (before.Commercial,before.Stock,before.Available));
            var applied = await gr.ResumeAsync(id, default);
            Assert.Equal(("65.00000000","35.00000000"), (applied.Accepted,applied.Available));
            Assert.Equal("35.00000000", (await gr.SupplyAsync(id, default)).Available);
            controls.Complete = false;
            Assert.Null((await gr.ReadAsync(id, default)).Available);
            Assert.Null((await Acceptance(first).ReadAsync(id, default)).Available);
        }
    }
}
