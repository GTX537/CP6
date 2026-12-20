using System.Data;
using System.Data.Common;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Integration;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using static CP6.Core.Services.Fin.CreditIdentityWireV1;

namespace CP6.Tests.Fin;

public sealed partial class CreditPolicyRegistryPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task WP1107_reduction_rollback_original_and_stale_schedule_rejection()
    {
        var (setup, bp, inventory) = await BookingFixture(32, 32);
        var command = await TransferInput(setup, inventory, true);
        var bad = command with { Slices = [command.Slices.Single() with { ScheduleId = NewKey() }] };
        await using var read = Context(setup);
        var owner = ExposureOwner(read, setup);
        await using (var db = Context(setup))
        await using (var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            var participant = new SalesExposureReductionParticipant(ExposureOwner(db, setup));
            Assert.Equal("ORDER_CHANGED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                participant.ReduceAsync(tx.GetDbTransaction(), setup.ContextId, bad,
                    SimulatedOwner(db, setup, BpUseParticipant.SalesOwner), default))).Message);
            await tx.RollbackAsync();
        }
        await using (var db = Context(setup))
        await using (var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            var participant = new SalesExposureReductionParticipant(ExposureOwner(db, setup));
            var result = await participant.ReduceAsync(tx.GetDbTransaction(), setup.ContextId, command,
                SimulatedOwner(db, setup, BpUseParticipant.SalesOwner), default);
            Assert.Equal("-32", Assert.Single(result.Final!.Transfers).SignedAmount);
            Assert.Equal("RELEASED", result.Final.Transfers[0].Stage);
            await tx.CommitAsync();
        }
        var recovered = await owner.WriteResultAsync(setup.ContextId, command.CommandId, "POST",
            CreditExposureOwnerV1.ReductionRoute, default);
        Assert.Equal("SALES_REDUCTION", recovered.Kind);
        Assert.Equal("0", (await owner.PartnerAsync(setup.ContextId, bp, Action, null, default)).Exposure.TotalExposure.Value!.Amount);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1107_ar_post_uses_real_binding_and_transfers_exactly_once_or_rolls_back()
    {
        var (setup, bp, inventory) = await BookingFixture(25, 25);
        var command = await TransferInput(setup, inventory, false);
        var schedule = inventory.Orders.Single().Schedules.Single();
        var basis = new ArSourceRefV1(OrderSourceReader.RequirementSourceOwner, Guid.Parse(schedule.ScheduleId), 1,
            "BILLING_SLICE", schedule.ScheduleDigest);
        var id = Guid.NewGuid();
        var original = Bytes(new { simulated = true, id, basis, amount = "25" });
        var obligation = new ArSourceFactV1(id, "D13_OBLIGATION", new("Finance AR", id, 1, "D13_OBLIGATION", Hash(original)),
            Guid.NewGuid(), inventory.Orders.Single().CustomerKey, "CNY", "CNY", LedgerDate, 25, 25, original, [],
            LedgerDate.AddDays(30), basis);
        var scope = await InUow(setup, db => Registry(db).FindCurrentInUowAsync(setup.Actor, setup.Source, default));
        var pin = command.PolicyRef;
        var source = new CreditRefV1(pin.Owner, pin.Type, pin.Id, pin.Version, pin.Purpose, pin.Digest);
        var bytes = Bytes(source);
        var alias = Guid.NewGuid();
        var body = new CreditRefBindingBodyV1(alias, "1", ProofFor(scope), source, Convert.ToBase64String(bytes), Hash(bytes),
            SimProof("POLICY") with { Digest = source.Digest }, CreditExposureOwnerV1.ArConsumer, source.Type, source.Purpose,
            alias.ToString("D"), "1", "BOUND_CREDIT_REFERENCE", [new("REF_ID", source.Id, alias.ToString("D"), SimProof("REF"))]);
        var digest = Digest(RefContract, body);
        var binding = new CreditRefBindingV1(body, digest, new(AdapterOwner, body.AdapterId, body.AdapterVersion, digest, body.AdapterPurpose));
        await RegisterReference(setup, scope, binding);
        command = command with { PolicyBinding = binding.Target, Obligations = [obligation] };
        await using var reader = Context(setup);
        var owner = ExposureOwner(reader, setup);
        await using (var db = Context(setup))
        await using (var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            var participant = new FinArFinalPostParticipant(ExposureOwner(db, setup));
            var failure = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                participant.PostAsync(tx.GetDbTransaction(), setup.ContextId, command,
                    SimulatedOwner(db, setup, "WRONG_OWNER"), default));
            Assert.Equal("OWNER_PARTICIPANT_UNPROVEN", failure.Message);
            await tx.RollbackAsync();
        }
        var before = (await owner.PartnerAsync(setup.ContextId, bp, Action, null, default)).Exposure;
        Assert.Equal(("25", "0"), (before.OrderUnbilledExposure.Value!.Amount, before.ArBookedExposure.Value!.Amount));
        var trace = new BookingLockProbe(setup, bp, CreditExposureOwnerV1.ArRoute, command.CommandId);
        await using (var db = Context(setup, trace))
        await using (var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            var participant = new FinArFinalPostParticipant(ExposureOwner(db, setup));
            var result = await participant.PostAsync(tx.GetDbTransaction(), setup.ContextId, command,
                SimulatedOwner(db, setup, "Finance AR"), default);
            Assert.Equal(source, result.Final!.Binding!.SourceRef);
            Assert.Equal(id, Assert.Single(result.Final.Transfers).ObligationId);
            await trace.AssertEvent(db, result);
            await tx.CommitAsync();
        }
        var after = (await owner.PartnerAsync(setup.ContextId, bp, Action, null, default)).Exposure;
        Assert.Equal(("0", "25", "25"), (after.OrderUnbilledExposure.Value!.Amount, after.ArBookedExposure.Value!.Amount,
            after.TotalExposure.Value!.Amount));
        var recovered = await owner.WriteResultAsync(setup.ContextId, command.CommandId, "POST", CreditExposureOwnerV1.ArRoute, default);
        Assert.Equal("AR_FINAL_POST", recovered.Kind);
        Assert.Equal(binding.Target, recovered.Final!.Binding!.TargetRef);
        var posted = Assert.Single(recovered.Final.Aggregates);
        Assert.Equal(original, posted.Original);
        Assert.Equal(new CreditMoneyV1("CNY", "25"), posted.Open);
        Assert.Equal("AR_OPEN", Assert.Single(recovered.Final.LineageSuccessors).Stage);
        // 销售后续目录若仍宣称原交期未开票，不能覆盖已转应收的本地后继。
        var previous = await reader.Database.SqlQuery<byte[]>($"""
            SELECT body AS "Value" FROM cp6_fin_credit_v1.exposure_directories WHERE tenant_id={setup.Target.TenantId}
            """).SingleAsync();
        var stale = Read<CreditExposureDirectoryBodyV1>(previous) with { Revision = 2, SourceAsOf = UtcText(DateTimeOffset.UtcNow) };
        await InUow(setup, async sourceDb =>
        {
            await InsertExposureDirectory(sourceDb, setup, stale);
            return true;
        });
        var unproven = (await owner.PartnerAsync(setup.ContextId, bp, Action, null, default)).Exposure;
        Assert.Equal("UNKNOWN", unproven.Completeness);
        Assert.Null(unproven.TotalExposure.Value);
    }

    private async Task<CreditFinalInputV1> TransferInput(Fixture setup, CreditSalesInventoryV1 inventory, bool reduce)
    {
        await using var db = Context(setup);
        var order = inventory.Orders.Single();
        var context = await ExposureOwner(db, setup).OrderAsync(setup.ContextId, order.OrderId, Action, default);
        var raw = await db.Database.SqlQuery<byte[]>($"""
            SELECT body AS "Value" FROM cp6_fin_credit_v1.exposure_directories WHERE tenant_id={setup.Target.TenantId}
            """).SingleAsync();
        var stage = Read<CreditExposureDirectoryBodyV1>(raw).Lineages.Single();
        return new(NewKey(), context.Subject!, context.PolicyRef!, [new(stage.Schedule.LineId, stage.Schedule.ScheduleId,
            stage.Schedule.Quantity, reduce ? "0" : stage.CommittedAmount, stage.LineageId, stage.Id,
            reduce ? "-" + stage.CommittedAmount : "0")], null, null, Reduction: reduce ? new("SALES_CANCEL", stage.Currency,
                stage.CommittedAmount, "0", "-" + stage.CommittedAmount) : null);
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1107_approval_requires_independent_current_reviewer_and_committed_subject_evidence()
    {
        var (setup, bp, inventory) = await BookingFixture(25, 0, manual: true);
        var intent = await ReserveIntent(setup, inventory.Orders.Single().OrderId);
        await using var db = Context(setup);
        var owner = ExposureOwner(db, setup);
        var request = await owner.RequestAsync(setup.ContextId, new(NewKey(), intent.EvaluationRef, "隔离模拟特批"), default);
        var pending = request.Exception!;
        var evidence = SimRef("FinanceApproval") with { Owner = "FIN-CREDIT", Purpose = "EXCEPTION_DECISION" };
        var command = new CreditDecisionV1(NewKey(), "APPROVED", new("CNY", "30"),
            UtcText(DateTimeOffset.UtcNow.AddSeconds(240)), evidence, "隔离模拟批准");
        Assert.Equal(403, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            owner.DecideAsync(setup.ContextId, pending.Id, command, pending.ETag, default))).Status);
        var reviewer = setup with { Actor = Guid.NewGuid(), ContextId = Guid.NewGuid() };
        db.Sys_Users.Add(new() { Id = reviewer.Actor, RoleId = Role, UserName = "隔离审核-" + NewKey()[..8] });
        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_mfg_v1.members(tenant_id,ledger_id,subject_id)
                VALUES ({setup.Target.TenantId},{setup.Ledger},{reviewer.Actor});
            INSERT INTO cp6_fin_mfg_v1.contexts(token,tenant_id,ledger_id,subject_id,expires_at)
                VALUES ({reviewer.ContextId},{setup.Target.TenantId},{setup.Ledger},{reviewer.Actor},clock_timestamp()+interval '1 hour')
            """);
        var review = ExposureOwner(db, reviewer);
        Assert.Equal("EXCEPTION_EVIDENCE_UNPROVEN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
            review.DecideAsync(reviewer.ContextId, pending.Id, command, pending.ETag, default))).Message);
        await InUow(setup, async source =>
        {
            var claim = CreditExposureOwnerV1.DecisionClaim(pending, reviewer.Actor, command);
            await Evidence(source, setup, "EXCEPTION_DECISION", evidence, claim);
            Assert.False(await new CreditRegistryStoreV1(source).HasEvidence(setup.Ledger, "EXCEPTION_DECISION", evidence,
                claim, default, committedOnly: true));
            return true;
        });
        var approved = await review.DecideAsync(reviewer.ContextId, pending.Id, command, pending.ETag, default);
        Assert.Equal("APPROVED", approved.Status);
        Assert.Equal(Bytes(approved), Bytes(await review.DecideAsync(reviewer.ContextId, pending.Id, command, pending.ETag, default)));
        owner = ExposureOwner(db, setup);
        var reservation = await owner.ReserveAsync(setup.ContextId, intent with { ExceptionId = pending.Id }, default);
        review = ExposureOwner(db, reviewer);
        await review.RevokeAsync(reviewer.ContextId, pending.Id, new(NewKey()), approved.Exception!.ETag, default);
        var rejected = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Consume(setup, reservation.Reservation!, true));
        Assert.Equal("EXCEPTION_INVALID", rejected.Message);
        Assert.Equal("25", (await ExposureOwner(db, setup).PartnerAsync(setup.ContextId, bp, Action, null, default)).ActiveReserved.Value!.Amount);
    }
}
