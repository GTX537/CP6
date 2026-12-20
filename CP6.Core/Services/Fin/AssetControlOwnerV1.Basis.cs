using System.Globalization;
using System.Numerics;
using System.Text.Json;
using CP6.Core.Services.Integration;
using CP6.Entity.DomainModels.Fin;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Oa.ApprovalBusinessProfileV2;

namespace CP6.Core.Services.Fin;

public sealed partial class AssetControlOwnerV1
{
    private static AssetClassInputV1 Category(Node node) =>
        JsonSerializer.Deserialize<Document>(node.Body)?.Draft.Category ?? throw Error("CATEGORY_UNPROVEN");

    private static Node Published(Node[] nodes, Guid id) =>
        nodes.SingleOrDefault(x => x.Id == id && !x.Retired) ?? throw Hidden();

    private static void ValidateParent(Node[] nodes, Guid id, Guid? parent)
    {
        var visited = new HashSet<Guid> { id };
        while (parent is Guid next)
        {
            if (!visited.Add(next)) throw Error("PARENT_CYCLE");
            parent = Published(nodes, next).Parent;
        }
    }

    private static AssetDraftResultV1 ValidateCard(AssetCardDraftV1 card, AssetClassInputV1 category)
    {
        if (card is not { ChangeKind: "FINANCIAL", Id: null, AssetNo: null, ExpectedHead: null, Scope: null,
            ExpenseMode: "INHERIT" or "OVERRIDE", EffectiveDate: not null }
            || card.EffectiveDate == DateOnly.MaxValue || card.EffectiveDate < card.AcquisitionDate)
            throw Error("CARD_INPUT_INVALID");
        var result = AssetDraftRulesV1.Card(card, new AssetCategory
        {
            Id = card.CategoryId, DefaultMethod = (DepreciationMethod)category.Method, IsActive = true,
            DefaultUsefulLifeMonths = category.LifeMonths,
            DefaultSalvageRate = decimal.Parse(category.SalvageRate, CultureInfo.InvariantCulture)
        });
        if (result.Code != 503) throw Error(result.Issues[0]);
        return result;
    }

    private static Document ValidateDraft(AssetInputV1? draft, Frame f, Guid id, Node[] nodes)
    {
        if (draft == null || string.IsNullOrWhiteSpace(draft.Name) || draft.Name.Length > 100 ||
            string.IsNullOrWhiteSpace(draft.Code) || draft.Code.Length > 128 || draft.Code.Trim() != draft.Code ||
            draft.Code.Any(char.IsControl)) throw Error("ASSET_IDENTITY_REQUIRED");
        if (f.Kind == "category" && draft is { Category: { } c, Card: null })
        {
            ValidateParent(nodes, id, c.ParentId);
            var check = AssetDraftRulesV1.Category(new() { Method = c.Method, LifeMonths = c.LifeMonths, SalvageRate = c.SalvageRate }, null);
            if (check.Code != 503) throw Error(check.Issues[0]);
            if (c.PolicyId == Guid.Empty || c.EffectiveDate == default || c.EffectiveDate == DateOnly.MaxValue
                || c.AssetAccount == Guid.Empty || c.AccumulatedAccount == Guid.Empty || c.ExpenseAccount == Guid.Empty)
                throw Error("CATEGORY_BASIS_REQUIRED");
            return new(draft);
        }
        if (f.Kind != "card" || draft is not { Category: null, Card: { } card }) throw Error("ASSET_KIND_INVALID");
        var published = Published(nodes, card.CategoryId);
        ValidateCard(card, Category(published));
        return new(draft, null, Number(published.Revision));
    }

