using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    public sealed partial class PurchaseReceiptAdmissionPostgreSqlTests
    {
        [TenantManagementPostgresTheory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task WP1061_WithdrawalSerializesWithPosting(bool moveFirst)
        {
            var stop = new HoldUseCommit();
            var m = Assert.Single(await QualityMoves(false, moveFirst ? [stop] : []));
            await using var fixture = m.Fixture;
            var leaf = m.Leaf;
            var id = leaf.Task.Id;
            var approved = await Approve(leaf, await Freeze(leaf, "WITHDRAW", [new("0", "40", "PENDING")]));
            var row = m.Row(await TargetAsync(fixture, "IQC-W"), "5", "9");
            var c = await m.Prepare(row);
            if (moveFirst)
            {
                // 有效撤回正在办结时不再允许移动抢先。模拟审批已过期后，迟到的旧决定仍需拒绝。
                await NoChangeAsync(c);
                leaf.Evidence.WithdrawalState = "EXPIRED";
            }
            var db = c.H.Db;
            await using var peer = PeerContext(leaf, moveFirst ? [] : [stop]);
            await using var observer = PeerContext(leaf);
            await db.Database.OpenConnectionAsync();
            await peer.Database.OpenConnectionAsync();
            await observer.Database.OpenConnectionAsync();
            var reviewer = ReassessmentPeer(leaf, peer, true);
            Task<string> Inventory() => db.Database.SqlQueryRaw<string>("""
                SELECT concat_ws('/',(SELECT count(*) FROM cp6_stock_posting_v1.results),
                    (SELECT count(*) FROM cp6_stock_posting_v1.root_legs),
                    (SELECT count(*) FROM cp6_stock_posting_v1.command_keys),
                    (SELECT count(*) FROM cp6_quality_policy_v1.effect_uses),
                    (SELECT count(*) FROM cp6_wms_iqc_v1.effect_uses),
                    (SELECT count(*) FROM cp6_capacity_v1.operations)) AS "Value"
                """).SingleAsync();
            var before = await Inventory();
            var prior = (await leaf.Author.DispositionAsync(id, default)).Uses;
            stop.Enabled = true;
            Task<IqcTaskReceiptV1> Withdraw() => Decide(leaf with { Reviewer = reviewer }, approved);
            Task<IqcTaskReceiptV1>? withdrawing = null;
            Task<ReturnStockResponseV1>? posting = null;
            try
            {
                Task first = moveFirst ? posting = c.Post() : withdrawing = Withdraw();
                if (await Task.WhenAny(first, stop.Staged.Task) == first) await first;
                await stop.Staged.Task.WaitAsync(TimeSpan.FromSeconds(90));
                Task other = moveFirst ? withdrawing = Withdraw() : posting = c.Post();
                var blocker = (NpgsqlConnection)(moveFirst ? db : peer).Database.GetDbConnection();
                await WaitForFence((NpgsqlConnection)observer.Database.GetDbConnection(), blocker.ProcessID, "%", null, other);
            }
            finally { stop.Release.TrySetResult(); }
            if (moveFirst)
            {
                var posted = await posting!;
                var use = await AssertMoveUse(m, c, posted, row.Spans);
                // 在途撤回的审批未包含刚提交的使用，须按新影响范围重新冻结并独立复核。
                var stale = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => withdrawing!);
                Assert.Equal("CONTENT_APPROVAL_STALE", stale.Message);
                var updated = await Approve(leaf, await Freeze(leaf, "WITHDRAW", [new("0", "40", "PENDING")]));
                Assert.NotEqual(approved.Packet!.UseDigest, updated.Packet!.UseDigest);
                await Decide(leaf with { Reviewer = reviewer }, updated);
                var bytes = await db.Database.SqlQuery<byte[]>($"""
                    SELECT body AS "Value" FROM cp6_wms_iqc_v1.impacts
                    WHERE tenant_id={c.H.Tenant} AND task_id={id}
                    """).SingleAsync();
                var impact = System.Text.Json.JsonSerializer.Deserialize<IqcImpactV1>(bytes, IqcEvidenceV1.Json)!;
                Assert.Equal(m.Decision.Reference, impact.Previous);
                Assert.Contains(impact.Uses, u => u.UseKey == use.UseKey && u.GuardDigest == use.GuardDigest);
                Assert.Equal(posted.OperationId, (await c.Recover(c.Plan.Intent.Id)).OperationId);
                var next = await m.Prepare(m.Row(row.To!, "10", "11"));
                await NoChangeAsync(next);
            }
            else
            {
                await withdrawing!;
                await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => posting!);
                Assert.Equal(before, await Inventory());
            }
            var after = await leaf.Author.DispositionAsync(id, default);
            Assert.Null(after.CurrentDisposition);
            Assert.Equal(prior + (moveFirst ? 1 : 0), after.Uses);
        }

        [CurrentPermissionPostgresFact]
        public async Task WP1061_MeasurementReopensBeforeNewUse()
        {
            var m = Assert.Single(await QualityMoves(false));
            await using var fixture = m.Fixture;
            var c = await m.Prepare(m.Row(await TargetAsync(fixture, "IQC-R"), "0", "3"));
            var leaf = m.Leaf;
            await using var peer = PeerContext(leaf);
            var author = ReassessmentPeer(leaf, peer, false);
            var observed = await author.ReadAsync(leaf.Task.Id, default);
            var head = observed.Snapshot.SlotEntries.First(s => s.Head!.Evaluation == "PASS").Head!;
            await author.MeasureAsync(Guid.NewGuid(), leaf.Task.Id, observed.Etag, head.Original with
            {
                ExpectedSlotRevision = 1, Previous = head.Reference, MeasurementId = head.Reference.Id,
                Value = "MISMATCH", Reason = "移动前复测更正"
            }, default);
            Assert.Equal("REOPEN", (await author.DispositionAsync(leaf.Task.Id, default)).State);
            await NoChangeAsync(c);
        }

        [TenantManagementPostgresTheory]
        [InlineData("40001")]
        [InlineData("40P01")]
        public async Task WP1061_WholeRetryLostReplyAndAlias(string state)
        {
            var m = Assert.Single(await QualityMoves(false));
            await using var fixture = m.Fixture;
            var row = m.Row(await TargetAsync(fixture, "IQC-U"), "1", "7");
            var c = await m.Prepare(row);
            var attempts = new HashSet<Guid>();
            c.Source.Release.Before = async (db, phase) =>
            {
                if (phase != StockMovePhaseV1.Final) return;
                attempts.Add(db.Database.CurrentTransaction!.TransactionId);
                if (attempts.Count == 1)
                    await db.Database.ExecuteSqlRawAsync(state == "40001"
                        ? "DO $$ BEGIN RAISE serialization_failure; END $$"
                        : "DO $$ BEGIN RAISE deadlock_detected; END $$");
            };
            m.Leaf.Commit.Armed = true;
            var unknown = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => c.Post());
            Assert.Equal("OPERATIONS_OUTCOME_UNKNOWN", unknown.Message);
            Assert.Equal(2, attempts.Count);
            await using var peer = PeerContext(m.Leaf);
            var otherHost = c.H with { Db = peer };
            var actor = IqcAuthority(otherHost);
            var restarted = new StockMovementService(peer, new WmsSequenceService(peer), owner: actor);
            var recovered = await actor.ExecuteAsync(OperationsOwnerV1.Stock, "query", false,
                (a, t) => restarted.ReadSourceCommandWithinOwnerAsync(a, c.Source, c.Plan.Intent.Id, t), default);
            var use = await AssertMoveUse(m, c, recovered, row.Spans);
            var alias = Guid.NewGuid();
            Assert.Equal(recovered.OperationId, (await c.Stock.PostManagedMoveAsync(c.Source, c.Plan.Intent, alias, default)).OperationId);
            Assert.Equal(recovered.OperationId, (await c.Recover(alias)).OperationId);
            await using (var tx = await peer.Database.BeginTransactionAsync())
            {
                await AuthenticationCompletionGateV1.AcquireAsync(peer, default);
                var reader = new StockIqcResultSourceV1(peer, actor, ScopeFence(otherHost));
                var original = await reader.ReadAuthorizedResultAsync(peer, c.H.User, ScopeEnvironment, "REAL", use.Effect, default);
                Assert.NotNull(original);
                foreach (var key in new[] { alias, Guid.NewGuid() })
                    Assert.Null(await reader.ReadAuthorizedResultAsync(peer, c.H.User, ScopeEnvironment, "REAL",
                        use.Effect with { OwnerIntentKey = $"{m.Decision.StockKey:D}/{key:D}" }, default));
                await tx.RollbackAsync();
            }
            var other = await m.Prepare(m.Row(row.To!, "10", "13"));
            Task ReuseAlias() => other.Stock.PostManagedMoveAsync(other.Source, other.Plan.Intent, alias, default);
            // 新来源尚看不到别名指向的旧计划，先过普通读门。可读后才允许披露异体冲突。
            Assert.Equal(404, (await NoChangeAsync(other, ReuseAlias)).Status);
            other.Source.Quantity.Plans.Add(c.Plan.Intent.Id, c.Plan);
            var conflict = await NoChangeAsync(other, ReuseAlias);
            Assert.Equal("COMMAND_BINDING_CONFLICT", conflict.Message);
            var before = await FootprintAsync(c.H);
            await RevokeTransferAction(c.H, "wms-stock", "edit");
            Assert.Equal(recovered.OperationId, (await c.Post()).OperationId);
            Assert.Equal(recovered.OperationId, (await c.Recover(alias)).OperationId);
            Assert.Equal(404, (await NoChangeAsync(other)).Status);
            c.Source.Quantity.Visible = false;
            var hidden = await NoChangeAsync(c, () => c.Recover(c.Plan.Intent.Id));
            var missing = await NoChangeAsync(c, () => c.Recover(Guid.NewGuid()));
            Assert.Equal((404, missing.Message), (hidden.Status, hidden.Message));
            Assert.Equal(before, await FootprintAsync(c.H));
        }
    }
}
