using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Schema;
using CP6.Core.Persistence;
using CP6.Core.Services.Sys;
using CP6.Space.Application;
using CP6.Space.Contracts;
using CP6.Space.Domain;
using Microsoft.EntityFrameworkCore;

namespace CP6.Space.Infrastructure;

public interface ISpaceS5Authority
{
    Task<ISpaceS5Session> OpenAsync(SpaceContext space, SpacePrincipal principal, CancellationToken ct);
}

public interface ISpaceS5Session : IAsyncDisposable
{
    Task<SpaceS5Permission> ReadAsync(SpaceQueryScope space, Guid site, SpaceAccessAction action, CancellationToken ct);
    Task ValidateAsync(CancellationToken ct);
}

public sealed record SpaceS5Role(int Id, string Version);
public sealed record SpaceS5Access(string Name, int Access, bool Allowed);
public sealed record SpaceS5Permission(Guid EnvironmentId, Guid TenantId, Guid ActorId, string Resource,
    string Policy, string Registry, string Source, string Projection, string Fence, DateTime ValidUntilUtc,
    SpaceS5Role[] Roles, SpaceS5Access[] Fields);

public enum SpaceS5Status { DENY, UNAVAILABLE, STALE, ALLOW_READ }

public sealed class SpaceS5Read
{
    internal SpaceS5Read(SpaceS5Status status) => Status = status;
    internal SpaceS5Read(Guid id, Guid site, SpaceQueryScope scope, SpaceAccessAction action,
        SpaceS5Access[] fields, DateTime until)
    {
        Status = SpaceS5Status.ALLOW_READ;
        BindingId = id;
        SiteId = site;
        Scope = scope;
        Action = action;
        Fields = Array.AsReadOnly(fields.ToArray());
        ValidUntilUtc = until;
    }

    public SpaceS5Status Status { get; }
    public Guid BindingId { get; }
    public Guid SiteId { get; }
    public SpaceAccessAction Action { get; }
    public bool CanWrite => false;
    public DateTime ValidUntilUtc { get; }
    public IReadOnlyList<SpaceS5Access> Fields { get; } = [];
    internal SpaceQueryScope? Scope { get; }

    // 仅针对本次读的行判断路径。派生用途不得使用被掩码的原值，导出不能借普通读。
    internal bool Allows(SpaceResource row, string path, SpaceS5Use use)
    {
        if (Scope is null || row.SiteId != SiteId || !Enum.IsDefined(use) ||
            (use == SpaceS5Use.Export) != (Action == SpaceAccessAction.Export)) return false;
        var field = SpaceS5FieldMap.Fields(Scope.ResourceType).SingleOrDefault(f => f.Paths.Contains(path));
        if (field is null) return false;
        var matched = SpaceAccessScopeMatcher.Evaluate(Scope, Action, row);
        return matched.Allowed && Scope.Clauses.Where(c => matched.MatchedGrantIds.Contains(c.GrantId))
            .SelectMany(c => c.FieldRules).Any(r => r.ResourceType == row.ResourceType && r.FieldName == field.Name &&
                (r.MaskingRule == SpaceFieldMaskingRule.None || use == SpaceS5Use.Read && r.MaskingRule != SpaceFieldMaskingRule.Redact));
    }
}

