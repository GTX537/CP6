using System.Data.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Formal = CP6.Core.Services.Wms.RmaFormalStoreV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    public sealed partial class PurchaseReceiptAdmissionPostgreSqlTests
    {
        private sealed record QualityMove(MoveFixture Fixture, DecisionFixture Leaf, IqcDecisionV1 Decision,
            StockPostingLineAuthorityV1 Line)
        {
            internal Guid Root => Leaf.Task.StockRoot;
            internal MoveRow Row(StockPostingPlaceAuthorityV1 to, string from, string end,
                StockPostingPlaceAuthorityV1? place = null) =>
                new(Line, place ?? Line.Places.Single(), to, [new(Root, from, end)]);

            internal async Task<ManagedCase> Prepare(params MoveRow[] rows) =>
                await PrepareMoveAsync(Fixture, await MovePlanAsync(Fixture, rows), inspection: Leaf.Author);
        }

        private Task<QualityMove[]> QualityMoves(bool two, params IInterceptor[] probes) =>
            PrepareQualityMoves(two, false, probes);

        private async Task<QualityMove[]> PrepareQualityMoves(bool two, bool waivable, IInterceptor[] probes,
            bool receivedOnly = false, bool expiredCommercial = false, string? database = null)
        {
            var leaves = await SubmitMeasuredBatch(database ?? await server.CreateIsolatedDatabaseAsync(), two ? "100" : "40", true,
                (h, owner) => new StockIqcResultSourceV1(h.Db, owner, ScopeFence(h)), null, probes, two ? "40" : null,
                waivable, currentMove: !expiredCommercial);
            var first = leaves[0];
            await GrantAcceptance(first);
            var receipt = await first.Purchase.Gr.ReadReceiptAsync(first.Task.Receipt, default);
            var fixture = new MoveFixture(first.Purchase, first.Professional, first.Family, null!, [receipt], new(), new());
            var result = new List<QualityMove>();
            foreach (var leaf in leaves.OrderBy(l => l.Task.BaseSlots.Length))
            {
                var split = leaf.Task.BaseSlots.Length == 40 ? Split : [new("0","59","ACCEPTED"),new("59","60","REJECTED")];
                await Decide(leaf, await Approve(leaf, await Freeze(leaf, split: split)));
                var decision = (await leaf.Author.DispositionAsync(leaf.Task.Id, default)).LastDecision!;
                var app = Consumer(leaf);
                await app.IngestAsync(leaf.Task.Id, decision.StockKey, default);
                if (!receivedOnly)
                    Assert.Equal("APPLIED", (await app.ResumeAsync(leaf.Task.Id, decision.StockKey, default)).State);
                var line = await BirthAsync(fixture, leaf.Task.StockRoot);
                result.Add(new(fixture, leaf, decision, line with
                {
                    QualityState = "RELEASED", QualityDecision = IqcQualityNoticeV1.Wire(decision.Reference)
                }));
            }
            return [.. result];
        }

        private static async Task<IqcEffectUseV1> AssertMoveUse(QualityMove move, ManagedCase c,
            ReturnStockResponseV1 response, params ReturnStockSpanV1[] spans)
        {
            var db = c.H.Db;
            var store = new IqcDispositionStoreV1(db, ScopeEnvironment);
            var key = $"{move.Decision.StockKey:D}/{c.Plan.Intent.Id:D}";
            var use = Assert.Single(await store.Uses(move.Leaf.Task.Id, default), u => u.Effect.OwnerIntentKey == key);
            Assert.Equal("ORDINARY_STOCK_USE", use.Effect.Kind);
            Assert.Equal("MOVE_OUT", use.Effect.StockAction);
            Assert.Equal(move.Decision.Reference, use.Decision);
            Assert.Equal(StockIqcUseV1.Local(spans), use.Local);
            var original = Assert.Single(use.Originals);
            Assert.Equal(("WMS-STOCK-01/IQC", response.OperationId, "1", Formal.Digest(response)),
                (original.Owner, original.Id, original.Version, original.Digest));
            var row = (await new QualityCurrentStoreV1(db, ScopeEnvironment, "REAL").Use(use.Effect, default))!;
            var fact = QualityPolicyStoreV1.Decode<QualityUseFactV1>(row.Body, row.Digest);
            Assert.Equal(response.Result!.SemanticDigest, fact.BusinessDigest);
            Assert.Equal(use.GuardDigest, fact.GuardDigest);
            Assert.Equal(use.UseKey, fact.Guard.UseKey);
            Assert.Equal(use.Originals, fact.Result.OriginalResults);
            Assert.Equal(use.Local, fact.Result.LocalRanges);
            Assert.Equal(QualityEffectCoordinatesV1.Image(move.Leaf.Task.Context.Mapping, use.Local, n => n, true),
                fact.Result.CanonicalRanges);
            return use;
        }

        private sealed class LateMoveClock : DbCommandInterceptor
        {
            internal bool Final;
            internal bool Observed;

            public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
                CommandEventData data, InterceptionResult<DbDataReader> result, CancellationToken ct = default)
            {
                // 前面各切点均在有效期内。模拟最终授权等待跨过 12 小时的质量政策，移动证明仍有效。
                const string clock = "SELECT pg_catalog.clock_timestamp() AS \"Value\"";
                if (Final && command.CommandText.Contains(clock))
                {
                    Observed = true;
                    command.CommandText = command.CommandText.Replace(clock,
                        "SELECT pg_catalog.clock_timestamp() + interval '18 hours' AS \"Value\"");
                }
                return ValueTask.FromResult(result);
            }
        }

        [CurrentPermissionPostgresFact]
        public async Task WP1061_LastAuthorizationWaitMustNotOutliveInspection()
        {
            var clock = new LateMoveClock();
            var m = Assert.Single(await QualityMoves(false, clock));
            await using var fixture = m.Fixture;
            var row = m.Row(await TargetAsync(fixture, "IQC-T"), "3", "6");
            var c = await m.Prepare(row);
            var store = new IqcDispositionStoreV1(c.H.Db, ScopeEnvironment);
            var count = (await store.Uses(m.Leaf.Task.Id, default)).Length;
            c.Source.Release.Before = (_, phase) =>
            {
                if (phase == StockMovePhaseV1.Final) clock.Final = true;
                return Task.CompletedTask;
            };
            Assert.Equal("STOCK_MOVE_QUALITY_UNPROVEN", (await NoChangeAsync(c)).Message);
            Assert.True(clock.Observed);
            Assert.Equal(count, (await store.Uses(m.Leaf.Task.Id, default)).Length);
            c.Source.Release.Before = null;
            clock.Final = false;
            await AssertMoveUse(m, c, await c.Post(), row.Spans);
        }

        private sealed class OwnApplicationProbe : DbTransactionInterceptor
        {
            internal Guid? Message;
            internal bool Checked;

            public override async ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction,
                TransactionEventData data, InterceptionResult result, CancellationToken ct = default)
            {
                if (Message is not { } key) return result;
                var db = (CP6.Core.EFDbContext.CP6Context)data.Context!;
                var store = new StockIqcStoreV1(db, ScopeEnvironment);
                var notice = await store.Received(key, ct);
                if (notice == null || await store.Result(notice, null, ct) == null) return result;
                var tx = db.Database.CurrentTransaction!;
                await tx.CreateSavepointAsync("staged_application", ct);
                await Reject();
                await tx.ReleaseSavepointAsync("staged_application", ct);
                await Reject();
                Message = null;
                Checked = true;
                return result;

                async Task Reject() =>
                    Assert.Null(await store.Result(notice, await StockCommittedCutV1.Capture(db, ct), ct));
            }
        }

        [CurrentPermissionPostgresFact]
        public async Task WP1061_ReceivedOnlyOwnApplicationLocksAndEngineeringControl()
        {
            var probe = new OwnApplicationProbe();
            var trace = new MoveLocks();
            var m = Assert.Single(await PrepareQualityMoves(false, false, [probe, trace], true));
            await using var fixture = m.Fixture;
            var f = m.Leaf;
            var h = fixture.H;
            var db = h.Db;
            var target = await TargetAsync(fixture, "IQC-P");
            var row = m.Row(target, "1", "4");
            var pending = await m.Prepare(row);
            Assert.Equal("QAP_EFFECT_NOT_AUTHORIZED", (await NoChangeAsync(pending)).Message);
            probe.Message = m.Decision.StockKey;
            Assert.Equal("APPLIED", (await Consumer(f).ResumeAsync(f.Task.Id, m.Decision.StockKey, default)).State);
            Assert.True(probe.Checked);
            await using (var tx = await db.Database.BeginTransactionAsync())
            {
                var first = new IqcInspectionStoreV1(db, ScopeEnvironment);
                var second = new IqcInspectionStoreV1(db, ScopeEnvironment);
                trace.Active = true;
                await tx.CreateSavepointAsync("before_task");
                await first.HoldTask(f.Task.Part, default);
                await second.HoldTask(f.Task.Part, default);
                Assert.Single(trace.Addresses("Task"));
                await tx.RollbackToSavepointAsync("before_task");
                await second.HoldTask(f.Task.Part, default);
                await first.HoldTask(f.Task.Part, default);
                Assert.Equal(2, trace.Addresses("Task").Length);
                trace.Active = false;
                await tx.RollbackAsync();
            }
            var c = await m.Prepare(row);
            c.Source.Release.Before = (_, phase) =>
            {
                if (phase == StockMovePhaseV1.Recheck) f.Evidence.ChangedDecisionAuthority = true;
                return Task.CompletedTask;
            };
            Assert.Equal("IQC_PROFESSIONAL_EVIDENCE_CHANGED", (await NoChangeAsync(c)).Message);
            f.Evidence.ChangedDecisionAuthority = false;
            c.Source.Release.Before = null;
            trace.Log.Clear();
            trace.Active = true;
            var success = await c.Post();
            trace.Active = false;
            Assert.Single(trace.Addresses("Task"));
            Assert.Single(trace.Addresses("Family"));
            var used = await AssertMoveUse(m, c, success, row.Spans);
            var later = await m.Prepare(m.Row(target, "5", "7"));
            await using var peer = PeerContext(f);
            var basis = f.Policy.Plan.Bindings.Single().TechnicalNa!;
            await PublishedQualitySource(h with { Db = peer }, "MASTER", "QAP-REQ-TECHNICAL-NA-1",
                f.Policy.Terms, basis.Id, 2, false, "REAL");
            await NoChangeAsync(later);
            Assert.Equal(success.OperationId, (await c.Recover(c.Plan.Intent.Id)).OperationId);
            Assert.Equal(used.UseKey, (await AssertMoveUse(m, c, success, row.Spans)).UseKey);
        }

        [CurrentPermissionPostgresFact]
        public async Task WP1061_SecondRootAndResultFailuresRollBackEverything()
        {
            var fault = new MoveUseFailure();
            var moves = await QualityMoves(true, fault);
            var a = moves[0];
            var b = moves[1];
            await using var fixture = a.Fixture;
            var target = await TargetAsync(fixture, "IQC-F");
            var first = a.Row(target, "0", "2");
            var second = b.Row(target, "3", "6");
            var wrong = b.Row(target, "58", "60");
            var f = a.Leaf;
            var h = fixture.H;
            var db = h.Db;
            var unregistered = IqcPolicyOwner(h, f.Professional, f.Purchase.Gr, f.Family,
                new IqcQualityResultReaderV1(db, f.Authority, [f.Evidence]));
            var withoutStock = new IqcInspectionOwnerV1(db, f.Authority, ScopeFence(h), f.Purchase.Gr,
                f.Purchase.Inbound, unregistered, f.Evidence);
            var missing = await PrepareMoveAsync(fixture, await MovePlanAsync(fixture, [first, second]), inspection: withoutStock);
            Assert.Equal("OWNER_PROTOCOL_NOT_READY", (await NoChangeAsync(missing)).Message);
            var indexes = new IqcDispositionStoreV1(fixture.H.Db, ScopeEnvironment);
            async Task<int> Count() => (await indexes.Uses(a.Leaf.Task.Id, default)).Length +
                (await indexes.Uses(b.Leaf.Task.Id, default)).Length;
            var before = await Count();
            await NoChangeAsync(await a.Prepare(first, wrong));
            var reference = second.Birth.QualityDecision;
            foreach (var invalid in new[] { first.Birth.QualityDecision, reference with { Owner = "OTHER" },
                reference with { Id = "" }, reference with { Version = null! }, reference with { Digest = "" },
                reference with { Version = "2" }, reference with { Digest = new string('0', 64) } })
                await NoChangeAsync(await a.Prepare(first, second with { Birth = second.Birth with { QualityDecision = invalid } }));
            var c = await a.Prepare(first, second);
            foreach (var mode in new[] { "MISSING_LEG", "OTHER_SPAN", "WRONG_COMMAND", "EMPTY_RESULT", "SECOND_INDEX" })
            {
                fault.Mode = mode;
                var snapshot = await FootprintAsync(c.H);
                var error = await Record.ExceptionAsync(() => c.Post());
                Assert.NotNull(error);
                Assert.True(fault.Hit);
                if (mode == "SECOND_INDEX") Assert.Equal("第二份检验索引失败", error.GetBaseException().Message);
                else Assert.IsType<OrderPriceCorrectionException>(error);
                Assert.Equal(snapshot, await FootprintAsync(c.H));
                Assert.Equal(before, await Count());
            }
            var upper = second with { Birth = second.Birth with
                { QualityDecision = reference with { Id = reference.Id.ToUpperInvariant() } } };
            var accepted = await a.Prepare(first, upper);
            await accepted.Post();
            Assert.Equal(before + 2, await Count());
        }

        private sealed class MoveUseFailure : DbCommandInterceptor
        {
            internal string? Mode;
            internal bool Hit => Mode == null;
            private int writes;

            public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
                CommandEventData data, InterceptionResult<int> result, CancellationToken ct = default)
            {
                if (Mode == "SECOND_INDEX" && command.CommandText.Contains("INSERT INTO cp6_wms_iqc_v1.effect_uses") &&
                    ++writes == 2)
                {
                    Mode = null;
                    throw new InvalidOperationException("第二份检验索引失败");
                }
                if (Mode is "WRONG_COMMAND" or "EMPTY_RESULT" &&
                    command.CommandText.Contains("INSERT INTO cp6_stock_posting_v1.results("))
                {
                    if (Mode == "WRONG_COMMAND") command.Parameters[4].Value = Guid.NewGuid();
                    else result = InterceptionResult<int>.SuppressWithResult(0);
                    Mode = null;
                }
                if (Mode is "MISSING_LEG" or "OTHER_SPAN" &&
                    command.CommandText.Contains("INSERT INTO cp6_stock_posting_v1.root_legs") &&
                    Convert.ToInt32(command.Parameters[4].Value) == 1)
                {
                    if (Mode == "MISSING_LEG") result = InterceptionResult<int>.SuppressWithResult(0);
                    else
                    {
                        command.Parameters[6].Value = (decimal)command.Parameters[6].Value! + 1m;
                        command.Parameters[7].Value = (decimal)command.Parameters[7].Value! + 1m;
                    }
                    Mode = null;
                }
                return ValueTask.FromResult(result);
            }
        }

        [CurrentPermissionPostgresFact]
        public async Task WP1061_ExemptPeerDoesNotConsumeAnotherDecision()
        {
            var m = Assert.Single(await PrepareQualityMoves(false, true, []));
            await using var fixture = m.Fixture;
            var f = m.Leaf;
            var p = f.Purchase;
            var h = p.H;
            await EngineeringAction(h, OperationsOwnerV1.Quality, "ground-approve");
            var doc = f.Professional.Document.Reference;
            var prior = f.Policy.Plan.Bindings.Single();
            var scope = prior.Scope with { Minimum = "1", Maximum = "39" };
            var waiver = new QualityGroundDecisionV1(f.Professional.Create.Body!.Requirements.Single().Id, "WAIVED", doc, doc);
            var terms = f.Policy.Terms with { AuthorizedScope = scope, Characteristics = null, Decisions = [waiver] };
            var master = await PublishedQualitySource(h, "MASTER", "QAP-REQ-TECHNICAL-NA-1", terms, mode: "REAL");
            var basis = await PublishedQualitySource(h, "QUALITY", "QAP-GROUND-BASIS-1", terms, mode: "REAL");
            var binding = prior with { Scope = scope, TechnicalNa = master, TechnicalNaControl = NaControl(master, 1, true) };
            var input = f.Policy.Plan with { Mode = "EXEMPT", Bindings = [binding], ProfessionalTerms = basis,
                Characteristics = null, Decisions = [waiver] };
            var author = IqcPolicyOwner(h, f.Professional, p.Gr, f.Family);
            var reviewer = IqcPolicyOwner(DecisionActor(h, f.Professional.First), f.Professional, p.Gr);
            var people = new PolicyFixture(f.Professional, input, terms, author, reviewer);
            var ground = await PolicyApproved(people, "GROUND", input);
            await PolicyStep(author, await PolicyApproved(people, "POLICY",
                input with { Ground = ground.Reference, ProfessionalTerms = null, Decisions = null }), "ACTIVATE");

            var line = p.Receipt.Parts.Single();
            var id = (await p.Gr.RegisterReceiptAsync(Guid.NewGuid(), new(p.Receipt.ArrivalId, p.Receipt.PoRevisionId,
                [new(line.ArrivalLine, line.PoLineId, line.ScheduleId, line.PortionId, new("40", "50"))]), default)).ResourceId;
            var small = new IqcPolicyFixture(input, terms);
            var inspectedBasis = p.Professional.IqcEvidence!;
            p.Professional.IqcEvidence = b =>
            {
                if (b.Part == f.Task.Part) return inspectedBasis(b);
                var leaf = small.FreezeLeaf(b);
                return leaf with { Commercial = leaf.Commercial with { ValidTo = terms.Until } };
            };
            p.Professional.RequiresInspection = false;
            GoodsReceiptPolicyLeafV1 exempt;
            await using (var tx = await h.Db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable))
            {
                var store = new GoodsReceiptStoreV1(h.Db);
                var saved = await store.Receipt(id, await store.Capture(default), default);
                var original = GoodsReceiptStoreV1.Read<GoodsReceiptFrozenV1>(saved!.Body);
                exempt = (await p.Professional.HoldQualitySourceAsync(h.Db, h.User, original, original.Parts.Single(), default))!;
                await tx.RollbackAsync();
            }
            var registration = RegisterEmpty(exempt.Mapping, doc);
            f.Family.AdditionalLeaves.Add(exempt.Population.Source, registration);
            await QualityNative(h, (access, t) => author.CommitFamilyControlAsync(h.Db, access, f.Family.Owner, registration, t));
            var resolver = IqcPolicyOwner(h, f.Professional, p.Gr, f.Family, population: new BeforeReceipt(exempt));
            var selection = await QualityNative(h, (a, t) => resolver.ResolveMappedSourceAsync(h.Db, a, exempt.Population.Source,
                exempt.Population.Control, exempt.Mapping.PartKey, [new("0", exempt.Mapping.LocalExtent)], null, true, t));
            Assert.Equal("EXEMPT", selection.Resolution.Mode);
            var digest = Assert.IsType<string>(selection.OriginalDigest);
            p.Professional.MoveDecisions[exempt.Part] = new("MAIN_QUALITY", digest, "1", digest);
            await p.Gr.IssueGrantAsync(Guid.NewGuid(), id, new(p.Proof), default);
            var skip = await PostOriginal(p.Inbound, await p.Gr.ReadReceiptAsync(id, default));
            var root = Assert.Single(skip.StockResult!.Result!.Roots).RootId;
            var birth = await BirthAsync(fixture, root);
            var target = await TargetAsync(fixture, "IQC-X");
            var inspected = m.Row(target, "2", "5");
            var c = await m.Prepare(inspected, new(birth, birth.Places.Single(), target, [new(root, "0", "2")]));
            Task<int> Count() => h.Db.Database.SqlQueryRaw<int>("""
                SELECT count(*)::int AS "Value" FROM cp6_quality_policy_v1.effect_uses
                """).SingleAsync();
            var before = await Count();
            var posted = await c.Post();
            Assert.Equal(before + 1, await Count());
            Assert.Equal(4, posted.Result!.RelatedMovementIds.Length);
            await AssertMoveUse(m, c, posted, inspected.Spans);
        }

        [CurrentPermissionPostgresFact]
        public async Task WP1061_TwoAppliedRootsTwoPlacesOneUsePerDecision()
        {
            var moves = await QualityMoves(true);
            var a = moves[0];
            var b = moves[1];
            await using var fixture = a.Fixture;
            var second = await TargetAsync(fixture, "IQC-B");
            var target = await TargetAsync(fixture, "IQC-C");
            var initial = a.Row(second, "20", "30");
            var split = await a.Prepare(initial);
            var first = await split.Post();
            await AssertMoveUse(a, split, first, initial.Spans);
            var rows = new[] { a.Row(target, "0", "4"), b.Row(target, "8", "11"), a.Row(target, "21", "26", second) };
            var c = await a.Prepare(rows);
            var posted = await c.Post();
            await EvidenceAsync(c, posted);
            Assert.Equal(6, posted.Result!.RelatedMovementIds.Distinct().Count());
            Assert.Equal(3, posted.Result.Roots.Length);
            await AssertMoveUse(a, c, posted, rows[0].Spans[0], rows[2].Spans[0]);
            await AssertMoveUse(b, c, posted, rows[1].Spans);
            Assert.Equal(posted.OperationId, (await c.Recover(c.Plan.Intent.Id)).OperationId);
            var balances = await c.H.Db.Stocks.AsNoTracking().Where(s => !s.IsDeleted && s.LocationCd == "IQC-C").ToArrayAsync();
            Assert.Equal(12m, balances.Sum(s => s.PhysicalQty));
            Assert.All(balances, row => Assert.Equal(CP6.Entity.DomainModels.Wms.StockQcStatus.Pending, row.QcStatus));
        }
    }
}
