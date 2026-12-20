using System.Globalization;
using System.Text.Json;
using CP6.Core.Services.Wms;
using CP6.Entity.Contracts.Wire;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Fin.InventoryValuation.InventoryWireV1;
using static CP6.Core.Services.Fin.InventoryValuation.InventoryMathV1;

namespace CP6.Core.Services.Fin.InventoryValuation;

public sealed partial class InventoryValuationOwnerV1
{
    internal Task<Input?> MeasureInput(Guid ledger, Guid work, string snapshot, CancellationToken ct) =>
        db.Database.SqlQuery<Input>($"""
            SELECT revision AS "Revision",original AS "Original",pg_visible_in_snapshot(writer_xid,{snapshot}::pg_snapshot) AS "WithinCut"
            FROM cp6_fin_inv_v1.measure_inputs WHERE tenant_id={Tenant} AND environment_id={fence.EnvironmentId}
              AND ledger_id={ledger} AND work_id={work} AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
            ORDER BY revision DESC LIMIT 1
            """).SingleOrDefaultAsync(ct);

    private Task PinWork(Guid work, CancellationToken ct) => db.Database.ExecuteSqlInterpolatedAsync($"""
        SELECT pg_advisory_xact_lock(hashtextextended('FIN-INV-MEASURE/'||{Tenant}::text||'/'||{work}::text,0))
        """, ct);

    private static T ReadWire<T>(byte[] raw) where T : class
    {
        try { return StrictJson.Deserialize<T>(raw, WireOptions) ?? throw Corrupt(); }
        catch (JsonException) { throw Stale("INV_GATE_SOURCE_INVALID"); }
    }

    private sealed record LayerRow(Guid Receipt, Guid Part, Guid Effect, Guid LayerId, byte[] Layer, byte[] Result,
        string Digest, string Head, string Raw, string Unit, string State, bool Visible);
    private sealed record UseRow(Guid LayerId, long Version, byte[] Original, bool Visible);
    private sealed record MeasureFrame(MeasureInputV1 Input, CalculationV1 Calculation, JsonElement Prepared);

