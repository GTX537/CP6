using CP6.Core.Services.Wms;
using CP6.Core.Services.Erp;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace CP6.Core.Services.Pur;

internal sealed record GrResumeCandidateV1(Guid Id, long Events);
internal sealed record GrResumeLeaseV1(Guid Request, GrClaimV1 Claim);

public sealed partial class GoodsReceiptAcceptanceV1
{
    private GrResumeIdentityV1? resumeIdentity;
    internal GrResumeSignalsV1? ResumeSignals { get; init; }
    internal GrResumeLeaseV1? ResumeLease { get; private set; }

    // 每次只在后台独占的作用域中执行一项。候选编号仍须经普通续办的全部当前门。
    internal Task<GrAcceptanceViewV1> ResumeBoundAsync(GrResumeIdentityV1 identity, Guid id,
        GrResumeLeaseV1? retry, CancellationToken ct)
    {
        resumeIdentity = identity;
        ResumeLease = retry;
        return ResumeAsync(id, ct);
    }

    // 只比较原件中的范围版和各叶实发序号，不以事务号或墙钟推断先后。事件只追加，计数只用于使退避失效。
    internal Task<GrResumeCandidateV1[]> CandidatesAsync(GrResumeIdentityV1 identity, GrResumeTargetV1 target, Guid? after,
        Guid? only, int limit, CancellationToken ct)
    {
        resumeIdentity = identity;
        return Execute(t => Visit(null, (reader, cut, token) => db.Database.SqlQuery<GrResumeCandidateV1>($"""
            /* GR_RESUME_BATCH */
            SELECT r.id AS "Id", work.events AS "Events" FROM cp6_pur_gr_v1.receipts r
            JOIN cp6_pur_gr_v1.arrivals a ON a.tenant_id=r.tenant_id AND a.id=r.arrival_id AND a.po_id=r.po_id
            JOIN cp6_po_v1.orders o ON o.tenant_id=r.tenant_id AND o.id=r.po_id
            LEFT JOIN LATERAL (
                SELECT convert_from(x.body,'UTF8')::jsonb AS fact FROM cp6_pur_gr_v1.acceptance_applications x
                WHERE x.tenant_id=r.tenant_id AND x.receipt_id=r.id
                  AND x.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
                  AND pg_visible_in_snapshot(x.writer_xid,{cut}::pg_snapshot)
                ORDER BY x.revision DESC LIMIT 1
            ) applied ON true
            CROSS JOIN LATERAL (
                SELECT count(*) AS events, bool_or(applied.fact IS NULL OR
                    CASE WHEN e.kind='SCOPE_CHANGED' THEN
                        (convert_from(e.body,'UTF8')::jsonb->>'revision')::bigint > (applied.fact->>'scopeVersion')::bigint
                    ELSE EXISTS (
                        SELECT FROM cp6_pur_gr_v1.quality_inbox i
                        JOIN jsonb_array_elements(applied.fact->'lines') l ON (l->>'partId')::uuid=i.part_id
                        WHERE i.tenant_id=e.tenant_id AND i.receipt_id=e.receipt_id AND i.original_id=e.event_id
                          AND i.producer={GoodsReceiptAcceptanceStoreV1.Quality} AND i.state NOT IN ('ALIAS','CONFLICT')
                          AND i.writer_xid=e.writer_xid AND i.seq > (l->'source'->>'sequence')::bigint
                    ) END) AS pending
                FROM cp6_pur_gr_v1.acceptance_outbox e
                WHERE e.tenant_id=r.tenant_id AND e.receipt_id=r.id AND e.kind IN ('QUALITY_RECEIVED','SCOPE_CHANGED')
                  AND e.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
                  AND pg_visible_in_snapshot(e.writer_xid,{cut}::pg_snapshot)
            ) work
            WHERE r.tenant_id={db.CurrentTenantId} AND a.environment_id={scope.EnvironmentId}
              AND o.legal={target.Legal} AND o.mode='REAL'
              AND ({after}::uuid IS NULL OR r.id>{after}) AND ({only}::uuid IS NULL OR r.id={only})
              AND EXISTS (SELECT FROM cp6_po_v1.site_access s WHERE s.tenant_id=o.tenant_id AND s.legal=o.legal
                  AND s.site=o.site AND s.mode=o.mode AND s.subject={reader.ActorId} AND s.valid_until>clock_timestamp())
              AND work.pending
            ORDER BY r.id LIMIT {limit}
            """).ToArrayAsync(token), t), ct);
    }

    // 唤醒消息与扫描均调用同一入口。补链只接收真实原包，不逐次应用已被替代的中间版本。
    public async Task<GrAcceptanceViewV1> ResumeAsync(Guid id, CancellationToken ct)
    {
        var view = await ReadAsync(id, ct);
        if (view.Commercial == "GAP")
        {
            var sources = await SourcesAsync(id, ct);
            foreach (var source in sources)
            {
                for (long n = 1; n < source.Sequence; ++n)
                {
                    var key = IqcQualityNoticeV1.MessageId(source.Stream, source.Epoch, n, "GR");
                    var original = await iqc.PriorCommercialDelivery(id, source.PartId, key, ct);
                    await IngestEnvelopeAsync(JsonSerializer.Deserialize<JsonElement>(original.Body), ct);
                }
            }
            view = await ReadAsync(id, ct);
        }
        if (view.Commercial is not ("READY" or "EMPTY_SCOPE")) return view;
        // 仅同一后台实例失败后的同一原号沿用租约。写门仍须在取锁后和提交前核实代次、主体与到期。
        var request = ResumeKey(view);
        var cached = ResumeLease?.Request == request ? ResumeLease.Claim : null;
        var claim = cached ?? await ClaimAsync(id, ct);
        while (true)
        {
            if (resumeIdentity != null) ResumeLease = new(request, claim);
            try
            {
                await ResumeClaimAsync(claim, view, ct);
                break;
            }
            catch (OrderPriceCorrectionException error) when (cached != null && error.Message == "GR_LEASE_STALE")
            {
                // 旧租约的应用已经回滚。只补领一次，期间若有其他续办者接手，不能抢回代次。
                ResumeLease = null;
                claim = await ClaimAsync(id, ct, cached);
                cached = null;
            }
            catch (OrderPriceCorrectionException error) when (error.Message == "GR_OUTCOME_UNKNOWN")
            {
                // 已发 COMMIT，只查原号和原正文。未证实登记时保留未知结果。
                var registration = await ResolveAsync(id, request, view.Tag, new(view.Heads), ct);
                if (registration.Result == null) throw;
                break;
            }
        }
        return await ReadAsync(id, ct);
    }

    internal Task<GrClaimV1> ClaimAsync(Guid id, CancellationToken ct, GrClaimV1? expired = null) =>
        Execute(t => Visit("acceptance.apply", async (reader, _, token) =>
        {
            await Disclose(reader, id, token);
            await Receipts.HoldReceipt(id, token);
            return await Store.Claim(id, reader.ActorId, token, expired);
        }, t), ct);

    private static Guid ResumeKey(GrAcceptanceViewV1 view) =>
        GoodsReceiptWireV1.StableId(new { view.ReceiptId, view.ScopeTag, view.Heads });

    internal Task<GrAcceptanceResultV1> ResumeClaimAsync(GrClaimV1 claim, GrAcceptanceViewV1 view, CancellationToken ct) =>
        claim.ReceiptId == view.ReceiptId ? Apply(claim.ReceiptId, ResumeKey(view), view.Tag, new(view.Heads), claim, ct)
            : throw Conflict();
}
