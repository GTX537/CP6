using static CP6.Core.Services.Wms.WmsControl;

namespace CP6.Core.Services.Wms;

// MASTER 独立签发仓库动作登记和当前条件。范围成员摘要由 MASTER 提供，不能从申请摘要推算。
internal sealed record MasterScopeReference(string TargetKey, ControlRef? DefinitionRef, string MemberDigest);
internal sealed record MasterEvaluation(string Kind);
internal sealed record MasterEligibilityRequest(string Kind, MasterScopeReference Scope, string OperationCode, MasterEvaluation Evaluation);
internal sealed record MasterEligibilityResponse(string Kind, ControlRef[] Dependencies, string[] UnknownCoverage,
    bool AdmissionGrant, bool RequiresFinalEffectRecheck);

internal sealed record MasterActionBinding(Guid Environment, Guid Tenant, string Warehouse, string Owner, string ContractVersion,
    string Source, string BusinessAction, string OperationCode, ControlRef WarehouseRef, MasterScopeReference Scope,
    ControlRef[] Dependencies)
{
    internal bool Matches(Guid environment,Guid tenant,string warehouse,ControlRef current) =>
        Environment==environment && Tenant==tenant && Warehouse==warehouse && Owner=="WMS-MASTER-01" &&
        ContractVersion=="1.1.1" && Text(Source,160) && BusinessAction==WmsFeatureFlagChangeService.ApprovalBizType &&
        Text(OperationCode,100) && OperationCode is not ("UNKNOWN" or "UNPROVEN") && WarehouseRef==current &&
        Text(Scope.TargetKey,240) && Scope.MemberDigest.Length==64 && Scope.MemberDigest.All(char.IsAsciiHexDigitLower) &&
        Dependencies is { Length:>0 and <=500 } && Dependencies.Contains(current) &&
        (Scope.DefinitionRef==null || Dependencies.Contains(Scope.DefinitionRef)) &&
        Dependencies.All(d=>d!=null && d.Owner==Owner && Text(d.Id,160) && Text(d.Version,100) &&
            d.Digest.Length==64 && d.Digest.All(char.IsAsciiHexDigitLower)) &&
        Dependencies.DistinctBy(d=>d.Id).Count()==Dependencies.Length;
}

internal sealed record MasterConditionsOriginal(Guid Environment, Guid Tenant, string Warehouse, string Owner,
    string ContractVersion, string Source, ControlRef ActionRef, MasterEligibilityRequest Request, MasterEligibilityResponse Response)
{
    internal bool Matches(MasterActionBinding action,ControlRef original) =>
        Environment==action.Environment && Tenant==action.Tenant && Warehouse==action.Warehouse && Owner==action.Owner &&
        ContractVersion==action.ContractVersion && Source==action.Source && ActionRef==original &&
        Request.Kind=="MASTER_CONDITIONS" && Request.Evaluation.Kind=="CURRENT" &&
        Request.OperationCode==action.OperationCode && Request.Scope==action.Scope &&
        Response.Kind=="CONDITIONS_SATISFIED" && !Response.AdmissionGrant && Response.RequiresFinalEffectRecheck &&
        Response.UnknownCoverage.Length==0 && Response.Dependencies.SequenceEqual(action.Dependencies);
}
