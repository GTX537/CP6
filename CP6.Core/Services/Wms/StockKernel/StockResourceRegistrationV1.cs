namespace CP6.Core.Services.Wms.StockKernel;

internal enum StockResourceStage { Catalogue, Movement, Canonical, Scope, Detail, LocalTerminal }
internal enum StockResourceMode { Shared, Exclusive }

// 物理键属于调用方已固定的同一数据库和主体。RowKey 包含该原生关系的完整键或谓词。
internal sealed record StockPhysicalResource(string Relation, string RowKey);
internal sealed record StockResourcePosition(StockResourceStage Stage, int ScopeDepth, string Owner, string OrderKey);
internal sealed record StockResourceUse(string Alias, StockPhysicalResource Physical, StockResourcePosition Position, StockResourceMode Mode);
internal sealed record StockResourceEdge(string Before, string After);
internal sealed record StockRegisteredResource(StockPhysicalResource Physical, StockResourcePosition Position,
    StockResourceMode Mode, string[] Aliases);

/// <summary>为库存参加者折叠原生资源，检查完整成员及原局部边。此阶段不持锁。</summary>
internal static class StockResourceRegistrationV1
{
    internal static StockRegisteredResource[] Collect(IReadOnlyCollection<string> requiredAliases,
        IReadOnlyCollection<StockResourceUse> uses, IReadOnlyCollection<StockResourceEdge> originalEdges)
    {
        if (uses.Count is 0 or > 10000 || requiredAliases.Count > 10000 || originalEdges.Count > 10000)
            throw Unproven();
        var aliasMap = new Dictionary<string, StockPhysicalResource>(StringComparer.Ordinal);
        var byPhysical = new Dictionary<StockPhysicalResource, List<StockResourceUse>>();
        foreach (var use in uses)
        {
            if (string.IsNullOrEmpty(use.Alias) || string.IsNullOrEmpty(use.Physical.Relation) ||
                string.IsNullOrEmpty(use.Physical.RowKey) || string.IsNullOrEmpty(use.Position.Owner) ||
                string.IsNullOrEmpty(use.Position.OrderKey) || !Enum.IsDefined(use.Position.Stage) ||
                !Enum.IsDefined(use.Mode) || use.Position.ScopeDepth is < 0 or > 64 ||
                use.Position.Stage != StockResourceStage.Scope && use.Position.ScopeDepth != 0)
                throw Unproven();
            if (!aliasMap.TryAdd(use.Alias, use.Physical) && aliasMap[use.Alias] != use.Physical)
                throw Unproven();
            if (!byPhysical.TryGetValue(use.Physical, out var group))
                byPhysical.Add(use.Physical, group = []);
            if (group.Count > 0 && group[0].Position != use.Position)
                throw Unproven();
            group.Add(use);
        }
        if (!requiredAliases.ToHashSet(StringComparer.Ordinal).SetEquals(aliasMap.Keys))
            throw Unproven();

        var resources = byPhysical.Select(entry => new StockRegisteredResource(entry.Key, entry.Value[0].Position,
                entry.Value.Max(use => use.Mode),
                entry.Value.Select(use => use.Alias).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray()))
            .OrderBy(row => row.Position.Stage).ThenBy(row => row.Position.ScopeDepth)
            .ThenBy(row => row.Position.Stage == StockResourceStage.Detail ? row.Position.Owner : "", StringComparer.Ordinal)
            .ThenBy(row => row.Position.OrderKey, StringComparer.Ordinal)
            .ThenBy(row => row.Physical.Relation, StringComparer.Ordinal)
            .ThenBy(row => row.Physical.RowKey, StringComparer.Ordinal).ToArray();
        var positions = resources.Select((row, i) => (row.Physical, Index: i)).ToDictionary(p => p.Physical, p => p.Index);
        var successors = Enumerable.Range(0, resources.Length).Select(_ => new HashSet<int>()).ToArray();
        var incoming = new int[resources.Length];
        foreach (var edge in originalEdges)
        {
            if (!aliasMap.TryGetValue(edge.Before, out var first) || !aliasMap.TryGetValue(edge.After, out var second))
                throw Unproven();
            var before = positions[first];
            var after = positions[second];
            if (before == after || before > after && resources[after].Position.Stage != StockResourceStage.LocalTerminal)
                throw Unproven();
            if (successors[before].Add(after)) incoming[after]++;
        }
        var ready = new SortedSet<int>(Enumerable.Range(0, incoming.Length).Where(i => incoming[i] == 0));
        var ordered = new List<StockRegisteredResource>(resources.Length);
        while (ready.Count > 0)
        {
            var index = ready.Min;
            ready.Remove(index);
            ordered.Add(resources[index]);
            foreach (var child in successors[index])
                if (--incoming[child] == 0) ready.Add(child);
        }
        if (ordered.Count != resources.Length) throw Unproven();
        return ordered.ToArray();
    }

    private static Exception Unproven() => StockDirectMoveValuesV1.Error("LOCK_PLAN_UNPROVEN", 422);
}
