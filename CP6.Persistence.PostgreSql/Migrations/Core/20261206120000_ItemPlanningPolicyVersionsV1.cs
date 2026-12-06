using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context))]
[Migration("20261206120000_ItemPlanningPolicyVersionsV1")]
public sealed class ItemPlanningPolicyVersionsV1 : Migration
{
    protected override void Up(MigrationBuilder migration) => migration.Sql("""
        CREATE SCHEMA cp6_plan_policy_v1;
        REVOKE ALL ON SCHEMA cp6_plan_policy_v1 FROM PUBLIC;

        CREATE TABLE cp6_plan_policy_v1.revisions (
          tenant_id uuid NOT NULL, id uuid NOT NULL, scope_key text NOT NULL, ordinal bigint NOT NULL,
          state text NOT NULL, item_cd text NOT NULL, body bytea NOT NULL, timeline bytea,
          PRIMARY KEY (tenant_id,id), UNIQUE (tenant_id,scope_key,ordinal),
          CHECK (ordinal > 0 AND char_length(scope_key)=64),
          CHECK ((state='DRAFT' AND timeline IS NULL) OR (state='FROZEN' AND timeline IS NOT NULL)));
        CREATE INDEX plan_policy_frozen_head ON cp6_plan_policy_v1.revisions (tenant_id,scope_key,ordinal DESC)
          WHERE state='FROZEN';
        CREATE INDEX plan_policy_history ON cp6_plan_policy_v1.revisions (tenant_id,item_cd,id);

        CREATE TABLE cp6_plan_policy_v1.runs (
          tenant_id uuid NOT NULL, id uuid NOT NULL, actor_id uuid NOT NULL, version_id uuid NOT NULL,
          control_id uuid NOT NULL, as_of timestamptz NOT NULL,
          PRIMARY KEY (tenant_id,id),
          FOREIGN KEY (tenant_id,version_id) REFERENCES cp6_plan_policy_v1.revisions (tenant_id,id),
          FOREIGN KEY (tenant_id,control_id) REFERENCES cp6_plan_policy_v1.revisions (tenant_id,id));

        CREATE TRIGGER immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_plan_policy_v1.revisions
          FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable();
        CREATE TRIGGER immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_plan_policy_v1.runs
          FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable();

        DO $acl$
        DECLARE target text; entry record; origin oid;
        BEGIN
          FOR entry IN SELECT DISTINCT rolname FROM pg_catalog.pg_namespace n
            CROSS JOIN LATERAL pg_catalog.aclexplode(n.nspacl) a JOIN pg_catalog.pg_roles r ON r.oid=a.grantee
            WHERE n.oid='cp6_plan_policy_v1'::regnamespace AND a.grantee<>n.nspowner
          LOOP
            EXECUTE pg_catalog.format('REVOKE ALL ON SCHEMA cp6_plan_policy_v1 FROM %I',entry.rolname);
          END LOOP;
          FOREACH target IN ARRAY ARRAY['revisions','runs'] LOOP
            EXECUTE pg_catalog.format('REVOKE ALL ON cp6_plan_policy_v1.%I FROM PUBLIC',target);
            FOR entry IN SELECT DISTINCT rolname FROM pg_catalog.pg_class c
              CROSS JOIN LATERAL pg_catalog.aclexplode(c.relacl) a JOIN pg_catalog.pg_roles r ON r.oid=a.grantee
              WHERE c.relnamespace='cp6_plan_policy_v1'::regnamespace AND c.relname=target AND a.grantee<>c.relowner
            LOOP
              EXECUTE pg_catalog.format('REVOKE ALL ON cp6_plan_policy_v1.%I FROM %I',target,entry.rolname);
            END LOOP;
            origin := CASE WHEN target='revisions' THEN 'public."Plan_ItemPlanningPolicy"'::regclass
                           ELSE 'public."Plan_MrpRun"'::regclass END;
            FOR entry IN SELECT DISTINCT r.rolname,a.privilege_type FROM pg_catalog.pg_class c
              JOIN pg_catalog.pg_namespace n ON n.oid=c.relnamespace
              CROSS JOIN LATERAL pg_catalog.aclexplode(c.relacl) a JOIN pg_catalog.pg_roles r ON r.oid=a.grantee
              WHERE c.oid=origin AND a.privilege_type IN ('SELECT','INSERT')
                AND EXISTS (SELECT FROM pg_catalog.aclexplode(coalesce(n.nspacl,pg_catalog.acldefault('n',n.nspowner))) u
                  WHERE u.grantee IN (0,a.grantee) AND u.privilege_type='USAGE')
            LOOP
              EXECUTE pg_catalog.format('GRANT USAGE ON SCHEMA cp6_plan_policy_v1 TO %I',entry.rolname);
              EXECUTE pg_catalog.format('GRANT %s ON cp6_plan_policy_v1.%I TO %I',entry.privilege_type,target,entry.rolname);
            END LOOP;
          END LOOP;
        END $acl$;
        """);

    protected override void Down(MigrationBuilder migration) =>
        throw new NotSupportedException("计划策略冻结版、区间和原运算记录只支持前滚。");
}
