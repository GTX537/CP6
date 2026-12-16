using System.Data.Common;
using CP6.Core.Auth;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Sys;
using CP6.WebApi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;

namespace CP6.WebApi.Controllers.Fin;

[ApiController, Authorize, Route("api/fin/asset-draft/v1")]
public sealed class AssetDraftControllerV1(CP6Context db, IamAdministrationV1 iam, ManufacturingFinanceScopeV1 scope,
    GlAccountWorkflowOwnerV1 masters, ResourceSourceOwnerV1 resources, IDataProtectionProvider protection) : ControllerBase
{
    [HttpPost("category/precheck")]
    [RequirePermission("fin-asset-category", "view", HideDeniedResource = true)]
    public Task<IActionResult> Category([FromHeader(Name = "X-Finance-Context")] Guid context,
        AssetCategoryDraftV1 draft, CancellationToken ct) => Check(owner => owner.CategoryAsync(context, draft, ct));

    [HttpPost("card/precheck")]
    [RequirePermission("fin-asset-card", "view", HideDeniedResource = true)]
    [RequirePermission("fin-asset-category", "view", HideDeniedResource = true)]
    public Task<IActionResult> Card([FromHeader(Name = "X-Finance-Context")] Guid context,
        AssetCardDraftV1 draft, CancellationToken ct) => Check(owner => owner.CardAsync(context, draft, ct));

    private async Task<IActionResult> Check(Func<AssetDraftPrecheckV1, Task<AssetDraftResultV1>> run)
    {
        Response.Headers.CacheControl = "no-store";
        try
        {
            var result = await run(new(db, iam, scope, masters, resources, protection,
                ct => IamAdministrationHttpV1.CurrentActor(HttpContext, ct)));
            return StatusCode(result.Code, result);
        }
        catch (OrderPriceCorrectionException e) { return Failure(e.Status); }
        catch (IamAdministrationExceptionV1 e) { return Failure(e.Status); }
        catch (CurrentPermissionUnavailableException) { return Failure(404); }
        catch (DbException) { return Failure(503); }
    }

    private ObjectResult Failure(int status) => status switch
    {
        401 or 403 or 404 => StatusCode(404, new { code = 404, message = "RESOURCE_NOT_FOUND" }),
        409 => StatusCode(409, new AssetDraftResultV1(409, ["TEMPORARY"])),
        _ => StatusCode(503, new AssetDraftResultV1(503, ["SHARED_PARTICIPANTS_UNPROVEN"]))
    };
}
