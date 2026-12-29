using System.Data;
using System.Data.Common;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    public sealed partial class PurchaseReceiptAdmissionPostgreSqlTests
    {
        [CurrentPermissionPostgresFact]
        public async Task WP1060B_same_order_two_receipts_hold_all_receipts_before_inbound()
        {
            await using var f = await MovePurchases("NONE", sameOrder: true);
            Assert.Single(f.Receipts.Select(r => r.PoId).Distinct());
            var operation = await Movement(f.H, [.. f.Roots.Reverse(), f.Roots[0]]);
            var before = await Totals(f.H);
            var (stock, iqc, _) = Participants(f, f.H);
            f.Trace.Active = true;
            await stock.CheckPurchaseMoveAsync(operation.Source, operation.Intent, iqc, default);
            f.Trace.Active = false;
            output.WriteLine(string.Join(" → ", f.Trace.Steps));
            Assert.Equal(["GR", "GR", "IN", "IN"], f.Trace.Steps.Where(x => x is "GR" or "IN"));
            CheckOrder(f, 1, 2);
            Assert.Equal(before, await Totals(f.H));
        }

        private static (StockMovementService Stock, IqcInspectionOwnerV1 Iqc, OperationsOwnerV1 Owner)
            Participants(MoveFixture f, Harness h)
        {
            var (_, _, gr) = Owners(h, h.Db, f.Purchase.Catalog, f.Purchase.Professional);
            var owner = IqcAuthority(h);
            var sequence = new WmsSequenceService(h.Db);
            var stock = new StockMovementService(h.Db, sequence, owner: owner);
            var inbound = new InboundService(h.Db, sequence, stock, owner: owner, receiptSources: new([gr])).ReceiptProtocol;
            var family = new IqcFamilyEvidence(h, f.Family.Domain, f.Family.Registration);
            foreach (var pair in f.Family.AdditionalLeaves) family.AdditionalLeaves.Add(pair.Key, pair.Value);
            var quality = IqcPolicyOwner(h, f.Professional, gr, family);
            return (stock, new(h.Db, owner, ScopeFence(h), gr, inbound, quality, null), owner);
        }

        private static Task<string> Totals(Harness h) => h.Db.Database.SqlQueryRaw<string>("""
            SELECT concat_ws('/',
              (SELECT count(*) FROM cp6_stock_posting_v1.results),
              (SELECT count(*) FROM cp6_stock_posting_v1.executions),
              (SELECT count(*) FROM cp6_stock_posting_v1.legs),
              (SELECT count(*) FROM cp6_stock_posting_v1.source_uses),
              (SELECT count(*) FROM cp6_stock_posting_v1.outbox),
              (SELECT count(*) FROM cp6_stock_posting_v1.pool_writes),
              (SELECT count(*) FROM cp6_inbound_receipt_v1.facts),
              (SELECT count(*) FROM cp6_inbound_receipt_v1.source_roots),
              (SELECT count(*) FROM cp6_pur_gr_v1.facts),
              (SELECT count(*) FROM cp6_wms_iqc_v1.tasks),
              (SELECT count(*) FROM cp6_quality_policy_v1.family_cuts),
              (SELECT count(*) FROM cp6_quality_policy_v1.task_contexts),
              (SELECT count(*) FROM cp6_quality_policy_v1.family_outbox),
              (SELECT count(*) FROM cp6_quality_policy_v1.effect_uses)) AS "Value"
            """).SingleAsync();

        private sealed class MoveLocks : DbCommandInterceptor
        {
            internal bool Active;
            internal readonly List<(string Stage, string Address)> Log = [];
            internal IEnumerable<string> Steps => Log.Select(x => x.Stage);
            internal string[] Addresses(string stage) => Log.Where(x => x.Stage == stage).Select(x => x.Address).ToArray();

            public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
                CommandEventData data, InterceptionResult<DbDataReader> result, CancellationToken ct = default)
            {
                // 标记首次检查税回执的时点，区别于持锁后的终检复读。
                if (Active && command.CommandText.Contains("SELECT EXISTS (SELECT FROM cp6_po_v1.tax_uses") &&
                    !Steps.Contains("Tax")) Log.Add(("Tax", "tax_uses"));
                return ValueTask.FromResult(result);
            }

            public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
                CommandEventData data, InterceptionResult<int> result, CancellationToken ct = default)
            {
                if (!Active) return ValueTask.FromResult(result);
                var sql = command.CommandText;
                var arg = command.Parameters.Count == 0 ? null : command.Parameters[command.Parameters.Count - 1].Value;
                var name = arg?.ToString() ?? "";
                if (sql.Contains("cp6_pur_gr_v1.hold_receipt(")) Log.Add(("GR", name));
                if (sql.Contains("cp6_pur_gr_v1.hold_arrival(")) Log.Add(("Arrival", name));
                if (sql.Contains("cp6_inbound_receipt_v1.hold_request(")) Log.Add(("IN", name));
                if (sql.Contains("cp6_inbound_receipt_v1.hold_source(")) Log.Add(("Source", name));
                if (sql.Contains("cp6_fin_fx_v1.gate(")) Log.Add(("FX", "FX"));
                if (sql.Contains("pg_advisory_xact_lock"))
                {
                    if (arg is long) Log.Add(("Stock", name));
                    else if (name.StartsWith("cp6-po/")) Log.Add(("PO", name));
                    else if (name.StartsWith("cp6-rfq/")) Log.Add((name.Contains("/resource/") ? "Resource" : "Group", name));
                    else if (name.StartsWith("cp6-iqc/")) Log.Add(("Task", name));
                    else if (sql.Contains("_shared(") && name.Length == 64) Log.Add(("Family", name));
                    else if (sql.Contains("_shared(") && Steps.Contains("Family")) Log.Add(("Policy", name));
                }
                return ValueTask.FromResult(result);
            }
        }

        private void CheckOrder(MoveFixture f, int orders, int parts)
        {
            var trace = f.Trace;
            output.WriteLine(string.Join(Environment.NewLine, trace.Log.Select(x => x.Stage + " " + x.Address)));
            var stages = new[] { "PO", "Resource", "Group", "Arrival", "GR", "Stock", "Source", "IN", "FX", "Tax", "Family", "Policy", "Task" };
            var ranks = trace.Steps.Select(step => Array.IndexOf(stages, step)).ToArray();
            Assert.Equal(ranks.Order(), ranks);
            Assert.Equal(orders, trace.Addresses("PO").Length);
            Assert.Equal(orders, trace.Addresses("Group").Length);
            Assert.Equal(orders, trace.Addresses("Arrival").Length);
            Assert.Equal(f.Receipts.Select(r => r.Id).Order(), trace.Addresses("GR").Select(Guid.Parse));
            Assert.Equal(2, trace.Addresses("IN").Length);
            Assert.Single(trace.Addresses("Tax"));
            var domains = f.Receipts.SelectMany(r => r.Parts).OrderBy(p => p.Id).ToArray();
            Assert.Equal(parts, domains.Length);
            var expected = domains.Select(p => QualityPolicyRules.Digest(new { schema = "QAP-FAMILY-36",
                CurrentTenantId = f.H.Tenant, environment = ScopeEnvironment, mode = "REAL", owner = p.Domain.Owner, p.Id, Stage = "IQC" }));
            Assert.Equal(expected, trace.Addresses("Family"));
            Assert.Single(trace.Addresses("Policy"));
            Assert.Equal(f.Receipts.SelectMany(r => r.Parts).Select(l => l.Id).Order(),
                trace.Addresses("Task").Select(s => Guid.Parse(s.Split('/')[^1])));
            Assert.NotEmpty(trace.Addresses("Source"));
            Assert.NotEmpty(trace.Addresses("Stock"));
            foreach (var stage in stages)
            {
                var actual = trace.Addresses(stage);
                Assert.Equal(actual.Distinct(), actual);
                if (stage == "Stock") Assert.Equal(actual.Select(long.Parse).Order(), actual.Select(long.Parse));
                else if (stage != "Family") Assert.Equal(actual.Order(StringComparer.Ordinal), actual);
            }
        }

        [CurrentPermissionPostgresFact]
        public async Task WP1060B_foreign_multi_leaf_reverse_connections_and_savepoint_reacquire()
        {
            await using var f = await MovePurchases("EXEMPT");
            var h = f.H;
            var db = h.Db;
            var (stock, iqc, owner) = Participants(f, h);
            var plan = await Movement(h, [.. f.Roots, f.Roots[^1]]);
            var reverse = ReverseLines(plan);
            var orders = f.Receipts.Select(r => r.PoId).Distinct().ToArray();
            Assert.Equal(["CNY", "USD"], await db.Database.SqlQuery<string>($"""
                SELECT currency AS "Value" FROM cp6_po_v1.orders
                WHERE tenant_id={h.Tenant} AND id=ANY({orders}) ORDER BY currency
                """).ToArrayAsync());
            var before = await Totals(h);
            var database = db.Database.GetDbConnection().Database;
            await using var other = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = h.Tenant });
            await using var observer = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = h.Tenant });
            await observer.Database.OpenConnectionAsync();
            var second = Participants(f, h with { Db = other });
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(100));
            Task? waiting = null;
            await owner.ExecuteAsync(OperationsOwnerV1.Stock, "edit", true, async (reader, ct) =>
            {
                var outer = db.Database.CurrentTransaction!;
                await outer.CreateSavepointAsync("batch", ct);
                f.Trace.Active = true;
                var discarded = await stock.HoldPurchaseMoveWithinOwnerAsync(reader, plan.Source, plan.Intent, iqc, ct);
                CheckOrder(f, 2, 3);
                Assert.Single(f.Trace.Addresses("FX"));
                var first = f.Trace.Log.ToArray();
                await outer.RollbackToSavepointAsync("batch", ct);
                Assert.Equal("LOCK_PLAN_UNPROVEN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                    () => discarded.RecheckAsync(ct))).Message);
                f.Trace.Log.Clear();
                var held = await stock.HoldPurchaseMoveWithinOwnerAsync(reader, plan.Source, plan.Intent, iqc, ct);
                Assert.Equal("LOCK_PLAN_UNPROVEN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                    () => discarded.RecheckAsync(ct))).Message);
                var execution = await plan.Source.ReadPlanAsync(db, reader, plan.Intent, ct);
                var subset = StockPostingProviderV1.Validate(db, reader, plan.Source, plan.Intent, execution!);
                await StockPostingSourceLedgerV1.Precollect(db, [subset], ct);
                await held.RecheckAsync(ct);
                Assert.Equal(first, f.Trace.Log);
                var pid = ((NpgsqlConnection)db.Database.GetDbConnection()).ProcessID;
                waiting = second.Stock.CheckPurchaseMoveAsync(reverse.Source, reverse.Intent, second.Iqc, ct);
                var wait = await WaitForFence((NpgsqlConnection)observer.Database.GetDbConnection(), pid,
                    "%cp6_authentication_v1.acquire()%", null, waiting);
                output.WriteLine($"反序连接 {wait.Backend} 在 IAM 等待 {pid}");
                Assert.Empty(await AdvisoryLocks((NpgsqlConnection)observer.Database.GetDbConnection(), wait.Backend, ct));
                return true;
            }, timeout.Token);
            await waiting!;
            f.Trace.Active = false;
            var firstSequence = f.Trace.Log.ToArray();
            f.Trace.Log.Clear();
            f.Trace.Active = true;
            await stock.CheckPurchaseMoveAsync(reverse.Source, reverse.Intent, iqc, timeout.Token);
            Assert.Equal(firstSequence, f.Trace.Log);
            CheckOrder(f, 2, 3);
            Assert.Equal(before, await Totals(h));
        }

        [CurrentPermissionPostgresFact]
        public async Task VB1060_root_parent_savepoint_reacquire_commits()
        {
            await using var f = await MovePurchases("NONE", sameOrder: true);
            var h = f.H;
            var plan = await Movement(h, f.Roots);
            var before = await Totals(h);
            var (stock, iqc, owner) = Participants(f, h);
            try
            {
                await owner.ExecuteAsync(OperationsOwnerV1.Stock, "edit", true, async (parent, ct) =>
                {
                    var outer = h.Db.Database.CurrentTransaction!;
                    await outer.CreateSavepointAsync("batch", ct);
                    f.Trace.Active = true;
                    var old = await stock.HoldPurchaseMoveWithinOwnerAsync(parent, plan.Source, plan.Intent, iqc, ct);
                    var sequence = f.Trace.Log.ToArray();
                    Assert.NotEmpty(sequence);
                    await outer.RollbackToSavepointAsync("batch", ct);
                    var invalid = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => old.RecheckAsync(ct));
                    Assert.Equal("LOCK_PLAN_UNPROVEN", invalid.Message);
                    output.WriteLine("原生库存外层回退后，旧批不可复用。");
                    f.Trace.Log.Clear();
                    var current = await stock.HoldPurchaseMoveWithinOwnerAsync(parent, plan.Source, plan.Intent, iqc, ct);
                    await current.RecheckAsync(ct);
                    Assert.Equal(sequence, f.Trace.Log);
                    output.WriteLine($"同一根访问器整批重取 {sequence.Length} 项，顺序相同，新批复核成功，进入外层终检。");
                    return true;
                }, default);
                output.WriteLine("库存外层已提交。");
            }
            finally
            {
                Assert.Equal(before, await Totals(h));
                output.WriteLine("14 项业务表计数未变。");
            }
        }

        [TenantManagementPostgresTheory]
        [InlineData("NO_REACQUIRE")]
        [InlineData("FAILED_REACQUIRE")]
        [InlineData("OTHER_GROUP")]
        [InlineData("SECOND_ROLLBACK")]
        [InlineData("REVOKE")]
        [InlineData("VOID")]
        public async Task WP1060B_savepoint_requires_current_batch_at_commit(string change)
        {
            await using var f = await MovePurchases("NONE", sameOrder: true);
            var h = f.H;
            var (stock, iqc, owner) = Participants(f, h);
            var plan = await Movement(h, f.Roots);
            var other = change == "OTHER_GROUP" ? await Movement(h, f.Roots) : null;
            var before = await Totals(h);
            var returned = false;
            var denial = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                owner.ExecuteAsync(OperationsOwnerV1.Stock, "edit", true, async (parent, ct) =>
                {
                    var outer = h.Db.Database.CurrentTransaction!;
                    Task<StockMoveAdmissionV1> Hold(MoveInput input) =>
                        stock.HoldPurchaseMoveWithinOwnerAsync(parent, input.Source, input.Intent, iqc, ct);
                    await outer.CreateSavepointAsync("batch", ct);
                    await Hold(plan);
                    await outer.RollbackToSavepointAsync("batch", ct);
                    switch (change)
                    {
                        case "NO_REACQUIRE":
                            break;
                        case "FAILED_REACQUIRE":
                            f.Purchase.Professional.Disclose = false;
                            Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => Hold(plan))).Status);
                            f.Purchase.Professional.Disclose = true;
                            break;
                        case "OTHER_GROUP":
                            Assert.Equal("LOCK_PLAN_UNPROVEN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(
                                () => Hold(other!))).Message);
                            break;
                        default:
                            var current = await Hold(plan);
                            await current.RecheckAsync(ct);
                            if (change == "SECOND_ROLLBACK") await outer.RollbackToSavepointAsync("batch", ct);
                            else if (change == "REVOKE") f.Purchase.Professional.Disclose = false;
                            else
                            {
                                var id = f.Receipts.Last().Id;
                                await new GoodsReceiptStoreV1(h.Db).AddFact(id, "VOID", 2, new { Id = id }, ct);
                            }
                            break;
                    }
                    returned = true;
                    return true;
                }, default));
            Assert.True(returned);
            if (change is "REVOKE" or "VOID")
                Assert.Equal((404, "NOT_FOUND_OR_NOT_VISIBLE"), (denial.Status, denial.Message));
            else Assert.Equal("LOCK_PLAN_UNPROVEN", denial.Message);
            Assert.Equal(before, await Totals(h));
        }

        private static async Task<InboundOriginalResultV1> PostOriginal(InboundReceiptProtocolV1 inlet, GoodsReceiptViewV1 receipt)
        {
            var permit = Guid.Parse(receipt.Grant!.Id);
            Assert.Equal("READY", (await inlet.PreparePurchaseAsync(receipt.Id, permit, receipt.ScopeTag, default)).Status);
            var posted = await inlet.PostPurchaseAsync(receipt.Id, permit, default);
            Assert.Equal("POSTED", posted.Status);
            return posted;
        }

        // 模拟上游已签发的移动计划。采购、IN、质量登记和库存原结果均来自真实产品调用。
        private sealed record MoveInput(SimulatedQuantitySource Source, ReturnStockPlanRefV1 Intent);
        private sealed record BirthLine(Guid Root, byte[] Original, string Part);

        // 同一执行、叶、额度、地点和重复根只反转到达顺序，以便逐项比较完整物理地址。
        private static MoveInput ReverseLines(MoveInput operation)
        {
            var saved = operation.Source.Plans[operation.Intent.Id];
            var manifest = saved.Manifest with { Parts = [.. saved.Manifest.Parts.Reverse()] };
            var lines = saved.Request.Data.GetProperty("lines").EnumerateArray().Reverse().ToArray();
            var request = saved.Request with
            {
                Data = JsonSerializer.SerializeToElement(new { kind = "MOVE", lines }, RmaFormalStoreV1.Json),
                ExecutionManifestRef = saved.Request.ExecutionManifestRef with { Digest = RmaFormalStoreV1.Digest(manifest) }
            };
            var intent = saved.Intent with { Digest = RmaFormalStoreV1.Digest(request) };
            var source = new SimulatedQuantitySource();
            source.Plans.Add(intent.Id, saved with { Intent = intent, Manifest = manifest, Request = request, Lines = [.. saved.Lines.Reverse()] });
            return new(source, intent);
        }

        private static async Task<MoveInput> Movement(Harness h, Guid[] roots)
        {
            var source = new SimulatedQuantitySource();
            var id = Guid.NewGuid();
            var execution = id.ToString("D");
            FulfilmentRefV1 Ref(string name) => GrTestRef(source.Producer, name);
            var wire = new ReturnStockWireSourceV1(source.Producer, "APPROVED", execution, "1", execution, "1");
            var parts = new List<ReturnStockPartV1>();
            var lines = new List<object>();
            var facts = new List<StockPostingLineAuthorityV1>();
            var targetId = await h.Db.Locations.AsNoTracking().Where(l => l.WarehouseCd == "W01" && l.LocationCd != "RMA-Q" && !l.IsDeleted)
                .Select(l => l.Id).FirstOrDefaultAsync();
            if (targetId == Guid.Empty)
            {
                var target = new CP6.Entity.DomainModels.Wms.Location { WarehouseCd = "W01", LocationCd = "MOVE-B",
                    AreaCd = "A", LocationName = "移库准入测试位置" };
                h.Db.Locations.Add(target);
                await h.Db.SaveChangesAsync();
                targetId = target.Id;
                h.Db.ChangeTracker.Clear();
            }
            var births = await h.Db.Database.SqlQuery<BirthLine>($"""
                SELECT b.root_id AS "Root",r.original_intent AS "Original",b.line_key AS "Part"
                FROM cp6_stock_posting_v1.root_identities b JOIN cp6_stock_posting_v1.results r
                  ON (b.tenant_id,b.terminal_owner,b.terminal_id)=(r.tenant_id,r.owner,r.terminal_id)
                WHERE b.tenant_id={h.Tenant} AND b.root_id=ANY({roots})
                """).ToDictionaryAsync(b => b.Root);
            foreach (var root in roots)
            {
                var birth = births.GetValueOrDefault(root) ?? births.Values.First();
                using var document = JsonDocument.Parse(birth.Original);
                var original = document.RootElement.GetProperty("lines").Deserialize<StockPostingLineAuthorityV1[]>(RmaFormalStoreV1.Json)!
                    .Single(l => l.LineKey == birth.Part);
                var name = Guid.NewGuid().ToString("D");
                var address = original.Places.Single();
                var target = address with { Location = targetId };
                var allowance = Ref(name);
                var leaf = wire with { LineId = name };
                var offset = roots.Take(parts.Count).Count(r => r == root);
                var line = new
                {
                    clientLineKey = name, inputQuantity = "1",
                    sourceUse = new ReturnStockSourceUseV1(leaf, allowance, original.Unit, null),
                    spans = new[] { new ReturnStockSpanV1(root, offset.ToString(), (offset + 1).ToString()) },
                    sourcePlace = new ReturnStockPlaceV1("LOCATION", address.Warehouse, address.Location),
                    destination = new ReturnStockPlaceV1("LOCATION", target.Warehouse, target.Location),
                    retainedClaimIds = Array.Empty<Guid>()
                };
                parts.Add(new(name, leaf, new(source.Producer, name, "MOVE"), "1", original.Unit, "1", original.Unit,
                    allowance, StockPostingBusinessV1.Line(line)));
                lines.Add(line);
                facts.Add(original with { LineKey = name, Use = original.Use with { Action = "MOVE" }, Allowance = allowance,
                    Ceiling = "1", Places = [address, target] });
            }
            var manifest = new ReturnStockManifestV1("STK-SOURCE-EXECUTION-1", wire, "MOVE", "MOVE", DateTimeOffset.UnixEpoch,
                [.. parts], Ref(execution), new("SIMULATED-SITE", Ref("SITE"), Ref("SITE").Digest));
            var data = JsonSerializer.SerializeToElement(new { kind = "MOVE", lines }, RmaFormalStoreV1.Json);
            var request = new ReturnStockPlanRequestV1(wire, Ref("manifest") with { Digest = RmaFormalStoreV1.Digest(manifest) },
                manifest.OccurredAt, facts[0].Use, [], data, "模拟上游移库计划，仅验采购来源");
            var intent = new ReturnStockPlanRefV1(id, "1", RmaFormalStoreV1.Digest(request));
            source.Plans.Add(id, new(new(h.Tenant, h.User, ScopeEnvironment, "REAL", null!), intent, new(source.Producer, execution),
                manifest, request, manifest.AuthorityRef, [.. facts], new Dictionary<FulfilmentRefV1, StockPostingConversionV1>()));
            return new(source, intent);
        }

        private sealed record MoveFixture(Purchase Purchase, QualityFixture Professional, IqcFamilyEvidence Family,
            QualityPolicyViewV1 Policy, GoodsReceiptViewV1[] Receipts, MoveLocks Trace, HoldUseCommit Commit) : IAsyncDisposable
        {
            internal Harness H => Purchase.H;
            internal Guid[] Roots => Receipts.SelectMany(r => r.Amounts).Select(a => a.PhysicalRoot!.Value).ToArray();
            public ValueTask DisposeAsync() => Purchase.DisposeAsync();
        }

        // 在收货许可之前模拟专业提供者提交已核映射。政策签发、族登记和上下文均经原 QAP 入口。
        private sealed class BeforeReceipt(GoodsReceiptPolicyLeafV1 leaf) : IQualityMappedSourceV1
        {
            public string SourceOwner => leaf.Population.Source.Owner;
            public Task<QualityPolicySourceCutV1?> ReadAuthorizedCurrentAsync(CP6Context db, Guid actor, Guid environment,
                string mode, EngineeringSourceRefV1 source, CancellationToken ct) =>
                Task.FromResult(source == leaf.Population.Source ? leaf.Population : null);
            public Task<QualityMappedSourceCutV1?> HoldMappingAsync(CP6Context db, Guid actor, Guid environment,
                string mode, EngineeringSourceRefV1 source, string part, CancellationToken ct) =>
                Task.FromResult<QualityMappedSourceCutV1?>(source == leaf.Population.Source && part == leaf.Mapping.PartKey
                    ? new(leaf.Population, leaf.Mapping, db.Database.CurrentTransaction!) : null);
        }

        private async Task<MoveFixture> MovePurchases(string mode, bool sameOrder = false, string? singleQuantity = null,
            IInterceptor[]? additional = null, string? database = null)
        {
            var trace = new MoveLocks();
            var commit = new HoldUseCommit();
            QualityFixture professional = null!;
            var p = await CreatePurchaseFixture(database ?? await server.CreateIsolatedDatabaseAsync(), "40", sameOrder ? null : "FX",
                async host => professional = await fixtures.QualitySetup(host), null, false, false, [trace, commit, .. additional ?? []]);
            var h = p.H;
            await EngineeringAction(h, OperationsOwnerV1.InboundQc, "query");
            await EngineeringAction(h, OperationsOwnerV1.Quality, "ground-approve");
            var doc = professional.Document.Reference;
            var initial = professional.Create.Body!;
            var requirement = initial.Requirements.Single() with
            {
                Applicability = mode == "NONE" ? "NOT_APPLICABLE" : "APPLIES",
                ApplicabilityBasis = mode == "NONE" ? doc : null, Waivable = mode == "EXEMPT",
                WaiverBasis = mode == "EXEMPT" ? doc : null
            };
            professional = professional with { Create = professional.Create with { Body = initial with { Requirements = [requirement] } } };
            var policy = await PrepareIqcPolicy(h, professional, minimum: singleQuantity == "1" ? "1" : "40");
            var author = IqcPolicyOwner(h, professional, p.Gr);
            var reviewer = IqcPolicyOwner(DecisionActor(h, professional.First), professional, p.Gr);
            var people = new PolicyFixture(professional, policy.Plan, policy.Terms, author, reviewer);
            var decision = new QualityGroundDecisionV1(requirement.Id, mode == "NONE" ? "NOT_APPLICABLE" : "WAIVED",
                doc, mode == "EXEMPT" ? doc : null);
            var terms = await PublishedQualitySource(h, "QUALITY", "QAP-GROUND-BASIS-1",
                policy.Terms with { Decisions = [decision], Characteristics = null }, mode: "REAL");
            var input = policy.Plan with { Mode = mode, ProfessionalTerms = terms, Characteristics = null, Decisions = [decision] };
            var ground = await PolicyApproved(people, "GROUND", input);
            var current = await PolicyStep(author, await PolicyApproved(people, "POLICY",
                input with { Ground = ground.Reference, ProfessionalTerms = null, Decisions = null }), "ACTIVATE");

            var first = p.Receipt.Parts.Single();
            var order = await SeedGrPurchaseOriginal(h, first.Item, first.Unit.Id, site: "SIM-MOVE-SITE");
            var arrival = GrTestRef("SIMULATED_ARRIVAL_OWNER", Guid.NewGuid().ToString("D"));
            p.Professional.AdditionalArrival = new(Guid.Empty, arrival, arrival.Owner, "隔离库第二张订单", order.Order,
                order.Supplier, order.Site, DateTimeOffset.UnixEpoch, [new("1", first.Item, "100", first.Unit)]);
            var next = (await p.Gr.RegisterArrivalAsync(Guid.NewGuid(), new(order.Order, arrival), default)).ResourceId;
            GoodsReceiptSliceInputV1 Slice(string from, string to) => new("1", order.Line, order.Schedule, order.Portion, new(from, to));
            var ids = singleQuantity != null
                ? new[] { await Register(next, order.Revision, [Slice("0", singleQuantity)]) }
                : sameOrder
                ? new[] { await Register(next, order.Revision, [Slice("0", "40")]), await Register(next, order.Revision, [Slice("40", "100")]) }
                : new[] { await Register(p.Receipt.ArrivalId, p.Receipt.PoRevisionId,
                        [new(first.ArrivalLine, first.PoLineId, first.ScheduleId, first.PortionId, new("40", "100"))]),
                    await Register(next, order.Revision, [Slice("0", "40"), Slice("40", "100")]) };
            p.Professional.RequiresInspection = false;
            if (singleQuantity == "1") p.Professional.MoveSerial = GrTestRef("SIMULATED-SERIAL", Guid.NewGuid().ToString("D"));
            p.Professional.IqcEvidence = b =>
            {
                var mapped = policy.FreezeLeaf(b);
                return mapped with { Commercial = mapped.Commercial with { ValidTo = policy.Terms.Until } };
            };
            var leaves = new List<GoodsReceiptPolicyLeafV1>();
            await using (var tx = await h.Db.Database.BeginTransactionAsync(IsolationLevel.Serializable))
            {
                var store = new GoodsReceiptStoreV1(h.Db);
                foreach (var id in ids)
                {
                    var row = await store.Receipt(id, await store.Capture(default), default);
                    var original = GoodsReceiptStoreV1.Read<GoodsReceiptFrozenV1>(row!.Body);
                    foreach (var part in original.Parts)
                        leaves.Add((await p.Professional.HoldQualitySourceAsync(h.Db, h.User, original, part, default))!);
                }
                await tx.RollbackAsync();
            }
            var family = new IqcFamilyEvidence(h, leaves[0].Population.Source, RegisterEmpty(leaves[0].Mapping, doc));
            foreach (var leaf in leaves.Skip(1)) family.AdditionalLeaves.Add(leaf.Population.Source, RegisterEmpty(leaf.Mapping, doc));
            var qap = IqcPolicyOwner(h, professional, p.Gr, family);
            foreach (var registration in family.AdditionalLeaves.Values.Prepend(family.Registration))
                await QualityNative(h, (access, ct) => qap.CommitFamilyControlAsync(h.Db, access, family.Owner, registration, ct));
            foreach (var leaf in leaves)
            {
                var resolver = IqcPolicyOwner(h, professional, p.Gr, family, population: new BeforeReceipt(leaf));
                var selection = await QualityNative(h, (a, t) => resolver.ResolveMappedSourceAsync(h.Db, a, leaf.Population.Source,
                    leaf.Population.Control, leaf.Mapping.PartKey, [new("0", leaf.Mapping.LocalExtent)], null, true, t));
                Assert.Equal(mode, selection.Resolution.Mode);
                var digest = Assert.IsType<string>(selection.OriginalDigest);
                p.Professional.MoveDecisions[leaf.Part] = new("MAIN_QUALITY", digest, "1", digest);
            }
            var receipts = new List<GoodsReceiptViewV1>();
            foreach (var id in ids)
            {
                await p.Gr.IssueGrantAsync(Guid.NewGuid(), id, new(p.Proof), default);
                await PostOriginal(p.Inbound, await p.Gr.ReadReceiptAsync(id, default));
                receipts.Add(await p.Gr.ReadReceiptAsync(id, default));
            }
            return new(p, professional, family, current, [.. receipts], trace, commit);

            async Task<Guid> Register(Guid arrivalId, Guid revision, GoodsReceiptSliceInputV1[] lines) =>
                (await p.Gr.RegisterReceiptAsync(Guid.NewGuid(), new(arrivalId, revision, lines), default)).ResourceId;
        }


        [CurrentPermissionPostgresFact]
        public async Task WP1060B_missing_root_mapping_proof_and_revocation_hide_the_whole_batch()
        {
            await using var f = await MovePurchases("EXEMPT");
            var (stock, iqc, owner) = Participants(f, f.H);
            var plan = await Movement(f.H, f.Roots);
            var before = await Totals(f.H);
            async Task<byte[]> Hidden(MoveInput operation)
            {
                var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                    stock.CheckPurchaseMoveAsync(operation.Source, operation.Intent, iqc, default));
                Assert.Equal((404, "NOT_FOUND_OR_NOT_VISIBLE"), (error.Status, error.Message));
                Assert.Equal(before, await Totals(f.H));
                return JsonSerializer.SerializeToUtf8Bytes(new { error.Status, error.Message });
            }
            var missing = await Hidden(await Movement(f.H, [f.Roots[0], Guid.NewGuid()]));
            var saved = plan.Source.Plans[plan.Intent.Id];
            foreach (var scope in new[] { saved.Scope with { Tenant = Guid.NewGuid() },
                saved.Scope with { Environment = Guid.NewGuid() }, saved.Scope with { Sandbox = Guid.NewGuid() } })
            {
                plan.Source.Plans[plan.Intent.Id] = saved with { Scope = scope };
                Assert.Equal(missing, await Hidden(plan));
            }
            plan.Source.Plans[plan.Intent.Id] = saved;
            var professional = f.Purchase.Professional;
            var freeze = professional.IqcEvidence!;
            var part = f.Receipts.Last().Parts.Last();
            var source = part.Source with { DocumentId = part.Source.DocumentId.ToUpperInvariant(), LineId = part.Source.LineId.ToUpperInvariant() };
            Assert.True(GoodsReceiptProviderV1.MatchesPurchaseSource(part.Source, source));
            professional.Disclose = false;
            Assert.Equal(missing, await Hidden(plan));
            professional.Disclose = true;
            professional.IqcEvidence = b => b.Part == part.Id ? freeze(b) with { Part = Guid.NewGuid() } : freeze(b);
            Assert.Equal(missing, await Hidden(plan));
            professional.IqcEvidence = b => b.Part == part.Id
                ? freeze(b) with { Mapping = freeze(b).Mapping with { PartKey = Guid.NewGuid().ToString("D") } } : freeze(b);
            Assert.Equal(missing, await Hidden(plan));
            professional.IqcEvidence = freeze;
            professional.MissingQualityPart = part.Id;
            Assert.Equal(missing, await Hidden(plan));
            professional.MissingQualityPart = null;
            var original = professional.MoveDecisions[part.Id];
            foreach (var bad in new FulfilmentRefV1?[] { null, original with { Owner = "" }, original with { Owner = "OTHER" },
                original with { Id = "" }, original with { Version = "" }, original with { Digest = "" } })
                Assert.False(IqcInspectionOwnerV1.MatchesMovePolicy(bad, original.Digest));
            Assert.True(IqcInspectionOwnerV1.MatchesMovePolicy(original, original.Digest));

            // 已完整准入后，提交前外部专业读权消失，外层仍须拒绝。
            var denied = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                owner.ExecuteAsync(OperationsOwnerV1.Stock, "edit", true, async (a, t) =>
                {
                    await stock.HoldPurchaseMoveWithinOwnerAsync(a, plan.Source, plan.Intent, iqc, t);
                    professional.Disclose = false;
                    return true;
                }, default));
            Assert.Equal(404, denied.Status);
            professional.Disclose = true;
            Assert.Equal(before, await Totals(f.H));
            Assert.Equal(1, await f.H.Db.Sys_Menus.Where(m => m.MenuKey == "wms-stock")
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.Enable, false)));
            Assert.Equal(missing, await Hidden(plan));
        }

        [CurrentPermissionPostgresFact]
        public async Task WP1060B_staged_void_and_incomplete_family_are_never_evidence()
        {
            await using var f = await MovePurchases("NONE", sameOrder: true);
            var h = f.H;
            var db = h.Db;
            var (stock, iqc, owner) = Participants(f, h);
            var plan = await Movement(h, f.Roots);
            var before = await Totals(h);
            var selected = f.Receipts.Last();
            foreach (var release in new[] { false, true })
            {
                var denied = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                    owner.ExecuteAsync(OperationsOwnerV1.Stock, "edit", true, async (a, t) =>
                    {
                        var outer = db.Database.CurrentTransaction!;
                        await outer.CreateSavepointAsync("correction", t);
                        await new GoodsReceiptStoreV1(db).AddFact(selected.Id, "VOID", 2, new { selected.Id }, t);
                        if (release) await outer.ReleaseSavepointAsync("correction", t);
                        await stock.HoldPurchaseMoveWithinOwnerAsync(a, plan.Source, plan.Intent, iqc, t);
                        return true;
                    }, default));
                Assert.Equal((404, "NOT_FOUND_OR_NOT_VISIBLE"), (denied.Status, denied.Message));
                Assert.Equal(before, await Totals(h));
            }
            var key = f.Family.AdditionalLeaves.Values.Single().Key;
            var directory = new QualityCurrentStoreV1(db, ScopeEnvironment, "REAL");
            var row = await directory.Directory(key, null, default);
            var original = QualityPolicyStoreV1.Decode<QualityFamilyCutV1>(row!.Body, row.Digest);
            var head = Assert.Single(original.Heads);
            foreach (var open in new[] { true, false })
            {
                var blocked = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                    owner.ExecuteAsync(OperationsOwnerV1.Stock, "edit", true, async (a, t) =>
                    {
                        var next = original with { Revision = original.Revision + 1,
                            Heads = open ? [Reinspection(head.FamilyId, head.Ranges, head.Cause)] : [] };
                        await directory.Append(next, h.User, "QA-IQC", Guid.NewGuid().ToString("D"),
                            QualityPolicyRules.Digest(next), MainOwnerOperationJournalV1.Encode(head.Cause), t);
                        await stock.HoldPurchaseMoveWithinOwnerAsync(a, plan.Source, plan.Intent, iqc, t);
                        return true;
                    }, default));
                Assert.Equal(open ? "FAMILY_OBLIGATION_OPEN" : "STOCK_MOVE_QUALITY_UNPROVEN", blocked.Message);
                Assert.Equal(before, await Totals(h));
            }
            await stock.CheckPurchaseMoveAsync(plan.Source, plan.Intent, iqc, default);
            Assert.Equal(before, await Totals(h));
        }

        [CurrentPermissionPostgresFact]
        public async Task WP1060B_mixed_pending_and_skip_do_not_authorize_each_other()
        {
            await using var f = await MovePurchases("EXEMPT", sameOrder: true);
            var h = f.H;
            var p = f.Purchase;
            var pending = p.Receipt;
            Assert.Equal("PENDING", pending.Quality);
            // 第一张收货颁发许可时仍需检验。准备时必须按其原始质量状态复算授权。
            p.Professional.RequiresInspection = true;
            var posted = await PostOriginal(p.Inbound, pending);
            p.Professional.RequiresInspection = false;
            var root = Assert.Single(posted.StockResult!.Result!.Roots).RootId;
            GoodsReceiptPolicyLeafV1 basis;
            await using (var tx = await h.Db.Database.BeginTransactionAsync(IsolationLevel.Serializable))
            {
                var store = new GoodsReceiptStoreV1(h.Db);
                var row = await store.Receipt(pending.Id, await store.Capture(default), default);
                var original = GoodsReceiptStoreV1.Read<GoodsReceiptFrozenV1>(row!.Body);
                basis = (await p.Professional.HoldQualitySourceAsync(h.Db, h.User, original, original.Parts.Single(), default))!;
                await tx.RollbackAsync();
            }
            var registration = RegisterEmpty(basis.Mapping, f.Professional.Document.Reference);
            f.Family.AdditionalLeaves.Add(basis.Population.Source, registration);
            var policy = IqcPolicyOwner(h, f.Professional, p.Gr, f.Family);
            await QualityNative(h, (a, t) => policy.CommitFamilyControlAsync(h.Db, a, f.Family.Owner, registration, t));
            var (stock, iqc, _) = Participants(f, h);
            var before = await Totals(h);
            foreach (var roots in new Guid[][] { [.. f.Roots, root], [root, .. f.Roots] })
            {
                var move = await Movement(h, roots);
                var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                    stock.CheckPurchaseMoveAsync(move.Source, move.Intent, iqc, default));
                Assert.Equal("STOCK_MOVE_QUALITY_USE_REQUIRED", error.Message);
                Assert.Equal(before, await Totals(h));
            }
        }

        [CurrentPermissionPostgresFact]
        public async Task WP1060B_pending_rejected_applied_and_approved_reassessment_never_allow_moving()
        {
            await using var f = await SubmitMeasuredLeaf(await server.CreateIsolatedDatabaseAsync(), "100", true,
                (host, authority) => new StockIqcResultSourceV1(host.Db, authority, ScopeFence(host)), 90);
            await GrantAcceptance(f);
            var h = f.Purchase.H;
            var stock = new StockMovementService(h.Db, new WmsSequenceService(h.Db), owner: f.Authority);
            var plan = await Movement(h, [f.Task.StockRoot]);
            async Task Denied(string reason)
            {
                var before = await Totals(h);
                var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                    stock.CheckPurchaseMoveAsync(plan.Source, plan.Intent, f.Author, default));
                Assert.Equal(reason, error.Message);
                Assert.Equal(before, await Totals(h));
            }
            await Denied("STOCK_MOVE_QUALITY_USE_REQUIRED");
            await Decide(f, await Approve(f, await Freeze(f, split:
                [new("0", "90", "ACCEPTED"), new("90", "100", "REJECTED")])));
            await Denied("STOCK_MOVE_QUALITY_USE_REQUIRED");
            var task = f.Task.Id;
            var decision = (await f.Author.DispositionAsync(task, default)).LastDecision!;
            var consumer = Consumer(f);
            await consumer.IngestAsync(task, decision.StockKey, default);
            Assert.Equal("APPLIED", (await consumer.ResumeAsync(task, decision.StockKey, default)).State);
            await Denied("STOCK_MOVE_QUALITY_USE_REQUIRED");
            await CorrectLeaf(f, "40", "100");
            await Denied("NOT_FOUND_OR_NOT_VISIBLE");
            var options = await f.Author.ReassessmentOptionsAsync(task, default);
            var frozen = await FreezeList(f, options);
            Assert.Equal("APPROVED", (await f.Reviewer.ApproveReassessmentAsync(Guid.NewGuid(), task, frozen.Etag,
                Approval(options, frozen), default)).State);
            await Denied("NOT_FOUND_OR_NOT_VISIBLE");
        }

        [TenantManagementPostgresTheory]
        [InlineData("VOID")]
        [InlineData("POLICY")]
        [InlineData("PERMISSION")]
        public async Task WP1060B_writer_wins_while_batch_waits(string change)
        {
            await using var f = await MovePurchases("NONE", sameOrder: true);
            var h = f.H;
            var db = h.Db;
            var receipt = f.Receipts.Last();
            var plan = await Movement(h, f.Roots);
            var database = db.Database.GetDbConnection().Database;
            await using var other = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = h.Tenant });
            await using var observer = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = h.Tenant });
            await observer.Database.OpenConnectionAsync();
            await db.Database.OpenConnectionAsync();
            var pid = ((NpgsqlConnection)db.Database.GetDbConnection()).ProcessID;
            var (stock, iqc, _) = Participants(f, h with { Db = other });
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            var ct = timeout.Token;
            f.Commit.Enabled = true;
            var writer = Change();
            Task waiting;
            try
            {
                if (await Task.WhenAny(writer, f.Commit.Staged.Task) == writer) await writer;
                await f.Commit.Staged.Task.WaitAsync(ct);
                waiting = stock.CheckPurchaseMoveAsync(plan.Source, plan.Intent, iqc, ct);
                var wait = await WaitForFence((NpgsqlConnection)observer.Database.GetDbConnection(), pid,
                    "%cp6_authentication_v1.acquire()%", null, waiting);
                output.WriteLine($"{change} 已暂存，移库连接 {wait.Backend} 等待写者 {pid}");
            }
            finally { f.Commit.Release.TrySetResult(); }
            await writer;
            var before = await Totals(h);
            var denial = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => waiting);
            if (change == "POLICY") Assert.Contains(denial.Status, new[] { 409, 422, 404 });
            else Assert.Equal((404, "NOT_FOUND_OR_NOT_VISIBLE"), (denial.Status, denial.Message));
            Assert.Equal(before, await Totals(h));

            async Task Change()
            {
                if (change == "VOID")
                {
                    var correction = GrTestRef("SIMULATED_STOCK_VOID_OWNER", Guid.NewGuid().ToString("D"));
                    f.Purchase.Professional.Correction = new(h.Tenant, ScopeEnvironment, "REAL", null!, receipt.Id, 1,
                        receipt.StockOperation!.Value, correction, [new(receipt.Parts.Single().Id, [new("0", "30")], [new("30", "60")])]);
                    await f.Purchase.Gr.ApplyVoidAsync(Guid.NewGuid(), receipt.Id, receipt.ScopeTag, new(correction), ct);
                }
                else if (change == "POLICY")
                    await PolicyStep(IqcPolicyOwner(h, f.Professional, f.Purchase.Gr, f.Family), f.Policy, "WITHDRAW");
                else
                {
                    await using var tx = await db.Database.BeginTransactionAsync(ct);
                    await AuthenticationCompletionGateV1.AcquireAsync(db, ct);
                    await db.Database.ExecuteSqlInterpolatedAsync($"""
                        UPDATE cp6_po_v1.site_access SET valid_until=clock_timestamp()-interval '1 minute'
                        WHERE tenant_id={h.Tenant} AND subject={h.User} AND site={f.Purchase.Professional.AdditionalArrival!.Site}
                        """, ct);
                    await tx.CommitAsync(ct);
                }
            }
        }

        [CurrentPermissionPostgresFact]
        public async Task WP1060B_ordinary_member_enters_before_iam_and_completes_without_source_writes()
        {
            await using var f = await MovePurchases("NONE", sameOrder: true);
            var h = f.H;
            var db = h.Db;
            var plan = await Movement(h, f.Roots);
            var (stock, iqc, _) = Participants(f, h);
            var before = await Totals(h);
            var (business, masters) = OperationsOwnerV1.GraphTableNames(db, OperationsOwnerV1.Stock, true);
            var suffix = Guid.NewGuid().ToString("N");
            var role = "move_role_" + suffix;
            var member = "move_member_" + suffix;
            await db.Database.OpenConnectionAsync();
            var connection = (NpgsqlConnection)db.Database.GetDbConnection();
            await using var setup = new NpgsqlCommand($"""
                CREATE ROLE {role} NOLOGIN;
                CREATE ROLE {member} NOLOGIN;
                GRANT {role} TO {member};
                DO $setup$
                DECLARE s text;
                BEGIN
                  FOR s IN SELECT nspname FROM pg_namespace WHERE nspname LIKE 'cp6_%' OR nspname='public' LOOP
                    EXECUTE format('GRANT USAGE ON SCHEMA %I TO {role}',s);
                    EXECUTE format('GRANT SELECT ON ALL TABLES IN SCHEMA %I TO {role}',s);
                    EXECUTE format('GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA %I TO {role}',s);
                  END LOOP;
                END $setup$;
                GRANT UPDATE ON {string.Join(",", business.Concat(masters).Distinct())},
                   cp6_platform_admin_guard_v1.root,cp6_scope_authorization_v1.fences TO {role};
                GRANT INSERT ON {string.Join(",", StockProfileRegistryV1.PostingTables)} TO {role};
                SET ROLE {member};
                """, connection);
            await setup.ExecuteNonQueryAsync();
            try
            {
                Assert.True(await db.Database.SqlQueryRaw<bool>("""
                    SELECT NOT rolsuper AND NOT rolbypassrls AND NOT rolcreaterole AND
                      NOT has_table_privilege('cp6_inbound_receipt_v1.source_roots','INSERT') AS "Value"
                    FROM pg_roles WHERE rolname=current_user
                    """).SingleAsync());
                await stock.CheckPurchaseMoveAsync(plan.Source, plan.Intent, iqc, default);
                Assert.Equal(member, await db.Database.SqlQueryRaw<string>("SELECT current_user::text AS \"Value\"").SingleAsync());
            }
            finally { await db.Database.ExecuteSqlRawAsync("RESET ROLE"); }
            Assert.Equal(before, await Totals(h));
        }

    }
}
