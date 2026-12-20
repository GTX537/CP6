using System.Globalization;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Entity.Contracts.FinCredit;
using CP6.Entity.DomainModels.Erp;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Fin.CreditIdentityWireV1;

namespace CP6.Core.Services.Fin;

internal sealed record CreditSalesScheduleV1(Guid OrderId, Guid LineId, string ScheduleId, string OrderVersion,
    string ScheduleDigest, string ConfirmationDigest, long LegacyRevision, string Quantity);
internal sealed record CreditSalesOrderV1(Guid OrderId, string CustomerKey, string? NativeVersion, string Lifecycle, string? Currency,
    string? Amount, string Digest, CreditSalesScheduleV1[] Schedules, Guid[] UnprovenLines)
{
    public bool Complete => NativeVersion is not null && Schedules.Length > 0 && UnprovenLines.Length == 0;
}
internal sealed record CreditSalesInventoryV1(CreditSalesOrderV1[] Orders)
{
    public string Digest => Hash(Bytes(Orders, normalize: true));
    public bool Complete => Orders.All(order => order.Complete);
}

/// <summary>以 WP04-32 确认原件和普通订单读权盘点销售交期。</summary>
internal sealed class CreditSalesExposureV1(CP6Context db, OrderReadOwnerV1 read)
{
    private const int MaximumOrders = 2_000;
    private const int MaximumSchedules = 20_000;

    internal Task<CreditSalesInventoryV1> Inventory(string customer, Guid actor, CancellationToken ct, CreditSalesOrderV1? alreadyRead = null,
        bool shared = false, Guid? exclusiveOrder = null) =>
        read.ParticipateOrderReadAsync(async (access, token) =>
        {
            RequireRead(access, actor);
            var matching = db.Orders.AsNoTracking().Where(order => order.CustomerCd == customer
                && !order.IsDeleted && order.OrderStatus != OrderLifecycleStatus.Draft);
            var ids = await matching.Select(order => order.Id).OrderBy(id => id).Take(MaximumOrders + 1).ToArrayAsync(token);
            if (ids.Length > MaximumOrders) throw Error("SALES_EXPOSURE_REPORT_LIMIT");
            // 比较全候选集和当前可读集合。局部读取范围不能证明伙伴敞口完整。
            if (await access.Headers.CountAsync(order => ids.Contains(order.Id), token) != ids.Length)
                throw GlSourceWireV1.Hidden();
            var orders = new List<CreditSalesOrderV1>(ids.Length);
            var remaining = MaximumSchedules;
            foreach (var id in ids)
            {
                var order = alreadyRead is not null && alreadyRead.OrderId == id ? alreadyRead : await ReadOrder(access, id, remaining, token, shared && id != exclusiveOrder);
                if (order.Schedules.Length > remaining) throw Error("SALES_EXPOSURE_REPORT_LIMIT");
                remaining -= order.Schedules.Length;
                orders.Add(order);
            }
            return new CreditSalesInventoryV1(orders.ToArray());
        }, ct);

    internal Task<CreditSalesOrderV1> Order(Guid id, Guid actor, CancellationToken ct) =>
        read.ParticipateOrderReadAsync(async (access, token) =>
        {
            RequireRead(access, actor);
            return await ReadOrder(access, id, MaximumSchedules, token);
        }, ct);

    private static void RequireRead(OrderReadOwnerV1.Access access, Guid actor)
    {
        if (access.SubjectId != actor || !access.Price || !access.Amount)
            throw GlSourceWireV1.Hidden();
    }

    private async Task<CreditSalesOrderV1> ReadOrder(OrderReadOwnerV1.Access access, Guid id, int maximumSchedules,
        CancellationToken ct, bool shared = false)
    {
        if (!await access.Headers.AnyAsync(order => order.Id == id, ct)) throw GlSourceWireV1.Hidden();
        await OrderSourceFacts.LockNative(db, id, ct, shared);
        var order = await OrderSourceFacts.ReadNative(db, id, ct) ?? throw GlSourceWireV1.Hidden();
        var lines = order.Lines.Where(line => !line.Deleted).ToArray();
        var lineIds = lines.Select(line => line.Id).ToArray();
        if (await access.Rows.CountAsync(line => line.WebOrderNo == order.Number && lineIds.Contains(line.Id), ct)
            != lineIds.Length) throw GlSourceWireV1.Hidden();

        var owner = new OrderSourceParticipant(db);
        var originals = await owner.ReadCreditSchedules(id, maximumSchedules, ct);
        if (originals.Length > maximumSchedules) throw Error("SALES_EXPOSURE_REPORT_LIMIT");
        // 原确认中的交期身份和双方摘要进快照。旧订单金额只使用 Sales 保存的商业行金额。
        var schedules = new List<CreditSalesScheduleV1>();
        var unproven = new List<Guid>();
        foreach (var line in lines)
        {
            var candidates = originals.Where(row => row.LineId == line.Id
                && row.NativeOrderVersion == order.NativeVersion && row.NativeLineVersion == line.NativeVersion).ToArray();
            var quantities = new List<decimal>(candidates.Length);
            if (candidates.Length == 0 || candidates.Select(row => row.ScheduleId).Distinct(StringComparer.Ordinal).Count() != candidates.Length)
            {
                unproven.Add(line.Id);
                continue;
            }
            foreach (var row in candidates)
            {
                using var json = JsonDocument.Parse(row.Schedule);
                var quantity = json.RootElement.GetProperty("quantity").GetProperty("value").GetString()!;
                quantities.Add(decimal.Parse(quantity, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture));
                schedules.Add(new(order.Id, line.Id, row.ScheduleId, row.OrderVersion, row.ScheduleSha256,
                    row.ProofSha256, row.LegacyRevision, quantity));
            }
            if (line.Quantity is null || quantities.Sum() != line.Quantity) unproven.Add(line.Id);
        }
        var currency = lines.Select(line => line.Terms.CurrencyCode).Distinct(StringComparer.Ordinal).ToArray();
        string? amount = null;
        if (currency.Length == 1 && CreditPolicyWireV1.Currency(currency[0])
            && lines.All(line => !line.Terms.ProvisionalPrice && line.Terms.Amount is not null))
        {
            try
            {
                amount = CreditAmount.Sum(lines.Select(line => CreditAmount.Parse(line.Terms.Amount!, CreditAmountProfile.NonNegative)))
                    .ToFieldString(CreditAmountProfile.NonNegative);
            }
            catch (FormatException) { /* 该旧订单的金额未能按准确合同证明。 */ }
        }
        return new(order.Id, order.CustomerCode, order.NativeVersion, order.Lifecycle, currency.Length == 1 ? currency[0] : null,
            amount, Hash(Bytes(order, normalize: true)), schedules.ToArray(), unproven.ToArray());
    }
}
