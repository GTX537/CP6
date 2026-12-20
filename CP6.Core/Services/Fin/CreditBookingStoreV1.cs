using System.Globalization;
using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Fin.CreditIdentityWireV1;

namespace CP6.Core.Services.Fin;

public sealed record CreditCommandV1(string CommandId);
public sealed record CreditReserveV1(string CommandId, CreditRefV1 EvaluationRef, Guid? ExceptionId, Guid? Supersedes);
public sealed record CreditRequestV1(string CommandId, CreditRefV1 EvaluationRef, string Reason);
public sealed record CreditDecisionV1(string CommandId, string Decision, CreditMoneyV1 Maximum, string ValidTo,
    CreditRefV1 EvidenceRef, string Reason);
public sealed record CreditAdminV1(string CommandId, Guid PartnerId, string Action, string? Deadline);
public sealed record CreditSliceV1(Guid LineId, string ScheduleId, string Quantity, string Target,
    Guid LineageId, Guid PredecessorId, string Delta);
public sealed record CreditReservationV1(Guid Id, string Revision, string State, CreditEvaluationSubjectV1 Subject,
    CreditPolicyRefV1 PolicyRef, CreditRefV1 EvaluationRef, string Delta, string ExpiresAt, Guid? ExceptionId,
    CreditSliceV1[] Slices, string Frontier, string ETag);
public sealed record CreditExceptionV1(Guid Id, string Revision, string State, CreditRefV1 EvaluationRef,
    CreditEvaluationSubjectV1 Subject, CreditPolicyRefV1 PolicyRef, CreditMoneyV1? Maximum, string? ValidTo,
    int Used, string Reason, string ETag);
public sealed record CreditCutoverV1(Guid PartnerId, string State, string Epoch, string ManifestDigest, string Deadline, string ETag);
public sealed record CreditTransferV1(Guid LineageId, Guid PreviousId, Guid SuccessorId, string Stage,
    string SignedAmount, Guid? ObligationId);
public sealed record CreditStageReceiptV1(Guid LineageId, Guid RevisionId, Guid PreviousId, string Revision,
    Guid OrderId, Guid LineId, string ScheduleId, string ScheduleDigest, string Quantity, string Stage, CreditMoneyV1 Committed);
public sealed record CreditOpenReceiptV1(Guid ResourceId, CreditRefV1 D13, ArSourceRefV1 Basis, CreditMoneyV1 Open,
    DateOnly EffectiveDate, DateOnly DueDate, byte[] Original);
public sealed record CreditFinalProofV1(CreditRefV1 OwnerResult, CreditTransferV1[] Transfers, CreditRefV1[] Obligations,
    CreditStageReceiptV1[] LineageSuccessors, CreditOpenReceiptV1[] Aggregates, CreditBindingUseV1? Binding,
    string CompositeProof, byte[] OriginalResult);
public sealed record CreditWriteResultV1(string Kind, string Status, CreditCommandQueryRefV1 CommandQueryRef,
    CreditRefV1 FinanceReceipt, CreditReservationV1? Reservation, CreditExceptionV1? Exception, CreditCutoverV1? Cutover,
    CreditEvaluationViewV1? Evaluation, CreditFinalProofV1? Final)
{
    public bool IsExecutionPermit => false;
}

internal sealed record CreditChangeV1(CreditLineageRevisionV1[] Lineages, CreditReservationRevisionV1[] Reservations,
    long DirectoryRevision, CreditReservationV1? Superseded = null);
internal sealed record CreditEventV1(Guid Operation, Guid Actor, Guid Ledger, Guid Partner, Guid? Order, Guid[] DisclosedOrders,
    long Revision, CreditWriteResultV1 Result, CreditChangeV1? Change, Guid? Requester, Guid? Reviewer,
    CreditRefV1? Evidence, ArSourceCutV1? ArCut, byte[]? UseReceipt, string[] Locks);

internal sealed class CreditBookingStoreV1(CP6Context db)
{
    internal sealed record Row(byte[] Body, bool Pending);
    private Guid Tenant => db.CurrentTenantId;

    internal async Task<CreditEventV1?> Find(Guid ledger, Guid id, string kind, CancellationToken ct)
    {
        var row = await db.Database.SqlQuery<Row>($"""
            SELECT body AS "Body",recorded_xact IS NOT DISTINCT FROM pg_current_xact_id_if_assigned() AS "Pending"
            FROM cp6_fin_credit_v1.booking_events
            WHERE tenant_id={Tenant} AND ledger_id={ledger} AND
                CASE {kind} WHEN 'reservation' THEN (reservation_id={id} OR retired_id={id}) WHEN 'exception' THEN exception_id={id}
                ELSE operation_id={id} END
            ORDER BY revision DESC LIMIT 1
            """).SingleOrDefaultAsync(ct);
        if (row?.Pending == true) throw Error("CREDIT_ORIGINAL_PENDING", 409);
        if (row is null) return null;
        var entry = Read<CreditEventV1>(row.Body);
        return kind == "reservation" && entry.Change?.Superseded is { } old && old.Id == id
            ? entry with { Result = entry.Result with { Reservation = old } } : entry;
    }

