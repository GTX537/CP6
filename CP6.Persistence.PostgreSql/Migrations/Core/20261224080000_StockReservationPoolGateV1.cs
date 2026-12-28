using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261224080000_StockReservationPoolGateV1")]
public sealed class StockReservationPoolGateV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE FUNCTION cp6_stock_move_v1.has_reservation_pool(expected_tenant uuid, stock_row uuid)
        RETURNS boolean LANGUAGE plpgsql SECURITY DEFINER SET search_path = pg_catalog, pg_temp AS $gate$
        BEGIN
            IF expected_tenant IS NULL OR stock_row IS NULL OR cp6_tenancy_v1.current_tenant_id() IS DISTINCT FROM expected_tenant
                OR NOT has_table_privilege(session_user, 'public."T_Stock"', 'SELECT')
                OR NOT has_schema_privilege(session_user, 'public', 'USAGE') THEN
                RAISE EXCEPTION '库存预留读取的租户或权限不匹配' USING ERRCODE='42501';
            END IF;

            -- 与预留 Owner 的旧入口使用同一租户、位置行和动作原件。只返回是否已由预留接管。
            RETURN EXISTS (
                SELECT FROM cp6_stock_posting_v1.pool_writes w
                JOIN cp6_stock_posting_v1.action_results a ON (a.tenant_id,a.terminal_owner,a.terminal_id)=
                    (w.tenant_id,w.owner,w.original_id)
                WHERE w.tenant_id=expected_tenant AND w.pool_id=stock_row
                  AND convert_from(a.original_intent,'UTF8')::jsonb->'reservationPool' IS NOT NULL
            );
        END $gate$;

        REVOKE ALL ON FUNCTION cp6_stock_move_v1.has_reservation_pool(uuid,uuid) FROM PUBLIC;
        DO $acl$
        DECLARE holder name;
        BEGIN
            FOR holder IN
                SELECT DISTINCT r.rolname FROM pg_proc p
                CROSS JOIN LATERAL aclexplode(p.proacl) a JOIN pg_roles r ON r.oid=a.grantee
                WHERE p.oid='cp6_stock_move_v1.has_reservation_pool(uuid,uuid)'::regprocedure
                  AND a.grantee<>p.proowner
            LOOP
                EXECUTE format('REVOKE ALL ON FUNCTION cp6_stock_move_v1.has_reservation_pool(uuid,uuid) FROM %I',holder);
            END LOOP;

            -- 已安装写者须在原更新策略中，并直接持有待检查询、库存读权及两个模式的使用权。
            FOR holder IN
                SELECT DISTINCT r.rolname FROM pg_policy policy
                JOIN pg_class stock ON stock.oid=policy.polrelid
                JOIN pg_namespace original ON original.oid=stock.relnamespace
                JOIN pg_proc pending ON pending.oid='cp6_stock_move_v1.has_pending_purchase_pool(uuid,uuid[],pg_snapshot)'::regprocedure
                JOIN pg_namespace move ON move.oid=pending.pronamespace
                CROSS JOIN LATERAL aclexplode(pending.proacl) x
                JOIN pg_roles r ON r.oid=x.grantee
                WHERE stock.oid='public."T_Stock"'::regclass
                  AND policy.polname='cp6_stock_movement_update_v1' AND policy.polcmd='w'
                  AND r.rolcanlogin AND r.oid=ANY(policy.polroles) AND x.privilege_type='EXECUTE'
                  AND EXISTS (SELECT FROM aclexplode(stock.relacl) a WHERE a.grantee=r.oid AND a.privilege_type='SELECT')
                  AND EXISTS (SELECT FROM aclexplode(original.nspacl) a WHERE a.grantee=r.oid AND a.privilege_type='USAGE')
                  AND EXISTS (SELECT FROM aclexplode(move.nspacl) a WHERE a.grantee=r.oid AND a.privilege_type='USAGE')
            LOOP
                EXECUTE format('GRANT EXECUTE ON FUNCTION cp6_stock_move_v1.has_reservation_pool(uuid,uuid) TO %I',holder);
            END LOOP;
        END $acl$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("库存预留读取迁移只支持前滚。");
}
