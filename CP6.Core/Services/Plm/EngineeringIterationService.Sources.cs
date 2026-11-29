using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Plm.EngineeringProductValuesV1;

namespace CP6.Core.Services.Plm;

public sealed partial class EngineeringIterationService
{
    private async Task RequireOrigin(OperationsAccessV1 access, EngineeringRevisionOriginV1 origin,
        EngineeringProductRefV1? product, CancellationToken ct)
    {
        switch (origin.Type)
        {
            case "NEW_PRODUCT":
                return;
            case "LEGACY_REVIEW":
                if (product == null) throw Error("ENGINEERING_PRODUCT_REQUIRED", 422);
                await new EngineeringRevisionOwnerV1(db, owner).VerifyLegacyOrigin(access, origin.LegacyRef!, product, ct);
                return;
            case "CHANGE":
                // WP05-26 接入真实批准 ECO 后才能核对父基线、产品和批准范围。
                throw Error("ENGINEERING_PARENT_CHANGE_OWNER_REQUIRED", 503);
            default:
                throw Error("ENGINEERING_ORIGIN_INVALID", 400);
        }
    }

    private async Task RequireSettledRequests(Guid iteration, CancellationToken ct)
    {
        // 退回或撤回会使本地阶段先回到设计中。逐轮核外发业务原件和终态回执，
        // 包括已由新授权接替的撤回命令。只在当前 ITER 对象上返回阻塞结论。
        var environment = scope.EnvironmentId;
        var tenant = db.CurrentTenantId;
        var ready = await db.Database.SqlQueryRaw<bool>("""
            SELECT cp6_iteration_review_control_v1.effects_ready()
               AND cp6_iteration_withdrawal_delivery_v1.ready()
               AND cp6_iteration_review_application_v1.ready()
               AND cp6_iteration_application_delivery_v1.ready() AS "Value"
            """).SingleAsync(ct);
        if (!ready) throw Error("ITERATION_EXTERNAL_REQUEST_UNAVAILABLE", 503);

        var pending = await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (
                SELECT FROM cp6_iteration_review_control_v1.heads
                WHERE environment_id={environment} AND tenant_id={tenant} AND iteration_id={iteration} AND state='IN_REVIEW'
                UNION ALL
                SELECT FROM cp6_iteration_review_control_v1.withdrawals w
                LEFT JOIN cp6_iteration_withdrawal_delivery_v1.delivery d
                  ON (d.environment_id,d.tenant_id,d.outbox_id)=(w.environment_id,w.tenant_id,w.outbox_id)
                WHERE w.environment_id={environment} AND w.tenant_id={tenant} AND w.iteration_id={iteration}
                  AND d.state IS DISTINCT FROM 'WITHDRAWN'
                  AND NOT EXISTS (SELECT FROM cp6_iteration_review_control_v1.withdrawals next
                      WHERE (next.environment_id,next.tenant_id,next.iteration_id,next.submission_id,next.previous_command_id)
                          =(w.environment_id,w.tenant_id,w.iteration_id,w.submission_id,w.command_id))
                UNION ALL
                SELECT FROM cp6_iteration_review_application_v1.receipts r
                LEFT JOIN cp6_iteration_application_delivery_v1.delivery d
                  ON (d.environment_id,d.tenant_id,d.outbox_id)=(r.environment_id,r.tenant_id,r.event_id)
                WHERE r.environment_id={environment} AND r.tenant_id={tenant} AND r.iteration_id={iteration}
                  AND d.state IS DISTINCT FROM 'RECORDED'
            ) AS "Value"
            """).SingleAsync(ct);
        if (pending) throw Error("ITERATION_EXTERNAL_REQUEST_PENDING", 409);
    }
}
