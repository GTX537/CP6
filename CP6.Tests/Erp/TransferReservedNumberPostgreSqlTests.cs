using System.Data.Common;
using System.Diagnostics;
using CP6.Core.Services.Common;
using CP6.Core.Services.Wms.Transfer;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using static CP6.Core.Services.Wms.Transfer.TransferManagedStoreV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    // 留下执行器真正发出的参数化查询，连同 EF 的外层投影一起测量。
    private sealed class ReservationSql : DbCommandInterceptor
    {
        internal NpgsqlCommand? Last;
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("audit_json->'Move'", StringComparison.Ordinal))
                Last = ((NpgsqlCommand)command).Clone();
            return ValueTask.FromResult(result);
        }
    }

    public sealed partial class PurchaseReceiptAdmissionPostgreSqlTests
    {
        [CurrentPermissionPostgresFact]
        public async Task WP1010_B2A_future_numbers_contend_in_both_directions_and_survive_stop()
        {
            var hook = new StartWriteHook();
            await using var f = await LocalPurchase(false, hook);
            var target = await TargetAsync(f, "B2A");
            var local = await LocalRequest(f, target);
            var owner = local.Service();
            var v = local.Draft;
            await using var peer = server.ContextForDatabase(f.H.Db.Database.GetDbConnection().Database,
                new TenantContext { CurrentTenantId = f.H.Tenant });
            await peer.Database.OpenConnectionAsync();
            var peerId = ((NpgsqlConnection)peer.Database.GetDbConnection()).ProcessID;
            var second = local.Service(f.H with { Db = peer });
            async Task Blocked(DbCommand cmd, Task candidate)
            {
                await using var probe = cmd.Connection!.CreateCommand();
                probe.Transaction = cmd.Transaction;
                probe.CommandText = $"SELECT pg_backend_pid()=ANY(pg_blocking_pids({peerId}))";
                var timer = Stopwatch.StartNew();
                while (timer.Elapsed < TimeSpan.FromSeconds(10))
                {
                    if (candidate.IsCompleted) await candidate;
                    if (await probe.ExecuteScalarAsync() is true) return;
                    await Task.Delay(10);
                }
                Assert.Fail("另一连接未在原事务等待");
            }
            var allocation = ManagedCommand(v, null, SelectRange(v, 0, 0, 20));
            var store = new TransferManagedStoreV1(peer, v.Deployment);
            // 普通命令先占号，另一连接按签发时的真实取锁入口尝试把它分配给未来动作。
            async Task<TransferManagedViewV1> Win(string action, TransferManagedDecisionV1 c)
            {
                await using var tx = await peer.Database.BeginTransactionAsync();
                Task? contender = null;
                hook.Before = async command =>
                {
                    if (!command.CommandText.Contains("INSERT INTO cp6_main_owner_v1.operations", StringComparison.Ordinal)) return;
                    contender = store.LockCommand(Guid.NewGuid(), f.H.User, null, default, [Guid.NewGuid(), c.OperationId]);
                    await Blocked(command, contender);
                };
                var won = await owner.DecideManagedAsync(v.Id, action, c);
                hook.Before = null;
                Assert.NotNull(contender);
                await ManagedFailure("TRANSFER_OPERATION_RESERVED", () => contender);
                await tx.RollbackAsync();
                return won.Request;
            }
            var allocated = await Win("ALLOCATE", allocation);
            var stage = allocated.Stages.Single();
            var birth = await BirthAsync(f, f.Roots[0]);
            var plan = await MovePlanAsync(f, [new(birth, birth.Places.Single(), target, [new(f.Roots[0], "0", "20")])],
                instruction: TransferRequestOwnerV1.MoveApproval(allocated, stage));
            var move = await PrepareMoveAsync(f, plan);
            local.Issuer.Current = Evidence(local, allocated, stage, move.Source, move.Plan, []);
            var issue = ManagedCommand(allocated, stage.Id);
            Task<TransferManagedResultV1>? report = null;
            hook.Before = async command =>
            {
                if (!command.CommandText.Contains("INSERT INTO cp6_main_owner_v1.operations", StringComparison.Ordinal)) return;
                var audit = command.Parameters.Cast<DbParameter>().Select(p => p.Value).OfType<string>()
                    .Single(s => s.Contains("\"PrepareOperationId\"", StringComparison.Ordinal));
                using var json = System.Text.Json.JsonDocument.Parse(audit);
                var number = json.RootElement.GetProperty("Move").GetProperty("PrepareOperationId").GetGuid();
                report = second.DecideManagedAsync(v.Id, "MARK_UNKNOWN", ManagedCommand(allocated, stage.Id) with { OperationId = number });
                await Blocked(command, report);
            };
            var signed = (await owner.DecideManagedAsync(v.Id, "ISSUE", issue)).Request;
            hook.Before = null;
            Assert.NotNull(report);
            await ManagedFailure("TRANSFER_OPERATION_RESERVED", () => report);
            var bound = signed.Stages.Single().Move!;
            var alias = issue with { OperationId = Guid.NewGuid() };
            Assert.Equal(TransferJson(signed), TransferJson(await Win("ISSUE", alias)));
            var stopped = (await owner.DecideManagedAsync(v.Id, "STOP", ManagedCommand(signed))).Request;
            Assert.Equal("CLOSED", stopped.State);
            foreach (var number in new[] { bound.PrepareOperationId, bound.ExecuteOperationId })
            {
                Assert.Equal(v.Id, await store.ReservedBy([number], default));
                await ManagedFailure("TRANSFER_OPERATION_RESERVED", () => second.DecideManagedAsync(v.Id, "ISSUE", issue with { OperationId = number }));
                await ManagedFailure("TRANSFER_OPERATION_RESERVED", () => second.DecideManagedAsync(v.Id, "ALLOCATE", allocation with { OperationId = number }));
                await ManagedFailure("TRANSFER_OPERATION_RESERVED", () => second.CreateManagedAsync(local.Create with { OperationId = number }));
            }
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1010_B2A_reserved_plans_preserve_hits_originals_and_acl()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20270125100000_QuoteOrderEffectFenceV1");
        var capture = new ReservationSql();
        await using var h = await SeedForDatabase(database, [capture]);
        var f = await ManagedSetup(h);
        var original = await f.Service(h).CreateManagedAsync(f.Command);
        var db = h.Db.Database;
        var tenant = h.Tenant;
        var request = original.Request.Id;
        static Guid Number(int i) => Guid.Parse($"10000000-0000-0000-0000-{i:000000000000}");
        var prepare = Number(1);
        var execute = Number(2);
        var alias = Number(3);
        var foreign = Number(4);
        var elsewhere = Number(5);
        // 普通记录、首签与无 Move 的别名在同一租户、同一 Owner，其他租户和环境单独占号。
        await db.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_main_owner_v1.operations
                (tenant_id,owner,operation_id,actor_id,contract,state,input_bytes,input_sha256,result_bytes,object_ids,audit_json)
            SELECT CASE WHEN n=2 THEN {Number(6)} ELSE {tenant} END,{JournalOwner},
                CASE WHEN n=3 THEN {alias} ELSE md5('operation'||n)::uuid END,{h.User},{JournalContract},
                'COMMITTED',decode('7b7d','hex'),encode(sha256(decode('7b7d','hex')),'hex'),decode('7b7d','hex'),ARRAY[{request}],
                CASE WHEN n=3 OR n BETWEEN 4001 AND 5000 THEN jsonb_build_object('permission','managed-issue')
                     WHEN n<=4000 THEN jsonb_build_object('permission','managed-issue','environment',n=4,
                        'Move',jsonb_build_object('PrepareOperationId',CASE n WHEN 1 THEN {prepare} WHEN 2 THEN {foreign}
                            WHEN 4 THEN {elsewhere} ELSE md5('p'||n)::uuid END,
                            'ExecuteOperationId',CASE WHEN n=1 THEN {execute} ELSE md5('e'||n)::uuid END))
                     ELSE jsonb_build_object('permission','submit') END
            FROM generate_series(1,60000) n
            """);
        await db.ExecuteSqlRawAsync("ANALYZE cp6_main_owner_v1.operations");
        var cases = new (string Name, Guid[] Numbers, Guid? Request)[] {
            ("prepare", [prepare], request), ("execute", [execute], request), ("both", [prepare, execute], request),
            ("miss", [Number(7)], null), ("alias", [alias], null), ("foreign", [foreign], null), ("environment", [elsewhere], request)
        };
        Task<string[]> Originals() => db.SqlQueryRaw<string>("""
            SELECT encode(sha256(convert_to(to_jsonb(o)::text,'UTF8')),'hex') AS "Value"
            FROM cp6_main_owner_v1.operations o ORDER BY tenant_id,owner,operation_id
            """).ToArrayAsync();
        Task<string[]> Acl() => db.SqlQueryRaw<string>("""
            SELECT relname||':'||coalesce(relacl::text,'') AS "Value" FROM pg_class
            WHERE oid IN ('cp6_main_owner_v1.operations'::regclass,'cp6_transfer_request_v1.managed_versions'::regclass)
            ORDER BY relname
            """).ToArrayAsync();
        var before = await Originals();
        var grants = await Acl();
        var store = new TransferManagedStoreV1(h.Db, original.Request.Deployment);
        var misses = new List<string>();
        foreach (var phase in new[] { "before", "after" })
        {
            if (phase == "after")
            {
                await db.MigrateAsync();
                await db.ExecuteSqlRawAsync("ANALYZE cp6_main_owner_v1.operations");
                Assert.Equal(before, await Originals());
                Assert.Equal(grants, await Acl());
                Assert.Equal(TransferJson(original), TransferJson(await f.Service(h).ManagedOperationAsync(f.Command.OperationId)));
            }
            foreach (var mode in new[] { "auto", "force_generic_plan" })
            foreach (var sample in cases)
            {
                await using var tx = await db.BeginTransactionAsync();
                await db.ExecuteSqlRawAsync(mode == "auto" ? "SET LOCAL plan_cache_mode=auto" : "SET LOCAL plan_cache_mode=force_generic_plan");
                var timer = Stopwatch.StartNew();
                await store.LockCommand(sample.Numbers[0], h.User, null, default);
                var wait = timer.Elapsed;
                capture.Last = null;
                Assert.Equal(sample.Request, await store.ReservedBy(sample.Numbers, default));
                var held = timer.Elapsed - wait;
                await using var sql = Assert.IsType<NpgsqlCommand>(capture.Last);
                var stmt = sql.CommandText;
                var values = new List<string>();
                foreach (NpgsqlParameter parameter in sql.Parameters)
                {
                    stmt = stmt.Replace("@" + parameter.ParameterName.TrimStart('@'), "$" + (values.Count + 1), StringComparison.Ordinal);
                    values.Add(parameter.Value switch
                    {
                        Guid id => $"'{id:D}'::uuid",
                        string s when s == JournalOwner || s == JournalContract => $"'{s}'::text",
                        string[] ids => "ARRAY[" + string.Join(",", ids.Select(x => $"'{Guid.Parse(x):D}'")) + "]::text[]",
                        _ => throw new InvalidOperationException("占号参数类型不符")
                    });
                }
                if (sample.Name == "prepare" && mode == "auto") output.WriteLine(stmt);
                sql.Parameters.Clear();
                sql.CommandText = "PREPARE reserved_lookup AS " + stmt;
                await sql.ExecuteNonQueryAsync();
                sql.CommandText = "EXPLAIN (ANALYZE, BUFFERS) EXECUTE reserved_lookup(" + string.Join(",", values) + ")";
                var rows = new List<string>();
                await using (var reader = await sql.ExecuteReaderAsync())
                    while (await reader.ReadAsync()) rows.Add(reader.GetString(0));
                sql.CommandText = "DEALLOCATE reserved_lookup";
                await sql.ExecuteNonQueryAsync();
                await tx.CommitAsync();
                var plan = string.Join("\n", rows);
                output.WriteLine($"{phase} {mode} {sample.Name} wait={wait.TotalMilliseconds:F3}ms lookup={held.TotalMilliseconds:F3}ms\n{plan}");
                if (phase == "after" && sample.Name == "miss") misses.Add(plan);
            }
        }
        Assert.All(misses, plan =>
        {
            Assert.Contains("tf_prepare_number", plan);
            Assert.Contains("tf_execute_number", plan);
            Assert.DoesNotContain("Seq Scan on operations", plan);
            // 两个索引都出现也可能只按公共前缀扫描，再逐行过滤另一个号。
            Assert.DoesNotContain("Rows Removed by Filter", plan);
            var conditions = plan.Split('\n').Where(line => line.Contains("Index Cond:", StringComparison.Ordinal)).ToArray();
            Assert.Contains(conditions, line => line.Contains("PrepareOperationId", StringComparison.Ordinal));
            Assert.Contains(conditions, line => line.Contains("ExecuteOperationId", StringComparison.Ordinal));
        });
    }
}
