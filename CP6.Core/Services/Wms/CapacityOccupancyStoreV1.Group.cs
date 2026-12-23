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
                if(release ? prior.Kind!="PHYSICAL" || prior.Original.Id!=f.Root || prior.Uom!=item.Unit ||
                    !MatchesMeasure(prior,f.PriorRange!,f.MetricQuantity) : prior.Kind!="UNRECEIVED")
                    throw Error("CAPACITY_SHARE_MISMATCH");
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
