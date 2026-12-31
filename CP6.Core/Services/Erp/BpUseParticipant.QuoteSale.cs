using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Sale = CP6.Core.Services.Erp.SalesOrderDraftOwnerV1.QuoteDraftReceipt;

namespace CP6.Core.Services.Erp;

internal sealed partial class BpUseParticipant
{
    // 沿用报价事务已持有的伙伴及映射门。接受用途只提供历史依据，新用途独立绑定订单和意图。
    internal async Task<BpUseReceipt> RecordQuoteSale(FormalQuoteOwnerV1.SalesAdmission gate, Sale sale, CancellationToken ct)
    {
        var subject = gate.Subject;
        var accepted = gate.AcceptedUse.Receipt;
        if (!gate.Adopting || !gate.Matches(db, gate.Transaction) || sale.Source.Subject != subject ||
            sale.UseId == Guid.Empty || sale.UseId == accepted.UseKey || sale.Source.Partner != accepted.Bp ||
            sale.Source.Mapping != accepted.Mapping || gate.Validation.SalesDependencies is not { } dependencies ||
            sale.SourceDigest != FormalQuoteRulesV1.Digest(sale.Source) || gate.Prior?.PlanId != sale.Source.Preview.PlanId)
            throw BpUseScopeGate.Unproven();
        BpUseScopeGate.RequireTransaction(db, gate.Transaction);
        await QuoteGuards(subject.Tenant, accepted.Bp.LegalEntityKey, ct);
        if (gate.Validation.Mapping is { } mapping) await mapping.Verify(ct);
        await RequireQuoteReceipt(gate.AcceptedUse, ct);
        var at = await gate.Validation.Validate(subject.Actor, ct);
        var use = accepted with
        {
            UseKey = sale.UseId, Consumer = sale.Consumer, Purpose = sale.Consumer.Purpose,
            BusinessEffectKey = sale.OrderId.ToString("D"), DependencyRefs = dependencies,
            ValidatedAt = at.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture)
        };
        use = use with { ReceiptHash = ReceiptDigest(use) };
        var fingerprint = SaleFingerprint(sale, use);
        if (await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO main_bp.use_receipts (tenant_id,consumer_owner,use_key,legal_entity_key,bp_id,bp_revision,
                account_id,mapping_revision,purpose,consumer_id,consumer_version,business_effect_key,actor_display,recorded_at,fingerprint,receipt)
            VALUES ({subject.Tenant},{SalesOwner},{use.UseKey},{use.Bp.LegalEntityKey},{use.Bp.BpId},
                {long.Parse(use.Bp.Revision, CultureInfo.InvariantCulture)},{use.AccountId},{gate.Validation.Mapping?.Proof.ExpectedRevision},
                {use.Purpose},{use.Consumer.Id},{use.Consumer.Version},{use.BusinessEffectKey},{subject.Actor.ToString("D")},
                {at},{fingerprint},{JsonSerializer.Serialize(use, Json)})
            ON CONFLICT DO NOTHING
            """, ct) != 1) throw Conflict();
        gate.Access.AtCommit(async last =>
        {
            if ((await ReadQuoteSale(sale, last)).ReceiptHash != use.ReceiptHash) throw BpUseScopeGate.Unproven();
        });
        return use;
    }

    private static byte[] SaleFingerprint(Sale sale, BpUseReceipt use) => SHA256.HashData(Canonical(new
    {
        sale.Source.Subject, sale.OrderId, sale.CommandId, sale.ReceiptId, sale.AllocationId, sale.SourceDigest,
        sale.FactSnapshotDigest, use.ReceiptHash
    }));

    internal async Task<BpUseReceipt> ReadQuoteSale(Sale sale, CancellationToken ct)
    {
        var s = sale.Source.Subject;
        var partner = sale.Source.Partner;
        var stored = await db.Database.SqlQuery<Stored>($"""
            SELECT fingerprint AS "Fingerprint", receipt AS "Body" FROM main_bp.use_receipts
            WHERE tenant_id={db.CurrentTenantId} AND consumer_owner={SalesOwner} AND use_key={sale.UseId}
              AND purpose='SALES_NEW_SOURCE' AND consumer_id={sale.Consumer.Id} AND consumer_version='1'
              AND business_effect_key={sale.OrderId.ToString("D")} AND actor_display={s.Actor.ToString("D")}
              AND legal_entity_key={partner.LegalEntityKey} AND bp_id={partner.BpId} AND bp_revision::text={partner.Revision}
              AND account_id IS NOT DISTINCT FROM {sale.Source.Mapping?.AccountId}::uuid
              AND mapping_revision::text IS NOT DISTINCT FROM {sale.Source.Mapping?.MappingRevision}::text
            """).SingleOrDefaultAsync(ct) ?? throw BpUseScopeGate.Unproven();
        var use = ReadOriginal(stored.Body);
        if (s.Tenant != db.CurrentTenantId || use.UseKey != sale.UseId || use.Consumer != sale.Consumer ||
            use.Purpose != sale.Consumer.Purpose || use.Bp != partner || use.Mapping != sale.Source.Mapping ||
            use.AccountId != sale.Source.Mapping?.AccountId || use.BusinessEffectKey != sale.OrderId.ToString("D") ||
            !CryptographicOperations.FixedTimeEquals(stored.Fingerprint, SaleFingerprint(sale, use)))
            throw BpUseScopeGate.Unproven();
        return use;
    }
}
