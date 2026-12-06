using System.Data.Common;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Fin;
using CP6.Tests.Platform;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task PGT017_fiscal_period_R6_bank_only_voucher_locks_its_period_once()
    {
        var locks = new R6PeriodLockCommands();
        await using var h = await Seed(locks);
        var db = h.Db;
        var periodId = await SeedFiscalMonthAsync(h);
        var gl = new GlAccountService(db);
        var bankGl = (await gl.GetByCodeAsync("1002"))!.Id;
        var expense = (await gl.GetByCodeAsync("6003"))!.Id;
        var bankAccount = new BankAccount
        {
            Id = Guid.NewGuid(), Code = "R6-BANK", Name = "模拟银行", GlAccountId = bankGl,
            CurrencyCd = "CNY", IsActive = true,
        };
        db.BankAccounts.Add(bankAccount);
        await db.SaveChangesAsync();
        var fiscal = new FiscalPeriodService(db, 1);
        var sequence = new FinSequenceService(db);
        var statements = new BankStatementService(db, fiscal, sequence, new BankStatementImporter());
        var statement = new BankStatement { BankAccountId = bankAccount.Id, FiscalPeriodId = periodId };
        Assert.True((await statements.CreateAsync(statement, "模拟银行")).Ok);
        var line = new BankStatementLine
        {
            Id = Guid.NewGuid(), StatementId = statement.Id, LineNo = 1, TxnDate = new(2026, 6, 15),
            Direction = BankLineDirection.Withdrawal, Amount = 10m, CurrencyCd = "CNY",
            Source = BankLineSource.Manual, Category = BankLineCategory.BankCharge,
        };
        line.RecomputeSigned();
        db.BankStatementLines.Add(line);
        await db.SaveChangesAsync();
        await GrantLegacyAuthorityAction(h, "fin-bank-reconciliation", "generate-voucher");
        var http = new HttpContextAccessor { HttpContext = h.Http };
        var permission = new CurrentPermissionContext(http,
            new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())), db, new PermissionAggregator(db));
        var authority = new IamAdministrationV1(db, permission, new EphemeralDataProtectionProvider());
        locks.Commands.Clear();

        var service = new BankReconService(db, new JournalEntryService(db, fiscal, sequence), fiscal, authority: authority);
        var result = Assert.Single(await service.GenerateBankOnlyVoucherAsync(
            statement.Id, [line.Id], expense, null, null, "模拟银行", currentActor: _ => Task.FromResult(h.User)));

        Assert.True(result.Ok, result.Code);
        var command = Assert.Single(locks.Commands);
        Assert.Contains(periodId, command.Ids);
        Assert.Contains(DateOnly.FromDateTime(line.TxnDate), command.Dates);
        Assert.Equal(periodId, await db.JournalEntries.Where(entry => entry.Id == result.JournalEntryId)
            .Select(entry => entry.PeriodId).SingleAsync());
        output.WriteLine("银行单边：本期行锁 SQL 1 条。");
    }

    [CurrentPermissionPostgresFact]
    public async Task PGT017_fiscal_period_R6_independent_FX_locks_each_period_once()
    {
        var locks = new R6PeriodLockCommands();
        await using var h = await Seed(locks);
        var db = h.Db;
        var periodId = await SeedFiscalMonthAsync(h, nextApproved: true);
        var fiscal = new FiscalPeriodService(db, 1);
        var journal = new JournalEntryService(db, fiscal, new FinSequenceService(db));
        var service = new FxRevaluationService(db, journal, new FxRateService(db));

        var result = await service.RevalueAsync(periodId, "模拟汇兑");

        Assert.True(result.Ok, result.Code);
        Assert.Collection(locks.Commands,
            original => Assert.Contains(periodId, original.Ids),
            mirror => Assert.Contains(new DateOnly(2026, 7, 1), mirror.Dates));
        Assert.Same(locks.Commands[0].Transaction, locks.Commands[1].Transaction);
        var vouchers = await db.JournalEntries.Where(entry => entry.Source == VoucherSource.FxReval)
            .OrderBy(entry => entry.VoucherDate).ToListAsync();
        Assert.Equal(2, vouchers.Count);
        Assert.Equal(periodId, vouchers[0].PeriodId);
        Assert.NotEqual(periodId, vouchers[1].PeriodId);
        output.WriteLine("独立汇兑：同一事务，本期与次期各 1 条行锁 SQL。");
    }

    [CurrentPermissionPostgresFact]
    public async Task PGT017_fiscal_period_R6_savepoint_reacquires_released_lock_then_blocks_close_until_commit()
    {
        var locks = new R6PeriodLockCommands();
        await using var h = await Seed(locks);
        var db = h.Db;
        var periodId = await SeedFiscalMonthAsync(h);
        var day = new DateTime(2026, 6, 15);
        await using var peer = server.ContextForDatabase(TenantManagementPostgresFixture.Database,
            new TenantContext { CurrentTenantId = h.Tenant });
        await using var observer = new NpgsqlConnection(db.Database.GetConnectionString());
        await observer.OpenAsync();
        await db.Database.OpenConnectionAsync();

        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            await transaction.CreateSavepointAsync("r6_before_period_lock");
            Assert.Equal(periodId, (await FiscalPeriodWriteGateV1.ForIdAsync(db, periodId))!.Id);
            Assert.Equal(periodId, (await FiscalPeriodWriteGateV1.ForDateAsync(db, day))!.Id);
            Assert.Single(locks.Commands);
            await transaction.RollbackToSavepointAsync("r6_before_period_lock");
            Assert.Equal(periodId, (await FiscalPeriodWriteGateV1.ForDateAsync(db, day))!.Id);
            Assert.Equal(periodId, (await FiscalPeriodWriteGateV1.ForIdAsync(db, periodId))!.Id);
            Assert.Equal(2, locks.Commands.Count);
            Assert.Same(locks.Commands[0].Transaction, locks.Commands[1].Transaction);

            var close = new PeriodCloseService(peer, new FiscalPeriodService(peer, 1), new TrialBalanceService(peer));
            var closing = close.CloseAsync(periodId, "模拟月结");
            var blocker = ((NpgsqlConnection)db.Database.GetDbConnection()).ProcessID;
            var waiting = await WaitForFence(observer, blocker, "%FOR UPDATE%", null, closing);
            Assert.NotEqual(blocker, waiting.Backend);
            Assert.False(closing.IsCompleted);

            await transaction.CommitAsync();
            var closed = await closing;
            Assert.True(closed.Ok, closed.Code);
        }

        await using var next = await db.Database.BeginTransactionAsync();
        var controlled = Assert.Single(await FiscalPeriodWriteGateV1.ForControlAsync(db, [periodId]));
        Assert.Equal(PeriodStatus.Closed, controlled.Status);
        Assert.Equal(PeriodStatus.Closed, (await FiscalPeriodWriteGateV1.ForDateAsync(db, day))!.Status);
        Assert.Single(await FiscalPeriodWriteGateV1.ForControlAsync(db, [periodId]));
        Assert.Equal(3, locks.Commands.Count);
        Assert.NotSame(locks.Commands[1].Transaction, locks.Commands[2].Transaction);
        output.WriteLine("保存点：首次与回滚后各 1 条，两个重复入口 0 条。第二连接等待至首事务提交。新事务排他取锁 1 条，后续共享及排他入口 0 条。");
    }

    [CurrentPermissionPostgresFact]
    public async Task PGT017_fiscal_period_R6_closed_period_allows_bank_session_and_pending_review_but_blocks_post()
    {
        await using var h = await Seed();
        var db = h.Db;
        var periodId = await SeedFiscalMonthAsync(h, closed: true);
        var gl = new GlAccountService(db);
        var bank = (await gl.GetByCodeAsync("1002"))!.Id;
        var cash = (await gl.GetByCodeAsync("1001"))!.Id;
        var account = new BankAccount
        {
            Id = Guid.NewGuid(), Code = "R6-CLOSED", Name = "模拟银行", GlAccountId = bank,
            CurrencyCd = "CNY", IsActive = true,
        };
        db.BankAccounts.Add(account);
        await db.SaveChangesAsync();
        var fiscal = new FiscalPeriodService(db, 1);
        var sequence = new FinSequenceService(db);
        var statements = new BankStatementService(db, fiscal, sequence, new BankStatementImporter());
        var statement = new BankStatement { BankAccountId = account.Id, FiscalPeriodId = periodId };

        Assert.True((await statements.CreateAsync(statement, "模拟银行")).Ok);
        Assert.Equal(BankStatementStatus.Open, statement.Status);
        var journal = new JournalEntryService(db, fiscal, sequence);
        var voucher = new JournalEntry
        {
            VoucherDate = new(2026, 6, 15), Source = VoucherSource.Manual,
            Lines = { new() { AccountId = cash, Debit = 10m }, new() { AccountId = bank, Credit = 10m } },
        };
        var id = await journal.CreateDraftAsync(voucher, "模拟制单", h.User);
        Assert.Equal(periodId, voucher.PeriodId);
        Assert.True((await journal.SubmitForReviewAsync(id)).Ok);
        Assert.Equal("E-FIN-111", (await journal.PostAsync(id, "模拟制单", h.User)).Code);
        Assert.Equal("E-FIN-112", (await journal.PostAsync(id, "模拟复核", Guid.NewGuid())).Code);
        Assert.Equal(JournalStatus.PendingReview, (await journal.GetAsync(id))!.Status);
    }

    private sealed class R6PeriodLockCommands : DbCommandInterceptor
    {
        internal sealed record LockCommand(IDbContextTransaction Transaction, Guid[] Ids, DateOnly[] Dates);
        internal List<LockCommand> Commands { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("Fin_FiscalPeriod", StringComparison.Ordinal)
                && (command.CommandText.Contains("FOR SHARE", StringComparison.Ordinal)
                    || command.CommandText.Contains("FOR UPDATE", StringComparison.Ordinal)))
            {
                Assert.NotNull(command.Transaction);
                var values = command.Parameters.Cast<DbParameter>().Select(parameter => parameter.Value).ToArray();
                var ids = values.OfType<Guid>().Concat(values.OfType<Guid[]>().SelectMany(ids => ids)).ToArray();
                // Npgsql 可在同一连接上复用事务对象，按 EF Core 的事务实例记录本次取锁。
                var transaction = eventData.Context!.Database.CurrentTransaction!;
                Commands.Add(new(transaction, ids, values.OfType<DateOnly>().ToArray()));
            }
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
