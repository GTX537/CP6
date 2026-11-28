using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Entity.DomainModels.Mes;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Plm.EngineeringProductValuesV1;

namespace CP6.Core.Services.Plm;

public sealed partial class EngineeringBomOwnerV1
{
    public Task<EngineeringBomResultV1> DecideMaterialsAsync(BomMaterialDecisionV1 input, CancellationToken ct = default)
    {
        if (input == null || input.OperationId == Guid.Empty || input.ExpectedEtag == Guid.Empty
            || input.Action is not ("APPROVE" or "PIN") || input.WorkOrderId == Guid.Empty
            || (input.Action == "PIN") != input.WorkOrderId.HasValue || (input.Action == "PIN") != (input.Options != null))
            throw Error("BOM_MATERIAL_COMMAND_INVALID", 400);
        var command = OperationsOwnerV1.Freeze(input);
        EngineeringBomValuesV1.Ref(command.Bom);
        EngineeringRoutingValuesV1.Text(command.Reason);
        if (command.Options != null) ConfigurationRuleValuesV1.Options(command.Options);
        if (command.Replaces != null)
        {
            if (command.Action != "APPROVE" || command.Replaces.Length > 1000 || command.Replaces.Distinct().Count() != command.Replaces.Length)
                throw Error("BOM_MATERIAL_SUPERSESSION_INVALID", 400);
            foreach (var prior in command.Replaces) EngineeringBomValuesV1.Ref(prior);
        }
        var journal = new MainOwnerOperationJournalV1(db);
        var bytes = MainOwnerOperationJournalV1.Encode(command);
        MainOwnerOperationJournalV1.Original? original = null;
        var action = command.Action == "PIN" ? "query" : "edit";
        return Authority.ExecuteAsync(OperationsOwnerV1.EngineeringBom, action, true, async (access, token) =>
        {
            var boms = new EngineeringBomStoreV1(db);
            await boms.Fence(true, token);
            if (original != null) return await Disclose(access, boms, original, command.OperationId, bytes, token);
            await access.RequireEngineeringBom(command.Bom.Id, token);
            var bom = await Observe(access, await boms.Read(command.Bom.Id, Revision(command.Bom.Version), token), token);
            if (bom.Reference != command.Bom || bom.Etag != command.ExpectedEtag) throw Error("BOM_VERSION_CHANGED", 412);
            var store = new EngineeringBomMaterialStoreV1(db);
            await store.Fence(token);
            var scope = bom.Body.MaterialScope ?? throw Error("BOM_MATERIAL_SCOPE_REQUIRED", 422);
            var approval = await store.Approval(bom.Reference, token);
            if (command.WorkOrderId is Guid order)
                await PinMaterials(access, boms, store, bom, scope, approval, command, order, token);
            else
                await ApproveMaterials(access, boms, store, bom, scope, approval, command, token);
            var result = new EngineeringBomResultV1(command.OperationId, command.WorkOrderId.HasValue ? "BOM_MATERIAL_PIN" : "BOM_MATERIAL_APPROVAL",
                bom.Reference.Id, bom.Reference.Version, bom.Reference.Digest, command.WorkOrderId);
            Guid[] objects = command.WorkOrderId is Guid workId ? [result.ObjectId, workId] : [result.ObjectId];
            await journal.Store(EngineeringBomValuesV1.Owner, Contract, command.OperationId, access.ActorId, bytes,
                result, objects, new { command.Action, command.Reason, bom.Reference, command.WorkOrderId, scope.Rule }, token);
            return result;
        }, ct, actionAtFence: async token =>
        {
            original = await journal.Read(EngineeringBomValuesV1.Owner, command.OperationId, token);
            return original == null ? action : "query";
        });
    }

