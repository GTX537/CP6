using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261222190000_SpaceBinAdoptionFenceV1")]
public sealed class SpaceBinAdoptionFenceV1 : Migration
{
    protected override void Up(MigrationBuilder migration)
    {
        migration.Sql(Tables);
        migration.Sql(Guards);
        migration.Sql(Write);
        migration.Sql(Check);
        migration.Sql(Readiness());
        migration.Sql(Privileges);
    }

    protected override void Down(MigrationBuilder migration) =>
        throw new NotSupportedException("受管目录和原执行证据只允许前滚。");

    private const string Tables = """
        CREATE SCHEMA cp6_space_bin_v1;
        REVOKE ALL ON SCHEMA cp6_space_bin_v1 FROM PUBLIC;

        -- 正文仍由 Main 原件账保存。投影的签发权不随原件的普通追加权下放。
        CREATE TABLE cp6_space_bin_v1.sources(
          tenant_id uuid NOT NULL, execution_id uuid NOT NULL, canonical_id uuid NOT NULL,
          generation bigint NOT NULL CHECK(generation>0), warehouse_id uuid NOT NULL, actor_id uuid NOT NULL,
          digest text COLLATE "C" NOT NULL, controls jsonb NOT NULL, recorded_xact xid8 NOT NULL DEFAULT pg_current_xact_id(),
          PRIMARY KEY(tenant_id,execution_id), UNIQUE(tenant_id,canonical_id,generation),
          FOREIGN KEY(tenant_id,warehouse_id) REFERENCES cp6_warehouse_draft_v1.warehouses(tenant_id,id));
        CREATE TABLE cp6_space_bin_v1.protections(
          tenant_id uuid NOT NULL, warehouse_id uuid NOT NULL, epoch bigint NOT NULL CHECK(epoch>0),
          binding jsonb NOT NULL, protection jsonb NOT NULL, expires_at timestamptz NOT NULL,
          recorded_xact xid8 NOT NULL DEFAULT pg_current_xact_id(),
          PRIMARY KEY(tenant_id,warehouse_id,epoch,protection));
        CREATE TABLE cp6_space_bin_v1.batches(
          tenant_id uuid NOT NULL, execution_id uuid NOT NULL, actor_id uuid NOT NULL, digest text COLLATE "C" NOT NULL,
          writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(), PRIMARY KEY(tenant_id,execution_id),
          UNIQUE(writer_xid), FOREIGN KEY(tenant_id,execution_id) REFERENCES cp6_space_bin_v1.sources);
        CREATE TABLE cp6_space_bin_v1.anchors(
          tenant_id uuid NOT NULL, bin_id uuid PRIMARY KEY, warehouse_id uuid NOT NULL,
          warehouse bpchar COLLATE "cp6_ci_as_provider_v1" NOT NULL, code bpchar COLLATE "cp6_ci_as_provider_v1" NOT NULL,
          location_id uuid NOT NULL, UNIQUE(tenant_id,warehouse,code), UNIQUE(tenant_id,location_id),
          FOREIGN KEY(tenant_id,warehouse_id) REFERENCES cp6_warehouse_draft_v1.warehouses(tenant_id,id));
        CREATE TABLE cp6_space_bin_v1.members(
          tenant_id uuid NOT NULL, execution_id uuid NOT NULL, ordinal integer NOT NULL, operation_id uuid NOT NULL,
          bin_id uuid NOT NULL REFERENCES cp6_space_bin_v1.anchors, action text NOT NULL CHECK(action IN ('INSERT','UPDATE','CHECK')),
          previous jsonb, actual jsonb NOT NULL, result jsonb NOT NULL, native jsonb NOT NULL,
          PRIMARY KEY(tenant_id,execution_id,ordinal), UNIQUE(tenant_id,execution_id,bin_id),
          UNIQUE(tenant_id,operation_id), FOREIGN KEY(tenant_id,execution_id) REFERENCES cp6_space_bin_v1.batches);
        -- 待消费记录只在受限函数内短暂存在，触发器原子删除。回滚到保存点不保留写权。
        CREATE TABLE cp6_space_bin_v1.permits(
          tenant_id uuid NOT NULL, execution_id uuid NOT NULL, bin_id uuid NOT NULL, action text NOT NULL,
          previous jsonb, expected jsonb NOT NULL, writer_xid xid8 PRIMARY KEY DEFAULT pg_current_xact_id(),
          FOREIGN KEY(tenant_id,execution_id) REFERENCES cp6_space_bin_v1.batches);

        DO $body$ DECLARE rel text; BEGIN
          FOREACH rel IN ARRAY ARRAY['sources','protections','batches','anchors','members'] LOOP
            EXECUTE format('CREATE TRIGGER space_bin_immutable BEFORE UPDATE OR DELETE OR TRUNCATE
              ON cp6_space_bin_v1.%I FOR EACH STATEMENT EXECUTE FUNCTION cp6_main_owner_v1.immutable()',rel);
          END LOOP;
        END $body$;

        CREATE VIEW cp6_space_bin_v1.quarantine AS
          SELECT a.tenant_id,a.bin_id,EXISTS(
            SELECT FROM cp6_space_bin_v1.members m
            JOIN public."T_WmsBin" b ON b."TenantId"=m.tenant_id AND b."Id"=m.bin_id AND to_jsonb(b)=m.actual
            JOIN public."Space_Location" s ON s."TenantId"=m.tenant_id AND s."Id"=m.bin_id
            WHERE m.tenant_id=a.tenant_id AND m.bin_id=a.bin_id AND NOT b."IsDeleted" AND NOT b."IsActive"
              AND b."WarehouseCd"=a.warehouse AND b."LocationCode"=a.code AND s."Version"=b."Version"
              AND s."LocationCode"=b."LocationCode") AS proven
          FROM cp6_space_bin_v1.anchors a;

        CREATE FUNCTION cp6_space_bin_v1.control_snapshot(t uuid, w uuid) RETURNS jsonb
        LANGUAGE sql STABLE SET search_path=pg_catalog,pg_temp AS $$
          SELECT jsonb_build_array(to_jsonb(d),to_jsonb(n),to_jsonb(f),(
            SELECT to_jsonb(g) FROM cp6_wms_ctrl_v3.gates g WHERE g.tenant_id=t AND g.warehouse=d.code
            ORDER BY g.sequence DESC LIMIT 1))
          FROM cp6_warehouse_draft_v1.warehouses d JOIN public."T_Warehouse" n ON n."Id"=d.id AND n."TenantId"=t
          LEFT JOIN public."T_WmsFeatureFlag" f ON f."TenantId"=t AND f."WarehouseCd"=n."WarehouseCd" AND NOT f."IsDeleted"
          WHERE d.tenant_id=t AND d.id=w AND d.lifecycle='DRAFT' AND NOT n."IsDeleted" AND n."WarehouseCd"=d.code::bpchar
        $$;

        CREATE FUNCTION cp6_space_bin_v1.current_source(t uuid, e uuid, actor uuid, fingerprint text) RETURNS jsonb
        LANGUAGE sql STABLE SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $$
          SELECT payload.body FROM cp6_space_bin_v1.sources x
          JOIN cp6_main_owner_v1.operations o ON o.tenant_id=t AND o.operation_id=e
            AND o.owner='Main.Wms.SpaceBin.Evidence.v1' AND o.contract='SPACE-BIN-EVIDENCE/1'
            AND o.actor_id=actor AND o.state='COMMITTED' AND o.input_sha256=x.digest
            AND encode(sha256(o.input_bytes),'hex')=x.digest
          CROSS JOIN LATERAL (SELECT convert_from(o.input_bytes,'UTF8')::jsonb AS body) payload
          JOIN cp6_space_bin_v1.protections g ON g.tenant_id=t AND g.warehouse_id=x.warehouse_id
            AND g.epoch=(payload.body->>'Epoch')::bigint AND g.binding=payload.body->'WriterBinding' AND g.protection=payload.body->'Protection'
          WHERE x.tenant_id=t AND x.execution_id=e AND x.actor_id=actor AND x.digest=fingerprint
            AND x.recorded_xact IS DISTINCT FROM pg_current_xact_id_if_assigned()
            AND g.recorded_xact IS DISTINCT FROM pg_current_xact_id_if_assigned()
            AND pg_visible_in_snapshot(x.recorded_xact,pg_current_snapshot())
            AND pg_visible_in_snapshot(g.recorded_xact,pg_current_snapshot()) AND g.expires_at>clock_timestamp()
            AND payload.body @> jsonb_build_object('TenantId',t,'ExecutionId',e,'ActorId',actor,'CanonicalId',x.canonical_id,
              'Generation',x.generation,'Capability','Main.Wms.SpaceBin.DraftWarehouse.v1')
            AND payload.body#>>'{Cut,WarehouseId}'=x.warehouse_id::text AND payload.body->>'WarehouseCode'=x.controls#>>'{0,code}'
            AND x.controls=cp6_space_bin_v1.control_snapshot(t,x.warehouse_id)
            AND NOT EXISTS(SELECT FROM cp6_space_bin_v1.sources later WHERE later.tenant_id=t
              AND later.canonical_id=x.canonical_id AND later.generation>x.generation)
            AND NOT EXISTS(SELECT FROM cp6_space_bin_v1.protections newer WHERE newer.tenant_id=t
              AND newer.warehouse_id=x.warehouse_id AND (newer.epoch>g.epoch OR newer.epoch=g.epoch AND newer.binding<>g.binding))
            AND EXISTS(SELECT FROM cp6_wms_space_target_v1.prechecks p
              JOIN cp6_wms_space_target_v1.definitions d USING(tenant_id,target_id,revision)
              JOIN cp6_main_owner_v1.operations j ON j.tenant_id=t AND j.operation_id=p.operation_id
                AND j.owner='Main.Wms.SpaceTargetDefinition.v1' AND j.contract='WMS-SPACE-TARGET/1'
                AND j.state='COMMITTED' AND convert_from(j.result_bytes,'UTF8')::jsonb->'Precheck'=payload.body->'Cut'
              WHERE p.tenant_id=t AND p.operation_id=(payload.body#>>'{Cut,OperationId}')::uuid AND d.warehouse_id=x.warehouse_id
                AND p.recorded_xact IS DISTINCT FROM pg_current_xact_id_if_assigned()
                AND d.recorded_xact IS DISTINCT FROM pg_current_xact_id_if_assigned()
                AND convert_from(p.body,'UTF8')::jsonb=payload.body->'Cut' AND d.digest=payload.body#>>'{Cut,Definition,Digest}'
                AND NOT EXISTS(SELECT FROM cp6_wms_space_target_v1.definitions newer
                  WHERE newer.tenant_id=t AND newer.target_id=p.target_id AND newer.revision>p.revision))
        $$;

        CREATE FUNCTION cp6_space_bin_v1.native_snapshot(t uuid, l uuid) RETURNS jsonb
        LANGUAGE sql STABLE SET search_path=pg_catalog,pg_temp AS $$
          SELECT jsonb_build_array(to_jsonb(n),to_jsonb(d),to_jsonb(c),to_jsonb(parent))
          FROM public."T_Location" n
          LEFT JOIN cp6_location_draft_v1.locations d ON d.tenant_id=t AND d.id=n."Id"
          LEFT JOIN cp6_location_control_v1.controls c ON c.tenant_id=t AND c.location_id=n."Id"
          LEFT JOIN public."T_Location" parent ON parent."TenantId"=t AND parent."Id"=d.parent_id
          WHERE n."TenantId"=t AND n."Id"=l AND NOT n."IsDeleted"
        $$;
        """;

