using System.Globalization;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Plm;
using CP6.Entity.DomainModels.Plm;
using static CP6.Core.Services.Mes.MaterialValuesV1;

namespace CP6.Core.Services.Mes;

internal static class ProductionExecutionDecisionV1
{
    internal static ProductionExecutionIntentV1 Intent(ProductionScopeV1 scope, ProductionEvidenceV1 e,
        ProductionExecutionReceiptV1? previous = null, ManufacturingOutputV1[]? outputs = null)
    {
        if (e.Scope != scope || !Exact(e.Source, "MES_SITE") || !Version(e.Source.Version) ||
            !Exact(e.Permit, "MES_WO") || !Exact(e.Qualification, "MES_SITE") ||
            e.Permit.Id != scope.Reservation.Id || e.Permit.Version != scope.Reservation.Version.ToString(CultureInfo.InvariantCulture)
            || e.Permit.Digest != scope.Reservation.InputDigest || e.Generation == Guid.Empty || e.IdentityDomain == Guid.Empty
            || e.StableOccurrenceId == Guid.Empty || e.Action is not ("START" or "REPORT" or "COMPLETE")
            || e.Time == null || e.Parts is not { Length: <= 500 } || e.Meters == null || e.Targets == null || e.Runs == null
            || e.ExpectedRevision != "0" && !Version(e.ExpectedRevision)
            || Number(e.PhysicalTo) - Number(e.PhysicalFrom) != Number(scope.To) - Number(scope.From)
            || (e.Action == "REPORT" ? e.Mode is not ("INCREMENT" or "CUMULATIVE") || e.Parts.Length == 0 :
                e.Mode != "NONE" || e.Parts.Length != 0 || Number(e.Good) != 0 || Number(e.Defect) != 0))
            throw Error("ACTUAL_EVIDENCE_UNPROVEN");
        e.Time.Normalize();
        if (e.Action == "START" && e.ScopeMapping is { } mapping) RequireMapping(scope, mapping);
        var output = e.Action == "COMPLETE" && previous != null && Number(previous.Good) > 0
            ? outputs?.SingleOrDefault(o => o.GeneratingOperationOccurrenceId == scope.OccurrenceId && o.Role == "PRIMARY")
            : null;
        return new(scope.RootId, scope.SnapshotId, scope.SnapshotDigest, scope.ReleaseId, scope.OccurrenceId,
            scope.ProcessId, scope.WorkOrderNo, e.Generation, e.IdentityDomain, e.ExpectedRevision,
            Digest(e), e.Source, e.Action, e.Mode, Format(Number(e.Good)), Format(Number(e.Defect)), e.Time.Value,
            previous?.Good ?? "0", previous?.Defect ?? "0", output?.OutputOccurrenceId.ToString("D") ?? "NONE", e.Targets);
    }

    internal static void RequireMapping(ProductionScopeV1 scope, ProductionScopeMappingV1 mapping)
    {
        if (!Exact(mapping.Registration, "MES_SITE") || !Version(mapping.Registration.Version) ||
            !Text(mapping.ScopeId) || !Version(mapping.ScopeVersion) || mapping.Unit != scope.Unit ||
            mapping.UnitRef is not { Owner: UomProfileValuesV1.Owner } unit || unit.Id == Guid.Empty ||
            !Version(unit.Version) || !Hex(unit.Digest) || mapping.Portions is not { Length: > 0 })
            throw Error("EXEC_MAPPING_INVALID");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var cursor = Number(scope.From);
        foreach (var portion in mapping.Portions)
        {
            if (portion == null || !Text(portion.PortionId) || !ids.Add(portion.PortionId) ||
                Number(portion.From) != cursor || Number(portion.To) <= cursor)
                throw Error("EXEC_MAPPING_INVALID");
            cursor = Number(portion.To);
        }
        if (cursor != Number(scope.To)) throw Error("EXEC_MAPPING_INVALID");
    }

    internal static ProductionRegistrationV1 Registration(ProductionEvidenceV1 e) =>
        new(e.Scope.OccurrenceId, e.Generation, e.IdentityDomain, e.StableOccurrenceId);

    internal static void RequireBinding(ProductionEvidenceV1 prior, ProductionEvidenceV1 e)
    {
        if (prior.Scope != e.Scope || Registration(prior) != Registration(e) ||
            prior.PhysicalFrom != e.PhysicalFrom || prior.PhysicalTo != e.PhysicalTo ||
            prior.Permit != e.Permit || prior.Qualification != e.Qualification || prior.Time.Instant() > e.Time.Instant() ||
            !Equal(prior.Transfers, e.Transfers) || !Equal(prior.Targets, e.Targets) ||
            !Equal(prior.ScopeMapping, e.ScopeMapping))
            throw Error("EXEC_BINDING_CHANGED");
    }

