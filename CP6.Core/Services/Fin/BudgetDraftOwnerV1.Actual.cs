using CP6.Core.Services.Erp;
using static CP6.Core.Services.Fin.BudgetDraftRulesV1;

namespace CP6.Core.Services.Fin;

public sealed partial class BudgetDraftOwnerV1
{
    private sealed record ActualOriginal(BudgetCalendarV1 Calendar, BudgetActualEvidenceV1 Evidence, string Total);
    private sealed record MappingOriginal(Guid SnapshotId, BudgetPeriodMappingV1[] Periods, BudgetActualDimensionMappingV1[] Dimensions,
        string CalendarDigest, string TargetHeads, string Total, BudgetDraftLineV1[] Lines);

    internal async Task<BudgetActualSnapshotV1> SnapshotActual(Frame frame, BudgetActualRequestV1 request, CancellationToken ct)
    {
        await RequireActualRead(frame, ct);
        if (!BudgetDraftSourcesV1.Exact(request.Policy) || request.ExactCut is { } locator && !BudgetDraftSourcesV1.Exact(locator))
            throw Error("BUDGET_ACTUAL_SELECTION_INVALID");
        var calendar = await sources.Calendar(frame.Ledger, request.FiscalYear, ct);
        if (calendar.CalendarId != request.CalendarId) throw Error("BUDGET_CALENDAR_STALE", 412);
        var selection = new BudgetActualSelectionV1(frame.Ledger.Scope(db.CurrentTenantId), frame.Subject,
            calendar, request.Policy, request.ExactCut);
        var evidence = await sources.CommittedActual(selection, ct);
        ValidateActual(calendar, evidence);
        await sources.RequireActualHistory(selection, evidence, ct);
        var total = ActualMoney(Total(evidence.Buckets.SelectMany(bucket => bucket.Amounts.Select(period => period.Value))));
        var id = await frame.Store.AddOriginal(frame.Subject, "ACTUAL", null, null, null, new ActualOriginal(calendar, evidence, total), ct);
        return new(id, calendar, evidence, total);
    }

    internal async Task<BudgetActualSnapshotV1> ActualSnapshotOriginal(Frame frame, Guid id, CancellationToken ct)
    {
        var body = await ReadActual(frame, id, ct);
        return new(id, body.Calendar, body.Evidence, body.Total);
    }

    internal async Task<BudgetMappingPreviewV1> PreviewMapping(Frame frame, Guid rootId, BudgetMappingRequestV1 request,
        CancellationToken ct)
    {
        var source = await ReadActual(frame, request.SnapshotId, ct);
        var root = await FindRoot(frame, rootId, ct);
        await RequireAction(frame, "copy", ct);
        var calendar = await ReadCalendar(frame, root, ct);
        var policy = await sources.PlanningPolicy(frame.Ledger, ct);
        if (source.Calendar.Currency != calendar.Currency || source.Calendar.FiscalYear != calendar.FiscalYear - 1)
            throw Error("UNSUPPORTED_ACTUAL_COPY_MAPPING");
        var choices = await Choices(frame, ct);
        var periodIds = Ids(calendar);
        var sourceIds = Ids(source.Calendar);
        if (request.Periods.Length != sourceIds.Length || request.Periods.Any(map => map is null) ||
            !request.Periods.Select(map => map.SourcePeriodId).Order().SequenceEqual(sourceIds.Order()) ||
            !request.Periods.Select(map => map.TargetPeriodId).Order().SequenceEqual(periodIds.Order()))
            throw Error("UNSUPPORTED_ACTUAL_COPY_MAPPING");
        var bySource = request.Periods.ToDictionary(map => map.SourcePeriodId, map => map.TargetPeriodId);
        if (request.Dimensions.Length != source.Evidence.Buckets.Length || request.Dimensions.Any(map => map is null) ||
            !request.Dimensions.Select(map => map.SourceBucketId).Order()
                .SequenceEqual(source.Evidence.Buckets.Select(bucket => bucket.Id).Order()))
            throw Error("BUDGET_MASTER_MAPPING_INCOMPLETE");
        var mappings = request.Dimensions.ToDictionary(map => map.SourceBucketId);
        var lines = new List<BudgetDraftLineV1>();
        var targets = new HashSet<(Guid, Guid?, string?, Guid?)>();
        foreach (var bucket in source.Evidence.Buckets)
        {
            var mapping = mappings[bucket.Id];
            if (!BudgetDraftSourcesV1.Exact(mapping.Account) || mapping.Center?.Kind != bucket.CenterKind ||
                mapping.CostObject?.Kind != bucket.CostObjectKind) throw Error("BUDGET_DIMENSION_UNPROVEN");
            var target = new BudgetBucketV1(mapping.Account, Selection(mapping.Center), Selection(mapping.CostObject));
            if (!targets.Add(BucketKey(target))) throw Error("BUDGET_MAPPING_DUPLICATE_BUCKET");
            await sources.RequireCurrent(frame.Ledger, frame.Actor, choices, target, ct);
            var amounts = bucket.Amounts.Select(p =>
                new BudgetPeriodValueV1(bySource[p.PeriodId], Money(Amount(p.Value), policy.Scale))).ToArray();
            lines.Add(Line(Guid.NewGuid(), target, new("MANUAL", PeriodAmounts: amounts), periodIds, null, policy));
        }
        if (Total(lines.Select(line => line.AnnualAmount)) != Amount(source.Total)) throw Error("BUDGET_TOTAL_NOT_CONSERVED");
        var expiry = DateTimeOffset.UtcNow.AddMinutes(15);
        var original = new MappingOriginal(request.SnapshotId, request.Periods, request.Dimensions, calendar.Digest,
            TargetHeads(frame, choices, policy), source.Total, lines.ToArray());
        var id = await frame.Store.AddOriginal(frame.Subject, "MAPPING", rootId, null, expiry, original, ct);
        return new(id, rootId, request.SnapshotId, expiry, source.Total, source.Total, original.Lines);
    }

