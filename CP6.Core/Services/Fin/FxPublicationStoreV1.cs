using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Fin.FxPublicationRules;

namespace CP6.Core.Services.Fin;

internal sealed class FxPublicationStoreV1(CP6Context db, Guid ledger)
{
    private Guid Tenant => db.CurrentTenantId;

    internal Task Gate(CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"SELECT cp6_fin_fx_v1.gate({Tenant})", ct);

    internal Task<FxPolicyRow[]> Policies(DateOnly day, CancellationToken ct) =>
        db.Database.SqlQuery<FxPolicyRow>($"""
            SELECT id AS "Id",base_currency AS "BaseCurrency",currencies AS "Currencies",rate_type AS "RateType",
              purposes AS "Purposes",providers AS "Providers",priorities AS "Priorities",date_rule AS "DateRule",
              max_age_days AS "MaxAgeDays",available AS "Available",revision::text AS "Revision" FROM cp6_fin_fx_v1.policies
            WHERE tenant_id={Tenant} AND ledger_id={ledger} AND enabled AND valid_dates @> {day} ORDER BY id
            """).ToArrayAsync(ct);

    internal async Task<string> PolicyRevision(Guid policy, CancellationToken ct) =>
        await db.Database.SqlQuery<string>($"""
            SELECT revision::text AS "Value" FROM cp6_fin_fx_v1.policies
            WHERE tenant_id={Tenant} AND ledger_id={ledger} AND id={policy}
            """).SingleOrDefaultAsync(ct) ?? throw Error("POLICY_UNPROVEN");

    internal Task<FxBasisRow[]> Bases(Guid policy, CancellationToken ct) =>
        db.Database.SqlQuery<FxBasisRow>($"""
            SELECT id AS "Id",preparer AS "Preparer",label AS "Label" FROM cp6_fin_fx_v1.bases
            WHERE tenant_id={Tenant} AND ledger_id={ledger} AND policy_id={policy} AND enabled ORDER BY id
            """).ToArrayAsync(ct);