    internal static ProductionEventV1 Decide(Guid operation, ProductionExecutionIntentV1 intent, ProductionEvidenceV1 e,
        ProductionEventV1? prior, ReleaseReservationShare[] shares, ManufacturingOutputV1[] outputs, string cut)
    {
        var priorReceipt = prior?.Receipt;
        if ((priorReceipt?.Revision ?? "0") != e.ExpectedRevision ||
            (prior == null ? e.Action != "START" : priorReceipt!.State != "RUNNING" || e.Action == "START"))
            throw Error("EXEC_STATE_CHANGED");
        if (prior != null) RequireBinding(prior.Evidence, e);
        var previous = prior?.Coverage ?? [];
        var coverage = e.Action == "REPORT" ? Merge(previous, e) : previous;
        var good = Total(coverage, "GOOD");
        var defect = Total(coverage, "DEFECT");
        var budget = Number(e.Scope.To) - Number(e.Scope.From);
        if (good + defect > budget) throw Error("MEASUREMENT_BUDGET_EXCEEDED");
        if (e.Action == "COMPLETE" && good + defect != budget) throw Error("EXEC_SHORT_DISPOSITION_REQUIRED");
        CheckMeters(shares, e, prior?.Evidence, good + defect);

        var materials = new List<ProductionMaterialBasisV1>();
        var allowances = new List<ProductionOutputAllowanceV1>();
        var targets = new List<string> { "WO", "HOURS_REBUILD" };
        if (e.Action == "REPORT")
        {
            // 同域只推进一次。每个目标保留自己的 MAT 原件和应用，回执顺序与确认的映射逐行一致。
            var heads = (priorReceipt?.Materials ?? []).GroupBy(m => m.BasisDomainId)
                .ToDictionary(g => g.Key, g => g.First());
            var manifest = Digest(new { intent, coverage, operation });
            var revisions = new Dictionary<Guid, (EngineeringSourceRefV1 Basis, EngineeringSourceRefV1? Previous, string Quantity)>();
            foreach (var domain in e.Targets.GroupBy(t => t.BasisDomainId))
            {
                var id = domain.Key;
                heads.TryGetValue(id, out var head);
                var quantity = Format(domain.First().Selector == "GOOD" ? good : good + defect);
                if (head != null && head.Quantity == quantity)
                    revisions.Add(id, (head.Basis, head.Previous, quantity));
                else
                {
                    var basis = new EngineeringSourceRefV1("MES_EXEC", id, Next(head?.Basis.Version),
                        Digest(new { id, mapping = domain.ToArray(), quantity, manifest, head?.Basis }));
                    revisions.Add(id, (basis, head?.Basis, quantity));
                }
            }
            foreach (var target in e.Targets)
            {
                var revision = revisions[target.BasisDomainId];
                materials.Add(new(target.ObligationId, revision.Basis, revision.Previous, target.Binding,
                    target.ApplicationId, target.Selector, target.BasisDomainId, revision.Quantity));
                if (!heads.TryGetValue(target.BasisDomainId, out var head) || head.Basis != revision.Basis)
                    targets.Add($"MAT/{target.ObligationId:D}");
            }
            targets.Add("QA");
        }
        if (e.Action == "COMPLETE" && good > 0)
        {
            foreach (var output in outputs.Where(o => o.GeneratingOperationOccurrenceId == intent.OccurrenceId && o.Role == "PRIMARY"))
            {
                var id = output.OutputOccurrenceId;
                var basis = new EngineeringSourceRefV1("MES-EXEC", operation, "1", Digest(new { output, intent, coverage, good }));
                allowances.Add(new(intent.OccurrenceId, id, basis, Format(good), e.Scope.Unit));
                targets.Add($"OUTPUT/{id:D}");
            }
        }
        if (e.Action == "COMPLETE") materials.AddRange(priorReceipt!.Materials);
        var result = new ProductionExecutionReceiptV1(operation, intent, Next(priorReceipt?.Revision),
            e.Action == "COMPLETE" ? "ENDED" : "RUNNING", Format(good), Format(defect),
            Format(good - Total(previous, "GOOD")), Format(defect - Total(previous, "DEFECT")),
            materials.ToArray(), allowances.ToArray());
        return new(e, result, coverage, cut, targets.ToArray());
    }

