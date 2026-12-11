-- 将 PostgreSQL 词条导出为与 deploy/seed-data/sys_lang.json 相同的字段。
-- 用法：psql -X -qAt -v ON_ERROR_STOP=1 -d <数据库> -f deploy/export-langs.pg.sql -o sys_lang.json
SELECT COALESCE(json_agg(row_to_json(lang)
                        ORDER BY lang."TenantId" NULLS FIRST, lang."LangKey" COLLATE "C"), '[]'::json)
FROM (
    SELECT "LangKey", "TenantId", "Status", "ZhCN", "ZhTW", "En", "Ja", "Ko"
    FROM public."Sys_Langs"
) AS lang;
