using System.Text.Json;
using CP6.Core.Persistence;
using CP6.Space.Application;
using CP6.Space.Contracts;
using CP6.Space.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage;

namespace CP6.Space.Infrastructure;

public interface ISpaceDraftSourceWriter
{
    Task HoldReferencesAsync(SpaceContext space, bool coding, CancellationToken ct);

    Task CheckDesignAsync(SpaceContext space, Guid site, Guid version, Guid floor, long content,
        Guid batch, Guid[] locations, CancellationToken ct);

    Task SaveDesignAsync(SpaceContext space, Guid site, Guid version, Guid floor, long content,
        Guid batch, Guid[] locations, CancellationToken ct);
}

public sealed partial class SpaceDesignV1Service
{
    private static readonly string[] MasterCommandTypes =
    [
        "ApplyGeneratedLocationCode", SpaceElementCommandContract.MoveObject, SpaceElementCommandContract.RotateObject,
        SpaceElementCommandContract.UpdateProperties, SpaceElementCommandContract.CreateElement,
        SpaceElementCommandContract.GenerateRackArray, SpaceElementCommandContract.DeleteObject,
        SpaceElementCommandContract.RestoreLogicalObject, SpaceLayoutCommandContract.CreateZone,
        SpaceLayoutCommandContract.CreateAisle, SpaceLayoutCommandContract.CreateRack, SpaceLayoutCommandContract.UpdateZone,
        SpaceLayoutCommandContract.UpdateAisle, SpaceLayoutCommandContract.UpdateRack, SpaceLayoutCommandContract.DeleteRack,
        SpaceLayoutCommandContract.DeleteZone, SpaceLayoutCommandContract.DeleteAisle
    ];
    private sealed record Reference(string Reason, string Evidence, bool Published, bool Bound);
    private sealed class Review(string? expected)
    {
        public string? Expected { get; } = expected;
        public bool Preview => Expected is null || CheckingRegistration;
        public bool CheckingRegistration { get; init; }
        public Dictionary<Guid, string> Conflicts { get; } = [];
        public SpaceMasterProposal? Result { get; set; }
    }

    private static void RequireActiveDraft(SpaceModel model, SpaceModelVersion version)
    {
        if (version.ModelId != model.Id || version.Status != SpaceVersionStatus.Draft ||
            version.Purpose != SpaceModelVersionPurpose.PlanningScenario && model.ActiveDraftVersionId != version.Id)
            throw Conflict(SpaceErrorCodes.VersionStateInvalid, "只允许编辑当前设计草稿或本站点的规划草稿。", "reload-current-resource");
    }

    public async Task<SpaceMasterProposal> PreviewMasterAsync(Guid versionId, Guid floorLogicalId,
        SpaceMasterCommand command, CancellationToken ct)
    {
        if (command.ProposalHash != null) throw Invalid("proposalHash", "预览不接受确认摘要。");
        var review = new Review(null);
        var result = await RunMasterAsync(versionId, floorLogicalId, command, review, ct);
        return review.Result is { } proposal ? proposal with { Expected = result } :
            throw Conflict(SpaceErrorCodes.CommandConflict, "此编号已有结果，请按原编号查回。", "read-command-batch");
    }

    public Task<JsonElement> ApplyMasterAsync(Guid versionId, Guid floorLogicalId, SpaceMasterCommand command, CancellationToken ct)
    {
        if (command.ProposalHash == null || !IsSha256(command.ProposalHash))
            throw Invalid("proposalHash", "确认需要原预览摘要。");
        return RunMasterAsync(versionId, floorLogicalId, command, new Review(command.ProposalHash), ct);
    }

    private async Task<JsonElement> RunMasterAsync(Guid versionId, Guid floorId, SpaceMasterCommand command,
        Review review, CancellationToken ct)
    {
        EnsureExecutionContext();
        EnsureInternalEditor();
        if ((command.Layout is null) == (command.Elements is null) ||
            command.Elements != null && command.Elements.ExpectedContentRevision == null)
            throw Invalid("commands", "请选择一组命令并提供楼层和内容前驱。");
        object result = command.Layout != null
            ? await RetryEditAsync(() => ApplyLayoutCommandsCoreAsync(versionId, floorId, command.Layout, 100, null, null, ct, review))
            : await RetryEditAsync(() => ApplyElementCommandsCoreAsync(versionId, floorId, command.Elements!, 100, ct, review));
        return JsonSerializer.SerializeToElement(result, JsonOptions);
    }

