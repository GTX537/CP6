using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Pur;

namespace CP6.Core.Services.Wms;

public sealed partial class IqcInspectionOwnerV1
{
    public async Task<string[]> SitesAsync(CancellationToken ct)
    {
        try
        {
            return await ReadDiscovery(async (reader, gate, token) =>
            {
                RequireTaskScope(gate);
                return await purchase.DiscoverySitesWithinOwnerAsync(reader, token);
            }, ct);
        }
        catch (OrderPriceCorrectionException error) when (error.Status == 404) { return []; }
    }

    public async Task<GoodsReceiptDiscoveryPageV1> DiscoverAsync(GoodsReceiptDiscoveryQueryV1 query, CancellationToken ct)
    {
        try
        {
            return await ReadDiscovery(async (reader, gate, token) =>
            {
                RequireTaskScope(gate);
                return await purchase.DiscoverPostedLeavesWithinOwnerAsync(reader, query, token);
            }, ct);
        }
        catch (OrderPriceCorrectionException error) when (error.Status == 404) { return new([], null); }
    }

    public Task<IqcCandidateV1> ReadCandidateAsync(string site, Guid receipt, Guid part, CancellationToken ct) =>
        ReadDiscovery(async (reader, gate, token) =>
        {
            RequireTaskScope(gate);
            var leaf = await purchase.ReadPostedCandidateWithinOwnerAsync(reader, site, receipt, part, token);
            var row = await Store.LeafAsync(receipt, part, token);
            if (row == null) return new IqcCandidateV1(leaf, null);
            var task = TaskFrom(row);
            try
            {
                var state = await Store.Read(task, token);
                RequireTaskScope(gate, task, state.Assignee);
                _ = await View(reader, task, state, token);
                return new IqcCandidateV1(leaf, task.Id);
            }
            catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404)
            {
                return new IqcCandidateV1(leaf, null);
            }
        }, ct);

    private async Task<T> ReadDiscovery<T>(
        Func<OperationsAccessV1, OperationsOwnerV1.Authority, CancellationToken, Task<T>> read, CancellationToken ct)
    {
        RequireContext();
        try
        {
            return await purchase.RunDiscoveryReadAsync(async t =>
            {
                var gate = await owner.AuthorityAsync(Resource, "query", t);
                var reader = new OperationsAccessV1(db, owner, gate);
                var result = await read(reader, gate, t);
                await owner.ValidateFinalAuthorityAsync(reader, reader.ActorId, t);
                return result;
            }, ct);
        }
        catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404) { throw Hidden(); }
    }
}
