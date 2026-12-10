using System.Data;
using CP6.Core.EFDbContext;
using CP6.Core.Persistence;
using CP6.Entity.DomainModels.Sys;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.CrmIdentity;

public sealed class IdentityBootstrapService(CP6Context db, CrmIdentityRuntime runtime)
{
    public async Task InitializeAsync(Guid tenant, CancellationToken cancellationToken = default)
    {
        if (!runtime.Options.Tenants.ContainsKey(tenant)) throw new InvalidOperationException("C02_TENANT_NOT_CONFIGURED");
        if (!db.Database.IsNpgsql())
        {
            await InitializeTransactionAsync(tenant, cancellationToken);
            return;
        }
        if (db.Database.CurrentTransaction is not null)
            throw new InvalidOperationException("C02_BOOTSTRAP_REQUIRES_OWN_TRANSACTION");

        // Bootstrap can be absent. Wait for its owner before starting a Serializable snapshot;
        // an advisory transaction lock acquired after waiting would retain an older snapshot.
        var openedHere = db.Database.GetDbConnection().State != ConnectionState.Open;
        if (openedHere) await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await using var ownership = await DatabaseResourceLocks.TryAcquireSessionAsync(
                db.Database.GetDbConnection(), DatabaseProvider.PostgreSql,
                OwnershipResource(tenant), 30_000, cancellationToken)
                ?? throw new TimeoutException("C02_BOOTSTRAP_LOCK_TIMEOUT");
            // Serialization failures propagate. The bootstrap worker retries the entire command
            // in a new scope/context; neither the writer nor this Serializable transaction retries.
            await InitializeTransactionAsync(tenant, cancellationToken);
        }
        finally
        {
            if (openedHere) await db.Database.CloseConnectionAsync();
        }
    }

    private async Task InitializeTransactionAsync(Guid tenant, CancellationToken cancellationToken)
    {
        // Serialize bootstrap ownership. Existing request writers use the same aggregate locks,
        // so bootstrap can never overwrite a newer committed business snapshot.
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);
        var state = await LockStateAsync(tenant, cancellationToken);
        await IdentitySourceAuthorityV1.EnrollInitialAsync(db, runtime, tenant, state is null, cancellationToken);
        if (state?.CompletedAtUtc is null || state.ContractBundleSha256 != runtime.ContractBundleSha256)
            await CompleteWithinTransactionAsync(tenant, state, preserveExisting: false, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    internal static string OwnershipResource(Guid tenant) => $"cp6:c02:bootstrap:{tenant:N}";

    internal async Task RequireAbsentForLegacyAsync(Guid tenant, CancellationToken ct)
    {
        // 与普通 Bootstrap 使用同一把根锁。若根已忙，当前快照不能在等待后继续作决定。
        if (!await DatabaseResourceLocks.TryAcquireTransactionAsync(db, OwnershipResource(tenant), 0, ct))
            throw new IdentityReadException("C02_SOURCE_BOOTSTRAP_BUSY");
        if (await LockStateAsync(tenant, ct) is not null)
            throw new IdentityReadException("C02_SOURCE_BOOTSTRAP_ALREADY_EXISTS");
    }

    internal Task<DateTimeOffset> CompleteLegacyWithinTransactionAsync(Guid tenant, CancellationToken ct)
        => CompleteWithinTransactionAsync(tenant, null, preserveExisting: true, ct);

    private async Task<CrmIdentityBootstrapState?> LockStateAsync(Guid tenant, CancellationToken cancellationToken)
    {
        var states = db.Database.IsNpgsql()
            ? db.CrmIdentityBootstrapStates.FromSqlInterpolated($"""
                SELECT * FROM crm_identity."Bootstrap" WHERE "TenantId"={tenant} FOR UPDATE
                """)
            : db.CrmIdentityBootstrapStates.FromSqlInterpolated($"SELECT * FROM crm_identity.Bootstrap WITH (UPDLOCK,HOLDLOCK) WHERE TenantId={tenant}");
        return db.Database.IsNpgsql()
            ? await LoadStoredStateAsync(states, tenant, cancellationToken)
            : await states.SingleOrDefaultAsync(cancellationToken);
    }

    private async Task<DateTimeOffset> CompleteWithinTransactionAsync(Guid tenant, CrmIdentityBootstrapState? state,
        bool preserveExisting, CancellationToken cancellationToken)
    {
        state ??= new CrmIdentityBootstrapState { TenantId = tenant };
        if (db.Entry(state).State == EntityState.Detached) db.CrmIdentityBootstrapStates.Add(state);
        state.CompletedAtUtc = null;
        state.ContractBundleSha256 = runtime.ContractBundleSha256;
        // The first cut is one consistent tenant transaction. It publishes full snapshots through
        // the normal writer and is idempotent: unchanged data retains its existing version.
        var targets = new List<string> { $"tenant:{tenant:D}" };
        targets.AddRange((await db.Sys_Users.IgnoreQueryFilters().Where(x => x.TenantId == tenant).Select(x => x.Id).ToArrayAsync(cancellationToken)).Select(x => $"user:{x:D}"));
        targets.AddRange((await db.Sys_Depts.IgnoreQueryFilters().Where(x => x.TenantId == tenant).Select(x => x.Id).ToArrayAsync(cancellationToken)).Select(x => $"department:{x:D}"));
        targets.AddRange((await db.Sys_Roles.IgnoreQueryFilters().Where(x => x.TenantId == tenant).Select(x => x.RoleId).ToArrayAsync(cancellationToken)).Select(x => "permission:" + IdentityEventContracts.RoleSubject(x)));
        // Preserve and refresh known non-token tombstones if a missed pre-enablement delete occurred.
        targets.AddRange(await db.CrmIdentitySnapshots.Where(x => x.TenantId == tenant && !x.AggregateId.StartsWith("token:") && !x.AggregateId.StartsWith("service-principal:"))
            .Select(x => x.AggregateId).ToArrayAsync(cancellationToken));
        var writer = new IdentitySnapshotWriter(db, runtime);
        foreach (var aggregate in targets.Distinct().Order(StringComparer.Ordinal))
        {
            if (preserveExisting) await writer.WriteLegacyBootstrapAsync(tenant, aggregate, cancellationToken);
            else await writer.WriteCurrentAsync(tenant, aggregate, cancellationToken);
        }
        var completed = runtime.Clock.GetUtcNow();
        state.CompletedAtUtc = completed;
        await db.SaveChangesAsync(cancellationToken);
        return completed;
    }

    private async Task<CrmIdentityBootstrapState?> LoadStoredStateAsync(IQueryable<CrmIdentityBootstrapState> states,
        Guid tenant, CancellationToken cancellationToken)
    {
        // FOR UPDATE must refresh the decision facts as well as lock the row. A tracking query
        // would return an earlier completed marker without replacing its values or RowVersion.
        var current = await states.AsNoTracking().SingleOrDefaultAsync(cancellationToken);
        var tracked = db.ChangeTracker.Entries<CrmIdentityBootstrapState>().SingleOrDefault(x => x.Entity.TenantId == tenant);
        if (tracked is not null)
        {
            // Bootstrap owns its transaction; pending caller marker changes are not its work.
            if (tracked.State != EntityState.Unchanged) throw new DbUpdateConcurrencyException("C02_BOOTSTRAP_TRACKING_CONFLICT");
            if (current is null) tracked.State = EntityState.Detached;
            else
            {
                tracked.CurrentValues.SetValues(current);
                tracked.OriginalValues.SetValues(current);
                tracked.State = EntityState.Unchanged;
                return tracked.Entity;
            }
        }
        if (current is not null) db.CrmIdentityBootstrapStates.Attach(current);
        return current;
    }
}
