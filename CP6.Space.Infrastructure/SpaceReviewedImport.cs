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
                !rejected.Contains(Field(m, "BusinessKey")?.Split('/')[0]),
            "Attributes" when Codes.Equals(Field(m, "ObjectType"), SpaceDesignAttributeObjectTypes.Rack) =>
                !rejected.Contains(Field(m, "BusinessKey")),
            _ => true
        }).ToArray();
        return new(racks, members);
    }

    internal void Validate(SpaceExcelCadMatchArtifactV1 artifact)
    {
        var preview = artifact.Preview;
        var reviewed = artifact.Import!.Reviews.Select(r => r.ExcelRowId).ToHashSet();
        var levels = Members.Where(m => m.TargetSheet == "RackLevels")
            .ToLookup(m => Field(m, "RackCode"), Codes);
        foreach (var row in Racks)
        {
            var line = $"{row.SourceSheet} 第 {row.RowNumber} 行货架「{row.Values.RackCode}」";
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
}

internal static class SpaceReviewedImport
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private const string Broken = "审核记录与父预览或唯一后继不一致，请重新匹配并审核。";

    internal static async Task VerifyAsync(SpaceContext db, IServiceProvider services,
        SpaceExcelCadMatchArtifactV1 artifact, SpaceExcelCadMatchJobPayload input,
        IReadOnlyList<SpaceExcelCadTemplatePin> templates, CancellationToken ct)
    {
        var proof = artifact.Import!;
        if (services.GetService(typeof(ISpaceFileStore)) is not ISpaceFileStore store)
            throw new InvalidDataException("无法读取审核原件，请核对文件存储后重试。");
        var child = artifact;
        var latest = new HashSet<string>();
        var parents = new HashSet<Guid> { artifact.MatchJobId };
        for (var index = proof.Reviews.Count - 1; index >= 0; index--)
        {
            var decision = proof.Reviews[index];
            var successors = await SpaceImportPreviewService.Successors(db, decision.ParentJobId).Take(2).ToArrayAsync(ct);
            if (successors.Length != 1 || !parents.Add(decision.ParentJobId))
                throw new InvalidDataException(Broken);
            var successor = successors[0];
            if (successor.Id != child.MatchJobId ||
                successor.Status != SpaceJobStatus.Succeeded || successor.RequestedBy != decision.ActorId ||
                child.RequestedBy != decision.ActorId || successor.SubjectId != artifact.ExcelSourceId ||
                successor.SubjectType != SpaceJobSubjectType.ModelSource || Hash(successor.PayloadJson) != successor.InputHash ||
                !SameTime(successor.RequestedAtUtc, decision.ReviewedAtUtc) || !SameTime(child.RequestedAtUtc, decision.ReviewedAtUtc))
                throw new InvalidDataException(Broken);
            var payload = JsonSerializer.Deserialize<SpaceExcelCadMatchJobPayload>(successor.PayloadJson, Json);
            if (payload?.Review != decision || !SameInput(payload, input))
                throw new InvalidDataException(Broken);
            if (latest.Add(decision.ExcelRowId) && decision.Decision != "Reject" &&
                !string.IsNullOrWhiteSpace(decision.After.RackTemplateCode) &&
                (payload.ReviewTemplate == null || !templates.Contains(payload.ReviewTemplate) ||
                 !StringComparer.OrdinalIgnoreCase.Equals(payload.ReviewTemplate.Code, decision.After.RackTemplateCode)))
                throw new InvalidDataException($"货架「{decision.After.RackCode}」审核时的模板版本缺失或已变化，请重新匹配并审核。");

            var parent = await ParentAsync(db, store, decision.ParentJobId, input, ct);
            if (parent.Import is not { } prior || parent.ArtifactPayloadSha256 != decision.ArtifactPayloadSha256 ||
                prior.SiteId != proof.SiteId || prior.Excel != proof.Excel || prior.Cad != proof.Cad ||
                prior.CadArtifactFileId != proof.CadArtifactFileId || prior.CadArtifactFileSha256 != proof.CadArtifactFileSha256 ||
                prior.PreviewSetSha256 != proof.PreviewSetSha256 || prior.OriginalProjectionSha256 != proof.OriginalProjectionSha256 ||
                prior.Editor.SnapshotSha256 != proof.Editor.SnapshotSha256 || prior.Reviews.Count != index ||
                !prior.Reviews.SequenceEqual(proof.Reviews.Take(index)) ||
                parent.Preview.Rows.SingleOrDefault(r => r.ExcelRowId == decision.ExcelRowId &&
                    r.MatchEvidenceSha256 == decision.MatchEvidenceSha256)?.Values != decision.Before)
                throw new InvalidDataException(Broken);
            child = parent;
        }
        // 输入摘要和申请人还须与作业受理事务留下的独立记录相符。
        if (db.Database.IsNpgsql())
        {
            var ids = parents.ToArray();
            var count = await db.Database.SqlQuery<long>($"""
                SELECT count(*) AS "Value" FROM cp6_space_gate_v1.job_inputs i
                JOIN public."Space_Job" j ON j."TenantId"=i.tenant_id AND j."Id"=i.job_id
                WHERE i.tenant_id={db.CurrentTenantId} AND i.version_id={artifact.ModelVersionId} AND i.job_id=ANY({ids})
                  AND i.input_hash=j."InputHash" AND i.actor_id=j."RequestedBy" AND i.subject_id=j."SubjectId"
                  AND i.job_type=j."JobType"
                """).SingleAsync(ct);
            if (count != ids.Length) throw new InvalidDataException(Broken);
        }
        // WP13-06 的后继刻意关闭了封存的确认标记，真实的 CAD 资格取自同一链的根预览。
        if (!child.Preview.CadReadyForConfirmation || child.Preview.CadBlockingCount != 0)
            throw new InvalidDataException("原图纸预览尚未通过确认检查，请核对图纸后重新匹配。");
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

    private static async Task<SpaceExcelCadMatchArtifactV1> ParentAsync(SpaceContext db, ISpaceFileStore store,
        Guid id, SpaceExcelCadMatchJobPayload input, CancellationToken ct)
    {
        var matches = await (from j in db.Jobs.AsNoTracking()
            join a in db.Artifacts.AsNoTracking() on j.Id equals a.JobId
            join f in db.Files.AsNoTracking() on a.FileId equals f.Id
            where j.Id == id && j.JobType == SpaceJobType.ExcelCadMatch && j.Status == SpaceJobStatus.Succeeded &&
                j.SubjectType == SpaceJobSubjectType.ModelSource && j.SubjectId == input.ExcelSourceId &&
                a.ArtifactType == SpaceArtifactType.ExcelCadMatchPreview
            select new { Job = j, Artifact = a, File = f }).Take(2).ToArrayAsync(ct);
        if (matches.Length != 1) throw new InvalidDataException(Broken);
        var row = matches[0];
        if (row.Artifact.ModelVersionId != input.ModelVersionId || row.Artifact.SourceId != input.ExcelSourceId ||
            row.Artifact.SchemaVersion != SpaceExcelCadMatchArtifactVersions.ArtifactSchema ||
            row.File.SizeBytes is < 1 or > 200L * 1024 * 1024 || Hash(row.Job.PayloadJson) != row.Job.InputHash ||
            JsonSerializer.Deserialize<SpaceExcelCadMatchJobPayload>(row.Job.PayloadJson, Json) is not { } payload ||
            !SameInput(payload, input))
            throw new InvalidDataException(Broken);
        try
        {
            await using var stream = await SpaceImportPreviewService.OpenVerifiedAsync(store, row.File, ct);
            using var reader = new StreamReader(stream);
            var parent = SpaceExcelCadMatchArtifact.Deserialize(await reader.ReadToEndAsync(ct));
            if (parent.TenantId != db.CurrentTenantId || parent.MatchJobId != id || parent.RequestedBy != row.Job.RequestedBy ||
                parent.ModelVersionId != input.ModelVersionId || parent.FloorLogicalId != input.FloorLogicalId ||
                parent.ExpectedContentRevision != input.ExpectedContentRevision || parent.CadPreviewSetArtifactId != input.Input?.CadArtifactId ||
                parent.Import == null || parent.Import.Reviews.LastOrDefault() != payload.Review)
                throw new InvalidDataException(Broken);
            return parent;
        }
        catch (IOException e) { throw new InvalidDataException("审核所依据的父预览文件缺失，请重新匹配。", e); }
    }
}
