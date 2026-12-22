using System.Data;
using System.Globalization;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using static CP6.Core.Services.Pur.GoodsReceiptStoreV1;
using static CP6.Core.Services.Pur.GoodsReceiptWireV1;
using static CP6.Core.Services.Wms.InboundReceiptContractV1;

namespace CP6.Core.Services.Pur;

/// <summary>采购到货、商业登记和准确收货授权的原件 Owner。</summary>
public sealed partial class GoodsReceiptProviderV1
{
    private const string Menu = "pur-gr";
    private static OrderPriceCorrectionException Hidden() => Error("GR_ORIGINAL_NOT_FOUND", 404);
    private readonly CP6Context db;
    private readonly OperationsOwnerV1 authority;
    private readonly PurchaseOrderCommercialOwner po;
    private readonly GoodsReceiptStoreV1 store;
    private readonly IGoodsReceiptProfessionalSourceV1? professional;

    internal GoodsReceiptProviderV1(CP6Context db, OperationsOwnerV1 authority, PurchaseOrderCommercialOwner po,
        IGoodsReceiptProfessionalSourceV1? professional)
    {
        this.db = db;
        this.authority = authority;
        this.po = po;
        this.professional = professional;
        store = new(db);
    }

    public Task<GoodsReceiptCommandV1> RegisterArrivalAsync(Guid key, GoodsReceiptArrivalInputV1 input, CancellationToken ct)
    {
        if (input.PoId == Guid.Empty || !Reference(input.Evidence)) throw Error("GR_REQUEST_INVALID", 400);
        return CommandAsync(key, "ARRIVAL", input with { Evidence = CanonicalReference(input.Evidence) }, async (actor, token) =>
        {
            await po.RequireReceiptDisclosure(input.PoId, actor, token);
            var evidence = professional == null ? null : await professional.HoldArrivalAsync(db, actor, input.Evidence, token);
            if (evidence == null) throw Error("GR_ARRIVAL_UNPROVEN", 422);
            var environment = await RequireScope(evidence.Tenant, evidence.Environment, evidence.Mode, evidence.Transaction, token);
            var original = evidence.Arrival;
            if (!SameReference(original.Evidence, input.Evidence) || original.PoId != input.PoId ||
                original.Producer != original.Evidence.Owner || !Text(original.EventId, 300) ||
                !Text(original.Supplier, 128) || !Text(original.Site, 128) || original.OccurredAt == default ||
                original.OccurredAt.Ticks % TimeSpan.TicksPerMillisecond != 0 ||
                original.Lines is not { Length: > 0 and <= 200 } ||
                original.Lines.DistinctBy(l => l.Id, StringComparer.Ordinal).Count() != original.Lines.Length ||
                original.Lines.Any(l => !Text(l.Id, 128) || !Text(l.Item, 128) || l.Unit == null ||
                    !Text(l.Unit.Id, 128) || !Version(l.Unit.Version) || Quantity(l.Quantity) <= 0))
                throw Error("GR_ARRIVAL_UNPROVEN", 422);

            var id = StableId(new { environment, original.Producer, original.EventId });
            var saved = original with
            {
                Id = id,
                Evidence = CanonicalReference(original.Evidence),
                OccurredAt = original.OccurredAt.ToUniversalTime(),
                Lines = original.Lines.OrderBy(l => l.Id, StringComparer.Ordinal)
                    .Select(l => l with { Quantity = Fixed(Quantity(l.Quantity)) }).ToArray()
            };
            var cut = await store.Capture(token);
            var prior = await store.Arrival(id, cut, token);
            if (prior != null)
            {
                await RequireArrivalRead(prior, actor, token);
                var first = Read<GoodsReceiptArrivalV1>(prior.Body);
                // 同一实际事件可通过签发方的证据后继到达，保留最初的原件引用。
                if (Hash(first with { Evidence = saved.Evidence }) != Hash(saved))
                    throw Error("GR_ARRIVAL_CONFLICT", 409);
                return Result(key, "ARRIVAL", id, first);
            }
            if (await store.AddArrival(saved, environment, token) != 1)
                throw Error("GR_ORIGINAL_PENDING", 409);
            await po.HoldReceiptOrder(saved.PoId,store,token);
            await po.PreserveLateArrival(saved,token);
            return Result(key, "ARRIVAL", id, saved);
        }, ct);
    }

