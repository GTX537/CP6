using System.Data.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    public sealed partial class PurchaseReceiptAdmissionPostgreSqlTests
    {
        private static async Task EnableCycleStock(DecisionFixture fixture)
        {
            foreach (var action in new[] { "receipt.ingest", "source.resume" })
                await EngineeringAction(fixture.Purchase.H, "wms-stock", action);
        }

        private static async Task<DecisionFixture> SignStockCycle(DecisionFixture previous, IqcSegmentV1[] split)
        {
            var activated = await Activate(previous, await ApprovedCycleList(previous), Guid.NewGuid());
            var next = await StartCycle(previous, activated.TaskId!.Value);
            await SubmitCycle(next);
            await Decide(next, await Approve(next, await Freeze(next, split: split)));
            return next;
        }

        private static async Task<IqcDecisionV1> IssuedForStock(DecisionFixture f) =>
            (await f.Author.DispositionAsync(f.Task.Id, default)).LastDecision!;

        [CurrentPermissionPostgresFact]
        public async Task Wp1064_P80_later_first_recovers_true_task_and_blocks_void_physical()
        {
            await using var first = await CycleSource();
            await EnableCycleStock(first);
            var old = await IssuedForStock(first);
            var next = await SignStockCycle(first, P80);
            var issued = await IssuedForStock(next);
            var consumer = Consumer(next);
            var host = first.Purchase.H;
            var pool = await StockPool(first);
            var controls = new SimulatedOtherRestrictions(host, pool, first.Task.StockRoot);
            var reads = new StockOperationsService(host.Db, first.Authority, null,
                new StockIqcRestrictionsV1(first.Author, controls));
            var before = await StockCommittedCutV1.Capture(host.Db, default);
            Assert.Equal("GAP", (await consumer.IngestAsync(next.Task.Id, issued.StockKey, default)).State);
            Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                consumer.IngestAsync(next.Task.Id, old.StockKey, default))).Status);
            Assert.Null((await consumer.ResumeAsync(next.Task.Id, issued.StockKey, default)).ApplicationId);
            var applied = await consumer.RecoverAsync(next.Task.Id, issued.StockKey, default);
            Assert.Equal("APPLIED", applied.State);
            Assert.Equal("80.00000000", applied.CurrentQuantity);
            Assert.Equal("0.00000000", applied.NoncurrentQuantity);
            Assert.Equal("0.00000000", applied.PhysicalDelta);
            var replaced = await consumer.ReadAsync(first.Task.Id, old.StockKey, default);
            Assert.Equal("SUPERSEDED", replaced.State);
            Assert.Null(replaced.ApplicationId);
            Assert.Null(replaced.CurrentQuantity);
            Assert.Equal(0, (await first.Author.DispositionAsync(first.Task.Id, default)).Uses);
            Assert.Equal(1, (await first.Author.DispositionAsync(next.Task.Id, default)).Uses);
            Assert.Equal(applied, await consumer.RecoverAsync(next.Task.Id, issued.StockKey, default));
            Assert.Equal("70.00000000", (await reads.AvailabilityAsync(pool)).FreeForNewClaim);
            await using (var tx = await host.Db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable))
            {
                var reader = new OperationsAccessV1(host.Db, first.Authority,
                    await first.Authority.AuthorityAsync(OperationsOwnerV1.Stock, "query", default));
                Assert.Equal(StockIqcStateV1.Missing, (await StockIqcChainV1.Resolve(host.Db, reader,
                    first.Author, first.Task.StockRoot, before, default)).State);
                await tx.RollbackAsync();
            }
            Assert.Equal(100m, await host.Db.Stocks.Where(s => s.Id == pool).Select(s => s.PhysicalQty).SingleAsync());
        }

        [CurrentPermissionPostgresFact]
        public Task Wp1064_application_commits_before_new_void() => RaceApplication(false);

        [CurrentPermissionPostgresFact]
        public Task Wp1064_new_void_commits_before_application() => RaceApplication(true);

        private async Task RaceApplication(bool voidFirst)
        {
            var pause = new CycleRace();
            await using var first = await CycleSource(null, pause);
            await EnableCycleStock(first);
            var second = await SignStockCycle(first, P80);
            var owner = Consumer(first);
            var original = await ApplyIssued(first);
            Assert.Equal("SUPERSEDED", original.State);
            var id = second.Task.Id;
            var message = (await IssuedForStock(second)).StockKey;
            Assert.Equal("RECEIVED", (await owner.IngestAsync(id, message, default)).State);
            var purchase = first.Purchase;
            var db = purchase.H.Db;
            await using var peer = PeerContext(first);
            await peer.Database.OpenConnectionAsync();
            await db.Database.OpenConnectionAsync();
            var other = purchase.H with { Db = peer };
            var (_, _, gr) = Owners(other, peer, purchase.Catalog, purchase.Professional);
            var competitor = new StockIqcApplicationV1(peer, IqcAuthority(other), ScopeFence(other),
                ReassessmentPeer(first, peer, false));
            var tag = (await purchase.Gr.ReadReceiptAsync(first.Task.Receipt, default)).ScopeTag;
            var correction = IssueLeafVoid(first, 2, [new("0","20"),new("40","50"),new("55","100")],
                [new("20","40"),new("50","55")]);
            Task Correct(GoodsReceiptProviderV1 writer) =>
                writer.ApplyVoidAsync(Guid.NewGuid(), first.Task.Receipt, tag, new(correction), default);
            pause.Contender = ((NpgsqlConnection)peer.Database.GetDbConnection()).ProcessID;
            Assert.NotEqual(((NpgsqlConnection)db.Database.GetDbConnection()).ProcessID, pause.Contender);
            if (!voidFirst) pause.WaitAt = "INSERT INTO cp6_wms_iqc_v1.effect_uses";
            Task leader = voidFirst ? Correct(purchase.Gr) : owner.ResumeAsync(id, message, default);
            await Task.WhenAny(leader, pause.Held.Task).WaitAsync(TimeSpan.FromSeconds(45));
            if (leader.IsCompleted) await leader;
            Assert.True(pause.Held.Task.IsCompletedSuccessfully);
            var follower = voidFirst ? Assert.ThrowsAsync<OrderPriceCorrectionException>(
                () => competitor.ResumeAsync(id, message, default)) : Correct(gr);
            await Task.WhenAll(leader, follower);
            var after = await first.Author.DispositionAsync(id, default);
            Assert.Equal("REOPEN", after.State);
            Assert.Equal(voidFirst ? 0 : 1, after.Uses);
            var historical = await owner.ReadAsync(id, message, default);
            Assert.Equal(voidFirst ? "RECEIVED" : "APPLIED", historical.State);
            Assert.Equal(original, await owner.ReadAsync(original.TaskId, original.MessageId, default));
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp1064_positions_1_3_2_withdrawal_preserves_real_first_result()
        {
            await using var first = await StockBeforeCorrection();
            var initial = await ApplyIssued(first);
            await ApplyLeafVoid(first, 1, [new("0","20"),new("40","100")], [new("20","40")]);
            var second = await SignStockCycle(first, P80);
            var middle = await IssuedForStock(second);
            await Decide(second, await Approve(second, await Freeze(second, "WITHDRAW",
                [new("0","20","PENDING"),new("40","100","PENDING")])));
            var last = await IssuedForStock(second);
            var consumer = Consumer(second);
            Assert.Equal(3, last.Sequence);
            Assert.Equal("GAP", (await consumer.IngestAsync(second.Task.Id, last.StockKey, default)).State);
            Assert.Equal("RECEIVED", (await consumer.IngestAsync(second.Task.Id, middle.StockKey, default)).State);
            var final = await consumer.RecoverAsync(second.Task.Id, last.StockKey, default);
            Assert.Equal("APPLIED", final.State);
            Assert.Equal("SUPERSEDED", (await consumer.ReadAsync(second.Task.Id, middle.StockKey, default)).State);
            Assert.Equal(initial, await consumer.ReadAsync(first.Task.Id, initial.MessageId, default));
            Assert.Equal(1, (await first.Author.DispositionAsync(second.Task.Id, default)).Uses);
            var pool = await StockPool(first);
            var h = first.Purchase.H;
            var reads = new StockOperationsService(h.Db, first.Authority, null, new StockIqcRestrictionsV1(
                first.Author, new SimulatedOtherRestrictions(h, pool, first.Task.StockRoot)));
            Assert.Equal("0.00000000", (await reads.AvailabilityAsync(pool)).FreeForNewClaim);
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp1064_member_ingests_recovers_applies_reads_then_loses_group_access()
        {
            await using var first = await CycleSource();
            await EnableCycleStock(first);
            var second = await SignStockCycle(first, P80);
            var message = (await IssuedForStock(second)).StockKey;
            var db = first.Purchase.H.Db;
            var pool = await StockPool(first);
            await db.Database.OpenConnectionAsync();
            var suffix = Guid.NewGuid().ToString("N")[..12];
            var group = "stock_cycle_group_" + suffix;
            var member = "stock_cycle_member_" + suffix;
            async Task Sql(string sql)
            {
                await using var command = new NpgsqlCommand(sql, (NpgsqlConnection)db.Database.GetDbConnection());
                await command.ExecuteNonQueryAsync();
            }
            // 隔离库仅给组配置业务依赖。普通成员没有直接对象授权。
            var graph = OperationsOwnerV1.GraphTableNames(db, OperationsOwnerV1.Stock);
            await Sql($"""
                CREATE ROLE {group} NOLOGIN NOSUPERUSER NOBYPASSRLS;
                CREATE ROLE {member} NOLOGIN NOSUPERUSER NOBYPASSRLS INHERIT;
                GRANT {group} TO {member};
                DO $test$
                DECLARE s text;
                BEGIN
                    FOR s IN SELECT nspname FROM pg_namespace WHERE nspname LIKE 'cp6_%' OR nspname='public'
                    LOOP
                        EXECUTE format('GRANT USAGE ON SCHEMA %I TO {group}',s);
                        EXECUTE format('GRANT SELECT ON ALL TABLES IN SCHEMA %I TO {group}',s);
                        EXECUTE format('GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA %I TO {group}',s);
                    END LOOP;
                END $test$;
                GRANT UPDATE ON cp6_platform_admin_guard_v1.root,cp6_scope_authorization_v1.fences,public."T_Stock" TO {group};
                GRANT MAINTAIN ON TABLE {string.Join(",", graph.Business.Concat(graph.Masters))} TO {group};
                GRANT MAINTAIN ON cp6_engineering_revision_v1.heads,cp6_engineering_revision_v1.working_versions,
                    cp6_controlled_document_v1.heads,cp6_controlled_document_v1.versions,cp6_controlled_document_v1.availability,
                    cp6_engineering_product_v1.heads,cp6_engineering_product_v1.versions,cp6_engineering_product_v1.mapping_heads,
                    cp6_engineering_product_v1.mapping_versions,cp6_quality_specification_v1.heads,cp6_quality_specification_v1.versions,
                    cp6_quality_specification_v1.controls,cp6_quality_specification_v1.records,cp6_uom_profile_v1.heads,
                    cp6_uom_profile_v1.versions,cp6_uom_profile_v1.product_heads,cp6_uom_profile_v1.product_versions,
                    public."Space_Site",cp6_physical_site_identity_v1.heads,cp6_physical_site_identity_v1.versions,
                    cp6_file_content_v1.contents,cp6_file_content_v1.heads,cp6_file_content_v1.events,cp6_file_content_v1.draft_sets,
                    cp6_file_content_v1.draft_items,cp6_file_content_v1.draft_bindings,cp6_file_content_v1.dispositions,
                    cp6_file_content_v1.disposition_attempts,cp6_file_content_v1.disposition_completions,
                    public."T_WebBusinessPartner",cp6_business_partner_identity_v1.heads,cp6_business_partner_identity_v1.versions
                    TO {group};
                GRANT INSERT ON {string.Join(",", StockProfileRegistryV1.PostingTables)} TO {group};
                GRANT INSERT ON cp6_main_owner_v1.operations,cp6_inbound_receipt_v1.source_roots,
                    cp6_quality_policy_v1.task_contexts,cp6_quality_policy_v1.effect_uses,cp6_wms_iqc_v1.effect_uses,
                    cp6_stock_posting_v1.source_cuts TO {group};
                """);
            Assert.Equal(0, await db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                WHERE c.relnamespace IN ('cp6_stock_posting_v1'::regnamespace,'cp6_wms_iqc_v1'::regnamespace)
                    AND (a.grantee=0 OR a.grantee=to_regrole({member}))
                """).SingleAsync());
            var owner = Consumer(first);
            var h = first.Purchase.H;
            var controls = new SimulatedOtherRestrictions(h, pool, first.Task.StockRoot);
            var reads = new StockOperationsService(db, first.Authority, null, new StockIqcRestrictionsV1(first.Author,
                controls));
            var id = second.Task.Id;
            var controller = new CP6.WebApi.Controllers.Wms.QcInspectionController(null!);
            async Task<byte[]> Missing(Guid key)
            {
                var result = Assert.IsType<Microsoft.AspNetCore.Mvc.NotFoundObjectResult>(
                    await controller.StockApplication(owner, id, key, default));
                Assert.Equal(404, result.StatusCode);
                return System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(result.Value);
            }
            try
            {
                await Sql($"SET ROLE {member}");
                var missing = await Missing(Guid.NewGuid());
                Assert.Equal("GAP", (await owner.IngestAsync(id, message, default)).State);
                var applied = await owner.RecoverAsync(id, message, default);
                Assert.Equal("APPLIED", applied.State);
                Assert.Equal(applied, await owner.ReadAsync(id, message, default));
                Assert.Equal("70.00000000", (await reads.AvailabilityAsync(pool)).FreeForNewClaim);
                var cutId = Guid.NewGuid();
                var page = await reads.CaptureSourceCutAsync(new(cutId, [pool], controls.Use));
                Assert.Equal(page.Digest, (await reads.ReadSourceCutAsync(cutId, pool)).Digest);
                await Sql($"RESET ROLE; REVOKE {group} FROM {member}; SET ROLE {member}");
                Assert.Equal(missing, await Missing(message));
                Assert.Equal(missing, await Missing(Guid.NewGuid()));
                Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                    () => owner.RecoverAsync(id, message, default))).Status);
            }
            finally { await Sql("RESET ROLE"); }
        }

        // 只在隔离连接隐藏指定的已提交行，模拟原件暂缺。决定、入账、执行和恢复仍由产品完成。
        private sealed class UnavailableCycleRows : DbCommandInterceptor
        {
            internal bool NoRoot;
            internal Guid? MissingDecision;
            internal int Hits;

            public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
                CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
            {
                var sql = command.CommandText;
                if (NoRoot && sql.Contains("SELECT DISTINCT w.pool_id AS \"Value\"", StringComparison.Ordinal) &&
                    sql.Contains("FROM cp6_stock_posting_v1.pool_writes w", StringComparison.Ordinal))
                {
                    command.CommandText = sql.Replace("WHERE w.tenant_id", "WHERE FALSE AND w.tenant_id", StringComparison.Ordinal);
                    Hits++;
                }
                if (MissingDecision is { } id && sql.Contains("FROM cp6_wms_iqc_v1.dispositions WHERE", StringComparison.Ordinal)
                    && command.Parameters.Cast<DbParameter>().Any(p => Equals(p.Value, id)))
                {
                    command.CommandText = sql.Replace("dispositions WHERE", "dispositions WHERE FALSE AND", StringComparison.Ordinal);
                    Hits++;
                }
                return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
            }
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp1064_pending_source_missing_predecessor_staged_approval_and_concurrent_retry()
        {
            var rows = new UnavailableCycleRows();
            var staged = new CycleDrift();
            var pause = new CycleRace { WaitAt = "INSERT INTO cp6_wms_iqc_v1.effect_uses" };
            await using var first = await CycleSource(null, rows, staged, pause);
            await EnableCycleStock(first);
            var second = await SignStockCycle(first, P80);
            var old = await IssuedForStock(first);
            var id = second.Task.Id;
            var message = (await IssuedForStock(second)).StockKey;
            var owner = Consumer(first);
            rows.MissingDecision = old.Reference.Id;
            Assert.Equal("STOCK_QUALITY_INPUT_CONFLICT", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                () => owner.IngestAsync(id, message, default))).Message);
            Assert.True(rows.Hits > 0);
            rows.MissingDecision = null;
            rows.Hits = 0;
            Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                () => owner.ReadAsync(id, message, default))).Status);
            rows.NoRoot = true;
            Assert.Equal("PENDING_SOURCE", (await owner.IngestAsync(id, message, default)).State);
            Assert.Null((await owner.RecoverAsync(id, message, default)).ApplicationId);
            Assert.True(rows.Hits >= 2);
            rows.NoRoot = false;
            Assert.Equal("GAP", (await owner.ReadAsync(id, message, default)).State);
            Assert.Equal("SUPERSEDED", (await ApplyIssued(first)).State);
            staged.SelfApproval = await first.Author.ReadReassessmentAsync(first.Task.Id,
                second.Task.Cycle!.Approval.Revision, default);
            Assert.Equal("IQC_REASSESSMENT_CHANGED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                () => owner.ResumeAsync(id, message, default))).Message);
            Assert.True(staged.Hits > 0);
            Assert.Null((await owner.ReadAsync(id, message, default)).ApplicationId);

            await using var peer = PeerContext(first);
            await peer.Database.OpenConnectionAsync();
            var other = first.Purchase.H with { Db = peer };
            var retry = new StockIqcApplicationV1(peer, IqcAuthority(other), ScopeFence(other),
                ReassessmentPeer(first, peer, false));
            pause.Contender = ((NpgsqlConnection)peer.Database.GetDbConnection()).ProcessID;
            var applying = owner.ResumeAsync(id, message, default);
            await Task.WhenAny(applying, pause.Held.Task).WaitAsync(TimeSpan.FromSeconds(45));
            if (applying.IsCompleted) await applying;
            Assert.True(pause.Held.Task.IsCompletedSuccessfully);
            var results = await Task.WhenAll(applying, retry.RecoverAsync(id, message, default));
            Assert.Equal(results[0], results[1]);
            Assert.Equal(message, results[0].ApplicationId);
            Assert.Equal(1, (await first.Author.DispositionAsync(id, default)).Uses);
        }
    }
}
