using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Entity.DomainModels.Plm;
using static CP6.Core.Services.Mes.QualityPolicyRules;
using static CP6.Core.Services.Mes.QualityEffectCoordinatesV1;

namespace CP6.Core.Services.Mes;

public sealed partial class QualityPolicyOwnerV1
{
    internal sealed record Mapped(QualityPolicyResolutionV1 Resolution, QualityTaskContextV1? Context)
    {
        internal string? OriginalDigest { get; init; }
    }
    private sealed record MappedPlan(QualityEffectMappingV1 Mapping, QualityPopulationV1 Population,
        QualityRangeV1[] Local, QualityRangeV1[] Canonical, QualityPolicyResolutionV1 Resolution, QualityFamilyCutV1 Cut);

    private static void ValidateMapping(QualityEffectMappingV1 map)
    {
        var source = map.Source;
        if (source == null || new[] { source.Producer, source.SourceKind, source.DocumentId, source.LineId, source.ExecutionKey,
                source.SourceVersion, map.PartKey }.Any(x => !EngineeringProductValuesV1.ValidText(x, 256) || x != x.Trim()) ||
            map.Revision <= 0 || !Evidence(map.SourceMapping) || !Evidence(map.EffectMapping) || !Evidence(map.AliasHead) ||
            !Evidence(map.Domain) || map.LocalUnit == null || map.CanonicalUnit == null ||
            map.Originals is not { Length: > 0 } || map.Originals.Any(r => !Evidence(r)) ||
            (map.OrdinaryPath == null) == (map.Deviation == null))
            throw Error("EFFECT_MAPPING_UNAVAILABLE");
        if (map.Deviation is { } path && (path.Reservation?.Intent == null || path.Reservation.Reservation == null ||
            path.Seals is not { Length: > 0 })) throw Error("DEV_CLAIM_NOT_CONFIRMED");
    }

    private static IEnumerable<EngineeringSourceRefV1?> MapReferences(QualityEffectMappingV1 map) =>
        map.Originals.Cast<EngineeringSourceRefV1?>().Append(map.SourceMapping)
            .Append(map.EffectMapping).Append(map.AliasHead).Append(map.Domain).Append(map.Conversion).Append(map.OrdinaryPath)
            .Append(map.Origin?.Source).Append(map.Origin?.Control)
            .Append(new(map.LocalUnit.Owner, map.LocalUnit.Id, map.LocalUnit.Version, map.LocalUnit.Digest))
            .Append(new(map.CanonicalUnit.Owner, map.CanonicalUnit.Id, map.CanonicalUnit.Version, map.CanonicalUnit.Digest));

    private async Task ReadMapEvidence(OperationsAccessV1 access, QualityEffectMappingV1 map, CancellationToken ct)
    {
        ValidateMapping(map);
        await ReadEvidence(access, Store(), MapReferences(map), ct);
        if (map.Deviation is { } path)
        {
            var claims = deviationClaims ?? throw Error("OWNER_PROTOCOL_NOT_READY");
            var lease = await fence.AcquireAsync(ct);
            var original = await claims.ReadForQualityAsync(db, lease, access, path.Reservation.Intent, ct);
            if (original == null || original.Receipt.Reservation != path.Reservation.Reservation ||
                !original.Receipt.Seals.ToHashSet().SetEquals(path.Seals)) throw Hidden();
        }
    }

    private async Task<Func<decimal, decimal>> Converter(OperationsAccessV1 access, QualityEffectMappingV1 map, CancellationToken ct)
    {
        if (map.LocalUnit == map.CanonicalUnit) return n => n;
        if (!Evidence(map.Conversion)) throw Error("UNIT_NOT_EXACT");
        var reader = await access.SourceAsync(OperationsOwnerV1.UomProfile, ct);
        var units = new UomProfileStoreV1(db);
        await units.Fence(false, ct);
        var from = await UomProfileOwnerV1.CurrentExact(reader, units, map.LocalUnit, ct);
        var to = await UomProfileOwnerV1.CurrentExact(reader, units, map.CanonicalUnit, ct);
        if (await UomProfileOwnerV1.CurrentBase(reader, units, from, ct) != await UomProfileOwnerV1.CurrentBase(reader, units, to, ct))
            throw Error("UNIT_NOT_EXACT");
        return value => decimal.Parse(UomProfileValuesV1.ConvertExact(Text(value), from.Profile, to.Profile),
            System.Globalization.CultureInfo.InvariantCulture);
    }

