using CP6.Core.Services.Erp;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CP6.WebApi.Controllers.Erp;

[ApiController, Authorize, OrderOwnerResult, Route("api/main/v1/sales-orders")]
public sealed class SalesOrderDraftController(SalesOrderDraftOwnerV1 owner) : ControllerBase
{
    [HttpPost]
    [RequestSizeLimit(2 * 1024 * 1024)]
    public Task<SalesDraftReceiptV1> Create([FromHeader(Name = "Idempotency-Key")] string? key,
        [FromBody] SalesDraftCreateV1 input, CancellationToken ct) => owner.CreateAsync(key ?? "", input, ct);

    [HttpGet("{orderId:guid}")]
    public async Task<IActionResult> Summary(Guid orderId, CancellationToken ct)
    {
        var draft = await owner.ReadAsync(orderId, ct);
        Response.Headers.ETag = draft.Etag;
        return Ok(new
        {
            draft.OrderId, draft.EditingVersion, draft.EffectiveVersion, draft.Etag, draft.Lifecycle,
            commercialCancelled = false, sourceProtocol = draft.SourceKind, sourceReceipt = (SalesDraftEvidenceV1?)null,
            draft.MissingConditions, asOf = draft.AsOf.UtcDateTime
        });
    }

    [HttpGet("{orderId:guid}/draft")]
    public async Task<SalesDraftViewV1> Draft(Guid orderId, CancellationToken ct)
    {
        var draft = await owner.ReadAsync(orderId, ct);
        Response.Headers.ETag = draft.Etag;
        return draft;
    }

    [HttpPost("{orderId:guid}/details/query")]
    public Task<SalesDraftDetailV1> Details(Guid orderId, [FromBody] SalesDraftDetailQueryV1 query, CancellationToken ct) =>
        owner.ReadDetailsAsync(orderId, query, ct);

    [HttpPut("{orderId:guid}/draft")]
    [RequestSizeLimit(2 * 1024 * 1024)]
    public Task<SalesDraftReceiptV1> Save(Guid orderId, [FromHeader(Name = "Idempotency-Key")] string? key,
        [FromHeader(Name = "If-Match")] string? expected, [FromBody] SalesDraftSaveV1 input, CancellationToken ct)
        => owner.SaveAsync(orderId, key ?? "", IfMatchHeader(expected), input, ct);

    [HttpPost("{orderId:guid}/draft-cancellations")]
    public Task<SalesDraftReceiptV1> Discard(Guid orderId, [FromHeader(Name = "Idempotency-Key")] string? key,
        [FromHeader(Name = "If-Match")] string? expected, [FromBody] SalesDraftReasonV1 input, CancellationToken ct)
        => owner.DiscardAsync(orderId, key ?? "", IfMatchHeader(expected), input, ct);

    [HttpPost("command-results/query")]
    public Task<SalesDraftReceiptV1> Original([FromBody] SalesDraftReceiptQueryV1 input, CancellationToken ct)
        => owner.OriginalAsync(input, ct);

    [HttpPost("{orderId:guid}/draft/import-previews")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(544 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = 544 * 1024)]
    public async Task<SalesDraftImportPreviewV1> ImportPreview(Guid orderId, [FromHeader(Name = "If-Match")] string? expected,
        IFormFile file, CancellationToken ct)
    {
        if (file.Length is < 1 or > 512 * 1024)
            throw new OrderPriceCorrectionException("ORDER_DRAFT_IMPORT_FILE_INVALID", 422);
        using var contents = new MemoryStream((int)file.Length);
        await file.CopyToAsync(contents, ct);
        return await owner.PreviewAsync(orderId, IfMatchHeader(expected), file.FileName, contents.ToArray(), ct);
    }

    [HttpPost("{orderId:guid}/draft/import-confirmations")]
    public Task<SalesDraftReceiptV1> ConfirmImport(Guid orderId, [FromHeader(Name = "Idempotency-Key")] string? key,
        [FromHeader(Name = "If-Match")] string? expected, [FromBody] SalesDraftImportConfirmV1 input, CancellationToken ct)
        => owner.ConfirmImportAsync(orderId, key ?? "", IfMatchHeader(expected), input, ct);

    // 保留全部头值，由 Owner 在通过读门后按单个强标签比对。
    private string? IfMatchHeader(string? expected) =>
        Request.Headers.IfMatch.Count == 0 ? expected : Request.Headers.IfMatch.ToString();
}
