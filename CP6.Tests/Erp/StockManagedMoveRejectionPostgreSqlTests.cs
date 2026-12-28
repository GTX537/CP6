using System.Text.Json;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Entity.DomainModels.Wms;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    public sealed partial class PurchaseReceiptAdmissionPostgreSqlTests
    {
        [CurrentPermissionPostgresFact]
        public async Task WP1060C_RequiredUseBlocksExemptPeer()
        {
            await using var f = await MovePurchases("EXEMPT", true, "100");
            var h = f.H;
            var p = f.Purchase;
            p.Professional.RequiresInspection = true;
            var posted = await PostOriginal(p.Inbound, p.Receipt);
            p.Professional.RequiresInspection = false;
            var pending = Assert.Single(posted.StockResult!.Result!.Roots).RootId;
            GoodsReceiptPolicyLeafV1 basis;
            await using (var tx = await h.Db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable))
            {
                var store = new GoodsReceiptStoreV1(h.Db);
                var row = await store.Receipt(p.Receipt.Id, await store.Capture(default), default);
                var receipt = GoodsReceiptStoreV1.Read<GoodsReceiptFrozenV1>(row!.Body);
                basis = (await p.Professional.HoldQualitySourceAsync(h.Db, h.User, receipt, receipt.Parts.Single(), default))!;
                await tx.RollbackAsync();
            }
            var registration = RegisterEmpty(basis.Mapping, f.Professional.Document.Reference);
            f.Family.AdditionalLeaves.Add(basis.Population.Source, registration);
            var policy = IqcPolicyOwner(h, f.Professional, p.Gr, f.Family);
            await QualityNative(h, (a, t) => policy.CommitFamilyControlAsync(h.Db, a, f.Family.Owner, registration, t));
            var target = await TargetAsync(f, "MIXED");
            var rows = new List<MoveRow>();
            foreach (var root in new[] { f.Roots[0], pending })
            {
                var line = await BirthAsync(f, root);
                rows.Add(new(line, line.Places[0], target, [new(root, "0", "1")]));
            }
            var c = await PrepareMoveAsync(f, await MovePlanAsync(f, [.. rows]));
            Assert.Equal("STOCK_MOVE_QUALITY_USE_REQUIRED", (await NoChangeAsync(c)).Message);
        }

        [CurrentPermissionPostgresFact]
        public async Task WP1060C_NoSourceNoEffect_LateCommitAfterCut()
        {
            await using var f = await MovePurchases("NONE", true, "100");
            var c = await SingleAsync(f);
            await using var other = server.ContextForDatabase(f.H.Db.Database.GetDbConnection().Database,
                new TenantContext { CurrentTenantId = f.H.Tenant });
            await using var tx = await other.Database.BeginTransactionAsync();
            // 资格头引用另一笔仍在途的签发。写前快照已取到后才允许签发者提交。
            c.Source.Release.WriterOverride = await other.Database.SqlQueryRaw<string>(
                """SELECT pg_current_xact_id()::text AS "Value" """).SingleAsync();
            var committed = false;
            c.Source.Release.Before = async (_, phase) =>
            {
                if (phase != StockMovePhaseV1.Recheck) return;
                await tx.CommitAsync();
                committed = true;
            };
            Assert.Equal(404, (await NoChangeAsync(c)).Status);
            Assert.True(committed);
            Assert.Single(c.Source.Release.Cuts);
        }

        [CurrentPermissionPostgresFact]
        public async Task WP1060C_NoSourceNoEffect()
        {
            await using var f = await MovePurchases("NONE", true, "100");
            var c = await SingleAsync(f);
            var source = c.Source;
            var issued = source.Sources;
            var registration = source.Registration!;
            source.Registration = null;
            Assert.Equal(404, (await NoChangeAsync(c)).Status);
            source.Registration = registration with { Transport = registration.Transport with { ExecutionKey = "other" } };
            Assert.Equal(404, (await NoChangeAsync(c)).Status);
            source.Registration = registration;
            foreach (var missing in new[]
            {
                StockMoveSourcesV1.Unavailable, issued with { Warehouses = [] }, issued with { Routes = [] },
                issued with { Release = [] }, issued with { Isolation = [] }, issued with { Release = [source.Release, source.Release] }
            })
            {
                source.Override = missing;
                Assert.Equal(404, (await NoChangeAsync(c)).Status);
            }
            source.Override = null;
            source.Warehouses.Change = (_, d) => d with { Members = d.Members.Skip(1).ToArray() };
            await NoChangeAsync(c);
            source.Warehouses.Change = null;
            source.Release.Change = (_, d) => d with { Members = [d.Members[0] with { Restrictions = [] }] };
            await NoChangeAsync(c);
            source.Release.Change = null;
            source.Release.Before = async (db, phase) =>
            {
                if (phase != StockMovePhaseV1.Locate) return;
                var tx = db.Database.CurrentTransaction!;
                await tx.CreateSavepointAsync("uncommitted_approval");
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE public.wp1060_move_proofs SET writer=pg_current_xact_id()
                    WHERE intent={c.Plan.Intent.Id} AND owner={source.Release.Owner}
                    """);
                await tx.ReleaseSavepointAsync("uncommitted_approval");
            };
            Assert.Equal(404, (await NoChangeAsync(c)).Status);
            source.Release.Before = null;
            var capacity = source.Quantity.CapacityGroups;
            source.Quantity.CapacityGroups = null;
            await NoChangeAsync(c);
            source.Quantity.CapacityGroups = capacity;
            var initial = c.Plan.Lines[0];
            source.Quantity.Plans[c.Plan.Intent.Id] = c.Plan with { Lines = [initial with { Claims = [], Places = [] }] };
            Assert.Equal("SOURCE_BINDING_MISMATCH", (await NoChangeAsync(c)).Message);
            source.Quantity.Plans[c.Plan.Intent.Id] = c.Plan;
            Assert.Equal("SUCCEEDED", (await c.Post()).Status);
        }

        [CurrentPermissionPostgresFact]
        public async Task WP1060C_HiddenAndReplayAfterRevocation_SealAndReject()
        {
            await using var f = await MovePurchases("NONE", true, "100");
            var denied = await SingleAsync(f);
            denied.Source.Quantity.FinalRejection = new(denied.Plan.Intent,
                SimulatedDisposition.Reference("TRANSFER", "FINAL-REJECTION"), "SOURCE_REJECTED");
            var terminal = await denied.Post();
            Assert.Equal("REJECTED", terminal.Status);
            Assert.Null(terminal.Result);
            denied.Source.Quantity.FinalRejection = null;
            denied.Source.Override = StockMoveSourcesV1.Unavailable;
            Assert.Equal(terminal.OperationId, (await denied.Post()).OperationId);
            var closed = await SingleAsync(f, "MV-CLOSE");
            await EngineeringAction(f.H, "wms-stock", "operation.seal");
            var intent = closed.Plan.Intent;
            var proof = SimulatedDisposition.Reference("TRANSFER", "closure/" + intent.Id.ToString("D"));
            var saved = await closed.Owner.ExecuteAsync(OperationsOwnerV1.Stock, "query", true, (a, t) =>
                closed.Stock.SealSourceWithinOwnerAsync(a, closed.Source, intent, intent.Id, proof, t), default);
            Assert.Equal("SEALED_NO_EFFECT", saved.Status);
            Assert.Equal(410, (await NoChangeAsync(closed)).Status);
            Assert.False(await f.H.Db.Stocks.AnyAsync(s => s.LocationCd == "MV-B" || s.LocationCd == "MV-CLOSE"));
        }

        [CurrentPermissionPostgresFact]
        public async Task WP1060C_HiddenAndReplayAfterRevocation()
        {
            await using var f = await MovePurchases("NONE", true, "100");
            var c = await SingleAsync(f);
            static byte[] Shape(OrderPriceCorrectionException e)
            {
                Assert.Equal(404, e.Status);
                return JsonSerializer.SerializeToUtf8Bytes(new { e.Status, e.Message });
            }
            var source = c.Source;
            var plan = c.Plan;
            var missing = Shape(await NoChangeAsync(c, () =>
                c.Stock.PostManagedMoveAsync(source, plan.Intent with { Id = Guid.NewGuid() }, Guid.NewGuid(), default)));
            foreach (var scope in new[] { plan.Scope with { Tenant = Guid.NewGuid() },
                plan.Scope with { Environment = Guid.NewGuid() }, plan.Scope with { Sandbox = Guid.NewGuid() } })
            {
                source.Quantity.Plans[plan.Intent.Id] = plan with { Scope = scope };
                Assert.Equal(missing, Shape(await NoChangeAsync(c)));
            }
            source.Quantity.Plans[plan.Intent.Id] = plan;
            source.Release.Readable = false;
            Assert.Equal(missing, Shape(await NoChangeAsync(c)));
            source.Release.Readable = true;
            var result = await c.Post();
            source.Quantity.Visible = false;
            Assert.Equal(missing, Shape(await NoChangeAsync(c)));
            var unknownKey = Shape(await NoChangeAsync(c, () => c.Recover(Guid.NewGuid())));
            Assert.Equal(unknownKey, Shape(await NoChangeAsync(c, () => c.Recover(plan.Intent.Id))));
            source.Quantity.Visible = true;
            source.Override = StockMoveSourcesV1.Unavailable;
            source.Registration = null;
            var before = await FootprintAsync(f.H);
            Assert.Equal(result.OperationId, (await c.Post()).OperationId);
            Assert.Equal(before, await FootprintAsync(f.H));
            await f.H.Db.Sys_Menus.Where(m => m.MenuKey == "wms-stock").ExecuteUpdateAsync(s => s.SetProperty(m => m.Enable, false));
            Assert.Equal(missing, Shape(await NoChangeAsync(c)));
        }

        [CurrentPermissionPostgresFact]
        public async Task WP1060C_BothEndsAndAncestors()
        {
            await using var f = await MovePurchases("NONE", true, "100");
            var a = await BirthAsync(f, f.Roots[0]);
            var ancestor = await TargetAsync(f, "MV-P");
            var b = await TargetAsync(f, "MV-B", parent: "MV-P");
            var c = await PrepareMoveAsync(f, await MovePlanAsync(f, [new(a, a.Places[0], b, [new(f.Roots[0], "0", "20")])]));
            foreach (var place in new[] { a.Places[0], b, ancestor })
            {
                var rows = f.H.Db.Locations.Where(l => l.Id == place.Location);
                await rows.ExecuteUpdateAsync(s => s.SetProperty(l => l.IsBlocked, true));
                await NoChangeAsync(c);
                await rows.ExecuteUpdateAsync(s => s.SetProperty(l => l.IsBlocked, false));
            }
            c.Source.Warehouses.Change = (_, d) => d with { State = "DISABLED" };
            Assert.Equal(404, (await NoChangeAsync(c)).Status);
            c.Source.Warehouses.Change = (_, d) => d with { Members = d.Members.Select(w =>
                w.Place.Location == ancestor.Location ? w with { KindPolicy = "REGISTERED" } : w).ToArray() };
            await NoChangeAsync(c);
            c.Source.Warehouses.Change = null;
            Assert.Equal("SUCCEEDED", (await c.Post()).Status);
        }

        [CurrentPermissionPostgresFact]
        public async Task WP1060C_OwnerAndMetadata()
        {
            await using var f = await MovePurchases("NONE", true, "100");
            var origin = await BirthAsync(f, f.Roots[0]);
            var b = await TargetAsync(f, "META");
            foreach (var change in new[]
            {
                origin with { OwnerCode = "OTHER" },
                origin with { Dimensions = origin.Dimensions with { Owner = origin.Dimensions.Owner with { Kind = "CUSTOMER" } } },
                origin with { QualityState = "PENDING" },
                origin with { Dimensions = origin.Dimensions with { BaseUomRef = new("OTHER", "1") } }
            })
            {
                var candidate = await MovePlanAsync(f, [new(change, origin.Places[0], b, [new(f.Roots[0], "0", "10")])]);
                await NoChangeAsync(await PrepareMoveAsync(f, candidate));
            }
            var good = await MovePlanAsync(f, [new(origin, origin.Places[0], b, [new(f.Roots[0], "0", "10")])]);
            var c = await PrepareMoveAsync(f, good);
            f.H.Db.Stocks.Add(new() { WarehouseCd = "W01", LocationCd = "META", ProductCd = origin.ProductCode,
                LotNo = origin.LotCode, UnitCd = origin.Unit.Id, OwnerType = "CUSTOMER", OwnerCd = "OTHER" });
            await f.H.Db.SaveChangesAsync();
            f.H.Db.ChangeTracker.Clear();
            await NoChangeAsync(c);
        }

        [CurrentPermissionPostgresFact]
        public async Task WP1060C_PurposeReleaseScope()
        {
            await using var f = await MovePurchases("NONE", true, "100");
            var c = await SingleAsync(f);
            foreach (var change in new Func<StockMoveReleaseV1, StockMoveReleaseV1>[]
            {
                r => r with { ProductionMode = "TRIAL" }, r => r with { Disposition = "SUSPENDED" },
                r => r with { Basis = r.Basis with { Version = "" } },
                r => r with { Segment = r.Segment with { Use = r.Segment.Use with { PurposeRef = new("OTHER", "1") } } },
                r => r with { Segment = r.Segment with { Dimensions = r.Segment.Dimensions with
                    { TechnicalIdentity = new("NOT_APPLICABLE", null, r.Basis) } } }
            })
            {
                c.Source.Release.Change = (_, d) => d with { Members = d.Members.Select(change).ToArray() };
                await NoChangeAsync(c);
            }
            c.Source.Release.Change = null;
            Assert.Equal("SUCCEEDED", (await c.Post()).Status);
        }

        [CurrentPermissionPostgresFact]
        public async Task WP1060C_ExactIsolationAndHardStops()
        {
            await using var f = await MovePurchases("EXEMPT", true, "100");
            var c = await SingleAsync(f, isolate: true);
            var source = c.Source;
            source.Isolation.Change = (_, d) => d with { Until = DateTimeOffset.UnixEpoch.AddHours(1) };
            await NoChangeAsync(c);
            source.Isolation.Change = (_, d) => d with { Members = [d.Members[0] with { Destination = Guid.NewGuid() }] };
            await NoChangeAsync(c);
            source.Isolation.Change = (_, d) => d with { Members = [d.Members[0] with { Segment = d.Members[0].Segment with
                { Span = new(f.Roots[0], "1", "21") } }] };
            await NoChangeAsync(c);
            source.Isolation.Change = null;
            foreach (var kind in new[] { StockRestrictionKindV1.Recall, StockRestrictionKindV1.Quality,
                StockRestrictionKindV1.Stocktake, StockRestrictionKindV1.Location })
            {
                source.Release.Change = (_, d) => d with { Members = d.Members.Select(m => m with
                    { Restrictions = m.Restrictions.Select(r => r.Kind == kind ? r with { State = "BLOCKED" } : r).ToArray() }).ToArray() };
                await NoChangeAsync(c);
            }
            source.Release.Change = null;
            var original = await EvidenceAsync(c, await c.Post());
            var admission = original.GetProperty("moveAdmission");
            var restriction = admission.GetProperty("isolation").GetProperty("document").GetProperty("members")[0];
            Assert.Equal("ISOLATE", restriction.GetProperty("operation").GetString());
            Assert.Equal("purpose-only", restriction.GetProperty("restriction").GetProperty("id").GetString());
            var rows = await c.H.Db.Stocks.Where(s => s.LotNo == c.Plan.Lines[0].LotCode).Select(s => s.QcStatus).Distinct().ToArrayAsync();
            Assert.Equal(StockQcStatus.Passed, Assert.Single(rows));
        }

        [CurrentPermissionPostgresFact]
        public async Task WP1060C_ExactIsolationAndHardStops_SecondRootHold()
        {
            await using var f = await MovePurchases("NONE", true);
            var b = await TargetAsync(f, "MV-HOLD");
            var rows = new List<MoveRow>();
            foreach (var root in f.Roots)
            {
                var a = await BirthAsync(f, root);
                rows.Add(new(a, a.Places[0], b, [new(root, "0", "10")]));
            }
            var c = await PrepareMoveAsync(f, await MovePlanAsync(f, [.. rows]), isolate: true);
            var hold = new StockControlBindingV1(Guid.NewGuid(), Guid.NewGuid(), "HOLD");
            await StockMoveAdmissionPostgreSqlTests.Change(f.H.Db, f.Roots[1], hold, 1);
            Assert.Equal("STOCK_RANGE_RESTRICTED", (await NoChangeAsync(c)).Message);
            c.Source.Warehouses.Before = async (db, phase) =>
            {
                if (phase != StockMovePhaseV1.Locate) return;
                var tx = db.Database.CurrentTransaction!;
                await tx.CreateSavepointAsync("self_release");
                await StockMoveAdmissionPostgreSqlTests.Change(db, f.Roots[1], hold, -1, 2);
                await tx.ReleaseSavepointAsync("self_release");
            };
            Assert.Equal("STOCK_RANGE_RESTRICTED", (await NoChangeAsync(c)).Message);
        }

        [CurrentPermissionPostgresFact]
        public async Task WP1060C_TargetCountRace()
        {
            await using var f = await MovePurchases("NONE", true, "100");
            var c = await SingleAsync(f);
            var db = f.H.Db;
            const string no = "MV-COUNT";
            db.StockTakes.Add(new() { StockTakeNo = no, TargetWarehouseCd = "W01", Status = StockTakeStatus.Counting });
            db.StockTakeDetails.Add(new() { StockTakeNo = no, LineNo = 1, WarehouseCd = "W01", LocationCd = "MV-B",
                StockId = Guid.NewGuid(), ProductCd = c.Plan.Lines[0].ProductCode });
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            foreach (var status in new[] { StockTakeStatus.Counting, StockTakeStatus.DiffReview, StockTakeStatus.AwaitingApproval })
            {
                await db.StockTakes.Where(t => t.StockTakeNo == no).ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, status));
                Assert.Equal("STOCK_RANGE_RESTRICTED", (await NoChangeAsync(c)).Message);
            }
            await db.StockTakes.Where(t => t.StockTakeNo == no).ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, StockTakeStatus.Completed));
            var database = db.Database.GetDbConnection().Database;
            await using var writer = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = f.H.Tenant });
            await using var observer = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = f.H.Tenant });
            await writer.Database.OpenConnectionAsync();
            await observer.Database.OpenConnectionAsync();
            await db.Database.OpenConnectionAsync();
            var monitor = (NpgsqlConnection)observer.Database.GetDbConnection();
            Task<int> Count() => writer.StockTakes.Where(t => t.StockTakeNo == no)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, StockTakeStatus.Counting));
            var before = await FootprintAsync(c.H);
            await using (var tx = await writer.Database.BeginTransactionAsync())
            {
                Assert.Equal(1, await Count());
                var pending = c.Post();
                try
                {
                    await WaitForFence(monitor, ((NpgsqlConnection)writer.Database.GetDbConnection()).ProcessID,
                        "%LOCK TABLE%", null, pending);
                }
                finally { await tx.CommitAsync(); }
                Assert.Equal("STOCK_RANGE_RESTRICTED", (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => pending)).Message);
                Assert.Equal(before, await FootprintAsync(c.H));
            }
            await db.StockTakes.Where(t => t.StockTakeNo == no).ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, StockTakeStatus.Completed));
            f.Commit.Enabled = true;
            var posting = c.Post();
            Task<int> counting;
            try
            {
                if (await Task.WhenAny(f.Commit.Staged.Task, posting) == posting) await posting;
                await f.Commit.Staged.Task.WaitAsync(TimeSpan.FromSeconds(90));
                counting = Count();
                await WaitForFence(monitor, ((NpgsqlConnection)db.Database.GetDbConnection()).ProcessID, "%UPDATE%", null, counting);
            }
            finally { f.Commit.Release.TrySetResult(); }
            var result = await posting;
            Assert.Equal(1, await counting);
            Assert.Equal(result.OperationId, (await c.Post()).OperationId);
        }

        [TenantManagementPostgresTheory]
        [InlineData(false, false)]
        [InlineData(true, false)]
        [InlineData(false, true)]
        [InlineData(true, true)]
        public async Task WP1060C_RevocationBothOrders(bool moveFirst, bool engineeringPause)
        {
            await using var f = await MovePurchases("NONE", true, "100");
            var c = await SingleAsync(f);
            var db = c.H.Db;
            var database = db.Database.GetDbConnection().Database;
            await using var writer = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = c.H.Tenant });
            await using var observer = server.ContextForDatabase(database, new TenantContext { CurrentTenantId = c.H.Tenant });
            await writer.Database.OpenConnectionAsync();
            await observer.Database.OpenConnectionAsync();
            await db.Database.OpenConnectionAsync();
            var monitor = (NpgsqlConnection)observer.Database.GetDbConnection();
            Task<int> Revoke() => engineeringPause ? writer.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE public.wp1060_move_proofs SET writer=pg_current_xact_id(),
                    body=convert_to(jsonb_set(convert_from(body,'UTF8')::jsonb,ARRAY['state'],to_jsonb('SUSPENDED'::text))::text,'UTF8')
                WHERE tenant={c.H.Tenant} AND intent={c.Plan.Intent.Id} AND owner={c.Source.Release.Owner}
                """) : writer.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE public.wp1060_move_proofs SET revoked=true,writer=pg_current_xact_id()
                WHERE tenant={c.H.Tenant} AND intent={c.Plan.Intent.Id} AND owner={c.Source.Release.Owner}
                """);
            if (!moveFirst)
            {
                var before = await FootprintAsync(c.H);
                await using var barrier = await writer.Database.BeginTransactionAsync();
                Assert.Equal(1, await Revoke());
                var pending = c.Post();
                try
                {
                    await WaitForFence(monitor, ((NpgsqlConnection)writer.Database.GetDbConnection()).ProcessID,
                        "%wp1060_move_proofs%FOR UPDATE%", null, pending);
                }
                finally { await barrier.CommitAsync(); }
                Assert.Equal(404, (await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => pending)).Status);
                Assert.Equal(before, await FootprintAsync(c.H));
                return;
            }
            f.Commit.Enabled = true;
            var posting = c.Post();
            Task<int> withdrawal;
            try
            {
                if (await Task.WhenAny(f.Commit.Staged.Task, posting) == posting) await posting;
                await f.Commit.Staged.Task.WaitAsync(TimeSpan.FromSeconds(90));
                withdrawal = Revoke();
                await WaitForFence(monitor, ((NpgsqlConnection)db.Database.GetDbConnection()).ProcessID,
                    "%UPDATE public.wp1060_move_proofs%", null, withdrawal);
            }
            finally { f.Commit.Release.TrySetResult(); }
            var committed = await posting;
            Assert.Equal(1, await withdrawal);
            await EvidenceAsync(c, committed);
            Assert.Equal(committed.OperationId, (await c.Post()).OperationId);
        }
    }
}
