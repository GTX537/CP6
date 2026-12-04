using CP6.Core.Auth;
using CP6.Core.Services;
using CP6.Core.Services.Erp;
using CP6.Entity.DTOs;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Text.Json;

namespace CP6.WebApi.Controllers.Erp;

/// <summary>
/// MSBBPA130 Web シート単価マスタ
/// </summary>
[ApiController]
[Authorize]
[Route("api/sheet-unit-prices")]
public class SheetUnitPriceController : LocalizedControllerBase
{
    private readonly ISheetUnitPriceService _service;
    public SheetUnitPriceController(ISheetUnitPriceService service) { _service = service; }

    [HttpPost("~/api/main/v1/sheet-prices/metadata-selections")]
    [RequirePermission("erp-sheet-unit-price", "import")]
    [OrderOwnerResult]
    public async Task<IActionResult> Metadata([FromServices] SheetPricePreflightV1 preflight,
        [FromBody] SheetPriceContextRequestV1 request, CancellationToken ct)
        => Ok(new { code = 0, data = await preflight.MetadataAsync(request, ct) });

    [HttpPost("~/api/main/v1/sheet-prices/imports/preview")]
    [RequirePermission("erp-sheet-unit-price", "import")]
    [RequestSizeLimit(50_000_000)]
    [RequestFormLimits(MultipartBodyLengthLimit = 50_000_000)]
    [OrderOwnerResult]
    public async Task<IActionResult> FilePreview([FromServices] SheetPricePreflightV1 preflight,
        IFormFile file, [FromForm] string legalEntityKey, [FromForm] string baseCd, [FromForm] DateOnly baseDate,
        [FromForm] SheetPriceImportDiv importDiv, [FromForm] string formatVersion, [FromForm] string metadataSelection,
        CancellationToken ct)
    {
        var form = await Request.ReadFormAsync(ct);
        string[] expected = [nameof(legalEntityKey), nameof(baseCd), nameof(baseDate), nameof(importDiv), nameof(formatVersion), nameof(metadataSelection)];
        if (form.Files.Count != 1 || form.Count != expected.Length || expected.Any(field => form[field].Count != 1))
            throw new OrderPriceCorrectionException("PRICE_PREVIEW_INPUT_INVALID", 400);
        SheetPriceMetadataSelectionV1? selection;
        try { selection = JsonSerializer.Deserialize<SheetPriceMetadataSelectionV1>(metadataSelection, SheetPriceProfileCatalogV1.Wire); }
        catch (JsonException) { throw new OrderPriceCorrectionException("METADATA_SELECTION_INVALID", 400); }
        if (selection is null) throw new OrderPriceCorrectionException("METADATA_SELECTION_INVALID", 400);
        await using var input = file.OpenReadStream();
        var request = new SheetPriceContextRequestV1(legalEntityKey, baseCd, baseDate, importDiv, formatVersion);
        return Ok(new { code = 0, data = await preflight.FileAsync(request, selection, file.FileName, file.Length, input, ct) });
    }

    [HttpPost("~/api/main/v1/sheet-prices/rows/preview")]
    [RequirePermission("erp-sheet-unit-price", "import")]
    [RequestSizeLimit(50_000_000)]
    [OrderOwnerResult]
    public async Task<IActionResult> ManualPreview([FromServices] SheetPricePreflightV1 preflight,
        [FromBody] SheetPriceManualRequestV1 request, CancellationToken ct)
        => Ok(new { code = 0, data = await preflight.ManualAsync(request, ct) });

    [HttpGet("~/api/main/v1/sheet-prices/imports/{previewId:guid}")]
    [OrderOwnerResult]
    public async Task<IActionResult> ReadPreview([FromServices] SheetPricePublicationV1 prices, Guid previewId, CancellationToken ct)
        => Ok(new { code = 0, data = await prices.ReadPreviewAsync(previewId, ct) });

    [HttpPost("~/api/main/v1/sheet-prices/batches")]
    [RequestSizeLimit(1_000_000)]
    [OrderOwnerResult]
    public async Task<IActionResult> CommitBatch([FromServices] SheetPricePublicationV1 prices, [FromBody] SheetPriceBatchRequestV1 request,
        CancellationToken ct) => ReceiptResult(await prices.CommitAsync(CommandKey(), request, ct));

    [HttpGet("~/api/main/v1/sheet-prices/commands/{commandKey:guid}")]
    [OrderOwnerResult]
    public async Task<IActionResult> Recover([FromServices] SheetPricePublicationV1 prices, Guid commandKey, CancellationToken ct)
        => Ok(new { code = 0, data = await prices.RecoverAsync(commandKey, ct), correlationId = HttpContext.TraceIdentifier,
            asOf = DateTimeOffset.UtcNow });

