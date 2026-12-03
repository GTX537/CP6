using CP6.Core.Services.Pur;
using CP6.Entity.DomainModels.Pur;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task WP07_03_forward_keeps_original_rows_and_grants_follow_direct_business_roles()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261202162000_QualityPolicyLifecycleV1");
        await using var h = await SeedForDatabase(database);
        var legacy = new Rfq { RfqNo = "RFQ-OLD", RfqDate = new(2026, 12, 1), Status = RfqStatus.Selected, Buyer = "历史采购员" };
        h.Db.Rfqs.Add(legacy);
        h.Db.RfqLines.Add(new() { RfqNo = legacy.RfqNo, LineNo = 1, ItemId = "原物料", Qty = 3.25m, UnitCd = "EA" });
        h.Db.RfqSuppliers.Add(new() { RfqNo = legacy.RfqNo, SupplierId = "V", SupplierName = "原供应商" });
        h.Db.RfqQuotes.Add(new() { RfqNo = legacy.RfqNo, LineNo = 1, SupplierId = "V", QuotedPrice = 7.30m, CurrencyCd = "JPY", IsSelected = true });
        await h.Db.SaveChangesAsync(); h.Db.ChangeTracker.Clear();
        Task<string[]> Originals() => h.Db.Database.SqlQuery<string>($"""
            SELECT kind||':'||encode(sha256(convert_to(body::text,'UTF8')),'hex') AS "Value" FROM (
              SELECT 'head' kind,to_jsonb(r) body FROM public."Pur_Rfq" r WHERE "TenantId"={h.Tenant}
              UNION ALL SELECT 'line',to_jsonb(r) FROM public."Pur_RfqLine" r WHERE "TenantId"={h.Tenant}
              UNION ALL SELECT 'supplier',to_jsonb(r) FROM public."Pur_RfqSupplier" r WHERE "TenantId"={h.Tenant}
              UNION ALL SELECT 'quote',to_jsonb(r) FROM public."Pur_RfqQuote" r WHERE "TenantId"={h.Tenant}
            ) original ORDER BY kind
            """).ToArrayAsync();
        var before = await Originals();
        Assert.Equal(4, before.Length);
        var suffix = Guid.NewGuid().ToString("N")[..10];
        var business = "rfq_b_" + suffix;
        var member = "rfq_m_" + suffix;
        var catalog = "rfq_c_" + suffix;
        var journalWithoutUsage = "rfq_j_" + suffix;
        await using var con = await server.LocalCluster.OpenOwnerAsync(database);
        async Task Sql(string text) { await using var cfg = new NpgsqlCommand(text, con); await cfg.ExecuteNonQueryAsync(); }
        async Task<bool> Check(string text) { await using var q = new NpgsqlCommand(text, con); return (bool)(await q.ExecuteScalarAsync())!; }
        await Sql($"""
            CREATE ROLE {business} NOLOGIN; CREATE ROLE {member} LOGIN; CREATE ROLE {catalog} NOLOGIN;
            CREATE ROLE {journalWithoutUsage} NOLOGIN;
            GRANT {business} TO {member};
            GRANT USAGE ON SCHEMA cp6_main_owner_v1 TO {business};
            GRANT SELECT,INSERT ON public."Pur_Rfq",public."Pur_RfqLine",public."Pur_RfqQuote",public."Pur_RfqSupplier",
                cp6_main_owner_v1.operations TO {business},{journalWithoutUsage};
            GRANT SELECT ON public."Pur_Rfq",public."Pur_RfqLine" TO {catalog};
            ALTER DEFAULT PRIVILEGES GRANT SELECT ON TABLES TO {member};
            ALTER DEFAULT PRIVILEGES GRANT EXECUTE ON FUNCTIONS TO {member};
            ALTER DEFAULT PRIVILEGES GRANT USAGE,CREATE ON SCHEMAS TO PUBLIC,{member};
            """);
        Assert.True(await Check($"""
            SELECT has_table_privilege('{journalWithoutUsage}','cp6_main_owner_v1.operations','SELECT')
              AND NOT has_schema_privilege('{journalWithoutUsage}','cp6_main_owner_v1','USAGE')
            """));
        const string globalDefaults = """
            SELECT coalesce(string_agg(defaclobjtype::text||':'||defaclacl::text, ',' ORDER BY defaclobjtype), '') AS "Value"
            FROM pg_default_acl WHERE defaclnamespace=0 AND defaclrole=current_user::regrole
            """;
        var beforeDefaults = await h.Db.Database.SqlQueryRaw<string>(globalDefaults).SingleAsync();
        await h.Db.GetService<IMigrator>().MigrateAsync();
        var after = await Originals();
        Assert.Equal(before, after);
        Console.WriteLine("迁移旧原件摘要 " + System.Text.Json.JsonSerializer.Serialize(new { before, after }));
        Assert.Equal(beforeDefaults, await h.Db.Database.SqlQueryRaw<string>(globalDefaults).SingleAsync());
        Assert.True(await Check($"""
            SELECT NOT EXISTS(SELECT FROM pg_namespace n CROSS JOIN LATERAL aclexplode(n.nspacl) x
              WHERE n.oid='cp6_rfq_v1'::regnamespace AND x.grantee IN (0,'{member}'::regrole))
              AND NOT EXISTS(SELECT FROM pg_default_acl d CROSS JOIN LATERAL aclexplode(d.defaclacl) x
              WHERE d.defaclnamespace='cp6_rfq_v1'::regnamespace AND x.grantee IN (0,'{member}'::regrole))
            """), "RFQ schema 和本地默认 ACL 不应直接授权给 PUBLIC 或纯成员");
        Assert.True(await Check($"""
            SELECT has_table_privilege('{journalWithoutUsage}','cp6_rfq_v1.rfqs','SELECT')
              AND NOT has_table_privilege('{journalWithoutUsage}','cp6_rfq_v1.commands','SELECT')
              AND NOT has_table_privilege('{journalWithoutUsage}','cp6_rfq_v1.local_fences','SELECT')
              AND NOT has_table_privilege('{journalWithoutUsage}','cp6_rfq_v1.po_requests','INSERT')
            """), "原 journal 只有表 ACL 的角色只承接询价单头权限");
        Assert.True(await Check($"""
            SELECT NOT EXISTS(SELECT FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) x
              WHERE c.relnamespace='cp6_rfq_v1'::regnamespace AND x.grantee IN (0,'{member}'::regrole))
              AND NOT EXISTS(SELECT FROM pg_proc f CROSS JOIN LATERAL aclexplode(f.proacl) x
              WHERE f.pronamespace='cp6_rfq_v1'::regnamespace AND x.grantee IN (0,'{member}'::regrole))
              AND NOT has_table_privilege('{catalog}','cp6_rfq_v1.commands','SELECT')
              AND NOT has_table_privilege('{catalog}','cp6_rfq_v1.po_requests','SELECT')
              AND NOT has_table_privilege('{member}','cp6_rfq_v1.source_versions','INSERT')
            """));
        await Sql($"SET ROLE {member}");
        Assert.True(await Check("""SELECT has_schema_privilege('cp6_rfq_v1','USAGE') AND has_table_privilege('cp6_rfq_v1.commands','SELECT') AND has_table_privilege('cp6_rfq_v1.commands','INSERT') AND NOT cp6_rfq_v1.managed(gen_random_uuid(),'旧号',false)"""));
        await Sql("INSERT INTO cp6_rfq_v1.rfqs(tenant_id,id,number,creator,legal,site,purpose) VALUES(gen_random_uuid(),gen_random_uuid(),'ROLE-PROBE',gen_random_uuid(),'TEST','TEST','MARKET')");
        await Sql($"RESET ROLE; REVOKE {business} FROM {member}");
        Assert.True(await Check($"""
            SELECT NOT has_schema_privilege('{member}','cp6_rfq_v1','USAGE')
              AND NOT has_table_privilege('{member}','cp6_rfq_v1.commands','SELECT')
              AND NOT has_table_privilege('{member}','cp6_rfq_v1.po_requests','INSERT')
              AND NOT has_function_privilege('{member}','cp6_rfq_v1.managed(uuid,text,boolean)','EXECUTE')
            """));
        var svc = new RfqService(h.Db, null!, null!, null!);
        Assert.Equal("原物料", (await svc.GetAsync("RFQ-OLD"))!.Lines.Single().ItemId);
        Assert.Single(await svc.ListAsync(RfqStatus.Selected));
        var owner = await RfqSetup(h);
        var newId = RfqResource(await RfqPost(owner, "create", "rfqs", null, Market(h))).Id;
        var number = UseElement(await owner.Detail(newId, "RFQ_REVISION", default)).GetProperty("rfqNo").GetString()!;
        Assert.Null(await svc.GetAsync(number));
        async Task Hidden(Func<Task> write) => Assert.Equal("E-PUR-061", (await Assert.ThrowsAsync<InvalidOperationException>(write)).Message);
        await Hidden(() => svc.AddSuppliersAsync(number, ["V"], null));
        await Hidden(() => svc.RecordQuoteAsync(number, "V", [], null));
        await Hidden(() => svc.RankQuotesAsync(number, null, null));
        await Hidden(() => svc.SelectAsync(number, [], null));
        await Hidden(() => svc.WriteBackPricesAsync(number, null));
        await Hidden(() => svc.ConvertToPoAsync(number, null));
        Assert.Equal(before, await Originals());
    }
}
