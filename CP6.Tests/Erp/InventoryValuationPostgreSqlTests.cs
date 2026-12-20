using System.Data;
using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Fin.InventoryValuation;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Wms;
using CP6.Tests.Fin;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Fin;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    public sealed partial class PurchaseReceiptAdmissionPostgreSqlTests
    {
        private const string Unit = "123456789012345678901234567890123456789012345678901234567890123456789012345678901234567890.125000000000000000";
        private sealed record Scenario(Purchase Purchase, InventoryValuationOwnerV1 Owner, Guid Ledger,
            InboundOriginalResultV1 Posted) : IAsyncDisposable
        {
            public ValueTask DisposeAsync() => Purchase.DisposeAsync();
            internal Harness H => Purchase.H;
            internal Guid Gr => Purchase.Receipt.Id;
            internal Guid Part(int index) => Purchase.Receipt.Parts[index].Id;
            internal Task<InventoryPreparationV1> Prepare(int index) => Owner.PrepareAsync(Ledger, Gr, Part(index), default);
            internal InventoryValuationOwnerV1 Other(CP6Context db)
            {
                var h = H with { Db = db };
                var (access, _, gr) = Owners(h, db, Purchase.Catalog, Purchase.Professional);
                var seq = new WmsSequenceService(db);
                var protocol = new InboundService(db, seq, new StockMovementService(db, seq, owner: access),
                    owner: access, receiptSources: new([gr])).ReceiptProtocol;
                return new(db, access, ScopeFence(h), gr, protocol, new(db, ScopeEnvironment.ToString("D")));
            }
        }

        private Task<Scenario> RealReceipts(params IInterceptor[] interceptors) => InventoryReceipts(false, interceptors);

        private async Task<Scenario> InventoryReceipts(bool sameLot, params IInterceptor[] interceptors)
        {
            var p = await CreatePurchaseFixture(null, null, null, true, sameLot, interceptors);
            var h = p.H;
            foreach (var action in new[] { "inventory-read", "inventory-register", "inventory-value" })
                await EngineeringAction(h, "fin-cost", action);
            var ledger = Guid.NewGuid();
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_fin_mfg_v1.ledgers(tenant_id,id,environment_id,mode,legal_entity_key,ledger_key,currency,business_date)
                VALUES ({h.Tenant},{ledger},{ScopeEnvironment.ToString("D")},'REAL','SIM-GR-LEGAL','SIM-BOOK','CNY','1970-01-01');
                INSERT INTO cp6_fin_mfg_v1.members(tenant_id,ledger_id,subject_id) VALUES ({h.Tenant},{ledger},{h.User});
                """);
            await SimulatedFiscalCalendar.PrepareAsync(h.Db, new DateTime(1970, 1, 1));
            var gr = p.Receipt;
            await p.Inbound.PreparePurchaseAsync(gr.Id, p.Permit, gr.ScopeTag, default);
            var posted = await p.Inbound.PostPurchaseAsync(gr.Id, p.Permit, default);
            Assert.Equal("POSTED", posted.Status);
            Assert.Equal(2, posted.StockResult!.Result!.Roots.Select(r => r.RootId).Distinct().Count());
            Assert.Single(gr.Parts.Select(x => x.Item).Distinct());
            var (owner, _, _) = Owners(h, h.Db, p.Catalog, p.Professional);
            return new(p, new(h.Db, owner, ScopeFence(h), p.Gr, p.Inbound,
                new(h.Db, ScopeEnvironment.ToString("D"))), ledger, posted);
        }

        // 仅在隔离 PG 原件库写专业来源，物权和价值判断由正式入口执行。
        private static async Task Supply(Scenario s, int index, int revision, string? unit = Unit, int transferDays = 0,
            bool revoked = false, int recordedDays = -1, bool conflict = false, bool stale = false,
            DateTimeOffset? recordedAt = null, DateTimeOffset? expiresAt = null, MissingCostV1? missing = null,
            string method = "FIFO")
        {
            var part = s.Purchase.Receipt.Parts[index];
            var stock = s.Posted.StockResult!;
            var root = stock.Result!.Roots.Single(r => Guid.Parse(r.LineKey) == part.Id);
            var binding = new ReceiptEvidenceTargetV1(s.H.Tenant, ScopeEnvironment, s.Ledger, s.Gr, part.Id,
                s.Purchase.Receipt.PoRevisionId, part.PoLineId, part.ScheduleId, part.PortionId, stock.OperationId, root.RootId,
                s.Posted.RequestRef!, part.Domain, part.Quantity, part.Unit.Id, root.Quantity);
            Assert.True(InventoryValuationOwnerV1.Matches(binding with
                { Inbound = binding.Inbound with { Id = binding.Inbound.Id.ToUpperInvariant() } }, binding));
            Assert.False(InventoryValuationOwnerV1.Matches(binding with { Domain = binding.Domain with { Owner = "WRONG" } }, binding));
            Assert.False(InventoryValuationOwnerV1.Matches(binding with { Domain = binding.Domain with { Digest = "" } }, binding));
            Assert.False(InventoryValuationOwnerV1.Matches(binding with { Inbound = binding.Inbound with { Version = null! } }, binding));
            Assert.False(InventoryValuationOwnerV1.Matches(binding with { Inbound = null! }, binding));
            var now = DateTimeOffset.UtcNow;
            var at = DateTimeOffset.UnixEpoch;
            var epoch = revision.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var transfer = new TitleTransferV1(at.AddDays(transferDays), "SIM-GR-LEGAL", "SIM-GR-LEGAL", "BUYER", revoked);
            var input = new InventoryEvidenceV1(binding, revision, stale ? revision + 1 : revision, recordedAt ?? now.AddDays(recordedDays),
                at.AddDays(-2), expiresAt ?? now.AddDays(1), "QUALIFIED", [transfer, .. conflict ? new[] { transfer with { LegalOwner = "SELLER" } } : []],
                new("SIM-RECEIPT", epoch, "CNY", 2, "HALF_EVEN", "APPROVED", method, "EXPLICIT_LINE"),
                unit == null ? null : new($"SIM-PRICE/{part.Id:D}", epoch, "APPROVED", unit, part.Unit.Id, "CNY"), missing);
            var bytes = InventoryWireV1.Bytes(input);
            await s.H.Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_fin_inv_v1.inputs(tenant_id,environment_id,ledger_id,receipt_id,part_id,revision,original)
                VALUES({s.H.Tenant},{ScopeEnvironment},{s.Ledger},{s.Gr},{part.Id},{revision},{bytes})
                """);
        }

        private static JsonElement Request(InventoryPreparationV1 prepared) => prepared.Request!.Value;
        private static JsonElement Query(JsonElement request)
        {
            var binding = request.GetProperty("binding");
            return JsonSerializer.SerializeToElement(new { scope = binding.GetProperty("scope"), commandId = binding.GetProperty("commandId") });
        }
        private static Task<JsonElement> Send(Scenario s, InventoryPreparationV1 prepared) =>
            s.Owner.ExecuteAsync(prepared.Operation!, Request(prepared), default);

        [CurrentPermissionPostgresFact]
        public async Task WP1135_Receipt_distinguishes_both_physical_roots_before_valuation()
        {
            var lost = new CommitFault();
            await using var s = await RealReceipts(lost);
            var first = await s.Prepare(0);
            var originalMovement = await s.H.Db.StockTransactions.AsNoTracking().SingleAsync(m => m.Id == first.MovementId);
            var bridge = new StockFinBridge(s.H.Db, null!, Microsoft.Extensions.Logging.Abstractions.NullLogger<StockFinBridge>.Instance);
            var skipped = await bridge.OnStockMovedAsync(originalMovement, "INBOUND", "隔离验收");
            Assert.Contains("来源过账由专业价值账处理", skipped.Message);
            Assert.False(await s.H.Db.JournalEntries.AnyAsync(j => j.SourceDocNo == originalMovement.TxnNo));
            Assert.Equal("OWNERSHIP_UNPROVEN", first.Reason);
            var forged = JsonNode.Parse(Request(first).GetRawText())!;
            forged["portion"]!["sourceFactRef"]!["digest"] = new string('f', 64);
            Assert.Equal("INV_GATE_PORTION_KEY_UNRESOLVED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                s.Owner.ExecuteAsync("INV-C01", JsonSerializer.SerializeToElement(forged), default))).Message);
            forged = JsonNode.Parse(Request(first).GetRawText())!;
            forged["expected"]!["portionBalanceVersion"] = 123;
            Assert.Equal("INV_GATE_EXPECTED_VECTOR_CAS_MISMATCH", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                s.Owner.ExecuteAsync("INV-C01", JsonSerializer.SerializeToElement(forged), default))).Message);
            forged = JsonNode.Parse(Request(first).GetRawText())!;
            forged["binding"]!["principal"] = Guid.NewGuid();
            Assert.Equal("COMMAND_BINDING_CONFLICT", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                s.Owner.ExecuteAsync("INV-C01", JsonSerializer.SerializeToElement(forged), default))).Message);
            Assert.Equal("PENDING", (await Send(s, first)).GetProperty("kind").GetString());
            Assert.Equal("PENDING", (await s.Owner.QueryAsync(Query(Request(first)), default)).GetProperty("status").GetString());
            await Supply(s, 0, 1, transferDays: 1);
            Assert.Equal("OWNERSHIP_UNPROVEN", (await s.Prepare(0)).Reason);
            await Supply(s, 0, 2, conflict: true);
            Assert.Equal("OWNERSHIP_CONFLICT", (await s.Prepare(0)).Reason);
            await Supply(s, 0, 3, recordedDays: 1);
            Assert.Equal("OWNERSHIP_UNPROVEN", (await s.Prepare(0)).Reason);
            await Supply(s, 0, 4, revoked: true);
            Assert.Equal("OWNERSHIP_UNPROVEN", (await s.Prepare(0)).Reason);
            await Supply(s, 0, 5, stale: true);
            Assert.Equal("SOURCE_HEAD_STALE", (await s.Prepare(0)).Reason);
            await Supply(s, 0, 6, unit: null);
            var registration = await s.Prepare(0);
            Assert.Equal("INV-C01", registration.Operation);
            var controller = new InventoryValuationControllerV1(s.Owner);
            var source = Assert.IsType<JsonElement>(Assert.IsType<OkObjectResult>(
                await controller.Register(Request(registration), default)).Value);
            Assert.Equal("TERMINAL", source.GetProperty("kind").GetString());
            var missing = await s.Prepare(0);
            Assert.Equal("PENDING_MISSING_VALUE", missing.Reason);
            Assert.Null(missing.Request);
            await Supply(s, 0, 7, "0.000");
            Assert.Equal("PENDING_MISSING_VALUE", (await s.Prepare(0)).Reason);
            await Supply(s, 0, 8);
            await Supply(s, 1, 1, "5.00");
            var results = new List<Guid>();
            foreach (var index in new[] { 0, 1 })
            {
                var next = await s.Prepare(index);
                if (next.Operation == "INV-C01") await Send(s, next);
                var prepared = await s.Prepare(index);
                Assert.Equal("INV-C02", prepared.Operation);
                var body = Request(prepared);
                var query = Query(body);
                if (index == 0)
                {
                    lost.Armed = true;
                    Assert.Equal("RESULT_UNKNOWN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Send(s, prepared))).Message);
                    Assert.Equal("COMMITTED", (await controller.Query(query, default)).GetProperty("status").GetString());
                }
                var replay = await Send(s, prepared);
                Assert.Equal(index == 0, replay.GetProperty("invocation").GetProperty("replayed").GetBoolean());
                var committed = await controller.Query(query, default);
                Assert.Equal("COMMITTED", committed.GetProperty("status").GetString());
                var original = await controller.Original(query, default);
                Assert.Equal(committed.GetProperty("receipt").GetRawText(), original.GetProperty("receipt").GetRawText());
                var result = original.GetProperty("result");
                Assert.Equal(s.Part(index), result.GetProperty("portionKey").GetGuid());
                var line = result.GetProperty("lines")[0];
                Assert.Equal(index == 0 ? Unit : "5.00", line.GetProperty("unitValue").GetProperty("amount").GetString());
                if (index == 1) Assert.Equal("300.00", line.GetProperty("roundedAmount").GetProperty("amount").GetString());
                results.Add(result.GetProperty("effectId").GetGuid());
                var duplicate = await Send(s, prepared);
                Assert.Equal(result.GetRawText(), duplicate.GetProperty("result").GetRawText());
                if (index == 1 && Environment.GetEnvironmentVariable("CP6_INVENTORY_REPLAY_DIRECTORY") is { } directory)
                {
                    // 本地浏览器只回放本次隔离库真实提交及原键读取的响应。文件不得覆盖或进入应用发布目录。
                    Assert.True(Path.IsPathFullyQualified(directory) && Directory.Exists(directory));
                    await using var file = new FileStream(Path.Combine(directory, "receipt-replay.json"), FileMode.CreateNew);
                    var applied = await controller.Prepare(s.Gr, s.Part(index), s.Ledger, default);
                    await JsonSerializer.SerializeAsync(file, new { books = await controller.Ledgers(default),
                        prepared, committed, original, applied }, InventoryWireV1.WireOptions);
                }
            }
            Assert.Equal(2, results.Distinct().Count());
            Assert.Equal(2, await s.H.Db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM cp6_fin_inv_v1.effects e
                JOIN cp6_fin_inv_v1.lines l USING(tenant_id,ledger_id,effect_id,uow_id)
                JOIN cp6_fin_inv_v1.heads h USING(tenant_id,ledger_id,effect_id,uow_id)
                JOIN cp6_fin_inv_v1.layers v USING(tenant_id,ledger_id,effect_id,uow_id)
                JOIN cp6_fin_inv_v1.outbox o USING(tenant_id,ledger_id,effect_id,uow_id)
                WHERE e.tenant_id={s.H.Tenant} AND e.ledger_id={s.Ledger} AND l.unit_scale IN (18,2)
                """).SingleAsync());
        }
    }
}
