using System.Security.Cryptography;
using CP6.Core.Services.ErpIntegration;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;

namespace CP6.Core.Services.Erp;

public sealed partial class FormalQuoteOwnerV1
{
    private sealed record OfferSession(OperationsAccessV1 Access, PartnerValidation Validation,
        FormalQuoteStoreV1 Store, QuoteIssueStoreV1 Offers)
    {
        internal Guid? LockedNewCommand { get; set; }
        internal ScopeAuthorizationSnapshotV1? ScopeSnapshot { get; init; }
        internal bool HiddenPreviewCollision { get; set; }
    }

    internal sealed class OfferRolledBack(Guid commandKey, OrderPriceCorrectionException refusal)
        : Exception(refusal.Message, refusal)
    {
        internal Guid CommandKey { get; } = commandKey;
        internal OrderPriceCorrectionException Refusal { get; } = refusal;
    }

    private sealed record OfferSealPlan(PartnerValidation Validation, Func<EngineeringQuoteDecisionV1, CancellationToken, Task> Verify);
    private sealed record OfferEvidence(QuoteOfferBindingV1 Binding, CommercialIntakeService.PreparedQuote? Publication);

    private enum IntentAccess { None, Read, Write }

    private async Task<T> OfferRun<T>(Func<OfferSession, CancellationToken, Task<T>> execute, CancellationToken ct,
        bool document = false, IntentAccess intent = IntentAccess.None)
    {
        if (!authority.Owns(db) || !scope.Owns(db) || Mode != "REAL") throw Unavailable();
        Guid? rolledBack = null;
        async Task<T> Attempt()
        {
            // 整笔重试可能在取锁前失败，不能沿用上一笔的查空或回滚结论。
            rolledBack = null;
            OfferSession? session = null;
            var validation = new PartnerValidation(db);
            try
            {
                return await authority.ExecuteOfferAsync(validation, async (access, token) =>
                {
                    if (!access.OwnsContext(db) || access.HoldsWriteFence != (intent != IntentAccess.Read))
                        throw BpUseScopeGate.LockUnproven();
                    await EngineeringQuoteStoreV1.RequireCommitted(db, token);
                    var lease = await scope.AcquireAsync(token);
                    access.AtCommit(last => scope.ValidateAsync(lease, last));
                    if (document) await RequireDocumentAccess(access, token);
                    else if (intent != IntentAccess.None) await RequireIntentRead(access, token);
                    else await RequireDisclosure(access, null, token);
                    session = new(access, validation, new(db, scope.EnvironmentId, Mode, protection),
                        new(db, scope.EnvironmentId, Mode, protection)) { ScopeSnapshot = lease.Snapshot };
                    return await execute(session, token);
                }, ct, write: intent != IntentAccess.Read);
            }
            catch (Exception error) when (session?.LockedNewCommand is Guid key &&
                error is OrderPriceCorrectionException { Message: not "OPERATIONS_OUTCOME_UNKNOWN" } or
                    QuoteHeadChanged or ScopeAuthorizationExceptionV1 or CommercialProtocolException)
            {
                // 写事务边界将进入提交或回滚失败统一包装为未知。先保留原异常供 40001 整笔重试。
                rolledBack = key;
                throw;
            }
        }
        try { return await RunOfferAttempts(Attempt, ct); }
        catch (ScopeAuthorizationExceptionV1 error) when (HiddenScope(error)) { throw Missing(); }
        catch (OrderPriceCorrectionException error) when (rolledBack is Guid key)
        { throw new OfferRolledBack(key, error); }
    }

    private static async Task<T> RunOfferAttempts<T>(Func<Task<T>> attempt, CancellationToken ct)
    {
        try { return await EngineeringIterationService.RetrySerialization(attempt, ct); }
        catch (QuoteHeadChanged) { throw Invalid("QUOTE_STALE", 412); }
        catch (OrderPriceCorrectionException error) when (error.Status is 401 or 403 or 404 ||
            error.Message == "OWNER_SCOPE_MAPPING_UNAVAILABLE") { throw Missing(); }
        catch (ScopeAuthorizationExceptionV1 error) when (error.Status is 401 or 403 or 404) { throw Missing(); }
        catch (CommercialProtocolException error) when (error.Code is "FORBIDDEN" or "REQUEST_NOT_AVAILABLE") { throw Missing(); }
        catch (CommercialProtocolException error) when (error.Code is "CONFLICT" or "QTN_SAME_VERSION_CONTENT_CONFLICT" or "INCOMPLETE")
        { throw Invalid(error.Code, 409); }
        catch (CommercialProtocolException error) when (error.Code == "LOCK_PLAN_UNPROVEN") { throw BpUseScopeGate.LockUnproven(); }
        catch (CommercialProtocolException) { throw Unavailable(); }
    }

