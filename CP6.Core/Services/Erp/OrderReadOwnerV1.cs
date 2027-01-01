using System.Data;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Erp;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace CP6.Core.Services.Erp;

/// <summary>Repository-owned ordinary Order read/export/download mapping; never a write grant.</summary>
public sealed partial class OrderReadOwnerV1
{
    internal const string MappingVersion = "Main.Order.Read.Owner.v1.1";
    private readonly CP6Context db;
    private readonly IHttpContextAccessor http;
    private readonly Func<CancellationToken, Task<Guid>> currentActor;
    private readonly Func<AuthorizationCatalogSnapshotV1> catalog;

    public OrderReadOwnerV1(CP6Context db, IHttpContextAccessor http, Func<CancellationToken, Task<Guid>> currentActor)
        : this(db, http, currentActor, AuthorizationCatalogV1.Capture) { }
    internal OrderReadOwnerV1(CP6Context db, IHttpContextAccessor http, Func<CancellationToken, Task<Guid>> currentActor,
        Func<AuthorizationCatalogSnapshotV1> catalog)
    { this.db = db; this.http = http; this.currentActor = currentActor; this.catalog = catalog; }
    internal bool Owns(CP6Context context) => ReferenceEquals(db, context);

    // Explicit paths include nested purchase/supply prices: a full edit graph requires both fields.
    private static readonly FieldPermissionMappingV1[] Mappings =
        new[] { FieldPermissionUseV1.Read, FieldPermissionUseV1.Export, FieldPermissionUseV1.Download }
        .SelectMany(use => new[] { "individualUnitPrice", "setUnitPrice", "unitPriceUnit" }
            .Select(path => new FieldPermissionMappingV1("UnitPrice", use, "/rows/*/" + path, true, []))
            .Append(new("Amount", use, "/rows/*/amount", true, ["UnitPrice"])))
        .Concat(new[] { "individualUnitPrice", "setUnitPrice", "purchaseUnitPrice", "unitPriceUnit",
            "specialPriceFlg", "provisionalPriceFlg", "priceChangeReason", "processes/*/purchaseUnitPrice",
            "processes/*/fixedPrice", "materials/*/supplyUnitPrice" }
            .Select(path => new FieldPermissionMappingV1("UnitPrice", FieldPermissionUseV1.Read,
                "/order/details/*/" + path, true, [])))
        .Append(new("Amount", FieldPermissionUseV1.Read, "/order/details/*/amount", true, ["UnitPrice"]))
        .Concat(new[] { "balance", "isOver", "message" }.Select(path =>
            new FieldPermissionMappingV1("Amount", FieldPermissionUseV1.Read,
                "/credit-check/" + path, true, ["UnitPrice"])))
        .ToArray();

    internal sealed record Access(IQueryable<OrderDetail> Rows, IQueryable<Order> Headers, bool Price, bool Amount,
        Guid SubjectId, string ReadScopeVersion);
    private sealed record Authority(UserPermissionContext Actor, FieldPermissionSourceV1 Source,
        FieldPermissionDecisionV1 Decision, int Scope, string OrganizationVersion);

