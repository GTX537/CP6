using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261203070000_QualityFinalGateV1")]
public sealed class QualityFinalGateV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE INDEX qap_order_recovery ON cp6_quality_policy_v1.inspection_adoptions
            (tenant_id,environment_id,mode,work_order_id,adoption_id);
        CREATE TABLE cp6_quality_policy_v1.family_cuts (
            tenant_id uuid NOT NULL, environment_id uuid NOT NULL, mode text NOT NULL CHECK(mode IN ('DEMO','REAL')),
            domain_owner text NOT NULL, domain_id uuid NOT NULL, stage text NOT NULL,
            revision bigint NOT NULL CHECK(revision>0), previous bigint GENERATED ALWAYS AS (nullif(revision-1,0)) STORED,
            actor_id uuid NOT NULL, signer text NOT NULL, request_key text NOT NULL, input_digest text NOT NULL,
            authority_body bytea NOT NULL, body bytea NOT NULL, digest text NOT NULL CHECK(digest=encode(sha256(body),'hex')),
            PRIMARY KEY(tenant_id,environment_id,mode,domain_owner,domain_id,stage,revision),
            UNIQUE(tenant_id,environment_id,mode,domain_owner,domain_id,stage,revision,digest),
            UNIQUE(tenant_id,environment_id,mode,signer,request_key),
            FOREIGN KEY(tenant_id,environment_id,mode,domain_owner,domain_id,stage,previous)
              REFERENCES cp6_quality_policy_v1.family_cuts);
        CREATE TABLE cp6_quality_policy_v1.family_outbox (
            tenant_id uuid NOT NULL, environment_id uuid NOT NULL, mode text NOT NULL, domain_owner text NOT NULL,
            domain_id uuid NOT NULL, stage text NOT NULL, revision bigint NOT NULL, cut_digest text NOT NULL,
            PRIMARY KEY(tenant_id,environment_id,mode,domain_owner,domain_id,stage,revision),
            FOREIGN KEY(tenant_id,environment_id,mode,domain_owner,domain_id,stage,revision,cut_digest)
              REFERENCES cp6_quality_policy_v1.family_cuts(tenant_id,environment_id,mode,domain_owner,domain_id,stage,revision,digest));
        CREATE TABLE cp6_quality_policy_v1.effect_uses (
            tenant_id uuid NOT NULL, environment_id uuid NOT NULL, mode text NOT NULL,
            use_key text NOT NULL, source_scope text NOT NULL, actor_id uuid NOT NULL, domain_owner text NOT NULL, domain_id uuid NOT NULL, stage text NOT NULL,
            directory_revision bigint NOT NULL, resolution_digest text NOT NULL, guard_digest text NOT NULL,
            body bytea NOT NULL, digest text NOT NULL CHECK(digest=encode(sha256(body),'hex')),
            PRIMARY KEY(tenant_id,environment_id,mode,use_key),
            FOREIGN KEY(tenant_id,environment_id,mode,domain_owner,domain_id,stage,directory_revision)
              REFERENCES cp6_quality_policy_v1.family_cuts);
        CREATE INDEX qap_use_source_recovery ON cp6_quality_policy_v1.effect_uses
            (tenant_id,environment_id,mode,source_scope,use_key);
        CREATE TABLE cp6_quality_policy_v1.task_contexts (
            tenant_id uuid NOT NULL, environment_id uuid NOT NULL, mode text NOT NULL, digest text NOT NULL,
            domain_owner text NOT NULL, domain_id uuid NOT NULL, stage text NOT NULL, directory_revision bigint NOT NULL,
            body bytea NOT NULL CHECK(digest=encode(sha256(body),'hex')),
            PRIMARY KEY(tenant_id,environment_id,mode,digest),
            FOREIGN KEY(tenant_id,environment_id,mode,domain_owner,domain_id,stage,directory_revision)
              REFERENCES cp6_quality_policy_v1.family_cuts);
        ALTER TABLE cp6_quality_policy_v1.effect_uses ADD FOREIGN KEY(tenant_id,environment_id,mode,resolution_digest)
          REFERENCES cp6_quality_policy_v1.task_contexts;
        -- 源 Owner 在当前原件上追加映射。停用可保留历史，重新启用时必须继续提供映射。
        CREATE FUNCTION cp6_quality_policy_v1.check_mapping_successor() RETURNS trigger
          LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $$
        DECLARE last_revision bigint; map jsonb; prior_map jsonb;
        BEGIN
          map := nullif(convert_from(NEW.body,'UTF8')::jsonb->'effectMapping','null'::jsonb);
          SELECT s.revision INTO last_revision FROM cp6_quality_policy_v1.inspection_sources s
            WHERE (s.tenant_id,s.environment_id,s.mode,s.work_order_id) =
              (NEW.tenant_id,NEW.environment_id,NEW.mode,NEW.work_order_id) ORDER BY s.revision DESC LIMIT 1;
          SELECT m INTO prior_map FROM cp6_quality_policy_v1.inspection_sources s
            CROSS JOIN LATERAL (SELECT nullif(convert_from(s.body,'UTF8')::jsonb->'effectMapping','null'::jsonb) m) x
            WHERE (s.tenant_id,s.environment_id,s.mode,s.work_order_id) =
              (NEW.tenant_id,NEW.environment_id,NEW.mode,NEW.work_order_id) AND m IS NOT NULL ORDER BY s.revision DESC LIMIT 1;
          IF map IS NULL AND prior_map IS NULL THEN RETURN NEW; END IF;
          IF NEW.revision<>coalesce(last_revision,0)+1 OR (NEW.active AND map IS NULL) OR
             (map IS NOT NULL AND (jsonb_typeof(map)<>'object' OR map->>'revision' IS NULL OR
               (prior_map IS NULL AND (map->>'revision')::bigint<>1) OR
               (prior_map IS NOT NULL AND map<>prior_map AND
                 (map->>'revision')::bigint<>(prior_map->>'revision')::bigint+1))) THEN
            RAISE EXCEPTION 'QAP_MAPPING_SUCCESSOR_REQUIRED' USING ERRCODE='23514';
          END IF;
          RETURN NEW;
        END $$;
        REVOKE ALL ON FUNCTION cp6_quality_policy_v1.check_mapping_successor() FROM PUBLIC;
        CREATE TRIGGER qap_mapping_successor BEFORE INSERT ON cp6_quality_policy_v1.inspection_sources
          FOR EACH ROW EXECUTE FUNCTION cp6_quality_policy_v1.check_mapping_successor();
        -- 持有旧采用原件权限的直接角色才获得相应操作。先清除默认 ACL，再按来源逐项授权。
        DO $$
        DECLARE n text; r record;
        BEGIN
          FOR r IN SELECT DISTINCT p.rolname FROM pg_catalog.pg_proc f CROSS JOIN LATERAL pg_catalog.aclexplode(f.proacl) a
            JOIN pg_catalog.pg_roles p ON p.oid=a.grantee WHERE f.oid='cp6_quality_policy_v1.check_mapping_successor()'::regprocedure
            AND a.grantee<>f.proowner LOOP
            EXECUTE format('REVOKE ALL ON FUNCTION cp6_quality_policy_v1.check_mapping_successor() FROM %I',r.rolname);
          END LOOP;
          FOREACH n IN ARRAY ARRAY['family_cuts','family_outbox','task_contexts','effect_uses'] LOOP
            EXECUTE format('CREATE TRIGGER qap_immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_quality_policy_v1.%I
                 FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable()',n);
            EXECUTE format('REVOKE ALL ON cp6_quality_policy_v1.%I FROM PUBLIC',n);
            FOR r IN SELECT DISTINCT p.rolname FROM pg_catalog.pg_class c
              CROSS JOIN LATERAL pg_catalog.aclexplode(c.relacl) a JOIN pg_catalog.pg_roles p ON p.oid=a.grantee
              WHERE c.relnamespace='cp6_quality_policy_v1'::regnamespace AND c.relname=n AND a.grantee<>c.relowner LOOP
                EXECUTE format('REVOKE ALL ON cp6_quality_policy_v1.%I FROM %I',n,r.rolname);
            END LOOP;
            FOR r IN SELECT p.rolname,a.privilege_type FROM pg_catalog.pg_class c
              CROSS JOIN LATERAL pg_catalog.aclexplode(c.relacl) a JOIN pg_catalog.pg_roles p ON p.oid=a.grantee
              WHERE c.oid='cp6_quality_policy_v1.inspection_adoptions'::regclass AND a.grantee<>c.relowner
                AND a.privilege_type IN ('SELECT','INSERT') LOOP
                EXECUTE format('GRANT %s ON cp6_quality_policy_v1.%I TO %I',r.privilege_type,n,r.rolname);
            END LOOP;
          END LOOP;
        END $$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("任务族历史和最终质量用途须保留，只支持前滚。");
}
