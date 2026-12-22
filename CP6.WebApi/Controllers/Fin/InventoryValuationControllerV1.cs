using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Fin.InventoryValuation;
using CP6.WebApi.Controllers.Erp;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CP6.WebApi.Controllers.Fin;

[ApiController, Authorize, OrderOwnerResult]
[Route("api/fin/inventory/v1")]
public sealed class InventoryValuationControllerV1(InventoryValuationOwnerV1 owner) : ControllerBase
{
    [HttpGet("ledgers")]
    public Task<JsonElement> Ledgers(CancellationToken ct) => owner.OptionsAsync(ct);

    [HttpPost("receipts/{receipt:guid}/lines/{part:guid}/prepare")]
    public Task<InventoryPreparationV1> Prepare(Guid receipt, Guid part, [FromHeader(Name = "X-Finance-Ledger")] Guid ledger,
        CancellationToken ct) => owner.PrepareAsync(ledger, receipt, part, ct);

    [HttpPost("valuation-sources")]
    public Task<IActionResult> Register([FromBody] JsonElement body, CancellationToken ct) => Execute("INV-C01", body, ct);

    [HttpPost("receipt-valuations")]
    public Task<IActionResult> Value([FromBody] JsonElement body, CancellationToken ct) => Execute("INV-C02", body, ct);

    [HttpPost("measurements/{work:guid}/prepare")]
    public Task<JsonElement> PrepareMeasurement(Guid work, [FromHeader(Name = "X-Finance-Ledger")] Guid ledger,
        CancellationToken ct) => owner.PrepareMeasurementAsync(ledger, work, ct);

    [HttpPost("measurements")]
    public Task<JsonElement> Measure([FromBody] JsonElement body, CancellationToken ct) => owner.MeasureAsync(body, ct);

    [HttpPost("measurements/original")]
    public Task<JsonElement> MeasurementOriginal([FromBody] JsonElement body, CancellationToken ct) =>
        owner.OriginalMeasurementAsync(body, ct);

    [HttpPost("commands/query")]
    public Task<JsonElement> Query([FromBody] JsonElement body, CancellationToken ct) => owner.QueryAsync(body, ct);

    [HttpPost("commands/original")]
    public Task<JsonElement> Original([FromBody] JsonElement body, CancellationToken ct) => owner.OriginalAsync(body, ct);

    private async Task<IActionResult> Execute(string operation, JsonElement body, CancellationToken ct)
    {
        const string query = "/api/fin/inventory/v1/commands/query";
        try
        {
            var result = await owner.ExecuteAsync(operation, body, ct);
            return result.GetProperty("kind").GetString() switch
            {
                "PENDING" => Accepted(result),
                "FAILED_NO_EFFECT" => StatusCode(result.GetProperty("problem").GetProperty("status").GetInt32(), result),
                _ => Ok(result)
            };
        }
        catch (OrderPriceCorrectionException error) when (error.Message.StartsWith("INV_GATE_", StringComparison.Ordinal) ||
            error.Message is "COMMAND_BINDING_CONFLICT" or "BUSINESS_EFFECT_CONFLICT" or "RESULT_UNKNOWN")
        {
            var unknown = error.Message == "RESULT_UNKNOWN";
            var lookup = unknown || error.Message is "COMMAND_BINDING_CONFLICT" or "BUSINESS_EFFECT_CONFLICT";
            var problem = new
            {
                status = error.Status, code = error.Message, retry = lookup ? "QUERY_ORIGINAL" :
                    error.Status == 409 ? "REPREPARE_AFTER_AUTHORIZED_CHANGE" : "NONE",
                originalQuery = lookup ? query : null, traceId = Guid.NewGuid(), issues = Array.Empty<object>()
            };
            if (!unknown)
                return StatusCode(error.Status, new { kind = "FAILED_NO_EFFECT", problem, originalReceipt = (object?)null,
                    invocation = new { replayed = false, persisted = false, originalReceiptQuery = query } });
            var binding = body.GetProperty("binding");
            var command = binding.GetProperty("commandId").GetGuid();
            var work = new { workId = command, originalCommandId = command, kind = operation, state = "UNKNOWN",
                step = "COMMIT", queryPath = query, leaseId = command, writerEpoch = body.GetProperty("expected").GetProperty("writerEpoch"),
                checkpoint = "QUERY_ORIGINAL", resultRef = (object?)null, reasonCodes = new[] { error.Message } };
            return StatusCode(503, new { kind = "UNKNOWN", work, problem, query });
        }
    }
}
