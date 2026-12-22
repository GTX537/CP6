using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261220174500_WmsControlV3")]
public sealed class WmsControlV3 : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE SCHEMA cp6_wms_ctrl_v3;
        REVOKE ALL ON SCHEMA cp6_wms_ctrl_v3 FROM PUBLIC;
        -- 只提供读取模型。没有默认授权、专业原件、角色或签发程序。
        CREATE TABLE cp6_authentication_v1.wms_delegations (
            tenant_id uuid NOT NULL, actor_id uuid NOT NULL, role_id int NOT NULL CHECK(role_id>1),
            source text NOT NULL CHECK(source LIKE 'SYS-IAM/%' AND length(source)>8),
            id uuid NOT NULL CHECK(id<>'00000000-0000-0000-0000-000000000000'), revision bigint NOT NULL CHECK(revision>0),
            revocation bigint NOT NULL CHECK(revocation>0), revoked boolean NOT NULL DEFAULT false,
            grants jsonb NOT NULL CHECK(jsonb_typeof(grants)='array'), valid_from timestamptz NOT NULL,
            valid_until timestamptz NOT NULL CHECK(valid_until>valid_from AND isfinite(valid_until)),
            writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(), PRIMARY KEY(tenant_id,id));
        CREATE INDEX wms_delegation_subject ON cp6_authentication_v1.wms_delegations(tenant_id,actor_id,role_id);
        CREATE TABLE cp6_wms_ctrl_v3.scope_events (
            tenant_id uuid NOT NULL, role_id int NOT NULL, operation_id uuid NOT NULL, actor_id uuid NOT NULL,
            sequence bigint GENERATED ALWAYS AS IDENTITY, outcome text NOT NULL, original bytea NOT NULL,
            recorded_at timestamptz NOT NULL DEFAULT clock_timestamp(), writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY(tenant_id,operation_id), UNIQUE(tenant_id,role_id,sequence));
        CREATE TABLE cp6_wms_ctrl_v3.inputs (
            tenant_id uuid NOT NULL, environment_id uuid NOT NULL, warehouse text NOT NULL, kind text NOT NULL,
            owner text NOT NULL, id uuid NOT NULL, revision bigint NOT NULL CHECK(revision>0), status text NOT NULL,
            valid_from timestamptz NOT NULL, valid_until timestamptz NOT NULL CHECK(valid_until>valid_from AND isfinite(valid_until)),
            payload bytea NOT NULL, digest text NOT NULL CHECK(digest=encode(sha256(payload),'hex')),
            writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(), PRIMARY KEY(tenant_id,environment_id,kind,id));
        CREATE TABLE cp6_wms_ctrl_v3.contexts (
            tenant_id uuid NOT NULL, environment_id uuid NOT NULL, warehouse text NOT NULL, id text NOT NULL,
            original bytea NOT NULL, writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY(tenant_id,environment_id,warehouse,id));
        CREATE TABLE cp6_wms_ctrl_v3.events (
            tenant_id uuid NOT NULL, environment_id uuid NOT NULL, warehouse text NOT NULL,
            change_id uuid NOT NULL, revision int NOT NULL CHECK(revision>0), operation_id uuid NOT NULL,
            actor_id uuid NOT NULL, action text NOT NULL, state text NOT NULL, snapshot bytea NOT NULL,
            recorded_at timestamptz NOT NULL DEFAULT clock_timestamp(), writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY(tenant_id,environment_id,change_id,revision), UNIQUE(tenant_id,operation_id));
        CREATE INDEX control_event_warehouse ON cp6_wms_ctrl_v3.events(tenant_id,environment_id,warehouse);
        CREATE TABLE cp6_wms_ctrl_v3.outbox (
            tenant_id uuid NOT NULL, environment_id uuid NOT NULL, id uuid NOT NULL, change_id uuid NOT NULL,
            kind text NOT NULL, submission_id uuid, payload bytea NOT NULL, payload_digest text NOT NULL CHECK(payload_digest=encode(sha256(payload),'hex')),
            writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(), PRIMARY KEY(tenant_id,environment_id,id),
            UNIQUE(tenant_id,environment_id,submission_id));
        CREATE TABLE cp6_wms_ctrl_v3.attempts (
            tenant_id uuid NOT NULL, environment_id uuid NOT NULL, change_id uuid NOT NULL, operation_id uuid NOT NULL,
            actor_id uuid NOT NULL, attempt int NOT NULL, status text NOT NULL, input bytea NOT NULL,
            recorded_at timestamptz NOT NULL DEFAULT clock_timestamp(), writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY(tenant_id,environment_id,operation_id,attempt,status));
        CREATE TABLE cp6_wms_ctrl_v3.gates (
            tenant_id uuid NOT NULL, environment_id uuid NOT NULL, warehouse text NOT NULL, change_id uuid NOT NULL,
            operation_id uuid NOT NULL, sequence bigint GENERATED ALWAYS AS IDENTITY, head uuid NOT NULL,
            state text NOT NULL CHECK(state IN ('PREPARED','SUCCESSOR_CONTROL_BOUND','RELEASED')),
            block_move boolean NOT NULL, block_serial boolean NOT NULL, original bytea NOT NULL,
            writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(), PRIMARY KEY(tenant_id,warehouse,sequence),
            UNIQUE(tenant_id,head));

        -- OA 既有行仅有 xmin。识别顶层事务和已释放保存点的子事务，禁止使用尚未提交的决定。
        CREATE FUNCTION cp6_wms_ctrl_v3.committed(row_xid xid) RETURNS boolean LANGUAGE sql STABLE
          SET search_path=pg_catalog,pg_temp AS $$
            SELECT CASE WHEN root IS NULL OR row_xid::text::bigint<3 THEN true ELSE
                pg_xact_status(greatest(3,root + mod(row_xid::text::bigint - mod(root,4294967296) + 6442450944,4294967296)
                  - 2147483648)::text::xid8) IS DISTINCT FROM 'in progress' END
            FROM (SELECT pg_current_xact_id_if_assigned()::text::bigint AS root) ids
        $$;
        CREATE FUNCTION cp6_wms_ctrl_v3.stamp_source() RETURNS trigger
        LANGUAGE plpgsql SET search_path=pg_catalog,pg_temp AS $$
        BEGIN
            NEW.writer_xid:=pg_current_xact_id();
            IF TG_OP='UPDATE' AND NEW.revision<=OLD.revision THEN
                IF TG_TABLE_NAME<>'wms_delegations' THEN RAISE EXCEPTION 'SOURCE_REVISION_REQUIRED'; END IF;
                IF NEW.revocation<=OLD.revocation THEN RAISE EXCEPTION 'REVOCATION_REVISION_REQUIRED'; END IF;
            END IF;
            RETURN NEW;
        END $$;
        CREATE TRIGGER stamp BEFORE INSERT OR UPDATE ON cp6_authentication_v1.wms_delegations
            FOR EACH ROW EXECUTE FUNCTION cp6_wms_ctrl_v3.stamp_source();
        CREATE TRIGGER stamp BEFORE INSERT OR UPDATE ON cp6_wms_ctrl_v3.inputs
            FOR EACH ROW EXECUTE FUNCTION cp6_wms_ctrl_v3.stamp_source();
        CREATE TRIGGER authority_gate BEFORE INSERT OR UPDATE OR DELETE OR TRUNCATE ON cp6_authentication_v1.wms_delegations
            FOR EACH STATEMENT EXECUTE FUNCTION cp6_authentication_v1.before_change();
        CREATE TRIGGER authority_gate BEFORE INSERT OR UPDATE OR DELETE OR TRUNCATE ON cp6_wms_ctrl_v3.inputs
            FOR EACH STATEMENT EXECUTE FUNCTION cp6_authentication_v1.before_change();
        DO $append$
        DECLARE target text;
        BEGIN
            FOREACH target IN ARRAY ARRAY['scope_events','contexts','events','outbox','attempts','gates'] LOOP
                EXECUTE format('CREATE TRIGGER authority_gate BEFORE INSERT ON cp6_wms_ctrl_v3.%I FOR EACH STATEMENT EXECUTE FUNCTION cp6_authentication_v1.before_change()',target);
                EXECUTE format('CREATE TRIGGER immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_wms_ctrl_v3.%I FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable()',target);
            END LOOP;
        END $append$;

        -- 最终写者的物理门与业务准入使用同一持久控制。只放行已有打印领取的回报和显式停工。
        CREATE FUNCTION cp6_wms_ctrl_v3.admit() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER
          SET search_path=pg_catalog,pg_temp AS $$
        DECLARE tenant uuid; wh text; movement boolean; closed boolean;
        BEGIN
            IF TG_TABLE_NAME='entries' THEN
                tenant:=NEW.tenant_id; wh:=NEW.warehouse_cd; movement:=NEW.kind='MOVE';
                IF NEW.status IN ('CANCELLED','PAUSED') AND NEW.revision>1 THEN RETURN NEW; END IF;
            ELSE
                tenant:=NEW."TenantId"; movement:=TG_TABLE_NAME IN ('T_MobileTask','T_MobileTaskReservation');
                IF TG_TABLE_NAME='T_MobileTask' THEN
                    IF NEW."TaskType"<>'MOVE' THEN RETURN NEW; END IF;
                    IF TG_OP='UPDATE' AND NEW."Status"=9 THEN RETURN NEW; END IF;
                ELSIF TG_TABLE_NAME='T_LabelJob' AND TG_OP='UPDATE' THEN
                    IF OLD."Status"='PRINTING' AND NEW."Status" IN ('COMPLETED','FAILED')
                       AND OLD."OperationId"=NEW."OperationId" AND OLD."WarehouseCd"=NEW."WarehouseCd"
                       AND OLD."JobNo"=NEW."JobNo" AND OLD."AttemptCount"=NEW."AttemptCount"
                       AND OLD."PayloadJson"=NEW."PayloadJson" AND NOT NEW."IsDeleted" THEN RETURN NEW; END IF;
                END IF;
                IF TG_TABLE_NAME IN ('T_LpnEvent','T_LpnContent') THEN
                    SELECT "WarehouseCd" INTO wh FROM public."T_LogisticsUnit"
                      WHERE "TenantId"=tenant AND "LpnNo"=NEW."LpnNo";
                ELSE wh:=NEW."WarehouseCd"; END IF;
            END IF;
            SELECT CASE WHEN movement THEN block_move ELSE block_serial END INTO closed
            FROM cp6_wms_ctrl_v3.gates WHERE tenant_id=tenant AND warehouse=wh ORDER BY sequence DESC LIMIT 1;
            IF closed OR (wh IS NULL AND EXISTS(SELECT FROM cp6_wms_ctrl_v3.gates WHERE tenant_id=tenant))
                THEN RAISE EXCEPTION 'FEATURE-DRAIN-REQUIRED'; END IF;
            IF TG_OP='UPDATE' AND TG_TABLE_NAME IN ('T_StockSerial','T_LogisticsUnit','T_MobileTask','T_MobileTaskReservation','T_LabelJob') THEN
                SELECT CASE WHEN movement THEN block_move ELSE block_serial END INTO closed
                FROM cp6_wms_ctrl_v3.gates WHERE tenant_id=OLD."TenantId" AND warehouse=OLD."WarehouseCd" ORDER BY sequence DESC LIMIT 1;
                IF closed THEN RAISE EXCEPTION 'FEATURE-DRAIN-REQUIRED'; END IF;
            END IF;
            RETURN NEW;
        END $$;
        CREATE TRIGGER control_admission BEFORE INSERT ON cp6_mobile_work_v3.entries
            FOR EACH ROW EXECUTE FUNCTION cp6_wms_ctrl_v3.admit();
        DO $writers$
        DECLARE target text;
        BEGIN
            FOREACH target IN ARRAY ARRAY['T_LabelJob','T_MobileTask','T_MobileTaskReservation','T_StockSerial',
                'T_StockSerialTransaction','T_LogisticsUnit','T_LpnContent','T_LpnEvent'] LOOP
                EXECUTE format('CREATE TRIGGER control_admission BEFORE INSERT OR UPDATE ON public.%I FOR EACH ROW EXECUTE FUNCTION cp6_wms_ctrl_v3.admit()',target);
            END LOOP;
        END $writers$;

        -- 清除默认权限后，仅用原业务表与命令原件的直接 ACL 交集。专业输入对消费方只读。
        REVOKE ALL ON ALL FUNCTIONS IN SCHEMA cp6_wms_ctrl_v3 FROM PUBLIC;
        REVOKE ALL ON ALL TABLES IN SCHEMA cp6_wms_ctrl_v3 FROM PUBLIC;
        REVOKE ALL ON cp6_authentication_v1.wms_delegations FROM PUBLIC;
        DO $acl$
        DECLARE r record; target text;
        BEGIN
            FOR r IN SELECT DISTINCT rolname FROM pg_roles WHERE oid<>current_user::regrole AND
                (oid IN (SELECT (aclexplode(relacl)).grantee FROM pg_class WHERE relnamespace='cp6_wms_ctrl_v3'::regnamespace
                    OR oid='cp6_authentication_v1.wms_delegations'::regclass)
                OR oid IN (SELECT (aclexplode(proacl)).grantee FROM pg_proc WHERE pronamespace='cp6_wms_ctrl_v3'::regnamespace)
                OR oid IN (SELECT (aclexplode(nspacl)).grantee FROM pg_namespace WHERE nspname='cp6_wms_ctrl_v3')) LOOP
                EXECUTE format('REVOKE ALL ON SCHEMA cp6_wms_ctrl_v3 FROM %I',r.rolname);
                EXECUTE format('REVOKE ALL ON ALL TABLES IN SCHEMA cp6_wms_ctrl_v3 FROM %I',r.rolname);
                EXECUTE format('REVOKE ALL ON ALL FUNCTIONS IN SCHEMA cp6_wms_ctrl_v3 FROM %I',r.rolname);
                EXECUTE format('REVOKE ALL ON cp6_authentication_v1.wms_delegations FROM %I',r.rolname);
            END LOOP;
            FOR r IN SELECT DISTINCT p.rolname,c.relname,a.privilege_type AS privilege
              FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a JOIN pg_roles p ON p.oid=a.grantee
              JOIN pg_class j ON j.oid='cp6_main_owner_v1.operations'::regclass
              CROSS JOIN LATERAL aclexplode(j.relacl) b
              WHERE c.oid IN ('public."T_WmsRoleScope"'::regclass,'public."T_WmsFeatureFlagChange"'::regclass)
                AND a.grantee=b.grantee AND a.privilege_type=b.privilege_type AND a.privilege_type IN ('SELECT','INSERT')
                AND a.grantee<>c.relowner LOOP
                EXECUTE format('GRANT USAGE ON SCHEMA cp6_wms_ctrl_v3 TO %I',r.rolname);
                IF r.relname='T_WmsRoleScope' THEN
                    EXECUTE format('GRANT %s ON cp6_wms_ctrl_v3.scope_events TO %I',r.privilege,r.rolname);
                    IF r.privilege='SELECT' THEN
                        EXECUTE format('GRANT SELECT ON cp6_authentication_v1.wms_delegations TO %I',r.rolname);
                    END IF;
                ELSE
                    FOREACH target IN ARRAY ARRAY['events','contexts','outbox','attempts','gates'] LOOP
                        EXECUTE format('GRANT %s ON cp6_wms_ctrl_v3.%I TO %I',r.privilege,target,r.rolname);
                    END LOOP;
                    IF r.privilege='SELECT' THEN
                        EXECUTE format('GRANT SELECT ON cp6_wms_ctrl_v3.inputs TO %I',r.rolname);
                        EXECUTE format('GRANT EXECUTE ON FUNCTION cp6_wms_ctrl_v3.committed(xid) TO %I',r.rolname);
                    END IF;
                END IF;
            END LOOP;
        END $acl$;
        """);

    protected override void Down(MigrationBuilder migration) => throw new NotSupportedException("仓库控制原件仅允许前滚。");
}
