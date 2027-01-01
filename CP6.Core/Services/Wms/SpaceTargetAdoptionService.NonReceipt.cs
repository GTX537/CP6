using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Space;
using Microsoft.EntityFrameworkCore;
using Reader = CP6.Core.Services.Wms.SpaceTargetDefinitionService.AdoptionReader;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;
using static CP6.Core.Services.Wms.SpaceAdoptionWireV1;
using static CP6.Core.Services.Wms.SpaceTargetDefinitionService;

namespace CP6.Core.Services.Wms;

public sealed partial class SpaceTargetAdoptionService
{
    private SpaceNonReceiptStoreV1 Certificates => new(db);
    // 只读已提交的封存、认领和原日志，没有发送或替代批准能力。
    private SpacePublicationParticipant Archive => new(db, owner, targets, scope, new UnavailablePublicationApprovalSource());

    private async Task RequireOpenDelivery(Guid warehouse, Guid consumer, string slot, CancellationToken ct)
    {
        if (await Certificates.Blocks(warehouse, consumer, slot, ct))
            throw new OrderPriceCorrectionException("SPACE_DELIVERY_GENERATION_CLOSED", 409);
    }

    public Task<SpaceNonReceiptViewV1> CertifyAsync(Guid warehouse, SpaceNonReceiptCommandV1 command,
        CancellationToken ct = default) => CheckOrCertify(warehouse, command, true, ct);

    public Task<SpaceNonReceiptViewV1> ResolveNonReceiptAsync(Guid warehouse, SpaceNonReceiptCommandV1 command,
        CancellationToken ct = default) => CheckOrCertify(warehouse, command, false, ct);

    public Task<SpaceNonReceiptViewV1> NonReceiptAsync(Guid warehouse, Guid operation, CancellationToken ct = default) =>
        Run(warehouse, false, async (access, reader, t) =>
        {
            var original = await Certificates.ReadCommitted(warehouse, operation, t) ?? throw Hidden();
            return await VerifyCertificate(access, reader, original, t);
        }, ct);

    private Task<SpaceNonReceiptViewV1> CheckOrCertify(Guid warehouse, SpaceNonReceiptCommandV1 command,
        bool issue, CancellationToken ct) =>
        Run(warehouse, issue, async (access, reader, t) =>
        {
            if (command == null || command.OperationId == Guid.Empty || command.DeliveryId == Guid.Empty ||
                command.AttemptId == Guid.Empty || command.ConsumerOperationId == Guid.Empty ||
                command.OperationId == command.ConsumerOperationId || command.PrecheckId == Guid.Empty ||
                !Text(command.Alias, 160) || !Hash(command.RawSha) || command.ByteLength is < 1 or > 2097152)
                throw Invalid();

            await new SpaceTargetDefinitionStoreV1(db).Hold(t);
            var original = await Certificates.ReadCommitted(warehouse, command.OperationId, t);
            if (original != null)
            {
                var view = await VerifyCertificate(access, reader, original, t);
                if (original.Proof.Command != command) throw Conflict();
                return view;
            }
            await Authorize(access, warehouse, "space-certify-missing", t);
            await Certificates.RequireUnusedOperation(warehouse, command.OperationId, t);
            var archive = Archive;
            await archive.RequireAsync(access.ActorId, false, t);
            var claim = await archive.ReadClaimOwnedAsync(access, warehouse, command, t);
            var proof = await BindClaim(reader, warehouse, command, claim, access.ActorId, t);
            var receipt = await PriorReceipt(reader, proof, claim, t);
            if (receipt != null) return receipt;
            await RequireOpenDelivery(warehouse, command.ConsumerOperationId, proof.Slot, t);
            if (!await reader.Current(claim.Cut, t))
                return new SpaceNonReceiptViewV1("REJECTED_BEFORE_REGISTRATION", false, Reason: "STALE_PREDECESSOR");
            // 核对不持有写围栏，不据此宣称下一次提交必定被接受。
            if (!issue) return new SpaceNonReceiptViewV1("NOT_REGISTERED", false);
            await Certificates.Append(access, proof, claim.Delivery.Raw, t);
            access.AtCommit(final => archive.RequireAsync(access.ActorId, false, final));
            return new SpaceNonReceiptViewV1("CERTIFIED", true, proof);
        }, ct);

