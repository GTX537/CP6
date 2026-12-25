using System.Globalization;
using System.Text;
using System.Text.Json;
using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using static CP6.Core.Services.Plm.EngineeringProductValuesV1;
using static CP6.Core.Services.Plm.EngineeringRevisionValuesV1;

namespace CP6.Core.Services.Plm;
internal sealed class EngineeringRevisionHeadV1
{
    public Guid Id { get; init; }
    public Guid CreatorId { get; init; }
    public Guid? ProductId { get; init; }
    public Guid CandidateId { get; init; }
    public string Code { get; init; } = "";
    public long Revision { get; init; }
}
internal sealed class EngineeringRevisionStoreV1(CP6Context db, EngineeringSourceCutV1? cut = null)
{
    private IDbContextTransaction? fenced;
    internal CP6Context Context => db;
    internal static byte[] Encode<T>(T value) => EngineeringProductStoreV1.Encode(value);
    internal static string Digest(byte[] value) => EngineeringProductStoreV1.Digest(value);
    private void Transaction(bool requireFence = true)
    {
        if (!db.Database.IsNpgsql() || db.CurrentTenantId == Guid.Empty || db.Database.CurrentTransaction == null
            || requireFence && !ReferenceEquals(fenced, db.Database.CurrentTransaction)) throw Error("AUTHORITY_FENCE_UNAVAILABLE", 503);
    }
    internal async Task Fence(bool write, CancellationToken ct)
    {
        Transaction(false);
        await EngineeringBaselineSourceFenceV1.Lock(db, "revision", write
            ? "LOCK TABLE cp6_engineering_revision_v1.heads,cp6_engineering_revision_v1.working_versions IN SHARE ROW EXCLUSIVE MODE"
            : "LOCK TABLE cp6_engineering_revision_v1.heads,cp6_engineering_revision_v1.working_versions IN SHARE MODE", ct);
        fenced = db.Database.CurrentTransaction;
    }
    internal static IQueryable<EngineeringRevisionHeadV1> Heads(CP6Context context) => context.Database.SqlQuery<EngineeringRevisionHeadV1>($"""
        SELECT revision_id AS "Id",creator_id AS "CreatorId",product_id AS "ProductId",candidate_id AS "CandidateId",code AS "Code",revision AS "Revision"
        FROM cp6_engineering_revision_v1.heads WHERE tenant_id={context.CurrentTenantId}
        """);
    private sealed class Original { public byte[] Body { get; init; } = []; public string Digest { get; init; } = ""; }
    private async Task<(long Latest, Original Raw, EngineeringRevisionStoredV1 Value)> OriginalAt(Guid id, long? version, CancellationToken ct)
    {
        Transaction();
        var head = await Heads(db).SingleOrDefaultAsync(row => row.Id == id, ct) ?? throw Error("OBJECT_FORBIDDEN", 403);
        var latest = cut is null ? head.Revision : await cut.Latest(EngineeringVersionSourceV1.Revision, id, ct);
        if (latest is not long current || cut is not null && version > current) throw Error("ENGINEERING_WORKING_VERSION_NOT_FOUND", 404);
        var (raw, value) = await ReadOriginal(head, version ?? current, ct);
        return (current, raw, value);
    }

    internal async Task<(EngineeringRevisionRefV1 Reference, EngineeringWorkingDraftV1 Draft)> HoldCurrentDraft(Guid id, CancellationToken ct)
    {
        Transaction(false);
        // 基线已与修订写者按来源围栏互斥。独立映射事务仍锁定实际头行。
        var head = await EngineeringBaselineSourceFenceV1.Hold(db, "revision", ct)
            ? await Heads(db).SingleOrDefaultAsync(row => row.Id == id, ct)
            : await db.Database.SqlQuery<EngineeringRevisionHeadV1>($"""
            SELECT revision_id AS "Id",creator_id AS "CreatorId",product_id AS "ProductId",
                   candidate_id AS "CandidateId",code AS "Code",revision AS "Revision"
            FROM cp6_engineering_revision_v1.heads
            WHERE tenant_id={db.CurrentTenantId} AND revision_id={id} FOR SHARE
            """).SingleOrDefaultAsync(ct);
        if (head == null) throw Error("OBJECT_FORBIDDEN", 403);
        var latest = cut is null ? head.Revision : await cut.Latest(EngineeringVersionSourceV1.Revision, id, ct);
        if (latest is not long current) throw Error("ENGINEERING_WORKING_VERSION_NOT_FOUND", 404);
        var (raw, value) = await ReadOriginal(head, current, ct);
        return (new(RevisionOwner, head.Id, value.Version, raw.Digest), value.Draft);
    }

