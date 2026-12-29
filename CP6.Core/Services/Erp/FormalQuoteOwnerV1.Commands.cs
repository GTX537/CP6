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

    private sealed class QuoteHeadChanged : InvalidOperationException { }

    private static async Task HoldHead(FormalQuoteStoreV1 store, Guid root, string? expected, CancellationToken ct)
    {
        await store.Hold("root", root, ct);
        if ((await store.Head(root, ct))?.Receipt.ETag != expected) throw new QuoteHeadChanged();
    }

    public Task<QuoteReceiptV1> ExecuteAsync(QuoteCommandV1 input, CancellationToken ct = default)
    {
        var command = OperationsOwnerV1.Freeze(input);
        var action = Permission(command);
        return Run("query", true, async (access, store, token) =>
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
            // 原键仍可恢复。绑定后不能绕过认领与首条发布，旧单不进入来源协议。
            if (command.Action is "SAVE" or "COPY" or "SEAL" &&
                await store.Registered(command.CopyFrom ?? command.QuoteId, token))
            {
                var target = command.CopyFrom ?? command.QuoteId;
                await Visible(access, await store.Head(target, token), token);
                throw QuoteIssueStoreV1.Required();
            }
            // 操作键和封存业务键只串行去重。命中原件只需当前可读，后续新写另取动作和字段授权。
            if (command.Action == "SEAL")
            {
                await store.Hold("seal", command.QuoteId, token);
                if (await store.SealedBusiness(command, token) is { } original)
                {
                    if (original.Actor != access.ActorId) throw Missing();
                    var prior = await Visible(access, original, token);
                    if (Digest(original.Command with { OperationId = command.OperationId }) != Digest(command))
                        throw Invalid("ORIGINAL_OPERATION_INPUT_CONFLICT", 409);
                    return await store.Append(access, command, prior.State, Now, token, replay: true);
                }
            }
            access = await access.ActionAsync(Resource, action, token);
            access.RequireAmountWrite();
            access.RequirePriceWrite();
            if (!CanReadPrices(access) || !await access.HasEstimateDraftScope(token)) throw Missing();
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
                Match(head, command.IfMatch);
                if (command.Action == "REVISE" && head.State.Phase == "SEALED" &&
                    await store.Registered(command.QuoteId, token))
                {
                    var negotiate = await access.ActionAsync(Resource, "negotiate", token);
                    if (!CanReadPrices(negotiate) ||
                        !await negotiate.CanAccessEstimateDraft(head.State.Creator, head.State.Department, token))
                        throw Missing();
                    if ((await store.LatestSeal(command.QuoteId, token))?.Receipt.ETag != head.ETag)
                        throw Invalid("QUOTE_STALE", 412);
                }
                next = await Transition(access, store, head.State, command, token);
                next = next with { Revision = checked(head.State.Revision + 1), ParentDigest = Digest(head.State) };
            }
            if (!await access.CanAccessEstimateDraft(next.Creator, next.Department, token)) throw Missing();
            if (command.Action != "SEAL")
                await HoldHead(store, command.QuoteId, current?.Receipt.ETag, token);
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
        QuoteLegacyFieldsV1? extra = null;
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
            await RequireScope(access, body, ct);
        }
        else
        {
            body = Draft(command.Body!);
            if (HasSelections(body)) throw Invalid("QUOTE_SELECTION_REQUIRED");
            await RequireScope(access, body, ct);
            if (command.LegacyNo != null)
            {
                if (legacy == null || access.Authorities.Any(item => item.Resource == Resource && item.Scope != 5)) throw Missing();
                await db.Database.ExecuteSqlRawAsync("""LOCK TABLE "T_Quotation", "T_QuotationCalc", "T_QuotationDetail", "T_EstimateCalc" IN SHARE MODE""", ct);
                observed = await legacy.GetByNoAsync(command.LegacyNo) ?? throw Missing();
                if (observed.BaseCd != body.BaseCd || observed.StaffCd != body.StaffCd) throw Missing();
                var row = await db.Quotations.AsNoTracking().AsSplitQuery()
                    .Include(q => q.Calcs.Where(c => !c.IsDeleted))
                    .Include(q => q.Details.Where(d => !d.IsDeleted))
                    .SingleAsync(q => q.QtnNo == command.LegacyNo && !q.IsDeleted, ct);
                extra = new(row.QtnNo, row.QtnNoMain, row.QtnNoBranch, row.AcceptedContentSha256,
                    row.Calcs.OrderBy(c => c.QtnCalcNo, StringComparer.Ordinal)
                        .Select(c => new QuoteLegacyCalcV1(c.QtnNo, c.QtnCalcNo, c.FscManagementNo)).ToArray(),
                    row.Details.OrderBy(d => d.DetailNo)
                        .Select(d => new QuoteLegacyLineV1(d.QtnNo, d.DetailNo, d.QtnCalcNo)).ToArray());
            }
        }
        return new(db.CurrentTenantId, scope.EnvironmentId, Mode, command.QuoteId, 1, 0, "DRAFT", access.ActorId,
            access.EstimateDepartmentId, access.ActorId, body, observed, null, null, null, null,
            command.CopyFrom, command.CopyVersion, null, extra);
    }

    private async Task<QuoteStateV1> Transition(OperationsAccessV1 access, FormalQuoteStoreV1 store, QuoteStateV1 state,
        QuoteCommandV1 command, CancellationToken ct, OfferSealPlan? offer = null)
    {
        if (command.Action == "REVISE" && state.Phase == "SEALED")
            return state with { Phase = "DRAFT", Review = null, Version = null, Editor = access.ActorId,
                Sources = null, Watermark = null, SelectionExpiresAt = null };
        if (command.Action == "REVISE" && state.Phase is "APPROVED" or "DECIDED" &&
            state.Review?.Decision == "APPROVED")
        {
            // 主动放弃本稿批准。原决定和应用原件留在前序修订，下一稿必须重新选源和送审。
            return state with { Phase = "DRAFT", Review = null, Editor = access.ActorId,
                Sources = null, Watermark = null, SelectionExpiresAt = null };
        }
        if (command.Action == "SAVE")
        {
            var body = Draft(command.Body!);
            Editable(state, body);
            await RequireScope(access, body, ct);
            QuoteObservationV1? selected = null;
            DateTimeOffset? expiresAt = null;
            if (command.Context != null || HasSelections(body))
            {
                var prepared = await Prepare(access, state, body, ct);
                var basis = await CheckEstimates(access, state, body, ct);
                expiresAt = VerifyTicket(access, state, body, command.Context, prepared.Observation, basis);
                selected = prepared.Observation;
            }
            return state with { Phase = "DRAFT", Editor = access.ActorId, Body = body, Sources = selected?.Sources,
                Watermark = selected?.Watermark, SelectionExpiresAt = expiresAt, Review = null };
        }
        if (command.Action == "WITHDRAW" && state is { Phase: "REVIEW", Review: { } pending })
            return state with { Phase = "WITHDRAW_PENDING", Review = approval.Withdraw(access, state, pending, command, Now) };
        if (command.Action == "RECEIVE" && state is { Phase: "REVIEW" or "WITHDRAW_PENDING", Review: { } open })
        {
            if (open.SubmissionId != command.SubmissionId) throw Missing();
            var received = await approval.Receive(access, state, command.DecisionId!.Value, ct);
            return state with { Phase = "DECIDED", Review = received };
        }
        var apply = command.Action == "APPLY" && state.Phase == "DECIDED";
        if (apply && state.Review is { } decided)
        {
            if (decided.DecisionId != command.DecisionId || decided.SubmissionId != command.SubmissionId) throw Missing();
            if (decided.Decision != "APPROVED")
            {
                var refusal = await approval.Apply(access, state, command.OperationId, Now, ct);
                return state with { Phase = refusal.Decision!, Review = refusal };
            }
        }
        var submit = command.Action == "SUBMIT" && state.Phase == "DRAFT";
        if (!submit && !apply && !(command.Action == "SEAL" && state.Phase == "APPROVED")) throw Invalid("QUOTE_PHASE_CONFLICT", 409);
        if (state.Sources == null || state.Watermark == null) throw Invalid("QUOTE_SOURCES_REQUIRED");
        RequireLiveSelection(access, state.SelectionExpiresAt);
        var checkedSources = await Prepare(access, state, state.Body, ct, offer?.Validation);
        if (Digest(checkedSources.Observation.Sources) != Digest(state.Sources) ||
            checkedSources.Observation.Watermark != state.Watermark) throw Invalid("QUOTE_SOURCE_STALE", 412);
        var previous = state.VersionNo == 0 ? null :
            (await Visible(access, await store.Version(state.QuoteId, state.VersionNo, ct), ct)).State.Version;
        var number = checked(state.VersionNo + 1);
        if (command.Corrections != null && previous == null) throw Invalid("EST_CORRECTION_MISMATCH");
        var applied = apply ? await approval.Apply(access, state, command.OperationId, Now, ct) : null;
        if (!submit && !apply) await approval.Recheck(access, state, ct);
        var reference = submit ? command.Engineering! :
            new QuoteEngineeringV1(state.Review!.Engineering.Policy, state.Review.Engineering.Proof);
        var technical = await Technical(access, checkedSources, reference, submit || apply ? "REVIEW" : "SEAL", ct);
        var held = await CheckEstimates(access, state, state.Body, ct, command.Corrections != null);
        if (applied != null) return state with { Phase = applied.Decision!, Review = applied };
        if (submit)
            return state with { Phase = "REVIEW", Review = await approval.Start(access, state, technical, command, Now, ct) };

        await HoldHead(store, state.QuoteId, command.IfMatch, ct);
        var content = new QuoteVersionV1(state.QuoteId, number, previous?.Content.VersionNo, state.Body, state.Sources,
            state.Watermark, checkedSources.Totals, state.Review!, technical, held?.Disclosures ?? [], Mode, Now, access.ActorId,
            offer?.Validation.Mapping?.RenewalId);
        var digest = Digest(content);
        if (offer != null)
        {
            var candidate = state with { Phase = "SEALED", Revision = state.Revision + 1, ParentDigest = Digest(state),
                VersionNo = number, Version = new(content, digest, [], []) };
            var proposed = new FormalQuoteStoreV1.Original(access.ActorId, command,
                new(command.OperationId, "SEAL", Digest(command), FormalQuoteStoreV1.Tag(candidate), candidate),
                access.ReadScopeVersion, Now);
            var chain = await store.Trace(proposed, ct, proposed: true);
            await approval.RecheckSealed(access, store, chain, candidate, ct);
            await offer.Verify(technical, ct);
        }
        var sealedVersion = held == null ? new QuoteSealedV1(content, digest, [], []) :
            await held.Record(content, digest, previous, command, ct);
        return state with { Phase = "SEALED", VersionNo = number, Version = sealedVersion };
    }
}