    private const string Guards = """
        -- 此触发器以调用者身份运行，只有专用写入函数的实际执行身份才能读取私有待消费行。
        CREATE FUNCTION cp6_space_bin_v1.use_guard() RETURNS trigger
        LANGUAGE plpgsql SET search_path=pg_catalog,pg_temp AS $$
        BEGIN
          IF TG_RELID<>'public."T_WmsBin"'::regclass OR TG_NARGS<>1 OR TG_ARGV[0]<>'WarehouseCd'
             OR TG_OP NOT IN ('INSERT','UPDATE') THEN
            RAISE EXCEPTION 'SPACE_BIN_TRIGGER_INVALID' USING ERRCODE='23514';
          END IF;
          IF NEW."WarehouseCd" IS NULL OR NEW."WarehouseCd"='' OR NOT EXISTS(
            SELECT FROM cp6_warehouse_draft_v1.warehouses d JOIN public."T_Warehouse" w ON w."Id"=d.id
            WHERE d.tenant_id=NEW."TenantId" AND w."WarehouseCd"=NEW."WarehouseCd") THEN RETURN NEW; END IF;
          IF current_user=(SELECT pg_get_userbyid(proowner) FROM pg_proc
              WHERE oid='cp6_space_bin_v1.apply(uuid,uuid,uuid,text)'::regprocedure)
              AND NOT NEW."IsActive" AND NOT NEW."IsDeleted" THEN
            DELETE FROM cp6_space_bin_v1.permits p USING cp6_space_bin_v1.batches b
            WHERE p.writer_xid=pg_current_xact_id() AND b.writer_xid=p.writer_xid
              AND (b.tenant_id,b.execution_id)=(p.tenant_id,p.execution_id)
              AND p.tenant_id=NEW."TenantId" AND p.bin_id=NEW."Id" AND p.action=TG_OP
              AND p.previous IS NOT DISTINCT FROM CASE WHEN TG_OP='UPDATE' THEN to_jsonb(OLD) END
              AND p.expected=to_jsonb(NEW)-'RowVersion' AND octet_length(NEW."RowVersion")=8;
            IF FOUND THEN RETURN NEW; END IF;
          END IF;
          RAISE EXCEPTION 'WAREHOUSE_NOT_ACTIVATED' USING ERRCODE='23514';
        END $$;

        CREATE FUNCTION cp6_space_bin_v1.protect() RETURNS trigger
        LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $$
        BEGIN
          IF TG_OP='TRUNCATE' THEN
            IF NOT EXISTS(SELECT FROM cp6_space_bin_v1.anchors) THEN RETURN NULL; END IF;
          ELSIF TG_OP='DELETE' THEN
            IF NOT EXISTS(SELECT FROM cp6_space_bin_v1.anchors WHERE bin_id=OLD."Id"
              OR (tenant_id,warehouse,code)=(OLD."TenantId",OLD."WarehouseCd",OLD."LocationCode")) THEN RETURN OLD; END IF;
          ELSE
            IF NOT EXISTS(SELECT FROM cp6_space_bin_v1.anchors a WHERE a.bin_id=NEW."Id"
              OR (a.tenant_id,a.warehouse,a.code)=(NEW."TenantId",NEW."WarehouseCd",NEW."LocationCode")
              OR TG_OP='UPDATE' AND (a.bin_id=OLD."Id"
                OR (a.tenant_id,a.warehouse,a.code)=(OLD."TenantId",OLD."WarehouseCd",OLD."LocationCode"))) THEN RETURN NEW; END IF;
            IF EXISTS(SELECT FROM cp6_space_bin_v1.permits p WHERE p.writer_xid=pg_current_xact_id()
              AND p.tenant_id=NEW."TenantId" AND p.bin_id=NEW."Id" AND p.action=TG_OP
              AND p.previous IS NOT DISTINCT FROM CASE WHEN TG_OP='UPDATE' THEN to_jsonb(OLD) END
              AND p.expected=to_jsonb(NEW)-'RowVersion') THEN RETURN NEW; END IF;
          END IF;
          RAISE EXCEPTION 'SPACE_BIN_QUARANTINED' USING ERRCODE='23514';
        END $$;

        DROP TRIGGER warehouse_draft_use ON public."T_WmsBin";
        CREATE TRIGGER warehouse_draft_use BEFORE INSERT OR UPDATE ON public."T_WmsBin"
          FOR EACH ROW EXECUTE FUNCTION cp6_space_bin_v1.use_guard('WarehouseCd');
        CREATE TRIGGER space_bin_anchor BEFORE INSERT OR UPDATE ON public."T_WmsBin"
          FOR EACH ROW EXECUTE FUNCTION cp6_space_bin_v1.protect();
        CREATE TRIGGER space_bin_delete BEFORE DELETE ON public."T_WmsBin"
          FOR EACH ROW EXECUTE FUNCTION cp6_space_bin_v1.protect();
        CREATE TRIGGER space_bin_truncate BEFORE TRUNCATE ON public."T_WmsBin"
          FOR EACH STATEMENT EXECUTE FUNCTION cp6_space_bin_v1.protect();
        """;

