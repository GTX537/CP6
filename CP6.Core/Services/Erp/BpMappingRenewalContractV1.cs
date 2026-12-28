using System.Text.Json.Serialization;

namespace CP6.Core.Services.Erp;

// 只接收关系坐标。主体、租户、权威、观察、签认及其期限都由服务端确定。
internal sealed record BpMappingRenewalCommandV1(Guid CommandId, string LegalEntityKey, Guid AccountId,
    Guid BpId, long Revision, string SemanticHash);

internal sealed record BpMappingRenewalBindingV1(Guid Tenant, Guid Actor, BpMappingRenewalCommandV1 Command,
    Guid Scope, string PartnerCode, Guid OriginalObservation, string IdentityHash, string BusinessVersion,
    Guid DecisionId, long DecisionPosition, string DecisionDigest, string DecisionAuthorityHash, string AccountAuthorityHash);

// 仅供本人查回与本域引用，不是许可。消费时必须重新打开已提交原件。
internal sealed record BpMappingRenewalV1(Guid ProofId, BpMappingRenewalBindingV1 Binding, string BodyHash,
    string TrustHash, DateTimeOffset SourceAsOf, DateTimeOffset ExpiresAt, DateTimeOffset RecordedAt, string AuthorityDigest)
{
    [JsonIgnore]
    internal BpUseSourceRef Reference => new(BusinessPartnerWorkspaceV1.DirectoryOwner, ProofId.ToString("D"), "1",
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(BusinessPartnerWorkspaceV1.Canonical(this))),
        "ACCOUNT_MAPPING_RENEWAL");
}
