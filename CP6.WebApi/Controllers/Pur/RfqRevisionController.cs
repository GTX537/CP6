using System.Data.Common;
using System.Text;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Sys;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.WebApi.Controllers.Pur;

[ApiController, Authorize, Route("api/pur/rfq/v1")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None), RequestSizeLimit(2_097_152)]
public sealed class RfqRevisionController(RfqRevisionOwner owner) : ControllerBase
{
    private const string Root = "/api/pur/rfq/v1/";

    [HttpGet("options")]
    public Task<IActionResult> Options(CancellationToken ct) => Read(() => owner.Options(ct));

    [HttpGet("records")]
    public Task<IActionResult> Records(CancellationToken ct) => Read(() => owner.Records(ct));

    [HttpPost("rfqs/search")]
    public Task<IActionResult> Search([FromBody] System.Text.Json.JsonElement body, CancellationToken ct) =>
        Read(() => owner.Search(RfqCommercialWire.Parse<RfqSearch>(Encoding.UTF8.GetBytes(body.GetRawText())), ct));

    [HttpGet("rfqs/{id}")]
    public Task<IActionResult> Rfq(string id, CancellationToken ct) => Read(() => owner.RootDetail(RfqCommercialWire.Id(id), ct));

    [HttpGet("sources")]
    public Task<IActionResult> Source(string site, string kind, string key, string version, CancellationToken ct) =>
        Read(() => owner.SourceDetail(site, kind, key, version, ct));

    [HttpGet("commands/{id}")]
    public Task<IActionResult> Original(string id, CancellationToken ct) =>
        Reply(async () => Bytes(await owner.Original(RfqCommercialWire.Id(id), ct)));

    [HttpPost("commands/{id}/fence-unobserved")]
    public Task<IActionResult> Fence(string id, CancellationToken ct) =>
        Write("command.fence", id, "commands/{id}/fence-unobserved", "POST", ct);

    [HttpGet("groups/{id}")]
    public Task<IActionResult> Group(string id, CancellationToken ct) => Read(() => owner.Group(RfqCommercialWire.Id(id), ct));

    [HttpGet("rfq-revisions/{id}")]
    public Task<IActionResult> Revision(string id, CancellationToken ct) =>
        Read(() => owner.Detail(RfqCommercialWire.Id(id), "RFQ_REVISION", ct));

    [HttpGet("quote-versions/{id}")]
    public Task<IActionResult> Quote(string id, CancellationToken ct) =>
        Read(() => owner.Detail(RfqCommercialWire.Id(id), "QUOTE_VERSION", ct));

    [HttpGet("comparisons/{id}")]
    public Task<IActionResult> Comparison(string id, CancellationToken ct) =>
        Read(() => owner.Detail(RfqCommercialWire.Id(id), "COMPARISON", ct));

    [HttpGet("decisions/{id}")]
    public Task<IActionResult> Decision(string id, CancellationToken ct) =>
        Read(() => owner.Detail(RfqCommercialWire.Id(id), "SELECTION", ct));

    [HttpGet("bases/{id}")]
    public Task<IActionResult> Basis(string id, CancellationToken ct) =>
        Read(() => owner.Detail(RfqCommercialWire.Id(id), "BASIS", ct));

    [HttpGet("prices/{id}")]
    public Task<IActionResult> PriceDetail(string id, CancellationToken ct) =>
        Read(() => owner.Detail(RfqCommercialWire.Id(id), "PRICE_DRAFT", ct));

    [HttpPost("prices/search")]
    public Task<IActionResult> PriceSearch([FromBody] System.Text.Json.JsonElement body, CancellationToken ct) =>
        Read(() => owner.SearchPrices(RfqCommercialWire.Parse<RfqPriceSearch>(Encoding.UTF8.GetBytes(body.GetRawText())), ct));