    private async Task<T> RetryEditAsync<T>(Func<Task<T>> run)
    {
        for (var attempt = 1; ; attempt++)
        {
            try { return await run(); }
            catch (Exception error) when (_context.Database.IsNpgsql() &&
                DatabaseFailureClassifier.Classify(error).CanRetryTransaction)
            {
                _context.ChangeTracker.Clear();
                if (attempt == 3)
                    throw new SpaceProblemException("TECHNICAL_RETRY", 503, "事务已回滚，请使用原编号重试。", retryable: true);
            }
        }
    }

    public Task<JsonElement?> ReadMasterResultAsync(Guid versionId, Guid floorLogicalId, Guid commandBatchId, CancellationToken ct) =>
        ReadOwnBatchAsync<JsonElement>(versionId, floorLogicalId, commandBatchId, async batches =>
        {
            var body = await batches
                .Where(x => x.ResultFloorRevision != null && x.ResultVersionContentRevision != null &&
                    _context.ElementCommandRecords.Any(r => r.CommandBatchId == x.Id && r.ModelVersionId == versionId &&
                        r.FloorLogicalId == floorLogicalId && MasterCommandTypes.Contains(r.CommandType)))
                .Select(x => x.ResponseJson).SingleOrDefaultAsync(ct);
            return body == null ? null : JsonSerializer.Deserialize<JsonElement>(body);
        }, ct);

    // 只核对本人在该楼层的登记，不披露其他提交人。当前没有登记不代表迟到的请求已撤销。
    public Task<bool?> ReadMasterRegistrationAsync(Guid versionId, Guid floorLogicalId, Guid commandBatchId, CancellationToken ct) =>
        ReadOwnBatchAsync<bool>(versionId, floorLogicalId, commandBatchId, async batches => await batches.AnyAsync(ct), ct);

    public Task<SpaceMasterContext?> ReadMasterContextAsync(Guid versionId, Guid floorLogicalId, CancellationToken ct) =>
        ReadOwnBatchAsync<SpaceMasterContext>(versionId, floorLogicalId, Guid.Empty, async _ =>
            await (from floor in _context.FloorRevisions.AsNoTracking()
                   join version in _context.Versions.AsNoTracking() on floor.ModelVersionId equals version.Id
                   where version.Id == versionId && floor.LogicalId == floorLogicalId
                   select new SpaceMasterContext(_execution.TenantId, _execution.ActorId, version.Id, floor.LogicalId,
                       floor.Revision, version.ContentRevision)).SingleAsync(ct), ct);

    // 先按当前读权核对本人登记。未命中时只做预览，返回前再核读权和登记，避免把迟到的提交说成未登记。
    public async Task<SpaceMasterRegistration?> CheckMasterRegistrationAsync(Guid versionId, Guid floorLogicalId,
        Guid commandBatchId, SpaceMasterCheck request, CancellationToken ct)
    {
        Task<SpaceMasterRegistration?> Inspect(string assessment, string? reason = null) =>
            ReadOwnBatchAsync<SpaceMasterRegistration>(versionId, floorLogicalId, commandBatchId, async batches =>
            {
                var digest = OriginalRequestHash(versionId, floorLogicalId, commandBatchId, request);
                var registered = await batches.Select(x => x.RequestHash).SingleOrDefaultAsync(ct);
                if (registered != null)
                    return new SpaceMasterRegistration(versionId, floorLogicalId, commandBatchId, "REGISTERED",
                        registered == digest ? "MATCH" : "DIFFERENT");
                return new SpaceMasterRegistration(versionId, floorLogicalId, commandBatchId, "NOT_REGISTERED",
                    assessment, reason);
            }, ct);

        var first = await Inspect("UNKNOWN");
        if (!first.HasValue || first.Value.Registration == "REGISTERED") return first;
        try
        {
            if (request.Coding != null)
                await RetryEditAsync(() => CheckCodingAdmissionAsync(versionId, floorLogicalId, request.Coding, ct));
            else
            {
                var master = request.Master!;
                var review = new Review(master.ProposalHash) { CheckingRegistration = true };
                await RunMasterAsync(versionId, floorLogicalId, master, review, ct);
                if (review.Result == null) return await Inspect("UNKNOWN");
            }
        }
        catch (SpaceProblemException error) when (error.StatusCode == 404)
        {
            return null;
        }
        catch (SpaceProblemException error) when (error.StatusCode is 400 or 403 or 409 or 422)
        {
            return await Inspect("WOULD_REJECT", error.StatusCode == 403 ? SpaceErrorCodes.PermissionDenied : error.Code);
        }
        catch (SpaceVersionConflictException) { return await Inspect("WOULD_REJECT", SpaceErrorCodes.VersionConflict); }
        catch (SpaceVersionStateException) { return await Inspect("WOULD_REJECT", SpaceErrorCodes.VersionStateInvalid); }
        catch (SpaceProblemException error) when (error.StatusCode == 503)
        {
            // 当前写门或快照无法核实，仍须重新核实读权与本人登记。
            return await Inspect("UNKNOWN");
        }
        return await Inspect("ALLOWED_NOW");
    }

