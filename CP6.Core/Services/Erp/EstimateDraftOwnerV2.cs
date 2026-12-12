using System.Security.Cryptography;
using System.Text.Json;
using CP6.Core.Services.ErpIntegration;
using CP6.Core.Services.Integration;
using Microsoft.AspNetCore.DataProtection;
using static CP6.Core.Services.Erp.EstimateDraftCopyRulesV2;
using static CP6.Core.Services.Erp.EstimateDraftRulesV2;
using static CP6.Core.Services.Erp.EstimateSheetPriceValuesV2;
using static CP6.Core.Services.Erp.SheetPriceOriginalReadV1;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Core.Services.Erp;

public sealed partial class EstimateSheetPriceOwnerV2
{
    private const string DraftOwner = "Main.Erp.EstimateDraft.v2";
    private const string DraftContract = "EST-DRAFT/2";
    private readonly IDataProtector draftContexts = protection.CreateProtector("Main.Erp.EstimateDraft.LookupContext.v2");

    private sealed record SourceContext(Guid Tenant, Guid Actor, Guid EstimateId, long Revision, string LegalEntity,
        string BaseCd, DateTimeOffset ExpiresAt, EstimateSourceQueryV2 Query, EstimateSourceCandidateV2 Candidate);

    public Task<EstimateFullDraftV2> ReadFullDraftAsync(Guid id, long? revision, CancellationToken ct = default) =>
        DraftAccess(false, async (access, read, token) => (await ReadFull(access, read, id, revision, token)).Draft, ct);

