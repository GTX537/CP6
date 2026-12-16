using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Wms;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    public sealed partial class PurchaseReceiptAdmissionPostgreSqlTests
    {
        private sealed class RejectSecondDelivery : DbCommandInterceptor
        {
            internal int Attempts;
            public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
                CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
            {
                if (command.CommandText.Contains("INSERT INTO cp6_wms_iqc_v1.deliveries", StringComparison.Ordinal) &&
                    ++Attempts == 2) throw new IOException("隔离探针第二份交接失败");
                return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
            }
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0904_source_void_reopens_only_the_decided_leaf_and_keeps_prior_wire()
        {
            await using var f = await SubmittedLeaf();
            var result = await Decide(f, await Approve(f, await Freeze(f)));
            var h = f.Purchase.H;
            var task = f.Task;
            var original = await f.Author.DeliveryAsync(task.Id, result.Disposition!.StockKey!.Value, default);
            var before = await RegistrationCounts(h);
            var correction = GrTestRef("SIMULATED_STOCK_VOID_OWNER", Guid.NewGuid().ToString("D"));
            f.Purchase.Professional.Correction = new(h.Tenant, ScopeEnvironment, "REAL", null!, task.Receipt, 1,
                task.StockOperation, correction, [new(task.Part, [new("0", "10"), new("20", "40")], [new("10", "20")])]);
            var request = Guid.NewGuid();
            await f.Purchase.Gr.ApplyVoidAsync(request, task.Receipt, task.ScopeTag, new(correction), default);
            await f.Purchase.Gr.ApplyVoidAsync(request, task.Receipt, task.ScopeTag, new(correction), default);
            var after = await f.Author.DispositionAsync(task.Id, default);
            Assert.Null(after.CurrentDisposition);
            Assert.Equal("REOPEN", after.State);
            Assert.Equal(1, after.Impacts);
            Assert.Equal(before.Directories + 1, (await RegistrationCounts(h)).Directories);
            Assert.Equal(original.Body, (await f.Author.DeliveryAsync(task.Id, original.Key, default)).Body);
            Assert.Equal(result, await f.Reviewer.QueryAsync(result.RequestKey, default));
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Freeze(f));
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0904_H6_transfer_retains_the_remainder_and_cannot_duplicate_the_old_family()
        {
            await using var f = await SubmittedLeaf();
            var h = f.Purchase.H;
            var successor = IqcEvidenceV1.Digest(new { f.Task.Id, basis = "隔离复检" });
            var twenty = await Freeze(f, "TRANSFER", [new("0", "40", "PENDING")], [new("0", "20")], successor);
            await f.Reviewer.ReviewPacketAsync(Guid.NewGuid(), f.Task.Id, twenty.Etag,
                new(twenty.Revision, twenty.Packet!.Id, twenty.Packet.Digest, "RETURNED", "核对承接数量"), default);
            var frozen = await Freeze(f, "TRANSFER", [new("0", "40", "PENDING")], [new("0", "10")], successor);
            Assert.Equal(twenty.Packet.Partition, frozen.Packet!.Partition);
            foreach (var (packet, end) in new[] { (twenty.Packet, "20"), (frozen.Packet, "10") })
            {
                Assert.Equal(successor, packet.Successor);
                Assert.Equal(new QualityRangeV1("0", end), Assert.Single(packet.DeclaredRanges));
                Assert.Equal(f.Task.Context.FamilyId, packet.Transfer!.FamilyId);
                Assert.Equal(new QualityRangeV1("0", "40"), Assert.Single(packet.Transfer.OpenRanges));
                Assert.Equal(new QualityRangeV1(end, "40"), Assert.Single(packet.Transfer.RetainedRanges));
            }
            var approved = await Approve(f, frozen);
            var altered = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Reviewer.DecideAsync(Guid.NewGuid(),
                f.Task.Id, approved.Etag, new(approved.Revision, approved.Packet!.Id, new string('b', 64), "TRANSFER"), default));
            Assert.Equal("CONTENT_APPROVAL_STALE", altered.Message);
            var applied = await Decide(f, approved);
            Assert.Equal("TRANSFERRED", applied.State);
            Assert.Null(applied.Disposition!.DecisionId);
            Assert.Equal(applied, await f.Reviewer.QueryAsync(applied.RequestKey, default));
            var store = new QualityCurrentStoreV1(h.Db, ScopeEnvironment, "REAL");
            var row = (await store.Directory(new(f.Task.Context.Mapping.Domain, "IQC"), null, default))!;
            var cut = QualityPolicyStoreV1.Decode<QualityFamilyCutV1>(row.Body, row.Digest);
            var old = cut.Heads.Single(x => x.FamilyId == f.Task.Context.FamilyId);
            var next = cut.Heads.Single(x => x.FamilyId == successor);
            Assert.Equal(new QualityRangeV1("0", "10"), Assert.Single(old.Obligations.Single(o => o.State == "TRANSFERRED").Ranges));
            Assert.Equal(new QualityRangeV1("10", "40"), Assert.Single(old.Obligations.Single(o => o.State == "OPEN").Ranges));
            Assert.Equal(new QualityRangeV1("0", "10"), Assert.Single(Assert.Single(next.Obligations).Ranges));
            Assert.Equal(40m, QualityPolicyRules.Ranges(cut.Heads.SelectMany(x => x.Obligations)
                .Where(o => o.State == "OPEN").SelectMany(o => o.Ranges).ToArray()).Sum(x => x.To - x.From));
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Freeze(f));
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0904_rejected_review_and_failed_second_delivery_leave_zero_decisions()
        {
            var reject = new RejectSecondDelivery();
            await using var f = await SubmittedLeaf(true, reject);
            var db = f.Purchase.H.Db;
            var frozen = await Freeze(f);
            var id = f.Task.Id;
            var before = await RegistrationCounts(f.Purchase.H);
            var rejected = await f.Reviewer.ReviewPacketAsync(Guid.NewGuid(), id, frozen.Etag, new(frozen.Revision,
                frozen.Packet!.Id, frozen.Packet.Digest, "REJECTED", "退回专业处置包，不能作库存拒收"), default);
            Assert.Equal("REJECTED", rejected.State);
            Assert.Null((await f.Author.DispositionAsync(id, default)).LastDecision);
            var approved = await Approve(f, await Freeze(f));
            await Assert.ThrowsAsync<IOException>(() => Decide(f, approved));
            Assert.Equal(2, reject.Attempts);
            Assert.Equal(before, await RegistrationCounts(f.Purchase.H));
            Assert.Equal("APPROVED", (await f.Author.DispositionAsync(id, default)).State);
            Assert.Equal(0, await db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM cp6_wms_iqc_v1.deliveries WHERE task_id={id}
                """).SingleAsync());
        }
    }
}
