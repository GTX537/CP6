using System.Data;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Erp;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Erp;

public sealed partial class OrderWriteOwnerV1
{
    // 新销售草稿与旧订单共享 IAM、部门写权、原生订单行锁和完成前复核。
    // 响应体中的商业数据也须经过旧详情同一读门。
    internal sealed class DraftAccess(OrderWriteOwnerV1 write, OrderReadOwnerV1 read, OrderReadOwnerV1.Access disclosure,
        Guid? writeTransaction = null)
    {
        private readonly Dictionary<Guid, string> locked = [];
        private Authority? initial;
        private string? action;
        private string? target;
        private readonly List<Func<CancellationToken, Task>> checks = [];

        internal bool OwnsWrite(CP6Context context) => writeTransaction.HasValue && write.Owns(context) &&
            read.Owns(context) && context.Database.CurrentTransaction?.TransactionId == writeTransaction;
        internal void AtCommit(Func<CancellationToken, Task> check) => checks.Add(check);
        internal async Task CheckWrites(CancellationToken ct)
        {
            foreach (var check in checks) await check(ct);
        }

        internal async Task<string> LocateOrder(Guid id, CancellationToken ct)
        {
            var number = await disclosure.Headers.Where(x => x.Id == id).Select(x => x.WebOrderNo)
                .SingleOrDefaultAsync(ct) ?? throw SalesOrderDraftOwnerV1.Missing();
            await read.RequireVisibleRowsAsync(disclosure, number, false, id, ct);
            return number;
        }

        internal async Task LockQuoteOrder(CP6Context context, Guid id, string number, CancellationToken ct)
        {
            if (!OwnsWrite(context)) throw SalesOrderDraftOwnerV1.Missing();
            await OrderSourceFacts.LockNative(context, id, ct);
            await read.RequireVisibleRowsAsync(disclosure, number, false, id, ct);
            locked[id] = number;
        }

        internal Guid Actor => disclosure.SubjectId;
        internal string UserName => initial?.Actor.UserName ?? throw SalesOrderDraftOwnerV1.Missing();
        internal Task<bool> HasReadableOrder(CancellationToken ct) => disclosure.Headers.AnyAsync(ct);

        internal string CreationAuthority => initial is { } grant && action == "add" && grant.Source.SubjectId == Actor
            ? FormalQuoteRulesV1.Digest(new { disclosure.ReadScopeVersion, grant.Source.SourcePermissionVersion,
                grant.Source.RegistryVersion, grant.OrganizationVersion, grant.Scope, grant.Actor.DeptId })
            : throw SalesOrderDraftOwnerV1.Missing();

        internal async Task<string> ReadOrder(Guid id, CancellationToken ct)
        {
            if (locked.TryGetValue(id, out var already)) return already;
            var number = await disclosure.Headers.Where(order => order.Id == id)
                .Select(order => order.WebOrderNo).SingleOrDefaultAsync(ct);
            if (number is null) throw SalesOrderDraftOwnerV1.Missing();
            await read.RequireWholeOrderAsync(disclosure, number, false, ct, id);
            locked.Add(id, number);
            return number;
        }

        internal async Task RequireWrite(string requested, string? number, CancellationToken ct)
        {
            action = requested;
            target = number;
            initial = await write.AuthorityAsync(requested, ct);
            RequireFields(initial, requested);
            if (number is not null) await write.RequireObject(initial, number, false, ct);
        }

        internal async Task CheckCreated(Order order, CancellationToken ct)
        {
            target = order.WebOrderNo;
            await read.RequireWholeOrderAsync(disclosure, target, false, ct, order.Id, alreadyLocked: true);
        }

        internal async Task Final(CancellationToken ct)
        {
            if (action is null || initial is null) return;
            var current = await write.AuthorityAsync(action, ct);
            RequireFields(current, action);
            if (current.Source.SubjectId != Actor ||
                current.Source.SourcePermissionVersion != initial.Source.SourcePermissionVersion ||
                current.Source.RegistryVersion != initial.Source.RegistryVersion ||
                current.OrganizationVersion != initial.OrganizationVersion || current.Scope != initial.Scope ||
                current.Source.TenantExpiresAt <= DateTime.Now)
                throw SalesOrderDraftOwnerV1.Missing();
            if (target is not null) await write.RequireObject(current, target, false, ct);
        }
    }

    internal async Task<T> ExecuteDraftAsync<T>(OrderReadOwnerV1 read, bool write,
        Func<DraftAccess, CancellationToken, Task<T>> body, CancellationToken ct,
        Func<CancellationToken, Task>? plan = null)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, http.HttpContext?.RequestAborted ?? CancellationToken.None);
        ct = linked.Token;
        if (!read.Owns(db) || !db.Database.IsNpgsql() || db.CurrentTenantId == Guid.Empty ||
            db.Database.CurrentTransaction is not null || System.Transactions.Transaction.Current is not null ||
            db.ChangeTracker.HasChanges() || db.ChangeTracker.Entries().Any(e => Business(e.Entity)))
            throw new OrderPriceCorrectionException("AUTHORITY_FENCE_UNAVAILABLE", 503);

        async Task<T> Execute()
        {
            if (plan != null) await plan(ct);
            var original = db.ChangeTracker.Entries().Select(e => e.Entity).ToHashSet(ReferenceEqualityComparer.Instance);
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            var committing = false;
            try
            {
                await AuthenticationCompletionGateV1.AcquireAsync(db, ct);
                DraftAccess? current = null;
                var result = await read.ParticipateOrderReadAsync(async (disclosure, token) =>
                {
                    OrderReadOwnerV1.RequireFullFields(disclosure);
                    var access = current = new DraftAccess(this, read, disclosure, write ? transaction.TransactionId : null);
                    var result = await body(access, token);
                    await access.Final(token);
                    return result;
                }, ct);
                await current!.CheckWrites(ct);
                ct.ThrowIfCancellationRequested();
                committing = true;
                await transaction.CommitAsync(ct);
                return result;
            }
            catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404)
            {
                throw SalesOrderDraftOwnerV1.Missing();
            }
            catch (Exception error) when (Persistence.DatabaseFailureClassifier.Classify(error).SqlState == "40001")
            {
                throw;
            }
            catch (Exception error) when (committing && write)
            {
                throw new OrderPriceCorrectionException("ORDER_DRAFT_OUTCOME_UNKNOWN", 503, error);
            }
            catch (Exception error) when (!OperationsOwnerV1.IsExpectedOwnerFailure(error, ct))
            {
                throw new OrderPriceCorrectionException("AUTHORITY_FENCE_UNAVAILABLE", 503, error);
            }
            finally
            {
                foreach (var entry in db.ChangeTracker.Entries().ToArray())
                    if (!original.Contains(entry.Entity)) entry.State = EntityState.Detached;
            }
        }

        return await EngineeringIterationService.RetrySerialization(Execute, ct, maxAttempts: 3);
    }
}
