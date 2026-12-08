using System.Globalization;
using System.Text.Json;
using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Plm;

internal sealed class ConfigurationSubstitutionStoreV1(CP6Context db)
{
    internal const string Owner = "Main.Plm.ConfigurationSubstitution.v1";
    internal const string Absent = "ABSENT";

    private sealed record Row(long Revision, byte[] Body, string Digest);
    private sealed record Original(Guid Tenant, Guid Root, long Revision, EngineeringSourceRefV1 Configuration,
        SubstitutionRuleV1[] Rules, Guid Actor, string Reason, string PublishedAt);

    internal static string Tag(Guid root, string digest) => $"\"CFG1:{root:D}:{digest}\"";

    internal async Task LockRoot(Guid root, CancellationToken ct)
    {
        Transaction();
        // 事务本地登记和根锁一起随保存点回滚，沿用订单根的持锁协议。
        var registered = await db.Database.SqlQueryRaw<string>("""
            SELECT coalesce(pg_catalog.current_setting('cp6.cfg_substitution_locks_v1',true),'') AS "Value"
            """).SingleAsync(ct);
        var held = registered.Length == 0 ? new HashSet<string>(StringComparer.Ordinal)
            : JsonSerializer.Deserialize<HashSet<string>>(registered)!;
        var scope = $"{db.CurrentTenantId:D}/{root:D}";
        if (held.Contains(scope)) return;
        var locked = await db.Database.SqlQuery<Guid?>($"""
            SELECT rule_id AS "Value" FROM cp6_configuration_rule_v1.heads
            WHERE tenant_id={db.CurrentTenantId} AND rule_id={root} FOR UPDATE
            """).SingleOrDefaultAsync(ct);
        if (locked is null) throw EngineeringProductValuesV1.Error("RESOURCE_NOT_FOUND", 404);
        held.Add(scope);
        var updated = JsonSerializer.Serialize(held);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT pg_catalog.set_config('cp6.cfg_substitution_locks_v1',{updated},true)
            """, ct);
    }

    internal Task<string> Snapshot(CancellationToken ct)
    {
        Transaction();
        return db.Database.SqlQueryRaw<string>("SELECT pg_catalog.pg_current_snapshot()::text AS \"Value\"").SingleAsync(ct);
    }

    internal async Task<SubstitutionCatalogueV1?> Read(Guid root, long? revision, string? snapshot, CancellationToken ct)
    {
        Transaction();
        var row = await db.Database.SqlQuery<Row>($"""
            SELECT revision AS "Revision",body AS "Body",digest AS "Digest"
            FROM cp6_configuration_substitution_v1.catalogues
            WHERE tenant_id={db.CurrentTenantId} AND rule_id={root}
              AND (CAST({revision} AS bigint) IS NULL OR revision=CAST({revision} AS bigint))
              AND (CAST({snapshot} AS text) IS NULL OR
                   (writer IS DISTINCT FROM pg_catalog.pg_current_xact_id_if_assigned()
                    AND pg_catalog.pg_visible_in_snapshot(writer,CAST({snapshot} AS pg_snapshot))))
            ORDER BY revision DESC LIMIT 1
            """).SingleOrDefaultAsync(ct);
        if (row is null) return null;
        if (EngineeringProductStoreV1.Digest(row.Body) != row.Digest)
            throw EngineeringProductValuesV1.Error("CFG_SUBSTITUTION_ORIGINAL_UNAVAILABLE", 503);
        var original = JsonSerializer.Deserialize<Original>(row.Body, EngineeringProductStoreV1.Json);
        if (original is null || original.Tenant != db.CurrentTenantId || original.Root != root ||
            original.Revision != row.Revision || original.Configuration.Id != root)
            throw EngineeringProductValuesV1.Error("CFG_SUBSTITUTION_ORIGINAL_UNAVAILABLE", 503);
        return View(original, row.Digest);
    }

    internal async Task<SubstitutionCatalogueV1> Append(SubstitutionPublicationV1 command, Guid actor,
        long version, CancellationToken ct)
    {
        Transaction();
        var original = new Original(db.CurrentTenantId, command.Configuration.Id, version, command.Configuration,
            command.Rules, actor, command.Reason, DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        var bytes = EngineeringProductStoreV1.Encode(original);
        if (bytes.Length > 2097152) throw EngineeringProductValuesV1.Error("CFG_SUBSTITUTION_LIMIT", 400);
        var digest = EngineeringProductStoreV1.Digest(bytes);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_configuration_substitution_v1.catalogues(tenant_id,rule_id,revision,body,digest)
            VALUES({db.CurrentTenantId},{original.Root},{version},{bytes},{digest})
            """, ct);
        return View(original, digest);
    }

    private static SubstitutionCatalogueV1 View(Original original, string digest) => new(
        new(Owner, original.Root, original.Revision.ToString(CultureInfo.InvariantCulture), digest),
        Tag(original.Root, digest), original.Configuration, original.Rules, original.Actor, original.Reason, original.PublishedAt);

    private void Transaction()
    {
        if (!db.Database.IsNpgsql() || db.CurrentTenantId == Guid.Empty || db.Database.CurrentTransaction is null)
            throw EngineeringProductValuesV1.Error("AUTHORITY_FENCE_UNAVAILABLE", 503);
    }
}
