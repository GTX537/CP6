using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.ErpIntegration;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;

namespace CP6.Core.Services.Erp;

// 所有写入使用调用方的事务。投递租约不更新报价版本、控制或客户决定。
internal sealed class QuoteResultPublisherV1(CP6Context db, QuoteIssueStoreV1 store)
{
    private Guid Tenant => db.CurrentTenantId;
    internal sealed record Entry(CommercialRouteV1 Route, Guid Quote, long Ordinal, string EventId, byte[] Body,
        string BodyHash, string BusinessDigest, IcTrustV1 Trust);
    internal sealed record Delivery(Guid Lease, int Attempt, Entry Original);
    private sealed record Row(Guid Quote, long Ordinal, string Event, byte[] Original, string BodyHash, string BusinessDigest);

    private void RequireTransaction() => BpUseScopeGate.RequireTransaction(db,
        db.Database.CurrentTransaction?.GetDbTransaction());

    private Entry Decode(Row row)
    {
        var entry = store.Open<Entry>($"outbox/{row.Quote:D}/{row.Ordinal}", row.Original);
        var wire = CommercialOriginalV1.Capture(entry.Route, entry.BodyHash, entry.Body);
        if (entry.Route.TenantId != Tenant || entry.Quote != row.Quote || entry.Ordinal != row.Ordinal ||
            wire.Coordinates.EventId != row.Event || entry.EventId != row.Event || entry.BodyHash != row.BodyHash ||
            wire.Coordinates.BusinessDigest != row.BusinessDigest || entry.BusinessDigest != row.BusinessDigest ||
            wire.Coordinates.BusinessKey != row.Quote.ToString("D") || CommercialWireV1.Revision(wire.Coordinates.Ordinal) != row.Ordinal ||
            entry.Trust.TenantId != Tenant || entry.Trust.Authority != entry.Route.Authority ||
            entry.Trust.ContractVersion != CommercialOriginalV1.Quote || entry.Trust.Epoch != entry.Route.Epoch ||
            entry.Trust.Producer != entry.Route.Producer || !Code(entry.Trust.VerificationRef)) throw Invalid("INCOMPLETE", 409);
        return entry;
    }

    internal async Task<Entry?> Head(Guid quote, CancellationToken ct)
    {
        RequireTransaction();
        var rows = await db.Database.SqlQuery<Row>($"""
            SELECT quote_id AS "Quote",ordinal AS "Ordinal",event_id AS "Event",original AS "Original",
                body_hash AS "BodyHash",business_digest AS "BusinessDigest" FROM cp6_quote_v1.outbox
            WHERE tenant_id={Tenant} AND quote_id={quote} ORDER BY ordinal
            """).ToArrayAsync(ct);
        Entry? last = null;
        foreach (var row in rows)
        {
            var item = Decode(row);
            using var doc = JsonDocument.Parse(item.Body);
            if (item.Ordinal != (last?.Ordinal ?? 0) + 1 || last != null && (last.Route != item.Route ||
                !doc.RootElement.GetProperty("sequence").GetProperty("previousBusinessDigest").ValueEquals(last.BusinessDigest)))
                throw Invalid("INCOMPLETE", 409);
            last = item;
        }
        return last;
    }

