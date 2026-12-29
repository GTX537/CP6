using CP6.Core.Services.Wms;
using CP6.Core.Services.Erp;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace CP6.Core.Services.Pur;

public sealed partial class GoodsReceiptAcceptanceV1
{
    private GrResumeIdentityV1? resumeIdentity;
    internal GrResumeSignalsV1? ResumeSignals { get; init; }

    // 每次只在后台独占的作用域中执行一项。候选编号仍须经普通续办的全部当前门。
    internal Task<GrAcceptanceViewV1> ResumeBoundAsync(GrResumeIdentityV1 identity, Guid id, CancellationToken ct)
    {
        resumeIdentity = identity;
        return ResumeAsync(id, ct);
    }

    internal Task<Guid[]> CandidatesAsync(GrResumeIdentityV1 identity, GrResumeTargetV1 target, Guid? after,
        Guid? only, int limit, CancellationToken ct)
    {
        resumeIdentity = identity;
        return Execute(t => Visit(null, (reader, cut, token) => db.Database.SqlQuery<Guid>($"""
            /* GR_RESUME_BATCH */
            SELECT r.id AS "Value" FROM cp6_pur_gr_v1.receipts r
            JOIN cp6_pur_gr_v1.arrivals a ON a.tenant_id=r.tenant_id AND a.id=r.arrival_id AND a.po_id=r.po_id
            JOIN cp6_po_v1.orders o ON o.tenant_id=r.tenant_id AND o.id=r.po_id
            WHERE r.tenant_id={db.CurrentTenantId} AND a.environment_id={scope.EnvironmentId}
              AND o.legal={target.Legal} AND o.mode='REAL'
              AND ({after}::uuid IS NULL OR r.id>{after}) AND ({only}::uuid IS NULL OR r.id={only})
              AND EXISTS (SELECT FROM cp6_po_v1.site_access s WHERE s.tenant_id=o.tenant_id AND s.legal=o.legal
                  AND s.site=o.site AND s.mode=o.mode AND s.subject={reader.ActorId} AND s.valid_until>clock_timestamp())
              AND EXISTS (SELECT FROM cp6_pur_gr_v1.acceptance_outbox e
                  WHERE e.tenant_id=r.tenant_id AND e.receipt_id=r.id AND e.kind IN ('QUALITY_RECEIVED','SCOPE_CHANGED')
                    AND e.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
                    AND pg_visible_in_snapshot(e.writer_xid,{cut}::pg_snapshot))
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
        var claim = await ClaimAsync(id, ct);
        try { await ResumeClaimAsync(claim, view, ct); }
        catch (OrderPriceCorrectionException error) when (error.Message == "GR_OUTCOME_UNKNOWN")
        {
            // 已发 COMMIT，只查原号和原正文。未证实登记时保留未知结果。
            var registration = await ResolveAsync(id, ResumeKey(view), view.Tag, new(view.Heads), ct);
            if (registration.Result == null) throw;
        }
        return await ReadAsync(id, ct);
    }

    internal Task<GrClaimV1> ClaimAsync(Guid id, CancellationToken ct) =>
        Execute(t => Visit("acceptance.apply", async (reader, _, token) =>
        {
            await Disclose(reader, id, token);
            await Receipts.HoldReceipt(id, token);
            return await Store.Claim(id, reader.ActorId, token);
        }, t), ct);

    private static Guid ResumeKey(GrAcceptanceViewV1 view) =>
        GoodsReceiptWireV1.StableId(new { view.ReceiptId, view.ScopeTag, view.Heads });

    internal Task<GrAcceptanceResultV1> ResumeClaimAsync(GrClaimV1 claim, GrAcceptanceViewV1 view, CancellationToken ct) =>
        claim.ReceiptId == view.ReceiptId ? Apply(claim.ReceiptId, ResumeKey(view), view.Tag, new(view.Heads), claim, ct)
            : throw Conflict();
}
