using CP6.Core.Services.Erp;
using Npgsql;

namespace CP6.Core.Services.Mes;

public sealed partial class ResourceWriteGateV1
{
    internal static async Task<T> RetryAsync<T>(Func<Task<T>> execute, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try { return await execute(); }
            catch (Exception error) when (ConfirmedAbort(error) is not null)
            {
                ct.ThrowIfCancellationRequested();
                if (attempt == 2) throw new OrderPriceCorrectionException("TECHNICAL_RETRY", 503, error);
            }
        }
    }

    private static PostgresException? ConfirmedAbort(Exception error)
    {
        if (error is OrderPriceCorrectionException wrapped)
        {
            if (wrapped.Message is not ("AUTHORITY_FENCE_UNAVAILABLE" or "OPERATIONS_OUTCOME_UNKNOWN")) return null;
            if (wrapped.InnerException is not { } original) return null;
            // UoW 按原执行错误、回滚错误的顺序保留异常。回滚错误不能证明提交已中止。
            if (original is AggregateException both)
            {
                if (wrapped.Message != "OPERATIONS_OUTCOME_UNKNOWN" || both.InnerExceptions.Count != 2) return null;
                original = both.InnerExceptions[0];
            }
            error = original;
        }

        return error.GetBaseException() is PostgresException { SqlState: "40001" or "40P01" } aborted ? aborted : null;
    }
}
