using System.Data;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Sys;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace CP6.Core.Services.Integration;

/// <summary>Current original-session authority for independent manufacturing, reporting, outbound and inbound operations.</summary>
public sealed partial class OperationsOwnerV1
{
    // 只有创建原生写事务的外层能登记。共享主体列表或持有子动作围栏不代表拥有根终检。
    private sealed record StockRoot(OperationsAccessV1 Parent, Guid Tenant, System.Data.Common.DbTransaction Native);
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<IDbContextTransaction, StockRoot> StockRoots = new();

    internal static void RequireStockRoot(CP6Context context, OperationsAccessV1 parent)
    {
        if (!parent.OwnsContext(context) || !parent.HoldsWriteFence ||
            context.Database.CurrentTransaction is not { } tx || !StockRoots.TryGetValue(tx, out var root) ||
            !ReferenceEquals(root.Parent, parent) || root.Tenant != context.CurrentTenantId ||
            !ReferenceEquals(tx.GetDbTransaction(), root.Native) ||
            !ReferenceEquals(root.Native.Connection, context.Database.GetDbConnection()) ||
            root.Native.IsolationLevel != IsolationLevel.ReadCommitted)
            throw Wms.StockKernel.StockProfileRegistryV1.NativeRequired();
    }

    internal const string Mes = "mes-work-order", Outbound = "wms-outbound-order",
        Production = "mes-production-result", Inbound = "wms-inbound-order", Receipt = "wms-inbound-receipt",
        Stock = "wms-stock", StockTake = "wms-stocktake", WmsDashboard = "wms-dashboard", MesDashboard = "mes-dashboard", Defect = "mes-defect", MaterialShortage = "wms-material-shortage", LotTrace = "wms-lot-trace", CrossDock = "wms-cross-dock", Slotting = "wms-slotting", Vmi = "wms-vmi", Kitting = "wms-kitting", ReportCenter = "wms-report-center", Warehouse = "wms-warehouse", Location = "wms-location", Routing = "wms-outbound-routing",
        StockQc = "wms-stock-qc", InboundQc = "wms-qc-inspection", Quality = "mes-quality-inspection", Machine = "mes-machine", Oee = "mes-oee", Planning = "mes-planning-board", Achievement = "mes-plan-achievement", Rma = "wms-rma", Replenish = "wms-replenish", Mobile = "wms-mobile", WorkCenter = "mes-work-center", ProcessCostRate = "mes-process-cost-rate", StockDwell = "wms-stock-dwell", Expiry = "wms-expiry";
    internal const string ToolInstance = "wms-plate-mold";
    internal const string PlateMold = "erp-plate-mold", ToolSpecification = "plm-tool-specification";
    internal const string Product = "product", BusinessPartner = "erp-business-partner";
    internal const string FinCost = "fin-cost";
    internal const string BusinessPartnerProfileQuery = "profile-query";
    internal const string LocationRule = "wms-location-rule";
    internal const string InventoryIdentity = "wms-inventory-identity";
    internal const string TransferEnvironment = "wms-transfer-environment", TransferSource = "wms-transfer-source";
    internal const string TransferRequest = "wms-transfer-request";
    internal const string UomProfile = "uom-profile";
    internal const string CurrencyPolicy = "currency-policy";
    internal const string ConfigurationRule = "plm-configuration-rule";
    internal const string EngineeringIteration = "plm-engineering-iteration";
    internal const string EngineeringBaseline = "plm-engineering-baseline";
    internal const string RequirementSet = "plm-requirement-set";
    internal const string EngineeringRequirement = "plm-engineering-requirement";
    internal const string EngineeringRevision = "plm-engineering-revision";
    internal const string ReturnCorrection = "wms-return-correction";
    internal const string ControlledDocument = "plm-controlled-document", QualitySpecification = "quality-specification", ReturnQuality = "quality-return-inspection";
    internal const string FileContent = "file-content";
    internal const string EngineeringManufacturing = "plm-engineering-manufacturing", EngineeringOutputRelations = "plm-engineering-output-relations";
    internal const string EngineeringBom = "plm-engineering-bom";
    internal const string EngineeringRouting = "plm-engineering-routing";
    internal const string EngineeringProduct = "plm-engineering-product", PhysicalSite = "space-site";
    internal const string Packaging = "wms-packaging", Sample = "wms-sample-stock";
    internal const string Mapping = "Main.Operations.Owner.v1";
    private readonly CP6Context db;
    private readonly IHttpContextAccessor http;
    private readonly Func<CancellationToken,Task<Guid>> currentActor;
    internal Task<Guid> CurrentSubjectAsync(CancellationToken ct)=>currentActor(ct);
    private readonly Func<AuthorizationCatalogSnapshotV1> catalog;
    private readonly IMesCompletionSessionsV1? completionSessions;
    public OperationsOwnerV1(CP6Context db,IHttpContextAccessor http,Func<CancellationToken,Task<Guid>> currentActor)
        :this(db,http,currentActor,AuthorizationCatalogV1.Capture) { }
    internal OperationsOwnerV1(CP6Context db,IHttpContextAccessor http,Func<CancellationToken,Task<Guid>> currentActor,
        Func<AuthorizationCatalogSnapshotV1> catalog, IMesCompletionSessionsV1? completionSessions = null)
    {this.db=db;this.http=http;this.currentActor=currentActor;this.catalog=catalog;this.completionSessions=completionSessions;}
    internal bool Owns(CP6Context context)=>ReferenceEquals(db,context);
    internal static T Freeze<T>(T input)=>JsonSerializer.Deserialize<T>(JsonSerializer.SerializeToUtf8Bytes(input))!;
    internal sealed record PartnerWriteGrant(Guid? CatalogRevision, bool CanReadProfile);
    internal sealed record Authority(string Resource,string Action,UserPermissionContext Actor,FieldPermissionSourceV1 Source,
        FieldPermissionDecisionV1 Fields,int Scope,string OrganizationVersion, PartnerWriteGrant? PartnerWrite = null);

    private static bool IsPartnerWrite(string resource, string action)
        => resource == BusinessPartner && action is "add" or "edit";

