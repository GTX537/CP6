using System.Data;
using System.Data.Common;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Fin;
using CP6.Entity.Contracts.FinCredit;
using CP6.WebApi.Controllers.Fin;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;

namespace CP6.Tests.Fin;

public sealed partial class CreditPolicyRegistryPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task WP1107_uncommitted_original_and_lock_registration_follow_savepoints()
    {
        var (setup, partner, inventory) = await BookingFixture(25, 0);
        var order = Assert.Single(inventory.Orders);
        var intent = await ReserveIntent(setup, order.OrderId, "ORDER_CONFIRM");
        await using var read = Context(setup);
        var owner = ExposureOwner(read, setup);
        var reserved = (await owner.ReserveAsync(setup.ContextId, intent, default)).Reservation!;
        var trace = new RootTrace();
        await using var db = Context(setup, trace);
        await using var outer = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        var participant = new SalesCreditParticipant(ExposureOwner(db, setup));
        var input = new CreditFinalInputV1(NewKey(), reserved.Subject, reserved.PolicyRef, reserved.Slices, reserved.Id, reserved.ETag);
        var book = new CreditBookingStoreV1(db);
        await outer.CreateSavepointAsync("before_participant");
        var applied = await participant.ConsumeAsync(outer.GetDbTransaction(), setup.ContextId, input,
            SimulatedOwner(db, setup, BpUseParticipant.SalesOwner), default);
        var operation = Guid.Parse(applied.FinanceReceipt.Id);
        Assert.Equal("CREDIT_ORIGINAL_PENDING", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            book.Find(setup.Ledger, operation, "command", default))).Message);
        await OrderSourceFacts.LockNative(db, order.OrderId, default);
        Assert.Equal(1, trace.Roots);
        await outer.RollbackToSavepointAsync("before_participant");
        Assert.Null(await book.Find(setup.Ledger, operation, "command", default));
        await outer.CreateSavepointAsync("new_attempt");
        await participant.ConsumeAsync(outer.GetDbTransaction(), setup.ContextId, input,
            SimulatedOwner(db, setup, BpUseParticipant.SalesOwner), default);
        await outer.ReleaseSavepointAsync("new_attempt");
        Assert.Equal("CREDIT_ORIGINAL_PENDING", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            book.Find(setup.Ledger, operation, "command", default))).Message);
        Assert.Equal(2, trace.Roots);
        await outer.RollbackAsync();
        await using (var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            Assert.Null(await book.Find(setup.Ledger, operation, "command", default));
            var (http, actor, catalog) = ExposureAuthorization(setup);
            var source = new CreditSalesExposureV1(db, new OrderReadOwnerV1(db, http, actor, catalog.Capture));
            await OrderSourceFacts.LockNative(db, order.OrderId, default);
            await source.Order(order.OrderId, setup.Actor, default);
            Assert.Equal(3, trace.Roots);
            await tx.RollbackAsync();
        }
        Assert.Equal("25", (await ExposureOwner(read, setup).PartnerAsync(setup.ContextId, partner, Action, null, default)).ActiveReserved.Value!.Amount);
    }

    private sealed class RootTrace : DbCommandInterceptor
    {
        public int Roots { get; private set; }
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("SELECT \"Id\" AS \"Value\" FROM public.\"T_Order\"") && command.CommandText.Contains("FOR UPDATE")) Roots++;
            return ValueTask.FromResult(result);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1107_closed_fields_precision_and_recovery_hidden_under_revocation()
    {
        var (setup, bp, inventory) = await BookingFixture(25, 0);
        var intent = await ReserveIntent(setup, inventory.Orders.Single().OrderId);
        await using var db = Context(setup);
        var owner = ExposureOwner(db, setup);
        var controller = new CreditControlController(null!)
            { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() } };
        var invalid = await controller.Reserve(owner, setup.ContextId,
            JsonSerializer.SerializeToElement(new { commandId = NewKey(), limit = "30" }), default);
        var response = Assert.IsType<ObjectResult>(invalid);
        Assert.Equal(400, response.StatusCode);
        Assert.Contains("/limit", JsonSerializer.Serialize(response.Value));
        foreach (var raw in new[] { new string('9', 38), new string('9', 30) + ".12345678" })
            Assert.Equal(raw, CreditAmount.Parse(raw, CreditAmountProfile.Positive).ToFieldString(CreditAmountProfile.Positive));
        foreach (var raw in new[] { new string('9', 39), "-0", "0", "1e9", "1.0" })
            Assert.Throws<FormatException>(() => CreditAmount.Parse(raw, CreditAmountProfile.Positive));
        var saved = await owner.ReserveAsync(setup.ContextId, intent, default);
        var reservation = saved.Reservation!;
        var missing = await Hidden(NewKey());
        Assert.Equal(missing, await Hidden(intent.CommandId.ToUpperInvariant()));
        var noObject = await ObjectHidden(NewKey());
        var wrong = intent with { EvaluationRef = intent.EvaluationRef with { Owner = "Main.Sales" }, CommandId = NewKey() };
        await AssertHidden(() => owner.ReserveAsync(setup.ContextId, wrong, default));
        // 只收回本夹具新建的租户角色动作，不改共用菜单。
        db.Sys_RoleActions.Remove(await db.Sys_RoleActions.SingleAsync(x => x.RoleId == Role
            && x.MenuId == setup.MenuId && x.ActionCode == "credit-result-read"));
        await db.SaveChangesAsync();
        Assert.Equal(missing, await Hidden(intent.CommandId));
        Assert.Equal(noObject, await ObjectHidden(reservation.Id.ToString("D")));
        Assert.Equal(missing, await Hidden(NewKey()));

        async Task<byte[]> Hidden(string key) => Body(await controller.Command(owner, setup.ContextId, key,
            "POST", CreditExposureOwnerV1.ReservationRoute, default));
        async Task<byte[]> ObjectHidden(string key) => Body(await controller.Reservation(owner, setup.ContextId, key, default));
        static byte[] Body(IActionResult reply)
        {
            var result = Assert.IsType<ObjectResult>(reply);
            Assert.Equal(404, result.StatusCode);
            return JsonSerializer.SerializeToUtf8Bytes(result.Value);
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1107_cutover_rollback_requires_clean_epoch_and_current_manifest()
    {
        var (setup, partner, inventory) = await BookingFixture(25, 0);
        await using var db = Context(setup);
        var owner = ExposureOwner(db, setup);
        var entry = CreditIdentityWireV1.Read<CreditEventV1>(await db.Database.SqlQuery<byte[]>($"""
            SELECT body AS "Value" FROM cp6_fin_credit_v1.booking_events WHERE tenant_id={setup.Target.TenantId}
                AND kind='ADMIN' ORDER BY revision DESC LIMIT 1
            """).SingleAsync());
        var args = new CreditAdminV1(NewKey(), partner, Action, null);
        var old = await owner.CutoverAsync(setup.ContextId, "rollback", args, entry.Result.Cutover!.ETag, default);
        Assert.Equal("ROLLED_BACK", old.Status);
        var order = inventory.Orders.Single();
        var intent = await ReserveIntent(setup, order.OrderId);
        Assert.Equal("CREDIT_WRITER_INACTIVE", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            owner.ReserveAsync(setup.ContextId, intent, default))).Message);
        var prepare = await owner.CutoverAsync(setup.ContextId, "prepare", args with
            { CommandId = NewKey(), Deadline = CreditIdentityWireV1.UtcText(DateTimeOffset.UtcNow.AddMinutes(10)) }, null, default);
        var active = await owner.CutoverAsync(setup.ContextId, "activate", args with { CommandId = NewKey() }, prepare.Cutover!.ETag, default);
        var res = (await owner.ReserveAsync(setup.ContextId, intent, default)).Reservation!;
        await owner.ReleaseAsync(setup.ContextId, res.Id, new(NewKey()), res.ETag, default);
        Assert.Equal("CUTOVER_ROLLBACK_FORBIDDEN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            owner.CutoverAsync(setup.ContextId, "rollback", args with { CommandId = NewKey() }, active.Cutover!.ETag, default))).Message);
    }
}
