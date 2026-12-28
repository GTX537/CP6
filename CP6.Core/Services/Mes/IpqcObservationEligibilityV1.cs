using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Mes.MaterialValuesV1;

namespace CP6.Core.Services.Mes;

public sealed partial class IpqcOwnerV1
{
    private const string Inspect = "ipqc.inspect", Review = "ipqc.review";
    private static readonly string[] RequiredFacts =
        ["METHOD", "SPECIFICATION", "EQUIPMENT", "CALIBRATION", "ENVIRONMENT", "ACTOR_AUTHORITY"];

    private Task<DateTimeOffset> ObservationClock(CancellationToken ct) =>
        db.Database.SqlQueryRaw<DateTimeOffset>("""SELECT clock_timestamp() AS "Value" /* ipqc-clock */""").SingleAsync(ct);

    private static OrderPriceCorrectionException Ineligible() => Error("IPQC_INELIGIBLE", 422);

    private IpqcEligibilityScopeV1 Scope(IpqcTaskV1 task, long revision, Guid actor, string slotId, DateTimeOffset at)
    {
        var slot = task.Slots.SingleOrDefault(x => x.Id == slotId) ?? throw Hidden();
        var rule = task.Plan.Instructions.Single(x => x.RequirementId == slot.RequirementId);
        return new(db.CurrentTenantId, fence.EnvironmentId, runtime.EvidenceMode, actor, task.Source.Key.RootId,
            task.Id, revision, task.Digest, slot, rule.MethodRef, rule.SpecificationRef, at);
    }

    private async Task<IpqcEligibilityV1> Eligibility(IpqcEligibilityScopeV1 scope, IpqcReadingV1? reading,
        bool hold, CancellationToken ct)
    {
        if (eligibilitySources?.ToArray() is not [var source]) throw Error("OWNER_PROTOCOL_NOT_READY");
        var lease = await source.ReadAsync(db, scope, reading?.Raw, hold, ct);
        if (lease == null || !ReferenceEquals(lease.Transaction, db.Database.CurrentTransaction) ||
            lease.Facts == null || lease.Facts.Length != RequiredFacts.Length || lease.Facts.Any(f => f == null) ||
            lease.Facts.DistinctBy(f => f.Kind).Count() != RequiredFacts.Length ||
            reading != null && lease.Capture != reading) throw Ineligible();
        var facts = OperationsOwnerV1.Freeze(lease.Facts.OrderBy(f => f.Kind, StringComparer.Ordinal).ToArray());
        foreach (var fact in facts)
        {
            const string issuer = "QA-IPQC-ELIGIBILITY";
            if (!RequiredFacts.Contains(fact.Kind) || !fact.Granted || fact.Scope != scope ||
                !Exact(fact.Authority, issuer) || !Version(fact.Authority.Version) ||
                !Exact(fact.Coverage, issuer) || !Version(fact.Coverage.Version) ||
                fact.Fact == null || fact.Head != fact.Fact || fact.ValidFrom == default ||
                (fact.Kind switch
                {
                    "METHOD" => fact.Fact != scope.Method,
                    "SPECIFICATION" => fact.Fact != scope.Specification,
                    _ => !Exact(fact.Fact, issuer) || !Version(fact.Fact.Version)
                })) throw Ineligible();
        }
        var cut = new IpqcEligibilityV1(facts, Digest(facts));
        if (reading != null && cut.Digest != reading.EligibilityDigest) throw Ineligible();
        return cut;
    }

    private static void CheckTimes(IEnumerable<IpqcEligibilityV1> cuts, DateTimeOffset now)
    {
        foreach (var fact in cuts.SelectMany(c => c.Facts))
        {
            var at = fact.Scope.ObservedAt;
            if (at == default || at.Offset != TimeSpan.Zero || at > now || at < fact.ValidFrom ||
                fact.ValidTo <= now || fact.RevokedAt <= now) throw Ineligible();
        }
    }

