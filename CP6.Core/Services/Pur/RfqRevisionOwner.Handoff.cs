using System.Data.Common;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using static CP6.Core.Services.Pur.RfqCommercialWire;

namespace CP6.Core.Services.Pur;

internal sealed record RfqClaimManifest(string SchemaVersion, Guid CanonicalGroupKey, string Generation, string ManifestHash,
    Guid SelectionId, Guid BasisId, string EvidenceMode, RfqBasisGroup Manifest, RfqGrantClaim[] Claims);
internal sealed record RfqGrantClaim(RfqRef GrantRef, Guid NativeGrant, Guid ClaimId, Guid PrId, long ExpectedVersion,
    string Quantity, string UomCode);
internal sealed record RfqCoveredGrant(RfqRef GrantRef, string EffectId, string EffectRevision, string Quantity, string UomCode,
    string Bucket, RfqRef DispositionRef);
internal sealed record RfqCoverageCut(Guid CanonicalGroupKey, string ManifestHash, string SourceOwner, string StreamId, string Epoch,
    string StreamVersion, bool CompleteForGroup, RfqRef SourceObservationRef, RfqCoveredGrant[] Contributions);

public sealed partial class RfqRevisionOwner
{
    private async Task CurrentTarget(Access a, RfqSite site, RfqBasisGroup group, CancellationToken ct)
    {
        var reference = group.Compatibility.AdapterContractRef;
        var active = await Source(a, site, reference.Owner, reference.Id, null, ct);
        Require(active.Provider == "PO_ADAPTER" && active.Version == reference.Version, "RFQ_TARGET_UNSUPPORTED");
        CheckTarget(Parse<RfqPoCapabilities>(active.Body), group);
    }

    internal static void CheckTarget(RfqPoCapabilities capabilities, RfqBasisGroup group)
    {
        Require(capabilities.CarriesCommercialHash && capabilities.CarriesDeliveryHash &&
            (group.Charges.Length == 0 || capabilities.CarriesChargeOccurrences) &&
            (capabilities.CarriesForeignCharges || group.Charges.All(c => c.CurrencyCode == null || c.CurrencyCode == group.Compatibility.SettlementCurrency)) &&
            group.Rows.All(row => capabilities.BillingModes.Contains(row.Source.Terms.BillingMode) &&
                (capabilities.AllowsZeroPrice || row.AppliedTiers.All(t => DecimalText(t.UnitPrice, 19, 8) != "0.00000000")) &&
                (capabilities.CarriesPendingAnchor || row.Source.DeliveryResolution != "PENDING_PO_CONFIRMED")), "RFQ_TARGET_UNSUPPORTED");
    }

    private static Guid ClaimKey(Guid group, RfqRef grant) =>
        new(System.Security.Cryptography.SHA256.HashData(Canonical(new { group, grantRef = grant })).AsSpan(0, 16));

    private static RfqClaimManifest Handoff(RfqSite site, RfqDoc selection, RfqDoc basis, RfqFrozenGroup group)
    {
        var claims = group.Manifest.Rows.SelectMany(x => x.Source.SourceShares).OrderBy(x => x.NativeGrant)
            .Select(s => new RfqGrantClaim(s.GrantRef, s.NativeGrant, ClaimKey(group.GroupId, s.GrantRef), s.PrId, s.ExpectedVersion, s.Quantity, s.UomCode)).ToArray();
        return new("PUR-RFQ-PO/1", group.GroupId, "1", group.ManifestHash, selection.Id, basis.Id, site.Mode, group.Manifest, claims);
    }

    // PO Owner 在自己的最终事务中按原组领取。持锁、检查当前来源及采购选择，并在外层提交前再次调用返回的核权函数。
    internal async Task<(RfqClaimManifest Manifest, Func<CancellationToken, Task> FinalAuthority)> EnlistPoBasis(
        DbTransaction transaction, Guid group, string manifestHash, CancellationToken ct)
    {
        BpUseScopeGate.RequireTransaction(db, transaction, serializable: true);
        await AuthenticationCompletionGateV1.AcquireAsync(db, ct);
        var a = await AccessNow(ct);
        if (!a.Can("conversion.read") || !a.Can("conversion.submit")) throw Missing();
        await Lock("group/" + group.ToString("D"), ct);
        var doc = await Readable(a, group, "GROUP_CLAIM", ct);
        var result = Data<RfqProtectedBody>(doc);
        Require(result.ManifestHash == manifestHash && result.GroupId == group, "RFQ_VERSION_CONFLICT", 409);
        var basis = await Readable(a, result.BasisId, "BASIS", ct);
        await RequireState(basis, "RELEASED", ct);
        var (original, _) = await Frozen(basis, ct);
        var entry = original.Groups.Single(x => x.GroupId == group);
        Require(entry.ManifestHash == manifestHash, "RFQ_VERSION_CONFLICT", 409);
        var selection = await Readable(a, original.DecisionId, "SELECTION", ct);
        var site = a.Site(doc.Site);
        await CurrentTarget(a, site, entry.Manifest, ct);
        var rows = entry.Manifest.Rows.Select(x => x.Source).ToArray();
        await CurrentCommercial(a, site, rows, ct);
        RfqCommercialBasis.Freeze(rows, clock.GetUtcNow());
        foreach (var share in rows.SelectMany(x => x.SourceShares))
        {
            var binding = await CurrentBinding(site, share.ScopeAtomKey!, share.Epoch!, ct);
            Require(binding?.Selection == selection.Id, "RFQ_BINDING_CONFLICT", 409);
            a.Pin(await pr.RfqProtected(transaction, share, ClaimKey(group, share.GrantRef), ct));
        }
        var message = await db.Database.SqlQuery<byte[]>($"""
            SELECT payload AS "Value" FROM cp6_rfq_v1.po_requests WHERE tenant_id={Tenant} AND group_key={group}
            """).SingleAsync(ct);
        var handoff = Handoff(site, selection, basis, entry);
        Require(message.AsSpan().SequenceEqual(Canonical(handoff)), "RFQ_HISTORY_UNPROVEN", 503);
        async Task Final(CancellationToken token)
        {
            BpUseScopeGate.RequireTransaction(db, transaction, serializable: true);
            foreach (var access in a.Participants.Values) await authority.ValidateFinalAuthorityAsync(access, a.Actor.UserId, token);
            if (a.Until <= clock.GetUtcNow() || await authority.CurrentSubjectAsync(token) != a.Actor.UserId) throw Missing();
        }
        await Final(ct);
        return (handoff, Final);
    }

