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
    private sealed class OriginalReads(PurchaseReceiptDisclosureV1? admission = null,
        PurchaseReceiptDiscoveryDisclosureV1? discovery = null)
    {
        internal PurchaseReceiptDisclosureV1? Admission { get; } = admission;
        internal PurchaseReceiptDiscoveryDisclosureV1? Discovery { get; } = discovery;
        internal bool CommittedOnly => Admission != null || Discovery != null;
        internal List<Func<CancellationToken, Task>>? Fx => Admission?.Fx ?? Discovery?.Fx;
        internal List<Func<CancellationToken, Task>>? Tax => Admission?.Tax ?? Discovery?.Tax;
        internal Action<Func<CancellationToken, Task>>? BeforeReturn => Admission?.AtCommit ??
            (Discovery == null ? null : Discovery.BeforeReturn.Add);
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
        var source = await db.Database.SqlQuery<SourceRow>(GoodsReceiptStoreV1.AdmissionQuery($"""
            SELECT s.body AS "Body",s.version AS "Version",r.valid_until AS "Until",s.provider AS "Provider" FROM cp6_rfq_v1.source_versions s
            JOIN cp6_rfq_v1.source_readers r USING(tenant_id,legal,site,kind,source_key)
            WHERE s.tenant_id={Tenant} AND s.legal={site.Legal} AND s.site={site.Site} AND s.kind={kind} AND s.source_key={key}
            AND s.evidence_mode={site.Mode} AND r.subject={a.Actor.UserId} AND r.valid_until>clock_timestamp()
            AND ({version}::text IS NULL OR s.version={version})
            """, reads.CommittedOnly, "cp6_pur_gr_v1.committed_tuple(s.xmin) AND cp6_pur_gr_v1.committed_tuple(r.xmin)",
            "\n ORDER BY s.generation DESC LIMIT 1")).SingleOrDefaultAsync(ct) ?? throw Missing();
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
            var transaction = db.Database.CurrentTransaction!.GetDbTransaction();
            var original = new PurchaseReceiptPrGrantV1(observation.PrId, observation.GrantId, observation.PrRevision);
            if (reads.Admission is { } admission && !admission.Locks.PrGrants.Contains(original)) throw BpUseScopeGate.LockUnproven();
            var leaf = reads.Admission != null ? await pr.RfqLeafForAdmissionAsync(transaction, original, ct)
                : reads.Discovery != null ? await pr.RfqLeafForDiscoveryAsync(transaction, original, ct)
                : await pr.RfqLeaf(transaction, original.Pr, original.Grant, original.Revision, false, null, ct);
            a.Pin(leaf.Expires);
            if (leaf.Site != site.Site || leaf.Legal != site.Legal || leaf.Environment != site.Mode ||
                observation.GrantRef.Version != leaf.Share.GrantRef.Version ||
                observation.Responsibility.SourceLineId != leaf.Share.LineId.ToString("D")) throw Missing();
        }
        else if (source.Provider == "TAX")
        {
            var tax = Parse<RfqTaxMapping>(source.Body);
            if (reads.Discovery != null || reads.Tax is not { } taxReads)
                await financial.RequirePurchaseTaxHistory(site.Finance ?? throw Missing(), a.Actor.UserId, tax.Reference, ct);
            else taxReads.Add(t => financial.RequirePurchaseTaxHistory(site.Finance ?? throw Missing(), a.Actor.UserId, tax.Reference, t));
        }
        else if (source.Provider == "FX")
        {
            var mapped = Parse<RfqFxMapping>(source.Body);
            if (reads.Fx is not { } fxReads)
                _ = await fx.ReadRateInConsumer(site.Finance ?? throw Missing(), a.Actor.UserId, mapped.SeriesId, mapped.Version, site.Legal, site.Mode, ct);
            else fxReads.Add(t => fx.ReadRateInConsumerForAdmissionAsync(db, site.Finance ?? throw Missing(), a.Actor.UserId,
                mapped.SeriesId, mapped.Version, site.Legal, site.Mode, reads.BeforeReturn!, t));
        }
        else if (source.Provider is "EVIDENCE" or "TERMS" or "WITHDRAWAL" or "AMOUNT_POLICY" or "TECHNICAL" or "DISCLOSURE")
        {
            foreach (var link in Evidence(Parse<JsonElement>(source.Body)).Distinct())
                await Source(a, site, link.Owner, link.Id, link.Version, ct, reads);
            if (source.Provider == "TERMS" && Parse<RfqAdapterTerms>(source.Body) is { FxSelectionId: Guid selected, FxVersionRef: { } reference })
            {
                var mapped = await Source(a, site, reference.Owner, reference.Id, reference.Version, ct, reads);
                if (mapped.Provider != "FX") throw Missing();
                var exact = Parse<RfqFxMapping>(mapped.Body).Version;
                if (reads.Fx is not { } fxReads) await fx.RequireChosenHistory(site.Finance ?? throw Missing(), a.Actor.UserId, selected, exact, ct);
                else fxReads.Add(t => fx.RequireChosenHistoryForAdmissionAsync(db, site.Finance ?? throw Missing(), a.Actor.UserId,
                    selected, exact, reads.BeforeReturn!, t));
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
            var admission = reads.Admission;
            if (admission != null && !admission.Locks.RfqDocuments.Contains(next)) throw BpUseScopeGate.LockUnproven();
            var doc = await (reads.CommittedOnly ? CommittedDocs() : Docs()).SingleOrDefaultAsync(x => x.Id == next, ct) ?? throw Missing();
            if (next == id && kind != null && doc.Kind != kind) throw Missing();
            var site = await Visible(a, doc, ct);
            if (reads.CommittedOnly && !await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS (SELECT FROM cp6_rfq_v1.site_access WHERE tenant_id={Tenant} AND subject={a.Actor.UserId}
                  AND site={site.Site} AND cp6_pur_gr_v1.committed_tuple(xmin)) AS "Value"
                """).SingleAsync(ct)) throw Missing();
            reads.Documents.Add(doc.Id, doc);
            if (doc.Kind == "GROUP_CLAIM") await ReadCoverage(a, site, doc.Id, reads, ct);
            if (doc.Kind == "FX_REFERENCE")
            {
                var original = Data<RfqFxBody>(doc);
                var beforeReturn = reads.BeforeReturn;
                if (reads.Fx is { } fxReads) fxReads.Add(ConfirmFx);
                else await ConfirmFx(ct);

                async Task ConfirmFx(CancellationToken token)
                {
                    var context = site.Finance ?? throw Missing();
                    var used = beforeReturn == null ? await fx.ReadBoundInConsumer(context, a.Actor.UserId, FxRoute, original.CommandId, token)
                        : await fx.ReadBoundInConsumerForAdmissionAsync(db, context, a.Actor.UserId, FxRoute, original.CommandId,
                            beforeReturn, token);
                    if (used.Result.Id != doc.Id || used.UseRef != original.UseRef || used.Rate != original.Rate) throw Missing();
                }
            }
            if (doc.Kind == "SELECTION")
            {
                if (reads.Discovery is { } discovery) await RequireTaxReceipts(a, doc, site, ct, discovery);
                else if (reads.Tax is { } taxReads) taxReads.Add(t => RequireTaxReceipts(a, doc, site, t));
                else await RequireTaxReceipts(a, doc, site, ct);
            }
            var localSources = Parse<RfqContent<JsonElement>>(doc.Content).Sources;
            if (doc.Kind == "RFQ_REVISION")
            {
                var buyer = Data<RfqDraft>(doc).BuyerKey;
                if (buyer != a.Actor.UserId.ToString("D") && !localSources.Any(s => s.Kind == "BUYER" && s.Key == buyer))
                    await Source(a, site, "BUYER", buyer, null, ct, reads);
            }
            foreach (var source in localSources)
                await Source(a, site, source.Kind, source.Key, source.Version, ct, reads);
            foreach (var state in await States(doc.Id, ct, reads.CommittedOnly))
            {
                foreach (var source in Parse<RfqContent<JsonElement>>(state.Body).Sources)
                    await Source(a, site, source.Kind, source.Key, source.Version, ct, reads);
                if (doc.Kind == "PRICE_DRAFT" && state.State == "PUBLISHED")
                    foreach (var old in Parse<RfqContent<Publication>>(state.Body).Data.Superseded) docs.Enqueue(old);
                if (doc.Kind == "PRICE_DRAFT" && state.State == "STOPPED" && Parse<RfqContent<PriceStop>>(state.Body).Data.Successor is { } successor)
                    docs.Enqueue(successor);
            }
            var links = await LinkedDocuments(doc.Id, reads.CommittedOnly, ct);
            foreach (var sourceId in links) docs.Enqueue(sourceId);
            if (doc.Predecessor is { } predecessor) docs.Enqueue(predecessor);
        }
        return reads.Documents[id];
    }

    private Task<StateRow[]> States(Guid id, CancellationToken ct, bool committedOnly = false) =>
        db.Database.SqlQuery<StateRow>(GoodsReceiptStoreV1.AdmissionQuery($"""
        SELECT state AS "State",body AS "Body" FROM cp6_rfq_v1.states WHERE tenant_id={Tenant} AND record_id={id}
        """, committedOnly, "cp6_pur_gr_v1.committed_tuple(xmin)", "\n ORDER BY position")).ToArrayAsync(ct);

    private Task<Guid[]> LinkedDocuments(Guid id, bool committedOnly, CancellationToken ct) =>
        db.Database.SqlQuery<Guid>(GoodsReceiptStoreV1.AdmissionQuery($"""
        SELECT source_id AS "Value" FROM cp6_rfq_v1.links WHERE tenant_id={Tenant} AND record_id={id}
        """, committedOnly, "cp6_pur_gr_v1.committed_tuple(xmin)")).ToArrayAsync(ct);

    private IQueryable<RfqDoc> CommittedDocs() => db.Database.SqlQuery<RfqDoc>($"""
        SELECT r.id AS "Id",q.id AS "Root",q.number AS "Number",q.creator AS "RootCreator",q.department AS "Department",
          q.site AS "Site",q.legal AS "Legal",q.purpose AS "Purpose",r.kind AS "Kind",r.family AS "Family",
          r.revision AS "Revision",r.predecessor AS "Predecessor",r.creator AS "Creator",coalesce(s.token,e.token,r.token) AS "Token",
          coalesce(e.content,r.content) AS "Content",encode(coalesce(sha256(e.content),r.content_hash),'hex') AS "Hash",
          greatest(r.created_at,e.recorded_at,s.recorded_at) AS "UpdatedAt"
        FROM cp6_rfq_v1.records r JOIN cp6_rfq_v1.rfqs q ON q.tenant_id=r.tenant_id AND q.id=r.rfq_id
        LEFT JOIN LATERAL (SELECT x.content,x.token,x.recorded_at FROM cp6_rfq_v1.edits x
          WHERE x.tenant_id=r.tenant_id AND x.record_id=r.id AND cp6_pur_gr_v1.committed_tuple(x.xmin)
          ORDER BY x.position DESC LIMIT 1) e ON true
        LEFT JOIN LATERAL (SELECT x.token,x.recorded_at FROM cp6_rfq_v1.states x
          WHERE x.tenant_id=r.tenant_id AND x.record_id=r.id AND cp6_pur_gr_v1.committed_tuple(x.xmin)
          ORDER BY x.position DESC LIMIT 1) s ON true
        WHERE r.tenant_id={Tenant} AND cp6_pur_gr_v1.committed_tuple(r.xmin) AND cp6_pur_gr_v1.committed_tuple(q.xmin)
        """);

    internal async Task<PurchaseReceiptOrderLocksV1> HoldPoGroupForAdmissionAsync(Guid order, Guid group, Guid actor, string mode,
        GoodsReceiptStoreV1 locks, CancellationToken ct)
    {
        var (plan, groups) = await LocatePoGroupAsync(order, group, mode, ct);
        await HoldPoReferencesAsync(plan.RfqDocuments, groups, locks, ct);
        if (plan.PrGrants.Count != 0) await pr.HoldRfqLeavesForAdmissionAsync(plan.PrGrants, actor, locks, ct);
        return plan;
    }

    internal async Task HoldPoReferencesAsync(IEnumerable<Guid> documents, IEnumerable<Guid> groups,
        GoodsReceiptStoreV1 locks, CancellationToken ct)
    {
        foreach (var document in documents.Distinct().Order()) await Hold($"resource/{document:D}");
        foreach (var original in groups.Distinct().Order()) await Hold($"group/{original:D}");

        Task Hold(string address) => locks.Hold("rfq/" + address, () => Lock(address, ct), ct);
    }

    internal async Task<(PurchaseReceiptOrderLocksV1 Order, IReadOnlySet<Guid> Groups)> LocatePoGroupAsync(
        Guid order, Guid group, string mode, CancellationToken ct)
    {
        // 当前共同 IAM 根封住追加覆盖和撤权。这里只展开地址，最终披露重新读取完整引用图。
        var documents = new HashSet<Guid>();
        var groups = new HashSet<Guid> { group };
        var grants = new HashSet<PurchaseReceiptPrGrantV1>();
        var visitedSources = new HashSet<(string Legal, string Site, RfqSourceOriginal Original)>();
        var pending = new Queue<Guid>();
        pending.Enqueue(group);
        while (pending.TryDequeue(out var id))
        {
            if (!documents.Add(id)) continue;
            var doc = await CommittedDocs().SingleOrDefaultAsync(d => d.Id == id, ct);
            if (doc == null) continue;
            if (doc.Kind == "GROUP_CLAIM")
            {
                groups.Add(doc.Id);
                var current = await CoverageVersion(doc.Legal, doc.Site, mode, doc.Id.ToString("D"), true, ct);
                if (current != null) await CollectSource(doc.Legal, doc.Site, new("SOURCE_COVERAGE", doc.Id.ToString("D"), current));
            }
            var localSources = Parse<RfqContent<JsonElement>>(doc.Content).Sources;
            if (doc.Kind == "RFQ_REVISION")
            {
                var buyer = Data<RfqDraft>(doc).BuyerKey;
                if (!localSources.Any(s => s.Kind == "BUYER" && s.Key == buyer))
                {
                    var version = await db.Database.SqlQuery<string>($"""
                        SELECT version AS "Value" FROM cp6_rfq_v1.source_versions WHERE tenant_id={Tenant}
                          AND legal={doc.Legal} AND site={doc.Site} AND evidence_mode={mode} AND kind='BUYER' AND source_key={buyer}
                          AND cp6_pur_gr_v1.committed_tuple(xmin) ORDER BY generation DESC LIMIT 1
                        """).SingleOrDefaultAsync(ct);
                    if (version != null) await CollectSource(doc.Legal, doc.Site, new("BUYER", buyer, version));
                }
            }
            foreach (var source in localSources)
                await CollectSource(doc.Legal, doc.Site, source);
            foreach (var state in await States(doc.Id, ct, true))
            {
                foreach (var source in Parse<RfqContent<JsonElement>>(state.Body).Sources)
                    await CollectSource(doc.Legal, doc.Site, source);
                if (doc.Kind == "PRICE_DRAFT" && state.State == "PUBLISHED")
                    foreach (var old in Parse<RfqContent<Publication>>(state.Body).Data.Superseded) pending.Enqueue(old);
                if (doc.Kind == "PRICE_DRAFT" && state.State == "STOPPED" && Parse<RfqContent<PriceStop>>(state.Body).Data.Successor is { } successor)
                    pending.Enqueue(successor);
            }
            foreach (var linked in await LinkedDocuments(doc.Id, true, ct)) pending.Enqueue(linked);
            if (doc.Predecessor is { } predecessor) pending.Enqueue(predecessor);
        }

        return (new(order, documents, grants), groups);

        async Task CollectSource(string originalLegal, string originalSite, RfqSourceOriginal reference)
        {
            if (!visitedSources.Add((originalLegal, originalSite, reference))) return;
            var row = await db.Database.SqlQuery<SourceRow>($"""
                SELECT body AS "Body",version AS "Version",'infinity'::timestamptz AS "Until",provider AS "Provider"
                FROM cp6_rfq_v1.source_versions WHERE tenant_id={Tenant} AND legal={originalLegal} AND site={originalSite}
                  AND evidence_mode={mode} AND kind={reference.Kind} AND source_key={reference.Key} AND version={reference.Version}
                  AND cp6_pur_gr_v1.committed_tuple(xmin)
                """).SingleOrDefaultAsync(ct);
            if (row == null) return;
            if (row.Provider == "PR_OBSERVATION")
            {
                var prSource = RfqSourceObservation.Read(row.Body);
                grants.Add(new(prSource.PrId, prSource.GrantId, prSource.PrRevision));
            }
            if (row.Provider == "TERMS" && Parse<RfqAdapterTerms>(row.Body).FxVersionRef is { } fxReference)
                await CollectSource(originalLegal, originalSite, new(fxReference.Owner, fxReference.Id, fxReference.Version));
            foreach (var (document, _) in SourceDocuments(reference.Kind, reference.Key, row)) pending.Enqueue(document);
            IEnumerable<RfqRef> links = row.Provider switch
            {
                "EVIDENCE" or "TERMS" or "WITHDRAWAL" or "AMOUNT_POLICY" or "TECHNICAL" or "DISCLOSURE" => Evidence(Parse<JsonElement>(row.Body)),
                "SOURCE_RECEIPT" => CoverageSources(Parse<RfqCoverageCut>(row.Body)),
                _ => []
            };
            foreach (var link in links.Distinct()) await CollectSource(originalLegal, originalSite, new(link.Owner, link.Id, link.Version));
        }

        static IEnumerable<RfqRef> CoverageSources(RfqCoverageCut coverage) =>
            coverage.Contributions.Select(c => c.DispositionRef).Append(coverage.SourceObservationRef);
    }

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
