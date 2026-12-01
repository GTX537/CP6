using System.Net;
using CP6.Core.Services.Fin;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{

    [CurrentPermissionPostgresFact]
    public async Task Supplier_bank_legacy_payment_and_receipt_missing_source_keep_unproven()
    {
        var database = await server.CreateIsolatedDatabaseAsync("20261130060000_EngineeringDeviationPolicy");
        await using var h = await SeedForDatabase(database);
        var (_, context) = await SeedBpFinance(h, "coord-legacy");
        var bp = await SeedIdentityPartner(h);
        await using var host = await AuthenticationApiProcess.Start(h.Db.Database.GetConnectionString()!, GlHostSettings());
        var cookies = await Login(host, h);
        await h.Db.Database.ExecuteSqlRawAsync("ALTER TABLE cp6_bp_finance_ref_v1.links RENAME TO coord_offline_links");
        using var receipt = await host.Send(FinanceReferenceRequest(cookies, bp, BusinessPartnerFinanceReferenceReader.ReceiptBank, context));
        Assert.Equal(HttpStatusCode.OK, receipt.StatusCode);
        var control = await FinanceReference(host, cookies, bp, BusinessPartnerFinanceReferenceReader.ReceiptBank, context);
        Assert.Equal("UNPROVEN", control.Availability);
        using var response = await host.Send(FinanceReferenceRequest(cookies, bp, BusinessPartnerFinanceReferenceReader.PaymentBank, context));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var result = await FinanceReference(host, cookies, bp, BusinessPartnerFinanceReferenceReader.PaymentBank, context);
        Assert.Equal("UNPROVEN", result.Availability);
        Assert.Null(result.Reference);
    }
}
