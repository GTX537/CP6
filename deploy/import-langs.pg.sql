-- 从客户端标准输入读取 UTF-8 JSON，目标库须已应用 CP6 PostgreSQL 迁移。
-- 用法（Bash）：psql -X -v ON_ERROR_STOP=1 -d <数据库> -f deploy/import-langs.pg.sql < deploy/seed-data/sys_lang.json
\set ON_ERROR_STOP on
BEGIN;

CREATE TEMP TABLE cp6_pg_lang_input (
    line_no bigint GENERATED ALWAYS AS IDENTITY,
    payload text NOT NULL
) ON COMMIT DROP;

-- JSON 不允许未转义的 U+0001 或 U+0002。用它们作为 CSV 控制字符可逐行原样读取 JSON。
\copy cp6_pg_lang_input(payload) FROM PSTDIN WITH (FORMAT csv, DELIMITER E'\x01', QUOTE E'\x02', FORCE_NOT_NULL (payload))

INSERT INTO public."Sys_Langs" AS target ("LangKey", "TenantId", "Status", "ZhCN", "ZhTW", "En", "Ja", "Ko")
SELECT "LangKey", "TenantId", "Status", "ZhCN", "ZhTW", "En", "Ja", "Ko"
FROM jsonb_to_recordset((SELECT COALESCE(string_agg(payload, E'\n' ORDER BY line_no), '')
                        FROM cp6_pg_lang_input)::jsonb)
    AS source("LangKey" text, "TenantId" integer, "Status" text,
              "ZhCN" text, "ZhTW" text, "En" text, "Ja" text, "Ko" text)
ON CONFLICT ("TenantId", "LangKey") DO UPDATE
SET "Status" = EXCLUDED."Status",
    "ZhCN" = EXCLUDED."ZhCN",
    "ZhTW" = EXCLUDED."ZhTW",
    "En" = EXCLUDED."En",
    "Ja" = EXCLUDED."Ja",
    "Ko" = EXCLUDED."Ko"
WHERE (target."Status", target."ZhCN", target."ZhTW", target."En", target."Ja", target."Ko")
   IS DISTINCT FROM (EXCLUDED."Status", EXCLUDED."ZhCN", EXCLUDED."ZhTW", EXCLUDED."En", EXCLUDED."Ja", EXCLUDED."Ko");

COMMIT;
