using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261206205000_ArSourcePublicationV1")]
public sealed class ArSourcePublicationV1 : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE SCHEMA cp6_fin_ar_source_v1;

        CREATE TABLE cp6_fin_ar_source_v1.clocks (
            tenant_id uuid PRIMARY KEY, sequence bigint NOT NULL CHECK (sequence > 0),
            recorded_at timestamptz NOT NULL
        );
        CREATE TABLE cp6_fin_ar_source_v1.commits (
            tenant_id uuid NOT NULL, sequence bigint NOT NULL, transaction_id xid8 NOT NULL,
            recorded_at timestamptz NOT NULL,
            PRIMARY KEY (tenant_id,sequence), UNIQUE (tenant_id,transaction_id)
        );
        CREATE INDEX ar_source_commit_time ON cp6_fin_ar_source_v1.commits(tenant_id,recorded_at,sequence);

        CREATE TABLE cp6_fin_ar_source_v1.publications (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, id uuid NOT NULL,
            sequence bigint NOT NULL, payload jsonb NOT NULL,
            PRIMARY KEY (tenant_id,ledger_id,id),
            FOREIGN KEY (tenant_id,ledger_id) REFERENCES cp6_fin_mfg_v1.ledgers,
            FOREIGN KEY (tenant_id,sequence) REFERENCES cp6_fin_ar_source_v1.commits
        );
        CREATE INDEX ar_source_publication_cut ON cp6_fin_ar_source_v1.publications(tenant_id,ledger_id,sequence);
        CREATE TABLE cp6_fin_ar_source_v1.facts (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, id uuid NOT NULL, publication_id uuid NOT NULL,
            kind text COLLATE "C" NOT NULL CHECK (kind IN ('D13_OBLIGATION','D13_BALANCE','D14','D25','D17')),
            effective_date date NOT NULL, payload jsonb NOT NULL,
            PRIMARY KEY (tenant_id,ledger_id,id),
            FOREIGN KEY (tenant_id,ledger_id,publication_id) REFERENCES cp6_fin_ar_source_v1.publications
        );
        CREATE INDEX ar_source_fact_effective ON cp6_fin_ar_source_v1.facts(tenant_id,ledger_id,effective_date,id);
        CREATE TABLE cp6_fin_ar_source_v1.absorptions (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, effect_id uuid NOT NULL, input_id uuid NOT NULL,
            kind text COLLATE "C" NOT NULL CHECK (kind IN ('ABSORBS','DEPENDS_ON','RELEASES')),
            payload jsonb NOT NULL,
            PRIMARY KEY (tenant_id,ledger_id,effect_id,input_id,kind),
            CHECK (effect_id<>input_id),
            FOREIGN KEY (tenant_id,ledger_id,effect_id) REFERENCES cp6_fin_ar_source_v1.facts
        );
        CREATE TABLE cp6_fin_ar_source_v1.gl_sources (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, publication_id uuid NOT NULL,
            fact_key text COLLATE "C" NOT NULL, line_key text COLLATE "C" NOT NULL,
            source_version text COLLATE "C" NOT NULL, event_type text COLLATE "C" NOT NULL,
            policy_digest text COLLATE "C" NOT NULL, payload jsonb NOT NULL,
            PRIMARY KEY (tenant_id,ledger_id,fact_key,line_key,source_version,event_type,policy_digest),
            FOREIGN KEY (tenant_id,ledger_id,publication_id) REFERENCES cp6_fin_ar_source_v1.publications
        );

        CREATE TABLE cp6_fin_ar_source_v1.legacy_activity (
            tenant_id uuid NOT NULL, sequence bigint NOT NULL, original_table text COLLATE "C" NOT NULL,
            original_id uuid NOT NULL, before_digest text COLLATE "C" NOT NULL, after_digest text COLLATE "C" NOT NULL,
            PRIMARY KEY (tenant_id,sequence,original_table,original_id,before_digest,after_digest),
            FOREIGN KEY (tenant_id,sequence) REFERENCES cp6_fin_ar_source_v1.commits,
            CHECK (original_table IN ('Fin_ArInvoice','Fin_ArInvoiceLine','Fin_ArSettlement','Fin_Receipt')),
            CHECK (before_digest ~ '^([0-9a-f]{64})?$' AND after_digest ~ '^([0-9a-f]{64})?$'
                AND before_digest<>after_digest)
        );
        CREATE TABLE cp6_fin_ar_source_v1.legacy_mappings (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, original_table text COLLATE "C" NOT NULL,
            original_id uuid NOT NULL, original_digest text COLLATE "C" NOT NULL,
            disposition text COLLATE "C" NOT NULL CHECK (disposition IN ('MAPPED','NO_EFFECT','OUTSIDE_SCOPE')),
            fact_id uuid, evidence bytea NOT NULL CHECK (octet_length(evidence)>0),
            PRIMARY KEY (tenant_id,ledger_id,original_table,original_id,original_digest),
            FOREIGN KEY (tenant_id,ledger_id) REFERENCES cp6_fin_mfg_v1.ledgers,
            FOREIGN KEY (tenant_id,ledger_id,fact_id) REFERENCES cp6_fin_ar_source_v1.facts,
            CHECK (original_table IN ('Fin_ArInvoice','Fin_ArInvoiceLine','Fin_ArSettlement','Fin_Receipt')),
            CHECK (original_digest ~ '^[0-9a-f]{64}$'), CHECK ((disposition='MAPPED')=(fact_id IS NOT NULL))
        );
        CREATE TABLE cp6_fin_ar_source_v1.certificates (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, id uuid NOT NULL,
            sequence bigint NOT NULL, legacy_through bigint NOT NULL CHECK (legacy_through>=0),
            legacy_tail_count bigint NOT NULL CHECK (legacy_tail_count>=0),
            effective_from date NOT NULL, knowledge_from timestamptz NOT NULL,
            proofs jsonb NOT NULL, legacy_complete boolean NOT NULL,
            PRIMARY KEY (tenant_id,ledger_id,id),
            UNIQUE (tenant_id,ledger_id,sequence),
            FOREIGN KEY (tenant_id,ledger_id) REFERENCES cp6_fin_mfg_v1.ledgers,
            FOREIGN KEY (tenant_id,sequence) REFERENCES cp6_fin_ar_source_v1.commits,
            CHECK (jsonb_typeof(proofs)='object')
        );
        CREATE TABLE cp6_fin_ar_source_v1.gl_readers (
            tenant_id uuid NOT NULL, ledger_id uuid NOT NULL, principal_id uuid NOT NULL,
            PRIMARY KEY (tenant_id,ledger_id,principal_id),
            FOREIGN KEY (tenant_id,ledger_id) REFERENCES cp6_fin_mfg_v1.ledgers
        );

        CREATE FUNCTION cp6_fin_ar_source_v1.begin_cut(tenant uuid) RETURNS bigint
        LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $body$
        DECLARE seq bigint; at_time timestamptz; xid xid8 := pg_current_xact_id();
        BEGIN
            SELECT c.sequence INTO seq FROM cp6_fin_ar_source_v1.commits c
                WHERE c.tenant_id=tenant AND c.transaction_id=xid;
            IF FOUND THEN RETURN seq; END IF;
            INSERT INTO cp6_fin_ar_source_v1.clocks AS clock (tenant_id,sequence,recorded_at)
            VALUES (tenant,1,clock_timestamp())
            ON CONFLICT (tenant_id) DO UPDATE SET sequence=clock.sequence+1,
                recorded_at=greatest(clock_timestamp(),clock.recorded_at+interval '1 microsecond')
            RETURNING sequence,recorded_at INTO seq,at_time;
            INSERT INTO cp6_fin_ar_source_v1.commits VALUES (tenant,seq,xid,at_time);
            RETURN seq;
        END $body$;

        CREATE FUNCTION cp6_fin_ar_source_v1.note_legacy() RETURNS trigger
        LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,pg_temp SET TimeZone='UTC' AS $body$
        DECLARE old_digest text := ''; new_digest text := ''; before_row jsonb; after_row jsonb;
        DECLARE tenant uuid; row_id uuid; seq bigint; existing record;
        BEGIN
            IF TG_OP='TRUNCATE' THEN
                FOR existing IN EXECUTE format(
                    'SELECT src."TenantId" tenant,src."Id" id,encode(sha256(convert_to(to_jsonb(src)::text,''UTF8'')),''hex'') digest
                     FROM %I.%I src ORDER BY src."TenantId",src."Id"',TG_TABLE_SCHEMA,TG_TABLE_NAME)
                LOOP
                    seq:=cp6_fin_ar_source_v1.begin_cut(existing.tenant);
                    INSERT INTO cp6_fin_ar_source_v1.legacy_activity
                      VALUES(existing.tenant,seq,TG_TABLE_NAME,existing.id,existing.digest,'') ON CONFLICT DO NOTHING;
                END LOOP;
                RETURN NULL;
            END IF;
            IF TG_OP<>'INSERT' THEN
                before_row:=to_jsonb(OLD);
                old_digest:=encode(sha256(convert_to(before_row::text,'UTF8')),'hex');
            END IF;
            IF TG_OP<>'DELETE' THEN
                after_row:=to_jsonb(NEW);
                new_digest:=encode(sha256(convert_to(after_row::text,'UTF8')),'hex');
            END IF;
            IF old_digest=new_digest THEN RETURN NULL; END IF;
            IF TG_OP='UPDATE' AND (OLD."TenantId",OLD."Id") IS DISTINCT FROM (NEW."TenantId",NEW."Id") THEN
                -- 键移动分别保留旧范围删除和新范围发现，按租户顺序进入共同门。
                PERFORM cp6_fin_ar_source_v1.begin_cut(least(OLD."TenantId",NEW."TenantId"));
                PERFORM cp6_fin_ar_source_v1.begin_cut(greatest(OLD."TenantId",NEW."TenantId"));
                INSERT INTO cp6_fin_ar_source_v1.legacy_activity VALUES
                    (OLD."TenantId",cp6_fin_ar_source_v1.begin_cut(OLD."TenantId"),TG_TABLE_NAME,OLD."Id",old_digest,''),
                    (NEW."TenantId",cp6_fin_ar_source_v1.begin_cut(NEW."TenantId"),TG_TABLE_NAME,NEW."Id",'',new_digest)
                    ON CONFLICT DO NOTHING;
                RETURN NULL;
            END IF;
            tenant:=(coalesce(after_row,before_row)->>'TenantId')::uuid;
            row_id:=(coalesce(after_row,before_row)->>'Id')::uuid;
            seq:=cp6_fin_ar_source_v1.begin_cut(tenant);
            INSERT INTO cp6_fin_ar_source_v1.legacy_activity VALUES(tenant,seq,TG_TABLE_NAME,row_id,old_digest,new_digest)
                ON CONFLICT DO NOTHING;
            RETURN NULL;
        END $body$;

        CREATE FUNCTION cp6_fin_ar_source_v1.runtime_tenant() RETURNS uuid
        LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $body$
        DECLARE mapped uuid;
        BEGIN
            -- 隔离租户运行角色以登录目录绑定租户。共享 Core 入口以可信应用上下文绑定。
            IF to_regprocedure('cp6_tenancy_v1.current_tenant_id()') IS NULL OR EXISTS (
                SELECT FROM pg_catalog.pg_roles WHERE rolname=session_user AND (rolbypassrls OR rolsuper)) THEN
                RETURN NULL;
            END IF;
            EXECUTE 'SELECT cp6_tenancy_v1.current_tenant_id()' INTO mapped;
            RETURN mapped;
        END $body$;

        CREATE FUNCTION cp6_fin_ar_source_v1.publication_gate() RETURNS trigger
        LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $body$
        DECLARE mapped uuid := cp6_fin_ar_source_v1.runtime_tenant();
        BEGIN
            IF mapped IS NOT NULL AND mapped<>NEW.tenant_id THEN
                RAISE EXCEPTION USING ERRCODE='42501',MESSAGE='AR_SOURCE_SCOPE_DENIED';
            END IF;
            NEW.sequence:=cp6_fin_ar_source_v1.begin_cut(NEW.tenant_id);
            RETURN NEW;
        END $body$;

        CREATE FUNCTION cp6_fin_ar_source_v1.project_publication() RETURNS trigger
        LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $body$
        DECLARE item jsonb;
        BEGIN
            IF jsonb_typeof(NEW.payload->'facts') IS DISTINCT FROM 'array'
                OR jsonb_typeof(NEW.payload->'absorptions') IS DISTINCT FROM 'array'
                OR jsonb_typeof(NEW.payload->'glSources') IS DISTINCT FROM 'array'
                OR jsonb_array_length(NEW.payload->'facts')>100000
                OR jsonb_array_length(NEW.payload->'absorptions')>200000
                OR (jsonb_array_length(NEW.payload->'facts')=0 AND jsonb_array_length(NEW.payload->'glSources')=0) THEN
                RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='AR_SOURCE_PUBLICATION_INVALID';
            END IF;
            FOR item IN SELECT value FROM jsonb_array_elements(NEW.payload->'facts')
            LOOP
                IF item->'reference'->>'digest' IS DISTINCT FROM encode(sha256(decode(item->>'original','base64')),'hex')
                    OR (item->'reference'->>'id')::uuid IS DISTINCT FROM (item->>'id')::uuid
                    OR (item->'reference'->>'version')::bigint IS NULL OR (item->'reference'->>'version')::bigint<=0
                    OR coalesce(item->'reference'->>'owner','')<>'Finance AR'
                    OR coalesce(item->'reference'->>'purpose','')<>coalesce(item->>'kind','')
                    OR coalesce(item->>'customerKey','')='' OR (item->>'resourceId')::uuid IS NULL
                    OR coalesce(item->>'currency','') !~ '^[A-Z]{3}$'
                    OR coalesce(item->>'baseCurrency','') !~ '^[A-Z]{3}$'
                    OR coalesce(octet_length(decode(item->>'original','base64')),0)=0
                    OR (item->>'originalAmount')::numeric IS NULL OR (item->>'carryAmount')::numeric IS NULL
                    OR scale(trim_scale((item->>'originalAmount')::numeric))>8 OR abs((item->>'originalAmount')::numeric)>=1e20
                    OR scale(trim_scale((item->>'carryAmount')::numeric))>8 OR abs((item->>'carryAmount')::numeric)>=1e20 THEN
                    RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='AR_SOURCE_FACT_INVALID';
                END IF;
                INSERT INTO cp6_fin_ar_source_v1.facts VALUES
                     (NEW.tenant_id,NEW.ledger_id,(item->>'id')::uuid,NEW.id,item->>'kind',(item->>'effectiveDate')::date,item);
            END LOOP;
            FOR item IN SELECT value FROM jsonb_array_elements(NEW.payload->'absorptions')
            LOOP
                IF NOT EXISTS (SELECT FROM cp6_fin_ar_source_v1.facts f
                    WHERE (f.tenant_id,f.ledger_id,f.id,f.publication_id)=
                        (NEW.tenant_id,NEW.ledger_id,(item->>'effectId')::uuid,NEW.id)) THEN
                    RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='AR_SOURCE_EFFECT_NOT_IN_PUBLICATION';
                END IF;
                INSERT INTO cp6_fin_ar_source_v1.absorptions VALUES
                    (NEW.tenant_id,NEW.ledger_id,(item->>'effectId')::uuid,(item->'input'->>'id')::uuid,item->>'kind',item);
            END LOOP;
            FOR item IN SELECT value FROM jsonb_array_elements(NEW.payload->'glSources')
            LOOP
                IF item->'envelope'->>'producerOwner' IS DISTINCT FROM 'Finance AR'
                    OR NOT EXISTS (SELECT FROM cp6_fin_mfg_v1.ledgers l
                        WHERE (l.tenant_id,l.id)=(NEW.tenant_id,NEW.ledger_id)
                        AND l.tenant_id=(item->'envelope'->'scope'->>'tenantId')::uuid
                        AND l.environment_id=item->'envelope'->'scope'->>'environmentId'
                        AND l.legal_entity_key=item->'envelope'->'scope'->>'legalEntityKey'
                        AND l.ledger_key=item->'envelope'->'scope'->>'ledgerKey'
                        AND l.mode=item->'envelope'->'scope'->>'mode') THEN
                    RAISE EXCEPTION USING ERRCODE='23514',MESSAGE='AR_GL_SOURCE_SCOPE_INVALID';
                END IF;
                INSERT INTO cp6_fin_ar_source_v1.gl_sources VALUES
                    (NEW.tenant_id,NEW.ledger_id,NEW.id,item->'envelope'->>'sourceFactId',item->'envelope'->>'sourceLineId',
                     item->'envelope'->>'sourceVersion',item->'envelope'->>'eventType',
                     item->'envelope'->'policyRef'->>'digest',item);
            END LOOP;
            RETURN NULL;
        END $body$;

        CREATE FUNCTION cp6_fin_ar_source_v1.certify_legacy_cut() RETURNS trigger
        LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,pg_temp SET TimeZone='UTC' AS $body$
        DECLARE relation text; missing boolean;
        BEGIN
            NEW.sequence:=cp6_fin_ar_source_v1.begin_cut(NEW.tenant_id);
            SELECT coalesce(max(a.sequence),0) INTO NEW.legacy_through FROM cp6_fin_ar_source_v1.legacy_activity a
                WHERE a.tenant_id=NEW.tenant_id;
            SELECT count(*) INTO NEW.legacy_tail_count FROM cp6_fin_ar_source_v1.legacy_activity a
                WHERE a.tenant_id=NEW.tenant_id AND a.sequence=NEW.legacy_through;
            NEW.legacy_complete:=NOT EXISTS (
                SELECT FROM cp6_fin_ar_source_v1.legacy_activity a
                CROSS JOIN LATERAL (VALUES (a.before_digest),(a.after_digest)) AS changes(digest)
                WHERE a.tenant_id=NEW.tenant_id AND changes.digest<>''
                AND NOT EXISTS (SELECT FROM cp6_fin_ar_source_v1.legacy_mappings m
                    WHERE (m.tenant_id,m.ledger_id,m.original_table,m.original_id,m.original_digest)=
                        (NEW.tenant_id,NEW.ledger_id,a.original_table,a.original_id,changes.digest)));
            IF NOT NEW.legacy_complete THEN RETURN NEW; END IF;
            FOREACH relation IN ARRAY ARRAY['Fin_ArInvoice','Fin_ArInvoiceLine','Fin_ArSettlement','Fin_Receipt']
            LOOP
                EXECUTE format(
                    'SELECT EXISTS(SELECT FROM public.%I src WHERE src."TenantId"=$1 AND NOT EXISTS(
                        SELECT FROM cp6_fin_ar_source_v1.legacy_mappings m WHERE
                        (m.tenant_id,m.ledger_id,m.original_table,m.original_id,m.original_digest)=
                        ($1,$2,$3,src."Id",encode(sha256(convert_to(to_jsonb(src)::text,''UTF8'')),''hex''))))',relation)
                    INTO missing USING NEW.tenant_id,NEW.ledger_id,relation;
                IF missing THEN
                    NEW.legacy_complete:=false;
                    EXIT;
                END IF;
            END LOOP;
            RETURN NEW;
        END $body$;

        CREATE FUNCTION cp6_fin_ar_source_v1.can_gl_read(tenant uuid,ledger uuid,actor uuid) RETURNS boolean
        LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,pg_temp AS $body$
        DECLARE mapped uuid := cp6_fin_ar_source_v1.runtime_tenant();
        BEGIN
            IF mapped IS NOT NULL AND mapped<>tenant THEN RETURN false; END IF;
            PERFORM FROM cp6_fin_ar_source_v1.gl_readers r
                WHERE (r.tenant_id,r.ledger_id,r.principal_id)=(tenant,ledger,actor) FOR SHARE;
            RETURN FOUND;
        END $body$;

        CREATE TRIGGER ar_publication_gate BEFORE INSERT ON cp6_fin_ar_source_v1.publications
            FOR EACH ROW EXECUTE FUNCTION cp6_fin_ar_source_v1.publication_gate();
        CREATE TRIGGER ar_publication_projection AFTER INSERT ON cp6_fin_ar_source_v1.publications
            FOR EACH ROW EXECUTE FUNCTION cp6_fin_ar_source_v1.project_publication();
        CREATE TRIGGER ar_certificate_gate BEFORE INSERT ON cp6_fin_ar_source_v1.certificates
            FOR EACH ROW EXECUTE FUNCTION cp6_fin_ar_source_v1.certify_legacy_cut();

        DO $scope$
        DECLARE relation text; holder record; item record;
        BEGIN
            FOREACH relation IN ARRAY ARRAY['Fin_ArInvoice','Fin_ArInvoiceLine','Fin_ArSettlement','Fin_Receipt']
            LOOP
                -- 旧业务写完真实业务行才取得该租户的来源水位，避免在后续业务行写入期间持有来源锁。
                EXECUTE format('CREATE CONSTRAINT TRIGGER ar_legacy_publication AFTER INSERT OR UPDATE OR DELETE ON public.%I
                  DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION cp6_fin_ar_source_v1.note_legacy()',relation);
                EXECUTE format('CREATE TRIGGER ar_legacy_truncate BEFORE TRUNCATE ON public.%I
                  FOR EACH STATEMENT EXECUTE FUNCTION cp6_fin_ar_source_v1.note_legacy()',relation);
            END LOOP;

            REVOKE ALL ON SCHEMA cp6_fin_ar_source_v1 FROM PUBLIC;
            FOR holder IN
                SELECT DISTINCT r.rolname FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) a
                JOIN pg_roles r ON r.oid=a.grantee WHERE n.oid='cp6_fin_ar_source_v1'::regnamespace AND a.grantee<>n.nspowner
            LOOP
                EXECUTE format('REVOKE ALL ON SCHEMA cp6_fin_ar_source_v1 FROM %I',holder.rolname);
            END LOOP;
            REVOKE ALL ON ALL FUNCTIONS IN SCHEMA cp6_fin_ar_source_v1 FROM PUBLIC;
            FOR holder IN
                SELECT DISTINCT r.rolname FROM pg_proc p CROSS JOIN LATERAL aclexplode(p.proacl) a
                JOIN pg_roles r ON r.oid=a.grantee WHERE p.pronamespace='cp6_fin_ar_source_v1'::regnamespace AND a.grantee<>p.proowner
            LOOP
                EXECUTE format('REVOKE ALL ON ALL FUNCTIONS IN SCHEMA cp6_fin_ar_source_v1 FROM %I',holder.rolname);
            END LOOP;
            REVOKE ALL ON ALL TABLES IN SCHEMA cp6_fin_ar_source_v1 FROM PUBLIC;
            FOR item IN SELECT c.relname,r.rolname FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                JOIN pg_roles r ON r.oid=a.grantee
                WHERE c.relnamespace='cp6_fin_ar_source_v1'::regnamespace AND a.grantee<>c.relowner AND c.relkind='r'
            LOOP
                EXECUTE format('REVOKE ALL ON cp6_fin_ar_source_v1.%I FROM %I',item.relname,item.rolname);
            END LOOP;

            FOREACH relation IN ARRAY ARRAY['commits','publications','facts','absorptions','gl_sources','legacy_activity',
                'legacy_mappings','certificates']
            LOOP
                EXECUTE format('CREATE TRIGGER ar_immutable BEFORE UPDATE OR DELETE OR TRUNCATE ON cp6_fin_ar_source_v1.%I
                    FOR EACH STATEMENT EXECUTE FUNCTION cp6_main_owner_v1.immutable()',relation);
            END LOOP;

            FOREACH relation IN ARRAY ARRAY['commits','publications','facts','absorptions','gl_sources','legacy_activity','certificates']
            LOOP
                EXECUTE format('ALTER TABLE cp6_fin_ar_source_v1.%I ENABLE ROW LEVEL SECURITY',relation);
                EXECUTE format('CREATE POLICY ar_tenant_scope ON cp6_fin_ar_source_v1.%I
                    USING (tenant_id=coalesce((SELECT cp6_fin_ar_source_v1.runtime_tenant()),tenant_id))',relation);
            END LOOP;

            -- 一个 Cut 包含多个原件类型，只有直接持有所有原业务表 SELECT 的角色可以读完整结果。
            FOR holder IN
                WITH original(name) AS (VALUES ('public."Fin_ArInvoice"'),('public."Fin_ArInvoiceLine"'),
                    ('public."Fin_ArSettlement"'),('public."Fin_Receipt"'))
                SELECT r.oid,r.rolname FROM original o JOIN pg_class c ON c.oid=o.name::regclass
                JOIN pg_namespace n ON n.oid=c.relnamespace CROSS JOIN LATERAL aclexplode(c.relacl) a
                JOIN pg_roles r ON r.oid=a.grantee WHERE a.privilege_type='SELECT'
                  AND EXISTS (SELECT FROM aclexplode(coalesce(n.nspacl,acldefault('n',n.nspowner))) usage
                    WHERE usage.privilege_type='USAGE' AND usage.grantee IN (0,a.grantee))
                GROUP BY r.oid,r.rolname HAVING count(DISTINCT c.oid)=4
            LOOP
                EXECUTE format('GRANT USAGE ON SCHEMA cp6_fin_ar_source_v1 TO %I',holder.rolname);
                EXECUTE format('GRANT SELECT ON cp6_fin_ar_source_v1.commits,cp6_fin_ar_source_v1.publications,
                    cp6_fin_ar_source_v1.facts,cp6_fin_ar_source_v1.absorptions,cp6_fin_ar_source_v1.gl_sources,
                    cp6_fin_ar_source_v1.legacy_activity,cp6_fin_ar_source_v1.certificates TO %I',holder.rolname);
                EXECUTE format('GRANT EXECUTE ON FUNCTION cp6_fin_ar_source_v1.can_gl_read(uuid,uuid,uuid) TO %I',holder.rolname);
                EXECUTE format('GRANT EXECUTE ON FUNCTION cp6_fin_ar_source_v1.runtime_tenant() TO %I',holder.rolname);
                IF EXISTS (SELECT FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
                    CROSS JOIN LATERAL aclexplode(c.relacl) a
                    WHERE c.oid='cp6_main_owner_v1.operations'::regclass AND a.privilege_type='INSERT' AND a.grantee=holder.oid
                    AND EXISTS(SELECT FROM aclexplode(coalesce(n.nspacl,acldefault('n',n.nspowner))) usage
                        WHERE usage.privilege_type='USAGE' AND usage.grantee IN (0,a.grantee))) THEN
                    EXECUTE format('GRANT INSERT ON cp6_fin_ar_source_v1.publications TO %I',holder.rolname);
                END IF;
            END LOOP;
        END $scope$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder)
        => throw new NotSupportedException("应收原始事实与来源目录只支持前向迁移。");
}
