using System.Text;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using static CP6.Core.Services.Plm.EngineeringProductValuesV1;

namespace CP6.Core.Services.Plm;

public sealed partial class EngineeringSourceCheckService
{
    private static void ValidateOperations(EngineeringCheckOperationInputV1[]? operations)
    {
        if (operations == null) return;
        if (operations.Length > 1000) throw Error("ENGINEERING_CHECK_OPERATIONS_INVALID", 400);
        var occurrences = new HashSet<(EngineeringSourceRefV1, Guid)>();
        foreach (var input in operations)
        {
            if (input == null || input.OccurrenceId == Guid.Empty || !occurrences.Add((input.Routing, input.OccurrenceId))
                || input.Associations == null || input.Associations.Length > 100)
                throw Error("ENGINEERING_CHECK_OPERATIONS_INVALID", 400);
            EngineeringRoutingValuesV1.Ref(input.Routing);
            ControlledDocumentValuesV1.Ref(input.Document);
            var tools = new HashSet<EngineeringSourceRefV1>();
            foreach (var link in input.Associations)
            {
                if (link?.Tool?.Owner != ToolSpecificationStoreV1.Owner || link.Tool.Id == Guid.Empty || !ValidDigest(link.Tool.Digest)
                    || !tools.Add(link.Tool) || link.Association?.Owner != ToolAssociationStoreV1.Owner || link.Association.Id == Guid.Empty
                    || !ValidDigest(link.Association.Digest)) throw Error("ENGINEERING_CHECK_TOOL_BINDING_INVALID", 400);
                Revision(link.Tool.Version);
                Revision(link.Association.Version);
            }
        }
    }

    private static string Original<T>(T value) => Encoding.UTF8.GetString(EngineeringProductStoreV1.Encode(value));

    private async Task BindOperation(OperationsAccessV1 root, Observation o, string routePath, string path,
        EngineeringRevisionSnapshotV1 revision, EngineeringRoutingSnapshotV1 route, RoutingOperationV1 step,
        EngineeringCheckOperationInputV1 input, CancellationToken ct)
    {
        if (!revision.Draft.Components.Any(x => x.Kind == "ROUTING" && x.Applicability == "APPLIES" && x.SourceRef == input.Routing)
            || !revision.Draft.Components.Any(x => x.Kind == "DOCUMENT" && x.Applicability == "APPLIES" && x.SourceRef == input.Document)
            || input.Associations.Any(x => !step.Tools.Contains(x.Tool)))
            throw Error("OPERATION_INPUT_COMPOSITION_MISMATCH", 422);
        var product = route.Body.ProductRef;
        var docAccess = await root.SourceAsync(OperationsOwnerV1.ControlledDocument, ct);
        var document = await documents.ReviewSource(docAccess, input.Document, true, ct);
        if (document.Body.ProductRef != product || document.Body.RevisionOrigin.Id != revision.Reference.Id)
            throw Error("OPERATION_DOCUMENT_MISMATCH", 422);
        if (!document.IsCurrent) throw Error("OPERATION_DOCUMENT_CHANGED", 412);
        if (document.State != "APPROVED" || document.Missing!.Length > 0)
            throw Error("OPERATION_DOCUMENT_APPROVAL_REQUIRED", 503);
        o.Pin(path + "/document", input.Document, "cp6_controlled_document_v1", document.OriginalJson,
            new { document.Reference, document.State, document.ContentStatus }, [], held: true);
        var coverage = new Dictionary<string, EngineeringSourceRefV1>
        {
            ["CONTROLLED_DOCUMENT_OWNER_REQUIRED"] = input.Document
        };
        var resolved = new Dictionary<string, EngineeringSourceRefV1>();
        var allTools = true;
        foreach (var tool in step.Tools)
        {
            var toolPath = path + "/tools/" + tool.Id;
            var spec = await new ToolSpecificationOwnerV1(db, owner).HoldForEngineeringCheck(root, tool, product, ct);
            var native = spec.Source.Reference;
            o.Pin(toolPath + "/native", new(native.Owner, native.Id, native.Version, native.Digest),
                "cp6_plate_mold_source_v1", spec.Source.OriginalJson, new { native, spec.Source.CurrentNativeRowVersion }, [], held: true);
            var link = input.Associations.SingleOrDefault(x => x.Tool == tool);
            if (link != null)
            {
                if (!await Attempt(root, o, toolPath + "/association",
                    (a, t) => PinAssociation(a, o, toolPath, link, product, input, revision.Draft.Configuration?.Reference, t), ct, link.Association))
                {
                    allTools = false;
                    continue;
                }
            }
            resolved[toolPath] = link?.Association ?? tool;
        }
        if (step.Tools.Length > 0 && allTools) coverage["TOOL_APPROVAL_AND_PHYSICAL_QUALIFICATION_REQUIRED"] = route.Reference;

        var catalogues = route.InputValidation!.Catalogues.Where(x => x.OccurrenceId == step.OccurrenceId).ToArray();
        var allResources = step.Resources.Length > 0;
        foreach (var resource in step.Resources)
        {
            var catalogue = catalogues.SingleOrDefault(x => x.Reference.Id == resource.Id && x.Reference.Kind == resource.Kind);
            if (catalogue?.State is not ("APPROVED" or "CATALOGUE_VERIFIED")) { allResources = false; continue; }
            var capability = await new ResourceCapabilityOwnerV1(db, owner).Source(root, catalogue.Reference, true, ct);
            if (capability.Body.Source != resource || capability.Missing.Any(code => code != "RESOURCE_QUALIFICATION_REQUIRED"))
                throw Error("OPERATION_CAPABILITY_MISMATCH", 412);
            var r = catalogue.Reference;
            var source = new EngineeringSourceRefV1(r.Owner, r.Id, r.Version, r.Digest);
            resolved[path + "/resources/" + r.Id] = source;
            resolved[path + "/capabilities/" + r.Kind + "/" + r.Id] = source;
        }
        if (allResources) coverage["RESOURCE_QUALIFICATION_REQUIRED"] = route.Reference;

        // 只消解当前工序、当前提供者已覆盖的原生缺项。原 pin 永远保留提供者原判。
        for (var i = 0; i < o.Items.Count; i++)
        {
            var item = o.Items[i];
            if (item.State != "UNKNOWN") continue;
            var code = item.Code.Split(':', 2);
            EngineeringSourceRefV1? proof;
            if (item.Path == routePath && code.Length == 2 && code[1] == step.OccurrenceId.ToString()
                && coverage.TryGetValue(code[0], out proof)
                || code.Length == 1 && code[0] is ("RESOURCE_QUALIFICATION_REQUIRED" or "TOOL_APPROVAL_AND_PHYSICAL_QUALIFICATION_REQUIRED")
                && resolved.TryGetValue(item.Path, out proof))
                o.Items[i] = new(item.Path, "PASS", "EXACT_OPERATION_TECHNICAL_SOURCE", "已固定工序技术输入；现场资格另行判定。", proof);
        }
        var occurrence = step.OccurrenceId.ToString();
        var unresolved = o.Items.Any(item => item.State is ("BLOCK" or "UNKNOWN")
            && (item.Path.StartsWith(path + "/", StringComparison.Ordinal)
                || item.Path == routePath && item.Code.Split(':', 3).ElementAtOrDefault(1) == occurrence));
        if (!unresolved)
            o.Item(path, "PASS", "EXACT_OPERATION_INPUT", "工序、受控文档和所选工具关联均按准确版本参加检查。", route.Reference);
    }

