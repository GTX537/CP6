using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20270117100000_QuoteAllocationLedgerV1")]
public sealed class QuoteAllocationLedgerV1 : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        -- 共同命令账保存受保护原件。每一次追加有唯一顺序，同报价跨版本共用一条链。
        CREATE UNIQUE INDEX quote_allocation_entry ON cp6_main_owner_v1.operations
            (tenant_id,(object_ids[1]),((audit_json->>'Sequence')::bigint))
            WHERE owner='Main.Erp.QuoteAllocation.v1';

        CREATE TABLE cp6_quote_v1.order_intents (
            tenant_id uuid NOT NULL, quote_id uuid NOT NULL, environment_id uuid NOT NULL,
            version_no bigint NOT NULL CHECK(version_no>0), decision_id uuid NOT NULL,
            document_id uuid NOT NULL, first_fact bigint NOT NULL DEFAULT 1 CHECK(first_fact=1),
            intent_id uuid NOT NULL CHECK(intent_id<>'00000000-0000-0000-0000-000000000000'),
            client_ref text COLLATE "C" NOT NULL CHECK(client_ref ~ '^[0-9a-f]{64}$'),
            PRIMARY KEY(tenant_id,intent_id), UNIQUE(tenant_id,quote_id,intent_id),
            UNIQUE(tenant_id,quote_id,client_ref),
            FOREIGN KEY(tenant_id,quote_id,version_no,decision_id,first_fact) REFERENCES cp6_quote_v1.acceptance_facts,
            FOREIGN KEY(tenant_id,environment_id,quote_id,version_no,document_id) REFERENCES cp6_quote_v1.issued_documents
                (tenant_id,environment_id,quote_id,version_no,document_id),
            FOREIGN KEY(tenant_id,quote_id,version_no) REFERENCES cp6_quote_v1.seals
        );
        CREATE TABLE cp6_quote_v1.order_intent_revisions (
            tenant_id uuid NOT NULL, quote_id uuid NOT NULL, intent_id uuid NOT NULL,
            revision bigint NOT NULL CHECK(revision BETWEEN 1 AND 9007199254740991), state text NOT NULL,
            CHECK((revision=1 AND state='PREPARED') OR (revision>1 AND state IN ('COMMITTED','CANCELLED'))),
            PRIMARY KEY(tenant_id,quote_id,intent_id,revision),
            FOREIGN KEY(tenant_id,quote_id,intent_id) REFERENCES cp6_quote_v1.order_intents(tenant_id,quote_id,intent_id)
        );
        CREATE TABLE cp6_quote_v1.allocation_sets (
            tenant_id uuid NOT NULL, quote_id uuid NOT NULL,
            set_revision bigint NOT NULL CHECK(set_revision BETWEEN 1 AND 9007199254740991),
            set_digest text COLLATE "C" NOT NULL CHECK(set_digest ~ '^[0-9a-f]{64}$'),
            PRIMARY KEY(tenant_id,quote_id,set_revision),
            FOREIGN KEY(tenant_id,quote_id) REFERENCES cp6_quote_v1.bindings
        );
        CREATE TABLE cp6_quote_v1.order_previews (
            tenant_id uuid NOT NULL, quote_id uuid NOT NULL, intent_id uuid NOT NULL, intent_revision bigint NOT NULL,
            plan_id uuid NOT NULL CHECK(plan_id<>'00000000-0000-0000-0000-000000000000'),
            set_revision bigint NOT NULL, plan_digest text COLLATE "C" NOT NULL CHECK(plan_digest ~ '^[0-9a-f]{64}$'),
            PRIMARY KEY(tenant_id,plan_id), UNIQUE(tenant_id,quote_id,intent_id,plan_id),
            FOREIGN KEY(tenant_id,quote_id,intent_id,intent_revision) REFERENCES cp6_quote_v1.order_intent_revisions,
            FOREIGN KEY(tenant_id,quote_id,set_revision) REFERENCES cp6_quote_v1.allocation_sets
        );
        CREATE TABLE cp6_quote_v1.allocations (
            tenant_id uuid NOT NULL, quote_id uuid NOT NULL, allocation_id uuid NOT NULL,
            revision bigint NOT NULL CHECK(revision=1), set_revision bigint NOT NULL CHECK(set_revision>1),
            intent_id uuid NOT NULL, plan_id uuid NOT NULL, order_id uuid NOT NULL, receipt_id uuid NOT NULL,
            digest text COLLATE "C" NOT NULL CHECK(digest ~ '^[0-9a-f]{64}$'),
            PRIMARY KEY(tenant_id,allocation_id), UNIQUE(tenant_id,quote_id,allocation_id),
            UNIQUE(tenant_id,intent_id), UNIQUE(tenant_id,order_id), UNIQUE(tenant_id,receipt_id),
            UNIQUE(tenant_id,quote_id,set_revision),
            FOREIGN KEY(tenant_id,quote_id,intent_id,plan_id) REFERENCES cp6_quote_v1.order_previews
                (tenant_id,quote_id,intent_id,plan_id),
            FOREIGN KEY(tenant_id,quote_id,set_revision) REFERENCES cp6_quote_v1.allocation_sets
        );
        -- 不用带固定小数位的列，以免检查前把非法端点自动舍入成合法端点。
        CREATE TABLE cp6_quote_v1.allocation_ranges (
            tenant_id uuid NOT NULL, quote_id uuid NOT NULL, allocation_id uuid NOT NULL, line_id uuid NOT NULL,
            ordinal integer NOT NULL CHECK(ordinal BETWEEN 1 AND 200),
            lower_bound numeric NOT NULL, upper_bound numeric NOT NULL,
            CHECK(lower_bound>=0 AND lower_bound<upper_bound AND upper_bound<1e18
                AND scale(lower_bound)<=6 AND scale(upper_bound)<=6),
            PRIMARY KEY(tenant_id,allocation_id,line_id,ordinal), UNIQUE(tenant_id,allocation_id,line_id,lower_bound),
            FOREIGN KEY(tenant_id,quote_id,allocation_id) REFERENCES cp6_quote_v1.allocations(tenant_id,quote_id,allocation_id)
        );
        CREATE TABLE cp6_quote_v1.allocation_releases (
            tenant_id uuid NOT NULL, quote_id uuid NOT NULL, allocation_id uuid NOT NULL,
            revision bigint NOT NULL CHECK(revision=2), set_revision bigint NOT NULL CHECK(set_revision>1),
            proof_id uuid NOT NULL CHECK(proof_id<>'00000000-0000-0000-0000-000000000000'),
            PRIMARY KEY(tenant_id,allocation_id), UNIQUE(tenant_id,proof_id), UNIQUE(tenant_id,quote_id,set_revision),
            FOREIGN KEY(tenant_id,quote_id,allocation_id) REFERENCES cp6_quote_v1.allocations(tenant_id,quote_id,allocation_id),
            FOREIGN KEY(tenant_id,quote_id,set_revision) REFERENCES cp6_quote_v1.allocation_sets
        );

        DO $acl$
        DECLARE target text; recipient record; role_name text;
        BEGIN
          FOREACH target IN ARRAY ARRAY['order_intents','order_intent_revisions','allocation_sets','order_previews',
              'allocations','allocation_ranges','allocation_releases'] LOOP
            EXECUTE format('CREATE TRIGGER immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_quote_v1.%I
              FOR EACH STATEMENT EXECUTE FUNCTION cp6_main_owner_v1.immutable()',target);
            EXECUTE format('REVOKE ALL ON cp6_quote_v1.%I FROM PUBLIC',target);
            FOR role_name IN
              SELECT DISTINCT r.rolname FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
              JOIN pg_roles r ON r.oid=a.grantee
              WHERE c.relnamespace='cp6_quote_v1'::regnamespace AND c.relname=target AND a.grantee<>c.relowner
            LOOP
              EXECUTE format('REVOKE ALL ON cp6_quote_v1.%I FROM %I',target,role_name);
            END LOOP;
            -- 每次读都需要逐份核对封版、接受计划、决定、事实、指针、控制及共同原件。
            FOR recipient IN
              SELECT r.rolname,count(DISTINCT c.oid) FILTER (WHERE a.privilege_type='INSERT')=7 AS writer
              FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
              CROSS JOIN LATERAL aclexplode(c.relacl) a JOIN pg_roles r ON r.oid=a.grantee
              WHERE c.oid IN ('cp6_main_owner_v1.operations'::regclass,'cp6_quote_v1.seals'::regclass,
                  'cp6_quote_v1.controls'::regclass,'cp6_quote_v1.customer_decisions'::regclass,
                  'cp6_quote_v1.acceptance_plans'::regclass,'cp6_quote_v1.acceptance_facts'::regclass,
                  'cp6_quote_v1.active_acceptances'::regclass)
                AND NOT r.rolsuper AND r.oid<>c.relowner AND r.rolname NOT LIKE 'pg\_%'
                AND EXISTS (SELECT FROM aclexplode(n.nspacl) s WHERE s.grantee=r.oid AND s.privilege_type='USAGE')
              GROUP BY r.rolname HAVING count(DISTINCT c.oid) FILTER (WHERE a.privilege_type='SELECT')=7
            LOOP
              EXECUTE format('GRANT SELECT ON cp6_quote_v1.%I TO %I',target,recipient.rolname);
              IF recipient.writer AND target<>'allocation_releases' THEN
                EXECUTE format('GRANT INSERT ON cp6_quote_v1.%I TO %I',target,recipient.rolname);
              END IF;
            END LOOP;
          END LOOP;
        END $acl$;
        """);

    protected override void Down(MigrationBuilder migration) => throw new NotSupportedException("报价分配账只支持前滚。");
}