    private async Task PinMaterials(OperationsAccessV1 access, EngineeringBomStoreV1 boms, EngineeringBomMaterialStoreV1 store,
        EngineeringBomSnapshotV1 bom, BomMaterialScopeV1 scope, BomMaterialApprovalV1? approval, BomMaterialDecisionV1 command,
        Guid order, CancellationToken token)
    {
        var work = await ReadMaterialOrder(access, order, true, token);
        if (await store.Pin(order, token) != null) throw Error("BOM_WORK_ORDER_ALREADY_FIXED", 409);
        if (approval == null) throw Error("BOM_MATERIAL_APPROVAL_REQUIRED", 422);
        if (work.Status is not (WorkOrderStatus.Draft or WorkOrderStatus.Confirmed)) throw Error("BOM_WORK_ORDER_STATE_CHANGED", 409);
        var product = await CommercialProductIdentityReader.ReadOwnedAsync(db,
            await access.SourceAsync(OperationsOwnerV1.Product, token), scope.BusinessProduct.Id, null, token);
        if (product.Reference != scope.BusinessProduct || product.ProductCode != work.ProductCd)
            throw Error("BOM_WORK_ORDER_PRODUCT_MISMATCH", 422);
        var evidence = await MaterialEvidence(access, bom, token);
        if (!EngineeringProductStoreV1.Encode(evidence).AsSpan().SequenceEqual(EngineeringProductStoreV1.Encode(approval.Occurrences)))
            throw Error("BOM_MATERIAL_EVIDENCE_CHANGED", 412);
        var newerScopes = new List<BomMaterialScopeV1>();
        foreach (var version in await store.OtherApprovals(bom.Reference, true, token))
            newerScopes.Add((await boms.Read(bom.Reference.Id, version, token)).Body.MaterialScope
                ?? throw Error("BOM_MATERIAL_ORIGINAL_UNAVAILABLE", 503));
        void CheckWindow(DateTimeOffset at)
        {
            if (!Matches(scope, work, command.Options!, at)) throw Error("BOM_MATERIAL_OUT_OF_SCOPE", 422);
            if (newerScopes.Any(next => next.BusinessProduct.Id == scope.BusinessProduct.Id && Matches(next, work, command.Options!, at)))
                throw Error("BOM_MATERIAL_SUCCESSOR_APPLIES", 412);
        }
        var at = DateTimeOffset.UtcNow;
        CheckWindow(at);
        await store.AddPin(new(db.CurrentTenantId, order, work.WorkOrderNo, command.OperationId, at, command.Options!, approval), token);
        access.AtCommit(_ => { CheckWindow(DateTimeOffset.UtcNow); return Task.CompletedTask; });
    }

    private async Task ApproveMaterials(OperationsAccessV1 access, EngineeringBomStoreV1 boms, EngineeringBomMaterialStoreV1 store,
        EngineeringBomSnapshotV1 bom, BomMaterialScopeV1 scope, BomMaterialApprovalV1? approval, BomMaterialDecisionV1 command,
        CancellationToken token)
    {
        var reader = await access.SourceAsync(OperationsOwnerV1.EngineeringBom, token);
        await reader.RequireEngineeringBom(bom.Reference.Id, token);
        reader.AtCommit(t => reader.RequireEngineeringBom(bom.Reference.Id, t));
        var decider = await access.ActionAsync(OperationsOwnerV1.ConfigurationRule, "approve", token);
        await decider.RequireConfigurationRule(scope.Rule.Id, token);
        decider.AtCommit(t => decider.RequireConfigurationRule(scope.Rule.Id, t));
        if (!bom.IsCurrent) throw Error("BOM_VERSION_CHANGED", 412);
        if (approval != null) throw Error("BOM_MATERIAL_ALREADY_APPROVED", 409);
        var overlapping = new HashSet<EngineeringSourceRefV1>();
        foreach (var version in await store.OtherApprovals(bom.Reference, false, token))
        {
            var prior = await boms.Read(bom.Reference.Id, version, token);
            var priorScope = prior.Body.MaterialScope ?? throw Error("BOM_MATERIAL_ORIGINAL_UNAVAILABLE", 503);
            if (priorScope.BusinessProduct.Id == scope.BusinessProduct.Id && priorScope.WorkOrderBaseCode == scope.WorkOrderBaseCode
                && priorScope.CustomerCode == scope.CustomerCode
                && SameOptions(priorScope.Options, scope.Options)
                && EngineeringBomValuesV1.MaterialTime(priorScope.ValidFrom) < EngineeringBomValuesV1.MaterialTime(scope.ValidTo)
                && EngineeringBomValuesV1.MaterialTime(scope.ValidFrom) < EngineeringBomValuesV1.MaterialTime(priorScope.ValidTo))
            {
                await Observe(access, prior, token);
                var priorDecider = await access.ActionAsync(OperationsOwnerV1.ConfigurationRule, "approve", token);
                await priorDecider.RequireConfigurationRule(priorScope.Rule.Id, token);
                priorDecider.AtCommit(t => priorDecider.RequireConfigurationRule(priorScope.Rule.Id, t));
                overlapping.Add(prior.Reference);
            }
        }
        if (!overlapping.SetEquals(command.Replaces ?? [])) throw Error("BOM_MATERIAL_SCOPE_CONFLICT", 409);
        var evidence = await MaterialEvidence(access, bom, token);
        await store.AddApproval(new(db.CurrentTenantId, bom.Reference, command.OperationId, access.ActorId,
            command.Reason, DateTimeOffset.UtcNow, evidence, command.Replaces ?? []), token);
    }

