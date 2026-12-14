using System.Data;
using System.Data.Common;
using System.Text;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Plm;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Plm.ReleaseUsePolicy;

namespace CP6.Core.Services.Plm;

public sealed class ReleaseReservationService(CP6Context db, OperationsOwnerV1 owner, ScopeAuthorizationFenceV1 fence,
    ExecutionIntentService intents, ReleaseUseAuthorizationService permits)
{
    private readonly ReleaseReservationStore store = new(db, fence);
    private const string CloseJournal = "Main.Plm.ReleaseReservation.Close.v1";
    private MainOwnerOperationJournalV1 Journal => new(db);
    private enum Operation { Check, Bind, Reserve }

    private async Task<OperationsAccessV1> Access(CancellationToken ct)
    {
        if (!owner.Owns(db) || !fence.Owns(db)) throw Fail("AUTHORITY_FENCE_UNAVAILABLE", 503);
        var query = await owner.AuthorityAsync(Resource, "query", ct);
        ReleaseUseAuthorizationService.Require(query);
        return new(db, owner, query);
    }

    internal async Task<ScopeAuthorizationLeaseV1> Acquire(CancellationToken ct)
    {
        // 同时发起的预约可能排在完整技术核验之后。只扩大本入口等共同租约的默认时限。
        var configured = db.Database.GetCommandTimeout();
        if (configured != null || db.Database.GetDbConnection() is not Npgsql.NpgsqlConnection { CommandTimeout: 30 })
            return await fence.AcquireAsync(ct);
        try
        {
            db.Database.SetCommandTimeout(TimeSpan.FromMinutes(5));
            return await fence.AcquireAsync(ct);
        }
        finally { db.Database.SetCommandTimeout(configured); }
    }

    private async Task<T> Transaction<T>(bool write,
        Func<ScopeAuthorizationLeaseV1, OperationsAccessV1, Task<T>> work, CancellationToken ct, Action? atDecision = null)
    {
        if (db.Database.CurrentTransaction != null || System.Transactions.Transaction.Current != null
            || !db.Database.IsNpgsql() || db.ChangeTracker.HasChanges())
            throw Fail("AUTHORITY_FENCE_UNAVAILABLE", 503);
        var committing = false;
        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
            var lease = await Acquire(ct);
            var access = await Access(ct);
            var result = await work(lease, access);
            await owner.ValidateFinalAuthorityAsync(access, access.ActorId, ct);
            await fence.ValidateAsync(lease, ct);
            ct.ThrowIfCancellationRequested();
            atDecision?.Invoke();
            committing = true;
            await tx.CommitAsync(ct);
            return result;
        }
        catch (Exception e) when (committing && write) { throw new OrderPriceCorrectionException("OPERATIONS_OUTCOME_UNKNOWN", 503, e); }
        catch (ScopeAuthorizationExceptionV1 e) { throw new OrderPriceCorrectionException(e.Message, e.Status, e); }
        catch (Exception e) when (e is DbException or DbUpdateException or TimeoutException or CurrentPermissionUnavailableException)
        { throw new OrderPriceCorrectionException("AUTHORITY_FENCE_UNAVAILABLE", 503, e); }
        catch (InvalidOperationException e) when (e.InnerException is DbException && e.GetBaseException() is TimeoutException)
        { throw new OrderPriceCorrectionException("AUTHORITY_FENCE_UNAVAILABLE", 503, e); }
    }

    private async Task Writer(OperationsAccessV1 a, Guid applicant, Guid originalActor, CancellationToken ct)
    {
        if (a.ActorId != originalActor) throw Fail("ORIGINAL_OPERATION_FORBIDDEN", 403);
        var writer = await owner.AuthorityAsync(Resource, "reserve", ct);
        ReleaseUseAuthorizationService.Require(writer, applicant, true);
        a.Authorities.Add(writer);
    }

    private static string[] Actions(OperationsAccessV1 a, ExecutionIntentView mes) =>
        a.EngineeringQueryReadActions().Union(mes.ReadActions, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

    // 只串行化本卡同一原根的命令。取得锁后重新读原件，首次并发登记也能返回同一回执。
    private Task HoldRoot(Guid root, CancellationToken ct)
    {
        var identity = $"{ReleaseReservationStore.ReserveJournal}/{db.CurrentTenantId:D}/{root:D}";
        return OwnerAdmissionLocksV1.Hold(db, identity, () => db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT pg_catalog.pg_advisory_xact_lock(pg_catalog.hashtextextended({identity},0))
            """, ct), ct);
    }

    private async Task<ReleaseReservationExpected?> Closure(ExecutionIntentOriginal intent, CancellationToken ct)
    {
        var row = await Journal.Read(CloseJournal, intent.Identity.ReservedRoot, ct);
        if (row == null) return null;
        var closed = JsonSerializer.Deserialize<ReleaseReservationExpected>(row.Result);
        if (closed?.Intent != intent.Identity || row.Actor != intent.ActorId || row.State != "COMMITTED"
            || row.Contract != CloseJournal || !row.Objects.SequenceEqual([intent.Identity.ReservedRoot])
            || !MainOwnerOperationJournalV1.Matches(row, MainOwnerOperationJournalV1.Encode(closed)))
            throw Fail("REL_RESERVATION_ORIGINAL_UNAVAILABLE", 503);
        return closed;
    }

    private async Task<ReleaseReservationView> View(OperationsAccessV1 a, ExecutionIntentView mes,
        ReleaseUseView use, CancellationToken ct)
    {
        var original = mes.Original!;
        var row = await Journal.Read(ReleaseReservationStore.ReserveJournal, original.Identity.ReservedRoot, ct);
        var receipt = row == null ? null : await store.Receipt(row, original, ct);
        var binding = await store.Binding(original, ct);
        if (receipt != null && receipt.Reference.InputDigest != binding?.InputDigest)
            throw Fail("REL_RESERVATION_ORIGINAL_UNAVAILABLE", 503);
        return new(original.Identity, mes.State, await Closure(original, ct) != null, receipt, use.Authorization,
            use.Snapshot?.State, use.Snapshot?.PolicyActor, use.Snapshot == null ? [] : Limits(use.Snapshot.Scope), binding, Actions(a, mes));
    }

    public Task<ReleaseReservationView> ReadAsync(ExecutionIntentIdentity identity, CancellationToken ct) =>
        Transaction(false, (lease, a) => ReadView(lease, a, identity, ct), ct);

    private async Task<ReleaseReservationView> ReadView(ScopeAuthorizationLeaseV1 lease, OperationsAccessV1 a,
        ExecutionIntentIdentity identity, CancellationToken ct)
    {
        var mes = await intents.ReadOriginalAsync(db, lease, identity, ct);
        var use = await permits.ReservationSource(db, a, mes.Original!.Request.DispatchId, false, ct);
        return await View(a, mes, use, ct);
    }

    // DEV 历史恢复沿用原件的当前可读性，已封闭的预约仍可在调用方的原事务内读取。
    internal async Task<ReleaseReservationView> ReadOriginalAsync(CP6Context transaction, ScopeAuthorizationLeaseV1 lease,
        ExecutionIntentIdentity identity, CancellationToken ct)
    {
        if (!ReferenceEquals(db, transaction)) throw Fail("AUTHORITY_FENCE_UNAVAILABLE", 503);
        var a = await Access(ct);
        var view = await ReadView(lease, a, identity, ct);
        await owner.ValidateFinalAuthorityAsync(a, a.ActorId, ct);
        return view;
    }

    public Task<ReleaseReservationDecision> BindAsync(byte[] input, CancellationToken ct) => Execute(input, Operation.Bind, ct);

    public Task<ReleaseReservationDecision> ReserveAsync(byte[] input, CancellationToken ct, bool preview = false) =>
        Execute(input, preview ? Operation.Check : Operation.Reserve, ct);

    private Task<ReleaseReservationDecision> Execute(byte[] input, Operation operation, CancellationToken ct)
    {
        var bytes = input.ToArray();
        var c = ReleaseReservationContract.Decode(bytes);
        var digest = MainOwnerOperationJournalV1.Digest(bytes);
        var root = c.Intent.ReservedRoot;
        var preview = operation == Operation.Check;
        ReleaseUseScope? window = null;
        Task<ReleaseReservationDecision> Run() => Transaction(!preview, async (lease, a) =>
        {
            window = null;
            var mes = await intents.ReadOriginalAsync(db, lease, c.Intent, ct);
            var original = mes.Original!;
            var dispatch = original.Request.DispatchId;
            await HoldRoot(root, ct);
            var binding = await store.Binding(original, ct);
            var existing = await Journal.Read(ReleaseReservationStore.ReserveJournal, root, ct);
            var matches = binding != null && binding.InputDigest == digest && bytes.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(binding.Body));
            var conflict = binding != null && !matches;
            var repeatBinding = binding != null && operation == Operation.Bind;
            var missingBinding = binding == null && operation == Operation.Reserve;
            if (existing != null || conflict || repeatBinding || missingBinding)
            {
                await permits.ReservationSource(db, a, dispatch, false, ct);
                if (a.ActorId != original.ActorId) throw Fail("ORIGINAL_OPERATION_FORBIDDEN", 403);
                if (binding == null)
                    throw Fail(await Closure(original, ct) != null ? "REL_RESERVATION_CLOSED" : "REL_RESERVATION_BINDING_REQUIRED", 409);
                if (!matches) throw Fail("ORIGINAL_OPERATION_INPUT_CONFLICT", 409);
                var receipt = existing == null ? null : await store.Receipt(existing, original, ct);
                if (existing != null && !MainOwnerOperationJournalV1.Matches(existing, bytes))
                    throw Fail("REL_RESERVATION_ORIGINAL_UNAVAILABLE", 503);
                return new ReleaseReservationDecision(digest, receipt, Actions(a, mes));
            }
            original = await intents.HoldPendingAsync(db, lease, c.Intent, ct);
            var use = await permits.ReservationSource(db, a, dispatch, true, ct);
            var signed = use.Snapshot!;
            await Writer(a, signed.Applicant, original.ActorId, ct);
            if (await Closure(original, ct) != null) throw Fail("REL_RESERVATION_CLOSED", 409);
            window = signed.Scope;
            if (operation != Operation.Reserve)
            {
                _ = ReleaseReservationContract.Shares(original, use, c);
                if (preview) return new ReleaseReservationDecision(digest, null, Actions(a, mes));
                await store.Bind(original, c, bytes, a.ReadScopeVersion, ct);
                return new ReleaseReservationDecision(digest, null, Actions(a, mes));
            }
            var result = await store.Create(lease, original, use, c, bytes, a.ReadScopeVersion, ct);
            return new ReleaseReservationDecision(digest, result, Actions(a, mes));
        }, ct, () => { if (window != null) permits.RequireReservationWindow(window); });
        return preview ? Run() : EngineeringIterationService.RetrySerialization(Run, ct);
    }

    private static void ValidateExpected(ReleaseReservationExpected expected)
    {
        if (expected?.Intent == null || expected.BindingDigest != null && !EngineeringProductValuesV1.ValidDigest(expected.BindingDigest)
            || expected.Reservation is {} r && (r.Id == Guid.Empty || r.Version <= 0
            || !EngineeringProductValuesV1.ValidDigest(r.InputDigest))) throw Fail("REL_RESERVATION_INPUT_INVALID", 400);
    }

    public Task<ReleaseReservationView> CloseAsync(ReleaseReservationExpected expected, CancellationToken ct)
    {
        ValidateExpected(expected);
        return EngineeringIterationService.RetrySerialization(() => Transaction(true, async (lease, a) =>
        {
            var mes = await intents.ReadOriginalAsync(db, lease, expected.Intent, ct);
            var original = mes.Original!;
            await HoldRoot(expected.Intent.ReservedRoot, ct);
            var use = await permits.ReservationSource(db, a, original.Request.DispatchId, false, ct, serialize: true);
            var view = await View(a, mes, use, ct);
            if (a.ActorId != original.ActorId) throw Fail("ORIGINAL_OPERATION_FORBIDDEN", 403);
            if (expected.Reservation != view.Receipt?.Reference
                || (expected.BindingDigest ?? expected.Reservation?.InputDigest) != view.Binding?.InputDigest)
                throw Fail("REL_RESERVATION_CHANGED", 412);
            if (view.Closed) return view;
            await Writer(a, use.Snapshot?.Applicant ?? original.ActorId, original.ActorId, ct);
            var root = expected.Intent.ReservedRoot;
            await Journal.Store(CloseJournal, CloseJournal, root, a.ActorId, MainOwnerOperationJournalV1.Encode(expected),
                expected, [root], new { expected, a.ReadScopeVersion }, ct);
            return view with { Closed = true };
        }, ct), ct);
    }

    public Task<ReleaseReservationAdmission> HoldForAdmissionAsync(CP6Context transaction, ScopeAuthorizationLeaseV1 lease,
        ReleaseReservationExpected expected, CancellationToken ct) => HoldAdmission(transaction, lease, expected, false, ct);

    internal Task<ReleaseReservationAdmission> HoldCreatedForAdmissionAsync(CP6Context transaction, ScopeAuthorizationLeaseV1 lease,
        ReleaseReservationExpected expected, CancellationToken ct) => HoldAdmission(transaction, lease, expected, true, ct);

    private async Task<ReleaseReservationAdmission> HoldAdmission(CP6Context transaction, ScopeAuthorizationLeaseV1 lease,
        ReleaseReservationExpected expected, bool created, CancellationToken ct)
    {
        ValidateExpected(expected);
        if (!ReferenceEquals(transaction, db)) throw Fail("AUTHORITY_FENCE_UNAVAILABLE", 503);
        await fence.ValidateAsync(lease, ct);
        await HoldRoot(expected.Intent.ReservedRoot, ct);
        Task<ExecutionIntentOriginal> HoldIntent(CancellationToken token) => created
            ? intents.HoldCreatedForAdmissionAsync(transaction, lease, expected.Intent, token)
            : intents.HoldPendingAsync(transaction, lease, expected.Intent, token);

        if (created)
        {
            // 这一步先于 WO 自身的原回执写入。关系写锁也能识别保存点内形成的来源。
            await ResourceGateStoreV1.RequireNoLocalWrites(db, ["cp6_main_owner_v1.operations"], ct);
            await RequireCommittedReleaseSources(ct);
        }
        var original = await HoldIntent(ct);
        var a = await Access(ct);
        var use = await permits.ReservationSource(db, a, original.Request.DispatchId, true, ct);
        await Writer(a, use.Snapshot!.Applicant, original.ActorId, ct);
        var row = created
            ? await Journal.ReadCommitted(ReleaseReservationStore.ReserveJournal, expected.Intent.ReservedRoot, ct)
            : await Journal.Read(ReleaseReservationStore.ReserveJournal, expected.Intent.ReservedRoot, ct);
        if (row is null) throw Fail("REL_RESERVATION_REQUIRED", 409);
        var receipt = await store.Receipt(row, original, ct);
        var binding = await store.Binding(original, ct, committedOnly: created);
        if (binding == null || receipt.Reference != expected.Reservation || receipt.Authorization != use.Authorization
            || (expected.BindingDigest ?? receipt.Reference.InputDigest) != binding.InputDigest || receipt.Reference.InputDigest != binding.InputDigest)
            throw Fail("REL_RESERVATION_CHANGED", 412);
        if (await Closure(original, ct) != null) throw Fail("REL_RESERVATION_CLOSED", 409);
        await owner.ValidateFinalAuthorityAsync(a, a.ActorId, ct);
        permits.RequireReservationWindow(use.Snapshot.Scope);
        async Task<ReleaseReservationReceipt> Confirm(CancellationToken token)
        {
            // 在调用方写真实执行效果之前复核。持锁期间调用方自身的写入也必须可见。
            await fence.ValidateAsync(lease, token);
            await HoldRoot(expected.Intent.ReservedRoot, token);
            if (created) await RequireCommittedReleaseSources(token);
            await HoldIntent(token);
            await permits.RequireReservationHead(original.Request.DispatchId, receipt.Authorization, token);
            if (await Closure(original, token) != null) throw Fail("REL_RESERVATION_CLOSED", 409);
            await owner.ValidateFinalAuthorityAsync(a, a.ActorId, token);
            permits.RequireReservationWindow(use.Snapshot.Scope);
            return receipt;
        }
        return new(receipt, original, use.Snapshot.Policy!, use.Snapshot.Scope, a.EngineeringQueryReadActions(),
            () => permits.RequireReservationWindow(use.Snapshot.Scope), Confirm);
    }

    private Task RequireCommittedReleaseSources(CancellationToken ct) => ResourceGateStoreV1.RequireNoLocalWrites(db,
        ["cp6_main_owner_v1.release_use_versions", "cp6_main_owner_v1.release_reservation_shares",
            "cp6_engineering_baseline_v1.baselines", "cp6_engineering_baseline_v1.release_intents"], ct);
}
