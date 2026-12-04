using System.Data;
using System.Globalization;
using System.Runtime.CompilerServices;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using static CP6.Core.Services.Wms.StockKernel.StockPlanContractV1;
using static CP6.Core.Services.Wms.StockKernel.StockProfileRegistryV1;

namespace CP6.Core.Services.Wms.StockKernel;

internal sealed partial class StockProfileExecutorV1
{
    internal const string Auth = "cp6_platform_admin_guard_v1.root";
    private const string Capacities = "cp6_stock_move_v1.capacities";
    private const string Roots = "cp6_stock_move_v1.root_heads";
    private static readonly ConditionalWeakTable<IDbContextTransaction, StockProfileExecutorV1> Active = new();
    private readonly CP6Context db;
    private readonly IDbContextTransaction outer;
    private readonly NpgsqlTransaction transaction;
    private readonly StockProfileCut cut;
    private readonly Dictionary<string, StockPhysicalResource> addresses = new(StringComparer.Ordinal);
    private readonly StockPlanAcquisition[] acquisitions;
    private bool acquired;
    private bool revalidated;
    internal StockResourcePlan Plan { get; }
    internal bool CommitSent { get; private set; }

    internal IDbContextTransaction Outer => outer;
    private StockProfileExecutorV1(CP6Context context, IDbContextTransaction handle, NpgsqlTransaction native,
        StockProfileCut capture, Layout layout, StockPlanNative uow, string timestamp)
    {
        db=context; outer=handle; transaction=native; cut=capture;
        Plan=Compile(layout,uow,timestamp);
        acquisitions=new StockPlanAcquisition[Plan.Body.Resources.Length];
    }

    internal static async Task<StockProfileExecutorV1> Begin(CP6Context db, StockProfileCut cut, CancellationToken ct)
    {
        if(db.Database.CurrentTransaction!=null || !ReferenceEquals(db,cut.Context) || db.CurrentTenantId!=cut.Intent.Tenant ||
            System.Transactions.Transaction.Current!=null)throw NativeRequired();
        var layout=Collect(cut);
        var timestamp=DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'",CultureInfo.InvariantCulture);
        var handle=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        try
        {
            if (handle.GetDbTransaction() is not NpgsqlTransaction native || native.IsolationLevel!=IsolationLevel.Serializable ||
                native.Connection==null || !ReferenceEquals(native.Connection,db.Database.GetDbConnection()) ||
                native.Connection.ProcessID!=cut.Server.Backend)throw NativeRequired();
            // 在 Serializable 的第一条 SELECT 之前锁住所有已收集的母目录，包括空命令、空范围
            // 和原终端的插入谓词。等锁时提交的成员变化因此在第一次事务快照中可见。
            await db.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout='10s'",ct);
            var prefix=layout.Registered.TakeWhile(r=>r.Physical.RowKey=="relation").ToArray();
            if(prefix.Length!=cut.Tables.Length)throw Unproven();
            foreach(var gate in prefix)
            {
                var mode=gate.Mode==StockResourceMode.Exclusive?"SHARE ROW EXCLUSIVE":"SHARE";
                await db.Database.ExecuteSqlRawAsync("LOCK TABLE "+gate.Physical.Relation+" IN "+mode+" MODE",ct);
            }
            var session=await db.Database.SqlQueryRaw<Session>("""
                SELECT pg_current_xact_id()::text AS "Xid", pg_backend_pid() AS "Pid", current_user::text AS "Principal",
                  current_database()::text AS "DatabaseName",current_setting('transaction_isolation') AS "Isolation"
                """).SingleAsync(ct);
            if (session.Pid!=native.Connection.ProcessID || session.Pid!=cut.Server.Backend || session.Principal!=cut.Server.Principal ||
                session.DatabaseName!=cut.Server.DatabaseName || session.Isolation!="serializable") throw NativeRequired();
            var binding=Proof("database","STOCK-DATABASE-BINDING/1",new {cut.Server.DatabaseName,cut.Server.DatabaseOid,cut.Server.Endpoint,cut.Server.Login});
            var provenance=Proof("outer","STOCK-NATIVE-PROVENANCE/1",new {binding,session,handle.TransactionId});
            var uow=new StockPlanNative(binding,session.Pid.ToString(CultureInfo.InvariantCulture),handle.TransactionId.ToString("D"),
                session.Xid,session.Principal,"SERIALIZABLE","OUTER_TRANSACTION",provenance);
            return new(db,handle,native,cut,layout,uow,timestamp);
        }
        catch
        {
            await handle.DisposeAsync();
            throw;
        }
    }