    private async Task ReadTaskEvidence(OperationsAccessV1 access, QualityTaskContextV1 task, CancellationToken ct)
    {
        await ReadMapEvidence(access, task.Mapping, ct);
        await ReadEvidence(access,Store(),task.PopulationEvidence,ct);
        await Requirements(access,Store(),task.Binding,false,ct);
        var cut = await ReadDirectory(access, new(task.Mapping.Domain,task.Mapping.Stage), task.DirectoryRevision, ct);
        if (Digest(cut) != task.DirectoryDigest) throw Hidden();
    }

    internal async Task<QualityResolutionOriginalV1?> ReadResolutionOriginalAsync(CP6Context transaction,OperationsAccessV1 caller,
        string digest,CancellationToken ct)
    {
        RequireParticipant(transaction,caller);
        try
        {
            var reader=await caller.SourceAsync(OperationsOwnerV1.Quality,ct);
            var lease=await fence.AcquireAsync(ct);
            caller.AtCommit(t=>fence.ValidateAsync(lease,t));
            var row=await CurrentStore().Context(digest,ct);
            if (row==null) return null;
            var saved=QualityPolicyStoreV1.Decode<QualityResolutionOriginalV1>(row.Body,row.Digest);
            await ReadTaskEvidence(reader,saved.Context,ct);
            foreach(var r in new[]{saved.Resolution.Policy,saved.Resolution.Plan,saved.Resolution.Ground}.OfType<QualityPolicyRefV1>())
                if ((await Read(reader,Store(),r.Id,r.Version,r.Revision,ct)).Reference!=r) throw Hidden();
            await ReadSamplingEvidence(reader,Store(),saved.Resolution,ct);
            return saved;
        }
        catch (OrderPriceCorrectionException e) when (OriginalNotVisible(e)) { return null; }
        catch (CP6.Core.Services.Sys.ScopeAuthorizationExceptionV1 e) when (e.Status is 403 or 404) { return null; }
    }

    private async Task<MappedPlan> PlanMapping(OperationsAccessV1 access, QualityPopulationV1 original,
        QualityEffectMappingV1 map, QualityRangeV1[] local, CancellationToken ct, bool createdWorkOrder = false)
    {
        await ReadMapEvidence(access, map, ct);
        var convert = await Converter(access, map, ct);
        var population = Population(original, map, convert);
        var localRanges = Normalize(local);
        var canonical = Image(map, localRanges, convert, original.UnitKind == "DISCRETE");
        if (!Covers(original.Ranges, canonical)) throw Error("SCOPE_NOT_COVERED");
        if (!Covers(population.Ranges, canonical)) throw Error("COORDINATE_NOT_AUTHORIZED");
        if (original.UnitKind == "DISCRETE")
        {
            // 连同全集签发证明检查每个原坐标；NONE/EXEMPT 也不能跳过源成员完整性。
            if (!CompleteMembers(original)) throw Error("INCOMPLETE_POPULATION");
            _ = PopulationMembers(original);
        }
        if (map.Deviation is { } deviation)
            await HoldQualityDeviationAsync(db,access,deviation,population.Binding.UseAuthorization,canonical,ct,createdWorkOrder);
        var key = new QualityFamilyKeyV1(map.Domain, map.Stage);
        var cut = await ReadDirectory(access, key, null, ct);
        if (cut.Unit != map.CanonicalUnit) throw Error("FAMILY_CURRENT_UNAVAILABLE");
        var resolution = await ResolveCurrent(access, Store(), population, ct, planned:true);
        return new(map,population,localRanges,canonical,resolution,cut);
    }