    private static string OriginalRequestHash(Guid version, Guid floor, Guid batch, SpaceMasterCheck request)
    {
        var master = request.Master;
        var coding = request.Coding;
        if (batch == Guid.Empty || (master == null) == (coding == null) ||
            (coding?.CommandBatchId ?? master?.Elements?.CommandBatchId ?? master?.Layout?.CommandBatchId) != batch)
            throw Invalid("commandBatchId", "核对需要同一编号的原命令。");
        if (coding != null)
        {
            ValidateCodingApplyRequest(coding);
            return CodingRequestHash(version, floor, coding);
        }
        if ((master!.Elements == null) == (master.Layout == null) ||
            master.Elements != null && master.Elements.ExpectedContentRevision == null ||
            master.ProposalHash == null || !IsSha256(master.ProposalHash))
            throw Invalid("commands", "请提供完整的图元或布局原命令和预览摘要。");
        var input = master.Layout != null
            ? LayoutInputHash(version, floor, master.Layout, null)
            : ElementInputHash(version, floor, master.Elements!);
        return ReviewedHash(input, master.ProposalHash);
    }

    private static string ElementInputHash(Guid version, Guid floor, ApplySpaceElementCommandBatchRequest request) =>
        Hash($"{version:D}\n{floor:D}\n" + JsonSerializer.Serialize(request, JsonOptions));

    private static string LayoutInputHash(Guid version, Guid floor, ApplySpaceLayoutCommandBatchRequest request, string? binding) =>
        Hash($"layout\n{version:D}\n{floor:D}\n" + (binding == null ? "" : binding + "\n") +
            JsonSerializer.Serialize(request, JsonOptions));

    private static string ReviewedHash(string input, string? expected) => Hash($"master\n{input}\n{expected}");

    private static string CodingRequestHash(Guid version, Guid floor, ApplySpaceLocationCodesRequest request) =>
        Hash($"location-coding\n{version:D}\n{floor:D}\n" + JsonSerializer.Serialize(request, JsonOptions));

    private async Task<bool> CheckCodingAdmissionAsync(Guid versionId, Guid floorId,
        ApplySpaceLocationCodesRequest command, CancellationToken ct)
    {
        await using var tx = await BeginModelEditAsync(ct);
        var model = await FindModelByVersionAsync(versionId, ct);
        EnsureWritable(model);
        var plan = await PrepareCodingAsync(model, versionId, floorId, command, ct);
        await CheckOwnCommandIdsAsync(versionId, floorId,
            plan.Items.Select(x => CodingCommandId(command.CommandBatchId, x.LocationLogicalId)).ToArray(),
            SpaceErrorCodes.CodingConflict, ct);
        await EnsureActiveEditLeaseAsync(versionId, floorId, command.LeaseId, command.ClientInstanceId, ct);
        await EndPreviewAsync(tx, ct);
        return true;
    }

    private static Guid CodingCommandId(Guid batch, Guid location) =>
        OperationId(Hash($"location-coding-command\n{batch:D}\n{location:D}"));

    // 只能用本人在本版本、本楼层已可读取的记录预判命令主键冲突，不探查其他提交人的登记。
    private async Task CheckOwnCommandIdsAsync(Guid version, Guid floor, Guid[] ids, string code, CancellationToken ct)
    {
        if (await (from record in _context.ElementCommandRecords.AsNoTracking()
                   join batch in _context.ElementCommandBatches on record.CommandBatchId equals batch.Id
                   where batch.ModelVersionId == version && batch.FloorLogicalId == floor &&
                       batch.AppliedBy == _execution.ActorId && ids.Contains(record.Id)
                   select record.Id).AnyAsync(ct))
            throw Conflict(code, "命令编号已用于其他批次，请重新预览。", "reload-floor-scene");
    }