    public Task<EstimateDraftListV2> QueryFullDraftsAsync(EstimateDraftListQueryV2 query, CancellationToken ct = default) =>
        DraftAccess(false, async (access, read, token) =>
        {
            if (query is null || !SheetPriceProfileCatalogV1.Code(query.LegalEntityKey, 64) ||
                !SheetPriceProfileCatalogV1.Code(query.BaseCd, 10)) throw Invalid();
            await prices.RequireEstimateBase(access, query.LegalEntityKey, query.BaseCd, manage: false, token);
            var result = new List<EstimateDraftListItemV2>();
            var cursor = query.After ?? Guid.Empty;
            const int pageSize = 25;
            while (result.Count <= pageSize)
            {
                var ids = await store.DraftIds(query.LegalEntityKey, query.BaseCd, cursor, token);
                if (ids.Length == 0) break;
                foreach (var id in ids)
                {
                    try
                    {
                        var (_, draft) = await ReadFull(access, read, id, null, token);
                        result.Add(new(draft.EstimateId, draft.DraftRevision, draft.Body.Title, draft.Body.Profile));
                        if (result.Count > pageSize)
                            return new EstimateDraftListV2(result.Take(pageSize).ToArray(), result[pageSize - 1].EstimateId);
                    }
                    catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404)
                    {
                        // 只有普通读门放行的估算才进入列表和游标。
                    }
                }
                cursor = ids[^1];
            }
            return new EstimateDraftListV2(result.ToArray(), null);
        }, ct);

    public Task<EstimateSourceLookupResultV2> LookupDraftSourceAsync(Guid id, EstimateSourceQueryV2 query,
        CancellationToken ct = default) =>
        DraftAccess(false, async (access, read, token) =>
        {
            var (_, draft) = await ReadFull(access, read, id, null, token);
            if (query is null) throw Invalid("EST_SOURCE_SELECTOR_INVALID");
            var candidate = await ReadSource(access, draft, query, true, null, token);
            var expires = clock.GetUtcNow().AddMinutes(10);
            var context = new SourceContext(db.CurrentTenantId, access.ActorId, id, draft.DraftRevision,
                draft.LegalEntityKey, draft.BaseCd, expires, query, candidate);
            return new EstimateSourceLookupResultV2(id, draft.DraftRevision, expires, "MATCH",
                draftContexts.Protect(JsonSerializer.Serialize(context, CommercialCanonicalV1.Json)), candidate);
        }, ct);

    public Task<EstimateDraftReceiptV2> CreateFullDraftAsync(Guid key, EstimateDraftCreateV2 request, CancellationToken ct = default) =>
        DraftCommand(key, "CREATE", null, null, request, async (access, _, intent, token) =>
        {
            if (intent is null || !SheetPriceProfileCatalogV1.Code(intent.LegalEntityKey, 64) ||
                !SheetPriceProfileCatalogV1.Code(intent.BaseCd, 10)) throw Invalid();
            var write = await access.ActionAsync(Resource, "add", token);
            write.RequireAmountWrite();
            write.RequirePriceWrite();
            await prices.RequireEstimateBase(access, intent.LegalEntityKey, intent.BaseCd, manage: true, token);
            if (!await write.CanAccessEstimateDraft(access.ActorId, write.EstimateDepartmentId, token)) throw Missing();
            var gaps = Validate(intent.Body, []);
            var draft = new EstimateFullDraftV2(Guid.NewGuid(), 1, intent.LegalEntityKey, intent.BaseCd,
                intent.Body, [], null, null, gaps);
            await store.InsertFullDraft(ToCoverage(draft), draft, access.ActorId, write.EstimateDepartmentId, false, token);
            return draft;
        }, ct);

    public Task<EstimateDraftReceiptV2> SaveFullDraftAsync(Guid id, Guid key, string? etag, EstimateDraftBodyV2 body,
        CancellationToken ct = default) =>
        EditDraft(id, key, etag, "SAVE", body, async (access, draft, request, token) =>
        {
            if (request is null) throw Invalid();
            if (!SameModel(draft.Body, request)) throw Invalid("EST_MODEL_FIXED");
            var gaps = Validate(request, draft.Bindings);
            var changed = draft with { Body = request, IncompleteReasons = gaps };
            await RequireMainClaim(access, changed, requireCurrent: true, token);
            return (changed, false);
        }, ct);

    public Task<EstimateDraftReceiptV2> BindDraftSourceAsync(Guid id, Guid key, string? etag, EstimateSourceSelectionV2 selection,
        CancellationToken ct = default) =>
        EditDraft(id, key, etag, "BIND", selection, async (access, draft, request, token) =>
        {
            if (request is null) throw Invalid("EST_SOURCE_SELECTOR_INVALID");
            var context = OpenContext(access, draft, request.Context, request.CandidateId);
            var current = await CheckContextSource(access, draft, context, token);
            if (current.Kind == "MAIN")
            {
                var source = current.Value.Deserialize<EstimateMainRequestOriginalV2>(CommercialCanonicalV1.Json) ?? throw Missing();
                var body = request.MainCustomer is null ? draft.Body : draft.Body with { Customer = request.MainCustomer };
                var adjusted = draft with { Body = body, IncompleteReasons = Validate(body, draft.Bindings) };
                var link = await BindMain(access, adjusted, source, request.OptionKey, token);
                return (adjusted with { MainSource = link }, draft.MainSource is null);
            }
            if (request.OptionKey is not null || request.MainCustomer is not null) throw Invalid("EST_SOURCE_SELECTOR_INVALID");
            var roles = context.Query.Roles;
            ValidateRoles(draft.Bindings.ToDictionary(x => x.Reference.BindingId), roles, current.Kind is "PAPER_PRICE" or "RATE");
            var binding = CreateBinding(draft.EstimateId, Guid.NewGuid(), current.Kind, "MATCH", current.Reference,
                current.Value, roles, current.PaperCoverageEvidence, Selector(draft.Body),
                current.PaperCoverageEvidence?.Criteria.MaterialCoverage, current.OwnerWatermark);
            return (draft with { Bindings = [..draft.Bindings, binding] }, false);
        }, ct);

    public Task<EstimateDraftReceiptV2> RecordDraftAssumptionAsync(Guid id, Guid key, string? etag,
        EstimateDraftAssumptionV2 assumption, CancellationToken ct = default) =>
        EditDraft(id, key, etag, "ASSUME", assumption, async (access, draft, request, token) =>
        {
            if (request is null || request.Kind is not ("RATE" or "FACTOR") || !SheetPriceProfileCatalogV1.Code(request.Reason, 1000) ||
                request.Kind == "FACTOR" && (request.Roles is not null || request.ZeroReason is not null))
                throw Invalid("EST_ASSUMPTION_INVALID");
            var rate = request.Kind == "RATE";
            var units = EstUnits(request.Value, positive: !rate, isRate: rate);
            if (units.IsZero != SheetPriceProfileCatalogV1.Code(request.ZeroReason, 1000) ||
                !units.IsZero && request.ZeroReason is not null) throw Invalid("EST_ZERO_REASON_INVALID");
            var byBinding = draft.Bindings.ToDictionary(x => x.Reference.BindingId);
            ValidateRoles(byBinding, request.Roles, rate);
            if (request.Roles is { } roles)
                foreach (var reference in roles.Members())
                    await RequireCurrentBinding(access, draft, byBinding[reference.BindingId], token);
            var material = request.MaterialId is Guid materialId
                ? draft.Body.Materials.SingleOrDefault(x => x.MaterialId == materialId) ?? throw Invalid("EST_MATERIAL_COVERAGE_INVALID")
                : null;
            var materialCoverage = EstimateCalculationInputV2.Coverage(draft.Body, material);
            if (request.MaterialCoverage != materialCoverage ||
                material is not null && rate && request.Roles?.Material != material.Identity.MaterialBinding ||
                material is not null && !rate && material.PaperRole is null)
                throw Invalid("EST_MATERIAL_COVERAGE_INVALID");
            var value = JsonSerializer.SerializeToElement(new { request.Value, request.Reason, request.ZeroReason }, CommercialCanonicalV1.Json);
            var binding = CreateBinding(id, Guid.NewGuid(), request.Kind + "_ASSUMPTION", "ASSUMPTION",
                null, value, request.Roles, null, Selector(draft.Body), materialCoverage);
            return (draft with { Bindings = [..draft.Bindings, binding] }, false);
        }, ct);

    public Task<EstimateDraftReceiptV2> CopyFullDraftAsync(Guid id, Guid key, EstimateDraftCopyV2 plan, CancellationToken ct = default) =>
        DraftCommand(key, "COPY", id, null, plan, async (access, read, request, token) =>
        {
            var (_, head) = await ReadFull(access, read, id, null, token);
            if (request is null || (request.Version is null) == (request.DraftRevision is null) ||
                !SheetPriceProfileCatalogV1.Code(request.TargetBaseCd, 10)) throw Invalid("EST_COPY_SOURCE_REQUIRED");
            EstimateFullDraftV2 original;
            if (request.Version is { } version)
            {
                if (version.VersionNo is < 1 or > MaximumRevision || !SheetPriceProfileCatalogV1.Digest(version.Digest))
                    throw Invalid("EST_COPY_SOURCE_REQUIRED");
                if (draftOriginals is null) throw Missing();
                original = await draftOriginals.SealedVersion(access, head, version, token);
                if (original.EstimateId != id || original.LegalEntityKey != head.LegalEntityKey ||
                    original.BaseCd != head.BaseCd) throw Missing();
                await RequireDraftDisclosure(access, original, token);
            }
            else
                (_, original) = await ReadFull(access, read, id, request.DraftRevision, token);

            var write = await access.ActionAsync(Resource, "add", token);
            write.RequirePriceWrite();
            write.RequireAmountWrite();
            if (!await write.CanAccessEstimateDraft(access.ActorId, write.EstimateDepartmentId, token)) throw Missing();
            await prices.RequireEstimateBase(access, original.LegalEntityKey, request.TargetBaseCd, manage: true, token);
            var next = EstimateDraftCopyRulesV2.Create(original, Guid.NewGuid(), request.TargetBaseCd,
                new(id, original.DraftRevision, request.Version), null);
            if (original.MainSource is { } originalMain)
            {
                if (request.MainContext is null || request.MainCandidateId is not Guid candidateId ||
                    request.OptionKey == originalMain.OptionKey) throw Invalid("EST_COPY_MAIN_CLAIM_REQUIRED");
                var context = OpenContext(access, head, request.MainContext, candidateId);
                if (context.Candidate.Kind != "MAIN") throw Invalid("EST_COPY_MAIN_CLAIM_REQUIRED");
                var match = await CheckContextSource(access, head, context, token);
                if (!Guid.TryParse(match.Reference.Id, out var sourceId)) throw Missing();
                var source = await ReadMain(access, next, sourceId, match.Reference.Version, true, token);
                if (source.Reference != match.Reference || source.Reference.Owner != originalMain.Owner ||
                    source.RootKey != originalMain.RootKey) throw Failure("SOURCE_LINEAGE_CONFLICT");
                next = next with { MainSource = await BindMain(access, next, source, request.OptionKey, token) };
            }
            else if (request.MainContext is not null || request.MainCandidateId is not null || request.OptionKey is not null)
                throw Invalid("EST_COPY_MAIN_CLAIM_REQUIRED");
            await RequireDraftDisclosure(access, next, token);
            await store.InsertFullDraft(ToCoverage(next), next, access.ActorId, write.EstimateDepartmentId,
                next.MainSource is not null, token);
            return next;
        }, ct);

    public Task<EstimateDraftReceiptV2> RecoverDraftAsync(Guid key, CancellationToken ct = default) =>
        DraftAccess(false, async (access, read, token) =>
            (await ReadDraftCommand(access, read, key, token))?.Receipt ?? throw Missing(), ct);

    private Task<EstimateDraftReceiptV2> EditDraft<T>(Guid id, Guid key, string? etag, string action, T request,
        Func<OperationsAccessV1, EstimateFullDraftV2, T, CancellationToken, Task<(EstimateFullDraftV2 Draft, bool Claim)>> decide,
        CancellationToken ct) =>
        DraftCommand(key, action, id, etag, request, async (access, read, intent, token) =>
        {
            var (row, draft) = await ReadFull(access, read, id, null, token);
            var write = await access.ActionAsync(Resource, "edit", token);
            if (!await write.CanAccessEstimateDraft(row.Creator, row.DepartmentId, token)) throw Missing();
            write.RequirePriceWrite();
            write.RequireAmountWrite();
            await prices.RequireEstimateBase(access, draft.LegalEntityKey, draft.BaseCd, manage: true, token);
            if (string.IsNullOrEmpty(etag)) throw Failure("EST_DRAFT_PRECONDITION_REQUIRED", 428);
            if (etag != draft.ETag) throw Failure("EST_DRAFT_STALE", 412);
            if (draft.DraftRevision >= MaximumRevision) throw Failure("EST_DRAFT_REVISION_EXHAUSTED");
            if (draft.Bindings.Length >= 1024 && action != "SAVE") throw Invalid("EST_BINDING_LIMIT");
            var (changed, claim) = await decide(access, draft, intent, token);
            // 来源 Owner 先进入，锁内只重读准确草稿头与保存决定。
            await prices.LockEstimateDraft(id, token);
            if ((await store.ReadDraft(id, null, token))?.Revision != row.Revision)
                throw Failure("EST_DRAFT_STALE", 412);
            var next = changed with { DraftRevision = draft.DraftRevision + 1 };
            await store.InsertFullDraft(ToCoverage(next), next, row.Creator, row.DepartmentId, claim, token);
            return next;
        }, ct);

    private Task<EstimateDraftReceiptV2> DraftCommand<T>(Guid key, string action, Guid? id, string? etag, T request,
        Func<OperationsAccessV1, OperationsAccessV1, T, CancellationToken, Task<EstimateFullDraftV2>> decide, CancellationToken ct)
    {
        if (key == Guid.Empty) throw Failure("EST_DRAFT_COMMAND_KEY_REQUIRED", 400);
        var intent = OperationsOwnerV1.Freeze(request);
        var hash = CommercialCanonicalV1.Digest("EST-DRAFT-COMMAND-2", new { action, id, etag, request = intent });
        var input = Encode(new { hash });
        return Retry(() => DraftAccess(true, async (access, read, token) =>
        {
            await prices.LockEstimateCommand(key, token);
            var original = await ReadDraftCommand(access, read, key, token);
            if (original is { } decided)
            {
                if (id is Guid requested && requested != decided.Receipt.EstimateId)
                    await ReadFull(access, read, requested, null, token);
                if (!Matches(decided.Original, input)) throw Failure("KEY_REUSED_WITH_DIFFERENT_INTENT");
                return decided.Receipt;
            }
            if (await Load(access, read, key, token) is not null ||
                await ReadCalculationCommand(access, read, key, token) is not null)
            {
                if (id is Guid requested) await ReadFull(access, read, requested, null, token);
                throw Failure("KEY_REUSED_WITH_DIFFERENT_INTENT");
            }
            var result = await decide(access, read, intent, token);
            var receipt = new EstimateDraftReceiptV2(key, action, result.EstimateId, result.DraftRevision, result.ETag, "COMMITTED");
            await journal.Store(DraftOwner, DraftContract, key, access.ActorId, input, receipt, [result.EstimateId],
                new { access.ActorId, access.ReadScopeVersion, action, result.DraftRevision, result.EstimateId }, token);
            return receipt;
        }, ct), ct);
    }

    private async Task<(Original Original, EstimateDraftReceiptV2 Receipt)?> ReadDraftCommand(OperationsAccessV1 access,
        OperationsAccessV1 read, Guid key, CancellationToken ct)
    {
        var original = await journal.Read(DraftOwner, key, ct);
        if (original is null) return null;
        if (original.Actor != access.ActorId || original.State != "COMMITTED" || original.Contract != DraftContract)
            throw Missing();
        var receipt = JsonSerializer.Deserialize<EstimateDraftReceiptV2>(original.Result);
        if (receipt is null || receipt.CommandKey != key || receipt.DraftRevision <= 0 ||
            !original.Objects.SequenceEqual([receipt.EstimateId])) throw Failure("EST_DRAFT_ORIGINAL_UNPROVEN", 503);
        var (_, draft) = await ReadFull(access, read, receipt.EstimateId, receipt.DraftRevision, ct);
        if (draft.ETag != receipt.ETag) throw Failure("EST_DRAFT_ORIGINAL_UNPROVEN", 503);
        return (original, receipt);
    }

    private async Task<T> DraftAccess<T>(bool write,
        Func<OperationsAccessV1, OperationsAccessV1, CancellationToken, Task<T>> body, CancellationToken ct)
    {
        async Task<T> Run(OperationsAccessV1 access, CancellationToken token)
        {
            var read = await RequireEstimateRead(access, token);
            await store.RequireFullCatalog(token);
            return await body(access, read, token);
        }
        try { return write ? await prices.WriteForEstimate(Run, ct, fullDraft: true) : await prices.ReadForEstimate(Run, ct, fullDraft: true); }
        catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404) { throw Missing(); }
    }

    private async Task<(EstimateSheetPriceStoreV2.DraftRow Row, EstimateFullDraftV2 Draft)> ReadFull(
        OperationsAccessV1 access, OperationsAccessV1 read, Guid id, long? revision, CancellationToken ct)
    {
        if (id == Guid.Empty || revision is <= 0 or > MaximumRevision) throw Missing();
        var row = await store.ReadDraft(id, revision, ct) ?? throw Missing();
        if (!await read.CanAccessEstimateDraft(row.Creator, row.DepartmentId, ct)) throw Missing();
        var original = row.Original().Full;
        if (original is null || original.EstimateId != id || original.DraftRevision != row.Revision) throw Missing();
        await store.RequireFullMetadata(original, ct);
        await RequireDraftDisclosure(access, original, ct);
        if (original.Parent is { } parent)
        {
            var parentRow = await store.ReadDraft(parent.EstimateId, parent.DraftRevision, ct) ?? throw Missing();
            if (!await read.CanAccessEstimateDraft(parentRow.Creator, parentRow.DepartmentId, ct) ||
                parentRow.Original().Full is not { } parentDraft) throw Missing();
            await store.RequireFullMetadata(parentDraft, ct);
            if (parent.Version is { } version)
            {
                if (draftOriginals is null) throw Missing();
                parentDraft = await draftOriginals.SealedVersion(access, parentDraft, version, ct);
                if (parentDraft.EstimateId != parent.EstimateId || parentDraft.DraftRevision != parent.DraftRevision)
                    throw Missing();
            }
            await RequireDraftDisclosure(access, parentDraft, ct);
        }
        return (row, original);
    }

    private SourceContext OpenContext(OperationsAccessV1 access, EstimateFullDraftV2 draft, string value, Guid candidate)
    {
        if (value is not { Length: > 0 and <= 200_000 } || candidate == Guid.Empty) throw Invalid("EST_CONTEXT_INVALID");
        SourceContext? context;
        try { context = JsonSerializer.Deserialize<SourceContext>(draftContexts.Unprotect(value), CommercialCanonicalV1.Json); }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException)
        { throw Invalid("EST_CONTEXT_INVALID"); }
        if (context is null || context.Tenant != db.CurrentTenantId || access.ActorId != context.Actor ||
            context.EstimateId != draft.EstimateId || context.LegalEntity != draft.LegalEntityKey ||
            context.BaseCd != draft.BaseCd || context.Candidate.CandidateId != candidate)
            throw Missing();
        return context;
    }

    private async Task<EstimateSourceCandidateV2> CheckContextSource(OperationsAccessV1 access, EstimateFullDraftV2 draft,
        SourceContext context, CancellationToken ct)
    {
        var query = context.Query with { Version = context.Candidate.Reference.Version };
        // 再过来源普通读门，之后才解释失效的上下文。
        var source = await ReadSource(access, draft, query, true, null, ct);
        if (context.Revision != draft.DraftRevision || context.ExpiresAt <= clock.GetUtcNow() ||
            source.Reference != context.Candidate.Reference ||
            source.OwnerWatermark != context.Candidate.OwnerWatermark ||
            source.PaperCoverageEvidence?.CoveragePolicy != context.Candidate.PaperCoverageEvidence?.CoveragePolicy ||
            CommercialCanonicalV1.Digest("EST-SOURCE-2", source.Value) !=
            CommercialCanonicalV1.Digest("EST-SOURCE-2", context.Candidate.Value))
            throw Failure("EST_CONTEXT_STALE", 412);
        return source;
    }

    private async Task<EstimateDraftMainLinkV2> BindMain(OperationsAccessV1 access, EstimateFullDraftV2 draft,
        EstimateMainRequestOriginalV2 source, string? option, CancellationToken ct)
    {
        if (!SheetPriceProfileCatalogV1.Code(option, 100)) throw Invalid("EST_MAIN_OPTION_REQUIRED");
        var link = new EstimateDraftMainLinkV2(source.Reference.Owner, source.RootKey, option!, source.Reference,
            source.SourceHandoff, source.Customer, source.Mapping);
        if (draft.MainSource is { } prior)
        {
            if (prior.Owner != link.Owner || prior.RootKey != link.RootKey || prior.OptionKey != link.OptionKey ||
                prior.Reference != link.Reference && source.Predecessor != prior.Reference)
                throw Failure("SOURCE_LINEAGE_CONFLICT");
        }
        else
        {
            await prices.LockEstimateClaim(draft.LegalEntityKey, link, ct);
            var occupied = await store.ReadClaim(draft.LegalEntityKey, link, ct);
            if (occupied is Guid other)
            {
                var read = await RequireEstimateRead(access, ct);
                await ReadFull(access, read, other, null, ct);
                throw Failure("SOURCE_LINEAGE_CONFLICT");
            }
        }
        ValidateMainCustomer(draft, link);
        return link;
    }

    private async Task RequireMainClaim(OperationsAccessV1 access, EstimateFullDraftV2 draft, bool requireCurrent,
        CancellationToken ct)
    {
        if (draft.MainSource is not { } main) return;
        if (!Guid.TryParse(main.Reference.Id, out var id)) throw Missing();
        var actual = await ReadMain(access, draft, id, main.Reference.Version, requireCurrent, ct);
        if (actual.Reference != main.Reference || actual.RootKey != main.RootKey ||
            actual.SourceHandoff != main.SourceHandoff || actual.Customer != main.Customer || actual.Mapping != main.Mapping ||
            await store.ReadClaim(draft.LegalEntityKey, main, ct) != draft.EstimateId)
            throw Failure("SOURCE_CLAIM_REQUIRED", 422);
        ValidateMainCustomer(draft, main);
    }

    private static void ValidateMainCustomer(EstimateFullDraftV2 draft, EstimateDraftMainLinkV2 main)
    {
        if (draft.Body.Customer is null && main.Customer is null) return;
        var source = Resolve(draft.Bindings.ToDictionary(x => x.Reference.BindingId), draft.Body.Customer, "CUSTOMER").Source;
        if (main.Customer is not { } customer || source is null ||
            source.Id != customer.Id.ToString("D") || source.Owner != customer.Owner ||
            source.Version != customer.Version || source.Digest != customer.Digest)
            throw Invalid("EST_MAIN_CUSTOMER_MISMATCH");
    }

    private static EstimatePriceDraftCoverageV2 ToCoverage(EstimateFullDraftV2 draft)
    {
        var bindings = draft.Bindings.ToDictionary(x => x.Reference.BindingId);
        var customer = draft.Body.Customer is null ? null :
            Resolve(bindings, draft.Body.Customer, "CUSTOMER").Source;
        var customerRef = customer is null ? null : new BusinessPartnerIdentityRefV1(customer.Owner,
            Guid.Parse(customer.Id), customer.Version, customer.Digest);
        var lines = draft.Body.Paper is { PrimaryModel: "WHOLE_SHEET", Composition: { } composition }
            ? draft.Body.Materials.Where(x => x is { PaperRole: "WHOLE_SHEET", CostDisposition: "COSTED" } &&
                  x.Identity.Kind == "OWNER_REFERENCE")
                .Select(x => new EstimatePriceDraftMaterialV2(x.MaterialId,
                    Resolve(bindings, x.Identity.MaterialBinding, "MATERIAL").Source!, composition))
                .OrderBy(x => x.MaterialId).ToArray()
            : [];
        return new(draft.EstimateId, draft.LegalEntityKey, draft.BaseCd, customerRef, lines, draft.Body.Quantities) { Full = draft };
    }
}
