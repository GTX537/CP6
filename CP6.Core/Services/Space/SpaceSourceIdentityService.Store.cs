using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Wms;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Core.Services.Space;

public sealed partial class SpaceSourceIdentityService
{
    private sealed class Entry
    {
        public Guid Source { get; init; }
        public Guid Operation { get; init; }
        public bool Committed { get; init; }
        public long Sequence { get; init; }
        public long? Revision { get; init; }
        public byte[] Body { get; init; } = [];
    }

    private IQueryable<Entry> Originals(Guid site) => Observations(site).Where(x => x.Committed);

    private IQueryable<Entry> Observations(Guid site) => Observations(db, Tenant, site);

    private static IQueryable<Entry> Observations(CP6Context db, Guid tenant, Guid site) => db.Database.SqlQuery<Entry>($"""
        SELECT i.source_id AS "Source", i.observation_no AS "Sequence", i.source_revision AS "Revision",
               i.operation_id AS "Operation", i.recorded_xact IS DISTINCT FROM pg_current_xact_id_if_assigned() AS "Committed",
               o.result_bytes AS "Body"
        FROM cp6_space_source_v1.observations i
        JOIN cp6_main_owner_v1.operations o ON o.tenant_id=i.tenant_id AND o.operation_id=i.operation_id
          AND o.owner={Owner} AND o.contract={Contract} AND o.state='COMMITTED'
          AND o.object_ids=ARRAY[i.site_id,i.source_id]
        WHERE i.tenant_id={tenant} AND i.site_id={site}
        """);

    private SpaceSourceItemV1 Decode(byte[] body, Guid site, Guid source) => Decode(body, Tenant, site, source);

    private static SpaceSourceItemV1 Decode(byte[] body, Guid tenant, Guid site, Guid source)
    {
        var value = JsonSerializer.Deserialize<SpaceSourceItemV1>(body);
        if (value == null || value.TenantId != tenant || value.Site.Id != site || value.SourceLocationId != source)
            throw Hidden();
        return value;
    }

    private async Task<Dictionary<Guid, SpaceSourceItemV1>> LatestAsync(Guid site, Guid[] sources, CancellationToken ct)
    {
        if (sources.Length == 0) return [];
        var latest = await Originals(site).Where(x => sources.Contains(x.Source))
            .GroupBy(x => x.Source).Select(g => g.OrderByDescending(x => x.Sequence).First()).ToArrayAsync(ct);
        return latest.ToDictionary(x => x.Source, x => Decode(x.Body, site, x.Source));
    }

    internal async Task<SpaceSourceItemV1?> ReadCommittedAsync(OperationsAccessV1 access, Guid site, Guid source,
        long revision, CancellationToken ct)
    {
        access.RequirePhysicalSiteSourceAccess(db);
        var row = await Originals(site).Where(x => x.Source == source && x.Revision == revision)
            .OrderByDescending(x => x.Sequence).FirstOrDefaultAsync(ct);
        if (row == null) return null;
        var item = Decode(row.Body, site, source);
        await DiscloseAsync(access, item, ct);
        return Positive(item.SourceLocationRevision) == revision ? item : throw Hidden();
    }

    private async Task<LocationAdoptionDecisionV1?> DecisionAsync(OperationsAccessV1 access, EngineeringSourceRefV1 reference,
        bool current, CancellationToken ct)
    {
        if (current) await CompleteEvidenceLocksAsync(ct);
        return await ((ILocationAdoptionDecisionsV1)targets).ReadOwnedAsync(access, reference, current, ct);
    }

    private async Task<SpaceSourceMappingV1> MappingAsync(OperationsAccessV1 access, Guid site, Guid source,
        EngineeringSourceRefV1 reference, CancellationToken ct, bool preview = false)
    {
        var original = await (preview ? targets.ReadPreviewDecisionAsync(access, reference, ct)
            : DecisionAsync(access, reference, false, ct)) ?? throw Hidden();
        if (original.TenantId != Tenant || original.SiteId != site || original.SourceLocationId != source
            || original.Reference != reference || !original.UsesWmsTargetDefinition) throw Hidden();
        // WP10-49 的 SPACE.LOCATION 合同在批准时强制 BinId == SourceLocationId，L 只能取决定中的独立锚。
        return new(original.WarehouseId, original.CanonicalId, original.SourceLocationId, original.SourceLocationId,
            original.OperationalLocationId, original.Creation == null ? "REUSE_EXISTING" : "CREATE", original.Reference);
    }

    private async Task DiscloseAsync(OperationsAccessV1 access, SpaceSourceItemV1 item, CancellationToken ct,
        bool preview = false)
    {
        if (item.Mapping is { } mapping &&
            await MappingAsync(access, item.Site.Id, item.SourceLocationId, mapping.Decision, ct, preview) != mapping) throw Hidden();
    }

    private async Task<SpaceSourceItemV1?> RecoverAsync(OperationsAccessV1 access, Guid site, Guid source,
        Guid operation, CancellationToken ct, byte[]? replay = null)
    {
        var original = await new MainOwnerOperationJournalV1(db).Read(Owner, operation, ct);
        if (original == null) return null;
        if (original.Actor != access.ActorId || original.Contract != Contract || original.State != "COMMITTED"
            || !original.Objects.SequenceEqual([site, source])) throw Hidden();
        // 保存点子事务的 xmin 不能证明外层已提交。与准确修订共用观察的顶层事务标识。
        var committed = await Observations(site).Where(x => x.Source == source && x.Operation == operation)
            .Select(x => (bool?)x.Committed).SingleOrDefaultAsync(ct);
        if (committed == null) throw Hidden();
        if (!committed.Value)
            throw replay == null ? Hidden() : new OrderPriceCorrectionException("SPACE_SOURCE_UNCOMMITTED", 409);
        var record = Decode(original.Result, site, source);
        await DiscloseAsync(access, record, ct);
        if (replay != null && !Matches(original, replay))
            throw new OrderPriceCorrectionException("ORIGINAL_OPERATION_INPUT_CONFLICT", 409);
        return record;
    }

