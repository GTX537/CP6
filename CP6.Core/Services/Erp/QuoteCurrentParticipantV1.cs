using System.Security.Cryptography;
using System.Text.Json;
using CP6.Core.Services.ErpIntegration;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;

namespace CP6.Core.Services.Erp;

internal sealed partial class BpUseParticipant
{
    // Q28 和 Q23 只保护当前依赖并与已提交的 SALES_CONFIRM 比对，不试写新用途。
    internal async Task<QuotePreparation> HoldAcceptedQuote(NpgsqlTransaction tx, OperationsAccessV1 access,
        BusinessPartnerWorkspaceV1 workspace, FormalQuoteStoreV1.Original seal, QuotePartnerResultV1 original,
        IQuoteFinanceContextV1? contexts, FormalQuoteOwnerV1.PartnerValidation validation, CancellationToken ct,
        CommercialIntakeService.QuoteSource? source)
    {
        BpUseScopeGate.RequireTransaction(db, tx);
        var state = seal.Receipt.State;
        var tenant = db.CurrentTenantId;
        var legal = state.Body.LegalEntityKey;
        var receipt = original.Receipt;
        if (!access.OwnsContext(db) || !access.HoldsWriteFence || state.EvidenceMode != "REAL" ||
            state.TenantId != tenant || original.Tenant != tenant || original.Environment != state.EnvironmentId ||
            state.Body.Customer?.Id != receipt.Bp.BpId || receipt.Bp.LegalEntityKey != legal ||
            original.Command.Action != "ACCEPT" || original.Command.QuoteId != state.QuoteId ||
            original.Command.VersionNo != state.VersionNo || original.Command.SealDigest != state.Version?.Digest ||
            original.Origin.IsIntake != (source != null) || !await BpUseScopeGate.IsCutoverAsync(db, ct))
            throw BpUseScopeGate.Unproven();
        await EngineeringQuoteStoreV1.RequireCommitted(db, ct);
        await BpUseScopeGate.RequireBeforeEstimateAndQuoteAsync(db, ct);
        await BpUseScopeGate.LockAsync(db, legal, false, ct);
        SheetPriceSourceFenceV1.Enable(db);
        await db.Database.ExecuteSqlRawAsync("""LOCK TABLE public."T_WebBusinessPartner" IN SHARE MODE""", ct);
        await QuoteGuards(tenant, legal, ct);
        if (!await db.Database.SqlQuery<bool>($"""
            SELECT s.enabled AND s.coverage_complete AND w.primary_writer='WORKSPACE' AS "Value"
            FROM main_bp.scopes s JOIN main_bp.use_writer_scopes w USING(tenant_id,legal_entity_key)
            WHERE s.tenant_id={tenant} AND s.legal_entity_key={legal} FOR SHARE OF s,w
            """).SingleOrDefaultAsync(ct)) throw BpUseScopeGate.Unproven();
        BpUseSourceRef[]? references = null;
        OrderPriceCorrectionException PartnerChanged() => validation.Preview == null
            ? BpUseScopeGate.Unproven() : Invalid("QUOTE_PARTNER_CHANGED", 412);
        async Task HoldPartner()
        {
            var id = receipt.Bp.BpId;
            var profile = await workspace.QuoteProfile(access, id, legal, state.Body.BaseCd, receipt.Bp, ct);
            if (Text(profile.Revision) != receipt.Bp.Revision || profile.Digest != receipt.Bp.ContentHash)
                throw PartnerChanged();
            BusinessPartnerWorkspaceV1.UsePartner partner;
            try { partner = await BusinessPartnerWorkspaceV1.ReadUsePartnerAsync(db, protection, id, legal, "Customer", profile.Revision, ct); }
            catch (Exception e) when (e is CryptographicException or JsonException) { throw BpUseScopeGate.Unproven(); }
            if (partner.Code != state.Sources?.CustomerKey || partner.Hash != profile.Digest ||
                partner.Currency != receipt.Currency || FormalQuoteRulesV1.Digest(partner.Roles) != FormalQuoteRulesV1.Digest(receipt.Roles))
                throw PartnerChanged();
            references = await workspace.QuoteDependencies(access, tx, partner, id, state.EnvironmentId, contexts, validation, ct);
        }
        BusinessPartnerWorkspaceV1.QuoteMapping? mapping = null;
        if (source != null)
        {
            if (source.Origin != original.Origin || source.Origin.Quote != state.QuoteId ||
                source.Origin.Customer != receipt.Bp.BpId || source.Origin.AccountId != receipt.AccountId)
                throw BpUseScopeGate.Unproven();
            var renewal = validation.Preview?.RenewalId ?? original.Command.MappingRenewalId;
            if (renewal != null)
                await access.ActionAsync(FormalQuoteOwnerV1.Resource, "customer.decide", ct);
            try
            {
                mapping = await workspace.HoldQuoteMapping(access, tx, source, receipt.Bp.BpCd, validation, ct,
                    renewal, HoldPartner);
            }
            catch (OrderPriceCorrectionException e) when (validation.Preview != null &&
                e.Message == "OWNER_PARTICIPANT_UNPROVEN")
            {
                throw Invalid("QUOTE_MAPPING_UNPROVEN", 503);
            }
        }
        if (references == null) await HoldPartner();
        if (validation.Preview != null)
            validation.SalesDependencies = mapping == null ? references! : [.. references!, .. mapping.References];
        if (mapping != null) references = [.. references!, .. (mapping.AcceptedReferences ?? mapping.References)];
        if (receipt.Mapping != mapping?.Proof.Current || !receipt.DependencyRefs.SequenceEqual(references!))
            throw PartnerChanged();
        async Task Verify(CancellationToken last)
        {
            BpUseScopeGate.RequireTransaction(db, tx);
            await QuoteGuards(tenant, legal, last);
            if (source != null)
            {
                await source.Recheck(last);
                await mapping!.Verify(last);
            }
            await RequireQuoteReceipt(original, last);
        }
        return new(_ => receipt, Verify, (_, _) => throw BpUseScopeGate.Unproven());
    }
}
