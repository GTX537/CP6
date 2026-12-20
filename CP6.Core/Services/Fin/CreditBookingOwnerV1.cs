using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.ErpIntegration;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Sys;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using static CP6.Core.Services.Fin.CreditIdentityWireV1;
using static CP6.Core.Services.Fin.CreditBookingStoreV1;

namespace CP6.Core.Services.Fin;

public sealed partial class CreditExposureOwnerV1
{
    public const string Api = "/api/fin/credit/v1";
    public const string ReservationRoute = Api + "/reservations";
    public const string ExceptionRoute = Api + "/exceptions";
    public const string AdminRoute = Api + "/admin/cutover";
    private const string ReserveAction = "credit-reserve", RequestAction = "credit-exception-request",
        DecideAction = "credit-exception-decide", AdminAction = "credit-cutover", FinalAction = "credit-final";
    private const string BookingContract = "FIN-CREDIT-BOOKING/1";
    private readonly CreditBookingStoreV1 bookings = new(db);

    private sealed record Intent(Guid Partner, Guid? Order, string Action, CreditEvaluationResultV1? Evaluation = null,
        CreditEventV1? Prior = null, Guid[]? Disclosed = null);
    private sealed record Session(Guid Context, OperationsAccessV1 Access, ReadScope Scope, Guid Operation,
        CreditCommandQueryRefV1 Query, byte[] Body, Intent Intent, Partner Partner, CreditSalesInventoryV1 Sales,
        CreditPolicyVersionV1 Policy, Cut Cut, long Revision, string[] Locks, BpUseReceipt? Use)
    {
        internal Guid Actor => Access.ActorId;
        internal Guid Ledger => Scope.Ledger.Id;
        internal CreditSalesOrderV1 Order => Sales.Orders.Single(x => x.OrderId == Intent.Order);
    }

    private static Guid BookingId(Guid ledger, Guid actor, CreditCommandQueryRefV1 query) =>
        CreditExposureDirectoryV1.StableId("CREDIT_WRITE", new { ledger, actor, query });

    private static string Tag(string kind, Guid id, string version, object value) =>
        $"\"{kind}:{id:D}:{version}:{Hash(Bytes(value))}\"";

    private static void Match(string? supplied, string expected)
    {
        if (string.IsNullOrEmpty(supplied)) throw Error("IDEMPOTENCY_OR_PRECONDITION_REQUIRED", 428);
        if (supplied != expected) throw Error("CREDIT_PREDECESSOR_CHANGED", 412);
    }

    private async Task<Intent> EvaluationIntent(Guid ledger, Guid actor, CreditRefV1 reference, CancellationToken ct)
    {
        if (!Ref(reference) || !CanonicalGuid(reference.Id, out var id)) throw GlSourceWireV1.Hidden();
        var row = await journal.ReadCommitted(JournalOwner, id, ct);
        if (row is not { Contract: EvaluationContract, State: "COMMITTED" } || row.Actor != actor) throw GlSourceWireV1.Hidden();
        var envelope = JsonSerializer.Deserialize<EvaluationOriginalBytes>(row.Result)!;
        var saved = JsonSerializer.Deserialize<StoredEvaluation>(envelope.Body)!;
        if (saved.LedgerId != ledger || saved.Result.EvaluationRef != reference) throw GlSourceWireV1.Hidden();
        return new(saved.PartnerId, saved.OrderId, saved.Result.Evaluation.Evaluation.Subject.Action, saved.Result, Disclosed: saved.DisclosedOrders);
    }

    private async Task<Intent> OriginalIntent(Guid ledger, Guid id, string kind, CancellationToken ct)
    {
        var row = await bookings.Find(ledger, id, kind, ct) ?? throw GlSourceWireV1.Hidden();
        var subject = kind == "reservation" ? row.Result.Reservation?.Subject : row.Result.Exception?.Subject;
        if (subject is null) throw GlSourceWireV1.Hidden();
        return new(row.Partner, row.Order, subject.Action, Prior: row);
    }

    private Task<CreditWriteResultV1> Write(Guid context, string route, string key, object command, string? etag,
        string action, Func<Guid, Guid, CancellationToken, Task<Intent>> locate,
        Func<Session, CancellationToken, Task<CreditWriteResultV1>> apply, CancellationToken ct)
        => RetryOriginal(() => Run(context, ResultAction, false, (access, scope, token) =>
            ExecuteBooking(context, access, scope, route, key, command, etag, action, locate, apply, token), ct), ct);

