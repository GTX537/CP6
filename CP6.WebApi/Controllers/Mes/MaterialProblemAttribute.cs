using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace CP6.WebApi.Controllers.Mes;

// 权限过滤器提前返回时仍使用同一隐藏响应。隐藏分支不带对象或请求特有的标识。
[AttributeUsage(AttributeTargets.Method)]
internal sealed class MaterialProblemAttribute : Attribute, IAlwaysRunResultFilter
{
    internal static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web);
    public void OnResultExecuting(ResultExecutingContext context)
    {
        context.HttpContext.Response.Headers.CacheControl = "no-store";
        if (context.Result is ObjectResult { StatusCode: 404 })
            context.Result = Problem(404, "NOT_FOUND", null);
    }
    public void OnResultExecuted(ResultExecutedContext context) { }

    internal static ObjectResult Problem(int status, string reason, string? trace)
    {
        var (code, recovery) = status switch
        {
            400 => ("INVALID_WIRE", "FIX_REQUEST"),
            401 => ("UNAUTHENTICATED", "REFRESH_AUTHORITY"),
            403 => ("FORBIDDEN", "REFRESH_AUTHORITY"),
            404 => ("NOT_FOUND", "REFRESH_AUTHORITY"),
            409 when reason == "REQUEST_KEY_CONFLICT" => (reason, "QUERY_ORIGINAL_KEY"),
            409 when reason is "BINDING_MISMATCH" or "MATERIAL_REVISION_CHANGED" or "SCOPE_MISMATCH" =>
                (reason, "NEW_CAPTURE_REQUIRED"),
            _ => ("OWNER_CUT_UNAVAILABLE", reason == "TECHNICAL_RETRY" ? "RETRY_SAME_READ_KEY" : "QUERY_ORIGINAL_KEY")
        };
        return new ObjectResult(new { code, traceId = status == 404 ? "NOT_FOUND" : trace ?? code, recovery })
            { StatusCode = code == "OWNER_CUT_UNAVAILABLE" ? 503 : status };
    }
}
