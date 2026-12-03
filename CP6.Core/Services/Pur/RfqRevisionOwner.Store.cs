using System.Globalization;
using System.Text;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using static CP6.Core.Services.Pur.RfqCommercialWire;

namespace CP6.Core.Services.Pur;

public sealed partial class RfqRevisionOwner
{
    private sealed record SourceRow(byte[] Body, string Version, DateTimeOffset Until, string Provider);
    private sealed record StateRow(string State, byte[] Body);

    // 单次普通读取的引用图。来源可能反向指向保存它的询价、报价、选择、价格或保护组。
    private sealed class OriginalReads
    {
        internal Dictionary<Guid, RfqDoc> Documents { get; } = [];
        internal Dictionary<(string Legal, string Site, RfqSourceOriginal Source), SourceRow> Sources { get; } = [];
        internal Dictionary<Guid, RfqCoverageCut?> Coverage { get; } = [];
    }

    // 映射本身的读门与普通来源详情相同，且继续进入被引用的主数据 Owner 的普通读取。
    private async Task<SourceRow> Source(Access a, RfqSite site, string kind, string key, string? version, CancellationToken ct,
        OriginalReads? reads = null)
    {
        reads ??= new();
        if (version != null && reads.Sources.TryGetValue((site.Legal, site.Site, new(kind, key, version)), out var saved)) return saved;
        var source = await db.Database.SqlQuery<SourceRow>($"""
            SELECT s.body AS "Body",s.version AS "Version",r.valid_until AS "Until",s.provider AS "Provider" FROM cp6_rfq_v1.source_versions s
            JOIN cp6_rfq_v1.source_readers r USING(tenant_id,legal,site,kind,source_key)
            WHERE s.tenant_id={Tenant} AND s.legal={site.Legal} AND s.site={site.Site} AND s.kind={kind} AND s.source_key={key}
            AND s.evidence_mode={site.Mode} AND r.subject={a.Actor.UserId} AND r.valid_until>clock_timestamp()
            AND ({version}::text IS NULL OR s.version={version}) ORDER BY s.generation DESC LIMIT 1
            """).SingleOrDefaultAsync(ct) ?? throw Missing();
        a.Pin(source.Until);
        if (source.Provider is "TERMS" or "CURRENCY" or "TAX" or "FX" or "SOURCE_RECEIPT" or "WITHDRAWAL" or "AMOUNT_POLICY" or "PO_ADAPTER" or "PRICE_SCOPE" && !a.Fields.Fields["Commercial"].CanRead)
            throw Missing();
        if (!reads.Sources.TryAdd((site.Legal, site.Site, new(kind, key, source.Version)), source)) return source;
        if (kind is "ITEM" or "SUPPLIER" or "CURRENCY" && source.Provider != kind) throw Missing();
        if (source.Provider is "ITEM" or "SUPPLIER" or "CURRENCY")
        {
            var reference = Parse<RfqMapping>(source.Body);
            var exact = long.Parse(reference.Version, NumberStyles.None, CultureInfo.InvariantCulture);
            if (source.Provider == "ITEM")
            {
                var reader = await Participant(a, OperationsOwnerV1.Product, "query", ct);
                var original = await CommercialProductIdentityReader.ReadOwnedAsync(db, reader, reference.Id, exact, ct);
                if (original.Reference.Owner != reference.Owner || original.Digest != reference.Digest || original.ProductCode != key) throw Missing();
            }
            else if (source.Provider == "SUPPLIER")
            {
                var reader = await Participant(a, OperationsOwnerV1.BusinessPartner, OperationsOwnerV1.BusinessPartnerProfileQuery, ct);
                if (reference.Owner != BusinessPartnerWorkspaceV1.DirectoryOwner ||
                    await partners.ReadSupplierReference(reader, site.Legal, reference.Id, exact, reference.Digest, ct) != key) throw Missing();
            }
            else
            {
                var reader = await Participant(a, OperationsOwnerV1.CurrencyPolicy, "query", ct);
                var policy = await CurrencyPolicyOwnerV1.ReadOwnedAsync(db, reader, reference.Id, exact, ct);
                if (policy.Reference.Owner != reference.Owner || policy.Reference.Digest != reference.Digest || policy.Policy.Code != key)
                    throw Missing();
            }
        }
        else if (source.Provider == "PR_OBSERVATION")
        {
            var observation = RfqSourceObservation.Read(source.Body);
            var leaf = await pr.RfqLeaf(db.Database.CurrentTransaction!.GetDbTransaction(), observation.PrId, observation.GrantId,
                observation.PrRevision, false, null, ct);
            a.Pin(leaf.Expires);
            if (leaf.Site != site.Site || leaf.Legal != site.Legal || leaf.Environment != site.Mode ||
                observation.GrantRef.Version != leaf.Share.GrantRef.Version ||
                observation.Responsibility.SourceLineId != leaf.Share.LineId.ToString("D")) throw Missing();
        }
        else if (source.Provider == "TAX")
        {
            var tax = Parse<RfqTaxMapping>(source.Body);
            await financial.RequirePurchaseTaxHistory(site.Finance ?? throw Missing(), a.Actor.UserId, tax.Reference, ct);
        }
        else if (source.Provider == "FX")
        {
            var mapped = Parse<RfqFxMapping>(source.Body);
            _ = await fx.ReadRateInConsumer(site.Finance ?? throw Missing(), a.Actor.UserId, mapped.SeriesId, mapped.Version, site.Legal, site.Mode, ct);
        }
        else if (source.Provider is "EVIDENCE" or "TERMS" or "WITHDRAWAL" or "AMOUNT_POLICY" or "TECHNICAL" or "DISCLOSURE")
        {
            foreach (var link in Evidence(Parse<JsonElement>(source.Body)).Distinct())
                await Source(a, site, link.Owner, link.Id, link.Version, ct, reads);
            if (source.Provider == "TERMS" && Parse<RfqAdapterTerms>(source.Body) is { FxSelectionId: Guid selected, FxVersionRef: { } reference })
            {
                var mapped = await Source(a, site, reference.Owner, reference.Id, reference.Version, ct, reads);
                if (mapped.Provider != "FX") throw Missing();
                await fx.RequireChosenHistory(site.Finance ?? throw Missing(), a.Actor.UserId, selected, Parse<RfqFxMapping>(mapped.Body).Version, ct);
            }
        }
        else if (source.Provider == "SOURCE_RECEIPT")
        {
            var cut = Parse<RfqCoverageCut>(source.Body);
            foreach (var link in cut.Contributions.Select(c => c.DispositionRef).Append(cut.SourceObservationRef).Distinct())
                await Source(a, site, link.Owner, link.Id, link.Version, ct, reads);
        }
        foreach (var (document, documentKind) in SourceDocuments(kind, key, source))
        {
            var linked = await Readable(a, document, documentKind, ct, reads);
            if (linked.Site != site.Site || linked.Legal != site.Legal) throw Missing();
        }
        return source;
    }

