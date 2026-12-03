using System.Data;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace CP6.Core.Services.Integration;

public sealed partial class OperationsOwnerV1
{
    internal async Task<(T Result,StockResourcePlan Plan,StockLockReceipt Receipt)> ExecuteStockProfileAsync<T>(
        string action, Guid environment, Func<Guid,CancellationToken,Task<StockProfileIntent>> discover,
        Func<OperationsAccessV1,CancellationToken,Task<T>> effect, CancellationToken ct)
    {
        if(!db.Database.IsNpgsql() || db.Database.CurrentTransaction!=null || System.Transactions.Transaction.Current!=null ||
            db.ChangeTracker.HasChanges() || environment==Guid.Empty || action is not ("execute" or "cancel"))
            throw StockProfileRegistryV1.NativeRequired();
        var tracked=db.ChangeTracker.Entries().Select(e=>e.Entity).ToHashSet(ReferenceEqualityComparer.Instance);
        IDbContextTransaction? tx=null;
        StockProfileExecutorV1? executor=null;
        await db.Database.OpenConnectionAsync(ct);
        try
        {
            var subject=await currentActor(ct);
            // 首次读只发现闭包。不能以这次的授权或数量作为提交决定。
            var before=await AuthorityCoreAsync(Replenish,action,subject,false,ct);
            var cut=await StockProfileSourceV1.Capture(db,await discover(subject,ct),ct);
            executor=await StockProfileExecutorV1.Begin(db,cut,ct);
            tx=executor.Outer;
            await executor.Acquire(executor.Plan,ct);
            var current=await StockProfileSourceV1.Capture(db,await discover(subject,ct),ct);
            await executor.Validate(current,new StockDirectMoveV1(db,environment,this),ct);
            var authority=await AuthorityCoreAsync(Replenish,action,subject,false,ct);
            RequireUnchangedAuthority(before,authority);
            var access=new OperationsAccessV1(db,this,authority){HoldsWriteFence=true};
            var scope=await StockScope(environment,ct);
            access.AtCommit(async token=>
            {
                if(await StockScope(environment,token)!=scope)throw StockProfileRegistryV1.Changed();
            });
            if(http.HttpContext is {} request)request.Items[AuditEvidenceV1.PermissionVersionItem]=authority.Source.SourcePermissionVersion;
            var result=await effect(access,ct);
            await ValidateFinalAuthorityAsync(access,subject,ct);
            var receipt=await executor.Commit(db,tx,ct);
            return(result,executor.Plan,receipt);
        }
        catch(Exception error)
        {
            Exception? rollback=null;
            if(tx!=null)try{await tx.RollbackAsync(CancellationToken.None);}catch(Exception failure){rollback=failure;}
            var conflict=error.GetBaseException() is PostgresException {SqlState:"40001" or "40P01"};
            if(executor?.CommitSent==true && conflict)throw;
            if(executor?.CommitSent==true || rollback!=null)
                throw new OrderPriceCorrectionException("OPERATIONS_OUTCOME_UNKNOWN",503,rollback==null?error:new AggregateException(error,rollback));
            if(conflict)throw;
            if(IsExpectedOwnerFailure(error,ct))throw;
            throw new OrderPriceCorrectionException("NATIVE_UOW_UNPROVEN",503,error);
        }
        finally
        {
            foreach(var e in db.ChangeTracker.Entries().ToArray())if(!tracked.Contains(e.Entity))e.State=EntityState.Detached;
            if(tx!=null)await tx.DisposeAsync();
            await db.Database.CloseConnectionAsync();
        }
    }

    private async Task<ScopeAuthorizationSnapshotV1> StockScope(Guid environment,CancellationToken ct)
    {
        // 参加者持有 environment 与 fences 的真实关系门，包括环境行或本租户映射不存在的情况。
        if(!StockProfileExecutorV1.Covers(db,"cp6_scope_authorization_v1.fences") ||
           !await db.Database.SqlQueryRaw<bool>("SELECT cp6_scope_authorization_v1.writers_ready() AS \"Value\"").SingleAsync(ct))
            throw StockProfileRegistryV1.Unproven();
        var bound=await db.Database.SqlQueryRaw<Guid?>("SELECT environment_id AS \"Value\" FROM cp6_scope_authorization_v1.environment WHERE singleton").SingleOrDefaultAsync(ct);
        if(bound!=null && bound!=environment)throw StockProfileRegistryV1.NativeRequired();
        var row=await db.Database.SqlQuery<ScopeAuthorizationSnapshotV1>($"""
            SELECT tenant_id AS "TenantId",environment_id AS "EnvironmentId",logical_domain AS "LogicalDomain",
                permission_domain AS "PermissionDomain",enabled AS "Enabled",epoch AS "Epoch",row_version AS "RowVersion",
                writer_profile AS "WriterProfile" FROM cp6_scope_authorization_v1.fences
            WHERE tenant_id={db.CurrentTenantId} AND environment_id={environment} AND logical_domain='WF_AUTH'
            """).SingleOrDefaultAsync(ct);
        if(row==null || !row.Enabled || row.WriterProfile!=ScopeAuthorizationFenceV1.NativeWriterProfile)
            throw StockProfileRegistryV1.Unproven();
        return row;
    }
}
