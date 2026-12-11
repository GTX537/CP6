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
    internal async Task<PoTaxSource[]> PoGroupTaxes(DbTransaction transaction,RfqClaimManifest handoff,CancellationToken ct)
    {
        BpUseScopeGate.RequireTransaction(db,transaction,serializable:true);
        var access=await AccessNow(ct);
        var selection=await Readable(access,handoff.SelectionId,"SELECTION",ct);
        var site=access.Site(selection.Site);
        var result=new List<PoTaxSource>();
        foreach(var row in handoff.Manifest.Rows)
        {
            var termsRef=row.Source.Terms.TermsEvidenceRef!;
            var terms=Parse<RfqAdapterTerms>((await Source(access,site,termsRef.Owner,termsRef.Id,termsRef.Version,ct)).Body);
            if(terms.TaxVersion is not {} reference)
            {
                Require(row.Source.Terms.Tax.Mode=="EXEMPT_WITH_BASIS" && row.Source.Terms.Tax.PolicyRef!=null,"PO_TAX_USE_REQUIRED");
                continue;
            }
            var source=await Source(access,site,reference.Owner,reference.Id,reference.Version,ct);
            Require(source.Provider=="TAX" && row.Source.Terms.Tax.PolicyRef==reference,"PO_TAX_USE_REQUIRED");
            result.Add(new(row.ManifestRowId,reference,Parse<RfqTaxMapping>(source.Body)));
        }
        await FinalPoAuthority(access,ct);
        return result.ToArray();
    }

    internal async Task<PoRate[]> PoGroupRates(DbTransaction transaction, RfqClaimManifest handoff, CancellationToken ct)
    {
        BpUseScopeGate.RequireTransaction(db, transaction, serializable: true);
        var access = await AccessNow(ct);
        var selection = await Readable(access,handoff.SelectionId,"SELECTION",ct);
        var site = access.Site(selection.Site);
        var refs = new HashSet<Guid>();
        foreach (var original in handoff.Manifest.Rows.Select(r=>r.Source.Terms.TermsEvidenceRef!).Distinct())
        {
            var terms = Parse<RfqAdapterTerms>((await Source(access,site,original.Owner,original.Id,original.Version,ct)).Body);
            if (terms.FxSelectionId is {} chosen) refs.Add(chosen);
        }
        var documents = await db.Database.SqlQuery<Guid>($"""
            SELECT r.id AS "Value" FROM cp6_rfq_v1.links l JOIN cp6_rfq_v1.records r
              ON r.tenant_id=l.tenant_id AND r.id=l.source_id
            WHERE l.tenant_id={Tenant} AND l.record_id={selection.Id} AND r.kind='FX_REFERENCE'
            """).ToArrayAsync(ct);
        var rates = new List<PoRate>();
        foreach (var id in documents)
        {
            var rate = Data<RfqFxBody>(await Readable(access,id,"FX_REFERENCE",ct));
            if (refs.Remove(rate.SelectionId))
            {
                var source=await Source(access,site,rate.SourceRef.Owner,rate.SourceRef.Id,rate.SourceRef.Version,ct);
                rates.Add(new(rate.SelectionId,rate.SourceRef,DecimalText(rate.Rate,28,12),Parse<RfqFxMapping>(source.Body)));
            }
        }
        Require(refs.Count==0,"RFQ_FX_SELECTION_REQUIRED");
        await FinalPoAuthority(access,ct);
        return rates.OrderBy(r=>r.SelectionId).ToArray();
    }

    // 历史订单引用原采购组。查回订单时沿用采购组详情的完整读门，不重新要求创建资格。
    internal async Task<(RfqSite Site, Func<CancellationToken, Task> FinalAuthority)> ReadPoGroup(
        DbTransaction transaction, Guid group, CancellationToken ct)
    {
        BpUseScopeGate.RequireTransaction(db, transaction, serializable: true);
        var access = await AccessNow(ct);
        var doc = await Readable(access, group, "GROUP_CLAIM", ct);
        return (access.Site(doc.Site), token => FinalPoAuthority(access, token));
    }

    internal async Task<(RfqSite Site, Func<CancellationToken, Task> FinalAuthority)> ReadPoGroupForDiscoveryAsync(
        DbTransaction transaction, Guid group, PurchaseReceiptDiscoveryDisclosureV1 discovery, CancellationToken ct)
    {
        BpUseScopeGate.RequireTransaction(db, transaction);
        if (transaction.IsolationLevel != System.Data.IsolationLevel.ReadCommitted) throw BpUseScopeGate.Unproven();
        var access = await AccessNow(ct);
        var doc = await Readable(access, group, "GROUP_CLAIM", ct, new OriginalReads(discovery: discovery));
        return (await Visible(access, doc, ct), token => FinalPoAuthority(access, token));
    }

    private async Task FinalPoAuthority(Access access, CancellationToken ct)
    {
        foreach (var participant in access.Participants.Values)
            await authority.ValidateFinalAuthorityAsync(participant, access.Actor.UserId, ct);
        if (access.Until <= clock.GetUtcNow() || await authority.CurrentSubjectAsync(ct) != access.Actor.UserId)
            throw Missing();
    }

    internal async Task<(RfqSite Site, Func<CancellationToken, Task> FinalAuthority)> ReadPoGroupForAdmissionAsync(
        DbTransaction transaction, Guid group, PurchaseReceiptDisclosureV1 admission, CancellationToken ct)
    {
        BpUseScopeGate.RequireTransaction(db, transaction);
        if (transaction.IsolationLevel != System.Data.IsolationLevel.ReadCommitted) throw BpUseScopeGate.Unproven();
        await new GoodsReceiptStoreV1(db).Hold($"rfq/group/{group:D}", () => throw BpUseScopeGate.LockUnproven(), ct);
        var access = await AccessNow(ct);
        var doc = await Readable(access, group, "GROUP_CLAIM", ct, new OriginalReads(admission));
        return (access.Site(doc.Site), token => FinalPoAuthority(access, token));
    }

    internal async Task<RfqClaimManifest> ReadOriginalPoRequest(DbTransaction transaction,Guid group,CancellationToken ct)
    {
        BpUseScopeGate.RequireTransaction(db,transaction,serializable:true);
        var access=await AccessNow(ct);
        if(!access.Can("conversion.read")) throw Missing();
        var doc=await Readable(access,group,"GROUP_CLAIM",ct);
        var saved=Data<RfqProtectedBody>(doc);
        var basis=await Readable(access,saved.BasisId,"BASIS",ct);
        var (frozen,_)=await Frozen(basis,ct);
        var entry=frozen.Groups.Single(g=>g.GroupId==group);
        var selection=await Readable(access,frozen.DecisionId,"SELECTION",ct);
        var expected=Handoff(access.Site(doc.Site),selection,basis,entry);
        var bytes=await db.Database.SqlQuery<byte[]>($"""
            SELECT payload AS "Value" FROM cp6_rfq_v1.po_requests WHERE tenant_id={Tenant} AND group_key={group}
            """).SingleOrDefaultAsync(ct) ?? throw Missing();
        Require(saved.ManifestHash==entry.ManifestHash && Canonical(expected).SequenceEqual(bytes),"RFQ_HISTORY_UNPROVEN",503);
        await FinalPoAuthority(access,ct);
        return expected;
    }

    internal async Task<(DateTimeOffset Until,Func<CancellationToken,Task> Final)> CheckPoRelease(DbTransaction transaction,Guid group,Guid po,CancellationToken ct)
    {
        BpUseScopeGate.RequireTransaction(db,transaction,serializable:true);
        var a=await AccessNow(ct);
        var doc=await Readable(a,group,"GROUP_CLAIM",ct);
        var site=a.Site(doc.Site);
        var saved=Data<RfqProtectedBody>(doc);
        var basis=await Readable(a,saved.BasisId,"BASIS",ct);
        var (frozen,_)=await Frozen(basis,ct);
        var rows=frozen.Groups.Single(g=>g.GroupId==group).Manifest.Rows;
        foreach(var row in rows)
        {
            var source=row.Source;
            var quote=await Readable(a,source.QuoteVersionId,"QUOTE_VERSION",ct);
            var version=Parse<RfqContent<System.Text.Json.JsonElement>>(quote.Content).Sources.Single(s=>s.Kind=="SUPPLIER" && s.Key==source.Group.SupplierKey);
            var bp=Parse<RfqMapping>((await Source(a,site,version.Kind,version.Key,version.Version,ct)).Body);
            await SupplierCurrent(a,site,bp,ct);
            await VerifyTechnical(a,site,source.TechnicalBasis,ct);
            foreach(var share in source.SourceShares)
            {
                var binding=await CurrentBinding(site,share.ScopeAtomKey!,share.Epoch!,ct);
                Require(binding?.Selection==frozen.DecisionId,"RFQ_BINDING_CONFLICT",409);
                var bound=await db.Database.SqlQuery<bool>($"""
                    SELECT EXISTS(SELECT FROM cp6_po_v1.portions p JOIN cp6_main_owner_v1.pr_shares s USING(tenant_id,grant_id)
                      WHERE p.tenant_id={Tenant} AND p.po_id={po} AND p.grant_id={share.NativeGrant}
                        AND p.grant_version={share.ExpectedVersion} AND s.state='EXECUTED') AS "Value"
                    """).SingleAsync(ct);
                Require(bound,"SOURCE_VERSION_CONFLICT",409);
            }
        }
        return (a.Until,token=>FinalPoAuthority(a,token));
    }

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
            await FinalPoAuthority(a, token);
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
        var current = await CoverageVersion(site.Legal, site.Site, site.Mode, groupKey, reads.CommittedOnly, ct);
        RfqCoverageCut? coverage = null;
        if (current != null)
        {
            var source = await Source(a, site, "SOURCE_COVERAGE", groupKey, current, ct, reads);
            if (source.Provider != "SOURCE_RECEIPT") throw Missing();
            coverage = Parse<RfqCoverageCut>(source.Body);
        }
        reads.Coverage[group] = coverage;
    }

    private Task<string?> CoverageVersion(string legal, string site, string mode, string group, bool committedOnly, CancellationToken ct) =>
        db.Database.SqlQuery<string>(GoodsReceiptStoreV1.AdmissionQuery($"""
            SELECT version AS "Value" FROM cp6_rfq_v1.source_versions WHERE tenant_id={Tenant} AND legal={legal}
              AND site={site} AND evidence_mode={mode} AND kind='SOURCE_COVERAGE' AND source_key={group}
            """, committedOnly, "cp6_pur_gr_v1.committed_tuple(xmin)", "\n ORDER BY generation DESC LIMIT 1")).SingleOrDefaultAsync(ct);

    private static object GroupProjection(RfqSite site, RfqDoc doc, RfqCoverageCut? coverage,JsonElement? executionResult)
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
            execution = executionResult?.GetProperty("outcome").GetString() ?? "PENDING",
            executionTerminal = executionResult.HasValue,
            poLines = executionResult?.GetProperty("poLines").EnumerateArray().ToArray()??[],
            sourceDisposition = coverage == null ? "PENDING" : confirmed ? "CONFIRMED" : "CONFLICT",
            relationState = "PENDING",
            relationRevision = "0",
            cancellation = executionResult?.GetProperty("outcome").GetString()=="CANCELLED_NO_EFFECT"?"CANCELLED_NO_EFFECT":"NONE",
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
