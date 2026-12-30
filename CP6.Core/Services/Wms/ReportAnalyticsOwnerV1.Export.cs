using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;

namespace CP6.Core.Services.Wms;

public sealed partial class ReportAnalyticsOwnerV1
{
    private sealed record ExportIntent(Guid Id, Guid ReportId, string Format, string Digest,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ReportDefinition = null);
    private sealed record Artifact(AnalyticsExportV1 Receipt, byte[] Bytes);
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private static async Task ExportRight(Scope scope, CancellationToken ct) =>
        await scope.Report.ActionAsync(Resource, "export", ct);

    private async Task<Artifact> ReadArtifact(Scope scope, Guid key, CancellationToken ct)
    {
        await ExportRight(scope,ct);
        var intent = await Original<ExportIntent>(scope,"export-request",key,ct) ?? throw Hidden();
        var snapshot = await Authorized(scope,intent.ReportId,ct);
        var saved = await Original<Artifact>(scope,"artifact",key,ct) ?? throw new OrderPriceCorrectionException("REPORT_BUILDING",202);
        if (saved.Receipt.ReportId != intent.ReportId || saved.Receipt.OperationId != key ||
            saved.Receipt.ReportDigest != snapshot.Digest || saved.Receipt.Format != intent.Format ||
            MainOwnerOperationJournalV1.Digest(saved.Bytes) != saved.Receipt.Sha256) throw Hidden();
        return saved;
    }

    public Task<AnalyticsExportV1> ExportAsync(Guid key, Guid reportId, string format, CancellationToken ct = default) =>
        Export(key,new(reportId,format),ct);

    public Task<AnalyticsExportV1> ResumeExportAsync(Guid key, CancellationToken ct = default) => Export(key,null,ct);

    private async Task<ExportIntent?> FindExport(Scope scope, Guid key, AnalyticsExportRequestV1? input, CancellationToken t)
    {
        await ExportRight(scope,t);
        if (await Original<Intent>(scope,"request",key,t) is { } report)
        {
            await CheckRequest(scope,report.Request,t);
            if (await Original<Snapshot>(scope,"snapshot",key,t) != null) await Authorized(scope,key,t);
            else await FixedRejection(scope,report,t);
            throw input == null ? Hidden() : Conflict();
        }
        var stored = await Original<ExportIntent>(scope,"export-request",key,t);
        if (stored != null)
        {
            await Authorized(scope,stored.ReportId,t);
            if (input != null && (input.ReportId != stored.ReportId || input.Format != stored.Format))
            {
                await Authorized(scope,input.ReportId,t);
                throw Conflict();
            }
        }
        return stored;
    }

    public Task<AnalyticsRegistrationV1<AnalyticsExportRequestV1>> ResolveExportAsync(Guid id,
        AnalyticsExportRequestV1 input, CancellationToken ct = default) => ExportRegistration(id,input,false,ct);

    public Task<AnalyticsRegistrationV1<AnalyticsExportRequestV1>> RetireExportAsync(Guid id,
        AnalyticsExportRequestV1 input, CancellationToken ct = default) => ExportRegistration(id,input,true,ct);

    private Task<AnalyticsRegistrationV1<AnalyticsExportRequestV1>> ExportRegistration(Guid id,
        AnalyticsExportRequestV1 input, bool retire, CancellationToken ct) =>
        Run(true,async (scope,t) =>
        {
            RequireOwnerField(scope);
            if (id == Guid.Empty || input == null) throw Bad();
            if (await FindExport(scope,id,input,t) != null)
                return new AnalyticsRegistrationV1<AnalyticsExportRequestV1>(id,"exports",input,"REGISTERED");
            return await Unregistered(scope,id,"exports",input,retire,() => PrepareExport(scope,id,input,t),t);
        },ct);

    private async Task<ExportIntent> PrepareExport(Scope scope, Guid id, AnalyticsExportRequestV1 input, CancellationToken ct)
    {
        if (id == Guid.Empty || input.Format is not ("CSV" or "JSON")) throw Bad();
        var snapshot = await Authorized(scope,input.ReportId,ct);
        return new(id,input.ReportId,input.Format,snapshot.Digest,snapshot.Analysis?.Schema);
    }

