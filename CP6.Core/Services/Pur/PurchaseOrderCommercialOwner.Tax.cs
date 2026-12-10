using CP6.Core.Services.Fin;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Pur.RfqCommercialWire;

namespace CP6.Core.Services.Pur;

public sealed partial class PurchaseOrderCommercialOwner
{
    // 采购不得从税码方向推断用途。财务登记与当次来源的业务用途依据须分别成立。
    internal sealed record TaxUsePolicy(string Origin, string SiteKey, string Legal, string Mode, string Purpose, DateTimeOffset ValidUntil);
    private sealed record TaxUseRow(byte[] PolicyRef, byte[] Subject, byte[] Receipt);

    private async Task<(RfqUseFinal[] Uses, PoFrozenTax[] Snapshots, RfqRef? Policy)> AdoptPoTaxes(Access access, Site site, string origin, Guid revision, Guid command,
        PoCommercialContent content, CancellationToken ct)
    {
        if (content.Taxes.Length == 0) return ([], [], null);
        var engine = financial ?? throw Error("PO_TAX_USE_REQUIRED", 503);
        var evidence = await EvidenceAt(access, site, "PO_TAX_USE_POLICY", origin, null, ct);
        var policyRef = new RfqRef("PO_TAX_USE_POLICY", origin, evidence.Version);
        var policy = Parse<TaxUsePolicy>(evidence.Body);
        Require(policy.Origin == origin && policy.SiteKey == site.SiteKey && policy.Legal == site.Legal && policy.Mode == site.Mode &&
            policy.ValidUntil > clock.GetUtcNow(), "PO_TAX_USE_REQUIRED");
        access.Pin(policy.ValidUntil);
        var native = await engine.JoinConsumerAsync(this, policy.Purpose, site.FinanceContext ?? throw Error("PO_FINANCE_SCOPE_REQUIRED"),
            authority.CurrentSubjectAsync, (_, _) => throw Missing(), ct);
        Require(native.Scope.TenantId == Tenant && native.Scope.LegalEntityKey == site.Legal && native.Scope.Mode == site.Mode, "PO_TAX_USE_REQUIRED");
        var uses = new List<RfqUseFinal>();
        var snapshots = new List<PoFrozenTax>();
        var items = content.Taxes.OrderBy(t => t.ManifestRowId).Select(t => new FinMasterUseItemV1(t.ManifestRowId.ToString("D"),
            t.Mapping.Reference.Id, t.Mapping.Reference, policy.Purpose, "INPUT", t.Mapping.Jurisdiction, t.Mapping.Category));
        foreach (var batch in items.Chunk(64))
        {
            var suffix = "/" + Seq(uses.Count + 1);
            var subject = new FinMasterUseSubjectV1(native.Scope, command.ToString("D") + suffix, revision.ToString("D") + suffix,
                native.BusinessDate, content.Currency, policy.Purpose, batch);
            var intent = await native.StageIntentAsync(subject, ct);
            var receipt = await native.EnlistAsync(intent, subject, ct);
            Require(receipt.Items.Length == batch.Length, "PO_TAX_USE_REQUIRED");
            foreach (var expected in batch)
            {
                var used = receipt.Items.SingleOrDefault(i => i.ItemKey == expected.ItemKey);
                Require(used?.Version is TaxCodeContentV1 { Direction: "INPUT" } && used.VersionRef == expected.ExpectedVersionRef, "PO_TAX_USE_REQUIRED");
                var line = content.Lines.Single(l => l.ManifestRowId == Id(expected.ItemKey));
                var tax = (TaxCodeContentV1)used!.Version;
                snapshots.Add(new(line.ManifestRowId, line.Terms.Tax.Mode, line.GoodsAmount, DecimalText(tax.Rate, 28, 12), used.VersionRef, receipt.ReceiptRef));
            }
            uses.Add(new(native, intent, subject, receipt.ReceiptRef, native.LedgerId));
        }
        return (uses.ToArray(), snapshots.ToArray(), policyRef);
    }

    private async Task ReadPoTaxes(Access access, Site site, Header order, CancellationToken ct)
    {
        var uses = await db.Database.SqlQuery<TaxUseRow>(GoodsReceiptStoreV1.AdmissionQuery($"""
            SELECT policy_ref AS "PolicyRef",subject AS "Subject",receipt AS "Receipt" FROM cp6_po_v1.tax_uses
            WHERE tenant_id={Tenant} AND po_id={order.Id} AND revision_id={order.Revision}
            """, access.ReceiptDiscovery != null, "cp6_pur_gr_v1.committed_tuple(xmin)")).ToArrayAsync(ct);
        foreach (var use in uses)
        {
            var engine = financial ?? throw Missing();
            var policy = Parse<TaxUsePolicy>((await ReadEvidence(access, site, Parse<RfqRef>(use.PolicyRef), false, ct)).Body);
            var subject = Parse<FinMasterUseSubjectV1>(use.Subject);
            var context = site.FinanceContext ?? throw Missing();
            if (access.ReceiptDiscovery is { } discovery)
            {
                foreach (var item in subject.Items)
                    await engine.RequirePurchaseTaxHistory(context, access.Actor.UserId, item.ExpectedVersionRef, ct);
                // 财税回执按提交命令及其主体回放。预检和参加共用采购原件判断。
                if (!Guid.TryParseExact(subject.UseKey.Split('/', 2)[0], "D", out var command) ||
                    (await ReadOriginalCommand(command, ct)).Actor != access.Actor.UserId)
                    throw Missing();
                discovery.Tax.Add(ReadReceipt);
            }
            else await ReadReceipt(ct);

            async Task ReadReceipt(CancellationToken t)
            {
                var native = await engine.JoinConsumerAsync(this, policy.Purpose, context, authority.CurrentSubjectAsync,
                    async (key, read) => { await ReadOriginalCommand(key, read); }, t);
                var receipt = await native.ReadOriginalAsync(subject, t);
                if (receipt?.ReceiptRef != Parse<FinancialSourceRefV1>(use.Receipt)) throw Missing();
            }

            async Task<CommandRow> ReadOriginalCommand(Guid key, CancellationToken t)
            {
                var cmd = await FindKey(key, t) ?? throw Missing();
                if (cmd.PoId != order.Id || cmd.SiteKey != order.SiteKey || order.Legal != site.Legal || order.Mode != site.Mode)
                    throw Missing();
                await CheckScope(access, order.Creator, order.Department, t);
                return cmd;
            }
        }
    }
}
