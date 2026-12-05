using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Fin.ManufacturingFinanceScopeV1;
using static CP6.Core.Services.Fin.ManufacturingRateStoreV1;

namespace CP6.Core.Services.Fin;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ManufacturingRateDraftV1(Guid WorkCenterId, Guid OperationProfileId, CostCenterVersionLocatorV1 CostCenter,
    Guid PolicyVersionId, Guid BasisId, string LaborRate, string OverheadRate, DateOnly From, DateOnly? ToExclusive);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ManufacturingRateTransitionV1(long ExpectedRevision);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ManufacturingRatePublishV1(Guid PreviewToken);

public sealed record ManufacturingRateSegmentV1(Guid RateId, DateOnly From, DateOnly? ToExclusive);
public sealed record ManufacturingRateStatusV1(Guid RateId, string State, long Revision)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? CommandId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? PreviousRateId { get; init; }
}
public sealed record ManufacturingRatePreviewV1(Guid Token, Guid RateId, long TimelineRevision,
    ManufacturingRateSegmentV1[] Before, ManufacturingRateSegmentV1[] After)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? ControlRevision { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ControlState { get; init; }
}

public sealed partial class ManufacturingRateOwnerV1 : IFinMasterUseConsumerV1
{
    private readonly CP6Context db;
    private readonly OperationsOwnerV1 owner;
    private readonly ManufacturingFinanceScopeV1 scope;
    private readonly CostPolicySourcesV1? policySources;
    private readonly ManufacturingRateStoreV1 store;
    private readonly FinanceCostCommandJournalV1 journal;
    private readonly GlAccountWorkflowOwnerV1? financeMaster;
    FinMasterConsumerIntentsV1 IFinMasterUseConsumerV1.UseIntents => new(db);
    private const string Draft = "rate-draft";
    private const string Review = "rate-review";
    private const string Release = "rate-release";

    public ManufacturingRateOwnerV1(CP6Context db, OperationsOwnerV1 owner, ManufacturingFinanceScopeV1 scope,
        CostPolicySourcesV1? policySources = null, GlAccountWorkflowOwnerV1? financeMaster = null)
    {
        this.db = db;
        this.owner = owner;
        this.scope = scope;
        this.policySources = policySources;
        this.financeMaster = financeMaster;
        store = new(db);
        journal = new(db);
    }

    public Task<object> OptionsAsync(string? legalEntityKey, string? ledgerKey, CancellationToken ct)
        => owner.ExecuteAsync<object>(OperationsOwnerV1.FinCost, "view", true, async (access, token) =>
        {
            if ((legalEntityKey == null) != (ledgerKey == null))
                throw Error("FINANCE_CONTEXT_INCOMPLETE", 422);
            await scope.GateAsync(false, token);
            var ledgers = await scope.ListAsync(access.ActorId, token);
            var choices = new List<FinanceContextChoiceV1>(ledgers.Length);
            FinanceScopeV1? selected = null;
            Guid? contextToken = null;
            string[] currencies = [];
            DateOnly? businessDate = null;
            foreach (var ledger in ledgers)
            {
                var issued = await scope.IssueContextAsync(ledger.Id, access.ActorId, token);
                choices.Add(new(issued, ledger.LegalEntityKey, ledger.LedgerKey));
                if (ledger.LegalEntityKey == legalEntityKey && ledger.LedgerKey == ledgerKey)
                {
                    contextToken = issued;
                    selected = ledger.Scope(db.CurrentTenantId);
                    currencies = [ledger.Currency];
                    businessDate = ledger.BusinessDate;
                }
            }
            if (legalEntityKey != null && selected == null)
                throw Error("FINANCE_CONTEXT_NOT_FOUND", 404);
            return new
            {
                contextToken, scope = selected, contexts = choices, financeContextRef = (object?)null,
                availability = selected == null ? "UNPROVEN" : "AVAILABLE",
                actions = Array.Empty<object>(), readFields = Array.Empty<string>(), writeFields = Array.Empty<string>(),
                businessDate, currencies, asOf = DateTimeOffset.UtcNow, isExecutionPermit = false,
            };
        }, ct);

