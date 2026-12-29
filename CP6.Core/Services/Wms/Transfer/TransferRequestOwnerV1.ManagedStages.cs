using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.Transfer.TransferEnvironmentStoreV1;
using Store = CP6.Core.Services.Wms.Transfer.TransferRequestStoreV1;

namespace CP6.Core.Services.Wms.Transfer;

public sealed partial class TransferRequestOwnerV1
{
    private static TransferManagedViewV1 SealManaged(TransferManagedViewV1 v)
    {
        decimal Sum(string state) => v.Stages.Where(s => s.State == state).SelectMany(s => s.Lines).Sum(p => N(p.Selection.Quantity));
        var tag = Store.Digest(new { v.Id, v.Deployment, v.Revision, v.State, v.ContentDigest, v.Approval, v.Stages });
        return v with { Etag = $"\"{tag}\"", Allocated = Q(Sum("ALLOCATED")), Completed = Q(Sum("COMPLETED")), Unknown = Q(Sum("UNKNOWN")) };
    }

    private async Task<TransferManagedStageV1> AllocateManaged(OperationsAccessV1 a, TransferManagedStoreV1 store,
        TransferManagedViewV1 v, TransferStageSelectionV1[] selections, CancellationToken ct)
    {
        var byId = v.Lines.ToDictionary(l => l.Request.Id);
        var occupied = v.Stages.Where(TransferManagedStoreV1.Counts).SelectMany(s => s.Lines).ToList();
        var other = await store.Occupied(v.Id, v.Lines.Select(l => l.Route.Origin.RootId).Distinct().ToArray(), ct);
        var pieces = new List<TransferManagedPieceV1>();
        foreach (var selection in selections)
        {
            if (!byId.TryGetValue(selection.RequestLineId, out var line) || selection.StockId != line.Route.StockId
                || selection.RequestFrom == null || !Quantity.IsMatch(selection.RequestFrom))
                throw Error("TRANSFER_STAGE_INPUT_INVALID", 400);
            var from = N(selection.RequestFrom);
            var to = from + N(Amount(selection.Quantity));
            var root = line.Route.Origin.RootId;
            var rootFrom = N(line.Route.RootFrom) + from;
            var rootTo = N(line.Route.RootFrom) + to;
            var demand = N(line.Route.DemandFrom);
            if (to > N(line.Request.BaseQuantity) || occupied.Any(p => p.Selection.RequestLineId == selection.RequestLineId
                && N(p.Selection.RequestFrom) < to && from < N(p.RequestTo))
                || occupied.Concat(other).Any(p => p.RootId == root && N(p.RootFrom) < rootTo && rootFrom < N(p.RootTo)))
                throw Error("TRANSFER_REQUEST_RANGE_UNAVAILABLE", 409);
            var piece = new TransferManagedPieceV1(Guid.NewGuid(), selection, Q(to), Q(demand + from),
                Q(demand + to), root, Q(rootFrom), Q(rootTo));
            pieces.Add(piece);
            occupied.Add(piece);
        }
        return new(Guid.NewGuid(), a.ActorId, "ALLOCATED", [.. pieces]);
    }

    private async Task RequireManagedApproval(OperationsAccessV1 a, TransferManagedViewV1 v, CancellationToken ct)
    {
        if (v.Approval is not { Decision: "APPROVED" } approved || approved.ContentDigest != v.ContentDigest
            || approved.RequestVersion != v.Version || approved.ActorId == v.CreatorId || approved.ActorId == v.SubmitterId)
            throw Error("TRANSFER_APPROVAL_REQUIRED", 409);
        async Task Check(CancellationToken t)
        {
            var authority = await owner.TransferApprovalAuthorityAsync(approved.ActorId, t);
            var access = new OperationsAccessV1(db, owner, authority);
            await access.RequireReplenishPlanningDocument(v.CreatorId, v.DepartmentId, t);
            var ids = v.Lines.SelectMany(l => new[] { l.Route.Origin.LocationId, l.Route.Destination.LocationId,
                l.Route.Transit.LocationId }).Distinct().ToArray();
            if (await access.TransferLocations().CountAsync(x => ids.Contains(x.Id), t) != ids.Length) throw HiddenManaged();
        }
        await Check(ct);
        a.AtCommit(Check);
    }

