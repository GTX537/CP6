using System.Data.Common;
using System.Text.Json;
using CP6.Core.Persistence;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Space;
using CP6.Core.Services.Sys;
using CP6.Space.Application;
using CP6.Space.Domain;
using Microsoft.Extensions.DependencyInjection;

namespace CP6.Space.Infrastructure;

// 共用原发布服务的会话、站点和当前读门。没有运输注册，也不把封存批准当成交付批准。
public sealed partial class SpacePublicationFreezeService
{
    private static SpaceProblemException DeliveryInvalid() => new("SOURCE_DELIVER_INVALID", 400,
        "请核对交付目标、发布摘要、上下文、适配器、原因和原编号。");
    private static SpaceProblemException DeliveryUnavailable() => new("SPACE_DELIVERY_ORIGINAL_UNAVAILABLE", 503,
        "交付原件暂时无法核实，请保留原编号和原请求，稍后按原编号查回。", recoveryAction: "lookup-original");

    private static SpaceProblemException DeliveryProblem(OrderPriceCorrectionException error) => error.Status switch
    {
        403 or 404 => Hidden(),
        503 when error.Message == "TECHNICAL_RETRY" => new(error.Message, 503,
            "本次操作已回滚，请保留原编号和原请求重试。", recoveryAction: "retry-same-request", retryable: true),
        412 when error.Message == "RECOVERY_VERSION_STALE" => new(error.Message, 412,
            "尝试修订或可办步骤已变更，请重新核对交付进度。", recoveryAction: "lookup-original"),
        409 when error.Message == "SOURCE_DELIVERY_AUTHORIZATION_INVALID" => new(error.Message, 409,
            "交付授权已失效，请重新授权后再办理。", recoveryAction: "reauthorize"),
        412 when error.Message == "SOURCE_DELIVERY_REVISION_STALE" => new(error.Message, 412,
            "正式版本或封存绑定已变更，请重新核对原封存件。", recoveryAction: "lookup-original"),
        412 when error.Message == "SOURCE_DELIVERY_PREDECESSOR_STALE" => new(error.Message, 412,
            "源前驱、目标或前检已变更，请重新核对整份交付。", recoveryAction: "lookup-original"),
        409 when error.Message == "SOURCE_DELIVERY_LEGACY_BUSY" => new(error.Message, 409,
            "旧发布仍占用该站点，请先查回并处理原发布。", recoveryAction: "lookup-original"),
        409 when error.Message == "SOURCE_DELIVERY_WRITER_BUSY" => new(error.Message, 409,
            "仓库存在重叠写入或保护代次不符，请先核对原写入。", recoveryAction: "lookup-original"),
        409 when error.Message == "SOURCE_DELIVERY_WAREHOUSE_BLOCKED" => new(error.Message, 409,
            "仓库控制暂不允许交付，请核对控制状态并保留原编号。", recoveryAction: "lookup-original"),
        412 => new(error.Message, 412, "发布摘要不符，请核对原封存件。", recoveryAction: "lookup-original"),
        409 when error.Message == "SOURCE_DELIVERY_PENDING" => new(error.Message, 409,
            "同一整份交付已排队，请查回原交付进度。", recoveryAction: "lookup-original"),
        409 => new(error.Message, 409, error.Message == "REQUEST_CONTENT_CONFLICT"
            ? "此编号已绑定其他请求，请按原编号查回。" : "该目标已按另一交付意图登记，请核对原件。",
            recoveryAction: "lookup-original"),
        _ => DeliveryUnavailable()
    };

    private Task<T> DeliveryReadAsync<T>(Guid id, bool byDeliveryId,
        Func<SpacePublicationParticipant, SpaceModel, SpaceModelVersion, Task<T>> read, CancellationToken ct,
        bool beforeDeliveryWrite = false) =>
        RunAsync(id, false, async (_, native, model, version) =>
        {
            try { return await read(native, model, version); }
            catch (OrderPriceCorrectionException error) { throw DeliveryProblem(error); }
            catch (JsonException) { throw DeliveryUnavailable(); }
        }, ct, publication: !byDeliveryId, delivery: byDeliveryId, seal: true, beforeDeliveryWrite: beforeDeliveryWrite);

