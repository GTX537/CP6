using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Fin.FxPublicationRules;

namespace CP6.Core.Services.Fin;

public sealed partial class FxPublicationOwnerV1
{
    // 路由、主体和账套都是原键的一部分。公开原结果查询由调用方提供原路由键。
    private static string CommandOwner(Frame f, string route) => $"FX/{f.Ledger.Id:N}/{f.Actor.UserId:N}/{route}";
    private static readonly string[] CommandRoutes = ["create","revise","submit","review","release","suspend","retire",
        "restore-request","restore-review","restore-execute"];
    private static string ActionFor(string route) => route is "create" or "revise" ? "draft" : route;
    private static void ValidateEnvelope(FxCommand c, string route)
    {
        Require(c.CommandId != Guid.Empty && c.ObservationId != Guid.Empty && c.ExpectedHeads is { Length: > 0 and <= 8 }
            && !string.IsNullOrWhiteSpace(c.Reason) && c.Reason.Length <= 500, "INVALID_COMMAND", 400);
        Require(c.Draft == null || route is not ("release" or "preview"), "APPROVAL_STALE", 412);
        Require((c.Draft != null) == (route is "create" or "revise") && (c.SeriesIdentity != null) == (route == "create")
            && (c.DecisionId != null) == (route is "release" or "preview" or "restore-execute")
            && (c.BasisIds != null) == (route is "review" or "restore-request" or "restore-review")
            && ((c.Decision is "APPROVE" or "REJECT") == (route is "review" or "restore-review"))
            && (c.Decision == null || route is "review" or "restore-review"), "INVALID_COMMAND_FIELDS", 400);
        Require(c.Action == (route switch { "restore-execute" => "RESTORE", "suspend" => "SUSPEND", "retire" => "RETIRE", _ => null }),
            "INVALID_COMMAND_ACTION", 400);
    }
    private static async Task Verify(Frame f, FxObservation o, Workflow? w, FxCommand c, FxRestoreRequest? request, CancellationToken ct)
    {
        var restore = o.Purpose.StartsWith("RESTORE", StringComparison.Ordinal);
        var stale = restore ? "RESTORE_SUBJECT_STALE" : "HEAD_CHANGED";
        Require(o.BusinessDate == f.Ledger.BusinessDate, stale, 412);
        SameHeads(c.ExpectedHeads, o.Heads, stale);
        var absent = o.Heads.Select(h => h.AbsenceObservationId).FirstOrDefault(id => id.HasValue) ?? c.ObservationId;
        SameHeads(o.Heads, await Heads(f, o.PolicyId, absent, w, o.Identity, !restore, request, ct), stale);
        _ = await Policy(f, o.PolicyId, f.Ledger.BusinessDate, ct);
    }
    private static void CompareReviewHeads(FxHead[]? approval, FxHead[] current)
    {
        // 不同观察的 ABSENT 令牌只在各自请求内有效。批准绑定的是同一根上仍不存在的时间线。
        static FxHead[] SubjectHeads(FxHead[] heads) => heads.Where(h => h.Kind != "RATE_PROPOSAL")
            .Select(h => h with { AbsenceObservationId = null }).ToArray();
        Require(approval != null, "APPROVAL_STALE", 412);
        SameHeads(SubjectHeads(approval!), SubjectHeads(current), "APPROVAL_STALE");
    }
    private static void RequireApproved(Workflow w, FxHead[] heads, DateOnly date)
    {
        Require(w.Proposal.State == "APPROVED" && w.Proposal.DecisionId != null && w.Control.State != "RETIRED"
            && w.Proposal.ReviewBusinessDate == date, "APPROVAL_STALE", 412);
        CompareReviewHeads(w.Proposal.ReviewedHeads, heads);
    }
    private static async Task<FxBasisRow[]> Evidence(Frame f, Guid policy, Guid[]? ids, CancellationToken ct)
    {
        Require(ids is { Length: > 0 and <= 256 } && ids.Distinct().Count() == ids.Length, "BASIS_REQUIRED");
        var rows = (await f.Store.Bases(policy, ct)).Where(b => ids!.Contains(b.Id)).ToArray();
        Require(rows.Length == ids!.Length, "BASIS_UNPROVEN");
        return rows;
    }

