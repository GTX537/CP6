using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261129070000_ToolAssociationCurrentRoundsV1")]
public sealed class ToolAssociationCurrentRoundsV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE cp6_tool_association_v1.rounds (
          tenant_id uuid NOT NULL,proposal_id uuid NOT NULL,round_id uuid NOT NULL,
          control_revision bigint NOT NULL CHECK(control_revision>0),generation bigint NOT NULL CHECK(generation>0),
          body_bytes bytea NOT NULL CHECK(octet_length(body_bytes) BETWEEN 2 AND 65536),
          body_digest text COLLATE "C" NOT NULL CHECK(body_digest=encode(sha256(body_bytes),'hex')),
          PRIMARY KEY(tenant_id,round_id),UNIQUE(tenant_id,proposal_id,round_id),
          FOREIGN KEY(tenant_id,proposal_id) REFERENCES cp6_tool_association_v1.proposals);
        CREATE TABLE cp6_tool_association_v1.native_evidence (
          tenant_id uuid NOT NULL,proposal_id uuid NOT NULL,round_id uuid NOT NULL,receipt_id uuid NOT NULL,
          owner text COLLATE "C" NOT NULL,
          body_bytes bytea NOT NULL CHECK(octet_length(body_bytes) BETWEEN 2 AND 65536),
          body_digest text COLLATE "C" NOT NULL CHECK(body_digest=encode(sha256(body_bytes),'hex')),
          PRIMARY KEY(tenant_id,receipt_id),
          FOREIGN KEY(tenant_id,receipt_id) REFERENCES cp6_tool_association_v1.decisions,
          FOREIGN KEY(tenant_id,proposal_id,round_id) REFERENCES cp6_tool_association_v1.rounds(tenant_id,proposal_id,round_id));
        CREATE TABLE cp6_tool_association_v1.evidence_inbox (
          tenant_id uuid NOT NULL,proposal_id uuid NOT NULL,round_id uuid NOT NULL,inbox_id uuid NOT NULL,
          owner text COLLATE "C" NOT NULL,delivery_id uuid NOT NULL,native_receipt_id uuid NOT NULL,
          outcome text NOT NULL CHECK(outcome IN ('RECORDED','DUPLICATE','CONFLICT','STALE_OBSERVATION')),
          body_bytes bytea NOT NULL CHECK(octet_length(body_bytes) BETWEEN 2 AND 65536),
          body_digest text COLLATE "C" NOT NULL CHECK(body_digest=encode(sha256(body_bytes),'hex')),
          receipt_bytes bytea NOT NULL CHECK(octet_length(receipt_bytes) BETWEEN 2 AND 16384),
          receipt_digest text COLLATE "C" NOT NULL CHECK(receipt_digest=encode(sha256(receipt_bytes),'hex')),
          PRIMARY KEY(tenant_id,inbox_id),UNIQUE(tenant_id,owner,delivery_id,body_digest),
          FOREIGN KEY(tenant_id,proposal_id) REFERENCES cp6_tool_association_v1.proposals,
          FOREIGN KEY(tenant_id,native_receipt_id) REFERENCES cp6_tool_association_v1.native_evidence(tenant_id,receipt_id));
        CREATE INDEX tool_evidence_native_receipt ON cp6_tool_association_v1.evidence_inbox(tenant_id,owner,native_receipt_id);
        CREATE INDEX tool_evidence_proposal ON cp6_tool_association_v1.evidence_inbox(tenant_id,proposal_id,inbox_id);
        CREATE TABLE cp6_tool_association_v1.applications (
          tenant_id uuid NOT NULL,proposal_id uuid NOT NULL,round_id uuid NOT NULL,projection_revision bigint NOT NULL,
          body_bytes bytea NOT NULL CHECK(octet_length(body_bytes) BETWEEN 2 AND 16384),
          body_digest text COLLATE "C" NOT NULL CHECK(body_digest=encode(sha256(body_bytes),'hex')),
          receipt_bytes bytea NOT NULL CHECK(octet_length(receipt_bytes) BETWEEN 2 AND 16384),
          receipt_digest text COLLATE "C" NOT NULL CHECK(receipt_digest=encode(sha256(receipt_bytes),'hex')),
          PRIMARY KEY(tenant_id,round_id),
          FOREIGN KEY(tenant_id,proposal_id,round_id) REFERENCES cp6_tool_association_v1.rounds(tenant_id,proposal_id,round_id),
          FOREIGN KEY(tenant_id,proposal_id,projection_revision) REFERENCES cp6_tool_association_v1.versions(tenant_id,proposal_id,revision));

        CREATE FUNCTION cp6_tool_association_v1.validate_evidence() RETURNS trigger
        LANGUAGE plpgsql SET search_path=pg_catalog AS $$
        DECLARE b jsonb=convert_from(NEW.body_bytes,'UTF8')::jsonb; r jsonb;
        BEGIN
          IF b->>'tenantId' IS DISTINCT FROM NEW.tenant_id::text OR b->>'proposalId' IS DISTINCT FROM NEW.proposal_id::text
            OR b->>'roundId' IS DISTINCT FROM NEW.round_id::text THEN
            RAISE EXCEPTION 'TOOL_EVIDENCE_IDENTITY_INVALID' USING ERRCODE='23514'; END IF;
          IF TG_TABLE_NAME='rounds' THEN
            IF b->>'controlRevision' IS DISTINCT FROM NEW.control_revision::text OR b->>'generation' IS DISTINCT FROM NEW.generation::text
              OR b->'requiredRoles' IS DISTINCT FROM '["ENG_SPEC_CONFIRMATION","PHYSICAL_INSTANCE_ASSOCIATION"]'::jsonb
              OR NOT EXISTS(SELECT FROM cp6_tool_association_v1.proposals p WHERE p.tenant_id=NEW.tenant_id
                AND p.proposal_id=NEW.proposal_id AND p.body_digest=b->>'subjectDigest'
                AND convert_from(p.body_bytes,'UTF8')::jsonb=b->'subject') THEN
              RAISE EXCEPTION 'TOOL_ROUND_INVALID' USING ERRCODE='23514'; END IF;
          ELSIF TG_TABLE_NAME='native_evidence' THEN
            IF b->>'owner' IS DISTINCT FROM NEW.owner OR b#>>'{nativeReceipt,id}' IS DISTINCT FROM NEW.receipt_id::text
              OR NOT EXISTS(SELECT FROM cp6_tool_association_v1.decisions d WHERE d.tenant_id=NEW.tenant_id
                AND d.proposal_id=NEW.proposal_id AND d.receipt_id=NEW.receipt_id AND d.owner=NEW.owner
                AND d.round_id=NEW.round_id AND d.body_bytes=decode(b->>'nativeBody','base64')
                AND d.body_digest=b#>>'{nativeReceipt,digest}' AND d.role=b->>'role')
              OR NOT EXISTS(SELECT FROM cp6_tool_association_v1.rounds q WHERE q.tenant_id=NEW.tenant_id
                AND q.round_id=NEW.round_id AND q.proposal_id=NEW.proposal_id AND q.body_digest=b->>'queryDigest'
                AND q.control_revision::text=b->>'controlRevision' AND q.generation::text=b->>'generation') THEN
              RAISE EXCEPTION 'TOOL_NATIVE_EVIDENCE_INVALID' USING ERRCODE='23514'; END IF;
          ELSIF TG_TABLE_NAME='evidence_inbox' THEN
            r=convert_from(NEW.receipt_bytes,'UTF8')::jsonb;
            IF r->>'id' IS DISTINCT FROM NEW.inbox_id::text OR r->>'deliveryId' IS DISTINCT FROM NEW.delivery_id::text
              OR r->>'outcome' IS DISTINCT FROM NEW.outcome OR r->>'bodyDigest' IS DISTINCT FROM NEW.body_digest
              OR r->>'proposalId' IS DISTINCT FROM NEW.proposal_id::text OR r->>'roundId' IS DISTINCT FROM NEW.round_id::text
              OR NOT EXISTS(SELECT FROM cp6_tool_association_v1.native_evidence e WHERE e.tenant_id=NEW.tenant_id
                AND e.receipt_id=NEW.native_receipt_id AND e.owner=NEW.owner AND e.body_bytes=NEW.body_bytes) THEN
              RAISE EXCEPTION 'TOOL_INBOX_INVALID' USING ERRCODE='23514'; END IF;
          ELSE
            r=convert_from(NEW.receipt_bytes,'UTF8')::jsonb;
            IF r->>'proposalId' IS DISTINCT FROM NEW.proposal_id::text OR r->>'roundId' IS DISTINCT FROM NEW.round_id::text
              OR r->>'projectionRevision' IS DISTINCT FROM NEW.projection_revision::text OR r->>'bodyDigest' IS DISTINCT FROM NEW.body_digest
              OR r->>'roundApplied' IS DISTINCT FROM 'true'
              OR NOT EXISTS(SELECT FROM cp6_tool_association_v1.versions v WHERE v.tenant_id=NEW.tenant_id
                AND v.proposal_id=NEW.proposal_id AND v.revision=NEW.projection_revision
                AND v.body_digest=r->>'projectionDigest' AND convert_from(v.body_bytes,'UTF8')::jsonb->>'state'='CONFIRMED')
              OR NOT EXISTS(SELECT FROM cp6_tool_association_v1.decisions d WHERE d.tenant_id=NEW.tenant_id
                AND d.receipt_id=(b#>>'{engineering,id}')::uuid AND d.round_id=NEW.round_id AND d.role='ENG_SPEC_CONFIRMATION'
                AND d.body_digest=b#>>'{engineering,digest}' AND convert_from(d.body_bytes,'UTF8')::jsonb->>'decision'='CONFIRM')
              OR NOT EXISTS(SELECT FROM cp6_tool_association_v1.decisions d WHERE d.tenant_id=NEW.tenant_id
                AND d.receipt_id=(b#>>'{physical,id}')::uuid AND d.round_id=NEW.round_id AND d.role='PHYSICAL_INSTANCE_ASSOCIATION'
                AND d.body_digest=b#>>'{physical,digest}' AND convert_from(d.body_bytes,'UTF8')::jsonb->>'decision'='CONFIRM') THEN
              RAISE EXCEPTION 'TOOL_APPLICATION_INVALID' USING ERRCODE='23514'; END IF;
          END IF; RETURN NEW;
        END $$;
        DO $$ DECLARE name text; BEGIN
          FOREACH name IN ARRAY ARRAY['rounds','native_evidence','evidence_inbox','applications'] LOOP
            EXECUTE format('CREATE TRIGGER tool_evidence_validate BEFORE INSERT ON cp6_tool_association_v1.%I FOR EACH ROW EXECUTE FUNCTION cp6_tool_association_v1.validate_evidence()',name);
            EXECUTE format('CREATE TRIGGER tool_evidence_immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_tool_association_v1.%I FOR EACH STATEMENT EXECUTE FUNCTION cp6_tool_association_v1.immutable()',name);
          END LOOP;
        END $$;
        REVOKE ALL ON cp6_tool_association_v1.rounds,cp6_tool_association_v1.native_evidence,
          cp6_tool_association_v1.evidence_inbox,cp6_tool_association_v1.applications FROM PUBLIC;
        REVOKE ALL ON FUNCTION cp6_tool_association_v1.validate_evidence() FROM PUBLIC;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => throw new NotSupportedException("关联轮次与证据原件只能前向恢复。");
}
