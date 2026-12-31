using System.Globalization;

namespace CP6.Core.Services.Erp;

public sealed partial class SalesOrderDraftOwnerV1
{
    public Task<SalesDraftDetailV1> ReadDetailsAsync(Guid id, SalesDraftDetailQueryV1 query, CancellationToken ct = default) =>
        write.ExecuteDraftAsync(read, false, async (access, token) =>
        {
            var (number, root, editing, effective) = await RequireVisible(access, id, token);
            if (query.Fields is not { Length: > 0 and <= 70 } || query.Fields.Any(field => !ValidKey(field))
                || !long.TryParse(query.OrderVersion, NumberStyles.None, CultureInfo.InvariantCulture, out var version)
                || version <= 0 || Version(version) != query.OrderVersion)
                throw Invalid("ORDER_DRAFT_DETAIL_QUERY_INVALID");
            if (version > root.HeadVersion) throw Missing();
            var snapshot = version == root.EditingVersion ? editing
                : version == root.EffectiveVersion ? effective
                : await FindSnapshot(id, version, token);
            if (snapshot is null) throw Missing();
            if (version != root.EditingVersion && version != root.EffectiveVersion)
                await ReviewSources(access.Actor, root.Create, snapshot.Content, null, token, root.Quote);
            var line = snapshot.Content.Lines.SingleOrDefault(row => row.OrderLineId == query.OrderLineId);
            if (query.OrderLineId is not null && line is null) throw Missing();
            if (query.ScheduleId is { } key && (line is null || !snapshot.Content.Schedules.Any(
                    row => row.ScheduleId == key && row.OrderLineId == line.OrderLineId)))
                throw Missing();
            var origin = line is null ? null : snapshot.Imports.SingleOrDefault(row => row.OrderLineId == line.OrderLineId);
            var source = root.Create;
            var fields = new Dictionary<string, object>(StringComparer.Ordinal);
            foreach (var field in query.Fields)
            {
                object? value = field switch
                {
                    "sourceType" => source.SourceKind,
                    "sourceOwner" => source.SourceKind == QuoteKind ? "Main.QTN" : Owner,
                    "sourceObject" => source.SourceKind == QuoteKind ? source.SourceEvidence.Single() : source.ReferenceOrder,
                    "sourceObjectVersion" => source.SourceKind == QuoteKind ? source.SourceEvidence.Single().EvidenceVersion
                        : source.ReferenceOrder?.EvidenceVersion,
                    "sourceIntentKey" => source.SourceIntentKey,
                    "sourceEvidenceRefs" => source.SourceEvidence.Concat(snapshot.Content.SupplementalSourceEvidence ?? []).ToArray(),
                    "orderNumber" => number,
                    "unitPrice" => line?.PriceTerms?.UnitPrice,
                    "priceBasisQty" => line?.PriceTerms?.PriceBasisQty,
                    "priceUom" => line?.PriceTerms?.PriceUom,
                    "discountTerms" => line?.PriceTerms?.Discounts,
                    "taxTreatmentRef" => line?.PriceTerms?.TaxTreatment,
                    "shipToSnapshot" => snapshot.Content.ShipTo,
                    "importBatchKey" => origin?.PreviewId,
                    "importRowKey" => origin?.RowKey,
                    _ => null
                };
                if (value is not null) fields[field] = value;
            }
            return new SalesDraftDetailV1(new(id, query.OrderVersion, query.OrderLineId, query.ScheduleId),
                fields, [], [], clock.GetUtcNow().UtcDateTime);
        }, ct);
}
