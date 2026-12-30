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
public sealed record PublicationTargetRef(Guid WarehouseId, Guid TargetId, string Version, string Digest)
{
    public Guid? PrecheckId { get; init; }
    public string? CutDigest { get; init; }
}

public sealed record PublicationSource(Guid LogicalId, string? LegacyPublishVersion, string? SourceLocationVersion,
    string State, string NativeStamp, string? ObservationStamp)
{
    internal VersionItemBinding? Binding { get; init; }
    public bool Bound => Binding != null;
}

public sealed record PublicationEvidence(string TargetState, Guid[]? Members, PublicationSource[] Sources,
    long GateRevision, bool Frozen, bool Unresolved)
{
    internal PublicationManifest? Candidate { get; init; }
    public PublicationGap[] Gaps { get; init; } = [];
    public string? EvidenceDigest { get; init; }
    public string? SnapshotDigest => Candidate?.SnapshotDigest;
    public string? ManifestDigest => Candidate?.ManifestDigest;
    public string? MemberManifestDigest => Candidate?.MemberManifestDigest;
    public int? MinimumEnvelopeBytes => Candidate?.MinimumEnvelopeBytes;
    public int? OperationCount => Candidate?.Items.Length;
}

public sealed record PublicationReservation(Guid VersionId, Guid PublicationId, string PublicationRef,
    string PublicationVersion, Guid ReservationRef, string ReservationVersion, bool Abandoned);

// 仅内部可信来源可限定模拟空间。正式宿主没有沙箱，不得消费模拟前驱。
internal interface IPublicationSandbox
{
    Guid? SandboxId { get; }
}