    public Task<object> CentersAsync(Guid context, DateOnly? businessDate, CancellationToken ct)
        => scope.WithContextAsync<object>(owner, context, "view", false, async (ledger, access, token) => new
        {
            items = Array.Empty<object>(), masters = await scope.ListCentersAsync(ledger.Id, access.ActorId,
                businessDate ?? ledger.BusinessDate, token), nextCursor = (string?)null,
            snapshotId = Guid.NewGuid(), coverage = "COMPLETE_AUTHORIZED_VIEW", asOf = DateTimeOffset.UtcNow,
        }, ct);

    public Task<ManufacturingRateStatusV1> DraftAsync(Guid context, ManufacturingRateDraftV1 command, CancellationToken ct)
        => scope.WithContextAsync(owner, context, Draft, true, async (ledger, access, token) =>
        {
            if (command.CostCenter == null || command.From == default || command.ToExclusive <= command.From)
                throw Error("RATE_DRAFT_INVALID", 422);
            await scope.RequireLocatorAsync(ledger.Id, access.ActorId, command.CostCenter, token);
            var rate = new RateRow
            {
                Id = Guid.NewGuid(), Maker = access.ActorId, WorkCenterId = command.WorkCenterId,
                OperationId = command.OperationProfileId, CenterId = command.CostCenter.RootId,
                CenterVersionId = command.CostCenter.VersionId, PolicyVersionId = command.PolicyVersionId, BasisId = command.BasisId,
                From = command.From, ToExclusive = command.ToExclusive,
                LaborRate = ParseRate(command.LaborRate), OverheadRate = ParseRate(command.OverheadRate),
            };
            await RequireSourcesAsync(ledger, access, rate, true, token);
            await store.InsertAsync(ledger.Id, rate, token);
            return new ManufacturingRateStatusV1(rate.Id, "DRAFT", 1);
        }, ct);

    public Task<ManufacturingRateStatusV1> SubmitAsync(Guid context, Guid id, ManufacturingRateTransitionV1 command, CancellationToken ct)
        => scope.WithContextAsync(owner, context, Draft, true, async (ledger, access, token) =>
        {
            var rate = await store.RateAsync(ledger.Id, id, token);
            await RequireLegacyRootAsync(ledger, rate, token);
            return await SubmitAsync(ledger, access, rate, command.ExpectedRevision, token);
        }, ct);

    public Task<ManufacturingRateStatusV1> ReviewAsync(Guid context, Guid id, ManufacturingRateTransitionV1 command, CancellationToken ct)
        => scope.WithContextAsync(owner, context, Review, true, async (ledger, access, token) =>
        {
            var rate = await store.RateAsync(ledger.Id, id, token);
            await RequireLegacyRootAsync(ledger, rate, token);
            return await ReviewAsync(ledger, access, rate, command.ExpectedRevision, token);
        }, ct);

    public Task<ManufacturingRatePreviewV1> PreviewAsync(Guid context, Guid id, ManufacturingRateTransitionV1 command, CancellationToken ct)
        => scope.WithContextAsync(owner, context, Release, true, async (ledger, access, token) =>
        {
            var rate = await store.RateAsync(ledger.Id, id, token);
            await RequireLegacyRootAsync(ledger, rate, token);
            return await PreviewAsync(ledger, access, rate, command.ExpectedRevision, false, token);
        }, ct);

    public Task<ManufacturingRateStatusV1> PublishAsync(Guid context, Guid id, ManufacturingRatePublishV1 command, CancellationToken ct)
        => scope.WithContextAsync(owner, context, Release, true, async (ledger, access, token) =>
        {
            await store.RequirePreviewAsync(ledger.Id, id, access.ActorId, command.PreviewToken, token);
            var rate = await store.RateAsync(ledger.Id, id, token);
            await RequireLegacyRootAsync(ledger, rate, token);
            return await PublishAsync(ledger, access, rate, command.PreviewToken, false, token);
        }, ct);

    private async Task RequireLegacyRootAsync(LedgerRow ledger, RateRow rate, CancellationToken ct)
    {
        if (await store.ManagedHeadAsync(ledger.Id, rate, ct) != null)
            throw Error("RATE_VERSION_NOT_FOUND", 404);
    }

    private async Task<ManufacturingRateStatusV1> SubmitAsync(LedgerRow ledger, OperationsAccessV1 access,
        RateRow rate, long revision, CancellationToken ct)
    {
        Expect(rate, revision, "DRAFT");
        if (rate.Maker != access.ActorId)
            throw Error("RATE_VERSION_NOT_FOUND", 404);
        await RequireSourcesAsync(ledger, access, rate, true, ct);
        await store.SubmitAsync(ledger.Id, rate, ct);
        return new(rate.Id, "SUBMITTED", rate.Revision + 1);
    }

