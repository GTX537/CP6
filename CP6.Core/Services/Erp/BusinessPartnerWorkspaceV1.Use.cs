using System.Security.Cryptography;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.ErpIntegration;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Integration;
using Npgsql;
using CP6.Entity.DomainModels.Erp;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Erp;

public sealed partial class BusinessPartnerWorkspaceV1
{
    internal async Task ReadQuoteMapping(OperationsAccessV1 access, string legal, CancellationToken ct)
    {
        if (!access.OwnsContext(db)) throw Missing();
        var read = await access.ActionAsync(Resource, MappingRead, ct);
        await MappingAccess(read, legal, false, ct);
    }

    internal sealed record QuoteMapping(BpUseMappingProof Proof, BpUseSourceRef[] References,
        Func<CancellationToken, Task> Verify, string Generation, Func<CancellationToken, Task> RequireHeld,
        Action<DateTimeOffset> CheckTerms, Guid? RenewalId, Func<CancellationToken, Task>? CheckRenewal = null,
        BpUseSourceRef[]? AcceptedReferences = null);

    private Task<string> QuoteMappingGeneration(CancellationToken ct) =>
        db.Database.SqlQueryRaw<string>("""
            SELECT coalesce(pg_catalog.current_setting('cp6.quote_mapping_generation',true),'') AS "Value"
            """).SingleAsync(ct);

