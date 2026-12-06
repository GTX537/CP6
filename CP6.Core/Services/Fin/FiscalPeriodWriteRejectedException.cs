namespace CP6.Core.Services.Fin;

/// <summary>供旧返回值不含业务结果的写入口传递期间拒绝。</summary>
public sealed class FiscalPeriodWriteRejectedException(FinResult result) : InvalidOperationException(result.Code)
{
    public FinResult Result { get; } = result;
}