    // 角色版本覆盖角色动作、字段和范围。菜单动作本身的撤销再恢复由独立的目录版本识别。
    private Task<Guid?> PartnerCatalogRevisionAsync(CancellationToken ct) =>
        db.Database.SqlQuery<Guid?>($"""
            SELECT revision AS "Value" FROM cp6_authentication_v1.identity_admission_revisions
            WHERE tenant_id={db.CurrentTenantId} AND object_key='permission-catalog'
            """).SingleOrDefaultAsync(ct);

    internal async Task<Authority> AuthorityAsync(string resource,string action,CancellationToken ct)
    {
        var subject=await currentActor(ct);return await AuthorityCoreAsync(resource,action,subject,false,ct);
    }
    internal async Task RequireCurrentFinanceReviewerAsync(string action, Guid subject, CancellationToken ct)
        => await AuthorityCoreAsync(FinCost, action, subject, true, ct);

    internal void RequireOriginalFinanceActor()
    {
        if (http.HttpContext?.User.HasClaim(claim => claim.Type == "impersonator_id") == true)
            throw new OrderPriceCorrectionException("FINANCE_ORIGINAL_ACTOR_REQUIRED", 403);
    }
    // Stored Owner decisions supply the subject; this path cannot execute a user command.
    internal Task<Authority> AssociationReceiptAuthorityAsync(string resource,string action,Guid actor,CancellationToken ct)
        => action=="query" || resource==ToolInstance && action=="engineering-link" || resource==ToolSpecification && action=="instance-associate"
            ? AuthorityCoreAsync(resource,action,actor,true,ct) : throw new OrderPriceCorrectionException("ACTION_FORBIDDEN",403);
    // Only immutable policy/qualification records supply this subject, never a command caller.
    internal Task<Authority> ToolMaintenanceReceiptAuthorityAsync(string resource,string action,Guid actor,CancellationToken ct)
        => action=="query" || resource==ToolInstance && action=="maintenance-policy" || resource==PhysicalSite && action=="tool-maintenance-assess"
            ? AuthorityCoreAsync(resource,action,actor,true,ct) : throw new OrderPriceCorrectionException("ACTION_FORBIDDEN",403);
    internal Task<Authority> ToolActualReceiptAuthorityAsync(string resource,string action,Guid actor,CancellationToken ct)
        => action=="query" || resource==ToolInstance && action is "actual-policy" or "actual-recognize"
            ? AuthorityCoreAsync(resource,action,actor,true,ct) : throw new OrderPriceCorrectionException("ACTION_FORBIDDEN",403);
    internal Task<Authority> ToolDispositionPolicyAuthorityAsync(string resource,string action,Guid actor,CancellationToken ct)
        => action=="query" || resource==ToolInstance && action=="dispose-policy"
            ? AuthorityCoreAsync(resource,action,actor,true,ct) : throw new OrderPriceCorrectionException("ACTION_FORBIDDEN",403);
    // Only the immutable actual Owner submission supplies actor; no public actor override.
    internal Task<Authority> ToolApprovalIntakeAuthorityAsync(string resource,string action,Guid actor,CancellationToken ct)
        => action=="query" || resource==ToolInstance && action=="dispose-submit"
            ? AuthorityCoreAsync(resource,action,actor,true,ct) : throw new OrderPriceCorrectionException("ACTION_FORBIDDEN",403);
    internal Task<Authority> ToolWithdrawalAuthorityAsync(string resource,string action,Guid actor,CancellationToken ct)
        => action=="query" || resource==ToolInstance && action=="dispose-withdraw"
            ? AuthorityCoreAsync(resource,action,actor,true,ct) : throw new OrderPriceCorrectionException("ACTION_FORBIDDEN",403);
    // Actor is read from an immutable document policy/submission or a native task assignment.
    internal Task<Authority> DocumentReviewAuthorityAsync(string resource,string action,Guid actor,CancellationToken ct)
        => action=="query" || resource==ControlledDocument && action is "review-policy" or "review-submit" or "review-decide" or "review-withdraw" or "review-apply"
            ? AuthorityCoreAsync(resource,action,actor,true,ct) : throw new OrderPriceCorrectionException("ACTION_FORBIDDEN",403);
    // Actor comes only from this Owner's immutable policy or qualification record.
    internal Task<Authority> OutputRelationsAuthorityAsync(string action,Guid actor,CancellationToken ct)
        => action is "review-policy" or "qualify" ? AuthorityCoreAsync(EngineeringOutputRelations,action,actor,true,ct)
            : throw new OrderPriceCorrectionException("ACTION_FORBIDDEN",403);
    internal Task<Authority> QualityPolicyAuthorityAsync(Guid actor,CancellationToken ct)
        =>AuthorityCoreAsync(QualitySpecification,"review-policy",actor,true,ct);
    internal Task<Authority> IpqcSubmissionAuthorityAsync(Guid actor, CancellationToken ct)
        => AuthorityCoreAsync(Quality, "ipqc.propose", actor, true, ct);
    internal Task<Authority> LocationRuleReviewAuthorityAsync(string resource,string action,Guid actor,CancellationToken ct)
        => action=="query" || resource==LocationRule && action is "review-policy" or "review-submit" or "review-decide" or "review-withdraw"
            ? AuthorityCoreAsync(resource,action,actor,true,ct) : throw new OrderPriceCorrectionException("ACTION_FORBIDDEN",403);
    internal Task<Authority> RequirementSetReviewAuthorityAsync(string resource,string action,Guid actor,CancellationToken ct)
        => action=="query" || resource==RequirementSet && action is "review-policy" or "review-submit" or "review-decide" or "review-withdraw"
            ? AuthorityCoreAsync(resource,action,actor,true,ct) : throw new OrderPriceCorrectionException("ACTION_FORBIDDEN",403);
    internal Task<Authority> IterationReviewAuthorityAsync(string resource,string action,Guid actor,CancellationToken ct)
        => action=="query" || resource==EngineeringIteration && action is "review-policy" or "review-submit" or "review-decide" or "review-withdraw" or "review-apply" or "review-issue-verify"
            ? AuthorityCoreAsync(resource,action,actor,true,ct) : throw new OrderPriceCorrectionException("ACTION_FORBIDDEN",403);
    internal Task<Authority> RequirementPolicyAuthorityAsync(Guid actor,CancellationToken ct)
        =>AuthorityCoreAsync(EngineeringRequirement,"review-policy",actor,true,ct);
    internal Task<Authority> InventoryIdentityDecisionAuthorityAsync(string resource, string action, Guid actor, CancellationToken ct)
        => (resource == InventoryIdentity && action == "approve" || resource is Product or EngineeringProduct && action == "confirm-inventory")
            ? AuthorityCoreAsync(resource, action, actor, true, ct) : throw new OrderPriceCorrectionException("ACTION_FORBIDDEN", 403);
    internal Task<Authority> TransferApprovalAuthorityAsync(Guid actor, CancellationToken ct)
        => AuthorityCoreAsync(TransferRequest, "approve", actor, true, ct);
    internal Task<Authority> TransferIssuerAuthorityAsync(Guid actor, CancellationToken ct)
        => AuthorityCoreAsync(TransferRequest, "managed-issue", actor, true, ct);
    internal async Task<OperationsAccessV1> ManagedTransferApproverReadAsync(Guid actor, CancellationToken ct)
    {
        // 只从已保存的批准取主体。关联库存也必须用该主体查询，不能回落到当前分配人。
        var request = await AuthorityCoreAsync(TransferRequest, "query", actor, true, ct);
        return new OperationsAccessV1(db, this, request, storedSubjectSource: ReadStock);

        Task<Authority> ReadStock(string resource, string action, CancellationToken token) =>
            resource == Stock && action == "query"
                ? AuthorityCoreAsync(Stock, "query", actor, true, token)
                : throw new OrderPriceCorrectionException("ACTION_FORBIDDEN", 403);
    }
    private async Task<Authority> AuthorityCoreAsync(string resource,string action,Guid subject,bool storedDecision,CancellationToken ct,
        CP6Context? organizationContext=null)
    {
        var definition=catalog();
        if(!definition.IsSealed || !definition.Scopes.TryGetValue(resource,out var scope))throw new CurrentPermissionUnavailableException();
        var partnerWrite = IsPartnerWrite(resource, action);
        var catalogRevision = partnerWrite ? await PartnerCatalogRevisionAsync(ct) : null;
        var reader=new CurrentFieldPermissionSourceReaderV1(db,http,()=>definition);
        var source=storedDecision?await reader.ReadTrustedSubjectAsync(resource,subject,ct):await reader.ReadAsync(resource,ct);
        var expected=resource == Plm.ReleaseUsePolicy.Resource ? Plm.ReleaseUsePolicy.Fields : resource == Plm.EngineeringDeviationRules.Resource ? Plm.EngineeringDeviationRules.Fields : CP6.Core.Services.Wms.ReturnDispositionOwnersV2.ContainsResource(resource)?Array.Empty<string>():resource==LocationRule?CP6.Core.Services.Wms.LocationRuleValuesV1.Fields:resource==EngineeringIteration?new[]{"Inputs","Metadata","Tasks"}:resource==RequirementSet?new[]{"Members","Scope"}:resource==EngineeringRequirement?new[]{"Definition","Source"}:resource==QualitySpecification?new[]{"Metadata","Requirements"}:resource==ControlledDocument?new[]{"Content","Metadata"}:resource==FileContent?new[]{"Content","FileName"}:resource==BusinessPartner?BusinessPartnerWorkspaceV1.PermissionFields.Select(f=>f.Name).ToArray():resource==ToolInstance?new[]{"CustomerCd","CustomerName","MadeCost","ProductCd","ProductName","Remarks"}:resource==Sample?new[]{"CustomerCd","CustomerName","LentTo","ProductCd","ProductName","Remarks"}:resource==Packaging?new[]{"CarrierCd","Remarks","TrackingNo"}:resource==Routing?new[]{"CustomerCd","ProductCdPrefix","Remarks","RuleName"}:resource==Warehouse?new[]{"AddressText","ManagerCd","Remarks","WarehouseName"}:resource==Location?new[]{"Barcode","LocationName"}:resource==ReportCenter?new[]{"OperatorCd","OwnerCd","Remark"}:resource==Kitting?new[]{"ComponentName","ExecutedTxnNos","KitName","OperatorCd","Remarks"}:resource==Vmi?new[]{"BillingAmount","CustomerName","DailyStorageRate","Remarks"}:resource==Slotting?new[]{"ApproverCd","RecommendationsJson","Remarks"}:resource==CrossDock?new[]{"CustomerCd","OperatorCd","Remarks","SupplierCd"}:resource==LotTrace?new[]{"CustomerName","OperatorCd","Remark","SupplierName"}:resource==MaterialShortage?new[]{"Remark"}:resource is Outbound or Inbound or Receipt or Stock or SheetPricePreflightV1.Resource?new[]{"UnitPrice"}:
            resource is ReturnCorrection or ReturnQuality or EngineeringBaseline or EngineeringOutputRelations or EngineeringManufacturing or EngineeringBom or EngineeringRouting or ToolSpecification or PlateMold or ConfigurationRule or EngineeringRevision or EngineeringProduct or PhysicalSite or CurrencyPolicy or UomProfile or InventoryIdentity or TransferEnvironment or TransferSource or TransferRequest or Product or Mes or Production or MesDashboard or Defect or StockQc or InboundQc or Quality or Machine or Oee or Planning or Achievement or WorkCenter or FinCost?Array.Empty<string>():
            resource==StockDwell?new[]{"Amount","CustomerName"}:resource==ProcessCostRate?new[]{"LaborRate","OverheadRate"}:resource==WmsDashboard?new[]{"Amount"}:resource==Rma?new[]{"CustomerName","OperatorCd","Remarks","ReturnReason"}:
            resource==Replenish?new[]{"OperatorCd","Remarks"}:resource==Mobile?new[]{"AssignedTo","ExceptionDescription","Instruction","Remarks"}:new[]{"Amount","UnitPrice"};
        var registered=source.Fields.Order(StringComparer.Ordinal).ToArray();
        // 原伙伴调用方可继续使用既有身份字段目录。财务读取动作要求完整财务字段目录。
        var legacyPartnerCatalog=resource==BusinessPartner &&
            (action!=CP6.Core.Services.Fin.BusinessPartnerFinanceReferenceReader.ReadAction && registered.SequenceEqual(new[]{"BpName"}) ||
             registered.SequenceEqual(CP6.Core.Services.Fin.BusinessPartnerFinanceReferenceReader.Fields.Select(f=>f.Name).Order(StringComparer.Ordinal)));
        if(!registered.SequenceEqual(expected) && !legacyPartnerCatalog)throw new CurrentPermissionUnavailableException();
        if(source.SubjectId!=subject)throw new OrderPriceCorrectionException("REAUTH_REQUIRED",401);
        var actor=await PostgreSqlPermissionReader.ReadAsync(db,subject,ct);
        if(string.IsNullOrWhiteSpace(actor.UserName) || !actor.RoleIds.Order().SequenceEqual(source.Roles.Select(r=>r.RoleId).Order()))
            throw new CurrentPermissionUnavailableException();
        var menu=PermissionMenu(resource);
        var actions=await (from a in db.Sys_MenuActions.AsNoTracking() join m in db.Sys_Menus.AsNoTracking() on a.MenuId equals m.MenuId
            where m.Enable && m.MenuKey==menu select a.ActionCode).ToArrayAsync(ct);
        bool Can(string key) => actor.ActionKeys.Contains(menu + ":" + key) && actions.Contains(key, StringComparer.Ordinal);
        var partnerExport = resource == BusinessPartner && action == "export";
        var partnerProfile = resource == BusinessPartner && action == BusinessPartnerProfileQuery;
        // 写入和档案回读使用同一组字段、角色、菜单动作与范围。每个决定点均从当前原件重新求值。
        bool CanReadProfile() => Can("query") && Can(BusinessPartnerProfileQuery);
        if (!Can(action) || (partnerProfile || partnerExport) && !CanReadProfile())
            throw new OrderPriceCorrectionException("ACTION_FORBIDDEN",403);
        var type=actor.DataScopes.GetValueOrDefault(resource,scope.Default);
        if(!scope.Supports.Contains(type) || type is <1 or >5 || type is 2 or 3 && actor.DeptId==null)
            throw new OrderPriceCorrectionException("OWNER_SCOPE_MAPPING_UNAVAILABLE",503);
        var uses = partnerExport
            ? new[] { FieldPermissionUseV1.Read, FieldPermissionUseV1.Write, FieldPermissionUseV1.Export }
            : new[] { FieldPermissionUseV1.Read, FieldPermissionUseV1.Write };
        var mappings = source.Fields.SelectMany(f => uses
            .Where(use => use != FieldPermissionUseV1.Export || BusinessPartnerWorkspaceV1.ExportPermissionFields.Contains(f))
            .Select(use => new FieldPermissionMappingV1(f, use,
                use == FieldPermissionUseV1.Export ? "/api/main/v1/bp/export#" + f : "/operations/" + resource + "/" + f, true, [])))
            .Concat(partnerExport ? [new("BpName", FieldPermissionUseV1.Export, "/api/business-partners/export-csv#bpName", true, [])] : []);
        var constraints=source.Fields.SelectMany(f=>uses.Select(use=>new FieldPermissionConstraintsV1(f,use,
            FieldPermissionCheckV1.Allowed,FieldPermissionCheckV1.Allowed,FieldPermissionCheckV1.Allowed,
            FieldPermissionCheckV1.NotApplicable,FieldPermissionCheckV1.NotApplicable,FieldPermissionCheckV1.Allowed,FieldPermissionCheckV1.Allowed)));
        var decision=source.Evaluate(source.Versions(Mapping),Mapping,mappings,constraints);
        if(!decision.IsAvailable)throw new CurrentPermissionUnavailableException();
        return new(resource,action,actor,source,decision,type,await StandaloneDepartmentScopeV1.Version(organizationContext??db,ct),
            partnerWrite ? new PartnerWriteGrant(catalogRevision, CanReadProfile()) : null);
    }

