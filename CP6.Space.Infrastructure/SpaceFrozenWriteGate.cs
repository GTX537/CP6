using CP6.Space.Application;
using CP6.Space.Contracts;
using CP6.Space.Domain;
using Microsoft.EntityFrameworkCore;

namespace CP6.Space.Infrastructure;

internal static class SpaceFrozenWriteGate
{
    internal const string Frozen = "SOURCE_VERSION_FROZEN";
    internal static SpaceProblemException Rejected() =>
        new(Frozen, 409, "该设计版本已永久冻结，请保留本地修改并选择可编辑草稿。");

    // 提前判定用于保留原拒绝原因和原键重放。数据库触发器负责覆盖真正的写点。
    internal static async Task<bool> IsFrozenAsync(SpaceContext db, Guid version, CancellationToken ct)
    {
        if (!db.Database.IsNpgsql()) return false;
        return await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (SELECT FROM cp6_space_gate_v1.heads
              WHERE tenant_id={db.CurrentTenantId} AND version_id={version} AND binding_id IS NOT NULL) AS "Value"
            """).SingleAsync(ct);
    }

    internal static async Task CheckAsync(SpaceContext db, Guid version, CancellationToken ct)
    {
        if (await IsFrozenAsync(db, version, ct)) throw Rejected();
    }

    internal static async Task<bool> FrozenReplayAsync(SpaceContext db, Guid version,
        ISpaceDesignWriteAuthority? authority, CancellationToken ct)
    {
        if (!await IsFrozenAsync(db, version, ct)) return false;
        if (authority is null || db.Database.CurrentTransaction == null) throw Rejected();
        try
        {
            await authority.AuthorizeAsync(db, "space:model:read", ct);
        }
        catch (SpaceProblemException error) when (error.StatusCode == 403)
        {
            throw new SpaceProblemException(SpaceErrorCodes.VersionNotFound, 404, "Space version was not found.",
                recoveryAction: "reload-resource");
        }
        return true;
    }

    internal static Task DiscloseAsync(SpaceContext db, Guid version,
        ISpaceDesignWriteAuthority? authority, CancellationToken ct) =>
        ReadFrozenAsync<object>(db, version, authority, null, ct);

    // 冻结分支在同一披露事务内核实当前读权、原对象与站点，再查原键并复核会话。
    internal static async Task<T?> ReadFrozenAsync<T>(SpaceContext db, Guid version,
        ISpaceDesignWriteAuthority? authority, Func<Task<T>>? readResult, CancellationToken ct) where T : class
    {
        if (!await IsFrozenAsync(db, version, ct)) return null;
        await using var read = db.Database.CurrentTransaction == null
            ? await db.Database.BeginTransactionAsync(ct) : null;
        await FrozenReplayAsync(db, version, authority, ct);
        var result = readResult is null ? null : await readResult();
        await authority!.ConfirmSessionAsync(db, ct);
        if (read != null) await read.CommitAsync(ct);
        return result;
    }

    internal static Task<SpaceModel?> SourceModelAsync(SpaceContext db, Guid versionId, Guid sourceId,
        IQueryable<SpaceModelSource> sources, CancellationToken ct) =>
        (from source in sources.AsNoTracking()
         join version in db.Versions.AsNoTracking() on source.ModelVersionId equals version.Id
         join model in db.Models.AsNoTracking() on version.ModelId equals model.Id
         where version.Id == versionId && source.Id == sourceId
         select model).SingleOrDefaultAsync(ct);

    internal static async Task CheckWorkerAsync(SpaceContext db, SpaceJob job, Guid version,
        CancellationToken ct)
    {
        if (!db.Database.IsNpgsql()) return;
        if (db.Database.CurrentTransaction == null || job.TenantId != db.CurrentTenantId)
            throw new SpaceJobLeaseLostException("设计作业未持有当前租户事务。");
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_space_gate_v1.heads SET lock_xact=pg_current_xact_id()
            WHERE tenant_id={job.TenantId} AND version_id={version}
              AND lock_xact IS DISTINCT FROM pg_current_xact_id()
            """, ct);
        if (await IsFrozenAsync(db, version, ct))
            throw new SpaceJobProcessingException(SpaceJobFailureKind.Input, Frozen, "源版本已冻结，作业不得回写。");
        var pinned = await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_space_gate_v1.job_inputs i
              JOIN cp6_space_gate_v1.heads h USING(tenant_id,version_id)
              WHERE i.tenant_id={job.TenantId} AND i.version_id={version} AND i.job_id={job.Id}
              AND i.actor_id={job.RequestedBy} AND i.input_hash={job.InputHash} AND i.subject_id={job.SubjectId}
              AND i.job_type={(short)job.JobType} AND h.revision=i.gate_revision AND h.binding_id IS NULL) AS "Value"
            """).SingleAsync(ct);
        if (!pinned)
            throw new SpaceJobProcessingException(SpaceJobFailureKind.Input, "SPACE_GATE_STALE", "作业原输入或版本写入资格已变化。");
    }
}
