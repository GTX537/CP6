using System.Data;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Fin;
using CP6.Entity.DomainModels.Erp;
using CP6.Tests.Platform;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using static CP6.Core.Services.Fin.CreditIdentityWireV1;

namespace CP6.Tests.Fin;

public sealed partial class CreditPolicyRegistryPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task WP1107_reserve_race_recomputes_and_replays_only_committed_intent()
    {
        var (setup, partner, inventory) = await BookingFixture(80, 0, second: true);
        var commands = await Task.WhenAll(inventory.Orders.Select(order => ReserveIntent(setup, order.OrderId)));
        var attempts = await Task.WhenAll(commands.Select(async command =>
        {
            await using var db = Context(setup);
            try { return await ExposureOwner(db, setup).ReserveAsync(setup.ContextId, command, default); }
            catch (OrderPriceCorrectionException error) when (error.Message == "EXPOSURE_CHANGED") { return null; }
        }));
        var winner = Assert.Single(attempts, x => x?.Reservation?.State == "RESERVED")!;
        var original = commands.Single(c => c.CommandId == winner.CommandQueryRef.CommandId);
        await using var lookup = Context(setup);
        var owner = ExposureOwner(lookup, setup);
        Assert.Equal(Bytes(winner), Bytes(await owner.ReserveAsync(setup.ContextId, original, default)));
        Assert.Equal("COMMAND_KEY_REUSED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            owner.ReserveAsync(setup.ContextId, original with { EvaluationRef = commands.Single(c => c != original).EvaluationRef }, default))).Message);
        Assert.Equal("80", (await owner.PartnerAsync(setup.ContextId, partner, Action, null, default)).ActiveReserved.Value!.Amount);
        Assert.Equal("WRITER_EPOCH_RETIRED", await LegacyWrite(setup, inventory.Orders[0].OrderId));
        var res = winner.Reservation!;
        Assert.Equal(412, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            owner.ReleaseAsync(setup.ContextId, res.Id, new(NewKey()), "\"other\"", default))).Status);
        var release = new CreditCommandV1(NewKey());
        var result = await owner.ReleaseAsync(setup.ContextId, res.Id, release, res.ETag, default);
        Assert.Equal("RELEASED", result.Reservation!.State);
        Assert.Equal(Bytes(result), Bytes(await owner.ReleaseAsync(setup.ContextId, res.Id, release, res.ETag, default)));
        Assert.Equal("0", (await owner.PartnerAsync(setup.ContextId, partner, Action, null, default)).ActiveReserved.Value!.Amount);
        var other = inventory.Orders.Single(o => o.OrderId.ToString("D") != res.Subject.OrderRef.Id);
        var fresh = await ReserveIntent(setup, other.OrderId);
        var otherOwner = ExposureOwner(lookup, setup);
        var second = (await otherOwner.ReserveAsync(setup.ContextId, fresh, default)).Reservation!;
        Assert.Equal(res.Revision, second.Revision);
        Assert.Equal(412, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            otherOwner.ReleaseAsync(setup.ContextId, second.Id, new(NewKey()), res.ETag, default))).Status);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1107_lost_commit_preserves_delta_and_final_rollback_restores_reservation()
    {
        var (setup, partner, inventory) = await BookingFixture(32, 25);
        var order = Assert.Single(inventory.Orders);
        var intent = await ReserveIntent(setup, order.OrderId);
        await using (var lost = Context(setup, new LoseCommitReply()))
            Assert.Equal("IAM_OPERATION_UNKNOWN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                ExposureOwner(lost, setup).ReserveAsync(setup.ContextId, intent, default))).Message);
        await using var read = Context(setup);
        var owner = ExposureOwner(read, setup);
        var saved = await owner.WriteResultAsync(setup.ContextId, intent.CommandId, "POST", CreditExposureOwnerV1.ReservationRoute, default);
        var res = saved.Reservation!;
        Assert.Equal("7", res.Delta);
        Assert.Equal("32", (await owner.PartnerAsync(setup.ContextId, partner, Action, null, default)).Exposure.TotalExposure.Value!.Amount);
        await Consume(setup, res, commit: false);
        Assert.Equal("RESERVED", (await owner.ReservationAsync(setup.ContextId, res.Id, default)).State);
        await Consume(setup, res, commit: true);
        var after = (await owner.PartnerAsync(setup.ContextId, partner, Action, null, default)).Exposure;
        Assert.Equal("32", after.OrderUnbilledExposure.Value!.Amount);
        Assert.Equal("0", after.ActiveReservedDelta.Value!.Amount);
        Assert.Equal("RESERVATION_TERMINAL", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            owner.ReleaseAsync(setup.ContextId, res.Id, new(NewKey()), res.ETag, default))).Message);
        var ship = await ReserveIntent(setup, order.OrderId, "SHIP_AUTHORIZE");
        var dispatch = (await owner.ReserveAsync(setup.ContextId, ship, default)).Reservation!;
        Assert.Equal("0", dispatch.Delta);
        await Consume(setup, dispatch, commit: true);
        Assert.Equal("32", (await owner.PartnerAsync(setup.ContextId, partner, Action, null, default)).Exposure.TotalExposure.Value!.Amount);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1107_second_schedule_failure_cannot_commit_outer_use_or_partial_shipment()
    {
        var (setup, partner, inventory) = await BookingFixture(50, 25, schedules: 2);
        var intent = await ReserveIntent(setup, inventory.Orders.Single().OrderId, "SHIP_AUTHORIZE");
        await using var read = Context(setup);
        var owner = ExposureOwner(read, setup);
        var res = (await owner.ReserveAsync(setup.ContextId, intent, default)).Reservation!;
        Assert.Equal("0", res.Delta);
        var shipment = res.Slices.Select((x, index) => new CreditShipmentV1(x.LineId, x.ScheduleId,
            res.Subject.LineScheduleRefs.Single(r => r.Id == x.ScheduleId).Digest, index == 0 ? "0.4" : "1.0000001")).ToArray();
        var input = new CreditFinalInputV1(NewKey(), res.Subject, res.PolicyRef, res.Slices, res.Id, res.ETag, Shipment: shipment);
        await using (var db = Context(setup))
        await using (var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            var service = new SalesCreditParticipant(ExposureOwner(db, setup));
            var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => service.ConsumeAsync(
                tx.GetDbTransaction(), setup.ContextId, input, SimulatedOwner(db, setup, BpUseParticipant.SalesOwner), default));
            Assert.Equal("SHIPMENT_SUBJECT_INVALID", error.Message);
            var aborted = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => tx.CommitAsync());
            Assert.Equal(Npgsql.PostgresErrorCodes.ForeignKeyViolation, aborted.SqlState);
        }
        Assert.Equal(0L, await read.Database.SqlQuery<long>($"""
            SELECT count(*) AS "Value" FROM main_bp.use_receipts WHERE tenant_id={setup.Target.TenantId}
            """).SingleAsync());
        Assert.Equal("RESERVED", (await owner.ReservationAsync(setup.ContextId, res.Id, default)).State);
        await using (var db = Context(setup))
        await using (var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            var service = new SalesCreditParticipant(ExposureOwner(db, setup));
            var partial = input with { CommandId = NewKey(), Shipment = [shipment[0]] };
            var result = await service.ConsumeAsync(tx.GetDbTransaction(), setup.ContextId, partial,
                SimulatedOwner(db, setup, BpUseParticipant.SalesOwner), default);
            Assert.All(result.Final!.Transfers, row => Assert.Equal("0", row.SignedAmount));
            await tx.CommitAsync();
        }
        var cut = (await owner.PartnerAsync(setup.ContextId, partner, Action, null, default)).Exposure;
        Assert.Equal(("50", "0"), (cut.TotalExposure.Value!.Amount, cut.ActiveReservedDelta.Value!.Amount));
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1107_options_and_certified_schedule_targets_require_full_authority_and_exact_sum()
    {
        var (setup, bp, inventory) = await BookingFixture(32, 12, schedules: 2);
        var order = inventory.Orders.Single();
        await using var db = Context(setup);
        var service = ExposureOwner(db, setup);
        var number = await db.Orders.Where(row => row.Id == order.OrderId).Select(row => row.WebOrderNo).SingleAsync();
        var options = await service.OptionsAsync(number, default);
        Assert.Equal(order.OrderId, options.OrderId);
        Assert.Equal(setup.ContextId, Assert.Single(options.Books).Context);
        Assert.Contains("credit-reserve", options.Actions);
        var missing = await ReserveIntent(setup, order.OrderId);
        Assert.Equal("SALES_ALLOCATION_UNPROVEN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            service.ReserveAsync(setup.ContextId, missing, default))).Message);
        var original = Read<CreditExposureDirectoryBodyV1>(await db.Database.SqlQuery<byte[]>($"""
            SELECT body AS "Value" FROM cp6_fin_credit_v1.exposure_directories WHERE tenant_id={setup.Target.TenantId}
            """).SingleAsync());
        async Task Publish(long revision, string last, string first = "15", CreditReservationRevisionV1[]? included = null)
        {
            var source = original with { Revision = revision, SourceAsOf = UtcText(DateTimeOffset.UtcNow),
                SalesTargets = [new(order.Schedules[0], new("CNY", first)), new(order.Schedules[1], new("CNY", last))],
                Reservations = included ?? [] };
            await InUow(setup, async provider =>
            {
                await InsertExposureDirectory(provider, setup, source);
                return true;
            });
        }
        await Publish(2, "16");
        var wrong = await ReserveIntent(setup, order.OrderId);
        Assert.Equal("SALES_ALLOCATION_UNPROVEN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            service.ReserveAsync(setup.ContextId, wrong, default))).Message);
        await Publish(3, "17");
        var command = await ReserveIntent(setup, order.OrderId);
        var trace = new BookingLockProbe(setup, bp, CreditExposureOwnerV1.ReservationRoute, command.CommandId);
        await using var writer = Context(setup, trace);
        var saved = await ExposureOwner(writer, setup).ReserveAsync(setup.ContextId, command, default);
        var entry = await trace.AssertEvent(db, saved);
        Assert.Equal(new[] { "3", "5" }, saved.Reservation!.Slices.Select(x => x.Delta).Order());
        await Publish(4, "18", "14", entry.Change!.Reservations);
        var before = (await service.PartnerAsync(setup.ContextId, bp, Action, null, default)).Exposure;
        Assert.Equal(("8", "32"), (before.ActiveReservedDelta.Value!.Amount, before.TotalExposure.Value!.Amount));
        var next = (await ReserveIntent(setup, order.OrderId)) with { Supersedes = saved.Reservation.Id };
        var successor = await service.ReserveAsync(setup.ContextId, next, default);
        Assert.Equal(new[] { "2", "6" }, successor.Reservation!.Slices.Select(x => x.Delta).Order());
        var adjusted = successor.Evaluation!.Exposure;
        Assert.Equal(("0", "24", "32"), (adjusted.ActiveReservedDelta.Value!.Amount, adjusted.TotalExposure.Value!.Amount,
            successor.Evaluation.Evaluation.ProjectedPolicyAmount));
        Assert.NotEqual(before.Digest, adjusted.Digest);
        Assert.Equal(new CreditReservationDeductionV1(before.Digest!, saved.Reservation.Id, saved.Reservation.ETag, "8"),
            adjusted.Deduction);
        Assert.Equal(Digest("FIN-CREDIT/1/CUT-EXCLUDING-RESERVATION", adjusted with { Digest = null }), adjusted.Digest);
        var snapshot = successor.Evaluation.Evaluation.ExposureRef!;
        Assert.Equal(adjusted.Digest, snapshot.Digest);
        Assert.Equal(CreditExposureDirectoryV1.StableId("CUT", adjusted.Digest!), Guid.Parse(snapshot.Id));
        Assert.Equal(Bytes(successor.Evaluation), Bytes(await service.EvaluationAsync(setup.ContextId, successor.Reservation.Id, default)));
        Assert.Equal(Bytes(successor), Bytes(await service.ReserveAsync(setup.ContextId, next, default)));
        Assert.Equal(Bytes(successor), Bytes(await service.WriteResultAsync(setup.ContextId, next.CommandId, "POST",
            CreditExposureOwnerV1.ReservationRoute, default)));
        Assert.Equal(Bytes(saved), Bytes(await service.WriteResultAsync(setup.ContextId, command.CommandId, "POST",
            CreditExposureOwnerV1.ReservationRoute, default)));
        Assert.Equal("SUPERSEDED", (await service.ReservationAsync(setup.ContextId, saved.Reservation.Id, default)).State);
        var after = (await service.PartnerAsync(setup.ContextId, bp, Action, null, default)).Exposure;
        Assert.Equal(("8", "32"), (after.ActiveReservedDelta.Value!.Amount, after.TotalExposure.Value!.Amount));
        db.Sys_RoleActions.Remove(await db.Sys_RoleActions.SingleAsync(row => row.RoleId == Role
            && row.MenuId == setup.MenuId && row.ActionCode == "credit-options-read"));
        await db.SaveChangesAsync();
        await AssertHidden(() => service.OptionsAsync(number, default));
    }

    private static string NewKey() => Guid.NewGuid().ToString("D");

    private async Task<CreditReserveV1> ReserveIntent(Fixture setup, Guid order, string action = Action)
    {
        await using var db = Context(setup);
        var service = ExposureOwner(db, setup);
        var view = await service.OrderAsync(setup.ContextId, order, action, default);
        var evaluation = await service.EvaluateAsync(setup.ContextId, EvaluateInput(view), default);
        return new(NewKey(), evaluation.EvaluationRef, null, null);
    }

    private async Task<(Fixture, Guid, CreditSalesInventoryV1)> BookingFixture(int target, int current, bool second = false, bool manual = false, int schedules = 1)
    {
        var setup = await Seed();
        await Bind(setup);
        var policy = Policy(setup, "BLOCK", manual ? "MANUAL_REVIEW" : "ZERO_LIMIT", EffectiveFrom, null) with
        {
            ProtectedActions = [new(Action, true, true), new("SHIP_AUTHORIZE", true, true), new("ORDER_CONFIRM", true, true)]
        };
        policy = policy with { Digest = CreditPolicyWireV1.DigestOf(policy) };
        await Approve(setup, policy);
        await RegisterPolicy(setup, policy);
        var (bp, _, inventory) = await SeedCreditExposure(setup, target, second, manual ? "0" : "100", schedules);
        await CertifyEmptyCreditAr(setup);
        await InstallUseProfile(setup, bp);
        var stages = inventory.Orders.SelectMany(o => o.Schedules).Select(x =>
            new CreditLineageRevisionV1(Guid.NewGuid(), Guid.NewGuid(), 1, null, x,
                current == 0 ? "DRAFT_UNBOOKED" : "ORDER_UNBILLED", "CNY",
                current.ToString(System.Globalization.CultureInfo.InvariantCulture), null,
                "LEGACY_ADOPTION", SimRef("ADOPTION"), Guid.NewGuid())).ToArray();
        await InUow(setup, async db =>
        {
            await InsertExposureDirectory(db, setup, new(setup.Source, bp, 1, LedgerDate, UtcText(DateTimeOffset.UtcNow),
                inventory.Digest, stages, []));
            return true;
        });
        await using var context = Context(setup);
        var owner = ExposureOwner(context, setup);
        var prepare = await owner.CutoverAsync(setup.ContextId, "prepare",
            new(NewKey(), bp, Action, UtcText(DateTimeOffset.UtcNow.AddMinutes(10))), null, default);
        var active = await owner.CutoverAsync(setup.ContextId, "activate",
            new(NewKey(), bp, Action, null), prepare.Cutover!.ETag, default);
        Assert.Equal("ACTIVE", active.Cutover!.State);
        return (setup, bp, inventory);
    }

    private async Task InstallUseProfile(Fixture setup, Guid bp)
    {
        await using var db = Context(setup);
        var tenant = setup.Target.TenantId;
        var legal = setup.Target.LegalEntityKey;
        db.MasterBases.Add(new CP6.Entity.DomainModels.Common.MasterBase { BaseCd = "SIM", BaseName = "隔离模拟据点" });
        await db.SaveChangesAsync();
        var row = await db.BusinessPartners.AsNoTracking().SingleAsync(x => x.Id == bp);
        var original = Bytes(new { simulated = true, financeLinks = Array.Empty<object>() });
        var encrypted = creditProtection.CreateProtector(BusinessPartnerWorkspaceV1.ProfileOwner, tenant.ToString("D"),
            "revision", bp.ToString("D")).Protect(original);
        await using var tx = await db.Database.BeginTransactionAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO main_bp.scopes VALUES({tenant},{legal},{legal},true,1,'BP-NORM-U15.0-1',true);
            INSERT INTO main_bp.bases VALUES({tenant},{legal},'SIM',true,'1');
            SELECT main_bp.lock_use_scope({tenant},{legal},true);
            INSERT INTO main_bp.heads(tenant_id,bp_id,legal_entity_key,registration,revision)
                VALUES({tenant},{bp},{legal},'REGISTERED',1);
            INSERT INTO main_bp.profile_revisions(tenant_id,legal_entity_key,bp_id,revision,row_version,content_hash,protected_body,recorded_at)
                VALUES({tenant},{legal},{bp},1,{row.RowVersion},{Hash(original)},{encrypted},clock_timestamp());
            INSERT INTO main_bp.relations(tenant_id,legal_entity_key,bp_id,slot,target_id)
                SELECT {tenant},{legal},{bp},slot,{bp} FROM unnest(ARRAY['CUSTOMER_AR','AR_BILLING','BILLING_RECEIPT']) slot;
            INSERT INTO main_bp.use_writer_scopes(tenant_id,legal_entity_key,primary_writer)
                VALUES({tenant},{legal},'WORKSPACE');
            """);
        foreach (var (field, value) in new[] { ("commercialCurrency", "CNY"), ("salesStaffCd", "SIM"), ("businessStaffCd", "SIM") })
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO main_bp.option_values VALUES({tenant},{legal},{field},{value},{value},
                    {BusinessPartnerWorkspaceV1.DirectoryOwner},{field},'1',{InputDigest},true)
                """);
        await tx.CommitAsync();
    }

    private async Task<string> LegacyWrite(Fixture setup, Guid order)
    {
        await using var db = Context(setup);
        var ex = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE public."T_Order" SET "CustomerCd"="CustomerCd" WHERE "TenantId"={setup.Target.TenantId} AND "Id"={order}
            """));
        return ex.MessageText;
    }

    private async Task Consume(Fixture setup, CreditReservationV1 reservation, bool commit)
    {
        var input = new CreditFinalInputV1(NewKey(), reservation.Subject, reservation.PolicyRef, reservation.Slices,
            reservation.Id, reservation.ETag, Shipment: reservation.Subject.Action == "SHIP_AUTHORIZE"
                ? reservation.Slices.Select(x => new CreditShipmentV1(x.LineId, x.ScheduleId,
                    reservation.Subject.LineScheduleRefs.Single(r => r.Id == x.ScheduleId).Digest, x.Quantity)).ToArray() : null);
        var trace = new BookingLockProbe(setup, Guid.Parse(reservation.Subject.PartnerRef.Id), CreditExposureOwnerV1.ConsumeRoute, input.CommandId);
        await using var db = Context(setup, trace);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        var participant = new SalesCreditParticipant(ExposureOwner(db, setup));
        var result = await participant.ConsumeAsync(tx.GetDbTransaction(), setup.ContextId, input,
            SimulatedOwner(db, setup, BpUseParticipant.SalesOwner), default);
        Assert.Equal("CONSUMED", result.Status);
        var persisted = await trace.AssertEvent(db, result);
        Assert.NotNull(persisted.UseReceipt);
        Assert.False(Read<BpUseReceipt>(persisted.UseReceipt).IsReusablePermit);
        if (commit) await tx.CommitAsync();
        else await tx.RollbackAsync();
    }

    private static CreditOwnerApplyV1 SimulatedOwner(CP6Context db, Fixture setup, string owner) =>
        async (transaction, id, input, ct) =>
        {
            Assert.Same(transaction, db.Database.CurrentTransaction!.GetDbTransaction());
            var result = new { simulated = true, owner, id, input.Subject.OrderRef, input.Slices };
            await new CP6.Core.Services.Integration.MainOwnerOperationJournalV1(db).Store(owner, "SIMULATED-CREDIT/1", id,
                setup.Actor, Bytes(input), result, [Guid.Parse(input.Subject.OrderRef.Id)], new { simulated = true }, ct);
            return new(owner, id, "1", CP6.Core.Services.Integration.MainOwnerOperationJournalV1.Encode(result));
        };
}
