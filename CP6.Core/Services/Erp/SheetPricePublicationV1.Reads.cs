using System.Diagnostics;
using System.Globalization;
using CP6.Core.Services.Integration;
using CP6.Entity.DTOs;
using static CP6.Core.Services.Erp.SheetPriceOriginalReadV1;
using static CP6.Core.Services.Erp.SheetPricePreflightV1;
using static CP6.Core.Services.Erp.SheetPriceProfileCatalogV1;
using static CP6.Core.Services.Erp.SheetPricePublicationStoreV1;
using static CP6.Core.Services.Erp.SheetPricePublishedHeadsV1;

namespace CP6.Core.Services.Erp;

public sealed partial class SheetPricePublicationV1
{
    public Task<SheetPriceReceiptV1> RecoverAsync(Guid key, CancellationToken ct) => ReadVisible(async (access, token) =>
    {
        await RequireReadScope(access, token);
        if (key == Guid.Empty) throw Missing();
        var original = await journal.Read(JournalOwner, key, token) ?? throw Missing();
        return await Replay(access, key, original, null, token);
    }, ct);

    public Task<object> ReadPreviewAsync(Guid id, CancellationToken ct) => ReadVisible<object>(async (access, token) =>
    {
        await RequireReadScope(access, token);
        var preview = await store.ReadPreview(id, access.ActorId, token) ?? throw Missing();
        await RequirePreviewScope(access, preview, token);
        var now = clock.GetUtcNow();
        var status = now >= preview.ExpiresAt ? "EXPIRED" : preview.Status;
        if (status == "READY")
        {
            if (await store.PreviewCommand(id, token) is not null) status = "CONSUMED";
            else
            {
                try
                {
                    var fresh = await preflight.Recheck(access, preview, token, validateBeforeCommit: false);
                    if (!preview.Rows.Zip(fresh.Rows).All(pair => pair.First.RowKey == pair.Second.RowKey && SameHead(pair.First, pair.Second)))
                        status = "STALE";
                }
                catch (OrderPriceCorrectionException error) when (error.Status is 404 or 409 or 412 or 422) { status = "STALE"; }
            }
        }
        return new { preview, currentStatus = status, asOf = now, correlationId = Correlation };
    }, ct);

    public Task<SheetPriceVersionReadV1> ReadVersionAsync(Guid id, string versionNo, CancellationToken ct) =>
        ReadVisible(async (access, token) =>
        {
            await RequireReadScope(access, token);
            if (id == Guid.Empty || !Revision(versionNo)) throw Missing();
            var version = await store.ReadVersion(id, long.Parse(versionNo, System.Globalization.CultureInfo.InvariantCulture), token)
                ?? throw Missing();
            return await ProjectVersion(access, version, (await store.Controls([id], token)).MaxBy(x => x.Revision), token);
        }, ct);

    public Task<SheetPriceQueryResultV1> QueryAsync(SheetPriceQueryRequestV1 query, CancellationToken ct)
    {
        if (query is null || !Code(query.LegalEntityKey, 64) || !Code(query.BaseCd, 10) || query.BasisDate == default ||
            query.ImportDiv is not (SheetPriceImportDiv.Standard or SheetPriceImportDiv.Estimate) ||
            query.CustomerBpId == Guid.Empty || query.CustomerCd is not null && !Code(query.CustomerCd, 20) ||
            query.SalesStaffCd is not null && !Code(query.SalesStaffCd, 20) || query.Page < 1 || query.PageSize is < 1 or > 100 ||
            (long)(query.Page - 1) * query.PageSize > int.MaxValue || query.Sort is not ("CUSTOMER" or "DATE" or "COMPOSITION") ||
            query.Direction is not ("ASC" or "DESC")) throw Error("PRICE_QUERY_INPUT_INVALID", 400);
        return ReadVisible(async (access, token) =>
        {
            await partners.ObservePriceBaseAsync(access, query.LegalEntityKey, query.BaseCd, token);
            await access.SourceAsync(OperationsOwnerV1.BusinessPartner, token);
            if (query.CustomerBpId is { } id && query.CustomerCd is { } code &&
                (await partners.ObservePriceCustomerAsync(access, query.LegalEntityKey, query.BaseCd, code, token)).Id != id)
                throw Missing();
            var history = await Read(store, await store.List(query, token), token);
            var visible = new List<(Identity Identity, DateOnly Day, SheetPriceQueryItemV1 Item)>();
            foreach (var series in history.Values)
            {
                var (state, version) = series.Effective(query.BasisDate);
                if (state == "NOT_FOUND") continue;
                try
                {
                    if (version is null)
                    {
                        // 冲突和停用也需按全部相关版本的普通读门核对，避免借状态判断原件存在。
                        var candidates = series.Versions.Where(x => x.Day <= query.BasisDate).ToArray();
                        if (candidates.Length == 0 || query.SalesStaffCd is { } staff &&
                            !candidates.Any(candidate => candidate.Version.SalesStaffCd == staff)) continue;
                        await originals.RequireVersions(access, candidates, token);
                        visible.Add((series.Identity, candidates.Max(x => x.Day), new(series.Identity.Id, state, null)));
                        continue;
                    }
                    if (query.SalesStaffCd is { } staffCode && version.Version.SalesStaffCd != staffCode) continue;
                    var price = await ProjectVersion(access, version, series.LatestControl, token);
                    visible.Add((series.Identity, version.Day, new(series.Identity.Id, state, price)));
                }
                catch (OrderPriceCorrectionException error) when (Hidden(error)) { }
            }
            string SortKey((Identity Identity, DateOnly Day, SheetPriceQueryItemV1 Item) row) => query.Sort switch
            {
                "CUSTOMER" => row.Identity.Key.Composition.CustomerCd,
                "DATE" => row.Day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                _ => CompositionOrder(row.Identity.Key.Composition)
            };
            var ordered = query.Direction == "ASC" ? visible.OrderBy(SortKey, StringComparer.Ordinal) : visible.OrderByDescending(SortKey, StringComparer.Ordinal);
            var offset = (query.Page - 1) * query.PageSize;
            var page = ordered.ThenBy(x => x.Identity.Id).Skip(offset).Take(query.PageSize)
                .Select(x => x.Item).ToArray();
            var legacy = await LegacyQuery(access, query, token);
            return new SheetPriceQueryResultV1(page, visible.Count, legacy.Skip(offset).Take(query.PageSize).ToArray(), legacy.Count,
                Correlation, clock.GetUtcNow());
        }, ct);
    }

