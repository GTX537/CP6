using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Erp.EstimateSheetPriceValuesV2;

namespace CP6.Core.Services.Erp;

internal sealed class EstimateCalculationStoreV2(CP6Context db)
{
    internal sealed record Row(Guid RunId, long RunNo, long DraftRevision, string InputDigest, string FormulaDigest,
        string ResultDigest, string BodyDigest, byte[] Body);

    internal async Task RequireCatalog(CancellationToken ct)
    {
        if (!await db.Database.SqlQueryRaw<bool>("""
            SELECT EXISTS (SELECT FROM pg_catalog.pg_trigger
              WHERE tgrelid=pg_catalog.to_regclass('cp6_estimate_price_v2.calculation_runs')
                AND tgname='estimate_calc_run_immutable' AND tgtype=58
                AND tgfoid='cp6_main_owner_v1.immutable()'::regprocedure
                AND tgenabled IN ('O','A') AND NOT tgisinternal) AS "Value"
            """).SingleAsync(ct))
            throw Failure("EST_CALCULATION_ORIGINAL_UNPROVEN", 503);
    }

    internal Task<Row?> Read(Guid estimateId, Guid runId, CancellationToken ct) =>
        db.Database.SqlQuery<Row>($"""
            SELECT run_id AS "RunId",run_no AS "RunNo",draft_revision AS "DraftRevision",input_digest AS "InputDigest",
              formula_digest AS "FormulaDigest",result_digest AS "ResultDigest",body_digest AS "BodyDigest",body AS "Body"
            FROM cp6_estimate_price_v2.calculation_runs
            WHERE tenant_id={db.CurrentTenantId} AND estimate_id={estimateId} AND run_id={runId}
            """).SingleOrDefaultAsync(ct);

    internal Task<Row?> Find(Guid estimateId, long revision, string inputDigest, string formulaDigest, CancellationToken ct) =>
        db.Database.SqlQuery<Row>($"""
            SELECT run_id AS "RunId",run_no AS "RunNo",draft_revision AS "DraftRevision",input_digest AS "InputDigest",
              formula_digest AS "FormulaDigest",result_digest AS "ResultDigest",body_digest AS "BodyDigest",body AS "Body"
            FROM cp6_estimate_price_v2.calculation_runs
            WHERE tenant_id={db.CurrentTenantId} AND estimate_id={estimateId} AND draft_revision={revision}
              AND input_digest={inputDigest} AND formula_digest={formulaDigest}
            """).SingleOrDefaultAsync(ct);

    internal Task<long> Next(Guid estimateId, CancellationToken ct) => db.Database.SqlQuery<long>($"""
        SELECT coalesce(max(run_no),0)+1 AS "Value" FROM cp6_estimate_price_v2.calculation_runs
        WHERE tenant_id={db.CurrentTenantId} AND estimate_id={estimateId}
        """).SingleAsync(ct);

    internal Task Insert(EstimateCalculationRunV2 run, byte[] encrypted, string digest, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_estimate_price_v2.calculation_runs
              (tenant_id,estimate_id,run_id,run_no,draft_revision,input_digest,formula_digest,result_digest,body_digest,body)
            VALUES ({db.CurrentTenantId},{run.EstimateId},{run.Reference.RunId},{run.Reference.RunNo},{run.DraftRevision},
              {run.Reference.InputDigest},{run.FormulaDigest},{run.Reference.ResultDigest},{digest},{encrypted})
            """, ct);
}
