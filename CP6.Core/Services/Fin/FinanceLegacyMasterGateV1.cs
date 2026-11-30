using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore;
using CP6.Entity.DomainModels.Fin;

namespace CP6.Core.Services.Fin;

public static class FinanceLegacyMasterGateV1
{
    // 旧表没有法人和账套定位。已有该类登记时，调用方必须携可信账套走专业 Owner。
    private static IQueryable<bool> Registration(CP6Context db,string kind) =>
        db.Database.SqlQuery<bool>($"SELECT cp6_fin_gl_v1.professional_registered({db.CurrentTenantId},{kind}) AS \"Value\"");

    internal static Task<bool> Registered(CP6Context db, string kind) => Registration(db,kind).SingleAsync();

    public static IQueryable<CostCenter> CostCenterChoices(CP6Context db)
    {
        if (!db.Database.IsNpgsql()) return db.CostCenters;
        var registration=Registration(db,FinanceMasterRulesV1.Center);
        return db.CostCenters.Where(_ => !registration.Any(enabled=>enabled));
    }

    internal static IQueryable<TaxCode> TaxChoices(CP6Context db)
    {
        if (!db.Database.IsNpgsql()) return db.TaxCodes;
        var registration=Registration(db,FinanceMasterRulesV1.Tax);
        return db.TaxCodes.Where(_ => !registration.Any(enabled=>enabled));
    }

}

internal static class InvoiceTaxCalculationV1
{
    internal const string Reference = "FIN-INVOICE-LINE-AWAY-FROM-ZERO-2/v1";
    internal static decimal Tax(decimal amount, decimal rate) => decimal.Round(amount * rate, 2, MidpointRounding.AwayFromZero);
}