    internal async Task<QuoteMapping> HoldQuoteMapping(OperationsAccessV1 access, NpgsqlTransaction tx,
        CommercialIntakeService.QuoteSource source, string code, FormalQuoteOwnerV1.PartnerValidation validation, CancellationToken ct,
        Guid? renewalId = null, Func<Task>? holdPartner = null, string renewalAction = "customer.decide")
    {
        var legal = source.Origin.Legal;
        if (mappingAuthority == null || !access.OwnsContext(db) || !access.HoldsWriteFence || validation.Intake != source ||
            source.Origin.AccountId is not { } account || account == Guid.Empty) throw BpUseScopeGate.Unproven();
        await source.RequireHeld(db, tx, access.ActorId, ct);
        if (renewalId != null)
        {
            bool Granted(string action) => access.Authorities.Any(a => a.Resource == FormalQuoteOwnerV1.Resource &&
                a.Action == action && a.Source.SubjectId == access.ActorId);
            if (renewalId == Guid.Empty || renewalAction is not ("edit" or "confirm" or "issue" or "customer.decide") ||
                !Granted(renewalAction) || renewalAction == "confirm" && !Granted("version.seal") ||
                !await db.Database.SqlQuery<bool>($"""
                    SELECT main_bp.use_scope_held({Tenant},{legal},false) AND NOT main_bp.use_scope_held({Tenant},{legal},true) AS "Value"
                    """).SingleAsync(ct)) throw BpUseScopeGate.LockUnproven();
            await CP6.Core.Services.Plm.EngineeringQuoteStoreV1.RequireCommitted(db, ct);
        }
        var read = await access.ActionAsync(Resource, MappingRead, ct);
        // 保存点可能在受理锁之后、映射锁之前。只有映射自己的事务标记消失才允许重取。
        var previous = validation.Mapping;
        var held = await QuoteMappingGeneration(ct);
        if (held != "")
        {
            if (previous == null || previous.Generation != held || previous.Proof.Current.BusinessPartnerKey != code ||
                previous.RenewalId != renewalId)
                throw BpUseScopeGate.LockUnproven();
            await MappingAccess(read, legal, false, ct);
            await previous.Verify(ct);
            return previous;
        }
        var selected = await new ErpOrderAuthoritativePartnerUseSource(mappingAuthority, clock)
            .ReadQuoteAsync(db, tx, source, access.ActorId, code, validation, ct);
        var proof = selected.Proof;
        var revision = proof.ExpectedRevision;
        var signed = selected.Signed;
        var current = await MappingRevisionAt(legal, account, revision, ct);
        if (current == null || current.BpId != proof.Partner || current.BpKey != code || signed.MappingRevision != revision ||
            current.SemanticHash != proof.Current.SemanticHash || current.SemanticHash != MappingSemanticHash(account, legal, revision, code))
            throw BpUseScopeGate.Unproven();
        var observation = await ReadAccount(legal, account, current.IdentityId, ct);
        if (observation == null || observation.Status != "ACTIVE" || observation.IdentityVersion != selected.AccountVersion ||
            observation.AuthorityHash != MappingAuthorityHash(selected.Account) ||
            observation.IdentityHash != Hash(new { accountId = account, accountCode = observation.Code, tenantId = Tenant,
                organizationId = selected.Account.OrganizationId })) throw BpUseScopeGate.Unproven();
        VerifyQuoteAccount(account, selected.Account, observation, mappingAuthority);
        var original = await FindMappingEvent(legal, account, null, revision, false, ct);
        if (original == null || RequireMappingEvent(original).BpKey != code) throw BpUseScopeGate.Unproven();
        await MappingAccess(read, legal, false, ct);
        var initial = observation;
        async Task<RenewalEnvelope> BoundRenewal(Guid id)
        {
            var envelope = await OpenRenewal(id, legal, ct);
            var candidate = envelope.Proof;
            var expected = new BpMappingRenewalCommandV1(candidate.Binding.Command.CommandId, legal, account,
                proof.Partner, revision, current.SemanticHash);
            if (candidate.Binding != RenewalBinding(expected, candidate.Binding.Actor, selected, initial) ||
                envelope.Observation.Code != initial.Code || candidate.SourceAsOf <= initial.SourceAsOf)
                throw BpUseScopeGate.Unproven();
            VerifyQuoteAccount(account, selected.Account, envelope.Observation, mappingAuthority, candidate.TrustHash);
            return envelope;
        }
        BpUseSourceRef[] References(MappingAccount accountProof, BpMappingRenewalV1? certificate)
        {
            BpUseSourceRef[] refs = [source.Request, source.Result,
                new(selected.Account.Authority, account.ToString("D"), accountProof.IdentityVersion, accountProof.BodyHash, AccountIdentityPurpose),
                new(selected.Decision.Authority, signed.DecisionId.ToString("D"), Revision(signed.Position), signed.Digest, DecisionAuthorityPurpose),
                new(DirectoryOwner, original.EventId.ToString("D"), Revision(revision), original.BodyHash, "ACCOUNT_BUSINESS_PARTNER")];
            return certificate == null ? refs : [.. refs, certificate.Reference];
        }
        BpMappingRenewalV1? renewal = null;
        BpUseSourceRef[]? accepted = null;
        if (renewalId is { } id)
        {
            // 在同一法人门内先持伙伴及其依赖，再按指定编号开封。原观察保留为关系的身份依据。
            if (holdPartner != null) await holdPartner();
            else await RequireRenewalPartner(access, proof.Partner, legal, code, ct);
            await RequireRenewalGuards(ct);
            RenewalEnvelope envelope;
            try { envelope = await BoundRenewal(id); }
            catch (OrderPriceCorrectionException e) when (validation.Preview?.RenewalId == id &&
                e.Message == "OWNER_PARTICIPANT_UNPROVEN")
            {
                // 查无此号和其他账户的证明同体，不披露其归属，也不回退到原观察。
                throw FormalQuoteRulesV1.Invalid("QUOTE_MAPPING_RENEWAL_INVALID", 409);
            }
            renewal = envelope.Proof;
            observation = envelope.Observation;
            if (validation.Preview is { } preview && preview.AcceptedRenewalId != id)
            {
                // 历史引用须逐项匹配原接受。旧证只证明当时用过什么，当前期限始终核本次选证。
                var prior = preview.AcceptedRenewalId is Guid old ? await BoundRenewal(old) : null;
                accepted = References(prior?.Observation ?? initial, prior?.Proof);
            }
        }

        var generation = Guid.NewGuid().ToString("D");
        async Task RequireHeld(CancellationToken token)
        {
            await source.RequireHeld(db, tx, access.ActorId, token);
            if (await QuoteMappingGeneration(token) != generation) throw BpUseScopeGate.LockUnproven();
        }

        // 当前头、反向认领和使用守卫已经持有行锁。复核时只读已有坐标，绝不在报价根后补锁。
        async Task Verify(CancellationToken token)
        {
            await RequireHeld(token);
            await VerifyRows(token);
        }

        async Task VerifyRows(CancellationToken token)
        {
            await RequireCurrentMappingRows(selected, observation, token);
            if (renewal != null)
            {
                await RequireRenewalGuards(token);
                if ((await OpenRenewal(renewal.ProofId, legal, token)).Proof != renewal) throw BpUseScopeGate.Unproven();
            }
        }

        void CheckTerms(DateTimeOffset at)
        {
            if (validation.Preview is { } preview && at >= observation.Expires)
                throw FormalQuoteRulesV1.Invalid(preview.RenewalId == null
                    ? "QUOTE_MAPPING_EXPIRED" : "QUOTE_MAPPING_RENEWAL_EXPIRED", 409);
            if (renewal != null)
            {
                RenewalTerms(at, renewal, selected, mappingAuthority);
                return;
            }
            if (at < observation.SourceAsOf || at >= observation.Expires ||
                !VerifyCurrentOwnerSelection(signed, selected.Decision, mappingAuthority, account, selected.Scope, revision,
                    code, observation.IdentityVersion, at)) throw BpUseScopeGate.Unproven();
        }
        var mapping = new QuoteMapping(proof, References(observation, renewal), Verify, generation, RequireHeld,
            CheckTerms, renewalId, AcceptedReferences: accepted);
        if (renewal != null)
        {
            Task CheckRenewal(CancellationToken last) => RequireConsistentObservations(legal, account, observation, last);
            await CheckRenewal(ct);
            mapping = mapping with { CheckRenewal = CheckRenewal };
        }
        if (previous != null || renewal != null)
        {
            await VerifyRows(ct);
            CheckTerms(await validation.DatabaseTime(ct));
        }
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_catalog.set_config('cp6.quote_mapping_generation',{generation},true)", ct);
        if (previous == null)
        {
            access.AtCommit(last => validation.Mapping!.RequireHeld(last));
            validation.SourceTerms += at => validation.Mapping!.CheckTerms(at);
        }
        return validation.Mapping = mapping;
    }

