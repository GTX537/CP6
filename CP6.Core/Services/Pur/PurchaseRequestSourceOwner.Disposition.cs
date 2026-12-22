using System.Data.Common;
using System.Globalization;
using CP6.Core.Services.Erp;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Pur.PrIntakeWire;

namespace CP6.Core.Services.Pur;

internal sealed record PoSourceDisposition(Guid OperationId, Guid ApplicationId, Guid OrderId, Guid ScheduleId,
    Guid EffectId, Guid ClaimId, Guid PrId, Guid GrantId, long GrantVersion, string Quantity, string UomCode, string ProposalHash);
internal sealed record PoSourceAccount(Guid RootId, string SourceDigest, decimal Executed, decimal Disposed, DateTimeOffset Until);

public sealed partial class PurchaseRequestSourceOwner
{
    private sealed record ExecutionRow(Guid RootId, byte[] Digest, decimal Quantity, byte[] Execution);

    // 读取授权原件、执行回执和每次消费后处置。原 Grant 保持 EXECUTED，不会重新获得 FREE 全量。
    internal async Task<PoSourceAccount> PoAccount(DbTransaction transaction, Guid actor, Guid order, Guid schedule,
        PoSourcePart part, string site, string legal, string item, bool write, CancellationToken ct)
    {
        BpUseScopeGate.RequireTransaction(db,transaction,serializable:true);
        var share = part.Share;
        Need(share.GrantRef.Owner == Owner && Guid.TryParse(share.GrantRef.Id,out var id) && id == share.NativeGrant &&
            share.GrantRef.Version == share.PrRevision.ToString(CultureInfo.InvariantCulture), "PO_SOURCE_UNPROVEN",409);
        var current = await RfqLeaf(transaction,share.PrId,share.NativeGrant,share.PrRevision,false,null,ct);
        Need(current.Environment == "REAL" && current.Site == site && current.Legal == legal && current.Item == item &&
            current.Share.LineId == share.LineId && current.Share.Quantity == share.Quantity &&
            current.Share.UomCode == share.UomCode && current.Share.ExpectedVersion == share.ExpectedVersion + 2 &&
            await authority.CurrentSubjectAsync(ct) == actor, "PO_SOURCE_UNPROVEN",409);
        if (write)
        {
            var access = await ReadAccess(null,ct);
            var head = await ReadHead(share.PrId,ct);
            var scope = await Scope(access,head.Legal,head.Site,head.Creator,false,ct,true,head.Department);
            Need(scope.Claim && access.Actor.UserId == actor && access.Actor.ActionKeys.Contains("pur-pr:convert"),"NOT_FOUND",404);
            Fields(access,true,"Source");
            Need(head.Revision == share.PrRevision && head.State == "APPROVED" && head.Approval == "APPLIED",
                "PO_SOURCE_UNPROVEN",409);
        }
        var row = await db.Database.SqlQuery<ExecutionRow>($"""
            SELECT s.root_id AS "RootId",r.source_digest AS "Digest",s.quantity AS "Quantity",o.body AS "Execution"
            FROM cp6_main_owner_v1.pr_shares s JOIN cp6_main_owner_v1.pr_roots r USING(tenant_id,root_id)
            JOIN cp6_main_owner_v1.pr_claims c USING(tenant_id,grant_id)
            JOIN cp6_main_owner_v1.pr_outbox o ON o.tenant_id=s.tenant_id AND o.event_id={part.EffectId}
            JOIN cp6_po_v1.portions p ON p.tenant_id=s.tenant_id AND p.effect_id=o.event_id
            WHERE s.tenant_id={Tenant} AND o.pr_id={share.PrId} AND s.grant_id={share.NativeGrant}
              AND c.claim_id={part.ClaimId} AND c.expected_version={share.ExpectedVersion}
              AND s.state='EXECUTED' AND s.version=c.expected_version+2 AND p.claim_id=c.claim_id
              AND p.grant_id=s.grant_id AND p.grant_version=c.expected_version AND p.po_id={order}
              AND p.schedule_id={schedule} AND p.qty=s.quantity AND p.uom=s.uom
              AND cp6_pur_gr_v1.committed_tuple(s.xmin) AND cp6_pur_gr_v1.committed_tuple(c.xmin)
              AND cp6_pur_gr_v1.committed_tuple(o.xmin) AND cp6_pur_gr_v1.committed_tuple(p.xmin)
            """).SingleOrDefaultAsync(ct) ?? throw Error("PO_SOURCE_UNPROVEN",409);
        var original = RfqCommercialWire.Parse<PoExecution>(row.Execution);
        Need(original.State=="EXECUTION_BOUND" && original.PoId==order && original.ScheduleId==schedule &&
            original.ExecutionEffectId==part.EffectId && original.ClaimId==part.ClaimId && original.GrantRef.Owner==Owner &&
            original.GrantRef.Version==share.GrantRef.Version && Guid.TryParse(original.GrantRef.Id,out var grant) &&
            grant==share.NativeGrant && original.Quantity==share.Quantity && original.UomCode==share.UomCode,
            "PO_SOURCE_UNPROVEN",409);
        var disposed = await db.Database.SqlQuery<decimal>($"""
            SELECT coalesce(sum(quantity),0) AS "Value" FROM cp6_main_owner_v1.pr_po_dispositions
            WHERE tenant_id={Tenant} AND grant_id={share.NativeGrant} AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
            """).SingleAsync(ct);
        Need(disposed<=row.Quantity,"PO_SOURCE_UNPROVEN",409);
        return new(row.RootId,RfqCommercialWire.Hash(row.Digest),row.Quantity,disposed,current.Expires);
    }

