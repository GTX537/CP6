using System.Numerics;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Wms;

internal sealed partial class CapacityOccupancyStoreV1
{
    internal sealed record GroupItem(string LineKey,string Side,Guid Location,Code Unit,
        StockCapacityBasisV1 Basis,Share? Added);
    internal sealed record GroupInput(Guid Posting,StockSourceCanonicalV1 Canonical,Domain Domain,
        Condition Condition,Evidence Approval,string ProofDigest,GroupItem[] Items);
    private sealed record StoredGroup(byte[] Input,byte[] Result,string InputDigest);
    private sealed record SessionMarker(string Id);

    // 标记只随实际事务有效。回滚到组前保存点时，PostgreSQL 同时撤销标记和本组取得的锁。
    private async Task RegisterSession(bool grouped,CancellationToken ct)
    {
        if(Sessions.TryGetValue(transaction,out var prior) && prior is SessionMarker old)
        {
            await using var check=Command("SELECT current_setting('cp6.capacity_group_session',true)");
            if(await check.ExecuteScalarAsync(ct) as string!=old.Id)
                lock(Sessions)
                    if(Sessions.TryGetValue(transaction,out var found) && ReferenceEquals(found,old))
                        Sessions.Remove(transaction);
        }
        var marker=grouped?new SessionMarker(Guid.NewGuid().ToString("N")):null;
        lock(Sessions)
        {
            if(Sessions.TryGetValue(transaction,out _)) throw Error("CAPACITY_LOCK_PLAN_ALREADY_OPEN");
            Sessions.Add(transaction,marker??new object());
        }
        if(marker!=null)
            await Execute("SELECT set_config('cp6.capacity_group_session',@id,true)",ct,("id",marker.Id));
    }

    internal static string GroupDigest(object value)=>Hash(Canonical(value));
    private static Operation GroupOperation(StockSourceCanonicalV1 canonical,Domain d)=>
        new("WMS-STOCK-01",GroupDigest(new {contract="STOCK_GROUP/1",canonical,domain=DomainKey(d)}));

    internal static void RequireMeasure(Range bound,string metric,long numerator,long denominator)
    {
        var (from,to)=Bounds(bound);
        if(numerator<0 || denominator<=0 || (to-from)*numerator!=Quantity(metric)*denominator)
            throw Error("CAPACITY_CONVERSION_NOT_EXACT");
    }

    internal static void RequireEvidence(Evidence proof)=>Ref(proof);

    // 旧份额不存分子分母，按登记总量和登记区间还原比例。异单位义务只比较实际核销的计量。
    private static void CheckRegisteredRate(Share prior,GroupItem item)
    {
        var f=item.Basis.Fragment;
        var conversion=prior.Conversion;
        if(conversion.Owner==f.Conversion.Owner && conversion.Id==f.Conversion.Id &&
            conversion.Version==f.Conversion.Version && conversion.Digest!=f.Conversion.Digest)
            throw Error("CAPACITY_SHARE_MISMATCH");
        if(prior.Uom!=item.Unit)
        {
            if(prior.Kind=="PHYSICAL") throw Error("CAPACITY_SHARE_MISMATCH");
            return;
        }
        var (start,end)=Bounds(prior.Range);
        if(Quantity(prior.CapacityQuantity)*f.Denominator!=(end-start)*f.Numerator)
            throw Error("CAPACITY_SHARE_MISMATCH");
    }

    private sealed record DispatchSpan(string Producer,string ExecutionKey,string Account,Guid Root,decimal Start,decimal End);
    private sealed record ReleasedShare(string Operation,decimal Start,decimal End,byte[] Body);

    // 实收没有本次 FROM 地点腿。按库存同一已提交切点找出进入该在途账户的根段，
    // 再用原执行及当前域定位实际释放的份额。跨域或发出时无指标时不虚构一笔来源扣减。
    internal static async Task CheckTransitReceipts(CP6Context db,Space space,GroupInput[] groups,
        StockPostingLineEffectV1[] effects,StockCommittedCutV1 committed,CancellationToken ct)
    {
        var accounts=effects.ToDictionary(e=>e.LineKey,e=>StockPostingLegsV1.Account(e.From),StringComparer.Ordinal);
        var accountIds=accounts.Values.Distinct().ToArray();
        var roots=effects.SelectMany(e=>e.Spans).Select(s=>s.RootId).Distinct().ToArray();
        var dispatched=await db.Database.SqlQuery<DispatchSpan>($"""
            SELECT e.producer AS "Producer",e.execution_key AS "ExecutionKey",r.account_digest AS "Account",
                   r.root_id AS "Root",r.range_from AS "Start",r.range_to AS "End"
            FROM cp6_stock_posting_v1.root_legs r
            JOIN cp6_stock_posting_v1.executions e USING(tenant_id,terminal_owner,terminal_id)
            WHERE r.tenant_id={db.CurrentTenantId} AND r.terminal_owner='WMS-STOCK-01' AND r.ordinal=1
              AND r.root_id=ANY({roots}) AND r.account_digest=ANY({accountIds})
              AND e.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
              AND pg_visible_in_snapshot(e.writer_xid,{committed.For(db)}::pg_snapshot)
            """).ToArrayAsync(ct);
        if(dispatched.Length==0) return; // 在途持有量仍由 RequireHeld 逐段核实。
        var sandbox=space.SandboxScopeId??Guid.Empty;
        foreach(var group in groups)
        {
            var domain=DomainKey(group.Domain);
            var operations=dispatched.GroupBy(d=>new StockSourceCanonicalV1(d.Producer,d.ExecutionKey))
                .ToDictionary(g=>Hash(Canonical(GroupOperation(g.Key,group.Domain))),
                    g=>g.ToLookup(d=>(d.Root,d.Start,d.End),d=>d.Account));
            var operationIds=operations.Keys.ToArray();
            var released=await db.Database.SqlQuery<ReleasedShare>($"""
                SELECT u.operation_key AS "Operation",u.range_from AS "Start",u.range_to AS "End",s.body_bytes AS "Body"
                FROM cp6_capacity_v1.used_ranges u JOIN cp6_capacity_v1.shares s
                  USING(environment_id,sandbox_id,tenant_id,domain_key,share_key)
                WHERE u.tenant_id={db.CurrentTenantId} AND u.environment_id={space.EnvironmentId} AND u.sandbox_id={sandbox}
                  AND u.domain_key={domain} AND u.operation_key=ANY({operationIds})
                  AND u.kind='RELEASED' AND s.kind='PHYSICAL'
                """).ToArrayAsync(ct);
            var arrivals=group.Items.ToLookup(i=>(accounts[i.LineKey],i.Basis.Fragment.Root!.Value),
                i=>(Item:i,Start:Number(Quantity(i.Basis.Fragment.From)),End:Number(Quantity(i.Basis.Fragment.To))));
            foreach(var row in released)
            {
                var prior=JsonSerializer.Deserialize<Share>(row.Body,Json)!;
                var root=prior.Original.Id;
                foreach(var account in operations[row.Operation][(root,row.Start,row.End)])
                foreach(var arrival in arrivals[(account,root)])
                    if(arrival.Start<row.End && arrival.End>row.Start) CheckRegisteredRate(prior,arrival.Item);
            }
        }
    }

