using System.Text.Json;
using CP6.Core.Services.Sys;
using CP6.WebApi.Localization;
using Microsoft.Extensions.Localization;

namespace CP6.WebApi.Middleware;

/// <summary>
/// 全局捕获 <see cref="BizException"/> → 用 <see cref="IStringLocalizer"/> 把错误码解析为
/// 当前请求 culture 的本地化消息，返回项目统一信封 <c>{ code, message, data }</c>。i18n 优化 P1。
///
/// 注册位置必须在 <c>UseRequestLocalization</c> 之内（其后），否则异常上抛时
/// RequestLocalization 已还原 culture，解析会落到默认语言。
/// </summary>
public class BizExceptionMiddleware
{
    private readonly RequestDelegate _next;

    public BizExceptionMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext context, IStringLocalizer localizer)
    {
        try
        {
            await _next(context);
        }
        catch (BizException ex)
        {
            var localized = ex.Args.Length > 0 ? localizer[ex.Code, ex.Args] : localizer[ex.Code];
            context.Response.StatusCode = ex.HttpStatus;
            context.Response.ContentType = "application/json; charset=utf-8";
            var payload = JsonSerializer.Serialize(new
            {
                code = ex.HttpStatus,
                errorCode = ex.Code,
                message = localized.Value,   // 已是当前 culture 译文；未命中则回退码本身
                data = (object?)null
            });
            await context.Response.WriteAsync(payload);
        }
        catch (IamAdministrationExceptionV1 ex) when (ex.Message == "IAM_CRM_USER_SEAL_PENDING")
        {
            context.Response.StatusCode = ex.Status;
            await context.Response.WriteAsJsonAsync(new { code = ex.Status, message = ex.Message });
        }
        catch (Exception error) when (context.Request.Path.StartsWithSegments("/api/space") &&
            error.GetBaseException() is Npgsql.PostgresException { SqlState: "23514", MessageText: "SOURCE_VERSION_FROZEN" })
        {
            context.Response.StatusCode = 409;
            await context.Response.WriteAsJsonAsync(new
            {
                code = 409, errorCode = "SOURCE_VERSION_FROZEN", message = "该设计版本已永久冻结。", data = (object?)null
            });
        }
        catch (Microsoft.EntityFrameworkCore.DbUpdateException ex) when (
            ex.InnerException is Npgsql.PostgresException { SqlState: "23514", MessageText: "AUTHORITY_FENCE_UNAVAILABLE" })
        {
            // A legacy EF entry attempted to write an identity owned by controlled FLOW authoring.
            // Keep its existing envelope, with a precise unavailable result instead of a server error.
            context.Response.StatusCode = 503;
            await context.Response.WriteAsJsonAsync(new { code = "AUTHORITY_FENCE_UNAVAILABLE", message = "AUTHORITY_FENCE_UNAVAILABLE" });
        }
    }
}
