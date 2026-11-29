using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261129114500_IterationReviewNativeIdentities")]
public sealed class IterationReviewNativeIdentities : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        -- 部署注册方把原件固定到迭代输入版或策略版。业务端只有读取权，历史参照随送审原件冻结。
        CREATE TABLE cp6_iteration_review_v1.native_identities(
          environment_id uuid NOT NULL, tenant_id uuid NOT NULL, id uuid NOT NULL DEFAULT gen_random_uuid(),
          registration_id uuid NOT NULL, kind text NOT NULL CHECK(kind IN ('ROUND','PACKAGE','POLICY')),
          local_id uuid NOT NULL, revision bigint NOT NULL CHECK(revision>0), local_digest text NOT NULL CHECK(local_digest ~ '^[0-9a-f]{64}$'),
          schema_bytes bytea NOT NULL CHECK(octet_length(schema_bytes)>0),
          schema_hash text NOT NULL CHECK(schema_hash=encode(sha256(schema_bytes),'hex')), original bytea NOT NULL CHECK(octet_length(original)>0),
          PRIMARY KEY(environment_id,tenant_id,id), UNIQUE(environment_id,tenant_id,kind,local_id,revision),
          CHECK('00000000-0000-0000-0000-000000000000'::uuid NOT IN (environment_id,tenant_id,id,registration_id,local_id)),
          CHECK(CASE WHEN kind='ROUND' THEN jsonb_typeof(convert_from(original,'UTF8')::jsonb)='string'
            ELSE jsonb_typeof(convert_from(original,'UTF8')::jsonb)='object' END));
        CREATE UNIQUE INDEX iteration_review_unique_native_identity ON cp6_iteration_review_v1.native_identities
          (environment_id,tenant_id,kind,sha256(original));
        CREATE TRIGGER native_identity_immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_iteration_review_v1.native_identities
          FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable();
        REVOKE ALL ON TABLE cp6_iteration_review_v1.native_identities FROM PUBLIC;
        -- 登记原件与冻结包使用同一读者。只给旧包的整表读角色授权，组成员继续按原成员关系继承。
        DO $grant_native_read$
        DECLARE reader name;
        BEGIN
          FOR reader IN
            SELECT DISTINCT r.rolname
            FROM pg_catalog.pg_class c
            CROSS JOIN LATERAL pg_catalog.aclexplode(c.relacl) a
            JOIN pg_catalog.pg_roles r ON r.oid=a.grantee
            WHERE c.oid='cp6_iteration_review_v1.submissions'::pg_catalog.regclass
              AND a.privilege_type='SELECT' AND a.grantee<>c.relowner
          LOOP
            EXECUTE pg_catalog.format('GRANT SELECT ON TABLE cp6_iteration_review_v1.native_identities TO %I',reader);
          END LOOP;
        END;
        $grant_native_read$;
        ALTER TABLE cp6_iteration_review_v1.submissions ADD COLUMN native_ids uuid[] NOT NULL DEFAULT '{}'
          CHECK(cardinality(native_ids)<=3 AND array_position(native_ids,NULL) IS NULL),
          ADD COLUMN registered_oa_round_key text;
        CREATE UNIQUE INDEX iteration_review_effective_oa_round ON cp6_iteration_review_v1.submissions
          (environment_id,tenant_id,coalesce(registered_oa_round_key,round_id::text));
        CREATE OR REPLACE FUNCTION cp6_iteration_review_v1.validate() RETURNS trigger LANGUAGE plpgsql SET search_path=pg_catalog AS $$
        DECLARE b jsonb;d text;p bytea;policy_digest text;package jsonb;previous text;frozen jsonb;snapshot jsonb;snapshot_bytes bytea;member jsonb;
                identity_record record; native jsonb; native_round text; wire_round text; wire_package jsonb; wire_policy jsonb; mapped_ref jsonb;
                package_original bytea; policy_original bytea; count_ids integer:=0; BEGIN
          PERFORM pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtextextended(
            'cp6_iteration_review_v1/' || NEW.environment_id::text || '/' || NEW.tenant_id::text, 0));
          IF TG_TABLE_NAME='native_identities' THEN RETURN NEW; END IF;
          IF TG_TABLE_NAME='policies' THEN
            b:=NEW.body::jsonb;
            IF b->>'environmentId' IS DISTINCT FROM NEW.environment_id::text OR b->>'tenantId' IS DISTINCT FROM NEW.tenant_id::text
              OR b->>'iterationId' IS DISTINCT FROM NEW.iteration_id::text OR b->>'id' IS DISTINCT FROM NEW.id::text
              OR b->>'actorId' IS DISTINCT FROM NEW.actor_id::text OR b#>>'{body,operationId}' IS DISTINCT FROM NEW.operation_id::text
              THEN RAISE EXCEPTION 'ITERATION_REVIEW_POLICY_IDENTITY_INVALID'; END IF;
          ELSIF TG_TABLE_NAME='submissions' THEN
            b:=convert_from(NEW.payload,'UTF8')::jsonb;package:=convert_from(NEW.package_bytes,'UTF8')::jsonb;
            SELECT body_digest,convert_from(body_bytes,'UTF8') INTO d,previous FROM cp6_engineering_iteration_v1.versions
              WHERE tenant_id=NEW.tenant_id AND object_id=NEW.iteration_id AND revision=NEW.iteration_revision;
            SELECT convert_from(body_bytes,'UTF8')::jsonb INTO frozen FROM cp6_engineering_iteration_v1.versions
              WHERE tenant_id=NEW.tenant_id AND object_id=NEW.iteration_id AND revision=NEW.frozen_revision;
            SELECT digest INTO policy_digest FROM cp6_iteration_review_v1.policies WHERE environment_id=NEW.environment_id
              AND tenant_id=NEW.tenant_id AND iteration_id=NEW.iteration_id AND id=NEW.policy_id;
            native_round:=NEW.round_id::text; wire_round:=native_round;
            wire_package:=jsonb_build_object('owner','Main.Plm.IterationReviewPackage.v1','id',NEW.id::text,'version','1');
            wire_policy:=jsonb_build_object('owner','Main.Plm.IterationReviewPolicy.v1','id',NEW.policy_id::text,'version','1');
            FOR identity_record IN SELECT * FROM cp6_iteration_review_v1.native_identities
                WHERE environment_id=NEW.environment_id AND tenant_id=NEW.tenant_id AND id=ANY(NEW.native_ids) LOOP
              count_ids:=count_ids+1;
              IF identity_record.registration_id::text IS DISTINCT FROM NEW.registration_json::jsonb->>'revision'
                OR (identity_record.kind='POLICY' AND (identity_record.local_id<>NEW.policy_id OR identity_record.revision<>1 OR identity_record.local_digest<>policy_digest))
                OR (identity_record.kind<>'POLICY' AND (identity_record.local_id<>NEW.iteration_id OR identity_record.revision<>NEW.iteration_revision OR identity_record.local_digest<>d))
                THEN RAISE EXCEPTION 'ITERATION_REVIEW_IDENTITY_NOT_REGISTERED'; END IF;
              native:=convert_from(identity_record.original,'UTF8')::jsonb;
              IF identity_record.kind='ROUND' THEN
                native_round:=native#>>'{}'; wire_round:=CASE WHEN length(native_round)<=100 THEN native_round ELSE identity_record.id::text END;
              ELSE
                mapped_ref:=CASE WHEN length(native->>'id')<=100 AND length(native->>'version')<=100 THEN native
                  ELSE jsonb_build_object('owner','Main.Plm.IterationReviewAlias.v1','id',identity_record.id::text,'version','1') END;
                IF identity_record.kind='PACKAGE' THEN wire_package:=mapped_ref; package_original:=identity_record.original;
                ELSE wire_policy:=mapped_ref; policy_original:=identity_record.original; END IF;
              END IF;
            END LOOP;
            NEW.registered_oa_round_key:=nullif(wire_round,NEW.round_id::text);
            IF count_ids<>cardinality(NEW.native_ids) OR EXISTS (
                SELECT FROM cp6_iteration_review_v1.native_identities n WHERE n.environment_id=NEW.environment_id AND n.tenant_id=NEW.tenant_id
                  AND ((n.kind='POLICY' AND n.local_id=NEW.policy_id AND n.revision=1)
                    OR (n.kind<>'POLICY' AND n.local_id=NEW.iteration_id AND n.revision=NEW.iteration_revision))
                  AND NOT(n.id=ANY(NEW.native_ids))) THEN RAISE EXCEPTION 'ITERATION_REVIEW_IDENTITY_NOT_REGISTERED'; END IF;
            IF d IS NULL OR policy_digest IS NULL OR frozen IS NULL OR b->>'schema' IS DISTINCT FROM 'oa.app/2.0'
              OR b#>>'{scope,environmentId}' IS DISTINCT FROM NEW.environment_id::text OR b#>>'{scope,tenantId}' IS DISTINCT FROM NEW.tenant_id::text
              OR b->>'submissionId' IS DISTINCT FROM NEW.id::text OR b->>'commandId' IS DISTINCT FROM NEW.operation_id::text
              OR b->>'starterId' IS DISTINCT FROM NEW.actor_id::text OR b->>'ownerOutboxId' IS DISTINCT FROM NEW.outbox_id::text
              OR b#>>'{subject,businessOwner}' IS DISTINCT FROM 'Main.Plm.EngineeringIteration.v1'
              OR b#>>'{subject,bizType}' IS DISTINCT FROM 'PLM_ITER_REVIEW' OR b#>>'{subject,subjectKind}' IS DISTINCT FROM 'PLM_ITER_REVIEW'
              OR b#>>'{subject,subjectId}' IS DISTINCT FROM wire_round OR b->>'roundId' IS DISTINCT FROM wire_round
              OR b#>>'{subject,businessRevision}' IS DISTINCT FROM NEW.binding_id::text
              OR b#>'{policy,ref}' IS DISTINCT FROM wire_policy OR b#>'{engineering,reviewPackageRef}' IS DISTINCT FROM wire_package
              OR b#>'{snapshot,immutableEvidenceRefs}' IS DISTINCT FROM jsonb_build_array(wire_package,wire_policy)
              OR b#>>'{policy,digest,value}' IS DISTINCT FROM policy_digest
              OR previous::jsonb#>>'{body,iteration,stage}' IS DISTINCT FROM 'IN_DESIGN'
              OR frozen#>>'{body,iteration,stage}' IS DISTINCT FROM 'IN_REVIEW'
              OR frozen->>'operationId' IS DISTINCT FROM NEW.operation_id::text OR frozen->>'actorId' IS DISTINCT FROM NEW.actor_id::text
              OR ((frozen#>'{body,iteration}')-'stage'-'currentReview') IS DISTINCT FROM ((previous::jsonb#>'{body,iteration}')-'stage'-'currentReview')
              THEN RAISE EXCEPTION 'ITERATION_REVIEW_SUBMISSION_INVALID'; END IF;
            IF package->>'schema' IS DISTINCT FROM 'Main.Plm.IterationReviewPackage/1' OR package->'scope' IS DISTINCT FROM b->'scope'
              OR package->>'roundId' IS DISTINCT FROM native_round OR package#>>'{iteration,id}' IS DISTINCT FROM NEW.iteration_id::text
              OR package#>>'{iteration,version}' IS DISTINCT FROM NEW.iteration_revision::text OR package#>>'{iteration,digest}' IS DISTINCT FROM d
              OR package->>'iterationOriginal' IS DISTINCT FROM previous OR package#>>'{policy,digest}' IS DISTINCT FROM policy_digest
              OR package->'issues' IS DISTINCT FROM coalesce((SELECT jsonb_agg(convert_from(x.body,'UTF8')::jsonb ORDER BY x.id) FROM (SELECT DISTINCT ON(id) id,body FROM cp6_iteration_review_control_v1.issues WHERE environment_id=NEW.environment_id AND tenant_id=NEW.tenant_id AND iteration_id=NEW.iteration_id ORDER BY id,revision DESC) x),'[]'::jsonb) OR jsonb_array_length(package->'candidates')<1
              OR jsonb_array_length(package->'candidates')<>(SELECT count(*) FROM cp6_iteration_candidate_v1.heads WHERE tenant_id=NEW.tenant_id AND iteration_id=NEW.iteration_id)
              OR jsonb_array_length(package->'candidates')<>(SELECT count(DISTINCT x#>>'{reference,id}') FROM jsonb_array_elements(package->'candidates') x)
              THEN RAISE EXCEPTION 'ITERATION_REVIEW_PACKAGE_INVALID'; END IF;
            FOR member IN SELECT value FROM jsonb_array_elements(package->'candidates') LOOP
              IF NOT EXISTS(SELECT FROM cp6_iteration_candidate_v1.versions v JOIN cp6_iteration_candidate_v1.heads h
                ON (h.tenant_id,h.candidate_id,h.revision)=(v.tenant_id,v.candidate_id,v.revision)
                WHERE v.tenant_id=NEW.tenant_id AND v.iteration_id=NEW.iteration_id AND v.candidate_id::text=member#>>'{reference,id}'
                  AND v.revision::text=member#>>'{reference,version}' AND v.body_digest=member#>>'{reference,digest}'
                  AND convert_from(v.body_bytes,'UTF8')=member->>'originalJson' AND convert_from(v.body_bytes,'UTF8')::jsonb=member->'original')
                THEN RAISE EXCEPTION 'ITERATION_REVIEW_COMPLETE_CANDIDATES_REQUIRED'; END IF;
            END LOOP;
            snapshot_bytes:=decode(b#>>'{snapshot,canonicalBytesBase64}','base64');snapshot:=convert_from(snapshot_bytes,'UTF8')::jsonb;
            IF octet_length(snapshot_bytes)>262144 OR snapshot->>'schema' IS DISTINCT FROM 'ITER-OA-SNAPSHOT/1'
              OR b#>>'{snapshot,digest,value}' IS DISTINCT FROM encode(sha256(snapshot_bytes),'hex')
              OR b#>'{subject,contentDigest}' IS DISTINCT FROM b#>'{snapshot,digest}'
              OR snapshot#>>'{aggregate,aggregateId}' IS DISTINCT FROM NEW.aggregate_id::text
              OR snapshot#>>'{aggregate,roundId}' IS DISTINCT FROM native_round
              OR snapshot#>>'{binding,roundId}' IS DISTINCT FROM native_round OR snapshot#>>'{binding,oaRoundKey}' IS DISTINCT FROM wire_round
              OR (package_original IS NOT NULL AND package_original IS DISTINCT FROM decode(snapshot#>>'{binding,originalReviewPackageRef,canonicalReferenceBase64}','base64'))
              OR (policy_original IS NOT NULL AND policy_original IS DISTINCT FROM decode(snapshot#>>'{binding,originalPolicyRef,canonicalReferenceBase64}','base64'))
              OR snapshot#>>'{aggregate,iterationId}' IS DISTINCT FROM NEW.iteration_id::text
              OR snapshot#>>'{binding,roundBindingId}' IS DISTINCT FROM NEW.binding_id::text
              OR snapshot#>>'{binding,submissionId}' IS DISTINCT FROM NEW.id::text
              OR snapshot#>>'{binding,reviewPackageDigest,value}' IS DISTINCT FROM NEW.package_digest
              OR jsonb_array_length(snapshot#>'{aggregate,members}')<>jsonb_array_length(package->'candidates')
              OR EXISTS (SELECT FROM jsonb_array_elements(package->'candidates') c
                WHERE NOT EXISTS (SELECT FROM jsonb_array_elements(snapshot#>'{aggregate,members}') m
                  WHERE m->>'candidateId'=c#>>'{reference,id}' AND m->>'candidateVersion'=c#>>'{reference,version}'
                    AND convert_from(decode(m#>>'{originalDigest,canonicalReferenceBase64}','base64'),'UTF8')::jsonb =
                        jsonb_build_object('algorithm','sha256','canonicalizationVersion','Main.Plm.IterationCandidate.raw-json/1','value',c#>>'{reference,digest}')
                    AND convert_from(decode(m#>>'{technicalReference,canonicalReferenceBase64}','base64'),'UTF8')::jsonb =
                        jsonb_build_object('sourceCheck',c#>'{original,definition,sourceCheck}','originalJson',c#>>'{original,definition,technicalSourceOriginal}')))
              OR b#>>'{engineering,candidateId}' IS DISTINCT FROM NEW.aggregate_id::text
              OR b#>>'{engineering,reviewPackageDigest,value}' IS DISTINCT FROM NEW.package_digest
              THEN RAISE EXCEPTION 'ITERATION_REVIEW_MAPPING_INVALID'; END IF;
          ELSE
            SELECT payload INTO p FROM cp6_iteration_review_v1.submissions WHERE environment_id=NEW.environment_id AND tenant_id=NEW.tenant_id AND id=NEW.submission_id;
            IF p IS NULL OR p<>NEW.payload THEN RAISE EXCEPTION 'ITERATION_REVIEW_OUTBOX_INVALID'; END IF;
          END IF; RETURN NEW;
        END $$;
        CREATE TRIGGER native_identity_register BEFORE INSERT ON cp6_iteration_review_v1.native_identities
          FOR EACH ROW EXECUTE FUNCTION cp6_iteration_review_v1.validate();
        CREATE OR REPLACE FUNCTION cp6_iteration_review_v1.ready() RETURNS boolean LANGUAGE sql STABLE SET search_path=pg_catalog AS $$
          WITH expected(schema_name,table_name,trigger_name,fn_schema,fn_name,kind) AS (
            SELECT 'cp6_iteration_review_v1',tbl,trg,ns,fn,typ FROM (VALUES ('policies'),('submissions'),('outbox')) r(tbl)
            CROSS JOIN (VALUES ('iteration_review_immutable','cp6_scope_authorization_v1','immutable',58),
              ('iteration_review_validate','cp6_iteration_review_v1','validate',7),
              ('iteration_review_provenance','cp6_iteration_review_v1','provenance',5)) a(trg,ns,fn,typ)
            WHERE tbl<>'outbox' OR typ<>5
            UNION ALL VALUES
              ('cp6_engineering_iteration_v1','versions','iteration_review_stage_complete','cp6_iteration_review_v1','stage_complete',5),
              ('cp6_iteration_review_v1','native_identities','native_identity_immutable','cp6_scope_authorization_v1','immutable',58),
              ('cp6_iteration_review_v1','native_identities','native_identity_register','cp6_iteration_review_v1','validate',7))
          SELECT NOT EXISTS(SELECT FROM expected e WHERE NOT EXISTS(
            SELECT FROM pg_trigger t JOIN pg_class c ON c.oid=t.tgrelid JOIN pg_namespace n ON n.oid=c.relnamespace
            JOIN pg_proc f ON f.oid=t.tgfoid JOIN pg_namespace fn ON fn.oid=f.pronamespace
            WHERE n.nspname=e.schema_name AND c.relname=e.table_name AND t.tgname=e.trigger_name AND t.tgtype=e.kind
              AND fn.nspname=e.fn_schema AND f.proname=e.fn_name AND f.pronargs=0
              AND t.tgenabled IN('O','A') AND t.tgqual IS NULL AND (e.kind<>5 OR t.tgdeferrable AND t.tginitdeferred)));
        $$;
        REVOKE ALL ON FUNCTION cp6_iteration_review_v1.validate(), cp6_iteration_review_v1.ready() FROM PUBLIC;
        """);

    protected override void Down(MigrationBuilder migrationBuilder)
        => throw new NotSupportedException("保留原轮次、别名和冻结评审包，通过前向迁移修复。");
}
