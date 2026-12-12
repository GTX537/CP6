using System.Text.Json;
using CP6.Core.Services.ErpIntegration;
using static CP6.Core.Services.Erp.EstimateDraftRulesV2;

namespace CP6.Core.Services.Erp;

internal static class EstimateDraftCopyRulesV2
{
    internal static EstimateDraftBindingV2 CreateBinding(Guid root, Guid id, string kind, string knowledge,
        EstimatePriceSourceRefV2? source, JsonElement value, EstimateDraftDependenciesV2? roles,
        EstimatePaperCoverageEvidenceV2? coverage, string selector,
        EstimateMaterialCoverageV2? materialCoverage = null, string? ownerWatermark = null)
    {
        var digest = materialCoverage is null && ownerWatermark is null
            ? CommercialCanonicalV1.Digest("EST-BINDING-2", new { root, id, kind, knowledge, source, value, roles, coverage, selector })
            : CommercialCanonicalV1.Digest("EST-BINDING-2",
                new { root, id, kind, knowledge, source, value, roles, coverage, selector, materialCoverage, ownerWatermark });
        return new(new(id, digest), kind, knowledge, source, value, roles, coverage, selector, materialCoverage, ownerWatermark);
    }

    internal static EstimateFullDraftV2 Create(EstimateFullDraftV2 original, Guid id, string targetBase,
        EstimateDraftParentV2 parent, EstimateDraftMainLinkV2? main)
    {
        var source = original.Bindings.ToDictionary(x => x.Reference.BindingId);
        var copied = new Dictionary<Guid, EstimateDraftBindingV2>();
        var visiting = new HashSet<Guid>();
        var processes = original.Body.Processes.ToDictionary(x => x.ProcessId, _ => Guid.NewGuid());
        var materials = original.Body.Materials.ToDictionary(x => x.MaterialId, _ => Guid.NewGuid());
        var originalBody = original.Body;
        var selectorBody = originalBody with
        {
            Customer = Rebind(originalBody.Customer), Product = Rebind(originalBody.Product),
            Currency = Rebind(originalBody.Currency), OutputUnit = Rebind(originalBody.OutputUnit)
        };
        var selector = Selector(selectorBody);
        var body = selectorBody with
        {
            Materials = originalBody.Materials.Select(x => x with
            {
                MaterialId = materials[x.MaterialId],
                Identity = x.Identity with { MaterialBinding = Rebind(x.Identity.MaterialBinding) },
                Position = x.Position is null ? null : x.Position with
                {
                    ProcessId = Mapped(processes, x.Position.ProcessId), UsageBinding = Rebind(x.Position.UsageBinding)
                }
            }).ToArray(),
            Processes = originalBody.Processes.Select(x => x with
            { ProcessId = processes[x.ProcessId], RoutingStep = Rebind(x.RoutingStep) }).ToArray(),
            CostLines = originalBody.CostLines.Select(x => x with
            {
                LineId = Guid.NewGuid(), ProcessId = Mapped(processes, x.ProcessId), MaterialId = Mapped(materials, x.MaterialId),
                MeasureUnit = Rebind(x.MeasureUnit)!, Usage = Rebind(x.Usage),
                Rate = Rebind(x.Rate, selector), Factor = Rebind(x.Factor, selector)
            }).ToArray()
        };
        foreach (var binding in original.Bindings)
            Rebind(binding.Reference, selector);
        var bindings = copied.Values.ToArray();
        return new(id, 1, original.LegalEntityKey, targetBase, body, bindings, main, parent, Validate(body, bindings));

        EstimatePriceBindingRefV2? Rebind(EstimatePriceBindingRefV2? reference, string? rateSelector = null)
        {
            if (reference is null) return null;
            if (!source.TryGetValue(reference.BindingId, out var binding) || binding.Reference != reference ||
                !visiting.Add(reference.BindingId)) throw Invalid("EST_BINDING_DEPENDENCY_INVALID");
            if (!copied.TryGetValue(reference.BindingId, out var copy))
            {
                var roles = binding.Roles;
                var reconnected = roles is null ? null : new EstimateDraftDependenciesV2(
                    Rebind(roles.Currency), Rebind(roles.MeasureUnit), Rebind(roles.OutputUnit),
                    Rebind(roles.Material), Rebind(roles.Usage), Rebind(roles.Engineering));
                // 值只保留原生资料。签署原件与当前可用性必须按新根重新取得。
                copy = CreateBinding(id, Guid.NewGuid(), binding.Kind, "UNKNOWN", binding.Source,
                    binding.Value, reconnected, null, rateSelector ?? "");
                copied.Add(reference.BindingId, copy);
            }
            visiting.Remove(reference.BindingId);
            return copy.Reference;
        }
    }

    private static Guid? Mapped(Dictionary<Guid, Guid> ids, Guid? id) =>
        id is Guid old ? ids[old] : null;
}
