using CP6.Core.Services.Integration;
using CP6.Core.Services.Common;
using CP6.Core.Services.Pub;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Data.Common;
using Npgsql;
using CP6.Core.Services.Erp;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static async Task<UomProfileRefV1> ExistingProfile(Harness h, QuoteUnitV1 unit)
    {
        var id = await UomProfileStoreV1.Heads(h.Db).Where(x => x.Code == unit.UnitKey).Select(x => x.Id).SingleAsync();
        return (await Units(h).ReadAsync(id, null)).Reference;
    }

    private static SalesOrderDraftOwnerV1 CorrectionSales(Harness h, LedgerSample f) =>
        SalesDraftOwnerFor(h, protection: f.Offer.Fixture.Quote.Protection);

    [CurrentPermissionPostgresFact]
    public async Task WP0412D1_B1_Discard_returns_whole_allocation_once_and_both_commands_remain_readable()
    {
        await using var h = await Seed();
        var f = await PreviewSample(h);
        var owner = SalesQuote(h, f);
        var sales = CorrectionSales(h, f);
        var original = await CommitOrder(owner, f, await SourcePlan(owner, f));
        var id = original.Order!.OrderId;
        var head = await sales.ReadAsync(id);
        var edit = await sales.SaveAsync(id, "edit-first", head.Etag, head.Draft! with { Notes = "已复核后仍需重开" });
        head = await sales.ReadAsync(id);
        Task<SalesDraftReceiptV1> Cancel() => sales.DiscardAsync(id, "whole-order", head.Etag, new("建错草稿"));
        var result = await Cancel();
        Assert.False(result.CanOpen);
        Assert.Equal("3", result.TargetVersion);
        Assert.Equal(edit with { Replayed = true }, await sales.OriginalAsync(new("COMMAND", edit.Locator)));
        Assert.Equal(result with { Replayed = true }, await Cancel());
        Assert.Equal(result with { Replayed = true }, await sales.OriginalAsync(new("COMMAND", result.Locator)));
        await DraftFailure(() => sales.ReadAsync(id), "ORDER_DRAFT_NOT_FOUND", 404);
        Assert.Equal(Digest(original), Digest(await owner.RecoverCommand(original.CommandKey, default)));
        Assert.Equal("COMMITTED", (await owner.ReadOrderIntent(f.Root, original.Intent.OrderIntentId, default)).State);
        var book = await PreviewBook(h, f);
        Assert.Equal(3, book.Set.AllocationSetRevision);
        Assert.Equal(id, Assert.Single(book.Releases).OrderId);
        Assert.Equal("OWNER_RELEASED", Assert.Single(book.Set.Allocations).State);
        var next = await CommitOrder(owner, f, await SourcePlan(owner, f, "另建新单"));
        Assert.NotEqual(id, next.Order!.OrderId);
        Assert.Equal(Digest(original.Order.Source.Lines.Single().Allocation), Digest(next.Order.Source.Lines.Single().Allocation));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412D1_A2_Real_draft_accepts_exact_schedule_and_preserves_original_line()
    {
        await using var h = await Seed();
        var f = await PreviewSample(h);
        var owner = SalesQuote(h, f);
        var sales = CorrectionSales(h, f);
        var order = (await CommitOrder(owner, f, await SourcePlan(owner, f))).Order!;
        var head = await sales.ReadAsync(order.OrderId);
        var source = order.Source.Lines.Single();
        var u = source.Unit;
        await GrantUomProfile(h);
        var unit = await ExistingProfile(h, u);
        var quantity = new SalesDraftQuantityV1(source.Allocation.RequestedQuantity, DraftRef(unit.Owner, unit.Id, unit.Version, unit.Digest));
        var draft = head.Draft! with { Notes = "分批收货", Schedules = [new(null, source.OrderLineId, quantity, null, null, null)] };
        await sales.SaveAsync(order.OrderId, "schedule", head.Etag, draft);
        var saved = (await sales.ReadAsync(order.OrderId)).Draft!;
        Assert.Equal(draft.Notes, saved.Notes);
        Assert.Equal(Digest(draft.Lines), Digest(saved.Lines));
        Assert.NotNull(Assert.Single(saved.Schedules).ScheduleId);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412D1_D4_Same_plan_with_new_intent_tag_returns_original_order()
    {
        await using var h = await Seed();
        var f = await PreviewSample(h);
        var owner = SalesQuote(h, f);
        var plan = await SourcePlan(owner, f);
        var order = await CommitOrder(owner, f, plan);
        var retry = await CommitOrder(owner, f, plan with { Intent = order.Intent });
        Assert.Equal(Digest(order), Digest(retry));
        Assert.Single((await PreviewBook(h, f)).Claims);
    }

    private async Task<LedgerSample> CorrectionSample(Harness h, int count = 3, bool second = false)
    {
        var fixture = await DirectSeal(h, estimate => DirectIdentity(h,
            (estimate.Versions[0].Customer.Id, estimate.SourceFixture.Customer)),
            saveOffer: SaveOffer, sealOffer: SealOffer, configure: (body, sources) =>
            {
                var (v, p) = ThirdsQuote(body, sources);
                var basis = p.Lines.Single();
                p = p with { Lines = [basis with { Price = basis.Price! with { MaximumQuantity = count.ToString() } }] };
                var first = v.Lines[0] with { Quantity = count.ToString() };
                if (!second) return (v with { Lines = [first] }, p);
                var other = first with { LineId = Guid.NewGuid(), DisplaySequence = 2 };
                return (v with { Lines = [first, other] }, p with { Lines = [p.Lines[0], p.Lines[0] with { LineId = other.LineId }] });
            });
        return await ReadyOrder(h, fixture);
    }

    private static async Task<SalesDraftReceiptV1> CancelSale(SalesOrderDraftOwnerV1 sales, Guid id, string key)
    {
        var head = await sales.ReadAsync(id);
        return await sales.DiscardAsync(id, key, head.Etag, new("整单重开"));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412D1_D3_Released_middle_on_two_lines_preserves_tax_rounding_and_multirange_reuse()
    {
        await using var h = await Seed();
        var f = await CorrectionSample(h, second: true);
        var owner = SalesQuote(h, f);
        var sales = CorrectionSales(h, f);
        async Task<QuoteIntentCommandV1> Take(string label) => await CommitOrder(owner, f, await TakeOne(owner, f, label));
        var a = await Take("首单");
        var b = await Take("中段");
        var c = await Take("末段");
        await CancelSale(sales, b.Order!.OrderId, "中段取消");
        var d = await Take("中段再用");
        Assert.Equal(2, d.Order!.Source.Lines.Length);
        foreach (var row in d.Order.Source.Lines)
        {
            var line = row.Allocation;
            Assert.Equal(("0.33", "0.04", "-0.01", "1", "2"), (line.Net, line.Tax, line.RoundingAdjustment,
                line.Ranges.Single().From, line.Ranges.Single().To));
            Assert.Equal(Digest(b.Order.Source.Lines.Single(x => x.Allocation.LineId == line.LineId).Allocation), Digest(line));
        }
        await CancelSale(sales, a.Order!.OrderId, "首单取消");
        await CancelSale(sales, c.Order!.OrderId, "末单取消");
        var request = IntentInput(f, "两段");
        var both = await owner.PrepareOrderIntent(f.Root, 1, request with
        {
            Lines = request.Lines.Select(x => x with { RequestedQuantity = "2" }).ToArray()
        }, IntentHeaders(Guid.NewGuid()), default);
        var plan = await owner.PreviewOrderSource(f.Root, 1, new(both.Intent.OrderIntentId, "SALES"), IntentHeaders(Guid.NewGuid()), default);
        var e = await CommitOrder(owner, f, plan);
        Assert.All(e.Order!.Source.Lines, row =>
        {
            Assert.Equal(2, row.Allocation.Ranges.Length);
            Assert.Equal(("0.67", "0.06"), (row.Allocation.Net, row.Allocation.Tax));
        });
        await CancelSale(sales, e.Order.OrderId, "两段取消");
        var book = await PreviewBook(h, f);
        Assert.Equal(10, book.Set.AllocationSetRevision);
        Assert.Equal(d.Order.AllocationId, Assert.Single(book.Set.Allocations, x => x.State == "COMMITTED").AllocationId);
        foreach (var saved in new[] { a, b, c, d, e })
            Assert.Equal(Digest(saved), Digest(await owner.RecoverCommand(saved.CommandKey, default)));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412D1_D1_Lost_commit_and_concurrent_original_replays_do_not_release_again()
    {
        var lost = new CommitFault();
        await using var h = await Seed(lost);
        var f = await PreviewSample(h);
        var owner = SalesQuote(h, f);
        var sale = CorrectionSales(h, f);
        var original = await CommitOrder(owner, f, await SourcePlan(owner, f));
        var head = await sale.ReadAsync(original.Order!.OrderId);
        Task<SalesDraftReceiptV1> Cancel(SalesOrderDraftOwnerV1 s) =>
            s.DiscardAsync(head.OrderId, "lost", head.Etag, new("同键恢复"));
        lost.Armed = true;
        await DraftFailure(() => Cancel(sale), "ORDER_DRAFT_OUTCOME_UNKNOWN", 503);
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        var second = CorrectionSales(h with { Db = other }, f);
        var recovered = await second.OriginalAsync(new("COMMAND", new("ORD_DRAFT_CANCEL", "lost")));
        Assert.All(await Task.WhenAll(Cancel(sale), Cancel(second)), x => Assert.Equal(recovered, x));
        Assert.Single((await PreviewBook(h, f)).Releases);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412D1_C4_Release_retries_whole_transaction_and_rejects_old_preview()
    {
        var fault = new DraftSerializationFault();
        await using var h = await Seed(fault);
        var f = await CorrectionSample(h);
        var owner = SalesQuote(h, f);
        var first = await CommitOrder(owner, f, await TakeOne(owner, f, "已占"));
        var stale = await TakeOne(owner, f, "取消前的预览");
        var sales = CorrectionSales(h, f);
        var head = await sales.ReadAsync(first.Order!.OrderId);
        fault.Armed = true;
        await sales.DiscardAsync(head.OrderId, "retry", head.Etag, new("整单重试"));
        fault.Armed = false;
        Assert.Equal(2, fault.Attempts);
        Assert.Equal(412, (await Assert.ThrowsAsync<FormalQuoteOwnerV1.OfferRolledBack>(
            () => CommitOrder(owner, f, stale))).Refusal.Status);
        Assert.Single((await PreviewBook(h, f)).Releases);
    }
    [CurrentPermissionPostgresFact]
    public async Task WP0412D1_B2_Wrong_target_or_stale_tag_and_missing_side_keep_both_claims()
    {
        await using var h = await Seed();
        var f = await CorrectionSample(h);
        var owner = SalesQuote(h, f);
        var a = await CommitOrder(owner, f, await TakeOne(owner, f, "甲"));
        var b = await CommitOrder(owner, f, await TakeOne(owner, f, "乙"));
        var sales = CorrectionSales(h, f);
        var head = await sales.ReadAsync(a.Order!.OrderId);
        var other = await sales.ReadAsync(b.Order!.OrderId);
        foreach (var bad in new[] { head.Etag, "*" , "W/" + other.Etag, other.Etag + "," + other.Etag })
            await DraftFailure(() => sales.DiscardAsync(other.OrderId, "错标签", bad, new("误建")), "ORDER_DRAFT_VERSION_STALE", 412);
        await DraftFailure(() => sales.DiscardAsync(other.OrderId, "缺标签", null, new("误建")), "ORDER_DRAFT_IF_MATCH_REQUIRED", 428);
        // 参加者直接尝试替换修订、回执或删减原段，不能绕过实际取消原件。
        var http = new OperationsHttp { HttpContext = h.Http };
        Task<Guid> Actor(CancellationToken _) => Task.FromResult(h.User);
        var writer = new OrderWriteOwnerV1(h.Db, http, Actor, h.Catalog.Capture);
        var reader = new OrderReadOwnerV1(h.Db, http, Actor, h.Catalog.Capture);
        await writer.ExecuteDraftAsync(reader, true, async (access, ct) =>
        {
            var tx = (NpgsqlTransaction)h.Db.Database.CurrentTransaction!.GetDbTransaction();
            var sale = await sales.ReadQuoteSource(h.Db, tx, head.OrderId, ct) ?? throw new InvalidOperationException();
            var gate = await f.Store(h.Db).ProtectSale(sale, false, ct);
            var locator = new SalesDraftLocatorV1("ORD_DRAFT_CANCEL", "未实际取消");
            var fake = new SalesDraftReceiptV1(locator, SalesOrderDraftOwnerV1.StorageKey(locator),
                "COMMITTED", "ENTITY_APPLY", head.OrderId, "2", DateTime.UtcNow, false, false, false, null);
            var item = QuoteOrderCorrectionEvidenceV1.Create(sale, gate.Allocation, access.Actor,
                Guid.NewGuid(), Guid.NewGuid(), fake, "模拟无效后继", [1]);
            foreach (var wrong in new[] { item.Input with { OriginalReceiptDigest = Digest("不匹配") },
                         item.Input with { ExpectedAllocationRevision = 2 }, item.Input with { AllocationId = b.Order.AllocationId } })
                await DraftFailure(() => gate.Release(item with { Input = wrong }, access, ct), "ALLOCATION_RELEASE_UNPROVEN", 409);
            var partial = item.Receipt with { Allocation = item.Receipt.Allocation with { Lines = [] } };
            await DraftFailure(() => gate.Release(item with { Receipt = partial }, access, ct),
                "QUOTE_ALLOCATION_EVIDENCE_UNAVAILABLE", 503);
            return true;
        }, default);
        Assert.Equal(3, (await PreviewBook(h, f)).Set.AllocationSetRevision);
        await Assert.ThrowsAsync<PostgresException>(() => h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_sales_order_draft_v1.roots SET discarded=true,editing_version=NULL
            WHERE tenant_id={h.Tenant} AND order_id={head.OrderId}
            """));
        Assert.Equal(head.Etag, (await sales.ReadAsync(head.OrderId)).Etag);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412D1_C1_Pending_decision_demand_and_inventory_each_freeze_only_their_order()
    {
        await using var h = await Seed();
        var f = await CorrectionSample(h, 4);
        var owner = SalesQuote(h, f);
        var sales = CorrectionSales(h, f);
        async Task<QuoteOrderReceiptV1> Next(string label) =>
            (await CommitOrder(owner, f, await TakeOne(owner, f, label))).Order!;
        var pending = await Next("决定待查");
        var demand = await Next("需求");
        var stock = await Next("出库");
        var independent = await Next("可以取消");
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_planning_demand_source_v1.lineages(tenant_id,producer,lineage_id,order_id,line_id,schedule_id)
            VALUES({h.Tenant},'Main.Sales','test-lineage',{demand.OrderId},{demand.Source.Lines[0].OrderLineId},'schedule')
            """);
        h.Db.OutboundOrders.Add(new() { Id = Guid.NewGuid(), TenantId = h.Tenant, OutboundNo = "TEST-I11",
            WebOrderNo = stock.Number, WarehouseCd = "W1" });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        await using (var tx = await h.Db.Database.BeginTransactionAsync())
        {
            await new MainOwnerOperationJournalV1(h.Db).Store(SalesOrderDraftOwnerV1.Owner, "ORD-CONFIRM/1",
                Guid.NewGuid(), h.User, [1], new { State = "UNKNOWN" }, [pending.OrderId], new { operation = "CONFIRM" }, default);
            await tx.CommitAsync();
        }
        foreach (var item in new[] { pending, demand, stock })
            await DraftFailure(() => CancelSale(sales, item.OrderId, item.Number), "ALLOCATION_RELEASE_UNPROVEN", 409);
        Assert.Empty((await PreviewBook(h, f)).Releases);
        await CancelSale(sales, independent.OrderId, "独立办理");
        Assert.Equal(independent.OrderId, Assert.Single((await PreviewBook(h, f)).Releases).OrderId);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412D1_B4_Expired_current_evidence_does_not_erase_historical_right_to_cancel()
    {
        var clock = new QuoteWriteProbe();
        await using var h = await Seed(clock);
        var f = await PreviewSample(h);
        var owner = SalesQuote(h, f);
        var order = await CommitOrder(owner, f, await SourcePlan(owner, f));
        var ws = UseWorkspace(h, h.Db, f.Offer.Fixture.Quote.Protection);
        await ApplyUseStatus(ws, await PrepareUseStatus(ws, f.Offer.Fixture.Quote.Body.Customer!.Id, "FROZEN"), Guid.NewGuid());
        clock.FinalClock = PreviewDeadline(f.Seal.Content.Body.ValidUntilUtc!.Value).AddDays(1);
        f.Offer.Fixture.Quote.Host.IsCurrent = false;
        f.Offer.Source.Expires = DateTimeOffset.UtcNow.AddDays(-1);
        await CancelSale(CorrectionSales(h, f), order.Order!.OrderId, "原件仍可对账");
        Assert.Single((await PreviewBook(h, f)).Releases);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412D1_A3_Sales_edit_ship_to_and_dates_rejects_wrong_unit_or_reference()
    {
        await using var h = await Seed();
        var f = await PreviewSample(h);
        var owner = SalesQuote(h, f);
        var order = (await CommitOrder(owner, f, await SourcePlan(owner, f))).Order!;
        var bytes = "隔离用收货及日历证明"u8.ToArray();
        await GrantEngineeringRevision(h);
        await RevisionRule(h);
        var parent = await MakeRevision(Revisions(h));
        foreach (var action in new[] { "query", "add", "edit" }) await EngineeringAction(h, "file-content", action);
        h.Db.Sys_RoleDataScopes.Add(new() { RoleId = 72, ResourceKey = "file-content", ScopeType = 5 });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        var file = new FileUploadV1(Guid.NewGuid(), Guid.NewGuid(), parent.Reference, "收货证明.txt",
            bytes.Length, FileContentBytesV1.Digest(bytes), "销售补录凭据");
        var files = ContentOwner(h, new ContentStore(), new ContentInspector());
        await files.UploadAsync(file, new MemoryStream(bytes));
        var proof = (await files.ReadAsync(file.FileId)).ContentRef;
        var ship = DraftRef(proof.Owner, proof.Id, proof.Version, proof.Digest);
        var sales = SalesDraftOwnerFor(h, files: files, protection: f.Offer.Fixture.Quote.Protection);
        var head = await sales.ReadAsync(order.OrderId);
        var source = order.Source.Lines.Single();
        var u = source.Unit;
        await GrantUomProfile(h);
        async Task<SalesDraftEvidenceV1> Profile(string code)
        {
            var r = (await MakeUnit(Units(h), BaseUnit(code, u.Dimension, u.QuantityScale))).Reference;
            return DraftRef(r.Owner, r.Id, r.Version, r.Digest);
        }
        var exact = await ExistingProfile(h, u);
        var unit = DraftRef(exact.Owner, exact.Id, exact.Version, exact.Digest);
        var wrong = await Profile("DIFFERENT");
        var date = new SalesDraftDateV1("DATE", new(2027, 7, 1), null, "收货", "UTC", ship);
        SalesDraftSaveV1 Body(SalesDraftEvidenceV1 refUnit) => head.Draft! with { Notes = "联系收货人", ShipTo = ship,
            Schedules = [new(null, source.OrderLineId, new(source.Allocation.RequestedQuantity, refUnit), date, null, null)] };
        await DraftFailure(() => sales.SaveAsync(order.OrderId, "错单位", head.Etag, Body(wrong)), "ORDER_DRAFT_QUOTE_UNIT_UNPROVEN", 422);
        await DraftFailure(() => sales.SaveAsync(order.OrderId, "错摘要", head.Etag, Body(unit with { ContentDigest = new string('b',64) })),
            "ORDER_DRAFT_NOT_FOUND", 404);
        await sales.SaveAsync(order.OrderId, "补齐", head.Etag, Body(unit with { EvidenceId = unit.EvidenceId.ToUpperInvariant() }));
        var now = await sales.ReadAsync(order.OrderId);
        Assert.Equal(ship, now.Draft!.ShipTo);
        Assert.Equal(date, Assert.Single(now.Draft.Schedules).RequiredDate);
        Assert.Equal("联系收货人", now.Draft.Notes);
        await using (var tx = await h.Db.Database.BeginTransactionAsync())
        {
            await sales.EnlistScheduleReference(tx.GetDbTransaction(), now.OrderId, 2, source.OrderLineId,
                now.Draft.Schedules.Single().ScheduleId!.Value, "Main.Planning", "已登记");
            await tx.CommitAsync();
        }
        await DraftFailure(() => CancelSale(sales, now.OrderId, "不得取消"), "ALLOCATION_RELEASE_UNPROVEN", 409);
    }
    [CurrentPermissionPostgresFact]
    public async Task WP0412D1_D2_Migration_preserves_originals_and_only_direct_intersection_can_release()
    {
        var database = await server.CreateIsolatedDatabaseAsync(SalesQuoteMigration);
        await using var h = await SeedForDatabase(database);
        var f = await PreviewSample(h);
        var owner = SalesQuote(h, f);
        var order = (await CommitOrder(owner, f, await SourcePlan(owner, f))).Order!;
        Task<string[]> Originals() => h.Db.Database.SqlQuery<string>($"""
            SELECT kind || '/' || encode(sha256(convert_to(body,'UTF8')),'hex') AS "Value" FROM (
              SELECT 'root' kind,to_jsonb(x)::text body FROM cp6_sales_order_draft_v1.roots x WHERE tenant_id={h.Tenant}
              UNION ALL SELECT 'snapshot',to_jsonb(x)::text FROM cp6_sales_order_draft_v1.revisions x WHERE tenant_id={h.Tenant}
              UNION ALL SELECT 'operation',to_jsonb(x)::text FROM cp6_main_owner_v1.operations x WHERE tenant_id={h.Tenant}
              UNION ALL SELECT 'source',to_jsonb(x)::text FROM cp6_sales_order_draft_v1.quote_sources x WHERE tenant_id={h.Tenant}
              UNION ALL SELECT 'line',to_jsonb(x)::text FROM cp6_sales_order_draft_v1.quote_lines x WHERE tenant_id={h.Tenant}
              UNION ALL SELECT 'intent',to_jsonb(x)::text FROM cp6_quote_v1.order_intents x WHERE tenant_id={h.Tenant}
              UNION ALL SELECT 'revision',to_jsonb(x)::text FROM cp6_quote_v1.order_intent_revisions x WHERE tenant_id={h.Tenant}
              UNION ALL SELECT 'plan',to_jsonb(x)::text FROM cp6_quote_v1.order_previews x WHERE tenant_id={h.Tenant}
              UNION ALL SELECT 'allocation',to_jsonb(x)::text FROM cp6_quote_v1.allocations x WHERE tenant_id={h.Tenant}
              UNION ALL SELECT 'range',to_jsonb(x)::text FROM cp6_quote_v1.allocation_ranges x WHERE tenant_id={h.Tenant}
              UNION ALL SELECT 'set',to_jsonb(x)::text FROM cp6_quote_v1.allocation_sets x WHERE tenant_id={h.Tenant}
              UNION ALL SELECT 'order',to_jsonb(x)::text FROM public."T_Order" x WHERE "TenantId"={h.Tenant}
              UNION ALL SELECT 'use',to_jsonb(x)::text FROM main_bp.use_receipts x WHERE tenant_id={h.Tenant}
            ) originals ORDER BY 1
            """).ToArrayAsync();
        var before = await Originals();
        Assert.True(before.Length > 15);
        var suffix = Guid.NewGuid().ToString("N");
        var group = "i11_writer_" + suffix;
        var member = "i11_member_" + suffix;
        var reader = "i11_reader_" + suffix;
        var grants = QuoteGroupGrants(group, member) + $"""
            REVOKE INSERT ON cp6_quote_v1.allocation_releases FROM {group};
            REVOKE UPDATE,INSERT ON public."T_WorkOrder", public."T_OutboundOrder", cp6_fin_credit_v1.booking_events FROM {group};
            CREATE ROLE {reader};
            GRANT USAGE ON SCHEMA cp6_quote_v1 TO {reader};
            GRANT SELECT,INSERT ON cp6_quote_v1.allocations,cp6_quote_v1.allocation_sets TO {reader};
            """;
        await h.Db.Database.ExecuteSqlRawAsync(grants);
        await h.Db.GetService<IMigrator>().MigrateAsync();
        Assert.Equal(before, await Originals());
        Assert.True(await h.Db.Database.SqlQuery<bool>($"""
            SELECT NOT has_table_privilege({member},'cp6_fin_credit_v1.booking_events','UPDATE')
              AND NOT has_table_privilege({member},'public."T_WorkOrder"','UPDATE')
              AND NOT has_table_privilege({member},'public."T_OutboundOrder"','UPDATE')
              AND NOT has_function_privilege({member},'cp6_sales_order_draft_v1.guard_quote_effect()','EXECUTE') AS "Value"
            """).SingleAsync());
        Assert.True(await h.Db.Database.SqlQuery<bool>($"""
            SELECT count(*)=2 AND bool_and(has_table_privilege({member}, c.oid,'INSERT')
              AND NOT has_table_privilege({reader},c.oid,'INSERT')
              AND NOT EXISTS (SELECT FROM aclexplode(c.relacl) a WHERE a.grantee IN (0,to_regrole({member})::oid))) AS "Value"
            FROM pg_class c WHERE c.oid IN ('cp6_sales_order_draft_v1.quote_corrections'::regclass,
                'cp6_quote_v1.allocation_releases'::regclass)
            """).SingleAsync());
        await h.Db.Database.OpenConnectionAsync();
        var set = $"SET ROLE {member}";
        await h.Db.Database.ExecuteSqlRawAsync(set);
        try
        {
            await CancelSale(CorrectionSales(h, f), order.OrderId, "普通销售组");
            Assert.Single((await PreviewBook(h, f)).Releases);
            await using var admin = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = h.Tenant });
            var revoke = $"REVOKE {group} FROM {member}";
            await admin.Database.ExecuteSqlRawAsync(revoke);
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, (await Assert.ThrowsAsync<PostgresException>(() =>
                h.Db.Database.ExecuteSqlRawAsync("SELECT 1 FROM cp6_sales_order_draft_v1.quote_corrections"))).SqlState);
        }
        finally { await h.Db.Database.ExecuteSqlRawAsync("RESET ROLE"); }
    }

    private sealed class CorrectionProbe : DbCommandInterceptor
    {
        internal int Replays;
        internal Func<NpgsqlTransaction, Task>? Verify;
        internal bool SkipProof;
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken ct = default)
        {
            if (command.CommandText.Contains("ORDER BY (audit_json->>'Sequence')::bigint") &&
                !command.CommandText.Contains("DESC")) Replays++;
            return ValueTask.FromResult(result);
        }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken ct = default)
        {
            if (command.CommandText.Contains("INSERT INTO cp6_sales_order_draft_v1.quote_corrections"))
            {
                if (SkipProof) return InterceptionResult<int>.SuppressWithResult(1);
                if (Verify != null)
                {
                    await command.Transaction!.SaveAsync("before_proof", ct);
                    await command.Transaction.SaveAsync("own_proof", ct);
                }
            }
            return result;
        }

        public override async ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData data,
            int result, CancellationToken ct = default)
        {
            if (Verify != null && command.CommandText.Contains("INSERT INTO cp6_sales_order_draft_v1.quote_corrections"))
                await Verify((NpgsqlTransaction)command.Transaction!);
            return result;
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412D1_C3_Staged_proof_is_not_history_and_missing_last_write_rolls_back_every_side()
    {
        var probe = new CorrectionProbe();
        await using var h = await Seed(probe);
        var f = await PreviewSample(h);
        var owner = SalesQuote(h, f);
        var original = await CommitOrder(owner, f, await SourcePlan(owner, f));
        var sales = CorrectionSales(h, f);
        var head = await sales.ReadAsync(original.Order!.OrderId);
        Task<SalesDraftReceiptV1> Cancel() => sales.DiscardAsync(head.OrderId, "proof", head.Etag, new("撤回误建"));
        var observations = 0;
        probe.Verify = async tx =>
        {
            async Task CannotRead()
            {
                var refusal = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => f.Store(h.Db).ReadHistory(f.Root, default));
                Assert.Equal("ENGINEERING_QUOTE_UNCOMMITTED", refusal.Message);
                observations++;
            }
            await CannotRead();
            await tx.ReleaseAsync("own_proof");
            await CannotRead();
            await tx.RollbackAsync("before_proof");
            await CannotRead();
        };
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Cancel());
        Assert.Equal(3, observations);
        probe.Verify = null;
        probe.SkipProof = true;
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Cancel());
        Assert.Equal(head.Etag, (await sales.ReadAsync(head.OrderId)).Etag);
        await DraftFailure(() => sales.OriginalAsync(new("COMMAND", new("ORD_DRAFT_CANCEL", "proof"))),
            "ORDER_DRAFT_NOT_FOUND", 404);
        Assert.Empty((await PreviewBook(h, f)).Releases);
        probe.SkipProof = false;
        await Cancel();
        Assert.Single((await PreviewBook(h, f)).Releases);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412D1_Performance_One_protected_replay_at_1_10_30_previous_orders()
    {
        var probe = new CorrectionProbe();
        await using var h = await Seed(probe);
        var f = await CorrectionSample(h, 31);
        var owner = SalesQuote(h, f);
        for (var previous = 0; previous <= 30; previous++)
        {
            var plan = await TakeOne(owner, f, $"分单{previous}");
            probe.Replays = 0;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            await CommitOrder(owner, f, plan);
            watch.Stop();
            if (previous is 1 or 10 or 30)
                output.WriteLine($"Q24 历史单 {previous}，建单 {watch.ElapsedMilliseconds} ms，完整账本读取 {probe.Replays} 次");
            Assert.Equal(1, probe.Replays);
        }
        Assert.Equal(31, (await PreviewBook(h, f)).Claims.Length);
    }

    private static Task<SalesOrderDraftOwnerV1.QuoteConsumption> Consume(Harness h, LedgerSample f,
        QuoteOrderReceiptV1 expected, string tag, bool rollback = false)
    {
        var http = new OperationsHttp { HttpContext = h.Http };
        Task<Guid> Actor(CancellationToken _) => Task.FromResult(h.User);
        var writer = new OrderWriteOwnerV1(h.Db, http, Actor, h.Catalog.Capture);
        var reader = new OrderReadOwnerV1(h.Db, http, Actor, h.Catalog.Capture);
        var sales = CorrectionSales(h, f);
        return writer.ExecuteDraftAsync(reader, true, async (access, ct) =>
        {
            var result = await sales.EnlistQuoteConsumption(h.Db.Database.CurrentTransaction!.GetDbTransaction(),
                access, expected, tag, ct);
            if (rollback) throw new OrderPriceCorrectionException("ROLLBACK_TEST", 409);
            return result;
        }, default);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412D1_A1_Sales_consumes_exact_original_in_outer_transaction_without_a_second_charge()
    {
        await using var h = await Seed();
        var f = await CorrectionSample(h);
        var owner = SalesQuote(h, f);
        var original = (await CommitOrder(owner, f, await TakeOne(owner, f, "甲"))).Order!;
        var b = (await CommitOrder(owner, f, await TakeOne(owner, f, "乙"))).Order!;
        var sales = CorrectionSales(h, f);
        var head = await sales.ReadAsync(b.OrderId);
        var before = Digest(await PreviewBook(h, f));
        await DraftFailure(() => Consume(h, f, b, head.Etag, true), "ROLLBACK_TEST", 409);
        Task<int> Count() => h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::integer AS "Value" FROM cp6_main_owner_v1.operations
            WHERE tenant_id={h.Tenant} AND owner='Main.Sales.OrderDraft.v1' AND contract='ORD-QTN-CONSUMPTION/1'
            """).SingleAsync();
        Assert.Equal(0, await Count());
        var line = b.Source.Lines.Single();
        foreach (var wrong in new[] { b with { AllocationId = original.AllocationId }, b with { SourceDigest = "" },
            b with { AllocationDigest = original.AllocationDigest }, b with { ReceiptId = original.ReceiptId },
            b with { Source = b.Source with { Lines = [line with { OrderLineId = Guid.NewGuid() }] } },
            b with { Source = b.Source with { Lines = [line with { Allocation = line.Allocation with { Tax = "0.03" } }] } } })
            await DraftFailure(() => Consume(h, f, wrong, head.Etag), "QUOTE_ORDER_BINDING_UNPROVEN", 409);
        Assert.Equal(0, await Count());
        var bound = await Consume(h, f, b, head.Etag);
        Assert.Equal(Digest(bound), Digest(await Consume(h, f, b, head.Etag)));
        Assert.Equal(1, await Count());
        Assert.Equal(before, Digest(await PreviewBook(h, f)));
        Assert.Equal("DRAFT", (await sales.ReadAsync(b.OrderId)).Lifecycle);
        await DraftFailure(() => CancelSale(sales, b.OrderId, "已有确认参加"), "ALLOCATION_RELEASE_UNPROVEN", 409);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412D1_A4_Consumption_and_whole_cancel_serialize_and_have_only_one_effect()
    {
        await using var h = await Seed();
        var f = await PreviewSample(h);
        var owner = SalesQuote(h, f);
        var order = (await CommitOrder(owner, f, await SourcePlan(owner, f))).Order!;
        var sales = CorrectionSales(h, f);
        var head = await sales.ReadAsync(order.OrderId);
        await using var other = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        async Task<bool> Attempt(Func<Task> run)
        {
            try { await run(); return true; }
            catch (OrderPriceCorrectionException error) when (error.Status is 404 or 409) { return false; }
        }
        var won = await Task.WhenAll(Attempt(() => Consume(h with { Db = other }, f, order, head.Etag)),
            Attempt(() => sales.DiscardAsync(order.OrderId, "双连接", head.Etag, new("取消整单"))));
        Assert.NotEqual(won[0], won[1]);
        Assert.Equal(won[1] ? 1 : 0, (await PreviewBook(h, f)).Releases.Length);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412D1_B3_Changed_fact_blocks_consumption_and_preserves_old_history()
    {
        await using var h = await Seed();
        var f = await CorrectionSample(h);
        await EngineeringAction(h, FormalQuoteOwnerV1.Resource, "acceptance-fact.correct");
        var assessments = new AssessmentFixture();
        var owner = DirectOwner(h, f.Offer.Fixture, evidence: f.Offer.Source, assessments: assessments,
            salesCreation: SalesDraftOwnerFor(h));
        var first = await CommitOrder(owner, f, await TakeOne(owner, f, "原接受"));
        var gap = assessments.Prepare(f.Offer, f.Decision, f.Decision.Fact, false);
        await Correct(owner, await CorrectionPlan(owner, f.Decision, gap));
        var head = await CorrectionSales(h, f).ReadAsync(first.Order!.OrderId);
        await DraftFailure(() => Consume(h, f, first.Order, head.Etag), "QUOTE_ORDER_BINDING_UNPROVEN", 409);
        Assert.Equal(Digest(first), Digest(await owner.RecoverCommand(first.CommandKey, default)));
        Assert.Empty((await PreviewBook(h, f)).Releases);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412D1_C2_Current_department_recovery_and_revoked_or_missing_subkeys_have_identical_bytes()
    {
        await using var h = await Seed();
        var f = await PreviewSample(h);
        var owner = SalesQuote(h, f);
        var plan = await SourcePlan(owner, f);
        var first = await CommitOrder(owner, f, plan);
        var sales = CorrectionSales(h, f);
        await CancelSale(sales, first.Order!.OrderId, "整单废弃");
        var department = Guid.NewGuid();
        h.Db.Sys_Depts.Add(new() { Id = department, DeptCode = "NEW", DeptName = "新销售部", Path = $"/{department}/" });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        Assert.Equal(1, await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_order_owner_v1.department_mappings SET department_id={department}
            WHERE tenant_id={h.Tenant} AND code='SALES'
            """));
        Assert.Equal(Digest(first), Digest(await owner.RecoverCommand(first.CommandKey, default)));
        await using var api = await OrderSourceHttp.Start(h, () => SalesQuote(h, f));
        var absent = await api.Send(Guid.NewGuid(), System.Net.HttpStatusCode.NotFound);
        Assert.Equal(absent, await api.Send(Guid.NewGuid(), System.Net.HttpStatusCode.NotFound, f, plan,
            new { plan.Intent.OrderIntentId, planId = Guid.NewGuid() }));
        await DropIntentAction(h, "customer.evidence.read");
        Assert.Equal(absent, await api.Send(first.CommandKey, System.Net.HttpStatusCode.NotFound));
        Assert.Equal(absent, await api.Send(Guid.NewGuid(), System.Net.HttpStatusCode.NotFound));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412D1_Other_operator_sees_already_created_only_with_current_disclosure()
    {
        await using var h = await Seed();
        var f = await PreviewSample(h);
        var colleague = new CP6.Entity.DomainModels.Sys.Sys_User { UserName = "second-sales-operator", RoleId = 72 };
        h.Db.Sys_Users.Add(colleague);
        h.Db.Sys_RoleDataScopes.Add(new() { RoleId = 72, ResourceKey = EstimateSheetPriceOwnerV2.Resource, ScopeType = 5 });
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        f.Offer.Fixture.Quote.Host.AdditionalOperator = colleague.Id;
        var owner = SalesQuote(h, f);
        var body = await PreviewInput(owner, f);
        var plan = await owner.PreviewOrderSource(f.Root, 1, body, IntentHeaders(Guid.NewGuid()), default);
        var other = DecisionActor(h, colleague.Id);
        var peer = SalesQuote(other, f);
        var second = await peer.PreviewOrderSource(f.Root, 1, body, IntentHeaders(Guid.NewGuid()), default);
        var first = await CommitOrder(owner, f, plan);
        await DraftFailure(() => CommitOrder(peer, f, second), "QUOTE_ORDER_CREATED_BY_OTHER", 409);
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            peer.RecoverCommand(first.CommandKey, default))).Status);
        await DropIntentAction(h, "customer.evidence.read");
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            CommitOrder(peer, f, second))).Status);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412D1_History_Confirmed_then_returned_to_draft_cannot_release()
    {
        await using var h = await Seed();
        var f = await PreviewSample(h);
        var owner = SalesQuote(h, f);
        var original = (await CommitOrder(owner, f, await SourcePlan(owner, f))).Order!;
        // 隔离库注入旧有效版的真实销售快照，再把当前显示退回草稿。正式报价头的确认限制保持不动。
        await using (var tx = await h.Db.Database.BeginTransactionAsync())
        {
            await h.Db.Orders.Where(x => x.Id == original.OrderId).ExecuteUpdateAsync(s => s.SetProperty(x => x.OrderStatus, "CONFIRMED"));
            await OrderSourceFacts.Capture(h.Db, original.Number, "Sales.BeforeConfirm", default);
            await h.Db.Orders.Where(x => x.Id == original.OrderId).ExecuteUpdateAsync(s => s.SetProperty(x => x.OrderStatus, "DRAFT"));
            await tx.CommitAsync();
        }
        var sales = CorrectionSales(h, f);
        await DraftFailure(() => CancelSale(sales, original.OrderId, "退回后仍拒绝"), "ALLOCATION_RELEASE_UNPROVEN", 409);
        Assert.Empty((await PreviewBook(h, f)).Releases);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP0412D1_Successor_keeps_original_adoption_and_revalidates_released_earlier_version()
    {
        await using var h = await Seed();
        var f = await PreviewSample(h);
        var owner = SalesQuote(h, f);
        var q = f.Offer.Fixture.Quote;
        var first = await CommitOrder(owner, f, await SourcePlan(owner, f));
        var sales = CorrectionSales(h, f);
        var cancel = await CancelSale(sales, first.Order!.OrderId, "原单作废");
        f.Offer.Source.Reply("REVOKE_ACCEPTANCE", f.Decision.RecordedAt.AddTicks(10));
        var stop = AcceptanceApi(owner, Guid.NewGuid(), f.Decision.ControlTag);
        var request = (await AcceptancePlan(f.Offer, stop)).Request;
        Assert.Equal("WITHDRAWN", AcceptanceData<QuoteActionReceiptV1>(stop, await stop.Accept(f.Root, 1, request, default)).Status);
        var next = AcceptanceApi(owner, Guid.NewGuid(), f.Offer.Fixture.Seal.ETag);
        AcceptanceData<QuoteActionReceiptV1>(next, await next.Negotiate(f.Root, 1, new("重新协商"), default));
        var draft = await SaveOffer(q with { Created = await owner.ReadAsync(f.Root) });
        var review = await owner.ExecuteAsync(q.Command(draft, "SUBMIT") with { Engineering = q.Technical });
        Assert.Equal(2, (await f.Offer.Fixture.Approve(review)).State.VersionNo);
        Assert.Equal(Digest(first), Digest(await owner.RecoverCommand(first.CommandKey, default)));
        Assert.Equal(cancel with { Replayed = true }, await sales.OriginalAsync(new("COMMAND", cancel.Locator)));
        Assert.Equal("COMMITTED", (await owner.ReadOrderIntent(f.Root, first.Intent.OrderIntentId, default)).State);
        Assert.Equal(1, await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::integer AS "Value" FROM cp6_main_owner_v1.operations
            WHERE tenant_id={h.Tenant} AND owner='Main.Erp.OrderSourceStopped.v1' AND object_ids[4]={first.Order.OrderId}
            """).SingleAsync());
    }
}
