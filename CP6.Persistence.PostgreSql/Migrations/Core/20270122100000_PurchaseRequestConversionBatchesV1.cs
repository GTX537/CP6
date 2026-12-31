using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20270122100000_PurchaseRequestConversionBatchesV1")]
public sealed class PurchaseRequestConversionBatchesV1 : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        SET LOCAL search_path=cp6_main_owner_v1,pg_catalog;
        ALTER TABLE pr_changes DROP CONSTRAINT pr_changes_kind_check,
          ADD CONSTRAINT pr_changes_kind_check CHECK(kind IN ('REVISE','SUBMIT','WITHDRAW','VOID_ROUND','RESTRUCTURE',
            'CANCEL','CANCEL_LINE','CONVERSION_BATCH','CONVERSION_GROUP'));
        CREATE TABLE pr_conversion_batches(
          tenant_id uuid NOT NULL,batch_id uuid NOT NULL,preview_id uuid NOT NULL,command_id uuid NOT NULL,
          pr_id uuid NOT NULL,revision bigint NOT NULL,subject uuid NOT NULL,environment_id text NOT NULL,
          manifest bytea NOT NULL,created_at timestamptz NOT NULL,
          PRIMARY KEY(tenant_id,batch_id),UNIQUE(tenant_id,preview_id),UNIQUE(tenant_id,command_id),
          FOREIGN KEY(tenant_id,preview_id) REFERENCES pr_conversion_previews,
          FOREIGN KEY(tenant_id,pr_id,revision,command_id) REFERENCES pr_changes(tenant_id,pr_id,revision,command_id));
        CREATE INDEX pr_conversion_subject ON pr_conversion_batches(tenant_id,subject,pr_id,created_at DESC);
        CREATE TABLE pr_conversion_groups(
          tenant_id uuid NOT NULL,group_id uuid NOT NULL,batch_id uuid NOT NULL,ordinal integer NOT NULL CHECK(ordinal>0),
          identity_hash text NOT NULL CHECK(identity_hash ~ '^[0-9a-f]{64}$'),provisional bytea NOT NULL,
          version bigint NOT NULL CHECK(version>0),preparation_id uuid,creation_key uuid,
          PRIMARY KEY(tenant_id,group_id),UNIQUE(tenant_id,batch_id,ordinal),
          UNIQUE(tenant_id,preparation_id),UNIQUE(tenant_id,creation_key),
          CHECK(creation_key IS NULL OR preparation_id IS NOT NULL),
          FOREIGN KEY(tenant_id,batch_id) REFERENCES pr_conversion_batches);
        CREATE TABLE pr_conversion_allocations(
          tenant_id uuid NOT NULL,grant_id uuid NOT NULL,group_id uuid NOT NULL,active boolean NOT NULL DEFAULT true,
          PRIMARY KEY(tenant_id,group_id,grant_id),FOREIGN KEY(tenant_id,group_id) REFERENCES pr_conversion_groups,
          FOREIGN KEY(tenant_id,grant_id) REFERENCES pr_shares);
        CREATE UNIQUE INDEX pr_conversion_live_grant ON pr_conversion_allocations(tenant_id,grant_id) WHERE active;
        CREATE TABLE pr_conversion_transport(
          tenant_id uuid NOT NULL,group_id uuid NOT NULL,step text NOT NULL CHECK(step IN ('PREPARATION','VALIDATE','CREATE_ORDER')),
          command_id uuid NOT NULL,PRIMARY KEY(tenant_id,group_id,step),UNIQUE(tenant_id,command_id),
          FOREIGN KEY(tenant_id,group_id) REFERENCES pr_conversion_groups);
        -- 每次发送前、取回结果或推进时追加完整版本。历史的原请求、运输键、返回字节均不可覆盖。
        CREATE TABLE pr_conversion_versions(
          tenant_id uuid NOT NULL,group_id uuid NOT NULL,version bigint NOT NULL CHECK(version>0),
          body bytea NOT NULL CHECK(octet_length(body)>0),observed_at timestamptz NOT NULL,
          PRIMARY KEY(tenant_id,group_id,version),FOREIGN KEY(tenant_id,group_id) REFERENCES pr_conversion_groups);
        CREATE TABLE pr_conversion_inbox(
          tenant_id uuid NOT NULL,event_id uuid NOT NULL,creation_key uuid NOT NULL,producer text NOT NULL CHECK(producer='PUR-PO'),
          command_id uuid NOT NULL,body bytea NOT NULL,PRIMARY KEY(tenant_id,producer,event_id),
          UNIQUE(tenant_id,creation_key),FOREIGN KEY(tenant_id,creation_key) REFERENCES pr_conversion_groups(tenant_id,creation_key),
          FOREIGN KEY(tenant_id,command_id) REFERENCES pr_conversion_transport(tenant_id,command_id));
        CREATE INDEX pr_plan_allocation_lookup ON pr_slots(tenant_id,(natural_key->'sourceAllocationRef')) WHERE source_kind='PLAN';
        -- 只解析外部选择的检索字段，坏字节不能使同一基地的全部搜索或前滚失败。
        CREATE FUNCTION pr_selection_document(data bytea) RETURNS jsonb
          LANGUAGE plpgsql IMMUTABLE STRICT SET search_path=pg_catalog,pg_temp AS $fn$
          BEGIN
            RETURN convert_from(data,'UTF8')::jsonb;
          EXCEPTION WHEN data_exception THEN RETURN NULL;
          END $fn$;
        REVOKE ALL ON FUNCTION pr_selection_document(bytea) FROM PUBLIC;
        CREATE INDEX pr_selection_request ON cp6_po_v1.evidence(tenant_id,site,
          (pr_selection_document(body)->>'prId'),source_key,generation DESC) WHERE kind='PR_COMMERCIAL_SELECTION';
        DO $acl$
        DECLARE tab text; target record; rec record;
        BEGIN
          FOR target IN SELECT DISTINCT r.rolname FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
            JOIN pg_roles r ON r.oid=a.grantee WHERE c.oid='cp6_po_v1.evidence'::regclass
            AND a.privilege_type IN ('SELECT','INSERT') AND a.grantee<>c.relowner AND NOT r.rolsuper AND r.rolname !~ '^pg_'
          LOOP
            EXECUTE format('GRANT EXECUTE ON FUNCTION pr_selection_document(bytea) TO %I',target.rolname);
          END LOOP;
          FOREACH tab IN ARRAY ARRAY['pr_conversion_batches','pr_conversion_groups','pr_conversion_allocations',
            'pr_conversion_transport','pr_conversion_versions','pr_conversion_inbox'] LOOP
            IF tab NOT IN ('pr_conversion_groups','pr_conversion_allocations') THEN
              EXECUTE format('CREATE TRIGGER immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON %I
                FOR EACH STATEMENT EXECUTE FUNCTION cp6_main_owner_v1.immutable()',tab);
            END IF;
            FOR rec IN SELECT DISTINCT a.grantee,r.rolname FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
              LEFT JOIN pg_roles r ON r.oid=a.grantee WHERE c.relnamespace='cp6_main_owner_v1'::regnamespace
                AND c.relname=tab AND a.grantee<>c.relowner
            LOOP
              EXECUTE format('REVOKE ALL ON %I FROM %s',tab,CASE WHEN rec.grantee=0 THEN 'PUBLIC' ELSE quote_ident(rec.rolname) END);
            END LOOP;
            FOR target IN
              WITH required(rel) AS (VALUES ('pr_conversion_previews'::regclass),('pr_conversion_control'),
                ('pr_claims'),('pr_changes'),('operations'),('cp6_po_v1.preparations'),('cp6_po_v1.commands'),
                ('cp6_po_v1.orders'),('cp6_po_v1.portions'),('cp6_po_v1.events'),('cp6_po_v1.evidence_readers')),
              direct AS (SELECT c.oid,a.grantee,a.privilege_type FROM required q JOIN pg_class c ON c.oid=q.rel
                CROSS JOIN LATERAL aclexplode(c.relacl) a WHERE a.grantee<>c.relowner)
              SELECT r.rolname,count(*) FILTER(WHERE privilege_type='INSERT' AND d.oid IN
                ('pr_conversion_previews'::regclass,'pr_changes'::regclass,'operations'::regclass,'pr_claims'::regclass))=4 AS writer
              FROM direct d JOIN pg_roles r ON r.oid=d.grantee WHERE NOT r.rolsuper AND r.rolname !~ '^pg_'
              GROUP BY r.rolname HAVING count(DISTINCT d.oid) FILTER(WHERE privilege_type='SELECT')=(SELECT count(*) FROM required)
            LOOP
              EXECUTE format('GRANT %s ON %I TO %I',CASE WHEN target.writer THEN 'SELECT,INSERT' ELSE 'SELECT' END,tab,target.rolname);
              IF target.writer AND tab='pr_conversion_groups' THEN
                EXECUTE format('GRANT UPDATE(version,preparation_id,creation_key) ON %I TO %I',tab,target.rolname);
              ELSIF target.writer AND tab='pr_conversion_allocations' THEN
                EXECUTE format('GRANT UPDATE(active) ON %I TO %I',tab,target.rolname);
              END IF;
            END LOOP;
          END LOOP;
        END $acl$;
        """);

    protected override void Down(MigrationBuilder migration) =>
        throw new NotSupportedException("转单批次、绑定和创建原件只允许前滚。");
}
