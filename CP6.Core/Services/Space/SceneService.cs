using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.WebApi.Localization;
using CP6.Entity.DomainModels.Space;
using CP6.Entity.DTOs.Space;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace CP6.Core.Services.Space;

/// <summary>
/// 场景差量保存 + D7 绑码服务实现（ch01 §G-1/I-1，v1.1 多租户规则）。
/// 构造注入 CP6Context + LocationGeometryService；租户隔离由全局过滤+盖章自动施加。
/// </summary>
public class SceneService : ISceneService
{
    private readonly CP6Context _db;
    private readonly LocationGeometryService _geo;
    private readonly ILocationPublishService _publish;
    private readonly SceneGeometryAuthorityV1? _geometryAuthority;

    public SceneService(CP6Context db, LocationGeometryService geo, ILocationPublishService publish)
    {
        _db  = db;
        _geo = geo;
        _publish = publish;
    }

    public SceneService(CP6Context db, LocationGeometryService geo, ILocationPublishService publish,
        SceneGeometryAuthorityV1 geometryAuthority) : this(db, geo, publish)
        => _geometryAuthority = geometryAuthority;

    /// <inheritdoc/>
    public Task<Dictionary<Guid, Guid>> SaveSceneAsync(Guid floorId, SceneSaveDto dto, string? user)
    {
        if (!_db.Database.IsNpgsql()) return SaveSceneCoreAsync(floorId, dto, user, false, CancellationToken.None);
        return (_geometryAuthority ?? throw new OrderPriceCorrectionException("SPACE_SCENE_AUTHORITY_UNAVAILABLE", 503))
            .ExecuteSceneSaveAsync(_db, token => SaveSceneCoreAsync(floorId, dto, user, true, token));
    }

