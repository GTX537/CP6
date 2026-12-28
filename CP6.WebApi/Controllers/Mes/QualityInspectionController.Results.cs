using CP6.Core.Services.Mes;
using Microsoft.AspNetCore.Mvc;

namespace CP6.WebApi.Controllers.Mes;

public partial class QualityInspectionController
{
    [HttpPost(IpqcTaskRoute + "/retest-proposals")]
    public async Task<IActionResult> IpqcPropose(Guid root, Guid task, [FromBody] IpqcProposeV1 command,
        [FromServices] IpqcOwnerV1 owner, CancellationToken ct) => Ok(await owner.ProposeAsync(root, task, command, ct));

    [HttpPost(IpqcTaskRoute + "/retest-episodes")]
    public async Task<IActionResult> IpqcActivate(Guid root, Guid task, [FromBody] IpqcActivateV1 command,
        [FromServices] IpqcOwnerV1 owner, CancellationToken ct) => Ok(await owner.ActivateAsync(root, task, command, ct));

    [HttpPost(IpqcTaskRoute + "/retest-episodes/{episode:guid}/rulings")]
    public async Task<IActionResult> IpqcRule(Guid root, Guid task, Guid episode, [FromBody] IpqcRuleV1 command,
        [FromServices] IpqcOwnerV1 owner, CancellationToken ct) => Ok(await owner.RuleAsync(root, task, episode, command, ct));

    [HttpPost(IpqcTaskRoute + "/result-sets")]
    public async Task<IActionResult> IpqcFreeze(Guid root, Guid task, [FromBody] IpqcFreezeV1 command,
        [FromServices] IpqcOwnerV1 owner, CancellationToken ct) => Ok(await owner.FreezeAsync(root, task, command, ct));
}