    // 金额先换成政策最小单位。用整数完成乘法与中点判定，最后一次舍入。
    internal static (string Residual, string Accumulated, string Net) Amounts(AssetCardDraftV1 card,
        AssetDraftResultV1 selected, AssetApprovalPolicyV1 policy)
    {
        var scale = policy.CurrencyScale;
        var unit = BigInteger.Pow(10, scale);
        BigInteger ReadMoney(string text)
        {
            var parts = text.Split('.');
            var fraction = parts.Length == 2 ? parts[1].TrimEnd('0') : "";
            if (fraction.Length > scale) throw Error("MONEY_SCALE_INVALID");
            return BigInteger.Parse(parts[0] + fraction.PadRight(scale, '0'), CultureInfo.InvariantCulture);
        }
        string Format(BigInteger value) => scale == 0 ? value.ToString(CultureInfo.InvariantCulture) :
            (value / unit).ToString(CultureInfo.InvariantCulture) + "." +
            (value % unit).ToString(CultureInfo.InvariantCulture).PadLeft(scale, '0');
        var original = ReadMoney(card.OriginalValue!);
        var accumulated = card.Opening == null ? BigInteger.Zero : ReadMoney(card.Opening.Accumulated!);
        BigInteger residual;
        if (selected.SalvageAmount is string amount) residual = ReadMoney(amount);
        else
        {
            var rate = decimal.Parse(selected.SalvageRate!, CultureInfo.InvariantCulture);
            residual = BigInteger.DivRem(original * (long)(rate * 100000000m), 100000000, out var remainder);
            if (remainder > 50000000 || remainder == 50000000 && (policy.Rounding == "HALF_UP" || !residual.IsEven))
                residual++;
        }
        if (original <= 0 || accumulated + residual > original) throw Error("OPENING_EXCEEDS_BASIS");
        return (Format(residual), Format(accumulated), Format(original - accumulated));
    }

    private async Task<AssetBasisV1> Basis(Frame f, Row row, Node[] nodes, CancellationToken ct) =>
        await CurrentBasis(f, row, nodes, ct) ?? throw Error("CATEGORY_STALE", 412);

    // 类别发布版只追加。草稿须重新修订，已批准的旧申请则由应用入口落失效回执。
    private async Task<AssetBasisV1?> CurrentBasis(Frame f, Row row, Node[] nodes, CancellationToken ct)
    {
        var value = row.Value;
        var card = value.Draft.Card;
        var node = card == null ? null : Published(nodes, card.CategoryId);
        if (node != null && value.CategoryRevision != Number(node.Revision)) return null;
        var category = node == null ? value.Draft.Category! : Category(node);
        if (node == null) ValidateParent(nodes, row.Id, category.ParentId);
        var date = card?.EffectiveDate ?? category.EffectiveDate;
        var policy = await f.Approval.CurrentPolicy(f.Book, f.Subject, ct) ?? throw Error("APPROVAL_POLICY_REQUIRED");
        var rules = policy.Value();
        if (rules.PolicyId != (card?.StartPolicyId ?? category.PolicyId) || date < rules.From || date >= rules.Until
            || date < category.EffectiveDate || rules.Currency != f.Ledger.Currency
            || rules.ExpiresAt <= await f.Approval.Now(ct)) throw Error("POLICY_UNPROVEN");
        var binding = await f.Approval.BindingHead(f.Subject, ct) ?? throw Error("APPROVAL_BINDING_UNAVAILABLE", 503);
        var writer = await db.Database.SqlQuery<Guid?>($"""
            SELECT revision AS "Value" FROM cp6_fin_asset_v1.writers WHERE tenant_id={Tenant} AND ledger_id={f.Book}
              AND mode='CONTROLLED' AND cp6_asset_approval_v1.is_committed(xmin)
            """).SingleOrDefaultAsync(ct) ?? throw Error("ASSET_WRITER_PAUSED", 409);
        var (accounts, center, machine) = await masters.AssetMasters(f.Ledger, f.Actor, category, card, date, ct);
        var target = new AssetBasisV1(f.Ledger.Scope(Tenant), row.Id, row.Code, value.Draft.Name, category, card,
            value.CategoryRevision, Tree(nodes), accounts, center, machine, [], policy.Reference, writer, null,
            null, category.Method, category.LifeMonths, null, null, null, null, null, category.SalvageRate, rules.ExpiresAt, binding);
        if (card == null) return target;
        if (card.Currency != rules.Currency || rules.CalendarId != card.CalendarId || rules.StartPeriodId is not Guid start
            || start == Guid.Empty) throw Error("START_POLICY_UNPROVEN");
        var selected = ValidateCard(card, category);
        var amounts = Amounts(card, selected, rules);
        var (calendar, last) = await Calendar(card, start, selected.LifeMonths!.Value, ct);
        target = target with { Method = selected.Method!.Value, LifeMonths = selected.LifeMonths.Value,
            ResidualRate = selected.SalvageRate, Original = card.OriginalValue, Residual = amounts.Residual,
            Accumulated = amounts.Accumulated, Net = amounts.Net, CalendarHead = calendar, LastPeriod = last, StartPeriod = start };
        return await Sources(f, target, ct);
    }

