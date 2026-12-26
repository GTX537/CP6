using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms.Reservations;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.RmaFormalStoreV1;

namespace CP6.Core.Services.Wms.StockKernel;

// 仅内部经登记的数量 Owner 实现。登记缺失、动作或别名不符均不能回退到未登记入口。
internal interface IStockMoveOwnerV1 : IStockQuantitySourceV1
{
    IqcInspectionOwnerV1 Purchase { get; }
    LocationKindOwnerV1? LocationKinds => null;
    StockMoveSourcesV1 Sources => StockMoveSourcesV1.Unavailable;
    Task<StockMoveRegistrationV1?> RegistrationAsync(CP6Context db, OperationsAccessV1 access,
        ReturnStockPlanRefV1 intent, CancellationToken ct);
}

internal sealed record StockMoveRegistrationV1(ReturnStockPlanRefV1 Intent, StockSourceCanonicalV1 Canonical,
    StockSourceCanonicalV1 Transport, string Kind, ReturnStockScopeV1 Scope, FulfilmentRefV1 Approval,
    string Operation, string ProductionMode, StockMoveTransitV1[]? Transit = null);

internal sealed record StockMoveTransitV1(string Line, FulfilmentRefV1 Account, StockPostingPlaceAuthorityV1 Origin,
    StockPostingPlaceAuthorityV1 Destination, StockPostingOriginalV1? Dispatch, string? DispatchLine);

internal sealed record StockMoveKeyV1(Guid Tenant, Guid Environment, string Mode, Guid? Sandbox, Guid Actor,
    StockMoveRegistrationV1 Registration, string PlanDigest, string CapacityDigest, string GrantsDigest);

internal sealed record StockMovePlaceV1(Guid Warehouse, Guid Location, Guid? Parent, Guid Site);
internal sealed record StockMoveGrantV1(string Line, Guid Claim, Guid Binding, string Revision, Guid Reservation,
    FulfilmentRefV1 Request, FulfilmentRefV1 Demand, RsvGrant Grant, RsvRange[] DemandRanges,
    ReturnStockSpanV1[] Selected, FulfilmentRefV1 Approval, FulfilmentRefV1 Roster);
internal sealed record StockMoveSegmentV1(string Line, ReturnStockSpanV1 Span, StockPostingLegV1 From,
    StockPostingLegV1 To, Guid? FromSite, Guid? ToSite, ReturnStockDimensionsV1 Dimensions, ReturnStockUseV1 Use);
internal sealed record StockMoveCoverageV1(StockRestrictionKindV1 Kind, FulfilmentRefV1 CompleteSource,
    string State, FulfilmentRefV1? Restriction);
internal sealed record StockMoveReleaseV1(StockMoveSegmentV1 Segment, string ProductionMode, string Disposition,
    FulfilmentRefV1 Basis, FulfilmentRefV1 Delegation, StockMoveCoverageV1[] Restrictions);
internal sealed record StockMoveIsolationV1(StockMoveSegmentV1 Segment, FulfilmentRefV1 Restriction,
    Guid Destination, string Operation);
internal sealed record StockMoveRouteV1(StockMoveSegmentV1 Segment, StockMoveGrantV1? Grant);
internal sealed record StockMoveWarehouseV1(StockMovePlaceV1 Place, FulfilmentRefV1 Mapping,
    FulfilmentRefV1 EnabledVersion, FulfilmentRefV1 AncestorVersion, string KindPolicy, StockRefV1? Kind);

// 读锁覆盖成员及缺位。来源必须按 Keys 的顺序与自身写者争同一批门，复读阶段只能检查已持集合。
internal enum StockMovePhaseV1 { Locate, Hold, Recheck, Final }
internal sealed record StockMoveDocumentV1<T>(StockMoveKeyV1 Key, string[] Keys, T[] Members,
    DateTimeOffset From, DateTimeOffset Until, string State, FulfilmentRefV1 RevocationHead);
internal sealed record StockMoveProofV1<T>(StockMoveDocumentV1<T> Document, FulfilmentRefV1 Original,
    FulfilmentRefV1 Current, string WriterXid);
internal sealed record StockMoveReadV1<T>(StockPostingScopeV1 Scope, bool Readable, StockMoveProofV1<T> Proof);

internal interface IStockMoveSourceV1<T>
{
    string Owner { get; }
    Task<StockMoveReadV1<T>?> ReadAsync(CP6Context db, OperationsAccessV1 actor, StockMoveKeyV1 key,
        StockMovePhaseV1 phase, string[] heldKeys, StockCommittedCutV1? cut, CancellationToken ct);
}

