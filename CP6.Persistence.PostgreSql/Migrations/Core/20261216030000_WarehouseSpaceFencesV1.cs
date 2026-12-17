using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261216030000_WarehouseSpaceFencesV1")]
public sealed class WarehouseSpaceFencesV1 : Migration
{
    private const string SpaceConsumers =
        "ARRAY['Space_DispatchRecommendation','Space_LocationExternalBinding','Space_PutawayRecommendation']";

    private const string SpaceInstalled = $"""
        to_regclass('public."__EFMigrationsHistory_Space"') IS NOT NULL
        OR EXISTS(SELECT FROM cp6_warehouse_draft_v1.consumer_fences WHERE table_name=ANY({SpaceConsumers}))
        """;

    // 安装和运行时都在锁表后核对实际列，不能用已漂移的登记反推预期形状。
    private const string InvalidSpaceTable = """
        NOT EXISTS (SELECT FROM pg_catalog.pg_class WHERE oid=target AND relkind='r')
          OR NOT EXISTS (SELECT FROM pg_catalog.pg_attribute WHERE attrelid=target
            AND attname='TenantId' AND atttypid='uuid'::regtype AND NOT attisdropped AND attnotnull)
          OR NOT EXISTS (SELECT FROM pg_catalog.pg_attribute WHERE attrelid=target
            AND attname='WarehouseCode' AND atttypid='bpchar'::regtype AND NOT attisdropped AND attnotnull)
          OR (SELECT array_agg(attname::text ORDER BY attname) FROM pg_catalog.pg_attribute
              WHERE attrelid=target AND NOT attisdropped AND attname ~ 'Warehouse(Cd|Code|Id)$')
              IS DISTINCT FROM ARRAY['WarehouseCode']
        """;

    // 两条迁移链中后到的一方负责安装。只补登记与触发器均不存在的已知消费者。
    internal const string InstallSql = $"""
        DO $install$
        DECLARE
          consumer text;
          target regclass;
          expected text[] := ARRAY['WarehouseCode'];
        BEGIN
          IF to_regclass('cp6_warehouse_draft_v1.consumer_fences') IS NULL
              OR to_regclass('public."__EFMigrationsHistory_Space"') IS NULL THEN
            RETURN;
          END IF;
          IF NOT EXISTS (SELECT FROM public."__EFMigrationsHistory_Space"
              WHERE "MigrationId"='20261002161945_PostgreSqlSpaceBaselineV1') THEN
            RETURN;
          END IF;
          FOREACH consumer IN ARRAY {SpaceConsumers} LOOP
            target := to_regclass(format('public.%I',consumer));
            IF target IS NULL THEN
              RAISE EXCEPTION 'WAREHOUSE_USE_FENCE_UNAVAILABLE' USING ERRCODE='23514';
            END IF;
            EXECUTE format('LOCK TABLE public.%I IN SHARE ROW EXCLUSIVE MODE',consumer);
            IF {InvalidSpaceTable} THEN
              RAISE EXCEPTION 'WAREHOUSE_USE_FENCE_UNAVAILABLE' USING ERRCODE='23514';
            END IF;

            IF NOT EXISTS (SELECT FROM cp6_warehouse_draft_v1.consumer_fences WHERE table_name=consumer)
              AND NOT EXISTS (SELECT FROM pg_catalog.pg_trigger WHERE tgrelid=target AND tgname='warehouse_draft_use') THEN
              EXECUTE format('CREATE TRIGGER warehouse_draft_use BEFORE INSERT OR UPDATE ON public.%I
                FOR EACH ROW EXECUTE FUNCTION cp6_warehouse_draft_v1.use_guard(''WarehouseCode'')',consumer);
              INSERT INTO cp6_warehouse_draft_v1.consumer_fences(table_name,columns) VALUES(consumer,expected);
            ELSIF NOT EXISTS (
              SELECT FROM cp6_warehouse_draft_v1.consumer_fences f JOIN pg_catalog.pg_trigger g ON g.tgrelid=target
              WHERE f.table_name=consumer AND f.columns=expected AND g.tgname='warehouse_draft_use'
                AND g.tgenabled IN ('O','A') AND g.tgtype=23 AND g.tgqual IS NULL AND g.tgattr=''::int2vector
                AND g.tgfoid='cp6_warehouse_draft_v1.use_guard()'::regprocedure AND g.tgnargs=1
                AND g.tgargs=convert_to('WarehouseCode','UTF8')||decode('00','hex')) THEN
              RAISE EXCEPTION 'WAREHOUSE_USE_FENCE_UNAVAILABLE' USING ERRCODE='23514';
            END IF;
          END LOOP;
        END $install$;
        """;

