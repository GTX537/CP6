using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261208100000_StockSourceCutsV1")]
public sealed class StockSourceCutsV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE cp6_stock_posting_v1.source_cuts (
          tenant_id uuid NOT NULL,
          actor_id uuid NOT NULL,
          cut_id uuid NOT NULL,
          anchor_pool_id uuid NOT NULL,
          stock_snapshot pg_snapshot NOT NULL,
          writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
          body bytea NOT NULL,
          PRIMARY KEY (tenant_id,actor_id,cut_id)
        );
        CREATE TRIGGER immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_stock_posting_v1.source_cuts
          FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable();

        REVOKE ALL ON cp6_stock_posting_v1.source_cuts FROM PUBLIC;
        DO $acl$
        DECLARE r record;
        BEGIN
          FOR r IN SELECT p.rolname FROM pg_class c
            CROSS JOIN LATERAL aclexplode(c.relacl) a JOIN pg_roles p ON p.oid=a.grantee
            WHERE c.oid='cp6_stock_posting_v1.source_cuts'::regclass AND a.grantee<>c.relowner
          LOOP
            EXECUTE format('REVOKE ALL ON cp6_stock_posting_v1.source_cuts FROM %I',r.rolname);
          END LOOP;

          -- 只有直接持有整套库存原件读权的角色可读取截面；
          -- 捕获还要求原执行账的直接 INSERT 授权。
          FOR r IN
            WITH originals AS (
              SELECT c.oid,c.relowner,n.nspowner,n.nspacl,c.relacl
              FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
              WHERE c.oid IN ('cp6_stock_posting_v1.executions'::regclass,
                'cp6_stock_posting_v1.root_identities'::regclass,'cp6_stock_posting_v1.control_ranges'::regclass,
                'cp6_stock_posting_v1.pool_writes'::regclass,'cp6_stock_posting_v1.action_results'::regclass,
                'cp6_stock_posting_v1.legs'::regclass,'cp6_stock_posting_v1.root_legs'::regclass,
                'cp6_stock_posting_v1.claim_spends'::regclass,
                'cp6_stock_return_v1.movement_sequences'::regclass,'public."T_StockTransaction"'::regclass,
                'public."T_Stock"'::regclass)
            ), direct_reads AS (
              SELECT DISTINCT o.oid,a.grantee
              FROM originals o CROSS JOIN LATERAL aclexplode(coalesce(o.relacl,acldefault('r',o.relowner))) a
              WHERE a.grantee<>0 AND a.privilege_type='SELECT' AND
                EXISTS (SELECT FROM aclexplode(coalesce(o.nspacl,acldefault('n',o.nspowner))) u
                  WHERE u.grantee IN (0,a.grantee) AND u.privilege_type='USAGE')
            )
            SELECT p.rolname, EXISTS (
              SELECT FROM originals o CROSS JOIN LATERAL aclexplode(coalesce(o.relacl,acldefault('r',o.relowner))) a
              WHERE o.oid='cp6_stock_posting_v1.executions'::regclass AND a.grantee=p.oid AND a.privilege_type='INSERT'
            ) AS can_capture
            FROM direct_reads d JOIN pg_roles p ON p.oid=d.grantee
            GROUP BY p.oid,p.rolname HAVING count(*)=(SELECT count(*) FROM originals)
          LOOP
            EXECUTE format('GRANT SELECT ON cp6_stock_posting_v1.source_cuts TO %I',r.rolname);
            IF r.can_capture THEN
              EXECUTE format('GRANT INSERT ON cp6_stock_posting_v1.source_cuts TO %I',r.rolname);
            END IF;
          END LOOP;
        END $acl$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("库存原切点和披露结果须保留，迁移只支持前滚。");
}
