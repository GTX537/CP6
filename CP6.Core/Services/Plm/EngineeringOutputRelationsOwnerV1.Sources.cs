using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using static CP6.Core.Services.Plm.EngineeringProductValuesV1;
using static CP6.Core.Services.Plm.EngineeringOutputRelationsValuesV1;

namespace CP6.Core.Services.Plm;
public sealed partial class EngineeringOutputRelationsOwnerV1
{
    private sealed record SourcesV1(EngineeringManufacturingSnapshotV1 Manufacturing,Dictionary<Guid, EngineeringSourceRefV1> InputItems,
        EngineeringRoutingSnapshotV1 Routing,string Fingerprint,EngineeringSourcePinV1[] Pins,string[] Missing,string[] Downstream,Guid[] Authors);
    // Only these exact legacy placeholders have relation-level professional coverage here.
    // Physical qualification, applicability/substitution and document process gates remain explicit.
    private static bool RelationPlaceholder(string value)
    {
        var code=value.Split(':').First(x=>x is not ("EBOM" or "MBOM" or "ROUTING"));
        return code is "FORMAL_RELATION_SET_PROOFS_REQUIRED" or "MAPPING_PROFESSIONAL_EVIDENCE_REQUIRED"
            or "OUTPUT_SPECIFICATION_PROOF_REQUIRED" or "OUTPUT_RELATION_PROOF_REQUIRED" or "QUANTITY_APPLICATION_REVIEW_REQUIRED"
            or "NO_INPUT_BASIS_REQUIRED" or "RELATION_BASIS_REQUIRED"
            or "CONFIGURATION_APPLICABILITY_REVIEW_REQUIRED" or "MANUFACTURING_MAPPING_REVIEW_REQUIRED" or "MANUFACTURING_VIEW_OWNER_REQUIRED";
    }
    private static bool LaterQualification(string value)
    {
        var code=value.Split(':').First(x=>x is not ("EBOM" or "MBOM" or "ROUTING"));
        return code is "RESOURCE_REQUIRED" or "RESOURCE_QUALIFICATION_REQUIRED" or "TOOL_APPROVAL_AND_PHYSICAL_QUALIFICATION_REQUIRED"
            or "CONTROLLED_DOCUMENT_OWNER_REQUIRED" or "ROUTING_REVIEW_AND_FREEZE_REQUIRED"
            or "SUBSTITUTION_APPROVAL_REQUIRED";
    }
    private Task<SourcesV1> Sources(OperationsAccessV1 root, EngineeringOutputRelationsBodyV1 body, bool held, CancellationToken ct)
        => root.ReadEngineeringSources((access, token) => ReadSources(access, body, held, token), ct);

