using System.Globalization;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.ErpIntegration;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Erp;

internal sealed class EstimateSheetPriceStoreV2(CP6Context db)
{
    internal const string PolicyOwner = "Main.Erp.SheetPriceCoverage.v2";
    internal const string PriceOwner = "Main.Erp.SheetPrice.v1";
    private Guid Tenant => db.CurrentTenantId;

    internal sealed record DraftRow(long Revision, Guid Creator, Guid? DepartmentId, byte[] Body)
    {
        internal EstimatePriceDraftCoverageV2 Original() =>
            JsonSerializer.Deserialize<EstimatePriceDraftCoverageV2>(Body, CommercialCanonicalV1.Json)
            ?? throw EstimateSheetPriceValuesV2.Failure("EST_PRICE_DRAFT_UNPROVEN", 503);
    }

    internal Task<DraftRow?> ReadDraft(Guid estimateId, long? exactRevision, CancellationToken ct) =>
        db.Database.SqlQuery<DraftRow>($"""
            SELECT revision AS "Revision",creator AS "Creator",department_id AS "DepartmentId",body AS "Body"
            FROM cp6_estimate_price_v2.estimate_drafts
            WHERE tenant_id={Tenant} AND estimate_id={estimateId}
                AND ({!exactRevision.HasValue} OR revision={exactRevision.GetValueOrDefault()})
            ORDER BY revision DESC LIMIT 1
            """).SingleOrDefaultAsync(ct);

    internal Task InsertDraft(EstimatePriceDraftCoverageV2 draft, long revision, Guid creator, Guid? departmentId, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_estimate_price_v2.estimate_drafts(tenant_id,estimate_id,revision,creator,department_id,body)
            VALUES({Tenant},{draft.EstimateId},{revision},{creator},{departmentId},{CommercialCanonicalV1.Data(draft)})
            """, ct);

    internal Task InsertFullDraft(EstimatePriceDraftCoverageV2 coverage, EstimateFullDraftV2 draft, Guid creator,
        Guid? departmentId, bool claim, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_estimate_price_v2.estimate_drafts(tenant_id,estimate_id,revision,creator,department_id,body,
              full_profile,full_paper_model,full_legal,full_base,main_owner,main_root,main_option,claim_origin)
            VALUES({Tenant},{draft.EstimateId},{draft.DraftRevision},{creator},{departmentId},{CommercialCanonicalV1.Data(coverage)},
                {draft.Body.Profile},{draft.Body.Paper?.PrimaryModel},{draft.LegalEntityKey},{draft.BaseCd},
                {draft.MainSource?.Owner},{draft.MainSource?.RootKey},{draft.MainSource?.OptionKey},{claim})
            """, ct);

    internal Task<Guid?> ReadClaim(string legal, EstimateDraftMainLinkV2 link, CancellationToken ct) =>
        db.Database.SqlQuery<Guid?>($"""
            SELECT estimate_id AS "Value" FROM cp6_estimate_price_v2.estimate_drafts
              WHERE tenant_id={Tenant} AND full_legal={legal} AND main_owner={link.Owner}
                AND main_root={link.RootKey} AND main_option={link.OptionKey} AND claim_origin
            """).SingleOrDefaultAsync(ct);

    internal Task<Guid[]> DraftIds(string legal, string baseCd, Guid cursor, CancellationToken ct) =>
        db.Database.SqlQuery<Guid>($"""
            SELECT DISTINCT estimate_id AS "Value" FROM cp6_estimate_price_v2.estimate_drafts
              WHERE tenant_id={Tenant} AND full_legal={legal} AND full_base={baseCd} AND estimate_id>{cursor}
            ORDER BY estimate_id LIMIT 50
            """).ToArrayAsync(ct);

