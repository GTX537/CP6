using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261224090000_FundsEvidenceV1")]
public sealed class FundsEvidenceV1 : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        DO $grant$
        DECLARE reader record;
        BEGIN
            -- 只跟随同一直接读者的两份授权，成员继续通过组继承，撤组后不留副本。
            FOR reader IN
                SELECT DISTINCT r.rolname
                FROM pg_catalog.pg_class d
                JOIN pg_catalog.pg_namespace n ON n.oid=d.relnamespace
                JOIN pg_catalog.pg_class c ON c.oid='cp6_fin_gl_v1.legacy_gl_candidates'::regclass
                CROSS JOIN LATERAL pg_catalog.aclexplode(d.relacl) t
                JOIN LATERAL pg_catalog.aclexplode(n.nspacl) s ON s.grantee=t.grantee
                JOIN pg_catalog.pg_roles r ON r.oid=t.grantee
                WHERE d.oid='cp6_fin_gl_v1.legacy_gl_decisions'::regclass
                  AND t.privilege_type='SELECT' AND s.privilege_type='USAGE'
                  AND NOT r.rolsuper AND r.rolname NOT LIKE 'pg\_%'
                  AND r.oid NOT IN (d.relowner,c.relowner,n.nspowner)
                  AND r.rolname <> current_user
            LOOP
                EXECUTE pg_catalog.format(
                    'GRANT SELECT (tenant_id,ledger_id,source_id,root_id,decision_id,row_digest)
                     ON cp6_fin_gl_v1.legacy_gl_candidates TO %I', reader.rolname);
            END LOOP;
        END $grant$;
        """);

    protected override void Down(MigrationBuilder migration) =>
        throw new NotSupportedException("旧科目映射读权仅允许前滚。");
}
