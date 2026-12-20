using System.Data;
using System.Data.Common;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Fin;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using static CP6.Core.Services.Fin.CreditIdentityWireV1;

namespace CP6.Tests.Fin;

public sealed partial class CreditPolicyRegistryPostgreSqlTests
{
    [CurrentPermissionPostgresFact]
    public async Task WP1107_reduction_matches_each_certified_target_before_sales_callback()
    {
        var (setup, partner, inventory) = await BookingFixture(25, 16, schedules: 2);
        var order = Assert.Single(inventory.Orders);
        await using var read = Context(setup);
        var service = ExposureOwner(read, setup);
        var source = Read<CreditExposureDirectoryBodyV1>(await read.Database.SqlQuery<byte[]>($"""
            SELECT body AS "Value" FROM cp6_fin_credit_v1.exposure_directories WHERE tenant_id={setup.Target.TenantId}
            """).SingleAsync());
        async Task Publish(long revision, string currency)
        {
            var proof = source with { Revision = revision, SourceAsOf = UtcText(DateTimeOffset.UtcNow),
                SalesTargets = [new(order.Schedules[0], new("CNY", "11")), new(order.Schedules[1], new(currency, "14"))] };
            await InUow(setup, async db => { await InsertExposureDirectory(db, setup, proof); return true; });
        }
        var slices = order.Schedules.Select((schedule, i) =>
        {
            var head = source.Lineages.Single(x => x.Schedule == schedule);
            return new CreditSliceV1(schedule.LineId, schedule.ScheduleId, schedule.Quantity, i == 0 ? "11" : "14",
                head.LineageId, head.Id, i == 0 ? "-5" : "-2");
        }).ToArray();
        var view = await service.OrderAsync(setup.ContextId, order.OrderId, "ORDER_CONFIRM", default);
        var input = new CreditFinalInputV1(NewKey(), view.Subject!, view.PolicyRef!, slices, null, null,
            Reduction: new("SALES_REDUCE", "CNY", "32", "25", "-7"));
        async Task Refuse(CreditSliceV1[] proposed, string code)
        {
            var prior = (await service.PartnerAsync(setup.ContextId, partner, "ORDER_CONFIRM", null, default)).Exposure;
            await using var db = Context(setup);
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable);
            var participant = new SalesExposureReductionParticipant(ExposureOwner(db, setup));
            var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => participant.ReduceAsync(
                tx.GetDbTransaction(), setup.ContextId, input with { Slices = proposed },
                (_, _, _, _) => throw new InvalidOperationException("未核证交期不能进入销售回调"), default));
            Assert.Equal(code, error.Message);
            await tx.RollbackAsync();
            await AssertHidden(() => service.WriteResultAsync(setup.ContextId, input.CommandId, "POST",
                CreditExposureOwnerV1.ReductionRoute, default));
            var after = (await service.PartnerAsync(setup.ContextId, partner, "ORDER_CONFIRM", null, default)).Exposure;
            Assert.Equal((prior.Digest, "32"), (after.Digest, after.TotalExposure.Value!.Amount));
            Assert.Equal(0L, await read.Database.SqlQuery<long>($"""
                SELECT count(*) AS "Value" FROM main_bp.use_receipts WHERE tenant_id={setup.Target.TenantId}
                """).SingleAsync());
        }
        await Refuse(slices, "SALES_ALLOCATION_UNPROVEN");
        await Publish(2, "USD");
        await Refuse(slices, "SALES_ALLOCATION_UNPROVEN");
        await Publish(3, "CNY");
        await Refuse([slices[0] with { Target = "14", Delta = "-2" }, slices[1] with { Target = "11", Delta = "-5" }],
            "CREDIT_TARGET_INVALID");
        var trace = new BookingLockProbe(setup, partner, CreditExposureOwnerV1.ReductionRoute, input.CommandId);
        await using (var db = Context(setup, trace))
        await using (var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable))
        {
            var result = await new SalesExposureReductionParticipant(ExposureOwner(db, setup)).ReduceAsync(
                tx.GetDbTransaction(), setup.ContextId, input, SimulatedOwner(db, setup, BpUseParticipant.SalesOwner), default);
            await trace.AssertEvent(db, result);
            await tx.CommitAsync();
        }
        var stored = await service.WriteResultAsync(setup.ContextId, input.CommandId, "POST",
            CreditExposureOwnerV1.ReductionRoute, default);
        Assert.All(slices, s => Assert.Equal(new CreditMoneyV1("CNY", s.Target),
            stored.Final!.LineageSuccessors.Single(x => x.LineId == s.LineId && x.ScheduleId == s.ScheduleId).Committed));
        Assert.Equal("25", (await service.PartnerAsync(setup.ContextId, partner, "ORDER_CONFIRM", null, default))
            .Exposure.TotalExposure.Value!.Amount);
    }

    // 在目录查询之前从同一物理连接取证，另核提交原件的完整顺序。夹具无 CRM 账号，MappingScope 留空。
    private sealed class BookingLockProbe(Fixture setup, Guid bp, string route, string commandId) : DbCommandInterceptor
    {
        private bool Invoice => route == CreditExposureOwnerV1.ArRoute;
        private bool Reserve => route == CreditExposureOwnerV1.ReservationRoute;
        private bool Consume => route == CreditExposureOwnerV1.ConsumeRoute;
        private Guid Operation => CreditExposureDirectoryV1.StableId("CREDIT_WRITE", new
        {
            ledger = setup.Ledger, actor = setup.Actor, query = new CreditCommandQueryRefV1(commandId, "POST", route)
        });
        private bool verified;
        private readonly List<string> rows = [];

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData data,
            InterceptionResult<int> result, CancellationToken ct = default)
        {
            Observe(command.CommandText);
            return ValueTask.FromResult(result);
        }

        private void Observe(string sql)
        {
            if (sql.Contains("cp6_platform_admin_guard_v1.root WHERE singleton FOR SHARE")) rows.Add("IAM");
            if (sql.Contains("FROM main_bp.heads") && sql.Contains("FOR SHARE")) rows.Add("BpRoot");
            if (sql.Contains("SELECT slot FROM main_bp.relations") && sql.Contains("FOR SHARE")) rows.Add("BpRoleStatus");
            if (sql.Contains("SELECT \"Id\" AS \"Value\" FROM public.\"T_Order\"")
                && sql.Contains(Reserve || Invoice ? "FOR SHARE" : "FOR UPDATE")) rows.Add("SalesOrder");
            if (sql.Contains("SELECT sequence FROM cp6_fin_ar_source_v1.clocks")
                && sql.Contains(Invoice ? "FOR UPDATE" : "FOR SHARE")) rows.Add("ArFrontier");
        }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData data, InterceptionResult<DbDataReader> result, CancellationToken ct = default)
        {
            Observe(command.CommandText);
            if (!command.CommandText.Contains("FROM cp6_fin_credit_v1.exposure_directories")) return result;
            var tenant = setup.Target.TenantId;
            var legal = setup.Target.LegalEntityKey;
            var group = new { Id = setup.Ledger, bp };
            string Resource(string name, object coordinate) => Digest("FIN-CREDIT/1/RESOURCE", new { tenant, name, coordinate });
            string[] keys = [$"Main.BP.Scope/1:{tenant:D}:{legal}", $"Main.BP.Command/1:{tenant:D}:{Operation:D}",
                Resource("ReverseClaim", new { legal, bp }), $"FIN-CREDIT/1:{tenant:D}:{setup.Ledger:D}",
                $"FIN-CREDIT/1:PARTNER:{tenant:D}:{setup.Ledger:D}:{bp:D}", Resource("ArFrontier", tenant),
                Resource("Lineage", group), Resource("ReservationSet", group), Resource("Exception", group),
                Resource("CommandResult", Operation)];
            await using var query = new NpgsqlCommand("""
                SELECT l.mode FROM unnest(@keys::text[]) WITH ORDINALITY k(value, n)
                LEFT JOIN pg_catalog.pg_locks l ON l.pid=pg_backend_pid() AND l.locktype='advisory'
                    AND l.granted AND l.objsubid=1 AND l.classid::bigint=((hashtextextended(k.value,0)>>32)&4294967295)
                    AND l.objid::bigint=(hashtextextended(k.value,0)&4294967295)
                ORDER BY k.n
                """, (NpgsqlConnection)command.Connection!, (NpgsqlTransaction)command.Transaction!);
            query.Parameters.AddWithValue("keys", keys);
            await using var reader = await query.ExecuteReaderAsync(ct);
            var actual = new List<string>();
            while (await reader.ReadAsync(ct)) actual.Add(reader.IsDBNull(0) ? "缺锁" : reader.GetString(0));
            const string s = "ShareLock", x = "ExclusiveLock";
            Assert.Equal(new[] { s, x, s, s, x, Invoice ? x : s, Reserve ? s : x, Reserve || Consume ? x : s, s, x }, actual);
            Assert.Equal(new[] { "IAM", "BpRoot", "BpRoleStatus", "SalesOrder", "ArFrontier" }, rows.Distinct());
            verified = true;
            return result;
        }

        internal async Task<CreditEventV1> AssertEvent(CP6Context db, CreditWriteResultV1 result)
        {
            Assert.True(verified);
            Assert.Equal(Operation, Guid.Parse(result.FinanceReceipt.Id));
            var entry = Read<CreditEventV1>(await db.Database.SqlQuery<byte[]>($"""
                SELECT body AS "Value" FROM cp6_fin_credit_v1.booking_events
                WHERE tenant_id={setup.Target.TenantId} AND operation_id={Operation}
                """).SingleAsync());
            Assert.Equal(new[] { "IAM/S", "BpScopeGuard/S", "BpCommand/X", "MappingScope/EMPTY", "ReverseClaim/S",
                "BpRoot/S", "BpRoleStatus/S", Reserve || Invoice ? "SalesOrder/S" : "SalesOrder/X",
                "FinancePolicy/S", "CreditScope/X", Invoice ? "ArFrontier/X" : "ArFrontier/S",
                Reserve ? "Lineage/S" : "Lineage/X", Reserve || Consume ? "ReservationSet/X" : "ReservationSet/S",
                "Exception/S", "CommandResult/X" }, entry.Locks.Select(x => x[..x.LastIndexOf('/')]));
            Assert.All(entry.Locks, item => Assert.Matches("^[0-9a-f]{64}$", item.Split('/')[2]));
            return entry;
        }
    }
}
