using CP6.Core.Services.Fin;
using CP6.WebApi.Controllers.Erp;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CP6.WebApi.Controllers.Fin;

[ApiController, Authorize, OrderOwnerResult]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ManufacturingRateVersionController(ManufacturingRateOwnerV1 owner, ManufacturingCostMaintenanceV1 maintenance,
    ManufacturingStandardBasisOwnerV1 standardBasis) : ControllerBase
{
    private const string FinanceContext = "X-Finance-Context";

    [HttpGet("api/fin/cost/v1/options")]
    public Task<object> Options([FromQuery] string? legalEntityKey, [FromQuery] string? ledgerKey, CancellationToken ct)
        => owner.OptionsAsync(legalEntityKey, ledgerKey, ct);

    [HttpGet("api/fin/cost/v1/selections")]
    public async Task<ActionResult<object>> Select([FromHeader(Name = FinanceContext)] Guid context,
        [FromQuery] string kind, [FromQuery] DateOnly? businessDate, [FromQuery] string? workOrder, CancellationToken ct)
        => kind switch
        {
            "COST_CENTER" => Ok(await owner.CentersAsync(context, businessDate, ct)),
            "RATE" => Ok(await maintenance.RatesAsync(context, null, businessDate, ct)),
            "BASIS" when Guid.TryParse(workOrder, out var id) => Ok(await standardBasis.SelectAsync(context, id, ct)),
            _ => UnprocessableEntity(new { message = "FINANCE_SELECTION_KIND_UNAVAILABLE" }),
        };

    [HttpGet("api/fin/cost/v1/basis-selections/{token}")]
    public Task<object> ReadBasisSelection([FromHeader(Name = FinanceContext)] Guid context, string token, CancellationToken ct)
        => standardBasis.ReadSelectionAsync(context, token, ct);

    // These actions publish versions for the existing cost collector. The R2 command wire uses its own adoption.
    [HttpPost("api/fin/cost/owner-v1/rates")]
    public async Task<ActionResult<ManufacturingRateStatusV1>> Draft([FromHeader(Name = FinanceContext)] Guid context,
        [FromBody] ManufacturingRateDraftV1 command, CancellationToken ct)
        => StatusCode(StatusCodes.Status201Created, await owner.DraftAsync(context, command, ct));

    [HttpPost("api/fin/cost/owner-v1/rates/{id:guid}/submit")]
    public Task<ManufacturingRateStatusV1> Submit([FromHeader(Name = FinanceContext)] Guid context,
        Guid id, [FromBody] ManufacturingRateTransitionV1 command, CancellationToken ct)
        => owner.SubmitAsync(context, id, command, ct);

    [HttpPost("api/fin/cost/owner-v1/rates/{id:guid}/review")]
    public Task<ManufacturingRateStatusV1> Review([FromHeader(Name = FinanceContext)] Guid context,
        Guid id, [FromBody] ManufacturingRateTransitionV1 command, CancellationToken ct)
        => owner.ReviewAsync(context, id, command, ct);

    [HttpPost("api/fin/cost/owner-v1/rates/{id:guid}/release-preview")]
    public Task<ManufacturingRatePreviewV1> Preview([FromHeader(Name = FinanceContext)] Guid context,
        Guid id, [FromBody] ManufacturingRateTransitionV1 command, CancellationToken ct)
        => owner.PreviewAsync(context, id, command, ct);

    [HttpPost("api/fin/cost/owner-v1/rates/{id:guid}/publish")]
    public Task<ManufacturingRateStatusV1> Publish([FromHeader(Name = FinanceContext)] Guid context,
        Guid id, [FromBody] ManufacturingRatePublishV1 command, CancellationToken ct)
        => owner.PublishAsync(context, id, command, ct);

    [HttpGet("api/fin/cost/v1/rates")]
    public Task<object> ListVersions([FromHeader(Name = FinanceContext)] Guid context, [FromQuery] string? search,
        [FromQuery] DateOnly? businessDate, CancellationToken ct)
        => maintenance.ControlledRatesAsync(context, search, businessDate, ct);

    [HttpPost("api/fin/cost/v1/rates")]
    public async Task<ActionResult<ManufacturingRateStatusV1>> CreateVersion([FromHeader(Name = FinanceContext)] Guid context,
        [FromBody] ManufacturingRateDraftCommandV1 command, CancellationToken ct)
        => StatusCode(StatusCodes.Status201Created, await owner.CreateVersionAsync(context, null, command, ct));

    [HttpGet("api/fin/cost/v1/rates/{id:guid}")]
    public Task<object> ReadVersion([FromHeader(Name = FinanceContext)] Guid context, Guid id, CancellationToken ct)
        => owner.ReadVersionAsync(context, id, ct);

    [HttpGet("api/fin/cost/v1/rates/commands/{command:guid}")]
    public Task<ManufacturingRateStatusV1> ReadCommand([FromHeader(Name = FinanceContext)] Guid context,
        Guid command, CancellationToken ct)
        => owner.ReadCommandAsync(context, command, ct);

    [HttpPost("api/fin/cost/v1/rates/{id:guid}/revisions")]
    public Task<ManufacturingRateStatusV1> ReviseVersion([FromHeader(Name = FinanceContext)] Guid context,
        Guid id, [FromBody] ManufacturingRateDraftCommandV1 command, CancellationToken ct)
        => owner.CreateVersionAsync(context, id, command, ct);

    [HttpPost("api/fin/cost/v1/rates/{id:guid}/submit")]
    public Task<ManufacturingRateStatusV1> SubmitVersion([FromHeader(Name = FinanceContext)] Guid context,
        Guid id, [FromBody] ManufacturingRateStepCommandV1 command, CancellationToken ct)
        => owner.AdvanceVersionAsync(context, id, false, command, ct);

    [HttpPost("api/fin/cost/v1/rates/{id:guid}/review")]
    public Task<ManufacturingRateStatusV1> ReviewVersion([FromHeader(Name = FinanceContext)] Guid context,
        Guid id, [FromBody] ManufacturingRateStepCommandV1 command, CancellationToken ct)
        => owner.AdvanceVersionAsync(context, id, true, command, ct);

    [HttpPost("api/fin/cost/v1/rates/{id:guid}/release-preview")]
    public Task<ManufacturingRatePreviewV1> PreviewVersion([FromHeader(Name = FinanceContext)] Guid context,
        Guid id, [FromBody] ManufacturingRateTransitionV1 command, CancellationToken ct)
        => owner.PreviewVersionAsync(context, id, command, ct);

    [HttpPost("api/fin/cost/v1/rates/{id:guid}/actions")]
    public Task<ManufacturingRateStatusV1> ApplyVersion([FromHeader(Name = FinanceContext)] Guid context,
        Guid id, [FromBody] ManufacturingRateActionCommandV1 command, CancellationToken ct)
        => owner.ApplyVersionAsync(context, id, command, ct);
}
