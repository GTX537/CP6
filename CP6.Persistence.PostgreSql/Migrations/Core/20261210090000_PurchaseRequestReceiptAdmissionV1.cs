using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261210090000_PurchaseRequestReceiptAdmissionV1")]
public sealed class PurchaseRequestReceiptAdmissionV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        -- 与原 PR 写者争同一物理行。读取参加者通过专用函数持锁，原表权限照旧。
        CREATE FUNCTION cp6_main_owner_v1.pr_hold_receipt_head(uuid, uuid) RETURNS void
        LANGUAGE sql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
            SELECT FROM cp6_main_owner_v1.pr_heads WHERE tenant_id=$1 AND pr_id=$2
              AND cp6_pur_gr_v1.committed_tuple(xmin) FOR SHARE
        $$;
        CREATE FUNCTION cp6_main_owner_v1.pr_receipt_site_for(uuid, uuid, text, text, boolean)
        RETURNS SETOF cp6_main_owner_v1.pr_access
        LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
        BEGIN
            IF $5 THEN
                RETURN QUERY SELECT * FROM cp6_main_owner_v1.pr_access
                    WHERE tenant_id=$1 AND subject=$2 AND legal=$3 AND site=$4
                      AND cp6_pur_gr_v1.committed_tuple(xmin) FOR SHARE;
            ELSE
                RETURN QUERY SELECT * FROM cp6_main_owner_v1.pr_access
                    WHERE tenant_id=$1 AND subject=$2 AND legal=$3 AND site=$4
                      AND cp6_pur_gr_v1.committed_tuple(xmin);
            END IF;
        END;
        $$;
        CREATE FUNCTION cp6_main_owner_v1.pr_hold_receipt_grant(uuid, uuid) RETURNS void
        LANGUAGE sql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $$
            SELECT FROM cp6_main_owner_v1.pr_shares WHERE tenant_id=$1 AND grant_id=$2
              AND cp6_pur_gr_v1.committed_tuple(xmin) FOR SHARE
        $$;

        DO $migration$
        DECLARE entry record;
        BEGIN
            FOR entry IN
                SELECT p.oid::regprocedure AS routine, a.grantee, r.rolname
                FROM pg_proc p CROSS JOIN LATERAL aclexplode(coalesce(p.proacl, acldefault('f',p.proowner))) a
                LEFT JOIN pg_roles r ON r.oid=a.grantee
                WHERE p.oid IN ('cp6_main_owner_v1.pr_hold_receipt_head(uuid,uuid)'::regprocedure,
                                'cp6_main_owner_v1.pr_receipt_site_for(uuid,uuid,text,text,boolean)'::regprocedure,
                                'cp6_main_owner_v1.pr_hold_receipt_grant(uuid,uuid)'::regprocedure)
                  AND a.grantee<>p.proowner
            LOOP
                EXECUTE format('REVOKE ALL ON FUNCTION %s FROM %s', entry.routine,
                    CASE WHEN entry.grantee=0 THEN 'PUBLIC' ELSE quote_ident(entry.rolname) END);
            END LOOP;

            FOR entry IN
                WITH required(schema_name,table_name) AS (VALUES
                  ('cp6_main_owner_v1','pr_heads'),('cp6_main_owner_v1','pr_revisions'),('cp6_main_owner_v1','pr_lines'),
                  ('cp6_main_owner_v1','pr_assignments'),('cp6_main_owner_v1','pr_roots'),('cp6_main_owner_v1','pr_shares'),
                  ('cp6_main_owner_v1','pr_slots'),('cp6_pur_gr_v1','receipts'))
                SELECT r.oid, r.rolname
                FROM required d JOIN pg_namespace n ON n.nspname=d.schema_name
                JOIN pg_class c ON c.relnamespace=n.oid AND c.relname=d.table_name
                CROSS JOIN LATERAL aclexplode(coalesce(c.relacl, acldefault('r',c.relowner))) a
                JOIN pg_roles r ON r.oid=a.grantee
                WHERE a.privilege_type='SELECT' AND (n.nspowner=a.grantee OR EXISTS (
                    SELECT FROM aclexplode(coalesce(n.nspacl, acldefault('n',n.nspowner))) s
                    WHERE s.grantee=a.grantee AND s.privilege_type='USAGE'))
                GROUP BY r.oid,r.rolname HAVING count(DISTINCT (d.schema_name,d.table_name))=(SELECT count(*) FROM required)
            LOOP
                EXECUTE format('GRANT EXECUTE ON FUNCTION cp6_main_owner_v1.pr_hold_receipt_head(uuid,uuid),
                    cp6_main_owner_v1.pr_hold_receipt_grant(uuid,uuid) TO %I',entry.rolname);
                -- 站点原权限原本通过 pr_access_for 披露，保留同一直接授权边界。
                IF EXISTS (
                    SELECT FROM pg_proc p CROSS JOIN LATERAL aclexplode(coalesce(p.proacl, acldefault('f',p.proowner))) a
                    WHERE p.oid='cp6_main_owner_v1.pr_access_for(uuid,uuid)'::regprocedure
                      AND a.grantee=entry.oid AND a.privilege_type='EXECUTE'
                ) THEN
                    EXECUTE format('GRANT EXECUTE ON FUNCTION cp6_main_owner_v1.pr_receipt_site_for(uuid,uuid,text,text,boolean)
                        TO %I',entry.rolname);
                END IF;
            END LOOP;
        END $migration$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("采购收货准入持锁函数须通过前滚迁移修订。");
}
