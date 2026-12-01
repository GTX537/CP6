using CP6.Core.Services.Plm;
using CP6.Entity.DomainModels.Plm;

namespace CP6.Core.Services.Integration;

public sealed partial class OperationsOwnerV1
{
    // 仅从 REL 的已持久政策取得原主体，按当前动作、字段及范围复核该原件。
    internal async Task RequireReleasePolicyAuthority(ReleaseUseSnapshot snapshot, CancellationToken ct)
    {
        if (snapshot.PolicyActor is not Guid actor || snapshot.PolicyOperation == null || snapshot.Policy == null)
            throw ReleaseUsePolicy.Fail("REL_POLICY_INCOMPLETE");
        if (snapshot.Signer is Guid signer)
        {
            var signing = await AuthorityCoreAsync(ReleaseUsePolicy.Resource,"decide",signer,true,ct);
            ReleaseUseAuthorizationService.Require(signing,snapshot.Applicant,true);
        }
        foreach (var action in new[] { "policy", "meter" })
        {
            var a = await AuthorityCoreAsync(ReleaseUsePolicy.Resource,action,actor,true,ct);
            ReleaseUseAuthorizationService.Require(a,snapshot.Applicant,true);
        }
    }
}
