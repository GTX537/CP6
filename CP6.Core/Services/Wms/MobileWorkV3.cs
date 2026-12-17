using System.Text.Json;
using System.Text.Json.Serialization;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Pub;

namespace CP6.Core.Services.Wms;

/// <summary>业务根与请求键分开。手工作业只建立现场指令，库存资格由数量 Owner 单独裁决。</summary>
public sealed record MobileWorkSourceV3(string Kind, Guid SourceLine, string ScopeVersion, string WarehouseCd,
    string From, string To, string? Product = null, string? Quantity = null, string? Uom = null,
    Guid? LabelOperationId = null, string? Purpose = null);

public sealed record MobileScanV3(string ClientScanNo, string Step, string Raw, string ProfileDigest, string InputKind);
public sealed record MobileCompletionV3(Guid[] AcceptedScanRefs, string? Quantity, string ProfileDigest);
public sealed record MobileCopyInputV3(Guid CopyId, FileContentRefV1 Content, Guid? Replaces = null);
public sealed record MobileCopyV3(Guid TaskId, Guid CopyId, FileContentRefV1 Content, Guid? Replaces,
    Guid OperationId, Guid? SealedBy, string Status);

public sealed record MobileWorkCommandV3(string Contract, Guid OperationId, string Action,
    Guid? TaskId = null, string? ExpectedTag = null, Guid? ExecutionId = null, int? ExecutionVersion = null,
    string? DeviceId = null, string? AssignedTo = null, string? Reason = null, MobileWorkSourceV3? Source = null,
    MobileScanV3? Scan = null, MobileCompletionV3? Completion = null, MobileCopyInputV3? Copy = null);

public sealed record MobileScanProfileV3(string Version, string[] RequiredSteps, string QuantityRule, string Digest);
public sealed record MobilePrintV3(Guid JobId, string JobNo, string PrintIntentRoot, string TemplateDigest,
    string PayloadDigest, int Copies, Guid? Attempt, string? SubmissionKey, string Gateway, string Physical);
public sealed record MobileWorkTaskV3(Guid Id, string Tag, int Revision, MobileWorkSourceV3 Source, string WorkIntentRoot,
    string Status, string? AssignedTo, Guid ExecutionId, int ExecutionVersion, MobileScanProfileV3 Profile,
    string SourceSyncStatus, MobilePrintV3? Print);
public sealed record MobileWorkReceiptV3(Guid OperationId, string Action, string? ExpectedTag, MobileWorkTaskV3 Task,
    string Outcome, int DispatchCount, Guid? ScanId = null, MobileCopyV3? Copy = null, Guid? OwnerCommandKey = null);

public sealed record MobileOutcomeV3(Guid OperationId, Guid TaskId, Guid OwnerCommandKey, string InputDigest,
    string WorkIntentRoot, Guid ExecutionId, string Knowledge, MobilePrintV3? Print);

public interface IMobileWorkV3
{
    Task<MobileWorkReceiptV3> ExecuteWorkAsync(Guid? target, JsonElement body, string? signature, CancellationToken ct = default);
    Task<MobileWorkReceiptV3> WorkOriginalAsync(Guid operationId, CancellationToken ct = default);
    Task<MobileWorkTaskV3> WorkAsync(Guid taskId, CancellationToken ct = default);
    Task<IReadOnlyList<MobileWorkTaskV3>> ListWorkAsync(int page, bool openOnly, CancellationToken ct = default);
    Task<MobileOutcomeV3> WorkOutcomeAsync(Guid operationId, CancellationToken ct = default);
    Task<MobileCopyV3> WorkCopyAsync(Guid taskId, Guid copyId, CancellationToken ct = default);
}

internal sealed record MobileObservationV3(Guid Id, Guid Actor, string Device, Guid Execution, int Generation,
    MobileScanV3 Scan, string Normalized);
internal sealed record MobileWorkStateV3(MobileWorkTaskV3 Task, Guid Creator, Guid? Operator, string? Device,
    MobileObservationV3[] Accepted, MobileCopyV3? ActiveCopy, MobileOwnerIntentV3? Intent, Guid? Assignee = null);
internal sealed record MobileOwnerIntentV3(Guid OperationId, Guid OwnerCommandKey, string Digest, string Root,
    Guid ExecutionId, Guid[] Scans, string Knowledge)
{
    // 派送前的缺件与已经受理后的未知不能互换。该映射不赋予任何原生 Owner 写权限。
    internal string Observe(string kind, string? knowledge) => knowledge switch
    {
        "PENDING" => "COMPLETION_PENDING",
        "NOT_OBSERVED" or "UNKNOWN" or null => "OUTCOME_UNKNOWN",
        "REQUIRED_FENCED" when Knowledge == "REQUIRED_FENCED" => "REQUIRED_FENCED",
        "REQUIRED_FENCED" => "OUTCOME_UNKNOWN",
        "PARTIAL" when kind is not ("MOVE" or "PUTAWAY") => "RECOVERY_REQUIRED",
        "REJECTED_NO_EFFECT" => "REJECTED_NO_EFFECT",
        // 完整原件与余量由具名适配器验证，缺原件的状态文本一律不能证明成功。
        _ => "RECOVERY_REQUIRED"
    };
}

