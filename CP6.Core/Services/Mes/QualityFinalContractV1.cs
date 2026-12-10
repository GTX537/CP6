using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Wms;
using CP6.Entity.DomainModels.Plm;
using Microsoft.EntityFrameworkCore.Storage;

namespace CP6.Core.Services.Mes;

// 来源 Owner 在自身源门内登记。所有局部坐标均属指定六字段来源及 part。
public sealed record QualityMapSegmentV1(QualityRangeV1 Local, QualityRangeV1 Canonical);
public sealed record QualityDeviationPathV1(ReleaseReservationExpected Reservation, DeviationClaimSeal[] Seals);
public sealed record QualityMapOriginV1(EngineeringSourceRefV1 Source, EngineeringSourceRefV1 Control);
public sealed record QualityEffectMappingV1(ReturnStockWireSourceV1 Source, string PartKey, string Stage,
    EngineeringSourceRefV1 Domain, UomProfileRefV1 LocalUnit, UomProfileRefV1 CanonicalUnit, string LocalExtent,
    QualityMapSegmentV1[] Segments, EngineeringSourceRefV1 SourceMapping, EngineeringSourceRefV1 EffectMapping,
    EngineeringSourceRefV1 AliasHead, long Revision, EngineeringSourceRefV1[] Originals,
    EngineeringSourceRefV1? Conversion, EngineeringSourceRefV1? OrdinaryPath, QualityDeviationPathV1? Deviation,
    QualityMapOriginV1? Origin = null);
public sealed record QualityFamilyKeyV1(EngineeringSourceRefV1 Domain, string Stage);
public sealed record QualityFamilyObligationV1(string Id,string Kind,string State,QualityRangeV1[] Ranges,
    EngineeringSourceRefV1 Cause,EngineeringSourceRefV1? Disposition,string[] Successors);
public sealed record QualityFamilyHeadV1(string FamilyId, long Revision, string? PreviousDigest, string State,
    QualityRangeV1[] Ranges, EngineeringSourceRefV1 Cause, EngineeringSourceRefV1? Disposition,QualityFamilyObligationV1[] Obligations);
public sealed record QualityFamilyCutV1(QualityFamilyKeyV1 Key, UomProfileRefV1 Unit, long Revision,
    EngineeringSourceRefV1 MembershipProof, QualityFamilyHeadV1[] Heads,string LegacyBackfill);
public sealed record QualityFamilyChangeV1(Guid RequestKey, QualityFamilyKeyV1 Key, UomProfileRefV1 Unit, long ExpectedDirectory,
    string Kind, EngineeringSourceRefV1 Authority, EngineeringSourceRefV1 MembershipProof, QualityFamilyHeadV1[] Replacements,
    string LegacyBackfill);

// 专业服务从自己的当前原件构造更改。消费端不能以 HTTP 参数冒充签发、撤回或存量成员完整性证明。
public sealed record QualityAuthorizedFamilyChangeV1(QualityFamilyChangeV1 Change,IDbContextTransaction Transaction,
    Guid Tenant,Guid Environment,string Mode);
public interface IQualityFamilyChangeSourceV1
{
    string Owner { get; }
    Task<QualityAuthorizedFamilyChangeV1?> HoldAuthorizedChangeAsync(CP6Context transaction, Guid actor, Guid environment,
        string mode, Guid requestKey, CancellationToken ct);
}

public sealed record QualityTaskContextV1(QualityEffectMappingV1 Mapping, string PopulationQuantity,
    QualityRangeV1[] PopulationRanges, QualityRangeV1[] LocalRanges, QualityRangeV1[] CanonicalRanges,
    long DirectoryRevision, string DirectoryDigest, string? FamilyId,QualityTechnicalBindingV1 Binding,
    EngineeringSourceRefV1[] PopulationEvidence);
public sealed record QualityResolutionOriginalV1(QualityTaskContextV1 Context,QualityPolicyResolutionV1 Resolution);
public sealed record QualityMappedSourceCutV1(QualityPolicySourceCutV1 SourceCut, QualityEffectMappingV1 Mapping,
    IDbContextTransaction Transaction);

// 参加者须在调用方的原生事务中保持 Source/EffectMapping 当前头，并按原 Owner 协议覆盖全部 writer。
public interface IQualityMappedSourceV1 : IQualityPolicyPopulationSourceV1
{
    Task<QualityMappedSourceCutV1?> HoldMappingAsync(CP6Context transaction, Guid actor, Guid environment, string mode,
        EngineeringSourceRefV1 source, string partKey, CancellationToken ct);
}