    private sealed record Session(string Xid,int Pid,string Principal,string DatabaseName,string Isolation);

    private sealed record Layout(StockRegisteredResource[] Registered,StockResourceEdge[] Edges);
    private static Layout Collect(StockProfileCut cut)
    {
        var input=cut.Intent.Input;
        var roots=input.Spans.Select(s=>s.RootRef).ToHashSet();
        var ends=new[]{input.SourceLocationRef,input.TargetLocationRef}.ToHashSet();
        if(ends.Count!=2 || !ends.SetEquals(cut.Intent.Locations.Select(l=>l.Ref)) ||
            !roots.SetEquals(cut.Intent.Roots.Select(r=>r.Root.Ref)))throw Unproven();
        var uses=new List<StockResourceUse>();
        var declarations=new Dictionary<string,StockResourceUse>(StringComparer.Ordinal);
        void Use(string alias,StockPhysicalResource physical,StockResourcePosition position,StockResourceMode mode)
        {
            var use=new StockResourceUse(alias,physical,position,mode);
            uses.Add(use); declarations.Add(alias,use);
        }

        Use(Auth+"/singleton",new(Auth,"singleton"),new(StockResourceStage.Detail,0,Owner,"19000"),StockResourceMode.Exclusive);
        foreach (var table in cut.Tables)
        {
            var terminal=table.Stage==StockResourceStage.LocalTerminal;
            var order=(10000+table.Order).ToString("D5",CultureInfo.InvariantCulture);
            Use(terminal?table.Name+"/insert-predicate":table.Name,new(table.Name,"relation"),
                new(terminal?StockResourceStage.Canonical:table.Stage,table.Stage==StockResourceStage.Scope?table.Order:0,Owner,order),table.Mode);
            if(terminal)Use(table.Name,new(table.Name,"terminal"),new(table.Stage,0,Owner,order),table.Mode);
        }
        void Cover(string relation, string key)
        {
            var gate=declarations[relation];
            uses.Add(gate with {Alias=relation+"/"+key});
        }
        Cover("cp6_scope_authorization_v1.environment","environment/"+cut.Intent.Environment.ToString("D"));
        Cover("cp6_scope_authorization_v1.fences","site/"+StockDirectMoveValuesV1.Hash(cut.Intent.Scope.SiteRef));
        Cover("cp6_stock_move_v1.locations","warehouse/"+StockDirectMoveValuesV1.Hash(cut.Intent.Scope.WarehouseRef));
        Cover("cp6_replenish_v1.observations","cut/"+cut.Intent.Terminals.Cut.ToString("D"));
        Cover("cp6_stock_move_v1.decisions","receipt/"+cut.Intent.Terminals.StockReceipt.ToString("D"));
        Cover("cp6_stock_move_v1.decisions","canonical/"+StockDirectMoveValuesV1.Hash(input.CanonicalKey));
        Cover("cp6_stock_move_v1.decisions","operation/"+input.OperationId.ToString("D"));
        Cover("cp6_replenish_v1.commands","actor-command/"+StockDirectMoveValuesV1.Hash(new {cut.Intent.Actor,cut.Intent.Command}));
        Cover("cp6_transfer_root_v1.requests","source/"+StockDirectMoveValuesV1.Key(input.SourceDemandRef));
        Cover("cp6_transfer_root_v1.occurrences","stage/"+StockDirectMoveValuesV1.Key(input.StageRef));
        foreach(var root in cut.Intent.Roots)
        {
            var key=StockDirectMoveValuesV1.Key(root.Root.Ref);
            Cover("cp6_stock_move_v1.roots","source/"+StockDirectMoveValuesV1.Key(root.Root.SourceRef)+"/"+key);
            Cover("cp6_stock_move_v1.root_heads",key);
            Cover("cp6_stock_move_v1.slices",key);
            Cover("cp6_stock_move_v1.claim_bindings",key);
            Use("head/"+key,new(Roots,key),new(StockResourceStage.Detail,0,Owner,"21000/"+key),StockResourceMode.Exclusive);
        }
        foreach(var claim in cut.Intent.Claims) Cover("cp6_stock_move_v1.claim_bindings",StockDirectMoveValuesV1.Key(claim.BindingRef));
        foreach(var location in cut.Intent.Locations)
        {
            var key=StockDirectMoveValuesV1.Key(location.Ref);
            Cover("cp6_stock_move_v1.locations",key);
            foreach(var product in location.ProductCodes)
                Cover("cp6_stock_move_v1.writer_bindings",StockDirectMoveValuesV1.Hash(new {key,product}));
            foreach(var domain in location.CapacityDomainRefs)
            {
                var id=StockDirectMoveValuesV1.Key(domain);
                Use("metric/"+key+"/"+id,new(Capacities,id),new(StockResourceStage.Detail,0,Owner,"20000/"+id),StockResourceMode.Exclusive);
            }
        }
        var edges=new List<StockResourceEdge>();
        void Edge(string a,string b)=>edges.Add(new(a,b));
        Edge("cp6_stock_move_v1.openings","cp6_stock_move_v1.roots");
        Edge("cp6_stock_move_v1.roots","cp6_stock_move_v1.decisions");
        Edge("cp6_stock_move_v1.decisions","cp6_stock_move_v1.locations");
        Edge("cp6_stock_move_v1.locations",Capacities);
        Edge("cp6_stock_move_v1.events","cp6_transfer_root_v1.events");
        Edge("cp6_transfer_root_v1.events","cp6_replenish_v1.documents");
        Edge("cp6_replenish_v1.documents","cp6_replenish_v1.order_versions");
        Edge("cp6_replenish_v1.order_versions","cp6_replenish_v1.commands");
        // 用请求的原份额和锁前真实容量头独立核对动态行，防止收集器遗漏一个端点、根或指标别名。
        var requested=uses.Select(u=>u.Alias).ToHashSet(StringComparer.Ordinal);
        foreach(var root in roots)requested.Add("head/"+StockDirectMoveValuesV1.Key(root));
        foreach(var location in cut.Intent.Locations)
        {
            var locationKey=StockDirectMoveValuesV1.Key(location.Ref);
            foreach(var domain in location.CapacityDomainRefs)
                requested.Add("metric/"+locationKey+"/"+StockDirectMoveValuesV1.Key(domain));
        }
        var capacityRows=uses.Where(u=>u.Physical.Relation==Capacities && u.Physical.RowKey!="relation").Select(u=>u.Physical.RowKey).ToHashSet();
        if(!capacityRows.SetEquals(cut.CapacityHeads.Select(h=>h.Id)))throw Unproven();
        var registered=StockResourceRegistrationV1.Collect(requested,uses,edges);
        return new(registered,edges.ToArray());
    }

