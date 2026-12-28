using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Space;
using CP6.Entity.DomainModels.Wms;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Core.Services.Wms;

public sealed partial class SpaceTargetDefinitionService(CP6Context db, OperationsOwnerV1 owner, LocationDraftOwnerV1 initializer)
    : ILocationAdoptionDecisionsV1
{
    internal const string DefinitionOwner = "Main.Wms.SpaceTargetDefinition.v1";
    internal const string MappingOwner = "Main.Wms.SpaceTargetMapping.v1";
    private const string Contract = "WMS-SPACE-TARGET/1";
    private const int MaxMembers = 2000;
    private SpaceTargetDefinitionStoreV1 Store => new(db);

    public Task<SpaceTargetDefinitionV1[]> ListAsync(Guid warehouse, int page = 1, CancellationToken ct = default)
    {
        if (page < 1 || page > int.MaxValue / 50) throw Invalid();
        return Execute(false, async (access, t) =>
        {
            var scope = await ReadScope(access, warehouse, t);
            var targets = await Store.Catalogue(warehouse, (page - 1) * 50, t);
            foreach (var target in targets) await Disclose(access, scope, target, t);
            return targets;
        }, ct);
    }

    public Task<SpaceTargetDefinitionV1> ReadAsync(Guid warehouse, Guid target, long? version = null, CancellationToken ct = default) =>
        Execute(false, async (access, t) =>
        {
            var scope = await ReadScope(access, warehouse, t);
            var definition = await Store.Definition(target, version, t) ?? throw Hidden();
            await Disclose(access, scope, definition, t);
            return definition;
        }, ct);

    public Task<SpaceTargetDefinitionV1> PublishAsync(Guid warehouse, Guid target, SpaceTargetPublishV1 request,
        CancellationToken ct = default)
    {
        var input = Normalize(target, request);
        return Command(warehouse, input.OperationId, Encode(new { warehouse, target, input }), async (access, scope, t) =>
        {
            var edit = await access.ActionAsync(OperationsOwnerV1.Warehouse, "edit", t);
            await edit.RequireMaster("warehouses", warehouse, t);
            edit.RequireWarehouseHierarchyControl(scope.Warehouse);
            edit.AtCommit(async token => { await edit.RequireMaster("warehouses", warehouse, token); });

            var current = await Store.Definition(target, null, t);
            if (current != null) await Disclose(access, scope, current, t);

            var site = await WarehouseSite(access, scope, t);
            var anchors = input.Mappings.Where(m => m.OperationalLocationId.HasValue)
                .Select(m => m.OperationalLocationId!.Value).Distinct().ToArray();
            var history = await Store.MemberHistory(input.MemberIds, anchors, t);
            await DiscloseAnchors(scope, input.Mappings, t);
            if (current?.Definition != input.ExpectedDefinition) throw Error("SPACE_TARGET_STALE", 412);
            foreach (var historical in history.Where(h => h.WarehouseId != warehouse))
                await Disclose(access, scope, historical, t);
            await RequireDisjointHead(target, input.MemberIds, history, t);
            var mappings = Allocate(target, input.Mappings, history);
            var revision = current == null ? 1 : checked(SpaceTargetDefinitionStoreV1.Revision(current.Definition) + 1);
            var body = new SpaceTargetDefinitionStoreV1.DefinitionBody(
                warehouse, site.Reference, target, current?.Definition, input.MemberIds, mappings);
            var saved = await Store.Append(input.OperationId, revision, body, t);
            return new(input.OperationId, saved, null);
        }, result => result.Definition, ct);
    }

    public Task<SpaceTargetPrecheckV1> CheckAsync(Guid warehouse, Guid target, SpaceTargetPrecheckCommandV1 request,
        CancellationToken ct = default)
    {
        if (request == null || request.OperationId == Guid.Empty || request.Action is not ("ADOPT" or "STOP")
            || !ValidReference(request.Definition, DefinitionOwner) || request.Definition.Id != target)
            throw Invalid();
        var input = request with { MemberIds = NormalizeMembers(request.MemberIds, allowEmpty: true) };
        return Command(warehouse, input.OperationId, Encode(new { warehouse, target, input }), async (access, scope, t) =>
        {
            var definition = await ExactDefinition(access, scope, input.Definition, t);
            var current = await Store.Definition(target, null, t);
            if (current != null && current.Definition != definition.Definition)
                await Disclose(access, scope, current, t);
            var result = new SpaceTargetPrecheckV1(input.OperationId, warehouse, target, definition.Definition, input.Action, "UNKNOWN", null, []);
            if (current?.Definition != definition.Definition)
                result = result with { State = "STALE" };
            else if (input.MemberIds.SequenceEqual(definition.MemberIds))
            {
                var evidence = await Observe(access, scope, definition, input.Action, t);
                if (evidence != null)
                {
                    var cut = Cut(definition, input.Action, evidence);
                    var members = evidence.Members.Select(member =>
                    {
                        var digest = Digest(Encode(new { tenant = db.CurrentTenantId, input.Action, definition.Definition, cut, member }));
                        // 同一定义、同一已提交截点和同一成员重用原 Mapping 决定身份。
                        var operation = new Guid(Convert.FromHexString(digest[..32]));
                        return member with { MappingDecision = new(MappingOwner, operation, "1", digest) };
                    }).ToArray();
                    result = result with { State = "READY", CutDigest = cut, Members = members };
                }
            }
            await Store.Store(result, t);
            return new(input.OperationId, null, result);
        }, result => result.Precheck, ct);
    }

    public Task<SpaceTargetPrecheckV1> CurrentPrecheckAsync(Guid warehouse, Guid target, Guid operation,
        CancellationToken ct = default) => Execute(false, async (access, t) =>
    {
        var scope = await ReadScope(access, warehouse, t);
        await Store.Hold(t);
        var original = await Store.Precheck(operation, null, t) ?? throw Hidden();
        if (original.WarehouseId != warehouse || original.TargetId != target) throw Hidden();
        var current = await IsCurrent(access, scope, original, t);
        return !current && original.State == "READY" ? original with { State = "STALE" } : original;
    }, ct);

    public Task<SpaceTargetOperationV1> OperationAsync(Guid warehouse, Guid operation, CancellationToken ct = default) =>
        Execute(false, async (access, t) =>
        {
            var scope = await ReadScope(access, warehouse, t);
            var journal = new MainOwnerOperationJournalV1(db);
            var original = await journal.Read(DefinitionOwner, operation, t) ?? throw Hidden();
            return await DiscloseOperation(access, scope, operation, original, t);
        }, ct);

    Task<LocationAdoptionDecisionV1?> ILocationAdoptionDecisionsV1.ReadOwnedAsync(OperationsAccessV1 access,
        EngineeringSourceRefV1 decision, bool forEffect, CancellationToken ct) =>
        ReadDecisionAsync(access, decision, forEffect, snapshot: false, ct);

    // 发布预览只披露已提交的历史决定，仍核全仓、定义和成员。不得以它证明当前可采用。
    internal Task<LocationAdoptionDecisionV1?> ReadPreviewDecisionAsync(OperationsAccessV1 access,
        EngineeringSourceRefV1 decision, CancellationToken ct) =>
        ReadDecisionAsync(access, decision, forEffect: false, snapshot: true, ct);

    private async Task<LocationAdoptionDecisionV1?> ReadDecisionAsync(OperationsAccessV1 access,
        EngineeringSourceRefV1 decision, bool forEffect, bool snapshot, CancellationToken ct)
    {
        access.RequireLocationTransaction(db, write: forEffect);
        if (!ValidReference(decision, MappingOwner)) return null;
        try
        {
            if (!snapshot || forEffect || access.HoldsWriteFence ||
                db.Database.CurrentTransaction?.GetDbTransaction().IsolationLevel != System.Data.IsolationLevel.Serializable)
                await Store.Hold(ct);
            var precheck = await Store.Precheck(null, decision.Id, ct);
            if (precheck is not { State: "READY", Action: "ADOPT" }) return null;
            var scope = await ReadScope(access, precheck.WarehouseId, ct, forAdoption: true);
            var definition = await ExactDefinition(access, scope, precheck.Definition, ct);
            var member = precheck.Members.SingleOrDefault(m => m.MappingDecision == decision);
            if (member == null || (forEffect && !await IsCurrent(access, scope, precheck, ct))) return null;
            return AdoptionDecision(definition, member);
        }
        catch (OrderPriceCorrectionException e) when (Concealed(e)) { return null; }
    }

    // 采用 Owner 在写入首个成员前锁定整份前检，再按成员返回顺序交给现有初始化参加者。
    internal async Task<ILocationAdoptionDecisionsV1> PinAdoptionOwnedAsync(OperationsAccessV1 access,
        Guid warehouse, Guid target, Guid operation, string cutDigest, CancellationToken ct)
    {
        access.RequireLocationTransaction(db, write: true);
        return await Visible<ILocationAdoptionDecisionsV1>(async () =>
        {
            var scope = await ReadScope(access, warehouse, ct, forAdoption: true);
            await Store.Hold(ct);
            var original = await Store.Precheck(operation, null, ct) ?? throw Hidden();
            if (original.WarehouseId != warehouse || original.TargetId != target) throw Hidden();
            var definition = await ExactDefinition(access, scope, original.Definition, ct);
            if (original.Action != "ADOPT" || original.CutDigest != cutDigest || !await IsCurrent(access, scope, original, ct))
                throw Error("SPACE_TARGET_STALE", 412);
            var decisions = original.Members.ToDictionary(m => m.MappingDecision!, m => AdoptionDecision(definition, m));
            return new PinnedAdoption(this, access.ActorId, db.Database.CurrentTransaction!.TransactionId,
                await EvidenceStamp(ct), decisions);
        });
    }

    private sealed class PinnedAdoption(SpaceTargetDefinitionService service, Guid actor, Guid transaction,
        string evidenceStamp, IReadOnlyDictionary<EngineeringSourceRefV1, LocationAdoptionDecisionV1> decisions)
        : ILocationAdoptionDecisionsV1
    {
        public async Task<LocationAdoptionDecisionV1?> ReadOwnedAsync(OperationsAccessV1 access,
            EngineeringSourceRefV1 decision, bool forEffect, CancellationToken ct)
        {
            var context = service.Context;
            access.RequireLocationTransaction(context, write: forEffect);
            if (access.ActorId != actor || context.Database.CurrentTransaction!.TransactionId != transaction
                || await service.EvidenceStamp(ct) != evidenceStamp) return null;
            return decisions.GetValueOrDefault(decision);
        }
    }

    private CP6Context Context => db;

    private LocationAdoptionDecisionV1 AdoptionDecision(SpaceTargetDefinitionV1 definition, SpaceTargetMemberEvidenceV1 member)
    {
        var decision = member.MappingDecision!;
        var plan = member.PlannedCreation;
        var creation = member.Mode == "CREATE" && plan != null
            ? new LocationDraftCommandV1(decision.Id, "", plan.DepartmentId,
                member.HierarchyPolicy!.Version, member.HierarchyRevision!, plan.Code, null, plan.ParentLocationId, plan.Level, null)
            : null;
        return new(decision.Id, definition.TargetId, db.CurrentTenantId, definition.WarehouseId,
            definition.SiteId, member.SourceLocationId, member.OperationalLocationId, decision, creation,
            member.OperationalPredecessor?.LocationEtag, member.OperationalPredecessor?.BusinessRevision);
    }

    private async Task<bool> IsCurrent(OperationsAccessV1 access, ReadAuthority scope, SpaceTargetPrecheckV1 original,
        CancellationToken ct)
    {
        var recorded = await ExactDefinition(access, scope, original.Definition, ct);
        var current = await Store.Definition(recorded.TargetId, null, ct);
        if (current != null && current.Definition != recorded.Definition)
            await Disclose(access, scope, current, ct);
        if (original.State != "READY" || current?.Definition != recorded.Definition) return false;
        var evidence = await Observe(access, scope, recorded, original.Action, ct);
        return evidence != null && Cut(recorded, original.Action, evidence) == original.CutDigest;
    }

    private async Task<SpaceTargetDefinitionV1> ExactDefinition(OperationsAccessV1 access, ReadAuthority scope,
        EngineeringSourceRefV1 reference, CancellationToken ct)
    {
        var definition = await Store.Definition(reference.Id, SpaceTargetDefinitionStoreV1.Revision(reference), ct);
        if (definition?.Definition != reference) throw Hidden();
        await Disclose(access, scope, definition, ct);
        return definition;
    }

    private Task<T> Execute<T>(bool write, Func<OperationsAccessV1, CancellationToken, Task<T>> body, CancellationToken ct) =>
        Visible(() => owner.Owns(db)
            ? owner.ExecuteAsync(OperationsOwnerV1.Location, "query", write, body, ct)
            : throw Unavailable());

    private Task<T> Command<T>(Guid warehouse, Guid operation, byte[] input,
        Func<OperationsAccessV1, ReadAuthority, CancellationToken, Task<SpaceTargetOperationV1>> append,
        Func<SpaceTargetOperationV1, T?> select, CancellationToken ct) where T : class =>
        EngineeringIterationService.RetrySerialization(() => Execute(true, async (access, t) =>
        {
            var scope = await ReadScope(access, warehouse, t);
            await Store.Hold(t);
            var journal = new MainOwnerOperationJournalV1(db);
            var original = await journal.Read(DefinitionOwner, operation, t);
            if (original != null)
            {
                var recovered = await DiscloseOperation(access, scope, operation, original, t);
                if (!Matches(original, input)) throw Error("ORIGINAL_OPERATION_INPUT_CONFLICT", 409);
                return select(recovered) ?? throw Unavailable();
            }

            var value = await append(access, scope, t);
            var target = value.Definition?.TargetId ?? value.Precheck!.TargetId;
            await journal.Store(DefinitionOwner, Contract, operation, access.ActorId, input, value, [target],
                new { action = value.Definition != null ? "PUBLISH" : value.Precheck!.Action, warehouse, target,
                    definition = value.Definition?.Definition ?? value.Precheck!.Definition, cut = value.Precheck?.CutDigest }, t);
            return select(value) ?? throw Unavailable();
        }, ct), ct);

    private async Task<SpaceTargetOperationV1> DiscloseOperation(OperationsAccessV1 access, ReadAuthority scope,
        Guid operation, Original original, CancellationToken ct)
    {
        if (original.Actor != access.ActorId || original.Contract != Contract || original.State != "COMMITTED")
            throw Hidden();
        var result = JsonSerializer.Deserialize<SpaceTargetOperationV1>(original.Result) ?? throw Unavailable();
        var reference = result.Definition?.Definition ?? result.Precheck?.Definition;
        if (result.OperationId != operation || reference == null || !original.Objects.SequenceEqual([reference.Id]))
            throw Hidden();
        await ExactDefinition(access, scope, reference, ct);
        return result;
    }

    private sealed record ReadAuthority(Warehouse Warehouse, OperationsAccessV1 Locations, bool ForAdoption)
    {
        internal EngineeringSiteChoiceV1? Site { get; set; }
    }

    private async Task<ReadAuthority> ReadScope(OperationsAccessV1 outer, Guid warehouse, CancellationToken ct,
        bool forAdoption = false)
    {
        outer.RequireLocationTransaction(db);
        var locations = await outer.SourceAsync(OperationsOwnerV1.Location, ct);
        var warehouses = await outer.SourceAsync(OperationsOwnerV1.Warehouse, ct);
        async Task<Warehouse> Require(CancellationToken t)
        {
            var scoped = (Warehouse)await warehouses.RequireMaster("warehouses", warehouse, t);
            if (!await locations.HasWholeLocationReadRange(scoped, t)) throw Hidden();
            return scoped;
        }
        var row = await Require(ct);
        outer.AtCommit(async t => { await Require(t); });
        return new(row, locations, forAdoption);
    }

    private async Task<EngineeringSiteChoiceV1> WarehouseSite(OperationsAccessV1 outer, ReadAuthority scope, CancellationToken ct)
    {
        if (scope.Site != null) return scope.Site;
        var siteId = await db.Database.SqlQuery<Guid>($"""
            SELECT site_id AS "Value" FROM cp6_warehouse_draft_v1.warehouses
            WHERE tenant_id={db.CurrentTenantId} AND id={scope.Warehouse.Id}
            """).SingleOrDefaultAsync(ct);
        var legacy = siteId == Guid.Empty;
        if (legacy) siteId = await ReadLegacySite(scope.Warehouse, ct);
        var site = await PhysicalSiteIdentityReaderV1.ReadOwnedAsync(
            db, await outer.SourceAsync(OperationsOwnerV1.PhysicalSite, ct), siteId, ct, forWmsTargetAdoption: scope.ForAdoption);
        if (legacy && await ReadLegacySite(scope.Warehouse, ct) != siteId) throw Hidden();
        return scope.Site = site;
    }

    private async Task<Guid> ReadLegacySite(Warehouse warehouse, CancellationToken ct)
    {
        // 只确认 Site Owner 已配置的显式原关系。旧发布的 SiteCode 回退不能作为正式映射。
        var ids = await db.Space_Sites.AsNoTracking().Where(s => s.TenantId == db.CurrentTenantId && !s.IsDeleted
            && s.WarehouseCd != null && s.WarehouseCd != "" && s.WarehouseCd == warehouse.WarehouseCd)
            .Select(s => s.Id).Take(2).ToArrayAsync(ct);
        return ids.Length == 1 ? ids[0] : throw Hidden();
    }

    private async Task Disclose(OperationsAccessV1 access, ReadAuthority scope, SpaceTargetDefinitionV1 definition, CancellationToken ct)
    {
        if (scope.Warehouse.Id != definition.WarehouseId
            || (await WarehouseSite(access, scope, ct)).Reference.Id != definition.SiteId) throw Hidden();
        await DiscloseAnchors(scope, definition.Mappings, ct);
    }

    private async Task DiscloseAnchors(ReadAuthority scope, SpaceTargetMappingV1[] mappings, CancellationToken ct)
    {
        var ids = mappings.SelectMany(m => new[]
            { m.Mode == "REUSE_EXISTING" ? m.OperationalLocationId : null, m.PlannedCreation?.ParentLocationId })
            .OfType<Guid>().Distinct().ToArray();
        if (ids.Length == 0) return;
        var authorized = await scope.Locations.MasterLocations(ct, includeInitialization: true);
        if (await authorized.CountAsync(l => l.WarehouseCd == scope.Warehouse.WarehouseCd && ids.Contains(l.Id), ct) != ids.Length)
            throw Hidden();
    }

    private static SpaceTargetMappingV1[] Allocate(Guid target, SpaceTargetMappingV1[] mappings,
        SpaceTargetDefinitionV1[] history)
    {
        // 未解歧的候选从未形成正式锚，不阻断之后发布唯一的更正决定。
        static IEnumerable<SpaceTargetMappingV1> UniqueMappings(SpaceTargetDefinitionV1 d)
        {
            var anchors = d.Mappings.ToLookup(m => m.OperationalLocationId);
            return d.Mappings.GroupBy(m => m.SourceLocationId).Where(g => g.Count() == 1)
                .Select(g => g.Single()).Where(m => anchors[m.OperationalLocationId].Count() == 1);
        }
        var oldMappings = history.SelectMany(UniqueMappings).ToArray();
        var old = oldMappings.Where(m => m.OperationalLocationId.HasValue)
            .ToLookup(m => m.SourceLocationId, m => m.OperationalLocationId!.Value);
        var previousAllocations = history.Where(d => d.TargetId == target).SelectMany(UniqueMappings)
            .Where(m => m.Mode == "CREATE").ToLookup(m => m.SourceLocationId, m => m.OperationalLocationId!.Value);
        var allocated = new Dictionary<Guid, Guid>();
        var result = new List<SpaceTargetMappingV1>(mappings.Length);
        foreach (var mapping in mappings)
        {
            var previous = old[mapping.SourceLocationId].Distinct().ToArray();
            if (previous.Length > 1) throw Error("SPACE_TARGET_MAPPING_UNRESOLVED", 409);
            var savedAllocation = previousAllocations[mapping.SourceLocationId].FirstOrDefault();
            if (savedAllocation == Guid.Empty && !allocated.TryGetValue(mapping.SourceLocationId, out savedAllocation))
                savedAllocation = Guid.NewGuid();
            var anchor = mapping.OperationalLocationId ?? savedAllocation;
            if ((previous.Length == 1 && anchor != previous[0])
                || oldMappings.Any(m => m.OperationalLocationId == anchor && m.SourceLocationId != mapping.SourceLocationId))
                throw Error("SPACE_TARGET_ANCHOR_CONFLICT", 409);
            allocated[mapping.SourceLocationId] = anchor;
            result.Add(mapping with { OperationalLocationId = anchor });
        }
        return result.ToArray();
    }

    private async Task RequireDisjointHead(Guid target, Guid[] members, SpaceTargetDefinitionV1[] history, CancellationToken ct)
    {
        foreach (var other in history.Select(d => d.TargetId).Distinct().Where(id => id != target))
        {
            var current = await Store.Definition(other, null, ct);
            if (current != null && current.MemberIds.Intersect(members).Any())
                throw Error("SPACE_TARGET_MEMBER_OVERLAP", 409);
        }
    }

    private static Guid[] NormalizeMembers(Guid[]? members, bool allowEmpty = false)
    {
        if (members == null || (!allowEmpty && members.Length == 0) || members.Length > MaxMembers
            || members.Contains(Guid.Empty) || members.Distinct().Count() != members.Length)
            throw Invalid();
        return members.Order().ToArray();
    }

    private static SpaceTargetPublishV1 Normalize(Guid target, SpaceTargetPublishV1 input)
    {
        if (target == Guid.Empty || input == null || input.OperationId == Guid.Empty || input.Mappings == null
            || input.Mappings.Length > MaxMembers || (input.ExpectedDefinition is { } previous
                && (!ValidReference(previous, DefinitionOwner) || previous.Id != target))) throw Invalid();
        var members = NormalizeMembers(input.MemberIds);
        var set = members.ToHashSet();
        var mappings = new List<SpaceTargetMappingV1>(input.Mappings.Length);
        foreach (var mapping in input.Mappings)
        {
            if (mapping == null || !set.Contains(mapping.SourceLocationId) || mapping.BinId != mapping.SourceLocationId)
                throw Invalid();
            var p = mapping.PlannedCreation;
            if (mapping.Mode == "CREATE" && mapping.OperationalLocationId == null
                && p is { Level: >= 1 and <= 5 } && p.ParentLocationId != Guid.Empty && p.DepartmentId != Guid.Empty
                && !(p.ParentLocationId.HasValue && p.ParentSourceLocationId.HasValue)
                && (p.ParentSourceLocationId == null || set.Contains(p.ParentSourceLocationId.Value)))
                mappings.Add(mapping with { PlannedCreation = p with { Code = LocationDraftOwnerV1.Code(p.Code) } });
            else if (mapping.Mode == "REUSE_EXISTING" && p == null && mapping.OperationalLocationId is { } anchor && anchor != Guid.Empty)
                mappings.Add(mapping);
            else throw Invalid();
        }
        return input with { MemberIds = members, Mappings = mappings.OrderBy(m => m.SourceLocationId)
            .ThenBy(m => JsonSerializer.Serialize(m), StringComparer.Ordinal).ToArray() };
    }

    internal static bool ValidReference(EngineeringSourceRefV1? reference, string expectedOwner) =>
        reference?.Owner == expectedOwner && reference.Id != Guid.Empty && reference.Digest is { Length: 64 }
        && reference.Digest.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f')
        && long.TryParse(reference.Version, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var v)
        && v > 0 && v.ToString(System.Globalization.CultureInfo.InvariantCulture) == reference.Version;

    private static async Task<T> Visible<T>(Func<Task<T>> read)
    {
        try { return await read(); }
        catch (OrderPriceCorrectionException e) when (Concealed(e)) { throw Hidden(); }
    }

    private static bool Concealed(OrderPriceCorrectionException e) =>
        e.Status is 403 or 404 || e.Message == "PHYSICAL_SITE_UNAVAILABLE";

    internal static OrderPriceCorrectionException Hidden() => Error("SPACE_TARGET_NOT_FOUND", 404);
    internal static OrderPriceCorrectionException Unavailable() => Error("SPACE_TARGET_UNAVAILABLE", 503);
    private static OrderPriceCorrectionException Invalid() => Error("SPACE_TARGET_INPUT_INVALID", 400);
    private static OrderPriceCorrectionException Error(string code, int status) => new(code, status);
}
