using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.WmsControl;

namespace CP6.Core.Services.Wms;

public sealed partial class WmsRoleScopeService
{
    private const string ScopeOwner = "WMS-CTRL-01/role-scopes";
    private sealed record Frame(ControlRef Role, ControlGrant[] Items, ControlRef Current, IamScopeAuthorityPort.Authority? Authority);

    private Task<T> ScopeTransaction<T>(bool write, Func<UserPermissionContext, CancellationToken, Task<T>> body, CancellationToken ct) =>
        Execute(db, _administration, _session, "pub-data-scope", write ? "edit" : "query", write,
            async (actor, t) =>
            {
                await db.Database.ExecuteSqlRawAsync(write
                    ? """LOCK TABLE public."T_WmsRoleScope" IN SHARE ROW EXCLUSIVE MODE"""
                    : """LOCK TABLE public."T_WmsRoleScope" IN SHARE MODE""", t);
                await db.Database.ExecuteSqlRawAsync("""
                    LOCK TABLE public."Sys_Roles", public."T_Warehouse", public."T_Location" IN SHARE MODE
                    """, t);
                return await body(actor, t);
            }, _requestCancellation, ct);

    private async Task<Frame> ReadFrame(int role, UserPermissionContext actor, bool read, CancellationToken ct)
    {
        var source = await db.Sys_Roles.AsNoTracking().Where(x => x.Enable && x.RoleId == role)
            .Select(x => new { x.TenantId, x.RoleId, x.RoleName }).SingleOrDefaultAsync(ct) ?? throw Hidden();
        var roleRef = Reference(role.ToString(), Hash(source), source, "SYS-IAM");
        var grants = role == 1 ? [new ControlGrant("*", "")] : (await ReadAsync(role, ct))
            .Select(g => new ControlGrant(g.WarehouseCd, g.AreaCd ?? "")).OrderBy(g => g.WarehouseCd, StringComparer.Ordinal)
            .ThenBy(g => g.AreaCd, StringComparer.Ordinal).ToArray();
        var delegation = role == 1 ? null : await new IamScopeAuthorityPort(db, _administration!).ReadAuthority(actor.UserId, role, ct);
        if (read && role != 1 && delegation?.Covers(grants) != true) throw Hidden();
        if (read && delegation != null) await new IamScopeAuthorityPort(db, _administration!).FinalUseAuthority(delegation, grants, ct);
        var last = await db.Database.SqlQuery<Guid?>($"""
            SELECT operation_id AS "Value" FROM cp6_wms_ctrl_v3.scope_events
            WHERE tenant_id={db.CurrentTenantId} AND role_id={role} AND outcome='APPLIED'
                AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
            ORDER BY sequence DESC LIMIT 1
            """).SingleOrDefaultAsync(ct);
        return new(roleRef, grants, ScopeVersion(role, last, grants), delegation);
    }

    private ControlRef ScopeVersion(int role, Guid? previous, ControlGrant[] items)
    {
        var value = new { db.CurrentTenantId, role, previous, items };
        return Reference($"role/{role}", Hash(value), value);
    }

    public Task<ScopeContext> ScopeAsync(int roleId, CancellationToken ct = default) =>
        ScopeTransaction(false, async (actor, t) =>
        {
            var f = await ReadFrame(roleId, actor, true, t);
            var d = f.Authority;
            return new ScopeContext(roleId, f.Role, f.Current, f.Current.Version, f.Items, d?.Epoch ?? f.Role.Version,
                d?.Reference, d == null ? null : new
                {
                    roleRefs = new[] { f.Role }, warehouseScopes = d.Items.GroupBy(i => i.WarehouseCd).Select(group =>
                        new { warehouseCd = group.Key, allAreas = group.Any(i => i.AreaCd == ""),
                            areas = group.Where(i => i.AreaCd != "").Select(i => i.AreaCd) }),
                    delegationOriginal = Original(d.Reference, "WarehouseManagementDelegation", d.Source),
                    d.Epoch, d.Source.ValidUntil
                }, f.Items.Any(i => i.WarehouseCd == "*"), await Now(db, t));
        }, ct);

    private async Task<ScopeResult?> RecoverScope(Frame frame, Guid actor, int role, Guid operation, byte[]? bytes, CancellationToken ct)
    {
        var original = await new MainOwnerOperationJournalV1(db).ReadCommitted(ScopeOwner, operation, ct);
        if (original == null) return null;
        if (original.Actor != actor || original.Contract != Contract || original.State != "COMMITTED") throw Hidden();
        var receipt = JsonSerializer.Deserialize<ScopeResult>(original.Result) ?? throw Fenced();
        if (receipt.OperationId != operation || receipt.RoleId != role
            || receipt.Code == "APPLIED" && (receipt.Before == null || receipt.After == null
                || frame.Authority?.Covers(receipt.Before.Concat(receipt.After)) != true)) throw Hidden();
        if (bytes != null && !MainOwnerOperationJournalV1.Matches(original, bytes)) throw Conflict();
        return receipt;
    }

