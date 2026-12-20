using System.Data.Common;
using System.Globalization;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Sys;
using CP6.Entity.Contracts.FinCredit;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Fin.CreditIdentityWireV1;

namespace CP6.Core.Services.Fin;

internal sealed record CreditReductionV1(string Action, string Currency, string Previous, string Target, string Delta);
internal sealed record CreditShipmentV1(Guid LineId, string ScheduleId, string ScheduleDigest, string Quantity);
internal sealed record CreditFinalInputV1(string CommandId, CreditEvaluationSubjectV1 Subject,
    CreditPolicyRefV1 PolicyRef, CreditSliceV1[] Slices, Guid? ReservationId, string? IfMatch,
    CreditGlRefV1? PolicyBinding = null, ArSourceFactV1[]? Obligations = null,
    CreditReductionV1? Reduction = null, CreditShipmentV1[]? Shipment = null);
internal sealed record CreditOwnerPostingV1(string Owner, Guid Operation, string Version, byte[] Original);
internal delegate Task<CreditOwnerPostingV1> CreditOwnerApplyV1(DbTransaction transaction, Guid operation,
    CreditFinalInputV1 input, CancellationToken ct);

/// <summary>仅供 Main 销售事务调用。回调在信用终核后写入同一事务的业务原件。</summary>
public sealed class SalesCreditParticipant(CreditExposureOwnerV1 owner)
{
    internal Task<CreditWriteResultV1> ConsumeAsync(DbTransaction tx, Guid context, CreditFinalInputV1 input,
        CreditOwnerApplyV1 apply, CancellationToken ct) =>
        owner.Participate(tx, context, CreditExposureOwnerV1.ConsumeRoute, input, apply, ct);
}

public sealed class SalesExposureReductionParticipant(CreditExposureOwnerV1 owner)
{
    internal Task<CreditWriteResultV1> ReduceAsync(DbTransaction tx, Guid context, CreditFinalInputV1 input,
        CreditOwnerApplyV1 apply, CancellationToken ct) =>
        owner.Participate(tx, context, CreditExposureOwnerV1.ReductionRoute, input, apply, ct);
}

public sealed class FinArFinalPostParticipant(CreditExposureOwnerV1 owner)
{
    internal Task<CreditWriteResultV1> PostAsync(DbTransaction tx, Guid context, CreditFinalInputV1 input,
        CreditOwnerApplyV1 apply, CancellationToken ct) =>
        owner.Participate(tx, context, CreditExposureOwnerV1.ArRoute, input, apply, ct);
}

public sealed partial class CreditExposureOwnerV1
{
    internal const string ConsumeRoute = Api + "/internal/sales/consume";
    internal const string ReductionRoute = Api + "/internal/sales/reduce";
    internal const string ArRoute = Api + "/internal/ar/final-post";
    internal const string ArConsumer = "FIN-CREDIT-AR-FINAL-POST/1";

    internal async Task<CreditWriteResultV1> Participate(DbTransaction tx, Guid context, string route,
        CreditFinalInputV1 input, CreditOwnerApplyV1 apply, CancellationToken ct)
    {
        BpUseScopeGate.RequireTransaction(db, tx, serializable: true);
        if (route is not (ConsumeRoute or ReductionRoute or ArRoute)) throw Error("CREDIT_ACTION_INVALID", 400);
        await AuthenticationCompletionGateV1.AcquireAsync(db, ct);
        var authority = await operations.AuthorityAsync(OperationsOwnerV1.FinCost, ResultAction, ct);
        var access = new OperationsAccessV1(db, operations, authority);
        var ledger = await finance.RequireContextAsync(context, access.ActorId, ct);
        var visible = await store.RequireReader(access.ActorId, ct);
        var result = await ExecuteBooking(context, access, new(ledger, visible), route, input.CommandId, input, input.IfMatch,
            FinalAction, Locate, (session, token) => ApplyFinal(tx, session, route, input, apply, token), ct);
        await operations.ValidateFinalAuthorityAsync(access, access.ActorId, ct);
        var final = await finance.RequireContextAsync(context, access.ActorId, ct);
        if (ledger.Id != final.Id || ledger.Scope(db.CurrentTenantId) != final.Scope(db.CurrentTenantId)
            || ledger.BusinessDate != final.BusinessDate || ledger.Currency != final.Currency
            || !await store.RequireReader(access.ActorId, ct)) throw GlSourceWireV1.Hidden();
        BpUseScopeGate.RequireTransaction(db, tx, serializable: true);
        return result;

        Task<Intent> Locate(Guid id, Guid actor, CancellationToken token)
        {
            var subject = input.Subject;
            RequireAction(subject.Action);
            if (!CanonicalGuid(subject.PartnerRef.Id, out var bp) || !CanonicalGuid(subject.OrderRef.Id, out var order))
                throw GlSourceWireV1.Hidden();
            if (route == ConsumeRoute) return OriginalIntent(id, input.ReservationId ?? throw Error("RESERVATION_REQUIRED"), "reservation", token);
            if (input.ReservationId is not null || input.IfMatch is not null) throw Error("CREDIT_SUBJECT_INVALID", 400);
            return Task.FromResult(new Intent(bp, order, subject.Action));
        }
    }