    private async Task<(string Head, Guid? Last)> Calendar(AssetCardDraftV1 card, Guid start, int life, CancellationToken ct)
    {
        var date = card.EffectiveDate!.Value.ToDateTime(TimeOnly.MinValue);
        var locked = await FiscalPeriodWriteGateV1.ForDateAndIdAsync(db, date, start);
        var period = locked.SingleOrDefault(x => x.Id == start) ?? throw Error("START_PERIOD_UNPROVEN");
        var effective = locked.Where(x => x.PeriodStart <= date && x.PeriodEnd >= date).ToArray();
        if (effective.Length != 1 || !FiscalPeriodWriteGateV1.Check(effective[0], date).Ok ||
            !FiscalPeriodWriteGateV1.Check(period).Ok) throw Error("PERIOD_NOT_OPEN", 409);
        var first = await db.FiscalPeriods.AsNoTracking().Where(x => x.TenantId == Tenant && x.PeriodNo == 1
            && x.FiscalYear == period.FiscalYear).SingleOrDefaultAsync(ct) ?? throw Error("CALENDAR_GAP");
        if (!await FiscalCalendarOpeningV1.IsApprovedAsync(db, first)) throw Error("CALENDAR_UNPROVEN");
        var raw = await Committed(FiscalCalendarOpeningV1.Owner, first.Id, ct);
        if (raw == null || JsonSerializer.Deserialize<FiscalCalendarOpeningV1.Approval>(raw.Result)?.CalendarId != card.CalendarId
            || period.PeriodEnd < card.AcquisitionDate!.Value.ToDateTime(TimeOnly.MinValue)) throw Error("CALENDAR_UNPROVEN");
        Guid? last = null;
        var history = new List<FiscalPeriod>();
        if (card.Opening is { } opening)
        {
            if (!Guid.TryParse(opening.LastPeriod, out var lastId) || lastId == Guid.Empty || opening.FulfilledPeriods > life
                || opening.AsOf >= card.EffectiveDate) throw Error("OPENING_INCOMPLETE");
            var tail = await FiscalPeriodWriteGateV1.ForIdAsync(db, lastId) ?? throw Error("LAST_PERIOD_REQUIRED");
            if (tail.PeriodEnd != opening.AsOf!.Value.ToDateTime(TimeOnly.MinValue) || tail.PeriodEnd.AddDays(1) != period.PeriodStart)
                throw Error("LAST_PERIOD_MISMATCH");
            history = await db.FiscalPeriods.AsNoTracking().Where(x => x.TenantId == Tenant && x.PeriodEnd <= tail.PeriodEnd)
                .OrderByDescending(x => x.PeriodEnd).Take(opening.FulfilledPeriods!.Value).ToListAsync(ct);
            if (history.Count != opening.FulfilledPeriods || history.Zip(history.Skip(1)).Any(pair =>
                    pair.Second.PeriodEnd.AddDays(1) != pair.First.PeriodStart)) throw Error("FULFILLMENT_GAP");
            last = lastId;
        }
        return (Hash(new { first.Id, raw.Result, period, posting = effective[0], history }), last);
    }