    private sealed record PoExecution(string State,RfqRef GrantRef,Guid ClaimId,string Quantity,string UomCode,
        Guid PoId,Guid ScheduleId,Guid ExecutionEffectId);

    internal async Task RequireOriginalDisposition(DbTransaction transaction,PoSourceDisposition prior,CancellationToken ct)
    {
        BpUseScopeGate.RequireTransaction(db,transaction,serializable:true);
        var original=await db.Database.SqlQuery<byte[]>($"""
            SELECT original AS "Value" FROM cp6_main_owner_v1.pr_po_dispositions
            WHERE tenant_id={Tenant} AND operation_id={prior.OperationId} AND application_id={prior.ApplicationId}
              AND effect_id={prior.EffectId} AND grant_id={prior.GrantId} AND grant_version={prior.GrantVersion}
              AND claim_id={prior.ClaimId} AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
            """).SingleOrDefaultAsync(ct);
        Need(original!=null && original.AsSpan().SequenceEqual(RfqCommercialWire.Canonical(prior)),"PO_SOURCE_UNPROVEN",409);
    }

    internal async Task DisposePoExecution(DbTransaction transaction, PoSourceDisposition request, decimal protectedQuantity, CancellationToken ct)
    {
        BpUseScopeGate.RequireTransaction(db,transaction,serializable:true);
        var bytes = RfqCommercialWire.Canonical(request);
        var prior = await db.Database.SqlQuery<byte[]>($"""
            SELECT original AS "Value" FROM cp6_main_owner_v1.pr_po_dispositions
            WHERE tenant_id={Tenant} AND operation_id={request.OperationId}
              AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
            """).SingleOrDefaultAsync(ct);
        if (prior!=null)
        {
            Need(prior.AsSpan().SequenceEqual(bytes),"PO_SOURCE_CONFLICT",409);
            return;
        }
        var qty = decimal.Parse(RfqCommercialWire.DecimalText(request.Quantity,19,6),CultureInfo.InvariantCulture);
        Need(qty>0 && protectedQuantity>=0,"PO_SOURCE_CONFLICT",409);
        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_main_owner_v1.pr_po_dispositions
                (tenant_id,operation_id,application_id,pr_id,grant_id,claim_id,effect_id,grant_version,quantity,uom,original)
            SELECT s.tenant_id,{request.OperationId},{request.ApplicationId},o.pr_id,s.grant_id,p.claim_id,p.effect_id,
                   p.grant_version,{qty},p.uom,{bytes}
            FROM cp6_main_owner_v1.pr_shares s JOIN cp6_po_v1.portions p USING(tenant_id,grant_id)
            JOIN cp6_main_owner_v1.pr_outbox o ON o.tenant_id=s.tenant_id AND o.event_id=p.effect_id
            WHERE s.tenant_id={Tenant} AND s.grant_id={request.GrantId} AND s.state='EXECUTED' AND o.pr_id={request.PrId}
              AND p.claim_id={request.ClaimId} AND p.effect_id={request.EffectId} AND p.schedule_id={request.ScheduleId}
              AND p.po_id={request.OrderId} AND p.uom={request.UomCode} AND p.grant_version={request.GrantVersion}
              AND s.version=p.grant_version+2 AND p.qty=s.quantity AND s.quantity >= {qty}+{protectedQuantity}+
              (SELECT coalesce(sum(d.quantity),0) FROM cp6_main_owner_v1.pr_po_dispositions d
               WHERE d.tenant_id=s.tenant_id AND d.grant_id=s.grant_id)
            """,ct);
        Need(inserted==1,"PO_SOURCE_CONFLICT",409);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_main_owner_v1.pr_outbox(tenant_id,event_id,pr_id,body)
            VALUES({Tenant},{request.OperationId},{request.PrId},{bytes})
            """,ct);
    }
}
