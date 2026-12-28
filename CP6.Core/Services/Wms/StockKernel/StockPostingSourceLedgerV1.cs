using System.Buffers.Binary;
using System.Data;
using System.Globalization;
using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace CP6.Core.Services.Wms.StockKernel;

internal sealed record StockSourceDebitV1(ReturnStockOccurrenceV1 Leaf, FulfilmentRefV1 Allowance, ReturnStockCodeV1 Unit,
    string AuthorizedQuantity, string Quantity);
internal sealed record StockPostingOriginalV1(string Owner, Guid Id, string Digest);
internal sealed record StockPostingSourceCutV1(StockSourceCanonicalV1 Canonical, StockSourceCanonicalV1 Transport,
    string WriteKind, FulfilmentRefV1 Authority, string ScopeDigest, string BusinessDigest, StockSourceDebitV1[] Debits,
    Guid[]? RootIds=null, Guid[]? ControlIds=null);

// 参加者只登记已核原件、额度和终态，不代替各动作的业务 Owner 作决定或提交事务。
internal sealed class StockPostingSourceLedgerV1
{
    private readonly CP6Context db;
    private readonly IDbContextTransaction outer;
    private readonly Guid tenant;
    private readonly StockPostingSourceCutV1 cut;
    internal StockPostingOriginalV1? Original { get; private set; }

    private StockPostingSourceLedgerV1(CP6Context context, StockPostingSourceCutV1 source)
    {
        db=context;
        outer=context.Database.CurrentTransaction ?? throw Error("NATIVE_QUANTITY_UOW_REQUIRED",503);
        tenant=context.CurrentTenantId;
        cut=source;
        RequireNative();
    }

    private static Exception Error(string code,int status=409) => RmaFormalStoreV1.Error(code,status);
    private void RequireNative()
    {
        if (tenant == Guid.Empty || db.CurrentTenantId != tenant || !ReferenceEquals(db.Database.CurrentTransaction,outer) ||
            outer.GetDbTransaction() is not NpgsqlTransaction tx || !ReferenceEquals(tx.Connection,db.Database.GetDbConnection()) ||
            tx.IsolationLevel is not (IsolationLevel.ReadCommitted or IsolationLevel.Serializable))
            throw Error("NATIVE_QUANTITY_UOW_REQUIRED",503);
    }

    private static bool Key(string? text,int limit) => !string.IsNullOrWhiteSpace(text) && text.Length<=limit;
    private static bool Digest(string? value) => value is {Length:64} && value.All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f');
    private static bool Locator(StockSourceCanonicalV1 value) => Key(value.Producer,64) && Key(value.ExecutionKey,160);
    private static string Hash(string domain,object body) => StockPlanContractV1.Digest(domain,body);
    private static string Budget(StockSourceDebitV1 debit) => Hash("STK-ALLOWANCE-IDENTITY/1",new {debit.Allowance.Owner,debit.Allowance.Id});
    private static decimal Quantity(string value)
    {
        StockDirectMoveValuesV1.Number(value,positive:true);
        return decimal.Parse(value,CultureInfo.InvariantCulture);
    }

    private string Business() => Hash("STK-CANONICAL-BUSINESS/1",new
    {
        cut.Canonical,cut.WriteKind,cut.BusinessDigest,
        Debits=cut.Debits.OrderBy(d=>d.Leaf.Producer,StringComparer.Ordinal)
            .ThenBy(d=>d.Leaf.OccurrenceKey,StringComparer.Ordinal).ThenBy(d=>d.Leaf.EffectKey,StringComparer.Ordinal)
            .Select(d=>new { d.Leaf,d.Allowance,d.Unit,
                Quantity=StockDirectMoveValuesV1.Text(StockDirectMoveValuesV1.Number(d.Quantity)),
                Ceiling=StockDirectMoveValuesV1.Text(StockDirectMoveValuesV1.Number(d.AuthorizedQuantity)) })
    });

    private long LockKey(string kind,object identity)
    {
        var bytes=Convert.FromHexString(Hash("STK-SOURCE-RESOURCE/1",new { tenant,kind,identity }));
        return BinaryPrimitives.ReadInt64BigEndian(bytes);
    }