    private async Task<Dictionary<Guid, Guid>> SaveSceneCoreAsync(Guid floorId, SceneSaveDto dto, string? user,
        bool withinParent, CancellationToken token)
    {
        if (withinParent && !await _db.Space_Floors.AnyAsync(f => f.Id == floorId, token))
            throw new OrderPriceCorrectionException("SPACE_FLOOR_NOT_FOUND", 404);

        // PostgreSQL joins the current authority transaction; retain historical provider behavior.
        IDbContextTransaction? tx = !withinParent && _db.Database.IsRelational()
            ? await _db.Database.BeginTransactionAsync(token)
            : null;
        try
        {
            var changedRackIds = new HashSet<Guid>();
            var pathChangedRackIds = new HashSet<Guid>();   // H4：层级归属（ZoneId/AisleId）变更的货架
            var deletedLocIds = new HashSet<Guid>();         // 波5：本次保存删除的库位 Id（幽灵位清理 + Deletes.Locations/Racks），末尾统一清 T_WmsBin 墓碑锚

            // ── Zones ──────────────────────────────────────────────
            foreach (var zd in dto.Zones ?? new List<ZoneDto>())
            {
                var existing = zd.Id.HasValue
                    ? await _db.Space_Zones.FirstOrDefaultAsync(z => z.Id == zd.Id.Value, token)
                    : null;
                if (existing != null)
                {
                    existing.ZoneCode   = zd.ZoneCode;
                    existing.ZoneName   = zd.ZoneName;
                    existing.ZoneType   = zd.ZoneType;
                    existing.Polygon    = zd.Polygon;
                    existing.Color      = zd.Color;
                    existing.Enable     = zd.Enable;
                    existing.Modifier   = user;
                    existing.ModifyDate = DateTime.Now;
                }
                else
                {
                    _db.Space_Zones.Add(new Space_Zone
                    {
                        Id         = zd.Id ?? Guid.NewGuid(),
                        FloorId    = floorId,
                        ZoneCode   = zd.ZoneCode,
                        ZoneName   = zd.ZoneName,
                        ZoneType   = zd.ZoneType,
                        Polygon    = zd.Polygon,
                        Color      = zd.Color,
                        Enable     = zd.Enable,
                        Creator    = user,
                        CreateDate = DateTime.Now
                    });
                }
            }

            // ── Aisles ─────────────────────────────────────────────
            foreach (var ad in dto.Aisles ?? new List<AisleDto>())
            {
                var existing = ad.Id.HasValue
                    ? await _db.Space_Aisles.FirstOrDefaultAsync(a => a.Id == ad.Id.Value, token)
                    : null;
                if (existing != null)
                {
                    existing.AisleCode  = ad.AisleCode;
                    existing.Polygon    = ad.Polygon;
                    existing.Centerline = ad.Centerline;
                    existing.Modifier   = user;
                    existing.ModifyDate = DateTime.Now;
                }
                else
                {
                    _db.Space_Aisles.Add(new Space_Aisle
                    {
                        Id         = ad.Id ?? Guid.NewGuid(),
                        ZoneId     = ad.ZoneId,
                        AisleCode  = ad.AisleCode,
                        Polygon    = ad.Polygon,
                        Centerline = ad.Centerline,
                        Creator    = user,
                        CreateDate = DateTime.Now
                    });
                }
            }

            // ── Racks ──────────────────────────────────────────────
            foreach (var rd in dto.Racks ?? new List<RackDto>())
            {
                var existing = rd.Id.HasValue
                    ? await _db.Space_Racks.FirstOrDefaultAsync(r => r.Id == rd.Id.Value, token)
                    : null;
                if (existing != null)
                {
                    // 乐观锁：设置 OriginalValue，SaveChanges 会在 WHERE 附加 RowVersion
                    _db.Entry(existing).Property(x => x.RowVersion).OriginalValue = rd.RowVersion;

                    // H4（ch04 §7.2 路径B）：层级归属变更检测——纯几何不发布，但 path 归属变更须 re-publish
                    if (existing.ZoneId != rd.ZoneId || existing.AisleId != rd.AisleId)
                        pathChangedRackIds.Add(existing.Id);

                    // H2 缩格护栏（2026-07-06 拍板：Restrict）：越界库位——已发布阻断，草稿/停用连带删
                    if (rd.Cols < existing.Cols || rd.Levels < existing.Levels || rd.DepthCount < existing.DepthCount)
                    {
                        var outOfBounds = await _db.Space_Locations
                            .Where(l => l.RackId == existing.Id &&
                                        (l.Col > rd.Cols || l.Level > rd.Levels || l.Depth > rd.DepthCount))
                            .ToListAsync(token);
                        if (outOfBounds.Any(l => l.Status == 1))
                            throw new BizException("E-SPACE-403");
                        if (outOfBounds.Count > 0)
                        {
                            _db.Space_Locations.RemoveRange(outOfBounds);   // 幽灵位清理（H2）
                            foreach (var l in outOfBounds) deletedLocIds.Add(l.Id);  // 波5：停用幽灵位可能留 T_WmsBin 墓碑
                        }
                    }

                    // 位姿/尺寸变更检测
                    if (existing.X != rd.X || existing.Y != rd.Y || existing.Z != rd.Z ||
                        existing.RotationZ != rd.RotationZ || existing.Cols != rd.Cols ||
                        existing.Levels != rd.Levels || existing.DepthCount != rd.DepthCount ||
                        existing.CellW != rd.CellW || existing.CellH != rd.CellH || existing.CellD != rd.CellD)
                    {
                        changedRackIds.Add(existing.Id);
                    }

                    existing.ZoneId     = rd.ZoneId;
                    existing.AisleId    = rd.AisleId;
                    existing.TemplateId = rd.TemplateId;
                    existing.RackCode   = rd.RackCode;
                    existing.X          = rd.X;
                    existing.Y          = rd.Y;
                    existing.Z          = rd.Z;
                    existing.RotationZ  = rd.RotationZ;
                    existing.Cols       = rd.Cols;
                    existing.Levels     = rd.Levels;
                    existing.DepthCount = rd.DepthCount;
                    existing.CellW      = rd.CellW;
                    existing.CellH      = rd.CellH;
                    existing.CellD      = rd.CellD;
                    existing.Enable     = rd.Enable;
                    existing.Modifier   = user;
                    existing.ModifyDate = DateTime.Now;
                }
                else
                {
                    var newId = rd.Id ?? Guid.NewGuid();
                    _db.Space_Racks.Add(new Space_Rack
                    {
                        Id         = newId,
                        ZoneId     = rd.ZoneId,
                        AisleId    = rd.AisleId,
                        FloorId    = floorId,
                        TemplateId = rd.TemplateId,
                        RackCode   = rd.RackCode,
                        X          = rd.X,
                        Y          = rd.Y,
                        Z          = rd.Z,
                        RotationZ  = rd.RotationZ,
                        Cols       = rd.Cols,
                        Levels     = rd.Levels,
                        DepthCount = rd.DepthCount,
                        CellW      = rd.CellW,
                        CellH      = rd.CellH,
                        CellD      = rd.CellD,
                        Enable     = rd.Enable,
                        Creator    = user,
                        CreateDate = DateTime.Now
                    });
                    changedRackIds.Add(newId);  // 新货架→位置变化，库位需重算
                }
            }

            // ── Markers ────────────────────────────────────────────
            foreach (var md in dto.Markers ?? new List<MarkerDto>())
            {
                var existing = md.Id.HasValue
                    ? await _db.Space_Markers.FirstOrDefaultAsync(m => m.Id == md.Id.Value, token)
                    : null;
                if (existing != null)
                {
                    existing.X          = md.X;
                    existing.Y          = md.Y;
                    existing.Z          = md.Z;
                    existing.MarkerType = md.MarkerType;
                    existing.Text       = md.Text;
                    existing.RefRackId  = md.RefRackId;
                    existing.Modifier   = user;
                    existing.ModifyDate = DateTime.Now;
                }
                else
                {
                    _db.Space_Markers.Add(new Space_Marker
                    {
                        Id         = md.Id ?? Guid.NewGuid(),
                        FloorId    = floorId,
                        X          = md.X,
                        Y          = md.Y,
                        Z          = md.Z,
                        MarkerType = md.MarkerType,
                        Text       = md.Text,
                        RefRackId  = md.RefRackId,
                        Creator    = user,
                        CreateDate = DateTime.Now
                    });
                }
            }

            // ── Locations ──────────────────────────────────────────
            foreach (var ld in dto.Locations ?? new List<SceneLocationSaveDto>())
            {
                // I3①：DTO RackId 非空 Guid，前端可能以 Guid.Empty 表未落位——归一化为 null 防误伤采纳态
                Guid? incomingRack = ld.RackId == Guid.Empty ? null : ld.RackId;

                var existing = ld.Id.HasValue
                    ? await _db.Space_Locations.FirstOrDefaultAsync(l => l.Id == ld.Id.Value, token)
                    : null;
                if (existing != null)
                {
                    // I3②：已发布库位的落位不可经场景保存变更（改挂走货架 rehome，废弃走停用）——值未变的回显不触发
                    if (existing.Status == 1 &&
                        (existing.RackId != incomingRack || existing.Col != ld.Col ||
                         existing.Level != ld.Level || existing.Depth != ld.Depth))
                        throw new BizException("E-SPACE-004");

                    // I3③：越界护栏（闭合 H2 同帧缩格绕过）——同帧已缩格的货架经 identity-map 返回新网格
                    await AssertLocationInBoundsAsync(incomingRack, ld);

                    existing.RackId     = incomingRack;
                    existing.Col        = ld.Col;
                    existing.Level      = ld.Level;
                    existing.Depth      = ld.Depth;
                    existing.Placed     = ld.Placed;
                    // H1 状态机护栏：Status/CodeOrigin 不接受场景保存覆盖——
                    // 状态只经 publish/deactivate 通道流转（ch04 §4），来源标签只在生码/采纳时落定
                    existing.Modifier   = user;
                    existing.ModifyDate = DateTime.Now;
                }
                else
                {
                    // I3③：新建库位落点同样越界校验（闭合同帧缩格+新落越界格）
                    await AssertLocationInBoundsAsync(incomingRack, ld);

                    _db.Space_Locations.Add(new Space_Location
                    {
                        Id         = ld.Id ?? Guid.NewGuid(),
                        RackId     = incomingRack,
                        FloorId    = floorId,
                        Col        = ld.Col,
                        Level      = ld.Level,
                        Depth      = ld.Depth,
                        Placed     = ld.Placed,
                        Status     = 0,   // H1：编辑器新建恒草稿（发布走 publish、采纳走 adopt/bind-codes）
                        CodeOrigin = 1,
                        Creator    = user,
                        CreateDate = DateTime.Now
                    });
                }
            }

            // ── Deletes ────────────────────────────────────────────
            foreach (var locId in dto.Deletes?.Locations ?? new List<Guid>())
            {
                var e = await _db.Space_Locations.FirstOrDefaultAsync(l => l.Id == locId, token);
                if (e == null) continue;
                // 已发布不可删（须先停用）；草稿/停用可删（2026-07-06 拍板）。
                // 波5 已清理：停用位删除后其 T_WmsBin 墓碑行（占 join 锚）在本事务末尾一并清除
                // （deletedLocIds→RemoveTombstoneBinsAsync），同码新库位发布不再被锚碰撞 REJECTED。
                if (e.Status == 1)
                    throw new BizException("E-SPACE-408");
                _db.Space_Locations.Remove(e);
                deletedLocIds.Add(e.Id);   // 波5：停用位删除后清其 T_WmsBin 墓碑锚
            }

            foreach (var rackId in dto.Deletes?.Racks ?? new List<Guid>())
            {
                // ch04 §7.1：有已发布库位 → Restrict；全草稿/停用 → 库位连带删（旧 E-003 全拦废止）
                await SpaceMasterService.CheckTopologyAsync(_db, _db.Space_Locations.Where(l => l.RackId == rackId),
                    "E-SPACE-403", token);
                var children = await _db.Space_Locations.Where(l => l.RackId == rackId).ToListAsync(token);
                if (children.Count > 0)
                {
                    _db.Space_Locations.RemoveRange(children);
                    foreach (var l in children) deletedLocIds.Add(l.Id);   // 波5：级联删库位清其 T_WmsBin 墓碑锚
                }
                var e = await _db.Space_Racks.FirstOrDefaultAsync(r => r.Id == rackId, token);
                if (e != null) _db.Space_Racks.Remove(e);
            }

            foreach (var aisleId in dto.Deletes?.Aisles ?? new List<Guid>())
            {
                // SetNull：保留货架但解除巷道关联
                var racks = await _db.Space_Racks.Where(r => r.AisleId == aisleId).ToListAsync(token);
                var rackIds = racks.Select(r => r.Id).ToArray();
                await SpaceMasterService.CheckTopologyAsync(_db, _db.Space_Locations
                    .Where(l => l.RackId.HasValue && rackIds.Contains(l.RackId.Value)), "E-SPACE-402", token);
                foreach (var r in racks) r.AisleId = null;
                var e = await _db.Space_Aisles.FirstOrDefaultAsync(a => a.Id == aisleId, token);
                if (e != null) _db.Space_Aisles.Remove(e);
            }

            foreach (var zoneId in dto.Deletes?.Zones ?? new List<Guid>())
            {
                var e = await _db.Space_Zones.FirstOrDefaultAsync(z => z.Id == zoneId, token);
                if (e != null) _db.Space_Zones.Remove(e);
            }

            foreach (var markerId in dto.Deletes?.Markers ?? new List<Guid>())
            {
                var e = await _db.Space_Markers.FirstOrDefaultAsync(m => m.Id == markerId, token);
                if (e != null) _db.Space_Markers.Remove(e);
            }

            // ── 波5：删除库位一并清 T_WmsBin 墓碑锚（同一 SaveChanges/同事务，同码再发布不再被消费端 REJECTED）──
            //    单源 helper 与 SpaceMasterService.DeleteRackAsync 共用（见其 XML 注释）；仅删 IsActive=false 墓碑行。
            SpaceSourceIdentityService.DraftEdit? edit = null;
            if (withinParent)
            {
                var removed = await _db.Space_Locations.AsNoTracking()
                    .Where(x => x.RackId.HasValue && pathChangedRackIds.Contains(x.RackId.Value))
                    .Select(x => x.Id).ToArrayAsync(token);
                await SpaceSourceIdentityService.RequireUnreferencedAsync(_db, deletedLocIds.Union(removed).ToArray(), true, token);
                var locations = _db.ChangeTracker.Entries<Space_Location>()
                    .Where(e => e.State == EntityState.Modified).Select(e => e.Entity.Id).ToArray();
                var changed = await _db.Space_Locations.AsNoTracking()
                    .Where(x => locations.Contains(x.Id) || x.RackId.HasValue && changedRackIds.Contains(x.RackId.Value))
                    .Select(x => new { x.Id, x.FloorId }).ToArrayAsync(token);
                if (changed.Any(x => x.FloorId != floorId))
                    throw new OrderPriceCorrectionException("SPACE_FLOOR_NOT_FOUND", 404);
                edit = await SpaceSourceIdentityService.CaptureDraftAsync(_db, floorId, changed.Select(x => x.Id).ToArray(), token);
                if (edit != null)
                {
                    foreach (var entry in _db.ChangeTracker.Entries<Space_Location>()
                        .Where(x => x.State == EntityState.Modified && edit.Sources.ContainsKey(x.Entity.Id)).ToArray())
                    {
                        // 回显不改审计时间和行版本，否则原摘要未变，已经登记的并发标记却会失效。
                        if (entry.Properties.All(p => !p.IsModified || p.Metadata.Name is nameof(Space_Location.Modifier)
                            or nameof(Space_Location.ModifyDate)))
                        {
                            entry.State = EntityState.Unchanged;
                            continue;
                        }
                        var location = entry.Entity;
                        if (location.Status != 0 || !location.Placed || location.RackId is not Guid rackId ||
                            entry.Property(x => x.RackId).IsModified)
                            throw new OrderPriceCorrectionException("SPACE_LOCATION_REFERENCED", 409);
                        var parent = await _db.Space_Racks.SingleOrDefaultAsync(x => x.Id == rackId && x.FloorId == floorId, token)
                            ?? throw new OrderPriceCorrectionException("SPACE_FLOOR_NOT_FOUND", 404);
                        (location.AbsX, location.AbsY, location.AbsZ) = LocationGeometryService.ComputeAbs(parent,
                            location.Col!.Value, location.Level!.Value, location.Depth!.Value);
                    }
                }
            }
            await SpaceMasterService.RemoveTombstoneBinsAsync(_db, deletedLocIds.ToList());

            // ── 保存（乐观并发冲突→E-SPACE-009）─────────────────────
            try
            {
                await _db.SaveChangesAsync(token);
            }
            catch (DbUpdateConcurrencyException)
            {
                throw new BizException("E-SPACE-009", 409);
            }

            // ── 位姿变更货架→重算库位绝对坐标 ─────────────────────────
            foreach (var rid in changedRackIds)
                await _geo.RecalcRackLocationsAsync(rid, token);
            if (edit != null)
                await SpaceSourceIdentityService.RecordDraftSuccessorsAsync(_db, edit,
                    await _geometryAuthority!.CurrentActorAsync(token), token);

            // ── H4：改挂货架下的已发布库位 re-publish（在本事务内，RepublishAsync 嵌套守卫自动加入）──
            if (pathChangedRackIds.Count > 0)
            {
                var republishIds = await _db.Space_Locations
                    .Where(l => l.RackId != null && pathChangedRackIds.Contains(l.RackId.Value) && l.Status == 1)
                    .Select(l => l.Id)
                    .ToListAsync(token);
                if (republishIds.Count > 0)
                    await _publish.RepublishAsync(republishIds, user);
            }

            if (tx != null) await tx.CommitAsync(token);
        }
        catch
        {
            if (tx != null) await tx.RollbackAsync();
            throw;
        }
        finally
        {
            tx?.Dispose();
        }

        return new Dictionary<Guid, Guid>();
    }

