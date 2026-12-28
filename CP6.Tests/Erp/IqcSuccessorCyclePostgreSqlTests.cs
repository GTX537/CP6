using System.Data.Common;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Wms;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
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
        private static readonly IqcSegmentV1[] P80 =
            [new("0","20","ACCEPTED"), new("40","90","ACCEPTED"), new("90","100","REJECTED")];

        private async Task<DecisionFixture> CycleSource(string? previous = null, params IInterceptor[] probes)
        {
            var database = previous == null ? await server.CreateIsolatedDatabaseAsync() :
                await server.CreateIsolatedDatabaseAsync(previous);
            var f = Assert.Single(await SubmitMeasuredBatch(database, "100", true,
                (h, owner) => new StockIqcResultSourceV1(h.Db, owner, ScopeFence(h)), 90, probes, currentMove: true));
            if (probes.OfType<AbortSecondLeg>().Any())
            {
                await CorrectReassessmentReading(f, "90", "MATCH");
                await IssueReassessmentPredecessor(f);
            }
            else await Decide(f, await Approve(f, await Freeze(f, split:
                [new("0","90","ACCEPTED"),new("90","100","REJECTED")])));
            await ApplyLeafVoid(f, 1, [new("0","20"),new("40","100")], [new("20","40")]);
            return f;
        }

        private static async Task<IqcReassessmentReceiptV1> ApprovedCycleList(DecisionFixture f)
        {
            var options = await f.Author.ReassessmentOptionsAsync(f.Task.Id, default);
            var frozen = await FreezeList(f, options);
            return await f.Reviewer.ApproveReassessmentAsync(Guid.NewGuid(), f.Task.Id, frozen.Etag,
                Approval(options, frozen), default);
        }

        private static Task<IqcTaskReceiptV1> Activate(DecisionFixture f, IqcReassessmentReceiptV1 approval,
            Guid operation, IqcInspectionOwnerV1? owner = null) =>
            (owner ?? f.Author).ActivateCycleAsync(operation, f.Task.Id, approval.Etag,
                new(approval.Revision, approval.ContentDigest), default);

        private static async Task<DecisionFixture> StartCycle(DecisionFixture f, Guid id)
        {
            var view = await f.Author.ReadAsync(id, default);
            await f.Author.AssignAsync(Guid.NewGuid(), id, view.Etag, new(view.Revision, f.Purchase.H.User, "重新分派"), default);
            view = await f.Author.ReadAsync(id, default);
            await f.Author.StartAsync(Guid.NewGuid(), id, view.Etag, new(view.Revision, "复核新范围"), default);
            var store = new IqcInspectionStoreV1(f.Purchase.H.Db, ScopeEnvironment);
            return f with { Task = IqcInspectionStoreV1.Decode<IqcFrozenTaskV1>((await store.TaskAsync(id, default))!) };
        }

        private static async Task<IqcTaskReceiptV1> SubmitCycle(DecisionFixture f)
        {
            var task = await f.Author.ReadAsync(f.Task.Id, default);
            return await f.Author.SubmitAsync(Guid.NewGuid(), task.Id, task.Etag, new(task.Snapshot.Digest), default);
        }

        private static async Task<byte[]> CycleOriginals(DecisionFixture f)
        {
            var view = await f.Author.DispositionAsync(f.Task.Id, default);
            var task = await f.Author.ReadAsync(f.Task.Id, default);
            var gr = await f.Author.DeliveryAsync(task.Id, view.LastDecision!.GrKey, default);
            var stock = await f.Author.DeliveryAsync(task.Id, view.LastDecision.StockKey, default);
            return IqcEvidenceV1.Encode(new { task, view, gr, stock });
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0914_P80_approved_selection_activates_one_complete_successor()
        {
            await using var f = await CycleSource();
            var old = await f.Author.DispositionAsync(f.Task.Id, default);
            var approval = await ApprovedCycleList(f);
            var saved = await CycleOriginals(f);
            var physical = await f.Purchase.Gr.ReadReceiptAsync(f.Task.Receipt, default);
            var counts = await RegistrationCounts(f.Purchase.H);
            var operation = Guid.NewGuid();
            var input = new IqcCycleInputV1(approval.Revision, approval.ContentDigest);
            Task<IqcCycleCheckV1> Check(string tag) =>
                f.Author.CheckCycleAsync(operation, f.Task.Id, tag, input, default);
            Assert.Equal("REJECTED_BEFORE_REGISTRATION", (await Check(approval.Etag.Replace(
                f.Task.Id.ToString("D"), Guid.NewGuid().ToString("D")))).State);
            Assert.Equal("NOT_REGISTERED", (await Check(approval.Etag)).State);
            f.Evidence.ChangedDecisionAuthority = true;
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Activate(f, approval, operation));
            f.Evidence.ChangedDecisionAuthority = false;
            Assert.Equal(counts, await RegistrationCounts(f.Purchase.H));
            f.Commit.Armed = true;
            Assert.Equal("IQC_OUTCOME_UNKNOWN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                () => Activate(f, approval, operation))).Message);
            f.Commit.Aborts.Enqueue("40001");
            var receipt = await f.Author.QueryAsync(operation, default);
            Assert.Equal(1, f.Commit.Aborted);
            Assert.Equal(receipt, (await Check(approval.Etag)).Receipt);
            Assert.Equal(receipt, await Activate(f, approval, operation));
            Assert.Equal(409, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Activate(f,
                approval with { ContentDigest = new string('a', 64) }, operation))).Status);
            var next = await f.Author.ReadAsync(receipt.TaskId!.Value, default);
            Assert.NotEqual(f.Task.Id, next.Id);
            Assert.Equal("80", next.Quantity);
            Assert.Equal(80, next.Snapshot.VerifiedSlots);
            Assert.Equal(1, next.Snapshot.Revision);
            Assert.Equal(10, next.Snapshot.SlotEntries.Count(e => e.Head?.Evaluation == "FAIL"));
            Assert.Equal(counts.Directories, (await RegistrationCounts(f.Purchase.H)).Directories);
            var prior = (await f.Author.ReadAsync(f.Task.Id, default)).Snapshot;
            foreach (var entry in next.Snapshot.SlotEntries)
            {
                var source = prior.SlotEntries.Single(s => s.Slot.MemberId == entry.Slot.MemberId);
                Assert.Equal(source.Sample, entry.Sample);
                Assert.Equal(source.Head!.Original.ObservedAt, entry.Head!.Original.ObservedAt);
                Assert.Equal(source.Head.Reference, entry.Head.Reference);
                Assert.Equal(source.CurrentReview, entry.CurrentReview);
            }
            var current = await StartCycle(f, next.Id);
            await SubmitCycle(current);
            foreach (var wrong in new IqcSegmentV1[][]
            {
                [new("0","90","ACCEPTED"),P80[2]], [new("0","80","ACCEPTED")], [P80[0],P80[2]],
                [P80[0],P80[0],P80[1],P80[2]], [new("0","10","REJECTED"),new("10","20","ACCEPTED"),new("40","100","ACCEPTED")],
                [P80[0],new("40","100","ACCEPTED")]
            }) await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Freeze(current, split: wrong));
            Assert.Equal("NEW_SCOPE_REQUIRES_FULL_SNAPSHOT", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                () => Freeze(current, "DELTA", P80, next.PolicyContext.CanonicalRanges))).Message);
            f.Evidence.RequireFirstNew = true;
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Freeze(current, split: P80));
            f.Evidence.RequireFirstNew = false;
            var frozen = await Freeze(current, split: P80);
            Assert.Equal(1, frozen.Revision);
            var approved = await Approve(current, frozen);
            f.Evidence.ChangedDecisionAuthority = true;
            Assert.Equal(403, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Decide(current, approved))).Status);
            f.Evidence.ChangedDecisionAuthority = false;
            var key = Guid.NewGuid();
            f.Commit.Aborts.Enqueue("40P01");
            f.Commit.Armed = true;
            Assert.Equal("IQC_OUTCOME_UNKNOWN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                () => Decide(current, approved, key))).Message);
            var result = await f.Reviewer.QueryAsync(key, default);
            Assert.Equal(result, await Decide(current, approved, key));
            var decision = (await f.Author.DispositionAsync(next.Id, default)).LastDecision!;
            Assert.Equal(old.LastDecision!.Reference, decision.Previous);
            Assert.Equal(2, decision.Sequence);
            Assert.Equal(old.LastDecision.Stream, decision.Stream);
            Assert.Equal(P80, decision.Partition);
            var proof = await f.Author.ScopeProofAsync(next.Id, decision.Reference.Id, default);
            Assert.Equal(old.LastDecision.ScopeProof.InspectionSourceRef, proof.InspectionSourceRef);
            Assert.Equal(IqcQualityNoticeV1.EffectiveScope(f.Task.Receipt, physical.ScopeTag,
                physical.Scope.Single(s => s.PartId == f.Task.Part), proof.DomainRef, proof.InspectionSourceRef.Version),
                proof.EffectiveScopeRef);
            var gr = await f.Author.DeliveryAsync(next.Id, decision.GrKey, default);
            var stock = await f.Author.DeliveryAsync(next.Id, decision.StockKey, default);
            using var first = JsonDocument.Parse(gr.Body);
            using var second = JsonDocument.Parse(stock.Body);
            var embedded = first.RootElement.GetProperty("decision");
            Assert.Equal("FULL_SNAPSHOT", embedded.GetProperty("stateForm").GetString());
            Assert.Equal(embedded.GetProperty("subjects").GetRawText(), second.RootElement.GetProperty("subjects").GetRawText());
            Assert.Equal(embedded.GetProperty("decisionRef").GetRawText(), second.RootElement.GetProperty("decisionRef").GetRawText());
            Assert.Equal(decision.SemanticDigest, second.RootElement.GetProperty("semanticDigest").GetString());
            Assert.Equal(IqcEvidenceV1.Encode(physical), IqcEvidenceV1.Encode(await f.Purchase.Gr.ReadReceiptAsync(f.Task.Receipt, default)));
            Assert.Equal(saved, await CycleOriginals(f));
            await ApplyLeafVoid(f, 2, [new("0","20"),new("45","100")], [new("20","40"),new("40","45")]);
            Assert.Equal("REOPEN", (await f.Author.DispositionAsync(next.Id, default)).State);
            Assert.Equal(saved, await CycleOriginals(f));
            Assert.Equal(stock.Body, (await f.Author.DeliveryAsync(next.Id, decision.StockKey, default)).Body);
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Freeze(current, split: P80));
            Assert.Equal("75", (await f.Author.ReassessmentOptionsAsync(next.Id, default)).Basis.Population.PopulationQuantity);
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0914_D_only_requires_real_new_observation_and_independent_review()
        {
            var leaves = await SubmitMeasuredBatch(await server.CreateIsolatedDatabaseAsync(), "100", true,
                (h, owner) => new StockIqcResultSourceV1(h.Db, owner, ScopeFence(h)), null, [], "40", currentMove: true);
            await using var c = leaves.Single(f => f.Task.BaseSlots.Length == 40);
            var d = leaves.Single(f => f.Task.BaseSlots.Length == 60);
            await Decide(c, await Approve(c, await Freeze(c)));
            await Decide(d, await Approve(d, await Freeze(d, split:
                [new("0","59","ACCEPTED"),new("59","60","REJECTED")])));
            var other = await CycleOriginals(c);
            await CorrectLeaf(d, "30", "60");
            d.Evidence.RequireFirstNew = true;
            var approval = await ApprovedCycleList(d);
            var activated = await Activate(d, approval, Guid.NewGuid());
            var id = activated.TaskId!.Value;
            var f = await StartCycle(d, id);
            Task<IqcTaskViewV1> ReadNew() => f.Author.ReadAsync(id, default);
            var view = await ReadNew();
            Assert.Equal(1, view.Snapshot.Revision);
            var empty = Assert.Single(view.Snapshot.SlotEntries, s => s.Head == null);
            Assert.Null(empty.Sample);
            Assert.Equal(49, view.Snapshot.VerifiedSlots);
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => SubmitCycle(f));
            var doc = f.Professional.Document.Reference;
            var now = DateTimeOffset.UtcNow.AddSeconds(-1);
            await f.Author.SampleAsync(Guid.NewGuid(), id, view.Etag, new(empty.Slot.Id, now, doc, doc, null), default);
            view = await ReadNew();
            var sample = view.Snapshot.SlotEntries.Single(s => s.Slot.Id == empty.Slot.Id).Sample!;
            await f.Author.MeasureAsync(Guid.NewGuid(), id, view.Etag, new(empty.Slot.Id, sample.Id, 0, null, null,
                now, doc, doc, doc, [], "CATEGORICAL", "MATCH", null, null, null), default);
            view = await ReadNew();
            var measured = view.Snapshot.SlotEntries.Single(s => s.Slot.Id == empty.Slot.Id).Head!;
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => SubmitCycle(f));
            await f.Reviewer.ReviewAsync(Guid.NewGuid(), id, view.Etag,
                new(empty.Slot.Id, measured.Reference, "VERIFIED", "核对实测"), default);
            await SubmitCycle(f);
            var frozen = await Freeze(f, split:
                [new("0","20","ACCEPTED"),new("30","59","ACCEPTED"),new("59","60","REJECTED")]);
            await Decide(f, await Approve(f, frozen));
            Assert.Equal(other, await CycleOriginals(c));
            Assert.Equal("REOPEN", (await d.Author.DispositionAsync(d.Task.Id, default)).State);
        }

        private sealed class AbortSecondLeg : DbCommandInterceptor
        {
            internal int Remaining;
            internal bool RollbackPair;
            internal int ExpireAt;
            public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
                CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
            {
                if (ExpireAt > 0 && command.CommandText.Contains("SELECT pg_catalog.clock_timestamp() AS \"Value\"",
                    StringComparison.Ordinal) && --ExpireAt == 0)
                    command.CommandText = command.CommandText.Replace("pg_catalog.clock_timestamp()",
                        "(pg_catalog.clock_timestamp() + interval '2 days')", StringComparison.Ordinal);
                return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
            }

            public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
                CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
            {
                if (RollbackPair && command.CommandText.Contains("INSERT INTO cp6_wms_iqc_v1.deliveries", StringComparison.Ordinal)
                    && Remaining == 2) await command.Transaction!.SaveAsync("before_pair", cancellationToken);
                if (Remaining > 0 && command.CommandText.Contains("INSERT INTO cp6_wms_iqc_v1.deliveries",
                        StringComparison.Ordinal) && --Remaining == 0 && !RollbackPair)
                    throw new IOException("隔离探针拒绝第二路信封");
                if (RollbackPair && Remaining == 0 && command.CommandText.Contains("INSERT INTO cp6_main_owner_v1.operations",
                        StringComparison.Ordinal))
                {
                    await command.Transaction!.RollbackAsync("before_pair", cancellationToken);
                    RollbackPair = false;
                }
                return result;
            }
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0914_H1_H3_concurrent_activation_and_second_leg_rollback()
        {
            var abort = new AbortSecondLeg();
            await using var f = await CycleSource(null, abort);
            var approval = await ApprovedCycleList(f);
            await using var peer = PeerContext(f);
            var writer = ReassessmentPeer(f, peer, false);
            var first = Guid.NewGuid();
            var other = Guid.NewGuid();
            abort.ExpireAt = 1;
            Assert.Equal("IQC_CYCLE_EXPIRED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                () => Activate(f, approval, first))).Message);
            var activated = await Task.WhenAll(Activate(f, approval, first), Activate(f, approval, other, writer));
            Assert.Equal(activated[0].TaskId, activated[1].TaskId);
            var id = activated[0].TaskId!.Value;
            var db = f.Purchase.H.Db;
            Assert.Equal(2, await db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM cp6_wms_iqc_v1.tasks WHERE part_id={f.Task.Part}
                """).SingleAsync());
            var current = await StartCycle(f, id);
            await SubmitCycle(current);
            var retained = (await f.Author.ReadAsync(id, default)).Snapshot.SlotEntries.Single(s => s.Slot.MemberRange!.From == "90");
            Assert.Equal("PASS", retained.Head!.Evaluation);
            Assert.Equal("FAIL", retained.History[0].Evaluation);
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Freeze(current, split:
                [P80[0],new("40","91","ACCEPTED"),new("91","100","REJECTED")]));
            var approved = await Approve(current, await Freeze(current, split: P80));
            var previous = await RegistrationCounts(f.Purchase.H);
            var key = Guid.NewGuid();
            abort.Remaining = 2;
            await Assert.ThrowsAsync<IOException>(() => Decide(current, approved, key));
            Assert.Equal(0, abort.Remaining);
            Assert.Equal(previous, await RegistrationCounts(f.Purchase.H));
            Assert.Equal("APPROVED", (await f.Author.DispositionAsync(id, default)).State);
            Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                () => f.Reviewer.QueryAsync(key, default))).Status);
            Assert.Equal(id, (await f.Author.QueryAsync(other, default)).TaskId);
            Task<int> Count() => db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM cp6_wms_iqc_v1.deliveries WHERE task_id={id}
                """).SingleAsync();
            Assert.Equal(0, await Count());
            abort.RollbackPair = true;
            abort.Remaining = 2;
            Assert.Equal("IQC_ORIGINAL_UNPROVEN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                () => Decide(current, approved, key))).Message);
            Assert.False(abort.RollbackPair);
            Assert.Equal(0, await Count());
            abort.ExpireAt = 3;
            Assert.Equal("IQC_CYCLE_EXPIRED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                () => Decide(current, approved, key))).Message);
            Assert.Equal(0, await Count());
            await Decide(current, approved, key);
            Assert.Equal(2, await Count());
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0914_migration_H2_H4_preserves_originals_and_group_only_access()
        {
            await using var f = await CycleSource("20261229100000_IpqcObservationV1");
            var approval = await ApprovedCycleList(f);
            var db = f.Purchase.H.Db;
            await db.Database.OpenConnectionAsync();
            var conn = (NpgsqlConnection)db.Database.GetDbConnection();
            async Task Sql(string statement)
            {
                await using var cmd = new NpgsqlCommand(statement, conn);
                await cmd.ExecuteNonQueryAsync();
            }
            Task<string[]> Originals() => db.Database.SqlQueryRaw<string>("""
                SELECT digest AS "Value" FROM (
                    SELECT md5(to_jsonb(t)::text) digest FROM cp6_wms_iqc_v1.tasks t
                    UNION ALL SELECT md5(to_jsonb(t)::text) FROM cp6_wms_iqc_v1.observation_events t
                    UNION ALL SELECT md5(to_jsonb(t)::text) FROM cp6_wms_iqc_v1.dispositions t
                    UNION ALL SELECT md5(to_jsonb(t)::text) FROM cp6_wms_iqc_v1.deliveries t
                    UNION ALL SELECT md5(to_jsonb(t)::text) FROM cp6_wms_iqc_v1.reassessments t
                    UNION ALL SELECT md5(to_jsonb(t)::text) FROM cp6_quality_policy_v1.family_cuts t
                ) originals ORDER BY digest
                """).ToArrayAsync();
            var before = await Originals();
            Assert.True(before.Length > 300);
            var suffix = Guid.NewGuid().ToString("N")[..12];
            var group = "iqcc_group_" + suffix;
            var member = "iqcc_member_" + suffix;
            // 只在隔离库配置跨域依赖。成员无直接对象授权。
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
                GRANT INSERT ON {string.Join(",",StockProfileRegistryV1.PostingTables)} TO {group};
                GRANT INSERT ON cp6_main_owner_v1.operations,cp6_inbound_receipt_v1.source_roots,
                    cp6_quality_policy_v1.family_cuts,cp6_quality_policy_v1.family_outbox,
                    cp6_wms_iqc_v1.tasks,cp6_wms_iqc_v1.observation_events,cp6_wms_iqc_v1.dispositions,
                    cp6_wms_iqc_v1.deliveries TO {group};
                """);
            await db.GetService<IMigrator>().MigrateAsync();
            Assert.Empty(await db.Database.GetPendingMigrationsAsync());
            Assert.Equal(before, await Originals());
            Assert.Equal(0, await db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                WHERE c.relnamespace='cp6_wms_iqc_v1'::regnamespace AND (a.grantee=0 OR a.grantee=to_regrole({member}))
                """).SingleAsync());
            var key = Guid.NewGuid();
            var controller = new QcInspectionController(null!) { ControllerContext = new() { HttpContext = new DefaultHttpContext() } };
            async Task<byte[]> Denied(Task<IActionResult> call)
            {
                var result = Assert.IsType<NotFoundObjectResult>(await call);
                Assert.Equal(404, result.StatusCode);
                return JsonSerializer.SerializeToUtf8Bytes(result.Value);
            }
            var missing = await Denied(controller.ReadPurchaseOperation(f.Author, Guid.NewGuid(), default));
            Assert.Equal(missing, await Denied(controller.ReadReassessment(f.Author, f.Task.Id, 999, default)));
            controller.Request.Headers["Idempotency-Key"] = "AAAAAAAA-AAAA-AAAA-AAAA-AAAAAAAAAAAA";
            controller.Request.Headers.IfMatch = approval.Etag;
            var input = JsonSerializer.SerializeToElement(new { revision = approval.Revision, contentDigest = approval.ContentDigest });
            var bad = Assert.IsType<ObjectResult>(await controller.ActivateCycle(f.Author, f.Task.Id, input, default));
            Assert.Equal(400, bad.StatusCode);
            Assert.Equal("no-store", controller.Response.Headers.CacheControl.ToString());
            controller.Request.Headers["Idempotency-Key"] = key.ToString("D");
            try
            {
                await Sql($"SET ROLE {member}");
                var result = Assert.IsType<OkObjectResult>(await controller.ActivateCycle(f.Author, f.Task.Id, input, default));
                var activated = Assert.IsType<IqcTaskReceiptV1>(result.Value);
                var id = activated.TaskId!.Value;
                var current = await StartCycle(f, id);
                await SubmitCycle(current);
                var decision = await Decide(current, await Approve(current, await Freeze(current, split: P80)));
                Assert.Equal(activated, await f.Author.QueryAsync(key, default));
                Assert.Equal(missing, await Denied(controller.ReadDispositionDelivery(f.Author, id, Guid.NewGuid(), default)));
                await Sql($"RESET ROLE; REVOKE {group} FROM {member}; SET ROLE {member}");
                Assert.Equal(missing, await Denied(controller.ReadPurchaseOperation(f.Author, key, default)));
                Assert.Equal(missing, await Denied(controller.ReadDispositionDelivery(f.Author, id, decision.Disposition!.StockKey!.Value, default)));
                await Sql("RESET ROLE");
                f.Evidence.HideDisposition = true;
                Assert.Equal(missing, await Denied(controller.ReadPurchaseOperation(f.Author, key, default)));
                Assert.Equal(missing, await Denied(controller.ReadDispositionScopeProof(f.Author, id,
                    decision.Disposition.DecisionId!.Value, default)));
                f.Evidence.HideDisposition = false;
                // 另一个有效租户必须有自己的主体和读权。不能把原租户身份带到另一个租户上下文。
                await using var other = await fixtures.SeedForDatabase(db.Database.GetDbConnection().Database);
                await EngineeringAction(other, "wms-qc-inspection", "query");
                var foreign = ReassessmentPeer(f with { Purchase = f.Purchase with { H = other } }, other.Db, false);
                Assert.NotEqual(f.Purchase.H.Tenant, other.Tenant);
                Assert.Null(await new IqcInspectionStoreV1(other.Db, ScopeEnvironment).TaskAsync(id, default));
                Assert.Equal(missing, await Denied(controller.ReadPurchaseOperation(foreign, key, default)));
                Assert.Equal(missing, await Denied(controller.ReadPurchaseTask(foreign, id, default)));
                Assert.Equal(missing, await Denied(controller.ReadDispositionScopeProof(foreign, id,
                    decision.Disposition.DecisionId!.Value, default)));
            }
            finally { await Sql("RESET ROLE"); }
        }
    }
}
