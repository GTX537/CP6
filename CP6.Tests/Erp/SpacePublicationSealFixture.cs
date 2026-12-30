using System.Data.Common;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Space;
using CP6.Core.Services.Space.Compatibility;
using CP6.Core.Services.Wms;
using CP6.Space.Application;
using CP6.Space.Domain;
using CP6.Space.Infrastructure;
using CP6.WebApi.Seed;
using CP6.WebApi.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Npgsql;

[assembly: HostingStartup(typeof(CP6.Tests.Erp.SealApprovalHostingStartup))]

namespace CP6.Tests.Erp;

public sealed class SealApprovalHostingStartup : IHostingStartup
{
    internal const string FixtureSwitch = "CP6_TEST_SPACE_SEAL_APPROVAL";
    public void Configure(IWebHostBuilder builder) => builder.ConfigureServices(services =>
    {
        if (Environment.GetEnvironmentVariable(FixtureSwitch) == "isolated")
            services.AddScoped<IPublicationApprovalSource, TestSealApprovals>();
    });
}

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    // 只在隔离库模拟历史源端。前驱必须走真实接收、决定和确认，不能手填 WMS 水位。
    private sealed class HistoricalSource(SimulatedSpacePublisher source) : ISpaceAdoptionSourceV1
    {
        public Guid? SandboxId => null;
        public Task<SpacePublicationAuthorityV1?> CurrentOwnedAsync(OperationsAccessV1 access,
            Guid tenant, Guid actor, string digest, CancellationToken ct) =>
            source.CurrentOwnedAsync(access, tenant, actor, digest, ct);
        public Task<bool> GuardCurrentOwnedAsync(OperationsAccessV1 access, Guid tenant, Guid executionId,
            string digest, string scope, CP6.Core.Services.Plm.EngineeringSourceRefV1 guard, CancellationToken ct) =>
            source.GuardCurrentOwnedAsync(access, tenant, executionId, digest, scope, guard, ct);
        public Task<bool> MatchesOutcomeOwnedAsync(OperationsAccessV1 access, SpaceGuardRequestV1 request,
            SpaceGuardResponseV1 response, CancellationToken ct) => source.MatchesOutcomeOwnedAsync(access, request, response, ct);
        public Task<SpaceGuardResponseV1?> DispatchAsync(SpaceGuardRequestV1 request, CancellationToken ct) =>
            source.DispatchAsync(request, ct);
    }

    private sealed record SealFixture(string Database, Harness H, SpaceContext Space, ServiceProvider Provider,
        SpacePublicationFreezeService Service, SpacePublicationInput Input, PublicationFreezeContext Reservation,
        PublicationSealRequest Body, TestSealApprovals Source, StartWriteHook Hook, CommitFault Fault) : IAsyncDisposable
    {
        internal Task<PublicationSealResponse> Submit(string key = "order-A/07", PublicationSealRequest? body = null)
            => Service.SealAsync(key, body ?? Body, () => Input, default);
        internal Task<PublicationSealResult> Recover(string key = "order-A/07") =>
            Service.LookupAsync("SOURCE_FREEZE", Reservation.TargetKey, key, default);
        internal async Task<string> State() => JsonSerializer.Serialize(new
        {
            original = await ManifestWriteSet(H), design = await SpaceDesignWriteSet(Space),
            model = await Space.Models.AsNoTracking().SingleAsync(),
            facts = await Space.Database.SqlQueryRaw<string>("""
                SELECT jsonb_build_array(
                    (SELECT jsonb_agg(to_jsonb(h) ORDER BY version_id) FROM cp6_space_gate_v1.heads h),
                    (SELECT count(*) FROM cp6_space_gate_v1.bindings),
                    (SELECT count(*) FROM cp6_space_publication_v1.seals),
                    (SELECT count(*) FROM cp6_space_publication_v1.targets),
                    (SELECT count(*) FROM cp6_space_publication_v1.source_refs),
                    (SELECT count(*) FROM cp6_space_publication_v1.commands),
                    (SELECT count(*) FROM cp6_space_publication_v1.outbox))::text AS "Value"
                """).SingleAsync()
        });
        internal async Task Reject(int status, string? code = null, string key = "order-A/07", PublicationSealRequest? body = null)
        {
            var before = await State();
            var problem = await Assert.ThrowsAsync<SpaceProblemException>(() => Submit(key, body));
            Assert.Equal(status, problem.StatusCode);
            if (code != null) Assert.Equal(code, problem.Code);
            Assert.Equal(before, await State());
        }
        public async ValueTask DisposeAsync()
        {
            await Provider.DisposeAsync();
            await Space.DisposeAsync();
            await H.DisposeAsync();
        }
    }

    private sealed class SealRole(string? member) : DbTransactionInterceptor
    {
        public override async ValueTask<DbTransaction> TransactionStartedAsync(DbConnection connection,
            TransactionEndEventData eventData, DbTransaction result, CancellationToken cancellationToken = default)
        {
            if (member != null)
            {
                using var quoting = new NpgsqlCommandBuilder();
                await using var enter = new NpgsqlCommand("SET LOCAL ROLE " + quoting.QuoteIdentifier(member),
                    (NpgsqlConnection)connection, (NpgsqlTransaction)result);
                await enter.ExecuteNonQueryAsync(cancellationToken);
            }
            return result;
        }
    }

    private async Task<SealFixture> PrepareSeal(bool approved = true, int extraLocations = 0, string? member = null,
        bool attributeGap = false, bool beforeDelivery = false, bool advanceLegacy = false, long sourceRevision = 7,
        bool deliverySandbox = false, int memberCount = 1, bool delta = false)
    {
        var database = await server.CreateIsolatedDatabaseAsync();
        var h = await SeedForDatabase(database);
        await SpaceAuditPermissionSeed.EnsureSeededAsync(h.Db);
        await GrantSpaceDesignActions(h, "model:read", "model:validate", "model:publish", "source:publish");
        // 历史采用需要草稿仓库的控制快照。让旧发布的站点回退码与正式仓库一致。
        var warehouseCommand = await NewWarehouseDraft(h, "SITE");
        var site = warehouseCommand.SiteId;
        var warehouse = (await WarehouseDrafts(h).CreateAsync(warehouseCommand)).WarehouseId;
        await EngineeringAction(h, "wms-warehouse", "hierarchy-policy");
        await Hierarchy(h).SaveAsync(warehouse, Policy());
        var drafts = LocationDrafts(h);
        var context = await drafts.ContextAsync(warehouse);
        var location = (await drafts.CreateAsync(warehouse, new(Guid.NewGuid(), context.Creation.AuthorityVersion,
            null, context.Policy.Reference.Version, context.HierarchyRevision, "ZONE", "封存隔离库位", null, 1, null))).LocationId;
        await EngineeringAction(h, "space-site", "edit");
        await AdoptionPermissions(h);
        var locations = new List<Guid> { location };
        for (var i = 1; i < memberCount; ++i)
        {
            context = await drafts.ContextAsync(warehouse);
            locations.Add((await drafts.CreateAsync(warehouse, new(Guid.NewGuid(), context.Creation.AuthorityVersion,
                null, context.Policy.Reference.Version, context.HierarchyRevision, $"ZONE-{i}", "隔离复用库位", null, 1, null))).LocationId);
        }
        var ids = await TargetSources(h, warehouse, memberCount, site);
        var id = ids[0];
        var sources = await h.Db.Space_Locations.Where(x => ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id);
        var floorId = sources[id].FloorId!.Value;
        var zone = Guid.NewGuid();
        var rack = Guid.NewGuid();
        h.Db.Space_Zones.Add(new() { Id = zone, FloorId = floorId, ZoneCode = "Z", ZoneName = "隔离分区" });
        h.Db.Space_Racks.Add(new() { Id = rack, ZoneId = zone, FloorId = floorId, RackCode = "R",
            Cols = memberCount, Levels = 1, DepthCount = 1, CellW = 100, CellH = 100, CellD = 100 });
        var mappings = new List<SpaceTargetMappingV1>();
        for (var i = 0; i < ids.Length; ++i)
        {
            var physical = sources[ids[i]];
            mappings.Add(new(physical.Id, physical.Id, "REUSE_EXISTING", locations[i], null));
            physical.RackId = rack;
            physical.Placed = true;
            physical.Status = 1;
            physical.Col = i + 1;
            physical.Level = physical.Depth = 1;
            if (advanceLegacy && (!delta || i == 0)) physical.Version = 2;
        }
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        var plan = await DirectoryPlan(h, warehouse, ids, mappings.ToArray());
        var model = SpaceModel.Create(h.Tenant, site);
        var old = SpaceModelVersion.CreateDraft(h.Tenant, model.Id, 3, "已采用父版");
        var version = SpaceModelVersion.CreateDraft(h.Tenant, model.Id, 4, "待封存版", old.Id);
        var publisher = new SimulatedSpacePublisher();
        ISpaceAdoptionSourceV1 predecessor = advanceLegacy || deliverySandbox ? publisher : new HistoricalSource(publisher);
        var consumer = new SpaceTargetAdoptionService(h.Db, LocationDraftAuthority(h), SpaceTargets(h),
            LocationDrafts(h), ScopeFence(h), predecessor);
        var previous = Publication(plan) with { System = PublicationWire.SystemName,
            Namespace = PublicationWire.Namespace, Layout = old.Id.ToString("D") };
        // 省略的成员沿用前驱的真实路径和属性，前驱仍由 WMS 独立接收、保护、采用和确认。
        if (delta)
        {
            previous = previous with { Items = previous.Items.Select(x => x.SourceId == id ? x : x with
            {
                Path = JsonSerializer.Serialize(new { siteId = site, floorLogicalId = floorId, zoneLogicalId = zone,
                    aisleLogicalId = (Guid?)null, rackLogicalId = rack, columnNo = sources[x.SourceId].Col,
                    levelNo = 1, depthNo = 1 }, JsonSerializerOptions.Web),
                Attributes = """{"width":100,"height":100,"depth":100,"maxLoad":null,"locationType":null,"attributes":[]}"""
            }).ToArray() };
        }
        var received = await consumer.ReceiveAsync(warehouse, Delivery(publisher, previous, plan.Cut.OperationId));
        var applied = await consumer.CommandAsync(warehouse, AdoptionCommand(received));
        Assert.Equal("APPLIED", applied.State);
        Assert.Equal("CONFIRMED", (await consumer.CommandAsync(warehouse, AdoptionCommand(applied))).PostCommit);
        if (advanceLegacy)
        {
            // 父版 B 已真实采用旧号 2，本次 S 的旧号为 3，允许目录内容变化。
            await h.Db.Space_Locations.Where(x => ids.Contains(x.Id) && x.Version == 2)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Version, 3));
        }
        var cut = await SpaceTargets(h).CheckAsync(warehouse, plan.Cut.TargetId,
            new(Guid.NewGuid(), plan.Cut.Definition, "ADOPT", ids));
        Assert.Equal("READY", cut.State);
        var originals = new Dictionary<Guid, SpaceSourceItemV1>();
        for (var page = 1; ; ++page)
        {
            var directory = await Identities(h).ListAsync(site, page);
            foreach (var item in directory.Items) originals.Add(item.SourceLocationId, item);
            if (!directory.HasMore) break;
        }
        var current = originals[id];
        foreach (var m in cut.Members)
        {
            var row = originals[m.SourceLocationId];
            var revision = delta && row.SourceLocationId != id ? 3 : sourceRevision;
            await Identities(h).RecordAsync(new(Guid.NewGuid(), h.Tenant, site, row.SourceLocationId, floorId, row.NativeEtag,
                row.ItemDigest, $"SIMULATED/SPACE/legacy/{revision}", "57",
                SpaceAdoptionWireV1.Rev(revision), SpaceAdoptionWireV1.Rev(revision - 1), new string('a', 64),
                m.MappingDecision));
        }
        var connection = h.Db.Database.GetConnectionString()!;
        var execution = new SpaceDesignExecution(h.Tenant, h.User);
        var db = SpaceDesignContext(connection, execution);
        var role = new SealRole(member);
        if (member != null)
        {
            // 仅隔离库。组在新迁移前直接持有冻结原件，成员无新表直授。
            await db.GetService<IMigrator>().MigrateAsync("20261223090000_SpaceS5AuthorizationV1");
            using var quoting = new NpgsqlCommandBuilder();
            var group = quoting.QuoteIdentifier(member + "_group");
            var login = quoting.QuoteIdentifier(member);
            var graph = OperationsOwnerV1.GraphTableNames(h.Db, OperationsOwnerV1.PhysicalSite, true);
            var graphTables = string.Join(",", graph.Business.Concat(graph.Masters).Distinct());
            const string schemas = "public,cp6_main_owner_v1,cp6_space_gate_v1,cp6_space_source_v1,cp6_authentication_v1," +
                "cp6_platform_admin_guard_v1,cp6_physical_site_identity_v1,cp6_wms_space_target_v1,cp6_wms_adoption_v1," +
                "cp6_location_draft_v1,cp6_location_control_v1,cp6_warehouse_draft_v1,cp6_location_hierarchy_v1";
            var grants = $"""
                CREATE ROLE {group} NOLOGIN;
                CREATE ROLE {login} NOLOGIN;
                GRANT {group} TO {login};
                GRANT USAGE ON SCHEMA {schemas} TO {group};
                GRANT USAGE ON SCHEMA cp6_storage_space TO {group};
                GRANT USAGE ON SEQUENCE cp6_storage_space.rowversion_v1 TO {group};
                GRANT SELECT ON ALL TABLES IN SCHEMA {schemas} TO {group};
                GRANT EXECUTE ON FUNCTION cp6_authentication_v1.acquire(),cp6_platform_admin_guard_v1.acquire(),
                    cp6_physical_site_identity_v1.payload(jsonb) TO {group};
                GRANT UPDATE ON {graphTables},public."Space_Model",public."Space_ModelVersion",public."Space_ValidationRun",
                    public."Space_Site",public."Space_Floor",public."Space_Location",public."T_WmsBin",
                    cp6_location_draft_v1.locations,cp6_location_control_v1.controls,cp6_platform_admin_guard_v1.root,
                    cp6_physical_site_identity_v1.heads,cp6_physical_site_identity_v1.versions TO {group};
                GRANT INSERT ON cp6_main_owner_v1.operations,cp6_space_gate_v1.bindings TO {group};
                GRANT UPDATE(lock_xact) ON cp6_space_gate_v1.heads TO {group};
                """;
            await db.Database.ExecuteSqlRawAsync(grants);
        }
        if (beforeDelivery) await db.GetService<IMigrator>().MigrateAsync("20261226010000_SpacePublicationSealV1");
        else await db.Database.MigrateAsync();
        db.AddRange(model, old, version);
        var level = Guid.NewGuid();
        foreach (var v in new[] { old, version })
        {
            const string boundary = """{"schemaVersion":1,"points":[[0,0],[300000,0],[300000,300000],[0,300000]]}""";
            var floor = SpaceFloorRevision.Create(h.Tenant, v.Id, floorId, site, 1, current.FloorCode, "楼层", 0, 3000);
            floor.ConfigureBoundary(boundary, "LOCAL_MM_Z_UP");
            var area = SpaceZoneRevision.Create(h.Tenant, v.Id, zone, floorId, "Z", 1);
            area.ConfigureShape(boundary);
            var shelf = SpaceRackRevision.Create(h.Tenant, v.Id, rack, floorId, zone, "R");
            var columns = memberCount + (v == version ? extraLocations : 0);
            shelf.ConfigureGeometry(500, 500, 0, 0, columns * 100, 100, 100);
            db.AddRange(floor, area, shelf, SpaceRackLevelRevision.Create(h.Tenant, v.Id, level, rack, 1, 0, 100, columns, 1, 100, 100),
                SpaceLocationRevision.Create(h.Tenant, v.Id, id, floorId, rack, current.LocationCode, 1, 1, 1, 100, 100, 100));
            for (var i = 1; i < memberCount; ++i)
                db.Add(SpaceLocationRevision.Create(h.Tenant, v.Id, ids[i], floorId, rack,
                    originals[ids[i]].LocationCode, i + 1, 1, 1, 100, 100, 100));
            for (var i = memberCount + 1; i <= columns; i++)
                db.Add(SpaceLocationRevision.Create(h.Tenant, v.Id, Guid.NewGuid(), floorId, rack,
                    $"OUTSIDE-{i}", i, 1, 1, 100, 100, 100));
        }
        await db.SaveChangesAsync();
        old.BeginValidation();
        old.MarkReady(SpaceDesignSampleHash, "旧规则", SpaceDesignSampleHash);
        old.BeginPublishing();
        old.MarkPublished(h.User, DateTime.UtcNow);
        model.BeginCutover(Guid.NewGuid());
        model.MarkFrozen();
        model.MarkBootstrapping();
        model.MarkVerified(old);
        model.ActivateDesignV1();
        model.ReserveDraft(version);
        if (attributeGap)
        {
            AddTemperature(db, h.Tenant, version.Id, id);
            version.TouchContent();
        }
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var hook = new StartWriteHook();
        var fault = new CommitFault();
        var source = new TestSealApprovals { SandboxId = predecessor.SandboxId };
        var provider = new ServiceCollection()
            .AddScoped<ITenantContext, TenantContext>()
            .AddScoped(sp => new CP6Context(new DbContextOptionsBuilder<CP6Context>().UseNpgsql(connection)
                .AddInterceptors(hook, fault, role).Options, sp.GetRequiredService<ITenantContext>()))
            .AddScoped(_ => SpaceDesignContext(connection, execution))
            .AddScoped(sp =>
            {
                var local = h with { Db = sp.GetRequiredService<CP6Context>() };
                return new SpacePublicationParticipant(local.Db, LocationDraftAuthority(local), SpaceTargets(local),
                    ScopeFence(local), sp.GetRequiredService<IPublicationApprovalSource>()) { DeliveryProvider = source.Delivery };
            })
            .AddSingleton<IPublicationApprovalSource>(source)
            .AddScoped(sp => Adoptions(h with { Db = sp.GetRequiredService<CP6Context>() }))
            .AddScoped<ISpaceWarehouseResolver, Cp6SpaceWarehouseResolver>()
            .AddScoped<ISpaceWmsAdapter, Cp6SpaceWmsAdapter>()
            .AddScoped<ISpaceValidationProfileProvider, DefaultSpaceValidationProfileProvider>()
            .BuildServiceProvider();
        var access = SealSiteAccess(execution, site);
        var clock = new SystemSpaceClock();
        var engine = new SpaceValidationEngine();
        await using (var resources = provider.CreateAsyncScope())
        {
            resources.ServiceProvider.GetRequiredService<ITenantContext>().CurrentTenantId = h.Tenant;
            var profiles = resources.ServiceProvider.GetRequiredService<ISpaceValidationProfileProvider>();
            await new SpaceValidationService(db, execution, clock, access, profiles, engine).RequestValidationAsync(version.Id);
            await using var worker = SpaceDesignContext(connection, execution);
            await using var ledger = SpaceDesignContext(connection, execution);
            await using var main = ValidationMainServices(connection);
            var processor = new SpaceValidationJobProcessor(worker, clock, profiles, engine,
                main.GetRequiredService<ISpaceArtifactWriteAuthority>());
            var runner = new SpaceJobProcessorRunner(new EfSpaceJobLeaseStore(ledger, clock), [processor]);
            Assert.True(await runner.RunNextAsync(SpaceJobType.Validate, "wp1308-seal"));
        }
        db.ChangeTracker.Clear();
        if (member != null)
        {
            await db.DisposeAsync();
            db = new SpaceContext(new DbContextOptionsBuilder<SpaceContext>().UseNpgsql(connection)
                .AddInterceptors(role).Options, execution, clock);
        }
        var service = SealService(db, execution, access, provider);
        var input = new SpacePublicationInput(site, model.Id, version.Id, version.ContentRevision, old.Id.ToString("D"),
            new(warehouse, cut.TargetId, cut.Definition.Version, cut.Definition.Digest)
                { PrecheckId = cut.OperationId, CutDigest = cut.CutDigest }, delta ? "DELTA" : "FULL_SNAPSHOT");
        var preview = await service.PreviewAsync(input, new("Floor", null, null, false, 1, null), null, default);
        if (attributeGap)
        {
            Assert.Equal("Ready", preview.Status);
            Assert.Equal(0, preview.BoundLocations);
            Assert.Contains(preview.Issues, x => x.Code == "SOURCE_BINDING_MISSING" && x.LogicalId == id);
            Assert.DoesNotContain(preview.Issues, x => x.Code == "VALIDATION_NOT_CURRENT");
        }
        else if (extraLocations == 0) Assert.True(preview.DesignEligible, string.Join(",", preview.Issues.Select(x => x.Code)));
        else Assert.Contains(preview.Issues, x => x.Code == (extraLocations >= 2000 ? "MANIFEST_TOO_LARGE" : "NOT_IN_TARGET"));
        var reservation = await service.ReserveAsync(input, preview.PreviewDigest, default);
        var reference = new PublicationDecisionRef("SPACE-PUB-01", Guid.NewGuid(), "1", new string('e', 64));
        var proof = new PublicationApproval("SIMULATED/EXTERNAL", reference, "SOURCE_FREEZE",
            reservation.ApprovalBinding!, "SIMULATED/COMMIT", "", DateTimeOffset.UtcNow.AddMinutes(-1),
            DateTimeOffset.UtcNow.AddHours(1), false);
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE public.test_seal_approval(tenant uuid, id uuid, body bytea NOT NULL,
                issued_xact xid8 NOT NULL DEFAULT pg_current_xact_id(), revoked boolean NOT NULL DEFAULT false,
                expires timestamptz NOT NULL DEFAULT clock_timestamp()+interval '1 hour', PRIMARY KEY(tenant,id))
            """);
        if (member != null)
        {
            using var quoting = new NpgsqlCommandBuilder();
            var grant = "GRANT SELECT,UPDATE ON public.test_seal_approval TO " + quoting.QuoteIdentifier(member + "_group");
            await db.Database.ExecuteSqlRawAsync(grant);
        }
        if (approved) await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO public.test_seal_approval(tenant,id,body)
            VALUES({h.Tenant},{reference.Id},{JsonSerializer.SerializeToUtf8Bytes(proof)})
            """);
        return new(database, h, db, provider, service, input, reservation,
            new(version.Id, "preview-A", preview.PreviewDigest, reservation.ContextRef, version.ContentRevision,
                preview.WriteGateRevision, reference, "批准源发布"), source, hook, fault);
    }

    private static CompatibilitySpaceDesignAccessEvaluator SealSiteAccess(SpaceDesignExecution execution, Guid site) =>
        new(execution, Options.Create(new SpaceCompatibilityOptions
        {
            DesignApiEnabled = true, Sites = [new() { TenantId = execution.TenantId, SiteId = site,
                Mode = SpaceSiteMode.DesignV1, CutoverState = SpaceCutoverState.DesignV1,
                Evidence = new() { BootstrapVerified = true, RuntimeHashVerified = true, WmsIdentityVerified = true } }]
        }));

    private static SpacePublicationFreezeService SealService(SpaceContext db, SpaceDesignExecution execution,
        ISpaceDesignAccessEvaluator access, ServiceProvider provider)
    {
        var factory = provider.GetRequiredService<IServiceScopeFactory>();
        return new(db, execution, access, new SpaceDesignWriteAuthority(new OperationsHttp(), factory, execution),
            factory, new(), new(), new DataProtectionSpaceCursorCodec(new EphemeralDataProtectionProvider(),
                new CP6.Core.Services.Space.Observability.SpaceExecutionContextAccessor(), new OperationsHttp(), new SystemSpaceClock()));
    }
}