    internal async Task HoldQualityDeviationAsync(CP6Context transaction, OperationsAccessV1 caller,QualityDeviationPathV1 path,
        ReleaseUseRef? authorization,QualityRangeV1[] canonical,CancellationToken ct, bool createdWorkOrder = false)
    {
        RequireParticipant(transaction,caller);
        var claims=deviationClaims ?? throw Error("OWNER_PROTOCOL_NOT_READY");
        var lease=await fence.AcquireAsync(ct);
        var admission = createdWorkOrder
            ? await claims.HoldCreatedForAdmissionAsync(db,lease,path.Reservation,path.Seals,ct)
            : await claims.HoldForAdmissionAsync(db,lease,path.Reservation,path.Seals,ct);
        async Task Confirm(CancellationToken token)
        {
            var actual=await admission.ConfirmAsync(token);
            if (actual.Authorization!=authorization || !Covers([new(actual.ScopeFrom,actual.ScopeTo)],canonical))
                throw Error("DEV_CLAIM_SCOPE_MISMATCH");
        }
        await Confirm(ct);
        caller.AtCommit(Confirm);
    }

    private async Task<Mapped> MappedResolution(OperationsAccessV1 access, QualityPopulationV1 original,
        QualityEffectMappingV1 map, QualityRangeV1[] local, string? expected, bool registerRequired, CancellationToken ct)
    {
        var plan = await PlanMapping(access,original,map,local,ct);
        return await DecideMapping(access, plan, expected, registerRequired, ct);
    }

    private async Task<Mapped> DecideMapping(OperationsAccessV1 access, MappedPlan plan,
        string? expected, bool registerRequired, CancellationToken ct)
    {
        await CurrentStore().HoldDirectory(plan.Cut.Key,registerRequired,ct);
        await HoldCatalog(access,Store(),plan.Resolution.Catalog,ct);
        return await ApplyMapping(access,plan,expected,registerRequired,ct);
    }

    private async Task<Mapped> ApplyMapping(OperationsAccessV1 access, MappedPlan plan, string? expected,
        bool registerRequired, CancellationToken ct)
    {
        var (map,population,localRanges,canonical,resolution,cut) = plan;
        var key = cut.Key;
        var store = CurrentStore();
        var head = await store.Directory(key,null,ct);
        if (head == null || head.Digest != Digest(cut)) throw Error("EXPECTED_MISMATCH",409);
        if (resolution.Mode == "UNKNOWN") return new(resolution,null);
        var familyId = Digest(new { key.Domain.Owner, key.Domain.Id, key.Stage,
            policy = resolution.Policy, population.MemberSet, population = Normalize(population.Ranges) });
        QualityTaskContextV1 Context() => new(map, population.PopulationQuantity, Normalize(population.Ranges), localRanges,
            canonical, cut.Revision, Digest(cut), familyId,population.Binding,
            population.Members.Select(m=>m.Evidence).Append(population.Domain).Append(population.MemberSet)
                .Append(population.Lot).OfType<EngineeringSourceRefV1>().Distinct().ToArray());
        if (expected != null && Digest(Context()) != expected) throw Error("EXPECTED_MISMATCH", 409);
        if (resolution.Mode != "REQUIRED")
        {
            if (resolution.Ground == null) throw Error("GROUND_REQUIRED");
            if (HasOpen(cut,canonical))
                throw Error("FAMILY_OBLIGATION_OPEN");
        }
        if (registerRequired && !cut.Heads.Any(h => h.FamilyId == familyId))
        {
            var obligation = new QualityFamilyHeadV1(familyId, 1, null, resolution.Mode == "REQUIRED" ? "OPEN" : "REGISTERED_NO_TASK",
                Normalize(population.Ranges), map.SourceMapping, null,resolution.Mode=="REQUIRED"
                    ? [new(familyId,"REQUIRED_INSPECTION","OPEN",Normalize(population.Ranges),map.SourceMapping,null,[])] : []);
            cut = cut with { Revision = checked(cut.Revision + 1), Heads = cut.Heads.Append(obligation)
                .OrderBy(h => h.FamilyId, StringComparer.Ordinal).ToArray() };
            await store.Append(cut, access.ActorId, "QAP-RESOLVE", familyId, Digest(obligation),
                MainOwnerOperationJournalV1.Encode(map.SourceMapping), ct);
        }
        var context = Context();
        var originalDigest = registerRequired ? await store.SaveContext(context, resolution, ct) : null;
        return new(resolution, context) { OriginalDigest = originalDigest };
    }

