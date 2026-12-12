using CP6.Core.Services.Erp;

namespace CP6.Core.Services.Integration;

public sealed partial class OperationsOwnerV1
{
    internal MesCompletionSessionV1 CaptureResourceFactSession(Guid actor)
        => (completionSessions ?? throw new OrderPriceCorrectionException("RESOURCE_ACTOR_UNAVAILABLE", 503))
            .Capture(actor, db.CurrentTenantId);

    private Task RequireResourceFactSessionAsync(MesCompletionSessionV1 session, CancellationToken ct)
        => (completionSessions ?? throw new OrderPriceCorrectionException("RESOURCE_ACTOR_UNAVAILABLE", 503))
            .RequireCurrentAsync(session, db.CurrentTenantId, ct);
}
