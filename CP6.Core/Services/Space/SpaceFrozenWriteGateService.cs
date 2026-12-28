using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Core.Services.Space;

// 仅供同事务的源发布参加者使用。预留身份不代表发布、批准、WMS 采纳或 current 晋升。
internal sealed record SpaceFreezeInputV1(Guid TenantId, Guid SiteId, Guid ModelId, Guid VersionId,
    long ContentRevision, string ContentHash, string Rules, string CapabilityHash, long WriteGateRevision,
    Guid OperationId, Guid PublicationId, long PublicationVersion, Guid[] TargetIds, string ManifestDigest);

internal sealed record SpaceFrozenBindingV1(Guid BindingId, Guid VersionId, long ContentRevision,
    string ContentHash, long WriteGateRevision, Guid PublicationId, long PublicationVersion, string ManifestDigest);

internal sealed class SpaceFrozenWriteGateService(CP6Context db, OperationsOwnerV1 owner)
{
    private const string Owner = "Main.Space.FrozenBinding.v1";
    private const string Contract = "SPACE-FROZEN-BINDING/1";
    private Guid Tenant => db.CurrentTenantId;
    private static OrderPriceCorrectionException Hidden() => new("SPACE_VERSION_NOT_FOUND", 404);
    private static OrderPriceCorrectionException Pending() => new("CONTENT_MUTATION_UNRESOLVED", 409);

    internal Task<SpaceFrozenBindingV1> FreezeAsync(SpaceFreezeInputV1 command, CancellationToken ct = default)
    {
        var input = OperationsOwnerV1.Freeze(command);
        return EngineeringIterationService.RetrySerialization(async () =>
        {
            try
            {
                return await owner.ExecuteAsync(OperationsOwnerV1.PhysicalSite, "query", true,
                    (access, token) => FreezeOwnedAsync(access, input, token), ct);
            }
            catch (OrderPriceCorrectionException e) when (e.Status is 403 or 404 || e.Message == "PHYSICAL_SITE_UNAVAILABLE")
            {
                throw Hidden();
            }
        }, ct);
    }

    private async Task RequireAsync(Guid actor, string action, CancellationToken ct)
    {
        var current = await PostgreSqlPermissionReader.ReadAsync(db, actor, ct);
        if (!current.ActionKeys.Contains("space:" + action) ||
            !await (from a in db.Sys_MenuActions.AsNoTracking() join m in db.Sys_Menus on a.MenuId equals m.MenuId
                where m.Enable && m.MenuKey == "space" && a.ActionCode == action select a).AnyAsync(ct))
            throw Hidden();
    }

    private sealed class Snapshot
    {
        public Guid? Current { get; init; }
        public Guid? Active { get; init; }
        public long Revision { get; init; }
        public Guid? Binding { get; init; }
        public bool CurrentWrite { get; init; }
        public bool Ready { get; init; }
    }

    private Task<Snapshot?> ReadAsync(SpaceFreezeInputV1 c, CancellationToken ct) =>
        db.Database.SqlQuery<Snapshot>($"""
            SELECT m."CurrentPublishedVersionId" AS "Current",m."ActiveDraftVersionId" AS "Active",
              h.revision AS "Revision",h.binding_id AS "Binding",
              coalesce(h.writer_xact=pg_current_xact_id_if_assigned(),false) AS "CurrentWrite",
              coalesce(d."Purpose"=0 AND d."Status"=2 AND d."ContentRevision"={c.ContentRevision}
                AND d."ContentHash"={c.ContentHash} AND d."ValidatedHash"=d."ContentHash"
                AND d."RuleSetVersion"={c.Rules} AND d."WmsCapabilityHash"={c.CapabilityHash}
                AND m."Mode"=1 AND m."CutoverState"=5,false) AS "Ready"
            FROM public."Space_ModelVersion" d
            JOIN public."Space_Model" m ON m."TenantId"=d."TenantId" AND m."Id"=d."ModelId"
            JOIN cp6_space_gate_v1.heads h ON h.tenant_id=d."TenantId" AND h.version_id=d."Id"
            WHERE d."TenantId"={Tenant} AND d."Id"={c.VersionId} AND m."Id"={c.ModelId}
              AND m."SiteId"={c.SiteId} AND NOT d."IsDeleted" AND NOT m."IsDeleted"
            """).SingleOrDefaultAsync(ct);

    private async Task RequireResolvedAsync(Guid version, CancellationToken ct)
    {
        if (await HasUnresolvedAsync(version, ct)) throw Pending();
    }

