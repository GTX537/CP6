using System.Data.Common;
using System.Globalization;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Wms;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;
using static CP6.Core.Services.Wms.SpaceAdoptionWireV1;

namespace CP6.Core.Services.Space;

// 交付批准绑定稳定意图。原批准号、撤销代次与本次所选尝试分列，不进入信封或原槽的业务摘要。
internal sealed record DeliveryApprovalBinding(Guid TenantId, Guid EnvironmentId, Guid? SandboxId,
    Guid RequesterId, Guid SenderId, string ContextRef, string AdapterRef, Guid SiteId, Guid PublicationId,
    Guid BindingId, PublicationDecisionRef Freeze, string PublicationDigest, PublicationPredecessor Predecessor,
    string IntentDigest, string RawSha, int ByteLength, PublicationConsumerLocator Consumer,
    string SnapshotDigest, string ManifestDigest, string MemberManifestDigest, string SemanticDigest);
internal sealed record DeliveryApprovalBody(string Issuer, string Audience, DeliveryApprovalBinding Binding,
    long Generation, DateTimeOffset ValidFrom, DateTimeOffset ExpiresAt);
internal sealed record DeliveryApproval(EngineeringSourceRefV1 Decision, DeliveryApprovalBody Body);
internal sealed record DeliveryFence(EngineeringSourceRefV1 Decision, long Generation, bool Revoked,
    Guid RequesterId, Guid SenderId, Guid ReceiverId, string Capability, bool ProtectionAvailable, DateTimeOffset ExpiresAt);
internal sealed record DeliveryAuthorization(DeliveryApproval Approval, DeliveryFence Fence,
    string IssuedXact, string FenceXact);
internal sealed record DeliveryTicket(Guid AttemptId, EngineeringSourceRefV1 Decision, long Generation, string RawSha);
internal sealed record DeliveryGuard(SpaceGuardRequestV1 Request, SpaceGuardResponseV1 Response,
    string RecordedXact, bool Active, string? CurrentEpoch, string? CurrentControlRevision);

// 仅可信宿主提供实际发送身份和沙箱。按租户、上下文、适配器解析唯一已提交决定，持有撤销和保护
// 围栏至外层提交，同根重复读取须复用事务锁，保存点回退须重新获取。锁内不得联网或自行提交。
internal interface IPublicationDeliveryOwner
{
    Guid SenderId { get; }
    Guid? SandboxId { get; }
    Task HoldAsync(DeliveryAuthorizationReader reader, CancellationToken ct);
    Task<DeliveryGuard?> HoldOutcomeAsync(DbTransaction transaction, Guid tenant, Guid executionId,
        Guid? actionId, CancellationToken ct);
    Task<SpaceGuardResponseV1?> DispatchAsync(SpaceGuardRequestV1 request, CancellationToken ct);
}

public sealed partial class SpacePublicationParticipant
{
    private DbTransaction DeliveryTransaction => db.Database.CurrentTransaction?.GetDbTransaction() ?? throw Unproven();

    // 只提供待核的准确范围，不能据此获得交付资格。
    internal async Task<DeliveryApprovalBinding> DeliveryBindingOwnedAsync(OperationsAccessV1 access, Guid attemptId,
        IPublicationDeliveryOwner provider, CancellationToken ct) =>
        (await RequestMaterialAsync(access, attemptId, provider, ct)).Binding;

    private async Task<DeliveryMaterial> RequestMaterialAsync(OperationsAccessV1 access, Guid attemptId,
        IPublicationDeliveryOwner provider, CancellationToken ct)
    {
        access.RequirePhysicalSiteSourceAccess(db);
        if (!access.HoldsWriteFence) throw Unproven();
        await RequireAsync(access.ActorId, true, ct, seal: true);
        var material = await DeliveryMaterialAsync(attemptId, provider, true, ct);
        if (access.ActorId != material.Binding.RequesterId) throw Hidden();
        return material;
    }