    [HttpPost("~/api/main/v1/sheet-prices/query")]
    [RequestSizeLimit(16_384)]
    [OrderOwnerResult]
    public async Task<IActionResult> QueryVersions([FromServices] SheetPricePublicationV1 prices, [FromBody] SheetPriceQueryRequestV1 request,
        CancellationToken ct) => Ok(new { code = 0, data = await prices.QueryAsync(request, ct) });

    [HttpGet("~/api/main/v1/sheet-prices/{priceId:guid}/versions/{versionNo}")]
    [OrderOwnerResult]
    public async Task<IActionResult> ReadVersion([FromServices] SheetPricePublicationV1 prices, Guid priceId, string versionNo, CancellationToken ct)
        => Ok(new { code = 0, data = await prices.ReadVersionAsync(priceId, versionNo, ct) });

    [HttpPost("~/api/main/v1/sheet-prices/{priceId:guid}/control")]
    [RequestSizeLimit(16_384)]
    [OrderOwnerResult]
    public async Task<IActionResult> ChangeControl([FromServices] SheetPricePublicationV1 prices, Guid priceId,
        [FromBody] SheetPriceControlRequestV1 request, CancellationToken ct)
        => ReceiptResult(await prices.ControlAsync(priceId, CommandKey(), Request.Headers.IfMatch.ToString(), request, ct));

    [HttpPost("~/api/main/v2/sheet-prices/estimate-coverage-policies")]
    [RequestSizeLimit(65_536)]
    [OrderOwnerResult]
    public async Task<IActionResult> RecordEstimateCoverage([FromServices] SheetPricePublicationV1 prices,
        [FromBody] JsonElement request, CancellationToken ct) => Ok(new { code = 0,
        data = await prices.RecordEstimateCoverage(EstimateSheetPriceRequestV2.Read<EstimatePaperCoveragePolicyV2>(request), ct) });

    private Guid CommandKey()
    {
        var keys = Request.Headers["Idempotency-Key"];
        return keys.Count == 1 && Guid.TryParseExact(keys[0], "D", out var key) && key != Guid.Empty ? key
            : throw new OrderPriceCorrectionException("PRICE_COMMAND_KEY_REQUIRED", 400);
    }

    private IActionResult ReceiptResult(SheetPriceReceiptV1 receipt) => receipt.State == "REJECTED"
        ? Conflict(new { code = 409, message = receipt.ErrorCode, data = receipt })
        : Ok(new { code = 0, data = receipt });

    /// <summary>参照検索 — GET /api/sheet-unit-prices/list</summary>
    [HttpGet("list")]
    public async Task<IActionResult> List(
        [FromQuery] DateTime baseDate,
        [FromQuery] string baseCd,
        [FromQuery] SheetPriceImportDiv importDiv = SheetPriceImportDiv.Standard,
        [FromQuery] string? customerCd = null,
        [FromQuery] string? salesStaffCd = null)
    {
        var rows = await _service.SearchAsync(new SheetPriceQueryDto
        {
            BaseDate = baseDate, BaseCd = baseCd, ImportDiv = importDiv,
            CustomerCd = customerCd, SalesStaffCd = salesStaffCd,
        });
        return Ok(new { code = 0, message = "OK", data = rows });
    }

    /// <summary>Excel 取込（multipart upload）— POST /api/sheet-unit-prices/import</summary>
    [HttpPost("import")]
    [RequestSizeLimit(50_000_000)] // 50 MB
    [RequirePermission("erp-sheet-unit-price", "import")]
    public async Task<IActionResult> Import(
        IFormFile file,
        [FromForm] DateTime baseDate,
        [FromForm] string baseCd,
        [FromForm] SheetPriceImportDiv importDiv = SheetPriceImportDiv.Standard)
    {
        if (file == null || file.Length == 0)
            return BadRequest(new { code = 400, message = Localizer["E10097: ファイルが選択されていません"] });
        using var stream = file.OpenReadStream();
        var result = await _service.ImportExcelAsync(stream, baseDate, baseCd, importDiv);
        return Ok(new { code = 0, message = "OK", data = result });
    }

    /// <summary>旧客户端批更入口只返回升级要求。</summary>
    [HttpPut("batch-update")]
    [RequirePermission("erp-sheet-unit-price", "edit")]
    [OrderOwnerResult]
    public async Task<IActionResult> BatchUpdate([FromBody] SheetPriceBatchUpdateDto request)
    {
        var userName = User?.Identity?.Name;
        var count = await _service.BatchUpdateAsync(request, userName);
        return Ok(new { code = 0, message = "OK", data = new { updated = count } });
    }
}
