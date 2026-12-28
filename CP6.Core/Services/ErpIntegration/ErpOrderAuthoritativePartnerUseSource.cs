using System.Data.Common;
using System.Data;
using System.Globalization;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.Core.Services.ErpIntegration;

internal sealed class ErpOrderAuthoritativePartnerUseSource(BusinessPartnerMappingAuthorityV1 verifier, TimeProvider clock) : IErpOrderPartnerUseSource
{
    private sealed class CurrentMapping
    {
        public long Revision { get; init; }
        public string Code { get; init; } = "";
        public string SemanticHash { get; init; } = "";
        public string AccountAuthority { get; init; } = "";
        public string AccountVersion { get; init; } = "";
        public Guid Scope { get; init; }
        public long Position { get; init; }
    }

    public async Task<BpUseMappingProof?> ReadAsync(CP6Context db, DbTransaction transaction, ErpOrderRequested original,
        Guid bp, string legalEntityKey, CancellationToken ct)
        => await ReadMappingAsync(db, transaction, original.TenantId, original.AccountId, original.BusinessPartnerKey,
            bp, legalEntityKey, ct);

    internal async Task<BpUseMappingProof?> ReadMappingAsync(CP6Context db, DbTransaction transaction, Guid tenant,
        Guid accountId, string partnerKey, Guid bp, string legalEntityKey, CancellationToken ct)
    {
        BpUseScopeGate.RequireTransaction(db, transaction, serializable: true);
        return (await SelectMapping(db, transaction, tenant, accountId, partnerKey, bp, legalEntityKey, null, ct))?.Proof;
    }

    internal sealed record Selection(BpUseMappingProof Proof, Guid Scope, string AccountVersion,
        BusinessPartnerMappingAuthorityBindingV1 Account, BusinessPartnerMappingAuthorityBindingV1 Decision,
        BusinessPartnerWorkspaceV1.OwnerDecisionRow Signed);

    // 只接受同一报价事务核过的受理来源。原订单和信用入口仍先强制 Serializable。
    internal async Task<Selection> ReadQuoteAsync(CP6Context db, NpgsqlTransaction tx, CommercialIntakeService.QuoteSource source,
        Guid actor, string partnerKey, FormalQuoteOwnerV1.PartnerValidation validation, CancellationToken ct)
    {
        await source.RequireHeld(db, tx, actor, ct);
        var origin = source.Origin;
        if (tx.IsolationLevel != IsolationLevel.ReadCommitted || !origin.IsIntake || origin.AccountId is not { } account)
            throw BpUseScopeGate.Unproven();
        await BpUseScopeGate.RequireBeforeEstimateAndQuoteAsync(db, ct);
        await RequireMappingGuards(db, ct);
        return await SelectMapping(db, tx, origin.Tenant, account, partnerKey, origin.Customer, origin.Legal, validation, ct)
            ?? throw BpUseScopeGate.Unproven();
    }

    internal async Task<Selection> HoldRenewalAsync(CP6Context db, NpgsqlTransaction tx,
        BpMappingRenewalCommandV1 command, string code, bool writer, CancellationToken ct)
    {
        BpUseScopeGate.RequireTransaction(db, tx);
        if (tx.IsolationLevel != IsolationLevel.ReadCommitted ||
            !await db.Database.SqlQuery<bool>($"""
                SELECT main_bp.use_scope_held({db.CurrentTenantId},{command.LegalEntityKey},{writer}) AS "Value"
                """).SingleAsync(ct)) throw BpUseScopeGate.LockUnproven();
        await RequireMappingGuards(db, ct);
        return await SelectMapping(db, tx, db.CurrentTenantId, command.AccountId, code, command.BpId,
            command.LegalEntityKey, new FormalQuoteOwnerV1.PartnerValidation(db), ct) ?? throw BpUseScopeGate.Unproven();
    }

    // 主写守卫与不可变保护分别登记，重叠表必须两项齐备。
    internal static async Task RequireMappingGuards(CP6Context db, CancellationToken ct)
    {
        if (!await db.Database.SqlQueryRaw<bool>("""
            WITH required AS (
              SELECT unnest(ARRAY['mapping_authorities','mapping_readers','mapping_slots','mapping_revisions',
                'mapping_reverse_claims','mapping_evidence_guards','mapping_use_guards','mapping_audit','mapping_events',
                'mapping_owner_decisions']) AS rel,'require_mapping_scope_writer' AS name,31 AS kind,
                'main_bp.require_mapping_scope_writer()'::regprocedure AS fn
              UNION ALL
              SELECT unnest(ARRAY['mapping_account_identities','mapping_account_observations','mapping_revisions',
                'mapping_contexts','mapping_consumed_previews','mapping_audit','mapping_events','mapping_projection_reads',
                'mapping_owner_decisions']),'preserve_mapping_original',27,'main_bp.protect_history()'::regprocedure)
            SELECT NOT EXISTS(SELECT FROM required g WHERE NOT EXISTS(
              SELECT FROM pg_catalog.pg_trigger t WHERE t.tgrelid=to_regclass('main_bp.'||g.rel) AND t.tgname=g.name
                AND t.tgfoid=g.fn AND t.tgtype=g.kind AND t.tgenabled IN ('O','A') AND NOT t.tgisinternal
                AND t.tgqual IS NULL AND t.tgnargs=0 AND t.tgattr=''::int2vector)) AS "Value"
            """).SingleAsync(ct)) throw BpUseScopeGate.LockUnproven();
    }