    private static string CompositionOrder(SheetPriceKeyV1 key) => string.Join('\u001f', key.SheetFlute,
        key.PaperCdF, key.PrintCdF, key.EmbossCdF, key.PaperCdC, key.PrintCdC, key.EmbossCdC,
        key.PaperCdB, key.PrintCdB, key.EmbossCdB, key.CustomerCd);

    private async Task<List<SheetPriceLegacyReadV1>> LegacyQuery(OperationsAccessV1 access, SheetPriceQueryRequestV1 query, CancellationToken ct)
    {
        var raw = await new SheetUnitPriceService(db).SearchAsync(new()
        {
            BaseCd = query.BaseCd, BaseDate = query.BasisDate.ToDateTime(TimeOnly.MaxValue, DateTimeKind.Utc),
            ImportDiv = query.ImportDiv, CustomerCd = query.CustomerCd, SalesStaffCd = query.SalesStaffCd
        });
        var visible = new List<SheetPriceLegacyReadV1>();
        var scope = new SheetPriceScopeV1(db.CurrentTenantId, query.LegalEntityKey, query.BaseCd, query.ImportDiv);
        foreach (var group in raw.GroupBy(x => x.CustomerCd.TrimEnd(' '), StringComparer.Ordinal))
        {
            try
            {
                var current = await partners.ObservePriceCustomerAsync(access, scope.LegalEntityKey, scope.BaseCd, group.Key, ct);
                if (query.CustomerBpId is { } id && id != current.Id) continue;
            }
            catch (OrderPriceCorrectionException error) when (Hidden(error)) { continue; }
            foreach (var row in group)
                visible.Add(new(new(scope, DateOnly.FromDateTime(row.RevisionDate), row.CustomerCd, row.SheetFlute,
                    row.PaperCdF, row.PrintCdF, row.EmbossCdF, row.PaperCdC, row.PrintCdC, row.EmbossCdC,
                    row.PaperCdB, row.PrintCdB, row.EmbossCdB), row.RevisionDate, row.SalesStaffCd,
                    row.UnitPrice.ToString("0.####", CultureInfo.InvariantCulture)));
        }
        return visible;
    }

    private async Task<SheetPriceVersionReadV1> ProjectVersion(OperationsAccessV1 access, VersionRow raw, ControlRow? control,
        CancellationToken ct)
    {
        var version = raw.Version;
        await originals.RequireVersion(access, version, ct);
        return new(version, control?.Control, Correlation, clock.GetUtcNow());
    }

