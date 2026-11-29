using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using static CP6.Core.Services.Plm.EngineeringProductValuesV1;

namespace CP6.Core.Services.Plm;

public sealed record IterationVerificationV1(string State, EngineeringSourceRefV1? Evidence);

// VER 对当前迭代及固定输入的适用性负责。此读合同不产生本地验证结果或用途许可。
public abstract class IterationVerificationSourceV1
{
    internal abstract string QueryResource { get; }
    internal abstract bool Owns(CP6Context context);
    internal abstract Task<Fact?> ReadAsync(OperationsAccessV1 access, Guid environment,
        EngineeringSourceRefV1 iteration, string inputVersion, CancellationToken ct);
    internal sealed record Fact(Guid Environment, Guid Tenant, EngineeringSourceRefV1 Iteration,
        string InputVersion, string State, EngineeringSourceRefV1 Evidence);
}

public sealed partial class EngineeringIterationService
{
    private Task<EngineeringIterationSnapshotV1> ReadSnapshot(OperationsAccessV1 root, EngineeringIterationStoreV1 store,
        Guid id, long? version, CancellationToken ct) => root.EngineeringObservation(async (access, token) =>
    {
        var value = await Observe(access, store, await store.Read(id, version, token), token, allowIncompleteLegacy: true);
        var result = value.Body.Iteration is null ? null : value.Missing.Contains("ENGINEERING_PRODUCT_REQUIRED")
            ? new IterationVerificationV1("UNKNOWN", null) : await ReadVerification(access, value, token);
        // 每行只携带本次实际读取所需的动作键，来源的对象/字段及最终授权仍由原 Owner 核对。
        return value with { Verification = result, RequiredReadActions = access.EngineeringReadActions() };
    }, ct);

    private async Task<IterationVerificationV1> ReadVerification(OperationsAccessV1 access,
        EngineeringIterationSnapshotV1 value, CancellationToken ct)
    {
        var unknown = new IterationVerificationV1("UNKNOWN", null);
        if (verification == null || !verification.Owns(db)) return unknown;
        var input = value.Body.Iteration!.InputVersion;
        try
        {
            return await access.EngineeringObservation(async (observation, token) =>
            {
                var source = await observation.SourceAsync(verification.QueryResource, token);
                var fact = await verification.ReadAsync(source, scope.EnvironmentId, value.Reference, input, token);
                if (fact == null || fact.Environment != scope.EnvironmentId || fact.Tenant != db.CurrentTenantId
                    || fact.Iteration != value.Reference || fact.InputVersion != input || fact.State is not ("PASS" or "FAIL" or "INCONCLUSIVE" or "NOT_APPLICABLE")
                    || fact.Evidence is not { } evidence || evidence.Id == Guid.Empty
                    || string.IsNullOrWhiteSpace(evidence.Owner) || string.IsNullOrWhiteSpace(evidence.Version)
                    || string.Equals(evidence.Version, "latest", StringComparison.OrdinalIgnoreCase) || !ValidDigest(evidence.Digest))
                    return unknown;
                return new IterationVerificationV1(fact.State, evidence);
            }, ct);
        }
        catch (OrderPriceCorrectionException e) when (e.Status is 403 or 404 or 412 or 503)
        {
            return unknown;
        }
    }
}
