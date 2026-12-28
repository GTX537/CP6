using System.Globalization;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Entity.DomainModels.Wms;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Core.Services.Wms;

// 只传递原执行中已核准的目录部分。Cut 保存完整、有序的前检及各自的映射、L 前驱和父级。
// Before 为 PostgreSQL 原行（含行版本），新行版本仅由既有触发器生成。
internal sealed record SpaceBinExecutionV1(Guid ExecutionId, Guid CanonicalId, long Generation, Guid TenantId,
    Guid ActorId, EngineeringSourceRefV1 Site, string WarehouseCode, string PublicationNamespace,
    Guid PublicationId, long PublicationVersion, string SemanticDigest, SpaceTargetPrecheckV1 Cut,
    EngineeringSourceRefV1 WriterBinding, long Epoch, EngineeringSourceRefV1 Protection,
    string Capability, SpaceBinMemberV1[] Lines);

internal sealed record SpaceBinMemberV1(Guid OperationId, string? Before, SpaceBinImageV1 Next);

internal sealed record SpaceBinImageV1(Guid Id, Guid TenantId, string WarehouseCd, string LocationCode, long Version,
    string PathJson, string AttrsJson, bool IsActive, bool IsDeleted, DateTime? LastPublishedAt, string? LastPublishedBy,
    DateTime CreateDate, string? Creator, DateTime? ModifyDate, string? Modifier)
{
    internal static SpaceBinImageV1 From(WmsBin b) => new(b.Id, b.TenantId, b.WarehouseCd, b.LocationCode, b.Version,
        b.PathJson, b.AttrsJson, b.IsActive, b.IsDeleted, b.LastPublishedAt, b.LastPublishedBy,
        b.CreateDate, b.Creator, b.ModifyDate, b.Modifier);
}

