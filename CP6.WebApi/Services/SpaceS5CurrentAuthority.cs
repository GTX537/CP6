using System.Security.Claims;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Sys;
using CP6.Space.Application;
using CP6.Space.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace CP6.WebApi.Services;

// 只参加门户持有的原生事务。主权限投影与原行来自同一 Main 租户，不接受请求提供的版本。
internal sealed class SpaceS5CurrentAuthority(IHttpContextAccessor http, IServiceScopeFactory factory,
    Func<AuthorizationCatalogSnapshotV1>? captureCatalog = null)
    : ISpaceS5Authority
{
    public async Task<ISpaceS5Session> OpenAsync(SpaceContext space, SpacePrincipal principal, CancellationToken ct)
    {
        var scope = factory.CreateAsyncScope();
        try
        {
            var services = scope.ServiceProvider;
            var context = http.HttpContext ?? throw new CurrentPermissionUnavailableException();
            services.GetRequiredService<ITenantContext>().CurrentTenantId = space.CurrentTenantId;
            var db = services.GetRequiredService<CP6Context>();
            db.Database.SetDbConnection(space.Database.GetDbConnection(), contextOwnsConnection: false);
            await db.Database.UseTransactionAsync(space.Database.CurrentTransaction!.GetDbTransaction(), ct);
            var fence = services.GetRequiredService<ScopeAuthorizationFenceV1>();
            var lease = await fence.AcquireAsync(ct);
            var session = new Session(scope, context, principal, db, fence, lease, http, captureCatalog ?? AuthorizationCatalogV1.Capture);
            await session.CheckActorAsync(ct);
            return session;
        }
        catch
        {
            await scope.DisposeAsync();
            throw;
        }
    }

    private sealed class Session(AsyncServiceScope scope, HttpContext context, SpacePrincipal principal,
        CP6Context db, ScopeAuthorizationFenceV1 fence, ScopeAuthorizationLeaseV1 lease, IHttpContextAccessor http,
        Func<AuthorizationCatalogSnapshotV1> capture)
        : ISpaceS5Session
    {
        private DateTime expires;
        public ValueTask DisposeAsync() => scope.DisposeAsync();

        internal async Task CheckActorAsync(CancellationToken ct)
        {
            var identities = context.User.Identities.Where(i => i.IsAuthenticated).ToArray();
            if (identities.Length != 1 || http.HttpContext != context || !principal.IsExternal ||
                context.Request.Method is not ("GET" or "HEAD") ||
                !One(identities[0], "subject_type").Equals("external", StringComparison.OrdinalIgnoreCase) ||
                !Guid.TryParse(One(identities[0], "organization_context_id"), out var org) ||
                org != principal.OrganizationContextId ||
                !Guid.TryParse(One(identities[0], "tenant_id"), out var tenant) || tenant != principal.TenantId ||
                !Guid.TryParse(One(identities[0], ClaimTypes.NameIdentifier), out var user) || user != principal.UserId ||
                CurrentPermissionContext.RequireCurrentUser(db, http) != principal.UserId ||
                !long.TryParse(One(identities[0], "exp"), out var seconds) || seconds is <= 0 or > 253402300799 ||
                await IamAdministrationHttpV1.CurrentActor(context, scope.ServiceProvider, ct) != principal.UserId)
                throw new IamAdministrationExceptionV1(401, "REAUTH_REQUIRED");
            expires = DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime;
        }

        private static string One(ClaimsIdentity identity, string type) =>
            identity.FindAll(type).ToArray() is [var claim] ? claim.Value : "";

        public async Task<SpaceS5Permission> ReadAsync(SpaceQueryScope space, Guid site,
            SpaceAccessAction action, CancellationToken ct)
        {
            var type = space.ResourceType;
            var resource = SpaceS5FieldMap.Resource(type);
            var fields = SpaceS5FieldMap.Fields(type);
            var definitions = SpaceS5FieldMap.Definitions(type);
            var catalog = capture();
            if (!catalog.IsSealed || !catalog.Fields.TryGetValue(resource, out var actual) ||
                !actual.SequenceEqual(definitions) || space.PrincipalId != principal.UserId ||
                space.TenantId != db.CurrentTenantId || space.OrganizationId != principal.OrganizationContextId ||
                !space.Allowed || space.IsInternal || !Enum.IsDefined(action))
                throw new CurrentPermissionUnavailableException();

            var source = await new CurrentFieldPermissionSourceReaderV1(db, http, capture).ReadAsync(resource, ct);
            var current = await PostgreSqlPermissionReader.ReadAsync(db, principal.UserId, ct);
            var registry = AuthenticationPolicyServiceV1.Hash(new { resource, definitions });
            var projected = current.FieldPerms.GetValueOrDefault(resource) ?? [];
            var stored = source.Rows.GroupBy(r => r.Field, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Min(r => r.Access), StringComparer.Ordinal);
            if (source.TenantId != principal.TenantId || source.SubjectId != principal.UserId ||
                source.Resource != resource || source.RegistryVersion != registry || current.UserId != principal.UserId ||
                source.Roles.Count == 0 || !current.RoleIds.Order().SequenceEqual(source.Roles.Select(r => r.RoleId).Order()) ||
                projected.Count != stored.Count || stored.Any(p => projected.GetValueOrDefault(p.Key) != p.Value))
                throw new CurrentPermissionUnavailableException();

            var use = action == SpaceAccessAction.Export ? FieldPermissionUseV1.Export : FieldPermissionUseV1.Read;
            // 外部动作来自只读门户与成员条款。行匹配仍须针对同一授权逐行执行。
            var mappings = fields.SelectMany(f => f.Paths.Select(path =>
                new FieldPermissionMappingV1(f.Name, use, path, true, [])));
            const FieldPermissionCheckV1 allow = FieldPermissionCheckV1.Allowed;
            const FieldPermissionCheckV1 deny = FieldPermissionCheckV1.Denied;
            var checks = fields.Select(f =>
            {
                var eligible = space.Clauses.Any(c => c.SiteId == site && c.FieldPolicyVersion > 0 &&
                    (action == SpaceAccessAction.Read || c.CanExport && c.FieldPolicyCanExport) &&
                    c.FieldRules.Any(r => r.ResourceType == type && r.FieldName == f.Name));
                return new FieldPermissionConstraintsV1(f.Name, use, allow, eligible ? allow : deny, allow,
                    projected.GetValueOrDefault(f.Name, 1) < 3 ? allow : deny,
                    FieldPermissionCheckV1.NotApplicable, allow, eligible ? allow : deny);
            });
            var expected = new FieldPermissionVersionsV1(FieldPermissionEvaluatorV1.PolicyVersion,
                registry, SpaceS5FieldMap.Version, source.SourcePermissionVersion);
            var decision = source.Evaluate(expected, SpaceS5FieldMap.Version, mappings, checks);
            if (!decision.IsAvailable || decision.Fields.Count != fields.Count)
                throw new CurrentPermissionUnavailableException();

            var deadline = expires;
            if (source.TenantExpiresAt is { } end && end.ToUniversalTime() < deadline)
                deadline = end.ToUniversalTime();
            return new(lease.Snapshot.EnvironmentId, principal.TenantId, principal.UserId, resource,
                expected.PolicyVersion, registry, source.SourcePermissionVersion,
                AuditEvidenceV1.PermissionDecisionVersion(principal.TenantId, current),
                AuthenticationPolicyServiceV1.Hash(lease.Snapshot), deadline,
                source.Roles.Select(r => new SpaceS5Role(r.RoleId, r.Version)).ToArray(),
                fields.Select(f => new SpaceS5Access(f.Name, decision.Fields[f.Name].Access,
                    decision.Fields[f.Name].Uses[use].Allowed)).ToArray());
        }

        public async Task ValidateAsync(CancellationToken ct)
        {
            await fence.ValidateAsync(lease, ct);
            await CheckActorAsync(ct);
        }
    }
}
