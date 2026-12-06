using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Fin;
using CP6.Tests.Fin;
using CP6.Tests.Platform;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task WP1114_actual_http_original_conflict_and_same_404_after_ledger_access_is_revoked()
    {
        await using var h = await Seed();
        var (ledger, environment, day) = await SeedJournalLedger(h);
        var actualEnvironment = IamUserAssignmentsPostgreSqlTests.IdentityEnvironment(h.Tenant);
        actualEnvironment["FinanceCosting__EnvironmentId"] = environment;
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, actualEnvironment);
        var login = await Login(host, h);
        var command = NativeDraft(day);
        using var created = await Send(HttpMethod.Post, "journals", command);
        Assert.True(created.StatusCode == HttpStatusCode.Created, await OperationsFailure(created));
        var original = await created.Content.ReadFromJsonAsync<GlCommandResultV1>();
        Assert.NotNull(original);

        using var missing = await Send(HttpMethod.Get, $"commands/{Guid.NewGuid():D}");
        var missingBytes = await missing.Content.ReadAsByteArrayAsync();
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        using var wrongLedger = await Send(HttpMethod.Get, $"commands/{command.CommandId:D}", scope: Guid.NewGuid());
        Assert.Equal(HttpStatusCode.NotFound, wrongLedger.StatusCode);
        Assert.Equal(missingBytes, await wrongLedger.Content.ReadAsByteArrayAsync());
        var menu = await h.Db.Sys_Menus.AsNoTracking().SingleAsync(row => row.MenuKey == "fin-journal");
        h.Db.Sys_RoleMenus.Add(new() { MenuId = menu.MenuId, RoleId = 72 });
        await h.Db.Sys_RoleActions.Where(row => row.MenuId == menu.MenuId && row.ActionCode == "add").ExecuteDeleteAsync();
        await h.Db.SaveChangesAsync();
        using var repeated = await Send(HttpMethod.Post, "journals", command);
        Assert.Equal(HttpStatusCode.Created, repeated.StatusCode);
        Assert.Equal(original, await repeated.Content.ReadFromJsonAsync<GlCommandResultV1>());

        var changed = command with { Draft = command.Draft with { Description = "不同请求正文" } };
        using (var conflict = await Send(HttpMethod.Post, "journals", changed))
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);

        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_fin_mfg_v1.members SET enabled=false
            WHERE (tenant_id,ledger_id,subject_id)=({h.Tenant},{ledger},{h.User})
            """);
        using var hidden = await Send(HttpMethod.Get, $"commands/{command.CommandId:D}");
        using var hiddenConflict = await Send(HttpMethod.Post, "journals", changed);
        using var hiddenDetail = await Send(HttpMethod.Get, $"journals/{original.JournalId:D}");
        foreach (var response in new[] { hidden, hiddenConflict, hiddenDetail })
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal(missingBytes, await response.Content.ReadAsByteArrayAsync());
        }

        async Task<HttpResponseMessage> Send(HttpMethod method, string path, object? body = null, Guid? scope = null)
        {
            using var request = OperationsRequest(login, method, $"api/fin/gl/v1/{path}", body);
            request.Headers.Add("X-Finance-Ledger", (scope ?? ledger).ToString("D"));
            return await host.Send(request);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1114_manual_draft_consumes_real_finance_master_selection_and_keeps_exact_history_after_suspend()
    {
        await using var h = await Seed();
        var board = await SeedGlBoard(h, "wp1114-native");
        await GrantLegacyAuthorityAction(h, "fin-journal", "add");
        await GrantLegacyAuthorityAction(h, "fin-journal", "revise");
        await SimulatedFiscalCalendar.PrepareAsync(h.Db, GlBusinessDay.ToDateTime(TimeOnly.MinValue));

        var checker = await h.Db.Sys_Users.SingleAsync(row => row.Id == board.Checker);
        var checkerProof = Guid.NewGuid().ToString("N");
        checker.Password = new BCryptPasswordHasher(6).Hash(checkerProof);
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        var environment = IamUserAssignmentsPostgreSqlTests.IdentityEnvironment(h.Tenant);
        foreach (var entry in GlHostSettings()) environment[entry.Key] = entry.Value;
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, environment);
        var makerCookies = await Login(host, h);
        var maker = new GlClient(host, makerCookies);
        var tenantCode = await h.Db.Sys_Tenants.Where(row => row.Id == h.Tenant).Select(row => row.TenantCode).SingleAsync();
        var reviewer = new GlClient(host, await Login(host, checker.UserName, checkerProof, tenantCode));
        await maker.AuthenticateBook();
        await reviewer.AuthenticateBook();
        var root = await GlCreate(maker, "SIM-GL-1114", GlContent("模拟记账科目", GlBusinessDay), true);
        await GlRelease(maker, reviewer, root);

        var selected = Assert.Single((await ReadChoices()).EnumerateArray());
        Assert.Equal("模拟记账科目", selected.GetProperty("name").GetString());
        Assert.False(selected.TryGetProperty("digest", out _));
        var locator = selected.GetProperty("locator").GetString()!;
        var initial = NativeDraft(GlBusinessDay);
        initial = initial with { Draft = initial.Draft with { Lines = [initial.Draft.Lines[0] with { Account = new("SELECT", locator) }] } };
        using var created = await Send(HttpMethod.Post, "journals", initial);
        Assert.True(created.StatusCode == HttpStatusCode.Created, await OperationsFailure(created));
        var original = (await created.Content.ReadFromJsonAsync<GlCommandResultV1>())!;
        var journal = original.JournalId!.Value;

        await GlStep(reviewer, root, "suspend");
        Assert.Empty((await ReadChoices()).EnumerateArray());
        using var withheld = await Send(HttpMethod.Post, "journals", initial with { CommandId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.PreconditionFailed, withheld.StatusCode);
        using var read = await Send(HttpMethod.Get, $"journals/{journal:D}/revisions/1");
        Assert.True(read.IsSuccessStatusCode, await OperationsFailure(read));
        var draft = (await read.Content.ReadFromJsonAsync<GlDraftRevisionV1>())!;
        Assert.Equal("模拟记账科目", Assert.Single(draft.Accounts).Name);
        Assert.Equal("KEEP", Assert.Single(draft.Draft.Lines).Account!.Kind);
        var revise = new GlDraftCommandV1(Guid.NewGuid(), 1, draft.Draft with { Description = "保留原停用科目" });
        using var revised = await Send(HttpMethod.Post, $"journals/{journal:D}/revisions", revise);
        Assert.True(revised.StatusCode == HttpStatusCode.Created, await OperationsFailure(revised));
        Assert.Equal(2, (await revised.Content.ReadFromJsonAsync<GlCommandResultV1>())!.Revision);

        async Task<JsonElement> ReadChoices()
        {
            using var response = await Send(HttpMethod.Get, $"master-selections?date={GlBusinessDay:yyyy-MM-dd}");
            return await GlJson(response, HttpStatusCode.OK);
        }

        async Task<HttpResponseMessage> Send(HttpMethod method, string path, object? body = null)
        {
            using var request = OperationsRequest(makerCookies, method, $"api/fin/gl/v1/{path}", body);
            request.Headers.Add("X-Finance-Ledger", board.Ledger.ToString("D"));
            return await host.Send(request);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1114_confirmed_abort_retries_and_lost_commit_recovers_the_original_native_draft()
    {
        var fault = new CommitFault();
        var hook = new GlNativeWriteFault();
        await using var h = await Seed(fault, hook);
        var (ledger, environment, day) = await SeedJournalLedger(h);
        var current = new CurrentPermissionContext(new HttpContextAccessor { HttpContext = h.Http },
            new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())), h.Db, new PermissionAggregator(h.Db));
        var protection = new EphemeralDataProtectionProvider();
        var authority = new IamAdministrationV1(h.Db, current, protection);
        var owner = new GlSourceApplication(h.Db, protection, []);
        var command = NativeDraft(day);
        var attempts = 0;
        fault.Armed = true;
        var unknown = await Assert.ThrowsAsync<IamAdministrationExceptionV1>(Write);
        Assert.Equal("IAM_OPERATION_UNKNOWN", unknown.Message);
        Assert.Equal(1, hook.Aborts);
        Assert.Equal(2, attempts);
        var first = await authority.ExecuteWithKnownAbortAsync(null, _ => Task.FromResult(h.User), async (actor, ct) =>
            await owner.CommandOriginal(await owner.OpenLedger(actor, ledger, environment, ct), actor, command.CommandId, ct), default);
        Assert.Equal(first, await Write());
        Assert.Equal(1L, await h.Db.Database.SqlQuery<long>($"""
            SELECT count(*) AS "Value" FROM cp6_fin_journal_v1.journal_revisions WHERE tenant_id={h.Tenant}
            """).SingleAsync());

        Task<GlCommandResultV1> Write() => authority.ExecuteWithKnownAbortAsync(null, _ => Task.FromResult(h.User),
            async (actor, ct) =>
            {
                attempts++;
                return await owner.SaveDraftInUowAsync(await owner.OpenLedger(actor, ledger, environment, ct), actor, null, command, ct);
            }, default);
    }

    private sealed class GlNativeWriteFault : DbCommandInterceptor
    {
        internal int Aborts { get; private set; }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Aborts == 0 && command.CommandText.Contains("INSERT INTO cp6_fin_journal_v1.commands", StringComparison.Ordinal))
            {
                Aborts++;
                throw new PostgresException("隔离模拟序列化冲突", "ERROR", "ERROR", "40001");
            }
            return ValueTask.FromResult(result);
        }
    }

    private static GlDraftCommandV1 NativeDraft(DateOnly day) => new(Guid.NewGuid(), 0,
        new(day, "CNY", "隔离模拟记账草稿", [new(Guid.NewGuid(), "DEBIT", "1.23456789", null, null)]));

    private static async Task<(Guid Ledger, string Environment, DateOnly Date)> SeedJournalLedger(Harness h)
    {
        await GrantLegacyAuthorityAction(h, "fin-journal", "add");
        var id = Guid.NewGuid();
        var environment = Guid.NewGuid().ToString("D");
        var day = new DateOnly(2026, 11, 5);
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_mfg_v1.ledgers(tenant_id,id,environment_id,mode,legal_entity_key,ledger_key,currency,business_date)
            VALUES ({h.Tenant},{id},{environment},'REAL','LE-SIMULATED','GL-SIMULATED','CNY',{day});
            INSERT INTO cp6_fin_mfg_v1.members(tenant_id,ledger_id,subject_id) VALUES ({h.Tenant},{id},{h.User});
            """);
        await SimulatedFiscalCalendar.PrepareAsync(h.Db, day.ToDateTime(TimeOnly.MinValue), status: PeriodStatus.Closed);
        return (id, environment, day);
    }
}