    private async Task<T?> ReadOwnBatchAsync<T>(Guid versionId, Guid floorLogicalId, Guid commandBatchId,
        Func<IQueryable<SpaceElementCommandBatch>, Task<T?>> read, CancellationToken ct) where T : struct
    {
        EnsureExecutionContext();
        // 独立读事务不接收本事务临时写入或保存点内的结果。
        if (_context.Database.CurrentTransaction != null || _writeAuthority == null) return null;
        try
        {
            EnsureInternalEditor();
            await using var tx = await SpaceDesignWriteTransaction.BeginForPermissionAsync(_context, _writeAuthority,
                "space:model:read", ct);
            var model = await FindModelByVersionAsync(versionId, ct);
            EnsureReadable(model);
            if (!await _context.FloorRevisions.AsNoTracking().AnyAsync(x => x.ModelVersionId == versionId &&
                x.LogicalId == floorLogicalId, ct)) return null;
            var result = await read(_context.ElementCommandBatches.AsNoTracking()
                .Where(x => x.ModelVersionId == versionId && x.FloorLogicalId == floorLogicalId &&
                    x.Id == commandBatchId && x.AppliedBy == _execution.ActorId));
            await CommitModelEditAsync(tx, ct);
            return result;
        }
        catch (SpaceProblemException error) when (error.StatusCode is 403 or 404) { return null; }
    }

    // 原子保护只需要知道引用是否存在。仓库锚一旦存在即保护，无须披露库存、订单、容器或按编码推断身份。
    private async Task<Dictionary<Guid, Reference>> ReadReferencesAsync(SpaceModel model, Guid versionId,
        Guid[] ids, bool coding, CancellationToken ct)
    {
        var refs = new Dictionary<Guid, Reference>();
        void Protect(Guid id, string reason, string evidence, bool published = false)
        {
            refs.TryGetValue(id, out var previous);
            refs[id] = new(previous?.Reason ?? reason, Hash($"{previous?.Evidence}\n{reason}\n{evidence}"),
                published || previous?.Published == true, reason == "wms-bound" || previous?.Bound == true);
        }
        var tenant = _execution.TenantId;
        if (_context.Database.IsNpgsql() && (_writeAuthority != null || _codingRules is Cp6SpaceLocationCodeRuleProvider))
        {
            if (_writeAuthority is not ISpaceDraftSourceWriter writer)
                throw new SpaceProblemException("SPACE_AUTHORITY_UNAVAILABLE", 503, "暂时无法核对原位置，请稍后重试。", retryable: true);
            await writer.HoldReferencesAsync(_context, coding, ct);
            var anchors = await _context.Database.SqlQuery<Anchor>($"""
                SELECT a.id AS "Id",a.reason AS "Reason",a.evidence AS "Evidence",a.published AS "Published"
                FROM (
                    SELECT "Id" id,'wms-bound' reason,"Version"::text evidence,1 priority,false published FROM public."T_WmsBin"
                    WHERE "TenantId"={tenant} AND "Id"=ANY({ids})
                    UNION ALL SELECT s,'mapping-reference',digest,2,false FROM cp6_wms_space_target_v1.definitions d,
                        LATERAL unnest(d.member_ids) s WHERE tenant_id={tenant} AND member_ids && {ids} AND s=ANY({ids})
                    UNION ALL SELECT "Id",'published-reference',"Version"::text,3,"Status"=1 FROM public."Space_Location"
                    WHERE "TenantId"={tenant} AND "Id"=ANY({ids}) AND ("Status"<>0 OR "Version">0 OR "CodeOrigin"<>1)
                    UNION ALL SELECT source_id,'source-reference',operation_id::text,4,false FROM cp6_space_source_v1.observations
                    WHERE tenant_id={tenant} AND site_id={model.SiteId} AND source_id=ANY({ids})
                ) a ORDER BY a.id,a.priority,a.evidence DESC
                """).ToArrayAsync(ct);
            foreach (var anchor in anchors) Protect(anchor.Id, anchor.Reason, anchor.Evidence, anchor.Published);
        }
        if (ids.Length == 0) return refs;
        var published = await (from l in _context.LocationRevisions.AsNoTracking()
            join v in _context.Versions.AsNoTracking() on l.ModelVersionId equals v.Id
            where v.ModelId == model.Id && (v.Status == SpaceVersionStatus.Published || v.Status == SpaceVersionStatus.Superseded)
                && ids.Contains(l.LogicalId) select new { l.LogicalId, v.Id, v.Status, l.LifecycleState }).OrderBy(x => x.Id).ToArrayAsync(ct);
        foreach (var item in published) Protect(item.LogicalId, "published-reference", item.Id.ToString("D"),
            item.Status == SpaceVersionStatus.Published && item.LifecycleState == SpaceLifecycleState.Active);
        var links = await _context.LocationExternalBindings.AsNoTracking()
            .Where(x => x.ModelVersionId == versionId && ids.Contains(x.LocationLogicalId))
            .OrderBy(x => x.Id).Select(x => new { x.LocationLogicalId, x.Id }).ToArrayAsync(ct);
        foreach (var link in links) Protect(link.LocationLogicalId, "wms-bound", link.Id.ToString("D"));
        var adoptions = await _context.WmsAdoptions.AsNoTracking().Where(x => x.SiteId == model.SiteId &&
            x.LocationLogicalId.HasValue && ids.Contains(x.LocationLogicalId.Value)).OrderBy(x => x.Id)
            .Select(x => new { x.LocationLogicalId, x.WmsStateHash }).ToArrayAsync(ct);
        foreach (var item in adoptions) Protect(item.LocationLogicalId!.Value, "wms-bound", item.WmsStateHash);
        return refs;
    }

