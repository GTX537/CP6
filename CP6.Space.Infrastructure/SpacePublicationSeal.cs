using System.Data.Common;
using System.Globalization;
using System.Text;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Persistence;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Space;
using CP6.Core.Services.Sys;
using CP6.Space.Application;
using CP6.Space.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace CP6.Space.Infrastructure;

public sealed partial class SpacePublicationFreezeService
{
    private static SpaceProblemException SealUnknown() => new("SPACE_PUBLICATION_UNKNOWN", 503,
        "封存结果或原件暂时无法核实，请保留原请求和原键查回。", recoveryAction: "lookup-original");
    private static SpaceProblemException SealInvalid() => new("SOURCE_FREEZE_INVALID", 400, "请核对原键、预览和封存参数。");

    private static SpaceProblemException SealProblem(OrderPriceCorrectionException error) => error.Status switch
    {
        403 or 404 => Hidden(),
        412 => Stale(),
        503 when error.Message == "SOURCE_APPROVAL_UNAVAILABLE" =>
            new(error.Message, 503, "源批准服务不可用，未封存。", recoveryAction: "retry-same-request"),
        503 => SealUnknown(),
        _ => new(error.Message, error.Status, error.Message switch
        {
            "SOURCE_APPROVAL_REQUIRED" => "缺少准确的源批准，请取得批准后再封存。",
            "SOURCE_APPROVAL_INVALID" => "批准未提交、已失效或与本次预览不符，请重新核实批准。",
            "REQUEST_CONTENT_CONFLICT" => "此原键已绑定其他请求，请按原键查回并核对。",
            "SOURCE_INTENT_CONFLICT" => "该版本已按另一发布意图封存，请核对原件。",
            "SOURCE_VERSION_FROZEN" => "该设计版已冻结。",
            "CONTENT_MUTATION_UNRESOLVED" => "仍有内容写入结果未知，请先查明原操作。",
            "SOURCE_LOCATION_VERSION_INVALID" => "位置源修订无效，请核对来源原件。",
            "SPACE_ADOPTION_TOO_LARGE" => "目标或信封超过整体上限，不能自动拆分。",
            "SPACE_SCENARIO_NOT_ELIGIBLE" => "情景版不能封存。",
            _ => "设计验证或完整来源不满足封存要求，请重新预览。"
        }, recoveryAction: error.Message == "REQUEST_CONTENT_CONFLICT" ? "lookup-original" : "restart-preview")
    };

    private static void CheckKey(string key)
    {
        if (string.IsNullOrEmpty(key) || key.Contains('\0') || key.EnumerateRunes().Count() > 80)
            throw SealInvalid();
    }

    public Task<PublicationSealResult> LookupAsync(string operationKind, string targetKey, string operationKey,
        CancellationToken ct)
    {
        const string prefix = "source-version:";
        CheckKey(operationKey);
        if (operationKind != "SOURCE_FREEZE" || targetKey == null || targetKey.Length != prefix.Length + 36 ||
            !targetKey.StartsWith(prefix, StringComparison.Ordinal) ||
            !Guid.TryParseExact(targetKey.AsSpan(prefix.Length), "D", out var id) || id == Guid.Empty) throw SealInvalid();
        return RunAsync(id, false, async (_, native, model, version) =>
            await native.LookupAsync(model.SiteId, model.Id, version.Id, operationKey, null, ct) ?? throw Hidden(),
            ct, seal: true);
    }

    public Task<PublicationOriginalView> OriginalAsync(Guid publication, CancellationToken ct) =>
        RunAsync(publication, false, (_, native, model, version) =>
            native.OriginalAsync(model.SiteId, model.Id, version.Id, publication, ct), ct, publication: true, seal: true);

