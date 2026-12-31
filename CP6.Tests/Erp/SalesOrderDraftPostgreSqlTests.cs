using System.Data.Common;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Pub;
using CP6.Core.Services.Sys;
using CP6.Tests.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task SalesOrderDraft_migration_provides_versioned_store_without_converting_legacy_orders()
    {
        await using var h = await Seed();
        var storage = await h.Db.Database.SqlQueryRaw<bool>("""
            SELECT to_regclass('cp6_sales_order_draft_v1.roots') IS NOT NULL
               AND to_regclass('cp6_sales_order_draft_v1.revisions') IS NOT NULL
               AND to_regclass('cp6_sales_order_draft_v1.import_previews') IS NOT NULL AS "Value"
            """).SingleAsync();
        Assert.True(storage);
        Assert.Equal("CONFIRMED", (await h.Db.Orders.AsNoTracking().SingleAsync()).OrderStatus);
    }

    private static SalesOrderDraftOwnerV1 SalesDraftOwnerFor(Harness fixture, CP6Context? context = null, FileContentOwnerV1? files = null,
        Microsoft.AspNetCore.DataProtection.IDataProtectionProvider? protection = null)
    {
        var db = context ?? fixture.Db;
        var http = new OperationsHttp { HttpContext = fixture.Http };
        Task<Guid> Actor(CancellationToken _) => Task.FromResult(fixture.User);
        var write = new OrderWriteOwnerV1(db, http, Actor, fixture.Catalog.Capture);
        var read = new OrderReadOwnerV1(db, http, Actor, fixture.Catalog.Capture);
        var catalog = new AuthorizationCatalogStoreV1();
        catalog.RegisterFields("order", [new("UnitPrice", "价格"), new("Amount", "金额")]);
        catalog.RegisterScope("order", "订单", [1, 2, 3, 4, 5], 5);
        foreach (var resource in new[] { "product", "uom-profile", "currency-policy", "plm-engineering-revision", "plm-engineering-product" })
        {
            catalog.RegisterFields(resource, []);
            catalog.RegisterScope(resource, resource, [1, 2, 3, 4, 5], 5);
        }
        catalog.RegisterFields("file-content", [new("Content", "正文"), new("FileName", "文件名")]);
        catalog.RegisterScope("file-content", "文件原件", [1, 2, 3, 4, 5], 5);
        catalog.Seal();
        var operations = new OperationsOwnerV1(db, http, Actor, catalog.Capture);
        // 用例按场景接入已交付的专业读端口。未提供的专业原件保持待补。
        return new(db, write, read, new(db, operations, files!, null!, null!, null!, null!, http), TimeProvider.System, protection);
    }

    private static SalesDraftCreateV1 DraftInput(string intent = "0001-SiMuLaTeD") =>
        new("DIRECT_EVIDENCED", intent, [], null, "D001", "隔离模拟验收");

    private static SalesDraftEvidenceV1 DraftRef(string owner, Guid id, string version, string digest) =>
        new(owner, owner, "1", id.ToString("D"), version, digest);

    private static async Task<(SalesDraftEvidenceV1 Product, SalesDraftEvidenceV1 Unit, SalesDraftEvidenceV1 Currency)> DraftSources(Harness h)
    {
        await GrantProductIdentity(h);
        await GrantUomProfile(h);
        await GrantCurrencyPolicy(h);
        var product = (await ProductIdentity(h).ReadAsync(await SeedIdentityProduct(h))).Reference;
        var unit = (await MakeUnit(Units(h))).Reference;
        var currency = (await MakeCurrency(Currencies(h))).Reference;
        return (DraftRef(product.Owner, product.Id, product.Version, product.Digest),
            DraftRef(unit.Owner, unit.Id, unit.Version, unit.Digest),
            DraftRef(currency.Owner, currency.Id, currency.Version, currency.Digest));
    }

    private static SalesDraftPriceV1 DraftPrice(SalesDraftEvidenceV1 unit, SalesDraftEvidenceV1 currency, string price) =>
        new(unit, "1", price, currency, [], null, currency, null);

    private static async Task<OrderPriceCorrectionException> DraftFailure(Func<Task> call, string code, int status)
    {
        var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(call);
        Assert.Equal(status, error.Status);
        Assert.Equal(code, error.Message);
        return error;
    }

    [CurrentPermissionPostgresFact]
    public async Task SalesOrderDraft_is_draft_has_no_execution_effect_and_keeps_original_key()
    {
        await using var h = await Seed();
        await GrantOrderWrites(h);
        var owner = SalesDraftOwnerFor(h);
        const string key = "0001-Original";
        var create = DraftInput();
        var result = await owner.CreateAsync(key, create);
        var head = await owner.ReadAsync(result.TargetId);
        Assert.Equal("DRAFT", head.Lifecycle);
        Assert.Equal("1", head.EditingVersion);
        Assert.Null(head.EffectiveVersion);
        Assert.Empty(head.Draft!.Lines);
        Assert.Contains(head.MissingConditions, condition => condition.ConditionId == "LINE_REQUIRED" &&
            condition.BlockedActions.SequenceEqual(["CONFIRM"]));
        Assert.Equal("ORDER_DRAFT_CONFIRM_INCOMPLETE",
            Assert.Throws<OrderPriceCorrectionException>(() => SalesOrderDraftOwnerV1.RequireCompleteForConfirm(create, head.Draft)).Message);
        Assert.Equal("DRAFT", await h.Db.Orders.Where(row => row.Id == result.TargetId).Select(row => row.OrderStatus).SingleAsync());
        Assert.False(await h.Db.OrderDetails.AnyAsync(row => row.WebOrderNo == head.OrderNumber));
        Assert.False(await h.Db.WorkOrders.AnyAsync(row => row.WebOrderNo == head.OrderNumber));
        Assert.False(await h.Db.OutboundOrders.AnyAsync(row => row.WebOrderNo == head.OrderNumber));
        Assert.Null(await h.Service.GetByWebOrderNoAsync(head.OrderNumber));
        await DraftFailure(() => h.Service.UpdateAsync(head.OrderNumber, NewOrder(), null), "ORDER_DRAFT_NOT_FOUND", 404);
        var replay = await owner.CreateAsync(key, create);
        Assert.True(replay.Replayed);
        Assert.Equal(result.TargetId, replay.TargetId);
        Assert.Equal(key, replay.Locator.CommandKey);
        await DraftFailure(() => owner.CreateAsync(key, create with { Reason = "不同原文" }), "ORDER_DRAFT_KEY_REUSED", 409);
        await DraftFailure(() => owner.CreateAsync("0001-New-Key", create), "ORDER_DRAFT_SOURCE_INTENT_EXISTS", 409);
        var other = await owner.CreateAsync("0001-original", create with { SourceIntentKey = "1-SiMuLaTeD" });
        Assert.NotEqual(result.TargetId, other.TargetId);
        var discarded = await owner.DiscardAsync(result.TargetId, "discard", head.Etag, new("作废纯草稿"));
        Assert.False(discarded.CanOpen);
        await DraftFailure(() => owner.ReadAsync(result.TargetId), "ORDER_DRAFT_NOT_FOUND", 404);
        Assert.Equal(discarded.TargetVersion, (await owner.OriginalAsync(new("COMMAND", discarded.Locator))).TargetVersion);
    }

    [CurrentPermissionPostgresFact]
    public async Task SalesOrderDraft_accepts_later_exact_source_evidence_without_replacing_order_intent_or_history()
    {
        await using var h = await Seed();
        await GrantOrderWrites(h);
        var bytes = "SIMULATED 销售来源凭证"u8.ToArray();
        var fileInput = await ContentInput(h, bytes);
        var files = ContentOwner(h, new ContentStore(), new ContentInspector());
        await files.UploadAsync(fileInput, new MemoryStream(bytes));
        var artifact = (await files.ReadAsync(fileInput.FileId)).ContentRef;
        var reference = DraftRef(artifact.Owner, artifact.Id, artifact.Version, artifact.Digest);
        var owner = SalesDraftOwnerFor(h, files: files);
        var input = DraftInput("0007-销售凭证");
        var created = await owner.CreateAsync("new-without-evidence", input);
        var initial = await owner.ReadAsync(created.TargetId);
        Assert.Contains(initial.MissingConditions, row => row.ConditionId == "SOURCE_EVIDENCE_REQUIRED");

        SalesDraftSaveV1 Edit(string version, params SalesDraftEvidenceV1[] references)
        {
            var json = JsonSerializer.SerializeToUtf8Bytes(new { EditingVersion = version, SupplementalSourceEvidence = references });
            return JsonSerializer.Deserialize<SalesDraftSaveV1>(json)!;
        }
        var bad = reference with { ContentDigest = new string('a', 64) };
        await DraftFailure(() => owner.SaveAsync(created.TargetId, "bad-evidence", initial.Etag, Edit("1", bad)),
            "ORDER_DRAFT_NOT_FOUND", 404);
        Assert.Equal(initial.Etag, (await owner.ReadAsync(created.TargetId)).Etag);
        await owner.SaveAsync(created.TargetId, "add-evidence", initial.Etag, Edit("1", reference));
        var edited = await owner.ReadAsync(created.TargetId);
        Assert.DoesNotContain(edited.MissingConditions, row => row.ConditionId == "SOURCE_EVIDENCE_REQUIRED");

        var fields = new[] { "sourceIntentKey", "sourceEvidenceRefs" };
        var old = await owner.ReadDetailsAsync(created.TargetId, new("1", null, null, fields));
        Assert.Empty(Assert.IsType<SalesDraftEvidenceV1[]>(old.Fields["sourceEvidenceRefs"]));
        Assert.Equal(input.SourceIntentKey, old.Fields["sourceIntentKey"]);
        await owner.SaveAsync(created.TargetId, "clear-supplement", edited.Etag, Edit("2"));
        var history = await owner.ReadDetailsAsync(created.TargetId, new("2", null, null, fields));
        Assert.Equal(reference, Assert.Single(Assert.IsType<SalesDraftEvidenceV1[]>(history.Fields["sourceEvidenceRefs"])));
        Assert.Contains((await owner.ReadAsync(created.TargetId)).MissingConditions, row => row.ConditionId == "SOURCE_EVIDENCE_REQUIRED");
    }

    [CurrentPermissionPostgresFact]
    public async Task SalesOrderDraft_maintains_distinct_product_lines_and_stable_schedules_through_edit()
    {
        await using var h = await Seed();
        await GrantOrderWrites(h);
        var (product, unit, currency) = await DraftSources(h);
        var owner = SalesDraftOwnerFor(h);
        var created = await owner.CreateAsync("create", DraftInput());
        var head = await owner.ReadAsync(created.TargetId);
        var qty = new SalesDraftQuantityV1("2.000001", unit);
        await owner.SaveAsync(head.OrderId, "lines", head.Etag, head.Draft! with
        {
            Currency = currency,
            Lines = [new(null, 1, "GOODS", product, qty, DraftPrice(unit, currency, "12.000001"), null),
                     new(null, 2, "GOODS", product, qty, DraftPrice(unit, currency, "23"), null)]
        });
        head = await owner.ReadAsync(head.OrderId);
        var (first, second) = (head.Draft!.Lines[0], head.Draft.Lines[1]);
        Assert.NotEqual(first.OrderLineId, second.OrderLineId);
        Assert.Equal(first.Item, second.Item);
        Assert.NotEqual(first.PriceTerms!.UnitPrice, second.PriceTerms!.UnitPrice);

        await owner.SaveAsync(head.OrderId, "shares", head.Etag, head.Draft with
        {
            Schedules = [new(null, first.OrderLineId!.Value, qty, null, null, null),
                         new(null, second.OrderLineId!.Value, qty, null, null, null)]
        });
        head = await owner.ReadAsync(head.OrderId);
        var original = head.Draft!;
        Assert.All(original.Schedules, schedule => Assert.NotNull(schedule.ScheduleId));
        await owner.SaveAsync(head.OrderId, "reorder", head.Etag, original with
        {
            Lines = [first with { DisplaySequence = 2 }, second with { DisplaySequence = 1 }],
            Schedules = [original.Schedules[1], original.Schedules[0]]
        });
        var edited = await owner.ReadAsync(head.OrderId);
        Assert.Equal([second.OrderLineId, first.OrderLineId], edited.Draft!.Lines.Select(line => line.OrderLineId));
        Assert.Equal(original.Schedules.Select(schedule => schedule.ScheduleId).Order(),
            edited.Draft.Schedules.Select(schedule => schedule.ScheduleId).Order());
        Assert.Equal("2.000001", edited.Draft.Schedules[0].Quantity.Value);
    }

    private static byte[] DraftCsv(params string[][] rows)
    {
        var builder = new StringBuilder("rowKey,lineKind,item,quantity,priceTerms,scheduleQuantity,requiredDate,supplyTarget,sourceLine\n");
        foreach (var row in rows)
        {
            builder.AppendJoin(',', row.Select(cell => "\"" + cell.Replace("\"", "\"\"", StringComparison.Ordinal) + "\""));
            builder.Append('\n');
        }
        return Encoding.UTF8.GetBytes(builder.ToString());
    }

    private static string[] DraftCsvRow(string key, SalesDraftEvidenceV1 product, SalesDraftEvidenceV1 unit, string value, string price,
        SalesDraftEvidenceV1 currency)
    {
        var wire = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var qty = JsonSerializer.Serialize(new SalesDraftQuantityV1(value, unit), wire);
        return [key, "GOODS", JsonSerializer.Serialize(product, wire), qty,
            JsonSerializer.Serialize(DraftPrice(unit, currency, price), wire), qty, "", "", ""];
    }

    [CurrentPermissionPostgresFact]
    public async Task SalesOrderDraft_import_one_bad_row_leaves_zero_effect_and_valid_batch_replays_across_preview()
    {
        var journalFault = new DraftJournalFault();
        await using var h = await Seed(journalFault);
        await GrantOrderWrites(h);
        var (product, unit, currency) = await DraftSources(h);
        var owner = SalesDraftOwnerFor(h);
        var original = await owner.CreateAsync("create", DraftInput());
        var head = await owner.ReadAsync(original.TargetId);
        var valid = DraftCsvRow("0001", product, unit, "2.000001", "10", currency);
        var bad = DraftCsvRow("0002", product, unit, "1E3", "20", currency);
        var validSecond = DraftCsvRow("0002", product, unit, "2", "20", currency);
        var denied = await owner.PreviewAsync(head.OrderId, head.Etag, "simulated.csv", DraftCsv(valid, bad));
        Assert.Equal(2, denied.RowCount);
        Assert.Equal(3, Assert.Single(denied.Errors).Row);
        await DraftFailure(() => owner.ConfirmImportAsync(head.OrderId, "reject", head.Etag,
            new(denied.PreviewId, denied.OriginalDigest)), "ORDER_DRAFT_IMPORT_BATCH_INVALID", 422);
        var still = await owner.ReadAsync(head.OrderId);
        Assert.Equal(head.Etag, still.Etag);
        Assert.Empty(still.Draft!.Lines);
        Assert.Empty(still.Draft.Schedules);
        await DraftFailure(() => owner.OriginalAsync(new("COMMAND", new("ORD_DRAFT_IMPORT_CONFIRM", "reject"))),
            "ORDER_DRAFT_NOT_FOUND", 404);

        var ready = await owner.PreviewAsync(head.OrderId, head.Etag, "simulated.csv", DraftCsv(valid, validSecond));
        Assert.Empty(ready.Errors);
        Assert.Equal("4.000001", Assert.Single(ready.QuantityTotals).ExactValue);
        await DraftFailure(() => owner.ConfirmImportAsync(head.OrderId, "bad-digest", head.Etag,
            new(ready.PreviewId, new string('a', 64))), "ORDER_DRAFT_VERSION_STALE", 412);
        journalFault.Armed = true;
        await DraftFailure(() => owner.ConfirmImportAsync(head.OrderId, "apply", head.Etag,
            new(ready.PreviewId, ready.OriginalDigest)), "SIMULATED_JOURNAL_REJECTED", 422);
        Assert.Equal(head.Etag, (await owner.ReadAsync(head.OrderId)).Etag);
        await DraftFailure(() => owner.OriginalAsync(new("COMMAND", new("ORD_DRAFT_IMPORT_CONFIRM", "apply"))),
            "ORDER_DRAFT_NOT_FOUND", 404);
        var result = await owner.ConfirmImportAsync(head.OrderId, "apply", head.Etag, new(ready.PreviewId, ready.OriginalDigest));
        var replay = await owner.ConfirmImportAsync(head.OrderId, "apply", head.Etag, new(ready.PreviewId, ready.OriginalDigest));
        Assert.True(replay.Replayed);
        Assert.Equal(result.TargetVersion, replay.TargetVersion);
        var now = await owner.ReadAsync(head.OrderId);
        Assert.Equal(2, now.Draft!.Lines.Length);
        Assert.Equal(2, now.Draft.Schedules.Length);
        Assert.Equal(2, now.Draft.Schedules.Select(share => share.ScheduleId).Distinct().Count());
        Assert.Null(now.EffectiveVersion);
        var origin = await h.Db.Database.SqlQuery<byte[]>($"""
            SELECT snapshot AS "Value" FROM cp6_sales_order_draft_v1.revisions
            WHERE tenant_id={h.Tenant} AND order_id={head.OrderId} AND version_no=2
            """).SingleAsync();
        using var saved = JsonDocument.Parse(origin);
        Assert.Equal(["0001", "0002"], saved.RootElement.GetProperty("Imports").EnumerateArray()
            .Select(item => item.GetProperty("RowKey").GetString()));
        var detail = await owner.ReadDetailsAsync(head.OrderId, new("2", now.Draft.Lines[0].OrderLineId,
            now.Draft.Schedules[0].ScheduleId, ["importRowKey", "importBatchKey", "unitPrice"]));
        Assert.Equal("0001", detail.Fields["importRowKey"]);
        Assert.Equal(ready.PreviewId, detail.Fields["importBatchKey"]);
        Assert.Equal("10", detail.Fields["unitPrice"]);
    }

    private sealed class DraftJournalFault : DbCommandInterceptor
    {
        internal bool Armed;

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Armed && command.CommandText.Contains("INSERT INTO cp6_main_owner_v1.operations", StringComparison.Ordinal))
            {
                Armed = false;
                throw new OrderPriceCorrectionException("SIMULATED_JOURNAL_REJECTED", 422);
            }
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task SalesOrderDraft_same_expected_head_has_one_winner_and_lost_commit_recovers_original()
    {
        var lost = new CommitFault();
        await using var h = await Seed(lost);
        await GrantOrderWrites(h);
        await using var connection2 = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        var owner = SalesDraftOwnerFor(h);
        var competitor = SalesDraftOwnerFor(h, connection2);
        var first = await owner.CreateAsync("create", DraftInput());
        var head = await owner.ReadAsync(first.TargetId);
        async Task<int> Attempt(SalesOrderDraftOwnerV1 writer, string key)
        {
            try { await writer.SaveAsync(first.TargetId, key, head.Etag, head.Draft! with { Notes = key }); return 200; }
            catch (OrderPriceCorrectionException error) { return error.Status; }
        }
        Assert.Equal([200, 412], (await Task.WhenAll(Attempt(owner, "one"), Attempt(competitor, "two"))).Order());
        var winner = await owner.ReadAsync(first.TargetId);
        Assert.Equal("2", winner.EditingVersion);
        lost.Armed = true;
        await DraftFailure(() => owner.SaveAsync(first.TargetId, "lost", winner.Etag, winner.Draft! with { Notes = "持久原结果" }),
            "ORDER_DRAFT_OUTCOME_UNKNOWN", 503);
        var recovered = await competitor.OriginalAsync(new("COMMAND", new("ORD_DRAFT_SAVE", "lost")));
        Assert.Equal(first.TargetId, recovered.TargetId);
        Assert.Equal("3", recovered.TargetVersion);
        Assert.Equal("持久原结果", (await competitor.ReadAsync(first.TargetId)).Draft!.Notes);
    }

    private sealed class DraftSerializationFault : DbTransactionInterceptor
    {
        internal bool Armed;
        internal int Attempts;

        public override ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction,
            TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            if (Armed && Attempts++ == 0)
                throw new PostgresException("SIMULATED serialization failure", "ERROR", "ERROR", "40001");
            return base.TransactionCommittingAsync(transaction, eventData, result, cancellationToken);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task SalesOrderDraft_40001_restarts_the_whole_original_command()
    {
        var fault = new DraftSerializationFault();
        await using var h = await Seed(fault);
        await GrantOrderWrites(h);
        var owner = SalesDraftOwnerFor(h);
        var first = await owner.CreateAsync("create", DraftInput());
        var head = await owner.ReadAsync(first.TargetId);
        fault.Armed = true;
        var saved = await owner.SaveAsync(head.OrderId, "retry", head.Etag, head.Draft! with { Notes = "同原键重试" });
        fault.Armed = false;
        Assert.Equal(2, fault.Attempts);
        Assert.Equal("2", saved.TargetVersion);
        Assert.Equal(2L, await h.Db.Database.SqlQuery<long>($"""
            SELECT COUNT(*) AS "Value" FROM cp6_sales_order_draft_v1.revisions WHERE tenant_id={h.Tenant} AND order_id={head.OrderId}
            """).SingleAsync());
        Assert.True((await owner.OriginalAsync(new("COMMAND", saved.Locator))).Replayed);
    }

    [CurrentPermissionPostgresFact]
    public async Task SalesOrderDraft_formal_and_externally_referenced_schedules_are_protected_and_abandon_keeps_effective()
    {
        await using var h = await Seed();
        await GrantOrderWrites(h);
        var (product, unit, currency) = await DraftSources(h);
        var owner = SalesDraftOwnerFor(h);
        var result = await owner.CreateAsync("create", DraftInput());
        var head = await owner.ReadAsync(result.TargetId);
        var file = DraftCsv(DraftCsvRow("001", product, unit, "2", "8", currency), DraftCsvRow("002", product, unit, "3", "9", currency));
        var preview = await owner.PreviewAsync(head.OrderId, head.Etag, "simulated.csv", file);
        await owner.ConfirmImportAsync(head.OrderId, "import", head.Etag, new(preview.PreviewId, preview.OriginalDigest));
        head = await owner.ReadAsync(head.OrderId);
        var first = head.Draft!.Schedules[0];
        var second = head.Draft.Schedules[1];
        await using (var tx = await h.Db.Database.BeginTransactionAsync())
        {
            // 模拟的外部 Owner 由隔离测试事务提供，验证登记随调用方回滚。
            await owner.EnlistScheduleReference(tx.GetDbTransaction(), head.OrderId, 2, first.OrderLineId, first.ScheduleId!.Value,
                "SIMULATED-PLANNING", "0001");
            await tx.RollbackAsync();
        }
        Assert.False(await h.Db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_sales_order_draft_v1.schedule_references
            WHERE tenant_id={h.Tenant} AND order_id={head.OrderId}) AS "Value"
            """).SingleAsync());
        await using (var tx = await h.Db.Database.BeginTransactionAsync())
        {
            await owner.EnlistScheduleReference(tx.GetDbTransaction(), head.OrderId, 2, first.OrderLineId, first.ScheduleId!.Value,
                "SIMULATED-PLANNING", "0001");
            await tx.CommitAsync();
        }
        await DraftFailure(() => owner.SaveAsync(head.OrderId, "remove-referenced", head.Etag, head.Draft with { Schedules = [second] }),
            "ORDER_DRAFT_SCHEDULE_IN_USE", 409);
        Assert.Equal(head.Etag, (await owner.ReadAsync(head.OrderId)).Etag);

        // 模拟 WP04-16 的正式应用原件。这里只验证草稿 Owner 的有效版隔离。
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_sales_order_draft_v1.roots SET effective_version=2 WHERE tenant_id={h.Tenant} AND order_id={head.OrderId}
            """);
        await DraftFailure(() => owner.SaveAsync(head.OrderId, "remove-formal", head.Etag, head.Draft with { Schedules = [first] }),
            "ORDER_DRAFT_SCHEDULE_IN_USE", 409);
        await owner.SaveAsync(head.OrderId, "edit", head.Etag, head.Draft with { Notes = "候选" });
        var edit = await owner.ReadAsync(head.OrderId);
        Assert.Equal("2", edit.EffectiveVersion);
        Assert.Equal("3", edit.EditingVersion);
        Assert.Null(edit.Effective!.Notes);
        Assert.Equal("候选", edit.Draft!.Notes);
        await owner.DiscardAsync(head.OrderId, "discard", edit.Etag, new("放弃候选"));
        var after = await owner.ReadAsync(head.OrderId);
        Assert.Null(after.Draft);
        Assert.Equal("2", after.EffectiveVersion);
        Assert.Equal([first.ScheduleId, second.ScheduleId], after.Effective!.Schedules.Select(item => item.ScheduleId));
    }

    [CurrentPermissionPostgresFact]
    public async Task SalesOrderDraft_actual_program_hides_missing_and_unreadable_drafts_receipts_and_conflicts()
    {
        await using var h = await Seed();
        await GrantOrderWrites(h);
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!);
        var cookies = await Login(host, h);
        const string root = "api/main/v1/sales-orders";
        HttpRequestMessage Create(object body, string key)
        {
            var request = OperationsRequest(cookies, HttpMethod.Post, root, body);
            request.Headers.Add("Idempotency-Key", key);
            return request;
        }
        var input = DraftInput();
        using (var forced = await host.Send(Create(new { input.SourceKind, input.SourceIntentKey, input.SourceEvidence,
                   input.ReferenceOrder, input.SalesOrganization, input.Reason, lifecycle = "CONFIRMED" }, "force")))
            Assert.Equal(HttpStatusCode.BadRequest, forced.StatusCode);
        using var created = await host.Send(Create(input, "original"));
        Assert.True(created.IsSuccessStatusCode, await OperationsFailure(created));
        var outcome = (await created.Content.ReadFromJsonAsync<SalesDraftReceiptV1>())!;

        var missingId = Guid.NewGuid();
        using var absent = await host.Send(OperationsRequest(cookies, HttpMethod.Get, $"{root}/{missingId:D}/draft"));
        Assert.Equal(HttpStatusCode.NotFound, absent.StatusCode);
        var bytes = await absent.Content.ReadAsByteArrayAsync();
        await h.Db.Sys_RoleFieldPerms.AddAsync(new() { RoleId = 72, ResourceKey = "order", FieldName = "UnitPrice", Access = 3 });
        await h.Db.SaveChangesAsync();
        using var hidden = await host.Send(OperationsRequest(cookies, HttpMethod.Get, $"{root}/{outcome.TargetId:D}/draft"));
        using var conflict = await host.Send(Create(input with { Reason = "异体" }, "original"));
        using var replay = await host.Send(OperationsRequest(cookies, HttpMethod.Post, $"{root}/command-results/query",
            new SalesDraftReceiptQueryV1("COMMAND", outcome.Locator)));
        foreach (var response in new[] { hidden, conflict, replay })
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal(bytes, await response.Content.ReadAsByteArrayAsync());
        }
        await h.Db.Sys_RoleFieldPerms.ExecuteDeleteAsync();
        using var restored = await host.Send(OperationsRequest(cookies, HttpMethod.Post, $"{root}/command-results/query",
            new SalesDraftReceiptQueryV1("COMMAND", outcome.Locator)));
        Assert.True(restored.IsSuccessStatusCode, await OperationsFailure(restored));
        Assert.Equal(outcome.TargetId, (await restored.Content.ReadFromJsonAsync<SalesDraftReceiptV1>())!.TargetId);
    }

    [CurrentPermissionPostgresFact]
    public async Task SalesOrderDraft_R2_missing_exact_revision_and_revoked_access_have_identical_404()
    {
        await using var h = await Seed();
        await GrantOrderWrites(h);
        var owner = SalesDraftOwnerFor(h);
        var created = await owner.CreateAsync("r2-details-create", DraftInput());
        var view = await owner.ReadAsync(created.TargetId);
        var key = "r2-details-save";
        await owner.SaveAsync(view.OrderId, key, view.Etag, view.Draft!);
        var missingId = Guid.NewGuid();

        Task<string> WrittenFacts() => h.Db.Database.SqlQueryRaw<string>("""
            SELECT jsonb_build_array(
                (SELECT jsonb_agg(to_jsonb(r) ORDER BY r.order_id) FROM cp6_sales_order_draft_v1.roots r),
                (SELECT jsonb_agg(to_jsonb(v) ORDER BY v.order_id,v.version_no) FROM cp6_sales_order_draft_v1.revisions v),
                (SELECT COUNT(*) FROM cp6_sales_order_draft_v1.import_previews),
                (SELECT COUNT(*) FROM cp6_sales_order_draft_v1.schedule_references),
                (SELECT COUNT(*) FROM cp6_main_owner_v1.operations)
            )::text AS "Value"
            """).SingleAsync();
        var before = await WrittenFacts();
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!);
        var cookies = await Login(host, h);
        const string root = "api/main/v1/sales-orders";
        HttpRequestMessage Details(Guid id, string revision) => OperationsRequest(cookies, HttpMethod.Post,
            $"{root}/{id:D}/details/query", new SalesDraftDetailQueryV1(revision, null, null, ["orderNumber"]));
        HttpRequestMessage Edit(Guid id)
        {
            var request = OperationsRequest(cookies, HttpMethod.Put, $"{root}/{id:D}/draft", view.Draft!);
            request.Headers.Add("Idempotency-Key", key);
            request.Headers.Add("If-Match", view.Etag);
            return request;
        }

        using var historical = await host.Send(Details(view.OrderId, "1"));
        Assert.Equal(HttpStatusCode.OK, historical.StatusCode);
        using var missingRevision = await host.Send(Details(view.OrderId, "3"));
        using var missingOrder = await host.Send(Details(missingId, "1"));
        using var missingReplayTarget = await host.Send(Edit(missingId));
        await h.Db.Sys_RoleFieldPerms.AddAsync(new() { RoleId = 72, ResourceKey = "order", FieldName = "UnitPrice", Access = 3 });
        await h.Db.SaveChangesAsync();
        using var hiddenRevision = await host.Send(Details(view.OrderId, "1"));
        using var hiddenEdit = await host.Send(Edit(view.OrderId));

        Assert.Equal(HttpStatusCode.NotFound, hiddenRevision.StatusCode);
        var body = await hiddenRevision.Content.ReadAsByteArrayAsync();
        foreach (var response in new[] { missingRevision, missingOrder, missingReplayTarget, hiddenEdit })
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal(body, await response.Content.ReadAsByteArrayAsync());
        }
        Assert.Equal(before, await WrittenFacts());

        // 在隔离库模拟已持久化指针命中的损坏原件。
        await h.Db.Sys_RoleFieldPerms.ExecuteDeleteAsync();
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_sales_order_draft_v1.revisions (tenant_id,order_id,version_no,actor_id,snapshot)
            VALUES ({h.Tenant},{view.OrderId},3,{h.User},convert_to('null','UTF8'))
            """);
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_sales_order_draft_v1.roots SET head_version=3,editing_version=3
            WHERE tenant_id={h.Tenant} AND order_id={view.OrderId}
            """);
        using var corrupt = await host.Send(Details(view.OrderId, "3"));
        Assert.Equal(HttpStatusCode.ServiceUnavailable, corrupt.StatusCode);
        Assert.Contains("ORDER_DRAFT_ORIGINAL_UNAVAILABLE", await corrupt.Content.ReadAsStringAsync());
    }

    private sealed class DraftRootLockCounter : DbCommandInterceptor
    {
        internal int Count { get; private set; }

        private void CountRoot(DbCommand command)
        {
            if (command.CommandText.Contains("FROM public.\"T_Order\"", StringComparison.Ordinal)
                && command.CommandText.Contains("FOR UPDATE", StringComparison.Ordinal))
                Count++;
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            CountRoot(command);
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            CountRoot(command);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task SalesOrderDraft_R2_schedule_registrations_reuse_root_lock_until_savepoint_rollback()
    {
        var locks = new DraftRootLockCounter();
        await using var h = await Seed(locks);
        await GrantOrderWrites(h);
        var (product, unit, currency) = await DraftSources(h);
        var owner = SalesDraftOwnerFor(h);
        var created = await owner.CreateAsync("r2-lock-create", DraftInput());
        var view = await owner.ReadAsync(created.TargetId);
        var preview = await owner.PreviewAsync(view.OrderId, view.Etag, "simulated.csv",
            DraftCsv(DraftCsvRow("001", product, unit, "1", "7", currency)));
        await owner.ConfirmImportAsync(view.OrderId, "r2-lock-import", view.Etag, new(preview.PreviewId, preview.OriginalDigest));
        var schedule = Assert.Single((await owner.ReadAsync(view.OrderId)).Draft!.Schedules);
        var scheduleId = schedule.ScheduleId!.Value;
        var before = locks.Count;

        await using var tx = await h.Db.Database.BeginTransactionAsync();
        Task Register(string key) => owner.EnlistScheduleReference(tx.GetDbTransaction(), view.OrderId, 2,
            schedule.OrderLineId, scheduleId, "SIMULATED-PLANNING", key);
        await tx.CreateSavepointAsync("before_reference");
        await Register("first");
        await Register("second");
        Assert.Equal(1, locks.Count - before);
        await tx.RollbackToSavepointAsync("before_reference");
        await Register("first");
        Assert.Equal(2, locks.Count - before);
        await Register("second");
        Assert.Equal(2, locks.Count - before);
        await DraftFailure(() => owner.EnlistScheduleReference(tx.GetDbTransaction(), view.OrderId, 3, schedule.OrderLineId,
            scheduleId, "SIMULATED-PLANNING", "missing"), "ORDER_DRAFT_NOT_FOUND", 404);
        await DraftFailure(() => owner.EnlistScheduleReference(tx.GetDbTransaction(), view.OrderId, 1, schedule.OrderLineId,
            scheduleId, "SIMULATED-PLANNING", "historical"), "ORDER_DRAFT_VERSION_STALE", 412);
        await tx.CommitAsync();
    }

    [CurrentPermissionPostgresFact]
    public async Task SalesOrderDraft_R2_rejects_cross_order_etag_and_accepts_the_same_order_etag()
    {
        await using var h = await Seed();
        await GrantOrderWrites(h);
        var owner = SalesDraftOwnerFor(h);
        var first = await owner.CreateAsync("r2-first", DraftInput("R2-FIRST"));
        var second = await owner.CreateAsync("r2-second", DraftInput("R2-SECOND"));
        var a = await owner.ReadAsync(first.TargetId);
        var b = await owner.ReadAsync(second.TargetId);
        Assert.Equal(a.EditingVersion, b.EditingVersion);

        await DraftFailure(() => owner.SaveAsync(b.OrderId, "r2-edit", a.Etag, b.Draft!), "ORDER_DRAFT_VERSION_STALE", 412);
        Assert.Equal(b.Etag, (await owner.ReadAsync(b.OrderId)).Etag);
        Assert.Equal($"\"ORD1:{a.OrderId:D}:AAAAAAAAAAE\"", a.Etag);

        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!);
        var cookies = await Login(host, h);
        var route = $"api/main/v1/sales-orders/{b.OrderId:D}/draft";
        using var loaded = await host.Send(OperationsRequest(cookies, HttpMethod.Get, route));
        Assert.Equal(HttpStatusCode.OK, loaded.StatusCode);
        Assert.Equal(b.Etag, loaded.Headers.ETag?.ToString());
        async Task<HttpResponseMessage> Save(params string[] tags)
        {
            using var request = OperationsRequest(cookies, HttpMethod.Put, route, b.Draft!);
            request.Headers.Add("Idempotency-Key", "r2-edit");
            Assert.True(request.Headers.TryAddWithoutValidation("If-Match", tags));
            return await host.Send(request);
        }
        using var wildcard = await Save("*");
        using var weak = await Save("W/" + b.Etag);
        using var multiple = await Save(b.Etag, a.Etag);
        foreach (var response in new[] { wildcard, weak, multiple })
            Assert.Equal(HttpStatusCode.PreconditionFailed, response.StatusCode);
        using var saved = await Save(b.Etag);
        Assert.True(saved.IsSuccessStatusCode, await OperationsFailure(saved));
        Assert.Equal("2", (await saved.Content.ReadFromJsonAsync<SalesDraftReceiptV1>())!.TargetVersion);
        await DraftFailure(() => owner.SaveAsync(a.OrderId, "r2-edit", a.Etag, a.Draft!), "ORDER_DRAFT_KEY_REUSED", 409);
    }

    [Fact]
    public void SalesOrderDraft_import_does_not_evaluate_csv_xlsx_formulas_macros_or_external_parts()
    {
        var csv = DraftCsv(["=SUM(1,1)", "GOODS", "", "", "", "", "", "", ""]);
        Assert.Equal("ORDER_DRAFT_IMPORT_ACTIVE_CONTENT", Assert.Single(SalesOrderDraftImportFileV1.Parse("safe.csv", csv)).Error);
        var formula = DraftWorkbook(formula: true);
        Assert.Equal("ORDER_DRAFT_IMPORT_ACTIVE_CONTENT", Assert.Single(SalesOrderDraftImportFileV1.Parse("safe.xlsx", formula)).Error);
        foreach (var name in new[] { "xl/vbaProject.bin", "xl/externalLinks/externalLink1.xml" })
            Assert.Equal("ORDER_DRAFT_IMPORT_ACTIVE_CONTENT", Assert.Throws<OrderPriceCorrectionException>(
                () => SalesOrderDraftImportFileV1.Parse("active.xlsx", DraftWorkbook(additional: name))).Message);
        Assert.Equal("0002", Assert.Single(SalesOrderDraftImportFileV1.Parse("safe.xlsx", DraftWorkbook())).Key);
    }

    private static byte[] DraftWorkbook(bool formula = false, string? additional = null)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string path, string xml)
            {
                using var writer = new StreamWriter(zip.CreateEntry(path).Open(), new UTF8Encoding(false));
                writer.Write(xml);
            }
            Add("[Content_Types].xml", """<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"/>""");
            Add("xl/workbook.xml", """
                <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"
                          xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
                  <sheets><sheet name="Simulated" sheetId="1" r:id="rId1"/></sheets>
                </workbook>
                """);
            Add("xl/_rels/workbook.xml.rels", """
                <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
                  <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet"
                    Target="worksheets/sheet1.xml"/>
                </Relationships>
                """);
            var headings = "rowKey,lineKind,item,quantity,priceTerms,scheduleQuantity,requiredDate,supplyTarget,sourceLine".Split(',');
            var header = string.Concat(headings.Select((value, index) => $"<c r=\"{(char)('A' + index)}1\" t=\"inlineStr\"><is><t>{value}</t></is></c>"));
            var cell = formula ? "<c r=\"A2\"><f>1+1</f><v>2</v></c>" : "<c r=\"A2\" t=\"inlineStr\"><is><t>0002</t></is></c>";
            Add("xl/worksheets/sheet1.xml", $"""
                <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData>
                <row r="1">{header}</row><row r="2">{cell}</row></sheetData></worksheet>
                """);
            if (additional is not null) Add(additional, "SIMULATED");
        }
        return stream.ToArray();
    }

    [CurrentPermissionPostgresFact]
    public async Task SalesOrderDraft_forward_migration_preserves_native_orders_and_derives_direct_grants()
    {
        var name = await server.CreateIsolatedDatabaseAsync("20261206234040_CreditPolicyRegistryV1");
        await using var h = await SeedForDatabase(name);
        var suffix = Guid.NewGuid().ToString("N")[..12];
        var viewer = "sim_sales_view_" + suffix;
        var writer = "sim_sales_write_" + suffix;
        var member = "sim_sales_member_" + suffix;
        await h.Db.Database.ExecuteSqlRawAsync($"""
            CREATE ROLE {viewer}; CREATE ROLE {writer}; CREATE ROLE {member};
            GRANT {writer} TO {member};
            GRANT USAGE ON SCHEMA public TO {viewer},{writer};
            GRANT SELECT ON public."T_Order",public."T_OrderDetail" TO {viewer},{writer};
            GRANT INSERT,UPDATE ON public."T_Order" TO {writer};
            GRANT USAGE ON SCHEMA cp6_main_owner_v1 TO {writer};
            GRANT SELECT,INSERT ON cp6_main_owner_v1.operations TO {writer};
            """);
        Task<string> Legacy() => h.Db.Database.SqlQuery<string>($"""
            SELECT to_jsonb(x)::text AS "Value" FROM public."T_Order" x WHERE x."TenantId"={h.Tenant} AND x."WebOrderNo"={h.Number}
            """).SingleAsync();
        var before = await Legacy();
        await h.Db.GetService<IMigrator>().MigrateAsync();
        Assert.Equal(before, await Legacy());
        Assert.True(await h.Db.Database.SqlQuery<bool>($"""
            SELECT has_column_privilege({viewer},'cp6_sales_order_draft_v1.revisions','version_no','SELECT')
               AND NOT has_column_privilege({viewer},'cp6_sales_order_draft_v1.revisions','snapshot','SELECT')
               AND NOT has_table_privilege({viewer},'cp6_sales_order_draft_v1.import_previews','SELECT')
               AND NOT has_column_privilege({viewer},'cp6_sales_order_draft_v1.roots','source_input','SELECT')
               AND NOT has_column_privilege({viewer},'cp6_sales_order_draft_v1.roots','original_operation','SELECT')
               AND has_column_privilege({member},'cp6_sales_order_draft_v1.roots','source_input','SELECT')
               AND has_column_privilege({member},'cp6_sales_order_draft_v1.revisions','snapshot','SELECT')
               AND has_table_privilege({member},'cp6_sales_order_draft_v1.import_previews','SELECT')
               AND has_table_privilege({member},'cp6_sales_order_draft_v1.revisions','INSERT')
               AND NOT EXISTS(SELECT FROM pg_class c, LATERAL aclexplode(c.relacl) a
                 WHERE c.relnamespace='cp6_sales_order_draft_v1'::regnamespace AND a.grantee IN (0,to_regrole({member})::oid))
               AS "Value"
            """).SingleAsync());
        await h.Db.Database.ExecuteSqlRawAsync($"REVOKE {writer} FROM {member}");
        Assert.False(await h.Db.Database.SqlQuery<bool>($"""
            SELECT has_table_privilege({member},'cp6_sales_order_draft_v1.import_previews','SELECT') AS "Value"
            """).SingleAsync());
    }
}