    private sealed class Anchor
    {
        public Guid Id { get; init; }
        public string Reason { get; init; } = "";
        public string Evidence { get; init; } = "";
        public bool Published { get; init; }
    }

    private static string Values(PropertyValues values) =>
        JsonSerializer.Serialize(values.Properties.Where(x => x.Name is not
            ("Id" or "TenantId" or "ModelVersionId" or "RowVersion" or "CreatedAtUtc" or "ModifiedAtUtc" or "CreatedBy" or "ModifiedBy"
                or "ManualCorrectionUpdatedAtUtc"))
            .OrderBy(x => x.Name, StringComparer.Ordinal).ToDictionary(x => x.Name, x => values[x]), JsonOptions);

    private async Task<Guid[]> ReviewChangesAsync(SpaceModel model, SpaceModelVersion version, SpaceFloorRevision floor,
        Guid batchId, string inputHash, Review? review, CancellationToken ct)
    {
        RequireActiveDraft(model, version);
        var entries = _context.ChangeTracker.Entries<SpaceRevisionEntity>()
            .Where(x => x.Entity.ModelVersionId == version.Id && x.Entity is not SpaceFloorRevision).ToArray();
        var racks = entries.Where(x => x.Entity is SpaceRackRevision && x.State != EntityState.Unchanged)
            .Select(x => x.Entity.LogicalId).ToHashSet();
        racks.UnionWith(entries.Where(x => x.Entity is SpaceRackLevelRevision && x.State != EntityState.Unchanged)
            .Select(x => ((SpaceRackLevelRevision)x.Entity).RackLogicalId));
        var reassigned = entries.Where(x => x.Entity is SpaceRackRevision && x.State == EntityState.Modified &&
            x.Properties.Any(p => p.IsModified && p.Metadata.Name is
                nameof(SpaceRackRevision.ZoneLogicalId) or nameof(SpaceRackRevision.AisleLogicalId) or
                nameof(SpaceRackRevision.FloorLogicalId) or nameof(SpaceRackRevision.RackCode)))
            .Select(x => x.Entity.LogicalId).ToHashSet();
        var affected = entries.Where(x => x.State != EntityState.Unchanged ||
            x.Entity is SpaceLocationRevision l && l.RackLogicalId.HasValue && racks.Contains(l.RackLogicalId.Value))
            .OrderBy(x => x.Entity.LogicalId).ToArray();
        var ids = affected.Where(x => x.Entity is SpaceLocationRevision).Select(x => x.Entity.LogicalId).ToArray();
        var refs = await ReadReferencesAsync(model, version.Id, ids, false, ct);
        var changes = new List<SpaceMasterChange>(affected.Length);
        foreach (var entry in affected)
        {
            var item = entry.Entity;
            var reference = item is SpaceLocationRevision ? refs.GetValueOrDefault(item.LogicalId) : null;
            var reason = reference?.Reason;
            var before = entry.State == EntityState.Added ? null : Values(entry.OriginalValues);
            var after = Values(entry.CurrentValues);
            var blocked = false;
            if (item is SpaceLocationRevision location)
            {
                reason ??= CodingProtectionReason(location);
                // 退役只改本草稿的生命周期。受保护的父项归属或编码即使不在库位行上也要核对。
                var retiring = entry.State == EntityState.Modified &&
                    location.LifecycleState == SpaceLifecycleState.RemoveRequested &&
                    entry.Properties.All(p => !p.IsModified || p.Metadata.Name == nameof(location.LifecycleState));
                var canRetire = retiring && (reference == null && location.ExternalBindingState == SpaceExternalBindingState.Unbound ||
                    review != null && (reference?.Published == true || reference?.Bound == true ||
                        location.ExternalBindingState != SpaceExternalBindingState.Unbound));
                blocked = reason != null && (location.RackLogicalId is Guid parent && reassigned.Contains(parent) ||
                    before != after && !canRetire);
            }
            var conflict = blocked ? "protected-location" : review?.Conflicts.GetValueOrDefault(item.LogicalId);
            if (item is SpaceLocationRevision { LocationCode.Length: > 100 } &&
                (entry.State == EntityState.Added || entry.Property(nameof(SpaceLocationRevision.LocationCode)).IsModified))
                conflict = "invalid-code";
            changes.Add(new(item.GetType().Name, item.LogicalId, before, after, reason, conflict, reference?.Published == true));
        }
        var hash = Hash(JsonSerializer.Serialize(new
        {
            _execution.TenantId, model.SiteId, version.Id, floor.LogicalId, floor.Revision,
            version.ContentRevision, inputHash, changes, references = refs.OrderBy(x => x.Key)
        }, JsonOptions));
        if (review != null)
        {
            review.Result = new(version.Id, floor.LogicalId, batchId, floor.Revision, version.ContentRevision,
                hash, changes, default);
            if (review.Expected == null) return ids;
            if (review.Expected != hash)
                throw Conflict(SpaceErrorCodes.CodingProposalStale, "草稿或关联事实已变化，请重新预览。", "preview-master-again");
        }
        if (changes.Any(x => x.Conflict == "protected-location"))
            throw Conflict("SPACE_LOCATION_REFERENCED", "受保护位置不能改码或改挂。移除或缩格须先预览并确认退役。", "preview-master-again");
        if (changes.Any(x => x.Conflict != null) || review?.Conflicts.Count > 0)
            throw Conflict(SpaceErrorCodes.CodingConflict, "编码存在冲突或超过 100 字符，请调整后重新预览。", "preview-master-again");
        return ids;
    }

