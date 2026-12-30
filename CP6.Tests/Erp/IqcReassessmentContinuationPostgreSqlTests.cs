using System.Data;
using System.Data.Common;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using CP6.WebApi.Controllers.Wms;
using Microsoft.AspNetCore.Http;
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
        public Task Wp0915_A_registered_C_finishes_after_D_and_recovers_both_legs() => ContinueFirstInspection(true);

        [CurrentPermissionPostgresFact]
        public Task Wp0915_A_partly_measured_C_arrives_before_reassessed_D() => ContinueFirstInspection(false);

        private async Task<(DecisionFixture C, DecisionFixture D)> FirstInspectionPair(bool defer, params IInterceptor[] probes)
        {
            var leaves = await SubmitMeasuredBatch(await server.CreateIsolatedDatabaseAsync(), "100", true,
                (h, owner) => new StockIqcResultSourceV1(h.Db, owner, ScopeFence(h)), null, probes, "40",
                currentMove: true, policyMinimum: "30", deferFirstPart: defer);
            var c = leaves.Single(f => f.Task.BaseSlots.Length == 40);
            var d = leaves.Single(f => f.Task.BaseSlots.Length == 60);
            await EnableCommercial(c);
            await Decide(d, await Approve(d, await Freeze(d, split:
                [new("0","59","ACCEPTED"), new("59","60","REJECTED")])));
            Assert.Null((await c.Author.DispositionAsync(c.Task.Id, default)).LastDecision);
            return (c, d);
        }

        private static Task VoidD(DecisionFixture d) =>
            ApplyLeafVoid(d, 1, [new("0","20"), new("30","60")], [new("20","30")]);

        [CurrentPermissionPostgresFact]
        public Task Wp0915_B_open_retest_survives_D_void_and_both_parts_apply() => ContinueRetest(true);

        [CurrentPermissionPostgresFact]
        public Task Wp0915_B_retest_after_D_void_stops_when_C_changes() => ContinueRetest(false);

        private async Task ContinueRetest(bool openedBeforeVoid)
        {
            var (c, d) = await FirstInspectionPair(false);
            await using var purchase = c.Purchase;
            var id = c.Task.Id;
            var doc = c.Professional.Document.Reference;
            var gr = Acceptance(c);
            await gr.IngestAsync(await GrNotice(d), default);
            if (!openedBeforeVoid) await VoidD(d);
            var view = await c.Reviewer.ReadAsync(id, default);
            var failed = BasisSlot(view, "39").Head!;
            Assert.Equal("FAIL", failed.Evaluation);
            await c.Reviewer.ActivateEpisodeAsync(Guid.NewGuid(), id, view.Etag,
                new(failed.SlotId, view.Snapshot.Digest, doc), default);
            if (openedBeforeVoid) await VoidD(d);

            view = await c.Author.ReadAsync(id, default);
            var episode = Assert.Single(view.Snapshot.Episodes);
            Assert.Equal(failed.Reference, episode.OriginalHead);
            var slots = view.Snapshot.SlotEntries.Where(e => e.Slot.EpisodeId == episode.Id).ToArray();
            Assert.Equal(2, slots.Length);
            await c.Author.MeasureBatchAsync(Guid.NewGuid(), id, view.Etag, new(slots.Select(e => failed.Original with
            {
                SlotId = e.Slot.Id, SampleId = e.Sample!.Id, Value = "MATCH", ObservedAt = DateTimeOffset.UtcNow
            }).ToArray()), default);
            foreach (var slot in slots)
            {
                view = await c.Reviewer.ReadAsync(id, default);
                var head = view.Snapshot.SlotEntries.Single(e => e.Slot.Id == slot.Slot.Id).Head!;
                await c.Reviewer.ReviewAsync(Guid.NewGuid(), id, view.Etag,
                    new(slot.Slot.Id, head.Reference, "VERIFIED", "逐槽复核首检复测"), default);
            }
            view = await c.Reviewer.ReadAsync(id, default);
            Assert.Equal("INCONCLUSIVE", view.Snapshot.State);
            await c.Reviewer.RuleEpisodeAsync(Guid.NewGuid(), id, view.Etag,
                new(episode.Id, view.Snapshot.Digest, doc, null), default);
            view = await c.Author.ReadAsync(id, default);
            Assert.Equal("ACCEPTABLE", Assert.Single(view.Snapshot.Rulings).Outcome);
            Assert.Equal(failed.Reference, BasisSlot(view, "39").Head!.Reference);
            if (!openedBeforeVoid)
            {
                // 本批别段变动后，未开组的槽和已有完整证据的复测组都不能再写。
                await ApplyLeafVoid(c, 2, [new("0","10"), new("15","40")], [new("10","15")]);
                var other = BasisSlot(view, "38").Slot.Id;
                Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                    c.Reviewer.ActivateEpisodeAsync(Guid.NewGuid(), id, view.Etag,
                        new(other, view.Snapshot.Digest, doc), default))).Status);
                Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                    c.Reviewer.RuleEpisodeAsync(Guid.NewGuid(), id, view.Etag,
                        new(episode.Id, view.Snapshot.Digest, doc, null), default))).Status);
                Assert.Equal(view.Snapshot.Digest, (await c.Author.ReadAsync(id, default)).Snapshot.Digest);
                Assert.Equal(0, await FirstLegs(c));
                return;
            }

            await SubmitCycle(c);
            var approved = await Approve(c, await Freeze(c, split: [new("0","40","ACCEPTED")]));
            Assert.Equal("FULL_SNAPSHOT", approved.Packet!.Kind);
            await Decide(c, approved);
            var decision = (await c.Author.DispositionAsync(id, default)).LastDecision!;
            Assert.Equal(2, await FirstLegs(c));
            var stock = await c.Author.DeliveryAsync(id, decision.StockKey, default);
            Assert.Equal(("STOCK", decision.Reference.Id), (stock.Leg, stock.DecisionId));
            var first = await GrNotice(c);
            Assert.Equal(decision.GrKey, first.OriginalId);
            await gr.IngestAsync(first, default);
            var next = await SignStockCycle(d,
                [new("0","20","ACCEPTED"), new("30","59","ACCEPTED"), new("59","60","REJECTED")]);
            await gr.IngestAsync(await GrNotice(next), default);
            var receipt = c.Task.Receipt;
            var ready = await gr.ReadAsync(receipt, default);
            Assert.Equal("READY", ready.Commercial);
            await gr.ApplyAsync(receipt, Guid.NewGuid(), ready.Tag, new(ready.Heads), default);
            var lines = (await gr.SupplyAsync(receipt, default)).Fact!.Lines;
            Assert.Equal("40.00000000", lines.Single(l => l.PartId == c.Task.Part).Accepted);
            Assert.Equal("49.00000000", lines.Single(l => l.PartId == d.Task.Part).Accepted);
            Assert.Equal("89.000000", (await gr.ReadAsync(receipt, default)).PoAccepted);
        }

        private async Task ContinueFirstInspection(bool dFirst)
        {
            var abort = new AbortSecondLeg();
            var (c, d) = await FirstInspectionPair(true, abort);
            await using var purchase = c.Purchase;
            var id = c.Task.Id;
            var receipt = c.Task.Receipt;
            var gr = Acceptance(c);
            await gr.IngestAsync(await GrNotice(d), default);
            var slots = c.Task.BaseSlots;
            var original = IqcEvidenceV1.Digest(c.Task);
            Assert.Equal("CREATED", (await c.Author.ReadAsync(id, default)).ExecutionState);
            if (!dFirst)
            {
                await StartCycle(c, id);
                await MeasureFirstPart(c, slots[..20], false);
            }
            var prior = (await c.Author.ReadAsync(id, default)).Snapshot;
            await VoidD(d);
            var next = await SignStockCycle(d,
                [new("0","20","ACCEPTED"), new("30","59","ACCEPTED"), new("59","60","REJECTED")]);
            var changed = await GrNotice(next);
            if (dFirst) await gr.IngestAsync(changed, default);
            await RequireIncomplete();
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => c.Author.RegisterAsync(Guid.NewGuid(),
                new(receipt, c.Task.Part, c.Task.Source, c.Task.ScopeTag), default));

            if (dFirst) await StartCycle(c, id);
            await MeasureFirstPart(c, dFirst ? slots : slots[20..], true);
            var measured = await c.Author.ReadAsync(id, default);
            foreach (var entry in prior.SlotEntries.Where(s => s.Head != null))
            {
                var retained = measured.Snapshot.SlotEntries.Single(s => s.Slot.Id == entry.Slot.Id);
                Assert.Equal(entry.Sample, retained.Sample);
                Assert.Equal(entry.Head!.Reference, retained.Head!.Reference);
            }
            foreach (var entry in measured.Snapshot.SlotEntries)
            {
                var input = new IqcReviewInputV1(entry.Slot.Id, entry.Head!.Reference, "VERIFIED", "独立复核首检");
                var tag = (await c.Author.ReadAsync(id, default)).Etag;
                if (entry == measured.Snapshot.SlotEntries[0])
                    Assert.Equal("SEGREGATION_VIOLATION", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                        c.Author.ReviewAsync(Guid.NewGuid(), id, tag, input, default))).Message);
                await c.Reviewer.ReviewAsync(Guid.NewGuid(), id, tag, input, default);
            }
            await SubmitCycle(c);
            var approved = await Approve(c, await Freeze(c));
            Assert.Equal(("FULL_SNAPSHOT", c.Task.ScopeTag, original),
                (approved.Packet!.Kind, approved.Packet.ScopeTag, approved.Packet.BasisDigest));
            var send = Guid.NewGuid();
            if (dFirst)
            {
                abort.Remaining = 2;
                await Assert.ThrowsAsync<IOException>(() => Decide(c, approved, send));
                Assert.Equal(0, await FirstLegs(c));
                abort.RollbackPair = true;
                abort.Remaining = 2;
                Assert.Equal("IQC_ORIGINAL_UNPROVEN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                    Decide(c, approved, send))).Message);
                Assert.Equal(0, await FirstLegs(c));
                Assert.Equal("APPROVED", (await c.Author.DispositionAsync(id, default)).State);
                c.Commit.Aborts.Enqueue("40001");
                c.Commit.Aborts.Enqueue("40P01");
                c.Commit.Armed = true;
                Assert.Equal("IQC_OUTCOME_UNKNOWN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                    Decide(c, approved, send))).Message);
                Assert.Equal(2, c.Commit.Aborted);
            }
            else await Decide(c, approved, send);
            var saved = await c.Reviewer.QueryAsync(send, default);
            Assert.Equal(id, saved.TaskId);
            Assert.Equal(2, await FirstLegs(c));
            var decision = (await c.Author.DispositionAsync(id, default)).LastDecision!;
            Assert.Equal(1, decision.Sequence);
            Assert.Null(decision.Previous);
            Assert.Equal(Split, decision.Partition);
            var stock = await c.Author.DeliveryAsync(id, decision.StockKey, default);
            Assert.Equal(("STOCK", decision.Reference.Id), (stock.Leg, stock.DecisionId));
            var first = await GrNotice(c);
            Assert.Equal(decision.GrKey, first.OriginalId);
            await gr.IngestAsync(first, default);
            if (!dFirst)
            {
                await RequireIncomplete();
                await gr.IngestAsync(changed, default);
            }
            var ready = await gr.ReadAsync(receipt, default);
            Assert.Equal("READY", ready.Commercial);
            await gr.ApplyAsync(receipt, Guid.NewGuid(), ready.Tag, new(ready.Heads), default);
            var fact = (await gr.SupplyAsync(receipt, default)).Fact!;
            Assert.Equal(2, fact.Lines.Length);
            foreach (var (part, message, quantity) in new[] { (c, first, "39.00000000"), (next, changed, "49.00000000") })
            {
                var line = fact.Lines.Single(l => l.PartId == part.Task.Part);
                Assert.Equal((part.Task.Id, message.OriginalId, quantity), (line.Source!.TaskId, line.Source.OriginalId, line.Accepted));
            }
            Assert.Equal("88.000000", (await gr.ReadAsync(receipt, default)).PoAccepted);
            Assert.Equal(original, await purchase.H.Db.Database.SqlQuery<string>($"""
                SELECT digest AS "Value" FROM cp6_wms_iqc_v1.tasks WHERE part_id={c.Task.Part}
                """).SingleAsync());
            // 已签发的首检不能借未签入口重写。
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Freeze(c));

            async Task RequireIncomplete()
            {
                var incomplete = await gr.ReadAsync(receipt, default);
                Assert.NotEqual("READY", incomplete.Commercial);
                await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                    gr.ApplyAsync(receipt, Guid.NewGuid(), incomplete.Tag, new(incomplete.Heads), default));
                Assert.Null((await gr.SupplyAsync(receipt, default)).Fact);
                Assert.Equal(0, await AcceptanceCommands(c));
            }
        }

        private static async Task MeasureFirstPart(DecisionFixture f, IqcSlotV1[] slots, bool probe)
        {
            var id = f.Task.Id;
            var doc = f.Professional.Document.Reference;
            var view = await f.Author.ReadAsync(id, default);
            foreach (var slot in slots)
            {
                await f.Author.SampleAsync(Guid.NewGuid(), id, view.Etag, new(slot.Id, DateTimeOffset.UtcNow, doc, doc, null), default);
                view = await f.Author.ReadAsync(id, default);
            }
            var items = slots.Select(slot => new IqcMeasurementInputV1(slot.Id,
                view.Snapshot.SlotEntries.Single(s => s.Slot.Id == slot.Id).Sample!.Id, 0, null, null,
                DateTimeOffset.UtcNow, doc, doc, doc, [], "CATEGORICAL", slot.MemberRange!.From == "39" ? "MISMATCH" : "MATCH",
                null, null, null)).ToArray();
            await f.Author.MeasureAsync(Guid.NewGuid(), id, view.Etag, items[0], default);
            view = await f.Author.ReadAsync(id, default);
            if (probe)
                Assert.Equal("SLOT_ALREADY_OBSERVED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                    f.Author.MeasureAsync(Guid.NewGuid(), id, view.Etag, items[0], default))).Message);
            await f.Author.MeasureBatchAsync(Guid.NewGuid(), id, view.Etag, new(items[1..]), default);
        }

        private static Task<int> FirstLegs(DecisionFixture f) => f.Purchase.H.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_wms_iqc_v1.deliveries WHERE task_id={f.Task.Id}
            """).SingleAsync();

        [CurrentPermissionPostgresFact]
        public async Task Wp0915_A_review_freeze_and_approval_survive_only_proven_sibling_changes()
        {
            var probe = new MissingSiblingChange();
            var (c, d) = await FirstInspectionPair(false, probe);
            await using var purchase = c.Purchase;
            var h = purchase.H;
            var db = h.Db;
            var id = c.Task.Id;
            var digest = (await c.Author.ReadAsync(id, default)).Submission!.Digest;
            await VoidD(d);
            var proofs = purchase.Professional.VerifiedCorrections;
            var first = proofs.Single();
            await CurrentSnapshot();
            var frozen = await Freeze(c);
            await ApplyLeafVoid(d, 2, [new("0","20"),new("35","60")], [new("20","30"),new("30","35")]);
            var approved = await Approve(c, frozen);
            await ApplyLeafVoid(d, 3, [new("0","20"),new("35","50"),new("55","60")], [new("20","35"),new("50","55")]);
            var send = Guid.NewGuid();
            Task<IqcTaskReceiptV1> Send() => Decide(c, approved, send);
            var other = approved with { Etag = approved.Etag.Replace(id.ToString("D"), d.Task.Id.ToString("D"), StringComparison.Ordinal) };
            Assert.Equal(412, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Decide(c, other))).Status);
            probe.HideMiddle = true;
            Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(Send)).Status);
            Assert.True(probe.Hits > 0);
            probe.HideMiddle = false;
            Assert.True(proofs.Remove(first.Key));
            Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(Send)).Status);
            proofs.Add(first.Key, first.Value);
            var basis = purchase.Professional.IqcEvidence!;
            purchase.Professional.IqcEvidence = b => basis(b) with { Mapping = basis(b).Mapping with { PartKey = d.Task.Part.ToString("D") } };
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(Send);
            purchase.Professional.IqcEvidence = basis;
            c.Evidence.ChangeFinalOnce = true;
            Assert.Equal("IQC_PROGRAM_CHANGED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(Send)).Message);
            c.Evidence.RevokedAction = "DECIDE";
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(Send);
            c.Evidence.RevokedAction = null;
            Assert.Equal(0, await FirstLegs(c));
            Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => c.Reviewer.QueryAsync(send, default))).Status);
            Assert.Equal(approved.Etag, (await c.Author.DispositionAsync(id, default)).Etag);
            await CheckFirstMember(c, send, Send);

            async Task CurrentSnapshot()
            {
                await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
                var lease = await ScopeFence(h).AcquireAsync(default);
                var reader = await Read(h, c.Authority);
                var held = await c.Author.HoldCurrentSnapshotWithinOwnerAsync(db, reader, lease, id, digest, default);
                Assert.Equal(digest, held.Snapshot.Digest);
                await tx.CreateSavepointAsync("before");
                await tx.CreateSavepointAsync("sibling");
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO cp6_pur_gr_v1.facts(tenant_id,root_id,kind,revision,original)
                    SELECT tenant_id,root_id,kind,revision+1,original FROM cp6_pur_gr_v1.facts
                    WHERE tenant_id={h.Tenant} AND root_id={c.Task.Receipt} AND kind='VOID' AND revision=2
                    """);
                Task Final() => c.Authority.ValidateFinalAuthorityAsync(reader, h.User, default);
                await Assert.ThrowsAsync<OrderPriceCorrectionException>(Final);
                await tx.ReleaseSavepointAsync("sibling");
                await Assert.ThrowsAsync<OrderPriceCorrectionException>(Final);
                await tx.RollbackToSavepointAsync("before");
                await Final();
                await tx.RollbackAsync();

                await using var clean = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
                var nextLease = await ScopeFence(h).AcquireAsync(default);
                var nextReader = await Read(h, c.Authority);
                var current = await c.Author.HoldCurrentSnapshotWithinOwnerAsync(db, nextReader, nextLease, id, digest, default);
                Assert.Equal(held.TaskRevision, current.TaskRevision);
                await c.Authority.ValidateFinalAuthorityAsync(nextReader, h.User, default);
                await clean.CommitAsync();
            }
        }

        private sealed class MissingSiblingChange : DbCommandInterceptor
        {
            internal bool HideMiddle;
            internal int Hits;
            public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
                CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
            {
                if (HideMiddle && command.CommandText.Contains("FROM cp6_pur_gr_v1.committed_facts(", StringComparison.Ordinal))
                {
                    command.CommandText = command.CommandText.Replace("ORDER BY revision",
                        "WHERE kind <> 'VOID' OR revision <> 3 ORDER BY revision", StringComparison.Ordinal);
                    Hits++;
                }
                return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
            }
        }

        private async Task CheckFirstMember(DecisionFixture c, Guid send, Func<Task<IqcTaskReceiptV1>> decide)
        {
            var db = c.Purchase.H.Db;
            await db.Database.OpenConnectionAsync();
            var suffix = Guid.NewGuid().ToString("N")[..12];
            var group = "iqc_first_group_" + suffix;
            var member = "iqc_first_member_" + suffix;
            async Task Sql(string sql)
            {
                await using var command = new NpgsqlCommand(sql, (NpgsqlConnection)db.Database.GetDbConnection());
                await command.ExecuteNonQueryAsync();
            }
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
                GRANT INSERT ON {string.Join(",", StockProfileRegistryV1.PostingTables)} TO {group};
                GRANT INSERT ON cp6_main_owner_v1.operations,cp6_inbound_receipt_v1.source_roots,
                    cp6_quality_policy_v1.family_cuts,cp6_quality_policy_v1.family_outbox,
                    cp6_wms_iqc_v1.observation_events,cp6_wms_iqc_v1.dispositions,cp6_wms_iqc_v1.deliveries TO {group};
                """);
            var controller = new QcInspectionController(null!) { ControllerContext = new() { HttpContext = new DefaultHttpContext() } };
            async Task<byte[]> Hidden(Task<IActionResult> action)
            {
                var response = Assert.IsType<NotFoundObjectResult>(await action);
                Assert.Equal(404, response.StatusCode);
                return JsonSerializer.SerializeToUtf8Bytes(response.Value);
            }
            var id = c.Task.Id;
            try
            {
                await Sql($"SET ROLE {member}");
                var issued = await decide();
                Assert.Equal(issued, await c.Reviewer.QueryAsync(send, default));
                var stock = issued.Disposition!.StockKey!.Value;
                var missing = await Hidden(controller.ReadPurchaseOperation(c.Reviewer, Guid.NewGuid(), default));
                Assert.Equal(missing, await Hidden(controller.ReadDispositionDelivery(c.Author, id, Guid.NewGuid(), default)));
                await Sql($"RESET ROLE; REVOKE {group} FROM {member}; SET ROLE {member}");
                Assert.Equal(missing, await Hidden(controller.ReadPurchaseOperation(c.Reviewer, send, default)));
                Assert.Equal(missing, await Hidden(controller.ReadDispositionDelivery(c.Author, id, stock, default)));
                await Sql("RESET ROLE");
                await using var other = await fixtures.SeedForDatabase(db.Database.GetDbConnection().Database);
                await EngineeringAction(other, "wms-qc-inspection", "query");
                var foreign = ReassessmentPeer(c with { Purchase = c.Purchase with { H = other } }, other.Db, false);
                Assert.NotEqual(c.Purchase.H.Tenant, other.Tenant);
                Assert.Equal(missing, await Hidden(controller.ReadPurchaseTask(foreign, id, default)));
                Assert.Equal(missing, await Hidden(controller.ReadDispositionDelivery(foreign, id, stock, default)));
            }
            finally { await Sql("RESET ROLE"); }
        }

        [CurrentPermissionPostgresFact]
        public Task Wp0915_A_own_void_wins_and_blocks_unissued_C() => FirstInspectionRace(true);

        [CurrentPermissionPostgresFact]
        public Task Wp0915_A_C_decision_wins_and_own_void_preserves_impact() => FirstInspectionRace(false);

        private async Task FirstInspectionRace(bool voidFirst)
        {
            var barrier = new CycleRace();
            var (c, d) = await FirstInspectionPair(false, barrier);
            await using var p = c.Purchase;
            var id = c.Task.Id;
            var approved = await Approve(c, await Freeze(c));
            await VoidD(d);
            var db = p.H.Db;
            await using var peer = PeerContext(c);
            await peer.Database.OpenConnectionAsync();
            await db.Database.OpenConnectionAsync();
            var (_, _, otherGr) = Owners(p.H with { Db = peer }, peer, p.Catalog, p.Professional);
            var reviewer = ReassessmentPeer(c, peer, true);
            var tag = (await p.Gr.ReadReceiptAsync(c.Task.Receipt, default)).ScopeTag;
            var correction = IssueLeafVoid(c, 2, [new("0","10"),new("15","40")], [new("10","15")]);
            Task Correct(GoodsReceiptProviderV1 gr) =>
                gr.ApplyVoidAsync(Guid.NewGuid(), c.Task.Receipt, tag, new(correction), default);
            var send = Guid.NewGuid();
            barrier.Contender = ((NpgsqlConnection)peer.Database.GetDbConnection()).ProcessID;
            Assert.NotEqual(((NpgsqlConnection)db.Database.GetDbConnection()).ProcessID, barrier.Contender);
            var first = voidFirst ? Correct(p.Gr) : Decide(c, approved, send);
            await Task.WhenAny(first, barrier.Held.Task).WaitAsync(TimeSpan.FromSeconds(30));
            if (first.IsCompleted) await first;
            Assert.True(barrier.Held.Task.IsCompleted);
            var second = voidFirst
                ? Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Decide(c with { Reviewer = reviewer }, approved, send))
                : Correct(otherGr);
            await Task.WhenAll(first, second);
            var reopened = await c.Author.DispositionAsync(id, default);
            Assert.Equal("REOPEN", reopened.State);
            Assert.Null(reopened.CurrentDisposition);
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Decide(c, approved));
            Assert.Equal(voidFirst ? 0 : 2, await FirstLegs(c));
            Assert.Equal(voidFirst ? 0 : 1, reopened.Impacts);
            if (voidFirst)
            {
                Assert.Null(reopened.LastDecision);
                Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                    c.Reviewer.QueryAsync(send, default))).Status);
            }
            else
            {
                Assert.Equal(1, reopened.LastDecision!.Sequence);
                Assert.Equal(reopened.LastDecision.Reference.Id,
                    (await c.Reviewer.QueryAsync(send, default)).Disposition!.DecisionId);
            }
        }
    }
}
