using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Space;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;
using CP6.Space.Application;
using Microsoft.Extensions.DependencyInjection;

namespace CP6.Space.Infrastructure;

public sealed partial class SpacePublicationFreezeService
{
    private static SpaceProblemException InvalidResume() => new("SOURCE_DELIVERY_RESUME_INVALID", 400,
        "请核对原交付编号、尝试、修订、步骤、上下文和原因。");

    public Task<PublicationDeliveryProgress> DeliveryProgressAsync(Guid delivery, CancellationToken ct) =>
        DeliveryReadAsync(delivery, true, (native, model, version) =>
        {
            var writable = true;
            try { access.EnsureSiteAccess(model.SiteId, write: true); }
            catch (SpaceProblemException denied) when (denied.StatusCode is 403 or 404) { writable = false; }
            return native.DeliveryProgressAsync(execution.ActorId, model.SiteId, model.Id, version.Id, delivery, writable, ct);
        }, ct);

    private static bool KnownStep(string step) => step is "QUERY_ORIGINAL" or "REDISPATCH_SAME_CONTENT";

    public Task<PublicationResumeResult> LookupResumeAsync(string targetKey, string key, CancellationToken ct)
    {
        CheckKey(key, InvalidResume);
        if (targetKey?.Split(':') is not ["source-resume", var d, var step] || !KnownStep(step) ||
            d.Length != 36 || !Guid.TryParseExact(d, "D", out var delivery) || delivery == Guid.Empty) throw InvalidResume();
        return DeliveryReadAsync(delivery, true, async (native, model, version) =>
            await native.LookupResumeAsync(model.SiteId, model.Id, version.Id, delivery, step, key, null, ct)
                ?? throw Hidden(), ct);
    }

    public async Task<PublicationResumeResult> ResumeDeliveryAsync(Guid delivery, string key,
        PublicationResumeRequest request, CancellationToken ct)
    {
        CheckKey(key, InvalidResume);
        if (delivery == Guid.Empty || request.AttemptId == Guid.Empty || !KnownStep(request.Step) ||
            !long.TryParse(request.ExpectedAttemptRevision, NumberStyles.None, CultureInfo.InvariantCulture, out var revision) ||
            revision < 1 || request.ExpectedAttemptRevision != revision.ToString(CultureInfo.InvariantCulture) ||
            string.IsNullOrWhiteSpace(request.ContextRef) || request.ContextRef.Length > 160 ||
            string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Length > 1000) throw InvalidResume();

        Task<PublicationResumeResult?> Read(bool writing) => DeliveryReadAsync(delivery, true, async (native, model, version) =>
        {
            var prior = await native.LookupResumeAsync(model.SiteId, model.Id, version.Id, delivery, request.Step, key, request, ct);
            if (prior == null && writing)
            {
                await native.RequireAsync(execution.ActorId, true, ct, seal: true);
                access.EnsureSiteAccess(model.SiteId, write: true);
            }
            return prior;
        }, ct, beforeDeliveryWrite: writing);
        var found = await Read(true);
        if (found != null) return found;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var services = scope.ServiceProvider;
            services.GetRequiredService<ITenantContext>().CurrentTenantId = execution.TenantId;
            return await services.GetRequiredService<SpacePublicationParticipant>().ResumeDeliveryAsync(execution.ActorId,
                delivery, key, request, services.GetRequiredService<SpaceTargetAdoptionService>(), ct);
        }
        catch (OrderPriceCorrectionException error) when (error.Message == "OPERATIONS_OUTCOME_UNKNOWN")
        {
            return await Read(false) ?? throw DeliveryUnavailable();
        }
        catch (OrderPriceCorrectionException error) { throw DeliveryProblem(error); }
        catch (Exception error) when (error is DbException or TimeoutException or CurrentPermissionUnavailableException
            or JsonException) { throw DeliveryUnavailable(); }
    }
}