    private const string Write = """
        CREATE FUNCTION cp6_space_bin_v1.apply(t uuid,e uuid,actor uuid,fingerprint text) RETURNS void
        LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $$
        DECLARE
          src jsonb; item jsonb; evidence jsonb; expected jsonb; previous jsonb; applied jsonb;
          op uuid; loc uuid; wh uuid; n integer:=0; planned public."T_WmsBin"; effect text; outcome jsonb;
        BEGIN
          -- 要求真实外层锁和原件。单独连接、会话标记或旧的初始化结果均不提供写权。
          IF current_setting('session_replication_role')<>'origin' OR NOT current_setting('track_counts')::boolean OR EXISTS(
            SELECT FROM pg_stat_xact_user_tables s WHERE s.relid IN ('cp6_space_bin_v1.batches'::regclass,
              'cp6_space_bin_v1.members'::regclass,'cp6_space_bin_v1.permits'::regclass)
              AND (s.n_tup_ins<>0 OR s.n_tup_upd<>0 OR s.n_tup_del<>0))
          OR EXISTS(
            SELECT FROM (VALUES ('public."T_Warehouse"'),('public."T_Location"'),('public."T_WmsBin"'),
              ('public."Space_Floor"'),('public."Space_Location"'),('cp6_space_bin_v1.sources'),
              ('cp6_space_bin_v1.protections'),('cp6_wms_space_target_v1.prechecks'),('cp6_wms_space_target_v1.definitions'),
              ('cp6_wms_ctrl_v3.gates'),('public."T_WmsFeatureFlag"')) required(tbl)
            WHERE NOT EXISTS(SELECT FROM pg_locks l WHERE l.pid=pg_backend_pid() AND l.granted
              AND l.relation=to_regclass(required.tbl) AND l.mode IN ('ShareLock','ShareRowExclusiveLock','ExclusiveLock')))
            OR NOT cp6_location_draft_v1.ready() THEN
            RAISE EXCEPTION 'SPACE_BIN_FENCE_REQUIRED' USING ERRCODE='23514';
          END IF;
          src:=cp6_space_bin_v1.current_source(t,e,actor,fingerprint);
          IF src IS NULL OR jsonb_array_length(src->'Lines') IS DISTINCT FROM jsonb_array_length(src#>'{Cut,Members}')
              OR jsonb_array_length(src->'Lines') NOT BETWEEN 1 AND 2000 THEN
            RAISE EXCEPTION 'SPACE_BIN_EVIDENCE_STALE' USING ERRCODE='23514';
          END IF;
          wh:=(src#>>'{Cut,WarehouseId}')::uuid;
          INSERT INTO cp6_space_bin_v1.batches(tenant_id,execution_id,actor_id,digest) VALUES(t,e,actor,fingerprint);
          FOR item IN SELECT value FROM jsonb_array_elements(src->'Lines') LOOP
            evidence:=src#>'{Cut,Members}'->n;
            n:=n+1;
            op:=(item->>'OperationId')::uuid;
            loc:=(evidence->>'OperationalLocationId')::uuid;
            planned:=jsonb_populate_record(NULL::public."T_WmsBin",item->'Next');
            expected:=to_jsonb(planned)-'RowVersion';
            IF planned."TenantId" IS DISTINCT FROM t OR planned."Id"::text IS DISTINCT FROM evidence->>'BinId'
              OR planned."Id"::text IS DISTINCT FROM evidence->>'SourceLocationId'
              OR planned."WarehouseCd"::text IS DISTINCT FROM src->>'WarehouseCode'
              OR planned."Version"::text IS DISTINCT FROM evidence->>'SourcePublishRevision'
              OR planned."IsActive" IS NOT FALSE OR planned."IsDeleted" IS NOT FALSE
              OR op::text IS DISTINCT FROM evidence#>>'{MappingDecision,Id}'
              OR evidence#>>'{MappingDecision,Owner}' IS DISTINCT FROM 'Main.Wms.SpaceTargetMapping.v1'
              OR jsonb_typeof(planned."PathJson"::text::jsonb) NOT IN ('object','array')
              OR jsonb_typeof(planned."AttrsJson"::text::jsonb)<>'object' THEN
              RAISE EXCEPTION 'SPACE_BIN_MEMBER_MISMATCH' USING ERRCODE='23514';
            END IF;

            SELECT convert_from(o.result_bytes,'UTF8')::jsonb INTO outcome
            FROM cp6_main_owner_v1.operations o
            WHERE o.tenant_id=t AND o.actor_id=actor AND o.operation_id=op
              AND o.owner='Main.Wms.LocationInitialization.Space.v1' AND o.contract='LOCATION-INITIALIZATION-SPACE/1'
              AND o.state='COMMITTED' AND o.object_ids=ARRAY[loc] AND o.xmin=pg_current_xact_id()::xid
              AND convert_from(o.input_bytes,'UTF8')::jsonb=jsonb_build_object('operation',op,'decision',evidence->'MappingDecision');
            IF outcome IS NULL OR NOT outcome @> jsonb_build_object('OperationId',op,'Decision',evidence->'MappingDecision',
                'WarehouseId',wh,'SiteId',src#>'{Site,Id}','LocationId',loc,'SourceLocationId',planned."Id",
                'CanonicalId',src#>'{Cut,TargetId}','Effect',CASE evidence->>'Mode'
                  WHEN 'CREATE' THEN 'CREATED_QUARANTINED_DRAFT' WHEN 'REUSE_EXISTING' THEN 'REUSED_EXISTING' END)
              OR NOT EXISTS(
                SELECT FROM public."T_Location" l
                LEFT JOIN cp6_location_draft_v1.locations d ON d.id=loc AND d.tenant_id=t
                LEFT JOIN cp6_location_control_v1.controls c ON c.location_id=loc AND c.tenant_id=t
                WHERE l."Id"=loc AND l."TenantId"=t AND NOT l."IsDeleted" AND l."WarehouseCd"=planned."WarehouseCd"
                  AND outcome->>'Etag'='"'||encode(l."RowVersion",'base64')||'"'
                  AND CASE evidence->>'Mode' WHEN 'CREATE' THEN
                    d.xmin=pg_current_xact_id()::xid AND d.operation_id=op AND d.actor_id=actor AND d.warehouse_id=wh
                    AND d.lifecycle='DRAFT' AND d.source_kind='SPACE_PLAN' AND d.initialization_state='QUARANTINED'
                    AND d.business_revision=1 AND d.control_revision=1 AND l."IsInitializationQuarantined"
                    AND l."IsBlocked" AND NOT l."IsPickable" AND l."CapacityQty"=0 AND l."ReservedCapacityQty"=0
                    AND d.parent_id IS NOT DISTINCT FROM (evidence#>>'{PlannedCreation,ParentLocationId}')::uuid
                    AND l."LocationCd"::text=evidence#>>'{PlannedCreation,Code}'
                    AND l."LocationLevel"=(evidence#>>'{PlannedCreation,Level}')::integer
                    AND (d.parent_id IS NULL AND l."ParentLocationCd" IS NULL OR EXISTS(
                      SELECT FROM public."T_Location" parent WHERE parent."Id"=d.parent_id AND parent."TenantId"=t
                        AND parent."WarehouseCd"=l."WarehouseCd" AND parent."LocationCd"=l."ParentLocationCd" AND NOT parent."IsDeleted"))
                  WHEN 'REUSE_EXISTING' THEN
                    evidence->'OperationalPredecessor'=jsonb_build_object('LocationEtag',outcome->>'Etag',
                      'BusinessRevision',d.business_revision::text,'ControlRevision',d.control_revision::text,
                      'LocalControlRevision',c.revision::text,'IsBlocked',l."IsBlocked",'IsPickable',l."IsPickable",
                      'InitializationQuarantined',l."IsInitializationQuarantined")
                  ELSE false END) THEN
              RAISE EXCEPTION 'SPACE_BIN_LOCATION_MISMATCH' USING ERRCODE='23514';
            END IF;

            SELECT to_jsonb(b) INTO previous FROM public."T_WmsBin" b WHERE b."Id"=planned."Id" AND b."TenantId"=t;
            IF previous IS DISTINCT FROM (item->>'Before')::jsonb
              OR (previous IS NULL) IS DISTINCT FROM (evidence->>'BinNativeEtag' IS NULL)
              OR previous IS NOT NULL AND NOT EXISTS(
                SELECT FROM cp6_space_bin_v1.anchors a WHERE a.tenant_id=t AND a.bin_id=planned."Id" AND a.warehouse_id=wh
                  AND a.location_id=loc AND a.code::text=planned."LocationCode"::text AND a.warehouse::text=planned."WarehouseCd"::text)
            THEN RAISE EXCEPTION 'SPACE_BIN_PREDECESSOR_CHANGED' USING ERRCODE='23514'; END IF;
            IF previous IS NULL THEN
              INSERT INTO cp6_space_bin_v1.anchors VALUES(t,planned."Id",wh,planned."WarehouseCd",planned."LocationCode",loc);
              effect:='INSERT';
            ELSIF previous-'RowVersion'=expected THEN
              effect:='CHECK';
            ELSIF planned."Version">(previous->>'Version')::bigint AND previous->'Creator'=expected->'Creator'
              AND previous->'CreateDate'=expected->'CreateDate' THEN
              effect:='UPDATE';
            ELSE RAISE EXCEPTION 'SPACE_BIN_PREDECESSOR_CHANGED' USING ERRCODE='23514'; END IF;

            IF effect='CHECK' THEN applied:=previous;
            ELSE
              INSERT INTO cp6_space_bin_v1.permits(tenant_id,execution_id,bin_id,action,previous,expected)
                VALUES(t,e,planned."Id",effect,previous,expected);
              IF effect='INSERT' THEN
                INSERT INTO public."T_WmsBin" AS b SELECT (planned).* RETURNING to_jsonb(b) INTO STRICT applied;
              ELSE
                UPDATE public."T_WmsBin" AS b SET "Version"=planned."Version","PathJson"=planned."PathJson",
                  "AttrsJson"=planned."AttrsJson","LastPublishedBy"=planned."LastPublishedBy",
                  "LastPublishedAt"=planned."LastPublishedAt","Modifier"=planned."Modifier","ModifyDate"=planned."ModifyDate"
                WHERE b."Id"=planned."Id" AND b."TenantId"=t AND to_jsonb(b)=previous RETURNING to_jsonb(b) INTO STRICT applied;
              END IF;
              IF applied-'RowVersion' IS DISTINCT FROM expected OR EXISTS(
                SELECT FROM cp6_space_bin_v1.permits WHERE writer_xid=pg_current_xact_id()) THEN
                RAISE EXCEPTION 'SPACE_BIN_WRITE_MISMATCH' USING ERRCODE='23514';
              END IF;
            END IF;
            INSERT INTO cp6_space_bin_v1.members VALUES(t,e,n,op,planned."Id",effect,previous,applied,outcome,
              cp6_space_bin_v1.native_snapshot(t,loc));
          END LOOP;
        END $$;
        """;

