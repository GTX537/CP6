using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Wms;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Pur.GoodsReceiptStoreV1;
using static CP6.Core.Services.Wms.InboundReceiptContractV1;

namespace CP6.Core.Services.Pur;

internal sealed class GoodsReceiptAcceptanceStoreV1(CP6Context db)
{
    internal const string Quality = IqcQualityNoticeV1.Owner;
    internal const string Stock = "WMS-STOCK-01/IQC";
    private Guid Tenant => db.CurrentTenantId;
    internal sealed record InboxRow(Guid Receipt, Guid Part, Guid TaskId, Guid Message, Guid Original,
        string Slot, long Sequence, string State, byte[] Body, string Digest)
    {
        internal GrIngressV1 Ack => new(Receipt, Part, Message, Original, State);
    }
    internal sealed record CommandRow(byte[] Intent, byte[] Result);
    private sealed record ApplicationRow(byte[] Body, string Digest);
    private static OrderPriceCorrectionException Conflict() => Error("GR_ACCEPTANCE_CONFLICT", 409);

    internal IQueryable<InboxRow> Inbox(string producer, string cut) => db.Database.SqlQuery<InboxRow>($"""
        SELECT receipt_id AS "Receipt",part_id AS "Part",task_id AS "TaskId",message_id AS "Message",
               original_id AS "Original",slot AS "Slot",seq AS "Sequence",state AS "State",body AS "Body",digest AS "Digest"
        FROM cp6_pur_gr_v1.quality_inbox
        WHERE tenant_id={Tenant} AND producer={producer}
          AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
          AND pg_visible_in_snapshot(writer_xid,{cut}::pg_snapshot)
        """);

    internal async Task<GrIngressV1> Receive(Guid actor, string producer, InboxRow row, string cut,
        bool authentic, CancellationToken ct)
    {
        var known = await Inbox(producer, cut).Where(r => r.Message == row.Message || r.Slot == row.Slot).ToArrayAsync(ct);
        var replay = known.SingleOrDefault(r => r.Message == row.Message && r.Digest == row.Digest);
        if (replay != null) return replay.Ack;
        var canonical = known.SingleOrDefault(r => r.Slot == row.Slot && r.State != "ALIAS" && r.State != "CONFLICT");
        if (!authentic || known.Any(r => r.Message == row.Message && r.State != "CONFLICT") ||
            canonical != null && (canonical.Original != row.Original || canonical.TaskId != row.TaskId ||
                canonical.Receipt != row.Receipt || canonical.Part != row.Part || !canonical.Body.AsSpan().SequenceEqual(row.Body)))
            row = row with { State = "CONFLICT" };
        else if (canonical != null) row = row with { State = "ALIAS" };
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_pur_gr_v1.quality_inbox
              (tenant_id,receipt_id,part_id,task_id,producer,message_id,original_id,slot,seq,state,actor_id,body,digest)
            VALUES ({Tenant},{row.Receipt},{row.Part},{row.TaskId},{producer},{row.Message},{row.Original},
                    {row.Slot},{row.Sequence},{row.State},{actor},{row.Body},{row.Digest})
            """, ct);
        if (producer == Quality && row.State is not ("ALIAS" or "CONFLICT"))
            await Enqueue(row.Receipt, row.Original, "QUALITY_RECEIVED", row.Ack, ct);
        return row.Ack;
    }

    internal Task Enqueue<T>(Guid receipt, Guid id, string kind, T value, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_pur_gr_v1.acceptance_outbox(tenant_id,event_id,receipt_id,kind,body)
            VALUES ({Tenant},{id},{receipt},{kind},{Serialize(value)})
            """, ct);

    internal Task<CommandRow?> Command(Guid actor, Guid request, Guid? receipt, string cut, CancellationToken ct) =>
        db.Database.SqlQuery<CommandRow>($"""
            SELECT intent AS "Intent", result AS "Result" FROM cp6_pur_gr_v1.acceptance_commands
            WHERE tenant_id={Tenant} AND actor_id={actor} AND request_id={request} AND ({receipt}::uuid IS NULL OR receipt_id={receipt})
              AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
              AND pg_visible_in_snapshot(writer_xid,{cut}::pg_snapshot)
            """).SingleOrDefaultAsync(ct);

