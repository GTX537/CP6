using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private sealed class ControlLocks : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
    {
        internal int Count;
        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> NonQueryExecutingAsync(
            System.Data.Common.DbCommand command, Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData data,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result, CancellationToken ct = default)
        {
            if (command.CommandText.Contains("LOCK TABLE cp6_mobile_work_v3.entries")) Count++;
            return ValueTask.FromResult(result);
        }
    }

    [TenantManagementPostgresTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WP1025_writer_lock_once_and_savepoint_reacquisition(bool reverse)
    {
        var locks = new ControlLocks();
        await using var h = await Seed(locks);
        var db = h.Db;
        await using var tx = await db.Database.BeginTransactionAsync();
        await AuthenticationCompletionGateV1.AcquireAsync(db);
        await tx.CreateSavepointAsync("before_gate");
        var prepare = new FeatureGate(db,ScopeEnvironment);
        var verify = new FeatureGate(db,ScopeEnvironment);
        Assert.True(await (reverse ? verify : prepare).Installed(default));
        Assert.True(await (reverse ? prepare : verify).Installed(default));
        Assert.Equal(1,locks.Count);
        await tx.RollbackToSavepointAsync("before_gate");
        Assert.True(await verify.Installed(default));
        Assert.Equal(2,locks.Count);
        db.LabelJobs.Add(new() { WarehouseCd="W1",JobNo="SIM-STAGED-JOB",OperationId=Guid.NewGuid(),TemplateName="SIM" });
        await db.SaveChangesAsync();
        Assert.False(await prepare.Installed(default));
        await tx.RollbackAsync();
    }
    [CurrentPermissionPostgresFact]
    public async Task WP1025_serialization_at_final_delegation_retries_entire_command_once()
    {
        await using var h = await RoleScopeSeed();
        var hook = new CommandHook();
        await using var bound = server.ContextForDatabase(TenantManagementPostgresFixture.Database,
            new TenantContext { CurrentTenantId=h.Tenant }, null, hook);
        var owner = ScopeService(h with { Db = bound },h.User);
        var input = ScopeCommand(await owner.ScopeAsync(73),new ControlGrant("W2",""));
        var calls = 0;
        hook.Before = statement =>
        {
            if (statement.CommandText.Contains("FROM cp6_authentication_v1.wms_delegations") && ++calls == 2)
                throw new Npgsql.PostgresException("模拟序列化冲突","ERROR","ERROR","40001");
            return Task.CompletedTask;
        };
        var result = await owner.ReplaceScopeAsync(73,input);
        Assert.Equal(4,calls);
        Assert.Equal("APPLIED",result.Code);
        Assert.Equal("W1",Assert.Single(result.Before!).WarehouseCd);
        Assert.Equal(1,await h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_wms_ctrl_v3.scope_events
            WHERE tenant_id={h.Tenant} AND operation_id={input.OperationId}
            """).SingleAsync());
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1025_real_mobile_source_target_read_recovery_and_missing_writer()
    {
        await using var h = await Seed();
        var db = h.Db;
        await SeedMobileOwner(h);
        var service = MobileV2(h,await GrantMobile(h));
        var original = WorkBody(WorkCreate(Guid.NewGuid(),Guid.NewGuid()));
        var accepted = await service.ExecuteWorkAsync(null,original,null);
        await db.WmsRoleScopes.ExecuteUpdateAsync(s => s.SetProperty(r => r.AreaCd,"TARGET"));
        Assert.Empty(await service.ListWorkAsync(1,false));
        Assert.Equal(0,(await service.GetAnalyticsAsync(new())).Created);
        await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            service.ExecuteWorkAsync(null,WorkBody(WorkCreate(Guid.NewGuid(),Guid.NewGuid())),null));
        await db.WmsRoleScopes.ExecuteDeleteAsync();
        Assert.Empty(await service.ListWorkAsync(1,false));
        Assert.Equal(0,(await service.GetAnalyticsAsync(new())).Created);
        Assert.Equal(404,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            service.WorkOriginalAsync(accepted.OperationId))).Status);
        db.WmsRoleScopes.Add(new(){ RoleId=72,WarehouseCd="W1",AreaCd="*" });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            await AuthenticationCompletionGateV1.AcquireAsync(db);
            var gate = new FeatureGate(db, ScopeEnvironment);
            Assert.True(await gate.Installed(default));
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE cp6_mobile_work_v3.entries DISABLE TRIGGER control_admission");
            Assert.False(await gate.Installed(default));
            await tx.RollbackAsync();
        }
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_wms_ctrl_v3.gates(tenant_id,environment_id,warehouse,change_id,operation_id,head,
                state,block_move,block_serial,original)
            VALUES ({h.Tenant},{ScopeEnvironment},'W1',{Guid.NewGuid()},{Guid.NewGuid()},{Guid.NewGuid()},
                'SUCCESSOR_CONTROL_BOUND',true,true,convert_to('SIMULATED-STORED-CLOSED-EPOCH','UTF8'))
            """);
        Assert.Equal(accepted.OperationId,(await service.ExecuteWorkAsync(null,original,null)).OperationId);
        Assert.Equal(accepted.Task.Tag,(await service.WorkOriginalAsync(accepted.OperationId)).Task.Tag);
        Assert.Equal("FEATURE-DRAIN-REQUIRED",(await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            service.ExecuteWorkAsync(null,WorkBody(WorkCreate(Guid.NewGuid(),Guid.NewGuid())),null))).Message);
        Assert.Empty(await db.StockTransactions.AsNoTracking().ToArrayAsync());
    }
    [CurrentPermissionPostgresFact]
    public async Task WP1025_delegation_uncommitted_savepoint_release_and_rollback_are_not_authority()
    {
        await using var h = await RoleScopeSeed();
        var actor = Guid.NewGuid();
        var iam = new IamAdministrationV1(h.Db,new AssetPermissions(h.Db,actor),
            new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider());
        var source = new IamScopeAuthorityPort(h.Db,iam);
        await using var peer = server.Context(new TenantContext { CurrentTenantId=h.Tenant });
        await using (var tx = await h.Db.Database.BeginTransactionAsync())
        {
            await tx.CreateSavepointAsync("original");
            await SimulateDelegation(h,actor);
            Assert.Null(await source.ReadAuthority(actor,73,default));
            await tx.RollbackToSavepointAsync("original");
            Assert.Null(await source.ReadAuthority(actor,73,default));
            await SimulateDelegation(h,actor);
            await tx.ReleaseSavepointAsync("original");
            Assert.Null(await source.ReadAuthority(actor,73,default));
            Assert.False(await peer.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_authentication_v1.wms_delegations
                    WHERE tenant_id={h.Tenant} AND actor_id={actor}) AS "Value"
                """).SingleAsync());
            await tx.RollbackAsync();
        }
        await using var after = await h.Db.Database.BeginTransactionAsync();
        Assert.Null(await source.ReadAuthority(actor,73,default));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1025_scope_404_identical_after_revoke_for_real_missing_and_uppercase_operation()
    {
        await using var h = await RoleScopeSeed();
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!);
        var actor = await Login(host,h);
        var service = ScopeService(h,h.User);
        var frame = await service.ScopeAsync(73);
        var command = ScopeCommand(frame, new ControlGrant("W2",""));
        const string path = "api/wms/controls/role-scopes/73";
        using var saved = await host.Send(OperationsRequest(actor,HttpMethod.Put,path,command));
        Assert.Equal(System.Net.HttpStatusCode.OK,saved.StatusCode);
        Task<HttpResponseMessage> Read(Guid id) => host.Send(OperationsRequest(actor,HttpMethod.Get,
            path + "/operations/" + id.ToString("D").ToUpperInvariant()));
        using var current = await Read(command.OperationId);
        Assert.Equal(System.Net.HttpStatusCode.OK,current.StatusCode);
        using var absent = await Read(Guid.NewGuid());
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_authentication_v1.wms_delegations SET revoked=true,revocation=2 WHERE tenant_id={h.Tenant}
            """);
        using var revoked = await Read(command.OperationId);
        Assert.Equal(System.Net.HttpStatusCode.NotFound,absent.StatusCode);
        Assert.Equal(absent.StatusCode,revoked.StatusCode);
        Assert.Equal(await absent.Content.ReadAsByteArrayAsync(),await revoked.Content.ReadAsByteArrayAsync());
    }
    [CurrentPermissionPostgresFact]
    public async Task WP1025_two_managers_one_revision_one_winner()
    {
        await using var h = await RoleScopeSeed();
        var peer = Guid.NewGuid();
        h.Db.Sys_Users.Add(new() { Id=peer,RoleId=72,Enable=true,UserName="SIMULATED-SECOND-MANAGER" });
        await h.Db.SaveChangesAsync();
        await SimulateDelegation(h, peer);
        await using var other = server.Context(new TenantContext { CurrentTenantId=h.Tenant });
        var a = ScopeService(h,h.User);
        var b = ScopeService(h with { Db = other },peer);
        var first = ScopeCommand(await a.ScopeAsync(73),new ControlGrant("W2",""));
        var second = ScopeCommand(await b.ScopeAsync(73),new ControlGrant("W1",""));
        Assert.Equal(first.ExpectedRevision,second.ExpectedRevision);
        var pair = await Task.WhenAll(a.ReplaceScopeAsync(73,first),b.ReplaceScopeAsync(73,second));
        var winner = Assert.Single(pair,x=>x.Code=="APPLIED");
        Assert.Single(pair,x=>x.Code=="SCOPE-REVISION-CONFLICT");
        Assert.Equal(winner.After,(await a.ScopeAsync(73)).GrantItems);
    }
    private static WmsRoleScopeService ScopeService(Harness h, Guid actor)
        => new(h.Db, new(h.Db, new AssetPermissions(h.Db, actor), new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider()),
            new(_ => Task.FromResult(actor), _ => Task.CompletedTask));

    private static Task SimulateDelegation(Harness h, Guid actor, int role = 73, bool onlyB = false)
    {
        var items = onlyB ? """[{"warehouseCd":"W2","areaCd":""}]""" :
            """[{"warehouseCd":"W1","areaCd":""},{"warehouseCd":"W2","areaCd":""}]""";
        return h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_authentication_v1.wms_delegations
              (tenant_id,actor_id,role_id,source,id,revision,revocation,grants,valid_from,valid_until)
            VALUES ({h.Tenant},{actor},{role},'SYS-IAM/SIMULATED-WP10-25',{Guid.NewGuid()},1,1,
                {items}::jsonb,clock_timestamp()-interval '1 hour',clock_timestamp()+interval '2 hours')
            """);
    }

    private static ControlCommand<ScopeBody> ScopeCommand(ScopeContext current, params ControlGrant[] grants)
        => new(WmsControl.Contract, Guid.NewGuid(), $"role/{current.RoleId}", current.ScopeRevision,
            new(current.RoleRef, grants, current.IamEpoch, current.DelegationRef!, new("CHANGE", "隔离模拟整组替换")));

    [CurrentPermissionPostgresFact]
    public async Task WP1025_scope_union_duplicate_revoke_self_and_exact_recovery()
    {
        await using var h = await RoleScopeSeed();
        var db = h.Db;
        var other = Guid.NewGuid();
        db.Sys_Users.Add(new() { Id = other, RoleId = 72, Enable = true, UserName = "SIMULATED-B-ONLY" });
        await db.SaveChangesAsync();
        await SimulateDelegation(h, other, onlyB: true);
        var full = ScopeService(h, h.User);
        var onlyB = ScopeService(h, other);
        var basis = await full.ScopeAsync(73);
        var command = ScopeCommand(basis, new ControlGrant("W2", ""));
        var prior = await RoleScopeWriteSet(h);
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => onlyB.ScopeAsync(73))).Status);
        var issuer = new IamAdministrationV1(db,new AssetPermissions(db,other),
            new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider());
        var b = await issuer.ExecuteAsync("pub-data-scope:edit",_=>Task.FromResult(other),
            (actor,t)=>new IamScopeAuthorityPort(db,issuer).ReadAuthority(actor,73,t),default);
        Assert.NotNull(b);
        var limited = command with { OperationId=Guid.NewGuid(),
            Body = command.Body with { ExpectedIamEpoch=b.Epoch,DelegationRef=b.Reference } };
        var denied = await onlyB.ReplaceScopeAsync(73, limited);
        Assert.Equal("SCOPE-DELEGATION-DENIED", denied.Code);
        Assert.Equal(404,(await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => full.ReplaceScopeAsync(73, limited))).Status);
        Assert.Equal(prior, await RoleScopeWriteSet(h));
        Assert.Equal("SCOPE-DELEGATION-DENIED", (await full.ReplaceScopeAsync(1,
            command with { OperationId = Guid.NewGuid(), TargetKey = "role/1" })).Code);
        Assert.Equal(2, await db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_wms_ctrl_v3.scope_events
            WHERE tenant_id={h.Tenant} AND outcome='SCOPE-DELEGATION-DENIED'
            """).SingleAsync());
        var self = await full.ScopeAsync(72);
        var invalid = await full.ReplaceScopeAsync(72, ScopeCommand(self, new ControlGrant("OTHER", "")));
        Assert.Equal("SCOPE-DELEGATION-DENIED", invalid.Code);
        var wrong = await full.ReplaceScopeAsync(72, ScopeCommand(self) with { ExpectedRevision = basis.ScopeRevision });
        Assert.Equal("SCOPE-REVISION-CONFLICT", wrong.Code);
        var result = await full.ReplaceScopeAsync(73, command);
        Assert.Equal("APPLIED", result.Code);
        Assert.Equal("W1", result.Before!.Single().WarehouseCd);
        Assert.Equal("W2", result.After!.Single().WarehouseCd);
        Assert.Equal(result.ScopeRevision, (await full.ReplaceScopeAsync(73, command)).ScopeRevision);
        Assert.Equal(409, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => full.ReplaceScopeAsync(73,
            command with { Body = command.Body with { GrantItems = [] } }))).Status);
        Assert.Equal(result.ScopeRevision, (await full.ScopeOriginalAsync(73, command.OperationId)).ScopeRevision);
        await SimulateDelegation(h, h.User);
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => full.ScopeAsync(73))).Status);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_authentication_v1.wms_delegations SET revoked=true, revocation=2
            WHERE tenant_id={h.Tenant} AND actor_id={h.User} AND role_id=73
            """);
        Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => full.ScopeOriginalAsync(73, command.OperationId))).Status);
        Assert.Equal("W2", (await db.WmsRoleScopes.AsNoTracking().SingleAsync(x => x.RoleId == 73)).WarehouseCd);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1025_scope_final_recheck_and_legacy_unversioned_denied()
    {
        await using var h = await RoleScopeSeed();
        var service = ScopeService(h, h.User);
        var command = ScopeCommand(await service.ScopeAsync(73), new ControlGrant("W2", ""));
        var before = await RoleScopeWriteSet(h);
        Assert.Equal(428, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
            () => service.ReplaceAsync(73, RoleScopeInput(), null))).Status);
        await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_authentication_v1.wms_delegations SET revocation=revocation+1
            WHERE tenant_id={h.Tenant} AND actor_id={h.User} AND role_id=73
            """);
        Assert.Equal("SCOPE-DELEGATION-DENIED", (await service.ReplaceScopeAsync(73, command)).Code);
        Assert.Equal(before, await RoleScopeWriteSet(h));
        var hook = new CommandHook();
        await using var bound = server.ContextForDatabase(TenantManagementPostgresFixture.Database,
            new TenantContext { CurrentTenantId = h.Tenant }, null, hook);
        var racing = new WmsRoleScopeService(bound, new(bound, new AssetPermissions(bound, h.User),
            new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider()),
            new(_ => Task.FromResult(h.User), _ => Task.CompletedTask));
        var current = ScopeCommand(await racing.ScopeAsync(73), new ControlGrant("W2", ""));
        var seen = 0;
        hook.Before = async statement =>
        {
            if (!statement.CommandText.Contains("FROM cp6_authentication_v1.wms_delegations") || ++seen != 2) return;
            await bound.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE cp6_authentication_v1.wms_delegations SET revoked=true, revocation=revocation+1
                WHERE tenant_id={h.Tenant} AND actor_id={h.User} AND role_id=73
                """);
        };
        Assert.Equal(409, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => racing.ReplaceScopeAsync(73, current))).Status);
        Assert.Equal(2, seen);
        Assert.Equal(before, await RoleScopeWriteSet(h));
    }
}
