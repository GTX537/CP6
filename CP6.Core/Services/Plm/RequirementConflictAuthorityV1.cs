using CP6.Core.EFDbContext;

namespace CP6.Core.Services.Plm;

public sealed record RequirementProfessionalRefV1(string Owner,string Id,string Version,string Digest);
public sealed record RequirementConflictCaseV1(Guid EnvironmentId,Guid TenantId,Guid SetId,string Scope,string ConflictId,
    string Route,EngineeringSourceRefV1 Left,EngineeringSourceRefV1 Right,EngineeringSourceRefV1 LeftSource,
    EngineeringSourceRefV1 RightSource);
public sealed record RequirementConflictOutcomeV1(RequirementProfessionalRefV1 Reference,RequirementConflictCaseV1 Case,
    string Disposition,string? Activity);

// 专业 Owner 核对当前主体对原件的权限，并在传入的 PostgreSQL 事务内保持决定及适用范围。
public interface IRequirementConflictAuthorityV1
{
    Task<RequirementConflictOutcomeV1?> ReadAsync(CP6Context transaction,Guid actor,
        RequirementProfessionalRefV1 reference, CancellationToken ct);
}