    private async Task<Authority> AuthorityAsync(string menu, FieldPermissionUseV1 use, CancellationToken ct,
        string? disclosureAction = null)
    {
        var authenticated = await currentActor(ct);
        var definition = catalog();
        if (!definition.IsSealed || !definition.Scopes.TryGetValue("order", out var scope))
            throw new CurrentPermissionUnavailableException();
        var source = await new CurrentFieldPermissionSourceReaderV1(db, http, () => definition).ReadAsync("order", ct);
        if (source.SubjectId != authenticated) throw new OrderPriceCorrectionException("REAUTH_REQUIRED", 401);
        if (!source.Fields.Order(StringComparer.Ordinal).SequenceEqual(new[] { "Amount", "UnitPrice" }))
            throw new CurrentPermissionUnavailableException();
        var actor = await PostgreSqlPermissionReader.ReadAsync(db, source.SubjectId, ct);
        if (!actor.RoleIds.Order().SequenceEqual(source.Roles.Select(r => r.RoleId).Order()))
            throw new CurrentPermissionUnavailableException();
        var actions = await (from a in db.Sys_MenuActions.AsNoTracking()
                             join m in db.Sys_Menus.AsNoTracking() on a.MenuId equals m.MenuId
                             where m.Enable && m.MenuKey == menu select new { m.MenuKey, a.ActionCode }).ToArrayAsync(ct);
        var declared = actions.Where(entry => entry.MenuKey == menu).Select(entry => entry.ActionCode).ToArray();
        bool Can(string action) => HasDeclaredAction(actor.ActionKeys, menu, action, declared);
        string Action(FieldPermissionUseV1 value) => value switch
        { FieldPermissionUseV1.Read => "query", FieldPermissionUseV1.Export => "export", FieldPermissionUseV1.Download => "download", _ => "" };
        bool Allows(FieldPermissionUseV1 value) => disclosureAction is null
            ? Can("query") && Can(Action(value))
            : value == FieldPermissionUseV1.Read && Can(disclosureAction);
        if (!Allows(use)) throw new OrderPriceCorrectionException("ACTION_FORBIDDEN", 403);
        var type = actor.DataScopes.GetValueOrDefault("order", scope.Default);
        if (!scope.Supports.Contains(type) || type is < 1 or > 5 || type is 2 or 3 && actor.DeptId == null)
            throw new OrderPriceCorrectionException("OWNER_SCOPE_MAPPING_UNAVAILABLE", 503);
        var constraints = source.Fields.SelectMany(f => new[] { FieldPermissionUseV1.Read, FieldPermissionUseV1.Export, FieldPermissionUseV1.Download }
            .Select(u => new FieldPermissionConstraintsV1(f, u,
                Allows(u) ? FieldPermissionCheckV1.Allowed : FieldPermissionCheckV1.Denied,
                FieldPermissionCheckV1.Allowed, FieldPermissionCheckV1.Allowed, FieldPermissionCheckV1.NotApplicable,
                FieldPermissionCheckV1.NotApplicable, FieldPermissionCheckV1.NotApplicable, FieldPermissionCheckV1.Allowed)));
        var decision = source.Evaluate(source.Versions(MappingVersion), MappingVersion, Mappings, constraints);
        if (!decision.IsAvailable) throw new CurrentPermissionUnavailableException();
        return new(actor, source, decision, type, await OrderDepartmentScopeV1.Version(db, ct));
    }

    internal static bool HasDeclaredAction(IReadOnlySet<string> grants, string menu, string action,
        IReadOnlyCollection<string> declarations) =>
        grants.Contains(menu + ":" + action) && declarations.Contains(action, StringComparer.Ordinal);

    // 由持有 Main IAM 根的 Owner 在同一事务内消费指定能力与订单披露范围。
    // 本参加方法不创建事务，也不授予普通订单查询或写入。
    internal async Task<Access> ParticipateDisclosureAsync(string menu, string action, CancellationToken ct)
    {
        OrderSourceFacts.RequireTransaction(db);
        var authority = await AuthorityAsync(menu, FieldPermissionUseV1.Read, ct, action);
        return Disclosure(authority, FieldPermissionUseV1.Read, includeDeleted: true);
    }

    // 在调用方已持有 Main IAM 根的事务内，按普通订单详情的读权裁决。
    internal Task<T> ParticipateOrderReadAsync<T>(Func<Access, CancellationToken, Task<T>> body, CancellationToken ct)
    {
        OrderSourceFacts.RequireTransaction(db);
        return ReadCurrentAsync("erp-order", FieldPermissionUseV1.Read, includeDeleted: false, body, ct);
    }

    private Access Disclosure(Authority authority, FieldPermissionUseV1 use, bool includeDeleted) => new(
        OrderDepartmentScopeV1.Query(db, authority.Actor, authority.Scope, includeDeleted: includeDeleted, readLocks: true).AsNoTracking(),
        OrderDepartmentScopeV1.Headers(db, authority.Actor, authority.Scope, includeDeleted).AsNoTracking(),
        authority.Decision.Fields["UnitPrice"].Uses[use].Allowed,
        authority.Decision.Fields["Amount"].Uses[use].Allowed, authority.Source.SubjectId,
        authority.Source.SourcePermissionVersion + "/" + authority.OrganizationVersion);

