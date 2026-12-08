using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Plm.EngineeringProductValuesV1;

namespace CP6.Core.Services.Plm;

// 基线在 READ COMMITTED 下持有自己的来源围栏，读取准确历史版，并核对当前版本与原件摘要。
internal static class EngineeringBaselineTechnicalSourcesV1
{
    private sealed record RoutingOriginal(byte[] Body, string Digest);
    internal static async Task<EngineeringRoutingSnapshotV1> Routing(CP6Context db, OperationsAccessV1 access,
        EngineeringSourceRefV1 reference, CancellationToken ct, EngineeringSourceCutV1? cut = null)
    {
        var id = reference.Id;
        if (cut is not null || !EngineeringBaselineSourceFenceV1.Active(db))
        {
            var store = new EngineeringRoutingStoreV1(db, cut);
            await store.Fence(false, ct);
            await access.RequireEngineeringRouting(id, ct);
            return await store.Read(id, Revision(reference.Version), ct);
        }
        await new EngineeringRevisionStoreV1(db).Fence(false, ct);
        await EngineeringBaselineSourceFenceV1.Hold(db, "routing", ct);
        if (!await db.Database.SqlQueryRaw<bool>("SELECT cp6_engineering_routing_v1.ready() AS \"Value\"").SingleAsync(ct))
            throw Error("ROUTING_STORE_UNAVAILABLE", 503);
        await access.RequireEngineeringRouting(id, ct);
        var selected = Revision(reference.Version);
        var head = await EngineeringRoutingStoreV1.Heads(db).SingleOrDefaultAsync(x => x.Id == id, ct) ?? throw Error("OBJECT_FORBIDDEN", 403);
        var raw = await db.Database.SqlQuery<RoutingOriginal>($"""
            SELECT body_bytes AS "Body",body_digest AS "Digest" FROM cp6_engineering_routing_v1.versions
            WHERE tenant_id={db.CurrentTenantId} AND routing_id={id} AND revision={selected}
            """).SingleOrDefaultAsync(ct) ?? throw Error("ROUTING_VERSION_NOT_FOUND", 404);
        EngineeringRoutingStoredV1? v;
        try { v = JsonSerializer.Deserialize<EngineeringRoutingStoredV1>(raw.Body, EngineeringProductStoreV1.Json); }
        catch (JsonException) { throw Error("ROUTING_ORIGINAL_UNAVAILABLE", 503); }
        if (v == null || v.Body == null || v.TenantId != db.CurrentTenantId || v.Id != id || v.CreatorId != head.CreatorId
            || v.Body.ProductRef.Id != head.ProductId || v.Body.RevisionOrigin.Id != head.RevisionId || v.Etag == Guid.Empty
            || v.Version != selected.ToString(CultureInfo.InvariantCulture) || EngineeringProductStoreV1.Digest(raw.Body) != raw.Digest)
            throw Error("ROUTING_ORIGINAL_UNAVAILABLE", 503);
        return new(db.CurrentTenantId, new(EngineeringRoutingValuesV1.Owner, id, v.Version, raw.Digest), v.Etag, selected == head.Revision,
            v.Body, v.Action, v.Reason, v.ParentVersion, v.ActorId, v.RecordedAt, v.Legacy, Encoding.UTF8.GetString(raw.Body));
    }

    private static string Text(long value) => value.ToString(CultureInfo.InvariantCulture);
    private sealed class SourceRow
    {
        public long Revision { get; set; }
        public long Master { get; set; }
        public long Capability { get; set; }
        public long Assignment { get; set; }
        public long Control { get; set; }
        public bool Present { get; set; }
        public string Json { get; set; } = "";
        public string Digest { get; set; } = "";
    }

    internal static async Task<ResourceSourceVersionV1> Resource(CP6Context db, OperationsAccessV1 access,
        ResourceSourceRefV1 reference, Func<string, long> parseVersion, CancellationToken ct)
    {
        var kind = reference.Kind;
        var id = reference.Id;
        if (!await EngineeringBaselineSourceFenceV1.Hold(db, "resource", ct))
        {
            var store = new ResourceSourceStoreV1(db);
            await store.Fence(false, ct);
            return await store.Read(access, kind, id, parseVersion(reference.Version), ct);
        }
        var version = parseVersion(reference.Version);
        await access.RequireResourceSource(db, kind, id, ct);
        var table = kind == "MACHINE" ? "public.\"M_Machine\"" : "public.\"T_WorkCenter\"";
        if (!await db.Database.SqlQuery<bool>($"""
            SELECT count(*)=2 AS "Value" FROM pg_catalog.pg_trigger WHERE tgrelid=CAST({table} AS regclass)
              AND tgname IN ('resource_source_capture','resource_source_no_truncate') AND tgenabled IN ('O','A') AND NOT tgisinternal
            """).SingleAsync(ct)) throw Error("RESOURCE_SOURCE_UNAVAILABLE", 503);
        // 设备和工作中心由封闭类型选择；租户、类型与对象仍绑定为参数。
        var current = await db.Database.SqlQueryRaw<SourceRow>("""
            SELECT v.revision AS "Revision",v.master_revision AS "Master",v.capability_revision AS "Capability",
              v.assignment_revision AS "Assignment",v.control_revision AS "Control",v.source_present AS "Present",
              v.source_json AS "Json",v.source_digest AS "Digest"
            FROM cp6_resource_source_v1.heads h JOIN cp6_resource_source_v1.versions v USING(tenant_id,kind,resource_id,revision)
            JOIN
            """ + " " + table + " " + """
             p ON p."TenantId"=h.tenant_id AND p."Id"=h.resource_id
            WHERE h.tenant_id={0} AND h.kind={1} AND h.resource_id={2} AND v.source_present
              AND v.source_json=cp6_resource_source_v1.payload(h.kind,to_jsonb(p))
            """, db.CurrentTenantId, kind, id).SingleOrDefaultAsync(ct) ?? throw Error("RESOURCE_SOURCE_UNAVAILABLE", 503);
        var selected = version == current.Revision ? current : await db.Database.SqlQuery<SourceRow>($"""
            SELECT revision AS "Revision",master_revision AS "Master",capability_revision AS "Capability",
              assignment_revision AS "Assignment",control_revision AS "Control",source_present AS "Present",source_json AS "Json",source_digest AS "Digest"
            FROM cp6_resource_source_v1.versions WHERE tenant_id={db.CurrentTenantId} AND kind={kind} AND resource_id={id} AND revision={version}
            """).SingleOrDefaultAsync(ct) ?? throw Error("RESOURCE_VERSION_NOT_FOUND", 404);
        if (Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(selected.Json))).ToLowerInvariant() != selected.Digest)
            throw Error("RESOURCE_SOURCE_UNAVAILABLE", 503);
        using var doc = JsonDocument.Parse(selected.Json);
        var source = doc.RootElement.Clone(); var control = source.GetProperty("control");
        return new(db.CurrentTenantId, new(ResourceSourceStoreV1.Owner, kind, id, Text(selected.Revision), selected.Digest),
            new(Text(selected.Master), Text(selected.Capability), Text(selected.Assignment), Text(selected.Control)),
            selected.Revision == current.Revision, selected.Present,
            selected.Present && control.GetProperty("enabled").GetBoolean() && !control.GetProperty("isDeleted").GetBoolean(), source, selected.Json);
    }
}