    private async Task<SheetPriceReceiptV1> Replay(OperationsAccessV1 access, Guid key, MainOwnerOperationJournalV1.Original original,
        Func<SheetPriceScopeV1, byte[]>? comparison, CancellationToken ct)
    {
        if (original.Actor != access.ActorId || original.Contract != Contract) throw Missing();
        // 公共原结果账按原有序列化存储，正文只在普通读门通过后披露。
        var receipt = System.Text.Json.JsonSerializer.Deserialize<SheetPriceReceiptV1>(original.Result);
        if (receipt is null || receipt.CommandKey != key || receipt.Scope.TenantId != db.CurrentTenantId ||
            receipt.ReceiptDigest != ReceiptDigest(receipt) || !ReceiptObjects(receipt).SequenceEqual(original.Objects)) throw Missing();
        await partners.ObservePriceBaseAsync(access, receipt.Scope.LegalEntityKey, receipt.Scope.BaseCd, ct);
        if (receipt.PreviewId is { } previewId)
        {
            var preview = await store.ReadPreview(previewId, access.ActorId, ct) ?? throw Missing();
            if (preview.PreviewDigest != receipt.PreviewDigest) throw Missing();
            await RequirePreviewScope(access, preview, ct);
            if (receipt.ErrorCode == "PREVIEW_STALE")
            {
                // 拒绝回执没有公布当前版本号，按回执所选行重新核对正式原件读权。
                var profile = preview.SupplementSnapshot.ProfileSnapshot ?? throw Missing();
                var selected = receipt.Rows.Select(row => row.RowKey).ToHashSet(StringComparer.Ordinal);
                await RequirePreviewRowHeads(access, preview.Rows.Where(row => selected.Contains(row.RowKey)), profile, ct);
            }
        }
        foreach (var source in receipt.Rows.Select(row => row.Version).OfType<SheetPriceVersionRefV1>())
        {
            var version = await store.ReadVersion(source.PriceId, long.Parse(source.VersionNo, System.Globalization.CultureInfo.InvariantCulture), ct);
            if (version is null || version.ContentDigest != source.ContentDigest) throw Missing();
            await originals.RequireVersion(access, version.Version, ct);
        }
        if (receipt.Control is { } control)
            await originals.RequireVersions(access, await store.Versions([control.PriceId], ct), ct);
        if (comparison is not null && !MainOwnerOperationJournalV1.Matches(original, comparison(receipt.Scope)))
            throw Error("KEY_REUSED_WITH_DIFFERENT_INTENT", 409);
        return receipt;
    }

    private async Task RequirePreviewScope(OperationsAccessV1 access, SheetPricePreviewReadV1 preview, CancellationToken ct)
    {
        access.RequirePriceRead();
        if (preview.Scope.TenantId != db.CurrentTenantId) throw Missing();
        await partners.ObservePriceBaseAsync(access, preview.Scope.LegalEntityKey, preview.Scope.BaseCd, ct);
        foreach (var customer in preview.Rows.Select(row => row.CustomerReference).OfType<BusinessPartnerIdentityRefV1>().Distinct())
            await partners.RequirePriceOriginalCustomerAsync(access, preview.Scope.LegalEntityKey, preview.Scope.BaseCd, customer, ct);
        if (preview.SupplementSnapshot.ProfileSnapshot is { } profile)
        {
            await originals.RequireProfile(access, profile, preview.SupplementSnapshot.DependencyHeadVector, ct);
            // 已保存的预检可只留身份状态或控制修订，没有准确版本号。
            var stateOnly = preview.Rows.Where(row => row.ExpectedPublishedHead is null &&
                (row.ExpectedControlRevision is not null || row.Issues.Any(issue => issue.Path == "expectedPriceHead" &&
                    issue.Code is "PRICE_HEAD_UNPROVEN" or "PRICE_IDENTITY_RETIRED" or "CONFLICT")));
            await RequirePreviewRowHeads(access, stateOnly, profile, ct);
        }
        foreach (var expected in preview.Rows.Select(row => row.ExpectedPublishedHead?.Source).OfType<SheetPriceVersionRefV1>().Distinct())
        {
            var version = await store.ReadVersion(expected.PriceId, long.Parse(expected.VersionNo, CultureInfo.InvariantCulture), ct);
            if (version is null || version.ContentDigest != expected.ContentDigest) throw Missing();
            await originals.RequireVersion(access, version.Version, ct);
        }
        if (preview.File is { } file) await originals.RequireFile(access, file, ct);
    }

    private Task RequirePreviewRowHeads(OperationsAccessV1 access, IEnumerable<SheetPricePreviewRowV1> rows,
        SheetPriceProfileSnapshotV1 profile, CancellationToken ct)
    {
        var digests = rows.Select(row => KeyDigest(SheetPriceIdentityKeyV1.Of(row, profile)))
            .Distinct(StringComparer.Ordinal).ToArray();
        return digests.Length == 0 ? Task.CompletedTask : ReadAuthorizedHeads(access, digests, ct);
    }

    private async Task<T> ReadVisible<T>(Func<OperationsAccessV1, CancellationToken, Task<T>> body, CancellationToken ct,
        bool fullDraft = false)
    {
        try
        {
            return await owner.ExecuteAsync(Resource, "query", false, (access, token) =>
            {
                access.RequirePriceRead();
                return body(access, token);
            }, ct, readOnlyAuthorityFence: true);
        }
        catch (OrderPriceCorrectionException error) when (HideOwnerFailure(error, fullDraft)) { throw Missing(); }
    }

    private static string Correlation => Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("D");

    private async Task RequireReadScope(OperationsAccessV1 access, CancellationToken ct)
    {
        access.RequirePriceRead();
        await partners.RequirePriceReadScopeAsync(access, ct);
    }
}
