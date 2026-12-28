using System.Data;
using System.Data.Common;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Fin;
using CP6.Core.Services.Integration;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using Xunit.Abstractions;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    [Collection("TenantManagementPostgres")]
    public sealed class FxHistoryAdmissionPostgreSqlTests(TenantManagementPostgresFixture server, ITestOutputHelper output)
    {
        private static readonly FxConsumerRouteV1 RfqRoute = new("Main.Pur.Rfq", "pur/rfq/v1/decisions/apply", "TRANSACTION_FREEZE");
        private readonly OrderPriceCorrectionPostgreSqlTests fixtures = new(server, output);

        [CurrentPermissionPostgresFact]
        public async Task Three_ports_match_original_rfq_facts_including_the_exact_reference_and_bound_result()
        {
            await using var discovery = server.Context(new TenantContext());
            var before = await discovery.Database.SqlQuery<Guid>($"""
                SELECT tenant_id AS "Value" FROM cp6_fin_fx_v1.consumer_intents WHERE owner={RfqRoute.Owner}
                """).ToArrayAsync();
            using (new WeeklyObservation.Commands(data =>
            {
                var sql = data.Command.CommandText;
                if (!sql.Contains("pg_catalog.pg_locks", StringComparison.Ordinal) ||
                    !sql.Contains("T_EstimateCalcProcess", StringComparison.Ordinal)) return;
                using var peer = new NpgsqlConnection(discovery.Database.GetConnectionString());
                peer.Open();
                using var read = new NpgsqlCommand("""
                    SELECT c.relname, l.mode FROM pg_catalog.pg_locks l
                    JOIN pg_catalog.pg_class c ON c.oid=l.relation
                    WHERE l.pid=@pid AND l.locktype='relation' AND l.granted
                      AND c.relnamespace='public'::regnamespace AND c.relname IN
                      ('T_EstimateCalc','T_EstimateCalcProcess','T_ProductMaster','T_ProductProcess',
                       'T_ProductMaterial','T_Quotation','T_QuotationDetail','T_Order','T_OrderDetail')
                    ORDER BY 1,2
                    """, peer);
                read.Parameters.AddWithValue("pid", ((NpgsqlConnection)data.Connection).ProcessID);
                using var rows = read.ExecuteReader();
                var locks = new List<string>();
                while (rows.Read()) locks.Add(rows.GetString(0) + "/" + rows.GetString(1));
                WeeklyObservation.Record("16.beforeUseGate", new { locks,
                    isolation = data.Command.Transaction?.IsolationLevel.ToString(),
                    issuance = new System.Diagnostics.StackTrace().GetFrames().Any(frame =>
                        frame.GetMethod()?.DeclaringType?.FullName?.Contains("RfqRevisionOwner", StringComparison.Ordinal) == true) });
            }).Start())
                await fixtures.RunRfqFlow("FX");
            var sample = await discovery.Database.SqlQuery<RfqSample>($"""
                SELECT i.tenant_id AS "Tenant", i.actor_id AS "Actor", o.context_id AS "Context",
                    i.command_id AS "Command", o.id AS "Selection", f.series_id AS "Series", (o.body->'rate')::text AS "RateJson"
                FROM cp6_fin_fx_v1.consumer_intents i
                JOIN cp6_fin_fx_v1.observations o ON (o.tenant_id,o.ledger_id,o.id)=(i.tenant_id,i.ledger_id,i.selection_id)
                JOIN cp6_fin_fx_v1.facts f ON (f.tenant_id,f.ledger_id,f.object_id)=
                    (i.tenant_id,i.ledger_id,(o.body->'rate'->>'id')::uuid) AND f.kind='RATE'
                WHERE i.owner={RfqRoute.Owner} AND NOT i.tenant_id=ANY({before})
                """).SingleAsync();
            var exact = JsonSerializer.Deserialize<FxExactRef>(sample.RateJson, FxPublicationRules.WireFormat)!;
            var upperCase = exact with { Id = Guid.ParseExact(exact.Id.ToString("D").ToUpperInvariant(), "D") };
            await using var db = server.Context(new TenantContext { CurrentTenantId = sample.Tenant });
            var fx = Owner(db);
            string rate;
            FxPublicationOwnerV1.Used used;
            await using (var original = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable))
            {
                rate = await fx.ReadRateInConsumer(sample.Context, sample.Actor, sample.Series, exact, UseLegal, "REAL", default);
                await fx.RequireChosenHistory(sample.Context, sample.Actor, sample.Selection, exact, default);
                used = await fx.ReadBoundInConsumer(sample.Context, sample.Actor, RfqRoute, sample.Command, default);
                await original.CommitAsync();
            }
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            var finals = new List<Func<CancellationToken, Task>>();
            await AssertError(() => fx.ReadRateInConsumer(sample.Context, sample.Actor, sample.Series, exact, UseLegal, "REAL", default),
                503, "ADOPTION_UNPROVEN");
            await AssertError(() => fx.ReadBoundInConsumer(sample.Context, sample.Actor, RfqRoute, sample.Command, default),
                503, "ADOPTION_UNPROVEN");
            await AssertError(() => fx.RequireChosenHistory(sample.Context, sample.Actor, sample.Selection, exact, default),
                503, "ADOPTION_UNPROVEN");
            Assert.Equal(rate, await AdmitRate(fx, db, sample, exact, finals));
            await AdmitChoice(fx, db, sample, upperCase, finals);
            Assert.Equal(used, await AdmitBound(fx, db, sample, finals));
            await AssertError(() => AdmitBound(fx, db, sample, finals, RfqRoute with { Purpose = "QUOTE_ESTIMATE" }));
            Assert.Equal(sample.Command, used.OriginalCommandId);
            Assert.Equal(rate, used.Rate);
            Assert.Equal("REFERENCE_ONLY", used.AmountUsage);
            Assert.NotEqual(Guid.Empty, used.Result.Id);
            Assert.NotEmpty(used.UseRef.Digest);
            var missing = await AssertError(() => AdmitBound(fx, db, sample with { Command = Guid.NewGuid() }, finals));
            await transaction.CreateSavepointAsync("fx_revoke_rfq");
            var menu = await db.Sys_Menus.Where(row => row.MenuKey == FxPublicationOwnerV1.Resource).Select(row => row.MenuId).SingleAsync();
            await db.Sys_RoleActions.Where(row => row.RoleId == 72 && row.MenuId == menu && row.ActionCode == "history").ExecuteDeleteAsync();
            Assert.Equal(missing, await AssertError(() => AdmitBound(fx, db, sample, finals)));
            Assert.Equal(missing, await AssertError(() => AdmitChoice(fx, db, sample, exact, finals)));
            Assert.Equal(missing, await AssertError(() => AdmitRate(fx, db, sample, exact, finals)));
            await transaction.RollbackToSavepointAsync("fx_revoke_rfq");
            foreach (var recheck in finals) await recheck(default);
            await transaction.CommitAsync();
        }

        [TenantManagementPostgresTheory]
        [InlineData("selection")]
        [InlineData("bound")]
        [InlineData("rate")]
        public async Task Staged_history_even_in_a_released_savepoint_needs_a_committed_original(string branch)
        {
            await using var h = await fixtures.Seed();
            await using var finance = await fixtures.RfqFinance(h, "FX");
            var (sample, reference) = Sample(h, finance);
            var fx = Owner(h.Db);
            var staged = sample with { Command = Guid.NewGuid(), Selection = Guid.NewGuid() };
            var ledger = await h.Db.Database.SqlQuery<Guid>($"""
                SELECT ledger_id AS "Value" FROM cp6_fin_fx_v1.observations WHERE tenant_id={sample.Tenant} AND id={sample.Selection}
                """).SingleAsync();
            var store = new FxPublicationStoreV1(h.Db, ledger);
            var saved = (await store.Latest<FxVersion>(sample.Series, "RATE", reference.Id, default))!;
            var stagedVersion = saved with { Id = Guid.NewGuid(), Sequence = "999" };
            var stagedReference = reference with
            {
                Id = stagedVersion.Id, Version = stagedVersion.Sequence,
                Digest = MainOwnerOperationJournalV1.Digest(BusinessPartnerWorkspaceV1.Canonical(stagedVersion))
            };
            var finals = new List<Func<CancellationToken, Task>>();
            Task ReadStaged() => branch switch
            {
                "selection" => AdmitChoice(fx, h.Db, staged, reference, finals),
                "bound" => AdmitBound(fx, h.Db, staged, finals),
                "rate" => AdmitRate(fx, h.Db, staged, stagedReference, finals),
                _ => throw new InvalidOperationException("未知的 FX 历史读取分支。")
            };
            await using (var tx = await h.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
            {
                await tx.CreateSavepointAsync("fx_staged");
                await CopyChoice(h.Db, sample.Selection, staged.Selection, expired: false);
                await StageUse(h.Db, staged);
                await store.Append(sample.Series, "RATE", stagedVersion.Id, stagedVersion.Sequence, stagedVersion, default);
                await tx.ReleaseSavepointAsync("fx_staged");
                await AssertError(ReadStaged);
                Assert.Empty(finals);
                await tx.RollbackAsync();
            }
            await using var read = await h.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            await AssertError(ReadStaged);
            await AdmitChoice(fx, h.Db, sample, reference, finals);
            await read.RollbackAsync();
        }

        [CurrentPermissionPostgresFact]
        public async Task Missing_subkeys_wrong_scope_and_revocation_have_identical_bodies_and_expiry_is_checked_at_finalization()
        {
            await using var h = await fixtures.Seed();
            await using var finance = await fixtures.RfqFinance(h, "FX");
            var (sample, reference) = Sample(h, finance);
            var fx = Owner(h.Db);
            var finals = new List<Func<CancellationToken, Task>>();
            var expiredSelection = Guid.NewGuid();
            await CopyChoice(h.Db, sample.Selection, expiredSelection, expired: true);
            var otherLedger = Guid.NewGuid();
            var otherContext = Guid.NewGuid();
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_fin_mfg_v1.ledgers(tenant_id,id,environment_id,mode,legal_entity_key,ledger_key,currency,business_date)
                VALUES ({h.Tenant},{otherLedger},{ScopeEnvironment.ToString("D")},'REAL',{UseLegal},'SIM-OTHER-BOOK','CNY',{GlBusinessDay});
                INSERT INTO cp6_fin_mfg_v1.members(tenant_id,ledger_id,subject_id) VALUES ({h.Tenant},{otherLedger},{h.User});
                INSERT INTO cp6_fin_mfg_v1.contexts(tenant_id,ledger_id,subject_id,token,expires_at)
                VALUES ({h.Tenant},{otherLedger},{h.User},{otherContext},clock_timestamp()+interval '15 minutes')
                """);

            await using var tx = await h.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            var missing = await AssertError(() => AdmitBound(fx, h.Db, sample with { Command = Guid.NewGuid() }, finals));
            Assert.Equal(missing, await AssertError(() => AdmitChoice(fx, h.Db, sample with { Selection = Guid.NewGuid() }, reference, finals)));
            Assert.Equal(missing, await AssertError(() => AdmitRate(fx, h.Db, sample, reference with { Id = Guid.NewGuid() }, finals)));
            Assert.Equal(missing, await AssertError(() => AdmitRate(fx, h.Db, sample, reference with { Version = "999" }, finals)));
            Assert.Equal(missing, await AssertError(() => AdmitChoice(fx, h.Db, sample, reference with { Digest = new string('0', 64) }, finals)));
            Assert.Equal(missing, await AssertError(() => AdmitRate(fx, h.Db, sample, reference, finals, "SIM-WRONG-LEGAL")));
            Assert.Equal(missing, await AssertError(() => AdmitRate(fx, h.Db, sample with { Context = otherContext }, reference, finals)));
            Assert.Equal(missing, await AssertError(() => AdmitChoice(fx, h.Db, sample with { Context = Guid.NewGuid() }, reference, finals)));
            await using var foreign = server.Context(new TenantContext { CurrentTenantId = Guid.NewGuid() });
            await using var another = await foreign.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            Assert.Equal(missing, await AssertError(() => AdmitChoice(Owner(foreign), foreign, sample, reference, finals)));
            await another.RollbackAsync();
            await AssertError(() => AdmitChoice(fx, foreign, sample, reference, finals), 503, "ADOPTION_UNPROVEN");

            await AdmitChoice(fx, h.Db, sample with { Selection = expiredSelection }, reference, finals);
            Assert.Single(finals);
            await tx.CreateSavepointAsync("fx_revoke");
            var menu = h.Db.Sys_Menus.Where(row => row.MenuKey == FxPublicationOwnerV1.Resource);
            var menuId = await menu.Select(row => row.MenuId).SingleAsync();
            await h.Db.Sys_RoleActions.Where(row => row.RoleId == 72 && row.MenuId == menuId && row.ActionCode == "history").ExecuteDeleteAsync();
            Assert.Equal(missing, await AssertError(() => AdmitChoice(fx, h.Db, sample, reference, finals)));
            Assert.Equal(missing, await AssertError(() => finals[0](default)));
            await tx.RollbackToSavepointAsync("fx_revoke");
            await tx.CreateSavepointAsync("fx_hide_menu");
            await menu.ExecuteUpdateAsync(set => set.SetProperty(row => row.Enable, false));
            Assert.Equal(missing, await AssertError(() => AdmitRate(fx, h.Db, sample, reference, finals)));
            await tx.RollbackToSavepointAsync("fx_hide_menu");
            await tx.CreateSavepointAsync("fx_hide_field");
            h.Db.Sys_RoleFieldPerms.Add(new() { RoleId = 72, ResourceKey = FxPublicationOwnerV1.Resource, FieldName = "Rate", Access = 3 });
            await h.Db.SaveChangesAsync();
            h.Db.ChangeTracker.Clear();
            Assert.Equal(missing, await AssertError(() => AdmitRate(fx, h.Db, sample, reference, finals)));
            await tx.RollbackToSavepointAsync("fx_hide_field");
            await finals[0](default);
            await tx.RollbackAsync();

            var closeAt = Assert.Single(await h.Db.Database.SqlQuery<DateTimeOffset>($"""
                UPDATE cp6_fin_mfg_v1.contexts SET expires_at=clock_timestamp()+interval '5 seconds'
                WHERE tenant_id={sample.Tenant} AND token={sample.Context} RETURNING expires_at AS "Value"
                """).ToListAsync());
            finals.Clear();
            await using var expiring = await h.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            await AdmitChoice(fx, h.Db, sample, reference, finals);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            while (!await h.Db.Database.SqlQuery<bool>($"SELECT clock_timestamp()>={closeAt} AS \"Value\"").SingleAsync(deadline.Token))
                await Task.Delay(TimeSpan.FromMilliseconds(100), deadline.Token);
            Assert.Equal(missing, await AssertError(() => Assert.Single(finals)(default)));
            Assert.Equal(missing, await AssertError(() => AdmitChoice(fx, h.Db, sample, reference, finals)));
            await expiring.RollbackAsync();
        }

        [CurrentPermissionPostgresFact]
        public async Task Gate_and_context_lock_once_per_transaction_and_only_locks_lost_to_savepoint_are_reacquired()
        {
            var commands = new AdmissionCommands();
            await using var h = await fixtures.Seed(commands);
            await using var finance = await fixtures.RfqFinance(h, "FX");
            var (sample, reference) = Sample(h, finance);
            var fx = Owner(h.Db);
            await using var tx = await h.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            var finals = new List<Func<CancellationToken, Task>>();
            await tx.CreateSavepointAsync("fx_before_locks");
            await AdmitRate(fx, h.Db, sample, reference, finals);
            await AdmitChoice(fx, h.Db, sample, reference, finals);
            await AssertError(() => AdmitBound(fx, h.Db, sample, finals));
            Assert.Equal(new[] { "gate", "pin_context" }, commands.Locks);
            var firstRecheck = finals[0];
            await tx.RollbackToSavepointAsync("fx_before_locks");
            await AssertError(() => firstRecheck(default), 503, "ADOPTION_UNPROVEN");
            finals.Clear();
            await AdmitChoice(fx, h.Db, sample, reference, finals);
            Assert.Equal(new[] { "gate", "pin_context", "gate", "pin_context" }, commands.Locks);
            await tx.CreateSavepointAsync("fx_after_locks");
            await AdmitRate(fx, h.Db, sample, reference, finals);
            await tx.RollbackToSavepointAsync("fx_after_locks");
            await AdmitChoice(fx, h.Db, sample, reference, finals);
            await finals[0](default);
            Assert.Equal(new[] { "gate", "pin_context", "gate", "pin_context" }, commands.Locks);
            Assert.Equal(0, commands.WriteGateCalls);
            await tx.RollbackAsync();

            commands.Locks.Clear();
            finals.Clear();
            await using var preheld = await h.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            await new FxPublicationStoreV1(h.Db, Guid.Empty).Gate(default);
            await AdmitChoice(fx, h.Db, sample, reference, finals);
            Assert.Equal(new[] { "gate", "pin_context" }, commands.Locks);
            await preheld.RollbackAsync();
        }

        [CurrentPermissionPostgresFact]
        public async Task Gate_waiter_reads_newly_committed_selection_and_use_then_blocks_real_publication_and_context_writers()
        {
            await using var h = await fixtures.Seed();
            var board = await fixtures.FxSetup(h, "fx-history-wait", transactionPurpose: true, legal: UseLegal);
            await using var host = board.Host;
            var root = await FxCreate(board, "SIM-A", purpose: RfqRoute.Purpose);
            await FxPublish(board, root);
            await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_fin_fx_v1.consumer_registrations VALUES ({h.Tenant},{board.Ledger},{Guid.NewGuid()},
                    {RfqRoute.Route},'BPA',{board.Policy},{RfqRoute.Purpose},1,true)
                """);
            var choice = await board.Maker.Write("/use-selections", new
            {
                policyId = board.Policy, baseCurrency = "CNY", quoteCurrency = "USD", purpose = RfqRoute.Purpose,
                rateType = "SIM-RATE", businessDate = GlBusinessDay, path = "DIRECT"
            });
            var selection = choice.GetProperty("resolutionId").GetGuid();
            var rateJson = await h.Db.Database.SqlQuery<string>($"""
                SELECT (body->'rate')::text AS "Value" FROM cp6_fin_fx_v1.observations WHERE tenant_id={h.Tenant} AND id={selection}
                """).SingleAsync();
            var reference = JsonSerializer.Deserialize<FxExactRef>(rateJson, FxPublicationRules.WireFormat)!;
            var sample = new RfqSample(h.Tenant, h.User, board.Maker.Context, Guid.NewGuid(), selection, root, rateJson);
            var later = sample with { Selection = Guid.NewGuid(), Command = Guid.NewGuid() };
            var fx = Owner(h.Db);
            var finals = new List<Func<CancellationToken, Task>>();
            var tenant = new TenantContext { CurrentTenantId = h.Tenant };
            await using var writer = server.Context(tenant);
            await using var monitor = server.Context(tenant);

            await using (var before = await h.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
            {
                await AssertError(() => AdmitChoice(fx, h.Db, later, reference, finals));
                await AssertError(() => AdmitBound(fx, h.Db, later, finals));
                await before.RollbackAsync();
            }
            await using (var selectionWriter = await writer.Database.BeginTransactionAsync(IsolationLevel.Serializable))
            {
                await new FxPublicationStoreV1(writer, board.Ledger).Gate(default);
                await CopyChoice(writer, sample.Selection, later.Selection, expired: false);
                var writerFx = Owner(writer);
                var started = await writerFx.BeginUse(new(later.Context, later.Selection, later.Command, Guid.NewGuid()), RfqRoute,
                    later.Actor, "BPA", "USD", GlBusinessDay, MainOwnerOperationJournalV1.Encode(new { fixture = "模拟采购结果" }), default);
                var pending = Assert.IsType<FxPublicationOwnerV1.PendingUse>(started.Pending);
                var result = new FxConsumerResultV1(pending.ResultId, "SIM-RFQ-ORIGINAL", "1");
                await writerFx.BindUse(pending, result, default);
                await using var read = await h.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
                var reading = AdmitChoice(fx, h.Db, later, reference, finals);
                await WaitForBlock(monitor, Pid(h.Db), Pid(writer), reading, "advisory", "选择和 Use 提交前的准入");
                await selectionWriter.CommitAsync();
                await reading.WaitAsync(TimeSpan.FromSeconds(10));
                await AssertError(() => AdmitChoice(fx, h.Db, later, reference with { Version = "999" }, finals));
                await AdmitChoice(fx, h.Db, later, reference, finals);
                var original = await AdmitBound(fx, h.Db, later, finals);
                Assert.Equal((later.Command, pending.UseRef, pending.Rate, result),
                    (original.OriginalCommandId, original.UseRef, original.Rate, original.Result));
                foreach (var recheck in finals) await recheck(default);
                await read.CommitAsync();
            }

            async Task ProveWriterWaits(Func<Task> write, string operation)
            {
                finals.Clear();
                await using var read = await h.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
                await AdmitChoice(fx, h.Db, sample, reference, finals);
                await using var change = await writer.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
                var changing = write();
                await WaitForBlock(monitor, Pid(writer), Pid(h.Db), changing, "transactionid", operation);
                await Assert.Single(finals)(default);
                await read.CommitAsync();
                await changing.WaitAsync(TimeSpan.FromSeconds(10));
                await change.RollbackAsync();
            }

            var successor = await board.Maker.Write($"/rates/{root}/revisions", FxInput(await FxHead(board.Maker, root),
                new { draft = FxContent(GlBusinessDay, false, "0.000000000001", RfqRoute.Purpose) }));
            var (preview, decision) = await FxReleasePreview(board, root);
            finals.Clear();
            await using (var read = await h.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
            {
                await AdmitChoice(fx, h.Db, later, reference, finals);
                var publish = board.Reviewer.Write($"/rates/{root}/release", FxInput(preview, new { decisionId = decision }));
                await WaitForBlock(monitor, null, Pid(h.Db), publish, "advisory", "正式后继发布");
                await Assert.Single(finals)(default);
                await read.CommitAsync();
                await publish.WaitAsync(TimeSpan.FromSeconds(15));
            }
            finals.Clear();
            await using (var history = await h.Db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted))
            {
                var published = await new FxPublicationStoreV1(h.Db, board.Ledger)
                    .Latest<FxVersion>(root, "RATE", successor.GetProperty("versionId").GetGuid(), default);
                Assert.Equal("0.000000000001", published?.Content.Rate);
                Assert.Equal("1234567890123456.123456789012", await AdmitRate(fx, h.Db, sample, reference, finals));
                Assert.Equal(reference, JsonSerializer.Deserialize<FxExactRef>(rateJson, FxPublicationRules.WireFormat));
                await AdmitChoice(fx, h.Db, later, reference, finals);
                Assert.Equal("1234567890123456.123456789012", (await AdmitBound(fx, h.Db, later, finals)).Rate);
                await history.RollbackAsync();
            }
            await ProveWriterWaits(() => writer.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE cp6_fin_mfg_v1.members SET enabled=false WHERE tenant_id={sample.Tenant} AND subject_id={sample.Actor}
                """), "撤员");
            await ProveWriterWaits(() => writer.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE cp6_fin_mfg_v1.contexts SET token={Guid.NewGuid()} WHERE tenant_id={sample.Tenant} AND token={sample.Context}
                """), "上下文换档");
        }

        private static int Pid(CP6Context db) => ((NpgsqlConnection)db.Database.GetDbConnection()).ProcessID;

        private async Task WaitForBlock(CP6Context monitor, int? blocked, int blocker, Task pending, string expected, string operation)
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (!pending.IsCompleted)
            {
                var waiting = await monitor.Database.SqlQuery<string>($"""
                    SELECT wait_event AS "Value" FROM pg_catalog.pg_stat_activity WHERE datname=current_database()
                        AND (CAST({blocked} AS int) IS NULL OR pid={blocked}) AND wait_event IS NOT NULL
                        AND {blocker}=ANY(pg_catalog.pg_blocking_pids(pid))
                    """).SingleOrDefaultAsync(limit.Token);
                if (waiting != null)
                {
                    Assert.Equal(expected, waiting);
                    output.WriteLine($"{operation}经 pg_blocking_pids 确认等候原会话，wait_event={waiting}。");
                    return;
                }
                await Task.Delay(TimeSpan.FromMilliseconds(20), limit.Token);
            }
            if (pending.IsFaulted) await pending;
            Assert.False(pending.IsCompleted, "预期 PostgreSQL 报告同根等待，语句却已结束。");
        }

        private sealed record RfqSample(Guid Tenant, Guid Actor, Guid Context, Guid Command, Guid Selection, Guid Series, string RateJson);

        private static (RfqSample Sample, FxExactRef Reference) Sample(Harness h, RfqFinanceSetup finance) =>
            (new(h.Tenant, h.User, finance.Context!.Value, Guid.NewGuid(), finance.FxSelection!.Value, finance.Rate!.SeriesId, ""),
                finance.Rate.Version);

        private static Task CopyChoice(CP6Context db, Guid original, Guid copy, bool expired) =>
            db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_fin_fx_v1.observations(tenant_id,ledger_id,id,actor_id,context_id,kind,body,expires_at)
                SELECT tenant_id,ledger_id,{copy},actor_id,context_id,kind,body,
                    CASE WHEN {expired} THEN clock_timestamp()-interval '1 second' ELSE expires_at END
                FROM cp6_fin_fx_v1.observations WHERE tenant_id={db.CurrentTenantId} AND id={original}
                """);

        private static Task StageUse(CP6Context db, RfqSample sample)
        {
            // 隔离夹具模拟同事务完整四事实。产品写入口继续要求 Serializable。
            var id = Guid.NewGuid();
            var result = Guid.NewGuid();
            var bytes = MainOwnerOperationJournalV1.Encode(new { fixture = "模拟外层暂存" });
            var digest = MainOwnerOperationJournalV1.Digest(bytes);
            return db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_fin_fx_v1.consumer_intents
                    (tenant_id,ledger_id,id,owner,route_key,actor_id,command_id,effect_key,purpose,selection_id,result_id,body,digest)
                SELECT tenant_id,ledger_id,{id},{RfqRoute.Owner},{RfqRoute.Route},{sample.Actor},{sample.Command},
                    {Guid.NewGuid()},{RfqRoute.Purpose},{sample.Selection},{result},{bytes},{digest}
                FROM cp6_fin_fx_v1.observations WHERE tenant_id={sample.Tenant} AND id={sample.Selection};
                INSERT INTO cp6_fin_fx_v1.business_uses(tenant_id,ledger_id,id,body,digest)
                SELECT tenant_id,ledger_id,id,body,digest FROM cp6_fin_fx_v1.consumer_intents WHERE tenant_id={sample.Tenant} AND id={id};
                INSERT INTO cp6_fin_fx_v1.consumer_results(tenant_id,ledger_id,id,body,digest)
                SELECT tenant_id,ledger_id,id,body,digest FROM cp6_fin_fx_v1.consumer_intents WHERE tenant_id={sample.Tenant} AND id={id};
                INSERT INTO cp6_fin_fx_v1.use_bindings(tenant_id,ledger_id,id,body,digest)
                SELECT tenant_id,ledger_id,id,body,digest FROM cp6_fin_fx_v1.consumer_intents WHERE tenant_id={sample.Tenant} AND id={id}
                """);
        }

        private sealed class AdmissionCommands : DbCommandInterceptor
        {
            internal List<string> Locks { get; } = [];
            internal int WriteGateCalls { get; private set; }

            public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
                CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
            {
                Record(command);
                return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
            }

            public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
                CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
            {
                Record(command);
                return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
            }

            private void Record(DbCommand command)
            {
                if (command.CommandText.Contains("cp6_fin_fx_v1.gate(", StringComparison.Ordinal)) Locks.Add("gate");
                if (command.CommandText.Contains("cp6_fin_fx_v1.pin_context(", StringComparison.Ordinal)) Locks.Add("pin_context");
                if (command.CommandText.Contains("cp6_fin_fx_v1.use_gate(", StringComparison.Ordinal)) WriteGateCalls++;
            }
        }

        private static FxPublicationOwnerV1 Owner(CP6Context db) =>
            new(db, null!, new ManufacturingFinanceScopeV1(db, ScopeEnvironment.ToString("D")));

        private static Task<string> AdmitRate(FxPublicationOwnerV1 fx, CP6Context db, RfqSample sample, FxExactRef exact,
            List<Func<CancellationToken, Task>> finals, string legal = UseLegal) =>
            fx.ReadRateInConsumerForAdmissionAsync(db, sample.Context, sample.Actor, sample.Series, exact, legal, "REAL", finals.Add, default);

        private static Task AdmitChoice(FxPublicationOwnerV1 fx, CP6Context db, RfqSample sample, FxExactRef exact,
            List<Func<CancellationToken, Task>> finals) =>
            fx.RequireChosenHistoryForAdmissionAsync(db, sample.Context, sample.Actor, sample.Selection, exact, finals.Add, default);

        private static Task<FxPublicationOwnerV1.Used> AdmitBound(FxPublicationOwnerV1 fx, CP6Context db, RfqSample sample,
            List<Func<CancellationToken, Task>> finals, FxConsumerRouteV1? route = null) =>
            fx.ReadBoundInConsumerForAdmissionAsync(db, sample.Context, sample.Actor, route ?? RfqRoute, sample.Command, finals.Add, default);

        private static async Task<byte[]> AssertError(Func<Task> action, int status = 404, string code = "NOT_FOUND_OR_NOT_VISIBLE")
        {
            var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(action);
            Assert.Equal(status, error.Status);
            Assert.Equal(code, error.Message);
            return MainOwnerOperationJournalV1.Encode(new { error.Status, code = error.Message });
        }
    }
}
