using System.Data.Common;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Persistence;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Plan.ItemPlanningPolicyRulesV1;

namespace CP6.Core.Services.Plan;

public sealed record ItemPlanningPolicyHistoryV1(Guid? Control, ItemPlanningPolicyVersionV1[] Versions, Guid? Next);

/// <summary>计划策略的当前授权、原版本及原键，均在同一 Main 事务内处理。</summary>
public sealed class ItemPlanningPolicyOwnerV1(CP6Context db, IamAdministrationV1 iam, OperationsOwnerV1 operations,
    OperationalCatalogueEvidenceAdapter catalogue)
{
    public const string Resource = "plan-item-policy";
    public const string FreezeAction = "freeze";
    private const string Contract = "PLAN-POL-01/1";
    private readonly ItemPlanningPolicyStoreV1 store = new(db);
    private readonly MainOwnerOperationJournalV1 journal = new(db);

    internal sealed record Frame(UserPermissionContext Actor, ItemPlanningPolicySourcesV1 Sources)
    {
        public string? Action { get; set; }
    }

    private static string Owner(Guid actor) => $"PLAN_POLICY/{actor:N}";

    // SUP 与普通策略读取共用来源对象、字段、最终撤权门及同一个 Main 事务。
    internal Task<T> WithSupply<T>(CP6Context context, Func<Frame, CancellationToken, Task<T>> read, CancellationToken ct)
    {
        if (!ReferenceEquals(context, db)) throw Error("SUPPLY_STORE_UNAVAILABLE", 503);
        return Execute(async (frame, cancellation) =>
        {
            await RequireSupply(frame.Actor, cancellation);
            var value = await read(frame, cancellation);
            await RequireSupply(await PostgreSqlPermissionReader.ReadAsync(db, frame.Actor.UserId, cancellation), cancellation);
            return value;
        }, ct);
    }

    private async Task RequireSupply(UserPermissionContext actor, CancellationToken ct)
    {
        const string resource = "plan-mrp";
        if (!actor.MenuKeys.Contains(resource) || !actor.ActionKeys.Contains("plan-mrp:run")
            || actor.DataScopes.GetValueOrDefault(resource, 5) != 5
            || actor.FieldPerms.TryGetValue(resource, out var fields) && fields.Values.Any(value => value is not (1 or 2))
            || !await (from menu in db.Sys_Menus.AsNoTracking()
                       join action in db.Sys_MenuActions.AsNoTracking() on menu.MenuId equals action.MenuId
                       where menu.MenuKey == resource && menu.Enable && action.ActionCode == "run"
                       select action.Id).AnyAsync(ct))
            throw Error(NotVisible, 404);
    }

    internal async Task<(string ItemCd, int Scale, bool Current)> SupplyBasis(Frame frame, SupplyWindowV1 window,
        bool writing, CancellationToken ct)
    {
        if (window.TenantId != db.CurrentTenantId) throw Error(NotVisible, 404);
        var version = (await Visible(frame, window.PolicyVersion, ct)).Version();
        if (version.State != "FROZEN" || version.Content.Scope != window.Scope) throw Error(NotVisible, 404);
        var scope = ScopeKey(window.Scope);
        await store.LockScope(scope, false, ct);
        var point = new ItemPlanningPolicyPointV1(window.Scope, window.At);
        var resolution = await Resolve(frame, scope, point, ct);
        var current = resolution.Version?.Id == window.PolicyVersion && resolution.Control == window.Control
            && (resolution.EffectiveUntil == null || window.Until <= resolution.EffectiveUntil);
        if (writing && !current) throw Error("SUPPLY_POLICY_STALE", 409);
        var source = await frame.Sources.Read(window.Scope, false, ct);
        return (version.ItemCd, source.QuantityScale, current);
    }

    public Task<ItemPlanningPolicyBasisV1[]> Choices(Guid productId, string version, CancellationToken ct) =>
        Execute((frame, token) => frame.Sources.Choices(productId, version, token), ct);

    public Task<ItemPlanningPolicyHistoryV1> History(ItemPlanningPolicyScopeV1 scope, Guid? before, CancellationToken ct) =>
        Execute(async (frame, token) =>
        {
            Validate(scope);
            await frame.Sources.Read(scope, false, token);
            var key = ScopeKey(scope);
            await store.LockScope(key, false, token);
            var head = await store.Head(key, token);
            var ordinal = long.MaxValue;
            if (before is { } previous)
            {
                var cursor = await Visible(frame, previous, token);
                if (cursor.ScopeKey != key) throw Error(NotVisible, 404);
                ordinal = cursor.Ordinal;
            }
            var versions = new List<ItemPlanningPolicyVersionV1>();
            while (versions.Count <= 50)
            {
                var rows = await store.History(key, ordinal, token);
                foreach (var row in rows)
                {
                    var version = row.Version();
                    if (await CanRead(frame, version, token)) versions.Add(version);
                    if (versions.Count > 50) break;
                }
                if (rows.Length < 50) break;
                ordinal = rows[^1].Ordinal;
            }
            var control = head != null && await CanRead(frame, head.Version(), token) ? (Guid?)head.Id : null;
            return new ItemPlanningPolicyHistoryV1(control, versions.Take(50).ToArray(), versions.Count > 50 ? versions[49].Id : null);
        }, ct);

    public Task<ItemPlanningPolicyVersionV1> Detail(Guid id, CancellationToken ct) =>
        Execute(async (frame, token) => (await Visible(frame, id, token)).Version(), ct);

    public Task<ItemPlanningPolicyResolutionV1> Preview(ItemPlanningPolicyPointV1 point, CancellationToken ct) =>
        Execute(async (frame, token) =>
        {
            point = NormalizePoint(point);
            var key = ScopeKey(point.Scope);
            await store.LockScope(key, false, token);
            return await Resolve(frame, key, point, token);
        }, ct);

    public Task<ItemPlanningPolicyReceiptV1> Save(ItemPlanningPolicySaveV1 request, CancellationToken ct) =>
        Command(request.OperationId, "DRAFT", request, async (frame, token) =>
        {
            var draft = Normalize(request.Draft);
            var source = await frame.Sources.Read(draft.Scope, false, token);
            await RequireEffect(frame, "add", token);
            var key = ScopeKey(draft.Scope);
            await store.LockScope(key, true, token);
            var head = await store.Head(key, token);
            await RequireHead(frame, head, request.ExpectedControl, token);
            var version = new ItemPlanningPolicyVersionV1(Guid.NewGuid(), "DRAFT", source.ItemCd, draft,
                head?.Id, null, null, DateTimeOffset.UtcNow);
            await store.Append(key, (head?.Ordinal ?? 0) + 1, version, null, token);
            return new(request.OperationId, "DRAFT", version.Id, version.Id);
        }, ct);

    public Task<ItemPlanningPolicyReceiptV1> Freeze(ItemPlanningPolicyFreezeV1 request, CancellationToken ct) =>
        Command(request.OperationId, "FROZEN", request, async (frame, token) =>
        {
            var row = await Visible(frame, request.DraftId, token);
            var draft = row.Version();
            var source = await frame.Sources.Read(draft.Content.Scope, true, token);
            await RequireEffect(frame, FreezeAction, token);
            if (source.Unproven is { } unproven) throw Error(unproven, 422);
            await store.LockScope(row.ScopeKey, true, token);
            var head = await store.Head(row.ScopeKey, token);
            await RequireHead(frame, head, request.ExpectedControl, token);
            if (draft.State != "DRAFT" || head?.Id != row.Id) throw Error("PLAN_POLICY_CONTROL_CHANGED", 409);
            if (Missing(draft.Content) is { } missing) throw Error(missing, 422);
            if (!FitsUnit(draft.Content, source.QuantityScale)) throw Error("PLAN_POLICY_UNIT_PRECISION", 422);

            var version = draft with { Id = Guid.NewGuid(), State = "FROZEN", PreviousControl = row.Id,
                DraftId = row.Id, Replaces = request.Replaces, RecordedAt = DateTimeOffset.UtcNow };
            var active = await store.Active(row.ScopeKey, token);
            var previous = active?.Segments() ?? [];
            // 原有有效区间由 Owner 持久记录给出，请求只提供准确被替代版本。
            var next = new Segment(version.Id, draft.Content.From, draft.Content.Until);
            foreach (var overlap in previous.Where(item => item.Overlaps(next)).Select(item => item.VersionId).Distinct())
                _ = await Visible(frame, overlap, token);
            var timeline = Apply(previous, next, request.Replaces);
            await store.Append(row.ScopeKey, row.Ordinal + 1, version, timeline, token);
            return new(request.OperationId, "FROZEN", version.Id, version.Id, DraftId: draft.Id);
        }, ct);

    public Task<ItemPlanningPolicyReceiptV1> Capture(ItemPlanningPolicyRunV1 request, CancellationToken ct) =>
        Command(request.OperationId, "RUN", request, async (frame, token) =>
        {
            var point = NormalizePoint(request.Point);
            var key = ScopeKey(point.Scope);
            await store.LockScope(key, false, token);
            var resolution = await Resolve(frame, key, point, token);
            await RequireEffect(frame, "run", token);
            if (resolution.Version is not { } version)
                throw Error(resolution.Reason ?? "PLAN_POLICY_MISSING", resolution.Status == "CONFLICT" ? 409 : 422);
            if (version.Id != request.ExpectedVersion || resolution.Control != request.ExpectedControl)
                throw Error("PLAN_POLICY_CONTROL_CHANGED", 409);
            var result = new ItemPlanningPolicyReceiptV1(request.OperationId, "RUN", version.Id, resolution.Control, point.At);
            await store.Capture(frame.Actor.UserId, result, token);
            return result;
        }, ct);

    public Task<ItemPlanningPolicyReceiptV1> Original(Guid key, CancellationToken ct) =>
        Execute(async (frame, token) =>
        {
            var original = await journal.Read(Owner(frame.Actor.UserId), key, token);
            return await Disclose(frame, key, original, token);
        }, ct);

    private async Task<ItemPlanningPolicyResolutionV1> Resolve(Frame frame, string key,
        ItemPlanningPolicyPointV1 point, CancellationToken ct)
    {
        var source = await frame.Sources.Read(point.Scope, true, ct);
        if (source.Unproven != null) return new("UNPROVEN", source.Unproven);
        var active = await store.Active(key, ct);
        var matches = (active?.Segments() ?? []).Where(segment => segment.Contains(point.At)).ToArray();
        if (matches.Length == 0) return new("MISSING", "PLAN_POLICY_MISSING");
        // 冲突结果也要先核对每个命中原件的读权。
        var candidates = new List<ItemPlanningPolicyVersionV1>();
        foreach (var versionId in matches.Select(segment => segment.VersionId).Distinct())
        {
            var row = await Visible(frame, versionId, ct);
            if (row.ScopeKey != key || row.State != "FROZEN") throw Error("PLAN_POLICY_ORIGINAL_UNPROVEN", 503);
            candidates.Add(row.Version());
        }
        if (matches.Length != 1) return new("CONFLICT", "PLAN_POLICY_CONFLICT");
        var version = candidates[0];
        if (version.Content.Scope != point.Scope) return new("UNPROVEN", "PLAN_POLICY_SOURCE_CHANGED");
        if (Missing(version.Content) is { } missing) return new("UNPROVEN", missing);
        if (!FitsUnit(version.Content, source.QuantityScale)) return new("UNPROVEN", "PLAN_POLICY_UNIT_PRECISION");
        if (active!.Id != version.Id) _ = await Visible(frame, active.Id, ct);
        return new("MATCH", Version: version, Control: active.Id,
            EffectiveFrom: matches[0].From, EffectiveUntil: matches[0].Until);
    }

    private async Task<ItemPlanningPolicyStoreV1.Row> Visible(Frame frame, Guid id, CancellationToken ct)
    {
        var row = await store.Read(id, ct);
        if (row == null || !await CanRead(frame, row.Version(), ct)) throw Error(NotVisible, 404);
        return row;
    }

    private async Task<bool> CanRead(Frame frame, ItemPlanningPolicyVersionV1 version, CancellationToken ct)
    {
        try
        {
            await frame.Sources.Read(version.Content.Scope, false, ct);
            var related = new[] { version.PreviousControl, version.DraftId, version.Replaces }.OfType<Guid>().Distinct();
            foreach (var reference in related)
            {
                var row = await store.Read(reference, ct);
                if (row == null || row.ScopeKey != ScopeKey(version.Content.Scope)) return false;
                await frame.Sources.Read(row.Version().Content.Scope, false, ct);
            }
            return true;
        }
        catch (OrderPriceCorrectionException error) when (error.Status == 404) { return false; }
    }

    private async Task RequireHead(Frame frame, ItemPlanningPolicyStoreV1.Row? head, Guid? expected, CancellationToken ct)
    {
        if (head != null && !await CanRead(frame, head.Version(), ct)) throw Error(NotVisible, 404);
        if (head?.Id != expected) throw Error("PLAN_POLICY_CONTROL_CHANGED", 409);
    }

    private static ItemPlanningPolicyPointV1 NormalizePoint(ItemPlanningPolicyPointV1? point)
    {
        if (point == null) throw Error(Invalid, 400);
        Validate(point.Scope);
        return point with { At = Normalize(point.At) };
    }

    private Task<ItemPlanningPolicyReceiptV1> Command<T>(Guid key, string kind, T request,
        Func<Frame, CancellationToken, Task<ItemPlanningPolicyReceiptV1>> decide, CancellationToken ct) =>
        Execute(async (frame, token) =>
        {
            if (key == Guid.Empty) throw Error(Invalid, 400);
            var owner = Owner(frame.Actor.UserId);
            var bytes = MainOwnerOperationJournalV1.Encode(new { kind, request });
            await store.LockOperation(key, token);
            var original = await journal.Read(owner, key, token);
            if (original != null)
            {
                var receipt = await Disclose(frame, key, original, token);
                if (!MainOwnerOperationJournalV1.Matches(original, bytes)) throw Error("PLAN_POLICY_KEY_CONFLICT", 409);
                return receipt;
            }
            var result = await decide(frame, token);
            var objects = new[] { result.VersionId, result.Control ?? result.VersionId, result.DraftId ?? result.VersionId }
                .Distinct().ToArray();
            var audit = new AuditEvidenceV1("PLAN_POLICY_OWNER_UTC", "REQUIRED_AUDIT", "USER", frame.Actor.UserId, frame.Actor.UserId,
                PermissionVersion: AuditEvidenceV1.PermissionDecisionVersion(db.CurrentTenantId, frame.Actor),
                OperationId: key, Outcome: kind, RecordedAtUtc: DateTimeOffset.UtcNow, Action: frame.Action,
                OriginalOperationDigest: MainOwnerOperationJournalV1.Digest(bytes));
            await journal.Store(owner, Contract, key, frame.Actor.UserId, bytes, result, objects, audit, token);
            return result;
        }, ct);

    private async Task<ItemPlanningPolicyReceiptV1> Disclose(Frame frame, Guid key, MainOwnerOperationJournalV1.Original? original,
        CancellationToken ct)
    {
        if (original == null || original.Actor != frame.Actor.UserId || original.Contract != Contract || original.Objects.Length == 0)
            throw Error(NotVisible, 404);
        foreach (var id in original.Objects) _ = await Visible(frame, id, ct);
        if (original.State == "CLOSED") throw Error("PLAN_POLICY_KEY_CLOSED", 409);
        var receipt = JsonSerializer.Deserialize<ItemPlanningPolicyReceiptV1>(original.Result);
        if (receipt == null || receipt.OperationId != key || !original.Objects.Contains(receipt.VersionId)
            || receipt.Control is not { } control || !original.Objects.Contains(control)
            || receipt.DraftId is { } draft && !original.Objects.Contains(draft))
            throw Error("PLAN_POLICY_ORIGINAL_UNPROVEN", 503);
        return receipt;
    }

    public static readonly FieldRegistry.Field[] Fields = [new("Scope", "适用范围"), new("Interval", "生效区间"),
        new("Mode", "自制采购"), new("LeadDays", "提前期"), new("SafetyStock", "安全库存"),
        new("Lot", "批量规则"), new("Control", "控制版本")];

    private async Task RequireRead(UserPermissionContext actor, CancellationToken ct)
    {
        var enabled = await db.Sys_Menus.AsNoTracking().AnyAsync(menu => menu.MenuKey == Resource && menu.Enable, ct);
        if (!enabled || !actor.MenuKeys.Contains(Resource) || actor.DataScopes.GetValueOrDefault(Resource, 5) != 5
            || actor.FieldPerms.TryGetValue(Resource, out var fields) && Fields.Any(field => fields.GetValueOrDefault(field.Name, 1) is not (1 or 2)))
            throw Error(NotVisible, 404);
    }

    private async Task RequireEffect(Frame frame, string action, CancellationToken ct)
    {
        await RequireEffect(frame.Actor, action, ct);
        frame.Action = action;
    }

    private async Task RequireEffect(UserPermissionContext actor, string action, CancellationToken ct)
    {
        var menuKey = action == "run" ? "plan-mrp" : Resource;
        var active = await (from menu in db.Sys_Menus.AsNoTracking() join entry in db.Sys_MenuActions.AsNoTracking()
            on menu.MenuId equals entry.MenuId where menu.MenuKey == menuKey && menu.Enable && entry.ActionCode == action select entry.Id).AnyAsync(ct);
        if (!active || !actor.ActionKeys.Contains($"{menuKey}:{action}")
            || action != "run" && actor.FieldPerms.TryGetValue(Resource, out var fields) && Fields.Any(field => fields.GetValueOrDefault(field.Name, 1) != 1))
            throw Error("PLAN_POLICY_ACTION_FORBIDDEN", 403);
    }

    private async Task<T> Execute<T>(Func<Frame, CancellationToken, Task<T>> body, CancellationToken ct)
    {
        if (!iam.Owns(db) || !operations.Owns(db)) throw Error("PLAN_POLICY_STORE_UNAVAILABLE", 503);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await iam.ExecuteWithKnownAbortAsync(null, operations.CurrentSubjectAsync, async (actor, token) =>
                {
                    var trusted = await PostgreSqlPermissionReader.ReadAsync(db, actor.UserId, token);
                    await RequireRead(trusted, token);
                    var product = await operations.AuthorityAsync(OperationsOwnerV1.Product, "query", token);
                    if (product.Actor.UserId != trusted.UserId) throw Error(NotVisible, 404);
                    var access = new OperationsAccessV1(db, operations, product);
                    // 原键查找前也通过普通来源动作门。对象门在取得准确引用后再核。
                    var engineering = await access.SourceAsync(OperationsOwnerV1.EngineeringProduct, token);
                    var revision = await access.SourceAsync(OperationsOwnerV1.EngineeringRevision, token);
                    var unit = await access.SourceAsync(OperationsOwnerV1.UomProfile, token);
                    var site = await access.SourceAsync(OperationsOwnerV1.PhysicalSite, token);
                    site.RequirePhysicalSiteSourceAccess(db);
                    if (!await access.Products(includeDeleted: true).AnyAsync(token)
                        || !await engineering.EngineeringProducts().AnyAsync(token)
                        || !await revision.EngineeringRevisions().AnyAsync(token)
                        || !await unit.UomProfiles().AnyAsync(token)
                        || !await db.Space_Sites.AsNoTracking().AnyAsync(token))
                        throw Error(NotVisible, 404);
                    var frame = new Frame(trusted, new(db, access, catalogue));
                    var result = await body(frame, token);
                    await operations.ValidateFinalAuthorityAsync(access, trusted.UserId, token);
                    var final = await PostgreSqlPermissionReader.ReadAsync(db, trusted.UserId, token);
                    await RequireRead(final, token);
                    if (frame.Action != null) await RequireEffect(final, frame.Action, token);
                    return result;
                }, ct);
            }
            catch (IamAdministrationExceptionV1 error) when (error.Status == 403) { throw Error(NotVisible, 404); }
            catch (IamAdministrationExceptionV1 error) { throw Error(error.Message, error.Status); }
            catch (OrderPriceCorrectionException error) when (error.Status == 403 && error.Message != "PLAN_POLICY_ACTION_FORBIDDEN")
            { throw Error(NotVisible, 404); }
            catch (Exception error) when (DatabaseFailureClassifier.Classify(error).SqlState == "40P01")
            {
                if (attempt == 3) throw Error("TECHNICAL_RETRY", 503);
            }
            catch (Exception error) when (error is DbException or DbUpdateException or CurrentPermissionUnavailableException)
            { throw Error("PLAN_POLICY_STORE_UNAVAILABLE", 503); }
        }
    }
}