// 采购准入参加者只消费 IQC 在同一事务内已持有的来源。
internal interface IQualityPurchaseAdmissionSourceV1 : IQualityPurchaseSourceV1
{
    Task<PurchaseQualityBasisV1?> HoldPurchaseForAdmissionAsync(GoodsReceiptProviderV1.ReceiptAdmission admission,
        OperationsAccessV1 reader, ReturnStockWireSourceV1 source, string part, CancellationToken ct);
    Task<QualityMappedSourceCutV1?> HoldMappingForAdmissionAsync(GoodsReceiptProviderV1.ReceiptAdmission admission,
        OperationsAccessV1 reader, EngineeringSourceRefV1 source, string part, CancellationToken ct);
    Task<QualityPolicySourceCutV1?> ReadAuthorizedCurrentForAdmissionAsync(GoodsReceiptProviderV1.ReceiptAdmission admission,
        OperationsAccessV1 reader, EngineeringSourceRefV1 source, CancellationToken ct);
}
public sealed record QualityMappedLocatorV1(EngineeringSourceRefV1 Source, EngineeringSourceRefV1 Control,string PartKey);

// 批量提供者在同一事务预收齐全部原锁，按 rank 再按原 Owner 键排序，结果与输入一一对应。
public interface IQualityMappedBatchSourceV1 : IQualityMappedSourceV1
{
    Task<QualityMappedSourceCutV1[]> HoldMappingsAsync(CP6Context transaction, Guid actor, Guid environment,
        string mode, QualityMappedLocatorV1[] sources,CancellationToken ct);
}
public sealed record QualityEffectIdentityV1(string Consumer, string OwnerIntentKey, string Kind,
    ReturnStockWireSourceV1 Source, string PartKey,string? StockAction=null);
public sealed record QualityFinalRequestV1(QualityMappedLocatorV1 Locator,QualityEffectIdentityV1 Effect,
    QualityRangeV1[] Local,string ExpectedContext,QualityPolicyRefV1 Policy,long Catalog,string BusinessDigest);
public sealed record QualityConsumerProofV1(QualityEffectIdentityV1 Effect, string BusinessDigest, UomProfileRefV1 Unit,
    QualityRangeV1[] LocalRanges, QualityRangeV1[] CanonicalRanges, EngineeringSourceRefV1[] OriginalResults);
public sealed record QualityConsumerResultCutV1(QualityConsumerProofV1 Proof,IDbContextTransaction Transaction,
    Guid Tenant,Guid Environment,string Mode);

// 消费者用同一连接的真实业务原件实现此端口。F02 只接受已在当前事务内可见的成功结果。
public interface IQualityConsumerResultSourceV1
{
    string Consumer { get; }
    // 只声明已接入该消费者的准确协议。普通库存用途由 IQC R5 有界后继登记。
    string EffectContract { get; }
    // 在消费者自己的普通写门内核对动作、主体、意图和来源，提交时在已持门内重核。
    Task<bool> HoldEffectWriterAsync(CP6Context transaction,Guid actor,Guid environment,string mode,
        QualityEffectIdentityV1 effect,CancellationToken ct);
    Task<QualityConsumerResultCutV1?> ReadAuthorizedResultAsync(CP6Context transaction, Guid actor, Guid environment,
        string mode, QualityEffectIdentityV1 effect, CancellationToken ct);
}
public sealed record QualityStockAdmissionV1(IDbContextTransaction Transaction,QualityEffectIdentityV1 Effect,
    QualityRangeV1[] Local,EngineeringSourceRefV1 Disposition,EngineeringSourceRefV1[] Evidence);
// IQC R5 的 IF03 持有必要的专业、测量、范围及库存原门。只返回本次普通应用已获准的准确段。
public interface IQualityOrdinaryStockCurrentV1 : IQualityConsumerResultSourceV1
{
    Task<QualityStockAdmissionV1?> HoldStockAdmissionAsync(CP6Context db,Guid actor,Guid environment,string mode,
        QualityEffectIdentityV1 effect,QualityRangeV1[] local,CancellationToken ct);
}
public sealed record QualityGuardOriginalV1(Guid Tenant,Guid Environment,string Mode,Guid Actor,string UseKey,
    string SourceContextDigest,string ResolutionDigest,string FamilyCutDigest,string BusinessDigest,string QualityBasisKind);
public sealed record QualityUseFactV1(QualityEffectIdentityV1 Effect, string BusinessDigest, QualityPolicyResolutionV1 Resolution,
    QualityTaskContextV1 TaskContext, QualityConsumerProofV1 Result,QualityGuardOriginalV1 Guard,string GuardDigest,
    DateTimeOffset RecordedAt,EngineeringSourceRefV1[]? StockOriginals=null);
