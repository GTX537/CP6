using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private sealed class BridgeFixture(Guid tenant, Guid actor,string warehouse = "W01") : IReportBridgeSourceV2
    {
        public bool Revoked;
        public Task<BridgeCutV2?> CaptureAsync(CP6Context db,BridgeWindowV2 window,CancellationToken ct)
        {
            Assert.Equal(tenant,window.TenantId);
            Assert.Equal(actor,window.ActorId);
            Assert.NotNull(db.Database.CurrentTransaction);
            var events = new[] { "SUCCESS","SUCCESS","SUCCESS","FAILED","DEAD" }
                .Select((s,i) => new BridgeEventV2(i.ToString(),window.End.AddDays(-1),s,"UNKNOWN",i.ToString())).ToArray();
            return Task.FromResult<BridgeCutV2?>(new(window,"INT-OPS/1","fixture",window.End,true,events,null));
        }
        public Task<bool> CanReadAsync(CP6Context db,BridgeWindowV2 window,string schema,string cut,string digest,CancellationToken ct) =>
            Task.FromResult(!Revoked && db.CurrentTenantId == tenant && window.ActorId == actor &&
                window.TenantId == tenant && window.Warehouses.SequenceEqual([warehouse]) &&
                schema == "INT-OPS/1" && cut == "fixture" && digest.Length == 64);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1045_versioned_audit_and_independent_utc_bridge()
    {
        await using var h = await Seed();
        var owner = await AnalyticsAuthority(h);
        var warehouse = await SeedReportCenter(h);
        var pool = await h.Db.Stocks.Where(s => s.WarehouseCd == warehouse).Select(s => s.Id).FirstAsync();
        var bridge = new BridgeFixture(h.Tenant,h.User,warehouse);
        var reports = new ReportAnalyticsOwnerV1(h.Db,owner,new StockOperationsService(h.Db,owner),bridge:bridge);
        foreach (var definition in new[] { "STOCK_POSITION/1","WAREHOUSE_ANALYTICS/2" })
        {
            var input = ReportInput(pool) with { Definition = definition };
            var page = await reports.CreateAsync(Guid.NewGuid(),input);
            var file = await reports.ExportAsync(Guid.NewGuid(),page.OperationId,"CSV");
            var retired = await reports.RetireAsync(Guid.NewGuid(),input);
            var ids = new[] { page.OperationId,file.OperationId,retired.OperationId };
            var audit = await h.Db.Database.SqlQuery<string>($"""
                SELECT (audit_json->>'kind')||'='||(audit_json->>'Definition') AS "Value"
                FROM cp6_main_owner_v1.operations
                WHERE tenant_id={h.Tenant} AND actor_id={h.User} AND operation_id=ANY({ids})
                ORDER BY 1
                """).ToArrayAsync();
            var kinds = new[] { "artifact","export-request","request","retired","snapshot" };
            if (definition == "STOCK_POSITION/1") Assert.Null(page.Analysis);
            else
            {
                Assert.Null(Assert.Single(page.Analysis!.Calendars).Day);
                Assert.All(page.Analysis.Abc,a => Assert.Null(a.Rank));
                output.WriteLine("WP1045 站点日历缺失时的运输率 " + (page.Analysis.Bridge.Transport.Rate ?? "未知"));
            }
            Assert.Equal(kinds.Select(k => k+"="+definition),audit);
            if (page.Analysis is { } analysis)
            {
                Assert.Equal("0.6",analysis.Bridge.Transport.Rate);
                bridge.Revoked = true;
                Assert.Equal(404,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                    reports.DownloadAsync(file.OperationId))).Status);
            }
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1045_member_publishes_recovers_exports_revocation_hides_original()
    {
        await using var h = await Seed();
        var f = await PhysicalReturnSetup(h,originalRoot:false,quantity:110m);
        var boundary = new DateTimeOffset(2025,12,1,0,0,0,TimeSpan.FromHours(8));
        var at = boundary.AddMilliseconds(-1);
        var receipt = await ReceiveAt(f,"0","100",at);
        var pool = await h.Db.Stocks.Where(s => s.LocationCd == "RMA-Q").Select(s => s.Id).SingleAsync();
        var site = await PhysicalSite(h,"W01");
        var owner = await AnalyticsAuthority(h);
        var calendar = Options.Create(new AnalyticsCalendarsV1 { Sites = [new(h.Tenant,site,"Asia/Shanghai","CN/1")] });
        var root = await h.Db.Database.SqlQuery<Guid>($"""
            SELECT DISTINCT root_id AS "Value" FROM cp6_stock_posting_v1.root_legs WHERE tenant_id={h.Tenant}
            """).SingleAsync();
        var controls = new SimulatedAnalyticsControls(h,pool,root);
        var reader = new StockOperationsService(h.Db,owner,null,controls);
        var bridge = new BridgeFixture(h.Tenant,h.User);
        var reports = new ReportAnalyticsOwnerV1(h.Db,owner,reader,calendar,bridge:bridge);
        var context = await AnalyticsContext(reader,reports,pool,"MOVE");
        var input = ReportInput(pool,context) with { Definition = "WAREHOUSE_ANALYTICS/2" };
        var group = "analytics_group_" + Guid.NewGuid().ToString("N");
        var member = "analytics_member_" + Guid.NewGuid().ToString("N");
        var (business,masters) = OperationsOwnerV1.GraphTableNames(h.Db,OperationsOwnerV1.ReportCenter,true);
        var iam = new[] { "Sys_User","Sys_Role","Sys_Menu","Sys_Tenant","Sys_MenuAction","Sys_RoleMenu","Sys_UserRole",
            "Sys_RoleAction","Sys_RoleFieldPerm","Sys_RoleDataScope","Sys_Dept" };
        var names = iam.Select(n => "public.\"" + h.Db.Model.GetEntityTypes().Single(e => e.ClrType.Name == n).GetTableName() + "\"");
        output.WriteLine("WP1045_ACL " + string.Join(",",business.Concat(masters).Concat(names)));
        var sql = $"""
            CREATE ROLE {group} NOLOGIN NOSUPERUSER NOBYPASSRLS;
            CREATE ROLE {member} LOGIN INHERIT NOSUPERUSER NOBYPASSRLS;
            GRANT {group} TO {member};
            GRANT USAGE ON SCHEMA public,cp6_authentication_v1,cp6_platform_admin_guard_v1,cp6_scope_authorization_v1,
                cp6_main_owner_v1,cp6_stock_posting_v1,cp6_stock_return_v1,cp6_operations_owner_v1 TO {group};
            GRANT EXECUTE ON FUNCTION cp6_authentication_v1.acquire(),cp6_platform_admin_guard_v1.acquire() TO {group};
            GRANT SELECT,UPDATE(revision) ON cp6_platform_admin_guard_v1.root TO {group};
            GRANT SELECT ON {string.Join(",",names)},cp6_authentication_v1.identity_admission_revisions,
                cp6_scope_authorization_v1.environment,cp6_operations_owner_v1.department_mappings TO {group};
            GRANT SELECT,UPDATE ON {string.Join(",",business.Concat(masters))},public."Space_Site" TO {group};
            GRANT SELECT ON cp6_stock_return_v1.movement_sequences,cp6_stock_posting_v1.executions,
                cp6_stock_posting_v1.pool_writes,cp6_stock_posting_v1.root_legs,cp6_stock_posting_v1.root_identities,
                cp6_stock_posting_v1.legs,cp6_stock_posting_v1.line_effects,cp6_stock_posting_v1.action_results,
                cp6_stock_posting_v1.results,cp6_stock_posting_v1.control_ranges,cp6_stock_posting_v1.claim_spends TO {group};
            GRANT SELECT(tenant_id,plan_id,body) ON cp6_stock_return_v1.plans TO {group};
            GRANT SELECT,INSERT ON cp6_main_owner_v1.operations,cp6_stock_posting_v1.source_cuts TO {group};
            """;
        await h.Db.Database.ExecuteSqlRawAsync(sql);
        await h.Db.Database.OpenConnectionAsync();
        var enter = $"SET SESSION AUTHORIZATION {member}";
        async Task Enter()
        {
            await h.Db.Database.ExecuteSqlRawAsync(enter);
            Assert.True(await h.Db.Database.SqlQuery<bool>($"""
                SELECT current_user={member} AND session_user={member} AND NOT EXISTS(
                  SELECT FROM pg_roles WHERE rolname=current_user AND (rolsuper OR rolbypassrls)) AS "Value"
                """).SingleAsync());
        }
        Task Leave() => h.Db.Database.ExecuteSqlRawAsync("RESET SESSION AUTHORIZATION");
        try
        {
            await Enter();
            var id = Guid.NewGuid();
            var snapshot = await reports.CreateAsync(id,input);
            Assert.Equal("0.6",snapshot.Analysis!.Bridge.Transport.Rate);
            Assert.Null(snapshot.Analysis.Bridge.Business.Rate);
            Assert.Equal(snapshot.Digest,(await reports.ResumeAsync(id)).Digest);
            Assert.Equal(snapshot.Digest,(await reports.ReadAsync(id)).Digest);
            var file = await reports.ExportAsync(Guid.NewGuid(),id,"JSON");
            var bytes = await reports.DownloadAsync(file.OperationId);
            Assert.Equal(file.ByteCount,bytes.LongLength);
            var original = input with { Mode = "ORIGINAL_KNOWN", AsOf = at, OriginalOperationId = id };
            await Leave();
            await CorrectReceipt(h,f,receipt);
            await ReceiveAt(f,"100","110",boundary);
            await Enter();
            var known = await reports.CreateAsync(Guid.NewGuid(),original);
            var revised = await reports.CreateAsync(Guid.NewGuid(),original with { Mode = "RESTATED",OriginalOperationId=null });
            Assert.Equal("100.00000000",Assert.Single(known.Analysis!.Months).Closing);
            Assert.Equal("95.00000000",Assert.Single(revised.Analysis!.Months).Closing);
            foreach (var report in new[] { known,revised })
            {
                var month = Assert.Single(report.Analysis!.Months);
                Assert.Equal("100.00000000",month.Inbound);
                Assert.Equal("100.00000000",month.Returns);
                Assert.Null(month.Reason);
                Assert.Equal("0.00000000",month.Outbound);
                Assert.Equal(2,report.Analysis.Abc.Length);
                Assert.All(report.Analysis.Abc,a => Assert.Equal("NO_DATA",a.State));
            }
            Assert.Equal("-5.00000000",Assert.Single(revised.Analysis.Months).Adjustment);
            Assert.Equal("2025-11-30",Assert.Single(revised.Analysis.Calendars).Day);
            Assert.Null(revised.Rows[0].Free);
            Assert.Null(revised.Rows[0].Value);
            Assert.Equal(bytes,await reports.DownloadAsync(file.OperationId));
            output.WriteLine("WP1045_SAMPLE " + JsonSerializer.Serialize(AnalyticsResponseV1.Create(known),
                new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            var missing = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => reports.ReadAsync(Guid.NewGuid()));
            var absent = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => reports.PageAsync(id,Guid.NewGuid()));
            Assert.Equal(await ReportMissingBody(missing),await ReportMissingBody(absent));
            bridge.Revoked = true;
            Assert.Equal(404,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                reports.DownloadAsync(file.OperationId))).Status);
            bridge.Revoked = false;
            controls.Revoked = true;
            foreach (var action in new Func<Task>[] { () => reports.ReadAsync(id), () => reports.ResumeAsync(id),
                () => reports.ResolveAsync(id,input), () => reports.CreateAsync(id,original),
                () => reports.ExportAsync(Guid.NewGuid(),id,"CSV"), () => reports.DownloadAsync(file.OperationId),
                () => reports.PageAsync(id,Guid.NewGuid()), () => reports.ReadExportAsync(file.OperationId) })
            {
                var denied = await Assert.ThrowsAsync<OrderPriceCorrectionException>(action);
                Assert.Equal(404,denied.Status);
                Assert.Equal(await ReportMissingBody(missing),await ReportMissingBody(denied));
            }
            controls.Revoked = false;
            await Leave();
            var withdrawPlan = $"REVOKE SELECT(tenant_id,plan_id,body) ON cp6_stock_return_v1.plans FROM {group}";
            await h.Db.Database.ExecuteSqlRawAsync(withdrawPlan);
            await Enter();
            var hidden = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => reports.ReadAsync(known.OperationId));
            Assert.Equal(404,hidden.Status);
            Assert.Equal(await ReportMissingBody(missing),await ReportMissingBody(hidden));
            var unproven = await reports.CreateAsync(Guid.NewGuid(),original with { Mode="RESTATED",OriginalOperationId=null });
            var uncertain = Assert.Single(unproven.Analysis!.Months);
            Assert.Null(uncertain.Returns);
            Assert.Equal("RETURN_SOURCE_UNKNOWN",uncertain.Reason);
            Assert.Contains(uncertain.Reason,unproven.Reasons);
            Assert.Equal("100.00000000",uncertain.Inbound);
            Assert.Equal("95.00000000",uncertain.Closing);
            await Leave();
            var revoke = $"REVOKE {group} FROM {member}";
            await h.Db.Database.ExecuteSqlRawAsync(revoke);
            await Enter();
            Assert.False(await h.Db.Database.SqlQueryRaw<bool>("""
                SELECT has_schema_privilege(current_user,'cp6_main_owner_v1','USAGE')
                  OR EXISTS(SELECT FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
                    WHERE n.nspname='cp6_main_owner_v1' AND c.relname='operations' AND has_table_privilege(current_user,c.oid,'SELECT')) AS "Value"
                """).SingleAsync());
            await Assert.ThrowsAsync<PostgresException>(() => h.Db.Database.ExecuteSqlRawAsync(
                "SELECT 1 FROM cp6_main_owner_v1.operations LIMIT 1"));
        }
        finally { await Leave(); }
    }
}
