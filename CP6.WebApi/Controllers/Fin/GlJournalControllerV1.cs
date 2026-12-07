using System.Text.Json;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Sys;
using CP6.WebApi.Controllers.Erp;
using CP6.WebApi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CP6.WebApi.Controllers.Fin;

[ApiController, Authorize, OrderOwnerResult]
[Route("api/fin/gl/v1")]
public sealed class GlJournalControllerV1(GlSourceApplication owner, IamAdministrationV1 iam, IConfiguration configuration)
    : ControllerBase
{
    private const string LedgerHeader = "X-Finance-Ledger";
    private string EnvironmentId => configuration["FinanceCosting:EnvironmentId"] ?? "";
    private Guid ApprovalEnvironment => HttpContext.RequestServices.GetRequiredService<ScopeAuthorizationFenceV1>().EnvironmentId;

    [HttpGet("options")]
    public Task<IActionResult> Options() => Run(async (actor, ct) =>
    {
        var choices = await owner.LedgerChoices(actor, EnvironmentId, ct);
        return Ok(new
        {
            choices = choices.Select(choice => new { ledgerId = choice.Id, choice.LegalEntityKey, choice.LedgerKey,
                choice.Currency, choice.BusinessDate }),
            canDraft = actor.ActionKeys.Contains("fin-journal:add"),
            canRevise = actor.ActionKeys.Contains("fin-journal:revise"),
        });
    });

    [HttpGet("journals")]
    public Task<IActionResult> List([FromHeader(Name = LedgerHeader)] Guid ledgerId, [FromQuery] int limit = 20)
        => Run(async (actor, ct) =>
        {
            var ledger = await owner.OpenLedger(actor, ledgerId, EnvironmentId, ct);
            if (limit is < 1 or > 100) throw GlSourceWireV1.Error("GL_PAGE_SIZE_INVALID");
            var rows = await owner.Drafts(ledger, limit, ct);
            return Ok(rows.Select(row => new { row.JournalId, row.Revision, row.Draft.VoucherDate,
                row.Draft.Description, row.Draft.Currency, row.State }));
        });

    [HttpGet("journals/{id:guid}")]
    public Task<IActionResult> Detail([FromHeader(Name = LedgerHeader)] Guid ledgerId, Guid id)
        => Run(async (actor, ct) => Ok(await owner.DraftOriginal(
            await owner.OpenLedger(actor, ledgerId, EnvironmentId, ct), actor, id, null, ct)));

    [HttpGet("journals/{id:guid}/revisions/{revision:long}")]
    public Task<IActionResult> Revision([FromHeader(Name = LedgerHeader)] Guid ledgerId, Guid id, long revision)
        => Run(async (actor, ct) => Ok(await owner.DraftOriginal(
            await owner.OpenLedger(actor, ledgerId, EnvironmentId, ct), actor, id, revision, ct)));

    [HttpGet("master-selections")]
    public Task<IActionResult> AccountChoices([FromHeader(Name = LedgerHeader)] Guid ledgerId, [FromQuery] DateOnly date)
        => Run(async (actor, ct) => Ok(await owner.JournalAccountChoices(
            await owner.OpenLedger(actor, ledgerId, EnvironmentId, ct), actor, date, ct)));

    [HttpPost("journals"), RequestSizeLimit(GlSourceWireV1.OriginalLimit)]
    public Task<IActionResult> Create([FromHeader(Name = LedgerHeader)] Guid ledgerId, [FromBody] JsonElement body)
        => Save(ledgerId, null, body);

    [HttpPost("journals/{id:guid}/revisions"), RequestSizeLimit(GlSourceWireV1.OriginalLimit)]
    public Task<IActionResult> Revise([FromHeader(Name = LedgerHeader)] Guid ledgerId, Guid id, [FromBody] JsonElement body)
        => Save(ledgerId, id, body);

    [HttpPost("events/{id:guid}/prepare"), RequestSizeLimit(GlSourceWireV1.OriginalLimit)]
    public Task<IActionResult> Prepare([FromHeader(Name = LedgerHeader)] Guid ledgerId, Guid id, [FromBody] JsonElement body)
    {
        var command = Parse<GlPrepareCommandV1>(body);
        return Run(async (actor, ct) => Ok(await owner.PrepareInUowAsync(
            await owner.OpenLedger(actor, ledgerId, EnvironmentId, ct), actor, id, command, ct)), command.CommandId);
    }

    [HttpGet("events/{id:guid}")]
    public Task<IActionResult> Event([FromHeader(Name = LedgerHeader)] Guid ledgerId, Guid id)
        => Run(async (actor, ct) =>
        {
            var ledger = await owner.OpenLedger(actor, ledgerId, EnvironmentId, ct);
            var plan = await owner.EventOriginal(ledger, actor.UserId, id, ct);
            return Ok(new { plan.EventId, plan.Revision, plan.PeriodId, plan.Readiness, plan.State,
                legs = plan.Legs.Select(leg => new { leg.LegKey, leg.DependsOn, leg.JournalId, leg.Applicability,
                    leg.NotApplicableReason, leg.MissingKeys }), plan.NoEffectReceiptId, plan.FrozenAt });
        });

    [HttpGet("sources")]
    public Task<IActionResult> SourceReceipts([FromHeader(Name = LedgerHeader)] Guid ledgerId, [FromQuery] int limit = 20)
        => Run(async (actor, ct) =>
        {
            var ledger = await owner.OpenLedger(actor, ledgerId, EnvironmentId, ct);
            if (limit is < 1 or > 100) throw GlSourceWireV1.Error("GL_PAGE_SIZE_INVALID");
            return Ok(await owner.SourceReceipts(ledger, actor.UserId, limit, ct));
        });

    [HttpGet("sources/{id:guid}")]
    public Task<IActionResult> SourceReceipt([FromHeader(Name = LedgerHeader)] Guid ledgerId, Guid id)
        => Run(async (actor, ct) => Ok(await owner.SourceReceipt(
            await owner.OpenLedger(actor, ledgerId, EnvironmentId, ct), actor.UserId, id, ct)));

    [HttpGet("commands/{id:guid}")]
    public Task<IActionResult> Original([FromHeader(Name = LedgerHeader)] Guid ledgerId, Guid id)
        => Run(async (actor, ct) => Ok(await owner.CommandOriginal(
            await owner.OpenLedger(actor, ledgerId, EnvironmentId, ct), actor, id, ct)));

    [HttpPost("journals/{id:guid}/submit"), RequestSizeLimit(GlSourceWireV1.OriginalLimit)]
    public Task<IActionResult> SubmitApproval([FromHeader(Name = LedgerHeader)] Guid ledgerId, Guid id, [FromBody] JsonElement body)
    {
        var command = Parse<GlApprovalSubmitV1>(body);
        return Run(async (actor, ct) => Accepted(await owner.SubmitApprovalInUowAsync(
            await owner.OpenLedger(actor, ledgerId, EnvironmentId, ct), actor, ApprovalEnvironment, id, command, ct)), command.CommandId);
    }

    [HttpGet("journals/{id:guid}/approval")]
    public Task<IActionResult> Approval([FromHeader(Name = LedgerHeader)] Guid ledgerId, Guid id, [FromQuery] long? revision)
        => Run(async (actor, ct) => Ok(await owner.ApprovalStatus(
            await owner.OpenLedger(actor, ledgerId, EnvironmentId, ct), actor, ApprovalEnvironment, id, revision, ct)));

    [HttpPost("journals/{id:guid}/apply-decision"), RequestSizeLimit(GlSourceWireV1.OriginalLimit)]
    public Task<IActionResult> ApplyApproval([FromHeader(Name = LedgerHeader)] Guid ledgerId, Guid id, [FromBody] JsonElement body)
    {
        var command = Parse<GlApprovalApplyV1>(body);
        return Run(async (actor, ct) => Ok(await owner.ApplyApprovalInUowAsync(
            await owner.OpenLedger(actor, ledgerId, EnvironmentId, ct), actor, ApprovalEnvironment, id, command, ct)), command.CommandId);
    }

    [HttpPost("journals/{id:guid}/withdraw"), RequestSizeLimit(GlSourceWireV1.OriginalLimit)]
    public Task<IActionResult> WithdrawApproval([FromHeader(Name = LedgerHeader)] Guid ledgerId, Guid id, [FromBody] JsonElement body)
    {
        var command = Parse<GlApprovalWithdrawV1>(body);
        return Run(async (actor, ct) => Accepted(await owner.WithdrawApprovalInUowAsync(
            await owner.OpenLedger(actor, ledgerId, EnvironmentId, ct), actor, ApprovalEnvironment, id, command, ct)), command.CommandId);
    }

    private Task<IActionResult> Save(Guid ledgerId, Guid? id, JsonElement body)
    {
        var command = Parse<GlDraftCommandV1>(body);
        return Run(async (actor, ct) =>
        {
            var ledger = await owner.OpenLedger(actor, ledgerId, EnvironmentId, ct);
            var result = await owner.SaveDraftInUowAsync(ledger, actor, id, command, ct);
            return StatusCode(201, result);
        }, command.CommandId);
    }

    private async Task<IActionResult> Run(Func<UserPermissionContext, CancellationToken, Task<IActionResult>> use,
        Guid? commandId = null)
    {
        try
        {
            return await iam.ExecuteWithKnownAbortAsync(null, CurrentActor, async (actor, ct) =>
            {
                var result = await use(actor, ct);
                if (await CurrentActor(ct) != actor.UserId) throw new IamAdministrationExceptionV1(401, "REAUTH_REQUIRED");
                return result;
            }, HttpContext.RequestAborted);
        }
        catch (IamAdministrationExceptionV1 error) when (error.Message == "IAM_OPERATION_UNKNOWN" && commandId is not null)
        {
            return Accepted(new { kind = "OUTCOME_UNKNOWN", commandId, queryPath = $"/api/fin/gl/v1/commands/{commandId:D}" });
        }
        catch (IamAdministrationExceptionV1 error)
        {
            return StatusCode(error.Status, new { code = error.Status, message = error.Message });
        }
        catch (Exception error) when (error is System.Data.Common.DbException or CurrentPermissionUnavailableException)
        {
            return StatusCode(503, new { code = 503, message = "GL_QUERY_UNAVAILABLE" });
        }

        Task<Guid> CurrentActor(CancellationToken ct) => IamAdministrationHttpV1.CurrentActor(HttpContext, ct);
    }

    private static T Parse<T>(JsonElement body) where T : class
    {
        GlSourceWireV1.UniqueProperties(body);
        try { return body.Deserialize<T>(GlSourceWireV1.Json) ?? throw new JsonException(); }
        catch (JsonException) { throw GlSourceWireV1.Error("GL_REQUEST_INVALID"); }
    }
}
