using System.Text.Json;
using CP6.Space.Application;
using CP6.Space.Contracts;
using CP6.Space.Domain;
using Microsoft.EntityFrameworkCore;
using static CP6.Space.Infrastructure.SpaceExcelCadApplyService;

namespace CP6.Space.Infrastructure;

// 只筛选要写入的行。原制品、完整投影和审核轨迹始终按原字节核对。
internal sealed record SpaceImportSelection(
    IReadOnlyList<SpaceExcelCadRackMatchV1> Racks, IReadOnlyList<SpaceImportMemberV1> Members)
{
    private static readonly StringComparer Codes = StringComparer.OrdinalIgnoreCase;

    internal static SpaceImportSelection From(SpaceExcelCadMatchArtifactV1 artifact)
    {
        var rows = artifact.Preview.Rows;
        if (artifact.Import is not { Reviews.Count: > 0 } proof)
            return new(rows, artifact.Import?.Members ?? []);
        var last = proof.Reviews.GroupBy(r => r.ExcelRowId).ToDictionary(g => g.Key, g => g.Last());
        var rejected = rows.Where(r => last.GetValueOrDefault(r.ExcelRowId)?.Decision == "Reject")
            .Select(r => r.Values.RackCode).ToHashSet(Codes);
        var racks = rows.Where(r => last.GetValueOrDefault(r.ExcelRowId)?.Decision != "Reject").ToArray();
        var skipped = rows.Where(r => last.GetValueOrDefault(r.ExcelRowId)?.Decision == "Reject")
            .Select(r => (r.SourceSheet, r.RowNumber)).ToHashSet();
        var locations = proof.Members.Where(m => m.TargetSheet == "Locations" && rejected.Contains(Field(m, "RackCode")))
            .Select(m => Field(m, "LocationCode")).ToHashSet(Codes);
        var members = proof.Members.Where(m => m.TargetSheet switch
        {
            "Racks" => !skipped.Contains((m.SourceSheet, m.RowNumber)),
            "RackLevels" or "Locations" => !rejected.Contains(Field(m, "RackCode")),
            "Bindings" => !locations.Contains(Field(m, "LocationCode")),
            "Attributes" when Codes.Equals(Field(m, "ObjectType"), SpaceDesignAttributeObjectTypes.Location) =>
                !locations.Contains(Field(m, "BusinessKey")),
            "Attributes" when Codes.Equals(Field(m, "ObjectType"), SpaceDesignAttributeObjectTypes.RackLevel) =>
                !rejected.Contains(LevelRackCode(Field(m, "BusinessKey"))),
            "Attributes" when Codes.Equals(Field(m, "ObjectType"), SpaceDesignAttributeObjectTypes.Rack) =>
                !rejected.Contains(Field(m, "BusinessKey")),
            _ => true
        }).ToArray();
        return new(racks, members);
    }

    internal static string? SharedTarget(SpaceExcelCadRackMatchV1 row) =>
        row.DifferenceFields.Contains("TargetClaimedByMultipleExcelRows")
            ? $"{row.SourceSheet} 第 {row.RowNumber} 行与其他行指向同一图纸或草稿货架。拒绝其中一行仍会冲突，请修改工作簿中的货架编码后重新匹配。"
            : null;

    internal void Validate(SpaceExcelCadMatchArtifactV1 artifact)
    {
        var preview = artifact.Preview;
        var reviewed = artifact.Import!.Reviews.Select(r => r.ExcelRowId).ToHashSet();
        var levels = Members.Where(m => m.TargetSheet == "RackLevels")
            .ToLookup(m => Field(m, "RackCode"), Codes);
        foreach (var row in Racks)
        {
            var line = $"{row.SourceSheet} 第 {row.RowNumber} 行货架「{row.Values.RackCode}」";
            if (SharedTarget(row) is { } conflict) throw new InvalidDataException(conflict);
            if (!reviewed.Contains(row.ExcelRowId))
                throw new InvalidDataException($"{line}尚未审核，请逐行核对后确认。");
            if (row.Disposition is not (SpaceExcelCadMatchDisposition.New or SpaceExcelCadMatchDisposition.Update
                or SpaceExcelCadMatchDisposition.Unchanged) || row.ErrorCodes.Count != 0 ||
                row.CadConfidenceBand is not (null or SpaceCadConfidenceBand.High or SpaceCadConfidenceBand.Review))
                throw new InvalidDataException($"{line}仍有阻断项，请校正、拒绝或重新匹配。");
            if (!levels.Contains(row.Values.RackCode))
                throw new InvalidDataException($"{line}缺少货架层，请补齐层表后重新匹配。");
        }
        if (Racks.Count == 0)
            throw new InvalidDataException("所有货架均已拒绝，没有可应用的行，请重新审核或匹配。");
        if (preview.CadBlockingCount != 0 || preview.ExcelBlockingFindingCount != 0)
            throw new InvalidDataException("工作簿或图纸仍有阻断项，请修正来源后重新匹配。");
        foreach (var location in Members.Where(m => m.TargetSheet == "Locations"))
            if (!levels[Field(location, "RackCode")].Any(l => Field(l, "LevelNo") == Field(location, "LevelNo")))
                throw new InvalidDataException($"{location.SourceSheet} 第 {location.RowNumber} 行库位「{Field(location, "LocationCode")}」缺少对应层，请补齐后重新匹配。");
    }

    internal SpaceExcelWorkbookProjectionV1 Filter(SpaceExcelWorkbookProjectionV1 projection)
    {
        var included = Members.Select(m => (m.TargetSheet, m.SourceSheet, m.RowNumber)).ToHashSet();
        var rows = projection.CanonicalRows.Where(r => included.Contains((r.TargetSheet, r.SourceSheet, r.RowNumber))).ToArray();
        if (rows.Length != Members.Count) throw new InvalidDataException("审核对应的工作表或行号已变化，请重新匹配。");
        return projection with { CanonicalRows = rows };
    }

    private static string? Field(SpaceImportMemberV1 m, string name) => m.Values.GetValueOrDefault(name)?.Trim();

    private static string? LevelRackCode(string? key)
    {
        var separator = key?.LastIndexOf('/') ?? -1;
        return separator > 0 ? key![..separator] : null;
    }
}

