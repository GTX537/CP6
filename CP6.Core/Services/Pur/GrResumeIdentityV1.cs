using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Sys;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Pur;

internal sealed record GrResumeTargetV1(Guid TenantId = default, Guid EnvironmentId = default,
    string Legal = "", Guid SubjectId = default)
{
    internal bool Valid => TenantId != Guid.Empty && EnvironmentId != Guid.Empty &&
        SubjectId != Guid.Empty && !string.IsNullOrWhiteSpace(Legal);
}

internal sealed class GrResumeOptionsV1
{
    public bool Enabled { get; set; }
    public GrResumeTargetV1[] Targets { get; set; } = [];
}

// 仅后台创建的独立作用域可绑定一次。此对象不提供 HTTP 会话，也不接受请求声明。
internal sealed class GrResumeIdentityV1 : IHttpContextAccessor
{
    private CP6Context? context;
    private GrResumeTargetV1? target;
    private Guid? receipt;

    HttpContext? IHttpContextAccessor.HttpContext
    {
        get => null;
        set => throw new InvalidOperationException("续办主体不接受请求会话");
    }

    internal void Bind(CP6Context db, GrResumeTargetV1 entry, Guid? id)
    {
        if (context != null || !entry.Valid || db.CurrentTenantId != entry.TenantId ||
            db.Database.CurrentTransaction != null || id == Guid.Empty)
            throw new CurrentPermissionUnavailableException();
        (context, target, receipt) = (db, entry, id);
    }

    internal Guid Subject(CP6Context db) =>
        ReferenceEquals(db, context) && db.Database.CurrentTransaction != null && target?.TenantId == db.CurrentTenantId
            ? target.SubjectId : throw new CurrentPermissionUnavailableException();

    internal OperationsOwnerV1? Owner(CP6Context db, Func<AuthorizationCatalogSnapshotV1> catalog) =>
        context == null ? null : new(db, this, _ => Task.FromResult(Subject(db)), catalog);

    internal async Task RequireScope(CP6Context db, Guid actor, Guid environment, CancellationToken ct)
    {
        if (Subject(db) != actor || target!.EnvironmentId != environment ||
            !await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS (
                    SELECT FROM cp6_po_v1.site_access s
                    WHERE s.tenant_id={db.CurrentTenantId} AND s.subject={actor} AND s.legal={target.Legal}
                      AND s.mode='REAL' AND s.valid_until>clock_timestamp()
                      AND ({receipt}::uuid IS NULL OR EXISTS (
                        SELECT FROM cp6_pur_gr_v1.receipts r
                        JOIN cp6_pur_gr_v1.arrivals a ON a.tenant_id=r.tenant_id AND a.id=r.arrival_id AND a.po_id=r.po_id
                        JOIN cp6_po_v1.orders o ON o.tenant_id=r.tenant_id AND o.id=r.po_id
                        WHERE r.tenant_id=s.tenant_id AND r.id={receipt} AND a.environment_id={environment}
                          AND o.legal=s.legal AND o.site=s.site AND o.mode=s.mode))
                ) AS "Value"
                """).SingleAsync(ct))
            throw new OrderPriceCorrectionException("GR_RESUME_SCOPE_DENIED", 403);
    }
}
