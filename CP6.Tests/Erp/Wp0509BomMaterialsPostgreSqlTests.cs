using System.Net;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Common;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Wms;
using CP6.Entity.DomainModels.Mes;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private const string MaterialQuantity = "12345678901234567890123.000000000000000001";
    private sealed record MaterialFixture(EngineeringBomOwnerV1 Owner, EngineeringBomSnapshotV1 Bom, string ProductCode);

    private static async Task<EngineeringSourceRefV1> BoundMaterial(Harness h, UomProfileVersionV1 unit, string code)
    {
        var id = await SeedIdentityProduct(h, code);
        await h.Db.ProductMasters.Where(x => x.Id == id).ExecuteUpdateAsync(u => u.SetProperty(p => p.QtyUnit, unit.Profile.Code));
        var source = await ProductIdentity(h).ReadAsync(id);
        await ProductUnits(h).BindAsync(new() { OperationId = Guid.NewGuid(), ProductId = id, ExpectedBindingVersion = "absent",
            ProductVersion = source.Version, ProfileRef = unit.Reference });
        return source.Reference;
    }

    private static async Task<MaterialFixture> MaterialSetup(Harness h)
    {
        var parent = await BomParent(h);
        await GrantProductUnitEdit(h); await GrantUomProfile(h); await GrantConfiguration(h);
        await EngineeringAction(h, "space-site", "query"); await EngineeringAction(h, "erp-product", "confirm-engineering");
        await EngineeringAction(h, "mes-work-order", "query"); await EngineeringAction(h, "mes-work-order", "edit");
        var authority = BomAuthority(h);
        var owner = new EngineeringBomOwnerV1(h.Db, authority, catalogue: new OperationalCatalogueEvidenceAdapter(h.Db, authority, "MAIN_NATIVE_V1"));
        var engineering = await Engineering(h).ReadAsync(parent.Draft.ProductRef!.Id, null);
        var candidate = await MappingCandidate(h, engineering, "ROOT");
        var draft = await MakeMapping(h, candidate);
        var mapping = await EngineeringMappings(h).CommandAsync(MappingAction(draft, "CONFIRM"));
        var map = await EngineeringMappings(h).ReadAsync(mapping.ObjectId, mapping.Version);
        var rule = await ApprovedConfiguration(h, engineering.Reference);
        var unit = await MakeUnit(Units(h), BaseUnit("克", "MASS", 18));
        var pack = await MakeUnit(Units(h), BaseUnit("十克", "MASS", 18) with { Mode = "RATIO", BaseRef = unit.Reference, Numerator = "10" });
        var item = await BoundMaterial(h, unit, "REQ");
        var other = await BoundMaterial(h, unit, "SUB");
        var kit = await BoundMaterial(h, unit, "KIT");
        var create = BomCreate(parent);
        var row = create.Body.Occurrences.Single() with { ItemRef = item, Quantity = MaterialQuantity, UnitRef = pack.Reference,
            Loss = "0.000000000000000001", LossBasis = "SIMULATED 净损耗", ConfigurationCondition = "按批准的表面和厚度选项" };
        var second = row with { OccurrenceId = Guid.NewGuid(), SemanticOrder = 20, Path = "right", SubstitutionRequirement = "SIMULATED 用整套替代右侧原料",
            Provided = [new(other, "2.000000000000000001", pack.Reference, null, "", "SIMULATED 主件安装依据"),
                new(kit, "1", unit.Reference, null, "", "SIMULATED 配套安装依据")] };
        var scope = new BomMaterialScopeV1(rule.Reference, map.Reference, candidate.BusinessRef!, "B1", "C1",
            "2020-01-01T00:00:00+08:00", "2099-01-01T00:00:00+08:00", ValidOptions());
        await owner.CommandAsync(create with { Body = create.Body with { SiteRef = candidate.SiteRef, MaterialScope = scope, Occurrences = [row, second] } });
        var rootProduct = await new CommercialProductIdentityReader(h.Db, authority).ReadAsync(candidate.BusinessRef!.Id);
        return new(owner, await owner.ReadAsync(create.BomId), rootProduct.ProductCode);
    }

    private static async Task<Guid> MaterialOrder(Harness h, string product, string customer = "C1", string site = "B1")
    {
        var order = new WorkOrder { WorkOrderNo = "WO" + Guid.NewGuid().ToString("N")[..15], ProductCd = product,
            CustomerCd = customer, BaseCd = site, Creator = "price-owner", Status = WorkOrderStatus.Confirmed };
        h.Db.WorkOrders.Add(order); await h.Db.SaveChangesAsync(); h.Db.ChangeTracker.Clear(); return order.Id;
    }
    private static BomMaterialDecisionV1 MaterialDecision(EngineeringBomSnapshotV1 bom, Guid? order = null) =>
        new(Guid.NewGuid(), order.HasValue ? "PIN" : "APPROVE", bom.Reference, bom.Etag, "SIMULATED 专业决定",
            order, order.HasValue ? ValidOptions() : null);

    [CurrentPermissionPostgresFact]
    public async Task Wp0509_occurrences_loss_conversion_directional_kit_and_where_used_round_trip()
    {
        await using var h = await Seed(); var f = await MaterialSetup(h);
        var command = MaterialDecision(f.Bom);
        var receipt = await f.Owner.DecideMaterialsAsync(command);
        Assert.Equal(receipt, await f.Owner.DecideMaterialsAsync(command));
        Assert.Equal(receipt, (await f.Owner.OperationAsync(command.OperationId, false)).Result);
        var approval = Assert.IsType<BomMaterialApprovalV1>(await f.Owner.MaterialApprovalAsync(f.Bom.Reference.Id, "1"));
        Assert.Equal(2, approval.Occurrences.Length);
        var left = approval.Occurrences[0];
        Assert.Equal("MAIN_NATIVE_V1", left.Required.ConversionSource);
        Assert.Equal(MaterialQuantity, left.Required.Quantity);
        Assert.Equal("123456789012345678901230.000000000000000010", left.Required.ConvertedQuantity);
        Assert.Equal("0.000000000000000010", left.Required.ConvertedLoss);
        Assert.Equal(("10", "1"), (left.Required.FromNumerator, left.Required.FromDenominator));
        Assert.Equal(left.Required, Assert.Single(left.EffectiveMaterials));
        var right = approval.Occurrences[1]; Assert.NotEqual(left.OccurrenceId, right.OccurrenceId);
        Assert.Equal(left.Required, right.Required); Assert.Equal(2, right.EffectiveMaterials.Length);
        Assert.Equal(f.Bom.Body.Occurrences[1].Provided!.Select(x => x.Item), right.EffectiveMaterials.Select(x => x.Item));
        Assert.Equal(2, (await f.Owner.WhereUsedAsync(left.Required.Item)).Length);
        Assert.Equal(right.OccurrenceId, Assert.Single(await f.Owner.WhereUsedAsync(right.EffectiveMaterials[1].Item)).OccurrenceId);
        Assert.Equal(409, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Owner.DecideMaterialsAsync(command with { Reason = "其他决定" }))).Status);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0509_only_qualified_new_work_orders_adopt_successor_and_old_pin_remains_exact()
    {
        await using var h = await Seed(); var f = await MaterialSetup(h);
        var owner = f.Owner;
        var first = MaterialDecision(f.Bom, await MaterialOrder(h, f.ProductCode));
        Assert.Equal("BOM_MATERIAL_APPROVAL_REQUIRED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.DecideMaterialsAsync(first))).Message);
        await owner.DecideMaterialsAsync(MaterialDecision(f.Bom));
        var receipt = await owner.DecideMaterialsAsync(first);
        var fixedBefore = await owner.WorkOrderMaterialsAsync(first.WorkOrderId!.Value);
        var lines = f.Bom.Body.Occurrences.ToArray();
        lines[1] = lines[1] with { Quantity = "3.000000000000000001" };
        var edit = BomRevise(f.Bom) with { Body = f.Bom.Body with { Occurrences = lines } };
        await owner.CommandAsync(edit); var next = await owner.ReadAsync(f.Bom.Reference.Id);
        Assert.Equal(lines[0], next.Body.Occurrences[0]);
        Assert.Equal(lines[1].OccurrenceId, next.Body.Occurrences[1].OccurrenceId);
        Assert.Equal("3.000000000000000001", next.Body.Occurrences[1].Quantity);
        Assert.Equal(f.Bom.OriginalJson, (await owner.ReadAsync(f.Bom.Reference.Id, "1")).OriginalJson);
        Assert.Equal("BOM_MATERIAL_SCOPE_CONFLICT", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.DecideMaterialsAsync(MaterialDecision(next)))).Message);
        await owner.DecideMaterialsAsync(MaterialDecision(next) with { Replaces = [f.Bom.Reference] });
        var second = await MaterialOrder(h, f.ProductCode);
        Assert.Equal("BOM_MATERIAL_SUCCESSOR_APPLIES", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.DecideMaterialsAsync(MaterialDecision(f.Bom, second)))).Message);
        await owner.DecideMaterialsAsync(MaterialDecision(next, second));
        Assert.Equal("2", (await owner.WorkOrderMaterialsAsync(second))!.Approval.Bom.Version);
        Assert.Equal(receipt, await owner.DecideMaterialsAsync(first));
        Assert.Equal(JsonSerializer.Serialize(fixedBefore), JsonSerializer.Serialize(await owner.WorkOrderMaterialsAsync(first.WorkOrderId.Value)));
        Assert.Equal("BOM_WORK_ORDER_ALREADY_FIXED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.DecideMaterialsAsync(MaterialDecision(next, first.WorkOrderId)))).Message);
        foreach (var denied in new[] { MaterialDecision(next, await MaterialOrder(h, f.ProductCode, "C2")),
            MaterialDecision(next, await MaterialOrder(h, f.ProductCode, site: "B2")),
            MaterialDecision(next, await MaterialOrder(h, f.ProductCode)) with { Options = [] } })
        {
            Assert.Equal("BOM_MATERIAL_OUT_OF_SCOPE", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.DecideMaterialsAsync(denied))).Message);
            Assert.Null(await owner.WorkOrderMaterialsAsync(denied.WorkOrderId!.Value));
        }
        var wrongProduct = MaterialDecision(next, await MaterialOrder(h, "其他产品"));
        Assert.Equal("BOM_WORK_ORDER_PRODUCT_MISMATCH", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.DecideMaterialsAsync(wrongProduct))).Message);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0509_future_window_keeps_old_eligible_and_concurrent_pins_choose_one_original()
    {
        await using var h = await Seed(); var f = await MaterialSetup(h);
        await f.Owner.DecideMaterialsAsync(MaterialDecision(f.Bom));
        var futureScope = f.Bom.Body.MaterialScope! with { ValidFrom = "2098-01-01T00:00:00Z" };
        await f.Owner.CommandAsync(BomRevise(f.Bom) with { Body = f.Bom.Body with { MaterialScope = futureScope } });
        var future = await f.Owner.ReadAsync(f.Bom.Reference.Id);
        await f.Owner.DecideMaterialsAsync(MaterialDecision(future) with { Replaces = [f.Bom.Reference] });
        var order = await MaterialOrder(h, f.ProductCode);
        Assert.Equal("BOM_MATERIAL_OUT_OF_SCOPE", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => f.Owner.DecideMaterialsAsync(MaterialDecision(future, order)))).Message);
        await using var db = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        var peerAuthority = BomAuthority(h, db);
        var peer = new EngineeringBomOwnerV1(db, peerAuthority, catalogue: new OperationalCatalogueEvidenceAdapter(db, peerAuthority, "MAIN_NATIVE_V1"));
        async Task<Guid?> Pin(EngineeringBomOwnerV1 writer)
        {
            var command = MaterialDecision(f.Bom, order);
            try { return (await writer.DecideMaterialsAsync(command)).OperationId; }
            catch (OrderPriceCorrectionException e) when (e.Message == "BOM_WORK_ORDER_ALREADY_FIXED") { return null; }
        }
        var results = await Task.WhenAll(Pin(f.Owner), Pin(peer));
        var winner = Assert.Single(results, id => id.HasValue);
        var pin = (await f.Owner.WorkOrderMaterialsAsync(order))!;
        Assert.Equal(winner, pin.OperationId); Assert.Equal(f.Bom.Reference, pin.Approval.Bom);
        await Assert.ThrowsAsync<PostgresException>(() => h.Db.Database.ExecuteSqlInterpolatedAsync(
            $"DELETE FROM cp6_engineering_bom_v1.work_order_material_refs WHERE tenant_id={h.Tenant} AND work_order_id={order}"));
        await Assert.ThrowsAsync<PostgresException>(() => h.Db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE cp6_engineering_bom_v1.material_approvals SET digest=digest WHERE tenant_id={h.Tenant}"));
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0509_unit_successor_blocks_new_use_and_keeps_pinned_binding_ratio_and_original()
    {
        await using var h = await Seed(); var f = await MaterialSetup(h);
        await f.Owner.DecideMaterialsAsync(MaterialDecision(f.Bom));
        var order = await MaterialOrder(h, f.ProductCode);
        var receipt = await f.Owner.DecideMaterialsAsync(MaterialDecision(f.Bom, order));
        var before = await f.Owner.WorkOrderMaterialsAsync(order);
        var unit = await Units(h).ReadAsync(f.Bom.Body.Occurrences[0].UnitRef!.Id, null);
        await Units(h).CommandAsync(Revise(unit, unit.Profile with { Name = "换算单位后继", Numerator = "20" }));
        var next = MaterialDecision(f.Bom, await MaterialOrder(h, f.ProductCode));
        Assert.Equal(412, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Owner.DecideMaterialsAsync(next))).Status);
        Assert.Null(await f.Owner.WorkOrderMaterialsAsync(next.WorkOrderId!.Value));
        Assert.Equal(JsonSerializer.Serialize(before), JsonSerializer.Serialize(await f.Owner.WorkOrderMaterialsAsync(order)));
        Assert.Equal(receipt, (await f.Owner.OperationAsync(receipt.OperationId, false)).Result);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0509_unknown_conversion_and_unreviewed_substitution_never_create_approval()
    {
        await using var h = await Seed(); var f = await MaterialSetup(h);
        var decision = MaterialDecision(f.Bom);
        Assert.Equal("BOM_CONVERSION_UNKNOWN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Boms(h).DecideMaterialsAsync(decision))).Message);
        var incompatible = await MakeUnit(Units(h), BaseUnit("米", "LENGTH", 18));
        var rows = f.Bom.Body.Occurrences.ToArray();
        rows[0] = rows[0] with { UnitRef = incompatible.Reference };
        await f.Owner.CommandAsync(BomRevise(f.Bom) with { Body = f.Bom.Body with { Occurrences = rows } });
        var changed = await f.Owner.ReadAsync(f.Bom.Reference.Id);
        Assert.Equal("BOM_CONVERSION_UNKNOWN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Owner.DecideMaterialsAsync(MaterialDecision(changed)))).Message);
        rows[0] = f.Bom.Body.Occurrences[0] with { SubstitutionRequirement = "尚待提出完整替代" };
        await f.Owner.CommandAsync(BomRevise(changed) with { Body = changed.Body with { Occurrences = rows } });
        var proposed = await f.Owner.ReadAsync(changed.Reference.Id);
        Assert.Equal("BOM_MATERIAL_INPUT_INCOMPLETE", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Owner.DecideMaterialsAsync(MaterialDecision(proposed)))).Message);
        Assert.Null(await f.Owner.MaterialApprovalAsync(proposed.Reference.Id, proposed.Reference.Version));
        Assert.Equal(412, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Owner.DecideMaterialsAsync(decision))).Status);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0509_forward_migration_preserves_original_bytes_command_grants_and_no_historical_approval()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261128100000_RequirementImpactDispatchV1");
        await using var h = await SeedForDatabase(database);
        var parent = await BomParent(h); var owner = Boms(h); var command = BomCreate(parent);
        await GrantProductIdentity(h); await EngineeringAction(h, "space-site", "query");
        await EngineeringAction(h, "erp-product", "confirm-engineering");
        var candidate = await MappingCandidate(h, await Engineering(h).ReadAsync(parent.Draft.ProductRef!.Id, null), "BOM");
        var draft = await MakeMapping(h, candidate);
        await EngineeringMappings(h).CommandAsync(MappingAction(draft, "CONFIRM"));
        var mapping = await EngineeringMappings(h).ReadAsync(draft.Reference.Id, null);
        var code = await h.Db.ProductMasters.Where(x => x.Id == candidate.BusinessRef!.Id).Select(x => x.ProductCd).SingleAsync();
        var row = new CP6.Entity.DomainModels.Erp.ProductMaterial { ProductCd = code, ProcessCd = "CUT", MaterialCd = "RAW",
            UnitUsage = 1234567890123.12345678m, UsageUnit = "kg", UsageType = 2 };
        h.Db.ProductMaterials.Add(row); await h.Db.SaveChangesAsync(); h.Db.ChangeTracker.Clear();
        var legacy = await owner.LegacyPreviewAsync(mapping.Reference);
        command = command with { Body = command.Body with { SiteRef = candidate.SiteRef, Occurrences = legacy.SuggestedOccurrences },
            LegacyMappingRef = mapping.Reference, LegacyDigest = legacy.Digest };
        var receipt = await owner.CommandAsync(command); var before = await owner.ReadAsync(command.BomId);
        var grants = await h.Db.Sys_RoleActions.OrderBy(x => x.Id).Select(x => x.Id).ToArrayAsync();
        await h.Db.GetService<IMigrator>().MigrateAsync();
        Assert.Equal(before.OriginalJson, (await owner.ReadAsync(command.BomId)).OriginalJson);
        Assert.DoesNotContain("materialScope", before.OriginalJson);
        Assert.Equal(legacy.Digest, before.Legacy!.Digest);
        Assert.Equal(row.Id, Assert.Single(before.Body.Occurrences).OccurrenceId);
        Assert.Equal(1234567890123.12345678m, (await h.Db.ProductMaterials.SingleAsync(x => x.Id == row.Id)).UnitUsage);
        h.Db.ChangeTracker.Clear();
        Assert.Equal(receipt, await owner.CommandAsync(command));
        Assert.Equal(grants, await h.Db.Sys_RoleActions.OrderBy(x => x.Id).Select(x => x.Id).ToArrayAsync());
        Assert.Null(await owner.MaterialApprovalAsync(command.BomId, "1"));
        var menu = await h.Db.Sys_Menus.SingleAsync(x => x.MenuKey == "plm-engineering-bom");
        await h.Db.Sys_RoleActions.Where(x => x.MenuId == menu.MenuId && x.ActionCode == "query").ExecuteDeleteAsync();
        Assert.Equal(403, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.OperationAsync(command.OperationId, false))).Status);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0509_http_professional_approval_work_order_action_and_revoked_original_disclosure()
    {
        await using var h = await Seed(); var f = await MaterialSetup(h);
        var command = MaterialDecision(f.Bom);
        var ruleMenu = await h.Db.Sys_Menus.SingleAsync(x => x.MenuKey == "plm-configuration-rule");
        await h.Db.Sys_RoleActions.Where(x => x.MenuId == ruleMenu.MenuId && x.ActionCode == "approve").ExecuteDeleteAsync();
        Assert.Equal(403, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Owner.DecideMaterialsAsync(command))).Status);
        Assert.Null(await f.Owner.MaterialApprovalAsync(f.Bom.Reference.Id, "1"));
        await EngineeringAction(h, "plm-configuration-rule", "approve");
        await using var host = await StartCatalogue(h);
        var cookies = await Login(host, h);
        const string root = "api/engineering-bom/owner-v1/";
        async Task<HttpStatusCode> Send(HttpMethod verb, string path, object? input = null)
        {
            using var request = OperationsRequest(cookies, verb, root + path, input);
            using var response = await host.Send(request);
            if (response.IsSuccessStatusCode) Assert.True(response.Headers.CacheControl?.NoStore);
            return response.StatusCode;
        }
        Assert.Equal(HttpStatusCode.OK, await Send(HttpMethod.Post, "material-decisions", command));
        var order = await MaterialOrder(h, f.ProductCode);
        var pin = MaterialDecision(f.Bom, order);
        Assert.Equal(HttpStatusCode.OK, await Send(HttpMethod.Post, "material-decisions", pin));
        Assert.Equal(HttpStatusCode.OK, await Send(HttpMethod.Get, $"work-orders/{order}/materials"));
        var unitMenu = await h.Db.Sys_Menus.SingleAsync(x => x.MenuKey == "erp-uom-profile");
        await h.Db.Sys_RoleActions.Where(x => x.MenuId == unitMenu.MenuId && x.ActionCode == "query").ExecuteDeleteAsync();
        foreach (var path in new[] { $"work-orders/{order}/materials", $"{f.Bom.Reference.Id}/material-approval?version=1",
            $"operations/{pin.OperationId}", $"{f.Bom.Reference.Id}/diff?before=1&after=1", $"{f.Bom.Reference.Id}?version=1" })
            Assert.Equal(HttpStatusCode.Forbidden, await Send(HttpMethod.Get, path));
        Assert.Equal(HttpStatusCode.Forbidden, await Send(HttpMethod.Post, "material-decisions", pin));
        Assert.Equal(HttpStatusCode.Forbidden, await Send(HttpMethod.Post, "material-decisions", pin with { Reason = "不同原输入" }));
        await using var foreign = await Seed();
        await EngineeringAction(foreign, "plm-engineering-bom", "query"); await EngineeringAction(foreign, "mes-work-order", "query");
        Assert.Equal(403, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Boms(foreign).WorkOrderMaterialsAsync(order))).Status);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0509_serialization_failure_after_write_retries_entire_decision_and_original_key_once()
    {
        var hook = new CommandHook(); await using var h = await Seed(hook); var f = await MaterialSetup(h);
        var command = MaterialDecision(f.Bom); var interrupted = false;
        hook.Before = async query =>
        {
            if (interrupted || !query.CommandText.Contains("WITH field_subject", StringComparison.Ordinal)) return;
            await using var probe = query.Connection!.CreateCommand(); probe.Transaction = query.Transaction;
            probe.CommandText = "SELECT EXISTS (SELECT FROM cp6_engineering_bom_v1.material_approvals WHERE operation_id=@id)";
            var id = probe.CreateParameter(); id.ParameterName = "id"; id.Value = command.OperationId; probe.Parameters.Add(id);
            if (!Equals(await probe.ExecuteScalarAsync(), true)) return;
            interrupted = true;
            probe.CommandText = "DO $$ BEGIN RAISE EXCEPTION 'SIMULATED' USING ERRCODE='40001'; END $$";
            await probe.ExecuteNonQueryAsync();
        };
        var receipt = await f.Owner.DecideMaterialsAsync(command);
        Assert.True(interrupted);
        Assert.Equal(receipt, await f.Owner.DecideMaterialsAsync(command));
        Assert.Equal(command.OperationId, (await f.Owner.MaterialApprovalAsync(f.Bom.Reference.Id, "1"))!.OperationId);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0509_purchased_BOM_exception_is_pinned_to_approved_category_policy()
    {
        await using var h = await Seed(); var f = await CheckSetup(h);
        var checks = Checks(h, f.Files);
        var result = await checks.CheckAsync(f.Command);
        var saved = await checks.ReadAsync(result.CheckRunId);
        foreach (var kind in new[] { "EBOM", "MBOM" })
        {
            var item = Assert.Single(saved.Original.Items, x => x.Path == "composition/" + kind);
            Assert.Equal("NOT_APPLICABLE", item.State); Assert.Equal(f.Policy.Reference, item.Source);
            Assert.False(string.IsNullOrWhiteSpace(item.Reason));
        }
        Assert.DoesNotContain(saved.Original.Sources, x => x.Reference.Owner == EngineeringBomValuesV1.Owner);
    }

    [Fact]
    public void Wp0509_effective_time_is_half_open_and_options_use_exact_typed_values()
    {
        var at = DateTimeOffset.Parse("2026-11-28T12:00:00+08:00");
        var scope = new BomMaterialScopeV1(null!, null!, null!, "S1", "C1", "2026-11-28T11:00:00+08:00",
            "2026-11-28T12:00:00+08:00", ValidOptions());
        var work = new WorkOrder { BaseCd = "S1", CustomerCd = "C1" };
        Assert.True(EngineeringBomOwnerV1.Matches(scope, work, ValidOptions().Reverse().ToArray(), at.AddTicks(-1)));
        Assert.False(EngineeringBomOwnerV1.Matches(scope, work, ValidOptions(), at));
        Assert.True(EngineeringBomOwnerV1.Matches(scope with { ValidFrom = scope.ValidTo, ValidTo = "2026-11-29T00:00:00Z" }, work, ValidOptions(), at));
        Assert.False(EngineeringBomOwnerV1.Matches(scope, work, [], at.AddTicks(-1)));
    }
}
