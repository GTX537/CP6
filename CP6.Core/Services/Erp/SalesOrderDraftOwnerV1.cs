using System.Buffers.Binary;
using System.Buffers.Text;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Integration;
using CP6.Entity.DomainModels.Erp;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace CP6.Core.Services.Erp;

public sealed partial class SalesOrderDraftOwnerV1(CP6Context db, OrderWriteOwnerV1 write, OrderReadOwnerV1 read,
    SalesOrderDraftSourcesV1 sources, TimeProvider clock, IDataProtectionProvider? quoteProtection = null)
{
    internal const string Owner = "Main.Sales.OrderDraft.v1";
    internal const string Contract = "ORD-DRAFT/1";
    internal const string CreateOperation = "ORD_DRAFT_CREATE";
    internal const string SaveOperation = "ORD_DRAFT_SAVE";
    internal const string DiscardOperation = "ORD_DRAFT_CANCEL";
    internal const string ImportOperation = "ORD_DRAFT_IMPORT_CONFIRM";
    private readonly MainOwnerOperationJournalV1 journal = new(db);
    private Guid Tenant => db.CurrentTenantId;

    internal static OrderPriceCorrectionException Missing() => new("ORDER_DRAFT_NOT_FOUND", 404);
    internal static OrderPriceCorrectionException Invalid(string code = "ORDER_DRAFT_INVALID") => new(code, 422);
    private static string Version(long value) => value.ToString(CultureInfo.InvariantCulture);
    private static string? Version(long? value) => value is long revision ? Version(revision) : null;
    internal static string Etag(Guid orderId, long headVersion)
    {
        Span<byte> version = stackalloc byte[sizeof(long)];
        BinaryPrimitives.WriteInt64BigEndian(version, headVersion);
        return $"\"ORD1:{orderId:D}:{Base64Url.EncodeToString(version)}\"";
    }

    public Task<SalesDraftViewV1> ReadAsync(Guid id, CancellationToken ct = default) =>
        write.ExecuteDraftAsync(read, false, async (access, token) =>
        {
            var (number, root, edit, effective) = await RequireVisible(access, id, token);
            var missing = (edit ?? effective)?.Missing ?? [];
            return new SalesDraftViewV1(id, number, root.EffectiveVersion is null ? OrderLifecycleStatus.Draft : OrderLifecycleStatus.Confirmed,
                Etag(id, root.HeadVersion), Version(root.EditingVersion), Version(root.EffectiveVersion), edit?.Content, effective?.Content,
                root.Create.SalesOrganization, root.SourceKind, missing, clock.GetUtcNow(),
                root.Quote?.Source.Lines.Select(line => new QuoteSalesLineV1(line.OrderLineId, line.Allocation, line.Unit)).ToArray());
        }, ct);

    public Task<SalesDraftReceiptV1> CreateAsync(string key, SalesDraftCreateV1 input, CancellationToken ct = default) =>
        Command(CreateOperation, key, null, null, input, "add", async (access, _, token) =>
        {
            ValidateCreate(input);
            await Lock("source:" + JsonSerializer.Serialize(new[] { input.SourceKind, input.SourceIntentKey }), token);
            var prior = await db.Database.SqlQuery<Guid>($"""
                SELECT order_id AS "Value" FROM cp6_sales_order_draft_v1.roots
                WHERE tenant_id={Tenant} AND source_kind={input.SourceKind} AND source_intent_key={input.SourceIntentKey}
                """).SingleOrDefaultAsync(token);
            if (prior != Guid.Empty)
            {
                await RequireVisible(access, prior, token, allowDiscarded: true);
                throw new OrderPriceCorrectionException("ORDER_DRAFT_SOURCE_INTENT_EXISTS", 409);
            }

            if (input.ReferenceOrder is { } reference)
                await CheckRepeat(access, reference, token);
            await ReviewSources(access.Actor, input, null, null, token);
            var order = await NewDraftOrder(access, input, token);
            await InsertDraftRoot(order.Id, input, StorageKey(new(CreateOperation, key)), token);
            var content = new SalesDraftSaveV1 { EditingVersion = "1" };
            await InsertRevision(order.Id, 1, access.Actor, new(content, [], MissingConditions(input, content)), token);
            return (order.Id, 1, true);
        }, ct);

    private async Task<Order> NewDraftOrder(OrderWriteOwnerV1.DraftAccess access, SalesDraftCreateV1 input, CancellationToken ct)
    {
        var (number, _) = await DocNumber.NextAsync(db, "ORD", date: null, ct);
        var order = new Order
        {
            Id = Guid.NewGuid(), TenantId = Tenant, WebOrderNo = number,
            OrderDepartment = input.SalesOrganization, OrderStatus = OrderLifecycleStatus.Draft,
            Creator = access.UserName, Modifier = access.UserName,
            CreateDate = clock.GetLocalNow().DateTime, ModifyDate = clock.GetLocalNow().DateTime
        };
        db.Orders.Add(order);
        await db.SaveChangesAsync(ct);
        await access.CheckCreated(order, ct);
        return order;
    }

    private Task InsertDraftRoot(Guid id, SalesDraftCreateV1 input, Guid storageKey, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_sales_order_draft_v1.roots
              (tenant_id,order_id,source_kind,source_intent_key,original_operation,source_input,head_version,editing_version)
            VALUES ({Tenant},{id},{input.SourceKind},{input.SourceIntentKey},{storageKey},{MainOwnerOperationJournalV1.Encode(input)},1,1)
            """, ct);

    public Task<SalesDraftReceiptV1> SaveAsync(Guid id, string key, string? expected, SalesDraftSaveV1 input,
        CancellationToken ct = default) =>
        Command(SaveOperation, key, id, expected, input, "edit", async (access, root, token) =>
        {
            var current = await Editable(root!, id, expected, token);
            if (input.EditingVersion != current.Content.EditingVersion) throw Stale();
            var revised = root!.SourceKind == QuoteKind
                ? ValidateQuoteEdit(input, current.Content) : ValidateAndAssign(input, current.Content);
            await ProtectRemoval(id, root!, current.Content, revised, token);
            await ReviewSources(access.Actor, root!.Create, revised, null, token, root.Quote, current.Content.Schedules);
            var next = await SaveRevision(root, id, access.Actor, current with { Content = revised }, token);
            return (id, next, true);
        }, ct);

    public Task<SalesDraftReceiptV1> DiscardAsync(Guid id, string key, string? expected, SalesDraftReasonV1 input,
        CancellationToken ct = default) =>
        Command(DiscardOperation, key, id, expected, input, "del", async (access, root, token) =>
        {
            RequireKey(input.Reason, 1000);
            var current = await Editable(root!, id, expected, token);
            if (root!.SourceKind == QuoteKind) throw Unproven();
            if (root.EditingVersion is null) throw Invalid("ORDER_DRAFT_EDITING_VERSION_REQUIRED");
            var effective = await SnapshotAt(id, root.EffectiveVersion, token);
            await ProtectRemoval(id, root, current.Content, effective?.Content ?? new(), token);
            await ReviewSources(access.Actor, root.Create, current.Content, effective?.Content, token);
            var next = checked(root.HeadVersion + 1);
            await InsertRevision(id, next, access.Actor, current, token);
            await AdvanceHead(id, root.HeadVersion, next, null, root.EffectiveVersion is null, token);
            return (id, next, root.EffectiveVersion is not null);
        }, ct);

    public Task<SalesDraftReceiptV1> OriginalAsync(SalesDraftReceiptQueryV1 query, CancellationToken ct = default) =>
        write.ExecuteDraftAsync(read, false, async (access, token) =>
        {
            if (query.Kind != "COMMAND" || query.Locator is null) throw Missing();
            var result = await Original(access, query.Locator, token);
            return result.Receipt with { Replayed = true };
        }, ct);

    private Task<SalesDraftReceiptV1> Command<T>(string operation, string key, Guid? id, string? expected,
        T input, string action, Func<OrderWriteOwnerV1.DraftAccess, Root?, CancellationToken, Task<(Guid Id, long Version, bool CanOpen)>> apply,
        CancellationToken ct)
    {
        RequireKey(key);
        if (input is null) throw Invalid();
        var locator = new SalesDraftLocatorV1(operation, key);
        var storageKey = StorageKey(locator);
        var bytes = MainOwnerOperationJournalV1.Encode(new { locator, id, expected, input });
        if (bytes.Length > 2 * 1024 * 1024) throw Invalid();
        Origin? planned = null;
        async Task PlanDiscard(CancellationToken token)
        {
            // 只定位不可变的原根与槽。每次整笔重试重新规划，不能依靠预读判断是否可取消。
            planned = id is Guid target && await IsQuoteDraft(target, token) ? await LocateQuote(target, token) : null;
        }
        return write.ExecuteDraftAsync(read, true, async (access, token) =>
        {
            await Lock("command:" + storageKey.ToString("D"), token);
            var prior = await journal.Read(Owner, storageKey, token);
            if (prior is not null)
            {
                var result = await ReadOriginal(access, locator, prior, token, id);
                await access.RequireWrite(action, result.Number, token);
                if (!MainOwnerOperationJournalV1.Matches(prior, bytes))
                    throw new OrderPriceCorrectionException("ORDER_DRAFT_KEY_REUSED", 409);
                return result.Receipt with { Replayed = true };
            }

            if (operation == DiscardOperation && id is Guid order && input is SalesDraftReasonV1 reason &&
                await IsQuoteDraft(order, token))
            {
                await access.LocateOrder(order, token);
                if ((await LoadRoot(order, token)).Discarded) throw Missing();
                if (planned == null || planned != await LocateQuote(order, token)) throw Unproven();
                return await DiscardQuote(access, order, planned, locator, expected, reason, bytes, token);
            }

            Root? root = null;
            string? number = null;
            if (id is Guid target)
            {
                (number, root, _, _) = await RequireVisible(access, target, token);
            }
            await access.RequireWrite(action, number, token);
            var outcome = await apply(access, root, token);
            var receipt = new SalesDraftReceiptV1(locator, storageKey, "COMMITTED", "ENTITY_APPLY", outcome.Id,
                Version(outcome.Version), clock.GetUtcNow().UtcDateTime, outcome.CanOpen, false, false, null);
            await journal.Store(Owner, Contract, storageKey, access.Actor, bytes, receipt, [outcome.Id],
                new { operation, id = outcome.Id, revision = outcome.Version }, token);
            return receipt;
        }, ct, operation == DiscardOperation ? PlanDiscard : null);
    }

    private async Task<(SalesDraftReceiptV1 Receipt, string Number)> Original(OrderWriteOwnerV1.DraftAccess access,
        SalesDraftLocatorV1 locator, CancellationToken ct)
    {
        if (!ValidKey(locator.CommandKey) || locator.Operation is not (CreateOperation or SaveOperation or DiscardOperation or ImportOperation))
            throw Missing();
        if (!await access.HasReadableOrder(ct)) throw Missing();
        var row = await journal.Read(Owner, StorageKey(locator), ct) ?? throw Missing();
        return await ReadOriginal(access, locator, row, ct);
    }

    private async Task<(SalesDraftReceiptV1 Receipt, string Number)> ReadOriginal(OrderWriteOwnerV1.DraftAccess access,
        SalesDraftLocatorV1 locator, MainOwnerOperationJournalV1.Original row, CancellationToken ct, Guid? requestedTarget = null)
    {
        if (row.Actor != access.Actor || row.Contract != Contract || row.State != "COMMITTED" || row.Objects is not [var id])
            throw Missing();
        // 异目标重放在报告原键冲突前须核对两单读权，按 ID 顺序取锁。
        if (requestedTarget is Guid earlier && earlier.CompareTo(id) < 0)
            await RequireVisible(access, earlier, ct);
        var (number, root, _, _) = await RequireVisible(access, id, ct, allowDiscarded: true);
        if (requestedTarget is Guid later && later.CompareTo(id) > 0)
            await RequireVisible(access, later, ct);
        var receipt = JsonSerializer.Deserialize<SalesDraftReceiptV1>(row.Result);
        if (receipt is null || receipt.Locator != locator || receipt.TargetId != id || receipt.ReceiptId != StorageKey(locator)
            || !long.TryParse(receipt.TargetVersion, NumberStyles.None, CultureInfo.InvariantCulture, out var revision)
            || revision <= 0 || revision > root.HeadVersion)
            throw Missing();
        if (revision != root.EditingVersion && revision != root.EffectiveVersion)
        {
            var original = await SnapshotAt(id, revision, ct);
            await ReviewSources(access.Actor, root.Create, original?.Content, null, ct, root.Quote);
        }
        if (root.SourceKind == QuoteKind && locator.Operation == DiscardOperation)
            await VerifyReleased(id, receipt.ReceiptId, ct);
        return (receipt, number);
    }

    private async Task<(string Number, Root Root, Snapshot? Editing, Snapshot? Effective)> RequireVisible(
        OrderWriteOwnerV1.DraftAccess access, Guid id, CancellationToken ct, bool allowDiscarded = false)
    {
        var number = await access.ReadOrder(id, ct);
        var root = await LoadRoot(id, ct);
        if (root.Discarded && !allowDiscarded) throw Missing();
        var editing = await SnapshotAt(id, root.EditingVersion ?? (root.Discarded ? root.HeadVersion : null), ct);
        var effective = await SnapshotAt(id, root.EffectiveVersion, ct);
        if (root.SourceKind != root.Create.SourceKind) throw Unavailable();
        if (root.SourceKind == QuoteKind)
        {
            var receipt = await ReadQuoteSource(db, (NpgsqlTransaction)db.Database.CurrentTransaction!.GetDbTransaction(), id, ct, access)
                ?? throw Unavailable();
            if (receipt.Number != number || editing == null || !FrozenQuoteFields(QuoteContent(receipt.Source), editing.Content))
                throw Unavailable();
            root.Quote = receipt;
        }
        await ReviewSources(access.Actor, root.Create, editing?.Content, effective?.Content, ct, root.Quote);
        return (number, root, editing, effective);
    }

    private async Task CheckRepeat(OrderWriteOwnerV1.DraftAccess access, SalesDraftEvidenceV1 reference, CancellationToken ct)
    {
        if (reference.Owner != Owner || reference.ContractId != Contract || reference.ContractVersion != "1"
            || !Guid.TryParseExact(reference.EvidenceId, "D", out var id)
            || !long.TryParse(reference.EvidenceVersion, NumberStyles.None, CultureInfo.InvariantCulture, out var revision))
            throw Invalid("ORDER_DRAFT_REFERENCE_INVALID");
        var (_, root, _, _) = await RequireVisible(access, id, ct);
        if (root.SourceKind == QuoteKind) throw Invalid("ORDER_DRAFT_SOURCE_INVALID");
        var bytes = root.EffectiveVersion == revision ? await RevisionBytes(id, revision, ct) : null;
        if (bytes is null || MainOwnerOperationJournalV1.Digest(bytes) != reference.ContentDigest)
            throw Missing();
    }

    private static void ValidateCreate(SalesDraftCreateV1 input)
    {
        RequireKey(input.SourceIntentKey);
        RequireKey(input.SalesOrganization, 10);
        RequireKey(input.Reason, 1000);
        if (input.SourceKind is not ("DIRECT_EVIDENCED" or "EXTERNAL_AUTHORIZED" or "REPEAT_REFERENCE")
            || input.SourceEvidence is null || input.SourceEvidence.Length > 200
            || input.SourceEvidence.Any(reference => reference is null)
            || (input.SourceKind == "REPEAT_REFERENCE") != (input.ReferenceOrder is not null))
            throw Invalid("ORDER_DRAFT_SOURCE_INVALID");
        if (input.ReferenceOrder is { } reference) ValidateReference(reference);
    }

    private Task ReviewSources(Guid actor, SalesDraftCreateV1 create, SalesDraftSaveV1? editing, SalesDraftSaveV1? effective,
        CancellationToken ct, QuoteDraftReceipt? receipt = null, SalesDraftScheduleV1[]? previous = null)
    {
        if (create.SourceKind != QuoteKind) return sources.Review(actor, create, editing, effective, ct);
        // 这三项已按受保护的首版核对。仅对可补录的独立商业字段调用原专业读门。
        static SalesDraftSaveV1? Supplemental(SalesDraftSaveV1? value) =>
            value == null ? null : value with { SoldTo = null, Currency = null, Lines = [] };
        return sources.Review(actor, create with { SourceEvidence = [] }, Supplemental(editing), Supplemental(effective), ct,
            receipt?.Source.Lines ?? throw Unavailable(), previous);
    }

    internal static Guid StorageKey(SalesDraftLocatorV1 key) =>
        new(SHA256.HashData(MainOwnerOperationJournalV1.Encode(key)).AsSpan(0, 16));

    private Task<int> Lock(string key, CancellationToken ct)
    {
        var scoped = $"cp6:sales-draft:{Tenant:D}:{key}";
        return db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtextextended({scoped},0))", ct);
    }

    private static bool ValidKey(string? key, int max = 256) =>
        !string.IsNullOrWhiteSpace(key) && key.Length <= max && !key.Any(char.IsControl);

    private static void RequireKey(string? key, int max = 256)
    {
        if (!ValidKey(key, max)) throw Invalid();
    }
}
