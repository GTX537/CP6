using CP6.Core.Services.Erp;
using CP6.Core.Services.Pur;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace CP6.WebApi.Controllers.Pur;

// 自动模型校验可能在动作前短路。拒绝响应也不得缓存。
[AttributeUsage(AttributeTargets.Method)]
internal sealed class AcceptanceNoStoreAttribute : Attribute, IAlwaysRunResultFilter
{
    public void OnResultExecuting(ResultExecutingContext context) => context.HttpContext.Response.Headers.CacheControl = "no-store";
    public void OnResultExecuted(ResultExecutedContext context) { }
}

public partial class GoodsReceiptController
{
    [HttpGet("/api/pur/gr/v1/receipts/{id:guid}/acceptance")]
    public Task<IActionResult> ReadAcceptance(Guid id, [FromServices] GoodsReceiptAcceptanceV1 owner, CancellationToken ct) =>
        Provider(async () =>
        {
            var view = await owner.ReadAsync(id, ct);
            Response.Headers.ETag = view.Tag;
            return Ok(view);
        });

    [HttpGet("/api/pur/gr/v1/receipts/{id:guid}/inspection-sources")]
    public Task<IActionResult> InspectionSources(Guid id, [FromServices] GoodsReceiptAcceptanceV1 owner, CancellationToken ct) =>
        Provider(async () => Ok(await owner.SourcesAsync(id, ct)));

    [HttpGet("/api/pur/gr/v1/receipts/{id:guid}/lines/{lineId:guid}/handoff-basis"), AcceptanceNoStore]
    public Task<IActionResult> HandoffBasis(Guid id, Guid lineId, [FromServices] GoodsReceiptAcceptanceV1 owner,
        CancellationToken ct) => Provider(async () => Ok(await owner.HandoffAsync(id, lineId,
            Request.Query["scopeVersion"], Request.Query["basisRevision"], ct)));

    [HttpGet("/api/pur/gr/v1/receipts/{id:guid}/scope-sets/{version:long}")]
    public Task<IActionResult> AcceptanceScope(Guid id, long version, [FromServices] GoodsReceiptAcceptanceV1 owner,
        CancellationToken ct) => Provider(async () => Ok(await owner.ScopeAsync(id, version, ct)));

    [HttpPost("/api/pur/gr/v1/receipts/{id:guid}/acceptance/apply"), AcceptanceNoStore]
    public Task<IActionResult> ApplyAcceptance(Guid id, [FromServices] GoodsReceiptAcceptanceV1 owner, GrApplyV1 input,
        CancellationToken ct) => Provider(async () =>
    {
        try { return Ok(await owner.ApplyAsync(id, ProviderKey(), AcceptanceTag(), input, ct)); }
        catch (OrderPriceCorrectionException e) when (GoodsReceiptAcceptanceV1.RejectedBeforeWrite(e))
        {
            // 由 Owner 证明本次请求未写入。页面只可据此按原编号重试，不能换号。其余 503 仍按结果未知处理。
            return StatusCode(e.Status, new { code = e.Status, message = e.Message, registration = "REJECTED_BEFORE_REGISTRATION" });
        }
    });

    [HttpPost("/api/pur/gr/v1/receipts/{id:guid}/acceptance/resolve"), AcceptanceNoStore]
    public Task<IActionResult> ResolveAcceptance(Guid id, [FromServices] GoodsReceiptAcceptanceV1 owner, GrApplyV1 input,
        CancellationToken ct) => Provider(async () => Ok(await owner.ResolveAsync(id, ProviderKey(), AcceptanceTag(), input, ct)));

    private string? AcceptanceTag()
    {
        var tags = Request.Headers.IfMatch;
        return tags.Count == 1 ? tags[0] : null;
    }

    [HttpGet("/api/pur/gr/v1/receipts/{id:guid}/acceptance/commands/{key:guid}")]
    public Task<IActionResult> AcceptanceCommand(Guid id, Guid key, [FromServices] GoodsReceiptAcceptanceV1 owner,
        CancellationToken ct) => Provider(async () => Ok(await owner.QueryAsync(id, key, ct)));

    [HttpPost("/internal/pur/gr/v1/quality-notices"), AcceptanceNoStore]
    [RequestSizeLimit(1024 * 1024)]
    public Task<IActionResult> ReceiveQuality([FromServices] GoodsReceiptAcceptanceV1 owner, System.Text.Json.JsonElement input,
        CancellationToken ct) => Provider(async () =>
    {
        var result = await owner.IngestEnvelopeAsync(input, ct);
        return StatusCode(result.State == "CONFLICT" ? 409 : 202, result);
    });

    [HttpPost("/internal/pur/gr/v1/stock-quality-results"), AcceptanceNoStore]
    public Task<IActionResult> ObserveQuality([FromServices] GoodsReceiptAcceptanceV1 owner, GrStockInputV1 input,
        CancellationToken ct) => Provider(async () => Accepted(await owner.ObserveStockAsync(input, ct)));

    [HttpGet("/internal/pur/gr/v1/ingress/{message:guid}")]
    public Task<IActionResult> ReadQualityIngress(Guid message, [FromServices] GoodsReceiptAcceptanceV1 owner,
        CancellationToken ct) => Provider(async () => Ok(await owner.IngressAsync(message, ct)));

    [HttpPost("/internal/pur/gr/v1/receipts/{id:guid}/acceptance/resume")]
    public Task<IActionResult> ResumeAcceptance(Guid id, [FromServices] GoodsReceiptAcceptanceV1 owner,
        CancellationToken ct) => Provider(async () => Ok(await owner.ResumeAsync(id, ct)));

    [HttpGet("/internal/pur/gr/v1/facts/{id:guid}/ACCEPTANCE/{version:long}")]
    public Task<IActionResult> AcceptanceFact(Guid id, long version, [FromServices] GoodsReceiptAcceptanceV1 owner,
        CancellationToken ct) => Provider(async () => Ok(await owner.FactAsync(id, version, ct)));

    [HttpGet("/internal/pur/gr/v1/facts/{id:guid}/RECEIPT/{version:long}")]
    public Task<IActionResult> ReceiptFact(Guid id, long version, [FromServices] GoodsReceiptAcceptanceV1 owner,
        CancellationToken ct) => Provider(async () => Ok(await owner.ManifestAsync(id, "RECEIPT", version, ct)));

    [HttpGet("/internal/pur/gr/v1/allocation-manifests/{id:guid}/{kind}/{version:long}")]
    public Task<IActionResult> ReceiptManifest(Guid id, string kind, long version, [FromServices] GoodsReceiptAcceptanceV1 owner,
        CancellationToken ct) => Provider(async () => Ok(await owner.ManifestAsync(id, kind, version, ct)));

    [HttpGet("/internal/pur/gr/v1/receipts/{id:guid}/supply-acceptance")]
    public Task<IActionResult> SupplyAcceptance(Guid id, [FromServices] GoodsReceiptAcceptanceV1 owner, CancellationToken ct) =>
        Provider(async () => Ok(await owner.SupplyAsync(id, ct)));
}