    private async Task<OperationsAccessV1> OfferAction(OfferSession session, string action, QuoteStateV1 state, CancellationToken ct)
    {
        var access = session.Access;
        await RequireDisclosure(access, state, ct);
        if (action == "COPY")
        {
            await access.ActionAsync(Resource, "copy", ct);
            await access.ActionAsync(Resource, "create", ct);
        }
        if (action == "SEAL") await access.ActionAsync(Resource, "version.seal", ct);
        var write = await access.ActionAsync(Resource, action switch { "SEAL" => "confirm", "COPY" => "add", _ => "edit" }, ct);
        write.RequireAmountWrite();
        write.RequirePriceWrite();
        if (!CanReadPrices(write) || !await write.CanAccessEstimateDraft(state.Creator, state.Department, ct)) throw Missing();
        return write;
    }

    private async Task<OfferEvidence> HoldOffer(OfferSession session, OperationsAccessV1 write, QuoteStateV1 state,
        QuoteBodyV1 body, QuoteOfferBindingV1? saved, bool seal, CancellationToken ct, Guid? renewal = null)
    {
        var creation = await session.Store.Creation(state.QuoteId, ct) ?? throw Missing();
        var origin = creation.Origin ?? throw QuoteIssueStoreV1.Required();
        if (renewal != null && (!origin.IsIntake || renewal == Guid.Empty)) throw Invalid("QUOTE_COMMAND_INVALID", 400);
        var original = saved?.Authority ?? origin;
        if (creation.Command.LegacyNo != null || creation.Command.Action is not ("CREATE" or "COPY") ||
            creation.Command.Action == "COPY" && saved == null || origin.Creation != creation.Command.OperationId ||
            origin.Creator != creation.Actor || origin.Quote != state.QuoteId || origin.Tenant != db.CurrentTenantId ||
            origin.Environment != scope.EnvironmentId || origin.Mode != Mode || origin.Legal != body.LegalEntityKey ||
            origin.Offer != body.OfferKey || origin.Customer != body.Customer?.Id || origin.Customer == Guid.Empty ||
            origin.ReasonDigest != Digest(body.ManualOriginReason) ||
            origin.ReasonDigest != Digest(creation.Receipt.State.Body.ManualOriginReason) ||
            origin.Offer != creation.Receipt.State.Body.OfferKey || origin.Legal != creation.Receipt.State.Body.LegalEntityKey ||
            origin.IsManual && origin.Digest != Digest(creation.Receipt.State.Body) || !origin.IsManual && !origin.IsIntake ||
            saved != null && saved.Origin != origin) throw Invalid("SOURCE_BINDING_CONFLICT", 409);
        if (commercial is not IQuotePartnerOriginV1 origins || partners == null) throw Unavailable();
        var validation = session.Validation;
        var access = session.Access;
        CommercialIntakeService.QuoteSource? held = null;
        CommercialRouteV1? route = null;
        CommercialIntakeService.PreparedQuote? publication = null;
        if (origin.IsIntake)
        {
            if (intake is not CommercialIntakeService service) throw Unavailable();
            held = await service.HoldQuoteAsync(db, Native, write, origin, creation, validation, ct) ?? throw Unavailable();
            // 选源、保存和另号复制都要先核实冻结路由，不能把暂缺的路由永久绑定到要约。
            route = await service.QuoteRoute(db, Native, write, held, ct) ?? throw Unavailable();
            if (seal)
            {
                if (saved?.Route != route) throw Unavailable();
                var publisher = new QuoteResultPublisherV1(db, session.Offers);
                var before = await publisher.Head(state.QuoteId, ct);
                if ((before == null) != (state.VersionNo == 0)) throw Invalid("INCOMPLETE", 409);
                publication = await service.HoldQuotePublication(db, Native, write, held, route, state, before, ct);
                access.AtCommit(publication.Verify);
            }
            access.AtCommit(async last =>
            {
                await held.Recheck(last);
                if (await service.QuoteRoute(db, Native, write, held, last) != route) throw Unavailable();
            });
        }
        var binding = new QuoteOfferBindingV1(origin, original, route, held?.Request, held?.Result);
        if (saved != null && saved != binding) throw Invalid("SOURCE_BINDING_CONFLICT", 409);
        await BpUseScopeGate.RequireBeforeEstimateAndQuoteAsync(db, ct);
        await BpUseScopeGate.LockAsync(db, origin.Legal, false, ct);
        if (held != null)
        {
            var customer = state.Sources?.CustomerKey;
            if (customer == null)
            {
                var reader = await write.SourceAsync(OperationsOwnerV1.BusinessPartner, ct);
                var identity = await BusinessPartnerIdentityOwnerV1.HoldExactAsync(db, reader,
                    new(BusinessPartnerIdentityOwnerV1.Owner, origin.Customer, body.Customer!.Version, body.Customer.Digest), ct);
                if (!identity.SourcePresent || !identity.IsCurrent) throw Missing();
                customer = (await db.BusinessPartners.AsNoTracking().Where(b => b.TenantId == origin.Tenant && b.Id == origin.Customer)
                    .Select(b => b.BpCd).SingleOrDefaultAsync(ct))?.TrimEnd() ?? throw Missing();
            }
            var mapping = await partners.HoldQuoteMapping(write, Native, held, customer, validation, ct, renewal,
                renewalAction: seal ? "confirm" : "edit");
            if (mapping.Proof.Partner != origin.Customer) throw Missing();
            access.AtCommit(mapping.Verify);
        }
        await authority.LockQuotePartnerGraphAsync(ct);
        async Task Verify(CancellationToken last)
        {
            if (await origins.HoldOriginAsync(db, Native, original.Quote, original.Creation, last) != original)
                throw Unavailable();
        }
        await Verify(ct);
        access.AtCommit(Verify);
        validation.SourceTerms += at => { if (origin.ValidUntil <= at) throw Unavailable(); };
        return new(binding, publication);
    }

