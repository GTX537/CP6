using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261130090000_EngineeringBaselineSourceFences")]
public sealed class EngineeringBaselineSourceFences : Migration
{
    // 每组对应一个来源读取入口。公共业务图、IAM 根、原生迭代评审和基线自身继续使用各自的围栏。
    private const string Sources = """
        VALUES
          ('revision','cp6_engineering_revision_v1',ARRAY['heads','working_versions']),
          ('engineering_product','cp6_engineering_product_v1',ARRAY['heads','versions','mapping_heads','mapping_versions']),
          ('configuration','cp6_configuration_rule_v1',ARRAY['heads','versions']),
          ('source_check','cp6_engineering_check_v1',ARRAY['runs']),
          ('iteration','cp6_engineering_iteration_v1',ARRAY['heads','versions']),
          ('iteration','cp6_requirement_impact_v1',ARRAY['requests','cases','assessments']),
          ('candidate','cp6_iteration_candidate_v1',ARRAY['heads','versions']),
          ('requirement','cp6_engineering_requirement_v1',ARRAY['heads','versions']),
          ('requirement_set','cp6_requirement_set_v1',ARRAY['heads','versions']),
          ('evaluation','cp6_requirement_evaluation_v1',ARRAY['heads','controls','records']),
          ('document','cp6_controlled_document_v1',ARRAY['heads','versions','availability']),
          ('file','cp6_file_content_v1',ARRAY['contents','heads','events','dispositions','disposition_completions']),
          ('site','public',ARRAY['Space_Site']),
          ('site','cp6_physical_site_identity_v1',ARRAY['heads','versions']),
          ('routing','cp6_engineering_routing_v1',ARRAY['heads','versions']),
          ('bom','cp6_engineering_bom_v1',ARRAY['heads','versions']),
          ('bom_material','cp6_engineering_bom_v1',ARRAY['material_approvals','work_order_material_refs']),
          ('manufacturing','cp6_engineering_manufacturing_v1',ARRAY['heads','versions']),
          ('outputs','cp6_output_relations_v1',ARRAY['heads','versions','controls','records']),
          ('legal_scope','main_bp',ARRAY['scopes']),
          ('quality','cp6_quality_specification_v1',ARRAY['heads','versions','controls','records']),
          ('uom','cp6_uom_profile_v1',ARRAY['heads','versions','product_heads','product_versions']),
          ('uom_time','cp6_uom_time_v1',ARRAY['heads','versions']),
          ('resource','public',ARRAY['M_Machine','T_WorkCenter']),
          ('resource','cp6_resource_source_v1',ARRAY['heads','versions']),
          ('resource_capability','cp6_resource_capability_v1',ARRAY['heads','versions']),
          ('tool_specification','cp6_tool_specification_v1',ARRAY['heads','versions']),
          ('plate','public',ARRAY['T_PlateMold']),
          ('plate','cp6_plate_mold_source_v1',ARRAY['heads','versions']),
          ('instance','public',ARRAY['T_PlateMoldStock']),
          ('instance','cp6_tool_instance_v1',ARRAY['heads','versions','registration_links']),
          ('disposition','cp6_tool_disposition_v1',ARRAY['facts']),
          ('tool_association','cp6_tool_association_v1',ARRAY['proposals','heads','versions','decisions','rounds','native_evidence','evidence_inbox','applications'])
        """;

    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql($$"""
        CREATE FUNCTION cp6_engineering_baseline_v1.source_before_write() RETURNS trigger
        LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $fn$
        DECLARE target text:=format('cp6_engineering_baseline_v1.%I','source_guard_'||TG_ARGV[0]);
                previous_timeout text;
        BEGIN
          -- 写者彼此相容；只有发生竞争时才检查是否正从本事务的读锁升级。
          BEGIN
            EXECUTE 'LOCK TABLE '||target||' IN ROW EXCLUSIVE MODE NOWAIT';
            RETURN NULL;
          EXCEPTION WHEN lock_not_available THEN
            IF EXISTS (SELECT FROM pg_locks WHERE pid=pg_backend_pid() AND locktype='relation'
                AND relation=target::regclass AND mode='ShareLock' AND granted) THEN
              RAISE EXCEPTION 'ENGINEERING_BASELINE_SOURCE_BUSY' USING ERRCODE='40001';
            END IF;
          END;
          previous_timeout:=current_setting('lock_timeout');
          IF previous_timeout='0' THEN PERFORM set_config('lock_timeout','10s',true); END IF;
          EXECUTE 'LOCK TABLE '||target||' IN ROW EXCLUSIVE MODE';
          IF previous_timeout='0' THEN PERFORM set_config('lock_timeout',previous_timeout,true); END IF;
          RETURN NULL;
        END $fn$;
        REVOKE ALL ON FUNCTION cp6_engineering_baseline_v1.source_before_write() FROM PUBLIC;

        DO $install$ DECLARE target record; BEGIN
          FOR target IN SELECT DISTINCT source FROM ({{Sources}}) g(source,ns,tables) LOOP
            EXECUTE format('CREATE TABLE cp6_engineering_baseline_v1.%I ()','source_guard_'||target.source);
            EXECUTE format('REVOKE ALL ON cp6_engineering_baseline_v1.%I FROM PUBLIC','source_guard_'||target.source);
          END LOOP;
          FOR target IN SELECT g.source,g.ns,t.tbl FROM ({{Sources}}) g(source,ns,tables)
            CROSS JOIN LATERAL unnest(g.tables) t(tbl)
          LOOP
            EXECUTE format('CREATE TRIGGER zz_engineering_baseline_source BEFORE INSERT OR UPDATE OR DELETE OR TRUNCATE ON %I.%I
              FOR EACH STATEMENT EXECUTE FUNCTION cp6_engineering_baseline_v1.source_before_write(%L)',target.ns,target.tbl,target.source);
          END LOOP;
        END $install$;

        CREATE FUNCTION cp6_engineering_baseline_v1.hold_source(requested text) RETURNS void
        LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog AS $fn$
        DECLARE covered boolean;
        BEGIN
          SELECT bool_and(EXISTS(SELECT FROM pg_trigger t
              WHERE t.tgrelid=to_regclass(format('%I.%I',g.ns,n.tbl))
                AND t.tgname='zz_engineering_baseline_source'
                AND t.tgfoid='cp6_engineering_baseline_v1.source_before_write()'::regprocedure
                AND t.tgtype=62 AND t.tgenabled IN ('O','A') AND t.tgqual IS NULL AND t.tgnargs=1
                AND t.tgargs=(convert_to(requested,'UTF8')||decode('00','hex'))))
            INTO covered FROM ({{Sources}}) g(source,ns,tables) CROSS JOIN LATERAL unnest(g.tables) n(tbl)
            WHERE g.source=requested;
          IF covered IS DISTINCT FROM true THEN RAISE EXCEPTION 'ENGINEERING_BASELINE_SOURCE_FENCE_UNAVAILABLE'; END IF;
          -- 白名单先于标识符引用检查。SHARE 允许并行读；遇到在途写者整笔回滚，按原键重试。
          EXECUTE format('LOCK TABLE cp6_engineering_baseline_v1.%I IN SHARE MODE NOWAIT','source_guard_'||requested);
        EXCEPTION WHEN lock_not_available THEN
          RAISE EXCEPTION 'ENGINEERING_BASELINE_SOURCE_BUSY' USING ERRCODE='40001';
        END $fn$;
        REVOKE ALL ON FUNCTION cp6_engineering_baseline_v1.hold_source(text) FROM PUBLIC;
        -- 仅复制已显式获得基线读许可的角色。函数只锁私有空表；不授来源表和空表的直接权限。
        DO $grant$ DECLARE recipient record; BEGIN
          FOR recipient IN SELECT DISTINCT r.rolname FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
            JOIN pg_roles r ON r.oid=a.grantee WHERE c.oid='cp6_engineering_baseline_v1.baselines'::regclass
              AND a.privilege_type='SELECT' AND a.grantee<>c.relowner
          LOOP
            EXECUTE format('GRANT EXECUTE ON FUNCTION cp6_engineering_baseline_v1.hold_source(text) TO %I',recipient.rolname);
          END LOOP;
        END $grant$;
        """);

    protected override void Down(MigrationBuilder migrationBuilder)
        => throw new NotSupportedException("基线来源围栏通过后续前向迁移修订。");
}