    public Task<object> Original(Guid context, Guid key, string route, Func<CancellationToken, Task<Guid>> actor, CancellationToken ct) =>
        With(context, actor, async (f, t) =>
        {
            Allow(f.Actor, "history");
            Require(key != Guid.Empty && CommandRoutes.Contains(route), "ORIGINAL_KEY_REQUIRED", 400);
            var entry = await journal.Read(CommandOwner(f, route), key, t);
            if (entry == null) return new { kind = "NOT_OBSERVED", commandId = key, originalRouteKey = route, provesPermanentNoEffect = false };
            return Receipt(f, entry);
        }, ct);

    private static FxReceipt Receipt(Frame f, MainOwnerOperationJournalV1.Original original)
    {
        Require(original.Actor == f.Actor.UserId && original.Contract == "FIN-FX-01/1", "NOT_FOUND_OR_NOT_VISIBLE", 404);
        return JsonSerializer.Deserialize<FxReceipt>(original.Result) ?? throw Error("FX_RECEIPT_UNPROVEN", 503);
    }

    public Task<object> Execute(Guid context, string route, Guid? target, FxCommand command,
        Func<CancellationToken, Task<Guid>> actor, CancellationToken ct) =>
        With(context, actor, async (f, t) =>
        {
            command.RequireServerIdentity();
            Require(CommandRoutes.Contains(route) && command.CommandId != Guid.Empty, "INVALID_COMMAND", 400);
            var owner = CommandOwner(f, route);
            var input = MainOwnerOperationJournalV1.Encode(new { route, target, command });
            if (await journal.Read(owner, command.CommandId, t) is { } original)
            {
                Allow(f.Actor, "history");
                Require(MainOwnerOperationJournalV1.Matches(original, input), "OPERATION_INPUT_CONFLICT", 409);
                return Receipt(f, original);
            }
            Allow(f.Actor, ActionFor(route));
            FxReceipt result;
            var tx = db.Database.CurrentTransaction!;
            await tx.CreateSavepointAsync("fx_decision", t);
            try
            {
                ValidateEnvelope(command, route);
                result = await Decide(f, route, target, command, t);
                await tx.ReleaseSavepointAsync("fx_decision", t);
            }
            catch (OrderPriceCorrectionException e) when (e.Status is 400 or 409 or 412 or 422)
            {
                await tx.RollbackToSavepointAsync("fx_decision", t);
                f.Final.Clear();
                result = new(command.CommandId, "REJECTED", Guid.Empty, ErrorCode: e.Message, ErrorStatus: e.Status);
            }
            var audit = new AuditEvidenceV1("FIN_FX_OWNER_UTC", "REQUIRED_AUDIT", "USER", f.Actor.UserId, f.Actor.UserId,
                PermissionVersion: AuditEvidenceV1.PermissionDecisionVersion(db.CurrentTenantId, f.Actor), OperationId: command.CommandId,
                Outcome: result.Kind, RecordedAtUtc: DateTimeOffset.UtcNow, Action: route, OriginalOperationDigest: MainOwnerOperationJournalV1.Digest(input));
            await journal.Store(owner, "FIN-FX-01/1", command.CommandId, f.Actor.UserId, input, result,
                result.SeriesId == Guid.Empty ? [] : [result.SeriesId], audit, t);
            if (result.ErrorStatus == null && route is ("release" or "suspend" or "retire" or "restore-execute"))
                await f.Store.Notify(f.Ledger.Scope(db.CurrentTenantId), result, t);
            return result;
        }, ct);

