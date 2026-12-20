using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261220011100_InventoryValuationV1")]
public sealed class InventoryValuationV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE SCHEMA cp6_fin_inv_v1;
        REVOKE ALL ON SCHEMA cp6_fin_inv_v1 FROM PUBLIC;

        -- 独立专业原件入口。应用角色只能读，不能自行签发权属、价格或政策。
        CREATE TABLE cp6_fin_inv_v1.inputs (
          tenant_id uuid NOT NULL, environment_id uuid NOT NULL, ledger_id uuid NOT NULL,
          receipt_id uuid NOT NULL, part_id uuid NOT NULL, revision bigint NOT NULL CHECK(revision>0),
          original bytea NOT NULL CHECK(octet_length(original)>0),
          writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
          PRIMARY KEY(tenant_id,environment_id,ledger_id,receipt_id,part_id,revision)
        );

        -- 新批准和撤销与计价的最后门争同一把事务锁，触发器记录顶层事务。
        CREATE FUNCTION cp6_fin_inv_v1.pin_input() RETURNS trigger
          LANGUAGE plpgsql SET search_path=pg_catalog,pg_temp AS $pin$
        BEGIN
          PERFORM pg_advisory_xact_lock(hashtextextended('FIN-INV-INPUT/'||NEW.tenant_id::text||'/'||NEW.part_id::text,0));
          NEW.writer_xid := pg_current_xact_id();
          RETURN NEW;
        END $pin$;
        REVOKE ALL ON FUNCTION cp6_fin_inv_v1.pin_input() FROM PUBLIC;
        CREATE TRIGGER pin_input BEFORE INSERT ON cp6_fin_inv_v1.inputs
          FOR EACH ROW EXECUTE FUNCTION cp6_fin_inv_v1.pin_input();

        CREATE TABLE cp6_fin_inv_v1.preparations (
          tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, receipt_id uuid NOT NULL, part_id uuid NOT NULL,
          actor_id uuid NOT NULL, command_id uuid NOT NULL, observed_at timestamptz NOT NULL,
          knowledge_cut pg_snapshot NOT NULL, binding_digest text NOT NULL,
          writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
          PRIMARY KEY(tenant_id,command_id)
        );
        -- C01 在可信分区持久化拒绝，不向请求自报的分区写任何业务事实。
        CREATE TABLE cp6_fin_inv_v1.failed_history (
          tenant_id uuid NOT NULL, command_id uuid NOT NULL, table_name text NOT NULL,
          original bytea NOT NULL CHECK(octet_length(original)>0), writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
          CHECK(table_name IN ('CommandBinding','ObjectIdentity','CommandTerminalSlot','TerminalCommandReceipt','CommandFailure','Audit')),
          PRIMARY KEY(tenant_id,command_id,table_name),
          FOREIGN KEY(tenant_id,command_id) REFERENCES cp6_fin_inv_v1.preparations
        );
        -- 同一物理根与 GR 叶只允许一份原业务正文。传输、政策与知识切点不改变经济身份。
        CREATE TABLE cp6_fin_inv_v1.sources (
          tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, part_id uuid NOT NULL, receipt_id uuid NOT NULL,
          stock_operation uuid NOT NULL, stock_root uuid NOT NULL, movement_id uuid NOT NULL,
          core_digest text NOT NULL CHECK(core_digest ~ '^[0-9a-f]{64}$'),
          source_digest text NOT NULL CHECK(source_digest ~ '^[0-9a-f]{64}$'),
          envelope bytea NOT NULL, portion bytea NOT NULL, lineage bytea NOT NULL,
          base_qty text NOT NULL CHECK(base_qty ~ '^(0|[1-9][0-9]*)([.][0-9]{1,12})?$' AND base_qty ~ '[1-9]'),
          writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
          PRIMARY KEY(tenant_id,ledger_id,part_id),
          UNIQUE(tenant_id,ledger_id,stock_root), UNIQUE(tenant_id,ledger_id,movement_id),
          UNIQUE(tenant_id,ledger_id,core_digest), UNIQUE(tenant_id,ledger_id,receipt_id,part_id)
        );
        CREATE TABLE cp6_fin_inv_v1.observations (
          tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, part_id uuid NOT NULL,
          revision bigint NOT NULL CHECK(revision>=0), knowledge_cut pg_snapshot NOT NULL, observed_at timestamptz NOT NULL,
          head_digest text NOT NULL CHECK(head_digest ~ '^[0-9a-f]{64}$'),
          ownership bytea NOT NULL, evidence bytea, status text NOT NULL, uow_id uuid NOT NULL,
          writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
          PRIMARY KEY(tenant_id,ledger_id,part_id,revision),
          UNIQUE(tenant_id,ledger_id,part_id,revision,head_digest),
          FOREIGN KEY(tenant_id,ledger_id,part_id) REFERENCES cp6_fin_inv_v1.sources
        );
        CREATE TABLE cp6_fin_inv_v1.current_heads (
          tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, part_id uuid NOT NULL,
          revision bigint NOT NULL, head_digest text NOT NULL, balance_version bigint NOT NULL CHECK(balance_version IN (1,2)),
          PRIMARY KEY(tenant_id,ledger_id,part_id),
          FOREIGN KEY(tenant_id,ledger_id,part_id,revision,head_digest) REFERENCES cp6_fin_inv_v1.observations(tenant_id,ledger_id,part_id,revision,head_digest)
        );
        CREATE TABLE cp6_fin_inv_v1.commands (
          tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, scope_digest text NOT NULL, command_id uuid NOT NULL,
          actor_id uuid NOT NULL, receipt_id uuid NOT NULL, part_id uuid NOT NULL, operation text NOT NULL,
          binding_digest text NOT NULL, original bytea NOT NULL, uow_id uuid NOT NULL,
          writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
          PRIMARY KEY(tenant_id,scope_digest,command_id),
          UNIQUE(tenant_id,ledger_id,command_id,uow_id),
          CHECK(operation IN ('INV-C01','INV-C02') AND scope_digest ~ '^[0-9a-f]{64}$' AND binding_digest ~ '^[0-9a-f]{64}$'),
          FOREIGN KEY(tenant_id,ledger_id,receipt_id,part_id) REFERENCES cp6_fin_inv_v1.sources(tenant_id,ledger_id,receipt_id,part_id)
        );
        CREATE TABLE cp6_fin_inv_v1.effects (
          tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, effect_id uuid NOT NULL, uow_id uuid NOT NULL,
          part_id uuid NOT NULL, revision bigint NOT NULL, head_digest text NOT NULL, stable_key text NOT NULL,
          pool_key text NOT NULL, pool_revision bigint NOT NULL CHECK(pool_revision>0),
          basis bytea NOT NULL, result bytea NOT NULL, result_digest text NOT NULL,
          writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
          PRIMARY KEY(tenant_id,ledger_id,effect_id), UNIQUE(tenant_id,ledger_id,effect_id,uow_id),
          UNIQUE(tenant_id,ledger_id,stable_key), UNIQUE(tenant_id,ledger_id,part_id),
          UNIQUE(tenant_id,ledger_id,pool_key,pool_revision),
          FOREIGN KEY(tenant_id,ledger_id,part_id,revision,head_digest) REFERENCES cp6_fin_inv_v1.observations(tenant_id,ledger_id,part_id,revision,head_digest)
        );
        CREATE TABLE cp6_fin_inv_v1.lines (
          tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, effect_id uuid NOT NULL, uow_id uuid NOT NULL,
          unit_wire text NOT NULL, unit_digits text NOT NULL, unit_scale integer NOT NULL,
          raw_wire text NOT NULL, raw_digits text NOT NULL, raw_scale integer NOT NULL,
          final_wire text NOT NULL, currency text NOT NULL CHECK(currency ~ '^[A-Z]{3}$'),
          rounding_trace bytea NOT NULL, line bytea NOT NULL,
          CHECK(unit_scale BETWEEN 0 AND 18 AND raw_scale BETWEEN 0 AND 18),
          CHECK(unit_wire ~ '^(0|[1-9][0-9]*)([.][0-9]{1,18})?$' AND unit_digits=replace(unit_wire,'.','')
            AND unit_scale=length(split_part(unit_wire,'.',2)) AND unit_digits ~ '[1-9]'),
          CHECK(raw_wire ~ '^(0|[1-9][0-9]*)([.][0-9]{1,18})?$' AND raw_digits=replace(raw_wire,'.','')
            AND raw_scale=length(split_part(raw_wire,'.',2)) AND raw_digits ~ '[1-9]'),
          CHECK(final_wire ~ '^(0|[1-9][0-9]*)([.][0-9]{1,8})?$'),
          PRIMARY KEY(tenant_id,ledger_id,effect_id),
          FOREIGN KEY(tenant_id,ledger_id,effect_id,uow_id) REFERENCES cp6_fin_inv_v1.effects(tenant_id,ledger_id,effect_id,uow_id)
        );
        CREATE TABLE cp6_fin_inv_v1.heads (
          tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, effect_id uuid NOT NULL, uow_id uuid NOT NULL,
          version bigint NOT NULL DEFAULT 1 CHECK(version>0), state text NOT NULL DEFAULT 'APPLIED',
          PRIMARY KEY(tenant_id,ledger_id,effect_id),
          FOREIGN KEY(tenant_id,ledger_id,effect_id,uow_id) REFERENCES cp6_fin_inv_v1.effects(tenant_id,ledger_id,effect_id,uow_id)
        );
        CREATE TABLE cp6_fin_inv_v1.layers (
          tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, effect_id uuid NOT NULL, uow_id uuid NOT NULL,
          layer_id uuid NOT NULL, original bytea NOT NULL, grni_candidate bytea NOT NULL,
          PRIMARY KEY(tenant_id,ledger_id,layer_id), UNIQUE(tenant_id,ledger_id,effect_id),
          FOREIGN KEY(tenant_id,ledger_id,effect_id,uow_id) REFERENCES cp6_fin_inv_v1.effects(tenant_id,ledger_id,effect_id,uow_id)
        );
        CREATE TABLE cp6_fin_inv_v1.outbox (
          tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, effect_id uuid NOT NULL, uow_id uuid NOT NULL,
          original bytea NOT NULL, PRIMARY KEY(tenant_id,ledger_id,effect_id),
          FOREIGN KEY(tenant_id,ledger_id,effect_id,uow_id) REFERENCES cp6_fin_inv_v1.effects(tenant_id,ledger_id,effect_id,uow_id)
        );
        CREATE TABLE cp6_fin_inv_v1.checkpoints (
          tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, command_id uuid NOT NULL, uow_id uuid NOT NULL,
          state text NOT NULL CHECK(state IN ('WAITING_DEPENDENCY','COMMITTED')), original bytea NOT NULL,
          PRIMARY KEY(tenant_id,ledger_id,command_id,uow_id),
          FOREIGN KEY(tenant_id,ledger_id,command_id,uow_id) REFERENCES cp6_fin_inv_v1.commands(tenant_id,ledger_id,command_id,uow_id)
        );
        CREATE TABLE cp6_fin_inv_v1.terminal_slots (
          tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, command_id uuid NOT NULL, uow_id uuid NOT NULL,
          receipt bytea NOT NULL, result bytea NOT NULL, effect_id uuid,
          PRIMARY KEY(tenant_id,ledger_id,command_id,uow_id),
          FOREIGN KEY(tenant_id,ledger_id,command_id,uow_id) REFERENCES cp6_fin_inv_v1.checkpoints,
          FOREIGN KEY(tenant_id,ledger_id,effect_id) REFERENCES cp6_fin_inv_v1.effects
        );

        REVOKE ALL ON ALL TABLES IN SCHEMA cp6_fin_inv_v1 FROM PUBLIC;
        DO $acl$
        DECLARE r record;
        BEGIN
          FOR r IN SELECT DISTINCT p.rolname FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) a
            JOIN pg_roles p ON p.oid=a.grantee
            WHERE n.nspname='cp6_fin_inv_v1' AND a.grantee<>n.nspowner
          LOOP
            EXECUTE format('REVOKE ALL ON SCHEMA cp6_fin_inv_v1 FROM %I',r.rolname);
          END LOOP;
          FOR r IN SELECT DISTINCT p.rolname FROM pg_proc f CROSS JOIN LATERAL aclexplode(f.proacl) a
            JOIN pg_roles p ON p.oid=a.grantee
            WHERE f.pronamespace='cp6_fin_inv_v1'::regnamespace AND a.grantee<>f.proowner
          LOOP
            EXECUTE format('REVOKE ALL ON ALL FUNCTIONS IN SCHEMA cp6_fin_inv_v1 FROM %I',r.rolname);
          END LOOP;
          FOR r IN SELECT DISTINCT p.rolname FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
            JOIN pg_roles p ON p.oid=a.grantee
            WHERE c.relnamespace='cp6_fin_inv_v1'::regnamespace AND a.grantee<>c.relowner
          LOOP
            EXECUTE format('REVOKE ALL ON ALL TABLES IN SCHEMA cp6_fin_inv_v1 FROM %I',r.rolname);
          END LOOP;
          FOR r IN WITH grants AS (
            SELECT c.oid,a.grantee,a.privilege_type FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
            WHERE c.oid IN ('cp6_main_owner_v1.operations'::regclass,'cp6_pur_gr_v1.receipts'::regclass,
              'cp6_stock_posting_v1.results'::regclass,'cp6_inbound_receipt_v1.requests'::regclass,
              'cp6_fin_mfg_v1.ledgers'::regclass) AND a.grantee<>0
          )
          SELECT p.rolname,bool_or(g.oid='cp6_main_owner_v1.operations'::regclass AND g.privilege_type='INSERT') AS writable
          FROM grants g JOIN pg_roles p ON p.oid=g.grantee
          WHERE (SELECT count(DISTINCT n.oid) FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) a
            WHERE n.nspname IN ('cp6_main_owner_v1','cp6_pur_gr_v1','cp6_stock_posting_v1','cp6_inbound_receipt_v1','cp6_fin_mfg_v1')
              AND a.grantee=g.grantee AND a.privilege_type='USAGE')=5
          GROUP BY g.grantee,p.rolname HAVING count(DISTINCT g.oid) FILTER(WHERE g.privilege_type='SELECT')=5
          LOOP
            EXECUTE format('GRANT USAGE ON SCHEMA cp6_fin_inv_v1 TO %I',r.rolname);
            EXECUTE format('GRANT SELECT ON ALL TABLES IN SCHEMA cp6_fin_inv_v1 TO %I',r.rolname);
            IF r.writable THEN
              EXECUTE format('GRANT INSERT ON cp6_fin_inv_v1.preparations,cp6_fin_inv_v1.failed_history,cp6_fin_inv_v1.sources,
                cp6_fin_inv_v1.observations,cp6_fin_inv_v1.current_heads,
                cp6_fin_inv_v1.commands,cp6_fin_inv_v1.effects,cp6_fin_inv_v1.lines,cp6_fin_inv_v1.heads,
                cp6_fin_inv_v1.layers,cp6_fin_inv_v1.outbox,cp6_fin_inv_v1.checkpoints,cp6_fin_inv_v1.terminal_slots TO %I',r.rolname);
              EXECUTE format('GRANT UPDATE (revision,head_digest,balance_version) ON cp6_fin_inv_v1.current_heads TO %I',r.rolname);
            END IF;
          END LOOP;
        END $acl$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("库存收货价值原件只允许前滚。");
}
