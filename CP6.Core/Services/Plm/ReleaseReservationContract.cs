using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using CP6.Core.Services.Mes;
using CP6.Entity.DomainModels.Plm;
using static CP6.Core.Services.Plm.ReleaseUsePolicy;

namespace CP6.Core.Services.Plm;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReleaseReservationCommand(ExecutionIntentIdentity Intent, ReleaseUseRef Authorization,
    Guid MeterOwner, ReleaseUseMeter[] Measures);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReleaseReservationExpected(ExecutionIntentIdentity Intent, ReleaseReservationRef? Reservation, string? BindingDigest = null);

public sealed record ReleaseReservationBinding(string InputDigest, string Body);

public sealed record ReleaseReservationView(ExecutionIntentIdentity Intent, string IntentState, bool Closed,
    ReleaseReservationReceipt? Receipt, ReleaseUseRef? Authorization, string? AuthorizationState,
    Guid? MeterOwner, ReleaseUseMeter[] Limits, ReleaseReservationBinding? Binding, string[] ReadActions);
public sealed record ReleaseReservationDecision(string InputDigest, ReleaseReservationReceipt? Receipt, string[] ReadActions);

public sealed class ReleaseReservationAdmission
{
    private readonly Func<CancellationToken, Task<ReleaseReservationReceipt>> confirm;
    internal ReleaseReservationReceipt Original { get; }
    internal ExecutionIntentOriginal Intent { get; }
    internal ReleasePurposePolicy Policy { get; }
    internal ReleaseUseScope Scope { get; }
    internal string[] ReadActions { get; }
    internal Action CheckWindow { get; }
    internal ReleaseReservationAdmission(ReleaseReservationReceipt original, ExecutionIntentOriginal intent,
        ReleasePurposePolicy policy, ReleaseUseScope scope, string[] readActions, Action checkWindow,
        Func<CancellationToken, Task<ReleaseReservationReceipt>> confirm) =>
        (Original, Intent, Policy, Scope, ReadActions, CheckWindow, this.confirm) = (original, intent, policy, scope, readActions, checkWindow, confirm);

    // 调用方在同一根事务的最终决定点复核时间窗口和全部读写授权。
    public Task<ReleaseReservationReceipt> ConfirmAsync(CancellationToken ct) => confirm(ct);
}

internal static class ReleaseReservationContract
{
    internal const int MaxBytes = 32768;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false, AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, RespectRequiredConstructorParameters = true
    };

    internal static ReleaseReservationCommand Decode(byte[] bytes)
    {
        if (bytes.Length is 0 or > MaxBytes) throw Fail("REL_RESERVATION_INPUT_INVALID", 400);
        try
        {
            var c = JsonSerializer.Deserialize<ReleaseReservationCommand>(bytes, Json);
            if (c?.Intent == null || c.Authorization == null || c.Measures == null)
                throw Fail("REL_RESERVATION_INPUT_INVALID", 400);
            return c;
        }
        catch (JsonException) { throw Fail("REL_RESERVATION_INPUT_INVALID", 400); }
    }

    internal static ReleaseReservationShare[] Shares(ExecutionIntentOriginal original, ReleaseUseView use, ReleaseReservationCommand c)
    {
        var s = use.Snapshot!;
        var request = original.Request;
        var scope = s.Scope;
        static ReleaseUseRef Ref(EngineeringSourceRefV1 r) => new(r.Owner, r.Id, r.Version, r.Digest);
        if (use.Authorization != c.Authorization || original.Identity != c.Intent || scope.DispatchId != request.DispatchId
            || scope.DispatchDigest != request.DispatchDigest || scope.Baseline != Ref(request.Baseline)
            || scope.ManifestDigest != request.TechnicalManifestDigest || scope.Site != Ref(request.Site)
            || scope.Purpose != request.Purpose || scope.Activity != "MANUFACTURE")
            throw Fail("REL_RESERVATION_SCOPE_CHANGED", 412);
        if (s.PolicyActor == null || c.MeterOwner == Guid.Empty || s.PolicyActor != c.MeterOwner
            || s.PolicyOperation == null || s.Policy == null || s.Technical?.OutputRelations == null
            || !EngineeringProductValuesV1.ValidDigest(s.Technical.OutputBindingDigest))
            throw Fail("REL_RESERVATION_BASIS_REQUIRED");
        var limits = Limits(scope);
        var requested = new Dictionary<ReleaseUseMeter, ReleaseUseMeter>();
        if (c.Measures.Length != limits.Length) throw Fail("REL_RESERVATION_BASIS_REQUIRED");
        foreach (var measure in c.Measures)
            if (measure == null || !requested.TryAdd(measure with { Maximum = "" }, measure))
                throw Fail("REL_RESERVATION_BASIS_REQUIRED");
        var shares = new ReleaseReservationShare[limits.Length];
        for (var i = 0; i < limits.Length; i++)
        {
            var limit = limits[i];
            if (!requested.TryGetValue(limit with { Maximum = "" }, out var measure)
                || !s.Policy.Observations.Any(o => o.Limit == limit && Text(o.Method) && Text(o.Record)))
                throw Fail("REL_RESERVATION_BASIS_REQUIRED");
            var quantity = Quantity(measure);
            if (i == 0)
            {
                var from = decimal.Parse(request.ScopeFrom, CultureInfo.InvariantCulture);
                var to = decimal.Parse(request.ScopeTo, CultureInfo.InvariantCulture);
                if (limit.Unit != request.Unit || quantity != to - from
                    || limit.Profile != "REL-QUANTITY-ENTRY-v1" && decimal.Truncate(from) != from)
                    throw Fail("REL_RESERVATION_EXECUTION_RANGE_MISMATCH", 409);
            }
            shares[i] = new(limit, measure.Maximum, measure.Maximum, "0", "0");
        }
        return shares;
    }
}
