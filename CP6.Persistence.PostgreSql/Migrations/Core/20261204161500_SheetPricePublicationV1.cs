using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context))]
[Migration("20261204161500_SheetPricePublicationV1")]
public sealed class SheetPricePublicationV1 : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE SCHEMA cp6_sheet_price_v1;
        CREATE TABLE cp6_sheet_price_v1.previews (
          tenant_id uuid NOT NULL, id uuid NOT NULL, actor_id uuid NOT NULL,
          expires_at timestamptz NOT NULL, body bytea NOT NULL,
          PRIMARY KEY(tenant_id,id));
        CREATE TABLE cp6_sheet_price_v1.identities (
          tenant_id uuid NOT NULL, id uuid NOT NULL, legal_entity text COLLATE "C" NOT NULL,
          base_cd text COLLATE "C" NOT NULL, import_div integer NOT NULL CHECK (import_div IN (1,2)),
          customer_id uuid NOT NULL, customer_cd text COLLATE "C" NOT NULL,
          key_digest text COLLATE "C" NOT NULL CHECK (key_digest ~ '^[0-9a-f]{64}$'), key_body bytea NOT NULL,
          PRIMARY KEY(tenant_id,id), UNIQUE(tenant_id,key_digest));
        CREATE INDEX sheet_price_scope ON cp6_sheet_price_v1.identities
          (tenant_id,legal_entity,base_cd,import_div,customer_id,customer_cd);
        CREATE TABLE cp6_sheet_price_v1.versions (
          tenant_id uuid NOT NULL, price_id uuid NOT NULL, version_no bigint NOT NULL CHECK (version_no>0),
          business_date date NOT NULL, valid_from date NOT NULL, valid_to date,
          amount numeric NOT NULL CHECK (amount <> 'NaN'::numeric AND amount>=0 AND amount<100000000000 AND scale(amount)<=4),
          content_digest text COLLATE "C" NOT NULL CHECK(content_digest ~ '^[0-9a-f]{64}$'), body bytea NOT NULL,
          PRIMARY KEY(tenant_id,price_id,version_no),
          UNIQUE(tenant_id,price_id,business_date,version_no),
          FOREIGN KEY(tenant_id,price_id) REFERENCES cp6_sheet_price_v1.identities,
          CHECK(valid_from=business_date AND (valid_to IS NULL OR valid_to>=valid_from)));
        CREATE TABLE cp6_sheet_price_v1.controls (
          tenant_id uuid NOT NULL, price_id uuid NOT NULL, revision bigint NOT NULL CHECK (revision>0),
          state text COLLATE "C" NOT NULL CHECK(state IN ('ACTIVE','RETIRED')),
          business_date date, selected_version bigint, body bytea NOT NULL,
          PRIMARY KEY(tenant_id,price_id,revision), FOREIGN KEY(tenant_id,price_id) REFERENCES cp6_sheet_price_v1.identities,
          FOREIGN KEY(tenant_id,price_id,business_date,selected_version)
            REFERENCES cp6_sheet_price_v1.versions(tenant_id,price_id,business_date,version_no),
          CHECK((business_date IS NULL)=(selected_version IS NULL)), CHECK(state <> 'RETIRED' OR selected_version IS NULL));
        CREATE TABLE cp6_sheet_price_v1.consumed_previews (
          tenant_id uuid NOT NULL, preview_id uuid NOT NULL, command_key uuid NOT NULL,
          PRIMARY KEY(tenant_id,preview_id), UNIQUE(tenant_id,command_key),
          FOREIGN KEY(tenant_id,preview_id) REFERENCES cp6_sheet_price_v1.previews);
        CREATE TABLE cp6_sheet_price_v1.outbox (
          tenant_id uuid NOT NULL, event_id uuid NOT NULL, price_id uuid NOT NULL, control_revision bigint NOT NULL, version_no bigint NOT NULL,
          body bytea NOT NULL, body_digest text COLLATE "C" NOT NULL CHECK(body_digest ~ '^[0-9a-f]{64}$'),
          recorded_at timestamptz NOT NULL DEFAULT clock_timestamp(),
          PRIMARY KEY(tenant_id,event_id), UNIQUE(tenant_id,price_id,control_revision,version_no),
          FOREIGN KEY(tenant_id,price_id,control_revision) REFERENCES cp6_sheet_price_v1.controls,
          FOREIGN KEY(tenant_id,price_id,version_no) REFERENCES cp6_sheet_price_v1.versions);

        -- 冻结原件。过期准备原件仍能按原读门读取。
        DO $tables$
        DECLARE object_name text;
        BEGIN
          FOREACH object_name IN ARRAY ARRAY['previews','identities','versions','controls','consumed_previews','outbox'] LOOP
            EXECUTE format('CREATE TRIGGER sheet_price_immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_sheet_price_v1.%I
              FOR EACH STATEMENT EXECUTE FUNCTION cp6_main_owner_v1.immutable()',object_name);
          END LOOP;
        END $tables$;

        -- 只复制直接 ACL。原表及其 schema 的权利必须由同一角色直接持有。
        REVOKE ALL ON SCHEMA cp6_sheet_price_v1 FROM PUBLIC;
        REVOKE ALL ON ALL TABLES IN SCHEMA cp6_sheet_price_v1 FROM PUBLIC;
        DO $acl$
        DECLARE target record;
        BEGIN
          FOR target IN SELECT DISTINCT r.rolname FROM pg_catalog.pg_roles r
            WHERE r.oid<>current_user::regrole AND (
              EXISTS(SELECT FROM pg_catalog.pg_namespace n, LATERAL pg_catalog.aclexplode(n.nspacl) a
                WHERE n.nspname='cp6_sheet_price_v1' AND a.grantee=r.oid) OR
              EXISTS(SELECT FROM pg_catalog.pg_class c, LATERAL pg_catalog.aclexplode(c.relacl) a
                WHERE c.relnamespace='cp6_sheet_price_v1'::regnamespace AND a.grantee=r.oid))
          LOOP
            EXECUTE format('REVOKE ALL ON SCHEMA cp6_sheet_price_v1 FROM %I',target.rolname);
            EXECUTE format('REVOKE ALL ON ALL TABLES IN SCHEMA cp6_sheet_price_v1 FROM %I',target.rolname);
          END LOOP;
          FOR target IN
            WITH direct_rights AS (
              SELECT r.oid, r.rolname, c.oid AS relation, a.privilege_type
              FROM pg_catalog.pg_class c JOIN pg_catalog.pg_namespace n ON n.oid=c.relnamespace
              CROSS JOIN LATERAL pg_catalog.aclexplode(coalesce(c.relacl,pg_catalog.acldefault('r',c.relowner))) a
              JOIN pg_catalog.pg_roles r ON r.oid=a.grantee
              WHERE c.oid IN ('public."T_SheetUnitPrice"'::regclass,'public."T_SheetUnitPriceEstimate"'::regclass,
                  'cp6_main_owner_v1.operations'::regclass)
                AND NOT r.rolsuper AND r.oid<>current_user::regrole AND r.rolname NOT LIKE 'pg\_%'
                AND EXISTS (SELECT FROM pg_catalog.aclexplode(coalesce(n.nspacl,pg_catalog.acldefault('n',n.nspowner))) s
                  WHERE s.grantee=r.oid AND s.privilege_type='USAGE')
            )
            SELECT rolname, bool_or(relation='cp6_main_owner_v1.operations'::regclass AND privilege_type='INSERT')
                AND bool_or(relation='cp6_main_owner_v1.operations'::regclass AND privilege_type='SELECT')
                AND count(DISTINCT relation) FILTER (WHERE relation<>'cp6_main_owner_v1.operations'::regclass
                  AND privilege_type='INSERT')=2 AS writer
              FROM direct_rights GROUP BY rolname
              HAVING count(DISTINCT relation) FILTER (WHERE relation<>'cp6_main_owner_v1.operations'::regclass
                AND privilege_type='SELECT')=2
          LOOP
            EXECUTE format('GRANT USAGE ON SCHEMA cp6_sheet_price_v1 TO %I',target.rolname);
            EXECUTE format('GRANT SELECT ON cp6_sheet_price_v1.identities,cp6_sheet_price_v1.versions,cp6_sheet_price_v1.controls TO %I',target.rolname);
            IF target.writer THEN
              EXECUTE format('GRANT SELECT ON cp6_sheet_price_v1.previews,cp6_sheet_price_v1.consumed_previews TO %I',target.rolname);
              EXECUTE format('GRANT INSERT ON ALL TABLES IN SCHEMA cp6_sheet_price_v1 TO %I',target.rolname);
            END IF;
          END LOOP;
        END $acl$;
        """);

    protected override void Down(MigrationBuilder migration) => throw new NotSupportedException("价格版本和原结果只允许前滚。");
}