    private IEnumerable<long> RequiredLocks()
    {
        if (!Locator(cut.Canonical) || !Locator(cut.Transport) || !Digest(cut.ScopeDigest) || !Digest(cut.BusinessDigest) ||
            cut.Authority == null || !Digest(cut.Authority.Digest) || cut.Debits.Length>500 ||
            cut.Debits.DistinctBy(d=>d.Leaf).Count()!=cut.Debits.Length ||
            cut.WriteKind is not ("POSTING" or "CLAIM_CREATE" or "CLAIM_BACKING" or "CLAIM_ALLOCATE" or "CLAIM_PICK" or
                "CLAIM_RELEASE" or "CLAIM_REBIND" or "HOLD_PLACE" or "HOLD_RELEASE" or "CORRECTION_APPLY" or
                "RECONCILIATION_APPLY" or "SOURCE_APPLICATION") ||
            cut.WriteKind=="POSTING" && cut.Debits.Length==0)
            throw Error("SOURCE_BINDING_MISMATCH",400);
        yield return LockKey("LOCATOR",cut.Canonical);
        yield return LockKey("LOCATOR",cut.Transport);
        foreach(var id in cut.RootIds ?? [])
        {
            if (id==Guid.Empty) throw Error("SOURCE_BINDING_MISMATCH",400);
            yield return LockKey("ROOT",id);
        }
        foreach (var id in cut.ControlIds ?? [])
        {
            if (id == Guid.Empty) throw Error("SOURCE_BINDING_MISMATCH", 400);
            yield return LockKey("CONTROL", id);
        }
        foreach(var debit in cut.Debits)
        {
            if (!Key(debit.Leaf.Producer,64) || !Key(debit.Leaf.OccurrenceKey,160) || !Key(debit.Leaf.EffectKey,160) ||
                !Key(debit.Allowance.Owner,128) || !Key(debit.Allowance.Id,512) || !Digest(debit.Allowance.Digest) ||
                !Key(debit.Unit.Id,128) || !Key(debit.Unit.Version,128) || Quantity(debit.Quantity)>Quantity(debit.AuthorizedQuantity))
                throw Error("SOURCE_BINDING_MISMATCH",400);
            yield return LockKey("LEAF",debit.Leaf);
            yield return LockKey("ALLOWANCE",Budget(debit));
        }
    }

    private sealed record Head(string Producer,string Execution,string Kind,string Scope,string Business,string Owner,Guid Id,string Digest);
    private sealed record Spend(string Allowance,string Unit,decimal Ceiling,decimal Total);

    internal static IEnumerable<long> RequiredLocks(CP6Context db,StockPostingSourceCutV1 address) =>
        new StockPostingSourceLedgerV1(db,address).RequiredLocks();

    internal static Task Precollect(CP6Context db,IReadOnlyCollection<StockPostingSourceCutV1> batch,CancellationToken ct) =>
        StockMoveLockPlanV1.Precollect(db,batch,ct);

    internal static async Task<StockPostingSourceLedgerV1[]> Hold(CP6Context db, StockPostingSourceCutV1[] cuts,
        Func<StockPostingOriginalV1,CancellationToken,Task<bool>> canReadOriginal,CancellationToken ct,bool sealing=false)
    {
        if (cuts.Length is 0 or >500) throw Error("SOURCE_BINDING_MISMATCH",400);
        var all=cuts.Select(c=>new StockPostingSourceLedgerV1(db,c)).ToArray();
        // 按实际锁键合并；同一次 MOVE 的两个腿共用一个 leaf，同一批内的多行共用一个额度锁。
        await Precollect(db,cuts,ct);
        foreach(var participant in all) await participant.Find(canReadOriginal,ct);
        if (all.SelectMany(p=>new[] { (p.cut.Transport,p.cut.Canonical),(p.cut.Canonical,p.cut.Canonical) })
            .GroupBy(pair=>pair.Item1).Any(group=>group.Select(pair=>pair.Item2).Distinct().Skip(1).Any()))
            throw Error("SOURCE_BINDING_MISMATCH",400);
        var fresh=all.Where(p=>p.Original==null).ToArray();
        if (fresh.DistinctBy(p=>p.cut.Canonical).Count()!=fresh.Length ||
            fresh.SelectMany(p=>p.cut.Debits).GroupBy(d=>d.Leaf).Any(g=>g.Count()>1))
            throw Error("SOURCE_LEAF_ALREADY_BOUND");
        if (!sealing)
            foreach(var group in fresh.SelectMany(p=>p.cut.Debits).GroupBy(Budget))
                await all[0].CheckBudget(group.Key,group.ToArray(),ct);
        return all;
    }

    internal static async Task<StockPostingOriginalV1?> Observe(CP6Context db,StockPostingSourceCutV1 cut,
        Func<StockPostingOriginalV1,CancellationToken,Task<bool>> canRead,CancellationToken ct)
    {
        var state=new StockPostingSourceLedgerV1(db,cut);
        await state.Find(canRead,ct,rememberAlias:false);
        return state.Original;
    }

