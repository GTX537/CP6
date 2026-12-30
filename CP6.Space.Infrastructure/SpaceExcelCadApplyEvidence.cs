using System.Text.Json;
using CP6.Space.Application;
using CP6.Space.Contracts;
using CP6.Space.Domain;
using Microsoft.EntityFrameworkCore;
using static CP6.Space.Infrastructure.SpaceExcelCadApplyService;

namespace CP6.Space.Infrastructure;

// 只在首次确认时按代码选版。其后核对原编号，既不搜索替代版，也不回写旧制品。
internal static class SpaceExcelCadApplyEvidence
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly StringComparer Codes = StringComparer.OrdinalIgnoreCase;
    internal const string Rematch = "原预览缺少版本化证据，请重新匹配后确认。";
    internal const int MaximumPayloadLength = 65_536;
    internal const string CapacityMessage = "本次选中的模板和来源证据超过作业容量，请先拒绝不应用的行或分批匹配。";

    internal static string PlanHash(string inputHash) => Hash($"space-excel-cad-apply-plan-v3\n{inputHash}");

    internal static bool Valid(SpaceExcelCadApplyJobPayload payload)
    {
        if (payload.SchemaVersion < SpaceExcelCadApplyVersions.PinnedPayloadSchemaVersion)
            return payload.Pinned == null;
        var p = payload.Pinned;
        if (payload.SchemaVersion == SpaceExcelCadApplyVersions.ReviewedPayloadSchemaVersion)
        {
            if (p?.ReviewCount is not > 0 || !IsSha256(p.ReviewsSha256))
                return false;
        }
        else if (p?.ReviewCount != null || p?.ReviewsSha256 != null) return false;
        return p is not null && p.SiteId != Guid.Empty && p.ArtifactFileId != Guid.Empty &&
            p.CadArtifactId != Guid.Empty && p.CadArtifactFileId != Guid.Empty &&
            IsSha256(p.MatchInputSha256) && IsSha256(p.ArtifactFileSha256) && IsSha256(p.ProposalSha256) &&
            IsSha256(p.WorkbookProjectionSha256) && IsSha256(p.EditorSnapshotSha256) &&
            IsSha256(p.CadArtifactFileSha256) && IsSha256(p.PreviewSetSha256) && IsSha256(p.BindingsSha256) &&
            SourceValid(p.Excel) && SourceValid(p.Cad) && p.Excel.SourceId == payload.ExcelSourceId &&
            p.Excel.SourceId != p.Cad.SourceId &&
            (p.BindingAuthority == null || (p.BindingAuthority.SiteId == p.SiteId &&
                !string.IsNullOrWhiteSpace(p.BindingAuthority.WarehouseCode) &&
                !string.IsNullOrWhiteSpace(p.BindingAuthority.AdapterId))) &&
            p.Templates != null && p.Templates.All(t => t != null && !string.IsNullOrWhiteSpace(t.Code) &&
                t.AssetId != Guid.Empty && t.VersionId != Guid.Empty && t.VersionNo > 0 &&
                Enum.IsDefined(t.Scope) && (t.Scope == SpaceAssetScope.System) == (t.OwnerTenantId == Guid.Empty) &&
                IsSha256(t.ContentHash) && IsSha256(t.DefinitionSha256)) &&
            p.Templates.Select(t => t.Code).Distinct(Codes).Count() == p.Templates.Count;

        static bool SourceValid(SpaceImportSourceV1 s) => s != null && s.SourceId != Guid.Empty &&
            s.FileId != Guid.Empty && s.JobId != Guid.Empty && s.AttemptId != Guid.Empty && s.SizeBytes > 0 &&
            !string.IsNullOrWhiteSpace(s.OriginalName) && !string.IsNullOrWhiteSpace(s.ParserVersion) &&
            s.MappingProfileId != Guid.Empty && s.MappingProfileVersion > 0 &&
            IsSha256(s.Sha256) && IsSha256(s.MappingDefinitionSha256);
    }

    internal static bool MatchesOriginal(SpaceExcelCadApplyPins p, SpaceExcelCadMatchArtifactV1 artifact,
        SpaceFile file, string matchHash) =>
        artifact.Import is { } proof && p.SiteId == proof.SiteId && p.MatchInputSha256 == matchHash &&
        p.ArtifactFileId == file.Id && p.ArtifactFileSha256 == file.Sha256 &&
        p.ProposalSha256 == artifact.Preview.MatchPreviewSha256 &&
        p.WorkbookProjectionSha256 == artifact.Preview.WorkbookProjectionSha256 &&
        p.EditorSnapshotSha256 == artifact.Preview.EditorSnapshotSha256 &&
        p.Excel == proof.Excel && p.Cad == proof.Cad && p.CadArtifactId == artifact.CadPreviewSetArtifactId &&
        p.CadArtifactFileId == proof.CadArtifactFileId && p.CadArtifactFileSha256 == proof.CadArtifactFileSha256 &&
        p.PreviewSetSha256 == proof.PreviewSetSha256 &&
        (p.ReviewCount == null ? proof.Reviews.Count == 0 :
            p.ReviewCount == proof.Reviews.Count && p.ReviewsSha256 == ReviewDigest(proof.Reviews)) &&
        p.Templates.Select(t => t.Code).SequenceEqual(TemplateCodes(artifact), Codes);

    private static string ReviewDigest(IReadOnlyList<SpaceImportReviewV1> reviews) =>
        Hash(JsonSerializer.Serialize(reviews, Json));

    internal static async Task<SpaceExcelCadApplyPins> CaptureAsync(SpaceContext db, IServiceProvider services,
        ISpaceExcelMappingService mappings, SpaceModelVersion version, SpaceExcelCadMatchArtifactV1 artifact,
        SpaceFile file, SpaceReviewedImport? chain, IReadOnlyList<SpaceExcelCadTemplatePin>? originalTemplates, CancellationToken ct)
    {
        var proof = artifact.Import ?? throw new InvalidDataException(Rematch);
        var (matchHash, input) = await VerifySourcesAsync(db, services, mappings, version, artifact, ct);
        if (proof.Reviews.Count > 0) SpaceImportSelection.From(artifact).Validate(artifact);
        var templates = originalTemplates ?? await SelectTemplatesAsync(db, TemplateCodes(artifact), ct);
        if (proof.Reviews.Count > 0)
        {
            await SpaceReviewedImport.VerifyAsync(db, services, chain, artifact, input, templates, ct);
            if (originalTemplates != null)
            {
                var current = await SelectTemplatesAsync(db, TemplateCodes(artifact), ct);
                if (templates.Except(current).FirstOrDefault() is { } changed)
                    throw new InvalidDataException(SpaceReviewedImport.TemplateChanged(changed.Code));
            }
        }
        await VerifyTemplatesAsync(db, templates, ct);
        var locations = await db.LocationRevisions.AsNoTracking().Where(x => x.ModelVersionId == version.Id).ToArrayAsync(ct);
        var bindings = await db.LocationExternalBindings.AsNoTracking().Where(x => x.ModelVersionId == version.Id).ToArrayAsync(ct);
        var authority = await BindingAuthorityAsync(services, artifact, ct);
        var evidence = await BindingsAsync(db, version.Id, artifact, locations, bindings, authority, ct);
        return Pins(artifact, file, matchHash, evidence.Digest, authority, templates, proof.Reviews.Count,
            proof.Reviews.Count == 0 ? null : ReviewDigest(proof.Reviews));
    }

    private static SpaceExcelCadApplyPins Pins(SpaceExcelCadMatchArtifactV1 artifact, SpaceFile file,
        string matchHash, string bindingHash, SpaceExcelBindingAuthority? authority,
        IReadOnlyList<SpaceExcelCadTemplatePin> templates, int reviewCount, string? reviewsHash)
    {
        var proof = artifact.Import!;
        return new(proof.SiteId, matchHash, file.Id, file.Sha256!, artifact.Preview.MatchPreviewSha256,
            artifact.Preview.WorkbookProjectionSha256, artifact.Preview.EditorSnapshotSha256, proof.Excel, proof.Cad,
            artifact.CadPreviewSetArtifactId, proof.CadArtifactFileId, proof.CadArtifactFileSha256, proof.PreviewSetSha256,
            bindingHash, authority, templates)
        {
            ReviewCount = reviewCount == 0 ? null : reviewCount,
            ReviewsSha256 = reviewsHash
        };
    }

    // 查看和受理审核时按正式载荷计长。尚未分配的编号及摘要长度固定，不写入任何预估值。
    internal static async Task<bool> ExceedsCapacityAsync(SpaceContext db, IServiceProvider services,
        SpaceExcelCadMatchArtifactV1 artifact, SpaceFile file, SpaceImportReviewV1? next, CancellationToken ct)
    {
        if (artifact.Import is not { } proof) return false;
        if (next != null)
            artifact = artifact with { Import = proof with { Reviews = [..proof.Reviews, next] } };
        var codes = TemplateCodes(artifact);
        var templates = await SelectTemplatesAsync(db, codes, ct, availableOnly: true);
        SpaceExcelBindingAuthority? authority;
        try { authority = await BindingAuthorityAsync(services, artifact, ct); }
        catch (InvalidDataException) { authority = null; } // 缺少绑定依据由原资格门处理，不能挡住拒绝行。
        var reviews = artifact.Import!.Reviews;
        // 已开始审核时，为每个未审行至少留出一次决定的计数位。
        var count = reviews.Count == 0 ? 0 :
            reviews.Count + artifact.Preview.Rows.Count - reviews.Select(r => r.ExcelRowId).Distinct().Count();
        var digest = artifact.ArtifactPayloadSha256;
        var pins = Pins(artifact, file, digest, digest, authority, templates, count, count == 0 ? null : digest);
        var request = new ConfirmSpaceExcelCadMatchRequest(true, Guid.Empty, digest, artifact.ExpectedContentRevision,
            Guid.Empty, Guid.Empty, long.MaxValue);
        var payload = BuildPayload(artifact, request, Guid.Empty, pins);
        var size = JsonSerializer.Serialize(payload, Json).Length;
        if (size <= MaximumPayloadLength) return false;
        // 楼层修订最多占 19 位，仅边界附近需要读取实际位数。
        if (size > MaximumPayloadLength + 18) return true;
        var floorRevision = await db.FloorRevisions.AsNoTracking().Where(f =>
            f.ModelVersionId == artifact.ModelVersionId && f.LogicalId == artifact.FloorLogicalId)
            .Select(f => f.Revision).SingleOrDefaultAsync(ct);
        return JsonSerializer.Serialize(payload with { ExpectedFloorRevision = floorRevision }, Json).Length > MaximumPayloadLength;
    }

    internal static async Task<bool> CanConfirmReviewedAsync(SpaceContext db, IServiceProvider services,
        SpaceExcelCadMatchArtifactV1 artifact, SpaceExcelCadMatchJobPayload input, SpaceReviewedImport chain, CancellationToken ct)
    {
        if (services.GetService(typeof(ISpaceArtifactWriteAuthority)) == null) return false;
        try
        {
            SpaceImportSelection.From(artifact).Validate(artifact);
            var templates = await SelectTemplatesAsync(db, TemplateCodes(artifact), ct);
            await SpaceReviewedImport.VerifyAsync(db, services, chain, artifact, input, templates, ct);
            var authority = await BindingAuthorityAsync(services, artifact, ct);
            var locations = await db.LocationRevisions.AsNoTracking().Where(x => x.ModelVersionId == artifact.ModelVersionId).ToArrayAsync(ct);
            var bindings = await db.LocationExternalBindings.AsNoTracking().Where(x => x.ModelVersionId == artifact.ModelVersionId).ToArrayAsync(ct);
            await BindingsAsync(db, artifact.ModelVersionId, artifact, locations, bindings, authority, ct);
            return true;
        }
        catch (Exception e) when (e is InvalidDataException or JsonException or SpaceJobProcessingException)
        {
            // 资格变化只关闭新确认，不隐藏已封存的逐行决定。
            return false;
        }
    }

    // 两道门核对同一份匹配输入、两次成功解析和实际文件。不能由当前来源补造预览缺失的字段。
    internal static async Task<(string Hash, SpaceExcelCadMatchJobPayload Input)> VerifySourcesAsync(SpaceContext db, IServiceProvider services,
        ISpaceExcelMappingService mappings, SpaceModelVersion version, SpaceExcelCadMatchArtifactV1 artifact,
        CancellationToken ct)
    {
        var proof = artifact.Import ?? throw new InvalidDataException(Rematch);
        if (await SpaceImportPreviewService.Successors(db, artifact.MatchJobId).AnyAsync(ct))
            throw new InvalidDataException("原匹配已有后继审核，请重新核对最新预览。");
        if (artifact.TenantId != db.CurrentTenantId || (!artifact.Preview.CanConfirm && proof.Reviews.Count == 0) ||
            proof.ProviderStatus != SpaceImportProof.Qualified ||
            !await db.Models.AsNoTracking().AnyAsync(m => m.Id == version.ModelId && m.SiteId == proof.SiteId &&
                m.Mode == SpaceModelMode.DesignV1 && m.CutoverState == SpaceModelCutoverState.DesignV1, ct) ||
            !SpaceImportPreviewService.Approved(services, db.CurrentTenantId, proof.SiteId,
                proof.ProviderKey, proof.ProviderVersion, proof.Cad))
            throw new InvalidDataException("站点、审核或 CAD 提供方资格未核实，请重新匹配。");

        var jobs = await db.Jobs.AsNoTracking().Where(x => x.Id == artifact.MatchJobId ||
            x.Id == proof.Excel.JobId || x.Id == proof.Cad.JobId).ToDictionaryAsync(x => x.Id, ct);
        var match = Job(artifact.MatchJobId, SpaceJobType.ExcelCadMatch, proof.Excel.SourceId);
        var excel = Job(proof.Excel.JobId, SpaceJobType.ExcelPreview, proof.Excel.SourceId);
        var cad = Job(proof.Cad.JobId, SpaceJobType.CadParse, proof.Cad.SourceId);
        var input = JsonSerializer.Deserialize<SpaceExcelCadMatchJobPayload>(match.PayloadJson, Json);
        if (input?.Input == null || input.Review != proof.Reviews.LastOrDefault() ||
            input.SchemaVersion != SpaceExcelCadMatchArtifactVersions.SchemaVersion ||
            input.ModelVersionId != version.Id || input.FloorLogicalId != artifact.FloorLogicalId ||
            input.ExpectedContentRevision != artifact.ExpectedContentRevision || input.ExcelSourceId != proof.Excel.SourceId ||
            input.CadSourceId != proof.Cad.SourceId || input.PreflightJobId != excel.Id || input.CadParseJobId != cad.Id ||
            input.Input != new SpaceImportInputV1(proof.Excel.FileId, proof.Excel.Sha256, proof.Cad.FileId,
                proof.Cad.Sha256, excel.InputHash, cad.InputHash, artifact.CadPreviewSetArtifactId, proof.CadArtifactFileSha256))
            throw new InvalidDataException(Rematch);

        var files = services.GetService(typeof(ISpaceFileStore)) as ISpaceFileStore
            ?? throw new InvalidDataException("无法核验导入来源文件。");
        await Source(proof.Excel, excel, "Excel");
        await Source(proof.Cad, cad, "CAD");
        var preview = await db.Files.AsNoTracking().SingleOrDefaultAsync(f => f.Id == proof.CadArtifactFileId, ct);
        if (preview == null || preview.Sha256 != proof.CadArtifactFileSha256 ||
            !await SpaceImportPreviewService.CurrentAsync(db, version, artifact, ct))
            throw new InvalidDataException("草稿、坐标或 CAD 预览制品已失效，请重新匹配。");
        await CheckFile(preview, "CAD 预览制品");
        if (await db.Issues.AsNoTracking().AnyAsync(i => i.JobId == excel.Id && i.Severity == SpaceIssueSeverity.Blocking, ct))
            throw new InvalidDataException("Excel 预检存在阻断项，请修正后重新匹配。");
        SpaceExcelMappingProfileDto profile;
        try { profile = await mappings.GetProfileAsync(proof.Excel.MappingProfileId, proof.Excel.MappingProfileVersion, ct); }
        catch (SpaceProblemException e) when (e.StatusCode == 404)
        {
            throw new InvalidDataException("固定的 Excel 映射版本不存在，请重新匹配。", e);
        }
        if (profile.Id != proof.Excel.MappingProfileId || profile.Version != proof.Excel.MappingProfileVersion ||
            profile.DefinitionHash != proof.Excel.MappingDefinitionSha256 ||
            Hash(JsonSerializer.Serialize(profile.Definition, Json)) != profile.DefinitionHash)
            throw new InvalidDataException("固定的 Excel 映射内容已变化，请重新匹配。");
        return (match.InputHash, input);

        SpaceJob Job(Guid id, SpaceJobType type, Guid source)
        {
            if (!jobs.TryGetValue(id, out var job) || job.Status != SpaceJobStatus.Succeeded || job.JobType != type ||
                job.SubjectType != SpaceJobSubjectType.ModelSource || job.SubjectId != source ||
                Hash(job.PayloadJson) != job.InputHash)
                throw new InvalidDataException("原匹配或解析作业与封存输入不一致，请重新匹配。");
            return job;
        }

        async Task Source(SpaceImportSourceV1 expected, SpaceJob job, string kind)
        {
            var pair = await (from s in db.Sources.AsNoTracking() join f in db.Files.AsNoTracking() on s.FileId equals f.Id
                where s.Id == expected.SourceId && s.ModelVersionId == version.Id select new { Source = s, File = f })
                .SingleOrDefaultAsync(ct);
            if (pair == null || pair.Source.State != SpaceSourceState.PreviewReady ||
                pair.Source.FileId != expected.FileId || pair.Source.Sha256 != expected.Sha256 ||
                (job == excel ? pair.Source.SourceType != SpaceSourceType.Excel :
                    pair.Source.SourceType is not (SpaceSourceType.Dxf or SpaceSourceType.Dwg)))
                throw new InvalidDataException($"{kind} 来源文件或状态已变化，请重新匹配。");
            if (pair.Source.MappingProfileId != expected.MappingProfileId ||
                pair.Source.MappingProfileVersion != expected.MappingProfileVersion ||
                pair.Source.ParserVersion != expected.ParserVersion ||
                await SpaceImportPreviewService.SourceAsync(db, pair.Source, pair.File, job,
                    expected.MappingDefinitionSha256, ct) != expected)
                throw new InvalidDataException($"{kind} 解析或映射版本已变化，请重新匹配。");
            await CheckFile(pair.File, $"{kind} 来源文件");
        }

        async Task CheckFile(SpaceFile file, string kind)
        {
            try { await using var stream = await SpaceImportPreviewService.OpenVerifiedAsync(files, file, ct); }
            catch (Exception e) when (e is IOException or InvalidDataException)
            {
                throw new InvalidDataException($"{kind}缺失或内容摘要已变化，请重新匹配。", e);
            }
        }
    }

    internal static async Task<SpaceExcelBindingAuthority?> BindingAuthorityAsync(IServiceProvider services,
        SpaceExcelCadMatchArtifactV1 artifact, CancellationToken ct)
    {
        if (!SpaceImportSelection.From(artifact).Members.Any(x => x.TargetSheet == "Bindings")) return null;
        var proof = artifact.Import!;
        if (services.GetService(typeof(ISpaceExcelBindingAuthorityResolver)) is not ISpaceExcelBindingAuthorityResolver resolver ||
            await resolver.ResolveAsync(proof.SiteId, ct) is not { } authority || authority.SiteId != proof.SiteId ||
            string.IsNullOrWhiteSpace(authority.AdapterId) || string.IsNullOrWhiteSpace(authority.WarehouseCode))
            throw new InvalidDataException("无法确认原站点的绑定仓库和适配器。");
        return authority;
    }

    internal sealed record BindingEvidence(string Digest, IReadOnlySet<Guid> ProtectedLocations);

    internal static async Task<BindingEvidence> BindingsAsync(SpaceContext db, Guid version, SpaceExcelCadMatchArtifactV1 artifact,
        IReadOnlyList<SpaceLocationRevision> locations, IReadOnlyList<SpaceLocationExternalBinding> bindings,
        SpaceExcelBindingAuthority? authority, CancellationToken ct)
    {
        var proof = artifact.Import ?? throw new InvalidDataException(Rematch);
        // 采纳时的编码和逻辑归属才是绑定身份。目录刷新时观察到的编码、状态和版本不参与比较。
        var adopted = await db.WmsAdoptions.AsNoTracking()
            .Where(x => x.SiteId == proof.SiteId && x.LocationLogicalId != null)
            .OrderBy(x => x.AdapterId).ThenBy(x => x.WmsLogicalId).Select(x => new
            {
                LocationId = x.LocationLogicalId!.Value, x.BoundLocationCode, x.AdapterId, x.WmsLogicalId, x.ExternalLocationId
            }).ToArrayAsync(ct);
        var byCode = locations.ToLookup(l => l.LocationCode, Codes);
        var adoptedByCode = adopted.ToLookup(a => a.BoundLocationCode, Codes);
        var adoptedByLocation = adopted.ToLookup(a => a.LocationId);
        var protectedIds = adopted.Select(a => a.LocationId).ToHashSet();
        protectedIds.UnionWith(locations.Where(l => l.ExternalBindingState != SpaceExternalBindingState.Unbound)
            .Select(l => l.LogicalId));
        var selection = SpaceImportSelection.From(artifact);
        var racks = selection.Racks.ToLookup(r => r.Values.RackCode, Codes);
        var targets = new Dictionary<string, Guid?>(Codes);
        foreach (var row in selection.Members.Where(m => m.TargetSheet == "Locations"))
        {
            var code = row.Values.GetValueOrDefault("LocationCode")?.Trim();
            if (string.IsNullOrWhiteSpace(code) || byCode[code].Count() > 1 || targets.ContainsKey(code))
                throw new InvalidDataException($"库位「{code}」编码为空或重复，请核对库位表后重新匹配。");
            var location = byCode[code].SingleOrDefault();
            targets.Add(code, location?.LogicalId);
            if (adoptedByCode[code].Any(a => a.LocationId != location?.LogicalId))
                throw new InvalidDataException($"库位「{code}」的编码已绑定到另一逻辑库位，请恢复原库位或改用未占用的编码。");
            if (location == null || !protectedIds.Contains(location.LogicalId)) continue;
            if (code != location.LocationCode || adoptedByLocation[location.LogicalId].Any(a => a.BoundLocationCode != code))
                throw new InvalidDataException($"库位「{code}」与正式绑定的编码不一致，请恢复原编码后重新匹配。");
            var rackCode = row.Values.GetValueOrDefault("RackCode")?.Trim();
            var matched = racks[rackCode];
            if (location.FloorLogicalId != artifact.FloorLogicalId || !location.RackLogicalId.HasValue ||
                matched.Count() != 1 || matched.Single().EditorLogicalId != location.RackLogicalId)
                throw new InvalidDataException($"库位「{code}」已绑定，不能改挂到货架「{rackCode}」，请恢复原楼层和货架后重新匹配。");
            if (Enum.TryParse<SpaceLifecycleState>(row.Values.GetValueOrDefault("LifecycleStatus"), true, out var state) &&
                state == SpaceLifecycleState.Disabled)
                throw new InvalidDataException($"库位「{code}」已绑定，不能停用，请保留启用状态后重新匹配。");
        }
        var targetIds = targets.Values.Where(id => id.HasValue).Select(id => id!.Value).ToHashSet();
        if (proof.Reviews.Count > 0)
        {
            var affected = selection.Racks.Where(r => r.EditorLogicalId.HasValue)
                .ToLookup(r => r.EditorLogicalId!.Value);
            var bound = bindings.Select(b => b.LocationLogicalId).ToHashSet();
            foreach (var location in locations.Where(l => l.RackLogicalId.HasValue && !targetIds.Contains(l.LogicalId) &&
                         (protectedIds.Contains(l.LogicalId) || bound.Contains(l.LogicalId))))
            {
                if (affected[location.RackLogicalId!.Value].FirstOrDefault() is { } row)
                    throw new InvalidDataException($"{row.SourceSheet} 第 {row.RowNumber} 行货架「{row.Values.RackCode}」遗漏已绑定库位「{location.LocationCode}」，请保留原库位后重新审核。");
            }
        }
        if (authority != null)
        {
            var existing = bindings.Where(b => Codes.Equals(b.AdapterId, authority.AdapterId) &&
                Codes.Equals(b.WarehouseCode, authority.WarehouseCode)).ToLookup(b => b.ExternalLocationId, Codes);
            var reserved = adopted.Where(a => Codes.Equals(a.AdapterId, authority.AdapterId) && a.ExternalLocationId != null)
                .ToLookup(a => a.ExternalLocationId, Codes);
            var primaryOwners = bindings.Where(b => b.BindingMode == SpaceLocationBindingMode.WmsPrimary)
                .Select(b => b.LocationLogicalId).ToHashSet();
            foreach (var row in selection.Members.Where(m => m.TargetSheet == "Bindings"))
            {
                var external = row.Values.GetValueOrDefault("ExternalLocationId")?.Trim();
                var code = row.Values.GetValueOrDefault("LocationCode")?.Trim();
                if (string.IsNullOrWhiteSpace(external) || string.IsNullOrWhiteSpace(code) ||
                    !targets.TryGetValue(code, out var target) ||
                    row.Values.GetValueOrDefault("WmsWarehouseCode")?.Trim() != authority.WarehouseCode)
                    throw new InvalidDataException($"库位「{code}」的绑定信息不完整或仓库不符，请核对库位、外部编号和站点仓库。");
                // 只允许同一批次内的草稿库位交还彼此的编号，不能挪用批次外或已经采纳的身份。
                if (reserved[external].Any(a => a.LocationId != target) || existing[external].Any(b =>
                        b.LocationLogicalId != target &&
                        (protectedIds.Contains(b.LocationLogicalId) || !targetIds.Contains(b.LocationLogicalId))))
                    throw new InvalidDataException($"库位「{code}」的外部编号「{external}」属于其他库位，请核对原归属后重新匹配。");
                if (target is not Guid id || !protectedIds.Contains(id)) continue;
                var mode = SpaceExcelCadApplyJobStepExecutor.ParseBindingMode(row.Values.GetValueOrDefault("BindingMode"));
                var own = existing[external].Any(b => b.LocationLogicalId == id && b.BindingMode == mode);
                // 正式采纳可能尚无工作表绑定行，只能补回本人已采纳的主编号。
                var ownAdoption = mode == SpaceLocationBindingMode.WmsPrimary && !primaryOwners.Contains(id) &&
                    reserved[external].Any(a => a.LocationId == id);
                if (!own && !ownAdoption)
                    throw new InvalidDataException($"库位「{code}」已绑定，不能更换外部编号或主从关系，请保留原绑定后重新匹配。");
            }
        }
        var digest = Hash(JsonSerializer.Serialize(new
        {
            version, proof.SiteId, authority,
            adopted = adopted.Where(a => targetIds.Contains(a.LocationId)),
            locations = locations.OrderBy(l => l.LogicalId).Select(l => new
            {
                l.LogicalId, l.FloorLogicalId, l.RackLogicalId, l.LocationCode, l.ExternalBindingState
            }),
            bindings = bindings.OrderBy(b => b.Id).Select(b => new
            {
                b.Id, b.LocationLogicalId, b.AdapterId, b.WarehouseCode, b.ExternalLocationId, b.BindingMode
            })
        }, Json));
        return new(digest, protectedIds);
    }

    private static string[] TemplateCodes(SpaceExcelCadMatchArtifactV1 artifact) =>
        SpaceImportSelection.From(artifact).Racks.Select(row => row.Values.RackTemplateCode)
            .Where(code => !string.IsNullOrWhiteSpace(code)).Select(code => code!)
            .Distinct(Codes).OrderBy(code => code, Codes).ToArray();

    private static SpaceExcelCadTemplatePin Template(SpaceAsset asset, SpaceAssetVersion version) =>
        new(asset.AssetCode, asset.Id, asset.Scope, asset.OwnerTenantId, version.Id, version.VersionNo,
            version.ContentHash, Hash(JsonSerializer.Serialize(new
            {
                version.Format, version.ParameterSchemaJson, version.PreviewRef, version.RenderArtifactRef
            }, Json)));

    internal static async Task<SpaceExcelCadTemplatePin?> ReviewTemplateAsync(SpaceContext db,
        SpaceImportReviewV1? review, CancellationToken ct)
    {
        if (review == null || review.Decision == "Reject" || string.IsNullOrWhiteSpace(review.After.RackTemplateCode))
            return null;
        try { return (await SelectTemplatesAsync(db, [review.After.RackTemplateCode], ct)).Single(); }
        catch (InvalidDataException) { return null; } // 仍可保留审核历史，缺版的行不能被应用。
    }

    private static async Task<SpaceExcelCadTemplatePin[]> SelectTemplatesAsync(SpaceContext db,
        string[] codes, CancellationToken ct, bool availableOnly = false)
    {
        if (codes.Length == 0) return [];
        var assets = (await db.Assets.AsNoTracking().Where(a => a.Status == SpaceAssetStatus.Active)
            .ToArrayAsync(ct)).ToLookup(a => a.AssetCode, Codes);
        var selected = new List<SpaceAsset>();
        foreach (var code in codes)
        {
            var visible = assets[code];
            var scope = visible.Any(a => a.Scope == SpaceAssetScope.Tenant) ? SpaceAssetScope.Tenant : SpaceAssetScope.System;
            var preferred = visible.Where(a => a.Scope == scope).ToArray();
            if (availableOnly && preferred.Length != 1) continue;
            if (preferred.Length != 1)
                throw new InvalidDataException("货架模板不存在、已撤回或不唯一，请核对模板并重新匹配。");
            selected.Add(preferred[0]);
        }
        var ids = selected.Select(a => a.Id).ToArray();
        var versions = await db.AssetVersions.AsNoTracking()
            .Where(v => ids.Contains(v.AssetId) && v.Status == SpaceAssetVersionStatus.Ready)
            .GroupBy(v => v.AssetId).Select(g => g.OrderByDescending(v => v.VersionNo).First())
            .ToDictionaryAsync(v => v.AssetId, ct);
        return selected.Where(a => !availableOnly || versions.ContainsKey(a.Id)).Select(a => versions.TryGetValue(a.Id, out var v)
            ? Template(a, v) : throw new InvalidDataException("货架模板没有就绪版本，请核对模板并重新匹配。")).ToArray();
    }

    internal static async Task VerifyTemplatesAsync(SpaceContext db, IReadOnlyList<SpaceExcelCadTemplatePin> pins,
        CancellationToken ct)
    {
        if (pins.Count == 0) return;
        var ids = pins.Select(t => t.VersionId).ToArray();
        // 锁定这批准确版本及所属模板。追加版本不影响原选择，撤回不得跨过最终核验。
        var versions = db.Database.IsNpgsql()
            ? db.AssetVersions.FromSqlInterpolated($"""
                SELECT v.* FROM public."Space_AssetVersion" v
                JOIN public."Space_Asset" a ON a."Id"=v."AssetId"
                WHERE v."Id"=ANY({ids}) AND (v."OwnerTenantId"={db.CurrentTenantId} OR v."OwnerTenantId"={Guid.Empty})
                ORDER BY a."Id",v."Id" FOR SHARE OF a,v
                """)
            : db.AssetVersions.Where(v => ids.Contains(v.Id));
        var rows = await (from v in versions.AsNoTracking()
            join a in db.Assets.AsNoTracking() on v.AssetId equals a.Id
            select new { Asset = a, Version = v }).ToDictionaryAsync(x => x.Version.Id, ct);
        foreach (var pin in pins)
        {
            if (!rows.TryGetValue(pin.VersionId, out var row) || row.Asset.Status != SpaceAssetStatus.Active ||
                row.Version.Status != SpaceAssetVersionStatus.Ready)
                throw new InvalidDataException("固定的货架模板版本已撤回或不可用，请重新匹配。");
            if (pin != Template(row.Asset, row.Version) || row.Version.Scope != pin.Scope ||
                row.Version.OwnerTenantId != pin.OwnerTenantId)
                throw new InvalidDataException("固定的货架模板内容、编号或归属已变化，请重新匹配。");
        }
    }
}
