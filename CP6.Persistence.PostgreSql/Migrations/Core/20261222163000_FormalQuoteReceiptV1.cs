using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace CP6.Persistence.PostgreSql.Migrations.Core;

[DbContext(typeof(CP6Context)), Migration("20261222163000_FormalQuoteReceiptV1")]
public sealed class FormalQuoteReceiptV1 : Migration
{
    protected override void Up(MigrationBuilder migration)
    {
        migration.Sql("""
            ALTER TABLE cp6_approval_receipt_v2.registrations DROP CONSTRAINT registrations_owner_check;
            ALTER TABLE cp6_approval_receipt_v2.registrations ADD CONSTRAINT registrations_owner_check CHECK (owner IN
                ('Main.Wms.ToolDisposition.v1','Main.Plm.ControlledDocument.v1','Main.Plm.RequirementSet.v1',
                 'Main.Plm.EngineeringIteration.v1','Main.Wms.LocationRuleProposal.v1','Finance GL','Main Finance','Finance Asset','Main.QTN'));
            ALTER TABLE cp6_approval_receipt_v2.subject_grants DROP CONSTRAINT subject_grants_owner_check;
            ALTER TABLE cp6_approval_receipt_v2.subject_grants ADD CONSTRAINT subject_grants_owner_check CHECK (owner IN
                ('Main.Wms.ToolDisposition.v1','Main.Plm.ControlledDocument.v1','Main.Plm.RequirementSet.v1',
                 'Main.Plm.EngineeringIteration.v1','Main.Wms.LocationRuleProposal.v1','Finance GL','Main Finance','Finance Asset','Main.QTN'));

            -- 保留已部署各方的定义与直接授权。只有精确匹配现行分支才允许追加报价。
            DO $install$
            DECLARE
                original text := pg_get_functiondef('cp6_approval_receipt_v2.complete()'::regprocedure);
                marker text := $marker$IF s.owner='Finance GL' THEN$marker$;
                addition text := $quote$IF s.owner='Main.QTN' THEN
                  SELECT EXISTS(
                    SELECT FROM cp6_main_owner_v1.operations o
                    WHERE o.owner='Main.Erp.FormalQuote.v1' AND o.contract='QTN-STATE/1' AND o.state='COMMITTED'
                      AND o.tenant_id=i.tenant_id AND o.object_ids[2]=i.environment_id
                      AND o.object_ids[1]::text=p->'subject'->>'subjectId'
                      AND o.operation_id=i.receipt_id AND o.audit_json->>'action'='APPLY'
                      AND o.audit_json->>'outcome'='COMMITTED' AND o.audit_json->>'ReceiptEventId'=i.event_id::text
                      AND o.audit_json->>'SubmissionId'=i.submission_id::text AND i.stream_id=i.submission_id
                      AND o.audit_json->>'DecisionId'=s.decision_id::text AND i.revision=1 AND i.previous_id IS NULL
                      AND o.audit_json->>'applicationHash'=i.payload_hash AND i.payload_hash=encode(sha256(i.payload),'hex')
                      AND o.audit_json->>'digest'=encode(sha256(o.result_bytes),'hex')
                      AND cp6_gl_approval_v1.is_committed(o.xmin)
                  ) INTO native_source;
                ELSIF s.owner='Finance GL' THEN$quote$;
            BEGIN
                IF cardinality(string_to_array(original,marker))<>2 OR position('Main.QTN' in original)>0 THEN
                    RAISE EXCEPTION 'QUOTE_RECEIPT_BASELINE_CHANGED';
                END IF;
                EXECUTE replace(original,marker,addition);
            END $install$;
            """);
    }

    protected override void Down(MigrationBuilder migration) =>
        throw new NotSupportedException("正式报价审批回执只支持前滚。");
}