    internal Task<bool> HasUnresolvedAsync(Guid version, CancellationToken ct)
    {
        // 排队、领取及独立解析不是写入决定。历史尝试中的未知不能因租约接管或耗尽而消失。
        return db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM public."Space_ElementCommandBatch"
                WHERE "TenantId"={Tenant} AND "ModelVersionId"={version} AND "ResponseJson" IS NULL)
              OR EXISTS(SELECT FROM public."Space_GenerationRun" r
                LEFT JOIN public."Space_Job" j ON j."TenantId"=r."TenantId" AND j."Id"=r."ApplyJobId"
                WHERE r."TenantId"={Tenant} AND r."ModelVersionId"={version}
                  AND (r."FailureCode"='SPACE_AI_APPLY_RESULT_UNKNOWN'
                    OR r."ApplyJobId" IS NOT NULL AND (j."Id" IS NULL OR j."Status"=2 OR r."Status"=6))
                  AND NOT EXISTS(SELECT FROM public."Space_ElementCommandBatch" b
                    WHERE b."TenantId"=r."TenantId" AND b."ModelVersionId"=r."ModelVersionId"
                      AND b."Id"=r."ApplyCommandBatchId" AND b."AppliedBy"=j."RequestedBy"
                      AND b."FloorLogicalId"=r."TargetFloorLogicalId" AND b."RequestHash"=r."ApplyPlanHash"
                      AND b."ResponseJson" IS NOT NULL AND b."ResultVersionContentRevision" IS NOT NULL))
              OR EXISTS(SELECT FROM cp6_space_gate_v1.job_inputs i
                JOIN public."Space_Job" j ON j."TenantId"=i.tenant_id AND j."Id"=i.job_id
                WHERE i.tenant_id={Tenant} AND i.version_id={version} AND j."Status"<>2
                  AND (j."LastErrorCode" IN ('SPACE_ARTIFACT_COMMIT_UNKNOWN','SPACE_AI_APPLY_RESULT_UNKNOWN') OR EXISTS (
                    SELECT FROM public."Space_JobAttempt" a WHERE a."TenantId"=i.tenant_id AND a."JobId"=i.job_id
                      AND a."ErrorCode" IN ('SPACE_ARTIFACT_COMMIT_UNKNOWN','SPACE_AI_APPLY_RESULT_UNKNOWN')))) AS "Value"
            """).SingleAsync(ct);
    }

    // 两条冻结路径共用事务登记。回滚到保存点会同时撤销行锁、lock_xact 和目标锁登记。
    internal async Task HoldRootsAsync(Guid site, Guid model, Guid version, CancellationToken ct)
    {
        var held = await db.Database.SqlQuery<bool?>($"""
            SELECT writer_xact IS NOT DISTINCT FROM pg_current_xact_id() AS "Value"
            FROM cp6_space_gate_v1.heads WHERE tenant_id={Tenant} AND version_id={version}
                AND lock_xact=pg_current_xact_id()
            """).SingleOrDefaultAsync(ct);
        if (held == true) throw Pending();
        if (held == false) return;
        await SpaceSourceIdentityService.HoldTargetAsync(db, ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT FROM public."Space_Model" WHERE "TenantId"={Tenant} AND "Id"={model}
                AND "SiteId"={site} AND NOT "IsDeleted" FOR UPDATE;
            SELECT FROM public."Space_ModelVersion" WHERE "TenantId"={Tenant} AND "Id"={version}
                AND "ModelId"={model} AND NOT "IsDeleted" FOR UPDATE;
            UPDATE cp6_space_gate_v1.heads SET lock_xact=pg_current_xact_id()
              WHERE tenant_id={Tenant} AND version_id={version} AND lock_xact IS DISTINCT FROM pg_current_xact_id()
            """, ct);
    }

    internal async Task<SpaceFrozenBindingV1> FreezeOwnedAsync(OperationsAccessV1 access, SpaceFreezeInputV1 c,
        CancellationToken ct)
    {
        access.RequireLocationTransaction(db, write: true);
        if (!owner.Owns(db) || c.TenantId != Tenant || c.OperationId == Guid.Empty || c.VersionId == Guid.Empty)
            throw Hidden();
        await RequireAsync(access.ActorId, "model:read", ct);
        var original = new MainOwnerOperationJournalV1(db);
        var bytes = Encode(c);
        var objects = new[] { c.SiteId, c.ModelId, c.VersionId };
        var prior = await original.Read(Owner, c.OperationId, ct);
        if (prior != null)
        {
            await PhysicalSiteIdentityReaderV1.ReadOwnedAsync(db, access, c.SiteId, ct, forWmsTargetAdoption: true);
            if (prior.Actor != access.ActorId || prior.Contract != Contract || prior.State != "COMMITTED"
                || !prior.Objects.SequenceEqual(objects)) throw Hidden();
            var committed = await db.Database.SqlQuery<bool?>($"""
                SELECT recorded_xact IS DISTINCT FROM pg_current_xact_id_if_assigned() AS "Value"
                FROM cp6_space_gate_v1.bindings WHERE tenant_id={Tenant} AND site_id={c.SiteId}
                  AND model_id={c.ModelId} AND version_id={c.VersionId} AND operation_id={c.OperationId}
                """).SingleOrDefaultAsync(ct);
            if (committed == null) throw Hidden();
            if (!committed.Value) throw Pending();
            if (!Matches(prior, bytes)) throw new OrderPriceCorrectionException("ORIGINAL_OPERATION_INPUT_CONFLICT", 409);
            return JsonSerializer.Deserialize<SpaceFrozenBindingV1>(prior.Result) ?? throw Hidden();
        }

        await RequireAsync(access.ActorId, "model:publish", ct);
        if (c.PublicationId == Guid.Empty || c.PublicationVersion < 1 || c.TargetIds is not { Length: > 0 }
            || c.TargetIds.Contains(Guid.Empty) || c.TargetIds.Distinct().Count() != c.TargetIds.Length
            || c.ManifestDigest is not { Length: 64 } || !c.ManifestDigest.All(char.IsAsciiHexDigitLower)
            || string.IsNullOrWhiteSpace(c.Rules) || string.IsNullOrWhiteSpace(c.CapabilityHash))
            throw new OrderPriceCorrectionException("SPACE_FREEZE_INPUT_INVALID", 422);
        await HoldRootsAsync(c.SiteId, c.ModelId, c.VersionId, ct);
        await PhysicalSiteIdentityReaderV1.ReadOwnedAsync(db, access, c.SiteId, ct, forWmsTargetAdoption: true);
        var row = await ReadAsync(c, ct) ?? throw Hidden();
        if (row.CurrentWrite) throw Pending();
        if (row.Binding != null) throw new OrderPriceCorrectionException("SOURCE_VERSION_FROZEN", 409);
        await RequireResolvedAsync(c.VersionId, ct);
        if (!row.Ready || row.Revision != c.WriteGateRevision || row.Revision == long.MaxValue)
            throw new OrderPriceCorrectionException("SPACE_GATE_STALE", 409);
        var result = new SpaceFrozenBindingV1(Guid.NewGuid(), c.VersionId, c.ContentRevision, c.ContentHash,
            checked(row.Revision + 1), c.PublicationId, c.PublicationVersion, c.ManifestDigest);
        await original.Store(Owner, Contract, c.OperationId, access.ActorId, bytes, result, objects,
            new { c.SiteId, c.VersionId, c.WriteGateRevision, c.ManifestDigest, result.BindingId, c.PublicationId }, ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_space_gate_v1.bindings(tenant_id,version_id,model_id,site_id,binding_id,operation_id,
              gate_revision,content_revision,content_hash,validated_hash,rules,capability_hash,previous_current,
              publication_id,publication_version,target_ids,manifest_digest)
            VALUES({Tenant},{c.VersionId},{c.ModelId},{c.SiteId},{result.BindingId},{c.OperationId},
              {result.WriteGateRevision},{c.ContentRevision},{c.ContentHash},{c.ContentHash},{c.Rules},{c.CapabilityHash},
              {row.Current},{c.PublicationId},{c.PublicationVersion},{c.TargetIds},{c.ManifestDigest})
            """, ct);
        if (row.Active == c.VersionId && await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE public."Space_Model" SET "ActiveDraftVersionId"=NULL WHERE "TenantId"={Tenant}
              AND "Id"={c.ModelId} AND "SiteId"={c.SiteId} AND "ActiveDraftVersionId"={c.VersionId}
            """, ct) != 1) throw new OrderPriceCorrectionException("SPACE_GATE_STALE", 409);

        access.AtCommit(async token =>
        {
            await RequireAsync(access.ActorId, "model:read", token);
            await RequireAsync(access.ActorId, "model:publish", token);
            var final = await ReadAsync(c, token);
            if (final is not { Ready: true } || final.Binding != result.BindingId || final.Current != row.Current
                || final.Revision != result.WriteGateRevision || final.Active == c.VersionId
                || await original.Read(Owner, c.OperationId, token) is not { State: "COMMITTED" } saved
                || !Matches(saved, bytes)) throw Pending();
            await RequireResolvedAsync(c.VersionId, token);
        });
        return result;
    }
}
