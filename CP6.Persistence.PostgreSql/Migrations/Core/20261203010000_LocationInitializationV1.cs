using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261203010000_LocationInitializationV1")]
public sealed class LocationInitializationV1 : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        ALTER TABLE cp6_location_draft_v1.locations
          DROP CONSTRAINT locations_source_kind_check,
          DROP CONSTRAINT locations_provenance_check,
          DROP CONSTRAINT locations_initialization_state_check,
          ADD CONSTRAINT locations_provenance_check CHECK (
            (source_kind,provenance) IN (('MANUAL','MANUAL_CREATE'),('SPACE_PLAN','SPACE_ADOPTION'))),
          ADD CONSTRAINT locations_initialization_state_check CHECK (initialization_state IN ('QUARANTINED','READY_TYPED'));

        -- WmsBin 的主键也是 SPACE 发布、重试和停用使用的库位标识，仓码变化不能绕开它。
        CREATE FUNCTION cp6_location_draft_v1.bin_use() RETURNS trigger
        LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $$
        BEGIN
          IF TG_RELID <> 'public."T_WmsBin"'::regclass OR TG_OP NOT IN ('INSERT','UPDATE') THEN
            RAISE EXCEPTION 'LOCATION_BIN_TRIGGER_INVALID' USING ERRCODE='23514'; END IF;
          IF EXISTS(SELECT FROM public."T_Location" l WHERE l."TenantId"=NEW."TenantId"
            AND l."Id"=NEW."Id" AND l."IsInitializationQuarantined") THEN
            RAISE EXCEPTION 'LOCATION_NOT_INITIALIZED' USING ERRCODE='23514'; END IF;
          RETURN NEW;
        END $$;
        REVOKE ALL ON FUNCTION cp6_location_draft_v1.bin_use() FROM PUBLIC;
        -- 直接持有旧消费触发器执行权的角色接续新触发器，撤组仍立即使成员失权。
        DO $$ DECLARE a record; original_owner name; BEGIN
          SELECT pg_get_userbyid(proowner) INTO STRICT original_owner FROM pg_proc
            WHERE oid='cp6_location_draft_v1.unscoped_use()'::regprocedure;
          IF original_owner <> current_user THEN
            EXECUTE format('ALTER FUNCTION cp6_location_draft_v1.bin_use() OWNER TO %I',original_owner);
          END IF;
          FOR a IN SELECT x.grantee FROM pg_proc p CROSS JOIN LATERAL aclexplode(p.proacl) x
            WHERE p.oid='cp6_location_draft_v1.bin_use()'::regprocedure AND x.grantee NOT IN (0,p.proowner)
          LOOP
            EXECUTE format('REVOKE ALL ON FUNCTION cp6_location_draft_v1.bin_use() FROM %I',pg_get_userbyid(a.grantee));
          END LOOP;
          FOR a IN SELECT x.grantee,x.is_grantable FROM pg_proc p CROSS JOIN LATERAL aclexplode(p.proacl) x
            WHERE p.oid='cp6_location_draft_v1.unscoped_use()'::regprocedure AND x.grantee NOT IN (0,p.proowner)
              AND x.privilege_type='EXECUTE'
          LOOP
            EXECUTE format('GRANT EXECUTE ON FUNCTION cp6_location_draft_v1.bin_use() TO %I%s',
              pg_get_userbyid(a.grantee),CASE WHEN a.is_grantable THEN ' WITH GRANT OPTION' ELSE '' END);
          END LOOP;
        END $$;
        CREATE TRIGGER location_initialization_bin BEFORE INSERT OR UPDATE ON public."T_WmsBin"
          FOR EACH ROW EXECUTE FUNCTION cp6_location_draft_v1.bin_use();

        -- 复用原函数及其直接 ACL。新来源必须出示本事务的原件，既有手工命令仍按原合同检查。
        CREATE OR REPLACE FUNCTION cp6_location_draft_v1.original() RETURNS trigger LANGUAGE plpgsql SET search_path=pg_catalog AS $$
        DECLARE n public."T_Location";p public."T_Location";BEGIN
          SELECT * INTO STRICT n FROM public."T_Location" WHERE "Id"=NEW.id AND "TenantId"=NEW.tenant_id;
          IF NEW.initialization_state<>'QUARANTINED' OR NOT n."IsInitializationQuarantined" OR NEW.business_revision<>1 OR NOT n."IsBlocked" OR n."IsPickable"
            OR n."CapacityQty"<>0 OR n."ReservedCapacityQty"<>0 OR n."IsDeleted" THEN
            RAISE EXCEPTION 'LOCATION_INITIALIZATION_REQUIRED' USING ERRCODE='23514';END IF;
          IF NEW.parent_id IS NULL THEN
            IF n."ParentLocationCd" IS NOT NULL THEN RAISE EXCEPTION 'LOCATION_PARENT_MISMATCH' USING ERRCODE='23514';END IF;
          ELSE
            SELECT * INTO STRICT p FROM public."T_Location" WHERE "Id"=NEW.parent_id AND "TenantId"=NEW.tenant_id;
            IF p."WarehouseCd"<>n."WarehouseCd" OR p."LocationCd" IS DISTINCT FROM n."ParentLocationCd"
              OR p."LocationLevel">=n."LocationLevel" OR p."IsDeleted" THEN RAISE EXCEPTION 'LOCATION_PARENT_MISMATCH' USING ERRCODE='23514';END IF;
          END IF;
          IF NOT EXISTS(SELECT FROM cp6_main_owner_v1.operations o WHERE o.tenant_id=NEW.tenant_id
            AND (NEW.source_kind='MANUAL' AND o.owner='Main.Wms.LocationDraft.v1' AND o.contract='LOCATION-DRAFT/1'
              OR NEW.source_kind='SPACE_PLAN' AND o.owner='Main.Wms.LocationInitialization.Space.v1' AND o.contract='LOCATION-INITIALIZATION-SPACE/1')
            AND o.operation_id=NEW.operation_id
            AND o.actor_id=NEW.actor_id AND o.state='COMMITTED' AND o.object_ids=ARRAY[NEW.id]
            AND o.xmin=pg_current_xact_id()::text::xid
            AND (NEW.source_kind='MANUAL' OR convert_from(o.result_bytes,'UTF8')::jsonb ?&
              ARRAY['CanonicalId','Decision','SourceLocationId','SiteId'])
            AND convert_from(o.result_bytes,'UTF8')::jsonb @> jsonb_build_object('WarehouseId',NEW.warehouse_id::text,
              'LocationId',NEW.id::text,'BusinessRevision','1','Effect','CREATED_QUARANTINED_DRAFT')) THEN
            RAISE EXCEPTION 'LOCATION_DRAFT_ORIGINAL_REQUIRED' USING ERRCODE='23514';END IF;
          RETURN NULL;
        END $$;

        CREATE OR REPLACE FUNCTION cp6_location_draft_v1.protect() RETURNS trigger
        LANGUAGE plpgsql SET search_path=pg_catalog,pg_temp AS $$
        BEGIN
          IF TG_OP='UPDATE' THEN
            IF pg_trigger_depth()>1 AND (
              ((to_jsonb(NEW)-'business_revision')=(to_jsonb(OLD)-'business_revision') AND NEW.business_revision=OLD.business_revision+1)
              OR ((to_jsonb(NEW)-'control_revision')=(to_jsonb(OLD)-'control_revision') AND NEW.control_revision=OLD.control_revision+1))
            THEN RETURN NEW; END IF;
            IF OLD.initialization_state='QUARANTINED' AND NEW.initialization_state='READY_TYPED'
              AND (to_jsonb(NEW)-'initialization_state')=(to_jsonb(OLD)-'initialization_state')
              AND EXISTS(SELECT FROM cp6_main_owner_v1.operations o
                CROSS JOIN LATERAL (SELECT convert_from(o.result_bytes,'UTF8')::jsonb AS r) receipt
                WHERE o.tenant_id=NEW.tenant_id AND o.owner='Main.Wms.LocationInitialization.Typed.v1'
                  AND o.contract='LOCATION-READY-TYPED/1' AND o.state='COMMITTED' AND o.object_ids=ARRAY[NEW.id]
                  AND o.xmin=pg_current_xact_id()::text::xid
                  AND r ?& ARRAY['Decision','Rule','SelectorId','SelectorRevision','Dictionary','Capacity','Occupancy','ConsumerCapability']
                  AND r->'Capacity'->>'mode' IN ('LIMITED','UNLIMITED')
                  AND convert_from(o.input_bytes,'UTF8')::jsonb @> jsonb_build_object(
                    'warehouse',NEW.warehouse_id,'location',NEW.id,'decision',r->'Decision')
                  AND r @> jsonb_build_object('LocationId',NEW.id,'OperationId',o.operation_id,
                    'WarehouseId',NEW.warehouse_id,'BusinessRevision',NEW.business_revision::text,
                    'ControlRevision',NEW.control_revision::text,'InitializationState','READY_TYPED','AdmissionGrant',false))
            THEN RETURN NEW; END IF;
          END IF;
          RAISE EXCEPTION 'LOCATION_INITIALIZATION_IMMUTABLE' USING ERRCODE='23514';
        END $$;
        """);

    protected override void Down(MigrationBuilder migration) =>
        throw new NotSupportedException("库位初始化及其原结果仅允许前滚恢复。");
}