    [HttpPost("prices/{id}/successors")]
    public Task<IActionResult> SucceedPrice(string id, CancellationToken ct) =>
        Write("price.successor", id, "prices/{id}/successors", "POST", ct);

    [HttpPost("prices/{id}/publish")]
    public Task<IActionResult> PublishPrice(string id, CancellationToken ct) =>
        Write("price.publish", id, "prices/{id}/publish", "POST", ct);

    [HttpPost("prices/{id}/stop")]
    public Task<IActionResult> StopPrice(string id, CancellationToken ct) =>
        Write("price.stop", id, "prices/{id}/stop", "POST", ct);

    [HttpPost("rfqs")]
    public Task<IActionResult> Create(CancellationToken ct) =>
        Write("create", null, "rfqs", "POST", ct);

    [HttpPost("rfqs/{id}/revisions")]
    public Task<IActionResult> Revise(string id, CancellationToken ct) =>
        Write("revision.create", id, "rfqs/{id}/revisions", "POST", ct);

    [HttpPatch("rfq-revisions/{id}")]
    public Task<IActionResult> Edit(string id, CancellationToken ct) =>
        Write("draft.edit", id, "rfq-revisions/{id}", "PATCH", ct);

    [HttpPost("rfq-revisions/{id}/issue")]
    public Task<IActionResult> Issue(string id, CancellationToken ct) =>
        Write("issue", id, "rfq-revisions/{id}/issue", "POST", ct);

    [HttpPost("rfqs/{id}/quotes")]
    public Task<IActionResult> NewQuote(string id, CancellationToken ct) =>
        Write("quote.create", id, "rfqs/{id}/quotes", "POST", ct);

    [HttpPatch("quote-versions/{id}")]
    public Task<IActionResult> EditQuote(string id, CancellationToken ct) =>
        Write("quote.edit", id, "quote-versions/{id}", "PATCH", ct);

    [HttpPost("quote-versions/{id}/record")]
    public Task<IActionResult> RecordQuote(string id, CancellationToken ct) =>
        Write("quote.record", id, "quote-versions/{id}/record", "POST", ct);

    [HttpPost("quote-versions/{id}/withdraw")]
    public Task<IActionResult> WithdrawQuote(string id, CancellationToken ct) =>
        Write("quote.withdraw", id, "quote-versions/{id}/withdraw", "POST", ct);

    [HttpPost("quote-versions/{id}/successors")]
    public Task<IActionResult> SucceedQuote(string id, CancellationToken ct) =>
        Write("quote.successor", id, "quote-versions/{id}/successors", "POST", ct);

    [HttpPost("comparisons")]
    public Task<IActionResult> Compare(CancellationToken ct) =>
        Write("compare", null, "comparisons", "POST", ct);

    [HttpPost("comparisons/preview")]
    public Task<IActionResult> PreviewComparison([FromBody] System.Text.Json.JsonElement body, CancellationToken ct) =>
        Read(() => owner.PreviewComparison(RfqCommercialWire.Parse<RfqCompare>(Encoding.UTF8.GetBytes(body.GetRawText())), ct));

    [HttpPost("decisions")]
    public Task<IActionResult> Decide(CancellationToken ct) =>
        Write("decision.edit", null, "decisions", "POST", ct);

    [HttpPost("approval-intents")]
    public Task<IActionResult> Approve(CancellationToken ct) =>
        Write("approval.submit", null, "approval-intents", "POST", ct);

    [HttpPost("prices/from-decisions/{id}")]
    public Task<IActionResult> Price(string id, CancellationToken ct) =>
        Write("price.edit", id, "prices/from-decisions/{id}", "POST", ct);

    [HttpPost("bases")]
    public Task<IActionResult> Prepare(CancellationToken ct) =>
        Write("basis.prepare", null, "bases", "POST", ct);

    [HttpPost("bases/{id}/freeze")]
    public Task<IActionResult> Freeze(string id, CancellationToken ct) =>
        Write("basis.freeze", id, "bases/{id}/freeze", "POST", ct);

