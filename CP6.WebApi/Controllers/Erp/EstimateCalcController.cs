using CP6.Core.Auth;
using CP6.Core.Services;
using CP6.Core.Services.Erp;
using CP6.Entity.DTOs;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace CP6.WebApi.Controllers.Erp;

/// <summary>
/// MSBBPA010 - 見積計算書 Web API
/// </summary>
[ApiController]
[Route("api/estimate-calcs")]
[Authorize]
public class EstimateCalcController : LocalizedControllerBase
{
    private readonly IEstimateCalcService _service;

    public EstimateCalcController(IEstimateCalcService service)
    {
        _service = service;
    }

    private string? CurrentUser => User?.Identity?.Name;

    /// <summary>
    /// 分页列表（MSBBPA020 调用）
    /// GET /api/estimate-calcs?page=1&amp;pageSize=10&amp;customerCd=C0001
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> GetList([FromQuery] EstimateCalcQuery query)
    {
        var (rows, total) = await _service.GetPageListAsync(query);
        return Ok(new { code = 0, message = "OK", data = new { rows, total } });
    }

    /// <summary>
    /// 按 NO 查询单条（含工程明细）
    /// GET /api/estimate-calcs/{no}
    /// </summary>
    [HttpGet("{no}")]
    public async Task<IActionResult> Get(string no, [FromQuery] bool includeDeleted = false)
    {
        var dto = await _service.GetByNoAsync(no, includeDeleted);
        if (dto == null) return NotFound(new { code = 404, message = Localizer["見積計算書NOが未登録です。"], msgId = "MSG-102" });
        return Ok(new { code = 0, message = "OK", data = dto });
    }

    /// <summary>
    /// 新建（登録）
    /// POST /api/estimate-calcs
    /// </summary>
    [HttpPost]
    [RequirePermission("erp-estimate-calc", "add")]
    public async Task<IActionResult> Create([FromBody] EstimateCalcDto dto)
    {
        var no = await _service.CreateAsync(dto, CurrentUser);
        var fresh = await _service.GetByNoAsync(no);
        return Ok(new { code = 0, message = "OK", data = fresh });
    }