    private async Task<QuoteOfferTicketV1> SelectOffer(OfferSession session, Guid root, string tag,
        QuoteOfferLookupV1 lookup, CancellationToken ct)
    {
        var head = await Visible(session.Access, await session.Store.Head(root, ct), ct);
        Match(head, tag);
        var state = head.State;
        var body = Draft(lookup.Body);
        Editable(state, body);
        var write = await OfferAction(session, "SAVE", state, ct);
        if (body.Lines.Any(l => l.Estimate != null)) await write.ActionAsync(Resource, "costbasis.read", ct);
        var binding = await session.Offers.Binding(root, ct);
        if (binding == null && (state.VersionNo != 0 || await session.Store.Registered(root, ct))) throw QuoteIssueStoreV1.Required();
        var proof = await HoldOffer(session, write, state, body, binding, false, ct, lookup.MappingRenewalId);
        var origin = proof.Binding.Origin;
        if (lookup.Kind != origin.Kind || lookup.HandoffId != (origin.IsIntake ? origin.Id : (Guid?)null))
            throw Invalid("SOURCE_BINDING_CONFLICT", 409);
        await RequireScope(write, body, ct);
        var prepared = await Prepare(write, state, body, ct, session.Validation);
        var estimates = await CheckEstimates(write, state, body, ct);
        await HoldHead(session.Store, root, tag, ct);
        var at = await session.Validation.DatabaseTime(ct);
        session.Validation.CheckTerms = end => Calculate(body, prepared.Observation.Sources, end);
        return new(Guid.NewGuid(), write.ActorId, tag, proof.Binding, lookup with { Body = body }, prepared.Observation,
            estimates?.Disclosures ?? [], write.ReadScopeVersion, at.AddMinutes(10));
    }

    public Task<QuoteOfferSelectionV1> LookupOfferAsync(Guid root, string tag, QuoteOfferLookupV1 input, CancellationToken ct = default) =>
        OfferRun<QuoteOfferSelectionV1>(async (session, token) =>
        {
            var selected = await SelectOffer(session, root, tag, OperationsOwnerV1.Freeze(input), token);
            var o = selected.Binding.Origin;
            var context = Convert.ToBase64String(session.Offers.Seal($"lookup/{root:D}", selected));
            return new(root, tag, o.Kind, o.IsIntake ? o.Id : null, o.IntakeId, o.Customer, o.Offer, context, selected.ExpiresAt, selected.Criteria.MappingRenewalId);
        }, ct);