internal sealed class TestSealApprovals : IPublicationApprovalSource, IPublicationSandbox
{
    internal IPublicationDeliveryOwner? Delivery { get; set; }
    public Guid? SandboxId { get; init; }
    internal Func<NpgsqlTransaction, Task>? Before;
    internal int Reads;
    public async Task<PublicationApproval?> HoldAsync(DbTransaction transaction, Guid tenant,
        PublicationDecisionRef decision, CancellationToken ct)
    {
        var tx = (NpgsqlTransaction)transaction;
        Interlocked.Increment(ref Reads);
        if (Before != null) await Before(tx);
        await using var cmd = new NpgsqlCommand("""
            SELECT body,issued_xact::text,revoked,expires FROM public.test_seal_approval
            WHERE tenant=@tenant AND id=@id FOR SHARE
            """, tx.Connection, tx);
        cmd.Parameters.AddWithValue("tenant", tenant);
        cmd.Parameters.AddWithValue("id", decision.Id);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        return JsonSerializer.Deserialize<PublicationApproval>(reader.GetFieldValue<byte[]>(0))! with
        {
            CommittedXact = reader.GetString(1), Revoked = reader.GetBoolean(2),
            ExpiresAt = reader.GetFieldValue<DateTimeOffset>(3)
        };
    }
}
