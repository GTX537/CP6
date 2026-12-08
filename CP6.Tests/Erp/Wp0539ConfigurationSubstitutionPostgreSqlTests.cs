using System.Net;
using System.Text.Json;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;
using CP6.Entity.DomainModels.Erp;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static ConfigurationSubstitutionService Substitutions(Harness h) => Substitutions(h, out _);

    private static ConfigurationSubstitutionService Substitutions(Harness h, out OperationsOwnerV1 authority)
    {
        var catalog = new AuthorizationCatalogStoreV1();
        foreach (var resource in new[] { "plm-engineering-bom", "plm-engineering-routing", "plm-engineering-revision",
            "plm-engineering-product", "plm-tool-specification", "erp-plate-mold", "uom-profile", "mes-machine",
            "mes-work-center", "product", "space-site", "plm-configuration-rule", "mes-work-order", "erp-business-partner" })
        {
            catalog.RegisterScope(resource, resource, resource == "space-site" ? [5] : [1, 2, 3, 4, 5], 5);
            catalog.RegisterFields(resource, resource == "erp-business-partner" ? [new("BpName", "客户名称")] : []);
        }
        catalog.Seal();
        authority = new OperationsOwnerV1(h.Db, new OperationsHttp { HttpContext = h.Http }, _ => Task.FromResult(h.User), catalog.Capture);
        var catalogue = new OperationalCatalogueEvidenceAdapter(h.Db, authority, "MAIN_NATIVE_V1");
        return new(h.Db, authority, new(h.Db, authority, catalogue: catalogue), catalogue);
    }

    private sealed record CfgFixture(MaterialFixture Material, ConfigurationSubstitutionService Service,
        SubstitutionPublicationV1 Publish, SubstitutionResolveV1 Resolve);

    private static async Task<CfgFixture> CfgSetup(Harness h, bool approve = true)
    {
        var fixture = await MaterialSetup(h);
        await GrantBusinessPartnerIdentity(h);
        var original = new BusinessPartner { BpCd = "C1", BpName = "SIMULATED 配置客户",
            BaseCd = "B1", CustomerFlg = true, Status = 1, Creator = "price-owner" };
        h.Db.BusinessPartners.Add(original);
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        var customer = (await Partners(h).ReadAsync(original.Id)).Reference;
        var approval = MaterialDecision(fixture.Bom);
        if (approve) await fixture.Owner.DecideMaterialsAsync(approval);
        var row = fixture.Bom.Body.Occurrences[1];
        var scope = fixture.Bom.Body.MaterialScope!;
        var demand = new SubstitutionDemandV1(fixture.Bom.Reference, row.OccurrenceId, new(row.ItemRef!, row.UnitRef!));
        var provided = row.Provided!.Select(member => new SubstitutionMaterialV1(member.Item, member.Unit)).ToArray();
        var rule = new SubstitutionRuleV1(Guid.NewGuid(), demand, provided,
            new(fixture.Bom.Body.SiteRef!, customer, scope.Options, "MANUFACTURE", scope.ValidFrom, scope.ValidTo, false),
            "ALTERNATIVE", "EXACT", fixture.Bom.Reference, approval.OperationId);
        return new(fixture, Substitutions(h),
            new(Guid.NewGuid(), scope.Rule, "ABSENT", [rule], "SIMULATED 配置替代批准"),
            new(Guid.NewGuid(), scope.Rule, demand, rule.Scope.Site, customer, scope.Options, "MANUFACTURE",
                "2026-12-08T00:00:00Z", row.Quantity!, provided.Select(member => new SubstitutionSupplyV1(member, "100")).ToArray()));
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0539_native_direction_exact_kit_unit_history_and_old_work_order()
    {
        await using var h = await Seed();
        var f = await CfgSetup(h);
        var receipt = await f.Service.PublishAsync(f.Publish);
        Assert.Equal(receipt, await f.Service.PublishAsync(f.Publish));
        var result = await f.Service.ResolveAsync(f.Resolve);
        Assert.Equal("MATCH", result.Resolution!.Status);
        Assert.Equal(f.Publish.Rules[0].Id, result.Resolution.SelectedRuleId);
        var kit = Assert.Single(result.Resolution.Candidates).Consumption;
        Assert.Equal(2, kit.Length);
        Assert.Contains(kit, member => member.Quantity == "2.000000000000000001" && member.TargetQuantity == "20.000000000000000010");
        Assert.Contains("REL", result.Resolution.FurtherChecks);
        Assert.Contains("COMMERCIAL", result.Resolution.FurtherChecks);
        var subset = await f.Service.ResolveAsync(f.Resolve with { OperationId = Guid.NewGuid(), Available = [f.Resolve.Available![0]] });
        Assert.Equal("NO_MATCH", subset.Resolution!.Status);
        var reverse = await f.Service.ResolveAsync(f.Resolve with { OperationId = Guid.NewGuid(),
            Required = f.Resolve.Required with { Material = f.Resolve.Available![0].Material } });
        Assert.Equal("NO_MATCH", reverse.Resolution!.Status);
        var unsupported = f.Publish.Rules[0] with { BasisApproval = Guid.NewGuid() };
        var head = await f.Service.ReadAsync(f.Publish.Configuration.Id, null);
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Service.PublishAsync(f.Publish with
            { OperationId = Guid.NewGuid(), ExpectedTag = head.Tag, Rules = [unsupported] }));

        var order = await MaterialOrder(h, f.Material.ProductCode);
        await f.Material.Owner.DecideMaterialsAsync(MaterialDecision(f.Material.Bom, order));
        var before = JsonSerializer.Serialize(await f.Material.Owner.WorkOrderMaterialsAsync(order));
        var next = await f.Service.PublishAsync(f.Publish with
            { OperationId = Guid.NewGuid(), ExpectedTag = head.Tag, Rules = [] });
        Assert.Equal("2", next.Catalogue!.Version);
        Assert.Equal("NO_MATCH", (await f.Service.ResolveAsync(f.Resolve with { OperationId = Guid.NewGuid() })).Resolution!.Status);
        Assert.Equal(JsonSerializer.Serialize(result),
            JsonSerializer.Serialize((await f.Service.OperationAsync(f.Publish.Configuration.Id, f.Resolve.OperationId)).Result));
        Assert.Equal(head.Reference, (await f.Service.ReadAsync(f.Publish.Configuration.Id, "1")).Reference);
        Assert.Equal(before, JsonSerializer.Serialize(await f.Material.Owner.WorkOrderMaterialsAsync(order)));
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0539_native_alternatives_choice_tag_binding_and_exact_half_open_windows()
    {
        await using var h = await Seed();
        var f = await CfgSetup(h);
        var original = f.Publish.Rules[0];
        var other = f.Material.Bom.Body.Occurrences.ToArray();
        other[1] = other[1] with { Provided = [other[1].Provided![1]] };
        var create = new EngineeringBomCommandV1(Guid.NewGuid(), Guid.NewGuid(), "CREATE", null, null,
            f.Material.Bom.Body with { Name = "SIMULATED 独立供给方案", Occurrences = other }, "SIMULATED 独立技术依据");
        await f.Material.Owner.CommandAsync(create);
        var bom = await f.Material.Owner.ReadAsync(create.BomId);
        var proof = MaterialDecision(bom);
        await f.Material.Owner.DecideMaterialsAsync(proof);
        var alternative = original with { Id = Guid.NewGuid(), Provided = [original.Provided[1]], BasisBom = bom.Reference,
            BasisApproval = proof.OperationId };
        var publish = f.Publish with { Rules = [original, alternative] };
        var published = await f.Service.PublishAsync(publish);
        var alternatives = await f.Service.ResolveAsync(f.Resolve);
        Assert.Equal(("UNKNOWN", "CHOICE_REQUIRED"), (alternatives.Resolution!.Status, alternatives.Resolution.Reason));
        var selection = f.Resolve with { OperationId = Guid.NewGuid(), Choice = new(published.Catalogue!, alternative.Id) };
        var selected = await f.Service.ResolveAsync(selection);
        Assert.Equal(alternative.Id, selected.Resolution!.SelectedRuleId);
        Assert.Equal("MATCH", selected.Resolution.Status);
        Assert.Equal(alternative.Id, (await f.Service.OperationAsync(publish.Configuration.Id, selection.OperationId)).Result!.Resolution!.SelectedRuleId);
        var catalogue = await f.Service.ReadAsync(publish.Configuration.Id, null);
        var otherProduct = await MakeEngineering(h);
        var otherConfiguration = await ApprovedConfiguration(h, otherProduct.Reference);
        var otherCatalogue = await f.Service.PublishAsync(new(Guid.NewGuid(), otherConfiguration.Reference, "ABSENT", [], "SIMULATED 另一配置目录"));
        Assert.Equal(catalogue.Reference.Version, otherCatalogue.Catalogue!.Version);
        var foreignTag = (await f.Service.ReadAsync(otherConfiguration.Reference.Id, null)).Tag;
        var stale = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Service.PublishAsync(publish with
            { OperationId = Guid.NewGuid(), ExpectedTag = foreignTag }));
        Assert.Equal(412, stale.Status);

        var boundary = f.Resolve.At;
        var adjacents = await f.Service.PublishAsync(publish with { OperationId = Guid.NewGuid(), ExpectedTag = catalogue.Tag,
            Rules = [original with { Scope = original.Scope with { ValidTo = boundary } },
                alternative with { Scope = alternative.Scope with { ValidFrom = boundary } }] });
        var atBoundary = (await f.Service.ResolveAsync(f.Resolve with { OperationId = Guid.NewGuid() })).Resolution!;
        Assert.Equal(alternative.Id, atBoundary.SelectedRuleId);
        Assert.Equal(adjacents.Catalogue, atBoundary.Catalogue);
        var staleChoice = (await f.Service.ResolveAsync(selection with { OperationId = Guid.NewGuid() })).Resolution!;
        Assert.Equal(("CONFLICT", "CHOICE_STALE"), (staleChoice.Status, staleChoice.Reason));
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0539_H5_exact_source_link_gap_then_native_approval_and_original_recovery()
    {
        await using var h = await Seed();
        var f = await CfgSetup(h, approve: false);
        var publish = f.Publish;
        var orphan = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Service.PublishAsync(publish));
        Assert.Equal(404, orphan.Status);
        var absent = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Service.OperationAsync(publish.Configuration.Id, publish.OperationId));
        Assert.Equal((orphan.Status, orphan.Message), (absent.Status, absent.Message));
        var rule = Assert.Single(publish.Rules);
        await f.Material.Owner.DecideMaterialsAsync(MaterialDecision(f.Material.Bom) with { OperationId = rule.BasisApproval });
        var bytes = JsonSerializer.Serialize(publish).Replace(publish.Configuration.Id.ToString("D"),
            publish.Configuration.Id.ToString("D").ToUpperInvariant(), StringComparison.Ordinal);
        var uppercase = JsonSerializer.Deserialize<SubstitutionPublicationV1>(bytes)!;
        var result = await f.Service.PublishAsync(uppercase);
        Assert.Equal(result, await f.Service.PublishAsync(publish));
        var recovered = await f.Service.OperationAsync(publish.Configuration.Id, publish.OperationId);
        Assert.Equal(result, recovered.Result);
        Assert.Equal("MATCH", (await f.Service.ResolveAsync(f.Resolve)).Resolution!.Status);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0539_second_unproven_rule_rolls_back_publication_and_short_second_member_prevents_match()
    {
        await using var h = await Seed();
        var f = await CfgSetup(h);
        var rule = Assert.Single(f.Publish.Rules) with { Id = new Guid("10000000-0000-4000-8000-000000000000") };
        var invalid = rule with { Id = new Guid("20000000-0000-4000-8000-000000000000"), Provided = [rule.Provided[0]] };
        var failure = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Service.PublishAsync(f.Publish with
            { Rules = [rule, invalid] }));
        Assert.Equal((422, "CFG_COMPATIBILITY_UNPROVEN"), (failure.Status, failure.Message));
        var root = f.Publish.Configuration.Id;
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Service.ReadAsync(root, null))).Status);
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Service.OperationAsync(root, f.Publish.OperationId))).Status);
        await f.Service.PublishAsync(f.Publish);
        var supply = f.Resolve.Available!.ToArray();
        supply[1] = supply[1] with { Quantity = "0" };
        var result = (await f.Service.ResolveAsync(f.Resolve with { Available = supply })).Resolution!;
        Assert.Equal("NO_MATCH", result.Status);
        Assert.Null(result.SelectedRuleId);
        Assert.Equal("COMBINATION_INCOMPLETE", Assert.Single(result.Candidates).Reason);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0539_forward_preserves_owner_originals_and_derives_only_direct_grants()
    {
        const string previousMigration = "20261207100000_WmsSpaceTargetDefinitionsV1";
        var database = await server.CreateIsolatedDatabaseAsync(previousMigration);
        await using var h = await SeedForDatabase(database);
        var fixture = await CfgSetup(h);
        var bom = fixture.Material.Bom.Reference;
        var oldApproval = JsonSerializer.Serialize(await fixture.Material.Owner.MaterialApprovalAsync(bom.Id, bom.Version));
        var oldConfiguration = await ConfigurationRules(h).ReadAsync(fixture.Publish.Configuration.Id, fixture.Publish.Configuration.Version);
        var name = "cfg_" + Guid.NewGuid().ToString("N");
        var group = name + "_g";
        var member = name + "_m";
        var outside = name + "_x";
        await h.Db.Database.ExecuteSqlRawAsync($"""
            CREATE ROLE {group}; CREATE ROLE {member} LOGIN; CREATE ROLE {outside};
            GRANT {group} TO {member};
            GRANT USAGE ON SCHEMA cp6_configuration_rule_v1 TO {group};
            GRANT SELECT, INSERT ON cp6_configuration_rule_v1.versions TO {group}, {outside};
            """);
        await h.Db.GetService<IMigrator>().MigrateAsync();
        const string table = "cp6_configuration_substitution_v1.catalogues";
        var direct = await h.Db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (
              SELECT FROM pg_catalog.pg_class c, LATERAL pg_catalog.aclexplode(c.relacl) a
              WHERE c.oid=CAST({table} AS regclass) AND a.grantee IN (0,CAST({member} AS regrole),CAST({outside} AS regrole))
              UNION ALL
              SELECT FROM pg_catalog.pg_attribute c, LATERAL pg_catalog.aclexplode(c.attacl) a
              WHERE c.attrelid=CAST({table} AS regclass) AND a.grantee IN (0,CAST({member} AS regrole),CAST({outside} AS regrole))
              UNION ALL
              SELECT FROM pg_catalog.pg_namespace n, LATERAL pg_catalog.aclexplode(n.nspacl) a
              WHERE n.nspname='cp6_configuration_substitution_v1' AND a.grantee IN (0,CAST({member} AS regrole),CAST({outside} AS regrole))) AS "Value"
            """).SingleAsync();
        Assert.False(direct);
        async Task<bool> CanUse() => await h.Db.Database.SqlQuery<bool>($"""
            SELECT (has_table_privilege({member},{table},'SELECT') AND
                    has_column_privilege({member},{table},'body','INSERT') AND
                    NOT has_column_privilege({member},{table},'writer','INSERT')) AS "Value"
            """).SingleAsync();
        Assert.True(await CanUse());
        await h.Db.Database.ExecuteSqlRawAsync($"REVOKE {group} FROM {member}");
        Assert.False(await CanUse());
        Assert.Equal(oldApproval, JsonSerializer.Serialize(await fixture.Material.Owner.MaterialApprovalAsync(bom.Id, bom.Version)));
        var latestConfiguration = await ConfigurationRules(h).ReadAsync(fixture.Publish.Configuration.Id, fixture.Publish.Configuration.Version);
        Assert.Equal(oldConfiguration.OriginalJson, latestConfiguration.OriginalJson);
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => fixture.Service.ReadAsync(oldConfiguration.Reference.Id, null))).Status);

        var sourceWriterDirect = await h.Db.Database.SqlQueryRaw<bool>("""
            SELECT EXISTS (
              SELECT FROM pg_catalog.pg_proc p, LATERAL pg_catalog.aclexplode(p.proacl) a
              WHERE p.oid='cp6_configuration_substitution_v1.record_source_writer()'::regprocedure
                AND a.grantee<>p.proowner) AS "Value"
            """).SingleAsync();
        Assert.False(sourceWriterDirect);
        var published = await fixture.Service.PublishAsync(fixture.Publish);
        var resolved = (await fixture.Service.ResolveAsync(fixture.Resolve)).Resolution!;
        Assert.Equal(("MATCH", published.Catalogue), (resolved.Status, resolved.Catalogue));
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0539_H1_committed_catalogue_cut_excludes_same_transaction_and_later_commit()
    {
        await using var h = await Seed();
        var f = await CfgSetup(h);
        await f.Service.PublishAsync(f.Publish);
        await using var writer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await using var write = await writer.Database.BeginTransactionAsync();
        var writing = new ConfigurationSubstitutionStoreV1(writer);
        var root = f.Publish.Configuration.Id;
        await writing.LockRoot(root, default);
        await writing.Append(f.Publish with { Rules = [] }, h.User, 2, default);
        Assert.Equal("1", (await writing.Read(root, null, await writing.Snapshot(default), default))!.Reference.Version);
        await using var read = await h.Db.Database.BeginTransactionAsync();
        var reading = new ConfigurationSubstitutionStoreV1(h.Db);
        var cut = await reading.Snapshot(default);
        Assert.Equal("1", (await reading.Read(root, null, cut, default))!.Reference.Version);
        await write.CommitAsync();
        Assert.Equal("1", (await reading.Read(root, null, cut, default))!.Reference.Version);
        Assert.Equal("2", (await reading.Read(root, null, await reading.Snapshot(default), default))!.Reference.Version);
        await read.RollbackAsync();
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0539_H1_resolve_uses_committed_configuration_during_withdrawal()
    {
        await using var h = await Seed();
        var f = await CfgSetup(h);
        var published = await f.Service.PublishAsync(f.Publish);
        var root = f.Publish.Configuration.Id;
        var parent = await ConfigurationRules(h).ReadAsync(root, null);
        var resolver = Substitutions(h, out var authority);
        var withdrawal = new ConfigurationRuleCommandV1
        {
            OperationId = Guid.NewGuid(), RuleId = root, Action = "WITHDRAW",
            ExpectedVersion = parent.Reference.Version, ExpectedEtag = parent.Etag, ExpectedActiveRef = parent.ActiveRef,
            Reason = "SIMULATED 配置规则撤回"
        };

        var stagedResult = await authority.ExecuteAsync(OperationsOwnerV1.ConfigurationRule, "query", true, async (access, ct) =>
        {
            var transaction = h.Db.Database.CurrentTransaction!;
            await transaction.CreateSavepointAsync("staged_cfg_withdrawal", ct);
            var store = new ConfigurationRuleStoreV1(h.Db);
            await store.Fence(true, ct);
            var staged = await store.Append(withdrawal, h.User, parent.Body, "WITHDRAWN", ct);
            Assert.Null(staged.ActiveRef);
            var result = await resolver.ResolveOwned(access, f.Resolve, ct);
            await transaction.RollbackToSavepointAsync("staged_cfg_withdrawal", ct);
            return result;
        }, default);

        var afterRollback = (await resolver.ResolveAsync(f.Resolve with { OperationId = Guid.NewGuid() })).Resolution!;
        await ConfigurationRules(h).CommandAsync(withdrawal);
        var afterCommit = (await resolver.ResolveAsync(f.Resolve with { OperationId = Guid.NewGuid() })).Resolution!;
        Assert.Equal(("MATCH", "UNIQUE_RULE", published.Catalogue), (afterRollback.Status, afterRollback.Reason, afterRollback.Catalogue));
        Assert.Equal(("UNKNOWN", "CURRENT_SOURCE_UNPROVEN", published.Catalogue), (afterCommit.Status, afterCommit.Reason, afterCommit.Catalogue));
        Assert.Equal(("MATCH", "UNIQUE_RULE", published.Catalogue), (stagedResult.Status, stagedResult.Reason, stagedResult.Catalogue));
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0539_H1_resolve_cut_ignores_configuration_committed_after_capture()
    {
        var hook = new CommandHook();
        await using var h = await Seed(hook);
        var f = await CfgSetup(h);
        var published = await f.Service.PublishAsync(f.Publish);
        var root = f.Publish.Configuration.Id;
        var parent = await ConfigurationRules(h).ReadAsync(root, null);
        await using var writer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        await using var write = await writer.Database.BeginTransactionAsync();
        await write.CreateSavepointAsync("late_cfg_commit");
        var store = new ConfigurationRuleStoreV1(writer);
        await store.Fence(true, default);
        await store.Append(new()
        {
            OperationId = Guid.NewGuid(), RuleId = root, Action = "WITHDRAW",
            ExpectedVersion = parent.Reference.Version, ExpectedEtag = parent.Etag, ExpectedActiveRef = parent.ActiveRef,
            Reason = "SIMULATED 读取切点后的第二连接撤回"
        }, h.User, parent.Body, "WITHDRAWN", default);
        await write.ReleaseSavepointAsync("late_cfg_commit");

        var committed = false;
        hook.Before = async command =>
        {
            if (committed || !command.CommandText.Contains("FROM cp6_configuration_substitution_v1.catalogues", StringComparison.Ordinal)) return;
            await write.CommitAsync();
            committed = true;
        };
        var atCut = (await f.Service.ResolveAsync(f.Resolve)).Resolution!;
        hook.Before = null;
        Assert.True(committed);
        var later = (await f.Service.ResolveAsync(f.Resolve with { OperationId = Guid.NewGuid() })).Resolution!;
        Assert.Equal(("UNKNOWN", "CURRENT_SOURCE_UNPROVEN", published.Catalogue), (later.Status, later.Reason, later.Catalogue));
        Assert.Equal(("MATCH", "UNIQUE_RULE", published.Catalogue), (atCut.Status, atCut.Reason, atCut.Catalogue));
    }

    [CurrentPermissionPostgresFact]
    public Task Wp0539_H1_resolve_uses_committed_site_head() => AssertCommittedIdentityHead("Site");

    [CurrentPermissionPostgresFact]
    public Task Wp0539_H1_resolve_uses_committed_customer_head() => AssertCommittedIdentityHead("Customer");

    [CurrentPermissionPostgresFact]
    public Task Wp0539_H1_resolve_uses_committed_material_head() => AssertCommittedIdentityHead("Material");

    private async Task AssertCommittedIdentityHead(string source)
    {
        await using var h = await Seed();
        var f = await CfgSetup(h);
        Task Change(CancellationToken ct) => source switch
        {
            "Site" => h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE public."Space_Site" SET "Enable"=false WHERE "TenantId"={h.Tenant} AND "Id"={f.Resolve.Site.Id}
                """, ct),
            "Customer" => h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE public."T_WebBusinessPartner" SET "CustomerFlg"=false WHERE "TenantId"={h.Tenant} AND "Id"={f.Resolve.Customer.Id}
                """, ct),
            "Material" => h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE public."T_ProductMaster" SET "IsDeleted"=true WHERE "TenantId"={h.Tenant} AND "Id"={f.Resolve.Required.Material.Item.Id}
                """, ct),
            _ => throw new ArgumentOutOfRangeException(nameof(source))
        };
        await AssertCommittedSubstitutionHead(h, f, Change, () => Change(default), "CURRENT_SOURCE_UNPROVEN");
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0539_H1_resolve_uses_committed_bom_material_approval()
    {
        await using var h = await Seed();
        var f = await CfgSetup(h);
        var old = f.Material.Bom;
        await f.Material.Owner.CommandAsync(BomRevise(old) with { Reason = "SIMULATED 同窗新版" });
        var next = await f.Material.Owner.ReadAsync(old.Reference.Id);
        var successor = MaterialDecision(next) with { Replaces = [old.Reference] };

        async Task Stage(CancellationToken ct)
        {
            var store = new EngineeringBomMaterialStoreV1(h.Db);
            await store.Fence(ct);
            var prior = (await store.Approval(old.Reference, ct))!;
            await store.AddApproval(prior with { Bom = next.Reference, OperationId = successor.OperationId,
                Replaces = [old.Reference] }, ct);
        }

        await AssertCommittedSubstitutionHead(h, f, Stage, () => f.Material.Owner.DecideMaterialsAsync(successor), "APPLICABILITY_UNPROVEN");
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0539_H1_resolve_uses_committed_material_unit_profile()
    {
        await using var h = await Seed();
        var f = await CfgSetup(h);
        var owner = Units(h);
        var unit = await owner.ReadAsync(f.Resolve.Required.Material.Unit.Id, null);
        var disable = Revise(unit, unit.Profile with { Enabled = false });

        async Task Stage(CancellationToken ct)
        {
            var store = new UomProfileStoreV1(h.Db);
            await store.Fence(true, ct);
            await store.Append(disable.ProfileId, h.User, disable.Profile!, long.Parse(unit.Reference.Version), ct);
        }

        await AssertCommittedSubstitutionHead(h, f, Stage, () => owner.CommandAsync(disable), "APPLICABILITY_UNPROVEN");
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0539_H1_resolve_uses_committed_material_unit_binding()
    {
        await using var h = await Seed();
        var f = await CfgSetup(h);
        var item = f.Resolve.Required.Material.Item;
        var bindings = ProductUnits(h);
        var binding = await bindings.ReadAsync(item.Id, null);
        var product = await ProductIdentity(h).ReadAsync(item.Id);
        var unit = await Units(h).ReadAsync(binding.ProfileRef.Id, null);
        var rebind = new CommercialProductUnitCommandV1
        {
            OperationId = Guid.NewGuid(), ProductId = item.Id, ExpectedBindingVersion = binding.Version,
            ProductVersion = product.Version, ProfileRef = unit.Reference
        };

        async Task Stage(CancellationToken ct)
        {
            var store = new UomProfileStoreV1(h.Db);
            await store.Fence(true, ct);
            await store.AppendProduct(product, unit, long.Parse(binding.Version), h.User, ct);
        }

        await AssertCommittedSubstitutionHead(h, f, Stage, () => bindings.BindAsync(rebind), "APPLICABILITY_UNPROVEN");
    }

    private static async Task AssertCommittedSubstitutionHead(Harness h, CfgFixture f, Func<CancellationToken, Task> stage,
        Func<Task> commit, string committedReason)
    {
        var published = await f.Service.PublishAsync(f.Publish);
        var resolver = Substitutions(h, out var authority);
        var staged = await authority.ExecuteAsync(OperationsOwnerV1.ConfigurationRule, "query", true, async (access, ct) =>
        {
            var tx = h.Db.Database.CurrentTransaction!;
            await tx.CreateSavepointAsync("staged_source", ct);
            await stage(ct);
            var result = await resolver.ResolveOwned(access, f.Resolve, ct);
            await tx.RollbackToSavepointAsync("staged_source", ct);
            return result;
        }, default);

        var afterRollback = (await resolver.ResolveAsync(f.Resolve with { OperationId = Guid.NewGuid() })).Resolution!;
        await commit();
        var afterCommit = (await resolver.ResolveAsync(f.Resolve with { OperationId = Guid.NewGuid() })).Resolution!;
        Assert.Equal(("MATCH", "UNIQUE_RULE", published.Catalogue), (afterRollback.Status, afterRollback.Reason, afterRollback.Catalogue));
        Assert.Equal(("UNKNOWN", committedReason, published.Catalogue), (afterCommit.Status, afterCommit.Reason, afterCommit.Catalogue));
        Assert.Equal(("MATCH", "UNIQUE_RULE", published.Catalogue), (staged.Status, staged.Reason, staged.Catalogue));
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0539_H3_same_root_lock_once_and_reacquired_after_savepoint()
    {
        var hook = new CommandHook();
        await using var h = await Seed(hook);
        var f = await CfgSetup(h);
        var locks = 0;
        hook.Before = command =>
        {
            if (command.CommandText.Contains("FROM cp6_configuration_rule_v1.heads", StringComparison.Ordinal) &&
                command.CommandText.Contains("FOR UPDATE", StringComparison.Ordinal)) locks++;
            return Task.CompletedTask;
        };
        var root = f.Publish.Configuration.Id;
        await using var tx = await h.Db.Database.BeginTransactionAsync();
        await tx.CreateSavepointAsync("probe");
        await new ConfigurationSubstitutionStoreV1(h.Db).LockRoot(root, default);
        await new ConfigurationSubstitutionStoreV1(h.Db).LockRoot(root, default);
        Assert.Equal(1, locks);
        await tx.RollbackToSavepointAsync("probe");
        await new ConfigurationSubstitutionStoreV1(h.Db).LockRoot(root, default);
        Assert.Equal(2, locks);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0539_H2_http_missing_children_cross_tenant_and_revoked_source_are_identical()
    {
        await using var h = await Seed();
        var f = await CfgSetup(h);
        await using var host = await StartCatalogue(h);
        var cookies = await Login(host, h);
        const string route = "api/configuration-substitutions/owner-v1/";
        var root = f.Publish.Configuration.Id;
        async Task<(HttpStatusCode Status, string Body)> Send(HttpMethod verb, string path, object? body = null)
        {
            using var request = OperationsRequest(cookies, verb, route + path, body);
            using var response = await host.Send(request);
            Assert.True(response.Headers.CacheControl?.NoStore);
            return (response.StatusCode, await response.Content.ReadAsStringAsync());
        }

        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Post, "publications", f.Publish)).Status);
        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Post, "resolutions", f.Resolve)).Status);
        var absent = await Send(HttpMethod.Get, Guid.NewGuid().ToString("D"));
        Assert.Equal(HttpStatusCode.NotFound, absent.Status);
        Assert.Equal(absent, await Send(HttpMethod.Get, $"{root}?version=90000"));
        Assert.Equal(absent, await Send(HttpMethod.Get, $"{root}/operations/{Guid.NewGuid()}"));
        var current = await f.Service.ReadAsync(root, null);
        Assert.Equal(absent, await Send(HttpMethod.Post, "resolutions", f.Resolve with { OperationId = Guid.NewGuid(),
            Choice = new(current.Reference, Guid.NewGuid()) }));
        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Get, $"{root}/operations/{f.Resolve.OperationId}")).Status);
        var menu = await h.Db.Sys_Menus.SingleAsync(entry => entry.MenuKey == "erp-uom-profile");
        await h.Db.Sys_RoleActions.Where(row => row.MenuId == menu.MenuId && row.ActionCode == "query").ExecuteDeleteAsync();
        Assert.Equal(absent, await Send(HttpMethod.Get, $"{root}?version=1"));
        Assert.Equal(absent, await Send(HttpMethod.Get, $"{root}/operations/{f.Resolve.OperationId}"));
        Assert.Equal(absent, await Send(HttpMethod.Post, "resolutions", f.Resolve with { RequiredQuantity = "3" }));
        Assert.Equal(absent, await Send(HttpMethod.Post, "resolutions", f.Resolve with { OperationId = Guid.NewGuid(), Available = null }));
        await using var foreign = await Seed();
        await GrantConfiguration(foreign);
        var denied = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Substitutions(foreign).ReadAsync(root, null));
        Assert.Equal(404, denied.Status);
        await EngineeringAction(h, "erp-uom-profile", "query");
        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Get, $"{root}/operations/{f.Resolve.OperationId}")).Status);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0539_H2_commands_gate_unreadable_root_before_querying_the_original_key()
    {
        var hook = new CommandHook();
        await using var h = await Seed(hook);
        var f = await CfgSetup(h);
        var originalReads = 0;
        hook.Before = command =>
        {
            if (command.CommandText.Contains("FROM cp6_main_owner_v1.operations", StringComparison.Ordinal)) originalReads++;
            return Task.CompletedTask;
        };
        var unknownRoot = f.Publish.Configuration with { Id = Guid.NewGuid() };
        var absent = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Service.ResolveAsync(f.Resolve with
            { Configuration = unknownRoot }));
        Assert.Equal(404, absent.Status);
        Assert.Equal(0, originalReads);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0539_confirmed_abort_retries_original_and_lost_commit_recovers_original()
    {
        var hook = new CommandHook();
        var commit = new CommitFault();
        await using var h = await Seed(hook, commit);
        var f = await CfgSetup(h);
        foreach (var state in new[] { "40001", "40P01" })
        {
            var operation = Guid.NewGuid();
            var invoked = false;
            hook.Before = async query =>
            {
                if (invoked || !query.CommandText.Contains("WITH field_subject", StringComparison.Ordinal)) return;
                await using var probe = query.Connection!.CreateCommand();
                probe.Transaction = query.Transaction;
                probe.CommandText = "SELECT EXISTS (SELECT FROM cp6_main_owner_v1.operations WHERE operation_id=@operation)";
                var parameter = probe.CreateParameter();
                parameter.ParameterName = "operation";
                parameter.Value = operation;
                probe.Parameters.Add(parameter);
                if (!Equals(await probe.ExecuteScalarAsync(), true)) return;
                invoked = true;
                probe.CommandText = state == "40001" ? "DO $$ BEGIN RAISE EXCEPTION 'SIMULATED' USING ERRCODE='40001'; END $$"
                    : "DO $$ BEGIN RAISE EXCEPTION 'SIMULATED' USING ERRCODE='40P01'; END $$";
                await probe.ExecuteNonQueryAsync();
            };
            var decision = await f.Service.ResolveAsync(f.Resolve with { OperationId = operation });
            Assert.True(invoked);
            Assert.Equal(operation, decision.OperationId);
            Assert.Equal(operation, (await f.Service.OperationAsync(f.Publish.Configuration.Id, operation)).Result!.OperationId);
        }
        hook.Before = null;
        commit.Armed = true;
        var lost = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Service.PublishAsync(f.Publish));
        Assert.Equal("OPERATIONS_OUTCOME_UNKNOWN", lost.Message);
        var recovered = await f.Service.OperationAsync(f.Publish.Configuration.Id, f.Publish.OperationId);
        Assert.Equal("1", recovered.Result!.Catalogue!.Version);
        Assert.Equal(recovered.Result, await f.Service.PublishAsync(f.Publish));
        var missing = Guid.NewGuid();
        var configuration = f.Publish.Configuration;
        var closed = await f.Service.CloseAsync(configuration.Id, missing, new(configuration));
        Assert.Equal("CLOSED", closed.State);
        Assert.Equal(closed, await f.Service.OperationAsync(configuration.Id, missing));
        var late = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Service.ResolveAsync(f.Resolve with { OperationId = missing }));
        Assert.Equal((409, "ORIGINAL_OPERATION_CLOSED"), (late.Status, late.Message));
        Assert.Equal(recovered, await f.Service.CloseAsync(configuration.Id, f.Publish.OperationId, new(configuration)));
    }
}
