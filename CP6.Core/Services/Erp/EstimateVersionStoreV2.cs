using System.Security.Cryptography;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.ErpIntegration;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Erp.EstimateSheetPriceValuesV2;
using static CP6.Core.Services.Erp.SheetPriceOriginalReadV1;

namespace CP6.Core.Services.Erp;

internal sealed class EstimateVersionStoreV2(CP6Context db, IDataProtectionProvider protection)
{
    private Guid Tenant => db.CurrentTenantId;
    private IDataProtector Protector<T>() => protection.CreateProtector("Main.Erp.EstimateVersion.v2",
        Tenant.ToString("D"), typeof(T).Name);
    internal byte[] Protect<T>(T value) => Protector<T>().Protect(CommercialCanonicalV1.Data(value));
    internal T Open<T>(byte[] bytes) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(Protector<T>().Unprotect(bytes), CommercialCanonicalV1.Json)
                ?? throw Corrupt();
        }
        catch (Exception error) when (error is JsonException or CryptographicException)
        { throw new OrderPriceCorrectionException("EST_VERSION_ORIGINAL_UNPROVEN", 503, error); }
    }
    internal static OrderPriceCorrectionException Corrupt() => Failure("EST_VERSION_ORIGINAL_UNPROVEN", 503);

    internal Task Plan(EstimateSealPlanV2 p, string digest, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_estimate_price_v2.seal_plans(tenant_id,estimate_id,plan_id,run_id,actor_id,digest,body)
            VALUES({Tenant},{p.EstimateId},{p.PlanId},{p.Run.RunId},{p.Actor},{digest},{Protect(p)})
            """, ct);

    internal async Task<EstimateSealPlanV2> ReadPlan(Guid id, Guid actor, EstimatePlanRefV2 plan, CancellationToken ct)
    {
        var bytes = await db.Database.SqlQuery<byte[]>($"""
            SELECT body AS "Value" FROM cp6_estimate_price_v2.seal_plans
            WHERE tenant_id={Tenant} AND estimate_id={id} AND plan_id={plan.PlanId} AND actor_id={actor}
            """).SingleOrDefaultAsync(ct) ?? throw Missing();
        var value = Open<EstimateSealPlanV2>(bytes);
        if (value.Tenant != Tenant || value.EstimateId != id || value.Actor != actor || value.PlanId != plan.PlanId ||
            value.ExpiresAt != plan.ExpiresAt || CommercialCanonicalV1.Digest("EST-SEAL-PLAN-2",value) != plan.Digest)
            throw Failure("CONTEXT_STALE", 412);
        return value;
    }

    internal sealed record VersionRow(long Number, Guid RunId, string Digest, string Business, byte[] Body);
    internal async Task<EstimateVersionOriginalV2?> Read(Guid id, long? number, string? business, CancellationToken ct)
    {
        var row = await db.Database.SqlQuery<VersionRow>($"""
            SELECT version_no AS "Number",run_id AS "RunId",digest AS "Digest",business_digest AS "Business",body AS "Body"
            FROM cp6_estimate_price_v2.versions
            WHERE tenant_id={Tenant} AND estimate_id={id} AND version_no=coalesce({number}::bigint,version_no)
              AND business_digest=coalesce({business}::text,business_digest)
            ORDER BY version_no DESC LIMIT 1
            """).SingleOrDefaultAsync(ct);
        if (row is null) return null;
        var data = Open<EstimateVersionOriginalV2>(row.Body);
        var v = data.Version;
        if (v.Reference != new EstimateVersionRefV2(id,row.Number,row.Digest) || v.Run.RunId != row.RunId ||
            EstimateVersionRulesV2.VersionDigest(v) != row.Digest || EstimateVersionRulesV2.Business(v) != row.Business)
            throw Corrupt();
        return data;
    }

    internal Task<long[]> Numbers(Guid id, EstimateVersionQueryV2 query, CancellationToken ct) =>
        db.Database.SqlQuery<long>($"""
            SELECT version_no AS "Value" FROM cp6_estimate_price_v2.versions
            WHERE tenant_id={Tenant} AND estimate_id={id} AND version_no<{query.BeforeVersionNo ?? long.MaxValue}
            ORDER BY version_no DESC LIMIT {query.Limit+1}
            """).ToArrayAsync(ct);

    internal async Task Insert(EstimateVersionOriginalV2 data, CancellationToken ct)
    {
        var v = data.Version;
        var r = v.Reference;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_estimate_price_v2.versions(tenant_id,estimate_id,version_no,run_id,business_digest,digest,body)
            VALUES({Tenant},{r.EstimateId},{r.VersionNo},{v.Run.RunId},{EstimateVersionRulesV2.Business(v)},{r.Digest},{Protect(data)})
            """, ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_estimate_price_v2.version_bindings(tenant_id,estimate_id,version_no,binding_id)
            SELECT {Tenant},{r.EstimateId},{r.VersionNo},unnest({v.Bindings.Select(b => b.Reference.BindingId).ToArray()}::uuid[])
            """, ct);
    }

    private sealed record ControlRow(long Revision,byte[] Body);
    internal async Task<EstimateControlV2> Control(EstimateVersionRefV2 r, CancellationToken ct, long? revision = null)
    {
        var row = await db.Database.SqlQuery<ControlRow>($"""
            SELECT revision AS "Revision",body AS "Body" FROM cp6_estimate_price_v2.controls
            WHERE tenant_id={Tenant} AND estimate_id={r.EstimateId} AND version_no={r.VersionNo}
              AND revision=coalesce({revision}::bigint,revision) ORDER BY revision DESC LIMIT 1
            """).SingleOrDefaultAsync(ct) ?? throw Corrupt();
        var c = Open<EstimateControlV2>(row.Body);
        if (c.Version != r || c.ControlRevision != row.Revision || c.ETag != EstimateVersionRulesV2.Tag(r,row.Revision) ||
            c.State != (row.Revision == 1 ? "AVAILABLE" : "WITHDRAWN")) throw Corrupt();
        return c;
    }

    internal async Task AppendControl(EstimateControlV2 c, string legal, Guid actor, Guid key, CancellationToken ct)
    {
        var v = c.Version;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_estimate_price_v2.controls(tenant_id,estimate_id,version_no,revision,actor_id,command_key,body)
            VALUES({Tenant},{v.EstimateId},{v.VersionNo},{c.ControlRevision},{actor},{key},{Protect(c)})
            """, ct);
        var created = c.ControlRevision == 1;
        var notice = new EstimateVersionNoticeV2("EST-VERSION-REF/1", Tenant, Guid.NewGuid(), legal, v.EstimateId, v.VersionNo,
            v.Digest, created ? "VERSION" : "CONTROL", created ? v.VersionNo : c.ControlRevision,
            created ? "VERSION_CREATED" : "CONTROL_CHANGED", c.ControlRevision,c.State,c.ChangedAt);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_estimate_price_v2.version_outbox
              (tenant_id,estimate_id,version_no,revision,aggregate_kind,aggregate_version,event_id,body,digest)
            VALUES({Tenant},{v.EstimateId},{v.VersionNo},{c.ControlRevision},{notice.AggregateKind},{notice.AggregateVersion},
              {notice.EventId},{CommercialCanonicalV1.Data(notice)},{CommercialCanonicalV1.Digest("EST-VERSION-NOTICE-1",notice)})
            """, ct);
    }
}