    internal static bool Matches(BomMaterialScopeV1 scope, WorkOrder work, EngineeringOptionV1[] options, DateTimeOffset at) =>
        scope.WorkOrderBaseCode == work.BaseCd && scope.CustomerCode == work.CustomerCd &&
        EngineeringBomValuesV1.MaterialTime(scope.ValidFrom) <= at && at < EngineeringBomValuesV1.MaterialTime(scope.ValidTo) &&
        SameOptions(scope.Options, options);

    private static bool SameOptions(EngineeringOptionV1[] left, EngineeringOptionV1[] right) =>
        left.Length == right.Length && left.All(required => right.Any(value => ConfigurationRuleValuesV1.Same(value, required)));

    private static async Task<WorkOrder> ReadMaterialOrder(OperationsAccessV1 root, Guid id, bool write, CancellationToken ct)
    {
        var access = await root.SourceAsync(OperationsOwnerV1.Mes, ct);
        var order = await access.WorkOrders().SingleOrDefaultAsync(w => w.Id == id, ct) ?? throw Error("OBJECT_FORBIDDEN", 403);
        access.AtCommit(t => access.RequireWorkOrder(order.WorkOrderNo, false, t));
        if (write)
        {
            var editor = await root.ActionAsync(OperationsOwnerV1.Mes, "edit", ct);
            await editor.RequireWorkOrder(order.WorkOrderNo, false, ct);
            editor.AtCommit(t => editor.RequireWorkOrder(order.WorkOrderNo, false, t));
        }
        return order;
    }

    private async Task DiscloseMaterialDecision(OperationsAccessV1 access, EngineeringBomStoreV1 boms, EngineeringBomSnapshotV1 bom,
        EngineeringBomResultV1 result, CancellationToken ct)
    {
        var store = new EngineeringBomMaterialStoreV1(db);
        await store.Fence(ct);
        var approval = await store.Approval(bom.Reference, ct) ?? throw Error("BOM_MATERIAL_ORIGINAL_UNAVAILABLE", 503);
        await AuthorizeApproval(access, boms, approval, ct);
        if (result.Kind == "BOM_MATERIAL_APPROVAL" && result.WorkOrderId == null && result.OperationId == approval.OperationId) return;
        if (result.Kind == "BOM_MATERIAL_PIN" && result.WorkOrderId is Guid id)
        {
            await ReadMaterialOrder(access, id, false, ct);
            var pin = await store.Pin(id, ct);
            if (pin?.OperationId == result.OperationId && pin.BomId == bom.Reference.Id && pin.Revision == Revision(bom.Reference.Version)) return;
        }
        throw Error("BOM_MATERIAL_ORIGINAL_UNAVAILABLE", 503);
    }

    public Task<BomMaterialApprovalV1?> MaterialApprovalAsync(Guid id, string version, CancellationToken ct = default) =>
        Authority.ExecuteAsync(OperationsOwnerV1.EngineeringBom, "query", false, async (access, token) =>
        {
            var boms = new EngineeringBomStoreV1(db); await boms.Fence(false, token);
            await access.RequireEngineeringBom(id, token);
            var bom = await Observe(access, await boms.Read(id, Revision(version), token), token);
            var store = new EngineeringBomMaterialStoreV1(db); await store.Fence(token);
            var value = await store.Approval(bom.Reference, token);
            if (value != null) await AuthorizeApproval(access, boms, value, token);
            return value;
        }, ct);

    public Task<BomWorkOrderMaterialRefV1?> WorkOrderMaterialsAsync(Guid id, CancellationToken ct = default) =>
        Authority.ExecuteAsync(OperationsOwnerV1.EngineeringBom, "query", false, async (access, token) =>
        {
            var order = await ReadMaterialOrder(access, id, false, token);
            var boms = new EngineeringBomStoreV1(db); await boms.Fence(false, token);
            var store = new EngineeringBomMaterialStoreV1(db); await store.Fence(token);
            var pin = await store.Pin(id, token);
            if (pin == null) return null;
            await access.RequireEngineeringBom(pin.BomId, token);
            var bom = await Observe(access, await boms.Read(pin.BomId, pin.Revision, token), token);
            var evidence = await store.Approval(bom.Reference, token) ?? throw Error("BOM_MATERIAL_ORIGINAL_UNAVAILABLE", 503);
            await AuthorizeApproval(access, boms, evidence, token);
            var options = JsonSerializer.Deserialize<EngineeringOptionV1[]>(pin.Options, EngineeringProductStoreV1.Json)
                ?? throw Error("BOM_MATERIAL_ORIGINAL_UNAVAILABLE", 503);
            return new BomWorkOrderMaterialRefV1(db.CurrentTenantId, order.Id, pin.WorkOrderNo, pin.OperationId, pin.FixedAt, options, evidence);
        }, ct);
}