    private async Task<CreditWriteResultV1> ExecuteBooking(Guid context, OperationsAccessV1 access, ReadScope scope,
        string route, string key, object command, string? etag, string action,
        Func<Guid, Guid, CancellationToken, Task<Intent>> locate,
        Func<Session, CancellationToken, Task<CreditWriteResultV1>> apply, CancellationToken ct)
    {
        if (!CanonicalGuid(key, out _)) throw Error("IDEMPOTENCY_OR_PRECONDITION_REQUIRED", 428);
        var query = new CreditCommandQueryRefV1(key, "POST", route);
        var operation = BookingId(scope.Ledger.Id, access.ActorId, query);
        var body = Bytes(new { query, command, etag });
        await access.ActionAsync(OperationsOwnerV1.FinCost, ExposureAction, ct);
        if (await Replay() is { } replay) return replay;
        operations.RequireOriginalFinanceActor();
        try { await access.ActionAsync(OperationsOwnerV1.FinCost, action, ct); }
        catch (OrderPriceCorrectionException e) when (e.Status == 403) { throw Error("CREDIT_WRITE_DENIED", 403); }

        var intent = await locate(scope.Ledger.Id, access.ActorId, ct);
        if (route == ReservationRoute || route == ExceptionRoute || action == FinalAction && route != ArRoute)
        {
            var salesAction = route == ReductionRoute ? "cancel" : intent.Action switch
            {
                "ORDER_CREATE" => "add", "ORDER_CONFIRM" => "confirm", "ORDER_RELEASE" => "release",
                "SHIP_AUTHORIZE" => "ship", _ => throw Error("CREDIT_ACTION_INVALID", 400)
            };
            try { await access.ActionAsync("order", salesAction, ct); }
            catch (OrderPriceCorrectionException e) when (e.Status == 403) { throw Error("CREDIT_WRITE_DENIED", 403); }
        }
        if (route == ArRoute)
        {
            await RequirePost(access.ActorId, ct);
            access.AtCommit(token => RequirePost(access.ActorId, token));
        }
        if (action == FinalAction)
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_fin_credit_v1.final_claims(tenant_id,operation_id,owner)
                VALUES ({db.CurrentTenantId},{operation},'FIN-CREDIT')
                """, ct);
        var session = await LockBooking(context, access, scope, operation, query, body, intent, action, ct);
        if (await Replay() is { } original) return original;
        try { return await apply(session, ct); }
        catch (PostgresException error) when (error.SqlState == PostgresErrorCodes.UniqueViolation
            && error.TableName is "booking_events" or "operations" or "writer_epochs")
        { throw Error("CREDIT_RETRY_ORIGINAL_LOOKUP", 503); }

        async Task<CreditWriteResultV1?> Replay()
        {
            var entry = await bookings.Find(scope.Ledger.Id, operation, "command", ct);
            if (entry is null) return null;
            await DiscloseBooking(context, access, scope, entry, ct);
            var original = await journal.ReadCommitted(JournalOwner, operation, ct);
            if (original is not { Contract: BookingContract, State: "COMMITTED" } || original.Actor != access.ActorId)
                throw GlSourceWireV1.Hidden();
            if (!MainOwnerOperationJournalV1.Matches(original, body)) throw Error("COMMAND_KEY_REUSED", 409);
            return entry.Result;
        }
    }

    private async Task RequirePost(Guid actor, CancellationToken ct)
    {
        var permissions = await PostgreSqlPermissionReader.ReadAsync(db, actor, ct);
        if (!permissions.MenuKeys.Contains("fin-ar-invoice") || !permissions.ActionKeys.Contains("fin-ar-invoice:post")
            || !await (from menu in db.Sys_Menus.AsNoTracking() join action in db.Sys_MenuActions.AsNoTracking()
                on menu.MenuId equals action.MenuId
                where menu.Enable && menu.MenuKey == "fin-ar-invoice" && action.ActionCode == "post" select action).AnyAsync(ct))
            throw Error("CREDIT_WRITE_DENIED", 403);
    }

    private async Task DiscloseBooking(Guid context, OperationsAccessV1 access, ReadScope scope, CreditEventV1 entry,
        CancellationToken ct)
    {
        if (entry.Ledger != scope.Ledger.Id) throw GlSourceWireV1.Hidden();
        await access.ActionAsync(OperationsOwnerV1.FinCost, ExposureAction, ct);
        if (entry.Result.Kind == "ADMIN") await access.ActionAsync(OperationsOwnerV1.FinCost, AdminAction, ct);
        var partner = await ReadPartner(context, access, scope, entry.Partner, null, ct);
        if (partner.Source.Availability == "NOT_AUTHORIZED") throw GlSourceWireV1.Hidden();
        foreach (var order in entry.DisclosedOrders) await sales.Order(order, access.ActorId, ct);
        var ledger = await store.LockReadableLedger(scope.Ledger.Id, access.ActorId, ct);
        if (entry.Result.Final?.Binding is { } binding)
        {
            var use = await new CreditGlRegistryV1(db, clock).ReadUseInUowAsync(entry.Ledger, access.ActorId,
                entry.Operation.ToString("D"), ct);
            if (use != binding) throw GlSourceWireV1.Hidden();
        }
        var cut = entry.ArCut;
        await ar.ReadInUowAsync(ledger.Scope(db.CurrentTenantId), access.ActorId, cut?.FrontierProof is null
            ? new(scope.Ledger.BusinessDate) : new(cut.AsOf, cut.KnowledgeCut, cut.CommitSequence, cut.FrontierProof), ct);
    }

    public Task<CreditWriteResultV1> WriteResultAsync(Guid context, string key, string? method, string? route, CancellationToken ct)
        => Run(context, ResultAction, false, async (access, scope, token) =>
        {
            if (!CanonicalGuid(key, out _) || method != "POST" || route is null) throw GlSourceWireV1.Hidden();
            var query = new CreditCommandQueryRefV1(key, method, route);
            var id = BookingId(scope.Ledger.Id, access.ActorId, query);
            var entry = await bookings.Find(scope.Ledger.Id, id, "command", token);
            if (entry is null || entry.Actor != access.ActorId || entry.Result.CommandQueryRef != query
                || await journal.ReadCommitted(JournalOwner, id, token) is not { Contract: BookingContract, State: "COMMITTED" })
                throw GlSourceWireV1.Hidden();
            await DiscloseBooking(context, access, scope, entry, token);
            return entry.Result;
        }, ct);

    public Task<CreditReservationV1> ReservationAsync(Guid context, Guid id, CancellationToken ct)
        => Lookup(context, id, "reservation", result => result.Reservation, ct);

    public Task<CreditExceptionV1> ExceptionAsync(Guid context, Guid id, CancellationToken ct)
        => Lookup(context, id, "exception", result => result.Exception, ct);

    private Task<T> Lookup<T>(Guid context, Guid id, string kind, Func<CreditWriteResultV1, T?> select,
        CancellationToken ct) where T : class => Run(context, ResultAction, false, async (access, scope, token) =>
    {
        var entry = await bookings.Find(scope.Ledger.Id, id, kind, token) ?? throw GlSourceWireV1.Hidden();
        await DiscloseBooking(context, access, scope, entry, token);
        return select(entry.Result) ?? throw GlSourceWireV1.Hidden();
    }, ct);

    private async Task<CreditWriteResultV1> Save(Session s, string status, CancellationToken ct,
        CreditReservationV1? reservation = null, CreditExceptionV1? exception = null, CreditCutoverV1? admin = null,
        CreditEvaluationViewV1? evaluation = null, CreditChangeV1? change = null, CreditFinalProofV1? final = null,
        Guid? requester = null, Guid? reviewer = null, CreditRefV1? evidence = null, string kind = "WRITE")
    {
        var digest = Digest(BookingContract, new { s.Operation, s.Query, s.Revision, s.Actor, Input = Hash(s.Body),
            status, reservation, exception, admin, evaluation, final });
        var receipt = new CreditRefV1(JournalOwner, "FinanceReceipt", s.Operation.ToString("D"), "1", kind, digest);
        var result = new CreditWriteResultV1(kind, status, s.Query, receipt, reservation, exception, admin, evaluation, final);
        var orders = s.Sales.Orders.Select(x => x.OrderId).ToArray();
        var entry = new CreditEventV1(s.Operation, s.Actor, s.Ledger, s.Partner.Id, s.Intent.Order, orders, s.Revision,
            result, change, requester, reviewer, evidence, s.Cut.Ar?.Cut, s.Use is null ? null : Bytes(s.Use), s.Locks);
        await bookings.Append(entry, ct);
        await journal.Store(JournalOwner, BookingContract, s.Operation, s.Actor, s.Body, new EvaluationOriginalBytes(Bytes(result)),
            orders.Append(s.Partner.Id).ToArray(), new { kind, status, s.Actor, s.Operation, s.Revision, digest,
                Policy = s.Policy.Digest, Prior = s.Intent.Prior?.Operation, Evidence = evidence?.Digest, reviewer }, ct);
        return result;
    }
}
