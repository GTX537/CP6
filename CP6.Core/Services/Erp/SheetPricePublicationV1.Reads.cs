using System.Diagnostics;
using System.Globalization;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Entity.DTOs;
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
                        foreach (var candidate in candidates)
                            await RequireVersion(access, candidate.Version, token);
                        visible.Add((series.Identity, candidates.Max(x => x.Day), new(series.Identity.Id, state, null)));
                        continue;
                    }
                    if (query.SalesStaffCd is { } staffCode && version.Version.SalesStaffCd != staffCode) continue;
                    var price = await ProjectVersion(access, version, series.LatestControl, token);
                    visible.Add((series.Identity, version.Day, new(series.Identity.Id, state, price)));
                }
                catch (OrderPriceCorrectionException error) when (Hidden(error) || error.Status == 412) { }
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
            catch (OrderPriceCorrectionException error) when (Hidden(error) || error.Status == 412) { continue; }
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
        await RequireVersion(access, version, ct);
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
        }
        foreach (var source in receipt.Rows.Select(row => row.Version).OfType<SheetPriceVersionRefV1>())
        {
            var version = await store.ReadVersion(source.PriceId, long.Parse(source.VersionNo, System.Globalization.CultureInfo.InvariantCulture), ct);
            if (version is null || version.ContentDigest != source.ContentDigest) throw Missing();
            await RequireVersion(access, version.Version, ct);
        }
        if (receipt.Control is { } control)
        {
            var versions = await store.Versions([control.PriceId], ct);
            if (versions.Length == 0) throw Missing();
            foreach (var version in versions)
                await RequireVersion(access, version.Version, ct);
        }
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
            await RequireProfile(access, profile, preview.SupplementSnapshot.DependencyHeadVector, ct);
        foreach (var expected in preview.Rows.Select(row => row.ExpectedPublishedHead?.Source).OfType<SheetPriceVersionRefV1>().Distinct())
        {
            var version = await store.ReadVersion(expected.PriceId, long.Parse(expected.VersionNo, CultureInfo.InvariantCulture), ct);
            if (version is null || version.ContentDigest != expected.ContentDigest) throw Missing();
            await RequireVersion(access, version.Version, ct);
        }
        if (preview.File is { } file) await RequireFile(access, file, ct);
    }

    private async Task RequireVersion(OperationsAccessV1 access, SheetPriceVersionV1 version, CancellationToken ct)
    {
        access.RequirePriceRead();
        var scope = version.FullKey.Scope;
        if (scope.TenantId != db.CurrentTenantId) throw Missing();
        await partners.ObservePriceBaseAsync(access, scope.LegalEntityKey, scope.BaseCd, ct);
        await partners.RequirePriceOriginalCustomerAsync(access, scope.LegalEntityKey, scope.BaseCd, version.Customer, ct);
        await RequireProfile(access, version.Profile, version.SourceMasterRefs, ct);
        if (version.File is { } file) await RequireFile(access, file, ct);
    }

    private async Task RequireFile(OperationsAccessV1 access, SheetPriceFileSourceV1 file, CancellationToken ct)
    {
        var current = await files.ReadOwnedAsync(access, file.Reference.Id, ct);
        if (current.ContentRef != file.Reference || current.FileName != file.FileName) throw Missing();
    }

    private async Task RequireProfile(OperationsAccessV1 access, SheetPriceProfileSnapshotV1 profile,
        SheetPriceSourceV1[] dependencies, CancellationToken ct)
    {
        var currency = await access.SourceAsync(OperationsOwnerV1.CurrencyPolicy, ct);
        var units = await access.SourceAsync(OperationsOwnerV1.UomProfile, ct);
        var products = await access.SourceAsync(OperationsOwnerV1.Product, ct);
        foreach (var reference in new[] { profile.Currency.CurrencySourceRef, profile.Currency.PolicySourceRef }.Distinct())
        {
            var exact = await CurrencyPolicyOwnerV1.ReadOwnedAsync(db, currency, reference.Id, CurrencyPolicyValuesV1.Revision(reference.Version), ct);
            if (exact.Reference != reference) throw Missing();
        }
        var unitRefs = dependencies.Where(source => source.Owner == UomProfileValuesV1.Owner)
            .Select(source => new UomProfileRefV1(source.Owner, Guid.Parse(source.Id), source.Version, source.Digest)).Distinct();
        foreach (var reference in unitRefs)
        {
            var exact = await UomProfileOwnerV1.ReadOwnedAsync(db, units, reference.Id, UomProfileValuesV1.Revision(reference.Version), ct);
            if (exact.Reference != reference) throw Missing();
        }
        foreach (var original in dependencies.Where(source => source.Owner == EngineeringProductValuesV1.BusinessOwner))
        {
            var exact = await CommercialProductIdentityReader.ReadOwnedAsync(db, products, Guid.Parse(original.Id),
                long.Parse(original.Version, System.Globalization.CultureInfo.InvariantCulture), ct);
            if (exact.Reference.Digest != original.Digest) throw Missing();
        }
        foreach (var original in dependencies.Where(source => source.Owner == "Main.Erp.ProductUnit.v1"))
        {
            var exact = await CommercialProductUnitOwnerV1.ReadOwnedAsync(db, products, Guid.Parse(original.Id), UomProfileValuesV1.Revision(original.Version), ct);
            if (exact.Digest != original.Digest) throw Missing();
        }
    }

    private async Task<T> ReadVisible<T>(Func<OperationsAccessV1, CancellationToken, Task<T>> body, CancellationToken ct)
    {
        try
        {
            return await owner.ExecuteAsync(Resource, "query", false, (access, token) =>
            {
                access.RequirePriceRead();
                return body(access, token);
            }, ct, readOnlyAuthorityFence: true);
        }
        catch (OrderPriceCorrectionException error) when (Hidden(error) || error.Status == 412) { throw Missing(); }
    }

    private static string Correlation => Activity.Current?.TraceId.ToString() ?? Guid.NewGuid().ToString("D");

    private async Task RequireReadScope(OperationsAccessV1 access, CancellationToken ct)
    {
        access.RequirePriceRead();
        await partners.RequirePriceReadScopeAsync(access, ct);
    }
}