    private async Task<QuoteReceiptV1> SaveOffer(OfferSession session, QuoteOfferRequestV1 input, Guid operation,
        string tag, CancellationToken ct)
    {
        var root = input.QuoteId;
        var target = await Visible(session.Access, await session.Store.Head(root, ct), ct);
        await RequireDisclosure(session.Access, target.State, ct);
        QuoteOfferTicketV1 selected;
        try { selected = session.Offers.Open<QuoteOfferTicketV1>($"lookup/{root:D}", Convert.FromBase64String(input.Context!)); }
        catch (Exception error) when (error is FormatException or OrderPriceCorrectionException)
        { throw Invalid("QUOTE_CONTEXT_STALE", 412); }
        if (selected.Actor != session.Access.ActorId || selected.IfMatch != tag || selected.Criteria.MappingRenewalId != input.MappingRenewalId ||
            Digest(selected.Criteria.Body) != Digest(Draft(input.Body!))) throw Invalid("QUOTE_CONTEXT_STALE", 412);
        var actual = await SelectOffer(session, root, tag, selected.Criteria, ct);
        if (Digest(actual with { Selection = selected.Selection, ExpiresAt = selected.ExpiresAt }) != Digest(selected))
            throw Invalid("QUOTE_CONTEXT_STALE", 412);
        session.Validation.SourceTerms += at => { if (at >= selected.ExpiresAt) throw Invalid("QUOTE_CONTEXT_STALE", 412); };
        var state = (await session.Store.Head(root, ct))!.Receipt.State;
        var next = state with { Editor = session.Access.ActorId, Body = selected.Criteria.Body, Phase = "DRAFT",
            Revision = checked(state.Revision + 1), ParentDigest = Digest(state), Review = null,
            Sources = actual.Candidate.Sources, Watermark = actual.Candidate.Watermark, SelectionExpiresAt = selected.ExpiresAt };
        var command = new QuoteCommandV1(operation, root, "SAVE", tag, input.Reason, input.Body, input.Context);
        await session.Offers.Claim(selected.Binding, !await session.Store.Registered(root, ct), ct);
        await session.Offers.Select(selected, next.Revision, ct);
        session.Access.AtCommit(last => session.Offers.VerifyClaim(selected.Binding, last));
        return await session.Store.Append(session.Access, command, next, Now, ct);
    }

    private async Task<QuoteReceiptV1?> CopyOffer(OfferSession session, QuoteOfferRequestV1 input, Guid operation,
        string tag, bool preview, CancellationToken ct)
    {
        var copy = input.Copy!;
        var parent = await Visible(session.Access, await session.Store.Version(copy.Parent, copy.Version, ct), ct);
        Match(parent, tag);
        var state = parent.State;
        var write = await OfferAction(session, "COPY", state, ct);
        var binding = await session.Offers.Binding(copy.Parent, ct) ?? throw QuoteIssueStoreV1.Required();
        await session.Offers.VerifyClaim(binding, ct);
        await HoldOffer(session, write, state, state.Body, binding, false, ct);
        var command = new QuoteCommandV1(operation, input.QuoteId, "COPY", tag, input.Reason, CopyFrom: copy.Parent,
            CopyVersion: copy.Version);
        var next = await Create(write, session.Store, command, ct);
        var body = Draft(next.Body with { OfferKey = copy.OfferKey, BaseCd = copy.BaseCd, StaffCd = copy.StaffCd });
        await RequireScope(write, body, ct);
        if (body.OfferKey == state.Body.OfferKey || !await write.CanAccessEstimateDraft(next.Creator, next.Department, ct))
            throw Invalid("SOURCE_OFFER_CONFLICT", 409);
        foreach (var root in new[] { copy.Parent, input.QuoteId }.Order()) await session.Store.Hold("root", root, ct);
        if (await session.Store.Head(input.QuoteId, ct) is { } exists)
        {
            await Visible(session.Access, exists, ct);
            throw Invalid("QUOTE_ROOT_EXISTS", 409);
        }
        if ((await session.Store.Version(copy.Parent, copy.Version, ct))?.Receipt.ETag != tag) throw Invalid("QUOTE_STALE", 412);
        if (preview) return null;
        var origin = binding.Origin with { Quote = input.QuoteId, Creation = operation, Creator = write.ActorId, Offer = body.OfferKey,
            Digest = binding.Origin.IsIntake ? QuotePartnerOriginV1.IntakeDigest(Digest(body), binding.Request!.Digest, binding.Result!.Digest)
                : Digest(body) };
        var target = binding with { Origin = origin };
        var receipt = await session.Store.Append(write, command, next with { Body = body }, Now, ct, copyOrigin: origin);
        await session.Offers.Claim(target, true, ct);
        session.Access.AtCommit(last => session.Offers.VerifyClaim(target, last));
        return receipt;
    }

