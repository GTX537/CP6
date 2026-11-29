using System.Text.Json;
using CP6.Core.Services.Integration;
using static CP6.Core.Services.Plm.EngineeringProductValuesV1;

namespace CP6.Core.Services.Plm;
public sealed partial class EngineeringSourceCheckService
{
    private async Task OutputRelations(OperationsAccessV1 root,Observation o,EngineeringSourceRefV1 reference,
        EngineeringRevisionSnapshotV1 revision,CancellationToken ct)
    {
        if(outputRelations==null || !outputRelations.Owns(db))throw Error("OUTPUT_RELATIONS_PARTICIPANT_REQUIRED",503);
        var view=await outputRelations.Source(root,reference,false,ct);var original=view.Version.Original;
        var m=JsonSerializer.Deserialize<EngineeringManufacturingStoredV1>(original.ManufacturingOriginal,EngineeringProductStoreV1.Json)
            ??throw Error("OUTPUT_RELATIONS_ORIGINAL_UNAVAILABLE",503);
        var missing=view.Missing.ToList();
        if(original.RevisionOrigin.Id!=revision.Reference.Id || original.Product!=revision.Draft.ProductRef
            || m.Body.ConfigurationRef!=revision.Draft.Configuration?.Reference)missing.Add("OUTPUT_RELATIONS_CANDIDATE_MISMATCH");
        var expected=new[]{("EBOM",m.Body.EbomRef),("MBOM",m.Body.MbomRef),("ROUTING",m.Body.RoutingRef)};
        var members = revision.Draft.Components.Where(component => component.Applicability == "APPLIES"
            && component.Kind is "EBOM" or "MBOM" or "ROUTING").ToArray();
        if (members.Length != expected.Length || expected.Any(pair => members.Count(x => x.Kind == pair.Item1 && x.SourceRef == pair.Item2) != 1))
            missing.Add("OUTPUT_RELATIONS_COMPOSITION_MISMATCH");
        var product = original.Product;
        var primary = new EngineeringSourceRefV1(product.Owner, product.Id, product.Version, product.Digest);
        if (revision.Draft.Components.Any(component => component.Kind == "PRODUCT" && component.Applicability == "APPLIES" && component.SourceRef != primary))
            missing.Add("OUTPUT_RELATIONS_PRIMARY_PRODUCT_MISMATCH");
        // This original includes the separate wire bytes/digest, manufacturing quantities,
        // exact native specifications/documents and current professional control identity.
        var sourceOriginal=System.Text.Encoding.UTF8.GetString(EngineeringOutputRelationsValuesV1.Bytes(new{
            schema="Main.Plm.EngineeringOutputRelationsSource/1",versionReference=view.Version.Reference,versionOriginalJson=view.Version.OriginalJson,
            view.ControlReference,view.Control,view.Policy,view.Qualification}));
        o.Pin("outputRelations",reference,"Main.Plm.EngineeringOutputRelationsSource/1",sourceOriginal,
            new{view.ControlReference,qualification=view.Qualification?.Reference,view.Missing,view.DownstreamMissing},missing, held: missing.Count == 0);
        if(missing.Count!=0)return;
        await outputRelations.HoldExact(root,reference,view.ControlReference,ct);
        var refs=expected.Select(x=>x.Item2).ToHashSet();
        var mappedFindings = new HashSet<(string Path, string Code)>();
        foreach (var member in members.Where(member => member.Kind is "EBOM" or "MBOM"))
        {
            var path = "components/" + member.OccurrenceId;
            var prefix = member.Kind == "EBOM" ? "ebomItemMappings/" : "inputMappings/";
            foreach (var pin in original.Sources.Where(pin => pin.Path.StartsWith(prefix, StringComparison.Ordinal)))
            {
                var id = pin.Path[prefix.Length..];
                mappedFindings.Add((path, "ITEM_TECHNICAL_REVISION_REQUIRED:" + id));
                mappedFindings.Add((path + "/occurrences/" + id + "/item", "ITEM_TECHNICAL_REVISION_REQUIRED"));
            }
        }
        for(var i=0;i<o.Items.Count;i++)
        {
            var item=o.Items[i];var code=item.Code.Split(':')[0];
            var mappedItem = mappedFindings.Contains((item.Path, item.Code));
            if (mappedItem || item.Source!=null && refs.Contains(item.Source) && (code is "MANUFACTURING_MAPPING_REVIEW_REQUIRED" or "MANUFACTURING_VIEW_OWNER_REQUIRED" or "QUANTITY_APPLICATION_REVIEW_REQUIRED"
                || code=="OCCURRENCES_REQUIRED" && original.Body.Inputs.Length==0))
                o.Items[i]=new(item.Path,"PASS","EXACT_OUTPUT_RELATIONS_QUALIFICATION",mappedItem
                    ? "逐位置采用同一现场的准确物料映射与工程规格。"
                    : "Independent professional confirmation covers this exact manufacturing mapping and quantity original",reference);
        }
        // MBOM 引用的路线仍须在后继评审及冻结事务复核。此处只核同一候选的技术输入。
        var routing = members.Single(x => x.Kind == "ROUTING");
        var routePath = "components/" + routing.OccurrenceId;
        var routeRef = routing.SourceRef!;
        var routePin = o.Sources.SingleOrDefault(x => x.Path == routePath && x.Reference == routeRef);
        var boundPaths = o.Items.Where(x => x.Code == "EXACT_OPERATION_INPUT" && x.Source == routeRef)
            .Select(x => x.Path).ToHashSet(StringComparer.Ordinal);
        var hasBoundRoute = routePin != null && Stored<EngineeringRoutingStoredV1>(routePin).Body.Operations is { Length: > 0 } steps
            && steps.All(step => boundPaths.Contains(routePath + "/operations/" + step.OccurrenceId));
        if (hasBoundRoute)
        {
            for (var i = 0; i < o.Items.Count; i++)
                if (o.Items[i] is { Code: "ROUTING_REVIEW_AND_FREEZE_REQUIRED", Source: var source } && source == m.Body.MbomRef)
                    o.Items[i] = new(o.Items[i].Path, "NOT_APPLICABLE", "FINAL_ROUTING_REVIEW_AT_FREEZE",
                        "本次只提供准确路线及组成的检查输入，评审和冻结在后继事务执行。", routeRef);
        }
        foreach (var gap in view.DownstreamMissing)
        {
            var parts = gap.Split(':', 2);
            var covered = parts.Length == 2 && hasBoundRoute && (parts[0] == "MBOM" && parts[1] == "ROUTING_REVIEW_AND_FREEZE_REQUIRED"
                || parts[0] == "ROUTING" && routePin!.Findings.Contains(parts[1])
                    && !o.Items.Any(item => item.Path == routePath && item.Code == parts[1]));
            o.Item("outputRelations/downstream", covered ? "PASS" : "UNKNOWN", gap,
                covered ? "准确工艺原件与逐工序技术证明已在本次检查共同复核。" : "", covered ? routeRef : reference);
        }
    }
}
