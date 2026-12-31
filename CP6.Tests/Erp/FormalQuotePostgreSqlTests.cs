using System.Data.Common;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Oa;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Sys;
using CP6.Tests.Platform;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private sealed class DemoQuoteHost(Guid tenant, Guid actor, Guid voter, Guid environment, Guid quote,
        QuoteBodyV1 intended, QuoteSourcesV1 starting, string evidence = "DEMO") :
        IQuoteCommercialSourceV1, IQuoteDecisionSourceV1, IQuotePartnerOriginV1
    {
        internal QuotePartnerOriginV1? Origin;
        public QuotePartnerOriginV1? AtCreation(Guid operation) => Origin?.Creation == operation ? Origin : null;
        public async Task<QuotePartnerOriginV1?> HoldOriginAsync(CP6Context db, NpgsqlTransaction transaction,
            Guid root, Guid creation, CancellationToken ct)
        {
            if (root != quote || !Enabled || tenant != db.CurrentTenantId ||
                transaction != db.Database.CurrentTransaction?.GetDbTransaction()) return null;
            await Lock(db, ct);
            return AtCreation(creation);
        }
        internal QuoteSourcesV1 Sources = starting;
        internal bool Enabled = true;
        internal Guid? AdditionalOperator;
        internal bool IsCurrent = true;
        internal QuoteWorkflowOriginalV1? Decision;
        internal Func<Task>? AtObservation;
        internal int Reads;
        private string LockKey => $"DEMO-quote-price/{tenant:D}/{environment:D}/{quote:D}";

        internal Task Lock(CP6Context context, CancellationToken ct) => OwnerAdmissionLocksV1.Hold(context, LockKey,
            () => context.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended({LockKey}, 0))", ct), ct);

        internal async Task Change(CP6Context writer, QuoteSourcesV1 sources)
        {
            await using var transaction = await writer.Database.BeginTransactionAsync();
            await Lock(writer, default);
            Sources = sources;
            await transaction.CommitAsync();
        }

        public Task<bool> HoldScopeAsync(CP6Context context, NpgsqlTransaction transaction, Guid environmentId, Guid actorId,
            string legalEntityKey, string baseCd, string staffCd, string mode, CancellationToken ct) =>
            Task.FromResult(Enabled && (actorId == actor || actorId == voter || actorId == AdditionalOperator) && environmentId == environment &&
                mode == evidence && context.CurrentTenantId == tenant && legalEntityKey == intended.LegalEntityKey &&
                baseCd == intended.BaseCd && staffCd == intended.StaffCd &&
                ReferenceEquals(transaction, context.Database.CurrentTransaction?.GetDbTransaction()));

        public async Task<QuoteCandidatesV1> CandidatesAsync(CP6Context context, NpgsqlTransaction transaction,
            QuoteSourceRequestV1 request, CancellationToken ct)
        {
            var observed = await ObserveAsync(context, transaction, request, ct);
            if (observed is not { State: "CURRENT" } || request.Body.Lines.Length != 1)
                return new(evidence, Digest(request), "UNPROVEN", []);
            var source = observed.Sources.Lines.Single();
            var selected = request.Body.Lines.Single() with
            {
                Product = source.Product, ProductType = source.ProductType, Unit = source.Unit.UnitKey,
                UnitPrice = source.Price!.UnitPrice, PriceSource = "OWNER_PRICE", PriceRef = source.Price.Reference
            };
            return new(evidence, Digest(request), "COMPLETE", [new("模拟服务价", request.Body with
            {
                Customer = Sources.Customer, Currency = Sources.CurrencyCode, Lines = [selected]
            })]);
        }

        public async Task<QuoteObservationV1?> ObserveAsync(CP6Context context, NpgsqlTransaction transaction,
            QuoteSourceRequestV1 request, CancellationToken ct)
        {
            if (!await HoldScopeAsync(context, transaction, request.EnvironmentId, request.ActorId, request.Body.LegalEntityKey,
                request.Body.BaseCd, request.Body.StaffCd, evidence, ct) || request.QuoteId != quote ||
                request.TenantId != tenant || request.Purpose != "QUOTE_READ" || request.BodyDigest != Digest(request.Body))
                return null;
            await Lock(context, ct);
            Reads++;
            if (AtObservation != null) await AtObservation();
            return new(evidence, IsCurrent ? "CURRENT" : "WITHDRAWN", Digest(request), Digest(Sources), Sources, true);
        }

        public async Task<QuoteWorkflowOriginalV1?> HoldAsync(CP6Context context, NpgsqlTransaction transaction,
            Guid environmentId, Guid submission, Guid decision, CancellationToken ct)
        {
            if (context.CurrentTenantId != tenant || environmentId != environment ||
                !ReferenceEquals(transaction, context.Database.CurrentTransaction?.GetDbTransaction())) return null;
            await Lock(context, ct);
            return Decision;
        }

        internal Guid Vote(QuoteReviewV1 review, Guid? by = null, bool approve = true)
        {
            var principal = by ?? voter;
            var submission = review.Submission!;
            var decision = Guid.NewGuid();
            var role = "COMMERCIAL";
            var task = Guid.NewGuid();
            var requirements = new[] { approve ? "erp.quote.human-approvals/1" : "erp.quote.explicit-rejection/1" };
            var evidence = ApprovalCanonicalV2.Bytes(new
            {
                profile = "oa.app.decision-evidence/2.0", decisionId = decision, decisionPolicyVersion = review.Policy,
                frozenPolicy = Sources.Policy, satisfiedRequirementIds = requirements,
                votes = new[] { new { taskId = task, approved = approve, authority = new { principalId = principal, actualHandlerId = principal } } }
            });
            var now = review.SubmittedAt;
            ApprovalRefV2 Proof(string version) => new("Main Workflow", decision.ToString("D"), version);
            var terminal = JsonSerializer.SerializeToElement(new
            {
                kind = "HUMAN_TASK", decisionPrincipalId = principal, actualHandlerId = principal, taskId = task,
                onBehalfOfId = (Guid?)null, grantId = (Guid?)null, grantRevision = (string?)null, roleKey = role,
                permissionEvidenceRef = Proof("permission/1"), sodEvidenceRef = Proof("sod/1"), occurredAt = now
            }, ApprovalBindingOwnerV2.Json);
            var envelope = new ApprovalDecisionEnvelopeV2("oa.app/2.0", submission.Scope, Guid.NewGuid(), decision,
                submission.SubmissionId, "1", "Main Workflow", submission.Subject.BusinessOwner, submission.SubmissionId,
                Guid.NewGuid(), submission.Subject, submission.Policy, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), null,
                null, approve ? "APPROVED" : "REJECTED", "HUMAN", now, terminal, Proof("evidence/1"),
                ApprovalCanonicalV2.Digest(evidence), requirements, "隔离模拟人工审查", Proof("result/1"), null!);
            var node = JsonNode.Parse(ApprovalCanonicalV2.Bytes(envelope))!.AsObject();
            node.Remove("payloadDigest");
            var raw = ApprovalCanonicalV2.Bytes(envelope with { PayloadDigest = ApprovalCanonicalV2.Digest(ApprovalCanonicalV2.Bytes(node)) });
            Decision = new(raw, Encoding.UTF8.GetString(evidence), ApprovalCanonicalV2.Hash(evidence), "DEMO");
            return decision;
        }
    }

    private sealed record DemoQuote(FormalQuoteOwnerV1 Owner, DemoQuoteHost Host, QuoteBodyV1 Body,
        QuoteEngineeringV1 Technical, QuoteReceiptV1 Created, QuoteClock Clock, QuoteApprovalParticipantV1 Approval,
        IDataProtectionProvider Protection, OperationsOwnerV1 Authority, AuthorizationCatalogStoreV1 Catalog, Guid Reviewer)
    {
        internal Guid Root => Created.State.QuoteId;
        internal QuoteCommandV1 Command(QuoteReceiptV1 head, string action) =>
            new(Guid.NewGuid(), Root, action, head.ETag, "隔离模拟报价");
        internal async Task<QuoteReceiptV1> Save()
        {
            var input = Body with { Customer = null, Currency = null, Lines = [Body.Lines[0] with
                { Product = null, PriceRef = null, UnitPrice = null, PriceSource = null }] };
            var candidate = Assert.Single(await Owner.CandidatesAsync(Root, Created.ETag, input));
            Assert.Equal(Digest(Body), Digest(candidate.Body));
            var selected = await Owner.SelectAsync(Root, Created.ETag, candidate.Body);
            Assert.Equal("10000", selected.Totals.Net);
            return await Owner.ExecuteAsync(Command(Created, "SAVE") with { Body = Body, Context = selected.Context });
        }
        internal async Task<QuoteReceiptV1> Submit() =>
            await Owner.ExecuteAsync(Command(await Save(), "SUBMIT") with { Engineering = Technical });
        internal async Task<QuoteReceiptV1> Decide(QuoteReceiptV1 review, Guid? voter = null, bool approve = true)
        {
            var original = review.State.Review!;
            var id = Host.Vote(original, voter, approve);
            return await Owner.ExecuteAsync(Command(review, "RECEIVE") with { SubmissionId = original.SubmissionId, DecisionId = id });
        }
        internal async Task<QuoteReceiptV1> Apply(QuoteReceiptV1 decided) =>
            await Owner.ExecuteAsync(Command(decided, "APPLY") with
            {
                SubmissionId = decided.State.Review!.SubmissionId, DecisionId = decided.State.Review.DecisionId
            });
    }

    private static async Task<DemoQuote> FormalService(Harness harness, EstimateSheetPriceFixture? estimate = null,
        QuoteFixture? registered = null, bool real = false, DirectCustomer? direct = null, DirectFx? fx = null,
        DirectPath path = DirectPath.Standard, QuoteIntake? intake = null, EngineeringQuoteConditionV1[]? conditions = null,
        bool overnight = false, Func<QuoteBodyV1, QuoteSourcesV1, (QuoteBodyV1, QuoteSourcesV1)>? configure = null)
    {
        var fixture = registered ?? (estimate == null ? await ServiceQuote(harness) : await QuoteWithEstimatePolicy(harness));
        var original = fixture.Query.Subject;
        foreach (var action in new[] { "query", "edit", "add", "confirm" })
            await EngineeringAction(harness, FormalQuoteOwnerV1.Resource, action);
        if (real) await EngineeringAction(harness, FormalQuoteOwnerV1.Resource, "negotiate");
        var voter = new Sys_User { UserName = "demo-quote-reviewer", RoleId = 72 };
        harness.Db.Sys_Users.Add(voter);
        harness.Db.Sys_RoleDataScopes.Add(new() { RoleId = 72, ResourceKey = FormalQuoteOwnerV1.Resource, ScopeType = 5 });
        await harness.Db.SaveChangesAsync();
        harness.Db.ChangeTracker.Clear();
        var catalog = new AuthorizationCatalogStoreV1();
        catalog.RegisterScope(FormalQuoteOwnerV1.Resource, "正式报价", [1, 2, 3, 4, 5], 1);
        catalog.RegisterFields(FormalQuoteOwnerV1.Resource, [new("Amount", "报价金额"), new("UnitPrice", "报价单价")]);
        if (estimate != null)
        {
            catalog.RegisterScope(EstimateSheetPriceOwnerV2.Resource, "估算", [1, 2, 3, 4, 5], 1);
            catalog.RegisterFields(EstimateSheetPriceOwnerV2.Resource, [new("Amount", "金额"), new("UnitPrice", "单价")]);
            catalog.RegisterScope(OperationsOwnerV1.BusinessPartner, "伙伴", [1, 2, 3, 4, 5], 5);
            catalog.RegisterFields(OperationsOwnerV1.BusinessPartner, BusinessPartnerWorkspaceV1.PermissionFields);
            foreach (var resource in new[] { OperationsOwnerV1.CurrencyPolicy, OperationsOwnerV1.UomProfile, OperationsOwnerV1.Product })
            {
                catalog.RegisterScope(resource, resource, [1, 2, 3, 4, 5], 5);
                catalog.RegisterFields(resource, []);
            }
        }
        catalog.Seal();
        var authority = new OperationsOwnerV1(harness.Db, new OperationsHttp { HttpContext = harness.Http },
            _ => Task.FromResult(harness.User), catalog.Capture);
        var (body, sources) = FormalQuoteRulesTests.Service(original.Product, fixture.Clock.Now);
        if (overnight)
        {
            var line = sources.Lines.Single();
            var through = fixture.Clock.Now.AddDays(2);
            sources = sources with { ValidUntil = through, Lines = [line with { Price = line.Price! with { ValidUntil = through } }] };
        }
        if (direct != null)
        {
            var customer = new QuoteRefV1("Main.BP", direct.Id, direct.Identity.Version, direct.Identity.Digest, "QUOTE_READ");
            var selection = sources.Lines.Single();
            body = body with { LegalEntityKey = DirectLegal, BaseCd = "BPA", StaffCd = "PRICE", Customer = customer };
            sources = sources with { Customer = customer, CustomerKey = direct.Code,
                Lines = [selection with { Price = selection.Price! with { BpId = direct.Id } }] };
        }
        else if (estimate != null)
            (body, sources) = await BindQuoteEstimate(estimate, body, sources);
        if (real && direct == null) sources = sources with { CustomerKey = estimate!.SourceFixture.Customer };
        if (fx != null) sources = sources with { Fx = fx.Basis };
        if (intake != null) body = body with { ManualOriginReason = intake.Reason };
        if (conditions != null) body = body with { Mode = "CONDITIONAL_FORMAL" };
        if (configure != null) (body, sources) = configure(body, sources);
        var mode = real ? "REAL" : "DEMO";
        var host = new DemoQuoteHost(harness.Tenant, harness.User, voter.Id, ScopeEnvironment, original.QuoteId, body, sources, mode);
        var protection = real ? estimate!.SourceFixture.Protection : new EphemeralDataProtectionProvider();
        var fence = ScopeFence(harness);
        var services = new ServiceCollection();
        services.AddSingleton(harness.Db);
        services.AddSingleton(fence);
        services.AddSingleton(authority);
        services.AddSingleton<IDataProtectionProvider>(protection);
        services.AddSingleton<TimeProvider>(fixture.Clock);
        services.AddSingleton(new CP6.Core.Services.Mes.QualitySpecificationRuntimeV1(mode));
        services.AddSingleton<IEngineeringQuoteOwnerV1>(conditions == null ? fixture.Owner :
            new ConditionalEngineering(fixture, conditions));
        services.AddSingleton<IQuoteCommercialSourceV1>(host);
        if (real)
        {
            services.AddSingleton<IQuoteDecisionSourceV1>(new QuoteDecisionSourceV1(new(harness.Db, fence)));
            services.AddSingleton(intake == null ? UseWorkspace(harness, harness.Db, protection, ScopeEnvironment.ToString("D"))
                : MappingService(harness, harness.Db, protection, intake.Mapping));
            if (intake != null) services.AddSingleton<CP6.Core.Services.ErpIntegration.ICommercialIntakeV1>(intake.Service);
            if (direct?.Finance != null) services.AddSingleton<IQuoteFinanceContextV1>(direct.Finance);
            if (fx != null)
            {
                services.AddSingleton<IQuoteFinanceContextV1>(fx.Ledger);
                services.AddSingleton(fx.Owner);
            }
        }
        else services.AddSingleton<IQuoteDecisionSourceV1>(host);
        services.AddSingleton<IQuotationService>(new QuotationService(harness.Db));
        if (estimate != null) services.AddSingleton(estimate.Estimate);
        services.AddScoped<QuoteApprovalParticipantV1>();
        services.AddScoped<FormalQuoteOwnerV1>();
        using var provider = services.BuildServiceProvider();
        using var request = provider.CreateScope();
        var owner = request.ServiceProvider.GetRequiredService<FormalQuoteOwnerV1>();
        var approval = request.ServiceProvider.GetRequiredService<QuoteApprovalParticipantV1>();
        var incomplete = body with { Customer = null, Currency = null, Lines = [], EngineeringLineId = null };
        var operation = Guid.NewGuid();
        if (real && path != DirectPath.Legacy)
            host.Origin = new("Main.QTN", Guid.NewGuid(), 9007199254740993, Digest(incomplete), "MANUAL",
                harness.Tenant, ScopeEnvironment, mode, body.LegalEntityKey, original.QuoteId, body.OfferKey, operation,
                harness.User, Digest(body.ManualOriginReason), body.Customer!.Id,
                path == DirectPath.Deadline ? DateTimeOffset.UtcNow.AddSeconds(16) :
                DateTimeOffset.FromUnixTimeMilliseconds(fixture.Clock.Now.AddHours(overnight ? 48 : 1).ToUnixTimeMilliseconds()));
        if (path == DirectPath.Intake)
            host.Origin = host.Origin! with { Kind = "INTAKE", IntakeId = Guid.NewGuid().ToString("D"), AccountId = Guid.NewGuid() };
        if (intake != null) host.Origin = intake.Bind(host.Origin!);
        var created = await owner.ExecuteAsync(new(operation, original.QuoteId, "CREATE", null,
            intake?.Reason ?? "直接服务报价", incomplete));
        var selected = await owner.SelectAsync(original.QuoteId, created.ETag, body);
        if (conditions != null)
            return new(owner, host, body, new(fixture.Query.Policy, new("ENG.REV", original.QuoteId, "1",
                Digest(conditions), "QUOTE_READ")), created, fixture.Clock, approval, protection, authority, catalog, voter.Id);
        var finding = fixture.Command.Finding! with { Subject = selected.Subject };
        var proof = await fixture.Owner.SubmitAsync(new(Guid.NewGuid(), estimate == null ? fixture.Query.Decision : null,
            "校准工时正式报价", Finding: finding));
        return new(owner, host, body, new(fixture.Query.Policy, proof.Reference), created, fixture.Clock, approval, protection,
            authority, catalog, voter.Id);
    }

    private static async Task<QuoteFixture> QuoteWithEstimatePolicy(Harness harness, bool realWithRegisteredScope = false,
        bool allowsNoEstimate = false, bool overnight = false)
    {
        if (!realWithRegisteredScope) await RegisterScope(harness);
        await GrantEngineering(harness);
        await EngineeringAction(harness, "space-site", "query");
        await EngineeringAction(harness, "erp-product", "confirm-engineering");
        await EngineeringAction(harness, "erp-fsc-checklist", "issue");
        var specification = await MakeEngineering(harness, EngineeringInput() with
        {
            Category = "SERVICE", Name = "现场服务", Definition = "按件检验并出具记录", IdentificationSource = "隔离模拟服务清单"
        });
        var candidate = await MappingCandidate(harness, specification, "ESTQTN");
        var mappings = new EngineeringProductMappingService(harness.Db, CandidateAuthority(harness));
        var revision = await harness.Db.Database.SqlQuery<long>($"""
            SELECT revision AS "Value" FROM main_bp.scopes
            WHERE tenant_id={harness.Tenant} AND legal_entity_key='PRICE-L' AND enabled
            """).SingleAsync();
        var legal = new EngineeringMappingLegalEntityV1("PRICE-L",
            revision.ToString(System.Globalization.CultureInfo.InvariantCulture), "估算测试租户现行法人范围");
        var draft = await mappings.CommandAsync(MappingDraft(candidate with { LegalEntity = legal }));
        var mapping = await ConfirmReviewedMapping(mappings, await mappings.ReadAsync(draft.ObjectId, draft.Version));
        var clock = new QuoteClock();
        var owner = realWithRegisteredScope ? RealEngineering(harness, clock) : QuoteOwner(harness, clock);
        var product = mapping.Candidate.BusinessRef!;
        var policy = new EngineeringQuotePolicyV1("PRICE-L", "SERVICE", product, mapping.Candidate.EngineeringRef,
            mapping.Reference, clock.Now.AddDays(-1), clock.Now.AddDays(overnight ? 3 : 1), allowsNoEstimate, null, null);
        var published = await owner.SubmitAsync(new(Guid.NewGuid(), null, "必须引用估算的模拟服务", Policy: policy));
        var subject = new EngineeringQuoteSubjectV1(harness.Tenant, ScopeEnvironment, "PRICE-L", Guid.NewGuid(),
            "EST-OFFER", "CUSTOMER", Guid.NewGuid(), 1m, "EA", new(2027, 5, 1), new string('a', 64), product,
            "SERVICE", "STANDARD_FORMAL", true);
        var finding = new EngineeringQuoteFindingV1(subject, published.Reference, clock.Now.AddHours(overnight ? 48 : 2),
            "NOT_APPLICABLE", null, null);
        var command = new EngineeringQuoteSubmissionV1(Guid.NewGuid(), null, "模拟服务", Finding: finding);
        return new(owner, new(subject, harness.User, "SEAL", "QTN-EST", published.Reference, null!), command, policy, clock);
    }

    private static async Task<(QuoteBodyV1, QuoteSourcesV1)> BindQuoteEstimate(EstimateSheetPriceFixture fixture,
        QuoteBodyV1 body, QuoteSourcesV1 sources)
    {
        var owner = fixture.Estimate;
        var master = body.Lines[0].Product!;
        var customer = fixture.Versions[0].Customer;
        var (draft, run) = await SealSource(fixture,
            new(master.Owner, master.Id.ToString("D"), master.Version, master.Digest, "PRODUCT"),
            customer: new(customer.Owner, customer.Id.ToString("D"), customer.Version, customer.Digest, "CUSTOMER"));
        var receipt = (await owner.SealAsync(draft.EstimateId, Guid.NewGuid(), draft.ETag,
            await PrepareSeal(owner, draft, run, "报价估算联验"))).Receipt;
        var projection = await fixture.Price.ReadForEstimate((access, token) =>
            owner.QuoteBasis(access, receipt.Version, token), default, true);
        var tier = projection.Basis.Tiers.First();
        var basis = new QuoteEstimateV1(receipt.Version, 1, tier.Slot, run.Result.AssumptionBindings,
            receipt.DisclosureDigest!, projection.Basis.SourceSetDigest);
        var partner = new QuoteRefV1("Main.BP", customer.Id, customer.Version, customer.Digest, "QUOTE_READ");
        var line = body.Lines[0] with { Quantity = tier.Quantity, Unit = tier.Unit, Estimate = basis, UnitPrice = "10000" };
        var selection = sources.Lines[0];
        var price = selection.Price! with { BpId = customer.Id, Unit = tier.Unit, Currency = tier.Currency, UnitPrice = "10000" };
        return (body with { LegalEntityKey = draft.LegalEntityKey, BaseCd = draft.BaseCd, Currency = tier.Currency,
            StaffCd = "PRICE", Customer = partner, Lines = [line] },
            sources with { Customer = partner, CurrencyCode = tier.Currency, Policy = sources.Policy with { AllowNoEstimate = false },
                Lines = [selection with { Price = price, Unit = selection.Unit with { UnitKey = tier.Unit, Dimension = "COUNT" } }] });
    }

    [CurrentPermissionPostgresFact]
    public async Task FormalQuote_real_EST_adoption_disclosure_and_FSC_exact_dual_guard()
    {
        var trace = new QuoteRootCounter();
        await using var harness = await Seed(trace);
        var fixture = await PrepareEstimateSheetPrices(harness, materialCount: 1);
        var demo = await FormalService(harness, fixture);
        var applied = await demo.Apply(await demo.Decide(await demo.Submit()));
        trace.Order.Clear();
        var current = await demo.Owner.ExecuteAsync(demo.Command(applied, "SEAL"));
        Assert.Equal(new[] { "price", "estimate", "quote" }, trace.Order.Distinct());
        var version = current.State.Version!;
        var usage = Assert.Single(version.Usages);
        Assert.Equal("QUOTE_BASIS", usage.Purpose);
        Assert.Equal(version.Digest, usage.Consumer.Digest);
        var relation = Assert.Single(version.Content.Disclosures);
        Assert.Equal(relation.Version, usage.Version);
        Assert.Equal(demo.Body.Lines[0].Estimate!.DisclosureDigest, relation.Disclosure.Digest);
        var projection = await fixture.Price.ReadForEstimate((access, token) =>
            fixture.Estimate.QuoteBasis(access, usage.Version, token), default, true);
        var fields = new[] { "body.title", "result.currency", "result.outputUnit" };
        var fact = EstimateSheetPriceOwnerV2.FactDigest(projection.Original, fields);
        var subject = new EstimateFactSubjectV2(harness.Tenant, demo.Body.LegalEntityKey, demo.Body.BaseCd,
            new(Guid.NewGuid(), "1", fact), FormalQuoteOwnerV1.FactQuote(version), relation.Relation, relation.Detail, usage.Version);
        async Task Hold(EstimateFactSubjectV2 selected) => await demo.Authority.ExecuteAsync(FormalQuoteOwnerV1.Resource,
            "confirm", true, async (access, token) =>
            {
                var request = new EstimateFactRequestV2("ERPFSC-X1-R2-FG1", Guid.NewGuid(), "EST_FACT_READ", Guid.NewGuid(),
                    Guid.NewGuid(), version.Digest, fact, access.ReadScopeVersion, selected, 1, projection.Basis.SourceSetDigest,
                    fact, fields, FormalQuoteOwnerV1.FactHead(current.State), "FSC_DOCUMENT_SNAPSHOT_READ");
                var pair = await demo.Owner.HoldExactAsync(access,
                    request with { GuardRole = "QTN_RELATION_FACT", GuardRequestId = Guid.NewGuid() }, request, token);
                Assert.True(pair.Quote.HeldUntilTransactionEnd && pair.Estimate.HeldUntilTransactionEnd);
                Assert.Equal(pair.Quote.SubjectEcho, pair.Estimate.SubjectEcho);
                return true;
            });
        trace.Order.Clear();
        await Hold(subject);
        Assert.Equal(new[] { "estimate", "quote" }, trace.Order.Distinct());
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Hold(subject with
            { SourceDetailRef = subject.SourceDetailRef with { Owner = "Main.EST" } }));
        await demo.Owner.ExecuteAsync(demo.Command(current, "REVISE"));
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Hold(subject));
    }

    [CurrentPermissionPostgresFact]
    public async Task FormalQuote_service_exact_owner_price_real_I07_decision_application_seal_and_successor()
    {
        await using var harness = await Seed();
        var demo = await FormalService(harness);
        var before = await harness.Db.Orders.CountAsync();
        Assert.Equal("QUOTE_SOURCES_REQUIRED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            demo.Owner.ExecuteAsync(demo.Command(demo.Created, "SUBMIT") with { Engineering = demo.Technical }))).Message);
        var review = await demo.Submit();
        Assert.Equal("QUOTE_REVIEW_SEPARATION", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            demo.Decide(review, harness.User))).Message);
        var decided = await demo.Decide(review);
        Assert.Equal("DECIDED", decided.State.Phase);
        Assert.Null(decided.State.Review!.Application);
        Assert.Null(decided.State.Version);
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => demo.Owner.ExecuteAsync(demo.Command(decided, "SEAL")));
        var applied = await demo.Apply(decided);
        Assert.Equal("APPROVED", applied.State.Phase);
        Assert.Equal("APPLIED", applied.State.Review!.Application!.Application);
        Assert.Null(applied.State.Version);
        var seal = demo.Command(applied, "SEAL");
        var result = await demo.Owner.ExecuteAsync(seal);
        var version = result.State.Version!;
        Assert.Equal("SEALED", result.State.Phase);
        Assert.Equal("10000", version.Content.Totals.Net);
        Assert.Equal("OWNER_PRICE", version.Content.Body.Lines.Single().PriceSource);
        Assert.Equal("HOUR", version.Content.Body.Lines.Single().Unit);
        Assert.Equal(demo.Technical.Finding, version.Content.Engineering.Proof);
        Assert.Empty(version.Usages);
        Assert.Equal(before, await harness.Db.Orders.CountAsync());
        Assert.Equal(Digest(result), Digest(await demo.Owner.ExecuteAsync(seal)));
        Assert.Equal(409, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            demo.Owner.ExecuteAsync(seal with { Reason = "换意图" }))).Status);
        Assert.Equal(409, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            demo.Owner.ExecuteAsync(demo.Command(result, "SAVE") with { Body = demo.Body }))).Status);
        var revision = await demo.Owner.ExecuteAsync(demo.Command(result, "REVISE"));
        Assert.Equal("DRAFT", revision.State.Phase);
        Assert.Null(revision.State.Review);
        var later = seal with { OperationId = Guid.NewGuid() };
        var replay = await demo.Owner.ExecuteAsync(later);
        Assert.Equal("NO_CHANGE", replay.Outcome);
        Assert.Equal(version.Digest, replay.State.Version!.Digest);
        Assert.Equal(Digest(replay), Digest(await demo.Owner.RecoverAsync(later.OperationId)));
        Assert.Equal(revision.ETag, (await demo.Owner.ReadAsync(demo.Root)).ETag);
        Assert.Equal(version.Digest, (await demo.Owner.ReadAsync(demo.Root, 1)).State.Version!.Digest);
        var copy = await demo.Owner.ExecuteAsync(new(Guid.NewGuid(), Guid.NewGuid(), "COPY", result.ETag, "复制历史",
            CopyFrom: demo.Root, CopyVersion: 1));
        Assert.NotEqual(demo.Body.Lines.Single().LineId, copy.State.Body.Lines.Single().LineId);
        Assert.Null(copy.State.Body.Lines.Single().PriceRef);
        Assert.Equal(412, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            demo.Owner.ExecuteAsync(demo.Command(revision, "SAVE") with { Body = demo.Body, IfMatch = copy.ETag }))).Status);
        Assert.Equal(Digest(result), Digest(await demo.Owner.RecoverAsync(seal.OperationId)));
        Assert.Equal("10000", (await demo.Owner.SummaryAsync(demo.Root, 1)).Net);
        harness.Db.Sys_RoleFieldPerms.Add(new() { RoleId = 72, ResourceKey = FormalQuoteOwnerV1.Resource,
            FieldName = "UnitPrice", Access = 3 });
        await harness.Db.SaveChangesAsync();
        harness.Db.ChangeTracker.Clear();
        var clipped = await demo.Owner.SummaryAsync(demo.Root, 1);
        Assert.Null(clipped.Net);
        Assert.Null(clipped.Tax);
        Assert.Null(clipped.Gross);
        Assert.Contains("unitPrice", clipped.RedactedFields);
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => demo.Owner.ReadAsync(demo.Root, 1))).Status);
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => demo.Owner.RecoverAsync(seal.OperationId))).Status);
    }

    [CurrentPermissionPostgresFact]
    public async Task FormalQuote_legacy_capture_preserves_null_slots_lines_and_old_snapshot()
    {
        await using var harness = await Seed();
        var demo = await FormalService(harness);
        var number = "Q" + Guid.NewGuid().ToString("N")[..12];
        var original = new CP6.Entity.DomainModels.Erp.Quotation
        {
            QtnNo = number, QtnNoMain = 7011, QtnNoBranch = 2, BaseCd = demo.Body.BaseCd, StaffCd = demo.Body.StaffCd,
            AcceptedContentSha256 = new string('c', 64), MasterConfirmFlg = 9, EstimateCheckFlg = 9,
            Calcs = [new() { QtnNo = number, QtnCalcNo = "A", FscManagementNo = "FSC-A" },
                new() { QtnNo = number, QtnCalcNo = "B", FscManagementNo = null }],
            CustomerCd = "CLIENT", CustomerName = "模拟历史客户", QtnNote15 = "原末槽", CalcNote08 = "原估算备注",
            Memo3 = "原内部备注", ContactPerson = null, Freight = null, PaymentCondition = null,
            Details = [new() { QtnNo = number, QtnCalcNo = "A", DetailNo = 1, ItemName1 = "原服务", Quantity = 2m,
                Unit = "HOUR", UnitPrice = 12.5m, Amount = 25m, PrintTotalFlg = false }]
        };
        harness.Db.Quotations.Add(original);
        await harness.Db.SaveChangesAsync();
        harness.Db.ChangeTracker.Clear();
        var captured = await demo.Owner.ExecuteAsync(new(Guid.NewGuid(), Guid.NewGuid(), "CREATE", null,
            "读取旧档", demo.Created.State.Body, LegacyNo: number));
        var legacy = captured.State.Legacy!;
        Assert.Equal("原末槽", legacy.QtnNotes[14]);
        Assert.Equal("原估算备注", legacy.CalcNotes[7]);
        Assert.Equal("原内部备注", legacy.Memo3);
        Assert.Null(legacy.PaymentCondition);
        Assert.Null(legacy.ContactPerson);
        Assert.Null(legacy.Freight);
        Assert.Null(captured.State.Sources);
        Assert.Equal(12.5m, Assert.Single(legacy.Details).UnitPrice);
        await harness.Db.Quotations.Where(row => row.QtnNo == number)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.QtnNote15, "后续修改"));
        Assert.Equal("原末槽", (await demo.Owner.ReadAsync(captured.State.QuoteId)).State.Legacy!.QtnNotes[14]);
        var state = (await demo.Owner.ReadAsync(captured.State.QuoteId)).State;
        Assert.Equal("DRAFT", state.Phase);
        var extra = JsonSerializer.SerializeToElement(state).GetProperty("LegacyFields");
        Assert.Equal(7011, extra.GetProperty("QtnNoMain").GetInt32());
        Assert.Equal(2, extra.GetProperty("QtnNoBranch").GetInt32());
        Assert.Equal(original.AcceptedContentSha256, extra.GetProperty("AcceptedContentSha256").GetString());
        Assert.Equal("A", extra.GetProperty("Details")[0].GetProperty("QtnCalcNo").GetString());
        Assert.Equal("FSC-A", extra.GetProperty("Calcs")[0].GetProperty("FscManagementNo").GetString());
        Assert.Equal(JsonValueKind.Null, extra.GetProperty("Calcs")[1].GetProperty("FscManagementNo").ValueKind);
    }

    [CurrentPermissionPostgresFact]
    public async Task FormalQuote_approved_application_rejects_staged_original_and_wrong_owner()
    {
        await using var harness = await Seed();
        var demo = await FormalService(harness);
        var decided = await demo.Decide(await demo.Submit());
        var applied = await demo.Apply(decided);
        var application = applied.State.Review!.Application!;
        var bytes = ApprovalCanonicalV2.Bytes(application);
        var profile = ApprovalBusinessProfileV2.For("Main.QTN");
        Assert.Equal(application.Subject.SubjectId, profile.ApplicationUnit(application.Subject));
        Assert.Equal(profile.ReceiptAction(application.Subject), application.Action);
        await using var transaction = await harness.Db.Database.BeginTransactionAsync();
        Assert.True(await demo.Approval.MatchesApplication(harness.Db, application, bytes, "DEMO", default));
        Assert.False(await demo.Approval.MatchesApplication(harness.Db, application with
            { Subject = application.Subject with { BusinessOwner = "Main.EST" } }, bytes, "DEMO", default));
        Assert.False(await demo.Approval.MatchesApplication(harness.Db, application, bytes, "REAL", default));
        await transaction.CreateSavepointAsync("quote_stage");
        var operation = Guid.NewGuid();
        await harness.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_main_owner_v1.operations
                (tenant_id,owner,operation_id,actor_id,contract,state,input_bytes,input_sha256,result_bytes,object_ids,audit_json)
            SELECT tenant_id,owner,{operation},actor_id,contract,state,input_bytes,input_sha256,result_bytes,object_ids,audit_json
            FROM cp6_main_owner_v1.operations WHERE tenant_id={harness.Tenant} AND operation_id={application.ReceiptId}
            """);
        async Task Reject() => Assert.Equal(409, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            demo.Approval.MatchesApplication(harness.Db, application, bytes, "DEMO", default))).Status);
        await Reject();
        await transaction.ReleaseSavepointAsync("quote_stage");
        await Reject();
        await using var other = server.Context(new TenantContext { CurrentTenantId = harness.Tenant });
        Assert.False(await other.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_main_owner_v1.operations WHERE operation_id={operation}) AS "Value"
            """).SingleAsync());
        await transaction.RollbackAsync();
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => demo.Owner.RecoverAsync(operation))).Status);
    }

    [CurrentPermissionPostgresFact]
    public async Task FormalQuote_submission_identity_rejection_and_withdrawal_do_not_seal()
    {
        await using var harness = await Seed();
        var demo = await FormalService(harness);
        var review = await demo.Submit();
        var original = review.State.Review!.Submission!;
        var parsed = ApprovalSubmissionWireV2.Parse(ApprovalCanonicalV2.Bytes(original));
        await using (var transaction = await harness.Db.Database.BeginTransactionAsync())
        {
            var intake = await demo.Approval.Intake(parsed, default);
            Assert.Equal(original.SubmissionId, intake.FrozenSubmissionId);
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                demo.Approval.Intake(parsed with { Value = original with { SubmissionId = Guid.NewGuid() } }, default));
            await transaction.RollbackAsync();
        }
        var rejected = await demo.Apply(await demo.Decide(review, approve: false));
        Assert.Equal("REJECTED", rejected.State.Phase);
        Assert.Null(rejected.State.Version);
        var selected = await demo.Owner.SelectAsync(demo.Root, rejected.ETag, demo.Body);
        var edited = await demo.Owner.ExecuteAsync(demo.Command(rejected, "SAVE") with { Body = demo.Body, Context = selected.Context });
        var next = await demo.Owner.ExecuteAsync(demo.Command(edited, "SUBMIT") with { Engineering = demo.Technical });
        var pending = await demo.Owner.ExecuteAsync(demo.Command(next, "WITHDRAW"));
        Assert.Equal("WITHDRAW_PENDING", pending.State.Phase);
        var request = pending.State.Review!.Withdrawal!;
        await using (var transaction = await harness.Db.Database.BeginTransactionAsync())
        {
            Assert.NotEmpty(await demo.Approval.Withdrawal(pending.State.Review.Submission!, request, true, default));
            await transaction.RollbackAsync();
        }
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => demo.Owner.ExecuteAsync(demo.Command(pending, "SEAL")));
    }

    private static (FormalQuoteOwnerV1 Owner, QuoteApprovalParticipantV1 Participant) QuoteAs(
        Harness h, DemoQuote demo, IQuoteDecisionSourceV1? source = null)
    {
        var authority = new OperationsOwnerV1(h.Db, new OperationsHttp { HttpContext = h.Http },
            _ => Task.FromResult(h.User), demo.Catalog.Capture);
        var scope = ScopeFence(h);
        var runtime = new CP6.Core.Services.Mes.QualitySpecificationRuntimeV1("DEMO");
        var participant = new QuoteApprovalParticipantV1(h.Db, scope, authority, demo.Protection, runtime,
            source ?? demo.Host, demo.Host);
        return (new(h.Db, authority, scope, runtime, QuoteOwner(h, demo.Clock), participant,
            demo.Protection, demo.Clock, demo.Host), participant);
    }

    [CurrentPermissionPostgresFact]
    public async Task FormalQuote_prior_editor_cannot_vote_directly_or_as_delegate()
    {
        await using var h = await Seed();
        var demo = await FormalService(h);
        var first = await demo.Save();
        var (other, participant) = QuoteAs(DecisionActor(h, demo.Reviewer), demo);
        var selected = await other.SelectAsync(demo.Root, first.ETag, demo.Body);
        var second = await other.ExecuteAsync(demo.Command(first, "SAVE") with { Body = demo.Body, Context = selected.Context });
        var review = await other.ExecuteAsync(demo.Command(second, "SUBMIT") with { Engineering = demo.Technical });
        var original = review.State.Review!;
        var vote = demo.Host.Vote(original, h.User);
        Assert.Equal("QUOTE_REVIEW_SEPARATION", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            other.ExecuteAsync(demo.Command(review, "RECEIVE") with
                { SubmissionId = original.SubmissionId, DecisionId = vote }))).Message);
        Assert.Contains(h.User, original.Submission!.SeparationSubjectIds);
        Assert.Contains(demo.Reviewer, original.Submission.SeparationSubjectIds);
        await using var tx = await h.Db.Database.BeginTransactionAsync();
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            participant.Decision(original.Submission, h.User, true, default));
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            demo.Approval.Decision(original.Submission, Guid.NewGuid(), true, default));
    }

    [CurrentPermissionPostgresFact]
    public async Task FormalQuote_read_only_exact_and_business_replays_still_hide_unreadable_or_new_writes()
    {
        await using var h = await Seed();
        var demo = await FormalService(h);
        var applied = await demo.Apply(await demo.Decide(await demo.Submit()));
        var seal = demo.Command(applied, "SEAL");
        var result = await demo.Owner.ExecuteAsync(seal);
        h.Db.Sys_RoleFieldPerms.Add(new() { RoleId = 72, ResourceKey = FormalQuoteOwnerV1.Resource,
            FieldName = "UnitPrice", Access = 2 });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        Assert.Equal(result.ETag, (await demo.Owner.RecoverAsync(seal.OperationId)).ETag);
        Assert.Equal(Digest(result), Digest(await demo.Owner.ExecuteAsync(seal)));
        var menu = await h.Db.Sys_Menus.SingleAsync(row => row.MenuKey == FormalQuoteOwnerV1.Resource);
        await h.Db.Sys_RoleActions.Where(row => row.MenuId == menu.MenuId && row.ActionCode == "confirm").ExecuteDeleteAsync();
        Assert.Equal(Digest(result), Digest(await demo.Owner.ExecuteAsync(seal)));
        var replay = await demo.Owner.ExecuteAsync(seal with { OperationId = Guid.NewGuid() });
        Assert.Equal(("NO_CHANGE", result.ETag), (replay.Outcome, replay.ETag));
        Assert.Equal(409, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            demo.Owner.ExecuteAsync(seal with { Reason = "不同正文" }))).Status);
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            demo.Owner.ExecuteAsync(demo.Command(result, "REVISE")))).Status);
        await h.Db.Sys_RoleActions.Where(row => row.MenuId == menu.MenuId && row.ActionCode == "query").ExecuteDeleteAsync();
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => demo.Owner.ExecuteAsync(seal))).Status);
    }

    [CurrentPermissionPostgresFact]
    public async Task FormalQuote_ticket_expires_after_append_rolls_back()
    {
        var probe = new QuoteRootCounter();
        await using var h = await Seed(probe);
        var demo = await FormalService(h);
        var ticket = await demo.Owner.SelectAsync(demo.Root, demo.Created.ETag, demo.Body);
        var save = demo.Command(demo.Created, "SAVE") with { Body = demo.Body, Context = ticket.Context };
        probe.AfterAppend = () => demo.Clock.Now = ticket.Sources.Lines[0].Price!.ValidUntil!.Value;
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => demo.Owner.ExecuteAsync(save));
        Assert.True(demo.Clock.Now >= ticket.ExpiresAt);
        Assert.Equal(demo.Created.ETag, (await demo.Owner.ReadAsync(demo.Root)).ETag);
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            demo.Owner.RecoverAsync(save.OperationId))).Status);
    }

    [CurrentPermissionPostgresFact]
    public async Task FormalQuote_ticket_alone_expires_after_save_but_sources_must_remain_current()
    {
        var probe = new QuoteRootCounter();
        await using var h = await Seed(probe);
        var demo = await FormalService(h);
        var line = demo.Host.Sources.Lines.Single();
        var priceEnd = demo.Clock.Now.AddMinutes(45);
        demo.Host.Sources = demo.Host.Sources with { Lines = [line with { Price = line.Price! with { ValidUntil = priceEnd } }] };
        var ticket = await demo.Owner.SelectAsync(demo.Root, demo.Created.ETag, demo.Body);
        demo.Clock.Now = ticket.ExpiresAt;
        var late = demo.Command(demo.Created, "SAVE") with { Body = demo.Body, Context = ticket.Context };
        Assert.Equal("QUOTE_CONTEXT_STALE", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            demo.Owner.ExecuteAsync(late))).Message);
        Assert.Equal(demo.Created.ETag, (await demo.Owner.ReadAsync(demo.Root)).ETag);
        var saved = await demo.Save();
        var expired = saved.State.SelectionExpiresAt!.Value;
        demo.Clock.Now = expired;
        var review = await demo.Owner.ExecuteAsync(demo.Command(saved, "SUBMIT") with { Engineering = demo.Technical });
        var decided = await demo.Decide(review);
        var originals = demo.Host.Sources;
        demo.Host.Sources = originals with { CustomerDisplay = "批准期间客户资料已变" };
        Assert.Equal("QUOTE_SOURCE_STALE", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            demo.Apply(decided))).Message);
        demo.Host.Sources = originals;
        demo.Host.Enabled = false;
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => demo.Apply(decided))).Status);
        demo.Host.Enabled = true;
        Assert.Equal(decided.ETag, (await demo.Owner.ReadAsync(demo.Root)).ETag);
        var applied = await demo.Apply(decided);
        var seal = demo.Command(applied, "SEAL");
        probe.AfterAppend = () => demo.Clock.Now = priceEnd;
        Assert.Equal("QUOTE_OWNER_PRICE_MISMATCH", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            demo.Owner.ExecuteAsync(seal))).Message);
        Assert.True(demo.Clock.Now < originals.ValidUntil);
        demo.Clock.Now = expired;
        Assert.Equal(applied.ETag, (await demo.Owner.ReadAsync(demo.Root)).ETag);
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            demo.Owner.RecoverAsync(seal.OperationId))).Status);
        probe.AfterAppend = null;
        var sealedVersion = await demo.Owner.ExecuteAsync(seal);
        Assert.Equal(expired, sealedVersion.State.SelectionExpiresAt);
        Assert.Equal(sealedVersion.ETag, (await demo.Owner.ExecuteAsync(seal)).ETag);
    }

    [CurrentPermissionPostgresFact]
    public async Task FormalQuote_wrong_estimate_never_selected_or_saved()
    {
        await using var h = await Seed();
        var fixture = await PrepareEstimateSheetPrices(h, materialCount: 1);
        var demo = await FormalService(h, fixture);
        var line = demo.Body.Lines.Single();
        var est = line.Estimate!;
        var valid = await demo.Owner.SelectAsync(demo.Root, demo.Created.ETag, demo.Body);
        foreach (var bad in new[] { est with { Version = est.Version with { VersionNo = est.Version.VersionNo + 999 } },
            est with { Slot = 999 }, est with { DisclosureDigest = new string('e', 64) },
            est with { SourceSetDigest = new string('f', 64) } })
        {
            var body = demo.Body with { Lines = [line with { Estimate = bad }] };
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => demo.Owner.SelectAsync(demo.Root, demo.Created.ETag, body));
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => demo.Owner.ExecuteAsync(
                demo.Command(demo.Created, "SAVE") with { Body = body, Context = valid.Context }));
        }
        var menu = await h.Db.Sys_Menus.SingleAsync(row => row.MenuKey == EstimateSheetPriceOwnerV2.Resource);
        await h.Db.Sys_RoleActions.Where(row => row.MenuId == menu.MenuId && row.ActionCode == "query").ExecuteDeleteAsync();
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => demo.Owner.ExecuteAsync(
            demo.Command(demo.Created, "SAVE") with { Body = demo.Body, Context = valid.Context }))).Status);
        Assert.Equal(demo.Created.ETag, (await demo.Owner.ReadAsync(demo.Root)).ETag);
    }

    [CurrentPermissionPostgresFact]
    public async Task FormalQuote_changed_price_blocks_application_and_allows_audited_resubmission()
    {
        await using var h = await Seed();
        var demo = await FormalService(h);
        var decided = await demo.Decide(await demo.Submit());
        var sources = demo.Host.Sources;
        var line = sources.Lines.Single();
        var price = line.Price!;
        await demo.Host.Change(h.Db, sources with { Lines = [line with
            { Price = price with { UnitPrice = "6000", Reference = price.Reference with { Version = "2" } } }] });
        var reads = demo.Host.Reads;
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => demo.Apply(decided));
        Assert.True(demo.Host.Reads > reads);
        Assert.Equal(decided.ETag, (await demo.Owner.ReadAsync(demo.Root)).ETag);
        var draft = await demo.Owner.ExecuteAsync(demo.Command(decided, "REVISE"));
        Assert.Null(draft.State.Review);
        Assert.Null(draft.State.Sources);
        Assert.Equal(decided.ETag, (await demo.Owner.RecoverAsync(decided.OperationId)).ETag);
        await demo.Host.Change(h.Db, sources);
        var selected = await demo.Owner.SelectAsync(demo.Root, draft.ETag, demo.Body);
        var saved = await demo.Owner.ExecuteAsync(demo.Command(draft, "SAVE") with { Body = demo.Body, Context = selected.Context });
        var review = await demo.Owner.ExecuteAsync(demo.Command(saved, "SUBMIT") with { Engineering = demo.Technical });
        Assert.NotEqual(decided.State.Review!.SubmissionId, review.State.Review!.SubmissionId);
        var approved = await demo.Apply(await demo.Decide(review));
        demo.Clock.Now = price.ValidUntil!.Value;
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => demo.Owner.ExecuteAsync(demo.Command(approved, "SEAL")));
        Assert.Equal("DRAFT", (await demo.Owner.ExecuteAsync(demo.Command(approved, "REVISE"))).State.Phase);
        Assert.Equal(approved.ETag, (await demo.Owner.RecoverAsync(approved.OperationId)).ETag);
    }

    [CurrentPermissionPostgresFact]
    public async Task FormalQuote_registered_OA_decision_application_and_exact_receipt_ingestion()
    {
        await using var h = await Seed();
        var (binding, flows, initial) = await PrepareBinding(h);
        await GrantEngineering(h);
        await EngineeringAction(h, "space-site", "query");
        await QuoteGrants(h);
        var service = await MakeEngineering(h, EngineeringInput() with
        {
            Category = "SERVICE", Name = "报价回执服务", Definition = "校准服务", IdentificationSource = "模拟目录"
        });
        var demo = await FormalService(h, registered: await PublishQuote(h, service));
        h.Db.Sys_Roles.Add(new() { RoleId = 73, RoleName = "隔离模拟报价审批" });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        await h.Db.Sys_Users.Where(x => x.Id == demo.Reviewer).ExecuteUpdateAsync(set => set.SetProperty(x => x.RoleId, 73));
        await TaskPermission(h, demo.Reviewer);
        await EngineeringAction(h, "oa-inbox", "query");
        var draft = await flows.CreateNextDraftAsync("binding-flow",
            NextDraftCommand((await flows.ReadHeadAsync("binding-flow")).Version, initial, "quote-next"));
        var edit = await flows.SaveAsync("binding-flow", AuthoringCommand("quote-flow", draft.ResourceVersion, "报价审批", StartSchema));
        var published = await flows.PublishAsync("binding-flow",
            PublicationCommand(await Preview(flows, "binding-flow", edit), "quote-publish"));
        var at = BindingTime();
        var submitter = Guid.NewGuid();
        var principal = Guid.NewGuid();
        var profile = ApprovalBusinessProfileV2.For("Main.QTN");
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_approval_binding_v2.registrations(tenant_id,environment_id,biz_type,subject_kind,owner,revision,
                snapshot_schema,snapshot_fields,enabled,service_principal,audience,fixed_route,evidence_mode)
            VALUES ({h.Tenant},{ScopeEnvironment},{profile.BizType},{profile.SubjectKind},{profile.Owner},{Guid.NewGuid()},
                'erp.qtn.review/1.0','[]',true,{submitter},'CP6.Services',{profile.DecisionRoute},'DEMO');
            INSERT INTO cp6_approval_receipt_v2.registrations(environment_id,tenant_id,principal_id,owner,revision,
                enabled,can_receive,can_query,evidence_mode)
            VALUES ({ScopeEnvironment},{h.Tenant},{principal},{profile.Owner},{Guid.NewGuid()},true,true,true,'DEMO');
            """);
        await binding.SaveAsync(null, null, BindingBytes(BindingInput(published.Result!.Publication!.VersionId, at) with
            { BizType = profile.BizType, SubjectKind = profile.SubjectKind, DetailRoute = "/erp/quotations" }));
        var review = await demo.Submit();
        var submission = review.State.Review!.Submission!;
        var fence = ScopeFence(h);
        var tool = ToolApproval(h);
        var intake = new ApprovalIntakeOwnerV2(h.Db, fence,
            new IntakeAuthority(new(ScopeEnvironment, h.Tenant, submitter, "SIM-QTN", "CP6.Services", "1", true, "DEMO")),
            tool, flows, new(tool, quotes: demo.Approval)) { ReceiveClock = () => at.AddSeconds(1) };
        var accepted = await intake.SubmitAsync(ApprovalCanonicalV2.Bytes(submission));
        Assert.Equal(submission.SubmissionId, accepted.Ack.SubmissionId);
        Assert.Equal("RUNNING", (await Starter(h).RunAsync(h.Tenant)).State);
        var reviewer = DecisionActor(h, demo.Reviewer);
        var decisions = new ApprovalTaskDecisionOwnerV2(h.Db, fence, TaskAuthority(reviewer), tool,
            new(tool, quotes: QuoteAs(reviewer, demo).Participant));
        var task = await h.Db.Wf_FlowTasks.AsNoTracking().SingleAsync(x => x.AssigneeId == demo.Reviewer && x.Status == 0);
        var view = await decisions.ContextAsync(task.Id);
        var decision = await decisions.DecideAsync(task.Id, new(Guid.NewGuid(), "approve", "独立审批",
            view.TaskRowVersion, view.InstanceRowVersion), null, "\"" + view.TaskRowVersion + "\"");
        var (owner, participant) = QuoteAs(h, demo, new QuoteDecisionSourceV1(new(h.Db, fence)));
        var decided = await owner.ExecuteAsync(demo.Command(review, "RECEIVE") with
            { SubmissionId = submission.SubmissionId, DecisionId = decision.Result.DecisionId });
        var applied = await owner.ExecuteAsync(demo.Command(decided, "APPLY") with
            { SubmissionId = submission.SubmissionId, DecisionId = decision.Result.DecisionId });
        var application = applied.State.Review!.Application!;
        var receiver = new ApprovalReceiptIngestionV2(h.Db, fence,
            new IntakeAuthority(new(ScopeEnvironment, h.Tenant, principal, "SIM-QTN-RECEIPT", "CP6.Services", "1", true, "DEMO")),
            participant);
        var bytes = ReceiptBytes(application);
        Assert.Equal(404, (await Assert.ThrowsAsync<ScopeAuthorizationExceptionV1>(() => receiver.ReceiveAsync(bytes))).Status);
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_approval_receipt_v2.subject_grants(environment_id,tenant_id,principal_id,submission_id,owner,
                revision,enabled,can_receive,can_query)
            VALUES ({ScopeEnvironment},{h.Tenant},{principal},{submission.SubmissionId},{profile.Owner},{Guid.NewGuid()},true,true,true)
            """);
        var forged = ReceiptBytes(ApprovalApplicationReceiptWireV2.Seal(application with { OutcomeCode = "OTHER" }));
        Assert.Equal(409, (await receiver.ReceiveAsync(forged)).Status);
        Assert.Equal(200, (await receiver.ReceiveAsync(bytes)).Status);
        Assert.Equal(200, (await receiver.ReceiveAsync(bytes)).Status);
        Assert.Equal(409, (await receiver.ReceiveAsync(forged)).Status);
        Assert.Equal(application, (await receiver.CurrentAsync(application.ReceiptStreamId)).Receipt);
        await ReceiptCounts(h, 1, 1);
    }

    private sealed class QuoteRootCounter : DbCommandInterceptor
    {
        internal int Count;
        internal int IntakeRegistrations;
        internal readonly List<string> Order = [];
        internal Action? AfterAppend;
        public override ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData,
            int result, CancellationToken cancellationToken = default)
        {
            foreach (var value in command.Parameters.Cast<DbParameter>().Select(p => p.Value).OfType<string>())
            {
                if (value.StartsWith("formal-quote/") && value.Contains("/root/")) Order.Add("quote");
                if (command.CommandText.Contains("set_config('cp6.owner_admission_locks_v1'") &&
                    value.Contains("ic-handoff/", StringComparison.Ordinal)) IntakeRegistrations++;
                if (value.StartsWith("DEMO-quote-price/")) Order.Add("price");
                if (value == "estimate-draft" || value.Contains("estimate-draft/") || value.StartsWith("est-draft/"))
                    Order.Add("estimate");
            }
            if (command.CommandText.Contains("INSERT INTO cp6_main_owner_v1.operations") &&
                command.Parameters.Cast<DbParameter>().Any(p => Equals(p.Value, FormalQuoteStoreV1.Journal)))
                AfterAppend?.Invoke();
            if (command.CommandText.Contains("pg_advisory_xact_lock(") &&
                command.Parameters.Cast<DbParameter>().Any(parameter => parameter.Value is string value &&
                    value.StartsWith("formal-quote/", StringComparison.Ordinal) && value.Contains("/root/"))) Count++;
            return ValueTask.FromResult(result);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task FormalQuote_intake_and_owner_root_both_orders_relock_after_savepoint_rollback()
    {
        var counter = new QuoteRootCounter();
        await using var harness = await Seed(counter);
        var demo = await FormalService(harness);
        var submission = (await demo.Submit()).State.Review!.Submission!;
        var parsed = ApprovalSubmissionWireV2.Parse(ApprovalCanonicalV2.Bytes(submission));
        var store = new FormalQuoteStoreV1(harness.Db, ScopeEnvironment, "DEMO", demo.Protection);
        foreach (var intakeFirst in new[] { true, false })
        {
            counter.Count = 0;
            await using var transaction = await harness.Db.Database.BeginTransactionAsync();
            await transaction.CreateSavepointAsync("quote_locks");
            if (intakeFirst) await demo.Approval.Intake(parsed, default);
            await store.Hold("root", demo.Root, default);
            if (!intakeFirst) await demo.Approval.Intake(parsed, default);
            Assert.Equal(1, counter.Count);
            await transaction.RollbackToSavepointAsync("quote_locks");
            await demo.Approval.Intake(parsed, default);
            Assert.Equal(2, counter.Count);
            await transaction.RollbackAsync();
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task FormalQuote_price_replaced_expired_withdrawn_and_engineering_revoked_never_seal()
    {
        await using var harness = await Seed();
        var demo = await FormalService(harness);
        var applied = await demo.Apply(await demo.Decide(await demo.Submit()));
        var original = demo.Host.Sources;
        var line = original.Lines.Single();
        var price = line.Price!;
        var seal = demo.Command(applied, "SEAL");
        foreach (var changed in new[] { price with { UnitPrice = "5010" },
            price with { Reference = price.Reference with { Version = "2" } },
            price with { BpId = Guid.NewGuid() }, price with { ValidUntil = demo.Clock.Now } })
        {
            await demo.Host.Change(harness.Db, original with { Lines = [line with { Price = changed }] });
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => demo.Owner.ExecuteAsync(seal));
        }
        await demo.Host.Change(harness.Db, original);
        var fx = new QuoteFxBasisV1(Guid.NewGuid(), FormalQuoteRulesTests.Ref("FIN-FX-01") with { Purpose = "RATE_VERSION" },
            "150.02", "USD", "JPY", DateOnly.FromDateTime(demo.Clock.Now.UtcDateTime));
        await demo.Host.Change(harness.Db, original with { Fx = fx });
        Assert.Equal(412, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => demo.Owner.ExecuteAsync(seal))).Status);
        await demo.Host.Change(harness.Db, original);
        demo.Host.IsCurrent = false;
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => demo.Owner.ExecuteAsync(seal));
        demo.Host.IsCurrent = true;
        var engineering = QuoteOwner(harness, demo.Clock);
        await engineering.SubmitAsync(new(Guid.NewGuid(), demo.Technical.Finding, "撤回服务报价裁定", Withdraw: true));
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => demo.Owner.ExecuteAsync(seal));
        Assert.Equal("APPROVED", (await demo.Owner.ReadAsync(demo.Root)).State.Phase);
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            demo.Owner.RecoverAsync(seal.OperationId))).Status);
    }

    [CurrentPermissionPostgresFact]
    public async Task FormalQuote_current_gate_hides_root_child_and_recovery_after_revocation()
    {
        await using var harness = await Seed();
        var demo = await FormalService(harness);
        var saved = await demo.Save();
        var controller = new CP6.WebApi.Controllers.Erp.FormalQuoteController(demo.Owner)
        {
            ControllerContext = new Microsoft.AspNetCore.Mvc.ControllerContext { HttpContext = harness.Http }
        };
        static async Task<byte[]> HiddenHttp(Task<Microsoft.AspNetCore.Mvc.IActionResult> action)
        {
            var response = Assert.IsType<Microsoft.AspNetCore.Mvc.ObjectResult>(await action);
            Assert.Equal(404, response.StatusCode);
            return JsonSerializer.SerializeToUtf8Bytes(response.Value);
        }
        var missingHttp = await HiddenHttp(controller.Read(Guid.NewGuid(), null, default));
        Assert.Equal(missingHttp, await HiddenHttp(controller.Read(demo.Root, 99, default)));
        Assert.Equal(missingHttp, await HiddenHttp(controller.Recover(Guid.NewGuid(), default)));
        var capital = Guid.Parse(demo.Root.ToString("D").ToUpperInvariant());
        Assert.Equal(saved.ETag, (await demo.Owner.ReadAsync(capital)).ETag);
        async Task<string> Hidden(Func<Task<QuoteReceiptV1>> read)
        {
            var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(read);
            return JsonSerializer.Serialize(new { error.Status, error.Message });
        }
        var absent = await Hidden(() => demo.Owner.ReadAsync(Guid.NewGuid()));
        Assert.Contains("404", absent);
        Assert.Equal(absent, await Hidden(() => demo.Owner.ReadAsync(demo.Root, 99)));
        Assert.Equal(absent, await Hidden(() => demo.Owner.RecoverAsync(Guid.NewGuid())));
        demo.Host.Enabled = false;
        Assert.Equal(absent, await Hidden(() => demo.Owner.ReadAsync(demo.Root)));
        demo.Host.Enabled = true;
        var menu = await harness.Db.Sys_Menus.SingleAsync(row => row.MenuKey == FormalQuoteOwnerV1.Resource);
        await harness.Db.Sys_RoleActions.Where(row => row.MenuId == menu.MenuId && row.ActionCode == "query").ExecuteDeleteAsync();
        Assert.Equal(absent, await Hidden(() => demo.Owner.ReadAsync(demo.Root)));
        Assert.Equal(absent, await Hidden(() => demo.Owner.RecoverAsync(saved.OperationId)));
        Assert.Equal(missingHttp, await HiddenHttp(controller.Read(demo.Root, null, default)));
        Assert.Equal(missingHttp, await HiddenHttp(controller.Recover(saved.OperationId, default)));
    }

    [CurrentPermissionPostgresFact]
    public async Task FormalQuote_exact_selection_rejects_change_expiry_and_competing_draft()
    {
        await using var harness = await Seed();
        var demo = await FormalService(harness);
        var ticket = await demo.Owner.SelectAsync(demo.Root, demo.Created.ETag, demo.Body);
        var intent = demo.Command(demo.Created, "SAVE") with { Body = demo.Body, Context = ticket.Context };
        var changed = demo.Body with { Terms = demo.Body.Terms with { ContactPerson = "另一个联系人" } };
        Assert.Equal(412, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            demo.Owner.ExecuteAsync(intent with { Body = changed }))).Status);
        demo.Clock.Now = ticket.ExpiresAt;
        Assert.Equal(412, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            demo.Owner.ExecuteAsync(intent))).Status);
        var next = await demo.Save();
        Assert.Equal(412, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            demo.Owner.ExecuteAsync(intent))).Status);
        Assert.Equal(next.ETag, (await demo.Owner.ReadAsync(demo.Root)).ETag);
        Assert.Null(next.State.Body.Terms.ContactPerson);
        Assert.Null(next.State.Body.Terms.PaymentCondition);
        Assert.Null(next.State.Body.Terms.Freight);
    }

    [CurrentPermissionPostgresFact]
    public async Task FormalQuote_confirmed_abort_retries_whole_lost_commit_recovers_original()
    {
        var probe = new QuoteCommitProbe();
        await using var harness = await Seed(probe);
        var demo = await FormalService(harness);
        var selected = await demo.Owner.SelectAsync(demo.Root, demo.Created.ETag, demo.Body);
        var save = demo.Command(demo.Created, "SAVE") with { Body = demo.Body, Context = selected.Context };
        probe.Armed = true;
        var failure = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => demo.Owner.ExecuteAsync(save));
        Assert.Equal("OPERATIONS_OUTCOME_UNKNOWN", failure.Message);
        Assert.Equal(2, probe.Attempts);
        var recovered = await demo.Owner.RecoverAsync(save.OperationId);
        Assert.Equal(2, recovered.State.Revision);
        Assert.Equal(Digest(recovered), Digest(await demo.Owner.ExecuteAsync(save)));
    }

    [CurrentPermissionPostgresFact]
    public async Task FormalQuote_price_writer_waits_for_last_recheck_and_old_selection_fails()
    {
        await using var harness = await Seed();
        var demo = await FormalService(harness);
        var selected = await demo.Owner.SelectAsync(demo.Root, demo.Created.ETag, demo.Body);
        var sources = demo.Host.Sources;
        await using var other = server.Context(new TenantContext { CurrentTenantId = harness.Tenant });
        await other.Database.OpenConnectionAsync();
        var pid = ((NpgsqlConnection)other.Database.GetDbConnection()).ProcessID;
        Task? writer = null;
        demo.Host.AtObservation = async () =>
        {
            demo.Host.AtObservation = null;
            writer = demo.Host.Change(other, sources with { Tax = sources.Tax with { Version = "2" } });
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            while (!await harness.Db.Database.SqlQuery<bool>($"SELECT cardinality(pg_blocking_pids({pid})) > 0 AS \"Value\"").SingleAsync(timeout.Token))
                await Task.Delay(20, timeout.Token);
            Assert.False(writer.IsCompleted);
        };
        var save = demo.Command(demo.Created, "SAVE") with { Body = demo.Body, Context = selected.Context };
        var saved = await demo.Owner.ExecuteAsync(save);
        await writer!;
        Assert.Equal(412, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            demo.Owner.ExecuteAsync(demo.Command(saved, "SUBMIT") with { Engineering = demo.Technical }))).Status);
        Assert.Equal("DRAFT", (await demo.Owner.ReadAsync(demo.Root)).State.Phase);
    }
}
