using System.Globalization;
using System.Text.Json.Serialization;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Core.Services.Space;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PublicationTargetRef(Guid WarehouseId, Guid TargetId, string Version, string Digest);

public sealed record PublicationSource(Guid LogicalId, string? LegacyPublishVersion, string? SourceLocationVersion,
    string State, string NativeStamp, string? ObservationStamp);

public sealed record PublicationEvidence(string TargetState, Guid[]? Members, PublicationSource[] Sources,
    long GateRevision, bool Frozen, bool Unresolved);

public sealed record PublicationReservation(Guid VersionId, Guid PublicationId, string PublicationRef,
    string PublicationVersion, Guid ReservationRef, string ReservationVersion, bool Abandoned);

public sealed partial class SpaceSourceIdentityService
{
    // 仅投影设计差异需要的两个号。映射和原始定位不得经由预览扩大可见范围。
    internal async Task<PublicationSource[]> PublicationSourcesAsync(OperationsAccessV1 access, Guid site,
        Guid[] ids, CancellationToken ct)
    {
        access.RequirePhysicalSiteSourceAccess(db);
        var reference = await SiteAsync(access, site, ct);
        var rows = await Rows(db, Tenant, site, null, ids).ToArrayAsync(ct);
        var latest = await LatestAsync(site, ids, ct);
        var result = new List<PublicationSource>();
        foreach (var row in rows)
        {
            var current = Project(row, reference);
            latest.TryGetValue(current.SourceLocationId, out var item);
            if (item != null) await DiscloseAsync(access, item, ct);
            var state = item == null || Positive(item.SourceLocationRevision) == null ? "UNKNOWN" :
                SameNative(current, item) ? "CURRENT" : "STALE";
            result.Add(new(current.SourceLocationId, current.PublishVersion, item?.SourceLocationRevision,
                state, Digest(Encode(current)), item == null ? null : Digest(Encode(item))));
        }
        return result.ToArray();
    }
}

// 只参加 Space 已开启的原生事务，提交与最终会话检查由外层负责。
public sealed class SpacePublicationParticipant(CP6Context db, OperationsOwnerV1 owner, SpaceTargetDefinitionService targets)
{
    private const string Owner = "Main.Space.PublicationReservation.v1";
    private const string Contract = "SPACE-PUBLICATION-RESERVATION/1";
    private Guid Tenant => db.CurrentTenantId;
    private static OrderPriceCorrectionException Hidden() => new("RESOURCE_NOT_FOUND", 404);
    private static OrderPriceCorrectionException Unknown() => new("SPACE_PUBLICATION_UNKNOWN", 503);

    public async Task RequireAsync(Guid actor, bool write, CancellationToken ct)
    {
        if (!db.Database.IsNpgsql() || db.Database.CurrentTransaction == null || !owner.Owns(db) ||
            actor == Guid.Empty || Tenant == Guid.Empty) throw Unknown();
        var current = await PostgreSqlPermissionReader.ReadAsync(db, actor, ct);
        var actions = await (from a in db.Sys_MenuActions.AsNoTracking()
            join m in db.Sys_Menus on a.MenuId equals m.MenuId
            join g in db.Sys_RoleActions on new { a.TenantId, a.MenuId, a.ActionCode } equals new { g.TenantId, g.MenuId, g.ActionCode }
            where m.MenuKey == "space" && m.Enable && a.TenantId == Tenant && current.RoleIds.Contains(g.RoleId)
            select new { a.MenuId, a.ActionCode }).ToArrayAsync(ct);
        if (!actions.Any(x => x.ActionCode == "model:read") ||
            write && !actions.Any(x => x.MenuId == 900 && x.ActionCode == "source:publish")) throw Hidden();
    }