    private const string Check = """
        CREATE FUNCTION cp6_space_bin_v1.complete(t uuid,e uuid) RETURNS boolean
        LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $$
        DECLARE src jsonb;
        BEGIN
          SELECT cp6_space_bin_v1.current_source(t,e,b.actor_id,b.digest) INTO src
            FROM cp6_space_bin_v1.batches b WHERE b.tenant_id=t AND b.execution_id=e AND b.writer_xid=pg_current_xact_id();
          IF src IS NULL OR NOT cp6_location_draft_v1.ready() OR EXISTS(
            SELECT FROM cp6_space_bin_v1.permits WHERE writer_xid=pg_current_xact_id()) THEN RETURN false; END IF;
          -- 成员账只能证明已登记的写入。再核本事务实际影响的行数，防止额外的旧写者混入同一笔。
          IF NOT current_setting('track_counts')::boolean OR NOT EXISTS(
            SELECT FROM pg_stat_xact_user_tables s CROSS JOIN (
              SELECT count(*) FILTER(WHERE action='INSERT') AS additions,
                     count(*) FILTER(WHERE action='UPDATE') AS changes
              FROM cp6_space_bin_v1.members WHERE tenant_id=t AND execution_id=e
            ) expected WHERE s.relid='public."T_WmsBin"'::regclass
              AND s.n_tup_ins=expected.additions AND s.n_tup_upd=expected.changes AND s.n_tup_del=0
          ) THEN RETURN false; END IF;
          -- 以原件与已消费成员作全连接。成员再指向实际 B、锚、L、源版本和同一事务的初始化回执。
          RETURN NOT EXISTS(
            WITH requested AS (
              SELECT entry,position::integer AS ordinal,src#>'{Cut,Members}'->(position::integer-1) AS evidence
              FROM jsonb_array_elements(src->'Lines') WITH ORDINALITY lines(entry,position)
            ), written AS (SELECT * FROM cp6_space_bin_v1.members WHERE tenant_id=t AND execution_id=e)
            SELECT FROM requested r FULL JOIN written m USING(ordinal)
            LEFT JOIN cp6_space_bin_v1.anchors a ON a.bin_id=m.bin_id AND a.tenant_id=t
            LEFT JOIN public."T_WmsBin" b ON b."TenantId"=t AND b."Id"=m.bin_id
            LEFT JOIN public."Space_Location" s ON s."TenantId"=t AND s."Id"=m.bin_id
            LEFT JOIN public."Space_Floor" f ON f."TenantId"=t AND f."Id"=s."FloorId"
            LEFT JOIN cp6_main_owner_v1.operations o ON o.tenant_id=t AND o.operation_id=m.operation_id
              AND o.owner='Main.Wms.LocationInitialization.Space.v1' AND o.xmin=pg_current_xact_id()::xid
            WHERE r.ordinal IS NULL OR m.ordinal IS NULL OR a.bin_id IS NULL OR b."Id" IS NULL
              OR m.operation_id::text IS DISTINCT FROM r.entry->>'OperationId'
              OR m.previous IS DISTINCT FROM (r.entry->>'Before')::jsonb
              OR m.actual IS DISTINCT FROM to_jsonb(b) OR m.actual-'RowVersion' IS DISTINCT FROM
                to_jsonb(jsonb_populate_record(NULL::public."T_WmsBin",r.entry->'Next'))-'RowVersion'
              OR a.location_id::text IS DISTINCT FROM r.evidence->>'OperationalLocationId'
              OR a.warehouse_id::text IS DISTINCT FROM src#>>'{Cut,WarehouseId}'
              OR a.warehouse<>b."WarehouseCd" OR a.code<>b."LocationCode"
              OR m.native IS DISTINCT FROM cp6_space_bin_v1.native_snapshot(t,a.location_id)
              OR m.result IS DISTINCT FROM convert_from(o.result_bytes,'UTF8')::jsonb
              OR s."Id" IS NULL OR s."IsDeleted" OR f."IsDeleted" OR f."SiteId"::text IS DISTINCT FROM src#>>'{Site,Id}'
              OR s."LocationCode"::text IS DISTINCT FROM b."LocationCode"::text OR s."Version"<>b."Version"
              OR s."Status"::text IS DISTINCT FROM r.evidence->>'SourceStatus'
              OR encode(s."RowVersion",'base64') IS DISTINCT FROM r.evidence->>'SourceNativeEtag'
          ) AND NOT EXISTS(
            SELECT FROM cp6_main_owner_v1.operations o WHERE o.tenant_id=t AND o.xmin=pg_current_xact_id()::xid
              AND o.owner='Main.Wms.LocationInitialization.Space.v1' AND NOT EXISTS(
                SELECT FROM cp6_space_bin_v1.members m WHERE m.tenant_id=t AND m.execution_id=e AND m.operation_id=o.operation_id)
          );
        END $$;

        CREATE FUNCTION cp6_space_bin_v1.check_complete() RETURNS trigger
        LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $$
        BEGIN
          IF cp6_space_bin_v1.complete(NEW.tenant_id,NEW.execution_id) IS NOT TRUE THEN
            RAISE EXCEPTION 'SPACE_BIN_INCOMPLETE' USING ERRCODE='23514';
          END IF;
          RETURN NULL;
        END $$;
        CREATE CONSTRAINT TRIGGER space_bin_complete AFTER INSERT ON cp6_space_bin_v1.batches
          DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION cp6_space_bin_v1.check_complete();
        """;

