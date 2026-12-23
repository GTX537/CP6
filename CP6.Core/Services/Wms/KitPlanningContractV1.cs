using System.Text.Json.Serialization;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Wms.StockKernel;

namespace CP6.Core.Services.Wms;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record KitRefV1(string Owner, Guid Id, string Version, string Digest);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record KitResolutionV1(Guid OccurrenceId, Guid OperationId);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record KitDefinitionV1(string Sku, string Name, EngineeringSourceRefV1 Baseline,
    InventoryIdentityRefV1 Product, InventoryIdentityRefV1[] Components, KitResolutionV1[] Substitutions);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record KitPickV1(Guid OccurrenceId, Guid PoolId, Guid RootId, string From, string To);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record KitOrderV1(KitRefV1 Definition, string Direction, string Quantity, UomProfileRefV1 Unit,
    Guid DestinationId, KitRefV1? Predecessor, KitPickV1[] Picks, string StockDigest);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record KitCommandV1(Guid OperationId, Guid ObjectId, string Action, KitRefV1? Expected, string Reason,
    KitDefinitionV1? Definition = null, KitOrderV1? Order = null, Guid? DepartmentId = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record KitSelectionV1(Guid OrderId, KitRefV1 Definition, string Direction, KitRefV1? Predecessor, Guid[] PoolIds);

public sealed record KitUnitV1(UomProfileRefV1 Reference, UomProfileInputV1 Profile);
public sealed record KitItemV1(EngineeringSourceRefV1 Engineering, EngineeringSourceRefV1 Specification,
    InventoryIdentityRefV1 Catalogue, EngineeringMappingRefV1 Mapping, string Profile, string Name,
    FulfilmentRefV1 Product, ReturnStockTechnicalV1 Technical, ReturnStockOwnerV1 Owner,
    ReturnStockCodeV1 Purpose, ReturnStockCodeV1 StockUnit, ReturnStockCodeV1 Precision, KitUnitV1 Base);
public sealed record KitIngredientV1(Guid OccurrenceId, KitItemV1 Item, string Quantity, KitUnitV1 Unit,
    Guid[] Operations, EngineeringSourceRefV1 Required, SubstitutionResolutionV1? Resolution);
public sealed record KitOutputV1(Guid OccurrenceId, KitItemV1 Item, string Quantity, KitUnitV1 Unit,
    Guid OperationId, Guid[] InputOccurrences, string Denominator, KitUnitV1 DenominatorUnit, string QuantityBasis);
public sealed record KitRecipeV1(Guid TenantId, Guid EnvironmentId, string EvidenceMode, EngineeringSourceRefV1 Baseline,
    string ManifestDigest, EngineeringSourceRefV1 Revision, EngineeringSourceRefV1 Configuration, EngineeringSourceRefV1 Site,
    EngineeringSourceRefV1 Relation, string BindingDigest, EngineeringSourceRefV1 Manufacturing, EngineeringSourceRefV1 Mbom,
    EngineeringSourceRefV1 Routing, KitOutputV1 Output, KitIngredientV1[] Inputs, string Purpose, string Activity,
    EngineeringCheckOperationInputV1[] TechnicalOperations, string[] ReleaseRequirements);
public sealed record KitPlaceV1(Guid Id, Guid WarehouseId, string Warehouse, string Location, Guid SiteId);
public sealed record KitRangeV1(Guid OccurrenceId, Guid PoolId, KitPlaceV1 Place, StockSourceRootV1 Root, string From, string To);
public sealed record KitStockV1(Guid ActorId, StockSourceManifestV1 Manifest, KitRangeV1[] Ranges);
public sealed record KitInputV1(KitPickV1 Pick, KitPlaceV1 Place, StockSourceRootV1 Root, string Quantity);
public sealed record KitReceiptPlanV1(Guid OccurrenceId, KitPlaceV1 Place, KitItemV1 Item, string BaseQuantity, string Lot);
public sealed record KitCompositionPlanV1(KitRefV1 Instruction, string KitBaseQuantity, string RecipeBasisQuantity,
    KitUnitV1 Conversion, Guid CutActor, StockSourceManifestV1 Cut, KitInputV1[] Inputs, KitReceiptPlanV1[] Outputs,
    string UseGate = "RECHECK_AT_EXECUTION", string Capacity = "NOT_RESERVED", string Dispatch = "NEVER_SENT");
public sealed record KitSnapshotV1(Guid TenantId, Guid EnvironmentId, Guid Creator, Guid? DepartmentId, string Kind,
    string State, KitDefinitionV1 Definition, KitRecipeV1 Recipe, KitOrderV1? Order, KitCompositionPlanV1? Plan);
public sealed record KitRecordV1(KitRefV1 Reference, KitSnapshotV1 Snapshot, KitRefV1? Composition = null);
public sealed record KitResultV1(Guid OperationId, Guid ObjectId, string Action, KitRefV1 Reference, string State,
    string InputDigest, string Effect = "NO_QUANTITY_EFFECT");
public sealed record KitOriginalV1(KitCommandV1 Command, KitResultV1 Result);
public sealed record KitSummaryV1(KitRefV1 Reference, string Kind, string Sku, string Name, string State,
    string? Direction, string? Quantity, string[] Actions);
public sealed record KitOptionV1(InventoryIdentityRefV1 Reference, string Label, EngineeringSourceRefV1? Baseline);
public sealed record KitPoolV1(Guid Id, string Product, string Warehouse, string Location, string Lot);
public sealed record KitOptionsV1(KitOptionV1[] Products, KitUnitV1[] Units, KitPlaceV1[] Locations,
    KitPoolV1[] Pools, InventoryIdentityDepartmentV1[] Departments, bool AllowsUnbound, KitResolutionV1[] Substitutions, bool HasMore);

// 准确的专业输入与当前读取分开。生产实现只读原 Owner，测试替身不能由请求选择。
internal interface IKitEngineeringV1
{
    Task DiscloseOption(OperationsAccessV1 reader, InventoryIdentityRefV1 reference, CancellationToken ct);
    Task<KitRecipeV1> Current(OperationsAccessV1 reader, KitDefinitionV1 selection, CancellationToken ct);
    Task Disclose(OperationsAccessV1 reader, KitRecipeV1 recipe, CancellationToken ct);
}

// 只接收物理 Owner 已提交的全组组成。没有全组原件时不能从准备单或旧标记构造前驱。
internal sealed record KitBirthV1(KitRefV1 Composition, KitRefV1 PreparedOrder, Guid RootId, ReturnStockLotV1 Lot,
    string From, string To, string PlanDigest);