    internal async Task<DeliveryTicket> HoldDeliveryOwnedAsync(OperationsAccessV1 access, Guid attemptId,
        IPublicationDeliveryOwner provider, CancellationToken ct)
    {
        var material = await RequestMaterialAsync(access, attemptId, provider, ct);
        await RequireCurrentDeliveryAsync(material, ct);
        var grant = await RequireDeliveryApprovalAsync(material.Binding, provider, null, ct);
        access.AtCommit(async final =>
        {
            await RequireAsync(access.ActorId, true, final, seal: true);
            await RequireCurrentDeliveryAsync(material, final);
            if (await RequireDeliveryApprovalAsync(material.Binding, provider, null, final) != grant)
                throw Unproven();
        });
        return new(attemptId, grant.Approval.Decision, grant.Fence.Generation, material.Result.RawSha);
    }

    private async Task<DeliveryAuthorization> RequireDeliveryApprovalAsync(DeliveryApprovalBinding expected,
        IPublicationDeliveryOwner provider, Guid? receiver, CancellationToken ct) =>
        await ReadDeliveryApprovalAsync(expected, provider, receiver, ct) ?? throw Unproven();

    private async Task<DeliveryAuthorization?> ReadDeliveryApprovalAsync(DeliveryApprovalBinding expected,
        IPublicationDeliveryOwner provider, Guid? receiver, CancellationToken ct)
    {
        var reader = new DeliveryAuthorizationReader(DeliveryTransaction, Tenant, expected.ContextRef, expected.AdapterRef);
        await provider.HoldAsync(reader, ct);
        var grant = reader.Original;
        if (grant?.Approval is not { Body: { } body, Decision: { } decision } ||
            grant.Fence is not { Revoked: false, ProtectionAvailable: true } fence ||
            body.Issuer != SourceOwner || body.Audience != "SOURCE_DELIVER" || body.Binding != expected ||
            !Ref(decision, SourceOwner) || decision.Id == expected.Freeze.Id || decision.Digest != Digest(Encode(body)) ||
            fence.Decision != decision || body.Generation <= 0 || fence.Generation != body.Generation ||
            provider.SandboxId != expected.SandboxId || provider.SenderId != expected.SenderId ||
            fence.RequesterId != expected.RequesterId || fence.SenderId != expected.SenderId ||
            fence.ReceiverId == Guid.Empty || receiver != null && fence.ReceiverId != receiver ||
            fence.Capability != SpaceBinAdoptionParticipantV1.Capability ||
            !await CommittedAsync(grant.IssuedXact, ct) || !await CommittedAsync(grant.FenceXact, ct))
            return null;
        // 所有可能等待的锁之后，对两份有效窗取同一个数据库时点。
        var now = await DeliveryClockAsync(ct);
        if (body.ValidFrom == default || body.ValidFrom > now || body.ExpiresAt <= now || fence.ExpiresAt <= now)
            return null;
        return grant;
    }

    private Task<DateTimeOffset> DeliveryClockAsync(CancellationToken ct) =>
        db.Database.SqlQueryRaw<DateTimeOffset>("""SELECT clock_timestamp() AS "Value" """).SingleAsync(ct);

