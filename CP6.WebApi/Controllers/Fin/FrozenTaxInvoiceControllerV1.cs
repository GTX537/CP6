using CP6.Core.Services.Erp;
using CP6.Core.Services.Fin;
using CP6.WebApi.Controllers.Erp;
using CP6.WebApi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Extensions.Options;

namespace CP6.WebApi.Controllers.Fin;

[ApiController, Authorize, OrderOwnerResult]
[Route("api/fin/{invoiceKind:regex(^(ap|ar)$)}/invoice/professional-drafts")]
public sealed class FrozenTaxInvoiceControllerV1(GlAccountWorkflowOwnerV1 master, IApInvoiceService ap,
    IArInvoiceService ar, IOptions<ApiBehaviorOptions> apiBehavior) : ControllerBase
{
    [HttpPost]
    public async Task<IActionResult> Create(string invoiceKind, [FromHeader(Name="X-Finance-Context")] Guid context,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Disallow), ModelBinder(BinderType = typeof(TaxInvoiceRequestBinderV1))]
        TaxInvoiceCommandV1? command, CancellationToken ct)
    {
        var input = HttpContext.Features.Get<TaxInvoiceHttpInputV1>()!;
        try
        {
            return Ok(await master.ForProfessional("tax").CreateTaxInvoice(context,invoiceKind,input.Bind,ap,ar,Current,ct));
        }
        catch (TaxInvoiceInputRejectedV1 error)
        {
            return InvalidInput(error.ModelState);
        }
        catch (OrderPriceCorrectionException error) when (error.Message == "LEDGER_CONTEXT_UNPROVEN" && input.UnboundLegacyFailure is not null)
        {
            return InvalidInput(input.UnboundLegacyFailure!);
        }
        catch (OrderPriceCorrectionException error) when (error.Message == "IAM_OPERATION_UNKNOWN" && command is not null)
        {
            return Accepted(new { kind="OUTCOME_UNKNOWN", command.OperationRef });
        }
    }

    [HttpGet("commands/{operation:guid}")]
    public Task<object> Original(string invoiceKind, [FromHeader(Name="X-Finance-Context")] Guid context,
        Guid operation, CancellationToken ct) => master.ForProfessional("tax").InvoiceOriginal(context,invoiceKind,operation,Current,ct);

    [HttpGet("commands/{operation:guid}/master-uses")]
    public Task<object> UseHistory(string invoiceKind, [FromHeader(Name="X-Finance-Context")] Guid context,
        Guid operation, CancellationToken ct) => master.ForProfessional("tax").InvoiceUseHistory(context,invoiceKind,operation,Current,ct);

    private IActionResult InvalidInput(ModelStateDictionary state)
    {
        ModelState.Merge(state);
        return apiBehavior.Value.InvalidModelStateResponseFactory(ControllerContext);
    }

    private Task<Guid> Current(CancellationToken ct) => IamAdministrationHttpV1.CurrentActor(HttpContext,ct);
}
