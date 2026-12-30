using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.Reservations;
using CP6.Core.Services.Wms.StockKernel;
using CP6.WebApi.Controllers.Wms;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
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
            internal int Reads;
            public async Task<RsvEvidence?> ResolveAsync(CP6Context db, OperationsAccessV1 actor, FulfilmentRefV1 reference,
                string operation, FulfilmentRefV1? approval, bool write, CancellationToken ct)
            {
                var e = await sales.ResolveAsync(db, actor, reference, operation, approval, write, ct);
                return e == null ? null : e with { Eligibility = e.Eligibility.Select(x => x with { Quality = "PENDING" }).ToArray() };
            }

            private bool Owns(CP6Context db, OperationsAccessV1 actor) => ReferenceEquals(db, h.Db) && actor.OwnsContext(db) &&
                actor.ActorId == h.User && db.CurrentTenantId == h.Tenant && db.Database.CurrentTransaction != null;
            public Task<bool> CanUseAsync(CP6Context db, OperationsAccessV1 actor, StockRequestedUseV1 use, Guid[] pools,
                CancellationToken ct) => Task.FromResult(Owns(db, actor) && pools.All(sales.Rows.Contains) &&
                    use.Action is "RESERVE" or "ALLOCATE" && use.PurposeRef == sales.Source.Dimensions.OriginPurposeRef &&
                    use.DemandRef == sales.Source.DemandRef && use.TechnicalRequirementRef == sales.Source.Dimensions.TechnicalIdentity.RevisionRef);

            public Task<bool> CanDiscloseAsync(CP6Context db, OperationsAccessV1 actor, StockNativeSourceHeadV1 source,
                CancellationToken ct) => Task.FromResult(Owns(db, actor) && Disclose && source.NativeRef.Owner == "SIM-EXTERNAL");

            public async Task<StockRestrictionCoverageV1[]> ReadAsync(CP6Context db, OperationsAccessV1 actor,
                StockAvailabilityQuestionV1 question, StockCommittedCutV1 cut, CancellationToken ct)
            {
                if (question.RequestedUse is not { } use || !await CanUseAsync(db, actor, use, [question.PoolId], ct)) return [];
                Reads++;
                _ = cut.For(db);
                return Enum.GetValues<StockRestrictionKindV1>().Where(k => k != StockRestrictionKindV1.Quality && k != Missing)
                    .Select(k =>
                    {
                        ReturnStockSpanV1[] spans = k == StockRestrictionKindV1.Recall ? Recall : [];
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

            internal Task<JsonElement> Prepare(Guid action, JsonElement plan, int expect = 200) =>
                Call("prepare", new { planRef = plan.GetProperty("planRef"), expectedActionRevision = "1",
                    manualSelectionApproval = (object?)null, reason = "隔离验收" }, action, expect: expect);

            internal Task<JsonElement> Commit(Guid action, JsonElement prepared, Guid? key = null, int expect = 200) =>
                Call("commit", prepared.GetProperty("nextCommand").GetProperty("body"), action, key, expect);
        }

        private static async Task<ReservationApi> PurchaseApi(DecisionFixture f, string quantity = "30",
            bool logical = false, bool withControls = true, DecisionFixture? second = null)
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
            var sales = new SimulatedReservationAuthority(h, dimensions, warehouse.Id,
                spans, roots.Select(_ => pool).ToArray())
                { Mode = "REAL", Product = product, Quantity = quantity, Logical = logical };
            var inputs = new ReservationInputs(h, sales);
            var services = new ServiceCollection().AddSingleton(h.Db).AddSingleton(f.Authority)
                .AddSingleton(new StockMovementService(h.Db, new WmsSequenceService(h.Db), owner: f.Authority))
                .AddSingleton(ScopeFence(h)).AddSingleton<IReservationAuthorityV1>(inputs);
            IqcInspectionOwnerV1.Register(services);
            services.AddSingleton(f.Author);
            if (withControls) services.AddSingleton<IStockNonQualityRestrictionsV1>(inputs);
            return new(services.BuildServiceProvider(), sales, inputs);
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
            api.Controls.Recall = [new(root, "45", "46")];
            await api.Commit(action, prepared, key, 409);
            api.Controls.Recall = [];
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
            Assert.False(plan.GetProperty("canPrepare").GetBoolean());
            await ApplyLeafVoid(f, 1, [new("0","20"), new("25","120")], [new("20","25")]);
            api.Sales.Start = 60;
            api.Sales.RequestNo = "R2";
            api.Sales.Quantity = "30";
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