    private async Task Find(Func<StockPostingOriginalV1,CancellationToken,Task<bool>> canRead,CancellationToken ct,bool rememberAlias=true)
    {
        var hits=await db.Database.SqlQuery<Head>($"""
            SELECT DISTINCT e.producer AS "Producer",e.execution_key AS "Execution",e.write_kind AS "Kind",
              e.scope_digest AS "Scope",e.business_digest AS "Business",e.terminal_owner AS "Owner",
              e.terminal_id AS "Id",e.result_digest AS "Digest"
            FROM cp6_stock_posting_v1.aliases a JOIN cp6_stock_posting_v1.executions e
             ON (e.tenant_id,e.producer,e.execution_key)=(a.tenant_id,a.origin,a.origin_key)
            WHERE a.tenant_id={tenant} AND ((a.producer={cut.Canonical.Producer} AND a.execution_key={cut.Canonical.ExecutionKey})
              OR (a.producer={cut.Transport.Producer} AND a.execution_key={cut.Transport.ExecutionKey}))
            """).ToArrayAsync(ct);
        foreach(var head in hits)
        {
            var original=new StockPostingOriginalV1(head.Owner,head.Id,head.Digest);
            if (!await canRead(original,ct)) throw StockBirthDisclosureV1.Hidden();
        }
        if (hits.Length!=0)
        {
            var head=hits[0];
            if (hits.Length!=1 || new StockSourceCanonicalV1(head.Producer,head.Execution)!=cut.Canonical ||
                head.Kind!=cut.WriteKind || head.Scope!=cut.ScopeDigest || head.Business!=Business())
                throw Error("SAME_KEY_DIFFERENT_PAYLOAD");
            Original=new(head.Owner,head.Id,head.Digest);
            if (rememberAlias) await Alias(cut.Transport,ct);
            return;
        }
        foreach(var debit in cut.Debits)
        {
            var leaf=debit.Leaf;
            var prior=await db.Database.SqlQuery<StockPostingOriginalV1>($"""
                SELECT e.terminal_owner AS "Owner",e.terminal_id AS "Id",e.result_digest AS "Digest"
                FROM cp6_stock_posting_v1.source_uses u JOIN cp6_stock_posting_v1.executions e
                 ON (e.tenant_id,e.producer,e.execution_key)=(u.tenant_id,u.origin,u.origin_key)
                WHERE u.tenant_id={tenant} AND u.producer={leaf.Producer} AND u.occurrence_key={leaf.OccurrenceKey}
                  AND u.effect_key={leaf.EffectKey}
                """).SingleOrDefaultAsync(ct);
            if (prior!=null)
            {
                if (!await canRead(prior,ct)) throw StockBirthDisclosureV1.Hidden();
                throw Error("SOURCE_LEAF_ALREADY_BOUND");
            }
        }
    }

    internal async Task RecheckMoveBudgetAsync(CancellationToken ct)
    {
        RequireNative();
        foreach(var group in cut.Debits.GroupBy(Budget)) await CheckBudget(group.Key,group.ToArray(),ct);
    }

    private async Task CheckBudget(string key,StockSourceDebitV1[] debits,CancellationToken ct)
    {
        var first=debits[0];
        var ceiling=Quantity(first.AuthorizedQuantity);
        var unit=Hash("STK-ALLOWANCE-UNIT/1",first.Unit);
        var basis=Hash("STK-ALLOWANCE-ORIGINAL/1",first.Allowance);
        if (debits.Any(d=>d.Unit!=first.Unit || d.Allowance!=first.Allowance || Quantity(d.AuthorizedQuantity)!=ceiling))
            throw Error("SOURCE_ALLOWANCE_MISMATCH");
        var saved=await db.Database.SqlQuery<Spend>($"""
            SELECT allowance_digest AS "Allowance",base_unit_digest AS "Unit",ceiling AS "Ceiling",sum(amount) AS "Total"
            FROM cp6_stock_posting_v1.source_uses WHERE tenant_id={tenant} AND allowance_key={key}
            GROUP BY allowance_digest,base_unit_digest,ceiling
            """).ToArrayAsync(ct);
        if (saved.Any(s=>s.Allowance!=basis || s.Unit!=unit || s.Ceiling!=ceiling))
            throw Error("SOURCE_ALLOWANCE_MISMATCH");
        if (saved.Sum(s=>s.Total)+debits.Sum(d=>Quantity(d.Quantity))>ceiling)
            throw Error("SOURCE_ALLOWANCE_EXHAUSTED");
    }

    internal static Task<StockPostingOriginalV1?> Command(CP6Context db,Guid command,CancellationToken ct)=>
        db.Database.SqlQuery<StockPostingOriginalV1>($"""
            SELECT e.terminal_owner AS "Owner",e.terminal_id AS "Id",e.result_digest AS "Digest"
            FROM cp6_stock_posting_v1.command_keys k JOIN cp6_stock_posting_v1.executions e
                USING(tenant_id,terminal_owner,terminal_id) WHERE k.tenant_id={db.CurrentTenantId} AND k.command_id={command}
            """).SingleOrDefaultAsync(ct);