    public Task<PublicationDeliveryResult> DeliveryAsync(Guid id, CancellationToken ct) =>
        DeliveryReadAsync(id, true, (native, model, version) =>
            native.DeliveryAsync(model.SiteId, model.Id, version.Id, id, ct), ct);

    public Task<PublicationDeliveryResult> LookupDeliveryAsync(string targetKey, string operationKey, CancellationToken ct)
    {
        CheckKey(operationKey, DeliveryInvalid);
        if (targetKey?.Split(':') is not ["source-delivery", var p, var t] ||
            p.Length != 36 || t.Length != 36 || !Guid.TryParseExact(p, "D", out var publication) ||
            !Guid.TryParseExact(t, "D", out var target) || publication == Guid.Empty || target == Guid.Empty)
            throw DeliveryInvalid();
        return DeliveryReadAsync(publication, false, async (native, model, version) =>
            await native.LookupDeliveryAsync(model.SiteId, model.Id, version.Id, publication, target, operationKey,
                null, ct) ?? throw Hidden(), ct);
    }

    public async Task<PublicationDeliveryResult> PrepareDeliveryAsync(Guid publication, string key,
        PublicationDeliveryRequest request, CancellationToken ct)
    {
        CheckKey(key, DeliveryInvalid);
        if (publication == Guid.Empty || request.TargetId == Guid.Empty) throw DeliveryInvalid();
        var start = await DeliveryReadAsync(publication, false, async (native, model, version) =>
        {
            var prior = await native.LookupDeliveryAsync(model.SiteId, model.Id, version.Id, publication,
                request.TargetId, key, request, ct);
            if (prior == null) await native.RequireAsync(execution.ActorId, true, ct, seal: true);
            return (model.SiteId, model.Id, Version: version.Id, Prior: prior);
        }, ct, beforeDeliveryWrite: true);
        if (start.Prior != null) return start.Prior;
        if (request.ExpectedPublicationDigest is not { Length: 64 } ||
            !request.ExpectedPublicationDigest.All(char.IsAsciiHexDigitLower) ||
            string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Length > 1000 ||
            string.IsNullOrWhiteSpace(request.ContextRef) || request.ContextRef.Length > 160 ||
            string.IsNullOrWhiteSpace(request.AdapterRef) || request.AdapterRef.Length > 160) throw DeliveryInvalid();
        access.EnsureSiteAccess(start.SiteId, write: true);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var services = scope.ServiceProvider;
                services.GetRequiredService<ITenantContext>().CurrentTenantId = execution.TenantId;
                return await services.GetRequiredService<SpacePublicationParticipant>().PrepareDeliveryAsync(
                    execution.ActorId, start.SiteId, start.Id, start.Version, publication, key, request, ct);
            }
            catch (OrderPriceCorrectionException error) when (error.Message == "OPERATIONS_OUTCOME_UNKNOWN")
            {
                // 可能已经提交。保留原请求核对，未观察到原件也不发起第二笔写事务。
                return await DeliveryReadAsync(publication, false, async (native, model, version) =>
                    await native.LookupDeliveryAsync(model.SiteId, model.Id, version.Id, publication,
                        request.TargetId, key, request, ct) ?? throw DeliveryUnavailable(), ct);
            }
            catch (OrderPriceCorrectionException error) when (error.Message == "AUTHORITY_FENCE_UNAVAILABLE" &&
                DatabaseFailureClassifier.Classify(error).SqlState is "40001" or "40P01")
            {
                if (attempt >= 3) throw new SpaceProblemException("TECHNICAL_RETRY", 503,
                    "本次登记已回滚，请保留原编号和原请求重试。", recoveryAction: "retry-same-request", retryable: true);
            }
            catch (OrderPriceCorrectionException error) { throw DeliveryProblem(error); }
            catch (Exception error) when (error is DbException or TimeoutException or CurrentPermissionUnavailableException
                or JsonException) { throw DeliveryUnavailable(); }
        }
    }
}