    internal Task<T> ExecuteAsync<T>(string resource,string action,bool write,
        Func<OperationsAccessV1,CancellationToken,Task<T>> body,CancellationToken ct=default, OperationsDelegationV1? delegation=null,
        Func<CancellationToken,Task<string>>? actionAtFence=null,bool readOnlyAuthorityFence=false,
        Func<Guid,CancellationToken,Task<string>>? scopedActionAtFence=null,
        bool partnerExportSnapshot=false, bool retrySerialization=true, bool serializableFinanceWrite=false,
        bool serializablePurchaseReceipt=false, bool resourceFactSnapshot=false,
        Func<CancellationToken, Task<MesCompletionSessionV1>>? resourceFactSession=null, bool stockQualitySnapshot=false,
        bool confirmReportAbort=false, bool managedTransfer=false) =>
        ExecuteCoreAsync(resource, action, write, body, ct, delegation, actionAtFence, readOnlyAuthorityFence,
            scopedActionAtFence, partnerExportSnapshot, retrySerialization, serializableFinanceWrite, serializablePurchaseReceipt,
            resourceFactSnapshot, resourceFactSession, stockQualitySnapshot, confirmReportAbort, managedTransfer: managedTransfer);

    private async Task<T> ExecuteCoreAsync<T>(string resource,string action,bool write,
        Func<OperationsAccessV1,CancellationToken,Task<T>> body,CancellationToken ct=default, OperationsDelegationV1? delegation=null,
        Func<CancellationToken,Task<string>>? actionAtFence=null,bool readOnlyAuthorityFence=false,
        Func<Guid,CancellationToken,Task<string>>? scopedActionAtFence=null,
        bool partnerExportSnapshot=false, bool retrySerialization=true, bool serializableFinanceWrite=false,
        bool serializablePurchaseReceipt=false, bool resourceFactSnapshot=false,
        Func<CancellationToken, Task<MesCompletionSessionV1>>? resourceFactSession=null, bool stockQualitySnapshot=false,
        bool confirmReportAbort=false, FormalQuoteOwnerV1.PartnerValidation? quotePartner=null, bool managedTransfer=false)
    {
        // 旧重试递归只传既有参数，在分派之前拒绝非法的事实入口组合。
        if (managedTransfer && (resource is not (TransferRequest or Stock) || action != "query" || !write || delegation != null
                || resource == Stock && retrySerialization)
            || stockQualitySnapshot && (resource != Stock || action != "query" || write || delegation != null)
            || (resourceFactSnapshot && resource != Machine)
            || (resourceFactSession is not null && (!resourceFactSnapshot || !write || delegation is not null)))
            throw new OrderPriceCorrectionException("AUTHORITY_FENCE_UNAVAILABLE", 503);

        var quantityWriter=write && (resource is Rma or ReturnCorrection or Stock || CP6.Core.Services.Wms.ReturnDispositionOwnersV2.ContainsResource(resource));
        if (retrySerialization && quantityWriter)
            return await CP6.Core.Services.Wms.StockKernel.StockProfileExecutorV1.RetryPosting(
                () => ExecuteAsync(resource,action,write,body,ct,delegation,actionAtFence,readOnlyAuthorityFence,
                    scopedActionAtFence,partnerExportSnapshot,retrySerialization:false),ct);
        if (retrySerialization && resource is EngineeringBom or EngineeringOutputRelations or EngineeringRevision or EngineeringBaseline)
            return await CP6.Core.Services.Plm.EngineeringIterationService.RetrySerialization(
                () => ExecuteAsync(resource, action, write, body, ct, delegation, actionAtFence, readOnlyAuthorityFence,
                    scopedActionAtFence, partnerExportSnapshot, retrySerialization: false), ct);
        using var linked=CancellationTokenSource.CreateLinkedTokenSource(ct,http.HttpContext?.RequestAborted??CancellationToken.None);ct=linked.Token;
        if((resource is not (FormalQuoteOwnerV1.Resource or SheetPricePreflightV1.Resource or ReturnCorrection or ReturnQuality or LocationRule or EngineeringBaseline or EngineeringIteration or RequirementSet or EngineeringRequirement or QualitySpecification or ControlledDocument or FileContent or EngineeringOutputRelations or EngineeringManufacturing or EngineeringBom or EngineeringRouting or BusinessPartner or ToolInstance or ToolSpecification or PlateMold or ConfigurationRule or EngineeringRevision or EngineeringProduct or PhysicalSite or CurrencyPolicy or UomProfile or InventoryIdentity or TransferEnvironment or TransferSource or TransferRequest or Product or Mes or Outbound or Production or Inbound or Receipt or Stock or StockTake or WmsDashboard or MesDashboard or Defect or StockQc or InboundQc or Quality or Machine or Oee or Planning or Achievement or Rma or Replenish or Mobile or WorkCenter or ProcessCostRate or FinCost or StockDwell or Expiry or MaterialShortage or LotTrace or CrossDock or Slotting or Vmi or Kitting or ReportCenter or Warehouse or Location or Routing or Packaging or Sample) && !CP6.Core.Services.Wms.ReturnDispositionOwnersV2.ContainsResource(resource)) || !db.Database.IsNpgsql() || db.Database.CurrentTransaction!=null
            || System.Transactions.Transaction.Current!=null || db.ChangeTracker.HasChanges()
            || partnerExportSnapshot && (resource != BusinessPartner || action != "export" || write)
            || serializableFinanceWrite && (resource != FinCost || !write)
            || serializablePurchaseReceipt && resource != Receipt
            || readOnlyAuthorityFence && (write || delegation!=null || actionAtFence!=null || scopedActionAtFence!=null)
            || db.ChangeTracker.Entries().Any(e=>IsBusiness(e.Entity.GetType().Name))
            || resource==FinCost && db.ChangeTracker.Entries().Any(e=>e.Entity is CP6.Entity.DomainModels.Fin.CostSheet
                or CP6.Entity.DomainModels.Fin.CostSheetLine or CP6.Entity.DomainModels.Fin.FinSequence)
            || resource is PlateMold or ToolSpecification && db.ChangeTracker.Entries<CP6.Entity.DomainModels.Erp.PlateMold>().Any()
            || resource==BusinessPartner && db.ChangeTracker.Entries<CP6.Entity.DomainModels.Erp.BusinessPartner>().Any()
            || resource==Product && db.ChangeTracker.Entries<CP6.Entity.DomainModels.Erp.ProductMaster>().Any()
            || resource==Routing && db.ChangeTracker.Entries().Any(e=>e.Entity is CP6.Entity.DomainModels.Wms.OutboundRoutingRule)
            || resource is Warehouse or Location or LocationRule && db.ChangeTracker.Entries().Any(e=>e.Entity is CP6.Entity.DomainModels.Wms.Warehouse or CP6.Entity.DomainModels.Wms.Location))
            throw new OrderPriceCorrectionException("AUTHORITY_FENCE_UNAVAILABLE",503);
        var original=db.ChangeTracker.Entries().Select(e=>e.Entity).ToHashSet(ReferenceEqualityComparer.Instance);
        var retained=quantityWriter || serializablePurchaseReceipt ? db.ChangeTracker.Entries().ToDictionary(e=>e.Entity,e=>e.CurrentValues.Clone(),
            ReferenceEqualityComparer.Instance) : null;
        IDbContextTransaction? tx=null;var committing=false;
        Npgsql.PostgresException? partnerCommitRejection = null;
        try
        {
            // 正式伙伴导出在一个 PostgreSQL 快照中完成授权、筛选和读取。
            tx=await db.Database.BeginTransactionAsync(partnerExportSnapshot || serializableFinanceWrite || serializablePurchaseReceipt || resourceFactSnapshot || stockQualitySnapshot
                ? IsolationLevel.Serializable : IsolationLevel.ReadCommitted,ct);
            if (resource == SheetPricePreflightV1.Resource) SheetPriceSourceFenceV1.Enable(db);
            var bpScopeGate = resource == BusinessPartner && await BpUseScopeGate.IsCutoverAsync(db, ct);
            // 只预取未切换的固定动作。原键恢复、动态动作和委托仍在原有围栏内选取动作。
            var prefetch = write && !bpScopeGate && IsPartnerWrite(resource, action) &&
                actionAtFence is null && scopedActionAtFence is null && delegation is null
                ? await AuthorityAsync(resource, action, ct) : null;
            if (bpScopeGate)
                await BpUseScopeGate.HoldIamAsync(db, ct);
            else if(readOnlyAuthorityFence) await HoldReadAuthorityFenceAsync(db,ct);
            else await AuthenticationCompletionGateV1.AcquireAsync(db,ct);
            if (prefetch is not null && await BpUseScopeGate.IsCutoverAsync(db, ct))
                throw new OrderPriceCorrectionException("TECHNICAL_RETRY", 503);
            if (!bpScopeGate && quotePartner == null) await LockGraph(write,ct,resource);
            if (resource == EngineeringBaseline)
                await CP6.Core.Services.Plm.EngineeringBaselineSourceFenceV1.Begin(db, ct);
            if(delegation!=null && (!write || !ReferenceEquals(delegation.Context,db)
                || delegation.Tenant!=db.CurrentTenantId || !AllowsDelegation(resource,action,delegation)))
                throw new OrderPriceCorrectionException("DELEGATION_FORBIDDEN",403);
            // Original-result lookup occurs only after the same native authority/business fences.
            // Only the assembly-internal caller selects query for an existing immutable operation.
            var selectedAction=actionAtFence==null?action:await actionAtFence(ct);
            var session = resourceFactSession == null ? null : await resourceFactSession(ct);
            if (session != null) await RequireResourceFactSessionAsync(session, ct);
            var subject = session?.Subject ?? await currentActor(ct);
            if(scopedActionAtFence!=null)selectedAction=await scopedActionAtFence(subject,ct);
            var authority=await AuthorityCoreAsync(delegation?.Resource??resource,delegation?.Action??selectedAction,subject,session != null,ct);
            // 预取只能使旧意图失效。业务体和审计使用锁内重新认证后的权限，提交前仍走完整终检。
            if (prefetch is not null) RequireUnchangedAuthority(prefetch, authority);
            var access=new OperationsAccessV1(db,this,authority,storedSubjectSource:session == null ? null :
                (related, operation, t) => AuthorityCoreAsync(related, operation, subject, true, t))
            {
                HoldsWriteFence = write,
                // 专门会话分支不使用类型，也没有整批有效期核对。不提供登记处，误用时明确拒绝。
                KindWindow = session == null ? new() : null
            };
            if (write && resource == Stock && delegation == null)
                StockRoots.Add(tx, new(access, db.CurrentTenantId, tx.GetDbTransaction()));
            if(delegation!=null)
            {
                if(authority.Source.SubjectId!=delegation.Subject || authority.Source.SourcePermissionVersion!=delegation.PermissionVersion)
                    throw new OrderPriceCorrectionException("AUTHORITY_CHANGED",403);
                await access.RequireDelegationParent(delegation,ct);
                access.AtCommit(t=>access.RequireDelegationParent(delegation,t));
            }
            if (write && http.HttpContext is { } request)
                request.Items[AuditEvidenceV1.PermissionVersionItem] = authority.Source.SourcePermissionVersion;
            var result=await body(access,ct);
            if (session == null)
                await ValidateRootAuthorityAndKindWindowAsync(access,authority.Source.SubjectId,ct);
            else
            {
                await access.ValidateFinalAsync(ct);
                foreach (var initial in access.FinalAuthorities)
                    RequireUnchangedAuthority(initial, await AuthorityCoreAsync(initial.Resource, initial.Action, subject, true, ct));
                await RequireResourceFactSessionAsync(session, ct);
            }
            // 报价参加者及当前授权终检都可能等待。最后一次整体期限判断必须在这些等待之后。
            if (quotePartner != null) await quotePartner.Validate(subject, ct);
            // 专业事实的有效期必须覆盖最后一次授权等待。
            if (access.IpqcFinalCheck is { } check) await check(ct);
            // 续证写入与报价消费一样，最后一次权限等待之后才判定全部期限。
            if (resource == BusinessPartner && access.MappingRenewalFinalCheck is { } renewal) await renewal(ct);
            if (access.TransferFinalCheck is { } transferCheck) await transferCheck(ct);
            ct.ThrowIfCancellationRequested();
            committing = true;
            if (write && resource == BusinessPartner && tx.GetDbTransaction() is Npgsql.NpgsqlTransaction native)
                await CommitPartnerAsync(tx, native, rejected => partnerCommitRejection = rejected, ct);
            else
                await tx.CommitAsync(ct);
            return result;
        }
        catch(Exception error)
        {
            Exception? rollback=null;
            if(tx!=null)try{await tx.RollbackAsync(CancellationToken.None);}catch(Exception failure){rollback=failure;}
            // 仅固定报表选择此协议。只有事务边界知道是否已发出提交及回滚是否成功。
            if (confirmReportAbort && resource == ReportCenter && tx != null && !committing && rollback == null &&
                (error is not OrderPriceCorrectionException || error is OrderPriceCorrectionException
                    { Status: 503, Message: "AUTHORITY_FENCE_UNAVAILABLE" or "TECHNICAL_RETRY" }) &&
                error.GetBaseException() is Npgsql.PostgresException { SqlState: "40001" or "40P01" })
                throw new CP6.Core.Services.Wms.StockKernel.StockProfileExecutorV1.PostingConflict(error);
            if ((rollback==null || committing) &&
                (CP6.Core.Services.Wms.StockKernel.StockProfileExecutorV1.ConfirmedPostingAbort(tx,error) ||
                (serializablePurchaseReceipt || managedTransfer || resource == Replenish && action == "generate" && actionAtFence != null) && write && tx!=null &&
                 error.GetBaseException() is Npgsql.PostgresException { SqlState: "40001" or "40P01" }))
            {
                if (retained!=null)
                    foreach(var saved in retained)
                    {
                        var entry=db.Entry(saved.Key);
                        entry.CurrentValues.SetValues(saved.Value);
                        entry.OriginalValues.SetValues(saved.Value);
                        entry.State=EntityState.Unchanged;
                    }
                throw new CP6.Core.Services.Wms.StockKernel.StockProfileExecutorV1.PostingConflict(error);
            }
            if (write && (committing || rollback != null))
            {
                Exception cause = rollback == null ? error : new AggregateException(error, rollback);
                if (resource == BusinessPartner && committing)
                    cause = new PartnerCommitFailure(cause, ReferenceEquals(error, partnerCommitRejection));
                throw new OrderPriceCorrectionException("OPERATIONS_OUTCOME_UNKNOWN", 503, cause);
            }
            // 正式命令在取根之后才选动作。按实际写事务及底层错误判断，保留明确的业务拒绝。
            if (resource == BusinessPartner && rollback is null && !committing &&
                IsPartnerTransient(error, write && tx is not null))
                throw new OrderPriceCorrectionException("TECHNICAL_RETRY", 503, error);
            if(IsExpectedOwnerFailure(error,ct))throw;
            throw new OrderPriceCorrectionException("AUTHORITY_FENCE_UNAVAILABLE",503,error);
        }
        finally
        {
            foreach(var entry in db.ChangeTracker.Entries().ToArray())if(!original.Contains(entry.Entity))entry.State=EntityState.Detached;
            if(tx!=null)await tx.DisposeAsync();
        }
    }

