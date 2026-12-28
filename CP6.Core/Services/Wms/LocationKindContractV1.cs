using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json.Serialization;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Wms.StockKernel;

namespace CP6.Core.Services.Wms;

internal sealed record LocationKindAddressV1(Guid TenantId, Guid EnvironmentId, Guid? SandboxId,
    Guid WarehouseId, Guid SiteId, Guid LocationId);

internal sealed record LocationKindChangeV1(LocationKindAddressV1 Address, StockRefV1? Previous, string Action,
    string Code, EngineeringSourceRefV1 Dictionary, EngineeringSourceRefV1 Decision,
    DateTimeOffset From, DateTimeOffset Until);

internal sealed record LocationKindCommandV1(Guid OperationId, ImmutableArray<LocationKindChangeV1> Changes);
internal sealed record LocationKindApprovalV1(Guid OperationId, LocationKindChangeV1 Change);

// 来源必须在传入连接的当前事务内持有已批准决定及适用字典，返回两者原始写入的顶层 xid8。
// 撤销须有独立的批准决定。任何一项缺失、撤销、错版或无法持有均返回空。
internal sealed record LocationKindHeldV1(LocationKindApprovalV1 Approval, Guid TransactionId,
    string DecisionWriter, string DictionaryWriter);
internal interface ILocationKindSourceV1
{
    Guid? SandboxId { get; }
    string DecisionOwner { get; }
    string DictionaryOwner { get; }
    Task<LocationKindHeldV1?> HoldAsync(CP6Context db, Guid decisionId, CancellationToken ct);
}

internal sealed record LocationKindVersionV1(Guid OperationId, Guid ActorId, long Revision, LocationKindChangeV1 Change)
{
    [JsonIgnore]
    internal StockRefV1 Reference => new(LocationKindOwnerV1.Owner, Change.Address.LocationId.ToString("D"),
        Revision.ToString(CultureInfo.InvariantCulture), "LOCATION-KIND/1", "1",
        MainOwnerOperationJournalV1.Digest(MainOwnerOperationJournalV1.Encode(this)));
}

internal sealed record LocationKindResultV1(Guid OperationId, ImmutableArray<LocationKindVersionV1> Versions);
internal sealed record LocationKindCheckV1(string State, LocationKindResultV1? Result, string? Reason);
internal sealed record LocationKindViewV1(string State, string WarehouseCode, StockRefV1 LocationRef,
    LocationKindVersionV1? Current);
