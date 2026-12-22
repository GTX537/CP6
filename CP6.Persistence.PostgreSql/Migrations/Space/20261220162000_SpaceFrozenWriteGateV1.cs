using CP6.Space.Infrastructure;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Space;

[DbContext(typeof(SpaceContext)), Migration("20261220162000_SpaceFrozenWriteGateV1")]
public sealed class SpaceFrozenWriteGateV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE SCHEMA cp6_space_gate_v1;
            CREATE TABLE cp6_space_gate_v1.heads(
                tenant_id uuid NOT NULL, version_id uuid NOT NULL, revision bigint NOT NULL CHECK(revision>0),
                binding_id uuid, writer_xact xid8, lock_xact xid8,
                PRIMARY KEY(tenant_id,version_id));
            CREATE TABLE cp6_space_gate_v1.bindings(
                tenant_id uuid NOT NULL, version_id uuid NOT NULL, model_id uuid NOT NULL, site_id uuid NOT NULL,
                binding_id uuid NOT NULL, operation_id uuid NOT NULL, gate_revision bigint NOT NULL,
                content_revision bigint NOT NULL, content_hash text NOT NULL, validated_hash text NOT NULL,
                rules text NOT NULL, capability_hash text NOT NULL, previous_current uuid,
                publication_id uuid NOT NULL, publication_version bigint NOT NULL CHECK(publication_version>0),
                target_ids uuid[] NOT NULL CHECK(cardinality(target_ids)>0), manifest_digest text NOT NULL,
                recorded_xact xid8 NOT NULL DEFAULT pg_current_xact_id(),
                PRIMARY KEY(tenant_id,version_id), UNIQUE(tenant_id,binding_id), UNIQUE(tenant_id,operation_id),
                UNIQUE(tenant_id,publication_id,publication_version),
                CHECK(content_hash=validated_hash AND content_hash ~ '^[0-9a-f]{64}$' AND manifest_digest ~ '^[0-9a-f]{64}$'),
                FOREIGN KEY(tenant_id,model_id,version_id) REFERENCES public."Space_ModelVersion"("TenantId","ModelId","Id"));
            CREATE TABLE cp6_space_gate_v1.job_inputs(
                tenant_id uuid NOT NULL, job_id uuid NOT NULL, version_id uuid NOT NULL, gate_revision bigint NOT NULL,
                actor_id uuid NOT NULL, input_hash text NOT NULL, subject_id uuid NOT NULL, job_type smallint NOT NULL,
                PRIMARY KEY(tenant_id,job_id));
            CREATE INDEX ON cp6_space_gate_v1.job_inputs(tenant_id,version_id);
            INSERT INTO cp6_space_gate_v1.heads(tenant_id,version_id,revision)
                SELECT "TenantId","Id",1 FROM public."Space_ModelVersion";

            -- 只在本事务第一次接触该版本时取根。保存点回滚同时撤销标记和实锁。
            CREATE FUNCTION cp6_space_gate_v1.hold(t uuid,v uuid,mutating boolean) RETURNS bigint
            LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $fn$
            DECLARE h cp6_space_gate_v1.heads; x xid8 := pg_current_xact_id();
            BEGIN
              SELECT * INTO h FROM cp6_space_gate_v1.heads
                WHERE tenant_id=t AND version_id=v AND lock_xact=x;
              IF NOT FOUND THEN
                UPDATE cp6_space_gate_v1.heads SET lock_xact=x
                  WHERE tenant_id=t AND version_id=v RETURNING * INTO h;
                IF NOT FOUND THEN
                  RAISE EXCEPTION 'SPACE_WRITE_GATE_UNAVAILABLE' USING ERRCODE='23514';
                END IF;
              END IF;
              IF h.binding_id IS NOT NULL THEN
                RAISE EXCEPTION 'SOURCE_VERSION_FROZEN' USING ERRCODE='23514';
              END IF;
              IF mutating AND h.writer_xact IS DISTINCT FROM x THEN
                UPDATE cp6_space_gate_v1.heads SET revision=revision+1, writer_xact=x
                  WHERE tenant_id=t AND version_id=v RETURNING * INTO h;
              END IF;
              RETURN h.revision;
            END $fn$;

            CREATE FUNCTION cp6_space_gate_v1.design_guard() RETURNS trigger
            LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $fn$
            DECLARE r jsonb; t uuid; v uuid;
            BEGIN
              IF TG_TABLE_NAME='Space_ModelVersion' AND TG_OP='INSERT' THEN
                INSERT INTO cp6_space_gate_v1.heads(tenant_id,version_id,revision,writer_xact,lock_xact)
                  VALUES(NEW."TenantId",NEW."Id",1,pg_current_xact_id(),pg_current_xact_id());
                RETURN NEW;
              END IF;
              FOR r IN SELECT DISTINCT j FROM (VALUES
                (CASE WHEN TG_OP<>'INSERT' THEN to_jsonb(OLD) END),
                (CASE WHEN TG_OP<>'DELETE' THEN to_jsonb(NEW) END)) AS rows(j) WHERE j IS NOT NULL
              LOOP
                t := (r->>'TenantId')::uuid;
                IF TG_ARGV[0]='RunId' THEN
                  SELECT "ModelVersionId" INTO STRICT v FROM public."Space_GenerationRun"
                    WHERE "TenantId"=t AND "Id"=(r->>'RunId')::uuid;
                ELSE
                  v := (r->>TG_ARGV[0])::uuid;
                END IF;
                -- 未绑定的反向目录不写版本。缺必填版本的新增行仍由原仓库门和非空约束拒绝。
                IF v IS NULL AND (TG_TABLE_NAME='Space_WmsAdoption' OR TG_OP='INSERT') THEN CONTINUE; END IF;
                PERFORM cp6_space_gate_v1.hold(t,v,TG_ARGV[1]='content');
              END LOOP;
              RETURN CASE WHEN TG_OP='DELETE' THEN OLD ELSE NEW END;
            END $fn$;
            CREATE TRIGGER frozen_design BEFORE INSERT OR UPDATE OR DELETE ON public."Space_ModelVersion"
              FOR EACH ROW EXECUTE FUNCTION cp6_space_gate_v1.design_guard('Id','content');
            DO $install$
            DECLARE n text;
            BEGIN
              FOREACH n IN ARRAY ARRAY['FloorRevision','ZoneRevision','AisleRevision','RackRevision','RackLevelRevision',
                 'LocationRevision','LocationExternalBinding','DesignAttribute','ElementRevision','ElementAttribute',
                 'ElementCommandBatch','ElementCommandRecord','ModelSource','UnderlayCalibration','WmsAdoption'] LOOP
                EXECUTE format('CREATE TRIGGER frozen_design BEFORE INSERT OR UPDATE OR DELETE ON public.%I
                  FOR EACH ROW EXECUTE FUNCTION cp6_space_gate_v1.design_guard(''ModelVersionId'',''content'')','Space_'||n);
              END LOOP;
              FOREACH n IN ARRAY ARRAY['GenerationRun','GenerationProposal','GenerationStagingElement','CadParsePreparation'] LOOP
                EXECUTE format('CREATE TRIGGER frozen_design BEFORE INSERT OR UPDATE OR DELETE ON public.%I
                  FOR EACH ROW EXECUTE FUNCTION cp6_space_gate_v1.design_guard(''ModelVersionId'',''intent'')','Space_'||n);
              END LOOP;
              FOREACH n IN ARRAY ARRAY['GenerationLockedFact','ProposalDecision'] LOOP
                EXECUTE format('CREATE TRIGGER frozen_design BEFORE INSERT OR UPDATE OR DELETE ON public.%I
                  FOR EACH ROW EXECUTE FUNCTION cp6_space_gate_v1.design_guard(''RunId'',''intent'')','Space_'||n);
              END LOOP;
            END $install$;

            -- 只绑定实际可能写设计的作业。文件扫描、独立制品和领取心跳没有设计写权。
            CREATE FUNCTION cp6_space_gate_v1.job_version(t uuid,k smallint,s smallint,id uuid) RETURNS uuid
            LANGUAGE sql STABLE SET search_path=pg_catalog AS $fn$
              SELECT CASE
                WHEN s=1 AND k IN(1,2,3,4,6,13,14) THEN
                  (SELECT "ModelVersionId" FROM public."Space_ModelSource" WHERE "TenantId"=t AND "Id"=id)
                WHEN s=2 AND k IN(4,5,6,9,13,14,15) THEN id
                WHEN s=4 AND k IN(6,10) THEN
                  (SELECT "ModelVersionId" FROM public."Space_GenerationRun" WHERE "TenantId"=t AND "Id"=id)
              END
            $fn$;
            INSERT INTO cp6_space_gate_v1.job_inputs
              SELECT j."TenantId",j."Id",h.version_id,h.revision,j."RequestedBy",j."InputHash",j."SubjectId",j."JobType"
              FROM public."Space_Job" j JOIN cp6_space_gate_v1.heads h ON h.tenant_id=j."TenantId"
                AND h.version_id=cp6_space_gate_v1.job_version(j."TenantId",j."JobType",j."SubjectType",j."SubjectId");
            CREATE FUNCTION cp6_space_gate_v1.queue_guard() RETURNS trigger
            LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $fn$
            DECLARE v uuid; g bigint;
            BEGIN
              IF TG_OP='UPDATE' AND NOT (OLD."Status" IN (3,4,5) AND NEW."Status"=0) THEN RETURN NEW; END IF;
              v:=cp6_space_gate_v1.job_version(NEW."TenantId",NEW."JobType",NEW."SubjectType",NEW."SubjectId");
              IF v IS NULL THEN RETURN NEW; END IF;
              g:=cp6_space_gate_v1.hold(NEW."TenantId",v,false);
              INSERT INTO cp6_space_gate_v1.job_inputs VALUES
                (NEW."TenantId",NEW."Id",v,g,NEW."RequestedBy",NEW."InputHash",NEW."SubjectId",NEW."JobType")
                ON CONFLICT DO NOTHING;
              RETURN NEW;
            END $fn$;
            -- 作业和来源配置可以在同一次保存中以任一顺序落库。固定该事务最终的版本门修订。
            CREATE CONSTRAINT TRIGGER frozen_queue AFTER INSERT OR UPDATE OF "Status" ON public."Space_Job"
              DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION cp6_space_gate_v1.queue_guard();

            CREATE FUNCTION cp6_space_gate_v1.immutable() RETURNS trigger LANGUAGE plpgsql SET search_path=pg_catalog AS $fn$
            BEGIN
              RAISE EXCEPTION 'SOURCE_VERSION_FROZEN' USING ERRCODE='23514';
            END $fn$;
            CREATE TRIGGER frozen_root BEFORE DELETE OR TRUNCATE ON cp6_space_gate_v1.heads
              FOR EACH STATEMENT EXECUTE FUNCTION cp6_space_gate_v1.immutable();
            CREATE TRIGGER frozen_revision BEFORE UPDATE OF tenant_id,version_id,binding_id,revision ON cp6_space_gate_v1.heads
              FOR EACH ROW WHEN (OLD.binding_id IS NOT NULL) EXECUTE FUNCTION cp6_space_gate_v1.immutable();
            CREATE TRIGGER frozen_permanent BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_space_gate_v1.bindings
              FOR EACH STATEMENT EXECUTE FUNCTION cp6_space_gate_v1.immutable();
            CREATE TRIGGER frozen_job_input BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_space_gate_v1.job_inputs
              FOR EACH STATEMENT EXECUTE FUNCTION cp6_space_gate_v1.immutable();
            """);
        migrationBuilder.Sql("""
            CREATE FUNCTION cp6_space_gate_v1.seal() RETURNS trigger
            LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $fn$
            BEGIN
              NEW.recorded_xact:=pg_current_xact_id();
              UPDATE cp6_space_gate_v1.heads SET binding_id=NEW.binding_id,revision=NEW.gate_revision
                WHERE tenant_id=NEW.tenant_id AND version_id=NEW.version_id AND binding_id IS NULL
                  AND revision=NEW.gate_revision-1 AND writer_xact IS DISTINCT FROM NEW.recorded_xact;
              IF NOT FOUND THEN RAISE EXCEPTION 'SPACE_GATE_STALE' USING ERRCODE='23514'; END IF;
              RETURN NEW;
            END $fn$;
            CREATE TRIGGER frozen_seal BEFORE INSERT ON cp6_space_gate_v1.bindings
              FOR EACH ROW EXECUTE FUNCTION cp6_space_gate_v1.seal();

            -- 旧入口没有版本参数，必须经物理父级定位。移动同时核旧、新归属，不能仅用新楼层。
            CREATE FUNCTION cp6_space_gate_v1.legacy_guard() RETURNS trigger
            LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $fn$
            DECLARE r jsonb; t uuid; v uuid; site uuid; floor_id uuid; rack_id uuid; zone_id uuid;
            BEGIN
              FOR r IN SELECT DISTINCT j FROM (VALUES
                (CASE WHEN TG_OP<>'INSERT' THEN to_jsonb(OLD) END),
                (CASE WHEN TG_OP<>'DELETE' THEN to_jsonb(NEW) END)) AS rows(j) WHERE j IS NOT NULL
              LOOP
                t:=(r->>'TenantId')::uuid;
                site:=CASE WHEN TG_TABLE_NAME='Space_Site' THEN (r->>'Id')::uuid ELSE (r->>'SiteId')::uuid END;
                floor_id:=(r->>'FloorId')::uuid;
                rack_id:=(r->>'RackId')::uuid;
                zone_id:=(r->>'ZoneId')::uuid;
                FOR v IN
                  WITH floors AS (
                    SELECT floor_id AS id
                    UNION SELECT "FloorId" FROM public."Space_Rack" WHERE "TenantId"=t AND "Id"=rack_id
                    UNION SELECT "FloorId" FROM public."Space_Zone" WHERE "TenantId"=t AND "Id"=zone_id
                  ), sites AS (
                    SELECT site AS id
                    UNION SELECT "SiteId" FROM public."Space_Floor" WHERE "TenantId"=t AND "Id" IN (SELECT id FROM floors)
                  )
                  SELECT h.version_id FROM public."Space_Model" m
                    JOIN public."Space_ModelVersion" d ON d."TenantId"=t AND d."ModelId"=m."Id"
                    JOIN cp6_space_gate_v1.heads h ON h.tenant_id=t AND h.version_id=d."Id"
                    WHERE m."TenantId"=t AND m."SiteId" IN (SELECT id FROM sites)
                      AND (d."Id"=m."ActiveDraftVersionId" OR h.binding_id IS NOT NULL OR d."Status"=2 AND d."Purpose"=0)
                    ORDER BY h.version_id
                LOOP
                  PERFORM cp6_space_gate_v1.hold(t,v,true);
                END LOOP;
              END LOOP;
              RETURN CASE WHEN TG_OP='DELETE' THEN OLD ELSE NEW END;
            END $fn$;
            """);
        migrationBuilder.Sql(Legacy);
        migrationBuilder.Sql(Grants);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("设计冻结原件只能前滚。");

    internal const string Legacy = """
        DO $install$
        DECLARE n text;
        BEGIN
          IF to_regclass('cp6_space_gate_v1.heads') IS NULL OR to_regclass('public."Space_Site"') IS NULL THEN RETURN; END IF;
          FOREACH n IN ARRAY ARRAY['Site','Floor','Zone','Rack','Location','Aisle','Marker','Connector','ConnectorStop'] LOOP
            IF EXISTS(SELECT FROM pg_trigger WHERE tgrelid=format('public.%I','Space_'||n)::regclass
              AND tgname='frozen_legacy' AND tgfoid='cp6_space_gate_v1.legacy_guard()'::regprocedure
              AND tgenabled IN ('O','A') AND tgtype=31 AND tgqual IS NULL AND tgattr=''::int2vector) THEN CONTINUE; END IF;
            EXECUTE format('CREATE TRIGGER frozen_legacy BEFORE INSERT OR UPDATE OR DELETE ON public.%I
              FOR EACH ROW EXECUTE FUNCTION cp6_space_gate_v1.legacy_guard()','Space_'||n);
          END LOOP;
        END $install$;
        """;

    internal const string Grants = """
        DO $acl$
        DECLARE r record; grantee_name text;
        BEGIN
          IF to_regclass('cp6_space_gate_v1.heads') IS NULL THEN RETURN; END IF;
          -- 排除默认权限的额外接收者。直接持有原表权限的角色才接收对应新权限。
          FOR r IN
            SELECT a.grantee FROM pg_namespace n, LATERAL aclexplode(n.nspacl) a
              WHERE n.nspname='cp6_space_gate_v1' AND a.grantee<>n.nspowner
            UNION SELECT a.grantee FROM pg_class c, LATERAL aclexplode(c.relacl) a
              WHERE c.relnamespace='cp6_space_gate_v1'::regnamespace AND a.grantee<>c.relowner
            UNION SELECT a.grantee FROM pg_proc p, LATERAL aclexplode(p.proacl) a
              WHERE p.pronamespace='cp6_space_gate_v1'::regnamespace AND a.grantee<>p.proowner
            UNION SELECT 0::oid
          LOOP
            grantee_name:=CASE WHEN r.grantee=0 THEN 'PUBLIC' ELSE quote_ident(pg_get_userbyid(r.grantee)) END;
            EXECUTE 'REVOKE ALL ON SCHEMA cp6_space_gate_v1 FROM '||grantee_name;
            EXECUTE 'REVOKE ALL ON ALL TABLES IN SCHEMA cp6_space_gate_v1 FROM '||grantee_name;
            EXECUTE 'REVOKE ALL ON ALL FUNCTIONS IN SCHEMA cp6_space_gate_v1 FROM '||grantee_name;
          END LOOP;
          FOR r IN
            SELECT a.grantee,
              bool_or(c.relname='Space_ModelVersion' AND a.privilege_type='SELECT') AS version_read,
              bool_or(c.relname='Space_ModelVersion' AND a.privilege_type='UPDATE') AS version_write,
              bool_or(c.relname='Space_Job' AND a.privilege_type='SELECT') AS job_read,
              bool_or(c.relname='operations' AND a.privilege_type='SELECT') AS original_read,
              bool_or(c.relname='operations' AND a.privilege_type='INSERT') AS original_write
            FROM pg_class c, LATERAL aclexplode(c.relacl) a
            WHERE c.oid IN ('public."Space_ModelVersion"'::regclass,'public."Space_Job"'::regclass,
                to_regclass('cp6_main_owner_v1.operations')) AND a.grantee NOT IN (0,c.relowner)
            GROUP BY a.grantee
          LOOP
            IF NOT r.version_read THEN CONTINUE; END IF;
            grantee_name:=quote_ident(pg_get_userbyid(r.grantee));
            EXECUTE 'GRANT USAGE ON SCHEMA cp6_space_gate_v1 TO '||grantee_name;
            EXECUTE 'GRANT SELECT ON cp6_space_gate_v1.heads TO '||grantee_name;
            IF r.job_read THEN EXECUTE 'GRANT SELECT ON cp6_space_gate_v1.job_inputs TO '||grantee_name; END IF;
            IF r.version_write THEN
              EXECUTE 'GRANT UPDATE(lock_xact) ON cp6_space_gate_v1.heads TO '||grantee_name;
            END IF;
            IF r.original_read AND EXISTS(SELECT FROM pg_namespace n,LATERAL aclexplode(n.nspacl) a
                WHERE n.nspname='cp6_main_owner_v1' AND a.grantee=r.grantee AND a.privilege_type='USAGE') THEN
              EXECUTE 'GRANT SELECT ON cp6_space_gate_v1.bindings TO '||grantee_name;
              IF r.original_write AND r.version_write THEN
                EXECUTE 'GRANT INSERT ON cp6_space_gate_v1.bindings TO '||grantee_name;
              END IF;
            END IF;
          END LOOP;
        END $acl$;
        """;
}
