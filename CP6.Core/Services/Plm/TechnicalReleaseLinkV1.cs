using System.Globalization;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Plm;

// 工程委托原关联只指向首次正式签发。按需解析发布服务，避免工程基线和用途许可形成构造循环。
public sealed class TechnicalReleaseLinkV1(OperationsOwnerV1 owner, ScopeAuthorizationFenceV1 fence,
    Func<TechnicalReleaseDeliveryService> resolve) : IEngineeringReleaseReceiptSourceV1
{
    public string ReleaseOwner => WorkOrderTechnicalNoticeV1.SenderOwner;
    public string ReceiptOwner => "Main.Plm.TechnicalReleaseReceipt.v1";

    public async Task<EngineeringReleaseDisclosureV1?> ReadAuthorizedOriginalAsync(CP6Context transaction, Guid readerId,
        EngineeringReleaseDispatchV1 dispatch, string dispatchDigest, CancellationToken ct)
    {
        if (!owner.Owns(transaction) || !fence.Owns(transaction) || dispatch.EnvironmentId != fence.EnvironmentId ||
            transaction.CurrentTenantId != dispatch.TenantId || dispatch.Schema != "Main.Plm.EngineeringReleaseDispatch/1" ||
            EngineeringBaselineValuesV1.Hash(EngineeringBaselineValuesV1.Bytes(dispatch)) != dispatchDigest)
            throw ReleaseUsePolicy.Fail("RESOURCE_NOT_FOUND", 404);
        fence.RequireTransaction();
        // 未登记的工程请求仍可按原合同查询，不要求额外的发布权限。
        var id = dispatch.Command.OperationId;
        if (!await transaction.Database.SqlQueryRaw<bool>("""
            SELECT to_regclass('cp6_main_owner_v1.technical_dispatch_links') IS NOT NULL AS "Value"
            """).SingleAsync(ct)) return null;
        var record = await transaction.Database.SqlQuery<Link>($"""
            SELECT release_id AS "ReleaseId",revision AS "Revision"
            FROM cp6_main_owner_v1.technical_dispatch_links WHERE tenant_id={transaction.CurrentTenantId}
              AND environment_id={fence.EnvironmentId} AND dispatch_id={id}
            """).SingleOrDefaultAsync(ct);
        if (record == null) return null;
        await ResourceGateStoreV1.RequireNoLocalWrites(transaction,
            ["cp6_main_owner_v1.technical_dispatch_links", "cp6_main_owner_v1.technical_releases", "cp6_main_owner_v1.operations"], ct);
        var lease = await fence.AcquireAsync(ct);
        var reader = await owner.AuthorityAsync(ReleaseUsePolicy.Resource, "query", ct);
        if (reader.Actor.UserId != readerId) throw ReleaseUsePolicy.Fail("RESOURCE_NOT_FOUND", 404);
        ReleaseUseAuthorizationService.Require(reader);
        var access = new OperationsAccessV1(transaction, owner, reader);
        var r = await resolve().ReadLink(transaction, access, record.ReleaseId, record.Revision, ct);
        if (!r.Targets.Any(n => n.Scope.DispatchId == id && n.Scope.DispatchDigest == dispatchDigest &&
            n.Scope.EvidenceMode == dispatch.EvidenceMode)) throw ReleaseUsePolicy.Fail("TECHNICAL_TARGET_MISMATCH", 409);
        await owner.ValidateFinalAuthorityAsync(access, readerId, ct);
        await fence.ValidateAsync(lease, ct);
        var digest = MainOwnerOperationJournalV1.Digest(MainOwnerOperationJournalV1.Encode(r));
        return new(new(dispatch.EnvironmentId, dispatch.TenantId, id, dispatchDigest,
            new(ReleaseOwner, r.ReleaseId, r.Revision.ToString(CultureInfo.InvariantCulture), digest),
            new(ReceiptOwner, r.OperationId, "1", digest)), access.EngineeringQueryReadActions());
    }

    private sealed record Link(Guid ReleaseId, int Revision);
}

public sealed partial class TechnicalReleaseDeliveryService
{
    internal async Task<TechnicalReleaseRevisionV1> ReadLink(CP6Context transaction, OperationsAccessV1 access,
        Guid releaseId, int revision, CancellationToken ct)
    {
        if (!ReferenceEquals(db, transaction)) throw Missing();
        var r = await Load(access, releaseId, await Find(releaseId, revision, null, ct), ct);
        await Disclose(await access.SourceAsync(OperationsOwnerV1.Mes, ct), r, ct);
        return r;
    }
}
