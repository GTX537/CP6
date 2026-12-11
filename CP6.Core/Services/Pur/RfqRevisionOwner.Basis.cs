using System.Globalization;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using static CP6.Core.Services.Pur.RfqCommercialWire;

namespace CP6.Core.Services.Pur;

public sealed partial class RfqRevisionOwner
{
    private sealed record Binding(long Revision, Guid Selection);
    private sealed record TaxHistoryRow(byte[] Subject, byte[] Receipt);
    private sealed record GroupRow(Guid GroupKey, byte[] Body, byte[] Token);
    private static readonly FxConsumerRouteV1 FxRoute = new("Main.Pur.Rfq", "pur/rfq/v1/decisions/apply", "TRANSACTION_FREEZE");

    private async Task RequireTaxReceipts(Access a, RfqDoc doc, RfqSite site, CancellationToken ct,
        PurchaseReceiptDiscoveryDisclosureV1? discovery = null)
    {
        var rows = await db.Database.SqlQuery<TaxHistoryRow>(GoodsReceiptStoreV1.AdmissionQuery($"""
            SELECT subject AS "Subject",receipt AS "Receipt" FROM cp6_rfq_v1.tax_receipts
              WHERE tenant_id={Tenant} AND selection_id={doc.Id}
            """, discovery != null, "cp6_pur_gr_v1.committed_tuple(xmin)",
            discovery != null ? "" : " AND xmin<>pg_current_xact_id()::xid")).ToArrayAsync(ct);
        if (rows.Length == 0) return;
        var context = site.Finance ?? throw Missing();
        if (discovery != null)
        {
            foreach (var row in rows)
            {
                var subject = Parse<FinMasterUseSubjectV1>(row.Subject);
                foreach (var item in subject.Items)
                    await financial.RequirePurchaseTaxHistory(context, a.Actor.UserId, item.ExpectedVersionRef, ct);
                if (!Guid.TryParseExact(subject.UseKey.Split('/', 2)[0], "D", out var command) ||
                    (await ReadOriginalCommand(command, ct)).Actor != a.Actor.UserId)
                    throw Missing();
            }
            discovery.Tax.Add(ReadReceipts);
        }
        else await ReadReceipts(ct);

        async Task ReadReceipts(CancellationToken t)
        {
            var participant = await financial.JoinConsumerAsync(this, "PURCHASE_QUOTE", context, authority.CurrentSubjectAsync,
                async (key, read) => { await ReadOriginalCommand(key, read); }, t);
            foreach (var row in rows)
            {
                var saved = await participant.ReadOriginalAsync(Parse<FinMasterUseSubjectV1>(row.Subject), t);
                if (saved?.ReceiptRef != Parse<FinancialSourceRefV1>(row.Receipt)) throw Missing();
            }
        }

        async Task<RfqCommandRow> ReadOriginalCommand(Guid key, CancellationToken t)
        {
            var command = await FindCommand(key, t) ?? throw Missing();
            if (command.Record != doc.Id || command.Legal != site.Legal || command.Site != site.Site) throw Missing();
            await Visible(a, doc, t);
            return command;
        }
    }

