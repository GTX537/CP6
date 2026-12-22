using CP6.Core.Auth;
using CP6.Core.Services.Erp;
using CP6.WebApi.Controllers.Erp;
using CP6.Core.Services.Wms;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CP6.WebApi.Controllers.Sys;

[ApiController]
[OrderOwnerResult]
[Route("api/v2/admin/wms-role-scopes")]
[Authorize]
public sealed class WmsRoleScopesController(IWmsRoleScopeService service)
    : ControllerBase
{
    [HttpGet("~/api/wms/controls/role-scopes/{roleId:int}")]
    [RequirePermission("pub-data-scope", "query", HideDeniedResource = true)]
    public Task<ScopeContext> Context(int roleId, CancellationToken ct) => service.ScopeAsync(roleId, ct);

    [HttpGet("~/api/wms/controls/role-scopes/{roleId:int}/operations/{operationId:guid}")]
    [RequirePermission("pub-data-scope", "query", HideDeniedResource = true)]
    public Task<ScopeResult> Original(int roleId, Guid operationId, CancellationToken ct) =>
        service.ScopeOriginalAsync(roleId, operationId, ct);

    [HttpPut("~/api/wms/controls/role-scopes/{roleId:int}")]
    [RequirePermission("pub-data-scope", "edit")]
    public async Task<IActionResult> ReplaceVersion(int roleId, [FromBody] System.Text.Json.JsonElement input, CancellationToken ct)
    {
        var result = await service.ReplaceScopeAsync(roleId, WmsControl.Decode<ScopeBody>(input), ct);
        return result.Code == "APPLIED" ? Ok(result) : Conflict(result);
    }

    [HttpGet("{roleId:int}")]
    [RequirePermission("pub-data-scope", "query")]
    public async Task<ActionResult<IReadOnlyList<WmsRoleScopeDto>>> Get(
        int roleId,
        CancellationToken ct)
    {
        try { return Ok(await service.GetAsync(roleId, ct)); }
        catch (KeyNotFoundException ex)
        {
            return NotFound(Error(ex.Message));
        }
    }

    [HttpPut("{roleId:int}")]
    [RequirePermission("pub-data-scope", "edit")]
    public async Task<ActionResult<IReadOnlyList<WmsRoleScopeDto>>> Replace(
        int roleId,
        ReplaceWmsRoleScopesRequest request,
        CancellationToken ct)
    {
        try
        {
            return Ok(await service.ReplaceAsync(
                roleId,
                request,
                User.Identity?.Name,
                ct));
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(Error(ex.Message));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(Error(ex.Message));
        }
        catch (InvalidOperationException ex) when (ex is not OrderPriceCorrectionException)
        {
            return Conflict(Error(ex.Message));
        }
    }

    private static object Error(string code) => new { code, message = code };
}
