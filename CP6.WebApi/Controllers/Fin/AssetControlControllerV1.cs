using System.Data.Common;
using CP6.Core.Auth;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Sys;
using CP6.WebApi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace CP6.WebApi.Controllers.Fin;

[ApiController, Authorize, Route("api/fin/assets/v1")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AssetControlControllerV1(AssetControlOwnerV1 owner) : ControllerBase
{
    private Task<Guid> Current(CancellationToken ct) => IamAdministrationHttpV1.CurrentActor(HttpContext, ct);

    [HttpGet("{kind}/creation-contexts")]
    [RequirePermission("fin-asset-category", "view", HideDeniedResource = true)]
    public Task<IActionResult> Creation(string kind, [FromHeader(Name = "X-Finance-Context")] Guid context,
        CancellationToken ct) => Handle(() => owner.Creation(context, kind, Current, ct));

    [HttpGet("{kind}/history")]
    [RequirePermission("fin-asset-category", "view", HideDeniedResource = true)]
    public Task<IActionResult> History(string kind, [FromHeader(Name = "X-Finance-Context")] Guid context,
        Guid? id, long? revision, CancellationToken ct, int page = 1) =>
        Handle(() => owner.List(context, kind, id, revision, page, Current, ct));

    [HttpGet("{kind}/{id:guid}/activation-previews")]
    [RequirePermission("fin-asset-category", "view", HideDeniedResource = true)]
    public Task<IActionResult> Preview(string kind, Guid id, [FromHeader(Name = "X-Finance-Context")] Guid context,
        CancellationToken ct) => Handle(() => owner.Preview(context, kind, id, Current, ct));

    [HttpPost("{kind}/commands/{operation}")]
    [RequirePermission("fin-asset-category", "view", HideDeniedResource = true)]
    public Task<IActionResult> Execute(string kind, string operation, [FromHeader(Name = "X-Finance-Context")] Guid context,
        [FromBody] AssetCommandV1 command, CancellationToken ct) =>
        Handle(() => owner.Execute(context, kind, operation, command, Current, ct));

    [HttpGet("commands/{commandId:guid}")]
    [RequirePermission("fin-asset-category", "view", HideDeniedResource = true)]
    public Task<IActionResult> Original(Guid commandId, [FromHeader(Name = "X-Finance-Context")] Guid context,
        string originalRouteKey, CancellationToken ct) => Handle(() =>
    {
        if (originalRouteKey.Split('/') is not [var kind, var operation])
            throw new OrderPriceCorrectionException("RESOURCE_NOT_FOUND", 404);
        return owner.Recover(context, kind, operation, commandId, Current, ct);
    });

    private async Task<IActionResult> Handle<T>(Func<Task<T>> run)
    {
        try { return Ok(await run()); }
        catch (OrderPriceCorrectionException e) { return Failure(e.Status, e.Message); }
        catch (IamAdministrationExceptionV1 e) { return Failure(e.Status, e.Message); }
        catch (ScopeAuthorizationExceptionV1 e) { return Failure(e.Status, e.Message); }
        catch (CurrentPermissionUnavailableException) { return Failure(404, "RESOURCE_NOT_FOUND"); }
        catch (PostgresException e) when (e.SqlState is "23505" or "40P01" or "40001")
        { return Failure(409, "CONCURRENT_CHANGE"); }
        catch (DbException) { return Failure(503, "OUTCOME_UNKNOWN"); }
    }

    private ObjectResult Failure(int status, string code)
    {
        if (status is 401 or 403 or 404) return StatusCode(404, new { code = 404, message = "RESOURCE_NOT_FOUND" });
        return StatusCode(status, new { code = status, message = code,
            rolledBack = status is 400 or 412 or 422 or 428 || code is "CONCURRENT_CHANGE" or "TECHNICAL_RETRY"
                or "PERIOD_NOT_OPEN" or "ASSET_WRITER_PAUSED" or "WITHDRAW_CONFLICT" });
    }
}
