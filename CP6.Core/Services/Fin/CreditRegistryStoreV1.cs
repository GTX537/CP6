using System.Globalization;
using System.Text;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Fin.CreditIdentityWireV1;

namespace CP6.Core.Services.Fin;

internal sealed class CreditRegistryStoreV1(CP6Context db)
{
    private Guid Tenant => db.CurrentTenantId;
    private const string FinanceMenu = "fin-cost";
    private const string Query = "query";

    internal sealed record Root(Guid BindingId, byte[] Source, byte[] Target);
    internal sealed record BindingRow(byte[] Original, bool Committed);
    internal sealed record UseRow(byte[]? Request, byte[]? Original);
    internal sealed record ConsumerRule(string ConsumerContract, string Owner, string Type, string Purpose);

    internal void RequireTransaction()
    {
        if (!db.Database.IsNpgsql() || db.Database.CurrentTransaction is null || Tenant == Guid.Empty
            || System.Transactions.Transaction.Current is not null)
            throw Error("CREDIT_NATIVE_UOW_REQUIRED", 503);
    }

    internal async Task<GlLedgerV1> ReadableLedger(Guid ledger, Guid actor, CancellationToken ct)
    {
        await RequireReader(actor, ct);
        return await LockReadableLedger(ledger, actor, ct);
    }

    internal async Task<bool> RequireReader(Guid actor, CancellationToken ct, bool allowModeRedaction = false)
    {
        RequireTransaction();
        if (actor == Guid.Empty) throw GlSourceWireV1.Hidden();
        UserPermissionContext current;
        try { current = await PostgreSqlPermissionReader.ReadAsync(db, actor, ct); }
        catch (CurrentPermissionUnavailableException) { throw GlSourceWireV1.Hidden(); }
        var partnerFields = current.FieldPerms.GetValueOrDefault("erp-business-partner");
        var completeFields = current.FieldPerms.GetValueOrDefault(FinanceMenu)?.Values.Any(access => access >= 3) != true
            && partnerFields?.GetValueOrDefault(BusinessPartnerFinanceReferenceReader.CreditMaster, 1) is not >= 3;
        if (!current.MenuKeys.Contains(FinanceMenu) || !current.ActionKeys.Contains(FinanceMenu + ":" + Query)
            || current.DataScopes.GetValueOrDefault(FinanceMenu, 5) != 5 || (!completeFields && !allowModeRedaction))
            throw GlSourceWireV1.Hidden();

        var now = DateTime.Now;
        if (!await db.Sys_Tenants.AsNoTracking().AnyAsync(row => row.Id == Tenant && row.Enable
                && (row.ExpireDate == null || row.ExpireDate > now), ct)
            || !await db.Sys_Users.AsNoTracking().AnyAsync(row => row.Id == actor && row.Enable
                && (row.LockedUntil == null || row.LockedUntil <= now), ct)
            || !await (from menu in db.Sys_Menus.AsNoTracking()
                       join action in db.Sys_MenuActions.AsNoTracking() on menu.MenuId equals action.MenuId
                       where menu.Enable && menu.MenuKey == FinanceMenu && action.ActionCode == Query
                       select action).AnyAsync(ct))
            throw GlSourceWireV1.Hidden();
        return completeFields;
    }

    internal async Task<GlLedgerV1> LockReadableLedger(Guid ledger, Guid actor, CancellationToken ct) =>
        await db.Database.SqlQuery<GlLedgerV1>($"""
            SELECT id AS "Id",environment_id AS "EnvironmentId",legal_entity_key AS "LegalEntityKey",
                ledger_key AS "LedgerKey",mode AS "Mode",currency AS "Currency",business_date AS "BusinessDate"
            FROM cp6_fin_credit_v1.read_ledger({Tenant},{ledger},{actor})
            """).SingleOrDefaultAsync(ct) ?? throw GlSourceWireV1.Hidden();

    internal Task<Guid?> FindReadableRoot(Guid actor, byte[]? source, byte[]? target, CancellationToken ct) =>
        db.Database.SqlQuery<Guid?>($"""
            SELECT r.ledger_id AS "Value" FROM cp6_fin_credit_v1.scope_roots r
            JOIN cp6_fin_mfg_v1.members m ON (m.tenant_id,m.ledger_id)=(r.tenant_id,r.ledger_id)
            JOIN cp6_fin_mfg_v1.ledgers l ON (l.tenant_id,l.id)=(r.tenant_id,r.ledger_id)
            WHERE r.tenant_id={Tenant} AND m.subject_id={actor} AND m.enabled AND l.enabled
                AND ((r.source_digest=sha256({source}::bytea) AND r.source={source}) OR r.target={target})
            """).SingleOrDefaultAsync(ct);

    internal Task Hold(Guid ledger, bool exclusive, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"SELECT cp6_fin_credit_v1.hold({Tenant},{ledger},{exclusive})", ct);

