using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Entity.Contracts.FinCredit;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Fin.CreditExposureArV1;
using static CP6.Core.Services.Fin.CreditIdentityWireV1;

namespace CP6.Core.Services.Fin;

internal sealed record CreditLineageRevisionV1(Guid Id, Guid LineageId, long Revision, Guid? PredecessorId,
    CreditSalesScheduleV1 Schedule, string Stage, string Currency, string CommittedAmount, Guid? ArObligationId,
    string Origin, CreditRefV1 OriginRef, Guid? AdoptionResultId, ArSourceRefV1? ArBasisRef = null);

internal sealed record CreditReservationRevisionV1(Guid Id, Guid ReservationId, long Revision, Guid? PredecessorId,
    Guid LineageId, Guid LineageRevisionId, string Status, bool Countable, string Currency, string TargetAmount,
    string Delta, CreditRefV1 SourceRef);

internal sealed record CreditScheduleTargetV1(CreditSalesScheduleV1 Schedule, CreditMoneyV1 Target);

internal sealed record CreditExposureDirectoryBodyV1(CreditScopeV1 Scope, Guid PartnerId, long Revision,
    DateOnly AsOf, string SourceAsOf, string SalesInventoryDigest, CreditLineageRevisionV1[] Lineages,
    CreditReservationRevisionV1[] Reservations)
{
    // 逐交期目标随原目录的两份证明一并核证。旧目录未提供此字段时保留原字节。
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public CreditScheduleTargetV1[]? SalesTargets { get; init; }
}

internal sealed record CreditExposureDirectorySnapshotV1(CreditExposureDirectoryBodyV1 Body, string Digest,
    CreditRefV1 SalesProof, CreditRefV1 CreditProof);

public sealed record CreditAdoptionEntryV1(Guid EntryId, Guid OrderId, Guid LineId, string ScheduleId, string SourceDigest,
    string Knowledge, Guid? AdoptionResultId, CreditMoneyV1? OriginalCommitted,
    Guid? TargetLineageId, CreditRefV1? AdoptionResultRef, CreditRefV1[] SourceRefs);
public sealed record CreditAdoptionOrderV1(Guid OrderId, Guid[] ExpectedEntryIds, Guid[] AdoptedEntryIds,
    string ExpectedEntrySetDigest, string AdoptedEntrySetDigest, string Status, Guid[] UnprovenLineIds);
public sealed record CreditAdoptionManifestV1(string State, int DistinctLegacyOrderCount, int FullyAdoptedOrderCount,
    int ExposureEntryCount, int AdoptedExposureEntryCount, int UnknownEntryCount, string EntrySetDigest,
    CreditAdoptionEntryV1[] Entries, CreditAdoptionOrderV1[] OrderCoverage, CreditRefV1[] SourceFrontierRefs);

internal sealed record CreditOrderMeasureV1(string? Unbilled, string? Reserved, string? Reason);

/// <summary>读取销售和信用 Owner 共同核证的不可变目录。</summary>
internal sealed class CreditExposureDirectoryV1(CP6Context db)
{
    internal const string SalesProofKind = "SALES_EXPOSURE_CATALOG";
    internal const string ReservationProofKind = "RESERVATION_EXPOSURE_CATALOG";

    private sealed record Row(long Revision, byte[] Body, string Digest, byte[] SalesProof, byte[] CreditProof);

