using System.Data.Common;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Wms;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Core.Services.Space;

// 内部服务入口。只有可信宿主可以装配实际接收方；正式宿主尚无独立授权源，不注册运输服务。
internal sealed class PublicationDeliveryTransport(SpacePublicationParticipant publisher,
    Func<DeliveryTicket?, SpaceTargetAdoptionService> warehouse)
{
    internal static SpaceDeliveryV1 Parts(PublicationDeliveryResult original, int size = 65536)
    {
        if (size < 1 || original.Raw.Length != original.ByteLength || original.Raw.Length is < 1 or > 2097152 ||
            Digest(original.Raw) != original.RawSha) throw SpaceAdoptionWireV1.Unproven();
        var count = 1 + (original.Raw.Length - 1) / size;
        var parts = new SpaceTransportPartV1[count];
        for (var i = 0; i < count; ++i)
        {
            var offset = i * size;
            parts[i] = new(i + 1, count, original.Raw.AsSpan(offset, Math.Min(size, original.ByteLength - offset)).ToArray());
        }
        var locator = original.ConsumerLocator;
        return new(locator.OperationId, locator.PrecheckId, locator.Alias, original.RawSha, parts);
    }

    internal Task<PublicationDeliveryResult> DispatchAsync(Guid attemptId, long expectedAttemptRevision,
        CancellationToken ct = default) => publisher.RunTransportAsync(warehouse, attemptId, expectedAttemptRevision, true, null, ct);

    internal Task<PublicationDeliveryResult> QueryOriginalAsync(Guid attemptId, long expectedAttemptRevision,
        Guid? operationId = null, CancellationToken ct = default) =>
        publisher.RunTransportAsync(warehouse, attemptId, expectedAttemptRevision, false, operationId, ct);

    internal async Task<PublicationDeliveryResult> RenewAsync(Guid attemptId, long expectedAttemptRevision,
        EngineeringSourceRefV1 decision, CancellationToken ct = default) =>
        (await publisher.SelectTransportAsync(attemptId, expectedAttemptRevision, "RENEW", decision, ct)).Current;

    internal async Task<PublicationDeliveryResult> StopAsync(Guid attemptId, long expectedAttemptRevision,
        CancellationToken ct = default) =>
        (await publisher.SelectTransportAsync(attemptId, expectedAttemptRevision, "STOP", null, ct)).Current;

}

public sealed partial class SpacePublicationParticipant
{
    internal async Task<PublicationDeliveryResult> RunTransportAsync(Func<DeliveryTicket?, SpaceTargetAdoptionService> warehouse,
        Guid attempt, long expected, bool send, Guid? operation, CancellationToken ct)
    {
        var (current, ticket) = await SelectTransportAsync(attempt, expected, send ? "CLAIM" : "QUERY", null, ct);
        if (send && ticket == null) return current;
        // 此时认领已经提交。即使进程在第一块发出前退出，也不能把认领重新当成排队。
        RequireOutsideTransaction();
        var (result, error) = await ReadTransportProofAsync(warehouse, current, ticket, send, operation, ct);
        return await ObserveTransportAsync(current, result, error, ct);
    }

    private static async Task<(SpaceDeliveryProofV1? Proof, string? Error)> ReadTransportProofAsync(
        Func<DeliveryTicket?, SpaceTargetAdoptionService> warehouse, PublicationDeliveryResult current,
        DeliveryTicket? ticket, bool send, Guid? operation, CancellationToken ct)
    {
        var delivery = PublicationDeliveryTransport.Parts(current);
        var w = current.ConsumerLocator.WarehouseId;
        SpaceDeliveryProofV1? result = null;
        string? error = null;
        try
        {
            var receiver = warehouse(ticket);
            if (send) await receiver.ReceiveAsync(w, delivery, ct);
            result = await receiver.ReadDeliveryProofAsync(w, delivery, current.WmsResult?.Plan.CanonicalId,
                current.CommandRef, operation, ct);
        }
        catch (OrderPriceCorrectionException denied)
        {
            // 运输拒绝、不可见和查无均不是 WMS 业务拒绝。保留原尝试和上次可证结果。
            error = denied.Status is 403 or 404 ? "WMS_ORIGINAL_UNAVAILABLE" : denied.Message;
        }
        catch (Exception failure) when (failure is IOException or TimeoutException or HttpRequestException or DbException
            or JsonException || failure is OperationCanceledException && !ct.IsCancellationRequested)
        {
            error = "WMS_ORIGINAL_UNAVAILABLE";
        }
        return (result, error);
    }