internal sealed class SpaceBinAdoptionParticipantV1(CP6Context db, SpaceTargetDefinitionService targets,
    LocationDraftOwnerV1 initializer)
{
    internal const string Capability = "Main.Wms.SpaceBin.DraftWarehouse.v1";
    internal const string Owner = "Main.Wms.SpaceBin.Evidence.v1";
    private const string Contract = "SPACE-BIN-EVIDENCE/1";
    private static OrderPriceCorrectionException Stale() => new("SPACE_BIN_EVIDENCE_STALE", 412);

    // 只供外层原件 Owner 固定已核实的证据投影。数据库不向消费角色开放这两张表的写权。
    // 此处不建立 Canonical、分配执行代次、签发发布批准或作出整组采用决定。
    internal async Task BindOwnedAsync(OperationsAccessV1 access, SpaceBinExecutionV1 supplied,
        DateTimeOffset expiresAt, CancellationToken ct)
    {
        var p = Require(access, supplied);
        await Hold(ct);
        await Pin(access, p, ct);
        var bytes = Encode(p);
        await new MainOwnerOperationJournalV1(db).Store(Owner, Contract, p.ExecutionId, p.ActorId, bytes,
            new { p.CanonicalId, p.Generation, p.Cut.OperationId, p.Cut.CutDigest }, [p.Cut.TargetId],
            new { p.PublicationId, p.PublicationVersion, p.SemanticDigest, p.Epoch, p.Protection }, ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_space_bin_v1.protections(tenant_id,warehouse_id,epoch,binding,protection,expires_at)
            VALUES ({p.TenantId},{p.Cut.WarehouseId},{p.Epoch},{JsonSerializer.Serialize(p.WriterBinding)}::jsonb,
              {JsonSerializer.Serialize(p.Protection)}::jsonb,{expiresAt.ToUniversalTime()});
            INSERT INTO cp6_space_bin_v1.sources(tenant_id,execution_id,canonical_id,generation,warehouse_id,actor_id,digest,controls)
            VALUES ({p.TenantId},{p.ExecutionId},{p.CanonicalId},{p.Generation},{p.Cut.WarehouseId},{p.ActorId},
              {Digest(bytes)},cp6_space_bin_v1.control_snapshot({p.TenantId},{p.Cut.WarehouseId}))
            """, ct);
    }

    internal async Task<LocationAdoptionResultV1[]> EnlistOwnedAsync(OperationsAccessV1 access,
        SpaceBinExecutionV1 supplied, CancellationToken ct)
    {
        var p = Require(access, supplied);
        await Hold(ct);
        var bytes = Encode(p);
        var digest = Digest(bytes);
        await RequireSource(p, bytes, digest, ct);
        var pin = await Pin(access, p, ct);
        var results = new List<LocationAdoptionResultV1>(p.Lines.Length);
        foreach (var member in p.Cut.Members)
        {
            var decision = member.MappingDecision!;
            var result = await initializer.EnlistSpaceAsync(access, decision.Id, decision, pin, ct);
            if (result.OperationId != decision.Id || result.Decision != decision || result.WarehouseId != p.Cut.WarehouseId
                || result.SourceLocationId != member.SourceLocationId || result.LocationId != member.OperationalLocationId
                || result.SiteId != p.Site.Id || result.CanonicalId != p.Cut.TargetId || string.IsNullOrEmpty(result.Etag)
                || (member.Mode == "CREATE"
                    ? result.Effect != "CREATED_QUARANTINED_DRAFT" || result.BusinessRevision != "1"
                        || result.HierarchyRevision != (long.Parse(member.HierarchyRevision!, CultureInfo.InvariantCulture) + 1)
                            .ToString(CultureInfo.InvariantCulture)
                    : result.Effect != "REUSED_EXISTING" || result.Etag != member.OperationalPredecessor!.LocationEtag
                        || result.BusinessRevision != member.OperationalPredecessor.BusinessRevision || result.HierarchyRevision != null))
                throw Stale();
            results.Add(result);
        }
        // 只传定位和摘要。数据库从原件生成整行，不接受调用方拼出来的写集。
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT cp6_space_bin_v1.apply({p.TenantId},{p.ExecutionId},{p.ActorId},{digest})
            """, ct);
        var expected = JsonSerializer.Serialize(results);
        access.AtCommit(async t =>
        {
            access.RequireLocationTransaction(db, write: true);
            await RequireSource(p, bytes, digest, t);
            if (!await db.Database.SqlQuery<bool>($"""
                SELECT cp6_space_bin_v1.complete({p.TenantId},{p.ExecutionId}) AND (
                  SELECT jsonb_agg(result ORDER BY ordinal) FROM cp6_space_bin_v1.members
                  WHERE tenant_id={p.TenantId} AND execution_id={p.ExecutionId}) IS NOT DISTINCT FROM {expected}::jsonb AS "Value"
                """).SingleAsync(t)) throw Stale();
        });
        return results.ToArray();
    }

    private async Task Hold(CancellationToken ct)
    {
        await db.Database.ExecuteSqlRawAsync("""
            LOCK TABLE cp6_space_bin_v1.sources, cp6_space_bin_v1.protections,
              public."T_WmsFeatureFlag", cp6_wms_ctrl_v3.gates IN SHARE MODE
            """, ct);
        await new SpaceTargetDefinitionStoreV1(db).Hold(ct);
        await db.Database.ExecuteSqlRawAsync("""
            LOCK TABLE cp6_wms_space_target_v1.definitions, cp6_wms_space_target_v1.prechecks IN SHARE MODE
            """, ct);
    }

    private async Task RequireSource(SpaceBinExecutionV1 p, byte[] bytes, string digest, CancellationToken ct)
    {
        var original = await new MainOwnerOperationJournalV1(db).ReadCommitted(Owner, p.ExecutionId, ct);
        if (original is not { Contract: Contract, State: "COMMITTED" } || original.Actor != p.ActorId
            || !original.Objects.SequenceEqual([p.Cut.TargetId]) || !Matches(original, bytes)
            || !await db.Database.SqlQuery<bool>($"""
                SELECT cp6_space_bin_v1.current_source({p.TenantId},{p.ExecutionId},{p.ActorId},{digest}) IS NOT NULL AS "Value"
                """).SingleAsync(ct)) throw Stale();
    }

    private async Task<ILocationAdoptionDecisionsV1> Pin(OperationsAccessV1 access, SpaceBinExecutionV1 p, CancellationToken ct)
    {
        var edit = await access.ActionAsync(OperationsOwnerV1.Warehouse, "edit", ct);
        var warehouse = (Warehouse)await edit.RequireMaster("warehouses", p.Cut.WarehouseId, ct);
        if (warehouse.WarehouseCd != p.WarehouseCode) throw Stale();
        edit.RequireWarehouseHierarchyControl(warehouse);
        var cut = p.Cut;
        var decisions = await targets.PinAdoptionOwnedAsync(access, cut.WarehouseId, cut.TargetId, cut.OperationId, cut.CutDigest!, ct);
        var store = new SpaceTargetDefinitionStoreV1(db);
        var actual = await store.Precheck(cut.OperationId, null, ct);
        var definition = await store.Definition(cut.TargetId, null, ct);
        if (actual == null || !Encode(actual).AsSpan().SequenceEqual(Encode(cut))
            || definition?.Site != p.Site || definition.Definition != cut.Definition
            || !await db.Database.SqlQueryRaw<bool>("""SELECT cp6_location_draft_v1.ready() AS "Value" """).SingleAsync(ct))
            throw Stale();
        if (!await new FeatureGate(db, p.WriterBinding.Id).Installed(ct)
            || await FeatureGate.Blocks(db, p.WarehouseCode, true, ct) || await FeatureGate.Blocks(db, p.WarehouseCode, false, ct))
            throw WmsControl.Fenced();
        access.AtCommit(async t =>
        {
            var current = (Warehouse)await edit.RequireMaster("warehouses", cut.WarehouseId, t);
            edit.RequireWarehouseHierarchyControl(current);
            if (OperationsAccessV1.MasterEtag(current) != OperationsAccessV1.MasterEtag(warehouse)
                || !await new FeatureGate(db, p.WriterBinding.Id).Installed(t)
                || await FeatureGate.Blocks(db, p.WarehouseCode, true, t) || await FeatureGate.Blocks(db, p.WarehouseCode, false, t))
                throw Stale();
        });
        return decisions;
    }

    private SpaceBinExecutionV1 Require(OperationsAccessV1 access, SpaceBinExecutionV1 supplied)
    {
        access.RequireLocationTransaction(db, write: true);
        var p = OperationsOwnerV1.Freeze(supplied);
        if (p == null || p.ExecutionId == Guid.Empty || p.CanonicalId == Guid.Empty || p.Generation <= 0
            || p.ActorId == Guid.Empty || p.ActorId != access.ActorId || p.TenantId != db.CurrentTenantId
            || p.Cut is not { Action: "ADOPT", State: "READY", Members.Length: > 0 and <= 2000 } cut
            || cut.OperationId == Guid.Empty || cut.WarehouseId == Guid.Empty || cut.TargetId == Guid.Empty
            || p.ExecutionId == cut.TargetId || p.CanonicalId == cut.TargetId || p.ExecutionId == p.CanonicalId
            || !SpaceTargetDefinitionService.ValidReference(cut.Definition, SpaceTargetDefinitionService.DefinitionOwner)
            || cut.Definition.Id != cut.TargetId || !Hash(cut.CutDigest)
            || !SpaceTargetDefinitionService.ValidReference(p.Site, EngineeringProductValuesV1.SiteOwner)
            || !WmsControl.Text(p.WarehouseCode, 10) || !WmsControl.Text(p.PublicationNamespace, 256)
            || p.PublicationId == Guid.Empty || p.PublicationVersion <= 0 || !Hash(p.SemanticDigest)
            || !SpaceTargetDefinitionService.ValidReference(p.WriterBinding, "WMS-MASTER-01") || p.Epoch <= 0
            || !SpaceTargetDefinitionService.ValidReference(p.Protection, "SPACE-PUB-01") || p.Capability != Capability
            || p.Lines == null || p.Lines.Length != cut.Members.Length)
            throw Stale();
        var operations = new HashSet<Guid>();
        foreach (var (m, line) in cut.Members.Zip(p.Lines))
        {
            if (m == null || line?.Next is not { } next || m.SourceLocationId == Guid.Empty || m.SourceLocationId != m.BinId
                || m.OperationalLocationId == Guid.Empty || m.OperationalLocationId == m.BinId
                || !SpaceTargetDefinitionService.ValidReference(m.MappingDecision, SpaceTargetDefinitionService.MappingOwner)
                || m.MappingDecision!.Id != line.OperationId || !operations.Add(line.OperationId)
                || line.OperationId == p.ExecutionId || line.OperationId == p.CanonicalId
                || next.Id != m.BinId || next.TenantId != p.TenantId || next.WarehouseCd != p.WarehouseCode
                || !WmsControl.Text(next.LocationCode, 100) || next.IsDeleted || next.IsActive
                || next.Version.ToString(CultureInfo.InvariantCulture) != m.SourcePublishRevision
                || string.IsNullOrWhiteSpace(next.PathJson) || string.IsNullOrWhiteSpace(next.AttrsJson)
                || next.CreateDate == default || (line.Before == null) != (m.BinNativeEtag == null)
                || m.Mode switch
                {
                    "CREATE" => m.InitializationCapability != LocationDraftOwnerV1.Capability || m.PlannedCreation == null
                        || m.OperationalPredecessor != null || string.IsNullOrEmpty(m.HierarchyRevision),
                    "REUSE_EXISTING" => m.OperationalPredecessor == null || m.PlannedCreation != null,
                    _ => true
                }) throw Stale();
        }
        return p;
    }

    private static bool Hash(string? digest) => digest is { Length: 64 }
        && digest.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
}

