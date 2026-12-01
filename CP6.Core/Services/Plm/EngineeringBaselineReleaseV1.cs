using System.Text.Json.Serialization;
using CP6.Core.EFDbContext;

namespace CP6.Core.Services.Plm;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record EngineeringReleaseCommandV1(Guid OperationId, EngineeringSourceRefV1 Baseline,
    string TechnicalManifestDigest, string Purpose, EngineeringSourceRefV1[] TargetRefs);

public sealed record EngineeringReleaseDispatchV1(string Schema, Guid EnvironmentId, Guid TenantId, Guid RequestedBy,
    string EvidenceMode, EngineeringReleaseCommandV1 Command);

public sealed record EngineeringReleaseReceiptV1(Guid OperationId, EngineeringSourceRefV1 Baseline, string DispatchDigest);

public sealed record EngineeringReleaseOwnerLinkV1(Guid EnvironmentId, Guid TenantId, Guid RequestKey, string DispatchDigest,
    EngineeringSourceRefV1 Release, EngineeringSourceRefV1 Receipt);

public sealed record EngineeringReleaseDisclosureV1(EngineeringReleaseOwnerLinkV1 Link, string[] ReadActions);

public sealed record EngineeringReleaseOperationV1(Guid OperationId, string State, EngineeringReleaseReceiptV1? Result = null);
public sealed record EngineeringReleaseViewV1(EngineeringReleaseDispatchV1 Dispatch, string DispatchDigest,
    EngineeringReleaseOwnerLinkV1? Link, string[] ReadActions);

// 由部署注册的 REL Owner 在调用方的本地事务内读取原关联，并按当前主体复核披露权。
// 原请求摘要绑定租户、环境、申请人、基线、用途与全部目标准确版本。
public interface IEngineeringReleaseReceiptSourceV1
{
    string ReleaseOwner { get; }
    string ReceiptOwner { get; }
    Task<EngineeringReleaseDisclosureV1?> ReadAuthorizedOriginalAsync(CP6Context transaction, Guid readerId,
        EngineeringReleaseDispatchV1 dispatch, string dispatchDigest, CancellationToken ct);
}
