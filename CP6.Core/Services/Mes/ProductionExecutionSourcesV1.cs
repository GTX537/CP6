using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Entity.DomainModels.Plm;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Mes.MaterialValuesV1;

namespace CP6.Core.Services.Mes;

internal sealed record ProductionEngineeringV1(EngineeringRoutingBodyV1 Routing, EngineeringManufacturingBodyV1 Manufacturing,
    EngineeringCheckOperationInputV1[] Uses, EngineeringSourceRefV1 Relations);
internal sealed record ProductionReleaseV1(Guid ReleaseId, WorkOrderReleaseRootV1 Root, bool Suspended);
internal sealed record ProductionAdmissionV1(ProductionReleaseV1 Release, ResourceClaimReceiptV1[] Claims,
    ProductionEngineeringV1 Engineering)
{
    internal Guid ReleaseId => Release.ReleaseId;
    internal WorkOrderReleaseRootV1 Root => Release.Root;
    internal bool Suspended => Release.Suspended;
}
internal delegate Task<ProductionAdmissionV1> ProductionUpstreamV1(OperationsAccessV1 access,
    ProductionReleaseV1 release, WorkOrderManufacturingSnapshotV1 snapshot, bool admit, CancellationToken ct);

internal sealed class ProductionExecutionSourcesV1(CP6Context db, WorkOrderReleaseOwnerV1 releases,
    ResourceWriteGateV1 resources, QualityPolicyOwnerV1 quality)
{
    internal static async Task<ProductionReleaseV1> Registration(CP6Context db, OperationsAccessV1 access,
        WorkOrderIntakeReceiptV1 receipt, CancellationToken ct)
    {
        var journal = new MainOwnerOperationJournalV1(db);
        var root = receipt.WorkOrderId;
        var binding = await journal.ReadCommitted(WorkOrderReleaseOwnerV1.RootJournal, root, ct) ?? throw Hidden();
        var id = JsonSerializer.Deserialize<Guid>(binding.Result);
        if (binding.Contract != WorkOrderReleaseOwnerV1.RootJournal || binding.State != "COMMITTED" ||
            !binding.Objects.SequenceEqual([root]) || id == Guid.Empty) throw Unavailable();
        if (!MainOwnerOperationJournalV1.Matches(binding, MainOwnerOperationJournalV1.Encode(
                new { OperationId = id, receipt.SnapshotId, receipt.SnapshotDigest }))) throw Unavailable();
        var row = await journal.ReadCommitted(WorkOrderReleaseOwnerV1.ReleaseJournal, id, ct) ?? throw Hidden();
        if (row.Actor != access.ActorId || !row.Objects.Contains(root)) throw Hidden();
        if (row.Contract != WorkOrderReleaseOwnerV1.ReleaseJournal || row.State != "COMMITTED" ||
            row.Input == null || !MainOwnerOperationJournalV1.Matches(row, row.Input) ||
            JsonSerializer.Deserialize<WorkOrderReleaseCommandV1>(row.Input) is not { } command || command.OperationId != id ||
            command.Roots.SingleOrDefault(r => r.RootId == root) is not { } request ||
            JsonSerializer.Deserialize<WorkOrderReleaseReceiptV1>(row.Result) is not { } result || result.OperationId != id ||
            result.Roots.SingleOrDefault(r => r.RootId == root) is not { Lifecycle: "RELEASED",
                ExecutionAdmission: "REQUIRES_CURRENT_ADMISSION" } released ||
            released.SnapshotId != receipt.SnapshotId || released.SnapshotDigest != receipt.SnapshotDigest ||
            released.WorkOrderNo != receipt.WorkOrderNo ||
            !await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_mes_work_order_release_v1.handoffs
                    WHERE tenant_id={db.CurrentTenantId} AND root_id={root} AND snapshot_id={receipt.SnapshotId}
                      AND operation_id={id} AND target='EXEC' AND kind='RELEASED') AS "Value"
                """).SingleAsync(ct)) throw Unavailable();
        var suspended = await journal.ReadCommitted("Main.Mes.WorkOrderRelease.SuspendRoot.v1", root, ct) != null;
        return new(id, request, suspended);
    }

    internal async Task<ProductionAdmissionV1> Read(OperationsAccessV1 access, ProductionReleaseV1 release,
        WorkOrderManufacturingSnapshotV1 snapshot, bool admit, CancellationToken ct)
    {
        var request = release.Root;
        var root = request.RootId;
        if (admit)
        {
            var decision = await releases.HoldCurrentExecutionAsync(db, access, root, release.ReleaseId, ct);
            if (decision.SnapshotId != snapshot.Id || decision.SnapshotDigest != request.SnapshotDigest ||
                decision.Lifecycle != "RELEASED" || decision.ExecutionAdmission != "REQUIRES_CURRENT_ADMISSION")
                throw Error("EXEC_RELEASE_CHANGED");
        }
        var read = await access.SourceAsync(OperationsOwnerV1.Mes, ct);
        if (!admit)
            foreach (var occurrence in request.Occurrences)
                if (await quality.ReadResolutionOriginalAsync(db, read, occurrence.QualityContextDigest, ct) == null)
                    throw Hidden();
        var claims = new List<ResourceClaimReceiptV1>();
        foreach (var occurrence in request.Occurrences.Where(o => o.ResourceClaimId.HasValue))
        {
            var intent = WorkOrderReleaseIdentityV1.Occurrence(root, snapshot.Id, occurrence.OccurrenceId);
            var claim = await resources.ReadClaimWithinOwnerAsync(read, intent, ResourceWriteGateV1.WorkOrderReleasePurpose, ct);
            if (claim.CommandId != occurrence.ResourceClaimId) throw Hidden();
            claims.Add(claim);
        }
        return new(release, claims.ToArray(), Engineering(snapshot));
    }

    // 与 WO 冻结入口读取同一份已签的产出关系和制造原件，不按工序序号或工序代码猜最终工序。
    private ProductionEngineeringV1 Engineering(WorkOrderManufacturingSnapshotV1 snapshot)
    {
        var source = snapshot.Source;
        static T Parse<T>(string json) where T : class =>
            JsonSerializer.Deserialize<T>(json, EngineeringProductStoreV1.Json) ?? throw Unavailable();
        var frozen = Parse<EngineeringBaselineOriginalV1>(snapshot.BaselineOriginal);
        if (frozen.TenantId != db.CurrentTenantId || frozen.EnvironmentId != source.ExpectedScope.EnvironmentId ||
            frozen.EvidenceMode != source.ExpectedScope.EvidenceMode || frozen.Id != source.Baseline.Id ||
            frozen.Version != source.Baseline.Version || frozen.Manifest.Digest != source.TechnicalManifestDigest ||
            frozen.Check.State != "PASS" || frozen.OutputRelations is not { } output ||
            frozen.Check.Command.Operations is not { Length: > 0 } uses) throw Error("EXEC_ENGINEERING_UNPROVEN");
        string Pin(EngineeringSourceRefV1 reference, string schema) =>
            frozen.Check.Sources.FirstOrDefault(p => p.Reference == reference && p.NativeSchema == schema)?.OriginalJson
            ?? throw Error("EXEC_ENGINEERING_UNPROVEN");
        using var document = JsonDocument.Parse(Pin(output, "Main.Plm.EngineeringOutputRelationsSource/1"));
        var relation = Parse<OutputRelationsOriginalV1>(document.RootElement.GetProperty("versionOriginalJson").GetString()!);
        var m = Parse<EngineeringManufacturingStoredV1>(relation.ManufacturingOriginal);
        var route = Parse<EngineeringRoutingStoredV1>(Pin(m.Body.RoutingRef, "cp6_engineering_routing_v1"));
        if (relation.TenantId != frozen.TenantId || relation.EnvironmentId != frozen.EnvironmentId ||
            relation.Id != output.Id || relation.Version != output.Version || m.TenantId != frozen.TenantId ||
            relation.Body.Manufacturing.Id != m.Id || relation.Body.Manufacturing.Version != m.Version ||
            route.TenantId != frozen.TenantId || route.Id != m.Body.RoutingRef.Id || route.Version != m.Body.RoutingRef.Version ||
            !relation.Body.Outputs.Select(o => o.OccurrenceId).Order().SequenceEqual(m.Body.Outputs.Select(o => o.OutputOccurrenceId).Order()))
            throw Error("EXEC_ENGINEERING_UNPROVEN");
        return new(route.Body, m.Body, uses, output);
    }

    internal static void Validate(WorkOrderIntakeReceiptV1 receipt, WorkOrderManufacturingSnapshotV1 s,
        ProductionAdmissionV1 admission)
    {
        var request = admission.Root;
        var eng = admission.Engineering;
        var m = eng.Manufacturing;
        var permit = s.Reservation;
        var source = s.Source;
        static ReleaseUseRef Rel(EngineeringSourceRefV1 r) => new(r.Owner, r.Id, r.Version, r.Digest);
        var route = eng.Routing.Operations.Where(o => o.Applicability == "APPLIES").OrderBy(o => o.SemanticOrder).ToArray();
        if (request.RootId != s.RootId || request.SnapshotId != s.Id || receipt.SnapshotDigest != request.SnapshotDigest ||
            permit.ReservedRoot != s.RootId || permit.ExecutionDigest != receipt.Intent.RequestDigest ||
            permit.ExecutionRequestKey != source.ExecutionRequestKey || permit.Purpose != source.Purpose ||
            permit.ScopeFrom != source.ScopeFrom || permit.ScopeTo != source.ScopeTo || permit.Site != Rel(source.Site) ||
            permit.DispatchId != source.DispatchId || permit.ManifestDigest != source.TechnicalManifestDigest ||
            permit.Baseline != Rel(source.Baseline) || permit.Configuration != Rel(s.Configuration) ||
            permit.Technical.OutputRelations != Rel(eng.Relations) || !Hex(permit.Technical.OutputBindingDigest) ||
            m.SiteRef != source.Site || eng.Routing.SiteRef != source.Site || !Exact(m.RoutingRef, EngineeringRoutingValuesV1.Owner) ||
            route.Length == 0 || !Equal(route, s.Operations.Select(o => o.Operation).ToArray()) ||
            !route.Select(o => o.OccurrenceId).Order().SequenceEqual(request.Occurrences.Select(o => o.OccurrenceId).Order()) ||
            s.Operations.Any(o => o.Routing != m.RoutingRef || o.FrozenUse.Routing != m.RoutingRef ||
                o.FrozenUse.OccurrenceId != o.Operation.OccurrenceId || eng.Uses.Count(u => Equal(u, o.FrozenUse)) != 1) ||
            s.Materials.Any(b => b.Bom != m.MbomRef ||
                !b.OperationOccurrenceIds.Order().SequenceEqual(m.Mappings.Where(x => x.MbomOccurrenceIds.Contains(b.Occurrence.OccurrenceId))
                    .SelectMany(x => x.OperationOccurrenceIds).Distinct().Order())) ||
            m.Outputs.Count(o => o.Role == "PRIMARY") != 1 || m.Outputs.Any(o => o.OutputOccurrenceId == Guid.Empty ||
                o.Role == "PRIMARY" && (o.ProductRef != m.ProductRef ||
                    !route.Any(r => r.OccurrenceId == o.GeneratingOperationOccurrenceId))) ||
            permit.Shares.Length == 0 || permit.Shares.Any(p => !route.Any(r => r.OccurrenceId == p.Limit.OccurrenceId)))
            throw Error("EXEC_ENGINEERING_UNPROVEN");
    }
}
