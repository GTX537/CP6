using System.Data;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    public sealed partial class PurchaseReceiptAdmissionPostgreSqlTests
    {
        private static IqcSegmentV1[] Split => [new("0", "39", "ACCEPTED"), new("39", "40", "REJECTED")];

        private static async Task<IqcDispositionViewV1> Freeze(DecisionFixture f, string kind = "FULL_SNAPSHOT",
            IqcSegmentV1[]? split = null, QualityRangeV1[]? declared = null, string? successor = null)
        {
            var task = await f.Author.ReadAsync(f.Task.Id, default);
            var view = await f.Author.DispositionAsync(task.Id, default);
            await f.Author.FreezeAsync(Guid.NewGuid(), task.Id, view.Etag,
                new(view.Revision, task.Snapshot.Digest, kind, split ?? Split, declared ?? [], "检验原件和专业处置依据", successor), default);
            return await f.Reviewer.DispositionAsync(task.Id, default);
        }

        private static async Task<IqcDispositionViewV1> Approve(DecisionFixture f, IqcDispositionViewV1 frozen)
        {
            var packet = frozen.Packet!;
            await f.Reviewer.ReviewPacketAsync(Guid.NewGuid(), f.Task.Id, frozen.Etag,
                new(frozen.Revision, packet.Id, packet.Digest, "APPROVED", "复核全部原件"), default);
            return await f.Reviewer.DispositionAsync(f.Task.Id, default);
        }

        private static Task<IqcTaskReceiptV1> Decide(DecisionFixture f, IqcDispositionViewV1 view, Guid? operation = null) =>
            f.Reviewer.DecideAsync(operation ?? Guid.NewGuid(), f.Task.Id, view.Etag,
                new(view.Revision, view.Packet!.Id, view.Packet.Digest, view.Packet.Kind), default);

        [CurrentPermissionPostgresFact]
        public async Task Wp0904_H4_H6_closed_partition_independent_review_and_lost_commit_recover_two_keys()
        {
            await using var f = await SubmittedLeaf();
            var db = f.Purchase.H.Db;
            var id = f.Task.Id;
            var before = await RegistrationCounts(f.Purchase.H);
            var view = await f.Author.DispositionAsync(id, default);
            var task = await f.Author.ReadAsync(id, default);
            var bad = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Author.FreezeAsync(Guid.NewGuid(), id,
                view.Etag.Replace(id.ToString("D"), Guid.NewGuid().ToString("D"), StringComparison.Ordinal),
                new(view.Revision, task.Snapshot.Digest, "FULL_SNAPSHOT", Split, [], "使用其他对象的标签", null), default));
            Assert.Equal(412, bad.Status);
            foreach (var (edge, code) in new[] { ("38", "RANGE_GAP"), ("40", "RANGE_OVERLAP"), ("41", "RANGE_OUTSIDE_SCOPE") })
            {
                var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                    Freeze(f, split: [new("0", edge, "ACCEPTED"), Split[1]]));
                Assert.Equal(code, error.Message);
            }
            var frozen = await Freeze(f);
            var packet = frozen.Packet!;
            var self = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Author.ReviewPacketAsync(Guid.NewGuid(),
                id, frozen.Etag, new(frozen.Revision, packet.Id, packet.Digest, "APPROVED", "编制人自批"), default));
            Assert.Equal("SEGREGATION_VIOLATION", self.Message);
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Decide(f, frozen));
            var approved = await Approve(f, frozen);
            f.Evidence.ChangedDecisionAuthority = true;
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Decide(f, approved));
            f.Evidence.ChangedDecisionAuthority = false;
            Assert.Equal(0, await Count());
            Assert.Equal(before, await RegistrationCounts(f.Purchase.H));
            var key = Guid.NewGuid();
            f.Commit.Aborts.Enqueue("40001");
            f.Commit.Aborts.Enqueue("40P01");
            f.Commit.Armed = true;
            var unknown = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Decide(f, approved, key));
            Assert.Equal("IQC_OUTCOME_UNKNOWN", unknown.Message);
            Assert.Equal(2, f.Commit.Aborted);
            var result = await f.Reviewer.QueryAsync(key, default);
            Assert.Equal(result, await Decide(f, approved, key));
            Assert.Equal(2, await Count());
            var decision = await f.Author.DispositionAsync(id, default);
            Assert.Equal("DECIDED", decision.State);
            Assert.Equal("PENDING", decision.Gr.State);
            Assert.Equal("PENDING", decision.Stock.State);
            Assert.NotEqual(decision.Gr.Key, decision.Stock.Key);
            Assert.NotNull(decision.Gr.Key);
            Assert.NotNull(decision.Stock.Key);
            Assert.Null(decision.Stock.ApplicationId);
            Assert.Null(decision.Gr.ApplicationId);
            Assert.Null(decision.Available);
            Assert.Equal(Split, decision.LastDecision!.Partition);
            Assert.Equal(1, decision.LastDecision.Sequence);
            Assert.Equal(decision.CurrentDisposition, decision.LastDecision.Reference);
            Assert.Equal(before.Directories + 1, (await RegistrationCounts(f.Purchase.H)).Directories);
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Decide(f, approved));
            Assert.Equal(2, await Count());

            var observed = await f.Author.ReadAsync(id, default);
            Assert.Equal("DISPOSITION_RECORDED", observed.ExecutionState);
            var bypass = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Author.CancelAsync(
                Guid.NewGuid(), id, observed.Etag, new(observed.Revision, "禁止用取消代替独立撤回"), default));
            Assert.Equal("IQC_WITHDRAWAL_REQUIRED", bypass.Message);
            var entry = observed.Snapshot.SlotEntries.First(s => s.Head!.Evaluation == "PASS");
            await f.Author.MeasureAsync(Guid.NewGuid(), id, observed.Etag, entry.Head!.Original with
            {
                ExpectedSlotRevision = 1, Previous = entry.Head.Reference, MeasurementId = entry.Head.Reference.Id,
                Value = "MISMATCH", Reason = "独立复测发现标签翻面"
            }, default);
            var reopened = await f.Author.DispositionAsync(id, default);
            Assert.Equal("IN_PROGRESS", (await f.Author.ReadAsync(id, default)).ExecutionState);
            Assert.Null(reopened.CurrentDisposition);
            Assert.Equal("REOPEN", reopened.State);
            Assert.Equal(1, reopened.Impacts);
            Assert.Equal(2, await Count());
            Assert.Equal(result, await f.Reviewer.QueryAsync(key, default));
            Assert.Equal(before.Directories + 2, (await RegistrationCounts(f.Purchase.H)).Directories);

            Task<int> Count() => db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM cp6_wms_iqc_v1.deliveries WHERE task_id={id}
                """).SingleAsync();
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0904_H1_only_committed_packet_qualifies_even_inside_savepoint()
        {
            await using var f = await SubmittedLeaf();
            var h = f.Purchase.H;
            var id = f.Task.Id;
            var frozen = await Freeze(f);
            var store = new IqcDispositionStoreV1(h.Db, ScopeEnvironment);
            await using var peer = server.Context(new CP6.Core.Services.Common.TenantContext { CurrentTenantId = h.Tenant });
            await using var old = await peer.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead);
            var prior = new IqcDispositionStoreV1(peer, ScopeEnvironment);
            Assert.Equal("FROZEN", (await prior.Read(id, default)).State);
            await using (var tx = await h.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
            {
                await tx.CreateSavepointAsync("before_review");
                var item = (await store.Read(id, default)).Latest!;
                await store.Append(item with { Revision = 2, Id = Guid.NewGuid(), State = "APPROVED" }, default);
                Assert.Equal("FROZEN", (await store.Read(id, default)).State);
                await tx.RollbackToSavepointAsync("before_review");
                Assert.Equal("FROZEN", (await store.Read(id, default)).State);
                await store.Append(item with { Revision = 2, Id = Guid.NewGuid(), State = "APPROVED" }, default);
                await tx.ReleaseSavepointAsync("before_review");
                Assert.Equal("FROZEN", (await store.Read(id, default)).State);
                Assert.Equal("FROZEN", (await prior.Read(id, default)).State);
                await tx.RollbackAsync();
            }
            Assert.Equal("FROZEN", (await f.Author.DispositionAsync(id, default)).State);
            Assert.Equal("APPROVED", (await Approve(f, frozen)).State);
            Assert.Equal("FROZEN", (await prior.Read(id, default)).State);
            await old.RollbackAsync();
            Assert.Equal("APPROVED", (await prior.Read(id, default)).State);
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0904_H5_successor_recovery_keeps_original_stream_and_outbox_payloads()
        {
            await using var f = await SubmittedLeaf();
            var id = f.Task.Id;
            var first = await Decide(f, await Approve(f, await Freeze(f)));
            var second = await Decide(f, await Approve(f, await Freeze(f, "DELTA",
                [new("0", "1", "HOLD")], [new("0", "1")])));
            var withdrawn = await Decide(f, await Approve(f, await Freeze(f, "WITHDRAW",
                [new("0", "40", "PENDING")])));
            var view = await f.Author.DispositionAsync(id, default);
            Assert.Null(view.CurrentDisposition);
            Assert.Equal(3, view.LastDecision!.Sequence);
            Assert.Equal("PENDING", Assert.Single(view.LastDecision.Partition).Quality);
            var applied = 0L;
            string? stream = null;
            foreach (var receipt in new[] { withdrawn, first, second, withdrawn })
            {
                var keys = receipt.Disposition!;
                var grId = IqcQualityNoticeV1.MessageId(view.LastDecision.Stream, view.LastDecision.Epoch, keys.Sequence!.Value, "GR");
                var stockId = IqcQualityNoticeV1.MessageId(view.LastDecision.Stream, view.LastDecision.Epoch, keys.Sequence.Value, "STOCK");
                Assert.Equal(keys.GrKey, grId);
                Assert.Equal(keys.StockKey, stockId);
                var gr = await f.Author.DeliveryAsync(id, grId, default);
                var stock = await f.Author.DeliveryAsync(id, stockId, default);
                using var notice = JsonDocument.Parse(gr.Body);
                using var wire = JsonDocument.Parse(stock.Body);
                var embedded = notice.RootElement.GetProperty("decision");
                Assert.False(wire.RootElement.TryGetProperty("scopeBindings", out _));
                Assert.Equal(embedded.GetProperty("semanticDigest").GetString(), wire.RootElement.GetProperty("semanticDigest").GetString());
                Assert.Equal(embedded.GetProperty("subjects").GetRawText(), wire.RootElement.GetProperty("subjects").GetRawText());
                var position = wire.RootElement.GetProperty("stream");
                stream ??= position.GetProperty("id").GetString();
                Assert.Equal(stream, position.GetProperty("id").GetString());
                Assert.Equal(keys.Sequence!.Value.ToString(), position.GetProperty("sequence").GetString());
                var previous = long.Parse(position.GetProperty("previousSequence").GetString()!);
                if (previous == applied) applied++;
                else Assert.Equal((0L, 2L), (applied, previous));
                Assert.Equal(stock.Body, (await f.Author.DeliveryAsync(id, stockId, default)).Body);
            }
            Assert.Equal(3, applied);
            var last = IqcQualityNoticeV1.Wire(view.LastDecision.Reference);
            var physical = await f.Purchase.Gr.ReadReceiptAsync(f.Task.Receipt, default);
            var accepted = await Receive(last with { Id = last.Id.ToUpperInvariant() });
            Assert.Equal("RECEIVED", accepted.Status);
            Assert.Equal(accepted, await Receive(last));
            var final = await f.Purchase.Gr.ReadReceiptAsync(f.Task.Receipt, default);
            Assert.Equal(physical.StockOperation, final.StockOperation);
            Assert.Equal(physical.Amounts, final.Amounts);
            Assert.Equal("PENDING", (await f.Author.DispositionAsync(id, default)).Stock.State);
            f.Evidence.HideDisposition = true;
            var revoked = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                f.Author.DeliveryAsync(id, first.Disposition!.GrKey!.Value, default));
            var absent = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                f.Author.DeliveryAsync(id, Guid.NewGuid(), default));
            Assert.Equal((404, "NOT_FOUND_OR_NOT_VISIBLE"), (revoked.Status, revoked.Message));
            Assert.Equal((absent.Status, absent.Message), (revoked.Status, revoked.Message));

            async Task<PurchaseQualityNoticeReceiptV1> Receive(FulfilmentRefV1 reference)
            {
                var h = f.Purchase.H;
                await using var tx = await h.Db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
                await AuthenticationCompletionGateV1.AcquireAsync(h.Db);
                var reader = new OperationsAccessV1(h.Db, f.Authority,
                    await f.Authority.AuthorityAsync(OperationsOwnerV1.Receipt, "query", default)) { HoldsWriteFence = true };
                var notice = await f.Purchase.Inbound.ReceivePurchaseQualityNoticeWithinOwnerAsync(reader,
                    f.Task.Receipt, f.Task.Part, reference, f.Author, default);
                await f.Authority.ValidateFinalAuthorityAsync(reader, h.User, default);
                await tx.CommitAsync();
                return notice;
            }
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0904_incomplete_snapshot_and_selected_pass_cannot_issue_a_packet()
        {
            await using var f = await SubmittedLeaf(false);
            var failure = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Freeze(f));
            Assert.Equal("IQC_RESULT_INCOMPLETE", failure.Message);
            var current = await f.Author.DispositionAsync(f.Task.Id, default);
            Assert.Null(current.Packet);
            Assert.Null(current.LastDecision);
            Assert.Null(current.Gr.Key);
            Assert.Null(current.Stock.Key);
        }
    }
}