    internal static async Task<ReturnStockCapacityRefV1[]> ApplyGroups(CP6Context db,Space space,
        GroupInput[] groups,CancellationToken ct)
    {
        if(groups.Length==0) return [];
        var ordered=groups.OrderBy(g=>DomainKey(g.Domain),StringComparer.Ordinal).ToArray();
        var store=await OpenCore(db,space,ordered.Select(g=>g.Domain),true,ct);
        var results=new List<ReturnStockCapacityRefV1>();
        foreach(var input in ordered)
        {
            var operation=GroupOperation(input.Canonical,input.Domain);
            // Mutate 只读一次期初，逐段精确登记，最终才核总限和推进域头。
            var result=await store.Mutate(operation,input.Domain,"STOCK_GROUP",input,input.Condition,
                (op,t)=>store.WriteGroup(input,op,t),ct);
            var digest=Hash(System.Text.Encoding.UTF8.GetBytes(result));
            foreach(var item in input.Items)
                results.Add(new(space.EnvironmentId,space.SandboxScopeId,item.Location,
                    item.Basis.Fragment.Root!.Value,operation.Key,digest));
        }
        return results.ToArray();
    }

    private async Task<(BigInteger Physical,BigInteger Unreceived)> WriteGroup(GroupInput group,string operation,CancellationToken ct)
    {
        BigInteger physical=0,unreceived=0;
        foreach(var item in group.Items)
        {
            var f=item.Basis.Fragment;
            if(f.Prior!=null)
            {
                var prior=await FindShare(group.Domain,f.Prior,ct)??throw Error("CAPACITY_SHARE_NOT_FOUND");
                if(prior!=item.Basis.Original) throw Error("CAPACITY_SHARE_MISMATCH");
                var release=f.Kind=="RELEASE_PHYSICAL";
                if(release ? prior.Kind!="PHYSICAL" || prior.Original.Id!=f.Root : prior.Kind!="UNRECEIVED")
                    throw Error("CAPACITY_SHARE_MISMATCH");
                CheckRegisteredRate(prior,item);
                if(!MatchesMeasure(prior,f.PriorRange!,f.MetricQuantity)) throw Error("CAPACITY_SHARE_MISMATCH");
                var used=await Use(group.Domain,prior,f.PriorRange!,release?"RELEASED":"REALIZED",operation,ct);
                if(release) physical-=used;
                else unreceived-=used;
            }
            if(item.Added is {} added)
            {
                await InsertShare(group.Domain,added,operation,ct);
                physical+=Quantity(added.CapacityQuantity);
            }
        }
        return (physical,unreceived);
    }

    // 组操作键定位原文，新增份额按真实端点、Root 和区间定位，不能把操作键当成份额键。
    internal static async Task<GroupInput?> ReadGroup(CP6Context db,Space space,string operation,string digest,CancellationToken ct)
    {
        var sandbox=space.SandboxScopeId??Guid.Empty;
        var op=new Operation("WMS-STOCK-01",operation);
        var row=await db.Database.SqlQuery<StoredGroup>($"""
            SELECT input_bytes AS "Input",result_bytes AS "Result",input_digest AS "InputDigest"
            FROM cp6_capacity_v1.operations WHERE tenant_id={db.CurrentTenantId} AND environment_id={space.EnvironmentId}
              AND sandbox_id={sandbox} AND operation_key={Hash(Canonical(op))} AND result_digest={digest}
            """).SingleOrDefaultAsync(ct);
        if(row==null) return null;
        var receipt=JsonSerializer.Deserialize<Receipt>(row.Result,Json)!;
        if(receipt.Action!="STOCK_GROUP" || receipt.Space!=space || receipt.TenantId!=db.CurrentTenantId ||
            receipt.Operation!=op || receipt.InputDigest!=row.InputDigest) return null;
        using var body=JsonDocument.Parse(row.Input);
        if(body.RootElement.GetProperty("action").GetString()!="STOCK_GROUP") return null;
        var group=body.RootElement.GetProperty("input").Deserialize<GroupInput>(Json)!;
        return group.Domain==receipt.Result.Domain && GroupOperation(group.Canonical,group.Domain)==op ? group : null;
    }
}
