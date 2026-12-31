using System.Globalization;
using System.Text.Json;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Erp;

public sealed partial class SalesOrderDraftOwnerV1
{
    private static readonly JsonSerializerOptions ImportWire = new(JsonSerializerDefaults.Web);
    private sealed record ImportRow(int Row, string Key, SalesDraftLineV1 Line, SalesDraftScheduleV1 Schedule);
    private sealed record ImportBatch(int Count, ImportRow[] ValidRows, SalesDraftImportErrorV1[] Errors);
    private sealed class PreviewRow
    {
        public Guid Actor { get; init; }
        public long Version { get; init; }
        public string FileName { get; init; } = "";
        public byte[] Bytes { get; init; } = [];
        public string Digest { get; init; } = "";
        public bool Valid { get; init; }
        public DateTimeOffset ExpiresAt { get; init; }
    }

    public Task<SalesDraftImportPreviewV1> PreviewAsync(Guid order, string? expected, string fileName,
        byte[] bytes, CancellationToken ct = default)
    {
        if (bytes.Length is < 1 or > SalesOrderDraftImportFileV1.MaxBytes)
            throw Invalid("ORDER_DRAFT_IMPORT_FILE_INVALID");
        var original = bytes.ToArray();
        return write.ExecuteDraftAsync(read, true, async (access, token) =>
        {
            var (number, root, _, _) = await RequireVisible(access, order, token);
            await access.RequireWrite("edit", number, token);
            var before = await Editable(root, order, expected, token);
            if (root.SourceKind == QuoteKind) throw Invalid("ORDER_DRAFT_SOURCE_LINE_IMMUTABLE");
            if (root.EditingVersion is not long version) throw Invalid("ORDER_DRAFT_EDITING_VERSION_REQUIRED");
            var digest = MainOwnerOperationJournalV1.Digest(original);
            var batch = await ReviewImport(access.Actor, fileName, original, digest, before, token);
            var preview = Guid.NewGuid();
            var expires = clock.GetUtcNow().AddMinutes(10);
            var valid = batch.Errors.Length == 0;
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_sales_order_draft_v1.import_previews
                    (tenant_id,preview_id,actor_id,order_id,editing_version,file_name,original_bytes,original_digest,is_valid,expires_at)
                VALUES ({Tenant},{preview},{access.Actor},{order},{version},{fileName},{original},{digest},{valid},{expires})
                """, token);
            var totals = batch.ValidRows.GroupBy(row => row.Line.Quantity!.Uom)
                .Select(group => new SalesDraftImportTotalV1(group.Key,
                    group.Sum(row => Quantity(row.Line.Quantity!)).ToString("0.######", CultureInfo.InvariantCulture))).ToArray();
            return new SalesDraftImportPreviewV1(preview, order, Version(version), digest, batch.Count, batch.Errors, totals, expires);
        }, ct);
    }

    public Task<SalesDraftReceiptV1> ConfirmImportAsync(Guid order, string key, string? expected, SalesDraftImportConfirmV1 input,
        CancellationToken ct = default) =>
        Command(ImportOperation, key, order, expected, input, "edit", async (access, root, token) =>
        {
            if (root!.SourceKind == QuoteKind) throw Invalid("ORDER_DRAFT_SOURCE_LINE_IMMUTABLE");
            if (input.PreviewId == Guid.Empty || !ValidDigest(input.OriginalDigest)) throw Invalid();
            var preview = await db.Database.SqlQuery<PreviewRow>($"""
                SELECT actor_id AS "Actor",editing_version AS "Version",file_name AS "FileName",original_bytes AS "Bytes",
                    original_digest AS "Digest",is_valid AS "Valid",expires_at AS "ExpiresAt"
                FROM cp6_sales_order_draft_v1.import_previews
                WHERE tenant_id={Tenant} AND preview_id={input.PreviewId} AND order_id={order} AND actor_id={access.Actor}
                """).SingleOrDefaultAsync(token) ?? throw Missing();
            var before = await Editable(root!, order, expected, token);
            if (root!.EditingVersion != preview.Version || preview.ExpiresAt <= clock.GetUtcNow() ||
                input.OriginalDigest != preview.Digest || MainOwnerOperationJournalV1.Digest(preview.Bytes) != preview.Digest)
                throw Stale();
            if (!preview.Valid) throw Invalid("ORDER_DRAFT_IMPORT_BATCH_INVALID");
            var batch = await ReviewImport(access.Actor, preview.FileName, preview.Bytes, preview.Digest, before, token);
            if (batch.Errors.Length != 0) throw Invalid("ORDER_DRAFT_IMPORT_BATCH_INVALID");
            if (preview.ExpiresAt <= clock.GetUtcNow()) throw Stale();

            var lines = new List<SalesDraftLineV1>(before.Content.Lines);
            var schedules = new List<SalesDraftScheduleV1>(before.Content.Schedules);
            var origins = new List<ImportOrigin>(before.Imports);
            var occupied = lines.Select(row => row.DisplaySequence).ToHashSet();
            using var nextSequence = Enumerable.Range(1, MaxMembers).Where(sequence => !occupied.Contains(sequence)).GetEnumerator();
            foreach (var row in batch.ValidRows)
            {
                if (!nextSequence.MoveNext()) throw Invalid("ORDER_DRAFT_IMPORT_LIMIT");
                var line = Guid.NewGuid();
                var schedule = Guid.NewGuid();
                lines.Add(row.Line with { OrderLineId = line, DisplaySequence = nextSequence.Current });
                schedules.Add(row.Schedule with { ScheduleId = schedule, OrderLineId = line });
                origins.Add(new(line, schedule, input.PreviewId, preview.Digest, row.Key));
            }
            var content = before.Content with { Lines = lines.OrderBy(row => row.DisplaySequence).ToArray(), Schedules = schedules.ToArray() };
            var next = await SaveRevision(root, order, access.Actor, before with { Content = content, Imports = origins.ToArray() }, token);
            return (order, next, true);
        }, ct);

    private async Task<ImportBatch> ReviewImport(Guid actor, string fileName, byte[] bytes, string digest, Snapshot before, CancellationToken ct)
    {
        var rows = SalesOrderDraftImportFileV1.Parse(fileName, bytes);
        var errors = new List<SalesDraftImportErrorV1>();
        var kept = new List<ImportRow>();
        if (rows.Length + before.Content.Lines.Length > MaxMembers || rows.Length + before.Content.Schedules.Length > MaxMembers)
            errors.Add(new(0, null, "file", "ORDER_DRAFT_IMPORT_LIMIT"));
        var duplicateKeys = rows.Where(row => row.Key is not null).GroupBy(row => row.Key!, StringComparer.Ordinal)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
        var previousKeys = before.Imports.Where(origin => origin.Digest == digest).Select(origin => origin.RowKey).ToHashSet(StringComparer.Ordinal);
        var session = sources.Open(actor);
        var currency = before.Content.Currency ?? before.Content.Lines.Select(line => line.PriceTerms?.Currency).FirstOrDefault(value => value is not null);
        foreach (var row in rows)
        {
            if (row.Error is not null || row.Cells.Length != 9)
            {
                errors.Add(new(row.Number, row.Key, "row", row.Error ?? "ORDER_DRAFT_IMPORT_COLUMNS_INVALID"));
                continue;
            }
            if (!ValidKey(row.Key) || duplicateKeys.Contains(row.Key!) || previousKeys.Contains(row.Key!))
            {
                errors.Add(new(row.Number, row.Key, "rowKey", "ORDER_DRAFT_IMPORT_ROW_KEY_INVALID"));
                continue;
            }

            var start = errors.Count;
            T? Cell<T>(int column, string field) where T : class
            {
                if (row.Cells[column].Length == 0) return null;
                try { return JsonSerializer.Deserialize<T>(row.Cells[column], ImportWire) ?? throw new JsonException(); }
                catch (JsonException)
                {
                    errors.Add(new(row.Number, row.Key, field, "ORDER_DRAFT_IMPORT_FIELD_INVALID"));
                    return null;
                }
            }

            var line = new SalesDraftLineV1(null, 1, row.Cells[1], Cell<SalesDraftEvidenceV1>(2, "item"),
                Cell<SalesDraftQuantityV1>(3, "quantity"), Cell<SalesDraftPriceV1>(4, "priceTerms"),
                Cell<SalesDraftEvidenceV1>(8, "sourceLine"));
            var amount = Cell<SalesDraftQuantityV1>(5, "scheduleQuantity");
            var date = Cell<SalesDraftDateV1>(6, "requiredDate");
            var supply = Cell<SalesDraftSupplyV1>(7, "supplyTarget");
            if (errors.Count != start) continue;

            if ((line.LineKind == "GOODS" && line.Item is null) || line.Quantity is null || amount is null)
            {
                errors.Add(new(row.Number, row.Key, "item/quantity/scheduleQuantity", "ORDER_DRAFT_IMPORT_INPUT_INCOMPLETE"));
                continue;
            }
            var schedule = new SalesDraftScheduleV1(null, Guid.Empty, amount, date, null, supply);
            try
            {
                ValidateLine(line, currency);
                ValidateSchedule(schedule, line);
                if (Quantity(amount) > Quantity(line.Quantity))
                    throw Invalid("ORDER_DRAFT_SCHEDULE_QUANTITY_MISMATCH");
                await session.Line(line, ct);
                await session.Schedule(schedule, ct);
                kept.Add(new(row.Number, row.Key!, line, schedule));
                currency ??= line.PriceTerms?.Currency;
            }
            catch (OrderPriceCorrectionException error) when (error.Status is 400 or 403 or 404 or 412 or 422)
            {
                errors.Add(new(row.Number, row.Key, "row", error.Status is 403 or 404
                    ? "ORDER_DRAFT_EVIDENCE_UNAVAILABLE" : error.Message));
            }
        }
        await session.Final(ct);
        return new(rows.Length, kept.ToArray(), errors.ToArray());
    }
}