    internal async Task<long> Revision(Guid ledger, Guid partner, CancellationToken ct) =>
        await db.Database.SqlQuery<long>($"""
            SELECT coalesce(max(revision),0) AS "Value" FROM cp6_fin_credit_v1.booking_events
            WHERE (tenant_id,ledger_id,partner_id)=({Tenant},{ledger},{partner})
            """).SingleAsync(ct);

    // 两份原目录证明验证后才可叠加同账套、伙伴的本地后继。跨日未吸收的活动预留不能消失。
    internal async Task<CreditExposureDirectorySnapshotV1?> IncludeChanges(Guid ledger,
        CreditExposureDirectorySnapshotV1? source, CancellationToken ct)
    {
        if (source is null) return null;
        var body = source.Body;
        var rows = await db.Database.SqlQuery<Row>($"""
            SELECT body AS "Body",recorded_xact IS NOT DISTINCT FROM pg_current_xact_id_if_assigned() AS "Pending"
            FROM cp6_fin_credit_v1.booking_events
            WHERE (tenant_id,ledger_id,partner_id)=({Tenant},{ledger},{body.PartnerId})
              AND kind<>'ADMIN' ORDER BY revision
            """).ToArrayAsync(ct);
        if (rows.Length == 0) return source;
        if (rows.Any(row => row.Pending)) return null;
        var stages = body.Lineages.ToList();
        var reservations = body.Reservations.ToList();
        var changes = rows.Select(x => Read<CreditEventV1>(x.Body).Change).OfType<CreditChangeV1>().ToArray();
        foreach (var change in changes)
        {
            if (change.DirectoryRevision > body.Revision) return null;
            foreach (var item in change.Lineages)
            {
                var match = stages.Find(row => row.Id == item.Id);
                if (match is not null && match != item) return null;
                if (match is null) stages.Add(item);
            }
            foreach (var item in change.Reservations)
            {
                var match = reservations.Find(row => row.Id == item.Id);
                if (match is not null && match != item) return null;
                if (match is null) reservations.Add(item);
            }
        }
        // 新目录若仍声称已转移的旧头有效，拒绝选边。旧目录上的本地后继仍由同一条链计量。
        foreach (var change in changes.Where(x => x.DirectoryRevision < body.Revision))
        {
            if (change.Lineages.Any(item => !body.Lineages.Contains(item))
                || change.Reservations.Any(item => item.Revision > 1
                    && body.Reservations.Any(old => old.ReservationId == item.ReservationId)
                    && !body.Reservations.Contains(item))) return null;
        }
        var combined = body with { Lineages = stages.ToArray(), Reservations = reservations.ToArray() };
        return source with { Body = combined, Digest = Hash(Bytes(combined)) };
    }

    internal async Task Append(CreditEventV1 entry, CancellationToken ct)
    {
        var body = Bytes(entry);
        var result = entry.Result;
        var reservation = result.Reservation?.Id;
        var exception = result.Exception?.Id;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_credit_v1.booking_events
                (tenant_id,ledger_id,partner_id,revision,operation_id,actor_id,kind,order_id,reservation_id,exception_id,retired_id,body,digest)
            VALUES ({Tenant},{entry.Ledger},{entry.Partner},{entry.Revision},{entry.Operation},{entry.Actor},{result.Kind},
                {entry.Order},{reservation},{exception},{entry.Change?.Superseded?.Id},{body},sha256({body}))
            """, ct);
        var payload = Bytes(new { entry.Operation, entry.Ledger, entry.Partner, entry.Order, entry.Revision,
            result.Kind, result.Status, result.FinanceReceipt, result.Final?.CompositeProof });
        await Enqueue("FIN-CREDIT");
        if (result.Final is { } final) await Enqueue(final.OwnerResult.Owner);

        Task Enqueue(string owner) => db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_credit_v1.booking_outbox(tenant_id,operation_id,owner,payload,digest)
            VALUES ({Tenant},{entry.Operation},{owner},{payload},sha256({payload}))
            """, ct);
    }

    internal static string RevisionText(long revision) => revision.ToString(CultureInfo.InvariantCulture);
}
