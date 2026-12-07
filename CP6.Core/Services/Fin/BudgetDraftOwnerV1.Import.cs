using System.Security.Cryptography;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Pub;
using static CP6.Core.Services.Fin.BudgetDraftRulesV1;

namespace CP6.Core.Services.Fin;

public sealed partial class BudgetDraftOwnerV1
{
    private sealed record ImportOriginal(FileContentRefV1 File, string FileState, Guid FileEtag,
        long Revision, string CalendarDigest, string TargetHeads, string Template, string Mode, BudgetImportRowV1[] Rows,
        string TotalBefore, string TotalAfter);

    internal async Task<byte[]> Template(Frame frame, Guid version, CancellationToken ct)
    {
        var detail = await Detail(frame, version, null, ct);
        await RequireAction(frame, "import", ct);
        if (detail.Calendar.Periods.Length != 12) throw Error("UNSUPPORTED_CALENDAR_TEMPLATE");
        return BudgetWorkbookV1.Blank(detail.Calendar.FiscalYear, detail.Calendar.Currency);
    }

    internal async Task<BudgetImportPreviewV1> PreviewImport(Frame frame, Guid version, BudgetImportPreviewRequestV1 request,
        CancellationToken ct)
    {
        var (row, root, body) = await Editable(frame, version, request.ExpectedRv, "import", ct);
        var calendar = await CurrentCalendar(frame, root, body, ct);
        if (calendar.Periods.Length != 12) throw Error("UNSUPPORTED_CALENDAR_TEMPLATE");
        if (request.Mode is not ("INSERT_ONLY" or "UPSERT_EXACT")) throw Error("BUDGET_IMPORT_MODE_INVALID");
        var file = await sources.File(frame.Subject, request.File.Id, ct);
        if (file.ContentRef != request.File) throw Error("PREVIEW_STALE", 412);
        var choices = await Choices(frame, ct);
        var bytes = await sources.VerifiedFile(file, ct);
        BudgetWorkbookV1.Row[] input;
        try { input = BudgetWorkbookV1.Read(bytes, calendar.FiscalYear, calendar.Currency); }
        finally { CryptographicOperations.ZeroMemory(bytes); }

        var existing = body.Lines.ToDictionary(line => BucketKey(line.Bucket));
        var rendered = new List<BudgetImportRowV1>(input.Length);
        foreach (var item in input)
            rendered.Add(await ImportRow(frame, calendar, body.Policy, choices, existing, item, request.Mode, ct));

        var duplicates = rendered.Where(result => result.After is not null)
            .GroupBy(result => BucketKey(result.After!.Bucket)).Where(group => group.Count() > 1)
            .SelectMany(group => group.Select(row => row.RowNumber)).ToHashSet();
        var rows = rendered.Select(result => duplicates.Contains(result.RowNumber)
            ? result with { Action = "ERROR", Issue = "DUPLICATE_BUCKET_IN_FILE" } : result).ToArray();
        var insertions = rows.Count(item => item.Action == "INSERT");
        if (body.Lines.Length + insertions > MaxLines) throw Error("BUDGET_LINE_LIMIT");
        var previous = Total(body.Lines.Select(line => line.AnnualAmount));
        var projected = rows.Aggregate(previous, (sum, change) => change.Action is "INSERT" or "UPDATE"
            ? sum + Amount(change.After!.AnnualAmount) - (change.Before is null ? 0 : Amount(change.Before.AnnualAmount))
            : sum);
        var expiry = DateTimeOffset.UtcNow.AddMinutes(15);
        var original = new ImportOriginal(file.ContentRef, file.StateVersion, file.Etag, row.Revision, calendar.Digest,
            TargetHeads(frame, choices, body.Policy), BudgetWorkbookV1.Template, request.Mode, rows,
            Money(previous, body.Policy.Scale), Money(projected, body.Policy.Scale));
        var preview = await frame.Store.AddOriginal(frame.Subject, "IMPORT", row.RootId, version, expiry, original, ct);
        return ViewImport(preview, version, expiry, original);
    }