    internal static Task<bool> HasCommittedApplication(CP6Context db, StockSourceCanonicalV1 locator, string scopeDigest,
        CancellationToken ct) => db.Database.SqlQuery<bool>($"""
        SELECT EXISTS (
          SELECT FROM cp6_stock_posting_v1.executions e
          JOIN cp6_stock_posting_v1.outbox o ON (e.tenant_id,e.terminal_owner,e.terminal_id)=(o.tenant_id,o.owner,o.terminal_id)
          WHERE e.tenant_id={db.CurrentTenantId} AND e.producer={locator.Producer} AND e.execution_key={locator.ExecutionKey}
            AND e.scope_digest={scopeDigest} AND e.write_kind='SOURCE_APPLICATION' AND o.event_type='STOCK_CONTINUATION_APPLIED'
            AND e.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
        ) AS "Value"
        """).SingleAsync(ct);

    internal static async Task RememberCommand(CP6Context db,Guid command,StockPostingOriginalV1 result,
        Func<StockPostingOriginalV1,CancellationToken,Task<bool>> visible,CancellationToken ct)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_stock_posting_v1.command_keys(tenant_id,command_id,terminal_owner,terminal_id)
            VALUES({db.CurrentTenantId},{command},{result.Owner},{result.Id})
            ON CONFLICT(tenant_id,command_id) DO NOTHING
            """,ct);
        var winner=await Command(db,command,ct);
        if (winner==null || !await visible(winner,ct)) throw StockBirthDisclosureV1.Hidden();
        if (winner!=result) throw Error("COMMAND_BINDING_CONFLICT",409);
    }

    internal Task BindCommand(Guid command,StockPostingOriginalV1 result,CancellationToken ct)
    {
        RequireNative();
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_stock_posting_v1.command_keys(tenant_id,command_id,terminal_owner,terminal_id)
            VALUES({tenant},{command},{result.Owner},{result.Id})
            """,ct);
    }

    internal Task Enqueue(string kind,StockPostingOriginalV1 result,byte[] payload,CancellationToken ct)
    {
        RequireNative();
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_stock_posting_v1.outbox(tenant_id,event_id,owner,terminal_id,event_type,payload)
            VALUES({tenant},{Guid.NewGuid()},{result.Owner},{result.Id},{kind},{payload})
            """,ct);
    }

    private Task Alias(StockSourceCanonicalV1 alias,CancellationToken ct) => db.Database.ExecuteSqlInterpolatedAsync($"""
        INSERT INTO cp6_stock_posting_v1.aliases(tenant_id,producer,execution_key,origin,origin_key,proof_digest)
        VALUES({tenant},{alias.Producer},{alias.ExecutionKey},{cut.Canonical.Producer},{cut.Canonical.ExecutionKey},{cut.Authority.Digest})
        ON CONFLICT(tenant_id,producer,execution_key) DO NOTHING
        """,ct);

    internal async Task Record(StockPostingOriginalV1 original,CancellationToken ct,bool sealedNoEffect=false)
    {
        RequireNative();
        if (Original!=null || !Key(original.Owner,128) || original.Id==Guid.Empty || !Digest(original.Digest))
            throw Error("STOCK_ORIGINAL_MISMATCH");
        var origin=cut.Canonical;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_stock_posting_v1.executions(tenant_id,producer,execution_key,write_kind,business_digest,
              scope_digest,terminal_owner,terminal_id,result_digest)
            VALUES({tenant},{origin.Producer},{origin.ExecutionKey},{cut.WriteKind},{Business()},{cut.ScopeDigest},
              {original.Owner},{original.Id},{original.Digest})
            """,ct);
        await Alias(origin,ct);
        if (origin!=cut.Transport) await Alias(cut.Transport,ct);
        foreach(var d in cut.Debits)
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_stock_posting_v1.source_uses(tenant_id,producer,occurrence_key,effect_key,origin,origin_key,
                   allowance_key,allowance_digest,base_unit_digest,ceiling,amount)
                VALUES({tenant},{d.Leaf.Producer},{d.Leaf.OccurrenceKey},{d.Leaf.EffectKey},{origin.Producer},{origin.ExecutionKey},
                  {Budget(d)},{Hash("STK-ALLOWANCE-ORIGINAL/1",d.Allowance)},{Hash("STK-ALLOWANCE-UNIT/1",d.Unit)},
                  {Quantity(d.AuthorizedQuantity)},{(sealedNoEffect ? 0m : Quantity(d.Quantity))})
                """,ct);
        Original=original;
    }
}
