using System.Data;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    public sealed partial class PurchaseReceiptAdmissionPostgreSqlTests
    {
        // 两个实物根共用批号和库位。由采购原件指定库存批号，不在过账后改库存行。
        private Task<DecisionFixture[]> SharedLotBoxes(params IInterceptor[] probes) =>
            SharedLotBoxes("14", "4", 12, null, probes);

        private Task<DecisionFixture[]> SharedLotBoxes(string total, string first, int units, TimeProvider? time,
            params IInterceptor[] probes) => SharedLotBoxes(total, first, units, time, false, probes);

        private async Task<DecisionFixture[]> SharedLotBoxes(string total, string first, int units, TimeProvider? time,
            bool independentSpecification, params IInterceptor[] probes)
        {
            var commit = new IqcLostCommitReply();
            QualityFixture professional = null!;
            var purchase = await CreatePurchaseFixture(await server.CreateIsolatedDatabaseAsync(), total, null,
                async h => professional = await fixtures.QualitySetup(h), null, false, true, [commit, .. probes], first, units);
            var h = purchase.H;
            foreach (var action in new[] { "query", "add", "edit", "judge", "cancel" })
                await EngineeringAction(h, "wms-qc-inspection", action);
            var policy = await PrepareIqcPolicy(h, professional, "3", technicalExtensionDays: time == null ? 0 : 4);
            // 双时钟探针对小批使用独立的专业依据和更长的政策窗。
            var small = policy;
            if (time != null)
            {
                var binding = policy.Plan.Bindings.Single();
                if (independentSpecification)
                {
                    var create = professional.Create with { SpecificationId = Guid.NewGuid(), OperationId = Guid.NewGuid(),
                        Body = professional.Create.Body! with { Name = "小批独立验收规格" } };
                    var approved = await QualityApprove(h, professional with { Create = create }, "REAL");
                    binding = binding with { Specification = approved.Version.Reference, SpecificationControl = approved.ControlReference };
                }
                var scope = binding.Scope with { Until = binding.Scope.Until.AddDays(3), Maximum = "5" };
                var terms = policy.Terms with { AuthorizedScope = scope, Until = scope.Until };
                var na = await PublishedQualitySource(h, "MASTER", "QAP-REQ-TECHNICAL-NA-1", terms, mode: "REAL");
                var standard = await PublishedQualitySource(h, "QUALITY", "QAP-STANDARD-1", terms, mode: "REAL");
                small = new(policy.Plan with { Bindings = [binding with
                    { Scope = scope, TechnicalNa = na, TechnicalNaControl = NaControl(na, 1, true) }],
                    ProfessionalTerms = standard }, terms);
                await ActivateIqcPolicy(h, professional, small, purchase.Gr);
            }
            var commercialEnd = DateTimeOffset.UtcNow.AddHours(1);
            Assert.True(commercialEnd < policy.Terms.Until);
            purchase.Professional.IqcEvidence = basis =>
            {
                var mapped = (InboundReceiptContractV1.Quantity(basis.Commercial.Original.ReceiptQuantity) <= 5
                    ? small : policy).FreezeLeaf(basis);
                return mapped with { Commercial = mapped.Commercial with { ValidTo = commercialEnd } };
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
            family.AdditionalLeaves.Add(originals[1].Population.Source, RegisterEmpty(originals[1].Mapping, document));
            var simulation = new SimulatedIqcObservations(h, document);
            var technical = new IqcTechnicalProof();
            var qap = IqcPolicyOwner(h, professional, purchase.Gr, family, new IqcQualityResultReaderV1(h.Db, authority, [simulation]),
                new StockIqcResultSourceV1(h.Db, authority, ScopeFence(h)), technical, time: time);
            foreach (var registration in family.AdditionalLeaves.Values.Prepend(family.Registration))
                await QualityNative(h, (access, ct) => qap.CommitFamilyControlAsync(h.Db, access, family.Owner, registration, ct));
            var iqc = new IqcInspectionOwnerV1(h.Db, authority, ScopeFence(h), purchase.Gr, purchase.Inbound, qap, simulation);
            var candidates = RequireCandidates(receipt, await iqc.DiscoverAsync(new("SIM-GR-SITE", null, null), default), true);
            var reviewer = await IndependentReviewer(h, purchase, professional, family, simulation);
            var leaves = new List<DecisionFixture>();
            foreach (var part in receipt.Parts)
            {
                var candidate = candidates.Single(c => c.Part.Id == part.Id);
                var id = (await iqc.RegisterAsync(Guid.NewGuid(), new(receipt.Id, part.Id, part.Source, candidate.ScopeTag), default)).TaskId!.Value;
                var quantity = QualityEffectCoordinatesV1.Text(InboundReceiptContractV1.Quantity(part.Quantity));
                var task = await SubmitSamples(h, iqc, id, document, professional.First, true, quantity, 100);
                leaves.Add(new(purchase, iqc, reviewer, simulation, task, commit, authority, new(h), policy, technical,
                    professional, family));
            }
            await EnableCycleStock(leaves[0]);
            foreach (var leaf in leaves)
            {
                await Decide(leaf, await Approve(leaf, await Freeze(leaf, split:
                    [new("0", QualityEffectCoordinatesV1.Text(leaf.Task.BaseSlots.Length), "ACCEPTED")])));
                Assert.Equal("APPLIED", (await ApplyIssued(leaf)).State);
            }
            return leaves.ToArray();
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp1066_partial_box_void_preserves_other_root_in_live_and_report_cut()
        {
            var leaves = await SharedLotBoxes();
            await using var f = leaves.Single(x => x.Task.BaseSlots.Length == 10);
            var other = leaves.Single(x => x.Task.BaseSlots.Length == 4);
            var pool = await StockPool(f);
            Assert.Equal(pool, await StockPool(other));
            var h = f.Purchase.H;
            var controls = new SimulatedOtherRestrictions(h, pool, f.Task.StockRoot);
            var reads = new StockOperationsService(h.Db, f.Authority, null, new StockIqcRestrictionsV1(f.Author, controls));
            Task<StockSourcePageV1> Capture() => reads.CaptureSourceCutAsync(new(Guid.NewGuid(), [pool], controls.Use));
            var before = await Capture();
            Assert.Equal("168.00000000", before.Facts.Single(x => x.Pool != null).Pool!.Availability.FreeForNewClaim);
            await ApplyLeafVoid(f, 1, [new("0","20"), new("25","120")], [new("20","25")]);
            var live = await reads.AvailabilityAsync(pool);
            Assert.Equal(("COMPLETE", "168.00000000", "120.00000000", "48.00000000"),
                (live.Status, live.PhysicalQuantity, live.BlockedUnion, live.FreeForNewClaim));
            var after = await Capture();
            Assert.Equal(live, after.Facts.Single(x => x.Pool != null).Pool!.Availability);
            var spans = after.Facts.Single(x => x.Restriction?.Kind == "Quality").Restriction!.Spans;
            Assert.Contains(spans, x => x.RootId == f.Task.StockRoot && StockRmaPostingV1.Number(x.From) <= 20 &&
                StockRmaPostingV1.Number(x.To) >= 25);
            Assert.DoesNotContain(spans, x => x.RootId == other.Task.StockRoot);
            Assert.NotEmpty(await reads.ExportSourceCutAsync(after.Manifest.CutId, pool));
            Assert.Equal(before.Digest, (await reads.ReadSourceCutAsync(before.Manifest.CutId, pool)).Digest);
        }
    }
}