    private static IEnumerable<(Guid Id, string Kind)> SourceDocuments(string kind, string key, SourceRow source)
    {
        if (source.Provider == "SOURCE_RECEIPT") yield return (Id(key), "GROUP_CLAIM");
        if (source.Provider == "WITHDRAWAL") yield return (Parse<RfqWithdrawalProof>(source.Body).QuoteVersionId, "QUOTE_VERSION");
        if (source.Provider == "PRICE_SCOPE")
            foreach (var price in Parse<RfqPriceScope>(source.Body).PriceVersionIds) yield return (price, "PRICE_DRAFT");
        if (kind == "APPROVAL")
        {
            var proof = Parse<RfqDecisionProof>(source.Body);
            yield return (proof.Subject, proof.Purpose switch
            {
                "RFQ_ISSUE" => "RFQ_REVISION", "DECISION" => "SELECTION", "PRICE_PUBLISH" => "PRICE_DRAFT", _ => throw Missing()
            });
        }
    }

    private async Task<RfqDoc> Readable(Access a, Guid id, string? kind, CancellationToken ct, OriginalReads? reads = null)
    {
        reads ??= new();
        if (reads.Documents.TryGetValue(id, out var checkedDoc))
        {
            if (kind != null && checkedDoc.Kind != kind) throw Missing();
            return checkedDoc;
        }
        var docs = new Queue<Guid>();
        docs.Enqueue(id);
        while (docs.TryDequeue(out var next))
        {
            if (reads.Documents.ContainsKey(next)) continue;
            var doc = await Docs().SingleOrDefaultAsync(x => x.Id == next, ct) ?? throw Missing();
            if (next == id && kind != null && doc.Kind != kind) throw Missing();
            var site = await Visible(a, doc, ct);
            reads.Documents.Add(doc.Id, doc);
            if (doc.Kind == "GROUP_CLAIM") await ReadCoverage(a, site, doc.Id, reads, ct);
            if (doc.Kind == "FX_REFERENCE")
            {
                var original = Data<RfqFxBody>(doc);
                var used = await fx.ReadBoundInConsumer(site.Finance ?? throw Missing(), a.Actor.UserId, FxRoute, original.CommandId, ct);
                if (used.Result.Id != doc.Id || used.UseRef != original.UseRef || used.Rate != original.Rate) throw Missing();
            }
            if (doc.Kind == "SELECTION") await RequireTaxReceipts(a, doc, site, ct);
            var localSources = Parse<RfqContent<JsonElement>>(doc.Content).Sources;
            if (doc.Kind == "RFQ_REVISION")
            {
                var buyer = Data<RfqDraft>(doc).BuyerKey;
                if (buyer != a.Actor.UserId.ToString("D") && !localSources.Any(s => s.Kind == "BUYER" && s.Key == buyer))
                    await Source(a, site, "BUYER", buyer, null, ct, reads);
            }
            foreach (var source in localSources)
                await Source(a, site, source.Kind, source.Key, source.Version, ct, reads);
            foreach (var state in await States(doc.Id, ct))
            {
                foreach (var source in Parse<RfqContent<JsonElement>>(state.Body).Sources)
                    await Source(a, site, source.Kind, source.Key, source.Version, ct, reads);
                if (doc.Kind == "PRICE_DRAFT" && state.State == "PUBLISHED")
                    foreach (var old in Parse<RfqContent<Publication>>(state.Body).Data.Superseded) docs.Enqueue(old);
                if (doc.Kind == "PRICE_DRAFT" && state.State == "STOPPED" && Parse<RfqContent<PriceStop>>(state.Body).Data.Successor is { } successor)
                    docs.Enqueue(successor);
            }
            var links = await db.Database.SqlQuery<Guid>($"""
                SELECT source_id AS "Value" FROM cp6_rfq_v1.links WHERE tenant_id={Tenant} AND record_id={doc.Id}
                """).ToArrayAsync(ct);
            foreach (var sourceId in links) docs.Enqueue(sourceId);
            if (doc.Predecessor is { } predecessor) docs.Enqueue(predecessor);
        }
        return reads.Documents[id];
    }

