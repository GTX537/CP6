using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Wms;
using CP6.Entity.Contracts.Wire;
using Microsoft.AspNetCore.Mvc;

namespace CP6.WebApi.Controllers.Wms;

public partial class ReportCenterController
{
    private static readonly JsonSerializerOptions AnalyticsWire = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never
    };

    private static JsonResult Receipt(object data) => new(AnalyticsResponseV1.Create(data),AnalyticsWire);

    private static async Task<JsonResult> ReportReceipt(Task<AnalyticsPageV1> result)
    {
        try { return Receipt(await result); }
        catch (AnalyticsReportRejectedExceptionV1 rejected) { return Receipt(rejected.Decision); }
    }

    private static T Body<T>(JsonElement body) where T:class
    {
        try
        {
            using var document = StrictJson.Parse(Encoding.UTF8.GetBytes(body.GetRawText()));
            return body.Deserialize<T>(AnalyticsWire) ?? throw new JsonException();
        }
        catch (JsonException) { throw new OrderPriceCorrectionException("REPORT_QUERY_INVALID",400); }
    }

    private void RequireKey(Guid id)
    {
        var key = Request.Headers["Idempotency-Key"];
        if (id == Guid.Empty || key.Count != 1 || key[0] != id.ToString("D"))
            throw new OrderPriceCorrectionException("REPORT_QUERY_INVALID",400);
    }

    [HttpGet("analytics-v1/scope")]
    public async Task<IActionResult> AnalyticsScope([FromQuery] Guid? reportId,
        [FromServices] ReportAnalyticsOwnerV1 owner, CancellationToken ct) =>
        Receipt(await owner.RecoveryScopeAsync(reportId,ct));

    [HttpGet("analytics-v1/contexts/{cut:guid}/{anchor:guid}")]
    public async Task<IActionResult> AnalyticsUse(Guid cut, Guid anchor, [FromServices] ReportAnalyticsOwnerV1 owner,
        CancellationToken ct) => Receipt(await owner.UseAsync(cut,anchor,ct));

    [HttpPost("analytics-v1/reports/{id:guid}")]
    public async Task<IActionResult> CreateAnalytics(Guid id, [FromBody] JsonElement body,
        [FromServices] ReportAnalyticsOwnerV1 owner, CancellationToken ct)
    {
        RequireKey(id);
        return await ReportReceipt(owner.CreateAsync(id,Body<AnalyticsRequestV1>(body),ct));
    }

    [HttpGet("analytics-v1/reports/{id:guid}")]
    public async Task<IActionResult> ReadAnalytics(Guid id, [FromQuery] Guid? cursor,
        [FromServices] ReportAnalyticsOwnerV1 owner, CancellationToken ct) =>
        await ReportReceipt(owner.PageAsync(id,cursor,ct));

    [HttpPost("analytics-v1/reports/{id:guid}/resolve")]
    public async Task<IActionResult> ResolveAnalytics(Guid id, [FromBody] JsonElement body,
        [FromServices] ReportAnalyticsOwnerV1 owner, CancellationToken ct)
    {
        RequireKey(id);
        return Receipt(await owner.ResolveAsync(id,Body<AnalyticsRequestV1>(body),ct));
    }

    [HttpPost("analytics-v1/reports/{id:guid}/retire")]
    public async Task<IActionResult> RetireAnalytics(Guid id, [FromBody] JsonElement body,
        [FromServices] ReportAnalyticsOwnerV1 owner, CancellationToken ct)
    {
        RequireKey(id);
        return Receipt(await owner.RetireAsync(id,Body<AnalyticsRequestV1>(body),ct));
    }

    [HttpPost("analytics-v1/reports/{id:guid}/resume")]
    public async Task<IActionResult> ResumeAnalytics(Guid id, [FromServices] ReportAnalyticsOwnerV1 owner,
        CancellationToken ct)
    {
        RequireKey(id);
        return await ReportReceipt(owner.ResumeAsync(id,ct));
    }

    [HttpPost("analytics-v1/exports/{id:guid}")]
    public async Task<IActionResult> ExportAnalytics(Guid id, [FromBody] JsonElement body,
        [FromServices] ReportAnalyticsOwnerV1 owner, CancellationToken ct)
    {
        RequireKey(id);
        var request = Body<AnalyticsExportRequestV1>(body);
        return Receipt(await owner.ExportAsync(id,request.ReportId,request.Format,ct));
    }

    [HttpGet("analytics-v1/exports/{id:guid}")]
    public async Task<IActionResult> ReadAnalyticsExport(Guid id, [FromServices] ReportAnalyticsOwnerV1 owner,
        CancellationToken ct) => Receipt(await owner.ReadExportAsync(id,ct));

    [HttpPost("analytics-v1/exports/{id:guid}/resolve")]
    public async Task<IActionResult> ResolveAnalyticsExport(Guid id, [FromBody] JsonElement body,
        [FromServices] ReportAnalyticsOwnerV1 owner, CancellationToken ct)
    {
        RequireKey(id);
        return Receipt(await owner.ResolveExportAsync(id,Body<AnalyticsExportRequestV1>(body),ct));
    }

    [HttpPost("analytics-v1/exports/{id:guid}/retire")]
    public async Task<IActionResult> RetireAnalyticsExport(Guid id, [FromBody] JsonElement body,
        [FromServices] ReportAnalyticsOwnerV1 owner, CancellationToken ct)
    {
        RequireKey(id);
        return Receipt(await owner.RetireExportAsync(id,Body<AnalyticsExportRequestV1>(body),ct));
    }

    [HttpPost("analytics-v1/exports/{id:guid}/resume")]
    public async Task<IActionResult> ResumeAnalyticsExport(Guid id, [FromServices] ReportAnalyticsOwnerV1 owner,
        CancellationToken ct)
    {
        RequireKey(id);
        return Receipt(await owner.ResumeExportAsync(id,ct));
    }

    [HttpGet("analytics-v1/exports/{id:guid}/download")]
    public async Task<IActionResult> DownloadAnalytics(Guid id, [FromServices] ReportAnalyticsOwnerV1 owner,
        CancellationToken ct)
    {
        var file = await owner.ReadExportAsync(id,ct);
        var bytes = await owner.DownloadAsync(id,ct);
        return file.Format == "CSV" ? File(bytes,"text/csv; charset=utf-8",$"stock-{id:D}.csv")
            : File(bytes,"application/json",$"stock-{id:D}.json");
    }
}