    internal async Task<CreditExposureDirectorySnapshotV1?> Read(Guid ledger, Guid partner, CreditScopeV1 scope,
        DateOnly day, CreditSalesInventoryV1 inventory, DateTimeOffset now, CancellationToken ct)
    {
        var store = new CreditRegistryStoreV1(db);
        store.RequireTransaction();
        var row = await db.Database.SqlQuery<Row>($"""
            SELECT revision AS "Revision",body AS "Body",encode(digest,'hex') AS "Digest",
                sales_proof AS "SalesProof",credit_proof AS "CreditProof"
            FROM cp6_fin_credit_v1.exposure_directories
            WHERE (tenant_id,ledger_id,partner_id,as_of)=({db.CurrentTenantId},{ledger},{partner},{day})
              AND recorded_xact IS DISTINCT FROM pg_current_xact_id_if_assigned()
            ORDER BY revision DESC LIMIT 1
            """).SingleOrDefaultAsync(ct);
        if (row is null) return null;

        CreditExposureDirectorySnapshotV1 snapshot;
        try
        {
            snapshot = new(CreditIdentityWireV1.Read<CreditExposureDirectoryBodyV1>(row.Body), row.Digest,
                CreditIdentityWireV1.Read<CreditRefV1>(row.SalesProof), CreditIdentityWireV1.Read<CreditRefV1>(row.CreditProof));
        }
        catch (JsonException) { return null; }

        var body = snapshot.Body;
        if (snapshot.Digest != Hash(row.Body) || body.Scope != scope || body.PartnerId != partner
            || body.Revision != row.Revision || body.AsOf != day || body.SalesInventoryDigest != inventory.Digest
            || !Utc(body.SourceAsOf, out var observed) || observed > now
            || !Ref(snapshot.SalesProof) || !Ref(snapshot.CreditProof)
            || snapshot.SalesProof.Owner != OrderSourceReader.RequirementSourceOwner
            || snapshot.CreditProof.Owner != "FIN-CREDIT"
            || snapshot.SalesProof.Purpose != SalesProofKind || snapshot.CreditProof.Purpose != ReservationProofKind)
            return null;

        var claim = Claim(body, snapshot.Digest);
        return await store.HasEvidence(ledger, SalesProofKind, snapshot.SalesProof, claim, ct, committedOnly: true)
            && await store.HasEvidence(ledger, ReservationProofKind, snapshot.CreditProof, claim, ct, committedOnly: true)
                ? snapshot : null;
    }

    internal static object Claim(CreditExposureDirectoryBodyV1 body, string digest)
        => new { body.Scope, body.PartnerId, body.Revision, body.AsOf, body.SalesInventoryDigest, Digest = digest };