// 旧消费入口只读租户内受管身份和仓码，不接触发布原件及执行权限。
public static class SpaceBinIsolationV1
{
    public static async Task<HashSet<Guid>> FindAsync(CP6Context db,
        IEnumerable<(Guid Id, string Warehouse, string Code)> candidates, CancellationToken ct)
    {
        if (!db.Database.IsNpgsql()) return [];
        var items = candidates.ToArray();
        if (items.Length == 0) return [];
        var ids = items.Select(i => i.Id).ToArray();
        var warehouses = items.Select(i => i.Warehouse).ToArray();
        var codes = items.Select(i => i.Code).ToArray();
        return (await db.Database.SqlQuery<Guid>($"""
            SELECT x.id AS "Value" FROM unnest({ids},{warehouses},{codes}) x(id,wh,code)
            WHERE EXISTS (SELECT FROM cp6_space_bin_v1.anchors a WHERE a.tenant_id={db.CurrentTenantId}
              AND (a.bin_id=x.id OR (a.warehouse=x.wh::bpchar AND a.code=x.code::bpchar)))
              OR EXISTS (SELECT FROM cp6_wms_adoption_v1.reserved r WHERE r.tenant_id={db.CurrentTenantId}
                AND (r.bin_id=x.id OR (r.warehouse=x.wh::bpchar AND r.code=x.code::bpchar)))
            """).ToArrayAsync(ct)).ToHashSet();
    }
}
