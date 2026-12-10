using System.Data;
using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Wms;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Wms;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    public sealed partial class PurchaseReceiptAdmissionPostgreSqlTests
    {
        [CurrentPermissionPostgresFact]
        public async Task Wp0903_Gr_discovery_hides_unposted_revoked_and_missing_sites()
        {
            var sql = new IqcDiscoverySql();
            await using var purchase = await CreatePurchase(false, sql);
            var request = new GoodsReceiptDiscoveryQueryV1("SIM-GR-SITE", null, null, 20, null);
            var unposted = await purchase.Gr.DiscoverPostedLeavesAsync(request, default);
            Assert.Empty(unposted.Items);
            Assert.Null(unposted.NextCursor);
            Assert.Equal("READY", (await purchase.Inbound.PreparePurchaseAsync(purchase.Receipt.Id,
                purchase.Permit, purchase.Receipt.ScopeTag, default)).Status);
            Assert.Equal("POSTED", (await purchase.Inbound.PostPurchaseAsync(purchase.Receipt.Id, purchase.Permit, default)).Status);
            var visible = await purchase.Gr.DiscoverPostedLeavesAsync(request, default);
            var candidate = Assert.Single(visible.Items);
            var leaf = Assert.Single(purchase.Receipt.Parts);
            Assert.Equal(purchase.Receipt.Id, candidate.ReceiptId);
            Assert.Equal(leaf.Id, candidate.Part.Id);
            Assert.Equal(leaf.Source, candidate.Part.Source);
            Assert.Equal(40m, InboundReceiptContractV1.Quantity(candidate.Amount.OriginalPhysicalQuantity!));
            Assert.Null(visible.NextCursor);
            sql.Active = true;
            var absentItem = await purchase.Gr.DiscoverPostedLeavesAsync(request with { Item = "SIM-ABSENT-ITEM" }, default);
            var candidateSql = Assert.Single(sql.Commands.Where(IsCandidateSql));
            Assert.Contains("FROM cp6_po_v1.orders WHERE tenant_id=", candidateSql, StringComparison.Ordinal);
            Assert.Contains("\"SiteKey\"", candidateSql, StringComparison.Ordinal);
            var absentPlan = sql.Snapshot();
            var visibleItem = await purchase.Gr.DiscoverPostedLeavesAsync(request with { Item = candidate.Part.Item }, default);
            Assert.Empty(absentItem.Items);
            Assert.Single(visibleItem.Items);
            Assert.Equal(absentPlan, sql.Snapshot());
            sql.Active = false;

            var h = purchase.H;
            await EngineeringAction(h, "wms-qc-inspection", "query");
            var authority = IqcAuthority(h);
            await using (var read = await h.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
            {
                var actor = new OperationsAccessV1(h.Db, authority,
                    await authority.AuthorityAsync(OperationsOwnerV1.InboundQc, "query", default));
                sql.Active = true;
                var unknownReceipt = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                    purchase.Gr.ReadPostedCandidateWithinOwnerAsync(actor, request.Site, Guid.NewGuid(), leaf.Id, default));
                var unknownReceiptSql = sql.Snapshot();
                var unknownPart = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                    purchase.Gr.ReadPostedCandidateWithinOwnerAsync(actor, request.Site, purchase.Receipt.Id, Guid.NewGuid(), default));
                Assert.Equal(404, unknownReceipt.Status);
                Assert.Equal((unknownReceipt.Status, unknownReceipt.Message), (unknownPart.Status, unknownPart.Message));
                Assert.Equal(unknownReceiptSql, sql.Snapshot());
                sql.Active = false;
                await read.RollbackAsync();
            }

            sql.Active = true;
            var missing = await purchase.Gr.DiscoverPostedLeavesAsync(request with { Site = "SIM-ABSENT-SITE" }, default);
            Assert.DoesNotContain(sql.Commands, IsCandidateSql);
            _ = sql.Snapshot();
            sql.Active = false;
            await purchase.H.Db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE cp6_po_v1.site_access SET valid_until=clock_timestamp()
                WHERE tenant_id={purchase.H.Tenant} AND subject={purchase.H.User} AND site={request.Site}
                """);
            sql.Active = true;
            var revoked = await purchase.Gr.DiscoverPostedLeavesAsync(request, default);
            Assert.DoesNotContain(sql.Commands, IsCandidateSql);
            Assert.Equal(JsonSerializer.SerializeToUtf8Bytes(missing), JsonSerializer.SerializeToUtf8Bytes(revoked));
            Assert.Equal(JsonSerializer.SerializeToUtf8Bytes(unposted), JsonSerializer.SerializeToUtf8Bytes(revoked));

            static bool IsCandidateSql(string statement) =>
                statement.Contains("FROM cp6_pur_gr_v1.receipts r JOIN", StringComparison.Ordinal);
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0903_R4_a_fx_history_grant_controls_discovery_with_identical_hidden_page()
        {
            ObjectResult? absent = null;
            await using var purchase = await CreatePurchaseWithFinance("FX", null, async (h, gr, inbound) =>
                absent = await Sources(await DiscoveryOwner(h, gr, inbound)));
            var iqc = await DiscoveryOwner(purchase);
            await PostDiscoveryPurchase(purchase);
            var candidate = Assert.Single(Page(await Sources(iqc)).Items);
            Assert.Equal(purchase.Receipt.Id, candidate.ReceiptId);
            var controller = new QcInspectionController(null!);
            var found = Assert.IsType<OkObjectResult>(await controller.ReadPurchaseSource(iqc, candidate.Site,
                candidate.ReceiptId, candidate.Part.Id, default));
            Assert.Equal(candidate.Part.Id, Assert.IsType<IqcCandidateV1>(found.Value).Source.Part.Id);
            var missing = Assert.IsAssignableFrom<ObjectResult>(await controller.ReadPurchaseSource(iqc, candidate.Site,
                candidate.ReceiptId, Guid.NewGuid(), default));

            await RevokeHistory(purchase.H, FxPublicationOwnerV1.Resource, "history");
            AssertSameEmptyPage(Assert.IsType<OkObjectResult>(absent), await Sources(iqc));
            var hidden = Assert.IsAssignableFrom<ObjectResult>(await controller.ReadPurchaseSource(iqc, candidate.Site,
                candidate.ReceiptId, candidate.Part.Id, default));
            Assert.Equal((404, Body(missing)), (hidden.StatusCode, Body(hidden)));
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0903_R4_b_tax_receipt_history_grant_controls_discovery_with_identical_hidden_page()
        {
            ObjectResult? absent = null;
            await using var purchase = await CreatePurchaseWithFinance("TAX", null, async (h, gr, inbound) =>
                absent = await Sources(await DiscoveryOwner(h, gr, inbound)));
            var iqc = await DiscoveryOwner(purchase);
            await PostDiscoveryPurchase(purchase);
            Assert.Equal(purchase.Receipt.Id, Assert.Single(Page(await Sources(iqc)).Items).ReceiptId);

            await RevokeHistory(purchase.H, GlAccountWorkflowOwnerV1.Resource, "tax-history");
            AssertSameEmptyPage(Assert.IsType<OkObjectResult>(absent), await Sources(iqc));
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0903_R4_c_tax_book_and_pin_contention_fail_the_entire_page()
        {
            await using var purchase = await CreatePurchaseWithFinance("TAX", null);
            var iqc = await DiscoveryOwner(purchase);
            await PostDiscoveryPurchase(purchase);
            var h = purchase.H;
            var context = purchase.Finance!.Context!.Value;
            var ledger = await h.Db.Database.SqlQuery<Guid>($"""
                SELECT ledger_id AS "Value" FROM cp6_fin_mfg_v1.contexts WHERE tenant_id={h.Tenant} AND token={context}
                """).SingleAsync();
            await using var peer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
            await using (var holdBook = await peer.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
            {
                await GlAccountScopeGateV1.Enter(peer, ledger, true, default);
                AssertRetry(await Sources(iqc));
                await holdBook.RollbackAsync();
            }
            await using (var holdPin = await peer.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
            {
                Assert.True(await peer.Database.SqlQuery<bool>($"""
                    SELECT EXISTS(SELECT FROM cp6_fin_gl_v1.use_scope_fences
                      WHERE tenant_id={h.Tenant} AND ledger_id={ledger} FOR UPDATE NOWAIT) AS "Value"
                    """).SingleAsync());
                AssertRetry(await Sources(iqc));
                await holdPin.RollbackAsync();
            }
            Assert.Single(Page(await Sources(iqc)).Items);

            static void AssertRetry(ObjectResult result)
            {
                Assert.Equal(503, result.StatusCode);
                Assert.Equal("{\"code\":\"TECHNICAL_RETRY\"}", Body(result));
            }
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0903_R6_B2_revoked_tax_leaf_under_book_or_pin_contention_matches_absent_page()
        {
            ObjectResult[]? absent = null;
            await using var purchase = await CreatePurchaseWithFinance("TAX", null, async (h, gr, inbound) =>
                absent = await UnderContention(h, await DiscoveryOwner(h, gr, inbound)));
            var iqc = await DiscoveryOwner(purchase);
            await PostDiscoveryPurchase(purchase);
            Assert.Equal(purchase.Receipt.Id, Assert.Single(Page(await Sources(iqc)).Items).ReceiptId);

            var h = purchase.H;
            var visible = await UnderContention(h, iqc);
            Assert.All(visible, result => Assert.Equal((503, "{\"code\":\"TECHNICAL_RETRY\"}"),
                (result.StatusCode, Body(result))));

            await RevokeHistory(h, GlAccountWorkflowOwnerV1.Resource, "tax-history");
            var hidden = await UnderContention(h, iqc);
            output.WriteLine($"账套门：{hidden[0].StatusCode} {Body(hidden[0])}；pin 行：{hidden[1].StatusCode} {Body(hidden[1])}。");
            Assert.NotNull(absent);
            AssertSameEmptyPage(absent[0], hidden[0]);
            AssertSameEmptyPage(absent[1], hidden[1]);

            async Task<ObjectResult[]> UnderContention(Harness harness, IqcInspectionOwnerV1 owner)
            {
                var ledger = await harness.Db.Database.SqlQuery<Guid>($"""
                    SELECT id AS "Value" FROM cp6_fin_mfg_v1.ledgers WHERE tenant_id={harness.Tenant}
                    """).SingleAsync();
                await using var peer = server.Context(new TenantContext { CurrentTenantId = harness.Tenant });
                ObjectResult book;
                await using (var holdBook = await peer.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
                {
                    await GlAccountScopeGateV1.Enter(peer, ledger, true, default);
                    book = await Sources(owner);
                    await holdBook.RollbackAsync();
                }
                await using var holdPin = await peer.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
                Assert.True(await peer.Database.SqlQuery<bool>($"""
                    SELECT EXISTS(SELECT FROM cp6_fin_gl_v1.use_scope_fences
                      WHERE tenant_id={harness.Tenant} AND ledger_id={ledger} FOR UPDATE NOWAIT) AS "Value"
                    """).SingleAsync());
                var pin = await Sources(owner);
                await holdPin.RollbackAsync();
                return [book, pin];
            }
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0903_R4_d_financial_discovery_rolls_back_guard_write_and_preserves_all_rows()
        {
            var boundary = new IqcDiscoveryTransaction();
            var sql = new IqcDiscoverySql();
            await using var purchase = await CreatePurchaseWithFinance("TAX", null, boundary, sql);
            var iqc = await DiscoveryOwner(purchase);
            await PostDiscoveryPurchase(purchase);
            var h = purchase.H;
            await h.Db.Database.OpenConnectionAsync();
            var discoveryConnection = (NpgsqlConnection)h.Db.Database.GetDbConnection();
            var pid = discoveryConnection.ProcessID;
            await using var peer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
            await peer.Database.OpenConnectionAsync();
            var observer = (NpgsqlConnection)peer.Database.GetDbConnection();
            Assert.NotEqual(pid, observer.ProcessID);
            var before = await ReadDiscoverySnapshot(observer);
            var locksBefore = await Locks();
            boundary.Active = sql.Active = true;
            Assert.Single(Page(await Sources(iqc)).Items);
            Assert.Equal(pid, discoveryConnection.ProcessID);
            var locksAfter = await Locks();
            var after = await ReadDiscoverySnapshot(observer);
            var rollback = Assert.Single(boundary.Rollbacks);
            output.WriteLine($"发现连接 PID {pid}，锁 {locksBefore}→{locksAfter}；护栏 revision " +
                $"{before.GuardRevision}→{rollback.GuardRevision}→{after.GuardRevision}；事务逐表插入/更新/删除 {rollback.Writes}。");
            Assert.Equal((0L, 0L), (locksBefore, locksAfter));
            Assert.Equal(IsolationLevel.ReadCommitted, rollback.Isolation);
            Assert.Equal("cp6_platform_admin_guard_v1.root=0/1/0", rollback.Writes);
            Assert.Equal(before.GuardRevision + 1, rollback.GuardRevision);
            Assert.Equal(before.GuardRevision, after.GuardRevision);
            Assert.Equal(before.Rows.Keys, after.Rows.Keys);
            foreach (var (table, rows) in before.Rows)
                Assert.True(rows.SequenceEqual(after.Rows[table], StringComparer.Ordinal), $"发现回滚后 {table} 的行值已变化。");
            output.WriteLine($"回滚前后逐值核对 {before.Rows.Count} 张表，{before.Rows.Values.Sum(rows => rows.Count)} 行一致。");
            Assert.Contains(sql.Commands, s => s.Contains("cp6_fin_gl_v1.pin_use_scope(", StringComparison.Ordinal));
            Assert.DoesNotContain(sql.Commands, s => s.Contains("hold_receipt(", StringComparison.Ordinal) ||
                s.Contains("hold_arrival(", StringComparison.Ordinal) || s.Contains("pg_advisory_xact_lock(", StringComparison.Ordinal));

            Task<long> Locks() => peer.Database.SqlQuery<long>($"""
                SELECT count(*) AS "Value" FROM pg_catalog.pg_locks WHERE pid={pid}
                """).SingleAsync();
        }

        private const string DiscoveryGuardRevision = "SELECT revision FROM cp6_platform_admin_guard_v1.root";

        private static async Task<(long GuardRevision, SortedDictionary<string, List<string>> Rows)> ReadDiscoverySnapshot(
            NpgsqlConnection connection)
        {
            // 每次分别获取已提交快照，完整比较表内值及重复行。
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead);
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = DiscoveryGuardRevision;
            var revision = (long)(await command.ExecuteScalarAsync())!;
            command.CommandText = """
                SELECT format('%I.%I', n.nspname, c.relname)
                FROM pg_catalog.pg_class c JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
                WHERE c.relkind IN ('r', 'p') AND left(n.nspname, 3) <> 'pg_' AND n.nspname <> 'information_schema'
                """;
            var tables = new List<string>();
            await using (var reader = await command.ExecuteReaderAsync())
            {
                while (await reader.ReadAsync())
                    tables.Add(reader.GetString(0));
            }

            var snapshot = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var table in tables)
            {
                command.CommandText = $"SELECT row_to_json(t)::text FROM ONLY {table} AS t";
                var rows = new List<string>();
                await using var reader = await command.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                    rows.Add(reader.GetString(0));
                rows.Sort(StringComparer.Ordinal);
                snapshot.Add(table, rows);
            }
            await transaction.RollbackAsync();
            return (revision, snapshot);
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0903_R4_e_iqc_relocks_the_discovered_fx_leaf_and_rejects_later_revocation()
        {
            var sql = new IqcDiscoverySql();
            await using var purchase = await CreatePurchase(true, sql);
            var iqc = await DiscoveryOwner(purchase);
            var h = purchase.H;
            await EngineeringAction(h, "wms-qc-inspection", "add");
            await PostDiscoveryPurchase(purchase);
            var candidate = Assert.Single(Page(await Sources(iqc)).Items);
            var request = new IqcRegistrationV1(candidate.ReceiptId, candidate.Part.Id, candidate.Part.Source, candidate.ScopeTag);
            var before = await RegistrationCounts(h);
            await RevokeHistory(h, FxPublicationOwnerV1.Resource, "history");
            sql.Active = true;
            var operation = Guid.NewGuid();
            var denied = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => iqc.RegisterAsync(operation, request, default));
            Assert.Equal((404, "NOT_FOUND_OR_NOT_VISIBLE"), (denied.Status, denied.Message));
            var commands = sql.Commands.ToArray();
            var receiptLock = Array.FindIndex(commands, s => s.Contains("hold_receipt(", StringComparison.Ordinal));
            var disclosure = Array.FindIndex(commands, s => s.Contains("cp6_fin_fx_v1.gate(", StringComparison.Ordinal));
            Assert.True(receiptLock >= 0 && disclosure > receiptLock, "WP07-16 应先锁原 GR 键，再核财务原件。");
            Assert.Equal(before, await RegistrationCounts(h));
            await using var verify = await h.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            Assert.Null(await new MainOwnerOperationJournalV1(h.Db).Read(IqcInspectionOwnerV1.JournalOwner(h.User), operation, default));
            await verify.RollbackAsync();
        }

        private static Task<IqcInspectionOwnerV1> DiscoveryOwner(Purchase purchase) =>
            DiscoveryOwner(purchase.H, purchase.Gr, purchase.Inbound);

        private static async Task<IqcInspectionOwnerV1> DiscoveryOwner(Harness h, GoodsReceiptProviderV1 gr,
            InboundReceiptProtocolV1 inbound)
        {
            await EngineeringAction(h, "wms-qc-inspection", "query");
            return new(h.Db, IqcAuthority(h), ScopeFence(h), gr, inbound, null!, null);
        }

        private static async Task PostDiscoveryPurchase(Purchase purchase)
        {
            Assert.Equal("READY", (await purchase.Inbound.PreparePurchaseAsync(purchase.Receipt.Id, purchase.Permit,
                purchase.Receipt.ScopeTag, default)).Status);
            Assert.Equal("POSTED", (await purchase.Inbound.PostPurchaseAsync(purchase.Receipt.Id, purchase.Permit, default)).Status);
            Assert.Equal("RECEIVED", (await purchase.Gr.ReadReceiptAsync(purchase.Receipt.Id, default)).Physical);
        }

        private static async Task<ObjectResult> Sources(IqcInspectionOwnerV1 iqc) =>
            Assert.IsAssignableFrom<ObjectResult>(await new QcInspectionController(null!).PurchaseSources(iqc, "SIM-GR-SITE", null, null));

        private static GoodsReceiptDiscoveryPageV1 Page(ObjectResult result)
        {
            Assert.Equal(200, result.StatusCode);
            return Assert.IsType<GoodsReceiptDiscoveryPageV1>(result.Value);
        }

        private static string Body(ObjectResult result) => JsonSerializer.Serialize(result.Value, new JsonSerializerOptions(JsonSerializerDefaults.Web));

        private static void AssertSameEmptyPage(ObjectResult absent, ObjectResult hidden)
        {
            Assert.Empty(Page(absent).Items);
            Assert.Empty(Page(hidden).Items);
            Assert.Null(Page(hidden).NextCursor);
            Assert.Equal(Body(absent), Body(hidden));
        }

        private static async Task RevokeHistory(Harness h, string resource, string action)
        {
            var menu = await h.Db.Sys_Menus.Where(m => m.MenuKey == resource).Select(m => m.MenuId).SingleAsync();
            Assert.Equal(1, await h.Db.Sys_RoleActions.Where(r => r.RoleId == 72 && r.MenuId == menu && r.ActionCode == action).ExecuteDeleteAsync());
        }

        private sealed class IqcDiscoveryTransaction : DbTransactionInterceptor
        {
            internal bool Active;
            internal List<(IsolationLevel Isolation, string Writes, long GuardRevision)> Rollbacks { get; } = [];

            public override async ValueTask<InterceptionResult> TransactionRollingBackAsync(DbTransaction transaction,
                TransactionEventData eventData, InterceptionResult result, CancellationToken ct = default)
            {
                if (!Active) return result;
                // 逐表检查事务级写入，避免仅将 xid 分配误判为数据写入。
                await using var command = transaction.Connection!.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = """
                    SELECT coalesce(string_agg(schemaname || '.' || relname || '=' ||
                      concat_ws('/', n_tup_ins, n_tup_upd, n_tup_del), ',' ORDER BY schemaname, relname), '')
                    FROM pg_catalog.pg_stat_xact_user_tables WHERE n_tup_ins + n_tup_upd + n_tup_del > 0
                    """;
                var writes = (string)(await command.ExecuteScalarAsync(ct))!;
                command.CommandText = DiscoveryGuardRevision;
                var revision = (long)(await command.ExecuteScalarAsync(ct))!;
                Rollbacks.Add((transaction.IsolationLevel, writes, revision));
                return result;
            }
        }

        private sealed class IqcDiscoverySql : DbCommandInterceptor
        {
            internal bool Active;
            private readonly List<string> observed = [];
            internal IReadOnlyList<string> Commands => observed;
            private static readonly string[] BusinessLocks =
                ["pg_advisory", "hold_arrival(", "hold_receipt(", "cp6_fin_fx_v1.gate(", "pin_context(", "pin_use_scope(", "LOCK TABLE"];

            internal (int Count, string Digest) Snapshot()
            {
                Assert.NotEmpty(observed);
                Assert.False(observed.Any(s => BusinessLocks.Any(l => s.Contains(l, StringComparison.OrdinalIgnoreCase))),
                    "采购发现入口调用了业务锁。");
                var result = (observed.Count, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", observed)))));
                observed.Clear();
                return result;
            }

            public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
                CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
            {
                if (Active) observed.Add(command.CommandText);
                return ValueTask.FromResult(result);
            }

            public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
                InterceptionResult<int> result, CancellationToken cancellationToken = default)
            {
                if (Active) observed.Add(command.CommandText);
                return ValueTask.FromResult(result);
            }
        }
    }
}
