using System.Globalization;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Pub;
using CP6.Core.Services.Space;
using Microsoft.AspNetCore.Http;

namespace CP6.Core.Services.Erp;

public sealed class SalesOrderDraftSourcesV1(CP6Context db, OperationsOwnerV1 operations, FileContentOwnerV1 files,
    EngineeringSourceCheckService engineering, ConfigurationRuleOwnerV1 configuration, EngineeringRevisionOwnerV1 revisions,
    GlAccountWorkflowOwnerV1 financialMaster, IHttpContextAccessor http)
{
    internal async Task Review(Guid actor, SalesDraftCreateV1 create, SalesDraftSaveV1? editing, SalesDraftSaveV1? effective,
        CancellationToken ct, SalesOrderDraftOwnerV1.QuoteLine[]? quoted = null, SalesDraftScheduleV1[]? previous = null)
    {
        var session = Open(actor);
        foreach (var evidence in create.SourceEvidence)
            await session.Require(evidence, FileContentBytesV1.Owner, ct);
        if (editing is not null) await session.Draft(editing, ct, quoted, previous);
        if (effective is not null) await session.Draft(effective, ct, quoted);
        await session.Final(ct);
    }

    internal Session Open(Guid actor) => new(this, actor);

    internal sealed class Session(SalesOrderDraftSourcesV1 owner, Guid actor)
    {
        private OperationsAccessV1? access;
        private readonly HashSet<SalesDraftEvidenceV1> seen = [];
        private readonly Dictionary<SalesDraftEvidenceV1, UomProfileInputV1> units = [];
        private readonly HashSet<SalesDraftEvidenceV1> currentUnits = [];
        private readonly HashSet<Guid> sites = [];

        private async Task<OperationsAccessV1> Access(CancellationToken ct)
        {
            if (access is not null) return access;
            var authority = await owner.Operations.AuthorityAsync("order", "query", ct);
            if (authority.Source.SubjectId != actor) throw SalesOrderDraftOwnerV1.Missing();
            return access = new(owner.Db, owner.Operations, authority);
        }

        internal async Task Draft(SalesDraftSaveV1 draft, CancellationToken ct,
            SalesOrderDraftOwnerV1.QuoteLine[]? quoted = null, SalesDraftScheduleV1[]? previous = null)
        {
            foreach (var reference in draft.SupplementalSourceEvidence ?? [])
                await Require(reference, FileContentBytesV1.Owner, ct);
            foreach (var reference in new[] { draft.SoldTo, draft.BillTo, draft.Payer })
                await Require(reference, BusinessPartnerIdentityOwnerV1.Owner, ct);
            await Require(draft.Currency, CurrencyPolicyValuesV1.Owner, ct);
            foreach (var reference in new[] { draft.PaymentTerms, draft.DeliveryTerms, draft.ShipTo })
                await Require(reference, FileContentBytesV1.Owner, ct);
            foreach (var line in draft.Lines) await Line(line, ct);
            var byLine = quoted?.ToDictionary(x => x.OrderLineId);
            var prior = previous?.ToDictionary(x => x.ScheduleId!.Value);
            foreach (var schedule in draft.Schedules)
            {
                if (byLine != null)
                {
                    // 两套原件分别验真。只接受相同业务代码、量纲的基准单位，数量必须在两边都能精确表示。
                    var unit = await Unit(schedule.Quantity.Uom, ct);
                    var key = schedule.Quantity.Uom with { EvidenceId = Guid.Parse(schedule.Quantity.Uom.EvidenceId).ToString("D") };
                    if (!byLine.TryGetValue(schedule.OrderLineId, out var line) ||
                        !FormalQuoteRulesV1.Reference(line.Unit.Reference, "Main.UOM") ||
                        unit.Code != line.Unit.UnitKey || unit.DimensionKey != line.Unit.Dimension ||
                        unit.Mode != "BASE" || unit.Numerator != "1" || unit.Denominator != "1" ||
                        unit.Enabled != true)
                        throw SalesOrderDraftOwnerV1.Invalid("ORDER_DRAFT_QUOTE_UNIT_UNPROVEN");
                    // 未变的交期仍逐项核历史单位、文件及权限。只有新增或改写交期才要求采用当前单位版。
                    if (prior != null && !currentUnits.Contains(key) &&
                        (schedule.ScheduleId is not Guid id || !prior.TryGetValue(id, out var old) ||
                         FormalQuoteRulesV1.Digest(old) != FormalQuoteRulesV1.Digest(schedule)))
                        throw SalesOrderDraftOwnerV1.Invalid("ORDER_DRAFT_QUOTE_UNIT_STALE");
                    UomProfileValuesV1.NonNegativeQuantityUnits(schedule.Quantity.Value, line.Unit.QuantityScale);
                    UomProfileValuesV1.NonNegativeQuantityUnits(line.Allocation.RequestedQuantity, unit.QuantityScale!.Value);
                }
                await Schedule(schedule, ct);
            }
        }

        internal async Task Line(SalesDraftLineV1 line, CancellationToken ct)
        {
            await Require(line.Item, EngineeringProductValuesV1.BusinessOwner, ct);
            if (line.Quantity is { } quantity)
            {
                var actualUnit = await Unit(quantity.Uom, ct);
                UomProfileValuesV1.ConvertExact(quantity.Value, actualUnit, actualUnit);
            }
            await Require(line.SourceLine, FileContentBytesV1.Owner, ct);
            if (line.PriceTerms is not { } price) return;
            var priceUnit = await Unit(price.PriceUom, ct);
            UomProfileValuesV1.NonNegativeQuantityUnits(price.PriceBasisQty, priceUnit.QuantityScale!.Value);
            if (line.Quantity is { } billed)
                UomProfileValuesV1.ConvertExact(billed.Value, await Unit(billed.Uom, ct), priceUnit);
            await Require(price.Currency, CurrencyPolicyValuesV1.Owner, ct);
            await Require(price.RoundingPolicy, CurrencyPolicyValuesV1.Owner, ct);
            await Require(price.TaxTreatment, "FIN-MASTER", ct);
            foreach (var discount in price.Discounts) await Require(discount.Policy, FileContentBytesV1.Owner, ct);
        }

        internal async Task Schedule(SalesDraftScheduleV1 schedule, CancellationToken ct)
        {
            var unit = await Unit(schedule.Quantity.Uom, ct);
            UomProfileValuesV1.ConvertExact(schedule.Quantity.Value, unit, unit);
            await Require(schedule.RequiredDate?.Calendar, FileContentBytesV1.Owner, ct);
            await Require(schedule.PromisedDate?.Calendar, FileContentBytesV1.Owner, ct);
            if (schedule.SupplyTarget is not { } supply) return;
            var transactionUnit = await Unit(supply.TransactionQuantity.Uom, ct);
            var standardUnit = await Unit(supply.StandardQuantity.Uom, ct);
            var converted = UomProfileValuesV1.ConvertExact(supply.TransactionQuantity.Value, transactionUnit, standardUnit);
            var scale = standardUnit.QuantityScale!.Value;
            if (UomProfileValuesV1.NonNegativeQuantityUnits(converted, scale) !=
                UomProfileValuesV1.NonNegativeQuantityUnits(supply.StandardQuantity.Value, scale))
                throw SalesOrderDraftOwnerV1.Invalid("ORDER_DRAFT_CONVERSION_MISMATCH");
            await Require(supply.RequiredDate.Calendar, FileContentBytesV1.Owner, ct);
            await Require(supply.Conversion, FileContentBytesV1.Owner, ct);
            await Require(supply.Technical.Item, EngineeringProductValuesV1.BusinessOwner, ct);
            await Require(supply.Technical.Revision, EngineeringRevisionValuesV1.RevisionOwner, ct);
            await Require(supply.Technical.Baseline, EngineeringSourceCheckValuesV1.Owner, ct);
            await Require(supply.Technical.Configuration, ConfigurationRuleValuesV1.Owner, ct);
            foreach (var reference in supply.PurposeEvidence) await Require(reference, FileContentBytesV1.Owner, ct);
            var siteId = Guid.Parse(supply.Site);
            if (sites.Contains(siteId)) return;
            var root = await Access(ct);
            var source = await root.SourceAsync(OperationsOwnerV1.PhysicalSite, ct);
            await PhysicalSiteIdentityReaderV1.ReadOwnedAsync(owner.Db, source, siteId, ct);
            sites.Add(siteId);
        }

        private async Task<UomProfileInputV1> Unit(SalesDraftEvidenceV1 reference, CancellationToken ct)
        {
            await Require(reference, UomProfileValuesV1.Owner, ct);
            return units[reference with { EvidenceId = Guid.Parse(reference.EvidenceId).ToString("D") }];
        }

        internal async Task Require(SalesDraftEvidenceV1? reference, string expectedOwner, CancellationToken ct)
        {
            if (reference is null) return;
            SalesOrderDraftOwnerV1.ValidateReference(reference);
            if (reference.Owner != expectedOwner || reference.ContractVersion != "1"
                || reference.ContractId != (expectedOwner == "FIN-MASTER" ? "FIN_MASTER_VERSION" : expectedOwner)
                || !Guid.TryParseExact(reference.EvidenceId, "D", out var id) || id == Guid.Empty)
                throw SalesOrderDraftOwnerV1.Invalid("ORDER_DRAFT_EVIDENCE_CONTRACT_INVALID");
            var normalized = reference with { EvidenceId = id.ToString("D") };
            if (seen.Contains(normalized)) return;
            var root = await Access(ct);
            if (expectedOwner == UomProfileValuesV1.Owner)
            {
                var unit = await root.SourceAsync(OperationsOwnerV1.UomProfile, ct);
                var exact = await UomProfileOwnerV1.ReadOwnedAsync(owner.Db, unit, id, Revision(reference.EvidenceVersion), ct);
                if (exact.Reference.Digest != reference.ContentDigest) throw SalesOrderDraftOwnerV1.Missing();
                units.Add(normalized, exact.Profile);
                if (exact.IsCurrent) currentUnits.Add(normalized);
            }
            else if (await owner.Resolve(root, actor, reference, id, ct) != reference.ContentDigest)
            {
                throw SalesOrderDraftOwnerV1.Missing();
            }
            seen.Add(normalized);
        }

        internal Task Final(CancellationToken ct) => access is null
            ? Task.CompletedTask : owner.Operations.ValidateFinalAuthorityAsync(access, actor, ct);
    }

    private CP6Context Db => db;
    private OperationsOwnerV1 Operations => operations;

    private async Task<string> Resolve(OperationsAccessV1 root, Guid actor, SalesDraftEvidenceV1 reference, Guid id,
        CancellationToken ct)
    {
        var version = reference.EvidenceVersion;
        switch (reference.Owner)
        {
            case FileContentBytesV1.Owner:
                var file = await files.ReadPriceOriginalAsync(root, id, ct);
                if (file.ContentRef.Version != version) throw SalesOrderDraftOwnerV1.Missing();
                return file.ContentRef.Digest;
            case EngineeringProductValuesV1.BusinessOwner:
                var product = await root.SourceAsync(OperationsOwnerV1.Product, ct);
                return (await CommercialProductIdentityReader.ReadOwnedAsync(db, product, id, Revision(version), ct)).Reference.Digest;
            case CurrencyPolicyValuesV1.Owner:
                var currency = await root.SourceAsync(OperationsOwnerV1.CurrencyPolicy, ct);
                return (await CurrencyPolicyOwnerV1.ReadOwnedAsync(db, currency, id, Revision(version), ct)).Reference.Digest;
            case BusinessPartnerIdentityOwnerV1.Owner:
                var partner = await root.SourceAsync(OperationsOwnerV1.BusinessPartner, ct);
                return (await BusinessPartnerIdentityOwnerV1.ReadOwnedAsync(db, partner, id, Revision(version), ct)).Reference.Digest;
            case ConfigurationRuleValuesV1.Owner:
                var rule = await configuration.Source(root, new(reference.Owner, id, version, reference.ContentDigest), null, false, ct);
                return rule.Reference.Digest;
            case EngineeringRevisionValuesV1.RevisionOwner:
                var revision = await revisions.ReadForSalesDraftAsync(root, id, Revision(version), ct);
                return revision.Reference.Digest;
            case EngineeringSourceCheckValuesV1.Owner:
                var check = await engineering.ReadForSalesDraftAsync(root, id, ct);
                if (check.Reference.Version != version) throw SalesOrderDraftOwnerV1.Missing();
                return check.Reference.Digest;
            case "FIN-MASTER":
                if (!Guid.TryParse(http.HttpContext?.Request.Headers["X-Finance-Context"].ToString(), out var context))
                    throw SalesOrderDraftOwnerV1.Missing();
                await financialMaster.RequireSalesTaxHistory(context, actor,
                    new(reference.Owner, id, version, reference.ContentDigest, "FIN_MASTER_VERSION"), ct);
                return reference.ContentDigest;
            default:
                throw SalesOrderDraftOwnerV1.Invalid("ORDER_DRAFT_EVIDENCE_CONTRACT_INVALID");
        }
    }

    private static long Revision(string value) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var result) && result > 0
            && result.ToString(CultureInfo.InvariantCulture) == value ? result
            : throw SalesOrderDraftOwnerV1.Invalid("ORDER_DRAFT_EVIDENCE_VERSION_INVALID");
}