    internal Task<SpaceSourceItemV1> RecordAsync(SpaceNativeOriginalV1 input, CancellationToken ct = default) =>
        EngineeringIterationService.RetrySerialization(() =>
            Execute(true, (access, t) => RecordOwnedAsync(access, input, t), ct), ct);

    internal async Task<SpaceSourceItemV1> RecordOwnedAsync(OperationsAccessV1 access, SpaceNativeOriginalV1 input,
        CancellationToken ct)
    {
        access.RequireLocationTransaction(db, write: true);
        if (input.TenantId != Tenant || input.OperationId == Guid.Empty || input.SiteId == Guid.Empty
            || input.SourceLocationId == Guid.Empty) throw Hidden();
        var site = input.SiteId;
        var source = input.SourceLocationId;
        var reference = await SiteAsync(access, site, ct);
        var bytes = Encode(input);
        var recovered = await RecoverAsync(access, site, source, input.OperationId, ct, bytes);
        if (recovered != null) return recovered;
        await access.ActionAsync(OperationsOwnerV1.PhysicalSite, "edit", ct);
        SpaceSourceMappingV1? mapping = null;
        if (input.Decision != null)
        {
            mapping = await MappingAsync(access, site, source, input.Decision, ct);
            if (await DecisionAsync(access, input.Decision, true, ct) == null)
                throw new OrderPriceCorrectionException("SPACE_MAPPING_STALE", 409);
        }

        await HoldNativeAsync(ct);
        await RequireCommittedNative(ct);
        access.AtCommit(RequireCommittedNative);
        var row = await Rows(site, source).SingleOrDefaultAsync(ct) ?? throw Hidden();
        var current = Project(row, reference);
        if (current.FloorId != input.FloorId || current.NativeEtag != input.NativeEtag || current.ItemDigest != input.ItemDigest)
            throw Conflict();
        if (string.IsNullOrWhiteSpace(input.NativeLocator) || row.Location.RowVersion is not { Length: 8 }) throw Invalid();
        var entries = Originals(site).Where(x => x.Source == source);
        var prior = await entries.Where(x => x.Revision != null).OrderByDescending(x => x.Sequence).FirstOrDefaultAsync(ct);
        var previous = prior == null ? null : Decode(prior.Body, site, source);
        if (previous != null) await DiscloseAsync(access, previous, ct);
        var revision = Validate(input, previous);
        var sequence = checked((await entries.MaxAsync(x => (long?)x.Sequence, ct) ?? 0) + 1);
        var record = current with
        {
            NativeLocator = input.NativeLocator, NativeVersion = input.NativeVersion,
            InvalidNative = Positive(input.NativeVersion) == null ? input.NativeVersion : null,
            SourceLocationRevision = input.Revision, PreviousRevision = input.PreviousRevision,
            PreviousDigest = input.PreviousDigest, Mapping = mapping,
            MappingState = mapping == null ? "MAPPING_UNPROVEN" : "RECORDED"
        };
        await new MainOwnerOperationJournalV1(db).Store(Owner, Contract, input.OperationId, access.ActorId, bytes, record, [site, source],
            new { site, source, input.NativeLocator, input.ItemDigest, input.Revision, input.Decision }, ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_space_source_v1.observations
                (tenant_id,site_id,source_id,observation_no,operation_id,native_version,invalid_native,source_revision)
            VALUES ({Tenant},{site},{source},{sequence},{input.OperationId},{record.NativeVersion},{record.InvalidNative},{revision})
            """, ct);
        return record;
    }

    private static long? Validate(SpaceNativeOriginalV1 input, SpaceSourceItemV1? prior)
    {
        if (input.Revision == null)
        {
            if (input.Decision != null || input.PreviousRevision != null || input.PreviousDigest != null) throw Invalid();
            return null;
        }
        var next = Positive(input.Revision) ?? throw Invalid();
        if (Positive(input.NativeVersion) == null) throw Invalid();
        if (prior != null)
        {
            var previous = Positive(prior.SourceLocationRevision) ?? throw Invalid();
            if (prior.ItemDigest == input.ItemDigest)
            {
                if (next != previous || input.PreviousDigest != prior.PreviousDigest || input.PreviousRevision != prior.PreviousRevision)
                    throw Conflict();
                return next;
            }
            if (previous == long.MaxValue) throw new OrderPriceCorrectionException("SPACE_SOURCE_REVISION_EXHAUSTED", 409);
            if (next != previous + 1 || input.PreviousDigest != prior.ItemDigest) throw Conflict();
        }
        if (next == 1 ? input.PreviousRevision != null || input.PreviousDigest != null :
            Positive(input.PreviousRevision) != next - 1 || input.PreviousDigest is not { Length: 64 }
            || input.PreviousDigest.Any(c => c is not (>= '0' and <= '9' or >= 'a' and <= 'f'))) throw Conflict();
        return next;
    }
}
