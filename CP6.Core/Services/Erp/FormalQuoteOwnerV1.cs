using System.Security.Cryptography;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.ErpIntegration;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using static CP6.Core.Services.Erp.FormalQuoteRulesV1;

namespace CP6.Core.Services.Erp;

public sealed partial class FormalQuoteOwnerV1(CP6Context db, OperationsOwnerV1 authority, ScopeAuthorizationFenceV1 scope,
    QualitySpecificationRuntimeV1 runtime, IEngineeringQuoteOwnerV1 engineering, QuoteApprovalParticipantV1 approval,
    IDataProtectionProvider protection, TimeProvider time, IQuoteCommercialSourceV1? commercial = null,
    EstimateSheetPriceOwnerV2? estimates = null, IQuotationService? legacy = null,
    BusinessPartnerWorkspaceV1? partners = null, FxPublicationOwnerV1? rates = null,
    IQuoteFinanceContextV1? financeContext = null, ICommercialIntakeV1? intake = null,
    IQuoteCustomerEvidenceV1? customerEvidence = null, IQuoteAcceptanceAssessmentV1? assessments = null,
    IQuoteSalesCreationV1? salesCreation = null)
{
    public const string Resource = "erp-quotation";
    private sealed record Ticket(Guid Tenant, Guid Environment, Guid Actor, Guid Root, long Revision, string Mode,
        string Authority, string Body, string Selection, DateTimeOffset ExpiresAt);
    private sealed record Prepared(QuoteObservationV1 Observation, QuoteTotalsV1 Totals, EngineeringQuoteSubjectV1 Subject);
    private readonly IDataProtector tickets = protection.CreateProtector("Main.Erp.FormalQuote.SourceContext.v1");
    private string Mode => runtime.EvidenceMode is "DEMO" or "REAL" ? runtime.EvidenceMode : throw Unavailable();
    private DateTimeOffset Now => time.GetUtcNow();
    private NpgsqlTransaction Native => db.Database.CurrentTransaction?.GetDbTransaction() as NpgsqlTransaction
        ?? throw Invalid("QUOTE_TRANSACTION_MISMATCH", 503);
    private static OrderPriceCorrectionException Unavailable() => Invalid("QUOTE_SOURCE_UNAVAILABLE", 503);
    private IQuoteCommercialSourceV1 Commercial => commercial ?? throw Unavailable();

    private async Task<T> Run<T>(string action, bool write,
        Func<OperationsAccessV1, FormalQuoteStoreV1, CancellationToken, Task<T>> execute, CancellationToken ct,
        bool summaryOnly = false)
    {
        if (!authority.Owns(db) || !scope.Owns(db)) throw Unavailable();
        async Task<T> Session(OperationsAccessV1 access, CancellationToken token)
        {
            var read = await access.SourceAsync(Resource, token);
            if (!await read.HasEstimateDraftScope(token)) throw Missing();
            if (!CanReadPrices(access) && (!summaryOnly || write)) throw Missing();
            var lease = await scope.AcquireAsync(token);
            access.AtCommit(last => scope.ValidateAsync(lease, last));
            return await execute(access, new(db, scope.EnvironmentId, Mode, protection, commercial as IQuotePartnerOriginV1), token);
        }
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    return await EngineeringIterationService.RetrySerialization(
                        () => authority.ExecuteAsync(Resource, action, write, Session, ct), ct);
                }
                catch (QuoteHeadChanged) when (attempt == 0) { ct.ThrowIfCancellationRequested(); }
                catch (QuoteHeadChanged) { throw Invalid("TECHNICAL_RETRY", 503); }
            }
        }
        catch (OrderPriceCorrectionException error) when (error.Status is 401 or 403 or 404 ||
            error.Message == "OWNER_SCOPE_MAPPING_UNAVAILABLE") { throw Missing(); }
        catch (ScopeAuthorizationExceptionV1 error) when (HiddenScope(error)) { throw Missing(); }
    }

    private static bool HiddenScope(ScopeAuthorizationExceptionV1 error) => error.Message is
        "SCOPE_MAPPING_REQUIRED" or "SCOPE_MAPPING_DISABLED" or "SCOPE_AUTHORITY_CHANGED" or "SCOPE_ENVIRONMENT_MISMATCH";

    private async Task RequireScope(OperationsAccessV1 access, QuoteBodyV1 body, CancellationToken ct)
    {
        if (!await Commercial.HoldScopeAsync(db, Native, scope.EnvironmentId, access.ActorId, body.LegalEntityKey,
            body.BaseCd, body.StaffCd, Mode, ct)) throw Missing();
    }

    private async Task<QuoteReceiptV1> Visible(OperationsAccessV1 access, FormalQuoteStoreV1.Original? original,
        CancellationToken ct)
    {
        var receipt = original?.Receipt ?? throw Missing();
        var state = receipt.State;
        var read = await access.SourceAsync(Resource, ct);
        if (!await read.CanAccessEstimateDraft(state.Creator, state.Department, ct) ||
            !await access.CanAccessEstimateDraft(state.Creator, state.Department, ct) ||
            state.Legacy != null && access.Authorities.Any(item => item.Resource == Resource && item.Scope != 5))
            throw Missing();
        await RequireScope(access, state.Body, ct);
        return receipt;
    }

    private static bool CanReadPrices(OperationsAccessV1 access) =>
        access.Authorities.Where(item => item.Resource == Resource).All(grant =>
            grant.Fields.Fields.TryGetValue("UnitPrice", out var price) && price.CanRead &&
            grant.Fields.Fields.TryGetValue("Amount", out var amount) && amount.CanRead);

    public Task<QuoteSummaryV1> SummaryAsync(Guid root, long? version = null, CancellationToken ct = default) =>
        Run<QuoteSummaryV1>("query", false, async (access, store, token) =>
        {
            var receipt = await Visible(access, version.HasValue ? await store.Version(root, version.Value, token)
                : await store.Head(root, token), token);
            var state = receipt.State;
            var permitted = CanReadPrices(access);
            var totals = permitted ? state.Version?.Content.Totals : null;
            return new(root, state.Revision, state.VersionNo, state.Body.Title, state.Phase, state.EvidenceMode,
                state.Body.Currency, totals?.Net, totals?.Tax, totals?.Gross, permitted ? [] : ["unitPrice", "net", "tax", "gross"]);
        }, ct, summaryOnly: true);

    public Task<QuoteReceiptV1> ReadAsync(Guid root, long? version = null, CancellationToken ct = default) =>
        Run("query", false, async (access, store, token) => await Visible(access,
            version.HasValue ? await store.Version(root, version.Value, token) : await store.Head(root, token), token), ct);

    public Task<QuoteReceiptV1> RecoverAsync(Guid operation, CancellationToken ct = default) =>
        Run("query", false, async (access, store, token) =>
        {
            var original = await store.Operation(operation, token);
            if (original?.Actor != access.ActorId) throw Missing();
            return await Visible(access, original, token);
        }, ct);

    private static void Match(QuoteReceiptV1 current, string? tag)
    {
        if (tag != current.ETag) throw Invalid("QUOTE_STALE", 412);
    }

    public Task<QuoteCandidateV1[]> CandidatesAsync(Guid root, string tag, QuoteBodyV1 input, CancellationToken ct = default)
    {
        var body = Draft(OperationsOwnerV1.Freeze(input));
        return Run("edit", true, async (access, store, token) =>
        {
            var current = await Visible(access, await store.Head(root, token), token);
            Match(current, tag);
            Editable(current.State, body);
            await RequireScope(access, body, token);
            var request = new QuoteSourceRequestV1(db.CurrentTenantId, scope.EnvironmentId, access.ActorId, access.ReadScopeVersion,
                root, current.State.Revision, "QUOTE_READ", body, Digest(body));
            var result = await Commercial.CandidatesAsync(db, Native, OperationsOwnerV1.Freeze(request), token);
            if (result == null || result.Mode != Mode || result.Knowledge != "COMPLETE" ||
                result.RequestDigest != Digest(request) || result.Items is not { Length: <= 100 })
                throw Unavailable();
            var candidates = OperationsOwnerV1.Freeze(result.Items);
            foreach (var item in candidates)
            {
                if (item == null || !Code(item.Label, 500) || item.Body == null) throw Unavailable();
                var candidate = Draft(item.Body);
                if (candidate.StaffCd != body.StaffCd || candidate.RequiredDate != body.RequiredDate ||
                    candidate.EngineeringLineId != body.EngineeringLineId || candidate.Title != body.Title ||
                    candidate.Mode != body.Mode || candidate.ValidUntilUtc != body.ValidUntilUtc ||
                    candidate.ManualOriginReason != body.ManualOriginReason || Digest(candidate.Terms) != Digest(body.Terms) ||
                    !candidate.Lines.Select(LineIntent).SequenceEqual(body.Lines.Select(LineIntent))) throw Unavailable();
                Editable(current.State, candidate);
                await CheckEstimates(access, current.State, candidate, token);
            }
            return candidates;
        }, ct);
    }

    private static object LineIntent(QuoteLineV1 line) => new
    {
        line.LineId, line.DisplaySequence, line.ItemName1, line.ItemName2, line.Quantity, line.PrintTotal, line.LineTerms
    };

    public Task<QuoteSelectionV1> SelectAsync(Guid root, string tag, QuoteBodyV1 input, CancellationToken ct = default)
    {
        var body = Draft(OperationsOwnerV1.Freeze(input));
        return Run<QuoteSelectionV1>("edit", true, async (access, store, token) =>
        {
            var current = await Visible(access, await store.Head(root, token), token);
            Match(current, tag);
            Editable(current.State, body);
            await RequireScope(access, body, token);
            var observed = await Prepare(access, current.State, body, token);
            var basis = await CheckEstimates(access, current.State, body, token);
            var expiry = Now.AddMinutes(10);
            var ticket = new Ticket(db.CurrentTenantId, scope.EnvironmentId, access.ActorId, root, current.State.Revision,
                Mode, access.ReadScopeVersion, Digest(body), SelectionDigest(observed.Observation, basis), expiry);
            return new(tickets.Protect(JsonSerializer.Serialize(ticket)), observed.Observation.Sources, expiry,
                observed.Subject, observed.Totals);
        }, ct);
    }

    private static string SelectionDigest(QuoteObservationV1 observation, QuoteEstimatePlanV1? basis) =>
        Digest(new { observation, basis = basis?.Disclosures });

    private async Task<QuoteEstimatePlanV1?> CheckEstimates(OperationsAccessV1 access, QuoteStateV1 state,
        QuoteBodyV1 body, CancellationToken ct, bool corrections = false)
    {
        if (!corrections && !body.Lines.Any(line => line.Estimate != null)) return null;
        return await (estimates ?? throw Unavailable()).HoldQuoteBasis(access, state with { Body = body },
            checked(state.VersionNo + 1), ct);
    }

    private void RequireLiveSelection(OperationsAccessV1 access, DateTimeOffset? expiresAt)
    {
        if (expiresAt == null || expiresAt <= Now) throw Invalid("QUOTE_CONTEXT_STALE", 412);
        access.AtCommit(_ => expiresAt > Now ? Task.CompletedTask : throw Invalid("QUOTE_CONTEXT_STALE", 412));
    }

    private DateTimeOffset VerifyTicket(OperationsAccessV1 access, QuoteStateV1 state, QuoteBodyV1 body, string? context,
        QuoteObservationV1 observation, QuoteEstimatePlanV1? basis)
    {
        var stale = Invalid("QUOTE_CONTEXT_STALE", 412);
        if (string.IsNullOrWhiteSpace(context) || context.Length > 16384) throw stale;
        try
        {
            var ticket = JsonSerializer.Deserialize<Ticket>(tickets.Unprotect(context)) ?? throw stale;
            if (ticket != new Ticket(db.CurrentTenantId, scope.EnvironmentId, access.ActorId,
                state.QuoteId, state.Revision, Mode, access.ReadScopeVersion, Digest(body), SelectionDigest(observation, basis), ticket.ExpiresAt))
                throw stale;
            RequireLiveSelection(access, ticket.ExpiresAt);
            return ticket.ExpiresAt;
        }
        catch (Exception error) when (error is CryptographicException or JsonException or FormatException) { throw stale; }
    }

    private async Task<Prepared> Prepare(OperationsAccessV1 access, QuoteStateV1 state, QuoteBodyV1 body, CancellationToken ct,
        PartnerValidation? partnerValidation = null)
    {
        var request = new QuoteSourceRequestV1(db.CurrentTenantId, scope.EnvironmentId, access.ActorId, access.ReadScopeVersion,
            state.QuoteId, state.Revision, "QUOTE_READ", body, Digest(body));
        var frozen = Digest(request);
        var observed = await Commercial.ObserveAsync(db, Native, OperationsOwnerV1.Freeze(request), ct) ?? throw Missing();
        if (observed.Mode != Mode || observed.RequestDigest != frozen || !observed.HeldUntilTransactionEnd ||
            !Hash(observed.Watermark) || observed.State != "CURRENT") throw Invalid("QUOTE_SOURCE_STALE", 412);
        var snapshot = OperationsOwnerV1.Freeze(observed);
        var totals = partnerValidation == null ? Calculate(body, snapshot.Sources, Now) :
            partnerValidation.Recalculate(body, snapshot.Sources, await partnerValidation.DatabaseTime(ct));
        access.AtCommit(async last =>
        {
            var confirmed = await Commercial.ObserveAsync(db, Native, OperationsOwnerV1.Freeze(request), last);
            if (confirmed == null) throw Missing();
            if (Digest(confirmed) != Digest(snapshot)) throw Invalid("QUOTE_SOURCE_STALE", 412);
            if (partnerValidation == null) Calculate(body, snapshot.Sources, Now);
        });
        if (Mode == "REAL" || partners != null)
        {
            var partner = snapshot.Sources.Customer;
            if (partners == null || !long.TryParse(partner.Version, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var revision) || revision <= 0) throw Unavailable();
            var reference = new BusinessPartnerIdentityRefV1(BusinessPartnerIdentityOwnerV1.Owner,
                partner.Id, partner.Version, partner.Digest);
            await partners.ObservePriceBaseAsync(access, body.LegalEntityKey, body.BaseCd, ct);
            await partners.RequirePriceOriginalCustomerAsync(access, body.LegalEntityKey, body.BaseCd, reference, ct);
            var reader = await access.SourceAsync(OperationsOwnerV1.BusinessPartner, ct);
            var identity = await BusinessPartnerIdentityOwnerV1.HoldExactAsync(db, reader, reference, ct);
            if (!identity.SourcePresent || !identity.IsCurrent) throw Missing();
        }
        if (snapshot.Sources.Fx is { } fx && (Mode == "REAL" || financeContext != null))
        {
            if (rates == null || financeContext == null || !rates.Owns(db)) throw Unavailable();
            var context = await financeContext.CurrentAsync(db, Native, access.ActorId, body.LegalEntityKey, ct);
            var rate = fx.RateVersion;
            var value = await rates.ReadRateInConsumerForAdmissionAsync(db, context, access.ActorId, fx.Root,
                new(rate.Owner, rate.Id, rate.Version, rate.Digest, rate.Purpose), body.LegalEntityKey, Mode, access.AtCommit, ct);
            if (value != fx.Rate) throw Invalid("QUOTE_RATE_CHANGED", 412);
            partnerValidation?.IncludeFinance(context);
        }
        return new(snapshot, totals, Subject(request, snapshot.Sources));
    }

    private static void Editable(QuoteStateV1 state, QuoteBodyV1 body)
    {
        if (state.Phase is not ("DRAFT" or "REJECTED" or "WITHDRAWN")) throw Invalid("QUOTE_NOT_EDITABLE", 409);
        if (state.Body.LegalEntityKey != body.LegalEntityKey || state.Body.BaseCd != body.BaseCd ||
            state.Body.OfferKey != body.OfferKey) throw Invalid("QUOTE_ROOT_MISMATCH");
    }

    private async Task<EngineeringQuoteDecisionV1> Technical(OperationsAccessV1 access, Prepared prepared,
        QuoteEngineeringV1? references, string operation, CancellationToken ct, bool partnerUse = false)
    {
        if (references?.Finding == null || references.Policy == null) throw Invalid("QUOTE_ENGINEERING_REQUIRED");
        var query = new EngineeringQuoteQueryV1(prepared.Subject, access.ActorId, operation, access.ReadScopeVersion,
            references.Policy, references.Finding);
        EngineeringQuoteDecisionV1 final;
        if (partnerUse)
            final = await (engineering as EngineeringQuoteOwnerV1 ?? throw Unavailable()).CheckQuotePartner(db, Native, query, ct);
        else
        {
            var observed = await engineering.QueryForAdmissionAsync(db, Native, query, ct) ?? throw Missing();
            final = await engineering.RecheckForAdmissionAsync(db, Native, query, observed, ct);
        }
        if (!final.AllowedForQuote || final.Basis == null || final.Proof != references.Finding ||
            final.Policy != references.Policy || final.Basis.Reference != references.Finding ||
            final.Basis.Product != prepared.Subject.Product || !partnerUse && final.Basis.ValidUntil <= Now)
            throw Invalid("QUOTE_ENGINEERING_CHANGED", 412);
        if (!partnerUse)
            access.AtCommit(_ => final.Basis.ValidUntil > Now ? Task.CompletedTask : throw Invalid("QUOTE_ENGINEERING_CHANGED", 412));
        return final;
    }
}