    public Task<IpqcEligibilityV1> EligibilityAsync(Guid root, Guid taskId, string slotId, long revision,
        DateTimeOffset observedAt, CancellationToken ct = default) =>
        Run(root, Inspect, false, async (a, t) =>
        {
            var task = await VerifyTask(a, await Store.Read(root, taskId, false, t), t);
            var history = await Store.History(root, taskId, t);
            var scope = Scope(WithRetests(task, history), revision, a.ActorId, slotId, observedAt);
            if (revision != history.LongLength + 1) throw Error("EXPECTED_MISMATCH");
            var cut = await Eligibility(scope, null, false, t);
            CheckTimes([cut], await ObservationClock(t));
            return cut;
        }, ct);

    // 预读只能定位原件。先在锁内复核采集和资格，提交前再次取同一批头，所有等待结束才统一读钟。
    private async Task<IpqcEligibilityV1[]> HoldEligibility(OperationsAccessV1 access, IpqcTaskV1 task, long revision,
        IpqcReadingV1[] readings, CancellationToken ct)
    {
        var scopes = readings.Select(r => Scope(task, revision, access.ActorId, r.SlotId, r.ObservedAt)).ToArray();
        async Task<IpqcEligibilityV1[]> ReadBatch(bool hold, CancellationToken t)
        {
            var cuts = new IpqcEligibilityV1[readings.Length];
            for (var i = 0; i < readings.Length; i++)
                cuts[i] = await Eligibility(scopes[i], readings[i], hold, t);
            CheckTimes(cuts, await ObservationClock(t));
            return cuts;
        }
        var held = await ReadBatch(true, ct);
        access.IpqcFinalCheck = async last =>
        {
            if (!Equal(held, await ReadBatch(false, last))) throw Ineligible();
        };
        return held;
    }

    private async Task<(string Outcome, QualityRequirementV1 Basis, int? Scale)> Evaluate(
        OperationsAccessV1 access, IpqcTaskV1 task, IpqcReadingV1 reading, CancellationToken ct)
    {
        var slot = task.Slots.SingleOrDefault(s => s.Id == reading.SlotId) ?? throw Hidden();
        var rule = task.Plan.Instructions.Single(r => r.RequirementId == slot.RequirementId);
        var basis = task.Requirements.Single(r => r.Id == slot.RequirementId);
        if ((reading.Value == null) == (reading.Code == null) || reading.Unit != rule.MeasurementUnitRef ||
            !Exact(reading.Raw, "MES_SITE") || !Version(reading.Raw.Version) || !Hex(reading.EligibilityDigest))
            throw Error("IPQC_MEASUREMENT_INVALID", 422);
        if (basis.Unit == null)
        {
            // 只解析冻结定义中显式的两个代码，第一项为符合，第二项为不符合。自由文本不可自动判定。
            if (!basis.Definition.StartsWith("CODE:", StringComparison.Ordinal) ||
                basis.Definition[5..].Split('|') is not [var pass, var fail] || !Text(pass) || !Text(fail) || pass == fail)
                throw Error("UNSUPPORTED_PLAN", 422);
            if (reading.Code != pass && reading.Code != fail) throw Error("IPQC_MEASUREMENT_INVALID", 422);
            return (reading.Code == pass ? "PASS" : "FAIL", basis, null);
        }
        if (basis.LowerLimit == null && basis.UpperLimit == null) throw Error("UNSUPPORTED_PLAN", 422);
        if (reading.Value is not { Length: > 0 } value || value.Any(char.IsWhiteSpace))
            throw Error("IPQC_MEASUREMENT_INVALID", 422);
        var reader = await access.SourceAsync(OperationsOwnerV1.UomProfile, ct);
        var unit = await UomProfileOwnerV1.ReadOwnedAsync(db, reader, basis.Unit.Id,
            EngineeringProductValuesV1.Revision(basis.Unit.Version), ct);
        if (unit.Reference != basis.Unit || unit.Profile.QuantityScale is not { } scale) throw Hidden();
        var point = value.IndexOf('.');
        if (point >= 0 && value.Length - point - 1 > scale) throw Error("IPQC_PRECISION_INVALID", 422);
        var ok = (basis.LowerLimit == null || QualitySpecificationValuesV1.Compare(value, basis.LowerLimit) >= 0)
            && (basis.UpperLimit == null || QualitySpecificationValuesV1.Compare(value, basis.UpperLimit) <= 0);
        return (ok ? "PASS" : "FAIL", basis, scale);
    }
}
