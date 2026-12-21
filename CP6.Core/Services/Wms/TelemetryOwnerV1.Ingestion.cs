using System.Globalization;
using System.Text.RegularExpressions;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;

namespace CP6.Core.Services.Wms;

public sealed partial class TelemetryOwnerV1
{
    private static bool Text(string? value, int length = 160) => !string.IsNullOrWhiteSpace(value) &&
        value.Length <= length && value == value.Trim() && !value.Any(char.IsControl);
    private static bool Counter(string? value) => long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture,
        out var number) && number > 0 && number.ToString(CultureInfo.InvariantCulture) == value;
    private static bool Number(string? value) => value is { Length: <= 20 } &&
        Regex.IsMatch(value, @"\A-?(0|[1-9][0-9]{0,13})(\.[0-9]{1,4})?\z", RegexOptions.CultureInvariant);
    private static decimal Amount(string value) => decimal.Parse(value, CultureInfo.InvariantCulture);
    private static bool Live(TelemetryProfileV1 p, DateTimeOffset now) =>
        p.Enabled && p.Connected && p.From <= now && now < p.Until;
    private static bool Fresh(TelemetryReadingV1 r, DateTimeOffset now) =>
        now - r.ReceivedAt <= TimeSpan.FromSeconds(r.Policy.FreshnessSeconds)
        && now - r.ReadAt <= TimeSpan.FromSeconds(r.Policy.FreshnessSeconds);

    private static async Task<TelemetryProfileV1[]> Profiles(TelemetryStoreV1 store, TelemetrySourceV1 source, CancellationToken ct)
    {
        var rows = await store.Profiles(source.Stream, ct);
        if (rows.Length == 0 || source.Principal == Guid.Empty || source.Stream == Guid.Empty ||
            !new[] { source.Origin, source.Adapter, source.Device, source.Sensor, source.Location, source.Site,
                source.Warehouse, source.Unit }.All(x => Text(x))) throw Unavailable();
        var versions = new Dictionary<(string, string), TelemetryPolicyV1>();
        foreach (var row in rows)
        {
            var p = row.Policy;
            if (!Counter(row.Revision) || !Text(row.Session) || !Text(row.AdapterVersion) || !Text(row.DeviceVersion)
                || row.From >= row.Until || !Text(row.Qualification) || p == null || !Text(p.PolicyId) || !Counter(p.Revision)
                || p.Unit != source.Unit || !Text(p.Approver) || !Text(p.Approval) || !Text(p.Severity)
                || p.ClearCount <= 0 || !Number(p.Hysteresis) || Amount(p.Hysteresis) < 0
                || p.FreshnessSeconds <= 0 || p.FutureToleranceSeconds < 0 || p.FutureToleranceSeconds > p.FreshnessSeconds
                || p.NoThreshold != (p.Low == null && p.High == null)
                || p.Low != null && !Number(p.Low) || p.High != null && !Number(p.High)
                || p.Low != null && p.High != null && Amount(p.Low) + 2 * Amount(p.Hysteresis) > Amount(p.High)
                || versions.TryGetValue((p.PolicyId, p.Revision), out var old) && old != p) throw Unavailable();
            versions[(p.PolicyId, p.Revision)] = p;
        }
        if (versions.Values.GroupBy(x => x.EffectiveFrom).Any(g => g.Count() > 1)) throw Unavailable();
        return rows;
    }

    public Task<TelemetryBatchResultV1> IngestAsync(TelemetryBatchV1 input, CancellationToken ct = default)
    {
        if (input == null || input.Stream == Guid.Empty || input.OperationId == Guid.Empty ||
            !Counter(input.Revision) || input.Items is not { Length: >= 1 and <= 1000 }) throw Shape();
        return Batch(input.Stream, input.OperationId, input with { Items = input.Items.ToArray() }, ct);
    }
    public Task<TelemetryBatchResultV1> BatchResultAsync(Guid stream, Guid operation, CancellationToken ct = default) =>
        Batch(stream, operation, null, ct);

    private async Task<TelemetryAdapterV1> Adapter(CancellationToken ct)
    {
        var a = await currentAdapter(ct);
        if (a.Tenant != db.CurrentTenantId || a.Environment != scope.EnvironmentId || a.Principal == Guid.Empty ||
            a.Mode is not ("REAL" or "SIMULATION") || !Text(a.Client) || !Text(a.Version) || !await TenantEnabled(ct)) throw Hidden();
        return a;
    }

    private Task<TelemetryBatchResultV1> Batch(Guid stream, Guid operation, TelemetryBatchV1? input, CancellationToken ct) =>
        Execute(input != null, async (store, t) =>
        {
            var actor = await Adapter(t);
            var s = (await store.Sources(t)).SingleOrDefault(x => x.Stream == stream && x.Mode == actor.Mode &&
                x.Adapter == actor.Client && x.Principal == actor.Principal) ?? throw Hidden();
            var bytes = MainOwnerOperationJournalV1.Encode(new { actor.Environment, s.Mode, s.Adapter, Input = input });
            var original = await store.Journal.ReadCommitted(Owner, operation, t);
            TelemetryBatchResultV1 result;
            if (original != null)
            {
                VerifyOriginal(original, actor.Principal, BatchContract, stream, input == null ? null : bytes);
                result = TelemetryStoreV1.Decode<TelemetryBatchResultV1>(original.Result);
                if (result.OperationId != operation || result.Stream != stream || result.Mode != s.Mode ||
                    result.State != "COMMITTED" || !original.Objects.SequenceEqual([stream])) throw Unavailable();
            }
            else
            {
                if (input == null || !actor.CanSubmit) throw Hidden();
                var profiles = await Profiles(store, s, t);
                var active = profiles[0];
                var now = await store.Now(t);
                var device = await store.DeviceCurrent(s, active, t);
                if (!device || actor.Version != active.AdapterVersion) throw Hidden();
                var head = await store.Current(stream, t);
                var ordinal = (long)await store.Count(stream, t);
                var items = new List<TelemetryItemV1>();
                var alarms = (await store.Alarms(stream, t)).Where(a => a.Signal == "ACTIVE")
                    .ToDictionary(a => a.Policy);
                foreach (var point in input.Items)
                {
                    var index = items.Count;
                    if (point == null || !Text(point.EventId) || !Text(point.Session))
                    { items.Add(new(index, null, "EVENT_INVALID")); continue; }
                    var body = MainOwnerOperationJournalV1.Encode(new { input.Revision, Point = point });
                    var prior = await store.Event(stream, point.Session, point.EventId, t);
                    if (prior != null)
                    {
                        var existing = TelemetryStoreV1.Decode<TelemetryReadingV1>(prior.Original);
                        items.Add(prior.Input.AsSpan().SequenceEqual(body)
                            ? new(index, point.EventId, "DUPLICATE", existing.ReadingId, existing.Quality, existing.Late)
                            : new(index, point.EventId, "EVENT_CONFLICT"));
                        continue;
                    }
                    var binding = profiles.SingleOrDefault(x => x.Revision == input.Revision);
                    if (binding == null || binding.Session != point.Session)
                    { items.Add(new(index, point.EventId, "SESSION_UNREGISTERED")); continue; }
                    var historical = binding != active;
                    // 版本按修订号降序。采集时已有后继版生效，就不能再用旧版重叠的有效期归档。
                    if (binding.AdapterVersion != actor.Version || binding.DeviceVersion != active.DeviceVersion ||
                        point.ReadAt < binding.From || point.ReadAt >= binding.Until ||
                        historical && (!binding.Enabled || !binding.Connected ||
                            profiles.First(x => x.From <= point.ReadAt) != binding))
                    { items.Add(new(index, point.EventId, "BINDING_MISMATCH")); continue; }
                    if ((!historical || active.Enabled) && !Live(active, now)) throw new OrderPriceCorrectionException("TELEMETRY_SOURCE_PAUSED", 409);
                    if (!Counter(point.Sequence) || !Text(point.Unit) || !Text(point.Clock) || !Text(point.Evidence)
                        || point.ReadAt.Offset != TimeSpan.Zero || point.ReadAt.Ticks % 10 != 0
                        || point.Calibration != null && !Text(point.Calibration))
                    { items.Add(new(index, point.EventId, "EVENT_INVALID")); continue; }
                    if (point.Value != null && (!Number(point.Value) || s.Kind == "SHELF" && Amount(point.Value) is not (0m or 1m)))
                    { items.Add(new(index, point.EventId, "VALUE_INVALID")); continue; }
                    var policy = profiles.Select(x => x.Policy).Where(x => x.EffectiveFrom <= point.ReadAt)
                        .OrderByDescending(x => x.EffectiveFrom).FirstOrDefault();
                    if (policy == null) { items.Add(new(index, point.EventId, "POLICY_MISSING")); continue; }
                    var reading = Qualify(s, binding, policy, point, head, now, historical);
                    var promote = !reading.Late && reading.Quality != "SUSPECT";
                    await store.Append(reading, ++ordinal, body, promote, t);
                    if (!reading.Late) await Observe(store, alarms, reading, head, t);
                    if (promote) head = reading;
                    items.Add(new(index, point.EventId, "ACCEPTED", reading.ReadingId, reading.Quality, reading.Late));
                }
                result = new(operation, stream, s.Mode, input.Revision, "COMMITTED", items.ToArray());
                await store.Journal.Store(Owner, BatchContract, operation, actor.Principal, bytes, result, [stream],
                    new { actor.Environment, actor.Client, actor.Version, s.Site, s.Mode, s.Origin, active.Revision,
                        Action = "INGEST", ReceivedAtUtc = now, Before = ordinal - items.Count(x => x.State == "ACCEPTED"),
                        After = ordinal, active.Policy }, t);
                if (!await store.DeviceCurrent(s, active, t) || active.Enabled && !Live(active, await store.Now(t)))
                    throw new OrderPriceCorrectionException("TELEMETRY_SOURCE_PAUSED", 409);
            }
            if (actor != await Adapter(t)) throw Hidden();
            return result;
        }, ct);

    private static TelemetryReadingV1 Qualify(TelemetrySourceV1 s, TelemetryProfileV1 binding, TelemetryPolicyV1 p,
        TelemetryPointV1 point, TelemetryReadingV1? head, DateTimeOffset now, bool historical)
    {
        var tied = head != null && point.ReadAt == head.ReadAt;
        var unknownOrder = tied && (point.Session != head!.Session || point.Sequence == head.Sequence);
        var late = historical || head != null && (point.ReadAt < head.ReadAt ||
            tied && !unknownOrder && long.Parse(point.Sequence) < long.Parse(head.Sequence));
        var quality = unknownOrder || point.Clock != "SYNC" || point.ReadAt - now > TimeSpan.FromSeconds(p.FutureToleranceSeconds)
            ? "SUSPECT" : point.Value == null ? "MISSING" : point.Unit != s.Unit ? "INVALID" :
            !Text(binding.Calibration) || point.Calibration != binding.Calibration ? "UNTRUSTED" : "VALID";
        var violation = quality == "VALID" && (p.Low != null && Amount(point.Value!) < Amount(p.Low) ||
            p.High != null && Amount(point.Value!) > Amount(p.High));
        return new(Guid.NewGuid(), s.Stream, s.Mode, s.Origin, s.Adapter, s.Sensor, point.EventId, point.Session,
            point.Sequence, point.ReadAt, now, point.Value, point.Unit, binding.Revision, point.Calibration,
            point.Clock, quality, point.Evidence, binding.Qualification, p, late, violation);
    }

    private static async Task Observe(TelemetryStoreV1 store, Dictionary<TelemetryPolicyV1, TelemetryAlarmV1> alarms,
        TelemetryReadingV1 reading, TelemetryReadingV1? head, CancellationToken ct)
    {
        var p = reading.Policy;
        alarms.TryGetValue(p, out var active);
        if (active == null && !reading.Violation) return;
        TelemetryAlarmV1 next;
        if (active == null)
            next = new(Guid.NewGuid(), reading.Stream, reading.Mode, p, reading.ReadingId, reading.ReadingId,
                reading.ReadAt, "ACTIVE", "NEW", 0, 1);
        else
        {
            var normal = reading.Quality == "VALID" && Fresh(reading, reading.ReceivedAt)
                && (p.Low == null || Amount(reading.Value!) >= Amount(p.Low) + Amount(p.Hysteresis))
                && (p.High == null || Amount(reading.Value!) <= Amount(p.High) - Amount(p.Hysteresis));
            var continuous = head != null && head.BindingRevision == reading.BindingRevision && head.Policy == p
                && Fresh(head, reading.ReceivedAt);
            var count = normal ? (continuous ? active.NormalCount : 0) + 1 : 0;
            var cleared = count >= p.ClearCount;
            next = active with { RelevantReading = reading.ReadingId, Revision = active.Revision + 1,
                Signal = cleared ? "CLEARED" : "ACTIVE", NormalCount = count,
                ClearReading = cleared ? reading.ReadingId : null };
        }
        await store.Append(next, ct);
        if (next.Signal == "ACTIVE") alarms[p] = next;
        else alarms.Remove(p);
    }
}
