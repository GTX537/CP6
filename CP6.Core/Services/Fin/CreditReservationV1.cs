using System.Globalization;
using CP6.Core.Services.Erp;
using CP6.Entity.Contracts.FinCredit;
using static CP6.Core.Services.Fin.CreditIdentityWireV1;
using static CP6.Core.Services.Fin.CreditBookingStoreV1;

namespace CP6.Core.Services.Fin;

public sealed partial class CreditExposureOwnerV1
{
    public Task<CreditWriteResultV1> ReserveAsync(Guid context, CreditReserveV1 command, CancellationToken ct) =>
        Write(context, ReservationRoute, command.CommandId, command, null, ReserveAction,
            (ledger, actor, token) => EvaluationIntent(ledger, actor, command.EvaluationRef, token),
            (s, token) => Reserve(s, command, token), ct);

    private static CreditEvaluationSubjectV1 CurrentSubject(Session s, CreditEvaluationSubjectV1 expected, CreditPolicyRefV1 policy)
    {
        if (CreditPolicyWireV1.Reference(s.Policy) != policy) throw Error("POLICY_CHANGED", 412);
        if (PartnerReference(s.Partner) != expected.PartnerRef) throw Error("PARTNER_CHANGED", 412);
        if (s.Cut.View.Completeness != "COMPLETE" || s.Cut.Directory is null) throw Error("EXPOSURE_UNKNOWN");
        var actual = OrderSubject(s.Policy, s.Partner, s.Order, s.Cut, expected.Action);
        if (actual is null || actual.ExposureDeltaPolicyAmount is null || !Bytes(actual).AsSpan().SequenceEqual(Bytes(expected)))
            throw Error("ORDER_CHANGED", 412);
        return actual;
    }

    private static string Frontier(Session s) => Digest("FIN-CREDIT/1/FRONTIER", new
    {
        s.Cut.View.Frontiers, s.Cut.Ar!.CertificateId, s.Cut.Ar.Cut.CommitSequence, s.Cut.Ar.Cut.AsOf,
        s.Cut.View.ArBookedExposure, s.Cut.View.OrderUnbilledExposure
    });

    private static CreditLineageRevisionV1[] OrderHeads(Session s) =>
        s.Cut.Directory!.Body.Lineages.Where(x => x.Schedule.OrderId == s.Intent.Order)
            .GroupBy(x => x.LineageId).Select(g => g.MaxBy(x => x.Revision)!).OrderBy(x => x.LineageId).ToArray();

    private static CreditReservationRevisionV1[] Active(Session s) =>
        s.Cut.Directory!.Body.Reservations.GroupBy(x => x.ReservationId).Select(g => g.MaxBy(x => x.Revision)!)
            .Where(x => x.Status == "RESERVED").ToArray();

    private static CreditReservationV1 Stamp(CreditReservationV1 value)
    {
        var draft = value with { ETag = "" };
        return draft with { ETag = Tag("CR1", draft.Id, draft.Revision, draft) };
    }

