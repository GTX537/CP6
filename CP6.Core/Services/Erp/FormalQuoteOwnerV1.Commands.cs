using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Entity.DTOs.Erp;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;

namespace CP6.Core.Services.Erp;

public sealed partial class FormalQuoteOwnerV1
{
    private static string Permission(QuoteCommandV1 command)
    {
        if (command == null || command.OperationId == Guid.Empty || command.QuoteId == Guid.Empty ||
            command.Corrections is { } corrections && (command.Action != "SEAL" || corrections.Length is 0 or > 200 ||
                corrections.Any(item => item == null || item.ReferenceId == Guid.Empty || item.CorrectionKey == Guid.Empty ||
                    !Hash(item.OriginalDigest) || !Code(item.Reason, 500)) ||
                corrections.Select(item => item.ReferenceId).Distinct().Count() != corrections.Length ||
                corrections.Select(item => item.CorrectionKey).Distinct().Count() != corrections.Length) ||
            !Code(command.Reason, 500) || (command.Body != null) != (command.Action is "CREATE" or "SAVE") ||
            command.LegacyNo != null && (command.Action != "CREATE" || !Code(command.LegacyNo, 20)) ||
            command.Context != null && command.Action != "SAVE" ||
            (command.Engineering != null) != (command.Action == "SUBMIT") ||
            (command.Action == "COPY" ? command.CopyFrom == null || command.CopyVersion is null or <= 0 ||
                command.CopyFrom == Guid.Empty || command.CopyFrom == command.QuoteId :
                command.CopyFrom != null || command.CopyVersion != null) ||
            (command.SubmissionId != null) != (command.Action is "RECEIVE" or "APPLY") ||
            (command.DecisionId != null) != (command.Action is "RECEIVE" or "APPLY") ||
            command.SubmissionId == Guid.Empty || command.DecisionId == Guid.Empty ||
            command.Action == "CREATE" && command.IfMatch != null) throw Invalid("QUOTE_COMMAND_INVALID", 400);
        return command.Action switch
        {
            "CREATE" or "COPY" => "add",
            "SAVE" or "SUBMIT" or "REVISE" or "WITHDRAW" => "edit",
            "RECEIVE" or "APPLY" or "SEAL" => "confirm",
            _ => throw Invalid("QUOTE_COMMAND_INVALID", 400)
        };
    }

    public Task<QuoteReceiptV1> ExecuteAsync(QuoteCommandV1 input, CancellationToken ct = default)
    {
        var command = OperationsOwnerV1.Freeze(input);
        var action = Permission(command);
        return Run(action, true, async (access, store, token) =>
        {
            await store.Hold("operation", command.OperationId, token);
            if (await store.Operation(command.OperationId, token) is { } existing)
            {
                if (existing.Actor != access.ActorId) throw Missing();
                var replay = await Visible(access, existing, token);
                if (!MainOwnerOperationJournalV1.Encode(existing.Command).AsSpan().SequenceEqual(MainOwnerOperationJournalV1.Encode(command)))
                    throw Invalid("ORIGINAL_OPERATION_INPUT_CONFLICT", 409);
                return replay;
            }
            foreach (var root in new[] { command.QuoteId, command.CopyFrom ?? command.QuoteId }.Distinct().Order())
                await store.Hold("root", root, token);
            var current = await store.Head(command.QuoteId, token);
            QuoteStateV1 next;
            if (command.Action is "CREATE" or "COPY")
            {
                if (current != null)
                {
                    await Visible(access, current, token);
                    throw Invalid("QUOTE_ROOT_EXISTS", 409);
                }
                next = await Create(access, store, command, token);
            }
            else
            {
                var head = await Visible(access, current, token);
                if (command.Action == "SEAL" && await store.SealedBusiness(command, token) is { } original)
                {
                    var prior = await Visible(access, original, token);
                    return await store.Append(access, command, prior.State, Now, token, replay: true);
                }
                Match(head, command.IfMatch);
                next = await Transition(access, store, head.State, command, token);
                next = next with { Revision = checked(head.State.Revision + 1), ParentDigest = Digest(head.State) };
            }
            await RequireScope(access, next.Body, token);
            if (!await access.CanAccessEstimateDraft(next.Creator, next.Department, token)) throw Missing();
            return await store.Append(access, command, next, Now, token);
        }, ct);
    }

    private static bool HasSelections(QuoteBodyV1 body) => body.Customer != null ||
        body.Lines.Any(line => line.Product != null || line.PriceRef != null || line.Estimate != null);