    public async Task HoldAsync(Guid model, Guid version, Guid site, CancellationToken ct)
    {
        await SpaceSourceIdentityService.HoldTargetAsync(db, ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT FROM public."Space_Model" WHERE "TenantId"={Tenant} AND "Id"={model} AND "SiteId"={site} FOR SHARE;
            SELECT FROM public."Space_ModelVersion" WHERE "TenantId"={Tenant} AND "Id"={version} AND "ModelId"={model} FOR SHARE;
            SELECT FROM cp6_space_gate_v1.heads WHERE tenant_id={Tenant} AND version_id={version} FOR SHARE
            """, ct);
    }

    public async Task<PublicationEvidence> EvidenceAsync(Guid actor, Guid site, Guid version, PublicationTargetRef target,
        Guid[] ids, CancellationToken ct)
    {
        var gate = await db.Database.SqlQuery<Gate>($"""
            SELECT revision AS "Revision", binding_id IS NOT NULL AS "Frozen",
              coalesce(writer_xact=pg_current_xact_id_if_assigned(),false) AS "LocalWrite"
            FROM cp6_space_gate_v1.heads WHERE tenant_id={Tenant} AND version_id={version}
            """).SingleOrDefaultAsync(ct) ?? throw Unknown();
        var unresolved = gate.LocalWrite || await new SpaceFrozenWriteGateService(db, owner).HasUnresolvedAsync(version, ct);
        var targetState = "UNKNOWN";
        Guid[]? members = null;
        PublicationSource[] sources = [];
        try
        {
            // 设计读权只允许诊断。额外的源和 WMS 原件仍要通过各自的普通读门。
            var authority = await owner.AuthorityAsync(OperationsOwnerV1.PhysicalSite, "query", ct);
            var access = new OperationsAccessV1(db, owner, authority);
            if (access.ActorId != actor) throw Hidden();
            var reader = await targets.OpenAdoptionReader(access, target.WarehouseId, ct);
            var reference = new EngineeringSourceRefV1(SpaceTargetDefinitionService.DefinitionOwner,
                target.TargetId, target.Version, target.Digest);
            var definition = await reader.Definition(reference, ct);
            if (definition.SiteId != site) throw Hidden();
            var latest = await new SpaceTargetDefinitionStoreV1(db).Definition(target.TargetId, null, ct);
            var observations = await new SpaceSourceIdentityService(db, owner, targets)
                .PublicationSourcesAsync(access, site, ids, ct);
            await owner.ValidateFinalAuthorityAsync(access, actor, ct);
            targetState = latest?.Definition == reference ? "CURRENT" : "STALE";
            members = definition.MemberIds;
            sources = observations;
        }
        catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404)
        {
            // 目标不可见或来源不完整时，只保留模型自己的诊断，不能泄漏受限成员。
        }
        return new(targetState, members, sources, gate.Revision, gate.Frozen, unresolved);
    }

    private sealed record Gate(long Revision, bool Frozen, bool LocalWrite);
    private sealed record Stored(Guid Publication, string Reference, long Revision, Guid Reservation, bool Abandoned,
        bool Committed, long Content, string Digest, Guid Actor);

    public async Task<PublicationReservation?> ReadAsync(Guid site, Guid model, Guid version, CancellationToken ct)
    {
        var row = await db.Database.SqlQuery<Stored>($"""
            SELECT publication_id AS "Publication",publication_ref AS "Reference",publication_version AS "Revision",
              reservation_id AS "Reservation",abandoned_at IS NOT NULL AS "Abandoned",
              recorded_xact IS DISTINCT FROM pg_current_xact_id_if_assigned() AS "Committed",
              content_revision AS "Content",preview_digest AS "Digest",actor_id AS "Actor"
            FROM cp6_space_publication_v1.reservations
            WHERE tenant_id={Tenant} AND site_id={site} AND model_id={model} AND version_id={version}
            """).SingleOrDefaultAsync(ct);
        if (row == null) return null;
        if (!row.Committed) throw Unknown();
        var identity = new PublicationReservation(version, row.Publication, row.Reference,
            row.Revision.ToString(CultureInfo.InvariantCulture), row.Reservation, "1", false);
        var journal = await new MainOwnerOperationJournalV1(db).Read(Owner, row.Reservation, ct);
        if (journal is not { State: "COMMITTED", Contract: Contract } || journal.Actor != row.Actor ||
            !journal.Objects.SequenceEqual([site, model, version]) || !journal.Result.SequenceEqual(Encode(identity)) ||
            !Matches(journal, Encode(new { site, model, version, content = row.Content, digest = row.Digest }))) throw Unknown();
        return identity with { Abandoned = row.Abandoned };
    }

    public async Task<PublicationReservation> ReserveAsync(Guid actor, Guid site, Guid model, Guid version,
        long content, string digest, CancellationToken ct)
    {
        await RequireAsync(actor, true, ct);
        var existing = await ReadAsync(site, model, version, ct);
        if (existing != null) return existing;
        var id = Guid.NewGuid();
        var identity = new PublicationReservation(version, id, $"space:{id:D}", "1", Guid.NewGuid(), "1", false);
        var count = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_space_publication_v1.reservations
              (tenant_id,model_id,site_id,version_id,publication_id,reservation_id,actor_id,content_revision,preview_digest)
            SELECT {Tenant},{model},{site},{version},{id},{identity.ReservationRef},{actor},{content},{digest}
              FROM public."Space_ModelVersion" v JOIN public."Space_Model" m
                ON m."TenantId"=v."TenantId" AND m."Id"=v."ModelId"
              JOIN cp6_space_gate_v1.heads h ON h.tenant_id=v."TenantId" AND h.version_id=v."Id"
              WHERE v."TenantId"={Tenant} AND v."Id"={version} AND m."Id"={model} AND m."SiteId"={site}
                AND NOT v."IsDeleted" AND NOT m."IsDeleted" AND v."Status" IN (0,2) AND v."Purpose"=0
                AND v."ContentRevision"={content} AND h.binding_id IS NULL
            ON CONFLICT (tenant_id,version_id) DO NOTHING
            """, ct);
        if (count != 1) throw Unknown();
        await new MainOwnerOperationJournalV1(db).Store(Owner, Contract, identity.ReservationRef, actor,
            Encode(new { site, model, version, content, digest }), identity, [site, model, version],
            new { site, model, version, content, digest, identity.PublicationId, identity.ReservationRef }, ct);
        return identity;
    }
}