    private async Task<ManufacturingRateStatusV1> ReviewAsync(LedgerRow ledger, OperationsAccessV1 access,
        RateRow rate, long revision, CancellationToken ct)
    {
        Expect(rate, revision, "SUBMITTED");
        if (rate.Maker == access.ActorId)
            throw Error("RATE_REVIEW_INDEPENDENCE_REQUIRED", 403);
        var qualification = await scope.QualificationAsync(ledger.Id, access.ActorId, Review, ct);
        await RequireSourcesAsync(ledger, access, rate, false, ct);
        access.AtCommit(async final => { await scope.QualificationAsync(ledger.Id, access.ActorId, Review, final); });
        await store.ApproveAsync(ledger.Id, rate, access.ActorId, qualification, ct);
        return new(rate.Id, "APPROVED", rate.Revision + 1);
    }

    private async Task<ManufacturingRatePreviewV1> PreviewAsync(LedgerRow ledger, OperationsAccessV1 access,
        RateRow rate, long revision, bool managed, CancellationToken ct)
    {
        Expect(rate, revision, "APPROVED");
        await RequireReleaseAsync(ledger, access, rate, ct);
        var head = await store.HeadAsync(ledger.Id, rate, ct);
        var before = await store.SegmentsAsync(ledger.Id, rate, ct);
        if (managed)
            await RequireTimelineVisibilityAsync(ledger, access, before, ct);
        var key = Guid.NewGuid();
        await store.InsertPreviewAsync(ledger.Id, rate, access.ActorId, key, head, ct);
        var timeline = new ManufacturingRatePreviewV1(key, rate.Id, head, before, Replace(before, rate));
        if (!managed)
            return timeline;
        var control = await store.ControlAsync(ledger.Id, rate, ct);
        return timeline with { ControlRevision = control?.Revision ?? 0, ControlState = control?.State ?? "SUSPENDED" };
    }

    private async Task<ManufacturingRateStatusV1> PublishAsync(LedgerRow ledger, OperationsAccessV1 access, RateRow rate,
        Guid preview, bool managed, CancellationToken ct)
    {
        var replay = await store.RequirePreviewAsync(ledger.Id, rate.Id, access.ActorId, preview, ct);
        if (replay.Released)
        {
            await scope.QualificationAsync(ledger.Id, access.ActorId, Release, ct);
            await RequireSourceAuthorityAsync(access, rate, false, ct, replay.SourceProductId);
            return new(rate.Id, rate.State, rate.Revision);
        }
        var release = await RequireReleaseAsync(ledger, access, rate, ct);
        var head = await store.HeadAsync(ledger.Id, rate, ct);
        var before = await store.SegmentsAsync(ledger.Id, rate, ct);
        if (managed)
            await RequireTimelineVisibilityAsync(ledger, access, before, ct);
        Guid? centerUse = null;
        if (release.ManagedCenter)
        {
            var item = new ManufacturingCenterUseV1.Item(rate.Id, rate.Id, rate.CenterId, rate.CenterVersionId, rate.OperationId);
            centerUse = await ManufacturingCenterUseV1.EnlistAsync(db,
                new(ledger.Id, access.ActorId, ledger.BusinessDate, ledger.Currency, [item]),
                ManufacturingCenterUseV1.RateRelease, rate.Id, head + 1, ct);
        }
        await store.ReleaseAsync(ledger.Id, rate, access.ActorId, release.Qualification, preview,
            head, before, Replace(before, rate), release.ProductId, centerUse, ct);
        if (managed && before.Length == 0 && (await store.ControlAsync(ledger.Id, rate, ct))?.State == "SUSPENDED")
            await store.AppendControlAsync(ledger.Id, rate, head + 1, access.ActorId, "ACTIVE", "首次批准发布", ct);
        return new(rate.Id, "RELEASED", rate.Revision + 1);
    }

