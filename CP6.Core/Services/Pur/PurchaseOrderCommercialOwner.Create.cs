using System.Globalization;
using System.Text.Json;
using CP6.Core.Services.Pub;
using CP6.Core.Services.Fin;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Pur.RfqCommercialWire;

namespace CP6.Core.Services.Pur;

internal sealed record PoGroupInput(string CanonicalGroupKey, string ManifestHash);
internal sealed record PoSourcePart(Guid EffectId, Guid ClaimId, RfqShare Share);
internal sealed record PoSchedulePart(Guid Id, string Quantity, string UomCode, PoSourcePart[] Portions);
internal sealed record PoCommercialLine(Guid Id, int LineNo, Guid ManifestRowId, string ItemKey, string Quantity, string UomCode,
    string GoodsAmount, RfqAppliedTier[] AppliedTiers, RfqTerms Terms, DateOnly? RequiredDate, string? RequirementKind,
    string CommercialPayloadHash, string DeliverySnapshotHash, JsonElement OriginalCommercial, PoSchedulePart[] Schedules);
internal sealed record PoRate(Guid SelectionId, RfqRef SourceRef, string Rate, RfqFxMapping Mapping);
internal sealed record PoTaxSource(Guid ManifestRowId, RfqRef SourceRef, RfqTaxMapping Mapping);
internal sealed record PoFrozenTax(Guid ManifestRowId, string TaxMode, string GoodsAmount, string Rate, FinancialSourceRefV1 VersionRef,
    FinancialSourceRefV1 ReceiptRef);
internal sealed record PoCommercialContent(string SupplierKey, string SiteKey, string Currency, JsonElement Original,
    PoCommercialLine[] Lines, PoRate[] Rates, PoTaxSource[] Taxes, PoFrozenTax[]? TaxSnapshots = null);

public sealed partial class PurchaseOrderCommercialOwner
{
    private sealed record Effect(Header Header, string Kind, Guid Resource, long Revision, string Name, int Status,
        RfqRef[] Evidence, object? Data = null, RfqUseFinal[]? TaxUses = null, string? Rejection = null);
    private static decimal Number(string text, int precision, int scale) =>
        decimal.Parse(DecimalText(text, precision, scale), CultureInfo.InvariantCulture);

    private async Task<Effect> ExecuteGroup(Access a, Guid key, PoGroupInput input, CancellationToken ct)
    {
        var groupId = Id(input.CanonicalGroupKey);
        var site = await ReadGroup(a, groupId, ct);
        var prior = await Headers().SingleOrDefaultAsync(h => h.CreationKey == groupId, ct);
        if (prior != null)
        {
            var order = await ReadOrder(a, prior.Id, ct);
            Require(order.ManifestHash == input.ManifestHash, "PO_CREATION_CONTENT_CONFLICT", 409);
            var original = (await Events(order.Id, ct)).Single(e => e.Kind == "PO_CREATED");
            return new(order, "ORDER", order.Id, 1, "ORIGINAL_RESULT_RETURNED", 200, [], Parse<JsonElement>(original.Body));
        }
        var (handoff, final) = await rfq.EnlistPoBasis(Transaction, groupId, input.ManifestHash, ct);
        a.FinalChecks.Add(final);
        var manifest = handoff.Manifest;
        var claims = handoff.Claims.ToDictionary(c => c.NativeGrant);
        var lines = manifest.Rows.Select((row, index) =>
        {
            var s = row.Source;
            var portions = s.SourceShares.OrderBy(x => x.NativeGrant).Select(x =>
            {
                Require(claims.TryGetValue(x.NativeGrant, out var claim) && claim.PrId == x.PrId &&
                    claim.Quantity == x.Quantity && claim.UomCode == x.UomCode && claim.ExpectedVersion == x.ExpectedVersion,
                    "PO_SOURCE_MAPPING_INCOMPLETE");
                return new PoSourcePart(Guid.NewGuid(), claim!.ClaimId, x);
            }).ToArray();
            Require(portions.Length > 0 && portions.All(p => p.Share.UomCode == s.UomCode) &&
                portions.Sum(p => Number(p.Share.Quantity, 19, 6)) == Number(s.Quantity, 19, 6), "PO_SOURCE_MAPPING_INCOMPLETE");
            return new PoCommercialLine(Guid.NewGuid(), index + 1, row.ManifestRowId, s.ItemKey, s.Quantity, s.UomCode, row.GoodsAmount,
                row.AppliedTiers, s.Terms, s.RequiredDate, s.RequirementKind, row.CommercialPayloadHash, row.DeliverySnapshotHash,
                JsonSerializer.SerializeToElement(row, RfqCommercialWire.Json), [new(Guid.NewGuid(), s.Quantity, s.UomCode, portions)]);
        }).ToArray();
        Require(lines.Length > 0 && lines.SelectMany(l => l.Schedules).SelectMany(s => s.Portions).Select(p => p.ClaimId).Distinct().Count() == claims.Count,
            "PO_SOURCE_MAPPING_INCOMPLETE");
        var rates = await rfq.PoGroupRates(Transaction, handoff, ct);
        var content = new PoCommercialContent(manifest.Compatibility.SupplierKey, site.SiteKey, manifest.Compatibility.SettlementCurrency,
            JsonSerializer.SerializeToElement(handoff, RfqCommercialWire.Json), lines, rates, await rfq.PoGroupTaxes(Transaction, handoff, ct));
        return await CreateOrder(a, site, key, "RFQ", groupId, handoff.ManifestHash, content, [], ct);
    }

