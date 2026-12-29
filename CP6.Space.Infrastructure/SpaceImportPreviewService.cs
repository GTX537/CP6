using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CP6.Space.Application;
using CP6.Space.Contracts;
using CP6.Space.Domain;
using Microsoft.EntityFrameworkCore;

namespace CP6.Space.Infrastructure;

// 匹配、校正和回读都核对同一份来源。旧制品可以查看，不能用最新配置补齐历史证据。
internal static class SpaceImportPreviewService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal static bool Approved(IServiceProvider services, Guid tenant, Guid site,
        string? provider, string? version, SpaceImportSourceV1 cad) =>
        !string.IsNullOrWhiteSpace(provider) && !string.IsNullOrWhiteSpace(version) &&
        services.GetService(typeof(ISpaceImportQualification)) is ISpaceImportQualification authority &&
        authority.IsApproved(tenant, site, provider, version, cad.MappingProfileId, cad.MappingProfileVersion,
            cad.MappingDefinitionSha256);

    internal static string ReviewKey(Guid parent) => Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes($"space-import-review-v1/{parent:D}"))).ToLowerInvariant();

    internal static Task<SpaceJob?> SuccessorAsync(SpaceContext db, Guid parent, CancellationToken ct)
    {
        var key = ReviewKey(parent);
        return db.Jobs.AsNoTracking().SingleOrDefaultAsync(x => x.JobType == SpaceJobType.ExcelCadMatch &&
            x.BusinessKey == key && (x.Status == SpaceJobStatus.Queued || x.Status == SpaceJobStatus.Running ||
                                     x.Status == SpaceJobStatus.Succeeded), ct);
    }

    internal static async Task<bool> CurrentAsync(SpaceContext db, SpaceModelVersion version,
        SpaceExcelCadMatchArtifactV1 artifact, CancellationToken ct)
    {
        if (artifact.Import is not { } proof || version.Status != SpaceVersionStatus.Draft ||
            version.Id != artifact.ModelVersionId || version.ContentRevision != artifact.ExpectedContentRevision ||
            version.ContentHash != artifact.Preview.EditorContentHash ||
            await SpaceFrozenWriteGate.IsFrozenAsync(db, version.Id, ct)) return false;
        var sources = await (from s in db.Sources.AsNoTracking()
            join f in db.Files.AsNoTracking() on s.FileId equals f.Id
            where s.ModelVersionId == version.Id && (s.Id == proof.Excel.SourceId || s.Id == proof.Cad.SourceId)
            select new { Source = s, File = f }).ToArrayAsync(ct);
        if (sources.Length != 2) return false;
        foreach (var pair in sources)
        {
            var s = pair.Source;
            var expected = s.Id == proof.Excel.SourceId ? proof.Excel : proof.Cad;
            if (s.State != SpaceSourceState.PreviewReady || s.FileId != expected.FileId ||
                s.ParserVersion != expected.ParserVersion || s.Sha256 != expected.Sha256 ||
                s.MappingProfileId != expected.MappingProfileId || s.MappingProfileVersion != expected.MappingProfileVersion ||
                pair.File.State != SpaceFileState.Clean || pair.File.Sha256 != expected.Sha256 ||
                pair.File.SizeBytes != expected.SizeBytes) return false;
            if (s.Id == proof.Cad.SourceId && (s.Unit != proof.Coordinates.ConfirmedUnit.ToString() ||
                s.ScaleToMillimeters != proof.Coordinates.ConfirmedScaleToMillimeters ||
                Coordinates(s.TransformJson) != proof.Coordinates)) return false;
        }
        if (db.Database.IsNpgsql() && !await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS (SELECT FROM cp6_space_gate_v1.job_inputs i
                    JOIN cp6_space_gate_v1.heads h USING (tenant_id,version_id)
                    WHERE i.tenant_id={db.CurrentTenantId} AND i.version_id={version.Id}
                        AND i.job_id={artifact.MatchJobId} AND i.gate_revision=h.revision AND h.binding_id IS NULL) AS "Value"
                """).SingleAsync(ct)) return false;
        return await (from a in db.Artifacts.AsNoTracking()
            join f in db.Files.AsNoTracking() on a.FileId equals f.Id
            where a.Id == artifact.CadPreviewSetArtifactId && a.SourceId == artifact.CadSourceId &&
                a.JobId == proof.CadProducerJobId && a.ModelVersionId == version.Id &&
                a.ArtifactType == SpaceArtifactType.PreviewSet && f.Id == proof.CadArtifactFileId &&
                f.Sha256 == proof.CadArtifactFileSha256 && f.State == SpaceFileState.Clean select f.Id).AnyAsync(ct);
    }

    internal static SpaceCadCoordinateMetadataV1 Coordinates(string? json)
    {
        try
        {
            var metadata = JsonSerializer.Deserialize<SpaceCadCoordinateMetadataV1>(json ?? "", Json);
            if (metadata is not { SourceToFloorTransform: not null, SourceOriginInSourceUnits: not null,
                    FloorOriginMillimeters: not null, TargetFloor.BoundaryBounds: not null } ||
                metadata.TargetFloor.CoordinateSystem != SpaceCadCoordinateVersions.TargetCoordinateSystem)
                throw new InvalidDataException("坐标缺少原点、轴向或楼层边界。");
            SpaceCadCoordinatePreparation.SerializeMetadata(metadata);
            return metadata;
        }
        catch (JsonException e) { throw new InvalidDataException("坐标元数据不可读。", e); }
    }

    internal static async Task<SpaceImportSourceV1> SourceAsync(SpaceContext db, SpaceModelSource source,
        SpaceFile file, SpaceJob job, string mappingHash, CancellationToken ct)
    {
        var attempt = await db.JobAttempts.AsNoTracking().SingleOrDefaultAsync(a =>
            a.JobId == job.Id && a.AttemptNo == job.AttemptCount && a.Outcome == SpaceJobAttemptOutcome.Succeeded, ct);
        if (attempt == null || attempt.ProcessorVersion != source.ParserVersion ||
            attempt.InputHash != job.InputHash || source.Sha256 != file.Sha256 || source.FileId != file.Id ||
            !string.Equals(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(job.PayloadJson))),
                job.InputHash, StringComparison.OrdinalIgnoreCase) ||
            source.MappingProfileId is not Guid mapping || source.MappingProfileVersion is not > 0 ||
            file.State != SpaceFileState.Clean || file.IsDeleted || file.RetentionClass != SpaceFileRetentionClass.Source)
            throw new InvalidDataException("解析尝试、文件或映射版本与来源不一致。");
        return new(source.Id, file.Id, file.OriginalName, file.Sha256!, file.SizeBytes, job.Id, attempt.Id,
            attempt.ProcessorVersion, mapping, checked((int)source.MappingProfileVersion.Value), mappingHash);
    }

    internal static async Task<Stream> OpenVerifiedAsync(ISpaceFileStore store, SpaceFile file, CancellationToken ct)
    {
        if (file.State != SpaceFileState.Clean || file.IsDeleted || file.SizeBytes <= 0 || file.Sha256 == null)
            throw new InvalidDataException("原文件未通过扫描。");
        var stream = await store.OpenQuarantinedReadAsync(file.TenantId, file.Id, file.StorageKey, ct);
        try
        {
            if (!stream.CanSeek)
            {
                var buffer = new MemoryStream();
                await using (stream)
                    await stream.CopyToAsync(buffer, ct);
                stream = buffer;
                stream.Position = 0;
            }
            if (stream.Length != file.SizeBytes ||
                !string.Equals(Convert.ToHexString(await SHA256.HashDataAsync(stream, ct)), file.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("原文件长度或摘要已变化。");
            stream.Position = 0;
            return stream;
        }
        catch
        {
            await stream.DisposeAsync();
            throw;
        }
    }

    internal static SpaceImportReviewV1 Review(SpaceExcelCadMatchArtifactV1 parent, SpaceImportReviewRequest input,
        Guid actor, DateTime now)
    {
        if (parent.Import == null || input.ParentJobId != parent.MatchJobId ||
            input.ArtifactPayloadSha256 != parent.ArtifactPayloadSha256 ||
            parent.Preview.Rows.SingleOrDefault(x => x.ExcelRowId == input.ExcelRowId) is not { } row ||
            row.MatchEvidenceSha256 != input.MatchEvidenceSha256)
            throw Stale();
        if (input.Decision is not ("Correct" or "Accept" or "Reject") || string.IsNullOrWhiteSpace(input.Reason) ||
            input.Reason.Length > 500 || input.Reason.Any(char.IsControl) ||
            input.Decision != "Correct" && (input.XMillimeters != null || input.YMillimeters != null) ||
            input.Decision == "Accept" && row.Disposition is SpaceExcelCadMatchDisposition.Error
                or SpaceExcelCadMatchDisposition.Conflict or SpaceExcelCadMatchDisposition.Unmatched)
            throw Invalid();
        var after = row.Values;
        if (input.Decision == "Correct")
        {
            var bounds = parent.Import.Coordinates.TargetFloor.BoundaryBounds;
            if (input.XMillimeters is not int x || input.YMillimeters is not int y ||
                row.Values.XMillimeters == null || row.Values.YMillimeters == null ||
                x < bounds.MinX || x > bounds.MaxX || y < bounds.MinY || y > bounds.MaxY ||
                x is < -1000000000 or > 1000000000 || y is < -1000000000 or > 1000000000)
                throw Invalid();
            after = row.Values with { XMillimeters = x, YMillimeters = y };
            if (after == row.Values) throw Invalid();
        }
        return new(parent.MatchJobId, parent.ArtifactPayloadSha256, row.ExcelRowId, row.MatchEvidenceSha256,
            input.Decision, input.Reason.Trim(), actor, now, row.Values, after);
    }

    internal static SpaceProblemException Stale() => new(SpaceErrorCodes.ConcurrencyConflict, 409,
        "预览已变化，请刷新原作业并核对最新审核记录。", recoveryAction: "reload-match-inputs");

    private static SpaceProblemException Invalid() => new(SpaceErrorCodes.ExcelCadMatchInvalid, 422,
        "请核对审核选择、校正坐标和理由。", recoveryAction: "correct-match-inputs");
}