internal sealed record StockMoveSourcesV1(IStockMoveSourceV1<StockMoveWarehouseV1>[] Warehouses,
    IStockMoveSourceV1<StockMoveRouteV1>[] Routes, IStockMoveSourceV1<StockMoveIsolationV1>[] Isolation,
    IStockMoveSourceV1<StockMoveReleaseV1>[] Release)
{
    private sealed class Deny<T> : IStockMoveSourceV1<T>
    {
        public string Owner => "UNAVAILABLE";
        public Task<StockMoveReadV1<T>?> ReadAsync(CP6Context db, OperationsAccessV1 actor, StockMoveKeyV1 key,
            StockMovePhaseV1 phase, string[] heldKeys, StockCommittedCutV1? cut, CancellationToken ct)
            => Task.FromResult<StockMoveReadV1<T>?>(null);
    }

    internal static StockMoveSourcesV1 Unavailable => new([new Deny<StockMoveWarehouseV1>()],
        [new Deny<StockMoveRouteV1>()], [new Deny<StockMoveIsolationV1>()], [new Deny<StockMoveReleaseV1>()]);
}

internal sealed class StockMoveSourceHoldV1<T>(IStockMoveSourceV1<T>[] providers)
{
    private readonly IStockMoveSourceV1<T> source = providers is [var only] && only != null &&
        !string.IsNullOrWhiteSpace(only.Owner) ? only : throw StockMoveAdmissionV1.Hidden();
    private string? stamp;
    internal StockMoveProofV1<T> Evidence { get; private set; } = null!;

    internal async Task ReadAsync(CP6Context db, OperationsAccessV1 access, StockMoveKeyV1 key,
        StockMovePhaseV1 phase, StockCommittedCutV1? cut, CancellationToken ct)
    {
        var request = phase == StockMovePhaseV1.Locate ? [] : Evidence.Document.Keys.ToArray();
        var read = await source.ReadAsync(db, access, key, phase, request, cut, ct);
        if (read is not { Readable: true, Scope: { } scope, Proof: { Document: { } body } proof } ||
            !ReferenceEquals(scope.Transaction, db.Database.CurrentTransaction) || scope.Tenant != db.CurrentTenantId ||
            scope.Tenant != key.Tenant || scope.Actor != access.ActorId || scope.Actor != key.Actor ||
            scope.Environment != key.Environment || scope.Mode != "REAL" || scope.Sandbox != null ||
            Digest(body.Key) != Digest(key) || body.Members == null || body.Members.Any(m => m == null) ||
            body.Keys is not { Length: > 0 and <= 10000 } || body.Keys.Any(string.IsNullOrWhiteSpace) ||
            !body.Keys.SequenceEqual(body.Keys.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)) ||
            !RsvRules.Ref(proof.Original) || proof.Original.Owner != source.Owner || proof.Current != proof.Original ||
            proof.Original.Digest != Digest(body) || !RsvRules.Ref(body.RevocationHead) ||
            body.RevocationHead.Owner != source.Owner || body.State != "ACTIVE" ||
            body.From == default || body.Until <= body.From ||
            !ulong.TryParse(proof.WriterXid, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var xid) || xid < 3)
            throw StockMoveAdmissionV1.Hidden();
        if (phase == StockMovePhaseV1.Locate)
        {
            stamp = Digest(proof);
            Evidence = System.Text.Json.JsonSerializer.Deserialize<StockMoveProofV1<T>>(Encode(proof), RmaFormalStoreV1.Json)!;
        }
        else if (stamp != Digest(proof) || stamp != Digest(Evidence)) throw StockProfileRegistryV1.Unproven();

        if (cut == null) return;
        // 仅快照可见还不足以排除中止或自写的事实。来源返回的是顶层写事务号。
        if (cut.ObservedAt < body.From || cut.ObservedAt >= body.Until ||
            !await db.Database.SqlQuery<bool>($"""
                SELECT {proof.WriterXid}::xid8 IS DISTINCT FROM pg_current_xact_id_if_assigned()
                    AND pg_visible_in_snapshot({proof.WriterXid}::xid8,{cut.For(db)}::pg_snapshot)
                    AND pg_xact_status({proof.WriterXid}::xid8) IS NOT DISTINCT FROM 'committed' AS "Value"
                """).SingleAsync(ct)) throw StockMoveAdmissionV1.Hidden();
    }
}