    private async Task<(Original Raw, EngineeringRevisionStoredV1 Value)> ReadOriginal(EngineeringRevisionHeadV1 head, long selected, CancellationToken ct)
    {
        var raw = await db.Database.SqlQuery<Original>($"""
            SELECT body_bytes AS "Body",body_digest AS "Digest" FROM cp6_engineering_revision_v1.working_versions
            WHERE tenant_id={db.CurrentTenantId} AND revision_id={head.Id} AND revision={selected}
            """).SingleOrDefaultAsync(ct) ?? throw Error("ENGINEERING_WORKING_VERSION_NOT_FOUND", 404);
        if (Digest(raw.Body) != raw.Digest) throw Error("ENGINEERING_WORKING_ORIGINAL_UNAVAILABLE", 503);
        EngineeringRevisionStoredV1? value;
        try { value = JsonSerializer.Deserialize<EngineeringRevisionStoredV1>(raw.Body, EngineeringProductStoreV1.Json); }
        catch (JsonException) { throw Error("ENGINEERING_WORKING_ORIGINAL_UNAVAILABLE", 503); }
        if (value == null || value.Draft == null || value.Origin == null || value.Numbering == null || value.Draft.Components == null
            || value.TenantId != db.CurrentTenantId || value.Id != head.Id || value.Code != head.Code || value.CreatorId != head.CreatorId
            || value.CandidateId != head.CandidateId || value.Etag == Guid.Empty || value.Version != selected.ToString(CultureInfo.InvariantCulture)
            || value.Draft.ProductRef != null && value.Draft.ProductRef.Id != head.ProductId)
            throw Error("ENGINEERING_WORKING_ORIGINAL_UNAVAILABLE", 503);
        return (raw, value);
    }
    internal async Task<EngineeringRevisionSnapshotV1> Read(Guid id, long? version, CancellationToken ct)
    {
        var (latest, raw, value) = await OriginalAt(id, version, ct);
        var frozen = cut is null ? await Frozen(id, Revision(value.Version), ct) : await FrozenAtCut(id, Revision(value.Version), cut, ct);
        var inReview = !frozen && (cut is null ? await InReview(id, value.Version, ct) : await InReviewAtCut(id, value.Version, cut, ct));
        return new(db.CurrentTenantId, new(RevisionOwner, id, value.Version, raw.Digest), value.Code, value.Etag,
            new(CandidateOwner, value.CandidateId, value.Version, Digest(Encode(value.Draft))), value.Version == latest.ToString(CultureInfo.InvariantCulture),
            frozen ? "FROZEN" : inReview ? "IN_REVIEW" : "DRAFT", value.Origin, value.Draft, value.Reason, value.ParentVersion, value.RecordedAt, Encoding.UTF8.GetString(raw.Body),
            Review: inReview ? "IN_REVIEW" : "NOT_REQUESTED", Freeze: frozen ? "FROZEN" : "NOT_REQUESTED");
    }