    // 此处只翻译已覆盖本组的来源凭据。内部 PR 状态及 PO 回包都不能充当来源数量账的确认。
    internal static bool ConfirmsSource(RfqProtectedBody group, RfqCoverageCut cut)
    {
        if (cut.CanonicalGroupKey != group.GroupId || cut.ManifestHash != group.ManifestHash || !cut.CompleteForGroup ||
            cut.SourceOwner != PrIntakeWire.Owner || string.IsNullOrWhiteSpace(cut.StreamId) || string.IsNullOrWhiteSpace(cut.Epoch) ||
            !long.TryParse(cut.StreamVersion, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var seq) || seq <= 0 ||
            cut.Contributions.Length != group.SourceShares.Length || cut.SourceObservationRef.Owner != cut.SourceOwner) return false;
        var grants = cut.Contributions.ToLookup(c => c.GrantRef);
        foreach (var share in group.SourceShares)
        {
            var found = grants[share.GrantRef].ToArray();
            if (found is not [var item] || item.Bucket != "CONSUMED" || string.IsNullOrWhiteSpace(item.EffectId) ||
                !long.TryParse(item.EffectRevision, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var revision) ||
                revision <= 0 || item.DispositionRef.Owner != cut.SourceOwner || string.IsNullOrWhiteSpace(item.DispositionRef.Id) ||
                string.IsNullOrWhiteSpace(item.DispositionRef.Version) || item.UomCode != share.UomCode ||
                DecimalText(item.Quantity, 19, 6) != DecimalText(share.Quantity, 19, 6)) return false;
        }
        return true;
    }

    private async Task ReadCoverage(Access a, RfqSite site, Guid group, OriginalReads reads, CancellationToken ct)
    {
        var groupKey = group.ToString("D");
        var current = await db.Database.SqlQuery<string>($"""
            SELECT version AS "Value" FROM cp6_rfq_v1.source_versions WHERE tenant_id={Tenant} AND legal={site.Legal}
              AND site={site.Site} AND evidence_mode={site.Mode} AND kind='SOURCE_COVERAGE' AND source_key={groupKey}
              ORDER BY generation DESC LIMIT 1
            """).SingleOrDefaultAsync(ct);
        RfqCoverageCut? coverage = null;
        if (current != null)
        {
            var source = await Source(a, site, "SOURCE_COVERAGE", groupKey, current, ct, reads);
            if (source.Provider != "SOURCE_RECEIPT") throw Missing();
            coverage = Parse<RfqCoverageCut>(source.Body);
        }
        reads.Coverage[group] = coverage;
    }

    private static object GroupProjection(RfqSite site, RfqDoc doc, RfqCoverageCut? coverage)
    {
        var data = Data<RfqProtectedBody>(doc);
        var confirmed = coverage != null && ConfirmsSource(data, coverage);
        return new
        {
            id = doc.Id,
            rfqId = doc.Root,
            rfqNo = doc.Number,
            kind = doc.Kind,
            businessVersion = doc.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture),
            states = new[] { new { state = "PROTECTED", data = new { sourceDisposition = coverage == null ? "PENDING" : confirmed ? "CONFIRMED" : "CONFLICT" } } },
            groupId = data.GroupId,
            canonicalGroupKey = data.GroupId,
            data.ManifestHash,
            version = Convert.ToBase64String(doc.Token),
            state = "CLAIMS_PROTECTED",
            preparation = "PROTECTED",
            execution = "PENDING",
            executionTerminal = false,
            poLines = Array.Empty<object>(),
            sourceDisposition = coverage == null ? "PENDING" : confirmed ? "CONFIRMED" : "CONFLICT",
            relationState = "PENDING",
            relationRevision = "0",
            cancellation = "NONE",
            sources = Array.Empty<object>(),
            unreconciledEffectIds = Array.Empty<string>(),
            currentRestrictions = coverage != null && !confirmed ? new[] { "RFQ_SOURCE_COVERAGE_CONFLICT" } : [],
            evidenceRefs = coverage == null ? Array.Empty<RfqRef>() : [coverage.SourceObservationRef],
            evidenceMode = site.Mode == "SIMULATED" ? "DEMO" : "REAL",
            claimBucket = confirmed ? "CONSUMED" : "POTENTIAL",
            sourceObservationRef = confirmed ? coverage!.SourceObservationRef : null,
            data
        };
    }
}
