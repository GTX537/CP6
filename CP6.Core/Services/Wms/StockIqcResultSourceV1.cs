using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;

namespace CP6.Core.Services.Wms;

internal sealed class StockIqcResultSourceV1(CP6Context db, OperationsOwnerV1 owner, ScopeAuthorizationFenceV1 scope)
    : IQualityOrdinaryStockCurrentV1
{
    public string Consumer => StockIqcStoreV1.Consumer;
    public string EffectContract => "QA-IQC-01/R5";

    private bool Matches(CP6Context transaction, Guid environment, string mode, QualityEffectIdentityV1 effect) =>
        ReferenceEquals(db, transaction) && owner.Owns(db) && scope.Owns(db) && db.Database.CurrentTransaction != null &&
        db.CurrentTenantId != Guid.Empty && environment == scope.EnvironmentId && mode == "REAL" &&
        effect.Consumer == Consumer && Identity(effect) != null;

    private static (Guid Message, Guid? Command)? Identity(QualityEffectIdentityV1 effect)
    {
        var parts = effect.OwnerIntentKey.Split('/');
        if (!Guid.TryParseExact(parts[0], "D", out var message) || message == Guid.Empty) return null;
        if (parts.Length == 1 && effect.Kind == "QUALITY_APPLY" && effect.StockAction == null) return (message, null);
        if (parts.Length == 2 && effect.Kind == "ORDINARY_STOCK_USE" &&
            Guid.TryParseExact(parts[1], "D", out var command) && command != Guid.Empty) return (message, command);
        return null;
    }

    private static bool Bound(StockIqcNoticeV1 notice, QualityEffectIdentityV1 effect) =>
        effect.PartKey == notice.Effect.PartKey && GoodsReceiptProviderV1.MatchesPurchaseSource(notice.Task.Source, effect.Source);

    public async Task<bool> HoldEffectWriterAsync(CP6Context transaction, Guid actor, Guid environment, string mode,
        QualityEffectIdentityV1 effect, CancellationToken ct)
    {
        if (!Matches(transaction, environment, mode, effect) || effect.Kind is not ("QUALITY_APPLY" or "ORDINARY_STOCK_USE"))
            return false;
        var action = effect.Kind == "QUALITY_APPLY" ? "source.resume" : "edit";
        var gate = await owner.AuthorityAsync(OperationsOwnerV1.Stock, action, ct);
        return gate.Actor.UserId == actor && gate.Scope is >= 1 and <= 5;
    }

    public async Task<QualityStockAdmissionV1?> HoldStockAdmissionAsync(CP6Context transaction, Guid actor,
        Guid environment, string mode, QualityEffectIdentityV1 effect, QualityRangeV1[] local, CancellationToken ct)
    {
        if (!Matches(transaction, environment, mode, effect)) return null;
        var store = new StockIqcStoreV1(db, environment);
        var (message, command) = Identity(effect)!.Value;
        if (await store.Received(message, ct) is not { } notice || !Bound(notice, effect)) return null;
        if (command == null)
        {
            if (effect != notice.Effect || !local.SequenceEqual(notice.Task.Context.LocalRanges)) return null;
        }
        else
        {
            if (await store.Result(notice, await StockCommittedCutV1.Capture(db, ct), ct) is not
                { Receipt.State: "APPLIED" or "APPLIED_WITH_NONCURRENT_SUBJECTS" } result) return null;
            if (effect.StockAction is "MOVE_OUT" or "RESERVE" or "ALLOCATE" or "PICK")
            {
                var accepted = result.AcceptedOnHand();
                if (result.Receipt.DecisionRef != notice.Decision.Reference || result.Receipt.PartId != notice.Task.Part ||
                    accepted.Length == 0 || !QualityEffectCoordinatesV1.Covers(
                        notice.Scale.InspectionForUse(notice.Task, accepted), local)) return null;
            }
        }
        return new(db.Database.CurrentTransaction!, effect, local.ToArray(),
            notice.Decision.Reference, [notice.Decision.Reference]);
    }

    public async Task<QualityConsumerResultCutV1?> ReadAuthorizedResultAsync(CP6Context transaction, Guid actor,
        Guid environment, string mode, QualityEffectIdentityV1 effect, CancellationToken ct)
    {
        if (!Matches(transaction, environment, mode, effect)) return null;
        var permission = await owner.AuthorityAsync(OperationsOwnerV1.Stock, "query", ct);
        if (permission.Actor.UserId != actor) return null;
        var reader = new OperationsAccessV1(db, owner, permission);
        var store = new StockIqcStoreV1(db, environment);
        var (key, command) = Identity(effect)!.Value;
        if (await store.Received(key, ct) is not { } notice || !Bound(notice, effect) ||
            await store.Result(notice, effect.StockAction is "MOVE_OUT" or "RESERVE" or "ALLOCATE" or "PICK"
                ? await StockCommittedCutV1.Capture(db, ct) : null, ct) is not { } result ||
            result.Receipt.State is not ("APPLIED" or "APPLIED_WITH_NONCURRENT_SUBJECTS")) return null;
        var pools = await store.Pools(notice.Task.StockRoot, await StockCommittedCutV1.Capture(db, ct), ct);
        if (pools.Length == 0 || await reader.InventoryStocks().CountAsync(stock => pools.Contains(stock.Id), ct) != pools.Length)
            return null;
        var context = notice.Task.Context;
        if (command != null)
        {
            var use = await OrdinaryResult(reader, command.Value, notice, result, effect, ct);
            return use == null ? null : new(use, db.Database.CurrentTransaction!, db.CurrentTenantId, environment, mode);
        }
        if (result.Actor != actor || effect != notice.Effect) return null;
        var proof = new QualityConsumerProofV1(effect, notice.Decision.SemanticDigest, context.Mapping.LocalUnit,
            context.LocalRanges, context.CanonicalRanges, [new(Consumer, key, "1", Digest(Encode(result)))]);
        return new(proof, db.Database.CurrentTransaction!, db.CurrentTenantId, environment, mode);
    }

    private sealed record Leg(Guid Root, decimal Start, decimal End);

    private async Task<QualityConsumerProofV1?> OrdinaryResult(OperationsAccessV1 reader, Guid command,
        StockIqcNoticeV1 notice, StockIqcResultV1 application, QualityEffectIdentityV1 effect, CancellationToken ct)
    {
        if (await StockPostingSourceLedgerV1.Command(db, command, ct) is not { Owner: "WMS-STOCK-01" } original)
            return null;
        if (effect.StockAction == "MOVE_OUT")
            return await StockMoveQualityResultV1.Read(db, reader, command, original, notice, application, effect, ct);
        ReturnStockSpanV1[] spans;
        Guid[] movements;
        string digest;
        if (effect.StockAction is "SHIP" or "CONSUME")
        {
            var body = await db.Database.SqlQuery<byte[]>($"""
                SELECT body AS "Value" FROM cp6_stock_posting_v1.results
                WHERE tenant_id={db.CurrentTenantId} AND owner={original.Owner} AND terminal_id={original.Id}
                  AND actor_id={reader.ActorId} AND command_id={command}
                  AND convert_from(original_intent,'UTF8')::jsonb->'manifest'->>'postingKind'={effect.StockAction}
                """).SingleOrDefaultAsync(ct);
            if (body == null || JsonSerializer.Deserialize<ReturnStockResponseV1>(body, RmaFormalStoreV1.Json) is not
                { Status: "SUCCEEDED", Simulation: false, Result: { } posted } result ||
                RmaFormalStoreV1.Digest(result) != original.Digest) return null;
            var legs = await db.Database.SqlQuery<Leg>($"""
                SELECT root_id AS "Root", range_from AS "Start", range_to AS "End"
                FROM cp6_stock_posting_v1.root_legs WHERE tenant_id={db.CurrentTenantId}
                  AND terminal_owner={original.Owner} AND terminal_id={original.Id} AND ordinal=0
                """).ToArrayAsync(ct);
            spans = legs.Select(leg => new ReturnStockSpanV1(leg.Root, RmaRangeSetV1.Text(leg.Start), RmaRangeSetV1.Text(leg.End))).ToArray();
            movements = posted.RelatedMovementIds;
            digest = posted.SemanticDigest;
        }
        else
        {
            var body = await db.Database.SqlQuery<byte[]>($"""
                SELECT body AS "Value" FROM cp6_stock_posting_v1.action_results
                WHERE tenant_id={db.CurrentTenantId} AND terminal_owner={original.Owner} AND terminal_id={original.Id}
                  AND actor_id={reader.ActorId} AND command_id={command}
                """).SingleOrDefaultAsync(ct);
            if (body == null || JsonSerializer.Deserialize<StockControlReceiptV1>(body, RmaFormalStoreV1.Json) is not { } result ||
                RmaFormalStoreV1.Digest(result) != original.Digest || result.Command != command) return null;
            var action = result.Kind switch
            {
                "CLAIM_CREATE" or "CLAIM_REBIND" or "CLAIM_BACKING" => "RESERVE",
                "CLAIM_ALLOCATE" => "ALLOCATE", "CLAIM_PICK" => "PICK", _ => null
            };
            if (action == null || action != effect.StockAction) return null;
            if (action == "PICK" && (result.Movements.Length != 0 || result.Operation != original.Id ||
                result.Changes.Any(c => c.Control.Subject != result.Subject || c.Change is not (-1 or 1) ||
                    c.Control.State != (c.Change == 1 ? "PICKED" : "ALLOCATED")) ||
                !result.Changes.Where(c => c.Change == -1).Select(c => (c.Control.Binding, c.Span))
                    .SequenceEqual(result.Changes.Where(c => c.Change == 1).Select(c => (c.Control.Binding, c.Span))))) return null;
            spans = result.Changes.Where(change => change.Change > 0).Select(change => change.Span).ToArray();
            movements = result.Movements;
            digest = result.EffectDigest;
        }
        if (spans.Length == 0 || spans.Any(span => span.RootId != notice.Task.StockRoot) ||
            await reader.InventoryTransactions().CountAsync(item => movements.Contains(item.Id), ct) != movements.Length) return null;
        var physical = StockIqcUseV1.Local(spans);
        if (effect.StockAction is "RESERVE" or "ALLOCATE" or "PICK" &&
            (application.Receipt.DecisionRef != notice.Decision.Reference || application.Receipt.PartId != notice.Task.Part ||
             application.AcceptedOnHand() is not { Length: > 0 } accepted ||
             !QualityEffectCoordinatesV1.Covers(accepted, physical))) return null;
        var local = notice.Scale.InspectionForUse(notice.Task, physical);
        var mapping = notice.Task.Context.Mapping;
        var canonical = QualityEffectCoordinatesV1.Image(mapping, local, amount => amount, false);
        return new(effect, digest, mapping.LocalUnit, local, canonical, [new(Consumer, original.Id, "1", original.Digest)]);
    }
}
