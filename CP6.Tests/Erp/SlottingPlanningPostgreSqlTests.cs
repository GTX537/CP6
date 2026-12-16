using CP6.Core.Services.Erp;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    // 只模拟已经过来源 Owner 核对的频次汇总和观察原件，不从交易行构造发生。
    private static StockRefV1 SlotRef(string id, string owner = "fixture", string version = "1") =>
        new(owner, id, version, "SLOT-TEST/1", "1", StockPlanContractV1.Digest("SLOT-TEST/1", new { owner, id, version }));

    private static SlottingFrequencyV1 SlotRow(string key, long count = 1, string quantity = "1") =>
        new(key, new(SlotRef("product"), SlotRef("technical"), SlotRef("owner"), SlotRef("EA")), count, quantity);

    private static async Task<(SlottingService Service, SlottingInputV1 Input)> SlotFixture(Harness h,
        params SlottingFrequencyV1[] rows)
    {
        var owner = await GrantSlotting(h);
        var warehouse = "S" + h.Tenant.ToString("N")[..8];
        h.Db.Warehouses.Add(new() { WarehouseCd = warehouse, WarehouseName = "测试仓" });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        var scope = new SlottingScopeV1(h.Tenant, Guid.NewGuid(), warehouse);
        var from = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        var cut = new SlottingFrequencyCutV1(scope, from, from.AddDays(1), SlotRef("cut"), SlotRef("occurrence-policy"),
            SlotRef("correction-policy"), "COMPLETE", [.. rows]);
        return (SlottingServiceFor(h, owner), new(scope, Guid.NewGuid(), Guid.NewGuid(), from, from.AddDays(1), cut));
    }

    private static SlottingMoveV1 SlotMove(SlottingInputV1 input, string key = "a", string from = "0", string to = "3")
    {
        var row = input.Cut!.Rows.Single(x => x.LineKey == key);
        var root = SlotRef("7a2a70f5-68b3-45c8-8469-e4f897454ad1", "STOCK");
        var source = new SlottingPlaceV1(input.Scope, SlotRef("source"), SlotRef("reserve-kind"), SlotRef("source-rule"), false);
        var target = new SlottingPlaceV1(input.Scope, SlotRef("other"), SlotRef("pick-kind"), SlotRef("target-rule"), false);
        var stock = new SlottingStockV1(SlotRef("observation"), row.Dimension, source, [new(root, "0", "10")]);
        var capacity = new SlottingCapacityV1(target.LocationRef, SlotRef("domain"), SlotRef("volume"), SlotRef("L"),
            SlotRef("capacity"), "LIMITED", "10", "4");
        return new(key, stock, target, [new(root, from, to)], [capacity], "缩短拣选距离");
    }

    private static SlottingSelectionV1 SlotSelection(params SlottingMoveV1[] moves) => new([.. moves], []);

    [CurrentPermissionPostgresFact]
    public async Task Slot28a_prefix_is_exclusive_preserves_zero_and_does_not_change_analytics()
    {
        await using var h = await Seed();
        var (service, input) = await SlotFixture(h, SlotRow("one"));
        var single = (await service.PreviewSlottingAsync(input)).Analysis;
        Assert.Equal("SLOT_PREFIX_LT_V1", single.Algorithm);
        Assert.Equal("A", Assert.Single(single.Rows).Rank);
        Assert.Equal("C", Assert.Single(AbcClassifier.Classify([new("one", 1, 1)], AbcMetric.Frequency)).AbcRank);

        SlottingInputV1 Rows(params SlottingFrequencyV1[] rows) => input with { Cut = input.Cut! with { Rows = [.. rows] } };
        var exact = (await service.PreviewSlottingAsync(Rows(SlotRow("c", 5), SlotRow("b", 15),
            SlotRow("a", 80), SlotRow("z", 0, "0")))).Analysis;
        Assert.Equal("COMPLETE", exact.State);
        Assert.Equal("100", exact.TotalCount);
        Assert.Equal(["A", "B", "C", "C"], exact.Rows.Select(x => x.Rank));
        Assert.Equal(["0", "80", "95", "100"], exact.Rows.Select(x => x.PrefixCount));
        var below = (await service.PreviewSlottingAsync(Rows(SlotRow("a", 79), SlotRow("b", 15), SlotRow("c", 6)))).Analysis;
        Assert.Equal(["A", "A", "B"], below.Rows.Select(x => x.Rank));
        var big = (await service.PreviewSlottingAsync(Rows(SlotRow("a", long.MaxValue), SlotRow("b", long.MaxValue)))).Analysis;
        Assert.Equal("18446744073709551614", big.TotalCount);
        Assert.All(big.Rows, x => Assert.Equal("A", x.Rank));
    }

    [CurrentPermissionPostgresFact]
    public async Task Slot28a_orders_all_dimension_components_ordinally_and_totals_only_matching_units()
    {
        await using var h = await Seed();
        var first = SlotRow("A", 1, "9999999999999.99999999");
        var d = first.Dimension;
        var rows = new List<SlottingFrequencyV1> { first, first with { LineKey = "a", OutQuantity = "1000000000000.00000001" } };
        // 每次仅在一个分量上排到基准行后面，行键与维度优先级故意相反。
        foreach (var dimension in new[] { 3, 2, 1, 0 })
        foreach (var part in new[] { 2, 1, 0 })
        {
            var refs = new[] { d.Product, d.Technical, d.Owner, d.BaseUom };
            var r = refs[dimension];
            refs[dimension] = part switch
            {
                2 => SlotRef(r.Id, r.Owner, "2"),
                1 => SlotRef(r.Id + "2"),
                _ => SlotRef(r.Id, "other")
            };
            rows.Add(new($"0{dimension}{part}", new(refs[0], refs[1], refs[2], refs[3]), 1, "2"));
        }
        var (service, input) = await SlotFixture(h, [.. rows.AsEnumerable().Reverse()]);
        var analysis = (await service.PreviewSlottingAsync(input)).Analysis;
        Assert.Equal(rows.Select(x => x.LineKey), analysis.Rows.Select(x => x.Frequency.LineKey));
        Assert.All(analysis.Rows.Take(2), r => Assert.Equal("11000000000000.00000000", r.DimensionTotalQuantity));
        Assert.All(analysis.Rows.Skip(2), r => Assert.Equal("2.00000000", r.DimensionTotalQuantity));
        var sorted = await service.PreviewSlottingAsync(input with { Cut = input.Cut! with { Rows = [.. rows] } });
        Assert.Equal(analysis.Digest, sorted.Analysis.Digest);
    }

    [CurrentPermissionPostgresFact]
    public async Task Slot28a_no_sample_requires_complete_zero_missing_or_ambiguous_evidence_stays_unknown()
    {
        await using var h = await Seed();
        var (service, input) = await SlotFixture(h, SlotRow("a"));
        var cut = input.Cut!;
        foreach (var empty in new[] { cut with { Rows = [] }, cut with { Rows = [SlotRow("a", 0, "0")] } })
        {
            var result = await service.PreviewSlottingAsync(input with { Cut = empty }, SlotSelection());
            Assert.Equal("NO_SAMPLE", result.Analysis.State);
            Assert.Equal("0", result.Analysis.TotalCount);
            Assert.All(result.Analysis.Rows, x => Assert.Equal("C", x.Rank));
            Assert.Null(result.Draft);
        }
        foreach (var gap in new SlottingFrequencyCutV1?[] { null, cut with { Coverage = "PARTIAL" },
            cut with { Coverage = "LEGACY_ROW_COUNT" }, cut with { SourceCut = null },
            cut with { CorrectionPolicy = null }, cut with { OccurrencePolicy = null },
            cut with { From = cut.From.AddTicks(1) }, cut with { Rows = default }, cut with { Rows = [SlotRow("a"), SlotRow("a")] },
            cut with { Rows = [SlotRow("a", -1)] }, cut with { Rows = [SlotRow("a", 0, "1")] },
            cut with { Rows = [SlotRow("a", 1, "0.000000001")] } })
        {
            var result = await service.PreviewSlottingAsync(input with { Cut = gap }, SlotSelection(SlotMove(input)));
            Assert.Equal("UNKNOWN", result.Analysis.State);
            Assert.Null(result.Analysis.TotalCount);
            Assert.Empty(result.Analysis.Rows);
            Assert.Null(result.Draft);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task Slot28a_draft_pins_cut_exact_selection_capacity_omissions_and_immutable_revisions_without_moves()
    {
        await using var h = await Seed();
        var (service, input) = await SlotFixture(h, SlotRow("a"), SlotRow("b"));
        var move = SlotMove(input);
        var selection = new SlottingSelectionV1([move], [new("b", "NO_ELIGIBLE_TARGET")]);
        var preview = await service.PreviewSlottingAsync(input, selection);
        var first = Assert.IsType<SlottingDraftV1>(preview.Draft);
        Assert.Equal(1, first.Version);
        Assert.Equal("DRAFT_SELECTION", first.State);
        Assert.False(first.PhysicalEffect);
        Assert.Equal(input.AnalysisId, first.AnalysisId);
        Assert.Equal(input.PlanId, first.PlanId);
        Assert.Equal(input.Cut!.SourceCut, first.SourceCut);
        Assert.Equal(preview.Analysis.Digest, first.AnalysisDigest);
        Assert.Equal("NO_ELIGIBLE_TARGET", Assert.Single(first.Omitted).Reason);
        var frozen = Assert.Single(first.Moves);
        Assert.Equal("3.00000000", frozen.Quantity);
        Assert.Equal(move.Stock.Dimension.BaseUom, frozen.Selection.Stock.Dimension.BaseUom);
        Assert.Equal(move.Stock.Observation, frozen.Selection.Stock.Observation);
        Assert.Equal(move.Target, frozen.Selection.Target);
        Assert.Equal(move.Spans, frozen.Selection.Spans);
        Assert.Equal(move.Capacities, frozen.Selection.Capacities);
        Assert.Equal(first.Digest, (await service.PreviewSlottingAsync(input, selection)).Draft!.Digest);
        var changed = move with { Capacities = [move.Capacities[0] with { Free = "9" }] };
        var edit = selection with { Moves = [changed] };
        Assert.NotEqual(first.Digest, (await service.PreviewSlottingAsync(input, edit)).Draft!.Digest);
        var next = (await service.PreviewSlottingAsync(input, edit, first)).Draft!;
        Assert.Equal(2, next.Version);
        Assert.Equal(first.Digest, next.PreviousDigest);
        Assert.NotEqual(first.Digest, next.Digest);
        Assert.Equal("10", first.Moves[0].Selection.Capacities[0].Free);
        Assert.Equal("9", next.Moves[0].Selection.Capacities[0].Free);
        Assert.False(await h.Db.Stocks.AnyAsync());
        Assert.False(await h.Db.StockTransactions.AnyAsync());
        Assert.False(await h.Db.MobileTasks.AnyAsync());
        Assert.False(await h.Db.SlottingPlans.AnyAsync());
        Assert.False(await h.Db.WmsSequences.AnyAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task Slot28a_named_target_does_not_replace_kind_conditions_or_capacity_and_blocked_is_ineligible()
    {
        await using var h = await Seed();
        var (service, input) = await SlotFixture(h, SlotRow("a"));
        var move = SlotMove(input);
        var target = move.Target with { LocationRef = SlotRef("PIK-A-1") };
        var capacity = move.Capacities[0] with { TargetRef = target.LocationRef };
        var named = move with { Target = target, Capacities = [capacity] };
        foreach (var gap in new[] { named with { Target = target with { KindRef = null } },
            named with { Target = target with { ConditionRef = null } },
            move with { Stock = move.Stock with { Observation = null } }, move with { Capacities = [] },
            move with { Capacities = [capacity] }, move with { Capacities = [move.Capacities[0] with { Mode = "UNKNOWN" }] } })
        {
            var result = await service.PreviewSlottingAsync(input, SlotSelection(gap));
            Assert.Null(result.Draft);
            Assert.Equal("UNKNOWN", result.Blocker);
        }
        var blocked = await service.PreviewSlottingAsync(input, SlotSelection(named with { Target = target with { Blocked = true } }));
        Assert.Null(blocked.Draft);
        Assert.Equal("NO_ELIGIBLE_TARGET", blocked.Blocker);
        var omitted = await service.PreviewSlottingAsync(input, new([], [new("a", "NO_ELIGIBLE_TARGET")]));
        Assert.Empty(omitted.Draft!.Moves);
        Assert.False(omitted.Draft.PhysicalEffect);
    }

    [CurrentPermissionPostgresFact]
    public async Task Slot28a_exact_spans_are_conserved_across_lines_and_uuid_aliases_cannot_hide_overlap()
    {
        await using var h = await Seed();
        var (service, input) = await SlotFixture(h, SlotRow("a"), SlotRow("b"));
        var a = SlotMove(input, "a", "0", "3.00000001");
        var b = SlotMove(input, "b", "3.00000001", "5");
        var valid = (await service.PreviewSlottingAsync(input, SlotSelection(b, a))).Draft!;
        Assert.Equal(["3.00000001", "1.99999999"], valid.Moves.Select(x => x.Quantity));
        Assert.Equal(valid.Digest, (await service.PreviewSlottingAsync(input, SlotSelection(a, b))).Draft!.Digest);
        var alias = b.Spans[0].RootRef with { Id = b.Spans[0].RootRef.Id.ToUpperInvariant() };
        var upper = b with { Spans = [b.Spans[0] with { RootRef = alias }] };
        Assert.Equal(valid.Digest, (await service.PreviewSlottingAsync(input, SlotSelection(a, upper))).Draft!.Digest);
        var overlap = b with { Spans = [new(alias, "3", "5")] };
        var conflict = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            service.PreviewSlottingAsync(input, SlotSelection(a, overlap)));
        Assert.Equal("SLOT_SPAN_OVERLAP", conflict.Message);
        foreach (var invalid in new[] { b with { Spans = [new(alias, "3", "3")] },
            b with { Spans = [new(alias, "5", "11")] }, b with { Spans = [new(alias, "5", "6.000000001")] },
            b with { Spans = [new(alias, "0", "10000000000000")] },
            b with { Spans = [b.Spans[0], b.Spans[0]] }, b with { LineKey = "a" }, b with { LineKey = "missing" } })
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => service.PreviewSlottingAsync(input, SlotSelection(a, invalid)));
        var full = new StockSpanV1(alias, "0", "9999999999999.99999999");
        var extra = new StockSpanV1(SlotRef("other-root", "STOCK"), "0", "0.00000001");
        var oversized = b with { Stock = b.Stock with { Available = [full, extra] }, Spans = [full, extra] };
        var overflow = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            service.PreviewSlottingAsync(input, new([oversized], [new("a", "未选择")])));
        Assert.Equal("SLOT_QUANTITY_INVALID", overflow.Message);
        Assert.False(await h.Db.StockTransactions.AnyAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task Slot28a_whole_selection_rejects_second_shortfall_mixed_dimensions_and_silent_omissions()
    {
        await using var h = await Seed();
        var (service, input) = await SlotFixture(h, SlotRow("a"), SlotRow("b"));
        var a = SlotMove(input);
        var b = SlotMove(input, "b", "3", "6");
        var heavy = b with { Capacities = [b.Capacities[0] with { Required = "7" }] };
        var full = await service.PreviewSlottingAsync(input, SlotSelection(a, heavy));
        Assert.Equal("NO_ELIGIBLE_TARGET", full.Blocker);
        Assert.Null(full.Draft);
        var other = b.Stock.Dimension with { Technical = SlotRef("different") };
        foreach (var selection in new[] { SlotSelection(a), SlotSelection(a, b with { Stock = b.Stock with { Dimension = other } }),
            new SlottingSelectionV1([a], [new("a", "重复"), new("b", "未选")]), new([a], [new("b", " ")]) })
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => service.PreviewSlottingAsync(input, selection));
        Assert.False(await h.Db.MobileTasks.AnyAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task Slot28a_revision_cannot_cross_plan_analysis_cut_or_use_changed_original()
    {
        await using var h = await Seed();
        var (service, input) = await SlotFixture(h, SlotRow("a"));
        var selection = SlotSelection(SlotMove(input));
        var draft = (await service.PreviewSlottingAsync(input, selection)).Draft!;
        foreach (var changed in new[] { input with { PlanId = Guid.NewGuid() }, input with { AnalysisId = Guid.NewGuid() },
            input with { Cut = input.Cut! with { SourceCut = SlotRef("different") } },
            input with { Cut = input.Cut! with { Rows = [SlotRow("a", 2)] } } })
        {
            var stale = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => service.PreviewSlottingAsync(changed, selection, draft));
            Assert.Equal(412, stale.Status);
        }
        foreach (var forgery in new[] { draft with { Version = 2 }, draft with { Moves = [] }, draft with { Omitted = [new("a", "改稿")] } })
            Assert.Equal(412, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                service.PreviewSlottingAsync(input, selection, forgery))).Status);
        var invalid = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            service.PreviewSlottingAsync(input with { AnalysisId = input.PlanId }, selection));
        Assert.Equal(400, invalid.Status);
        Assert.Equal(400, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            service.PreviewSlottingAsync(input with { To = input.From }))).Status);
    }

    [CurrentPermissionPostgresFact]
    public async Task Slot28a_preview_rechecks_current_authority_and_rejects_foreign_evidence_before_disclosure()
    {
        await using var h = await Seed();
        var (service, input) = await SlotFixture(h, SlotRow("a"));
        var move = SlotMove(input);
        var selection = SlotSelection(move);
        var first = (await service.PreviewSlottingAsync(input, selection)).Draft!;
        var foreign = input.Scope with { TenantId = Guid.NewGuid() };
        async Task Hidden(Func<Task> action)
        {
            var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(action);
            Assert.Equal(404, error.Status);
            Assert.Equal("OBJECT_NOT_FOUND", error.Message);
        }
        await Hidden(() => service.PreviewSlottingAsync(input with { Scope = foreign }));
        await Hidden(() => service.PreviewSlottingAsync(input with { Cut = input.Cut! with { Scope = foreign } }));
        await Hidden(() => service.PreviewSlottingAsync(input, SlotSelection(move with { Target = move.Target with { Scope = foreign } })));
        var source = move.Stock.Source with { Scope = input.Scope with { WarehouseCd = "HIDDEN" } };
        await Hidden(() => service.PreviewSlottingAsync(input, SlotSelection(move with { Stock = move.Stock with { Source = source } })));
        await h.Db.Sys_RoleDataScopes.Where(x => x.ResourceKey == "wms-slotting").ExecuteUpdateAsync(x => x.SetProperty(s => s.ScopeType, 1));
        await Hidden(() => service.PreviewSlottingAsync(input, selection, first));
        await h.Db.Sys_RoleDataScopes.Where(x => x.ResourceKey == "wms-slotting").ExecuteUpdateAsync(x => x.SetProperty(s => s.ScopeType, 5));
        await h.Db.Sys_RoleActions.Where(x => x.MenuId == 403 && x.ActionCode == "query").ExecuteDeleteAsync();
        await Hidden(() => service.PreviewSlottingAsync(input, selection, first));
        Assert.False(await h.Db.SlottingPlans.AnyAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task Slot28a_read_retry_reenters_whole_owner_and_lost_commit_does_not_replay_or_dispatch()
    {
        var abort = new DraftSerializationFault();
        var lost = new CommitFault();
        await using var h = await Seed(abort, lost);
        var (service, input) = await SlotFixture(h, SlotRow("a"));
        var selection = SlotSelection(SlotMove(input));
        abort.Armed = true;
        var first = (await service.PreviewSlottingAsync(input, selection)).Draft!;
        Assert.Equal(2, abort.Attempts);
        lost.Armed = true;
        var unavailable = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => service.PreviewSlottingAsync(input, selection));
        Assert.Equal("AUTHORITY_FENCE_UNAVAILABLE", unavailable.Message);
        Assert.Equal(3, abort.Attempts);
        Assert.False(lost.Armed);
        abort.Armed = false;
        Assert.Equal(first.Digest, (await service.PreviewSlottingAsync(input, selection)).Draft!.Digest);
        Assert.False(await h.Db.SlottingPlans.AnyAsync());
        Assert.False(await h.Db.StockTransactions.AnyAsync());
        Assert.False(await h.Db.MobileTasks.AnyAsync());
    }
}
