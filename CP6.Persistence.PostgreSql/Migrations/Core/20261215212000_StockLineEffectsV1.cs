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
        CREATE FUNCTION pg_temp.stock_inbound_guid(raw_key text) RETURNS uuid LANGUAGE plpgsql IMMUTABLE STRICT AS $guid$
        DECLARE
          spaces constant text := U&'\0020\00A0\1680\2000\2001\2002\2003\2004\2005\2006\2007\2008\2009\200A\2028\2029\202F\205F\3000';
          spelling text COLLATE "C";
          parts text[];
          digits text COLLATE "C";
          part_width integer;
        BEGIN
          IF length(raw_key) NOT BETWEEN 32 AND 64 THEN RETURN NULL; END IF;
          spelling := btrim(raw_key,spaces);
          IF length(spelling)=38 AND (left(spelling,1)||right(spelling,1)) IN ('()','{}') THEN
            spelling := substr(spelling,2,36);
          END IF;
          IF length(spelling)=36 AND spelling ~ '[+xX]' THEN
            spelling := regexp_replace(spelling,'(^|-)([+]?)0[xX]','\1\200','g');
            spelling := regexp_replace(spelling,'(^|-)[+]','\10','g');
          ELSIF spelling LIKE '{%,%}' THEN
            spelling := translate(spelling,spaces,'');
            IF spelling !~ '^[{](0[xX][^,{}]+,){3}[{](0[xX][^,{}]+,){7}0[xX][^,{}]+[}][}]$' THEN RETURN NULL; END IF;
            parts := string_to_array(translate(spelling,'{}',''),',');
            spelling := '';
            FOR part_index IN 1..11 LOOP
              digits := ltrim(regexp_replace(parts[part_index],'^0[xX][+]?(0[xX])?',''),'0');
              IF digits !~ '^[0-9A-Fa-f]{0,8}$' OR (part_index>3 AND length(digits)>2) THEN RETURN NULL; END IF;
              part_width := CASE WHEN part_index=1 THEN 8 WHEN part_index<=3 THEN 4 ELSE 2 END;
              spelling := spelling || lpad(right(digits,part_width),part_width,'0');
            END LOOP;
          END IF;
          IF spelling ~ '^([0-9A-Fa-f]{32}|[0-9A-Fa-f]{8}(-[0-9A-Fa-f]{4}){3}-[0-9A-Fa-f]{12})$' THEN
            RETURN nullif(spelling::uuid,'00000000-0000-0000-0000-000000000000'::uuid);
          END IF;
          RETURN NULL;
        END $guid$;

        WITH documents AS MATERIALIZED (
          SELECT r.tenant_id,r.owner AS terminal_owner,r.terminal_id,pg_temp.stock_body(r.original_intent) AS doc
          FROM cp6_stock_posting_v1.results r WHERE r.owner='WMS-STOCK-01'
          UNION ALL
          SELECT w.tenant_id,d.body#>>'{definition,owner}',w.work_id,d.body->'stock'
          FROM cp6_return_disposition_v2.works w CROSS JOIN LATERAL (SELECT pg_temp.stock_body(w.body) AS body) d
          WHERE w.state='APPLIED'
        ), inbound_inputs AS (
          SELECT p.tenant_id,p.plan_id,
            pg_temp.stock_inbound_guid(i->>'lineId') AS line_id,
            pg_temp.stock_ticks(i->>'occurredAt') AS ticks
          FROM cp6_stock_return_v1.plans p CROSS JOIN LATERAL (SELECT pg_temp.stock_body(p.body) AS doc) d
          CROSS JOIN LATERAL jsonb_path_query(d.doc,'strict $.lines[*].line.input','{}',true) i
          WHERE d.doc->>'sourceContract'='STK-QUANTITY-SOURCE/1'
            AND pg_temp.stock_inbound_guid(d.doc->>'id')=p.plan_id
        ), inbound_legs AS (
          SELECT tenant_id,terminal_id AS plan_id,line_key,
            pg_temp.stock_inbound_guid(line_key) AS line_id
          FROM cp6_stock_posting_v1.legs WHERE terminal_owner='WMS-IN-01' AND ordinal=0
        ), evidence AS (
          SELECT d.tenant_id,d.terminal_owner,d.terminal_id,part->>'clientLineKey' AS line_key,
            pg_temp.stock_ticks(d.doc#>>'{manifest,occurredAt}') AS ticks
          FROM documents d
          CROSS JOIN LATERAL jsonb_path_query(d.doc,'strict $.manifest.parts[*]', '{}',true) part
          JOIN LATERAL jsonb_path_query(d.doc,'strict $.request.data.lines[*]', '{}',true) line
            ON line->>'clientLineKey'=part->>'clientLineKey'
          WHERE d.terminal_owner<>'WMS-IN-01' AND d.doc#>>'{manifest,schema}'='STK-SOURCE-EXECUTION-1'
            AND pg_temp.stock_ticks(d.doc#>>'{manifest,occurredAt}')=pg_temp.stock_ticks(d.doc#>>'{request,occurredAt}')
          UNION ALL
          -- 仅 WMS-IN 用 UUID 值联接。两侧任一有同值多行就无法唯一绑定，成对腿只计序号 0。
          -- 唯一命中时保留原腿文本，不能改变外键和账腿身份。
          SELECT tenant_id,'WMS-IN-01',plan_id,min(line_key),min(ticks)
          FROM inbound_inputs JOIN inbound_legs USING(tenant_id,plan_id,line_id)
          GROUP BY tenant_id,plan_id,line_id HAVING count(*)=1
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
          AND (
            -- 只核本租户已定位的原行和纠正行。先按腿、根和账户合并相邻半开段，
            -- 保留原段长度，以免并集掩盖同一份区间被重复记量。
            WITH coverage AS MATERIALIZED (
              SELECT k.inverse,r.ordinal,r.root_id,r.account_digest,
                range_agg(numrange(r.range_from,r.range_to,'[)')) AS spans,
                sum(r.range_to-r.range_from) AS amount
              FROM (VALUES (false,o.terminal_owner,o.terminal_id,o.line_key),
                           (true,l.terminal_owner,l.terminal_id,l.line_key)) k(inverse,owner,id,line_key)
              JOIN cp6_stock_posting_v1.root_legs r ON (r.tenant_id,r.terminal_owner,r.terminal_id,r.line_key)=
                (t.tenant_id,k.owner,k.id,k.line_key)
              GROUP BY k.inverse,r.ordinal,r.root_id,r.account_digest
            ), sides AS (
              SELECT inverse,ordinal,sum(amount) AS amount,count(DISTINCT account_digest) AS accounts
              FROM coverage GROUP BY inverse,ordinal
            )
            SELECT count(*)=4
              AND bool_and(accounts=1 AND amount=CASE WHEN inverse THEN -l.delta ELSE abs(o.delta) END)
              AND NOT EXISTS (
                SELECT FROM coverage c
                LEFT JOIN coverage partner ON partner.inverse=c.inverse AND partner.ordinal=1-c.ordinal
                  AND partner.root_id=c.root_id
                LEFT JOIN coverage original ON c.inverse AND NOT original.inverse AND original.ordinal=1-c.ordinal
                  AND original.root_id=c.root_id AND original.account_digest=c.account_digest
                WHERE c.amount<>(SELECT sum(upper(span)-lower(span)) FROM unnest(c.spans) span)
                   OR partner.spans IS DISTINCT FROM c.spans
                   OR (c.inverse AND (original.spans IS NULL OR NOT (original.spans @> c.spans)))
              )
            FROM sides
          );
        DROP FUNCTION pg_temp.stock_inbound_guid(text);
        DROP FUNCTION pg_temp.stock_ticks(text);
        DROP FUNCTION pg_temp.stock_body(bytea);
        CREATE TRIGGER immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_stock_posting_v1.line_effects
          FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable();
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("库存业务有效时间和原腿关系必须保留，迁移只支持前滚。");
}