    [HttpPost("bases/{id}/release")]
    public Task<IActionResult> Release(string id, CancellationToken ct) =>
        Write("basis.release", id, "bases/{id}/release", "POST", ct);

    [HttpPost("groups/{id}/submit")]
    public Task<IActionResult> Submit(string id, CancellationToken ct) =>
        Write("conversion.submit", id, "groups/{id}/submit", "POST", ct);

    private Task<IActionResult> Write(string action, string? target, string template, string method, CancellationToken ct) =>
        Reply(async () =>
        {
            var header = Request.Headers["Idempotency-Key"];
            if (header.Count != 1) throw RfqCommercialWire.Error("RFQ_COMMAND_KEY_REQUIRED", 400);
            var key = RfqCommercialWire.Id(header[0]!);
            Guid? id = target == null ? null : RfqCommercialWire.Id(target);
            var path = Root + template.Replace("{id}", id?.ToString("D"), StringComparison.Ordinal);
            using var body = new MemoryStream();
            await Request.Body.CopyToAsync(body, ct);
            if (action == "command.fence") return Bytes(await owner.Fence(id!.Value, key, body.ToArray(), ct));
            return Bytes(await owner.Command(action, id, path, method, key, body.ToArray(), ct));
        });

    private Task<IActionResult> Read(Func<Task<object>> read) =>
        Reply(async () => new JsonResult(await read()));

    private static ContentResult Bytes(RfqReply value) => new()
    {
        ContentType = "application/json; charset=utf-8",
        Content = Encoding.UTF8.GetString(value.Body),
        StatusCode = value.Status
    };

    private static async Task<IActionResult> Reply(Func<Task<IActionResult>> work)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        async Task<IActionResult> Denied()
        {
            // 未命中、范围收窄及深层原件拒绝共用同一响应下限，避免廉价查询暴露存在性。
            var remaining = TimeSpan.FromMilliseconds(250) - System.Diagnostics.Stopwatch.GetElapsedTime(started);
            if (remaining > TimeSpan.Zero) await Task.Delay(remaining);
            return Failure(404, "RFQ_NOT_FOUND");
        }
        try { return await work(); }
        catch (OrderPriceCorrectionException e) when (e.Status is 403 or 404) { return await Denied(); }
        catch (IamAdministrationExceptionV1 e) when (e.Status is 403 or 404) { return await Denied(); }
        catch (OrderPriceCorrectionException e) { return Failure(e.Status, e.Message); }
        catch (IamAdministrationExceptionV1 e) { return Failure(e.Status, e.Message); }
        catch (CurrentPermissionUnavailableException) { return Failure(503, "AUTHORITY_FENCE_UNAVAILABLE"); }
        catch (PostgresException e) when (e.SqlState is "40001" or "40P01") { return Failure(503, "TECHNICAL_RETRY"); }
        catch (DbException) { return Failure(503, "RFQ_OWNER_UNAVAILABLE"); }
        catch (DbUpdateException) { return Failure(503, "RFQ_OWNER_UNAVAILABLE"); }
    }

    private static IActionResult Failure(int status, string code)
    {
        if (status is 403 or 404)
            return new ContentResult
            {
                StatusCode = 404,
                ContentType = "application/json; charset=utf-8",
                Content = "{\"code\":\"RFQ_NOT_FOUND\",\"message\":\"当前范围内未找到原件。\"}"
            };
        var message = code=="PR_SHARE_SUPERSEDED" ? "申请已拆分或合并，请改用新申请" : status switch
        {
            400 => "请核对字段格式、单据标识和原命令键。",
            401 => "请重新验证身份。",
            409 => "原命令、单据或来源版本已变化。",
            422 => "请核对商业条件与来源依据。",
            _ => "当前无法确认操作结果。"
        };
        return new JsonResult(new { code, message }) { StatusCode = status };
    }
}
