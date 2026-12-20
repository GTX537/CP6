using System.Data.Common;
using System.Text.Json;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Wms;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Mes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static MaterialObligationOwnerV1 MaterialPeer(Harness h, MaterialCase x)
    {
        var authority = MaterialAuthority(h);
        return new(h.Db, authority, new StockOperationsService(h.Db,authority,null,x.Restrictions), ScopeFence(h), new("DEMO"),
            (_, receipt, snapshot, _) =>
            {
                Assert.Equal(x.Receipt,receipt);
                Assert.Equal(x.Snapshot.BaselineOriginal,snapshot.BaselineOriginal);
                return Task.CompletedTask;
            }, x.Source);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0805_duplicate_transition_reuses_original_isolates_conflict_and_no_planned_double_count()
    {
        await using var h = await Seed();
        var x = await MaterialScenario(h, "20");
        Task<MaterialApplicationV1?> Deliver(MaterialTransitionV1 t) =>
            x.Authority.ExecuteAsync(OperationsOwnerV1.Mes, "query", true, (a, ct) => MaterialLedgerV1.Apply(h.Db, a, t, ct));
        var transition = x.Head.Transition;
        Assert.Equal(x.Head.Application, await Deliver(transition));
        Assert.Equal(x.Head.Application, await Deliver(transition));
        Assert.Null(await Deliver(transition with { Transferred = transition.Transferred with { Value = "21" } }));
        var count = await h.Db.Database.SqlQuery<int>($"""
            SELECT ((SELECT count(*) FROM cp6_mes_material_v1.wo_lines WHERE tenant_id={h.Tenant})+
                (SELECT count(*) FROM cp6_mes_material_v1.transitions WHERE tenant_id={h.Tenant})+
                (SELECT count(*) FROM cp6_mes_material_v1.applications WHERE tenant_id={h.Tenant})+
                (SELECT count(*) FROM cp6_mes_material_v1.conflicts WHERE tenant_id={h.Tenant}))::int AS "Value"
            """).SingleAsync();
        Assert.Equal(4, count);
        var context = await x.Owner.ContextAsync(x.Id,default);
        Assert.Equal("20",context.Planned.Value);
        Assert.Equal("0",context.Net!.Value);
        Assert.Equal(0.125m,MaterialValuesV1.ConvertStock(1m, x.Source.Plan with { StockDenominator = "8" }));
        Assert.Throws<OrderPriceCorrectionException>(() => MaterialValuesV1.ConvertStock(1m, x.Source.Plan with { StockDenominator = "3" }));
        Assert.NotEmpty(context.Protections);
        Assert.Equal(x.Head.Application,context.Application);
        await using (var tx = await h.Db.Database.BeginTransactionAsync())
        {
            var journal = new MainOwnerOperationJournalV1(h.Db);
            var source = await journal.ReadCommitted(SimulatedMaterialSources.BudgetJournal,x.Receipt.WorkOrderId,default);
            Assert.True(MainOwnerOperationJournalV1.Matches(source!, MaterialValuesV1.Bytes(x.Receipt)));
            Assert.Equal(transition.BusinessDigest,Assert.Single(JsonSerializer.Deserialize<MaterialTransitionV1[]>(source!.Result)!).BusinessDigest);
            await tx.RollbackAsync();
        }
        var plan = x.Source.Plan;
        var selectedRule = Guid.NewGuid();
        var materialUnit = x.Head.Line.Engineering.Occurrence.UnitRef!;
        var alternative = new SubstitutionMaterialV1(new(plan.StockItem.Owner,Guid.Parse(plan.StockItem.Id),
            plan.StockItem.Version,plan.StockItem.Digest), materialUnit);
        var consumption = new SubstitutionConsumptionV1(alternative,"3","2","1","10","32","CEILING",
            materialUnit,"32",materialUnit,"1","1","1","1");
        var candidate = new SubstitutionCandidateV1(selectedRule,plan.Bom,Guid.NewGuid(),"MANDATORY","APPLICABLE",[consumption]);
        var resolution = new SubstitutionResolutionV1("MATCH","隔离的已批准替代",
            new(ConfigurationSubstitutionStoreV1.Owner,Guid.NewGuid(),"1",MaterialValuesV1.Digest(candidate)),
            selectedRule,[candidate],[plan.Bom],[]);
        var chosen = x.Head.Line.Engineering with { Substitution=resolution };
        Assert.Equal(alternative, WorkOrderService.EffectiveMaterial(chosen));
        Assert.Throws<OrderPriceCorrectionException>(() => WorkOrderService.EffectiveMaterial(chosen with
            { Substitution=resolution with { Candidates=[candidate with { Consumption=[consumption with { PerUnitDenominator="0" }] }] } }));
        var unclear = x.Head.Line.Engineering with { Occurrence=x.Head.Line.Engineering.Occurrence with { RoutingOccurrenceId=null },
            OperationOccurrenceIds=[x.Operation,Guid.NewGuid()] };
        Assert.Throws<OrderPriceCorrectionException>(() => WorkOrderService.BindMaterialLines(
            x.Snapshot with { Materials=[unclear] },[plan with { FrozenBindingDigest=MaterialValuesV1.Digest(unclear) }]));
        foreach (var bad in new[] { plan with { OperationId = Guid.NewGuid() },
            plan with { FrozenBindingDigest = new string('b',64) },
            plan with { Specification = plan.Specification with { Owner = "OTHER" } },
            plan with { Bom = plan.Bom with { Version = "2" } },
            plan with { Loss = plan.Loss with { Digest = "" } },
            plan with { Usage = null! }, plan with { StockNumerator = "0" },
            plan with { StockItem = plan.StockItem with { Owner = "other" } },
            plan with { Original = plan.Original with { Value = "40" } } })
            Assert.Throws<OrderPriceCorrectionException>(() => WorkOrderService.BindMaterialLines(x.Snapshot,[bad]));
        foreach (var value in new[] { "0.123456789", "10000000000000", "1e1", "-1", " 2", "" })
            Assert.Equal(400,Assert.Throws<OrderPriceCorrectionException>(() => MaterialValuesV1.Number(value)).Status);
        Assert.Equal(0.00000001m,MaterialValuesV1.Number("0.00000001"));
        var badRequest = context.Request("NET_RESIDUAL","wrong");
        foreach (var bad in new[] { badRequest.BindingRef with { Ref = badRequest.BindingRef.Ref with { Owner = "WO" } },
            badRequest.BindingRef with { Ref = badRequest.BindingRef.Ref with { Id = Guid.NewGuid().ToString() } },
            badRequest.BindingRef with { Ref = badRequest.BindingRef.Ref with { Version = "2" } },
            badRequest.BindingRef with { Digest = new string('0',64) } })
            Assert.Equal("BINDING_MISMATCH",await Denied(() => x.Owner.ReadAsync(x.Id,badRequest with { BindingRef=bad },default),409));
        Assert.Throws<OrderPriceCorrectionException>(() => MaterialObligationOwnerV1.Parse<MaterialReadRequestV1>(
            """{"requestKey":"a","requestKey":"b"}"""u8.ToArray()));
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0805_gap_recovery_late_alias_and_cross_scope_ambiguity_never_seal()
    {
        await using var h = await Seed();
        var x = await MaterialScenario(h);
        async Task<ResidualHandoffV1> Read(string key)
        {
            var c = await x.Owner.ContextAsync(x.Id,default);
            return await x.Owner.ReadAsync(x.Id,c.Request("NET_RESIDUAL",key),default);
        }
        x.Source.Gap = true;
        var incomplete = await Read("gap");
        Assert.False(incomplete.EligibleForFormalSeal);
        Assert.Null(incomplete.InputQuantity);
        Assert.NotEmpty(incomplete.Coverage.MissingScopes);
        x.Source.Gap = false;
        var repaired = await Read("full");
        Assert.True(repaired.EligibleForFormalSeal);
        Assert.Equal("40",repaired.InputQuantity!.Value);
        Assert.Equal(incomplete.CaptureRef,(await x.Owner.OriginalAsync(x.Id,"gap",default)).CaptureRef);
        x.Source.Duplicate = true;
        var duplicate = await Read("duplicate");
        Assert.False(duplicate.EligibleForFormalSeal);
        Assert.Equal("UNKNOWN",duplicate.Knowledge);
        Assert.Null(duplicate.InputQuantity);
        x.Source.Duplicate = false;
        x.Source.Replaced = MaterialProof("MAT","wrong-binding");
        Assert.Equal("OWNER_CUT_UNAVAILABLE",await Denied(() => x.Owner.ContextAsync(x.Id,default),503));
        x.Source.Replaced = null;
        var request = (await x.Owner.ContextAsync(x.Id,default)).Request("NET_RESIDUAL","scope");
        Assert.Equal("SCOPE_MISMATCH",await Denied(() => x.Owner.ReadAsync(x.Id,request with
            { RequestedScope = request.RequestedScope with { ScopeId = "other" } },default),409));
        x.Source.Pending = [new(Guid.NewGuid(),"ISSUE",null,request.RequestedScope with
            { Ranges=[new("piece","60","61")] }, MaterialProof("MES_MAT","disjoint"))];
        Assert.True((await Read("outside")).EligibleForFormalSeal);
        x.Source.Pending = [x.Source.Pending[0] with { Scope = request.RequestedScope }];
        Assert.False((await Read("intersects")).EligibleForFormalSeal);
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0805_final_denial_rolls_back_all_created_originals()
    {
        await using var h = await Seed();
        Assert.Equal("SIMULATED_SOURCE_REVOKED", await Denied(() => MaterialScenario(h, rejectCreation: true),409));
        Assert.False(await h.Db.WorkOrders.AnyAsync());
        Assert.Equal(0L,await h.Db.Database.SqlQuery<long>($"""
            SELECT (SELECT count(*) FROM cp6_mes_material_v1.wo_lines WHERE tenant_id={h.Tenant}) +
                (SELECT count(*) FROM cp6_mes_material_v1.portions WHERE tenant_id={h.Tenant}) +
                (SELECT count(*) FROM cp6_main_owner_v1.operations WHERE tenant_id={h.Tenant}
                  AND (owner LIKE 'Main.Mes.%' OR owner={SimulatedMaterialSources.BudgetJournal})) AS "Value"
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0805_revocation_and_missing_child_share_body_original_and_final_gate()
    {
        await using var h = await Seed();
        var x = await MaterialScenario(h);
        var request = (await x.Owner.ContextAsync(x.Id,default)).Request("NET_RESIDUAL","receipt");
        var saved = await x.Owner.ReadAsync(x.Id,request,default);
        var controller = new WorkOrderController(ManufacturingCreation(h));
        async Task<byte[]> ErrorBody(MaterialObligationOwnerV1 owner, Guid id, string key)
        {
            var r = Assert.IsType<ObjectResult>(await controller.ReadOriginalMaterialResidual(id.ToString("D"), key, owner, default));
            Assert.Equal(404,r.StatusCode);
            return JsonSerializer.SerializeToUtf8Bytes(r.Value);
        }
        var absent = await ErrorBody(x.Owner, x.Id,"never");
        Assert.Equal(absent,await ErrorBody(x.Owner,Guid.NewGuid(),"receipt"));
        x.Source.RejectFinal = true;
        Assert.Equal("NOT_FOUND",await Denied(() => x.Owner.ReadAsync(x.Id, request with { RequestKey="late" },default),404));
        x.Source.RejectFinal = false;
        Assert.Equal(absent,await ErrorBody(x.Owner,x.Id,"late"));
        x.Source.Authorized = false;
        Assert.Equal(absent,await ErrorBody(x.Owner,x.Id,"receipt"));
        Assert.Equal("NOT_FOUND",await Denied(() => x.Owner.ReadAsync(x.Id, request with
            { ExpectedMaterialRevision="2" },default),404));
        x.Source.Authorized = true;
        x.Source.Service = false;
        Assert.Equal(absent,await ErrorBody(x.Owner,x.Id,"receipt"));
        x.Source.Service = true;
        x.Source.HideOriginal = true;
        Assert.Equal(absent,await ErrorBody(x.Owner,x.Id,"receipt"));
        Assert.Equal("NOT_FOUND",await Denied(() => x.Owner.ReadAsync(x.Id,request with { RequestKey="hidden" },default),404));
        x.Source.HideOriginal = false;
        x.Source.Mode = "REAL";
        Assert.Equal(absent,await ErrorBody(x.Owner,x.Id,"receipt"));
        x.Source.Mode = "DEMO";
        var upper = Assert.IsType<ObjectResult>(await controller.ReadOriginalMaterialResidual(x.Id.ToString("D").ToUpperInvariant(),
            "receipt",x.Owner,default));
        Assert.Equal(400,upper.StatusCode);
        await using var other = await Seed();
        foreach (var action in new[] { "query", "material.read", "MAT_MRP_BASIS_READ" })
            await EngineeringAction(other, "mes-work-order", action);
        await RegisterScope(other);
        var foreign = MaterialPeer(other, x);
        Assert.Equal(absent,await ErrorBody(foreign,x.Id,"receipt"));
        Assert.Equal("NOT_FOUND",await Denied(() => foreign.ReadAsync(x.Id, request,default),404));
        await RevokePhysicalGrant(h,"mes-work-order","material.read");
        Assert.Equal(absent,await ErrorBody(x.Owner,x.Id,"receipt"));
        Assert.Equal(1L,await h.Db.Database.SqlQuery<long>($"""
            SELECT count(*) AS "Value" FROM cp6_mes_material_v1.captures
            WHERE tenant_id={h.Tenant} AND capture_id={Guid.Parse(saved.CaptureRef.Ref.Id)}
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0805_same_key_concurrency_confirmed_abort_and_unknown_recover_original()
    {
        var commit = new CommitFault();
        var hook = new CommandHook();
        await using var h = await Seed(commit, hook);
        var x = await MaterialScenario(h);
        var context = await x.Owner.ContextAsync(x.Id,default);
        var intent = context.Request("NET_RESIDUAL","concurrent");
        await using var peer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        var other = MaterialPeer(h with { Db = peer },x);
        var before = await peer.Database.SqlQueryRaw<string>("""SELECT pg_current_snapshot()::text AS "Value" """).SingleAsync();
        var results = await Task.WhenAll(x.Owner.ReadAsync(x.Id,intent,default),other.ReadAsync(x.Id,intent,default));
        Assert.Equal(results[0].CaptureRef,results[1].CaptureRef);
        Assert.True(await peer.Database.SqlQuery<bool>($"""
            SELECT NOT pg_visible_in_snapshot(writer_xid,{before}::pg_snapshot)
                AND pg_visible_in_snapshot(writer_xid,pg_current_snapshot()) AS "Value"
            FROM cp6_mes_material_v1.captures WHERE tenant_id={h.Tenant} AND request_key='concurrent'
            """).SingleAsync());
        foreach (var sqlState in new[] { "40001", "40P01" })
        {
            var attempts = 0;
            hook.Before = async command =>
            {
                if (!command.CommandText.Contains("FROM cp6_mes_material_v1.captures") || ++attempts != 1) return;
                await using var fault = command.Connection!.CreateCommand();
                fault.Transaction = command.Transaction;
                fault.CommandText = sqlState == "40001" ? "DO $$ BEGIN RAISE serialization_failure; END $$"
                    : "DO $$ BEGIN RAISE deadlock_detected; END $$";
                await fault.ExecuteNonQueryAsync();
            };
            await x.Owner.ReadAsync(x.Id,intent with { RequestKey=sqlState },default);
            Assert.Equal(2,attempts);
        }
        hook.Before = null;
        commit.Armed = true;
        var lost = await x.Owner.ReadAsync(x.Id,intent with { RequestKey="lost" },default);
        Assert.False(commit.Armed);
        Assert.Equal(lost.CaptureRef,(await x.Owner.OriginalAsync(x.Id,"lost",default)).CaptureRef);
        Assert.Equal(4L,await h.Db.Database.SqlQuery<long>($"""
            SELECT count(*) AS "Value" FROM cp6_mes_material_v1.captures WHERE tenant_id={h.Tenant}
            """).SingleAsync());
        if (Environment.GetEnvironmentVariable("CP6_PERMISSION_PG_ROOT") is { } root)
            await File.WriteAllBytesAsync(Path.Combine(root, "wp0805-read.json"),
                MaterialValuesV1.Bytes(new { context, intent, handoff=results[0], receipt=x.Receipt }));
    }

    private sealed class MaterialLockCount : DbCommandInterceptor
    {
        internal int Count;
        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("/* material-admission */")) Count++;
            return ValueTask.FromResult(result);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task Wp0805_savepoint_and_second_connection_see_committed_captures_only_and_reacquire_locks()
    {
        var trace = new MaterialLockCount();
        await using var h = await Seed(trace);
        var x = await MaterialScenario(h);
        var context = await x.Owner.ContextAsync(x.Id,default);
        var original = await x.Owner.ReadAsync(x.Id,context.Request("NET_RESIDUAL","first"),default);
        await using var peer = server.Context(new TenantContext { CurrentTenantId = h.Tenant });
        var key = "transfer/" + x.Head.Transition.TransitionId.ToString("D");
        foreach (var reverse in new[] { false, true })
        {
            trace.Count = 0;
            await x.Authority.ExecuteAsync(OperationsOwnerV1.Mes,"query",true,async (a,t) =>
            {
                var tx = h.Db.Database.CurrentTransaction!;
                await tx.CreateSavepointAsync("before_alias",t);
                if (reverse) await MaterialLedgerV1.Lock(h.Db,key,t);
                Assert.Equal(x.Head.Application,await MaterialLedgerV1.Apply(h.Db,a,x.Head.Transition,t));
                if (!reverse) await MaterialLedgerV1.Lock(h.Db,key,t);
                Assert.Equal(1,trace.Count);
                await tx.RollbackToSavepointAsync("before_alias",t);
                await MaterialLedgerV1.Apply(h.Db,a,x.Head.Transition,t);
                Assert.Equal(2,trace.Count);
                return true;
            });
        }
        var raw = MaterialValuesV1.Bytes(context.Request("NET_RESIDUAL","staged"));
        foreach (var release in new[] { false, true })
        {
            await using var tx = await h.Db.Database.BeginTransactionAsync();
            await tx.CreateSavepointAsync("probe");
            // 保存点中的候选写入沿用同一份真实捕获，专测读门，不作为业务成功回执。
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_mes_material_v1.captures(tenant_id,consumer,mapping,request_key,obligation_id,revision,
                    actor_id,capture_id,stock_cut,anchor_pool,request_bytes,request_digest,native_bytes,native_digest,body,digest,source_bytes,source_digest)
                SELECT tenant_id,consumer,mapping,'staged',obligation_id,revision,actor_id,gen_random_uuid(),stock_cut,
                    anchor_pool,{raw},{MaterialValuesV1.Hash(raw)},native_bytes,native_digest,body,digest,source_bytes,source_digest
                FROM cp6_mes_material_v1.captures WHERE tenant_id={h.Tenant} AND capture_id={Guid.Parse(original.CaptureRef.Ref.Id)}
                """);
            Assert.Null(await MaterialLedgerV1.Original(h.Db,"PLANNING","staged",default));
            Assert.Null(await MaterialLedgerV1.Original(peer,"PLANNING","staged",default));
            if (release) await tx.ReleaseSavepointAsync("probe");
            else await tx.RollbackToSavepointAsync("probe");
            Assert.Null(await MaterialLedgerV1.Original(h.Db,"PLANNING","staged",default));
            await tx.RollbackAsync();
            Assert.Null(await MaterialLedgerV1.Original(peer,"PLANNING","staged",default));
        }
    }
}
