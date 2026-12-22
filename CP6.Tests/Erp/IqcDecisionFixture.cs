using System.Data;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    public sealed partial class PurchaseReceiptAdmissionPostgreSqlTests
    {
        private sealed record DecisionFixture(Purchase Purchase, IqcInspectionOwnerV1 Author,
            IqcInspectionOwnerV1 Reviewer, SimulatedIqcObservations Evidence, IqcFrozenTaskV1 Task,
            IqcLostCommitReply Commit, OperationsOwnerV1 Authority, IqcStockFixture Stock,
            IqcPolicyFixture Policy, IqcTechnicalProof Technical) : IAsyncDisposable
        {
            public ValueTask DisposeAsync() => Purchase.DisposeAsync();
        }

        private Task<DecisionFixture> SubmittedLeaf(bool complete = true, params IInterceptor[] probes) =>
            SubmitReceiptLeaf(CP6.Tests.Platform.TenantManagementPostgresFixture.Database, "40", complete, null, probes);

        private async Task<DecisionFixture> SubmitReceiptLeaf(string database, string receiptEnd, bool complete,
            Func<Harness, OperationsOwnerV1, IQualityConsumerResultSourceV1>? stockSource, params IInterceptor[] probes)
        {
            var commit = new IqcLostCommitReply();
            QualityFixture professional = null!;
            var purchase = await CreateReceiptLeaf(database, receiptEnd, null, async h =>
            {
                professional = await fixtures.QualitySetup(h);
            }, null, [commit, ..probes]);
            var h = purchase.H;
            foreach (var action in new[] { "query", "add", "edit", "judge", "cancel" })
                await EngineeringAction(h, "wms-qc-inspection", action);
            var policy = await PrepareIqcPolicy(h, professional);
            purchase.Professional.IqcEvidence = policy.FreezeLeaf;
            await ActivateIqcPolicy(h, professional, policy, purchase.Gr);
            var authority = IqcAuthority(h);
            var receipt = purchase.Receipt;
            var part = Assert.Single(receipt.Parts);
            Assert.Equal("READY", (await purchase.Inbound.PreparePurchaseAsync(receipt.Id, purchase.Permit, receipt.ScopeTag, default)).Status);
            Assert.Equal("POSTED", (await purchase.Inbound.PostPurchaseAsync(receipt.Id, purchase.Permit, default)).Status);
            GoodsReceiptPolicyLeafV1 original;
            await using (var tx = await h.Db.Database.BeginTransactionAsync(IsolationLevel.Serializable))
            {
                await AuthenticationCompletionGateV1.AcquireAsync(h.Db, default);
                original = (await purchase.Gr.HoldActualQualityBasisWithinOwnerAsync(await Read(h, authority), ScopeEnvironment,
                    receipt.Id, part.Id, default))!;
                await tx.RollbackAsync();
            }
            var document = professional.Document.Reference;
            var family = new IqcFamilyEvidence(h, original.Population.Source, RegisterEmpty(original.Mapping, document))
                { AdditionalReader = professional.First };
            var simulation = new SimulatedIqcObservations(h, document);
            var stock = new IqcStockFixture(h);
            var technical = new IqcTechnicalProof();
            var qap = IqcPolicyOwner(h, professional, purchase.Gr, family, new IqcQualityResultReaderV1(h.Db, authority, [simulation]),
                stockSource?.Invoke(h, authority) ?? stock, technical);
            await QualityNative(h, (access, ct) => qap.CommitFamilyControlAsync(h.Db, access, family.Owner, family.Registration, ct));
            var iqc = new IqcInspectionOwnerV1(h.Db, authority, ScopeFence(h), purchase.Gr, purchase.Inbound, qap, simulation);
            var candidate = Assert.Single((await iqc.DiscoverAsync(new("SIM-GR-SITE", null, null), default)).Items);
            var id = (await iqc.RegisterAsync(Guid.NewGuid(), new(receipt.Id, part.Id, part.Source, candidate.ScopeTag), default)).TaskId!.Value;
            var reviewer = await IndependentReviewer(h, purchase, professional, family, simulation);
            var view = await iqc.ReadAsync(id, default);
            await iqc.AssignAsync(Guid.NewGuid(), id, view.Etag, new(view.Revision, h.User, "隔离分派"), default);
            view = await iqc.ReadAsync(id, default);
            await iqc.StartAsync(Guid.NewGuid(), id, view.Etag, new(view.Revision, "核准抽样程序"), default);
            var store = new IqcInspectionStoreV1(h.Db, ScopeEnvironment);
            var task = IqcInspectionStoreV1.Decode<IqcFrozenTaskV1>((await store.TaskAsync(id, default))!);
            await using (var tx = await h.Db.Database.BeginTransactionAsync())
            {
                var state = await store.Read(task, default);
                var now = DateTimeOffset.UtcNow.AddSeconds(-1);
                var proof = new IqcProfessionalCutV1(h.Tenant, ScopeEnvironment, h.User, tx, document.Digest,
                    document, null, null, true, null, null);
                foreach (var slot in task.BaseSlots.Take(task.BaseSlots.Length - (complete ? 0 : 1)))
                {
                    var sample = state.TakeSample(state.Slot(slot.Id), new(slot.Id, now, document, document, null), h.User);
                    await Append("SAMPLE", sample, h.User);
                    var input = new IqcMeasurementInputV1(slot.Id, sample.Sample!.Id, 0, null, null, now, document,
                        document, document, [], "CATEGORICAL", slot.MemberRange!.To == receiptEnd
                            ? "MISMATCH" : "MATCH", null, null, null);
                    var measurement = state.Measure(state.Slot(slot.Id), input, h.User, proof);
                    await Append("MEASURE", measurement, h.User);
                    var review = state.Review(state.Slot(slot.Id), new(slot.Id, measurement.Measurement!.Reference, "VERIFIED",
                        "隔离原观察复核"), professional.First, proof with { Actor = professional.First });
                    await Append("REVIEW", review, professional.First);
                }
                await tx.CommitAsync();

                async Task Append(string action, IqcObservationEventV1 item, Guid actor)
                {
                    await store.Append(id, actor, Guid.NewGuid(), action, state.Revision + 1, item, default);
                    state = state.Append(item);
                }
            }
            view = await iqc.ReadAsync(id, default);
            await iqc.SubmitAsync(Guid.NewGuid(), id, view.Etag, new(view.Snapshot.Digest), default);
            return new(purchase, iqc, reviewer, simulation, task, commit, authority, stock, policy, technical);
        }

        // 只改变当前资格答复，原件披露与其他夹具继续使用隔离库中实际签发的版本。
        private sealed class IqcTechnicalProof : IQualityTechnicalNaSourceV1
        {
            private readonly SimulatedMasterNa source = new("REAL");
            public string AuthorityOwner => source.AuthorityOwner;
            internal Func<QualityTechnicalNaReadV1, QualityTechnicalNaReadV1>? Change { get; set; }

            public async Task<QualityTechnicalNaReadV1?> ReadAuthorizedAsync(CP6.Core.EFDbContext.CP6Context db,
                Guid reader, Guid environment, string mode, EngineeringSourceRefV1 reference, bool holdCurrent, CancellationToken ct)
            {
                var proof = await source.ReadAuthorizedAsync(db, reader, environment, mode, reference, holdCurrent, ct);
                return holdCurrent && proof != null && Change != null ? Change(proof) : proof;
            }
        }
    }
}