    private async Task<BudgetImportRowV1> ImportRow(Frame frame, BudgetCalendarV1 calendar, BudgetPlanningPolicyV1 policy, BudgetMasterChoicesV1 choices,
        Dictionary<(Guid, Guid?, string?, Guid?), BudgetDraftLineV1> existing, BudgetWorkbookV1.Row item, string mode,
        CancellationToken ct)
    {
        if (item.Issue is not null) return new(item.Number, "ERROR", item.Issue, null, null);
        try
        {
            var account = ExactCode(choices.Accounts, item.Account);
            var center = item.Center == "ALL" ? null : ExactCode(choices.Centers, item.Center);
            if ((item.ObjectType == "ALL") != (item.ObjectCode == "ALL")) throw Error("BUDGET_DIMENSION_UNPROVEN");
            var costObject = item.ObjectType == "ALL" ? null :
                await sources.ResolveObject(frame.Ledger, frame.Subject, item.ObjectType, item.ObjectCode, ct) ??
                throw Error("BUDGET_COST_OBJECT_UNPROVEN");
            var bucket = new BudgetBucketV1(account, center, costObject);
            await sources.RequireCurrent(frame.Ledger, frame.Actor, choices, bucket, ct);
            existing.TryGetValue(BucketKey(bucket), out var before);
            var periodIds = Ids(calendar);
            var amounts = periodIds.Zip(item.Amounts, (id, value) => new BudgetPeriodValueV1(id, value)).ToArray();
            var after = Line(before?.Id ?? Guid.NewGuid(), bucket, new("MANUAL", PeriodAmounts: amounts), periodIds, before?.Memo,
                policy, before?.ControlMode, before?.ControlBasis);
            if (before is null) return new(item.Number, "INSERT", null, null, after);
            if (mode == "INSERT_ONLY") return new(item.Number, "ERROR", "BUDGET_BUCKET_ALREADY_EXISTS", before, after);
            var same = before.Bucket == after.Bucket && before.PeriodAmounts.SequenceEqual(after.PeriodAmounts);
            return new(item.Number, same ? "NO_CHANGE" : "UPDATE", null, before, after);
        }
        catch (OrderPriceCorrectionException error) when (error.Status == 422)
        {
            return new(item.Number, "ERROR", error.Message, null, null);
        }
    }

    internal async Task<BudgetImportPreviewV1> ImportPreviewOriginal(Frame frame, Guid version, Guid preview, CancellationToken ct)
    {
        var (row, original) = await ReadImport(frame, preview, ct);
        if (row.VersionId != version) throw Hidden();
        return ViewImport(preview, version, row.ExpiresAt ?? throw Hidden(), original);
    }

    internal Task<BudgetCommandResultV1> ConfirmImport(Frame frame, Guid version, BudgetImportConfirmV1 request, CancellationToken ct) =>
        RunCommand(frame, "imports", request.CommandId, new { version, request }, async () =>
        {
            var (saved, original) = await ReadImport(frame, request.PreviewId, ct);
            if (saved.VersionId != version) throw Hidden();
            await ConfirmImportHeads(frame, version, request.ExpectedRv, saved, original, ct);
            var (row, _, body) = await Editable(frame, version, request.ExpectedRv, "import", ct);
            if (original.Rows.Any(item => item.Issue is not null)) throw Error("BUDGET_IMPORT_ROWS_INVALID");
            var updates = original.Rows.Where(item => item.Action is "INSERT" or "UPDATE").Select(item => item.After!).ToArray();
            var unchanged = original.Rows.Count(item => item.Action == "NO_CHANGE");
            if (updates.Length == 0)
                return new(request.CommandId, "imports", row.RootId, version, row.Revision, saved.Id, Unchanged: unchanged,
                    Outcome: "NO_CHANGE", Rv: request.ExpectedRv, PreviousRv: request.ExpectedRv);
            var keys = updates.Select(line => BucketKey(line.Bucket)).ToHashSet();
            var lines = body.Lines.Where(line => !keys.Contains(BucketKey(line.Bucket))).Concat(updates).ToArray();
            if (Total(lines.Select(line => line.AnnualAmount)) != Amount(original.TotalAfter))
                throw Error("BUDGET_TOTAL_NOT_CONSERVED");
            var uses = await StageCenters(frame, "imports", request.CommandId, version, updates, ct);
            var head = await frame.Store.Revise(row, frame.Subject,
                body with { Lines = lines, MasterUses = uses.Select(use => use.Receipt).ToArray() }, "DRAFT", ct);
            var result = new BudgetCommandResultV1(request.CommandId, "imports", row.RootId, version, head.Revision, saved.Id,
                original.Rows.Count(item => item.Action == "INSERT"), original.Rows.Count(item => item.Action == "UPDATE"), unchanged,
                Rv: Rv(version, head.Revision), PreviousRv: request.ExpectedRv);
            await FinalizeCenters(frame, result, uses, ct);
            return result;
        }, ct);

