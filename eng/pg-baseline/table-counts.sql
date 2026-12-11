BEGIN;
CREATE TEMP TABLE cp6_pg_baseline_counts (relation text PRIMARY KEY, row_count bigint) ON COMMIT DROP;
DO $counts$
DECLARE
    relation record;
    row_count bigint;
BEGIN
    FOR relation IN
        SELECT n.nspname, c.relname
        FROM pg_catalog.pg_class c
        JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace
        WHERE c.relkind IN ('r', 'p') AND c.relpersistence <> 't'
          AND n.nspname <> 'information_schema' AND n.nspname !~ '^pg_'
    LOOP
        EXECUTE format('SELECT count(*) FROM ONLY %I.%I', relation.nspname, relation.relname) INTO row_count;
        INSERT INTO cp6_pg_baseline_counts VALUES (format('%I.%I', relation.nspname, relation.relname), row_count);
    END LOOP;
END;
$counts$;
SELECT jsonb_object_agg(relation, row_count) FROM cp6_pg_baseline_counts;
COMMIT;
