using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261207020000_SalesOrderDraftV1")]
public sealed class SalesOrderDraftV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE SCHEMA cp6_sales_order_draft_v1;
        CREATE TABLE cp6_sales_order_draft_v1.roots (
            tenant_id uuid NOT NULL,
            order_id uuid NOT NULL,
            source_kind text NOT NULL CHECK (source_kind IN ('DIRECT_EVIDENCED','EXTERNAL_AUTHORIZED','REPEAT_REFERENCE')),
            source_intent_key text COLLATE "C" NOT NULL CHECK (char_length(source_intent_key) BETWEEN 1 AND 256),
            original_operation uuid NOT NULL,
            source_input bytea NOT NULL,
            head_version bigint NOT NULL CHECK (head_version > 0),
            editing_version bigint,
            effective_version bigint,
            discarded boolean NOT NULL DEFAULT false,
            PRIMARY KEY (tenant_id,order_id),
            UNIQUE (tenant_id,source_kind,source_intent_key),
            CHECK (editing_version IS NULL OR editing_version = head_version),
            CHECK (effective_version IS NULL OR (effective_version <= head_version AND NOT discarded)),
            CHECK (NOT discarded OR editing_version IS NULL)
        );
        CREATE TABLE cp6_sales_order_draft_v1.revisions (
            tenant_id uuid NOT NULL,
            order_id uuid NOT NULL,
            version_no bigint NOT NULL CHECK (version_no > 0),
            actor_id uuid NOT NULL,
            snapshot bytea NOT NULL CHECK (octet_length(snapshot) BETWEEN 2 AND 2097152),
            recorded_at timestamptz NOT NULL DEFAULT clock_timestamp(),
            PRIMARY KEY (tenant_id,order_id,version_no),
            FOREIGN KEY (tenant_id,order_id) REFERENCES cp6_sales_order_draft_v1.roots
        );
        ALTER TABLE cp6_sales_order_draft_v1.roots
            ADD FOREIGN KEY (tenant_id,order_id,head_version) REFERENCES cp6_sales_order_draft_v1.revisions
                DEFERRABLE INITIALLY DEFERRED,
            ADD FOREIGN KEY (tenant_id,order_id,editing_version) REFERENCES cp6_sales_order_draft_v1.revisions
                DEFERRABLE INITIALLY DEFERRED,
            ADD FOREIGN KEY (tenant_id,order_id,effective_version) REFERENCES cp6_sales_order_draft_v1.revisions;

        CREATE TABLE cp6_sales_order_draft_v1.import_previews (
            tenant_id uuid NOT NULL,
            preview_id uuid NOT NULL,
            actor_id uuid NOT NULL,
            order_id uuid NOT NULL,
            editing_version bigint NOT NULL,
            file_name text NOT NULL CHECK (char_length(file_name) BETWEEN 1 AND 240),
            original_bytes bytea NOT NULL CHECK (octet_length(original_bytes) BETWEEN 1 AND 524288),
            original_digest text COLLATE "C" NOT NULL CHECK (original_digest ~ '^[0-9a-f]{64}$'),
            is_valid boolean NOT NULL,
            expires_at timestamptz NOT NULL,
            PRIMARY KEY (tenant_id,preview_id),
            FOREIGN KEY (tenant_id,order_id,editing_version) REFERENCES cp6_sales_order_draft_v1.revisions
        );
        CREATE TABLE cp6_sales_order_draft_v1.schedule_references (
            tenant_id uuid NOT NULL,
            order_id uuid NOT NULL,
            version_no bigint NOT NULL,
            line_id uuid NOT NULL,
            schedule_id uuid NOT NULL,
            reference_owner text COLLATE "C" NOT NULL,
            reference_id text COLLATE "C" NOT NULL,
            PRIMARY KEY (tenant_id,order_id,schedule_id,reference_owner,reference_id),
            FOREIGN KEY (tenant_id,order_id,version_no) REFERENCES cp6_sales_order_draft_v1.revisions
        );

        DO $immutable$
        DECLARE object_name text;
        BEGIN
          FOREACH object_name IN ARRAY ARRAY['revisions','import_previews','schedule_references'] LOOP
            EXECUTE format('CREATE TRIGGER sales_draft_immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_sales_order_draft_v1.%I
              FOR EACH STATEMENT EXECUTE FUNCTION cp6_main_owner_v1.immutable()',object_name);
          END LOOP;
        END $immutable$;

        REVOKE ALL ON SCHEMA cp6_sales_order_draft_v1 FROM PUBLIC;
        REVOKE ALL ON ALL TABLES IN SCHEMA cp6_sales_order_draft_v1 FROM PUBLIC;
        DO $acl$
        DECLARE grantee record;
        BEGIN
          FOR grantee IN
            SELECT DISTINCT r.rolname FROM pg_catalog.pg_roles r
            WHERE r.oid<>current_user::regrole AND (
              EXISTS (SELECT FROM pg_catalog.pg_namespace n, LATERAL pg_catalog.aclexplode(n.nspacl) a
                WHERE n.nspname='cp6_sales_order_draft_v1' AND a.grantee=r.oid) OR
              EXISTS (SELECT FROM pg_catalog.pg_class c, LATERAL pg_catalog.aclexplode(c.relacl) a
                WHERE c.relnamespace='cp6_sales_order_draft_v1'::regnamespace AND a.grantee=r.oid))
          LOOP
            EXECUTE format('REVOKE ALL ON SCHEMA cp6_sales_order_draft_v1 FROM %I',grantee.rolname);
            EXECUTE format('REVOKE ALL ON ALL TABLES IN SCHEMA cp6_sales_order_draft_v1 FROM %I',grantee.rolname);
          END LOOP;

          FOR grantee IN
            WITH direct_rights AS (
              SELECT r.rolname,c.oid AS relation,a.privilege_type
              FROM pg_catalog.pg_class c JOIN pg_catalog.pg_namespace n ON n.oid=c.relnamespace
              CROSS JOIN LATERAL pg_catalog.aclexplode(coalesce(c.relacl,pg_catalog.acldefault('r',c.relowner))) a
              JOIN pg_catalog.pg_roles r ON r.oid=a.grantee
              WHERE c.oid IN ('public."T_Order"'::regclass,'public."T_OrderDetail"'::regclass,
                             'cp6_main_owner_v1.operations'::regclass)
                AND NOT r.rolsuper AND r.oid<>current_user::regrole
                AND EXISTS (SELECT FROM pg_catalog.aclexplode(coalesce(n.nspacl,pg_catalog.acldefault('n',n.nspowner))) s
                  WHERE s.grantee=r.oid AND s.privilege_type='USAGE')
            )
            SELECT rolname,
              bool_or(relation='cp6_main_owner_v1.operations'::regclass AND privilege_type='SELECT') AS original_reader,
              bool_or(relation='cp6_main_owner_v1.operations'::regclass AND privilege_type='INSERT')
                AND bool_or(relation='public."T_Order"'::regclass AND privilege_type='INSERT')
                AND bool_or(relation='public."T_Order"'::regclass AND privilege_type='UPDATE') AS writer
            FROM direct_rights GROUP BY rolname
            HAVING count(DISTINCT relation) FILTER (WHERE relation<>'cp6_main_owner_v1.operations'::regclass
                                                   AND privilege_type='SELECT')=2
          LOOP
            EXECUTE format('GRANT USAGE ON SCHEMA cp6_sales_order_draft_v1 TO %I',grantee.rolname);
            EXECUTE format('GRANT SELECT (tenant_id,order_id,version_no,actor_id,recorded_at)
              ON cp6_sales_order_draft_v1.revisions TO %I',grantee.rolname);
            EXECUTE format('GRANT SELECT (tenant_id,order_id,source_kind,head_version,editing_version,effective_version,discarded)
              ON cp6_sales_order_draft_v1.roots TO %I',grantee.rolname);
            IF grantee.original_reader THEN
              EXECUTE format('GRANT SELECT (source_intent_key,original_operation,source_input)
                ON cp6_sales_order_draft_v1.roots TO %I',grantee.rolname);
              EXECUTE format('GRANT SELECT (snapshot) ON cp6_sales_order_draft_v1.revisions TO %I',grantee.rolname);
            END IF;
            IF grantee.original_reader AND grantee.writer THEN
              EXECUTE format('GRANT SELECT ON cp6_sales_order_draft_v1.import_previews,cp6_sales_order_draft_v1.schedule_references TO %I',grantee.rolname);
              EXECUTE format('GRANT INSERT ON ALL TABLES IN SCHEMA cp6_sales_order_draft_v1 TO %I',grantee.rolname);
              EXECUTE format('GRANT UPDATE (head_version,editing_version,effective_version,discarded) ON cp6_sales_order_draft_v1.roots TO %I',grantee.rolname);
            END IF;
          END LOOP;
        END $acl$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("销售草稿与导入原件只允许前滚迁移。");
}
