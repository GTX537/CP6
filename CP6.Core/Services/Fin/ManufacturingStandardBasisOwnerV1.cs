using System.Security.Cryptography;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Fin.ManufacturingFinanceScopeV1;
using static CP6.Core.Services.Fin.ManufacturingStandardBasisStoreV1;

namespace CP6.Core.Services.Fin;

public sealed class ManufacturingStandardBasisOwnerV1(CP6Context db, OperationsOwnerV1 owner, ManufacturingFinanceScopeV1 scope,
    CostPolicySourcesV1? policySources = null, IDataProtectionProvider? selectionProtection = null)
{
    private const string Review = "basis-review";
    private const string Release = "basis-release";
    private readonly ManufacturingStandardBasisStoreV1 store = new(db);
    private readonly ManufacturingStandardBasisSourcesV1 sources = new(db, policySources);

    public async Task<object> SelectAsync(Guid context, Guid workOrder, CancellationToken ct)
    {
        try
        {
            return await scope.WithContextAsync<object>(owner, context, "basis-view", false, async (ledger, access, token) =>
            {
                await sources.RequireOrderAsync(ledger.Id, workOrder, access, token);
                var row = await store.SelectedAsync(ledger.Id, workOrder, token);
                var empty = new { items = Array.Empty<object>(), isExecutionPermit = false };
                if (row == null)
                    return empty;
                StandardBasisBodyV1 body;
                try
                {
                    body = await RequireVisibleAsync(ledger.Id, row, access, token);
                }
                catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404)
                {
                    return empty;
                }
                if (row.State != "PUBLISHED" || row.From > ledger.BusinessDate || row.ToExclusive <= ledger.BusinessDate)
                    return empty;
                var locator = new BasisSelection(db.CurrentTenantId, ledger.Id, access.ActorId, workOrder, row.Id, row.PolicyVersionId);
                var selection = SelectionProtector().Protect(JsonSerializer.Serialize(locator), TimeSpan.FromMinutes(10));
                return new { items = new[] { new { kind = "STANDARD", token = selection, reference = row.Reference,
                    targetQuantity = StandardBasisBodyV1.DecimalText(body.TargetQuantity), body.OutputUnit, body.Currency } },
                    isExecutionPermit = false };
            }, ct);
        }
        catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404)
        {
            throw MissingSelection();
        }
    }

    public async Task<object> ReadSelectionAsync(Guid context, string selection, CancellationToken ct)
    {
        try
        {
            return await scope.WithContextAsync<object>(owner, context, "basis-view", false, async (ledger, access, token) =>
            {
                var pointer = ReadSelection(selection);
                if (pointer.Tenant != db.CurrentTenantId || pointer.Ledger != ledger.Id || pointer.Actor != access.ActorId)
                    throw MissingSelection();
                var row = await store.ReadAsync(ledger.Id, pointer.Version, token);
                if (row.WorkOrderId != pointer.WorkOrder || row.PolicyVersionId != pointer.Policy)
                    throw MissingSelection();
                var body = await RequireVisibleAsync(ledger.Id, row, access, token);
                return new { kind = "STANDARD", reference = row.Reference, row.State, row.Selected, row.From, row.ToExclusive,
                    body = body.ToView(), isExecutionPermit = false };
            }, ct);
        }
        catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404)
        {
            throw MissingSelection();
        }
    }

    private BasisSelection ReadSelection(string selection)
    {
        if (selection.Length is 0 or > 2048)
            throw MissingSelection();
        try
        {
            return JsonSerializer.Deserialize<BasisSelection>(SelectionProtector().Unprotect(selection)) ?? throw MissingSelection();
        }
        catch (Exception error) when (error is CryptographicException or JsonException or FormatException)
        {
            throw MissingSelection();
        }
    }

    private ITimeLimitedDataProtector SelectionProtector()
        => selectionProtection?.CreateProtector("CP6.FinanceCosting.StandardBasisSelection.v1").ToTimeLimitedDataProtector()
            ?? throw Error("STANDARD_BASIS_SELECTION_UNAVAILABLE", 503);

    private static OrderPriceCorrectionException MissingSelection() => Error("STANDARD_BASIS_SELECTION_NOT_FOUND", 404);

    private sealed record BasisSelection(Guid Tenant, Guid Ledger, Guid Actor, Guid WorkOrder, Guid Version, Guid Policy);

    public Task<StandardBasisStatusV1> SubmitAsync(Guid context, StandardBasisSubmissionV1 command, CancellationToken ct)
        => scope.WithContextAsync<StandardBasisStatusV1>(owner, context, "basis-submit", true, async (ledger, access, token) =>
        {
            RequireReason(command.CommandId, command.Reason);
            if (command.From == default || command.ToExclusive <= command.From || command.Materials == null || command.Times == null
                || command.Materials.Length > 1000 || command.Times.Length > 500
                || command.ZeroBasisReference != null &&
                    (string.IsNullOrWhiteSpace(command.ZeroBasisReference) || command.ZeroBasisReference.Length > 256))
                throw Error("STANDARD_BASIS_SUBMISSION_INVALID", 422);
            var order = await sources.RequireOrderAsync(ledger.Id, command.WorkOrderId, access, token);
            var request = JsonSerializer.Serialize(command);
            var replay = await store.ReplayAsync(ledger.Id, access.ActorId, command.CommandId, request, token);
            if (replay != null)
            {
                await RequireVisibleAsync(ledger.Id, await store.ReadAsync(ledger.Id, replay.Id, token), access, token);
                if (!replay.Matches)
                    throw Error("FINANCE_COMMAND_CONFLICT", 409);
                return new(replay.Id, replay.Sequence, "SUBMITTED", 1);
            }
            if (await store.HeadAsync(ledger.Id, order.Id, token) != command.PreviousVersionId)
                throw Error("STANDARD_BASIS_HEAD_STALE", 412);
            await sources.RequirePolicyAsync(ledger.Id, command.PolicyVersionId, ledger.Currency, command.From, command.ToExclusive, token);
            var body = await sources.BuildAsync(order, ledger, access, command, token);
            var id = Guid.NewGuid();
            var sequence = await store.InsertAsync(ledger.Id, id, access.ActorId, command, body, request, token);
            return new(id, sequence, "SUBMITTED", 1);
        }, ct);

    public Task<StandardBasisStatusV1> ReviewAsync(Guid context, Guid id, StandardBasisReviewV1 command, CancellationToken ct)
        => scope.WithContextAsync<StandardBasisStatusV1>(owner, context, Review, true, async (ledger, access, token) =>
        {
            RequireReason(command.CommandId, command.Reason);
            var row = await store.ReadAsync(ledger.Id, id, token);
            if (row.Maker == access.ActorId)
                throw Error("FINANCE_REVIEW_INDEPENDENCE_REQUIRED", 403);
            var proven = await scope.QualificationAsync(ledger.Id, access.ActorId, Review, token);
            var body = await RequireVisibleAsync(ledger.Id, row, access, token);
            if (row.Reviewer == access.ActorId && row.ReviewKey == command.CommandId)
                return command.ExpectedRevision == 1 && row.ReviewReason == command.Reason ? At(row, "APPROVED", 2)
                    : throw Error("FINANCE_COMMAND_CONFLICT", 409);
            RequireState(row, command.ExpectedRevision, "SUBMITTED");
            await sources.RequireCurrentControlledRatesAsync(ledger, body, access, token);
            await sources.RequirePolicyAsync(ledger.Id, row.PolicyVersionId, ledger.Currency, row.From, row.ToExclusive, token);
            await new CostPolicyOriginalV1(db, policySources).AdoptAsync(ledger, row.PolicyVersionId, access, "STANDARD", token);
            access.AtCommit(async final => { await scope.QualificationAsync(ledger.Id, access.ActorId, Review, final); });
            await store.ApproveAsync(ledger.Id, id, access.ActorId, proven, command, token);
            return At(row, "APPROVED", 2);
        }, ct);

    public Task<StandardBasisStatusV1> PublishAsync(Guid context, Guid id, StandardBasisReleaseV1 command, CancellationToken ct)
        => scope.WithContextAsync<StandardBasisStatusV1>(owner, context, Release, true, async (ledger, access, token) =>
        {
            if (command.CommandId == Guid.Empty) throw Error("STANDARD_BASIS_COMMAND_INVALID", 422);
            var row = await store.ReadAsync(ledger.Id, id, token);
            var body = await RequireVisibleAsync(ledger.Id, row, access, token);
            var proven = await scope.QualificationAsync(ledger.Id, access.ActorId, Release, token);
            if (row.Publisher == access.ActorId && row.ReleaseKey == command.CommandId)
                return command.ExpectedRevision == 2 ? At(row, "PUBLISHED", 3) : throw Error("FINANCE_COMMAND_CONFLICT", 409);
            RequireState(row, command.ExpectedRevision, "APPROVED");
            await sources.RequireCurrentControlledRatesAsync(ledger, body, access, token);
            if (row.From > ledger.BusinessDate || row.ToExclusive <= ledger.BusinessDate)
                throw Error("STANDARD_BASIS_NOT_EFFECTIVE", 409);
            if (await store.HeadAsync(ledger.Id, row.WorkOrderId, token) != row.PreviousId)
                throw Error("STANDARD_BASIS_HEAD_STALE", 412);
            await sources.RequirePolicyAsync(ledger.Id, row.PolicyVersionId, ledger.Currency, row.From, row.ToExclusive, token);
            await RequireReviewerAsync(token);
            await new CostPolicyOriginalV1(db, policySources).AdoptAsync(ledger, row.PolicyVersionId, access, "STANDARD", token);
            access.AtCommit(async final =>
            {
                await scope.QualificationAsync(ledger.Id, access.ActorId, Release, final);
                await RequireReviewerAsync(final);
            });
            await store.PublishAsync(ledger.Id, row, access.ActorId, proven, command.CommandId, token);
            return At(row, "PUBLISHED", 3);

            async Task RequireReviewerAsync(CancellationToken current)
            {
                var reviewer = row.Reviewer!.Value;
                await owner.RequireCurrentFinanceReviewerAsync(Review, reviewer, current);
                if (await scope.QualificationAsync(ledger.Id, reviewer, Review, current) != row.ReviewQualificationId)
                    throw Error("FINANCE_QUALIFICATION_REQUIRED", 403);
            }
        }, ct);

    public Task<StandardBasisStatusV1> RevokeAsync(Guid context, Guid id, StandardBasisReviewV1 command, CancellationToken ct)
        => scope.WithContextAsync<StandardBasisStatusV1>(owner, context, "basis-revoke", true, async (ledger, access, token) =>
        {
            RequireReason(command.CommandId, command.Reason);
            var row = await store.ReadAsync(ledger.Id, id, token);
            await RequireVisibleAsync(ledger.Id, row, access, token);
            if (row.Revoker == access.ActorId && row.RevokeKey == command.CommandId)
                return command.ExpectedRevision == 3 && row.RevokeReason == command.Reason ? At(row, "REVOKED", 4)
                    : throw Error("FINANCE_COMMAND_CONFLICT", 409);
            RequireState(row, command.ExpectedRevision, "PUBLISHED");
            await store.RevokeAsync(ledger.Id, id, access.ActorId, command, token);
            return At(row, "REVOKED", 4);
        }, ct);

    public Task<object> ReadAsync(Guid context, Guid id, CancellationToken ct)
        => scope.WithContextAsync<object>(owner, context, "basis-view", false, async (ledger, access, token) =>
        {
            var row = await store.ReadAsync(ledger.Id, id, token);
            var body = await RequireVisibleAsync(ledger.Id, row, access, token);
            return new { version = At(row, row.State, row.Revision), row.Selected,
                row.WorkOrderId, row.PolicyVersionId, row.From, row.ToExclusive, body = body.ToView() };
        }, ct);

    public Task<object> ReadComparisonAsync(Guid context, Guid workOrder, long number, CancellationToken ct)
        => scope.WithContextAsync<object>(owner, context, "basis-view", false, async (ledger, access, token) =>
        {
            await access.ActionAsync(OperationsOwnerV1.FinCost, "view", token);
            var order = await sources.RequireOrderAsync(ledger.Id, workOrder, access, token);
            var sheet = await db.CostSheets.AsNoTracking().Where(row => row.WorkOrderNo == order.WorkOrderNo)
                .Select(row => (Guid?)row.Id).SingleOrDefaultAsync(token) ?? throw Error("STANDARD_COMPARISON_NOT_FOUND", 404);
            var version = await CostCollectionBasisStoreV1.ReadAsync(db, sheet, number, token);
            if (version == null || version.Basis.LedgerId != ledger.Id || version.Basis.StandardBasis == null)
                throw Error("STANDARD_COMPARISON_NOT_FOUND", 404);
            var row = await store.ReadAsync(ledger.Id, version.Basis.StandardBasis.VersionId, token);
            StandardBasisBodyV1 body;
            try
            {
                (body, _, _) = await sources.ReadVisibleBasisAsync(row, access, token);
                var rateGate = await ManufacturingRateReadGateV1.OpenAsync(db, access, token);
                await rateGate.RequireAsync(version.Basis.Rates.Select(rate => (rate.WorkCenterId, rate.RateMaker!.Value)), token);
            }
            catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404)
            {
                throw Error("STANDARD_COMPARISON_NOT_FOUND", 404);
            }
            var amounts = version.Basis.Amounts;
            return new
            {
                collectionVersion = version.Number, standardBasis = row.Reference, body = body.ToView(),
                actual = StandardBasisBodyV1.DecimalText(amounts.TotalActual), standard = StandardBasisBodyV1.DecimalText(amounts.StandardCost),
                variance = StandardBasisBodyV1.DecimalText(amounts.TotalActual - amounts.StandardCost),
            };
        }, ct);

    private async Task<StandardBasisBodyV1> RequireVisibleAsync(Guid ledger, Row row, OperationsAccessV1 access, CancellationToken ct)
    {
        await sources.RequireOrderAsync(ledger, row.WorkOrderId, access, ct);
        var (body, _, _) = await sources.ReadVisibleBasisAsync(row, access, ct);
        return body;
    }

    private static void RequireReason(Guid command, string? reason)
    {
        if (command == Guid.Empty || string.IsNullOrWhiteSpace(reason) || reason.Length > 1000)
            throw Error("STANDARD_BASIS_COMMAND_INVALID", 422);
    }

    private static void RequireState(Row row, long revision, string state)
    {
        if (row.Revision != revision || row.State != state)
            throw Error("STANDARD_BASIS_VERSION_STALE", 412);
    }

    private static StandardBasisStatusV1 At(Row row, string state, long revision) => new(row.Id, row.Sequence, state, revision);
}