    private async Task<Effect> CreateOrder(Access a, Site site, Guid key, string origin, Guid creationKey, string manifestHash,
        PoCommercialContent content, RfqRef[] evidence, CancellationToken ct)
    {
        var order = Guid.NewGuid();
        var revision = Guid.NewGuid();
        var number = await new SeqService(db).NextAsync("PO", clock.GetLocalNow().DateTime);
        Require(!await db.PurchaseOrders.AsNoTracking().AnyAsync(p => p.PoNo == number, ct), "PO_NUMBER_CONFLICT", 409);
        var (taxes, snapshots, policy) = await AdoptPoTaxes(a, site, origin, revision, key, content, ct);
        content = content with { TaxSnapshots = snapshots };
        var bytes = Canonical(content);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_po_v1.orders(tenant_id,id,po_no,creator,department,legal,site,mode,source_kind,creation_key,
                manifest_hash,initial_revision,supplier,currency)
            VALUES({Tenant},{order},{number},{a.Actor.UserId},{a.Actor.DeptId},{site.Legal},{site.SiteKey},{site.Mode},{origin},
                {creationKey},{manifestHash},{revision},{content.SupplierKey},{content.Currency});
            INSERT INTO cp6_po_v1.revisions VALUES({Tenant},{order},{revision},1,NULL,{bytes},DEFAULT)
            """, ct);
        foreach (var use in taxes)
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_po_v1.tax_uses VALUES({Tenant},{order},{revision},{use.Receipt.Id},
                    {Canonical(policy)},{Canonical(use.Subject)},{Canonical(use.Receipt)})
                """, ct);
        foreach (var tax in snapshots)
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_po_v1.tax_lines VALUES({Tenant},{order},{revision},{tax.ManifestRowId},{tax.ReceiptRef.Id},{tax.TaxMode},
                    {Number(tax.GoodsAmount, 19, 4)},{Number(tax.Rate, 28, 12)})
                """, ct);
        foreach (var rate in content.Rates)
        {
            var engine = fx ?? throw Error("PO_FX_USE_REQUIRED", 503);
            var context = site.FinanceContext ?? throw Error("PO_FINANCE_SCOPE_REQUIRED");
            var command = new Guid(System.Security.Cryptography.SHA256.HashData(Canonical(new { creationKey, rate.SelectionId })).AsSpan(0, 16));
            var use = await engine.BeginUse(new(context, rate.SelectionId, command, command), FxRoute, a.Actor.UserId, site.SiteKey,
                content.Currency, rate.Mapping.BusinessDate, Canonical(new { creationKey, manifestHash, rate.SourceRef }), ct);
            var pending = use.Pending ?? throw Error("PO_FX_USE_CONFLICT", 409);
            Require(pending.Scope.LegalEntityKey == site.Legal && pending.Scope.Mode == site.Mode &&
                Number(pending.Rate, 28, 12) == Number(rate.Rate, 28, 12) && pending.AmountUsage == "REFERENCE_ONLY", "PO_FX_USE_CONFLICT", 409);
            await engine.RequireChosenVersion(pending, rate.SelectionId, rate.Mapping.Version, ct);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_po_v1.rates VALUES({Tenant},{order},{revision},{rate.SelectionId},{Canonical(rate.SourceRef)},
                    {Number(rate.Rate, 28, 12)},{command},{pending.ResultId},{Canonical(pending.UseRef)})
                """, ct);
            await engine.BindUse(pending, new FxConsumerResultV1(pending.ResultId, number, "1"), ct);
        }
        foreach (var line in content.Lines)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_po_v1.lines VALUES({Tenant},{order},{revision},{line.Id},{line.LineNo},{line.ManifestRowId},
                    {line.ItemKey},{Number(line.Quantity, 19, 6)},{line.UomCode},{Number(line.GoodsAmount, 19, 4)},
                    {line.CommercialPayloadHash},{line.DeliverySnapshotHash})
                """, ct);
            for (var i = 0; i < line.AppliedTiers.Length; i++)
            {
                var tier = line.AppliedTiers[i];
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO cp6_po_v1.tiers VALUES({Tenant},{order},{revision},{line.Id},{i + 1},
                        {Number(tier.AppliedQty, 19, 6)},{Number(tier.UnitPrice, 19, 8)})
                    """, ct);
            }
            foreach (var schedule in line.Schedules)
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO cp6_po_v1.schedules VALUES({Tenant},{order},{revision},{line.Id},{schedule.Id},
                        {Number(schedule.Quantity, 19, 6)},{schedule.UomCode},{Canonical(line.Terms.Delivery)})
                    """, ct);
                foreach (var part in schedule.Portions)
                {
                    a.Pin(await pr.ExecutePoClaim(Transaction, part.Share, part.ClaimId, order, schedule.Id, part.EffectId, ct));
                    await db.Database.ExecuteSqlInterpolatedAsync($"""
                        INSERT INTO cp6_po_v1.portions VALUES({Tenant},{order},{revision},{schedule.Id},{part.EffectId},
                            {part.Share.NativeGrant},{part.ClaimId},{part.Share.ExpectedVersion},
                            {Number(part.Share.Quantity, 19, 6)},{part.Share.UomCode})
                        """, ct);
                }
            }
        }
        var result = new
        {
            groupId = creationKey,
            canonicalGroupKey = creationKey,
            manifestHash,
            generation = "1",
            outcome = "SUCCEEDED",
            terminal = true,
            completeForManifest = true,
            possibleEffects = Array.Empty<object>(),
            fence = (object?)null,
            commercialPayloadHash = Hash(Canonical(content.Original)),
            authorityRef = new RfqRef("PUR-PO", order.ToString("D"), "1"),
            evidence,
            masterUseReceipts = taxes.Select(x => x.Receipt),
            poLines = content.Lines.Select(l => new
            {
                l.ManifestRowId,
                effectId = l.Id,
                poId = order,
                poNo = number,
                poLineId = l.Id,
                l.Quantity,
                l.UomCode,
                l.CommercialPayloadHash,
                l.DeliverySnapshotHash,
                deliveryEvidenceRef = new RfqRef("PUR-PO", l.Id.ToString("D"), "1"),
                sourceShareGrantRefs = l.Schedules.SelectMany(s => s.Portions).Select(p => p.Share.GrantRef),
                sourceShareQuantities = l.Schedules.SelectMany(s => s.Portions).Select(p => new { p.Share.GrantRef, p.Share.Quantity, p.Share.UomCode })
            })
        };
        await Append(order, revision, 1, "PO_CREATED", result, "PO_EXECUTION", ct);
        var header = new Header(order, number, a.Actor.UserId, a.Actor.DeptId, site.Legal, site.SiteKey, site.Mode, origin, creationKey, manifestHash,
            revision, content.SupplierKey, content.Currency);
        return new(header, "ORDER", order, 1, "PO_CREATED", 201, evidence, result, taxes);
    }

    private async Task<Guid> Append(Guid order, Guid revision, long ordinal, string kind, object body, string? topic, CancellationToken ct)
    {
        var id = Guid.NewGuid();
        var bytes = Canonical(body);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_po_v1.events(tenant_id,po_id,revision_id,id,ordinal,kind,body)
            VALUES({Tenant},{order},{revision},{id},{ordinal},{kind},{bytes})
            """, ct);
        if (topic != null)
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_po_v1.outbox VALUES({Tenant},{id},{topic},{bytes})
                """, ct);
        return id;
    }
}