    // 从已发布的静态迁移取回两段函数正文，避免把现场被修改过的定义拼入新迁移。
    // 保留其他消费者的全库扫描、锁序、碰撞检查、精确参数和两种 Space 安装顺序。
    private static string Readiness()
    {
        var sql = new WarehouseSpaceFencesV1().UpOperations.OfType<SqlOperation>()
            .Single(x => x.Sql.Contains("CREATE OR REPLACE FUNCTION cp6_warehouse_draft_v1.reserve_code", StringComparison.Ordinal)).Sql;
        const string old = "g.tgfoid='cp6_warehouse_draft_v1.use_guard()'::regprocedure";
        const string loop = "FOR r IN WITH actual AS (";
        if (sql.Split(old).Length != 3 || sql.Split(loop).Length != 3)
            throw new InvalidOperationException("仓库围栏版本不匹配。");
        sql = sql.Replace(old, """
            g.tgfoid=CASE WHEN r.table_name='T_WmsBin' THEN to_regprocedure('cp6_space_bin_v1.use_guard()')
              ELSE 'cp6_warehouse_draft_v1.use_guard()'::regprocedure END
            """, StringComparison.Ordinal);
        var functions = sql.Split(loop);
        return functions[0] + $"""
            IF {Invalid} THEN RAISE EXCEPTION 'WAREHOUSE_USE_FENCE_UNAVAILABLE' USING ERRCODE='23514'; END IF;
            {loop}
            """ + functions[1] + $"""
            IF {Invalid} THEN RETURN false; END IF;
            {loop}
            """ + functions[2];
    }

