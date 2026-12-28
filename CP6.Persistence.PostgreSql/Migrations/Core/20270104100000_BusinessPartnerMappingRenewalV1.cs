using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20270104100000_BusinessPartnerMappingRenewalV1")]
public sealed class BusinessPartnerMappingRenewalV1 : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        ALTER TABLE main_bp.mapping_slots ADD CONSTRAINT mapping_slot_scope_uk
            UNIQUE (tenant_id,legal_entity_key,account_id,scope_identity);
        CREATE TABLE main_bp.mapping_renewals (
            tenant_id uuid NOT NULL, proof_id uuid NOT NULL, legal_entity_key text COLLATE "C" NOT NULL,
            account_id uuid NOT NULL, bp_id uuid NOT NULL, revision bigint NOT NULL,
            scope_identity uuid NOT NULL,
            decision_position bigint NOT NULL, body_hash text COLLATE "C" NOT NULL CHECK (body_hash ~ '^[0-9a-f]{64}$'),
            source_as_of timestamptz NOT NULL, expires_at timestamptz NOT NULL,
            proof_hash text COLLATE "C" NOT NULL CHECK (proof_hash ~ '^[0-9a-f]{64}$'),
            protected_proof bytea NOT NULL CHECK (octet_length(protected_proof)>0),
            PRIMARY KEY (tenant_id,proof_id), UNIQUE (tenant_id,body_hash),
            UNIQUE (tenant_id,legal_entity_key,proof_id),
            CONSTRAINT mapping_renewal_slot_fk FOREIGN KEY (tenant_id,legal_entity_key,account_id,scope_identity)
                REFERENCES main_bp.mapping_slots(tenant_id,legal_entity_key,account_id,scope_identity),
            FOREIGN KEY (tenant_id,legal_entity_key,account_id,revision,bp_id)
                REFERENCES main_bp.mapping_revisions(tenant_id,legal_entity_key,account_id,revision,bp_id),
            FOREIGN KEY (tenant_id,legal_entity_key,account_id,decision_position)
                REFERENCES main_bp.mapping_owner_decisions(tenant_id,legal_entity_key,account_id,position),
            CHECK (isfinite(source_as_of) AND expires_at=source_as_of+interval '10 minutes')
        );
        CREATE TABLE main_bp.mapping_renewal_commands (
            tenant_id uuid NOT NULL, actor_id uuid NOT NULL, command_id uuid NOT NULL,
            legal_entity_key text COLLATE "C" NOT NULL, proof_id uuid NOT NULL, fingerprint bytea NOT NULL CHECK (octet_length(fingerprint)=32),
            PRIMARY KEY (tenant_id,actor_id,command_id), UNIQUE (tenant_id,proof_id),
            UNIQUE (tenant_id,actor_id,command_id,legal_entity_key,proof_id),
            FOREIGN KEY (tenant_id,legal_entity_key,proof_id)
                REFERENCES main_bp.mapping_renewals(tenant_id,legal_entity_key,proof_id)
        );
        CREATE TABLE main_bp.mapping_renewal_audit (
            tenant_id uuid NOT NULL, actor_id uuid NOT NULL, command_id uuid NOT NULL,
            legal_entity_key text COLLATE "C" NOT NULL, proof_id uuid NOT NULL, recorded_at timestamptz NOT NULL,
            authority_digest text COLLATE "C" NOT NULL CHECK (authority_digest ~ '^[0-9a-f]{64}$'),
            PRIMARY KEY (tenant_id,proof_id), UNIQUE (tenant_id,actor_id,command_id),
            CONSTRAINT mapping_renewal_audit_command_fk FOREIGN KEY (tenant_id,actor_id,command_id,legal_entity_key,proof_id)
                REFERENCES main_bp.mapping_renewal_commands(tenant_id,actor_id,command_id,legal_entity_key,proof_id)
        );
        -- 不能只提交一份孤立证明。命令与审计都必须在本笔提交中对应到它。
        ALTER TABLE main_bp.mapping_renewals ADD FOREIGN KEY (tenant_id,proof_id)
            REFERENCES main_bp.mapping_renewal_commands(tenant_id,proof_id) DEFERRABLE INITIALLY DEFERRED;
        ALTER TABLE main_bp.mapping_renewals ADD FOREIGN KEY (tenant_id,proof_id)
            REFERENCES main_bp.mapping_renewal_audit(tenant_id,proof_id) DEFERRABLE INITIALLY DEFERRED;

        DO $renewal$
        DECLARE item text; role_name text; grant_row record;
        BEGIN
            FOREACH item IN ARRAY ARRAY['mapping_renewals','mapping_renewal_commands','mapping_renewal_audit'] LOOP
                EXECUTE format('CREATE TRIGGER require_mapping_scope_writer BEFORE INSERT OR UPDATE OR DELETE ON main_bp.%I
                    FOR EACH ROW EXECUTE FUNCTION main_bp.require_mapping_scope_writer()',item);
                EXECUTE format('CREATE TRIGGER preserve_mapping_original BEFORE UPDATE OR DELETE ON main_bp.%I
                    FOR EACH ROW EXECUTE FUNCTION main_bp.protect_history()',item);
                EXECUTE format('CREATE TRIGGER preserve_mapping_truncate BEFORE TRUNCATE ON main_bp.%I
                    FOR EACH STATEMENT EXECUTE FUNCTION main_bp.protect_history()',item);
                EXECUTE format('REVOKE ALL ON main_bp.%I FROM PUBLIC',item);
                FOR role_name IN
                    SELECT DISTINCT r.rolname FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                    JOIN pg_roles r ON r.oid=a.grantee
                    WHERE c.relnamespace='main_bp'::regnamespace AND c.relname=item AND a.grantee<>c.relowner
                LOOP
                    EXECUTE format('REVOKE ALL ON main_bp.%I FROM %I',item,role_name);
                END LOOP;
            END LOOP;
            -- 仅按直接持有的业务原件权限取交集，不展开登录成员的继承权限。
            FOR grant_row IN
                WITH acl AS (
                    SELECT r.rolname, c.relname, a.privilege_type AS privilege
                    FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a JOIN pg_roles r ON r.oid=a.grantee
                    WHERE c.relnamespace='main_bp'::regnamespace AND a.grantee<>c.relowner
                )
                SELECT rolname,
                    bool_or(relname='use_receipts' AND privilege='SELECT') AS consumer,
                    count(DISTINCT relname) FILTER (WHERE privilege='INSERT' AND
                        relname IN ('mapping_account_observations','commands','mapping_audit'))=3 AND
                    count(DISTINCT relname) FILTER (WHERE privilege='SELECT' AND relname IN ('commands','mapping_audit'))=2 AS writer
                FROM acl GROUP BY rolname
                HAVING count(DISTINCT relname) FILTER (WHERE privilege='SELECT' AND
                    relname IN ('mapping_account_observations','mapping_revisions','mapping_owner_decisions'))=3
            LOOP
                IF grant_row.writer THEN
                    EXECUTE format('GRANT SELECT,INSERT ON main_bp.mapping_renewals,main_bp.mapping_renewal_commands,
                        main_bp.mapping_renewal_audit TO %I',grant_row.rolname);
                ELSIF grant_row.consumer THEN
                    EXECUTE format('GRANT SELECT ON main_bp.mapping_renewals TO %I',grant_row.rolname);
                END IF;
            END LOOP;
        END $renewal$;
        """);

    protected override void Down(MigrationBuilder migration) =>
        throw new NotSupportedException("客户对应关系续证只能前滚，已保存原件必须保留。");
}