    // 即使唯一的匹配列或整表消失，必需表仍须进入循环。保留全库正向扫描和按表名加锁的顺序。
    private const string WarehouseConsumers = $"""
        WITH actual AS (
          SELECT c.table_name::text AS table_name,array_agg(c.column_name::text ORDER BY c.column_name) AS cols
          FROM information_schema.columns c JOIN information_schema.tables t USING(table_schema,table_name)
          WHERE c.table_schema='public' AND t.table_type='BASE TABLE'
            AND c.table_name NOT IN ('T_Warehouse','T_WmsRoleScope')
            AND c.column_name ~ 'Warehouse(Cd|Code|Id)$'
            AND EXISTS(SELECT FROM information_schema.columns x WHERE x.table_schema=c.table_schema
              AND x.table_name=c.table_name AND x.column_name='TenantId') GROUP BY c.table_name
        ), required AS (
          SELECT unnest({SpaceConsumers}) AS table_name
          WHERE {SpaceInstalled}
        )
        SELECT table_name,actual.cols,required.table_name IS NOT NULL AS is_space
        FROM actual FULL JOIN required USING(table_name) ORDER BY table_name
        """;

    private const string InvalidWarehouseFence = $"""
        (r.is_space AND ({InvalidSpaceTable}))
        OR NOT EXISTS(SELECT FROM cp6_warehouse_draft_v1.consumer_fences f
          JOIN pg_catalog.pg_trigger g ON g.tgrelid=target
          WHERE f.table_name=r.table_name AND f.columns=r.cols AND g.tgname='warehouse_draft_use'
            AND g.tgenabled IN ('O','A') AND g.tgfoid='cp6_warehouse_draft_v1.use_guard()'::regprocedure
            AND g.tgtype=23 AND g.tgqual IS NULL AND g.tgattr=''::int2vector
            AND g.tgnargs=cardinality(r.cols) AND g.tgargs=(
              SELECT string_agg(convert_to(v,'UTF8')||decode('00','hex'),''::bytea ORDER BY n)
              FROM unnest(r.cols) WITH ORDINALITY a(v,n)))
        """;

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql(InstallSql);
        // 原地替换保留函数身份和原 ACL，业务请求只核对实际清单，不做动态登记。
        migrationBuilder.Sql($"""
            CREATE OR REPLACE FUNCTION cp6_warehouse_draft_v1.reserve_code(tenant uuid, code text)
             RETURNS boolean
             LANGUAGE plpgsql
             SET search_path TO 'pg_catalog'
            AS $function$
            DECLARE r record; target regclass; col text; collision boolean := false;
            BEGIN
              FOR r IN {WarehouseConsumers}
              LOOP
                IF r.cols IS NULL THEN
                  RAISE EXCEPTION 'WAREHOUSE_USE_FENCE_UNAVAILABLE' USING ERRCODE='23514'; END IF;
                EXECUTE format('LOCK TABLE public.%I IN SHARE MODE',r.table_name);
                target := to_regclass(format('public.%I',r.table_name));
                IF {InvalidWarehouseFence} THEN
                  RAISE EXCEPTION 'WAREHOUSE_USE_FENCE_UNAVAILABLE' USING ERRCODE='23514'; END IF;
                -- 旧码冲突不能遮蔽排序靠后的围栏缺口。
                IF collision THEN CONTINUE; END IF;
                FOREACH col IN ARRAY r.cols LOOP
                  IF col LIKE '%WarehouseId' THEN CONTINUE; END IF;
                  EXECUTE format('SELECT EXISTS(SELECT FROM public.%I WHERE "TenantId"=$1 AND %I=$2::bpchar)',r.table_name,col)
                    INTO collision USING tenant,code;
                  EXIT WHEN collision;
                END LOOP;
              END LOOP;
              RETURN NOT collision;
            END $function$;

            CREATE OR REPLACE FUNCTION cp6_location_draft_v1.ready()
             RETURNS boolean
             LANGUAGE plpgsql
             SET search_path TO 'pg_catalog'
            AS $function$
            DECLARE r record; target regclass; BEGIN
              IF NOT cp6_location_hierarchy_v1.ready() OR EXISTS(SELECT FROM (VALUES
                ('cp6_location_draft_v1.locations','location_draft_protect','cp6_location_draft_v1.protect()'),
                ('cp6_location_draft_v1.locations','location_draft_no_truncate','cp6_location_draft_v1.protect()'),
                ('cp6_location_draft_v1.locations','location_draft_original','cp6_location_draft_v1.original()'),
                ('public."T_Location"','location_draft_native','cp6_location_draft_v1.native_guard()'),
                ('public."T_Location"','location_draft_native_truncate','cp6_location_draft_v1.native_guard()'),
                ('public."T_Location"','location_draft_name_original','cp6_location_draft_v1.name_original()'),
                ('cp6_warehouse_draft_v1.warehouses','warehouse_draft_protect','cp6_warehouse_draft_v1.protect()'),
                ('cp6_warehouse_draft_v1.warehouses','warehouse_draft_no_truncate','cp6_warehouse_draft_v1.protect()'),
                ('cp6_warehouse_draft_v1.warehouses','warehouse_draft_original','cp6_warehouse_draft_v1.original()'),
                ('public."T_Warehouse"','warehouse_draft_change','cp6_warehouse_draft_v1.warehouse_change()'),
                ('public."T_Warehouse"','warehouse_draft_truncate','cp6_warehouse_draft_v1.warehouse_change()'),
                ('public."T_Warehouse"','warehouse_draft_creation','cp6_warehouse_draft_v1.creation()')) t(tbl,name,fn)
                WHERE NOT EXISTS(SELECT FROM pg_trigger g WHERE g.tgrelid=to_regclass(t.tbl) AND g.tgname=t.name
                  AND g.tgenabled IN('O','A') AND g.tgfoid=to_regprocedure(t.fn))) THEN RETURN false;END IF;
              FOR r IN {WarehouseConsumers}
              LOOP
                IF r.cols IS NULL THEN RETURN false; END IF;
                EXECUTE format('LOCK TABLE public.%I IN SHARE MODE',r.table_name);
                target := to_regclass(format('public.%I',r.table_name));
                IF {InvalidWarehouseFence} THEN RETURN false; END IF;
              END LOOP;
              -- Space 的模型、外部绑定和回执是源数据。仅在安装了该模块时逐列纳入核对。
              IF EXISTS(SELECT FROM (
                SELECT c.table_name,array_agg(c.column_name::text ORDER BY c.column_name) cols FROM information_schema.columns c
                WHERE c.table_schema='public' AND c.column_name ~ 'Location(Cd|Code|Id)$' AND EXISTS(SELECT FROM information_schema.columns x
                  WHERE x.table_schema=c.table_schema AND x.table_name=c.table_name AND x.column_name='TenantId') GROUP BY c.table_name
              ) actual FULL JOIN (
                VALUES
                ('Space_Location',ARRAY['LocationCode']::text[]),
                ('T_BarcodeAlias',ARRAY['LocationCd']::text[]),
                ('T_CrossDockOrder',ARRAY['TempLocationCd']::text[]),
                ('T_InboundOrderDetail',ARRAY['ExpectedLocationCd']::text[]),
                ('T_InboundReceiptDetail',ARRAY['LocationCd']::text[]),
                ('T_InkLot',ARRAY['LocationCd']::text[]),
                ('T_IotSensor',ARRAY['LocationCd']::text[]),
                ('T_KitOrder',ARRAY['KitLocationCd']::text[]),
                ('T_Location',ARRAY['LocationCd','ParentLocationCd']::text[]),
                ('T_LogisticsUnit',ARRAY['LocationCd']::text[]),
                ('T_MobileTask',ARRAY['FromLocationCd','ToLocationCd']::text[]),
                ('T_MobileTaskReservation',ARRAY['FromLocationCd','ToLocationCd']::text[]),
                ('T_OutboundOrderDetail',ARRAY['LocationCd']::text[]),
                ('T_Pallet',ARRAY['LocationCd']::text[]),
                ('T_PaperRoll',ARRAY['LocationCd']::text[]),
                ('T_PlateMoldStock',ARRAY['LocationCd']::text[]),
                ('T_RemnantMaterial',ARRAY['LocationCd']::text[]),
                ('T_ReplenishOrder',ARRAY['FromLocationCd','ToLocationCd']::text[]),
                ('T_RmaDetail',ARRAY['DestLocationCd']::text[]),
                ('T_SampleStock',ARRAY['LocationCd']::text[]),
                ('T_Stock',ARRAY['LocationCd']::text[]),
                ('T_StockSerial',ARRAY['LocationCd']::text[]),
                ('T_StockSerialTransaction',ARRAY['FromLocationCd','ToLocationCd']::text[]),
                ('T_StockTakeDetail',ARRAY['LocationCd']::text[]),
                ('T_StockTransaction',ARRAY['CounterLocationCd','LocationCd']::text[]),
                ('T_WcsTask',ARRAY['FromLocationCd','ToLocationCd']::text[]),
                ('T_WmsBin',ARRAY['LocationCode']::text[])
                UNION ALL
                SELECT * FROM (VALUES
                  ('Space_LocationExternalBinding',ARRAY['ExternalLocationId']),
                  ('Space_LocationRevision',ARRAY['LocationCode']),
                  ('Space_WmsAdoption',ARRAY['BoundLocationCode','ExternalLocationId','WmsLocationCode']),
                  ('Space_WmsReceipt',ARRAY['ExternalLocationId','LocationCode'])
                ) space_columns
                WHERE {SpaceInstalled}
              ) expected(table_name,cols) USING(table_name)
                WHERE actual.cols IS DISTINCT FROM expected.cols) THEN RETURN false;END IF;
              FOR r IN SELECT * FROM (VALUES('T_InkLot',ARRAY['LocationCd']),('T_BarcodeAlias',ARRAY['LocationCd','TargetKey']),
                ('T_InboundOrderDetail',ARRAY['ExpectedLocationCd']),('T_InboundReceiptDetail',ARRAY['LocationCd']),('T_RmaDetail',ARRAY['DestLocationCd'])) f(tbl,cols)
              LOOP
                EXECUTE format('LOCK TABLE public.%I IN SHARE MODE',r.tbl);
                IF NOT EXISTS(SELECT FROM pg_trigger g WHERE g.tgrelid=to_regclass(format('public.%I',r.tbl))
                  AND g.tgname='location_draft_unscoped' AND g.tgenabled IN('O','A') AND g.tgtype=23
                  AND g.tgfoid='cp6_location_draft_v1.unscoped_use()'::regprocedure AND g.tgnargs=cardinality(r.cols)
                  AND g.tgargs=(SELECT string_agg(convert_to(v,'UTF8')||decode('00','hex'),''::bytea ORDER BY n) FROM unnest(r.cols) WITH ORDINALITY a(v,n))) THEN RETURN false;END IF;
              END LOOP;
              RETURN EXISTS(SELECT FROM pg_index WHERE indexrelid=to_regclass('public."IX_T_Location_TenantId_WarehouseCd_LocationCd"') AND indisunique AND indisvalid)
                 AND EXISTS(SELECT FROM pg_index WHERE indexrelid=to_regclass('public."IX_T_Location_LocationCd"') AND indisunique AND indisvalid AND indpred IS NOT NULL);
            END $function$;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
        => throw new NotSupportedException("仓库消费者登记仅支持前滚修复。");
}
