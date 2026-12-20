using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261220001000_CreditBookingsV1")]
public sealed class CreditBookingsV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        -- 每个伙伴的串行后继同时是投递依据。只追加，不在原结果中覆写状态。
        CREATE TABLE cp6_fin_credit_v1.booking_events (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, partner_id uuid NOT NULL,
            revision bigint NOT NULL CHECK(revision>0), operation_id uuid NOT NULL, actor_id uuid NOT NULL,
            kind text NOT NULL CHECK(kind IN ('WRITE','SALES_REDUCTION','AR_FINAL_POST','ADMIN')),
            order_id uuid, reservation_id uuid, exception_id uuid, retired_id uuid,
            body bytea NOT NULL CHECK(octet_length(body)>0), digest bytea NOT NULL CHECK(sha256(body)=digest),
            recorded_xact xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY(tenant_id,ledger_id,partner_id,revision), UNIQUE(tenant_id,operation_id),
            FOREIGN KEY(tenant_id,ledger_id) REFERENCES cp6_fin_credit_v1.scope_roots
        );
        CREATE INDEX booking_reservation ON cp6_fin_credit_v1.booking_events(tenant_id,ledger_id,reservation_id,revision DESC)
            WHERE reservation_id IS NOT NULL;
        CREATE INDEX booking_exception ON cp6_fin_credit_v1.booking_events(tenant_id,ledger_id,exception_id,revision DESC)
            WHERE exception_id IS NOT NULL;
        CREATE TABLE cp6_fin_credit_v1.booking_outbox (
            tenant_id uuid NOT NULL, operation_id uuid NOT NULL, owner text NOT NULL,
            payload bytea NOT NULL, digest bytea NOT NULL CHECK(sha256(payload)=digest),
            PRIMARY KEY(tenant_id,operation_id,owner),
            FOREIGN KEY(tenant_id,operation_id) REFERENCES cp6_fin_credit_v1.booking_events(tenant_id,operation_id)
        );
        -- 最终参加在第一笔跨域写入前登记。若外层误吞错误，提交时也不能留下孤立的外围写入。
        CREATE TABLE cp6_fin_credit_v1.final_claims (
            tenant_id uuid NOT NULL, operation_id uuid NOT NULL,
            owner text NOT NULL CHECK(owner='FIN-CREDIT'),
            PRIMARY KEY(tenant_id,operation_id),
            FOREIGN KEY(tenant_id,operation_id,owner) REFERENCES cp6_fin_credit_v1.booking_outbox
                DEFERRABLE INITIALLY DEFERRED
        );
        CREATE TABLE cp6_fin_credit_v1.writer_epochs (
            tenant_id uuid NOT NULL, partner_id uuid NOT NULL, ledger_id uuid NOT NULL, customer_key text COLLATE "C" NOT NULL,
            epoch bigint NOT NULL CHECK(epoch>0), state text NOT NULL CHECK(state IN ('PREPARED','ACTIVATING','ACTIVE','ROLLED_BACK','SEALED')),
            effect_count bigint NOT NULL DEFAULT 0 CHECK(effect_count>=0),
            manifest_digest text NOT NULL, deadline timestamptz NOT NULL, operation_id uuid NOT NULL,
            PRIMARY KEY(tenant_id,partner_id), UNIQUE(tenant_id,customer_key),
            FOREIGN KEY(tenant_id,ledger_id) REFERENCES cp6_fin_credit_v1.scope_roots
        );
        CREATE FUNCTION cp6_fin_credit_v1.capture_booking() RETURNS trigger
        LANGUAGE plpgsql SET search_path=pg_catalog,pg_temp AS $f$
        BEGIN
            NEW.recorded_xact:=pg_current_xact_id();
            IF NEW.kind<>'ADMIN' THEN
                UPDATE cp6_fin_credit_v1.writer_epochs SET effect_count=effect_count+1
                 WHERE (tenant_id,ledger_id,partner_id)=(NEW.tenant_id,NEW.ledger_id,NEW.partner_id)
                   AND state IN ('ACTIVE','SEALED');
                IF NOT FOUND THEN RAISE EXCEPTION 'CREDIT_WRITER_INACTIVE' USING ERRCODE='23514'; END IF;
            END IF;
            IF NEW.revision<>coalesce((SELECT max(revision) FROM cp6_fin_credit_v1.booking_events
                WHERE (tenant_id,ledger_id,partner_id)=(NEW.tenant_id,NEW.ledger_id,NEW.partner_id)),0)+1 THEN
                RAISE EXCEPTION 'CREDIT_BOOKING_STALE' USING ERRCODE='40001';
            END IF;
            RETURN NEW;
        END $f$;
        CREATE TRIGGER booking_capture BEFORE INSERT ON cp6_fin_credit_v1.booking_events
            FOR EACH ROW EXECUTE FUNCTION cp6_fin_credit_v1.capture_booking();
        CREATE TRIGGER booking_original BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_fin_credit_v1.booking_events
            FOR EACH STATEMENT EXECUTE FUNCTION cp6_main_owner_v1.immutable();
        CREATE TRIGGER booking_final_claim BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_fin_credit_v1.final_claims
            FOR EACH STATEMENT EXECUTE FUNCTION cp6_main_owner_v1.immutable();
        CREATE TRIGGER booking_message BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_fin_credit_v1.booking_outbox
            FOR EACH STATEMENT EXECUTE FUNCTION cp6_main_owner_v1.immutable();

        -- 兼容写者以旧、新两端客户为准。共享许可持到事务结束，激活须排空在途许可。
        CREATE FUNCTION cp6_fin_credit_v1.fence_legacy() RETURNS trigger
        LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $f$
        DECLARE item jsonb; customer text; tenant uuid; current_state text;
        BEGIN
            FOREACH item IN ARRAY ARRAY[to_jsonb(OLD),to_jsonb(NEW)] LOOP
                IF item IS NULL THEN CONTINUE; END IF;
                tenant:=(item->>'TenantId')::uuid;
                IF TG_TABLE_NAME='T_OrderDetail' THEN
                    SELECT rtrim(o."CustomerCd"::text) INTO customer FROM public."T_Order" o
                        WHERE o."TenantId"=tenant AND o."WebOrderNo"=item->>'WebOrderNo';
                ELSE
                    customer:=rtrim(coalesce(item->>'CustomerCd',item->>'CustomerId'));
                END IF;
                SELECT state INTO current_state FROM cp6_fin_credit_v1.writer_epochs
                    WHERE tenant_id=tenant AND customer_key=customer FOR SHARE;
                IF current_state IN ('ACTIVATING','ACTIVE','SEALED') THEN
                    RAISE EXCEPTION 'WRITER_EPOCH_RETIRED' USING ERRCODE='23514';
                END IF;
            END LOOP;
            IF TG_OP='DELETE' THEN RETURN OLD; END IF;
            RETURN NEW;
        END $f$;
        CREATE TRIGGER credit_order_epoch BEFORE INSERT OR UPDATE OR DELETE ON public."T_Order"
            FOR EACH ROW EXECUTE FUNCTION cp6_fin_credit_v1.fence_legacy();
        CREATE TRIGGER credit_line_epoch BEFORE INSERT OR UPDATE OR DELETE ON public."T_OrderDetail"
            FOR EACH ROW EXECUTE FUNCTION cp6_fin_credit_v1.fence_legacy();
        CREATE TRIGGER credit_invoice_epoch BEFORE INSERT OR UPDATE OR DELETE ON public."Fin_ArInvoice"
            FOR EACH ROW EXECUTE FUNCTION cp6_fin_credit_v1.fence_legacy();
        DO $acl$
        DECLARE relation text; holder record;
        BEGIN
            FOREACH relation IN ARRAY ARRAY['booking_events','booking_outbox','writer_epochs','final_claims'] LOOP
                EXECUTE format('ALTER TABLE cp6_fin_credit_v1.%I ENABLE ROW LEVEL SECURITY',relation);
                EXECUTE format('CREATE POLICY booking_tenant ON cp6_fin_credit_v1.%I USING
                    (tenant_id=coalesce((SELECT cp6_fin_credit_v1.runtime_tenant()),tenant_id))',relation);
                EXECUTE format('REVOKE ALL ON cp6_fin_credit_v1.%I FROM PUBLIC',relation);
                FOR holder IN SELECT r.rolname FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                    JOIN pg_roles r ON r.oid=a.grantee WHERE c.oid=('cp6_fin_credit_v1.'||relation)::regclass AND r.oid<>c.relowner
                LOOP
                    EXECUTE format('REVOKE ALL ON cp6_fin_credit_v1.%I FROM %I',relation,holder.rolname);
                END LOOP;
                FOR holder IN SELECT r.rolname,bool_or(c.relname='operations' AND a.privilege_type='INSERT') AS writer
                    FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a JOIN pg_roles r ON r.oid=a.grantee
                    JOIN pg_namespace n ON n.oid=c.relnamespace
                    WHERE c.oid IN ('cp6_fin_credit_v1.exposure_directories'::regclass,'cp6_main_owner_v1.operations'::regclass)
                    AND EXISTS(SELECT FROM aclexplode(coalesce(n.nspacl,acldefault('n',n.nspowner))) s
                        WHERE s.grantee IN (0,a.grantee) AND s.privilege_type='USAGE')
                    GROUP BY r.rolname HAVING count(DISTINCT c.oid) FILTER(WHERE a.privilege_type='SELECT')=2
                LOOP
                    EXECUTE format('GRANT SELECT%s ON cp6_fin_credit_v1.%I TO %I',
                        CASE WHEN NOT holder.writer THEN '' WHEN relation='writer_epochs' THEN ',INSERT,UPDATE' ELSE ',INSERT' END,
                        relation,holder.rolname);
                END LOOP;
            END LOOP;
            FOREACH relation IN ARRAY ARRAY['capture_booking','fence_legacy'] LOOP
                EXECUTE format('REVOKE ALL ON FUNCTION cp6_fin_credit_v1.%I() FROM PUBLIC',relation);
                FOR holder IN SELECT r.rolname FROM pg_proc p CROSS JOIN LATERAL aclexplode(p.proacl) a
                    JOIN pg_roles r ON r.oid=a.grantee WHERE p.oid=('cp6_fin_credit_v1.'||relation||'()')::regprocedure AND r.oid<>p.proowner
                LOOP
                    EXECUTE format('REVOKE ALL ON FUNCTION cp6_fin_credit_v1.%I() FROM %I',relation,holder.rolname);
                END LOOP;
            END LOOP;
        END $acl$;
        INSERT INTO public."Sys_MenuAction" ("Id","MenuId","ActionCode","ActionName","Sort","TenantId","CreateDate")
        SELECT gen_random_uuid(),m."MenuId",a.code,a.label,0,t."Id",LOCALTIMESTAMP
        FROM public."Sys_Menus" m CROSS JOIN public."Sys_Tenants" t
        CROSS JOIN (VALUES ('credit-options-read','读取信用选项'),('credit-reserve','信用预留与释放'),('credit-exception-request','申请信用特批'),
            ('credit-exception-decide','决定与撤销信用特批'),('credit-cutover','管理信用写入切换'),
            ('credit-final','参加信用最终动作')) a(code,label)
        WHERE m."MenuKey"='fin-cost'
        ON CONFLICT ("TenantId","MenuId","ActionCode") DO NOTHING;
        INSERT INTO public."Sys_MenuAction" ("Id","MenuId","ActionCode","ActionName","Sort","TenantId","CreateDate")
        SELECT gen_random_uuid(),m."MenuId",a.code,a.label,0,t."Id",LOCALTIMESTAMP
        FROM public."Sys_Menus" m CROSS JOIN public."Sys_Tenants" t
        CROSS JOIN (VALUES ('confirm','确认销售订单'),('release','释放销售订单'),('ship','授权发运')) a(code,label)
        WHERE m."MenuKey"='erp-order'
        ON CONFLICT ("TenantId","MenuId","ActionCode") DO NOTHING;
        """);

    protected override void Down(MigrationBuilder migrationBuilder)
        => throw new NotSupportedException("信用预留和转移原件只支持前向迁移。");
}
