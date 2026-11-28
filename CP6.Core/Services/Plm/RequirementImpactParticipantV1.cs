using CP6.Core.EFDbContext;

namespace CP6.Core.Services.Plm;

public sealed record RequirementUseV1(RequirementProfessionalRefV1 Consumer,EngineeringSourceRefV1 Adopted,string Use);
public sealed record RequirementHandoffV1(Guid OperationId,string Action,EngineeringSourceRefV1 Candidate,
    RequirementUseV1 Adoption,RequirementSuccessorChangeV1[] Changes,string Reason);
public sealed record RequirementHandoffReceiptV1(Guid OperationId,RequirementUseV1 Adoption,
    EngineeringSourceRefV1 Candidate,RequirementProfessionalRefV1 Original,string State);
public sealed record RequirementHandoffViewV1(RequirementHandoffV1 Intent,RequirementHandoffReceiptV1? Receipt);
public sealed record RequirementImpactDispatchV1(Guid OperationId,string Action,EngineeringSourceRefV1 Candidate,
    Guid Actor,string Reason,RequirementHandoffV1[] Intents);

// 消费者在本地事务内保持真实采用范围并登记待处理交接。跨服务投递在事务外进行。
public interface IRequirementImpactParticipantV1
{
    string Owner {get;}
    Task<RequirementUseV1[]> CurrentAsync(CP6Context transaction,Guid actor,EngineeringSourceRefV1 candidate,CancellationToken ct);
    Task EnlistAsync(CP6Context transaction,Guid actor,RequirementHandoffV1 intent,CancellationToken ct);
    // 即使尚未接收，也要核对当前主体对这条历史采用链的披露权限。
    Task<RequirementHandoffReceiptV1?> ReadAsync(CP6Context transaction,Guid actor,RequirementHandoffV1 intent,CancellationToken ct);
}
