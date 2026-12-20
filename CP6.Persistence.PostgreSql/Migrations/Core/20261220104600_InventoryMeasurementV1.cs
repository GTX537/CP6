using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261220104600_InventoryMeasurementV1")]
public sealed class InventoryMeasurementV1 : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        -- 保留原始文本和位数检查。只有两列同时为零且随行存有合法零原件才准入。
        DO $digits$
        DECLARE r record;
        BEGIN
          FOR r IN SELECT conname FROM pg_constraint WHERE conrelid='cp6_fin_inv_v1.lines'::regclass AND contype='c'
            AND pg_get_constraintdef(oid) LIKE '%_digits%' AND pg_get_constraintdef(oid) LIKE '%[1-9]%'
          LOOP
            EXECUTE format('ALTER TABLE cp6_fin_inv_v1.lines DROP CONSTRAINT %I',r.conname);
          END LOOP;
        END $digits$;
        ALTER TABLE cp6_fin_inv_v1.lines ADD COLUMN zero_proof bytea,
          ADD CONSTRAINT inv_wire_digits CHECK(
            unit_wire ~ '^(0|[1-9][0-9]*)([.][0-9]{1,18})?$' AND unit_digits=replace(unit_wire,'.','')
            AND unit_scale=length(split_part(unit_wire,'.',2)) AND raw_wire ~ '^(0|[1-9][0-9]*)([.][0-9]{1,18})?$'
            AND raw_digits=replace(raw_wire,'.','') AND raw_scale=length(split_part(raw_wire,'.',2))
            AND ((unit_digits ~ '[1-9]' AND raw_digits ~ '[1-9]' AND zero_proof IS NULL)
              OR (unit_digits !~ '[1-9]' AND raw_digits !~ '[1-9]' AND final_wire !~ '[1-9]'
                AND zero_proof IS NOT NULL AND octet_length(zero_proof)>0)));
        CREATE TABLE cp6_fin_inv_v1.pool_heads(
          tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, pool_key text NOT NULL CHECK(pool_key ~ '^[a-f0-9]{64}$'),
          revision bigint NOT NULL CHECK(revision>=0), PRIMARY KEY(tenant_id,ledger_id,pool_key)
        );
        CREATE TABLE cp6_fin_inv_v1.pool_revisions(
          tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, pool_key text NOT NULL,
          revision bigint NOT NULL CHECK(revision>0), uow_id uuid NOT NULL, original bytea NOT NULL,
          value_n text NOT NULL CHECK(value_n ~ '^(0|[1-9][0-9]*)$'), value_d text NOT NULL CHECK(value_d ~ '^[1-9][0-9]*$'),
          writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
          PRIMARY KEY(tenant_id,ledger_id,pool_key,revision), UNIQUE(tenant_id,ledger_id,uow_id),
          FOREIGN KEY(tenant_id,ledger_id,pool_key) REFERENCES cp6_fin_inv_v1.pool_heads,
          CHECK(octet_length(original)>0)
        );
        -- 专业发行方追加整份依据。当前头由同一业务号下已提交的最高版确定，业务登录无发行权。
        CREATE TABLE cp6_fin_inv_v1.measure_inputs(
          tenant_id uuid NOT NULL, environment_id uuid NOT NULL, ledger_id uuid NOT NULL, work_id uuid NOT NULL,
          revision bigint NOT NULL CHECK(revision>0), original bytea NOT NULL CHECK(octet_length(original)>0),
          writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
          PRIMARY KEY(tenant_id,environment_id,ledger_id,work_id,revision)
        );
        CREATE FUNCTION cp6_fin_inv_v1.pin_measure() RETURNS trigger LANGUAGE plpgsql SET search_path=pg_catalog AS $body$
        BEGIN
          PERFORM pg_advisory_xact_lock(hashtextextended('FIN-INV-MEASURE/'||NEW.tenant_id::text||'/'||NEW.work_id::text,0));
          NEW.writer_xid := pg_current_xact_id();
          RETURN NEW;
        END $body$;
        CREATE TRIGGER pin_measure BEFORE INSERT ON cp6_fin_inv_v1.measure_inputs
          FOR EACH ROW EXECUTE FUNCTION cp6_fin_inv_v1.pin_measure();
        CREATE TABLE cp6_fin_inv_v1.measure_preparations(
          tenant_id uuid NOT NULL, environment_id uuid NOT NULL, ledger_id uuid NOT NULL, work_id uuid NOT NULL,
          revision bigint NOT NULL, actor_id uuid NOT NULL, command_id uuid NOT NULL,
          observed_at timestamptz NOT NULL, knowledge_cut pg_snapshot NOT NULL, original bytea NOT NULL,
          writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
          PRIMARY KEY(tenant_id,command_id), UNIQUE(tenant_id,ledger_id,work_id,command_id,actor_id),
          FOREIGN KEY(tenant_id,environment_id,ledger_id,work_id,revision) REFERENCES cp6_fin_inv_v1.measure_inputs
        );
        CREATE TABLE cp6_fin_inv_v1.measure_results(
          tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, work_id uuid NOT NULL, command_id uuid NOT NULL,
          actor_id uuid NOT NULL, uow_id uuid NOT NULL, effect_id uuid NOT NULL, stable_key text NOT NULL,
          occurred_at timestamptz NOT NULL, pool_key text NOT NULL, pool_revision bigint NOT NULL,
          original bytea NOT NULL, receipt bytea NOT NULL, result bytea NOT NULL, checkpoint bytea NOT NULL,
          writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
          PRIMARY KEY(tenant_id,ledger_id,work_id), UNIQUE(tenant_id,command_id),
          UNIQUE(tenant_id,ledger_id,stable_key), UNIQUE(tenant_id,ledger_id,effect_id,uow_id),
          FOREIGN KEY(tenant_id,ledger_id,work_id,command_id,actor_id)
            REFERENCES cp6_fin_inv_v1.measure_preparations(tenant_id,ledger_id,work_id,command_id,actor_id),
          FOREIGN KEY(tenant_id,ledger_id,uow_id) REFERENCES cp6_fin_inv_v1.pool_revisions(tenant_id,ledger_id,uow_id),
          FOREIGN KEY(tenant_id,ledger_id,pool_key,pool_revision) REFERENCES cp6_fin_inv_v1.pool_revisions
        );
        CREATE TABLE cp6_fin_inv_v1.measure_uses(
          tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, effect_id uuid NOT NULL, uow_id uuid NOT NULL,
          layer_id uuid NOT NULL, layer_version bigint NOT NULL CHECK(layer_version>0), original bytea NOT NULL,
          PRIMARY KEY(tenant_id,ledger_id,layer_id,layer_version),
          FOREIGN KEY(tenant_id,ledger_id,layer_id) REFERENCES cp6_fin_inv_v1.layers,
          FOREIGN KEY(tenant_id,ledger_id,effect_id,uow_id) REFERENCES cp6_fin_inv_v1.measure_results(tenant_id,ledger_id,effect_id,uow_id)
        );
        CREATE TABLE cp6_fin_inv_v1.measure_outbox(
          tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, effect_id uuid NOT NULL, uow_id uuid NOT NULL, original bytea NOT NULL,
          PRIMARY KEY(tenant_id,ledger_id,effect_id),
          FOREIGN KEY(tenant_id,ledger_id,effect_id,uow_id) REFERENCES cp6_fin_inv_v1.measure_results(tenant_id,ledger_id,effect_id,uow_id)
        );
        DO $acl$
        DECLARE r record; obj regclass;
        BEGIN
          FOR obj IN SELECT oid FROM pg_class WHERE relnamespace='cp6_fin_inv_v1'::regnamespace AND relkind='r'
            AND relname IN ('pool_heads','pool_revisions','measure_inputs','measure_preparations','measure_results','measure_uses','measure_outbox')
          LOOP
            EXECUTE format('REVOKE ALL ON %s FROM PUBLIC',obj);
            FOR r IN SELECT DISTINCT p.rolname FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
              JOIN pg_roles p ON p.oid=a.grantee WHERE c.oid=obj AND a.grantee<>c.relowner
            LOOP
              EXECUTE format('REVOKE ALL ON %s FROM %I',obj,r.rolname);
            END LOOP;
          END LOOP;
          REVOKE ALL ON FUNCTION cp6_fin_inv_v1.pin_measure() FROM PUBLIC;
          FOR r IN SELECT DISTINCT p.rolname FROM pg_proc f CROSS JOIN LATERAL aclexplode(f.proacl) a
            JOIN pg_roles p ON p.oid=a.grantee WHERE f.oid='cp6_fin_inv_v1.pin_measure()'::regprocedure AND a.grantee<>f.proowner
          LOOP
            EXECUTE format('REVOKE ALL ON FUNCTION cp6_fin_inv_v1.pin_measure() FROM %I',r.rolname);
          END LOOP;
          FOR r IN SELECT p.rolname, count(DISTINCT c.oid) FILTER(WHERE a.privilege_type='INSERT')=3 AS writable
            FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a JOIN pg_roles p ON p.oid=a.grantee
            WHERE c.oid IN ('cp6_fin_inv_v1.effects'::regclass,'cp6_fin_inv_v1.layers'::regclass,'cp6_fin_inv_v1.commands'::regclass)
            GROUP BY p.rolname HAVING count(DISTINCT c.oid) FILTER(WHERE a.privilege_type='SELECT')=3
          LOOP
            EXECUTE format('GRANT SELECT ON cp6_fin_inv_v1.pool_heads,cp6_fin_inv_v1.pool_revisions,
              cp6_fin_inv_v1.measure_inputs,cp6_fin_inv_v1.measure_preparations,cp6_fin_inv_v1.measure_results,
              cp6_fin_inv_v1.measure_uses,cp6_fin_inv_v1.measure_outbox TO %I',r.rolname);
            IF r.writable THEN
              EXECUTE format('GRANT INSERT ON cp6_fin_inv_v1.pool_heads,cp6_fin_inv_v1.pool_revisions,
                cp6_fin_inv_v1.measure_preparations,cp6_fin_inv_v1.measure_results,
                cp6_fin_inv_v1.measure_uses,cp6_fin_inv_v1.measure_outbox TO %I',r.rolname);
              EXECUTE format('GRANT UPDATE(revision) ON cp6_fin_inv_v1.pool_heads TO %I',r.rolname);
            END IF;
          END LOOP;
        END $acl$;
        """);

    protected override void Down(MigrationBuilder migration) =>
        throw new NotSupportedException("库存计量原件只允许前滚。");
}
