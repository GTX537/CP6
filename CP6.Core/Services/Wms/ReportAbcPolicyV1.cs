using System.Numerics;

namespace CP6.Core.Services.Wms;

// 这里只定义报表阈值。真实发生去重、同分排序、完整分母和正式排名由分析发布流程负责。
internal static class ReportAbcPolicyV1
{
    internal const string Version = "END_CUMULATIVE_LE_V1";

    internal static string? Grade(BigInteger inclusiveCumulative, BigInteger total)
    {
        if (inclusiveCumulative <= 0 || total <= 0 || inclusiveCumulative > total) return null;
        if (inclusiveCumulative * 100 <= total * 80) return "A";
        return inclusiveCumulative * 100 <= total * 95 ? "B" : "C";
    }
}
