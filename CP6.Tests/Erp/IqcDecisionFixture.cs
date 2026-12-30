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
            IqcPolicyFixture Policy, IqcTechnicalProof Technical, QualityFixture Professional,
            IqcFamilyEvidence Family) : IAsyncDisposable
        {
            public ValueTask DisposeAsync() => Purchase.DisposeAsync();
        }

        private Task<DecisionFixture> SubmittedLeaf(bool complete = true, params IInterceptor[] probes) =>
            SubmitReceiptLeaf(CP6.Tests.Platform.TenantManagementPostgresFixture.Database, "40", complete, null, probes);

        private Task<DecisionFixture> SubmitReceiptLeaf(string database, string receiptEnd, bool complete,
            Func<Harness, OperationsOwnerV1, IQualityConsumerResultSourceV1>? stockSource, params IInterceptor[] probes) =>
            SubmitMeasuredLeaf(database, receiptEnd, complete, stockSource, null, probes);

        private async Task<DecisionFixture> SubmitMeasuredLeaf(string database, string receiptEnd, bool complete,
            Func<Harness, OperationsOwnerV1, IQualityConsumerResultSourceV1>? stockSource, int? accepted, params IInterceptor[] probes) =>
            Assert.Single(await SubmitMeasuredBatch(database, receiptEnd, complete, stockSource, accepted, probes));

        private async Task<DecisionFixture[]> SubmitMeasuredBatch(string database, string receiptEnd, bool complete,
            Func<Harness, OperationsOwnerV1, IQualityConsumerResultSourceV1>? stockSource, int? accepted,
            IInterceptor[] probes, string? splitAt = null, bool waivable = false, bool currentMove = false,
            string policyMinimum = "40", int? unitsPerBox = null,
            Func<GoodsReceiptPolicyLeafV1, DateTimeOffset>? commercialUntil = null, int purchaseDenominator = 1,
            bool deferFirstPart = false)
        {
            var commit = new IqcLostCommitReply();
            QualityFixture professional = null!;
            var purchase = await CreatePurchaseFixture(database, receiptEnd, null, async h =>
            {
                professional = await fixtures.QualitySetup(h);
            }, null, false, false, [commit, ..probes], splitAt, unitsPerBox, purchaseDenominator);
            var h = purchase.H;
            foreach (var action in new[] { "query", "add", "edit", "judge", "cancel" })
                await EngineeringAction(h, "wms-qc-inspection", action);
            if (waivable)
            {
                var body = professional.Create.Body!;
                var rule = body.Requirements.Single() with
                    { Waivable = true, WaiverBasis = professional.Document.Reference };
                professional = professional with
                    { Create = professional.Create with { Body = body with { Requirements = [rule] } } };
            }
            var policy = await PrepareIqcPolicy(h, professional, policyMinimum);
            purchase.Professional.IqcEvidence = basis =>
            {
                var mapped = policy.FreezeLeaf(basis);
                if (commercialUntil != null)
                    return mapped with { Commercial = mapped.Commercial with { ValidTo = commercialUntil(mapped) } };
                // 原夹具只验收货事件时点。移动还须让模拟商业依据覆盖当前数据库切点。
                return currentMove ? mapped with { Commercial = mapped.Commercial with { ValidTo = policy.Terms.Until } } : mapped;
            };
            await ActivateIqcPolicy(h, professional, policy, purchase.Gr);
            var authority = IqcAuthority(h);
            var receipt = purchase.Receipt;
            Assert.Equal("READY", (await purchase.Inbound.PreparePurchaseAsync(receipt.Id, purchase.Permit, receipt.ScopeTag, default)).Status);
            Assert.Equal("POSTED", (await purchase.Inbound.PostPurchaseAsync(receipt.Id, purchase.Permit, default)).Status);
            var originals = new List<GoodsReceiptPolicyLeafV1>();
            await using (var tx = await h.Db.Database.BeginTransactionAsync(IsolationLevel.Serializable))
            {
                await AuthenticationCompletionGateV1.AcquireAsync(h.Db, default);
                foreach (var part in receipt.Parts)
                    originals.Add((await purchase.Gr.HoldActualQualityBasisWithinOwnerAsync(await Read(h, authority),
                        ScopeEnvironment, receipt.Id, part.Id, default))!);
                await tx.RollbackAsync();
            }
            var document = professional.Document.Reference;
            var family = new IqcFamilyEvidence(h, originals[0].Population.Source, RegisterEmpty(originals[0].Mapping, document))
                { AdditionalReader = professional.First };
            foreach (var other in originals.Skip(1))
                family.AdditionalLeaves.Add(other.Population.Source, RegisterEmpty(other.Mapping, document));
            var simulation = new SimulatedIqcObservations(h, document);
            var stock = new IqcStockFixture(h);
            var technical = new IqcTechnicalProof();
            var qap = IqcPolicyOwner(h, professional, purchase.Gr, family, new IqcQualityResultReaderV1(h.Db, authority, [simulation]),
                stockSource?.Invoke(h, authority) ?? stock, technical);
            foreach (var registration in family.AdditionalLeaves.Values.Prepend(family.Registration))
                await QualityNative(h, (access, ct) => qap.CommitFamilyControlAsync(h.Db, access, family.Owner, registration, ct));
            var iqc = new IqcInspectionOwnerV1(h.Db, authority, ScopeFence(h), purchase.Gr, purchase.Inbound, qap, simulation);
            // 登记前核对整个发现列表。单叶路径只能有一个候选，分批路径必须恰好是预期叶集合。
            var candidates = RequireCandidates(receipt, await iqc.DiscoverAsync(new("SIM-GR-SITE", null, null), default), splitAt != null);
            var reviewer = await IndependentReviewer(h, purchase, professional, family, simulation);
            var decisions = new List<DecisionFixture>();
            foreach (var part in receipt.Parts)
            {
                var candidate = candidates.Single(c => c.Part.Id == part.Id);
                var id = (await iqc.RegisterAsync(Guid.NewGuid(), new(receipt.Id, part.Id, part.Source, candidate.ScopeTag), default)).TaskId!.Value;
                var quantity = QualityEffectCoordinatesV1.Text(InboundReceiptContractV1.Quantity(part.Quantity));
                var task = deferFirstPart && quantity == splitAt
                    ? IqcInspectionStoreV1.Decode<IqcFrozenTaskV1>(
                        (await new IqcInspectionStoreV1(h.Db, ScopeEnvironment).TaskAsync(id, default))!)
                    : await SubmitSamples(h, iqc, id, document, professional.First, complete, quantity, accepted);
                decisions.Add(new(purchase, iqc, reviewer, simulation, task, commit, authority, stock, policy, technical,
                    professional, family));
            }
            return decisions.ToArray();
        }

        private static GoodsReceiptDiscoveryLeafV1[] RequireCandidates(GoodsReceiptViewV1 receipt,
            GoodsReceiptDiscoveryPageV1 page, bool batch)
        {
            Assert.Null(page.NextCursor);
            if (!batch)
            {
                var part = Assert.Single(receipt.Parts);
                var candidate = Assert.Single(page.Items);
                Assert.Equal((receipt.Id, part.Id), (candidate.ReceiptId, candidate.Part.Id));
                return page.Items;
            }
            Assert.Equal(receipt.Parts.Length, page.Items.Length);
            Assert.Equal(receipt.Parts.Select(p => (receipt.Id, p.Id)).Order(),
                page.Items.Select(c => (c.ReceiptId, c.Part.Id)).Order());
            return page.Items;
        }

        private static async Task<IqcFrozenTaskV1> SubmitSamples(Harness h, IqcInspectionOwnerV1 iqc, Guid id,
            EngineeringSourceRefV1 document, Guid reviewer, bool complete, string receiptEnd, int? accepted)
        {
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
                        document, document, [], "CATEGORICAL", (accepted == null ? slot.MemberRange!.To == receiptEnd :
                            InboundReceiptContractV1.Quantity(slot.MemberRange!.From) >= accepted.Value)
                            ? "MISMATCH" : "MATCH", null, null, null);
                    var measurement = state.Measure(state.Slot(slot.Id), input, h.User, proof);
                    await Append("MEASURE", measurement, h.User);
                    var review = state.Review(state.Slot(slot.Id), new(slot.Id, measurement.Measurement!.Reference, "VERIFIED",
                        "隔离原观察复核"), reviewer, proof with { Actor = reviewer });
                    await Append("REVIEW", review, reviewer);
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
            return task;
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
