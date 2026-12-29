using System.Data.Common;
using CP6.Core.Services.Common;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    public sealed partial class PurchaseReceiptAdmissionPostgreSqlTests
    {
        private async Task<GrAcceptanceViewV1> RaceAcceptance(DecisionFixture f, GrAcceptanceViewV1 view)
        {
            await using var db = PeerContext(f);
            var (worker, _) = AcceptancePeer(f, db);
            var lease = await worker.ClaimAsync(view.ReceiptId, default);
            var automatic = worker.ResumeClaimAsync(lease, view, default);
            var manual = Acceptance(f).ApplyAsync(view.ReceiptId, Guid.NewGuid(), view.Tag, new(view.Heads), default);
            var results = await Task.WhenAll(automatic, manual);
            Assert.Equal(results[0].ApplicationId, results[1].ApplicationId);
            return await worker.ReadAsync(view.ReceiptId, default);
        }

        private CP6.Core.EFDbContext.CP6Context PeerContext(DecisionFixture f, params IInterceptor[] probes) =>
            server.ContextForDatabase(f.Purchase.H.Db.Database.GetDbConnection().Database,
                new TenantContext { CurrentTenantId = f.Purchase.H.Tenant }, interceptors: probes);

        // 用另一条数据库连接建立完整 Owner。可指定另一名人员，专业来源仍认原签发人与复核人。
        private static (GoodsReceiptAcceptanceV1 Owner, SimulatedIqcObservations Evidence) AcceptancePeer(DecisionFixture f,
            CP6.Core.EFDbContext.CP6Context db, Guid? actor = null, GrResumeIdentityV1? worker = null,
            GrResumeSignalsV1? signals = null)
        {
            var p = f.Purchase;
            var h = p.H with { Db = db };
            var person = actor is { } id ? DecisionActor(h, id) : h;
            var (_, _, gr) = Owners(person, db, p.Catalog, p.Professional, worker);
            var authority = IqcAuthority(person, worker: worker);
            var sequence = new WmsSequenceService(db);
            var inbound = new InboundService(db, sequence, new StockMovementService(db, sequence, owner: authority),
                owner: authority, receiptSources: new([gr])).ReceiptProtocol;
            var family = new IqcFamilyEvidence(h, f.Family.Domain, f.Family.Registration)
                { AdditionalReader = f.Professional.First };
            foreach (var item in f.Family.AdditionalLeaves) family.AdditionalLeaves.Add(item.Key, item.Value);
            var observations = new SimulatedIqcObservations(h, f.Professional.Document.Reference)
                { AdditionalReader = f.Professional.First };
            var qap = IqcPolicyOwner(h, f.Professional, gr, family, new IqcQualityResultReaderV1(db, authority, [observations]),
                new StockIqcResultSourceV1(db, authority, ScopeFence(h)));
            var iqc = new IqcInspectionOwnerV1(db, authority, ScopeFence(h), gr, inbound, qap, observations);
            return (new GoodsReceiptAcceptanceV1(db, authority, ScopeFence(h), gr, iqc) { ResumeSignals = signals }, observations);
        }

        private sealed class AcceptanceLockTrace : DbCommandInterceptor
        {
            internal int Receipts { get; private set; }
            public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
                CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
            {
                if (command.CommandText.Contains("cp6_pur_gr_v1.hold_receipt(", StringComparison.Ordinal)) Receipts++;
                return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
            }
        }

        private async Task VerifyCommittedInbox(DecisionFixture f, GrQualityInputV1 input)
        {
            var h = f.Purchase.H;
            var receipt = f.Task.Receipt;
            var database = h.Db.Database.GetDbConnection().Database;
            var trace = new AcceptanceLockTrace();
            await using var db = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = h.Tenant },
                interceptors: [trace]);
            var store = new GoodsReceiptAcceptanceStoreV1(db);
            var first = new GoodsReceiptStoreV1(db);
            var second = new GoodsReceiptStoreV1(db);
            var producer = GoodsReceiptAcceptanceStoreV1.Quality;
            var decision = (await f.Author.DispositionAsync(f.Task.Id, default)).LastDecision!;
            var delivery = await f.Author.DeliveryAsync(f.Task.Id, decision.GrKey, default);
            var original = new GrInspectionOriginalV1(f.Task, decision, delivery, "DECIDED");
            var body = delivery.Body;
            var row = new GoodsReceiptAcceptanceStoreV1.InboxRow(receipt, f.Task.Part, f.Task.Id, input.MessageId,
                input.OriginalId, original.Slot, decision.Sequence, "RECEIVED", body,
                InboundReceiptContractV1.Hash(new { input.TaskId, input.OriginalId, body }));
            await using (var tx = await db.Database.BeginTransactionAsync())
            {
                foreach (var reverse in new[] { false, true })
                {
                    await tx.CreateSavepointAsync("before_claim");
                    await (reverse ? second : first).HoldReceipt(receipt, default);
                    await (reverse ? first : second).HoldReceipt(receipt, default);
                    Assert.Equal(reverse ? 2 : 1, trace.Receipts);
                    await store.Receive(h.User, producer, row, await first.Capture(default), true, default);
                    Assert.Empty(await store.Inbox(producer, await first.Capture(default)).ToArrayAsync());
                    if (!reverse) await tx.RollbackToSavepointAsync("before_claim");
                    await tx.ReleaseSavepointAsync("before_claim");
                    Assert.Empty(await store.Inbox(producer, await first.Capture(default)).ToArrayAsync());
                }
                await tx.RollbackAsync();
            }
            await using var observe = await db.Database.BeginTransactionAsync();
            var cut = await first.Capture(default);
            Assert.Empty(await store.Inbox(producer, cut).ToArrayAsync());
            await Acceptance(f).IngestAsync(input, default);
            Assert.Empty(await store.Inbox(producer, cut).ToArrayAsync());
            Assert.Equal(input.OriginalId, Assert.Single(await store.Inbox(producer, await first.Capture(default)).ToArrayAsync()).Original);
            await observe.RollbackAsync();
        }
    }
}