    private Task<bool> FrozenAtCut(Guid id, long version, EngineeringSourceCutV1 source, CancellationToken ct) =>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_engineering_baseline_v1.baselines
              WHERE tenant_id={db.CurrentTenantId} AND revision_id={id} AND revision_version={version}
                AND (substitution_writer_xid IS NULL OR
                     (substitution_writer_xid IS DISTINCT FROM pg_catalog.pg_current_xact_id_if_assigned()
                      AND pg_catalog.pg_visible_in_snapshot(substitution_writer_xid, CAST({source.Snapshot} AS pg_snapshot))))) AS "Value"
            """).SingleAsync(ct);

    private Task<bool> InReviewAtCut(Guid id, string version, EngineeringSourceCutV1 source, CancellationToken ct) =>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(
              SELECT FROM cp6_iteration_review_v1.submissions s
              JOIN LATERAL (
                SELECT body_bytes FROM cp6_engineering_iteration_v1.versions v
                WHERE (v.tenant_id,v.object_id)=(s.tenant_id,s.iteration_id)
                  AND (v.substitution_writer_xid IS NULL OR
                       (v.substitution_writer_xid IS DISTINCT FROM pg_catalog.pg_current_xact_id_if_assigned()
                        AND pg_catalog.pg_visible_in_snapshot(v.substitution_writer_xid, CAST({source.Snapshot} AS pg_snapshot))))
                ORDER BY v.revision DESC LIMIT 1
              ) v ON true
              WHERE s.tenant_id={db.CurrentTenantId}
                AND (s.substitution_writer_xid IS NULL OR
                     (s.substitution_writer_xid IS DISTINCT FROM pg_catalog.pg_current_xact_id_if_assigned()
                      AND pg_catalog.pg_visible_in_snapshot(s.substitution_writer_xid, CAST({source.Snapshot} AS pg_snapshot))))
                AND convert_from(v.body_bytes,'UTF8')::jsonb#>>ARRAY['body','iteration','stage']='IN_REVIEW'
                AND convert_from(v.body_bytes,'UTF8')::jsonb#>>ARRAY['body','iteration','currentReview','submissionId']=s.id::text
                AND EXISTS(SELECT FROM jsonb_array_elements(convert_from(s.package_bytes,'UTF8')::jsonb->'candidates') AS c(value)
                  WHERE c.value#>>ARRAY['original','definition','engineeringRevision','id']={id}::text
                    AND c.value#>>ARRAY['original','definition','engineeringRevision','version']={version})
            ) AS "Value"
            """).SingleAsync(ct);
    private Task<bool> Frozen(Guid id,long version,CancellationToken ct)=>db.Database.SqlQuery<bool>($"""
        SELECT EXISTS(SELECT FROM cp6_engineering_baseline_v1.baselines WHERE tenant_id={db.CurrentTenantId} AND revision_id={id} AND revision_version={version}) AS "Value"
        """).SingleAsync(ct);
    internal Task<bool> ProductHasBaseline(Guid product, CancellationToken ct)
    {
        Transaction();
        return db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_engineering_baseline_v1.baselines b
              JOIN cp6_engineering_revision_v1.heads r ON (r.tenant_id,r.revision_id)=(b.tenant_id,b.revision_id)
              WHERE r.tenant_id={db.CurrentTenantId} AND r.product_id={product}) AS "Value"
            """).SingleAsync(ct);
    }
    // 读取实际在审包中的准确修订。业务写入与送审共用 Main 最终写入门和修订锁。
    private Task<bool> InReview(Guid id, string version, CancellationToken ct) => db.Database.SqlQuery<bool>($"""
        SELECT EXISTS(
          SELECT FROM cp6_iteration_review_v1.submissions s
          JOIN cp6_engineering_iteration_v1.heads h ON (h.tenant_id,h.object_id)=(s.tenant_id,s.iteration_id)
          JOIN cp6_engineering_iteration_v1.versions v ON (v.tenant_id,v.object_id,v.revision)=(h.tenant_id,h.object_id,h.revision)
          WHERE s.tenant_id={db.CurrentTenantId}
            AND CASE WHEN convert_from(v.body_bytes,'UTF8')::jsonb#>>ARRAY['body','iteration','stage']='IN_REVIEW'
                      AND convert_from(v.body_bytes,'UTF8')::jsonb#>>ARRAY['body','iteration','currentReview','submissionId']=s.id::text
                THEN EXISTS(SELECT FROM jsonb_array_elements(convert_from(s.package_bytes,'UTF8')::jsonb->'candidates') AS c(value)
                  WHERE c.value#>>ARRAY['original','definition','engineeringRevision','id']={id}::text
                    AND c.value#>>ARRAY['original','definition','engineeringRevision','version']={version})
                ELSE false END
        ) AS "Value"
        """).SingleAsync(ct);
    internal async Task<EngineeringRevisionSnapshotV1> Append(Guid id, Guid actor, EngineeringWorkingDraftV1 draft, string reason,
        long? expected, Guid? etag, string? code, EngineeringRevisionOriginV1? origin, EngineeringNumberAllocationV1? numbering, CancellationToken ct, bool allowFrozenSuccessor = false)
    {
        Transaction(); var productId = draft.ProductRef?.Id; var head = await Heads(db).SingleOrDefaultAsync(row => row.Id == id, ct); long next;
        EngineeringRevisionStoredV1 value;
        if (expected == null)
        {
            if (head != null) throw Error("ENGINEERING_REVISION_IDENTITY_CONFLICT", 409);
            if (code == null || origin == null || numbering == null) throw Error("ENGINEERING_NUMBER_ALLOCATION_REQUIRED", 503);
            if (await Heads(db).AnyAsync(row => row.ProductId == productId && row.Code == code, ct))
                throw Error("ENGINEERING_REVISION_CODE_CONFLICT", 409);
            next = 1; var candidate = Guid.NewGuid();
            value = new(db.CurrentTenantId, id, "1", code, actor, candidate, Guid.NewGuid(), origin, numbering, draft, reason, null, DateTimeOffset.UtcNow);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_engineering_revision_v1.heads(tenant_id,revision_id,code,creator_id,product_id,candidate_id,revision)
                VALUES({db.CurrentTenantId},{id},{code},{actor},{productId},{candidate},1)
                """, ct);
        }
        else
        {
            if (head == null || head.Revision != expected) throw Error("ENGINEERING_WORKING_VERSION_CHANGED", 412);
            if (!allowFrozenSuccessor && await Frozen(id, head.Revision, ct)) throw Error("ENGINEERING_BASELINE_SUCCESSOR_REQUIRED", 409);
            var (_, _, before) = await OriginalAt(id, null, ct);
            if (before.Etag != etag) throw Error("ENGINEERING_WORKING_VERSION_CHANGED", 412);
            if (head.ProductId != null && head.ProductId != draft.ProductRef?.Id) throw Error("ENGINEERING_REVISION_PRODUCT_IMMUTABLE", 409);
            if (head.ProductId == null && productId != null && await Heads(db).AnyAsync(row => row.Id != id && row.ProductId == productId && row.Code == head.Code, ct))
                throw Error("ENGINEERING_REVISION_CODE_CONFLICT", 409);
            if (head.Revision == long.MaxValue) throw Error("ENGINEERING_WORKING_VERSION_EXHAUSTED", 503);
            next = head.Revision + 1;
            value = before with { Version = next.ToString(CultureInfo.InvariantCulture), Etag = Guid.NewGuid(), Draft = draft,
                Reason = reason, ParentVersion = before.Version, RecordedAt = DateTimeOffset.UtcNow };
            var advanced = await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE cp6_engineering_revision_v1.heads SET revision={next},product_id={productId}
                WHERE tenant_id={db.CurrentTenantId} AND revision_id={id} AND revision={expected.Value}
                """, ct);
            // 后继使用基线来源围栏，必须确认父头已推进才能登记后继原件。
            if (allowFrozenSuccessor && advanced != 1) throw Error("ENGINEERING_WORKING_VERSION_CHANGED", 412);
        }
        var bytes = Encode(value); var digest = Digest(bytes);
        if (bytes.Length > 8388608) throw Error("ENGINEERING_WORKING_SIZE_LIMIT", 400);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_engineering_revision_v1.working_versions(tenant_id,revision_id,revision,body_bytes,body_digest,actor_id)
            VALUES({db.CurrentTenantId},{id},{next},{bytes},{digest},{actor})
            """, ct);
        return await Read(id, next, ct);
    }
}
