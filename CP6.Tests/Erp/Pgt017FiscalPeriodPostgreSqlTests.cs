using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CP6.Core.Services.Common;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Platform;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels;
using CP6.Entity.DomainModels.Fin;
using CP6.Tests.Platform;
using CP6.Tests.Fin;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private const string FiscalPeriodMenu = "fin-period";
    private const int FiscalFixtureYear = 2026;

    [TenantManagementPostgresTheory]
    [InlineData(null, "CALENDAR_GAP")]
    [InlineData(PeriodStatus.Closing, "E-FIN-112")]
    [InlineData(PeriodStatus.Closed, "E-FIN-112")]
    [InlineData(PeriodStatus.YearClosed, "E-FIN-404")]
    public async Task WP1168_ordinary_post_rejects_unavailable_period(PeriodStatus? status, string expectedCode)
    {
        await using var h = await Seed();
        var date = new DateTime(FiscalFixtureYear, 6, 15);
        if (status is PeriodStatus periodStatus)
            await SimulatedFiscalCalendar.PrepareAsync(h.Db, date, status: periodStatus);

        var gl = new GlAccountService(h.Db);
        await gl.ImportTemplateAsync(FinCoaTemplate.CnGaap, "模拟科目");
        var cash = (await gl.GetByCodeAsync("1001"))!.Id;
        var bank = (await gl.GetByCodeAsync("1002"))!.Id;
        var journal = new JournalEntryService(h.Db, new FiscalPeriodService(h.Db, 1), new FinSequenceService(h.Db));
        var voucher = new JournalEntry
        {
            Id = Guid.NewGuid(), VoucherDate = date, Source = VoucherSource.Inventory, SourceDocNo = "模拟期间门拒绝",
            Lines = { new() { AccountId = cash, Debit = 10m }, new() { AccountId = bank, Credit = 10m } },
        };

        var result = await journal.AutoPostAsync(voucher);

        Assert.False(result.Ok);
        Assert.Equal(expectedCode, result.Code);
        Assert.False(await h.Db.JournalEntries.AnyAsync(row => row.Id == voucher.Id));
        var statuses = await h.Db.FiscalPeriods.AsNoTracking().Select(row => row.Status).ToListAsync();
        if (status is PeriodStatus originalStatus)
            Assert.Equal(originalStatus, Assert.Single(statuses));
        else
            Assert.Empty(statuses);
    }

    [TenantManagementPostgresTheory]
    [InlineData(false, "invoice-post", 1)]
    [InlineData(false, "payment-pay", 1)]
    [InlineData(true, "invoice-post", 2)]
    [InlineData(true, "invoice-credit", 2)]
    [InlineData(true, "receipt-receive", 1)]
    public async Task WP1108_receivable_and_payable_writes_use_the_approved_period_without_inserting(
        bool receivable, string operation, int journalCount)
    {
        await using var h = await Seed();
        (string Path, string Menu, string Action, object? Body) request;
        if (receivable)
        {
            var command = ArCommand(operation, await SeedAr(h, operation));
            request = (command.Path, command.Menu, command.Action, command.Body);
        }
        else
        {
            var command = ApCommand(operation, await SeedAp(h, operation));
            request = (command.Path, command.Menu, command.Action, command.Body);
        }
        await GrantLegacyAuthorityAction(h, request.Menu, request.Action);
        await using var observer = new NpgsqlConnection(h.Db.Database.GetConnectionString());
        await observer.OpenAsync();
        var before = await Read();
        var original = Assert.Single(before.Rows("periods"));

        await using var host = await StartFiscalApiAsync(h);
        var actor = await Login(host, h);
        using var response = await host.Send(OperationsRequest(actor, HttpMethod.Post, request.Path, request.Body));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await OperationsFailure(response));
        var after = await Read();
        Assert.Equal(original.GetRawText(), Assert.Single(after.Rows("periods")).GetRawText());
        var added = after.Rows("journals").Where(row => !before.Rows("journals").Any(prior => AssetId(prior) == AssetId(row))).ToArray();
        Assert.Equal(journalCount, added.Length);
        Assert.All(added, row =>
        {
            Assert.Equal(AssetId(original), AssetId(row, "PeriodId"));
            Assert.Equal((int)JournalStatus.Posted, AssetInt(row, "Status"));
            var lines = after.Rows("lines").Where(line => AssetId(line, "EntryId") == AssetId(row)).ToArray();
            Assert.NotEmpty(lines);
            Assert.Equal(lines.Sum(line => AssetDecimal(line, "Debit")), lines.Sum(line => AssetDecimal(line, "Credit")));
        });

        Task<AssetRows> Read() => receivable ? ReadAr(observer, h.Tenant) : ReadAp(observer, h.Tenant);
    }

    [TenantManagementPostgresTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WP1108_month_close_and_ordinary_gl_serialize_at_the_same_period(bool writerFirst)
    {
        await using var h = await Seed();
        var period = await SeedFiscalMonthAsync(h);
        var gl = new GlAccountService(h.Db);
        var cash = (await gl.GetByCodeAsync("1001"))!.Id;
        var bank = (await gl.GetByCodeAsync("1002"))!.Id;
        await using var other = server.ContextForDatabase(TenantManagementPostgresFixture.Database,
            new TenantContext { CurrentTenantId = h.Tenant });
        await using var observer = new NpgsqlConnection(h.Db.Database.GetConnectionString());
        await observer.OpenAsync();

        var voucher = new JournalEntry
        {
            Id = Guid.NewGuid(), VoucherDate = new DateTime(FiscalFixtureYear, 6, 15),
            Source = VoucherSource.Inventory, SourceDocNo = "模拟期间竞争",
            Lines = { new() { AccountId = cash, Debit = 10m }, new() { AccountId = bank, Credit = 10m } },
        };
        await using var transaction = await h.Db.Database.BeginTransactionAsync();
        var first = writerFirst ? await Post(h.Db) : await Close(h.Db);
        Assert.True(first.Ok, first.Code);
        var second = writerFirst ? Close(other) : Post(other);
        var blocker = ((NpgsqlConnection)h.Db.Database.GetDbConnection()).ProcessID;
        await WaitForFence(observer, blocker, writerFirst ? "%FOR UPDATE%" : "%FOR SHARE%", null, second);
        Assert.False(second.IsCompleted);
        await transaction.CommitAsync();
        var result = await second;
        Assert.Equal(writerFirst, result.Ok);
        if (!writerFirst) Assert.Equal("E-FIN-112", result.Code);
        Assert.Equal(writerFirst, await other.JournalEntries.AnyAsync(row => row.Id == voucher.Id));
        Assert.Equal(PeriodStatus.Closed, await other.FiscalPeriods.Where(row => row.Id == period).Select(row => row.Status).SingleAsync());

        Task<FinResult> Close(CP6.Core.EFDbContext.CP6Context db) =>
            new PeriodCloseService(db, new FiscalPeriodService(db, 1), new TrialBalanceService(db)).CloseAsync(period, "验收用户");
        Task<FinResult> Post(CP6.Core.EFDbContext.CP6Context db) =>
            new JournalEntryService(db, new FiscalPeriodService(db, 1), new FinSequenceService(db)).AutoPostAsync(voucher);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1108_first_period_requires_an_exact_approved_opening_fact()
    {
        await using var h = await Seed();
        var db = h.Db;
        var first = await SimulatedFiscalCalendar.PrepareAsync(db, new DateTime(FiscalFixtureYear, 1, 1));
        var gapped = await SimulatedFiscalCalendar.PrepareAsync(db, new DateTime(FiscalFixtureYear, 3, 1));
        var close = new PeriodCloseService(db, new FiscalPeriodService(db, 1), new TrialBalanceService(db));
        Assert.Equal("CALENDAR_GAP", (await close.PreCloseCheckAsync(first.Id)).Code);

        // 隔离模拟批准原件，按 Main Owner 原日志合同登记准确租户、日历、期间及期初引用。
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            var opening = new FiscalCalendarOpeningV1.Approval(h.Tenant, Guid.NewGuid(), first.Id,
                DateOnly.FromDateTime(first.PeriodStart), Guid.NewGuid());
            await new MainOwnerOperationJournalV1(db).Store(FiscalCalendarOpeningV1.Owner, FiscalCalendarOpeningV1.Contract,
                first.Id, h.User, MainOwnerOperationJournalV1.Encode(opening), opening, [first.Id, opening.OpeningFactId],
                new { Evidence = "隔离模拟期初" }, default);
            await transaction.CommitAsync();
        }

        Assert.True((await close.PreCloseCheckAsync(first.Id)).Ok);
        Assert.Equal("CALENDAR_GAP", (await close.PreCloseCheckAsync(gapped.Id)).Code);
    }

    [TenantManagementPostgresTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WP1108_year_end_holds_the_period_lock_until_outer_commit(bool reopen)
    {
        await using var h = await Seed();
        var fixture = await SeedFiscalYearAsync(h, yearClosed: reopen);
        var fiscal = new FiscalPeriodService(h.Db, 1);
        var year = new PeriodCloseService(h.Db, fiscal, new TrialBalanceService(h.Db),
            journal: new JournalEntryService(h.Db, fiscal, new FinSequenceService(h.Db)));
        var database = TenantManagementPostgresFixture.Database;
        await using var other = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = h.Tenant });
        await using var observer = new NpgsqlConnection(h.Db.Database.GetConnectionString());
        await observer.OpenAsync();
        var otherJournal = new JournalEntryService(other, new FiscalPeriodService(other, 1), new FinSequenceService(other));
        var attempted = new JournalEntry
        {
            Id = Guid.NewGuid(), Source = VoucherSource.Carryover, SourceDocNo = "YC-2026-FAKE",
            VoucherDate = new DateTime(FiscalFixtureYear, 12, 31),
            Lines = { new() { AccountId = fixture.Expense, Debit = 10m }, new() { AccountId = fixture.Revenue, Credit = 10m } },
        };

        await using var transaction = await h.Db.Database.BeginTransactionAsync();
        var finished = reopen ? await year.ReopenYearAsync(FiscalFixtureYear, "验收用户")
            : await year.YearCloseAsync(FiscalFixtureYear, "验收用户");
        Assert.True(finished.Ok, finished.Code);
        var writer = otherJournal.AutoPostAsync(attempted);
        var blocker = ((NpgsqlConnection)h.Db.Database.GetDbConnection()).ProcessID;
        var waiting = await WaitForFence(observer, blocker, "%FOR SHARE%", null, writer);
        Assert.NotEqual(blocker, waiting.Backend);
        Assert.False(writer.IsCompleted);
        await transaction.CommitAsync();
        Assert.Equal(reopen ? "E-FIN-112" : "E-FIN-404", (await writer).Code);
        Assert.False(await other.JournalEntries.AnyAsync(row => row.Id == attempted.Id));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1108_closing_denies_ordinary_and_unregistered_close_effects()
    {
        await using var h = await Seed();
        var period = await SimulatedFiscalCalendar.PrepareAsync(h.Db, new DateTime(FiscalFixtureYear, 6, 1), status: PeriodStatus.Closing);
        var gl = new GlAccountService(h.Db);
        await gl.ImportTemplateAsync(FinCoaTemplate.CnGaap, "fixture");
        var cash = (await gl.GetByCodeAsync("1001"))!.Id;
        var bank = (await gl.GetByCodeAsync("1002"))!.Id;
        var fiscal = new FiscalPeriodService(h.Db, 1);
        var journal = new JournalEntryService(h.Db, fiscal, new FinSequenceService(h.Db));
        var close = new PeriodCloseService(h.Db, fiscal, new TrialBalanceService(h.Db), journal: journal);
        var attempted = new JournalEntry
        {
            Id = Guid.NewGuid(), VoucherDate = period.PeriodEnd, Source = VoucherSource.FxReval, SourceDocNo = "FXREVAL-202606",
            Lines = { new() { AccountId = cash, Debit = 10m }, new() { AccountId = bank, Credit = 10m } },
        };
        Assert.Equal("E-FIN-112", (await journal.AutoPostAsync(attempted)).Code);
        await using var transaction = await h.Db.Database.BeginTransactionAsync();
        var unregistered = new PeriodCloseService.AdmittedJournalEffect(close, period, attempted,
            FiscalPeriodWriteGateV1.Purpose.CloseFxOriginal, transaction);
        Assert.Equal("E-FIN-112", (await journal.AutoPostAdmittedAsync(attempted, unregistered)).Code);
        Assert.False(await h.Db.JournalEntries.AnyAsync(row => row.Id == attempted.Id));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1108_lost_commit_acknowledgement_recovers_the_same_period_original()
    {
        var fault = new CommitFault();
        var commandHook = new CommandHook();
        await using var h = await Seed(fault, commandHook);
        await GrantLegacyAuthorityAction(h, FiscalPeriodMenu, "close");
        await GrantLegacyAuthorityAction(h, FiscalPeriodMenu, "reopen");
        var period = await SeedFiscalMonthAsync(h);
        DataScopeRegistry.Register(FiscalPeriodMenu, "会计期间", [5], 5);
        var http = new HttpContextAccessor { HttpContext = h.Http };
        var permission = new CurrentPermissionContext(http, new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())),
            h.Db, new PermissionAggregator(h.Db));
        var authority = new IamAdministrationV1(h.Db, permission, new EphemeralDataProtectionProvider());
        var operations = new FiscalPeriodOperationV1(h.Db, new FiscalPeriodReadGateV1(h.Db, permission), permission);
        var fiscal = new FiscalPeriodService(h.Db, 1);
        var close = new PeriodCloseService(h.Db, fiscal, new TrialBalanceService(h.Db));
        var command = Guid.NewGuid();
        var calls = 0;
        var aborts = 0;
        commandHook.Before = dbCommand =>
        {
            if (dbCommand.CommandText.TrimStart().StartsWith("UPDATE", StringComparison.Ordinal)
                && dbCommand.CommandText.Contains("\"Fin_FiscalPeriod\"", StringComparison.Ordinal) && aborts == 0)
            {
                aborts++;
                throw new PostgresException("隔离模拟序列化冲突", "ERROR", "ERROR", "40001");
            }
            return Task.CompletedTask;
        };

        fault.Armed = true;
        var unknown = await Assert.ThrowsAsync<IamAdministrationExceptionV1>(Write);
        Assert.Equal("IAM_OPERATION_UNKNOWN", unknown.Message);
        Assert.Equal(1, aborts);
        Assert.Equal(2, calls);
        Assert.False(fault.Armed);

        var original = await operations.FindAsync(period, command, default);
        Assert.Equal(new FiscalPeriodOperationV1.Result(command, period, "close", PeriodStatus.Closed), original);
        Assert.Equal(original, (await Write()).Original);
        Assert.Equal(2, calls);
        Assert.True((await close.ReopenAsync(period, "验收用户")).Ok);
        Assert.Equal(original, await operations.FindAsync(period, command, default));
        Assert.Null(await operations.FindAsync(period, Guid.NewGuid(), default));

        Task<(FinResult Status, FiscalPeriodOperationV1.Result? Original)> Write() =>
            authority.ExecuteWithKnownAbortAsync("fin-period:close", _ => Task.FromResult(h.User),
                (_, ct) => operations.ApplyAsync(period, command, "close", async () =>
                {
                    calls++;
                    return await close.CloseAsync(period, "验收用户");
                }, ct), default);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1108_period_reads_use_current_grants_and_hide_unreadable_periods()
    {
        await using var h = await Seed();
        await using var other = await Seed();
        await GrantLegacyAuthorityAction(h, FiscalPeriodMenu, "close");
        var period = await SeedFiscalMonthAsync(h, nextApproved: true);
        var outside = await SeedFiscalMonthAsync(other);
        var menu = await h.Db.Sys_Menus.SingleAsync(row => row.MenuKey == FiscalPeriodMenu);
        await using var host = await StartFiscalApiAsync(h);
        var actor = await Login(host, h);
        var missing = Guid.NewGuid();
        var absent = await MissingBody(missing);
        Assert.Equal(absent, await MissingBody(outside));
        Assert.Equal(absent, await MissingBody(outside, detail: true));
        await AssertList(HttpStatusCode.OK, $"api/fin/period?year={FiscalFixtureYear}", period, outside);
        using (var allowed = await Precheck(period))
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);

        try
        {
            menu.Enable = false;
            await h.Db.SaveChangesAsync();
            Assert.Equal(absent, await MissingBody(period));
            Assert.Equal(absent, await MissingBody(period, detail: true));
            await AssertHiddenList();
        }
        finally
        {
            menu.Enable = true;
            await h.Db.SaveChangesAsync();
        }

        h.Db.Sys_RoleActions.Remove(await h.Db.Sys_RoleActions.SingleAsync(row => row.MenuId == menu.MenuId && row.ActionCode == "close"));
        await h.Db.SaveChangesAsync();
        Assert.Equal(absent, await MissingBody(period));
        Assert.Equal(absent, await MissingBody(period, detail: true));
        await AssertHiddenList();

        h.Db.Sys_RoleMenus.Add(new() { MenuId = menu.MenuId, RoleId = 72 });
        await h.Db.SaveChangesAsync();
        await AssertList(HttpStatusCode.OK, $"api/fin/period?year={FiscalFixtureYear}", period, outside);
        Assert.Equal(absent, await MissingBody(period));
        using (var detail = await Send($"api/fin/period/{period:D}"))
            Assert.Equal(HttpStatusCode.OK, detail.StatusCode);

        // 模拟历史遗留的窄范围记录。期间门只接受租户全量，不能按制单人退化放行。
        h.Db.Sys_RoleDataScopes.Add(new() { RoleId = 72, ResourceKey = FiscalPeriodMenu, ScopeType = 1 });
        await h.Db.SaveChangesAsync();
        await GrantLegacyAuthorityAction(h, FiscalPeriodMenu, "close");
        Assert.Equal(absent, await MissingBody(period));
        await AssertHiddenList();

        Task<HttpResponseMessage> Precheck(Guid id) => Send($"api/fin/period/{id:D}/pre-close-check");
        Task<HttpResponseMessage> Send(string path) => host.Send(OperationsRequest(actor, HttpMethod.Get, path));

        async Task<byte[]> MissingBody(Guid id, bool detail = false)
        {
            using var response = detail ? await Send($"api/fin/period/{id:D}") : await Precheck(id);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            return await response.Content.ReadAsByteArrayAsync();
        }

        async Task AssertHiddenList()
        {
            using var response = await Send($"api/fin/period?year={FiscalFixtureYear}");
            using var empty = await Send("api/fin/period?year=1900");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(await empty.Content.ReadAsByteArrayAsync(), await response.Content.ReadAsByteArrayAsync());
            Assert.Empty((await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data").EnumerateArray());
        }

        async Task AssertList(HttpStatusCode expected, string path, Guid included, Guid excluded)
        {
            using var response = await Send(path);
            Assert.Equal(expected, response.StatusCode);
            var data = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("data");
            var ids = data.EnumerateArray().Select(row => row.GetProperty("id").GetGuid()).ToArray();
            Assert.Contains(included, ids);
            Assert.DoesNotContain(excluded, ids);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1108_original_http_uses_the_ordinary_read_gate_and_hides_missing_keys()
    {
        await using var h = await Seed();
        await GrantLegacyAuthorityAction(h, FiscalPeriodMenu, "close");
        var period = await SeedFiscalMonthAsync(h, nextApproved: true);
        await using var host = await StartFiscalApiAsync(h);
        var actor = await Login(host, h);
        var command = Guid.NewGuid();
        var path = $"api/fin/period/{period:D}/operations";
        using var request = OperationsRequest(actor, HttpMethod.Post, FiscalPeriodRoute("close", period));
        request.Headers.Add("Idempotency-Key", command.ToString("D"));
        using var committed = await host.Send(request);
        Assert.True(committed.StatusCode == HttpStatusCode.OK, await OperationsFailure(committed));
        var bytes = await committed.Content.ReadAsByteArrayAsync();
        using var replay = OperationsRequest(actor, HttpMethod.Post, FiscalPeriodRoute("close", period));
        replay.Headers.Add("Idempotency-Key", command.ToString("D").ToUpperInvariant());
        using (var repeated = await host.Send(replay))
        {
            Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
            Assert.Equal(bytes, await repeated.Content.ReadAsByteArrayAsync());
        }

        var menu = await h.Db.Sys_Menus.AsNoTracking().SingleAsync(row => row.MenuKey == FiscalPeriodMenu);
        h.Db.Sys_RoleMenus.Add(new() { MenuId = menu.MenuId, RoleId = 72 });
        await h.Db.Sys_RoleActions.Where(row => row.MenuId == menu.MenuId && row.ActionCode == "close").ExecuteDeleteAsync();
        await h.Db.SaveChangesAsync();
        using (var recovered = await Get(command))
        {
            Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
            Assert.Equal(bytes, await recovered.Content.ReadAsByteArrayAsync());
        }

        using var missing = await Get(Guid.NewGuid());
        await h.Db.Sys_RoleMenus.Where(row => row.MenuId == menu.MenuId && row.RoleId == 72).ExecuteDeleteAsync();
        using var hidden = await Get(command);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(missing.StatusCode, hidden.StatusCode);
        Assert.Equal(await missing.Content.ReadAsByteArrayAsync(), await hidden.Content.ReadAsByteArrayAsync());

        Task<HttpResponseMessage> Get(Guid key) => host.Send(OperationsRequest(actor, HttpMethod.Get, $"{path}/{key:D}"));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1108_month_close_with_missing_next_period_does_not_create_or_open_it()
    {
        await using var h = await Seed();
        await GrantLegacyAuthorityAction(h, FiscalPeriodMenu, "close");
        var period = await SeedFiscalMonthAsync(h);
        var before = await FiscalPeriodWritesAsync(h);
        await using var host = await StartFiscalApiAsync(h);
        var actor = await Login(host, h);
        using var response = await host.Send(OperationsRequest(actor, HttpMethod.Post, FiscalPeriodRoute("close", period)));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("NEXT_PERIOD_UNPROVEN", (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString());
        Assert.Equal(before, await FiscalPeriodWritesAsync(h));
        Assert.False(await h.Db.FiscalPeriods.AnyAsync(row => row.Year == FiscalFixtureYear && row.Month == 7));
    }

    [TenantManagementPostgresTheory]
    [InlineData("close", true)]
    [InlineData("close", false)]
    [InlineData("reopen", true)]
    [InlineData("reopen", false)]
    [InlineData("year-close", true)]
    [InlineData("year-close", false)]
    [InlineData("reopen-year", true)]
    [InlineData("reopen-year", false)]
    public async Task PGT017_fiscal_period_write_and_pause_share_commit_order(string action, bool pauseFirst)
    {
        await using var h = await Seed();
        await using var admin = await TenantManagementSeed();
        await GrantLegacyAuthorityAction(h, FiscalPeriodMenu, action);
        var period = action switch
        {
            "close" => await SeedFiscalMonthAsync(h, nextApproved: true),
            "reopen" => await SeedFiscalMonthAsync(h, closed: true),
            _ => (await SeedFiscalYearAsync(h, yearClosed: action == "reopen-year")).LastPeriod
        };
        var connection = h.Db.Database.GetConnectionString()!;
        await using var host = await StartFiscalApiAsync(h);
        var actor = await Login(host, h);
        var manager = await Login(host, admin);
        using var read = await host.Send(OperationsRequest(manager, HttpMethod.Get, ManagementPath(h.Tenant)));
        var active = await NumberHttpData<TenantManagementSnapshotV1>(read);
        var suspend = new TenantManagementCommandV1("fiscal-period-pause", active.Revision, "suspend", null);
        var before = await FiscalPeriodWritesAsync(h);
        var authorityBefore = await ReadPauseAuthority(h, admin.User);

        await using var barrier = new NpgsqlConnection(connection);
        await using var observer = new NpgsqlConnection(connection);
        await barrier.OpenAsync();
        await observer.OpenAsync();
        Task<HttpResponseMessage> pause;
        Task<HttpResponseMessage> write;
        FenceWait first;
        FenceWait second;
        await using (var hold = await barrier.BeginTransactionAsync())
        {
            using var lockTable = new NpgsqlCommand(pauseFirst
                ? """LOCK TABLE public."Sys_Tenants" IN SHARE MODE"""
                : """LOCK TABLE public."Fin_FiscalPeriod" IN SHARE MODE""", barrier, hold);
            await lockTable.ExecuteNonQueryAsync();
            if (pauseFirst)
            {
                pause = Pause();
                first = await WaitForFence(observer, barrier.ProcessID, "%UPDATE%Sys_Tenants%", null, pause);
                write = Write();
                second = await WaitForFence(observer, first.Backend, "%cp6_authentication_v1.acquire()%", null, write);
                if (action == "close")
                {
                    using var precheck = await host.Send(OperationsRequest(actor, HttpMethod.Get,
                        $"api/fin/period/{period:D}/pre-close-check"));
                    Assert.True(precheck.StatusCode == HttpStatusCode.OK, await OperationsFailure(precheck));
                }
            }
            else
            {
                write = Write();
                // 月结使用预建的下期，观察本期控制状态更新与暂停提交的顺序。
                first = await WaitForFence(observer, barrier.ProcessID, "%UPDATE%Fin_FiscalPeriod%", null, write);
                pause = Pause();
                second = await WaitForFence(observer, first.Backend, "%cp6_authentication_v1.acquire()%", null, pause);
            }
            Assert.Equal(before, await FiscalPeriodWritesAsync(h));
            Assert.Equal(authorityBefore, await ReadPauseAuthority(h, admin.User));
            await hold.RollbackAsync();
        }

        using var paused = await pause;
        using var result = await write;
        var receipt = await NumberHttpData<TenantManagementReceiptV1>(paused);
        CheckPause(authorityBefore, await ReadPauseAuthority(h, admin.User), receipt, suspend);
        Assert.True(result.StatusCode == (pauseFirst ? HttpStatusCode.Unauthorized : HttpStatusCode.OK),
            await OperationsFailure(result));
        if (pauseFirst)
        {
            Assert.Equal(before, await FiscalPeriodWritesAsync(h));
            var reactivate = new TenantManagementCommandV1("fiscal-period-resume", receipt.Snapshot.Revision, "reactivate", null);
            using var resumed = await host.Send(OperationsRequest(manager, HttpMethod.Post, ManagementPath(h.Tenant, "/commands"), reactivate));
            Assert.True(resumed.StatusCode == HttpStatusCode.OK, await OperationsFailure(resumed));
            actor = await Login(host, h);
            using var current = await Write();
            Assert.True(current.StatusCode == HttpStatusCode.OK, await OperationsFailure(current));
        }
        else
        {
            var committed = await FiscalPeriodWritesAsync(h);
            using var stale = await Write();
            Assert.Equal(HttpStatusCode.Unauthorized, stale.StatusCode);
            Assert.Equal(committed, await FiscalPeriodWritesAsync(h));
        }

        Assert.NotEqual(before, await FiscalPeriodWritesAsync(h));
        await AssertFiscalPeriodEffectAsync(h, action, period);
        output.WriteLine(JsonSerializer.Serialize(new { Action = action, PauseFirst = pauseFirst,
            FirstWait = first, RootWait = second, Status = (int)result.StatusCode }));

        Task<HttpResponseMessage> Write() => host.Send(OperationsRequest(actor, HttpMethod.Post, FiscalPeriodRoute(action, period)));
        Task<HttpResponseMessage> Pause() => host.Send(OperationsRequest(manager, HttpMethod.Post,
            ManagementPath(h.Tenant, "/commands"), suspend));
    }

    [TenantManagementPostgresTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PGT017_fiscal_period_year_close_and_role_revocation_share_commit_order(bool revokeFirst)
    {
        await using var h = await Seed();
        await SeedFenceAdministrator(h);
        await GrantLegacyAuthorityAction(h, FiscalPeriodMenu, "year-close");
        var fixture = await SeedFiscalYearAsync(h);
        var connection = h.Db.Database.GetConnectionString()!;
        await using var host = await StartFiscalApiAsync(h);
        var actor = await Login(host, h);
        var manager = await Login(host, "fence-manager", "Fence1!Password", h.Tenant.ToString("N"));
        var revoke = await RevokeActions(host, manager, "year-close");
        var before = await FiscalPeriodWritesAsync(h);
        var authorityBefore = await ReadPolicyWrites(h, revoke.OperationId);

        await using var barrier = new NpgsqlConnection(connection);
        await using var observer = new NpgsqlConnection(connection);
        await barrier.OpenAsync();
        await observer.OpenAsync();
        Task<HttpResponseMessage> change;
        Task<HttpResponseMessage> write;
        FenceWait first;
        FenceWait second;
        await using (var hold = await barrier.BeginTransactionAsync())
        {
            using var lockTable = new NpgsqlCommand(revokeFirst
                ? """LOCK TABLE public."Sys_RoleAction" IN SHARE MODE"""
                : """LOCK TABLE public."Fin_FiscalPeriod" IN SHARE MODE""", barrier, hold);
            await lockTable.ExecuteNonQueryAsync();
            if (revokeFirst)
            {
                change = Revoke();
                first = await WaitForFence(observer, barrier.ProcessID, "%DELETE%Sys_RoleAction%", null, change);
                write = Write();
                second = await WaitForFence(observer, first.Backend, "%cp6_authentication_v1.acquire()%", null, write);
            }
            else
            {
                write = Write();
                first = await WaitForFence(observer, barrier.ProcessID, "%UPDATE%Fin_FiscalPeriod%", null, write);
                change = Revoke();
                second = await WaitForFence(observer, first.Backend, "%cp6_authentication_v1.acquire()%", null, change);
            }
            Assert.Equal(before, await FiscalPeriodWritesAsync(h));
            Assert.Equal(authorityBefore, await ReadPolicyWrites(h, revoke.OperationId));
            await hold.RollbackAsync();
        }

        using var changed = await change;
        Assert.True(changed.StatusCode == HttpStatusCode.OK, await OperationsFailure(changed));
        var policy = await ReadPolicyWrites(h, revoke.OperationId);
        Assert.NotEqual(authorityBefore.RoleRevision, policy.RoleRevision);
        Assert.Equal(authorityBefore.Generation + 1, policy.Generation);
        Assert.Equal(authorityBefore.Snapshot + 1, policy.Snapshot);
        Assert.Equal(authorityBefore.Outbox + 1, policy.Outbox);
        Assert.Equal(1, policy.CurrentOutbox);
        Assert.Equal(1, policy.Audits);
        Assert.Equal(1, policy.Receipts);
        Assert.DoesNotContain("year-close", policy.Actions);

        using var result = await write;
        if (revokeFirst)
        {
            Assert.Equal(HttpStatusCode.Forbidden, result.StatusCode);
            Assert.Equal(before, await FiscalPeriodWritesAsync(h));
            await GrantLegacyAuthorityAction(h, FiscalPeriodMenu, "year-close");
            using var restored = await Write();
            Assert.True(restored.StatusCode == HttpStatusCode.OK, await OperationsFailure(restored));
        }
        else
        {
            Assert.True(result.StatusCode == HttpStatusCode.OK, await OperationsFailure(result));
            var committed = await FiscalPeriodWritesAsync(h);
            using var stale = await Write();
            Assert.Equal(HttpStatusCode.Forbidden, stale.StatusCode);
            Assert.Equal(committed, await FiscalPeriodWritesAsync(h));
        }
        await AssertFiscalPeriodEffectAsync(h, "year-close", fixture.LastPeriod);
        output.WriteLine(JsonSerializer.Serialize(new { RevokeFirst = revokeFirst,
            FirstWait = first, RootWait = second, Status = (int)result.StatusCode }));

        Task<HttpResponseMessage> Write() => host.Send(OperationsRequest(actor, HttpMethod.Post, FiscalPeriodRoute("year-close")));
        Task<HttpResponseMessage> Revoke() => host.Send(OperationsRequest(manager, HttpMethod.Put, PolicyWritePath, revoke));
    }

    [TenantManagementPostgresTheory]
    [InlineData("close", "E-FIN-112")]
    [InlineData("year-close", "E-FIN-104")]
    public async Task PGT017_fiscal_period_rejection_rolls_back_the_full_write_set(string action, string code)
    {
        await using var h = await Seed();
        await GrantLegacyAuthorityAction(h, FiscalPeriodMenu, action);
        var monthly = action == "close";
        var period = monthly
            ? await SeedFiscalMonthAsync(h, nextClosed: true)
            : (await SeedFiscalYearAsync(h, retainedLeaf: false)).LastPeriod;
        var before = await FiscalPeriodWritesAsync(h);
        await using var host = await StartFiscalApiAsync(h);
        var actor = await Login(host, h);
        using var rejected = await Write();
        Assert.True(rejected.StatusCode == HttpStatusCode.BadRequest, await OperationsFailure(rejected));
        var reply = await rejected.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(code, reply.GetProperty("message").GetString());
        if (!monthly)
            Assert.Equal("3104", reply.GetProperty("args")[0].GetString());
        Assert.Equal(before, await FiscalPeriodWritesAsync(h));

        if (monthly)
            Assert.Equal(1, await h.Db.FiscalPeriods.Where(p => p.Year == FiscalFixtureYear && p.Month == 7)
                .ExecuteUpdateAsync(set => set.SetProperty(p => p.Status, PeriodStatus.Open)));
        else
            Assert.Equal(1, await h.Db.GlAccounts.Where(a => a.Role == "RETAINED_EARNINGS")
                .ExecuteUpdateAsync(set => set.SetProperty(a => a.IsLeaf, true)));
        using var allowed = await Write();
        Assert.True(allowed.StatusCode == HttpStatusCode.OK, await OperationsFailure(allowed));
        await AssertFiscalPeriodEffectAsync(h, action, period);
        var scope = monthly ? "2026-06" : "2026-12";
        Assert.Equal(2, await h.Db.FinSequences.Where(s => s.SeqKey == "GL" && s.SeqDate == scope)
            .Select(s => s.CurrentValue).SingleAsync());

        Task<HttpResponseMessage> Write() => host.Send(OperationsRequest(actor, HttpMethod.Post, FiscalPeriodRoute(action, period)));
    }

    [CurrentPermissionPostgresFact]
    public async Task PGT017_fiscal_period_year_close_completes_a_previously_committed_v1()
    {
        await using var h = await Seed();
        await GrantLegacyAuthorityAction(h, FiscalPeriodMenu, "year-close");
        var fixture = await SeedFiscalYearAsync(h, historicalV1: true);
        var original = Assert.Single(await FiscalCarryoversAsync(h));
        Assert.Equal("YC-2026", original.SourceDocNo);

        await using var host = await StartFiscalApiAsync(h);
        var actor = await Login(host, h);
        using var response = await host.Send(OperationsRequest(actor, HttpMethod.Post, FiscalPeriodRoute("year-close")));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await OperationsFailure(response));
        await AssertFiscalPeriodEffectAsync(h, "year-close", fixture.LastPeriod);
        var carryovers = await FiscalCarryoversAsync(h);
        var retained = carryovers.Single(entry => entry.SourceDocNo == "YC-2026");
        Assert.Equal(original.Id, retained.Id);
        Assert.Equal(original.No, retained.No);
        Assert.Equal(original.Status, retained.Status);
        await AssertFiscalBalancesAsync(h, fixture, yearClosed: true);
    }

    [CurrentPermissionPostgresFact]
    public async Task PGT017_fiscal_period_reclose_preserves_posted_history_and_recovers_balances()
    {
        await using var h = await Seed();
        await GrantLegacyAuthorityAction(h, FiscalPeriodMenu, "year-close");
        await GrantLegacyAuthorityAction(h, FiscalPeriodMenu, "reopen-year");
        var fixture = await SeedFiscalYearAsync(h);
        await using var host = await StartFiscalApiAsync(h);
        var actor = await Login(host, h);

        await Run("year-close", yearClosed: true);
        var original = await FiscalCarryoversAsync(h);
        Assert.Equal(new[] { "YC-2026", "YC-2026-RE" }, original.Select(row => row.SourceDocNo));
        await Run("reopen-year", yearClosed: false);
        await Run("year-close", yearClosed: true);
        await Run("reopen-year", yearClosed: false);

        var history = await FiscalCarryoversAsync(h);
        Assert.Equal(6, history.Count);
        Assert.Equal(6, history.Select(row => row.SourceDocNo).Distinct().Count());
        Assert.All(history, row => Assert.Equal(JournalStatus.Posted, row.Status));
        Assert.Contains(history, row => row.SourceDocNo == "YC-2026-REOPEN");
        foreach (var row in original)
            Assert.Contains(history, current => current.Id == row.Id && current.No == row.No && current.SourceDocNo == row.SourceDocNo);

        async Task Run(string action, bool yearClosed)
        {
            using var response = await host.Send(OperationsRequest(actor, HttpMethod.Post, FiscalPeriodRoute(action)));
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{action}: {await OperationsFailure(response)}");
            await AssertFiscalBalancesAsync(h, fixture, yearClosed);
        }
    }

    private static async Task<Guid> SeedFiscalMonthAsync(Harness h, bool closed = false, bool nextClosed = false, bool nextApproved = false)
    {
        var db = h.Db;
        var gl = new GlAccountService(db);
        await gl.ImportTemplateAsync(FinCoaTemplate.CnGaap, "fixture");
        await SimulatedFiscalCalendar.PrepareAsync(db, new DateTime(FiscalFixtureYear, 5, 1), status: PeriodStatus.Closed);
        var june = await SimulatedFiscalCalendar.PrepareAsync(db, new DateTime(FiscalFixtureYear, 6, 1));
        if (closed)
        {
            june.Status = PeriodStatus.Closed;
            june.ClosedBy = "fixture";
            june.ClosedAt = new DateTime(FiscalFixtureYear, 6, 30);
        }
        if (nextClosed || nextApproved)
            await SimulatedFiscalCalendar.PrepareAsync(db, new DateTime(FiscalFixtureYear, 7, 1),
                status: nextClosed ? PeriodStatus.Closed : PeriodStatus.Open);
        var category = new AssetCategory
        {
            Id = Guid.NewGuid(), Code = "MC", Name = "Fixture machinery", DefaultMethod = DepreciationMethod.StraightLine,
            DefaultUsefulLifeMonths = 12, AssetAccountId = (await gl.GetByCodeAsync("1601"))!.Id,
            AccumDeprecAccountId = (await gl.GetByCodeAsync("1602"))!.Id, DeprecExpenseAccountId = (await gl.GetByCodeAsync("5101.01"))!.Id
        };
        db.AssetCategories.Add(category);
        db.AssetCards.Add(new()
        {
            AssetNo = "FA-PERIOD", Name = "Fixture asset", CategoryId = category.Id, OriginalValue = 12000m,
            Method = DepreciationMethod.StraightLine, UsefulLifeMonths = 12,
            AcquisitionDate = new DateTime(FiscalFixtureYear, 4, 15), DepreciationStartPeriod = "2026-05", Status = AssetStatus.InUse
        });
        db.FxRates.Add(new FxRate { CurrencyCd = "USD", RateDate = new DateTime(FiscalFixtureYear, 6, 1), Rate = 6.6m });
        db.ApInvoices.Add(new()
        {
            No = "AP-PERIOD", SupplierId = "SUP1", InvoiceDate = new DateTime(FiscalFixtureYear, 6, 10),
            DueDate = new DateTime(FiscalFixtureYear, 7, 10), CurrencyCd = "USD", FxRate = 7m,
            GrossAmount = 5000m, Status = ApInvoiceStatus.Posted
        });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return june.Id;
    }

    private sealed record FiscalYearFixture(Guid LastPeriod, Guid Revenue, Guid Expense, Guid Profit, Guid Retained);

    private static async Task<FiscalYearFixture> SeedFiscalYearAsync(Harness h, bool yearClosed = false,
        bool retainedLeaf = true, bool historicalV1 = false)
    {
        var db = h.Db;
        var gl = new GlAccountService(db);
        await gl.ImportTemplateAsync(FinCoaTemplate.CnGaap, "fixture");
        var bank = (await gl.GetByCodeAsync("1002"))!.Id;
        var revenue = (await gl.GetByCodeAsync("4001"))!.Id;
        var expense = (await gl.GetByCodeAsync("5001"))!.Id;
        var profit = (await gl.GetByCodeAsync("3103"))!.Id;
        var retained = (await gl.GetByCodeAsync("3104"))!;
        retained.IsLeaf = retainedLeaf;
        await db.SaveChangesAsync();

        var periods = new FiscalPeriodService(db, 1);
        var journal = new JournalEntryService(db, periods, new FinSequenceService(db));
        var months = new List<FiscalPeriod>(12);
        for (var month = 1; month <= 12; month++)
            months.Add(await SimulatedFiscalCalendar.PrepareAsync(db, new DateTime(FiscalFixtureYear, month, 1)));
        await Post(1, "PERIOD-REVENUE", VoucherSource.Inventory,
            new() { AccountId = bank, Debit = 1000m }, new() { AccountId = revenue, Credit = 1000m });
        await Post(2, "PERIOD-EXPENSE", VoucherSource.Inventory,
            new() { AccountId = expense, Debit = 600m }, new() { AccountId = bank, Credit = 600m });
        if (historicalV1)
            await Post(12, "YC-2026", VoucherSource.Carryover, new() { AccountId = revenue, Debit = 1000m },
                new() { AccountId = expense, Credit = 600m }, new() { AccountId = profit, Credit = 400m });

        foreach (var row in months)
            row.Status = PeriodStatus.Closed;
        await db.SaveChangesAsync();
        if (yearClosed)
        {
            var result = await new PeriodCloseService(db, periods, new TrialBalanceService(db), journal: journal)
                .YearCloseAsync(FiscalFixtureYear, "fixture");
            Assert.True(result.Ok, result.Code);
        }
        db.ChangeTracker.Clear();
        return new(months[^1].Id, revenue, expense, profit, retained.Id);

        async Task Post(int month, string sourceNo, VoucherSource source, params JournalLine[] lines)
        {
            var date = new DateTime(FiscalFixtureYear, month, 15);
            var result = await journal.AutoPostAsync(new()
            {
                VoucherDate = date, Source = source, SourceDocNo = sourceNo, Description = "Fixture voucher", Lines = lines.ToList()
            });
            Assert.True(result.Ok, result.Code);
        }
    }

    private static Task<AuthenticationApiProcess> StartFiscalApiAsync(Harness h) =>
        AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, IamUserAssignmentsPostgreSqlTests.IdentityEnvironment(h.Tenant));

    private static string FiscalPeriodRoute(string action, Guid period = default) =>
        action is "close" or "reopen" ? $"api/fin/period/{period:D}/{action}" : $"api/fin/period/{action}/{FiscalFixtureYear}";

    private static Task<List<JournalEntry>> FiscalCarryoversAsync(Harness h) => h.Db.JournalEntries.AsNoTracking()
        .Where(e => e.Source == VoucherSource.Carryover).OrderBy(e => e.No).ToListAsync();

    private static async Task AssertFiscalPeriodEffectAsync(Harness h, string action, Guid period)
    {
        var db = h.Db;
        if (action is "close" or "reopen")
        {
            var month = await db.FiscalPeriods.AsNoTracking().SingleAsync(p => p.Id == period);
            if (action == "reopen")
            {
                Assert.Equal(PeriodStatus.Open, month.Status);
                Assert.Null(month.ClosedAt);
                Assert.Null(month.ClosedBy);
                return;
            }
            Assert.Equal(PeriodStatus.Closed, month.Status);
            Assert.Equal("price-owner", month.ClosedBy);
            Assert.NotNull(month.ClosedAt);
            Assert.Equal(PeriodStatus.Open, await db.FiscalPeriods.Where(p => p.Year == FiscalFixtureYear && p.Month == 7)
                .Select(p => p.Status).SingleAsync());
            var run = await db.DepreciationRuns.AsNoTracking().SingleAsync();
            Assert.Equal(DepreciationRunStatus.Posted, run.Status);
            Assert.Equal(run.Id, await db.DepreciationEntries.Select(e => e.RunId).SingleAsync());
            Assert.Equal(1000m, await db.AssetCards.Select(c => c.AccumulatedDepreciation).SingleAsync());
            Assert.Equal(2, await db.JournalEntries.CountAsync(e => e.Source == VoucherSource.FxReval && e.Status == JournalStatus.Posted));
            return;
        }

        var year = await db.FiscalPeriods.AsNoTracking().Where(p => p.FiscalYear == FiscalFixtureYear).ToListAsync();
        Assert.Equal(12, year.Count);
        Assert.All(year, row => Assert.Equal(action == "year-close" ? PeriodStatus.YearClosed : PeriodStatus.Closed, row.Status));
        Assert.Equal("price-owner", year.Single(row => row.Id == period).Modifier);
        var carryovers = await FiscalCarryoversAsync(h);
        Assert.Equal(action == "year-close" ? 2 : 3, carryovers.Count);
        Assert.All(carryovers, row => Assert.Equal(JournalStatus.Posted, row.Status));
    }

    private static async Task AssertFiscalBalancesAsync(Harness h, FiscalYearFixture fixture, bool yearClosed)
    {
        var rows = await h.Db.FiscalPeriods.Where(p => p.FiscalYear == FiscalFixtureYear).Select(p => p.Status).ToListAsync();
        Assert.Equal(12, rows.Count);
        Assert.All(rows, status => Assert.Equal(yearClosed ? PeriodStatus.YearClosed : PeriodStatus.Closed, status));
        Assert.Equal(yearClosed ? 0m : -1000m, await Net(fixture.Revenue));
        Assert.Equal(yearClosed ? 0m : 600m, await Net(fixture.Expense));
        Assert.Equal(0m, await Net(fixture.Profit));
        Assert.Equal(yearClosed ? -400m : 0m, await Net(fixture.Retained));

        Task<decimal> Net(Guid account) =>
            (from line in h.Db.JournalLines
             join entry in h.Db.JournalEntries on line.EntryId equals entry.Id
             where entry.Status == JournalStatus.Posted && line.AccountId == account
             select line.Debit - line.Credit).SumAsync();
    }

    private static Task<string> FiscalPeriodWritesAsync(Harness h) => h.Db.Database.SqlQuery<string>($"""
        SELECT jsonb_build_array(
           (SELECT jsonb_agg(to_jsonb(p) ORDER BY p."Id") FROM public."Fin_FiscalPeriod" p WHERE p."TenantId"={h.Tenant}),
           (SELECT jsonb_agg(to_jsonb(s) ORDER BY s."Id") FROM public."Fin_Sequence" s WHERE s."TenantId"={h.Tenant}),
           (SELECT jsonb_agg(to_jsonb(e) ORDER BY e."Id") FROM public."Fin_JournalEntry" e WHERE e."TenantId"={h.Tenant}),
           (SELECT jsonb_agg(to_jsonb(l) ORDER BY l."Id") FROM public."Fin_JournalLine" l WHERE l."TenantId"={h.Tenant}),
           (SELECT jsonb_agg(to_jsonb(r) ORDER BY r."Id") FROM public."Fin_DepreciationRun" r WHERE r."TenantId"={h.Tenant}),
           (SELECT jsonb_agg(to_jsonb(d) ORDER BY d."Id") FROM public."Fin_DepreciationEntry" d WHERE d."TenantId"={h.Tenant}),
           (SELECT jsonb_agg(to_jsonb(a) ORDER BY a."Id") FROM public."Fin_AssetCard" a WHERE a."TenantId"={h.Tenant})
        )::text AS "Value"
        """).SingleAsync();
}
