using System.Globalization;
using static CP6.Core.Services.Erp.SheetPricePublicationStoreV1;

namespace CP6.Core.Services.Erp;

internal sealed record SheetPricePublishedHeadsV1(Identity Identity, VersionRow[] Versions, ControlRow[] Controls)
{
    internal ControlRow? LatestControl => Controls.MaxBy(x => x.Revision);
    internal long LastVersion => Versions.Select(x => x.Number).DefaultIfEmpty().Max();
    internal static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);
    internal static string KeyDigest(SheetPriceIdentityKeyV1 key) => SheetPricePreflightV1.Hash("ERPPRICE_IDENTITY", key);

    internal static async Task<Dictionary<string, SheetPricePublishedHeadsV1>> Read(SheetPricePublicationStoreV1 store,
        Identity[] identities, CancellationToken ct)
    {
        if (identities.Length == 0) return [];
        var ids = identities.Select(x => x.Id).ToArray();
        var versions = (await store.Versions(ids, ct)).ToLookup(x => x.PriceId);
        var controls = (await store.Controls(ids, ct)).ToLookup(x => x.PriceId);
        return identities.ToDictionary(x => x.KeyDigest, x => new SheetPricePublishedHeadsV1(x,
            versions[x.Id].ToArray(), controls[x.Id].ToArray()), StringComparer.Ordinal);
    }

    internal (string State, VersionRow? Version) Effective(DateOnly day)
    {
        if (LatestControl?.State == "RETIRED") return ("RETIRED", null);
        var eligible = Versions.Where(x => x.Day <= day && x.From <= day && (x.Until is null || day <= x.Until)).ToArray();
        if (eligible.Length == 0) return ("NOT_FOUND", null);
        // 以最新候选日定位日期控制，并在全部有效窗口中核对其唯一指向。
        return ResolveOn(eligible.Max(x => x.Day), eligible);
    }

    internal (string State, VersionRow? Version) HeadForPublication(DateOnly day)
    {
        var effective = Effective(day);
        return effective.State is "CONFLICT" or "RETIRED" ? effective : HeadOn(day);
    }

    internal (string State, VersionRow? Version) HeadOn(DateOnly day) => ResolveOn(day, Versions.Where(x => x.Day == day).ToArray());

    private (string State, VersionRow? Version) ResolveOn(DateOnly day, VersionRow[] candidates)
    {
        if (candidates.Length == 0) return ("NOT_FOUND", null);
        if (LatestControl is null) return ("CONFLICT", null);
        var selection = Controls.Where(x => x.Day == day).MaxBy(x => x.Revision);
        if (selection is null) return candidates.Length == 1 ? ("ACTIVE", candidates[0]) : ("CONFLICT", null);
        var chosen = candidates.SingleOrDefault(x => x.Number == selection.Selected);
        return chosen is null ? ("CONFLICT", null) : ("ACTIVE", chosen);
    }
}