    private static async Task<FxReceipt> Decide(Frame f, string route, Guid? target, FxCommand c, CancellationToken ct)
    {
        var o = await f.Store.Observation(c.ObservationId, f.Context, f.Actor.UserId, ct);
        var purpose = route switch
        {
            "create" => "CREATE",
            "release" => "RELEASE",
            "restore-request" => "RESTORE",
            "restore-review" => "RESTORE_REVIEW",
            "restore-execute" => "RESTORE_EXECUTE",
            _ => "CONTENT"
        };
        Require(o.Purpose == purpose || (route == "revise" && o.Purpose == "REVISION"),
            route.StartsWith("restore") ? "RESTORE_SUBJECT_STALE" : "HEAD_CHANGED", 412);
        if (route == "create")
        {
            Require(target == null && o.SeriesId == null && o.Identity == c.SeriesIdentity, "SERIES_CONTEXT_MISMATCH", 412);
            await Verify(f, o, null, c, null, ct);
            var k = o.Identity!;
            Require(!await f.Store.Series().AnyAsync(x => x.Code == k.Code || (x.BaseCurrency == k.BaseCurrency &&
                x.QuoteCurrency == k.QuoteCurrency && x.RateType == k.RateType && x.SourceProviderKey == k.SourceProviderKey), ct),
                "DUPLICATE_REQUIRES_AUTHORIZED_REVIEW", 409);
            var root = Guid.NewGuid();
            await f.Store.Create(root, k, ct);
            await f.Store.Advance(ct);
            await f.Store.Append(root, "CONTROL", root, "1", new FxControl(Guid.NewGuid(), "1", "SUSPENDED", c.Reason, f.Actor.UserId, null), ct);
            return await Draft(f, root, o.PolicyId, c, null, ct);
        }
        Require(o.SeriesId != null, "FX_CONTEXT_STALE", 412);
        var w = await WorkflowFor(f, o.SeriesId!.Value, ct);
        var expectedTarget = route switch { "submit" or "review" => w.Proposal.Id, "restore-review" => o.RequestId, _ => w.Root.Id };
        Require(target == expectedTarget, "OBJECT_CONTEXT_MISMATCH", 412);
        FxRestoreRequest? request = null;
        if (o.RequestId is Guid requestId)
            request = await f.Store.Latest<FxRestoreRequest>(w.Root.Id, "FX_RESTORE", requestId, ct) ?? throw Error("NOT_FOUND_OR_NOT_VISIBLE", 404);
        await Verify(f, o, w, c, request, ct);
        Require(w.Control.State != "RETIRED", "ROOT_RETIRED", 409);
        switch (route)
        {
            case "revise":
                return await Draft(f, w.Root.Id, o.PolicyId, c, w, ct);
            case "submit":
            case "review":
                return await ProposalStep(f, w, o, c, route, ct);
            case "release":
                return await Release(f, w, o, c, ct);
            case "restore-request":
            case "restore-review":
            case "restore-execute":
                return await Restore(f, w, o, c, route, request, ct);
            default:
                Writable(f, "Control");
                Require(route == "retire" || w.Control.State == "ENABLED", "CONTROL_STATE_CONFLICT", 409);
                return await ChangeControl(f, w, c, route == "retire" ? "RETIRED" : "SUSPENDED", null, ct);
        }
    }

    private static async Task<FxReceipt> Draft(Frame f, Guid root, Guid policyId, FxCommand c, Workflow? previous, CancellationToken ct)
    {
        Writable(f, "Rate", "Interval", "Uses", "Source");
        if (previous == null) Writable(f, "Identity");
        var content = c.Draft!;
        if (content.ActivateIntent) Writable(f, "Control");
        Validate(content, await Policy(f, policyId, f.Ledger.BusinessDate, ct));
        await Source(f, policyId, previous?.Root.SourceProviderKey ?? c.SeriesIdentity!.SourceProviderKey,
            previous?.Root.QuoteCurrency ?? c.SeriesIdentity!.QuoteCurrency, content, ct);
        Require(!content.ActivateIntent || previous?.Timeline == null, "FIRST_ACTIVATION_ONLY");
        var seq = Next(previous?.Version.Sequence);
        var v = new FxVersion(Guid.NewGuid(), seq, f.Actor.UserId, policyId, previous?.Version.Id, content);
        var proposal = new FxProposal(Guid.NewGuid(), v.Id, seq, "1", "DRAFT");
        await f.Store.Append(root, "RATE", v.Id, seq, v, ct);
        await f.Store.Append(root, "PROPOSAL", proposal.Id, proposal.RowVersion, proposal, ct);
        return new(c.CommandId, proposal.State, root, v.Id, proposal.Id);
    }