    internal Task Record(Guid actor, byte[] intent, GrAcceptanceResultV1 result, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_pur_gr_v1.acceptance_commands
                (tenant_id,actor_id,request_id,receipt_id,application_id,intent,result)
            VALUES ({Tenant},{actor},{result.RequestKey},{result.ReceiptId},{result.ApplicationId},{intent},{Serialize(result)})
            """, ct);

    internal async Task<GrAcceptanceFactV1?> Fact(Guid receipt, long? revision, string cut, CancellationToken ct)
    {
        var row = await db.Database.SqlQuery<ApplicationRow>($"""
            WITH visible AS (
              SELECT id,previous_id,revision,body,digest FROM cp6_pur_gr_v1.acceptance_applications
              WHERE tenant_id={Tenant} AND receipt_id={receipt}
                AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
                AND pg_visible_in_snapshot(writer_xid,{cut}::pg_snapshot))
            SELECT a.body AS "Body",a.digest AS "Digest" FROM visible a
            WHERE CASE WHEN {revision}::bigint IS NULL THEN NOT EXISTS
              (SELECT FROM visible n WHERE n.previous_id=a.id) ELSE a.revision={revision} END
            """).SingleOrDefaultAsync(ct);
        if (row == null) return null;
        var fact = Read<GrAcceptanceFactV1>(row.Body);
        if (fact.ReceiptId != receipt || Hash(fact) != row.Digest) throw Conflict();
        return fact;
    }

    internal async Task Append(Guid actor, GrAcceptanceFactV1 fact, CancellationToken ct)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_pur_gr_v1.acceptance_applications
              (tenant_id,receipt_id,id,revision,previous_id,scope_tag,heads,actor_id,body,digest)
            VALUES ({Tenant},{fact.ReceiptId},{fact.Id},{fact.Revision},{fact.PreviousId},{fact.ScopeTag},
                    {fact.Heads},{actor},{Serialize(fact)},{Hash(fact)})
            """, ct);
        await Enqueue(fact.ReceiptId, fact.Id, "ACCEPTANCE", fact, ct);
    }

    // 同一收货根已锁定，租约只仲裁续办者，不能决定专业有效性或推导提交次序。
    internal async Task<GrClaimV1> Claim(Guid receipt, Guid actor, CancellationToken ct, GrClaimV1? expired = null)
    {
        var epoch = await db.Database.SqlQuery<long>($"""
            SELECT coalesce(max(epoch),0)+1 AS "Value" FROM cp6_pur_gr_v1.acceptance_claims
            WHERE tenant_id={Tenant} AND receipt_id={receipt}
            """).SingleAsync(ct);
        if (expired != null && expired != new GrClaimV1(receipt, epoch - 1, actor))
            throw Error("GR_LEASE_STALE", 409);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_pur_gr_v1.acceptance_claims(tenant_id,receipt_id,epoch,actor_id,expires_at)
            VALUES ({Tenant},{receipt},{epoch},{actor},clock_timestamp()+interval '5 minutes')
            """, ct);
        return new(receipt, epoch, actor);
    }

    internal async Task RequireLease(GrClaimV1 claim, Guid actor, CancellationToken ct)
    {
        if (actor != claim.ActorId || !await db.Database.SqlQuery<bool>($"""
            SELECT coalesce((SELECT actor_id={actor} AND epoch={claim.Epoch} AND expires_at>clock_timestamp()
              FROM cp6_pur_gr_v1.acceptance_claims WHERE tenant_id={Tenant} AND receipt_id={claim.ReceiptId}
              AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned() ORDER BY epoch DESC LIMIT 1),false) AS "Value"
            """).SingleAsync(ct)) throw Error("GR_LEASE_STALE", 409);
    }
}