    internal Task<bool> Qualified(Guid policy, Guid actor, string action, CancellationToken ct) =>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_fin_fx_v1.qualifications WHERE tenant_id={Tenant} AND ledger_id={ledger}
              AND policy_id={policy} AND actor_id={actor} AND action={action} AND expires_at>clock_timestamp()) AS "Value"
            """).SingleAsync(ct);

    internal sealed record SourceRow(string Reference, string Provider, string QuoteCurrency, DateOnly RateDate, string Rate, DateTimeOffset ObservedAt);
    internal IQueryable<SourceRow> Sources(Guid policy) => db.Database.SqlQuery<SourceRow>($"""
        SELECT reference AS "Reference",provider AS "Provider",quote_currency AS "QuoteCurrency",rate_date AS "RateDate",
          rate::text AS "Rate",observed_at AS "ObservedAt" FROM cp6_fin_fx_v1.source_observations
        WHERE tenant_id={Tenant} AND ledger_id={ledger} AND policy_id={policy} AND enabled
        """);

    internal IQueryable<FxSeriesRow> Series() => db.Database.SqlQuery<FxSeriesRow>($"""
        SELECT id AS "Id",base_currency AS "BaseCurrency",quote_currency AS "QuoteCurrency",rate_type AS "RateType",
          provider AS "SourceProviderKey",code AS "Code" FROM cp6_fin_fx_v1.series WHERE tenant_id={Tenant} AND ledger_id={ledger}
        """);

    internal Task Create(Guid root, FxSeriesIdentity key, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_fx_v1.series(tenant_id,ledger_id,id,base_currency,quote_currency,rate_type,provider,code)
            VALUES({Tenant},{ledger},{root},{key.BaseCurrency},{key.QuoteCurrency},{key.RateType},{key.SourceProviderKey},{key.Code})
            """, ct);

    internal async Task<string?> Scope(CancellationToken ct) => (await db.Database.SqlQuery<long?>($"""
        SELECT max(revision) AS "Value" FROM cp6_fin_fx_v1.scope_events WHERE tenant_id={Tenant} AND ledger_id={ledger}
        """).SingleAsync(ct))?.ToString(System.Globalization.CultureInfo.InvariantCulture);

    internal Task Advance(CancellationToken ct) => db.Database.ExecuteSqlInterpolatedAsync($"""
        INSERT INTO cp6_fin_fx_v1.scope_events(tenant_id,ledger_id,revision)
        SELECT {Tenant},{ledger},coalesce(max(revision),0)+1 FROM cp6_fin_fx_v1.scope_events WHERE tenant_id={Tenant} AND ledger_id={ledger}
        """, ct);

    internal Task Append<T>(Guid root, string kind, Guid id, string revision, T value, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_fx_v1.facts(tenant_id,ledger_id,series_id,kind,object_id,revision,body)
            VALUES({Tenant},{ledger},{root},{kind},{id},CAST({revision} AS bigint),CAST({JsonSerializer.Serialize(value, WireFormat)} AS jsonb))
            """, ct);

    internal async Task<T?> Latest<T>(Guid root, string kind, Guid? objectId, CancellationToken ct) where T : class
    {
        var row = await db.Database.SqlQuery<string>($"""
            SELECT body::text AS "Value" FROM cp6_fin_fx_v1.facts WHERE tenant_id={Tenant} AND ledger_id={ledger}
              AND series_id={root} AND kind={kind} AND (CAST({objectId} AS uuid) IS NULL OR object_id={objectId})
            ORDER BY ordinal DESC LIMIT 1
            """).SingleOrDefaultAsync(ct);
        return row is null ? null : JsonSerializer.Deserialize<T>(row, WireFormat) ?? throw Error("FX_HISTORY_UNPROVEN", 503);
    }

    internal async Task<Guid> SeriesFor(string kind, Guid id, CancellationToken ct) =>
        await db.Database.SqlQuery<Guid?>($"""
            SELECT DISTINCT series_id AS "Value" FROM cp6_fin_fx_v1.facts WHERE tenant_id={Tenant} AND ledger_id={ledger}
              AND kind={kind} AND object_id={id}
            """).SingleOrDefaultAsync(ct) ?? throw Error("NOT_FOUND_OR_NOT_VISIBLE", 404);

    internal async Task<T[]> ListFacts<T>(string kind, Guid? root, CancellationToken ct)
    {
        var rows = await db.Database.SqlQuery<string>($"""
            SELECT DISTINCT ON(object_id) body::text AS "Value" FROM cp6_fin_fx_v1.facts
            WHERE tenant_id={Tenant} AND ledger_id={ledger} AND kind={kind} AND (CAST({root} AS uuid) IS NULL OR series_id={root})
            ORDER BY object_id,ordinal DESC
            """).ToArrayAsync(ct);
        return rows.Select(row => JsonSerializer.Deserialize<T>(row, WireFormat)!).ToArray();
    }

    internal Task<DateTimeOffset> Observe(Guid id, Guid context, Guid actor, FxObservation data, CancellationToken ct) =>
        Observe(id, context, actor, data.Purpose, data, ct);

    internal Task<DateTimeOffset> ObserveUseSelection<T>(Guid id, Guid context, Guid actor, T data, CancellationToken ct) =>
        Observe(id, context, actor, "USE_SELECTION", data, ct);

    private async Task<DateTimeOffset> Observe<T>(Guid id, Guid context, Guid actor, string kind, T data, CancellationToken ct)
    {
        var until = DateTimeOffset.UtcNow.AddMinutes(10);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_fx_v1.observations(tenant_id,ledger_id,id,context_id,actor_id,kind,body,expires_at)
            VALUES({Tenant},{ledger},{id},{context},{actor},{kind},CAST({JsonSerializer.Serialize(data, WireFormat)} AS jsonb),{until})
            """, ct);
        return until;
    }

    private sealed record StoredObservation(string Body, bool Current);

    internal async Task<T> ReadUseSelection<T>(Guid id, Guid context, Guid actor, CancellationToken ct,bool requireCurrent=true)
    {
        var row = await db.Database.SqlQuery<StoredObservation>($"""
            SELECT body::text AS "Body", expires_at>clock_timestamp() AS "Current"
            FROM cp6_fin_fx_v1.observations WHERE tenant_id={Tenant} AND ledger_id={ledger} AND id={id}
              AND actor_id={actor} AND context_id={context} AND kind='USE_SELECTION'
            """).SingleOrDefaultAsync(ct) ?? throw Error("NOT_FOUND_OR_NOT_VISIBLE", 404);
        if(requireCurrent) Require(row.Current, "RATE_SELECTION_STALE", 412);
        return JsonSerializer.Deserialize<T>(row.Body, WireFormat) ?? throw Error("FX_HISTORY_UNPROVEN", 503);
    }

    internal async Task<FxObservation> Observation(Guid id, Guid context, Guid actor, CancellationToken ct)
    {
        var row = await db.Database.SqlQuery<StoredObservation>($"""
            SELECT body::text AS "Body", context_id={context} AND expires_at>clock_timestamp() AS "Current"
            FROM cp6_fin_fx_v1.observations WHERE tenant_id={Tenant} AND ledger_id={ledger} AND id={id} AND actor_id={actor}
              AND kind<>'USE_SELECTION'
            """).SingleOrDefaultAsync(ct) ?? throw Error("NOT_FOUND_OR_NOT_VISIBLE", 404);
        Require(row.Current, "FX_CONTEXT_STALE", 412);
        return JsonSerializer.Deserialize<FxObservation>(row.Body, WireFormat)!;
    }

    internal Task Notify(FinanceScopeV1 scope, FxReceipt receipt, CancellationToken ct)
    {
        var body = MainOwnerOperationJournalV1.Encode(new { scope, receipt.SeriesId, receipt.Kind, receipt.CommandId });
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_fx_v1.outbox(tenant_id,ledger_id,event_id,series_id,route_key,body,body_digest)
            VALUES({Tenant},{ledger},{Guid.NewGuid()},{receipt.SeriesId},'finance.fx-rate.refresh.v1',
              {body},{MainOwnerOperationJournalV1.Digest(body)})
            """, ct);
    }
}