    public Task<GoodsReceiptCommandV1> RegisterReceiptAsync(Guid key, GoodsReceiptRegistrationV1 input, CancellationToken ct)
    {
        if (input.ArrivalId == Guid.Empty || input.PoRevisionId == Guid.Empty || input.Lines is not { Length: > 0 and <= 200 })
            throw Error("GR_REQUEST_INVALID", 400);
        var lines = input.Lines.Select(line =>
        {
            if (line == null || !Text(line.ArrivalLine, 128) || line.PoLineId == Guid.Empty ||
                line.ScheduleId == Guid.Empty || line.PortionId == Guid.Empty || line.Range == null)
                throw Error("GR_REQUEST_INVALID", 400);
            var from = Quantity(line.Range.From);
            var to = Quantity(line.Range.To);
            if (to <= from || decimal.Round(to - from, 6) != to - from) throw Error("GR_QUANTITY_INVALID", 422);
            return line with { Range = Range(from, to) };
        }).OrderBy(l => l.ArrivalLine, StringComparer.Ordinal).ThenBy(l => Quantity(l.Range.From))
            .ThenBy(l => Quantity(l.Range.To)).ThenBy(l => l.ScheduleId).ThenBy(l => l.PortionId).ToArray();
        var normalized = input with { Lines = lines };
        return CommandAsync(key, "RECEIPT", normalized, async (actor, token) =>
        {
            var arrival = await ArrivalForRead(input.ArrivalId, actor, await store.Capture(token), token);
            await po.HoldReceiptOrder(arrival.PoId, store, token);
            await store.HoldArrival(arrival.Id, token);
            var cut = await store.Capture(token);
            var environment = await store.Environment(token);
            if (environment == Guid.Empty) throw Error("GR_ENVIRONMENT_UNPROVEN", 503);
            var id = StableId(new { environment, arrival.Id, domain = normalized.Lines.Select(l => new { l.ArrivalLine, l.Range }) });
            var existing = await store.Receipt(id, cut, token);
            if (existing != null && await po.HasReceiptWork(arrival.PoId,token))
            {
                // 已经停止新准入的登记仍能由相同到货坐标认回。只返回旧登记，不补发授权。
                var original = await ReceiptForRead(id,actor,cut,token);
                if (original.PoRevisionId!=input.PoRevisionId || original.ArrivalId!=input.ArrivalId ||
                    original.PoId!=arrival.PoId || original.IntentHash!=existing.Digest ||
                    !original.Parts.Select(p=>new GoodsReceiptSliceInputV1(p.ArrivalLine,p.PoLineId,
                        p.ScheduleId,p.PortionId,p.ArrivalRange)).SequenceEqual(lines))
                    throw Error("GR_RECEIPT_CONFLICT",409);
                return Result(key,"RECEIPT",id,View(original,[]));
            }
            var budget = await po.ReceiptBudget(arrival.PoId, actor, input.PoRevisionId, cut, token);
            if (budget.Supplier != arrival.Supplier || budget.Site != arrival.Site)
                throw Error("GR_PO_ARRIVAL_MISMATCH", 409);
            var parts = MakeParts(id, environment, arrival, budget, lines);
            var intent = Hash(new { schema = "GR-RECEIVE-1", operationId = id, environment, arrivalId = arrival.Id,
                poId = budget.Order, poRevisionId = budget.Revision, parts });
            if (existing != null)
            {
                if (existing.Digest != intent) throw Error("GR_RECEIPT_CONFLICT", 409);
                // 原登记结果独立于当前收货与质量。
                return Result(key, "RECEIPT", id, View(Read<GoodsReceiptFrozenV1>(existing.Body), []));
            }
            CheckBudgets(parts, await store.OccupiedRanges(arrival.PoId, arrival.Id, cut, token), budget, arrival.Id);
            var receipt = new GoodsReceiptFrozenV1(id, arrival.Id, budget.Order, budget.Revision, environment,
                budget.Supplier, budget.Site, arrival.OccurredAt, intent, parts);
            await store.AddReceipt(receipt, token);
            return Result(key, "RECEIPT", id, View(receipt, []));
        }, ct);
    }

