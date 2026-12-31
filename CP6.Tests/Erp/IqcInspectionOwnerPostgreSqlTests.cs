using System.Data;
using System.Data.Common;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    public sealed partial class PurchaseReceiptAdmissionPostgreSqlTests
    {
        [CurrentPermissionPostgresFact]
        public async Task Wp0903_Original_key_recovers_actual_40_and_corrected_snapshot_keeps_every_slot_and_fail()
        {
            var commit = new IqcLostCommitReply();
            QualityFixture professional = null!;
            await using var purchase = await CreatePurchaseWithProfessional(false, async h =>
            {
                professional = await fixtures.QualitySetup(h);
            }, commit);
            var h = purchase.H;
            foreach (var action in new[] { "query", "add", "edit", "judge", "cancel" })
                await EngineeringAction(h, "wms-qc-inspection", action);
            var policy = await PrepareIqcPolicy(h, professional);
            purchase.Professional.IqcEvidence = policy.FreezeLeaf;
            await ActivateIqcPolicy(h, professional, policy, purchase.Gr);
            var readerOwner = IqcAuthority(h);
            var scope = ScopeFence(h);
            var receipt = purchase.Receipt;
            var part = Assert.Single(receipt.Parts);
            Assert.Equal("READY", (await purchase.Inbound.PreparePurchaseAsync(receipt.Id, purchase.Permit, receipt.ScopeTag, default)).Status);
            Assert.Equal("POSTED", (await purchase.Inbound.PostPurchaseAsync(receipt.Id, purchase.Permit, default)).Status);

            GoodsReceiptPolicyLeafV1 original;
            await using (var priorTransaction = await h.Db.Database.BeginTransactionAsync(IsolationLevel.Serializable))
            {
                await AuthenticationCompletionGateV1.AcquireAsync(h.Db, default);
                original = (await purchase.Gr.HoldActualQualityBasisWithinOwnerAsync(await Read(h, readerOwner), ScopeEnvironment,
                    receipt.Id, part.Id, default))!;
                await priorTransaction.RollbackAsync();
            }
            var family = new IqcFamilyEvidence(h, original.Population.Source, RegisterEmpty(original.Mapping, professional.Document.Reference))
                { AdditionalReader = professional.First };
            var qap = IqcPolicyOwner(h, professional, purchase.Gr, family, new IqcQualityResultReaderV1(h.Db, readerOwner));
            await QualityNative(h, (access, ct) => qap.CommitFamilyControlAsync(h.Db, access, family.Owner, family.Registration, ct));
            var simulation = new SimulatedIqcObservations(h, professional.Document.Reference);
            var iqc = new IqcInspectionOwnerV1(h.Db, readerOwner, scope, purchase.Gr, purchase.Inbound, qap, simulation);
            var sources = await iqc.DiscoverAsync(new("SIM-GR-SITE", null, null), default);
            var candidate = Assert.Single(sources.Items);
            Assert.Null((await iqc.ReadCandidateAsync(candidate.Site, receipt.Id, part.Id, default)).TaskId);
            var source = candidate.Part.Source;
            var request = new IqcRegistrationV1(receipt.Id, part.Id, source with
            {
                DocumentId = source.DocumentId.ToUpperInvariant(),
                LineId = source.LineId.ToUpperInvariant()
            }, candidate.ScopeTag);
            var registration = Guid.NewGuid();
            var beforeAbort = await RegistrationCounts(h);
            simulation.ChangeFinalOnce = true;
            var rollback = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => iqc.RegisterAsync(registration, request, default));
            Assert.True((409, "IQC_PROGRAM_CHANGED") == (rollback.Status, rollback.Message), rollback.ToString());
            Assert.Equal(beforeAbort, await RegistrationCounts(h));
            Assert.Equal(0, await h.Db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM cp6_wms_iqc_v1.tasks").SingleAsync());
            Assert.Equal(0, await h.Db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM cp6_quality_policy_v1.effect_uses").SingleAsync());
            commit.Aborts.Enqueue("40001");
            commit.Aborts.Enqueue("40P01");
            commit.Armed = true;
            var unknown = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => iqc.RegisterAsync(registration, request, default));
            Assert.True((503, "IQC_OUTCOME_UNKNOWN") == (unknown.Status, unknown.Message), unknown.ToString());
            Assert.False(commit.Armed);
            Assert.Equal(2, commit.Aborted);
            var originalReceipt = await iqc.QueryAsync(registration, default);
            Assert.Equal("CREATED", originalReceipt.State);
            var taskId = originalReceipt.TaskId!.Value;
            Assert.Equal(originalReceipt, await iqc.RegisterAsync(registration, request, default));
            var conflict = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                iqc.RegisterAsync(registration, request with { ScopeTag = "\"不同原文\"" }, default));
            Assert.Equal((409, "IQC_COMMAND_CONFLICT"), (conflict.Status, conflict.Message));
            var twin = await iqc.RegisterAsync(Guid.NewGuid(), request, default);
            Assert.Equal(taskId, twin.TaskId);
            var task = await iqc.ReadAsync(taskId, default);
            Assert.Equal(40m, InboundReceiptContractV1.Quantity(task.Quantity));
            Assert.Equal(40, task.Snapshot.TotalSlots);
            Assert.All(task.Snapshot.SlotEntries, slot => Assert.Null(slot.Head));
            await using (var staged = await h.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
            {
                var store = new IqcInspectionStoreV1(h.Db, ScopeEnvironment);
                var frozen = IqcInspectionStoreV1.Decode<IqcFrozenTaskV1>((await store.TaskAsync(taskId, default))!);
                await store.Append(taskId, h.User, Guid.NewGuid(), "SUBMIT", 2, new(Submission: task.Snapshot), default);
                var read = await store.Read(frozen, default);
                Assert.Equal(1, read.Revision);
                Assert.Null(read.Submission);
                await staged.RollbackAsync();
            }
            Assert.Equal(1, await h.Db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM cp6_wms_iqc_v1.tasks").SingleAsync());
            Assert.Equal(1, await h.Db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM cp6_quality_policy_v1.effect_uses").SingleAsync());

            Assert.Equal("CREATED", task.ExecutionState);
            var assignment = new IqcAssignmentInputV1(task.Revision, h.User, "隔离分派真实收货叶");
            var badAssignee = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                iqc.AssignAsync(Guid.NewGuid(), taskId, task.Etag, assignment with { Assignee = Guid.NewGuid() }, default));
            Assert.Equal((422, "IQC_ASSIGNEE_NOT_QUALIFIED"), (badAssignee.Status, badAssignee.Message));
            Assert.Equal(task.Etag, (await iqc.ReadAsync(taskId, default)).Etag);
            var assigned = await iqc.AssignAsync(Guid.NewGuid(), taskId, task.Etag, assignment, default);
            Assert.Equal("ASSIGNED", assigned.State);
            var conflictingAssignment = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                iqc.AssignAsync(Guid.NewGuid(), taskId, task.Etag, assignment, default));
            Assert.Equal((409, "IQC_TASK_STATE_CHANGED"), (conflictingAssignment.Status, conflictingAssignment.Message));
            task = await iqc.ReadAsync(taskId, default);
            var independentIqc = await IndependentReviewer(h, purchase, professional, family, simulation);
            var starting = new IqcTaskActionInputV1(task.Revision, "隔离确认冻结计划");
            var foreignStart = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                independentIqc.StartAsync(Guid.NewGuid(), taskId, task.Etag, starting, default));
            Assert.Equal((404, "NOT_FOUND_OR_NOT_VISIBLE"), (foreignStart.Status, foreignStart.Message));
            await iqc.StartAsync(Guid.NewGuid(), taskId, task.Etag, starting, default);
            task = await iqc.ReadAsync(taskId, default);
            Assert.Equal("IN_PROGRESS", task.ExecutionState);
            Assert.Equal(h.User, task.Assignee);

            var chosen = task.Snapshot.SlotEntries.First().Slot;
            var now = DateTimeOffset.UtcNow.AddSeconds(-1);
            var evidence = professional.Document.Reference;
            var wrongTarget = task.Etag.Replace(task.Id.ToString("D"), Guid.NewGuid().ToString("D"), StringComparison.Ordinal);
            var differentCode = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                iqc.SampleAsync(Guid.NewGuid(), taskId, wrongTarget, new(chosen.Id, now, evidence, evidence, null), default));
            Assert.Equal((412, "IQC_TASK_HEAD_CHANGED"), (differentCode.Status, differentCode.Message));
            await iqc.SampleAsync(Guid.NewGuid(), taskId, task.Etag, new(chosen.Id, now, evidence, evidence, "隔离样品"), default);
            task = await iqc.ReadAsync(taskId, default);
            var sampled = task.Snapshot.SlotEntries.Single(s => s.Slot.Id == chosen.Id);
            var observation = new IqcMeasurementInputV1(chosen.Id, sampled.Sample!.Id, 0, null, null, now, evidence,
                evidence, evidence, [], "CATEGORICAL", "MISMATCH", null, null, null);
            var secondSlot = task.Snapshot.SlotEntries.First(s => s.Slot.Id != chosen.Id).Slot;
            await iqc.SampleAsync(Guid.NewGuid(), taskId, task.Etag, new(secondSlot.Id, now, evidence, evidence, null), default);
            task = await iqc.ReadAsync(taskId, default);
            var otherSample = task.Snapshot.SlotEntries.Single(s => s.Slot.Id == secondSlot.Id).Sample!;
            var inputs = new[] { observation, observation with { SlotId = secondSlot.Id, SampleId = otherSample.Id } }
                .OrderBy(m => m.SlotId).ToArray();
            inputs[1] = inputs[1] with { Value = "不在专业方法枚举中" };
            var badBatch = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                iqc.MeasureBatchAsync(Guid.NewGuid(), taskId, task.Etag, new(inputs), default));
            Assert.Equal("IQC_OBSERVATION_CODE_INVALID", badBatch.Message);
            Assert.Equal(task.Snapshot.Digest, (await iqc.ReadAsync(taskId, default)).Snapshot.Digest);
            await iqc.MeasureAsync(Guid.NewGuid(), taskId, task.Etag, observation, default);
            task = await iqc.ReadAsync(taskId, default);
            var failed = task.Snapshot.SlotEntries.Single(s => s.Slot.Id == chosen.Id).Head!;
            Assert.Equal("FAIL", failed.Evaluation);
            var secondInitial = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                iqc.MeasureAsync(Guid.NewGuid(), taskId, task.Etag, observation with { Value = "MATCH" }, default));
            Assert.Equal("SLOT_ALREADY_OBSERVED", secondInitial.Message);
            var sameReviewer = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => iqc.ReviewAsync(Guid.NewGuid(), taskId,
                task.Etag, new(chosen.Id, failed.Reference, "VERIFIED", "隔离自复核"), default));
            Assert.Equal("SEGREGATION_VIOLATION", sameReviewer.Message);
            simulation.ChangedReviewAuthority = true;
            var rejectedQualification = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                independentIqc.ReviewAsync(Guid.NewGuid(), taskId, task.Etag,
                    new(chosen.Id, failed.Reference, "VERIFIED", "隔离旧设备资质不能沿用"), default));
            Assert.Equal((409, "IQC_QUALIFICATION_CHANGED"), (rejectedQualification.Status, rejectedQualification.Message));
            Assert.Equal(task.Etag, (await iqc.ReadAsync(taskId, default)).Etag);
            simulation.ChangedReviewAuthority = false;
            await independentIqc.ReviewAsync(Guid.NewGuid(), taskId, task.Etag,
                new(chosen.Id, failed.Reference, "VERIFIED", "隔离独立复核原观察"), default);
            task = await iqc.ReadAsync(taskId, default);
            Assert.Equal("VERIFIED", task.Snapshot.SlotEntries.Single(s => s.Slot.Id == chosen.Id).CurrentReview!.Disposition);
            var staleSnapshot = task.Snapshot.Digest;
            await iqc.MeasureAsync(Guid.NewGuid(), taskId, task.Etag, observation with { ExpectedSlotRevision = 1,
                MeasurementId = failed.Reference.Id, Previous = failed.Reference, Value = "MATCH", Reason = "隔离复核发现原标签翻面" }, default);
            task = await iqc.ReadAsync(taskId, default);
            var history = task.Snapshot.SlotEntries.Single(s => s.Slot.Id == chosen.Id);
            Assert.Equal(new[] { "FAIL", "PASS" }, history.History.Select(x => x.Evaluation));
            Assert.Null(history.CurrentReview);
            Assert.Equal(40, task.Snapshot.TotalSlots);
            Assert.Equal(39, task.Snapshot.SlotEntries.Count(s => s.Head == null));
            Assert.Equal("INCOMPLETE", task.Snapshot.State);
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                iqc.SubmitAsync(Guid.NewGuid(), taskId, task.Etag, new(staleSnapshot), default));
            var submissionKey = Guid.NewGuid();
            var submitted = await iqc.SubmitAsync(submissionKey, taskId, task.Etag, new(task.Snapshot.Digest), default);
            Assert.Equal(40, submitted.Submission!.SlotEntries.Length);
            Assert.Equal(submitted.Submission.Digest, (await iqc.QueryAsync(submissionKey, default)).Submission!.Digest);
            task = await iqc.ReadAsync(taskId, default);
            Assert.Equal(task.Snapshot.Digest, task.Submission!.Digest);
            Assert.Equal(40, task.Submission.TotalSlots);
            Assert.Single(task.Submission.MeasurementRefs);
            Assert.Equal(task.Snapshot.ObligationDigest, task.Submission.ObligationDigest);
            Assert.Equal("AWAITING_REVIEW", task.ExecutionState);
            var committedSnapshot = task.Submission.Digest;
            var heldSnapshot = await HoldSnapshot(committedSnapshot);
            Assert.Equal(committedSnapshot, heldSnapshot.Snapshot.Digest);
            Assert.Equal("INCOMPLETE", heldSnapshot.Snapshot.State);

            var baselineFailure = observation with { SlotId = secondSlot.Id, SampleId = otherSample.Id };
            await iqc.MeasureAsync(Guid.NewGuid(), taskId, task.Etag, baselineFailure, default);
            task = await iqc.ReadAsync(taskId, default);
            var stale = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => HoldSnapshot(committedSnapshot));
            Assert.Equal((409, "IQC_OBSERVATION_SET_CHANGED"), (stale.Status, stale.Message));
            var episodeBase = task.Snapshot.SlotEntries.Single(s => s.Slot.Id == secondSlot.Id).Head!;
            await independentIqc.ReviewAsync(Guid.NewGuid(), taskId, task.Etag,
                new(secondSlot.Id, episodeBase.Reference, "VERIFIED", "隔离复核原复测前失败"), default);
            task = await iqc.ReadAsync(taskId, default);
            await independentIqc.ActivateEpisodeAsync(Guid.NewGuid(), taskId, task.Etag,
                new(secondSlot.Id, task.Snapshot.Digest, evidence), default);
            task = await iqc.ReadAsync(taskId, default);
            var episode = Assert.Single(task.Snapshot.Episodes);
            var retests = task.Snapshot.SlotEntries.Where(s => s.Slot.EpisodeId == episode.Id).ToArray();
            Assert.Equal(2, retests.Length);
            Assert.Equal(42, task.Snapshot.TotalSlots);
            Assert.All(retests, item => Assert.Null(item.Head));
            await iqc.MeasureBatchAsync(Guid.NewGuid(), taskId, task.Etag, new(retests.Select(item => baselineFailure with
            {
                SlotId = item.Slot.Id, SampleId = item.Sample!.Id, Value = "MATCH"
            }).ToArray()), default);
            task = await iqc.ReadAsync(taskId, default);
            var insufficient = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                independentIqc.RuleEpisodeAsync(Guid.NewGuid(), taskId, task.Etag,
                    new(episode.Id, task.Snapshot.Digest, evidence, null), default));
            Assert.Equal("IQC_RETEST_INCOMPLETE", insufficient.Message);
            foreach (var item in task.Snapshot.SlotEntries.Where(s => s.Slot.EpisodeId == episode.Id))
            {
                await independentIqc.ReviewAsync(Guid.NewGuid(), taskId, task.Etag,
                    new(item.Slot.Id, item.Head!.Reference, "VERIFIED", "隔离复测独立复核"), default);
                task = await iqc.ReadAsync(taskId, default);
            }
            await independentIqc.RuleEpisodeAsync(Guid.NewGuid(), taskId, task.Etag,
                new(episode.Id, task.Snapshot.Digest, evidence, null), default);
            task = await iqc.ReadAsync(taskId, default);
            var ruling = Assert.Single(task.Snapshot.Rulings);
            Assert.Equal("ACCEPTABLE", ruling.Outcome);
            Assert.Contains(episodeBase.Reference, ruling.ConsideredMeasurements);
            Assert.Equal("FAIL", task.Snapshot.SlotEntries.Single(s => s.Slot.Id == secondSlot.Id).Head!.Evaluation);
            Assert.Equal(42, task.Snapshot.TotalSlots);

            // 同体比较在任务、子槽和原请求的 Owner 边界完成。
            var missing = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => iqc.ReadAsync(Guid.NewGuid(), default));
            var missingSlot = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                iqc.SampleAsync(Guid.NewGuid(), taskId, task.Etag, new(Guid.NewGuid(), now, evidence, evidence, null), default));
            var beforeCancellation = await RegistrationCounts(h);
            var cancelKey = Guid.NewGuid();
            var cancel = await iqc.CancelAsync(cancelKey, taskId, task.Etag, new(task.Revision, "隔离停止本次执行"), default);
            task = await iqc.ReadAsync(taskId, default);
            Assert.Equal("CANCELLED", task.ExecutionState);
            Assert.Equal(cancel, await iqc.QueryAsync(cancelKey, default));
            Assert.Equal(originalReceipt, await iqc.RegisterAsync(registration, request, default));
            var afterCancellation = await RegistrationCounts(h);
            Assert.Equal(beforeCancellation, afterCancellation);
            var cancelled = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                iqc.SubmitAsync(Guid.NewGuid(), taskId, task.Etag, new(task.Snapshot.Digest), default));
            Assert.Equal((409, "IQC_TASK_NOT_EXECUTING"), (cancelled.Status, cancelled.Message));
            var correction = GrTestRef("SIMULATED_STOCK_VOID_OWNER", Guid.NewGuid().ToString("D"));
            purchase.Professional.Correction = new(h.Tenant, ScopeEnvironment, "REAL", null!, receipt.Id, 1,
                candidate.StockOperation, correction, [new(part.Id, [new("0", "30")], [new("30", "40")])]);
            await purchase.Gr.ApplyVoidAsync(Guid.NewGuid(), receipt.Id, candidate.ScopeTag, new(correction), default);
            Assert.Empty((await iqc.DiscoverAsync(new(candidate.Site, null, null), default)).Items);
            Assert.Equal(task.Snapshot.Digest, (await iqc.ReadAsync(taskId, default)).Snapshot.Digest);
            Assert.Equal(originalReceipt, await iqc.QueryAsync(registration, default));
            var voidWrite = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                iqc.SubmitAsync(Guid.NewGuid(), taskId, task.Etag, new(task.Snapshot.Digest), default));
            Assert.Equal((404, "NOT_FOUND_OR_NOT_VISIBLE"), (voidWrite.Status, voidWrite.Message));
            await using (var other = await CreatePurchase(false))
            {
                Assert.NotEqual(h.Tenant, other.H.Tenant);
                await EngineeringAction(other.H, "wms-qc-inspection", "query");
                await EngineeringAction(other.H, "wms-qc-inspection", "add");
                var foreignIqc = new IqcInspectionOwnerV1(other.H.Db, IqcAuthority(other.H), ScopeFence(other.H),
                    other.Gr, other.Inbound, IqcPolicyOwner(other.H, professional, other.Gr, family), null);
                var crossTenantTask = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => foreignIqc.ReadAsync(taskId, default));
                var crossTenantCommand = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => foreignIqc.QueryAsync(registration, default));
                var crossTenantSource = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                    foreignIqc.RegisterAsync(Guid.NewGuid(), request, default));
                Assert.Equal(Wire(missing), Wire(crossTenantTask));
                Assert.Equal(Wire(missing), Wire(crossTenantCommand));
                Assert.Equal(Wire(missing), Wire(crossTenantSource));
            }
            var grantMenu = await h.Db.Sys_Menus.Where(m => m.MenuKey == "pur-gr").Select(m => m.MenuId).SingleAsync();
            await h.Db.Sys_RoleActions.Where(a => a.RoleId == 72 && a.MenuId == grantMenu && a.ActionCode == "query").ExecuteDeleteAsync();
            var revoked = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => iqc.ReadAsync(taskId, default));
            var hiddenReceipt = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => iqc.QueryAsync(registration, default));
            byte[] Wire(OrderPriceCorrectionException error) => JsonSerializer.SerializeToUtf8Bytes(new { error.Status, error.Message });
            Assert.Equal(Wire(missing), Wire(revoked));
            Assert.Equal(Wire(missingSlot), Wire(hiddenReceipt));

            async Task<IqcCurrentSnapshotV1> HoldSnapshot(string digest)
            {
                await using var tx = await h.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
                var lease = await scope.AcquireAsync(default);
                var caller = await Read(h, readerOwner);
                var held = await iqc.HoldCurrentSnapshotWithinOwnerAsync(h.Db, caller, lease, taskId, digest, default);
                await readerOwner.ValidateFinalAuthorityAsync(caller, h.User, default);
                await tx.CommitAsync();
                return held;
            }
        }

        private static async Task<IqcInspectionOwnerV1> IndependentReviewer(Harness h, Purchase purchase,
            QualityFixture professional, IqcFamilyEvidence family, SimulatedIqcObservations simulation)
        {
            var reviewer = DecisionActor(h, professional.First);
            foreach (var resource in new[] { "pur-po", "pur-rfq", "wms-qc-inspection", "wms-inbound-receipt", "wms-stock" })
                if (!await h.Db.Sys_RoleDataScopes.AnyAsync(r => r.RoleId == 72 && r.ResourceKey == resource))
                    h.Db.Sys_RoleDataScopes.Add(new() { RoleId = 72, ResourceKey = resource, ScopeType = 5 });
            await h.Db.SaveChangesAsync();
            h.Db.ChangeTracker.Clear();
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_po_v1.site_access(tenant_id,subject,legal,site,mode,valid_until,finance_context)
                  SELECT tenant_id,{reviewer.User},legal,site,mode,valid_until,finance_context
                  FROM cp6_po_v1.site_access WHERE tenant_id={h.Tenant} AND subject={h.User}
                """);
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_rfq_v1.site_access
                  SELECT tenant_id,{reviewer.User},legal,site,evidence_mode,valid_until,finance_context
                  FROM cp6_rfq_v1.site_access WHERE tenant_id={h.Tenant} AND subject={h.User}
                """);
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_po_v1.evidence_readers
                  SELECT tenant_id,site,kind,source_key,{reviewer.User},valid_until FROM cp6_po_v1.evidence_readers
                  WHERE tenant_id={h.Tenant} AND subject={h.User}
                """);
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_rfq_v1.source_readers
                  SELECT tenant_id,legal,site,kind,source_key,{reviewer.User},valid_until FROM cp6_rfq_v1.source_readers
                  WHERE tenant_id={h.Tenant} AND subject={h.User}
                """);
            var (_, _, gr) = Owners(reviewer, h.Db, purchase.Catalog, purchase.Professional);
            var authority = IqcAuthority(reviewer);
            var sequence = new WmsSequenceService(h.Db);
            var stock = new StockMovementService(h.Db, sequence, owner: authority);
            var inlet = new InboundService(h.Db, sequence, stock, owner: authority, receiptSources: new([gr])).ReceiptProtocol;
            simulation.AdditionalReader = reviewer.User;
            return new(h.Db, authority, ScopeFence(reviewer), gr, inlet,
                IqcPolicyOwner(reviewer, professional, gr, family, new IqcQualityResultReaderV1(h.Db, authority, [simulation])), simulation);
        }

        private sealed class IqcLostCommitReply : DbTransactionInterceptor
        {
            internal bool Armed { get; set; }
            internal Queue<string> Aborts { get; } = new();
            internal int Aborted { get; private set; }

            public override async ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction,
                TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
            {
                if (!Aborts.TryDequeue(out var state)) return result;
                ++Aborted;
                await using var abort = transaction.Connection!.CreateCommand();
                abort.Transaction = transaction;
                abort.CommandText = state == "40001"
                    ? "DO $$BEGIN RAISE EXCEPTION USING ERRCODE='40001', MESSAGE='隔离序列化回滚'; END$$"
                    : "DO $$BEGIN RAISE EXCEPTION USING ERRCODE='40P01', MESSAGE='隔离死锁回滚'; END$$";
                await abort.ExecuteNonQueryAsync(cancellationToken);
                return result;
            }

            public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData,
                CancellationToken cancellationToken = default)
            {
                if (!Armed) return Task.CompletedTask;
                Armed = false;
                throw new IOException("隔离探针：PostgreSQL 已提交，模拟应答丢失。");
            }
        }

        private sealed partial class SimulatedIqcObservations(Harness h, EngineeringSourceRefV1 source) : IIqcProfessionalSourceV1
        {
            internal bool ChangeFinalOnce;
            internal bool ChangedReviewAuthority;
            internal bool ChangedDecisionAuthority;
            internal Guid? ReissuedDecisionTask;
            internal Guid? ReissuedApprovalTask;
            internal string? WithdrawalState;
            internal string? RevokedAction;
            internal bool ChangedMethod;
            internal bool HideDisposition;
            internal Guid? AdditionalReader;
            private bool pendingFinal;

            public Task<IqcProgramCutV1?> HoldProgramAsync(CP6Context db, Guid actor, Guid environment,
                QualityTechnicalBindingV1 binding, QualityPolicyResolutionV1 policy, CancellationToken ct)
            {
                var requirement = Assert.Single(policy.Instructions);
                var program = source;
                if (ChangeFinalOnce && pendingFinal)
                {
                    program = source with { Version = "SIMULATED-CHANGED" };
                    ChangeFinalOnce = pendingFinal = false;
                }
                else if (ChangeFinalOnce)
                {
                    pendingFinal = true;
                }
                return Task.FromResult<IqcProgramCutV1?>(new(h.Tenant, environment, actor, db.Database.CurrentTransaction!,
                    new(program, policy.Plan!, [new(requirement.RequirementId,
                        ChangedMethod ? source with { Version = "SIMULATED-METHOD" } : source, requirement.StandardDocument, ["LABEL"], 1,
                        "CATEGORICAL_SET", null, null, false, null, false, ["MATCH", "MISMATCH"], ["MATCH"],
                        new(source, "ALL_NEW_PASS_WITH_APPROVED_RETEST", 2, 1))])));
            }

            public Task<IqcProfessionalCutV1?> HoldActionAsync(CP6Context db, Guid actor, Guid environment,
                IqcProfessionalRequestV1 request, CancellationToken ct)
            {
                Assert.Same(h.Db, db);
                Assert.Equal(ScopeEnvironment, environment);
                Assert.Equal(source, request.Program);
                if (request.Action == "MOVE_WITHDRAWAL")
                    return Task.FromResult<IqcProfessionalCutV1?>(new(h.Tenant, environment, actor, db.Database.CurrentTransaction!,
                        request.InputDigest, source, h.User, AdditionalReader, true, null, null, WithdrawalState));
                if (request.Action == RevokedAction)
                    return Task.FromResult<IqcProfessionalCutV1?>(new(h.Tenant, environment, actor, db.Database.CurrentTransaction!,
                        request.InputDigest, source, h.User, AdditionalReader, false, null, null));
                if (request.Action is "REVIEW_PACKET" or "DECIDE" or "FINAL_CURRENT" or "REASSESS_APPROVED" or "REASSESS_VERIFY")
                    return Task.FromResult<IqcProfessionalCutV1?>(new(h.Tenant, environment, actor, db.Database.CurrentTransaction!,
                        request.InputDigest, request.Action == "FINAL_CURRENT" && request.Task == ReissuedDecisionTask ||
                            request.Action == "REASSESS_VERIFY" && request.Task == ReissuedApprovalTask
                                ? source with { Version = "SIM-REISSUED" } : source,
                        h.User, AdditionalReader, !ChangedDecisionAuthority, null, null));
                if (request.Action is "ASSIGN" or "START")
                    return Task.FromResult<IqcProfessionalCutV1?>(new(h.Tenant, environment, actor, db.Database.CurrentTransaction!,
                        request.InputDigest, source, null, null, request.QualificationSubject == h.User, null, null));
                if (request.Action is "EPISODE" or "RULING")
                {
                    Assert.Equal(source, request.Approval);
                    Assert.Equal(AdditionalReader, actor);
                    return Task.FromResult<IqcProfessionalCutV1?>(new(h.Tenant, environment, actor, db.Database.CurrentTransaction!,
                        request.InputDigest, source, h.User, actor, true, null, null));
                }
                var authority = request.Action == "REVIEW" && ChangedReviewAuthority ? source with { Version = "SIMULATED-REQUALIFIED" } : source;
                return Task.FromResult<IqcProfessionalCutV1?>(new(h.Tenant, environment, actor, db.Database.CurrentTransaction!,
                    request.InputDigest, authority, null, null, true, null, null));
            }

            public Task<bool> CanReadAsync(CP6Context db, Guid actor, Guid environment, EngineeringSourceRefV1[] references,
                CancellationToken ct) => Task.FromResult(ReferenceEquals(h.Db, db) && environment == ScopeEnvironment &&
                    !HideDisposition && (actor == h.User || actor == AdditionalReader));
        }
    }
}