    internal async Task RequireRegistrar(Guid ledger, Guid actor, string capability, CancellationToken ct)
    {
        if (!await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_fin_credit_v1.registrars
                WHERE (tenant_id,ledger_id,actor_id,capability)=({Tenant},{ledger},{actor},{capability})) AS "Value"
            """).SingleAsync(ct)) throw Error("CREDIT_REGISTRATION_FORBIDDEN", 403);
    }

    internal Task<bool> HasEvidence(Guid ledger, string kind, object proof, object claim, CancellationToken ct,
        bool committedOnly = false)
    {
        var body = Bytes(claim);
        var proofBytes = Bytes(proof);
        return db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_fin_credit_v1.authority_evidence
                WHERE (tenant_id,ledger_id,kind,digest)=({Tenant},{ledger},{kind},sha256({body}))
                    AND enabled AND claim={body} AND proof={proofBytes}
                    AND (NOT {committedOnly} OR recorded_xact IS DISTINCT FROM pg_current_xact_id_if_assigned())) AS "Value"
            """).SingleAsync(ct);
    }

    internal Task<bool> CanUse(Guid ledger, Guid actor, CreditRefBindingBodyV1 body, CancellationToken ct)
        => ConsumerRegistered(ledger, body, ct, actor);

    internal Task<bool> ConsumerRegistered(Guid ledger, CreditRefBindingBodyV1 body, CancellationToken ct, Guid? actor = null)
    {
        var rule = ConsumerRuleBytes(body);
        return db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_fin_credit_v1.consumer_rules
                WHERE (tenant_id,ledger_id,digest)=({Tenant},{ledger},sha256({rule}))
                    AND ({actor}::uuid IS NULL OR actor_id={actor})
                    AND rule={rule} AND enabled) AS "Value"
            """).SingleAsync(ct);
    }

    internal Task<Root?> ReadRoot(Guid ledger, CancellationToken ct, bool committedOnly = false) => db.Database.SqlQuery<Root>($"""
        SELECT binding_id AS "BindingId",source AS "Source",target AS "Target" FROM cp6_fin_credit_v1.scope_roots
        WHERE tenant_id={Tenant} AND ledger_id={ledger}
            AND (NOT {committedOnly} OR created_xact IS DISTINCT FROM pg_current_xact_id_if_assigned())
        """).SingleOrDefaultAsync(ct);

    internal Task<int> CreateRoot(Guid ledger, CreditScopeBindingBodyV1 body, CancellationToken ct)
    {
        var source = Bytes(body.Source);
        var target = Bytes(body.Target);
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_credit_v1.scope_roots(tenant_id,ledger_id,binding_id,source_digest,source,target)
            VALUES ({Tenant},{ledger},{body.BindingId},sha256({source}),{source},{target})
            ON CONFLICT DO NOTHING
            """, ct);
    }

    internal Task<BindingRow?> ReadBinding(Guid ledger, long? revision, CancellationToken ct) => db.Database.SqlQuery<BindingRow>($"""
        SELECT original AS "Original",recorded_xact IS DISTINCT FROM pg_current_xact_id_if_assigned() AS "Committed"
        FROM cp6_fin_credit_v1.scope_bindings
        WHERE tenant_id={Tenant} AND ledger_id={ledger} AND ({revision}::bigint IS NULL OR revision={revision})
        ORDER BY revision DESC LIMIT 1
        """).SingleOrDefaultAsync(ct);

    internal Task InsertBinding(Guid ledger, Guid actor, CreditScopeBindingV1 binding, DateTimeOffset validFrom, CancellationToken ct)
    {
        var body = binding.Body;
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_credit_v1.scope_bindings
                (tenant_id,ledger_id,binding_id,revision,state,valid_from,predecessor_digest,digest,original,registered_by)
            VALUES ({Tenant},{ledger},{body.BindingId},{long.Parse(body.Revision, CultureInfo.InvariantCulture)},{body.State},
                {validFrom},{body.Predecessor?.Digest},{binding.Digest},{Bytes(binding)},{actor})
            """, ct);
    }

    internal Task<byte[]?> ReadReference(Guid ledger, Guid id, long revision, CancellationToken ct) => db.Database.SqlQuery<byte[]>($"""
        SELECT original AS "Value" FROM cp6_fin_credit_v1.reference_bindings
        WHERE (tenant_id,ledger_id,binding_id,revision)=({Tenant},{ledger},{id},{revision})
        """).SingleOrDefaultAsync(ct);

    internal Task<byte[]?> ReadReference(Guid ledger, CreditGlRefV1 target, CancellationToken ct) => db.Database.SqlQuery<byte[]>($"""
        SELECT original AS "Value" FROM cp6_fin_credit_v1.reference_bindings
        WHERE (tenant_id,ledger_id,adapter_id,adapter_version,adapter_purpose)=({Tenant},{ledger},{target.Id},{target.Version},{target.Purpose})
            AND digest={target.Digest}
        """).SingleOrDefaultAsync(ct);

    internal Task<int> InsertReference(Guid ledger, Guid actor, CreditRefBindingV1 binding, long scopeRevision, byte[] raw, CancellationToken ct)
    {
        var body = binding.Body;
        var source = Bytes(body.Original);
        var rule = ConsumerRuleBytes(body);
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_credit_v1.reference_bindings
                (tenant_id,ledger_id,scope_revision,scope_digest,binding_id,revision,digest,source_ref,source_hash,
                 original_wire,wire_hash,consumer,consumer_rule,adapter_id,adapter_version,adapter_purpose,original,registered_by)
            VALUES ({Tenant},{ledger},{scopeRevision},{body.ScopeBinding.Digest},{body.BindingId},
                {long.Parse(body.Revision, CultureInfo.InvariantCulture)},{binding.Digest},{source},sha256({source}),
                {raw},sha256({raw}),{body.ConsumerContract},{rule},{body.AdapterId},{body.AdapterVersion},{body.AdapterPurpose},{Bytes(binding)},{actor})
            ON CONFLICT DO NOTHING
            """, ct);
    }

    private static byte[] ConsumerRuleBytes(CreditRefBindingBodyV1 body) =>
        Bytes(new ConsumerRule(body.ConsumerContract, body.Original.Owner, body.Original.Type, body.Original.Purpose));

    // 一次查询完成原键定位、主体与消费资格判定，隐藏结果不读取原请求或回执。
    internal Task<UseRow?> ReadUse(Guid ledger, Guid actor, string operationKey, CancellationToken ct) => db.Database.SqlQuery<UseRow>($"""
        SELECT visible.request AS "Request",visible.original AS "Original"
        FROM cp6_fin_credit_v1.binding_uses u
        LEFT JOIN LATERAL (
            SELECT u.request,u.original
            FROM cp6_fin_credit_v1.reference_bindings r
            JOIN cp6_fin_credit_v1.consumer_rules c
                ON (c.tenant_id,c.ledger_id,c.digest)=(r.tenant_id,r.ledger_id,sha256(r.consumer_rule))
            WHERE (r.tenant_id,r.ledger_id,r.binding_id,r.revision)=(u.tenant_id,u.ledger_id,u.ref_id,u.ref_revision)
                AND c.actor_id=u.actor_id AND c.enabled AND c.rule=r.consumer_rule AND u.actor_id={actor}
        ) visible ON true
        WHERE (u.tenant_id,u.ledger_id,u.operation_key)=({Tenant},{ledger},{Encoding.UTF8.GetBytes(operationKey)})
        """).SingleOrDefaultAsync(ct);

    internal Task<int> InsertUse(Guid ledger, Guid actor, CreditBindingUseV1 receipt, CreditRefBindingBodyV1 binding,
        byte[] request, CancellationToken ct) => db.Database.ExecuteSqlInterpolatedAsync($"""
        INSERT INTO cp6_fin_credit_v1.binding_uses
            (tenant_id,ledger_id,operation_key,scope_revision,ref_id,ref_revision,ref_digest,actor_id,request,original)
        VALUES ({Tenant},{ledger},{Encoding.UTF8.GetBytes(receipt.OperationKey)},
            {long.Parse(binding.ScopeBinding.Version, CultureInfo.InvariantCulture)},{binding.BindingId},
            {long.Parse(binding.Revision, CultureInfo.InvariantCulture)},{receipt.RefBinding.Digest},{actor},{request},{Bytes(receipt)})
        ON CONFLICT DO NOTHING
        """, ct);

    internal Task<byte[]?> ReadPolicy(Guid ledger, string id, string version, CancellationToken ct) => db.Database.SqlQuery<byte[]>($"""
        SELECT original AS "Value" FROM cp6_fin_credit_v1.policies
        WHERE (tenant_id,ledger_id,policy_id,version)=({Tenant},{ledger},{Encoding.UTF8.GetBytes(id)},{version})
        """).SingleOrDefaultAsync(ct);

    internal Task<byte[][]> EffectivePolicies(Guid ledger, string action, DateTimeOffset asOf, CancellationToken ct) =>
        db.Database.SqlQuery<byte[]>($"""
            SELECT original AS "Value" FROM cp6_fin_credit_v1.policies
            WHERE (tenant_id,ledger_id)=({Tenant},{ledger}) AND state='ACTIVE' AND effective @> {asOf}
                AND {action}=ANY(actions) AND recorded_xact IS DISTINCT FROM pg_current_xact_id_if_assigned()
            LIMIT 2
            """).ToArrayAsync(ct);

    internal Task InsertPolicy(Guid ledger, Guid actor, CreditPolicyVersionV1 policy, DateTimeOffset from, DateTimeOffset? to, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_credit_v1.policies(tenant_id,ledger_id,policy_id,version,state,effective,actions,digest,original,registered_by)
            VALUES ({Tenant},{ledger},{Encoding.UTF8.GetBytes(policy.PolicyId)},{policy.Version},{policy.Status},
                tstzrange({from},{to},'[)'),{policy.ProtectedActions.Select(action => action.Action).ToArray()},
                {policy.Digest},{Bytes(policy)},{actor})
            """, ct);
}