    public Task<GoodsReceiptArrivalV1> ReadArrivalAsync(Guid id, CancellationToken ct) => Run(false,
        async (actor, token) => await ArrivalForRead(id, actor, await store.Capture(token), token), ct);

    public Task<GoodsReceiptConfirmationScope> ScopeAsync(CancellationToken ct) => Run(false,
        (actor, _) => Task.FromResult(new GoodsReceiptConfirmationScope(db.CurrentTenantId, actor)), ct);

    public Task<GoodsReceiptViewV1> ReadReceiptAsync(Guid id, CancellationToken ct) =>
        Run(false, (actor, token) => ReadReceiptOriginalAsync(actor, id, token), ct);

    // IQC 历史读取在独立 Serializable 事务中参加原 GR 披露。
    internal async Task<GoodsReceiptViewV1> ReadReceiptHistoryWithinOwnerAsync(OperationsAccessV1 reader, Guid id,
        CancellationToken ct)
    {
        if (!reader.OwnsContext(db) || db.Database.CurrentTransaction?.GetDbTransaction().IsolationLevel != IsolationLevel.Serializable)
            throw Error("GR_OWNER_TRANSACTION_REQUIRED", 503);
        await RequireAction(reader.ActorId, "query", ct);
        return await ReadReceiptOriginalAsync(reader.ActorId, id, ct);
    }

    private async Task<GoodsReceiptViewV1> ReadReceiptOriginalAsync(Guid actor, Guid id, CancellationToken ct)
    {
        var cut = await store.Capture(ct);
        var receipt = await ReceiptForRead(id, actor, cut, ct);
        var facts = await store.Facts(id, cut, ct);
        await DiscloseFacts(facts, actor, ct);
        return View(receipt, facts);
    }

    public Task<GoodsReceiptCommandV1> QueryAsync(Guid key, CancellationToken ct) => Run(false, async (actor, token) =>
    {
        var cut = await store.Capture(token);
        var original = await store.OriginalCommand(actor, key, cut, token) ?? throw Hidden();
        await Disclose(original, actor, cut, token);
        return Read<GoodsReceiptCommandV1>(original.Body);
    }, ct);

    private Task<GoodsReceiptCommandV1> CommandAsync<T>(Guid key, string kind, T input,
        Func<Guid, CancellationToken, Task<GoodsReceiptCommandV1>> execute, CancellationToken ct)
    {
        if (key == Guid.Empty) throw Error("GR_REQUEST_KEY_REQUIRED", 400);
        var digest = Hash(new { kind, input });
        return Run(true, async (actor, token) =>
        {
            var cut = await store.Capture(token);
            var prior = await store.OriginalCommand(actor, key, cut, token);
            if (prior != null)
            {
                await Disclose(prior, actor, cut, token);
                if (prior.Digest != digest) throw Error("GR_COMMAND_CONFLICT", 409);
                return Read<GoodsReceiptCommandV1>(prior.Body);
            }
            await RequireAction(actor, "add", token);
            var result = await execute(actor, token);
            await store.AddCommand(actor, result, digest, token);
            return result;
        }, ct);
    }

    private async Task Disclose(Command original, Guid actor, string cut, CancellationToken ct)
    {
        if (original.Kind == "ARRIVAL")
        {
            _ = await ArrivalForRead(original.Root, actor, cut, ct);
            return;
        }
        _ = await ReceiptForRead(original.Root, actor, cut, ct);
        if (original.Kind is "GRANT" or "VOID")
            await DiscloseFacts(await store.Facts(original.Root, cut, ct), actor, ct);
    }

    private async Task DiscloseFacts(Fact[] facts, Guid actor, CancellationToken ct)
    {
        foreach (var fact in facts)
        {
            var reference = fact.Kind switch
            {
                "GRANT" => Read<StoredGrant>(fact.Body).ProfessionalEvidence,
                "VOID" => Read<StoredVoid>(fact.Body).Correction,
                _ => null
            };
            if (reference != null && (professional == null || !await professional.CanReadReceiptEvidenceAsync(db, actor, reference, ct)))
                throw Hidden();
        }
    }