    private static async Task<FxReceipt> ProposalStep(Frame f, Workflow w, FxObservation o, FxCommand c, string route, CancellationToken ct)
    {
        var p = w.Proposal;
        await Source(f, o.PolicyId, w.Root.SourceProviderKey, w.Root.QuoteCurrency, w.Version.Content, ct);
        if (route == "submit")
        {
            Require(p.State == "DRAFT", "PROPOSAL_STATE_CONFLICT", 409);
            p = p with { State = "SUBMITTED", ReviewedHeads = o.Heads, ReviewBusinessDate = o.BusinessDate };
        }
        else
        {
            Require(p.State == "SUBMITTED", "PROPOSAL_STATE_CONFLICT", 409);
            CompareReviewHeads(p.ReviewedHeads, o.Heads);
            Require(p.ReviewBusinessDate == o.BusinessDate, "APPROVAL_STALE", 412);
            await Qualify(f, o.PolicyId, "review", ct);
            var evidence = await Evidence(f, o.PolicyId, c.BasisIds, ct);
            Require(f.Actor.UserId != w.Version.Maker && evidence.All(b => b.Preparer != f.Actor.UserId), "INDEPENDENT_REVIEW_REQUIRED", 403);
            p = p with
            {
                State = c.Decision == "APPROVE" ? "APPROVED" : "REJECTED",
                DecisionId = Guid.NewGuid(),
                Reviewer = f.Actor.UserId,
                BasisIds = c.BasisIds,
                ReviewedHeads = o.Heads
            };
        }
        p = p with { RowVersion = Next(p.RowVersion) };
        await f.Store.Append(w.Root.Id, "PROPOSAL", p.Id, p.RowVersion, p, ct);
        return new(c.CommandId, p.State, w.Root.Id, w.Version.Id, p.Id, DecisionId: p.DecisionId);
    }

    private static async Task<FxReceipt> Release(Frame f, Workflow w, FxObservation o, FxCommand c, CancellationToken ct)
    {
        RequireApproved(w, o.Heads, o.BusinessDate);
        Require(o.DecisionId == c.DecisionId && c.DecisionId == w.Proposal.DecisionId && o.After != null
            && Same(o.Before, w.Timeline?.Segments ?? []) && o.ReleaseReason == c.Reason, "APPROVAL_STALE", 412);
        await Qualify(f, o.PolicyId, "release", ct);
        await Source(f, o.PolicyId, w.Root.SourceProviderKey, w.Root.QuoteCurrency, w.Version.Content, ct);
        _ = await Evidence(f, o.PolicyId, w.Proposal.BasisIds, ct);
        var timeline = new FxTimeline(Guid.NewGuid(), Next(w.Timeline?.Revision), o.After!);
        await f.Store.Append(w.Root.Id, "TIMELINE", w.Root.Id, timeline.Revision, timeline, ct);
        var control = w.Control;
        if (w.Timeline == null && w.Version.Content.ActivateIntent)
        {
            Writable(f, "Control");
            control = new(Guid.NewGuid(), Next(control.Revision), "ENABLED", c.Reason, f.Actor.UserId, c.DecisionId);
            await f.Store.Append(w.Root.Id, "CONTROL", w.Root.Id, control.Revision, control, ct);
        }
        var p = w.Proposal with { State = "RELEASED", RowVersion = Next(w.Proposal.RowVersion) };
        await f.Store.Append(w.Root.Id, "PROPOSAL", p.Id, p.RowVersion, p, ct);
        await f.Store.Advance(ct);
        return new(c.CommandId, p.State, w.Root.Id, w.Version.Id, p.Id, DecisionId: p.DecisionId, TimelineId: timeline.Id, ControlId: control.Id);
    }

