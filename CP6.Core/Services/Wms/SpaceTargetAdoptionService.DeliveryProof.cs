using System.Text;
using System.Text.Json;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;
using static CP6.Core.Services.Wms.SpaceAdoptionWireV1;

namespace CP6.Core.Services.Wms;

// 交付只披露当前阶段和可办动作名。办命令需要的步骤、修订及强标签不出仓库。
public sealed record SpaceDeliveryObservationV1(SpaceAdoptionPlanV1 Plan, string Transport, string Check, string State,
    string PostCommit, string? Next, string? Abandon, SpaceAdoptionReceiptV1? Receipt, EngineeringSourceRefV1? Closure,
    string? CommandDisclosure)
{
    public string PrecheckStatus => Receipt != null || Closure != null ? "NOT_REQUIRED" : Check;
    public bool AdmissionGrant => false;
    public string Runtime => "UNPROVEN";
}

internal sealed record SpaceCommandProofV1(Guid OperationId, string Digest);
internal sealed record SpaceDeliveryProofV1(SpaceDeliveryObservationV1 Observation, SpaceCommandProofV1? CommandRef);

public sealed partial class SpaceTargetAdoptionService
{
    // 只读已提交原件。恢复时不得调用 CommandAsync，也不能把运输操作号当成仓库命令号。
    internal async Task<SpaceDeliveryProofV1> ReadDeliveryProofAsync(Guid warehouse, SpaceDeliveryV1 delivery,
        Guid? canonical, SpaceCommandProofV1? bound, Guid? operation, CancellationToken ct)
    {
        var transport = await DeliveryAsync(warehouse, delivery.OperationId, ct);
        var id = transport.Plan.CanonicalId;
        if (id == Guid.Empty || canonical.HasValue && canonical != id) throw Unproven();
        var (envelope, raw) = Decode(delivery);
        return await Run(warehouse, false, async (access, reader, t) =>
        {
            var item = await Disclose(reader, warehouse, id, t);
            var stored = await Store.Delivery(delivery.OperationId, t) ?? throw Unproven();
            var original = await Journal.ReadCommitted("Main.Wms.SpaceAdoption.Receive.v1", delivery.OperationId, t);
            var plan = item.Plan;
            if (stored.Id != id || stored.Alias != delivery.Alias || stored.Check != delivery.PrecheckId ||
                !stored.Raw.AsSpan().SequenceEqual(raw) || original is not { State: "COMMITTED", Contract: "SPACE-DELIVERY/1" } ||
                !Matches(original, raw) || !original.Objects.SequenceEqual([id]) ||
                !original.Result.AsSpan().SequenceEqual(Encode(new { plan.CanonicalId, plan.SemanticDigest, state = "RECEIVED" })) ||
                !Encode(item.Envelope).AsSpan().SequenceEqual(Encode(envelope)) ||
                !Encode(transport.Plan).AsSpan().SequenceEqual(Encode(plan))) throw Unproven();
            var cut = await new SpaceTargetDefinitionStoreV1(db).Precheck(delivery.PrecheckId, null, t);
            if (cut == null || !Encode(item.Cut).AsSpan().SequenceEqual(Encode(cut))) throw Unproven();
            RequireDeliveryPlan(item, delivery);
            var frame = await Open(item, t);
            var command = await DeliveryCommandAsync(access, frame, bound, operation, t);
            if (frame.Decision != null) await RequireDecisionProof(frame, t);
            // 命令证明只核登记。可办动作一律来自持有本次执行意图行锁的最后一次前检。
            var view = await View(reader, frame, null, t, verify: true);
            var disclosure = command == null ? null : command.Personal ? "仅本人按原号查回" : "非本人，不披露";
            return new SpaceDeliveryProofV1(new(plan, view.Transport, view.Check, view.State, view.PostCommit,
                view.Next?.Kind, view.Abandon?.Kind, view.Receipt, view.Closure, disclosure),
                command == null ? null : new(command.OperationId, command.Digest));
        }, ct);
    }

