using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Fin;

public static class AssetControlGateV1
{
    public const string Required = "TRUSTED_ASSET_V1_REQUIRED";

    public static async Task<bool> Registered(CP6Context db)
    {
        if (!db.Database.IsNpgsql() || !await db.Database.SqlQueryRaw<bool>("""
            SELECT to_regprocedure('cp6_asset_approval_v1.registered(uuid)') IS NOT NULL AS "Value"
            """).SingleAsync()) return false;
        return await db.Database.SqlQuery<bool>($"""
            SELECT cp6_asset_approval_v1.registered({db.CurrentTenantId}) AS "Value"
            """).SingleAsync();
    }

    // 同一账套的类别树、激活与决定入站共用一把根锁。登记和锁随保存点一起撤销。
    internal static async Task<Guid> Lock(CP6Context db, Guid ledger, CancellationToken ct)
    {
        _ = FinMasterUseParticipantV1.Native(db);
        var name = $"cp6.asset_{db.CurrentTenantId:N}_{ledger:N}";
        var held = await db.Database.SqlQuery<string>($"""
            SELECT coalesce(current_setting({name}, true),'') AS "Value"
            """).SingleAsync(ct);
        if (Guid.TryParse(held, out var previous)) return previous;
        var stamp = await db.Database.SqlQuery<Guid?>($"""
            SELECT cp6_fin_asset_v1.pin_writer({db.CurrentTenantId},{ledger}) AS "Value"
            """).SingleAsync(ct) ?? throw new OrderPriceCorrectionException("ASSET_WRITER_PAUSED", 409);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT set_config({name},{stamp.ToString("D")},true)", ct);
        return stamp;
    }

    internal static Task<bool> Current(CP6Context db, AssetApprovalStoreV1.Frozen frozen, CancellationToken ct) =>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT FROM cp6_fin_asset_v1.revisions r
                WHERE (r.tenant_id,r.ledger_id,r.root_id,r.revision,r.submission_id,r.state)=
                    ({db.CurrentTenantId},{frozen.Ledger},{frozen.Root},{frozen.Revision},{frozen.Id},'SUBMITTED')
                AND NOT EXISTS (SELECT FROM cp6_fin_asset_v1.revisions n
                    WHERE (n.tenant_id,n.ledger_id,n.root_id)=(r.tenant_id,r.ledger_id,r.root_id)
                      AND n.revision>r.revision)) AS "Value"
            """).SingleAsync(ct);
}
