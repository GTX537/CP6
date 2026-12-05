using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Sys;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Integration;

internal sealed partial class OperationsAccessV1
{
    internal Guid? EstimateDepartmentId => authority.Actor.DeptId;

    internal Task<bool> HasEstimateDraftScope(CancellationToken ct) =>
        authority.Scope is 1 or 5 ? Task.FromResult(true) : EstimateDepartmentsInScope().AnyAsync(ct);

    internal Task<bool> CanAccessEstimateDraft(Guid creator, Guid? departmentId, CancellationToken ct)
    {
        if (authority.Scope == 1) return Task.FromResult(creator == ActorId);
        if (authority.Scope == 5) return Task.FromResult(true);
        if (departmentId is null) return Task.FromResult(false);
        return EstimateDepartmentsInScope().AnyAsync(d => d.Id == departmentId, ct);
    }

    private IQueryable<Sys_Dept> EstimateDepartmentsInScope()
    {
        var allowed = PostgreSqlOrganizationV1.Healthy(db);
        var department = authority.Actor.DeptId;
        var custom = authority.Actor.CustomDeptIds.GetValueOrDefault(authority.Resource, []).ToArray();
        return authority.Scope switch
        {
            2 => allowed.Where(d => d.Id == department),
            3 => allowed.Where(d => allowed.Any(root => root.Id == department && d.Path.StartsWith(root.Path))),
            4 => allowed.Where(d => custom.Contains(d.Id)),
            _ => allowed.Where(_ => false)
        };
    }
}
