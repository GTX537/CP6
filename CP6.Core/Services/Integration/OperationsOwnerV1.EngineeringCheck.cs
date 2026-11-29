using CP6.Core.Services.Erp;

namespace CP6.Core.Services.Integration;

public sealed partial class OperationsOwnerV1
{
    // 主体与动作取自不可变工程检查原件，只允许原检查写入及来源查询。
    internal Task<Authority> CheckAuthorAuthorityAsync(string resource, string action, Guid actor, CancellationToken ct)
        => action == "query" || resource == EngineeringRevision && action == "edit"
            ? AuthorityCoreAsync(resource, action, actor, true, ct) : throw new OrderPriceCorrectionException("ACTION_FORBIDDEN", 403);
}
