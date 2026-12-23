using System.Data.Common;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Platform;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Space;

public sealed class SceneGeometryAuthorityV1(CP6Context db, IamAdministrationV1? administration,
    TenantManagementSessionV1? session, CancellationToken requestCancellation = default)
{
    internal Task<Guid> CurrentActorAsync(CancellationToken ct) =>
        session?.CurrentActor(ct) ?? throw new OrderPriceCorrectionException("SPACE_SCENE_AUTHORITY_UNAVAILABLE", 503);

    public Task<T> ExecuteAsync<T>(CP6Context context, bool importing, Func<CancellationToken, Task<T>> body)
        => ExecuteWithLocksAsync(context, importing ? """
            LOCK TABLE public."Space_Site" IN SHARE MODE;
            LOCK TABLE public."Space_Floor", public."Space_Zone", public."Space_Aisle", public."Space_Rack",
                public."Space_Location" IN SHARE ROW EXCLUSIVE MODE
            """ : """
            LOCK TABLE public."Space_Rack" IN SHARE MODE;
            LOCK TABLE public."Space_Location" IN SHARE ROW EXCLUSIVE MODE
            """, body);

    internal Task<T> ExecuteSceneSaveAsync<T>(CP6Context context, Func<CancellationToken, Task<T>> body)
        => ExecuteWithLocksAsync(context, """
            LOCK TABLE public."Space_Site", public."Space_Floor" IN SHARE MODE;
            LOCK TABLE public."Space_Zone", public."Space_Aisle", public."Space_Rack", public."Space_Marker",
                public."Space_Location", public."T_WmsBin" IN SHARE ROW EXCLUSIVE MODE
            """, body, checkReferences: true);

    private async Task<T> ExecuteWithLocksAsync<T>(CP6Context context, string locks, Func<CancellationToken, Task<T>> body,
        bool checkReferences = false)
    {
        if (!ReferenceEquals(context, db) || administration?.Owns(db) != true || session == null)
            throw new OrderPriceCorrectionException("SPACE_SCENE_AUTHORITY_UNAVAILABLE", 503);
        try
        {
            return await administration.ExecuteWithKnownAbortAsync("space-floor:edit", session.CurrentActor,
                async (actor, token) =>
                {
                    if (checkReferences) await SpaceSourceIdentityService.HoldTargetAsync(db, token);
                    await db.Database.ExecuteSqlRawAsync(locks, token);
                    var result = await body(token);
                    if (await session.CurrentActor(token) != actor.UserId)
                        throw new OrderPriceCorrectionException("REAUTH_REQUIRED", 401);
                    return result;
                }, requestCancellation);
        }
        catch (IamAdministrationExceptionV1 error)
        {
            throw new OrderPriceCorrectionException(error.Message == "IAM_OPERATION_UNKNOWN"
                ? "SPACE_SCENE_OUTCOME_UNKNOWN" : error.Message, error.Status, error);
        }
        catch (Exception error) when (error.GetBaseException() is Npgsql.PostgresException
            { SqlState: "23514", MessageText: "SOURCE_VERSION_FROZEN" })
        { throw new OrderPriceCorrectionException("SOURCE_VERSION_FROZEN", 409, error); }
        catch (Exception error) when (error is DbException or DbUpdateException)
        { throw new OrderPriceCorrectionException("SPACE_SCENE_AUTHORITY_UNAVAILABLE", 503, error); }
    }
}
