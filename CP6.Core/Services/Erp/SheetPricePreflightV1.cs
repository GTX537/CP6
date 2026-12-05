using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Pub;
using CP6.Entity.DTOs;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using static CP6.Core.Services.Erp.SheetPriceOriginalReadV1;
using static CP6.Core.Services.Erp.SheetPriceProfileCatalogV1;

namespace CP6.Core.Services.Erp;

public sealed class SheetPricePreflightV1(CP6Context db, OperationsOwnerV1 owner, BusinessPartnerWorkspaceV1 partners,
    FileContentOwnerV1 files, IConfiguration configuration, IDataProtectionProvider protection, TimeProvider clock)
{
    internal const string Resource = "erp-sheet-unit-price";
    private readonly IDataProtector tickets = protection.CreateProtector("Main.Erp.SheetPrice.MetadataSelection.v1");
    private readonly SheetPriceProfileCatalogV1 catalog = new(db, configuration);
    private readonly SheetPricePublicationStoreV1 publication = new(db, protection);
    private readonly SheetPriceOriginalReadV1 originals = new(db, partners, files);
    private readonly Func<CP6Context, SheetPriceProfileDefinitionV1, DateOnly, DateTimeOffset, CancellationToken,
        Task<SheetPriceMasterEvidenceV1>> readMasters = SheetPriceMasterEvidenceV1.ReadAsync;
    private static readonly string[] CellPaths = ["salesStaffCd", "customerCd", "sheetFlute", "paperCdF", "printCdF", "embossCdF",
        "paperCdC", "printCdC", "embossCdC", "paperCdB", "printCdB", "embossCdB", "unitPrice"];

    private sealed record Ticket(Guid Nonce, Guid ActorId, SheetPriceScopeV1 Scope, string ActorPolicyRef, string BaseVersion,
        DateOnly BaseDate, string FormatVersion, DateTimeOffset IssuedAt, DateTimeOffset ExpiresAt);
    private sealed record InputRow(string Key, int? Line, string?[] Values, int[] Formulas, bool ExtraColumns);

    internal SheetPricePreflightV1(CP6Context db, OperationsOwnerV1 owner, BusinessPartnerWorkspaceV1 partners,
        FileContentOwnerV1 files, IConfiguration configuration, IDataProtectionProvider protection, TimeProvider clock,
        Func<CP6Context, SheetPriceProfileDefinitionV1, DateOnly, DateTimeOffset, CancellationToken,
            Task<SheetPriceMasterEvidenceV1>> masterReader)
        : this(db, owner, partners, files, configuration, protection, clock) => readMasters = masterReader;
    private sealed record LegacyRow(Guid Id, byte[]? Version, string Customer, string Flute, string PaperF, string PrintF, string EmbossF,
        string PaperC, string PrintC, string EmbossC, string PaperB, string PrintB, string EmbossB, decimal Price)
    {
        internal SheetPriceKeyV1 Key(SheetPriceScopeV1 scope, DateOnly date) => new(scope, date, Customer, Flute,
            PaperF, PrintF, EmbossF, PaperC, PrintC, EmbossC, PaperB, PrintB, EmbossB);
    }

    public Task<SheetPriceMetadataReadV1> MetadataAsync(SheetPriceContextRequestV1 request, CancellationToken ct)
        => Observe(request, async (access, scope, baseVersion, token) =>
        {
            var now = clock.GetUtcNow();
            var ticket = new Ticket(Guid.NewGuid(), access.ActorId, scope, access.ReadScopeVersion, baseVersion,
                request.BaseDate, request.FormatVersion, now, now.AddMinutes(10));
            var id = tickets.Protect(JsonSerializer.Serialize(ticket, Wire));
            var result = await catalog.Read(access, scope, request.BaseDate, request.FormatVersion, baseVersion, token);
            return Metadata(id, ticket, result);
        }, ct);

    public Task<SheetPricePreviewReadV1> FileAsync(SheetPriceContextRequestV1 request, SheetPriceMetadataSelectionV1 selection,
        string fileName, long length, Stream stream, CancellationToken ct)
        => ObservePreview(request, async (access, scope, baseVersion, token) =>
        {
            if (!Code(fileName, 255) || fileName.IndexOfAny(['/', '\\']) >= 0 || !fileName.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
                throw new OrderPriceCorrectionException("UNSUPPORTED_FORMAT", 415);
            var payload = await FileContentBytesV1.Read(stream, length, token);
            if (payload.AsSpan().StartsWith(new byte[] { 0xD0, 0xCF, 0x11, 0xE0 }))
                throw new OrderPriceCorrectionException("UNSUPPORTED_FORMAT", 415);
            if (!payload.AsSpan().StartsWith("PK\u0003\u0004"u8)) throw new OrderPriceCorrectionException("FILE_FORMAT_INVALID", 422);
            var (metadata, profile, result) = await Select(access, scope, baseVersion, request, selection, token);
            if (result.Limits is null) return Rejected(request, scope, metadata, [new("file", "FILE_POLICY_UNPROVEN")]);

            // FILE 与价格 Owner 共享同次读事务。完整性失败直接返回，FILE 读观察不触发写隔离。
            FileContentSnapshotV1 source;
            byte[] bytes;
            try { (source, bytes) = await files.ReadExactUploadAsync(access, fileName, payload, token); }
            catch (OrderPriceCorrectionException ex) when (ex.Status is 403 or 404)
            { throw new OrderPriceCorrectionException("FILE_ORIGINAL_NOT_FOUND", 404); }
            SheetPriceWorkbookV1 workbook;
            try { workbook = SheetPriceWorkbookV1.Read(bytes, result.Limits); }
            catch (InvalidDataException error)
            {
                var code = error.Message is "FILE_BUDGET_EXCEEDED" or "ACTIVE_CONTENT_FORBIDDEN" ? error.Message : "FILE_FORMAT_INVALID";
                return Rejected(request, scope, metadata, [new("file", code)]);
            }
            var evidence = new SheetPriceFileSourceV1(source.ContentRef, source.FileName, source.StateVersion, workbook.SheetName,
                SheetPriceWorkbookV1.ParserVersion);
            var header = workbook.Rows.FirstOrDefault();
            var issues = new List<SheetPriceIssueV1>();
            if (header is null || header.ExtraColumns || header.FormulaColumns.Length != 0 ||
                !header.Values.SequenceEqual(SheetUnitPriceService.RequiredColumns))
                issues.Add(new("header", "HEADER_MISMATCH", SourceLine: header?.SourceLine));
            var rows = workbook.Rows.Skip(1).Where(row => row.ExtraColumns || row.FormulaColumns.Length != 0 ||
                    row.Values.Any(value => !string.IsNullOrWhiteSpace(value)))
                .Select(row => new InputRow("L:" + row.SourceLine.ToString(CultureInfo.InvariantCulture), row.SourceLine,
                    row.Values, row.FormulaColumns, row.ExtraColumns)).ToArray();
            return await Build(access, request, scope, metadata, profile, selection, rows, evidence, null, issues, token);
        }, ct);

    public Task<SheetPricePreviewReadV1> ManualAsync(SheetPriceManualRequestV1 request, CancellationToken ct)
        => ObservePreview(request.Context(), async (access, scope, baseVersion, token) =>
        {
            var input = request.Context();
            var (metadata, profile, result) = await Select(access, scope, baseVersion, input, request.MetadataSelection, token);
            if (request.Rows is null || result.Limits is null || request.Rows.Length > result.Limits.MaxRows ||
                request.Rows.Length > result.Limits.MaxCells / CellPaths.Length)
                return Rejected(input, scope, metadata, [new("rows", result.Limits is null ? "FILE_POLICY_UNPROVEN" : "FILE_BUDGET_EXCEEDED")]);
            if (request.Rows.Any(row => row is null || row.RowId == Guid.Empty))
                throw new OrderPriceCorrectionException("MANUAL_ROW_ID_INVALID", 400);
            var issues = new List<SheetPriceIssueV1>();
            var reason = request.ManualReason?.Trim();
            if (!Reason(reason)) issues.Add(new("manualReason", "MANUAL_REASON_REQUIRED"));
            var rows = request.Rows.OrderBy(row => row.RowId.ToString("D"), StringComparer.Ordinal)
                .Select(row => new InputRow("M:" + row.RowId.ToString("D"), null, row.Cells(), [], false)).ToArray();
            return await Build(access, input, scope, metadata, profile, request.MetadataSelection, rows, null, reason, issues, token);
        }, ct);

    private Task<SheetPricePreviewReadV1> ObservePreview(SheetPriceContextRequestV1 request,
        Func<OperationsAccessV1, SheetPriceScopeV1, string, CancellationToken, Task<SheetPricePreviewReadV1>> read,
        CancellationToken ct) => Observe(request, async (access, scope, version, token) =>
    {
        var preview = await read(access, scope, version, token);
        await publication.SavePreview(preview, access.ActorId, token);
        return preview;
    }, ct);

    // 使用原预检构造器复核已冻结原件。只对已选行比较价格头，Snapshot 的依赖覆盖整个观察。
    internal async Task<SheetPricePreviewReadV1> Recheck(OperationsAccessV1 access, SheetPricePreviewReadV1 original,
        CancellationToken ct, bool validateBeforeCommit = true, IReadOnlySet<string>? expectedHeadsFor = null)
    {
        var scope = original.Scope;
        if (scope.TenantId != db.CurrentTenantId || original.Status != "READY" || original.ExpiresAt <= clock.GetUtcNow()
            || original.SupplementSnapshot.ProfileSnapshot is not { } snapshot)
            throw new OrderPriceCorrectionException("PREVIEW_STALE", 409);
        var context = original.SupplementSnapshot.MetadataContext;
        var request = new SheetPriceContextRequestV1(scope.LegalEntityKey, scope.BaseCd, original.BaseDate, scope.ImportDiv, original.FormatVersion);
        var supplements = original.Rows.Select(row => new SheetPriceRowSupplementV1(row.RowKey, row.ProductReference, row.ZeroReason)).ToArray();
        var selection = new SheetPriceMetadataSelectionV1(context.ContextId, context.ContextDigest, snapshot.ProfileRef, supplements);
        var baseVersion = await partners.ObservePriceBaseAsync(access, scope.LegalEntityKey, scope.BaseCd, ct);
        var (metadata, profile, _) = await Select(access, scope, baseVersion, request, selection, ct);
        if (original.File is { } file)
        {
            var current = await files.ReadPriceOriginalAsync(access, file.Reference.Id, ct);
            if (current.ContentRef != file.Reference || current.StateVersion != file.StateVersion || current.FileName != file.FileName
                || current.Availability != "AVAILABLE" || file.ParserVersion != SheetPriceWorkbookV1.ParserVersion)
                throw new OrderPriceCorrectionException("PREVIEW_STALE", 409);
        }
        var rows = original.Rows.Select(row => new InputRow(row.RowKey, row.SourceLine, row.RawValues, [], false)).ToArray();
        var checkedPreview = await Build(access, request, scope, metadata, profile, selection, rows, original.File, original.ManualReason,
            [], ct, expectedHeadsFor: expectedHeadsFor);
        if (checkedPreview.Status != "READY" || !original.SupplementSnapshot.DependencyHeadVector.SequenceEqual(
            checkedPreview.SupplementSnapshot.DependencyHeadVector) || !original.Rows.Zip(checkedPreview.Rows)
                .All(pair => pair.First.RowKey == pair.Second.RowKey && pair.First.CustomerReference == pair.Second.CustomerReference))
            throw new OrderPriceCorrectionException("PREVIEW_STALE", 409);
        if (validateBeforeCommit) access.AtCommit(_ =>
        {
            // 数据库来源在本事务持锁，动态配置和观察有效期再次在提交前核对。
            if (clock.GetUtcNow() >= original.ExpiresAt || !catalog.ConfigurationUnchanged(snapshot))
                throw new OrderPriceCorrectionException("PREVIEW_STALE", 409);
            return Task.CompletedTask;
        });
        return checkedPreview;
    }

    private Task<T> Observe<T>(SheetPriceContextRequestV1 request,
        Func<OperationsAccessV1, SheetPriceScopeV1, string, CancellationToken, Task<T>> reader, CancellationToken ct)
    {
        if (request is null || !Code(request.BaseCd, 10) || !Code(request.LegalEntityKey, 64) || request.BaseDate == default ||
            request.ImportDiv is not (SheetPriceImportDiv.Standard or SheetPriceImportDiv.Estimate) || request.FormatVersion != FormatVersion)
            throw new OrderPriceCorrectionException("PRICE_CONTEXT_INVALID", 400);
        return owner.ExecuteAsync(Resource, "import", false, async (access, token) =>
        {
            access.RequirePriceRead();
            var scope = new SheetPriceScopeV1(db.CurrentTenantId, request.LegalEntityKey, request.BaseCd, request.ImportDiv);
            var baseVersion = await partners.ObservePriceBaseAsync(access, scope.LegalEntityKey, scope.BaseCd, token);
            return await reader(access, scope, baseVersion, token);
        }, ct, readOnlyAuthorityFence: true);
    }

    private async Task<(SheetPriceMetadataReadV1 Metadata, Profile? Profile, Result Catalog)> Select(OperationsAccessV1 access,
        SheetPriceScopeV1 scope, string baseVersion, SheetPriceContextRequestV1 request, SheetPriceMetadataSelectionV1 selection, CancellationToken ct)
    {
        Ticket? ticket;
        if (selection?.ContextId is not { Length: > 0 and <= 4096 } || !Digest(selection.ContextDigest) ||
            selection.ProfileRef is not { } selected || !Code(selected.ProfileId, 128) || !Revision(selected.Revision) || !Digest(selected.Digest) ||
            selection.RowSupplements is null || selection.RowSupplements.Length > 20_000)
            throw new OrderPriceCorrectionException("METADATA_SELECTION_INVALID", 400);
        try { ticket = JsonSerializer.Deserialize<Ticket>(tickets.Unprotect(selection.ContextId), Wire); }
        catch (Exception error) when (error is CryptographicException or JsonException or FormatException)
        { throw new OrderPriceCorrectionException("METADATA_CONTEXT_NOT_FOUND", 404); }
        if (ticket is null || ticket.Scope != scope || ticket.ActorId != access.ActorId || ticket.BaseDate != request.BaseDate ||
            ticket.FormatVersion != request.FormatVersion)
            throw new OrderPriceCorrectionException("METADATA_CONTEXT_NOT_FOUND", 404);
        if (ticket.ExpiresAt <= clock.GetUtcNow() || ticket.BaseVersion != baseVersion || ticket.ActorPolicyRef != access.ReadScopeVersion)
            throw new OrderPriceCorrectionException("METADATA_CONTEXT_STALE", 409);
        var result = await catalog.Read(access, scope, request.BaseDate, request.FormatVersion, baseVersion, ct);
        var metadata = Metadata(selection.ContextId, ticket, result);
        if (metadata.ContextDigest != selection.ContextDigest) throw new OrderPriceCorrectionException("METADATA_CONTEXT_STALE", 409);
        return (metadata, result.Profiles.SingleOrDefault(x => x.Snapshot.ProfileRef == selected), result);
    }

    private static SheetPriceMetadataReadV1 Metadata(string id, Ticket ticket, Result result)
    {
        var profiles = result.Profiles.Select(x => x.Snapshot).ToArray();
        var digest = Hash("ERPPRICE_METADATA_SELECTION", new { contextId = id, ticket.Scope, ticket.BaseDate,
            ticket.FormatVersion, ticket.ActorId, ticket.ActorPolicyRef, ticket.ExpiresAt, profiles, result.Issues });
        return new(id, digest, ticket.Scope, ticket.BaseDate, ticket.FormatVersion, ticket.ActorPolicyRef,
            ticket.ExpiresAt, profiles, profiles.Length == 0 ? "UNPROVEN" : result.Issues.Length == 0 ? "COMPLETE" : "INCOMPLETE",
            result.Issues, ticket.IssuedAt);
    }

    private async Task<SheetPricePreviewReadV1> Build(OperationsAccessV1 access, SheetPriceContextRequestV1 request,
        SheetPriceScopeV1 scope, SheetPriceMetadataReadV1 metadata, Profile? profile, SheetPriceMetadataSelectionV1 selection,
        InputRow[] inputs, SheetPriceFileSourceV1? file, string? reason, List<SheetPriceIssueV1> issues, CancellationToken ct,
        bool observePublication = true, IReadOnlySet<string>? expectedHeadsFor = null, bool observeLegacy = true)
    {
        if (profile is null) issues.Add(new("metadataSelection.profileRef", "PROFILE_UNPROVEN"));
        if (inputs.Length == 0) issues.Add(new("rows", "ROWS_REQUIRED"));
        var rowKeys = inputs.Select(x => x.Key).ToHashSet(StringComparer.Ordinal);
        var repeatedRows = inputs.GroupBy(x => x.Key).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        var supplements = new Dictionary<string, SheetPriceRowSupplementV1>(StringComparer.Ordinal);
        var repeatedSupplements = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in selection.RowSupplements)
        {
            var rowKey = item?.RowKey;
            if (rowKey is not null && rowKey.StartsWith("M:", StringComparison.Ordinal) &&
                Guid.TryParseExact(rowKey.AsSpan(2), "D", out var rowId)) rowKey = "M:" + rowId.ToString("D");
            if (rowKey is null || !rowKeys.Contains(rowKey))
                issues.Add(new("metadataSelection.rowSupplements", "ROW_SUPPLEMENT_MISMATCH"));
            else if (!supplements.TryAdd(rowKey, item!)) repeatedSupplements.Add(rowKey);
        }

        var masters = profile is null || inputs.Length == 0
            ? SheetPriceMasterEvidenceV1.Unproven
            : await readMasters(db, profile.Definition, request.BaseDate, clock.GetUtcNow(), ct);
        var masterSources = new HashSet<SheetPriceSourceV1>();
        var customers = new Dictionary<string, BusinessPartnerIdentityRefV1?>(StringComparer.Ordinal);
        var rows = new List<SheetPricePreviewRowV1>();
        foreach (var input in inputs)
        {
            var (key, price, rowIssues) = ValidateRow(input, scope, request.BaseDate, profile, masters, masterSources);
            void Add(string field, string code) => rowIssues.Add(new(field, code, input.Key, input.Line));
            if (repeatedRows.Contains(input.Key)) Add("rowId", "MANUAL_ROW_ID_DUPLICATE");
            var supplement = supplements.GetValueOrDefault(input.Key);
            if (repeatedSupplements.Contains(input.Key)) { Add("rowSupplements", "ROW_SUPPLEMENT_MISMATCH"); supplement = null; }
            var product = supplement?.ProductReference;
            var zeroReason = supplement?.ZeroReason?.Trim();
            if (profile is { } selected)
            {
                if (selected.Definition.ProductMode == "SPECIFIC_PRODUCT" && product is null) Add("productReference", "PRODUCT_SELECTION_REQUIRED");
                else if (product is not null && !selected.Snapshot.ProductPolicy.AllowedProducts.Any(x => x.Reference == product))
                    Add("productReference", "PRODUCT_SCOPE_MISMATCH");
                if (price == "0" && !selected.Snapshot.ZeroPolicy.AllowZero) Add("unitPrice", "ZERO_PRICE_FORBIDDEN");
                if (price == "0" && selected.Snapshot.ZeroPolicy.AllowZero && !Reason(zeroReason)) Add("zeroReason", "ZERO_REASON_REQUIRED");
                if (price is not (null or "0") && zeroReason is not null) Add("zeroReason", "ZERO_REASON_NOT_APPLICABLE");
            }
            BusinessPartnerIdentityRefV1? customer = null;
            if (Code(input.Values[1], 20))
            {
                var code = input.Values[1]!;
                if (!customers.TryGetValue(code, out customer))
                {
                    try { customer = await partners.ObservePriceCustomerAsync(access, scope.LegalEntityKey, scope.BaseCd, code, ct); }
                    catch (OrderPriceCorrectionException ex) when (ex.Status is 403 or 404 or 412) { customer = null; }
                    customers.Add(code, customer);
                }
                if (customer is null) Add("customerCd", "MASTER_UNPROVEN");
            }
            rows.Add(new(input.Key, input.Line, input.Values, key, price, product, zeroReason, customer, "ERROR", null,
                "UNPROVEN", rowIssues.ToArray()));
        }

        var duplicateKeys = rows.Where(x => x.FullKey is not null).GroupBy(x => x.FullKey).Where(g => g.Count() > 1)
            .Select(g => g.Key!).ToHashSet();
        var observedRows = rows.Where(x => (expectedHeadsFor is null || expectedHeadsFor.Contains(x.RowKey))
            && x.CustomerReference is not null && x.FullKey is not null).ToArray();
        var heads = observeLegacy ? await LegacyHeads(scope, request.BaseDate, observedRows
            .Select(x => x.FullKey!.CustomerCd).Distinct(StringComparer.Ordinal).ToArray(), ct) : [];
        var candidates = profile is null || !observePublication ? [] : observedRows.Where(x => x.Issues.Length == 0 &&
                (expectedHeadsFor is null || expectedHeadsFor.Contains(x.RowKey)))
            .Select(x => SheetPricePublishedHeadsV1.KeyDigest(SheetPriceIdentityKeyV1.Of(x, profile.Snapshot)))
            .Distinct(StringComparer.Ordinal).ToArray();
        var published = await SheetPricePublishedHeadsV1.Read(publication,
            candidates.Length == 0 ? [] : await publication.Identities(candidates, ct), ct);
        foreach (var (digest, history) in published.ToArray())
        {
            // 预检只投影可读正式头，提交仍在身份锁内重新检查实际占用的键。
            try { await originals.RequireVersions(access, history.Versions, ct); }
            catch (OrderPriceCorrectionException error) when (Hidden(error)) { published.Remove(digest); }
        }
        var output = rows.Select(row =>
        {
            if (row.FullKey is { } key && duplicateKeys.Contains(key)) row = RowIssue(row, "fullKey", "DUPLICATE_ROW_KEYS");
            if (row.Issues.Length != 0 || row.FullKey is null || profile is null) return row;
            if (expectedHeadsFor is not null && !expectedHeadsFor.Contains(row.RowKey)) return row;
            if (heads.TryGetValue(row.FullKey, out var head))
            {
                if (head.Version is not { Length: > 0 }) return RowIssue(row, "expectedPriceHead", "LEGACY_HEAD_UNPROVEN");
                row = row with { ExpectedPriceHead = new(head.Id, Convert.ToBase64String(head.Version), PriceText(head.Price)) };
            }
            var identity = SheetPriceIdentityKeyV1.Of(row, profile.Snapshot);
            if (published.TryGetValue(SheetPricePublishedHeadsV1.KeyDigest(identity), out var history))
            {
                if (history.Identity.Key != identity || history.LatestControl is not { } control)
                    return RowIssue(row, "expectedPriceHead", "PRICE_HEAD_UNPROVEN");
                var (state, source) = history.HeadForPublication(request.BaseDate);
                if (state == "RETIRED") return RowIssue(row, "expectedPriceHead", "PRICE_IDENTITY_RETIRED");
                if (state == "CONFLICT") return RowIssue(row, "expectedPriceHead", "CONFLICT");
                row = row with { ExpectedControlRevision = SheetPricePublishedHeadsV1.Number(control.Revision) };
                if (source is not null)
                {
                    var version = source.Version;
                    return row with { Classification = "REPLACE", MetadataComparison = "KNOWN",
                        ExpectedPublishedHead = new(version.Reference, row.ExpectedControlRevision, version.UnitPrice) };
                }
            }
            return row.ExpectedPriceHead is null ? row with { Classification = "CREATE", MetadataComparison = "NEW" }
                : row with { Classification = "REPLACE", MetadataComparison = "UNKNOWN_TO_KNOWN" };
        }).ToArray();
        return Finish(request, scope, metadata, profile?.Snapshot, file, reason, output, issues, masterSources);
    }

    internal Task RecheckRestore(OperationsAccessV1 access, SheetPriceVersionV1 original, SheetPriceProfileRefV1 policy,
        CancellationToken ct) => RecheckPublishedSources(access, original, policy, null, ct);

    internal Task RecheckForEstimate(OperationsAccessV1 access, SheetPriceVersionV1 original, DateOnly basisDate, CancellationToken ct) =>
        RecheckPublishedSources(access, original, original.Profile.ProfileRef, basisDate, ct);

    private async Task RecheckPublishedSources(OperationsAccessV1 access, SheetPriceVersionV1 original,
        SheetPriceProfileRefV1 policy, DateOnly? estimateBasis, CancellationToken ct)
    {
        var scope = original.FullKey.Scope;
        var observeLegacy = estimateBasis is null;
        var date = estimateBasis ?? original.BusinessRevisionDate;
        var basis = await partners.ObservePriceBaseAsync(access, scope.LegalEntityKey, scope.BaseCd, ct);
        var catalogRead = await catalog.Read(access, scope, date, FormatVersion, basis, ct);
        var selected = catalogRead.Profiles.SingleOrDefault(profile => profile.Snapshot.ProfileRef == policy);
        if (selected is null || policy != original.Profile.ProfileRef) throw new OrderPriceCorrectionException("PRICE_RESTORE_UNPROVEN", 409);
        var now = clock.GetUtcNow();
        var ticket = new Ticket(Guid.NewGuid(), access.ActorId, scope, access.ReadScopeVersion, basis, date, FormatVersion, now, now.AddMinutes(10));
        var metadata = Metadata("", ticket, catalogRead);
        var key = original.FullKey;
        var rowKey = original.Applicability.RowKey;
        var selection = new SheetPriceMetadataSelectionV1("", metadata.ContextDigest, policy,
            [new(rowKey, original.Applicability.ProductReference, original.Applicability.ZeroReason)]);
        string[] cells = [original.SalesStaffCd, key.CustomerCd, key.SheetFlute, key.PaperCdF, key.PrintCdF, key.EmbossCdF,
            key.PaperCdC, key.PrintCdC, key.EmbossCdC, key.PaperCdB, key.PrintCdB, key.EmbossCdB, original.UnitPrice];
        if (original.File is { } file)
        {
            var current = await files.ReadPriceOriginalAsync(access, file.Reference.Id, ct);
            if (current.ContentRef != file.Reference || current.StateVersion != file.StateVersion || current.FileName != file.FileName
                || current.Availability != "AVAILABLE" || file.ParserVersion != SheetPriceWorkbookV1.ParserVersion)
                throw new OrderPriceCorrectionException("PRICE_RESTORE_UNPROVEN", 409);
        }
        var checkedVersion = await Build(access, new(scope.LegalEntityKey, scope.BaseCd, date, scope.ImportDiv, FormatVersion),
            scope, metadata, selected, selection, [new(rowKey, null, cells, [], false)], original.File, original.ManualReason,
            [], ct, observePublication: false, observeLegacy: observeLegacy);
        var resolved = checkedVersion.SupplementSnapshot.ResolvedRows.SingleOrDefault();
        if (resolved is not null && !observeLegacy)
            resolved = resolved with { ValidFrom = original.Applicability.ValidFrom };
        if (checkedVersion.Status != "READY" || checkedVersion.Rows[0].CustomerReference != original.Customer ||
            observeLegacy && checkedVersion.Rows[0].ExpectedPriceHead != original.LegacyHead ||
            resolved != original.Applicability ||
            !observeLegacy && selected.Snapshot.ProfileControlRevision != original.Profile.ProfileControlRevision ||
            !observeLegacy && original.SourceMasterRefs.Except(checkedVersion.SupplementSnapshot.DependencyHeadVector).Any() ||
            checkedVersion.SupplementSnapshot.DependencyHeadVector.Except(original.SourceMasterRefs).Any())
            throw new OrderPriceCorrectionException("PRICE_RESTORE_UNPROVEN", 409);
        access.AtCommit(_ => catalog.ConfigurationUnchanged(selected.Snapshot) ? Task.CompletedTask :
            Task.FromException(new OrderPriceCorrectionException("PRICE_RESTORE_UNPROVEN", 409)));
    }

    private static SheetPricePreviewRowV1 RowIssue(SheetPricePreviewRowV1 row, string path, string code)
        => row with { Issues = [..row.Issues, new(path, code, row.RowKey, row.SourceLine)] };

    private static (SheetPriceKeyV1? Key, string? Price, List<SheetPriceIssueV1> Issues) ValidateRow(InputRow row,
        SheetPriceScopeV1 scope, DateOnly date, Profile? profile, SheetPriceMasterEvidenceV1 masters,
        HashSet<SheetPriceSourceV1> masterSources)
    {
        var issues = new List<SheetPriceIssueV1>();
        void Add(int index, string code) => issues.Add(new(CellPaths[index], code, row.Key, row.Line));
        if (row.ExtraColumns) issues.Add(new("row", "COLUMN_COUNT_INVALID", row.Key, row.Line));
        var valid = new bool[12];
        for (var i = 0; i < valid.Length; i++)
        {
            var text = row.Values[i];
            if (row.Formulas.Contains(i)) { Add(i, "FORMULA_FORBIDDEN"); continue; }
            if (string.IsNullOrWhiteSpace(text)) { Add(i, "FIELD_REQUIRED"); continue; }
            if (!Code(text, i == 2 ? 4 : 20)) { Add(i, "FIELD_FORMAT_INVALID"); continue; }
            valid[i] = true;
            if (i == 1) continue;
            var original = i switch
            {
                0 => masters.Staff.GetValueOrDefault(text),
                2 => masters.Flutes.GetValueOrDefault(text),
                4 or 7 or 10 => masters.Prints.GetValueOrDefault(text),
                5 or 8 or 11 when profile?.Definition.EmbossCodes.Contains(text, StringComparer.Ordinal) == true =>
                    masters.Emboss.GetValueOrDefault(text),
                _ => null
            };
            if (original is not null) masterSources.Add(original);
            else if (!(i is 3 or 6 or 9 && masters.BusinessDateProven && profile?.VerifiedPapers.Contains(text) == true))
                Add(i, "MASTER_UNPROVEN");
        }
        string? price = null;
        if (row.Formulas.Contains(12)) Add(12, "FORMULA_FORBIDDEN");
        else if (!Amount(row.Values[12], 4, 11, out var amount)) Add(12, "PRICE_AMOUNT_INVALID");
        else price = PriceText(amount);
        var v = row.Values;
        var key = valid.Skip(1).All(x => x) ? new SheetPriceKeyV1(scope, date, v[1]!, v[2]!, v[3]!, v[4]!, v[5]!,
            v[6]!, v[7]!, v[8]!, v[9]!, v[10]!, v[11]!) : null;
        return (key, price, issues);
    }

    private async Task<Dictionary<SheetPriceKeyV1, LegacyRow>> LegacyHeads(SheetPriceScopeV1 scope, DateOnly day, string[] customers, CancellationToken ct)
    {
        if (customers.Length == 0) return [];
        var date = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc);
        var query = scope.ImportDiv == SheetPriceImportDiv.Standard
            ? db.SheetUnitPrices.AsNoTracking().Where(r => !r.IsDeleted && r.BaseCd == scope.BaseCd && r.RevisionDate == date && customers.Contains(r.CustomerCd))
                .Select(r => new LegacyRow(r.Id, r.RowVersion, r.CustomerCd, r.SheetFlute, r.PaperCdF, r.PrintCdF, r.EmbossCdF,
                    r.PaperCdC, r.PrintCdC, r.EmbossCdC, r.PaperCdB, r.PrintCdB, r.EmbossCdB, r.UnitPrice))
            : db.SheetUnitPriceEstimates.AsNoTracking().Where(r => !r.IsDeleted && r.BaseCd == scope.BaseCd && r.RevisionDate == date && customers.Contains(r.CustomerCd))
                .Select(r => new LegacyRow(r.Id, r.RowVersion, r.CustomerCd, r.SheetFlute, r.PaperCdF, r.PrintCdF, r.EmbossCdF,
                    r.PaperCdC, r.PrintCdC, r.EmbossCdC, r.PaperCdB, r.PrintCdB, r.EmbossCdB, r.UnitPrice));
        return (await query.ToArrayAsync(ct)).ToDictionary(x => x.Key(scope, day));
    }

    private SheetPricePreviewReadV1 Rejected(SheetPriceContextRequestV1 request, SheetPriceScopeV1 scope, SheetPriceMetadataReadV1 metadata,
        List<SheetPriceIssueV1> issues) => Finish(request, scope, metadata, null, null, null, [], issues);

    private SheetPricePreviewReadV1 Finish(SheetPriceContextRequestV1 request, SheetPriceScopeV1 scope, SheetPriceMetadataReadV1 metadata,
        SheetPriceProfileSnapshotV1? profile, SheetPriceFileSourceV1? file, string? reason, SheetPricePreviewRowV1[] rows,
        List<SheetPriceIssueV1> issues, HashSet<SheetPriceSourceV1>? masterSources = null)
    {
        var id = Guid.NewGuid();
        var now = clock.GetUtcNow();
        var ready = issues.Count == 0 && rows.All(x => x.Issues.Length == 0);
        var status = ready ? "READY" : "INVALID";
        var all = issues.Distinct().Concat(rows.SelectMany(x => x.Issues)).OrderBy(x => x.RowKey, StringComparer.Ordinal)
            .ThenBy(x => x.Path, StringComparer.Ordinal).ThenBy(x => x.Code, StringComparer.Ordinal).ToArray();
        var context = new SheetPricePreviewMetadataV1(metadata.ContextId, metadata.ContextDigest, metadata.Scope, metadata.BaseDate,
            metadata.FormatVersion, metadata.ActorPolicyRef, metadata.ExpiresAt, metadata.Profiles.Select(x => x.ProfileRef).ToArray());
        var resolved = profile is null ? [] : rows.Where(row => row.Issues.Length == 0 && row.FullKey is not null)
            .Select(row => new SheetPriceResolvedRowV1(row.RowKey, profile.Currency.Code, profile.Currency.CurrencySourceRef,
                profile.Currency.PolicySourceRef, profile.MeasureUnit.UnitSourceRef, profile.OutputUnitPolicy.PolicySourceRef!,
                profile.ProductPolicy.PolicySourceRef, row.ProductReference, profile.QuantityPolicy.PolicySourceRef!, request.BaseDate,
                profile.WindowPolicy.FixedEnd, profile.WindowPolicy.PolicySourceRef!, profile.ZeroPolicy.PolicySourceRef!, row.ZeroReason)).ToArray();
        var dependencies = (profile?.DependencyHeadVector ?? []).Concat(masterSources ?? [])
            .OrderBy(x => x.Owner, StringComparer.Ordinal).ThenBy(x => x.Id, StringComparer.Ordinal)
            .ThenBy(x => x.Version, StringComparer.Ordinal).ToArray();
        var supplement = new SheetPriceSupplementSnapshotV1(context, profile, profile?.ProfileControlRevision, dependencies, resolved);
        var digest = Hash("ERPPRICE_PREVIEW", new { previewId = id, scope, request.BaseDate, request.FormatVersion, status,
            supplementSnapshot = supplement, file, manualReason = reason, rows, issues = all, metadata.ExpiresAt });
        return new(id, digest, scope, request.BaseDate, request.FormatVersion, status, supplement, file, reason, rows, all, metadata.ExpiresAt, now);
    }

    private static string PriceText(decimal amount) => amount.ToString("0.####", CultureInfo.InvariantCulture);

    internal static string Hash(string domain, object body)
    {
        using var bytes = new MemoryStream();
        using (var json = new Utf8JsonWriter(bytes, new JsonWriterOptions { Encoder = Wire.Encoder }))
            Canonical(json, JsonSerializer.SerializeToElement(new { domain, schemaVersion = "X1-R2-1", payload = body }, Wire));
        return Convert.ToHexStringLower(SHA256.HashData(bytes.GetBuffer().AsSpan(0, checked((int)bytes.Length))));
    }

    private static void Canonical(Utf8JsonWriter json, JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                json.WriteStartObject();
                foreach (var field in value.EnumerateObject().OrderBy(x => x.Name, StringComparer.Ordinal))
                { json.WritePropertyName(field.Name); Canonical(json, field.Value); }
                json.WriteEndObject();
                break;
            case JsonValueKind.Array:
                json.WriteStartArray();
                foreach (var item in value.EnumerateArray()) Canonical(json, item);
                json.WriteEndArray();
                break;
            case JsonValueKind.Number:
                json.WriteStringValue(value.GetRawText());
                break;
            default:
                value.WriteTo(json);
                break;
        }
    }
}
