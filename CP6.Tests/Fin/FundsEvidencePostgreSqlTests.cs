using CP6.Core.Services.Fin.FundsEvidenceAdapters;
using CP6.WebApi.Seed;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Net;
using System.Security.Claims;
using System.Text;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Fin;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Fin;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Xunit.Abstractions;

namespace CP6.Tests.Fin;

[Collection("TenantManagementPostgres")]
public sealed class FundsEvidencePostgreSqlTests(TenantManagementPostgresFixture server, ITestOutputHelper output)
{
    private const string Menu = "fin-bank-reconciliation";
    private const string Verify = "verify-funds";
    private const string Root = "/api/fin/bank-recon/";
    private readonly Guid tenant = Guid.NewGuid(), actor = Guid.NewGuid(), account = Guid.NewGuid(),
        gl = Guid.NewGuid(), ledger = Guid.NewGuid();
    private Guid statement = Guid.NewGuid(), line = Guid.NewGuid();
    private static readonly DateTime Day = new(2026, 6, 15);
    private CP6Context Open() => server.Context(new TenantContext { CurrentTenantId = tenant });

    private async Task Seed(CP6Context db, BankLineDirection direction = BankLineDirection.Withdrawal,
        bool openThroughService = false)
    {
        db.Sys_Tenants.Add(new() { Id = tenant, TenantCode = tenant.ToString("N"), TenantName = "隔离核验" });
        db.Sys_Roles.Add(new() { RoleId = 1, RoleName = "隔离管理员" });
        db.Sys_Users.Add(new() { Id = actor, RoleId = 1, UserName = "隔离核验员" });
        if (!await db.Sys_Menus.AnyAsync(x => x.MenuId == 614))
            db.Sys_Menus.Add(new() { MenuId = 614, MenuKey = Menu, MenuName = "银行对账" });
        db.Sys_RoleMenus.Add(new() { RoleId = 1, MenuId = 614 });
        foreach (var code in new[] { "view", "match" })
        {
            db.Sys_MenuActions.Add(new() { MenuId = 614, ActionCode = code, ActionName = code });
            db.Sys_RoleActions.Add(new() { MenuId = 614, RoleId = 1, ActionCode = code });
        }
        db.Sys_RoleDataScopes.Add(new() { RoleId = 1, ResourceKey = Menu, ScopeType = 5 });
        var period = new FiscalPeriod { Id = Guid.NewGuid(), Year = 2026, Month = 6, FiscalYear = 2026,
            PeriodNo = 6, PeriodStart = new(2026, 6, 1), PeriodEnd = new(2026, 6, 30) };
        var row = new BankStatementLine { Id = line, StatementId = statement, LineNo = 1, TxnDate = Day,
            Direction = direction, Amount = 98m, CurrencyCd = "CNY", RefNo = "SIM-01" };
        row.RecomputeSigned();
        var bank = new BankAccount { Id = account, Code = "SIM", Name = "模拟自有账户", GlAccountId = gl, CurrencyCd = "CNY" };
        if (openThroughService)
        {
            await new GlAccountService(db).CreateAsync(new() { Id = gl, Code = "SIM-GL", Name = "模拟科目",
                Type = AccountType.Asset, NormalSide = AccountSide.Debit }, "隔离");
            Assert.Equal(account, await new ApMasterService(db).CreateBankAccountAsync(bank, "隔离"));
        }
        else db.BankAccounts.Add(bank); // 保留旧入口重放的原始数据。
        db.AddRange(period,
            new BankStatement { Id = statement, BankAccountId = account, FiscalPeriodId = period.Id, No = "SIM-01",
                PeriodStart = period.PeriodStart, PeriodEnd = period.PeriodEnd, CurrencyCd = "CNY", ClosingBalance = row.SignedAmount }, row);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    private async Task<WebApplication> Host(Action<IServiceCollection>? configure = null, string? readerDatabase = null)
    {
        var builder = WebApplication.CreateEmptyBuilder(new());
        builder.WebHost.UseKestrelCore().ConfigureKestrel(k => k.Listen(IPAddress.Loopback, CurrentPermissionPostgresFixture.Port + 1));
        builder.Logging.ClearProviders();
        var services = builder.Services;
        services.AddScoped(_ => readerDatabase == null ? Open() :
            server.ContextForDatabase(readerDatabase, new TenantContext { CurrentTenantId = tenant }));
        services.AddHttpContextAccessor();
        services.AddDistributedMemoryCache();
        services.AddScoped<IPermissionAggregator, PermissionAggregator>();
        services.AddScoped<ICurrentPermissionContext, CurrentPermissionContext>();
        services.AddScoped<IPermissionService, PermissionService>();
        services.AddScoped<IFinSequenceService, FinSequenceService>();
        services.AddScoped<IFiscalPeriodService>(s => new FiscalPeriodService(s.GetRequiredService<CP6Context>(), 1));
        services.AddScoped<IJournalEntryService, JournalEntryService>();
        services.AddScoped<IBankReconService, BankReconService>();
        services.AddScoped(s => new ManufacturingFinanceScopeV1(s.GetRequiredService<CP6Context>(), "BANK-TEST"));
        services.AddAuthentication();
        services.AddAuthorization();
        services.AddControllers().AddApplicationPart(typeof(BankReconciliationController).Assembly);
        configure?.Invoke(services);
        var app = builder.Build();
        // 只提供隔离身份。菜单、动作、范围、字段与成员都由产品读取 PostgreSQL。
        app.Use(async (http, next) =>
        {
            if (readerDatabase != null)
            {
                // 保持本请求的连接打开，鉴权和前后两次读门都以纯继承成员执行。
                var db = http.RequestServices.GetRequiredService<CP6Context>();
                await db.Database.OpenConnectionAsync();
                await db.Database.ExecuteSqlRawAsync("SET ROLE funds_http_member");
            }
            http.User = new ClaimsPrincipal(new ClaimsIdentity(new Claim[] {
                new(ClaimTypes.NameIdentifier, actor.ToString()), new("tenant_id", tenant.ToString()) }, "Isolated"));
            await next();
        });
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();
        return app;
    }

    private static HttpClient Client() => new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
        { BaseAddress = new($"http://127.0.0.1:{CurrentPermissionPostgresFixture.Port + 1}") };

    [CurrentPermissionPostgresFact]
    public async Task Old_bank_http_and_database_match_the_baseline()
    {
        await using var db = Open();
        statement = Guid.Parse("18254aae-daab-41a6-8150-2dfa9664620e");
        line = Guid.Parse("be0d9634-efab-45f6-83de-966772e5fc51");
        await Seed(db);
        await using var host = await Host();
        using var client = Client();
        async Task Compare(string path, string? body, int status)
        {
            using var reply = body is null ? await client.GetAsync(Root + path)
                : await client.PostAsync(Root + path, new StringContent(body, Encoding.UTF8, "application/json"));
            var text = await reply.Content.ReadAsStringAsync();
            output.WriteLine($"{path} {(int)reply.StatusCode} {text}");
            Assert.Equal(status, (int)reply.StatusCode);
            // b6ca8a90 的同一固定请求，保留数字精度和原有字段顺序。
            var action = path.Split('/')[1];
            var expected = status == 200
                ? action.StartsWith("candidates", StringComparison.Ordinal)
                    ? """{"code":0,"message":"OK","data":[]}"""
                    : """{"code":0,"message":"OK","data":{"statementId":"18254aae-daab-41a6-8150-2dfa9664620e","currencyCd":"CNY","openingBalance":0.00,"closingBalance":-98.00,"totalDeposit":0,"totalWithdrawal":98.00,"glBankEndingBalance":0,"bookOnlyDepositInTransit":0,"bookOnlyOutstandingPayment":0,"bookOnlyDetails":[],"bankOnlyDepositNotBooked":0,"bankOnlyWithdrawalNotBooked":0,"bankOnlyDetails":[],"statementInternalDiff":0.00,"bankAdjustedBalance":-98.00,"bookAdjustedBalance":0,"reconciledDiff":-98.00}}"""
                : """{"code":403,"message":"无权限：fin-bank-reconciliation:""" +
                    (action is "auto-match" or "manual-match" || path.StartsWith("unmatch/", StringComparison.Ordinal)
                        ? "match" : action) + "\"}";
            Assert.Equal(Encoding.UTF8.GetBytes(expected), await reply.Content.ReadAsByteArrayAsync());
        }
        await Compare($"{statement}/candidates?lineId={line}&widen=false", null, 200);
        await Compare($"{statement}/reconciliation-statement", null, 200);
        await db.Sys_RoleActions.Where(a => a.ActionCode == "match").ExecuteDeleteAsync();
        foreach (var path in new[] { "auto-match", "manual-match", "generate-voucher", "mark-pending", "lock", "unlock" })
            await Compare($"{statement}/{path}", """{"unexpected":1}""", 403);
        await Compare($"unmatch/{line}", "{}", 403);
        Assert.Equal(BankLineMatchStatus.Unmatched, (await db.BankStatementLines.SingleAsync()).MatchStatus);
        Assert.Equal(BankStatementStatus.Open, (await db.BankStatements.SingleAsync()).Status);
        Assert.Empty(await db.BankReconMatches.ToArrayAsync());
        Assert.Empty(await db.JournalEntries.ToArrayAsync());

        // 旧服务按原参数实写挂账、锁定和解锁，另核手工匹配与解配。
        await using var scope = host.Services.CreateAsyncScope();
        var bank = scope.ServiceProvider.GetRequiredService<IBankReconService>();
        Assert.True((await bank.MarkPendingAsync(statement, [line], BankLineCategory.Pending, null, "隔离")).Ok);
        Assert.Equal(BankLineMatchStatus.MarkedPending, (await db.BankStatementLines.AsNoTracking().SingleAsync()).MatchStatus);
        Assert.True((await bank.LockAsync(statement, "隔离")).Ok);
        Assert.Equal(BankStatementStatus.Locked, (await db.BankStatements.AsNoTracking().SingleAsync()).Status);
        Assert.True((await bank.UnlockAsync(statement, "复核", "隔离")).Ok);
        var journal = Guid.NewGuid();
        db.JournalEntries.Add(new() { No = "SIM-GL", VoucherDate = Day, MakerAt = Day, Status = JournalStatus.Posted,
            PeriodId = (await db.FiscalPeriods.SingleAsync()).Id, Lines = {
                new() { Id = journal, LineNo = 1, AccountId = gl, Credit = 98m, OrigAmount = 98m, CurrencyCd = "CNY" },
                new() { LineNo = 2, AccountId = Guid.NewGuid(), Debit = 98m } } });
        await db.SaveChangesAsync();
        Assert.True((await bank.ManualMatchAsync(new() { StatementId = statement, StatementLineIds = [line],
            JournalLineIds = [journal] }, null, "隔离")).Ok);
        var group = (await db.BankReconMatches.SingleAsync()).Id;
        Assert.True((await bank.UnmatchAsync(group, "隔离")).Ok);
        Assert.Empty(await db.BankReconMatches.AsNoTracking().ToListAsync());
        Assert.Empty(await db.BankReconJournalLinks.ToListAsync());
        Assert.Equal(BankLineMatchStatus.Unmatched, (await db.BankStatementLines.AsNoTracking().SingleAsync()).MatchStatus);
        Assert.Equal(BankStatementStatus.Open, (await db.BankStatements.AsNoTracking().SingleAsync()).Status);
    }

    private Guid context;
    private string Url => $"{Root}{statement}/accounts/{account}/lines/{line}/funds/{context}";

    private async Task<FundsSubjectV1> Provision(CP6Context db, bool incoming = false, bool register = true,
        bool stale = false)
    {
        await Seed(db, incoming ? BankLineDirection.Deposit : BankLineDirection.Withdrawal, openThroughService: true);
        FundsEvidencePermissionSeed.EnsureSeeded(db);
        FundsEvidencePermissionSeed.EnsureSeeded(db);
        Assert.Single(await db.Sys_MenuActions.Where(x => x.MenuId == 614 && x.ActionCode == Verify).ToArrayAsync());
        Assert.False(await db.Sys_RoleActions.AnyAsync(x => x.ActionCode == Verify));
        db.Sys_RoleActions.Add(new() { RoleId = 1, MenuId = 614, ActionCode = Verify });
        await db.SaveChangesAsync();
        var day = DateOnly.FromDateTime(Day);
        var rootId = Guid.NewGuid();
        // 启用版本账套后同方案旧科目禁止写入，先备好碰巧同 ID 的另一旧科目及导入时的原行摘要。
        await new GlAccountService(db).CreateAsync(new() { Id = rootId, Code = "OTHER", Name = "未登记科目",
            Type = AccountType.Asset, NormalSide = AccountSide.Debit }, "隔离");
        var digest = await db.Database.SqlQuery<string>($"""
            SELECT encode(sha256(convert_to(jsonb_build_object('table','Fin_GlAccount','row',to_jsonb(a),
                'sourceRevision',a.xmin::text)::text,'UTF8')),'hex') AS "Value"
            FROM public."Fin_GlAccount" a WHERE a."TenantId"={tenant} AND a."Id"={gl}
            """).SingleAsync();
        if (stale)
        {
            // 恢复相同字段后，原行修订仍然不同。
            await db.GlAccounts.Where(x => x.Id == gl).ExecuteUpdateAsync(s => s.SetProperty(x => x.Name, "已修改"));
            await db.GlAccounts.Where(x => x.Id == gl).ExecuteUpdateAsync(s => s.SetProperty(x => x.Name, "模拟科目"));
        }
        var decision = Guid.NewGuid();
        var release = Guid.NewGuid();
        const string empty = "{}";
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_mfg_v1.ledgers(tenant_id,id,environment_id,mode,legal_entity_key,ledger_key,currency,business_date)
            VALUES ({tenant},{ledger},'BANK-TEST','REAL','SIM-LEGAL','SIM-BOOK','CNY',{day});
            INSERT INTO cp6_fin_mfg_v1.members(tenant_id,ledger_id,subject_id) VALUES ({tenant},{ledger},{actor});
            INSERT INTO cp6_fin_gl_v1.books(tenant_id,ledger_id,scheme,basis_key,roles,currencies,professional_available,policy_from)
            VALUES ({tenant},{ledger},'CN-GAAP','SIMULATED',ARRAY['REVENUE','EXPENSE'],ARRAY['CNY'],true,{day});
            INSERT INTO cp6_fin_gl_v1.roots(tenant_id,ledger_id,id,code,control_state)
            VALUES ({tenant},{ledger},{rootId},'SIM-GL','ENABLED');
            """);
        var version = await new GlAccountWorkflowStoreV1(db).AppendVersion(ledger, rootId, actor,
            new GlAccountContentV1("模拟科目", (int)AccountType.Asset, 1, null, "POSTABLE", false, null, false, null,
                new("BASE_ONLY", []), day, null), default);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_gl_v1.decisions(tenant_id,ledger_id,root_id,id,kind,reviewer,snapshot)
            VALUES ({tenant},{ledger},{rootId},{decision},'APPROVE',{Guid.NewGuid()},{empty});
            INSERT INTO cp6_fin_gl_v1.timelines(tenant_id,ledger_id,root_id,revision,release_id,version_id,decision_id,release_proof)
            VALUES ({tenant},{ledger},{rootId},1,{release},{version.Id},{decision},{empty});
            INSERT INTO cp6_fin_gl_v1.segments(tenant_id,ledger_id,root_id,revision,valid_from,version_id,release_id)
            VALUES ({tenant},{ledger},{rootId},1,{day},{version.Id},{release});
            UPDATE cp6_fin_gl_v1.roots SET timeline_revision=1 WHERE (tenant_id,ledger_id,id)=({tenant},{ledger},{rootId});
            """);
        // 与旧科目导入相同，登记决定锚定原行及其修订，候选另外引用版本根。
        if (register)
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_fin_gl_v1.legacy_gl_decisions(tenant_id,ledger_id,source_id,decision_id,row_digest)
                VALUES ({tenant},{ledger},{gl},gen_random_uuid(),{digest});
                INSERT INTO cp6_fin_gl_v1.legacy_gl_candidates(tenant_id,ledger_id,source_id,root_id,initial_version_id,
                    row_digest,original_cipher,decision_id,operation_id)
                SELECT tenant_id,ledger_id,source_id,{rootId},{version.Id},row_digest,sha256(source_id::text::bytea),
                    decision_id,gen_random_uuid()
                FROM cp6_fin_gl_v1.legacy_gl_decisions
                WHERE tenant_id={tenant} AND ledger_id={ledger} AND source_id={gl};
                """);
        context = await new ManufacturingFinanceScopeV1(db, "BANK-TEST").IssueContextAsync(ledger, actor, default);
        db.ChangeTracker.Clear();
        var bank = await db.BankAccounts.AsNoTracking().SingleAsync();
        Assert.Equal(gl, bank.GlAccountId);
        Assert.NotEqual(bank.GlAccountId, rootId);
        var head = await db.BankStatements.AsNoTracking().SingleAsync();
        var row = await db.BankStatementLines.AsNoTracking().SingleAsync();
        return new(new(new("BANK-TEST", tenant, "SIM-LEGAL", "SIM-BOOK", "REAL"), account, statement, line),
            FundsEvidenceContractV1.LocalRevision(bank, head, row), new("FIN-MASTER", rootId, version.Id, version.Digest),
            "CNY", incoming ? "IN" : "OUT", "98.00000000");
    }

    private Task<WebApplication> Isolated(SimulatedFundsSourceV1 source, string? readerDatabase = null) => Host(services =>
    {
        services.AddScoped<FundsEvidenceReadGateV1>();
        services.AddScoped(s => new BankFundsVerificationV1(s.GetRequiredService<FundsEvidenceReadGateV1>(), source));
    }, readerDatabase);

    private static async Task<byte[]> Read(HttpClient client, string url, int code)
    {
        using var result = await client.GetAsync(url);
        Assert.Equal(code, (int)result.StatusCode);
        Assert.True(result.Headers.CacheControl?.NoStore);
        return await result.Content.ReadAsByteArrayAsync();
    }

    private async Task VerifyResult(HttpClient client, string status, string? method = null, string? reason = null,
        string source = "SIMULATED")
    {
        var bytes = await Read(client, Url, 200);
        using var doc = JsonDocument.Parse(bytes);
        var data = doc.RootElement.GetProperty("data");
        Assert.Equal(source, data.GetProperty("source").GetString());
        Assert.Equal(status, data.GetProperty("status").GetString());
        Assert.False(data.GetProperty("isExecutionPermit").GetBoolean());
        if (method != null) Assert.Equal(method, data.GetProperty("method").GetString());
        var message = data.GetProperty("reason").GetString();
        Assert.False(string.IsNullOrWhiteSpace(message));
        if (reason != null) Assert.Equal(reason, message);
    }

    [TenantManagementPostgresTheory]
    [InlineData("TRANSFER", false)]
    [InlineData("TRANSFER", true)]
    [InlineData("CHECK", false)]
    [InlineData("CASH", false)]
    [InlineData("REFUND", true)]
    [InlineData("REFUND", false)]
    public async Task Four_methods_read_exact_leg_without_writing(string method, bool incoming)
    {
        await using var db = Open();
        var subject = await Provision(db, incoming);
        var observation = SimulatedFundsSourceV1.Issue(subject, method);
        var source = new SimulatedFundsSourceV1 { Observation = observation };
        await using var host = await Isolated(source);
        using var client = Client();
        await VerifyResult(client, "AVAILABLE", method);
        var upper = observation.Original.Replace(account.ToString(), account.ToString().ToUpperInvariant());
        source.Observation = observation with { Original = upper, Control = observation.Control with
            { Reference = observation.Control.Reference with { Digest = SimulatedFundsSourceV1.Digest(upper) } } };
        await VerifyResult(client, "AVAILABLE", method);
        source.Observation = observation with { Control = observation.Control with { Revoked = true } };
        await VerifyResult(client, "UNPROVEN", reason: "REVOKED");
        Assert.Empty(await db.BankReconMatches.ToListAsync());
        Assert.Empty(await db.JournalEntries.ToListAsync());
        var row = await db.BankStatementLines.AsNoTracking().SingleAsync();
        Assert.Equal(BankLineMatchStatus.Unmatched, row.MatchStatus);
        Assert.Equal(98m, row.Amount);
        Assert.Null(row.GeneratedJournalEntryId);
    }

    [CurrentPermissionPostgresFact]
    public async Task Production_is_unavailable_and_never_discloses_denied_rows()
    {
        await using var db = Open();
        await Provision(db);
        await using var host = await Host(UnavailableFundsSourceV1.Register);
        using var client = Client();
        await VerifyResult(client, "UNAVAILABLE", reason: "SOURCE_UNAVAILABLE", source: "UNAVAILABLE");
        var missing = await Read(client, Url.Replace(line.ToString(), Guid.NewGuid().ToString()), 404);
        await db.Sys_RoleActions.Where(x => x.ActionCode == Verify).ExecuteDeleteAsync();
        Assert.Equal(missing, await Read(client, Url + "?source=SIMULATED", 404));
    }

    [CurrentPermissionPostgresFact]
    public async Task Ordinary_reader_inherits_mapping_for_both_sources_and_keeps_hidden_rows_identical()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261202030000_FxBusinessUseV1");
        await using var db = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = tenant });
        // 由历史迁移识别旧科目读组，不手工授予决定或候选的读权。
        await db.Database.ExecuteSqlRawAsync("""
            CREATE ROLE funds_http_readers NOLOGIN NOSUPERUSER;
            CREATE ROLE funds_http_member NOLOGIN NOSUPERUSER INHERIT;
            GRANT funds_http_readers TO funds_http_member;
            GRANT USAGE ON SCHEMA public, cp6_fin_gl_v1, cp6_fin_mfg_v1 TO funds_http_readers;
            GRANT SELECT ON public."Fin_GlAccount", cp6_fin_gl_v1.versions, cp6_fin_gl_v1.roots,
                cp6_fin_gl_v1.timelines, cp6_fin_gl_v1.segments, cp6_fin_mfg_v1.contexts,
                cp6_fin_mfg_v1.members, cp6_fin_mfg_v1.ledgers TO funds_http_readers;
            """);
        await db.GetService<IMigrator>().MigrateAsync();
        await db.Database.ExecuteSqlRawAsync("""
            GRANT SELECT ON public."Fin_BankAccount", public."Fin_BankStatement", public."Fin_BankStatementLine",
                public."Sys_Dept", public."Sys_Users", public."Sys_Roles", public."Sys_UserRole", public."Sys_Menus",
                public."Sys_MenuAction", public."Sys_RoleMenus", public."Sys_RoleAction", public."Sys_RoleDataScope",
                public."Sys_RoleFieldPerm" TO funds_http_readers;
            """);
        var subject = await Provision(db);
        var missingUrl = Url.Replace(line.ToString(), Guid.NewGuid().ToString());
        byte[] missing;
        await using (var production = await Host(UnavailableFundsSourceV1.Register, database))
        {
            using var client = Client();
            missing = await Read(client, missingUrl, 404);
            Assert.Contains("RESOURCE_NOT_FOUND", Encoding.UTF8.GetString(missing));
            await VerifyResult(client, "UNAVAILABLE", reason: "SOURCE_UNAVAILABLE", source: "UNAVAILABLE");
        }

        var source = new SimulatedFundsSourceV1 { Observation = SimulatedFundsSourceV1.Issue(subject, "TRANSFER") };
        await using var simulated = await Isolated(source, database);
        using var reader = Client();
        await VerifyResult(reader, "AVAILABLE", "TRANSFER");
        Assert.Equal(missing, await Read(reader, missingUrl, 404));
        var wrong = await OtherLedgerContext(db);
        Assert.Equal(missing, await Read(reader, Url.Replace(context.ToString(), wrong.ToString()), 404));
        // 登记关系仍在，所指版本根已停用。随后再改绑到未登记的旧科目。
        Assert.Equal(1, await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_fin_gl_v1.roots SET control_state='SUSPENDED', control_revision=control_revision+1
            WHERE (tenant_id,ledger_id,id)=({tenant},{ledger},{subject.Gl.Id})
            """));
        Assert.Equal(missing, await Read(reader, Url, 404));
        await db.BankAccounts.ExecuteUpdateAsync(s => s.SetProperty(x => x.GlAccountId, subject.Gl.Id));
        Assert.Equal(missing, await Read(reader, Url, 404));
        Assert.Equal(1, source.Calls);
    }

    [CurrentPermissionPostgresFact]
    public async Task Mapping_forward_grants_only_six_columns_to_direct_readers_and_follows_revocation()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261224080000_StockReservationPoolGateV1");
        await using var db = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = tenant });
        var subject = await Provision(db);
        await db.Database.ExecuteSqlRawAsync("""
            CREATE ROLE funds_map_readers NOLOGIN;
            CREATE ROLE funds_map_importers NOLOGIN;
            CREATE ROLE funds_map_member NOLOGIN INHERIT;
            CREATE ROLE funds_schema_only NOLOGIN;
            CREATE ROLE funds_table_only NOLOGIN;
            CREATE ROLE funds_column_only NOLOGIN;
            CREATE ROLE funds_split_member NOLOGIN INHERIT;
            GRANT USAGE ON SCHEMA cp6_fin_gl_v1 TO funds_map_readers, funds_map_importers, funds_schema_only, funds_column_only;
            GRANT SELECT ON cp6_fin_gl_v1.legacy_gl_decisions TO funds_map_readers, funds_map_importers, funds_table_only;
            GRANT SELECT (source_id) ON cp6_fin_gl_v1.legacy_gl_decisions TO funds_column_only;
            GRANT INSERT ON cp6_fin_gl_v1.legacy_gl_candidates TO funds_map_importers;
            GRANT funds_map_readers TO funds_map_member;
            GRANT funds_schema_only, funds_table_only TO funds_split_member;
            """);
        Task<string[]> Originals() => db.Database.SqlQueryRaw<string>("""
            SELECT encode(sha256(convert_to(to_jsonb(t)::text,'UTF8')),'hex') AS "Value" FROM (
                SELECT 'account' AS kind, to_jsonb(a) AS body, a.xmin::text AS revision FROM public."Fin_GlAccount" a
                UNION ALL SELECT 'decision', to_jsonb(d), d.xmin::text FROM cp6_fin_gl_v1.legacy_gl_decisions d
                UNION ALL SELECT 'candidate', to_jsonb(c), c.xmin::text FROM cp6_fin_gl_v1.legacy_gl_candidates c
            ) t ORDER BY kind, "Value"
            """).ToArrayAsync();
        Task<string> TableAcl() => db.Database.SqlQueryRaw<string>("""
            SELECT relacl::text AS "Value" FROM pg_class WHERE oid='cp6_fin_gl_v1.legacy_gl_candidates'::regclass
            """).SingleAsync();
        var before = await Originals();
        Assert.True(before.Length >= 4);
        var tableAcl = await TableAcl();
        const string read = """
            SELECT root_id FROM cp6_fin_gl_v1.legacy_gl_candidates
            WHERE tenant_id IS NOT NULL AND ledger_id IS NOT NULL AND source_id IS NOT NULL
              AND decision_id IS NOT NULL AND row_digest IS NOT NULL
            """;
        await using var member = await server.LocalCluster.OpenOwnerAsync(database);
        async Task<object?> Query(string sql)
        {
            await using var command = new NpgsqlCommand(sql, member);
            return await command.ExecuteScalarAsync();
        }
        async Task Denied(string sql) => Assert.Equal(PostgresErrorCodes.InsufficientPrivilege,
            (await Assert.ThrowsAsync<PostgresException>(() => Query(sql))).SqlState);
        await Query("SET ROLE funds_map_member");
        await Denied(read);
        await db.Database.MigrateAsync();
        Assert.Equal(before, await Originals());
        Assert.Equal(tableAcl, await TableAcl());
        Assert.Equal(subject.Gl.Id, await Query(read));

        // 逐列比对全部直接授权，排除 PUBLIC、纯成员、分散持权、仅列读权及额外列或转授权。
        var grants = await db.Database.SqlQueryRaw<string>("""
            SELECT concat(a.grantee::regrole, ':', col.attname, ':', a.privilege_type, ':', a.is_grantable) AS "Value"
            FROM pg_attribute col CROSS JOIN LATERAL aclexplode(col.attacl) a
            WHERE col.attrelid='cp6_fin_gl_v1.legacy_gl_candidates'::regclass
            """).ToArrayAsync();
        string[] columns = ["tenant_id", "ledger_id", "source_id", "root_id", "decision_id", "row_digest"];
        var expected = from role in new[] { "funds_map_readers", "funds_map_importers" }
                       from column in columns select $"{role}:{column}:SELECT:f";
        Assert.Equal(expected.Order(StringComparer.Ordinal), grants.Order(StringComparer.Ordinal));
        Assert.True(await db.Database.SqlQueryRaw<bool>("""
            SELECT has_table_privilege('funds_map_importers','cp6_fin_gl_v1.legacy_gl_candidates','INSERT')
                AND NOT has_table_privilege('funds_map_readers','cp6_fin_gl_v1.legacy_gl_candidates','SELECT,INSERT,UPDATE,DELETE')
                AND NOT has_any_column_privilege('funds_split_member','cp6_fin_gl_v1.legacy_gl_candidates','SELECT') AS "Value"
            """).SingleAsync());
        foreach (var column in new[] { "*", "original_cipher", "initial_version_id", "operation_id" })
            await Denied($"SELECT {column} FROM cp6_fin_gl_v1.legacy_gl_candidates");
        await Denied("INSERT INTO cp6_fin_gl_v1.legacy_gl_candidates DEFAULT VALUES");
        await Denied("UPDATE cp6_fin_gl_v1.legacy_gl_candidates SET root_id=gen_random_uuid() WHERE false");
        await Denied("DELETE FROM cp6_fin_gl_v1.legacy_gl_candidates WHERE false");
        await db.Database.ExecuteSqlRawAsync("REVOKE funds_map_readers FROM funds_map_member");
        await Denied(read);
        Assert.False(await db.Database.SqlQueryRaw<bool>("""
            SELECT has_any_column_privilege('funds_map_member','cp6_fin_gl_v1.legacy_gl_candidates','SELECT') AS "Value"
            """).SingleAsync());
        Assert.Contains("20261224090000_FundsEvidenceV1", await db.Database.GetAppliedMigrationsAsync());
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        Assert.False(db.Database.HasPendingModelChanges());
    }

    [CurrentPermissionPostgresFact]
    public async Task Mapping_excludes_quoted_executor_and_repeats_only_six_grants_to_quoted_reader()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261224080000_StockReservationPoolGateV1");
        await using var db = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = tenant });
        var assembly = db.GetService<IMigrationsAssembly>();
        var migration = assembly.CreateMigration(assembly.Migrations["20261224090000_FundsEvidenceV1"],
            db.Database.ProviderName!);
        var sql = Assert.IsType<SqlOperation>(Assert.Single(migration.UpOperations)).Sql;
        Assert.Throws<NotSupportedException>(() => { _ = migration.DownOperations; });

        Task<string[]> Grants() => db.Database.SqlQueryRaw<string>("""
            SELECT concat(coalesce(r.rolname::text, 'PUBLIC'), ':', c.attname, ':',
                          a.privilege_type, ':', a.is_grantable) AS "Value"
            FROM pg_attribute c CROSS JOIN LATERAL aclexplode(c.attacl) a
            LEFT JOIN pg_roles r ON r.oid=a.grantee
            WHERE c.attrelid='cp6_fin_gl_v1.legacy_gl_candidates'::regclass
            """).ToArrayAsync();
        Assert.Empty(await Grants());
        await db.Database.MigrateAsync();
        Assert.Empty(await Grants());

        await using var tx = await db.Database.BeginTransactionAsync();
        // 三个所有者彼此独立，执行者仅通过成员身份取得候选表的授权能力。
        await db.Database.ExecuteSqlRawAsync("""
            CREATE ROLE funds_schema_owner NOLOGIN;
            CREATE ROLE funds_decision_owner NOLOGIN;
            CREATE ROLE funds_candidate_owner NOLOGIN;
            CREATE ROLE funds_super NOLOGIN SUPERUSER;
            CREATE ROLE "Funds Exec-A" NOLOGIN INHERIT;
            GRANT funds_candidate_owner TO "Funds Exec-A";
            ALTER SCHEMA cp6_fin_gl_v1 OWNER TO funds_schema_owner;
            ALTER TABLE cp6_fin_gl_v1.legacy_gl_decisions OWNER TO funds_decision_owner;
            ALTER TABLE cp6_fin_gl_v1.legacy_gl_candidates OWNER TO funds_candidate_owner;
            GRANT USAGE ON SCHEMA cp6_fin_gl_v1 TO PUBLIC, pg_monitor, funds_super,
                funds_schema_owner, funds_decision_owner, funds_candidate_owner, "Funds Exec-A";
            GRANT SELECT ON cp6_fin_gl_v1.legacy_gl_decisions TO PUBLIC, pg_monitor, funds_super,
                funds_schema_owner, funds_decision_owner, funds_candidate_owner, "Funds Exec-A";
            SET LOCAL ROLE "Funds Exec-A";
            """);
        await db.Database.ExecuteSqlRawAsync(sql);
        Assert.Empty(await Grants());

        await db.Database.ExecuteSqlRawAsync(""""
            RESET ROLE;
            CREATE ROLE "Funds ""Read-组""" NOLOGIN;
            GRANT USAGE ON SCHEMA cp6_fin_gl_v1 TO "Funds ""Read-组""";
            GRANT SELECT ON cp6_fin_gl_v1.legacy_gl_decisions TO "Funds ""Read-组""";
            SET LOCAL ROLE "Funds Exec-A";
            """");
        string[] columns = ["tenant_id", "ledger_id", "source_id", "root_id", "decision_id", "row_digest"];
        var expected = columns.Select(column => $"Funds \"Read-组\":{column}:SELECT:f");
        for (var i = 0; i < 2; i++)
        {
            await db.Database.ExecuteSqlRawAsync(sql);
            Assert.Equal(expected.Order(StringComparer.Ordinal), (await Grants()).Order(StringComparer.Ordinal));
        }
        await tx.RollbackAsync();
    }

    [CurrentPermissionPostgresFact]
    public async Task Legacy_mapping_is_required_even_for_matching_code_or_root_id()
    {
        await using var db = Open();
        var subject = await Provision(db, register: false);
        var source = new SimulatedFundsSourceV1();
        await using var host = await Isolated(source);
        using var client = Client();
        var missing = await Read(client, Url.Replace(line.ToString(), Guid.NewGuid().ToString()), 404);
        Assert.Equal(missing, await Read(client, Url, 404));

        // 另一旧科目的标识恰好与现有根重合，仍无登记决定和候选。
        await db.BankAccounts.ExecuteUpdateAsync(s => s.SetProperty(x => x.GlAccountId, subject.Gl.Id));
        Assert.Equal(missing, await Read(client, Url, 404));
        Assert.Equal(0, source.Calls);
    }

    [CurrentPermissionPostgresFact]
    public async Task Legacy_mapping_rejects_superseded_row_even_after_fields_are_restored()
    {
        await using var db = Open();
        await Provision(db, stale: true);
        var source = new SimulatedFundsSourceV1();
        await using var host = await Isolated(source);
        using var client = Client();
        var missing = await Read(client, Url.Replace(line.ToString(), Guid.NewGuid().ToString()), 404);
        Assert.Equal(missing, await Read(client, Url, 404));
        Assert.Equal(0, source.Calls);
    }

    [CurrentPermissionPostgresFact]
    public async Task Legacy_mapping_checks_current_row_before_and_after_source_read()
    {
        await using var db = Open();
        var subject = await Provision(db);
        var source = new SimulatedFundsSourceV1 { Observation = SimulatedFundsSourceV1.Issue(subject, "TRANSFER") };
        await using var host = await Isolated(source);
        using var client = Client();
        await VerifyResult(client, "AVAILABLE", "TRANSFER");
        var missing = await Read(client, Url.Replace(line.ToString(), Guid.NewGuid().ToString()), 404);
        source.BeforeReturn = () => db.BankAccounts.Where(x => x.Id == account)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.GlAccountId, subject.Gl.Id));
        Assert.Equal(missing, await Read(client, Url, 404));
        Assert.Equal(2, source.Calls);
        Assert.Equal(missing, await Read(client, Url, 404));
        Assert.Equal(2, source.Calls);
    }

    [CurrentPermissionPostgresFact]
    public async Task Blank_bank_currencies_use_the_ledger_currency_only()
    {
        await using var db = Open();
        var subject = await Provision(db);
        await db.BankAccounts.ExecuteUpdateAsync(s => s.SetProperty(x => x.CurrencyCd, " "));
        await db.BankStatements.ExecuteUpdateAsync(s => s.SetProperty(x => x.CurrencyCd, ""));
        await db.BankStatementLines.ExecuteUpdateAsync(s => s.SetProperty(x => x.CurrencyCd, "  "));
        var revision = FundsEvidenceContractV1.LocalRevision(await db.BankAccounts.AsNoTracking().SingleAsync(),
            await db.BankStatements.AsNoTracking().SingleAsync(), await db.BankStatementLines.AsNoTracking().SingleAsync());
        var source = new SimulatedFundsSourceV1
            { Observation = SimulatedFundsSourceV1.Issue(subject with { LocalRevision = revision }, "TRANSFER") };
        await using var host = await Isolated(source);
        using var client = Client();
        await VerifyResult(client, "AVAILABLE", "TRANSFER");
        await db.BankStatementLines.ExecuteUpdateAsync(s => s.SetProperty(x => x.CurrencyCd, "USD"));
        await Read(client, Url, 404);
        Assert.Equal(1, source.Calls);
    }

    [CurrentPermissionPostgresFact]
    public async Task Source_network_failures_are_unavailable_only_while_still_visible()
    {
        await using var db = Open();
        await Provision(db);
        var source = new SimulatedFundsSourceV1();
        await using var host = await Isolated(source);
        using var client = Client();
        var missing = await Read(client, Url.Replace(line.ToString(), Guid.NewGuid().ToString()), 404);
        var unavailable = await Read(client, Url, 200);
        source.BeforeReturn = () => throw new HttpRequestException("模拟网络细节");
        await VerifyResult(client, "UNAVAILABLE", reason: "SOURCE_UNAVAILABLE");
        Assert.Equal(unavailable, await Read(client, Url, 200));
        source.BeforeReturn = () => throw new IOException("模拟读写细节");
        Assert.Equal(unavailable, await Read(client, Url, 200));
        source.BeforeReturn = async () =>
        {
            await db.Sys_RoleActions.Where(x => x.ActionCode == Verify).ExecuteDeleteAsync();
            throw new HttpRequestException("模拟撤权期间断线");
        };
        Assert.Equal(missing, await Read(client, Url, 404));
        Assert.Equal(5, source.Calls);
    }

    [CurrentPermissionPostgresFact]
    public async Task Hidden_keys_revocation_and_final_recheck_have_identical_bytes()
    {
        await using var db = Open();
        var subject = await Provision(db);
        var source = new SimulatedFundsSourceV1 { Observation = SimulatedFundsSourceV1.Issue(subject, "TRANSFER") };
        await using var host = await Isolated(source);
        using var client = Client();
        var missing = await Read(client, Url.Replace(account.ToString(), Guid.NewGuid().ToString()), 404);
        Assert.Contains("RESOURCE_NOT_FOUND", Encoding.UTF8.GetString(missing));
        async Task Hidden(string? url = null) => Assert.Equal(missing, await Read(client, url ?? Url, 404));
        foreach (var id in new[] { statement, line, context, account })
        {
            await Hidden(Url.Replace(id.ToString(), Guid.NewGuid().ToString()));
            await Hidden(Url.Replace(id.ToString(), id.ToString("N").ToUpperInvariant()));
        }
        await db.Sys_RoleDataScopes.ExecuteUpdateAsync(s => s.SetProperty(r => r.ScopeType, 4));
        await Hidden();
        await db.Sys_RoleDataScopes.ExecuteUpdateAsync(s => s.SetProperty(r => r.ScopeType, 5));
        db.Sys_RoleFieldPerms.Add(new() { RoleId = 1, ResourceKey = Menu, FieldName = "Amount", Access = 3 });
        await db.SaveChangesAsync();
        await Hidden();
        await db.Sys_RoleFieldPerms.ExecuteDeleteAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE cp6_fin_mfg_v1.members SET enabled=false WHERE tenant_id={tenant}");
        await Hidden();
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE cp6_fin_mfg_v1.members SET enabled=true WHERE tenant_id={tenant}");
        await db.Sys_Menus.Where(x => x.MenuId == 614).ExecuteUpdateAsync(s => s.SetProperty(x => x.Enable, false));
        try { await Hidden(); }
        finally { await db.Sys_Menus.Where(x => x.MenuId == 614).ExecuteUpdateAsync(s => s.SetProperty(x => x.Enable, true)); }
        await db.Sys_MenuActions.Where(x => x.ActionCode == Verify).ExecuteDeleteAsync();
        await Hidden();
        FundsEvidencePermissionSeed.EnsureSeeded(db);
        Assert.Equal(0, source.Calls);
        source.Observation = null;
        source.BeforeReturn = () => db.Sys_RoleActions.Where(x => x.ActionCode == "view").ExecuteDeleteAsync();
        await Hidden();
        Assert.Equal(1, source.Calls);
        await Hidden();
        Assert.Equal(1, source.Calls);
    }

    [CurrentPermissionPostgresFact]
    public async Task Missing_both_sides_wrong_scope_reference_precision_and_untrusted_states_fail_closed()
    {
        await using var db = Open();
        var subject = await Provision(db);
        var item = SimulatedFundsSourceV1.Issue(subject, "TRANSFER");
        var source = new SimulatedFundsSourceV1();
        await using var host = await Isolated(source);
        using var client = Client();
        var proof = JsonSerializer.Deserialize<FundsProofV1>(item.Original)!;
        var claim = proof.Claim;
        var control = item.Control;
        var reference = control.Reference;
        var reg = item.Registration;
        async Task Reject(FundsObservationV1 invalid)
        {
            source.Observation = invalid;
            await VerifyResult(client, "UNPROVEN");
        }
        foreach (var altered in new[] {
            claim with { Id = Guid.Empty }, claim with { Version = Guid.NewGuid() },
            claim with { Owner = "OTHER" }, claim with { Issuer = Guid.Empty }, claim with { Institution = Guid.Empty },
            claim with { Payer = Guid.Empty }, claim with { Payee = claim.Payer }, claim with { Leg = Guid.Empty },
            claim with { TransactionRoot = Guid.Empty }, claim with { Transaction = Guid.Empty },
            claim with { AccountVersion = Guid.NewGuid() }, claim with { AccountKind = "SUPPLIER_BANK" },
            claim with { Purpose = "CUSTOMER_RECEIPT" }, claim with { Method = "CASH" },
            claim with { Subject = subject with { Gl = subject.Gl with { Version = Guid.NewGuid() } } },
            claim with { Subject = subject with { Direction = "IN" } },
            claim with { Subject = subject with { Currency = "JPY" } },
            claim with { Subject = subject with { Locator = subject.Locator with { LineId = Guid.NewGuid() } } },
            claim with { Amount = "99.00000000" }, claim with { Amount = "98.000000001" },
            claim with { Gross = "98.00100000", Fee = "0.00100000" }, claim with { Fee = null! },
            claim with { Gross = "99.00000000" }, claim with { Amount = "9.8e1" },
            claim with { State = "APPROVED" }, claim with { State = "POSTED" }, claim with { State = "REVERSED" },
            claim with { State = "WRITTEN_OFF" }, claim with { State = "HTTP_200" }, claim with { State = "UNKNOWN" } })
        {
            var wrong = SimulatedFundsSourceV1.Reissue(item, proof with { Claim = altered });
            await Reject(wrong with { Expected = altered });
        }
        await Reject(item with { Expected = claim with { Leg = Guid.NewGuid() } });
        await Reject(item with { Expected = claim with { Payee = Guid.Empty } });
        await Reject(item with { Expected = claim with { Subject = subject with { Gl = subject.Gl with { Digest = "" } } } });
        await Reject(item with { Original = item.Original + " " });
        foreach (var altered in new[] { reference with { Owner = "OTHER" }, reference with { Owner = "" },
            reference with { Owner = null! }, reference with { Id = Guid.Empty }, reference with { Version = Guid.NewGuid() },
            reference with { Digest = "" }, reference with { Digest = null! } })
            await Reject(item with { Control = control with { Reference = altered } });
        foreach (var changed in new[] { reg with { Scope = reg.Scope with { TenantId = Guid.NewGuid() } },
            reg with { Scope = reg.Scope with { EnvironmentId = "OTHER" } }, reg with { Purpose = "OTHER" },
            reg with { Use = "SUPPLIER_BANK" }, reg with { Scale = null }, reg with { Enabled = false },
            reg with { Until = DateTimeOffset.UtcNow.AddMinutes(-1) } })
            await Reject(item with { Registration = changed });
        await Reject(item with { Control = control with { Verified = false } });
        await Reject(item with { Control = control with { Revoked = null } });
        await Reject(item with { Control = control with { Until = DateTimeOffset.UtcNow.AddSeconds(-1) } });
        await Reject(SimulatedFundsSourceV1.Reissue(item, proof with { Until = DateTimeOffset.UtcNow.AddSeconds(-1) }));
        foreach (var payload in new[] { "{}", """{"SettlementRef":null}""",
            $$$"""{"SettlementRef":"{{{Guid.NewGuid()}}}","Receipt":"extra"}""",
            $$$"""{"SettlementRef":"{{{Guid.NewGuid()}}}","SettlementRef":"{{{Guid.NewGuid()}}}"}""" })
        {
            using var doc = JsonDocument.Parse(payload);
            await Reject(SimulatedFundsSourceV1.Reissue(item, proof with { Detail = doc.RootElement }));
        }
        var missing = JsonNode.Parse(item.Original)!;
        missing["Claim"]!.AsObject().Remove("Owner");
        var raw = missing.ToJsonString();
        await Reject(item with { Original = raw, Control = control with { Reference = reference with { Digest = SimulatedFundsSourceV1.Digest(raw) } } });
        await VerifyResultAfter(null, "UNAVAILABLE");
        await VerifyResultAfter(item, "AVAILABLE");
        async Task VerifyResultAfter(FundsObservationV1? value, string expected)
        {
            source.Observation = value;
            await VerifyResult(client, expected);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task Check_cash_and_refund_require_their_own_complete_chains()
    {
        await using var db = Open();
        var subject = await Provision(db);
        var source = new SimulatedFundsSourceV1();
        await using var host = await Isolated(source);
        using var client = Client();
        async Task Expect(FundsObservationV1 item, string state, object detail, string status, string? reason = null)
        {
            var original = JsonSerializer.Deserialize<FundsProofV1>(item.Original)!;
            var claim = original.Claim with { State = state };
            source.Observation = SimulatedFundsSourceV1.Reissue(item with { Expected = claim },
                original with { Claim = claim, Detail = JsonSerializer.SerializeToElement(detail) });
            await VerifyResult(client, status, reason: reason);
        }
        var check = SimulatedFundsSourceV1.Issue(subject, "CHECK");
        var chain = JsonSerializer.Deserialize<FundsProofV1>(check.Original)!.Detail.Deserialize<CheckV1>()!;
        var pending = chain with { Clearance = null, ClearedAt = null };
        await Expect(check, "ISSUED", pending with { Presentation = null, PresentedAt = null }, "OBSERVED");
        await Expect(check, "PRESENTED", pending, "OBSERVED");
        await Expect(check, "UNKNOWN", pending, "OBSERVED");
        await Expect(check, "VOID", pending with { Void = Guid.NewGuid(), Closed = false }, "UNPROVEN");
        await Expect(check, "VOID", pending with { Void = Guid.NewGuid(), Closed = true }, "OBSERVED");
        await Expect(check, "VOID", chain with { Void = Guid.NewGuid(), Closed = true }, "UNPROVEN");
        await Expect(check, "CLEARED", pending, "UNPROVEN");
        await Expect(check, "CLEARED", chain with { PresentedAt = chain.IssuedAt.AddMinutes(-1) }, "UNPROVEN");
        var cash = SimulatedFundsSourceV1.Issue(subject, "CASH");
        var handover = JsonSerializer.Deserialize<FundsProofV1>(cash.Original)!.Detail.Deserialize<CashV1>()!;
        foreach (var changed in new[] { handover with { Policy = Guid.Empty }, handover with { Limit = "97.00000000" },
            handover with { PolicyCurrency = "JPY" }, handover with { Delivery = Guid.Empty },
            handover with { Receiver = Guid.NewGuid() }, handover with { Receipt = Guid.Empty },
            handover with { QualifiedThen = false }, handover with { QualifiedNow = false },
            handover with { RequiresCurrent = null }, handover with { Reviewer = handover.Cashier },
            handover with { ReviewerQualified = false }, handover with { Journal = Guid.Empty },
            handover with { Kind = "PETTY_CASH_WITHDRAWAL" } })
            await Expect(cash, "DELIVERED", changed, "UNPROVEN");
        await Expect(cash, "DELIVERED", handover with { Receiver = Guid.NewGuid(), AgentAuthority = Guid.NewGuid() }, "AVAILABLE");
        var refund = SimulatedFundsSourceV1.Issue(subject, "REFUND");
        var link = JsonSerializer.Deserialize<FundsProofV1>(refund.Original)!.Detail.Deserialize<RefundV1>()!;
        await Expect(refund with { Prior = null }, "SETTLED", link, "UNPROVEN", "CASH_STILL_EXECUTED");
        await Expect(refund, "SETTLED", link with { OriginalLeg = Guid.NewGuid() }, "UNPROVEN", "CASH_STILL_EXECUTED");
        await Expect(refund, "REVERSED", link, "UNPROVEN", "CASH_STILL_EXECUTED");
        await Expect(refund, "SETTLED", link, "AVAILABLE");
    }

    [CurrentPermissionPostgresFact]
    public async Task Foreign_tenant_wrong_ledger_and_sibling_keys_are_not_disclosed()
    {
        await using var db = Open();
        var subject = await Provision(db);
        var source = new SimulatedFundsSourceV1 { Observation = SimulatedFundsSourceV1.Issue(subject, "TRANSFER") };
        await using var host = await Isolated(source);
        using var client = Client();
        var missing = await Read(client, Url.Replace(line.ToString(), Guid.NewGuid().ToString()), 404);
        var foreign = new FundsEvidencePostgreSqlTests(server, output);
        await using var other = foreign.Open();
        await foreign.Provision(other);
        Assert.Equal(missing, await Read(client, foreign.Url, 404));
        Assert.Equal(missing, await Read(client, foreign.Url.Replace(foreign.context.ToString(), context.ToString()), 404));
        var sibling = Guid.NewGuid();
        db.BankAccounts.Add(new() { Id = sibling, Code = "SIM-B", Name = "同科目另一账户", GlAccountId = gl, CurrencyCd = "CNY" });
        await db.SaveChangesAsync();
        Assert.Equal(missing, await Read(client, Url.Replace(account.ToString(), sibling.ToString()), 404));
        var wrong = await OtherLedgerContext(db);
        Assert.Equal(missing, await Read(client, Url.Replace(context.ToString(), wrong.ToString()), 404));
        Assert.Equal(0, source.Calls);
        await db.BankStatementLines.ExecuteUpdateAsync(s => s.SetProperty(x => x.RefNo, "SIM-02"));
        await VerifyResult(client, "UNPROVEN", reason: "SUBJECT_MISMATCH");
        await db.Sys_RoleMenus.ExecuteDeleteAsync();
        Assert.Equal(missing, await Read(client, Url, 404));
        Assert.Equal(1, source.Calls);
    }

    private async Task<Guid> OtherLedgerContext(CP6Context db)
    {
        var second = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_mfg_v1.ledgers(tenant_id,id,environment_id,mode,legal_entity_key,ledger_key,currency,business_date)
            VALUES ({tenant},{second},'BANK-TEST','REAL','SIM-LEGAL','OTHER','CNY',{DateOnly.FromDateTime(Day)});
            INSERT INTO cp6_fin_mfg_v1.members(tenant_id,ledger_id,subject_id) VALUES ({tenant},{second},{actor});
            """);
        return await new ManufacturingFinanceScopeV1(db, "BANK-TEST").IssueContextAsync(second, actor, default);
    }
}
