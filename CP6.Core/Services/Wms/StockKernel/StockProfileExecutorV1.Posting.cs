using System.Runtime.CompilerServices;
using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace CP6.Core.Services.Wms.StockKernel;

internal static partial class StockProfileRegistryV1
{
    internal static readonly string[] PostingTables =
        ["cp6_stock_posting_v1.action_results","cp6_stock_posting_v1.aliases","cp6_stock_posting_v1.claim_spends","cp6_stock_posting_v1.command_keys","cp6_stock_posting_v1.control_ranges","cp6_stock_posting_v1.executions","cp6_stock_posting_v1.legs","cp6_stock_posting_v1.line_effects","cp6_stock_posting_v1.outbox","cp6_stock_posting_v1.pool_writes","cp6_stock_posting_v1.resolved_ranges","cp6_stock_posting_v1.results","cp6_stock_posting_v1.root_identities","cp6_stock_posting_v1.root_legs","cp6_stock_posting_v1.source_uses"];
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
                ('line_effects','tenant_id,terminal_owner,terminal_id,line_key'),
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
    private static readonly ConditionalWeakTable<IDbContextTransaction,PostingBatch> PostingBatches=new();

    private sealed class PostingBatch
    {
        internal HashSet<long>? CollectedKeys { get; set; }
        internal long[]? MoveUnion { get; set; }
        internal int Generation { get; set; }
    }

    private sealed record PostingLock(string? RelationName,string Mode,long? SourceKey);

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

    internal static async Task<int> HoldPostingSources(CP6Context db,long[] keys,CancellationToken ct,bool move=false,
        bool requireHeld=false)
    {
        var outer=db.Database.CurrentTransaction ?? throw StockProfileRegistryV1.NativeRequired();
        var batch=PostingBatches.GetValue(outer,_=>new PostingBatch());
        const string stockTable="public.\"T_Stock\"";
        var postingTables=StockProfileRegistryV1.PostingTables;
        var relations=postingTables.Prepend(stockTable).ToArray();

        // 保存点回滚可能释放本批的关系锁与事务级来源锁，外层先取得的锁会保留。
        var heldLocks=await db.Database.SqlQuery<PostingLock>($"""
            SELECT required.name AS "RelationName", l.mode AS "Mode",
                CASE WHEN l.locktype='advisory' THEN (l.classid::bigint << 32) | l.objid::bigint END AS "SourceKey"
            FROM pg_catalog.pg_locks l
            LEFT JOIN unnest({relations}) AS required(name)
              ON l.locktype='relation' AND l.relation=pg_catalog.to_regclass(required.name)
            WHERE l.pid=pg_backend_pid() AND l.granted
              AND l.database=(SELECT oid FROM pg_catalog.pg_database WHERE datname=current_database())
              AND (required.name IS NOT NULL OR (l.locktype='advisory' AND l.objsubid=1 AND l.mode='ExclusiveLock'))
            """).ToArrayAsync(ct);
        static bool CoversStockWriteGate(string mode) =>
            mode is "ShareRowExclusiveLock" or "ExclusiveLock" or "AccessExclusiveLock";

        var holdsStockWriteGate=heldLocks.Any(l=>l.RelationName==stockTable && CoversStockWriteGate(l.Mode));
        var heldPostingTables=heldLocks.Where(l=>l.RelationName!=null &&
                (CoversStockWriteGate(l.Mode) || l.Mode is "RowExclusiveLock" or "ShareUpdateExclusiveLock"))
            .Select(l=>l.RelationName!).ToHashSet(StringComparer.Ordinal);
        var missingPostingTables=postingTables.Where(table=>!heldPostingTables.Contains(table)).ToArray();
        var heldSourceKeys=heldLocks.Where(l=>l.SourceKey.HasValue).Select(l=>l.SourceKey.GetValueOrDefault()).ToHashSet();

        // 移动预收集后，旧参加者只会交自己的子集。保存点失锁时仍按整组重取，不能缩成该子集。
        if (batch.MoveUnion is { } union)
        {
            if (move ? !union.SequenceEqual(keys) : !keys.All(union.ToHashSet().Contains))
                throw StockProfileRegistryV1.Unproven();
            keys=union;
        }
        if (holdsStockWriteGate && missingPostingTables.Length==0 &&
            batch.CollectedKeys is { } collected && collected.IsSubsetOf(heldSourceKeys))
        {
            if (!keys.All(collected.Contains)) throw StockProfileRegistryV1.Unproven();
            if (move) batch.MoveUnion=keys;
            return batch.Generation;
        }

        if (requireHeld) throw StockProfileRegistryV1.Unproven();
        batch.CollectedKeys=null;
        if (heldLocks.Any(l=>l.Mode=="ShareLock" && l.RelationName is { } name &&
                (name==stockTable && !holdsStockWriteGate || missingPostingTables.Contains(name,StringComparer.Ordinal))))
            throw StockProfileRegistryV1.Unproven();

        // 沿用库存关系门优先、再按登记顺序锁过账关系的顺序，只请求缺失的锁。
        if (!holdsStockWriteGate)
            await db.Database.ExecuteSqlRawAsync("LOCK TABLE "+stockTable+" IN SHARE ROW EXCLUSIVE MODE",ct);
        if (missingPostingTables.Length!=0)
        {
            var sql="LOCK TABLE "+string.Join(", ",missingPostingTables)+" IN ROW EXCLUSIVE MODE";
            await db.Database.ExecuteSqlRawAsync(sql,ct);
        }
        await StockProfileSourceV1.RequirePostingWriters(db,ct);
        var ordered=StockMoveLockPlanV1.Order(keys);
        if ((move || batch.MoveUnion!=null) && ordered.SkipWhile(heldSourceKeys.Contains).Any(heldSourceKeys.Contains))
            throw StockProfileRegistryV1.Unproven();
        foreach(var key in ordered)
        {
            if (!heldSourceKeys.Contains(key))
                await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({key})",ct);
        }
        batch.CollectedKeys=ordered.ToHashSet();
        if (move) batch.MoveUnion=ordered;
        return ++batch.Generation;
    }
}
