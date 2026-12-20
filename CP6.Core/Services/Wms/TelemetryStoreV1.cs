using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.TelemetryOwnerV1;

namespace CP6.Core.Services.Wms;

internal sealed class TelemetryStoreV1(CP6Context db, Guid environment)
{
    private Guid Tenant => db.CurrentTenantId;
    internal MainOwnerOperationJournalV1 Journal { get; } = new(db);
    internal static T Decode<T>(byte[] original) where T : class =>
        JsonSerializer.Deserialize<T>(original) ?? throw Unavailable();

    internal Task<TelemetrySourceV1[]> Sources(CancellationToken ct) => db.Database.SqlQuery<TelemetrySourceV1>($"""
        SELECT stream AS "Stream", site AS "Site", warehouse AS "Warehouse", location AS "Location",
          sensor AS "Sensor", kind AS "Kind", unit AS "Unit", mode AS "Mode", adapter AS "Adapter",
          principal AS "Principal", device AS "Device", origin AS "Origin"
        FROM cp6_telemetry_v1.streams WHERE tenant={Tenant} AND environment={environment}
          AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
        ORDER BY site,sensor,stream
        """).ToArrayAsync(ct);

    private sealed record VersionRow(long Revision, byte[] Original);
    internal async Task<TelemetryProfileV1[]> Profiles(Guid stream, CancellationToken ct)
    {
        var rows = await db.Database.SqlQuery<VersionRow>($"""
            SELECT revision AS "Revision",original AS "Original" FROM cp6_telemetry_v1.profiles
            WHERE tenant={Tenant} AND environment={environment} AND stream={stream}
              AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
            ORDER BY revision DESC
            """).ToArrayAsync(ct);
        return rows.Select(row =>
        {
            var profile = Decode<TelemetryProfileV1>(row.Original);
            if (profile.Revision != row.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture))
                throw Unavailable();
            return profile;
        }).ToArray();
    }

    internal Task<bool> DeviceCurrent(TelemetrySourceV1 s, TelemetryProfileV1 p, CancellationToken ct) =>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT 1 FROM public."T_ClientDevice" d
              JOIN cp6_authentication_v1.device_versions v ON v.tenant_id=d."TenantId" AND v.device_id=d."DeviceId"
              WHERE d."TenantId"={Tenant} AND d."DeviceId"={s.Device} AND d."WarehouseCd"={s.Warehouse}
                AND NOT d."IsDeleted" AND d."Status"='Active' AND v.revision::text={p.DeviceVersion}) AS "Value"
            """).SingleAsync(ct);

    internal Task<DateTimeOffset> Now(CancellationToken ct) =>
        db.Database.SqlQueryRaw<DateTimeOffset>("SELECT clock_timestamp() AS \"Value\"").SingleAsync(ct);

    internal sealed record EventRow(byte[] Input, byte[] Original);
    internal Task<EventRow?> Event(Guid stream, string session, string id, CancellationToken ct) =>
        db.Database.SqlQuery<EventRow>($"""
            SELECT input AS "Input",original AS "Original" FROM cp6_telemetry_v1.readings
            WHERE tenant={Tenant} AND environment={environment} AND stream={stream}
              AND session_id={session} AND event_id={id}
            """).SingleOrDefaultAsync(ct);

    internal async Task<TelemetryReadingV1?> Current(Guid stream, CancellationToken ct)
    {
        var bytes = await db.Database.SqlQuery<byte[]>($"""
            SELECT original AS "Value" FROM cp6_telemetry_v1.readings
            WHERE tenant={Tenant} AND environment={environment} AND stream={stream} AND promoted
            ORDER BY ordinal DESC LIMIT 1
            """).SingleOrDefaultAsync(ct);
        return bytes == null ? null : Decode<TelemetryReadingV1>(bytes);
    }

    internal Task<bool> SuspectAfterHead(Guid stream, CancellationToken ct) =>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT 1 FROM cp6_telemetry_v1.readings r
              WHERE tenant={Tenant} AND environment={environment} AND stream={stream} AND quality='SUSPECT'
                AND ordinal > COALESCE((SELECT max(ordinal) FROM cp6_telemetry_v1.readings
                  WHERE tenant=r.tenant AND environment=r.environment AND stream=r.stream AND promoted),0)
                AND read_at >= COALESCE((SELECT max(read_at) FROM cp6_telemetry_v1.readings
                  WHERE tenant=r.tenant AND environment=r.environment AND stream=r.stream AND promoted),'-infinity')) AS "Value"
            """).SingleAsync(ct);

    internal Task<int> Count(Guid stream, CancellationToken ct) =>
        db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_telemetry_v1.readings
            WHERE tenant={Tenant} AND environment={environment} AND stream={stream}
            """).SingleAsync(ct);

    internal async Task Append(TelemetryReadingV1 r, long ordinal, byte[] input, bool promoted, CancellationToken ct)
    {
        var revision = long.Parse(r.BindingRevision, System.Globalization.CultureInfo.InvariantCulture);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_telemetry_v1.readings(tenant,environment,stream,revision,reading,session_id,event_id,
              ordinal,read_at,received_at,promoted,quality,policy_revision,input,original)
            VALUES({Tenant},{environment},{r.Stream},{revision},{r.ReadingId},{r.Session},{r.EventId},{ordinal},
              {r.ReadAt},{r.ReceivedAt},{promoted},{r.Quality},{r.Policy.Revision},{input},{MainOwnerOperationJournalV1.Encode(r)})
            """, ct);
    }

    private sealed record Boundary(Guid Reading, long Ordinal);
    private sealed record HistoryRow(Guid Reading, DateTimeOffset ReadAt, byte[] Original);
    internal async Task<TelemetryHistoryV1> History(TelemetrySourceV1 s, Guid? cut, int offset, int limit,
        DateTimeOffset? from, DateTimeOffset? to, string? quality, string? policy, CancellationToken ct)
    {
        var boundary = await db.Database.SqlQuery<Boundary>($"""
            SELECT reading AS "Reading", ordinal AS "Ordinal" FROM cp6_telemetry_v1.readings
            WHERE tenant={Tenant} AND environment={environment} AND stream={s.Stream}
              AND ({cut}::uuid IS NULL OR reading={cut}) ORDER BY ordinal DESC LIMIT 1
            """).SingleOrDefaultAsync(ct);
        if (boundary == null && cut != null) throw Hidden();
        if (boundary == null) return new(s.Stream, s.Mode, null, 0, []);
        var rows = db.Database.SqlQuery<HistoryRow>($"""
            SELECT reading AS "Reading",read_at AS "ReadAt",original AS "Original" FROM cp6_telemetry_v1.readings
            WHERE tenant={Tenant} AND environment={environment} AND stream={s.Stream} AND ordinal<={boundary.Ordinal}
              AND ({from}::timestamptz IS NULL OR read_at>={from}) AND ({to}::timestamptz IS NULL OR read_at<{to})
              AND ({quality}::text IS NULL OR quality={quality}) AND ({policy}::text IS NULL OR policy_revision={policy})
            """);
        var total = await rows.CountAsync(ct);
        var page = await rows.OrderByDescending(x => x.ReadAt).ThenByDescending(x => x.Reading)
            .Skip(offset).Take(limit).Select(x => x.Original).ToArrayAsync(ct);
        return new(s.Stream, s.Mode, boundary.Reading, total, page.Select(Decode<TelemetryReadingV1>).ToArray());
    }

    internal async Task<TelemetryAlarmV1[]> Alarms(Guid stream, CancellationToken ct)
    {
        var rows = await db.Database.SqlQuery<byte[]>($"""
            SELECT DISTINCT ON (alarm) original AS "Value" FROM cp6_telemetry_v1.alarms
            WHERE tenant={Tenant} AND environment={environment} AND stream={stream}
            ORDER BY alarm, revision DESC
            """).ToArrayAsync(ct);
        return rows.Select(Decode<TelemetryAlarmV1>).OrderByDescending(x => x.StartedAt).ToArray();
    }

    internal Task Append(TelemetryAlarmV1 a, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_telemetry_v1.alarms(tenant,environment,stream,alarm,revision,trigger_reading,relevant_reading,original)
            VALUES({Tenant},{environment},{a.Stream},{a.AlarmId},{a.Revision},{a.TriggerReading},{a.RelevantReading},
              {MainOwnerOperationJournalV1.Encode(a)})
            """, ct);
}