    internal static CreditOrderMeasureV1 Measure(CreditExposureDirectorySnapshotV1? directory,
        CreditSalesInventoryV1 inventory, CreditArMeasureV1 ar, CreditPolicyVersionV1 policy, DateTimeOffset now)
    {
        if (directory is null || !inventory.Complete) return Unknown("SALES_OR_RESERVATION_CUT_UNPROVEN");
        var body = directory.Body;
        var rules = policy.ExposureRules.ToDictionary(rule => rule.Kind);
        Utc(body.SourceAsOf, out var observed);
        if (rules.Values.Any(rule => rule.Required && (rule.Kind is "UNBILLED_CONFIRMED_ORDER" or "ACTIVE_CREDIT_RESERVATION")
            && now - observed > TimeSpan.FromSeconds(rule.MaxAgeSeconds)))
            return Unknown("SALES_OR_RESERVATION_CUT_STALE");

        if (!TryHeads(body.Lineages, x => x.Id, x => x.LineageId, x => x.Revision, x => x.PredecessorId, out var lineages)
            || !TryHeads(body.Reservations, x => x.Id, x => x.ReservationId, x => x.Revision, x => x.PredecessorId, out var reservations))
            return Unknown("DUPLICATE_OR_BROKEN_EXPOSURE_HEAD");
        var schedules = inventory.Orders.SelectMany(order => order.Schedules).ToHashSet();
        if (!schedules.SetEquals(lineages.Select(row => row.Schedule)) || lineages.Length != schedules.Count
            || body.Lineages.Any(row => !Ref(row.OriginRef) || !Stage(row)
                || row.Origin == "LEGACY_ADOPTION" && (row.AdoptionResultId is null || row.AdoptionResultId == Guid.Empty)
                || row.Origin is not ("LEGACY_ADOPTION" or "LIVE_ACTION")
                || row.Origin == "LIVE_ACTION" && row.AdoptionResultId is not null))
            return Unknown("SALES_LINEAGE_UNPROVEN");
        var lineageById = lineages.ToDictionary(x => x.LineageId);
        var historicalLineages = body.Lineages.ToDictionary(x => x.Id);
        if (body.Lineages.Any(row => row.PredecessorId is { } prior
                && !SameSchedule(row.Schedule, historicalLineages[prior].Schedule)))
            return Unknown("SALES_LINEAGE_UNPROVEN");

        var transferred = lineages.Where(row => row.Stage == "AR_OPEN").ToArray();
        var arSalesKeys = ar.ObligationBases.Values.Where(basis => basis.Owner == OrderSourceReader.RequirementSourceOwner)
            .Select(basis => basis.Id).ToHashSet();
        bool HasBookedSchedule(CreditSalesScheduleV1 schedule) =>
            Guid.TryParse(schedule.ScheduleId, out var id) && arSalesKeys.Contains(id);

        if (transferred.Select(row => row.ArObligationId).Distinct().Count() != transferred.Length
            || transferred.Any(row => !ar.ObligationBases.TryGetValue(row.ArObligationId!.Value, out var basis)
                || basis != row.ArBasisRef)
            || lineages.Any(row => row.Stage == "ORDER_UNBILLED"
                && (arSalesKeys.Contains(row.Schedule.OrderId) || HasBookedSchedule(row.Schedule))))
            return Unknown("REPRESENTATION_DOUBLE_COUNT");
        var active = reservations.Where(row => row.Status == "RESERVED" && row.Countable).ToArray();
        if (body.Reservations.Any(row => !Ref(row.SourceRef)
                || row.Status is not ("RESERVED" or "CONSUMED" or "RELEASED" or "EXPIRED" or "SUPERSEDED")
                || !historicalLineages.TryGetValue(row.LineageRevisionId, out var stage) || stage.LineageId != row.LineageId)
            || active.Select(row => row.LineageId).Distinct().Count() != active.Length
            || active.Any(row => !lineageById.TryGetValue(row.LineageId, out var current)
                || current.Id != row.LineageRevisionId || current.Stage is "AR_OPEN" or "RELEASED"
                || HasBookedSchedule(current.Schedule)))
            return Unknown("REPRESENTATION_DOUBLE_COUNT");

        var reservationHistory = body.Reservations.ToDictionary(row => row.Id);
        if (body.Reservations.Any(row => row.PredecessorId is { } prior
                && (reservationHistory[prior].Status != "RESERVED" || row.Status == "RESERVED"
                    || reservationHistory[prior].LineageId != row.LineageId)))
            return Unknown("RESERVATION_PREDECESSOR_UNPROVEN");

        // 未开票本金与扣除该本金后证实的正预留增量可以分别计量。
        var unbilled = default(CreditAmount);
        var reserved = default(CreditAmount);
        try
        {
            foreach (var row in lineages)
            {
                if (row.Currency != policy.PolicyCurrency) return Unknown("FX_EVIDENCE_MISSING");
                var committed = Amount(row.CommittedAmount);
                if (row.Stage == "ORDER_UNBILLED" && Included(rules, "UNBILLED_CONFIRMED_ORDER"))
                    unbilled = unbilled.Add(committed);
            }
            foreach (var row in reservations.Where(row => row.Status == "RESERVED"))
            {
                if (row.Currency != policy.PolicyCurrency) return Unknown("FX_EVIDENCE_MISSING");
                var delta = Amount(row.Delta);
                var predecessor = historicalLineages[row.LineageRevisionId];
                if (row.Countable != (delta.Coefficient.Sign > 0)
                    || !Amount(row.TargetAmount).Subtract(Amount(predecessor.CommittedAmount)).Equals(delta))
                    return Unknown("RESERVATION_DELTA_UNPROVEN");
                if (row.Countable && Included(rules, "ACTIVE_CREDIT_RESERVATION")) reserved = reserved.Add(delta);
            }
            return new(unbilled.ToFieldString(CreditAmountProfile.NonNegative),
                reserved.ToFieldString(CreditAmountProfile.NonNegative), null);
        }
        catch (FormatException) { return Unknown("EXPOSURE_AMOUNT_OUT_OF_RANGE"); }
    }

