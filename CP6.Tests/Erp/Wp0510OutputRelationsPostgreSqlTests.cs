using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Plm;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static EngineeringRevisionOwnerV1 OutputRevisions(Harness h, OutputFixture f) =>
        new(h.Db, OutputAuthority(h), Documents(h, f.Quality.Files), Specifications(h, f.Quality.Files));

    private static async Task<EngineeringManufacturingSnapshotV1> ReviseOutputs(Harness h,
        EngineeringManufacturingSnapshotV1 version, EngineeringManufacturingBodyV1 body)
    {
        var owner = Manufacturing(h);
        await owner.CommandAsync(ManufacturingRevise(version) with { Body = body });
        return await owner.ReadAsync(version.Reference.Id);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0510_output_change_invalidates_check_and_identifies_each_occurrence_in_diff()
    {
        await using var h = await Seed();
        var f = await OutputSetup(h);
        var owner = Outputs(h, f.Quality.Files);
        var before = await OutputQualified(h, f);
        var revisions = OutputRevisions(h, f);
        var parent = await revisions.ReadAsync(f.Manufacturing.Body.RevisionOrigin.Id, null);
        var b = f.Manufacturing.Body;
        var parts = new[] { ("EBOM", b.EbomRef), ("MBOM", b.MbomRef), ("ROUTING", b.RoutingRef) };
        await revisions.CommandAsync(PatchRevision(parent, parts.Select((p, i) => new EngineeringDraftPatchV1
        {
            Op = "UPSERT_COMPONENT", Component = new(Guid.NewGuid(), p.Item1, p.Item1, i + 10, "APPLIES", "", "", p.Item2)
        }).ToArray()));
        parent = await revisions.ReadAsync(parent.Reference.Id, null);
        var checks = new EngineeringSourceCheckService(h.Db, OutputAuthority(h), Documents(h, f.Quality.Files), Specifications(h, f.Quality.Files), owner);
        var saved = await checks.CheckAsync(new(Guid.NewGuid(), parent.Reference, parent.CandidateRef, parent.Etag, f.Policy.Reference,
            "SIMULATED 固定两个同产品输出", before.Version.Reference));
        var checkedBefore = await checks.ReadAsync(saved.CheckRunId);
        Assert.Equal("CURRENT", checkedBefore.Freshness);
        var second = b.Outputs[1] with { Quantity = "1.00000000000000002" };
        var native = await ReviseOutputs(h, f.Manufacturing, b with { RevisionOrigin = parent.Reference, Outputs = [second, b.Outputs[0]] });
        await owner.CommandAsync(OutputCommand(before, "REVISE") with { Body = f.Create.Body! with { Manufacturing = native.Reference } });
        var current = await owner.ReadAsync(before.Version.Reference.Id);
        var compatible = await owner.DiffAsync(current.Version.Reference.Id, "1", "2");
        Assert.Contains(compatible, x => x.Path == "definition");
        Assert.Contains(compatible, x => x.Path == "relations");
        var diff = await owner.DiffAsync(current.Version.Reference.Id, "1", "2", occurrencesOnly: true);
        Assert.DoesNotContain(diff, x => x.Path is "definition" or "relations" or "sourceProofs");
        var change = Assert.Single(diff, x => x.Path.StartsWith("manufacturing/outputs/"));
        Assert.Equal("manufacturing/outputs/" + second.OutputOccurrenceId, change.Path);
        Assert.Equal(b.Outputs[1].Quantity, change.Before!.Value.GetProperty("quantity").GetString());
        Assert.Equal(second.Quantity, change.After!.Value.GetProperty("quantity").GetString());
        Assert.All(diff, x => Assert.Contains("quality-specification:query", x.ReadActions));
        Assert.Equal(2, current.Version.Original.Wire.Outputs.Length);
        Assert.NotEqual(before.Version.Original.Wire.BodyDigest, current.Version.Original.Wire.BodyDigest);
        var history = await owner.ReadAsync(before.Version.Reference.Id, "1", digest: before.Version.Reference.Digest, bodyDigest: before.Version.Original.Wire.BodyDigest);
        Assert.Equal(before.Version.OriginalJson, history.Version.OriginalJson);
        Assert.Equal(412, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            owner.ReadAsync(history.Version.Reference.Id, "1", digest: current.Version.Reference.Digest))).Status);
        Assert.Equal(412, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            owner.ReadAsync(history.Version.Reference.Id, "1", bodyDigest: current.Version.Original.Wire.BodyDigest))).Status);
        var checkedAfter = await checks.ReadAsync(saved.CheckRunId);
        Assert.Equal("STALE", checkedAfter.Freshness);
        Assert.Equal(checkedBefore.OriginalJson, checkedAfter.OriginalJson);
        Assert.Equal(EngineeringSourceCheckValuesV1.Manifest(parent), checkedAfter.Original.Manifest);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0510_mixed_parent_configuration_and_unqualified_position_cannot_be_signed()
    {
        await using var h = await Seed();
        var f = await OutputSetup(h);
        var b = f.Manufacturing.Body;
        var boms = Boms(h);
        var mb = await boms.ReadAsync(b.MbomRef.Id);
        var row = mb.Body.Occurrences[0] with { RequiredOptions = [ValidOptions()[0]] };
        await boms.CommandAsync(BomRevise(mb) with { Body = mb.Body with { Occurrences = [row, mb.Body.Occurrences[1]] } });
        mb = await boms.ReadAsync(mb.Reference.Id);
        var revisions = OutputRevisions(h, f);
        var parent = await revisions.ReadAsync(b.RevisionOrigin.Id, null);
        await revisions.CommandAsync(PatchRevision(parent, new EngineeringDraftPatchV1 { Op = "SET_CONFIGURATION",
            Configuration = parent.Draft.Configuration!.Input with { Reason = "SIMULATED 第二份配置原件" } }));
        parent = await revisions.ReadAsync(parent.Reference.Id, null);
        var config = parent.Draft.Configuration!.Reference;
        var native = await ReviseOutputs(h, f.Manufacturing, b with { RevisionOrigin = parent.Reference, ConfigurationRef = config,
            MbomRef = mb.Reference, Outputs = b.Outputs.Select(o => o with { ConfigurationRef = config }).ToArray() });
        var owner = Outputs(h, f.Quality.Files);
        await owner.CommandAsync(f.Create with { Body = f.Create.Body! with { Manufacturing = native.Reference } });
        var draft = await owner.ReadAsync(f.Create.RelationId);
        Assert.Contains(draft.Missing, reason => reason.StartsWith("OUTPUT_RELATIONS_MEMBER_CONFIGURATION_MISMATCH:"));
        Assert.Contains("MBOM:APPLICABILITY_REVIEW_REQUIRED:" + row.OccurrenceId, draft.Missing);
        await owner.CommandAsync(OutputCommand(draft, "POLICY") with { Policy = new(74, DateTimeOffset.UtcNow.AddHours(-1),
            DateTimeOffset.UtcNow.AddDays(1), "SIMULATED 独立专业角色") });
        var reviewer = Outputs(DecisionActor(h, f.Quality.First), f.Quality.Files);
        var qualify = OutputCommand(await reviewer.ReadAsync(f.Create.RelationId), "QUALIFY");
        Assert.Equal(422, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => reviewer.CommandAsync(qualify))).Status);
        Assert.Equal("UNKNOWN", (await reviewer.OperationAsync(qualify.OperationId)).State);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0510_business_occurrences_adopt_exact_site_mapping_and_owner_option_qualification()
    {
        await using var h = await Seed();
        var f = await OutputSetup(h);
        await EngineeringAction(h, "erp-product", "query");
        if (!await h.Db.Sys_RoleDataScopes.AnyAsync(x => x.RoleId == 72 && x.ResourceKey == "product"))
        {
            h.Db.Sys_RoleDataScopes.Add(new() { RoleId = 72, ResourceKey = "product", ScopeType = 5 });
            await h.Db.SaveChangesAsync(); h.Db.ChangeTracker.Clear();
        }
        await EngineeringAction(h, "erp-product", "confirm-engineering");
        var b = f.Manufacturing.Body;
        var boms = Boms(h);
        var mb = await boms.ReadAsync(b.MbomRef.Id);
        async Task<EngineeringMappingVersionV1> Confirm(Guid engineering, string code)
        {
            var candidate = await MappingCandidate(h, await Engineering(h).ReadAsync(engineering, null), code);
            var draft = await MakeMapping(h, candidate with { SiteRef = b.SiteRef });
            var result = await EngineeringMappings(h).CommandAsync(MappingAction(draft, "CONFIRM"));
            return await EngineeringMappings(h).ReadAsync(result.ObjectId, result.Version);
        }
        var root = await Confirm(b.ProductRef.Id, "ROOT");
        var material = await Confirm(mb.Body.Occurrences[0].ItemRef!.Id, "INPUT");
        var scope = new BomMaterialScopeV1(f.Policy.Reference, root.Reference, root.Candidate.BusinessRef!, "B1", "C1",
            "2020-01-01T00:00:00+08:00", "2099-01-01T00:00:00+08:00", ValidOptions());
        var rows = mb.Body.Occurrences.Select((row, i) => row with { ItemRef = material.Candidate.BusinessRef,
            RequiredOptions = [ValidOptions()[i]] }).ToArray();
        await boms.CommandAsync(BomRevise(mb) with { Body = mb.Body with { Occurrences = rows, MaterialScope = scope } });
        mb = await boms.ReadAsync(mb.Reference.Id);
        Assert.True(mb.MaterialConfigurationQualified);
        var native = await ReviseOutputs(h, f.Manufacturing, b with { MbomRef = mb.Reference });
        var body = f.Create.Body! with { Manufacturing = native.Reference };
        var owner = Outputs(h, f.Quality.Files);
        Assert.Equal("OUTPUT_RELATIONS_NATIVE_ITEM_REVISION_REQUIRED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => owner.CommandAsync(f.Create with { Body = body }))).Message);
        Assert.Equal("ENGINEERING_BUSINESS_SOURCE_CHANGED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => owner.CommandAsync(f.Create with { Body = body with { Inputs = body.Inputs.Select(i => i with { ItemMapping = root.Reference }).ToArray() } }))).Message);
        body = body with { Inputs = body.Inputs.Select(i => i with { ItemMapping = material.Reference }).ToArray() };
        var qualified = await OutputQualified(h, f with { Create = f.Create with { Body = body } });
        Assert.Empty(qualified.Missing);
        Assert.Contains("erp-product:query", qualified.ReadActions!);
        Assert.Equal(2, qualified.Version.Original.Sources.Count(p => p.Path.StartsWith("inputMappings/") && p.OriginalJson == material.OriginalJson));
        Assert.Equal(2, qualified.Version.Original.Wire.Inputs.Select(i => i.InputOccurrenceId).Distinct().Count());
        Assert.Single(qualified.Version.Original.Wire.Inputs.Select(i => i.ItemRevisionRef).Distinct());
        var otherSite = await PhysicalSite(h, "SECOND");
        var site = (await EngineeringMappings(h).SiteChoicesAsync("SECOND")).Single(s => s.Reference.Id == otherSite);
        var otherDraft = await MakeMapping(h, material.Candidate with { SiteRef = site.Reference });
        var otherReceipt = await EngineeringMappings(h).CommandAsync(MappingAction(otherDraft, "CONFIRM"));
        var elsewhere = await EngineeringMappings(h).ReadAsync(otherReceipt.ObjectId, otherReceipt.Version);
        var mixed = f.Create with { OperationId = Guid.NewGuid(), RelationId = Guid.NewGuid(), Body = body with
            { Inputs = body.Inputs.Select(i => i with { ItemMapping = elsewhere.Reference }).ToArray() } };
        await owner.CommandAsync(mixed);
        Assert.Contains((await owner.ReadAsync(mixed.RelationId)).Missing, reason => reason.EndsWith("OUTPUT_RELATIONS_ITEM_MAPPING_NOT_QUALIFIED"));
        var eb = await boms.ReadAsync(b.EbomRef.Id);
        await boms.CommandAsync(BomRevise(eb) with { Body = eb.Body with { MaterialScope = scope, Occurrences =
            eb.Body.Occurrences.Select(row => row with { ItemRef = material.Candidate.BusinessRef, RequiredOptions = [ValidOptions()[0]] }).ToArray() } });
        eb = await boms.ReadAsync(eb.Reference.Id);
        native = await ReviseOutputs(h, native, native.Body with { EbomRef = eb.Reference });
        var both = await OutputQualified(h, f with { Create = f.Create with { OperationId = Guid.NewGuid(), RelationId = Guid.NewGuid(),
            Body = body with { Manufacturing = native.Reference } } });
        Assert.Empty(both.Missing);
        Assert.Contains(both.Version.Original.Sources, pin => pin.Path == "ebomItemMappings/" + eb.Body.Occurrences[0].OccurrenceId && pin.OriginalJson == material.OriginalJson);
        var wrong = rows[1] with { RequiredOptions = [ValidOptions()[0] with { Text = "白" }] };
        await boms.CommandAsync(BomRevise(mb) with { Body = mb.Body with { Occurrences = [rows[0], wrong] } });
        mb = await boms.ReadAsync(mb.Reference.Id);
        Assert.False(mb.MaterialConfigurationQualified);
        native = await ReviseOutputs(h, native, native.Body with { MbomRef = mb.Reference });
        await owner.CommandAsync(OutputCommand(qualified, "REVISE") with { Body = body with { Manufacturing = native.Reference } });
        var unavailable = await owner.ReadAsync(f.Create.RelationId);
        Assert.Contains("OUTPUT_RELATIONS_BOM_CONFIGURATION_NOT_QUALIFIED:MBOM", unavailable.Missing);
        Assert.Contains("MBOM:APPLICABILITY_REVIEW_REQUIRED:" + wrong.OccurrenceId, unavailable.Missing);
        Assert.Equal(qualified.Version.OriginalJson, (await owner.ReadAsync(f.Create.RelationId, "1")).Version.OriginalJson);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0510_unmapped_edges_and_orphan_primary_fail_before_any_relation_receipt()
    {
        await using var h = await Seed();
        var f = await OutputSetup(h);
        var native = f.Manufacturing;
        var b = native.Body;
        var first = b.Outputs[0];
        var other = b.Outputs[1];
        var owner = Outputs(h, f.Quality.Files);
        foreach (var invalid in new[] {
            b with { Outputs = [first with { GeneratingOperationOccurrenceId = Guid.NewGuid() }, other] },
            b with { Outputs = [first with { InputOccurrenceIds = [Guid.NewGuid()] }, other] },
            b with { Outputs = [first with { ProductRef = null }, other] },
            b with { Outputs = [first with { ConfigurationRef = b.ConfigurationRef! with { Id = Guid.NewGuid() } }, other] },
            b with { Outputs = [first with { Role = "INTERMEDIATE" }, other] },
            b with { Outputs = [first with { Role = "CO_PRODUCT" }, other with { Role = "CO_PRODUCT" }] },
            b with { Mappings = [] }
        })
        {
            native = await ReviseOutputs(h, native, invalid);
            if (invalid.Mappings.Length == 0)
                Assert.All(b.Mappings.SelectMany(m => m.EbomOccurrenceIds), id => Assert.Contains("UNMAPPED_EBOM_OCCURRENCE:" + id, native.Missing!));
            var create = f.Create with { OperationId = Guid.NewGuid(), Body = f.Create.Body! with { Manufacturing = native.Reference } };
            Assert.Equal("OUTPUT_RELATIONS_GRAPH_INCOMPLETE", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.CommandAsync(create))).Message);
            Assert.Equal("UNKNOWN", (await owner.OperationAsync(create.OperationId)).State);
        }
        Assert.Empty(await owner.ListAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0510_missing_factory_mapping_exclusions_and_units_require_their_exact_owners()
    {
        await using var h = await Seed();
        var f = await OutputSetup(h);
        var b = f.Manufacturing.Body;
        var map = Assert.Single(b.Mappings);
        var boms = Boms(h);
        var eb = await boms.ReadAsync(b.EbomRef.Id);
        var ebRow = Assert.Single(eb.Body.Occurrences);
        var addition = ebRow with { OccurrenceId = Guid.NewGuid(), Path = "packaging", SemanticOrder = 30 };
        await boms.CommandAsync(BomRevise(eb) with { Body = eb.Body with { Occurrences = [ebRow, addition] } });
        eb = await boms.ReadAsync(eb.Reference.Id);
        var excluded = new ManufacturingMapV1(Guid.NewGuid(), "EXCLUDE", [addition.OccurrenceId], [], [],
            "SIMULATED 原设计包装由制造包装取代", "SIMULATED 保留独立包装原件");
        var supplement = map with { MapId = Guid.NewGuid(), Kind = "SUPPLEMENT", EbomOccurrenceIds = [], MbomOccurrenceIds = [map.MbomOccurrenceIds[1]],
            Reason = "SIMULATED 本厂增加包装材料" };
        var native = await ReviseOutputs(h, f.Manufacturing, b with { EbomRef = eb.Reference,
            Mappings = [map with { MbomOccurrenceIds = [map.MbomOccurrenceIds[0]] }, excluded, supplement] });
        var owner = Outputs(h, f.Quality.Files);
        var body = f.Create.Body! with { Manufacturing = native.Reference };
        await owner.CommandAsync(f.Create with { Body = body });
        var draft = await owner.ReadAsync(f.Create.RelationId);
        foreach (var required in new[] { excluded, supplement })
            Assert.Contains("OUTPUT_RELATIONS_MAPPING_EVIDENCE_REQUIRED:" + required.MapId, draft.Missing);
        body = body with { MappingProofs = new[] { excluded, supplement }.Select(item => new OutputMappingProofV1(item.MapId, f.Quality.Document.Reference)).ToArray() };
        var approved = await OutputQualified(h, f with { Create = f.Create with { RelationId = Guid.NewGuid(), OperationId = Guid.NewGuid(), Body = body } });
        Assert.Empty(approved.Missing);
        Assert.Equal(2, approved.Version.Original.Sources.Count(p => p.Path.StartsWith("mappingEvidence/") && p.Reference == f.Quality.Document.Reference));

        var package = await MakeUnit(Units(h), BaseUnit("PACK10", "COUNT", 30) with { Mode = "RATIO", BaseRef = ebRow.UnitRef, Numerator = "10" });
        var mb = await boms.ReadAsync(b.MbomRef.Id);
        var rows = mb.Body.Occurrences.Select(row => row with { UnitRef = package.Reference }).ToArray();
        await boms.CommandAsync(BomRevise(mb) with { Body = mb.Body with { Occurrences = rows } });
        mb = await boms.ReadAsync(mb.Reference.Id);
        native = await ReviseOutputs(h, native, native.Body with { MbomRef = mb.Reference });
        body = body with { Manufacturing = native.Reference };
        var converted = await OutputQualified(h, f with { Create = f.Create with { RelationId = Guid.NewGuid(), OperationId = Guid.NewGuid(), Body = body } });
        Assert.Empty(converted.Missing);
        var pin = Assert.Single(converted.Version.Original.Sources, p => p.Path == "mappingUnits/" + map.MapId);
        using var originals = JsonDocument.Parse(pin.OriginalJson);
        Assert.Equal(package.OriginalJson, originals.RootElement.GetProperty("to").GetString());
        var mass = await MakeUnit(Units(h), BaseUnit("KG", "MASS", 18));
        await boms.CommandAsync(BomRevise(mb) with { Body = mb.Body with { Occurrences = rows.Select(row => row with { UnitRef = mass.Reference }).ToArray() } });
        mb = await boms.ReadAsync(mb.Reference.Id);
        const string proposal = "SIMULATED 拟换算系数 1.15，材料密度未核准";
        native = await ReviseOutputs(h, native, native.Body with { MbomRef = mb.Reference, Mappings = native.Body.Mappings.Select(item =>
            item.MapId == map.MapId ? item with { QuantityBasis = proposal } : item).ToArray() });
        await owner.CommandAsync(OutputCommand(converted, "REVISE") with { Body = body with { Manufacturing = native.Reference } });
        var unresolved = await owner.ReadAsync(converted.Version.Reference.Id);
        Assert.Contains("OUTPUT_RELATIONS_CONVERSION_OWNER_REQUIRED:" + map.MapId, unresolved.Missing);
        using var original = JsonDocument.Parse(unresolved.Version.Original.ManufacturingOriginal);
        Assert.Contains(original.RootElement.GetProperty("body").GetProperty("mappings").EnumerateArray(),
            value => value.GetProperty("quantityBasis").GetString() == proposal);
        var reviewer = Outputs(DecisionActor(h, f.Quality.First), f.Quality.Files);
        Assert.Equal(422, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            reviewer.CommandAsync(OutputCommand(unresolved, "QUALIFY")))).Status);
        Assert.Empty(await h.Db.WorkOrderMaterials.ToListAsync()); Assert.Empty(await h.Db.StockTransactions.ToListAsync());
        Assert.Equal(converted.Version.OriginalJson, (await owner.ReadAsync(converted.Version.Reference.Id, "1")).Version.OriginalJson);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0510_two_sites_have_independent_qualified_views_for_one_exact_engineering_bom()
    {
        await using var h = await Seed();
        var f = await OutputSetup(h);
        var b = f.Manufacturing.Body;
        var parent = await OutputRevisions(h, f).ReadAsync(b.RevisionOrigin.Id, null);
        var boms = Boms(h);
        var eb = await boms.ReadAsync(b.EbomRef.Id);
        await boms.CommandAsync(BomRevise(eb) with { Body = eb.Body with { SiteRef = null } });
        var common = await boms.ReadAsync(eb.Reference.Id);
        var first = await ReviseOutputs(h, f.Manufacturing, b with { EbomRef = common.Reference });
        var firstRelation = await OutputQualified(h, f with { Create = f.Create with { Body = f.Create.Body! with { Manufacturing = first.Reference } } });
        var siteId = await PhysicalSite(h, "F2");
        var site = (await EngineeringMappings(h).SiteChoicesAsync("F2")).Single(x => x.Reference.Id == siteId).Reference;
        var sourceRoute = await Routings(h).ReadAsync(b.RoutingRef.Id);
        var routeCreate = RoutingCreate(parent);
        var stepIds = sourceRoute.Body.Operations.ToDictionary(step => step.OccurrenceId, _ => Guid.NewGuid());
        var operations = sourceRoute.Body.Operations.Select(step => step with { OccurrenceId = stepIds[step.OccurrenceId],
            DependsOn = step.DependsOn.Select(id => stepIds[id]).ToArray() }).ToArray();
        await Routings(h).CommandAsync(routeCreate with { Body = sourceRoute.Body with { SiteRef = site, Operations = operations } });
        var route = await Routings(h).ReadAsync(routeCreate.RoutingId);
        var mb = await boms.ReadAsync(b.MbomRef.Id);
        var mbCreate = BomCreate(parent);
        await boms.CommandAsync(mbCreate with { Body = mb.Body with { SiteRef = site, RoutingRef = route.Reference } });
        var plant = await boms.ReadAsync(mbCreate.BomId);
        var outputs = b.Outputs.Select(row => row with { OutputOccurrenceId = Guid.NewGuid(),
            GeneratingOperationOccurrenceId = stepIds[row.GeneratingOperationOccurrenceId!.Value] }).ToArray();
        var command = new EngineeringManufacturingCommandV1(Guid.NewGuid(), Guid.NewGuid(), "CREATE", null, null,
            b with { SiteRef = site, EbomRef = common.Reference, MbomRef = plant.Reference, RoutingRef = route.Reference, Outputs = outputs,
                Mappings = b.Mappings.Select(map => map with { OperationOccurrenceIds = map.OperationOccurrenceIds.Select(id => stepIds[id]).ToArray() }).ToArray() },
            "SIMULATED 第二工厂独立制造图");
        await Manufacturing(h).CommandAsync(command);
        var second = await Manufacturing(h).ReadAsync(command.ManufacturingId);
        async Task<EngineeringSourceRefV1> SiteSpec(EngineeringProductRefV1 product)
        {
            var approved = await QualityApprove(h, f.Quality with { Create = f.Quality.Create with { OperationId = Guid.NewGuid(),
                SpecificationId = Guid.NewGuid(), Body = f.Quality.Create.Body! with { Product = product, Site = site } } });
            return approved.Version.Reference;
        }
        var input = common.Body.Occurrences.Single().ItemRef!;
        var inputSpec = await SiteSpec(new(input.Owner, input.Id, input.Version, input.Digest));
        var outputSpec = await SiteSpec(b.ProductRef);
        var body = new EngineeringOutputRelationsBodyV1("SIMULATED 第二工厂的准确关系", second.Reference,
            plant.Body.Occurrences.Select(row => new OutputInputProofV1(row.OccurrenceId, inputSpec)).ToArray(),
            outputs.Select(row => new OutputOccurrenceProofV1(row.OutputOccurrenceId, outputSpec, f.Quality.Document.Reference, null)).ToArray());
        var secondRelation = await OutputQualified(h, f with { Create = f.Create with { RelationId = Guid.NewGuid(), OperationId = Guid.NewGuid(), Body = body } });
        Assert.Empty(firstRelation.Missing); Assert.Empty(secondRelation.Missing);
        Assert.Equal(Assert.Single(firstRelation.Version.Original.Sources, s => s.Path == "ebom").OriginalJson,
            Assert.Single(secondRelation.Version.Original.Sources, s => s.Path == "ebom").OriginalJson);
        Assert.NotEqual(firstRelation.Version.Original.Wire.BodyDigest, secondRelation.Version.Original.Wire.BodyDigest);
        Assert.Empty(await h.Db.WorkOrders.ToListAsync()); Assert.Empty(await h.Db.StockTransactions.ToListAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0510_primary_and_byproduct_definitions_preserve_quality_and_execution_boundaries()
    {
        await using var h = await Seed();
        var f = await OutputSetup(h);
        var b = f.Manufacturing.Body;
        var map = b.Mappings.Single();
        var second = b.Outputs[1];
        var product = await MakeEngineering(h);
        var spec = await QualityApprove(h, f.Quality with { Create = f.Quality.Create with { OperationId = Guid.NewGuid(),
            SpecificationId = Guid.NewGuid(), Body = f.Quality.Create.Body! with { Product = product.Reference, Name = "SIMULATED 副产物技术规格" } } });
        var outputs = new[] { b.Outputs[0], second with { Role = "BY_PRODUCT", ProductRef = product.Reference } };
        var native = await ReviseOutputs(h, f.Manufacturing, b with { Outputs = outputs });
        var body = f.Create.Body! with { Manufacturing = native.Reference, Outputs = f.Create.Body!.Outputs.Select(row =>
            row.OccurrenceId == second.OutputOccurrenceId ? row with { Specification = spec.Version.Reference } : row).ToArray() };
        var view = await OutputQualified(h, f with { Create = f.Create with { Body = body } });
        Assert.Empty(view.Missing); Assert.Equal("OUTPUT_RELATIONS_ONLY", view.Purpose);
        Assert.Equal(2, view.Version.Original.Wire.Outputs.Select(row => row.SpecRef).Distinct().Count());
        native = await ReviseOutputs(h, native, native.Body with { Mappings = [map with { OperationOccurrenceIds = [b.Outputs[0].GeneratingOperationOccurrenceId!.Value] }] });
        var owner = Outputs(h, f.Quality.Files);
        await owner.CommandAsync(OutputCommand(view, "REVISE") with { Body = body with { Manufacturing = native.Reference } });
        var draft = await owner.ReadAsync(f.Create.RelationId);
        Assert.Contains(draft.Missing, reason => reason.StartsWith("OUTPUT_RELATIONS_INPUT_OPERATION_MISMATCH:" + second.OutputOccurrenceId));
        var reviewer = Outputs(DecisionActor(h, f.Quality.First), f.Quality.Files);
        Assert.Equal(422, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => reviewer.CommandAsync(OutputCommand(draft, "QUALIFY")))).Status);
        Assert.Equal(view.Version.OriginalJson, (await owner.ReadAsync(f.Create.RelationId, "1")).Version.OriginalJson);
        Assert.Equal(spec.Version.OriginalJson, (await Specifications(h, f.Quality.Files).ReadAsync(spec.Version.Reference.Id)).Version.OriginalJson);
        Assert.Empty(await h.Db.WorkOrders.ToListAsync()); Assert.Empty(await h.Db.WorkOrderMaterials.ToListAsync());
        Assert.Empty(await h.Db.StockTransactions.ToListAsync()); Assert.Empty(await h.Db.QualityInspections.ToListAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0510_serialization_interruption_after_insert_retries_original_command_once()
    {
        var hook = new CommandHook();
        await using var h = await Seed(hook);
        var f = await OutputSetup(h);
        var owner = Outputs(h, f.Quality.Files);
        var interrupted = false;
        hook.Before = async query =>
        {
            if (interrupted || !query.CommandText.Contains("WITH field_subject", StringComparison.Ordinal)) return;
            await using var probe = query.Connection!.CreateCommand();
            probe.Transaction = query.Transaction;
            probe.CommandText = "SELECT EXISTS (SELECT FROM cp6_output_relations_v1.versions WHERE relation_id=@relation)";
            var parameter = probe.CreateParameter();
            parameter.ParameterName = "relation"; parameter.Value = f.Create.RelationId; probe.Parameters.Add(parameter);
            if (!Equals(await probe.ExecuteScalarAsync(), true)) return;
            interrupted = true;
            probe.CommandText = "DO $$ BEGIN RAISE EXCEPTION 'SIMULATED' USING ERRCODE='40001'; END $$";
            await probe.ExecuteNonQueryAsync();
        };
        var receipt = await owner.CommandAsync(f.Create);
        Assert.True(interrupted);
        Assert.Equal(receipt, await owner.CommandAsync(f.Create));
        Assert.Equal(receipt, (await owner.OperationAsync(f.Create.OperationId)).Result);
        Assert.Equal("1", Assert.Single(await owner.ListAsync()).Version.Reference.Version);
        Assert.Equal(1, await h.Db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM cp6_output_relations_v1.controls WHERE relation_id={f.Create.RelationId}").SingleAsync());
    }

    [Fact]
    public void Wp0510_single_product_native_manifest_preserves_exact_golden_bytes_and_digest()
    {
        var id = Guid.Parse("a0000000-0000-4000-8000-000000000001");
        var product = new EngineeringProductRefV1(EngineeringProductValuesV1.Owner, id, "1", new string('a', 64));
        var revision = new EngineeringRevisionSnapshotV1(Guid.Empty, null!, "", Guid.Empty, null!, true, "DRAFT", null!,
            new(product, "", null, []), "", null, DateTimeOffset.UnixEpoch, "");
        var golden = "{\"components\":[],\"configuration\":null,\"product\":{\"digest\":\"" + new string('a', 64)
            + "\",\"id\":\"a0000000-0000-4000-8000-000000000001\",\"owner\":\"Main.Plm.EngineeringProduct.v1\",\"version\":\"1\"},\"schema\":\"main-engineering-technical-manifest/1\"}";
        var manifest = EngineeringSourceCheckValuesV1.Manifest(revision);
        Assert.Equal(Encoding.UTF8.GetBytes(golden), Encoding.UTF8.GetBytes(manifest.OriginalJson));
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(golden))), manifest.Digest);
    }
}