    private async Task<SourcesV1> ReadSources(OperationsAccessV1 root,EngineeringOutputRelationsBodyV1 body,bool held,CancellationToken ct)
    {
        Body(body);var m=await new EngineeringManufacturingOwnerV1(db,owner,quality).Source(root,body.Manufacturing,ct);var b=m.Body;
        var boms=new EngineeringBomOwnerV1(db,owner,quality);
        var e=await boms.Source(root,b.EbomRef,b.RevisionOrigin.Id,b.ProductRef,"EBOM",false,ct);
        var mb=await boms.Source(root,b.MbomRef,b.RevisionOrigin.Id,b.ProductRef,"MBOM",false,ct);
        var r=await new EngineeringRoutingOwnerV1(db,owner,quality).Source(root,b.RoutingRef,b.RevisionOrigin.Id,b.ProductRef,false,ct);
        if(!body.Inputs.Select(x=>x.OccurrenceId).Order().SequenceEqual(mb.Body.Occurrences.Select(x=>x.OccurrenceId).Order())
            || !body.Outputs.Select(x=>x.OccurrenceId).Order().SequenceEqual(b.Outputs.Select(x=>x.OutputOccurrenceId).Order()))throw Error("OUTPUT_RELATIONS_COMPLETE_OCCURRENCES_REQUIRED",422);
        // A revision origin is an immutable authoring parent; composition can legitimately advance
        // that revision. Consumers independently match the candidate's current configuration.
        var noMaterialInputs=mb.Body.Occurrences.Length==0 && b.Outputs.Length>0 && b.Outputs.All(x=>x.InputOccurrenceIds.Length==0)
            && b.Outputs.Any(x=>x.FromOutputOccurrenceIds.Length==0 && body.Outputs.Single(p=>p.OccurrenceId==x.OutputOccurrenceId).NoInputDocument!=null);
        var missing=m.Missing!.Where(x=>x!="REVISION_SOURCE_CHANGED" && !RelationPlaceholder(x) && !LaterQualification(x)
            && !(noMaterialInputs && x is "EBOM:OCCURRENCES_REQUIRED" or "MBOM:OCCURRENCES_REQUIRED")).ToList();
        var downstream=m.Missing!.Where(LaterQualification).ToArray();
        if(!m.IsCurrent)missing.Add("MANUFACTURING_SOURCE_CHANGED");
        var revisions=new EngineeringRevisionStoreV1(db);await revisions.Fence(false,ct);
        var candidate=await revisions.Read(b.RevisionOrigin.Id,null,ct);
        if(candidate.Draft.Configuration?.Reference!=b.ConfigurationRef || candidate.Draft.ProductRef!=b.ProductRef)
            missing.Add("OUTPUT_RELATIONS_CONFIGURATION_SOURCE_CHANGED");
        if(missing.Count!=0 && (b.ConfigurationRef==null || b.Outputs.Any(x=>x.ProductRef==null || x.GeneratingOperationOccurrenceId==null)))
            throw Error("OUTPUT_RELATIONS_GRAPH_INCOMPLETE",422);
        // Closure must be real even for a saved draft. A missing proof may remain draft, but
        // unknown edges/configuration identities cannot produce a closed wire contract.
        if(missing.Any(x=>x.StartsWith("UNMAPPED_",StringComparison.Ordinal) || x.StartsWith("UNUSED_",StringComparison.Ordinal)
            || x.Contains("OCCURRENCE_MISSING",StringComparison.Ordinal) || x.Contains("OPERATION_MISSING",StringComparison.Ordinal)
            || x.StartsWith("OUTPUT_INPUT_MISSING",StringComparison.Ordinal) || x.StartsWith("INTERMEDIATE_",StringComparison.Ordinal)
            || x.StartsWith("OUTPUT_FLOW_",StringComparison.Ordinal) || x.StartsWith("OUTPUT_CONFIGURATION_",StringComparison.Ordinal)
            || x=="PRIMARY_PRODUCT_OUTPUT_REQUIRED"))throw Error("OUTPUT_RELATIONS_GRAPH_INCOMPLETE",422);
        var pins=new List<EngineeringSourcePinV1>();
        if (e.Body.SiteRef != null && e.Body.SiteRef != b.SiteRef)
            missing.Add("OUTPUT_RELATIONS_EBOM_SITE_MISMATCH");
        void Pin(string path,EngineeringSourceRefV1 reference,string schema,string original,object watermark,IEnumerable<string> findings)
        {
            var f=findings.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            pins.Add(new(path,reference,reference.Owner,schema,"NATIVE_SAME_UOW_RECHECK",Hash(Bytes(watermark)),original,f));
        }
        Pin("manufacturing",m.Reference,"cp6_engineering_manufacturing_v1",m.OriginalJson,new{m.Reference,m.IsCurrent},m.Missing!.Where(x=>x!="REVISION_SOURCE_CHANGED"));
        Pin("ebom",e.Reference,"cp6_engineering_bom_v1",e.OriginalJson,new{e.Reference,e.IsCurrent},e.Missing!);
        Pin("mbom",mb.Reference,"cp6_engineering_bom_v1",mb.OriginalJson,new{mb.Reference,mb.IsCurrent},mb.Missing!);
        Pin("routing",r.Reference,"cp6_engineering_routing_v1",r.OriginalJson,new{r.Reference,r.IsCurrent},r.Missing!);
        // Composition-only revision changes do not rewrite configuration identity. A real
        // configuration change does invalidate the relation even before a consumer checks it.
        var parent = candidate.Reference == b.RevisionOrigin ? candidate : await revisions.Read(b.RevisionOrigin.Id, Revision(b.RevisionOrigin.Version), ct);
        var configuration = parent.Draft.Configuration;
        if (configuration == null || configuration.Reference != b.ConfigurationRef)
            throw Error("OUTPUT_RELATIONS_CONFIGURATION_REQUIRED", 422);
        var config = configuration.Reference;
        Pin("configuration", new(config.Owner, config.Id, config.Version, config.Digest), "cp6_engineering_configuration_v1",
            System.Text.Encoding.UTF8.GetString(Bytes(new { reference = config, configuration })), new { candidate.Draft.Configuration?.Reference, candidate.Draft.ProductRef },
            missing.Where(x => x == "OUTPUT_RELATIONS_CONFIGURATION_SOURCE_CHANGED"));
        if (configuration.Input.Applicability != "APPLIES" || configuration.Input.RuleRef == null
            || configuration.OptionCheck?.Status != "OPTIONS_VALIDATED" || configuration.OptionCheck.RuleRef != configuration.Input.RuleRef)
            missing.Add("OUTPUT_RELATIONS_CONFIGURATION_NOT_QUALIFIED");
        // 各组成的编制父版可以不同，但其固定的配置身份必须相同。
        foreach (var origin in new[] { e.Body.RevisionOrigin, mb.Body.RevisionOrigin, r.Body.RevisionOrigin }.Distinct().Where(origin => origin != parent.Reference))
        {
            var member = origin == candidate.Reference ? candidate : await revisions.Read(origin.Id, Revision(origin.Version), ct);
            if (member.Reference != origin || member.Draft.Configuration?.Reference != config)
                missing.Add("OUTPUT_RELATIONS_MEMBER_CONFIGURATION_MISMATCH:" + origin.Version);
        }
        foreach (var bom in new[] { e, mb })
            if (bom.Body.MaterialScope != null && !bom.MaterialConfigurationQualified)
                missing.Add("OUTPUT_RELATIONS_BOM_CONFIGURATION_NOT_QUALIFIED:" + bom.Body.Kind);
        var selected = SelectedOperations(r.Body.Operations, configuration, missing);
        foreach (var id in b.Mappings.SelectMany(map => map.OperationOccurrenceIds)
            .Concat(b.Outputs.Select(output => output.GeneratingOperationOccurrenceId!.Value))
            .Concat(r.Body.Operations.Where(op => selected.Contains(op.OccurrenceId)).SelectMany(op => op.DependsOn)).Distinct())
            if (!selected.Contains(id)) missing.Add("OUTPUT_RELATIONS_OPERATION_NOT_SELECTED:" + id);
        var selectedRoute = r with { Body = r.Body with { Operations = r.Body.Operations.Where(op => selected.Contains(op.OccurrenceId)).ToArray() } };
        async Task Spec(string path,EngineeringSourceRefV1 reference,EngineeringProductRefV1 product)
        {
            var q=await quality.Source(root,reference,product,held,ct);
            using var original=JsonDocument.Parse(q.OriginalSourceJson??throw Error("QUALITY_SPEC_ORIGINAL_UNAVAILABLE",503));
            var specification=JsonSerializer.Deserialize<QualitySpecificationBodyV1>(original.RootElement.GetProperty("body"),EngineeringProductStoreV1.Json)!;
            var f=q.Missing.ToList();if(specification.Site!=b.SiteRef)f.Add("QUALITY_SPEC_SITE_MISMATCH");
            missing.AddRange(f.Select(x=>path+":"+x));
            Pin(path,reference,"cp6_quality_specification_v1",q.OriginalSourceJson,new{q.Control,q.Approval,q.Availability,q.RequirementsDigest},f);
        }
        async Task<bool> Document(string path,EngineeringSourceRefV1 reference)
        {
            var v=await documents.ReviewSource(await root.SourceAsync(OperationsOwnerV1.ControlledDocument,ct),reference,held,ct);
            var f=v.Missing!.ToList();if(!v.IsCurrent)f.Add("DOCUMENT_SOURCE_CHANGED");if(v.State!="APPROVED")f.Add("DOCUMENT_APPROVAL_REQUIRED");
            if(v.Body.ProductRef!=b.ProductRef)f.Add("DOCUMENT_PRODUCT_MISMATCH");
            missing.AddRange(f.Select(x=>path+":"+x));Pin(path,reference,"cp6_controlled_document_v1",v.OriginalJson,new{v.IsCurrent,v.State,v.ContentStatus},f);
            return f.Count == 0;
        }
        var inputItems = new Dictionary<Guid, EngineeringSourceRefV1>();
        var rows = mb.Body.Occurrences.ToDictionary(row => row.OccurrenceId);
        var operationsByInput = b.Mappings.Select(map => (map.MbomOccurrenceIds, Operations: map.OperationOccurrenceIds.ToHashSet()))
            .SelectMany(map => map.MbomOccurrenceIds.Select(input => (input, map.Operations))).ToLookup(edge => edge.input, edge => edge.Operations);
        foreach (var output in b.Outputs)
        {
            var operation = output.GeneratingOperationOccurrenceId!.Value;
            foreach (var input in output.InputOccurrenceIds)
                if (!operationsByInput[input].Any(allowed => allowed.Contains(operation)) ||
                    rows[input].RoutingOccurrenceId is { } fixedOperation && fixedOperation != operation)
                    missing.Add("OUTPUT_RELATIONS_INPUT_OPERATION_MISMATCH:" + output.OutputOccurrenceId + ":" + input);
        }
        var mappings = new Dictionary<(EngineeringMappingRefV1, EngineeringSourceRefV1), EngineeringMappingVersionV1>();
        foreach(var p in body.Inputs.OrderBy(x=>x.OccurrenceId))
        {
            var item = rows[p.OccurrenceId].ItemRef ?? throw Error("OUTPUT_RELATIONS_NATIVE_ITEM_REVISION_REQUIRED", 422);
            if (item.Owner == BusinessOwner)
            {
                var reference = p.ItemMapping ?? throw Error("OUTPUT_RELATIONS_NATIVE_ITEM_REVISION_REQUIRED", 422);
                if (!mappings.TryGetValue((reference, item), out var mapping))
                {
                    var access = await root.SourceAsync(OperationsOwnerV1.Product, ct);
                    mapping = await EngineeringProductMappingService.ReadProductMappingAsync(db, access, reference, item, ct);
                    mappings.Add((reference, item), mapping);
                }
                var findings = new List<string>();
                if (!mapping.CanAdoptIdentitySite || mapping.ConfirmedIdentitySite?.SiteRef != b.SiteRef || b.SiteRef == null)
                    findings.Add("OUTPUT_RELATIONS_ITEM_MAPPING_NOT_QUALIFIED");
                if (mapping.ConfirmedTechnicalScope is { } technical && technical.ConfigurationRef != config)
                    findings.Add("OUTPUT_RELATIONS_ITEM_CONFIGURATION_MISMATCH");
                if (!mb.MaterialConfigurationQualified) findings.Add("OUTPUT_RELATIONS_BOM_CONFIGURATION_NOT_QUALIFIED");
                var engineering = mapping.Candidate.EngineeringRef;
                item = new(engineering.Owner, engineering.Id, engineering.Version, engineering.Digest);
                var path = "inputMappings/" + p.OccurrenceId;
                missing.AddRange(findings.Select(code => path + ":" + code));
                Pin(path, new(reference.Owner, reference.Id, reference.Version, reference.Digest), "cp6_engineering_product_v1",
                    mapping.OriginalJson, new { mapping.Reference, mapping.CanAdoptIdentitySite, mapping.ConfirmedTechnicalScope }, findings);
                missing.Remove("MBOM:ITEM_TECHNICAL_REVISION_REQUIRED:" + p.OccurrenceId);
            }
            else if (item.Owner != EngineeringProductValuesV1.Owner || p.ItemMapping != null)
                throw Error("OUTPUT_RELATIONS_ITEM_MAPPING_INVALID", 422);
            inputItems.Add(p.OccurrenceId, item);
            await Spec("inputs/"+p.OccurrenceId,p.Specification,new(item.Owner,item.Id,item.Version,item.Digest));
        }
        foreach(var p in body.Outputs.OrderBy(x=>x.OccurrenceId))
        {
            var output=b.Outputs.Single(x=>x.OutputOccurrenceId==p.OccurrenceId);
            await Spec("outputs/"+p.OccurrenceId,p.Specification,output.ProductRef!);
            await Document("relationEvidence/"+p.OccurrenceId,p.RelationDocument);
            var noInput=output.InputOccurrenceIds.Length==0 && output.FromOutputOccurrenceIds.Length==0;
            if(noInput!=(p.NoInputDocument!=null))throw Error("OUTPUT_RELATIONS_NO_INPUT_PROOF_INVALID",422);
            if(p.NoInputDocument!=null)await Document("noInputBasis/"+p.OccurrenceId,p.NoInputDocument);
        }
        var proofs = (body.MappingProofs ?? []).ToDictionary(proof => proof.MapId);
        if (proofs.Keys.Except(b.Mappings.Select(map => map.MapId)).Any())
            throw Error("OUTPUT_RELATIONS_MAPPING_PROOFS_INVALID", 422);
        var approvedMaps = new HashSet<Guid>();
        foreach (var proof in proofs.Values)
            if (await Document("mappingEvidence/" + proof.MapId, proof.Document)) approvedMaps.Add(proof.MapId);
        var engineeringRows = e.Body.Occurrences.ToDictionary(row => row.OccurrenceId);
        var technicalSources = engineeringRows.ToDictionary(pair => pair.Key, pair => pair.Value.ItemRef);
        var inputProofs = body.Inputs.ToDictionary(proof => proof.OccurrenceId);
        var sourceMaps = b.Mappings.SelectMany(map => map.EbomOccurrenceIds.Select(id => (id, map))).ToLookup(pair => pair.id, pair => pair.map);
        foreach (var map in b.Mappings)
            if (proofs.TryGetValue(map.MapId, out var proof) && proof.ItemMappings is { } identities
                && (map.Kind != "EXCLUDE" || identities.Any(identity => !map.EbomOccurrenceIds.Contains(identity.OccurrenceId)
                    || engineeringRows[identity.OccurrenceId].ItemRef?.Owner != BusinessOwner)))
                throw Error("OUTPUT_RELATIONS_MAPPING_PROOFS_INVALID", 422);
        foreach (var row in e.Body.Occurrences.Where(row => row.ItemRef?.Owner == BusinessOwner))
        {
            // 只沿已登记的映射边采用相同经营原件的唯一工程映射，任何歧义都保留工程位置缺项。
            var matching = sourceMaps[row.OccurrenceId].SelectMany(map => map.MbomOccurrenceIds)
                .Where(id => rows[id].ItemRef == row.ItemRef && inputProofs[id].ItemMapping != null)
                .Select(id => inputProofs[id].ItemMapping!)
                .Concat(sourceMaps[row.OccurrenceId].Where(map => map.Kind == "EXCLUDE" && approvedMaps.Contains(map.MapId))
                    .SelectMany(map => proofs[map.MapId].ItemMappings ?? [])
                    .Where(identity => identity.OccurrenceId == row.OccurrenceId).Select(identity => identity.ItemMapping))
                .Distinct().ToArray();
            if (matching.Length != 1 || !e.MaterialConfigurationQualified) continue;
            var reference = matching[0];
            if (!mappings.TryGetValue((reference, row.ItemRef!), out var mapping))
            {
                mapping = await EngineeringProductMappingService.ReadProductMappingAsync(db,
                    await root.SourceAsync(OperationsOwnerV1.Product, ct), reference, row.ItemRef!, ct);
                mappings.Add((reference, row.ItemRef!), mapping);
            }
            if (!mapping.CanAdoptIdentitySite || b.SiteRef == null || mapping.ConfirmedIdentitySite?.SiteRef != b.SiteRef
                || mapping.ConfirmedTechnicalScope is { } technical && technical.ConfigurationRef != config) continue;
            var item = mapping.Candidate.EngineeringRef;
            technicalSources[row.OccurrenceId] = new(item.Owner, item.Id, item.Version, item.Digest);
            missing.Remove("EBOM:ITEM_TECHNICAL_REVISION_REQUIRED:" + row.OccurrenceId);
            Pin("ebomItemMappings/" + row.OccurrenceId, new(reference.Owner, reference.Id, reference.Version, reference.Digest),
                "cp6_engineering_product_v1", mapping.OriginalJson, new { mapping.Reference, mapping.CanAdoptIdentitySite, mapping.ConfirmedTechnicalScope }, []);
        }
        foreach (var map in b.Mappings.OrderBy(map => map.MapId))
        {
            var sourceItems = map.EbomOccurrenceIds.Select(id => technicalSources[id]).ToHashSet();
            var targetItems = map.MbomOccurrenceIds.Select(id => inputItems[id]).ToHashSet();
            if (!proofs.ContainsKey(map.MapId) && (map.Kind != "MAP" || !sourceItems.SetEquals(targetItems)))
                missing.Add("OUTPUT_RELATIONS_MAPPING_EVIDENCE_REQUIRED:" + map.MapId);

            if (map.Kind == "MAP")
            {
                var from = map.EbomOccurrenceIds.Select(id => engineeringRows[id].UnitRef).Distinct().ToArray();
                var to = map.MbomOccurrenceIds.Select(id => rows[id].UnitRef).Distinct().ToArray();
                if (from.Length == 1 && to.Length == 1 && from[0] == to[0]) continue;
                // 多种单位需要逐组列出对应关系，材料与几何间的转换不能靠拟定系数。
                if (from.Length != 1 || to.Length != 1 || from[0] == null || to[0] == null || catalogue == null)
                { missing.Add("OUTPUT_RELATIONS_CONVERSION_OWNER_REQUIRED:" + map.MapId); continue; }
                var units = await root.SourceAsync(OperationsOwnerV1.UomProfile, ct);
                var conversion = (await catalogue.ReadConversionOwnedAsync(units, new(from[0]!, to[0]!, RequireCurrent: false), ct)).Evidence;
                if (conversion == null || !conversion.IsCurrent)
                { missing.Add("OUTPUT_RELATIONS_CONVERSION_OWNER_REQUIRED:" + map.MapId); continue; }
                var unit = conversion.From.Reference;
                var evidence = new { from = conversion.From.OriginalJson, to = conversion.To.OriginalJson, basis = conversion.Base.OriginalJson };
                Pin("mappingUnits/" + map.MapId, new(unit.Owner, unit.Id, unit.Version, unit.Digest), "cp6_uom_profile_v1",
                    System.Text.Encoding.UTF8.GetString(Bytes(evidence)), new { conversion.From.Reference, target = conversion.To.Reference, basis = conversion.Base.Reference }, []);
            }
        }
        var fingerprint=Hash(Bytes(pins));
        if(held && missing.Count>0)throw Error("OUTPUT_RELATIONS_SOURCES_INCOMPLETE",422);
        return new(m,inputItems,selectedRoute,fingerprint,pins.ToArray(),missing.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray(),downstream,
            new[]{m.ActorId,e.ActorId,mb.ActorId,r.ActorId}.Distinct().ToArray());
    }
    private static HashSet<Guid> SelectedOperations(RoutingOperationV1[] operations, EngineeringConfigurationDraftV1 configuration, List<string> missing)
    {
        var selected = operations.Where(op => op.AlternativeGroup == null).Select(op => op.OccurrenceId).ToHashSet();
        foreach (var group in operations.Where(op => op.AlternativeGroup != null).GroupBy(op => op.AlternativeGroup))
        {
            var matches = group.Where(op => op.Alternative is { } alternative && alternative.Rule == configuration.Input.RuleRef
                && configuration.Input.Options.Any(value => ConfigurationRuleValuesV1.Same(value, alternative.When))).ToArray();
            if (matches.Length != 1 || matches[0].Applicability != "APPLIES")
            {
                missing.Add("OUTPUT_RELATIONS_OPERATION_SELECTION_UNRESOLVED:" + group.Key);
                continue;
            }
            selected.Add(matches[0].OccurrenceId);
            foreach (var op in group.Where(op => op.OccurrenceId != matches[0].OccurrenceId))
                missing.Remove("ROUTING:APPLICABILITY_OWNER_REQUIRED:" + op.OccurrenceId);
        }
        return selected;
    }
    private void FinalSources(OperationsAccessV1 root,EngineeringOutputRelationsBodyV1 body,SourcesV1 observed,bool held)
    {
        root.AtCommit(async t=>{
            var current=await root.EngineeringFinalObservation((a,token)=>Sources(a,body,held,token),t);
            if(current.Fingerprint!=observed.Fingerprint || !current.Missing.SequenceEqual(observed.Missing))throw Error("OUTPUT_RELATIONS_SOURCES_CHANGED_AT_COMMIT",412);
        });
    }
    internal async Task<OutputRelationsViewV1> Source(OperationsAccessV1 root,EngineeringSourceRefV1 reference,bool hold,CancellationToken ct)
    {
        Ref(reference,EngineeringOutputRelationsValuesV1.Owner);var a=await root.SourceAsync(OperationsOwnerV1.EngineeringOutputRelations,ct);
        var s=await Store(a,false,ct);var view=await View(a,s,reference.Id,Revision(reference.Version),ct);
        if(view.Version.Reference!=reference)throw Error("OUTPUT_RELATIONS_REFERENCE_CHANGED",412);
        if(hold)
        {
            if(view.Missing.Length!=0)throw Error("OUTPUT_RELATIONS_NOT_CURRENT_QUALIFIED",412);
            var current=await Sources(a,view.Version.Original.Body,true,ct);FinalSources(a,view.Version.Original.Body,current,true);
            a.AtCommit(async t=>{if((await s.Control(reference.Id,t)).Reference!=view.ControlReference)throw Error("OUTPUT_RELATIONS_CONTROL_CHANGED",412);});
        }
        return view;
    }
    internal async Task<OutputRelationsViewV1> HoldExact(OperationsAccessV1 root,EngineeringSourceRefV1 reference,EngineeringSourceRefV1 control,CancellationToken ct)
    {
        var view=await Source(root,reference,true,ct);if(view.ControlReference!=control)throw Error("OUTPUT_RELATIONS_CONTROL_CHANGED",412);return view;
    }
}
