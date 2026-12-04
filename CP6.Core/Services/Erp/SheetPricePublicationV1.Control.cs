using static CP6.Core.Services.Erp.SheetPricePreflightV1;
using static CP6.Core.Services.Erp.SheetPriceProfileCatalogV1;
using static CP6.Core.Services.Erp.SheetPricePublicationStoreV1;
using static CP6.Core.Services.Erp.SheetPricePublishedHeadsV1;

namespace CP6.Core.Services.Erp;

public sealed partial class SheetPricePublicationV1
{
    public Task<SheetPriceReceiptV1> ControlAsync(Guid priceId, Guid key, string? ifMatch, SheetPriceControlRequestV1 request,
        CancellationToken ct)
    {
        if (priceId == Guid.Empty || key == Guid.Empty || request is null || !Revision(request.ExpectedControlRevision) ||
            ifMatch != '"' + request.ExpectedControlRevision + '"' || request.Action is not ("RETIRE" or "RESTORE") ||
            !Reason(request.Reason) || request.PolicyRef is not { } policy || !Code(policy.ProfileId, 128) ||
            !Revision(policy.Revision) || !Digest(policy.Digest)) throw Error("PRICE_CONTROL_INPUT_INVALID", 400);

        return Write(async (access, token) =>
        {
            await RequireReadScope(access, token);
            await store.Lock("command", [key.ToString("D")], token);
            byte[] Intent(SheetPriceScopeV1 scope) => Encode(new { action = "P07", actor = access.ActorId, scope, priceId, ifMatch, request,
                intentDigest = Hash("ERPPRICE_CONTROL_INTENT", new { actor = access.ActorId, scope, priceId, ifMatch, request }) });
            var original = await journal.Read(JournalOwner, key, token);
            if (original is not null) return await Replay(access, key, original, Intent, token);

            var identity = await store.FindIdentity(priceId, token) ?? throw Missing();
            await store.Lock("identity", [identity.KeyDigest], token);
            var data = (await Read(store, [identity], token))[identity.KeyDigest];
            if (data.LatestControl is not { } head || data.Versions.Length == 0) throw Missing();
            var selected = data.Versions.Select(version => version.Day).Distinct().Order()
                .Select(day => data.HeadOn(day).Version).ToArray();
            foreach (var version in data.Versions) await RequireVersion(access, version.Version, token);
            if (selected.Any(version => version is null)) throw Error("PRICE_AMBIGUOUS", 409);
            var edit = await access.ActionAsync(Resource, "control", token);
            edit.RequirePriceWrite();
            if (Number(head.Revision) != request.ExpectedControlRevision) throw Error("PRICE_CONTROL_STALE", 409);
            var recent = selected[^1]!.Version;
            if (recent.Profile.ProfileRef != policy) throw Error("PRICE_CONTROL_POLICY_STALE", 409);
            var validTransition = request.Action == "RETIRE" ? head.State == "ACTIVE" : head.State == "RETIRED";
            if (!validTransition) throw Error("PRICE_CONTROL_STALE", 409);
            await store.RequireWriteCatalog(token);
            if (request.Action == "RESTORE")
            {
                await store.LockLegacy(identity.Key.Composition.Scope.ImportDiv, token);
                foreach (var version in selected)
                    await preflight.RecheckRestore(access, version!.Version, policy, token);
            }

            var revision = checked(head.Revision + 1);
            var state = request.Action == "RETIRE" ? "RETIRED" : "ACTIVE";
            var control = new SheetPriceControlV1(priceId, Number(revision), state, null, null, policy,
                request.Reason, access.ActorId, clock.GetUtcNow());
            await store.AddControl(control, revision, null, data.Versions.Select(version => version.Version.Reference).ToArray(), token);
            var scope = identity.Key.Composition.Scope;
            var result = Receipt(key, null, null, "COMMITTED", null, scope, [], control);
            await Save(access, Intent(scope), result, new { request.Action, request.ExpectedControlRevision, request.Reason }, token);
            return result;
        }, ct);
    }
}