internal sealed class SpaceReviewedImport
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private const string Broken = "审核记录与父预览或唯一后继不一致，请重新匹配并审核。";

    private sealed record Parent(Guid JobId, Guid ArtifactId, Guid ActorId, DateTime RequestedAt,
        string InputHash, SpaceFile File)
    {
        internal bool Matches(Parent other) => JobId == other.JobId && ArtifactId == other.ArtifactId &&
            ActorId == other.ActorId && RequestedAt == other.RequestedAt && InputHash == other.InputHash &&
            File.Id == other.File.Id && File.StorageKey == other.File.StorageKey &&
            File.SizeBytes == other.File.SizeBytes && File.Sha256 == other.File.Sha256;
    }

    private readonly Dictionary<Guid, Parent> parents = [];
    private readonly string headDigest;
    private string? failure;

    private SpaceReviewedImport(string digest) => headDigest = digest;

    // 逐份核对不可变原件，只保留文件和作业的元数据。原键回放不依赖父文件仍可读。
    internal static async Task<SpaceReviewedImport?> PrepareAsync(SpaceContext db, IServiceProvider services,
        SpaceExcelCadMatchArtifactV1 artifact, CancellationToken ct)
    {
        if (artifact.Import is not { Reviews.Count: > 0 } proof) return null;
        var chain = new SpaceReviewedImport(artifact.ArtifactPayloadSha256);
        try
        {
            if (services.GetService(typeof(ISpaceFileStore)) is not ISpaceFileStore store)
                throw new InvalidDataException("无法读取审核原件，请核对文件存储后重试。");
            var ids = proof.Reviews.Select(r => r.ParentJobId).ToArray();
            if (ids.Contains(artifact.MatchJobId) || ids.Distinct().Count() != ids.Length)
                throw new InvalidDataException(Broken);
            foreach (var row in await ParentsAsync(db, artifact, ids, ct))
                if (!chain.parents.TryAdd(row.JobId, row)) throw new InvalidDataException(Broken);

            for (var index = proof.Reviews.Count - 1; index >= 0; index--)
            {
                var decision = proof.Reviews[index];
                var row = chain.parents[decision.ParentJobId];
                await using var stream = await SpaceImportPreviewService.OpenVerifiedAsync(store, row.File, ct);
                using var reader = new StreamReader(stream);
                var parent = SpaceExcelCadMatchArtifact.Deserialize(await reader.ReadToEndAsync(ct));
                if (parent.TenantId != db.CurrentTenantId || parent.MatchJobId != row.JobId ||
                    parent.RequestedBy != row.ActorId || !SameTime(row.RequestedAt, parent.RequestedAtUtc) ||
                    parent.ModelVersionId != artifact.ModelVersionId || parent.FloorLogicalId != artifact.FloorLogicalId ||
                    parent.ExpectedContentRevision != artifact.ExpectedContentRevision ||
                    parent.CadPreviewSetArtifactId != artifact.CadPreviewSetArtifactId ||
                    parent.Import is not { } prior || parent.ArtifactPayloadSha256 != decision.ArtifactPayloadSha256 ||
                    prior.SiteId != proof.SiteId || prior.Excel != proof.Excel || prior.Cad != proof.Cad ||
                    prior.CadArtifactFileId != proof.CadArtifactFileId || prior.CadArtifactFileSha256 != proof.CadArtifactFileSha256 ||
                    prior.PreviewSetSha256 != proof.PreviewSetSha256 || prior.OriginalProjectionSha256 != proof.OriginalProjectionSha256 ||
                    prior.Editor.SnapshotSha256 != proof.Editor.SnapshotSha256 || prior.Reviews.Count != index ||
                    !prior.Reviews.SequenceEqual(proof.Reviews.Take(index)) ||
                    parent.Preview.Rows.SingleOrDefault(r => r.ExcelRowId == decision.ExcelRowId &&
                        r.MatchEvidenceSha256 == decision.MatchEvidenceSha256)?.Values != decision.Before)
                    throw new InvalidDataException(Broken);
                // 后继关闭了封存的确认标记，图纸资格取自同一条链的根。
                if (index == 0 && (!parent.Preview.CadReadyForConfirmation || parent.Preview.CadBlockingCount != 0))
                    throw new InvalidDataException("原图纸预览尚未通过确认检查，请核对图纸后重新匹配。");
            }
        }
        catch (InvalidDataException e) { chain.failure = e.Message; }
        catch (IOException) { chain.failure = "审核所依据的父预览文件缺失，请重新匹配。"; }
        return chain;
    }

    private static async Task<Parent[]> ParentsAsync(SpaceContext db, SpaceExcelCadMatchArtifactV1 artifact,
        Guid[] ids, CancellationToken ct)
    {
        var rows = await (from j in db.Jobs.AsNoTracking()
            join a in db.Artifacts.AsNoTracking() on j.Id equals a.JobId
            join f in db.Files.AsNoTracking() on a.FileId equals f.Id
            where ids.Contains(j.Id) && j.JobType == SpaceJobType.ExcelCadMatch && j.Status == SpaceJobStatus.Succeeded &&
                j.SubjectType == SpaceJobSubjectType.ModelSource && j.SubjectId == artifact.ExcelSourceId &&
                a.ArtifactType == SpaceArtifactType.ExcelCadMatchPreview
            select new { j.Id, j.RequestedBy, j.RequestedAtUtc, j.InputHash, Artifact = a, File = f }).ToArrayAsync(ct);
        if (rows.Length != ids.Length || rows.Any(row =>
                row.Artifact.ModelVersionId != artifact.ModelVersionId || row.Artifact.SourceId != artifact.ExcelSourceId ||
                row.Artifact.SchemaVersion != SpaceExcelCadMatchArtifactVersions.ArtifactSchema ||
                row.File.State != SpaceFileState.Clean || row.File.IsDeleted ||
                row.File.SizeBytes is < 1 or > 200L * 1024 * 1024 || !IsSha256(row.File.Sha256)))
            throw new InvalidDataException(Broken);
        return rows.Select(row => new Parent(row.Id, row.Artifact.Id, row.RequestedBy,
            row.RequestedAtUtc, row.InputHash, row.File)).ToArray();
    }

    // 在当前事务快照里批量重核每一条边和受理记录。这里不打开文件，也不按行发起查询。
    internal static async Task VerifyAsync(SpaceContext db, IServiceProvider services, SpaceReviewedImport? chain,
        SpaceExcelCadMatchArtifactV1 artifact, SpaceExcelCadMatchJobPayload input,
        IReadOnlyList<SpaceExcelCadTemplatePin> templates, CancellationToken ct)
    {
        if (chain == null || chain.headDigest != artifact.ArtifactPayloadSha256) throw new InvalidDataException(Broken);
        if (chain.failure != null) throw new InvalidDataException(chain.failure);
        var proof = artifact.Import!;
        var parentIds = chain.parents.Keys.ToArray();
        var current = await ParentsAsync(db, artifact, parentIds, ct);
        if (current.Select(p => p.JobId).Distinct().Count() != parentIds.Length ||
            current.Any(p => !chain.parents[p.JobId].Matches(p))) throw new InvalidDataException(Broken);

        var keys = proof.Reviews.Select(r => SpaceImportPreviewService.ReviewKey(r.ParentJobId)).ToArray();
        var root = proof.Reviews[0].ParentJobId;
        var jobs = await SpaceImportPreviewService.LiveMatches(db)
            .Where(j => j.Id == root || keys.Contains(j.BusinessKey))
            .Select(j => new { j.Id, j.Status, j.BusinessKey, j.RequestedBy, j.RequestedAtUtc, j.SubjectType,
                j.SubjectId, j.PayloadJson, j.InputHash }).ToDictionaryAsync(j => j.Id, ct);
        if (jobs.Count != keys.Length + 1 || artifact.RequestedBy != proof.Reviews[^1].ActorId ||
            !SameTime(artifact.RequestedAtUtc, proof.Reviews[^1].ReviewedAtUtc)) throw new InvalidDataException(Broken);

        var latest = new HashSet<string>();
        var templateSet = templates.ToHashSet();
        for (var position = proof.Reviews.Count; position >= 0; position--)
        {
            var id = position == proof.Reviews.Count ? artifact.MatchJobId : proof.Reviews[position].ParentJobId;
            if (!jobs.TryGetValue(id, out var job) || job.Status != SpaceJobStatus.Succeeded ||
                job.SubjectId != artifact.ExcelSourceId || job.SubjectType != SpaceJobSubjectType.ModelSource ||
                Hash(job.PayloadJson) != job.InputHash ||
                JsonSerializer.Deserialize<SpaceExcelCadMatchJobPayload>(job.PayloadJson, Json) is not { } payload ||
                !SameInput(payload, input)) throw new InvalidDataException(Broken);
            if (position == 0)
            {
                if (payload.Review != null || keys.Contains(job.BusinessKey)) throw new InvalidDataException(Broken);
                break;
            }
            var decision = proof.Reviews[position - 1];
            if (job.BusinessKey != keys[position - 1] || payload.Review != decision || job.RequestedBy != decision.ActorId ||
                !SameTime(job.RequestedAtUtc, decision.ReviewedAtUtc)) throw new InvalidDataException(Broken);
            if (latest.Add(decision.ExcelRowId) && decision.Decision != "Reject" &&
                !string.IsNullOrWhiteSpace(decision.After.RackTemplateCode) &&
                (payload.ReviewTemplate == null || !templateSet.Contains(payload.ReviewTemplate) ||
                 !StringComparer.OrdinalIgnoreCase.Equals(payload.ReviewTemplate.Code, decision.After.RackTemplateCode)))
                throw new InvalidDataException(TemplateChanged(decision.After.RackTemplateCode));
        }
        // 输入摘要和申请人还须与作业受理事务留下的独立记录相符。
        if (db.Database.IsNpgsql())
        {
            var ids = jobs.Keys.ToArray();
            var count = await db.Database.SqlQuery<long>($"""
                SELECT count(*) AS "Value" FROM cp6_space_gate_v1.job_inputs i
                JOIN public."Space_Job" j ON j."TenantId"=i.tenant_id AND j."Id"=i.job_id
                WHERE i.tenant_id={db.CurrentTenantId} AND i.version_id={artifact.ModelVersionId} AND i.job_id=ANY({ids})
                  AND i.input_hash=j."InputHash" AND i.actor_id=j."RequestedBy" AND i.subject_id=j."SubjectId"
                  AND i.job_type=j."JobType"
                """).SingleAsync(ct);
            if (count != ids.Length) throw new InvalidDataException(Broken);
        }
        if (services.GetService(typeof(ISpaceArtifactWriteAuthority)) is not ISpaceArtifactWriteAuthority authority)
            throw new SpaceJobProcessingException(SpaceJobFailureKind.Transient, "SPACE_DESIGN_AUTHORITY_REQUIRED",
                "暂时无法核实审核人权限，请稍后按原编号重试。");
        foreach (var actor in proof.Reviews.Select(r => r.ActorId).Distinct())
        {
            try { await authority.AuthorizeImportReviewerAsync(db, actor, ct); }
            catch (SpaceJobProcessingException e) when (e.FailureKind == SpaceJobFailureKind.Security)
            {
                throw new SpaceJobProcessingException(e.FailureKind, e.ErrorCode,
                    "审核人已无设计读取或编辑权限，请由有权限的设计员重新匹配并审核。");
            }
        }
    }

    private static bool SameTime(DateTime stored, DateTime reviewed) =>
        reviewed.Kind == DateTimeKind.Utc && Math.Abs(stored.Ticks - reviewed.Ticks) < TimeSpan.TicksPerMicrosecond;

    private static bool SameInput(SpaceExcelCadMatchJobPayload a, SpaceExcelCadMatchJobPayload b) =>
        (a with { Review = null, ReviewTemplate = null }) == (b with { Review = null, ReviewTemplate = null });

    internal static string TemplateChanged(string code) =>
        $"审核时的模板版本缺失或已变化，请重新接受使用模板「{code}」的行，其他行无需重审。";
}
