using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using CP6.Core.EFDbContext;
using CP6.Core.Persistence;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Space;
using CP6.Core.Services.Sys;
using CP6.Space.Application;
using CP6.Space.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace CP6.Space.Infrastructure;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SpacePublicationInput(Guid SiteId, Guid ModelId, Guid VersionId,
    [property: JsonRequired] long ExpectedContentRevision, string ExpectedPublishedVersionId,
    PublicationTargetRef TargetDefinitionRef, string ManifestKind);

public sealed record PublicationFilter(string? ObjectType, string? Action, Guid? FloorLogicalId,
    bool BlockingOnly, int Limit, string? Cursor);

public sealed record PublicationIssue(string Code, string Severity, Guid? LogicalId);
public sealed record PublicationItem(int SequenceNo, string ObjectType, Guid LogicalId, Guid? FloorLogicalId,
    string Action, string? BeforeHash, string? AfterHash, string? BeforeCode, string? AfterCode,
    bool MasterChanged, bool GeometryChanged, bool ProvenanceChanged, bool WmsChanged, string ImpactCode,
    string? LegacyPublishVersion, string? SourceLocationVersion, bool? VersionsDiffer, string? SourceState,
    bool Blocking, string[] Problems);

public sealed record PublicationPreview(SpacePublicationInput Input, string PreviewDigest, string ModelRevision,
    string VersionRevision, string WriteGateRevision, string Status, string Purpose, string ContentHash,
    Guid? ValidationRunId, string ValidationStatus, string RuleSetVersion, string AdapterId, string CapabilityHash,
    string? NativePlanHash, string TargetState, int? TargetMembers, int TotalItems, int FilteredItems,
    int TotalIssues, int BlockingCount, bool ProductionEligible, bool DesignEligible,
    PublicationIssue[] Issues, PublicationItem[] Items, string? NextCursor)
{
    public string? PreviewId { get; init; }
    [JsonIgnore] internal PublicationEvidence Evidence { get; init; } = null!;
    public PublicationFrontier SourceFrontier { get; init; } = null!;
    public int? BoundLocations { get; init; }
    public int? ManifestOperations { get; init; }
    public int? MinimumEnvelopeBytes { get; init; }
    public string? ManifestDigest { get; init; }
    public string? MemberManifestDigest { get; init; }
    public bool RequiresSourceApproval => true;
    public bool CanPublish => DesignEligible && !RequiresSourceApproval;
    public string SourceApproval => "REQUIRED";
    public string WmsAdoption => "UNKNOWN";
    public string Runtime => "UNKNOWN";
}

public sealed record PublicationFreezeContext(PublicationReservation Identity, string PreviewDigest, string ContextRef,
    string TargetKey, long ExpectedContentRevision, string ExpectedPublishedVersionId, string ExpectedModelRevision,
    string ExpectedWriteGateRevision)
{
    public string OperationKind => "SOURCE_FREEZE";
    public PublicationApprovalBinding? ApprovalBinding { get; init; }
    public string ContextVersion => "1";
    public bool RequiresSourceApproval => true;
    public bool CanPublish => false;
}