    private async Task<bool> CommittedAsync(string xid, CancellationToken ct)
    {
        if (!ulong.TryParse(xid, NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number < 3 ||
            number.ToString(CultureInfo.InvariantCulture) != xid) return false;
        return await db.Database.SqlQuery<bool>($"""
            SELECT CASE WHEN x = pg_current_xact_id() OR x >= pg_snapshot_xmax(pg_current_snapshot()) THEN false
                ELSE coalesce(pg_xact_status(x)='committed' AND pg_visible_in_snapshot(x,pg_current_snapshot()),false)
                END AS "Value" FROM (SELECT CAST({xid} AS xid8) AS x) proof
            """).SingleAsync(ct);
    }

    internal async Task<IReadOnlyDictionary<Guid, SpaceBoundRevisionV1>> DeliveryRevisionsOwnedAsync(
        OperationsAccessV1 access, IPublicationDeliveryOwner provider, DeliveryTicket ticket,
        SpaceDeliveryV1 delivery, SpaceTargetPrecheckV1 cut, CancellationToken ct)
    {
        access.RequireLocationTransaction(db, write: true);
        var material = await DeliveryMaterialAsync(ticket.AttemptId, provider, false, ct);
        var locator = material.Result.ConsumerLocator;
        var manifest = material.Manifest;
        if (ticket.RawSha != delivery.RawDigest || ticket.RawSha != material.Result.RawSha ||
            locator != new PublicationConsumerLocator(cut.WarehouseId, delivery.OperationId, delivery.PrecheckId, delivery.Alias) ||
            !Encode(manifest.Cut).AsSpan().SequenceEqual(Encode(cut))) throw Unproven();
        var reader = await targets.OpenAdoptionReader(access, cut.WarehouseId, ct);
        var prior = await PredecessorAsync(reader, manifest.Definition, ct);
        if (!Encode(prior).AsSpan().SequenceEqual(Encode(manifest.Base))) throw Unproven();
        var previous = prior?.Items.ToDictionary(x => x.SourceId);
        return manifest.Bindings.ToDictionary(b => b.LogicalId, b => new SpaceBoundRevisionV1(
            b.LegacyPublishVersion, b.Original.Item.SourceLocationRevision!, b.NativeEtag, previous?.GetValueOrDefault(b.LogicalId)));
    }

    internal async Task<SpacePublicationAuthorityV1?> DeliveryCurrentOwnedAsync(OperationsAccessV1 access,
        IPublicationDeliveryOwner provider, DeliveryTicket ticket, Guid tenant, Guid actor, string rawDigest, CancellationToken ct)
    {
        access.RequireLocationTransaction(db, write: true);
        if (tenant != Tenant || actor != access.ActorId || rawDigest != ticket.RawSha) throw Unproven();
        var material = await DeliveryMaterialAsync(ticket.AttemptId, provider, false, ct);
        if (rawDigest != material.Result.RawSha) throw Unproven();
        var grant = await RequireDeliveryApprovalAsync(material.Binding, provider, actor, ct);
        if (grant.Approval.Decision != ticket.Decision || grant.Fence.Generation != ticket.Generation) throw Unproven();
        var p = material.Publication;
        var until = grant.Approval.Body.ExpiresAt;
        return new(Tenant, actor, SpaceAdoptionWireV1.Owner, p.Site, p.Definition, p.Approval, p.Partition, rawDigest,
            until < grant.Fence.ExpiresAt ? until : grant.Fence.ExpiresAt);
    }

    internal async Task<bool> DeliveryGuardOwnedAsync(OperationsAccessV1 access, IPublicationDeliveryOwner provider,
        Guid tenant, Guid execution, string candidate, string scopeDigest, EngineeringSourceRefV1 guard, CancellationToken ct)
    {
        access.RequireLocationTransaction(db, write: true);
        if (tenant != Tenant || execution == Guid.Empty || !Hash(candidate) || !Hash(scopeDigest) || !Ref(guard, SourceOwner))
            return false;
        var row = await provider.HoldOutcomeAsync(DeliveryTransaction, Tenant, execution, null, ct);
        if (row is not { Active: true, Request.Action.Kind: "PREPARE", Response.Outcome.State: "PROTECTED" } ||
            row.Request.TenantId != Tenant || row.Request.Binding.Prepare.ExecutionIntentId != execution ||
            row.Request.Binding.Prepare.CandidateDigest != candidate || row.Request.Binding.Prepare.Target.ScopeDigest != scopeDigest)
            return false;
        var outcome = row.Response.Outcome;
        return outcome.ExecutionIntentId == execution && outcome.Owner == SourceOwner && outcome.CandidateDigest == candidate &&
            outcome.ScopeDigest == scopeDigest && outcome.Coverage == "COMPLETE" && outcome.PendingApplications == 0 &&
            Text(outcome.GuardEpoch) && outcome.GuardEpoch == row.CurrentEpoch &&
            Text(outcome.ControlRevision) && outcome.ControlRevision == row.CurrentControlRevision &&
            outcome.ActionDigest == Digest(System.Text.Encoding.UTF8.GetBytes(row.Request.Action.Payload)) &&
            outcome.ActionKey == row.Request.Action.Id && outcome.PrepareRequestKey == row.Request.Binding.Prepare.RequestKey &&
            outcome.PrepareRequestDigest == row.Request.Binding.PrepareDigest &&
            outcome.Receipt == new ExecutionIntentStoreV1.Evidence(guard.Owner, guard.Id, guard.Version, guard.Digest) &&
            await CommittedAsync(row.RecordedXact, ct) && row.Response.ExpiresAt > await DeliveryClockAsync(ct);
    }

    internal async Task<bool> DeliveryOutcomeOwnedAsync(OperationsAccessV1 access, IPublicationDeliveryOwner provider,
        SpaceGuardRequestV1 request, SpaceGuardResponseV1 response, CancellationToken ct)
    {
        access.RequireLocationTransaction(db, write: true);
        if (request.TenantId != Tenant) return false;
        var row = await provider.HoldOutcomeAsync(DeliveryTransaction, Tenant, request.Binding.Prepare.ExecutionIntentId,
            request.Action.Id, ct);
        return row != null && Encode(row.Request).AsSpan().SequenceEqual(Encode(request)) &&
            Encode(row.Response).AsSpan().SequenceEqual(Encode(response)) && await CommittedAsync(row.RecordedXact, ct) &&
            row.Response.ExpiresAt > await DeliveryClockAsync(ct);
    }

    internal Task<SpaceGuardResponseV1?> DispatchGuardAsync(IPublicationDeliveryOwner provider,
        SpaceGuardRequestV1 request, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction != null || System.Transactions.Transaction.Current != null ||
            request.TenantId != Tenant) throw Unproven();
        return provider.DispatchAsync(request, ct);
    }
}