    private async Task<QuoteStateV1> Create(OperationsAccessV1 access, FormalQuoteStoreV1 store,
        QuoteCommandV1 command, CancellationToken ct)
    {
        QuoteBodyV1 body;
        QuotationDto? observed = null;
        if (command.CopyFrom is { } parent)
        {
            var source = await Visible(access, await store.Version(parent, command.CopyVersion!.Value, ct), ct);
            Match(source, command.IfMatch);
            var old = source.State.Body;
            var keys = old.Lines.ToDictionary(line => line.LineId, _ => Guid.NewGuid());
            body = old with
            {
                OfferKey = command.QuoteId.ToString("D"), Customer = null, ValidUntilUtc = null,
                EngineeringLineId = old.EngineeringLineId is { } lineId ? keys[lineId] : null,
                Lines = old.Lines.Select(line => line with
                {
                    LineId = keys[line.LineId], Product = null, PriceSource = null, PriceRef = null,
                    Estimate = null, UnitPrice = null, PriceReason = null, ZeroPriceReason = null
                }).ToArray()
            };
        }
        else
        {
            body = Draft(command.Body!);
            if (HasSelections(body)) throw Invalid("QUOTE_SELECTION_REQUIRED");
            await RequireScope(access, body, ct);
            if (command.LegacyNo != null)
            {
                if (legacy == null || access.Authorities.Any(item => item.Resource == Resource && item.Scope != 5)) throw Missing();
                await db.Database.ExecuteSqlRawAsync("""LOCK TABLE "T_Quotation", "T_QuotationCalc", "T_QuotationDetail" IN SHARE MODE""", ct);
                observed = await legacy.GetByNoAsync(command.LegacyNo) ?? throw Missing();
                if (observed.BaseCd != body.BaseCd || observed.StaffCd != body.StaffCd) throw Missing();
            }
        }
        return new(db.CurrentTenantId, scope.EnvironmentId, Mode, command.QuoteId, 1, 0, "DRAFT", access.ActorId,
            access.EstimateDepartmentId, access.ActorId, body, observed, null, null, null, null,
            command.CopyFrom, command.CopyVersion, null);
    }

    private async Task<QuoteStateV1> Transition(OperationsAccessV1 access, FormalQuoteStoreV1 store, QuoteStateV1 state,
        QuoteCommandV1 command, CancellationToken ct)
    {
        if (command.Action == "REVISE" && state.Phase == "SEALED")
            return state with { Phase = "DRAFT", Review = null, Version = null, Editor = access.ActorId };
        if (command.Action == "SAVE")
        {
            var body = Draft(command.Body!);
            Editable(state, body);
            await RequireScope(access, body, ct);
            QuoteObservationV1? selected = null;
            if (command.Context != null || HasSelections(body))
            {
                var prepared = await Prepare(access, state, body, ct);
                VerifyTicket(access, state, body, command.Context, prepared.Observation);
                selected = prepared.Observation;
            }
            return state with { Phase = "DRAFT", Editor = access.ActorId, Body = body, Sources = selected?.Sources,
                Watermark = selected?.Watermark, Review = null };
        }
        if (command.Action == "WITHDRAW" && state is { Phase: "REVIEW", Review: { } pending })
            return state with { Phase = "WITHDRAW_PENDING", Review = approval.Withdraw(access, state, pending, command, Now) };
        if (command.Action == "RECEIVE" && state is { Phase: "REVIEW" or "WITHDRAW_PENDING", Review: { } open })
        {
            if (open.SubmissionId != command.SubmissionId) throw Missing();
            var received = await approval.Receive(access, state, command.DecisionId!.Value, ct);
            return state with { Phase = "DECIDED", Review = received };
        }
        if (command.Action == "APPLY" && state is { Phase: "DECIDED", Review: { } decided })
        {
            if (decided.DecisionId != command.DecisionId || decided.SubmissionId != command.SubmissionId) throw Missing();
            var applied = await approval.Apply(access, state, command.OperationId, Now, ct);
            return state with { Phase = applied.Decision!, Review = applied };
        }
        var submit = command.Action == "SUBMIT" && state.Phase == "DRAFT";
        if (!submit && !(command.Action == "SEAL" && state.Phase == "APPROVED")) throw Invalid("QUOTE_PHASE_CONFLICT", 409);
        if (state.Sources == null || state.Watermark == null) throw Invalid("QUOTE_SOURCES_REQUIRED");
        var checkedSources = await Prepare(access, state, state.Body, ct);
        if (Digest(checkedSources.Observation.Sources) != Digest(state.Sources) ||
            checkedSources.Observation.Watermark != state.Watermark) throw Invalid("QUOTE_SOURCE_STALE", 412);
        var previous = state.VersionNo == 0 ? null :
            (await Visible(access, await store.Version(state.QuoteId, state.VersionNo, ct), ct)).State.Version;
        var number = checked(state.VersionNo + 1);
        if (command.Corrections != null && previous == null) throw Invalid("EST_CORRECTION_MISMATCH");
        var held = state.Body.Lines.Any(line => line.Estimate != null) || command.Corrections != null
            ? await (estimates ?? throw Unavailable()).HoldQuoteBasis(access, state, number, ct) : null;
        if (!submit) await approval.Recheck(access, state, ct);
        var reference = submit ? command.Engineering! :
            new QuoteEngineeringV1(state.Review!.Engineering.Policy, state.Review.Engineering.Proof);
        var confirmed = await Prepare(access, state, state.Body, ct);
        if (Digest(confirmed.Observation) != Digest(checkedSources.Observation)) throw Invalid("QUOTE_SOURCE_STALE", 412);
        var technical = await Technical(access, confirmed, reference, submit ? "REVIEW" : "SEAL", ct);
        access.AtCommit(_ =>
        {
            Calculate(state.Body, state.Sources, Now);
            return Task.CompletedTask;
        });
        if (submit)
            return state with { Phase = "REVIEW", Review = approval.Start(access, state, technical, command, Now) };

        var content = new QuoteVersionV1(state.QuoteId, number, previous?.Content.VersionNo, state.Body, state.Sources,
            state.Watermark, confirmed.Totals, state.Review!, technical, held?.Disclosures ?? [], Mode, Now, access.ActorId);
        var digest = Digest(content);
        var sealedVersion = held == null ? new QuoteSealedV1(content, digest, [], []) :
            await held.Record(content, digest, previous, command, ct);
        return state with { Phase = "SEALED", VersionNo = number, Version = sealedVersion };
    }
}