    private async Task ConfirmImportHeads(Frame frame, Guid version, string expected, BudgetDraftStoreV1.Original saved,
        ImportOriginal original, CancellationToken ct)
    {
        if (saved.ExpiresAt <= DateTimeOffset.UtcNow || Rv(version, original.Revision) != expected || original.Template != BudgetWorkbookV1.Template)
            throw Error("PREVIEW_STALE", 412);
        try
        {
            var (_, root, body) = await Editable(frame, version, expected, "import", ct);
            var calendar = await CurrentCalendar(frame, root, body, ct);
            var choices = await Choices(frame, ct);
            var file = await sources.File(frame.Subject, original.File.Id, ct);
            if (file.ContentRef != original.File || file.StateVersion != original.FileState || file.Etag != original.FileEtag ||
                calendar.Digest != original.CalendarDigest || TargetHeads(frame, choices, body.Policy) != original.TargetHeads)
                throw Error("PREVIEW_STALE", 412);
            CryptographicOperations.ZeroMemory(await sources.VerifiedFile(file, ct));
            foreach (var row in original.Rows.Where(row => row.After is not null))
                await sources.RequireCurrent(frame.Ledger, frame.Actor, choices, row.After!.Bucket, ct);
        }
        catch (OrderPriceCorrectionException error) when (error.Status is 409 or 412 or 422)
        { throw Error("PREVIEW_STALE", 412); }
    }

    private async Task<(BudgetDraftStoreV1.Original Row, ImportOriginal Body)> ReadImport(Frame frame, Guid preview, CancellationToken ct)
    {
        var row = await RequireOriginalRow(frame, preview, "IMPORT", ct);
        var body = Decode<ImportOriginal>(row.Body);
        var version = await frame.Store.FindVersion(row.VersionId ?? Guid.Empty, body.Revision, ct) ?? throw Hidden();
        if (version.RootId != row.RootId) throw Hidden();
        await sources.RequireHistory(frame.Ledger, frame.Actor, Body(version).Lines.Select(l => l.Bucket).Concat(
            body.Rows.Where(line => line.After is not null).Select(line => line.After!.Bucket)), ct);
        _ = await sources.File(frame.Subject, body.File.Id, ct);
        return (row, body);
    }

    private static BudgetImportPreviewV1 ViewImport(Guid id, Guid version, DateTimeOffset expiry, ImportOriginal original) =>
        new(id, version, Rv(version, original.Revision), expiry, original.Rows.All(row => row.Issue is null), original.Rows,
            original.TotalBefore, original.TotalAfter);

    private static string TargetHeads(Frame frame, BudgetMasterChoicesV1 choices, BudgetPlanningPolicyV1 policy) =>
        MainOwnerOperationJournalV1.Digest(MainOwnerOperationJournalV1.Encode(new { frame.Ledger.BusinessDate, choices, PolicyDigest = policy.Digest }));

    private static FinancialSourceRefV1 ExactCode(BudgetMasterChoiceV1[] choices, string code)
    {
        var matches = choices.Where(choice => choice.Code == code).Take(2).ToArray();
        return matches.Length switch
        {
            1 => matches[0].Reference,
            0 => throw Error("MISSING_MASTER"),
            _ => throw Error("AMBIGUOUS_MASTER"),
        };
    }

    private static async Task<BudgetDraftStoreV1.Original> RequireOriginalRow(Frame frame, Guid id, string kind, CancellationToken ct)
    {
        var original = await frame.Store.FindOriginal(id, kind, ct) ?? throw Hidden();
        if (original.ActorId != frame.Subject) throw Hidden();
        if (original.Digest != MainOwnerOperationJournalV1.Digest(original.Body)) throw Error("BUDGET_ORIGINAL_UNAVAILABLE", 503);
        return original;
    }
}