    private async Task<Selection?> SelectMapping(CP6Context db, DbTransaction transaction, Guid tenant, Guid accountId,
        string partnerKey, Guid bp, string legalEntityKey, FormalQuoteOwnerV1.PartnerValidation? validation, CancellationToken ct)
    {
        if (tenant != db.CurrentTenantId || !await db.Database.SqlQuery<bool>($"""
            SELECT main_bp.use_scope_held({tenant},{legalEntityKey},false) AS "Value"
            """).SingleAsync(ct)) throw BpUseScopeGate.LockUnproven();

        var rows = await db.Database.SqlQuery<CurrentMapping>($"""
            SELECT r.revision AS "Revision",r.business_partner_key AS "Code",r.semantic_hash AS "SemanticHash",
                   g.authority_hash AS "AccountAuthority",a.identity_version AS "AccountVersion",
                   s.scope_identity AS "Scope", d.position AS "Position"
              FROM main_bp.mapping_slots s JOIN main_bp.mapping_revisions r USING(tenant_id,legal_entity_key,account_id,revision)
              JOIN main_bp.mapping_reverse_claims c USING(tenant_id,legal_entity_key,account_id,revision,bp_id)
              JOIN main_bp.mapping_use_guards g USING(tenant_id,legal_entity_key,account_id,revision,semantic_hash)
              JOIN main_bp.mapping_account_observations a ON a.tenant_id=r.tenant_id AND a.observation_id=r.identity_observation_id
              JOIN main_bp.mapping_owner_decisions d ON d.tenant_id=s.tenant_id AND d.legal_entity_key=s.legal_entity_key
                   AND d.account_id=s.account_id AND d.position=s.decision_position AND d.mapping_revision=r.revision
             WHERE s.tenant_id={tenant} AND s.legal_entity_key={legalEntityKey} AND s.account_id={accountId}
               AND r.bp_id={bp} AND r.business_partner_key={partnerKey} AND NOT s.owner_conflict AND g.active
               AND g.account_business_version=a.identity_version AND g.authority_hash=a.authority_hash
             FOR SHARE OF s,c,g
            """).ToListAsync(ct);
        if (rows is not [var current]) return null;
        var account = await BusinessPartnerWorkspaceV1.ReadMappingAuthority(db, legalEntityKey, "ACCOUNT_IDENTITY", ct);
        var decision = await BusinessPartnerWorkspaceV1.ReadMappingAuthority(db, legalEntityKey, "ACC_MAPPING_AUTHORITY", ct);
        if (account is null || decision is null || account.OrganizationId != decision.OrganizationId ||
            current.AccountAuthority != BusinessPartnerWorkspaceV1.MappingAuthorityHash(account)) return null;
        var signed = await db.Database.SqlQuery<BusinessPartnerWorkspaceV1.OwnerDecisionRow>($"""
            SELECT position AS "Position",mapping_revision AS "MappingRevision",decision_id AS "DecisionId",scope_epoch AS "ScopeEpoch",
                authority_hash AS "AuthorityHash",digest AS "Digest",decision_body AS "Body",proof_body AS "Proof"
              FROM main_bp.mapping_owner_decisions
             WHERE tenant_id={tenant} AND legal_entity_key={legalEntityKey} AND account_id={accountId} AND position={current.Position}
            """).SingleOrDefaultAsync(ct);
        if (signed is null || !BusinessPartnerWorkspaceV1.VerifyCurrentOwnerSelection(signed, decision, verifier, accountId,
            current.Scope, current.Revision, current.Code, current.AccountVersion,
            validation == null ? clock.GetUtcNow() : await validation.DatabaseTime(ct))) return null;

        var snapshot = new BpUseMapping(accountId, legalEntityKey, current.Revision.ToString(CultureInfo.InvariantCulture),
            "LINKED", current.Code, current.SemanticHash);
        return new(new(transaction, tenant, bp, current.Revision, snapshot, false),
            current.Scope, current.AccountVersion, account, decision, signed);
    }
}