    private StockResourcePlan Compile(Layout layout,StockPlanNative native,string timestamp)
    {
        var writer=Proof("registry",StockProfileRegistryV1.Version,new {cut.WriterDigest,Unmanaged});
        var ids=new Dictionary<string,string>(StringComparer.Ordinal);
        var tables=cut.Bindings.ToDictionary(t=>t.Name);
        var stamps=cut.Stamps.ToDictionary(t=>t.Name);
        var nodes=layout.Registered.Select((row,i)=>
        {
            var id="r"+i.ToString(CultureInfo.InvariantCulture);
            addresses[id]=row.Physical;
            foreach(var alias in row.Aliases) ids[alias]=id;
            var relation=row.Physical.Relation;
            var physical=tables[relation].Oid.ToString(CultureInfo.InvariantCulture);
            var identity=native.DatabaseBinding.Digest+"/"+native.Principal+"/"+physical+"/"+row.Physical.RowKey;
            if(row.Physical.RowKey is not ("relation" or "singleton"))identity+="/"+cut.Intent.Tenant.ToString("D")+"/"+cut.Intent.Environment.ToString("D");
            if(row.Physical.RowKey=="terminal")identity+="/"+Digest("STOCK-TERMINAL-PREDICATE/1",StockProfileSourceV1.TerminalIdentity(relation,cut.Intent));
            var revision=Revision(row.Physical)?.ToString(CultureInfo.InvariantCulture);
            var membership=Proof(id,"STOCK-PLAN-MEMBERSHIP/1",new {row.Aliases,cut.SourceDigest,stamp=stamps.GetValueOrDefault(relation)});
            return new StockPlanNode(id,identity,Owner,row.Position.Stage switch {
                StockResourceStage.Catalogue=>"CATALOGUE_F_MINUS_1",StockResourceStage.Movement=>"MOVEMENT_F0",
                StockResourceStage.Canonical=>"CANONICAL",StockResourceStage.Scope=>"SCOPE",StockResourceStage.Detail=>"DETAIL",_=>"LOCAL_TERMINAL"},
                row.Mode==StockResourceMode.Exclusive?"X":"S",row.Position.ScopeDepth,row.Position.OrderKey,revision,membership,writer,
                row.Physical.RowKey switch {"relation"=>"PREDICATE_GATE","terminal"=>"KEY_RANGE",_=>"ROW"},row.Aliases);
        }).ToArray();
        var dependencies=layout.Edges.Select(e=>new StockPlanEdge(ids[e.Before],ids[e.After],"ORIGINAL_LOCAL_ORDER"))
            .Concat(nodes.Zip(nodes.Skip(1),(a,b)=>new StockPlanEdge(a.ResourceId,b.ResourceId,"ACQUISITION_ORDER"))).ToArray();
        var scope=new StockPlanScope(cut.Intent.Tenant.ToString("D"),cut.Intent.Environment.ToString("D"),"DEMO",null,
            cut.Intent.Scope.SiteRef.Id,cut.Intent.Scope.WarehouseRef.Id,Proof("scope","STOCK-PROFILE-SCOPE/1",cut.Intent.Scope));
        var body=new StockPlanBody(Contract,cut.Intent.Command,scope,writer,native,nodes,dependencies,
            nodes.Select(n=>n.ResourceId).ToArray(),cut.WriterDigest,cut.SourceDigest,timestamp);
        return new(body,Digest(Contract,body));
    }