    private sealed record CommandRegistration(Guid OperationId, string Digest, bool Personal);

    private async Task<CommandRegistration?> DeliveryCommandAsync(OperationsAccessV1 access, Frame frame,
        SpaceCommandProofV1? bound, Guid? operation, CancellationToken ct)
    {
        var item = frame.Item;
        var plan = item.Plan;
        var warehouse = plan.WarehouseId;
        var id = plan.CanonicalId;
        if (frame.Intent.State == "OPEN" && operation == null && bound == null) return null;
        // 只向调用方投影编号、摘要和是否本人。指定新号必须本人可读，既有绑定即使换人也须先验真。
        async Task<CommandRegistration> Registration(Guid? number)
        {
            var candidate = number.GetValueOrDefault();
            if (number == Guid.Empty) throw Unproven();
            var row = await db.Database.SqlQuery<CommandRegistration>($"""
                WITH registration AS MATERIALIZED (
                    SELECT operation_id,input_sha256,actor_id,convert_from(input_bytes,'UTF8')::jsonb AS request,
                        convert_from(result_bytes,'UTF8')::jsonb AS result
                    FROM cp6_main_owner_v1.operations
                    WHERE tenant_id={Tenant} AND owner={CommandOwner} AND contract={Contract} AND state='COMMITTED'
                      AND object_ids=ARRAY[{warehouse},{id}] AND xmin IS DISTINCT FROM pg_current_xact_id_if_assigned()::xid
                      AND ({number == null} OR operation_id={candidate})
                      AND input_sha256=encode(sha256(input_bytes),'hex')
                    ORDER BY (actor_id={access.ActorId}) DESC,operation_id LIMIT 1
                )
                SELECT operation_id AS "OperationId",input_sha256 AS "Digest",actor_id={access.ActorId} AS "Personal"
                FROM registration WHERE request->>'OperationId'=operation_id::text
                  AND request->>'CanonicalId'={id.ToString("D")} AND request->>'SemanticDigest'={plan.SemanticDigest}
                  AND result->>'ExecutionId'={item.ExecutionId.ToString("D")} AND result->>'CanonicalId'={id.ToString("D")}
                  AND result->'Step'=request->'Step' AND jsonb_typeof(request->'Step')='object'
                """).SingleOrDefaultAsync(ct);
            if (row == null || row.OperationId == Guid.Empty || !Hash(row.Digest)) throw Unproven();
            return row;
        }

        CommandRegistration? prior = null;
        if (bound != null)
        {
            prior = await Registration(bound.OperationId);
            if (prior.Digest != bound.Digest) throw Unproven();
        }
        var selected = operation != null && operation != prior?.OperationId
            ? await Registration(operation) : prior ?? await Registration(null);
        if (!selected.Personal)
        {
            if (operation != null) throw Unproven();
            return selected;
        }
        var original = await CommandOriginal(access, warehouse, selected.OperationId, ct);
        var entry = await Journal.ReadCommitted(CommandOwner, selected.OperationId, ct);
        if (original == null || original.CanonicalId != id || original.SemanticDigest != plan.SemanticDigest ||
            Digest(Encode(original)) != selected.Digest || entry == null ||
            !entry.Result.AsSpan().SequenceEqual(Encode(new { original.CanonicalId, original.Step, item.ExecutionId })))
            throw Unproven();
        return selected;
    }

