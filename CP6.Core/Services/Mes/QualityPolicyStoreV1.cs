using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Mes;

internal sealed class QualityPolicyStoreV1(CP6Context db, Guid environment, string mode)
{
    internal sealed record Row(Guid Id, int Version, long Revision, string Kind, string State, Guid Specification,
        Guid Creator, byte[] Body, string Digest,Guid Tenant,Guid Environment,string Mode);
    internal sealed record SourceRow(string Version, long Control, string SchemaName, bool Active, byte[] Body, string Digest);
    internal sealed record InspectionRow(long Revision, bool Active, byte[] Body, string Digest);
    internal sealed record OptionRow(string Issuer,Guid Id,string Version,string SchemaName,byte[] Body,string Digest,bool Active);

    // 只复用本次 Owner 事务中，同一主体已经按完整引用通过的普通读取。
    internal HashSet<EngineeringSourceRefV1> ReadableEvidence { get; } = [];

    internal IQueryable<OptionRow> Options() => db.Database.SqlQuery<OptionRow>($"""
        SELECT DISTINCT ON(issuer,source_id) issuer AS "Issuer",source_id AS "Id",version AS "Version",schema_name AS "SchemaName",
            body AS "Body",digest AS "Digest",active AS "Active" FROM cp6_quality_policy_v1.source_originals
        WHERE tenant_id={db.CurrentTenantId} AND environment_id={environment} AND mode={mode} ORDER BY issuer,source_id,control DESC
        """);

    internal Task Lock(bool write, CancellationToken ct)
    {
        if (!db.Database.IsNpgsql() || db.Database.CurrentTransaction == null || db.CurrentTenantId == Guid.Empty
            || environment == Guid.Empty || mode is not ("DEMO" or "REAL"))
            throw QualityPolicyRules.Error("QUALITY_POLICY_CONTEXT_UNAVAILABLE", 503);
        var key = $"QAP-DECISION/{db.CurrentTenantId:D}/{environment:D}";
        return new QualityCurrentStoreV1(db, environment, mode).HoldCatalog(key, write, () => write
            ? db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtextextended({key},0))", ct)
            : db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_catalog.pg_advisory_xact_lock_shared(pg_catalog.hashtextextended({key},0))", ct), ct);
    }

    internal Task<long> Catalog(CancellationToken ct) => db.Database.SqlQuery<long>($"""
        SELECT coalesce(max(catalog),1) AS "Value" FROM cp6_quality_policy_v1.revisions
        WHERE tenant_id={db.CurrentTenantId} AND environment_id={environment} AND mode={mode}
        """).SingleAsync(ct);

    internal IQueryable<Row> Heads() => db.Database.SqlQuery<Row>($"""
        SELECT DISTINCT ON (object_id,version) object_id AS "Id",version AS "Version",revision AS "Revision",
            kind AS "Kind",state AS "State",specification_id AS "Specification",creator_id AS "Creator",body AS "Body",digest AS "Digest",
            tenant_id AS "Tenant",environment_id AS "Environment",mode AS "Mode"
        FROM cp6_quality_policy_v1.revisions WHERE tenant_id={db.CurrentTenantId} AND environment_id={environment} AND mode={mode}
        ORDER BY object_id,version,revision DESC
        """);

    internal Task<Row?> Exact(Guid id, int version, long revision, CancellationToken ct) => db.Database.SqlQuery<Row>($"""
        SELECT object_id AS "Id",version AS "Version",revision AS "Revision",kind AS "Kind",state AS "State",
            specification_id AS "Specification",creator_id AS "Creator",body AS "Body",digest AS "Digest",
            tenant_id AS "Tenant",environment_id AS "Environment",mode AS "Mode"
        FROM cp6_quality_policy_v1.revisions WHERE tenant_id={db.CurrentTenantId} AND environment_id={environment}
            AND mode={mode} AND object_id={id} AND version={version} AND revision={revision}
        """).SingleOrDefaultAsync(ct);

    internal static T Decode<T>(byte[] bytes, string digest)
    {
        if (MainOwnerOperationJournalV1.Digest(bytes) != digest) throw QualityPolicyRules.Error("QAP_ORIGINAL_UNAVAILABLE", 503);
        try { return JsonSerializer.Deserialize<T>(bytes, QualityPolicyEvidenceV1.Read) ?? throw new JsonException(); }
        catch (JsonException) { throw QualityPolicyRules.Error("QAP_ORIGINAL_UNAVAILABLE", 503); }
    }

    internal static QualityPolicyViewV1 View(Row row, long catalog)
    {
        var value = Decode<QualityPolicySnapshotV1>(row.Body, row.Digest);
        if (value.Id != row.Id || value.Version != row.Version || value.Revision != row.Revision || value.Kind != row.Kind
            || value.State != row.State || value.Creator != row.Creator || value.Input.Bindings[0].Specification.Id != row.Specification
            || value.TenantId != row.Tenant || value.EnvironmentId != row.Environment || value.EvidenceMode != row.Mode)
            throw QualityPolicyRules.Error("QAP_ORIGINAL_UNAVAILABLE", 503);
        return new(new(row.Id, row.Version, row.Revision, row.Digest), value, new(value.Draft, value.Control, catalog));
    }

