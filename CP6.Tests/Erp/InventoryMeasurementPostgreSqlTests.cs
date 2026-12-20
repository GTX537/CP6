using System.Text.Json;
using CP6.Core.Services.Fin.InventoryValuation;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    public sealed partial class PurchaseReceiptAdmissionPostgreSqlTests
    {
        [CurrentPermissionPostgresFact]
        public async Task WP1136_Receipt_pool_preserves_both_real_layers()
        {
            await using var s = await InventoryReceipts(true);
            // 原采购正式入库分别为 19 × 2 和 60 × 5，两个原根属于同一账套和价值池。
            for (var i = 0; i < 2; i++)
            {
                await Supply(s, i, 1, i == 0 ? "2.00" : "5.00");
                await Send(s, await s.Prepare(i));
                var receipt = await Send(s, await s.Prepare(i));
                var line = receipt.GetProperty("result").GetProperty("lines")[0];
                Assert.Equal(i == 0 ? "38.00" : "300.00", line.GetProperty("roundedAmount").GetProperty("amount").GetString());
            }
            var head = await s.H.Db.Database.SqlQuery<byte[]>($"""
                SELECT original AS "Value" FROM cp6_fin_inv_v1.pool_revisions
                WHERE tenant_id={s.H.Tenant} AND ledger_id={s.Ledger} AND revision=2
                """).SingleAsync();
            var pool = JsonSerializer.Deserialize<JsonElement>(head);
            Assert.Equal("79", pool.GetProperty("afterQty").GetString());
            Assert.Equal("338", pool.GetProperty("afterUnroundedValue").GetString());
            Assert.Equal("338", pool.GetProperty("exactAverageNumerator").GetString());
            Assert.Equal("79", pool.GetProperty("exactAverageDenominator").GetString());
        }
    }
}