    public Task<QuoteOfferRequestV1> PreviewOfferAsync(string tag, QuoteOfferRequestV1 request, CancellationToken ct = default) =>
        OfferRun(async (session, token) =>
        {
            var input = OperationsOwnerV1.Freeze(request);
            ValidateOffer(input);
            if (input.Action != "COPY") throw Invalid("QUOTE_COMMAND_INVALID", 400);
            await CopyOffer(session, input, Guid.NewGuid(), tag, true, token);
            return input;
        }, ct);

    private static void ValidateOffer(QuoteOfferRequestV1 input)
    {
        if (input.QuoteId == Guid.Empty || !Code(input.Reason, 500) ||
            input.MappingRenewalId == Guid.Empty || input.Action == "COPY" && input.MappingRenewalId != null ||
            (input.Action == "SAVE") != (input.Body != null) || (input.Action == "SAVE") != (input.Context != null) ||
            (input.Action == "COPY") != (input.Copy != null) || (input.Action == "SEAL") != (input.ApprovalId != null) ||
            input.ApprovalId == Guid.Empty || input.Action is not ("SAVE" or "COPY" or "SEAL") ||
            input.Action != "SEAL" && input.Corrections != null || input.Context is { Length: 0 or > 2097152 } ||
            input.Copy is { } copy && (copy.Parent == input.QuoteId || copy.Parent == Guid.Empty || copy.Version <= 0 ||
                !Code(copy.BaseCd, 10) || !Code(copy.StaffCd, 20) || !Code(copy.OfferKey)))
            throw Invalid("QUOTE_COMMAND_INVALID", 400);
    }

    private async Task<QuoteOfferResultV1> DiscloseOffer(OfferSession session, QuoteOfferResultV1 result, CancellationToken ct)
    {
        var root = result.Request.QuoteId;
        var state = (await Visible(session.Access, await session.Store.Head(root, ct), ct)).State;
        await RequireDisclosure(session.Access, state, ct);
        var binding = await session.Offers.Binding(root, ct) ?? throw QuoteIssueStoreV1.Required();
        await session.Offers.VerifyClaim(binding, ct);
        if (binding.Origin.IsIntake)
        {
            if (partners == null || intake is not CommercialIntakeService service) throw Missing();
            await service.HoldQuoteAsync(db, Native, session.Access, binding.Origin, null, session.Validation, ct);
            await partners.ReadQuoteMapping(session.Access, binding.Origin.Legal, ct);
        }
        if (result.Request.Copy is { } copy)
        {
            var parent = await Visible(session.Access, await session.Store.Version(copy.Parent, copy.Version, ct), ct);
            await RequireDisclosure(session.Access, parent.State, ct);
        }
        var receipt = result.Control == null
            ? await session.Store.Operation(QuoteIssueStoreV1.Address(session.Access.ActorId, result.CommandKey), ct)
            : await session.Store.Version(root, result.VersionNo, ct);
        var original = await Visible(session.Access, receipt, ct);
        await RequireDisclosure(session.Access, original.State, ct);
        if (original.ETag != result.ETag || original.State.QuoteId != root || original.State.Revision != result.Revision ||
            original.State.VersionNo != result.VersionNo || result.Request.Action != original.Action) throw OriginalUnavailable();
        if (result.Control != null)
        {
            if (result.Control != await session.Offers.Control(root, result.VersionNo, true, ct) ||
                result.Control.Digest != original.State.Version?.Digest) throw OriginalUnavailable();
            if (original.State.Version!.Usages.Length > 0)
                await (estimates ?? throw Missing()).ReadQuoteUses(session.Access, original.State.Version, ct);
        }
        return result;
    }

    public Task<QuoteOfferResultV1> RecoverOfferAsync(Guid key, CancellationToken ct = default) =>
        OfferRun(async (session, token) =>
        {
            var original = await session.Offers.Original(session.Access.ActorId, key, token) ?? throw Missing();
            return await DiscloseOffer(session, original.Result, token);
        }, ct);

