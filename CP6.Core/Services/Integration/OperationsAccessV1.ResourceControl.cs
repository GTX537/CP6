using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Integration;

internal sealed partial class OperationsAccessV1
{
    internal string RequireResourceAdmissionCaller(CP6Context context)
    {
        if (!ReferenceEquals(db, context) || !db.Database.IsNpgsql() || db.Database.CurrentTransaction is null ||
            !HoldsWriteFence || authority.Source.TenantId != db.CurrentTenantId || authority.Source.SubjectId != ActorId)
            throw new OrderPriceCorrectionException("RESOURCE_ADMISSION_OWNER_REQUIRED", 403);
        return (authority.Resource, authority.Action) switch
        {
            (OperationsOwnerV1.Planning, "arrange" or "reschedule") => "SCHED",
            (OperationsOwnerV1.Mes, "start" or "release") => "EXEC",
            _ => throw new OrderPriceCorrectionException("RESOURCE_ADMISSION_OWNER_REQUIRED", 403)
        };
    }

    internal string RequireResourceAdmissionReader(CP6Context context)
    {
        if (!ReferenceEquals(db, context) || !db.Database.IsNpgsql() || db.Database.CurrentTransaction is null ||
            authority.Source.TenantId != db.CurrentTenantId || authority.Action != "query")
            throw new OrderPriceCorrectionException("RESOURCE_NOT_FOUND", 404);
        return authority.Resource switch
        {
            OperationsOwnerV1.Planning => "SCHED",
            OperationsOwnerV1.Mes => "EXEC",
            _ => throw new OrderPriceCorrectionException("RESOURCE_NOT_FOUND", 404)
        };
    }
}