    internal async Task RequireFullCatalog(CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null || !await db.Database.SqlQueryRaw<bool>("""
            SELECT EXISTS (SELECT FROM pg_catalog.pg_trigger
                WHERE tgrelid='cp6_estimate_price_v2.estimate_drafts'::regclass
                  AND tgname='estimate_full_draft_append' AND tgtype=7
                  AND tgfoid=to_regprocedure('cp6_estimate_price_v2.check_full_draft_append()')
                  AND tgenabled IN ('O','A') AND NOT tgisinternal)
              AND EXISTS (SELECT FROM pg_catalog.pg_index
                WHERE indexrelid=to_regclass('cp6_estimate_price_v2.estimate_main_source_claim')
                  AND indrelid='cp6_estimate_price_v2.estimate_drafts'::regclass AND indisvalid AND indisunique) AS "Value"
            """).SingleAsync(ct))
            throw EstimateSheetPriceValuesV2.Failure("EST_FULL_DRAFT_ORIGINAL_UNPROVEN", 503);
    }

    internal async Task RequireFullMetadata(EstimateFullDraftV2 draft, CancellationToken ct)
    {
        if (!await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT FROM cp6_estimate_price_v2.estimate_drafts
              WHERE tenant_id={Tenant} AND estimate_id={draft.EstimateId} AND revision={draft.DraftRevision}
                AND full_profile={draft.Body.Profile} AND full_legal={draft.LegalEntityKey} AND full_base={draft.BaseCd}
                AND full_paper_model IS NOT DISTINCT FROM {draft.Body.Paper?.PrimaryModel}
                AND main_owner IS NOT DISTINCT FROM {draft.MainSource?.Owner}
                AND main_root IS NOT DISTINCT FROM {draft.MainSource?.RootKey}
                AND main_option IS NOT DISTINCT FROM {draft.MainSource?.OptionKey}) AS "Value"
            """).SingleAsync(ct))
            throw EstimateSheetPriceValuesV2.Failure("EST_FULL_DRAFT_ORIGINAL_UNPROVEN", 503);
    }

    internal async Task RequireCatalog(CancellationToken ct)
    {
        if (db.Database.CurrentTransaction is null || Tenant == Guid.Empty ||
            !await db.Database.SqlQueryRaw<bool>("""
                SELECT (count(*) FILTER (WHERE t.tgname='estimate_price_immutable' AND t.tgtype=58
                    AND t.tgfoid='cp6_main_owner_v1.immutable()'::regprocedure)=5 AND
                    count(*) FILTER (WHERE c.relname='coverage_policies' AND t.tgname='est_price_coverage_fence'
                    AND t.tgtype=7 AND t.tgfoid='cp6_estimate_price_v2.lock_coverage()'::regprocedure)=1) AS "Value"
                FROM pg_catalog.pg_trigger t JOIN pg_catalog.pg_class c ON c.oid=t.tgrelid
                WHERE c.relnamespace='cp6_estimate_price_v2'::regnamespace
                    AND c.relname IN ('coverage_policies','policy_outbox','source_bindings','notices','notice_conflicts')
                    AND t.tgenabled IN ('O','A') AND NOT t.tgisinternal
                """).SingleAsync(ct))
            throw EstimateSheetPriceValuesV2.Failure("OWNER_PARTICIPANT_UNPROVEN", 503);
    }

    internal sealed record PolicyRow(Guid Id, long Revision, Guid PriceId, long VersionNo, Guid MaterialId,
        byte[] Body, string BodyDigest)
    {
        internal EstimatePaperCoveragePolicyV2 Original()
        {
            var value = JsonSerializer.Deserialize<EstimatePaperCoveragePolicyV2>(Body, CommercialCanonicalV1.Json);
            if (value is null || value.Id != Id || value.Revision != SheetPricePublishedHeadsV1.Number(Revision) ||
                value.Price.PriceId != PriceId || value.Price.VersionNo != SheetPricePublishedHeadsV1.Number(VersionNo) ||
                value.Material.Id != MaterialId.ToString("D") || MainOwnerOperationJournalV1.Digest(Body) != BodyDigest)
                throw EstimateSheetPriceValuesV2.Failure("PAPER_PRICE_COVERAGE_UNPROVEN", 503);
            return value;
        }

        internal EstimatePriceSourceRefV2 Reference =>
            new(PolicyOwner, Id.ToString("D"), SheetPricePublishedHeadsV1.Number(Revision), BodyDigest, "PRICE_COVERAGE_POLICY");
    }

    internal Task<PolicyRow[]> CurrentPolicies(Guid price, long version, Guid material, CancellationToken ct) =>
        db.Database.SqlQuery<PolicyRow>($"""
            SELECT DISTINCT ON (policy_id) policy_id AS "Id",revision AS "Revision",price_id AS "PriceId",
                version_no AS "VersionNo",material_id AS "MaterialId",body AS "Body",body_digest AS "BodyDigest"
            FROM cp6_estimate_price_v2.coverage_policies
            WHERE tenant_id={Tenant} AND price_id={price} AND version_no={version} AND material_id={material}
            ORDER BY policy_id,revision DESC
            """).ToArrayAsync(ct);

    internal Task<PolicyRow?> ReadPolicy(EstimatePriceSourceRefV2 reference, CancellationToken ct) =>
        ReadPolicy(Guid.Parse(reference.Id), long.Parse(reference.Version, CultureInfo.InvariantCulture), ct);

    internal Task<PolicyRow?> ReadPolicy(Guid id, long revision, CancellationToken ct) =>
        db.Database.SqlQuery<PolicyRow>($"""
            SELECT policy_id AS "Id",revision AS "Revision",price_id AS "PriceId",version_no AS "VersionNo",
                material_id AS "MaterialId",body AS "Body",body_digest AS "BodyDigest"
            FROM cp6_estimate_price_v2.coverage_policies
            WHERE tenant_id={Tenant} AND policy_id={id} AND revision={revision}
            """).SingleOrDefaultAsync(ct);

    internal async Task<EstimatePriceSourceRefV2> AddPolicy(EstimatePaperCoveragePolicyV2 policy, CancellationToken ct)
    {
        var body = CommercialCanonicalV1.Data(policy);
        var digest = MainOwnerOperationJournalV1.Digest(body);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_estimate_price_v2.coverage_policies
                (tenant_id,policy_id,revision,price_id,version_no,material_id,body,body_digest)
            VALUES({Tenant},{policy.Id},{long.Parse(policy.Revision, CultureInfo.InvariantCulture)},{policy.Price.PriceId},
                {long.Parse(policy.Price.VersionNo, CultureInfo.InvariantCulture)},{Guid.Parse(policy.Material.Id)},{body},{digest})
            """, ct);
        return new(PolicyOwner, policy.Id.ToString("D"), policy.Revision, digest, "PRICE_COVERAGE_POLICY");
    }

    internal Task Bind(Guid key, Guid binding, Guid actor, EstimatePriceSourceRefV2 source, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_estimate_price_v2.source_bindings
                (tenant_id,command_key,binding_id,actor_id,source_owner,source_id,source_version,source_digest,initial_generation)
            SELECT {Tenant},{key},{binding},{actor},{source.Owner},{Guid.Parse(source.Id)},{source.Version},{source.Digest},count(*)
            FROM cp6_estimate_price_v2.notices WHERE tenant_id={Tenant} AND source_owner={source.Owner}
                AND source_id={Guid.Parse(source.Id)} AND source_version={source.Version} AND source_digest={source.Digest}
            """, ct);

    internal Task AddPolicyNotice(EstimatePaperCoveragePolicyV2 revision, EstimatePriceSourceRefV2 prior, DateTimeOffset time,
        CancellationToken ct)
    {
        var eventId = Guid.NewGuid();
        var evidence = new EstimatePriceEvidenceRefV2(PolicyOwner, eventId.ToString("D"),
            CommercialCanonicalV1.Digest("EST-PAPER-PRICE-POLICY-CHANGE-2", revision));
        var body = CommercialCanonicalV1.Data(new { eventId, source = prior, controlVersion = revision.Revision,
            kind = revision.State == "RETIRED" ? "REVOKED" : "CHANGED", affectedBindingIds = Array.Empty<Guid>(),
            evidence, occurredAt = time });
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_estimate_price_v2.policy_outbox(tenant_id,event_id,price_id,policy_id,policy_revision,body,body_digest)
            VALUES({Tenant},{eventId},{revision.Price.PriceId},{revision.Id},{long.Parse(revision.Revision, CultureInfo.InvariantCulture)},
                {body},{MainOwnerOperationJournalV1.Digest(body)})
            """, ct);
    }

    internal sealed record OutboxRow(Guid PriceId, byte[] Body, string Digest);
    internal Task<OutboxRow?> ReadOutbox(Guid eventId, CancellationToken ct) =>
        db.Database.SqlQuery<OutboxRow>($"""
            SELECT price_id AS "PriceId",body AS "Body",body_digest AS "Digest" FROM cp6_sheet_price_v1.outbox
            WHERE tenant_id={Tenant} AND event_id={eventId}
            UNION ALL
            SELECT price_id,body,body_digest FROM cp6_estimate_price_v2.policy_outbox WHERE tenant_id={Tenant} AND event_id={eventId}
            """).SingleOrDefaultAsync(ct);

    internal async Task<string> Notice(Guid eventId, EstimatePriceSourceRefV2 source, byte[] original, string digest,
        byte[] delivered, CancellationToken ct)
    {
        if (!original.AsSpan().SequenceEqual(delivered))
        {
            var supplied = MainOwnerOperationJournalV1.Digest(delivered);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_estimate_price_v2.notice_conflicts(tenant_id,event_id,body_digest,body)
                VALUES({Tenant},{eventId},{supplied},{delivered})
                ON CONFLICT (tenant_id,event_id,body_digest) DO NOTHING
                """, ct);
            return "CONFLICT";
        }
        var added = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_estimate_price_v2.notices
                (tenant_id,event_id,source_owner,source_id,source_version,source_digest,body_digest,body)
            VALUES({Tenant},{eventId},{source.Owner},{Guid.Parse(source.Id)},{source.Version},{source.Digest},{digest},{original})
            ON CONFLICT (tenant_id,event_id) DO NOTHING
            """, ct);
        return added == 1 ? "RECORDED" : "DUPLICATE";
    }

    internal Task<long> ObservationGeneration(Guid key, Guid binding, Guid actor, CancellationToken ct) =>
        db.Database.SqlQuery<long>($"""
            SELECT coalesce(sum((SELECT count(*) FROM cp6_estimate_price_v2.notices n
                WHERE (n.tenant_id,n.source_owner,n.source_id,n.source_version,n.source_digest)=
                    (b.tenant_id,b.source_owner,b.source_id,b.source_version,b.source_digest)) - b.initial_generation),0)::bigint AS "Value"
            FROM cp6_estimate_price_v2.source_bindings b
            WHERE b.tenant_id={Tenant} AND b.command_key={key} AND b.binding_id={binding} AND b.actor_id={actor}
            """).SingleAsync(ct);
}
