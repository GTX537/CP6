using System.Text.Json.Serialization;

namespace CP6.Core.Services.Fin;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BankSecretEditV1(string Mode, string? AccountNumber, string? HolderName, string? Routing);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SupplierBankDraftV1(string Name, Guid SupplierBpId, Guid BeneficiaryBpId, string Purpose,
    string Currency, string Country, string IdentifierType, DateOnly From, DateOnly? ToExclusive,
    BankSecretEditV1 Secret, Guid? VerificationId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BankFileEvidenceV1(Guid FileId, long Revision, string Digest);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SupplierBankCommandV1(Guid OperationRef, string Kind, long ExpectedScopeRevision,
    Guid? RootId, GlHeadsV1? ExpectedHeads, string? Code, SupplierBankDraftV1? Content, bool? Activate,
    Guid? PreviewId, Guid? DecisionId, string Reason, GlTimelineReferenceV1? TimelineSubject = null,
    BankFileEvidenceV1? Evidence = null, Guid? VerificationId = null);

public sealed record BankDependencyControlsV1(string BpScopeRevision,string VerificationRevocationRevision);
internal sealed record BankSourceWitnessV1(string[] Chain,long FormatRevision,Guid? VerificationId,long FileRevision,
    BankDependencyControlsV1 Controls);

// 不可变版本只引用随机秘密身份。账户原文和银行原操作均在独立的保护用途下加密。
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record SupplierBankVersionV1(string Name, Guid SupplierBpId, Guid BeneficiaryBpId,
    string Purpose, string Currency, string Country, string IdentifierType, DateOnly From, DateOnly? ToExclusive,
    Guid SecretId, Guid? VerificationId) : IFinanceMasterContentV1
{
    Guid? IFinanceMasterContentV1.ParentRootId => null;
    internal object Display(bool readProof) => new { Name, SupplierBpId, BeneficiaryBpId, Purpose, Currency, Country,
        IdentifierType, From, ToExclusive, verified = readProof ? VerificationId.HasValue : (bool?)null,
        verificationId = readProof ? VerificationId : null, maskedAccount = "****" };
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BankUseQueryV1(Guid RootId, Guid VersionId, Guid SupplierBpId, Guid BeneficiaryBpId,
    string Purpose, string Currency);