    private static void RequireDeliveryPlan(SpaceAdoptionOriginalV1 item, SpaceDeliveryV1 delivery)
    {
        var plan = item.Plan;
        var p = item.Envelope.Publication;
        var cut = item.Cut;
        if (item.ExecutionId == Guid.Empty || item.PublicationId == Guid.Empty || cut.OperationId != delivery.PrecheckId ||
            cut.State != "READY" || cut.Action != "ADOPT" || cut.Definition != p.Definition || cut.TargetId != p.Definition.Id ||
            plan.ConsumerOperationId != delivery.OperationId || plan.PrecheckId != cut.OperationId ||
            plan.WarehouseId != cut.WarehouseId || plan.Site != p.Site || plan.Definition != p.Definition ||
            plan.PublicationRef != p.PublicationRef || plan.PublicationVersion != p.PublicationVersion ||
            plan.Layout != p.Layout || plan.BaseLayout != p.BaseLayout || plan.BaseReceipt != p.BaseReceipt ||
            plan.Kind != p.Kind || plan.RawDigest != delivery.RawDigest || plan.SemanticDigest != Semantic(p, cut) ||
            plan.MemberManifestDigest != item.Envelope.MemberManifestDigest || plan.CutDigest != cut.CutDigest ||
            plan.Members == null || cut.Members == null || plan.Members.Length != cut.Members.Length ||
            !cut.Members.Select(m => m.SourceLocationId).Order().SequenceEqual(p.Members.Order())) throw Unproven();

        var lines = p.Items.ToDictionary(m => m.SourceId);
        var dependencies = p.Dependencies.Select(x => "SOURCE:" + x).ToHashSet(StringComparer.Ordinal);
        for (var i = 0; i < cut.Members.Length; i++)
        {
            var m = cut.Members[i];
            var line = plan.Members[i];
            var creation = m.PlannedCreation;
            var entry = lines.GetValueOrDefault(m.SourceLocationId);
            var change = m.BinNativeEtag == null ? "INSERT" : m.BinVersion == m.SourcePublishRevision ? "CHECK" : "UPDATE";
            if (line == null || line.SourceId != m.SourceLocationId || line.SourceId != m.BinId ||
                line.LocationId != m.OperationalLocationId || line.Mode != m.Mode || line.Mapping != m.MappingDecision ||
                !Ref(line.Mapping, SpaceTargetDefinitionService.MappingOwner) || !Text(line.Code) ||
                line.Revision != m.SourcePublishRevision || line.PlannedCode != creation?.Code ||
                line.Level != creation?.Level || line.ParentId != creation?.ParentLocationId ||
                entry != null && entry.Code != line.Code ||
                entry == null && (p.Kind != "DELTA" || change != "CHECK") ||
                line.Change != change && !(line.Change == "LEGACY" && item.Check == "PARTIAL_LEGACY")) throw Unproven();
            AddMemberDependencies(dependencies, cut.WarehouseId, m, line.Code);
        }
        var deps = dependencies.Order(StringComparer.Ordinal).ToArray();
        if (!deps.SequenceEqual(item.Dependencies) || item.ScopeDigest != Digest(Encode(new
            { Tenant = p.TenantId, p.Site, p.Definition, p.Partition, deps, cut.CutDigest }))) throw Unproven();
    }

