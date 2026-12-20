using System.Data.Common;
using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Fin.InventoryValuation;
using CP6.Core.Services.Wms;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Fin;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using static CP6.Core.Services.Fin.InventoryValuation.InventoryWireV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    public sealed partial class PurchaseReceiptAdmissionPostgreSqlTests
    {
        private static FinanceApprovalV1 Approved(string name) => new("SIM-" + name, "1", "APPROVED", DateTimeOffset.UnixEpoch);

        private static async Task<MeasureInputV1> MeasuredReceipts(Scenario s, string method = "FIFO", string quantity = "79",
            int count = 2)
        {
            await EngineeringAction(s.H, "fin-cost", "inventory-measure");
            var receipts = new List<InventoryPreparationV1>();
            for (var i = 0; i < count; i++)
            {
                await Supply(s, i, 1, i == 0 ? "2" : "5", method: method == "MOVING_AVERAGE" ? method : "FIFO");
                await Send(s, await s.Prepare(i));
                var prepared = await s.Prepare(i);
                receipts.Add(prepared);
                await Send(s, prepared);
            }
            var keys = await s.H.Db.Database.SqlQuery<string>($"""
                SELECT DISTINCT pool_key AS "Value" FROM cp6_fin_inv_v1.effects WHERE tenant_id={s.H.Tenant} AND ledger_id={s.Ledger}
                """).ToArrayAsync();
            var scope = Request(receipts[0]).GetProperty("binding").GetProperty("scope").Deserialize<InventoryScopeV1>(WireOptions)!;
            var at = DateTimeOffset.UnixEpoch;
            return new(s.H.Tenant, ScopeEnvironment, s.Ledger, Guid.NewGuid(), 1, scope, Assert.Single(keys),
                receipts[0].Item, receipts[0].Uom, "CNY", quantity, at.AddHours(2), at.AddHours(3), at, DateTimeOffset.UtcNow.AddDays(1),
                "QUALIFIED", Approved("MEASURE"), method, "BLOCK", "HALF_EVEN", 2, null, null, null, []);
        }

        // 模拟外部专业服务只追加批准依据。来源、实际层序和余额均从正式 Owner 的记录重新取得。
        private static Task SupplyMeasure(Scenario s, MeasureInputV1 i) => s.H.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_inv_v1.measure_inputs(tenant_id,environment_id,ledger_id,work_id,revision,original)
            VALUES({i.Tenant},{i.Environment},{i.Ledger},{i.WorkId},{i.Revision},{Bytes(i)})
            """);
        private static async Task<JsonElement> MeasurePrepare(Scenario s, MeasureInputV1 i)
        {
            await SupplyMeasure(s, i);
            return (await s.Owner.PrepareMeasurementAsync(s.Ledger, i.WorkId, default)).GetProperty("prepared");
        }

        private sealed class MeasureFault : DbCommandInterceptor
        {
            internal bool Rollback;
            internal bool Revoke;
            internal bool RevokePending;
            internal int Retry;
            internal int Attempts;
            public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
                CommandEventData data, InterceptionResult<int> result, CancellationToken ct = default)
            {
                if (!command.CommandText.Contains("INSERT INTO cp6_fin_inv_v1.measure_outbox", StringComparison.Ordinal) &&
                    !(RevokePending && command.CommandText.Contains("INSERT INTO cp6_main_owner_v1.operations", StringComparison.Ordinal)))
                    return result;
                Attempts++;
                if (Rollback) throw new OrderPriceCorrectionException("TECHNICAL_RETRY", 503);
                if (Retry > 0)
                {
                    Retry--;
                    throw new PostgresException("隔离库计量序列化冲突", "ERROR", "ERROR", "40001");
                }
                if (Revoke || RevokePending)
                {
                    await using var change = command.Connection!.CreateCommand();
                    change.Transaction = command.Transaction;
                    change.CommandText = """UPDATE public."Sys_Menus" SET "Enable"=false WHERE "MenuKey"='fin-cost'""";
                    await change.ExecuteNonQueryAsync(ct);
                }
                return result;
            }
        }

        [CurrentPermissionPostgresFact]
        public async Task WP1136_Fifo_two_layer_rollback_final_gate_unknown_and_original()
        {
            var lost = new CommitFault();
            var probe = new MeasureFault();
            await using var s = await InventoryReceipts(true, lost, probe);
            var i = await MeasuredReceipts(s);
            var api = new InventoryValuationControllerV1(s.Owner);
            var prepared = await MeasurePrepare(s, i);
            var request = prepared.GetProperty("request");
            var originalQuery = Query(request);
            var forged = JsonNode.Parse(request.GetRawText())!;
            forged["proof"]!["owner"] = "WRONG";
            Assert.Equal("COMMAND_BINDING_CONFLICT", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                api.Measure(Element(forged), default))).Message);
            probe.Rollback = true;
            Assert.Equal("TECHNICAL_RETRY", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                api.Measure(request, default))).Message);
            probe.Rollback = false;
            var absent = await Denied(() => api.MeasurementOriginal(originalQuery, default));
            probe.Revoke = true;
            Assert.Equal(absent, await Denied(() => api.Measure(request, default)));
            probe.Revoke = false;
            await Counts(0, 0, 2);
            probe.Retry = 1;
            var attempts = probe.Attempts;
            lost.Armed = true;
            Assert.Equal("RESULT_UNKNOWN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                api.Measure(request, default))).Message);
            Assert.Equal(attempts + 2, probe.Attempts);
            await using var other = server.Context(new TenantContext { CurrentTenantId = s.H.Tenant });
            var cold = s.Other(other);
            var original = await cold.OriginalMeasurementAsync(originalQuery, default);
            var replay = await api.Measure(request, default);
            Assert.True(JsonElement.DeepEquals(original, replay));
            Assert.Equal(s.Ledger, original.GetProperty("result").GetProperty("ledgerId").GetGuid());
            var plan = original.GetProperty("result").GetProperty("plan");
            Assert.Equal("338.00", plan.GetProperty("total").GetString());
            var uses = plan.GetProperty("uses").EnumerateArray().ToArray();
            Assert.Equal(new[] { s.Part(0), s.Part(1) }.OrderBy(x => x.ToString("D"), StringComparer.Ordinal),
                uses.Select(u => u.GetProperty("partId").GetGuid()));
            foreach (var use in uses)
            {
                var first = use.GetProperty("partId").GetGuid() == s.Part(0);
                Assert.Equal(first ? "19" : "60", use.GetProperty("beforeQty").GetString());
                Assert.Equal(first ? "19" : "60", use.GetProperty("takeQty").GetString());
                Assert.Equal("0", use.GetProperty("afterQty").GetString());
                Assert.Equal(first ? "38.00" : "300.00", use.GetProperty("cost").GetProperty("final").GetString());
            }
            await Counts(1, 2, 3);
            await SupplyMeasure(s, i with { Revision = 2, Qualification = "WITHDRAWN" });
            var reopened = await api.PrepareMeasurement(i.WorkId, s.Ledger, default);
            Assert.Equal("CORRECTION_PENDING", reopened.GetProperty("current").GetProperty("status").GetString());
            Assert.True(JsonElement.DeepEquals(original.GetProperty("result"), reopened.GetProperty("result")));
            if (Environment.GetEnvironmentVariable("CP6_INVENTORY_MEASURE_REPLAY") is { } directory)
            {
                await using var file = new FileStream(Path.Combine(directory, "measurement.json"), FileMode.CreateNew);
                await JsonSerializer.SerializeAsync(file, new { books = await api.Ledgers(default), prepared, original, reopened }, WireOptions);
            }
            var absentQuery = Element(new { commandId = Guid.NewGuid(), i.Scope });
            var otherScope = Element(new { commandId = request.GetProperty("binding").GetProperty("commandId"),
                scope = i.Scope with { SiteKey = "OTHER" } });
            Assert.Equal(absent, await Denied(() => api.MeasurementOriginal(otherScope, default)));
            var changed = JsonNode.Parse(request.GetRawText())!;
            changed["binding"]!["scope"]!["companyKey"] = "OTHER";
            Assert.Equal(absent, await Denied(() => api.Measure(Element(changed), default)));
            Assert.Equal(absent, await Denied(() => api.PrepareMeasurement(i.WorkId, Guid.NewGuid(), default)));
            Assert.Equal(absent, await Denied(() => api.MeasurementOriginal(absentQuery, default)));
            s.Purchase.Professional.Disclose = false;
            Assert.Equal(absent, await Denied(() => api.MeasurementOriginal(originalQuery, default)));
            s.Purchase.Professional.Disclose = true;
            await s.H.Db.Sys_RoleActions.Where(x => x.TenantId == s.H.Tenant && x.ActionCode == "inventory-read")
                .ExecuteUpdateAsync(q => q.SetProperty(x => x.ActionCode, "retired"));
            Assert.Equal(absent, await Denied(() => api.MeasurementOriginal(originalQuery, default)));
            Assert.Equal(absent, await Denied(() => api.MeasurementOriginal(absentQuery, default)));

            async Task Counts(int effects, int rows, int version)
            {
                Assert.True(await s.H.Db.Database.SqlQuery<bool>($"""
                    SELECT (SELECT count(*) FROM cp6_fin_inv_v1.measure_results WHERE tenant_id={i.Tenant})={effects}
                      AND (SELECT count(*) FROM cp6_fin_inv_v1.measure_outbox WHERE tenant_id={i.Tenant})={effects}
                      AND (SELECT count(*) FROM cp6_fin_inv_v1.measure_uses WHERE tenant_id={i.Tenant})={rows}
                      AND (SELECT revision FROM cp6_fin_inv_v1.pool_heads WHERE tenant_id={i.Tenant})={version} AS "Value"
                    """).SingleAsync());
            }
        }

        [CurrentPermissionPostgresFact]
        public async Task WP1136_Pending_original_protects_work_until_late_eligible_receipt()
        {
            var lost = new CommitFault();
            var fault = new MeasureFault();
            await using var s = await InventoryReceipts(true, lost, fault);
            var i = (await MeasuredReceipts(s, count: 1)) with { NegativeRule = "PENDING_MISSING_LAYERS" };
            var api = new InventoryValuationControllerV1(s.Owner);
            var blocked = await MeasurePrepare(s, i with { WorkId = Guid.NewGuid(), NegativeRule = "BLOCK" });
            Assert.Equal("BLOCKED", blocked.GetProperty("plan").GetProperty("state").GetString());
            Assert.Equal(JsonValueKind.Null, blocked.GetProperty("request").ValueKind);
            Assert.False(blocked.TryGetProperty("registration", out var denied) && denied.ValueKind != JsonValueKind.Null);
            var preview = await MeasurePrepare(s, i);
            Assert.Equal("PENDING", preview.GetProperty("plan").GetProperty("state").GetString());
            Assert.Equal(JsonValueKind.Null, preview.GetProperty("request").ValueKind);
            var registration = preview.GetProperty("registration");
            var query = Query(registration);
            var absent = await Denied(() => api.MeasurementOriginal(query, default));
            var duplicate = (await api.PrepareMeasurement(i.WorkId, i.Ledger, default)).GetProperty("prepared").GetProperty("registration");
            await Counts(0, 0, 1);
            var forged = JsonNode.Parse(registration.GetRawText())!;
            forged["proof"]!["version"] = "2";
            Assert.Equal("COMMAND_BINDING_CONFLICT", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                api.Measure(Element(forged), default))).Message);
            fault.RevokePending = true;
            Assert.Equal(absent, await Denied(() => api.Measure(registration, default)));
            fault.RevokePending = false;
            await Counts(0, 0, 1);
            lost.Armed = true;
            Assert.Equal("RESULT_UNKNOWN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                api.Measure(registration, default))).Message);
            await using var other = server.Context(new TenantContext { CurrentTenantId = s.H.Tenant });
            var cold = s.Other(other);
            var waiting = await cold.OriginalMeasurementAsync(query, default);
            Assert.Equal("PENDING", waiting.GetProperty("kind").GetString());
            Assert.True(JsonElement.DeepEquals(preview, waiting.GetProperty("prepared")));
            Assert.False(waiting.TryGetProperty("result", out _));
            var checkpoint = waiting.GetProperty("checkpoint");
            Assert.Equal("PENDING", checkpoint.GetProperty("state").GetString());
            Assert.Equal(query.GetProperty("commandId").GetGuid(), checkpoint.GetProperty("commandId").GetGuid());
            Assert.Equal(1, checkpoint.GetProperty("sourceRevision").GetInt64());
            var origin = Assert.Single(preview.GetProperty("origins").EnumerateArray());
            Assert.Equal(1, origin.GetProperty("layerVersion").GetInt64());
            Assert.Equal(s.Part(0), origin.GetProperty("partId").GetGuid());
            Assert.Empty(origin.GetProperty("used").EnumerateArray());
            Assert.True(JsonElement.DeepEquals(waiting, await api.Measure(registration, default)));
            Assert.True(JsonElement.DeepEquals(waiting, await api.PrepareMeasurement(i.WorkId, i.Ledger, default)));
            Assert.Equal("BUSINESS_EFFECT_CONFLICT", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                api.Measure(duplicate, default))).Message);
            s.Purchase.Professional.Disclose = false;
            Assert.Equal(absent, await Denied(() => api.MeasurementOriginal(query, default)));
            s.Purchase.Professional.Disclose = true;
            await Counts(1, 0, 1);

            // 第二个物理原件的发生时间仍在发出之前，只有批准依据和 C02 价值层迟到。
            await Supply(s, 1, 1, "5", recordedAt: DateTimeOffset.UtcNow);
            await Send(s, await s.Prepare(1));
            await Send(s, await s.Prepare(1));
            var ready = (await api.PrepareMeasurement(i.WorkId, i.Ledger, default)).GetProperty("prepared");
            var continuation = ready.GetProperty("request");
            Assert.Equal(query.GetProperty("commandId").GetGuid(),
                continuation.GetProperty("expected").GetProperty("pendingCommandId").GetGuid());
            await Counts(1, 0, 2);
            var done = await api.Measure(continuation, default);
            Assert.Equal("338.00", done.GetProperty("result").GetProperty("plan").GetProperty("total").GetString());
            var history = await cold.OriginalMeasurementAsync(query, default);
            Assert.True(JsonElement.DeepEquals(checkpoint, history.GetProperty("checkpoint")));
            Assert.Equal("APPLIED", history.GetProperty("current").GetProperty("status").GetString());
            Assert.Equal(Query(continuation).GetProperty("commandId").GetGuid(),
                history.GetProperty("current").GetProperty("completedCommandId").GetGuid());
            Assert.True(JsonElement.DeepEquals(history, await api.Measure(registration, default)));
            Assert.Equal("TERMINAL", (await api.PrepareMeasurement(i.WorkId, i.Ledger, default)).GetProperty("kind").GetString());
            await Counts(1, 1, 3);

            async Task Counts(int waits, int effects, int version)
            {
                Assert.True(await s.H.Db.Database.SqlQuery<bool>($"""
                    SELECT (SELECT count(*) FROM cp6_main_owner_v1.operations WHERE tenant_id={i.Tenant}
                      AND owner='FIN-INV' AND contract='FIN-INV-MEASUREMENT-PENDING/1')={waits}
                      AND (SELECT count(*) FROM cp6_fin_inv_v1.measure_results WHERE tenant_id={i.Tenant})={effects}
                      AND (SELECT count(*) FROM cp6_fin_inv_v1.measure_outbox WHERE tenant_id={i.Tenant})={effects}
                      AND (SELECT count(*) FROM cp6_fin_inv_v1.measure_uses WHERE tenant_id={i.Tenant})={effects * 2}
                      AND (SELECT revision FROM cp6_fin_inv_v1.pool_heads WHERE tenant_id={i.Tenant})={version} AS "Value"
                    """).SingleAsync());
            }
        }

        [CurrentPermissionPostgresFact]
        public async Task WP1136_Average_committed_cut_concurrent_pool_and_last_share()
        {
            await using var s = await InventoryReceipts(true);
            var i = await MeasuredReceipts(s, "MOVING_AVERAGE", "20");
            await using var other = server.Context(new TenantContext { CurrentTenantId = s.H.Tenant });
            var cold = s.Other(other);
            var cut = await other.Database.SqlQueryRaw<string>("""SELECT pg_current_snapshot()::text AS "Value" """).SingleAsync();
            await using (var tx = await s.H.Db.Database.BeginTransactionAsync())
            {
                await tx.CreateSavepointAsync("cost");
                await SupplyMeasure(s, i);
                Assert.Null(await s.Owner.MeasureInput(i.Ledger, i.WorkId, cut, default));
                await tx.RollbackToSavepointAsync("cost");
                Assert.Null(await s.Owner.MeasureInput(i.Ledger, i.WorkId, cut, default));
                await SupplyMeasure(s, i);
                await tx.ReleaseSavepointAsync("cost");
                Assert.Null(await s.Owner.MeasureInput(i.Ledger, i.WorkId, cut, default));
                Assert.Null(await cold.MeasureInput(i.Ledger, i.WorkId, cut, default));
                await tx.CommitAsync();
            }
            Assert.False((await cold.MeasureInput(i.Ledger, i.WorkId, cut, default))!.WithinCut);
            var rolled = i with { WorkId = Guid.NewGuid() };
            await using (var outer = await s.H.Db.Database.BeginTransactionAsync())
            {
                await outer.CreateSavepointAsync("outer_cost");
                await SupplyMeasure(s, rolled);
                await outer.ReleaseSavepointAsync("outer_cost");
                Assert.Null(await cold.MeasureInput(rolled.Ledger, rolled.WorkId, cut, default));
                await outer.RollbackAsync();
            }
            Assert.Null(await cold.MeasureInput(rolled.Ledger, rolled.WorkId, cut, default));
            var a = (await s.Owner.PrepareMeasurementAsync(s.Ledger, i.WorkId, default)).GetProperty("prepared").GetProperty("request");
            var b = (await MeasurePrepare(s, i with { WorkId = Guid.NewGuid() })).GetProperty("request");
            async Task<JsonElement?> Attempt(InventoryValuationOwnerV1 service, JsonElement request)
            {
                try { return await service.MeasureAsync(request, default); }
                catch (OrderPriceCorrectionException e) when (e.Status == 409) { return null; }
            }
            var both = await Task.WhenAll(Attempt(s.Owner, a), Attempt(cold, b));
            var plan = Assert.Single(both, x => x.HasValue)!.Value.GetProperty("result").GetProperty("plan");
            Assert.Equal("85.57", plan.GetProperty("total").GetString());
            Assert.Equal("59", plan.GetProperty("poolAfter").GetProperty("afterQty").GetString());
            Assert.Equal("338", plan.GetProperty("poolAfter").GetProperty("exactAverageNumerator").GetString());
            Assert.Equal("79", plan.GetProperty("poolAfter").GetProperty("exactAverageDenominator").GetString());
            var last = await MeasurePrepare(s, i with { WorkId = Guid.NewGuid(), Quantity = "59" });
            var end = (await s.Owner.MeasureAsync(last.GetProperty("request"), default)).GetProperty("result").GetProperty("plan");
            Assert.Equal("252.43", end.GetProperty("total").GetString());
            var pool = end.GetProperty("poolAfter");
            Assert.Equal("EMPTY", pool.GetProperty("state").GetString());
            Assert.Equal("0", pool.GetProperty("afterQty").GetString());
            Assert.Equal("0", pool.GetProperty("afterUnroundedValue").GetString());
            Assert.Equal(JsonValueKind.Null, pool.GetProperty("displayAverage18").ValueKind);
            Assert.Equal(JsonValueKind.Null, pool.GetProperty("discardedRemainderNumerator").ValueKind);
        }
    }
}
