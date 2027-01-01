using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;
using static CP6.Core.Services.Wms.SpaceAdoptionWireV1;

namespace CP6.Core.Services.Wms;

internal sealed class SpaceNonReceiptStoreV1(CP6Context db)
{
    private const string JournalOwner = "Main.Wms.SpaceAdoption.NonReceipt.v1";
    internal const string Version = "SPACE-NON-RECEIPT/1";
    private Guid Tenant => db.CurrentTenantId;
    private sealed record Row(Guid Delivery, Guid Claim, Guid Consumer, string Slot,
        byte[] Body, string Fingerprint, byte[] Raw);
    internal sealed record OriginalProof(SpaceNonReceiptProofV1 Proof, byte[] Raw);

    private static Guid[] Objects(SpaceNonReceiptProofV1 p) =>
        [p.WarehouseId, p.Command.DeliveryId, p.Command.AttemptId, p.ClaimId, p.Command.ConsumerOperationId];

    // 屏障判断也排除本事务暂写造成的相反决定。只有查回原件才过滤本事务。
    internal async Task<bool> Blocks(Guid warehouse, Guid consumer, string slot, CancellationToken ct)
    {
        var blocked = await db.Database.SqlQuery<Guid>($"""
            SELECT DISTINCT warehouse_id AS "Value" FROM cp6_wms_adoption_v1.non_receipts
              WHERE tenant_id={Tenant} AND (consumer_id={consumer} OR slot={slot})
            """).ToArrayAsync(ct);
        if (blocked.Any(id => id != warehouse)) throw SpaceTargetDefinitionService.Hidden();
        return blocked.Length != 0;
    }

    internal async Task<OriginalProof?> ReadCommitted(Guid warehouse, Guid operation, CancellationToken ct)
    {
        var row = await db.Database.SqlQuery<Row>($"""
            SELECT delivery_id AS "Delivery",claim_id AS "Claim",
              consumer_id AS "Consumer",slot AS "Slot",body AS "Body",digest AS "Fingerprint",raw AS "Raw"
            FROM cp6_wms_adoption_v1.non_receipts
            WHERE tenant_id={Tenant} AND warehouse_id={warehouse} AND operation_id={operation}
              AND recorded_xact IS DISTINCT FROM pg_current_xact_id_if_assigned()
            """).SingleOrDefaultAsync(ct);
        if (row == null) return null;
        var log = await new MainOwnerOperationJournalV1(db).ReadCommitted(JournalOwner, operation, ct)
            ?? throw Unproven();
        var p = JsonSerializer.Deserialize<SpaceNonReceiptProofV1>(row.Body) ?? throw Unproven();
        if (p.Version != Version || p.TenantId != Tenant || p.WarehouseId != warehouse ||
            p.Command is not { } c || c.OperationId != operation || c.DeliveryId != row.Delivery ||
            c.ConsumerOperationId != row.Consumer || p.ClaimId != row.Claim || p.Slot != row.Slot ||
            !Ref(p.Authorization, SourceOwner) || p.Generation <= 0 || p.ClaimRevision <= 0 ||
            !Hash(p.EventDigest) || !Hash(p.MemberManifestDigest) || !Hash(p.CutDigest) || !Hash(p.SemanticDigest) ||
            c.RawSha != Digest(row.Raw) || c.ByteLength != row.Raw.Length || row.Fingerprint != Digest(row.Body) ||
            !Encode(p).AsSpan().SequenceEqual(row.Body) || log.Contract != Version || log.State != "COMMITTED" ||
            log.Actor != p.IssuerId || !log.Objects.SequenceEqual(Objects(p)) || !Matches(log, Encode(c)) ||
            !log.Result.AsSpan().SequenceEqual(row.Body)) throw Unproven();
        return new(p, row.Raw);
    }

    internal async Task RequireUnusedOperation(Guid warehouse, Guid operation, CancellationToken ct)
    {
        var log = await new MainOwnerOperationJournalV1(db).Read(JournalOwner, operation, ct);
        if (log == null) return;
        if (log.Objects.FirstOrDefault() != warehouse) throw SpaceTargetDefinitionService.Hidden();
        throw Unproven();
    }

    internal async Task Append(OperationsAccessV1 access, SpaceNonReceiptProofV1 p, byte[] raw, CancellationToken ct)
    {
        access.RequireLocationTransaction(db, write: true);
        var c = p.Command;
        var body = Encode(p);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_wms_adoption_v1.non_receipts
              (tenant_id,warehouse_id,operation_id,delivery_id,claim_id,consumer_id,slot,body,digest,raw)
            VALUES({Tenant},{p.WarehouseId},{c.OperationId},{c.DeliveryId},{p.ClaimId},{c.ConsumerOperationId},
                   {p.Slot},{body},{Digest(body)},{raw})
            """, ct);
        await new MainOwnerOperationJournalV1(db).Store(JournalOwner, Version, c.OperationId, access.ActorId,
            Encode(c), p, Objects(p), new { p.WarehouseId, p.Site, p.Definition, p.ClaimId, p.ClaimRevision,
                p.Generation, p.EventDigest, c.ConsumerOperationId, c.PrecheckId, c.RawSha, c.ByteLength }, ct);
        access.AtCommit(async final =>
        {
            if (!await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_wms_adoption_v1.non_receipts n
                  JOIN cp6_main_owner_v1.operations j USING(tenant_id,owner,operation_id)
                  WHERE n.tenant_id={Tenant} AND n.operation_id={c.OperationId} AND n.body={body}
                    AND n.recorded_xact=pg_current_xact_id() AND j.result_bytes=n.body
                    AND j.input_bytes={Encode(c)} AND j.actor_id={access.ActorId}) AS "Value"
                """).SingleAsync(final)) throw Unproven();
        });
    }
}