    private async Task<AnalyticsExportV1> Export(Guid key, AnalyticsExportRequestV1? input, CancellationToken ct)
    {
        var request = await Run(true, async (scope,t) =>
        {
            if (await FindExport(scope,key,input,t) is { } stored) return stored;
            if (input == null) throw Hidden();
            await RequireActiveNumber(scope,key,t);
            var intent = await PrepareExport(scope,key,input,t);
            await Save(scope,"export-request",key,input,intent,[input.ReportId],t);
            return intent;
        },ct);
        return await AfterRegistration(Run(true,async (scope,t) =>
        {
            await ExportRight(scope,t);
            if (request != await Original<ExportIntent>(scope,"export-request",key,t)) throw Hidden();
            if (await Original<Artifact>(scope,"artifact",key,t) != null) return (await ReadArtifact(scope,key,t)).Receipt;
            var snapshot = await Authorized(scope,request.ReportId,t);
            if (snapshot.Digest != request.Digest) throw Hidden();
            var bytes = Render(snapshot,request.Format);
            var receipt = new AnalyticsExportV1(key,request.ReportId,request.Digest,request.Format,
                snapshot.Data.Rows.Length, bytes.LongLength,MainOwnerOperationJournalV1.Digest(bytes),DateTimeOffset.UtcNow.AddHours(1));
            await Save(scope,"artifact",key,request,new Artifact(receipt,bytes),[request.ReportId],t);
            return receipt;
        },ct));
    }

    public Task<AnalyticsExportV1> ReadExportAsync(Guid key, CancellationToken ct = default) =>
        Run(false,async (scope,t) => (await ReadArtifact(scope,key,t)).Receipt,ct);

    public Task<byte[]> DownloadAsync(Guid key, CancellationToken ct = default) =>
        Run(false,async (scope,t) =>
        {
            var artifact = await ReadArtifact(scope,key,t);
            if (artifact.Receipt.ExpiresAt <= DateTimeOffset.UtcNow) throw new OrderPriceCorrectionException("REPORT_EXPORT_EXPIRED",409);
            return artifact.Bytes;
        },ct);

    internal static string CsvText(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "\"\"";
        var at = 0;
        while (at < value.Length && (char.IsWhiteSpace(value[at]) || char.IsControl(value[at]) ||
            CharUnicodeInfo.GetUnicodeCategory(value[at]) == UnicodeCategory.Format)) at++;
        if (value[0] is '\t' or '\n' or '\r' || at < value.Length && "=+-@＝＋－＠".Contains(value[at]))
            value = "'" + value;
        return "\"" + value.Replace("\"","\"\"") + "\"";
    }

    private static byte[] Render(Snapshot snapshot, string format)
    {
        var data = snapshot.Data;
        var metadata = new { schema = snapshot.Analysis == null ? "analytics.v1" : "analytics.v2", reportId = snapshot.Intent.Id, snapshot.Digest,
            snapshot.Intent.Request, snapshot.Source, consistency = VectorOnly, snapshot.Operations.Definition,
            snapshot.Operations.ObservedAt, snapshot.Operations.Cards, data.Totals, data.Reasons };
        if (format == "JSON")
            return snapshot.Analysis == null
                ? JsonSerializer.SerializeToUtf8Bytes(new { metadata, data.Rows, data.Evidence }, Web)
                : JsonSerializer.SerializeToUtf8Bytes(new { metadata, data.Rows, data.Evidence, snapshot.Analysis }, Web);
        // 查看版使用白名单与文本转义。最后一列是保留原始文本及量义的机器可读 JSON。
        var csv = new StringBuilder("\uFEFF记录,仓库,库位,产品,批次,货主类型,货主编码,单位,单位版,位置,数量,分配量,可用量,可用状态,数量原因,控制原因,金额,币种,金额原因,原值JSON\r\n");
        void Write(params string?[] fields) => csv.AppendJoin(',', fields.Select(CsvText)).Append("\r\n");
        void Metadata(string kind, object item) => Write([kind, .. Enumerable.Repeat<string?>(null,18),
            JsonSerializer.Serialize(item,Web)]);
        Metadata("快照",metadata);
        foreach (var r in data.Rows)
            Write("数量",r.Warehouse,r.Location,r.Product,r.Lot,r.Owner,r.OwnerCode,r.Unit,r.UnitVersion,r.Position,
                r.Quantity,r.Allocated,r.Free,r.FreeState,r.QuantityReason,r.ControlReason,r.Value,r.Currency,r.ValueReason,
                JsonSerializer.Serialize(r,Web));
        foreach (var e in data.Evidence) Metadata("来源",e);
        if (snapshot.Analysis is { } a)
        {
            Metadata("分析定义",new { a.Schema,a.SourceCut,a.SourceDigest,a.AsOf,a.Algorithm,a.IdleDays,
                a.Period,a.Scope,a.TotalRanges,a.Reasons });
            foreach (var calendar in a.Calendars) Metadata("站点日历",calendar);
            foreach (var month in a.Months) Metadata("月报",month);
            foreach (var item in a.Abc) Metadata("ABC",item);
            foreach (var range in a.Ranges) Metadata("库龄与呆滞",range);
            Metadata("桥接健康",a.Bridge);
        }
        return Encoding.UTF8.GetBytes(csv.ToString());
    }
}
