using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Entity.DomainModels.Plm;
using static CP6.Core.Services.Plm.ReleaseUsePolicy;

namespace CP6.Core.Services.Plm;

public sealed partial class ReleaseUseAuthorizationService
{
    // 准入与原控制命令在同一委托锁上竞争，来源及签认资格沿用用途许可的决定点。
    internal async Task<ReleaseUseView> ReservationSource(CP6Context transaction, OperationsAccessV1 access,
        Guid dispatchId, bool admission, CancellationToken ct, bool serialize = false)
    {
        if (!ReferenceEquals(db, transaction) || !owner.Owns(db) || !baselines.Owns(db) || !fence.Owns(db))
            throw Fail("AUTHORITY_FENCE_UNAVAILABLE", 503);
        fence.RequireTransaction();
        await EngineeringBaselineSourceFenceV1.Begin(db, ct);
        if (admission || serialize) await Hold("dispatch", dispatchId, ct);
        var bytes = await SnapshotBytes(dispatchId, null, ct);
        var s = Decode(bytes);
        var reader = access.Authorities[0];
        if (s == null)
        {
            await ReadIntake(reader, access, dispatchId, null, ct);
            if (admission) throw Fail("REL_USE_AUTHORIZATION_REQUIRED", 409);
        }
        else if (admission)
        {
            var gate = await CheckCurrent(reader, access, s, new(s.AuthorizationId ?? Guid.Empty, s.Version, s.Scope), ct);
            if (!gate.Allowed) throw Fail(s.State == "RequiredFenced" ? "REL_REQUIRED_FENCED" : gate.Reason, 409);
        }
        else
        {
            Require(reader, s.Applicant);
            await Source(access, s.Scope, false, ct);
        }
        return View(s, bytes, access);
    }

    internal void RequireReservationWindow(ReleaseUseScope scope)
    {
        var now = clock.GetUtcNow();
        if (now < scope.From || now >= scope.Until) throw Fail("REL_OUTSIDE_WINDOW", 409);
    }

    internal async Task RequireReservationHead(Guid dispatchId, ReleaseUseRef signed, CancellationToken ct)
    {
        await Hold("dispatch", dispatchId, ct);
        var head = await SnapshotBytes(dispatchId, null, ct);
        if (head == null || MainOwnerOperationJournalV1.Digest(head) != signed.Digest)
            throw Fail("REL_RESERVATION_CHANGED", 412);
    }
}
