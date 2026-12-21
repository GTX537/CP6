using System.Data;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.Core.Persistence.Tenancy;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.Replenish;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using static CP6.Core.Services.Wms.Replenish.ReplenishPlanningValuesV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{


    [CurrentPermissionPostgresFact]
    public async Task StockProfile_real_parent_commits_one_closed_plan_and_receipt_for_the_original_intent()
    {
        await using var h=await Seed();
        var f=await RepExecutionSetup(h);var order=await IssueExecution(f);
        var key=Exec(order);var id=Guid.Parse(order.Ref.Id);
        var moved=await f.Owner.ExecutionAsync(id,"complete",key);
        Assert.Equal("3f061794fdcae30b735a89354e6aba1e452605d3d2764db621b110ad9140e296",
            StockPlanContractV1.Digest("TEST",new{text="🚀仓库\u0003\u00a0\n"}));
        var plan=Assert.IsType<StockResourcePlan>(f.Owner.LastStockPlan);
        var receipt=Assert.IsType<StockLockReceipt>(f.Owner.LastStockLockReceipt);
        Assert.Equal("MOVED",moved.Lifecycle);
        Assert.Equal("SERIALIZABLE",receipt.NativeUow.Isolation);
        Assert.Equal("OUTER_TRANSACTION",receipt.NativeUow.Ownership);
        Assert.Equal("COMMITTED",receipt.Terminal);
        Assert.Equal(plan.Body.NativeUow,receipt.NativeUow);
        Assert.Equal(StockPlanContractV1.Digest(StockPlanContractV1.Contract,plan.Body),receipt.PlanDigest);
        Assert.Equal(plan.Body.AcquisitionOrder,receipt.Acquisitions.Select(a=>a.ResourceId));
        Assert.Equal(receipt.Acquisitions.Length,receipt.Acquisitions.DistinctBy(a=>a.PhysicalIdentity).Count());
        Assert.All(receipt.Acquisitions,a=>{Assert.True(a.HeldThroughCommit);Assert.Equal(receipt.NativeUow.TransactionId,a.TransactionId);});
        Assert.Contains(plan.Body.Resources,r=>r.Aliases.Any(a=>a.StartsWith("metric/",StringComparison.Ordinal)) && r.Mode=="X" && r.Storage=="ROW");
        Assert.Equal(6,plan.Body.Resources.Select(r=>r.Kind).Distinct().Count());
        var wire=JsonSerializer.SerializeToNode(plan,StockPlanContractV1.Wire)!.AsObject();
        wire["extra"]=true;
        Assert.Throws<JsonException>(()=>wire.Deserialize<StockResourcePlan>(StockPlanContractV1.Wire));
        wire.Remove("extra");wire["body"]!.AsObject().Remove("sourceSetDigest");
        Assert.Throws<JsonException>(()=>wire.Deserialize<StockResourcePlan>(StockPlanContractV1.Wire));
        var dir=Environment.GetEnvironmentVariable("CP6_PERMISSION_PG_ROOT")!;
        await File.WriteAllBytesAsync(Path.Combine(dir,"stock-resource-plan.json"),JsonSerializer.SerializeToUtf8Bytes(plan,StockPlanContractV1.Wire));
        await File.WriteAllBytesAsync(Path.Combine(dir,"stock-lock-receipt.json"),JsonSerializer.SerializeToUtf8Bytes(receipt,StockPlanContractV1.Wire));
        var again=await f.Owner.ExecutionAsync(id,"complete",key);
        Assert.Equal(Hash(moved),Hash(again));Assert.True(f.Owner.Replayed);
        Assert.Null(f.Owner.LastStockLockReceipt);
    }

    [CurrentPermissionPostgresFact]
    public async Task StockProfile_rejects_reverse_cycle_upgrade_missing_alias_wrong_connection_and_stale_handle_before_effect()
    {
        await using var h=await Seed();
        var f=await RepExecutionSetup(h);var order=await IssueExecution(f);var id=Guid.Parse(order.Ref.Id);
        await h.Db.Database.OpenConnectionAsync();
        var intent=await f.Owner.StockIntent(id,Exec(order).Command.CommandKey,h.User,default);
        var cut=await StockProfileSourceV1.Capture(h.Db,intent,default);
        await using var other=server.Context(new TenantContext{CurrentTenantId=h.Tenant});
        await using var foreign=server.Context(new TenantContext{CurrentTenantId=Guid.NewGuid()});
        Assert.Equal("NATIVE_UOW_UNPROVEN",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            ()=>StockProfileSourceV1.Capture(foreign,intent,default))).Message);
        await using(var tx=await other.Database.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            Assert.Equal("NATIVE_UOW_UNPROVEN",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                ()=>StockProfileExecutorV1.Begin(other,cut,default))).Message);
            await tx.CommitAsync();
        }
        await using(var weak=await h.Db.Database.BeginTransactionAsync())
        {
            Assert.Equal("NATIVE_UOW_UNPROVEN",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                ()=>StockProfileExecutorV1.Begin(h.Db,cut,default))).Message);
            await weak.RollbackAsync();
        }
        await using(var weak=await h.Db.Database.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            await h.Db.Database.ExecuteSqlRawAsync("LOCK TABLE cp6_stock_move_v1.capacities IN SHARE MODE");
            Assert.Equal("NATIVE_UOW_UNPROVEN",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                ()=>StockProfileExecutorV1.Begin(h.Db,cut,default))).Message);
            await weak.RollbackAsync();
        }
        var incomplete=cut with{Intent=intent with{Locations=intent.Locations.Take(1).ToArray()}};
        Assert.Equal("LOCK_PLAN_UNPROVEN",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            ()=>StockProfileExecutorV1.Begin(h.Db,incomplete,default))).Message);
        var participant=await StockProfileExecutorV1.Begin(h.Db,cut,default);
        await using(var tx=participant.Outer)
        {
            var plan=participant.Plan;var b=plan.Body;var first=b.AcquisitionOrder[0];var last=b.AcquisitionOrder[^1];
            var malformed=new[]
            {
                b with {AcquisitionOrder=b.AcquisitionOrder.Reverse().ToArray()},
                b with {Dependencies=[..b.Dependencies,new(last,first,"reverse")]},
                b with {Dependencies=[..b.Dependencies,new(first,first,"cycle")]},
                b with {Resources=[b.Resources[0] with{Aliases=[]},..b.Resources.Skip(1)]}
            };
            foreach(var body in malformed)
            {
                var altered=new StockResourcePlan(body,StockPlanContractV1.Digest(StockPlanContractV1.Contract,body));
                Assert.Equal("LOCK_PLAN_UNPROVEN",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                    ()=>participant.Acquire(altered,default))).Message);
            }
            await participant.Acquire(plan,default);
            Assert.Equal("NATIVE_UOW_UNPROVEN",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                ()=>participant.Commit(h.Db,tx,default))).Message);
            await participant.Validate(await StockProfileSourceV1.Capture(h.Db,intent,default),
                new StockDirectMoveV1(h.Db,intent.Environment,RepExecutionAuthority(h)),default);
            await using var independent=await other.Database.BeginTransactionAsync(IsolationLevel.Serializable);
            Assert.Equal("NATIVE_UOW_UNPROVEN",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                ()=>participant.Commit(other,independent,default))).Message);
            Assert.False(participant.CommitSent);
            await independent.CommitAsync();await tx.RollbackAsync();
        }
        await using(var replacement=await h.Db.Database.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            Assert.Equal("NATIVE_UOW_UNPROVEN",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                ()=>participant.Acquire(participant.Plan,default))).Message);
            await replacement.RollbackAsync();
        }
        Assert.Equal(0,await h.Db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM cp6_stock_move_v1.decisions WHERE tenant_id={h.Tenant}").SingleAsync());
        await h.Db.Database.CloseConnectionAsync();
    }

    [CurrentPermissionPostgresFact]
    public async Task StockProfile_external_and_unknown_writers_cannot_create_a_decision()
    {
        await using var h=await Seed();
        var f=await RepExecutionSetup(h,opening=>opening with
        {
            Roots=opening.Roots.Select(root=>root with {SourceRef=root.SourceRef with{Owner="DEL"}}).ToArray()
        });
        var order=await IssueExecution(f);var command=Exec(order);
        Assert.Equal("LOCK_PLAN_UNPROVEN",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            ()=>f.Owner.ExecutionAsync(Guid.Parse(order.Ref.Id),"complete",command))).Message);
        var intent=await f.Owner.StockIntent(Guid.Parse(order.Ref.Id),command.Command.CommandKey,h.User,default);
        foreach(var source in StockProfileRegistryV1.Unmanaged.Append("UNREGISTERED"))
        {
            var roots=intent.Roots.Select(r=>r with{Root=r.Root with{SourceRef=r.Root.SourceRef with{Owner=source}}}).ToArray();
            Assert.Equal("LOCK_PLAN_UNPROVEN",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                ()=>StockProfileSourceV1.Capture(h.Db,intent with{Roots=roots},default))).Message);
        }
        Assert.Null(f.Owner.LastStockLockReceipt);
        Assert.Equal(0,await h.Db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM cp6_stock_move_v1.decisions WHERE tenant_id={h.Tenant}").SingleAsync());
    }

    private static readonly string[] StockOrderFences =
        ["public.\"T_Order\"", "public.\"T_OrderDetail\"", "public.\"T_WorkOrder\"", "public.\"T_WorkOrderProcess\""];

    [CurrentPermissionPostgresFact]
    public async Task StockProfile_simulated_transfer_matches_order_and_work_order_trigger_definitions()
    {
        await using var h = await Seed();
        // 从迁移后的目录逐项核对，工单工序仍只有原来的行版本与排程写门。
        var actual = await h.Db.Database.SqlQuery<string>($"""
            SELECT string_agg(t.tgname::text || ':' || t.tgenabled::text || ':' || pg_get_triggerdef(t.oid) || ':' ||
                encode(sha256(convert_to(regexp_replace(btrim(p.prosrc,E' \r\n\t'),'[[:space:]]+',' ','g'),'UTF8')),'hex'),
                ',' ORDER BY t.tgname::text COLLATE "C") AS "Value"
            FROM unnest({StockOrderFences}) WITH ORDINALITY AS f(relation,position)
            JOIN pg_trigger t ON t.tgrelid=to_regclass(f.relation) AND NOT t.tgisinternal
            JOIN pg_proc p ON p.oid=t.tgfoid
            GROUP BY f.position ORDER BY f.position
            """).ToArrayAsync();
        Assert.Equal(StockOrderFences.Length, actual.Length);
        Assert.All(StockOrderFences, (relation, i) =>
            Assert.True(StockProfileRegistryV1.FenceTriggers(relation) == actual[i], actual[i]));
    }

    [CurrentPermissionPostgresFact]
    public async Task StockProfile_simulated_transfer_rechecks_order_fences_under_the_original_relation_locks()
    {
        var hook = new StartWriteHook();
        await using var h = await Seed(hook);
        var fixture = await RepExecutionSetup(h);
        var order = await IssueExecution(fixture);
        await h.Db.Database.OpenConnectionAsync();
        var intent = await fixture.Owner.StockIntent(Guid.Parse(order.Ref.Id), Exec(order).Command.CommandKey, h.User, default);
        var cut = await StockProfileSourceV1.Capture(h.Db, intent, default);
        var requests = new List<string>();
        hook.Before = command =>
        {
            if (command.CommandText.StartsWith("LOCK TABLE ", StringComparison.Ordinal))
                requests.Add(command.CommandText);
            return Task.CompletedTask;
        };
        var participant = await StockProfileExecutorV1.Begin(h.Db, cut, default);
        await using var tx = participant.Outer;
        // 漂移仅存在于隔离库的保存点内。先验证已锁目录，回滚后仍可用原计划取得原锁。
        foreach (var change in new[]
        {
            """
            CREATE TRIGGER simulated_extra_order_write BEFORE UPDATE ON public."T_Order"
            FOR EACH ROW EXECUTE FUNCTION cp6_fin_credit_v1.fence_legacy()
            """,
            """
            CREATE OR REPLACE TRIGGER credit_line_epoch BEFORE UPDATE OR DELETE ON public."T_OrderDetail"
            FOR EACH ROW EXECUTE FUNCTION cp6_fin_credit_v1.fence_legacy()
            """,
            """
            CREATE OR REPLACE TRIGGER mes_work_order_current_admission BEFORE UPDATE OF "CompletedQty" ON public."T_WorkOrder"
            FOR EACH ROW EXECUTE FUNCTION cp6_mes_work_order_release_v1.guard_legacy_status()
            """,
            """
            CREATE OR REPLACE TRIGGER mes_work_order_intake_legacy_write BEFORE UPDATE OR DELETE ON public."T_WorkOrder"
            FOR EACH ROW EXECUTE FUNCTION cp6_mes_work_order_release_v1.guard_legacy_status()
            """,
            """
            CREATE OR REPLACE FUNCTION cp6_fin_credit_v1.fence_legacy() RETURNS trigger
            LANGUAGE plpgsql SECURITY DEFINER SET search_path=pg_catalog,pg_temp
            AS $simulated$ BEGIN RAISE EXCEPTION 'SIMULATED_DEFINITION_CHANGE'; END $simulated$
            """
        })
        {
            await tx.CreateSavepointAsync("before_change");
            await h.Db.Database.ExecuteSqlRawAsync(change);
            var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => participant.Acquire(participant.Plan, default));
            Assert.Equal("LOCK_PLAN_UNPROVEN", error.Message);
            await tx.RollbackToSavepointAsync("before_change");
            await tx.ReleaseSavepointAsync("before_change");
        }
        await participant.Acquire(participant.Plan, default);
        await participant.HoldThroughCommit(default);
        Assert.Equal(StockOrderFences.Select(name => $"LOCK TABLE {name} IN SHARE ROW EXCLUSIVE MODE"),
            requests.Where(sql => StockOrderFences.Any(name => sql.StartsWith($"LOCK TABLE {name} ", StringComparison.Ordinal))));
        Assert.All(StockOrderFences, name => Assert.True(StockProfileExecutorV1.Covers(h.Db, name)));
        Assert.False(await h.Db.Database.SqlQueryRaw<bool>("""
            SELECT EXISTS (SELECT FROM pg_locks WHERE pid=pg_backend_pid() AND granted
                AND relation='cp6_fin_credit_v1.writer_epochs'::regclass AND mode='RowShareLock') AS "Value"
            """).SingleAsync());
        await tx.RollbackAsync();
    }

    [CurrentPermissionPostgresFact]
    public async Task StockProfile_unregistered_native_trigger_and_withdrawn_stock_read_leave_no_new_effect()
    {
        await using var h=await Seed();
        var f=await RepExecutionSetup(h);var order=await IssueExecution(f);
        var id=Guid.Parse(order.Ref.Id);var cmd=Exec(order);
        await VerifyCreationWriter(h,await f.Owner.StockIntent(id,cmd.Command.CommandKey,h.User,default));
        // 新触发器只存在于该验证事务内，回滚后再验证原命令。
        await using(var tx=await h.Db.Database.BeginTransactionAsync())
        {
            await h.Db.Database.ExecuteSqlRawAsync("""
                CREATE TRIGGER wp10_unknown_writer AFTER INSERT ON public."T_Stock"
                FOR EACH STATEMENT EXECUTE FUNCTION cp6_rma_formal_v1.immutable()
                """);
            var intent=await f.Owner.StockIntent(id,cmd.Command.CommandKey,h.User,default);
            Assert.Equal("LOCK_PLAN_UNPROVEN",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                ()=>StockProfileSourceV1.Capture(h.Db,intent,default))).Message);
            await tx.RollbackAsync();
        }
        await using(var tx=await h.Db.Database.BeginTransactionAsync())
        {
            await h.Db.Database.ExecuteSqlRawAsync("GRANT UPDATE(revision) ON cp6_stock_move_v1.root_heads TO PUBLIC");
            var intent=await f.Owner.StockIntent(id,cmd.Command.CommandKey,h.User,default);
            Assert.Equal("LOCK_PLAN_UNPROVEN",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                ()=>StockProfileSourceV1.Capture(h.Db,intent,default))).Message);
            await tx.RollbackAsync();
        }
        await RevokePhysicalGrant(h,"wms-stock","query");
        var denied=await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>f.Owner.ExecutionAsync(id,"complete",cmd));
        Assert.Contains(denied.Status,new[]{403,404});
        Assert.Equal(0,await h.Db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM cp6_stock_move_v1.decisions WHERE tenant_id={h.Tenant}").SingleAsync());
        await EngineeringAction(h,"wms-stock","query");
        Assert.Equal("MOVED",(await f.Owner.ExecutionAsync(id,"complete",cmd)).Lifecycle);
    }

    private static async Task VerifyCreationWriter(Harness h, StockProfileIntent intent)
    {
        await using var tx=await h.Db.Database.BeginTransactionAsync();
        var native=(NpgsqlTransaction)tx.GetDbTransaction();
        var db=native.Connection!;
        bool installed=await h.Db.Database.SqlQueryRaw<bool>("""
            SELECT to_regnamespace('cp6_stock_creation_writer_v2') IS NOT NULL AS "Value"
            """).SingleAsync();
        if(!installed)
        {
            // 在本次验证事务中安装原 V2 写者，角色及所有目录变更随回滚一起撤销。
            await h.Db.Database.ExecuteSqlRawAsync("CREATE ROLE wp1002_profile_probe LOGIN NOINHERIT");
            TenantLoginV1[] logins=[new(h.Tenant,"wp1002_profile_probe")];
            var read=await StockReadStorageV1.InstallAsync(db,native,logins);
            await StockWriteAuthorityFenceV1.InstallAsync(db,native,read,logins);
            await StockOriginalJournalStorageV1.InstallAsync(db,native,read,logins);
            await StockOutboxWriterStorageV1.InstallAsync(db,native,read,logins);
            await StockMovementWriterStorageV1.InstallAsync(db,native,read,logins);
            await StockCreationWriterStorageV2.InstallAsync(db,native,read,logins);
            await h.Db.Database.ExecuteSqlRawAsync("SET LOCAL search_path TO DEFAULT");
        }
        var valid=await StockProfileSourceV1.Capture(h.Db,intent,default);
        Assert.Contains(valid.Bindings,b=>b.Triggers.Contains("cp6_stock_creation_note_insert_v2",StringComparison.Ordinal) && b.Expected);
        await h.Db.Database.ExecuteSqlRawAsync("""DROP TRIGGER cp6_stock_creation_note_insert_v2 ON public."T_Stock" """);
        var missing=await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>StockProfileSourceV1.Capture(h.Db,intent,default));
        Assert.Equal("LOCK_PLAN_UNPROVEN",missing.Message);
        await tx.RollbackAsync();
    }

    [CurrentPermissionPostgresFact]
    public async Task StockProfile_empty_writer_binding_insert_recollects_the_same_seal_and_preserves_the_closed_receipt()
    {
        var probe=new CapacityLockProbe();
        await using var h=await Seed(probe);var f=await RepExecutionSetup(h);
        var order=await RegisterExecution(f);var id=Guid.Parse(order.Ref.Id);var cmd=Exec(order);
        var location=f.Opening.Locations[2];var product=location.ProductCodes[0];
        var env=ScopeFence(h).EnvironmentId;var key=StockDirectMoveValuesV1.Key(location.Ref);
        await using var peer=server.Context(new TenantContext{CurrentTenantId=h.Tenant});
        Assert.Equal(1,await peer.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM cp6_stock_move_v1.writer_bindings WHERE tenant_id={h.Tenant} AND environment_id={env}
              AND location_id={key} AND product_code={product}
            """));
        probe.BeforeMembership=async ()=>
        {
            if(probe.MembershipTransactions.Count==1)
                Assert.Equal(1,await peer.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO cp6_stock_move_v1.writer_bindings VALUES({h.Tenant},{env},{key},{location.WarehouseCode},{location.LocationCode},{product})
                    """));
        };
        Assert.Equal("CANCELLED_NO_EFFECT",(await f.Owner.ExecutionAsync(id,"stop",cmd)).Lifecycle);
        Assert.Equal(2,probe.MembershipTransactions.Distinct().Count());
        var original=await f.Owner.StockOperationAsync(id,cmd.Command.CommandKey);
        var changed=cmd with{Command=cmd.Command with{Reason="封闭键异体"}};
        Assert.Equal(409,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>f.Owner.ExecutionAsync(id,"stop",changed))).Status);
        await RevokePhysicalGrant(h,"wms-transfer-request","query");
        foreach(var input in new[]{cmd,changed})
        {
            var denied=await Assert.ThrowsAsync<OrderPriceCorrectionException>(()=>f.Owner.ExecutionAsync(id,"stop",input));
            Assert.Equal(404,denied.Status);Assert.Equal("STOCK_ORIGINAL_NOT_FOUND",denied.Message);
        }
        await EngineeringAction(h,"wms-transfer-request","query");
        Assert.Equal(Hash(original),Hash(await f.Owner.StockOperationAsync(id,cmd.Command.CommandKey)));
        Assert.Equal(1,await h.Db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM cp6_stock_move_v1.decisions WHERE tenant_id={h.Tenant}").SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task StockProfile_registered_IN_birth_queries_replays_and_conflicts_share_receipt_and_stock_read_gates()
    {
        await using var h=await Seed();
        var f=await PhysicalReturnSetup(h,false);var app=f.Approval.Application.ApplicationId;
        var prepared=await PreparePhysical(f);var input=PhysicalAction(prepared);var key=Guid.NewGuid();
        var original=await f.Owner.CommitPhysicalReturnAsync(app,prepared.Work.WorkId,key,input);
        var different=input with{Reason="修改原正文"};
        async Task Hidden(Func<Task> read)
        {
            var failure=await Assert.ThrowsAsync<OrderPriceCorrectionException>(read);
            Assert.Equal(404,failure.Status);Assert.Equal("STOCK_ORIGINAL_NOT_FOUND",failure.Message);
        }
        await Hidden(()=>f.Owner.QueryPhysicalCommandAsync(new(app,Guid.NewGuid())));
        await Hidden(()=>f.Owner.QueryPhysicalCommandAsync(new(Guid.NewGuid(),key)));
        Assert.Equal(409,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            ()=>f.Owner.CommitPhysicalReturnAsync(app,prepared.Work.WorkId,key,different))).Status);
        var coordinates=Assert.Single(FormalCoordinates(h).WarehouseSites);
        var settings=new Dictionary<string,string>{
            ["ScopeAuthorization__EnvironmentId"]=ScopeEnvironment.ToString(),["QualitySpecification__EvidenceMode"]="DEMO",
            ["RmaApplication__WarehouseSites__0__TenantId"]=h.Tenant.ToString(),
            ["RmaApplication__WarehouseSites__0__WarehouseId"]=coordinates.WarehouseId.ToString(),
            ["RmaApplication__WarehouseSites__0__SiteId"]=coordinates.SiteId.ToString()
        };
        await using var host=await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!,settings);
        var session=await DocumentReviewerLogin(host,h,h.User);
        var queryRoute="api/wms/rma/v1/physical/commands/query";
        var writeRoute="api/wms/rma/v1/applications/"+app+"/physical/works/"+prepared.Work.WorkId+"/commit";
        async Task<byte[]> Send(string route,object body,Guid? command,HttpStatusCode expected)
        {
            using var response=await host.Send(FormalRequest(session,HttpMethod.Post,route,body,command));
            Assert.Equal(expected,response.StatusCode);return await response.Content.ReadAsByteArrayAsync();
        }
        var missing=await Send(queryRoute,new RmaPhysicalCommandQueryV1(app,Guid.NewGuid()),null,HttpStatusCode.NotFound);
        var savedBytes=await Send(queryRoute,new RmaPhysicalCommandQueryV1(app,key),null,HttpStatusCode.OK);
        foreach(var resource in new[]{"wms-stock","wms-inbound-receipt"})
        {
            await RevokePhysicalGrant(h,resource,"query");
            await Hidden(()=>f.Owner.QueryPhysicalCommandAsync(new(app,key)));
            await Hidden(()=>f.Owner.CommitPhysicalReturnAsync(app,prepared.Work.WorkId,key,input));
            await Hidden(()=>f.Owner.CommitPhysicalReturnAsync(app,prepared.Work.WorkId,key,different));
            Assert.Equal(missing,await Send(queryRoute,new RmaPhysicalCommandQueryV1(app,key),null,HttpStatusCode.NotFound));
            Assert.Equal(missing,await Send(writeRoute,different,key,HttpStatusCode.NotFound));
            await EngineeringAction(h,resource,"query");
            Assert.Equal(savedBytes,await Send(queryRoute,new RmaPhysicalCommandQueryV1(app,key),null,HttpStatusCode.OK));
            Assert.Equal(FormalJson(original),FormalJson((await f.Owner.QueryPhysicalCommandAsync(new(app,key))).Value!));
        }
        var pool=Assert.Single(original.Results[0].StockResult.Result!.PoolVersions).PoolId;
        var poolRows=h.Db.Stocks.IgnoreQueryFilters().Where(s=>s.TenantId==h.Tenant && s.Id==pool);
        var directDelete=await Assert.ThrowsAsync<PostgresException>(()=>poolRows.ExecuteUpdateAsync(set=>set.SetProperty(s=>s.IsDeleted,true)));
        Assert.Equal("P0001",directDelete.SqlState);
        Assert.Equal("STOCK_REGISTERED_POSTING_REQUIRED",directDelete.MessageText);

        // 通过普通库存部门范围撤回单个池的读权，回执引用的库存流水仍可读。
        var admin=await RegisteredReturnDepartments(h);
        var permissions=StandaloneAdmin(h,admin);
        var recorded=(await permissions.ReadAsync(_=>Task.FromResult(h.User),default)).Mappings;
        var stocks=await h.Db.Stocks.AsNoTracking().Select(s=>s.Id).ToArrayAsync();
        var transactions=await h.Db.StockTransactions.AsNoTracking().Select(s=>s.Id).ToArrayAsync();
        foreach(var (kind,objectId) in stocks.Select(id=>("stock",id)).Concat(transactions.Select(id=>("stock-transaction",id))))
        {
            var binding=recorded.SingleOrDefault(m=>m.ObjectKind==kind && m.ObjectId==objectId);
            if(binding==null) await BindStandalone(h,admin,kind,objectId);
            else if(!binding.Enabled || binding.DepartmentId!=admin.Child)
                await SaveStandalone(h,admin,(await StandaloneCommand(h,admin,kind,objectId,binding.Id)) with {Enabled=true});
        }
        var scope=await h.Db.Sys_RoleDataScopes.AsTracking().SingleOrDefaultAsync(s=>s.RoleId==72 && s.ResourceKey=="wms-stock");
        if(scope==null)
        {
            scope=new(){RoleId=72,ResourceKey="wms-stock"};
            h.Db.Sys_RoleDataScopes.Add(scope);
        }
        scope.ScopeType=4;
        scope.CustomDeptIds=admin.Child.ToString();
        await h.Db.SaveChangesAsync();
        h.Db.ChangeTracker.Clear();
        Assert.Equal(savedBytes,await Send(queryRoute,new RmaPhysicalCommandQueryV1(app,key),null,HttpStatusCode.OK));
        var bindingId=(await permissions.ReadAsync(_=>Task.FromResult(h.User),default)).Mappings.Single(m=>m.ObjectKind=="stock" && m.ObjectId==pool).Id;
        await SaveStandalone(h,admin,(await StandaloneCommand(h,admin,"stock",pool,bindingId)) with {Enabled=false});
        Assert.Equal(missing,await Send(queryRoute,new RmaPhysicalCommandQueryV1(app,key),null,HttpStatusCode.NotFound));
        Assert.Equal(missing,await Send(writeRoute,input,key,HttpStatusCode.NotFound));
        Assert.Equal(missing,await Send(writeRoute,different,key,HttpStatusCode.NotFound));
        await SaveStandalone(h,admin,(await StandaloneCommand(h,admin,"stock",pool,bindingId)) with {Enabled=true});
        Assert.Equal(savedBytes,await Send(queryRoute,new RmaPhysicalCommandQueryV1(app,key),null,HttpStatusCode.OK));
        Assert.Equal(FormalJson(original),FormalJson(await f.Owner.CommitPhysicalReturnAsync(app,prepared.Work.WorkId,key,input)));
        Assert.Single(await h.Db.InboundReceipts.AsNoTracking().ToArrayAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task StockProfile_HTTP_hidden_original_replay_and_conflict_match_missing_then_restore_all_bytes()
    {
        await using var h=await Seed();
        var f=await RepExecutionSetup(h);var request=Manual(f.Observation,amount:"2");
        var order=await f.Owner.CreateDraftAsync(request with{Input=request.Input with{Remarks="库存原键披露验收"}});
        var id=Guid.Parse(order.Ref.Id);
        await f.Owner.PrepareAsync(id,CurrentCommand(order));order=await f.Owner.OrderAsync(id);
        order=await f.Owner.PrepareTransferAsync(id,CurrentCommand(order));
        order=await f.Reviewer.ExecutionAsync(id,"approve",Exec(order));
        order=await f.Owner.ExecutionAsync(id,"dispatch",Exec(order));
        var cmd=Exec(order);
        var moved=await f.Owner.ExecutionAsync(id,"complete",cmd);
        var settings=await DocumentHostSettings(new());
        await using var host=await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!,settings);
        var session=await Login(host,h);
        var path="/api/wms/replenish/v1/orders/"+id;
        var read=path+"/stock-operations/"+cmd.Command.CommandKey;
        async Task<byte[]> Request(HttpMethod method,string route,object? body,HttpStatusCode expected)
        {
            using var response=await host.Send(OperationsRequest(session,method,route,body));
            Assert.Equal(expected,response.StatusCode);
            return await response.Content.ReadAsByteArrayAsync();
        }
        var operation=(await f.Owner.StockIntent(id,cmd.Command.CommandKey,h.User,default)).Input.OperationId;
        var stockPath="/api/wms/stock/profile/v1/orders/"+id+"/operations/";
        var stockRead=stockPath+operation;
        var generic="/api/wms/replenish/v1/operations/"+cmd.Command.CommandKey;
        var stockOriginal=await Request(HttpMethod.Get,stockRead,null,HttpStatusCode.OK);
        var original=await Request(HttpMethod.Get,read,null,HttpStatusCode.OK);
        Assert.Equal(original,await Request(HttpMethod.Get,generic,null,HttpStatusCode.OK));
        var absent=await Request(HttpMethod.Get,path+"/stock-operations/"+Guid.NewGuid(),null,HttpStatusCode.NotFound);
        var conflict=cmd with {Command=cmd.Command with{Reason="原键异体"}};
        await Request(HttpMethod.Post,path+"/complete",conflict,HttpStatusCode.Conflict);
        Assert.Equal(absent,await Request(HttpMethod.Get,stockPath+Guid.NewGuid(),null,HttpStatusCode.NotFound));
        await RevokePhysicalGrant(h,"wms-stock","query");
        Assert.Equal(absent,await Request(HttpMethod.Get,stockRead,null,HttpStatusCode.NotFound));
        Assert.Equal(absent,await Request(HttpMethod.Get,generic,null,HttpStatusCode.NotFound));
        Assert.Equal(absent,await Request(HttpMethod.Post,path+"/complete",conflict,HttpStatusCode.NotFound));
        await EngineeringAction(h,"wms-stock","query");
        h.Db.Sys_RoleFieldPerms.Add(new(){RoleId=72,ResourceKey="wms-replenish",FieldName="Remarks",Access=3});
        await h.Db.SaveChangesAsync();h.Db.ChangeTracker.Clear();
        Assert.Equal(absent,await Request(HttpMethod.Get,read,null,HttpStatusCode.NotFound));
        Assert.Equal(absent,await Request(HttpMethod.Post,path+"/complete",conflict,HttpStatusCode.NotFound));
        await h.Db.Sys_RoleFieldPerms.Where(x=>x.RoleId==72 && x.ResourceKey=="wms-replenish" && x.FieldName=="Remarks").ExecuteDeleteAsync();
        var grants=await h.Db.WmsRoleScopes.AsNoTracking().Where(s=>s.RoleId==72).ToArrayAsync();
        Assert.NotEmpty(grants);
        Assert.Equal(grants.Length,await h.Db.WmsRoleScopes.Where(s=>s.RoleId==72).ExecuteDeleteAsync());
        Assert.Equal(absent,await Request(HttpMethod.Get,read,null,HttpStatusCode.NotFound));
        Assert.Equal(absent,await Request(HttpMethod.Post,path+"/complete",cmd,HttpStatusCode.NotFound));
        Assert.Equal(absent,await Request(HttpMethod.Post,path+"/complete",conflict,HttpStatusCode.NotFound));
        h.Db.WmsRoleScopes.AddRange(grants);await h.Db.SaveChangesAsync();h.Db.ChangeTracker.Clear();
        Assert.Equal(original,await Request(HttpMethod.Get,read,null,HttpStatusCode.OK));
        Assert.Equal(stockOriginal,await Request(HttpMethod.Get,stockRead,null,HttpStatusCode.OK));
        await Request(HttpMethod.Post,path+"/complete",cmd,HttpStatusCode.OK);
        Assert.Equal("MOVED",moved.Lifecycle);

        await using var foreign=await Seed();await RepExecutionSetup(foreign);
        var foreignSession=await Login(host,foreign);
        async Task<byte[]> Foreign(string route)
        {
            using var response=await host.Send(OperationsRequest(foreignSession,HttpMethod.Get,route));
            Assert.Equal(HttpStatusCode.NotFound,response.StatusCode);return await response.Content.ReadAsByteArrayAsync();
        }
        Assert.Equal(absent,await Foreign(read));
        Assert.Equal(absent,await Foreign(stockRead));
    }
}