    // 供采购与制造 Owner 从其原生 UoW 取得 TaskContext；登记逻辑待检义务与解析使用同一目录门。
    internal async Task<Mapped> ResolveMappedSourceAsync(CP6Context transaction, OperationsAccessV1 caller,
        EngineeringSourceRefV1 source, EngineeringSourceRefV1 expectedControl, string partKey, QualityRangeV1[] local,
        string? expectedContext, bool registerRequired, CancellationToken ct)
    {
        RequireParticipant(transaction, caller);
        CurrentStore().RequireSourcePrefix();
        var lease = await fence.AcquireAsync(ct);
        caller.AtCommit(t => fence.ValidateAsync(lease, t));
        await EngineeringBaselineSourceFenceV1.Begin(db, ct);
        var held = await HoldSourceMapping(caller,source,expectedControl,partKey,ct);
        return await MappedResolution(await caller.SourceAsync(OperationsOwnerV1.Quality, ct), held.SourceCut.Population,
            held.Mapping, local, expectedContext, registerRequired, ct);
    }

    private async Task<QualityMappedSourceCutV1> HoldSourceMapping(OperationsAccessV1 caller, EngineeringSourceRefV1 source,
        EngineeringSourceRefV1 expectedControl, string partKey, CancellationToken ct)
    {
        var registered = populations.Where(p => p.SourceOwner == source.Owner).Take(2).ToArray();
        if (registered.Length != 1 || registered[0] is not IQualityMappedSourceV1 adapter)
            throw Error("OWNER_PROTOCOL_NOT_READY");
        var held = await adapter.HoldMappingAsync(db, caller.ActorId, fence.EnvironmentId, runtime.EvidenceMode, source, partKey, ct);
        var observed=ValidateSourceMapping(held,source,expectedControl,partKey);
        var cutDigest=Digest(new{observed.SourceCut,observed.Mapping});
        caller.AtCommit(async token =>
        {
            var replay=await adapter.HoldMappingAsync(db,caller.ActorId,fence.EnvironmentId,runtime.EvidenceMode,source,partKey,token);
            var current=ValidateSourceMapping(replay,source,expectedControl,partKey);
            if (Digest(new{current.SourceCut,current.Mapping})!=cutDigest) throw Error("EXPECTED_MISMATCH",409);
        });
        return observed;
    }

    private QualityMappedSourceCutV1 ValidateSourceMapping(QualityMappedSourceCutV1? held,EngineeringSourceRefV1 source,
        EngineeringSourceRefV1 expectedControl,string partKey)
    {
        if (held?.SourceCut is not { } cut || !ReferenceEquals(held.Transaction, db.Database.CurrentTransaction) ||
            cut.Source != source || cut.Control != expectedControl ||
            cut.TenantId != db.CurrentTenantId || cut.EnvironmentId != fence.EnvironmentId || cut.Mode != runtime.EvidenceMode ||
            held.Mapping.PartKey != partKey) throw Error("QAP_SOURCE_UNAVAILABLE");
        var origin=new QualityMapOriginV1(source,expectedControl);
        if (held.Mapping.Origin!=null && held.Mapping.Origin!=origin) throw Error("QAP_SOURCE_MISMATCH");
        return held with {Mapping=held.Mapping with {Origin=origin}};
    }
}