    private async Task<TransferManagedViewV1> ChangeManaged(OperationsAccessV1 a, TransferEnvironmentRegistrationV1 registration,
        TransferManagedStoreV1 store, Guid id, string action, TransferManagedDecisionV1 c, CancellationToken ct)
    {
        var v = await store.Current(id, ct);
        await ManagedVisible(a, v, ct);
        if (c.StageId is { } stageId && !v.Stages.Any(s => s.Id == stageId)) throw HiddenManaged();
        if (string.IsNullOrEmpty(c.ExpectedRevision) || string.IsNullOrEmpty(c.Etag)) throw Error("TRANSFER_EXPECTED_REQUIRED", 428);
        if (v.Revision != c.ExpectedRevision || v.Etag != c.Etag) throw Error("TRANSFER_REQUEST_CHANGED", 412);
        if (v.ContentDigest != c.ContentDigest) throw Error("TRANSFER_CONTENT_CHANGED", 412);
        var valid = action switch
        {
            "SUBMIT" => v.State == "DRAFT",
            "APPROVE" or "REJECT" => v.State == "SUBMITTED",
            "STOP" => v.State is "DRAFT" or "SUBMITTED" or "APPROVED",
            "NO_EFFECT" => v.State is "APPROVED" or "STOPPING",
            _ => v.State == "APPROVED"
        };
        if (!valid) throw Error("TRANSFER_STATE_CONFLICT", 409);
        if (action is "APPROVE" or "REJECT" && (v.CreatorId == a.ActorId || v.SubmitterId == a.ActorId))
            throw Error("TRANSFER_INDEPENDENT_APPROVER_REQUIRED", 403);

        // 撤回、停止和未发生确认只收窄已有份额，不因签发依据过期而阻断收尾。
        if (action is "SUBMIT" or "APPROVE" or "ALLOCATE")
        {
            if (action == "ALLOCATE") await RequireManagedApproval(a, v, ct);
            var current = await ResolveManaged(a, registration,
                v.Lines.Select(l => new TransferManagedLineInputV1(l.Request.Input, l.Route)).ToArray(),
                id, v.Lines.Select(l => l.Request).ToArray(), ct);
            for (var i = 0; i < current.Length; i++)
            {
                var original = v.Lines[i];
                var l = current[i].Line;
                if (original.Request.Product != l.Product || original.Request.SourceSiteRef != l.SourceSiteRef
                    || original.Request.DestinationSiteRef != l.DestinationSiteRef || original.TransitSiteRef != current[i].Transit
                    || original.Request.BaseQuantity != l.BaseQuantity || !original.StockRows.SequenceEqual(current[i].Rule.StockRows))
                    throw Error("TRANSFER_SOURCE_CHANGED", 412);
            }
        }
        var budget = await Budget(v.Deployment, v.Lines.Select(l => l.Request.BudgetKey), ct);
        foreach (var line in v.Lines.Select(l => l.Request))
            if (await budget.ReadState(line.BudgetKey, line.BindingId, ct) != "ACTIVE") throw Error("TRANSFER_SOURCE_BINDING_CLOSED", 409);

        switch (action)
        {
            case "SUBMIT":
                v = v with { State = "SUBMITTED", SubmitterId = a.ActorId };
                break;
            case "APPROVE":
            case "REJECT":
                var state = action == "APPROVE" ? "APPROVED" : "REJECTED";
                v = v with { State = state, Approval = new(Guid.NewGuid(), a.ActorId, v.Version, v.ContentDigest,
                    DateTimeOffset.UtcNow, state) };
                break;
            case "ALLOCATE":
                var stage = await AllocateManaged(a, store, v, c.Lines, ct);
                v = v with { Stages = [.. v.Stages, stage] };
                break;
            case "STOP":
                v = v with { State = "STOPPING", Stages = v.Stages.Select(s =>
                    s.State == "ALLOCATED" ? s with { State = "STOPPED" } : s).ToArray() };
                break;
            default:
                var prior = v.Stages.Single(s => s.Id == c.StageId);
                var replacement = action switch
                {
                    "MARK_UNKNOWN" when prior.State == "ALLOCATED" => prior with { State = "UNKNOWN", ReportedBy = a.ActorId },
                    "STOP_STAGE" when prior.State == "ALLOCATED" => prior with { State = "STOPPED" },
                    "STOP_STAGE" when prior.State == "UNKNOWN" => throw Error("TRANSFER_STAGE_UNKNOWN", 409),
                    "NO_EFFECT" when prior.State == "UNKNOWN" && (a.ActorId == prior.AllocatedBy || a.ActorId == prior.ReportedBy)
                        => throw Error("TRANSFER_INDEPENDENT_CONFIRMATION_REQUIRED", 403),
                    "NO_EFFECT" when prior.State == "UNKNOWN" => prior with { State = "NO_EFFECT", ConfirmedBy = a.ActorId },
                    _ => throw Error("TRANSFER_STATE_CONFLICT", 409)
                };
                v = v with { Stages = v.Stages.Select(s => s.Id == prior.Id ? replacement : s).ToArray() };
                break;
        }
        if (v.State == "STOPPING" && !v.Stages.Any(s => s.State == "UNKNOWN")) v = v with { State = "CLOSED" };
        if (v.State is "CLOSED" or "REJECTED")
            foreach (var line in v.Lines.Select(l => l.Request))
                await budget.Release(line.BudgetKey, line.BindingId, id, line.Id, ct);
        return SealManaged(v with { Revision = Next(v.Revision) });
    }
}
