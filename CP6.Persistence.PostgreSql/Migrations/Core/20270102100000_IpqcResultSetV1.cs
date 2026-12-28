using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context))]
[Migration("20270102100000_IpqcResultSetV1")]
public sealed class IpqcResultSetV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        ALTER TABLE cp6_ipqc_v1.task_revisions DROP CONSTRAINT task_revisions_action_check,
            ADD CHECK(action IN ('I09','I10','I11','I12','I13','I14','I15')),
            ADD UNIQUE(tenant_id,environment_id,mode,root_id,task_id,revision,operation_id,actor_id);
        ALTER TABLE cp6_ipqc_v1.reviews ADD UNIQUE(tenant_id,environment_id,mode,root_id,task_id,task_revision,observation_id,version);

        -- 对照真实命令办理人和整个更正链。原件均为追加，校验不依赖可改写的当前头。
        CREATE FUNCTION cp6_ipqc_v1.check_review_actor() RETURNS trigger LANGUAGE plpgsql
            SET search_path=pg_catalog,pg_temp AS $review$
        DECLARE reviewer uuid;
        BEGIN
            reviewer := (convert_from(NEW.body,'UTF8')::jsonb->>'actorId')::uuid;
            IF reviewer IS NULL OR NOT EXISTS (
                SELECT FROM cp6_ipqc_v1.task_revisions r
                WHERE (r.tenant_id,r.environment_id,r.mode,r.root_id,r.task_id,r.revision,r.actor_id,r.action)=
                    (NEW.tenant_id,NEW.environment_id,NEW.mode,NEW.root_id,NEW.task_id,NEW.task_revision,reviewer,'I11'))
                OR EXISTS (
                SELECT FROM cp6_ipqc_v1.observations o JOIN cp6_ipqc_v1.task_revisions r
                    ON (r.tenant_id,r.environment_id,r.mode,r.root_id,r.task_id,r.revision)=
                       (o.tenant_id,o.environment_id,o.mode,o.root_id,o.task_id,o.task_revision)
                WHERE (o.tenant_id,o.environment_id,o.mode,o.root_id,o.task_id,o.observation_id)=
                    (NEW.tenant_id,NEW.environment_id,NEW.mode,NEW.root_id,NEW.task_id,NEW.observation_id)
                    AND o.version<=NEW.version
                    AND (r.actor_id=reviewer OR (convert_from(o.body,'UTF8')::jsonb->>'actorId')::uuid=reviewer))
            THEN RAISE EXCEPTION 'IPQC_REVIEW_NOT_INDEPENDENT' USING ERRCODE='23514';
            END IF;
            RETURN NEW;
        END $review$;
        REVOKE ALL ON FUNCTION cp6_ipqc_v1.check_review_actor() FROM PUBLIC;
        CREATE TRIGGER independent_reviewer BEFORE INSERT ON cp6_ipqc_v1.reviews
            FOR EACH ROW EXECUTE FUNCTION cp6_ipqc_v1.check_review_actor();

        CREATE TABLE cp6_ipqc_v1.retest_packets (
            tenant_id uuid NOT NULL, environment_id uuid NOT NULL, mode text NOT NULL, root_id uuid NOT NULL,
            task_id uuid NOT NULL, task_revision bigint NOT NULL, packet_id uuid NOT NULL,
            packet_version text NOT NULL CHECK(packet_version='1'), packet_digest text NOT NULL,
            proposer uuid NOT NULL, submission_id uuid NOT NULL, body bytea NOT NULL,
            writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY(tenant_id,environment_id,mode,root_id,task_id,packet_id),
            UNIQUE(tenant_id,environment_id,submission_id),
            UNIQUE(tenant_id,environment_id,mode,root_id,task_id,packet_id,packet_version,packet_digest,submission_id,proposer),
            FOREIGN KEY(tenant_id,environment_id,mode,root_id,task_id,task_revision,packet_id,proposer)
                REFERENCES cp6_ipqc_v1.task_revisions(tenant_id,environment_id,mode,root_id,task_id,revision,operation_id,actor_id)
        );

        -- 一条批准证据只对应同一包、命令办理人、决定流、终票和授权版本。
        CREATE TABLE cp6_ipqc_v1.approval_evidence (
            tenant_id uuid NOT NULL, environment_id uuid NOT NULL, mode text NOT NULL, root_id uuid NOT NULL,
            task_id uuid NOT NULL, task_revision bigint NOT NULL,
            approval_owner text NOT NULL CHECK(approval_owner='Main.Mes.Ipqc.v1'), approval_id uuid NOT NULL,
            approval_version text NOT NULL CHECK(approval_version='1'), approval_digest text NOT NULL CHECK(approval_digest=encode(sha256(body),'hex')),
            approver uuid NOT NULL, stream_id uuid NOT NULL, decision_id uuid NOT NULL, decision_version text NOT NULL,
            packet_id uuid NOT NULL, packet_version text NOT NULL, packet_digest text NOT NULL, proposer uuid NOT NULL CHECK(proposer<>approver),
            authority_owner text NOT NULL CHECK(authority_owner='Main Workflow'), authority_id uuid NOT NULL,
            authority_version text NOT NULL CHECK(authority_version='permission/1'), authority_digest text NOT NULL,
            body bytea NOT NULL, writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY(tenant_id,environment_id,mode,root_id,task_id,approval_id),
            UNIQUE(tenant_id,environment_id,mode,decision_id),
            UNIQUE(tenant_id,environment_id,mode,root_id,task_id,task_revision,approval_owner,approval_id,approval_version,approval_digest,
                approver,stream_id,decision_id,decision_version,packet_id,packet_version,packet_digest,
                authority_owner,authority_id,authority_version,authority_digest),
            FOREIGN KEY(tenant_id,environment_id,mode,root_id,task_id,task_revision,approval_id,approver)
                REFERENCES cp6_ipqc_v1.task_revisions(tenant_id,environment_id,mode,root_id,task_id,revision,operation_id,actor_id),
            FOREIGN KEY(tenant_id,environment_id,mode,root_id,task_id,packet_id,packet_version,packet_digest,stream_id,proposer)
                REFERENCES cp6_ipqc_v1.retest_packets(tenant_id,environment_id,mode,root_id,task_id,packet_id,packet_version,packet_digest,submission_id,proposer)
        );
        -- 再从原生终票核对同一命令，不能拿另一包或另一人的真票作复测依据。
        CREATE FUNCTION cp6_ipqc_v1.check_approval() RETURNS trigger LANGUAGE plpgsql
            SET search_path=pg_catalog,pg_temp AS $proof$
        DECLARE evidence jsonb := convert_from(NEW.body,'UTF8')::jsonb;
        BEGIN
            IF NOT EXISTS (
                SELECT FROM cp6_approval_decision_v2.decisions d
                JOIN cp6_approval_decision_v2.votes v USING(tenant_id,environment_id,instance_id,command_id)
                JOIN cp6_ipqc_v1.retest_packets p ON (p.tenant_id,p.environment_id,p.submission_id)=
                    (d.tenant_id,d.environment_id,d.submission_id)
                WHERE (d.tenant_id,d.environment_id,d.id,d.submission_id,v.id,v.principal_id,v.actual_id,v.digest)=
                    (NEW.tenant_id,NEW.environment_id,NEW.decision_id,NEW.stream_id,NEW.authority_id,NEW.approver,NEW.approver,NEW.authority_digest)
                    AND v.approved AND d.decision='APPROVED' AND d.evidence_digest=evidence->>'evidenceDigest'
                    AND d.payload_digest=evidence->'decision'->>'digest' AND d.instance_id=(evidence->>'instanceId')::uuid
                    AND (evidence->>'approver')::uuid=NEW.approver AND (evidence->>'streamId')::uuid=NEW.stream_id
                    AND evidence->'decision'=jsonb_build_object('owner','Main Workflow','id',d.id,'version',NEW.decision_version,'digest',d.payload_digest)
                    AND convert_from(d.payload,'UTF8')::jsonb->>'sequence'=NEW.decision_version
                    AND convert_from(d.payload,'UTF8')::jsonb->'subject'->'contentDigest'->>'value'=NEW.packet_digest
                    AND evidence->'packet'=jsonb_build_object('owner','QA-IPQC','id',p.packet_id,'version',p.packet_version,'digest',p.packet_digest)
                    AND evidence->'authority'=jsonb_build_object('owner',NEW.authority_owner,'id',v.id,'version',NEW.authority_version,'digest',v.digest)
                    AND p.proposer<>v.actual_id AND NOT (convert_from(p.body,'UTF8')::jsonb->'data'->'inspectors' ? v.actual_id::text))
            THEN RAISE EXCEPTION 'IPQC_APPROVAL_INVALID' USING ERRCODE='23514';
            END IF;
            RETURN NEW;
        END $proof$;
        REVOKE ALL ON FUNCTION cp6_ipqc_v1.check_approval() FROM PUBLIC;
        CREATE TRIGGER exact_approval BEFORE INSERT ON cp6_ipqc_v1.approval_evidence
            FOR EACH ROW EXECUTE FUNCTION cp6_ipqc_v1.check_approval();
        CREATE TABLE cp6_ipqc_v1.retest_episodes (
            tenant_id uuid NOT NULL, environment_id uuid NOT NULL, mode text NOT NULL, root_id uuid NOT NULL,
            task_id uuid NOT NULL, task_revision bigint NOT NULL,
            approval_owner text NOT NULL, episode_id uuid NOT NULL, approval_version text NOT NULL, approval_digest text NOT NULL,
            approver uuid NOT NULL, stream_id uuid NOT NULL, decision_id uuid NOT NULL, decision_version text NOT NULL,
            packet_id uuid NOT NULL, packet_version text NOT NULL, packet_digest text NOT NULL,
            authority_owner text NOT NULL, authority_id uuid NOT NULL, authority_version text NOT NULL, authority_digest text NOT NULL,
            body bytea NOT NULL, writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY(tenant_id,environment_id,mode,root_id,task_id,episode_id),
            UNIQUE(tenant_id,environment_id,mode,root_id,task_id,packet_id),
            UNIQUE(tenant_id,environment_id,mode,root_id,task_id,episode_id,approver,approval_digest),
            FOREIGN KEY(tenant_id,environment_id,mode,root_id,task_id,task_revision,approval_owner,episode_id,approval_version,approval_digest,
                approver,stream_id,decision_id,decision_version,packet_id,packet_version,packet_digest,
                authority_owner,authority_id,authority_version,authority_digest)
                REFERENCES cp6_ipqc_v1.approval_evidence(tenant_id,environment_id,mode,root_id,task_id,task_revision,
                    approval_owner,approval_id,approval_version,approval_digest,approver,stream_id,decision_id,decision_version,
                    packet_id,packet_version,packet_digest,authority_owner,authority_id,authority_version,authority_digest)
        );
        CREATE TABLE cp6_ipqc_v1.rulings (
            tenant_id uuid NOT NULL, environment_id uuid NOT NULL, mode text NOT NULL, root_id uuid NOT NULL,
            task_id uuid NOT NULL, task_revision bigint NOT NULL, ruling_id uuid NOT NULL, episode_id uuid NOT NULL,
            approver uuid NOT NULL, approval_digest text NOT NULL, body bytea NOT NULL, writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY(tenant_id,environment_id,mode,root_id,task_id,ruling_id),
            FOREIGN KEY(tenant_id,environment_id,mode,root_id,task_id,task_revision,ruling_id,approver)
                REFERENCES cp6_ipqc_v1.task_revisions(tenant_id,environment_id,mode,root_id,task_id,revision,operation_id,actor_id),
            FOREIGN KEY(tenant_id,environment_id,mode,root_id,task_id,episode_id,approver,approval_digest)
                REFERENCES cp6_ipqc_v1.retest_episodes(tenant_id,environment_id,mode,root_id,task_id,episode_id,approver,approval_digest)
        );
        CREATE TABLE cp6_ipqc_v1.result_sets (
            tenant_id uuid NOT NULL, environment_id uuid NOT NULL, mode text NOT NULL, root_id uuid NOT NULL,
            task_id uuid NOT NULL, task_revision bigint NOT NULL, result_id uuid NOT NULL, reviewer uuid NOT NULL,
            result_digest text NOT NULL, body bytea NOT NULL, writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY(tenant_id,environment_id,mode,root_id,task_id),
            UNIQUE(tenant_id,environment_id,mode,root_id,task_id,result_id,result_digest),
            FOREIGN KEY(tenant_id,environment_id,mode,root_id,task_id,task_revision,result_id,reviewer)
                REFERENCES cp6_ipqc_v1.task_revisions(tenant_id,environment_id,mode,root_id,task_id,revision,operation_id,actor_id)
        );
        CREATE TABLE cp6_ipqc_v1.result_slots (
            tenant_id uuid NOT NULL, environment_id uuid NOT NULL, mode text NOT NULL, root_id uuid NOT NULL,
            task_id uuid NOT NULL, result_id uuid NOT NULL, result_digest text NOT NULL, slot_id text NOT NULL,
            observation_id uuid NOT NULL, version bigint NOT NULL, review_revision bigint NOT NULL,
            outcome text NOT NULL CHECK(outcome IN ('PASS','FAIL')), body bytea NOT NULL,
            writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY(tenant_id,environment_id,mode,root_id,task_id,result_id,slot_id),
            FOREIGN KEY(tenant_id,environment_id,mode,root_id,task_id,result_id,result_digest)
                REFERENCES cp6_ipqc_v1.result_sets(tenant_id,environment_id,mode,root_id,task_id,result_id,result_digest),
            FOREIGN KEY(tenant_id,environment_id,mode,root_id,task_id,slot_id,observation_id,version)
                REFERENCES cp6_ipqc_v1.observations(tenant_id,environment_id,mode,root_id,task_id,slot_id,observation_id,version),
            FOREIGN KEY(tenant_id,environment_id,mode,root_id,task_id,review_revision,observation_id,version)
                REFERENCES cp6_ipqc_v1.reviews(tenant_id,environment_id,mode,root_id,task_id,task_revision,observation_id,version)
        );

        DO $acl$
        DECLARE rel text; entry record;
        BEGIN
            FOR entry IN SELECT r.rolname,p.proname FROM pg_proc p CROSS JOIN LATERAL aclexplode(p.proacl) a
                JOIN pg_roles r ON r.oid=a.grantee WHERE p.oid IN ('cp6_ipqc_v1.check_review_actor()'::regprocedure,
                    'cp6_ipqc_v1.check_approval()'::regprocedure) AND a.grantee<>p.proowner
            LOOP
                EXECUTE format('REVOKE ALL ON FUNCTION cp6_ipqc_v1.%I() FROM %I',entry.proname,entry.rolname);
            END LOOP;
            FOREACH rel IN ARRAY ARRAY['retest_packets','approval_evidence','retest_episodes','rulings','result_sets','result_slots'] LOOP
                EXECUTE format('REVOKE ALL ON cp6_ipqc_v1.%I FROM PUBLIC',rel);
                FOR entry IN SELECT DISTINCT r.rolname FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                    JOIN pg_roles r ON r.oid=a.grantee
                    WHERE c.oid=to_regclass(format('cp6_ipqc_v1.%I',rel)) AND a.grantee<>c.relowner
                LOOP
                    EXECUTE format('REVOKE ALL ON cp6_ipqc_v1.%I FROM %I',rel,entry.rolname);
                END LOOP;
                EXECUTE format('ALTER TABLE cp6_ipqc_v1.%I ENABLE ROW LEVEL SECURITY',rel);
                EXECUTE format('ALTER TABLE cp6_ipqc_v1.%I FORCE ROW LEVEL SECURITY',rel);
                EXECUTE format('CREATE POLICY tenant_rows ON cp6_ipqc_v1.%I USING (tenant_id=cp6_mes_exec_v1.mapped_tenant()) WITH CHECK (tenant_id=cp6_mes_exec_v1.mapped_tenant())',rel);
                EXECUTE format('CREATE TRIGGER keep_original BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_ipqc_v1.%I FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable()',rel);
            END LOOP;
            FOR entry IN
                SELECT r.rolname, count(DISTINCT c.oid) FILTER(WHERE a.privilege_type='INSERT')=8 AS writable
                FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a JOIN pg_roles r ON r.oid=a.grantee
                WHERE c.oid IN ('cp6_ipqc_v1.tasks'::regclass,'cp6_ipqc_v1.slots'::regclass,
                    'cp6_ipqc_v1.commands'::regclass,'cp6_main_owner_v1.operations'::regclass,
                    'cp6_ipqc_v1.task_revisions'::regclass,'cp6_ipqc_v1.observations'::regclass,
                    'cp6_ipqc_v1.initial_claims'::regclass,'cp6_ipqc_v1.reviews'::regclass)
                  AND EXISTS(SELECT FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) u
                      WHERE c.relnamespace=n.oid AND u.grantee=a.grantee AND u.privilege_type='USAGE')
                GROUP BY r.rolname HAVING count(DISTINCT c.oid) FILTER(WHERE a.privilege_type='SELECT')=8
            LOOP
                FOREACH rel IN ARRAY ARRAY['retest_packets','approval_evidence','retest_episodes','rulings','result_sets','result_slots'] LOOP
                    EXECUTE format('GRANT SELECT ON cp6_ipqc_v1.%I TO %I',rel,entry.rolname);
                    IF entry.writable THEN
                        EXECUTE format('GRANT INSERT ON cp6_ipqc_v1.%I TO %I',rel,entry.rolname);
                    END IF;
                END LOOP;
                IF entry.writable THEN
                    EXECUTE format('GRANT EXECUTE ON FUNCTION cp6_ipqc_v1.check_review_actor() TO %I',entry.rolname);
                    EXECUTE format('GRANT EXECUTE ON FUNCTION cp6_ipqc_v1.check_approval() TO %I',entry.rolname);
                END IF;
            END LOOP;
        END $acl$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("制造检验复测及冻结结果只允许前滚。");
}
