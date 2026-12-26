using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.Reservations;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Wms.Reservations.RsvRules;
using Formal = CP6.Core.Services.Wms.RmaFormalStoreV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    public sealed partial class PurchaseReceiptAdmissionPostgreSqlTests
    {
        // 目标站重新提供自己的需求原件，不复制原签发或原 Claim 的使用事实。
        private sealed class TargetRegistration(SimulatedReservationAuthority local) : IReservationProfessionalV1
        {
            public async Task<RsvEvidence?> ResolveAsync(CP6Context db, OperationsAccessV1 actor, FulfilmentRefV1 source,
                string operation, FulfilmentRefV1? approval, bool forUpdate, CancellationToken ct)
            {
                var result = await local.ResolveAsync(db, actor, source, operation, approval, forUpdate, ct);
                return result == null ? null : result with { Directory = new(null, []) };
            }

            public Task<StockRestrictionCoverageV1[]> ReadAsync(CP6Context db, OperationsAccessV1 actor,
                StockAvailabilityQuestionV1 question, StockCommittedCutV1 cut, CancellationToken ct) =>
                local.ReadAsync(db, actor, question, cut, ct);

            public Task<RsvObservation?> ObserveAsync(CP6Context db, OperationsAccessV1 actor, RsvRequest request,
                Guid reservation, Guid claim, string operation, FulfilmentRefV1? decision, RsvUseInput[] uses,
                bool write, CancellationToken ct) => Task.FromResult<RsvObservation?>(null);
        }

        private static async Task<ManagedCase> AcrossAsync(MoveFixture f)
        {
            var target = await OtherSite(f.H);
            var claims = await ClaimsAsync(f, two: true);
            var birth = await BirthAsync(f, f.Roots[0]);
            var plan = await MovePlanAsync(f, [new(birth, birth.Places[0], target,
                [new(f.Roots[0], "0", "20")], Retained(claims))], claims);
            return await PrepareMoveAsync(f, plan, claims);
        }

        [CurrentPermissionPostgresFact]
        public async Task WP1060C_CrossSiteAllGrants()
        {
            await using var f = await MovePurchases("NONE", true, "100");
            var c = await AcrossAsync(f);
            var result = await c.Post();
            var saved = await EvidenceAsync(c, result);
            var facts = saved.GetProperty("moveAdmission");
            var grants = facts.GetProperty("grants").Deserialize<StockMoveGrantV1[]>(Formal.Json)!;
            Assert.Equal(2, grants.Select(g => g.Grant.Reference).Distinct().Count());
            Assert.Equal(3, facts.GetProperty("routes").GetProperty("document").GetProperty("members").GetArrayLength());
            var line = Assert.Single(c.Plan.Lines);
            var origin = StockReservationDomainV1.From(line.Dimensions);
            var target = origin with { SiteId = line.Places[1].Site };
            Assert.NotEqual(origin.SiteId, target.SiteId);
            await using var peer = server.ContextForDatabase(c.H.Db.Database.GetDbConnection().Database,
                new TenantContext { CurrentTenantId = c.H.Tenant });
            var h = c.H with { Db = peer };
            Task<StockReservationPoolV1> Pool(StockReservationDomainV1 domain) =>
                FormalRmaAuthority(h).ExecuteAsync(OperationsOwnerV1.Stock, "query", false,
                    (reader, t) => StockReservationPoolV1.Capture(peer, reader, domain, t), default);
            var a = Assert.Single((await Pool(origin)).Members);
            var b = Assert.Single((await Pool(target)).Members);
            Assert.Equal(f.Roots, a.Roots);
            Assert.Equal(f.Roots, b.Roots);
            var from = await peer.Stocks.AsNoTracking().SingleAsync(s => s.Id == a.RowId);
            var to = await peer.Stocks.AsNoTracking().SingleAsync(s => s.Id == b.RowId);
            Assert.Equal((80m, 0m, 20m, 20m), (from.PhysicalQty, from.AllocatedQty, to.PhysicalQty, to.AllocatedQty));
            foreach (var grant in grants)
            foreach (var span in grant.Selected)
            {
                var located = Assert.Single(await StockControlRangesV1.Located(peer, span, default));
                Assert.Equal((b.RowId, Size(span)), (located.Key, located.Value));
                Assert.All(await StockControlRangesV1.Read(peer, span, default), s =>
                    Assert.Equal(new StockControlBindingV1(grant.Claim, grant.Binding, "ALLOCATED"), Assert.Single(s.Current)));
            }
            var original = await BirthAsync(f, f.Roots.Single());
            Assert.Equal(line.Dimensions, original.Dimensions);
            var signed = c.Source.Signed!;
            var roster = c.Roster!.At(peer);
            Assert.Equal(FormalJson(signed), FormalJson(await roster.Registry.Read(c.Roster.A.Request, signed.Command)));
            Assert.DoesNotContain(b.RowId, signed.Proof.Rows);
            Assert.NotEqual(signed.Proof.Domain, target.PoolId(h.Tenant));
            await RsvError("RESERVATION_NOT_FOUND", () => roster.Fixture.Call("reservation", id: c.Roster.A.Reservation));
            var authority = FormalRmaAuthority(h);
            var local = new SimulatedReservationAuthority(h, b.Dimensions, b.WarehouseId,
                [new(f.Roots.Single(), "0", "20")], [b.RowId])
            {
                Mode = "REAL", Product = line.ProductCode, RequestNo = "NEW-SITE", Start = 20, Quantity = "5"
            };
            var fresh = new ReservationAuthorityV1([new TargetRegistration(local)]);
            var stock = new StockMovementService(peer, new WmsSequenceService(peer), owner: authority);
            var fixture = new Wp1007Fixture(h, new(peer, authority, stock, fresh), local, local.Rows, local.Spans);
            var request = (await fixture.Register()).GetProperty("requestId").GetGuid();
            var registry = new ReservationRosterV1(peer, authority, fresh);
            var channels = new List<FulfilmentRefV1>();
            foreach (var channel in Channels)
                channels.Add((await registry.Write(Guid.NewGuid(), new(request, channel, null, false,
                    DateTimeOffset.UtcNow.AddDays(1), []))).Reference);
            var current = await registry.Write(Guid.NewGuid(), new(request, "ROSTER", null, false,
                DateTimeOffset.UtcNow.AddDays(1), [.. channels]));
            Assert.Equal(target.PoolId(h.Tenant), current.Proof.Domain);
            Assert.Equal(b.RowId, Assert.Single(current.Proof.Rows));
            Assert.NotEqual(signed.Reference, current.Reference);
            Assert.Equal(FormalJson(signed), FormalJson(await roster.Registry.Read(c.Roster.A.Request, signed.Command)));
        }

        [CurrentPermissionPostgresFact]
        public async Task WP1060C_EveryGrantCurrent()
        {
            await using var f = await MovePurchases("EXEMPT", true, "100");
            var c = await AcrossAsync(f);
            var route = c.Source.Routes;
            route.Change = (_, d) => d with { Members = d.Members.SkipLast(1).ToArray() };
            Assert.Equal("LOCK_PLAN_UNPROVEN", (await NoChangeAsync(c)).Message);
            route.Change = (_, d) => d with { Members = d.Members.Where(m => m.Grant != null).ToArray() };
            await NoChangeAsync(c);
            route.Change = (_, d) => d with { Members = d.Members.Select(m => m with
                { Segment = m.Segment with { ToSite = m.Segment.FromSite } }).ToArray() };
            await NoChangeAsync(c);
            route.Change = (_, d) => d with { Members = d.Members.Select(m => m.Grant == null ? m :
                m with { Grant = m.Grant with { Grant = m.Grant.Grant with { Revision = "99" } } }).ToArray() };
            await NoChangeAsync(c);
            route.Change = (_, d) => d with { Until = DateTimeOffset.UnixEpoch.AddDays(1) };
            await NoChangeAsync(c);
            route.Change = null;
            route.Before = async (db, phase) =>
            {
                if (phase == StockMovePhaseV1.Locate)
                    await db.Database.ExecuteSqlInterpolatedAsync($"""
                        UPDATE public.wp1060_move_proofs SET writer=pg_current_xact_id()
                        WHERE tenant={c.H.Tenant} AND intent={c.Plan.Intent.Id} AND owner={route.Owner}
                        """);
            };
            Assert.Equal(404, (await NoChangeAsync(c)).Status);
        }

        [CurrentPermissionPostgresFact]
        public async Task WP1060C_NamedTransitRealSide()
        {
            await using var f = await MovePurchases("NONE", true, "100");
            var root = Assert.Single(f.Roots);
            var birth = await BirthAsync(f, root);
            var origin = birth.Places.Single();
            const string destination = "TR-B";
            var target = await TargetAsync(f, destination, true);
            var account = SimulatedDisposition.Reference("TRANSFER", "ACCOUNT-1");
            var send = await MovePlanAsync(f, [new(birth, origin, null, [new(root, "0", "20")])],
                kind: "TRANSIT_DISPATCH", transit: account);
            var dispatch = await PrepareMoveAsync(f, send, transit:
                [new(send.Lines[0].LineKey, account, origin, target, null, null)]);
            var sent = await dispatch.Post();
            Assert.Single(sent.Result!.RelatedMovementIds);
            Assert.Equal(root, Assert.Single(sent.Result.Roots).RootId);
            var receipt = new StockPostingOriginalV1("WMS-STOCK-01", sent.OperationId, Formal.Digest(sent));
            async Task<ManagedCase> Arrival(string start, string end, StockPostingOriginalV1? original = null,
                FulfilmentRefV1? other = null, string? wrongLine = null)
            {
                var name = other ?? account;
                var plan = await MovePlanAsync(f, [new(birth, null, target, [new(root, start, end)])],
                    kind: "TRANSIT_RECEIVE", transit: name);
                return await PrepareMoveAsync(f, plan, transit: [new(plan.Lines[0].LineKey, name, origin, target,
                    original ?? receipt, wrongLine ?? send.Lines[0].LineKey)], dispatched: dispatch.Plan);
            }
            await NoChangeAsync(await Arrival("0", "7", receipt with { Id = Guid.NewGuid() }));
            await NoChangeAsync(await Arrival("0", "7", receipt with { Digest = new string('a', 64) }));
            await NoChangeAsync(await Arrival("0", "7", wrongLine: "other"));
            await NoChangeAsync(await Arrival("0", "7", other: SimulatedDisposition.Reference("TRANSFER", "ACCOUNT-2")));
            var wrongSpace = await Arrival("0", "7");
            wrongSpace.Source.Quantity.Plans[dispatch.Plan.Intent.Id] = dispatch.Plan with
                { Scope = dispatch.Plan.Scope with { Environment = Guid.NewGuid() } };
            await NoChangeAsync(wrongSpace);
            var first = await Arrival("0", "7");
            var received = await first.Post();
            Assert.Single(received.Result!.RelatedMovementIds);
            Assert.Equal(received.OperationId, (await first.Post()).OperationId);
            await NoChangeAsync(await Arrival("0", "7"));
            await NoChangeAsync(await Arrival("6", "8"));
            var rest = await Arrival("7", "20");
            var final = await rest.Post();
            Assert.Equal(root, Assert.Single(final.Result!.Roots).RootId);
            Assert.Single(final.Result.RelatedMovementIds);
            var balances = await f.H.Db.Stocks.AsNoTracking().Where(s => s.LotNo == birth.LotCode && !s.IsDeleted)
                .ToDictionaryAsync(s => s.LocationCd, s => s.PhysicalQty);
            Assert.Equal((80m, 20m), (balances["RMA-Q"], balances[destination]));
            Assert.Equal(1, await f.H.Db.Database.SqlQuery<int>($"""
                SELECT count(*)::int AS "Value" FROM cp6_stock_posting_v1.root_identities
                WHERE tenant_id={f.H.Tenant} AND root_id={root}
                """).SingleAsync());
        }
    }
}