internal static class MobileWorkProtocolV3
{
    internal const string Contract = "S1-WMS-MOBILE-3";
    internal const string Owner = "Main.Wms.Mobile.v3";
    internal static OrderPriceCorrectionException Invalid(string code = "WORK_INPUT_INVALID") => new(code, 400);
    internal static OrderPriceCorrectionException Hidden() => new("RESOURCE_NOT_FOUND", 404);
    internal static OrderPriceCorrectionException Conflict(string code) => new(code, 409);
    internal static OrderPriceCorrectionException Fenced() => new("REQUIRED_FENCED", 503);
    internal static string Digest<T>(T value) => MainOwnerOperationJournalV1.Digest(MainOwnerOperationJournalV1.Encode(value));

    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false, NumberHandling = JsonNumberHandling.Strict
    };

    internal static MobileWorkCommandV3 Decode(JsonElement body)
    {
        try
        {
            var command = body.Deserialize<MobileWorkCommandV3>(Wire);
            if (command == null || command.OperationId == Guid.Empty) throw Invalid();
            return command;
        }
        catch (JsonException) { throw Invalid(); }
    }

    internal static string Permission(MobileWorkCommandV3 c)
    {
        if (c.Contract != Contract || c.Action is null) throw Invalid();
        var create = c.Action == "create";
        if (create != (c.Source != null) || create != (c.TaskId == null) || c.TaskId == Guid.Empty
            || create != (c.ExpectedTag == null) || !create && (c.ExecutionId == null || c.ExecutionVersion == null)
            || create && (c.ExecutionId != null || c.ExecutionVersion != null)
            || (c.Action == "scan") != (c.Scan != null) || (c.Action == "complete") != (c.Completion != null)
            || (c.Action == "assign") != (c.AssignedTo != null)
            || (c.Action is "adopt-copy" or "replace-copy" or "seal-copy") != (c.Copy != null)
            || (c.Action is "pause" or "release" or "takeover" or "cancel") != (c.Reason != null)
            || c.Reason != null && !Text(c.Reason, 512)
            || c.DeviceId != null && !Text(c.DeviceId, 128)
            || (c.Action is "claim" or "start" or "scan" or "complete" or "release" or "takeover") && !Text(c.DeviceId, 128)
            || (c.Action is "create" or "assign" or "cancel" or "adopt-copy" or "replace-copy" or "seal-copy") && c.DeviceId != null)
            throw Invalid();
        return c.Action switch
        {
            "create" => "add", "adopt-copy" or "replace-copy" or "seal-copy" => "assign",
            "claim" or "start" or "pause" or "release" or "takeover" or "assign" or "scan" or "complete" or "cancel" => c.Action,
            _ => throw Invalid()
        };
    }

    internal static bool Text(string? value, int max) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= max && value.Trim() == value && !value.Any(char.IsControl);
    internal static decimal Quantity(string? raw)
    {
        if (!Text(raw, 22)) throw Invalid("WORK_QUANTITY_INVALID");
        var parts = raw!.Split('.');
        if (parts.Length > 2 || parts[0].Length is 0 or > 13 || parts.Length == 2 && parts[1].Length is 0 or > 8
            || parts.Any(part => !part.All(char.IsAsciiDigit))
            || !decimal.TryParse(raw, System.Globalization.NumberStyles.AllowDecimalPoint,
                System.Globalization.CultureInfo.InvariantCulture, out var number) || number <= 0)
            throw Invalid("WORK_QUANTITY_INVALID");
        return number;
    }

    internal static string Root(Guid tenant, MobileWorkSourceV3 source) =>
        Digest(new { tenant, source.SourceLine, workAction = source.Kind, source.ScopeVersion });

    internal static MobileScanProfileV3 Profile(MobileWorkSourceV3 source)
    {
        const string version = "MOBILE-EXACT-1";
        string[] steps = source.Kind == "MOVE" ? ["FROM", "PRODUCT", "TO", "QUANTITY"] : [];
        var rule = source.Kind == "MOVE" ? "POSITIVE_BOUNDED" : "NO_STOCK_QUANTITY";
        return new(version, steps, rule, Digest(new { version, source, steps, rule }));
    }
}
