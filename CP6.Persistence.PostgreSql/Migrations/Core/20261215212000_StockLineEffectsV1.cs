using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261215212000_StockLineEffectsV1")]
public sealed class StockLineEffectsV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        -- 一行的两腿已由互反外键绑定。纠正行的第 n 腿反向引用原行的第 1-n 腿。
        -- 用 UTC 的 100 纳秒刻度保留原 DateTimeOffset 精度，避免月末最后一个刻度进位。
        CREATE TABLE cp6_stock_posting_v1.line_effects(
          tenant_id uuid NOT NULL, terminal_owner text NOT NULL, terminal_id uuid NOT NULL, line_key text COLLATE "C" NOT NULL,
          ordinal integer NOT NULL DEFAULT 0 CHECK(ordinal=0),
          effective_utc_ticks bigint CHECK(effective_utc_ticks BETWEEN 1 AND 3155378975999999999),
          reverses_owner text, reverses_id uuid, reverses_line_key text COLLATE "C",
          writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
          PRIMARY KEY(tenant_id,terminal_owner,terminal_id,line_key),
          CHECK(num_nonnulls(reverses_owner,reverses_id,reverses_line_key) IN (0,3)),
          CHECK(reverses_id IS NULL OR (terminal_owner,terminal_id)<>(reverses_owner,reverses_id)),
          FOREIGN KEY(tenant_id,terminal_owner,terminal_id,line_key,ordinal) REFERENCES cp6_stock_posting_v1.legs,
          FOREIGN KEY(tenant_id,reverses_owner,reverses_id,reverses_line_key,ordinal) REFERENCES cp6_stock_posting_v1.legs
        );
        REVOKE ALL ON cp6_stock_posting_v1.line_effects FROM PUBLIC;
        DO $acl$
        DECLARE r record;
        BEGIN
          FOR r IN SELECT DISTINCT p.rolname FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
            JOIN pg_roles p ON p.oid=a.grantee
            WHERE c.oid='cp6_stock_posting_v1.line_effects'::regclass AND a.grantee<>c.relowner
          LOOP
            EXECUTE format('REVOKE ALL ON cp6_stock_posting_v1.line_effects FROM %I',r.rolname);
          END LOOP;
          FOR r IN SELECT p.rolname,a.privilege_type FROM pg_class c
            CROSS JOIN LATERAL aclexplode(c.relacl) a JOIN pg_roles p ON p.oid=a.grantee
            WHERE c.oid='cp6_stock_posting_v1.legs'::regclass AND a.grantee<>c.relowner
              AND a.privilege_type IN ('SELECT','INSERT')
          LOOP
            EXECUTE format('GRANT %s ON cp6_stock_posting_v1.line_effects TO %I',r.privilege_type,r.rolname);
          END LOOP;
        END $acl$;

        -- 仅迁移期间解码原件。缺失、不可解析或不唯一的原件均不产生业务时间证明。
        CREATE FUNCTION pg_temp.stock_body(b bytea) RETURNS jsonb LANGUAGE plpgsql STRICT AS $body$
        BEGIN
          RETURN convert_from(b,'UTF8')::jsonb;
        EXCEPTION WHEN data_exception THEN RETURN NULL;
        END $body$;
        CREATE FUNCTION pg_temp.stock_ticks(v text) RETURNS bigint LANGUAGE plpgsql STRICT AS $ticks$
        DECLARE n bigint;
        BEGIN
          IF v !~ '^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}([.][0-9]{1,7})?(Z|[+-][0-9]{2}:[0-9]{2})$'
            THEN RETURN NULL; END IF;
          n := (extract(epoch FROM regexp_replace(v,'[.][0-9]+','')::timestamptz)::bigint + 62135596800) * 10000000
               + rpad(coalesce(substring(v FROM '[.]([0-9]+)'),''),7,'0')::bigint;
          RETURN CASE WHEN n BETWEEN 1 AND 3155378975999999999 THEN n END;
        EXCEPTION WHEN data_exception THEN RETURN NULL;
        END $ticks$;

        WITH documents AS MATERIALIZED (
          SELECT r.tenant_id,r.owner AS terminal_owner,r.terminal_id,pg_temp.stock_body(r.original_intent) AS doc
          FROM cp6_stock_posting_v1.results r WHERE r.owner='WMS-STOCK-01'
          UNION ALL
          SELECT w.tenant_id,d.body#>>'{definition,owner}',w.work_id,d.body->'stock'
          FROM cp6_return_disposition_v2.works w CROSS JOIN LATERAL (SELECT pg_temp.stock_body(w.body) AS body) d
          WHERE w.state='APPLIED'
        ), evidence AS (
          SELECT d.tenant_id,d.terminal_owner,d.terminal_id,part->>'clientLineKey' AS line_key,
            pg_temp.stock_ticks(d.doc#>>'{manifest,occurredAt}') AS ticks
          FROM documents d
          CROSS JOIN LATERAL jsonb_path_query(d.doc,'strict $.manifest.parts[*]', '{}',true) part
          JOIN LATERAL jsonb_path_query(d.doc,'strict $.request.data.lines[*]', '{}',true) line
            ON line->>'clientLineKey'=part->>'clientLineKey'
          WHERE d.doc#>>'{manifest,schema}'='STK-SOURCE-EXECUTION-1'
            AND pg_temp.stock_ticks(d.doc#>>'{manifest,occurredAt}')=pg_temp.stock_ticks(d.doc#>>'{request,occurredAt}')
          UNION ALL
          SELECT p.tenant_id,'WMS-IN-01',p.plan_id,
            CASE WHEN pg_input_is_valid(i->>'lineId','uuid') THEN (i->>'lineId')::uuid::text END,
            pg_temp.stock_ticks(i->>'occurredAt')
          FROM cp6_stock_return_v1.plans p CROSS JOIN LATERAL (SELECT pg_temp.stock_body(p.body) AS doc) d
          CROSS JOIN LATERAL jsonb_path_query(d.doc,'strict $.lines[*].line.input','{}',true) i
          WHERE d.doc->>'sourceContract'='STK-QUANTITY-SOURCE/1'
            AND CASE WHEN pg_input_is_valid(d.doc->>'id','uuid') THEN (d.doc->>'id')::uuid END=p.plan_id
        )
        INSERT INTO cp6_stock_posting_v1.line_effects(tenant_id,terminal_owner,terminal_id,line_key,effective_utc_ticks)
          SELECT tenant_id,terminal_owner,terminal_id,line_key,min(ticks)
          FROM evidence JOIN cp6_stock_posting_v1.legs USING(tenant_id,terminal_owner,terminal_id,line_key)
          JOIN cp6_stock_posting_v1.executions USING(tenant_id,terminal_owner,terminal_id)
          WHERE ordinal=0 AND write_kind='POSTING'
          GROUP BY tenant_id,terminal_owner,terminal_id,line_key HAVING count(*)=1 AND min(ticks) IS NOT NULL;

        -- 旧纠正必须提供完整原流水集合，且原行、单位、反向账户和区间均能对应。
        WITH targets AS (
          SELECT r.tenant_id,r.owner AS terminal_owner,r.terminal_id,
            ARRAY[CASE WHEN pg_input_is_valid(c->>'originalMovement','uuid') THEN (c->>'originalMovement')::uuid END] AS ids,
            CASE WHEN pg_input_is_valid(c->>'originalOperation','uuid') THEN (c->>'originalOperation')::uuid END AS original_id
          FROM cp6_stock_posting_v1.results r
          CROSS JOIN LATERAL (SELECT pg_temp.stock_body(r.original_intent)->'claimCorrection' AS c) d
          WHERE r.owner='WMS-STOCK-01' AND c IS NOT NULL
          UNION ALL
          SELECT p.tenant_id,'WMS_CORRECTION',p.proposal_id,
            ARRAY(SELECT CASE WHEN pg_input_is_valid(v#>>'{}','uuid') THEN (v#>>'{}')::uuid END
              FROM jsonb_path_query(pg_temp.stock_body(p.body),'strict $.target.movementIds[*]','{}',true) v ORDER BY 1),NULL
          FROM cp6_return_correction_v1.proposals p WHERE p.state='POSTED'
        )
        INSERT INTO cp6_stock_posting_v1.line_effects(tenant_id,terminal_owner,terminal_id,line_key,effective_utc_ticks,
          reverses_owner,reverses_id,reverses_line_key)
        SELECT t.tenant_id,t.terminal_owner,t.terminal_id,l.line_key,b.effective_utc_ticks,o.terminal_owner,o.terminal_id,o.line_key
        FROM targets t JOIN cp6_stock_posting_v1.executions e USING(tenant_id,terminal_owner,terminal_id)
        JOIN cp6_stock_posting_v1.legs l USING(tenant_id,terminal_owner,terminal_id)
        JOIN cp6_stock_posting_v1.legs o ON o.tenant_id=t.tenant_id AND o.movement_id=t.ids[1]
        LEFT JOIN cp6_stock_posting_v1.line_effects b ON (b.tenant_id,b.terminal_owner,b.terminal_id,b.line_key)=
          (o.tenant_id,o.terminal_owner,o.terminal_id,o.line_key)
        WHERE e.write_kind='CORRECTION_APPLY' AND l.ordinal=0 AND o.unit_digest=l.unit_digest
          AND (t.terminal_owner='WMS_CORRECTION' OR (o.terminal_owner='WMS-STOCK-01' AND o.terminal_id=t.original_id))
          AND t.ids=ARRAY(SELECT x.movement_id FROM cp6_stock_posting_v1.legs x
            WHERE (x.tenant_id,x.terminal_owner,x.terminal_id,x.line_key)=(o.tenant_id,o.terminal_owner,o.terminal_id,o.line_key)
              AND x.movement_id IS NOT NULL ORDER BY 1)
          AND (SELECT count(DISTINCT r.ordinal)=2 AND sum(r.range_to-r.range_from)=-2*l.delta
                AND bool_and(EXISTS(SELECT FROM cp6_stock_posting_v1.root_legs a
                  WHERE (a.tenant_id,a.terminal_owner,a.terminal_id,a.line_key)=(o.tenant_id,o.terminal_owner,o.terminal_id,o.line_key)
                    AND a.ordinal=1-r.ordinal AND a.root_id=r.root_id AND a.account_digest=r.account_digest
                    AND a.range_from<=r.range_from AND a.range_to>=r.range_to))
              FROM cp6_stock_posting_v1.root_legs r WHERE (r.tenant_id,r.terminal_owner,r.terminal_id,r.line_key)=
                (l.tenant_id,l.terminal_owner,l.terminal_id,l.line_key));
        DROP FUNCTION pg_temp.stock_ticks(text);
        DROP FUNCTION pg_temp.stock_body(bytea);
        CREATE TRIGGER immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_stock_posting_v1.line_effects
          FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable();
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("库存业务有效时间和原腿关系必须保留，迁移只支持前滚。");
}