    private async Task<SpaceNonReceiptProofV1> BindClaim(Reader reader, Guid warehouse, SpaceNonReceiptCommandV1 command,
        PublicationClaimV1 claim, Guid issuer, CancellationToken ct)
    {
        var p = claim.Envelope.Publication;
        var definition = await reader.Definition(p.Definition, ct);
        var cut = await new SpaceTargetDefinitionStoreV1(db).Precheck(command.PrecheckId, null, ct) ?? throw Unproven();
        var log = await Journal.ReadCommitted(DefinitionOwner, command.PrecheckId, ct);
        var target = definition.TargetId;
        var input = new SpaceTargetPrecheckCommandV1(command.PrecheckId, p.Definition, "ADOPT", definition.MemberIds);
        if (cut is not { State: "READY", Action: "ADOPT" } || !Hash(cut.CutDigest) ||
            cut.OperationId != command.PrecheckId || cut.WarehouseId != warehouse || cut.TargetId != target ||
            cut.Definition != p.Definition || definition.Site != p.Site || p.TenantId != Tenant ||
            !definition.MemberIds.SequenceEqual(p.Members.Order()) ||
            !definition.MemberIds.SequenceEqual(cut.Members.Select(m => m.SourceLocationId).Order()) ||
            !Encode(definition).AsSpan().SequenceEqual(Encode(claim.Definition)) ||
            !Encode(cut).AsSpan().SequenceEqual(Encode(claim.Cut)) ||
            log is not { State: "COMMITTED", Contract: "WMS-SPACE-TARGET/1" } || !log.Objects.SequenceEqual([target]) ||
            !Matches(log, Encode(new { warehouse, target, input })) ||
            !log.Result.AsSpan().SequenceEqual(Encode(new SpaceTargetOperationV1(command.PrecheckId, null, cut))))
            throw Unproven();
        return new(SpaceNonReceiptStoreV1.Version, Tenant, scope.EnvironmentId, claim.SandboxId, warehouse,
            command, claim.ClaimId, claim.Revision, claim.Generation, claim.Authorization, claim.EventDigest,
            p.Site, p.Definition, claim.Envelope.MemberManifestDigest, cut.CutDigest!, claim.Delivery.SemanticDigest,
            Slot(p), issuer);
    }

    private async Task<SpaceNonReceiptViewV1?> PriorReceipt(Reader reader, SpaceNonReceiptProofV1 proof,
        PublicationClaimV1 claim, CancellationToken ct)
    {
        var c = proof.Command;
        var stored = await Store.Delivery(c.ConsumerOperationId, ct);
        var intake = await Store.BySlot(proof.Slot, ct);
        const string receiveOwner = "Main.Wms.SpaceAdoption.Receive.v1";
        if (stored == null)
        {
            if (intake != null || claim.Delivery.TransportState != "UNKNOWN" ||
                await Journal.Read(receiveOwner, c.ConsumerOperationId, ct) != null ||
                await db.Database.SqlQuery<bool>($"""
                    SELECT EXISTS(SELECT FROM cp6_wms_adoption_v1.intakes
                      WHERE tenant_id={Tenant} AND slot={proof.Slot}
                      UNION ALL SELECT FROM cp6_wms_adoption_v1.deliveries
                      WHERE tenant_id={Tenant} AND operation_id={c.ConsumerOperationId}) AS "Value"
                    """).SingleAsync(ct)) throw Unproven();
            return null;
        }
        var item = await Disclose(reader, proof.WarehouseId, stored.Id, ct);
        var log = await Journal.ReadCommitted(receiveOwner, c.ConsumerOperationId, ct);
        var plan = item.Plan;
        if (intake?.Plan.CanonicalId != stored.Id || stored.Check != c.PrecheckId || stored.Alias != c.Alias ||
            !stored.Raw.AsSpan().SequenceEqual(claim.Delivery.Raw) || plan.SemanticDigest != proof.SemanticDigest ||
            log is not { State: "COMMITTED", Contract: "SPACE-DELIVERY/1" } || !Matches(log, stored.Raw) ||
            !log.Objects.SequenceEqual([stored.Id]) || !log.Result.AsSpan().SequenceEqual(
                Encode(new { plan.CanonicalId, plan.SemanticDigest, state = "RECEIVED" }))) throw Unproven();
        // 只提供原仓库入口定位。采用与否仍由原决定及执行意图的读口确认。
        return new("RECEIVED", false, CanonicalId: stored.Id);
    }

    private async Task<SpaceNonReceiptViewV1> VerifyCertificate(OperationsAccessV1 access, Reader reader,
        SpaceNonReceiptStoreV1.OriginalProof original, CancellationToken ct)
    {
        var p = original.Proof;
        if (p.EnvironmentId != scope.EnvironmentId) throw Hidden();
        await reader.Definition(p.Definition, ct);
        try
        {
            var claim = await Archive.ReadClaimOwnedAsync(access, p.WarehouseId, p.Command, ct);
            if (await BindClaim(reader, p.WarehouseId, p.Command, claim, p.IssuerId, ct) == p &&
                original.Raw.AsSpan().SequenceEqual(claim.Delivery.Raw) &&
                await PriorReceipt(reader, p, claim, ct) == null && await reader.Current(claim.Cut, ct))
                return new("CERTIFIED", true, p);
        }
        catch (OrderPriceCorrectionException e) when (e.Message is "RESOURCE_NOT_FOUND" or "SPACE_PUBLICATION_UNKNOWN" or
            "SPACE_DELIVERY_ORIGINAL_UNAVAILABLE" or "SPACE_ADOPTION_UNPROVEN" or "SPACE_ADOPTION_CONFLICT")
        {
            // 历史原件已过仓库披露门。源档缺失、变化或新收件不能使旧证明重新有效。
        }
        return new("HISTORICAL", false, p);
    }
}
