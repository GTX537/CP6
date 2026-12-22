using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.WmsControl;

namespace CP6.Core.Services.Wms;

// 专业输入按租户、部署环境、仓库和合同读取。URI 只保留在申请里，不参与资格判断。
internal sealed class FeatureSources(CP6Context db, Guid environment)
{
    internal static readonly IReadOnlyDictionary<string, string> RequiredOwners = new Dictionary<string, string>
    {
        ["IDENTITY_INTEGRITY"] = "WMS-IDENTITY",
        ["OWNER_QUALIFICATION"] = "WMS-MASTER-01",
        ["MASTER_ACTION"] = "WMS-MASTER-01",
        ["MASTER_CONDITIONS"] = "WMS-MASTER-01",
        ["DEPLOYMENT_REGISTRATION"] = "DEPLOYMENT",
        ["CLIENT_COMPATIBILITY"] = "WMS-MOBILE",
        ["SINGLE_WRITER"] = "WMS-CTRL-01",
        ["RETENTION_HOLD"] = "RETENTION"
    };
    internal static ControlRef Policy => new(Owner, "WMS-CTRL-DRAIN", "1",
        HashBytes(Oa.ApprovalCanonicalV2.Bytes(new { RequiredOwners, FeatureGate.Writers })));
    private sealed record Row(string Kind, string Owner, Guid Id, long Revision, string Status,
        DateTimeOffset Start, DateTimeOffset End, byte[] Payload, string Digest);

    internal async Task<FeaturePrerequisites> Read(FeatureSnapshot request, CancellationToken ct)
    {
        var warehouse = request.Body.WarehouseCd;
        var rows = await db.Database.SqlQuery<Row>($"""
            SELECT kind AS "Kind",owner AS "Owner",id AS "Id",revision AS "Revision",status AS "Status",
                valid_from AS "Start",valid_until AS "End",payload AS "Payload",digest AS "Digest"
            FROM cp6_wms_ctrl_v3.inputs
            WHERE environment_id={environment} AND tenant_id={db.CurrentTenantId} AND warehouse={warehouse}
              AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned() AND pg_visible_in_snapshot(writer_xid,pg_current_snapshot())
              AND valid_from<=clock_timestamp() AND clock_timestamp()<valid_until
            """).ToListAsync(ct);
        var checks = new List<FeatureProof>();
        var missing = new List<string>();
        MasterActionBinding? binding = null;
        ControlRef? bindingRef = null;
        foreach (var (kind, owner) in RequiredOwners)
        {
            if (kind == "RETENTION_HOLD" && request.Body.TargetValues.ScanRetentionDays >= request.BaseValues.ScanRetentionDays) continue;
            var matches = rows.Where(r => r.Kind == kind).ToArray();
            var row = matches.Length == 1 ? matches[0] : null;
            if (row == null || row.Id == Guid.Empty || row.Owner != owner || row.Status != "SATISFIED"
                || HashBytes(row.Payload) != row.Digest)
            { missing.Add(kind); continue; }
            try
            {
                if (kind=="MASTER_ACTION")
                {
                    var current = await FeatureStore.Warehouse(db,warehouse,ct);
                    var action = DecodeSource<MasterActionBinding>(row.Payload);
                    if (current!=request.Body.WarehouseRef || !action.Matches(environment,db.CurrentTenantId,warehouse,current))
                    { missing.Add(kind); continue; }
                    binding=action;
                    bindingRef=new(owner,row.Id.ToString("D"),row.Revision.ToString(),row.Digest);
                }
                else if (kind=="MASTER_CONDITIONS")
                {
                    if (binding==null || bindingRef==null || !DecodeSource<MasterConditionsOriginal>(row.Payload).Matches(binding,bindingRef))
                    { missing.Add(kind); continue; }
                }
                else
                {
                    var value = DecodeSource<FeatureQualification>(row.Payload);
                    if (!Text(value.Source, 160) || value.Kind != kind || value.ContractVersion != "1" || value.Owner != owner
                        || value.Environment != environment || value.Tenant != db.CurrentTenantId || value.Warehouse != warehouse
                        || kind == "SINGLE_WRITER" && !value.Writers.SequenceEqual(FeatureGate.Writers))
                    { missing.Add(kind); continue; }
                }
            }
            catch (JsonException) { missing.Add(kind); continue; }
            var reference = Reference(row.Id.ToString("D"), row.Revision.ToString(), row, owner);
            checks.Add(new(new(owner, warehouse + "/" + kind, kind.StartsWith("MASTER_") ? "WAREHOUSE_MASTER" : "PREREQUISITE", reference),
                row.Start, row.End, Original(reference, kind, row)));
        }
        var heads = checks.Select(c => c.Head).ToArray();
        var manifest = Reference(warehouse + "/writers", "1", new { environment, db.CurrentTenantId, warehouse,
            FeatureGate.Writers, head = heads.SingleOrDefault(x => x.SubjectKey == warehouse + "/SINGLE_WRITER") });
        var snapshot = Reference(request.ChangeId.ToString("D"), "1", new { request.SnapshotRef, Policy, manifest, heads, missing });
        return new(snapshot, manifest, missing.Count == 0 ? "COMPLETE" : "UNKNOWN", [.. checks], [.. missing], heads,
            checks.Select(x => (DateTimeOffset?)x.ValidUntil).Min());
    }

    private static T DecodeSource<T>(byte[] bytes) where T:class
    {
        var value = JsonSerializer.Deserialize<T>(bytes,Codec) ?? throw new JsonException();
        if (!Bytes(value).AsSpan().SequenceEqual(bytes)) throw new JsonException();
        return value;
    }

    internal static async Task<string[]> Allowed(CP6Context db, UserPermissionContext actor, CancellationToken ct)
    {
        var roles = actor.RoleIds.ToArray();
        var grants = db.WmsRoleScopes.AsNoTracking().Where(x => roles.Contains(x.RoleId) && x.AreaCd == "*");
        var warehouses = db.Warehouses.AsNoTracking().Where(x => !x.IsDeleted);
        if (!roles.Contains(1) && !await grants.AnyAsync(x => x.WarehouseCd == "*", ct))
            warehouses = warehouses.Where(w => grants.Any(g => g.WarehouseCd == w.WarehouseCd));
        return await warehouses.Select(x => x.WarehouseCd).ToArrayAsync(ct);
    }

    internal static async Task RequireActor(CP6Context db, Guid actor, string warehouse, bool reviewer, CancellationToken ct)
    {
        if (!await db.Sys_Users.AsNoTracking().AnyAsync(u => u.Id == actor && u.Enable
                && (u.LockedUntil == null || u.LockedUntil <= DateTime.Now), ct)) throw Hidden();
        var current = await PostgreSqlPermissionReader.ReadAsync(db, actor, ct);
        await RequireAccess(db, current, "wms-mobile", "device-manage", true, ct);
        if (reviewer) await RequireAccess(db, current, "oa-inbox", "approve", true, ct);
        if (!(await Allowed(db, current, ct)).Contains(warehouse)) throw Hidden();
    }
}
