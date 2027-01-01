using System.Data.Common;
using System.Text;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    public sealed partial class PurchaseReceiptAdmissionPostgreSqlTests
    {
        // 先由有权读者指定想核对的版本和原段。待核请求没有实收量、验收量或价格字段。
        private static MatchReceiptRequest RequestFor(GrHandoffBasisV1 basis, GrHandoffSliceV1 slice) =>
            new(basis.OperationId, basis.ReceiptLineId, basis.ScopeSetRef, basis.BasisRevision,
                basis.AcceptanceRef, basis.EffectiveScopeRef, slice.ReceiptSliceRef, slice.SourcePortionId,
                slice.RootId, slice.CoordinateUnit, slice.SourceUom, slice.ConversionRef,
                basis.CurrencyCode, slice.StockSubject.Range);

        private static async Task<OrderPriceCorrectionException> RefuseReceipt(MatchFinanceSourceParticipant match,
            MatchReceiptRequest request, int status, string code)
        {
            var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => match.ReadReceiptAsync(request, default));
            Assert.Equal((status, code), (error.Status, error.Message));
            return error;
        }

        private sealed class ReceiptReadTrace : DbTransactionInterceptor
        {
            internal int Reads;
            internal int Commits;

            public override ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(DbConnection connection,
                TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
            {
                if (eventData.IsolationLevel == System.Data.IsolationLevel.Serializable) Reads++;
                return ValueTask.FromResult(result);
            }

            public override ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction,
                TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
            {
                Commits++;
                return ValueTask.FromResult(result);
            }
        }

        [CurrentPermissionPostgresFact]
        public async Task Match_Handoff_OnlyAcceptedSlices()
        {
            var trace = new ReceiptReadTrace();
            await using var f = Assert.Single(await SubmitMeasuredBatch(await server.CreateIsolatedDatabaseAsync(), "10", true,
                (h, owner) => new StockIqcResultSourceV1(h.Db, owner, ScopeFence(h)), 9, [trace],
                currentMove: true, policyMinimum: "8", unitsPerBox: 10));
            await GrantAcceptance(f);
            await Decide(f, await Approve(f, await Freeze(f, split:
                [new("0","9","ACCEPTED"),new("9","10","REJECTED")])));
            var gr = Acceptance(f);
            var id = f.Task.Receipt;
            await ApplyIssued(f);
            await gr.IngestAsync(await GrNotice(f), default);
            await gr.ResumeAsync(id, default);
            await ApplyLeafVoid(f, 1, [new("0","20"),new("40","100")], [new("20","40")]);
            var next = await SignStockCycle(f,
                [new("0","2","ACCEPTED"),new("4","9","ACCEPTED"),new("9","10","REJECTED")]);
            await gr.IngestAsync(await GrNotice(next), default);
            Assert.Equal("70.00000000", (await gr.ResumeAsync(id, default)).Accepted);
            var basis = await gr.HandoffAsync(id, f.Task.Part, "2", "2", default);
            var slice = basis.ReceiptSlices.Single(s => s.StockSubject.Range.From == "40.00000000");
            Assert.Equal(new FulfilmentRangeV1("40.00000000", "100.00000000"), slice.StockSubject.Range);
            var request = RequestFor(basis, slice);
            var match = new MatchFinanceSourceParticipant(gr);
            var before = (trace.Reads, trace.Commits);
            var check = await match.ReadReceiptAsync(request, default);
            Assert.Equal((before.Reads + 1, before.Commits), (trace.Reads, trace.Commits));
            Assert.Null(f.Purchase.H.Db.Database.CurrentTransaction);
            Assert.Equal((id, f.Task.Part, f.Task.StockRoot, "BOX", "6.00000000"),
                (check.OperationId, check.Slice.ReceiptLineId, check.Slice.RootId, check.Slice.SourceUom, check.Slice.SourceQuantity));
            Assert.Equal(slice, check.Slice);
            Assert.Equal(basis.ReceiptFactRef, check.ReceiptFactRef);
            Assert.Equal(basis.AcceptanceRef, check.AcceptanceRef);
            Assert.Equal(basis.OriginalCommercialRef, check.OriginalCommercialRef);
            Assert.Equal(basis.CurrencyCode, check.CurrencyCode);
            Assert.NotNull(check.Slice.ConversionRef);
            var part = Assert.Single(check.Intersections);
            Assert.Equal(new FulfilmentRangeV1("40.00000000", "90.00000000"), part.Range);
            Assert.Equal((50m, 5m), (part.BaseQuantity, part.SourceQuantity));
            Assert.Equal(basis.AcceptedRanges.Single(a => a.From == part.Range.From).BasisRef, part.DecisionRef);
            Assert.Equal(new FulfilmentRangeV1("90.00000000", "100.00000000"), Assert.Single(check.UnverifiedRanges));
            Assert.Equal([MatchReceiptGap.DomainCoverage, MatchReceiptGap.InvoiceLine, MatchReceiptGap.Price,
                MatchReceiptGap.MatchAuthority, MatchReceiptGap.FinanceInput], check.Missing.ToArray());

            var sub = await match.ReadReceiptAsync(request with
            {
                ReceiptSliceRef = slice.ReceiptSliceRef with { Id = slice.ReceiptSliceRef.Id.ToUpperInvariant() },
                Range = new("45", "70")
            }, default);
            Assert.Empty(sub.UnverifiedRanges);
            Assert.Equal(2.5m, Assert.Single(sub.Intersections).SourceQuantity);
            Assert.Equal(check.Missing, sub.Missing);
            foreach (var range in new FulfilmentRangeV1[] { new("10","50"), new("40","40"), new("80","70"),
                         new("90","100"), new("40","101"), new("4e1","50"), new("40.000000001","60") })
                await RefuseReceipt(match, request with { Range = range }, 422, "MATCH_RANGE_INVALID");
            // 两端同时偏移，差值仍为整数。不能先相减再舍掉采购单位的第七位。
            foreach (var range in new FulfilmentRangeV1[] { new("40.000001","50.000001"), new("40","50.00000001") })
                await RefuseReceipt(match, request with { Range = range }, 422, "MATCH_UOM_PRECISION");
            await RefuseReceipt(match, request with { CurrencyCode = "XXX" }, 422, "MATCH_CURRENCY_MISMATCH");
            foreach (var wrong in new[] { request with { RootId = Guid.NewGuid() },
                         request with { SourcePortionId = Guid.NewGuid() }, request with { SourceUom = "OTHER" },
                         request with { CoordinateUnit = slice.CoordinateUnit with { Version = "999" } },
                         request with { ConversionRef = null } })
                await RefuseReceipt(match, wrong, 409, "MATCH_DOMAIN_IDENTITY_CONFLICT");
            await RefuseReceipt(match, request with { ReceiptSliceRef = basis.ReceiptSlices[0].ReceiptSliceRef },
                422, "MATCH_RANGE_INVALID");
        }

        [CurrentPermissionPostgresFact]
        public async Task Match_Handoff_VoidOrStaleNeverSelects()
        {
            var leaves = await SubmitMeasuredBatch(await server.CreateIsolatedDatabaseAsync(), "10", true,
                (h, owner) => new StockIqcResultSourceV1(h.Db, owner, ScopeFence(h)), null, [], "4",
                currentMove: true, policyMinimum: "3", unitsPerBox: 10);
            await using var a = leaves.Single(f => f.Task.BaseSlots.Length == 4);
            var b = leaves.Single(f => f.Task.BaseSlots.Length == 6);
            await GrantAcceptance(a);
            var gr = Acceptance(a);
            var match = new MatchFinanceSourceParticipant(gr);
            var id = a.Task.Receipt;
            foreach (var leaf in leaves)
            {
                await Decide(leaf, await Approve(leaf, await Freeze(leaf, split: leaf == a
                    ? [new("0","3","ACCEPTED"),new("3","4","REJECTED")]
                    : [new("0","5","ACCEPTED"),new("5","6","REJECTED")])));
                await gr.IngestAsync(await GrNotice(leaf), default);
            }
            await gr.ResumeAsync(id, default);
            async Task<MatchReceiptRequest> Request(DecisionFixture leaf, string version)
            {
                var basis = await gr.HandoffAsync(id, leaf.Task.Part, version, version, default);
                return RequestFor(basis, basis.ReceiptSlices.Last());
            }
            var first = await Request(a, "1");
            var second = await Request(b, "1");
            var prior = await match.ReadReceiptAsync(first, default);
            Assert.Equal(30m, Assert.Single(prior.Intersections).BaseQuantity);
            Assert.Equal(50m, Assert.Single((await match.ReadReceiptAsync(second, default)).Intersections).BaseQuantity);
            await RefuseReceipt(match, second with { ReceiptSliceRef = first.ReceiptSliceRef }, 409, "MATCH_SOURCE_CHANGED");
            await RefuseReceipt(match, second with { EffectiveScopeRef = first.EffectiveScopeRef }, 409, "MATCH_SOURCE_CHANGED");
            await ApplyIssued(a);
            await ApplyIssued(b);
            await ApplyLeafVoid(b, 1, [new("0","20"),new("30","60")], [new("20","30")]);
            var stale = await gr.ReadAsync(id, default);
            Assert.Equal(("2", "1"), (stale.RequiredScope, stale.ProjectedScope));
            foreach (var old in new[] { first, second })
            {
                var error = await RefuseReceipt(match, old, 409, "MATCH_SOURCE_SCOPE_CONFLICT");
                Assert.Equal("GR_ACCEPTANCE_SCOPE_CONFLICT", error.InnerException?.Message);
            }
            var next = await SignStockCycle(b,
                [new("0","2","ACCEPTED"),new("3","5","ACCEPTED"),new("5","6","REJECTED")]);
            await ApplyIssued(next);
            // 第二叶还未补齐商业交接，第一叶也不能沿用上次整单投影。
            await RefuseReceipt(match, first, 409, "MATCH_SOURCE_SCOPE_CONFLICT");
            await gr.IngestAsync(await GrNotice(next), default);
            await gr.ResumeAsync(id, default);
            await RefuseReceipt(match, second, 409, "MATCH_SOURCE_SCOPE_CONFLICT");
            var current = await Request(b, "2");
            await RefuseReceipt(match, current with { BasisRevision = "1" }, 409, "MATCH_SOURCE_SCOPE_CONFLICT");
            await RefuseReceipt(match, current with { AcceptanceRef = second.AcceptanceRef }, 409, "MATCH_SOURCE_CHANGED");
            await RefuseReceipt(match, current with { ScopeSetRef = current.ScopeSetRef with { Digest = first.ScopeSetRef.Digest } },
                409, "MATCH_SOURCE_CHANGED");
            var changed = await match.ReadReceiptAsync(current, default);
            Assert.Equal((b.Task.StockRoot, 20m), (changed.Slice.RootId, Assert.Single(changed.Intersections).BaseQuantity));
            var retained = await match.ReadReceiptAsync(await Request(a, "2"), default);
            Assert.Equal(prior.Slice.RootId, retained.Slice.RootId);
            Assert.Equal(prior.Intersections, retained.Intersections);
            Assert.NotEqual(prior.AcceptanceRef, retained.AcceptanceRef);
        }

        [CurrentPermissionPostgresFact]
        public async Task Match_Handoff_HiddenAndMissing()
        {
            await using var f = await InspectedPurchase();
            var db = f.Purchase.H.Db;
            var id = f.Task.Receipt;
            var gr = Acceptance(f);
            await VerifyCommittedInbox(f, await GrNotice(f));
            await gr.ResumeAsync(id, default);
            var basis = await gr.HandoffAsync(id, f.Task.Part, "1", "1", default);
            var request = RequestFor(basis, Assert.Single(basis.ReceiptSlices));
            var match = new MatchFinanceSourceParticipant(gr);
            async Task<(int, int, int, int, int)> Counts() =>
                (await db.ThreeWayMatches.CountAsync(), await db.ThreeWayMatchLines.CountAsync(),
                    await db.ApInvoices.CountAsync(), await db.ApInvoiceLines.CountAsync(),
                    await db.Database.SqlQuery<int>($"""
                        SELECT count(*)::int AS "Value" FROM cp6_pur_gr_v1.acceptance_claims WHERE receipt_id={id}
                        """).SingleAsync());
            var before = await Counts();
            Assert.Equal(0, before.Item3);
            Assert.Equal(90m, Assert.Single((await match.ReadReceiptAsync(request, default)).Intersections).BaseQuantity);
            await using (var tx = await db.Database.BeginTransactionAsync())
            {
                await RefuseReceipt(match, request, 503, "GR_OWNER_TRANSACTION_REQUIRED");
                await tx.RollbackAsync();
            }

            static async Task<byte[]> Hidden(MatchFinanceSourceParticipant source, MatchReceiptRequest input)
            {
                var ex = await RefuseReceipt(source, input, 404, "GR_ORIGINAL_NOT_FOUND");
                return Encoding.UTF8.GetBytes(ex.Message);
            }
            var missing = await Hidden(match, request with { OperationId = Guid.NewGuid() });
            Assert.Equal(missing, await Hidden(match, request with { ReceiptLineId = Guid.NewGuid() }));
            await using var other = await CreateReceiptLeaf(db.Database.GetDbConnection().Database, "60", null, null, null);
            Assert.NotEqual(f.Purchase.H.Tenant, other.H.Tenant);
            await EngineeringAction(other.H, "wms-qc-inspection", "query");
            await EngineeringAction(other.H, "pur-gr", "inspection.read");
            var authority = IqcAuthority(other.H);
            var fence = ScopeFence(other.H);
            var iqc = new IqcInspectionOwnerV1(other.H.Db, authority, fence, other.Gr, other.Inbound, null!, null);
            var foreign = new GoodsReceiptAcceptanceV1(other.H.Db, authority, fence, other.Gr, iqc);
            Assert.Equal(other.Receipt.Id, (await foreign.ReadAsync(other.Receipt.Id, default)).ReceiptId);
            Assert.Equal(missing, await Hidden(new(foreign), request));
            await TaskScope(f, 4);
            Assert.Equal(missing, await Hidden(match, request));
            await TaskScope(f, 5);
            var menu = db.Sys_Menus.Where(m => m.MenuKey == "pur-po");
            Assert.Equal(1, await menu.ExecuteUpdateAsync(s => s.SetProperty(m => m.Enable, false)));
            Assert.Equal(missing, await Hidden(match, request));
            Assert.Equal(1, await menu.ExecuteUpdateAsync(s => s.SetProperty(m => m.Enable, true)));
            await RefuseReceipt(match, request with { BasisRevision = "99" }, 409, "MATCH_SOURCE_SCOPE_CONFLICT");
            var menuId = await menu.Select(m => m.MenuId).SingleAsync();
            Assert.Equal(1, await db.Sys_RoleActions
                .Where(a => a.MenuId == menuId && a.RoleId == 72 && a.ActionCode == "commercial.read")
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.ActionCode, "withdrawn")));
            foreach (var hidden in new[] { request, request with { BasisRevision = "99" },
                         request with { ScopeSetRef = request.ScopeSetRef with { Version = "99" } },
                         request with { ReceiptLineId = Guid.NewGuid() }, request with { Range = new("5", "0") } })
                Assert.Equal(missing, await Hidden(match, hidden));
            Assert.Equal(before, await Counts());
        }

        [CurrentPermissionPostgresFact]
        public async Task Match_Handoff_LatePredecessorKeepsDecisionIdentity()
        {
            await using var f = await InspectedPurchase();
            var gr = Acceptance(f);
            var old = await GrNotice(f);
            await Decide(f, await Approve(f, await Freeze(f, "DELTA",
                [new("0","25","HOLD")], [new("0","25")])));
            var next = await GrNotice(f);
            Assert.Equal("GAP", (await gr.IngestAsync(next, default)).State);
            var result = await gr.ResumeAsync(f.Task.Receipt, default);
            Assert.Equal("SUPERSEDED", (await gr.IngressAsync(old.MessageId, default)).State);
            Assert.Equal("APPLIED", (await gr.IngressAsync(next.MessageId, default)).State);
            var basis = await gr.HandoffAsync(f.Task.Receipt, f.Task.Part, "1", "1", default);
            var observation = await new MatchFinanceSourceParticipant(gr)
                .ReadReceiptAsync(RequestFor(basis, Assert.Single(basis.ReceiptSlices)), default);
            Assert.Equal(result.ApplicationId, Guid.Parse(observation.AcceptanceRef.Id));
            var accepted = Assert.Single(observation.Intersections);
            Assert.Equal(new FulfilmentRangeV1("25.00000000", "90.00000000"), accepted.Range);
            Assert.Equal((await IssuedForStock(f)).ScopeProof.DecisionRef, accepted.DecisionRef);
            Assert.Equal([new("0.00000000","25.00000000"), new("90.00000000","100.00000000")],
                observation.UnverifiedRanges);
        }

        [CurrentPermissionPostgresFact]
        public async Task Match_Handoff_RejectsIncompleteOrForeignReferences()
        {
            await using var f = await InspectedPurchase();
            var gr = Acceptance(f);
            await gr.IngestAsync(await GrNotice(f), default);
            await gr.ResumeAsync(f.Task.Receipt, default);
            var basis = await gr.HandoffAsync(f.Task.Receipt, f.Task.Part, "1", "1", default);
            var request = RequestFor(basis, Assert.Single(basis.ReceiptSlices));
            var match = new MatchFinanceSourceParticipant(gr);
            var original = request.ReceiptSliceRef;
            Assert.Equal(GoodsReceiptWireV1.Producer, original.Owner);
            var missingOwner = System.Text.Json.JsonSerializer.Serialize(new { original.Id, original.Version, original.Digest });
            Assert.Throws<System.Text.Json.JsonException>(() =>
                System.Text.Json.JsonSerializer.Deserialize<FulfilmentRefV1>(missingOwner));
            // 已有 GR 引用仅作预期。缺整份引用、空字段、其他提供方或只改一个字段均不得命中。
            foreach (var bad in new[] { request with { ScopeSetRef = null! },
                         request with { AcceptanceRef = request.AcceptanceRef with { Digest = null! } },
                         request with { EffectiveScopeRef = request.EffectiveScopeRef with { Id = "" } },
                         request with { ReceiptSliceRef = original with { Owner = basis.OriginalCommercialRef.Owner } },
                         request with { ReceiptSliceRef = original with { Version = "2" } },
                         request with { ReceiptSliceRef = original with { Digest = basis.AcceptanceRef.Digest } },
                         request with { ReceiptSliceRef = original with { Id = Guid.NewGuid().ToString("D") } } })
                await RefuseReceipt(match, bad, 409, "MATCH_SOURCE_CHANGED");
            var read = await match.ReadReceiptAsync(request, default);
            Assert.Equal(original, read.Slice.ReceiptSliceRef);
            Assert.Equal((basis.PoId, basis.PoRevisionId, basis.PoLineId, basis.ScheduleId),
                (read.PoId, read.PoRevisionId, read.PoLineId, read.ScheduleId));
        }
    }
}