    public Task<ScopeResult> ScopeOriginalAsync(int roleId, Guid operationId, CancellationToken ct = default) =>
        ScopeTransaction(false, async (actor, t) =>
        {
            var frame = await ReadFrame(roleId, actor, true, t);
            return await RecoverScope(frame, actor.UserId, roleId, operationId, null, t) ?? throw Hidden();
        }, ct);

    public Task<ScopeResult> ReplaceScopeAsync(int roleId, ControlCommand<ScopeBody> command, CancellationToken ct = default)
    {
        Check(command, $"role/{roleId}");
        var bytes = Bytes(command);
        var frozen = JsonSerializer.Deserialize<ControlCommand<ScopeBody>>(bytes, Codec)!;
        var body = frozen.Body;
        if (!Text(frozen.ExpectedRevision, 128) || body.Reason == null || !Text(body.Reason.Code, 20) || !Text(body.Reason.Text, 500)
            || body.GrantItems is not { Length: <= MaxScopesPerRole } || body.GrantItems.Any(i => i == null
                || !Text(i.WarehouseCd, 10) || i.WarehouseCd == "*" || i.AreaCd == "*" || i.AreaCd != "" && !Text(i.AreaCd, 20))
            || body.GrantItems.Distinct().Count() != body.GrantItems.Length) throw Invalid();
        return ScopeTransaction(true, async (actor, t) =>
        {
            var frame = await ReadFrame(roleId, actor, false, t);
            var op = frozen.OperationId;
            var delegated = frame.Authority;
            var after = body.GrantItems.OrderBy(i => i.WarehouseCd, StringComparer.Ordinal).ThenBy(i => i.AreaCd, StringComparer.Ordinal).ToArray();
            var union = frame.Items.Union(after).ToArray();
            var replay = await RecoverScope(frame, actor.UserId, roleId, op, bytes, t);
            if (replay != null)
            {
                await RequireAccess(db, actor, "pub-data-scope", "query", false, t);
                return replay;
            }
            if (roleId <= 1 || delegated == null || !delegated.Covers(union)
                || body.RoleRef != frame.Role || body.DelegationRef != delegated.Reference || body.ExpectedIamEpoch != delegated.Epoch)
                return await Record(new(op, roleId, "SCOPE-DELEGATION-DENIED"));
            if (frame.Current.Version != frozen.ExpectedRevision) return await Record(new(op, roleId, "SCOPE-REVISION-CONFLICT"));
            static WmsRoleScopeItem Item(ControlGrant g) => new() { WarehouseCd = g.WarehouseCd, AreaCd = g.AreaCd == "" ? "*" : g.AreaCd };
            try { await ValidateAsync(union.Select(Item).ToArray(), t); }
            catch (ArgumentException) { throw Invalid(); }
            var existing = await db.WmsRoleScopes.Where(x => x.RoleId == roleId).ToArrayAsync(t);
            db.WmsRoleScopes.RemoveRange(existing);
            await db.SaveChangesAsync(t);
            db.WmsRoleScopes.AddRange(after.Select(g => new Entity.DomainModels.Wms.WmsRoleScope
            {
                TenantId = db.CurrentTenantId, RoleId = roleId, WarehouseCd = g.WarehouseCd,
                AreaCd = g.AreaCd == "" ? "*" : g.AreaCd, Creator = actor.UserName
            }));
            await db.SaveChangesAsync(t);
            var next = ScopeVersion(roleId, op, after);
            var saved = await Record(new(op, roleId, "APPLIED", next, next.Version, frame.Items, after,
                Reference(op.ToString("D"), "1", new { frame.Items, after })));
            if (!await RoleExistsAsync(roleId, t)) throw Hidden();
            await new IamScopeAuthorityPort(db, _administration!).FinalUseAuthority(delegated, union, t);
            return saved;

            async Task<ScopeResult> Record(ScopeResult receipt)
            {
                var evidence = new { frame.Role, frame.Current, before = frame.Items, after, delegated, body.Reason, receipt.Code };
                await new MainOwnerOperationJournalV1(db).Store(ScopeOwner, Contract, op, actor.UserId, bytes, receipt, [op], evidence, t);
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO cp6_wms_ctrl_v3.scope_events(tenant_id,role_id,operation_id,actor_id,outcome,original)
                    VALUES ({db.CurrentTenantId},{roleId},{op},{actor.UserId},{receipt.Code},{Bytes(evidence)})
                    """, t);
                return receipt;
            }
        }, ct);
    }
}