    /// <summary>
    /// I3③ 越界护栏：库位落点必须落在货架网格内。incomingRack 为 null（未落位）→ 放过；
    /// 货架查不到（同帧新建架未落库 / 真不存在）→ 放过（FK 语义由既有行为兜）。
    /// 同帧已缩格的货架经 EF identity-map 返回被追踪的新网格值，闭合 H2 同帧缩格绕过。
    /// </summary>
    private async Task AssertLocationInBoundsAsync(Guid? incomingRack, SceneLocationSaveDto ld)
    {
        if (incomingRack == null) return;
        var rack = await _db.Space_Racks.FirstOrDefaultAsync(r => r.Id == incomingRack.Value);
        if (rack == null) return;
        if (ld.Col > rack.Cols || ld.Level > rack.Levels || ld.Depth > rack.DepthCount)
            throw new BizException("E-SPACE-002");
    }

    /// <inheritdoc/>
    public Task BindCodesAsync(Guid rackId, IEnumerable<(Guid locId, int col, int level, int depth)> pairs, string? user)
    {
        if (!_db.Database.IsNpgsql()) return BindCodesCoreAsync(rackId, pairs, user, CancellationToken.None);
        return (_geometryAuthority ?? throw new OrderPriceCorrectionException("SPACE_SCENE_AUTHORITY_UNAVAILABLE", 503))
            .ExecuteAsync(_db, false, async token =>
            {
                await BindCodesCoreAsync(rackId, pairs, user, token);
                return true;
            });
    }

