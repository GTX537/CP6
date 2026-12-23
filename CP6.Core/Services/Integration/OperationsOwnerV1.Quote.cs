using CP6.Core.Services.Erp;

namespace CP6.Core.Services.Integration;

public sealed partial class OperationsOwnerV1
{
    internal async Task<OperationsAccessV1> QuoteEvidenceAccess(Guid actor, string action, CancellationToken ct)
    {
        if (actor == Guid.Empty || action is not ("query" or "edit" or "confirm"))
            throw new OrderPriceCorrectionException("OBJECT_FORBIDDEN", 404);
        var grant = await AuthorityCoreAsync(FormalQuoteOwnerV1.Resource, action, actor, true, ct);
        foreach (var name in new[] { "Amount", "UnitPrice" })
            if (!grant.Fields.Fields.TryGetValue(name, out var field) || !field.CanRead || action != "query" && !field.CanWrite)
                throw new OrderPriceCorrectionException("OBJECT_FORBIDDEN", 404);
        return new(db, this, grant);
    }
}