    private async Task<MainOwnerOperationJournalV1.Original?> Committed(string owner, Guid id, CancellationToken ct)
    {
        if (!await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_main_owner_v1.operations WHERE tenant_id={Tenant} AND owner={owner}
                AND operation_id={id} AND state='COMMITTED' AND cp6_asset_approval_v1.is_committed(xmin)) AS "Value"
            """).SingleAsync(ct)) return null;
        return await journal.ReadCommitted(owner, id, ct);
    }

    private sealed record SourceRow(Guid Operation, long Version, string Digest, DateTimeOffset Expires);

    private async Task<AssetBasisV1> Sources(Frame f, AssetBasisV1 target, CancellationToken ct)
    {
        var card = target.Card!;
        var sources = new List<FinancialSourceRefV1>();
        var expires = target.ExpiresAt;
        var date = card.EffectiveDate!.Value;
        if (card.Opening is { } opening)
        {
            await Check("OPENING_BOOK", "Finance.Asset.OpeningBook", opening.BookLocator!);
            await Check("OPENING_REVIEW", "Finance.Asset.OpeningReview", opening.ReviewLocator!);
            await Check("FULFILLMENT", "Finance.Asset.Fulfillment", opening.FulfillmentLocator!);
            if (opening.WorkloadLocator != null) await Check("WORKLOAD", "Main.Mes.Workload", opening.WorkloadLocator);
        }
        else if (card.Recognition is { Kind: "RECOGNITION_FACT" } recognition)
            await Check(recognition.Kind, "Finance.Asset.Recognition", recognition.Locator!);
        else if (card.Recognition is { Kind: "NO_NEW_ACCOUNTING_POLICY" } permission)
            await Check(permission.Kind, "FinancePolicy", permission.Locator!);
        else throw Error("RECOGNITION_REQUIRED");
        return target with { Sources = sources.ToArray(), ExpiresAt = expires };

        async Task Check(string kind, string owner, string locator)
        {
            var row = await db.Database.SqlQuery<SourceRow>($"""
                SELECT operation_id AS "Operation", version AS "Version", digest AS "Digest", expires_at AS "Expires"
                FROM cp6_fin_asset_v1.source_heads WHERE tenant_id={Tenant} AND ledger_id={f.Book} AND locator={locator}
                    AND owner={owner} AND enabled AND valid_dates @> {date} AND expires_at>clock_timestamp()
                    AND cp6_asset_approval_v1.is_committed(xmin)
                """).SingleOrDefaultAsync(ct) ?? throw Error(card.Opening != null ? "LEGACY_UNPROVEN" : "RECOGNITION_UNPROVEN");
            var original = await Committed(owner, row.Operation, ct);
            if (original == null || original.Contract != "FIN-ASSET-01.source.v1" || !original.Objects.Contains(target.RootId)
                || MainOwnerOperationJournalV1.Digest(original.Result) != row.Digest) throw Error("SOURCE_UNPROVEN");
            AssetSourceOriginalV1? proof;
            try { proof = JsonSerializer.Deserialize<AssetSourceOriginalV1>(original.Result); }
            catch (JsonException) { throw Error("SOURCE_UNPROVEN"); }
            if (proof == null || proof != new AssetSourceOriginalV1(target.Scope, target.RootId, target.Code, kind, locator,
                Number(row.Version), card.StartPolicyId!.Value, card.CategoryId, card.Currency!, target.Original!, target.Residual!,
                card.AcquisitionDate!.Value, card.CalendarId!.Value, target.StartPeriod!.Value, card.Opening, proof.OriginalUse,
                proof.ReviewerId, target.Method, target.LifeMonths, card.TotalWorkload, card.WorkloadUnit, card.MachineId, target.Center?.Version.Id))
                throw Error("SOURCE_MISMATCH");
            if (kind == "OPENING_REVIEW" && (proof.ReviewerId != original.Actor || original.Actor == f.User ||
                await Rows(f.Book, f.Kind).AnyAsync(x => x.Id == target.RootId && x.State == "DRAFT" && x.Maker == original.Actor, ct)))
                throw Error("SEPARATION_REQUIRED", 403);
            if (kind == "OPENING_BOOK")
            {
                if (proof.OriginalUse is not { Owner: "FIN-MASTER", Version: "1", Purpose: "UseReceiptBody" } use
                    || use.Id == Guid.Empty || string.IsNullOrWhiteSpace(use.Digest)) throw Error("LEGACY_UNPROVEN");
                var body = await db.Database.SqlQuery<string>($"""
                    SELECT r.body AS "Value" FROM cp6_fin_gl_v1.use_receipts r JOIN cp6_fin_gl_v1.use_results u
                        USING(tenant_id,ledger_id,id,uow)
                    WHERE r.tenant_id={Tenant} AND r.ledger_id={f.Book} AND r.id={use.Id} AND u.object_id={target.RootId}
                      AND cp6_asset_approval_v1.is_committed(r.xmin) AND cp6_asset_approval_v1.is_committed(u.xmin)
                    """).SingleOrDefaultAsync(ct);
                if (body == null || FinMasterUseParticipantV1.TypedDigest("UseReceiptBody", body) != use.Digest)
                    throw Error("LEGACY_UNPROVEN");
                sources.Add(use);
            }
            if (row.Expires < expires) expires = row.Expires;
            sources.Add(new(owner, row.Operation, Number(row.Version), row.Digest, kind));
        }
    }
}
