using CP6.Core.Services.Erp;

namespace CP6.Core.Services.Integration;

public sealed partial class OperationsOwnerV1
{
    // 仅此方法可以延迟取图。终态查回不用进入写图，未命中只能由报价 Owner 在伙伴门之后继续。
    internal Task<QuotePartnerCheckV1> ExecuteQuotePartnerAsync(FormalQuoteOwnerV1 quote, Guid commandKey,
        QuotePartnerCommandV1? command, QuotePartnerContinuationV1? continuation, bool inspect, CancellationToken ct)
    {
        var validation = new FormalQuoteOwnerV1.PartnerValidation(db);
        return ExecuteCoreAsync(FormalQuoteOwnerV1.Resource, "query", command != null,
            (access, token) => quote.PartnerSession(this, db, access, commandKey, command, continuation, inspect, validation, token),
            ct, quotePartner: validation);
    }

    internal Task<T> ExecuteOfferAsync<T>(FormalQuoteOwnerV1.PartnerValidation validation,
        Func<OperationsAccessV1, CancellationToken, Task<T>> body, CancellationToken ct, bool write = true) =>
        ExecuteCoreAsync(FormalQuoteOwnerV1.Resource, "query", write, body, ct, quotePartner: validation);

    internal Task LockQuotePartnerGraphAsync(CancellationToken ct) => LockGraph(true, ct, FormalQuoteOwnerV1.Resource);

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
