using System.Globalization;
using System.Runtime.CompilerServices;
using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace CP6.Core.Services.Wms.StockKernel;

internal static partial class StockProfileRegistryV1
{
    internal static readonly string[] PostingTables =
        ["cp6_stock_posting_v1.action_results","cp6_stock_posting_v1.aliases","cp6_stock_posting_v1.claim_spends","cp6_stock_posting_v1.command_keys","cp6_stock_posting_v1.control_ranges","cp6_stock_posting_v1.executions","cp6_stock_posting_v1.legs","cp6_stock_posting_v1.outbox","cp6_stock_posting_v1.pool_writes","cp6_stock_posting_v1.resolved_ranges","cp6_stock_posting_v1.results","cp6_stock_posting_v1.root_identities","cp6_stock_posting_v1.root_legs","cp6_stock_posting_v1.source_uses"];
}

internal static partial class StockProfileSourceV1
{
    internal static async Task RequirePostingWriters(CP6Context db,CancellationToken ct)
    {
        await ReadBindings(db,[new("public.\"T_Stock\"",StockResourceStage.Movement,1,StockResourceMode.Exclusive,false)],ct);
        var names=StockProfileRegistryV1.PostingTables;
        var count=await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM unnest({names}) n
            WHERE to_regclass(n) IS NOT NULL AND (SELECT count(*) FROM pg_trigger t WHERE
              t.tgrelid=to_regclass(n) AND NOT t.tgisinternal)=1 AND EXISTS(
              SELECT FROM pg_trigger t WHERE t.tgrelid=to_regclass(n) AND NOT t.tgisinternal
               AND t.tgname='immutable' AND t.tgenabled IN ('O','A') AND t.tgtype=58 AND t.tgnargs=0
               AND t.tgqual IS NULL AND t.tgfoid='cp6_scope_authorization_v1.immutable()'::regprocedure)
            """).SingleAsync(ct);
        if (count!=names.Length) throw StockProfileRegistryV1.Unproven();
        var indexed=await db.Database.SqlQueryRaw<bool>("""
            WITH required(tab,columns) AS (VALUES
                ('executions','tenant_id,producer,execution_key'),
                ('executions','tenant_id,terminal_owner,terminal_id'),
                ('aliases','tenant_id,producer,execution_key'),
                ('source_uses','tenant_id,producer,occurrence_key,effect_key'),
                ('legs','tenant_id,terminal_owner,terminal_id,line_key,ordinal'),
                ('legs','tenant_id,terminal_owner,terminal_id,line_key,ordinal,delta,unit_digest'),
                ('legs','tenant_id,movement_id'),
                ('root_legs','tenant_id,terminal_owner,terminal_id,line_key,ordinal,root_id,range_from'),
                ('root_identities','tenant_id,root_id'),
                ('command_keys','tenant_id,command_id'),
                ('results','tenant_id,command_id'),
                ('results','tenant_id,owner,terminal_id'),
                ('outbox','tenant_id,event_id'),
                ('outbox','tenant_id,owner,terminal_id,event_type'),
                ('resolved_ranges','tenant_id,fact_id,line_key,range_from'),
                ('action_results','tenant_id,command_id'),
                ('action_results','tenant_id,subject_id,revision'),
                ('action_results','tenant_id,terminal_owner,terminal_id'),
                ('control_ranges','tenant_id,subject_id,revision,ordinal'),
                ('claim_spends','tenant_id,terminal_owner,terminal_id,line_key,claim_id,binding_id,root_id,range_from'),
                ('pool_writes','tenant_id,pool_id,row_version'),
                ('pool_writes','tenant_id,movement_id')
            ), actual AS (
                SELECT t.relname AS tab,string_agg(a.attname,',' ORDER BY k.ordinality) AS columns
                FROM pg_index i JOIN pg_class t ON t.oid=i.indrelid
                CROSS JOIN LATERAL unnest(i.indkey) WITH ORDINALITY k(attnum,ordinality)
                JOIN pg_attribute a ON (a.attrelid,a.attnum)=(t.oid,k.attnum)
                WHERE t.relnamespace='cp6_stock_posting_v1'::regnamespace AND t.relkind='r'
                  AND NOT t.relrowsecurity AND NOT t.relhasrules AND i.indisunique AND i.indisvalid AND i.indisready
                  AND i.indpred IS NULL AND i.indexprs IS NULL AND k.ordinality<=i.indnkeyatts
                GROUP BY i.indexrelid,t.relname
            ) SELECT NOT EXISTS(SELECT * FROM required EXCEPT SELECT * FROM actual) AS "Value"
            """).SingleAsync(ct);
        if (!indexed) throw StockProfileRegistryV1.Unproven();
    }
}

internal sealed partial class StockProfileExecutorV1
{
    private static readonly ConditionalWeakTable<IDbContextTransaction,HashSet<long>> PostingBatches=new();

    internal sealed class PostingConflict(Exception cause) : Exception("STOCK_QUANTITY_TRANSACTION_ABORTED",cause);

    internal static bool ConfirmedPostingAbort(IDbContextTransaction? tx,Exception error) =>
        tx!=null && PostingBatches.TryGetValue(tx,out _) &&
        error.GetBaseException() is PostgresException {SqlState:"40001" or "40P01"};

    internal static async Task<T> RetryPosting<T>(Func<Task<T>> execute,CancellationToken ct)
    {
        // 只有服务端已确认放弃整笔事务时才重进同一命令；传输丢确认保留原 Owner 的未知结果协议。
        try { return await execute(); }
        catch (PostingConflict) { ct.ThrowIfCancellationRequested(); }
        try { return await execute(); }
        catch (PostingConflict error) { throw new CP6.Core.Services.Erp.OrderPriceCorrectionException("TECHNICAL_RETRY",503,error); }
    }

    internal static async Task HoldPostingSources(CP6Context db,long[] keys,CancellationToken ct)
    {
        var outer=db.Database.CurrentTransaction ?? throw StockProfileRegistryV1.NativeRequired();
        if (PostingBatches.TryGetValue(outer,out var collected))
        {
            if (!keys.All(collected.Contains)) throw StockProfileRegistryV1.Unproven();
            return;
        }
        // 用同一后端已经取得的关系锁证明持锁，避免从调用入口或已回滚的保存点推断锁状态。
        var stockModes=await db.Database.SqlQueryRaw<string>("""
            SELECT mode AS "Value" FROM pg_catalog.pg_locks
            WHERE locktype='relation' AND pid=pg_backend_pid() AND granted
              AND database=(SELECT oid FROM pg_catalog.pg_database WHERE datname=current_database())
              AND relation='public."T_Stock"'::regclass
            """).ToArrayAsync(ct);
        var holdsStockWriteGate=stockModes.Any(mode=>mode is "ShareRowExclusiveLock" or "ExclusiveLock" or "AccessExclusiveLock");
        if (!holdsStockWriteGate && stockModes.Contains("ShareLock")) throw StockProfileRegistryV1.Unproven();
        PostingBatches.Add(outer,keys.ToHashSet());

        const string postingLocks="""
            LOCK TABLE cp6_stock_posting_v1.action_results, cp6_stock_posting_v1.aliases, cp6_stock_posting_v1.claim_spends, cp6_stock_posting_v1.command_keys, cp6_stock_posting_v1.control_ranges, cp6_stock_posting_v1.executions,
              cp6_stock_posting_v1.legs, cp6_stock_posting_v1.outbox, cp6_stock_posting_v1.pool_writes, cp6_stock_posting_v1.resolved_ranges, cp6_stock_posting_v1.results, cp6_stock_posting_v1.root_identities, cp6_stock_posting_v1.root_legs, cp6_stock_posting_v1.source_uses IN ROW EXCLUSIVE MODE
            """;
        // 无外层写门时，本入口仍先锁库存池关系，再锁过账关系。
        var sql=holdsStockWriteGate ? postingLocks :
            "LOCK TABLE public.\"T_Stock\" IN SHARE ROW EXCLUSIVE MODE;\n"+postingLocks;
        await db.Database.ExecuteSqlRawAsync(sql,ct);
        await StockProfileSourceV1.RequirePostingWriters(db,ct);
        var uses=keys.Select((key,index)=>
        {
            var address=key.ToString(CultureInfo.InvariantCulture);
            var order=unchecked((ulong)(key-long.MinValue)).ToString("X16",CultureInfo.InvariantCulture);
            return new StockResourceUse("source/"+index.ToString(CultureInfo.InvariantCulture),
                new("pg_advisory_xact_lock",address),new(StockResourceStage.Canonical,0,StockPlanContractV1.Owner,order),
                StockResourceMode.Exclusive);
        }).ToArray();
        var resources=StockResourceRegistrationV1.Collect(uses.Select(u=>u.Alias).ToArray(),uses,[]);
        foreach(var resource in resources)
        {
            var key=long.Parse(resource.Physical.RowKey,CultureInfo.InvariantCulture);
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({key})",ct);
        }
    }
}