    private async Task<(QuoteReceiptV1 Receipt, QuoteControlV1 Control, bool Replay)> SealOffer(OfferSession session,
        Guid operation, string tag, QuoteOfferRequestV1 request, string? voters, CancellationToken ct)
    {
        var root = request.QuoteId;
        var store = session.Store;
        var offers = session.Offers;
        await store.Hold("offer-business", root, ct);
        var approved = await store.Operation(request.ApprovalId!.Value, ct);
        if (approved?.Command.QuoteId != root || approved.Command.Action != "APPLY") throw Missing();
        var receipt = await Visible(session.Access, approved, ct);
        var state = receipt.State;
        await RequireDisclosure(session.Access, state, ct);
        if (state.Phase != "APPROVED") throw Invalid("QUOTE_PHASE_CONFLICT", 409);
        // 换键重放允许根已推进，但实收强标签仍须属于目标报价。
        var parts = tag[1..^1].Split(':');
        if (parts.Length != 4 || parts[0] != "QTN1" || parts[1] != root.ToString("D") || !Hash(parts[3]) ||
            !long.TryParse(parts[2], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture,
                out var revision) || revision <= 0 || parts[2] != revision.ToString(System.Globalization.CultureInfo.InvariantCulture))
            throw Invalid("QUOTE_STALE", 412);
        var previous = state.VersionNo == 0 ? null :
            (await Visible(session.Access, await store.Version(root, state.VersionNo, ct), ct)).State.Version;
        var subject = QuoteIssueStoreV1.Subject(state, previous);
        if (await offers.FindBusiness(store, subject, ct) is { } prior)
        {
            if (Digest(prior.Seal.Command.Corrections) != Digest(request.Corrections))
                throw Invalid("EST_CORRECTION_MISMATCH", 409);
            var old = prior.Seal.Receipt;
            if (old.State.Version!.Content.MappingRenewalId != request.MappingRenewalId)
                throw Invalid("SOURCE_BINDING_CONFLICT", 409);
            await DiscloseOffer(session, new(Guid.Empty, tag, request, "NO_CHANGE", old.ETag, old.State.Revision,
                old.State.VersionNo, prior.Control), ct);
            return (old, prior.Control, true);
        }
        Match(receipt, tag);
        var current = await Visible(session.Access, await store.Head(root, ct), ct);
        Match(current, tag);
        var write = await OfferAction(session, "SEAL", state, ct);
        var binding = await offers.Binding(root, ct) ?? throw QuoteIssueStoreV1.Required();
        await offers.VerifyClaim(binding, ct);
        if (voters == null || voters != await approval.CheckQuoteVoters(state, ct)) throw BpUseScopeGate.LockUnproven();
        var command = new QuoteCommandV1(operation, root, "SEAL", tag, request.Reason, Corrections: request.Corrections);
        _ = Permission(command);
        var proof = await HoldOffer(session, write, state, state.Body, binding, true, ct, request.MappingRenewalId);
        async Task Verify(EngineeringQuoteDecisionV1 technical, CancellationToken last)
        {
            await offers.Claim(binding, false, last);
            if (previous != null)
            {
                if ((await store.LatestSeal(root, last))?.Receipt.State.Version?.Digest != previous.Digest)
                    throw Invalid("QUOTE_PREDECESSOR_UNPROVEN", 409);
                await RequireTerminated(session, root, state.VersionNo, last);
            }
            if (session.Validation.Intake is { } source) await source.Recheck(last);
            if (session.Validation.Mapping is { } mapping) await mapping.Verify(last);
            await EngineeringQuoteStoreV1.RequireCommitted(db, last);
            session.Validation.CheckTerms = at =>
            {
                if (technical.Basis == null || at < technical.ObservedAt || at >= technical.Basis.ValidUntil)
                    throw Invalid("QUOTE_ENGINEERING_CHANGED", 412);
                Calculate(state.Body, state.Sources!, at);
            };
            await session.Validation.Validate(write.ActorId, last);
        }
        var next = await Transition(write, store, state, command, ct, new(session.Validation, Verify));
        next = next with { Revision = checked(state.Revision + 1), ParentDigest = Digest(state) };
        var result = await store.Append(write, command, next, Now, ct);
        var control = await offers.StoreSeal(subject, result, ct);
        if (proof.Publication != null)
            await new QuoteResultPublisherV1(db, offers).Publish(proof.Publication, control, ct);
        session.Access.AtCommit(async last =>
        {
            if (await approval.CheckQuoteVoters(state, last) != voters) throw Missing();
            await offers.VerifyClaim(binding, last);
            var recorded = await offers.FindBusiness(store, subject, last);
            if (recorded?.Control != control || recorded.Value.Seal.Receipt.ETag != result.ETag) throw OriginalUnavailable();
        });
        return (result, control, false);
    }