    private const string Invalid = """
        NOT EXISTS(SELECT FROM pg_class WHERE oid=to_regclass('public."T_WmsBin"') AND relkind='r')
        OR NOT EXISTS(SELECT FROM cp6_warehouse_draft_v1.consumer_fences
          WHERE table_name='T_WmsBin' AND columns=ARRAY['WarehouseCd'])
        OR EXISTS(SELECT FROM (VALUES ('TenantId','uuid'),('Id','uuid'),('WarehouseCd','bpchar'),('LocationCode','bpchar'),
          ('Version','bigint'),('IsActive','boolean'),('IsDeleted','boolean'),('RowVersion','bytea'),
          ('PathJson','bpchar'),('AttrsJson','bpchar')) required(col,typ)
          WHERE NOT EXISTS(SELECT FROM pg_attribute WHERE attrelid=to_regclass('public."T_WmsBin"')
            AND attname=required.col AND atttypid=required.typ::regtype AND attnotnull AND NOT attisdropped))
        OR NOT EXISTS(SELECT FROM pg_index i WHERE i.indrelid=to_regclass('public."T_WmsBin"')
          AND i.indexrelid=to_regclass('public."IX_T_WmsBin_TenantId_WarehouseCd_LocationCode"')
          AND i.indisunique AND i.indisvalid AND i.indpred IS NULL AND i.indnkeyatts=3
          AND (SELECT array_agg(a.attname::text ORDER BY x.n) FROM unnest(i.indkey) WITH ORDINALITY x(k,n)
            JOIN pg_attribute a ON a.attrelid=i.indrelid AND a.attnum=x.k)=ARRAY['TenantId','WarehouseCd','LocationCode'])
        OR EXISTS(SELECT FROM (VALUES
          ('public."T_WmsBin"','warehouse_draft_use',23,'cp6_space_bin_v1.use_guard()',1),
          ('public."T_WmsBin"','location_initialization_bin',23,'cp6_location_draft_v1.bin_use()',0),
          ('public."T_WmsBin"','cp6_rowversion_v1',23,'cp6_storage_core.set_rowversion_v1()',0),
          ('public."T_WmsBin"','space_bin_anchor',23,'cp6_space_bin_v1.protect()',0),
          ('public."T_WmsBin"','space_bin_delete',11,'cp6_space_bin_v1.protect()',0),
          ('public."T_WmsBin"','space_bin_truncate',34,'cp6_space_bin_v1.protect()',0),
          ('cp6_space_bin_v1.batches','space_bin_complete',5,'cp6_space_bin_v1.check_complete()',0),
          ('cp6_space_bin_v1.batches','space_bin_immutable',58,'cp6_main_owner_v1.immutable()',0),
          ('cp6_space_bin_v1.members','space_bin_immutable',58,'cp6_main_owner_v1.immutable()',0),
          ('cp6_space_bin_v1.anchors','space_bin_immutable',58,'cp6_main_owner_v1.immutable()',0),
          ('cp6_space_bin_v1.sources','space_bin_immutable',58,'cp6_main_owner_v1.immutable()',0),
          ('cp6_space_bin_v1.protections','space_bin_immutable',58,'cp6_main_owner_v1.immutable()',0)
        ) required(tbl,name,kind,fn,nargs)
        WHERE NOT EXISTS(SELECT FROM pg_trigger g WHERE g.tgrelid=to_regclass(required.tbl) AND g.tgname=required.name
          AND g.tgfoid=to_regprocedure(required.fn) AND g.tgenabled IN ('O','A') AND g.tgtype=required.kind
          AND g.tgqual IS NULL AND g.tgattr=''::int2vector AND g.tgnargs=required.nargs
          AND g.tgargs=CASE required.nargs WHEN 1 THEN convert_to('WarehouseCd','UTF8')||decode('00','hex') ELSE ''::bytea END
          AND g.tgdeferrable=(required.name='space_bin_complete') AND g.tginitdeferred=g.tgdeferrable))
        """;

