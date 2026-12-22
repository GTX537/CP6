using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Plm;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Plm.ReleaseUsePolicy;

namespace CP6.Core.Services.Plm;

public sealed partial class ReleaseUseAuthorizationService
{
    internal async Task<T> DeliveryTransaction<T>(CP6Context transaction, bool write,
        Func<OperationsAccessV1, CancellationToken, Task<T>> body, CancellationToken ct)
    {
        if (!ReferenceEquals(transaction, db)) throw Fail("AUTHORITY_FENCE_UNAVAILABLE", 503);
        try
        {
            return await EngineeringIterationService.RetrySerialization(() => Transaction(write, async (_, access) =>
            {
                await ResourceGateStoreV1.RequireNoLocalWrites(db, ["cp6_main_owner_v1.operations",
                    "cp6_main_owner_v1.technical_releases", "cp6_main_owner_v1.technical_messages"], ct);
                return await access.ReadEngineeringSources(async (reader, current) =>
                {
                    // 本路由只有工单目标。零可读范围在查询发布、版本或尝试原键前统一返回。
                    var mes = await reader.SourceAsync(OperationsOwnerV1.Mes, current);
                    if (!await mes.WorkOrders().AnyAsync(current)) throw Fail("RESOURCE_NOT_FOUND", 404);
                    return await body(reader, current);
                }, ct);
            }, ct), ct, retryDeadlock: true);
        }
        catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404)
        { throw Fail("RESOURCE_NOT_FOUND", 404); }
        catch (ScopeAuthorizationExceptionV1 error) when (error.Status is 403 or 404)
        { throw Fail("RESOURCE_NOT_FOUND", 404); }
    }

    internal async Task DeliveryWriter(OperationsAccessV1 access, string action, Guid applicant, CancellationToken ct)
    {
        var writer = await owner.AuthorityAsync(Resource, action, ct);
        Require(writer, applicant, true);
        access.Authorities.Add(writer);
    }

    // 工单只给出原签署引用。还需按同一个委托取当前许可、原工程指令与当前技术依据。
    internal async Task<ReleaseUseSnapshot> TechnicalSource(OperationsAccessV1 access, WorkOrderTechnicalScopeV1 target,
        DateTimeOffset from, DateTimeOffset until, string action, CancellationToken ct)
    {
        await Hold("dispatch", target.DispatchId, ct);
        var bytes = await SnapshotBytes(target.DispatchId, null, ct);
        var signed = Decode(bytes) ?? throw Fail("RESOURCE_NOT_FOUND", 404);
        Require(access.Authorities[0], signed.Applicant);
        await DeliveryWriter(access, action, signed.Applicant, ct);
        if (signed.State != "SIGNED") throw Fail("REL_" + signed.State.ToUpperInvariant(), 409);
        var original = signed.Scope;
        var (dispatch, digest) = await Intent(target.DispatchId, ct);
        if (target.Authorization != View(signed, bytes, access).Authorization ||
            target.DispatchDigest != digest || original.DispatchDigest != digest ||
            original.DispatchId != target.DispatchId || original.Site != target.Site || original.Purpose != target.Purpose ||
            original.Baseline != target.Baseline || original.ManifestDigest != target.ManifestDigest ||
            dispatch.Command.Purpose != target.Purpose || !dispatch.Command.TargetRefs.Any(s => Reference(s) == target.Site) ||
            Reference(dispatch.Command.Baseline) != target.Baseline || dispatch.Command.TechnicalManifestDigest != target.ManifestDigest ||
            signed.Configuration != target.Configuration || signed.Technical != target.Technical ||
            target.Technical.OutputRelations == null || !EngineeringProductValuesV1.ValidDigest(target.Technical.OutputBindingDigest))
            throw Fail("TECHNICAL_TARGET_MISMATCH", 409);
        if (from < original.From || until > original.Until || until <= from || until <= clock.GetUtcNow())
            throw Fail("TECHNICAL_WINDOW_CLOSED", 409);

        var view = await Source(access, original, true, ct);
        if (view.Original.OutputRelations is not { } output || Reference(output) != target.Technical.OutputRelations ||
            view.OutputBinding?.BodyDigest != target.Technical.OutputBindingDigest ||
            view.Original.Command.ReviewPackageDigest != signed.ReviewDigest || signed.Basis.Length == 0 ||
            RequireManufacturingScope(view.Original, original)) throw Fail("REL_TECHNICAL_BASIS_MISSING");
        await owner.RequireReleasePolicyAuthority(signed, ct);
        access.AtCommit(async last =>
        {
            await RequireReservationHead(target.DispatchId, target.Authorization, last);
            await owner.RequireReleasePolicyAuthority(signed, last);
            if (clock.GetUtcNow() >= until) throw Fail("TECHNICAL_WINDOW_CLOSED", 409);
        });
        return signed;
    }
}
