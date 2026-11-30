using System.Data.Common;
using System.Text.Json;
using CP6.Core.Auth;
using CP6.Core.Services.Sys;
using CP6.WebApi.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace CP6.WebApi.Controllers.Fin;

// 财务旧入口和专业 Owner 共享完整事务重试。每次只重新执行业务委托，MVC 只调度一次。
internal static class FinanceMasterWriteV1
{
    // 发票服务会改写票号、金额和行；每次尝试均从绑定的原始正文开始。
    internal static T CopyDraft<T>(T draft) where T : class =>
        JsonSerializer.Deserialize<T>(JsonSerializer.SerializeToUtf8Bytes(draft))!;

    internal static async Task<IActionResult> Execute(ControllerBase controller, Func<Task<IActionResult>> write,
        bool rollbackOnFailure = true)
    {
        var http = controller.HttpContext;
        var authority = http.RequestServices.GetRequiredService<IamAdministrationV1>();
        if (!authority.IsPostgreSql) return await write();
        var permission = http.GetEndpoint()?.Metadata.GetMetadata<RequirePermissionAttribute>()?.PermissionKey;
        if (permission is null) return Failure(503, "IAM_AUTHORITY_UNAVAILABLE");
        Task<Guid> Actor(CancellationToken ct) =>
            IamAdministrationHttpV1.CurrentActor(http, http.RequestServices, ct, allowImpersonation: true);
        try
        {
            return await authority.ExecuteWithKnownAbortAsync(permission, Actor, async (current, ct) =>
            {
                var result = await write();
                if (rollbackOnFailure && result is IStatusCodeActionResult { StatusCode: >= 400 }) throw new Rejected(result);
                if (await Actor(ct) != current.UserId) throw new IamAdministrationExceptionV1(401, "REAUTH_REQUIRED");
                return result;
            }, http.RequestAborted);
        }
        catch (Rejected rejection) { return rejection.Result; }
        catch (IamAdministrationExceptionV1 e) { return Failure(e.Status, e.Message); }
        catch (Exception e) when (e is DbException or DbUpdateException or CurrentPermissionUnavailableException)
        { return Failure(503, "AUTHORITY_FENCE_UNAVAILABLE"); }

        IActionResult Failure(int status, string code) => controller.StatusCode(status, new { code = status, message = code });
    }

    private sealed class Rejected(IActionResult result) : Exception
    {
        internal IActionResult Result { get; } = result;
    }
}
