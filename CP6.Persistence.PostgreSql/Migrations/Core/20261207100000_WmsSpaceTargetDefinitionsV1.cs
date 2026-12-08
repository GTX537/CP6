using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261207100000_WmsSpaceTargetDefinitionsV1")]
public sealed class WmsSpaceTargetDefinitionsV1 : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE SCHEMA cp6_wms_space_target_v1;
        REVOKE ALL ON SCHEMA cp6_wms_space_target_v1 FROM PUBLIC;

        CREATE TABLE cp6_wms_space_target_v1.definitions (
            tenant_id uuid NOT NULL,
            warehouse_id uuid NOT NULL,
            target_id uuid NOT NULL,
            revision bigint NOT NULL CHECK (revision > 0),
            operation_id uuid NOT NULL,
            member_ids uuid[] NOT NULL CHECK (cardinality(member_ids) BETWEEN 1 AND 2000),
            anchor_ids uuid[] NOT NULL,
            body bytea NOT NULL,
            digest text COLLATE "C" NOT NULL CHECK (digest = encode(sha256(body), 'hex')),
            recorded_xact xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY (tenant_id, target_id, revision),
            UNIQUE (tenant_id, operation_id)
        );
        CREATE INDEX definitions_warehouse_idx
            ON cp6_wms_space_target_v1.definitions (tenant_id, warehouse_id, target_id, revision DESC);
        CREATE INDEX definitions_member_ids_idx
            ON cp6_wms_space_target_v1.definitions USING gin (member_ids);
        CREATE INDEX definitions_anchor_ids_idx
            ON cp6_wms_space_target_v1.definitions USING gin (anchor_ids);

        CREATE TABLE cp6_wms_space_target_v1.prechecks (
            tenant_id uuid NOT NULL,
            target_id uuid NOT NULL,
            revision bigint NOT NULL,
            operation_id uuid NOT NULL,
            decision_ids uuid[] NOT NULL,
            body bytea NOT NULL,
            digest text COLLATE "C" NOT NULL CHECK (digest = encode(sha256(body), 'hex')),
            recorded_xact xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY (tenant_id, operation_id),
            FOREIGN KEY (tenant_id, target_id, revision)
                REFERENCES cp6_wms_space_target_v1.definitions (tenant_id, target_id, revision)
        );
        CREATE INDEX prechecks_decision_ids_idx
            ON cp6_wms_space_target_v1.prechecks USING gin (decision_ids);

        CREATE TRIGGER definitions_immutable BEFORE UPDATE OR DELETE OR TRUNCATE
            ON cp6_wms_space_target_v1.definitions FOR EACH STATEMENT EXECUTE FUNCTION cp6_main_owner_v1.immutable();
        CREATE TRIGGER prechecks_immutable BEFORE UPDATE OR DELETE OR TRUNCATE
            ON cp6_wms_space_target_v1.prechecks FOR EACH STATEMENT EXECUTE FUNCTION cp6_main_owner_v1.immutable();

        -- 定义含正式映射批准，前检含原决策和完整控制向量，均使用原 Owner 账直接 ACL。
        DO $$
        DECLARE r record; object_name text;
        BEGIN
          FOR r IN SELECT a.grantee
            FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) a
            WHERE n.nspname='cp6_wms_space_target_v1' AND a.grantee NOT IN (0,n.nspowner)
          LOOP
            EXECUTE format('REVOKE ALL ON SCHEMA cp6_wms_space_target_v1 FROM %I',pg_get_userbyid(r.grantee));
          END LOOP;
          FOREACH object_name IN ARRAY ARRAY['definitions', 'prechecks'] LOOP
            EXECUTE format('REVOKE ALL ON cp6_wms_space_target_v1.%I FROM PUBLIC', object_name);
            FOR r IN SELECT DISTINCT a.grantee
              FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
              WHERE c.oid = format('cp6_wms_space_target_v1.%I',object_name)::regclass
                AND a.grantee NOT IN (0, c.relowner)
            LOOP
              EXECUTE format('REVOKE ALL ON cp6_wms_space_target_v1.%I FROM %I', object_name,pg_get_userbyid(r.grantee));
            END LOOP;
            FOR r IN SELECT a.grantee,a.privilege_type,a.is_grantable
              FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
              CROSS JOIN LATERAL aclexplode(coalesce(c.relacl,acldefault('r',c.relowner))) a
              WHERE c.oid='cp6_main_owner_v1.operations'::regclass AND a.grantee<>0
                AND a.privilege_type IN ('SELECT','INSERT')
                AND (a.grantee=n.nspowner OR EXISTS(
                  SELECT FROM aclexplode(n.nspacl) s WHERE s.grantee=a.grantee AND s.privilege_type='USAGE'))
            LOOP
              EXECUTE format('GRANT USAGE ON SCHEMA cp6_wms_space_target_v1 TO %I',pg_get_userbyid(r.grantee));
              EXECUTE format('GRANT %s ON cp6_wms_space_target_v1.%I TO %I%s',
                r.privilege_type,object_name,pg_get_userbyid(r.grantee),
                CASE WHEN r.is_grantable THEN ' WITH GRANT OPTION' ELSE '' END);
            END LOOP;
          END LOOP;
        END $$;
        """);

    protected override void Down(MigrationBuilder migration) =>
        throw new NotSupportedException("Canonical Target 原件和前检只允许前滚恢复。");
}
