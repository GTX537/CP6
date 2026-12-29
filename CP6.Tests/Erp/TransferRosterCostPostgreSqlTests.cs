// 复用 WP10-60 三档建数与计时口径。只测受管移动，专业签发使用隔离夹具。
using System.Data.Common;
using System.Diagnostics;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.Reservations;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Entity.DomainModels.Wms;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    public sealed partial class PurchaseReceiptAdmissionPostgreSqlTests
    {
        // 记录 SQL 原文，并可在第 Nth 条匹配语句发出前在同一事务内撤回继承映射。
        private sealed class TransferCostWatch : DbCommandInterceptor
        {
            internal bool Active;
            internal readonly List<string> Seen = [];
            internal readonly List<long> Ticks = [];
            internal string Match = "";
            internal string? Extra;
            internal int Nth;
            internal int Fired;

            private async Task Note(DbCommand command, CancellationToken ct)
            {
                if (!Active) return;
                Seen.Add(command.CommandText);
                Ticks.Add(Stopwatch.GetTimestamp());
                if (Extra == null || !command.CommandText.Contains(Match, StringComparison.Ordinal) || --Nth != 0) return;
                await using var extra = command.Connection!.CreateCommand();
                extra.Transaction = command.Transaction;
                extra.CommandText = Extra;
                Fired += await extra.ExecuteNonQueryAsync(ct);
            }

            public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
                CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
            {
                await Note(command, cancellationToken);
                return result;
            }

            public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
                CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
            {
                await Note(command, cancellationToken);
                return result;
            }
        }

        private sealed class TransferCostCommitClock : DbTransactionInterceptor
        {
            internal DateTimeOffset At;
            public override ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction,
                TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
            {
                At = DateTimeOffset.UtcNow;
                return ValueTask.FromResult(result);
            }
        }

        private const string TransferCostPoolWrite = "INSERT INTO cp6_stock_posting_v1.pool_writes";

        private static async Task<(decimal Physical, decimal Allocated)> TransferCostBalance(Harness h, string location, string lot)
        {
            var row = await h.Db.Stocks.AsNoTracking().SingleOrDefaultAsync(s =>
                s.LocationCd == location && s.LotNo == lot && !s.IsDeleted);
            return (row?.PhysicalQty ?? 0, row?.AllocatedQty ?? 0);
        }

        [CurrentPermissionPostgresFact]
        public async Task WP1010_inheritance_revoked_at_the_last_check_rolls_back_both_legs()
        {
            var watch = new TransferCostWatch();
            await using var f = await MovePurchases("NONE", true, "100", [watch]);
            var (c, _, _) = await PrepareRoleMoveAsync(f);
            // 此单只有来源行已绑定。第一次读取是写入，第二次必须是外层提交前的终检。
            watch.Match = "SELECT revision AS \"Value\" FROM cp6_operations_owner_v1.department_mappings";
            watch.Nth = 2;
            watch.Extra = $"""
                UPDATE cp6_operations_owner_v1.department_mappings SET enabled=false
                WHERE tenant_id='{f.H.Tenant:D}' AND object_kind='stock-transaction' AND enabled
                """;
            watch.Active = true;
            var refusal = await NoChangeAsync(c);
            Assert.True(watch.Fired > 0);
            // 实际过账入口将内部撤权统一隐藏，不能把底层原因透传给调用方。
            Assert.Equal((404, "NOT_FOUND_OR_NOT_VISIBLE"), (refusal.Status, refusal.Message));
        }

        [TenantManagementPostgresTheory]
        [InlineData(21, 2)]
        [InlineData(50, 2)]
        [InlineData(50, 10)]
        public async Task WP1010_cost_checks_each_inherited_row_once_at_commit(int lines, int count)
        {
            var watch = new TransferCostWatch();
            var clock = new TransferCostCommitClock();
            await using var f = await MovePurchases("NONE", true, "100", [watch, clock]);
            var h = f.H;
            var root = Assert.Single(f.Roots);
            var birth = await BirthAsync(f, root);
            var mapping = await RegisteredReturnDepartments(h);
            var row = await h.Db.Stocks.AsNoTracking().SingleAsync(s => s.LotNo == birth.LotCode && !s.IsDeleted);
            await BindStandalone(h, mapping, "stock", row.Id, mapping.Child);
            var target = await TargetAsync(f, "VC2-C");
            // 两笔时走候选自己的夹具，更多笔时走下面按同一步骤写的扩展夹具。
            var cases = count == 2 ? null : await TransferCostClaims(f, birth, row.Id, count);
            var claims = cases == null ? await ClaimsAsync(f, two: true) : new(cases[0].Case, cases[1].Case, [.. cases.Select(x => x.Input)]);
            Assert.Equal(count, claims.Inputs.Length);
            List<MoveRow> rows = [new(birth, birth.Places.Single(), target, [new(root, "0", "20")], Retained(claims))];
            for (var i = 20; i < 19 + lines; i++)
                rows.Add(new(birth, birth.Places.Single(), target, [new(root, i.ToString(), (i + 1).ToString())]));
            Assert.Equal(lines, rows.Count);
            var plan = await MovePlanAsync(f, [.. rows], claims);
            var c = cases == null ? await PrepareMoveAsync(f, plan, claims) : await TransferCostPrepare(f, plan, [.. cases.Select(x => x.Case)], claims.Inputs);
            watch.Active = true;
            var elapsed = Stopwatch.StartNew();
            var posted = await c.Post();
            elapsed.Stop();
            watch.Active = false;
            Assert.Equal(lines * 2, posted.Result!.RelatedMovementIds.Length);
            Assert.Equal((81m - lines, 0m), await TransferCostBalance(h, "RMA-Q", birth.LotCode));
            Assert.Equal((19m + lines, 20m), await TransferCostBalance(h, "VC2-C", birth.LotCode));
            // 写入时每腿一次，之后是全部流水的终检。只复核一遍时合计应为行数的两倍。
            var checks = watch.Seen.Count(sql => sql.Contains("SELECT revision AS", StringComparison.Ordinal) &&
                sql.Contains("object_kind='stock-transaction'", StringComparison.Ordinal));
            var written = watch.Seen.FindLastIndex(sql => sql.Contains(TransferCostPoolWrite, StringComparison.Ordinal));
            output.WriteLine($"行 {lines}，占用 {count}，继承版本查询 {checks} 次，一遍复核应为 {lines * 2} 次，" +
                $"全部语句 {watch.Seen.Count} 条，过账 {elapsed.ElapsedMilliseconds} 毫秒，" +
                $"末腿写入后 {watch.Seen.Count - written - 1} 条语句 {Stopwatch.GetElapsedTime(watch.Ticks[written], watch.Ticks[^1]).TotalMilliseconds:F0} 毫秒，" +
                $"最后切点到提交 {(clock.At - c.Source.Release.Cuts.Last().ObservedAt).TotalMilliseconds:F0} 毫秒。");
            Assert.Equal(lines * 2, checks);
        }
        private static async Task<(ReleaseCase Case, RsvUseInput Input)[]> TransferCostClaims(MoveFixture f,
            StockPostingLineAuthorityV1 birth, Guid row, int count)
        {
            var h = f.H;
            foreach (var action in new[] { "rsv-read", "rsv-register", "rsv-plan", "rsv-prepare", "rsv-commit",
                "rsv-allocate", "rsv-operation-read", "rsv-release-plan", "rsv-release-commit", "rsv-use-register",
                "rsv-use-close", "rsv-demand-control" }.Concat(RosterCodes).Distinct())
                await EngineeringAction(h, "wms-stock", action);
            var owner = FormalRmaAuthority(h);
            var stock = new StockMovementService(h.Db, new WmsSequenceService(h.Db), owner: owner);
            var auth = new SimulatedReservationAuthority(h, birth.Dimensions, birth.Places.Single().Warehouse,
                [new(f.Roots[0], "0", "100")], [row]) { Mode = "REAL", Product = birth.ProductCode };
            var fixture = new Wp1007Fixture(h, new(h.Db, owner, stock, auth), auth, auth.Rows, auth.Spans);
            var size = 20 / count;
            Assert.Equal(20, size * count);
            var result = new List<(ReleaseCase Case, RsvUseInput Input)>();
            for (var i = 0; i < count; i++)
            {
                auth.RequestNo = "R" + (i + 1);
                auth.Start = i * size;
                auth.Quantity = size.ToString();
                var request = (await fixture.Register()).GetProperty("requestId").GetGuid();
                var created = await fixture.Run(request);
                var reservation = created.GetProperty("reservationId").GetGuid();
                var claim = created.GetProperty("requestOutcome").GetProperty("claimId").GetGuid();
                await fixture.Run(reservation, RsvRules.Allocate, "1", size.ToString());
                var source = new SimulatedDisposition(auth, reservation, claim);
                var one = new ReleaseCase(fixture with { Owner = new(h.Db, owner, stock, source) }, source, request, reservation, claim);
                var input = await one.Intent("MOVE", "TRANSFER");
                if (i > 0) input = source.Sign(input with { ExecutionIdentity = result[0].Input.ExecutionIdentity });
                result.Add((one, input));
            }
            return [.. result];
        }

        private sealed class TransferCostProfessional(ReleaseCase[] cases, RsvUseStage stage) : IReservationProfessionalV1
        {
            private readonly RsvWriterDirectory directory = new(null, []);
            private RsvEvidence WithScope(RsvEvidence e) => e with { Directory = directory };
            public async Task<RsvEvidence?> ResolveAsync(CP6.Core.EFDbContext.CP6Context db, OperationsAccessV1 actor, FulfilmentRefV1 source,
                string operation, FulfilmentRefV1? approval, bool write, CancellationToken ct) =>
                await cases[0].Source.ResolveAsync(db, actor, source, operation, approval, write, ct) is { } e ? WithScope(e) : null;
            public Task<StockRestrictionCoverageV1[]> ReadAsync(CP6.Core.EFDbContext.CP6Context db, OperationsAccessV1 actor,
                StockAvailabilityQuestionV1 question, StockCommittedCutV1 cut, CancellationToken ct) =>
                cases[0].Source.ReadAsync(db, actor, question, cut, ct);
            public async Task<RsvObservation?> ObserveAsync(CP6.Core.EFDbContext.CP6Context db, OperationsAccessV1 actor, RsvRequest r,
                Guid target, Guid claim, string op, FulfilmentRefV1? decision, RsvUseInput[] uses, bool write, CancellationToken ct)
            {
                var value = await cases.Single(x => x.Claim == claim).Source.Professional(db, actor, r, target, claim, op, decision, uses, write, ct);
                return value == null ? null : value with { Source = WithScope(value.Source), Stage = stage };
            }
        }

        private static async Task<ManagedCase> TransferCostPrepare(MoveFixture fixture, StockPostingAuthorityV1 original,
            ReleaseCase[] cases, RsvUseInput[] inputs)
        {
            var h = fixture.H;
            var db = h.Db;
            await EngineeringAction(h, OperationsOwnerV1.PhysicalSite, "query");
            await db.Database.ExecuteSqlRawAsync("""
                CREATE TABLE IF NOT EXISTS public.wp1060_move_proofs(
                    tenant uuid NOT NULL,intent uuid NOT NULL,owner text NOT NULL,body bytea NOT NULL,
                    writer xid8 NOT NULL DEFAULT pg_current_xact_id(),revoked boolean NOT NULL DEFAULT false,
                    PRIMARY KEY(tenant,intent,owner))
                """);
            var (stock, iqc, actor) = Participants(fixture, h);
            var effects = StockPostingLegsV1.Plan(original.Manifest, original.Request, original.Conversions);
            var proof = await MoveCapacityAsync(h, original, effects, false);
            var plan = Declare(original, proof);
            var capacity = new SimulatedCapacity(plan);
            await capacity.Publish(db, proof);
            var quantity = new SimulatedQuantitySource { Producer = plan.Canonical.Producer, CapacityGroups = capacity };
            quantity.Plans.Add(plan.Intent.Id, plan);
            var registration = new StockMoveRegistrationV1(plan.Intent, plan.Canonical, new(quantity.Producer,
                plan.Manifest.Parent.ExecutionKey), plan.Manifest.PostingKind, plan.Manifest.Scope, plan.Authority,
                "MOVE", "PRODUCTION", null);
            var owner = FormalRmaAuthority(h);
            var professional = new TransferCostProfessional(cases, new(plan.Manifest.PostingKind, effects, inputs));
            using var services = new ServiceCollection().AddSingleton<IReservationProfessionalV1>(professional)
                .AddSingleton(db).AddSingleton(owner).AddReservationRosterV1().BuildServiceProvider();
            var registry = services.GetRequiredService<ReservationRosterV1>();
            var refs = new List<FulfilmentRefV1>();
            var until = DateTimeOffset.UtcNow.AddDays(1);
            foreach (var channel in Channels)
                refs.Add((await registry.Write(Guid.NewGuid(), new(cases[0].Request, channel, null, false, until, []))).Reference);
            var signed = await registry.Write(Guid.NewGuid(), new(cases[0].Request, "ROSTER", null, false, until, [.. refs]));
            var native = cases[0].F with { H = h, Owner = ReservationOwnerV1.ForRequest(db, owner,
                new StockMovementService(db, new WmsSequenceService(db), owner: owner), services) };
            var uses = new List<object>();
            foreach (var input in inputs)
                uses.Add(new { useId = (await native.Call("use", input)).GetProperty("useId").GetGuid(), expectedUseRevision = "1" });
            var batch = new { inputs[0].ExecutionIdentity, uses = uses.ToArray() };
            var prepared = await native.Call("usePrepare", batch);
            Assert.Equal(prepared.GetProperty("groupDigest").GetString(),
                (await native.Call("useProtect", batch)).GetProperty("groupDigest").GetString());
            foreach (var input in inputs)
            {
                var facts = cases.Single(x => x.Claim == input.ClaimId).Source.Facts;
                facts[input.UseRequestKey] = facts[input.UseRequestKey] with { State = "EXECUTION_UNKNOWN" };
            }
            var grants = await actor.ExecuteAsync(OperationsOwnerV1.Stock, "query", false, async (reader, ct) =>
            {
                var issued = await quantity.ReadPlanAsync(db, reader, plan.Intent, ct);
                var address = StockPostingProviderV1.Validate(db, reader, quantity, plan.Intent, issued!);
                return await StockMoveBatchV1.GrantsAsync(db, reader, issued!, address, effects, registration, ct);
            }, default);
            Assert.Equal(inputs.Length, grants.Length);
            var source = new ManagedSource(quantity, iqc, registration, services.GetRequiredService<ReservationAuthorityV1>())
                { Signed = signed };
            var key = StockMoveBatchV1.Key(plan, registration, proof, grants);
            var segments = StockMoveBatchV1.Segments(plan, effects, registration);
            FulfilmentRefV1 RefFor(string id) => SimulatedDisposition.Reference("SIMULATED-MOVE", id);
            await source.Warehouses.Issue(db, key, StockMoveBatchV1.Places(plan, proof).Select(p =>
                new StockMoveWarehouseV1(p, RefFor("mapping"), RefFor("enabled"), RefFor("ancestor"), "NOT_APPLICABLE", null)).ToArray());
            await source.Release.Issue(db, key, segments.Select(s => new StockMoveReleaseV1(s, "PRODUCTION", "AUTHORIZED",
                RefFor("technical-revision"), RefFor("delegation"), Enum.GetValues<StockRestrictionKindV1>().Select(k =>
                    new StockMoveCoverageV1(k, RefFor(k.ToString()), "CLEAR", null)).ToArray())).ToArray());
            await source.Isolation.Issue(db, key, []);
            await source.Routes.Issue(db, key, []);
            return new(fixture, source, stock, actor, plan, proof, null);
        }
    }
}
