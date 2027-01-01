using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20270125100000_QuoteOrderEffectFenceV1")]
public sealed class QuoteOrderEffectFenceV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        -- 软引用没有可锁的空行。后续写者共享锁定准确的报价订单头，整单作废排他锁定同一行。
        -- AFTER 读取经过其他触发器处理的最终目标。若曾等待作废提交，锁定读会取得新行或引发序列化失败。
        CREATE FUNCTION cp6_sales_order_draft_v1.guard_quote_effect() RETURNS trigger
        LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $guard$
        DECLARE closed boolean;
        BEGIN
          IF TG_RELID='cp6_fin_credit_v1.booking_events'::regclass THEN
            IF NEW.order_id IS NULL THEN RETURN NULL; END IF;
            SELECT r.discarded INTO closed FROM cp6_sales_order_draft_v1.roots r
              WHERE r.tenant_id=NEW.tenant_id AND r.order_id=NEW.order_id AND r.source_kind='QTN'
              FOR SHARE OF r;
          ELSIF TG_RELID IN ('public."T_WorkOrder"'::regclass,'public."T_OutboundOrder"'::regclass) THEN
            IF NEW."WebOrderNo" IS NULL THEN RETURN NULL; END IF;
            SELECT r.discarded INTO closed FROM public."T_Order" o
              JOIN cp6_sales_order_draft_v1.roots r ON r.tenant_id=o."TenantId" AND r.order_id=o."Id"
              WHERE o."TenantId"=NEW."TenantId" AND o."WebOrderNo"=NEW."WebOrderNo" AND r.source_kind='QTN'
              FOR SHARE OF r;
          ELSE
            RAISE EXCEPTION 'ORDER_DRAFT_EFFECT_UNPROVEN' USING ERRCODE='23514';
          END IF;
          IF closed THEN RAISE EXCEPTION 'ORDER_DRAFT_DISCARDED' USING ERRCODE='23514'; END IF;
          RETURN NULL;
        END $guard$;
        REVOKE ALL ON FUNCTION cp6_sales_order_draft_v1.guard_quote_effect() FROM PUBLIC;
        CREATE TRIGGER guard_quote_effect AFTER INSERT OR UPDATE ON public."T_WorkOrder"
          FOR EACH ROW EXECUTE FUNCTION cp6_sales_order_draft_v1.guard_quote_effect();
        CREATE TRIGGER guard_quote_effect AFTER INSERT OR UPDATE ON public."T_OutboundOrder"
          FOR EACH ROW EXECUTE FUNCTION cp6_sales_order_draft_v1.guard_quote_effect();
        CREATE TRIGGER guard_quote_effect AFTER INSERT ON cp6_fin_credit_v1.booking_events
          FOR EACH ROW EXECUTE FUNCTION cp6_sales_order_draft_v1.guard_quote_effect();
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => throw new NotSupportedException("报价订单后续效果保护只支持前滚。");
}