    internal static CreditAdoptionManifestV1 Manifest(CreditSalesInventoryV1 inventory, CreditExposureDirectorySnapshotV1? directory)
    {
        var adopted = Array.Empty<CreditLineageRevisionV1>();
        if (directory is not null && TryHeads(directory.Body.Lineages, x => x.Id, x => x.LineageId,
                x => x.Revision, x => x.PredecessorId, out var heads))
            adopted = heads.Where(x => x.Origin == "LEGACY_ADOPTION" && x.AdoptionResultId is { } result
                    && result != Guid.Empty && Ref(x.OriginRef) && Stage(x))
                .GroupBy(x => x.AdoptionResultId).Where(rows => rows.Count() == 1).Select(rows => rows.Single()).ToArray();
        var adoptedBySchedule = adopted.ToLookup(x => x.Schedule);
        var entries = new List<CreditAdoptionEntryV1>();
        var orders = new List<CreditAdoptionOrderV1>();
        foreach (var order in inventory.Orders)
        {
            var items = order.Schedules.Select(schedule =>
            {
                var matches = adoptedBySchedule[schedule].ToArray();
                var lineage = matches.Length == 1 ? matches[0] : null;
                var entryId = StableId("ADOPTION_ENTRY", new { schedule.OrderId, schedule.LineId,
                    ScheduleId = Guid.TryParse(schedule.ScheduleId, out var id) ? id.ToString("D") : schedule.ScheduleId });
                var source = new CreditRefV1(OrderSourceReader.RequirementSourceOwner, "SalesOrderSchedule",
                    schedule.ScheduleId, schedule.OrderVersion, "CREDIT_SCHEDULE", schedule.ScheduleDigest);
                var confirmation = new CreditRefV1(OrderSourceReader.RequirementSourceOwner, "SalesConfirmation",
                    schedule.ScheduleId, schedule.OrderVersion, "CREDIT_SOURCE", schedule.ConfirmationDigest);
                return new CreditAdoptionEntryV1(entryId, schedule.OrderId, schedule.LineId, schedule.ScheduleId,
                    schedule.ScheduleDigest, lineage is not null ? "COMPLETE" : "UNKNOWN", lineage?.AdoptionResultId,
                    lineage is null ? null : new(lineage.Currency, lineage.CommittedAmount),
                    lineage?.LineageId, lineage?.OriginRef, [source, confirmation]);
            }).OrderBy(item => item.EntryId).ToArray();
            entries.AddRange(items);
            var expected = items.Select(x => x.EntryId).ToArray();
            var used = items.Where(x => x.AdoptionResultId is not null).Select(x => x.EntryId).ToArray();
            orders.Add(new(order.OrderId, expected, used, EntrySetDigest(items),
                EntrySetDigest(items.Where(x => x.AdoptionResultId is not null)),
                order.Complete && expected.SequenceEqual(used) ? "COMPLETE" : "INCOMPLETE", order.UnprovenLines));
        }
        var complete = orders.Count(x => x.Status == "COMPLETE");
        var covered = entries.Count(x => x.AdoptionResultId is not null);
        return new(directory is not null && complete == orders.Count ? "ADOPTED" : "BLOCKED", orders.Count, complete,
            entries.Count, covered, entries.Count - covered, Hash(Bytes(entries)),
            entries.ToArray(), orders.ToArray(), directory is null ? [] : [directory.SalesProof, directory.CreditProof]);
    }

    internal static Guid StableId(string domain, object value)
        => new(Convert.FromHexString(Digest("FIN-CREDIT/1/" + domain, value))[..16]);

    private static string EntrySetDigest(IEnumerable<CreditAdoptionEntryV1> values)
        => Hash(Bytes(values.Select(row => new { row.EntryId, row.SourceRefs }), normalize: true));

    private static bool Stage(CreditLineageRevisionV1 row)
        => row.Stage == "AR_OPEN" ? row.ArObligationId is not null && row.ArBasisRef is not null
            : row.ArObligationId is null && row.ArBasisRef is null
                && (row.Stage is "ORDER_UNBILLED" or "RELEASED" or "DRAFT_UNBOOKED" or "RESERVATION_ACTIVE");

    private static bool SameSchedule(CreditSalesScheduleV1 left, CreditSalesScheduleV1 right)
        => left.OrderId == right.OrderId && left.LineId == right.LineId && left.ScheduleId == right.ScheduleId;

    private static bool TryHeads<T>(T[] rows, Func<T, Guid> identity, Func<T, Guid> root, Func<T, long> version,
        Func<T, Guid?> predecessor, out T[] heads)
    {
        heads = [];
        if (rows.Select(identity).Distinct().Count() != rows.Length
            || rows.Any(row => identity(row) == Guid.Empty || root(row) == Guid.Empty || version(row) <= 0))
            return false;
        var result = new List<T>();
        foreach (var grouped in rows.GroupBy(root))
        {
            long expected = 1;
            Guid? prior = null;
            foreach (var row in grouped.OrderBy(version))
            {
                if (version(row) != expected++ || predecessor(row) != prior) return false;
                prior = identity(row);
            }
            result.Add(grouped.MaxBy(version)!);
        }
        heads = result.ToArray();
        return true;
    }

    private static CreditAmount Amount(string text) => CreditAmount.Parse(text, CreditAmountProfile.NonNegative);
    private static CreditOrderMeasureV1 Unknown(string reason) => new(null, null, reason);
}
