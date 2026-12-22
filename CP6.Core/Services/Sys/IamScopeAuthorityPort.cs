using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Wms;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.WmsControl;

namespace CP6.Core.Services.Sys;

// 仅消费 SYS-IAM 签发的原件。委派写者的语句触发器与当前会话共用认证根，读者没有签发权限。
internal sealed class IamScopeAuthorityPort(CP6Context db, IamAdministrationV1 iam)
{
    internal sealed record Delegation(Guid Tenant, Guid Actor, int Role, string Source, Guid Id, long Revision,
        long Revocation, DateTimeOffset ValidFrom, DateTimeOffset ValidUntil, string Grants);
    internal sealed record Authority(Delegation Source, ControlRef Reference, ControlGrant[] Items, string Epoch)
    {
        internal bool Covers(IEnumerable<ControlGrant> grants) => grants.All(g => Items.Any(i =>
            i.WarehouseCd == g.WarehouseCd && (i.AreaCd == "" || i.AreaCd == g.AreaCd)));
    }

    internal async Task<Authority?> ReadAuthority(Guid actor, int role, CancellationToken ct)
    {
        if (db.Database.CurrentTransaction == null || !iam.Owns(db)) throw Fenced();
        var rows = await db.Database.SqlQuery<Delegation>($"""
            SELECT tenant_id AS "Tenant",actor_id AS "Actor",role_id AS "Role",source AS "Source",id AS "Id",
                revision AS "Revision",revocation AS "Revocation",valid_from AS "ValidFrom",valid_until AS "ValidUntil",grants::text AS "Grants"
            FROM cp6_authentication_v1.wms_delegations
            WHERE tenant_id={db.CurrentTenantId} AND actor_id={actor} AND role_id={role} AND NOT revoked
                AND valid_from<=clock_timestamp() AND clock_timestamp()<valid_until
                AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
                AND pg_visible_in_snapshot(writer_xid,pg_current_snapshot())
            LIMIT 2
            """).ToListAsync(ct);
        if (rows.Count != 1) return null;
        var source = rows[0];
        ControlGrant[]? items;
        try { items = JsonSerializer.Deserialize<ControlGrant[]>(source.Grants, Codec); }
        catch (JsonException) { return null; }
        if (items == null || items.Length is 0 or > 500 || items.Distinct().Count() != items.Length
            || items.Any(i => i == null || !Text(i.WarehouseCd, 10) || i.WarehouseCd == "*"
                || i.AreaCd != "" && (!Text(i.AreaCd, 20) || i.AreaCd == "*"))) return null;
        var reference = Reference(source.Id.ToString("D"), $"{source.Revision}/{source.Revocation}", source, "SYS-IAM");
        return new(source, reference, items, Hash(new { reference, identity = await iam.ReferencesVersion(ct) }));
    }

    internal async Task FinalUseAuthority(Authority expected, ControlGrant[] union, CancellationToken ct)
    {
        var current = await ReadAuthority(expected.Source.Actor, expected.Source.Role, ct);
        if (current == null || current.Epoch != expected.Epoch || current.Reference != expected.Reference
            || !current.Covers(union) || current.Source.ValidUntil <= await Now(db, ct))
            throw Conflict("SCOPE-AUTHORITY-CHANGED");
    }
}
