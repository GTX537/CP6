using System.Globalization;
using CP6.Space.Contracts;

namespace CP6.Space.Application;

public static class SpaceImportProof
{
    public const int Schema = 1;
    public const string Unknown = "UNKNOWN";
    public const string Qualified = "QUALIFIED";

    public static void Validate(SpaceExcelCadMatchArtifactV1 artifact, SpaceImportManifestV1 proof)
    {
        var preview = artifact.Preview;
        if (proof.SchemaVersion != Schema || proof.SiteId == Guid.Empty ||
            !Matches(proof.Excel, artifact.ExcelSourceId, artifact.PreflightJobId) ||
            !Matches(proof.Cad, artifact.CadSourceId, artifact.CadParseJobId) ||
            proof.Excel.MappingProfileId != preview.MappingProfileId ||
            proof.Excel.MappingProfileVersion != preview.MappingProfileVersion ||
            proof.Excel.MappingDefinitionSha256 != preview.MappingDefinitionSha256 ||
            proof.CadArtifactFileId == Guid.Empty || proof.CadProducerJobId == Guid.Empty ||
            !Digest(proof.CadArtifactFileSha256) || !Digest(proof.PreviewSetSha256) ||
            !Digest(proof.OriginalProjectionSha256) ||
            proof.Coordinates is not { TargetFloor: not null, SourceToFloorTransform: not null,
                SourceOriginInSourceUnits: not null, FloorOriginMillimeters: not null } coordinates ||
            coordinates.SourceSha256 != proof.Cad.Sha256 || coordinates.TargetFloor.FloorLogicalId != artifact.FloorLogicalId ||
            coordinates.TargetFloor.CoordinateSystem != SpaceCadCoordinateVersions.TargetCoordinateSystem ||
            coordinates.TargetFloor.FloorCode != preview.FloorCode ||
            proof.Members is null || proof.Findings is null || proof.Reviews is null ||
            proof.Members.Any(m => m.TransformSha256 != coordinates.TransformSha256 || m.RowNumber < 1 ||
                string.IsNullOrWhiteSpace(m.SourceSheet) || string.IsNullOrWhiteSpace(m.TargetSheet)) ||
            proof.Editor is null || proof.Editor.SnapshotSha256 != preview.EditorSnapshotSha256 ||
            proof.ProviderStatus is not (Qualified or Unknown) ||
            (proof.ProviderStatus == Qualified && (string.IsNullOrWhiteSpace(proof.ProviderKey) ||
                string.IsNullOrWhiteSpace(proof.ProviderVersion))) ||
            (preview.CanConfirm && (proof.ProviderStatus != Qualified || proof.Reviews.Count != 0)))
            throw new InvalidDataException("预览来源、坐标或映射版本与原件不一致。");

        SpaceCadCoordinatePreparation.SerializeMetadata(coordinates);
        SpaceExcelCadMatching.ValidateEditorSnapshot(proof.Editor);
        var members = proof.Members.Where(m => m.TargetSheet == "Racks")
            .Select(m => (m.SourceSheet, m.RowNumber));
        if (!members.SequenceEqual(preview.Rows.Select(row => (row.SourceSheet, row.RowNumber))))
            throw new InvalidDataException("提案与工作簿货架行不完整。");
        var rows = preview.Rows.ToDictionary(row => row.ExcelRowId, StringComparer.Ordinal);
        var chain = new Dictionary<string, SpaceExcelRackValuesV1>(StringComparer.Ordinal);
        foreach (var review in proof.Reviews)
        {
            if (review.ParentJobId == Guid.Empty || !Digest(review.ArtifactPayloadSha256) ||
                !Digest(review.MatchEvidenceSha256) || review.ActorId == Guid.Empty ||
                review.ReviewedAtUtc.Kind != DateTimeKind.Utc || string.IsNullOrWhiteSpace(review.Reason) ||
                review.Decision is not ("Correct" or "Accept" or "Reject") ||
                !rows.ContainsKey(review.ExcelRowId) ||
                chain.TryGetValue(review.ExcelRowId, out var prior) && prior != review.Before ||
                review.After != (review.Before with
                {
                    XMillimeters = review.After.XMillimeters,
                    YMillimeters = review.After.YMillimeters
                }) || (review.Decision == "Correct") == (review.After == review.Before))
                throw new InvalidDataException("人工审核记录缺失或前后值不连续。");
            chain[review.ExcelRowId] = review.After;
        }
        if (chain.Any(x => x.Value != rows[x.Key].Values))
            throw new InvalidDataException("审核结果与重新匹配后的坐标不一致。");
    }

    // 只改映射指向的原单元格副本，之后重新走同一套规范化、字段校验及全量冲突算法。
    public static SpaceExcelWorkbookData Correct(SpaceExcelWorkbookData workbook,
        SpaceExcelWorkbookProjectionV1 original, SpaceExcelCadMatchPreviewV1 parent,
        IReadOnlyList<SpaceImportReviewV1> reviews)
    {
        var rows = parent.Rows.ToDictionary(r => r.ExcelRowId, StringComparer.Ordinal);
        var members = original.CanonicalRows.Where(r => r.TargetSheet == "Racks")
            .ToDictionary(r => (r.SourceSheet, r.RowNumber));
        var changes = new Dictionary<(string Sheet, int Row, string Column), string>();
        foreach (var review in reviews.Where(r => r.Decision == "Correct"))
        {
            if (!rows.TryGetValue(review.ExcelRowId, out var row) ||
                !members.TryGetValue((row.SourceSheet, row.RowNumber), out var member))
                throw new InvalidDataException("校正行已不属于原始工作簿。");
            Replace("XMm", review.After.XMillimeters);
            Replace("YMm", review.After.YMillimeters);

            void Replace(string field, decimal? value)
            {
                if (!member.Columns.TryGetValue(field, out var column) || string.IsNullOrEmpty(column) || value == null)
                    throw new InvalidDataException("校正行缺少原始坐标列。");
                changes[(row.SourceSheet, row.RowNumber, column)] = value.Value.ToString(CultureInfo.InvariantCulture);
            }
        }
        if (changes.Count == 0) return workbook;
        var sheets = workbook.Sheets.Select(sheet => sheet with
        {
            Rows = sheet.Rows.Select(row =>
            {
                Dictionary<int, SpaceExcelWorkbookCell>? cells = null;
                foreach (var (index, cell) in row.Cells)
                {
                    if (!changes.Remove((sheet.Name, row.RowNumber, cell.ColumnName), out var value)) continue;
                    cells ??= new(row.Cells);
                    cells[index] = cell with { Value = value };
                }
                return cells == null ? row : row with { Cells = cells };
            }).ToArray()
        }).ToArray();
        if (changes.Count != 0) throw new InvalidDataException("无法定位原始坐标单元格。");
        return new(sheets);
    }

    private static bool Matches(SpaceImportSourceV1? source, Guid sourceId, Guid jobId) =>
        source != null && source.SourceId == sourceId && source.JobId == jobId &&
        source.AttemptId != Guid.Empty && source.FileId != Guid.Empty && source.SizeBytes > 0 &&
        !string.IsNullOrWhiteSpace(source.OriginalName) && !string.IsNullOrWhiteSpace(source.ParserVersion) &&
        source.MappingProfileId != Guid.Empty && source.MappingProfileVersion > 0 &&
        Digest(source.Sha256) && Digest(source.MappingDefinitionSha256);

    private static bool Digest(string? value) => value is { Length: 64 } && value.All(Uri.IsHexDigit);
}
