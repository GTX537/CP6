using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.Core.Services.ErpIntegration;
using static CP6.Core.Services.Erp.EstimateDraftRulesV2;
using static CP6.Core.Services.Erp.EstimateSheetPriceValuesV2;
using static CP6.Core.Services.ErpIntegration.CommercialCanonicalV1;

namespace CP6.Core.Services.Erp;

internal static class EstimateVersionRulesV2
{
    internal static DateTimeOffset Now(TimeProvider clock) =>
        DateTimeOffset.FromUnixTimeMilliseconds(clock.GetUtcNow().ToUnixTimeMilliseconds());

    internal static string Tag(EstimateVersionRefV2 v, long revision) =>
        $"\"EST-CONTROL:{v.EstimateId:D}:{v.VersionNo}:{revision}\"";

    internal static string HashWithout<T>(string domain, T data, string name) =>
        Digest(domain,JsonSerializer.SerializeToElement(data,CommercialCanonicalV1.Json),omitRoot:[name]);

    internal static string VersionDigest(EstimateVersionContentV2 version)
    {
        var body = JsonSerializer.SerializeToNode(version,CommercialCanonicalV1.Json)!;
        body["reference"]!.AsObject().Remove("digest");
        return Digest("EST-VERSION-2",body);
    }

    internal static string Business(EstimateVersionContentV2 v) =>
        Digest("EST-SEAL-2",new { v.Run,v.Model,v.PurposeNote,v.AcknowledgedAssumptions,v.AcknowledgedDisclosureDigest });

    internal static EstimateDisclosureV2 Disclosure(EstimateCalculationRunV2 run)
    {
        var missing = new List<EstimateUnknownV2>();
        if (run.Input.Product is null) missing.Add(new("product","产品尚未确定","Main.Product"));
        if (run.Input.Customer is null) missing.Add(new("customer","客户尚未确定","Main.BP"));
        if (run.Result.EngineeringReadiness == "UNKNOWN") missing.Add(new("engineering","工程来源待核实",null));
        var d = new EstimateDisclosureV2(run.Result.DeclaredMaterialIdentityIds.Order().ToArray(),
            run.Result.Exclusions.Where(x => x.Kind == "MATERIAL").Select(x => x.Id).Order().ToArray(),
            run.Result.Tiers.SelectMany(x => x.Lines).Where(x => x.UsageOrigin == "MANUAL_INPUT")
                .Select(x => x.LineId).Distinct().Order().ToArray(),missing.ToArray(),"");
        return d with { Digest = HashWithout("EST-DISCLOSURE-2",d,"digest") };
    }

    internal static EstimatePriceBindingRefV2[] Confirm(EstimatePriceBindingRefV2[]? actual, EstimatePriceBindingRefV2[] required)
    {
        if (actual is null || actual.Any(x => x is null) || !actual.OrderBy(x => x.BindingId)
            .SequenceEqual(required.OrderBy(x => x.BindingId))) throw Invalid("ASSUMPTION_SET_MISMATCH");
        return actual.OrderBy(x => x.BindingId).ToArray();
    }

    // 基于原版本及完整来源成员，草稿后来改稿不改变历史来源集合。
    internal static string Sources(EstimateCalculationRunV2 run, IEnumerable<EstimateCalculationGuardV2> guards) =>
        Digest("EST-READINESS-SOURCES-2",new { bindings = run.Bindings.Select(b => b.Reference).ToArray(),
            run.MainSource, sourceMembers = guards.OrderBy(g => g.Binding?.BindingId).ThenBy(g => g.Role,StringComparer.Ordinal)
                .ThenBy(g => g.Source.Id,StringComparer.Ordinal).Select(g => new
                { g.Binding,g.Source,g.Role,g.ControlVersion,g.MaterialCoverage }).ToArray() });

    internal static EstimateCalculationInputV2 FromRun(EstimateFullDraftV2 original, EstimateCalculationRunV2 run)
    {
        var input = new EstimateCalculationInputV2(original with { Body = run.Input, Bindings = run.Bindings, MainSource = run.MainSource });
        if (run.DraftRevision != original.DraftRevision || run.EstimateId != original.EstimateId ||
            input.Head.Model != run.Result.Model || input.Head.InputDigest != run.Reference.InputDigest ||
            !Data(input.Bindings).AsSpan().SequenceEqual(Data(run.Bindings)) || input.Head.IncompleteReasons.Length != 0)
            throw Failure("EST_MODEL_UNSUPPORTED",422);
        return input;
    }

    internal static void Decode(EstimateVersionOriginalV2 data, EstimateCalculationRunV2 run)
    {
        var v = data.Version;
        if (v.Model != run.Result.Model || v.Model.FormulaDigest != EstimateCalculationInputV2.FormulaDigest ||
            v.Model.FormulaVersion != EstimateCalculationInputV2.FormulaVersion || v.Model.SchemaVersion != "EST-GENERAL/2" ||
            v.Run != run.Reference || data.SourceSetDigest != Sources(run,data.Guards) ||
            v.AcknowledgedDisclosureDigest != v.Disclosure.Digest || !Data(Disclosure(run)).AsSpan().SequenceEqual(Data(v.Disclosure)) ||
            !Data(v.Body).AsSpan().SequenceEqual(Data(run.Input)) || !Data(v.Bindings).AsSpan().SequenceEqual(Data(run.Bindings)) ||
            !Data(v.Result).AsSpan().SequenceEqual(Data(run.Result)) ||
            !v.AcknowledgedAssumptions.SequenceEqual(run.Result.AssumptionBindings.OrderBy(x => x.BindingId)))
            throw Failure("EST_MODEL_UNSUPPORTED",422);
    }
}
