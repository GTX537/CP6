using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context))]
[Migration("20261205195000_EstimateFullDraftV2")]
public sealed class EstimateFullDraftV2 : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        ALTER TABLE cp6_estimate_price_v2.estimate_drafts ADD COLUMN full_profile text,
          ADD COLUMN full_paper_model text, ADD COLUMN full_legal text, ADD COLUMN full_base text,
          ADD COLUMN main_owner text, ADD COLUMN main_root text, ADD COLUMN main_option text,
          ADD COLUMN claim_origin boolean NOT NULL DEFAULT false,
          ADD CONSTRAINT estimate_full_draft_model CHECK (
            (full_profile IS NULL AND full_paper_model IS NULL AND full_legal IS NULL AND full_base IS NULL)
            OR (full_legal IS NOT NULL AND full_base IS NOT NULL AND full_profile IS NOT NULL AND (
              (full_profile='GENERAL_MATERIAL' AND full_paper_model IS NULL)
              OR (full_profile='PAPER_SHEET' AND full_paper_model IS NOT NULL AND full_paper_model IN ('WHOLE_SHEET','LAYER_MATERIAL'))))),
          ADD CONSTRAINT estimate_full_draft_source CHECK (
            (main_owner IS NULL AND main_root IS NULL AND main_option IS NULL AND NOT claim_origin)
            OR (full_profile IS NOT NULL AND main_owner IS NOT NULL AND main_root IS NOT NULL AND main_option IS NOT NULL));

        CREATE UNIQUE INDEX estimate_main_source_claim ON cp6_estimate_price_v2.estimate_drafts
          (tenant_id,full_legal,main_owner,main_root,main_option) WHERE claim_origin;
        CREATE INDEX estimate_full_draft_scope ON cp6_estimate_price_v2.estimate_drafts
          (tenant_id,full_legal,full_base,estimate_id) WHERE full_profile IS NOT NULL;

        CREATE FUNCTION cp6_estimate_price_v2.check_full_draft_append() RETURNS trigger
          LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp AS $function$
        DECLARE prior cp6_estimate_price_v2.estimate_drafts%ROWTYPE; full_body jsonb;
        BEGIN
          -- estimate_draft_append 先取得同一估算的事务锁并校验连续修订号。
          SELECT * INTO prior FROM cp6_estimate_price_v2.estimate_drafts
            WHERE tenant_id=NEW.tenant_id AND estimate_id=NEW.estimate_id AND revision=NEW.revision-1;
          IF NEW.full_profile IS NULL THEN
            IF prior.full_profile IS NULL THEN RETURN NEW; END IF;
            RAISE EXCEPTION 'EST_FULL_DRAFT_APPEND_INVALID' USING ERRCODE='23514';
          END IF;
          full_body := pg_catalog.convert_from(NEW.body, 'UTF8')::jsonb -> 'full';
          IF full_body IS NULL OR
            full_body->>'estimateId' IS DISTINCT FROM NEW.estimate_id::text OR
            full_body->>'draftRevision' IS DISTINCT FROM NEW.revision::text OR
            full_body->>'legalEntityKey' IS DISTINCT FROM NEW.full_legal OR
            full_body->>'baseCd' IS DISTINCT FROM NEW.full_base OR
            full_body #>> '{body,profile}' IS DISTINCT FROM NEW.full_profile OR
            full_body #>> '{body,paper,primaryModel}' IS DISTINCT FROM NEW.full_paper_model OR
            full_body #>> '{mainSource,owner}' IS DISTINCT FROM NEW.main_owner OR
            full_body #>> '{mainSource,rootKey}' IS DISTINCT FROM NEW.main_root OR
            full_body #>> '{mainSource,optionKey}' IS DISTINCT FROM NEW.main_option OR
            (prior.revision IS NOT NULL AND (
              NEW.full_profile IS DISTINCT FROM prior.full_profile OR
              NEW.full_paper_model IS DISTINCT FROM prior.full_paper_model OR
              NEW.full_legal IS DISTINCT FROM prior.full_legal OR NEW.full_base IS DISTINCT FROM prior.full_base)) OR
            (prior.main_owner IS NOT NULL AND
              (NEW.main_owner,NEW.main_root,NEW.main_option) IS DISTINCT FROM (prior.main_owner,prior.main_root,prior.main_option)) OR
            NEW.claim_origin IS DISTINCT FROM (NEW.main_owner IS NOT NULL AND prior.main_owner IS NULL) THEN
            RAISE EXCEPTION 'EST_FULL_DRAFT_APPEND_INVALID' USING ERRCODE='23514';
          END IF;
          RETURN NEW;
        END $function$;

        REVOKE ALL ON FUNCTION cp6_estimate_price_v2.check_full_draft_append() FROM PUBLIC;
        DO $acl$
        DECLARE grantee_name text;
        BEGIN
          FOR grantee_name IN
            SELECT r.rolname FROM pg_catalog.pg_proc p
              CROSS JOIN LATERAL pg_catalog.aclexplode(p.proacl) a
              JOIN pg_catalog.pg_roles r ON r.oid=a.grantee
              WHERE p.oid='cp6_estimate_price_v2.check_full_draft_append()'::regprocedure
                AND a.grantee<>p.proowner
          LOOP
            EXECUTE pg_catalog.format('REVOKE ALL ON FUNCTION cp6_estimate_price_v2.check_full_draft_append() FROM %I',grantee_name);
          END LOOP;
        END $acl$;
        CREATE TRIGGER estimate_full_draft_append BEFORE INSERT ON cp6_estimate_price_v2.estimate_drafts
          FOR EACH ROW EXECUTE FUNCTION cp6_estimate_price_v2.check_full_draft_append();
        """);

    protected override void Down(MigrationBuilder migration) =>
        throw new NotSupportedException("完整估算草稿及来源方案只允许前滚。");
}