    private static string Next(string? value) => checked(long.Parse(value ?? "0", CultureInfo.InvariantCulture) + 1)
        .ToString(CultureInfo.InvariantCulture);

    private static decimal Total(IEnumerable<ProductionPartV1> parts, string kind) =>
        parts.Where(p => p.Classification == kind).Sum(p => Number(p.To) - Number(p.From));

    private static ProductionPartV1[] Merge(ProductionPartV1[] prior, ProductionEvidenceV1 e)
    {
        var manifest = e.Parts;
        if (manifest.Any(p => p == null || p.Classification is not ("GOOD" or "DEFECT") ||
            Number(p.To) <= Number(p.From) || Number(p.From) < Number(e.PhysicalFrom) || Number(p.To) > Number(e.PhysicalTo)))
            throw Error("MEASUREMENT_BUDGET_EXCEEDED");
        var next = (e.Mode == "INCREMENT" ? prior.Concat(manifest) : manifest).OrderBy(p => Number(p.From)).ToArray();
        if (next.Zip(next.Skip(1)).Any(pair => Number(pair.First.To) > Number(pair.Second.From)))
            throw Error("PHYSICAL_OVERLAP");
        if (Total(manifest, "GOOD") != Number(e.Good) || Total(manifest, "DEFECT") != Number(e.Defect))
            throw Error("EXEC_MANIFEST_MISMATCH");
        // 不用合计替代区间包含。累计时原半开区间可拆、可合，分类不得变化。
        if (e.Mode == "CUMULATIVE")
        {
            foreach (var old in prior)
            {
                var covered = 0m;
                foreach (var p in next)
                {
                    var overlap = Math.Min(Number(p.To), Number(old.To)) - Math.Max(Number(p.From), Number(old.From));
                    if (overlap <= 0) continue;
                    if (p.Classification != old.Classification) throw Error("REPORT_CLASS_CHANGED");
                    covered += overlap;
                }
                if (covered != Number(old.To) - Number(old.From)) throw Error("REPORT_DECREASE_REQUIRES_CORRECTION");
            }
            if (Number(e.Good) + Number(e.Defect) == Total(prior, "GOOD") + Total(prior, "DEFECT"))
                throw Error("EXEC_DUPLICATE_OBSERVATION");
        }
        return next;
    }

    private static void CheckMeters(ReleaseReservationShare[] shares, ProductionEvidenceV1 e,
        ProductionEvidenceV1? prior, decimal processed)
    {
        var limits = shares.Where(s => s.Limit.OccurrenceId == e.Scope.OccurrenceId).ToArray();
        if (limits.Length == 0 || limits.Length != e.Meters.Length ||
            limits.Count(s => s.Limit.Profile == "REL-UNIT-START-v1") > 1 ||
            limits.DistinctBy(s => s.Limit).Count() != limits.Length ||
            e.Meters.Any(m => m?.Limit == null) || e.Meters.DistinctBy(m => m.Limit).Count() != limits.Length)
            throw Error("EXEC_METER_UNPROVEN");
        foreach (var share in limits)
        {
            var limit = share.Limit;
            var measurement = e.Meters.SingleOrDefault(m => m.Limit == limit) ?? throw Error("EXEC_METER_UNPROVEN");
            var value = Number(measurement.Value);
            var old = prior?.Meters.Single(m => m.Limit == limit);
            if (Number(share.Granted) > Number(limit.Maximum) || value > Number(share.Granted) - Number(share.Released)
                || old != null && value < Number(old.Value) || value < Number(share.Covered)
                || limit.Profile is not ("REL-UNIT-START-v1" or "REL-QUANTITY-ENTRY-v1" or "REL-OPERATION-OCCURRENCE-v1")
                || limit.Profile != "REL-QUANTITY-ENTRY-v1" && decimal.Truncate(value) != value
                || limit.Profile == "REL-OPERATION-OCCURRENCE-v1" && value != 1
                || limit.Profile == "REL-UNIT-START-v1" && (value == 0 || old != null && value != Number(old.Value))
                || limit.Unit == e.Scope.Unit && limit.Profile is ("REL-UNIT-START-v1" or "REL-QUANTITY-ENTRY-v1") && value < processed
                || limit == shares[0].Limit && (limit.Unit != e.Scope.Unit ||
                    Number(share.Granted) != Number(e.Scope.To) - Number(e.Scope.From)))
                throw Error("MEASUREMENT_BUDGET_EXCEEDED");
        }
    }
}
