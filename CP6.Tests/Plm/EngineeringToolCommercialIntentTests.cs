using CP6.Core.Services.Erp;
using CP6.Entity.DTOs.Erp;
using Microsoft.Extensions.Logging.Abstractions;

namespace CP6.Tests.Plm;

public sealed class EngineeringToolCommercialIntentTests
{
    [Theory]
    [InlineData(false, "发送")]
    [InlineData(true, "删除")]
    public async Task NoOp_plate_mold_pe_reports_stub_not_executed(bool delete, string action)
    {
        IPlateMoldPeApiService pe = new NoOpPlateMoldPeApiService(NullLogger<NoOpPlateMoldPeApiService>.Instance);
        var tool = new PlateMoldDto { WdPtnNo = "WP05-05-TOOL", WdRev = 7 };

        var result = delete ? await pe.SendDeleteAsync(tool) : await pe.SendAsync(tool);

        Assert.False(result.Ok);
        Assert.StartsWith("STUB_NOT_EXECUTED:", result.Message);
        Assert.Contains(action, result.Message);
        Assert.Contains("未执行", result.Message);
        Assert.DoesNotContain("成功", result.Message);
    }
}
