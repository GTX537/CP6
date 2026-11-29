namespace CP6.Core.Services.Integration;

internal sealed partial class OperationsAccessV1
{
    // An observation has its own callback tree. A failed source observation must not leave
    // incomplete callbacks on the successful UNKNOWN CheckRun; successful reads still join
    // the root's final authorization and object checks, on this exact connection/transaction.
    internal async Task<T> EngineeringObservation<T>(Func<OperationsAccessV1, CancellationToken, Task<T>> read,
        CancellationToken ct, bool mergeCheckAuthorities = false)
    {
        var observation = new OperationsAccessV1(db, owner, authority, [authority], storedSubjectSource);
        var result = await read(observation, ct);
        if (mergeCheckAuthorities) JoinCheckAuthorities(observation);
        else Authorities.AddRange(observation.Authorities);
        AtCommit(observation.ValidateFinalAsync);
        return result;
    }

    // Used inside an existing final callback: validate the separate callback tree immediately,
    // rather than modifying the enumerated root callback list. Owner checks these authorities afterwards.
    internal async Task<T> EngineeringFinalObservation<T>(Func<OperationsAccessV1, CancellationToken, Task<T>> read,
        CancellationToken ct, bool mergeCheckAuthorities = false)
    {
        var observation = new OperationsAccessV1(db, owner, authority, [authority], storedSubjectSource);
        var result = await read(observation, ct);
        await observation.ValidateFinalAsync(ct);
        if (mergeCheckAuthorities) JoinCheckAuthorities(observation);
        else Authorities.AddRange(observation.Authorities);
        return result;
    }
    private void JoinCheckAuthorities(OperationsAccessV1 observation)
    {
        // 相同主体、动作、范围及版本在最终点只需复核一次。各来源的对象、字段与文件回调仍全部保留。
        var known = Authorities.Select(Key).ToHashSet();
        foreach (var authority in observation.Authorities)
            if (known.Add(Key(authority))) Authorities.Add(authority);

        static object Key(OperationsOwnerV1.Authority a) => new { a.Resource, a.Action, a.Source.TenantId, a.Source.SubjectId,
            a.Source.SourcePermissionVersion, a.Source.RegistryVersion, a.Scope, a.OrganizationVersion, a.Source.TenantExpiresAt };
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