    private Task<StateRow[]> States(Guid id, CancellationToken ct) => db.Database.SqlQuery<StateRow>($"""
        SELECT state AS "State",body AS "Body" FROM cp6_rfq_v1.states WHERE tenant_id={Tenant} AND record_id={id} ORDER BY position
        """).ToArrayAsync(ct);

    private async Task<RfqDoc> SaveState(RfqDoc doc, string state, RfqSourceOriginal[] sources, object body, CancellationToken ct)
    {
        var prior = await States(doc.Id, ct);
        Require(prior.All(p => p.State != state), "RFQ_STATE_CONFLICT", 409);
        var token = Token();
        var bytes = CanonicalContent(body, sources);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_rfq_v1.states(tenant_id,record_id,state,token,position,body)
            VALUES({Tenant},{doc.Id},{state},{token},{prior.Length + 1},{bytes})
            """, ct);
        return doc with { Token = token };
    }

    private async Task RequireState(RfqDoc doc, string state, CancellationToken ct) =>
        Require((await States(doc.Id, ct)).Any(x => x.State == state), "RFQ_STATE_CONFLICT", 409);

    private async Task<RfqDoc> Save<T>(Access a, Guid root, string kind, Guid family, RfqDoc? prior, T data,
        IEnumerable<RfqSourceOriginal> sources, byte[] raw, IEnumerable<Guid> links, CancellationToken ct, Guid? resultId = null)
    {
        var id = resultId ?? Guid.NewGuid();
        var next = prior?.Revision + 1 ?? 1;
        if (prior != null)
            Require(prior.Kind == kind && prior.Root == root && prior.Family == family &&
                !await Docs().AnyAsync(x => x.Predecessor == prior.Id, ct), "RFQ_VERSION_CONFLICT", 409);
        var token = Token();
        var content = CanonicalContent(data, sources);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_rfq_v1.records(tenant_id,id,rfq_id,kind,family,revision,predecessor,token,creator,raw_body,content)
              VALUES({Tenant},{id},{root},{kind},{family},{next},{prior?.Id},{token},{a.Actor.UserId},{raw},{content})
            """, ct);
        foreach (var source in links.Distinct().Order())
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_rfq_v1.links(tenant_id,rfq_id,record_id,source_id) VALUES({Tenant},{root},{id},{source})
                """, ct);
        return await Docs().SingleAsync(x => x.Id == id, ct);
    }

    internal Task<object> Detail(Guid id, string kind, CancellationToken ct) => Run<object>(false, async (a, t) =>
    {
        var doc = await Readable(a, id, kind, t);
        var states = await States(id, t);
        return new
        {
            id,
            rfqId = doc.Root,
            rfqNo = doc.Number,
            siteKey = doc.Site,
            kind = doc.Kind,
            familyId = doc.Family,
            businessVersion = doc.Revision.ToString(CultureInfo.InvariantCulture),
            predecessorId = doc.Predecessor,
            version = Convert.ToBase64String(doc.Token),
            contentHash = doc.Hash,
            data = Data<JsonElement>(doc),
            states = states.Select(s => new { state = s.State, data = Parse<RfqContent<JsonElement>>(s.Body).Data })
        };
    }, ct);

    internal Task<object> SourceDetail(string site, string kind, string key, string version, CancellationToken ct) =>
        Run<object>(false, async (a, t) =>
        {
            var source = await Source(a, a.Site(site), kind, key, version, t);
            return new { kind, key, version, data = Parse<JsonElement>(source.Body) };
        }, ct);

    internal Task<object> Group(Guid group, CancellationToken ct) => Run<object>(false, async (a, t) =>
    {
        if (!a.Can("conversion.read")) throw Missing();
        var claim = await db.Database.SqlQuery<Guid?>($"""
            SELECT claim_record AS "Value" FROM cp6_rfq_v1.claim_bindings WHERE tenant_id={Tenant} AND group_key={group}
            """).SingleOrDefaultAsync(t);
        if (claim is Guid id)
        {
            var reads = new OriginalReads();
            var doc = await Readable(a, id, "GROUP_CLAIM", t, reads);
            var execution=purchaseOrder==null?null:await purchaseOrder().ReadRfqExecution(db.Database.CurrentTransaction!.GetDbTransaction(),
                group,Data<RfqProtectedBody>(doc).ManifestHash,t);
            return GroupProjection(a.Site(doc.Site), doc, reads.Coverage[id],execution);
        }
        var basis = await db.Database.SqlQuery<Guid?>($"""
            SELECT basis_id AS "Value" FROM cp6_rfq_v1.basis_groups WHERE tenant_id={Tenant} AND group_key={group}
            ORDER BY basis_id LIMIT 1
            """).SingleOrDefaultAsync(t) ?? throw Missing();
        var docBasis=await Readable(a,basis,"BASIS",t);
        var frozen = await Frozen(docBasis,t);
        var manifest = frozen.Body.Groups.Single(x => x.GroupId == group);
        return new {groupId=group,canonicalGroupKey=group,manifest.ManifestHash,manifest.Version,state="NOT_SUBMITTED",
            preparation="NOT_STARTED",execution="NOT_STARTED",executionTerminal=false,poLines=Array.Empty<object>(),sourceDisposition="NOT_STARTED",
            relationState="PENDING",relationRevision="0",cancellation="NONE",sources=Array.Empty<object>(),unreconciledEffectIds=Array.Empty<string>(),
            currentRestrictions=Array.Empty<string>(),evidenceRefs=new[]{manifest.Manifest.Compatibility.AdapterContractRef},
            evidenceMode=a.Site(docBasis.Site).Mode=="SIMULATED"?"DEMO":"REAL",data=manifest};
    }, ct);

    internal Task<object> Records(CancellationToken ct) => Run<object>(false, async (a, t) =>
    {
        var sites = a.Sites.Select(s => s.Site).ToArray();
        var docs = await Docs().Where(x => sites.Contains(x.Site) && x.Kind != "FX_REFERENCE").OrderBy(x => x.Number).ThenBy(x => x.Kind)
            .ThenByDescending(x => x.Revision).ThenBy(x => x.Id).ToArrayAsync(t);
        var items = new List<object>();
        foreach (var doc in docs)
        {
            try { await Readable(a, doc.Id, doc.Kind, t); }
            catch (OrderPriceCorrectionException e) when (e.Status is 403 or 404) { continue; }
            items.Add(new
            {
                id = doc.Id,
                rfqId = doc.Root,
                rfqNo = doc.Number,
                kind = doc.Kind,
                siteKey = doc.Site,
                businessVersion = doc.Revision.ToString(CultureInfo.InvariantCulture),
                version = Convert.ToBase64String(doc.Token),
                contentHash = doc.Hash
            });
        }
        return new { items };
    }, ct);
}
