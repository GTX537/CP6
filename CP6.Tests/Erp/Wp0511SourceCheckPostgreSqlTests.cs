using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Wms;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private async Task<(EngineeringRevisionOwnerV1, EngineeringRevisionSnapshotV1, EngineeringRoutingSnapshotV1,
        EngineeringSourceCheckService, OperationsOwnerV1, EngineeringSourceCheckCommandV1, OutputFixture)> PrepareToolOperationCheck(
            Harness h, bool toolFreeSingleOperation = false, bool singleOutput = false, bool deferQualification = false)
    {
        var f = await OutputSetup(h, async (parent, step) =>
        {
            var kind = singleOutput ? "WORK_CENTER" : "MACHINE";
            var (resources, input, unit) = await CapabilitySetup(h, kind);
            var timeUnit = await MakeUnit(Units(h), BaseUnit("SECOND", "TIME", 8));
            var time = new UomTimeBasisOwnerV1(h.Db, RoutingAuthority(h));
            await time.SaveAsync(new(Guid.NewGuid(), "absent", new(timeUnit.Reference, "SECOND", true, "合成工时")));
            var timeBasis = await time.ReadAsync(timeUnit.Reference.Id, null);
            input = input with { Body = input.Body with { TimeUnit = timeUnit.Reference, TimeBasis = timeBasis.Reference,
                OutputUnit = singleOutput ? null : unit.Reference,
                Capabilities = input.Body.Capabilities.Select(item => item with { ValidFrom = "2020-01-01T00:00:00Z", ValidTo = null }).ToArray() } };
            await resources.SaveAsync(kind, input);
            if (kind == "MACHINE")
            {
                await EngineeringAction(h, "mes-machine", "capability-approve");
                var declaration = await resources.ReadAsync(kind, input.Body.Source.Id);
                await resources.ApproveAsync(kind, new(Guid.NewGuid(), declaration.Reference, "合成能力批准"));
            }
            var catalogue = await resources.ReadAsync(kind, input.Body.Source.Id);
            if (toolFreeSingleOperation)
                return step with { Resources = [input.Body.Source], ResourceCapabilities = [catalogue.Reference] };
            if (!await h.Db.Sys_RoleDataScopes.AnyAsync(x => x.ResourceKey == "plm-tool-specification")) await GrantSpecification(h);
            await EngineeringAction(h, "plm-tool-specification", "instance-associate");
            foreach (var action in new[] { "query", "engineering-link" }) await EngineeringAction(h, "wms-plate-mold", action);
            h.Db.Sys_RoleDataScopes.Add(new() { RoleId = 72, ResourceKey = "wms-plate-mold", ScopeType = 5 });
            if (!await h.Db.WmsRoleScopes.AnyAsync(x => x.RoleId == 72 && x.WarehouseCd == "*" && x.AreaCd == "*"))
                h.Db.WmsRoleScopes.Add(new() { RoleId = 72, WarehouseCd = "*", AreaCd = "*" });
            await h.Db.SaveChangesAsync();
            var plate = await SeedPlate(h);
            var draft = await ToolDraft(h, plate);
            await Specifications(h).CommandAsync(draft with { Requirements = draft.Requirements with { ProductRef = parent.Draft.ProductRef! } });
            var spec = await Specifications(h).ReadAsync(plate);
            return step with { Tools = [spec.Specification!.Reference], Resources = [input.Body.Source], ResourceCapabilities = [catalogue.Reference] };
        }, singleOperation: toolFreeSingleOperation, singleOutput: singleOutput);
        var relationOwner = Outputs(h, f.Quality.Files);
        var relation = deferQualification ? await OutputReadyForQualification(h, f) : await OutputQualified(h, f);
        var revisionOwner = new EngineeringRevisionOwnerV1(h.Db, OutputAuthority(h), Documents(h, f.Quality.Files), Specifications(h, f.Quality.Files));
        var revision = await revisionOwner.ReadAsync(f.Manufacturing.Body.RevisionOrigin.Id, null);
        var sources = new[] { ("EBOM", f.Manufacturing.Body.EbomRef), ("MBOM", f.Manufacturing.Body.MbomRef), ("ROUTING", f.Manufacturing.Body.RoutingRef) };
        await revisionOwner.CommandAsync(PatchRevision(revision, sources.Select((x, i) => new EngineeringDraftPatchV1
            { Op = "UPSERT_COMPONENT", Component = new(Guid.NewGuid(), x.Item1, x.Item1, 10 + i, "APPLIES", "", "", x.Item2) }).ToArray()));
        revision = await revisionOwner.ReadAsync(revision.Reference.Id, null);
        var route = await Routings(h).ReadAsync(f.Manufacturing.Body.RoutingRef.Id);
        var operations = route.Body.Operations.Select(step => new EngineeringCheckOperationInputV1(route.Reference, step.OccurrenceId,
            f.Quality.Document.Reference, [])).ToArray();
        var command = new EngineeringSourceCheckCommandV1(Guid.NewGuid(), revision.Reference, revision.CandidateRef, revision.Etag,
            f.Policy.Reference, "合成完整自制技术包", relation.Version.Reference, operations);
        var authority = OutputAuthority(h, toolInstances: true);
        var checks = new EngineeringSourceCheckService(h.Db, authority, Documents(h, f.Quality.Files), Specifications(h, f.Quality.Files), relationOwner);
        return (revisionOwner, revision, route, checks, authority, command, f);
    }

    private static string ScopeJson<T>(T scope) => System.Text.Json.JsonSerializer.Serialize(scope, EngineeringProductStoreV1.Json);

    private static async Task RecordOperationScope(EngineeringCheckViewV1 run, ToolAssociationViewV1 association)
    {
        if (Environment.GetEnvironmentVariable("CP6_PERMISSION_PG_ROOT") is { } root)
            await File.WriteAllTextAsync(Path.Combine(root, $"operation-scope-{run.Reference.Id:D}.json"),
                ScopeJson(new { run.Reference, run.OriginalJson, association }));
    }

    private static EngineeringSourceCheckCommandV1 SelectOperationTool(EngineeringSourceCheckCommandV1 command, EngineeringCheckToolBindingV1 tool)
        => command with { OperationId = Guid.NewGuid(), Operations = command.Operations!.Select(op => op with { Associations = [tool] }).ToArray() };

    private static async Task<EngineeringCheckToolBindingV1> ConfirmOperationScope(Harness h, ToolInstanceViewV1 physical,
        EngineeringSourceRefV1 technical, string process, string configuration)
    {
        var association = Associations(h);
        var proposal = new ToolAssociationProposalCommandV1(Guid.NewGuid(), Guid.NewGuid(), technical, physical.Reference,
            new("合成产品", process, configuration, "工程关联", DateTimeOffset.UtcNow.AddHours(-1), null), "双方面向准确范围核对");
        await association.ProposeAsync(physical.Reference.Id, physical.Etag, proposal);
        await AssociationDecide(association, true, await association.ReadAsync(proposal.ProposalId));
        var both = await AssociationDecide(association, false, await association.ReadAsync(proposal.ProposalId));
        Assert.Equal("CONFIRMED", (await association.ReadAsync(proposal.ProposalId)).State);
        return new(technical, new(ToolAssociationStoreV1.Owner, proposal.ProposalId, both.Version, both.Digest));
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0511_internal_candidate_holds_operation_catalogue_document_and_current_tool_roles()
    {
        var hook = new ToolAssociationSqlHook();
        await using var h = await Seed(hook);
        var (revisionOwner, revision, route, checks, authority, originalCommand, _) = await PrepareToolOperationCheck(h);
        var occurrences = route.Body.Operations.Select(step => step.OccurrenceId).ToArray();
        Assert.Equal(2, occurrences.Distinct().Count());
        var physical = await ToolInstances(h).ReadAsync(await SeedToolInstance(h));
        var tool = Assert.Single(route.Body.Operations[0].Tools);
        var configuration = revision.Draft.Configuration!.Reference;
        var exactConfiguration = ScopeJson(configuration);
        var allSteps = ScopeJson(new { routing = route.Reference, occurrenceIds = occurrences });
        var link = await ConfirmOperationScope(h, physical, tool, allSteps, exactConfiguration);
        var command = SelectOperationTool(originalCommand, link);
        var operations = command.Operations!;
        var association = Associations(h);
        var result = await checks.CheckAsync(command);
        var pass = await checks.ReadAsync(result.CheckRunId);
        Assert.True(pass.Original.State == "PASS", string.Join("\n", pass.Original.Items.Where(x => x.State is "BLOCK" or "UNKNOWN")));
        Assert.Equal("CURRENT", pass.Freshness);
        Assert.Equal("NOT_REQUESTED", pass.Freeze);
        await RecordOperationScope(pass, await association.ReadAsync(link.Association.Id));
        foreach (var id in occurrences)
            Assert.Contains(pass.Original.Items, item => item.Code == "EXACT_OPERATION_INPUT" && item.Path.EndsWith("/operations/" + id));
        Assert.All(pass.Original.Sources, pin =>
        {
            Assert.NotNull(pin.WatermarkJson);
            Assert.Equal(pin.Watermark, EngineeringProductStoreV1.Digest(System.Text.Encoding.UTF8.GetBytes(pin.WatermarkJson)));
        });
        foreach (var native in new[] { ToolAssociationStoreV1.EngineeringOwner, ToolAssociationStoreV1.PhysicalOwner,
            ToolSpecificationStoreV1.Owner, "Main.Wms.ToolInstance.v1", ResourceCapabilityValuesV1.Owner, "Main.Quality.Specification.v1" })
            Assert.Contains(pass.Original.Sources, source => source.Provider == native && source.Watermark.Length == 64);
        await authority.ExecuteAsync(OperationsOwnerV1.EngineeringRevision, "query", false, (a, t) => checks.HoldExact(a, pass.Reference, t));

        var specOnly = await checks.CheckAsync(command with { OperationId = Guid.NewGuid(),
            Operations = operations.Select(op => op with { Associations = [] }).ToArray() });
        var technical = await checks.ReadAsync(specOnly.CheckRunId);
        Assert.Equal("PASS", technical.Original.State);
        Assert.DoesNotContain(technical.Original.Sources, source => source.Provider == ToolAssociationStoreV1.PhysicalOwner);

        var retry = true;
        hook.Before = async sql =>
        {
            if (!sql.CommandText.Contains("FROM cp6_tool_association_v1.native_evidence")) return;
            if (retry) { retry = false; await RaiseToolSerialization(sql); }
            throw new OrderPriceCorrectionException("SIMULATED_ROLE_UNAVAILABLE", 503);
        };
        var interrupted = await checks.CheckAsync(command with { OperationId = Guid.NewGuid() });
        var archived = await checks.ReadAsync(result.CheckRunId);
        Assert.Equal("STALE", archived.Freshness);
        Assert.Equal(pass.OriginalJson, archived.OriginalJson);
        hook.Before = null;
        Assert.False(retry);
        var incomplete = await checks.ReadAsync(interrupted.CheckRunId);
        Assert.Equal("UNKNOWN", incomplete.Original.State);
        foreach (var operation in operations)
            Assert.Contains(incomplete.Original.Items, item => item.State == "UNKNOWN" && item.Source == link.Association
                && item.Path.EndsWith("/operations/" + operation.OccurrenceId + "/tools/" + link.Tool.Id + "/association")
                && item.Code == "SIMULATED_ROLE_UNAVAILABLE");
        Assert.DoesNotContain(incomplete.Original.Sources, pin => pin.Provider == ToolAssociationStoreV1.EngineeringOwner);
        Assert.Equal(pass.OriginalJson, (await checks.ReadAsync(result.CheckRunId)).OriginalJson);

        await AssociationDecide(association, false, await association.ReadAsync(link.Association.Id), "WITHDRAW");
        var stale = await checks.ReadAsync(result.CheckRunId);
        Assert.Equal("STALE", stale.Freshness);
        Assert.Equal(pass.OriginalJson, stale.OriginalJson);
        var blocked = await checks.CheckAsync(command with { OperationId = Guid.NewGuid() });
        Assert.Contains((await checks.ReadAsync(blocked.CheckRunId)).Original.Items,
            item => item.State == "BLOCK" && item.Code == "TOOL_ASSOCIATION_SOURCE_CHANGED");
        Assert.Equal("ENGINEERING_CHECK_NOT_CURRENT_PASS", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            authority.ExecuteAsync(OperationsOwnerV1.EngineeringRevision, "query", false, (a, t) => checks.HoldExact(a, pass.Reference, t)))).Message);

        var routeMember = revision.Draft.Components.Single(x => x.Kind == "ROUTING");
        await revisionOwner.CommandAsync(PatchRevision(revision, new EngineeringDraftPatchV1
            { Op = "REMOVE_COMPONENT", OccurrenceId = routeMember.OccurrenceId }));
        var missingRoute = await revisionOwner.ReadAsync(revision.Reference.Id, null);
        var missingRun = await checks.CheckAsync(command with { OperationId = Guid.NewGuid(), Operations = null,
            Revision = missingRoute.Reference, Candidate = missingRoute.CandidateRef, ExpectedEtag = missingRoute.Etag });
        var missing = await checks.ReadAsync(missingRun.CheckRunId);
        Assert.Equal("BLOCK", missing.Original.State);
        Assert.Contains(missing.Original.Items, item => item.Path == "composition/ROUTING" && item.State == "BLOCK"
            && item.Code == "REQUIRED_OCCURRENCES_MISSING");
        Assert.Equal("ENGINEERING_CHECK_NOT_CURRENT_PASS", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            authority.ExecuteAsync(OperationsOwnerV1.EngineeringRevision, "query", false, (a, t) => checks.HoldExact(a, missing.Reference, t)))).Message);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0511_each_operation_requires_its_current_confirmed_scope_and_own_parameter_evidence()
    {
        await using var h = await Seed();
        var (revisionOwner, revision, route, checks, _, originalCommand, _) = await PrepareToolOperationCheck(h);
        var occurrences = route.Body.Operations.Select(step => step.OccurrenceId).ToArray();
        Assert.Equal(2, occurrences.Distinct().Count());
        var physical = await ToolInstances(h).ReadAsync(await SeedToolInstance(h));
        var tool = Assert.Single(route.Body.Operations[0].Tools);
        var configuration = revision.Draft.Configuration!.Reference;
        var exactConfiguration = ScopeJson(configuration);
        var allSteps = ScopeJson(new { routing = route.Reference, occurrenceIds = occurrences });
        var link = await ConfirmOperationScope(h, physical, tool, allSteps, exactConfiguration);
        var command = SelectOperationTool(originalCommand, link);
        var association = Associations(h);
        var oldRound = await association.ReadAsync(link.Association.Id);
        var refresh = await AssociationDecide(association, true, oldRound, "REFRESH");
        Assert.NotEqual(oldRound.RoundId, refresh.RoundId);
        var previousRound = await checks.CheckAsync(command with { OperationId = Guid.NewGuid() });
        var previous = await checks.ReadAsync(previousRound.CheckRunId);
        await RecordOperationScope(previous, oldRound);
        Assert.NotEqual("PASS", previous.Original.State);
        Assert.DoesNotContain(previous.Original.Items, item => item.Code == "EXACT_OPERATION_INPUT");
        foreach (var id in occurrences)
            Assert.Contains(previous.Original.Items, item => item.Code == "TOOL_ASSOCIATION_SOURCE_CHANGED"
                && item.Path.EndsWith("/operations/" + id + "/tools/" + link.Tool.Id + "/association"));

        async Task CheckScope(string process, string config, string code, params Guid[] covered)
        {
            var selected = await ConfirmOperationScope(h, physical, tool, process, config);
            var run = await checks.CheckAsync(SelectOperationTool(originalCommand, selected));
            var view = await checks.ReadAsync(run.CheckRunId);
            await RecordOperationScope(view, await association.ReadAsync(selected.Association.Id));
            Assert.NotEqual("PASS", view.Original.State);
            foreach (var id in occurrences)
            {
                var suffix = "/operations/" + id;
                var exact = view.Original.Items.Any(item => item.Code == "EXACT_OPERATION_INPUT" && item.Path.EndsWith(suffix));
                Assert.Equal(covered.Contains(id), exact);
                if (!covered.Contains(id))
                    Assert.Contains(view.Original.Items, item => item.Source == selected.Association && item.Code == code
                        && item.State is ("BLOCK" or "UNKNOWN") && item.Path.EndsWith(suffix + "/tools/" + selected.Tool.Id + "/association"));
            }
            await AssociationDecide(association, false, await association.ReadAsync(selected.Association.Id), "WITHDRAW");
        }
        await CheckScope(ScopeJson(new { routing = route.Reference, occurrenceIds = occurrences.Take(1) }), exactConfiguration,
            "TOOL_ASSOCIATION_OPERATION_SCOPE_MISMATCH", occurrences[0]);
        await CheckScope(ScopeJson(new { routing = route.Reference, occurrenceIds = new[] { Guid.NewGuid() } }), exactConfiguration,
            "TOOL_ASSOCIATION_OPERATION_SCOPE_MISMATCH");
        await CheckScope(ScopeJson(new { routing = route.Reference with { Version = "999" }, occurrenceIds = occurrences }), exactConfiguration,
            "TOOL_ASSOCIATION_OPERATION_SCOPE_MISMATCH");
        await CheckScope(allSteps, ScopeJson(configuration with { Digest = new string('f', 64) }), "TOOL_ASSOCIATION_CONFIGURATION_SCOPE_MISMATCH");
        await CheckScope("仅适用于工序 " + occurrences[0], "合成配置", "TOOL_ASSOCIATION_OPERATION_SCOPE_REQUIRED");

        // 只给第二道工序加一个缺少质量依据的参数。第一道仍可成立，第二道不能取得完整工序判定。
        var second = route.Body.Operations[1] with { Parameters = [new("厚度", "1", null, null, null, "实测")] };
        var revise = RoutingRevise(route) with { Body = route.Body with { RevisionOrigin = revision.Reference, Operations = [route.Body.Operations[0], second] } };
        await Routings(h).CommandAsync(revise);
        var revised = await Routings(h).ReadAsync(route.Reference.Id);
        var member = revision.Draft.Components.Single(x => x.Kind == "ROUTING");
        await revisionOwner.CommandAsync(PatchRevision(revision, new EngineeringDraftPatchV1
            { Op = "UPSERT_COMPONENT", Component = member with { SourceRef = revised.Reference } }));
        var next = await revisionOwner.ReadAsync(revision.Reference.Id, null);
        var revisedRun = await checks.CheckAsync(originalCommand with { OperationId = Guid.NewGuid(), Revision = next.Reference,
            Candidate = next.CandidateRef, ExpectedEtag = next.Etag, OutputRelations = null,
            Operations = originalCommand.Operations!.Select(op => op with { Routing = revised.Reference }).ToArray() });
        var revisedView = await checks.ReadAsync(revisedRun.CheckRunId);
        var path = "components/" + member.OccurrenceId;
        Assert.NotEqual("PASS", revisedView.Original.State);
        Assert.Contains(revisedView.Original.Items, item => item.Path == path && item.Code == "PARAMETER_EVIDENCE_REQUIRED:" + second.OccurrenceId + ":厚度");
        Assert.Contains(revisedView.Original.Items, item => item.Path == path + "/operations/" + occurrences[0] && item.Code == "EXACT_OPERATION_INPUT");
        Assert.DoesNotContain(revisedView.Original.Items, item => item.Path == path + "/operations/" + second.OccurrenceId && item.Code == "EXACT_OPERATION_INPUT");
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0511_policy_document_quality_outage_with_retry_keeps_authorized_originals_and_denies_revoked_fields()
    {
        var hook = new ToolAssociationSqlHook();
        await using var h = await Seed(hook);
        var f = await CheckSetup(h);
        var checks = Checks(h, f.Files);
        var pass = await checks.CheckAsync(f.Command);
        var original = await checks.ReadAsync(pass.CheckRunId);
        foreach (var (source, marker) in new[]
        {
            ("policy", "FROM cp6_configuration_rule_v1.versions"),
            ("DOCUMENT", "FROM cp6_controlled_document_v1.versions"),
            ("QUALITY_SPEC", "FROM cp6_quality_specification_v1.records")
        })
        {
            var conflict = true;
            hook.Before = async sql =>
            {
                if (sql.CommandText.Contains(marker))
                {
                    if (conflict) { conflict = false; await RaiseToolSerialization(sql); }
                    throw new OrderPriceCorrectionException("SIMULATED_SOURCE_UNAVAILABLE", 503);
                }
            };
            var run = await checks.CheckAsync(f.Command with { OperationId = Guid.NewGuid() });
            Assert.False(conflict);
            var unknown = await checks.ReadAsync(run.CheckRunId);
            var path = source == "policy" ? source : "components/" + original.Original.Input.Components.Single(x => x.Kind == source).OccurrenceId;
            Assert.Contains(unknown.Original.Items, x => x.Path == path && x.State == "UNKNOWN" && x.Code == "SIMULATED_SOURCE_UNAVAILABLE");
            Assert.Equal("UNKNOWN", unknown.Original.State);
            var prior = await checks.ReadAsync(pass.CheckRunId);
            Assert.Equal("STALE", prior.Freshness);
            Assert.Equal(original.OriginalJson, prior.OriginalJson);
            hook.Before = null;
        }
        h.Db.Sys_RoleFieldPerms.Add(new() { RoleId = 72, ResourceKey = "quality-specification", FieldName = "Requirements", Access = 3 });
        await h.Db.SaveChangesAsync();
        hook.Before = sql => sql.CommandText.Contains("FROM cp6_configuration_rule_v1.versions")
            ? throw new OrderPriceCorrectionException("SIMULATED_SOURCE_UNAVAILABLE", 503) : Task.CompletedTask;
        var denied = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => checks.ReadAsync(pass.CheckRunId));
        Assert.Equal(403, denied.Status);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0511_prototype_and_signed_reference_cannot_substitute_for_a_native_participant()
    {
        await using var h = await Seed();
        var f = await CheckSetup(h);
        var checks = Checks(h, f.Files);
        var good = await checks.CheckAsync(f.Command);
        var pass = await checks.ReadAsync(good.CheckRunId);
        var fake = pass.Reference with { Owner = "PLM_WP0.SQLServer" };
        var invalid = f.Command with { OperationId = Guid.NewGuid(), Operations =
            [new(fake, Guid.NewGuid(), f.Command.Policy, [])] };
        Assert.Equal(400, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => checks.CheckAsync(invalid))).Status);
        Assert.Equal("UNKNOWN", (await checks.OperationAsync(invalid.OperationId, false)).State);
        Assert.DoesNotContain(pass.Original.Sources, source => source.Provider == fake.Owner);
        var authority = CheckAuthority(h);
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => authority.ExecuteAsync(OperationsOwnerV1.EngineeringRevision,
            "query", false, (a, t) => checks.HoldExact(a, fake, t)));
        var menu = await h.Db.Sys_Menus.SingleAsync(x => x.MenuKey == "plm-engineering-revision");
        await h.Db.Sys_RoleActions.Where(x => x.MenuId == menu.MenuId && x.ActionCode == "edit").ExecuteDeleteAsync();
        var stale = await checks.ReadAsync(good.CheckRunId);
        Assert.Equal(pass.OriginalJson, stale.OriginalJson);
        Assert.Contains("AUTHORITY_CHANGED", stale.Changes);
        Assert.Equal("ENGINEERING_CHECK_NOT_CURRENT_PASS", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            authority.ExecuteAsync(OperationsOwnerV1.EngineeringRevision, "query", false, (a, t) => checks.HoldExact(a, pass.Reference, t)))).Message);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0511_legacy_purchased_check_keeps_exact_bytes_and_requires_live_participants()
    {
        await using var h = await Seed();
        var f = await CheckSetup(h);
        var checks = Checks(h, f.Files);
        var check = await checks.CheckAsync(f.Command);
        var observed = (await checks.ReadAsync(check.CheckRunId)).Original;
        var files = observed.Sources.Where(pin => pin.NativeSchema == "cp6_file_content_v1")
            .SelectMany(pin => new[] { (pin.Path, pin.Reference), (pin.Path + "/content", pin.Reference) }).ToHashSet();
        var prior = observed with
        {
            Id = Guid.NewGuid(), Command = f.Command with { OperationId = Guid.NewGuid() }, Authorities = null,
            Sources = observed.Sources.Where(pin => pin.NativeSchema != "cp6_file_content_v1")
                .Select(pin => pin with { Participation = null, WatermarkJson = null }).ToArray(),
            Items = observed.Items.Where(item => item.Source == null || !files.Contains((item.Path, item.Source))).ToArray()
        };
        var raw = EngineeringProductStoreV1.Encode(prior);
        var authority = CheckAuthority(h);
        var reference = await authority.ExecuteAsync(OperationsOwnerV1.EngineeringRevision, "edit", true, async (_, t) =>
        {
            var store = new EngineeringSourceCheckStoreV1(h.Db);
            await store.Fence(t);
            var original = await store.Save(prior, t);
            var receipt = new EngineeringSourceCheckResultV1(prior.Command.OperationId, prior.Id, prior.Command.Revision.Id, original.Digest);
            await new MainOwnerOperationJournalV1(h.Db).Store(EngineeringSourceCheckValuesV1.Owner, EngineeringSourceCheckValuesV1.Contract,
                prior.Command.OperationId, prior.ActorId, MainOwnerOperationJournalV1.Encode(prior.Command), receipt,
                [prior.Command.Revision.Id], new { action = "engineering-source-check", prior.ActorId }, t);
            return original;
        });
        Assert.Equal(prior.Id, (await checks.CheckAsync(prior.Command)).CheckRunId);
        var view = await checks.ReadAsync(prior.Id);
        Assert.Equal(System.Text.Encoding.UTF8.GetString(raw), view.OriginalJson);
        Assert.Equal("CURRENT", view.Freshness);
        Assert.DoesNotContain("watermarkJson", view.OriginalJson);
        await authority.ExecuteAsync(OperationsOwnerV1.EngineeringRevision, "query", false, (a, t) => checks.HoldExact(a, reference, t));
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0511_historical_revision_history_excludes_checks_from_later_candidates()
    {
        await using var h = await Seed();
        var f = await CheckSetup(h);
        var checks = Checks(h, f.Files);
        var first = await checks.CheckAsync(f.Command);
        var revisions = new EngineeringRevisionOwnerV1(h.Db, CheckAuthority(h), Documents(h, f.Files), Specifications(h, f.Files));
        var parent = await revisions.ReadAsync(f.Command.Revision.Id, null);
        await revisions.CommandAsync(PatchRevision(parent, new EngineeringDraftPatchV1 { Op = "SET_GOAL", Goal = "合成后续工作版本" }));
        var next = await revisions.ReadAsync(parent.Reference.Id, null);
        var second = await checks.CheckAsync(f.Command with { OperationId = Guid.NewGuid(), Revision = next.Reference,
            Candidate = next.CandidateRef, ExpectedEtag = next.Etag });
        var prior = Assert.Single(await checks.HistoryAsync(parent.Reference.Id, throughVersion: parent.Reference.Version));
        Assert.Equal(first.CheckRunId, prior.Reference.Id);
        Assert.Equal("STALE", prior.Freshness);
        Assert.Contains(await checks.HistoryAsync(parent.Reference.Id), item => item.Reference.Id == second.CheckRunId);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0511_repeated_authority_joins_once_and_runs_each_source_final_check()
    {
        await using var h = await Seed();
        await CheckSetup(h);
        var callbacks = 0;
        var authority = CheckAuthority(h);
        await authority.ExecuteAsync(OperationsOwnerV1.EngineeringRevision, "query", false, async (access, token) =>
        {
            for (var i = 0; i < 2; i++)
                await access.EngineeringObservation(async (source, t) =>
                {
                    var product = await source.SourceAsync(OperationsOwnerV1.EngineeringProduct, t);
                    product.AtCommit(_ => { callbacks++; return Task.CompletedTask; });
                    return true;
                }, token, mergeCheckAuthorities: true);
            Assert.Single(access.Authorities.Where(a => a.Resource == OperationsOwnerV1.EngineeringProduct && a.Action == "query"));
            return true;
        });
        Assert.Equal(2, callbacks);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0511_serialization_retries_entire_check_and_close_with_the_original_key()
    {
        var hook = new ToolAssociationSqlHook();
        await using var h = await Seed(hook);
        var f = await CheckSetup(h);
        var checks = Checks(h, f.Files);
        foreach (var write in new[] { "check", "close" })
        foreach (var faults in new[] { 1, 2 })
        {
            var key = Guid.NewGuid();
            var remaining = faults;
            hook.Before = async sql =>
            {
                if (remaining > 0 && sql.CommandText.Contains(write == "check" ? "INSERT INTO cp6_engineering_check_v1.runs" : "INSERT INTO cp6_main_owner", StringComparison.OrdinalIgnoreCase))
                {
                    remaining--;
                    await RaiseToolSerialization(sql);
                }
            };
            async Task Execute()
            {
                if (write == "check") await checks.CheckAsync(f.Command with { OperationId = key });
                else await checks.OperationAsync(key, true);
            }
            if (faults == 1) await Execute();
            else
            {
                var e = await Assert.ThrowsAsync<OrderPriceCorrectionException>(Execute);
                Assert.Equal(503, e.Status);
                Assert.Equal("TECHNICAL_RETRY", e.Message);
            }
            hook.Before = null;
            Assert.Equal(0, remaining);
            Assert.Equal(faults == 2 ? "UNKNOWN" : write == "check" ? "COMMITTED" : "CLOSED", (await checks.OperationAsync(key, false)).State);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0511_retry_after_run_insert_preserves_one_original_on_replay()
    {
        var hook = new ToolAssociationSqlHook();
        await using var h = await Seed(hook);
        var f = await CheckSetup(h);
        var checks = Checks(h, f.Files);
        var writes = 0;
        var journalAttempts = 0;
        hook.Before = async sql =>
        {
            if (sql.CommandText.Contains("INSERT INTO cp6_engineering_check_v1.runs", StringComparison.OrdinalIgnoreCase)) writes++;
            if (sql.CommandText.Contains("INSERT INTO cp6_main_owner", StringComparison.OrdinalIgnoreCase) && ++journalAttempts == 1)
                await RaiseToolSerialization(sql);
        };
        var saved = await checks.CheckAsync(f.Command);
        hook.Before = null;
        Assert.Equal(2, writes);
        Assert.True(journalAttempts >= 2);
        Assert.Equal(saved, await checks.CheckAsync(f.Command));
        var history = await checks.HistoryAsync(f.Command.Revision.Id);
        Assert.Equal(saved.CheckRunId, Assert.Single(history.Where(r => r.Original.Command.OperationId == f.Command.OperationId)).Reference.Id);
        Assert.Equal(saved, (await checks.OperationAsync(f.Command.OperationId, false)).Result);
    }
}