    private async Task<GoodsReceiptArrivalV1> ArrivalForRead(Guid id, Guid actor, string cut, CancellationToken ct) =>
        await RequireArrivalRead(await store.Arrival(id, cut, ct) ?? throw Hidden(), actor, ct);

    private async Task<GoodsReceiptArrivalV1> RequireArrivalRead(Original original, Guid actor, CancellationToken ct)
    {
        var arrival = Read<GoodsReceiptArrivalV1>(original.Body);
        await po.RequireReceiptDisclosure(arrival.PoId, actor, ct);
        if (professional == null || !await professional.CanReadArrivalAsync(db, actor, arrival.Evidence, ct))
            throw Hidden();
        return arrival;
    }

    private async Task<GoodsReceiptFrozenV1> ReceiptForRead(Guid id, Guid actor, string cut, CancellationToken ct)
    {
        var row = await store.Receipt(id, cut, ct) ?? throw Hidden();
        var receipt = Read<GoodsReceiptFrozenV1>(row.Body);
        if (receipt.Environment != await store.Environment(ct)) throw Hidden();
        await ArrivalForRead(receipt.ArrivalId, actor, cut, ct);
        return receipt;
    }

    private async Task<Guid> RequireScope(Guid tenant, Guid environment, string mode,
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction, CancellationToken ct)
    {
        if (!ReferenceEquals(db.Database.CurrentTransaction, transaction) || tenant != db.CurrentTenantId || mode != "REAL" ||
            environment == Guid.Empty || environment != await store.Environment(ct))
            throw Hidden();
        return environment;
    }

    private async Task<T> Run<T>(bool write, Func<Guid, CancellationToken, Task<T>> execute, CancellationToken ct)
    {
        if (!authority.Owns(db) || !db.Database.IsNpgsql() || db.CurrentTenantId == Guid.Empty ||
            db.Database.CurrentTransaction != null || System.Transactions.Transaction.Current != null || db.ChangeTracker.HasChanges())
            throw Error("GR_OWNER_TRANSACTION_REQUIRED", 503);
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
                if (write) await AuthenticationCompletionGateV1.AcquireAsync(db, ct);
                else await OperationsOwnerV1.HoldReadAuthorityFenceAsync(db, ct);
                var actor = await authority.CurrentSubjectAsync(ct);
                await RequireAction(actor, "query", ct);
                var result = await execute(actor, ct);
                if (actor != await authority.CurrentSubjectAsync(ct)) throw Hidden();
                ct.ThrowIfCancellationRequested();
                try { await transaction.CommitAsync(ct); }
                catch (Exception e) when (write && e is not PostgresException)
                {
                    throw new OrderPriceCorrectionException("GR_OUTCOME_UNKNOWN", 503, e);
                }
                return result;
            }
            catch (Exception e) when (write && e.GetBaseException() is PostgresException { SqlState: "40001" or "40P01" })
            {
                ct.ThrowIfCancellationRequested();
                if (attempt == 2) throw new OrderPriceCorrectionException("TECHNICAL_RETRY", 503, e);
            }
            catch (OrderPriceCorrectionException e) when (e.Status is 403 or 404) { throw Hidden(); }
        }
    }

    private async Task RequireAction(Guid actor, string action, CancellationToken ct)
    {
        var access = await PostgreSqlPermissionReader.ReadAsync(db, actor, ct);
        if (actor == Guid.Empty || access.UserId != actor || !access.ActionKeys.Contains(Menu + ":" + action) ||
            !await (from menu in db.Sys_Menus.AsNoTracking() join entry in db.Sys_MenuActions.AsNoTracking()
                    on menu.MenuId equals entry.MenuId
                    where menu.Enable && menu.MenuKey == Menu && entry.ActionCode == action select menu.MenuId).AnyAsync(ct))
            throw Hidden();
    }

    private static GoodsReceiptCommandV1 Result(Guid key, string kind, Guid id, object original) =>
        new(key, kind, id, "COMMITTED", JsonSerializer.SerializeToElement(original, WireOptions));
}
