using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using static CP6.Core.Services.Plm.EngineeringProductValuesV1;
using static CP6.Core.Services.Plm.EngineeringQuoteStoreV1;

namespace CP6.Core.Services.Plm;

public sealed partial class EngineeringQuoteOwnerV1(CP6Context db, OperationsOwnerV1 owner, ScopeAuthorizationFenceV1 scope,
    QualitySpecificationRuntimeV1 runtime, EngineeringBaselineOwnerV1 baselines, RequirementSetService sets,
    TimeProvider? time = null) : IEngineeringQuoteOwnerV1
{
    private DateTimeOffset Now => (time ?? TimeProvider.System).GetUtcNow();
    private OperationsOwnerV1 Authority => owner.Owns(db) && scope.Owns(db) && baselines.Owns(db) && sets.Owns(db)
        && runtime.EvidenceMode is "REAL" or "DEMO" ? owner : throw Error("AUTHORITY_FENCE_UNAVAILABLE", 503);

    private async Task<EngineeringQuoteStoreV1> Begin(OperationsAccessV1 access, CancellationToken ct)
    {
        var lease = await scope.AcquireAsync(ct);
        access.AtCommit(token => scope.ValidateAsync(lease, token));
        await EngineeringBaselineSourceFenceV1.Begin(db, ct);
        await RequireCommitted(db, ct);
        return new(db, lease.Snapshot, runtime.EvidenceMode);
    }

    private static async Task<T?> Hidden<T>(Func<Task<T?>> read) where T : class
    {
        try { return await read(); }
        catch (OrderPriceCorrectionException error) when (error.Status is 400 or 401 or 403 or 404 or 409 or 412 or 422) { return null; }
        catch (ScopeAuthorizationExceptionV1 error) when (error.Message is "SCOPE_MAPPING_REQUIRED" or "SCOPE_MAPPING_DISABLED"
            or "SCOPE_AUTHORITY_CHANGED" or "SCOPE_ENVIRONMENT_MISMATCH") { return null; }
    }

    public Task<EngineeringQuoteOriginalV1?> ReadAsync(EngineeringQuoteRefV1 reference, CancellationToken ct = default) =>
        History(reference, null, ct);

    public Task<EngineeringQuoteOriginalV1?> RecoverAsync(Guid operationId, CancellationToken ct = default) =>
        History(null, operationId, ct);

    private Task<EngineeringQuoteOriginalV1?> History(EngineeringQuoteRefV1? reference, Guid? operation, CancellationToken ct) =>
        Hidden<EngineeringQuoteOriginalV1>(() => Authority.ExecuteAsync<EngineeringQuoteOriginalV1?>(OperationsOwnerV1.EngineeringProduct,
            "query", false, async (access, token) =>
            {
                var store = await Begin(access, token);
                var original = operation.HasValue ? await store.Operation(operation.Value, token) : await store.Exact(reference!, false, token);
                if (original == null || operation.HasValue && original.ActorId != access.ActorId) return null;
                await RequireRead(access, store, original, token);
                return original;
            }, ct));

    public Task<EngineeringQuoteOriginalV1> SubmitAsync(EngineeringQuoteSubmissionV1 input, CancellationToken ct = default)
    {
        if (input == null || input.OperationId == Guid.Empty || !ValidText(input.Reason, 2048, true)
            || (input.Policy != null ? 1 : 0) + (input.Finding != null ? 1 : 0) + (input.Withdraw ? 1 : 0) != 1
            || input.Withdraw && input.Previous == null)
            throw Error("ENGINEERING_QUOTE_COMMAND_INVALID", 400);
        var command = OperationsOwnerV1.Freeze(input);
        return EngineeringIterationService.RetrySerialization(() => Authority.ExecuteAsync(OperationsOwnerV1.EngineeringProduct, "confirm", true, async (access, token) =>
        {
            var store = await Begin(access, token);
            var reader = await access.SourceAsync(OperationsOwnerV1.EngineeringProduct, token);
            var replay = await store.Operation(command.OperationId, token);
            if (replay != null)
            {
                if (replay.ActorId != access.ActorId) throw Error("OBJECT_FORBIDDEN", 404);
                await RequireRead(reader, store, replay, token);
                if (!Matches(replay, command)) throw Error("ORIGINAL_OPERATION_INPUT_CONFLICT", 409);
                return replay;
            }
            var issuer = command.Withdraw ? command.Previous!.Owner : command.Policy == null ? Decision : Policy;
            var id = command.Withdraw ? command.Previous!.Id : command.Policy?.Product?.Id ?? command.Finding?.Subject?.QuoteId;
            if (issuer is not (Policy or Decision) || id == null || id == Guid.Empty) throw Error("ENGINEERING_QUOTE_IDENTITY_INVALID", 400);
            if (command.Finding is { } requested)
            {
                if (requested.Policy is not { Owner: Policy } || requested.Subject.Product?.Id != requested.Policy.Id)
                    throw Error("ENGINEERING_QUOTE_POLICY_REQUIRED", 400);
                await store.Hold(Policy, requested.Policy.Id, token);
            }
            await store.Hold(issuer, id.Value, token);
            var prior = await store.Read(issuer, id.Value, null, token);
            if (prior != null) await RequireRead(reader, store, prior, token);
            if (prior?.Reference != command.Previous || command.Withdraw && prior!.Withdrawn)
                throw Error("ENGINEERING_QUOTE_HEAD_CHANGED", 412);
            var policy = command.Withdraw ? prior!.Policy : command.Policy;
            var finding = command.Withdraw ? prior!.Finding : command.Finding;
            var rules = policy ?? (await store.Exact(finding!.Policy, !command.Withdraw, token)).Policy
                ?? throw Error("ENGINEERING_QUOTE_POLICY_REQUIRED");
            ValidatePolicy(rules);
            await access.RequireEngineeringProduct(rules.Specification.Id, token);
            access.AtCommit(last => access.RequireEngineeringProduct(rules.Specification.Id, last));
            var result = "WITHDRAWN";
            if (!command.Withdraw)
            {
                result = await Sources(reader, rules, finding, true, token);
                ValidAt(rules, finding, Now);
                access.AtCommit(_ => { ValidAt(rules, finding, Now); return Task.CompletedTask; });
            }
            return await store.Append(access, command, issuer, id.Value, policy, finding, result, Now, token);
        }, ct), ct);
    }

    public Task<EngineeringQuoteDecisionV1?> QueryAsync(EngineeringQuoteQueryV1 query, CancellationToken ct = default) =>
        Hidden<EngineeringQuoteDecisionV1>(() => Authority.ExecuteAsync<EngineeringQuoteDecisionV1?>(OperationsOwnerV1.EngineeringProduct,
            "query", false, (access, token) => Observe(access, query, false, token), ct));

    public Task<EngineeringQuoteDecisionV1?> QueryForAdmissionAsync(CP6Context context, NpgsqlTransaction transaction,
        EngineeringQuoteQueryV1 query, CancellationToken ct = default) => Hidden<EngineeringQuoteDecisionV1>(async () =>
    {
        scope.RequireTransaction();
        if (!ReferenceEquals(context, db) || !ReferenceEquals(db.Database.CurrentTransaction!.GetDbTransaction(), transaction)
            || db.ChangeTracker.HasChanges()) throw Error("ENGINEERING_QUOTE_TRANSACTION_MISMATCH", 503);
        await scope.Root(ct);
        await Authority.LockEngineeringQuoteGraphAsync(ct);
        var authority = await Authority.AuthorityAsync(OperationsOwnerV1.EngineeringProduct, "query", ct);
        return await Observe(new(db, owner, authority), query, true, ct);
    });

    public async Task<EngineeringQuoteDecisionV1> RecheckForAdmissionAsync(CP6Context context, NpgsqlTransaction transaction,
        EngineeringQuoteQueryV1 query, EngineeringQuoteDecisionV1 observed, CancellationToken ct = default)
    {
        var decision = await QueryForAdmissionAsync(context, transaction, query, ct) ?? throw Error("OBJECT_FORBIDDEN", 404);
        if (!decision.AllowedForQuote) throw Error(decision.UnmetConditions.Single());
        if (observed == null || EngineeringSourceCheckValuesV1.Digest(observed with { ObservedAt = decision.ObservedAt })
            != EngineeringSourceCheckValuesV1.Digest(decision)) throw Error("ENGINEERING_QUOTE_OBSERVATION_CHANGED", 412);
        return decision;
    }

    private async Task<EngineeringQuoteDecisionV1?> Observe(OperationsAccessV1 access, EngineeringQuoteQueryV1 query,
        bool admission, CancellationToken ct)
    {
        if (query?.Subject is not { Product: { } product } subject || query.ActorId != access.ActorId
            || query.Operation is not ("REVIEW" or "SEAL" or "ISSUE" or "ACCEPT" or "ORDER_SOURCE") || !ValidText(query.ActorPolicyRef, 256)
            || query.Policy is not { Owner: Policy } || query.Policy.Id != product.Id
            || query.Decision is not { Owner: Decision } || query.Decision.Id != subject.QuoteId
            || subject.TenantId != db.CurrentTenantId || subject.EnvironmentId != scope.EnvironmentId) return null;
        var store = await Begin(access, ct);
        await store.Hold(Policy, product.Id, ct);
        await store.Hold(Decision, subject.QuoteId, ct);
        if (await Authority.CurrentSubjectAsync(ct) != query.ActorId) return null;
        var policy = (await store.Exact(query.Policy, true, ct)).Policy!;
        var original = await store.Exact(query.Decision, true, ct);
        if (original.Finding is not { } finding || finding.Subject != subject || finding.Policy != query.Policy) return null;
        await Sources(access, policy, finding, true, ct);
        await RequireCommitted(db, ct);
        var current = (await store.Exact(query.Policy, true, ct)).Policy!;
        var confirmed = await store.Exact(query.Decision, true, ct);
        var result = await Sources(access, current, confirmed.Finding, true, ct);
        if (result != confirmed.Result) throw Error("ENGINEERING_QUOTE_ORIGINAL_UNAVAILABLE", 503);
        if (admission)
        {
            await Authority.ValidateFinalAuthorityAsync(access, query.ActorId, ct);
            await RequireCommitted(db, ct);
        }
        else access.AtCommit(_ => { ValidAt(current, finding, Now); return Task.CompletedTask; });
        var now = Now;
        ValidAt(current, finding, now);
        var allowed = result != "FAIL";
        var digest = EngineeringSourceCheckValuesV1.Digest(new { Purpose, query });
        var watermark = EngineeringSourceCheckValuesV1.Digest(new { digest, authority = store.AuthorityDigest(access) });
        var until = new[] { current.ValidUntil, finding.ValidUntil, finding.Load?.ValidUntil ?? DateTimeOffset.MaxValue }.Min();
        EngineeringQuoteBasisV1? basis = allowed ? new(query.Decision, product, current.Specification, current.Mapping,
            subject.ProductType, subject.Mode, finding.Technical, current.Future == null ? result : "CONDITIONAL",
            finding.Load == null ? [] : [new("LOAD_TEST", "QUOTE", current.RequiredLoad!, finding.Load, result, query.Decision)],
            current.Future == null ? [] : [current.Future], until) : null;
        return new(digest, subject.Mode, basis, allowed, allowed ? [] : ["REQUIRED_CURRENT_LOAD_TEST_FAILED"],
            query.Policy, query.Decision, watermark, now);
    }
}