    public async Task<PublicationSealResponse> SealAsync(string key, PublicationSealRequest request,
        Func<SpacePublicationInput> openPreview, CancellationToken ct)
    {
        CheckKey(key);
        // 同键回放先过当前普通读门。不能因票据过期、写权撤销或批准离线丢失已提交结果。
        var start = await RunAsync(request.VersionId, false, async (_, native, model, version) =>
        {
            var prior = await native.LookupAsync(model.SiteId, model.Id, version.Id, key, request, ct);
            if (prior == null) await native.RequireAsync(execution.ActorId, true, ct, seal: true);
            return (model.SiteId, model.Id, Prior: prior);
        }, ct, seal: true);
        if (start.Prior != null) return new(false, start.Prior);
        if (string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Length > 1000 ||
            string.IsNullOrEmpty(request.PreviewId) || request.ExpectedContentRevision < 0 ||
            request.ContextRef is not { Length: 64 } || !request.ContextRef.All(char.IsAsciiHexDigitLower) ||
            request.PreviewDigest is not { Length: 64 } || !request.PreviewDigest.All(char.IsAsciiHexDigitLower) ||
            !long.TryParse(request.ExpectedWriteGateRevision, NumberStyles.None, CultureInfo.InvariantCulture, out var gate) ||
            gate <= 0 || gate.ToString(CultureInfo.InvariantCulture) != request.ExpectedWriteGateRevision) throw SealInvalid();

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var services = scope.ServiceProvider;
                services.GetRequiredService<ITenantContext>().CurrentTenantId = execution.TenantId;
                var native = services.GetRequiredService<SpacePublicationParticipant>();
                return await native.SealAsync(execution.ActorId, start.SiteId, start.Id, key, request,
                    async token =>
                    {
                        try
                        {
                            var input = openPreview();
                            if (input.VersionId != request.VersionId || input.SiteId != start.SiteId || input.ModelId != start.Id)
                                throw Stale();
                            return await ReadMaterialAsync(services, native, input, request, token);
                        }
                        catch (SpaceProblemException problem)
                        {
                            throw new OrderPriceCorrectionException(problem.Code, problem.StatusCode, problem);
                        }
                    }, ct);
            }
            catch (OrderPriceCorrectionException e) when (e.Message == "OPERATIONS_OUTCOME_UNKNOWN")
            {
                // 外层可能已经提交。只查原键，未观察到原件也不推断失败，不再次发起写事务。
                return new(false, await RunAsync(request.VersionId, false, async (_, native, model, version) =>
                    await native.LookupAsync(model.SiteId, model.Id, version.Id, key, request, ct) ?? throw SealUnknown(),
                    ct, seal: true));
            }
            catch (OrderPriceCorrectionException e) when (e.Message == "AUTHORITY_FENCE_UNAVAILABLE" &&
                DatabaseFailureClassifier.Classify(e).SqlState is "40001" or "40P01")
            {
                // Owner 只有在回滚完成、未进入提交时才会把数据库异常包装成此错误。
                if (attempt >= 3) throw new SpaceProblemException("TECHNICAL_RETRY", 503,
                    "封存事务已回滚，请保留原键和原请求重试。", recoveryAction: "retry-same-request", retryable: true);
            }
            catch (OrderPriceCorrectionException e) { throw SealProblem(e); }
            catch (Exception e) when (e is DbException or TimeoutException or CurrentPermissionUnavailableException or JsonException
                or InvalidOperationException { Message: "SPACE_WMS_WAREHOUSE_NOT_FOUND" or "SPACE_WMS_LOCATION_CODE_UNSUPPORTED" })
            {
                throw SealUnknown();
            }
        }
    }

    private async Task<PublicationSealMaterial> ReadMaterialAsync(IServiceProvider services, SpacePublicationParticipant native,
        SpacePublicationInput input, PublicationSealRequest request, CancellationToken ct)
    {
        var core = services.GetRequiredService<CP6Context>();
        var context = services.GetRequiredService<SpaceContext>();
        if (context.CurrentTenantId != execution.TenantId || core.CurrentTenantId != execution.TenantId) throw Hidden();
        context.Database.SetDbConnection(core.Database.GetDbConnection(), contextOwnsConnection: false);
        await using var enlist = await context.Database.UseTransactionAsync(core.Database.CurrentTransaction!.GetDbTransaction(), ct);
        access.EnsureSiteAccess(input.SiteId, write: true);
        await core.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT FROM public."Space_ValidationRun" WHERE "TenantId"={execution.TenantId}
                AND "ModelVersionId"={input.VersionId} AND "ContentRevision"={request.ExpectedContentRevision}
                ORDER BY "Id" FOR SHARE
            """, ct);
        async Task<PublicationPreview> Snapshot()
        {
            var model = await context.Models.AsNoTracking().SingleOrDefaultAsync(x => x.Id == input.ModelId &&
                x.SiteId == input.SiteId && x.TenantId == execution.TenantId, ct) ?? throw Hidden();
            var version = await context.Versions.AsNoTracking().SingleOrDefaultAsync(x => x.Id == input.VersionId &&
                x.ModelId == model.Id && x.TenantId == execution.TenantId, ct) ?? throw Hidden();
            if (version.Purpose != SpaceModelVersionPurpose.Production)
                throw new SpaceProblemException("SPACE_SCENARIO_NOT_ELIGIBLE", 422, "情景版不能封存。");
            if (version.Status != SpaceVersionStatus.Ready || version.ContentRevision != request.ExpectedContentRevision)
                throw Stale();
            return await ComputeAsync(services, native, model, version, input, false, ct, context);
        }

        // 首遍取得 WMS 证据锁。末锁后在原事务、原读门内重算全量，绝不以展示页作为清单。
        var locked = await Snapshot();
        if (locked.Evidence.Unresolved) throw new OrderPriceCorrectionException("CONTENT_MUTATION_UNRESOLVED", 409);
        if (locked.Evidence.Frozen) throw new OrderPriceCorrectionException("SOURCE_VERSION_FROZEN", 409);
        if (locked.TargetState == "UNKNOWN") throw Hidden();
        if (locked.PreviewDigest != request.PreviewDigest) throw Stale();
        var final = await Snapshot();
        if (final.PreviewDigest != locked.PreviewDigest) throw Stale();
        if (final.Issues.Any(x => x.Code is "MANIFEST_TOO_LARGE" or "ENVELOPE_TOO_LARGE"))
            throw new OrderPriceCorrectionException("SPACE_ADOPTION_TOO_LARGE", 413);
        if (!final.DesignEligible || final.ValidationRunId is not { } validationId)
            throw new OrderPriceCorrectionException("SOURCE_MANIFEST_INCOMPLETE", 422);
        return new(final.Evidence, final.SourceFrontier, final.PreviewDigest, final.ModelRevision, validationId);
    }
}