public sealed class SpaceS5AuthorizationBindingService(SpaceContext db, ISpaceExecutionContext execution,
    ISpaceClock clock, SpaceAccessEvaluator evaluator, ISpaceS5Authority authority)
{
    private sealed record Root(string Kind, Guid Id, long Revision);
    private sealed record Published(Guid Site, Guid Version);
    internal sealed record Target(Guid Id, Guid Site, SpaceResourceType Type, SpaceAccessAction Action,
        Guid? PublishedVersion = null);
    private sealed record ContractPin(string ContractId, string Version, string SchemaSha256);
    private sealed record NativeReference(ContractPin Contract, string CanonicalReferenceBase64, string RawSha256, int ByteLength);
    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;

    public Task<SpaceS5Read> CaptureAsync(Guid site, SpaceResourceType type, SpaceAccessAction action,
        CancellationToken ct = default) => RunAsync([new(Guid.NewGuid(), site, type, action)], false, ct);

    public Task<SpaceS5Read> RecheckAsync(Guid bindingId, Guid site, SpaceResourceType type, SpaceAccessAction action,
        CancellationToken ct = default) => RunAsync([new(bindingId, site, type, action)], true, ct);

    internal async Task<SpaceS5Status> RecheckPortalAsync(Target[] targets, CancellationToken ct)
    {
        if (targets.Any(t => t.Action != SpaceAccessAction.Read || t.PublishedVersion is null))
            return SpaceS5Status.DENY;
        var result = await RunAsync(targets, true, ct);
        // 会话和事务的异步释放也可能跨过整组中最早的期限。
        return result.Status == SpaceS5Status.ALLOW_READ && UtcNow() >= result.ValidUntilUtc
            ? SpaceS5Status.STALE : result.Status;
    }

    public async Task<bool> AllowsAsync(Guid bindingId, SpaceResource row, string path, SpaceS5Use use,
        CancellationToken ct = default)
    {
        if (row.TenantId != execution.TenantId || !Enum.IsDefined(use)) return false;
        var action = use == SpaceS5Use.Export ? SpaceAccessAction.Export : SpaceAccessAction.Read;
        var current = await RecheckAsync(bindingId, row.SiteId, row.ResourceType, action, ct);
        return current.Allows(row, path, use) && UtcNow() < current.ValidUntilUtc;
    }

    private async Task<SpaceS5Read> RunAsync(Target[] targets, bool recheck, CancellationToken ct)
    {
        if (!execution.IsExternal || execution.TenantId == Guid.Empty || execution.ActorId == Guid.Empty ||
            execution.OrganizationContextId is not Guid org || org == Guid.Empty || execution.TenantId != db.CurrentTenantId ||
            targets.Length == 0 || targets.Any(t => t.Id == Guid.Empty || t.Site == Guid.Empty ||
                !Enum.IsDefined(t.Type) || !Enum.IsDefined(t.Action)))
            return new(SpaceS5Status.DENY);
        if (!db.Database.IsNpgsql() || db.Database.CurrentTransaction != null || System.Transactions.Transaction.Current != null)
            return new(SpaceS5Status.UNAVAILABLE);

        var principal = new SpacePrincipal(execution.TenantId, execution.ActorId, true, org);
        for (var attempt = 0; ; attempt++)
        {
            Guid? committingId = null;
            try
            {
                await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
                await using var session = await authority.OpenAsync(db, principal, ct);
                // 一次响应只开一个会话、锁一次组织全集，直至全部站点和资源通过。
                var roots = await db.Database.SqlQuery<Root>($"""
                    SELECT kind AS "Kind",id AS "Id",revision AS "Revision"
                    FROM cp6_space_s5_v1.hold({principal.TenantId},{org})
                    """).ToListAsync(ct);
                var revisions = roots.ToDictionary(r => (r.Kind, r.Id), r => r.Revision);
                SpaceS5Read? result = null;
                foreach (var target in targets)
                {
                    var read = await ObserveAsync(session, principal, org, revisions, target, recheck, ct);
                    if (read.Status != SpaceS5Status.ALLOW_READ) return read;
                    if (result is null || read.ValidUntilUtc < result.ValidUntilUtc) result = read;
                }
                if (targets[0].PublishedVersion.HasValue && !await PublishedAsync(principal.TenantId, targets, ct))
                    return new(SpaceS5Status.STALE);
                await session.ValidateAsync(ct);
                if (UtcNow() >= result!.ValidUntilUtc) return new(SpaceS5Status.STALE);
                // 复用命中后，未知提交只能恢复实际命中的原件号。
                committingId = result.BindingId;
                await tx.CommitAsync(ct);
                return UtcNow() < result.ValidUntilUtc ? result : new(SpaceS5Status.STALE);
            }
            catch (Exception error) when (attempt < 2 && DatabaseFailureClassifier.Classify(error).CanRetryTransaction)
            {
                // 已确认整笔回滚。重开事务，保留同一内部原件号。
            }
            catch (IamAdministrationExceptionV1 error) when (error.Status == 401)
            {
                throw new SpaceProblemException(SpaceErrorCodes.AuthenticationRequired, 401, "请重新登录。");
            }
            catch (Exception error) when (error is DbException or TimeoutException or IOException or
                ScopeAuthorizationExceptionV1 or CurrentPermissionUnavailableException or JsonException)
            {
                // 提交回包丢失只能按原号查已提交记录，并重新通过当前读门。
                if (committingId is null || recheck) return new(SpaceS5Status.UNAVAILABLE);
                targets[0] = targets[0] with { Id = committingId.Value };
                recheck = true;
            }
        }
    }

    private async Task<bool> PublishedAsync(Guid tenant, Target[] targets, CancellationToken ct)
    {
        var sites = targets.Select(t => t.Site).Distinct().ToArray();
        var rows = await db.Database.SqlQuery<Published>($"""
            SELECT site_id AS "Site",version_id AS "Version" FROM cp6_space_s5_v1.hold_published({tenant},{sites})
            """).ToListAsync(ct);
        var published = rows.ToLookup(r => r.Site, r => r.Version);
        return rows.Count == sites.Length &&
            targets.All(t => published[t.Site].Count() == 1 && published[t.Site].Single() == t.PublishedVersion);
    }

    private async Task<SpaceS5Read> ObserveAsync(ISpaceS5Session session, SpacePrincipal principal, Guid org,
        Dictionary<(string Kind, Guid Id), long> revisions, Target target, bool recheck, CancellationToken ct)
    {
        var tenant = principal.TenantId;
        var actor = principal.UserId;
        var (id, site, type, action, _) = target;
        SpaceAccessEvaluator.Sources? sources = null;
        var now = UtcNow();
        var scope = await evaluator.ReadScopeAsync(principal, type, new(org), rows => sources = rows, ct);
        if (!scope.Allowed || sources is null || !scope.Clauses.Any(c => Eligible(c, site, type, action)))
            return new(SpaceS5Status.DENY);

        var grantIds = sources.Grants.Select(g => g.Id).ToHashSet();
        if (!revisions.ContainsKey(("organization", org)) ||
            grantIds.Any(g => !revisions.ContainsKey(("grant", g))) ||
            sources.Policies.Keys.Any(p => !revisions.ContainsKey(("policy", p))) ||
            scope.Clauses.Count != grantIds.Count || !grantIds.SetEquals(scope.Clauses.Select(c => c.GrantId)))
            return new(SpaceS5Status.UNAVAILABLE);

        var permission = await session.ReadAsync(scope, site, action, ct);
        if (!Valid(permission, principal, type, now)) return new(SpaceS5Status.UNAVAILABLE);
        var allowed = permission.Fields.Where(f => f.Allowed && f.Access < 3).Select(f => f.Name)
            .ToHashSet(StringComparer.Ordinal);
        var visible = scope.Clauses.Where(c => Eligible(c, site, type, action))
            .Select(c => c with { FieldRules = c.FieldRules.Where(r =>
                r.ResourceType == type && allowed.Contains(r.FieldName)).ToArray() })
            .Where(c => c.FieldRules.Count != 0).ToArray();
        if (visible.Length == 0) return new(SpaceS5Status.DENY);

        var nextStart = await db.ExternalGrants.AsNoTracking()
            .Where(g => g.OrganizationId == org && g.Status == SpaceExternalGrantStatus.Active && g.ValidFromUtc > now)
            .MinAsync(g => (DateTime?)g.ValidFromUtc, ct);
        var until = sources.Grants.Select(g => g.ValidToUtc).Append(sources.Membership.ValidToUtc)
            .Append(nextStart).Append(permission.ValidUntilUtc).Min()!.Value;
        var membership = sources.Membership.Id;
        var resource = type.ToString();
        var purpose = action.ToString();
        string Build(Guid number, DateTime at) =>
            Original(number, scope, sources, revisions, site, purpose, permission, at, until);
        if (!recheck)
        {
            // 仅将生成的编号和首次观察时点固定为占位值。摘要定位候选，不能替代全文核对。
            var digest = SHA256.HashData(Encoding.UTF8.GetBytes(Build(Guid.Empty, DateTime.UnixEpoch)));
            var original = Build(id, now);
            var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_space_s5_v1.bindings
                    (tenant_id,binding_id,actor_id,organization_id,membership_id,site_id,resource,purpose,
                     content_digest,valid_until,original)
                VALUES ({tenant},{id},{actor},{org},{membership},{site},{resource},{purpose},{digest},{until},{original})
                ON CONFLICT (tenant_id,content_digest) DO NOTHING
                """, ct);
            if (inserted == 0)
            {
                id = await db.Database.SqlQuery<Guid>($"""
                    SELECT binding_id AS "Value" FROM cp6_space_s5_v1.bindings
                    WHERE tenant_id={tenant} AND content_digest={digest}
                    """).SingleOrDefaultAsync(ct);
                if (id == Guid.Empty) return new(SpaceS5Status.UNAVAILABLE);
                recheck = true;
            }
            else if (inserted != 1) return new(SpaceS5Status.UNAVAILABLE);
        }
        if (recheck)
        {
            var prior = await db.Database.SqlQuery<string>($"""
                SELECT original AS "Value" FROM cp6_space_s5_v1.bindings WHERE tenant_id={tenant}
                 AND binding_id={id} AND actor_id={actor} AND organization_id={org} AND membership_id={membership}
                 AND site_id={site} AND resource={resource} AND purpose={purpose}
                 AND recorded_xact IS DISTINCT FROM pg_current_xact_id_if_assigned()
                """).SingleOrDefaultAsync(ct);
            if (prior is null) return new(SpaceS5Status.DENY);
            using var document = JsonDocument.Parse(prior);
            if (!document.RootElement.TryGetProperty("observedAtUtc", out var observed) ||
                observed.ValueKind != JsonValueKind.String || !observed.TryGetDateTime(out var at) ||
                at.Kind != DateTimeKind.Utc || at > now) return new(SpaceS5Status.STALE);
            if (prior != Build(id, at)) return new(SpaceS5Status.STALE);
        }
        return new(id, site, scope with { Clauses = visible }, action, permission.Fields, until);
    }

    private static bool Eligible(SpaceGrantClause c, Guid site, SpaceResourceType type, SpaceAccessAction action) =>
        c.SiteId == site && c.FieldPolicyId.HasValue && c.FieldPolicyVersion > 0 &&
        (action == SpaceAccessAction.Read || c.CanExport && c.FieldPolicyCanExport) &&
        c.FieldRules.Any(r => r.ResourceType == type);

    private static bool Valid(SpaceS5Permission p, SpacePrincipal principal, SpaceResourceType type, DateTime now) =>
        p.EnvironmentId != Guid.Empty && p.TenantId == principal.TenantId && p.ActorId == principal.UserId &&
        p.Resource == SpaceS5FieldMap.Resource(type) && p.Policy == "MainStoredFieldMinThenMaterializeV1" &&
        new[] { p.Registry, p.Source, p.Projection, p.Fence }.All(v => v is { Length: 64 } && v.All(char.IsAsciiHexDigit)) &&
        p.ValidUntilUtc.Kind == DateTimeKind.Utc && p.ValidUntilUtc > now &&
        p.Roles.Length > 0 && p.Roles.Select(r => r.Id).Distinct().Count() == p.Roles.Length &&
        p.Roles.All(r => Guid.TryParse(r.Version, out var version) && version != Guid.Empty) &&
        p.Fields.Select(f => f.Name).SequenceEqual(SpaceS5FieldMap.Fields(type).Select(f => f.Name)) &&
        p.Fields.All(f => f.Access is >= 1 and <= 3 && !(f.Access == 3 && f.Allowed));

    private static string Original(Guid bindingId, SpaceQueryScope scope, SpaceAccessEvaluator.Sources sources,
        Dictionary<(string Kind, Guid Id), long> revisions, Guid site, string purpose,
        SpaceS5Permission permission, DateTime observedAtUtc, DateTime validUntilUtc)
    {
        var org = sources.Organization;
        var member = sources.Membership;
        var clauses = scope.Clauses.ToDictionary(c => c.GrantId);
        var ordered = sources.Grants.OrderBy(g => g.Id).ToArray();
        var grants = ordered.Select(g =>
        {
            var policy = g.FieldPolicyId is Guid key ? sources.Policies[key] : null;
            return new
            {
                grantId = g.Id, grantVersion = Seq(g.GrantVersion), grantRowVersion = Rv(g.RowVersion),
                g.FieldPolicyId, fieldPolicyVersion = Seq(policy?.PolicyVersion ?? 0),
                fieldPolicyRowVersion = policy is null ? null : Rv(policy.RowVersion)
            };
        }).ToArray();
        var grantClauses = ordered.Select(g =>
        {
            var c = clauses[g.Id];
            return new
            {
                c.GrantId, c.SiteId, resourceType = scope.ResourceType.ToString(),
                rowScopeRef = Reference("Space.GrantScope", new
                {
                    c.GrantId, version = Seq(revisions[("grant", c.GrantId)]),
                    c.FloorLogicalIds, c.ZoneLogicalIds, c.OwnerIds, c.Objects
                }),
                fieldPolicyRef = c.FieldPolicyId is Guid p ? Reference("Space.FieldPolicy", new
                {
                    id = p, version = Seq(c.FieldPolicyVersion), rowVersion = Rv(sources.Policies[p].RowVersion),
                    revision = Seq(revisions[("policy", p)]), c.FieldPolicyCanExport, c.FieldRules
                }) : null,
                c.CanExport, g.ValidFromUtc, g.ValidToUtc, version = Seq(c.GrantVersion)
            };
        }).ToArray();
        return JsonSerializer.Serialize(new
        {
            schema = "SPACE-S5-AUTHORIZATION/1", scope = new { permission.EnvironmentId, scope.TenantId },
            actorId = scope.PrincipalId, scope.OrganizationId, siteId = site, purpose,
            s5ProviderPin = Pin<SpaceS5Permission>("Main.IAM.SpaceCurrentAuthority"),
            s5PolicyRef = Reference("Main.IAM.FieldPolicy", new { permission.Policy }),
            s5FieldRegistryRef = Reference("Main.IAM.FieldRegistry", new
            {
                permission.Resource, permission.Registry, mappingVersion = SpaceS5FieldMap.Version,
                mappingSha256 = SpaceS5FieldMap.Digest
            }),
            s5CurrentAuthorityVector = new[] { Reference("Main.IAM.SpaceCurrentAuthority", permission) },
            spaceVersions = new
            {
                organization = new { org.Id, securityStamp = Seq(org.SecurityStamp), rowVersion = Rv(org.RowVersion) },
                membership = new { member.Id, securityStamp = Seq(member.SecurityStamp), rowVersion = Rv(member.RowVersion) },
                grants,
                grantSetMembershipRef = Reference("Space.GrantSetMembership", new
                {
                    bindingId, scope.TenantId, scope.OrganizationId, membershipId = member.Id, member.UserId,
                    revision = Seq(revisions[("organization", org.Id)]), grantIds = ordered.Select(g => g.Id).ToArray()
                }),
                scope.AuthorizationVersion
            },
            grantClauses, observedAtUtc, validUntilUtc, externalWriteAllowed = false
        }, Json);
    }

    private DateTime UtcNow() => clock.UtcNow is { Kind: DateTimeKind.Utc } now
        ? now : throw new CurrentPermissionUnavailableException();
    private static string Seq(long value) => value >= 0 ? value.ToString(CultureInfo.InvariantCulture)
        : throw new CurrentPermissionUnavailableException();
    private static string Rv(byte[] value) => value is { Length: 8 } ? Convert.ToBase64String(value)
        : throw new CurrentPermissionUnavailableException();
    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static class Schema<T>
    {
        internal static readonly string Digest = Hash(JsonSerializer.SerializeToUtf8Bytes(Json.GetJsonSchemaAsNode(typeof(T))));
    }

    private static ContractPin Pin<T>(string contract) => new(contract, "1", Schema<T>.Digest);
    private static NativeReference Reference<T>(string contract, T data)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(data, Json);
        return new(Pin<T>(contract), Convert.ToBase64String(bytes), Hash(bytes), bytes.Length);
    }
}
