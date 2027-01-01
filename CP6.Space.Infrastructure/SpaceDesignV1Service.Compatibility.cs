using CP6.Core.Persistence;
using CP6.Space.Application;
using CP6.Space.Contracts;
using CP6.Space.Domain;
using Microsoft.EntityFrameworkCore;

namespace CP6.Space.Infrastructure;

public sealed partial class SpaceDesignV1Service
{
    public async Task<SpaceVersionCompatibilityDto> GetVersionCompatibilityAsync(
        Guid versionId, CancellationToken cancellationToken = default)
    {
        EnsureExecutionContext();
        EnsureInternalEditor();
        if (!_context.Database.IsNpgsql() || _writeAuthority is null)
            throw NotFound(SpaceErrorCodes.VersionNotFound, "设计版本");

        // 授权、版本、槽位和冻结原件共用一个可串行化快照。重试时重新核权并重读全部事实。
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var transaction = await SpaceDesignWriteTransaction.BeginAsync(
                    _context, _writeAuthority, cancellationToken, requiredPermission: "space:model:read");
                var row = await (
                    from version in _context.Versions.AsNoTracking()
                    join model in _context.Models.AsNoTracking() on version.ModelId equals model.Id
                    where version.Id == versionId && version.Purpose == SpaceModelVersionPurpose.Production
                    select new { Version = version, Model = model })
                    .SingleOrDefaultAsync(cancellationToken);
                if (row is null)
                    throw NotFound(SpaceErrorCodes.VersionNotFound, "设计版本");
                EnsureReadable(row.Model);
                var gate = await ReadCompatibilityGateAsync(_context, row.Version, row.Model.SiteId, cancellationToken);
                var result = ProjectCompatibility(row.Version, row.Model, gate.State, gate.Binding);
                await SpaceDesignWriteTransaction.CommitAsync(_context, _writeAuthority, transaction, cancellationToken);
                return result;
            }
            catch (Exception error) when (DatabaseFailureClassifier.Classify(error).CanRetryTransaction)
            {
                if (attempt == 3)
                    throw new SpaceProblemException(SpaceErrorCodes.ConcurrencyConflict, 409,
                        "设计版本正在变化，请重新加载。", retryable: true);
            }
        }
    }

    private static SpaceVersionCompatibilityDto ProjectCompatibility(
        SpaceModelVersion version, SpaceModel model, string state, Guid? binding)
    {
        var source = VersionCreationSource(version);
        var code = state switch
        {
            "Frozen" => SpaceFrozenWriteGate.Frozen,
            "Conflict" => "FREEZE_CONFLICT",
            not "Unfrozen" => "FREEZE_UNKNOWN",
            _ when source is "FrozenSourceVersion" or "SourceStopSuccessor" => "NEW_SOURCE_READ_ONLY",
            _ when source is not (SpaceVersionCreationSources.Blank or SpaceVersionCreationSources.PublishedVersion
                or SpaceVersionCreationSources.SystemTemplate or SpaceVersionCreationSources.TenantTemplate)
                => "UNKNOWN_SOURCE",
            _ when version.Status is not (SpaceVersionStatus.Draft or SpaceVersionStatus.Ready) => "VERSION_NOT_EDITABLE",
            _ when model.ActiveDraftVersionId != version.Id => "NOT_ACTIVE_DRAFT",
            _ => "EDITABLE"
        };
        return new(version.Id, model.Id, model.SiteId, version.Status.ToString(), version.ContentRevision,
            source, state, code, binding, model.ActiveDraftVersionId, model.CurrentPublishedVersionId);
    }

    private sealed class CompatibilityGate
    {
        public Guid? Head { get; init; }
        public Guid? Binding { get; init; }
        public bool Pending { get; init; }
        public bool Matches { get; init; }
    }

    private static async Task<(string State, Guid? Binding)> ReadCompatibilityGateAsync(
        SpaceContext db, SpaceModelVersion version, Guid siteId, CancellationToken ct)
    {
        // 不能仅凭头指针或时间戳认定已提交。保存点内本事务所写的绑定也不能披露。
        var gate = await db.Database.SqlQuery<CompatibilityGate>($"""
            SELECT h.binding_id AS "Head", b.binding_id AS "Binding",
              coalesce(b.recorded_xact=pg_current_xact_id_if_assigned(), false)
                OR coalesce(h.writer_xact=pg_current_xact_id_if_assigned(), false) AS "Pending",
              coalesce(b.model_id={version.ModelId} AND b.site_id={siteId} AND b.gate_revision=h.revision
                AND b.content_revision={version.ContentRevision} AND b.content_hash={version.ContentHash}
                AND b.validated_hash={version.ValidatedHash}, false) AS "Matches"
            FROM cp6_space_gate_v1.heads h
            LEFT JOIN cp6_space_gate_v1.bindings b ON b.tenant_id=h.tenant_id AND b.version_id=h.version_id
            WHERE h.tenant_id={db.CurrentTenantId} AND h.version_id={version.Id}
            """).SingleOrDefaultAsync(ct);
        if (gate is null || gate.Pending) return ("Unknown", null);
        if (gate.Head is null && gate.Binding is null) return ("Unfrozen", null);
        if (gate.Head is null || gate.Binding is null) return ("Unknown", null);
        if (!gate.Matches || gate.Head != gate.Binding || gate.Binding == Guid.Empty) return ("Conflict", null);
        return ("Frozen", gate.Binding);
    }
}
