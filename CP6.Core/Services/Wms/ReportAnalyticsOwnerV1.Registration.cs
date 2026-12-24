using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms.StockKernel;
using static CP6.Core.Services.Wms.ReportAnalyticsProjectionV1;

namespace CP6.Core.Services.Wms;

public sealed partial class ReportAnalyticsOwnerV1
{
    private static bool OverLimit(StockSourceManifestV1 m) =>
        m.Reason == "STOCK_SOURCE_LIMIT" || m.FactCount > StockSourceFactsV1.Limit;

    // 仅纯投影对完整原件的确定判定可结束请求。读页、权限、来源版本和提交异常都不能进入这里。
    private static Projection? Project(AnalyticsRequestV1 request, StockSourceManifestV1 manifest,
        StockSourceFactV1[] facts, out string? reason)
    {
        reason = null;
        try { return Build(request,manifest,facts); }
        catch (OrderPriceCorrectionException e) when (e.Message is "REPORT_TIME_OUTSIDE_CUT" or "METRIC_OVERFLOW" or "INCONSISTENT_CUT")
        {
            reason = e.Message;
            return null;
        }
    }

    // 登记和库存切点都是不可修改的已提交原件。旧请求也能按相同依据重读，不写回拒绝或伪造空快照。
    private async Task<AnalyticsRegistrationV1<AnalyticsRequestV1>?> FixedRejection(Scope scope, Intent intent,
        CancellationToken ct)
    {
        var request = intent.Request;
        var stored = await new StockSourceCutStoreV1(db,scope.Report.ActorId).Read(intent.CutId,ct);
        if (stored == null) return null;
        var cut = await Disclose(scope,intent.CutId,intent.Anchor,ct,stored);
        var m = cut.Manifest;
        if (!m.PoolIds.SequenceEqual(request.PoolIds) || m.RequestedUse != request.Context?.RequestedUse ||
            (intent.Original != null ? Hash(m) != Hash(intent.Original) :
                m.Evaluation != (request.Mode == "CURRENT" ? "CURRENT" : "EFFECTIVE_RESTATED") ||
                m.EffectiveAt != request.AsOf || m.PreviousCutId != null || m.PageSize != 200))
            throw Hidden();
        if (m.Schema != StockSourcePageV1.Schema || m.DigestDomain != StockSourcePageV1.DigestDomain)
            throw new OrderPriceCorrectionException("SCHEMA_UNSUPPORTED",409);
        if (m.FactCount != cut.Facts.Length || m.ContentDigest != StockSourcePageV1.Content(m,cut.Facts))
            throw new OrderPriceCorrectionException("REPORT_SOURCE_INCOMPLETE",503);
        string? reason = "REPORT_LIMIT";
        if (!OverLimit(m))
        {
            var cursors = cut.Cursors.Select(c => (Guid?)c).Prepend(null);
            if (!StockSourcePageV1.HasAllPages(m,cursors.Select(cut.Page)))
                throw new OrderPriceCorrectionException("REPORT_SOURCE_INCOMPLETE",503);
            if (Project(request,m,cut.Facts,out reason) != null) return null;
        }
        return new(intent.Id,"reports",request,"REJECTED",reason);
    }

    public Task<AnalyticsRegistrationV1<AnalyticsRequestV1>> ResolveAsync(Guid id, AnalyticsRequestV1 input,
        CancellationToken ct = default) => Registration(id,input,false,ct);

    public Task<AnalyticsRegistrationV1<AnalyticsRequestV1>> RetireAsync(Guid id, AnalyticsRequestV1 input,
        CancellationToken ct = default) => Registration(id,input,true,ct);

    private Task<AnalyticsRegistrationV1<AnalyticsRequestV1>> Registration(Guid id, AnalyticsRequestV1 input,
        bool retire, CancellationToken ct)
    {
        var body = OperationsOwnerV1.Freeze(input ?? throw Bad());
        return Run(true, async (scope,t) =>
        {
            RequireOwnerField(scope);
            if (body.Mode != "CURRENT") await scope.Report.ActionAsync(Resource,"analytics.history",t);
            if (await FindRequest(scope,id,body,t) is { } intent)
            {
                if (await Original<Snapshot>(scope,"snapshot",id,t) == null &&
                    await FixedRejection(scope,intent,t) is { } rejected) return rejected;
                return new AnalyticsRegistrationV1<AnalyticsRequestV1>(id,"reports",body,"REGISTERED");
            }
            return await Unregistered(scope,id,"reports",body,retire,() => Prepare(scope,id,body,t),t);
        },ct);
    }

    private sealed record RetiredNumber(string Resource, string Digest);

    private async Task RequireActiveNumber(Scope scope, Guid id, CancellationToken ct)
    {
        if (await Original<RetiredNumber>(scope,"retired",id,ct) != null)
            throw new OrderPriceCorrectionException("REPORT_NUMBER_RETIRED",409);
    }

    // 核对本身只读。实际改稿时在同一业务写锁下再查一次，旧请求先到就返回登记，后到则不能再登记。
    private async Task<AnalyticsRegistrationV1<T>> Unregistered<T>(Scope scope, Guid id, string resource, T body,
        bool retire, Func<Task> validate, CancellationToken ct) where T : class
    {
        var number = new RetiredNumber(resource,Hash(body));
        if (await Original<RetiredNumber>(scope,"retired",id,ct) is { } closed)
        {
            if (closed != number) throw Conflict();
            return new(id,resource,body,"RETIRED");
        }
        string? reason = null;
        try { await validate(); }
        catch (OrderPriceCorrectionException e) when (e.Status is 403 or 404) { reason = "REPORT_NOT_FOUND"; }
        catch (OrderPriceCorrectionException e) when (e.Message is "REPORT_QUERY_INVALID" or "REPORT_TIME_OUTSIDE_CUT"
            or "REPORT_DEFINITION_CHANGED" or "REPORT_LIMIT") { reason = e.Message; }
        if (!retire)
            return new(id,resource,body,reason == null ? "NOT_REGISTERED" : "REJECTED_BEFORE_REGISTRATION",reason);
        await Save(scope,"retired",id,body,number,[],ct);
        return new(id,resource,body,"RETIRED");
    }
}
