using System.Globalization;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Pub;
using Microsoft.AspNetCore.DataProtection;
using static CP6.Core.Services.Erp.SheetPriceOriginalReadV1;
using static CP6.Core.Services.Erp.SheetPricePreflightV1;
using static CP6.Core.Services.Erp.SheetPriceProfileCatalogV1;
using static CP6.Core.Services.Erp.SheetPricePublicationStoreV1;
using static CP6.Core.Services.Erp.SheetPricePublishedHeadsV1;

namespace CP6.Core.Services.Erp;

public sealed partial class SheetPricePublicationV1(CP6Context db, OperationsOwnerV1 owner, SheetPricePreflightV1 preflight,
    BusinessPartnerWorkspaceV1 partners, FileContentOwnerV1 files, IDataProtectionProvider protection, TimeProvider clock)
{
    private const string JournalOwner = "Main.Erp.SheetPrice.v1";
    private const string Contract = "Main.Erp.SheetPrice.commands.v1";
    private readonly SheetPricePublicationStoreV1 store = new(db, protection);
    private readonly SheetPriceOriginalReadV1 originals = new(db, partners, files);
    private readonly MainOwnerOperationJournalV1 journal = new(db);

    public Task<SheetPriceReceiptV1> CommitAsync(Guid key, SheetPriceBatchRequestV1 input, CancellationToken ct)
    {
        if (key == Guid.Empty || input is null || input.PreviewId == Guid.Empty || !Digest(input.PreviewDigest) ||
            !Digest(input.SelectionDigest) || !Reason(input.Reason) || input.SelectedRowIds is not { Length: > 0 and <= 20_000 })
            throw Error("PRICE_BATCH_INPUT_INVALID", 400);
        var ids = input.SelectedRowIds.Select(NormalizeRowId).Order(StringComparer.Ordinal).ToArray();
        if (ids.Distinct(StringComparer.Ordinal).Count() != ids.Length || SelectionDigest(input.PreviewId, input.PreviewDigest, ids) != input.SelectionDigest)
            throw Error("PRICE_SELECTION_INVALID", 400);
        var request = input with { SelectedRowIds = ids };
        return Write(async (access, token) =>
        {
            await RequireReadScope(access, token);
            await store.Lock("command", [key.ToString("D")], token);
            var original = await journal.Read(JournalOwner, key, token);
            if (original is not null)
                return await Replay(access, key, original, scope => BatchIntent(access.ActorId, scope, request), token);

            var preview = await store.ReadPreview(request.PreviewId, access.ActorId, token) ?? throw Missing();
            var edit = await access.ActionAsync(Resource, "edit", token);
            edit.RequirePriceWrite();
            await RequirePreviewScope(access, preview, token);
            if (preview.PreviewDigest != request.PreviewDigest || preview.Status != "READY") throw Error("PRICE_PREVIEW_INVALID", 409);
            var selected = preview.Rows.Where(row => Array.BinarySearch(ids, row.RowKey, StringComparer.Ordinal) >= 0).ToArray();
            if (selected.Length != ids.Length) throw Error("PRICE_SELECTION_INVALID", 400);
            await store.Lock("preview", [preview.PreviewId.ToString("D")], token);
            if (await store.PreviewCommand(preview.PreviewId, token) is { } previous)
            {
                var receipt = await journal.Read(JournalOwner, previous, token) ?? throw Missing();
                await Replay(access, previous, receipt, null, token);
                throw Error("PRICE_PREVIEW_ALREADY_COMMITTED", 409);
            }
            await store.RequireWriteCatalog(token);
            var scope = preview.Scope;
            var profile = preview.SupplementSnapshot.ProfileSnapshot!;
            var planned = selected.ToDictionary(row => row.RowKey, row => SheetPriceIdentityKeyV1.Of(row, profile));
            var digests = planned.Values.Select(KeyDigest).Distinct(StringComparer.Ordinal).ToArray();
            await store.Lock("identity", digests, token);
            await store.LockLegacy(scope.ImportDiv, token);
            var intent = BatchIntent(access.ActorId, scope, request);
            // 先核对整批已占用键的普通读权，再披露任一选中键的状态。
            var heads = await ReadAuthorizedHeads(access, digests, token);
            // 身份锁内先拒绝停用或无法唯一裁决的选中键，整批保留原预检和原件。
            foreach (var digest in digests)
            {
                if (!heads.TryGetValue(digest, out var history)) continue;
                var (state, _) = history.HeadForPublication(preview.BaseDate);
                if (state == "RETIRED") throw Error("PRICE_IDENTITY_RETIRED", 409);
                if (state == "CONFLICT") throw Error("CONFLICT", 409);
            }
            try
            {
                var fresh = await preflight.Recheck(access, preview, token, expectedHeadsFor: ids.ToHashSet(StringComparer.Ordinal));
                var current = fresh.Rows.ToDictionary(row => row.RowKey, StringComparer.Ordinal);
                foreach (var row in selected)
                {
                    var latest = current[row.RowKey];
                    if (!SameHead(row, latest))
                        throw Error("PREVIEW_STALE", 409);
                }
            }
            catch (OrderPriceCorrectionException error) when (error.Status is 404 or 409 or 412 or 422)
            {
                var rejected = Receipt(key, preview, request.SelectionDigest, "REJECTED", "PREVIEW_STALE", scope,
                    selected.Select(row => new SheetPriceBatchRowResultV1(row.RowKey, "STALE", null)).ToArray(), null);
                await Save(access, intent, rejected, new { reason = request.Reason, effect = "ZERO_PRICE_WRITES" }, token);
                return rejected;
            }

            var resolved = preview.SupplementSnapshot.ResolvedRows.ToDictionary(row => row.RowKey, StringComparer.Ordinal);
            var changes = new List<SheetPriceBatchRowResultV1>(selected.Length);
            foreach (var row in selected.OrderBy(row => KeyDigest(planned[row.RowKey]), StringComparer.Ordinal))
            {
                var identity = planned[row.RowKey];
                var digest = KeyDigest(identity);
                var history = heads.GetValueOrDefault(digest);
                changes.Add(await Publish(access, preview, row, resolved[row.RowKey], identity, digest, history, request.Reason, token));
            }
            await store.ConsumePreview(preview.PreviewId, key, token);
            var ordered = changes.OrderBy(row => row.RowKey, StringComparer.Ordinal).ToArray();
            var result = Receipt(key, preview, request.SelectionDigest, "COMMITTED", null, scope, ordered, null);
            await Save(access, intent, result, new { reason = request.Reason, selected = selected.Select(row => new
            {
                row.RowKey, row.FullKey, row.ExpectedPriceHead, row.ExpectedPublishedHead, row.ExpectedControlRevision, row.UnitPrice
            }) }, token);
            return result;
        }, ct);
    }

    private async Task<Dictionary<string, SheetPricePublishedHeadsV1>> ReadAuthorizedHeads(OperationsAccessV1 access,
        string[] digests, CancellationToken ct)
    {
        var heads = await Read(store, await store.Identities(digests, ct), ct);
        foreach (var digest in digests)
        {
            if (heads.TryGetValue(digest, out var history))
                await originals.RequireVersions(access, history.Versions, ct);
        }
        return heads;
    }

    private static bool SameHead(SheetPricePreviewRowV1 expected, SheetPricePreviewRowV1 latest) =>
        latest.ExpectedPriceHead == expected.ExpectedPriceHead && latest.ExpectedPublishedHead == expected.ExpectedPublishedHead &&
        latest.ExpectedControlRevision == expected.ExpectedControlRevision && latest.CustomerReference == expected.CustomerReference &&
        latest.FullKey == expected.FullKey && latest.ProductReference == expected.ProductReference && latest.UnitPrice == expected.UnitPrice;

    public static string SelectionDigest(Guid previewId, string previewDigest, IEnumerable<string> selected) =>
        Hash("ERPPRICE_SELECTION", new { previewId, previewDigest,
            selectedRowIds = selected.Select(NormalizeRowId).Order(StringComparer.Ordinal).ToArray() });

    private static string NormalizeRowId(string? key)
    {
        if (key is { Length: 38 } && key.StartsWith("M:", StringComparison.Ordinal) &&
            Guid.TryParseExact(key.AsSpan(2), "D", out var id) && id != Guid.Empty) return "M:" + id.ToString("D");
        if (key is { Length: > 2 and <= 12 } && key.StartsWith("L:", StringComparison.Ordinal) &&
            int.TryParse(key.AsSpan(2), NumberStyles.None, CultureInfo.InvariantCulture, out var line) && line > 1 &&
            key[2..] == Number(line)) return key;
        throw Error("PRICE_SELECTION_INVALID", 400);
    }

    private static byte[] BatchIntent(Guid actor, SheetPriceScopeV1 scope, SheetPriceBatchRequestV1 request) =>
        Encode(new { action = "P03", actor, scope, request, intentDigest = Hash("ERPPRICE_BATCH_INTENT", new { actor, scope, request }) });

    private async Task<SheetPriceBatchRowResultV1> Publish(OperationsAccessV1 access, SheetPricePreviewReadV1 preview,
        SheetPricePreviewRowV1 row, SheetPriceResolvedRowV1 applicability, SheetPriceIdentityKeyV1 identity, string keyDigest,
        SheetPricePublishedHeadsV1? past, string reason, CancellationToken ct)
    {
        var profile = preview.SupplementSnapshot.ProfileSnapshot!;
        if (past is not null && past.Identity.Key != identity) throw Error("PRICE_HEAD_CHANGED", 409);
        var prior = past?.HeadOn(preview.BaseDate).Version?.Version;
        var sources = preview.SupplementSnapshot.DependencyHeadVector;
        if (prior is not null && prior.UnitPrice == row.UnitPrice && prior.SalesStaffCd == row.RawValues[0] &&
            prior.Customer == row.CustomerReference && prior.Profile.ProfileRef == profile.ProfileRef &&
            (prior.Applicability with { RowKey = "" }) == (applicability with { RowKey = "" }) &&
            prior.SourceMasterRefs.SequenceEqual(sources))
            return new(row.RowKey, "NO_CHANGE", prior.Reference);
        var id = past?.Identity.Id ?? Guid.NewGuid();
        if (past is null) await store.AddIdentity(id, keyDigest, identity, ct);
        var next = checked((past?.LastVersion ?? 0) + 1);
        var revision = checked((past?.LatestControl?.Revision ?? 0) + 1);
        var now = clock.GetUtcNow();
        var version = new SheetPriceVersionV1(new(id, Number(next), ""), preview.BaseDate, row.FullKey!, row.CustomerReference!,
            row.RawValues[0]!, row.UnitPrice!, applicability, profile, sources, preview.File, preview.ManualReason, row.ExpectedPriceHead,
            prior?.Reference.VersionNo, access.ActorId, now);
        version = version with { Reference = version.Reference with { ContentDigest = VersionDigest(version) } };
        await store.AddVersion(version, next, ct);
        var control = new SheetPriceControlV1(id, Number(revision), "ACTIVE", preview.BaseDate, Number(next), profile.ProfileRef,
            reason, access.ActorId, now);
        var affected = past?.Versions.Select(item => item.Version.Reference).Append(version.Reference).ToArray() ?? [version.Reference];
        await store.AddControl(control, revision, next, affected, ct);
        return new(row.RowKey, prior is null && row.ExpectedPriceHead is null ? "CREATE" : "REPLACE", version.Reference);
    }

    internal static string VersionDigest(SheetPriceVersionV1 version) => Hash("ERPPRICE_VERSION_CONTENT", new
    {
        version.Reference.PriceId, version.Reference.VersionNo, version.BusinessRevisionDate, version.FullKey, version.Customer,
        version.SalesStaffCd, version.UnitPrice, version.Applicability, version.Profile, version.SourceMasterRefs, version.File,
        version.ManualReason, version.LegacyHead, version.SupersedesVersion, version.CreatedBy, version.CreatedAt
    });

    private SheetPriceReceiptV1 Receipt(Guid key, SheetPricePreviewReadV1? preview, string? selection, string state,
        string? error, SheetPriceScopeV1 scope, SheetPriceBatchRowResultV1[] rows, SheetPriceControlV1? control)
    {
        var result = new SheetPriceReceiptV1(key, preview?.PreviewId, preview?.PreviewDigest, selection, state, error, scope,
            rows, control, clock.GetUtcNow(), "");
        return result with { ReceiptDigest = ReceiptDigest(result) };
    }

    private static string ReceiptDigest(SheetPriceReceiptV1 receipt) => Hash("X1_LOCAL_COMMAND_RECEIPT", new
    {
        receipt.CommandKey, receipt.PreviewId, receipt.PreviewDigest, receipt.SelectionDigest, receipt.State, receipt.ErrorCode,
        receipt.Scope, receipt.Rows, receipt.Control, receipt.DecidedAt
    });

    private static Guid[] ReceiptObjects(SheetPriceReceiptV1 result) =>
        result.Rows.Select(row => row.Version?.PriceId).Append(result.Control?.PriceId).OfType<Guid>().Distinct().ToArray();

    private Task Save(OperationsAccessV1 access, byte[] intent, SheetPriceReceiptV1 result, object detail, CancellationToken ct) =>
        journal.Store(JournalOwner, Contract, result.CommandKey, access.ActorId, intent, result,
            ReceiptObjects(result),
            new { access.ActorId, access.ReadScopeVersion, result.Scope, result.ReceiptDigest, result.State, detail }, ct);

    private async Task<T> Write<T>(Func<OperationsAccessV1, CancellationToken, Task<T>> body, CancellationToken ct, bool fullDraft = false)
    {
        try { return await owner.ExecuteAsync(Resource, "query", true, body, ct); }
        catch (OrderPriceCorrectionException error) when (error.Message == "OPERATIONS_OUTCOME_UNKNOWN")
        { throw Error("COMMIT_UNKNOWN", 503, error); }
        catch (OrderPriceCorrectionException error) when (HideOwnerFailure(error, fullDraft)) { throw Missing(); }
    }

    private static OrderPriceCorrectionException Error(string code, int status, Exception? source = null) => new(code, status, source);
}
