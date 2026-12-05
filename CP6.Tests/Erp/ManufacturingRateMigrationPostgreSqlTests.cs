using CP6.Core.Services.Fin;
using CP6.Entity.DomainModels.Fin;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task WP1139_forward_migration_keeps_originals_and_inherits_only_direct_schema_and_relation_grants()
    {
        const string baseline = "20261204211500_EstimateSheetPriceDraftCoverageV2";
        const string candidate = "20261205122000_ManufacturingRateControlV1";
        var database = await server.CreateIsolatedDatabaseAsync(baseline);
        await using var h = await SeedForDatabase(database);
        var suffix = h.Tenant.ToString("N")[..12];
        var group = "wp1139_group_" + suffix;
        var member = "wp1139_member_" + suffix;
        var onlyTable = "wp1139_table_" + suffix;
        var ledger = Guid.NewGuid();
        var center = new CostCenter { Code = "SIM-MIG-39", Name = "隔离模拟中心", Type = CostCenterType.Process };
        h.Db.CostCenters.Add(center);
        await h.Db.SaveChangesAsync();
        var version = Guid.NewGuid();
        var workCenter = Guid.NewGuid();
        var operation = Guid.NewGuid();
        var policy = Guid.NewGuid();
        var basis = Guid.NewGuid();
        var rate = Guid.NewGuid();
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_mfg_v1.ledgers (tenant_id,id,environment_id,mode,legal_entity_key,ledger_key,currency,business_date)
            VALUES ({h.Tenant},{ledger},'wp1139-simulated','REAL','SIM-LE','SIM-BOOK','CNY','2026-06-30');
            INSERT INTO cp6_fin_mfg_v1.center_versions (tenant_id,ledger_id,root_id,version_id,version,code,name,valid_from,approval_id)
            VALUES ({h.Tenant},{ledger},{center.Id},{version},1,'SIM-MIG-39','隔离模拟中心','2026-01-01',{Guid.NewGuid()});
            INSERT INTO cp6_fin_mfg_v1.policies (tenant_id,ledger_id,version_id,approval_id,currency,currency_scale,rounding,
                rate_date_basis,valuation,variance,valid_from)
            VALUES ({h.Tenant},{ledger},{policy},{Guid.NewGuid()},'CNY',2,'HALF_UP','APPROVED_ACCOUNTING_DATE',
                'STANDARD_OUTPUT_WITH_VARIANCE','VAR_TO_EXPENSE','2026-01-01');
            INSERT INTO cp6_fin_mfg_v1.rate_bases (tenant_id,ledger_id,id,policy_version_id,approval_id,work_center_id,operation_id,valid_from)
            VALUES ({h.Tenant},{ledger},{basis},{policy},{Guid.NewGuid()},{workCenter},{operation},'2026-01-01');
            INSERT INTO cp6_fin_mfg_v1.rate_heads (tenant_id,ledger_id,work_center_id,operation_id)
            VALUES ({h.Tenant},{ledger},{workCenter},{operation});
            INSERT INTO cp6_fin_mfg_v1.rate_versions (tenant_id,ledger_id,id,work_center_id,operation_id,center_id,
                center_version_id,policy_version_id,basis_id,labor_rate,overhead_rate,valid_from,maker)
            VALUES ({h.Tenant},{ledger},{rate},{workCenter},{operation},{center.Id},{version},{policy},{basis},9.12345678,5,'2026-01-01',{h.User});
            """);
        await h.Db.Database.ExecuteSqlRawAsync($"""
            CREATE ROLE {group}; CREATE ROLE {member} LOGIN; CREATE ROLE {onlyTable};
            GRANT {group} TO {member};
            GRANT USAGE ON SCHEMA cp6_fin_mfg_v1 TO {group};
            GRANT SELECT,INSERT ON cp6_fin_mfg_v1.rate_heads TO {group};
            GRANT SELECT,INSERT ON cp6_fin_mfg_v1.rate_heads TO {onlyTable};
            ALTER DEFAULT PRIVILEGES IN SCHEMA cp6_fin_mfg_v1 GRANT SELECT ON TABLES TO PUBLIC,{member};
            ALTER DEFAULT PRIVILEGES IN SCHEMA cp6_fin_mfg_v1 GRANT EXECUTE ON FUNCTIONS TO {member};
            """);
        var before = await OriginalDigests();
        await h.Db.GetService<IMigrator>().MigrateAsync(candidate);
        Assert.Equal(before, await OriginalDigests());
        var functionGrants = await h.Db.Database.SqlQueryRaw<bool>("""
            SELECT (a.grantee=p.proowner AND a.privilege_type='EXECUTE') AS "Value"
            FROM pg_catalog.pg_proc p
            CROSS JOIN LATERAL pg_catalog.aclexplode(COALESCE(p.proacl,pg_catalog.acldefault('f',p.proowner))) a
            WHERE p.oid='cp6_fin_mfg_v1.require_managed_rate_head()'::regprocedure
            """).ToArrayAsync();
        Assert.True(Assert.Single(functionGrants));
        Assert.False(await h.Db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT 1 FROM pg_catalog.pg_class c,LATERAL pg_catalog.aclexplode(c.relacl) a
                WHERE c.oid IN ('cp6_fin_mfg_v1.rate_controls'::regclass,'cp6_fin_mfg_v1.rate_center_bindings'::regclass,
                    'cp6_fin_mfg_v1.rate_notices'::regclass)
                AND (a.grantee=0 OR a.grantee IN (SELECT oid FROM pg_roles WHERE rolname IN ({member},{onlyTable})))) AS "Value"
            """).SingleAsync());
        Assert.True(await Allowed(member, "SELECT"));
        Assert.True(await Allowed(member, "INSERT"));
        Assert.False(await Allowed(member, "UPDATE"));
        Assert.False(await Allowed(onlyTable, "SELECT"));
        await using (var transaction = await h.Db.Database.BeginTransactionAsync())
        {
            await h.Db.Database.ExecuteSqlRawAsync($"SET LOCAL ROLE {member}");
            Assert.Equal(1, await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_fin_mfg_v1.rate_controls
                    (tenant_id,ledger_id,work_center_id,operation_id,revision,rate_id,actor_id,state,reason)
                VALUES ({h.Tenant},{ledger},{workCenter},{operation},1,{rate},{h.User},'SUSPENDED','隔离合成授权探针')
                """));
            Assert.Equal(1, await h.Db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM cp6_fin_mfg_v1.rate_controls").SingleAsync());
            await transaction.RollbackAsync();
        }
        await h.Db.Database.ExecuteSqlRawAsync($"REVOKE {group} FROM {member}");
        Assert.False(await Allowed(member, "SELECT"));
        Assert.False(await Allowed(member, "INSERT"));
        await using (var transaction = await h.Db.Database.BeginTransactionAsync())
        {
            await h.Db.Database.ExecuteSqlRawAsync($"SET LOCAL ROLE {member}");
            var denied = await Assert.ThrowsAsync<PostgresException>(() => h.Db.Database.SqlQueryRaw<int>(
                "SELECT count(*)::int AS \"Value\" FROM cp6_fin_mfg_v1.rate_controls").SingleAsync());
            Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, denied.SqlState);
            await transaction.RollbackAsync();
        }

        Task<bool> Allowed(string role, string privilege) => h.Db.Database.SqlQuery<bool>($"""
            SELECT has_table_privilege({role},'cp6_fin_mfg_v1.rate_controls',{privilege}) AS "Value"
            """).SingleAsync();

        Task<string> OriginalDigests() => h.Db.Database.SqlQuery<string>($"""
            SELECT jsonb_build_object(
                'ledger',encode(sha256(convert_to(to_jsonb(l)::text,'UTF8')),'hex'),
                'head',encode(sha256(convert_to((to_jsonb(h)-'managed_rate_id')::text,'UTF8')),'hex'),
                'rate',encode(sha256(convert_to((to_jsonb(r)-ARRAY['previous_rate_id','work_center_source','operation_source_version'])::text,'UTF8')),'hex'),
                'policy',encode(sha256(convert_to(to_jsonb(p)::text,'UTF8')),'hex'),
                'basis',encode(sha256(convert_to(to_jsonb(b)::text,'UTF8')),'hex'),
                'center',encode(sha256(convert_to(to_jsonb(c)::text,'UTF8')),'hex'))::text AS "Value"
            FROM cp6_fin_mfg_v1.ledgers l
            JOIN cp6_fin_mfg_v1.rate_heads h ON (h.tenant_id,h.ledger_id)=(l.tenant_id,l.id)
            JOIN cp6_fin_mfg_v1.rate_versions r ON (r.tenant_id,r.ledger_id)=(l.tenant_id,l.id)
            JOIN cp6_fin_mfg_v1.policies p ON (p.tenant_id,p.ledger_id,p.version_id)=(r.tenant_id,r.ledger_id,r.policy_version_id)
            JOIN cp6_fin_mfg_v1.rate_bases b ON (b.tenant_id,b.ledger_id,b.id)=(r.tenant_id,r.ledger_id,r.basis_id)
            JOIN cp6_fin_mfg_v1.center_versions c ON (c.tenant_id,c.ledger_id,c.root_id,c.version_id)=(r.tenant_id,r.ledger_id,r.center_id,r.center_version_id)
            WHERE (l.tenant_id,l.id)=({h.Tenant},{ledger}) AND r.id={rate}
            """).SingleAsync();
    }
}
