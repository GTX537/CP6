using System.Net;
using System.Text;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Space;
using CP6.Core.Services.Wms;
using CP6.Space.Domain;
using CP6.Space.Infrastructure;
using CP6.Tests.Platform;
using CP6.WebApi.Seed;
using Microsoft.EntityFrameworkCore;
using ManifestJournal = CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    // 每次拒绝后对照实际数据库，覆盖源观察、决定、仓库、冻结门和 Main 日志。
    private static async Task<string> ManifestWriteSet(Harness h) => JsonSerializer.Serialize(new
    {
        source = await h.Db.Space_Locations.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync(),
        bins = await h.Db.WmsBins.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync(),
        locations = await h.Db.Locations.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync(),
        counts = await h.Db.Database.SqlQuery<string>($"""
            SELECT jsonb_build_array(
                (SELECT count(*) FROM cp6_space_source_v1.observations WHERE tenant_id={h.Tenant}),
                (SELECT count(*) FROM cp6_wms_space_target_v1.definitions WHERE tenant_id={h.Tenant}),
                (SELECT count(*) FROM cp6_wms_space_target_v1.prechecks WHERE tenant_id={h.Tenant}),
                (SELECT count(*) FROM cp6_wms_adoption_v1.intakes WHERE tenant_id={h.Tenant}),
                (SELECT count(*) FROM cp6_wms_adoption_v1.decisions WHERE tenant_id={h.Tenant}),
                (SELECT count(*) FROM cp6_main_owner_v1.operations WHERE tenant_id={h.Tenant})
            )::text AS "Value"
            """).SingleAsync()
    });

    [CurrentPermissionPostgresFact]
    public async Task SpacePubManifest_strict_revision_lineage_and_wire_numbers_have_no_effect()
    {
        await using var h = await Seed();
        var pair = await DirectoryPair(h);
        var original = Publication(pair);
        var item = original.Items[0];
        var baseline = await ManifestWriteSet(h);
        var longCode = new string('S', 100);
        var wide = PublicationWire.Write(original with { Items = [item with { Code = longCode }] }, pair.Cut.OperationId);
        Assert.Equal(longCode, Assert.Single(wide.Envelope.Publication.Items).Code);
        Assert.Equal(400, Assert.Throws<OrderPriceCorrectionException>(() => PublicationWire.Write(
            original with { Items = [item with { Code = longCode + "X" }] }, pair.Cut.OperationId)).Status);
        Assert.Equal(baseline, await ManifestWriteSet(h));
        Assert.Equal(long.MaxValue, SpaceSourceIdentityService.PublicationRevision("9223372036854775807"));
        Assert.Equal(1L, SpaceSourceIdentityService.PublicationRevision("1"));
        foreach (var raw in new string?[] { null, "", "0", "-0", "-1", "+1", "01", " 7", "7 ", "7\n",
                     "1e1", "7.0", "v7", "9223372036854775808" })
        {
            var invalid = Assert.Throws<OrderPriceCorrectionException>(() =>
                SpaceSourceIdentityService.PublicationRevision(raw));
            Assert.Equal((422, "SOURCE_LOCATION_VERSION_INVALID"), (invalid.Status, invalid.Message));
            var p = original with { Items = [item with { Revision = raw! }] };
            var bytes = JsonSerializer.SerializeToUtf8Bytes(SpaceAdoptionWireV1.Source(p), JsonSerializerOptions.Web);
            Assert.Equal(400, Assert.Throws<OrderPriceCorrectionException>(() =>
                PublicationWire.Read(new(Guid.NewGuid(), pair.Cut.OperationId, "SIMULATED", ManifestJournal.Digest(bytes),
                    [new(1, 1, bytes)]))).Status);
            Assert.Equal(baseline, await ManifestWriteSet(h));
        }
        var valid = original with { Items = [item with { Revision = "9223372036854775807" }] };
        var json = JsonSerializer.Serialize(SpaceAdoptionWireV1.Source(valid), JsonSerializerOptions.Web);
        const string field = "\"revision\":\"9223372036854775807\"";
        Assert.Contains(field, json);
        foreach (var bad in new[] { json.Replace(field, "\"revision\":9223372036854775807"),
                     json.Replace(field + ",", ""), json.Replace(field, field + "," + field),
                     json.Replace(field, field + ",\"extra\":true") })
        {
            var bytes = Encoding.UTF8.GetBytes(bad);
            Assert.Equal(400, Assert.Throws<OrderPriceCorrectionException>(() =>
                PublicationWire.Read(new(Guid.NewGuid(), pair.Cut.OperationId, "SIMULATED", ManifestJournal.Digest(bytes),
                    [new(1, 1, bytes)]))).Status);
            Assert.Equal(baseline, await ManifestWriteSet(h));
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task SpacePubManifest_whole_limits_precede_transport_and_strict_roundtrip()
    {
        await using var h = await Seed();
        var pair = await DirectoryPair(h);
        var template = Publication(pair);
        var check = pair.Cut.OperationId;
        var members = Enumerable.Range(0, 2000).Select(_ => Guid.NewGuid()).Order().ToArray();
        var items = members.Select((id, i) => new SpaceManifestItemV1(id, "UPSERT", "7", $"S{i}", "[]", "{}")).ToArray();
        var p = template with { Members = members, Items = items };
        var baseline = await ManifestWriteSet(h);
        var encoded = PublicationWire.Write(p, check);
        Assert.Equal(2000, encoded.Envelope.Publication.Items.Length);
        Assert.Equal(ManifestJournal.Digest(encoded.Raw), encoded.RawSha);
        Assert.Equal(ManifestJournal.Encode(p), ManifestJournal.Encode(encoded.Envelope.Publication));
        var parts = encoded.Raw.Chunk(8192).ToArray();
        var delivery = new SpaceDeliveryV1(Guid.NewGuid(), check, "SIMULATED", encoded.RawSha,
            parts.Select((b, i) => new SpaceTransportPartV1(i + 1, parts.Length, b)).ToArray());
        Assert.Equal(encoded.Raw, PublicationWire.Read(delivery).Raw);
        foreach (var bad in new[] { delivery with { Parts = delivery.Parts.Reverse().ToArray() },
                     delivery with { Parts = delivery.Parts[..^1] }, delivery with { RawDigest = new string('a', 64) } })
        {
            Assert.Throws<OrderPriceCorrectionException>(() => PublicationWire.Read(bad));
            Assert.Equal(baseline, await ManifestWriteSet(h));
        }
        foreach (var tooMany in new[] { p with { Members = [..members, Guid.NewGuid()] },
                     p with { Items = [..items, items[0]] } })
        {
            Assert.Equal(413, Assert.Throws<OrderPriceCorrectionException>(() => PublicationWire.Write(tooMany, check)).Status);
            Assert.Equal(baseline, await ManifestWriteSet(h));
        }
        SpacePublicationV1 Padded(int count) => p with
        {
            Items = [items[0] with { Attributes = "{\"unit\":\"毫米\",\"note\":\"" + new string('x', count) + "\"}" }]
        };
        var padding = 2097152 - PublicationWire.Write(Padded(0), check).Raw.Length;
        Assert.Equal(2097152, PublicationWire.Write(Padded(padding), check).Raw.Length);
        Assert.Equal(413, Assert.Throws<OrderPriceCorrectionException>(() =>
            PublicationWire.Write(Padded(padding + 1), check)).Status);
        Assert.Equal(baseline, await ManifestWriteSet(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task SpacePubManifest_exact_committed_head_rejects_history_and_savepoint_writes()
    {
        var hook = new StartWriteHook();
        await using var h = await Seed(hook);
        var (site, warehouse, id, input) = await SourceOriginal(h);
        var service = Identities(h);
        var first = await service.RecordAsync(input);
        var owner = LocationDraftAuthority(h);
        var cut = await SourceApproval(h, warehouse, id);
        var locks = 0;
        hook.Before = command =>
        {
            if (command.CommandText.Contains("LOCK TABLE public.\"Space_Floor\"")) locks++;
            return Task.CompletedTask;
        };
        var baseline = await ManifestWriteSet(h);
        await owner.ExecuteAsync(OperationsOwnerV1.PhysicalSite, "query", true, async (access, ct) =>
        {
            var tx = h.Db.Database.CurrentTransaction!;
            await tx.CreateSavepointAsync("manifest_locks", ct);
            var reader = await SpaceTargets(h).OpenAdoptionReader(access, warehouse, ct);
            Assert.True(await reader.Current(cut, ct));
            Assert.True(await reader.Current(cut, ct));
            Assert.Equal(1, locks);
            await tx.RollbackToSavepointAsync("manifest_locks", ct);
            reader = await SpaceTargets(h).OpenAdoptionReader(access, warehouse, ct);
            Assert.True(await reader.Current(cut, ct));
            Assert.Equal(2, locks);
            var expected = new Dictionary<Guid, long> { [id] = 7 };
            var original = Assert.Single(await service.PublicationHeadsAsync(access, site, expected, ct)).Value;
            Assert.Equal(first, original.Item);
            Assert.Equal(ManifestJournal.Encode(first), original.Raw);
            await tx.CreateSavepointAsync("manifest_child", ct);
            await service.RecordOwnedAsync(access, input with { OperationId = Guid.NewGuid() }, ct);
            await tx.ReleaseSavepointAsync("manifest_child", ct);
            Assert.Empty(await service.PublicationHeadsAsync(access, site, expected, ct));
            await using var other = server.Context(new CP6.Core.Services.Common.TenantContext { CurrentTenantId = h.Tenant });
            Assert.Equal(1, await other.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM cp6_space_source_v1.observations
                WHERE tenant_id={h.Tenant} AND source_id={id}
                """).SingleAsync());
            await tx.RollbackToSavepointAsync("manifest_locks", ct);
            return true;
        });
        hook.Before = null;
        Assert.Equal(baseline, await ManifestWriteSet(h));
        await h.Db.Space_Locations.Where(x => x.Id == id).ExecuteUpdateAsync(x => x.SetProperty(l => l.Status, 1));
        var changed = Assert.Single((await service.ListAsync(site)).Items);
        await service.RecordAsync(input with { OperationId = Guid.NewGuid(), Revision = "8", PreviousRevision = "7",
            PreviousDigest = first.ItemDigest, NativeVersion = "58", ItemDigest = changed.ItemDigest, NativeEtag = changed.NativeEtag });
        baseline = await ManifestWriteSet(h);
        await owner.ExecuteAsync(OperationsOwnerV1.PhysicalSite, "query", false, async (access, ct) =>
        {
            Assert.Equal(first, await service.ReadCommittedAsync(access, site, id, 7, ct));
            Assert.Empty(await service.PublicationHeadsAsync(access, site, new Dictionary<Guid, long> { [id] = 7 }, ct));
            Assert.Single(await service.PublicationHeadsAsync(access, site, new Dictionary<Guid, long> { [id] = 8 }, ct));
            return true;
        });
        Assert.Equal(baseline, await ManifestWriteSet(h));
    }

    [CurrentPermissionPostgresFact]
    public async Task SpacePubManifest_whole_scope_mapping_dependencies_aliases_and_predecessors()
    {
        await using var h = await Seed();
        var pair = await DirectoryPair(h);
        var cut = pair.Cut;
        var definition = await SpaceTargets(h).ReadAsync(cut.WarehouseId, cut.TargetId);
        await EngineeringAction(h, "space-site", "edit");
        var version = Guid.NewGuid();
        var bindings = new List<VersionItemBinding>();
        var rows = new List<PublicationLocation>();
        foreach (var current in (await Identities(h).ListAsync(pair.Site.Id)).Items.OrderBy(x => x.SourceLocationId))
        {
            var id = current.SourceLocationId;
            var member = cut.Members.Single(x => x.SourceLocationId == id);
            var operation = Guid.NewGuid();
            var item = await Identities(h).RecordAsync(new(operation, h.Tenant, pair.Site.Id, id,
                current.FloorId, current.NativeEtag, current.ItemDigest, $"SIMULATED/{id:D}", "57", "7", "6",
                new string('a', 64), member.MappingDecision));
            rows.Add(new(id, current.FloorId, current.LocationCode, null, current.ItemDigest, true,
                "{\"level\":1}", "{\"unit\":null}", [current.FloorId]));
            bindings.Add(new(version, 2, id, new(operation, 1, item, ManifestJournal.Encode(item)), current.NativeEtag, current.PublishVersion));
        }
        Assert.Equal(2, rows.Count);
        var content = ManifestJournal.Encode(rows);
        var design = new PublicationDesign(h.Tenant, pair.Site.Id, Guid.NewGuid(), version, 2, null, null,
            "FULL_SNAPSHOT", ManifestJournal.Digest(content), new string('b', 64), "rules-v1", "cp6-wms-v1",
            new string('c', 64), rows.ToArray(), [], content, "space-publish-plan-v1");
        var baseline = await ManifestWriteSet(h);
        PublicationAssessment Assess(PublicationDesign? model = null, SpaceTargetDefinitionV1? target = null,
            SpaceTargetPrecheckV1? check = null, VersionItemBinding[]? sources = null, PublicationBase? prior = null) =>
            PublicationManifest.Assess(model ?? design, target ?? definition, check ?? cut,
                pair.WarehouseCode, sources ?? bindings.ToArray(), prior);
        async Task Reject(PublicationAssessment result, string code)
        {
            Assert.Null(result.Candidate);
            Assert.Contains(result.Gaps, x => x.Code == code);
            Assert.Equal(baseline, await ManifestWriteSet(h));
        }
        var complete = Assess();
        Assert.Empty(complete.Gaps);
        var candidate = Assert.IsType<PublicationManifest>(complete.Candidate);
        Assert.Equal(definition.MemberIds, candidate.Items.Select(x => x.SourceId));
        Assert.All(candidate.Items, x => Assert.Equal("7", x.Revision));
        Assert.Contains($"L:{cut.Members[0].OperationalLocationId:D}", candidate.Dependencies);
        Assert.All(candidate.Bindings, x => Assert.Equal("3", x.LegacyPublishVersion));
        var identity = new PublicationReservation(version, pair.PublicationId, $"space:{pair.PublicationId:D}",
            "1", Guid.NewGuid(), "1", false);
        var context = new PublicationEnvelopeInput(identity, pair.Protection, "9", new string('d', 64),
            new string('e', 64), "模拟源批准");
        var wire = candidate.Render(context);
        var p = wire.Envelope.Publication;
        Assert.Equal(("1", "CP6.Space", "space-location-publication", "INITIAL"), (p.SchemaVersion, p.System, p.Namespace, p.BaseLayout));
        Assert.Null(p.BaseReceipt);
        Assert.Null(p.Partition);
        Assert.Equal(design.PlanHash, p.PlanHash);
        Assert.Equal(ManifestJournal.Digest(candidate.SourceSnapshot), candidate.SnapshotDigest);
        Assert.Equal(ManifestJournal.Digest(ManifestJournal.Encode(p)), wire.Envelope.ContentDigest);
        Assert.NotEqual(p.PlanHash, wire.RawSha);
        Assert.True(candidate.MinimumEnvelopeBytes <= wire.Raw.Length);
        Assert.Equal(complete.ManifestDigest, wire.Envelope.ManifestDigest);
        Assert.Equal(complete.MemberManifestDigest, wire.Envelope.MemberManifestDigest);
        Assert.Equal(wire.Raw, candidate.Render(context).Raw);
        var note = candidate.Render(context with { Reason = "模拟补充说明" }).Envelope.Publication;
        Assert.Equal(p.ProducerIntentDigest, note.ProducerIntentDigest);
        Assert.NotEqual(p.ProducerRequestDigest, note.ProducerRequestDigest);
        var repeated = Assess(check: cut with { OperationId = Guid.NewGuid() }).Candidate!.Render(context).Envelope.Publication;
        Assert.Equal(p.ProducerIntentDigest, repeated.ProducerIntentDigest);
        Assert.NotEqual(p.ProducerRequestDigest, repeated.ProducerRequestDigest);
        Assert.Throws<OrderPriceCorrectionException>(() => candidate.Render(context with
            { Identity = identity with { VersionId = Guid.NewGuid() } }));
        Assert.Equal(baseline, await ManifestWriteSet(h));
        var a = rows[0];
        var b = rows[1];
        var m = cut.Members[0];
        var child = cut.Members[1];
        await Reject(Assess(design with { Snapshot = [0] }), "SOURCE_PLAN_UNPROVEN");
        await Reject(Assess(design with { Locations = [a with
            { Attributes = "{\"original\":\"" + new string('x', 2097152) + "\"}" }, b] }), "ENVELOPE_TOO_LARGE");
        await Reject(Assess(design with { Locations = Enumerable.Repeat(a, 2001).ToArray() }), "MANIFEST_TOO_LARGE");
        await Reject(Assess(design with { Locations = [a] }), "TARGET_MEMBERS_MISSING");
        await Reject(Assess(design with { Locations = [a, a] }), "DUPLICATE_LOCATION");
        await Reject(Assess(design with { Locations = [a, b with { LogicalId = Guid.NewGuid() }] }), "NOT_IN_TARGET");
        await Reject(Assess(design with { Locations = [a, b with { Code = a.Code }] }), "SOURCE_CODE_CONFLICT");
        await Reject(Assess(design with { Locations = [a, b with { Dependencies = [] }] }), "DEPENDENCY_MISSING");
        await Reject(Assess(design with { CapabilityHash = "" }), "CAPABILITY_UNPROVEN");
        await Reject(Assess(design with { TenantId = Guid.NewGuid() }), "SOURCE_BINDING_CONFLICT");
        await Reject(Assess(sources: [bindings[0]]), "SOURCE_BINDING_MISSING");
        await Reject(Assess(sources: [bindings[0], bindings[0]]), "SOURCE_BINDING_CONFLICT");
        await Reject(Assess(sources: [bindings[0], bindings[1] with { ContentRevision = 1 }]), "SOURCE_BINDING_CONFLICT");
        await Reject(Assess(target: definition with { MemberIds = [a.LogicalId, a.LogicalId] }), "TARGET_MEMBERS_INVALID");
        await Reject(Assess(check: cut with { Action = "STOP" }), "TARGET_PRECHECK_INVALID");
        await Reject(Assess(check: cut with { State = "UNKNOWN" }), "TARGET_PRECHECK_INVALID");
        await Reject(Assess(check: cut with { Members = [m, m] }), "MAPPING_INCOMPLETE");
        await Reject(Assess(check: cut with { Members = [m with { MappingDecision = child.MappingDecision }, child] }), "MAPPING_CONFLICT");
        await Reject(Assess(check: cut with { Members = [m with { BinId = Guid.NewGuid() }, child] }), "MAPPING_CONFLICT");
        await Reject(Assess(check: cut with { Members = [m with { OperationalLocationId = m.SourceLocationId }, child] }), "MAPPING_CONFLICT");
        await Reject(Assess(check: cut with { Members = [m, child with
            { PlannedCreation = child.PlannedCreation! with { ParentLocationId = Guid.NewGuid() } }] }), "DEPENDENCY_MISSING");
        await Reject(Assess(check: cut with { Members = [m with { InitializationCapability = null }, child] }), "CAPABILITY_UNPROVEN");
        await Reject(Assess(check: cut with { Members = [m with { InitializationCapability = "UNSUPPORTED" }, child] }), "CAPABILITY_UNPROVEN");
        var tooWide = m.PlannedCreation! with { Code = new string('L', 31) };
        await Reject(Assess(target: definition with { Mappings = definition.Mappings.Select(x =>
            x.SourceLocationId == m.SourceLocationId ? x with { PlannedCreation = tooWide } : x).ToArray() },
            check: cut with { Members = [m with { PlannedCreation = tooWide }, child] }), "MAPPING_CONFLICT");
        await Reject(Assess(check: cut with { Members = [m with { MappingDecision = null }, child] }), "MAPPING_CONFLICT");
        await Reject(Assess(check: cut with { WarehouseId = Guid.NewGuid() }), "TARGET_PRECHECK_INVALID");
        await Reject(Assess(design with { Kind = "DELTA" }), "BASE_UNPROVEN");
        var alias = new PublicationAlias(a.LogicalId, design.AdapterId, pair.WarehouseCode,
            a.LogicalId.ToString("D").ToUpperInvariant(), "WmsPrimary");
        Assert.Empty(Assess(design with { Aliases = [alias] }).Gaps);
        await Reject(Assess(design with { Aliases = [alias with { Mode = "WmsAlias" }] }), "ALIAS_CONFLICT");
        await Reject(Assess(design with { Aliases = [alias, alias with { LogicalId = b.LogicalId,
            ExternalId = a.LogicalId.ToString("D") }] }), "ALIAS_CONFLICT");
        var old = Guid.NewGuid();
        // 隔离的外部前驱输入，只比较完整目标与已有条目的语义，不执行接收或采用。
        var prior = new PublicationBase(old.ToString("D"), new(SpaceAdoptionWireV1.Owner, Guid.NewGuid(), "1",
            ManifestJournal.Digest(ManifestJournal.Encode(new { old, p.Items }))), definition.MemberIds, p.Items);
        var next = design with { CurrentVersionId = old, BasedOnVersionId = old,
            Locations = [a with { BeforeHash = a.AfterHash }, b with { BeforeHash = b.AfterHash, AfterHash = null }] };
        await Reject(Assess(next, prior: prior), "MISSING_FROM_SNAPSHOT");
        var delta = Assess(next with { Kind = "DELTA" }, prior: prior);
        Assert.Empty(delta.Gaps);
        var successor = delta.Candidate!.Render(context).Envelope.Publication;
        Assert.Equal(prior.Layout, successor.BaseLayout);
        Assert.Equal(prior.Receipt.Id, successor.BaseReceipt);
        Assert.Equal(definition.MemberIds, successor.Members);
        Assert.Empty(successor.Items);
        var changedRevision = prior with { Items = [p.Items[0] with { Revision = "6" }, p.Items[1]] };
        var deltaLine = Assert.Single(Assess(next with { Kind = "DELTA" }, prior: changedRevision).Candidate!.Items);
        Assert.Equal((a.LogicalId, "7", "UPSERT"), (deltaLine.SourceId, deltaLine.Revision, deltaLine.Action));
        await Reject(Assess(design with { CurrentVersionId = old, BasedOnVersionId = old }, prior: prior with
            { Items = [p.Items[0] with { Attributes = "{\"changed\":true}" }, p.Items[1]] }), "SOURCE_REVISION_CONFLICT");
        await Reject(Assess(next with { Kind = "DELTA" }, prior: prior with { Items = [p.Items[0]] }), "BASE_UNPROVEN");
        await Reject(Assess(next, prior: prior with { Layout = Guid.NewGuid().ToString("D") }), "BASE_UNPROVEN");
        await Reject(Assess(design with { Locations = [a, b with { Active = false }] }), "SOURCE_LIFECYCLE_REQUIRED");
        await Reject(Assess(check: cut with { Members = [m with { SourcePublishRevision = "7" }, child] }), "SOURCE_BINDING_CONFLICT");
        var changed = candidate.Items[0] with { Code = "CHANGED" };
        candidate.Items[0] = changed;
        Assert.Throws<OrderPriceCorrectionException>(() => candidate.Render(context));
        Assert.Equal(baseline, await ManifestWriteSet(h));
    }

    private static async Task<(SpaceModelVersion Old, SpaceModelVersion Draft, PublicationTargetRef Target,
        SpaceNativeOriginalV1 Origin, SpaceSourceItemV1 Recorded, string WarehouseCode)> SeedManifestClone(
        Harness h, SpaceContext db, bool maximum)
    {
        await SpaceAuditPermissionSeed.EnsureSeededAsync(h.Db);
        await GrantSpaceDesignActions(h, "model:read");
        // 同码异 ID 的历史库位只能在既有仓构造，草稿仓禁止直接写入库位。
        await GrantMaster(h);
        await EngineeringAction(h, "space-site", "query");
        await EngineeringAction(h, "space-site", "edit");
        var (warehouse, location, code) = await SeedMaster(h, locations: 1);
        var site = Guid.NewGuid();
        h.Db.Space_Sites.Add(new() { Id = site, SiteCode = "S-LEGACY", SiteName = "隔离验收站点", WarehouseCd = code });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        var id = Assert.Single(await TargetSources(h, warehouse, knownSite: site));
        var physical = await h.Db.Space_Locations.SingleAsync(x => x.Id == id);
        var floorId = Assert.IsType<Guid>(physical.FloorId);
        var zone = Guid.NewGuid();
        var rack = Guid.NewGuid();
        h.Db.Space_Zones.Add(new() { Id = zone, FloorId = floorId, ZoneCode = "Z", ZoneName = "模拟分区" });
        h.Db.Space_Racks.Add(new() { Id = rack, ZoneId = zone, FloorId = floorId, RackCode = "R",
            Cols = 1, Levels = 1, DepthCount = 1, CellW = 100, CellH = 100, CellD = 100 });
        physical.RackId = rack;
        physical.Placed = true;
        physical.Status = 1;
        physical.Col = physical.Level = physical.Depth = 1;
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        var current = Assert.Single((await Identities(h).ListAsync(site)).Items);
        var targets = SpaceTargets(h);
        var targetId = Guid.NewGuid();
        var mapping = new SpaceTargetMappingV1(id, id, "REUSE_EXISTING", location, null);
        var definition = await targets.PublishAsync(warehouse, targetId, new(Guid.NewGuid(), null, [id], [mapping]));
        var cut = await targets.CheckAsync(warehouse, targetId, new(Guid.NewGuid(), definition.Definition, "ADOPT", [id]));
        Assert.Equal("READY", cut.State);
        var origin = new SpaceNativeOriginalV1(Guid.NewGuid(), h.Tenant, site, id, floorId, current.NativeEtag,
            current.ItemDigest, "SIMULATED/SPACE/legacy/7", "57", "9223372036854775807", "9223372036854775806",
            new string('a', 64), Assert.Single(cut.Members).MappingDecision);
        if (!maximum) origin = origin with { Revision = "7", PreviousRevision = "6" };
        var recorded = await Identities(h).RecordAsync(origin);
        await db.Database.MigrateAsync();
        var model = SpaceModel.Create(h.Tenant, site);
        var old = SpaceModelVersion.CreateDraft(h.Tenant, model.Id, 3, "模拟父版");
        var draft = SpaceModelVersion.CreateDraft(h.Tenant, model.Id, 4, "未改克隆", old.Id);
        db.AddRange(model, old, draft);
        foreach (var v in new[] { old, draft })
        {
            var floor = SpaceFloorRevision.Create(h.Tenant, v.Id, floorId, site, 1, current.FloorCode, "模拟楼层", 0, 3000);
            var shelf = SpaceRackRevision.Create(h.Tenant, v.Id, rack, floorId, zone, "R");
            shelf.ConfigureGeometry(0, 0, 0, 0, 100, 100, 100);
            db.AddRange(floor, SpaceZoneRevision.Create(h.Tenant, v.Id, zone, floorId, "Z", 1), shelf,
                SpaceRackLevelRevision.Create(h.Tenant, v.Id, Guid.NewGuid(), rack, 1, 0, 100, 1, 1, 100, 100),
                SpaceLocationRevision.Create(h.Tenant, v.Id, id, floorId, rack, current.LocationCode, 1, 1, 1, 100, 100, 100));
        }
        await db.SaveChangesAsync();
        old.BeginValidation();
        old.MarkReady(SpaceDesignSampleHash, "模拟", SpaceDesignSampleHash);
        old.BeginPublishing();
        old.MarkPublished(h.User, DateTime.UtcNow);
        model.BeginCutover(Guid.NewGuid());
        model.MarkFrozen();
        model.MarkBootstrapping();
        model.MarkVerified(old);
        model.ActivateDesignV1();
        model.ReserveDraft(draft);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var target = new PublicationTargetRef(warehouse, cut.TargetId, cut.Definition.Version, cut.Definition.Digest)
            { PrecheckId = cut.OperationId, CutDigest = cut.CutDigest };
        return (old, draft, target, origin, recorded, code);
    }

    [CurrentPermissionPostgresFact]
    public async Task SpacePubManifest_preview_cloned_source_exact_cut_hidden_subkeys_and_invalid_lineage()
    {
        await using var h = await SeedForDatabase(await server.CreateIsolatedDatabaseAsync());
        var connection = h.Db.Database.GetConnectionString()!;
        await using var db = SpaceDesignContext(connection, new(h.Tenant, h.User));
        var (old, draft, target, origin, maximum, code) = await SeedManifestClone(h, db, maximum: true);
        var site = origin.SiteId;
        var id = origin.SourceLocationId;
        await using var host = await AuthenticationApiProcess.Start(connection, SpaceDesignSettings(h.Tenant, site));
        var actor = await Login(host, h);
        async Task<string> State() => JsonSerializer.Serialize(new
        {
            native = await ManifestWriteSet(h),
            design = await SpaceDesignWriteSet(db),
            pointer = await db.Models.AsNoTracking().SingleAsync(),
            rows = await db.LocationRevisions.AsNoTracking().OrderBy(x => x.Id).ToArrayAsync(),
            effects = await db.Database.SqlQueryRaw<int>("""
                SELECT ((SELECT count(*) FROM cp6_space_gate_v1.bindings) +
                        (SELECT count(*) FROM cp6_space_publication_v1.reservations))::int AS "Value"
                """).SingleAsync()
        });
        async Task<byte[]> Preview(PublicationTargetRef reference, HttpStatusCode status = HttpStatusCode.OK)
        {
            var before = await State();
            using var result = await host.Send(OperationsRequest(actor, HttpMethod.Post, PublicationPath + "previews",
                new { siteId = site, modelId = draft.ModelId, versionId = draft.Id.ToString("D").ToUpperInvariant(),
                    expectedContentRevision = 0, expectedPublishedVersionId = old.Id.ToString("D").ToUpperInvariant(),
                    targetDefinitionRef = reference, manifestKind = "FULL_SNAPSHOT" }));
            Assert.True(result.StatusCode == status, await OperationsFailure(result));
            Assert.Equal(before, await State());
            return await result.Content.ReadAsByteArrayAsync();
        }
        var preview = JsonSerializer.Deserialize<JsonElement>(await Preview(target));
        Assert.Equal(1, preview.GetProperty("boundLocations").GetInt32());
        Assert.False(preview.GetProperty("canPublish").GetBoolean());
        Assert.Contains(preview.GetProperty("issues").EnumerateArray(), x => x.GetProperty("code").GetString() == "BASE_UNPROVEN");
        Assert.DoesNotContain("SIMULATED/SPACE", preview.GetRawText());
        var source = preview.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("logicalId").GetGuid() == id);
        Assert.Equal("9223372036854775807", source.GetProperty("sourceLocationVersion").GetString());
        Assert.Equal("3", source.GetProperty("legacyPublishVersion").GetString());
        await Preview(target with { CutDigest = null }, HttpStatusCode.BadRequest);
        var wrong = JsonSerializer.Deserialize<JsonElement>(await Preview(target with { CutDigest = new string('a', 64) }));
        Assert.Contains(wrong.GetProperty("issues").EnumerateArray(), x => x.GetProperty("code").GetString() == "TARGET_PRECHECK_INVALID");
        var missing = target with { PrecheckId = Guid.NewGuid() };
        var concealed = JsonSerializer.Deserialize<JsonElement>(await Preview(missing));
        Assert.Equal("UNKNOWN", concealed.GetProperty("targetState").GetString());
        h.Db.WmsBins.Add(new() { Id = Guid.NewGuid(), WarehouseCd = code, LocationCode = maximum.LocationCode!, Version = 3 });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        var duplicate = JsonSerializer.Deserialize<JsonElement>(await Preview(target));
        Assert.Contains(duplicate.GetProperty("issues").EnumerateArray(), x =>
            x.GetProperty("code").GetString() == "SOURCE_CODE_CONFLICT" && x.GetProperty("logicalId").GetGuid() == id);
        await h.Db.Space_Locations.Where(x => x.Id == id).ExecuteUpdateAsync(x => x.SetProperty(l => l.Status, 2));
        var stale = JsonSerializer.Deserialize<JsonElement>(await Preview(target));
        Assert.Contains(stale.GetProperty("issues").EnumerateArray(), x => x.GetProperty("code").GetString() == "TARGET_PRECHECK_STALE");
        var moved = Assert.Single((await Identities(h).ListAsync(site)).Items);
        var beforeAdvance = await State();
        var exhausted = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Identities(h).RecordAsync(origin with
        {
            OperationId = Guid.NewGuid(), NativeEtag = moved.NativeEtag, ItemDigest = moved.ItemDigest,
            Revision = "1", PreviousRevision = maximum.SourceLocationRevision, PreviousDigest = maximum.ItemDigest, Decision = null
        }));
        Assert.Equal("SPACE_SOURCE_REVISION_EXHAUSTED", exhausted.Message);
        Assert.Equal(beforeAdvance, await State());
        var lineage = await Identities(h).RecordAsync(origin with { OperationId = Guid.NewGuid(), NativeVersion = "07",
            NativeEtag = moved.NativeEtag, ItemDigest = moved.ItemDigest, Revision = null,
            PreviousRevision = null, PreviousDigest = null, Decision = null });
        Assert.Equal("07", lineage.InvalidNative);
        var invalid = await Preview(target, HttpStatusCode.UnprocessableEntity);
        Assert.Contains("SOURCE_LOCATION_VERSION_INVALID", Encoding.UTF8.GetString(invalid));
        await RevokeTransferAction(h, "wms-location", "query");
        var hidden = JsonSerializer.Deserialize<JsonElement>(await Preview(target));
        Assert.Equal("UNKNOWN", hidden.GetProperty("targetState").GetString());
        Assert.Equal(concealed.GetProperty("issues").GetRawText(), hidden.GetProperty("issues").GetRawText());
        Assert.Equal(concealed.GetProperty("items").GetRawText(), hidden.GetProperty("items").GetRawText());
        await RevokeTransferAction(h, "space", "model:read");
        Assert.Equal(await Preview(missing, HttpStatusCode.NotFound), await Preview(target, HttpStatusCode.NotFound));
    }
}
