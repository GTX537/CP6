using System.Data.Common;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    public sealed partial class PurchaseReceiptAdmissionPostgreSqlTests
    {
        private static decimal Measure(GrAllocationManifestV1 manifest) => manifest.Slices.Sum(s =>
            InboundReceiptContractV1.Quantity(s.Range.To) - InboundReceiptContractV1.Quantity(s.Range.From));

        private static async Task EnableCommercial(DecisionFixture f)
        {
            foreach (var action in new[] { "inspection.read", "acceptance.apply", "ingest.quality" })
                await EngineeringAction(f.Purchase.H, "pur-gr", action);
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0707_R1Z_only_the_reinspected_leaf_needs_a_current_commercial_window()
        {
            var record = new AcceptanceGap.RecordProbe();
            var clock = new CommercialWindow();
            var until = DateTimeOffset.UtcNow.AddHours(1);
            var leaves = await SubmitMeasuredBatch(await server.CreateIsolatedDatabaseAsync(), "100", true,
                (h, owner) => new StockIqcResultSourceV1(h.Db, owner, ScopeFence(h)), null, [record, clock], "40",
                commercialUntil: b => InboundReceiptContractV1.Quantity(b.Mapping.LocalExtent) == 60
                    ? until : b.Commercial.ValidTo);
            await using var c = leaves.Single(f => f.Task.BaseSlots.Length == 40);
            var d = leaves.Single(f => f.Task.BaseSlots.Length == 60);
            await EnableCommercial(c);
            var gr = Acceptance(c);
            var id = c.Task.Receipt;
            await Decide(c, await Approve(c, await Freeze(c)));
            await Decide(d, await Approve(d, await Freeze(d, split:
                [new("0","59","ACCEPTED"),new("59","60","REJECTED")])));
            var original = await GrNotice(c);
            await gr.IngestAsync(original, default);
            await gr.IngestAsync(await GrNotice(d), default);
            await ApplyLeafVoid(d, 1, [new("0","20"),new("30","60")], [new("20","30")]);
            var next = await SignStockCycle(d,
                [new("0","20","ACCEPTED"),new("30","59","ACCEPTED"),new("59","60","REJECTED")]);
            await gr.IngestAsync(await GrNotice(next), default);
            var ready = await gr.ReadAsync(id, default);
            var key = Guid.NewGuid();
            Task<GrAcceptanceResultV1> Apply() => gr.ApplyAsync(id, key, ready.Tag, new(ready.Heads), default);

            // 先让 D 在命令登记后过期，技术政策仍在十二小时有效期内。
            record.Next = () => clock.TwoHoursLater = true;
            Assert.Equal("IQC_CYCLE_EXPIRED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(Apply)).Message);
            clock.TwoHoursLater = false;
            Assert.Equal(0, await AcceptanceCommands(c));
            Assert.Null((await gr.SupplyAsync(id, default)).Fact);
            await Apply();
            var fact = (await gr.SupplyAsync(id, default)).Fact!;
            var unchanged = fact.Lines.Single(l => l.PartId == c.Task.Part);
            Assert.Equal((original.OriginalId, "39.00000000"), (unchanged.Source!.OriginalId, unchanged.Accepted));
            Assert.Equal("49.00000000", fact.Lines.Single(l => l.PartId == d.Task.Part).Accepted);
            Assert.Equal("88.000000", (await gr.ReadAsync(id, default)).PoAccepted);
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0707_R1Z2_recorded_leaf_may_expire_but_a_new_adoption_may_not()
        {
            var clock = new CommercialWindow();
            var until = DateTimeOffset.UtcNow.AddHours(1);
            var leaves = await SubmitMeasuredBatch(await server.CreateIsolatedDatabaseAsync(), "100", true,
                (h, owner) => new StockIqcResultSourceV1(h.Db, owner, ScopeFence(h)), null, [clock], "40",
                policyMinimum: "30", commercialUntil: b => InboundReceiptContractV1.Quantity(b.Mapping.LocalExtent) == 40
                    ? until : b.Population.Population.Binding.Scope.Until);
            await using var c = leaves.Single(f => f.Task.BaseSlots.Length == 40);
            var d = leaves.Single(f => f.Task.BaseSlots.Length == 60);
            await EnableCommercial(c);
            var gr = Acceptance(c);
            var id = c.Task.Receipt;
            await Decide(c, await Approve(c, await Freeze(c)));
            await Decide(d, await Approve(d, await Freeze(d, split:
                [new("0","59","ACCEPTED"),new("59","60","REJECTED")])));
            await gr.IngestAsync(await GrNotice(c), default);
            await gr.IngestAsync(await GrNotice(d), default);
            await ApplyLeafVoid(c, 1, [new("0","20"),new("30","40")], [new("20","30")]);
            var nextC = await SignStockCycle(c,
                [new("0","20","ACCEPTED"),new("30","39","ACCEPTED"),new("39","40","REJECTED")]);
            await gr.IngestAsync(await GrNotice(nextC), default);
            var ready = await gr.ReadAsync(id, default);
            Task<GrAcceptanceResultV1> Apply() =>
                gr.ApplyAsync(id, Guid.NewGuid(), ready.Tag, new(ready.Heads), default);

            // C 的重检结论还没入账就到期，不能首次采用。
            clock.TwoHoursLater = true;
            Assert.Equal("IQC_CYCLE_EXPIRED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(Apply)).Message);
            Assert.Equal(0, await AcceptanceCommands(c));
            Assert.Null((await gr.SupplyAsync(id, default)).Fact);
            clock.TwoHoursLater = false;
            await Apply();
            var recorded = (await gr.SupplyAsync(id, default)).Fact!.Lines.Single(l => l.PartId == c.Task.Part);
            Assert.Equal((nextC.Task.Id, "29.00000000"), (recorded.Source!.TaskId, recorded.Accepted));

            // C 入账后到期。D 在自己的有效期内更正、重检并由续办入口采用，C 沿用已入账的结论。
            clock.TwoHoursLater = true;
            await ApplyLeafVoid(d, 2, [new("0","20"),new("30","60")], [new("20","30")]);
            var nextD = await SignStockCycle(d,
                [new("0","20","ACCEPTED"),new("30","59","ACCEPTED"),new("59","60","REJECTED")]);
            await gr.IngestAsync(await GrNotice(nextD), default);
            var final = await gr.ResumeAsync(id, default);
            Assert.Equal(("APPLIED", "78.00000000", "78.000000"), (final.Commercial, final.Accepted, final.PoAccepted));
            var fact = (await gr.SupplyAsync(id, default)).Fact!;
            var kept = fact.Lines.Single(l => l.PartId == c.Task.Part);
            Assert.Equal((recorded.Source, recorded.Accepted), (kept.Source, kept.Accepted));
            Assert.Equal((2L, "49.00000000"), (fact.Revision, fact.Lines.Single(l => l.PartId == d.Task.Part).Accepted));
            Assert.Equal(80m, Measure(await gr.ManifestAsync(id, "RECEIPT", 3, default)));
            Assert.Equal(78m, Measure(await gr.ManifestAsync(id, "ACCEPTANCE", 2, default)));
            Assert.Equal(2, await AcceptanceCommands(c));
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0707_R1Z_boxes_and_base_units_agree_before_and_after_void()
        {
            await using var f = Assert.Single(await SubmitMeasuredBatch(await server.CreateIsolatedDatabaseAsync(), "10", true,
                (h, owner) => new StockIqcResultSourceV1(h.Db, owner, ScopeFence(h)), 9, [],
                currentMove: true, policyMinimum: "8", unitsPerBox: 10));
            await EnableCommercial(f);
            var gr = Acceptance(f);
            var id = f.Task.Receipt;
            await Decide(f, await Approve(f, await Freeze(f, split:
                [new("0","9","ACCEPTED"),new("9","10","REJECTED")])));
            await gr.IngestAsync(await GrNotice(f), default);
            var receipt = await f.Purchase.Gr.ReadReceiptAsync(id, default);
            var amount = Assert.Single(receipt.Amounts);
            Assert.Equal("BOX", f.Task.Unit.Id);
            Assert.NotEqual(f.Task.Unit, amount.CoordinateUnit);
            Assert.Equal(100m, InboundReceiptContractV1.Quantity(amount.OriginalPhysicalQuantity!));
            var first = await gr.ReadAsync(id, default);
            await gr.ApplyAsync(id, Guid.NewGuid(), first.Tag, new(first.Heads), default);
            var before = await gr.ReadAsync(id, default);
            Assert.Equal(("90.00000000", "9.000000"), (before.Accepted, before.PoAccepted));
            Assert.Equal(100m, Measure(await gr.ManifestAsync(id, "RECEIPT", 1, default)));
            Assert.Equal(90m, Measure(await gr.ManifestAsync(id, "ACCEPTANCE", 1, default)));

            await ApplyLeafVoid(f, 1, [new("0","20"),new("40","100")], [new("20","40")]);
            var next = await SignStockCycle(f,
                [new("0","2","ACCEPTED"),new("4","9","ACCEPTED"),new("9","10","REJECTED")]);
            await gr.IngestAsync(await GrNotice(next), default);
            var after = await gr.ResumeAsync(id, default);
            Assert.Equal(("70.00000000", "7.000000"), (after.Accepted, after.PoAccepted));
            var line = Assert.Single(after.Lines);
            Assert.Equal((amount.CoordinateUnit.Id, "80.00000000", "10.00000000"), (line.Unit, line.Effective, line.Rejected));
            var received = await gr.ManifestAsync(id, "RECEIPT", 2, default);
            var accepted = await gr.ManifestAsync(id, "ACCEPTANCE", 2, default);
            Assert.Equal(80m, Measure(received));
            Assert.Equal(70m, Measure(accepted));
            Assert.All(received.Slices.Concat(accepted.Slices), s => Assert.Equal(amount.CoordinateUnit, s.Unit));
            Assert.Equal(["0.00000000", "40.00000000"], accepted.Slices.Select(s => s.Range.From).ToArray());
            var fact = await gr.FactAsync(id, 2, default);
            var po = Assert.Single(PurchaseOrderAcceptanceV1.Project(fact).Lines);
            Assert.Equal("BOX", po.Unit);
            Assert.Equal([new FulfilmentRangeV1("0.000000","2.000000"), new("4.000000","9.000000")], po.AcceptedRanges);
            Assert.Equal(90m, Measure(await gr.ManifestAsync(id, "ACCEPTANCE", 1, default)));

            // 再作废半箱时无法得到整箱检验范围。重检被拦住，旧量只供查阅，不四舍五入。
            await ApplyLeafVoid(f, 2, [new("0","20"),new("45","100")], [new("20","45")]);
            Assert.Equal("UNIT_NOT_EXACT", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                next.Author.ReassessmentOptionsAsync(next.Task.Id, default))).Message);
            Assert.Null((await gr.SupplyAsync(id, default)).Fact);
            Assert.Equal(70m, Measure(await gr.ManifestAsync(id, "ACCEPTANCE", 2, default)));
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0707_Z1_P80_replaces_90_with_70_without_stock_use()
        {
            var batch = await SubmitMeasuredBatch(await server.CreateIsolatedDatabaseAsync(), "100", true,
                (h, owner) => new StockIqcResultSourceV1(h.Db, owner, ScopeFence(h)), 90, [], currentMove: true);
            await using var f = Assert.Single(batch);
            await EnableCommercial(f);
            await Decide(f, await Approve(f, await Freeze(f, split:
                [new("0","90","ACCEPTED"), new("90","100","REJECTED")])));
            var gr = Acceptance(f);
            var id = f.Task.Receipt;
            var old = await GrNotice(f);
            await gr.IngestAsync(old, default);
            var first = await gr.ReadAsync(id, default);
            var currentReceipt = await f.Purchase.Gr.ReadReceiptAsync(id, default);
            var originalSource = Assert.Single(await gr.SourcesAsync(id, default));
            var inspection = originalSource.Proof.InspectionSourceRef;
            bool Matches(IqcGrRefV1 reference) => GoodsReceiptReductionV1.Matches(currentReceipt, originalSource with
                { Proof = originalSource.Proof with { InspectionSourceRef = reference } });
            Assert.True(Matches(inspection with { Id = f.Task.Part.ToString("N").ToUpperInvariant() }));
            Assert.False(Matches(inspection with { Id = Guid.NewGuid().ToString("D") }));
            Assert.False(Matches(inspection with { Version = "2" }));
            Assert.False(Matches(inspection with { Owner = "WRONG_OWNER" }));
            Assert.False(Matches(inspection with { Id = "" }));
            Assert.False(Matches(inspection with { Id = null! }));
            var wire = JsonSerializer.SerializeToNode(old, InboundReceiptContractV1.WireOptions)!;
            wire["taskId"] = f.Task.Id.ToString("N").ToUpperInvariant();
            Assert.Throws<JsonException>(() => wire.Deserialize<GrQualityInputV1>(InboundReceiptContractV1.WireOptions));
            var saved = await gr.ApplyAsync(id, Guid.NewGuid(), first.Tag, new(first.Heads), default);
            Assert.Equal("90.000000", (await gr.ReadAsync(id, default)).PoAccepted);
            var before = JsonSerializer.SerializeToUtf8Bytes(await gr.FactAsync(id, 1, default));
            await ApplyLeafVoid(f, 1, [new("0","20"),new("40","100")], [new("20","40")]);
            Assert.Null((await gr.SupplyAsync(id, default)).Fact);

            var next = await SignStockCycle(f, P80);
            var notice = await GrNotice(next);
            var ack = await gr.IngestEnvelopeAsync(notice.Envelope, default);
            Assert.Equal("RECEIVED", ack.State);
            Assert.Equal(ack, await gr.IngestAsync(notice, default));
            Assert.Equal("ALIAS", (await gr.IngestAsync(notice with { MessageId = Guid.NewGuid() }, default)).State);
            var ready = await gr.ReadAsync(id, default);
            Assert.Equal("READY", ready.Commercial);
            var key = Guid.NewGuid();
            var intent = new GrApplyV1(ready.Heads);
            Task<GrAcceptanceResultV1> Apply() => gr.ApplyAsync(id, key, ready.Tag, intent, default);
            Assert.Equal(412, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                gr.ApplyAsync(id, key, first.Tag, intent, default))).Status);
            f.Evidence.RevokedAction = "REASSESS_VERIFY";
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(Apply);
            f.Evidence.RevokedAction = null;
            Assert.Null((await gr.SupplyAsync(id, default)).Fact);
            f.Commit.Aborts.Enqueue("40001");
            f.Commit.Aborts.Enqueue("40P01");
            f.Commit.Armed = true;
            Assert.Equal("GR_OUTCOME_UNKNOWN", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(Apply)).Message);
            Assert.Equal(2, f.Commit.Aborted);
            var result = await gr.QueryAsync(id, key, default);
            Assert.Equal(result, await Apply());
            Assert.Equal(result.ApplicationId, (await gr.ApplyAsync(id, Guid.NewGuid(), ready.Tag, intent, default)).ApplicationId);
            Assert.Equal(saved, await gr.QueryAsync(id, saved.RequestKey, default));
            Assert.Equal(before, JsonSerializer.SerializeToUtf8Bytes(await gr.FactAsync(id, 1, default)));
            await gr.IngestAsync(old, default);
            Assert.Equal("SUPERSEDED", (await gr.IngressAsync(old.MessageId, default)).State);
            var view = await gr.ReadAsync(id, default);
            Assert.Equal(("APPLIED", "PENDING", "70.00000000", "70.000000"), (view.Commercial, view.Stock, view.Accepted, view.PoAccepted));
            var fact = (await gr.SupplyAsync(id, default)).Fact!;
            Assert.Equal((result.ApplicationId, saved.ApplicationId, 2L), (fact.Id, fact.PreviousId!.Value, fact.Revision));
            var line = Assert.Single(fact.Lines);
            Assert.Equal((next.Task.Id, f.Task.StockRoot, "10.00000000"), (line.Source!.TaskId, line.RootId, line.Rejected));
            Assert.Equal(0, (await f.Author.DispositionAsync(next.Task.Id, default)).Uses);
            Assert.Equal(100m, Measure(await gr.ManifestAsync(id, "RECEIPT", 1, default)));
            Assert.Equal(90m, Measure(await gr.ManifestAsync(id, "ACCEPTANCE", 1, default)));
            Assert.Equal(80m, Measure(await gr.ManifestAsync(id, "RECEIPT", 2, default)));
            var manifest = await gr.ManifestAsync(id, "ACCEPTANCE", 2, default);
            Assert.Equal(70m, Measure(manifest));
            Assert.Equal(["0.00000000", "40.00000000"], manifest.Slices.Select(s => s.Range.From).ToArray());
            Assert.Equal(2, await f.Purchase.H.Db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM cp6_po_v1.acceptance_snapshots WHERE receipt_id={id}
                """).SingleAsync());
            await Decide(next, await Approve(next, await Freeze(next, "WITHDRAW",
                [new("0","20","PENDING"),new("40","100","PENDING")])));
            await gr.IngestAsync(await GrNotice(next), default);
            Assert.Equal("WITHDRAWN", (await gr.ReadAsync(id, default)).Professional);
            Assert.Null((await gr.SupplyAsync(id, default)).Fact);
            Assert.Equal(result, await gr.QueryAsync(id, key, default));
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0707_Z1_split_keeps_each_last_change_and_rolls_back_the_whole_order()
        {
            var failure = new AcceptanceGap.RecordProbe();
            var leaves = await SubmitMeasuredBatch(await server.CreateIsolatedDatabaseAsync(), "100", true,
                (h, owner) => new StockIqcResultSourceV1(h.Db, owner, ScopeFence(h)), null, [failure], "40",
                currentMove: true, policyMinimum: "30");
            await using var c = leaves.Single(f => f.Task.BaseSlots.Length == 40);
            var d = leaves.Single(f => f.Task.BaseSlots.Length == 60);
            await EnableCommercial(c);
            var gr = Acceptance(c);
            var id = c.Task.Receipt;
            await Decide(c, await Approve(c, await Freeze(c)));
            await Decide(d, await Approve(d, await Freeze(d, split:
                [new("0","59","ACCEPTED"),new("59","60","REJECTED")])));
            var originalC = await GrNotice(c);
            await gr.IngestAsync(originalC, default);
            await gr.IngestAsync(await GrNotice(d), default);
            await ApplyLeafVoid(d, 1, [new("0","20"),new("30","60")], [new("20","30")]);
            var nextD = await SignStockCycle(d,
                [new("0","20","ACCEPTED"),new("30","59","ACCEPTED"),new("59","60","REJECTED")]);
            var inputD = await GrNotice(nextD);
            Assert.Null((await gr.SupplyAsync(id, default)).Fact);
            Assert.Equal("RECEIVED", (await gr.IngestAsync(inputD, default)).State);
            var ready = await gr.ReadAsync(id, default);
            Assert.Equal("READY", ready.Commercial);
            var intent = new GrApplyV1(ready.Heads);
            var key = Guid.NewGuid();
            Task<GrAcceptanceResultV1> Apply() => gr.ApplyAsync(id, key, ready.Tag, intent, default);
            var basis = c.Purchase.Professional.IqcEvidence!;
            var last = leaves.MaxBy(l => l.Task.Part)!.Task.Part;
            c.Purchase.Professional.IqcEvidence = b => b.Part != last ? basis(b) :
                basis(b) with { Mapping = basis(b).Mapping with { PartKey = Guid.NewGuid().ToString("D") } };
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(Apply);
            c.Purchase.Professional.IqcEvidence = basis;
            Assert.Equal(0, await AcceptanceCommands(c));
            failure.Next = () => throw new IOException("隔离探针在采购快照后中断命令登记");
            await Assert.ThrowsAsync<IOException>(Apply);
            Assert.Equal(0, await AcceptanceCommands(c));
            Assert.Equal(0, await c.Purchase.H.Db.Database.SqlQuery<int>($"""
                SELECT (SELECT count(*) FROM cp6_pur_gr_v1.acceptance_applications WHERE receipt_id={id})::int +
                       (SELECT count(*) FROM cp6_po_v1.acceptance_snapshots WHERE receipt_id={id})::int +
                       (SELECT count(*) FROM cp6_pur_gr_v1.acceptance_outbox WHERE kind='ACCEPTANCE')::int AS "Value"
                """).SingleAsync());
            var first = await Apply();
            var fact = (await gr.SupplyAsync(id, default)).Fact!;
            Assert.Equal(first.ApplicationId, fact.Id);
            Assert.Equal("88.000000", (await gr.ReadAsync(id, default)).PoAccepted);
            Assert.Equal(originalC.OriginalId, fact.Lines.Single(l => l.PartId == c.Task.Part).Source!.OriginalId);
            var retainedD = fact.Lines.Single(l => l.PartId == d.Task.Part);
            Assert.Equal(("49.00000000", inputD.OriginalId), (retainedD.Accepted, retainedD.Source!.OriginalId));

            await ApplyLeafVoid(c, 2, [new("0","20"),new("30","40")], [new("20","30")]);
            Assert.Null((await gr.SupplyAsync(id, default)).Fact);
            var nextC = await SignStockCycle(c, [new("0","20","ACCEPTED"),new("30","39","ACCEPTED"),new("39","40","REJECTED")]);
            var inputC = await GrNotice(nextC);
            Assert.Null((await gr.ReadAsync(id, default)).PoAccepted);
            await gr.IngestAsync(inputC, default);
            var final = await gr.ResumeAsync(id, default);
            Assert.Equal(("3", "78.000000"), (final.ProjectedScope, final.PoAccepted));
            var current = (await gr.SupplyAsync(id, default)).Fact!;
            Assert.Equal(retainedD.Source, current.Lines.Single(l => l.PartId == d.Task.Part).Source);
            Assert.Equal(inputC.OriginalId, current.Lines.Single(l => l.PartId == c.Task.Part).Source!.OriginalId);
            Assert.Equal(80m, Measure(await gr.ManifestAsync(id, "RECEIPT", 3, default)));
            Assert.Equal(78m, Measure(await gr.ManifestAsync(id, "ACCEPTANCE", 2, default)));
            Assert.Equal(2, await AcceptanceCommands(c));

            // 只在比对函数入参上换根、错绑更正，持久原件仍由真实业务路径生成。
            var db = c.Purchase.H.Db;
            await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable);
            await CP6.Core.Services.Integration.OperationsOwnerV1.HoldReadAuthorityFenceAsync(db, default);
            await ScopeFence(c.Purchase.H).RequireStockSnapshot(default);
            var reader = await Read(c.Purchase.H, c.Authority);
            var receipt = await c.Purchase.Gr.ReadReceiptHistoryWithinOwnerAsync(reader, id, default);
            var traces = await c.Purchase.Gr.ReadCommercialScopes(reader, receipt, await new GoodsReceiptStoreV1(db).Capture(default), default);
            var trace = traces![d.Task.Part];
            bool Matches(IqcFrozenTaskV1 task) => GoodsReceiptReductionV1.Matches(receipt, retainedD.Source!, task, trace);
            Assert.True(Matches(nextD.Task));
            Assert.False(Matches(nextD.Task with { StockRoot = c.Task.StockRoot }));
            Assert.False(Matches(nextD.Task with { ScopeTag = receipt.ScopeTag }));
            Assert.False(Matches(nextD.Task with { Cycle = nextD.Task.Cycle! with { Range = nextC.Task.Cycle!.Range } }));
            await tx.RollbackAsync();
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0707_Z1_unsigned_middle_repairs_only_issued_slots_and_rejects_rebinding()
        {
            await using var f = await CycleSource();
            await EnableCommercial(f);
            var gr = Acceptance(f);
            var id = f.Task.Receipt;
            var old = await GrNotice(f);
            var middle = await StartCycle(f, (await Activate(f, await ApprovedCycleList(f), Guid.NewGuid())).TaskId!.Value);
            await SubmitCycle(middle);
            await ApplyLeafVoid(f, 2, [new("0","20"),new("40","50"),new("55","100")], [new("20","40"),new("50","55")]);
            var next = await SignStockCycle(middle, Stock75);
            var notice = await GrNotice(next);
            Assert.Equal(2, (await IssuedForStock(next)).Sequence);
            Assert.Equal("GAP", (await gr.IngestAsync(notice, default)).State);
            Assert.Null((await gr.SupplyAsync(id, default)).Fact);
            Assert.Equal("65.000000", (await gr.ResumeAsync(id, default)).PoAccepted);
            Assert.Equal("SUPERSEDED", (await gr.IngressAsync(old.MessageId, default)).State);
            Assert.Equal("CONFLICT", (await gr.IngestAsync(notice with
                { MessageId = Guid.NewGuid(), Envelope = old.Envelope }, default)).State);
            Assert.Null((await gr.SupplyAsync(id, default)).Fact);
            Assert.Equal("65.00000000", Assert.Single((await gr.FactAsync(id, 1, default)).Lines).Accepted);
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0707_Z1_group_member_ingests_applies_recovers_and_loses_access()
        {
            await using var f = await CycleSource();
            await EnableCommercial(f);
            var next = await SignStockCycle(f, P80);
            var old = await GrNotice(f);
            var notice = await GrNotice(next);
            var gr = Acceptance(f);
            var id = f.Task.Receipt;
            var db = f.Purchase.H.Db;
            await db.Database.OpenConnectionAsync();
            var suffix = Guid.NewGuid().ToString("N")[..12];
            var group = "gr_cycle_group_" + suffix;
            var member = "gr_cycle_member_" + suffix;
            async Task Sql(string sql)
            {
                await using var command = new NpgsqlCommand(sql, (NpgsqlConnection)db.Database.GetDbConnection());
                await command.ExecuteNonQueryAsync();
            }
            // 仅在隔离库给组配置读依赖和表锁权限，成员不直接持有对象权限。
            await Sql($"""
                CREATE ROLE {group} NOLOGIN NOSUPERUSER NOBYPASSRLS;
                CREATE ROLE {member} NOLOGIN NOSUPERUSER NOBYPASSRLS INHERIT;
                GRANT {group} TO {member};
                DO $test$
                DECLARE s text;
                BEGIN
                    FOR s IN SELECT nspname FROM pg_namespace WHERE nspname LIKE 'cp6_%' OR nspname='public'
                    LOOP
                        EXECUTE format('GRANT USAGE ON SCHEMA %I TO {group}',s);
                        EXECUTE format('GRANT SELECT ON ALL TABLES IN SCHEMA %I TO {group}',s);
                        EXECUTE format('GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA %I TO {group}',s);
                    END LOOP;
                END $test$;
                GRANT UPDATE ON cp6_platform_admin_guard_v1.root,cp6_scope_authorization_v1.fences,public."T_Stock" TO {group};
                GRANT INSERT ON {string.Join(",", StockProfileRegistryV1.PostingTables)} TO {group};
                GRANT INSERT ON cp6_inbound_receipt_v1.source_roots,cp6_pur_gr_v1.quality_inbox,
                    cp6_pur_gr_v1.acceptance_applications,cp6_pur_gr_v1.acceptance_commands,
                    cp6_pur_gr_v1.acceptance_outbox,cp6_po_v1.acceptance_snapshots TO {group};
                """);
            Assert.Equal(0, await db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM pg_class c CROSS JOIN LATERAL aclexplode(c.relacl) a
                WHERE c.relnamespace IN ('cp6_pur_gr_v1'::regnamespace,'cp6_wms_iqc_v1'::regnamespace,'cp6_po_v1'::regnamespace)
                    AND (a.grantee=0 OR a.grantee=to_regrole({member}))
                """).SingleAsync());
            var key = Guid.NewGuid();
            try
            {
                await Sql($"SET ROLE {member}");
                await gr.IngestAsync(old, default);
                await gr.IngestAsync(notice, default);
                var ready = await gr.ReadAsync(id, default);
                var input = new GrApplyV1(ready.Heads);
                Assert.Equal("NOT_REGISTERED", (await gr.ResolveAsync(id, key, ready.Tag, input, default)).Registration);
                var result = await gr.ApplyAsync(id, key, ready.Tag, input, default);
                Assert.Equal(result, (await gr.ResolveAsync(id, key, ready.Tag, input, default)).Result);
                Assert.Equal(result, await gr.QueryAsync(id, key, default));
                Assert.Equal("70.000000", (await gr.ReadAsync(id, default)).PoAccepted);
                Assert.Equal(70m, Measure(await gr.ManifestAsync(id, "ACCEPTANCE", 1, default)));
                Assert.Equal(result.ApplicationId, (await gr.SupplyAsync(id, default)).Fact!.Id);
            var basis = await gr.HandoffAsync(id, next.Task.Part, "2", "1", default);
            Assert.Equal(result.ApplicationId, Guid.Parse(basis.AcceptanceRef.Id));
            Assert.Equal(2, basis.ReceiptSlices.Length);
            Assert.Equal(70m, basis.AcceptedRanges.Sum(r =>
                InboundReceiptContractV1.Quantity(r.To) - InboundReceiptContractV1.Quantity(r.From)));
            Assert.False(basis.CreatesMatchOrReturnPermission);
                await Sql($"RESET ROLE; REVOKE {group} FROM {member}; SET ROLE {member}");
                Assert.False(await db.Database.SqlQuery<bool>($"""
                    SELECT has_table_privilege({member},c.oid,'SELECT,INSERT') AS "Value"
                    FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
                    WHERE n.nspname='cp6_pur_gr_v1' AND c.relname='acceptance_commands'
                    """).SingleAsync());
                var denied = await Record.ExceptionAsync(() => gr.QueryAsync(id, key, default));
                Assert.True(denied is OrderPriceCorrectionException { Status: 404 } ||
                    denied?.GetBaseException() is PostgresException { SqlState: "42501" });
            foreach (Func<Task> read in new Func<Task>[] {
                () => gr.ReadAsync(id, default), () => gr.HandoffAsync(id, next.Task.Part, "2", "1", default),
                () => gr.ApplyAsync(id, Guid.NewGuid(), ready.Tag, input, default) })
            {
                var refused = await Record.ExceptionAsync(read);
                Assert.True(refused is OrderPriceCorrectionException { Status: 404 } ||
                    refused?.GetBaseException() is PostgresException { SqlState: "42501" });
            }
            }
            finally { await Sql("RESET ROLE"); }
            Assert.Equal(1, await AcceptanceCommands(f));
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp0707_Z1_commit_order_disclosure_and_scope_recheck()
        {
            var gap = new AcceptanceGap();
            var expiry = new CommercialWindow();
            await using var f = await CycleSource(null, gap, gap.Record, expiry);
            await EnableCommercial(f);
            var next = await SignStockCycle(f, P80);
            var gr = Acceptance(f);
            var id = f.Task.Receipt;
            await gr.IngestAsync(await GrNotice(f), default);
            var notice = await GrNotice(next);
            await gr.IngestAsync(notice, default);
            var ready = await gr.ReadAsync(id, default);
            var key = Guid.NewGuid();
            var input = new GrApplyV1(ready.Heads);
            Task<GrAcceptanceResultV1> Apply() => gr.ApplyAsync(id, key, ready.Tag, input, default);
            var wrong = ready.Tag.Replace(id.ToString("D"), Guid.NewGuid().ToString("D"));
            Assert.Equal(412, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                gr.ApplyAsync(id, key, wrong, input, default))).Status);
            gap.Record.Next = () => f.Evidence.RevokedAction = "FINAL_CURRENT";
            await Assert.ThrowsAsync<OrderPriceCorrectionException>(Apply);
            Assert.Null(gap.Record.Next);
            f.Evidence.RevokedAction = null;
            gap.Record.Next = () => expiry.Expired = true;
            Assert.Equal("IQC_CYCLE_EXPIRED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(Apply)).Message);
            expiry.Expired = false;
            Assert.Equal(0, await AcceptanceCommands(f));
            Assert.Equal("NOT_REGISTERED", (await gr.ResolveAsync(id, key, ready.Tag, input, default)).Registration);
            await using var peerDb = PeerContext(f);
            var peer = AcceptancePeer(f, peerDb).Owner;
            GrAcceptanceResultV1 committed = null!;
            gap.BeforeWrite = async () => committed = await peer.ApplyAsync(id, key, ready.Tag, input, default);
            Assert.Equal(await Apply(), committed);
            Assert.Equal(1, await AcceptanceCommands(f));

            var missing = await Hidden(() => gr.QueryAsync(id, Guid.NewGuid(), default));
            Assert.Equal(missing, await Hidden(() => gr.FactAsync(id, 99, default)));
            Assert.Equal(missing, await Hidden(() => gr.ScopeAsync(id, 99, default)));
            await TaskScope(f, 4);
            Assert.Equal(missing, await Hidden(() => gr.QueryAsync(id, key, default)));
            Assert.Equal(missing, await Hidden(() => gr.ResolveAsync(id, key, ready.Tag, input, default)));
            Assert.Equal(missing, await Hidden(() => gr.FactAsync(id, 1, default)));
            Assert.Equal(missing, await Hidden(() => gr.ScopeAsync(id, 2, default)));
            await TaskScope(f, 5);
            var peerGap = new AcceptanceGap();
            await using var staleDb = PeerContext(f, peerGap);
            var stale = AcceptancePeer(f, staleDb).Owner;
            peerGap.BeforeWrite = () => ApplyLeafVoid(f, 2, [new("0","20"),new("40","50"),new("55","100")],
                [new("20","40"),new("50","55")]);
            Assert.Equal(412, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() =>
                stale.ApplyAsync(id, Guid.NewGuid(), ready.Tag, input, default))).Status);
            Assert.Null((await gr.SupplyAsync(id, default)).Fact);
            Assert.Equal(committed, await gr.QueryAsync(id, key, default));
            Assert.Equal(1, await AcceptanceCommands(f));

            static async Task<byte[]> Hidden(Func<Task> read)
            {
                var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(read);
                Assert.Equal(404, error.Status);
                return JsonSerializer.SerializeToUtf8Bytes(new { error.Status, error.Message });
            }
        }

        private sealed class CommercialWindow : DbCommandInterceptor
        {
            internal bool Expired;
            internal bool TwoHoursLater;
            public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
                CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
            {
                if ((Expired || TwoHoursLater) && command.CommandText.Contains("SELECT pg_catalog.clock_timestamp() AS \"Value\"", StringComparison.Ordinal))
                    command.CommandText = command.CommandText.Replace("pg_catalog.clock_timestamp()",
                        TwoHoursLater ? "(pg_catalog.clock_timestamp() + interval '2 hours')" :
                            "(pg_catalog.clock_timestamp() + interval '2 days')", StringComparison.Ordinal);
                return ValueTask.FromResult(result);
            }
        }
    }
}