    /// <summary>
    /// 修改（訂正）
    /// PUT /api/estimate-calcs/{no}
    /// </summary>
    [HttpPut("{no}")]
    [RequirePermission("erp-estimate-calc", "edit")]
    public async Task<IActionResult> Update(string no, [FromBody] EstimateCalcDto dto)
    {
        try
        {
            await _service.UpdateAsync(no, dto, CurrentUser);
            var fresh = await _service.GetByNoAsync(no);
            return Ok(new { code = 0, message = "OK", data = fresh });
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { code = 404, message = ex.Message });
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict(new
            {
                code = 409,
                message = Localizer["更新対象が、他の処理によって更新されています。最新情報を取得してください。"],
                msgId = "MSG-W10002"
            });
        }
    }

    /// <summary>
    /// 逻辑删除（削除）
    /// DELETE /api/estimate-calcs/{no}
    /// Body: { "rowVersion": "base64..." }
    /// </summary>
    [HttpDelete("{no}")]
    [RequirePermission("erp-estimate-calc", "del")]
    public async Task<IActionResult> Delete(string no, [FromBody] DeleteRequest? req)
    {
        try
        {
            await _service.DeleteAsync(no, req?.RowVersion, CurrentUser);
            return Ok(new { code = 0, message = "OK" });
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { code = 404, message = ex.Message });
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict(new { code = 409, message = Localizer["排他锁冲突"], msgId = "MSG-W10002" });
        }
    }

    /// <summary>
    /// 复制新建（コピー）
    /// POST /api/estimate-calcs/{no}/copy
    /// </summary>
    [HttpPost("{no}/copy")]
    [RequirePermission("erp-estimate-calc", "add")]
    public async Task<IActionResult> Copy(string no)
    {
        try
        {
            var newNo = await _service.CopyAsync(no, CurrentUser);
            var fresh = await _service.GetByNoAsync(newNo);
            return Ok(new { code = 0, message = "OK", data = fresh });
        }
        catch (KeyNotFoundException ex)
        {
            return NotFound(new { code = 404, message = ex.Message });
        }
    }

    /// <summary>
    /// 計算（引擎：面積 × 原紙単価（M_GenericCode Paper）× 段成率（M067））
    /// POST /api/estimate-calcs/calculate
    /// </summary>
    // 2026-07-12 用户裁决撤销匿名(fable终审建议): 定价主数据不对匿名暴露;只读故不贴权限键
    [HttpPost("calculate")]
    public async Task<IActionResult> Calculate([FromBody] EstimateCalcDto dto)
    {
        var result = await _service.CalculateAsync(dto);
        return Ok(new { code = 0, message = "OK", data = result });
    }

    [HttpPost("~/api/main/v2/estimate-sheet-prices/lookup")]
    [OrderOwnerResult]
    [RequestSizeLimit(65_536)]
    public async Task<IActionResult> LookupOwnerPrice([FromServices] EstimateSheetPriceOwnerV2 owner,
        [FromBody] JsonElement request, CancellationToken ct) =>
        Ok(new { code = 0, data = await owner.LookupAsync(EstimateSheetPriceRequestV2.Read<EstimatePriceLookupV2>(request), ct) });

    [HttpPost("~/api/main/v2/estimate-sheet-prices/runs")]
    [OrderOwnerResult]
    [RequestSizeLimit(2_000_000)]
    public async Task<IActionResult> CalculateOwnerPrice([FromServices] EstimateSheetPriceOwnerV2 owner,
        [FromBody] JsonElement request, CancellationToken ct)
    {
        var keys = Request.Headers["Idempotency-Key"];
        if (keys.Count != 1 || !Guid.TryParseExact(keys[0], "D", out var key) || key == Guid.Empty)
            throw new OrderPriceCorrectionException("EST_PRICE_COMMAND_KEY_REQUIRED", 400);
        return Ok(new { code = 0, data = await owner.CalculateAsync(key, EstimateSheetPriceRequestV2.Read<EstimateSheetPriceCalculateV2>(request), ct) });
    }

    [HttpGet("~/api/main/v2/estimate-sheet-prices/runs/{key:guid}")]
    [OrderOwnerResult]
    public async Task<IActionResult> RecoverOwnerPrice([FromServices] EstimateSheetPriceOwnerV2 owner, Guid key,
        CancellationToken ct) => Ok(new { code = 0, data = await owner.RecoverAsync(key, ct) });

    public class DeleteRequest
    {
        public byte[]? RowVersion { get; set; }
    }

    [HttpPost("~/api/main/v2/estimates")]
    [OrderOwnerResult]
    [RequestSizeLimit(524_288)]
    public async Task<IActionResult> CreateFullDraft([FromServices] EstimateSheetPriceOwnerV2 owner,
        [FromBody] JsonElement request, CancellationToken ct) => DraftReceipt(await owner.CreateFullDraftAsync(DraftKey(),
            EstimateSheetPriceRequestV2.Read<EstimateDraftCreateV2>(request), ct));

    [HttpPost("~/api/main/v2/estimates/query")]
    [OrderOwnerResult]
    [RequestSizeLimit(16_384)]
    public async Task<IActionResult> QueryFullDrafts([FromServices] EstimateSheetPriceOwnerV2 owner,
        [FromBody] JsonElement request, CancellationToken ct) => Ok(new
        {
            code = 0, data = await owner.QueryFullDraftsAsync(EstimateSheetPriceRequestV2.Read<EstimateDraftListQueryV2>(request), ct)
        });

    [HttpGet("~/api/main/v2/estimates/{id:guid}/edit")]
    [OrderOwnerResult]
    public async Task<IActionResult> EditFullDraft([FromServices] EstimateSheetPriceOwnerV2 owner, Guid id,
        [FromQuery] long? revision, CancellationToken ct)
    {
        var draft = await owner.ReadFullDraftAsync(id, revision, ct);
        Response.Headers.ETag = draft.ETag;
        return Ok(new { code = 0, data = draft, calculation = EstimateSheetPriceOwnerV2.DescribeCalculation(draft) });
    }

    [HttpPut("~/api/main/v2/estimates/{id:guid}/draft")]
    [OrderOwnerResult]
    [RequestSizeLimit(524_288)]
    public async Task<IActionResult> SaveFullDraft([FromServices] EstimateSheetPriceOwnerV2 owner, Guid id,
        [FromBody] JsonElement request, CancellationToken ct) => DraftReceipt(await owner.SaveFullDraftAsync(id, DraftKey(),
            DraftETag(), EstimateSheetPriceRequestV2.Read<EstimateDraftBodyV2>(request), ct));

    [HttpPost("~/api/main/v2/estimates/{id:guid}/lookups")]
    [OrderOwnerResult]
    [RequestSizeLimit(65_536)]
    public async Task<IActionResult> LookupDraftSource([FromServices] EstimateSheetPriceOwnerV2 owner, Guid id,
        [FromBody] JsonElement request, CancellationToken ct) => Ok(new
        {
            code = 0, data = await owner.LookupDraftSourceAsync(id, EstimateSheetPriceRequestV2.Read<EstimateSourceQueryV2>(request), ct)
        });

    [HttpPost("~/api/main/v2/estimates/{id:guid}/bindings")]
    [OrderOwnerResult]
    [RequestSizeLimit(262_144)]
    public async Task<IActionResult> BindDraftSource([FromServices] EstimateSheetPriceOwnerV2 owner, Guid id,
        [FromBody] JsonElement request, CancellationToken ct) => DraftReceipt(await owner.BindDraftSourceAsync(id, DraftKey(),
            DraftETag(), EstimateSheetPriceRequestV2.Read<EstimateSourceSelectionV2>(request), ct));

    [HttpPost("~/api/main/v2/estimates/{id:guid}/assumptions")]
    [OrderOwnerResult]
    [RequestSizeLimit(16_384)]
    public async Task<IActionResult> RecordDraftAssumption([FromServices] EstimateSheetPriceOwnerV2 owner, Guid id,
        [FromBody] JsonElement request, CancellationToken ct) => DraftReceipt(await owner.RecordDraftAssumptionAsync(id, DraftKey(),
            DraftETag(), EstimateSheetPriceRequestV2.Read<EstimateDraftAssumptionV2>(request), ct));

    [HttpPost("~/api/main/v2/estimates/{id:guid}/copy")]
    [OrderOwnerResult]
    [RequestSizeLimit(262_144)]
    public async Task<IActionResult> CopyFullDraft([FromServices] EstimateSheetPriceOwnerV2 owner, Guid id,
        [FromBody] JsonElement request, CancellationToken ct) => DraftReceipt(await owner.CopyFullDraftAsync(id, DraftKey(),
            EstimateSheetPriceRequestV2.Read<EstimateDraftCopyV2>(request), ct));

    [HttpGet("~/api/main/v2/estimates/commands/{key:guid}")]
    [OrderOwnerResult]
    public async Task<IActionResult> RecoverDraftCommand([FromServices] EstimateSheetPriceOwnerV2 owner, Guid key,
        CancellationToken ct)
    {
        var (receipt, etag, versionIntentDigest) = await owner.RecoverEstimateCommandAsync(key, ct);
        Response.Headers.ETag = etag;
        if (receipt is EstimateVersionReceiptV2)
            return Ok(new { code = 0, data = receipt, receiptSchemaVersion = "EST-CMD/2", versionIntentDigest });
        return Ok(new { code = 0, data = receipt });
    }

    [HttpPost("~/api/main/v2/estimates/{id:guid}/calculations")]
    [OrderOwnerResult]
    [RequestSizeLimit(16_384)]
    public async Task<IActionResult> CalculateFullDraft([FromServices] EstimateSheetPriceOwnerV2 owner,
        Guid id, [FromBody] JsonElement request, CancellationToken ct)
    {
        var (run, receipt, replayed) = await owner.CalculateFullDraftAsync(id, DraftKey(), DraftETag(),
            EstimateSheetPriceRequestV2.Read<EstimateCalculateV2>(request), ct);
        return Ok(new { code = 0, data = run, receipt, replayed });
    }

    [HttpGet("~/api/main/v2/estimates/{id:guid}/calculations/{runId:guid}")]
    [OrderOwnerResult]
    public async Task<IActionResult> ReadCalculation([FromServices] EstimateSheetPriceOwnerV2 owner,
        Guid id, Guid runId, CancellationToken ct) => Ok(new
        {
            code = 0, data = await owner.ReadCalculationAsync(id, runId, ct)
        });

    [HttpPost("~/api/main/v2/estimates/{id:guid}/seal-preview")]
    [OrderOwnerResult]
    [RequestSizeLimit(16_384)]
    public async Task<IActionResult> PreviewSeal([FromServices] EstimateSheetPriceOwnerV2 owner, Guid id,
        [FromBody] JsonElement request, CancellationToken ct) => Ok(new
        {
            code = 0, data = await owner.PreviewSealAsync(id, EstimateSheetPriceRequestV2.Read<EstimateSealPreviewV2>(request), ct)
        });

    [HttpPost("~/api/main/v2/estimates/{id:guid}/versions")]
    [OrderOwnerResult]
    [RequestSizeLimit(262_144)]
    public async Task<IActionResult> Seal([FromServices] EstimateSheetPriceOwnerV2 owner, Guid id,
        [FromBody] JsonElement request, CancellationToken ct) => VersionReceipt(await owner.SealAsync(id,
            DraftKey(), DraftETag(), EstimateSheetPriceRequestV2.Read<EstimateSealV2>(request), ct));

    [HttpPost("~/api/main/v2/estimates/{id:guid}/versions/query")]
    [OrderOwnerResult]
    public async Task<IActionResult> Versions([FromServices] EstimateSheetPriceOwnerV2 owner, Guid id,
        [FromBody] JsonElement request, CancellationToken ct) => Ok(new
        {
            code = 0, data = await owner.QueryVersionsAsync(id, EstimateSheetPriceRequestV2.Read<EstimateVersionQueryV2>(request), ct)
        });

    [HttpGet("~/api/main/v2/estimates/{id:guid}/versions/{versionNo:long}")]
    [OrderOwnerResult]
    public async Task<IActionResult> ReadVersion([FromServices] EstimateSheetPriceOwnerV2 owner, Guid id, long versionNo,
        CancellationToken ct)
    {
        var result = await owner.ReadVersionAsync(id, versionNo, ct);
        Response.Headers.ETag = result.Control.ETag;
        return Ok(new { code = 0, data = result });
    }

    [HttpPost("~/api/main/v2/estimates/{id:guid}/versions/{versionNo:long}/control")]
    [OrderOwnerResult]
    [RequestSizeLimit(16_384)]
    public async Task<IActionResult> WithdrawVersion([FromServices] EstimateSheetPriceOwnerV2 owner, Guid id, long versionNo,
        [FromBody] JsonElement request, CancellationToken ct) => VersionReceipt(await owner.WithdrawAsync(id, versionNo,
            DraftKey(), DraftETag(), EstimateSheetPriceRequestV2.Read<EstimateWithdrawV2>(request), ct));

    private IActionResult VersionReceipt(EstimateVersionDecisionV2 result)
    {
        Response.Headers.ETag = result.Receipt.Control.ETag;
        return Ok(new { code = 0, data = result.Receipt, result.Replayed, receiptSchemaVersion = "EST-CMD/2" });
    }

    private string? DraftETag() => Request.Headers.IfMatch.Count == 1 ? Request.Headers.IfMatch[0] : null;

    private Guid DraftKey()
    {
        var keys = Request.Headers["Idempotency-Key"];
        if (keys.Count != 1 || !Guid.TryParseExact(keys[0], "D", out var key) || key == Guid.Empty)
            throw new OrderPriceCorrectionException("EST_DRAFT_COMMAND_KEY_REQUIRED", 400);
        return key;
    }

    private IActionResult DraftReceipt(EstimateDraftReceiptV2 receipt)
    {
        Response.Headers.ETag = receipt.ETag;
        return Ok(new { code = 0, data = receipt });
    }
}