    private async Task PinAssociation(OperationsAccessV1 root, Observation o, string toolPath,
        EngineeringCheckToolBindingV1 link, EngineeringProductRefV1 product, EngineeringCheckOperationInputV1 input,
        EngineeringRevisionRefV1? configuration, CancellationToken ct)
    {
        var held = await new ToolAssociationOwnerV1(db, owner).HoldForEngineeringCheck(root, link, product,
            input.Routing, input.OccurrenceId, configuration, ct);
        o.Pin(toolPath + "/association", link.Association, "cp6_tool_association_v1", Original(new { held.Subject, held.Application }),
            new { held.Application.RoundId, held.Application.Generation, held.Application.BodyDigest }, [], held: true);
        var physical = held.Subject.Physical;
        o.Pin(toolPath + "/instance", new(physical.Owner, physical.Id, physical.Version, physical.Digest), "cp6_tool_instance_v1",
            Original(new { reference = physical, status = held.Instance.Source.GetProperty("status").GetInt32(),
                held.Instance.ObservedNativeRowVersion, held.Instance.ObservedAt }), physical, [], held: true);
        foreach (var receipt in new[] { held.Engineering, held.Physical })
        {
            var r = receipt.NativeReceipt;
            o.Pin(toolPath + "/association/" + receipt.Role, new(r.Owner, r.Id, r.Version, r.Digest), receipt.ContractId,
                Original(new { receipt.NativeReceipt, receipt.RoundId, receipt.ControlRevision, receipt.Generation, receipt.SubjectDigest,
                    receipt.QueryDigest, receipt.SchemaRevision, receipt.SchemaDigest, receipt.OwnerAdoptionRef, receipt.Decision }),
                new { receipt.NativeReceipt, receipt.RoundId, receipt.QueryDigest }, [], held: true);
        }
    }
}