    private async Task<Guid[]> AdoptFx(Access a, RfqSite site, RfqDoc selection, RfqBasisLine[] lines, Guid key, CancellationToken ct)
    {
        var result = new List<Guid>();
        var adopted = new HashSet<Guid>();
        foreach (var reference in lines.Select(x => x.Terms.TermsEvidenceRef!).Distinct())
        {
            var terms = Parse<RfqAdapterTerms>((await Source(a, site, reference.Owner, reference.Id, reference.Version, ct)).Body);
            if (terms.FxSelectionId is not Guid selectionId)
            {
                Require(terms.FxVersionRef == null, "RFQ_FX_SELECTION_REQUIRED");
                continue;
            }
            var version = terms.FxVersionRef ?? throw Error("RFQ_FX_SELECTION_REQUIRED");
            var src = await Source(a, site, version.Owner, version.Id, version.Version, ct);
            Require(src.Provider == "FX", "RFQ_FX_SELECTION_REQUIRED");
            var mapping = Parse<RfqFxMapping>(src.Body);
            var expected = await fx.ReadRateInConsumer(site.Finance ?? throw Missing(), a.Actor.UserId, mapping.SeriesId, mapping.Version,
                site.Legal, site.Mode, ct);
            Require(lines.Where(x => x.Terms.TermsEvidenceRef == reference).All(x => x.Group.SettlementCurrency == mapping.QuoteCurrency),
                "RFQ_FX_SELECTION_REQUIRED");
            if (!adopted.Add(selectionId)) continue;
            var command = new Guid(System.Security.Cryptography.SHA256.HashData(Canonical(new { key, selectionId })).AsSpan(0, 16));
            var effect = new Guid(System.Security.Cryptography.SHA256.HashData(Canonical(new { selection.Id, selectionId })).AsSpan(0, 16));
            var use = await fx.BeginUse(new(site.Finance.Value, selectionId, command, effect), FxRoute, a.Actor.UserId, site.Site,
                mapping.QuoteCurrency, mapping.BusinessDate, Canonical(new { selection.Id, selection.Hash, version }), ct);
            var pending = use.Pending ?? throw Error("RFQ_FX_USE_CONFLICT", 409);
            Require(pending.Scope.LegalEntityKey == site.Legal && pending.Scope.Mode == site.Mode && pending.Rate == expected &&
                pending.AmountUsage == "REFERENCE_ONLY", "RFQ_FX_SELECTION_REQUIRED");
            await fx.RequireChosenVersion(pending, selectionId, mapping.Version, ct);
            var data = new RfqFxBody(command, selectionId, selection.Id, pending.UseRef, version, pending.Rate, pending.AmountUsage);
            var doc = await Save(a, selection.Root, "FX_REFERENCE", Guid.NewGuid(), null, data,
                [new(version.Owner, version.Id, version.Version)], Canonical(data), [selection.Id], ct, pending.ResultId);
            await fx.BindUse(pending, new(doc.Id, selection.Number + "/" + doc.Id.ToString("D"), "1"), ct);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_rfq_v1.links VALUES({Tenant},{selection.Root},{selection.Id},{doc.Id})
                """, ct);
            result.Add(doc.Id);
        }
        return result.ToArray();
    }

    private Task<Binding?> CurrentBinding(RfqSite site, string atom, string epoch, CancellationToken ct) =>
        db.Database.SqlQuery<Binding>($"""
            SELECT revision AS "Revision",selection_id AS "Selection" FROM cp6_rfq_v1.scope_bindings
            WHERE tenant_id={Tenant} AND legal={site.Legal} AND site={site.Site} AND scope_atom={atom} AND epoch={epoch}
            ORDER BY revision DESC LIMIT 1
            """).SingleOrDefaultAsync(ct);

    private async Task BindSelection(Access a, RfqSite site, RfqDoc doc, RfqSelectionBody selection, List<RfqSourceOriginal> sources, CancellationToken ct)
    {
        var atoms = selection.Allocations.SelectMany(r => r.SourceShares).Select(s => (Atom: s.ScopeAtomKey!, Epoch: s.Epoch!)).Distinct().Order().ToArray();
        var expected = selection.Input.ExpectedBindings;
        Require(atoms.Length == expected.Length && atoms.All(x => expected.Count(e => e.ScopeAtomKey == x.Atom && e.Epoch == x.Epoch) == 1),
            "RFQ_BINDING_CONFLICT", 409);
        var overlaps = new List<Change>();
        foreach (var (atom, epoch) in atoms)
        {
            var current = await CurrentBinding(site, atom, epoch, ct);
            var old = expected.Single(x => x.ScopeAtomKey == atom && x.Epoch == epoch);
            Require(old.Revision == (current?.Revision ?? 0).ToString(CultureInfo.InvariantCulture) &&
                (current == null || current.Selection == doc.Predecessor), "RFQ_BINDING_CONFLICT", 409);
            if (current != null)
            {
                var previous = Data<RfqSelectionBody>(await Readable(a, current.Selection, "SELECTION", ct));
                ScopeLine GetLine(RfqSelectionBody value)
                {
                    var shares = value.Allocations.SelectMany(row => row.SourceShares.Where(s => s.ScopeAtomKey == atom && s.Epoch == epoch)
                        .Select(s => (row.RfqLineId, s.NativeGrant))).ToArray();
                    Require(shares.Length > 0 && shares.Select(s => s.RfqLineId).Distinct().Count() == 1, "RFQ_SCOPE_CONFLICT", 409);
                    return new(atom, epoch, shares[0].RfqLineId, shares.Select(s => s.NativeGrant.ToString("D")).ToArray());
                }
                var oldLine = GetLine(previous);
                overlaps.Add(new(GetLine(selection), current.Revision, current.Selection, oldLine.Line, oldLine.Grants));
            }
            var changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_rfq_v1.scope_bindings VALUES({Tenant},{site.Legal},{site.Site},{atom},{epoch},{(current?.Revision ?? 0) + 1},{doc.Id})
                ON CONFLICT DO NOTHING
                """, ct);
            Require(changed == 1, "RFQ_BINDING_CONFLICT", 409);
        }
        await VerifyReplacement(a, doc, selection.Input.Replacement, overlaps, clock.GetUtcNow(), sources, ct);
    }

    private async Task CurrentCommercial(Access a, RfqSite site, IEnumerable<RfqBasisLine> rows, CancellationToken ct)
    {
        foreach (var row in rows)
        {
            var quote = await Readable(a, row.QuoteVersionId, "QUOTE_VERSION", ct);
            await QuoteCurrent(a, quote, row.QuoteLineId, clock.GetUtcNow(), ct);
            var revision = await Readable(a, row.RfqRevisionId, "RFQ_REVISION", ct);
            await ItemCurrent(a, revision, row.ItemKey, ct);
            await VerifyTechnical(a, site, row.TechnicalBasis, ct);
            foreach (var share in row.SourceShares)
                await IssueCurrent(site, row.RfqRevisionId, row.RfqLineId, share.ScopeAtomKey!, share.Epoch!, ct);
            if (row.Terms.Validity.To is { } end) { Require(end > clock.GetUtcNow(), "RFQ_QUOTE_NOT_CURRENT"); a.Pin(end); }
            var pins = Parse<RfqContent<JsonElement>>(quote.Content).Sources;
            var supplier = pins.Single(x => x.Kind == "SUPPLIER" && x.Key == row.Group.SupplierKey);
            var bp = Parse<RfqMapping>((await Source(a, site, supplier.Kind, supplier.Key, supplier.Version, ct)).Body);
            await SupplierCurrent(a, site, bp, ct);
            var currency = pins.Single(x => x.Kind == "CURRENCY" && x.Key == row.Group.SettlementCurrency);
            var mapped = Parse<RfqMapping>((await Source(a, site, currency.Kind, currency.Key, currency.Version, ct)).Body);
            var policy = await CurrencyPolicyOwnerV1.ReadOwnedAsync(db, await Participant(a,
                OperationsOwnerV1.CurrencyPolicy, "query", ct), mapped.Id, long.Parse(mapped.Version, CultureInfo.InvariantCulture), ct);
            Require(policy.IsCurrent && policy.Policy.Enabled == true, "RFQ_AMOUNT_POLICY_REQUIRED");
        }
    }

    private async Task SelectionCurrent(Access a, RfqSite site, RfqDoc doc, IEnumerable<RfqBasisLine> rows, CancellationToken ct, bool requireFree = true)
    {
        await RequireState(doc, "APPLIED", ct);
        await CurrentCommercial(a, site, rows, ct);
        foreach (var share in rows.SelectMany(x => x.SourceShares))
        {
            Require((await CurrentBinding(site, share.ScopeAtomKey!, share.Epoch!, ct))?.Selection == doc.Id, "RFQ_BINDING_CONFLICT", 409);
            if (!requireFree) continue;
            var current = await pr.RfqLeaf(db.Database.CurrentTransaction!.GetDbTransaction(), share.PrId, share.NativeGrant, share.PrRevision, true, null, ct);
            a.Pin(current.Expires);
            Require(current.Share.ExpectedVersion == share.ExpectedVersion && current.Share.Quantity == share.Quantity &&
                current.Share.UomCode == share.UomCode && current.Share.LineId == share.LineId && current.Site == site.Site &&
                current.Legal == site.Legal, "RFQ_SHARE_CONFLICT");
        }
    }

    private async Task<List<RfqUseFinal>> AdoptTaxes(Access a, RfqSite site, RfqDoc doc, RfqBasisLine[] rows, Guid key, CancellationToken ct)
    {
        var result = new List<RfqUseFinal>();
        foreach (var group in rows.GroupBy(x => x.Group.SettlementCurrency))
        {
            var items = new List<FinMasterUseItemV1>();
            foreach (var row in group)
            {
                var termsRef = row.Terms.TermsEvidenceRef!;
                var mapping = Parse<RfqAdapterTerms>((await Source(a, site, termsRef.Owner, termsRef.Id, termsRef.Version, ct)).Body);
                if (mapping.TaxVersion == null)
                {
                    Require(row.Terms.Tax.Mode == "EXEMPT_WITH_BASIS" && row.Terms.Tax.PolicyRef != null, "RFQ_AMOUNT_POLICY_REQUIRED");
                    continue;
                }
                var reference = mapping.TaxVersion;
                var original = await Source(a, site, reference.Owner, reference.Id, reference.Version, ct);
                Require(original.Provider == "TAX" && row.Terms.Tax.PolicyRef == reference, "RFQ_AMOUNT_POLICY_REQUIRED");
                var tax = Parse<RfqTaxMapping>(original.Body);
                items.Add(new(row.AllocationId.ToString("D"), tax.Reference.Id, tax.Reference, "PURCHASE_QUOTE", "INPUT",
                    tax.Jurisdiction, tax.Category));
            }
            if (items.Count == 0) continue;
            var participant = await financial.JoinConsumerAsync(this, "PURCHASE_QUOTE", site.Finance ?? throw Missing(), authority.CurrentSubjectAsync,
                async (_, token) => { await Readable(a, doc.Id, doc.Kind, token); }, ct);
            Require(participant.Scope.LegalEntityKey == site.Legal && participant.Scope.TenantId == Tenant &&
                participant.Scope.Mode == site.Mode, "RFQ_SOURCE_INVALID");
            var index = 0;
            foreach (var batch in items.Chunk(64))
            {
                var suffix = group.Key + "/" + (++index).ToString(CultureInfo.InvariantCulture);
                var subject = new FinMasterUseSubjectV1(participant.Scope, key.ToString("D") + "/" + suffix, doc.Id.ToString("D") + "/" + suffix,
                    participant.BusinessDate, group.Key, "PURCHASE_QUOTE", batch);
                var intent = await participant.StageIntentAsync(subject, ct);
                var receipt = await participant.EnlistAsync(intent, subject, ct);
                result.Add(new(participant, intent, subject, receipt.ReceiptRef, participant.LedgerId));
            }
        }
        return result;
    }

    private async Task<Result> Approve(Access a, Guid key, byte[] raw, CancellationToken ct)
    {
        var input = Parse<RfqApproval>(raw); Reason(input.Reason);
        Require(input.Subject.Kind == "DECISION" && input.ReplacementIntentId == null, "RFQ_INVALID_INPUT", 400);
        var doc = await Readable(a, Id(input.Subject.Id), "SELECTION", ct);
        Cas(doc, input.Subject.ExpectedVersion);
        var site = a.Site(doc.Site);
        var data = Data<RfqSelectionBody>(doc);
        var (proof, sources) = await ApprovalProof(a, doc, "DECISION", ct);
        Require(proof.PolicyRef == input.PolicyRef, "RFQ_APPROVAL_SUBJECT_MISMATCH", 409);
        Require((await States(doc.Id, ct)).All(s => s.State is not ("REJECTED" or "APPLIED")), "RFQ_STATE_CONFLICT", 409);
        if (proof.Decision == "REJECTED")
        {
            doc = await SaveState(doc, "REJECTED", sources, new { proof }, ct);
            return new(doc, "DECISION_REJECTED", 422, site, RejectionCode: "RFQ_APPROVAL_REJECTED");
        }
        foreach (var supplier in data.Allocations.Select(x => x.Group.SupplierKey).Distinct().Order(StringComparer.Ordinal))
            await SupplierUse(a, doc, supplier, key, ct);
        await CurrentCommercial(a, site, data.Allocations, ct);
        foreach (var share in data.Allocations.SelectMany(x => x.SourceShares))
        {
            var leaf = await pr.RfqLeaf(db.Database.CurrentTransaction!.GetDbTransaction(), share.PrId, share.NativeGrant, share.PrRevision, true, null, ct);
            Require(leaf.Share.ExpectedVersion == share.ExpectedVersion && leaf.Share.Quantity == share.Quantity &&
                leaf.Share.UomCode == share.UomCode, "RFQ_SHARE_CONFLICT");
            a.Pin(leaf.Expires);
        }
        RfqCommercialBasis.Freeze(data.Allocations, clock.GetUtcNow());
        var uses = await AdoptTaxes(a, site, doc, data.Allocations, key, ct);
        var fxUses = await AdoptFx(a, site, doc, data.Allocations, key, ct);
        var adopted = sources.ToList();
        await BindSelection(a, site, doc, data, adopted, ct);
        doc = await SaveState(doc, "APPLIED", adopted.ToArray(), new { proof, fxUses, applicationRef = new RfqRef("RFQ", doc.Id.ToString("D"), doc.Revision.ToString(CultureInfo.InvariantCulture)) }, ct);
        return new(doc, "DECISION_APPLIED", 200, site, uses);
    }

    private async Task<Result> Price(Access a, Guid decision, byte[] raw, CancellationToken ct)
    {
        var input = Parse<RfqPriceInput>(raw); Reason(input.Reason);
        var doc = await Readable(a, decision, "SELECTION", ct);
        Cas(doc, input.ExpectedDecisionVersion);
        var source = Data<RfqSelectionBody>(doc).Allocations.SingleOrDefault(r => r.AllocationId == Id(input.AllocationId)) ??
            throw Error("RFQ_SOURCE_INVALID");
        var site = a.Site(doc.Site);
        await SelectionCurrent(a, site, doc, [source], ct, requireFree: false);
        var price = await Save(a, doc.Root, "PRICE_DRAFT", Guid.NewGuid(), null, new RfqPriceBody(doc.Id, source.AllocationId, source, input.Reason),
            [], raw, [doc.Id, source.QuoteVersionId], ct);
        return new(price, "PRICE_DRAFT_CREATED", 201, site);
    }

    private async Task<Result> BasisDraft(Access a, byte[] raw, CancellationToken ct)
    {
        var input = Parse<RfqBasisInput>(raw); Reason(input.Reason);
        var selection = await Readable(a, Id(input.DecisionId), "SELECTION", ct);
        Cas(selection, input.ExpectedDecisionVersion);
        var site = a.Site(selection.Site);
        var ids = input.AllocationIds.Select(Id).ToArray();
        var rows = Data<RfqSelectionBody>(selection).Allocations.Where(r => ids.Contains(r.AllocationId)).ToArray();
        Require(ids.Length > 0 && ids.Distinct().Count() == ids.Length && rows.Length == ids.Length, "RFQ_SOURCE_INVALID");
        await SelectionCurrent(a, site, selection, rows, ct);
        var doc = await Save(a, selection.Root, "BASIS", Guid.NewGuid(), null, new RfqBasisDraft(selection.Id, ids, input.Reason),
            [], raw, [selection.Id], ct);
        return new(doc, "BASIS_DRAFT_CREATED", 201, site);
    }

    private async Task<Result> Freeze(Access a, RfqDoc basis, byte[] raw, CancellationToken ct)
    {
        var input = Parse<RfqFreeze>(raw); Cas(basis, input.ExpectedVersion);
        var draft = Data<RfqBasisDraft>(basis);
        var selection = await Readable(a, draft.DecisionId, "SELECTION", ct);
        var site = a.Site(basis.Site);
        Require(input.ExpectedDecisionApplicationRef == new RfqRef("RFQ", selection.Id.ToString("D"), selection.Revision.ToString(CultureInfo.InvariantCulture)),
            "RFQ_BINDING_CONFLICT", 409);
        var rows = Data<RfqSelectionBody>(selection).Allocations.Where(x => draft.AllocationIds.Contains(x.AllocationId)).ToArray();
        await SelectionCurrent(a, site, selection, rows, ct);
        var groups = RfqCommercialBasis.Freeze(rows, clock.GetUtcNow());
        var frozen = new List<RfqFrozenGroup>();
        var sources = new List<RfqSourceOriginal>();
        await Pin(a, site, input.AdapterContractRef, sources, ct);
        foreach (var group in groups)
        {
            Require(group.Compatibility.AdapterContractRef == input.AdapterContractRef, "RFQ_SOURCE_INVALID");
            await CurrentTarget(a, site, group, ct);
            var identity = Canonical(new
            {
                decisionApplicationId = selection.Id,
                generation = "1",
                group.Compatibility,
                allocations = group.Rows.Select(x => new { x.Source.AllocationId, x.Source.SourceShares }).OrderBy(x => x.AllocationId)
            });
            var id = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_rfq_v1.group_bindings(tenant_id,selection_id,group_key,identity_body,token)
                VALUES({Tenant},{selection.Id},{id},{identity},{Token()}) ON CONFLICT DO NOTHING
                """, ct);
            var binding = await db.Database.SqlQuery<GroupRow>($"""
                SELECT group_key AS "GroupKey",identity_body AS "Body",token AS "Token" FROM cp6_rfq_v1.group_bindings
                WHERE tenant_id={Tenant} AND selection_id={selection.Id} AND identity_hash=sha256({identity})
                """).SingleAsync(ct);
            Require(binding.Body.AsSpan().SequenceEqual(identity), "RFQ_SCOPE_CONFLICT", 409);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_rfq_v1.basis_groups VALUES({Tenant},{basis.Id},{binding.GroupKey})
                """, ct);
            frozen.Add(new(binding.GroupKey, Convert.ToBase64String(binding.Token), Hash(Canonical(group)), group));
        }
        var original = new RfqBasisBody(selection.Id, frozen.ToArray());
        basis = await SaveState(basis, "FROZEN", sources.ToArray(), new { basis = original, contentHash = Hash(Canonical(original)) }, ct);
        return new(basis, "BASIS_CONTENT_FROZEN", 200, site);
    }

    private async Task<(RfqBasisBody Body, string Hash)> Frozen(RfqDoc basis, CancellationToken ct)
    {
        var state = (await States(basis.Id, ct)).SingleOrDefault(s => s.State == "FROZEN") ?? throw Error("RFQ_STATE_CONFLICT", 409);
        var content = Parse<RfqContent<JsonElement>>(state.Body).Data;
        var data = content.GetProperty("basis").Deserialize<RfqBasisBody>(RfqCommercialWire.Json)!;
        var hash = content.GetProperty("contentHash").GetString()!;
        Require(Hash(Canonical(data)) == hash, "RFQ_HISTORY_UNPROVEN", 503);
        return (data, hash);
    }

    private async Task<Result> Release(Access a, RfqDoc basis, byte[] raw, CancellationToken ct)
    {
        var input = Parse<RfqRelease>(raw); Cas(basis, input.ExpectedVersion);
        var (frozen, hash) = await Frozen(basis, ct);
        Require(hash == input.ExpectedContentHash, "RFQ_VERSION_CONFLICT", 409);
        var selection = await Readable(a, frozen.DecisionId, "SELECTION", ct);
        var site = a.Site(basis.Site);
        await SelectionCurrent(a, site, selection, frozen.Groups.SelectMany(g => g.Manifest.Rows).Select(r => r.Source), ct);
        foreach (var group in frozen.Groups) await CurrentTarget(a, site, group.Manifest, ct);
        basis = await SaveState(basis, "RELEASED", [], new { contentHash = hash }, ct);
        return new(basis, "BASIS_RELEASED", 200, site);
    }

    private async Task<Result> Submit(Access a, Guid group, Guid key, byte[] raw, CancellationToken ct)
    {
        var input = Parse<RfqSubmitGroup>(raw);
        var basis = await Readable(a, Id(input.BasisId), "BASIS", ct);
        Cas(basis, input.ExpectedBasisVersion);
        var (frozen, _) = await Frozen(basis, ct);
        var g = frozen.Groups.SingleOrDefault(v => v.GroupId == group) ?? throw Missing();
        Require(g.ManifestHash == input.ExpectedManifestHash, "RFQ_VERSION_CONFLICT", 409);
        await RequireState(basis, "RELEASED", ct);
        await Lock("group/" + group.ToString("D"), ct);
        if (await db.Database.SqlQuery<Guid?>($"""
            SELECT claim_record AS "Value" FROM cp6_rfq_v1.claim_bindings WHERE tenant_id={Tenant} AND group_key={group}
            """).SingleOrDefaultAsync(ct) is Guid saved)
        {
            var old = await Readable(a, saved, "GROUP_CLAIM", ct);
            Require(Data<RfqProtectedBody>(old).ManifestHash == g.ManifestHash, "RFQ_SCOPE_CONFLICT", 409);
            return new(old, "ORIGINAL_RESULT_RETURNED", 200, a.Site(basis.Site));
        }
        var groupToken = await GroupToken(group, ct);
        Require(input.ExpectedVersion == Convert.ToBase64String(groupToken), "RFQ_VERSION_CONFLICT", 409);
        var site = a.Site(basis.Site);
        var rows = g.Manifest.Rows.Select(r => r.Source).ToArray();
        await CurrentTarget(a, site, g.Manifest, ct);
        RfqCommercialBasis.Freeze(rows, clock.GetUtcNow());
        var selection = await Readable(a, frozen.DecisionId, "SELECTION", ct);
        await SelectionCurrent(a, site, selection, rows, ct);
        var shares = rows.SelectMany(r => r.SourceShares).OrderBy(s => s.NativeGrant).ToArray();
        foreach (var share in shares)
        {
            var bound = await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_rfq_v1.group_grants VALUES({Tenant},{share.PrId},{share.NativeGrant},{share.ExpectedVersion},{group})
                ON CONFLICT DO NOTHING
                """, ct);
            Require(bound == 1, "RFQ_SHARE_CONFLICT", 409);
            var claim = ClaimKey(group, share.GrantRef);
            var current = await pr.RfqLeaf(db.Database.CurrentTransaction!.GetDbTransaction(), share.PrId, share.NativeGrant, share.PrRevision, true, claim, ct);
            a.Pin(current.Expires);
            Require(current.Share.ExpectedVersion == share.ExpectedVersion && current.Share.Quantity == share.Quantity &&
                current.Share.UomCode == share.UomCode, "RFQ_SHARE_CONFLICT");
        }
        var doc = await Save(a, basis.Root, "GROUP_CLAIM", group, null, new RfqProtectedBody(basis.Id, group, g.ManifestHash, shares),
            [], raw, [basis.Id, selection.Id], ct, group);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_rfq_v1.claim_bindings VALUES({Tenant},{group},{doc.Id});
            INSERT INTO cp6_rfq_v1.po_requests(tenant_id,group_key,command_id,payload)
            VALUES({Tenant},{group},{key},{Canonical(Handoff(site, selection, basis, g))})
            """, ct);
        return new(doc, "GROUP_INTENT_RECORDED", 202, site);
    }

    private Task<byte[]> GroupToken(Guid group, CancellationToken ct) => db.Database.SqlQuery<byte[]>($"""
        SELECT token AS "Value" FROM cp6_rfq_v1.group_bindings WHERE tenant_id={Tenant} AND group_key={group}
        """).SingleAsync(ct);

    private async Task<Result> Apply(Access a, string action, Guid? target, Guid key, byte[] raw, CancellationToken ct)
    {
        if (target.HasValue) await Lock("resource/" + target.Value.ToString("D"), ct);
        async Task<RfqDoc> Target(string kind) => await Readable(a, target ?? throw Missing(), kind, ct);
        return action switch
        {
            "create" => await NewDraft(a, raw, ct),
            "revision.create" => await Revise(a, target!.Value, raw, ct),
            "draft.edit" => await Edit(a, await Target("RFQ_REVISION"), raw, ct),
            "issue" => await Issue(a, await Target("RFQ_REVISION"), key, raw, ct),
            "quote.create" => await Quote(a, target!.Value, raw, ct),
            "quote.edit" => await Edit(a, await Target("QUOTE_VERSION"), raw, ct),
            "quote.record" => await Record(a, await Target("QUOTE_VERSION"), raw, ct),
            "quote.withdraw" => await WithdrawQuote(a, await Target("QUOTE_VERSION"), raw, ct),
            "quote.successor" => await SucceedQuote(a, await Target("QUOTE_VERSION"), raw, ct),
            "compare" => await Compare(a, raw, ct),
            "decision.edit" => await Decide(a, raw, ct),
            "approval.submit" => await Approve(a, key, raw, ct),
            "price.edit" => await Price(a, target!.Value, raw, ct),
            "price.successor" => await SucceedPrice(a, await Target("PRICE_DRAFT"), raw, ct),
            "price.publish" => await PublishPrice(a, await Target("PRICE_DRAFT"), raw, ct),
            "price.stop" => await StopPrice(a, await Target("PRICE_DRAFT"), raw, ct),
            "basis.prepare" => await BasisDraft(a, raw, ct),
            "basis.freeze" => await Freeze(a, await Target("BASIS"), raw, ct),
            "basis.release" => await Release(a, await Target("BASIS"), raw, ct),
            "conversion.submit" => await Submit(a, target!.Value, key, raw, ct),
            _ => throw Missing()
        };
    }
}
