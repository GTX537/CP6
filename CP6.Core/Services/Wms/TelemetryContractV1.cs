using System.Text.Json.Serialization;

namespace CP6.Core.Services.Wms;

// 服务身份与来源均由服务端提供，批正文没有租户、站点、模式或设备覆盖字段。
public sealed record TelemetryAdapterV1(Guid Environment, Guid Tenant, Guid Principal, string Client,
    string Version, string Mode, bool CanSubmit);
internal sealed record TelemetrySourceV1(Guid Stream, string Site, string Warehouse, string Location, string Sensor,
    string Kind, string Unit, string Mode, string Adapter, Guid Principal, string Device, string Origin);

public sealed record TelemetryPolicyV1(string PolicyId, string Revision, string Unit, string? Low, string? High,
    int ClearCount, string Hysteresis, int FreshnessSeconds, int FutureToleranceSeconds, DateTimeOffset EffectiveFrom,
    string Approval, string Approver, string Severity, bool NoThreshold = false);
internal sealed record TelemetryProfileV1(string Revision, string AdapterVersion, string DeviceVersion,
    string Session, DateTimeOffset From, DateTimeOffset Until, string Calibration, string Qualification,
    bool Enabled, bool Connected, TelemetryPolicyV1 Policy);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TelemetryPointV1(string EventId, string Session, string Sequence, DateTimeOffset ReadAt,
    string? Value, string Unit, string? Calibration, string Clock, string Evidence);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TelemetryBatchV1(Guid OperationId, Guid Stream, string Revision, TelemetryPointV1[] Items);
public sealed record TelemetryItemV1(int Index, string? EventId, string State, Guid? ReadingId = null,
    string? Quality = null, bool? Late = null);
public sealed record TelemetryBatchResultV1(Guid OperationId, Guid Stream, string Mode, string Revision,
    string State, TelemetryItemV1[] Items);

public sealed record TelemetryReadingV1(Guid ReadingId, Guid Stream, string Mode, string Origin, string Adapter,
    string Sensor, string EventId, string Session, string Sequence, DateTimeOffset ReadAt, DateTimeOffset ReceivedAt,
    string? Value, string Unit, string BindingRevision, string? Calibration, string Clock, string Quality,
    string Evidence, string Qualification, TelemetryPolicyV1 Policy, bool Late, bool Violation);
public sealed record TelemetryHistoryV1(Guid Stream, string Mode, Guid? Cut, int Total, TelemetryReadingV1[] Items);
public sealed record TelemetryAlarmV1(Guid AlarmId, Guid Stream, string Mode, TelemetryPolicyV1 Policy,
    Guid TriggerReading, Guid RelevantReading, DateTimeOffset StartedAt, string Signal, string Workflow,
    int NormalCount, long Revision, Guid? ClearReading = null, Guid? AckBy = null, DateTimeOffset? AckAt = null,
    string? AckReason = null, Guid? ClosedBy = null, DateTimeOffset? ClosedAt = null, string? CloseReason = null)
{
    public string Tag => $"\"IOT1:{Stream:D}:{AlarmId:D}:{Revision}\"";
}
public sealed record TelemetrySensorV1(Guid Stream, string Site, string Warehouse, string Location, string Sensor,
    string Kind, string Mode, string Origin, string Unit, bool Enabled, string BindingRevision, TelemetryPolicyV1 Policy,
    int Count, TelemetryReadingV1? Current, string Quality, string Knowledge, TelemetryAlarmV1[] Alarms,
    bool CanAck, bool CanClose, bool CanRecover)
{
    public string? LastValue => Current?.Value;
    public DateTimeOffset? LastReadAt => Current?.ReadAt;
    public DateTimeOffset? LastReceivedAt => Current?.ReceivedAt;
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TelemetryReasonV1(Guid OperationId, string Reason);
public sealed record TelemetryDecisionV1(Guid OperationId, Guid Stream, Guid AlarmId, string Action, string Tag, string Reason);
public sealed record TelemetryReceiptV1(Guid OperationId, Guid Stream, Guid AlarmId, string Mode, string Action,
    string Tag, string Reason, string State, string Signal, string Workflow, string ResultTag, Guid TriggerReading,
    string PolicyId, string PolicyRevision, Guid Actor, DateTimeOffset RecordedAt);
