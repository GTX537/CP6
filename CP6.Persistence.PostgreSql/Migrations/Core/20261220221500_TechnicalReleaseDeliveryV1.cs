using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context))]
[Migration("20261220221500_TechnicalReleaseDeliveryV1")]
public sealed class TechnicalReleaseDeliveryV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE cp6_main_owner_v1.technical_releases (
            environment_id uuid NOT NULL, tenant_id uuid NOT NULL, release_id uuid NOT NULL,
            revision integer NOT NULL CHECK (revision > 0), operation_id uuid NOT NULL,
            result_digest text NOT NULL CHECK (result_digest ~ '^[a-f0-9]{64}$'),
            owner text NOT NULL DEFAULT 'Main.Plm.TechnicalRelease.v1' CHECK (owner='Main.Plm.TechnicalRelease.v1'),
            previous integer GENERATED ALWAYS AS (nullif(revision-1,0)) STORED,
            PRIMARY KEY(environment_id,tenant_id,release_id,revision), UNIQUE(tenant_id,operation_id),
            FOREIGN KEY(tenant_id,owner,operation_id) REFERENCES cp6_main_owner_v1.operations(tenant_id,owner,operation_id),
            FOREIGN KEY(environment_id,tenant_id,release_id,previous) REFERENCES cp6_main_owner_v1.technical_releases
        );
        CREATE TABLE cp6_main_owner_v1.technical_dispatch_links (
            environment_id uuid NOT NULL, tenant_id uuid NOT NULL, dispatch_id uuid NOT NULL,
            release_id uuid NOT NULL, revision integer NOT NULL,
            PRIMARY KEY(environment_id,tenant_id,dispatch_id),
            FOREIGN KEY(environment_id,tenant_id,dispatch_id) REFERENCES cp6_engineering_baseline_v1.release_intents,
            FOREIGN KEY(environment_id,tenant_id,release_id,revision) REFERENCES cp6_main_owner_v1.technical_releases
        );
        CREATE TABLE cp6_main_owner_v1.technical_messages (
            "Id" uuid PRIMARY KEY, "MessageId" varchar(128) NOT NULL UNIQUE, "TenantId" uuid NOT NULL,
            "TopicName" varchar(249) NOT NULL CHECK ("TopicName"='main.plm.mes.work-order.technical.v1'),
            "PartitionKey" varchar(512) NOT NULL, "Payload" bytea NOT NULL, "PayloadSha256" varchar(64) NOT NULL,
            "CorrelationId" varchar(128) NOT NULL, "CausationId" varchar(128) NOT NULL, "AggregateId" varchar(128) NOT NULL,
            "AggregateVersion" integer NOT NULL CHECK ("AggregateVersion"=1),
            "Status" integer NOT NULL, "AttemptCount" integer NOT NULL, "CreatedAtUtc" timestamptz NOT NULL,
            "AvailableAtUtc" timestamptz NOT NULL, "LeaseOwner" varchar(128), "LeaseToken" varchar(32),
            "LeaseExpiresAtUtc" timestamptz, "PublishedAtUtc" timestamptz, "DeadLetteredAtUtc" timestamptz,
            "LastErrorCode" varchar(128), "SupportReference" varchar(128),
            operation_id uuid GENERATED ALWAYS AS ("CausationId"::uuid) STORED,
            UNIQUE("TenantId","AggregateId"), CHECK (lower("PayloadSha256")=encode(sha256("Payload"),'hex')),
            FOREIGN KEY("TenantId",operation_id) REFERENCES cp6_main_owner_v1.technical_releases(tenant_id,operation_id)
        );
        DO $acl$
        DECLARE tbl text; entry record;
        BEGIN
          FOREACH tbl IN ARRAY ARRAY['technical_releases','technical_dispatch_links','technical_messages'] LOOP
            EXECUTE format('CREATE TRIGGER technical_immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_main_owner_v1.%I
              FOR EACH STATEMENT EXECUTE FUNCTION cp6_scope_authorization_v1.immutable()',tbl);
            EXECUTE format('REVOKE ALL ON cp6_main_owner_v1.%I FROM PUBLIC',tbl);
            FOR entry IN SELECT DISTINCT r.rolname FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
              JOIN pg_roles r ON r.oid=a.grantee WHERE c.oid=to_regclass('cp6_main_owner_v1.'||tbl) AND a.grantee<>c.relowner
            LOOP
              EXECUTE format('REVOKE ALL ON cp6_main_owner_v1.%I FROM %I',tbl,entry.rolname);
            END LOOP;
            -- 版本读者不能据此读取交付。只跟随原命令与用途版本的直接业务角色，不展开继承。
            FOR entry IN
              SELECT r.rolname,a.privilege_type FROM pg_class j
                CROSS JOIN LATERAL aclexplode(j.relacl) a JOIN pg_roles r ON r.oid=a.grantee
              WHERE j.oid='cp6_main_owner_v1.operations'::regclass AND a.grantee<>j.relowner
                AND a.privilege_type IN ('SELECT','INSERT')
                AND EXISTS (SELECT FROM pg_class v CROSS JOIN LATERAL aclexplode(v.relacl) p
                  WHERE v.oid='cp6_main_owner_v1.release_use_versions'::regclass AND p.grantee=r.oid AND p.privilege_type='SELECT')
                AND EXISTS (SELECT FROM pg_class w CROSS JOIN LATERAL aclexplode(w.relacl) p
                  WHERE w.oid='public."T_WorkOrder"'::regclass AND p.grantee=r.oid AND p.privilege_type='SELECT')
            LOOP
              EXECUTE format('GRANT %s ON cp6_main_owner_v1.%I TO %I',entry.privilege_type,tbl,entry.rolname);
            END LOOP;
          END LOOP;
        END $acl$;

        INSERT INTO public."Sys_MenuAction"("Id","MenuId","ActionCode","ActionName","Sort","TenantId","CreateDate")
          SELECT gen_random_uuid(),m."MenuId",a.code,a.label,a.seq,t."Id",LOCALTIMESTAMP
          FROM public."Sys_Menus" m CROSS JOIN public."Sys_Tenants" t CROSS JOIN (VALUES
            ('mes-work-order','technical.receive','收存工单技术交付',51),
            ('mes-work-order','technical.respond','答复工单技术义务',52),
            ('mes-work-order','technical.check','核查工单技术准备',53),
            ('plm-release-use','technical.issue','签发工单技术发布版',54),
            ('plm-release-use','technical.send','投递工单技术原文',55)) a(menu,code,label,seq)
            WHERE m."MenuKey"=a.menu AND NOT EXISTS (SELECT FROM public."Sys_MenuAction" x WHERE x."MenuId"=m."MenuId"
            AND x."TenantId"=t."Id" AND x."ActionCode"=a.code);
        """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("技术发布版本与收件原件仅支持前向迁移。");
}
