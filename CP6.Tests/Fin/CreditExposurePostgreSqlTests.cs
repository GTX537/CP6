using System.Data;
using System.Data.Common;
using System.Security.Claims;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Sys;
using CP6.Entity.DomainModels.Erp;
using CP6.Entity.DomainModels.Sys;
using CP6.Tests.Platform;
using CP6.WebApi.Controllers.Fin;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using static CP6.Core.Services.Fin.CreditIdentityWireV1;

namespace CP6.Tests.Fin;

public sealed partial class CreditPolicyRegistryPostgreSqlTests
{
    private readonly EphemeralDataProtectionProvider creditProtection = new();

    [CurrentPermissionPostgresFact]
    public async Task WP1106_evaluation_original_key_successor_and_masked_reads_use_actual_owner_transactions()
    {
        var setup = await Seed();
        await Bind(setup);
        var policy = Policy(setup, "BLOCK", "ZERO_LIMIT", EffectiveFrom, null);
        await Approve(setup, policy);
        await RegisterPolicy(setup, policy);
        var (partner, order, inventory) = await SeedCreditExposure(setup);
        var unknown = await OrderContext();
        Assert.Equal("UNKNOWN", unknown.SourceCompleteness);
        var first = EvaluateInput(unknown);

        await using (var db = Context(setup, new LoseCommitReply()))
        {
            var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                ExposureOwner(db, setup).EvaluateAsync(setup.ContextId, first, default));
            Assert.Equal("IAM_OPERATION_UNKNOWN", error.Message);
        }
        await using (var db = Context(setup))
        {
            var key = CreditExposureDirectoryV1.StableId("EVALUATION_COMMAND",
                new { ledger = setup.Ledger, actor = setup.Actor, id = first.CommandId, Route = CreditExposureOwnerV1.EvaluationRoute });
            Assert.Equal(1L, await db.Database.SqlQuery<long>($"""
                SELECT count(*) AS "Value" FROM cp6_main_owner_v1.operations
                WHERE tenant_id={setup.Target.TenantId} AND owner='FIN-CREDIT' AND operation_id={key}
                """).SingleAsync());
        }
        var original = (await Original(first.CommandId)).Value;
        Assert.Equal("UNKNOWN", original.Evaluation.Evaluation.Outcome);
        Assert.False(original.Evaluation.ReservationAllowed);
        Assert.Equal(Bytes(original), Bytes(await Evaluate(first)));
        var conflict = Rehash(first with { RequestedAsOf = UtcText(DateTimeOffset.UtcNow.AddSeconds(-1)) });
        Assert.Equal("COMMAND_KEY_REUSED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Evaluate(conflict))).Message);

        await PublishExposureDirectory(setup, partner, inventory, 1, adopted: 1);
        await using (var db = Context(setup))
        {
            var manifest = await ExposureOwner(db, setup).AdoptionManifestAsync(setup.ContextId, partner, default);
            Assert.Equal(("BLOCKED", 1, 0, 2, 1), (manifest.State, manifest.DistinctLegacyOrderCount,
                manifest.FullyAdoptedOrderCount, manifest.ExposureEntryCount, manifest.AdoptedExposureEntryCount));
        }
        await CertifyEmptyCreditAr(setup);
        await PublishExposureDirectory(setup, partner, inventory, 2, adopted: 2);
        var ready = await OrderContext();
        Assert.Equal("COMPLETE", ready.SourceCompleteness);
        await using (var db = Context(setup))
        {
            var owner = ExposureOwner(db, setup);
            var manifest = await owner.AdoptionManifestAsync(setup.ContextId, partner, default);
            Assert.Equal(("ADOPTED", 1, 1, 2, 2), (manifest.State, manifest.DistinctLegacyOrderCount,
                manifest.FullyAdoptedOrderCount, manifest.ExposureEntryCount, manifest.AdoptedExposureEntryCount));
            var context = await owner.PartnerAsync(setup.ContextId, partner, Action, null, default);
            Assert.Equal(("0", "55", "5", "60"), (context.Exposure.ArBookedExposure.Value?.Amount,
                context.Exposure.OrderUnbilledExposure.Value?.Amount, context.Exposure.ActiveReservedDelta.Value?.Amount,
                context.Exposure.TotalExposure.Value?.Amount));
        }

        var interrupted = EvaluateInput(ready, original.EvaluationRef);
        await using (var db = Context(setup, new RejectSecondEvaluationWrite()))
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ExposureOwner(db, setup).EvaluateAsync(setup.ContextId, interrupted, default));
            Assert.Equal("隔离模拟第二条评估原件写入失败。", error.Message);
        }
        await using (var db = Context(setup))
        {
            Assert.Equal(1L, await db.Database.SqlQuery<long>($"""
                SELECT count(*) AS "Value" FROM cp6_main_owner_v1.operations
                WHERE tenant_id={setup.Target.TenantId} AND owner='FIN-CREDIT'
                """).SingleAsync());
        }
        var children = new[] { interrupted, EvaluateInput(ready, original.EvaluationRef) };
        var outcomes = await Task.WhenAll(children.Select(Capture));
        var winner = Assert.Single(outcomes.Where(x => x.Result is not null)).Result!;
        Assert.Equal("EVALUATION_SUCCESSOR_CONFLICT", Assert.Single(outcomes.Where(x => x.Reason is not null)).Reason);
        Assert.Equal(("PASS", "2", original.Evaluation.Evaluation.RootEvaluationId, original.EvaluationRef),
            (winner.Evaluation.Evaluation.Outcome, winner.Evaluation.Evaluation.Revision,
                winner.Evaluation.Evaluation.RootEvaluationId, winner.Evaluation.Evaluation.PredecessorRef));
        Assert.Equal(Bytes(original), Bytes((await Original(first.CommandId)).Value));
        await using (var db = Context(setup))
        {
            Assert.Equal(2L, await db.Database.SqlQuery<long>($"""
                SELECT count(*) AS "Value" FROM cp6_fin_credit_v1.exposure_directories
                WHERE tenant_id={setup.Target.TenantId} AND ledger_id={setup.Ledger} AND partner_id={partner}
                """).SingleAsync());
        }

        await using (var db = Context(setup))
        {
            var menu = await db.Sys_Menus.SingleAsync(row => row.MenuKey == "erp-order");
            db.Sys_RoleActions.Remove(await db.Sys_RoleActions.SingleAsync(row =>
                row.RoleId == Role && row.MenuId == menu.MenuId && row.ActionCode == "query"));
            await db.SaveChangesAsync();
        }
        await using (var db = Context(setup))
        {
            var controller = new CreditControlController(new CreditControlService(db));
            var owner = ExposureOwner(db, setup);
            var denied = Assert.IsType<ObjectResult>(await controller.Command(owner, setup.ContextId, first.CommandId,
                "POST", CreditExposureOwnerV1.EvaluationRoute, default));
            var absent = Assert.IsType<ObjectResult>(await controller.Command(owner, setup.ContextId, Guid.NewGuid().ToString("D"),
                "POST", CreditExposureOwnerV1.EvaluationRoute, default));
            Assert.Equal(404, denied.StatusCode);
            Assert.Equal(denied.StatusCode, absent.StatusCode);
            Assert.Equal(Bytes(denied.Value!), Bytes(absent.Value!));
            var malformed = Assert.IsType<ObjectResult>(await controller.Evaluation(owner, setup.ContextId,
                original.EvaluationRef.Id.ToUpperInvariant(), default));
            Assert.Equal(Bytes(absent.Value!), Bytes(malformed.Value!));
        }

        async Task<OrderCreditContextV1> OrderContext()
        {
            await using var db = Context(setup);
            return await ExposureOwner(db, setup).OrderAsync(setup.ContextId, order, Action, default);
        }
        async Task<CreditEvaluationResultV1> Evaluate(CreditEvaluateCommandV1 command)
        {
            await using var db = Context(setup);
            return await ExposureOwner(db, setup).EvaluateAsync(setup.ContextId, command, default);
        }
        async Task<CreditEvaluationTerminalV1> Original(string key)
        {
            await using var db = Context(setup);
            return await ExposureOwner(db, setup).CommandAsync(setup.ContextId, key, "POST", CreditExposureOwnerV1.EvaluationRoute, default);
        }
        async Task<(CreditEvaluationResultV1? Result, string? Reason)> Capture(CreditEvaluateCommandV1 command)
        {
            try { return (await Evaluate(command), null); }
            catch (OrderPriceCorrectionException error) { return (null, error.Message); }
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1106_credit_exposure_rejects_ar_and_stale_reservation_on_same_schedule()
    {
        var setup = await Seed();
        await Bind(setup);
        var policy = Policy(setup, "BLOCK", "ZERO_LIMIT", EffectiveFrom, null);
        await Approve(setup, policy);
        await RegisterPolicy(setup, policy);
        var (partner, _, sales) = await SeedCreditExposure(setup);
        await CertifyEmptyCreditAr(setup);
        var order = Assert.Single(sales.Orders);
        Assert.Equal(2, order.Schedules.Length);
        var billed = order.Schedules[0];
        var unbilled = order.Schedules[1];
        var basis = new ArSourceRefV1(OrderSourceReader.RequirementSourceOwner, Guid.Parse(billed.ScheduleId),
            1, "BILLING_SLICE", billed.ScheduleDigest);
        var obligation = Fact("D13_OBLIGATION", 100.00000001m) with { CommercialBasis = basis };
        var cash = Fact("D25", 30);
        var receipt = Fact("D14", -30, obligation.Reference, cash.Reference);
        await PublishAr([obligation, cash, receipt]);
        var absorption = Fact("D13_BALANCE", -30, receipt.Reference);
        await PublishAr([absorption], [new(absorption.Id, receipt.Reference, "ABSORBS", 30, 30)]);

        var billedLine = new CreditLineageRevisionV1(Guid.NewGuid(), Guid.NewGuid(), 1, null,
            billed, "AR_OPEN", "CNY", "100.00000001", obligation.Id, "LIVE_ACTION", SimRef("SIMULATED-TRANSFER"), null, basis);
        var unbilledLine = new CreditLineageRevisionV1(Guid.NewGuid(), Guid.NewGuid(), 1, null,
            unbilled, "ORDER_UNBILLED", "CNY", "25", null, "LIVE_ACTION", SimRef("SIMULATED-ORDER"), null);
        var independent = new CreditReservationRevisionV1(Guid.NewGuid(), Guid.NewGuid(), 1, null,
            unbilledLine.LineageId, unbilledLine.Id, "RESERVED", true, "CNY", "30", "5", SimRef("SIMULATED-INCREMENT"));
        var valid = await ReadWithDirectory(1, billedLine, [independent]);
        Assert.Equal(("COMPLETE", "70.00000001", "25", "5", "100.00000001"),
            (valid.Completeness, valid.ArBookedExposure.Value?.Amount, valid.OrderUnbilledExposure.Value?.Amount,
                valid.ActiveReservedDelta.Value?.Amount, valid.TotalExposure.Value?.Amount));

        var staleLine = billedLine with
        {
            Stage = "RESERVATION_ACTIVE", CommittedAmount = "0", ArObligationId = null, ArBasisRef = null
        };
        var staleReservation = new CreditReservationRevisionV1(Guid.NewGuid(), Guid.NewGuid(), 1, null,
            staleLine.LineageId, staleLine.Id, "RESERVED", true, "CNY", "100.00000001", "100.00000001",
            SimRef("SIMULATED-ORIGINAL-RESERVATION"));
        AssertConflict(await ReadWithDirectory(2, staleLine, [independent, staleReservation]));
        AssertConflict(await ReadWithDirectory(3,
            staleLine with { Stage = "ORDER_UNBILLED", CommittedAmount = "100.00000001" }, [independent]));

        static void AssertConflict(CreditExposureViewV1 exposure)
        {
            Assert.True(exposure.Completeness == "UNKNOWN",
                $"同一交期出现重复计量时应返回 UNKNOWN，实际为 {exposure.Completeness}，有效预留 {exposure.ActiveReservedDelta.Value?.Amount}。");
            Assert.Equal("REPRESENTATION_DOUBLE_COUNT", Assert.Single(exposure.ReasonCodes));
            Assert.All(new[] { exposure.ArBookedExposure, exposure.OrderUnbilledExposure,
                exposure.ActiveReservedDelta, exposure.TotalExposure }, money =>
            {
                Assert.Equal("UNPROVEN", money.Visibility);
                Assert.Null(money.Value);
            });
        }

        ArSourceFactV1 Fact(string kind, decimal amount, params ArSourceRefV1[] predecessors)
        {
            var id = Guid.NewGuid();
            var original = Bytes(new { source = "SIMULATED_WP11_06_R1", kind, day = LedgerDate, amount, id });
            return new(id, kind, new("Finance AR", id, 1, kind, Hash(original)), Guid.NewGuid(), order.CustomerKey, "CNY", "CNY",
                LedgerDate, amount, amount, original, predecessors, LedgerDate.AddDays(30));
        }

        Task<ArSourcePublicationReceiptV1> PublishAr(ArSourceFactV1[] facts, ArSourceAbsorptionV1[]? links = null)
            => InUow(setup, db => new ArSourceReader(db, new PermissionAggregator(db), creditProtection)
                .PublishInUowAsync(setup.Target, setup.Actor, Guid.NewGuid(), new(facts, links ?? [], [])));

        async Task<CreditExposureViewV1> ReadWithDirectory(long revision, CreditLineageRevisionV1 line,
            CreditReservationRevisionV1[] reservations)
        {
            var body = new CreditExposureDirectoryBodyV1(setup.Source, partner, revision, LedgerDate,
                UtcText(DateTimeOffset.UtcNow), sales.Digest, [line, unbilledLine], reservations);
            await InUow(setup, async db =>
            {
                await InsertExposureDirectory(db, setup, body);
                return true;
            });
            await using var db = Context(setup);
            return (await ExposureOwner(db, setup).PartnerAsync(setup.ContextId, partner, Action, null, default)).Exposure;
        }
    }

    [CurrentPermissionPostgresFact]
    public async Task WP1106_credit_directory_never_adopts_uncommitted_or_missing_owner_originals()
    {
        var setup = await Seed();
        await Bind(setup);
        var partner = Guid.NewGuid();
        var inventory = new CreditSalesInventoryV1([]);
        await InUow(setup, async db =>
        {
            await InsertExposureDirectory(db, setup, partner, inventory, 1, 0);
            Assert.Null(await new CreditExposureDirectoryV1(db).Read(setup.Ledger, partner, setup.Source, LedgerDate,
                inventory, DateTimeOffset.UtcNow, default));
            return true;
        });
        await InUow(setup, async db =>
        {
            Assert.NotNull(await new CreditExposureDirectoryV1(db).Read(setup.Ledger, partner, setup.Source, LedgerDate,
                inventory, DateTimeOffset.UtcNow, default));
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE cp6_fin_credit_v1.authority_evidence SET enabled=false
                WHERE tenant_id={setup.Target.TenantId} AND ledger_id={setup.Ledger} AND kind={CreditExposureDirectoryV1.SalesProofKind}
                """);
            Assert.Null(await new CreditExposureDirectoryV1(db).Read(setup.Ledger, partner, setup.Source, LedgerDate,
                inventory, DateTimeOffset.UtcNow, default));
            return true;
        });
    }

    private static CreditEvaluateCommandV1 EvaluateInput(OrderCreditContextV1 context, CreditRefV1? predecessor = null)
    {
        var subject = Assert.IsType<CreditEvaluationSubjectV1>(context.Subject);
        return Rehash(new(Guid.NewGuid().ToString("D"), subject, context.AsOf, context.PolicyRef!, subject.OrderVersion,
            subject.PartnerRef.Version, context.PermissionSnapshotRef!, predecessor, predecessor is null ? null : "COMPLETE_CUT", ""));
    }

    private static CreditEvaluateCommandV1 Rehash(CreditEvaluateCommandV1 value)
        => value with { BodyHash = CreditExposureOwnerV1.BodyHash(value) };

    private sealed class RejectSecondEvaluationWrite : DbCommandInterceptor
    {
        private int writes;

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("INSERT INTO cp6_main_owner_v1.operations", StringComparison.Ordinal) && ++writes == 2)
                throw new InvalidOperationException("隔离模拟第二条评估原件写入失败。");
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    private CreditExposureOwnerV1 ExposureOwner(CP6Context db, Fixture setup)
    {
        var (http, actor, catalog) = ExposureAuthorization(setup);
        var permissions = new PermissionAggregator(db);
        var current = new CurrentPermissionContext(http, new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())),
            db, permissions);
        var operations = new OperationsOwnerV1(db, http, actor, catalog.Capture);
        var iam = new IamAdministrationV1(db, current, creditProtection);
        var finance = new ManufacturingFinanceScopeV1(db, setup.Target.EnvironmentId);
        var bp = new BusinessPartnerFinanceReferenceReader(db, operations, finance);
        var policy = new CreditPolicyOwnerV1(db, iam, http, finance, Registry(db), bp, TimeProvider.System);
        return new(db, iam, operations, finance, policy, bp, new OrderReadOwnerV1(db, http, actor, catalog.Capture),
            new ArSourceReader(db, permissions, creditProtection), TimeProvider.System, creditProtection);
    }

    private sealed class ExposureRequest : IHttpContextAccessor
    {
        public HttpContext? HttpContext { get; set; }
    }

    private static (IHttpContextAccessor Http, Func<CancellationToken, Task<Guid>> Actor, AuthorizationCatalogStoreV1 Catalog)
        ExposureAuthorization(Fixture setup)
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [new(ClaimTypes.NameIdentifier, setup.Actor.ToString("D")), new("tenant_id", setup.Target.TenantId.ToString("D"))], "SIMULATED"));
        var http = new ExposureRequest { HttpContext = new DefaultHttpContext { User = principal } };
        var catalog = new AuthorizationCatalogStoreV1();
        catalog.RegisterScope("order", "隔离模拟订单范围", [1, 2, 3, 4, 5], 5);
        catalog.RegisterFields("order", [new("UnitPrice", "价格"), new("Amount", "金额")]);
        catalog.RegisterScope(OperationsOwnerV1.BusinessPartner, "隔离模拟伙伴范围", [1, 2, 3, 4, 5], 5);
        catalog.RegisterFields(OperationsOwnerV1.BusinessPartner, BusinessPartnerWorkspaceV1.PermissionFields);
        catalog.RegisterScope(OperationsOwnerV1.FinCost, "隔离模拟财务范围", [1, 2, 3, 4, 5], 5);
        catalog.RegisterFields(OperationsOwnerV1.FinCost, []);
        catalog.Seal();
        return (http, _ => Task.FromResult(setup.Actor), catalog);
    }

    private async Task<(Guid Partner, Guid Order, CreditSalesInventoryV1 Inventory)> SeedCreditExposure(Fixture setup, int? bookingAmount = null, bool second = false, string amount = "100", int schedules = 1)
    {
        await using var db = Context(setup);
        await Grant("fin-cost", [CreditExposureOwnerV1.ExposureAction, CreditExposureOwnerV1.EvaluateAction, CreditExposureOwnerV1.ResultAction]);
        if (bookingAmount.HasValue)
            await Grant("fin-cost", ["credit-options-read", "credit-reserve", "credit-exception-request", "credit-exception-decide", "credit-cutover", "credit-final"]);
        await Grant("erp-order", bookingAmount.HasValue ? ["query", "add", "edit", "confirm", "release", "ship", "cancel"] : ["query"]);
        await Grant(OperationsOwnerV1.BusinessPartner, ["query", BusinessPartnerFinanceReferenceReader.ReadAction]);
        await Grant("fin-ar-invoice", bookingAmount.HasValue ? ["post"] : []);
        await Grant("fin-ar-receipt", []);
        // 实际 WebApi 对订单及伙伴的默认范围较窄，隔离执行主体显式取得可核证的完整范围。
        foreach (var resource in new[] { "order", OperationsOwnerV1.BusinessPartner })
            db.Sys_RoleDataScopes.Add(new() { RoleId = Role, ResourceKey = resource, ScopeType = 5 });
        await db.SaveChangesAsync();
        var partner = new BusinessPartner
        {
            Id = Guid.NewGuid(), BpCd = "SIM-CREDIT-" + setup.Actor.ToString("N")[..8], BpName = "隔离模拟信用客户",
            BaseCd = "SIM", Status = 1, CustomerFlg = true, Creator = "模拟信用"
        };
        var order = new Order
        {
            Id = Guid.NewGuid(), WebOrderNo = "SIM-" + setup.Actor.ToString("N")[..12], CustomerCd = partner.BpCd,
            CurrencyCd = "CNY", OrderType = "40", OrderDepartment = "SIM", Creator = "模拟信用",
            OrderStatus = OrderLifecycleStatus.Confirmed, RowVersion = [1]
        };
        var line = new OrderDetail
        {
            Id = Guid.NewGuid(), WebOrderNo = order.WebOrderNo, WebOrderDetailNo = 1, ProductCd = "SIM",
            Quantity = bookingAmount.HasValue ? schedules : 2, QtyUnit = "PCS", Amount = bookingAmount ?? 55, RowVersion = [2], Creator = "模拟信用"
        };
        if (bookingAmount.HasValue)
        {
            // 本夹具只登记销售与应收角色，清除实体为采购表单预置的字典选项。
            partner.PurchaseFractionDiv = partner.PurchaseTaxFractionDiv = partner.PurchaseTaxCd = null;
            partner.SupplierCalendarCd = partner.SupplyConsignDiv = partner.PurchaseLotSplitDiv = partner.PurchasePostingDiv = null;
            partner.AccountsReceivableFlg = partner.BillingFlg = partner.ReceiptFlg = true;
            partner.CurrencyCd = "CNY";
            partner.SalesStaffCd = partner.BusinessStaffCd = "SIM";
        }
        db.BusinessPartners.Add(partner);
        db.Orders.Add(order);
        db.OrderDetails.Add(line);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        const string owner = "FIN-CREDIT", purpose = "BP_CREDIT_MASTER_REFERENCE", version = "SIMULATED/1";
        var source = Guid.NewGuid().ToString("D");
        var envelope = JsonSerializer.Serialize(new
            { simulated = true, owner, id = source, version, purpose, bp = partner.Id, currency = "CNY", limit = amount });
        var digest = Hash(System.Text.Encoding.UTF8.GetBytes(envelope));
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_bp_finance_ref_v1.versions(tenant_id,owner,source_id,version,purpose,envelope,digest,amount,currency,publisher_ledger_id)
            VALUES ({setup.Target.TenantId},{owner},{source},{version},{purpose},{envelope},{digest},{amount}::numeric,'CNY',{setup.Ledger});
            INSERT INTO cp6_bp_finance_ref_v1.frontiers(tenant_id,owner,source_id,version,generation,availability,enabled)
            VALUES ({setup.Target.TenantId},{owner},{source},{version},1,'ONLINE',true);
            INSERT INTO cp6_bp_finance_ref_v1.scopes(tenant_id,owner,source_id,ledger_id,partner_id)
            VALUES ({setup.Target.TenantId},{owner},{source},{setup.Ledger},{partner.Id});
            INSERT INTO cp6_bp_finance_ref_v1.links(tenant_id,partner_id,bp_revision,field,ledger_id,owner,source_id,version,digest,purpose)
            VALUES ({setup.Target.TenantId},{partner.Id},1,{BusinessPartnerFinanceReferenceReader.CreditMaster},{setup.Ledger},
                {owner},{source},{version},{digest},{purpose});
            """);
        for (var number = 0; number < (second ? 2 : 1); number++)
        {
            if (number > 0)
            {
                order.Id = Guid.NewGuid();
                order.WebOrderNo += "B";
                line.Id = Guid.NewGuid();
                line.WebOrderNo = order.WebOrderNo;
                db.Orders.Add(order);
                db.OrderDetails.Add(line);
                await db.SaveChangesAsync();
                db.ChangeTracker.Clear();
            }
            await using var transaction = await db.Database.BeginTransactionAsync();
            var native = (await OrderSourceFacts.ReadNative(db, order.Id, default))!;
            var participant = new OrderSourceParticipant(db);
            for (var index = 1; index <= (bookingAmount.HasValue ? schedules : 2); index++)
            {
                var scope = new OrderSourceScope(order.Id, line.Id, "1", Guid.NewGuid().ToString("D"));
                var uom = new { owner = "SIMULATED", contractId = "UOM", contractVersion = "1", evidenceId = "PCS",
                    evidenceVersion = "1", contentDigest = InputDigest };
                var schedule = Bytes(new { scheduleId = scope.ScheduleId, orderLineId = line.Id,
                    quantity = new { value = "1", uom }, requiredDate = LedgerDate, promisedDate = (string?)null,
                    supplyTarget = (string?)null });
                await participant.EnlistConfirm(transaction.GetDbTransaction(), setup.Actor, $"SIM-CREDIT-{number}-{index}", scope,
                    native.NativeVersion!, native.Lines.Single().NativeVersion!, schedule,
                    Bytes(new { simulated = true, order.Id, scope.ScheduleId, digest = Hash(schedule) }));
            }
            await transaction.CommitAsync();
        }
        await using var snapshot = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
        var (http, actor, catalog) = ExposureAuthorization(setup);
        var reader = new CreditSalesExposureV1(db, new OrderReadOwnerV1(db, http, actor, catalog.Capture));
        return (partner.Id, order.Id, await reader.Inventory(partner.BpCd, setup.Actor, default));

        async Task Grant(string key, string[] actions)
        {
            var menu = await db.Sys_Menus.SingleOrDefaultAsync(row => row.MenuKey == key);
            if (menu is null)
            {
                var next = (await db.Sys_Menus.MaxAsync(row => (int?)row.MenuId) ?? 0) + 1;
                menu = new Sys_Menu { MenuId = next, MenuKey = key, Enable = true, MenuName = "隔离模拟信用入口" };
                db.Sys_Menus.Add(menu);
                await db.SaveChangesAsync();
            }
            if (!await db.Sys_RoleMenus.AnyAsync(row => row.RoleId == Role && row.MenuId == menu.MenuId))
                db.Sys_RoleMenus.Add(new() { RoleId = Role, MenuId = menu.MenuId });
            foreach (var action in actions)
            {
                if (!await db.Sys_MenuActions.AnyAsync(row => row.MenuId == menu.MenuId && row.ActionCode == action))
                    db.Sys_MenuActions.Add(new() { MenuId = menu.MenuId, ActionCode = action, ActionName = "隔离模拟信用能力" });
                db.Sys_RoleActions.Add(new() { RoleId = Role, MenuId = menu.MenuId, ActionCode = action });
            }
            await db.SaveChangesAsync();
        }
    }

    private async Task PublishExposureDirectory(Fixture setup, Guid partner, CreditSalesInventoryV1 inventory, long revision, int adopted)
        => await InUow(setup, async db =>
        {
            await InsertExposureDirectory(db, setup, partner, inventory, revision, adopted);
            return true;
        });

    private static async Task InsertExposureDirectory(CP6Context db, Fixture setup, Guid partner,
        CreditSalesInventoryV1 inventory, long revision, int adopted)
    {
        var schedules = inventory.Orders.SelectMany(row => row.Schedules).Take(adopted).ToArray();
        var lineages = schedules.Select((row, index) => new CreditLineageRevisionV1(
            CreditExposureDirectoryV1.StableId("SIM-LINEAGE-REV", row.ScheduleId),
            CreditExposureDirectoryV1.StableId("SIM-LINEAGE", row.ScheduleId),
            1, null, row, "ORDER_UNBILLED", "CNY", index == 0 ? "40" : "15", null, "LEGACY_ADOPTION",
            SimRef("SIMULATED-ADOPTION"), Guid.NewGuid())).ToArray();
        CreditReservationRevisionV1[] reservations = lineages.Length < 2 ? [] :
            [new(Guid.NewGuid(), Guid.NewGuid(), 1, null, lineages[0].LineageId, lineages[0].Id,
                "RESERVED", true, "CNY", "45", "5", SimRef("SIMULATED-RESERVATION"))];
        var body = new CreditExposureDirectoryBodyV1(setup.Source, partner, revision, LedgerDate, UtcText(DateTimeOffset.UtcNow),
            inventory.Digest, lineages, reservations);
        await InsertExposureDirectory(db, setup, body);
    }

    private static async Task InsertExposureDirectory(CP6Context db, Fixture setup, CreditExposureDirectoryBodyV1 body)
    {
        var payload = Bytes(body);
        var digest = Hash(payload);
        var sales = new CreditRefV1(OrderSourceReader.RequirementSourceOwner, "SIMULATED", Guid.NewGuid().ToString("D"), "1",
            CreditExposureDirectoryV1.SalesProofKind, digest);
        var credit = new CreditRefV1("FIN-CREDIT", "SIMULATED", Guid.NewGuid().ToString("D"), "1",
            CreditExposureDirectoryV1.ReservationProofKind, digest);
        var claim = CreditExposureDirectoryV1.Claim(body, digest);
        await Evidence(db, setup, CreditExposureDirectoryV1.SalesProofKind, sales, claim);
        await Evidence(db, setup, CreditExposureDirectoryV1.ReservationProofKind, credit, claim);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_credit_v1.exposure_directories(tenant_id,ledger_id,partner_id,revision,as_of,body,digest,sales_proof,credit_proof)
            VALUES ({setup.Target.TenantId},{setup.Ledger},{body.PartnerId},{body.Revision},{body.AsOf},{payload},sha256({payload}),{Bytes(sales)},{Bytes(credit)})
            """);
    }

    private async Task CertifyEmptyCreditAr(Fixture setup)
    {
        var streams = new[] { "D13", "D14", "D17", "D25", "Fin_ArInvoice", "Fin_ArInvoiceLine", "Fin_ArSettlement", "Fin_Receipt" };
        var keys = streams.ToDictionary(stream => stream, stream =>
        {
            var original = Bytes(new ArSourceCoverageOriginalV1(setup.Target, stream, LedgerDate, EffectiveFrom, "SIMULATED-CREDIT", true));
            return new { reference = new ArSourceRefV1("Finance AR", Guid.NewGuid(), 1, stream, Hash(original)), original };
        });
        await using var db = Context(setup);
        var proofs = System.Text.Encoding.UTF8.GetString(Bytes(keys));
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_fin_ar_source_v1.certificates(tenant_id,ledger_id,id,effective_from,knowledge_from,proofs)
            VALUES ({setup.Target.TenantId},{setup.Ledger},{Guid.NewGuid()},{LedgerDate},{EffectiveFrom},{proofs}::jsonb)
            """);
    }
}