    private void RequireOutsideTransaction()
    {
        if (db.Database.CurrentTransaction != null || System.Transactions.Transaction.Current != null)
            throw Unavailable();
    }

    private async Task<T> TransportTransaction<T>(Func<OperationsAccessV1, CancellationToken, Task<T>> body, CancellationToken ct)
    {
        try
        {
            return await EngineeringIterationService.RetrySerialization(() =>
                owner.ExecuteAsync(OperationsOwnerV1.PhysicalSite, "query", true, async (access, t) =>
                {
                    access.RequirePhysicalSiteSourceAccess(db);
                    await RequireAsync(access.ActorId, true, t, seal: true);
                    return await body(access, t);
                }, ct), ct, maxAttempts: 3, retryDeadlock: true);
        }
        catch (OrderPriceCorrectionException error) when (ApprovalExpiredAtCommit(error))
        {
            throw new OrderPriceCorrectionException(InvalidApproval, 409, error);
        }
        catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404 ||
            error.Message == "PHYSICAL_SITE_UNAVAILABLE") { throw Hidden(); }
    }

    private async Task<(PublicationDeliveryResult Original, SpaceTargetDefinitionService.AdoptionReader Reader)>
        TransportOriginalAsync(OperationsAccessV1 access, Guid attemptId, CancellationToken ct)
    {
        var attempt = await Attempts().SingleOrDefaultAsync(a => a.Attempt == attemptId && a.Committed, ct);
        if (attempt == null) throw Hidden();
        var origin = await db.Database.SqlQuery<DeliveryOrigin>($"""
            SELECT site_id AS "Site",model_id AS "Model",version_id AS "Version" FROM cp6_space_publication_v1.seals
              WHERE tenant_id={Tenant} AND publication_id={attempt.Publication}
                AND recorded_xact IS DISTINCT FROM pg_current_xact_id_if_assigned()
            """).SingleOrDefaultAsync(ct) ?? throw Unavailable();
        await RequireDeliveryHistoryAsync(origin.Site, origin.Model, origin.Version, attempt.Publication, attempt.Target, ct);
        var original = await RecoverDeliveryAsync(origin.Site, origin.Model, origin.Version, attempt, ct);
        var reader = await targets.OpenAdoptionReader(access, original.ConsumerLocator.WarehouseId, ct);
        var p = SpaceAdoptionWireV1.Decode(PublicationDeliveryTransport.Parts(original)).Envelope.Publication;
        await reader.Definition(p.Definition, ct);
        if (attempt.State != "QUEUED") throw StaleTransport();
        return (original, reader);
    }

    internal Task<(PublicationDeliveryResult Current, DeliveryTicket? Ticket)> SelectTransportAsync(
        Guid attempt, long expected, string step, EngineeringSourceRefV1? renewal, CancellationToken ct) =>
        TransportTransaction<(PublicationDeliveryResult, DeliveryTicket?)>(async (access, t) =>
        {
            var provider = DeliveryProvider;
            var sending = step is "CLAIM" or "RENEW";
            DeliveryMaterial? material = null;
            PublicationDeliveryResult original;
            string? blocked = null;
            if (sending && provider != null)
            {
                material = await RequestMaterialAsync(access, attempt, provider, t);
                original = material.Result;
                if (original.TransportState != "QUEUED") throw StaleTransport();
                try { await RequireCurrentDeliveryAsync(material, t); }
                catch (OrderPriceCorrectionException error) when (error.Message is "SOURCE_DELIVERY_REVISION_STALE"
                    or "SOURCE_DELIVERY_PREDECESSOR_STALE" or "SOURCE_DELIVERY_LEGACY_BUSY"
                    or "SOURCE_DELIVERY_WAREHOUSE_BLOCKED" or "SOURCE_DELIVERY_WRITER_BUSY")
                {
                    blocked = error.Message;
                }
            }
            else original = (await TransportOriginalAsync(access, attempt, t)).Original;
            if (sending && access.ActorId != original.RequesterId) throw Hidden();
            await HoldDeliveryHeadAsync(original.DeliveryId, t);
            var progress = await ProgressAsync(original, t);
            var current = progress.Current;
            if (current.AttemptRevision != expected) throw StaleTransport();
            var previous = progress.Grant;
            if (step == "QUERY")
            {
                if (!current.AllowedSteps.Contains("QUERY_ORIGINAL")) throw StaleTransport();
                // 查询只使用当前读身份，不能把原请求人的发送批准传给接手人。
                return (current, null);
            }
            if (step == "STOP" && current.TransportState is "QUEUED" or "PAUSED")
                return ((await AppendTransportAsync(access, progress, "STOP", null, null, null, t)).Current, null);
            if (!sending || current.TransportState != (step == "CLAIM" ? "QUEUED" : "PAUSED"))
                throw StaleTransport();
            var grant = material == null || blocked != null ? null :
                await ReadDeliveryApprovalAsync(material.Binding, provider!, null, t);
            if (grant == null || (step == "CLAIM" ? grant != previous :
                grant.Approval.Decision != renewal ||
                await UsedDeliveryApprovalAsync(current.DeliveryId, grant.Approval.Decision.Id, t)))
            {
                if (step == "RENEW") throw new OrderPriceCorrectionException(blocked ?? InvalidApproval, 409);
                return ((await AppendTransportAsync(access, progress, "PAUSE", null, null, blocked ?? InvalidApproval, t)).Current, null);
            }
            var next = await AppendTransportAsync(access, progress, step, grant, null,
                step == "CLAIM" ? "WMS_OUTCOME_UNKNOWN" : null, t);
            access.AtCommit(async final =>
            {
                await RequireCurrentDeliveryAsync(material!, final);
                if (await ReadDeliveryApprovalAsync(material!.Binding, provider!, null, final) != grant)
                    throw new OrderPriceCorrectionException(InvalidApproval, 409);
            });
            return (next.Current, step == "RENEW" ? null :
                new DeliveryTicket(attempt, grant.Approval.Decision, grant.Fence.Generation, current.RawSha));
        }, ct);

    private Task<PublicationDeliveryResult> ObserveTransportAsync(PublicationDeliveryResult selected,
        SpaceDeliveryProofV1? result, string? error, CancellationToken ct) =>
        TransportTransaction(async (access, t) =>
        {
            var (original, _) = await TransportOriginalAsync(access, selected.AttemptId, t);
            await HoldDeliveryHeadAsync(original.DeliveryId, t);
            var progress = await ProgressAsync(original, t);
            var current = progress.Current;
            // 旧的查回请求即使较晚返回也不能覆盖已追加的观察。
            if (current.AttemptRevision != selected.AttemptRevision) return current;
            if (!current.AllowedSteps.Contains("QUERY_ORIGINAL")) throw StaleTransport();
            if (result != null && !CanObserve(current, result.Observation)) throw Unavailable();
            if (current.ErrorCode == error && (result == null ||
                result.CommandRef == current.CommandRef &&
                Encode(result.Observation).AsSpan().SequenceEqual(Encode(current.WmsResult)))) return current;
            var next = await AppendTransportAsync(access, progress, result == null ? "UNAVAILABLE" : "OBSERVE",
                null, result, error, t);
            return next.Current;
        }, ct);
}
