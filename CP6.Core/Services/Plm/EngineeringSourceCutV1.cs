using CP6.Core.EFDbContext;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Plm;

internal enum EngineeringVersionSourceV1
{
    Configuration, Bom, Site, Customer, CommercialProduct, EngineeringProduct,
    Mapping, UomProfile, ProductUnit, Revision, Routing
}

internal sealed class EngineeringSourceCutV1(CP6Context db, string snapshot)
{
    internal string Snapshot => snapshot;

    internal Task<long?> Latest(EngineeringVersionSourceV1 source, Guid id, CancellationToken ct)
    {
        var (table, idColumn) = source switch
        {
            EngineeringVersionSourceV1.Configuration => ("cp6_configuration_rule_v1.versions", "rule_id"),
            EngineeringVersionSourceV1.Bom => ("cp6_engineering_bom_v1.versions", "bom_id"),
            EngineeringVersionSourceV1.Site => ("cp6_physical_site_identity_v1.versions", "site_id"),
            EngineeringVersionSourceV1.Customer => ("cp6_business_partner_identity_v1.versions", "partner_id"),
            EngineeringVersionSourceV1.CommercialProduct => ("cp6_product_identity_v1.versions", "product_id"),
            EngineeringVersionSourceV1.EngineeringProduct => ("cp6_engineering_product_v1.versions", "product_id"),
            EngineeringVersionSourceV1.Mapping => ("cp6_engineering_product_v1.mapping_versions", "mapping_id"),
            EngineeringVersionSourceV1.UomProfile => ("cp6_uom_profile_v1.versions", "profile_id"),
            EngineeringVersionSourceV1.ProductUnit => ("cp6_uom_profile_v1.product_versions", "product_id"),
            EngineeringVersionSourceV1.Revision => ("cp6_engineering_revision_v1.working_versions", "revision_id"),
            EngineeringVersionSourceV1.Routing => ("cp6_engineering_routing_v1.versions", "routing_id"),
            _ => throw new ArgumentOutOfRangeException(nameof(source))
        };

        // 各 Owner 的版本串行追加。迁移前已有的原件没有写入事务标记，早于所有可取得的切点。
        var sql = $$"""
            SELECT revision AS "Value" FROM {{table}} WHERE tenant_id={0} AND {{idColumn}}={1}
              AND (substitution_writer_xid IS NULL OR
                   (substitution_writer_xid IS DISTINCT FROM pg_catalog.pg_current_xact_id_if_assigned()
                    AND pg_catalog.pg_visible_in_snapshot(substitution_writer_xid, CAST({2} AS pg_snapshot))))
            ORDER BY revision DESC LIMIT 1
            """;
        return db.Database.SqlQueryRaw<long?>(sql, db.CurrentTenantId, id, snapshot).SingleOrDefaultAsync(ct);
    }
}
