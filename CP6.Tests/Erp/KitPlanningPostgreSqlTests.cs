using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Core.Services.Wms.Transfer;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [Fact]
    public void KitPlan_basis_converts_box_before_scaling_and_rejects_rounding_or_other_geometry()
    {
        var recipe = SimulatedKit.RecipeFor(null);
        var box = SimulatedKit.Box(recipe);
        var amounts = KitCompositionV1.Quantities(recipe, box, "1");
        Assert.Equal("10", amounts.Kit);
        Assert.Equal("20", Assert.Single(amounts.Components).Value);
        foreach (var invalid in new[] { "", "1.000000001", "-1", "0", "10000000000000", "1e2", " 2", "0.01" })
            Assert.Throws<OrderPriceCorrectionException>(() => KitCompositionV1.Quantities(recipe, box, invalid));
        var material = recipe.Inputs.Single();
        foreach (var bad in new[] {
            recipe with { Inputs = [] }, recipe with { Inputs = [material, material] },
            recipe with { Inputs = [material with { Quantity = "0" }] },
            recipe with { Inputs = [material with { Item = recipe.Output.Item }] },
            recipe with { Output = recipe.Output with { Quantity = "-1" } },
            recipe with { Output = recipe.Output with { Denominator = "3" } },
            recipe with { Output = recipe.Output with { DenominatorUnit = new(box.Reference, box.Profile with { DimensionKey = "OTHER" }) } },
            recipe with { Output = recipe.Output with { InputOccurrences = [] } },
            recipe with { TechnicalOperations = [] }, recipe with { ReleaseRequirements = [] },
            recipe with { Activity = "OTHER" }, recipe with { Purpose = "TRIAL" },
            recipe with { Inputs = [material with { Item = material.Item with { Profile = "OTHER" } }] },
            recipe with { Output = recipe.Output with { Item = recipe.Output.Item with { Profile = "ROLL" } } }
        }) Assert.Throws<OrderPriceCorrectionException>(() => KitCompositionV1.Validate(bad));
    }

    // 仅模拟带料冻结工程的专业输入。库存实物、用途切点、授权、计划、原件和提交均走 Main。
    private sealed class SimulatedKit(KitRecipeV1 recipe) : IKitEngineeringV1
    {
        internal KitRecipeV1 Value = recipe;
        internal bool Visible = true;
        internal bool CurrentSource = true;
        internal int Reads;
        internal Action? AtFinal;
        internal static EngineeringSourceRefV1 Source(string owner) =>
            new(owner, Guid.NewGuid(), "1", KitCompositionV1.Hash(Guid.NewGuid()));
        internal static KitUnitV1 Box(KitRecipeV1 basis)
        {
            var unit = basis.Output.Item.Base;
            return new(unit.Reference with { Id = Guid.NewGuid(), Digest = KitCompositionV1.Hash("BOX") },
                BaseUnit("BOX", "COUNT", 0) with { Mode = "RATIO", BaseRef = unit.Reference, Numerator = "10" });
        }
        internal static KitRecipeV1 RecipeFor(ReturnStockDimensionsV1? stock, KitUnitV1? baseUnit = null)
        {
            var baseline = Source(KitCompositionV1.Baseline);
            var ea = baseUnit ?? new KitUnitV1(new(UomProfileValuesV1.Owner, Guid.NewGuid(), "1", KitCompositionV1.Hash("EA")), BaseUnit(scale: 0));
            var owner = stock?.Owner ?? new("SELF", KitCompositionV1.StockRef(Source("SIMULATED-PARTY")));
            var purpose = stock?.OriginPurposeRef ?? new("PRODUCTION", "1");
            KitItemV1 Item(bool output) => new(Source(EngineeringProductValuesV1.Owner), Source("Main.Quality.Specification.v1"),
                new(InventoryIdentityValuesV1.Owner, Guid.NewGuid(), "1", KitCompositionV1.Hash(Guid.NewGuid())),
                new(EngineeringProductValuesV1.MappingOwner, Guid.NewGuid(), "1", KitCompositionV1.Hash(Guid.NewGuid())),
                output ? "KIT" : "PART", output ? "模拟套件" : "模拟组件",
                !output && stock != null ? stock.ProductRef : KitCompositionV1.StockRef(Source(EngineeringProductValuesV1.BusinessOwner)),
                !output && stock != null ? stock.TechnicalIdentity : new("KNOWN", KitCompositionV1.StockRef(baseline), null),
                owner, purpose, stock?.BaseUomRef ?? new("EA","1"), stock?.PrecisionPolicyRef ?? new("EXACT","1"), ea);
            var material = Item(false);
            var step = Guid.NewGuid();
            var route = Source(EngineeringRoutingValuesV1.Owner);
            var occurrence = Guid.NewGuid();
            var site = Source(EngineeringProductValuesV1.SiteOwner);
            return new(Guid.NewGuid(), ScopeEnvironment, "DEMO", baseline, KitCompositionV1.Hash("模拟技术清单"),
                Source(EngineeringRevisionValuesV1.RevisionOwner), Source(EngineeringRevisionValuesV1.ConfigurationOwner),
                site with { Id = stock?.SiteId ?? site.Id }, Source(EngineeringOutputRelationsValuesV1.Owner),
                KitCompositionV1.Hash("模拟发生绑定"), Source(EngineeringManufacturingValuesV1.Owner), Source(EngineeringBomValuesV1.Owner),
                route, new(Guid.NewGuid(), Item(true), "1", ea, step, [occurrence], "2", ea, "2 A = 1 K"),
                [new(occurrence, material, "2", ea, [step], material.Engineering, null)], "PRODUCTION", "MANUFACTURE",
                [new(route, step, Source(ControlledDocumentValuesV1.Owner), [])], ReleaseUsePolicy.Required("PRODUCTION"));
        }
        internal KitDefinitionV1 Definition => new("K", "模拟成套", Value.Baseline, Value.Output.Item.Catalogue,
            Value.Inputs.Select(x => x.Item.Catalogue).ToArray(), []);
        public Task DiscloseOption(OperationsAccessV1 reader, InventoryIdentityRefV1 reference, CancellationToken ct) =>
            throw new NotSupportedException();
        public Task Disclose(OperationsAccessV1 reader, KitRecipeV1 original, CancellationToken ct) =>
            Visible ? Task.CompletedTask : throw KitCompositionV1.Hidden();
        public Task<KitRecipeV1> Current(OperationsAccessV1 reader, KitDefinitionV1 selection, CancellationToken ct)
        {
            Reads++;
            if (!Visible) throw KitCompositionV1.Hidden();
            if (!CurrentSource || selection.Baseline != Value.Baseline) throw KitCompositionV1.Fail("KIT_SOURCE_CHANGED", 412);
            if (AtFinal != null) reader.AtCommit(_ => { AtFinal(); return Task.CompletedTask; });
            return Task.FromResult(Value);
        }
    }

    private static KitCommandV1 KitStep(KitOriginalV1 prior, string action) =>
        new(Guid.NewGuid(), prior.Result.ObjectId, action, prior.Result.Reference, "核实套件计划");
    private static KitCommandV1 KitDefine(SimulatedKit source) =>
        new(Guid.NewGuid(), Guid.NewGuid(), "DEFINE", null, "隔离模拟来源", source.Definition);

    private static async Task<OperationsOwnerV1> KitGrants(Harness h)
    {
        foreach (var action in new[] { "query", "add", "edit", "prepare", "approve", "cancel" })
            await EngineeringAction(h, "wms-kitting", action);
        if (!await h.Db.Sys_RoleDataScopes.AnyAsync(x => x.ResourceKey == "wms-kitting" && x.RoleId == 72))
            h.Db.Sys_RoleDataScopes.Add(new() { RoleId = 72, ResourceKey = "wms-kitting", ScopeType = 5 });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        var catalog = new AuthorizationCatalogStoreV1();
        catalog.RegisterScope("wms-kitting", "套件", [1, 2, 3, 4, 5], 1);
        catalog.RegisterFields("wms-kitting", new[] { "KitName", "ComponentName", "OperatorCd", "Remarks", "ExecutedTxnNos" }
            .Select(x => new FieldRegistry.Field(x, x)));
        catalog.RegisterScope("wms-stock", "库存", [1, 2, 3, 4, 5], 1);
        catalog.RegisterFields("wms-stock", [new("UnitPrice", "单价")]);
        catalog.RegisterScope("uom-profile", "基本单位", [1, 2, 3, 4, 5], 5);
        catalog.RegisterFields("uom-profile", []);
        catalog.RegisterScope("plm-engineering-baseline", "工程基线", [1, 2, 3, 4, 5], 5);
        catalog.RegisterFields("plm-engineering-baseline", []);
        catalog.Seal();
        return new(h.Db, new OperationsHttp { HttpContext = h.Http }, _ => Task.FromResult(h.User), catalog.Capture);
    }

    [CurrentPermissionPostgresFact]
    public async Task KitPlan_two_native_roots_frozen_history_stale_inputs_and_zero_effects()
    {
        await using var h = await Seed();
        var f = await PhysicalReturnSetup(h, originalRoot: false, quantity: 20m);
        var app = f.Approval.Application.ApplicationId;
        var context = await f.Owner.PhysicalReturnContextAsync(app);
        var first = PhysicalInput(context, "0", "12");
        var second = PhysicalInput(context, "12", "20").ReceiptLines[0];
        var registered = await f.Owner.RegisterPhysicalReturnAsync(app, Guid.NewGuid(), first with { ReceiptLines = [first.ReceiptLines[0], second] });
        var prepared = await f.Owner.PreparePhysicalReturnAsync(app, registered.Work.WorkId, Guid.NewGuid(), PhysicalAction(registered));
        await f.Owner.CommitPhysicalReturnAsync(app, registered.Work.WorkId, Guid.NewGuid(), PhysicalAction(prepared));
        var pool = await h.Db.Stocks.AsNoTracking().SingleAsync(s => s.LocationCd == "RMA-Q");
        h.Db.Locations.Add(new() { WarehouseCd = pool.WarehouseCd, LocationCd = "KIT-OUT", AreaCd = "B", LocationName = "模拟成套输出位" });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        var location = await h.Db.Locations.Where(x => x.LocationCd == "KIT-OUT").Select(x => x.Id).SingleAsync();
        var warehouse = await h.Db.Warehouses.Where(x => x.WarehouseCd == pool.WarehouseCd).Select(x => x.Id).SingleAsync();
        var before = await h.Db.StockTransactions.CountAsync();
        Task<long> Used() => h.Db.Database.SqlQuery<long>($"""
            SELECT (SELECT count(*) FROM cp6_main_owner_v1.release_reservation_shares WHERE tenant_id={h.Tenant})
              + (SELECT count(*) FROM cp6_main_owner_v1.deviation_claim_originals WHERE tenant_id={h.Tenant})
              + (SELECT count(*) FROM cp6_main_owner_v1.deviation_claim_shares WHERE tenant_id={h.Tenant}) AS "Value"
            """).SingleAsync();
        Assert.Equal(0L, await Used());
        await RegisterScope(h);
        // 实物入库夹具已建立并绑定 EA，必须沿用这份原件。
        var ea = Assert.Single(await Units(h).ListAsync("EA"), x => x.Profile.Code == "EA");
        var box = await MakeUnit(Units(h), BaseUnit("BOX", "COUNT", 0) with
            { Mode = "RATIO", BaseRef = ea.Reference, Numerator = "10" });
        var grant = await KitGrants(h);
        var controls = new StockCutRestrictionFixture(Guid.NewGuid()) { QualitySpans = [] };
        var source = new SimulatedKit(SimulatedKit.RecipeFor(f.Case.Dimensions, new(ea.Reference, ea.Profile)) with { TenantId = h.Tenant });
        var owner = new KitPlanningOwnerV1(h.Db, grant, ScopeFence(h), new("DEMO"),
            new(h.Db, grant, null, controls), new TransferRequestOptionsV1 { WarehouseSites = [new(warehouse, source.Value.Site.Id)] }, source);
        var draft = await owner.CommandAsync(KitDefine(source));
        var active = await owner.CommandAsync(KitStep(draft, "ACTIVATE"));
        var select = new KitSelectionV1(Guid.NewGuid(), active.Result.Reference, "ASSEMBLE", null, [pool.Id]);
        var absent = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            owner.SelectAsync(select with { Direction = "DISASSEMBLE" }));
        Assert.Equal("KIT_COMPOSITION_REQUIRED", absent.Message);
        var cut = await owner.SelectAsync(select);
        Assert.Equal(2, cut.Ranges.Select(x => x.Root.RootId).Distinct().Count());
        Assert.Equal("CONSUME", controls.LastRequest!.Action);
        Assert.Equal(KitCompositionV1.StockRef(source.Value.Baseline), controls.LastRequest.TechnicalRequirementRef);
        var picks = cut.Ranges.Select(x => new KitPickV1(x.OccurrenceId, x.PoolId, x.Root.RootId, x.From, x.To)).ToArray();
        var order = new KitOrderV1(active.Result.Reference, "ASSEMBLE", "1", box.Reference, location, null, picks, cut.Manifest.ContentDigest);
        var cmd = new KitCommandV1(Guid.NewGuid(), select.OrderId, "CREATE", null, "组装一箱", Order: order);
        var incorrect = order with { Unit = box.Reference with { Digest = KitCompositionV1.Hash("错误换算") } };
        Assert.Equal("UOM_PROFILE_CHANGED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            owner.PreviewAsync(cmd with { Order = incorrect }))).Message);
        var duplicate = cmd with { Order = order with { Picks = [picks[0], picks[0]] } };
        Assert.Equal("KIT_RANGE_OVERLAP", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.CommandAsync(duplicate))).Message);
        var shortSecond = cmd with { Order = order with { Picks = [picks[0], picks[1] with { To = "1" }] } };
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.CommandAsync(shortSecond));
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.OriginalAsync(cmd.OperationId));
        var preview = await owner.PreviewAsync(cmd);
        Assert.Equal("10", preview.KitBaseQuantity);
        Assert.Equal(new[] { "8", "12" }, preview.Inputs.OrderBy(x => x.Quantity.Length).Select(x => x.Quantity));
        Assert.Equal(source.Value.Output.Item, Assert.Single(preview.Outputs).Item);
        Assert.Equal("10", preview.Outputs[0].BaseQuantity);
        var created = await owner.CommandAsync(cmd);
        var freeze = KitStep(created, "PREPARE");
        controls.Sequence++;
        Assert.Equal("KIT_STOCK_CHANGED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.CommandAsync(freeze))).Message);
        controls.Sequence--;
        controls.Complete = false;
        Assert.Equal("KIT_STOCK_COVERAGE_UNKNOWN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.CommandAsync(freeze))).Message);
        controls.Complete = true;
        source.CurrentSource = false;
        Assert.Equal(412, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.CommandAsync(freeze))).Status);
        source.CurrentSource = true;
        var frozen = await owner.CommandAsync(freeze);
        var approved = await owner.CommandAsync(KitStep(frozen, "APPROVE"));
        Assert.Equal("APPROVED", approved.Result.State);
        Assert.Equal("NO_QUANTITY_EFFECT", approved.Result.Effect);
        Assert.Equal(approved.Result, (await owner.CommandAsync(approved.Command)).Result);
        Assert.Equal(412, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            owner.CommandAsync(approved.Command with { OperationId = Guid.NewGuid() }))).Status);
        var plan = (await owner.ReadAsync(select.OrderId)).Snapshot.Plan!;
        Assert.Equal(preview.Instruction, plan.Instruction);
        Assert.Equal("NEVER_SENT", plan.Dispatch);
        var previous = source.Value;
        var successor = SimulatedKit.Source(KitCompositionV1.Baseline);
        source.Value = previous with { Baseline = successor, ManifestDigest = KitCompositionV1.Hash("新配方"),
            Output = previous.Output with { Denominator = "3", QuantityBasis = "3 A = 1 K",
                Item = previous.Output.Item with { Technical = new("KNOWN", KitCompositionV1.StockRef(successor), null) } },
            Inputs = [previous.Inputs[0] with { Quantity = "3" }] };
        var revision = await owner.CommandAsync(KitStep(active, "REVISE") with { Definition = source.Definition });
        await owner.CommandAsync(KitStep(revision, "ACTIVATE"));
        Assert.Equal("2", (await owner.ReadAsync(select.OrderId)).Snapshot.Recipe.Inputs[0].Quantity);
        Assert.Equal("2", (await owner.ReadAsync(active.Result.ObjectId, active.Result.Reference.Version)).Snapshot.Recipe.Inputs[0].Quantity);
        Assert.Equal(412, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.SelectAsync(select))).Status);
        var cancelled = await owner.CommandAsync(KitStep(approved, "CANCEL"));
        Assert.Equal("CANCELLED", cancelled.Result.State);
        Assert.Equal("APPROVED", (await owner.OriginalAsync(approved.Result.OperationId)).Result.State);
        Assert.Equal(before, await h.Db.StockTransactions.CountAsync());
        Assert.Equal(0L, await Used());
        Assert.Equal(20m, await h.Db.Stocks.Where(x => x.Id == pool.Id).Select(x => x.PhysicalQty).SingleAsync());
        var missing = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.ReadAsync(select.OrderId, "900"));
        controls.Disclose = false;
        var hidden = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.OriginalAsync(approved.Result.OperationId));
        Assert.Equal(await StockOwnerErrorBody(missing), await StockOwnerErrorBody(hidden));
        controls.Disclose = true;
        await RevokePhysicalGrant(h, "erp-uom-profile", "query");
        Assert.Equal(await StockOwnerErrorBody(missing), await StockOwnerErrorBody(
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.OriginalAsync(approved.Result.OperationId))));
        await EngineeringAction(h, "erp-uom-profile", "query");
        Assert.Equal(approved.Result, (await owner.OriginalAsync(approved.Result.OperationId)).Result);
        await h.Db.WmsRoleScopes.ExecuteUpdateAsync(s => s.SetProperty(x => x.AreaCd, "B"));
        Assert.Equal(active.Result.Reference, (await owner.ReadAsync(active.Result.ObjectId, active.Result.Reference.Version)).Reference);
        Assert.Equal(await StockOwnerErrorBody(missing), await StockOwnerErrorBody(
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.ReadAsync(select.OrderId))));
    }


    [CurrentPermissionPostgresFact]
    public async Task KitPlan_query_gate_recovery_unknown_commit_retry_and_final_recheck()
    {
        var hook = new CommandHook();
        var commit = new CommitFault();
        await using var h = await Seed(hook, commit);
        var auth = await GrantKit(h);
        await SeedKit(h);
        await RegisterScope(h);
        await EngineeringAction(h, "wms-kitting", "approve");
        var source = new SimulatedKit(SimulatedKit.RecipeFor(null) with { TenantId = h.Tenant });
        var warehouseId = await h.Db.Warehouses.Select(x => x.Id).SingleAsync();
        var sites = new TransferRequestOptionsV1 { WarehouseSites = [new(warehouseId, source.Value.Site.Id)] };
        var owner = new KitPlanningOwnerV1(h.Db, auth, ScopeFence(h), new("DEMO"), new(h.Db, auth),
            sites, source);
        var cmd = KitDefine(source);
        async Task<byte[]> Denied(Func<Task> operation) =>
            await StockOwnerErrorBody(await Assert.ThrowsAsync<OrderPriceCorrectionException>(operation));
        var missing = await Denied(() => owner.OriginalAsync(cmd.OperationId));
        Assert.Equal(missing, await Denied(() => owner.ReadAsync(cmd.ObjectId)));
        var bad = cmd with { Definition = source.Definition with { Baseline = source.Value.Baseline with { Owner = "OTHER" } } };
        Assert.Equal("KIT_SOURCE_INVALID", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.CommandAsync(bad))).Message);
        var original = source.Value;
        source.AtFinal = () => source.CurrentSource = false;
        Assert.Equal("KIT_SOURCE_CHANGED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.CommandAsync(cmd))).Message);
        source.AtFinal = null;
        source.CurrentSource = true;
        Assert.Equal(missing, await Denied(() => owner.OriginalAsync(cmd.OperationId)));
        var attempts = 0;
        hook.Before = async query =>
        {
            if (!query.CommandText.Contains("FROM cp6_kit_plan_v1.versions", StringComparison.Ordinal) ||
                !query.CommandText.Contains("writer_xid=pg_current_xact_id_if_assigned()", StringComparison.Ordinal) || ++attempts != 1) return;
            await using var abort = query.Connection!.CreateCommand();
            abort.Transaction = query.Transaction;
            abort.CommandText = "DO $$ BEGIN RAISE EXCEPTION '模拟中止' USING ERRCODE='40001'; END $$";
            await abort.ExecuteNonQueryAsync();
        };
        var draft = await owner.CommandAsync(cmd);
        hook.Before = null;
        Assert.Equal(2, attempts);
        var activate = KitStep(draft, "ACTIVATE");
        commit.Armed = true;
        var unknown = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => owner.CommandAsync(activate));
        Assert.Equal("OPERATIONS_OUTCOME_UNKNOWN", unknown.Message);
        Assert.False(commit.Armed);
        var accepted = await owner.OriginalAsync(activate.OperationId);
        Assert.Equal("ACTIVE", accepted.Result.State);
        Assert.Single(await owner.ListAsync());
        Assert.Equal(2, await new KitPlanningStoreV1(h.Db, ScopeEnvironment).Rows.CountAsync());
        await RevokePhysicalGrant(h, "wms-kitting", "approve");
        source.CurrentSource = false;
        Assert.Equal(accepted.Result, (await owner.CommandAsync(activate)).Result);
        Assert.Equal("KIT_COMMAND_CONFLICT", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            owner.CommandAsync(activate with { Reason = "其他意图" }))).Message);
        Assert.Equal(missing, await Denied(() => owner.CommandAsync(KitStep(accepted, "RETIRE"))));
        Assert.Equal(missing, await Denied(() => owner.ReadAsync(accepted.Result.ObjectId, "99")));
        source.Visible = false;
        Assert.Equal(missing, await Denied(() => owner.OriginalAsync(activate.OperationId)));
        Assert.Equal(missing, await Denied(() => owner.CommandAsync(activate with { Reason = "同键异义" })));
        source.Visible = true;
        await using var foreign = await Seed();
        var foreignAuth = await GrantKit(foreign);
        await SeedKit(foreign);
        await RegisterScope(foreign);
        var cross = new KitPlanningOwnerV1(foreign.Db, foreignAuth, ScopeFence(foreign), new("DEMO"),
            new(foreign.Db, foreignAuth), new TransferRequestOptionsV1(), source);
        source.CurrentSource = true;
        Assert.Equal(missing, await Denied(() => cross.OriginalAsync(activate.OperationId)));
        Assert.Equal(missing, await Denied(() => cross.CommandAsync(KitDefine(source))));
        var selected = accepted.Result.Reference;
        var wrongTarget = selected with { Id = Guid.NewGuid() };
        Assert.Equal(412, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            owner.CommandAsync(KitStep(accepted, "REVISE") with { Expected = wrongTarget, Definition = source.Definition }))).Status);
        var json = JsonSerializer.Serialize(KitStep(accepted, "RETIRE"));
        var external = JsonSerializer.Deserialize<KitCommandV1>(json.Replace(selected.Id.ToString(), selected.Id.ToString().ToUpperInvariant()))!;
        Assert.Equal(selected, external.Expected);
        await h.Db.WmsRoleScopes.ExecuteUpdateAsync(s => s.SetProperty(x => x.AreaCd, "OTHER"));
        Assert.Equal(missing, await Denied(() => owner.OriginalAsync(activate.OperationId)));
        await h.Db.WmsRoleScopes.ExecuteUpdateAsync(s => s.SetProperty(x => x.AreaCd, "*"));
        h.Db.Sys_RoleFieldPerms.Add(new() { RoleId = 72, ResourceKey = "wms-kitting", FieldName = "KitName", Access = 3 });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        Assert.Equal(missing, await Denied(() => owner.ReadAsync(selected.Id)));
        await RevokePhysicalGrant(h, "wms-kitting", "query");
        Assert.Equal(missing, await Denied(() => owner.OriginalAsync(activate.OperationId)));
        Assert.Equal(original.Baseline, source.Value.Baseline);
    }

    [CurrentPermissionPostgresFact]
    public async Task KitPlan_staged_versions_and_journal_are_not_originals_even_after_savepoint_release()
    {
        await using var h = await Seed();
        var store = new KitPlanningStoreV1(h.Db, ScopeEnvironment);
        var source = new SimulatedKit(SimulatedKit.RecipeFor(null) with { TenantId = h.Tenant });
        var cmd = KitDefine(source);
        var value = new KitSnapshotV1(h.Tenant, ScopeEnvironment, h.User, null, "DEFINITION", "DRAFT",
            source.Definition, source.Value, null, null);
        async Task Stage()
        {
            var row = await store.Save(cmd, 1, value, default);
            var bytes = MainOwnerOperationJournalV1.Encode(cmd);
            var result = new KitResultV1(cmd.OperationId, cmd.ObjectId, cmd.Action, row.Reference, value.State,
                MainOwnerOperationJournalV1.Digest(bytes));
            await new MainOwnerOperationJournalV1(h.Db).Store(KitCompositionV1.Owner, KitCompositionV1.Owner,
                cmd.OperationId, h.User, bytes, result, [cmd.ObjectId], new { cmd.Reason }, default);
            await store.VerifyWrite(result, h.User, bytes, default);
        }
        async Task Absent() => Assert.Null(await store.Recover(cmd.OperationId, h.User, _ => Task.CompletedTask, default));
        await using (var tx = await h.Db.Database.BeginTransactionAsync())
        {
            await tx.CreateSavepointAsync("kit");
            await Stage();
            await Absent();
            await tx.RollbackToSavepointAsync("kit");
            await Absent();
            await Stage();
            await tx.ReleaseSavepointAsync("kit");
            await Absent();
            await tx.RollbackAsync();
        }
        await Absent();
        await using var observer = server.Context(new CP6.Core.Services.Common.TenantContext { CurrentTenantId = h.Tenant });
        await using (var tx = await h.Db.Database.BeginTransactionAsync())
        {
            await Stage();
            var cut = await observer.Database.SqlQueryRaw<string>("""SELECT pg_current_snapshot()::text AS "Value" """).SingleAsync();
            await tx.CommitAsync();
            Assert.False(await h.Db.Database.SqlQuery<bool>($"""
                SELECT pg_visible_in_snapshot(writer_xid,{cut}::pg_snapshot) AS "Value"
                FROM cp6_kit_plan_v1.versions WHERE tenant_id={h.Tenant} AND operation_id={cmd.OperationId}
                """).SingleAsync());
        }
        await using var read = await h.Db.Database.BeginTransactionAsync();
        Assert.NotNull(await store.Recover(cmd.OperationId, h.User, _ => Task.CompletedTask, default));
    }


    [Fact]
    public void KitPlan_historical_reverse_uses_original_recipe_root_lot_and_exact_technical_dimensions()
    {
        // 隔离的逆算输入，不写入审批、组成结果、库存或原操作表。
        var recipe = SimulatedKit.RecipeFor(null);
        var item = recipe.Output.Item;
        var place = new KitPlaceV1(Guid.NewGuid(), Guid.NewGuid(), "W", "L", recipe.Site.Id);
        var lot = new ReturnStockLotV1("TRACKED", "K1", "K1", null);
        var basis = KitCompositionV1.StockRef(recipe.Baseline);
        var dim = new ReturnStockDimensionsV1(recipe.Site.Id, item.Product, item.Technical, item.Owner,
            item.Purpose, item.StockUnit, item.Precision, lot, null, null);
        var root = new StockSourceRootV1(Guid.NewGuid(), dim, basis, Guid.NewGuid(), "SIMULATED", "kit");
        var poolId = Guid.NewGuid();
        var digest = KitCompositionV1.Hash("模拟逆算");
        var composition = new KitRefV1(KitCompositionV1.Composition, Guid.NewGuid(), "1", digest);
        var definition = new KitRefV1(KitCompositionV1.Owner, Guid.NewGuid(), "1", digest);
        var birth = new KitBirthV1(composition, definition, root.RootId, lot, "0", "10", digest);
        var request = new KitOrderV1(definition, "DISASSEMBLE", "10", item.Base.Reference, place.Id, composition,
            [new(recipe.Output.OccurrenceId, poolId, root.RootId, "0", "10")], digest);
        var cut = new StockSourceManifestV1(Guid.NewGuid(), poolId, [poolId], null, null, "CURRENT", null,
            StockSourcePageV1.Schema, StockSourcePageV1.DigestDomain, DateTimeOffset.UtcNow, [], "COMPLETE", null, 1, 50, digest);
        var order = Guid.NewGuid();
        KitCompositionPlanV1 Reverse(ReturnStockDimensionsV1 dimensions, KitBirthV1? original) =>
            KitCompositionV1.Plan(order, request, recipe, item.Base, place, new(Guid.NewGuid(), cut,
                [new(recipe.Output.OccurrenceId, poolId, place, root with { Dimensions = dimensions }, "0", "10")]), original);
        var plan = Reverse(dim, birth);
        var alternateText = dim with { ProductRef = dim.ProductRef with { Id = Guid.Parse(dim.ProductRef.Id).ToString("N").ToUpperInvariant() } };
        Assert.Equal(plan.Outputs[0].BaseQuantity, Reverse(alternateText, birth).Outputs[0].BaseQuantity);
        Assert.Equal("20", Assert.Single(plan.Outputs).BaseQuantity);
        Assert.Equal(plan.Outputs[0].Lot, Reverse(dim, birth).Outputs[0].Lot);
        Assert.Equal(recipe.Inputs[0].Item, plan.Outputs[0].Item);
        Assert.Throws<OrderPriceCorrectionException>(() => Reverse(dim, null));
        Assert.Throws<OrderPriceCorrectionException>(() => Reverse(dim, birth with { RootId = Guid.NewGuid() }));
        foreach (var wrong in new[] { dim with { Lot = lot with { LotCode = "K2" } },
            dim with { ProductRef = basis }, dim with { TechnicalIdentity = new("KNOWN", basis with { Version = "2" }, null) },
            dim with { SiteId = Guid.NewGuid() }, dim with { BaseUomRef = new("OTHER", "2") },
            dim with { Owner = new("OTHER", basis) }, dim with { OriginPurposeRef = new("OTHER", "1") } })
            Assert.Throws<OrderPriceCorrectionException>(() => Reverse(wrong, birth));
    }

    [Fact]
    public void KitPlan_substitution_requires_exact_adopted_rule_and_use_binding()
    {
        var recipe = SimulatedKit.RecipeFor(null);
        var line = recipe.Inputs[0];
        var id = Guid.NewGuid();
        var material = new SubstitutionMaterialV1(line.Item.Engineering, line.Unit.Reference);
        var consumption = new SubstitutionConsumptionV1(material, "1", "1", "0", "1", "2", "EXACT",
            material.Unit, "2", material.Unit, "1", "1", "1", "1");
        var rule = new SubstitutionCandidateV1(id, recipe.Mbom, Guid.NewGuid(), "MANDATORY", "APPLICABLE", [consumption]);
        var match = new SubstitutionResolutionV1("MATCH", "MANDATORY_RULE",
            SimulatedKit.Source(ConfigurationSubstitutionStoreV1.Owner), id, [rule], [], []);
        var replacement = line with { Required = SimulatedKit.Source(EngineeringProductValuesV1.Owner), Resolution = match };
        void Check(SubstitutionResolutionV1? value) => KitCompositionV1.Validate(recipe with { Inputs = [replacement with { Resolution = value }] });
        Check(match);
        Assert.Throws<OrderPriceCorrectionException>(() => Check(null));
        Assert.Throws<OrderPriceCorrectionException>(() => Check(match with { Status = "UNKNOWN" }));
        Assert.Throws<OrderPriceCorrectionException>(() => Check(match with { SelectedRuleId = Guid.NewGuid() }));
        Assert.Throws<OrderPriceCorrectionException>(() => Check(match with { Candidates = [rule with { BasisApproval = Guid.Empty }] }));
        Assert.Throws<OrderPriceCorrectionException>(() => Check(match with { Catalogue = null }));
        Assert.Throws<OrderPriceCorrectionException>(() => Check(match with { Catalogue = match.Catalogue! with { Owner = "WRONG" } }));
    }


    [CurrentPermissionPostgresFact]
    public async Task KitPlan_production_reader_denies_missing_frozen_original_before_any_plan_or_journal()
    {
        await using var h = await Seed();
        await GrantKit(h);
        await SeedKit(h);
        await RegisterScope(h);
        await EngineeringAction(h, "plm-engineering-baseline", "query");
        var auth = await KitGrants(h);
        var baselines = Baselines(h, new ContentStore());
        var service = new KitPlanningOwnerV1(h.Db, auth, ScopeFence(h), new("DEMO"), new(h.Db, auth),
            Microsoft.Extensions.Options.Options.Create(new TransferRequestOptionsV1()), baselines,
            new(h.Db, auth, ScopeFence(h), new("DEMO"), baselines), Substitutions(h));
        // 请求只带指向不存在原件的准确形状。生产构造函数未注入模拟工程提供者。
        var cmd = KitDefine(new SimulatedKit(SimulatedKit.RecipeFor(null) with { TenantId = h.Tenant }));
        var missing = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => service.CommandAsync(cmd));
        Assert.Equal(404, missing.Status);
        Assert.Equal("RESOURCE_NOT_FOUND", missing.Message);
        Assert.Empty(await new KitPlanningStoreV1(h.Db, ScopeEnvironment).Rows.ToArrayAsync());
        Assert.Equal(0, await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_main_owner_v1.operations
            WHERE tenant_id={h.Tenant} AND owner={KitCompositionV1.Owner}
            """).SingleAsync());
    }

}