    internal async Task<T> ReadAsync<T>(string menu, FieldPermissionUseV1 use, bool includeDeleted,
        Func<Access, CancellationToken, Task<T>> body, CancellationToken ct = default, bool readOnlyAuthorityFence = false)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, http.HttpContext?.RequestAborted ?? CancellationToken.None);
        ct = linked.Token;
        if (!db.Database.IsNpgsql() || db.Database.CurrentTransaction != null
            || System.Transactions.Transaction.Current != null || db.ChangeTracker.HasChanges())
            throw new OrderPriceCorrectionException("AUTHORITY_FENCE_UNAVAILABLE", 503);
        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            // 只有不写入、不对订单取 FOR UPDATE 的读取可以共享。整单读取会把共享行锁升级为排他行锁，
            // 并行时会互相等待，须继续使用排他围栏。
            if (readOnlyAuthorityFence) await OperationsOwnerV1.HoldReadAuthorityFenceAsync(db, ct);
            else await AuthenticationCompletionGateV1.AcquireAsync(db, ct);
            var result = await ReadCurrentAsync(menu, use, includeDeleted, body, ct);
            await tx.CommitAsync(ct);
            return result;
        }
        catch (OrderPriceCorrectionException) { throw; }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception error) { throw new OrderPriceCorrectionException("AUTHORITY_FENCE_UNAVAILABLE", 503, error); }
    }

    private async Task<T> ReadCurrentAsync<T>(string menu, FieldPermissionUseV1 use, bool includeDeleted,
        Func<Access, CancellationToken, Task<T>> body, CancellationToken ct)
    {
        var authority = await AuthorityAsync(menu, use, ct);
        var result = await body(Disclosure(authority, use, includeDeleted), ct);
        var final = await AuthorityAsync(menu, use, ct);
        if (final.Source.SourcePermissionVersion != authority.Source.SourcePermissionVersion
            || final.Source.RegistryVersion != authority.Source.RegistryVersion
            || final.OrganizationVersion != authority.OrganizationVersion || final.Scope != authority.Scope)
            throw new OrderPriceCorrectionException("AUTHORITY_CHANGED", 403);
        if (await currentActor(ct) != authority.Source.SubjectId) throw new OrderPriceCorrectionException("REAUTH_REQUIRED", 401);
        if (final.Source.TenantExpiresAt <= DateTime.Now) throw new OrderPriceCorrectionException("AUTHORITY_CHANGED", 403);
        return result;
    }

    internal static void RequireFullFields(Access access)
    {
        if (!access.Price || !access.Amount) throw new OrderPriceCorrectionException("FIELD_READ_FORBIDDEN", 403);
    }

    internal async Task RequireWholeOrderAsync(Access access, string number, bool includeDeleted, CancellationToken ct,
        Guid? orderId = null, bool alreadyLocked = false)
    {
        if (!alreadyLocked) await LockOrderReadAsync(number, ct);
        await RequireVisibleRowsAsync(access, number, includeDeleted, orderId, ct);
    }

    internal async Task RequireVisibleRowsAsync(Access access, string number, bool includeDeleted,
        Guid? orderId, CancellationToken ct)
    {
        // 只有订单头和全部所需明细均可见时，才允许读取完整订单。
        if (!await access.Headers.AnyAsync(o => o.WebOrderNo == number && (orderId == null || o.Id == orderId), ct))
            throw new OrderPriceCorrectionException("OBJECT_FORBIDDEN", 403);
        var all = db.OrderDetails.AsNoTracking().Where(d => d.WebOrderNo == number && (includeDeleted || !d.IsDeleted));
        if (await all.AnyAsync(d => !access.Rows.Select(r => r.Id).Contains(d.Id), ct))
            throw new OrderPriceCorrectionException("OBJECT_FORBIDDEN", 403);
    }

    internal async Task LockOrderReadAsync(string number, CancellationToken ct)
    {
        string Table<T>()
        {
            var entity = db.Model.FindEntityType(typeof(T))!;
            return db.GetService<ISqlGenerationHelper>().DelimitIdentifier(entity.GetTableName()!, entity.GetSchema() ?? "public");
        }
        // 先锁订单头，阻止插入关联明细和修改销售部门。明细锁涵盖已删除行，防止读取期间恢复明细。
        await db.Orders.FromSqlRaw($"SELECT * FROM {Table<Order>()} WHERE \"TenantId\"=@tenant AND \"WebOrderNo\"=CAST(@number AS bpchar) FOR UPDATE",
            new NpgsqlParameter("tenant", db.CurrentTenantId), new NpgsqlParameter("number", number)).AsNoTracking().ToArrayAsync(ct);
        await db.OrderDetails.FromSqlRaw($"SELECT * FROM {Table<OrderDetail>()} WHERE \"TenantId\"=@tenant AND \"WebOrderNo\"=CAST(@number AS bpchar) ORDER BY \"WebOrderDetailNo\" FOR SHARE",
            new NpgsqlParameter("tenant", db.CurrentTenantId), new NpgsqlParameter("number", number)).AsNoTracking().ToArrayAsync(ct);
    }
}