    internal async Task<BudgetMappingPreviewV1> MappingOriginalView(Frame frame, Guid root, Guid id, CancellationToken ct)
    {
        var (row, original) = await ReadMapping(frame, id, ct);
        if (row.RootId != root) throw Hidden();
        return new(id, root, original.SnapshotId, row.ExpiresAt ?? throw Hidden(), original.Total, original.Total, original.Lines);
    }

    private async Task<BudgetDraftLineV1[]> AttachMapping(Frame frame, BudgetDraftStoreV1.Root root, BudgetCalendarV1 calendar,
        BudgetPlanningPolicyV1 policy, Guid mappingId, CancellationToken ct)
    {
        var (row, original) = await ReadMapping(frame, mappingId, ct);
        if (row.RootId != root.Id) throw Hidden();
        await RequireAction(frame, "copy", ct);
        if (row.ExpiresAt <= DateTimeOffset.UtcNow || original.CalendarDigest != calendar.Digest)
            throw Error("PREVIEW_STALE", 412);
        try
        {
            var choices = await Choices(frame, ct);
            if (TargetHeads(frame, choices, policy) != original.TargetHeads) throw Error("PREVIEW_STALE", 412);
            foreach (var line in original.Lines) await sources.RequireCurrent(frame.Ledger, frame.Actor, choices, line.Bucket, ct);
        }
        catch (OrderPriceCorrectionException error) when (error.Status == 422) { throw Error("PREVIEW_STALE", 412); }
        if (Total(original.Lines.Select(line => line.AnnualAmount)) != Amount(original.Total)) throw Error("BUDGET_TOTAL_NOT_CONSERVED");
        return original.Lines.Select(line => line with { Id = Guid.NewGuid() }).ToArray();
    }

    private async Task<(BudgetDraftStoreV1.Original Row, MappingOriginal Original)> ReadMapping(Frame frame, Guid id, CancellationToken ct)
    {
        await RequireActualRead(frame, ct);
        var row = await RequireOriginalRow(frame, id, "MAPPING", ct);
        await FindRoot(frame, row.RootId ?? Guid.Empty, ct);
        var original = Decode<MappingOriginal>(row.Body);
        await LoadActual(frame, original.SnapshotId, ct);
        await sources.RequireHistory(frame.Ledger, frame.Actor, original.Lines.Select(line => line.Bucket), ct);
        return (row, original);
    }

    private async Task<ActualOriginal> ReadActual(Frame frame, Guid id, CancellationToken ct)
    {
        await RequireActualRead(frame, ct);
        return await LoadActual(frame, id, ct);
    }

    private async Task<ActualOriginal> LoadActual(Frame frame, Guid id, CancellationToken ct)
    {
        var row = await RequireOriginalRow(frame, id, "ACTUAL", ct);
        var original = Decode<ActualOriginal>(row.Body);
        var selection = new BudgetActualSelectionV1(frame.Ledger.Scope(db.CurrentTenantId), frame.Subject,
            original.Calendar, original.Evidence.Policy, original.Evidence.Cut);
        await sources.RequireActualHistory(selection, original.Evidence, ct);
        return original;
    }

    private async Task RequireActualReport(Frame frame, CancellationToken ct)
    {
        if (!await HasAction(frame.Actor, Resource, ReportAction, ct)) throw Hidden();
    }

    private async Task RequireActualRead(Frame frame, CancellationToken ct)
    {
        await RequireActualReport(frame, ct);
        const string journalResource = "fin-journal";
        if (frame.Actor.DataScopes.GetValueOrDefault(journalResource, 5) != 5 ||
            frame.Actor.FieldPerms.GetValueOrDefault(journalResource)?.Values.Any(value => value >= 3) == true ||
            !await HasAction(frame.Actor, journalResource, "view", ct)) throw Hidden();
    }

    private static void ValidateActual(BudgetCalendarV1 calendar, BudgetActualEvidenceV1 evidence)
    {
        var ids = Ids(calendar).Order().ToArray();
        if (evidence.Buckets is not { Length: <= MaxLines } ||
            evidence.Buckets.Any(bucket => bucket is null || bucket.Id == Guid.Empty ||
                !BudgetDraftSourcesV1.Exact(bucket.Source?.Account) ||
                !Known(bucket.CenterKind, bucket.Source!.Center) || !Known(bucket.CostObjectKind, bucket.Source.CostObject) ||
                bucket.Lineage is not { Length: > 0 } || bucket.Lineage.Any(reference => !BudgetDraftSourcesV1.Exact(reference)) ||
                bucket.Amounts is null || bucket.Amounts.Any(period => period is null) ||
                !bucket.Amounts.Select(period => period.PeriodId).Order().SequenceEqual(ids)) ||
            evidence.Buckets.Select(bucket => bucket.Id).Distinct().Count() != evidence.Buckets.Length)
            throw Error("BUDGET_ACTUAL_CUT_UNPROVEN");

        static bool Known(string kind, FinancialSourceRefV1? reference) =>
            kind == "ALL" && reference is null || kind == "EXACT" && BudgetDraftSourcesV1.Exact(reference);
    }

}