    private async Task BindCodesCoreAsync(Guid rackId, IEnumerable<(Guid locId, int col, int level, int depth)> pairs,
        string? user, CancellationToken token)
    {
        var rack = await _db.Space_Racks.FirstOrDefaultAsync(r => r.Id == rackId, token)
                   ?? throw new BizException("E-SPACE-002");

        foreach (var (locId, col, level, depth) in pairs)
        {
            var loc = await _db.Space_Locations.FirstOrDefaultAsync(l => l.Id == locId, token)
                      ?? throw new BizException("E-SPACE-004");

            if (loc.Status != 1 || loc.Placed || loc.CodeOrigin != 2)
                throw new BizException("E-SPACE-004");

            var (absX, absY, absZ) = LocationGeometryService.ComputeAbs(rack, col, level, depth);

            loc.RackId   = rackId;
            loc.FloorId  = rack.FloorId;
            loc.Col      = col;
            loc.Level    = level;
            loc.Depth    = depth;
            loc.AbsX     = absX;
            loc.AbsY     = absY;
            loc.AbsZ     = absZ;
            loc.SizeW    = rack.CellW;
            loc.SizeH    = rack.CellH;
            loc.SizeD    = rack.CellD;
            loc.Placed   = true;
            // LocationCode / Id / Status / Version 不动
            loc.Modifier   = user;
            loc.ModifyDate = DateTime.Now;
        }

        await _db.SaveChangesAsync(token);
    }
}
