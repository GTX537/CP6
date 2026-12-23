using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.KitCompositionV1;

namespace CP6.Core.Services.Wms;

// 后续整组提交的只读交接合同。物理 Owner 按冻结指令登记原键，本卡没有此合同的写入口。
internal sealed record KitCompositionProofV1(Guid TenantId, Guid EnvironmentId, string EvidenceMode,
    KitRefV1 ApprovedOrder, KitRefV1 Instruction, string PlanDigest, string State, Guid RootId,
    ReturnStockLotV1 Lot, string From, string To, Guid[] InputMovements, Guid OutputMovement);

internal sealed class KitCompositionHistoryV1(CP6Context db, Guid environment, string mode)
{
    private sealed record Leg(Guid Id, Guid Root, decimal Start, decimal End, string Kind, decimal Quantity);

    internal async Task<KitBirthV1?> Read(OperationsAccessV1 reader, KitRecordV1 approved, CancellationToken ct)
    {
        if (approved.Snapshot is not { State: "APPROVED", Order.Direction: "ASSEMBLE", Plan: { } plan }) return null;
        var operation = plan.Instruction.Id;
        var journal = await new MainOwnerOperationJournalV1(db).ReadCommitted(Composition, operation, ct);
        if (journal == null) return null;
        if (journal.State != "COMMITTED" || journal.Contract != Composition || journal.Input == null ||
            !MainOwnerOperationJournalV1.Matches(journal, journal.Input) || !journal.Objects.SequenceEqual([operation]))
            throw Hidden();
        var proof = JsonSerializer.Deserialize<KitCompositionProofV1>(journal.Result);
        if (proof == null || proof.State != "SUCCEEDED" || proof.TenantId != db.CurrentTenantId ||
            proof.EnvironmentId != environment || proof.EvidenceMode != mode || proof.ApprovedOrder != approved.Reference ||
            proof.Instruction != plan.Instruction || proof.PlanDigest != Hash(plan) || proof.RootId == Guid.Empty ||
            proof.InputMovements is not { Length: > 0 } || proof.OutputMovement == Guid.Empty ||
            plan.Outputs is not [var output] || proof.Lot is not { Kind: "TRACKED" } || proof.Lot.LotCode != output.Lot ||
            Number(proof.To) - Number(proof.From, true) != Number(output.BaseQuantity))
            throw Hidden();
        var movements = proof.InputMovements.Append(proof.OutputMovement).ToArray();
        var stock = await reader.SourceAsync(OperationsOwnerV1.Stock, ct);
        if (movements.Distinct().Count() != movements.Length ||
            await stock.InventoryTransactions().CountAsync(x => movements.Contains(x.Id), ct) != movements.Length)
            throw Hidden();
        // 全部实物腿须由同笔提交生成，逐段等于原输入和唯一输出。只有计划、旧标记或当前余额都不足以拆套。
        var legs = await db.Database.SqlQuery<Leg>($"""
            SELECT l.movement_id AS "Id",r.root_id AS "Root",r.range_from AS "Start",r.range_to AS "End",
              e.write_kind AS "Kind",l.delta AS "Quantity"
            FROM cp6_stock_posting_v1.legs l
            JOIN cp6_stock_posting_v1.root_legs r USING(tenant_id,terminal_owner,terminal_id,line_key,ordinal)
            JOIN cp6_stock_posting_v1.executions e USING(tenant_id,terminal_owner,terminal_id)
            JOIN cp6_main_owner_v1.operations o ON o.tenant_id=l.tenant_id AND o.owner={Composition}
              AND o.operation_id={operation} AND o.xmin=e.writer_xid::xid
            WHERE l.tenant_id={db.CurrentTenantId} AND l.movement_id=ANY({movements})
              AND e.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
              AND pg_visible_in_snapshot(e.writer_xid,pg_current_snapshot())
            """).ToArrayAsync(ct);
        if (legs.Select(x => x.Id).Distinct().Count() != movements.Length ||
            legs.Where(x => x.Id == proof.OutputMovement).ToArray() is not [var receipt] ||
            receipt.Root != proof.RootId || receipt.Kind != "RECEIPT" || receipt.Quantity <= 0 ||
            receipt.Start != StockRmaPostingV1.Number(proof.From) || receipt.End != StockRmaPostingV1.Number(proof.To) ||
            receipt.Quantity != receipt.End - receipt.Start) throw Hidden();
        var remaining = legs.Where(x => x.Id != proof.OutputMovement).ToList();
        foreach (var input in plan.Inputs)
        {
            var pick = input.Pick;
            if (remaining.RemoveAll(x => x.Root == pick.RootId && x.Kind == "CONSUME" && x.Quantity < 0 &&
                x.Start == StockRmaPostingV1.Number(pick.From) && x.End == StockRmaPostingV1.Number(pick.To)) != 1)
                throw Hidden();
        }
        if (remaining.Count != 0) throw Hidden();
        return new(new(Composition, operation, "1", MainOwnerOperationJournalV1.Digest(journal.Result)),
            approved.Reference, proof.RootId, proof.Lot, proof.From, proof.To, proof.PlanDigest);
    }
}
