using System.Net;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Plm;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task Wp0510_R1_alternatives_use_one_configured_operation_and_preserve_unselected_originals()
    {
        await using var h = await Seed();
        var f = await OutputSetup(h);
        var routeOwner = new EngineeringRoutingOwnerV1(h.Db, OutputAuthority(h));
        var route = await routeOwner.ReadAsync(f.Manufacturing.Body.RoutingRef.Id);
        var first = route.Body.Operations[0] with { AlternativeGroup = "SIMULATED-cut" };
        var option = ValidOptions()[0];
        var selected = first with { OccurrenceId = Guid.NewGuid(), SemanticOrder = 11,
            Alternative = new(first.OccurrenceId, f.Policy.Reference, option) };
        var otherOption = f.Policy.Body.Definitions.Single(d => d.Name == option.Name).AllowedValues.Single(v => !ConfigurationRuleValuesV1.Same(v, option));
        var other = selected with { OccurrenceId = Guid.NewGuid(), SemanticOrder = 12,
            Alternative = selected.Alternative! with { When = otherOption } };
        var second = route.Body.Operations[1] with { DependsOn = [selected.OccurrenceId] };
        var native = f.Manufacturing;
        var body = native.Body;
        var boms = Boms(h);
        var mbom = await boms.ReadAsync(body.MbomRef.Id);
        async Task<EngineeringOutputRelationsCommandV1> Create(RoutingOperationV1[] operations)
        {
            await routeOwner.CommandAsync(RoutingRevise(route) with { Body = route.Body with { Operations = operations } });
            route = await routeOwner.ReadAsync(route.Reference.Id);
            await boms.CommandAsync(BomRevise(mbom) with { Body = mbom.Body with { RoutingRef = route.Reference } });
            mbom = await boms.ReadAsync(mbom.Reference.Id);
            native = await ReviseOutputs(h, native, body with { RoutingRef = route.Reference, MbomRef = mbom.Reference,
                Mappings = body.Mappings.Select(map => map with { OperationOccurrenceIds = [selected.OccurrenceId, second.OccurrenceId] }).ToArray(),
                Outputs = body.Outputs.Select(output => output with { GeneratingOperationOccurrenceId =
                    output.GeneratingOperationOccurrenceId == first.OccurrenceId ? selected.OccurrenceId : second.OccurrenceId }).ToArray() });
            return f.Create with { OperationId = Guid.NewGuid(), RelationId = Guid.NewGuid(),
                Body = f.Create.Body! with { Manufacturing = native.Reference } };
        }
        foreach (var operations in new[] { new[] { first, selected, other, second }, new[] { first, selected, second } })
        {
            var command = await Create(operations);
            var confirmed = await OutputQualified(h, f with { Create = command });
            Assert.Empty(confirmed.Missing);
            Assert.Equal(new[] { selected.OccurrenceId, second.OccurrenceId }.Order(),
                confirmed.Version.Original.Wire.Operations.Select(op => Guid.Parse(op.OperationOccurrenceId)).Order());
            Assert.Equal(operations.Length, route.Body.Operations.Length);
        }
        var absent = await Create([first, other, second]);
        var owner = Outputs(h, f.Quality.Files);
        Assert.Equal(422, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.CommandAsync(absent))).Status);
        Assert.Equal("UNKNOWN", (await owner.OperationAsync(absent.OperationId)).State);
        var duplicate = selected with { OccurrenceId = Guid.NewGuid(), SemanticOrder = 13 };
        foreach (var operations in new[] { new[] { first, selected, duplicate, second },
            new[] { first, selected with { Alternative = selected.Alternative! with { When = otherOption } }, second } })
        {
            var command = await Create(operations);
            await owner.CommandAsync(command);
            var draft = await owner.ReadAsync(command.RelationId);
            Assert.Contains(draft.Missing, value => value.StartsWith("OUTPUT_RELATIONS_OPERATION_SELECTION_UNRESOLVED:"));
            await owner.CommandAsync(OutputCommand(draft, "POLICY") with { Policy = new(74, DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddDays(1), "SIMULATED 独立角色") });
            var reviewer = Outputs(DecisionActor(h, f.Quality.First), f.Quality.Files);
            Assert.Equal(422, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(async () =>
                await reviewer.CommandAsync(OutputCommand(await reviewer.ReadAsync(command.RelationId), "QUALIFY")))).Status);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0510_R1_excluded_business_occurrence_requires_its_site_mapping_and_approved_document()
    {
        await using var h = await Seed();
        var f = await OutputSetup(h);
        await EngineeringAction(h, "erp-product", "query");
        await EngineeringAction(h, "erp-product", "confirm-engineering");
        if (!await h.Db.Sys_RoleDataScopes.AnyAsync(x => x.RoleId == 72 && x.ResourceKey == "product"))
        {
            h.Db.Sys_RoleDataScopes.Add(new() { RoleId = 72, ResourceKey = "product", ScopeType = 5 });
            await h.Db.SaveChangesAsync(); h.Db.ChangeTracker.Clear();
        }
        var b = f.Manufacturing.Body;
        async Task<EngineeringMappingVersionV1> Confirm(Guid id, string code)
        {
            var candidate = await MappingCandidate(h, await Engineering(h).ReadAsync(id, null), code);
            var draft = await MakeMapping(h, candidate with { SiteRef = b.SiteRef });
            var result = await EngineeringMappings(h).CommandAsync(MappingAction(draft, "CONFIRM"));
            return await EngineeringMappings(h).ReadAsync(result.ObjectId, result.Version);
        }
        var bomOwner = Boms(h);
        var eb = await bomOwner.ReadAsync(b.EbomRef.Id);
        var root = await Confirm(b.ProductRef.Id, "R1ROOT");
        var mapping = await Confirm(eb.Body.Occurrences[0].ItemRef!.Id, "R1EXCL");
        var excluded = eb.Body.Occurrences[0] with { OccurrenceId = Guid.NewGuid(), Path = "excluded-package", SemanticOrder = 30,
            ItemRef = mapping.Candidate.BusinessRef, RequiredOptions = [ValidOptions()[0]] };
        var scope = new BomMaterialScopeV1(f.Policy.Reference, root.Reference, root.Candidate.BusinessRef!, "B1", "C1",
            "2020-01-01T00:00:00+08:00", "2099-01-01T00:00:00+08:00", ValidOptions());
        await bomOwner.CommandAsync(BomRevise(eb) with { Body = eb.Body with { MaterialScope = scope, Occurrences = [.. eb.Body.Occurrences, excluded] } });
        eb = await bomOwner.ReadAsync(eb.Reference.Id);
        var exclude = new ManufacturingMapV1(Guid.NewGuid(), "EXCLUDE", [excluded.OccurrenceId], [], [], "SIMULATED 本厂有据排除包装", "SIMULATED 原设计包装位置");
        var native = await ReviseOutputs(h, f.Manufacturing, b with { EbomRef = eb.Reference, Mappings = [.. b.Mappings, exclude] });
        var proof = new OutputMappingProofV1(exclude.MapId, f.Quality.Document.Reference, [new(excluded.OccurrenceId, mapping.Reference)]);
        var command = f.Create with { Body = f.Create.Body! with { Manufacturing = native.Reference, MappingProofs = [proof] } };
        var confirmed = await OutputQualified(h, f with { Create = command });
        Assert.Empty(confirmed.Missing);
        Assert.Contains(confirmed.Version.Original.Sources, pin => pin.Path == "ebomItemMappings/" + excluded.OccurrenceId && pin.OriginalJson == mapping.OriginalJson);
        Assert.Equal(f.Create.Body.Inputs.Length, confirmed.Version.Original.Wire.Inputs.Length);
        var owner = Outputs(h, f.Quality.Files);
        foreach (var proofs in new[] { Array.Empty<OutputMappingProofV1>(), new[] { proof with { ItemMappings = null } } })
        {
            var invalid = command with { OperationId = Guid.NewGuid(), RelationId = Guid.NewGuid(), Body = command.Body with { MappingProofs = proofs } };
            await owner.CommandAsync(invalid);
            var draft = await owner.ReadAsync(invalid.RelationId);
            Assert.Contains("EBOM:ITEM_TECHNICAL_REVISION_REQUIRED:" + excluded.OccurrenceId, draft.Missing);
            await owner.CommandAsync(OutputCommand(draft, "POLICY") with { Policy = new(74, DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddDays(1), "SIMULATED 独立角色") });
            var reviewer = Outputs(DecisionActor(h, f.Quality.First), f.Quality.Files);
            Assert.Equal(422, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(async () =>
                await reviewer.CommandAsync(OutputCommand(await reviewer.ReadAsync(invalid.RelationId), "QUALIFY")))).Status);
        }
        var documents = Documents(h, f.Quality.Files);
        await EngineeringAction(h, "plm-controlled-document", "availability");
        var document = await documents.ReadAsync(f.Quality.Document.Reference.Id);
        await documents.AvailabilityAsync(AvailabilityCommand(document, "WITHDRAW"));
        var withdrawn = await owner.ReadAsync(command.RelationId);
        Assert.Contains("EBOM:ITEM_TECHNICAL_REVISION_REQUIRED:" + excluded.OccurrenceId, withdrawn.Missing);
        Assert.Equal(confirmed.Version.OriginalJson, withdrawn.Version.OriginalJson);
        Assert.Equal("OUTPUT_RELATIONS_NOT_CURRENT_QUALIFIED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            OutputAuthority(h).ExecuteAsync("plm-engineering-output-relations", "query", false,
                (access, token) => owner.HoldExact(access, confirmed.Version.Reference, confirmed.ControlReference, token)))).Message);
    }
}
