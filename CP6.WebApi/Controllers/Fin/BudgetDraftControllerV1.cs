using System.Data;
using System.Data.Common;
using System.Text.Json;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Sys;
using CP6.WebApi.Controllers.Erp;
using CP6.WebApi.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace CP6.WebApi.Controllers.Fin;

[ApiController, Authorize, OrderOwnerResult]
[Route("api/fin/budget/v1")]
public sealed class BudgetDraftControllerV1(BudgetDraftOwnerV1 owner, IamAdministrationV1 iam, IConfiguration configuration)
    : ControllerBase
{
    private const string LedgerHeader = "X-Finance-Ledger";
    private const int RequestLimit = 1_048_576;
    private static readonly JsonSerializerOptions CommandJson = new(GlSourceWireV1.Json)
    {
        PropertyNameCaseInsensitive = false,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };
    private string EnvironmentId => configuration["FinanceCosting:EnvironmentId"] ?? "";

    [HttpGet("options")]
    public Task<IActionResult> Options() => Run(async (actor, ct) => Ok(await owner.Options(actor, EnvironmentId, ct)));

    [HttpGet("creation-contexts")]
    public Task<IActionResult> CreationContext([FromHeader(Name = LedgerHeader)] Guid ledger, [FromQuery] int fiscalYear) =>
        InScope(ledger, async (frame, ct) => Ok(await owner.CreationContext(frame, fiscalYear, ct)));

    [HttpGet("budgets")]
    public Task<IActionResult> Roots([FromHeader(Name = LedgerHeader)] Guid ledger) =>
        InScope(ledger, async (frame, ct) => Ok(await owner.ListRoots(frame, ct)));

    [HttpPost("budgets"), RequestSizeLimit(RequestLimit)]
    public Task<IActionResult> CreateRoot([FromHeader(Name = LedgerHeader)] Guid ledger, [FromBody] JsonElement body)
    {
        var command = Parse<BudgetRootCommandV1>(body);
        return InScope(ledger, async (frame, ct) => Ok(await owner.CreateRoot(frame, command, ct)), "roots", command.CommandId);
    }

    [HttpGet("budgets/{root:guid}/versions")]
    public Task<IActionResult> Versions([FromHeader(Name = LedgerHeader)] Guid ledger, Guid root) =>
        InScope(ledger, async (frame, ct) => Ok(await owner.ListVersions(frame, root, ct)));

    [HttpPost("budgets/{root:guid}/versions"), RequestSizeLimit(RequestLimit)]
    public Task<IActionResult> CreateVersion([FromHeader(Name = LedgerHeader)] Guid ledger, Guid root, [FromBody] JsonElement body)
    {
        var command = Parse<BudgetCreateVersionV1>(body);
        return InScope(ledger, async (frame, ct) => Ok(await owner.CreateVersion(frame, root, command, ct)), "versions", command.CommandId);
    }

    [HttpGet("versions/{version:guid}/context")]
    public Task<IActionResult> Version([FromHeader(Name = LedgerHeader)] Guid ledger, Guid version, [FromQuery] long? revision) =>
        InScope(ledger, async (frame, ct) => Ok(await owner.Detail(frame, version, revision, ct)));

    [HttpGet("versions/{version:guid}/lines")]
    public Task<IActionResult> Lines([FromHeader(Name = LedgerHeader)] Guid ledger, Guid version, [FromQuery] long? revision) =>
        InScope(ledger, async (frame, ct) => Ok((await owner.Detail(frame, version, revision, ct)).Lines));

    [HttpGet("master-selections")]
    public Task<IActionResult> MasterSelections([FromHeader(Name = LedgerHeader)] Guid ledger) =>
        InScope(ledger, async (frame, ct) => Ok(await owner.Choices(frame, ct)));

    [HttpPost("versions/{version:guid}/revisions"), RequestSizeLimit(RequestLimit)]
    public Task<IActionResult> ReviseVersion([FromHeader(Name = LedgerHeader)] Guid ledger, Guid version, [FromBody] JsonElement body) =>
        ChangeVersion(ledger, version, body, false);

    [HttpPost("versions/{version:guid}/discard"), RequestSizeLimit(RequestLimit)]
    public Task<IActionResult> DiscardVersion([FromHeader(Name = LedgerHeader)] Guid ledger, Guid version, [FromBody] JsonElement body) =>
        ChangeVersion(ledger, version, body, true);

    [HttpPost("versions/{version:guid}/lines"), RequestSizeLimit(RequestLimit)]
    public Task<IActionResult> CreateLine([FromHeader(Name = LedgerHeader)] Guid ledger, Guid version, [FromBody] JsonElement body) =>
        SaveLine(ledger, version, null, body);

    [HttpPut("versions/{version:guid}/lines/{line:guid}"), RequestSizeLimit(RequestLimit)]
    public Task<IActionResult> UpdateLine([FromHeader(Name = LedgerHeader)] Guid ledger, Guid version, Guid line, [FromBody] JsonElement body) =>
        SaveLine(ledger, version, line, body);

    [HttpPost("versions/{version:guid}/lines/{line:guid}/discard"), RequestSizeLimit(RequestLimit)]
    public Task<IActionResult> DiscardLine([FromHeader(Name = LedgerHeader)] Guid ledger, Guid version, Guid line, [FromBody] JsonElement body)
    {
        var command = Parse<BudgetVersionCommandV1>(body);
        return InScope(ledger, async (frame, ct) => Ok(await owner.RemoveLine(frame, version, line, command, ct)),
            "line-discard", command.CommandId);
    }

    [HttpGet("import-template")]
    public Task<IActionResult> ImportTemplate([FromHeader(Name = LedgerHeader)] Guid ledger, [FromQuery] Guid versionId) =>
        InScope(ledger, async (frame, ct) => File(await owner.Template(frame, versionId, ct),
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "预算导入模板.xlsx"));

    [HttpPost("versions/{version:guid}/import-previews"), RequestSizeLimit(RequestLimit)]
    public Task<IActionResult> Preview([FromHeader(Name = LedgerHeader)] Guid ledger, Guid version, [FromBody] JsonElement body)
    {
        var request = Parse<BudgetImportPreviewRequestV1>(body);
        return InScope(ledger, async (frame, ct) => Ok(await owner.PreviewImport(frame, version, request, ct)));
    }

    [HttpGet("versions/{version:guid}/import-previews/{preview:guid}")]
    public Task<IActionResult> PreviewOriginal([FromHeader(Name = LedgerHeader)] Guid ledger, Guid version, Guid preview) =>
        InScope(ledger, async (frame, ct) => Ok(await owner.ImportPreviewOriginal(frame, version, preview, ct)));

    [HttpPost("versions/{version:guid}/imports"), RequestSizeLimit(RequestLimit)]
    public Task<IActionResult> Confirm([FromHeader(Name = LedgerHeader)] Guid ledger, Guid version, [FromBody] JsonElement body)
    {
        var command = Parse<BudgetImportConfirmV1>(body);
        return InScope(ledger, async (frame, ct) => Ok(await owner.ConfirmImport(frame, version, command, ct)), "imports", command.CommandId);
    }

    [HttpPost("actual-copy-snapshots"), RequestSizeLimit(RequestLimit)]
    public Task<IActionResult> SnapshotActual([FromHeader(Name = LedgerHeader)] Guid ledger, [FromBody] JsonElement body)
    {
        var request = Parse<BudgetActualRequestV1>(body);
        return InScope(ledger, async (frame, ct) => Ok(await owner.SnapshotActual(frame, request, ct)));
    }

    [HttpGet("actual-copy-snapshots/{snapshot:guid}")]
    public Task<IActionResult> SnapshotOriginal([FromHeader(Name = LedgerHeader)] Guid ledger, Guid snapshot) =>
        InScope(ledger, async (frame, ct) => Ok(await owner.ActualSnapshotOriginal(frame, snapshot, ct)));

    [HttpPost("budgets/{root:guid}/copy-mapping-proposals"), RequestSizeLimit(RequestLimit)]
    public Task<IActionResult> MapActual([FromHeader(Name = LedgerHeader)] Guid ledger, Guid root, [FromBody] JsonElement body)
    {
        var request = Parse<BudgetMappingRequestV1>(body);
        return InScope(ledger, async (frame, ct) => Ok(await owner.PreviewMapping(frame, root, request, ct)));
    }

    [HttpGet("budgets/{root:guid}/copy-mapping-proposals/{mapping:guid}")]
    public Task<IActionResult> MappingOriginal([FromHeader(Name = LedgerHeader)] Guid ledger, Guid root, Guid mapping) =>
        InScope(ledger, async (frame, ct) => Ok(await owner.MappingOriginalView(frame, root, mapping, ct)));

    private Guid ApprovalEnvironment => HttpContext.RequestServices.GetRequiredService<ScopeAuthorizationFenceV1>().EnvironmentId;

    [HttpGet("versions/{version:guid}/approval")]
    public Task<IActionResult> Review([FromHeader(Name = LedgerHeader)] Guid ledger, Guid version) =>
        InScope(ledger, async (frame, ct) => Ok(await owner.Review(frame, ApprovalEnvironment, version, ct)));

    [HttpPost("versions/{version:guid}/submit"), RequestSizeLimit(RequestLimit)]
    public Task<IActionResult> Submit([FromHeader(Name = LedgerHeader)] Guid ledger, Guid version, [FromBody] JsonElement body)
    {
        var command = Parse<BudgetSubmitV1>(body);
        return InScope(ledger, async (frame, ct) => Ok(await owner.Submit(frame, ApprovalEnvironment, version, command, ct)),
            "submit", command.CommandId);
    }

    [HttpPost("versions/{version:guid}/withdraw"), RequestSizeLimit(RequestLimit)]
    public Task<IActionResult> Withdraw([FromHeader(Name = LedgerHeader)] Guid ledger, Guid version, [FromBody] JsonElement body)
    {
        var command = Parse<BudgetWithdrawV1>(body);
        return InScope(ledger, async (frame, ct) => Ok(await owner.Withdraw(frame, ApprovalEnvironment, version, command, ct)),
            "withdraw", command.CommandId);
    }

    [HttpPost("versions/{version:guid}/activate"), RequestSizeLimit(RequestLimit)]
    public Task<IActionResult> Activate([FromHeader(Name = LedgerHeader)] Guid ledger, Guid version, [FromBody] JsonElement body)
    {
        var command = Parse<BudgetActivationV1>(body);
        return InScope(ledger, async (frame, ct) => Ok(await owner.Apply(frame, ApprovalEnvironment, version, command, ct)),
            "activate", command.CommandId);
    }

    [HttpGet("commands/{route}/{id:guid}")]
    public Task<IActionResult> CommandOriginal([FromHeader(Name = LedgerHeader)] Guid ledger, string route, Guid id) =>
        InScope(ledger, async (frame, ct) => Ok(await owner.CommandOriginal(frame, route, id, ct)));

    [HttpGet("commands/{id:guid}")]
    public Task<IActionResult> CommandOriginalByRoute([FromHeader(Name = LedgerHeader)] Guid ledger, Guid id,
        [FromQuery] string originalRouteKey) =>
        InScope(ledger, async (frame, ct) => Ok(await owner.CommandOriginal(frame, originalRouteKey, id, ct)));

    internal static T Parse<T>(JsonElement body) where T : class
    {
        GlSourceWireV1.UniqueProperties(body);
        try
        {
            var command = body.Deserialize<T>(CommandJson) ?? throw new JsonException();
            if (command is BudgetLineCommandV1 line)
            {
                var input = body.GetProperty("line").GetProperty("spreadInput");
                var properties = input.EnumerateObject().Select(property => property.Name).ToHashSet(StringComparer.Ordinal);
                var allowed = line.Line.SpreadInput.Kind switch
                {
                    "EVEN" => new[] { "kind", "annualAmount" },
                    "SEASONAL" => new[] { "kind", "annualAmount", "periodWeights" },
                    "MANUAL" => new[] { "kind", "periodAmounts" },
                    _ => [],
                };
                if (!properties.SetEquals(allowed)) throw new JsonException();
            }
            return command;
        }
        catch (JsonException) { throw BudgetDraftRulesV1.Error("BUDGET_REQUEST_INVALID", 400); }
    }

    private Task<IActionResult> SaveLine(Guid ledger, Guid version, Guid? line, JsonElement body)
    {
        var command = Parse<BudgetLineCommandV1>(body);
        return InScope(ledger, async (frame, ct) => Ok(await owner.SaveLine(frame, version, line, command, ct)), "lines", command.CommandId);
    }

    private Task<IActionResult> ChangeVersion(Guid ledger, Guid version, JsonElement body, bool discard)
    {
        var command = Parse<BudgetVersionCommandV1>(body);
        return InScope(ledger, async (frame, ct) => Ok(await owner.ReviseVersion(frame, version, command, discard, ct)),
            discard ? "version-discard" : "version-revisions", command.CommandId);
    }

    private Task<IActionResult> InScope(Guid ledger, Func<BudgetDraftOwnerV1.Frame, CancellationToken, Task<IActionResult>> use,
        string? route = null, Guid? command = null) =>
        Run(async (actor, ct) => await use(await owner.Open(actor, ledger, EnvironmentId, ct), ct), route, command);

    private async Task<IActionResult> Run(Func<UserPermissionContext, CancellationToken, Task<IActionResult>> use,
        string? route = null, Guid? command = null)
    {
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    return await iam.ExecuteWithKnownAbortAsync(null, CurrentActor, async (actor, ct) =>
                    {
                        var result = await use(actor, ct);
                        if (await CurrentActor(ct) != actor.UserId) throw new IamAdministrationExceptionV1(401, "REAUTH_REQUIRED");
                        return result;
                    }, HttpContext.RequestAborted, IsolationLevel.Serializable);
                }
                catch (Exception error) when (route is "submit" or "activate" or "withdraw" &&
                    CP6.Core.Persistence.DatabaseFailureClassifier.Classify(error).SqlState == PostgresErrorCodes.DeadlockDetected)
                {
                    if (attempt == 3) throw new IamAdministrationExceptionV1(503, "TECHNICAL_RETRY");
                }
                catch (PostgresException error) when (command is not null && error is
                    { SqlState: PostgresErrorCodes.UniqueViolation, SchemaName: "cp6_main_owner_v1",
                        TableName: "operations", ConstraintName: "operations_pkey" })
                {
                    // 锁前已建立的 Serializable 快照可能看不到并发写入的原键。已中止后以新快照查原结果。
                    if (attempt == 3) throw new IamAdministrationExceptionV1(503, "TECHNICAL_RETRY");
                }
            }
        }
        catch (IamAdministrationExceptionV1 error) when (error.Message == "IAM_OPERATION_UNKNOWN" && command is not null)
        {
            return Accepted(new { kind = "OUTCOME_UNKNOWN", commandId = command, route,
                queryPath = $"/api/fin/budget/v1/commands/{route}/{command:D}" });
        }
        catch (IamAdministrationExceptionV1 error) when (error.Status is 403 or 404)
        {
            throw BudgetDraftRulesV1.Hidden();
        }
        catch (IamAdministrationExceptionV1 error)
        {
            return StatusCode(error.Status, new { code = error.Status, message = error.Message });
        }
        catch (ScopeAuthorizationExceptionV1 error) when (error.Status == 404)
        {
            throw BudgetDraftRulesV1.Hidden();
        }
        catch (ScopeAuthorizationExceptionV1 error)
        {
            return StatusCode(error.Status, new { code = error.Status, message = error.Message });
        }
        catch (Exception error) when (error is DbException or CurrentPermissionUnavailableException)
        {
            return StatusCode(503, new { code = 503, message = "BUDGET_QUERY_UNAVAILABLE" });
        }

        Task<Guid> CurrentActor(CancellationToken ct) => IamAdministrationHttpV1.CurrentActor(HttpContext, ct);
    }
}