    public async Task<QuoteOfferResultV1> WriteOfferAsync(Guid key, string tag, QuoteOfferRequestV1 input, CancellationToken ct = default)
    {
        try { return await WriteOffer(key, tag, input, new([tag], [], [], [key.ToString("D")]), false, ct); }
        catch (OfferRolledBack rollback)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(rollback.Refusal);
            throw;
        }
    }

    private sealed class OfferCheckRollback : InvalidOperationException;

    private enum CommandEntry { Offer, Preview, Issue, Partner, Acceptance, Action, Correction, Intent }

    // 已持共同原号。跨入口的披露可能取得财务锁并登记终检，隐藏时两者均不得带入空号试办。
    private async Task<bool> HiddenCommandCollision(OfferSession session, Guid key, CommandEntry entry, CancellationToken ct,
        bool hasUse = false)
    {
        var actor = session.Access.ActorId;
        var tx = db.Database.CurrentTransaction ?? throw Unavailable();
        const string point = "quote_original_disclosure";
        async Task Conflict(Func<OfferSession, Task> disclose)
        {
            await tx.CreateSavepointAsync(point, ct);
            var read = new OperationsAccessV1(db, authority, session.Access.Authorities[0]);
            var probe = new OfferSession(read, new(db), session.Store, session.Offers);
            try
            {
                await disclose(probe);
                await authority.ValidateFinalAuthorityAsync(read, actor, ct);
                await probe.Validation.Validate(actor, ct);
            }
            finally
            {
                await tx.RollbackToSavepointAsync(point, ct);
                await tx.ReleaseSavepointAsync(point, ct);
            }
            throw Invalid("COMMAND_KEY_REUSED", 409);
        }
        // 新号命中即结束，隐藏时也不进入旧入口的新写或试办。
        if (entry != CommandEntry.Intent && !hasUse && await session.Offers.OriginalIntent(actor, key, ct) is { } intent)
            await Conflict(probe => DiscloseIntent(probe, intent.Result, ct));
        try
        {
            // 签发和其用途共用原号，必须先查外层。已命中独立用途时保留历史重放优先级。
            if (entry != CommandEntry.Issue && await session.Offers.OriginalIssue(actor, key, ct) is { } issued)
                await Conflict(probe => DiscloseIssue(probe, issued, ct));
            if (entry != CommandEntry.Acceptance && await Acceptances(session).Original(actor, key, ct) is { } decision)
                await Conflict(probe => DiscloseAcceptance(probe, decision, ct));
            if (entry != CommandEntry.Action && await Acceptances(session).OriginalAction(actor, key, ct) is { } action)
                await Conflict(probe => DiscloseAction(probe, action, ct));
            if (entry != CommandEntry.Correction && await Acceptances(session).OriginalCorrection(actor, key, ct) is { } correction)
                await Conflict(probe => DiscloseCorrection(probe, correction, ct));
            if (hasUse) return false;
            if (entry != CommandEntry.Offer && await session.Offers.Original(actor, key, ct) is { } offer)
                await Conflict(probe => DiscloseOffer(probe, offer.Result, ct));
            // 签发自身在持伙伴原号的 PartnerSession 中区分独立用途。
            if (entry is CommandEntry.Offer or CommandEntry.Preview or CommandEntry.Acceptance or CommandEntry.Action or CommandEntry.Correction or CommandEntry.Intent &&
                await PartnerOriginal(db, protection, actor, key, ct) is { } prior)
                await Conflict(probe => DisclosePartner(probe, prior, ct));
        }
        catch (OrderPriceCorrectionException e) when (e.Status is 401 or 403 or 404 ||
            e.Message == "OWNER_SCOPE_MAPPING_UNAVAILABLE") { return true; }
        catch (ScopeAuthorizationExceptionV1 e) when (e.Status is 401 or 403 or 404 || HiddenScope(e)) { return true; }
        catch (CommercialProtocolException e) when (e.Code is "FORBIDDEN" or "REQUEST_NOT_AVAILABLE") { return true; }

        if (entry == CommandEntry.Preview || await QuoteDocumentRegistryV1.Find(db, actor, key, ct) is not { } preview) return false;
        if (await CanDisclosePreview(session, preview, ct)) throw Invalid("COMMAND_KEY_REUSED", 409);
        return true;
    }

    internal async Task<QuoteOfferCheckV1> CheckOffer(Guid key, string tag, QuoteOfferRequestV1 request,
        QuoteOfferHeadersV1 headers, CancellationToken ct)
    {
        try { return new("REGISTERED", false, await WriteOffer(key, tag, request, headers, true, ct), null); }
        catch (OfferCheckRollback) { return new("NOT_OBSERVED", false, null, null); }
        // 试办拒绝只说明当前持锁查空后的结果，不能替更早的未知写请求证明未提交。
        catch (OfferRolledBack rollback)
        {
            var reason = rollback.Refusal.Status is 401 or 403 or 404 ? "RESOURCE_NOT_FOUND" : rollback.Refusal.Message;
            return new("REJECTED", false, null, reason);
        }
        catch (OrderPriceCorrectionException e) when (e.Status == 503) { return new("UNKNOWN", false, null, e.Message); }
    }

    internal Task<QuoteOfferResultV1> WriteOffer(Guid key, string tag, QuoteOfferRequestV1 input,
        QuoteOfferHeadersV1 headers, bool inspect, CancellationToken ct)
    {
        var request = OperationsOwnerV1.Freeze(input);
        ValidateOffer(request);
        if (key == Guid.Empty || tag.Length > 512 || !tag.StartsWith("\"QTN1:", StringComparison.Ordinal) ||
            !tag.EndsWith('"') || tag.Contains(',') || headers.Intent.Length != 0 || headers.Fact.Length != 0)
            throw Invalid("QUOTE_COMMAND_INVALID", 400);
        return OfferRun(async (session, token) =>
        {
            var actor = session.Access.ActorId;
            var root = request.QuoteId;
            var operation = QuoteIssueStoreV1.Address(actor, key);
            var path = request.Action switch
            {
                "SAVE" => $"{root:D}/draft", "COPY" => "copies", _ => $"{root:D}/versions"
            };
            var full = new QuoteOfferInputV1(db.CurrentTenantId, actor, key, request.Action,
                request.Action == "SAVE" ? "PUT" : "POST", "/api/main/v1/quotations/" + path, request, tag, null, null);
            string? voters = null;
            System.Runtime.ExceptionServices.ExceptionDispatchInfo? refusal = null;
            if (request.ApprovalId is { } id && await session.Offers.Original(actor, key, token) == null &&
                await session.Store.Operation(id, token) is { } planned && planned.Command.QuoteId == root &&
                planned.Receipt.State is { Phase: "APPROVED" } state &&
                await session.Store.Version(root, checked(state.VersionNo + 1), token) == null)
            {
                // 保持范围和审批人在原号之前取锁。只暂存业务拒绝，锁内查到原件仍按当前读权返回。
                try
                {
                    await Visible(session.Access, planned, token);
                    voters = await approval.CheckQuoteVoters(state, token);
                }
                catch (Exception error) when (error is OrderPriceCorrectionException { Status: 401 or 403 or 404 }
                    or OrderPriceCorrectionException { Message: "OWNER_SCOPE_MAPPING_UNAVAILABLE" or "QUOTE_SOURCE_UNAVAILABLE" }
                    or ScopeAuthorizationExceptionV1 { Status: 401 or 403 or 404 } or CommercialProtocolException)
                {
                    refusal = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error);
                }
            }
            await session.Store.Hold("offer-command", operation, token);
            await EngineeringQuoteStoreV1.RequireCommitted(db, token);
            if (await session.Offers.Original(actor, key, token) is { } old)
            {
                var result = await DiscloseOffer(session, old.Result, token);
                if (!MainOwnerOperationJournalV1.Encode(full).AsSpan().SequenceEqual(MainOwnerOperationJournalV1.Encode(old.Input)))
                    throw Invalid("COMMAND_KEY_REUSED", 409);
                return result;
            }
            var hidden = await HiddenCommandCollision(session, key, CommandEntry.Offer, token);
            session.LockedNewCommand = key;
            refusal?.Throw();
            QuoteReceiptV1 receipt;
            QuoteControlV1? control = null;
            var replay = false;
            if (request.Action == "SAVE") receipt = await SaveOffer(session, request, operation, tag, token);
            else if (request.Action == "COPY") receipt = (await CopyOffer(session, request, operation, tag, false, token))!;
            else (receipt, control, replay) = await SealOffer(session, operation, tag, request, voters, token);
            var reply = new QuoteOfferResultV1(key, tag, request, replay ? "NO_CHANGE" : "COMMITTED", receipt.ETag,
                receipt.State.Revision, receipt.State.VersionNo, control);
            if (inspect) throw new OfferCheckRollback();
            // 先保留空号办理时的业务拒绝。能通过的写入也须在登记前整笔回滚。
            if (hidden) throw Missing();
            await session.Offers.Record(full, headers, reply, token);
            session.Access.AtCommit(async last =>
            {
                var actual = await session.Offers.Original(actor, key, last) ?? throw OriginalUnavailable();
                if (Digest(actual.Result) != Digest(reply)) throw OriginalUnavailable();
            });
            return reply;
        }, ct);
    }
}
