using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using static CP6.Core.Services.Wms.ReportAnalyticsProjectionV1;

namespace CP6.Core.Services.Wms;

public sealed partial class ReportAnalyticsOwnerV1(CP6Context db, OperationsOwnerV1 authority,
    StockOperationsService stock, IOptions<AnalyticsCalendarsV1>? calendars = null,
    IServiceProviderIsService? services = null, IReportBridgeSourceV2? bridge = null)
{
    private const int PageSize = 100;
    private const string Resource = OperationsOwnerV1.ReportCenter;
    private const string Contract = "analytics.v1";
    private const string VectorOnly = "NATIVE_FRONTIERS_ONLY";
    private readonly MainOwnerOperationJournalV1 journal = new(db);
    private sealed record Scope(OperationsAccessV1 Report, OperationsAccessV1 Stock, Guid Environment, string Epoch)
    {
        internal string Owner(string kind) => $"Main.Wms.Analytics.v1/{Environment:D}/{Report.ActorId:D}/{kind}";
    }

    private sealed record Intent(Guid Id, AnalyticsRequestV1 Request, Guid CutId, Guid Anchor,
        StockSourceManifestV1? Original, string Epoch);
    private sealed record Snapshot(Intent Intent, StockSourceManifestV1 Source, Projection Data,
        FrozenCards Operations, string Digest, Guid[] Cursors,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        WarehouseAnalysisV2? Analysis = null);
    private static OrderPriceCorrectionException Hidden() => new("REPORT_NOT_FOUND", 404);
    private static OrderPriceCorrectionException Bad() => new("REPORT_QUERY_INVALID", 400);
    private static OrderPriceCorrectionException Conflict() => new("REPORT_INPUT_CONFLICT", 409);
    private static OrderPriceCorrectionException Limit() => new("REPORT_LIMIT", 422);
    private static OrderPriceCorrectionException Unknown() => new("REPORT_OUTCOME_UNKNOWN", 503);
    private static byte[] Encode<T>(T value) => MainOwnerOperationJournalV1.Encode(value);
    private static string Hash<T>(T value) => MainOwnerOperationJournalV1.Digest(Encode(value));

    // 所有输出均从普通报表和库存的当前交集进入。零范围时不查询操作、切点或游标。
    private async Task<T> Run<T>(bool write, Func<Scope,CancellationToken,Task<T>> body, CancellationToken ct)
    {
        if (!authority.Owns(db) || db.CurrentTenantId == Guid.Empty) throw Hidden();
        if (services?.IsService(typeof(CP6.Core.Persistence.Tenancy.TenantStockReadStore)) == true)
            throw new OrderPriceCorrectionException("STOCK_SOURCE_CUT_UNAVAILABLE",503);
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await authority.ExecuteAsync(Resource, "query", write, async (report, token) =>
                {
                    var reader = await report.SourceAsync(OperationsOwnerV1.Stock, token);
                    await report.ActionAsync(Resource, "analytics.aggregate", token);
                    await report.ActionAsync(Resource, "analytics.evidence", token);
                    if (!await (await report.ReportStocks(token)).AnyAsync(token)) throw Hidden();
                    var environment = await db.Database.SqlQueryRaw<Guid?>("""
                        SELECT environment_id AS "Value" FROM cp6_scope_authorization_v1.environment WHERE singleton
                        """).SingleOrDefaultAsync(token);
                    if (environment is null || environment == Guid.Empty) throw new OrderPriceCorrectionException("REPORT_SCOPE_UNAVAILABLE",503);
                    var epoch = Hash(new { db.CurrentTenantId, environment, report.ActorId, report.ReadScopeVersion,
                        Stock = reader.ReadScopeVersion });
                    return await body(new(report, reader, environment.Value, epoch), token);
                }, ct, confirmReportAbort:true);
            }
            catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404) { throw Hidden(); }
            catch (StockProfileExecutorV1.PostingConflict error)
            {
                if (attempt != 0) throw new OrderPriceCorrectionException("TECHNICAL_RETRY", 503, error);
                ct.ThrowIfCancellationRequested();
            }
            catch (OrderPriceCorrectionException error) when (error.Message == "OPERATIONS_OUTCOME_UNKNOWN") { throw Unknown(); }
        }
    }

    private static async Task<T> AfterRegistration<T>(Task<T> publication)
    {
        try { return await publication; }
        catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404) { throw Hidden(); }
        catch (OrderPriceCorrectionException error) when (error is { Status: 503, Message: "TECHNICAL_RETRY" })
        {
            throw new OrderPriceCorrectionException("REPORT_REGISTERED_RETRY",503,error);
        }
    }

    private static void RequireOwnerField(Scope scope)
    {
        var grant = scope.Report.Authorities.First(a => a.Resource == Resource && a.Action == "query");
        if (!grant.Fields.Fields["OwnerCd"].CanRead) throw Hidden();
    }

    private static async Task RequirePools(Scope scope, Guid[] ids, CancellationToken ct)
    {
        RequireOwnerField(scope);
        if (await (await scope.Report.ReportStocks(ct)).CountAsync(s => ids.Contains(s.Id),ct) != ids.Length) throw Hidden();
    }

    private static async Task RequireMembers(Scope scope, StockSourceCutStoreV1.Capture cut, CancellationToken ct)
    {
        await RequirePools(scope, cut.DisclosurePools, ct);
        if (await (await scope.Report.ReportTransactions(ct)).CountAsync(t => cut.DisclosureMovements.Contains(t.Id), ct)
            != cut.DisclosureMovements.Length) throw Hidden();
    }

    // 仅重放已提交原件。库存原读门重新判定用途、专业来源和价格披露，不能以报表权限代替。
    private async Task<StockSourceCutStoreV1.Capture> Disclose(Scope scope, Guid id, Guid anchor, CancellationToken ct,
        StockSourceCutStoreV1.Capture? stored = null)
    {
        await RequirePools(scope, [anchor], ct);
        var cut = stored ?? await new StockSourceCutStoreV1(db, scope.Report.ActorId).Read(id, ct) ?? throw Hidden();
        var m = cut.Manifest;
        if (m.CutId != id || m.AnchorPoolId != anchor) throw Hidden();
        await RequireMembers(scope, cut, ct);
        var page = await stock.CaptureStockSourceWithinOwnerAsync(scope.Stock, new(id, m.PoolIds,
            m.RequestedUse, m.PageSize, m.PreviousCutId, m.Evaluation, m.EffectiveAt), ct);
        if (Hash(page.Manifest) != Hash(m)) throw Hidden();
        scope.Report.AtCommit(last => RequireMembers(scope, cut, last));
        return cut;
    }

    private static AnalyticsUseV1 Context(StockSourceManifestV1 source) =>
        new(source.CutId, source.ContentDigest, source.RequestedUse ?? throw Hidden(), source.PoolIds,
            ["CURRENT", "ORIGINAL_KNOWN", "RESTATED"]);

    public Task<AnalyticsUseV1> UseAsync(Guid cutId, Guid anchor, CancellationToken ct = default) =>
        Run(false, async (scope,t) => Context((await Disclose(scope, cutId, anchor, t)).Manifest), ct);

    // 本机存档按可信主体分开。发送前再核当前读权，引用冻结报表时同时返回原件版本。
    public Task<AnalyticsScopeV1> RecoveryScopeAsync(Guid? reportId, CancellationToken ct = default) =>
        Run(false, async (scope,t) =>
        {
            RequireOwnerField(scope);
            var digest = reportId is Guid id ? (await Authorized(scope,id,t)).Digest : null;
            return new AnalyticsScopeV1(db.CurrentTenantId,scope.Report.ActorId,scope.Epoch,reportId,digest);
        },ct);

    private async Task CheckRequest(Scope scope, AnalyticsRequestV1 request, CancellationToken ct)
    {
        await RequirePools(scope, request.PoolIds, ct);
        if (request.Mode != "CURRENT") await scope.Report.ActionAsync(Resource, "analytics.history", ct);
        if (request.Context is { } selected)
        {
            var current = await Disclose(scope, selected.CutId, request.PoolIds[0], ct);
            if (Hash(selected) != Hash(Context(current.Manifest)) ||
                !current.Manifest.PoolIds.SequenceEqual(request.PoolIds)) throw Hidden();
        }
    }

    private static AnalyticsRequestV1 Normalize(AnalyticsRequestV1 input)
    {
        if (input is not { PoolIds.Length: > 0 } || input.PoolIds.Contains(Guid.Empty) ||
            input.PoolIds.Distinct().Count() != input.PoolIds.Length) throw Bad();
        if (input.PoolIds.Length > 200) throw Limit();
        if (input.Definition is not (Definition or ReportAnalyticsMetricsV2.DefinitionV2))
            throw new OrderPriceCorrectionException("REPORT_DEFINITION_CHANGED",409);
        if (input.Mode switch
        {
            "CURRENT" => input.AsOf != null || input.OriginalOperationId != null,
            "ORIGINAL_KNOWN" => input.AsOf == null || input.OriginalOperationId is null || input.OriginalOperationId == Guid.Empty,
            "RESTATED" => input.AsOf == null || input.OriginalOperationId != null || input.Context == null,
            _ => true
        }) throw Bad();
        return OperationsOwnerV1.Freeze(input with { PoolIds = input.PoolIds.Order().ToArray(), AsOf = input.AsOf?.ToUniversalTime() });
    }

    // 顶层 xid 也覆盖已经释放的保存点，不能用可见的暂存原件恢复操作。
    internal static Task<bool> Committed(CP6Context db, Guid actor, string owner, Guid id, CancellationToken ct) =>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_main_owner_v1.operations
              WHERE tenant_id={db.CurrentTenantId} AND actor_id={actor}
                AND owner={owner} AND operation_id={id} AND contract={Contract}
                AND audit_json->>'writer' IS NOT NULL
                AND (audit_json->>'writer')::xid8 IS DISTINCT FROM pg_current_xact_id_if_assigned()) AS "Value"
            """).SingleAsync(ct);

    private async Task<T?> Original<T>(Scope scope, string kind, Guid id, CancellationToken ct) where T:class
    {
        var owner = scope.Owner(kind);
        if (!await Committed(db,scope.Report.ActorId,owner,id,ct)) return null;
        var saved = await journal.Read(owner, id, ct);
        if (saved == null || saved.Actor != scope.Report.ActorId || saved.Contract != Contract ||
            saved.Input == null || !MainOwnerOperationJournalV1.Matches(saved,saved.Input)) throw Hidden();
        return JsonSerializer.Deserialize<T>(saved.Result) ?? throw Hidden();
    }

    private async Task Save(Scope scope, string kind, Guid id, object input, object result, Guid[] ids, CancellationToken ct)
    {
        var writer = await db.Database.SqlQueryRaw<string>("""SELECT pg_current_xact_id()::text AS "Value" """).SingleAsync(ct);
        // 导出登记与制品沿用有权快照的定义，旧登记没有扩展字段时仍按原版读取。
        var definition = (input,result) switch
        {
            (AnalyticsRequestV1 { Definition: ReportAnalyticsMetricsV2.DefinitionV2 },_) => ReportAnalyticsMetricsV2.DefinitionV2,
            (Intent intent,_) => intent.Request.Definition,
            (_,ExportIntent export) => export.ReportDefinition ?? Definition,
            (ExportIntent export,_) => export.ReportDefinition ?? Definition,
            _ => Definition
        };
        await journal.Store(scope.Owner(kind), Contract, id, scope.Report.ActorId, Encode(input), result, ids,
            new { writer, kind, scope.Environment, scope.Epoch, Definition = definition, Digest = Hash(result) }, ct);
    }

    private async Task<Snapshot> Authorized(Scope scope, Guid id, CancellationToken ct)
    {
        var saved = await Original<Snapshot>(scope, "snapshot", id, ct);
        if (saved == null || saved.Intent.Id != id) throw Hidden();
        await CheckRequest(scope, saved.Intent.Request, ct);
        var source = await Disclose(scope, saved.Source.CutId, saved.Source.AnchorPoolId, ct);
        if (Hash(source.Manifest) != Hash(saved.Source)) throw Hidden();
        await CheckCards(scope, saved.Operations, ct);
        if (saved.Intent.Request.Definition == ReportAnalyticsMetricsV2.DefinitionV2)
            await CheckAnalysis(scope,saved.Analysis ?? throw Hidden(),saved.Data,ct);
        return saved;
    }

    private async Task<Intent?> FindRequest(Scope scope, Guid id, AnalyticsRequestV1? input, CancellationToken ct)
    {
        if (id == Guid.Empty) throw Bad();
        if (await Original<ExportIntent>(scope,"export-request",id,ct) is { } export)
        {
            await ExportRight(scope,ct);
            await Authorized(scope,export.ReportId,ct);
            throw input == null ? Hidden() : Conflict();
        }
        var existing = await Original<Intent>(scope, "request", id, ct);
        if (existing != null)
        {
            if (existing.Id != id) throw Hidden();
            await CheckRequest(scope, existing.Request, ct);
            if (await Original<Snapshot>(scope,"snapshot",id,ct) != null) await Authorized(scope,id,ct);
            else if (input != null && Hash(existing.Request) != Hash(input)) await FixedRejection(scope,existing,ct);
            if (input != null)
            {
                var candidate = Normalize(input);
                await CheckRequest(scope,candidate,ct);
                if (Hash(existing.Request) != Hash(candidate)) throw Conflict();
            }
        }
        return existing;
    }

    private async Task<Intent> Prepare(Scope scope, Guid id, AnalyticsRequestV1 input, CancellationToken ct)
    {
        var request = Normalize(input);
        await CheckRequest(scope, request, ct);
        StockSourceManifestV1? original = null;
        if (request.OriginalOperationId is Guid prior)
        {
            var snapshot = await Authorized(scope, prior, ct);
            original = snapshot.Source;
            if (!request.PoolIds.SequenceEqual(original.PoolIds) || Hash(snapshot.Intent.Request.Context) != Hash(request.Context))
                throw Bad();
        }
        if (request.AsOf is { } at)
        {
            var now = await db.Database.SqlQueryRaw<DateTimeOffset>("""SELECT statement_timestamp() AS "Value" """).SingleAsync(ct);
            if (at > now || original != null && at > (original.EffectiveAt ?? original.ObservedAt))
                throw new OrderPriceCorrectionException("REPORT_TIME_OUTSIDE_CUT",409);
        }
        return new(id, request, original?.CutId ?? Guid.NewGuid(), request.PoolIds[0], original, scope.Epoch);
    }

    private async Task<Intent> Enroll(Scope scope, Guid id, AnalyticsRequestV1? input, CancellationToken ct)
    {
        if (await FindRequest(scope,id,input,ct) is { } existing) return existing;
        if (input == null) throw Hidden();
        await RequireActiveNumber(scope,id,ct);
        var intent = await Prepare(scope,id,input,ct);
        await Save(scope, "request", id, intent.Request, intent, intent.Request.PoolIds, ct);
        return intent;
    }

    public Task<AnalyticsPageV1> CreateAsync(Guid operationId, AnalyticsRequestV1 input, CancellationToken ct = default) =>
        Execute(operationId, OperationsOwnerV1.Freeze(input ?? throw Bad()), ct);

    public Task<AnalyticsPageV1> ResumeAsync(Guid operationId, CancellationToken ct = default) => Execute(operationId, null, ct);

    private async Task<AnalyticsPageV1> Execute(Guid id, AnalyticsRequestV1? input, CancellationToken ct)
    {
        var intent = await Run(true, (scope,t) => Enroll(scope,id,input,t), ct);
        return await AfterRegistration(Publish(intent,ct));
    }

    private async Task<AnalyticsPageV1> Publish(Intent intent, CancellationToken ct)
    {
        var id = intent.Id;
        var request = intent.Request;
        var first = intent.Original is { } original
            ? await stock.ReadExactSourceCutAsync(original.CutId, intent.Anchor, original.NativeFrontier, null, ct)
            : await stock.CaptureSourceCutAsync(new(intent.CutId, request.PoolIds, request.Context?.RequestedUse,
                200, null, request.Mode == "CURRENT" ? "CURRENT" : "EFFECTIVE_RESTATED", request.AsOf), ct);
        var m = first.Manifest;
        if (m.CutId != intent.CutId || m.AnchorPoolId != intent.Anchor ||
            intent.Original != null && Hash(intent.Original) != Hash(m)) throw Hidden();
        if (OverLimit(m)) return await ReadAsync(id,ct);
        var pages = new List<StockSourcePageV1> { first };
        var visited = new HashSet<Guid>();
        while (pages[^1].NextCursor is { } next)
        {
            if (!visited.Add(next) || pages.Count >= m.FactCount) throw new OrderPriceCorrectionException("INCONSISTENT_CUT",409);
            pages.Add(await stock.ReadExactSourceCutAsync(m.CutId, m.AnchorPoolId, m.NativeFrontier, next, ct));
        }
        if (!StockSourcePageV1.HasAllPages(m, pages)) throw new OrderPriceCorrectionException("REPORT_SOURCE_INCOMPLETE",503);
        var data = Project(request, m, pages.SelectMany(p => p.Facts).ToArray(), out _);
        if (data == null) return await ReadAsync(id,ct);
        return await Run(true, async (scope,t) =>
        {
            var frozen = await Original<Intent>(scope,"request",id,t) ?? throw Hidden();
            if (Hash(frozen) != Hash(intent)) throw Hidden();
            if (await Original<Snapshot>(scope,"snapshot",id,t) != null)
                return Page(await Authorized(scope,id,t),scope,null);
            await CheckRequest(scope, request, t);
            var cut = await Disclose(scope, m.CutId, m.AnchorPoolId, t);
            if (Hash(cut.Manifest) != Hash(m)) throw Hidden();
            var cards = await CaptureCards(scope, request, data.Rows, t);
            var analysis = request.Definition == ReportAnalyticsMetricsV2.DefinitionV2
                ? await CaptureAnalysis(scope,request,cut,data,cards,t) : null;
            var digest = analysis == null ? Hash(new { Contract, intent, m, data, cards, VectorOnly }) :
                Hash(new { Contract, intent, m, data, cards, VectorOnly, analysis });
            var count = Math.Max(Math.Max(data.Rows.Length,data.Evidence.Length),analysis?.TotalRanges ?? 0);
            var snapshot = new Snapshot(intent, m, data, cards, digest,
                Enumerable.Range(0,(count-1)/PageSize).Select(_ => Guid.NewGuid()).ToArray(),analysis);
            await Save(scope, "snapshot", id, intent, snapshot, request.PoolIds, t);
            return Page(snapshot,scope,null);
        }, ct);
    }

    public Task<AnalyticsPageV1> ReadAsync(Guid id, CancellationToken ct = default) => PageAsync(id,null,ct);
    public async Task<AnalyticsPageV1> PageAsync(Guid id, Guid? cursor, CancellationToken ct = default)
    {
        var result = await Run<(AnalyticsPageV1? Page, AnalyticsRegistrationV1<AnalyticsRequestV1>? Rejection)>(false, async (scope,t) =>
        {
            if (await Original<Snapshot>(scope,"snapshot",id,t) == null)
            {
                var pending = await Original<Intent>(scope,"request",id,t) ?? throw Hidden();
                if (cursor != null || pending.Id != id) throw Hidden();
                await CheckRequest(scope, pending.Request,t);
                if (await FixedRejection(scope,pending,t) is { } refusal) return (null,refusal);
                throw new OrderPriceCorrectionException("REPORT_BUILDING",202);
            }
            return (Page(await Authorized(scope,id,t),scope,cursor),null);
        },ct);
        return result.Page ?? throw new AnalyticsReportRejectedExceptionV1(result.Rejection!);
    }

    private static AnalyticsPageV1 Page(Snapshot snapshot, Scope scope, Guid? cursor)
    {
        Guid At(Guid seed) => new(Convert.FromHexString(Hash(new { seed, scope.Epoch, snapshot.Digest })[..32]));
        var index = cursor == null ? 0 : Array.FindIndex(snapshot.Cursors, seed => At(seed) == cursor.Value)+1;
        if (cursor != null && index == 0)
        {
            if (snapshot.Intent.Epoch != scope.Epoch && snapshot.Cursors.Any(seed =>
                new Guid(Convert.FromHexString(Hash(new { seed, snapshot.Intent.Epoch, snapshot.Digest })[..32])) == cursor))
                throw new OrderPriceCorrectionException("REPORT_CURSOR_EXPIRED",409);
            throw Hidden();
        }
        var offset = index*PageSize;
        var data = snapshot.Data;
        var reasons = data.Reasons.Concat(snapshot.Operations.Cards.Where(c => c.Reason != null).Select(c => c.Reason!))
            .Concat(snapshot.Analysis?.Reasons ?? [])
            .Distinct().Order(StringComparer.Ordinal).ToArray();
        return new(snapshot.Intent.Id, snapshot.Intent.Request, reasons.Length == 0 ? "READY_COMPLETE" : "READY_PARTIAL",
            snapshot.Digest, snapshot.Source, snapshot.Intent.Request.AsOf ?? snapshot.Source.ObservedAt, VectorOnly, reasons,
            data.Rows.Length, data.Evidence.Length, offset, index < snapshot.Cursors.Length ? At(snapshot.Cursors[index]) : null,
            data.Rows.Skip(offset).Take(PageSize).ToArray(),data.Totals,data.Evidence.Skip(offset).Take(PageSize).ToArray(),
            snapshot.Operations.Cards, snapshot.Operations.ObservedAt, snapshot.Operations.Definition,
            snapshot.Analysis is { } a ? a with { Ranges = a.Ranges.Skip(offset).Take(PageSize).ToArray() } : null);
    }
}
