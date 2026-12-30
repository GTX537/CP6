using System.Security.Cryptography;
using System.Text.Json;
using CP6.Core.Services.ErpIntegration;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using Selection = CP6.Core.Services.ErpIntegration.ErpOrderAuthoritativePartnerUseSource.Selection;

namespace CP6.Core.Services.Erp;

public sealed partial class BusinessPartnerWorkspaceV1
{
    private sealed record RenewalPlan(BpMappingRenewalBindingV1 Binding, string Permission, Selection Selected,
        MappingAccount Prior);
    private sealed record RenewalAttempt(BpMappingRenewalV1? Original, RenewalPlan? Plan);
    private sealed record RenewalEnvelope(BpMappingRenewalV1 Proof, MappingAccount Observation);

    // 对外只回显原请求坐标和可选用的证明，不披露签认材料、范围或其他主体的记录。
    private static HttpResult RenewalReceipt(BpMappingRenewalV1 proof)
    {
        var command = proof.Binding.Command;
        return new(new
        {
            command.CommandId, command.LegalEntityKey, command.AccountId, command.BpId,
            mappingRevision = Revision(command.Revision), command.SemanticHash, proof.ProofId, proof.ExpiresAt
        });
    }

    public async Task<HttpResult> RenewMapping(JsonElement body, string? commandId, CancellationToken ct)
    {
        var fields = Exact(body, "legalEntityKey", "accountId", "bpId", "mappingRevision", "semanticHash");
        var command = new BpMappingRenewalCommandV1(ParseId(commandId), LegalKey(Token(fields["legalEntityKey"], 64)),
            Uuid(fields["accountId"]), Uuid(fields["bpId"]), Version(fields["mappingRevision"]), Digest(fields["semanticHash"]));
        return RenewalReceipt(await RenewMappingAsync(command, ct));
    }

    public async Task<HttpResult> ReadMappingRenewal(string? legal, string commandId, CancellationToken ct) =>
        RenewalReceipt(await RecoverMappingRenewalAsync(LegalKey(legal), ParseId(commandId), ct));

    internal Task<BpMappingRenewalV1> RecoverMappingRenewalAsync(string legal, Guid commandId, CancellationToken ct = default) =>
        RenewalDisclosure(() => owner.ExecuteAsync(Resource, CommandRead, false, async (access, token) =>
        {
            await RenewalScope(access, LegalKey(legal), false, token);
            return await RenewalOriginal(access, legal, commandId, null, token) ?? throw Missing();
        }, ct));

