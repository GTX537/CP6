using CP6.Core.EFDbContext;
using CP6.Core.Services.Fin;
using CP6.Entity.DomainModels.Fin;
using CP6.Tests.DatabaseCompatibility;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Fin;

/// <summary>同一预算版本下不同明细也必须竞争同一版本号。</summary>
[Collection(CoreBusinessRelationalCollection.Name)]
public sealed class BudgetLineVersionConcurrencyPostgreSqlTests(CoreBusinessRelationalFixture fixture)
{
    private readonly Guid _tenant = Guid.NewGuid();

    [CoreBusinessFact]
    public async Task Stale_version_token_rejects_second_writer_on_a_different_line()
    {
        var (versionId, firstAccountId, secondAccountId) = await SeedAsync();

        await using var firstWriter = NewContext();
        await using var secondWriter = NewContext();
        var firstToken = (await firstWriter.BudgetVersions.AsNoTracking()
            .SingleAsync(v => v.Id == versionId)).RowVersion!;
        var staleSecondToken = (await secondWriter.BudgetVersions.AsNoTracking()
            .SingleAsync(v => v.Id == versionId)).RowVersion!;
        Assert.Equal(firstToken, staleSecondToken);

        var firstResult = await new BudgetLineService(firstWriter).UpsertLineAsync(new BudgetLineDto
        {
            VersionId = versionId,
            AccountId = firstAccountId,
            AnnualAmount = 1200m,
            SpreadMode = "even",
            VersionRowVersion = firstToken,
        });
        Assert.True(firstResult.Ok);

        var staleResult = await new BudgetLineService(secondWriter).UpsertLineAsync(new BudgetLineDto
        {
            VersionId = versionId,
            AccountId = secondAccountId,
            AnnualAmount = 600m,
            SpreadMode = "even",
            VersionRowVersion = staleSecondToken,
        });
        Assert.False(staleResult.Ok);
        Assert.Equal("E-A5-CONCURRENCY-001", staleResult.Code);

        await using (var assertion = NewContext())
        {
            var lines = await assertion.BudgetLines.AsNoTracking()
                .Where(l => l.VersionId == versionId)
                .ToListAsync();
            Assert.Single(lines);
            Assert.Equal(firstAccountId, lines[0].AccountId);
        }

        await using var retryWriter = NewContext();
        var freshToken = (await retryWriter.BudgetVersions.AsNoTracking()
            .SingleAsync(v => v.Id == versionId)).RowVersion!;
        Assert.NotEqual(staleSecondToken, freshToken);
        var retryResult = await new BudgetLineService(retryWriter).UpsertLineAsync(new BudgetLineDto
        {
            VersionId = versionId,
            AccountId = secondAccountId,
            AnnualAmount = 600m,
            SpreadMode = "even",
            VersionRowVersion = freshToken,
        });
        Assert.True(retryResult.Ok);

        await using var deleteSnapshot = NewContext();
        var deleteVersionToken = (await deleteSnapshot.BudgetVersions.AsNoTracking()
            .SingleAsync(v => v.Id == versionId)).RowVersion!;
        var firstLine = await deleteSnapshot.BudgetLines.AsNoTracking()
            .SingleAsync(l => l.VersionId == versionId && l.AccountId == firstAccountId);

        await using var competingWriter = NewContext();
        var competingVersionToken = (await competingWriter.BudgetVersions.AsNoTracking()
            .SingleAsync(v => v.Id == versionId)).RowVersion!;
        var secondLine = await competingWriter.BudgetLines.AsNoTracking()
            .SingleAsync(l => l.VersionId == versionId && l.AccountId == secondAccountId);
        var competingResult = await new BudgetLineService(competingWriter).UpsertLineAsync(new BudgetLineDto
        {
            VersionId = versionId,
            AccountId = secondAccountId,
            AnnualAmount = 700m,
            SpreadMode = "even",
            RowVersion = secondLine.RowVersion,
            VersionRowVersion = competingVersionToken,
        });
        Assert.True(competingResult.Ok);

        await using var staleDeleteWriter = NewContext();
        var staleDelete = await new BudgetLineService(staleDeleteWriter).DeleteLineAsync(
            firstLine.Id,
            firstLine.RowVersion,
            deleteVersionToken);
        Assert.False(staleDelete.Ok);
        Assert.Equal("E-A5-CONCURRENCY-001", staleDelete.Code);

        await using var deleteAssertion = NewContext();
        Assert.True(await deleteAssertion.BudgetLines.AsNoTracking()
            .AnyAsync(l => l.Id == firstLine.Id));
    }

    [CoreBusinessFact]
    public async Task Duplicate_empty_dimensions_violate_the_native_unique_index()
    {
        var (version, account, _) = await SeedAsync();
        await using var db = NewContext();
        BudgetLine CreateLine()
        {
            var line = new BudgetLine { VersionId = version, AccountId = account, AnnualAmount = 1200m };
            line.NormalizeKeys();
            return line;
        }

        db.BudgetLines.Add(CreateLine());
        await db.SaveChangesAsync();
        db.BudgetLines.Add(CreateLine());
        var failure = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        var error = Assert.IsType<Npgsql.PostgresException>(failure.InnerException);
        Assert.Equal(Npgsql.PostgresErrorCodes.UniqueViolation, error.SqlState);
        Assert.Equal("UX_Fin_BudgetLine_Dim", error.ConstraintName);
        await using var check = NewContext();
        Assert.Single(await check.BudgetLines.Where(l => l.VersionId == version).ToListAsync());
    }

    private async Task<(Guid VersionId, Guid FirstAccountId, Guid SecondAccountId)> SeedAsync()
    {
        await using var context = NewContext();
        context.Sys_Tenants.Add(new() { Id = _tenant, TenantCode = "budget-" + _tenant.ToString("N"), TenantName = "预算并发测试" });
        var budgetId = Guid.NewGuid();
        var budget = new Budget
        {
            Id = budgetId,
            No = "BUD-2027-90001",
            Name = "Concurrency proof",
            FiscalYear = 2027,
            IsActive = true,
        };
        var version = new BudgetVersion
        {
            Id = Guid.NewGuid(),
            BudgetId = budgetId,
            VersionNo = 1,
            Name = "Draft",
            Status = BudgetVersionStatus.Draft,
        };
        var firstAccount = NewExpenseAccount("660201");
        var secondAccount = NewExpenseAccount("660202");
        context.AddRange(budget, version, firstAccount, secondAccount);
        await context.SaveChangesAsync();
        return (version.Id, firstAccount.Id, secondAccount.Id);
    }

    private static GlAccount NewExpenseAccount(string code) => new()
    {
        Id = Guid.NewGuid(),
        Code = code,
        Name = $"Expense {code}",
        Type = AccountType.Expense,
        NormalSide = AccountSide.Debit,
        IsLeaf = true,
        IsActive = true,
    };

    private CP6Context NewContext()
    {
        var db = fixture.CreateContext(_tenant);
        Assert.True(db.Database.IsNpgsql());
        return db;
    }
}
