using System.Data.Common;
using System.Diagnostics;
using CP6.Core.Services.Common;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact(Timeout = 30_000)]
    public async Task Wp0804_authority_serialization_retry_uses_new_transactions_and_stops_at_limit()
    {
        var fault = new WorkOrderReleaseAuthorityAbort();
        await using var h = await Seed(fault);
        var owner = PolicyAuthority(h);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = deadline.Token;
        const string probe = "SIMULATED-WP08-04-AUTHORITY-RETRY";
        foreach (var resource in new[] { OperationsOwnerV1.Mes, OperationsOwnerV1.EngineeringBaseline })
        {
            await EngineeringAction(h, resource, "query");
            await Run(1);
            await Run(2);

            async Task Run(int aborts)
            {
                var key = Guid.NewGuid();
                var transactions = new List<Guid>();
                fault.Remaining = aborts;
                fault.Injected = 0;
                var watch = Stopwatch.StartNew();
                Task<Guid> Attempt() => owner.ExecuteAsync(resource, "query", true, async (access, token) =>
                {
                    transactions.Add(h.Db.Database.CurrentTransaction!.TransactionId);
                    await new MainOwnerOperationJournalV1(h.Db).Store(probe, probe, key, access.ActorId,
                        MainOwnerOperationJournalV1.Encode(key), key, [key], new { action = "test-authority-retry" }, token);
                    // 在业务写入后、最终授权的原生 SQL 内注入，证明前一事务没有提交。
                    fault.Armed = true;
                    return key;
                }, ct);
                Task<Guid> Execute() => resource == OperationsOwnerV1.Mes
                    ? EngineeringIterationService.RetrySerialization(Attempt, ct, retryDeadlock: true)
                    : Attempt();

                if (aborts == 1)
                    Assert.Equal(key, await Execute());
                else
                    Assert.Equal("TECHNICAL_RETRY", await Denied(Execute, 503));
                Assert.Equal(2, transactions.Count);
                Assert.NotEqual(transactions[0], transactions[1]);
                Assert.Equal(aborts, fault.Injected);
                Assert.Null(h.Db.Database.CurrentTransaction);
                Assert.Equal(aborts == 1 ? 1 : 0, await h.Db.Database.SqlQuery<int>($"""
                    SELECT count(*)::int AS "Value" FROM cp6_main_owner_v1.operations
                    WHERE tenant_id={h.Tenant} AND owner={probe} AND operation_id={key}
                    """).SingleAsync(ct));
                output.WriteLine($"{resource} 注入 {aborts} 次，事务 {transactions.Count} 次，{watch.ElapsedMilliseconds} 毫秒");
            }
        }
    }

    private sealed class WorkOrderReleaseAuthorityAbort : DbCommandInterceptor
    {
        internal bool Armed { get; set; }
        internal int Remaining { get; set; }
        internal int Injected { get; set; }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (!Armed || !command.CommandText.Contains("WITH field_subject AS MATERIALIZED", StringComparison.Ordinal))
                return result;
            Armed = false;
            if (Remaining == 0) return result;
            Remaining--;
            Injected++;
            await using var abort = command.Connection!.CreateCommand();
            abort.Transaction = command.Transaction;
            abort.CommandText = "DO $$ BEGIN RAISE SQLSTATE '40001' USING MESSAGE = '模拟最终授权发生序列化冲突'; END $$";
            await abort.ExecuteNonQueryAsync(cancellationToken);
            return result;
        }
    }
}
