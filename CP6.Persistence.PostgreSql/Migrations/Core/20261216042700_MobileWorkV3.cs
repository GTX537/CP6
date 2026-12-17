using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261216042700_MobileWorkV3")]
public sealed class MobileWorkV3 : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE SCHEMA cp6_mobile_work_v3;
        REVOKE ALL ON SCHEMA cp6_mobile_work_v3 FROM PUBLIC;
        CREATE TABLE cp6_mobile_work_v3.entries (
            tenant_id uuid NOT NULL, operation_id uuid NOT NULL,
            owner text COLLATE "C" GENERATED ALWAYS AS ('Main.Wms.Mobile.v3') STORED,
            task_id uuid NOT NULL, revision integer NOT NULL CHECK (revision > 0),
            creator_id uuid NOT NULL, warehouse_cd text NOT NULL, from_cd text NOT NULL, to_cd text NOT NULL,
            kind text NOT NULL, source_root text NOT NULL, label_job_id uuid,
            execution_id uuid NOT NULL, generation integer NOT NULL CHECK (generation >= 0),
            device_id text COLLATE "C", scan_no text COLLATE "C", copy_id uuid, seals uuid,
            status text NOT NULL, assigned_to text, snapshot bytea NOT NULL,
            writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
            recorded_at timestamptz NOT NULL DEFAULT clock_timestamp(),
            PRIMARY KEY (tenant_id,operation_id), UNIQUE (tenant_id,task_id,revision),
            FOREIGN KEY (tenant_id,owner,operation_id) REFERENCES cp6_main_owner_v1.operations(tenant_id,owner,operation_id),
            CHECK (source_root ~ '^[0-9a-f]{64}$' AND (scan_no IS NULL OR device_id IS NOT NULL)));
        CREATE UNIQUE INDEX mobile_source ON cp6_mobile_work_v3.entries (tenant_id,source_root) WHERE revision=1;
        CREATE UNIQUE INDEX mobile_label ON cp6_mobile_work_v3.entries (tenant_id,label_job_id) WHERE revision=1;
        CREATE UNIQUE INDEX mobile_scan ON cp6_mobile_work_v3.entries (tenant_id,device_id,scan_no) WHERE scan_no IS NOT NULL;
        CREATE UNIQUE INDEX mobile_copy ON cp6_mobile_work_v3.entries (tenant_id,copy_id) WHERE copy_id IS NOT NULL;
        CREATE UNIQUE INDEX mobile_seal ON cp6_mobile_work_v3.entries (tenant_id,seals) WHERE seals IS NOT NULL;
        CREATE TRIGGER authority_gate BEFORE INSERT ON cp6_mobile_work_v3.entries
            FOR EACH STATEMENT EXECUTE FUNCTION cp6_authentication_v1.before_change();
        CREATE TRIGGER immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_mobile_work_v3.entries
            FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable();
        REVOKE ALL ON cp6_mobile_work_v3.entries FROM PUBLIC;
        DO $acl$
        DECLARE grant_row record;
        BEGIN
            FOR grant_row IN SELECT DISTINCT r.rolname FROM pg_catalog.pg_namespace n
                CROSS JOIN LATERAL pg_catalog.aclexplode(n.nspacl) a JOIN pg_catalog.pg_roles r ON r.oid=a.grantee
                WHERE n.nspname='cp6_mobile_work_v3' AND a.grantee<>n.nspowner
            LOOP
                EXECUTE format('REVOKE ALL ON SCHEMA cp6_mobile_work_v3 FROM %I',grant_row.rolname);
            END LOOP;
            FOR grant_row IN SELECT DISTINCT r.rolname FROM pg_catalog.pg_class c
                CROSS JOIN LATERAL pg_catalog.aclexplode(c.relacl) a JOIN pg_catalog.pg_roles r ON r.oid=a.grantee
                WHERE c.oid='cp6_mobile_work_v3.entries'::regclass AND a.grantee<>c.relowner
            LOOP
                EXECUTE format('REVOKE ALL ON cp6_mobile_work_v3.entries FROM %I',grant_row.rolname);
            END LOOP;
            -- 同时持有移动业务原件和命令回执对应直接权限的角色才能取得新的原件权限。
            FOR grant_row IN SELECT r.rolname,a.privilege_type FROM pg_catalog.pg_class c
                CROSS JOIN LATERAL pg_catalog.aclexplode(c.relacl) a JOIN pg_catalog.pg_roles r ON r.oid=a.grantee
                WHERE c.oid='public."T_MobileTask"'::regclass AND r.oid<>c.relowner
                  AND a.privilege_type IN ('SELECT','INSERT')
                  AND EXISTS (SELECT FROM pg_catalog.pg_namespace n CROSS JOIN LATERAL pg_catalog.aclexplode(n.nspacl) u
                    WHERE n.nspname='cp6_main_owner_v1' AND u.grantee=r.oid AND u.privilege_type='USAGE')
                  AND EXISTS (SELECT FROM pg_catalog.pg_class j CROSS JOIN LATERAL pg_catalog.aclexplode(j.relacl) b
                    WHERE j.oid='cp6_main_owner_v1.operations'::regclass AND b.grantee=r.oid
                      AND b.privilege_type=a.privilege_type)
            LOOP
                EXECUTE format('GRANT USAGE ON SCHEMA cp6_mobile_work_v3 TO %I',grant_row.rolname);
                EXECUTE format('GRANT %s ON cp6_mobile_work_v3.entries TO %I',grant_row.privilege_type,grant_row.rolname);
            END LOOP;
        END $acl$;
        """);

    protected override void Down(MigrationBuilder migration) => throw new NotSupportedException("作业原件只允许前滚恢复。");
}
