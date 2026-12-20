using System.Data;
using System.Data.Common;
using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Fin.InventoryValuation;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Wms;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    public sealed partial class PurchaseReceiptAdmissionPostgreSqlTests
    {
        private static async Task<byte[]> Denied(Func<Task> action)
        {
            var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(action);
            Assert.Equal(404, error.Status);
            return JsonSerializer.SerializeToUtf8Bytes(new { code = error.Status, message = error.Message });
        }

        [CurrentPermissionPostgresFact]
        public async Task WP1135_Original_after_void_uses_current_disclosure_and_exact_binding()
        {
            await using var s = await RealReceipts();
            await Supply(s, 0, 1, "15.995");
            var first = await s.Prepare(0);
            var source = await Send(s, first);
            var second = await s.Prepare(0);
            var value = await Send(s, second);
            var query = Query(Request(second));
            var missing = JsonNode.Parse(query.GetRawText())!;
            missing["commandId"] = Guid.NewGuid();
            var hidden = await Denied(() => s.Owner.QueryAsync(JsonSerializer.SerializeToElement(missing), default));
            var altered = JsonNode.Parse(Request(second).GetRawText())!;
            altered["sourceFactRef"]!["owner"] = "WRONG";
            Task<JsonElement> Conflicting() => s.Owner.ExecuteAsync("INV-C02", JsonSerializer.SerializeToElement(altered), default);
            Assert.Equal(409, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(Conflicting)).Status);
            var posted = await s.Purchase.Gr.ReadReceiptAsync(s.Gr, default);
            var correction = GrTestRef("SIMULATED_STOCK_VOID_OWNER", Guid.NewGuid().ToString("D"));
            s.Purchase.Professional.Correction = new(s.H.Tenant, ScopeEnvironment, "REAL", null!, s.Gr, 1, posted.StockOperation!.Value,
                correction, posted.Scope.Select(x => x.PartId == s.Part(0)
                    ? new GoodsReceiptLineScopeV1(x.PartId, [new("0", "10")], [new("10", x.Effective[0].To)]) : x).ToArray());
            await s.Purchase.Gr.ApplyVoidAsync(Guid.NewGuid(), s.Gr, posted.ScopeTag, new(correction), default);
            var replay = await Send(s, second);
            Assert.Equal(value.GetProperty("result").GetRawText(), replay.GetProperty("result").GetRawText());
            Assert.Equal(source.GetProperty("receipt").GetRawText(),
                (await s.Owner.QueryAsync(Query(Request(first)), default)).GetProperty("receipt").GetRawText());
            Assert.Equal(hidden, await Denied(() => s.Prepare(0)));
            s.Purchase.Professional.Disclose = false;
            Assert.Equal(hidden, await Denied(() => s.Owner.OriginalAsync(query, default)));
            Assert.Equal(hidden, await Denied(() => s.Owner.QueryAsync(query, default)));
            Assert.Equal(hidden, await Denied(Conflicting));
            s.Purchase.Professional.Disclose = true;
            var alien = JsonNode.Parse(query.GetRawText())!;
            alien["scope"]!["tenantKey"] = Guid.NewGuid();
            Assert.Equal(hidden, await Denied(() => s.Owner.QueryAsync(JsonSerializer.SerializeToElement(alien), default)));
            await s.H.Db.Sys_RoleActions.Where(a => a.ActionCode == "inventory-read" && a.TenantId == s.H.Tenant)
                .ExecuteUpdateAsync(x => x.SetProperty(a => a.ActionCode, "inventory-read-retired"));
            Assert.Equal(hidden, await Denied(() => Send(s, second)));
        }

        private sealed class InventoryFault : DbCommandInterceptor
        {
            internal int Retries;
            internal bool Revoke;
            internal bool Abort;
            internal int Attempts;

            public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
                CommandEventData data, InterceptionResult<int> result, CancellationToken ct = default)
            {
                if (!command.CommandText.Contains("INSERT INTO cp6_fin_inv_v1.terminal_slots", StringComparison.Ordinal)) return result;
                Attempts++;
                if (Retries > 0)
                {
                    Retries--;
                    throw new PostgresException("隔离验证序列化回滚", "ERROR", "ERROR", "40001");
                }
                if (Abort) throw new OrderPriceCorrectionException("TECHNICAL_RETRY", 503);
                if (Revoke)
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
        public async Task WP1135_Second_line_rolls_back_then_serialization_and_two_commands_converge()
        {
            var probe = new InventoryFault();
            await using var s = await RealReceipts(probe);
            await Supply(s, 0, 1, "1.005");
            await Supply(s, 1, 1, "5.00");
            await Send(s, await s.Prepare(0));
            await Send(s, await s.Prepare(1));
            var first = await Send(s, await s.Prepare(0));
            var firstLine = first.GetProperty("result").GetProperty("lines")[0];
            Assert.Equal("19.10", firstLine.GetProperty("roundedAmount").GetProperty("amount").GetString());
            var second = await s.Prepare(1);
            var parallel = await s.Prepare(1);
            probe.Abort = true;
            Assert.Equal("TECHNICAL_RETRY", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Send(s, second))).Message);
            probe.Abort = false;
            Assert.Equal(1, await Count());
            await Denied(() => s.Owner.QueryAsync(Query(Request(second)), default));
            probe.Revoke = true;
            await Denied(() => Send(s, second));
            probe.Revoke = false;
            Assert.Equal(1, await Count());
            probe.Retries = 1;
            var before = probe.Attempts;
            var result = await Send(s, second);
            var secondLine = result.GetProperty("result").GetProperty("lines")[0];
            Assert.Equal("300.00", secondLine.GetProperty("roundedAmount").GetProperty("amount").GetString());
            Assert.Equal(before + 2, probe.Attempts);
            await using var other = server.Context(new TenantContext { CurrentTenantId = s.H.Tenant });
            var repeated = await s.Other(other).ExecuteAsync("INV-C02", Request(parallel), default);
            Assert.Equal(result.GetProperty("result").GetRawText(), repeated.GetProperty("result").GetRawText());
            Assert.Equal(2, await Count());
            Task<int> Count() => s.H.Db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM cp6_fin_inv_v1.effects WHERE tenant_id={s.H.Tenant}
                """).SingleAsync();
        }

        [CurrentPermissionPostgresFact]
        public async Task WP1135_Cut_rejects_late_approval_and_rechecks_current_before_effect()
        {
            await using var s = await RealReceipts();
            var prepared = await s.Prepare(0);
            await using var other = server.Context(new TenantContext { CurrentTenantId = s.H.Tenant });
            var before = await other.Database.SqlQueryRaw<string>("""SELECT pg_current_snapshot()::text AS "Value" """).SingleAsync();
            await using (var tx = await s.H.Db.Database.BeginTransactionAsync())
            {
                await tx.CreateSavepointAsync("approval");
                await Supply(s, 0, 1);
                Assert.False(await Visible());
                await tx.RollbackToSavepointAsync("approval");
                Assert.False(await Visible());
                await Supply(s, 0, 1);
                await tx.ReleaseSavepointAsync("approval");
                Assert.False(await Visible());
                await tx.RollbackAsync();
            }
            await Supply(s, 0, 1);
            Assert.False(await other.Database.SqlQuery<bool>($"""
                SELECT pg_visible_in_snapshot(writer_xid,{before}::pg_snapshot) AS "Value"
                FROM cp6_fin_inv_v1.inputs WHERE tenant_id={s.H.Tenant} AND part_id={s.Part(0)}
                """).SingleAsync());
            Assert.Equal(409, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Send(s, prepared))).Status);
            await Send(s, await s.Prepare(0));
            var a = await s.Prepare(0);
            var b = await s.Prepare(0);
            var both = await Task.WhenAll(Send(s, a), s.Other(other).ExecuteAsync("INV-C02", Request(b), default));
            Assert.Equal(both[0].GetProperty("result").GetRawText(), both[1].GetProperty("result").GetRawText());
            await Supply(s, 0, 2, revoked: true);
            Assert.Equal("CORRECTION_PENDING", (await s.Prepare(0)).State);
            Assert.Equal("COMMITTED", (await s.Owner.QueryAsync(Query(Request(a)), default)).GetProperty("status").GetString());
            await Supply(s, 1, 1);
            await Send(s, await s.Prepare(1));
            var stale = await s.Prepare(1);
            await Supply(s, 1, 2, revoked: true);
            Assert.Equal(409, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Send(s, stale))).Status);
            async Task<bool> Visible() => await s.Owner.CommittedInput(ScopeEnvironment, s.Ledger, s.Gr, s.Part(0),
                await s.H.Db.Database.SqlQueryRaw<string>("""SELECT pg_current_snapshot()::text AS "Value" """).SingleAsync(), default) != null;
        }

        [CurrentPermissionPostgresFact]
        public async Task WP1135_Failed_C01_uses_authorized_scope_and_rejects_all_eighteen_cold_mutations()
        {
            await using var s = await RealReceipts();
            var prepared = await s.Prepare(0);
            var body = JsonNode.Parse(Request(prepared).GetRawText())!;
            body["binding"]!["scope"]!["tenantKey"] = Guid.NewGuid();
            var request = JsonSerializer.SerializeToElement(body);
            var failed = await s.Owner.ExecuteAsync("INV-C01", request, default);
            Assert.Equal("FAILED_NO_EFFECT", failed.GetProperty("kind").GetString());
            var query = Query(Request(prepared));
            var key = query.GetProperty("commandId").GetGuid();
            await using var other = server.Context(new TenantContext { CurrentTenantId = s.H.Tenant });
            var cold = s.Other(other);
            await Denied(() => cold.QueryAsync(Query(request), default));
            var history = await cold.QueryAsync(query, default);
            Assert.Equal("SCOPE_CONFLICT", history.GetProperty("problem").GetProperty("code").GetString());
            var rows = await InventoryFailureV1.Rows(other, key, default);
            Assert.Equal(6, rows.Count);
            foreach (var (table, field) in new[]
            {
                ("CommandTerminalSlot","State"), ("TerminalCommandReceipt","State"), ("BOTH","State"),
                ("CommandFailure","FailureState"), ("CommandTerminalSlot","UowId"), ("TerminalCommandReceipt","UowId"),
                ("CommandFailure","FailureUowId"), ("TerminalCommandReceipt","TerminalAt"), ("CommandTerminalSlot","TerminalAt"),
                ("TerminalCommandReceipt","ReceiptKind"), ("TerminalCommandReceipt","ReceiptId"), ("CommandFailure","TerminalAt"),
                ("CommandFailure","RequestScopeDigest"), ("CommandFailure","QueryIdentityDigest"), ("CommandFailure","ObjectId"),
                ("CommandFailure","FailureId"), ("TerminalCommandReceipt","ResultObjectId"), ("ObjectIdentity","InternalId")
            })
            {
                var changed = new Dictionary<string, JsonElement>(rows);
                foreach (var name in table == "BOTH" ? new[] { "CommandTerminalSlot", "TerminalCommandReceipt" } : [table])
                {
                    var row = JsonNode.Parse(rows[name].GetRawText())!;
                    Assert.NotNull(row[field]);
                    row[field] = field == "State" ? "COMMITTED" : "MUTATED";
                    changed[name] = JsonSerializer.SerializeToElement(row);
                }
                var error = Assert.Throws<OrderPriceCorrectionException>(() =>
                    InventoryFailureV1.Rebuild(changed, query.GetProperty("scope"), key));
                Assert.Equal("CORRUPT_STORED_FAILURE", error.Message);
            }
            Assert.Equal(0, await other.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM cp6_fin_inv_v1.sources WHERE tenant_id={s.H.Tenant}
                """).SingleAsync());
        }

        [CurrentPermissionPostgresFact]
        public async Task WP1135_Receipt_and_finance_share_purchase_locks_in_both_orders_and_restore_savepoint()
        {
            var counts = new AdmissionLockCounts();
            await using var s = await RealReceipts(counts);
            var (owner, _, _) = Owners(s.H, s.H.Db, s.Purchase.Catalog, s.Purchase.Professional);
            var fence = ScopeFence(s.H);
            await using var tx = await s.H.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            var lease = await fence.AcquireAsync();
            var reader = await Reader(owner, s.H.Db);
            counts.Active = true;
            await tx.CreateSavepointAsync("finance_first");
            await Finance();
            await PurchaseRead();
            Assert.Equal((1, 2, 1, 1), counts.PurchaseLocks);
            await tx.RollbackToSavepointAsync("finance_first");
            await PurchaseRead();
            await Finance();
            Assert.Equal((2, 4, 2, 2), counts.PurchaseLocks);
            await tx.RollbackAsync();

            async Task Finance()
            {
                var held = await s.Purchase.Gr.HoldReceiptForAdmissionAsync(reader, fence, lease, s.Gr, default);
                var posted = await s.Purchase.Inbound.HoldPostedPurchaseForAdmissionAsync(reader, s.Purchase.Gr, held, default);
                var line = await s.Purchase.Gr.InventoryLine(held, reader, s.Part(0), posted, default);
                Assert.Equal(s.Purchase.Receipt.Parts[0].PortionId, line.Commercial.Share.EffectId);
            }

            async Task PurchaseRead()
            {
                var held = await s.Purchase.Gr.HoldReceiptForAdmissionAsync(reader, fence, lease, s.Gr, default);
                _ = await s.Purchase.Inbound.HoldPostedPurchaseForAdmissionAsync(reader, s.Purchase.Gr, held, default);
                _ = await s.Purchase.Gr.ReadPostedLeafForAdmissionAsync(held, reader, s.Part(1), default);
            }
        }
    }
}
