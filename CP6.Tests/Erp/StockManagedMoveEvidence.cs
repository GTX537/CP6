using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.Reservations;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.Reservations.RsvRules;
using Cap = CP6.Core.Services.Wms.CapacityOccupancyStoreV1;
using Formal = CP6.Core.Services.Wms.RmaFormalStoreV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    public sealed partial class PurchaseReceiptAdmissionPostgreSqlTests
    {
        private static async Task<StockCapacityProofV1> MoveCapacityAsync(Harness h, StockPostingAuthorityV1 plan,
            StockPostingLineEffectV1[] effects, bool metered)
        {
            var places = plan.Lines.SelectMany(l => l.Places).DistinctBy(p => p.Location).ToArray();
            var locations = await h.Db.Locations.AsNoTracking().Where(l => !l.IsDeleted).ToArrayAsync();
            var sets = new Dictionary<Guid, StockCapacitySetV1>();
            var metrics = new Dictionary<Guid, Cap.Domain>();
            var opening = new List<Cap.Share>();
            var heads = new Dictionary<Cap.Domain, Cap.Snapshot>();
            var limit = GroupRef("WMS-MASTER-01");
            if (metered)
            {
                foreach (var p in places) metrics.Add(p.Location, Mass(p.Warehouse, p.Location));
                await using var tx = await h.Db.Database.BeginTransactionAsync();
                var store = await Cap.Open(h.Db, new(ScopeEnvironment, "PRODUCTION", null), metrics.Values);
                foreach (var e in effects.Where(e => e.From.Kind == "LOCATION"))
                foreach (var span in e.Spans)
                {
                    var domain = metrics[e.From.Location!.Value];
                    var fact = plan.Lines.Single(l => l.LineKey == e.LineKey);
                    var total = await h.Db.Stocks.AsNoTracking().Where(s => !s.IsDeleted &&
                        s.ProductCd == fact.ProductCode && s.LotNo == fact.LotCode).SumAsync(s => s.PhysicalQty);
                    var share = Opening(new(span.RootId, Text(0), Text(total)), e.Unit, 1);
                    opening.Add(share);
                    await store.Register(new("SIMULATED-OPENING", Guid.NewGuid().ToString("D")), domain, share,
                        new((await store.Read(domain)).Revision, Text(1000), limit));
                }
                foreach (var d in metrics.Values) heads.Add(d, await store.Read(d));
                await tx.CommitAsync();
            }
            foreach (var p in places)
            {
                var location = locations.Single(l => l.Id == p.Location);
                while (!sets.ContainsKey(location.Id))
                {
                    var parent = string.IsNullOrEmpty(location.ParentLocationCd) ? null :
                        locations.Single(l => l.WarehouseCd == location.WarehouseCd && l.LocationCd == location.ParentLocationCd);
                    StockCapacityMetricV1[] mapping = metrics.TryGetValue(location.Id, out var d)
                        ? [Metric(d, new(heads[d].Revision, Text(1000), limit))] : [];
                    sets.Add(location.Id, MetricSet(p.Warehouse, location.Id, parent?.Id, mapping));
                    if (parent == null) break;
                    location = parent;
                }
            }
            var legs = new List<StockCapacityLegV1>();
            foreach (var e in effects)
            {
                if (e.From.Location is { } from) legs.Add(ApprovedLeg(e, "FROM", metrics.GetValueOrDefault(from), 1, [.. opening]));
                if (e.To.Location is { } to) legs.Add(ApprovedLeg(e, "TO", metrics.GetValueOrDefault(to), 1));
            }
            return new(GroupRef(plan.Canonical.Producer), [.. sets.Values], [.. legs]);
        }

        private static async Task<ManagedCase> PrepareMoveAsync(MoveFixture fixture, StockPostingAuthorityV1 original,
            MoveClaim? claims = null, bool isolate = false, bool metered = false,
            StockMoveTransitV1[]? transit = null, StockPostingAuthorityV1? dispatched = null,
            IqcInspectionOwnerV1? inspection = null, Func<ManagedSource, StockPostingAuthorityV1, Task>? transfer = null)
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
            var proof = await MoveCapacityAsync(h, original, effects, metered);
            var plan = Declare(original, proof);
            var capacity = new SimulatedCapacity(plan);
            await capacity.Publish(db, proof);
            var quantity = new SimulatedQuantitySource { Producer = plan.Canonical.Producer, CapacityGroups = capacity };
            quantity.Plans.Add(plan.Intent.Id, plan);
            if (dispatched != null) quantity.Plans.Add(dispatched.Intent.Id, dispatched);
            var registration = new StockMoveRegistrationV1(plan.Intent, plan.Canonical, new(quantity.Producer,
                plan.Manifest.Parent.ExecutionKey), plan.Manifest.PostingKind, plan.Manifest.Scope, plan.Authority,
                isolate ? "ISOLATE" : "MOVE", "PRODUCTION", transit);
            RosterCase? roster = null;
            RsvRosterRecord? signed = null;
            StockMoveGrantV1[] grants = [];
            if (claims != null)
            {
                var selection = new SimulatedMoveSource(claims.A, claims.B)
                    { Stage = new(plan.Manifest.PostingKind, effects, claims.Inputs) };
                var move = new MoveCase(claims.A, claims.B, selection, claims.Inputs, quantity, plan.Intent);
                roster = new(claims.A, new(claims.A, move, null));
                signed = await roster.Sign();
                if (transfer != null)
                    await transfer(new ManagedSource(quantity, inspection ?? iqc, registration, roster.At(db).Authority)
                        { Signed = signed }, plan);
                else
                {
                    var native = roster.Live.F;
                    var uses = new List<JsonElement>();
                    foreach (var input in claims.Inputs) uses.Add(await native.Call("use", input));
                    var batch = move.Batch([.. uses]);
                    var prepared = await native.Call("usePrepare", batch);
                    Assert.Equal(prepared.GetProperty("groupDigest").GetString(),
                        (await native.Call("useProtect", batch)).GetProperty("groupDigest").GetString());
                }
                SourceUnknown(move);
                grants = await actor.ExecuteAsync(OperationsOwnerV1.Stock, "query", false, async (reader, ct) =>
                {
                    var issued = await quantity.ReadPlanAsync(db, reader, plan.Intent, ct);
                    var address = StockPostingProviderV1.Validate(db, reader, quantity, plan.Intent, issued!);
                    return await StockMoveBatchV1.GrantsAsync(db, reader, issued!, address, effects, registration, ct);
                }, default);
            }
            var source = new ManagedSource(quantity, inspection ?? iqc, registration, roster?.At(db).Authority ?? new ReservationAuthorityV1([]))
                { Signed = signed };
            var key = StockMoveBatchV1.Key(plan, registration, proof, grants);
            var segments = StockMoveBatchV1.Segments(plan, effects, registration);
            FulfilmentRefV1 RefFor(string id) => SimulatedDisposition.Reference("SIMULATED-MOVE", id);
            await source.Warehouses.Issue(db, key, StockMoveBatchV1.Places(plan, proof).Select(p =>
                new StockMoveWarehouseV1(p, RefFor("mapping"), RefFor("enabled"), RefFor("ancestor"), "NOT_APPLICABLE", null)).ToArray());
            var restriction = RefFor("purpose-only");
            var release = segments.Select(s => new StockMoveReleaseV1(s, "PRODUCTION", "AUTHORIZED",
                RefFor("technical-revision"), RefFor("delegation"), Enum.GetValues<StockRestrictionKindV1>().Select(k =>
                    isolate && k == StockRestrictionKindV1.Technical
                        ? new StockMoveCoverageV1(k, RefFor(k.ToString()), "CARRY_ONLY", restriction)
                        : new StockMoveCoverageV1(k, RefFor(k.ToString()), "CLEAR", null)).ToArray())).ToArray();
            await source.Release.Issue(db, key, release);
            await source.Isolation.Issue(db, key, isolate ? segments.Select(s =>
                new StockMoveIsolationV1(s, restriction, s.To.Location!.Value, "ISOLATE")).ToArray() : []);
            var routes = new List<StockMoveRouteV1>();
            foreach (var s in segments.Where(s => s.FromSite != s.ToSite))
            {
                routes.Add(new(s, null));
                foreach (var g in grants.Where(g => g.Line == s.Line && g.Selected.Any(range => Overlap(range, s.Span))))
                    routes.Add(new(s, g));
            }
            await source.Routes.Issue(db, key, [.. routes]);
            return new(fixture, source, stock, actor, plan, proof, roster);
        }

        private static async Task<ManagedCase> SingleAsync(MoveFixture f, string code = "MV-B", bool other = false,
            bool claim = false, bool isolate = false, bool metered = false)
        {
            var birth = await BirthAsync(f, Assert.Single(f.Roots));
            var target = await TargetAsync(f, code, other);
            var protection = claim ? await ClaimsAsync(f) : null;
            var row = new MoveRow(birth, birth.Places.Single(), target, [new(f.Roots[0], "0", "20")],
                protection == null ? [] : Retained(protection));
            return await PrepareMoveAsync(f, await MovePlanAsync(f, [row], protection), protection, isolate, metered);
        }

        private static async Task<string> FootprintAsync(Harness h)
        {
            var db = h.Db;
            var balances = await db.Stocks.AsNoTracking().OrderBy(s => s.Id).Select(s =>
                new { s.Id, s.PhysicalQty, s.AvailableQty, s.AllocatedQty, s.RowVersion, s.RecallFlag, s.QcStatus }).ToArrayAsync();
            var counts = await db.Database.SqlQueryRaw<string>("""
                SELECT concat_ws('/',
                    (SELECT count(*) FROM public."T_StockTransaction"),
                    (SELECT count(*) FROM cp6_stock_return_v1.movement_sequences),
                    (SELECT count(*) FROM cp6_stock_posting_v1.root_identities),
                    (SELECT count(*) FROM cp6_stock_posting_v1.root_legs),
                    (SELECT count(*) FROM cp6_stock_posting_v1.claim_spends),
                    (SELECT count(*) FROM cp6_stock_posting_v1.aliases),
                    (SELECT count(*) FROM cp6_stock_posting_v1.command_keys),
                    (SELECT count(*) FROM cp6_stock_posting_v1.control_ranges),
                    (SELECT count(*) FROM cp6_operations_owner_v1.department_mappings),
                    (SELECT count(*) FROM cp6_stock_posting_v1.line_effects),
                    (SELECT count(*) FROM cp6_main_owner_v1.operations),
                    (SELECT count(*) FROM cp6_reservation_v1.entries),
                    (SELECT count(*) FROM cp6_reservation_v1.commands),
                    (SELECT sum(physical) FROM cp6_capacity_v1.domains),
                    (SELECT sum(unreceived) FROM cp6_capacity_v1.domains)) AS "Value"
                """).SingleAsync();
            return Formal.Digest(new { balances, counts, receipts = await Totals(h), capacity = await CapacityFootprint(h) });
        }

        private static async Task<OrderPriceCorrectionException> NoChangeAsync(ManagedCase c, Func<Task>? call = null)
        {
            var before = await FootprintAsync(c.H);
            var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(call ?? (() => c.Post()));
            Assert.Equal(before, await FootprintAsync(c.H));
            return error;
        }

        private static async Task<JsonElement> EvidenceAsync(ManagedCase c, ReturnStockResponseV1 result)
        {
            Assert.Equal("SUCCEEDED", result.Status);
            var data = await c.H.Db.Database.SqlQuery<byte[]>($"""
                SELECT original_intent AS "Value" FROM cp6_stock_posting_v1.results
                WHERE tenant_id={c.H.Tenant} AND terminal_id={result.OperationId}
                """).SingleAsync();
            var original = JsonSerializer.Deserialize<JsonElement>(data, Formal.Json);
            Assert.Equal(c.Plan.Intent.Id, original.GetProperty("intent").GetProperty("id").GetGuid());
            Assert.True(original.TryGetProperty("capacityGroup", out _));
            var evidence = original.GetProperty("moveAdmission");
            Assert.Equal(c.Plan.Scope.Mode, evidence.GetProperty("key").GetProperty("mode").GetString());
            Assert.True(evidence.GetProperty("quality").GetArrayLength() > 0);
            return original;
        }
    }
}