    private async Task<CreditWriteResultV1> Reserve(Session s, CreditReserveV1 command, CancellationToken ct)
    {
        var observed = s.Intent.Evaluation!.Evaluation.Evaluation;
        var subject = CurrentSubject(s, observed.Subject, observed.PolicyRef);
        if (observed.Outcome == "UNKNOWN") throw Error("EXPOSURE_UNKNOWN");
        if (!Utc(observed.ExpiresAt, out var until) || until <= clock.GetUtcNow()) throw Error("EVALUATION_EXPIRED", 412);
        if (!s.Policy.ProtectedActions.Any(x => x.Action == subject.Action && x.ReservationRequired))
            throw Error("RESERVATION_NOT_ALLOWED");
        var heads = OrderHeads(s);
        if (heads.Length == 0 || heads.Any(x => x.Stage is "AR_OPEN" or "RELEASED")) throw Error("ORDER_CHANGED", 412);
        var active = Active(s).Where(r => heads.Any(h => h.LineageId == r.LineageId)).ToArray();
        var changes = new List<CreditReservationRevisionV1>();
        var view = s.Cut.View;
        CreditReservationV1? superseded = null;
        if (command.Supersedes is { } previous)
        {
            var prior = await bookings.Find(s.Ledger, previous, "reservation", ct) ?? throw GlSourceWireV1.Hidden();
            if (prior.Partner != s.Partner.Id || prior.Order != s.Intent.Order || prior.Actor != s.Actor)
                throw GlSourceWireV1.Hidden();
            var old = prior.Result.Reservation!;
            if (old.State != "RESERVED" || old.Subject.Action != subject.Action || old.Id != previous)
                throw Error("RESERVATION_TERMINAL", 409);
            changes.AddRange(Retire(s, old, "SUPERSEDED"));
            superseded = Stamp(old with { State = "SUPERSEDED", Revision = "2" });
            view = WithoutOwnDelta(s, old);
        }
        else if (active.Length > 0) throw Error("RESERVATION_CONFLICT", 409);
        if (observed.ExposureRef?.Digest != s.Cut.View.Digest) throw Error("EXPOSURE_CHANGED", 412);
        var reference = command.EvaluationRef;
        var input = new CreditEvaluateCommandV1(command.CommandId, subject, UtcText(clock.GetUtcNow()), observed.PolicyRef,
            subject.OrderVersion, subject.PartnerRef.Version, PermissionReference(s.Access), null, null, Hash(s.Body));
        var evaluation = MakeEvaluation(s.Operation, subject, s.Policy, s.Partner, s.Cut with { View = view }, input, null);
        await CheckException(s, command.ExceptionId, reference, evaluation.Outcome, ct);
        var delta = ParseAmount(subject.ExposureDeltaPolicyAmount!);
        if (delta.Coefficient.Sign < 0) throw Error("SALES_REDUCTION_REQUIRED");
        var slices = await BuildSlices(s, heads, ct);
        if (!CreditAmount.Sum(slices.Select(x => ParseAmount(x.Delta))).Equals(delta)) throw Error("RESERVATION_DELTA_UNPROVEN");
        var id = s.Operation;
        foreach (var item in slices)
        {
            var key = SliceId(id, item.LineageId);
            changes.Add(new(Guid.NewGuid(), key, 1, null, item.LineageId, item.PredecessorId, "RESERVED",
                item.Delta != "0", s.Policy.PolicyCurrency, item.Target, item.Delta, reference));
        }
        var reservation = Stamp(new(id, "1", "RESERVED", subject, observed.PolicyRef, reference,
            subject.ExposureDeltaPolicyAmount!, evaluation.ExpiresAt, command.ExceptionId, slices, Frontier(s), ""));
        return await Save(s, "RESERVED", ct, reservation, evaluation: new(evaluation, view),
            change: new([], changes.ToArray(), s.Cut.Directory!.Body.Revision, superseded));
    }

    private async Task<CreditSliceV1[]> BuildSlices(Session s, CreditLineageRevisionV1[] heads, CancellationToken ct,
        bool reduction = false)
    {
        var native = await OrderSourceFacts.ReadNative(db, s.Order.OrderId, ct) ?? throw GlSourceWireV1.Hidden();
        var result = new List<CreditSliceV1>();
        var targets = s.Cut.Directory!.Body.SalesTargets;
        if (targets is not null && (targets.Any(x => x?.Schedule is null || x.Target is null)
            || targets.Select(x => x.Schedule).Distinct().Count() != targets.Length
            || targets.Any(t => !s.Sales.Orders.Any(o => o.Schedules.Contains(t.Schedule)))))
            throw Error("SALES_ALLOCATION_UNPROVEN");
        foreach (var line in native.Lines.Where(x => !x.Deleted))
        {
            var stages = heads.Where(x => x.Schedule.LineId == line.Id).ToArray();
            if (stages.Length == 0 || line.Terms.Amount is null || line.Terms.CurrencyCode != s.Policy.PolicyCurrency)
                throw Error("ORDER_SOURCE_UNPROVEN");
            var current = CreditAmount.Sum(stages.Select(x => ParseAmount(x.CommittedAmount)));
            var amount = ParseAmount(line.Terms.Amount);
            var allocations = targets?.Where(x => x.Schedule.OrderId == s.Order.OrderId && x.Schedule.LineId == line.Id)
                .ToDictionary(x => x.Schedule, x => x.Target) ?? [];
            if (reduction && allocations.Count == 0) throw Error("SALES_ALLOCATION_UNPROVEN");
            if (allocations.Count != 0)
            {
                if (allocations.Count != stages.Length || stages.Any(x => !allocations.ContainsKey(x.Schedule))
                    || allocations.Values.Any(x => x.Currency != s.Policy.PolicyCurrency)) throw Error("SALES_ALLOCATION_UNPROVEN");
                try
                {
                    if (!CreditAmount.Sum(allocations.Values.Select(x => CreditAmount.Parse(x.Amount, CreditAmountProfile.NonNegative)))
                            .Equals(amount)) throw Error("SALES_ALLOCATION_UNPROVEN");
                }
                catch (FormatException) { throw Error("SALES_ALLOCATION_UNPROVEN"); }
            }
            foreach (var stage in stages)
            {
                var target = stage.CommittedAmount;
                if (reduction || s.Intent.Action != "SHIP_AUTHORIZE")
                {
                    if (allocations.Count != 0) target = allocations[stage.Schedule].Amount;
                    else if (stages.Length == 1) target = line.Terms.Amount;
                    else if (!current.Equals(amount)) throw Error("SALES_ALLOCATION_UNPROVEN");
                }
                var delta = ParseAmount(target).Subtract(ParseAmount(stage.CommittedAmount));
                if (!reduction && delta.Coefficient.Sign < 0) throw Error("SALES_REDUCTION_REQUIRED");
                result.Add(new(line.Id, stage.Schedule.ScheduleId, stage.Schedule.Quantity, target, stage.LineageId, stage.Id,
                    delta.ToFieldString(CreditAmountProfile.Signed)));
            }
        }
        return result.ToArray();
    }