    private async Task<MeasureFrame> ResolveMeasurement(Session s, Guid ledger, Guid work, Guid command, Cut cut,
        WaitingWork? waiting, CancellationToken ct)
    {
        var book = s.Ledger(ledger);
        var source = await MeasureInput(ledger, work, cut.Snapshot, ct) ?? throw Hidden();
        var input = ReadWire<MeasureInputV1>(source.Original);
        if (input.Tenant != Tenant || input.Environment != fence.EnvironmentId || input.WorkId != work ||
            input.Ledger != ledger || input.Scope.TenantKey != Id(Tenant) || input.Scope.CompanyKey != book.LegalEntityKey ||
            input.Scope.LedgerKey != book.LedgerKey || input.Currency != book.Currency || !IsId(input.Scope.SiteKey)) throw Hidden();
        if (!source.WithinCut || input.Revision != source.Revision) throw Stale("INV_GATE_SOURCE_CAS_MISMATCH");
        MeasureAuthorityV1.Require(input, cut.At);

        var rows = await db.Database.SqlQuery<LayerRow>($"""
            SELECT s.receipt_id AS "Receipt",e.part_id AS "Part",e.effect_id AS "Effect",l.layer_id AS "LayerId",
              l.original AS "Layer",e.result AS "Result",e.result_digest AS "Digest",e.head_digest AS "Head",
              v.raw_wire AS "Raw",v.unit_wire AS "Unit",h.state AS "State",
              pg_visible_in_snapshot(e.writer_xid,{cut.Snapshot}::pg_snapshot) AND
              e.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned() AS "Visible"
            FROM cp6_fin_inv_v1.effects e JOIN cp6_fin_inv_v1.sources s USING(tenant_id,ledger_id,part_id)
            JOIN cp6_fin_inv_v1.layers l USING(tenant_id,ledger_id,effect_id,uow_id)
            JOIN cp6_fin_inv_v1.lines v USING(tenant_id,ledger_id,effect_id,uow_id)
            JOIN cp6_fin_inv_v1.heads h USING(tenant_id,ledger_id,effect_id,uow_id)
            WHERE e.tenant_id={Tenant} AND e.ledger_id={ledger} AND e.pool_key={input.PoolKey}
            ORDER BY s.receipt_id,e.part_id
            """).ToArrayAsync(ct);
        if (rows.Length == 0) throw Hidden();
        var layers = new List<MeasureLayerV1>();
        foreach (var row in rows)
        {
            var physical = await HoldSource(s, book, row.Receipt, row.Part, ct);
            if (physical.Scope != input.Scope) throw Hidden();
            var frame = await Resolve(s, book, physical, cut, command, ct, preparing: true);
            if (frame.Pool != input.PoolKey || frame.Preparation.Item != input.Item || frame.Preparation.Uom != input.Uom)
                throw Hidden();
            if (!row.Visible || row.State is not ("APPLIED" or "PROVISIONAL") || frame.Current?.Effect != row.Effect || frame.Head != row.Head ||
                frame.Preparation.State != row.State || frame.Evidence == null || frame.Evidence.Policy.Scale != input.Scale ||
                frame.Evidence.EffectivePrice(input.Uom, cut.At)?.UnitValue != row.Unit) throw Stale("INV_GATE_LAYER_NOT_CURRENT");
            // 使用收货许可原始单位和正整数比率检验指定层，避免依赖显示数量倒算。
            if (input.Specific != null && MeasureAuthorityV1.BaseQuantity(physical.Target.SourceQuantity,
                physical.Line.Numerator, physical.Line.Denominator) != Qty(frame.Preparation.Quantity))
                throw Stale("INV_GATE_CONVERSION_INVALID");
            var layer = JsonSerializer.Deserialize<JsonElement>(row.Layer);
            var original = JsonSerializer.Deserialize<JsonElement>(row.Result);
            var layerRef = Ref(Owner, Id(row.LayerId), "1", layer);
            if (original.GetProperty("resultDigest").GetString() != row.Digest ||
                original.GetProperty("effectId").GetGuid() != row.Effect ||
                !JsonElement.DeepEquals(original.GetProperty("lines")[0].GetProperty("layerRef"), Element(layerRef)) ||
                !JsonElement.DeepEquals(layer.GetProperty("sourcePortionRef"), Element(frame.PortionRef)) ||
                !JsonElement.DeepEquals(layer.GetProperty("ownershipRef"), Element(frame.OwnershipRef)) ||
                layer.GetProperty("layerId").GetGuid() != row.LayerId || layer.GetProperty("poolId").GetString() != frame.Pool ||
                layer.GetProperty("currency").GetString() != book.Currency || layer.GetProperty("unroundedOriginalValue").GetString() != row.Raw ||
                layer.GetProperty("originalQty").GetProperty("value").GetString() != frame.Preparation.Quantity ||
                Money(row.Raw) != Money(row.Unit) * Qty(frame.Preparation.Quantity)) throw Corrupt();
            var envelope = frame.Source;
            layers.Add(new(row.LayerId, layerRef, frame.PortionRef, row.Receipt, row.Part,
                layer.GetProperty("availableAt").GetDateTimeOffset(), frame.Preparation.OccurredAt,
                envelope.GetProperty("owner").GetString()!, envelope.GetProperty("sourceType").GetString()!,
                envelope.GetProperty("sourceId").GetString()!, envelope.GetProperty("sourceLineId").GetString()!,
                envelope.GetProperty("sourceVersion").GetString()!, 1, frame.Preparation.Quantity, row.Raw, input.Currency,
                input.Uom, [], frame.Evidence.Missing?.Provisional != null));
            s.Reader.AtCommit(async t =>
            {
                var last = await Latest(physical.Target, cut, t);
                var now = await Now(t);
                if (last == null || !last.WithinCut || !last.Original.AsSpan().SequenceEqual(frame.Input!.Original) ||
                    frame.Evidence.ExpiresAt <= now || frame.Evidence.EffectivePrice(input.Uom, now) == null)
                    throw Stale("INV_GATE_LAYER_NOT_CURRENT");
            });
        }
        var date = input.OccurredAt.UtcDateTime.Date;
        var period = await FiscalPeriodWriteGateV1.ForDateAsync(db, date);
        if (!FiscalPeriodWriteGateV1.Check(period, date).Ok) throw Stale("INV_GATE_PERIOD_NOT_OPEN");
        var periodVersion = await db.Database.SqlQueryRaw<string>("""
            SELECT xmin::text AS "Value" FROM public."Fin_FiscalPeriod" WHERE "Id"={0} AND "TenantId"={1}
            """, period!.Id, Tenant).SingleAsync(ct);
        var pool = await HoldPool(ledger, input.PoolKey, ct);
        // 枚举后取得池锁。期间新增、撤销、切点外写入或历史倒序，均不能从旧层子集完成。
        if (await db.Database.SqlQuery<bool>($"""
            SELECT (SELECT count(*) FROM cp6_fin_inv_v1.effects WHERE tenant_id={Tenant} AND ledger_id={ledger}
              AND pool_key={input.PoolKey}) <> {rows.Length} OR EXISTS (
              SELECT FROM cp6_fin_inv_v1.measure_results WHERE tenant_id={Tenant} AND ledger_id={ledger} AND pool_key={input.PoolKey}
                AND (occurred_at>{input.OccurredAt} OR NOT pg_visible_in_snapshot(writer_xid,{cut.Snapshot}::pg_snapshot))
            ) AS "Value"
            """).SingleAsync(ct)) throw Stale();
        var uses = await db.Database.SqlQuery<UseRow>($"""
            SELECT u.layer_id AS "LayerId", u.layer_version AS "Version",u.original AS "Original",
              pg_visible_in_snapshot(r.writer_xid,{cut.Snapshot}::pg_snapshot) AS "Visible"
            FROM cp6_fin_inv_v1.measure_uses u JOIN cp6_fin_inv_v1.measure_results r USING(tenant_id,ledger_id,effect_id,uow_id)
            WHERE r.tenant_id={Tenant} AND r.ledger_id={ledger} AND r.pool_key={input.PoolKey}
            ORDER BY u.layer_id,u.layer_version
            """).ToArrayAsync(ct);
        var history = uses.ToLookup(x => x.LayerId);
        var current = layers.Select(layer =>
        {
            long version = 1;
            var used = new List<MeasureRangeV1>();
            var balance = Qty(layer.OriginalQty);
            foreach (var row in history[layer.LayerId])
            {
                var take = ReadWire<MeasureUseV1>(row.Original);
                if (!row.Visible || row.Version != version || take.LayerVersion != version++ ||
                    take.LayerId != layer.LayerId || take.LayerRef != layer.LayerRef || take.SourcePortionRef != layer.SourcePortionRef ||
                    Qty(take.BeforeQty) != balance || Qty(take.AfterQty) != balance - Qty(take.TakeQty) ||
                    take.Ranges.Aggregate(Fraction.Zero, (sum, r) => sum + Qty(r.To) - Qty(r.From)) != Qty(take.TakeQty))
                    throw Stale("INV_GATE_BALANCE_UNKNOWN");
                used.AddRange(take.Ranges);
                balance = Qty(take.AfterQty);
            }
            return layer with { Version = version, Used = used.ToArray() };
        }).ToArray();
        var calculation = InventoryCalculationV1.Calculate(input, current, pool.Balance, pool.Version, cut.At);
        var plan = calculation.Plan;
        var proof = Ref("MAIN-FINANCE", Id(work), source.Revision.ToString(CultureInfo.InvariantCulture), input);
        var origins = current.Select(l => new { l.ReceiptId, l.PartId, l.LayerRef, l.SourcePortionRef,
            layerVersion = l.Version, l.Used }).ToArray();
        if (waiting != null)
        {
            // 新切点可见迟到的原层，但不能把原业务换版、已占用的份额或另一条来源当作补证。
            var previous = waiting.Prepared;
            if (!JsonElement.DeepEquals(previous.GetProperty("proof"), Element(proof)) ||
                previous.GetProperty("origins").EnumerateArray().Any(old => !origins.Any(o =>
                    o.PartId == old.GetProperty("partId").GetGuid() && JsonElement.DeepEquals(old, Element(o)))))
                throw Stale("INV_GATE_SOURCE_CAS_MISMATCH");
        }
        var expected = new { poolVersion = pool.Version, poolDigest = pool.Digest, layers = Hash(current),
            periodVersion, writerEpoch = s.Lease!.Snapshot.Epoch, basisDigest = proof.Digest, planDigest = Hash(plan),
            pendingCommandId = waiting?.Command };
        var binding = new { commandId = command, input.Scope, principal = s.Actor, createdAt = cut.At,
            method = "POST", route = Prefix + "measurements", bodyDigest = Hash(new { ledger, work, proof, expected }) };
        var request = new { ledgerId = ledger, workId = work, proof, expected, binding };
        var prepared = Element(new { ledgerId = ledger, workId = work, input.OccurredAt, knowledgeAt = cut.At,
            sourceRevision = input.Revision, input.Policy, input.Standard, input.Advance, input.Charges, plan,
            origins, registration = plan.State == "PENDING" ? request : null,
            request = plan.Reason == null ? request : null, bindingDigest = Hash(binding), proof });
        s.Reader.AtCommit(async t =>
        {
            var last = await MeasureInput(ledger, work, cut.Snapshot, t);
            if (last == null || !last.WithinCut || !source.Original.AsSpan().SequenceEqual(last.Original)) throw Stale();
            var now = await Now(t);
            MeasureAuthorityV1.Require(input, now);
            if (await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_fin_inv_v1.measure_inputs
                  WHERE tenant_id={Tenant} AND environment_id={fence.EnvironmentId} AND ledger_id={ledger}
                    AND work_id={work} AND writer_xid=pg_current_xact_id_if_assigned()) AS "Value"
                """).SingleAsync(t)) throw Stale("INV_GATE_SOURCE_CAS_MISMATCH");
            if (input.Advance != null && input.Advance.ExpiresAt <= now) throw Stale("INV_GATE_PROVISIONAL_UNPROVEN");
        });
        return new(input, calculation, prepared);
    }
}
