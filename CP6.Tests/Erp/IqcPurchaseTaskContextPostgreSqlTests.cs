using System.Data;
using System.Globalization;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    public sealed partial class PurchaseReceiptAdmissionPostgreSqlTests
    {
        [CurrentPermissionPostgresFact]
        public async Task Wp0903_Qap_actual_40_leaf_matches_serializable_and_outer_rollback_is_atomic()
        {
            QualityFixture professional = null!;
            await using var purchase = await CreatePurchaseWithProfessional(false, async h =>
            {
                professional = await fixtures.QualitySetup(h);
            });
            var h = purchase.H;
            var receipt = purchase.Receipt;
            var part = Assert.Single(receipt.Parts);
            var basis = await PrepareIqcPolicy(h, professional);
            purchase.Professional.IqcEvidence = basis.FreezeLeaf;
            var (qap, publication) = await ActivateIqcPolicy(h, professional, basis, purchase.Gr);
            var owner = IqcAuthority(h);
            var fence = ScopeFence(h);

            Assert.Equal("READY", (await purchase.Inbound.PreparePurchaseAsync(receipt.Id, purchase.Permit,
                receipt.ScopeTag, default)).Status);
            await using (var pending = await h.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
            {
                var reader = await Read(h, owner);
                var lease = await fence.AcquireAsync(default);
                var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                    IqcPurchaseSourceV1.HoldAsync(h.Db, reader, fence, lease, purchase.Gr, purchase.Inbound, receipt.Id, part.Id, default));
                Assert.Equal((404, "NOT_FOUND_OR_NOT_VISIBLE"), (error.Status, error.Message));
                await pending.RollbackAsync();
            }
            var posted = await purchase.Inbound.PostPurchaseAsync(receipt.Id, purchase.Permit, default);
            Assert.Equal("POSTED", posted.Status);
            var postedRoot = Assert.Single(posted.StockResult!.Result!.Roots);
            Assert.Equal(40m, InboundReceiptContractV1.Quantity(postedRoot.Quantity));

            GoodsReceiptPolicyLeafV1 expected;
            await using (var legacy = await h.Db.Database.BeginTransactionAsync(IsolationLevel.Serializable))
            {
                await AuthenticationCompletionGateV1.AcquireAsync(h.Db, default);
                var reader = await Read(h, owner);
                expected = Assert.IsType<GoodsReceiptPolicyLeafV1>(await purchase.Gr.HoldActualQualityBasisWithinOwnerAsync(
                    reader, ScopeEnvironment, receipt.Id, part.Id, default));
                var isolation = await Assert.ThrowsAsync<ScopeAuthorizationExceptionV1>(() =>
                    qap.ResolveMappedSourceAsync(h.Db, reader, expected.Population.Source, expected.Population.Control,
                        part.Id.ToString("D"), [new("0", "40")], null, true, default));
                Assert.Equal("SCOPE_TRANSACTION_REQUIRED", isolation.Message);
                var publicIsolation = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                    qap.ResolvePurchaseAsync(expected.Commercial.Original with { ReceiptQuantity = "40" }, default));
                Assert.Equal("QUALITY_POLICY_CONTEXT_UNAVAILABLE", publicIsolation.Message);
                await legacy.RollbackAsync();
            }

            var evidence = new IqcFamilyEvidence(h, expected.Population.Source, RegisterEmpty(expected.Mapping, professional.Document.Reference));
            qap = IqcPolicyOwner(h, professional, purchase.Gr, evidence);
            var directory = await QualityNative(h, (access, ct) =>
                qap.CommitFamilyControlAsync(h.Db, access, evidence.Owner, evidence.Registration, ct));
            Assert.Equal(1, directory.Revision);
            Assert.Empty(directory.Heads);
            var original = await RegistrationCounts(h);
            await using (var firstAttempt = await h.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
            {
                var reader = await Read(h, owner);
                var lease = await fence.AcquireAsync(default);
                var admitted = await IqcPurchaseSourceV1.HoldAsync(h.Db, reader, fence, lease, purchase.Gr, purchase.Inbound,
                    receipt.Id, part.Id, default);
                var selected = await qap.EnlistPurchaseAdmissionAsync(h.Db, reader, admitted.Admission, expected.Population.Source,
                    expected.Population.Control, part.Source, part.Id, null, true, default);
                Assert.Equal(postedRoot, admitted.StockRoot);
                Assert.Equal(expected.Commercial with { Transaction = firstAttempt }, selected.Evidence.Commercial);
                Assert.Equal(QualityPolicyRules.Digest(expected.Mapping), QualityPolicyRules.Digest(selected.Evidence.Mapped.Mapping));
                Assert.Equal(QualityPolicyRules.Digest(expected.Population), QualityPolicyRules.Digest(selected.Evidence.Population));
                Assert.Equal("REQUIRED", selected.Selection.Resolution.Mode);
                Assert.Equal(publication.Reference, selected.Selection.Resolution.Policy);
                Assert.Equal(publication.Expected.Catalog, selected.Selection.Resolution.Catalog);
                var context = Assert.IsType<QualityTaskContextV1>(selected.Selection.Context);
                var population = expected.Population.Population;
                var origin = new QualityMapOriginV1(expected.Population.Source, expected.Population.Control);
                Assert.Equal(QualityPolicyRules.Digest(expected.Mapping with { Origin = origin }), QualityPolicyRules.Digest(context.Mapping));
                Assert.Equal("40", context.PopulationQuantity);
                Assert.Equal(population.Binding, context.Binding);
                Assert.Equal(new QualityRangeV1("0", "40"), Assert.Single(context.LocalRanges));
                Assert.Equal(population.Ranges, context.PopulationRanges);
                Assert.Equal(population.Ranges, context.CanonicalRanges);
                Assert.Equal(directory.Revision + 1, context.DirectoryRevision);
                var registered = await new QualityCurrentStoreV1(h.Db, ScopeEnvironment, "REAL")
                    .Directory(directory.Key, context.DirectoryRevision, default);
                Assert.Equal(registered!.Digest, context.DirectoryDigest);
                Assert.NotNull(context.FamilyId);
                Assert.Equal(40, Assert.Single(selected.Selection.Resolution.Sampling!).Members.Length);
                await owner.ValidateFinalAuthorityAsync(reader, h.User, default);
                Assert.Equal((original.Contexts + 1, original.Directories + 1, original.Events + 1), await RegistrationCounts(h));
                await firstAttempt.RollbackAsync();
            }
            Assert.Equal(original, await RegistrationCounts(h));

            // 并发 VOID 使用真实 GR 写入口，QAP 持锁期间最后复读原件。
            var view = await purchase.Gr.ReadReceiptAsync(receipt.Id, default);
            var correction = GrTestRef("SIMULATED_STOCK_VOID_OWNER", Guid.NewGuid().ToString("D"));
            purchase.Professional.Correction = new(h.Tenant, ScopeEnvironment, "REAL", null!, receipt.Id, 1,
                view.StockOperation!.Value, correction, [new(part.Id, [new("0", "30")], [new("30", "40")])]);
            await h.Db.Database.OpenConnectionAsync();
            var blocker = ((NpgsqlConnection)h.Db.Database.GetDbConnection()).ProcessID;
            await using var observer = new NpgsqlConnection(h.Db.Database.GetConnectionString());
            await observer.OpenAsync();
            await using var writerDb = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
            var (_, _, writer) = Owners(h, writerDb, purchase.Catalog, purchase.Professional);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            var token = timeout.Token;
            await using (var admitting = await h.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, token))
            {
                var reader = await Read(h, owner);
                var held = await IqcPurchaseSourceV1.HoldAsync(h.Db, reader, fence, await fence.AcquireAsync(token),
                    purchase.Gr, purchase.Inbound, receipt.Id, part.Id, token);
                _ = await qap.EnlistPurchaseAdmissionAsync(h.Db, reader, held.Admission, expected.Population.Source,
                    expected.Population.Control, part.Source, part.Id, null, true, token);
                var changing = writer.ApplyVoidAsync(Guid.NewGuid(), receipt.Id, view.ScopeTag, new(correction), token);
                try
                {
                    var wait = await WaitForFence(observer, blocker, "%cp6_authentication_v1.acquire()%", null, changing);
                    output.WriteLine($"真实 VOID 写者 {wait.Backend} 等待 QAP 准入事务 {blocker}。");
                    await owner.ValidateFinalAuthorityAsync(reader, h.User, token);
                    await admitting.RollbackAsync(token);
                    await changing;
                }
                finally
                {
                    if (!changing.IsCompleted) await timeout.CancelAsync();
                }
            }
            await using var afterVoid = await h.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, token);
            var afterReader = await Read(h, owner);
            var afterLease = await fence.AcquireAsync(token);
            var hidden = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => IqcPurchaseSourceV1.HoldAsync(
                h.Db, afterReader, fence, afterLease, purchase.Gr, purchase.Inbound, receipt.Id, part.Id, token));
            Assert.Equal((404, "NOT_FOUND_OR_NOT_VISIBLE"), (hidden.Status, hidden.Message));
        }

        private static OperationsOwnerV1 IqcAuthority(Harness h, bool transfer = false, GrResumeIdentityV1? worker = null)
        {
            var catalog = new AuthorizationCatalogStoreV1();
            RegisterQualityPolicyCatalog(catalog);
            if (transfer)
                foreach (var resource in new[] { OperationsOwnerV1.TransferRequest, OperationsOwnerV1.InventoryIdentity })
                {
                    catalog.RegisterScope(resource, resource, [1, 2, 3, 4, 5], 5);
                    catalog.RegisterFields(resource, []);
                }
            foreach (var resource in new[] { OperationsOwnerV1.Receipt, OperationsOwnerV1.Stock, OperationsOwnerV1.InboundQc })
            {
                catalog.RegisterScope(resource, resource, [1, 2, 3, 4, 5], 5);
                catalog.RegisterFields(resource, resource == OperationsOwnerV1.InboundQc ? [] : [new("UnitPrice", "单价")]);
            }
            catalog.Seal();
            return worker?.Owner(h.Db, catalog.Capture) ??
                new(h.Db, new OperationsHttp { HttpContext = h.Http }, _ => Task.FromResult(h.User), catalog.Capture);
        }

        private static Task<OperationsAccessV1> Read(Harness h, OperationsOwnerV1 owner) => ReadQuality(h, owner);

        private static async Task<OperationsAccessV1> ReadQuality(Harness h, OperationsOwnerV1 owner) =>
            new(h.Db, owner, await owner.AuthorityAsync(OperationsOwnerV1.Quality, "query", default));

        private sealed record IqcPolicyFixture(QualityPolicyInputV1 Plan, QualitySourceOriginalV1 Terms)
        {
            internal GoodsReceiptPolicyLeafV1 FreezeLeaf(GoodsReceiptPolicyLeafV1 basis)
            {
                var binding = Assert.Single(Plan.Bindings);
                var unit = binding.Scope.PopulationUnit;
                var quantity = InboundReceiptContractV1.Quantity(basis.Commercial.Original.ReceiptQuantity);
                var end = QualityEffectCoordinatesV1.Text(quantity);
                var range = new QualityRangeV1("0", end);
                var document = Terms.Reason;
                var members = Enumerable.Range(0, checked((int)quantity)).Select(i =>
                    new QualityMemberV1($"隔离实物-{i}", new(i.ToString(CultureInfo.InvariantCulture),
                        (i + 1).ToString(CultureInfo.InvariantCulture)), document)).ToArray();
                var population = basis.Population.Population with
                {
                    Binding = binding, PopulationQuantity = end, Ranges = [range], UnitKind = "DISCRETE",
                    MemberSet = document, Members = members, Membership = QualityPolicyOwnerV1.Membership(members)
                };
                return basis with
                {
                    Commercial = basis.Commercial with { Control = document, CommercialPolicy = document, SourceUnit = unit },
                    Population = basis.Population with { Control = document, Population = population },
                    Mapping = basis.Mapping with
                    {
                        LocalUnit = unit, CanonicalUnit = unit, LocalExtent = end, Segments = [new(range, range)],
                        SourceMapping = document, EffectMapping = document, AliasHead = document, OrdinaryPath = document,
                        Originals = [document]
                    }
                };
            }
        }

        private static async Task<IqcPolicyFixture> PrepareIqcPolicy(Harness h, QualityFixture professional,
            string minimum = "40", int technicalExtensionDays = 0)
        {
            var specification = await QualityApprove(h, professional, "REAL");
            foreach (var action in new[] { "query", "add", "policy-draft", "plan-approve", "policy-approve", "policy-control" })
                await EngineeringAction(h, OperationsOwnerV1.Quality, action);
            await GrantUomProfile(h);
            var unit = (await MakeUnit(Units(h), BaseUnit("SIM-IQC-EA", "COUNT", 0))).Reference;
            var source = specification.Version.Body;
            var document = professional.Document.Reference;
            var end = DateTimeOffset.UtcNow.AddHours(12);
            var scope = new QualityPolicyScopeV1(source.Product, source.Site, "IQC", "PURCHASE_RECEIPT",
                source.Purposes.Single(), unit, minimum, "100", DateTimeOffset.UnixEpoch, end, null, document, null, null, null);
            var rule = new QualityCharacteristicV1(Assert.Single(source.Requirements).Id, "FULL_COUNT", document, "ALL", [], null);
            var terms = new QualitySourceOriginalV1(scope.Product, scope.Site, scope.Stage, scope.SourceKind, scope.Purpose,
                scope.From, end, [document], document, document, "NONCONSUMPTIVE", [rule], null, scope);
            var authority = await PublishedQualitySource(h, "MASTER", "QAP-REQ-TECHNICAL-NA-1",
                terms with { Until = end.AddDays(technicalExtensionDays) }, mode: "REAL");
            var standard = await PublishedQualitySource(h, "QUALITY", "QAP-STANDARD-1", terms, mode: "REAL");
            var binding = new QualityTechnicalBindingV1(scope, specification.Version.Reference, specification.ControlReference,
                null, authority, null, null, NaControl(authority, 1, true));
            return new(new("隔离环境来料原标签全检", "REQUIRED", [binding], standard, [rule], null, null, null), terms);
        }

        private static async Task<(QualityPolicyOwnerV1, QualityPolicyViewV1)> ActivateIqcPolicy(Harness h, QualityFixture professional,
            IqcPolicyFixture source, GoodsReceiptProviderV1 provider)
        {
            var author = IqcPolicyOwner(h, professional, provider);
            var reviewer = IqcPolicyOwner(DecisionActor(h, professional.First), professional, provider);
            var fixture = new PolicyFixture(professional, source.Plan, source.Terms, author, reviewer);
            var approved = await PolicyApproved(fixture, "PLAN", source.Plan);
            var plan = await PolicyStep(author, approved, "FREEZE");
            var input = source.Plan with { ProfessionalTerms = null, Characteristics = null, Plan = plan.Reference };
            var policy = await PolicyApproved(fixture, "POLICY", input);
            return (author, await PolicyStep(author, policy, "ACTIVATE"));
        }

        private static QualityPolicyOwnerV1 IqcPolicyOwner(Harness h, QualityFixture professional, GoodsReceiptProviderV1 provider,
            IqcFamilyEvidence? family = null, IQualityConsumerResultSourceV1? result = null,
            IQualityConsumerResultSourceV1? stockResult = null, IQualityTechnicalNaSourceV1? technical = null,
            IQualityPolicyPopulationSourceV1? population = null, TimeProvider? time = null)
        {
            var owner = PolicyAuthority(h);
            var fence = ScopeFence(h);
            var baseline = Baselines(h, professional.Files);
            return new(h.Db, owner, fence, new("REAL"), Specifications(h, professional.Files, "REAL"), baseline,
                new(h.Db, owner, fence, baseline, new("REAL")), Documents(h, professional.Files), time,
                technicalAuthorities: [technical ?? new SimulatedMasterNa("REAL")], populationSources: [population ?? provider],
                evidenceSources: family == null ? [] : [family], familySources: family == null ? [] : [family],
                consumerResults: result == null ? [] : stockResult == null ? [result] : [result, stockResult]);
        }

        private static async Task<(int Contexts, int Directories, int Events)> RegistrationCounts(Harness h) => (
            await h.Db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM cp6_quality_policy_v1.task_contexts").SingleAsync(),
            await h.Db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM cp6_quality_policy_v1.family_cuts").SingleAsync(),
            await h.Db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM cp6_quality_policy_v1.family_outbox").SingleAsync());

        // 只为隔离环境提供已登记 GR 域与目录首次登记的准确专业原件。
        private sealed class IqcFamilyEvidence(Harness h, EngineeringSourceRefV1 domain, QualityFamilyChangeV1 registration)
            : IQualityPolicyEvidenceSourceV1, IQualityFamilyChangeSourceV1
        {
            internal Guid? AdditionalReader { get; init; }
            public string SourceOwner => domain.Owner;
            public string Owner => "QA-IQC";
            internal QualityFamilyChangeV1 Registration => registration;
            internal EngineeringSourceRefV1 Domain => domain;
            internal Dictionary<EngineeringSourceRefV1, QualityFamilyChangeV1> AdditionalLeaves { get; } = [];

            private bool Available(CP6Context db, Guid actor, Guid environment, string mode) =>
                ReferenceEquals(db, h.Db) && db.CurrentTenantId == h.Tenant && db.Database.CurrentTransaction != null &&
                (actor == h.User || actor == AdditionalReader) && environment == ScopeEnvironment && mode == "REAL";

            public Task<bool> CanReadOriginalAsync(CP6Context db, Guid actor, Guid environment, string mode,
                EngineeringSourceRefV1 reference, CancellationToken ct) =>
                Task.FromResult(Available(db, actor, environment, mode) && (reference == domain || AdditionalLeaves.ContainsKey(reference)));

            public Task<QualityAuthorizedFamilyChangeV1?> HoldAuthorizedChangeAsync(CP6Context db, Guid actor,
                Guid environment, string mode, Guid request, CancellationToken ct)
            {
                var original = AdditionalLeaves.Values.Append(registration).SingleOrDefault(r => r.RequestKey == request);
                return Task.FromResult<QualityAuthorizedFamilyChangeV1?>(actor == h.User && Available(db, actor, environment, mode) &&
                    original != null ? new(original, db.Database.CurrentTransaction!, h.Tenant, environment, mode) : null);
            }
        }
    }
}
