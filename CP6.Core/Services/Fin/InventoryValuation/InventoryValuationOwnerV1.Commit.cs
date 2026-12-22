using System.Text;
using System.Text.Json;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Fin.InventoryValuation.InventoryWireV1;
using static CP6.Core.Services.Fin.InventoryValuation.InventoryMathV1;

namespace CP6.Core.Services.Fin.InventoryValuation;

public sealed partial class InventoryValuationOwnerV1
{
    private static object Invocation(bool replayed) => new { replayed, persisted = false, originalReceiptQuery = QueryPath };

    private async Task<JsonElement> Apply(Session session, Frame frame, Guid command, JsonElement body, CancellationToken ct)
    {
        var uow = Guid.NewGuid();
        var terminalAt = await Now(ct);
        var p = frame.Preparation;
        var target = frame.Physical.Target;
        var revision = frame.Input?.Revision ?? 0;
        if (p.Operation == "INV-C01")
        {
            if (frame.Current == null)
            {
                var lineage = Bytes(new { target, frame.Physical.Line, frame.Physical.Inbound, frame.Physical.StockDigest });
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO cp6_fin_inv_v1.sources(tenant_id,ledger_id,part_id,receipt_id,stock_operation,stock_root,
                        movement_id,core_digest,source_digest,envelope,portion,lineage,base_qty)
                    VALUES({Tenant},{p.LedgerId},{p.PartId},{p.ReceiptId},{target.StockOperation},{p.StockRoot},
                        {p.MovementId},{frame.Core},{frame.SourceRef.Digest},{Bytes(frame.Source)},{Bytes(frame.Portion)},
                        {lineage},{p.Quantity})
                    """, ct);
            }
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_fin_inv_v1.observations
                  (tenant_id,ledger_id,part_id,revision,knowledge_cut,observed_at,head_digest,ownership,evidence,status,uow_id)
                VALUES({Tenant},{p.LedgerId},{p.PartId},{revision},{frame.Cut.Snapshot}::pg_snapshot,{frame.Cut.At},
                  {frame.Head},{Bytes(frame.Ownership)},{frame.Input?.Original},{p.Reason ?? "READY"},{uow})
                """, ct);
            if (await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_fin_inv_v1.current_heads AS h(tenant_id,ledger_id,part_id,revision,head_digest,balance_version)
                VALUES({Tenant},{p.LedgerId},{p.PartId},{revision},{frame.Head},1)
                ON CONFLICT(tenant_id,ledger_id,part_id) DO UPDATE SET revision=EXCLUDED.revision,head_digest=EXCLUDED.head_digest
                WHERE h.balance_version=1 AND h.revision={frame.Current?.Revision ?? -1}
                  AND h.head_digest={frame.Current?.Head} AND h.revision<=EXCLUDED.revision
                  AND h.head_digest<>EXCLUDED.head_digest
                """, ct) != 1) throw Stale("INV_GATE_PORTION_NOT_CURRENT");
            if (p.Reason != null && p.Reason != "PENDING_MISSING_VALUE")
            {
                var work = Element(new { workId = uow, originalCommandId = command, kind = "INV-C01", state = "WAITING_DEPENDENCY",
                    step = "OWNERSHIP", queryPath = QueryPath, leaseId = command, writerEpoch = session.Lease!.Snapshot.Epoch,
                    checkpoint = "SOURCE_OBSERVED", resultRef = (object?)null, reasonCodes = new[] { p.Reason } });
                return await Save(session, frame, command, body, uow, work, null, null, ct);
            }
            var balance = new { portionId = p.PartId, version = 1, originalBaseQty = p.Quantity, valuedBaseQty = "0",
                clearedBaseQty = "0", outboundBaseQty = "0", reversedBaseQty = "0", reservedBaseQty = "0",
                availableBaseQty = p.Quantity, rowVersion = Id(uow) };
            var result = Sealed(new { sourceFactRef = frame.SourceRef, ownershipSnapshotRef = frame.OwnershipRef,
                portionRef = frame.PortionRef, portionBalance = balance, uowId = uow, terminalAt }, "resultDigest");
            var receipt = Element(new { receiptId = Guid.NewGuid(), commandId = command, sourceFactRef = frame.SourceRef,
                ownershipSnapshotRef = frame.OwnershipRef, portionRef = frame.PortionRef, p.BindingDigest,
                resultDigest = result.GetProperty("resultDigest"), uowId = uow, terminalAt });
            return await Save(session, frame, command, body, uow, result, receipt, null, ct);
        }

        if (p.Reason != null || frame.Evidence?.EffectivePrice(p.Uom, terminalAt) is not { } price ||
            frame.Raw == null || frame.Final == null || frame.HeldPool == null)
            throw Stale("INV_GATE_OWNERSHIP_NOT_CURRENT");
        if (await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE cp6_fin_inv_v1.current_heads SET balance_version=2
            WHERE tenant_id={Tenant} AND ledger_id={p.LedgerId} AND part_id={p.PartId} AND balance_version=1
              AND revision={revision} AND head_digest={frame.Head}
            """, ct) != 1) throw Stale("INV_GATE_PORTION_NOT_CURRENT");
        var policy = frame.Evidence.Policy;
        var unit = new InventoryMoneyV1(price.UnitValue, policy.Currency, policy.Scale);
        var before = frame.HeldPool.Balance;
        var after = before.Move(Qty(p.Quantity), Money(frame.Raw));
        var snapshot = after.Snapshot(frame.Pool, frame.PoolVersion + 1, before);
        var zero = frame.Evidence.Missing?.Zero;
        var advance = frame.Evidence.Missing?.Provisional;
        var amount = new InventoryMoneyV1(frame.Final, policy.Currency, policy.Scale);
        var quantity = new { value = p.Quantity, uom = p.Uom };
        var layerId = Guid.NewGuid();
        var effectId = Guid.NewGuid();
        const string effectKind = "RECEIPT_VALUE", purpose = "INVENTORY";
        var stableEffectKey = Hash(new { frame.Physical.Scope.CompanyKey, frame.Physical.Scope.LedgerKey,
            sourceBusinessCoreDigest = frame.Core, effectKind, sourcePortionKey = p.PartId, purpose });
        var layer = Sealed(new { layerId, poolId = frame.Pool, layerVersion = 1, sourcePortionRef = frame.PortionRef,
            ownershipRef = frame.OwnershipRef, availableAt = p.OccurredAt, p.OccurredAt, originalQty = quantity,
            availableQty = quantity, unitValue = unit, unroundedOriginalValue = frame.Raw, policy.Currency,
            provisionalRef = advance == null ? null : Ref("MAIN-FINANCE", advance.Approval.Id, advance.Approval.Version, new { target, advance }),
            zeroEvidenceRef = zero == null ? null : Ref("MAIN-FINANCE", zero.Authority.Id, zero.Authority.Version, new { target, zero }) });
        var line = new { lineKey = p.PartId, quantity, unitValue = unit, rawAmount = frame.Raw, roundedAmount = amount,
            layerRef = Ref(Owner, Id(layerId), "1", layer) };
        var trace = new { traceId = Guid.NewGuid(), policy.Currency, policy.Scale, mode = policy.Rounding, rawTotal = frame.Raw,
            targetTotal = frame.Final, lineRoundedTotalBeforeResidue = frame.Final, residue = "0", assignments = Array.Empty<object>(),
            finalTotal = frame.Final };
        var basis = body.GetProperty("basis");
        var value = Sealed(new
        {
            resultId = Guid.NewGuid(), effectId, stableEffectKey, effectKind, sourceBusinessCoreDigest = frame.Core,
            portionKey = p.PartId, purpose, basisDigest = basis.GetProperty("basisDigest"), lines = new[] { line },
            layerConsumptions = Array.Empty<object>(), poolRevisionRef = Ref(Owner, frame.Pool,
                (frame.PoolVersion + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), snapshot),
            roundingTraceRef = Ref(Owner, Id(trace.traceId), "1", trace), uowId = uow, terminalAt, adoptionMode = "NONE"
        }, "resultDigest");
        var digest = value.GetProperty("resultDigest").GetString()!;
        var candidate = new { kind = "GRNI_CANDIDATE", effectId, layerId, frame.PortionRef, frame.SourceRef, amount, uowId = uow };
        var (units, precision) = Parts(unit.Amount);
        var (rawDigits, scale) = Parts(frame.Raw);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_inv_v1.effects
              (tenant_id,ledger_id,effect_id,uow_id,part_id,revision,head_digest,stable_key,pool_key,pool_revision,basis,result,result_digest)
            VALUES({Tenant},{p.LedgerId},{effectId},{uow},{p.PartId},{revision},{frame.Head},{stableEffectKey},{frame.Pool},
              {frame.PoolVersion + 1},{Bytes(basis)},{Bytes(value)},{digest});
            INSERT INTO cp6_fin_inv_v1.lines
              (tenant_id,ledger_id,effect_id,uow_id,unit_wire,unit_digits,unit_scale,raw_wire,raw_digits,raw_scale,final_wire,currency,rounding_trace,line,zero_proof)
            VALUES({Tenant},{p.LedgerId},{effectId},{uow},{unit.Amount},{units},{precision},{frame.Raw},{rawDigits},{scale},
              {frame.Final},{policy.Currency},{Bytes(trace)},{Bytes(line)},{(zero == null ? null : Bytes(zero))});
            INSERT INTO cp6_fin_inv_v1.heads(tenant_id,ledger_id,effect_id,uow_id,state)
            VALUES({Tenant},{p.LedgerId},{effectId},{uow},{(advance == null ? "APPLIED" : "PROVISIONAL")});
            INSERT INTO cp6_fin_inv_v1.layers VALUES({Tenant},{p.LedgerId},{effectId},{uow},{layerId},{Bytes(layer)},{Bytes(candidate)});
            INSERT INTO cp6_fin_inv_v1.outbox VALUES({Tenant},{p.LedgerId},{effectId},{uow},{Bytes(candidate)});
            """, ct);
        await AdvancePool(p.LedgerId, snapshot, after, uow, ct);
        return await SaveValue(session, frame, command, body, uow, value, effectId, terminalAt, ct);
    }

    private Task<DateTimeOffset> Now(CancellationToken ct) =>
        db.Database.SqlQueryRaw<DateTimeOffset>("""SELECT clock_timestamp() AS "Value" """).SingleAsync(ct);

    private Task<JsonElement> SaveValue(Session session, Frame frame, Guid command, JsonElement body, Guid uow,
        JsonElement value, Guid effectId, DateTimeOffset terminalAt, CancellationToken ct)
    {
        var resultDigest = value.GetProperty("resultDigest").GetString()!;
        var resultRef = new FulfilmentRefV1(Owner, value.GetProperty("resultId").GetString()!, "1", resultDigest);
        var receipt = Element(new { receiptId = Guid.NewGuid(), commandId = command, bindingDigest = Hash(body.GetProperty("binding")),
            resultRef, resultDigest, uowId = uow, terminalAt });
        return Save(session, frame, command, body, uow, value, receipt, effectId, ct);
    }

    private async Task<JsonElement> Converge(Session session, Frame frame, Guid command, JsonElement body, CancellationToken ct)
    {
        var p = frame.Preparation;
        if (p.Reason != null || frame.Current?.Head != frame.Head) throw Stale("INV_GATE_SOURCE_CAS_MISMATCH");
        var prior = await db.Database.SqlQuery<byte[]>($"""
            SELECT c.original AS "Value" FROM cp6_fin_inv_v1.effects e
            JOIN cp6_fin_inv_v1.commands c USING(tenant_id,ledger_id,uow_id,part_id)
            WHERE e.tenant_id={Tenant} AND e.ledger_id={p.LedgerId} AND e.effect_id={p.EffectId}
            """).SingleAsync(ct);
        var previous = JsonSerializer.Deserialize<JsonElement>(prior);
        if (!JsonElement.DeepEquals(body.GetProperty("binding").GetProperty("bodyDigest"),
                previous.GetProperty("binding").GetProperty("bodyDigest")) ||
            !JsonElement.DeepEquals(WithoutBinding(body), WithoutBinding(previous))) throw Stale("BUSINESS_EFFECT_CONFLICT");
        var result = await db.Database.SqlQuery<byte[]>($"""
            SELECT result AS "Value" FROM cp6_fin_inv_v1.effects
            WHERE tenant_id={Tenant} AND ledger_id={p.LedgerId} AND effect_id={p.EffectId}
            """).SingleAsync(ct);
        return await SaveValue(session, frame, command, body, Guid.NewGuid(),
            JsonSerializer.Deserialize<JsonElement>(result), p.EffectId!.Value, await Now(ct), ct);

        static JsonElement WithoutBinding(JsonElement request) =>
            Element(request.EnumerateObject().Where(x => x.Name != "binding").ToDictionary(x => x.Name, x => x.Value));
    }

    private async Task<JsonElement> Save(Session session, Frame frame, Guid command, JsonElement body, Guid uow,
        JsonElement result, JsonElement? receipt, Guid? effect, CancellationToken ct)
    {
        var p = frame.Preparation;
        var operation = effect == null ? "INV-C01" : "INV-C02";
        var input = Encoding.UTF8.GetBytes(body.GetRawText());
        var binding = Hash(body.GetProperty("binding"));
        var scope = Hash(frame.Physical.Scope);
        var state = receipt == null ? "WAITING_DEPENDENCY" : "COMMITTED";
        var checkpoint = receipt == null ? result : Element(new { state, commandId = command, uowId = uow, effect, binding });
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_inv_v1.commands(tenant_id,ledger_id,scope_digest,command_id,actor_id,receipt_id,part_id,
              operation,binding_digest,original,uow_id)
            VALUES({Tenant},{p.LedgerId},{scope},{command},{session.Actor},{p.ReceiptId},{p.PartId},{operation},{binding},{input},{uow});
            INSERT INTO cp6_fin_inv_v1.checkpoints VALUES({Tenant},{p.LedgerId},{command},{uow},{state},{Bytes(checkpoint)});
            """, ct);
        if (receipt.HasValue)
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_fin_inv_v1.terminal_slots VALUES({Tenant},{p.LedgerId},{command},{uow},{Bytes(receipt.Value)},
                  {Bytes(result)},{effect})
                """, ct);
        var durable = receipt == null ? Element(new { kind = "PENDING", work = result, query = QueryPath }) :
            Element(new { kind = "TERMINAL", result, receipt });
        await new MainOwnerOperationJournalV1(db).Store(Owner, operation, command, session.Actor, input, durable,
            [p.LedgerId, p.ReceiptId, p.PartId], new { uow, binding, state, effect, frame.Head, session.Reader.ReadScopeVersion }, ct);
        session.Reader.AtCommit(async t =>
        {
            var last = await Latest(frame.Physical.Target, frame.Cut, t);
            if (last?.Revision != frame.Input?.Revision || last != null &&
                (!last.WithinCut || !last.Original.AsSpan().SequenceEqual(frame.Input!.Original)) ||
                frame.Evidence != null && frame.Evidence.ExpiresAt <= await Now(t) && p.Reason == null ||
                effect != null && frame.Evidence?.EffectivePrice(p.Uom, await Now(t)) == null)
                throw Stale("INV_GATE_OWNERSHIP_NOT_CURRENT");
        });
        return receipt == null ? durable : Element(new { kind = "TERMINAL", result, receipt, invocation = Invocation(false) });
    }
}