// 未注册真实提供方，正式宿主没有可用的交付源。仓库只接收可信适配持有的原决定定位。
internal sealed class PublicationAdoptionSource(SpacePublicationParticipant publisher, IPublicationDeliveryOwner provider,
    DeliveryTicket ticket) : IBoundSpaceAdoptionSourceV1
{
    public Guid? SandboxId => provider.SandboxId;
    public Task<IReadOnlyDictionary<Guid, SpaceBoundRevisionV1>> RevisionsOwnedAsync(OperationsAccessV1 access,
        SpaceDeliveryV1 delivery, SpaceTargetPrecheckV1 cut, CancellationToken ct) =>
        publisher.DeliveryRevisionsOwnedAsync(access, provider, ticket, delivery, cut, ct);
    public Task<SpacePublicationAuthorityV1?> CurrentOwnedAsync(OperationsAccessV1 access, Guid tenant, Guid actor,
        string rawDigest, CancellationToken ct) =>
        publisher.DeliveryCurrentOwnedAsync(access, provider, ticket, tenant, actor, rawDigest, ct);
    public Task<bool> GuardCurrentOwnedAsync(OperationsAccessV1 access, Guid tenant, Guid executionId,
        string candidateDigest, string scopeDigest, EngineeringSourceRefV1 guard, CancellationToken ct) =>
        publisher.DeliveryGuardOwnedAsync(access, provider, tenant, executionId, candidateDigest, scopeDigest, guard, ct);
    public Task<bool> MatchesOutcomeOwnedAsync(OperationsAccessV1 access, SpaceGuardRequestV1 request,
        SpaceGuardResponseV1 response, CancellationToken ct) =>
        publisher.DeliveryOutcomeOwnedAsync(access, provider, request, response, ct);
    public Task<SpaceGuardResponseV1?> DispatchAsync(SpaceGuardRequestV1 request, CancellationToken ct) =>
        publisher.DispatchGuardAsync(provider, request, ct);
}