    private async Task ProcessMasterChangesAsync(SpaceModel model, SpaceModelVersion version, Guid floor, Guid batch,
        Guid[] locations, Review? review, CancellationToken ct)
    {
        if (review is { Expected: null }) return;
        if (version.Purpose == SpaceModelVersionPurpose.Production && locations.Length > 0 &&
            _context.Database.IsNpgsql() && _writeAuthority is ISpaceDraftSourceWriter writer)
        {
            var content = version.ContentRevision - 1;
            if (review?.CheckingRegistration == true)
                await writer.CheckDesignAsync(_context, model.SiteId, version.Id, floor, content, batch, locations, ct);
            else
                await writer.SaveDesignAsync(_context, model.SiteId, version.Id, floor, content, batch, locations, ct);
        }
        else if (review?.CheckingRegistration != true)
            await _context.SaveChangesAsync(ct);
    }

    private async Task EndPreviewAsync(IDbContextTransaction tx, CancellationToken ct)
    {
        if (_writeAuthority != null && _context.Database.IsNpgsql())
            await _writeAuthority.ConfirmSessionAsync(_context, ct);
        _context.ChangeTracker.Clear();
        await tx.RollbackAsync(ct);
    }

    private async Task AuthorizeReplayAsync(SpaceElementCommandBatch batch, Review? review, CancellationToken ct)
    {
        if (batch.AppliedBy != _execution.ActorId)
            throw NotFound(SpaceErrorCodes.VersionNotFound, "设计版本");
        // 旧写入口已经在本事务核过当前编辑权和站点。新预览确认的重放继续核读权。
        if (review == null || !_context.Database.IsNpgsql()) return;
        if (_writeAuthority == null || _context.Database.CurrentTransaction == null)
            throw NotFound(SpaceErrorCodes.VersionNotFound, "设计版本");
        await _writeAuthority.AuthorizeAsync(_context, "space:model:read", ct);
        EnsureReadable(await FindModelByVersionAsync(batch.ModelVersionId, ct));
    }
}
