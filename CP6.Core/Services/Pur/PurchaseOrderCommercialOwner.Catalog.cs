using Microsoft.EntityFrameworkCore;
using CP6.Core.EFDbContext;
using static CP6.Core.Services.Pur.RfqCommercialWire;

namespace CP6.Core.Services.Pur;

public sealed partial class PurchaseOrderCommercialOwner
{
    // 对照迁移安装的精确关系、事件、调用函数与规范化函数体。只读历史无需取得新效果资格。
    internal static async Task RequireWriteCatalog(CP6Context db, CancellationToken ct)
    {
        // 验收快照是必需原件。未前滚的库和触发器缺失的库都拒绝新效果，不能按对象缺失放行。
        var verified = await db.Database.SqlQueryRaw<bool>("""
            WITH frozen(rel) AS (SELECT unnest(ARRAY['preparations','orders','group_stops','revisions','lines','tiers','rates','tax_uses','tax_lines',
                'schedules','portions','events','outbox','commands','evidence'])),
            expected(rel,name,fn,mask,deferred) AS (
                SELECT 'cp6_po_v1.'||rel,'po_immutable','cp6_scope_authorization_v1.immutable()',58,false FROM frozen
                UNION ALL VALUES
                ('cp6_po_v1.site_access','po_site_fence','cp6_authentication_v1.before_change()',62,false),
                ('cp6_po_v1.evidence_readers','po_reader_fence','cp6_authentication_v1.before_change()',62,false),
                ('cp6_po_v1.evidence','po_evidence_fence','cp6_authentication_v1.before_change()',6,false),
                ('cp6_po_v1.commands','po_deadline','cp6_po_v1.check_deadline()',5,true),
                ('cp6_po_v1.acceptance_snapshots','gr_immutable','cp6_pur_gr_v1.immutable()',58,false),
                ('public."Pur_PurchaseOrder"','po_legacy_origin','cp6_po_v1.guard_legacy_origin()',23,false)
            ), actual AS (
                SELECT t.*,p.prosrc,p.prosecdef,p.proconfig FROM pg_catalog.pg_trigger t
                JOIN pg_catalog.pg_proc p ON p.oid=t.tgfoid JOIN pg_catalog.pg_class c ON c.oid=t.tgrelid
                WHERE NOT t.tgisinternal AND (c.relnamespace=to_regnamespace('cp6_po_v1') OR
                    (c.oid=to_regclass('public."Pur_PurchaseOrder"') AND t.tgname='po_legacy_origin'))
            )
            SELECT COALESCE(bool_and(COALESCE(t.oid IS NOT NULL AND e.name IS NOT NULL AND
                (t.tgenabled='A' OR t.tgenabled='O' AND current_setting('session_replication_role') IN ('origin','local')) AND
                t.tgqual IS NULL AND t.tgnargs=0 AND t.tgtype=e.mask AND
                t.tgdeferrable=e.deferred AND t.tginitdeferred=e.deferred AND t.tgfoid=to_regprocedure(e.fn) AND
                t.prosecdef=(e.name='po_legacy_origin') AND t.proconfig=CASE WHEN e.name IN ('po_deadline','po_legacy_origin','gr_immutable')
                  THEN ARRAY['search_path=pg_catalog, pg_temp'] ELSE ARRAY['search_path=pg_catalog'] END AND
                CASE WHEN e.name='po_legacy_origin' THEN
                    (SELECT array_agg(a.attname::text ORDER BY a.attname::text COLLATE "C") FROM pg_catalog.pg_attribute a
                      WHERE a.attrelid=t.tgrelid AND a.attnum=ANY(t.tgattr::smallint[]))=ARRAY['PoNo','SourceRfqNo','TenantId']
                ELSE t.tgattr=''::int2vector END AND
                encode(sha256(convert_to(regexp_replace(btrim(t.prosrc,E' \r\n\t'),'[[:space:]]+',' ','g'),'UTF8')),'hex')=
                CASE e.fn
                  WHEN 'cp6_scope_authorization_v1.immutable()' THEN 'f8a3d336b73a43ac17508775916d556aa14bb2a66c411ea93c71ac97d7d96a37'
                  WHEN 'cp6_pur_gr_v1.immutable()' THEN '6481ba9bc15abdf9e671a8298d54b6fee3ed94084d8fe9cc33cb45997a623b2b'
                  WHEN 'cp6_authentication_v1.before_change()' THEN '75e0a3dc4eb95d9571a7c3b32df27fa18442f93aec4516ca1a4ad49e47bdd4d5'
                  WHEN 'cp6_po_v1.check_deadline()' THEN 'f27118332bd39dc36a34838fcc2475ad2e5c172257af79831a4252281f076478'
                  WHEN 'cp6_po_v1.guard_legacy_origin()' THEN 'f02efd7168b775f1450605f154246424acaa99194af53469b0f54e82db24af05'
                END,false)),false) AS "Value"
            FROM expected e FULL JOIN actual t ON t.tgrelid=to_regclass(e.rel) AND t.tgname=e.name
            """).SingleAsync(ct);
        Require(verified, "PO_WRITE_CATALOG_UNPROVEN", 503);
    }
}
