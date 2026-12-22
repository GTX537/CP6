using System.Data.Common;
using System.Text.Json;
using System.Text.Json.Serialization;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Platform;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Wms;

public sealed record ControlRef(string Owner, string Id, string Version, string Digest);
public sealed record ControlLocator(string Id, string Version);
public sealed record ControlOriginal(string Owner, string ContractId, string ContractVersion, string TypeName,
    ControlLocator Locator, string BodyEncoding, string BodyBase64, string ByteSha256);
public sealed record ControlCommand<T>(string ContractVersion, Guid OperationId, string TargetKey, string? ExpectedRevision, T Body);
public sealed record ControlGrant(string WarehouseCd, string AreaCd);
public sealed record ScopeReason(string Code, string Text);
public sealed record ScopeBody(ControlRef RoleRef, ControlGrant[] GrantItems, string ExpectedIamEpoch,
    ControlRef DelegationRef, ScopeReason Reason);
public sealed record ScopeContext(int RoleId, ControlRef RoleRef, ControlRef ScopeRef, string ScopeRevision,
    ControlGrant[] GrantItems, string IamEpoch, ControlRef? DelegationRef, object? AllowedManagementScope,
    bool LegacyGlobalGrant, DateTimeOffset ObservedAt);
public sealed record ScopeResult(Guid OperationId, int RoleId, string Code, ControlRef? ScopeRef = null,
    string? ScopeRevision = null, ControlGrant[]? Before = null, ControlGrant[]? After = null, ControlRef? DiffRef = null);

public static class WmsControl
{
    public const string Contract = "S1-WMS-CTRL-3";
    internal const string Owner = "WMS-CTRL-01";
    internal static readonly JsonSerializerOptions Codec = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false, RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        NumberHandling = JsonNumberHandling.Strict, AllowDuplicateProperties = false
    };
    public static ControlCommand<T> Decode<T>(JsonElement payload)
    {
        try
        {
            var command = payload.Deserialize<ControlCommand<T>>(Codec) ?? throw Invalid();
            if (payload.GetProperty("operationId").GetString() != command.OperationId.ToString("D")) throw Invalid();
            return command;
        }
        catch (JsonException) { throw Invalid(); }
    }
    internal static void Check<T>(ControlCommand<T> command, string target)
    {
        if (command == null || command.OperationId == Guid.Empty || command.ContractVersion != Contract
            || command.TargetKey != target || command.Body == null) throw Invalid();
    }
    internal static bool Text(string? value, int max) => !string.IsNullOrWhiteSpace(value) && value.Length <= max && value == value.Trim();
    internal static OrderPriceCorrectionException Invalid() => new("WMS_CONTROL_INVALID", 400);
    internal static OrderPriceCorrectionException Hidden() => new("RESOURCE_NOT_FOUND", 404);
    internal static OrderPriceCorrectionException Fenced() => new("REQUIRED_FENCED", 503);
    internal static OrderPriceCorrectionException Conflict(string code = "WMS_CONTROL_INPUT_CONFLICT") => new(code, 409);
    internal static byte[] Bytes(object value) => JsonSerializer.SerializeToUtf8Bytes(value, Codec);
    internal static string HashBytes(byte[] value) => MainOwnerOperationJournalV1.Digest(value);
    internal static string Hash(object value) => MainOwnerOperationJournalV1.Digest(Bytes(value));
    internal static ControlRef Reference(string id, string version, object value, string owner = Owner) =>
        new(owner, id, version, Hash(value));
    internal static ControlOriginal Original(ControlRef reference, string type, object value)
    {
        var bytes = Bytes(value);
        if (MainOwnerOperationJournalV1.Digest(bytes) != reference.Digest) throw Fenced();
        return new(reference.Owner, reference.Owner == Owner ? Contract : reference.Owner, "1", type,
            new(reference.Id, reference.Version), "BASE64", Convert.ToBase64String(bytes), reference.Digest);
    }
    internal static Task<DateTimeOffset> Now(CP6Context db, CancellationToken ct) =>
        db.Database.SqlQueryRaw<DateTimeOffset>("SELECT date_trunc('milliseconds',clock_timestamp()) AS \"Value\"").SingleAsync(ct);

    internal static async Task RequireAccess(CP6Context db, UserPermissionContext actor, string resource,
        string action, bool write, CancellationToken ct)
    {
        if (!actor.ActionKeys.Contains(resource + ":" + action)
            || !await db.Sys_Menus.AsNoTracking().AnyAsync(m => m.MenuKey == resource && m.Enable
                && db.Sys_MenuActions.Any(a => a.MenuId == m.MenuId && a.ActionCode == action), ct)
            || actor.FieldPerms.TryGetValue(resource, out var fields) && fields.Values.Any(x => x > (write ? 1 : 2)))
            throw Hidden();
    }

    internal static async Task<T> Execute<T>(CP6Context db, IamAdministrationV1? iam, TenantManagementSessionV1? session,
        string resource, string action, bool write, Func<UserPermissionContext, CancellationToken, Task<T>> body,
        CancellationToken request, CancellationToken ct, Func<Exception, Task>? afterAbort = null)
    {
        if (iam?.Owns(db) != true || session == null || !iam.IsPostgreSql) throw Fenced();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, request);
        try
        {
            return await iam.ExecuteWithKnownAbortAsync(resource + ":" + action, session.CurrentActor, async (actor, t) =>
            {
                await RequireAccess(db, actor, resource, action, write, t);
                var result = await body(actor, t);
                if (await session.CurrentActor(t) != actor.UserId) throw Hidden();
                return result;
            }, linked.Token, afterAbort: afterAbort);
        }
        catch (IamAdministrationExceptionV1 e) when (e.Status == 403 && !write) { throw Hidden(); }
        catch (IamAdministrationExceptionV1 e)
        { throw new OrderPriceCorrectionException(e.Message == "IAM_OPERATION_UNKNOWN" ? "WMS_CONTROL_OUTCOME_UNKNOWN" : e.Message, e.Status, e); }
        catch (ScopeAuthorizationExceptionV1 e) { throw new OrderPriceCorrectionException(e.Message, e.Status, e); }
        catch (Exception e) when (e is DbException or DbUpdateException)
        { throw new OrderPriceCorrectionException("TECHNICAL_RETRY", 503, e); }
    }
}