    private void CheckHandle()
    {
        if(!ReferenceEquals(db.Database.CurrentTransaction,outer) || !ReferenceEquals(outer.GetDbTransaction(),transaction) ||
           !ReferenceEquals(transaction.Connection,db.Database.GetDbConnection()) || db.CurrentTenantId!=cut.Intent.Tenant)
            throw NativeRequired();
    }

    internal async Task Acquire(StockResourcePlan presented, CancellationToken ct)
    {
        CheckHandle();
        if (presented.Digest!=Plan.Digest || presented.Digest!=Digest(Contract,presented.Body)) throw Unproven();
        if (acquired) return;
        if (Active.TryGetValue(outer,out _)) throw Unproven();
        await StockProfileSourceV1.VerifyLockedBindings(db,cut,ct);
        for(var i=0;i<Plan.Body.Resources.Length;i++)
        {
            var node=Plan.Body.Resources[i];
            var target=addresses[node.ResourceId];
            if(target.RowKey=="relation")
            {
                // Begin 已在第一个事务快照前按同一序列取得这些物理锁。
            }
            else if(target.Relation==Auth) await AuthenticationCompletionGateV1.AcquireAsync(db,ct);
            else if(target.RowKey=="terminal")
            {
                var query="SELECT count(*)::bigint AS \"Value\" FROM (SELECT 1 FROM "+target.Relation+
                    " WHERE tenant_id=@tenant AND environment_id=@environment AND "+StockProfileSourceV1.Predicate(target.Relation)+" FOR UPDATE) terminal";
                await db.Database.SqlQueryRaw<long>(query,StockProfileSourceV1.Parameters(cut.Intent)).SingleAsync(ct);
            }
            else if(target.Relation==Capacities)
            {
                var matched=await db.Database.SqlQuery<long?>($"""
                    SELECT revision AS "Value" FROM cp6_stock_move_v1.capacities WHERE tenant_id={cut.Intent.Tenant}
                      AND environment_id={cut.Intent.Environment} AND id={target.RowKey} FOR UPDATE
                    """).SingleOrDefaultAsync(ct);
                if(matched==null || matched!=Revision(target)) throw Changed();
            }
            else if(target.Relation==Roots)
            {
                var matched=await db.Database.SqlQuery<long?>($"""
                    SELECT revision AS "Value" FROM cp6_stock_move_v1.root_heads WHERE tenant_id={cut.Intent.Tenant}
                    AND environment_id={cut.Intent.Environment} AND root_id={target.RowKey} FOR UPDATE
                    """).SingleOrDefaultAsync(ct);
                if(matched==null || matched!=Revision(target))throw Changed();
            }
            else throw Unproven();
            acquisitions[i]=new(node.ResourceId,node.PhysicalIdentity,node.Mode,Plan.Body.NativeUow.TransactionId,true);
        }
        CheckHandle(); acquired=true; Active.Add(outer,this);
    }