    private const string Privileges = """
        REVOKE ALL ON ALL TABLES IN SCHEMA cp6_space_bin_v1 FROM PUBLIC;
        REVOKE ALL ON ALL FUNCTIONS IN SCHEMA cp6_space_bin_v1 FROM PUBLIC;
        DO $acl$ DECLARE r record; role_name name;
        BEGIN
          -- 消除安装者默认权限中的直授，再分别取原件账、前检、B 及已有就绪函数的直接持有者。
          FOR r IN
            SELECT a.grantee FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) a
              WHERE n.nspname='cp6_space_bin_v1' AND a.grantee NOT IN (0,n.nspowner)
            UNION SELECT a.grantee FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
              WHERE c.relnamespace='cp6_space_bin_v1'::regnamespace AND a.grantee NOT IN (0,c.relowner)
            UNION SELECT a.grantee FROM pg_proc p CROSS JOIN LATERAL aclexplode(p.proacl) a
              WHERE p.pronamespace='cp6_space_bin_v1'::regnamespace AND a.grantee NOT IN (0,p.proowner)
          LOOP
            role_name:=pg_get_userbyid(r.grantee);
            EXECUTE format('REVOKE ALL ON SCHEMA cp6_space_bin_v1 FROM %I',role_name);
            EXECUTE format('REVOKE ALL ON ALL TABLES IN SCHEMA cp6_space_bin_v1 FROM %I',role_name);
            EXECUTE format('REVOKE ALL ON ALL FUNCTIONS IN SCHEMA cp6_space_bin_v1 FROM %I',role_name);
          END LOOP;
          FOR r IN
            WITH direct AS (
              SELECT c.oid rel,a.grantee,a.privilege_type priv FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
              CROSS JOIN LATERAL aclexplode(c.relacl) a
              WHERE c.oid IN ('public."T_WmsBin"'::regclass,'cp6_main_owner_v1.operations'::regclass,
                'cp6_wms_space_target_v1.prechecks'::regclass) AND a.grantee NOT IN (0,c.relowner)
                AND (n.nspname='public' OR n.nspowner=a.grantee OR EXISTS(
                  SELECT FROM aclexplode(n.nspacl) s WHERE s.grantee=a.grantee AND s.privilege_type='USAGE'))
            )
            SELECT grantee, bool_or(rel='public."T_WmsBin"'::regclass AND priv='SELECT') AS bins,
              count(*) FILTER(WHERE rel<>'public."T_WmsBin"'::regclass AND priv='SELECT')=2 AS originals,
              count(*) FILTER(WHERE rel<>'public."T_WmsBin"'::regclass AND priv='INSERT')=2
                AND count(*) FILTER(WHERE rel='public."T_WmsBin"'::regclass AND priv IN ('INSERT','UPDATE'))=2 AS writer
            FROM direct GROUP BY grantee
          LOOP
            role_name:=pg_get_userbyid(r.grantee);
            IF r.bins OR r.originals THEN EXECUTE format('GRANT USAGE ON SCHEMA cp6_space_bin_v1 TO %I',role_name); END IF;
            IF r.bins THEN
              EXECUTE format('GRANT SELECT(tenant_id,bin_id,warehouse,code) ON cp6_space_bin_v1.anchors TO %I',role_name);
              EXECUTE format('GRANT SELECT ON cp6_space_bin_v1.quarantine TO %I',role_name);
            END IF;
            IF r.originals THEN
              EXECUTE format('GRANT SELECT ON cp6_space_bin_v1.sources,cp6_space_bin_v1.protections,
                cp6_space_bin_v1.batches,cp6_space_bin_v1.members TO %I',role_name);
              IF r.writer AND r.bins THEN
                EXECUTE format('GRANT EXECUTE ON FUNCTION cp6_space_bin_v1.apply(uuid,uuid,uuid,text),
                  cp6_space_bin_v1.current_source(uuid,uuid,uuid,text),cp6_space_bin_v1.complete(uuid,uuid) TO %I',role_name);
              END IF;
            END IF;
          END LOOP;
          FOR r IN SELECT DISTINCT a.grantee FROM pg_proc p CROSS JOIN LATERAL aclexplode(p.proacl) a
            WHERE p.oid IN ('cp6_location_draft_v1.ready()'::regprocedure,
              'cp6_warehouse_draft_v1.reserve_code(uuid,text)'::regprocedure)
              AND a.grantee NOT IN (0,p.proowner) AND a.privilege_type='EXECUTE'
          LOOP EXECUTE format('GRANT USAGE ON SCHEMA cp6_space_bin_v1 TO %I',pg_get_userbyid(r.grantee)); END LOOP;
        END $acl$;
        """;
}
