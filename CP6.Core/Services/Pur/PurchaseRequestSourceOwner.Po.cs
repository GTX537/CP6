using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Pur.PrIntakeWire;

namespace CP6.Core.Services.Pur;

public sealed partial class PurchaseRequestSourceOwner
{
    // PR 的执行分量随 PO 提交。RFQ 的 CONSUMED 仍以来源 Owner 后续的完整覆盖回执为准。
    internal async Task<DateTimeOffset> ExecutePoClaim(DbTransaction transaction, RfqShare share, Guid claim,
        Guid orderId, Guid scheduleId, Guid portionId, CancellationToken ct)
    {
        CP6.Core.Services.Erp.BpUseScopeGate.RequireTransaction(db, transaction, serializable: true);
        var expiry = await RfqProtected(transaction, share, claim, ct);
        var changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_main_owner_v1.pr_shares SET state='EXECUTED',version=version+1
            WHERE tenant_id={Tenant} AND grant_id={share.NativeGrant}
                AND state='PROTECTED' AND version={share.ExpectedVersion + 1}
            """, ct);
        Need(changed == 1, "SOURCE_VERSION_CONFLICT", 409);
        var body = RfqCommercialWire.Canonical(new
        {
            state = "EXECUTION_BOUND",
            share.GrantRef,
            claimId = claim,
            share.Quantity,
            share.UomCode,
            poId = orderId,
            scheduleId,
            executionEffectId = portionId
        });
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_main_owner_v1.pr_outbox(tenant_id,event_id,pr_id,body)
            VALUES({Tenant},{portionId},{share.PrId},{body})
            """, ct);
        Need(expiry > clock.GetUtcNow(), "SOURCE_VERSION_CONFLICT", 409);
        return expiry;
    }
}