    private async Task<CreditWriteResultV1> ApplyFinal(DbTransaction tx, Session s, string route,
        CreditFinalInputV1 input, CreditOwnerApplyV1 apply, CancellationToken ct)
    {
        var subject = CurrentSubject(s, input.Subject, input.PolicyRef);
        var invoice = route == ArRoute;
        var consume = route == ConsumeRoute;
        var heads = OrderHeads(s);
        if (heads.Length == 0 || input.Slices.Length != heads.Length
            || input.Slices.Select(x => x.LineageId).Distinct().Count() != heads.Length)
            throw Error("ORDER_CHANGED", 412);
        if (!invoice)
        {
            if (s.Use is null || s.Use.Currency != s.Policy.PolicyCurrency || s.Use.Bp.BpId != s.Partner.Id)
                throw BpUseScopeGate.Unproven();
        }
        CreditEventV1? decision = null;
        CreditReservationV1? consumed = null;
        CreditReservationRevisionV1[] retired = [];
        if (consume)
        {
            var prior = s.Intent.Prior!;
            var reservation = prior.Result.Reservation!;
            if (reservation.State != "RESERVED" || Expired(reservation)) throw Error("RESERVATION_TERMINAL", 409);
            Match(input.IfMatch, reservation.ETag);
            if (prior.Actor != s.Actor || !Bytes(subject).AsSpan().SequenceEqual(Bytes(reservation.Subject))
                || !Bytes(input.Slices).AsSpan().SequenceEqual(Bytes(reservation.Slices)))
                throw Error("ORDER_CHANGED", 412);
            if (Frontier(s) != reservation.Frontier) throw Error("EXPOSURE_CHANGED", 412);
            retired = Retire(s, reservation, "CONSUMED");
            var outcome = EvaluateLimit(subject, ResolveLimit(s.Policy, s.Partner.Source), WithoutOwnDelta(s, reservation));
            decision = await CheckException(s, reservation.ExceptionId, reservation.EvaluationRef, outcome.Outcome, ct);
            consumed = Stamp(reservation with { Revision = "2", State = "CONSUMED" });
        }
        else if (Active(s).Any(r => heads.Any(h => h.LineageId == r.LineageId))) throw Error("RESERVATION_CONFLICT", 409);
        var obligations = input.Obligations ?? [];
        if (invoice ? obligations.Length != heads.Length || input.PolicyBinding is null
            : input.Obligations is not null || input.PolicyBinding is not null) throw Error("CREDIT_SUBJECT_INVALID", 400);
        var stages = new List<CreditLineageRevisionV1>();
        var transfers = new List<CreditTransferV1>();
        var refs = new List<CreditRefV1>();
        var expectedOwner = invoice ? "Finance AR" : BpUseParticipant.SalesOwner;
        foreach (var head in heads)
        {
            var item = input.Slices.SingleOrDefault(x => x.LineageId == head.LineageId);
            var schedule = head.Schedule;
            if (item is null || head.Id != item.PredecessorId || item.LineId != schedule.LineId
                || item.ScheduleId != schedule.ScheduleId || item.Quantity != schedule.Quantity
                || !consume && head.Stage != "ORDER_UNBILLED" || head.Stage is "AR_OPEN" or "RELEASED")
                throw Error("ORDER_CHANGED", 412);
            ValidateAmount(item.Target, "/slices/target", CreditAmountProfile.NonNegative);
            var delta = ParseAmount(item.Target).Subtract(ParseAmount(head.CommittedAmount));
            if (delta.ToFieldString(CreditAmountProfile.Signed) != item.Delta
                || !invoice && !consume && delta.Coefficient.Sign >= 0 || invoice && !delta.Coefficient.IsZero)
                throw Error("CREDIT_TARGET_INVALID");
            ArSourceFactV1? obligation = null;
            if (invoice)
            {
                if (!CanonicalGuid(schedule.ScheduleId, out var id) || !Seq(schedule.OrderVersion)) throw Error("AR_BASIS_UNPROVEN");
                var basis = new ArSourceRefV1(OrderSourceReader.RequirementSourceOwner, id,
                    long.Parse(schedule.OrderVersion, CultureInfo.InvariantCulture), "BILLING_SLICE", schedule.ScheduleDigest);
                var matches = obligations.Where(x => x.CommercialBasis == basis).ToArray();
                if (matches is not [var fact] || fact.Kind != "D13_OBLIGATION" || fact.ReversalOf is not null
                    || fact.Predecessors.Length != 0 || fact.CustomerKey != s.Partner.Key || fact.Currency != head.Currency
                    || fact.BaseCurrency != s.Scope.Ledger.Currency || fact.OriginalAmount != fact.CarryAmount
                    || fact.EffectiveDate != s.Scope.Ledger.BusinessDate || fact.OriginalAmount <= 0
                    || fact.OriginalAmount.ToString("0.########", CultureInfo.InvariantCulture) != item.Target
                    || s.Cut.Ar!.Facts.Any(x => x.Id == fact.Id || x.ResourceId == fact.ResourceId))
                    throw Error("AR_BASIS_UNPROVEN");
                obligation = fact;
                refs.Add(new(fact.Reference.Owner, fact.Kind, fact.Id.ToString("D"),
                    CreditBookingStoreV1.RevisionText(fact.Reference.Version), fact.Reference.Purpose, fact.Reference.Digest));
            }
            var next = head with { Id = Guid.NewGuid(), PredecessorId = head.Id, Revision = checked(head.Revision + 1),
                Stage = invoice ? "AR_OPEN" : item.Target == "0" ? "RELEASED" : "ORDER_UNBILLED",
                CommittedAmount = item.Target, ArObligationId = obligation?.Id, ArBasisRef = obligation?.CommercialBasis,
                Origin = "LIVE_ACTION", AdoptionResultId = null };
            stages.Add(next);
            transfers.Add(new(head.LineageId, head.Id, next.Id, next.Stage, item.Delta, obligation?.Id));
        }

        if (route == ReductionRoute)
        {
            var previous = CreditAmount.Sum(heads.Select(x => ParseAmount(x.CommittedAmount)));
            var target = CreditAmount.Sum(input.Slices.Select(x => ParseAmount(x.Target)));
            var expected = new CreditReductionV1(target.Coefficient.IsZero ? "SALES_CANCEL" : "SALES_REDUCE",
                s.Policy.PolicyCurrency, previous.ToFieldString(CreditAmountProfile.NonNegative),
                target.ToFieldString(CreditAmountProfile.NonNegative), target.Subtract(previous).ToFieldString(CreditAmountProfile.Signed));
            if (input.Reduction != expected) throw Error("CREDIT_TARGET_INVALID");
            // 整单取消逐项归零。其余减值须按本切点的双证明重建每个交期，不能只对输入求和。
            if (expected.Action == "SALES_REDUCE")
            {
                var certified = (await BuildSlices(s, heads, ct, reduction: true)).ToDictionary(x => x.LineageId);
                if (expected.Target != subject.TargetCommittedPolicyAmount || certified.Count != heads.Length
                    || input.Slices.Any(x => !certified.TryGetValue(x.LineageId, out var actual) || actual != x))
                    throw Error("CREDIT_TARGET_INVALID");
            }
        }
        else if (input.Reduction is not null) throw Error("CREDIT_TARGET_INVALID");
        if (consume && subject.Action == "SHIP_AUTHORIZE")
        {
            if (input.Shipment is not { Length: > 0 } shipped
                || shipped.Select(x => (x.LineId, x.ScheduleId)).Distinct().Count() != shipped.Length)
                throw Error("SHIPMENT_SUBJECT_INVALID");
            foreach (var item in shipped)
            {
                var stage = heads.SingleOrDefault(x => x.Schedule.LineId == item.LineId && x.Schedule.ScheduleId == item.ScheduleId);
                // 按 Sales 原交期的数量域核对，UOM 由同一交期原件的摘要绑定。
                if (stage is not { Stage: "ORDER_UNBILLED" } || stage.Schedule.ScheduleDigest != item.ScheduleDigest
                    || !System.Text.RegularExpressions.Regex.IsMatch(item.Quantity, @"\A(0|[1-9][0-9]{0,17})(\.[0-9]{1,6})?\z")
                    || !decimal.TryParse(item.Quantity, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var quantity)
                    || quantity <= 0 || quantity > decimal.Parse(stage.Schedule.Quantity, CultureInfo.InvariantCulture))
                    throw Error("SHIPMENT_SUBJECT_INVALID");
            }
        }
        else if (input.Shipment is not null) throw Error("SHIPMENT_SUBJECT_INVALID");

        CreditBindingUseV1? binding = null;
        if (invoice)
        {
            if (ar is not ArSourceReader source || obligations.Select(x => x.ResourceId).Distinct().Count() != obligations.Length)
                throw Error("AR_SOURCE_PUBLICATION_INVALID");
            var registry = new CreditGlRegistryV1(db, clock);
            var scope = await registry.FindCurrentInUowAsync(s.Actor, s.Policy.Scope, ct);
            binding = await registry.UseInUowAsync(s.Ledger, s.Actor, s.Operation.ToString("D"), ProofFor(scope),
                input.PolicyBinding!, ArConsumer, Hash(s.Body), ct);
            var p = input.PolicyRef;
            if (binding.SourceRef != new CreditRefV1(p.Owner, p.Type, p.Id, p.Version, p.Purpose, p.Digest)
                || binding.TargetScope != s.Scope.Ledger.Scope(db.CurrentTenantId)) throw Error("REFERENCE_PROOF_INVALID");
            var publication = await source.PublishInUowAsync(binding.TargetScope, s.Actor, s.Operation, new(obligations, [], []), ct);
            if (publication.IsReplay) throw Error("AR_SOURCE_PUBLICATION_CONFLICT", 409);
        }

        // Serializable 快照中，回调前不存在、回调后可见的业务原件只能来自当前事务。
        // 保存点内行的 xmin 可能是子事务号，不能拿它与顶层事务号直接比较。
        if (await journal.Read(expectedOwner, s.Operation, ct) is not null)
            throw Error("OWNER_PARTICIPANT_UNPROVEN", 503);
        var approvedInput = Bytes(input);
        var posted = await apply(tx, s.Operation, input, ct);
        BpUseScopeGate.RequireTransaction(db, tx, serializable: true);
        var staged = await journal.Read(expectedOwner, s.Operation, ct);
        if (posted.Owner != expectedOwner || posted.Operation != s.Operation || !Key(posted.Version) || posted.Original.Length == 0
            || !approvedInput.AsSpan().SequenceEqual(Bytes(input))
            || staged is not { State: "COMMITTED" } || staged.Actor != s.Actor || !staged.Objects.Contains(s.Order.OrderId)
            || !MainOwnerOperationJournalV1.Matches(staged, approvedInput) || !staged.Result.AsSpan().SequenceEqual(posted.Original))
            throw Error("OWNER_PARTICIPANT_UNPROVEN", 503);
        var resultRef = new CreditRefV1(expectedOwner, invoice ? "PostingResult" : "SalesResult", s.Operation.ToString("D"),
            posted.Version, route, Hash(posted.Original));
        var successors = stages.Select(x => new CreditStageReceiptV1(x.LineageId, x.Id, x.PredecessorId!.Value,
            CreditBookingStoreV1.RevisionText(x.Revision), x.Schedule.OrderId, x.Schedule.LineId, x.Schedule.ScheduleId,
            x.Schedule.ScheduleDigest, x.Schedule.Quantity, x.Stage, new(x.Currency, x.CommittedAmount))).ToArray();
        var aggregates = obligations.Select(f => new CreditOpenReceiptV1(f.ResourceId,
            refs.Single(r => r.Id == f.Id.ToString("D")), f.CommercialBasis!,
            new(f.Currency, f.OriginalAmount.ToString("0.########", CultureInfo.InvariantCulture)),
            f.EffectiveDate, f.DueDate!.Value, f.Original)).ToArray();
        var final = new CreditFinalProofV1(resultRef, transfers.ToArray(), refs.ToArray(), successors, aggregates, binding,
            Digest("FIN-CREDIT/1/COMPOSITE", new { resultRef, transfers, refs, successors, aggregates, s.Locks, s.Use,
                binding, Input = Hash(s.Body) }), posted.Original);
        await operations.ValidateFinalAuthorityAsync(s.Access, s.Actor, ct);
        var latest = await finance.RequireContextAsync(s.Context, s.Actor, ct);
        if (latest.Id != s.Ledger || latest.Scope(db.CurrentTenantId) != s.Scope.Ledger.Scope(db.CurrentTenantId)
            || latest.Currency != s.Scope.Ledger.Currency || latest.BusinessDate != s.Scope.Ledger.BusinessDate
            || !await store.RequireReader(s.Actor, ct)) throw GlSourceWireV1.Hidden();
        var changed = new CreditChangeV1(stages.Select(x => x with { OriginRef = resultRef }).ToArray(), retired,
            s.Cut.Directory!.Body.Revision);
        var used = decision?.Result.Exception is { } priorDecision ? StampException(priorDecision with
            { Revision = Next(priorDecision.Revision), Used = checked(priorDecision.Used + 1) }) : null;
        if (consumed is not null && Expired(consumed) || used is not null
            && (!Utc(used.ValidTo, out var validTo) || validTo <= clock.GetUtcNow())) throw Error("CREDIT_VALIDITY_EXPIRED");
        return await Save(s, invoice ? "AR_OPEN" : consume ? "CONSUMED" : "REDUCED", ct, consumed, used,
            change: changed, final: final, requester: decision?.Requester, reviewer: decision?.Reviewer, evidence: decision?.Evidence,
            kind: invoice ? "AR_FINAL_POST" : consume ? "WRITE" : "SALES_REDUCTION");
    }
}