    internal Task<BpMappingRenewalV1> RenewMappingAsync(BpMappingRenewalCommandV1 command, CancellationToken ct = default) =>
        RenewalDisclosure(async () =>
        {
            var legal = LegalKey(command.LegalEntityKey);
            if (command.CommandId == Guid.Empty || command.AccountId == Guid.Empty || command.BpId == Guid.Empty ||
                command.Revision <= 0 || command.SemanticHash == null || !HashPattern.IsMatch(command.SemanticHash)) throw Invalid();
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    var read = await owner.ExecuteAsync(Resource, CommandRead, false, async (access, token) =>
                    {
                        await RenewalScope(access, legal, false, token);
                        var saved = await RenewalOriginal(access, legal, command.CommandId, command, token);
                        return saved != null ? new RenewalAttempt(saved, null)
                            : new RenewalAttempt(null, await PlanRenewal(access, command, false, token));
                    }, ct);
                    if (read.Original != null) return read.Original;
                    var plan = read.Plan!;
                    // 原号未登记才取证。读事务已经结束，网络等待不占 IAM、法人或映射门。
                    var request = Canonical(new MappingBridgeRequest(legal, command.AccountId, plan.Binding.Actor));
                    var original = await mappingAuthority!.ReadAsync(plan.Selected.Account, "ACCOUNT", request, ct);
                    return await owner.ExecuteAsync(Resource, CommandRead, true, async (access, token) =>
                    {
                        if (Tenant != plan.Binding.Tenant || access.ActorId != plan.Binding.Actor) throw Missing();
                        await BpUseScopeGate.LockAsync(db, legal, true, token);
                        await BpUseScopeGate.LockCommandAsync(db, command.CommandId, token);
                        await RenewalScope(access, legal, true, token);
                        var prior = await RenewalOriginal(access, legal, command.CommandId, command, token);
                        if (prior != null) return prior;
                        var current = await PlanRenewal(access, command, true, token);
                        if (current.Binding != plan.Binding || current.Permission != plan.Permission || original == null)
                            throw BpUseScopeGate.Unproven();
                        return await AppendRenewal(access, current, original, token);
                    }, ct);
                }
                catch (OrderPriceCorrectionException e) when (BindingSerializationAbort(e))
                {
                    ct.ThrowIfCancellationRequested();
                    if (attempt == 3) throw Rejected("TECHNICAL_RETRY", 503);
                }
            }
        });

    private static async Task<BpMappingRenewalV1> RenewalDisclosure(Func<Task<BpMappingRenewalV1>> action)
    {
        try { return await action(); }
        catch (OrderPriceCorrectionException e) when (e.Status is 401 or 403 or 404 ||
            e.Message == "OWNER_SCOPE_MAPPING_UNAVAILABLE") { throw Missing(); }
        catch (ScopeAuthorizationExceptionV1 e) when (e.Message is "SCOPE_MAPPING_REQUIRED" or
            "SCOPE_MAPPING_DISABLED" or "SCOPE_AUTHORITY_CHANGED" or "SCOPE_ENVIRONMENT_MISMATCH") { throw Missing(); }
    }

    private async Task RenewalScope(OperationsAccessV1 access, string legal, bool write, CancellationToken ct)
    {
        if (!access.OwnsContext(db) || !await BpUseScopeGate.IsCutoverAsync(db, ct)) throw Missing();
        var read = await access.ActionAsync(Resource, MappingRead, ct);
        await MappingAccess(read, legal, write, ct);
        await EngineeringQuoteStoreV1.RequireCommitted(db, ct);
    }

    private async Task<RenewalPlan> PlanRenewal(OperationsAccessV1 access, BpMappingRenewalCommandV1 command,
        bool writer, CancellationToken ct)
    {
        var legal = command.LegalEntityKey;
        var account = command.AccountId;
        var action = await access.ActionAsync(Resource, MappingAction, ct);
        if (mappingAuthority == null || db.Database.CurrentTransaction?.GetDbTransaction() is not NpgsqlTransaction tx ||
            !await BpUseScopeGate.PrimaryWriterAsync(db, legal, ct) ||
            !await db.Database.SqlQuery<bool>($"""
                SELECT coverage_complete AS "Value" FROM main_bp.scopes
                WHERE tenant_id={Tenant} AND legal_entity_key={legal} AND enabled
                """).SingleOrDefaultAsync(ct)) throw BpUseScopeGate.Unproven();
        await BpUseScopeGate.RequireGuardsAsync(db, ct);
        var row = await MappingRevisionAt(legal, account, command.Revision, ct);
        if (row?.BpKey == null || row.BpId != command.BpId || row.SemanticHash != command.SemanticHash ||
            row.SemanticHash != MappingSemanticHash(account, legal, command.Revision, row.BpKey)) throw BpUseScopeGate.Unproven();
        var selected = await new ErpOrderAuthoritativePartnerUseSource(mappingAuthority, clock)
            .HoldRenewalAsync(db, tx, command, row.BpKey, writer, ct);
        var prior = await ReadAccount(legal, account, row.IdentityId, ct);
        if (selected.Proof.ExpectedRevision != command.Revision || selected.Signed.MappingRevision != command.Revision ||
            selected.Proof.Current.SemanticHash != command.SemanticHash || prior == null || prior.Status != Active ||
            prior.IdentityVersion != selected.AccountVersion || prior.AuthorityHash != MappingAuthorityHash(selected.Account) ||
            prior.IdentityHash != Hash(new { accountId = account, accountCode = prior.Code, tenantId = Tenant,
                organizationId = selected.Account.OrganizationId })) throw BpUseScopeGate.Unproven();
        VerifyQuoteAccount(account, selected.Account, prior, mappingAuthority);
        var original = await FindMappingEvent(legal, account, null, command.Revision, false, ct);
        if (original == null || RequireMappingEvent(original).BpKey != row.BpKey) throw BpUseScopeGate.Unproven();
        await RequireCurrentMappingRows(selected, prior, ct);
        await RequireRenewalPartner(access, command.BpId, legal, row.BpKey, ct);
        return new(RenewalBinding(command, access.ActorId, selected, prior), action.ReadScopeVersion, selected, prior);
    }

    private async Task RequireRenewalPartner(OperationsAccessV1 access, Guid bp, string legal, string code, CancellationToken ct)
    {
        var profile = await QuoteProfile(access, bp, legal, null, null, ct);
        var partner = await ReadUsePartnerAsync(db, protection, bp, legal, "Customer", profile.Revision, ct);
        if (partner.Code != code || partner.Hash != profile.Digest) throw BpUseScopeGate.Unproven();
        foreach (var item in partner.Dependencies)
        {
            var current = await QuoteProfile(access, Guid.Parse(item.Id), legal, null, null, ct);
            if (Revision(current.Revision) != item.Version || current.Digest != item.Digest) throw BpUseScopeGate.Unproven();
        }
    }

    private BpMappingRenewalBindingV1 RenewalBinding(BpMappingRenewalCommandV1 command, Guid actor, Selection selected,
        MappingAccount prior) => new(Tenant, actor, command, selected.Scope, selected.Proof.Current.BusinessPartnerKey,
        prior.Id, prior.IdentityHash, prior.IdentityVersion, selected.Signed.DecisionId, selected.Signed.Position,
        selected.Signed.Digest, MappingAuthorityHash(selected.Decision), MappingAuthorityHash(selected.Account));

    private Task<DateTimeOffset> RenewalTime(CancellationToken ct) =>
        db.Database.SqlQueryRaw<DateTimeOffset>("""SELECT pg_catalog.clock_timestamp() AS "Value" """).SingleAsync(ct);

    // 普通观察写入持 IAM 和法人共享门。续证持法人排他门，报价已更新 IAM 根行。
    // 按来源时刻核全部较新观察，后续一致的观察不能抵消相反事实，也不能改变原期限。
    private async Task RequireConsistentObservations(string legal, Guid account, MappingAccount material, CancellationToken ct)
    {
        if (await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM main_bp.mapping_account_observations
                WHERE tenant_id={Tenant} AND legal_entity_key={legal} AND account_id={account}
                  AND authority_hash={material.AuthorityHash} AND source_as_of>{material.SourceAsOf}
                  AND (account_status<>'ACTIVE' OR identity_version<>{material.IdentityVersion}
                    OR identity_hash<>{material.IdentityHash} OR account_code<>{material.Code})) AS "Value"
            """).SingleAsync(ct)) throw BpUseScopeGate.Unproven();
    }

    private static void RenewalTerms(DateTimeOffset at, BpMappingRenewalV1 proof, Selection selected,
        BusinessPartnerMappingAuthorityV1 verifier)
    {
        var binding = proof.Binding;
        if (at < proof.SourceAsOf || at < proof.RecordedAt || at >= proof.ExpiresAt ||
            !VerifyCurrentOwnerSelection(selected.Signed, selected.Decision, verifier, binding.Command.AccountId,
                binding.Scope, binding.Command.Revision, binding.PartnerCode, binding.BusinessVersion, at))
            throw BpUseScopeGate.Unproven();
    }

    private async Task<BpMappingRenewalV1> AppendRenewal(OperationsAccessV1 access, RenewalPlan plan,
        BusinessPartnerMappingOriginalV1 original, CancellationToken ct)
    {
        var binding = plan.Binding;
        var command = binding.Command;
        var legal = command.LegalEntityKey;
        var actor = binding.Actor;
        var account = command.AccountId;
        var prior = plan.Prior;
        AccountOriginal identity;
        try { identity = ParseAccountOriginal(original.Body, account); }
        catch (Exception e) when (e is JsonException or OrderPriceCorrectionException) { throw BpUseScopeGate.Unproven(); }
        var source = PgTime(identity.SourceAsOf);
        var at = await RenewalTime(ct);
        if (identity.Availability != "FOUND" || identity.Status != Active || identity.Code != prior.Code ||
            identity.IdentityVersion != prior.IdentityVersion || source <= prior.SourceAsOf || source > at ||
            source <= at.AddMinutes(-10)) throw BpUseScopeGate.Unproven();
        var id = Guid.NewGuid();
        var observation = new MappingAccount
        {
            Id = id, Actor = actor, Code = prior.Code, Status = Active, IdentityVersion = prior.IdentityVersion,
            IdentityHash = prior.IdentityHash, AuthorityHash = prior.AuthorityHash, SourceAsOf = source,
            Expires = source.AddMinutes(10), BodyHash = RawDigest(original.Body),
            Original = Protect("mapping-account", id).Protect(original.Body),
            Trust = Protect("mapping-account-trust", id).Protect(original.ReceivedTrust)
        };
        VerifyQuoteAccount(account, plan.Selected.Account, observation, mappingAuthority!);
        var proof = new BpMappingRenewalV1(id, binding, observation.BodyHash, RawDigest(original.ReceivedTrust), source,
            observation.Expires, at, Hash(plan.Permission));
        RenewalTerms(at, proof, plan.Selected, mappingAuthority!);
        await RequireRenewalGuards(ct);
        await RequireConsistentObservations(legal, account, observation, ct);
        var body = Protect("mapping-renewal", id).Protect(Canonical(new RenewalEnvelope(proof, observation)));
        var fingerprint = Sha(Canonical(command));
        if (await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO main_bp.mapping_renewals(tenant_id,proof_id,legal_entity_key,account_id,bp_id,revision,
                scope_identity,decision_position,body_hash,source_as_of,expires_at,proof_hash,protected_proof)
            SELECT {Tenant},{id},{legal},{account},{command.BpId},{command.Revision},{binding.Scope},
                {binding.DecisionPosition},{proof.BodyHash},{source},{proof.ExpiresAt},{proof.Reference.Digest},{body}
            WHERE NOT EXISTS(SELECT FROM main_bp.mapping_account_observations
                WHERE tenant_id={Tenant} AND account_id={account} AND body_hash={proof.BodyHash})
            ON CONFLICT (tenant_id,body_hash) DO NOTHING
            """, ct) != 1) throw Rejected("ACCOUNT_ORIGINAL_REPLAYED", 409);
        if (await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO main_bp.mapping_renewal_commands(tenant_id,actor_id,command_id,legal_entity_key,proof_id,fingerprint)
            VALUES({Tenant},{actor},{command.CommandId},{legal},{id},{fingerprint})
            """, ct) != 1 || await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO main_bp.mapping_renewal_audit(tenant_id,actor_id,command_id,legal_entity_key,proof_id,recorded_at,authority_digest)
            VALUES({Tenant},{actor},{command.CommandId},{legal},{id},{at},{proof.AuthorityDigest})
            """, ct) != 1) throw BpUseScopeGate.Unproven();

        access.AtCommit(async last =>
        {
            await RequireRenewalGuards(last);
            if (await RenewalOriginal(access, legal, command.CommandId, command, last) != proof ||
                !await db.Database.SqlQuery<bool>($"""
                    SELECT main_bp.use_scope_held({Tenant},{legal},true) AS "Value"
                    """).SingleAsync(last)) throw BpUseScopeGate.LockUnproven();
            await RequireCurrentMappingRows(plan.Selected, prior, last);
        });
        access.MappingRenewalFinalCheck = async last =>
        {
            await RequireConsistentObservations(legal, account, observation, last);
            RenewalTerms(await RenewalTime(last), proof, plan.Selected, mappingAuthority!);
        };
        return proof;
    }

    private async Task RequireRenewalGuards(CancellationToken ct)
    {
        if (!await db.Database.SqlQueryRaw<bool>("""
            SELECT NOT EXISTS (
                SELECT FROM unnest(ARRAY['mapping_renewals','mapping_renewal_commands','mapping_renewal_audit']) r(name)
                CROSS JOIN (VALUES ('require_mapping_scope_writer',31,'main_bp.require_mapping_scope_writer()'::regprocedure),
                    ('preserve_mapping_original',27,'main_bp.protect_history()'::regprocedure),
                    ('preserve_mapping_truncate',34,'main_bp.protect_history()'::regprocedure)) g(name,kind,fn)
                WHERE NOT EXISTS (SELECT FROM pg_catalog.pg_trigger t WHERE t.tgrelid=to_regclass('main_bp.'||r.name)
                    AND t.tgname=g.name AND t.tgtype=g.kind AND t.tgfoid=g.fn AND t.tgenabled IN ('O','A')
                    AND NOT t.tgisinternal AND t.tgqual IS NULL AND t.tgnargs=0 AND t.tgattr=''::int2vector)
            ) AS "Value"
            """).SingleAsync(ct)) throw BpUseScopeGate.LockUnproven();
    }

    private sealed class RenewalResultRow
    {
        public Guid Id { get; init; }
        public string Legal { get; init; } = "";
        public byte[] Fingerprint { get; init; } = [];
        public DateTimeOffset Recorded { get; init; }
        public string AuthorityDigest { get; init; } = "";
    }

    // 原号只在本人和原法人范围内查回。已失效的证明仍可查，但不会因此恢复有效。
    private async Task<BpMappingRenewalV1?> RenewalOriginal(OperationsAccessV1 access, string legal, Guid id,
        BpMappingRenewalCommandV1? input, CancellationToken ct)
    {
        var row = await db.Database.SqlQuery<RenewalResultRow>($"""
            SELECT c.proof_id AS "Id",c.legal_entity_key AS "Legal",c.fingerprint AS "Fingerprint",
                a.recorded_at AS "Recorded",a.authority_digest AS "AuthorityDigest"
            FROM main_bp.mapping_renewal_commands c JOIN main_bp.mapping_renewal_audit a
                USING(tenant_id,legal_entity_key,actor_id,command_id,proof_id)
            WHERE c.tenant_id={Tenant} AND c.actor_id={access.ActorId} AND c.command_id={id}
            """).SingleOrDefaultAsync(ct);
        if (row == null) return null;
        if (row.Legal != legal) throw Missing();
        var proof = (await OpenRenewal(row.Id, legal, ct)).Proof;
        var binding = proof.Binding;
        var command = binding.Command;
        await QuoteProfile(access, command.BpId, legal, null, null, ct);
        if ((await ReadMappingSlot(legal, command.AccountId, false, ct))?.Revision == null) throw Missing();
        if (binding.Actor != access.ActorId || command.CommandId != id || proof.RecordedAt != row.Recorded ||
            proof.AuthorityDigest != row.AuthorityDigest || !CryptographicOperations.FixedTimeEquals(row.Fingerprint,
                Sha(Canonical(command)))) throw BpUseScopeGate.Unproven();
        if (input != null && command != input) throw Rejected("COMMAND_IDEMPOTENCY_CONFLICT", 409);
        return proof;
    }

    private sealed class RenewalRow
    {
        public Guid Account { get; init; }
        public Guid Partner { get; init; }
        public long Revision { get; init; }
        public Guid Scope { get; init; }
        public long Position { get; init; }
        public string BodyHash { get; init; } = "";
        public DateTimeOffset Source { get; init; }
        public DateTimeOffset Expires { get; init; }
        public string Digest { get; init; } = "";
        public byte[] Body { get; init; } = [];
    }

    private async Task<RenewalEnvelope> OpenRenewal(Guid id, string legal, CancellationToken ct)
    {
        var row = await db.Database.SqlQuery<RenewalRow>($"""
            SELECT account_id AS "Account",bp_id AS "Partner",revision AS "Revision",scope_identity AS "Scope",
                decision_position AS "Position",body_hash AS "BodyHash",source_as_of AS "Source",expires_at AS "Expires",
                proof_hash AS "Digest",protected_proof AS "Body" FROM main_bp.mapping_renewals
            WHERE tenant_id={Tenant} AND legal_entity_key={legal} AND proof_id={id}
            """).SingleOrDefaultAsync(ct) ?? throw BpUseScopeGate.Unproven();
        byte[]? plaintext = null;
        try
        {
            plaintext = Protect("mapping-renewal", id).Unprotect(row.Body);
            var envelope = JsonSerializer.Deserialize<RenewalEnvelope>(plaintext, Json) ?? throw BpUseScopeGate.Unproven();
            var proof = envelope.Proof;
            var binding = proof.Binding;
            var cmd = binding.Command;
            var observed = envelope.Observation;
            if (proof.ProofId != id || binding.Tenant != Tenant || cmd.LegalEntityKey != legal ||
                cmd.AccountId != row.Account || cmd.BpId != row.Partner || cmd.Revision != row.Revision ||
                binding.Scope != row.Scope || binding.DecisionPosition != row.Position || proof.Reference.Digest != row.Digest ||
                proof.BodyHash != row.BodyHash || proof.SourceAsOf != row.Source || proof.ExpiresAt != row.Expires ||
                proof.RecordedAt < row.Source || proof.RecordedAt >= row.Expires || row.Source.AddMinutes(10) != row.Expires ||
                observed.Id != id || observed.Actor != binding.Actor || observed.Status != Active || observed.BodyHash != row.BodyHash ||
                observed.IdentityHash != binding.IdentityHash || observed.IdentityVersion != binding.BusinessVersion ||
                observed.AuthorityHash != binding.AccountAuthorityHash || observed.SourceAsOf != row.Source ||
                observed.Expires != row.Expires) throw BpUseScopeGate.Unproven();
            return envelope;
        }
        catch (Exception e) when (e is CryptographicException or JsonException) { throw BpUseScopeGate.Unproven(); }
        finally { if (plaintext != null) CryptographicOperations.ZeroMemory(plaintext); }
    }
}