    private static async Task<FxReceipt> Restore(Frame f, Workflow w, FxObservation o, FxCommand c, string route,
        FxRestoreRequest? request, CancellationToken ct)
    {
        if (route == "restore-request")
        {
            var current = await Subject(f, w, o.Heads, [], [], ct);
            Require(Same(current, o.Subject), "RESTORE_SUBJECT_STALE", 412);
            var basis = await Evidence(f, o.PolicyId, c.BasisIds, ct);
            var prepared = await Subject(f, w, o.Heads, [f.Actor.UserId], basis.Select(b => b.Id).Order().ToArray(), ct);
            var id = Guid.NewGuid();
            var createdAt = FinanceCostCommandCanonicalV1.Time(DateTimeOffset.UtcNow);
            var body = new { schema = "fx.restore-request/1.0", f.Scope, restoreRequestId = id, revision = "1", subject = prepared, requester = f.Actor.UserId, createdAt };
            var reference = Reference(id, "1", "FX_RESTORE", body);
            request = new(id, "1", "1", prepared, "PENDING_REVIEW", f.Actor.UserId, f.Scope, createdAt, reference);
        }
        else
        {
            if (request == null || !Same(request.Subject, o.Subject)) throw Error("RESTORE_SUBJECT_STALE", 412);
            var basis = await Evidence(f, o.PolicyId, request.Subject.BasisIds, ct);
            var current = await Subject(f, w, o.Heads, basis.Select(b => b.Preparer).Append(request.Requester).ToArray(),
                request.Subject.BasisIds, ct);
            Require(Same(current, request.Subject), "RESTORE_SUBJECT_STALE", 412);
            if (route == "restore-review")
            {
                Require(request.State == "PENDING_REVIEW", "RESTORE_STATE_CONFLICT", 409);
                await Qualify(f, o.PolicyId, "restore-review", ct);
                var verification = await Evidence(f, o.PolicyId, c.BasisIds, ct);
                Require(!current.Makers.Contains(f.Actor.UserId) && verification.All(b => b.Preparer != f.Actor.UserId),
                    "INDEPENDENT_REVIEW_REQUIRED", 403);
                request = request with
                {
                    State = c.Decision == "APPROVE" ? "APPROVED" : "REJECTED",
                    RowVersion = Next(request.RowVersion),
                    DecisionId = Guid.NewGuid(),
                    Reviewer = f.Actor.UserId,
                    DecisionBasis = c.BasisIds
                };
                var decision = new FxRestoreDecision(request.DecisionId.Value, "FX_RESTORE", c.Decision!, request.RequestRef,
                    request.RequestRef, f.Scope, f.Actor.UserId, f.Actor.UserId, AuditEvidenceV1.PermissionDecisionVersion(f.Scope.TenantId, f.Actor),
                    c.BasisIds!, FinanceCostCommandCanonicalV1.Time(DateTimeOffset.UtcNow));
                await f.Store.Append(w.Root.Id, "RESTORE_DECISION", decision.Id, "1", decision, ct);
            }
            else
            {
                Require(request.State == "APPROVED" && c.DecisionId != null && c.DecisionId == request.DecisionId, "RESTORE_APPROVAL_REQUIRED", 409);
                var decision = await f.Store.Latest<FxRestoreDecision>(w.Root.Id, "RESTORE_DECISION", c.DecisionId, ct);
                Require(decision is { Kind: "FX_RESTORE", Decision: "APPROVE" } && decision.RequestRef == request.RequestRef
                    && decision.SubjectRef == request.RequestRef && decision.ReviewerPrincipal == request.Reviewer, "RESTORE_APPROVAL_REQUIRED", 409);
                Writable(f, "Control");
                await Qualify(f, o.PolicyId, "restore-execute", ct);
                _ = await Evidence(f, o.PolicyId, request.DecisionBasis, ct);
                Require(request.Reviewer != null && !current.Makers.Contains(request.Reviewer.Value), "INDEPENDENT_REVIEW_REQUIRED", 403);
                var result = await ChangeControl(f, w, c, "ENABLED", request.DecisionId, ct);
                request = request with { State = "APPLIED", RowVersion = Next(request.RowVersion) };
                await f.Store.Append(w.Root.Id, "FX_RESTORE", request.Id, request.RowVersion, request, ct);
                return result with { RequestId = request.Id };
            }
        }
        await f.Store.Append(w.Root.Id, "FX_RESTORE", request.Id, request.RowVersion, request, ct);
        return new(c.CommandId, request.State, w.Root.Id, RequestId: request.Id, DecisionId: request.DecisionId);
    }

    private static async Task<FxReceipt> ChangeControl(Frame f, Workflow w, FxCommand c, string state, Guid? decision, CancellationToken ct)
    {
        var control = new FxControl(Guid.NewGuid(), Next(w.Control.Revision), state, c.Reason, f.Actor.UserId, decision);
        await f.Store.Append(w.Root.Id, "CONTROL", w.Root.Id, control.Revision, control, ct);
        await f.Store.Advance(ct);
        return new(c.CommandId, state, w.Root.Id, DecisionId: decision, TimelineId: w.Timeline?.Id, ControlId: control.Id);
    }
}
