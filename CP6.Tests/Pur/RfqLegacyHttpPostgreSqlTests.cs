using System.Net;
using System.Text;
using CP6.Entity.DomainModels.Pur;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task WP07_03_legacy_HTTP_unregistered_quote_uses_the_original_DTO_and_exact_business_error()
    {
        await using var h = await Seed();
        await GrantLegacyAuthorityAction(h, "pur-rfq", "quote");
        h.Db.Rfqs.Add(new() { RfqNo = "RFQ-LEGACY-COMPAT", RfqDate = new(2026, 12, 1), Status = RfqStatus.Draft });
        h.Db.RfqLines.Add(new() { RfqNo = "RFQ-LEGACY-COMPAT", LineNo = 1, ItemId = "历史物料", Qty = 1, UnitCd = "EA" });
        h.Db.RfqSuppliers.Add(new() { RfqNo = "RFQ-LEGACY-COMPAT", SupplierId = "V1", SupplierName = "测试供应商" });
        await h.Db.SaveChangesAsync(); h.Db.ChangeTracker.Clear();
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!);
        var cookies = await Login(host, h);
        const string route = "api/pur/rfq/RFQ-LEGACY-COMPAT/quote";
        async Task<(int Status, string Body)> Post(string json)
        {
            using var message = OperationsRequest(cookies, HttpMethod.Post, route);
            message.Content = new StringContent(json, Encoding.UTF8, "application/json");
            using var response = await host.Send(message);
            return ((int)response.StatusCode, await response.Content.ReadAsStringAsync());
        }
        const string raw = """{"supplierId":"未邀请","lines":[{"lineNo":1,"quotedPrice":1.25,"currencyCd":"JPY"}],"expectedVersion":"opaque-v1"}""";
        var invalid = await Post(raw);
        Assert.Equal((400, """{"code":400,"message":"E-PUR-064"}"""), invalid);
        Assert.False(await h.Db.RfqQuotes.AnyAsync(x => x.RfqNo == "RFQ-LEGACY-COMPAT"));
        Console.WriteLine("原接口 400 原始 UTF-8 SHA-256 " + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(invalid.Body))));
        var normal = await Post(raw.Replace("未邀请", "V1", StringComparison.Ordinal));
        Assert.Equal(200, normal.Status);
        Assert.Equal(1.25m, (await h.Db.RfqQuotes.SingleAsync(x => x.RfqNo == "RFQ-LEGACY-COMPAT")).QuotedPrice);
    }
}
