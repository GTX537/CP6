using CP6.Core.Auth;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Sys;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CP6.WebApi.Controllers.Fin;

/// <summary>会计期间 / 月结 REST —— 财务章02 §1/§3。/api/fin/period。</summary>
[ApiController]
[Route("api/fin/period")]
[Authorize]
public class PeriodController : ControllerBase
{
    private readonly FiscalPeriodReadGateV1 _read;
    private readonly IPeriodCloseService _close;
    private readonly FiscalPeriodOperationV1 _operations;
    public PeriodController(FiscalPeriodReadGateV1 read, IPeriodCloseService close, FiscalPeriodOperationV1 operations)
    {
        _read = read;
        _close = close;
        _operations = operations;
    }

    private string CurrentUser => User?.Identity?.Name ?? "anonymous";
    private IActionResult Ok2(object? data = null) => Ok(new { code = 0, message = "OK", data });
    private IActionResult Fin(FinResult r) => r.Ok ? Ok2() : BadRequest(new { code = 400, message = r.Code, args = r.Args });

    /// <summary>期间列表（可按年）。</summary>
    [HttpGet]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> List([FromQuery] int? year, CancellationToken ct)
    {
        var rows = await _read.OpenAsync(null, ct);
        if (year is int value) rows = rows.Where(row => row.Year == value);
        return Ok2(await rows.OrderByDescending(row => row.Year).ThenByDescending(row => row.Month).ToListAsync(ct));
    }

    /// <summary>读取准确期间的当前状态。</summary>
    [HttpGet("{id:guid}")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Detail(Guid id, CancellationToken ct)
    {
        var rows = await _read.OpenAsync(null, ct);
        var period = await rows.SingleOrDefaultAsync(row => row.Id == id, ct);
        return period is null ? Missing() : Ok2(period);
    }

    /// <summary>结账前检查清单（不落库，仅返回可否结账）。</summary>
    [HttpGet("{id}/pre-close-check")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> PreCheck(Guid id, CancellationToken ct)
    {
        var rows = await _read.OpenAsync("close", ct);
        if (!await rows.AnyAsync(row => row.Id == id, ct)) return Missing();
        var result = await _close.PreCloseCheckAsync(id);
        return result.Code == FiscalPeriodReadGateV1.MissingCode ? Missing() : Fin(result);
    }

    private IActionResult Missing() => NotFound(new { code = 404, message = FiscalPeriodReadGateV1.MissingCode });

    /// <summary>按原键读取已提交的月结或反结账结果。</summary>
    [HttpGet("{id:guid}/operations/{operationId:guid}")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Original(Guid id, Guid operationId, CancellationToken ct)
    {
        try
        {
            var result = await _operations.FindAsync(id, operationId, ct);
            return result is null ? Missing() : Ok2(result);
        }
        catch (CurrentPermissionUnavailableException) { return Missing(); }
        catch (Exception error) when (error is System.Data.Common.DbException
            || error is InvalidOperationException { Message: "PERIOD_ORIGINAL_UNAVAILABLE" })
        { return StatusCode(503, new { code = 503, message = "PERIOD_ORIGINAL_UNAVAILABLE" }); }
    }

    /// <summary>结账（锁期）。</summary>
    [HttpPost("{id}/close")]
    [RequirePermission("fin-period", "close")]
    public Task<IActionResult> Close(Guid id) => WritePeriodAsync(id, "close", () => _close.CloseAsync(id, CurrentUser));

    /// <summary>反结账（危险动作，限高权限）。</summary>
    [HttpPost("{id}/reopen")]
    [RequirePermission("fin-period", "reopen")]
    public Task<IActionResult> Reopen(Guid id) => WritePeriodAsync(id, "reopen", () => _close.ReopenAsync(id, CurrentUser));

    /// <summary>年结（损益结转 3103→3104 + 锁年）。财年 12 期须全部结账。</summary>
    [HttpPost("year-close/{fiscalYear:int}")]
    [RequirePermission("fin-period", "year-close")]
    public Task<IActionResult> YearClose(int fiscalYear) => FinanceMasterWriteV1.Execute(this, async () => Fin(await _close.YearCloseAsync(fiscalYear, CurrentUser)));

    /// <summary>反年结（危险动作，红冲年结凭证 + 12 期回 Closed，限高权限）。</summary>
    [HttpPost("reopen-year/{fiscalYear:int}")]
    [RequirePermission("fin-period", "reopen-year")]
    public Task<IActionResult> ReopenYear(int fiscalYear) => FinanceMasterWriteV1.Execute(this, async () => Fin(await _close.ReopenYearAsync(fiscalYear, CurrentUser)));

    private Task<IActionResult> WritePeriodAsync(Guid periodId, string action, Func<Task<FinResult>> apply)
    {
        if (!Request.Headers.TryGetValue("Idempotency-Key", out var keys))
            return FinanceMasterWriteV1.Execute(this, async () => Fin(await apply()));
        if (keys.Count != 1 || !Guid.TryParseExact(keys[0], "D", out var commandId) || commandId == Guid.Empty)
            return Task.FromResult<IActionResult>(BadRequest(new { code = 400, message = "PERIOD_COMMAND_KEY_INVALID" }));

        return FinanceMasterWriteV1.Execute(this, async () =>
        {
            var (status, original) = await _operations.ApplyAsync(periodId, commandId, action, apply, HttpContext.RequestAborted);
            if (status.Code == FiscalPeriodReadGateV1.MissingCode) return Missing();
            if (status.Code == "PERIOD_COMMAND_KEY_REUSED") return Conflict(new { code = 409, message = status.Code });
            return original is null ? Fin(status) : Ok2(original);
        });
    }
}
