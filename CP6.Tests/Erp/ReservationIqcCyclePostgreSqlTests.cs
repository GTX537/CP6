using System.Data.Common;
using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.Reservations;
using CP6.Core.Services.Wms.StockKernel;
using CP6.WebApi.Controllers.Wms;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    public sealed partial class PurchaseReceiptAdmissionPostgreSqlTests
    {
        // 仅提供订单、路由和四类外部限制。模拟订单的根级质量故意留在待检，不得替代实际决定。
        private sealed class ReservationInputs(Harness h, SimulatedReservationAuthority sales)
            : IReservationAuthorityV1, IStockNonQualityRestrictionsV1
        {
            internal StockRestrictionKindV1? Missing;
            internal bool Disclose = true;
            internal ReturnStockSpanV1[] Recall = [];
            internal ReturnStockSpanV1[]? NextRecall;
            internal int Reads;
            internal Guid? Legacy;
            internal Guid? NextLegacy;
            public async Task<RsvEvidence?> ResolveAsync(CP6Context db, OperationsAccessV1 actor, FulfilmentRefV1 reference,
                string operation, FulfilmentRefV1? approval, bool write, CancellationToken ct)
            {
                var e = await sales.ResolveAsync(db, actor, reference, operation, approval, write, ct);
                return e == null ? null : e with { Eligibility = e.Eligibility.Select(x =>
                    x.Root == Legacy || x.Root == NextLegacy ? x : x with { Quality = "PENDING" }).ToArray() };
            }

            private bool Owns(CP6Context db, OperationsAccessV1 actor) => ReferenceEquals(db, h.Db) && actor.OwnsContext(db) &&
                actor.ActorId == h.User && db.CurrentTenantId == h.Tenant && db.Database.CurrentTransaction != null;
            public Task<bool> CanUseAsync(CP6Context db, OperationsAccessV1 actor, StockRequestedUseV1 use, Guid[] pools,
                CancellationToken ct) => Task.FromResult(Owns(db, actor) && pools.All(sales.Rows.Contains) &&
                    use.Action is "RESERVE" or "ALLOCATE" or "PICK" && use.PurposeRef == sales.Source.Dimensions.OriginPurposeRef &&
                    use.DemandRef == sales.Source.DemandRef && use.TechnicalRequirementRef == sales.Source.Dimensions.TechnicalIdentity.RevisionRef);

            public Task<bool> CanDiscloseAsync(CP6Context db, OperationsAccessV1 actor, StockNativeSourceHeadV1 source,
                CancellationToken ct) => Task.FromResult(Owns(db, actor) && Disclose && source.NativeRef.Owner == "SIM-EXTERNAL");

            public async Task<StockRestrictionCoverageV1[]> ReadAsync(CP6Context db, OperationsAccessV1 actor,
                StockAvailabilityQuestionV1 question, StockCommittedCutV1 cut, CancellationToken ct)
            {
                if (Legacy != null && (question.PoolId == sales.Rows[0] ||
                    NextLegacy != null && question.PoolId == sales.Rows[^1]))
                    return await sales.ReadAsync(db, actor, question, cut, ct);
                if (question.RequestedUse is not { } use || !await CanUseAsync(db, actor, use, [question.PoolId], ct)) return [];
                Reads++;
                _ = cut.For(db);
                var recalled = Recall;
                if (NextRecall != null) { Recall = NextRecall; NextRecall = null; }
                return Enum.GetValues<StockRestrictionKindV1>().Where(k => k != StockRestrictionKindV1.Quality && k != Missing)
                    .Select(k =>
                    {
                        ReturnStockSpanV1[] spans = k == StockRestrictionKindV1.Recall ? recalled : [];
                        var proof = new FulfilmentRefV1("SIM-EXTERNAL", k.ToString(), "1",
                            IqcEvidenceV1.Digest(new { question, kind = k.ToString(), spans }));
                        return new StockRestrictionCoverageV1(k, question, cut, proof, spans,
                            new(proof, "SIM/1", "SIM-RSV/1", k.ToString(), proof.Digest));
                    }).ToArray();
            }
        }

        private sealed record ReservationApi(ServiceProvider Services, SimulatedReservationAuthority Sales, ReservationInputs Controls)
            : IAsyncDisposable
        {
            public ValueTask DisposeAsync() => Services.DisposeAsync();

            internal async Task<JsonElement> Call(string step, object body, Guid id = default, Guid? key = null, int expect = 200)
            {
                var context = new DefaultHttpContext { RequestServices = Services };
                context.Request.Headers["Idempotency-Key"] = (key ?? Guid.NewGuid()).ToString("D");
                var api = new OutboundRoutingController(new OutboundRoutingService(Services.GetRequiredService<CP6Context>()))
                    { ControllerContext = new() { HttpContext = context } };
                var json = JsonSerializer.SerializeToElement(body, RmaJson);
                var response = (ObjectResult)await (step switch
                {
                    "register" => api.RegisterRequest(json, default),
                    "draft" => api.CreateAction(json, default),
                    "plan" => api.CreatePlan(id, json, default),
                    "prepare" => api.PrepareAction(id, json, default),
                    "commit" => api.CommitAction(id, json, default),
                    "read" => api.ReadReservation(id, default),
                    "restore" => api.OriginalReservationCommand(json, default),
                    _ => throw new InvalidOperationException()
                });
                Assert.Equal("no-store", context.Response.Headers.CacheControl.ToString());
                var value = JsonSerializer.SerializeToElement(response.Value, RmaJson);
                Assert.True(response.StatusCode == expect, $"{step} 预期 {expect}，实际 {response.StatusCode}，{(value.TryGetProperty("code", out var code) ? code.ToString() : "无错误码")}");
                return value;
            }

            internal async Task<Guid> Create()
            {
                var request = await Call("register", new { sourceRequestRef = Sales.Reference, clientRegistrationKey = Guid.NewGuid() });
                return (await Call("draft", new { kind = "CREATE_CLAIM", requestId = request.GetProperty("requestId"),
                    clientActionKey = Guid.NewGuid(), reason = "隔离验收" })).GetProperty("actionId").GetGuid();
            }

            internal async Task<Guid> Draft(Guid reservationId, string kind, string quantity = "30") =>
                (await Call("draft", new { kind, reservationId, clientActionKey = Guid.NewGuid(), quantity,
                    reason = "隔离验收" })).GetProperty("actionId").GetGuid();

            internal Task<JsonElement> Plan(Guid action, string? revision = null, int expect = 200, ReturnStockSpanV1[]? manual = null) =>
                Call("plan", new { clientPlanKey = Guid.NewGuid(), expectedActionRevision = "1", expectedClaimRevision = revision,
                    policyRef = (object?)null, manualSelection = manual }, action, expect: expect);

            internal Task<JsonElement> Prepare(Guid action, JsonElement plan, int expect = 200, RsvApproval? approval = null) =>
                Call("prepare", new { planRef = plan.GetProperty("planRef"), expectedActionRevision = "1",
                    manualSelectionApproval = approval, reason = "隔离验收" }, action, expect: expect);

            internal Task<JsonElement> Commit(Guid action, JsonElement prepared, Guid? key = null, int expect = 200) =>
                Call("commit", prepared.GetProperty("nextCommand").GetProperty("body"), action, key, expect);
        }

        private static async Task<ReservationApi> PurchaseApi(DecisionFixture f, string quantity = "30",
            bool logical = false, bool withControls = true, DecisionFixture? second = null, bool legacy = false,
            bool nextLegacy = false, string lastQuantity = "40")
        {
            var h = f.Purchase.H;
            foreach (var action in new[] { "rsv-read", "rsv-register", "rsv-plan", "rsv-prepare", "rsv-commit", "rsv-allocate", "rsv-operation-read" })
                await EngineeringAction(h, "wms-stock", action);
            var pool = await StockPool(f);
            var bytes = await h.Db.Database.SqlQuery<byte[]>($"""
                SELECT original_intent AS "Value" FROM cp6_stock_posting_v1.results
                WHERE tenant_id={h.Tenant} AND terminal_id={f.Task.StockOperation}
                """).SingleAsync();
            using var doc = JsonDocument.Parse(bytes);
            var dimensions = doc.RootElement.GetProperty("lines").EnumerateArray()
                .Single(x => Guid.Parse(x.GetProperty("lineKey").GetString()!) == f.Task.Part)
                .GetProperty("dimensions").Deserialize<ReturnStockDimensionsV1>(RmaJson)!;
            var warehouse = await h.Db.Warehouses.AsNoTracking().SingleAsync(x => x.WarehouseCd == "W01");
            var product = await h.Db.Stocks.AsNoTracking().Where(x => x.Id == pool).Select(x => x.ProductCd).SingleAsync();
            var roots = second == null ? new[] { f } : new[] { f, second };
            var manifest = doc.RootElement.GetProperty("manifest").Deserialize<ReturnStockManifestV1>(RmaJson)!;
            var spans = roots.Select(x => new ReturnStockSpanV1(x.Task.StockRoot, "0",
                manifest.Parts.Single(line => Guid.Parse(line.ClientLineKey) == x.Task.Part).BaseQuantity)).ToArray();
            var rows = roots.Select(_ => pool).ToArray();
            if (legacy)
            {
                var other = await ReceiveExempt(f, dimensions, product, warehouse.Id, pool);
                spans = [other.Span, .. spans];
                rows = [other.Row, .. rows];
                if (nextLegacy)
                {
                    var last = await ReceiveExempt(f, dimensions, product, warehouse.Id, pool, lastQuantity, "EXEMPT2");
                    spans = [.. spans, last.Span];
                    rows = [.. rows, last.Row];
                }
            }
            var sales = new SimulatedReservationAuthority(h, dimensions, warehouse.Id, spans, rows)
                { Mode = "REAL", Product = product, Quantity = quantity, Logical = logical };
            var inputs = new ReservationInputs(h, sales) { Legacy = legacy ? spans[0].RootId : null,
                NextLegacy = nextLegacy ? spans[^1].RootId : null };
            return new(ReservationHost(f, inputs, withControls), sales, inputs);
        }

        private static ServiceProvider ReservationHost(DecisionFixture f, ReservationInputs inputs, bool withControls,
            IReservationProfessionalV1? professional = null)
        {
            var h = f.Purchase.H;
            var services = new ServiceCollection().AddSingleton(h.Db).AddSingleton(f.Authority)
                .AddSingleton(new StockMovementService(h.Db, new WmsSequenceService(h.Db), owner: f.Authority))
                .AddSingleton(ScopeFence(h)).AddSingleton<IReservationAuthorityV1>(inputs);
            IqcInspectionOwnerV1.Register(services);
            services.AddSingleton(f.Author);
            if (withControls) services.AddSingleton<IStockNonQualityRestrictionsV1>(inputs);
            if (professional != null) services.AddSingleton(professional).AddReservationRosterV1();
            return services.BuildServiceProvider();
        }

        // 外部 OUT 只冻结动作并检查原件读权。名册、预留使用、采购检验和库存控制都走正式参加口。
        private sealed class PickSource(IStockControlSourceV1 frozen, ReservationAuthorityV1 authority)
            : IStockControlSourceV1, IReservationUseParticipantV1
        {
            public IReservationDispositionAuthorityV1 ReservationAuthority => authority;
            internal bool Visible = true;
            internal Func<Task>? Final;
            public Task<StockControlAdmissionV1?> ReadAsync(CP6Context db, OperationsAccessV1 actor,
                StockSourceCanonicalV1 locator, bool update, CancellationToken ct) =>
                frozen.ReadAsync(db, actor, locator, update, ct);
            public async Task<bool> CanReadAsync(CP6Context db, OperationsAccessV1 actor, StockControlReceiptV1 receipt,
                CancellationToken ct) => Visible && await frozen.CanReadAsync(db, actor, receipt, ct);
            public async Task RequireFinalAsync(CP6Context db, OperationsAccessV1 actor, StockControlAdmissionV1 plan,
                StockControlReceiptV1 receipt, CancellationToken ct)
            {
                await frozen.RequireFinalAsync(db, actor, plan, receipt, ct);
                if (Final != null) await Final();
            }
        }

        private sealed record PickCase(DecisionFixture Leaf, ReservationApi Api, RosterCase Roster, ReleaseCase Live,
            ServiceProvider Services, StockReservationRowV1 Row, RsvUseInput Use, Guid UseId, Guid Command) : IAsyncDisposable
        {
            public ValueTask DisposeAsync() => Services.DisposeAsync();
            internal StockMovementService Stock => Services.GetRequiredService<StockMovementService>();
            internal (PickSource Source, StockActionInputV1 Request, StockSourceCanonicalV1 Locator) FreezePick(
                RsvUseInput? alternative = null, FulfilmentRefV1? grant = null, string? revision = null)
            {
                var input = alternative ?? Use;
                var leg = input.Legs.Single();
                var locator = new StockSourceCanonicalV1(input.Producer, input.ExecutionIdentity.Id);
                var body = RsvRules.Element(new { expectedPools = new[] { new ReturnStockPoolVersionV1(Row.RowId, revision ?? Row.Revision) },
                    reason = "按已分配的原段拣货", input.ExpectedClaimRevision, sourceActionRef = input.SourceDecisionRef,
                    leg.Quantity, leg.Spans, leg.AllocationId, pickExecutionRef = input.ExecutionIdentity });
                var request = new StockActionInputV1("CLAIM_PICK", input.ClaimId, body);
                var core = StockQuantityActionV1.Project(request, true);
                var definition = new StockActionDefinitionV1("STK-SOURCE-ACTION-1", locator, request.WriteKind,
                    input.SourceDecisionRef, new("CLAIM", input.ClaimId.ToString("D").ToUpperInvariant()), core,
                    StockPostingBusinessV1.Digest(core), Api.Sales.Scope, "AUTHORIZED");
                var frozen = new SimulatedControl(definition, input.ClaimId, leg.BindingId, grant ?? Api.Sales.Source.SourceGrantRef,
                    Api.Sales.Ceiling, Row.Dimensions, Row.RowId, Command, mode: "REAL");
                return (new(frozen, Services.GetRequiredService<ReservationAuthorityV1>()), request, locator);
            }

            internal Task<StockControlReceiptV1> Pick(RsvUseInput? alternative = null, Guid? alias = null,
                FulfilmentRefV1? grant = null, string? revision = null, Func<Task>? final = null, bool checkPending = false)
            {
                var (source, request, locator) = FreezePick(alternative, grant, revision);
                source.Final = final;
                return Leaf.Authority.ExecuteAsync(OperationsOwnerV1.Stock, "query", true, async (actor, t) =>
                {
                    var result = await Stock.ApplySourceActionWithinOwnerAsync(actor, source, locator, request, alias ?? Command, t);
                    if (checkPending)
                    {
                        Assert.Equal(result.Operation, (await StockPostingSourceLedgerV1.Command(Live.F.H.Db, Command, t))!.Id);
                        await RsvError("STOCK_ORIGINAL_NOT_FOUND", () => Stock.ReadSourceActionWithinOwnerAsync(actor, source, Command, t));
                    }
                    return result;
                }, default);
            }

            internal Task<StockControlReceiptV1> Read(Guid? command = null, bool visible = true)
            {
                var source = FreezePick().Source;
                source.Visible = visible;
                return Leaf.Authority.ExecuteAsync(OperationsOwnerV1.Stock, "query", false, (actor, t) =>
                    Stock.ReadSourceActionWithinOwnerAsync(actor, source, command ?? Command, t), default);
            }

            internal async Task Balance(decimal picked, int uses = 3, decimal open = 30)
            {
                var view = await Api.Call("read", new { }, Live.Reservation);
                var amounts = view.GetProperty("amounts");
                Assert.Equal(RsvRules.Text(open), amounts.GetProperty("openBacked").GetString());
                Assert.Equal(RsvRules.Text(open - picked), amounts.GetProperty("allocatedUnpicked").GetString());
                Assert.Equal(RsvRules.Text(picked), amounts.GetProperty("pickedNotIssued").GetString());
                Assert.Equal(uses, (await Leaf.Author.DispositionAsync(Leaf.Task.Id, default)).Uses);
                Assert.Equal(open, await Live.F.H.Db.Stocks.AsNoTracking().Where(x => x.Id == Row.RowId)
                    .Select(x => x.AllocatedQty).SingleAsync());
            }
        }

        private static async Task<PickCase> RegisterPick(DecisionFixture f, ReservationApi api, decimal from = 0,
            decimal to = 10, bool register = true, ReturnStockSpanV1[]? selection = null, string allocationQuantity = "30")
        {
            var h = f.Purchase.H;
            foreach (var code in RosterCodes.Concat(new[] { "rsv-release-plan", "rsv-release-commit", "rsv-use-register",
                         "rsv-use-close", "rsv-demand-control" }))
                await EngineeringAction(h, "wms-stock", code);
            var action = await api.Create();
            var created = await api.Commit(action, await api.Prepare(action, await api.Plan(action)));
            var id = created.GetProperty("reservationId").GetGuid();
            var allocate = await api.Draft(id, "ALLOCATE_CLAIM", allocationQuantity);
            var allocated = await api.Commit(allocate, await api.Prepare(allocate, await api.Plan(allocate, "1")));
            var view = await api.Call("read", new { }, id);
            var claim = view.GetProperty("claimId").GetGuid();
            var provider = new SimulatedDisposition(api.Sales, id, claim);
            var fixture = new Wp1007Fixture(h, ReservationOwnerV1.ForRequest(h.Db, f.Authority,
                api.Services.GetRequiredService<StockMovementService>(), api.Services), api.Sales, api.Sales.Rows, api.Sales.Spans);
            var release = new ReleaseCase(fixture, provider, view.GetProperty("requestId").GetGuid(), id, claim);
            var roster = new RosterCase(release, new RosterSource(release, null, null));
            await roster.Sign();
            var services = ReservationHost(f, api.Controls, true, roster.Professional);
            var live = release with { F = fixture with { Owner = ReservationOwnerV1.ForRequest(h.Db, f.Authority,
                services.GetRequiredService<StockMovementService>(), services) } };
            var binding = view.GetProperty("bindings").EnumerateArray().First(b => b.GetProperty("state").GetString() == "ALLOCATED");
            var spans = selection ?? [new(f.Task.StockRoot, RsvRules.Text(from), RsvRules.Text(to))];
            var leg = new RsvUseLeg(binding.GetProperty("bindingId").GetGuid(), binding.GetProperty("allocationId").GetGuid(),
                spans, RsvRules.Text(spans.Sum(RsvRules.Size)), api.Sales.Source.DemandRef);
            var use = provider.Sign(new(Guid.NewGuid().ToString("D"), "OUT", id, claim, "PICK",
                SimulatedDisposition.Reference("OUT", Guid.NewGuid().ToString("D")), "2",
                SimulatedDisposition.Reference("OUT", "approval"), [leg]));
            var useId = register ? (await live.F.Call("use", use)).GetProperty("useId").GetGuid() : Guid.Empty;
            Assert.Equal("SUCCEEDED", allocated.GetProperty("status").GetString());
            return new(f, api, roster, live, services, await FirstRow(live), use, useId, Guid.NewGuid());
        }

        private static async Task<DecisionFixture> AppliedPickCycle(DecisionFixture first)
        {
            await ApplyIssued(first);
            await ApplyLeafVoid(first, 1, [new("0","20"), new("40","100")], [new("20","40")]);
            var cycle = await SignStockCycle(first, P80);
            await ApplyIssued(cycle);
            return cycle;
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp1066_G_expired_allocation_rejects_only_new_pick()
        {
            var clock = new AbortSecondLeg();
            await using var first = await StockBeforeCorrection(clock);
            var f = await AppliedPickCycle(first);
            await using var api = await PurchaseApi(f);
            await using var c = await RegisterPick(f, api);
            clock.ExpireAt = 1;
            await RsvError("IQC_CYCLE_EXPIRED", () => c.Pick());
            Assert.Equal(0, clock.ExpireAt);
            await c.Balance(0);
            var registered = await c.Live.F.Call("use", c.Use);
            Assert.Equal(c.UseId, registered.GetProperty("useId").GetGuid());
            Assert.Equal("REGISTERED_NOT_EXECUTED", registered.GetProperty("state").GetString());
            Assert.Equal("EXECUTION_UNKNOWN", (await c.Live.F.Call("useRead", id: c.UseId)).GetProperty("state").GetString());
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp1066_G_missing_restrictions_and_second_span_rollback()
        {
            await using var first = await StockBeforeCorrection();
            var f = await AppliedPickCycle(first);
            await using var api = await PurchaseApi(f);
            await using var c = await RegisterPick(f, api, selection:
                [new(f.Task.StockRoot, "15", "20"), new(f.Task.StockRoot, "40", "45")]);
            foreach (var kind in Enum.GetValues<StockRestrictionKindV1>().Where(x => x != StockRestrictionKindV1.Quality))
            {
                api.Controls.Missing = kind;
                await RsvError("STOCK_RESTRICTION_COVERAGE_UNKNOWN", () => c.Pick());
            }
            api.Controls.Missing = null;
            api.Controls.Recall = [new(f.Task.StockRoot, "44", "45")];
            await RsvError("STOCK_RANGE_RESTRICTED", () => c.Pick());
            await c.Balance(0);
            api.Controls.Recall = [];
            var result = await c.Pick();
            await CheckBoxUse(f, result.Operation, "PICK", new("15","20"), new("40","45"));
            await c.Balance(10, 4);
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp1066_G_wrong_grant_and_execution_never_pick()
        {
            await using var f = await InspectedBoxes();
            await using var api = await PurchaseApi(f);
            await using var c = await RegisterPick(f, api);
            var grant = api.Sales.Source.SourceGrantRef;
            foreach (var bad in new[] { grant with { Owner = "OTHER" }, grant with { Version = "2" },
                         grant with { Digest = "" }, grant with { Id = null! } })
                await RsvError("SOURCE_BINDING_MISMATCH", () => c.Pick(grant: bad));
            var identity = c.Use.ExecutionIdentity;
            await RsvError("USE_IDENTITY_CONFLICT", () => c.Pick(c.Use with { ExecutionIdentity = identity with { Version = "2" } }));
            await RsvError("STOCK_POOL_VERSION_CONFLICT", () => c.Pick(revision: "999"));
            c.Roster.Professional.LoseGrant = true;
            await RsvError("SOURCE_CURRENT_UNKNOWN", () => c.Pick());
            c.Roster.Professional.LoseGrant = false;
            await c.Balance(0);
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp1066_G_pick_ten_once_alias_and_reopened_original()
        {
            await using var first = await StockBeforeCorrection();
            var f = await AppliedPickCycle(first);
            await using var api = await PurchaseApi(f);
            await using var c = await RegisterPick(f, api);
            var db = f.Purchase.H.Db;
            async Task<(decimal Quantity, int Legs)> Physical() =>
                (await db.Stocks.AsNoTracking().Where(s => s.Id == c.Row.RowId).Select(s => s.PhysicalQty).SingleAsync(),
                 await db.Database.SqlQuery<int>($"""
                    SELECT count(*)::int AS "Value" FROM cp6_stock_posting_v1.root_legs
                    WHERE tenant_id={db.CurrentTenantId} AND root_id={f.Task.StockRoot}
                    """).SingleAsync());
            var before = await Physical();
            var result = await c.Pick();
            Assert.Equal(before, await Physical());
            Assert.Equal(100m, before.Quantity);
            Assert.Empty(result.Movements);
            Assert.Equal(3, result.Revision);
            Assert.Equal(c.Live.Claim, result.Subject);
            Assert.Equal(2, result.Changes.Length);
            var minus = Assert.Single(result.Changes, x => x.Change == -1);
            var plus = Assert.Single(result.Changes, x => x.Change == 1);
            Assert.Equal("ALLOCATED", minus.Control.State);
            Assert.Equal(minus.Control with { State = "PICKED" }, plus.Control);
            Assert.Equal(minus.Span, plus.Span);
            Assert.Equal(RsvRules.SpanDigest(c.Use.Legs[0].Spans), RsvRules.SpanDigest([plus.Span]));
            var alias = Guid.NewGuid();
            Assert.Equal(result.Operation, (await c.Pick()).Operation);
            Assert.Equal(result.Operation, (await c.Pick(alias: alias)).Operation);
            Assert.Equal(result.Operation, (await c.Read(alias)).Operation);
            await c.Balance(10, 4);
            var use = await CheckBoxUse(f, result.Operation, "PICK", new QualityRangeV1("0","10"));
            await ApplyLeafVoid(f, 2, [new("0","20"),new("40","50"),new("55","100")],
                [new("20","40"),new("50","55")]);
            Assert.Equal(result.Operation, (await c.Read()).Operation);
            Assert.Equal(use.UseKey, (await CheckBoxUse(f, result.Operation, "PICK", new QualityRangeV1("0","10"))).UseKey);
            await c.Balance(10, 4);
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp1066_G_boxes_pick_tail_across_two_and_read_gate()
        {
            await using var f = await InspectedBoxes();
            await using var api = await PurchaseApi(f);
            await using var c = await RegisterPick(f, api, 8, 17);
            var result = await c.Pick(checkPending: true);
            await c.Balance(9, 4);
            await CheckBoxUse(f, result.Operation, "PICK", new QualityRangeV1("0","2"));
            var hidden = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => c.Read(visible: false));
            var absent = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => c.Read(Guid.NewGuid()));
            Assert.Equal((404, "STOCK_ORIGINAL_NOT_FOUND"), (hidden.Status, hidden.Message));
            Assert.Equal((hidden.Status, hidden.Message), (absent.Status, absent.Message));
            Assert.Equal(result.Operation, (await c.Read()).Operation);
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp1066_G_picked_expired_preserves_until_independent_disposition()
        {
            var clock = new CommercialWindow();
            await using var first = await StockBeforeCorrection(clock);
            var f = await AppliedPickCycle(first);
            await using var api = await PurchaseApi(f);
            await using var c = await RegisterPick(f, api);
            var result = await c.Pick();
            var controls = new SimulatedOtherRestrictions(f.Purchase.H, c.Row.RowId, f.Task.StockRoot);
            var reads = new StockOperationsService(f.Purchase.H.Db, f.Authority, null, new StockIqcRestrictionsV1(f.Author, controls));
            var cut = Guid.NewGuid();
            var saved = await reads.CaptureSourceCutAsync(new(cut, [c.Row.RowId], controls.Use));
            Assert.Equal("40.00000000", saved.Facts.Single(x => x.Pool != null).Pool!.Availability.FreeForNewClaim);
            clock.Expired = true;
            Assert.Null((await reads.AvailabilityAsync(c.Row.RowId)).FreeForNewClaim);
            Assert.Equal(saved.Digest, (await reads.ReadSourceCutAsync(cut, c.Row.RowId)).Digest);
            var view = await api.Call("read", new { }, c.Live.Reservation);
            Assert.Equal("UNKNOWN", view.GetProperty("current").GetProperty("validity").GetString());
            await c.Balance(10, 4);
            Assert.Equal(result.Operation, (await c.Read()).Operation);
            var live = c.Live;
            live.Source.Close(c.Use, result.Operation, disposition: false);
            var draft = await live.Draft(live.Ten());
            await live.Drain(draft);
            await RsvError("USE_OUTCOME_UNKNOWN", () => live.F.Plan(draft,"3"));
            await c.Balance(10, 4);
            live.Source.Close(c.Use, result.Operation);
            var prepared = await live.F.Prepare(draft, await live.F.Plan(draft, "3"));
            await live.F.Commit(draft, prepared);
            await c.Balance(0, 4, 20);
            Assert.Equal(result.Operation, (await c.Read()).Operation);
            await CheckBoxUse(f, result.Operation, "PICK", new QualityRangeV1("0","10"));
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp1066_G_failure_second_index_retry_and_lost_commit()
        {
            var fault = new MissingUse();
            await using var first = await StockBeforeCorrection(fault);
            var f = await AppliedPickCycle(first);
            await using var api = await PurchaseApi(f);
            await using var c = await RegisterPick(f, api);
            fault.Scenario = "SECOND_FAILED";
            await RsvError("AUTHORITY_FENCE_UNAVAILABLE", () => c.Pick());
            fault.Scenario = null;
            await RsvError("STOCK_ORIGINAL_NOT_FOUND", () => c.Read());
            await c.Balance(0);
            f.Commit.Aborts.Enqueue("40001");
            f.Commit.Armed = true;
            await RsvError("OPERATIONS_OUTCOME_UNKNOWN", () => c.Pick());
            Assert.Equal(1, f.Commit.Aborted);
            var original = await c.Read();
            await c.Balance(10, 4);
            await CheckBoxUse(f, original.Operation, "PICK", new QualityRangeV1("0","10"));
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp1066_G_last_wait_expiry_authority_and_version_rollback()
        {
            var clock = new AbortSecondLeg();
            await using var first = await StockBeforeCorrection(clock);
            var f = await AppliedPickCycle(first);
            await using var api = await PurchaseApi(f);
            await using var c = await RegisterPick(f, api);
            api.Controls.Disclose = false;
            await RsvError("STOCK_ORIGINAL_NOT_FOUND", () => c.Pick());
            api.Controls.Disclose = true;
            api.Controls.NextRecall = [new(f.Task.StockRoot, "1", "2")];
            await RsvError("STOCK_RANGE_RESTRICTED", () => c.Pick());
            api.Controls.Recall = [];
            // 消费者终检后才让数据库越窗。已写入的控制和两个使用索引都须回滚。
            await RsvError("IQC_CYCLE_EXPIRED", () => c.Pick(final: () =>
            {
                clock.ExpireAt = 1;
                return Task.CompletedTask;
            }));
            Assert.Equal(0, clock.ExpireAt);
            await c.Balance(0);
            f.Commit.Aborts.Enqueue("40P01");
            await c.Pick();
            Assert.Equal(1, f.Commit.Aborted);
            await c.Balance(10, 4);
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp1066_G_uncommitted_registration_savepoint_and_missing_use()
        {
            await using var f = await InspectedBoxes();
            await using var api = await PurchaseApi(f);
            await using var c = await RegisterPick(f, api, register: false);
            await RsvError("USE_REGISTRATION_REQUIRED", () => c.Pick());
            var db = f.Purchase.H.Db;
            foreach (var release in new[] { false, true })
            {
                await RsvError("USE_REGISTRATION_REQUIRED", () =>
                    f.Authority.ExecuteAsync(OperationsOwnerV1.Stock, "query", true, async (actor, t) =>
                    {
                        var tx = db.Database.CurrentTransaction!;
                        await tx.CreateSavepointAsync("pending_use", t);
                        var command = new RsvCommand(Guid.NewGuid(), "use", Guid.Empty, RsvRules.Element(c.Use));
                        await new ReservationSessionV1(db, actor, c.Stock, c.Services.GetRequiredService<ReservationAuthorityV1>(),
                            command, t).Execute(true);
                        if (release) await tx.ReleaseSavepointAsync("pending_use", t);
                        var (source, request, locator) = c.FreezePick();
                        return await c.Stock.ApplySourceActionWithinOwnerAsync(actor, source, locator, request, c.Command, t);
                    }, default));
                await c.Balance(0);
            }
            await c.Live.F.Call("use", c.Use);
            await c.Pick();
            await c.Balance(10, 4);
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp1066_G_cross_gap_allocation_and_revoked_roster()
        {
            await using var first = await StockBeforeCorrection();
            var f = await AppliedPickCycle(first);
            await using var api = await PurchaseApi(f);
            await using var c = await RegisterPick(f, api);
            var leg = c.Use.Legs[0];
            await RsvError("USE_IDENTITY_CONFLICT", () => c.Pick(c.Use with
                { Legs = [leg with { Spans = [new(f.Task.StockRoot, "15", "25")] }] }));
            await RsvError("USE_IDENTITY_CONFLICT", () => c.Pick(c.Use with
                { Legs = [leg with { AllocationId = Guid.NewGuid() }] }));
            await RsvError("CROSS_ROOT_NOT_SUPPORTED", () => c.Pick(c.Use with
                { Legs = [leg with { Spans = [new(f.Task.StockRoot, "0", "5"), new(Guid.NewGuid(), "0", "5")] }] }));
            var registered = await c.Live.F.Call("use", c.Use);
            Assert.Equal(c.UseId, registered.GetProperty("useId").GetGuid());
            c.Roster.Professional.Directory = c.Roster.Professional.Directory with
                { Extra = [new("OUT-OTHER", "OUT", "PICK")] };
            await RsvError("SOURCE_CURRENT_UNKNOWN", () => c.Pick());
            await c.Balance(0);
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp1066_G_expired_picked_leaf_preserves_other_root()
        {
            var program = new PolicyTime();
            var database = new CommercialWindow();
            var leaves = await SharedLotBoxes("14", "4", 12, program, database);
            await using var old = leaves.Single(x => x.Task.BaseSlots.Length == 10);
            var other = leaves.Single(x => x != old);
            await ApplyLeafVoid(old, 1, [new("12","120")], [new("0","12")]);
            var f = await SignStockCycle(old, [new("1","10","ACCEPTED")]);
            await ApplyIssued(f);
            await using var api = await PurchaseApi(f, second: other);
            await using var c = await RegisterPick(f, api, 12, 22);
            var receipt = await c.Pick();
            database.TwoHoursLater = true;
            await c.Balance(10, 4);
            var view = await api.Call("read", new { }, c.Live.Reservation);
            Assert.Equal("UNKNOWN", view.GetProperty("current").GetProperty("validity").GetString());
            Assert.Equal(receipt.Operation, (await c.Read()).Operation);
            api.Sales.Start = 30;
            api.Sales.RequestNo = "R2";
            api.Sales.Quantity = "17";
            var action = await api.Create();
            var plan = await api.Plan(action);
            OnlyRoot(plan, other.Task.StockRoot, 17);
            await api.Commit(action, await api.Prepare(action, plan));
            Assert.Equal(47m, await f.Purchase.H.Db.Stocks.SumAsync(x => x.AllocatedQty));
            Assert.Equal(4, (await f.Author.DispositionAsync(f.Task.Id, default)).Uses);
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp1066_G_unallocated_pending_and_withdrawn_never_use_old_grant()
        {
            await using var first = await StockBeforeCorrection();
            await ApplyIssued(first);
            await using var api = await PurchaseApi(first);
            await using var c = await RegisterPick(first, api, allocationQuantity: "10");
            var root = first.Task.StockRoot;
            var reserved = (await api.Call("read", new { }, c.Live.Reservation)).GetProperty("bindings")
                .EnumerateArray().Single(b => b.GetProperty("state").GetString() == "RESERVED");
            var leg = c.Use.Legs[0] with { BindingId = reserved.GetProperty("bindingId").GetGuid(),
                AllocationId = null, Spans = [new(root, "10", "20")] };
            var invalid = c.Live.Source.Sign(c.Use with { UseRequestKey = Guid.NewGuid().ToString("D"),
                ExecutionIdentity = SimulatedDisposition.Reference("OUT", Guid.NewGuid().ToString("D")), Legs = [leg] });
            await RsvError("USE_BINDING_MISMATCH", () => c.Live.F.Call("use", invalid));
            // 拣货段仍在新决定的接受范围内。仅签发、未应用以及已撤回都不能借旧应用过门。
            await ApplyLeafVoid(first, 1, [new("0","20"), new("40","100")], [new("20","40")]);
            var next = await SignStockCycle(first, P80);
            var issued = await IssuedForStock(next);
            Assert.Equal("RECEIVED", (await Consumer(next).IngestAsync(next.Task.Id, issued.StockKey, default)).State);
            await RsvError("STOCK_RESTRICTION_COVERAGE_UNKNOWN", () => c.Pick());
            await Decide(next, await Approve(next, await Freeze(next, "WITHDRAW",
                [new("0","20","PENDING"), new("40","100","PENDING")])));
            await RsvError("STOCK_QUALITY_NOT_RELEASED", () => c.Pick());
            await RsvError("STOCK_ORIGINAL_NOT_FOUND", () => c.Read());
            var amounts = (await api.Call("read", new { }, c.Live.Reservation)).GetProperty("amounts");
            Assert.Equal(RsvRules.Text(30), amounts.GetProperty("openBacked").GetString());
            Assert.Equal(RsvRules.Text(10), amounts.GetProperty("allocatedUnpicked").GetString());
            Assert.Equal(RsvRules.Text(20), amounts.GetProperty("reservedUnallocated").GetString());
            Assert.Equal(RsvRules.Zero, amounts.GetProperty("pickedNotIssued").GetString());
            Assert.Equal(3, (await first.Author.DispositionAsync(first.Task.Id, default)).Uses);
            Assert.Equal(0, (await next.Author.DispositionAsync(next.Task.Id, default)).Uses);
        }

        // 免检与采购共用物料和批号。库存行质量状态不同，按实际入库规则放在两个库位。
        private static async Task<(ReturnStockSpanV1 Span, Guid Row)> ReceiveExempt(DecisionFixture f,
            ReturnStockDimensionsV1 dimensions, string product, Guid warehouse, Guid pool,
            string quantity = "30", string locationCode = "EXEMPT")
        {
            var h = f.Purchase.H;
            var row = await h.Db.Stocks.AsNoTracking().SingleAsync(x => x.Id == pool);
            var location = h.Db.Locations.Add(new() { WarehouseCd = row.WarehouseCd, LocationCd = locationCode,
                AreaCd = "A", LocationName = "隔离免检库位", IsPickable = true }).Entity;
            await h.Db.SaveChangesAsync();
            h.Db.ChangeTracker.Clear();
            var provider = new SimulatedQuantitySource();
            var id = Guid.NewGuid();
            var key = id.ToString("D");
            FulfilmentRefV1 Ref(string n) => new(provider.Producer, key + "/" + n, "1", RmaFormalStoreV1.Digest(n));
            var src = new ReturnStockWireSourceV1(provider.Producer, "APPROVED", key, "1", key, "1");
            var use = new ReturnStockUseV1("RECEIVE", dimensions.OriginPurposeRef, null, null);
            var unit = dimensions.BaseUomRef;
            var line = new { clientLineKey = key, inputQuantity = quantity,
                sourceUse = new ReturnStockSourceUseV1(src, Ref("allowance"), unit, null), dimensions,
                destination = new ReturnStockPlaceV1("LOCATION", warehouse, location.Id),
                qualityBasis = new ReturnStockQualityV1("EXPLICIT_SKIP", Ref("exempt")) };
            var part = new ReturnStockPartV1(key, src, new(provider.Producer, key, "RECEIPT"), quantity, unit,
                quantity, unit, Ref("allowance"), StockPostingBusinessV1.Line(line));
            var manifest = new ReturnStockManifestV1("STK-SOURCE-EXECUTION-1", src, "RECEIPT", use.Action,
                DateTimeOffset.UnixEpoch, [part], Ref("approval"), new("SIMULATED-SITE", Ref("site"), Ref("site").Digest));
            var request = new ReturnStockPlanRequestV1(src, Ref("manifest") with { Digest = RmaFormalStoreV1.Digest(manifest) },
                manifest.OccurredAt, use, [],
                JsonSerializer.SerializeToElement(new { kind = "RECEIPT", lines = new[] { line } }, RmaJson), "免检库存");
            var plan = new ReturnStockPlanRefV1(id, "1", RmaFormalStoreV1.Digest(request));
            provider.Plans.Add(id, new(new(h.Tenant, h.User, ScopeEnvironment, "REAL", null!), plan, new(provider.Producer, key),
                manifest, request, manifest.AuthorityRef,
                [new(key, dimensions, product, row.LotNo, row.OwnerCd, Ref("allowance"), unit, quantity, use, Ref("purpose"),
                    Ref("exempt"), "RELEASED", null, null, [], [new(warehouse, location.Id, dimensions.SiteId, Ref("site"))])],
                new Dictionary<FulfilmentRefV1, StockPostingConversionV1>()));
            var stock = new StockMovementService(h.Db, new WmsSequenceService(h.Db), owner: f.Authority);
            var result = await f.Authority.ExecuteAsync(OperationsOwnerV1.Stock, "query", true,
                (a, t) => stock.PostSourceWithinOwnerAsync(a, provider, plan, id, t), default);
            var other = await h.Db.Stocks.AsNoTracking().SingleAsync(x =>
                x.WarehouseCd == row.WarehouseCd && x.LocationCd == location.LocationCd && x.ProductCd == product);
            return (new(Assert.Single(result.Result!.Roots).RootId, "0", quantity), other.Id);
        }

        private sealed class PartLocks : DbCommandInterceptor
        {
            internal readonly List<string> Addresses = [];
            public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
                CommandEventData data, InterceptionResult<int> result, CancellationToken ct = default)
            {
                if (command.CommandText.Contains("pg_advisory_xact_lock", StringComparison.Ordinal))
                    foreach (DbParameter parameter in command.Parameters)
                        if (parameter.Value is string value && value.StartsWith("cp6-iqc/", StringComparison.Ordinal))
                            Addresses.Add(value);
                return ValueTask.FromResult(result);
            }
        }

        private static void OnlyRoot(JsonElement plan, Guid root, decimal quantity)
        {
            Assert.True(plan.GetProperty("canPrepare").GetBoolean());
            var selected = plan.GetProperty("selectedSpans").Deserialize<ReturnStockSpanV1[]>(RmaJson)!;
            Assert.All(selected, span => Assert.Equal(root, span.RootId));
            Assert.Equal(quantity, selected.Sum(RsvRules.Size));
        }

        private sealed class PolicyTime : TimeProvider
        {
            internal bool Later;
            public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow.AddDays(Later ? 2 : 0);
        }

        private static void Excluded(JsonElement plan, Guid root, string reason)
        {
            var rows = plan.GetProperty("candidates").Deserialize<RsvCandidate[]>(RmaJson)!
                .Where(x => x.Span.RootId == root).ToArray();
            Assert.NotEmpty(rows);
            Assert.All(rows, x =>
            {
                Assert.Equal("EXCLUDED", x.Disposition);
                Assert.Equal(0m, RsvRules.Qty(x.SelectedQuantity));
                Assert.Equal(0m, RsvRules.Qty(x.AvailableForThisAction));
                Assert.Contains(reason, x.Reasons);
            });
        }

        [CurrentPermissionPostgresFact]
        public Task Wp1066_R4_reinspection_precheck_and_selected_successor() => CheckLeafChanges(true);

        [CurrentPermissionPostgresFact]
        public Task Wp1066_R4_initial_precheck_and_directory_race() => CheckLeafChanges(false);

        private static async Task<Guid> Successor(ReservationApi api, Guid frozen, JsonElement prepared)
        {
            var command = Guid.NewGuid();
            var error = await api.Commit(frozen, prepared, command, 409);
            Assert.Equal("POOL_STALE", error.GetProperty("code").GetString());
            Assert.Equal("CREATE_SUCCESSOR", error.GetProperty("recovery").GetProperty("action").GetString());
            var result = await api.Call("restore", new { commandKey = command });
            Assert.Equal("REJECTED_FINAL", result.GetProperty("status").GetString());
            Assert.Equal("NO_NEW_EFFECT", result.GetProperty("commitKnowledge").GetString());
            Assert.Equal(JsonValueKind.Null, result.GetProperty("stockOperationId").ValueKind);
            var next = await api.Create();
            Assert.NotEqual(frozen, next);
            return next;
        }

        // 在本事务准备取得指定目录共享锁时，另一连接先提交该族的新义务。
        private sealed class DirectoryChange : DbCommandInterceptor
        {
            internal string? Address;
            internal Func<Task>? Publish;
            public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command,
                CommandEventData data, InterceptionResult<int> result, CancellationToken ct = default)
            {
                if (Publish is { } change && command.CommandText.Contains("pg_advisory_xact_lock_shared") &&
                    command.Parameters.Cast<DbParameter>().Any(p => p.Value is string id && id == Address))
                {
                    Publish = null;
                    await change();
                }
                return result;
            }
        }

        private async Task CheckLeafChanges(bool rechecked)
        {
            var race = new DirectoryChange();
            var leaves = await SharedLotBoxes(race);
            await using var old = leaves.Single(x => x.Task.BaseSlots.Length == 10);
            var b = leaves.Single(x => x != old);
            var a = old;
            if (rechecked)
            {
                await ApplyLeafVoid(old, 1, [new("12","120")], [new("0","12")]);
                a = await SignStockCycle(old, [new("1","10","ACCEPTED")]);
                await ApplyIssued(a);
            }
            var h = a.Purchase.H;
            var original = a.Purchase.Professional.IqcEvidence!;
            await using var api = await PurchaseApi(a, "5", second: b);
            await using var peer = PeerContext(a);
            var map = a.Task.Context.Mapping;
            var family = new QualityFamilyKeyV1(map.Domain, map.Stage);
            race.Address = QualityPolicyRules.Digest(new { schema = "QAP-FAMILY-36", h.Db.CurrentTenantId,
                environment = ScopeEnvironment, mode = "REAL", owner = map.Domain.Owner, map.Domain.Id, map.Stage });
            async Task OpenObligation()
            {
                await using var tx = await peer.Database.BeginTransactionAsync();
                var store = new QualityCurrentStoreV1(peer, ScopeEnvironment, "REAL");
                await store.HoldDirectory(family, true, default);
                var row = (await store.Directory(family, null, default))!;
                var cut = QualityPolicyStoreV1.Decode<QualityFamilyCutV1>(row.Body, row.Digest);
                var head = cut.Heads.Single(x => x.FamilyId == a.Task.Context.FamilyId);
                var open = new QualityFamilyObligationV1("SIM-OPEN", "REQUIRED_INSPECTION", "OPEN",
                    head.Ranges, head.Cause, null, []);
                var changed = head with { Revision = head.Revision + 1, PreviousDigest = QualityPolicyRules.Digest(head),
                    State = "OPEN", Obligations = [.. head.Obligations, open] };
                var current = cut with { Revision = cut.Revision + 1,
                    Heads = cut.Heads.Select(x => x == head ? changed : x).ToArray() };
                await store.Append(current, h.User, "SIM-QAP", Guid.NewGuid().ToString("D"),
                    QualityPolicyRules.Digest(current), QualityPolicyEvidenceV1.Encode(open), default);
                await tx.CommitAsync();
            }

            var changes = new List<(string Name, string Reason)>();
            if (rechecked) changes.AddRange([("REVOKE", "IQC_REASSESSMENT_CHANGED"), ("REUSE", "IQC_REASSESSMENT_CHANGED"),
                ("APPROVAL", "IQC_REASSESSMENT_CHANGED"), ("COMMERCIAL", "IQC_REASSESSMENT_CHANGED")]);
            changes.Add(("DECISION", "STOCK_QUALITY_INPUT_CONFLICT"));
            changes.Add(("MAPPING", rechecked ? "QAP_SOURCE_MISMATCH" : "IQC_TASK_BASIS_CHANGED"));
            changes.Add(("MEMBER", rechecked ? "QAP_SOURCE_MISMATCH" : "IQC_TASK_BASIS_CHANGED"));
            changes.Add(("FAMILY", rechecked ? "STALE_FAMILY_PROOF" : "STOCK_QUALITY_INPUT_CONFLICT"));
            foreach (var (name, reason) in changes)
            {
                api.Sales.RequestNo = name;
                var action = await api.Create();
                var plan = await api.Plan(action);
                OnlyRoot(plan, a.Task.StockRoot, 5);
                var frozen = await api.Prepare(action, plan);
                a.Evidence.RevokedAction = name == "REVOKE" ? "REASSESS_VERIFY" : null;
                a.Evidence.RequireFirstNew = name == "REUSE";
                a.Evidence.ReissuedApprovalTask = name == "APPROVAL" ? old.Task.Id : null;
                a.Evidence.ReissuedDecisionTask = name == "DECISION" ? a.Task.Id : null;
                a.Purchase.Professional.IqcEvidence = input =>
                {
                    var leaf = original(input);
                    if (leaf.Part != a.Task.Part) return leaf;
                    if (name == "MAPPING") return leaf with { Mapping = leaf.Mapping with { EffectMapping = map.Domain } };
                    if (name == "COMMERCIAL") return leaf with { Commercial = leaf.Commercial with
                        { ValidTo = leaf.Commercial.ValidTo.AddMinutes(17) } };
                    if (name != "MEMBER") return leaf;
                    var population = leaf.Population.Population;
                    var members = population.Members.Select((m, i) => i == 2 ? m with { Evidence = map.Domain } : m).ToArray();
                    return leaf with { Population = leaf.Population with { Population = population with
                        { Members = members, Membership = QualityPolicyOwnerV1.Membership(members) } } };
                };
                if (name == "FAMILY")
                {
                    race.Publish = OpenObligation;
                    var temporary = await api.Commit(action, frozen, expect: 409);
                    Assert.Null(race.Publish);
                    Assert.Equal(rechecked ? "STALE_FAMILY_PROOF" : "EXPECTED_MISMATCH", temporary.GetProperty("code").GetString());
                    Assert.Equal("CHECK_INPUT", temporary.GetProperty("recovery").GetProperty("action").GetString());
                    Assert.Equal(action, await api.Create());
                }
                var next = await Successor(api, action, frozen);
                var current = await api.Plan(next);
                OnlyRoot(current, b.Task.StockRoot, 5);
                Excluded(current, a.Task.StockRoot, reason);
                await api.Commit(next, await api.Prepare(next, current));
                api.Sales.Start += 5;
                Assert.Equal(api.Sales.Start, await h.Db.Stocks.Where(x => x.Id == api.Sales.Rows[0]).SumAsync(x => x.AllocatedQty));
                a.Evidence.RevokedAction = null;
                a.Evidence.RequireFirstNew = false;
                a.Evidence.ReissuedApprovalTask = a.Evidence.ReissuedDecisionTask = null;
                a.Purchase.Professional.IqcEvidence = original;
            }
            Assert.Equal(1 + changes.Count, (await b.Author.DispositionAsync(b.Task.Id, default)).Uses);
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp1066_R4_frozen_during_specification_review_records_changed_reason()
        {
            var leaves = await SharedLotBoxes("14", "4", 12, new PolicyTime(), true);
            await using var a = leaves.Single(x => x.Task.BaseSlots.Length == 10);
            var b = leaves.Single(x => x != a);
            var h = a.Purchase.H;
            var owner = Specifications(h, a.Professional.Files, "REAL");
            var id = a.Task.Context.Binding.Specification.Id;
            var first = await owner.ReadAsync(id);
            var revise = QualityCommand(first, "REVISE") with { Body = first.Version.Body with { Name = "修订中冻结预留" } };
            await QualityReady(owner, revise);
            await using var api = await PurchaseApi(b, "13", second: a);
            var action = await api.Create();
            var plan = await api.Plan(action);
            OnlyRoot(plan, b.Task.StockRoot, 13);
            Excluded(plan, a.Task.StockRoot, "QUALITY_REQUIREMENTS_INCOMPLETE");
            var frozen = await api.Prepare(action, plan);
            foreach (var actor in new[] { a.Professional.First, a.Professional.Second })
            {
                var reviewer = Specifications(DecisionActor(h, actor), a.Professional.Files, "REAL");
                await reviewer.CommandAsync(QualityCommand(await reviewer.ReadAsync(id), "APPROVE"));
            }
            var next = await Successor(api, action, frozen);
            var current = await api.Plan(next);
            OnlyRoot(current, b.Task.StockRoot, 13);
            Excluded(current, a.Task.StockRoot, "QUALITY_SPEC_SOURCE_UNAVAILABLE");
            await api.Commit(next, await api.Prepare(next, current));
            Assert.Equal(13m, await h.Db.Stocks.Where(x => x.Id == api.Sales.Rows[0]).SumAsync(x => x.AllocatedQty));
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp1066_R4_frozen_other_leaf_recall_and_transient_change()
        {
            var leaves = await SharedLotBoxes();
            await using var a = leaves.Single(x => x.Task.BaseSlots.Length == 10);
            var b = leaves.Single(x => x != a);
            await using var api = await PurchaseApi(b, "17", second: a);
            var action = await api.Create();
            var plan = await api.Plan(action);
            OnlyRoot(plan, b.Task.StockRoot, 17);
            var frozen = await api.Prepare(action, plan);
            api.Controls.Recall = [new(a.Task.StockRoot, "11", "23")];
            var next = await Successor(api, action, frozen);
            var current = await api.Plan(next);
            OnlyRoot(current, b.Task.StockRoot, 17);
            var ready = await api.Prepare(next, current);
            api.Controls.NextRecall = api.Controls.Recall;
            api.Controls.Recall = [new(b.Task.StockRoot, "0", "48")];
            var temporary = await api.Commit(next, ready, expect: 409);
            Assert.Equal("CHECK_INPUT", temporary.GetProperty("recovery").GetProperty("action").GetString());
            Assert.Equal(next, await api.Create());
            Assert.Null(api.Controls.NextRecall);
            await api.Commit(next, ready);
            var h = a.Purchase.H;
            Task<decimal> Allocated() => h.Db.Stocks.Where(x => x.Id == api.Sales.Rows[0]).SumAsync(x => x.AllocatedQty);
            Assert.Equal(17m, await Allocated());

            // 路由换版不改变质量头，原方案也不能再交，须有后继。
            api.Sales.Start = 17;
            api.Sales.RequestNo = "ROUTE";
            var routed = await api.Create();
            var old = await api.Prepare(routed, await api.Plan(routed));
            api.Sales.Selector = "2";
            var changed = await Successor(api, routed, old);
            await api.Commit(changed, await api.Prepare(changed, await api.Plan(changed)));
            Assert.Equal(34m, await Allocated());

            // 选中的大批转为未知后，余量不足以重算出方案。这仍是确定变化，恢复后由后继继续。
            api.Controls.Recall = [];
            api.Sales.Start = 34;
            api.Sales.RequestNo = "SHORT";
            api.Sales.Quantity = "60";
            var large = await api.Create();
            var selected = await api.Plan(large);
            OnlyRoot(selected, a.Task.StockRoot, 60);
            var pending = await api.Prepare(large, selected);
            a.Evidence.ReissuedDecisionTask = a.Task.Id;
            var last = await Successor(api, large, pending);
            var shortage = await api.Plan(last, expect: 409);
            Assert.Equal("STOCK_RESTRICTION_COVERAGE_UNKNOWN", shortage.GetProperty("code").GetString());
            a.Evidence.ReissuedDecisionTask = null;
            await api.Commit(last, await api.Prepare(last, await api.Plan(last)));
            Assert.Equal(94m, await Allocated());
        }

        // 人工选段的批准绑定动作和计划。每次都由另一人签发，状态由模拟来源给出。
        private static RsvApproval ApproveManual(ReservationApi api, Guid action, JsonElement plan,
            ReturnStockSpanV1[] spans, DateTimeOffset until)
        {
            var s = api.Sales;
            var approval = new RsvApproval("approval-1", SimulatedReservationAuthority.Proof("approval"), "1", s.Tenant,
                s.Source.Dimensions.SiteId, s.Source.PolicyDomainRef, action,
                plan.GetProperty("planRef").GetProperty("digest").GetString()!, null,
                RsvRules.Text(RsvRules.Qty(s.Quantity)), RsvRules.SpanDigest(spans),
                plan.GetProperty("selectionPolicyRef").Deserialize<FulfilmentRefV1>(RmaJson)!, s.Selector, s.Scope,
                s.Source.DemandRef, null, SimulatedReservationAuthority.Proof("approver"), s.Validity with { ValidTo = until }, null, null);
            s.Approval = new(approval, Guid.NewGuid(), true, false, false);
            return approval;
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp1066_R5_frozen_legacy_without_controls_always_has_a_successor()
        {
            await using var f = await InspectedBoxes();
            await using var api = await PurchaseApi(f, "5", withControls: false, legacy: true);
            var root = api.Controls.Legacy!.Value;
            var action = await api.Create();
            var plan = await api.Plan(action);
            OnlyRoot(plan, root, 5);
            Assert.DoesNotContain(plan.GetProperty("dependencies").EnumerateArray(), x => x.GetProperty("kind").GetString() == "IQC");
            var frozen = await api.Prepare(action, plan);
            api.Sales.Selector = "2";
            var next = await Successor(api, action, frozen);
            await api.Commit(next, await api.Prepare(next, await api.Plan(next)));

            foreach (var (name, from) in new[] { ("REVOKED", 5m), ("EXPIRED", 10m) })
            {
                api.Sales.RequestNo = name;
                api.Sales.Start = from;
                ReturnStockSpanV1[] manual = [new(root, RsvRules.Text(from), RsvRules.Text(from + 5))];
                action = await api.Create();
                plan = await api.Plan(action, manual: manual);
                var until = DateTimeOffset.UtcNow.AddSeconds(name == "EXPIRED" ? 20 : 3600);
                frozen = await api.Prepare(action, plan, approval: ApproveManual(api, action, plan, manual, until));
                if (name == "REVOKED") api.Sales.Approval = api.Sales.Approval! with { Revoked = true };
                else if (until - DateTimeOffset.UtcNow is { Ticks: > 0 } wait) await Task.Delay(wait + TimeSpan.FromSeconds(1));
                next = await Successor(api, action, frozen);
                plan = await api.Plan(next, manual: manual);
                await api.Commit(next, await api.Prepare(next, plan,
                    approval: ApproveManual(api, next, plan, manual, DateTimeOffset.UtcNow.AddHours(1))));
            }

            api.Sales.RequestNo = "RECALL";
            api.Sales.Start = 15;
            action = await api.Create();
            frozen = await api.Prepare(action, await api.Plan(action));
            api.Sales.Recalled = [new(root, "15", "18")];
            next = await Successor(api, action, frozen);
            plan = await api.Plan(next);
            Assert.Equal((18m, 23m), Assert.Single(plan.GetProperty("selectedSpans").Deserialize<ReturnStockSpanV1[]>(RmaJson)!
                .Select(x => (RsvRules.Qty(x.From), RsvRules.Qty(x.To)))));
            await api.Commit(next, await api.Prepare(next, plan));
            Assert.Equal(20m, await f.Purchase.H.Db.Stocks.Where(x => x.Id == api.Sales.Rows[0]).SumAsync(x => x.AllocatedQty));
            Assert.Equal(1, (await f.Author.DispositionAsync(f.Task.Id, default)).Uses);
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp1066_R5_short_control_gap_keeps_original_and_removed_source_ends_it()
        {
            await using var f = await InspectedBoxes();
            await using var api = await PurchaseApi(f, "5", legacy: true);
            var root = api.Controls.Legacy!.Value;
            async Task<(Guid Action, JsonElement Prepared)> Freeze(string name, decimal start)
            {
                api.Sales.RequestNo = name;
                api.Sales.Start = start;
                var id = await api.Create();
                var plan = await api.Plan(id);
                OnlyRoot(plan, root, 5);
                Assert.Contains(plan.GetProperty("dependencies").EnumerateArray(), x => x.GetProperty("kind").GetString() == "IQC");
                return (id, await api.Prepare(id, plan));
            }
            async Task Gap(Guid id, JsonElement prepared)
            {
                api.Controls.Missing = StockRestrictionKindV1.Recall;
                var temporary = await api.Commit(id, prepared, expect: 409);
                Assert.Equal("CHECK_INPUT", temporary.GetProperty("recovery").GetProperty("action").GetString());
                Assert.Equal(id, await api.Create());
                api.Controls.Missing = null;
            }

            var (action, frozen) = await Freeze("GAP", 0);
            await Gap(action, frozen);
            await api.Commit(action, frozen);

            // 暂缺期间另有真实变化。来源恢复后能比较，才登记确定拒绝。
            (action, frozen) = await Freeze("BOTH", 5);
            api.Sales.Selector = "2";
            await Gap(action, frozen);
            var next = await Successor(api, action, frozen);
            await api.Commit(next, await api.Prepare(next, await api.Plan(next)));

            // 宿主不再接入限制来源，不会自己恢复。
            (action, frozen) = await Freeze("GONE", 10);
            await using var gone = api with { Services = ReservationHost(f, api.Controls, false) };
            next = await Successor(gone, action, frozen);
            await gone.Commit(next, await gone.Prepare(next, await gone.Plan(next)));
            Assert.Equal(15m, await f.Purchase.H.Db.Stocks.Where(x => x.Id == api.Sales.Rows[0]).SumAsync(x => x.AllocatedQty));
            Assert.Equal(1, (await f.Author.DispositionAsync(f.Task.Id, default)).Uses);
        }

        [CurrentPermissionPostgresFact]
        public Task Wp1066_R3_first_inspection_revision_withdrawal_and_successor() => CheckSpecification(false);

        [CurrentPermissionPostgresFact]
        public Task Wp1066_R3_reinspection_revision_withdrawal_and_successor() => CheckSpecification(true);

        private async Task CheckSpecification(bool rechecked)
        {
            var leaves = await SharedLotBoxes("14", "4", 12, new PolicyTime(), true);
            await using var old = leaves.Single(x => x.Task.BaseSlots.Length == 10);
            var good = leaves.Single(x => x != old);
            var h = old.Purchase.H;
            var a = old;
            if (rechecked)
            {
                await ApplyLeafVoid(old, 1, [new("12","120")], [new("0","12")]);
                a = await SignStockCycle(old, [new("1","10","ACCEPTED")]);
                await ApplyIssued(a);
            }
            Assert.NotEqual(a.Task.Context.Binding.Specification, good.Task.Context.Binding.Specification);
            await using var api = await PurchaseApi(good, "13", second: a);
            var action = await api.Create();
            var plan = await api.Plan(action);
            OnlyRoot(plan, good.Task.StockRoot, 13);
            var prepared = await api.Prepare(action, plan);
            var owner = Specifications(h, old.Professional.Files, "REAL");
            var first = await owner.ReadAsync(a.Task.Context.Binding.Specification.Id);
            var revise = QualityCommand(first, "REVISE") with { Body = first.Version.Body with { Name = "新版来料检验规格" } };
            var revised = await QualityApprove(h, old.Professional with { Create = revise }, "REAL");
            Assert.Equal("2", revised.CurrentApproval!.Body.Specification.Version);
            var command = Guid.NewGuid();
            var rejected = await api.Commit(action, prepared, command, 409);
            Assert.Equal("POOL_STALE", rejected.GetProperty("code").GetString());
            Assert.Equal("CREATE_SUCCESSOR", rejected.GetProperty("recovery").GetProperty("action").GetString());
            var result = await api.Call("restore", new { commandKey = command });
            Assert.Equal("REJECTED_FINAL", result.GetProperty("status").GetString());
            Assert.Equal("NO_NEW_EFFECT", result.GetProperty("commitKnowledge").GetString());
            async Task ReserveGood()
            {
                var next = await api.Create();
                Assert.NotEqual(action, next);
                var current = await api.Plan(next);
                OnlyRoot(current, good.Task.StockRoot, 13);
                Excluded(current, a.Task.StockRoot, "QUALITY_SPEC_SOURCE_UNAVAILABLE");
                await api.Commit(next, await api.Prepare(next, current));
            }
            await ReserveGood();
            await owner.CommandAsync(QualityCommand(revised, "WITHDRAW"));
            Assert.Null((await owner.ReadAsync(first.Version.Reference.Id)).CurrentApproval);
            api.Sales.Start = 13;
            api.Sales.RequestNo = "WITHDRAW";
            await ReserveGood();
            Assert.Equal(26m, await h.Db.Stocks.Where(x => x.Id == api.Sales.Rows[0]).SumAsync(x => x.AllocatedQty));
            Assert.Equal(3, (await good.Author.DispositionAsync(good.Task.Id, default)).Uses);
        }

        // 只在读取指定批的规格或任务链时注入来源答复。另一批的规格、政策、候选和实际预留走正常路径。
        private sealed class LeafFailure : DbCommandInterceptor
        {
            internal Guid Specification;
            internal Guid Part;
            internal int FailChainRead;
            internal (string Code, int Status)? Failure;
            internal int Hits;
            public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
                CommandEventData data, InterceptionResult<DbDataReader> result, CancellationToken ct = default)
            {
                if (FailChainRead > 0 && command.CommandText.Contains("FROM cp6_wms_iqc_v1.tasks t LEFT JOIN cp6_wms_iqc_v1.dispositions d") &&
                    command.Parameters.Cast<DbParameter>().Any(p => p.Value is Guid id && id == Part) && --FailChainRead == 0)
                    throw new OrderPriceCorrectionException("IQC_ORIGINAL_UNPROVEN", 503);
                if (Failure is { } failure && command.CommandText.Contains("FROM cp6_quality_specification_v1.versions") &&
                    command.Parameters.Cast<DbParameter>().Any(p => p.Value is Guid id && id == Specification))
                {
                    Hits++;
                    throw new OrderPriceCorrectionException(failure.Code, failure.Status);
                }
                return ValueTask.FromResult(result);
            }
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp1066_R3_leaf_document_unit_and_whole_request_failures()
        {
            var probe = new LeafFailure();
            var leaves = await SharedLotBoxes("14", "4", 12, new PolicyTime(), true, probe);
            await using var a = leaves.Single(x => x.Task.BaseSlots.Length == 10);
            var b = leaves.Single(x => x != a);
            await using var api = await PurchaseApi(a, "17", second: b);
            var action = await api.Create();
            probe.Specification = a.Task.Context.Binding.Specification.Id;
            foreach (var (code, status) in new[] { ("NOT_FOUND_OR_NOT_VISIBLE", 404),
                ("QUALITY_SPEC_ORIGINAL_UNAVAILABLE", 503), ("EXPECTED_MISMATCH", 409), ("OWNER_PROTOCOL_NOT_READY", 409) })
            {
                probe.Failure = (code, status);
                var hits = probe.Hits;
                var error = await api.Plan(action, expect: status);
                Assert.True(probe.Hits > hits);
                if (status == 404) Assert.Equal("RESOURCE_NOT_FOUND", error.GetProperty("message").GetString());
                else Assert.Equal(code, error.GetProperty("code").GetString());
            }
            var failures = new List<string>();
            foreach (var failure in new[] { ("DOCUMENT_NOT_AVAILABLE", 409), ("UOM_PROFILE_CHANGED", 412),
                ("FUTURE_BUSINESS_REASON", 409), ("IQC_ORIGINAL_UNPROVEN", 503) })
            {
                probe.Failure = failure;
                var error = await Record.ExceptionAsync(async () =>
                {
                    var plan = await api.Plan(action);
                    OnlyRoot(plan, b.Task.StockRoot, 17);
                    Excluded(plan, a.Task.StockRoot, failure.Item1);
                });
                if (error != null) failures.Add($"{failure.Item1} {error.Message}");
            }
            Assert.True(failures.Count == 0, string.Join("，", failures));
            probe.Failure = null;
            probe.Part = a.Task.Part;
            probe.FailChainRead = 1;
            var missing = await api.Plan(action);
            OnlyRoot(missing, b.Task.StockRoot, 17);
            Excluded(missing, a.Task.StockRoot, "IQC_ORIGINAL_UNPROVEN");
            probe.FailChainRead = 2;
            var reread = await api.Plan(action, expect: 503);
            Assert.Equal("IQC_ORIGINAL_UNPROVEN", reread.GetProperty("code").GetString());
            probe.Failure = ("DOCUMENT_NOT_AVAILABLE", 409);
            var denied = await api.Plan(action, expect: 409, manual: [new(a.Task.StockRoot, "0", "17")]);
            Assert.Equal("STOCK_RESTRICTION_COVERAGE_UNKNOWN", denied.GetProperty("code").GetString());
            await api.Commit(action, await api.Prepare(action, await api.Plan(action)));
            api.Sales.Start = 17;
            api.Sales.RequestNo = "SHORT";
            api.Sales.Quantity = "32";
            api.Sales.Partial = true;
            probe.Failure = ("UOM_PROFILE_CHANGED", 412);
            var shortfall = await api.Plan(await api.Create(), expect: 409);
            Assert.Equal("STOCK_RESTRICTION_COVERAGE_UNKNOWN", shortfall.GetProperty("code").GetString());
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp1066_R3_legacy_combination_meets_partial_minimum()
        {
            await using var f = Assert.Single(await SubmitMeasuredBatch(await server.CreateIsolatedDatabaseAsync(), "4", true,
                (h, owner) => new StockIqcResultSourceV1(h.Db, owner, ScopeFence(h)), 4, [],
                currentMove: true, policyMinimum: "1", unitsPerBox: 5));
            await GrantAcceptance(f);
            await Decide(f, await Approve(f, await Freeze(f, split: [new("0","4","ACCEPTED")])));
            await ApplyIssued(f);
            await using var api = await PurchaseApi(f, "100", legacy: true, nextLegacy: true, lastQuantity: "30");
            api.Sales.Partial = true;
            api.Sales.Minimum = "60";
            var spans = api.Sales.Spans;
            Assert.Equal(new[] { 30m, 20m, 30m }, spans.Select(RsvRules.Size));
            var action = await api.Create();
            var plan = await api.Plan(action);
            Assert.True(plan.GetProperty("canPrepare").GetBoolean());
            Assert.Equal("40.00000000", plan.GetProperty("unfilledQuantity").GetString());
            var selected = plan.GetProperty("selectedSpans").Deserialize<ReturnStockSpanV1[]>(RmaJson)!;
            Assert.Equal(new[] { spans[0].RootId, spans[2].RootId }, selected.Select(x => x.RootId));
            Assert.Equal(60m, selected.Sum(RsvRules.Size));
            await api.Commit(action, await api.Prepare(action, plan));
            Assert.Equal(1, (await f.Author.DispositionAsync(f.Task.Id, default)).Uses);
            Assert.Equal(60m, await f.Purchase.H.Db.Stocks.Where(x => api.Sales.Rows.Contains(x.Id)).SumAsync(x => x.AllocatedQty));
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp1066_R2_policy_expired_suspended_replaced_both_clocks()
        {
            var clock = new PolicyTime();
            var database = new CommercialWindow();
            var leaves = await SharedLotBoxes("14", "4", 12, clock, database);
            await using var old = leaves.Single(x => x.Task.BaseSlots.Length == 10);
            var good = leaves.Single(x => x != old);
            Assert.NotEqual(old.Task.Policy.Policy, good.Task.Policy.Policy);
            await ApplyLeafVoid(old, 1, [new("12","120")], [new("0","12")]);
            var cycle = await SignStockCycle(old, [new("1","10","ACCEPTED")]);
            await ApplyIssued(cycle);
            await using var api = await PurchaseApi(cycle, "12", second: good);
            var h = old.Purchase.H;
            var first = await api.Create();
            OnlyRoot(await api.Plan(first), old.Task.StockRoot, 12);
            var author = IqcPolicyOwner(h, old.Professional, old.Purchase.Gr);
            var id = old.Task.Policy.Policy!;
            var active = await author.ReadAsync(id.Id, id.Version, null, default);
            var failures = new List<string>();
            async Task Reserve(Guid action, string scenario)
            {
                var error = await Record.ExceptionAsync(async () =>
                {
                    var plan = await api.Plan(action);
                    OnlyRoot(plan, good.Task.StockRoot, 12);
                    await api.Commit(action, await api.Prepare(action, plan));
                });
                if (error != null) failures.Add($"{scenario} {error.Message}");
            }
            database.Expired = clock.Later = true;
            Assert.True(clock.GetUtcNow() >= old.Task.Context.Binding.Scope.Until);
            Assert.True(clock.GetUtcNow() < good.Task.Context.Binding.Scope.Until);
            await Reserve(first, "到期");
            database.Expired = clock.Later = false;
            var suspended = await PolicyStep(author, active, "SUSPEND");
            Assert.Equal("SUSPENDED", suspended.Original.State);
            api.Sales.Start = 12;
            api.Sales.RequestNo = "SUSPEND";
            await Reserve(await api.Create(), "停用");
            var reviewer = IqcPolicyOwner(DecisionActor(h, old.Professional.First), old.Professional, old.Purchase.Gr);
            var setup = new PolicyFixture(old.Professional, old.Policy.Plan, old.Policy.Terms, author, reviewer);
            var next = await PolicyApproved(setup, "POLICY", active.Original.Input, suspended.Reference);
            Assert.Equal(id.Version + 1, (await PolicyStep(author, next, "ACTIVATE")).Reference.Version);
            api.Sales.Start = 24;
            api.Sales.RequestNo = "REPLACE";
            await Reserve(await api.Create(), "换版");
            Assert.True(failures.Count == 0, string.Join("，", failures));
            Assert.Equal(36m, await h.Db.Stocks.Where(x => api.Sales.Rows.Contains(x.Id)).SumAsync(x => x.AllocatedQty));
            Assert.Equal(1, (await cycle.Author.DispositionAsync(cycle.Task.Id, default)).Uses);
            Assert.Equal(4, (await good.Author.DispositionAsync(good.Task.Id, default)).Uses);
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp1066_R2_legacy_only_retry_and_cross_root_shortfall()
        {
            await using var f = Assert.Single(await SubmitMeasuredBatch(await server.CreateIsolatedDatabaseAsync(), "4", true,
                (h, owner) => new StockIqcResultSourceV1(h.Db, owner, ScopeFence(h)), 4, [],
                currentMove: true, policyMinimum: "1", unitsPerBox: 5));
            await GrantAcceptance(f);
            await Decide(f, await Approve(f, await Freeze(f, split: [new("0","4","ACCEPTED")])));
            await ApplyIssued(f);
            await using var api = await PurchaseApi(f, "45", legacy: true, nextLegacy: true);
            var spans = api.Sales.Spans;
            Assert.Equal(new[] { 30m, 20m, 40m }, spans.Select(RsvRules.Size));
            api.Sales.Blocked = [spans[2]];
            var cross = await api.Plan(await api.Create());
            Assert.False(cross.GetProperty("canPrepare").GetBoolean());
            Assert.Equal("CROSS_ROOT_NOT_SUPPORTED", cross.GetProperty("blockingReasons")[0].GetString());
            api.Sales.Blocked = [];
            api.Sales.RequestNo = "LEGACY";
            api.Sales.Start = 45;
            api.Sales.Quantity = "60";
            var action = await api.Create();
            var plan = await api.Plan(action);
            Assert.True(plan.GetProperty("canPrepare").GetBoolean());
            var chosen = plan.GetProperty("selectedSpans").Deserialize<ReturnStockSpanV1[]>(RmaJson)!;
            Assert.Equal(new[] { (spans[0].RootId, 30m), (spans[2].RootId, 30m) },
                chosen.Select(x => (x.RootId, RsvRules.Size(x))));
            await api.Commit(action, await api.Prepare(action, plan));
            Assert.Equal(1, (await f.Author.DispositionAsync(f.Task.Id, default)).Uses);
            foreach (var row in api.Sales.Rows)
                Assert.Equal(row == api.Sales.Rows[1] ? 0m : 30m,
                    await f.Purchase.H.Db.Stocks.Where(x => x.Id == row).Select(x => x.AllocatedQty).SingleAsync());
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp1066_R2_void_on_hand_is_known_unavailable()
        {
            var leaves = await SharedLotBoxes("7", "3", 10, null);
            await using var f = leaves.Single(x => x.Task.BaseSlots.Length == 3);
            var good = leaves.Single(x => x != f);
            await ApplyLeafVoid(f, 1, [], [new("0","30")]);
            await using var api = await PurchaseApi(f, "60", second: good);
            var full = await api.Plan(await api.Create());
            Assert.False(full.GetProperty("canPrepare").GetBoolean());
            Assert.Equal("INSUFFICIENT_ELIGIBLE", full.GetProperty("blockingReasons")[0].GetString());
            api.Sales.Partial = true;
            api.Sales.Start = 60;
            api.Sales.RequestNo = "PARTIAL";
            var action = await api.Create();
            var plan = await api.Plan(action);
            OnlyRoot(plan, good.Task.StockRoot, 40);
            await api.Commit(action, await api.Prepare(action, plan));
            var live = await good.Purchase.H.Db.Stocks.AsNoTracking().SingleAsync(x => x.Id == api.Sales.Rows[0]);
            Assert.Equal(40m, live.AllocatedQty);
            Assert.Equal(1, (await f.Author.DispositionAsync(f.Task.Id, default)).Uses);
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp1066_R2_cross_root_partial_respects_minimum()
        {
            var leaves = await SharedLotBoxes("17", "12", 4, null);
            await using var large = leaves.Single(x => x.Task.BaseSlots.Length == 12);
            var small = leaves.Single(x => x != large);
            await using var api = await PurchaseApi(large, "60", second: small);
            api.Sales.Partial = true;
            api.Sales.Minimum = "50";
            var denied = await api.Plan(await api.Create());
            Assert.Equal("CROSS_ROOT_NOT_SUPPORTED", denied.GetProperty("blockingReasons")[0].GetString());
            api.Sales.Minimum = "40";
            api.Sales.Start = 60;
            api.Sales.RequestNo = "MIN40";
            var action = await api.Create();
            var plan = await api.Plan(action);
            OnlyRoot(plan, large.Task.StockRoot, 48);
            Assert.Equal("12.00000000", plan.GetProperty("unfilledQuantity").GetString());
            await api.Commit(action, await api.Prepare(action, plan));
            Assert.Equal(48m, await large.Purchase.H.Db.Stocks.Where(x => x.Id == api.Sales.Rows[0]).SumAsync(x => x.AllocatedQty));
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp1066_R2_frozen_quality_change_successor_and_lost_reply()
        {
            var leaves = await SharedLotBoxes();
            await using var f = leaves.Single(x => x.Task.BaseSlots.Length == 4);
            var other = leaves.Single(x => x != f);
            await using var api = await PurchaseApi(f, "30", second: other);
            var action = await api.Create();
            var plan = await api.Plan(action);
            OnlyRoot(plan, f.Task.StockRoot, 30);
            var prepared = await api.Prepare(action, plan);
            api.Controls.Missing = StockRestrictionKindV1.Recall;
            var temporary = await api.Commit(action, prepared, expect: 409);
            Assert.Equal("CHECK_INPUT", temporary.GetProperty("recovery").GetProperty("action").GetString());
            Assert.Equal(action, await api.Create());
            api.Controls.Missing = null;
            await ApplyLeafVoid(other, 1, [new("12","120")], [new("0","12")]);
            var key = Guid.NewGuid();
            var stale = await api.Commit(action, prepared, key, 409);
            Assert.Equal("POOL_STALE", stale.GetProperty("code").GetString());
            Assert.Equal("CREATE_SUCCESSOR", stale.GetProperty("recovery").GetProperty("action").GetString());
            var refused = await api.Call("restore", new { commandKey = key });
            Assert.Equal("REJECTED_FINAL", refused.GetProperty("status").GetString());
            Assert.Equal("NO_NEW_EFFECT", refused.GetProperty("commitKnowledge").GetString());
            Assert.Equal(JsonValueKind.Null, refused.GetProperty("stockOperationId").ValueKind);
            var successor = await api.Create();
            Assert.NotEqual(action, successor);
            var next = await api.Plan(successor);
            OnlyRoot(next, f.Task.StockRoot, 30);
            var ready = await api.Prepare(successor, next);
            var command = Guid.NewGuid();
            f.Commit.Armed = true;
            var lost = await api.Commit(successor, ready, command, 503);
            Assert.Equal("LOOKUP_ORIGINAL", lost.GetProperty("recovery").GetProperty("action").GetString());
            var found = await api.Call("restore", new { commandKey = command });
            Assert.Equal("SUCCEEDED", found.GetProperty("status").GetString());
            Assert.Equal(successor, found.GetProperty("actionId").GetGuid());
            Assert.Equal("CREATE_SUCCESSOR", (await api.Commit(action, prepared, key, 409))
                .GetProperty("recovery").GetProperty("action").GetString());
            Assert.Equal(30m, await f.Purchase.H.Db.Stocks.Where(x => x.Id == api.Sales.Rows[0]).SumAsync(x => x.AllocatedQty));
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp1066_R2_last_window_check_reports_reservation_reason()
        {
            var clock = new AbortSecondLeg();
            var leaves = await SharedLotBoxes(clock);
            await using var f = leaves[0];
            await using var api = await PurchaseApi(f, second: leaves[1]);
            var action = await api.Create();
            var ready = await api.Prepare(action, await api.Plan(action));
            // 逐批、写前、两次提交回调之后，最后一次授权等待结束才越窗。
            clock.ExpireAt = 5;
            var late = await api.Commit(action, ready, expect: 409);
            Assert.Equal(0, clock.ExpireAt);
            Assert.Equal("STOCK_RESTRICTION_COVERAGE_UNKNOWN", late.GetProperty("code").GetString());
            Assert.Equal("CHECK_INPUT", late.GetProperty("recovery").GetProperty("action").GetString());
            Assert.Equal(0m, await f.Purchase.H.Db.Stocks.Where(x => x.Id == api.Sales.Rows[0]).SumAsync(x => x.AllocatedQty));
            await api.Commit(action, ready);
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp1066_R1_spent_leaf_not_locked_and_initial_inspection_outlives_commercial_end()
        {
            var clock = new CommercialWindow();
            var locks = new PartLocks();
            var leaves = await SharedLotBoxes(clock, locks);
            await using var fresh = leaves.Single(x => x.Task.BaseSlots.Length == 10);
            var old = leaves.Single(x => x != fresh);
            var pool = await StockPool(fresh);
            var h = fresh.Purchase.H;
            var controls = new SimulatedOtherRestrictions(h, pool, fresh.Task.StockRoot);
            var (grant, _, dimensions) = await ReserveBeforeCorrection(fresh, controls, pool, "119", "120");
            var guard = new StockIqcUseV1(h.Db, ScopeFence(h), old.Author, new SimulatedOtherRestrictions(h, pool, old.Task.StockRoot));
            Assert.Equal("SUCCEEDED", (await ConsumeApprovedSegment(old, guard, dimensions, grant,
                await IssuedForStock(old), "0", "48")).Status);
            Assert.Equal(120m, await h.Db.Stocks.Where(x => x.Id == pool).Select(x => x.PhysicalQty).SingleAsync());
            await using var api = await PurchaseApi(old, second: fresh);
            var action = await api.Create();
            locks.Addresses.Clear();
            clock.TwoHoursLater = true;
            var plan = await api.Plan(action);
            OnlyRoot(plan, fresh.Task.StockRoot, 30);
            var result = await api.Commit(action, await api.Prepare(action, plan));
            var alloc = await api.Draft(result.GetProperty("reservationId").GetGuid(), "ALLOCATE_CLAIM");
            var allocation = await api.Plan(alloc, "1");
            OnlyRoot(allocation, fresh.Task.StockRoot, 30);
            await api.Commit(alloc, await api.Prepare(alloc, allocation));
            Assert.Contains(locks.Addresses, x => x.EndsWith(fresh.Task.Part.ToString("D"), StringComparison.Ordinal));
            Assert.DoesNotContain(locks.Addresses, x => x.EndsWith(old.Task.Part.ToString("D"), StringComparison.Ordinal));
            api.Sales.Start = 30;
            api.Sales.RequestNo = "R2";
            var next = await api.Create();
            clock.TwoHoursLater = false;
            clock.Expired = true;
            Assert.Equal("STOCK_RESTRICTION_COVERAGE_UNKNOWN", (await api.Plan(next, expect: 409)).GetProperty("code").GetString());
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp1066_R1_expired_cycle_excludes_only_its_leaf_and_blocks_partial_when_needed()
        {
            var clock = new CommercialWindow();
            var leaves = await SharedLotBoxes(clock);
            await using var old = leaves.Single(x => x.Task.BaseSlots.Length == 10);
            var good = leaves.Single(x => x != old);
            await ApplyLeafVoid(old, 1, [new("12","120")], [new("0","12")]);
            var cycle = await SignStockCycle(old, [new("1","10","ACCEPTED")]);
            await using var api = await PurchaseApi(cycle, "30", second: good);
            var action = await api.Create();
            OnlyRoot(await api.Plan(action), good.Task.StockRoot, 30);
            await ApplyIssued(cycle);
            clock.TwoHoursLater = true;
            var plan = await api.Plan(action);
            OnlyRoot(plan, good.Task.StockRoot, 30);
            var ready = await api.Prepare(action, plan);
            clock.TwoHoursLater = false;
            var stale = await api.Commit(action, ready, expect: 409);
            Assert.Equal("POOL_STALE", stale.GetProperty("code").GetString());
            Assert.Equal("CREATE_SUCCESSOR", stale.GetProperty("recovery").GetProperty("action").GetString());
            clock.TwoHoursLater = true;
            // 排除根恢复已使原冻结意图确定失效，即使再次越窗也只能走后继。
            var successor = await api.Create();
            Assert.NotEqual(action, successor);
            var current = await api.Prepare(successor, await api.Plan(successor));
            api.Sales.Start = 30;
            api.Sales.RequestNo = "R2";
            api.Sales.Quantity = "60";
            api.Sales.Partial = true;
            var need = await api.Create();
            Assert.Equal("STOCK_RESTRICTION_COVERAGE_UNKNOWN", (await api.Plan(need, expect: 409)).GetProperty("code").GetString());
            await api.Commit(successor, current);
            Assert.Equal(30m, await good.Purchase.H.Db.Stocks.SumAsync(x => x.AllocatedQty));
            Assert.Equal(1, (await cycle.Author.DispositionAsync(cycle.Task.Id, default)).Uses);
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp1066_R1_exempt_and_purchase_in_one_pool_without_external_controls()
        {
            await using var f = await InspectedBoxes();
            await using var api = await PurchaseApi(f, "15", withControls: false, legacy: true);
            var action = await api.Create();
            var plan = await api.Plan(action);
            OnlyRoot(plan, api.Controls.Legacy!.Value, 15);
            var result = await api.Commit(action, await api.Prepare(action, plan));
            var id = result.GetProperty("reservationId").GetGuid();
            var alloc = await api.Draft(id, "ALLOCATE_CLAIM", "15");
            await api.Commit(alloc, await api.Prepare(alloc, await api.Plan(alloc, "1")));
            Assert.Equal("VALID", (await api.Call("read", new { }, id)).GetProperty("current").GetProperty("validity").GetString());
            api.Sales.Start = 15;
            api.Sales.RequestNo = "R2";
            api.Sales.Logical = true;
            var logical = await api.Create();
            var deferred = await api.Commit(logical, await api.Prepare(logical, await api.Plan(logical)));
            var back = await api.Draft(deferred.GetProperty("reservationId").GetGuid(), "BACK_CLAIM", "15");
            var fill = await api.Plan(back, "1");
            OnlyRoot(fill, api.Controls.Legacy.Value, 15);
            await api.Commit(back, await api.Prepare(back, fill));
            api.Sales.Start = 30;
            api.Sales.RequestNo = "R3";
            api.Sales.Logical = false;
            var next = await api.Create();
            Assert.Equal("STOCK_RESTRICTION_COVERAGE_UNKNOWN", (await api.Plan(next, expect: 409)).GetProperty("code").GetString());
            Assert.Equal(1, (await f.Author.DispositionAsync(f.Task.Id, default)).Uses);
        }

        private static DecisionFixture ReservationPeer(DecisionFixture f, CP6Context db)
        {
            var h = f.Purchase.H with { Db = db };
            var (_, _, gr) = Owners(h, db, f.Purchase.Catalog, f.Purchase.Professional);
            var owner = IqcAuthority(h);
            var sequence = new WmsSequenceService(db);
            var inbound = new InboundService(db, sequence, new StockMovementService(db, sequence, owner: owner),
                owner: owner, receiptSources: new([gr])).ReceiptProtocol;
            var family = new IqcFamilyEvidence(h, f.Family.Domain, f.Family.Registration) { AdditionalReader = f.Professional.First };
            foreach (var pair in f.Family.AdditionalLeaves) family.AdditionalLeaves.Add(pair.Key, pair.Value);
            var evidence = new SimulatedIqcObservations(h, f.Professional.Document.Reference) { AdditionalReader = f.Professional.First };
            var qap = IqcPolicyOwner(h, f.Professional, gr, family, new IqcQualityResultReaderV1(db, owner, [evidence]),
                new StockIqcResultSourceV1(db, owner, ScopeFence(h)), new IqcTechnicalProof());
            return f with { Purchase = f.Purchase with { H = h }, Authority = owner,
                Author = new(db, owner, ScopeFence(h), gr, inbound, qap, evidence) };
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp1066_R1_competing_orders_distinct_roots_retry_stale_pool_same_root_never_overspends()
        {
            var leaves = await SharedLotBoxes();
            await using var small = leaves.Single(x => x.Task.BaseSlots.Length == 4);
            var large = leaves.Single(x => x != small);
            await using var db = PeerContext(small);
            await using var one = await PurchaseApi(small, "48", second: large);
            await using var two = await PurchaseApi(ReservationPeer(small, db), "60", second: large);
            two.Sales.Start = 48;
            two.Sales.RequestNo = "R2";
            async Task<(Guid Id, JsonElement Ready)> Prepare(ReservationApi api, Guid root)
            {
                var action = await api.Create();
                var plan = await api.Plan(action);
                OnlyRoot(plan, root, RsvRules.Qty(api.Sales.Quantity));
                return (action, await api.Prepare(action, plan));
            }
            async Task<bool> Attempt(ReservationApi api, (Guid Id, JsonElement Ready) item)
            {
                var services = api.Services;
                var owner = ReservationOwnerV1.ForRequest(services.GetRequiredService<CP6Context>(),
                    services.GetRequiredService<OperationsOwnerV1>(), services.GetRequiredService<StockMovementService>(), services);
                try
                {
                    var result = await owner.ExecuteAsync("commit", item.Id, Guid.NewGuid(),
                        item.Ready.GetProperty("nextCommand").GetProperty("body"), default);
                    Assert.Equal("SUCCEEDED", result.GetProperty("status").GetString());
                    return true;
                }
                catch (CP6.Core.Services.Erp.OrderPriceCorrectionException e) when (e.Message == "POOL_STALE") { return false; }
            }
            var a = await Prepare(one, small.Task.StockRoot);
            var b = await Prepare(two, large.Task.StockRoot);
            var different = await Task.WhenAll(Attempt(one, a), Attempt(two, b));
            // 完整池版本随首次提交推进，另一单沿原协议生成后继并重选同一根。
            if (!different[0]) Assert.True(await Attempt(one, await Prepare(one, small.Task.StockRoot)));
            if (!different[1]) Assert.True(await Attempt(two, await Prepare(two, large.Task.StockRoot)));
            var pool = await StockPool(small);
            Task<decimal> Total() => db.Stocks.Where(x => x.Id == pool).Select(x => x.AllocatedQty).SingleAsync();
            Assert.Equal(108m, await Total());
            one.Sales.Start = 108;
            one.Sales.RequestNo = "R3";
            two.Sales.Start = 148;
            two.Sales.RequestNo = "R4";
            one.Sales.Quantity = two.Sales.Quantity = "40";
            var c = await Prepare(one, large.Task.StockRoot);
            var d = await Prepare(two, large.Task.StockRoot);
            var same = await Task.WhenAll(Attempt(one, c), Attempt(two, d));
            Assert.Single(same, succeeded => succeeded);
            Assert.Equal(148m, await Total());
            var loser = same[0] ? two : one;
            Assert.False((await loser.Plan(await loser.Create())).GetProperty("canPrepare").GetBoolean());
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp1066_http_two_segments_allocate_own_and_protect_remaining_forty()
        {
            var fault = new MissingUse();
            await using var first = await StockBeforeCorrection(fault);
            await ApplyIssued(first);
            await ApplyLeafVoid(first, 1, [new("0","20"), new("40","100")], [new("20","40")]);
            var f = await SignStockCycle(first, P80);
            await ApplyIssued(f);
            await using var api = await PurchaseApi(f);
            var action = await api.Create();
            var root = f.Task.StockRoot;
            f.Evidence.RevokedAction = "FINAL_CURRENT";
            Assert.False((await api.Plan(action)).GetProperty("canPrepare").GetBoolean());
            f.Evidence.RevokedAction = null;
            var plan = await api.Plan(action);
            Assert.Equal("30.00000000", plan.GetProperty("selectedBaseQuantity").GetString());
            Assert.Equal(new[] { (0m,20m), (40m,50m) }, plan.GetProperty("selectedSpans")
                .Deserialize<ReturnStockSpanV1[]>(RmaJson)!.Select(s => (RsvRules.Qty(s.From), RsvRules.Qty(s.To))));
            await api.Plan(action, expect: 422, manual: [new(root, "0", "30")]);
            var prepared = await api.Prepare(action, plan);
            var key = Guid.NewGuid();
            var pool = await StockPool(f);
            var db = f.Purchase.H.Db;
            Task<decimal> Protected() => db.Stocks.AsNoTracking().Where(x => x.Id == pool).Select(x => x.AllocatedQty).SingleAsync();
            Assert.Equal(0m, await Protected());
            // 冻结后新增召回，原方案确定拒绝。召回解除后由后继完成。
            api.Controls.Recall = [new(root, "45", "46")];
            action = await Successor(api, action, prepared);
            api.Controls.Recall = [];
            prepared = await api.Prepare(action, await api.Plan(action));
            fault.Scenario = "SECOND_FAILED";
            Assert.Equal("NO_NEW_EFFECT", (await api.Commit(action, prepared, key, 503)).GetProperty("commitKnowledge").GetString());
            fault.Scenario = null;
            Assert.Equal(0m, await Protected());
            Assert.Equal(1, (await f.Author.DispositionAsync(f.Task.Id, default)).Uses);
            f.Commit.Aborts.Enqueue("40001");
            var result = await api.Commit(action, prepared, key);
            Assert.Equal(1, f.Commit.Aborted);
            Assert.Equal(30m, await Protected());
            var reservation = result.GetProperty("reservationId").GetGuid();
            Assert.Equal("SUCCEEDED", result.GetProperty("status").GetString());
            foreach (var replay in new[] { await api.Commit(action, prepared, key), await api.Commit(action, prepared),
                         await api.Call("restore", new { commandKey = key }) })
                Assert.Equal(result.GetProperty("stockOperationId").GetGuid(), replay.GetProperty("stockOperationId").GetGuid());
            await CheckBoxUse(f, result.GetProperty("stockOperationId").GetGuid(), "RESERVE", new("0","20"), new("40","50"));
            var allocate = await api.Draft(reservation, "ALLOCATE_CLAIM");
            var ready = await api.Prepare(allocate, await api.Plan(allocate, "1"));
            f.Commit.Aborts.Enqueue("40P01");
            f.Commit.Armed = true;
            var allocKey = Guid.NewGuid();
            var lost = await api.Commit(allocate, ready, allocKey, 503);
            Assert.Equal("LOOKUP_ORIGINAL", lost.GetProperty("recovery").GetProperty("action").GetString());
            var allocated = await api.Call("restore", new { commandKey = allocKey });
            Assert.Equal(2, f.Commit.Aborted);
            await CheckBoxUse(f, allocated.GetProperty("stockOperationId").GetGuid(), "ALLOCATE", new("0","20"), new("40","50"));
            Assert.Equal(30m, await Protected());
            var view = await api.Call("read", new { }, reservation);
            Assert.Equal("30.00000000", view.GetProperty("amounts").GetProperty("allocatedUnpicked").GetString());
            Assert.Equal("VALID", view.GetProperty("current").GetProperty("validity").GetString());
            Assert.Equal(3, (await f.Author.DispositionAsync(f.Task.Id, default)).Uses);
            api.Sales.Start = 30;
            api.Sales.RequestNo = "R2";
            api.Sales.Quantity = "50";
            api.Sales.Partial = true;
            var other = await api.Create();
            var remainder = await api.Plan(other);
            Assert.Equal("40.00000000", remainder.GetProperty("plannedGrantedQuantity").GetString());
            await api.Commit(other, await api.Prepare(other, remainder));
            Assert.Equal(70m, await Protected());
            await ApplyLeafVoid(f, 2, [new("0","20"), new("40","50"), new("55","100")],
                [new("20","40"), new("50","55")]);
            Assert.Equal(70m, await Protected());
            Assert.Equal(4, (await f.Author.DispositionAsync(f.Task.Id, default)).Uses);
            Assert.Equal(reservation, (await api.Call("restore", new { commandKey = key })).GetProperty("reservationId").GetGuid());
            api.Sales.Readable = false;
            var hidden = await api.Call("restore", new { commandKey = key }, expect: 404);
            var absent = await api.Call("restore", new { commandKey = Guid.NewGuid() }, expect: 404);
            Assert.Equal(hidden.GetRawText(), absent.GetRawText());
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp1066_http_boxes_logical_back_and_missing_sources()
        {
            await using var f = await InspectedBoxes();
            await using var api = await PurchaseApi(f, "15", logical: true);
            var action = await api.Create();
            var logical = await api.Commit(action, await api.Prepare(action, await api.Plan(action)));
            Assert.Equal(0, api.Controls.Reads);
            var id = logical.GetProperty("reservationId").GetGuid();
            var back = await api.Draft(id, "BACK_CLAIM", "15");
            foreach (var kind in Enum.GetValues<StockRestrictionKindV1>().Where(x => x != StockRestrictionKindV1.Quality))
            {
                api.Controls.Missing = kind;
                var missing = await api.Plan(back, "1", 409);
                Assert.Equal("STOCK_RESTRICTION_COVERAGE_UNKNOWN", missing.GetProperty("code").GetString());
            }
            api.Controls.Missing = null;
            api.Controls.Disclose = false;
            await api.Plan(back, "1", 404);
            api.Controls.Disclose = true;
            var plan = await api.Plan(back, "1");
            var result = await api.Commit(back, await api.Prepare(back, plan));
            await CheckBoxUse(f, result.GetProperty("stockOperationId").GetGuid(), "RESERVE", new QualityRangeV1("0","2"));
            var view = await api.Call("read", new { }, id);
            Assert.Equal("15.00000000", view.GetProperty("amounts").GetProperty("reservedUnallocated").GetString());
            var pool = await StockPool(f);
            var controls = new SimulatedOtherRestrictions(f.Purchase.H, pool, f.Task.StockRoot);
            var reads = new StockOperationsService(f.Purchase.H.Db, f.Authority, null, new StockIqcRestrictionsV1(f.Author, controls));
            Assert.Equal("75.00000000", (await reads.AvailabilityAsync(pool)).FreeForNewClaim);
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp1066_http_expiry_blocks_new_uses_preserves_claim_and_original()
        {
            var clock = new AbortSecondLeg();
            await using var first = await StockBeforeCorrection(clock);
            await ApplyIssued(first);
            await ApplyLeafVoid(first, 1, [new("0","20"), new("40","100")], [new("20","40")]);
            var f = await SignStockCycle(first, P80);
            await ApplyIssued(f);
            await using var api = await PurchaseApi(f);
            var action = await api.Create();
            clock.ExpireAt = 1;
            var expired = await api.Plan(action, expect: 409);
            Assert.Equal("STOCK_RESTRICTION_COVERAGE_UNKNOWN", expired.GetProperty("code").GetString());
            var plan = await api.Plan(action);
            clock.ExpireAt = 1;
            await api.Prepare(action, plan, 409);
            var ready = await api.Prepare(action, plan);
            var key = Guid.NewGuid();
            clock.ExpireAt = 1;
            var blocked = await api.Commit(action, ready, key, 409);
            Assert.Equal("NO_NEW_EFFECT", blocked.GetProperty("commitKnowledge").GetString());
            Assert.Equal("CHECK_INPUT", blocked.GetProperty("recovery").GetProperty("action").GetString());
            Assert.Equal(1, (await f.Author.DispositionAsync(f.Task.Id, default)).Uses);
            var done = await api.Commit(action, ready, key);
            var id = done.GetProperty("reservationId").GetGuid();
            var alloc = await api.Draft(id, "ALLOCATE_CLAIM");
            var allocation = await api.Prepare(alloc, await api.Plan(alloc, "1"));
            // 第一次取批，第二次写前，第三次在原动作和使用已暂存后的外层终检。
            clock.ExpireAt = 3;
            var late = await api.Commit(alloc, allocation, expect: 409);
            Assert.Equal("IQC_CYCLE_EXPIRED", late.GetProperty("code").GetString());
            Assert.Equal(0, clock.ExpireAt);
            clock.ExpireAt = 1;
            var view = await api.Call("read", new { }, id);
            Assert.Equal("UNKNOWN", view.GetProperty("current").GetProperty("validity").GetString());
            Assert.Equal("30.00000000", view.GetProperty("amounts").GetProperty("reservedUnallocated").GetString());
            Assert.Equal(id, (await api.Call("restore", new { commandKey = key })).GetProperty("reservationId").GetGuid());
            Assert.Equal(2, (await f.Author.DispositionAsync(f.Task.Id, default)).Uses);
            await api.Commit(alloc, allocation);
            clock.ExpireAt = 1;
            var reserved = await api.Call("read", new { }, id);
            Assert.Equal("UNKNOWN", reserved.GetProperty("current").GetProperty("validity").GetString());
            Assert.Equal("30.00000000", reserved.GetProperty("amounts").GetProperty("allocatedUnpicked").GetString());

            // 真实四渠道登记、签发、排空和释放。外部模拟只签发独立的释放决定。
            var h = f.Purchase.H;
            foreach (var code in RosterCodes.Concat(new[] { "rsv-release-plan", "rsv-release-commit", "rsv-use-register",
                         "rsv-use-close", "rsv-demand-control" }))
                await EngineeringAction(h, "wms-stock", code);
            var claim = reserved.GetProperty("claimId").GetGuid();
            var provider = new SimulatedDisposition(api.Sales, id, claim);
            var fixture = new Wp1007Fixture(h, ReservationOwnerV1.ForRequest(h.Db, f.Authority,
                api.Services.GetRequiredService<StockMovementService>(), api.Services), api.Sales, api.Sales.Rows, api.Sales.Spans);
            var release = new ReleaseCase(fixture, provider, reserved.GetProperty("requestId").GetGuid(), id, claim);
            var roster = new RosterCase(release, new RosterSource(release, null, null));
            await roster.Sign();
            var live = roster.Live;
            clock.ExpireAt = 1;
            var draft = await live.Draft(live.Ten());
            await live.F.Commit(draft, await live.Freeze(draft, "2"));
            Assert.Equal(1, clock.ExpireAt);
            var released = await api.Call("read", new { }, id);
            Assert.Equal("20.00000000", released.GetProperty("amounts").GetProperty("openBacked").GetString());
            Assert.Equal("UNKNOWN", released.GetProperty("current").GetProperty("validity").GetString());
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp1066_http_shared_pool_multiple_roots_fail_closed_and_unaffected_leaf_survives()
        {
            var leaves = await SharedLotBoxes();
            await using var f = leaves.Single(x => x.Task.BaseSlots.Length == 10);
            var other = leaves.Single(x => x.Task.BaseSlots.Length == 4);
            await using var api = await PurchaseApi(other, "60", second: f);
            var action = await api.Create();
            var plan = await api.Plan(action);
            // 48 件尾数不够时，同批号的下一根有完整 120 件，可以单独满足。
            Assert.True(plan.GetProperty("canPrepare").GetBoolean());
            Assert.Equal(f.Task.StockRoot, Assert.Single(plan.GetProperty("selectedSpans").EnumerateArray()).GetProperty("rootId").GetGuid());
            api.Sales.Start = 60;
            api.Sales.RequestNo = "CROSS";
            api.Sales.Quantity = "130";
            api.Sales.Ceiling = "130";
            var cross = await api.Plan(await api.Create());
            Assert.False(cross.GetProperty("canPrepare").GetBoolean());
            Assert.Equal("CROSS_ROOT_NOT_SUPPORTED", Assert.Single(cross.GetProperty("blockingReasons").EnumerateArray()).GetString());
            await ApplyLeafVoid(f, 1, [new("0","20"), new("25","120")], [new("20","25")]);
            api.Sales.Start = 190;
            api.Sales.RequestNo = "R2";
            api.Sales.Quantity = "10";
            var another = await api.Create();
            var after = await api.Plan(another);
            Assert.Equal(other.Task.StockRoot, after.GetProperty("selectedSpans")[0].GetProperty("rootId").GetGuid());
            await api.Commit(another, await api.Prepare(another, after));
            Assert.Equal(1, (await f.Author.DispositionAsync(f.Task.Id, default)).Uses);
            Assert.Equal(2, (await other.Author.DispositionAsync(other.Task.Id, default)).Uses);
        }

        [CurrentPermissionPostgresFact]
        public async Task Wp1066_http_plain_member_ninety_no_hole_and_no_production_fallback()
        {
            await using var f = await StockBeforeCorrection();
            await ApplyIssued(f);
            await using var missing = await PurchaseApi(f, withControls: false);
            var action = await missing.Create();
            var refused = await missing.Plan(action, expect: 409);
            Assert.Equal("STOCK_RESTRICTION_COVERAGE_UNKNOWN", refused.GetProperty("code").GetString());
            await using var api = await PurchaseApi(f);
            // 缺源及正常装配必须引用同一请求原件，包括有效窗口。
            api.Sales.End = missing.Sales.End;
            Assert.Equal(missing.Sales.Reference, api.Sales.Reference);
            var db = f.Purchase.H.Db;
            var suffix = Guid.NewGuid().ToString("N")[..10];
            var group = "rsv_iqc_group_" + suffix;
            var member = "rsv_iqc_member_" + suffix;
            await db.Database.OpenConnectionAsync();
            async Task Sql(string sql)
            {
                await using var command = db.Database.GetDbConnection().CreateCommand();
                command.CommandText = sql;
                await command.ExecuteNonQueryAsync();
            }
            var graph = OperationsOwnerV1.GraphTableNames(db, OperationsOwnerV1.Stock, true);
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
                        EXECUTE format('GRANT SELECT,MAINTAIN ON ALL TABLES IN SCHEMA %I TO {group}',s);
                        EXECUTE format('GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA %I TO {group}',s);
                        EXECUTE format('GRANT USAGE ON ALL SEQUENCES IN SCHEMA %I TO {group}',s);
                    END LOOP;
                END $test$;
                GRANT UPDATE ON {string.Join(",", graph.Business)},cp6_platform_admin_guard_v1.root,
                    cp6_scope_authorization_v1.fences,public."T_WmsSequence" TO {group};
                GRANT INSERT ON {string.Join(",", StockProfileRegistryV1.PostingTables)},public."T_WmsSequence",
                    public."T_StockTransaction",cp6_main_owner_v1.operations,cp6_inbound_receipt_v1.source_roots,
                    cp6_quality_policy_v1.task_contexts,cp6_quality_policy_v1.effect_uses,cp6_wms_iqc_v1.effect_uses,
                    cp6_stock_return_v1.movement_sequences TO {group};
                GRANT INSERT,UPDATE ON cp6_reservation_v1.entries,cp6_reservation_v1.commands,
                    cp6_reservation_v1.demand_map,cp6_reservation_v1.outbox TO {group};
                """);
            try
            {
                await Sql($"SET ROLE {member}");
                Assert.Equal(action, await api.Create());
                var plan = await api.Plan(action);
                var key = Guid.NewGuid();
                var result = await api.Commit(action, await api.Prepare(action, plan), key);
                Assert.Equal("SUCCEEDED", result.GetProperty("status").GetString());
                var pool = await StockPool(f);
                var controls = new SimulatedOtherRestrictions(f.Purchase.H, pool, f.Task.StockRoot);
                var reads = new StockOperationsService(db, f.Authority, null, new StockIqcRestrictionsV1(f.Author, controls));
                Assert.Equal("60.00000000", (await reads.AvailabilityAsync(pool)).FreeForNewClaim);
                var absent = await api.Call("restore", new { commandKey = Guid.NewGuid() }, expect: 404);
                await Sql($"RESET ROLE; REVOKE {group} FROM {member}; SET ROLE {member}");
                var hidden = await api.Call("restore", new { commandKey = key }, expect: 404);
                Assert.Equal(absent.GetRawText(), hidden.GetRawText());
            }
            finally { await Sql("RESET ROLE"); }
        }
    }
}
