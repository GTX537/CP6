using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Sys;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;
using static CP6.Core.Services.Plan.ItemPlanningPolicyRulesV1;
using static CP6.Core.Services.Plan.SupplyStoreV1;
using Frame = CP6.Core.Services.Plan.ItemPlanningPolicyOwnerV1.Frame;

namespace CP6.Core.Services.Plan;

public partial class SupplyService
{
    private const string Owner = "PLAN_SUPPLY";
    private const string Contract = "PLAN-SUP-01/1";
    private ItemPlanningPolicyOwnerV1 Policies => _policies ?? throw Error("SUPPLY_STORE_UNAVAILABLE", 503);
    private sealed record OriginalSupply(SupplyReceiptV1 Receipt, SupplyWindowV1 Window);

    // 仅内部来源适配器可交页，HTTP 只公布原件查询。固定入口内容，重试期间不再读调用者的可变数组。
    internal Task<SupplyReceiptV1> ReceiveAsync(Guid operation, SupplySourcePageV1 page, CancellationToken ct = default)
    {
        if (page.Facts == null) throw Error("SUPPLY_INVALID", 400);
        page = page with { Facts = [.. page.Facts] };
        return Write(operation, page.Window, page, async (store, item, _, cancellation) =>
        {
            if (!SupplyProjectionV1.Valid(page)) throw Error("SUPPLY_INVALID", 400);
            var digest = Hash(page);
            if (await store.HasPage(Scope(page.Window), digest, cancellation)) throw Error("SUPPLY_USE_ORIGINAL", 409);
            var id = Guid.NewGuid();
            await store.AppendPage(id, item, page, cancellation);
            return new(operation, id, "PAGE", "RECEIVED", page.Window.PolicyVersion, digest);
        }, ct);
    }

    internal Task<SupplyReceiptV1> CaptureAsync(SupplyCaptureV1 request, CancellationToken ct = default) =>
        Write(request.OperationId, request.Window, request, async (store, item, scale, cancellation) =>
        {
            if (request.PageSize is < 1 or > 100) throw Error("SUPPLY_INVALID", 400);
            var scope = Scope(request.Window);
            var pages = await store.Pages(scope, await store.Snapshot(cancellation), cancellation);
            var cut = SupplyProjectionV1.Create(request, item, scale, pages);
            if (await store.HasCut(scope, cut.Frontier, cancellation)) throw Error("SUPPLY_USE_ORIGINAL", 409);
            await store.AppendCut(cut, cancellation);
            return new(request.OperationId, cut.Id, "CUT", cut.State, request.Window.PolicyVersion, Hash(cut));
        }, ct);

    private Task<SupplyReceiptV1> Write<T>(Guid operation, SupplyWindowV1 window, T request,
        Func<SupplyStoreV1, string, int, CancellationToken, Task<SupplyReceiptV1>> apply, CancellationToken ct) =>
        Execute(async (frame, cancellation) =>
        {
            if (operation == Guid.Empty || window == null || window.Until <= window.At
                || window.At.Offset != TimeSpan.Zero || window.Until.Offset != TimeSpan.Zero)
                throw Error("SUPPLY_INVALID", 400);
            if (window.TenantId != _db.CurrentTenantId) throw Error(NotVisible, 404);
            Validate(window.Scope);
            Normalize(window.At);
            Normalize(window.Until);
            var input = Encode(request);
            var store = new SupplyStoreV1(_db);
            var journal = new MainOwnerOperationJournalV1(_db);
            await store.Lock(operation, Scope(window), cancellation);
            var original = await journal.ReadCommitted(Owner, operation, cancellation);
            if (original != null)
            {
                var prior = await Disclose(frame, operation, original, cancellation);
                if (!Matches(original, input)) throw Error("SUPPLY_KEY_CONFLICT", 409);
                return prior;
            }
            var basis = await Policies.SupplyBasis(frame, window, true, cancellation);
            var result = await apply(store, basis.ItemCd, basis.Scale, cancellation);
            var actor = frame.Actor.UserId;
            var audit = new AuditEvidenceV1("PLAN_SUPPLY_OWNER_UTC", "REQUIRED_AUDIT", "USER", actor, actor,
                PermissionVersion: AuditEvidenceV1.PermissionDecisionVersion(_db.CurrentTenantId, frame.Actor),
                OperationId: operation, Outcome: result.State, RecordedAtUtc: DateTimeOffset.UtcNow,
                Action: "plan-mrp:run", OriginalOperationDigest: Digest(input));
            await journal.Store(Owner, Contract, operation, actor, input, new OriginalSupply(result, window),
                [result.Id, window.PolicyVersion], audit, cancellation);
            return result;
        }, ct);

    public Task<SupplyReceiptV1> OriginalAsync(Guid operation, CancellationToken ct = default) =>
        Execute(async (frame, cancellation) => await Disclose(frame, operation,
            await new MainOwnerOperationJournalV1(_db).ReadCommitted(Owner, operation, cancellation), cancellation), ct);

    private async Task<SupplyReceiptV1> Disclose(Frame frame, Guid operation, Original? original, CancellationToken ct)
    {
        if (original == null || original.Actor != frame.Actor.UserId || original.Contract != Contract)
            throw Error(NotVisible, 404);
        var stored = JsonSerializer.Deserialize<OriginalSupply>(original.Result) ?? throw Error(NotVisible, 404);
        var receipt = stored.Receipt;
        await Policies.SupplyBasis(frame, stored.Window, false, ct);
        if (original.State != "COMMITTED" || receipt.OperationId != operation || receipt.PolicyVersion != stored.Window.PolicyVersion
            || !original.Objects.SequenceEqual([receipt.Id, receipt.PolicyVersion])) throw Error("SUPPLY_ORIGINAL_UNPROVEN", 503);
        return receipt;
    }

    public Task<SupplyPageV1> ReadMrpAsync(Guid cutId, int ordinal, CancellationToken ct = default) =>
        Read(cutId, ordinal, "MRP", ct);

    public Task<SupplyPageV1> ReadAtpAsync(Guid cutId, int ordinal, CancellationToken ct = default) =>
        Read(cutId, ordinal, "ATP", ct);

    private Task<SupplyPageV1> Read(Guid id, int ordinal, string view, CancellationToken ct) =>
        Execute(async (frame, cancellation) =>
        {
            var store = new SupplyStoreV1(_db);
            var cut = await store.Read(id, cancellation);
            var basis = await Policies.SupplyBasis(frame, cut.Window, false, cancellation);
            var current = basis.Current && await store.Current(Scope(cut.Window), cancellation) == cut.Frontier;
            return SupplyProjectionV1.Page(cut, view, ordinal, current);
        }, ct);

    private async Task<T> Execute<T>(Func<Frame, CancellationToken, Task<T>> read, CancellationToken ct)
    {
        try { return await Policies.WithSupply(_db, read, ct); }
        catch (OrderPriceCorrectionException error) when (error.Status == 404)
        { throw Error("SUPPLY_NOT_FOUND", 404); }
    }
}
