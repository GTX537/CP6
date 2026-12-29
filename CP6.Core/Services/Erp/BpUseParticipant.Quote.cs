using System.Data;
using System.Globalization;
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
    private const string QuoteOwner = "Main.QTN";

    private async Task QuoteGuards(Guid tenant, string legal, CancellationToken ct)
    {
        await BpUseScopeGate.RequireGuardsAsync(db, ct);
        if (!await db.Database.SqlQuery<bool>($"""
            SELECT main_bp.use_scope_held({tenant},{legal},false) AND NOT main_bp.use_scope_held({tenant},{legal},true)
              AND NOT EXISTS (SELECT FROM (VALUES
                ('public."T_WebBusinessPartner"'::regclass,'business_partner_identity_capture',29,
                    'cp6_business_partner_identity_v1.record_change()'::regprocedure),
                ('public."T_WebBusinessPartner"'::regclass,'business_partner_identity_no_truncate',34,
                    'cp6_business_partner_identity_v1.immutable()'::regprocedure),
                ('public."T_WebBusinessPartner"'::regclass,'workspace_owner',27,'main_bp.guard_existing_root()'::regprocedure),
                ('main_bp.profile_revisions'::regclass,'immutable_history',27,'main_bp.protect_history()'::regprocedure),
                ('main_bp.profile_revisions'::regclass,'immutable_truncate',34,'main_bp.protect_history()'::regprocedure),
                ('main_bp.use_receipts'::regclass,'use_receipt_immutable',27,'main_bp.protect_history()'::regprocedure),
                ('main_bp.use_receipts'::regclass,'use_receipt_no_truncate',34,'main_bp.protect_history()'::regprocedure)
              ) g(rel,name,kind,fn) WHERE NOT EXISTS (SELECT FROM pg_catalog.pg_trigger t
                WHERE t.tgrelid=g.rel AND t.tgname=g.name AND t.tgtype=g.kind AND t.tgfoid=g.fn
                  AND t.tgenabled IN ('O','A') AND NOT t.tgisinternal AND t.tgqual IS NULL AND t.tgnargs=0))
              AND EXISTS (SELECT FROM pg_catalog.pg_locks WHERE pid=pg_backend_pid() AND granted
                AND relation='public."T_WebBusinessPartner"'::regclass AND mode='ShareLock') AS "Value"
            """).SingleAsync(ct)) throw BpUseScopeGate.LockUnproven();
    }

    internal sealed class QuotePreparation(Func<DateTimeOffset, BpUseReceipt> receipt, Func<CancellationToken, Task> verify,
        Func<QuotePartnerResultV1, CancellationToken, Task> complete)
    {
        internal BpUseReceipt At(DateTimeOffset at) => receipt(at);
        internal Task Verify(CancellationToken ct) => verify(ct);
        internal Task Complete(QuotePartnerResultV1 effect, CancellationToken ct) => complete(effect, ct);
    }

    internal async Task<QuotePreparation> PrepareQuote(NpgsqlTransaction tx, OperationsAccessV1 access,
        BusinessPartnerWorkspaceV1 workspace, FormalQuoteStoreV1.Original seal, QuotePartnerCommandV1 command,
        IQuoteFinanceContextV1? contexts, FormalQuoteOwnerV1.PartnerValidation validation, CancellationToken ct,
        CommercialIntakeService.QuoteSource? source = null)
    {
        BpUseScopeGate.RequireTransaction(db, tx);
        var state = seal.Receipt.State;
        var tenant = state.TenantId;
        var legal = state.Body.LegalEntityKey;
        var actor = access.ActorId;
        var action = command.Action == "ISSUE" ? "issue" : "customer.decide";
        if (tx.IsolationLevel != IsolationLevel.ReadCommitted || !access.OwnsContext(db) || !access.HoldsWriteFence ||
            !access.Authorities.Any(a => a.Resource == FormalQuoteOwnerV1.Resource && a.Action == action && a.Source.SubjectId == actor) ||
            tenant != db.CurrentTenantId || actor == Guid.Empty || state.EvidenceMode != "REAL" ||
            state.Phase != "SEALED" || state.QuoteId != command.QuoteId || state.VersionNo <= 0 ||
            state.VersionNo != command.VersionNo || state.Version?.Digest != command.SealDigest ||
            state.Body.Customer is not { } identity || !Reference(identity, "Main.BP") ||
            command.CommandKey == Guid.Empty || command.UseKey == Guid.Empty || command.EffectId == Guid.Empty ||
            !await BpUseScopeGate.IsCutoverAsync(db, ct)) throw BpUseScopeGate.Unproven();
        access.RequireLocationTransaction(db, true);
        await EngineeringQuoteStoreV1.RequireCommitted(db, ct);
        await BpUseScopeGate.RequireBeforeEstimateAndQuoteAsync(db, ct);
        await BpUseScopeGate.LockAsync(db, legal, false, ct);
        SheetPriceSourceFenceV1.Enable(db);
        // 七张目录表的写触发器要求法人排他门。修订由不可变触发器和已持门的头指针保护。
        await db.Database.ExecuteSqlRawAsync("""
            LOCK TABLE public."T_WebBusinessPartner" IN SHARE MODE;
            """, ct);
        await QuoteGuards(tenant, legal, ct);
        if (!await db.Database.SqlQuery<bool>($"""
            SELECT s.enabled AND s.coverage_complete AND w.primary_writer='WORKSPACE' AS "Value"
            FROM main_bp.scopes s JOIN main_bp.use_writer_scopes w USING(tenant_id,legal_entity_key)
            WHERE s.tenant_id={tenant} AND s.legal_entity_key={legal} FOR SHARE OF s,w
            """).SingleOrDefaultAsync(ct)) throw BpUseScopeGate.Unproven();

        var id = identity.Id;
        if (command.MappingRenewalId is { } renewal && (renewal == Guid.Empty || source == null || command.Action is not ("ACCEPT" or "ISSUE")))
            throw BpUseScopeGate.Unproven();
        BusinessPartnerWorkspaceV1.UsePartner? preparedPartner = null;
        BpUseSourceRef[]? dependencies = null;
        async Task HoldPartner()
        {
            var profile = await workspace.QuoteProfile(access, id, legal, state.Body.BaseCd, null, ct);
            try
            {
                preparedPartner = await BusinessPartnerWorkspaceV1.ReadUsePartnerAsync(db, protection, id, legal, "Customer", profile.Revision, ct);
            }
            catch (Exception error) when (error is CryptographicException or JsonException) { throw BpUseScopeGate.Unproven(); }
            if (preparedPartner.Hash != profile.Digest || preparedPartner.Code != state.Sources?.CustomerKey)
                throw BpUseScopeGate.Unproven();
            dependencies = await workspace.QuoteDependencies(access, tx, preparedPartner, id, state.EnvironmentId, contexts, validation, ct);
        }
        BusinessPartnerWorkspaceV1.QuoteMapping? mapping = null;
        if (source != null)
        {
            var origin = source.Origin;
            if (origin.Quote != state.QuoteId || origin.Tenant != tenant || origin.Environment != state.EnvironmentId ||
                origin.Legal != legal || origin.Customer != id || origin.Offer != state.Body.OfferKey ||
                state.Sources?.CustomerKey is not { Length: > 0 } code) throw BpUseScopeGate.Unproven();
            mapping = await workspace.HoldQuoteMapping(access, tx, source, code, validation, ct, command.MappingRenewalId, HoldPartner, action);
        }
        if (preparedPartner == null) await HoldPartner();
        var partner = preparedPartner!;
        var sources = dependencies!;
        if (mapping != null) sources = [.. sources, .. mapping.References];
        if (!sources.Any(r => r.Purpose == "BP_IDENTITY" && r.Owner == BusinessPartnerIdentityOwnerV1.Owner &&
            r.Id == id.ToString("D") && r.Version == identity.Version && r.Digest == identity.Digest))
            throw BpUseScopeGate.Unproven();
        var consumer = new BpUseSourceRef(QuoteOwner, command.QuoteId.ToString("D"), Text(command.VersionNo),
            command.SealDigest, command.Purpose);
        if (await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM main_bp.use_receipts WHERE tenant_id={tenant} AND consumer_owner={QuoteOwner}
              AND (use_key={command.UseKey} OR business_effect_key={command.EffectId.ToString("D")}
                OR (consumer_id={consumer.Id} AND consumer_version={consumer.Version} AND purpose={consumer.Purpose}))) AS "Value"
            """).SingleAsync(ct)) throw Conflict();

        // 先固定参与者及来源，报价取得全部门后才用共同数据库时点形成回执。
        var basis = new BpUseReceipt(command.UseKey, new(id, partner.Code, legal, Text(partner.Revision), partner.Hash),
            source?.Origin.AccountId, mapping?.Proof.Current, command.Purpose, consumer, partner.Roles, partner.Currency,
            sources, "", command.EffectId.ToString("D"), "");
        var basisDigest = ReceiptDigest(basis);
        BpUseReceipt At(DateTimeOffset at)
        {
            var stamped = basis with { ValidatedAt = at.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture) };
            return stamped with { ReceiptHash = ReceiptDigest(stamped) };
        }
        // 代次最后写入。回滚至任一前序保存点都会恢复先前值，哪怕外层已经持有同一法人门。
        var generation = Guid.NewGuid().ToString("D");
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT set_config('cp6.quote_bp_prepared',{generation},true)", ct);
        var used = false;
        async Task Verify(CancellationToken token)
        {
            BpUseScopeGate.RequireTransaction(db, tx);
            if (db.CurrentTenantId != tenant || access.ActorId != actor || ReceiptDigest(basis) != basisDigest ||
                !await db.Database.SqlQuery<bool>($"""
                    SELECT coalesce(current_setting('cp6.quote_bp_prepared',true)={generation},false) AS "Value"
                    """).SingleAsync(token)) throw BpUseScopeGate.LockUnproven();
            await QuoteGuards(tenant, legal, token);
            if (source != null)
            {
                await source.Recheck(token);
                await mapping!.Verify(token);
            }
        }
        async Task Complete(QuotePartnerResultV1 effect, CancellationToken token)
        {
            await Verify(token);
            var now = effect.RecordedAt;
            var receipt = At(now);
            if (used || effect.Actor != actor || effect.Tenant != tenant || effect.Command != command ||
                (source == null ? !effect.Origin.IsManual : effect.Origin != source.Origin) ||
                effect.Environment != state.EnvironmentId || effect.Mode != state.EvidenceMode ||
                effect.Receipt.ReceiptHash != receipt.ReceiptHash || ReceiptDigest(effect.Receipt) != receipt.ReceiptHash ||
                !await FormalQuoteOwnerV1.HasQuoteEffect(db, protection, effect, token)) throw BpUseScopeGate.Unproven();
            used = true;
            var fingerprint = QuoteFingerprint(effect);
            var raw = JsonSerializer.Serialize(receipt, Json);
            if (await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO main_bp.use_receipts (tenant_id,consumer_owner,use_key,legal_entity_key,bp_id,bp_revision,
                    account_id,mapping_revision,purpose,consumer_id,consumer_version,business_effect_key,actor_display,recorded_at,fingerprint,receipt)
                VALUES ({tenant},{QuoteOwner},{receipt.UseKey},{legal},{id},{partner.Revision},{receipt.AccountId},
                    {mapping?.Proof.ExpectedRevision},{receipt.Purpose},
                    {consumer.Id},{consumer.Version},{receipt.BusinessEffectKey},{actor.ToString("D")},{now},{fingerprint},{raw})
                ON CONFLICT DO NOTHING
                """, token) != 1) throw Conflict();
        }
        return new(At, Verify, Complete);
    }

    private static byte[] QuoteFingerprint(QuotePartnerResultV1 effect) => SHA256.HashData(Canonical(new
    {
        effect.Tenant, effect.Environment, effect.Mode, effect.Actor, effect.Command, effect.Origin,
        effect.Effect, effect.EvidenceDigest, effect.Receipt.ReceiptHash
    }));

    internal async Task RequireQuoteReceipt(QuotePartnerResultV1 effect, CancellationToken ct)
    {
        var r = effect.Receipt;
        var stored = await db.Database.SqlQuery<Stored>($"""
            SELECT fingerprint AS "Fingerprint",receipt AS "Body" FROM main_bp.use_receipts
            WHERE tenant_id={db.CurrentTenantId} AND consumer_owner={QuoteOwner} AND use_key={r.UseKey}
              AND bp_id={r.Bp.BpId} AND legal_entity_key={r.Bp.LegalEntityKey} AND bp_revision::text={r.Bp.Revision}
              AND consumer_id={r.Consumer.Id} AND consumer_version={r.Consumer.Version} AND purpose={r.Purpose}
              AND account_id IS NOT DISTINCT FROM {r.AccountId}::uuid
              AND mapping_revision::text IS NOT DISTINCT FROM {r.Mapping?.MappingRevision}::text
              AND actor_display={effect.Actor.ToString("D")}
              AND business_effect_key={r.BusinessEffectKey}
            """).SingleOrDefaultAsync(ct);
        if (stored == null || !CryptographicOperations.FixedTimeEquals(stored.Fingerprint, QuoteFingerprint(effect)) ||
            ReadOriginal(stored.Body).ReceiptHash != r.ReceiptHash || ReceiptDigest(r) != r.ReceiptHash)
            throw BpUseScopeGate.Unproven();
    }
}
