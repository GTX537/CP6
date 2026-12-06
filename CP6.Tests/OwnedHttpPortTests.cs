namespace CP6.Tests;

public sealed class OwnedHttpPortTests
{
    [Fact]
    public void Resolve_uses_the_configured_range_or_preserves_the_original_port()
    {
        var range = Environment.GetEnvironmentVariable("CP6_TEST_OWNED_HTTP_PORTS");
        var url = OwnedHttpPort.Url(55474);
        if (string.IsNullOrEmpty(range))
        {
            Assert.Equal("http://127.0.0.1:55474", url);
            Assert.Equal("http://127.0.0.1:0", OwnedHttpPort.Url());
            return;
        }

        var bounds = range.Split('-').Select(int.Parse).ToArray();
        var address = new Uri(url);
        Assert.True(address.IsLoopback);
        Assert.InRange(address.Port, bounds[0], bounds[1]);
        Assert.InRange(new Uri(OwnedHttpPort.Url()).Port, bounds[0], bounds[1]);
    }
}
