namespace CP6.Tests;

public sealed class OwnedTestTimeoutTests
{
    [Theory]
    [InlineData(null, 8)]
    [InlineData("31", 31)]
    public void TimeoutConfigurationUsesDefaultOrExplicitSeconds(string? value, int seconds)
    {
        Assert.Equal(TimeSpan.FromSeconds(seconds), OwnedTestTimeout.Parse(value, "CP6_TEST", 8));
    }

    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("86401")]
    [InlineData("2,5")]
    public void TimeoutConfigurationRejectsInvalidValues(string value)
    {
        Assert.Throws<InvalidOperationException>(() => OwnedTestTimeout.Parse(value, "CP6_TEST", 8));
    }

    [Fact]
    public async Task DatabaseWaitEndsWhenConditionIsObserved()
    {
        var observations = 0;
        await OwnedTestTimeout.WaitForDatabaseAsync(_ => Task.FromResult(++observations == 2), "测试状态");
        Assert.Equal(2, observations);
    }

    [Fact]
    public async Task DatabaseWaitPropagatesEarlyRequestFailure()
    {
        var failure = new InvalidOperationException("测试请求失败");
        var result = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            OwnedTestTimeout.WaitForDatabaseAsync(_ => Task.FromResult(false), "测试状态", Task.FromException(failure)));
        Assert.Same(failure, result);
    }
}