    internal async Task<QualityPolicyRefV1> Append(QualityPolicySnapshotV1 value, string journal, CancellationToken ct)
    {
        var body = QualityPolicyEvidenceV1.Encode(value);
        var digest = MainOwnerOperationJournalV1.Digest(body);
        var count = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_quality_policy_v1.revisions(tenant_id,environment_id,mode,object_id,version,revision,kind,
                specification_id,state,catalog,creator_id,journal,operation_id,body,digest)
            VALUES({db.CurrentTenantId},{environment},{mode},{value.Id},{value.Version},{value.Revision},{value.Kind},
                {value.Input.Bindings[0].Specification.Id},{value.State},{value.Catalog},{value.Creator},{journal},{value.OperationId},{body},{digest})
            """, ct);
        if (count != 1) throw QualityPolicyRules.Error("QAP_ORIGINAL_UNAVAILABLE", 503);
        return new(value.Id, value.Version, value.Revision, digest);
    }

    internal Task<SourceRow?> Source(EngineeringSourceRefV1 reference, CancellationToken ct) => db.Database.SqlQuery<SourceRow>($"""
        SELECT version AS "Version",control AS "Control",schema_name AS "SchemaName",active AS "Active",body AS "Body",digest AS "Digest"
        FROM cp6_quality_policy_v1.source_originals WHERE tenant_id={db.CurrentTenantId} AND environment_id={environment}
            AND mode={mode} AND issuer={reference.Owner} AND source_id={reference.Id} ORDER BY control DESC LIMIT 1
        """).SingleOrDefaultAsync(ct);

    internal Task<byte[]?> ExactSource(EngineeringSourceRefV1 reference,CancellationToken ct) => db.Database.SqlQuery<byte[]>($"""
        SELECT body AS "Value" FROM cp6_quality_policy_v1.source_originals WHERE tenant_id={db.CurrentTenantId} AND environment_id={environment}
            AND mode={mode} AND issuer={reference.Owner} AND source_id={reference.Id} AND version={reference.Version}
            AND digest={reference.Digest} ORDER BY control LIMIT 1
        """).SingleOrDefaultAsync(ct);

    internal Task<InspectionRow?> InspectionSource(Guid workOrder, CancellationToken ct) => db.Database.SqlQuery<InspectionRow>($"""
        SELECT revision AS "Revision",active AS "Active",body AS "Body",digest AS "Digest"
        FROM cp6_quality_policy_v1.inspection_sources WHERE tenant_id={db.CurrentTenantId} AND environment_id={environment}
            AND mode={mode} AND work_order_id={workOrder} ORDER BY revision DESC LIMIT 1
        """).SingleOrDefaultAsync(ct);

    internal Task<InspectionRow?> InspectionSource(Guid workOrder, long revision, CancellationToken ct) =>
        db.Database.SqlQuery<InspectionRow>($"""
            SELECT revision AS "Revision",active AS "Active",body AS "Body",digest AS "Digest"
            FROM cp6_quality_policy_v1.inspection_sources WHERE tenant_id={db.CurrentTenantId} AND environment_id={environment}
                AND mode={mode} AND work_order_id={workOrder} AND revision={revision}
            """).SingleOrDefaultAsync(ct);

    internal Task<List<Guid>> InspectionOperationKeys(Guid workOrder,string journal,Guid actor,CancellationToken ct) =>
        db.Database.SqlQuery<Guid>($"""
            SELECT a.adoption_id AS "Value"
              FROM cp6_quality_policy_v1.inspection_adoptions a
              JOIN cp6_main_owner_v1.operations j
                ON (j.tenant_id,j.owner,j.operation_id)=(a.tenant_id,{journal},a.adoption_id)
             WHERE a.tenant_id={db.CurrentTenantId} AND a.environment_id={environment} AND a.mode={mode}
               AND a.work_order_id={workOrder} AND j.actor_id={actor}
             ORDER BY a.adoption_id
            """).ToListAsync(ct);

    internal async Task Adopt(Guid operation,Guid inspection, string number, Guid workOrder, long sourceRevision,
        QualityPolicyResolutionV1 result, Guid actor, CancellationToken ct)
    {
        var policy = result.Policy ?? throw QualityPolicyRules.Error("NO_RULE");
        var bytes = MainOwnerOperationJournalV1.Encode(new { inspection, number, workOrder, sourceRevision, result, actor });
        var count = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_quality_policy_v1.inspection_adoptions(tenant_id,environment_id,mode,inspection_id,inspection_no,
                work_order_id,source_revision,object_id,version,revision,adoption_id,body,digest)
            VALUES({db.CurrentTenantId},{environment},{mode},{inspection},{number},{workOrder},{sourceRevision},{policy.Id},
                {policy.Version},{policy.Revision},{operation},{bytes},{MainOwnerOperationJournalV1.Digest(bytes)})
            """, ct);
        if (count != 1) throw QualityPolicyRules.Error("QAP_ADOPTION_UNAVAILABLE", 503);
    }
}
