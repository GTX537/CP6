using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Pur.RfqCommercialWire;

namespace CP6.Core.Services.Pur;

public sealed partial class PurchaseOrderCommercialOwner
{
    internal sealed record RevokeGroupInput(string ManifestHash, string Generation, RfqRef RequestRef);
    internal sealed record GroupStopAuthority(Guid CanonicalGroupKey, string ManifestHash, string Generation,
        RfqRef[] ShareGrantRefs, string[] CoveredPaths, string ClosedThrough, DateTimeOffset ValidThrough);
    private sealed record GroupStop(string Hash, byte[] RequestRef, byte[] Execution);

    private Task<GroupStop?> FindStop(Guid group, CancellationToken ct) => db.Database.SqlQuery<GroupStop>($"""
        SELECT manifest_hash AS "Hash",request_ref AS "RequestRef",execution AS "Execution"
        FROM cp6_po_v1.group_stops WHERE tenant_id={Tenant} AND group_id={group}
        """).SingleOrDefaultAsync(ct);

    private async Task<JsonElement> ReadStoppedGroup(Access access, Guid group, GroupStop stop, CancellationToken ct)
    {
        var reference=Parse<RfqRef>(stop.RequestRef);
        if(reference.Owner=="PO_DIRECT_REVOKE") return await ReadDirectStop(access,group,stop,ct);
        var site = await ReadGroup(access, group, ct);
        await ReadEvidence(access, site, reference, false, ct);
        return Parse<JsonElement>(stop.Execution);
    }

    private async Task<RfqReply> RevokeGroup(Access access, Guid group, Guid key, byte[] input, RevokeGroupInput request, CancellationToken ct)
    {
        var site = await ReadGroup(access, group, ct);
        await Lock("creation", group, ct);
        var original = await rfq.ReadOriginalPoRequest(Transaction, group, ct);
        Require(request.ManifestHash == original.ManifestHash && request.Generation == original.Generation,
            "PO_CREATION_CONTENT_CONFLICT", 409);
        Require(request.RequestRef.Owner == "RFQ_GROUP_REVOKE" && request.RequestRef.Id == group.ToString("D"), "PO_REVOKE_UNPROVEN");
        var authority = Parse<GroupStopAuthority>((await ReadEvidence(access, site, request.RequestRef, true, ct)).Body);
        var grants = Provenance(original.Claims.Select(claim => claim.GrantRef).ToArray());
        var route = Api + $"groups/{group:D}/create-order";
        Require(grants.Length > 0 && authority.CanonicalGroupKey == group && authority.ManifestHash == original.ManifestHash &&
            authority.Generation == original.Generation && grants.Length == authority.ShareGrantRefs.Length &&
            grants.SequenceEqual(Provenance(authority.ShareGrantRefs)) && authority.CoveredPaths is [var path] && path == route &&
            !string.IsNullOrWhiteSpace(authority.ClosedThrough) && authority.ValidThrough > clock.GetUtcNow(), "PO_REVOKE_UNPROVEN");
        access.Pin(authority.ValidThrough);
        var order = await Headers().SingleOrDefaultAsync(h => h.CreationKey == group, ct);
        JsonElement? fence = null;
        RfqRef? executionEvidenceRef = null;
        if (order != null)
        {
            await ReadOrder(access, order.Id, ct);
            Require(order.Origin == "RFQ" && order.ManifestHash == original.ManifestHash, "PO_CREATION_CONTENT_CONFLICT", 409);
            executionEvidenceRef = new("PUR-PO", order.Id.ToString("D"), "1");
        }
        else if (await FindStop(group, ct) is { } saved)
        {
            fence = (await ReadStoppedGroup(access, group, saved, ct)).GetProperty("fence");
        }
        else
        {
            var reference = new RfqRef("PUR-PO", key.ToString("D"), "1");
            fence = JsonSerializer.SerializeToElement(new
            {
                @ref = reference,
                canonicalGroupKey = group,
                request.ManifestHash,
                request.Generation,
                terminal = "CANCELLED_NO_EFFECT",
                shareGrantRefs = grants,
                coveredPaths = new[] { route },
                authority.ClosedThrough
            }, RfqCommercialWire.Json);
            var evidence = Canonical(new
            {
                groupId = group,
                canonicalGroupKey = group,
                request.ManifestHash,
                request.Generation,
                outcome = "CANCELLED_NO_EFFECT",
                terminal = true,
                completeForManifest = true,
                poLines = Array.Empty<object>(),
                possibleEffects = Array.Empty<object>(),
                fence,
                commercialPayloadHash = Hash(Canonical(original)),
                authorityRef = reference
            });
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_po_v1.group_stops VALUES({Tenant},{group},{request.ManifestHash},{Canonical(request.RequestRef)},{evidence})
                """, ct);
        }
        var bytes = Canonical(new
        {
            canonicalGroupKey = group,
            request.ManifestHash,
            request.Generation,
            outcome = order == null ? "NO_EFFECT" : "TOO_LATE_EXECUTED",
            fence,
            executionEvidenceRef
        });
        await Store(access, key, input, site.SiteKey, group, order?.Id, 200, bytes, [request.RequestRef], null, null, ct);
        return new RfqReply(200, bytes);
    }
}