    internal sealed class PartnerCommitFailure(Exception cause, bool rejectedByDriver)
        : Exception("伙伴事务提交未正常完成。", cause)
    {
        internal bool SerializationRejected { get; } = rejectedByDriver;
    }

    // 保留 EF 的提交拦截、抑制和错误通知。原事务仍由外层 finally 释放并清除连接上的当前事务。
    private async Task CommitPartnerAsync(IDbContextTransaction tx, Npgsql.NpgsqlTransaction native,
        Action<Npgsql.PostgresException> recordRejection, CancellationToken ct)
    {
        var connection = db.GetService<IRelationalConnection>();
        var logger = db.GetService<IDiagnosticsLogger<DbLoggerCategory.Database.Transaction>>();
        var started = DateTimeOffset.UtcNow;
        var timestamp = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            var intercept = await logger.TransactionCommittingAsync(connection, native, tx.TransactionId, started, ct);
            if (!intercept.IsSuppressed)
            {
                if (!ReferenceEquals(connection.CurrentTransaction, tx) ||
                    !ReferenceEquals(tx.GetDbTransaction(), native) || !ReferenceEquals(native.Connection, connection.DbConnection))
                    throw new InvalidOperationException("伙伴事务在提交前已切换。");
                // 只有此调用直接抛出的服务端拒绝才能登记。回调即使转交另一笔提交的任务也不在此范围内。
                try { await native.CommitAsync(ct); }
                catch (Npgsql.PostgresException rejection) when (rejection.SqlState == Npgsql.PostgresErrorCodes.SerializationFailure)
                {
                    recordRejection(rejection);
                    throw;
                }
            }
            await logger.TransactionCommittedAsync(connection, native, tx.TransactionId, started,
                System.Diagnostics.Stopwatch.GetElapsedTime(timestamp), ct);
        }
        catch (Exception error)
        {
            await logger.TransactionErrorAsync(connection, native, tx.TransactionId, "Commit", error, started,
                System.Diagnostics.Stopwatch.GetElapsedTime(timestamp), ct);
            throw;
        }
    }

    private static bool IsPartnerTransient(Exception error, bool rolledBackWrite)
    {
        if (error is OrderPriceCorrectionException ownerError &&
            (!rolledBackWrite || ownerError is not { Status: 503, Message: "AUTHORITY_FENCE_UNAVAILABLE" }))
            return false;
        return error.GetBaseException() switch
        {
            TimeoutException or OperationCanceledException => true,
            Npgsql.PostgresException { SqlState: "55P03" or "57014" } => true,
            Npgsql.PostgresException { SqlState: "40001" or "40P01" } => rolledBackWrite,
            _ => false
        };
    }

    internal static string PermissionMenu(string resource) => resource switch
    {
        "order" => "erp-order",
        Product => "erp-product",
        UomProfile => "erp-uom-profile",
        CurrencyPolicy => "erp-currency-policy",
        _ => resource
    };
    // 每个事务只让路一次；已持有共享锁的事务再等写入会互相等待。
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<System.Data.Common.DbTransaction, object>
        ReadAuthorityHolders = new();
    private static readonly TimeSpan ReadAuthorityYieldLimit = TimeSpan.FromSeconds(3);

    internal static async Task HoldReadAuthorityFenceAsync(CP6Context context, CancellationToken ct)
    {
        if (context.Database.CurrentTransaction is null) throw new CurrentPermissionUnavailableException();
        var transaction = context.Database.CurrentTransaction.GetDbTransaction();
        var held = ReadAuthorityHolders.TryGetValue(transaction, out _);
        if (!held && transaction.IsolationLevel == IsolationLevel.ReadCommitted)
            await YieldToWaitingAuthorityWriterAsync(context, ct);
        if (!await context.Database.SqlQueryRaw<bool>("""
            SELECT singleton AS "Value" FROM cp6_platform_admin_guard_v1.root WHERE singleton FOR SHARE
            """).SingleOrDefaultAsync(ct))
            throw new CurrentPermissionUnavailableException();
        ReadAuthorityHolders.AddOrUpdate(transaction, transaction);
    }

    /// <summary>
    /// PostgreSQL 允许新的 FOR SHARE 越过正在等待的写入；读取持续不断时，写入（含停用用户、撤权）会一直等到超时。
    /// 等待中的写入持有根记录的元组排他锁，因此新读取先等它离开，再取共享锁。
    /// 等待有上限，只影响先后顺序；读写互斥仍由根记录行锁保证。
    /// </summary>
    private static async Task YieldToWaitingAuthorityWriterAsync(CP6Context context, CancellationToken ct)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (clock.Elapsed < ReadAuthorityYieldLimit && await context.Database.SqlQueryRaw<bool>("""
            SELECT EXISTS(SELECT FROM pg_catalog.pg_locks l
              WHERE l.locktype='tuple' AND l.mode='ExclusiveLock'
                AND l.relation='cp6_platform_admin_guard_v1.root'::pg_catalog.regclass
                AND l.database=(SELECT d.oid FROM pg_catalog.pg_database d WHERE d.datname=pg_catalog.current_database())) AS "Value"
            """).SingleAsync(ct))
            await Task.Delay(Random.Shared.Next(5, 16), ct);
    }

    internal async Task<OperationsAccessV1> ReadActFileAccessAsync(Guid subject, string action, CancellationToken ct)
    {
        if (action is not ("query" or "edit" or "delete"))
            throw new OrderPriceCorrectionException("ACTION_FORBIDDEN", 403);
        var source = await AuthorityCoreAsync(FileContent, action, subject, true, ct);
        return new OperationsAccessV1(db, this, source, storedSubjectSource: ReadParentAsync);

        Task<Authority> ReadParentAsync(string resource, string action, CancellationToken token) =>
            resource is (EngineeringRevision or EngineeringProduct) && action == "query"
                ? AuthorityCoreAsync(resource, action, subject, true, token)
                : throw new OrderPriceCorrectionException("ACTION_FORBIDDEN", 403);
    }

    internal async Task ValidateFinalAuthorityAsync(OperationsAccessV1 access,Guid subject,CancellationToken ct,
        CP6Context? organizationContext=null)
    {
        await access.ValidateFinalAsync(ct);
        foreach(var initial in access.FinalAuthorities)
        {
            var current=await currentActor(ct);
            var final=await AuthorityCoreAsync(initial.Resource,initial.Action,current,false,ct,organizationContext);
            RequireUnchangedAuthority(initial,final);
        }
        if(await currentActor(ct)!=subject)throw new OrderPriceCorrectionException("REAUTH_REQUIRED",401);
    }
    private static void RequireUnchangedAuthority(Authority initial,Authority final)
    {
        if(final.Source.SubjectId!=initial.Source.SubjectId || final.Source.SourcePermissionVersion!=initial.Source.SourcePermissionVersion
            || final.Source.RegistryVersion!=initial.Source.RegistryVersion || final.Scope!=initial.Scope
            || final.OrganizationVersion!=initial.OrganizationVersion || final.Source.TenantExpiresAt<=DateTime.Now
            || final.PartnerWrite != initial.PartnerWrite)
            throw new OrderPriceCorrectionException("AUTHORITY_CHANGED",403);
    }
    internal static bool IsExpectedOwnerFailure(Exception error,CancellationToken ct)
        => error is OrderPriceCorrectionException or DbUpdateConcurrencyException
            || error is OperationCanceledException && ct.IsCancellationRequested
            || error is InvalidOperationException and not CurrentPermissionUnavailableException;
    private static readonly string[] BusinessTables=["Order","OrderDetail","OrderProcess","OrderMaterial","OrderProcessNote",
        "WorkOrder","WorkOrderProcess","WorkOrderMaterial","OutboundOrder","OutboundOrderDetail","Stock","StockTransaction",
        "WmsSequence","MesSequence","ShippingPackage","MaterialShortage","ProductionResult",
        "InboundOrder","InboundOrderDetail","InboundReceipt","InboundReceiptDetail","StockTake","StockTakeDetail","DefectRecord","QualityInspection","QualityInspectionItem","QcInspection","QcInspectionItem","Machine","MachineDowntime","OeeDaily"];
    private static bool AllowsDelegation(string resource,string action,OperationsDelegationV1 ticket)
        => action=="add" && (ticket.Resource=="order" && ticket.Action=="add" && resource is Mes or Outbound
            || ticket.Resource==Mes && ticket.Action=="issue" && resource==Outbound)
        || ticket.Resource==Production && ticket.Action=="complete" && ticket.CompletionResultId!=null
            && (resource==Receipt && action=="post" || resource==Production && action=="backflush");
    private static bool IsBusiness(string name)=>BusinessTables.Contains(name) || name is "PlateMoldStock" or "RmaHeader" or "RmaDetail" or "ReplenishOrder" or "MobileTask" or "MobileTaskEvent" or "MobileTaskScanLog" or "TaskCommandReceipt" or "WorkCenter" or "ProcessCostRate" or "CrossDockOrder" or "SlottingPlan" or "VmiBilling" or "KitMaster" or "KitMasterComponent" or "KitOrder" or "SampleStock";
    internal Task LockAuditMachineGraphAsync(CancellationToken ct) => LockGraph(false, ct, Machine);
    internal Task LockEngineeringQuoteGraphAsync(CancellationToken ct) => LockGraph(false, ct, EngineeringProduct);

    private async Task LockGraph(bool write,CancellationToken ct,string? resource=null)
    {
        // Legacy soft references and stock writers do not yet share one row-lock protocol.
        // Bounded table fences include raw SQL writers; never perform external I/O inside this transaction.
        await db.Database.ExecuteSqlRawAsync("SET LOCAL lock_timeout = '10s'",ct);
        var (business,masters)=GraphTableNames(db,resource,write);
        await db.Database.ExecuteSqlRawAsync("LOCK TABLE "+string.Join(",",business)
            +(write?" IN SHARE ROW EXCLUSIVE MODE":" IN SHARE MODE"),ct);
        await db.Database.ExecuteSqlRawAsync("LOCK TABLE "+string.Join(",",masters)
            +(write && resource is Warehouse or Location?" IN SHARE ROW EXCLUSIVE MODE":" IN SHARE MODE"),ct);
    }

    internal static (string[] Business,string[] Masters) GraphTableNames(CP6Context db,string? resource,bool write=false)
    {
        string Name(string name)
        {
            var entity=db.Model.GetEntityTypes().Single(e=>e.ClrType.Name==name);
            return db.GetService<ISqlGenerationHelper>().DelimitIdentifier(entity.GetTableName()!,entity.GetSchema()??"public");
        }
        string[] additional=resource switch { ToolInstance or PhysicalSite=>["PlateMoldStock","BusinessPartner","PlateMold"],ToolSpecification=>["PlateMold","PlateMoldStock","BusinessPartner"],PlateMold=>["PlateMold"],Sample=>["SampleStock"],Kitting=>["KitMaster","KitMasterComponent","KitOrder"],Vmi=>["VmiBilling"],Slotting=>["SlottingPlan"],CrossDock=>["CrossDockOrder"],StockDwell or BusinessPartner or SheetPricePreflightV1.Resource=>["BusinessPartner"],
            FinCost when write=>["WorkCenter","ProcessCostRate","CostSheet","CostSheetLine","FinSequence"],
            WorkCenter or ProcessCostRate or FinCost=>["WorkCenter","ProcessCostRate"],Rma=>["RmaHeader","RmaDetail"],Replenish=>["ReplenishOrder"],Mobile=>["MobileTask","MobileTaskEvent","MobileTaskScanLog","TaskCommandReceipt"],_=>[] };
        string[] Names(IEnumerable<string> entities)=>entities.Select(Name).Distinct().Order(StringComparer.Ordinal).ToArray();
        string[] priceMasters = resource == SheetPricePreflightV1.Resource ? ["MasterStaff"] : [];
        return (Names(BusinessTables.Concat(additional)),
            Names(["WmsRoleScope","Location","Warehouse","OutboundRoutingRule","ProductProcess","ProductMaterial","ProductMaster","MasterGenericCode","DefectCategory","InspectionTemplate", ..priceMasters]));
    }
}
