using System.Text.Json.Serialization;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Pur;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Wms;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record IqcCycleInputV1(long Revision, string ContentDigest);
public sealed record IqcCycleCheckV1(string State, string? Reason, IqcTaskReceiptV1? Receipt);

// 逐槽事实与任务同一份只追加原件。旧测量保持原引用，新槽只改变关联位置。
internal sealed record IqcCycleV1(long Number, Guid Root, IqcReassessmentReceiptV1 Approval,
    EngineeringSourceRefV1 Authority, EngineeringSourceRefV1 Rule, string HeadDigest,
    GoodsReceiptRangeResolutionV1 Range, IqcDecisionV1 Previous, IqcSlotEntryV1[] Reuse,
    DateTimeOffset From, DateTimeOffset Until,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IqcSlotEntryV1[]? Pending = null)
{
    internal IEnumerable<IqcSlotEntryV1> Inherited() => Reuse.Concat(Pending ?? []);
}

internal static class IqcCycleStoreV1
{
    internal static IqcFrozenTaskV1 Successor(IqcFrozenTaskV1 task, IqcReassessmentVersionV1 approved,
        PurchaseQualityBasisV1 commercial, Guid id, Guid actor)
    {
        var basis = approved.Basis;
        var context = basis.Context;
        var selection = approved.Input.Lines;
        if (approved.Receipt.TaskId != task.Id || approved.Receipt.State != "APPROVED" ||
            !IqcInspectionOwnerV1.ReassessmentLines(task, basis).Matches(selection) ||
            !QualityEffectCoordinatesV1.Covers(task.Context.CanonicalRanges, context.CanonicalRanges) ||
            !QualityEffectCoordinatesV1.Covers(task.Context.LocalRanges, context.LocalRanges) ||
            basis.Range.ChangedAt <= (task.Cycle?.Range.ChangedAt ?? 1) ||
            basis.Range.Physical.PhysicalRoot != task.StockRoot || basis.InboundRequest != task.InboundRequest ||
            context.FamilyId != task.Context.FamilyId || basis.Range.Part != task.Part || basis.Range.Receipt != task.Receipt)
            throw new OrderPriceCorrectionException("IQC_REASSESSMENT_CHANGED", 409);
        var old = basis.Snapshot.SlotEntries.ToDictionary(s => s.Slot.Id);
        var selected = selection.Old.Where(s => s.NewSlot != null).ToDictionary(s => s.NewSlot!.Value);
        var slots = basis.Slots.ToDictionary(s => s.Id);
        IqcSlotEntryV1[] Selected(string action) => selection.New.Where(n => n.Action == action)
            .Select(n => old[n.OldSlot!.Value] with
            {
                Slot = slots[n.Slot], RetestFailures = selected[n.Slot].RetestFailures
            }).ToArray();
        var pending = Selected("CARRY_PENDING");
        var scope = context.Binding.Scope;
        var cycle = new IqcCycleV1(checked((task.Cycle?.Number ?? 1) + 1), task.Cycle?.Root ?? task.Id,
            approved.Receipt, approved.Authority, basis.ReuseRule, basis.HeadDigest, basis.Range, basis.PreviousDecision,
            Selected("REUSE"), commercial.ValidFrom > scope.From ? commercial.ValidFrom : scope.From,
            commercial.ValidTo < scope.Until ? commercial.ValidTo : scope.Until, pending.Length == 0 ? null : pending);
        var local = QualityPolicyRules.Ranges(context.LocalRanges);
        return task with
        {
            Id = id, Actor = actor, Quantity = QualityEffectCoordinatesV1.Text(local.Sum(r => r.To - r.From)),
            ScopeTag = basis.Range.ScopeTag, Context = context, Policy = basis.Policy, Program = basis.Program,
            BaseSlots = basis.Slots, Cycle = cycle
        };
    }

    internal static async Task CheckTime(CP6Context db, IqcCycleV1 cycle, CancellationToken ct)
    {
        var now = await db.Database.SqlQueryRaw<DateTimeOffset>(
            "SELECT pg_catalog.clock_timestamp() AS \"Value\"").SingleAsync(ct);
        if (now < cycle.From || now >= cycle.Until)
            throw new OrderPriceCorrectionException("IQC_CYCLE_EXPIRED", 409);
    }

    internal static Task<bool> Staged(CP6Context db, IqcFrozenTaskV1 task, CancellationToken ct) =>
        db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_wms_iqc_v1.tasks
                WHERE tenant_id={db.CurrentTenantId} AND environment_id={task.Environment}
                AND receipt_id={task.Receipt} AND part_id={task.Part}
                AND writer_xid=pg_catalog.pg_current_xact_id_if_assigned()
                UNION ALL SELECT FROM cp6_quality_policy_v1.family_cuts
                WHERE tenant_id={db.CurrentTenantId} AND environment_id={task.Environment} AND mode='REAL'
                AND domain_id={task.Part} AND stage='IQC' AND NOT cp6_pur_gr_v1.committed_tuple(xmin)) AS "Value"
            """).SingleAsync(ct);
}