// 预览和查回借用 Space 事务，封存由 Main Owner 持有唯一写根。参加者均不自行提交。
public sealed partial class SpacePublicationParticipant(CP6Context db, OperationsOwnerV1 owner, SpaceTargetDefinitionService targets,
    ScopeAuthorizationFenceV1 scope, IPublicationApprovalSource approvals)
{
    private const string Owner = "Main.Space.PublicationReservation.v1";
    private const string Contract = "SPACE-PUBLICATION-RESERVATION/1";
    private Guid Tenant => db.CurrentTenantId;
    private Guid? SandboxId => (approvals as IPublicationSandbox)?.SandboxId;
    private static OrderPriceCorrectionException Hidden() => new("RESOURCE_NOT_FOUND", 404);
    private static OrderPriceCorrectionException Unknown() => new("SPACE_PUBLICATION_UNKNOWN", 503);

    public async Task RequireAsync(Guid actor, bool write, CancellationToken ct, bool seal = false)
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
            write && !actions.Any(x => x.MenuId == 900 && x.ActionCode == "source:publish") ||
            seal && !actions.Any(x => x.MenuId == 900 && x.ActionCode == "model:publish")) throw Hidden();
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

    public async Task<PublicationEvidence> EvidenceAsync(Guid actor, PublicationDesign design, PublicationTargetRef target,
        CancellationToken ct)
    {
        if (design.TenantId != Tenant) throw Hidden();
        var version = design.VersionId;
        var gate = await db.Database.SqlQuery<Gate>($"""
            SELECT revision AS "Revision", binding_id IS NOT NULL AS "Frozen",
              coalesce(writer_xact=pg_current_xact_id_if_assigned(),false) AS "LocalWrite"
            FROM cp6_space_gate_v1.heads WHERE tenant_id={Tenant} AND version_id={version}
            """).SingleOrDefaultAsync(ct) ?? throw Unknown();
        var unresolved = gate.LocalWrite || await new SpaceFrozenWriteGateService(db, owner).HasUnresolvedAsync(version, ct);
        var hidden = new PublicationEvidence("UNKNOWN", null, [], gate.Revision, gate.Frozen, unresolved);
        try
        {
            // 设计读权只允许诊断。额外的源和 WMS 原件仍要通过各自的普通读门。
            var authority = await owner.AuthorityAsync(OperationsOwnerV1.PhysicalSite, "query", ct);
            var access = new OperationsAccessV1(db, owner, authority);
            if (access.ActorId != actor) throw Hidden();
            var reader = await targets.OpenAdoptionReader(access, target.WarehouseId, ct);
            var store = new SpaceTargetDefinitionStoreV1(db);
            // 无前检的预览只诊断可串行化快照，不判断截点当前性。预留和封存已在写根先取目标锁。
            if (target.PrecheckId.HasValue) await store.Hold(ct);
            var reference = new EngineeringSourceRefV1(SpaceTargetDefinitionService.DefinitionOwner,
                target.TargetId, target.Version, target.Digest);
            var definition = await reader.Definition(reference, ct);
            if (definition.SiteId != design.SiteId) throw Hidden();
            var latest = await store.Definition(target.TargetId, null, ct);
            if (latest != null && latest.Definition != reference) await reader.Definition(latest.Definition, ct);
            SpaceTargetPrecheckV1? cut = null;
            if (target.PrecheckId is { } operation)
            {
                cut = await store.Precheck(operation, null, ct) ?? throw Hidden();
                if (cut.OperationId != operation || cut.WarehouseId != target.WarehouseId || cut.TargetId != target.TargetId)
                    throw Hidden();
                if (cut.Definition != reference) await reader.Definition(cut.Definition, ct);
            }
            var exact = cut is { Action: "ADOPT", State: "READY" } && cut.Definition == reference &&
                cut.CutDigest == target.CutDigest && SpaceAdoptionWireV1.Hash(cut.CutDigest);
            var current = exact && await reader.Current(cut!, ct) && !await HasLocalTargetChangeAsync(target.TargetId, ct);
            var observations = await new SpaceSourceIdentityService(db, owner, targets)
                .PublicationSourcesAsync(access, design, current ? cut : null, ct);
            var prior = current ? await PredecessorAsync(reader, definition, ct) : null;
            var assessment = current
                ? PublicationManifest.Assess(design, definition, cut!, reader.WarehouseCode,
                    observations.Select(x => x.Binding).OfType<VersionItemBinding>().ToArray(), prior)
                : new PublicationAssessment([new(cut == null ? "TARGET_PRECHECK_MISSING" :
                    exact ? "TARGET_PRECHECK_STALE" : "TARGET_PRECHECK_INVALID")]);
            if (current)
            {
                var conflicts = await BinConflictsAsync(design, reader.WarehouseCode, ct);
                if (conflicts.Length != 0) assessment = new(assessment.Gaps.Union(conflicts).ToArray());
            }
            await owner.ValidateFinalAuthorityAsync(access, actor, ct);
            return new(latest?.Definition == reference ? "CURRENT" : "STALE", definition.MemberIds, observations,
                gate.Revision, gate.Frozen, unresolved)
            {
                Candidate = gate.Frozen || unresolved ? null : assessment.Candidate,
                Gaps = assessment.Gaps,
                EvidenceDigest = Digest(Encode(new { definition, cut, prior, reader.WarehouseCode }))
            };
        }
        catch (OrderPriceCorrectionException error) when (error.Status is 403 or 404 || error.Message == "PHYSICAL_SITE_UNAVAILABLE")
        {
            // 目标不可见或来源不完整时，只保留模型自己的诊断，不能泄漏受限成员。
            return hidden;
        }
    }

    // 各原件读者都会排除本事务记录。若本事务已经推进目标，不得把被遮住的头当作旧版或首次发布。
    private Task<bool> HasLocalTargetChangeAsync(Guid target, CancellationToken ct) =>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS (
                SELECT FROM cp6_wms_space_target_v1.definitions
                WHERE tenant_id={Tenant} AND target_id={target} AND recorded_xact=pg_current_xact_id_if_assigned()
                UNION ALL SELECT FROM cp6_wms_adoption_v1.decisions
                WHERE tenant_id={Tenant} AND target_id={target} AND state='APPLIED'
                    AND recorded_xact=pg_current_xact_id_if_assigned()
            ) AS "Value"
            """).SingleAsync(ct);

    private async Task<PublicationGap[]> BinConflictsAsync(PublicationDesign design, string warehouse, CancellationToken ct)
    {
        // 必须在全仓读门和 Current 的原生表锁内查找。只报告本设计的冲突项，不返回其他持码对象。
        var rows = design.Locations.Where(x => x.AfterHash != null && x.Code != null).ToArray();
        var codes = rows.Select(x => x.Code!).Distinct(StringComparer.Ordinal).ToArray();
        var ids = rows.Select(x => x.LogicalId).ToArray();
        var bins = await db.WmsBins.AsNoTracking().Where(b => b.TenantId == Tenant && b.WarehouseCd == warehouse &&
                (ids.Contains(b.Id) || codes.Contains(b.LocationCode)))
            .Select(b => new { b.Id, b.LocationCode }).ToArrayAsync(ct);
        var byCode = bins.ToLookup(b => b.LocationCode, StringComparer.Ordinal);
        var byId = bins.ToDictionary(b => b.Id);
        return rows.Where(x => byCode[x.Code!].Any(b => b.Id != x.LogicalId) ||
                byId.TryGetValue(x.LogicalId, out var bin) && bin.LocationCode != x.Code)
            .Select(x => new PublicationGap("SOURCE_CODE_CONFLICT", x.LogicalId)).ToArray();
    }

    private async Task<PublicationBase?> PredecessorAsync(SpaceTargetDefinitionService.AdoptionReader reader,
        SpaceTargetDefinitionV1 definition, CancellationToken ct)
    {
        var store = new SpaceAdoptionStoreV1(db);
        var head = await store.Current(definition.TargetId, ct);
        if (head == null) return null;
        if (!scope.Owns(db) || !scope.HasDeploymentEnvironment) throw Unknown();
        var seen = new HashSet<Guid>();
        var retained = new Dictionary<Guid, SpaceManifestItemV1>();
        PublicationBase? result = null;
        string? expectedLayout = null;
        // DELTA 的未列项必须能沿同一目标的已提交回执还原。缺链不能退回 INITIAL。
        while (true)
        {
            if (!seen.Add(head.ReceiptId)) throw Unknown();
            var prior = await store.Load(definition.WarehouseId, head.CanonicalId, ct);
            var plan = prior.Plan;
            var p = prior.Envelope.Publication;
            if (p.TenantId != Tenant || prior.Space.EnvironmentId != scope.EnvironmentId ||
                SandboxId == Guid.Empty || prior.Space.SandboxScopeId != SandboxId ||
                prior.Space.Mode != (SandboxId == null ? "PRODUCTION" : "SIMULATION") ||
                prior.WarehouseCode != reader.WarehouseCode || plan.WarehouseId != definition.WarehouseId ||
                plan.Definition.Id != definition.TargetId || plan.Site.Id != definition.SiteId) throw Hidden();
            await reader.Definition(plan.Definition, ct);
            await reader.Locations(plan.Members.Select(x => x.LocationId).ToArray(), ct);
            var receipt = (await store.Decision(head.CanonicalId, ct))?.Receipt;
            if (receipt == null || receipt.Reference.Id != head.ReceiptId || receipt.CanonicalId != head.CanonicalId ||
                receipt.ExecutionId != prior.ExecutionId || receipt.SemanticDigest != plan.SemanticDigest ||
                !SpaceAdoptionWireV1.Ref(receipt.Reference, SpaceAdoptionWireV1.Owner) ||
                p.System != PublicationWire.SystemName || p.Namespace != PublicationWire.Namespace ||
                p.Definition != plan.Definition || p.Site != plan.Site || p.Layout != plan.Layout ||
                p.BaseReceipt != plan.BaseReceipt || p.BaseLayout != plan.BaseLayout ||
                expectedLayout != null && p.Layout != expectedLayout || prior.Envelope != SpaceAdoptionWireV1.Source(p))
                throw Unknown();
            result ??= new(p.Layout, receipt.Reference, p.Members, []);
            foreach (var line in p.Items) retained.TryAdd(line.SourceId, line);
            if (p.Kind == "FULL_SNAPSHOT" || result.Members.All(retained.ContainsKey)) break;
            if (p.Kind != "DELTA" || p.BaseReceipt is not { } previous) throw Unknown();
            expectedLayout = p.BaseLayout;
            var canonical = await db.Database.SqlQuery<Guid>($"""
                SELECT canonical_id AS "Value" FROM cp6_wms_adoption_v1.decisions
                WHERE tenant_id={Tenant} AND target_id={definition.TargetId} AND receipt_id={previous}
                  AND state='APPLIED' AND recorded_xact IS DISTINCT FROM pg_current_xact_id_if_assigned()
                """).SingleOrDefaultAsync(ct);
            if (canonical == Guid.Empty) throw Unknown();
            head = new(canonical, previous);
        }
        return result with { Items = retained.Values.OrderBy(x => x.SourceId).ToArray() };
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