    private static Guid SliceId(Guid reservation, Guid lineage) =>
        CreditExposureDirectoryV1.StableId("RESERVATION_SLICE", new { reservation, lineage });

    private static CreditReservationRevisionV1[] Retire(Session s, CreditReservationV1 reservation, string status)
    {
        var heads = Active(s);
        return reservation.Slices.Select(slice =>
        {
            var current = heads.SingleOrDefault(x => x.ReservationId == SliceId(reservation.Id, slice.LineageId));
            if (current is null || current.LineageRevisionId != slice.PredecessorId || current.SourceRef != reservation.EvaluationRef
                || current.Delta != slice.Delta || current.TargetAmount != slice.Target) throw Error("RESERVATION_TERMINAL", 409);
            return current with { Id = Guid.NewGuid(), PredecessorId = current.Id, Revision = 2, Status = status, Countable = false };
        }).ToArray();
    }

    private static CreditExposureViewV1 WithoutOwnDelta(Session s, CreditReservationV1 own)
    {
        var view = s.Cut.View;
        if (s.Policy.ExposureRules.Single(x => x.Kind == "ACTIVE_CREDIT_RESERVATION").Treatment != "INCLUDE") return view;
        CreditSafeMoneyV1 Subtract(CreditSafeMoneyV1 source) => CreditSafeMoneyV1.Known(s.Policy.PolicyCurrency,
            ParseAmount(source.Value!.Amount).Subtract(ParseAmount(own.Delta)).ToFieldString(CreditAmountProfile.Signed));
        var adjusted = view with
        {
            Digest = null, TotalExposure = Subtract(view.TotalExposure), ActiveReservedDelta = Subtract(view.ActiveReservedDelta),
            Deduction = new(view.Digest!, own.Id, own.ETag, own.Delta)
        };
        return adjusted with { Digest = Digest("FIN-CREDIT/1/CUT-EXCLUDING-RESERVATION", adjusted) };
    }

    public Task<CreditWriteResultV1> ReleaseAsync(Guid context, Guid id, CreditCommandV1 command, string? etag, CancellationToken ct)
        => Write(context, $"{ReservationRoute}/{id:D}/release", command.CommandId, command, etag, ReserveAction,
            (ledger, _, token) => OriginalIntent(ledger, id, "reservation", token), (s, token) =>
            {
                var old = s.Intent.Prior!.Result.Reservation!;
                if (old.State != "RESERVED" || old.Id != id) throw Error("RESERVATION_TERMINAL", 409);
                Match(etag, old.ETag);
                if (s.Cut.Directory is null || s.Cut.View.Completeness != "COMPLETE") throw Error("EXPOSURE_UNKNOWN");
                var state = Expired(old) ? "EXPIRED" : "RELEASED";
                return Save(s, state, token, Stamp(old with { State = state, Revision = "2" }),
                    change: new([], Retire(s, old, state), s.Cut.Directory.Body.Revision));
            }, ct);

    private bool Expired(CreditReservationV1 value) => !Utc(value.ExpiresAt, out var until) || until <= clock.GetUtcNow();
}