    internal static bool Covers(CP6Context db, string relation, string key="relation")
    {
        if(db.Database.CurrentTransaction is not {} tx || !Active.TryGetValue(tx,out var run))return false;
        run.CheckHandle();
        return run.addresses.Values.Contains(new StockPhysicalResource(relation,key));
    }
    internal static StockProfileTerminals? Terminals(CP6Context db)
    {
        if(db.Database.CurrentTransaction is not {} tx || !Active.TryGetValue(tx,out var run))return null;
        run.CheckHandle();
        return run.cut.Intent.Terminals;
    }
    private long? Revision(StockPhysicalResource target)
    {
        if(target.RowKey=="relation")return null;
        if(target.Relation==Capacities)return cut.CapacityHeads.Single(h=>h.Id==target.RowKey).Revision;
        if(target.Relation==Roots)return cut.Intent.Roots.Single(h=>StockDirectMoveValuesV1.Key(h.Root.Ref)==target.RowKey).Revision;
        return null;
    }
    internal static long? CapacityRevision(CP6Context db,string id)
    {
        if(db.Database.CurrentTransaction is not {} tx || !Active.TryGetValue(tx,out var run))return null;
        run.CheckHandle();
        return run.Revision(new(Capacities,id));
    }
    internal async Task Validate(StockProfileCut current,StockDirectMoveV1 stock,CancellationToken ct)
    {
        CheckHandle();
        revalidated=false;
        if (!acquired || current.Server!=cut.Server || current.SourceDigest!=cut.SourceDigest ||
            current.WriterDigest!=cut.WriterDigest || !ReferenceEquals(current.Context,db) || Digest(Contract,Plan.Body)!=Plan.Digest) throw Changed();
        await stock.VerifyRegisteredLocations(current.Intent.Locations,ct);
        revalidated=true;
    }
    internal async Task HoldThroughCommit(CancellationToken ct)
    {
        CheckHandle();
        var held=await db.Database.SqlQueryRaw<Held>("""
            SELECT relation::bigint AS "Oid",mode AS "Mode" FROM pg_locks WHERE locktype='relation' AND granted AND pid=pg_backend_pid()
            """).ToArrayAsync(ct);
        foreach(var table in cut.Tables)
        {
            var id=cut.Bindings.Single(b=>b.Name==table.Name).Oid;
            if(!held.Any(h=>h.Oid==id && (h.Mode is "ShareRowExclusiveLock" or "ExclusiveLock" or "AccessExclusiveLock" ||
                table.Mode==StockResourceMode.Shared && h.Mode=="ShareLock"))) throw Unproven();
        }
    }
    private sealed record Held(long Oid,string Mode);
    internal async Task<StockLockReceipt> Commit(CP6Context decidingContext,IDbContextTransaction decidingHandle,CancellationToken ct)
    {
        if(!ReferenceEquals(decidingContext,db) || !ReferenceEquals(decidingHandle,outer) || !acquired || !revalidated)
            throw NativeRequired();
        if(Digest(Contract,Plan.Body)!=Plan.Digest)throw Unproven();
        await HoldThroughCommit(ct);
        ct.ThrowIfCancellationRequested();
        CommitSent=true;
        await outer.CommitAsync(ct);
        var proof=Proof("terminal",ReceiptContract,new {planDigest=Plan.Digest,Plan.Body.NativeUow,acquisitions,terminal="COMMITTED"});
        return new(ReceiptContract,Plan.Digest,Plan.Body.NativeUow,acquisitions,"COMMITTED",proof);
    }
}