    private async Task RequireDecisionProof(Frame frame, CancellationToken ct)
    {
        var item = frame.Item;
        var plan = item.Plan;
        var decision = frame.Decision!;
        var eiDecision = frame.Intent.Decision;
        var reference = decision.Receipt?.Reference ?? decision.Closure;
        var journal = await Journal.ReadCommitted(SpaceAdoptionStoreV1.DecisionOwner, plan.CanonicalId, ct);
        if (eiDecision == null || !Ref(reference, Owner) || reference!.Version != "1" ||
            journal is not { State: "COMMITTED", Contract: "SPACE-DECISION/1" } ||
            !journal.Objects.SequenceEqual([plan.Definition.Id]) ||
            !Matches(journal, Encode(new { item.ExecutionId, plan.SemanticDigest, eiDecision })) ||
            !journal.Result.AsSpan().SequenceEqual(Encode(decision)) ||
            !await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_wms_adoption_v1.decisions
                  WHERE tenant_id={Tenant} AND canonical_id={plan.CanonicalId} AND execution_id={item.ExecutionId}
                    AND target_id={plan.Definition.Id} AND predecessor IS NOT DISTINCT FROM {plan.BaseReceipt}
                    AND state={frame.Intent.State} AND receipt_id={reference.Id}
                    AND recorded_xact IS DISTINCT FROM pg_current_xact_id_if_assigned()) AS "Value"
                """).SingleAsync(ct)) throw Unproven();
        if (decision.Closure != null)
        {
            if (decision.Receipt != null || decision.Closure.Digest != Digest(Encoding.UTF8.GetBytes(eiDecision)))
                throw Unproven();
            return;
        }
        var receipt = decision.Receipt!;
        if (item.Check != "READY" || receipt.CanonicalId != plan.CanonicalId || receipt.ExecutionId != item.ExecutionId ||
            receipt.SemanticDigest != plan.SemanticDigest || receipt.WriteSet?.Length != plan.Members.Length ||
            receipt.WriteSetDigest != Digest(Encode(receipt.WriteSet))) throw Unproven();
        var source = await Journal.ReadCommitted(SpaceBinAdoptionParticipantV1.Owner, item.ExecutionId, ct);
        if (source?.Input == null || !Matches(source, source.Input)) throw Unproven();
        var execution = JsonSerializer.Deserialize<SpaceBinExecutionV1>(source.Input) ?? throw Unproven();
        var digest = receipt.WriteSetDigest;
        if (execution.ExecutionId != item.ExecutionId || execution.CanonicalId != plan.CanonicalId ||
            execution.TenantId != Tenant || execution.PublicationId != item.PublicationId ||
            execution.SemanticDigest != plan.SemanticDigest || !Ref(execution.Protection, SourceOwner) ||
            !Encode(execution.Cut).AsSpan().SequenceEqual(Encode(item.Cut)) ||
            reference.Digest != Digest(Encode(new { plan.CanonicalId, item.ExecutionId, plan.SemanticDigest, digest, execution.Protection })))
            throw Unproven();
        var actual = await Store.ReadWrites(item, ct);
        if (actual.Length != plan.Members.Length || !await db.Database.SqlQuery<bool>($"""
            SELECT count(*)={actual.Length} AND bool_and(m.ordinal BETWEEN 1 AND {actual.Length}
                AND m.location_id::text=a.result->>'LocationId' AND m.mapping=a.result->'Decision'
                AND m.baseline=a.actual AND m.source_revision=(a.actual->>'Version')::bigint) AS "Value"
            FROM cp6_wms_adoption_v1.mappings m JOIN cp6_space_bin_v1.members a USING(tenant_id,ordinal,operation_id,bin_id)
            JOIN cp6_space_bin_v1.batches b USING(tenant_id,execution_id)
            JOIN cp6_wms_adoption_v1.decisions d ON d.tenant_id=b.tenant_id AND d.execution_id=b.execution_id
              AND d.canonical_id=m.canonical_id AND b.writer_xid=d.recorded_xact
            WHERE m.tenant_id={Tenant} AND m.canonical_id={plan.CanonicalId} AND a.execution_id={item.ExecutionId}
            """).SingleAsync(ct)) throw Unproven();
        for (var i = 0; i < actual.Length; i++)
        {
            var line = plan.Members[i];
            var write = actual[i];
            var m = item.Cut.Members[i];
            if (write != receipt.WriteSet[i] || write.SourceId != line.SourceId || write.LocationId != line.LocationId ||
                write.OperationId != line.Mapping.Id || write.Action != line.Change || !Hash(write.BinDigest) ||
                !Hash(write.NativeDigest) || string.IsNullOrWhiteSpace(write.LocationEtag) ||
                (line.Mode == "CREATE" ? write.Effect != "CREATED_QUARANTINED_DRAFT" :
                    write.Effect != "REUSED_EXISTING" || write.LocationEtag != m.OperationalPredecessor?.LocationEtag))
                throw Unproven();
        }
    }
}
