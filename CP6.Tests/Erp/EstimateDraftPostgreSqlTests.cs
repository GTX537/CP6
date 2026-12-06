using System.Net;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.ErpIntegration;
using CP6.Core.Services.Integration;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task EstimateDraft_WP0407_new_edit_route_returns_the_owner_missing_response()
    {
        await using var h = await Seed();
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!,
            new Dictionary<string, string> { ["ASPNETCORE_URLS"] = OwnedHttpPort.Url(55474) });
        var auth = await Login(host, h);
        using var request = OperationsRequest(auth, HttpMethod.Get, $"/api/main/v2/estimates/{Guid.NewGuid():D}/edit");
        using var response = await host.Send(request);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Contains("NOT_FOUND", await response.Content.ReadAsStringAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task EstimateDraft_WP0407_revoked_scope_is_byte_identical_to_absence_and_restore_returns_the_same_receipt()
    {
        await using var h = await Seed();
        var fixture = await PrepareEstimateSheetPrices(h, materialCount: 1);
        var body = EmptyDraft(fixture.SourceFixture.Day);
        var key = Guid.NewGuid();
        var created = await fixture.Estimate.CreateFullDraftAsync(key, new("PRICE-L", "BPA", body));
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!,
            new Dictionary<string, string> { ["ASPNETCORE_URLS"] = OwnedHttpPort.Url(55474) });
        var auth = await Login(host, h);
        const string path = "/api/main/v2/estimates";
        var detail = $"{path}/{created.EstimateId:D}/edit";
        var command = $"{path}/commands/{key:D}";
        using var before = await Send(HttpMethod.Get, command);
        Assert.Equal(HttpStatusCode.OK, before.StatusCode);
        var bytes = await before.Content.ReadAsByteArrayAsync();
        using var beforeDetail = await Send(HttpMethod.Get, detail);
        Assert.Equal(HttpStatusCode.OK, beforeDetail.StatusCode);
        using var found = await Send(HttpMethod.Post, path + "/query", new EstimateDraftListQueryV2("PRICE-L", "BPA", null));
        Assert.Equal(HttpStatusCode.OK, found.StatusCode);
        Assert.Contains(created.EstimateId.ToString("D"), await found.Content.ReadAsStringAsync());
        h.Db.Sys_RoleDataScopes.Add(new() { RoleId = 72, ResourceKey = EstimateSheetPriceOwnerV2.Resource, ScopeType = 4 });
        await h.Db.SaveChangesAsync();
        using var absent = await Send(HttpMethod.Get, $"{path}/{Guid.NewGuid():D}/edit");
        var missing = await absent.Content.ReadAsByteArrayAsync();
        Assert.Equal(HttpStatusCode.NotFound, absent.StatusCode);
        using var hidden = await Send(HttpMethod.Get, detail);
        using var hiddenKey = await Send(HttpMethod.Get, command);
        using var hiddenList = await Send(HttpMethod.Post, path + "/query", new EstimateDraftListQueryV2("PRICE-L", "BPA", null));
        using var hiddenCopy = await Send(HttpMethod.Post, $"{path}/{created.EstimateId:D}/copy",
            new EstimateDraftCopyV2(1, null, "BPA", null, null, null), Guid.NewGuid());
        using var occupied = await Send(HttpMethod.Post, path, new EstimateDraftCreateV2("PRICE-L", "BPA", body with { Title = "另一意图" }), key);
        foreach (var response in new[] { hidden, hiddenKey, hiddenList, hiddenCopy, occupied })
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal(missing, await response.Content.ReadAsByteArrayAsync());
        }
        await h.Db.Sys_RoleDataScopes.Where(x => x.RoleId == 72 && x.ResourceKey == EstimateSheetPriceOwnerV2.Resource &&
            x.ScopeType == 4).ExecuteDeleteAsync();
        using var restored = await Send(HttpMethod.Get, command.ToUpperInvariant());
        Assert.Equal(bytes, await restored.Content.ReadAsByteArrayAsync());

        async Task<HttpResponseMessage> Send(HttpMethod method, string url, object? data = null, Guid? intent = null)
        {
            using var request = OperationsRequest(auth, method, url, data);
            if (intent is Guid id) request.Headers.Add("Idempotency-Key", id.ToString("D").ToUpperInvariant());
            return await host.Send(request);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task EstimateDraft_WP0407_main_claim_is_atomic_and_first_attachment_preserves_internal_history()
    {
        await using var h = await Seed();
        var fixture = await PrepareEstimateSheetPrices(h, materialCount: 1);
        var mock = new SimulatedEstimateOriginals(h.Db);
        var source = await mock.Seed(h.Tenant, null);
        var other = await mock.Seed(h.Tenant, null);
        var owner = new EstimateSheetPriceOwnerV2(h.Db, fixture.Price, fixture.SourceFixture.Protection, TimeProvider.System, mock);
        var create = await owner.CreateFullDraftAsync(Guid.NewGuid(), new("PRICE-L", "BPA", EmptyDraft(fixture.SourceFixture.Day)));
        var original = await owner.ReadFullDraftAsync(create.EstimateId, 1);
        var oldVersion = await mock.SeedVersion(h.Tenant, original);
        var match = await Lookup(source);
        var attached = await Attach(match, "OPTION-A", original.ETag);
        Assert.Equal(2, attached.DraftRevision);
        var linked = await owner.ReadFullDraftAsync(create.EstimateId, null);
        Assert.Equal(source.SourceHandoff, linked.MainSource!.SourceHandoff);
        Assert.Null(linked.Body.Customer);
        Assert.Null((await owner.ReadFullDraftAsync(create.EstimateId, 1)).MainSource);
        Assert.Equal(CommercialCanonicalV1.Digest("WP0407-HISTORY", original),
            CommercialCanonicalV1.Digest("WP0407-HISTORY", await owner.ReadFullDraftAsync(create.EstimateId, 1)));
        var internalCopy = await owner.CopyFullDraftAsync(create.EstimateId, Guid.NewGuid(),
            new(null, oldVersion, "BPA", null, null, null));
        var internalCopyDraft = await owner.ReadFullDraftAsync(internalCopy.EstimateId, 1);
        Assert.Null(internalCopyDraft.MainSource);
        Assert.Equal(oldVersion, internalCopyDraft.Parent!.Version);
        Assert.Equal(1, internalCopyDraft.Parent.DraftRevision);

        var unrelated = await Lookup(other);
        Assert.Equal("SOURCE_LINEAGE_CONFLICT", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => Attach(unrelated, "OPTION-A", attached.ETag))).Message);
        var current = await owner.ReadFullDraftAsync(create.EstimateId, null);
        Assert.Equal(attached.ETag, current.ETag);
        using var clear = JsonDocument.Parse("""{"mainSource":null}""");
        Assert.Throws<OrderPriceCorrectionException>(() => EstimateSheetPriceRequestV2.Read<EstimateDraftBodyV2>(clear.RootElement));

        var successor = await mock.Seed(h.Tenant, source);
        var updated = await Attach(await Lookup(successor), "OPTION-A", attached.ETag);
        Assert.Equal(3, updated.DraftRevision);
        Assert.Equal(source.SourceHandoff, (await owner.ReadFullDraftAsync(create.EstimateId, 2)).MainSource!.SourceHandoff);
        Assert.Equal(successor.SourceHandoff, (await owner.ReadFullDraftAsync(create.EstimateId, 3)).MainSource!.SourceHandoff);
        var copyContext = await Lookup(successor);
        var copyKey = Guid.NewGuid();
        var copyPlan = new EstimateDraftCopyV2(3, null, "BPA", copyContext.Context, copyContext.Candidate.CandidateId, "OPTION-B");
        var copy = await owner.CopyFullDraftAsync(create.EstimateId, copyKey, copyPlan);
        Assert.Equal(copy, await owner.RecoverDraftAsync(copyKey));
        Assert.Equal(copy, await owner.CopyFullDraftAsync(create.EstimateId, copyKey, copyPlan));
        var cloned = await owner.ReadFullDraftAsync(copy.EstimateId, 1);
        Assert.Equal("OPTION-B", cloned.MainSource!.OptionKey);
        Assert.Equal(create.EstimateId, cloned.Parent!.EstimateId);
        Assert.Equal("SOURCE_LINEAGE_CONFLICT", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => owner.CopyFullDraftAsync(create.EstimateId, Guid.NewGuid(), copyPlan))).Message);
        var claims = await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_estimate_price_v2.estimate_drafts
              WHERE tenant_id={h.Tenant} AND claim_origin
            """).SingleAsync();
        Assert.Equal(2, claims);
        var probe = new SheetPriceCommitProbe { Hold = true, LoseReply = true };
        await using var writer = server.ContextForDatabase(TenantManagementPostgresFixture.Database,
            new TenantContext { CurrentTenantId = h.Tenant }, null, [probe]);
        var competitor = new EstimateSheetPriceOwnerV2(writer, fixture.SourceFixture.Owner(writer),
            fixture.SourceFixture.Protection, TimeProvider.System, new SimulatedEstimateOriginals(writer));
        var pendingKey = Guid.NewGuid();
        var secondKey = Guid.NewGuid();
        var contentious = copyPlan with { OptionKey = "OPTION-C" };
        var pending = competitor.CopyFullDraftAsync(create.EstimateId, pendingKey, contentious);
        Task<EstimateDraftReceiptV2>? competing = null;
        try
        {
            await probe.Staged.Task.WaitAsync(TimeSpan.FromSeconds(12));
            var held = linked.MainSource!;
            var digest = CommercialCanonicalV1.Digest("EST-MAIN-CLAIM-2",
                new { legal = linked.LegalEntityKey, held.Owner, held.RootKey, OptionKey = "OPTION-C" });
            Assert.False(await h.Db.Database.SqlQuery<bool>($"""
                SELECT pg_catalog.pg_try_advisory_xact_lock(pg_catalog.hashtextextended(
                    'cp6-sheet-price/v1/' || {h.Tenant}::text || '/estimate-main-claim/' || {digest},0)) AS "Value"
                """).SingleAsync());
            competing = owner.CopyFullDraftAsync(create.EstimateId, secondKey, contentious);
        }
        finally { probe.Release.TrySetResult(); }
        Assert.Equal("COMMIT_UNKNOWN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => pending)).Message);
        Assert.Equal("SOURCE_LINEAGE_CONFLICT", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => competing!)).Message);
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.RecoverDraftAsync(secondKey))).Status);
        var persisted = await owner.RecoverDraftAsync(pendingKey);
        Assert.Equal(persisted, await owner.CopyFullDraftAsync(create.EstimateId, pendingKey, contentious));

        Task<EstimateSourceLookupResultV2> Lookup(EstimateMainRequestOriginalV2 value) =>
            owner.LookupDraftSourceAsync(create.EstimateId, new("MAIN", Guid.Parse(value.Reference.Id),
                value.Reference.Version, null, null, null));

        Task<EstimateDraftReceiptV2> Attach(EstimateSourceLookupResultV2 observed, string option, string etag) =>
            owner.BindDraftSourceAsync(create.EstimateId, Guid.NewGuid(), etag,
                new(observed.Context, observed.Candidate.CandidateId, option));
    }

    [CurrentPermissionPostgresFact]
    public async Task EstimateDraft_WP0407_real_price_lookup_binds_to_the_current_draft_and_copy_requires_fresh_coverage()
    {
        await using var h = await Seed();
        var fixture = await PrepareEstimateSheetPrices(h, materialCount: 1);
        var owner = fixture.Estimate;
        var published = fixture.Lookups[0];
        var policy = fixture.Policies[0];
        var body = EmptyDraft(fixture.SourceFixture.Day) with
        {
            Profile = "PAPER_SHEET", ProductType = "STANDARD", Quantities = ["1", "3"],
            Paper = new("WHOLE_SHEET", policy.Composition, null, null)
        };
        var created = await owner.CreateFullDraftAsync(Guid.NewGuid(), new("PRICE-L", "BPA", body));
        var wrongModel = body with { Paper = body.Paper! with { PrimaryModel = "LAYER_MATERIAL" } };
        Assert.Equal("EST_MODEL_FIXED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => owner.SaveFullDraftAsync(created.EstimateId, Guid.NewGuid(), created.ETag, wrongModel))).Message);
        var customer = await Bind("CUSTOMER", fixture.Versions[0].Customer.Id, fixture.Versions[0].Customer.Version);
        var currency = await Bind("CURRENCY", Guid.Parse(policy.Currency.Id), policy.Currency.Version);
        var unit = await Bind("UOM", Guid.Parse(policy.MeasureUnit.Id), policy.MeasureUnit.Version);
        var material = await Bind("MATERIAL", Guid.Parse(policy.Material.Id), policy.Material.Version);
        var process = Guid.NewGuid();
        var materialId = Guid.NewGuid();
        var identity = new EstimatePriceMaterialIdentityV2("OWNER_REFERENCE", material.Reference, "隔离整张纸原件", null, null);
        var nextBody = body with
        {
            Customer = customer.Reference, Currency = currency.Reference, OutputUnit = unit.Reference,
            MaterialDisposition = "PRESENT",
            Materials = [new(materialId, identity, "COSTED", null, "NOT_REQUIRED", null, "整张使用", "WHOLE_SHEET")],
            Processes = [new(process, 1, "检查", null, "NOT_COSTED", "独立记录")],
            CostLines = [new(Guid.NewGuid(), "整张材料", "MATERIAL", "整张纸", materialId, null, "PER_OUTPUT", "1",
                "调查毛用量", unit.Reference, null, null, null)]
        };
        var saved = await owner.SaveFullDraftAsync(created.EstimateId, Guid.NewGuid(), (await Head()).ETag, nextBody);
        Assert.Contains("RATE_REQUIRED", (await Head()).IncompleteReasons);
        Assert.Equal("COST_ONLY", (await Head()).Body.PricePlan.Kind);
        Assert.Null((await Head()).Body.PricePlan.Value);
        var dependencies = new[] { currency, unit, material }.Select(x => new EstimatePriceDependencyV2(x.Reference, x.Source!)).ToArray();
        var lookup = published with
        {
            EstimateId = created.EstimateId,
            Criteria = published.Criteria with { Material = new(materialId, identity, null, null) },
            DependencyRoles = new(currency.Reference, unit.Reference, unit.Reference, material.Reference, null, null),
            Dependencies = dependencies
        };
        var roles = new EstimateDraftDependenciesV2(currency.Reference, unit.Reference, unit.Reference, material.Reference, null, null);
        Assert.Equal("EST_ZERO_REASON_INVALID", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => owner.RecordDraftAssumptionAsync(created.EstimateId, Guid.NewGuid(), saved.ETag,
                new("RATE", "0", "模拟费率调查", null, roles)))).Message);
        var assumed = await owner.RecordDraftAssumptionAsync(created.EstimateId, Guid.NewGuid(), saved.ETag,
            new("RATE", "30", "测算人员显式确认", null, roles));
        var recorded = (await Head()).Bindings.Single(x => x.Kind == "RATE_ASSUMPTION");
        Assert.Equal("ASSUMPTION", recorded.Knowledge);
        Assert.Null(recorded.Source);
        Assert.Equal(roles, recorded.Roles);
        Assert.Equal("30", recorded.Value.GetProperty("value").GetString());
        Assert.Contains("RATE_REQUIRED", (await Head()).IncompleteReasons);
        var context = await owner.LookupDraftSourceAsync(created.EstimateId, new("PAPER_PRICE", null, null, lookup, null, roles));
        var before = await owner.RecordDraftAssumptionAsync(created.EstimateId, Guid.NewGuid(), assumed.ETag,
            new("FACTOR", "1.1", "试验假设", null, null));
        var stale = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.BindDraftSourceAsync(created.EstimateId,
            Guid.NewGuid(), before.ETag, new(context.Context, context.Candidate.CandidateId, null)));
        Assert.Equal("EST_CONTEXT_STALE", stale.Message);
        context = await owner.LookupDraftSourceAsync(created.EstimateId, new("PAPER_PRICE", null, null, lookup, null, roles));
        var bound = await owner.BindDraftSourceAsync(created.EstimateId, Guid.NewGuid(), before.ETag,
            new(context.Context, context.Candidate.CandidateId, null));
        var binding = (await Head()).Bindings.Single(x => x.Kind == "PAPER_PRICE");
        Assert.NotNull(binding.PaperCoverageEvidence);
        Assert.Equal(binding.Source, (await owner.LookupAsync(lookup)).Source);
        var complete = nextBody with { CostLines = [nextBody.CostLines[0] with { Rate = binding.Reference }] };
        var final = await owner.SaveFullDraftAsync(created.EstimateId, Guid.NewGuid(), bound.ETag, complete);
        var copy = await owner.CopyFullDraftAsync(created.EstimateId, Guid.NewGuid(),
            new(final.DraftRevision, null, "BPA", null, null, null));
        var clone = await owner.ReadFullDraftAsync(copy.EstimateId, 1);
        var clonedPrice = clone.Bindings.Single(x => x.Kind == "PAPER_PRICE");
        Assert.Equal("UNKNOWN", clonedPrice.Knowledge);
        Assert.Null(clonedPrice.PaperCoverageEvidence);
        Assert.False(clonedPrice.Value.TryGetProperty("lookupTicket", out _));
        Assert.Equal(binding.Source, clonedPrice.Source);
        Assert.NotEqual(binding.Reference, clonedPrice.Reference);
        Assert.NotEqual(materialId, clone.Body.Materials[0].MaterialId);
        Assert.NotEqual(process, clone.Body.Processes[0].ProcessId);
        Assert.Equal(clone.Body.Materials[0].MaterialId, clone.Body.CostLines[0].MaterialId);
        Assert.Equal(clonedPrice.Reference, clone.Body.CostLines[0].Rate);
        Assert.Contains("RATE_REACQUISITION_REQUIRED", clone.IncompleteReasons);
        Assert.NotNull((await Head()).Bindings.Single(x => x.Kind == "PAPER_PRICE").PaperCoverageEvidence);
        Assert.Equal(0, await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_main_owner_v1.operations
              WHERE tenant_id={h.Tenant} AND owner='Main.Erp.EstimateSheetPrice.v2'
            """).SingleAsync());
        Assert.Equal(0, await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_estimate_price_v2.source_bindings WHERE tenant_id={h.Tenant}
            """).SingleAsync());
        var activePrice = await owner.LookupAsync(lookup);
        var line = EstimateLine(lookup, activePrice, "1") with { BindingId = binding.Reference.BindingId, UsageReason = "调查毛用量" };
        var attempt = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.CalculateAsync(Guid.NewGuid(),
            new(created.EstimateId, [materialId], [line with { Usage = "2" }])));
        Assert.Equal("EST_PRICE_COVERAGE_INCOMPLETE", attempt.Message);
        var run = await owner.CalculateAsync(Guid.NewGuid(), new(created.EstimateId, [materialId], [line]));
        Assert.Equal(binding.Source, run.Materials.Single().Price.Source);

        Task<EstimateFullDraftV2> Head() => owner.ReadFullDraftAsync(created.EstimateId, null);

        async Task<EstimateDraftBindingV2> Bind(string kind, Guid id, string version)
        {
            var result = await owner.LookupDraftSourceAsync(created.EstimateId, new(kind, id, version, null, null, null));
            Assert.Equal("MATCH", result.State);
            await owner.BindDraftSourceAsync(created.EstimateId, Guid.NewGuid(), (await Head()).ETag,
                new(result.Context, result.Candidate.CandidateId, null));
            return (await Head()).Bindings.Single(x => x.Kind == kind);
        }
    }

    private static EstimateDraftBodyV2 EmptyDraft(DateOnly day) => new("隔离模拟估算", "GENERAL_MATERIAL", "UNKNOWN",
        day, null, null, null, null, null, "UNRESOLVED", null, [], [], [], [], new("COST_ONLY", null, null));

    // 生产 Host 无此适配器。隔离库登记模拟的 Main 受理原件，保留长版本和准确前驱。
    private sealed class SimulatedEstimateOriginals(CP6Context db) : IEstimateDraftOriginalsV2
    {
        internal async Task<EstimateMainRequestOriginalV2> Seed(Guid tenant, EstimateMainRequestOriginalV2? prior)
        {
            await db.Database.ExecuteSqlRawAsync("""
                CREATE TABLE IF NOT EXISTS public.wp0407_simulated_main_request (
                  tenant_id uuid NOT NULL, source_id uuid NOT NULL, root_key text NOT NULL,
                  revision text NOT NULL, original bytea NOT NULL,
                  PRIMARY KEY(tenant_id,source_id,revision));
                """);
            var id = prior is null ? Guid.NewGuid() : Guid.Parse(prior.Reference.Id);
            var version = prior is null ? "9007199254740993" : "9007199254740994";
            var handoff = prior is null
                ? new CommercialSourceHandoffV1(id, version, Guid.NewGuid(), new string('a', 64),
                    Guid.NewGuid(), Guid.NewGuid(), "9007199254740995", "9223372036854775807")
                : prior.SourceHandoff with { RequestVersion = version };
            var reference = new EstimatePriceSourceRefV2("SIMULATED.Main.Intake", id.ToString("D"), version,
                CommercialCanonicalV1.Digest("WP0407-SIMULATED-MAIN", handoff), "MAIN");
            var result = new EstimateMainRequestOriginalV2(prior?.RootKey ?? id.ToString("D"), reference, handoff, prior?.Reference, null);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO public.wp0407_simulated_main_request VALUES
                 ({tenant},{id},{result.RootKey},{version},{CommercialCanonicalV1.Data(result)})
                """);
            return result;
        }

        public async Task<EstimateMainRequestOriginalV2> MainRequest(OperationsAccessV1 access, string legalEntity, string baseCd,
            Guid id, string? version, bool current, CancellationToken ct)
        {
            if (!access.OwnsContext(db) || db.Database.CurrentTransaction is null || legalEntity != "PRICE-L" || baseCd != "BPA")
                throw new OrderPriceCorrectionException("SIMULATED_MAIN_NOT_FOUND", 404);
            var rows = await db.Database.SqlQuery<byte[]>($"""
                SELECT original AS "Value" FROM public.wp0407_simulated_main_request
                  WHERE tenant_id={db.CurrentTenantId} AND source_id={id}
                    AND ({current || version is null} OR revision={version})
                  ORDER BY revision::numeric DESC LIMIT 1 FOR SHARE
                """).ToListAsync(ct);
            var match = rows.Count == 1 ? JsonSerializer.Deserialize<EstimateMainRequestOriginalV2>(rows[0], CommercialCanonicalV1.Json) : null;
            if (match is null) throw new OrderPriceCorrectionException("SIMULATED_MAIN_NOT_FOUND", 404);
            if (current && version is not null && match.Reference.Version != version)
                throw new OrderPriceCorrectionException("EST_SOURCE_STALE", 412);
            return match;
        }

        public Task<EstimateSourceCandidateV2> EngineeringSource(OperationsAccessV1 access, EstimateFullDraftV2 draft,
            string kind, Guid id, string? version, bool current, CancellationToken ct) =>
            throw new OrderPriceCorrectionException("SIMULATED_ENGINEERING_NOT_FOUND", 404);

        internal async Task<EstimateSealedVersionRefV2> SeedVersion(Guid tenant, EstimateFullDraftV2 original)
        {
            await db.Database.ExecuteSqlRawAsync("""
                CREATE TABLE IF NOT EXISTS public.wp0407_simulated_sealed_version (
                  tenant_id uuid NOT NULL, estimate_id uuid NOT NULL, version_no bigint NOT NULL,
                  digest text NOT NULL, original bytea NOT NULL, PRIMARY KEY(tenant_id,estimate_id,version_no));
                """);
            var bytes = CommercialCanonicalV1.Data(original);
            var version = new EstimateSealedVersionRefV2(1, MainOwnerOperationJournalV1.Digest(bytes));
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO public.wp0407_simulated_sealed_version VALUES
                  ({tenant},{original.EstimateId},{version.VersionNo},{version.Digest},{bytes})
                """);
            return version;
        }

        public async Task<EstimateFullDraftV2> SealedVersion(OperationsAccessV1 access, EstimateFullDraftV2 head,
            EstimateSealedVersionRefV2 version, CancellationToken ct)
        {
            if (!access.OwnsContext(db) || db.Database.CurrentTransaction is null)
                throw new OrderPriceCorrectionException("SIMULATED_VERSION_NOT_FOUND", 404);
            var bytes = await db.Database.SqlQuery<byte[]>($"""
                SELECT original AS "Value" FROM public.wp0407_simulated_sealed_version
                  WHERE tenant_id={db.CurrentTenantId} AND estimate_id={head.EstimateId}
                    AND version_no={version.VersionNo} AND digest={version.Digest}
                """).SingleOrDefaultAsync(ct);
            if (bytes is null || MainOwnerOperationJournalV1.Digest(bytes) != version.Digest)
                throw new OrderPriceCorrectionException("SIMULATED_VERSION_NOT_FOUND", 404);
            return JsonSerializer.Deserialize<EstimateFullDraftV2>(bytes, CommercialCanonicalV1.Json)!;
        }
    }
}
