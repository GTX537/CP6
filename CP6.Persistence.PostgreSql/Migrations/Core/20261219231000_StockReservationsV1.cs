using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261219231000_StockReservationsV1")]
public sealed class StockReservationsV1 : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE SCHEMA cp6_reservation_v1;
        REVOKE ALL ON SCHEMA cp6_reservation_v1 FROM PUBLIC;
        CREATE TABLE cp6_reservation_v1.entries (
            tenant_id uuid NOT NULL, id uuid NOT NULL, request_id uuid NOT NULL, action_id uuid,
            environment_id uuid NOT NULL, actor_id uuid NOT NULL, mode text NOT NULL CHECK(mode IN ('REAL','DEMO')),
            step text NOT NULL CHECK(step IN ('register','draft','plan','prepare','commit')),
            kind text, producer text COLLATE "C", source_id text COLLATE "C",
            demand text COLLATE "C", grant_id text COLLATE "C", demand_from numeric(21,8), demand_to numeric(21,8),
            reservation_id uuid, claim_id uuid, stock_id uuid, revision bigint,
            body bytea NOT NULL, writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
            recorded_at timestamptz NOT NULL DEFAULT clock_timestamp(),
            PRIMARY KEY(tenant_id,id),
            CHECK(step<>'register' OR (request_id=id AND producer IS NOT NULL AND source_id IS NOT NULL
                AND demand IS NOT NULL AND grant_id IS NOT NULL AND demand_from>=0 AND demand_to>demand_from)),
            CHECK(step<>'commit' OR (stock_id IS NOT NULL AND claim_id IS NOT NULL AND revision>0)));
        CREATE UNIQUE INDEX original_source ON cp6_reservation_v1.entries(tenant_id,producer,source_id) WHERE step='register';
        CREATE INDEX demand_budget ON cp6_reservation_v1.entries(tenant_id,demand,demand_from,demand_to);
        CREATE INDEX scalar_budget ON cp6_reservation_v1.entries(tenant_id,grant_id);
        CREATE UNIQUE INDEX single_creation ON cp6_reservation_v1.entries(tenant_id,request_id)
            WHERE step='draft' AND kind='CREATE_CLAIM';
        CREATE UNIQUE INDEX frozen_action ON cp6_reservation_v1.entries(tenant_id,action_id,step)
            WHERE step IN ('prepare','commit');
        CREATE UNIQUE INDEX stock_effect ON cp6_reservation_v1.entries(tenant_id,stock_id) WHERE step='commit';
        CREATE UNIQUE INDEX claim_revision ON cp6_reservation_v1.entries(tenant_id,claim_id,revision) WHERE step='commit';
        CREATE UNIQUE INDEX single_reservation ON cp6_reservation_v1.entries(tenant_id,reservation_id)
            WHERE step='commit' AND kind='CREATE_CLAIM';
        CREATE INDEX request_history ON cp6_reservation_v1.entries(tenant_id,request_id,step,revision);

        CREATE TABLE cp6_reservation_v1.commands (
            tenant_id uuid NOT NULL, command_id uuid NOT NULL, entry_id uuid NOT NULL, actor_id uuid NOT NULL,
            owner text COLLATE "C" GENERATED ALWAYS AS ('Main.Wms.Reservation.v1') STORED,
            client_key uuid, step text NOT NULL, target uuid NOT NULL, digest text NOT NULL,
            writer_xid xid8 NOT NULL DEFAULT pg_current_xact_id(),
            PRIMARY KEY(tenant_id,command_id),
            FOREIGN KEY(tenant_id,entry_id) REFERENCES cp6_reservation_v1.entries(tenant_id,id),
            FOREIGN KEY(tenant_id,owner,command_id) REFERENCES cp6_main_owner_v1.operations(tenant_id,owner,operation_id));
        CREATE INDEX client_command ON cp6_reservation_v1.commands(tenant_id,actor_id,step,client_key);

        CREATE TABLE cp6_reservation_v1.demand_map (
            tenant_id uuid NOT NULL, entry_id uuid NOT NULL, ordinal integer NOT NULL,
            demand_from numeric(21,8) NOT NULL, demand_to numeric(21,8) NOT NULL,
            root_id uuid, root_from numeric(21,8), root_to numeric(21,8),
            stock_event uuid NOT NULL, binding_id uuid, allocation_id uuid,
            PRIMARY KEY(tenant_id,entry_id,ordinal),
            FOREIGN KEY(tenant_id,entry_id) REFERENCES cp6_reservation_v1.entries(tenant_id,id),
            CHECK(demand_from>=0 AND demand_to>demand_from),
            CHECK((root_id IS NULL AND root_from IS NULL AND root_to IS NULL AND binding_id IS NULL AND allocation_id IS NULL)
               OR (root_id IS NOT NULL AND root_from IS NOT NULL AND root_to IS NOT NULL AND root_from>=0
                   AND root_to-root_from=demand_to-demand_from AND binding_id IS NOT NULL)));
        CREATE INDEX root_lookup ON cp6_reservation_v1.demand_map(tenant_id,root_id,root_from,root_to);
        CREATE TABLE cp6_reservation_v1.outbox (
            tenant_id uuid NOT NULL, entry_id uuid NOT NULL, event_kind text NOT NULL, payload bytea NOT NULL,
            recorded_at timestamptz NOT NULL DEFAULT clock_timestamp(),
            PRIMARY KEY(tenant_id,entry_id),
            FOREIGN KEY(tenant_id,entry_id) REFERENCES cp6_reservation_v1.entries(tenant_id,id));

        DO $acl$
        DECLARE t text; g record;
        BEGIN
          FOR g IN SELECT DISTINCT r.rolname FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) a
            JOIN pg_roles r ON a.grantee=r.oid WHERE n.nspname='cp6_reservation_v1' AND r.oid<>n.nspowner
          LOOP EXECUTE format('REVOKE ALL ON SCHEMA cp6_reservation_v1 FROM %I',g.rolname); END LOOP;
          FOREACH t IN ARRAY ARRAY['entries','commands','demand_map','outbox'] LOOP
            EXECUTE format('CREATE TRIGGER immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_reservation_v1.%I
                FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable()',t);
            EXECUTE format('CREATE TRIGGER authority_gate BEFORE INSERT ON cp6_reservation_v1.%I
                FOR EACH STATEMENT EXECUTE FUNCTION cp6_authentication_v1.before_change()',t);
            EXECUTE format('REVOKE ALL ON cp6_reservation_v1.%I FROM PUBLIC',t);
            FOR g IN SELECT DISTINCT r.rolname FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
              JOIN pg_roles r ON r.oid=a.grantee WHERE c.oid=to_regclass('cp6_reservation_v1.'||t) AND r.oid<>c.relowner
            LOOP EXECUTE format('REVOKE ALL ON cp6_reservation_v1.%I FROM %I',t,g.rolname); END LOOP;
            -- 同时直接持有库存动作原件和主命令相应权限的角色才继承，不向组成员展开。
            FOR g IN SELECT DISTINCT r.rolname,a.privilege_type FROM pg_class c
              CROSS JOIN LATERAL aclexplode(c.relacl) a JOIN pg_roles r ON r.oid=a.grantee
              WHERE c.oid='cp6_stock_posting_v1.action_results'::regclass AND r.oid<>c.relowner
                AND a.privilege_type IN ('SELECT','INSERT')
                AND EXISTS (SELECT FROM pg_class j CROSS JOIN LATERAL aclexplode(j.relacl) b
                    WHERE j.oid='cp6_main_owner_v1.operations'::regclass AND b.grantee=r.oid AND b.privilege_type=a.privilege_type)
                AND (SELECT count(DISTINCT n.oid) FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) u
                    WHERE n.nspname IN ('cp6_main_owner_v1','cp6_stock_posting_v1') AND u.grantee=r.oid AND u.privilege_type='USAGE')=2
            LOOP
              EXECUTE format('GRANT USAGE ON SCHEMA cp6_reservation_v1 TO %I',g.rolname);
              EXECUTE format('GRANT %s ON cp6_reservation_v1.%I TO %I',g.privilege_type,t,g.rolname);
            END LOOP;
          END LOOP;
        END $acl$;
        """);

    protected override void Down(MigrationBuilder migration) => throw new NotSupportedException("库存预留原件只能前滚。");
}