    internal async Task Publish(CommercialIntakeService.PreparedQuote prepared, QuoteControlV1 control, CancellationToken ct)
    {
        RequireTransaction();
        var wire = prepared.Wire;
        var data = wire.Coordinates;
        var ordinal = CommercialWireV1.Revision(data.Ordinal);
        var bytes = wire.OriginalBytes();
        using var doc = JsonDocument.Parse(bytes);
        var body = doc.RootElement;
        if (control.QuoteId.ToString("D") != data.BusinessKey || !body.GetProperty("quoteStatus").ValueEquals(control.Status) ||
            !body.GetProperty("quoteVersion").ValueEquals(control.VersionNo.ToString(System.Globalization.CultureInfo.InvariantCulture)) ||
            !body.GetProperty("net").GetProperty("currency").ValueEquals(control.Currency) ||
            decimal.Parse(body.GetProperty("net").GetProperty("amount").GetString()!, System.Globalization.CultureInfo.InvariantCulture)
                != decimal.Parse(control.Net, System.Globalization.CultureInfo.InvariantCulture))
            throw Invalid("QTN_SAME_VERSION_CONTENT_CONFLICT", 409);
        await prepared.Verify(ct);
        var trust = await prepared.Register(ct);
        var entry = new Entry(wire.Route, control.QuoteId, ordinal, data.EventId, bytes, wire.BodyHash, data.BusinessDigest, trust);
        var original = store.Seal($"outbox/{entry.Quote:D}/{ordinal}", entry);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_quote_v1.outbox(tenant_id,quote_id,ordinal,event_id,version_no,revision,business_digest,body_hash,original)
            VALUES({Tenant},{entry.Quote},{ordinal},{data.EventId},{control.VersionNo},{control.Revision},{data.BusinessDigest},{wire.BodyHash},{original});
            INSERT INTO cp6_quote_v1.deliveries(tenant_id,event_id) VALUES({Tenant},{data.EventId})
            """, ct);
        if (Digest(await Head(entry.Quote, ct)) != Digest(entry)) throw Invalid("INCOMPLETE", 409);
    }

    internal async Task<Delivery?> Lease(CancellationToken ct)
    {
        RequireTransaction();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_quote_v1.deliveries SET state='DEAD',lease=NULL WHERE tenant_id={Tenant}
            AND state='LEASED' AND attempts=20 AND due_at<=clock_timestamp()
            """, ct);
        var next = await db.Database.SqlQuery<Row>($"""
            SELECT o.quote_id AS "Quote",o.ordinal AS "Ordinal",o.event_id AS "Event",o.original AS "Original",
                o.body_hash AS "BodyHash",o.business_digest AS "BusinessDigest" FROM cp6_quote_v1.outbox o
            JOIN cp6_quote_v1.deliveries d USING(tenant_id,event_id)
            WHERE d.tenant_id={Tenant} AND d.state IN ('PENDING','LEASED') AND d.due_at<=clock_timestamp() AND d.attempts<20
            AND NOT EXISTS(SELECT FROM cp6_quote_v1.outbox p JOIN cp6_quote_v1.deliveries b USING(tenant_id,event_id)
                WHERE p.tenant_id=o.tenant_id AND p.quote_id=o.quote_id AND p.ordinal<o.ordinal AND b.state<>'ACK')
            ORDER BY d.due_at,o.event_id LIMIT 1 FOR UPDATE OF d SKIP LOCKED
            """).ToArrayAsync(ct);
        if (next.Length == 0) return null;
        var item = Decode(next[0]);
        var lease = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_quote_v1.deliveries SET attempts=attempts+1,lease={lease},state='LEASED',
                due_at=clock_timestamp()+interval '30 seconds' WHERE tenant_id={Tenant} AND event_id={item.EventId}
            """, ct);
        var count = await db.Database.SqlQuery<int>($"""
            SELECT attempts AS "Value" FROM cp6_quote_v1.deliveries WHERE tenant_id={Tenant} AND event_id={item.EventId}
            """).SingleAsync(ct);
        return new(lease, count, item);
    }

    internal async Task Complete(Delivery attempt, bool ack, CancellationToken ct)
    {
        RequireTransaction();
        if (await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_quote_v1.deliveries SET lease=NULL,
            state=CASE WHEN {ack} THEN 'ACK' WHEN attempts=20 THEN 'DEAD' ELSE 'PENDING' END,
            due_at=clock_timestamp()+make_interval(secs=>CASE attempts WHEN 1 THEN 1 WHEN 2 THEN 5
                WHEN 3 THEN 30 WHEN 4 THEN 120 ELSE 600 END)
            WHERE tenant_id={Tenant} AND event_id={attempt.Original.EventId} AND lease={attempt.Lease}
                AND state='LEASED' AND attempts={attempt.Attempt} AND due_at>clock_timestamp()
            """, ct) != 1) throw Invalid("DELIVERY_LEASE_STALE", 409);
    }
}