public sealed partial class SpacePublicationFreezeService(SpaceContext space, ISpaceExecutionContext execution,
    ISpaceDesignAccessEvaluator access, ISpaceDesignWriteAuthority authority, IServiceScopeFactory scopes,
    SpaceValidationEngine validation, SpacePublishPlanEngine plans, ISpaceCursorCodec cursors)
{
    private const string Read = "space:model:read";
    private const string Publish = "space:source:publish";
    private const string CursorResource = "space-publication-preview-v1";
    private static SpaceProblemException Hidden() => new("RESOURCE_NOT_FOUND", 404, "找不到该资源。");
    private static SpaceProblemException Invalid() => new("SPACE_PREVIEW_INVALID", 400, "请检查预览参数和每页条数。");
    public static SpaceProblemException Stale() => new("SPACE_PREVIEW_STALE", 412,
        "预览身份、筛选或原件已变化，请重新查看完整预览。", recoveryAction: "restart-preview");
    private static SpaceProblemException Unknown() => new("SPACE_PUBLICATION_UNKNOWN", 503,
        "无法确认发布原件或预留结果，请按设计版查回原编号。", recoveryAction: "lookup-reservation");
    private static string Hash(object value) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value)));

    public Task<PublicationPreview> PreviewAsync(SpacePublicationInput input, PublicationFilter filter,
        string? expectedDigest, CancellationToken ct) => RunAsync(input.VersionId, false, async (scope, native, model, version) =>
        {
            var snapshot = await ComputeAsync(scope, native, model, version, input, false, ct);
            if (expectedDigest != null && expectedDigest != snapshot.PreviewDigest) throw Stale();
            return Page(snapshot, filter);
        }, ct);

    public Task<PublicationReservation> ReservationAsync(Guid versionId, CancellationToken ct) =>
        RunAsync(versionId, false, async (_, native, model, version) =>
            await native.ReadAsync(model.SiteId, model.Id, version.Id, ct) ?? throw Hidden(), ct);

    public Task<PublicationFreezeContext> ReserveAsync(SpacePublicationInput input, string expectedDigest,
        CancellationToken ct) => RunAsync(input.VersionId, true, async (scope, native, model, version) =>
        {
            if (version.Purpose != SpaceModelVersionPurpose.Production)
                throw new SpaceProblemException("SPACE_SCENARIO_NOT_ELIGIBLE", 422, "情景版只能预览，不能预留正式编号。");
            var snapshot = await ComputeAsync(scope, native, model, version, input, true, ct);
            if (snapshot.PreviewDigest != expectedDigest) throw Stale();
            var identity = await native.ReserveAsync(execution.ActorId, model.SiteId, model.Id, version.Id,
                version.ContentRevision, snapshot.PreviewDigest, ct);
            if (identity.Abandoned) throw Stale();
            var target = SpacePublicationParticipant.TargetKey(version.Id);
            var context = SpacePublicationParticipant.ContextRef(execution.TenantId, identity, expectedDigest);
            return new PublicationFreezeContext(identity, expectedDigest, context, target, version.ContentRevision,
                snapshot.Input.ExpectedPublishedVersionId, snapshot.ModelRevision, snapshot.WriteGateRevision)
            {
                ApprovalBinding = snapshot.DesignEligible
                    ? SpacePublicationParticipant.ApprovalBinding(snapshot.Evidence, identity, expectedDigest, snapshot.SourceFrontier)
                    : null
            };
        }, ct);

    private async Task<T> RunAsync<T>(Guid id, bool write,
        Func<IServiceProvider, SpacePublicationParticipant, SpaceModel, SpaceModelVersion, Task<T>> body, CancellationToken ct,
        bool publication = false, bool seal = false, bool delivery = false, bool beforeDeliveryWrite = false)
    {
        if (execution.IsExternal || execution.ActorId == Guid.Empty || execution.TenantId == Guid.Empty ||
            execution.TenantId != space.CurrentTenantId) throw Hidden();
        if (!space.Database.IsNpgsql() || space.Database.CurrentTransaction != null ||
            System.Transactions.Transaction.Current != null || space.ChangeTracker.HasChanges()) throw Unknown();
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var tx = await SpaceDesignWriteTransaction.BeginAsync(space, authority, ct, write ? Publish : null, Read);
                await using var scope = scopes.CreateAsyncScope();
                var services = scope.ServiceProvider;
                services.GetRequiredService<ITenantContext>().CurrentTenantId = execution.TenantId;
                var core = services.GetRequiredService<CP6Context>();
                core.Database.SetDbConnection(space.Database.GetDbConnection(), contextOwnsConnection: false);
                await using var enlist = await core.Database.UseTransactionAsync(tx.GetDbTransaction(), ct);
                var native = services.GetRequiredService<SpacePublicationParticipant>();
                await native.RequireAsync(execution.ActorId, write, ct);
                var versionId = delivery ? await native.VersionForDeliveryAsync(id, ct) :
                    publication ? await native.VersionForPublicationAsync(id, ct) : id;
                var pair = await (from v in space.Versions.AsNoTracking()
                    join m in space.Models.AsNoTracking() on v.ModelId equals m.Id
                    where v.Id == versionId && v.TenantId == execution.TenantId && m.TenantId == execution.TenantId
                    select new { Model = m, Version = v }).SingleOrDefaultAsync(ct) ?? throw Hidden();
                access.EnsureSiteAccess(pair.Model.SiteId, write: false);
                var result = await body(services, native, pair.Model, pair.Version);
                await native.RequireAsync(execution.ActorId, write, ct);
                await SpaceDesignWriteTransaction.CommitAsync(space, authority, tx, ct);
                return result;
            }
            catch (Exception e) when (DatabaseFailureClassifier.Classify(e).SqlState is "40001" or "40P01")
            {
                // 四个并发预留中，首笔回滚后还可能依次遇到其余三笔提交导致的快照冲突。
                if (attempt < (write ? 5 : 4)) continue;
                // 只有登记、续办进入写事务之前的读门能确定本次未办理。提交失答后的查回仍按结果未明处理。
                if (beforeDeliveryWrite) throw new SpaceProblemException("TECHNICAL_RETRY", 503,
                    "读取交付时发生并发冲突，本次未办理。请按原编号和原内容重试。", recoveryAction: "retry-same-request", retryable: true);
                throw seal ? SealUnknown() : Unknown();
            }
            catch (SpaceProblemException e) when (e.StatusCode is 403 or 404) { throw Hidden(); }
            catch (OrderPriceCorrectionException e) when (e.Status is 403 or 404) { throw Hidden(); }
            catch (OrderPriceCorrectionException e) when (seal && e.Status == 409) { throw SealProblem(e); }
            catch (OrderPriceCorrectionException e) when (e is { Status: 422, Message: "SOURCE_LOCATION_VERSION_INVALID" })
            {
                throw new SpaceProblemException(e.Message, 422, "位置源修订无效，请核对来源原件后重新预览。");
            }
            catch (Exception e) when (e is DbException or TimeoutException or CurrentPermissionUnavailableException
                or JsonException or OrderPriceCorrectionException { Status: 503 } ||
                e is InvalidOperationException { Message: "SPACE_WMS_WAREHOUSE_NOT_FOUND" or "SPACE_WMS_LOCATION_CODE_UNSUPPORTED" })
            {
                throw seal ? SealUnknown() : Unknown();
            }
        }
    }

    private async Task<PublicationPreview> ComputeAsync(IServiceProvider services, SpacePublicationParticipant native,
        SpaceModel model, SpaceModelVersion version, SpacePublicationInput input, bool reserve, CancellationToken ct,
        SpaceContext? enlisted = null)
    {
        var context = enlisted ?? space;
        if (model.SiteId != input.SiteId || model.Id != input.ModelId) throw Hidden();
        var target = input.TargetDefinitionRef;
        if (input.ExpectedContentRevision < 0 || input.ManifestKind is not ("FULL_SNAPSHOT" or "DELTA") ||
            target == null || target.WarehouseId == Guid.Empty || target.TargetId == Guid.Empty ||
            target.PrecheckId == Guid.Empty || target.PrecheckId.HasValue != (target.CutDigest != null) ||
            target.CutDigest is { } cut && (cut.Length != 64 || !cut.All(char.IsAsciiHexDigitLower)) ||
            !long.TryParse(target.Version, NumberStyles.None, CultureInfo.InvariantCulture, out var revision) ||
            revision <= 0 || revision.ToString(CultureInfo.InvariantCulture) != target.Version ||
            target.Digest is not { Length: 64 } || !target.Digest.All(char.IsAsciiHexDigitLower)) throw Invalid();
        if (input.ExpectedPublishedVersionId != "INITIAL")
        {
            if (!Guid.TryParseExact(input.ExpectedPublishedVersionId, "D", out var expected) || expected == Guid.Empty)
                throw Invalid();
            input = input with { ExpectedPublishedVersionId = expected.ToString("D") };
        }
        if (version.Status is not (SpaceVersionStatus.Draft or SpaceVersionStatus.Ready) ||
            version.ContentRevision != input.ExpectedContentRevision ||
            (model.CurrentPublishedVersionId?.ToString("D") ?? "INITIAL") != input.ExpectedPublishedVersionId)
            throw Stale();
        if (model.RowVersion is not { Length: 8 } || version.RowVersion is not { Length: 8 }) throw Unknown();
        if (model.CurrentPublishedVersionId is { } current && !await context.Versions.AsNoTracking()
            .AnyAsync(x => x.Id == current && x.ModelId == model.Id && x.Status == SpaceVersionStatus.Published, ct))
            throw Unknown();

        // 能力只取本机适配器。禁止在发布事务中等待远程服务。
        if (services.GetRequiredService<ISpaceWmsAdapter>() is not Cp6SpaceWmsAdapter) throw Unknown();
        var profile = await services.GetRequiredService<ISpaceValidationProfileProvider>()
            .GetProfileAsync(execution.TenantId, model.SiteId, Guid.NewGuid(), ct);
        if (reserve) await native.HoldAsync(model.Id, version.Id, model.SiteId, ct);
        var draft = await new EfSpaceValidationSnapshotReader(context).ReadAsync(model, version, ct);
        var checkedContent = validation.Validate(draft, profile);
        var hash = checkedContent.ContentHash;
        var run = await context.ValidationRuns.AsNoTracking().Where(r => r.ModelVersionId == version.Id &&
            r.ContentRevision == version.ContentRevision && r.ContentHash == hash &&
            r.RuleSetVersion == SpaceValidationRuleSet.Version && r.AdapterId == profile.AdapterId &&
            r.CapabilityHash == profile.CapabilityHash &&
            (r.Status == SpaceValidationStatus.Passed || r.Status == SpaceValidationStatus.Blocked))
            .OrderByDescending(r => r.FinishedAtUtc).ThenByDescending(r => r.Id).FirstOrDefaultAsync(ct);
        var reader = new EfSpacePublishSnapshotReader(context);
        var after = await reader.ReadAsync(version.Id, profile.AdapterId, ct);
        var before = model.CurrentPublishedVersionId is { } published
            ? await reader.ReadAsync(published, profile.AdapterId, ct) : [];
        var plan = run == null ? null : plans.Build(new(version.Id, model.CurrentPublishedVersionId, run.Id,
            run.Status.ToString(), run.BlockingCount, hash, profile.AdapterId, profile.CapabilityHash, after, before));
        var changes = plan?.Items ?? SpacePublishPlanEngine.CompareObjects(before, after);
        var design = await SpacePublicationSnapshot.ReadAsync(context, draft, model, version, profile, hash,
            plan?.PlanHash, input.ManifestKind, changes, ct);
        var evidence = await native.EvidenceAsync(execution.ActorId, design, target, ct);
        var frontier = await native.FrontierAsync(model.Id, ct);
        if (reserve && evidence.Frozen) throw SpaceFrozenWriteGate.Rejected();
        if (reserve && evidence.Unresolved)
            throw new SpaceProblemException("CONTENT_MUTATION_UNRESOLVED", 409, "仍有内容写入结果未知，请先核实。");
        var issues = checkedContent.Issues.Select(x => new PublicationIssue(x.Code, x.Severity.ToString(), x.TargetLogicalId))
            .OrderBy(x => x.LogicalId).ThenBy(x => x.Code, StringComparer.Ordinal).ThenBy(x => x.Severity, StringComparer.Ordinal)
            .ToList();
        void Block(string code) => issues.Add(new(code, "Blocking", null));
        var production = version.Purpose == SpaceModelVersionPurpose.Production;
        if (!production) Block("SCENARIO_NOT_ELIGIBLE");
        if (version.Status != SpaceVersionStatus.Ready) Block("DESIGN_NOT_READY");
        if (model.Mode != SpaceModelMode.DesignV1 || model.CutoverState != SpaceModelCutoverState.DesignV1)
            Block("DESIGN_NOT_ACTIVE");
        if (run is not { Status: SpaceValidationStatus.Passed, BlockingCount: 0 } ||
            version.ContentHash != hash || version.ValidatedHash != hash ||
            version.RuleSetVersion != SpaceValidationRuleSet.Version || version.WmsCapabilityHash != profile.CapabilityHash)
            Block("VALIDATION_NOT_CURRENT");
        if (evidence.Frozen) Block("SOURCE_VERSION_FROZEN");
        if (evidence.Unresolved) Block("CONTENT_MUTATION_UNRESOLVED");
        if (evidence.TargetState != "CURRENT") Block("TARGET_" + evidence.TargetState);
        var members = evidence.Members?.ToHashSet();
        var locationIds = design.Locations.Select(x => x.LogicalId).ToHashSet();
        if (members != null && !members.IsSubsetOf(locationIds)) Block("TARGET_MEMBERS_MISSING");
        if (design.Locations.Length > 2000 || members?.Count > 2000) Block("MANIFEST_TOO_LARGE");
        var global = issues.Where(x => x.LogicalId == null).Select(x => x.Code).ToHashSet();
        foreach (var gap in evidence.Gaps.Where(x => x.LogicalId == null || !locationIds.Contains(x.LogicalId.Value)))
            if (global.Add(gap.Code)) Block(gap.Code);
        var gaps = evidence.Gaps.Where(x => x.LogicalId.HasValue).ToLookup(x => x.LogicalId!.Value, x => x.Code);
        var sources = evidence.Sources.ToDictionary(x => x.LogicalId);
        var blockers = issues.Where(i => i.Severity == "Blocking").Select(i => i.LogicalId).ToHashSet();
        var items = changes.Select(x => Project(x, input.ManifestKind, members, sources, blockers, issues, gaps)).ToArray();
        var modelRevision = Convert.ToBase64String(model.RowVersion);
        var versionRevision = Convert.ToBase64String(version.RowVersion);
        var digest = Hash(new
        {
            format = "space-publication-preview-v1", execution.TenantId, input, modelRevision, versionRevision,
            model.Mode, model.CutoverState, version.Status, version.Purpose, version.BasedOnVersionId, version.VersionNo,
            hash, version.ContentHash, version.ValidatedHash, version.RuleSetVersion, version.WmsCapabilityHash,
            rules = SpaceValidationRuleSet.Version, profile.AdapterId, profile.CapabilityHash, runId = run?.Id,
            validationStatus = run?.Status, planHash = plan?.PlanHash, frontier, evidence, items, issues
        });
        var blocking = issues.Count(x => x.Severity == "Blocking");
        return new(input, digest, modelRevision, versionRevision, evidence.GateRevision.ToString(CultureInfo.InvariantCulture),
            version.Status.ToString(), version.Purpose.ToString(), hash, run?.Id, run?.Status.ToString() ?? "UNKNOWN",
            SpaceValidationRuleSet.Version, profile.AdapterId, profile.CapabilityHash, plan?.PlanHash, evidence.TargetState,
            members?.Count, items.Length, items.Length, issues.Count, blocking, production, blocking == 0,
            issues.ToArray(), items, null)
        {
            Evidence = evidence, SourceFrontier = frontier,
            BoundLocations = members == null ? null : evidence.Sources.Count(x => x.Bound),
            ManifestOperations = evidence.OperationCount,
            MinimumEnvelopeBytes = evidence.MinimumEnvelopeBytes,
            ManifestDigest = evidence.ManifestDigest,
            MemberManifestDigest = evidence.MemberManifestDigest
        };
    }

    private static PublicationItem Project(SpacePublishPlanItem item, string kind, HashSet<Guid>? members,
        Dictionary<Guid, PublicationSource> sources, HashSet<Guid?> blockers, List<PublicationIssue> issues,
        ILookup<Guid, string> gaps)
    {
        var location = item.ObjectType == SpacePublishObjectTypes.Location;
        var source = location ? sources.GetValueOrDefault(item.LogicalId) : null;
        var state = location ? source?.State ?? "UNKNOWN" : null;
        var omitted = item.AfterHash == null;
        var action = omitted ? kind == "DELTA" ? "KEEP" : "REVIEW_REQUIRED" : item.Action;
        var problems = new List<string>();
        if (action == "REVIEW_REQUIRED") problems.Add("MISSING_FROM_SNAPSHOT");
        if (!omitted && item.Blocking) problems.Add(item.ImpactCode);
        if (location && !omitted)
        {
            if (state != "CURRENT") problems.Add("SOURCE_" + state);
            if (members != null && !members.Contains(item.LogicalId)) problems.Add("NOT_IN_TARGET");
        }
        if (location)
            foreach (var gap in gaps[item.LogicalId])
                if (!problems.Contains(gap)) problems.Add(gap);
        foreach (var code in problems) issues.Add(new(code, "Blocking", item.LogicalId));
        return new(item.SequenceNo, item.ObjectType, item.LogicalId, item.FloorLogicalId, action,
            item.BeforeHash, item.AfterHash, item.BeforeCode, item.AfterCode, item.MasterChanged,
            item.GeometryChanged, item.ProvenanceChanged, !omitted && item.WmsChanged, omitted ? action : item.ImpactCode,
            source?.LegacyPublishVersion, source?.SourceLocationVersion,
            source is { LegacyPublishVersion: not null, SourceLocationVersion: not null }
                ? source.LegacyPublishVersion != source.SourceLocationVersion : null,
            state, problems.Count != 0 || blockers.Contains(item.LogicalId), problems.ToArray());
    }

    private PublicationPreview Page(PublicationPreview preview, PublicationFilter filter)
    {
        if (filter.Limit is < 1 or > 200 || filter.FloorLogicalId == Guid.Empty ||
            filter.ObjectType != null && !SpacePublishObjectTypes.All.Contains(filter.ObjectType) ||
            filter.Action is not (null or "KEEP" or "REVIEW_REQUIRED") && !SpacePublishActions.All.Contains(filter.Action))
            throw Invalid();
        var binding = Hash(new { execution.TenantId, execution.ActorId, execution.OrganizationContextId,
            preview.PreviewDigest, filter.ObjectType, filter.Action, filter.FloorLogicalId, filter.BlockingOnly, filter.Limit });
        var offset = 0;
        if (filter.Cursor != null)
        {
            try { offset = cursors.Decode(filter.Cursor, CursorResource, binding).Offset; }
            catch (SpaceProblemException) { throw Stale(); }
        }
        var selected = preview.Items.Where(x =>
            (filter.ObjectType == null || string.Equals(x.ObjectType, filter.ObjectType, StringComparison.OrdinalIgnoreCase)) &&
            (filter.Action == null || string.Equals(x.Action, filter.Action, StringComparison.OrdinalIgnoreCase)) &&
            (filter.FloorLogicalId == null || x.FloorLogicalId == filter.FloorLogicalId) &&
            (!filter.BlockingOnly || x.Blocking)).ToArray();
        if (offset < 0 || offset > selected.Length) throw Stale();
        var items = selected.Skip(offset).Take(filter.Limit).ToArray();
        var next = offset + items.Length;
        return preview with { FilteredItems = selected.Length, Items = items,
            NextCursor = next < selected.Length ? cursors.Encode(new(CursorResource, binding, next)) : null };
    }
}