    private async Task RequireCurrentMappingRows(ErpOrderAuthoritativePartnerUseSource.Selection selected,
        MappingAccount observation, CancellationToken token)
    {
        var proof = selected.Proof;
        var legal = proof.Current.LegalEntityKey;
        var account = proof.Current.AccountId;
        var revision = proof.ExpectedRevision;
        var signed = selected.Signed;
        await ErpOrderAuthoritativePartnerUseSource.RequireMappingGuards(db, token);
        if (!await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM main_bp.mapping_slots s
              JOIN main_bp.mapping_reverse_claims c USING(tenant_id,legal_entity_key,account_id,revision)
              JOIN main_bp.mapping_use_guards g USING(tenant_id,legal_entity_key,account_id,revision)
              JOIN main_bp.mapping_account_identities a USING(tenant_id,account_id)
             WHERE s.tenant_id={Tenant} AND s.legal_entity_key={legal} AND s.account_id={account}
               AND s.scope_identity={selected.Scope} AND s.revision={revision} AND s.decision_position={signed.Position}
               AND NOT s.owner_conflict AND c.bp_id={proof.Partner} AND g.active AND g.semantic_hash={proof.Current.SemanticHash}
               AND g.account_business_version={observation.IdentityVersion} AND g.authority_hash={observation.AuthorityHash}
               AND a.identity_hash={observation.IdentityHash}
               AND NOT EXISTS(SELECT FROM main_bp.mapping_owner_decisions d WHERE d.tenant_id=s.tenant_id
                 AND d.legal_entity_key=s.legal_entity_key AND d.account_id=s.account_id AND d.position>s.decision_position)
               AND NOT EXISTS(SELECT FROM main_bp.mapping_revisions r WHERE r.tenant_id=s.tenant_id
                 AND r.legal_entity_key=s.legal_entity_key AND r.account_id=s.account_id AND r.revision>s.revision)) AS "Value"
            """).SingleAsync(token)) throw BpUseScopeGate.Unproven();
    }

    private sealed record QuoteAccountTrust(Guid TenantId, Guid OrganizationId, string LegalEntityKey, string Purpose,
        string Authority, string Epoch, string KeyId, string Path, string Nonce, string RequestHash, string BodyHash,
        string SignatureBase64, string Algorithm);

    // 只使用已封存的响应和签认。请求主体是原观察人，当前报价人另过 mapping.read。
    private void VerifyQuoteAccount(Guid account, BusinessPartnerMappingAuthorityBindingV1 authority,
        MappingAccount row, BusinessPartnerMappingAuthorityV1 verifier, string? trustHash = null)
    {
        byte[]? body = null, trust = null;
        try
        {
            body = Protect("mapping-account", row.Id).Unprotect(row.Original);
            trust = Protect("mapping-account-trust", row.Id).Unprotect(row.Trust);
            if (trustHash != null && RawDigest(trust) != trustHash) throw BpUseScopeGate.Unproven();
            var identity = ParseAccountOriginal(body, account);
            var signed = JsonSerializer.Deserialize<QuoteAccountTrust>(trust, Json);
            if (identity.Availability != "FOUND" || identity.Code != row.Code || identity.Status != row.Status ||
                identity.IdentityVersion != row.IdentityVersion || PgTime(identity.SourceAsOf) != row.SourceAsOf ||
                RawDigest(body) != row.BodyHash || signed == null || signed.TenantId != Tenant ||
                signed.OrganizationId != authority.OrganizationId || signed.LegalEntityKey != authority.LegalEntityKey ||
                signed.Purpose != AccountIdentityPurpose || signed.Authority != authority.Authority || signed.Epoch != authority.Epoch ||
                signed.KeyId != authority.KeyId || signed.Path != "/internal/crm/v1/account-identities/read" ||
                signed.Algorithm != "Ed25519" || !Guid.TryParseExact(signed.Nonce, "D", out _) || signed.BodyHash != row.BodyHash ||
                signed.RequestHash != Hash(new MappingBridgeRequest(authority.LegalEntityKey, account, row.Actor)) ||
                string.IsNullOrWhiteSpace(signed.SignatureBase64)) throw BpUseScopeGate.Unproven();
            var bytes = Bytes(string.Join('\n', "BP-OWNER-ORIGINAL/1", Tenant.ToString("D"), authority.OrganizationId.ToString("D"),
                authority.LegalEntityKey, authority.Purpose, authority.Authority, authority.Epoch, authority.KeyId,
                signed.Path, signed.Nonce, signed.RequestHash, signed.BodyHash));
            if (!verifier.VerifyDecision(authority, bytes, Convert.FromBase64String(signed.SignatureBase64)))
                throw BpUseScopeGate.Unproven();
        }
        catch (Exception error) when (error is CryptographicException or JsonException or FormatException or OrderPriceCorrectionException)
        { throw BpUseScopeGate.Unproven(); }
        finally
        {
            if (body != null) CryptographicOperations.ZeroMemory(body);
            if (trust != null) CryptographicOperations.ZeroMemory(trust);
        }
    }

    // 历史只核当前披露权和指定档案原件，不借当前交易资格决定过去的事实能否恢复。
    internal async Task<(long Revision, string Digest)> QuoteProfile(OperationsAccessV1 access, Guid id, string legal,
        string? site, BpUseReference? prior, CancellationToken ct)
    {
        if (!access.OwnsContext(db)) throw Missing();
        var read = await access.ActionAsync(Resource, View, ct);
        var (row, known) = await VisibleAsync(read, id, false, ct);
        var head = Adopted(known);
        if (head.Legal != legal || site != null && Base(row) != site ||
            !read.CanReadPartnerField("Relations") || !read.CanReadPartnerField("FinanceLinks") ||
            !await (await access.SourceAsync(Resource, ct)).BusinessPartners(includeDeleted: true).AnyAsync(x => x.Id == id, ct))
            throw Missing();
        if (prior != null && (prior.BpId != id || prior.LegalEntityKey != legal || prior.BpCd != Code(row) ||
            !await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM main_bp.profile_revisions WHERE tenant_id={Tenant} AND bp_id={id}
                    AND legal_entity_key={legal} AND revision::text={prior.Revision} AND content_hash={prior.ContentHash}) AS "Value"
                """).SingleAsync(ct))) throw Missing();
        return (head.Revision, head.Hash);
    }

    internal async Task ReadQuoteFinance(OperationsAccessV1 access, NpgsqlTransaction tx, QuotePartnerResultV1 result,
        IQuoteFinanceContextV1? contexts, FormalQuoteOwnerV1.PartnerValidation validation, CancellationToken ct)
    {
        var guards = result.Receipt.DependencyRefs.Where(r => r.Purpose == "BP_FINANCE_GUARD").ToArray();
        if (guards.Length == 0) return;
        if (contexts == null || !access.OwnsContext(db)) throw Missing();
        var legal = result.Origin.Legal;
        var fields = await access.ActionAsync(Resource, BusinessPartnerFinanceReferenceReader.ReadAction, ct);
        var context = await contexts.CurrentAsync(db, tx, access.ActorId, legal, ct);
        await db.Database.ExecuteSqlRawAsync("""
            LOCK TABLE cp6_fin_mfg_v1.ledgers,cp6_fin_mfg_v1.members,cp6_fin_mfg_v1.contexts IN SHARE MODE NOWAIT
            """, ct);
        var scope = new ManufacturingFinanceScopeV1(db, result.Environment.ToString("D"));
        var ledger = await scope.RequireContextAsync(context, access.ActorId, ct);
        if (ledger.LegalEntityKey != legal) throw Missing();
        validation.IncludeFinance(context);
        foreach (var guard in guards)
        {
            var id = Guid.ParseExact(guard.Id, "D");
            var revision = id == result.Receipt.Bp.BpId ? result.Receipt.Bp.Revision :
                result.Receipt.DependencyRefs.Single(r => r.Id == guard.Id && r.Purpose == "BP_ROLE_DEPENDENCY").Version;
            var head = await db.Database.SqlQuery<Head>($"""
                SELECT bp_id AS "Id",legal_entity_key AS "Legal",revision AS "Revision",'' AS "Registration",
                    row_version AS "RowVersion",content_hash AS "Hash",protected_body AS "Body"
                FROM main_bp.profile_revisions WHERE tenant_id={Tenant} AND bp_id={id} AND legal_entity_key={legal}
                  AND revision::text={revision}
                """).SingleOrDefaultAsync(ct) ?? throw Missing();
            var links = PriorFinance(head).Where(item => item.Reference != null)
                .Select(item => new BusinessPartnerFinanceUseV1("finance." + item.Kind, item.Reference!)).ToArray();
            if (links.Length == 0 || links.Any(item => !fields.CanReadBusinessPartnerFinance(item.Field)) ||
                FormalQuoteRulesV1.Digest(new { ledger.Id, head.Revision, Links = links }) != guard.Digest) throw Missing();
        }
        access.AtCommit(async last =>
        {
            if ((await scope.RequireContextAsync(context, access.ActorId, last)).Id != ledger.Id) throw Missing();
        });
    }

    internal async Task<BpUseSourceRef[]> QuoteDependencies(OperationsAccessV1 access, NpgsqlTransaction tx,
        UsePartner partner, Guid customer, Guid environment, IQuoteFinanceContextV1? contexts,
        FormalQuoteOwnerV1.PartnerValidation validation, CancellationToken ct)
    {
        var read = await access.SourceAsync(Resource, ct);
        var references = partner.Dependencies.ToList();
        var identities = new Dictionary<Guid, string>();
        foreach (var id in partner.Dependencies.Select(r => Guid.ParseExact(r.Id, "D")).Append(customer).Order())
        {
            var current = await QuoteProfile(access, id, partner.Legal, null, null, ct);
            if (id != customer && !partner.Dependencies.Any(item => item.Id == id.ToString("D") &&
                item.Version == Revision(current.Revision) && item.Digest == current.Digest)) throw BpUseScopeGate.Unproven();
            var identity = await BusinessPartnerIdentityOwnerV1.ReadOwnedAsync(db, read, id, null, ct);
            if (!identity.SourcePresent || !identity.IsCurrent || identity.Reference.Id != id) throw BpUseScopeGate.Unproven();
            var original = identity.Reference;
            identities.Add(id, original.Version);
            references.Add(new(original.Owner, id.ToString("D"), original.Version, original.Digest, "BP_IDENTITY"));
        }
        if (partner.FinanceGroups.Length == 0) return references.ToArray();
        if (contexts == null) throw BpUseScopeGate.Unproven();
        var context = await contexts.CurrentAsync(db, tx, access.ActorId, partner.Legal, ct);
        var scope = new ManufacturingFinanceScopeV1(db, environment.ToString("D"));
        var ledger = await scope.RequireContextAsync(context, access.ActorId, ct);
        if (ledger.LegalEntityKey != partner.Legal) throw BpUseScopeGate.Unproven();
        validation.IncludeFinance(context);
        foreach (var group in partner.FinanceGroups)
        {
            var proof = await financeReader.EnlistAsync(access, tx, group.BpId, context, identities[group.BpId], group.Links, ct);
            if (proof is not { Decision: "VALID", HeldUntilTransactionEnd: true, Observations: { } observations } ||
                observations.Count != group.Links.Length || string.IsNullOrWhiteSpace(proof.GuardRevision))
                throw BpUseScopeGate.Unproven();
            foreach (var link in group.Links)
            {
                var r = link.Reference;
                if (!observations.Any(o => o is { Availability: "FOUND", Enabled: true, Scope: { Mode: "REAL" } s } &&
                    o.Reference == r && s.EnvironmentId == environment.ToString("D") && s.TenantId == Tenant &&
                    s.LegalEntityKey == partner.Legal && s.LedgerKey == ledger.LedgerKey)) throw BpUseScopeGate.Unproven();
                references.Add(new(r.Owner, r.Id, r.Version, r.Digest, r.Purpose));
            }
            references.Add(new("Main.BP", group.BpId.ToString("D"), proof.GuardRevision,
                FormalQuoteRulesV1.Digest(new { ledger.Id, group.Revision, group.Links }), "BP_FINANCE_GUARD"));
        }
        access.AtCommit(async last =>
        {
            if ((await scope.RequireContextAsync(context, access.ActorId, last)).Id != ledger.Id ||
                await contexts.CurrentAsync(db, tx, access.ActorId, partner.Legal, last) != context) throw BpUseScopeGate.Unproven();
        });
        return references.ToArray();
    }

    internal sealed record UsePartner(string Legal, string Code, long Revision, string Hash, string Currency,
        Dictionary<string, bool> Roles, BpUseSourceRef[] Dependencies, BpUseFinanceGroup[] FinanceGroups);
    internal sealed record UseCoordinates
    {
        public Guid Id { get; init; }
        public string Legal { get; init; } = "";
        public long Revision { get; init; }
    }

    internal static Task<UseCoordinates?> FindUseCoordinatesAsync(CP6Context db, string code, CancellationToken ct)
        => db.Database.SqlQuery<UseCoordinates>($"""
            SELECT h.bp_id AS "Id",h.legal_entity_key AS "Legal",h.revision AS "Revision" FROM main_bp.heads h
              JOIN public."T_WebBusinessPartner" p ON p."TenantId"=h.tenant_id AND p."Id"=h.bp_id
            WHERE h.tenant_id={db.CurrentTenantId} AND p."BpCd"=CAST({code} AS bpchar)
            """).SingleOrDefaultAsync(ct);

    internal static async Task<UsePartner> ReadUsePartnerAsync(CP6Context context, IDataProtectionProvider protection,
        Guid bp, string legal, string role, long expectedRevision, CancellationToken ct)
    {
        var options = await ReadOptions(context, legal, ct);
        var candidates = new Queue<(Guid Partner, string Role)>();
        var visited = new HashSet<(Guid, string)>();
        var snapshots = new Dictionary<Guid, (BusinessPartner Row, Head Version, Dictionary<string, Guid?> Slots)>();
        candidates.Enqueue((bp, role));
        while (candidates.TryDequeue(out var work))
        {
            if (!visited.Add(work)) continue;
            if (visited.Count > 4096) throw BpUseScopeGate.LockUnproven();
            if (!snapshots.TryGetValue(work.Partner, out var current))
            {
                var row = await context.BusinessPartners.AsNoTracking().SingleOrDefaultAsync(p => p.Id == work.Partner, ct);
                var head = await ReadHead(context, work.Partner, ct);
                if (row is null || head is null || row.TenantId != context.CurrentTenantId || head.Legal != legal ||
                    row.RowVersion is null || !row.RowVersion.SequenceEqual(head.RowVersion))
                    throw BpUseScopeGate.Unproven();
                if (row.IsDeleted || row.Status == 9) throw Rejected("BP_RETIRED", 409);
                if (row.IsFrozen) throw Rejected("BP_FROZEN", 409);
                if (head.Registration != Registered || row.Status != 1) throw Rejected("BP_NOT_REGISTERED", 409);
                if (!HasRole(row, work.Role)) throw Rejected("BP_ROLE_MISSING", 409);
                if (work.Partner == bp && head.Revision != expectedRevision)
                    throw Rejected("BP_VERSION_STALE", 412);
                if (row.CurrencyCd is not { } currency || !CurrencyCode.IsMatch(currency.TrimEnd()) ||
                    !await CurrentUseBaseAsync(context, legal, Base(row), ct))
                    throw BpUseScopeGate.Unproven();
                var slots = (await ReadSlotRows(context, row.Id, ct)).ToDictionary(x => x.Slot, x => x.TargetId, StringComparer.Ordinal);
                if (Consistency(row).Length != 0 || CodeIssues(row, options).Length != 0 || MissingRequirements(row, slots).Length != 0)
                    throw BpUseScopeGate.Unproven();
                current = (row, head, slots);
                snapshots.Add(row.Id, current);
            }

            if (!HasRole(current.Row, work.Role)) throw Rejected("BP_ROLE_MISSING", 409);
            foreach (var slot in Slots.Where(slot => slot.Source == work.Role))
            {
                if (current.Slots.GetValueOrDefault(slot.Key) is not { } target) continue;
                foreach (var required in slot.Targets) candidates.Enqueue((target, required));
            }
        }

        var start = snapshots[bp];
        var sources = snapshots.Values.Where(value => value.Row.Id != bp)
            .OrderBy(value => value.Row.Id)
            .Select(value => new BpUseSourceRef(ProfileOwner, value.Row.Id.ToString("D"), Revision(value.Version.Revision),
                value.Version.Hash, "BP_ROLE_DEPENDENCY")).ToArray();
        var finance = snapshots.Values.OrderBy(value => value.Row.Id).Select(value =>
        {
            var id = value.Row.Id;
            var protector = protection.CreateProtector(ProfileOwner, context.CurrentTenantId.ToString("D"), "revision", id.ToString("D"));
            var links = ReadFinance(value.Version, protector).Where(link => link.Reference is not null)
                .Select(link => new BusinessPartnerFinanceUseV1("finance." + link.Kind, link.Reference!)).ToArray();
            return new BpUseFinanceGroup(id, value.Version.Revision, links);
        }).Where(value => value.Links.Length != 0).ToArray();
        return new(legal, Code(start.Row), start.Version.Revision, start.Version.Hash, start.Row.CurrencyCd!.TrimEnd(),
            RoleSet(start.Row), sources, finance);
    }

    internal static Task<bool> CurrentUseBaseAsync(CP6Context context, string legal, string bpBase, CancellationToken ct)
        => context.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT FROM main_bp.bases b
                JOIN public."M_Base" m ON m."TenantId"=b.tenant_id AND rtrim(m."BaseCd"::text) COLLATE "C"=b.base_cd
                WHERE b.tenant_id={context.CurrentTenantId} AND b.legal_entity_key={legal}
                  AND b.base_cd={bpBase} AND b.enabled AND NOT m."IsDeleted" FOR SHARE OF m) AS "Value"
            """).SingleAsync(ct);
}
