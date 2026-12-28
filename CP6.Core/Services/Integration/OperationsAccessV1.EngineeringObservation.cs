using CP6.Core.Services.Erp;

namespace CP6.Core.Services.Integration;

internal sealed partial class OperationsAccessV1
{
    // An observation has its own callback tree. A failed source observation must not leave
    // incomplete callbacks on the successful UNKNOWN CheckRun; successful reads still join
    // the root's final authorization and object checks, on this exact connection/transaction.
    internal async Task<T> EngineeringObservation<T>(Func<OperationsAccessV1, CancellationToken, Task<T>> read,
        CancellationToken ct, bool mergeCheckAuthorities = false)
    {
        var observation = new OperationsAccessV1(db, owner, authority, [authority], storedSubjectSource)
        {
            KindWindow = KindWindow
        };
        // 每次独立观察都从原读取器重新取权，失败子树的中间授权不能进入下一次观察。
        var result = engineeringRead == null ? await read(observation, ct)
            : await observation.ReadEngineeringSources(read, ct);
        if (mergeCheckAuthorities) JoinCheckAuthorities(observation);
        else Authorities.AddRange(observation.Authorities);
        // 首次并入后，子树的终检可能再读取其他动作。只在整棵子树成功后补入新增项。
        var joined = observation.Authorities.Count;
        AtCommit(async token =>
        {
            await observation.ValidateFinalAsync(token);
            Authorities.AddRange(observation.Authorities.Skip(joined));
        });
        return result;
    }

    // Used inside an existing final callback: validate the separate callback tree immediately,
    // rather than modifying the enumerated root callback list. Owner checks these authorities afterwards.
    internal async Task<T> EngineeringFinalObservation<T>(Func<OperationsAccessV1, CancellationToken, Task<T>> read,
        CancellationToken ct, bool mergeCheckAuthorities = false)
    {
        var observation = new OperationsAccessV1(db, owner, authority, [authority], storedSubjectSource)
        {
            KindWindow = KindWindow
        };
        var result = await read(observation, ct);
        await observation.ValidateFinalAsync(ct);
        if (mergeCheckAuthorities) JoinCheckAuthorities(observation);
        else Authorities.AddRange(observation.Authorities);
        return result;
    }

    private static object AuthorityKey(OperationsOwnerV1.Authority a) => new
    {
        a.Resource, a.Action, a.Source.TenantId, a.Source.SubjectId, a.Source.SourcePermissionVersion,
        a.Source.RegistryVersion, a.Scope, a.OrganizationVersion, a.Source.TenantExpiresAt
    };

    // 读取期间可提前合并水位。所有对象回调结束后，直接来源和晚到的观察也必须一起去重。
    internal IEnumerable<OperationsOwnerV1.Authority> FinalAuthorities => Authorities.DistinctBy(AuthorityKey);

    private void JoinCheckAuthorities(OperationsAccessV1 observation)
    {
        // 相同主体、动作、范围及版本在最终点只需复核一次。各来源的对象、字段与文件回调仍全部保留。
        var known = Authorities.Select(AuthorityKey).ToHashSet();
        foreach (var authority in observation.Authorities)
            if (known.Add(AuthorityKey(authority))) Authorities.Add(authority);
    }

    private Func<string, string, CancellationToken, Task<OperationsOwnerV1.Authority>>? engineeringRead;

    // 只在一次只读技术来源遍历内共用同一主体的授权入口。子对象仍各自登记检查，
    // 遍历结束即停用，最终重读重新取权，原主体与评审参加者始终走各自的读取器。
    internal async Task<T> ReadEngineeringSources<T>(Func<OperationsAccessV1, CancellationToken, Task<T>> read, CancellationToken ct)
    {
        var transaction = db.Database.CurrentTransaction ?? throw new OrderPriceCorrectionException("AUTHORITY_FENCE_UNAVAILABLE", 503);
        var tenant = db.CurrentTenantId;
        Dictionary<(string Resource, string Action), OperationsOwnerV1.Authority>? reads = [];
        var access = new OperationsAccessV1(db, owner, authority, Authorities, storedSubjectSource)
        {
            engineeringRead = Read, HoldsWriteFence = HoldsWriteFence, IntakeCaller = IntakeCaller,
            KindWindow = KindWindow
        };
        try
        {
            var result = await read(access, ct);
            AtCommit(access.ValidateFinalAsync);
            return result;
        }
        finally { reads = null; }

        async Task<OperationsOwnerV1.Authority> Read(string resource, string action, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (tenant != db.CurrentTenantId || !ReferenceEquals(transaction, db.Database.CurrentTransaction))
                throw new OrderPriceCorrectionException("AUTHORITY_FENCE_UNAVAILABLE", 503);
            if (reads != null && reads.TryGetValue((resource, action), out var prior)
                && (prior.Source.TenantExpiresAt is not { } expiry || expiry > DateTime.Now))
            {
                if (storedSubjectSource == null && await owner.CurrentSubjectAsync(token) != ActorId)
                    throw new OrderPriceCorrectionException("REAUTH_REQUIRED", 401);
                return prior;
            }
            var current = await (storedSubjectSource ?? owner.AuthorityAsync)(resource, action, token);
            if (current.Source.TenantId != tenant || current.Source.SubjectId != ActorId)
                throw new OrderPriceCorrectionException("AUTHORITY_CHANGED", 403);
            if (reads != null) reads[(resource, action)] = current;
            return current;
        }
    }

    // 权限存储使用菜单动作键。ERP 单位、产品、币种和订单的菜单名带 erp- 前缀。
    internal string[] EngineeringReadActions() => Authorities.Select(a => a.Resource is
        OperationsOwnerV1.UomProfile or OperationsOwnerV1.Product or OperationsOwnerV1.CurrencyPolicy or "order"
        ? $"erp-{a.Resource}:{a.Action}" : $"{a.Resource}:{a.Action}")
        .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

    internal string EngineeringAuthorityWatermark() => CP6.Core.Services.Plm.EngineeringSourceCheckValuesV1.Digest(
        Authorities.Select(x => new { x.Resource, x.Source.SubjectId, x.Source.SourcePermissionVersion,
            x.Source.RegistryVersion, x.Scope, x.OrganizationVersion }).Distinct()
            .OrderBy(x => x.Resource, StringComparer.Ordinal).ToArray());
}