    private async Task<(Guid Qualification, Guid ProductId, bool ManagedCenter)> RequireReleaseAsync(LedgerRow ledger,
        OperationsAccessV1 access, RateRow rate, CancellationToken ct)
    {
        if (rate.State != "APPROVED")
            throw Error("RATE_APPROVAL_REQUIRED", 409);
        if (!rate.ReviewOriginalActor)
            throw Error("FINANCE_RATE_REVIEW_ORIGIN_UNPROVEN", 409);
        var qualification = await scope.QualificationAsync(ledger.Id, access.ActorId, Release, ct);
        await RequireReviewerAsync(ct);
        var (product, managed) = await RequireSourcesAsync(ledger, access, rate, false, ct);
        await new CostPolicyOriginalV1(db, policySources).HoldAsync(ledger, rate.PolicyVersionId, access, null, ct);
        access.AtCommit(async final =>
        {
            await scope.QualificationAsync(ledger.Id, access.ActorId, Release, final);
            await RequireReviewerAsync(final);
        });
        return (qualification, product, managed);

        async Task RequireReviewerAsync(CancellationToken token)
        {
            await owner.RequireCurrentFinanceReviewerAsync(Review, rate.Reviewer!.Value, token);
            if (await scope.QualificationAsync(ledger.Id, rate.Reviewer.Value, Review, token) != rate.ReviewQualificationId)
                throw Error("FINANCE_QUALIFICATION_REQUIRED", 403);
        }
    }

    private async Task<(Guid ProductId, bool ManagedCenter)> RequireSourcesAsync(LedgerRow ledger, OperationsAccessV1 access,
        RateRow rate, bool write, CancellationToken ct)
    {
        var product = await RequireSourceAuthorityAsync(access, rate, write, ct);
        if (rate.WorkCenterSourceJson != null)
            await PinSourcesAsync(access, rate, false, ct);
        return (product, await store.RequireInputsAsync(ledger, rate, ct));
    }

    private async Task<Guid> RequireSourceAuthorityAsync(OperationsAccessV1 access, RateRow rate, bool write,
        CancellationToken ct, Guid? recordedProduct = null)
    {
        var grants = await access.ActionAsync(OperationsOwnerV1.ProcessCostRate, write ? "edit" : "query", ct);
        if (write)
        {
            grants.RequireRateWrite("LaborRate");
            grants.RequireRateWrite("OverheadRate");
        }
        else
            grants.RequireUnmaskedRates();
        await grants.RequirePublishedRateCenterAsync(rate.WorkCenterId, rate.Maker, ct);
        return await RequireProductScopeAsync(access, rate, ct, recordedProduct);
    }

    private async Task<Guid> RequireProductScopeAsync(OperationsAccessV1 access, RateRow rate, CancellationToken ct,
        Guid? recordedProduct = null)
    {
        var products = await access.SourceAsync(OperationsOwnerV1.Product, ct);
        var visibleProducts = products.Products();
        var id = recordedProduct is Guid original
            ? await visibleProducts.Where(product => product.Id == original).Select(product => (Guid?)product.Id).SingleOrDefaultAsync(ct)
            : await (from step in db.ProductProcesses
                join product in visibleProducts on step.ProductCd equals product.ProductCd
                where step.Id == rate.OperationId && !step.IsDeleted
                select (Guid?)product.Id).SingleOrDefaultAsync(ct);
        return id ?? throw Error("OPERATION_PROFILE_NOT_FOUND", 404);
    }

    private static void Expect(RateRow rate, long revision, string state)
    {
        if (rate.Revision != revision)
            throw Error("RATE_VERSION_STALE", 412);
        if (rate.State != state)
            throw Error("RATE_STATE_INVALID", 409);
    }

    private static decimal ParseRate(string? value)
    {
        if (value == null || !Regex.IsMatch(value, @"\A(?:0|[1-9][0-9]{0,19})(?:\.[0-9]{1,8})?\z", RegexOptions.CultureInvariant))
            throw Error("RATE_PRECISION_INVALID", 422);
        return decimal.Parse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
    }

    private static ManufacturingRateSegmentV1[] Replace(ManufacturingRateSegmentV1[] before, RateRow rate)
    {
        var after = new List<ManufacturingRateSegmentV1>();
        foreach (var segment in before)
        {
            if (segment.ToExclusive <= rate.From || segment.From >= rate.ToExclusive)
            {
                after.Add(segment);
                continue;
            }
            if (segment.From < rate.From)
                after.Add(segment with { ToExclusive = rate.From });
            if (rate.ToExclusive is { } end && (segment.ToExclusive == null || segment.ToExclusive > end))
                after.Add(segment with { From = end });
        }
        after.Add(new(rate.Id, rate.From, rate.ToExclusive));
        return after.OrderBy(segment => segment.From).ToArray();
    }
}
