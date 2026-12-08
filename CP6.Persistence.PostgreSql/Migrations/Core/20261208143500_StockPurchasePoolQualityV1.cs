using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261208143500_StockPurchasePoolQualityV1")]
public sealed class StockPurchasePoolQualityV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE FUNCTION cp6_stock_move_v1.has_pending_purchase_pool(expected_tenant uuid, pools uuid[], cut pg_snapshot)
        RETURNS boolean LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $pending$
        BEGIN
            IF cp6_tenancy_v1.current_tenant_id() IS DISTINCT FROM expected_tenant
                OR NOT has_table_privilege(session_user, 'public."T_Stock"', 'SELECT')
                OR NOT has_schema_privilege(session_user, 'public', 'USAGE') THEN
                RAISE EXCEPTION '库存待检读取的租户或权限不匹配' USING ERRCODE='42501';
            END IF;

            -- 与库存 Owner 的分录读取使用同一切点、采购出生行及根在各库存行的净数量。
            RETURN EXISTS (
                SELECT FROM cp6_stock_posting_v1.pool_writes w
                JOIN cp6_stock_posting_v1.legs l USING(tenant_id,movement_id)
                JOIN cp6_stock_posting_v1.root_legs r USING(tenant_id,terminal_owner,terminal_id,line_key,ordinal)
                JOIN cp6_stock_posting_v1.executions e USING(tenant_id,terminal_owner,terminal_id)
                WHERE w.tenant_id=expected_tenant AND w.pool_id=ANY(pools)
                  AND e.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
                  AND pg_visible_in_snapshot(e.writer_xid,cut)
                  AND EXISTS (
                      SELECT FROM cp6_stock_posting_v1.root_legs birth
                      JOIN cp6_stock_posting_v1.results res
                        ON (res.tenant_id,res.owner,res.terminal_id)=(birth.tenant_id,birth.terminal_owner,birth.terminal_id)
                      JOIN cp6_stock_posting_v1.executions born
                        ON (born.tenant_id,born.terminal_owner,born.terminal_id)=(birth.tenant_id,birth.terminal_owner,birth.terminal_id)
                      CROSS JOIN LATERAL (SELECT convert_from(res.original_intent,'UTF8')::jsonb AS original) input
                      CROSS JOIN LATERAL jsonb_array_elements(input.original->'lines') AS admitted(line)
                      WHERE birth.tenant_id=expected_tenant AND birth.root_id=r.root_id AND birth.ordinal=1
                        AND born.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
                        AND pg_visible_in_snapshot(born.writer_xid,cut)
                        AND input.original->'manifest'->>'postingKind'='RECEIPT'
                        AND input.original->'manifest'->'parent'->>'producer'='PUR_GR'
                        AND admitted.line->>'lineKey'=birth.line_key AND admitted.line->>'qualityState'='PENDING'
                  )
                GROUP BY r.root_id,w.pool_id
                HAVING sum(CASE WHEN r.ordinal=0 THEN r.range_from-r.range_to ELSE r.range_to-r.range_from END)>0
            );
        END $pending$;
        REVOKE ALL ON FUNCTION cp6_stock_move_v1.has_pending_purchase_pool(uuid,uuid[],pg_snapshot) FROM PUBLIC;

        DO $acl$
        DECLARE grantee_name name;
        BEGIN
            FOR grantee_name IN
                SELECT DISTINCT r.rolname FROM pg_catalog.pg_proc p
                CROSS JOIN LATERAL pg_catalog.aclexplode(p.proacl) a
                JOIN pg_catalog.pg_roles r ON r.oid=a.grantee
                WHERE p.oid='cp6_stock_move_v1.has_pending_purchase_pool(uuid,uuid[],pg_snapshot)'::regprocedure
                  AND a.grantee<>p.proowner
            LOOP
                EXECUTE pg_catalog.format(
                    'REVOKE ALL ON FUNCTION cp6_stock_move_v1.has_pending_purchase_pool(uuid,uuid[],pg_snapshot) FROM %I',
                    grantee_name);
            END LOOP;

            -- 前滚时只补已有移库安装器登记且直接持有原库存读权和 schema USAGE 的写者。
            FOR grantee_name IN
                SELECT DISTINCT r.rolname FROM pg_catalog.pg_class s
                JOIN pg_catalog.pg_namespace n ON n.oid=s.relnamespace
                JOIN pg_catalog.pg_policy p ON p.polrelid=s.oid AND p.polname='cp6_stock_movement_update_v1' AND p.polcmd='w'
                CROSS JOIN LATERAL pg_catalog.aclexplode(s.relacl) stock_read
                CROSS JOIN LATERAL pg_catalog.aclexplode(n.nspacl) stock_usage
                JOIN pg_catalog.pg_roles r ON r.oid=stock_read.grantee AND r.oid=stock_usage.grantee
                WHERE s.oid='public."T_Stock"'::regclass AND r.rolcanlogin AND r.oid=ANY(p.polroles)
                  AND stock_read.privilege_type='SELECT' AND stock_usage.privilege_type='USAGE'
                  AND EXISTS (
                      SELECT FROM pg_catalog.pg_namespace move
                      CROSS JOIN LATERAL pg_catalog.aclexplode(move.nspacl) a
                      WHERE move.oid='cp6_stock_move_v1'::regnamespace AND a.grantee=r.oid AND a.privilege_type='USAGE')
            LOOP
                EXECUTE pg_catalog.format(
                    'GRANT EXECUTE ON FUNCTION cp6_stock_move_v1.has_pending_purchase_pool(uuid,uuid[],pg_snapshot) TO %I',
                    grantee_name);
            END LOOP;
        END $acl$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("库存待检读取迁移只支持前滚。");
}
