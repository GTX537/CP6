using System.Globalization;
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
        // 仅在本用例的隔离库模拟四个专业签发者。版本、空集与撤销也由同一行的写门保护。
        private sealed record SignedRow(byte[] Body, string Writer, bool Revoked);
        private sealed class SimulatedMoveBook<T>(string name) : IStockMoveSourceV1<T>
        {
            public string Owner => name;
            internal Func<StockMovePhaseV1, StockMoveDocumentV1<T>, StockMoveDocumentV1<T>>? Change;
            internal Func<CP6Context, StockMovePhaseV1, Task>? Before;
            internal bool Readable = true;
            internal string? WriterOverride;
            internal readonly List<StockCommittedCutV1> Cuts = [];
            internal async Task Issue(CP6Context db, StockMoveKeyV1 key, T[] members)
            {
                var document = new StockMoveDocumentV1<T>(key, [name + "/" + key.Registration.Intent.Id.ToString("D")],
                    members, DateTimeOffset.UnixEpoch, DateTimeOffset.UtcNow.AddDays(1), "ACTIVE",
                    SimulatedDisposition.Reference(name, "REVISION"));
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO public.wp1060_move_proofs(tenant,intent,owner,body)
                    VALUES({db.CurrentTenantId},{key.Registration.Intent.Id},{name},{Formal.Encode(document)})
                    """);
            }

            public async Task<StockMoveReadV1<T>?> ReadAsync(CP6Context db, OperationsAccessV1 actor, StockMoveKeyV1 key,
                StockMovePhaseV1 phase, string[] heldKeys, StockCommittedCutV1? cut, CancellationToken ct)
            {
                if (Before != null) await Before(db, phase);
                if (cut != null) Cuts.Add(cut);
                var sql = """
                    SELECT body AS "Body",writer::text AS "Writer",revoked AS "Revoked"
                    FROM public.wp1060_move_proofs WHERE tenant={0} AND intent={1} AND owner={2}
                    """;
                if (phase == StockMovePhaseV1.Hold) sql += " FOR UPDATE";
                var row = (await db.Database.SqlQueryRaw<SignedRow>(sql, db.CurrentTenantId, key.Registration.Intent.Id, name)
                    .ToArrayAsync(ct)).SingleOrDefault();
                if (row == null || row.Revoked) return null;
                var doc = JsonSerializer.Deserialize<StockMoveDocumentV1<T>>(row.Body, Formal.Json)!;
                if (phase != StockMovePhaseV1.Locate && !heldKeys.SequenceEqual(doc.Keys)) return null;
                doc = Change?.Invoke(phase, doc) ?? doc;
                var original = new FulfilmentRefV1(name, key.Registration.Intent.Id.ToString("D"), "1", Formal.Digest(doc));
                return new(new(db.CurrentTenantId, actor.ActorId, ScopeEnvironment, "REAL", db.Database.CurrentTransaction!),
                    Readable, new(doc, original, original, WriterOverride ?? row.Writer));
            }
        }

        private sealed class ManagedSource(SimulatedQuantitySource quantity, IqcInspectionOwnerV1 iqc,
            StockMoveRegistrationV1 registration, IReservationDispositionAuthorityV1 authority)
            : IStockMoveOwnerV1, IReservationUseParticipantV1
        {
            internal readonly SimulatedMoveBook<StockMoveWarehouseV1> Warehouses = new("SIMULATED-WAREHOUSE");
            internal readonly SimulatedMoveBook<StockMoveRouteV1> Routes = new("SIMULATED-ROUTE");
            internal readonly SimulatedMoveBook<StockMoveIsolationV1> Isolation = new("SIMULATED-ISOLATION");
            internal readonly SimulatedMoveBook<StockMoveReleaseV1> Release = new("SIMULATED-RELEASE");
            internal StockMoveRegistrationV1? Registration = registration;
            internal RsvRosterRecord? Signed;
            internal StockMoveSourcesV1? Override;
            internal SimulatedQuantitySource Quantity => quantity;
            public IReservationDispositionAuthorityV1 ReservationAuthority => authority;
            public IqcInspectionOwnerV1 Purchase => iqc;
            public StockMoveSourcesV1 Sources => Override ?? new([Warehouses], [Routes], [Isolation], [Release]);
            public string Producer => quantity.Producer;
            public IStockCapacityGroupSourceV1? CapacityGroups => quantity.CapacityGroups;

            public Task<StockMoveRegistrationV1?> RegistrationAsync(CP6Context db, OperationsAccessV1 access,
                ReturnStockPlanRefV1 intent, CancellationToken ct) => Task.FromResult(Registration);
            public Task<StockPostingAuthorityV1?> ReadPlanAsync(CP6Context db, OperationsAccessV1 access,
                ReturnStockPlanRefV1 intent, CancellationToken ct) => quantity.ReadPlanAsync(db, access, intent, ct);
            public Task<StockPostingAuthorityV1?> HoldCurrentAsync(CP6Context db, OperationsAccessV1 access,
                ReturnStockPlanRefV1 intent, CancellationToken ct) => quantity.HoldCurrentAsync(db, access, intent, ct);
            public Task<StockSourceRejectionV1?> HoldFinalRejectionAsync(CP6Context db, OperationsAccessV1 access,
                StockPostingAuthorityV1 plan, CancellationToken ct) => quantity.HoldFinalRejectionAsync(db, access, plan, ct);
            public Task<StockSourceClosureV1?> HoldClosureAsync(CP6Context db, OperationsAccessV1 actor,
                ReturnStockPlanRefV1 intent, FulfilmentRefV1 decision, CancellationToken ct) =>
                quantity.HoldClosureAsync(db, actor, intent, decision, ct);
            public Task<bool> CanReadOriginalAsync(CP6Context db, OperationsAccessV1 reader,
                StockPostingOriginalV1 original, CancellationToken ct) => quantity.CanReadOriginalAsync(db, reader, original, ct);
            public Task RequireFinalAsync(CP6Context db, OperationsAccessV1 access, StockPostingAuthorityV1 plan,
                ReturnStockResponseV1 result, CancellationToken ct) => quantity.RequireFinalAsync(db, access, plan, result, ct);
        }

        private sealed record ManagedCase(MoveFixture Fixture, ManagedSource Source, StockMovementService Stock,
            OperationsOwnerV1 Owner, StockPostingAuthorityV1 Plan, StockCapacityProofV1 Proof, RosterCase? Roster)
        {
            internal Harness H => Fixture.H;
            internal Task<ReturnStockResponseV1> Post() => Stock.PostManagedMoveAsync(Source, Plan.Intent, Plan.Intent.Id, default);
            internal Task<ReturnStockResponseV1> Recover(Guid command) => Owner.ExecuteAsync(OperationsOwnerV1.Stock, "query", false,
                (a, t) => Stock.ReadSourceCommandWithinOwnerAsync(a, Source, command, t), default);
        }

        private sealed record MoveRow(StockPostingLineAuthorityV1 Birth, StockPostingPlaceAuthorityV1? From,
            StockPostingPlaceAuthorityV1? To, ReturnStockSpanV1[] Spans, StockPostingClaimV1[]? Claims = null);
        private sealed record MoveClaim(ReleaseCase A, ReleaseCase B, RsvUseInput[] Inputs);
        private static async Task<StockPostingLineAuthorityV1> BirthAsync(MoveFixture f, Guid root)
        {
            var h = f.H;
            var birth = await h.Db.Database.SqlQuery<BirthLine>($"""
                SELECT b.root_id AS "Root",r.original_intent AS "Original",b.line_key AS "Part"
                FROM cp6_stock_posting_v1.root_identities b JOIN cp6_stock_posting_v1.results r
                ON (b.tenant_id,b.terminal_owner,b.terminal_id)=(r.tenant_id,r.owner,r.terminal_id)
                WHERE b.tenant_id={h.Tenant} AND b.root_id={root}
                """).SingleAsync();
            using var doc = JsonDocument.Parse(birth.Original);
            return doc.RootElement.GetProperty("lines").Deserialize<StockPostingLineAuthorityV1[]>(Formal.Json)!
                .Single(l => l.LineKey == birth.Part);
        }

        private static async Task<StockPostingPlaceAuthorityV1> TargetAsync(MoveFixture f, string code,
            bool otherWarehouse = false, Guid? site = null, string? parent = null)
        {
            var db = f.H.Db;
            var original = (await BirthAsync(f, f.Roots[0])).Places.Single();
            var warehouse = await db.Warehouses.AsNoTracking().SingleAsync(w => w.Id == original.Warehouse);
            if (otherWarehouse)
            {
                warehouse = new() { WarehouseCd = "W-" + code, WarehouseName = "移库目标仓" };
                db.Warehouses.Add(warehouse);
            }
            var location = new CP6.Entity.DomainModels.Wms.Location
            {
                WarehouseCd = warehouse.WarehouseCd, LocationCd = code, AreaCd = "A", LocationName = "移库验收位置",
                ParentLocationCd = parent, IsPickable = true
            };
            db.Locations.Add(location);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            return new(warehouse.Id, location.Id, site ?? original.Site, SimulatedReservationAuthority.Proof(code));
        }

        private static async Task<MoveClaim> ClaimsAsync(MoveFixture f, bool two = false)
        {
            var h = f.H;
            var root = Assert.Single(f.Roots);
            var birth = await BirthAsync(f, root);
            var row = await h.Db.Stocks.AsNoTracking().SingleAsync(x => x.LotNo == birth.LotCode && !x.IsDeleted);
            foreach (var action in new[] { "rsv-read", "rsv-register", "rsv-plan", "rsv-prepare", "rsv-commit",
                "rsv-allocate", "rsv-operation-read", "rsv-release-plan", "rsv-release-commit", "rsv-use-register",
                "rsv-use-close", "rsv-demand-control" }.Concat(RosterCodes).Distinct())
                await EngineeringAction(h, "wms-stock", action);
            var owner = FormalRmaAuthority(h);
            var stock = new StockMovementService(h.Db, new WmsSequenceService(h.Db), owner: owner);
            var auth = new SimulatedReservationAuthority(h, birth.Dimensions, birth.Places.Single().Warehouse,
                [new(root, "0", "100")], [row.Id]) { Mode = "REAL", Product = birth.ProductCode };
            var fixture = new Wp1007Fixture(h, new(h.Db, owner, stock, auth), auth, auth.Rows, auth.Spans);
            async Task<ReleaseCase> AllocateClaim(string number, decimal start, string quantity)
            {
                auth.RequestNo = number;
                auth.Start = start;
                auth.Quantity = quantity;
                var request = (await fixture.Register()).GetProperty("requestId").GetGuid();
                var created = await fixture.Run(request);
                var reservation = created.GetProperty("reservationId").GetGuid();
                var claim = created.GetProperty("requestOutcome").GetProperty("claimId").GetGuid();
                await fixture.Run(reservation, Allocate, "1", quantity);
                var source = new SimulatedDisposition(auth, reservation, claim);
                return new(fixture with { Owner = new(h.Db, owner, stock, source) }, source, request, reservation, claim);
            }
            var first = await AllocateClaim("R1", 0, two ? "10" : "30");
            var input = await first.Intent("MOVE", "TRANSFER");
            if (!two)
            {
                var leg = Assert.Single(input.Legs);
                var span = Assert.Single(leg.Spans);
                input = first.Source.Sign(input with { Legs = [leg with { Spans = [span with { To = Text(20) }], Quantity = Text(20) }] });
                return new(first, first, [input]);
            }
            var second = await AllocateClaim("R2", 10, "10");
            var next = second.Source.Sign((await second.Intent("MOVE", "TRANSFER")) with { ExecutionIdentity = input.ExecutionIdentity });
            return new(first, second, [input, next]);
        }

        private static StockPostingClaimV1[] Retained(MoveClaim claims) => claims.Inputs.SelectMany(input =>
            input.Legs.Select(l => new StockPostingClaimV1(input.ClaimId, l.BindingId,
                input.ExpectedClaimRevision, l.Spans, "ALLOCATED"))).ToArray();

        private static async Task<StockPostingAuthorityV1> MovePlanAsync(MoveFixture f, MoveRow[] rows,
            MoveClaim? claims = null, string kind = "MOVE", FulfilmentRefV1? transit = null, string reason = "真实采购逐段移动",
            FulfilmentRefV1? instruction = null, bool sharedTen = false)
        {
            var h = f.H;
            var id = Guid.NewGuid();
            var producer = "TRANSFER";
            var execution = instruction?.Id ?? claims?.Inputs[0].ExecutionIdentity.Id ?? id.ToString("D");
            FulfilmentRefV1 RefFor(string name) => SimulatedDisposition.Reference(producer, name);
            var wire = new ReturnStockWireSourceV1(producer, "APPROVED", execution, "1", execution, "1");
            var authority = instruction ?? claims?.Inputs[0].SourceDecisionRef ?? RefFor(execution);
            var use = new ReturnStockUseV1("MOVE", rows[0].Birth.Dimensions.OriginPurposeRef, null, null);
            var facts = new List<StockPostingLineAuthorityV1>();
            var lines = new List<object>();
            var parts = new List<ReturnStockPartV1>();
            var pools = new HashSet<Guid>();
            var endpoints = new HashSet<(Guid, Guid, string, string)>();
            object Place(StockPostingPlaceAuthorityV1? p) => p == null ? new { kind = "TRANSIT", transitAccountRef = transit }
                : new ReturnStockPlaceV1("LOCATION", p.Warehouse, p.Location);
            foreach (var row in rows)
            {
                var lineId = Guid.NewGuid().ToString("D");
                var allowance = RefFor(sharedTen ? execution : lineId);
                var quantity = Text(row.Spans.Sum(Size));
                var unit = row.Birth.Unit;
                var selected = row.Claims ?? [];
                var line = new
                {
                    clientLineKey = lineId, inputQuantity = quantity,
                    sourceUse = new ReturnStockSourceUseV1(wire, allowance, unit, null),
                    sourcePlace = Place(row.From), destination = Place(row.To), spans = row.Spans,
                    retainedClaimIds = selected.Select(c => c.ClaimId).Distinct().ToArray()
                };
                lines.Add(line);
                parts.Add(new(lineId, wire, new(producer, lineId, kind), quantity, unit, quantity, unit,
                    allowance, StockPostingBusinessV1.Line(line)));
                var places = new[] { row.From, row.To }.OfType<StockPostingPlaceAuthorityV1>().ToArray();
                facts.Add(row.Birth with { LineKey = lineId, Ceiling = sharedTen ? "10" : quantity, Allowance = allowance, Use = use,
                    Claims = selected, Places = places, Capacity = [] });
                foreach (var p in places) endpoints.Add((p.Warehouse, p.Location, row.Birth.ProductCode, row.Birth.LotCode));
            }
            foreach (var (warehouse, location, product, lot) in endpoints)
            {
                var pool = await (from s in h.Db.Stocks.AsNoTracking()
                    join w in h.Db.Warehouses on s.WarehouseCd equals w.WarehouseCd
                    join l in h.Db.Locations on new { s.WarehouseCd, s.LocationCd } equals new { l.WarehouseCd, l.LocationCd }
                    where w.Id == warehouse && l.Id == location && s.ProductCd == product && s.LotNo == lot && !s.IsDeleted
                    select (Guid?)s.Id).SingleOrDefaultAsync();
                if (pool.HasValue) pools.Add(pool.Value);
            }
            var versions = new List<ReturnStockPoolVersionV1>();
            foreach (var pool in pools.Order())
            {
                var revision = await h.Db.Database.SqlQuery<long>($"""
                    SELECT max(sequence) AS "Value" FROM cp6_stock_return_v1.movement_sequences
                    WHERE tenant_id={h.Tenant} AND pool_id={pool}
                    """).SingleAsync();
                versions.Add(new(pool, revision.ToString(CultureInfo.InvariantCulture)));
            }
            var scope = claims?.A.F.Authority.Scope ?? new ReturnStockScopeV1("SITE", RefFor("site"), RefFor("site").Digest);
            var manifest = new ReturnStockManifestV1("STK-SOURCE-EXECUTION-1", wire, kind, "MOVE", DateTimeOffset.UnixEpoch,
                [.. parts], authority, scope);
            var request = new ReturnStockPlanRequestV1(wire, RefFor("manifest") with { Digest = Formal.Digest(manifest) },
                manifest.OccurredAt, use, [.. versions], Element(new { kind, lines }), reason);
            return new(new(h.Tenant, h.User, ScopeEnvironment, "REAL", null!), new(id, "1", Formal.Digest(request)),
                new(producer, execution), manifest, request, authority, [.. facts], new Dictionary<FulfilmentRefV1, StockPostingConversionV1>());
        }
    }
}
