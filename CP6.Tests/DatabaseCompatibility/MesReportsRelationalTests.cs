using System.Globalization;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Mes;
using Microsoft.Data.Sqlite;
using Npgsql;
using Dapper;
using Xunit.Abstractions;

namespace CP6.Tests.DatabaseCompatibility;

[Collection(Wp5ReportsRelationalCollection.Name)]
public sealed class MesReportsRelationalTests(Wp5ReportsRelationalFixture fixture, ITestOutputHelper output)
{
    [Fact]
    public async Task Reports_reject_an_unsupported_connection_before_querying()
    {
        await using var connection = new SqliteConnection();
        var service = new MesDashboardDapperService(connection);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.GetSummaryAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.GetDailyTrendAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.GetProcessProgressAsync());
        Assert.Equal(System.Data.ConnectionState.Closed, connection.State);
    }

    [Fact]
    public async Task Reports_require_authority_even_with_a_PostgreSql_connection()
    {
        await using var connection = new NpgsqlConnection();
        var service = new MesDashboardDapperService(connection);
        foreach (var read in new Func<Task>[]
            { () => service.GetSummaryAsync(), () => service.GetDailyTrendAsync(), () => service.GetProcessProgressAsync() })
        {
            var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(read);
            Assert.Equal("AUTHORITY_FENCE_UNAVAILABLE", error.Message);
            Assert.Equal(503, error.Status);
        }
        Assert.Equal(System.Data.ConnectionState.Closed, connection.State);
    }

    [Wp5ReportsFact]
    public async Task Summary_empty_returns_zero()
    {
        output.WriteLine(fixture.SetupSummary);
        await fixture.RequireEmptyReportTablesAsync();
        await using var connection = fixture.CreateConnection();
        await using var report = await MesReportTestScope.OpenAsync(fixture, connection);
        var actual = await report.Service.GetSummaryAsync();
        Assert.Equal(0, actual.InProgressCount);
        Assert.Equal(0, actual.CompletedCount);
        Assert.Equal(0m, actual.TotalGoodQty);
        Assert.Equal(0m, actual.TotalDefectQty);
        Assert.Equal(0m, actual.DefectRate);
        Assert.Equal(0, actual.DelayedCount);
    }

    [Wp5ReportsFact]
    public async Task Daily_trend_fills_three_zero_days()
    {
        output.WriteLine(fixture.SetupSummary);
        await fixture.RequireEmptyReportTablesAsync();
        await using var connection = fixture.CreateConnection();
        const string todaySql = "SELECT CURRENT_DATE::text";
        var before = DateOnly.ParseExact(await connection.QuerySingleAsync<string>(todaySql), "yyyy-MM-dd", CultureInfo.InvariantCulture);
        await using var report = await MesReportTestScope.OpenAsync(fixture, connection);
        var actual = await report.Service.GetDailyTrendAsync(3);
        var after = DateOnly.ParseExact(await connection.QuerySingleAsync<string>(todaySql), "yyyy-MM-dd", CultureInfo.InvariantCulture);
        Assert.Equal(3, actual.Count);
        var last = DateOnly.ParseExact(actual[2].Date, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        Assert.True(last == before || last == after, "The report must end on the database calendar day observed around the query.");
        Assert.Equal(Enumerable.Range(-2, 3).Select(offset => last.AddDays(offset).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            actual.Select(row => row.Date));
        Assert.All(actual, row => { Assert.Equal(0m, row.GoodQty); Assert.Equal(0m, row.DefectQty); });
    }

    [Wp5ReportsFact]
    public async Task Process_progress_empty_returns_empty()
    {
        output.WriteLine(fixture.SetupSummary);
        await fixture.RequireEmptyReportTablesAsync();
        await using var connection = fixture.CreateConnection();
        await using var report = await MesReportTestScope.OpenAsync(fixture, connection);
        Assert.Empty(await report.Service.GetProcessProgressAsync());
    }
}
