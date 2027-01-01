using System.Collections.Immutable;
using System.Text;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Pur;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    public sealed partial class PurchaseReceiptAdmissionPostgreSqlTests
    {
        private static ReturnSourceSelection SelectOriginal(GrHandoffSliceV1 slice, string from, string to) =>
            new(slice.ReceiptSliceRef, slice.SourcePortionId, slice.SourceUom, new(from, to));

        private static ReturnSourceRequest ReturnRequest(GrHandoffBasisV1 basis, params ReturnSourceSelection[] selections)
        {
            var line = basis.ReceiptSlices.First();
            return new(basis.OperationId, basis.ReceiptLineId, basis.ScopeSetRef, basis.EffectiveScopeRef,
                basis.ReceiptFactRef, basis.BasisRevision, basis.AcceptanceRef, basis.PoId, basis.PoRevisionId,
                basis.PoLineId, basis.ScheduleId, basis.OriginalCommercialRef, basis.CurrencyCode, line.RootId,
                line.CoordinateUnit, line.ConversionRef, selections.ToImmutableArray());
        }

        private static async Task<OrderPriceCorrectionException> RefuseReturn(PurchaseReturnService service,
            ReturnSourceRequest request, string code, int status = 409)
        {
            var error = await Assert.ThrowsAsync<OrderPriceCorrectionException>(() => service.ReadSourceAsync(request, default));
            Assert.Equal((status, code), (error.Status, error.Message));
            return error;
        }

        [CurrentPermissionPostgresFact]
        public async Task Return_Source_Original100Selected20()
        {
            await using var f = await InspectedPurchase();
            var gr = Acceptance(f);
            await gr.IngestAsync(await GrNotice(f), default);
            await gr.ResumeAsync(f.Task.Receipt, default);
            var basis = await gr.HandoffAsync(f.Task.Receipt, f.Task.Part, "1", "1", default);
            var slice = Assert.Single(basis.ReceiptSlices);
            Assert.Equal(new FulfilmentRangeV1("0.00000000", "100.00000000"), slice.StockSubject.Range);
            var before = await Effects(f);
            var original = InboundReceiptContractV1.Hash(basis);
            var service = new PurchaseReturnService(gr);
            var selected = SelectOriginal(slice, "10", "30");
            var result = await service.ReadSourceAsync(ReturnRequest(basis, selected), default);
            Assert.Equal(20m, result.SelectedBaseQuantity);
            Assert.Equal(20m, result.SelectedSourceQuantity);
            Assert.Equal(original, InboundReceiptContractV1.Hash(result.Basis));
            var piece = Assert.Single(result.Pieces);
            Assert.Equal(new FulfilmentRangeV1("10.00000000", "30.00000000"), piece.Range);
            Assert.Equal(slice, piece.Slice);
            Assert.Equal(f.Task.StockRoot, piece.Slice.RootId);
            Assert.True(piece.HasFullAcceptanceEvidence);
            Assert.False(result.Basis.CreatesMatchOrReturnPermission);
            Assert.Equal([ReturnSourceGap.SupplierApplication, ReturnSourceGap.SupplierAgreement,
                ReturnSourceGap.IndependentApproval, ReturnSourceGap.DomainProtection, ReturnSourceGap.QualityReturnPurpose,
                ReturnSourceGap.StockReturnPurpose, ReturnSourceGap.PhysicalPosition], result.Missing.ToArray());

            var first = SelectOriginal(slice, "10", "20");
            var second = SelectOriginal(slice, "20", "30");
            var ten = await service.ReadSourceAsync(ReturnRequest(basis, first), default);
            Assert.Equal(10m, ten.SelectedBaseQuantity);
            var adjacent = await service.ReadSourceAsync(ReturnRequest(basis, first, second), default);
            Assert.Equal(20m, adjacent.SelectedBaseQuantity);
            Assert.Equal([10m, 10m], adjacent.Pieces.Select(p => p.BaseQuantity).ToArray());
            Assert.Equal("20.00000000", adjacent.Pieces[1].Range.From);
            var mixed = await service.ReadSourceAsync(ReturnRequest(basis, SelectOriginal(slice, "80", "100")), default);
            Assert.Equal(20m, mixed.SelectedBaseQuantity);
            Assert.False(Assert.Single(mixed.Pieces).HasFullAcceptanceEvidence);
            Assert.Equal("90.00000000", Assert.Single(mixed.Basis.AcceptedRanges).To);
            Assert.Contains(ReturnSourceGap.QualityReturnPurpose, mixed.Missing);

            foreach (var other in new[] { first, SelectOriginal(slice, "15", "30"), SelectOriginal(slice, "12", "14") })
                await RefuseReturn(service, ReturnRequest(basis, first, other), "RET_RANGE_OVERLAP");
            await RefuseReturn(service, ReturnRequest(basis, first, second with { SourcePortionId = Guid.NewGuid() }),
                "RET_PART_MULTI_PORTION", 422);
            await RefuseReturn(service, ReturnRequest(basis, first, second with { SourceUom = "OTHER" }),
                "RET_PART_MULTI_PORTION", 422);
            await RefuseReturn(service, ReturnRequest(basis, second, first), "RET_SCOPE_NOT_EFFECTIVE");
            await RefuseReturn(service, ReturnRequest(basis), "RET_SCOPE_NOT_EFFECTIVE");
            foreach (var invalid in new FulfilmentRangeV1[] { new("20", "20"), new("90", "80"), new("95", "101") })
                await RefuseReturn(service, ReturnRequest(basis, first, second with { Range = invalid }), "RET_SCOPE_NOT_EFFECTIVE");
            Assert.Equal(before, await Effects(f));
            Assert.Equal(original, InboundReceiptContractV1.Hash(
                await gr.HandoffAsync(f.Task.Receipt, f.Task.Part, "1", "1", default)));
        }

        [CurrentPermissionPostgresFact]
        public async Task Return_Source_VoidKeepsCoordinatesAndChecksEveryEndpoint()
        {
            var trace = new ReceiptReadTrace();
            await using var f = Assert.Single(await SubmitMeasuredBatch(await server.CreateIsolatedDatabaseAsync(), "10", true,
                (h, owner) => new StockIqcResultSourceV1(h.Db, owner, ScopeFence(h)), 9, [trace],
                currentMove: true, policyMinimum: "8", unitsPerBox: 10));
            await GrantAcceptance(f);
            await Decide(f, await Approve(f, await Freeze(f, split:
                [new("0", "9", "ACCEPTED"), new("9", "10", "REJECTED")])));
            var gr = Acceptance(f);
            var id = f.Task.Receipt;
            await ApplyIssued(f);
            await gr.IngestAsync(await GrNotice(f), default);
            await gr.ResumeAsync(id, default);
            var service = new PurchaseReturnService(gr);
            var original = await gr.HandoffAsync(id, f.Task.Part, "1", "1", default);
            var old = ReturnRequest(original, SelectOriginal(Assert.Single(original.ReceiptSlices), "10", "50"));
            Assert.Equal(40m, (await service.ReadSourceAsync(old, default)).SelectedBaseQuantity);
            await ApplyLeafVoid(f, 1, [new("0", "20"), new("40", "100")], [new("20", "40")]);
            var stale = await gr.ReadAsync(id, default);
            Assert.Equal(("2", "1"), (stale.RequiredScope, stale.ProjectedScope));
            await RefuseReturn(service, old, "GR_ACCEPTANCE_SCOPE_CONFLICT");
            var next = await SignStockCycle(f,
                [new("0", "2", "ACCEPTED"), new("4", "9", "ACCEPTED"), new("9", "10", "REJECTED")]);
            await gr.IngestAsync(await GrNotice(next), default);
            Assert.Equal("70.00000000", (await gr.ResumeAsync(id, default)).Accepted);
            await RefuseReturn(service, old, "GR_ACCEPTANCE_SCOPE_CONFLICT");
            var basis = await gr.HandoffAsync(id, f.Task.Part, "2", "2", default);
            var left = basis.ReceiptSlices.Single(s => s.StockSubject.Range.From == "0.00000000");
            var right = basis.ReceiptSlices.Single(s => s.StockSubject.Range.From == "40.00000000");
            var first = SelectOriginal(left, "10", "20");
            var tail = SelectOriginal(right, "90", "100");
            var request = ReturnRequest(basis, first, tail);
            // 夹具读取检验历史会提交自己的读事务，在退货读取计数前取得对照原件。
            var decision = (await IssuedForStock(next)).ScopeProof.DecisionRef;
            var before = (trace.Reads, trace.Commits);
            var observation = await service.ReadSourceAsync(request, default);
            Assert.Equal((before.Reads + 1, before.Commits), (trace.Reads, trace.Commits));
            Assert.Null(f.Purchase.H.Db.Database.CurrentTransaction);
            Assert.Equal((20m, 2m), (observation.SelectedBaseQuantity, observation.SelectedSourceQuantity));
            Assert.Collection(observation.Pieces, p =>
            {
                Assert.Equal(left, p.Slice);
                Assert.True(p.HasFullAcceptanceEvidence);
                Assert.Equal(new FulfilmentRangeV1("10.00000000", "20.00000000"), p.Range);
            }, p =>
            {
                Assert.Equal(right, p.Slice);
                Assert.Equal(("BOX", "6.00000000"), (p.Slice.SourceUom, p.Slice.SourceQuantity));
                Assert.NotNull(p.Slice.ConversionRef);
                Assert.Equal(new FulfilmentRangeV1("90.00000000", "100.00000000"), p.Range);
                Assert.Equal((10m, 1m), (p.BaseQuantity, p.SourceQuantity));
                Assert.False(p.HasFullAcceptanceEvidence);
            });
            Assert.Contains(ReturnSourceGap.StockReturnPurpose, observation.Missing);
            Assert.Contains(ReturnSourceGap.QualityReturnPurpose, observation.Missing);
            Assert.Equal(decision, Assert.Single(observation.Basis.RelatedOwnerReceipts));
            var onlyTail = await service.ReadSourceAsync(ReturnRequest(basis, tail), default);
            Assert.Equal(10m, onlyTail.SelectedBaseQuantity);
            Assert.False(Assert.Single(onlyTail.Pieces).HasFullAcceptanceEvidence);
            Assert.Equal(80m, (await service.ReadSourceAsync(ReturnRequest(basis,
                SelectOriginal(left, "0", "20"), SelectOriginal(right, "40", "100")), default)).SelectedBaseQuantity);

            // 同样的数量既不能换成洞内坐标，也不能挂在另一片上。第二段失败时没有第一段的部分结果。
            foreach (var invalid in new[] { SelectOriginal(left, "10", "50"), SelectOriginal(right, "10", "50"),
                         SelectOriginal(left, "30", "40"), SelectOriginal(right, "10", "20") })
                await RefuseReturn(service, ReturnRequest(basis, invalid), "RET_SCOPE_NOT_EFFECTIVE");
            await RefuseReturn(service, ReturnRequest(basis, first, SelectOriginal(left, "90", "100")), "RET_SCOPE_NOT_EFFECTIVE");
            await RefuseReturn(service, request with { BasisRevision = "1" }, "GR_ACCEPTANCE_SCOPE_CONFLICT");
            await RefuseReturn(service, request with { ScopeSetRef = original.ScopeSetRef }, "GR_ACCEPTANCE_SCOPE_CONFLICT");
            foreach (var invalid in new[] { request with { AcceptanceRef = original.AcceptanceRef },
                         request with { ReceiptFactRef = original.ReceiptFactRef },
                         request with { EffectiveScopeRef = original.EffectiveScopeRef },
                         request with { ConversionRef = null }, request with { ConversionRef = original.AcceptanceRef },
                         request with { Selections = [first, tail with { ReceiptSliceRef = old.Selections[0].ReceiptSliceRef }] } })
                await RefuseReturn(service, invalid, "RET_SOURCE_IDENTITY_CONFLICT");

            var exact = await service.ReadSourceAsync(ReturnRequest(basis, SelectOriginal(right, "40.00001", "40.00002")), default);
            Assert.Equal((0.00001m, 0.000001m), (exact.SelectedBaseQuantity, exact.SelectedSourceQuantity));
            foreach (var range in new FulfilmentRangeV1[] { new("40.000001", "50.000001"), new("40", "50.00000001"),
                         new("40.000000001", "41"), new("4e1", "41"), new("-1", "41"), new("", "41") })
                await RefuseReturn(service, ReturnRequest(basis, first, tail with { Range = range }), "RET_QUANTITY_PRECISION", 422);
            Assert.Equal(before.Commits, trace.Commits);
        }

        [CurrentPermissionPostgresFact]
        public async Task Return_Source_OnlyCommittedAndCurrentlyReadable()
        {
            await using var f = await InspectedPurchase();
            var db = f.Purchase.H.Db;
            var gr = Acceptance(f);
            await VerifyCommittedInbox(f, await GrNotice(f));
            await gr.ResumeAsync(f.Task.Receipt, default);
            var basis = await gr.HandoffAsync(f.Task.Receipt, f.Task.Part, "1", "1", default);
            var selected = SelectOriginal(Assert.Single(basis.ReceiptSlices), "10", "20");
            var request = ReturnRequest(basis, selected);
            var service = new PurchaseReturnService(gr);
            var effects = await Effects(f);
            Assert.Equal(10m, (await service.ReadSourceAsync(request, default)).SelectedBaseQuantity);
            await using (var tx = await db.Database.BeginTransactionAsync())
            {
                await RefuseReturn(service, request, "GR_OWNER_TRANSACTION_REQUIRED", 503);
                await tx.RollbackAsync();
            }

            static async Task<byte[]> Hidden(PurchaseReturnService reader, ReturnSourceRequest input)
            {
                var error = await RefuseReturn(reader, input, "GR_ORIGINAL_NOT_FOUND", 404);
                Assert.Null(error.InnerException);
                return Encoding.UTF8.GetBytes(error.Message);
            }
            var missing = await Hidden(service, request with { OperationId = Guid.NewGuid() });
            var absentLine = request with { ReceiptLineId = Guid.NewGuid() };
            Assert.Equal(missing, await Hidden(service, absentLine));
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
            await using var peerDb = PeerContext(f);
            var peer = new PurchaseReturnService(AcceptancePeer(f, peerDb, f.Professional.First).Owner);
            Assert.Equal(10m, (await peer.ReadSourceAsync(request, default)).SelectedBaseQuantity);
            // 本人范围仍允许原经办人，但另一位读者失去该行的可见性。
            await TaskScope(f, 1);
            Assert.Equal(10m, (await service.ReadSourceAsync(request, default)).SelectedBaseQuantity);
            Assert.Equal(missing, await Hidden(peer, request));
            Assert.Equal(missing, await Hidden(peer, absentLine));
            await TaskScope(f, 4);
            Assert.Equal(missing, await Hidden(service, request));
            Assert.Equal(missing, await Hidden(service, absentLine));
            await TaskScope(f, 5);
            var menu = db.Sys_Menus.Where(m => m.MenuKey == "pur-po");
            Assert.Equal(1, await menu.ExecuteUpdateAsync(s => s.SetProperty(m => m.Enable, false)));
            Assert.Equal(missing, await Hidden(service, request));
            Assert.Equal(1, await menu.ExecuteUpdateAsync(s => s.SetProperty(m => m.Enable, true)));
            var unknownVersion = request with { BasisRevision = "99" };
            await RefuseReturn(service, unknownVersion, "GR_ACCEPTANCE_SCOPE_CONFLICT");
            var menuId = await menu.Select(m => m.MenuId).SingleAsync();
            Assert.Equal(1, await db.Sys_RoleActions
                .Where(a => a.MenuId == menuId && a.RoleId == 72 && a.ActionCode == "commercial.read")
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.ActionCode, "withdrawn")));
            foreach (var hidden in new[] { request, absentLine, unknownVersion,
                         request with { ScopeSetRef = request.ScopeSetRef with { Version = "99" } },
                         request with { AcceptanceRef = request.AcceptanceRef with { Id = Guid.NewGuid().ToString("D") } },
                         request with { ScopeSetRef = null!, Selections = [] },
                         request with { Selections = [selected with { ReceiptSliceRef = null! }] },
                         request with { Selections = [selected, selected] } })
                Assert.Equal(missing, await Hidden(service, hidden));
            Assert.Equal(effects, await Effects(f));
        }

        [CurrentPermissionPostgresFact]
        public async Task Return_Source_LateDecisionAndOriginalReferences()
        {
            await using var f = await InspectedPurchase();
            var gr = Acceptance(f);
            var prior = await GrNotice(f);
            await Decide(f, await Approve(f, await Freeze(f, "DELTA",
                [new("0", "25", "HOLD")], [new("0", "25")])));
            var next = await GrNotice(f);
            Assert.Equal("GAP", (await gr.IngestAsync(next, default)).State);
            var applied = await gr.ResumeAsync(f.Task.Receipt, default);
            Assert.Equal("SUPERSEDED", (await gr.IngressAsync(prior.MessageId, default)).State);
            Assert.Equal("APPLIED", (await gr.IngressAsync(next.MessageId, default)).State);
            var basis = await gr.HandoffAsync(f.Task.Receipt, f.Task.Part, "1", "1", default);
            var slice = Assert.Single(basis.ReceiptSlices);
            var selected = SelectOriginal(slice, "0", "25");
            var request = ReturnRequest(basis, selected);
            var service = new PurchaseReturnService(gr);
            var reference = slice.ReceiptSliceRef;
            var result = await service.ReadSourceAsync(request with
            {
                OriginalCommercialRef = basis.OriginalCommercialRef with { Id = basis.PoRevisionId.ToString("N").ToUpperInvariant() },
                Selections = [selected with { ReceiptSliceRef = reference with { Id = reference.Id.ToUpperInvariant() } }]
            }, default);
            Assert.Equal(reference, Assert.Single(result.Pieces).Slice.ReceiptSliceRef);
            Assert.Equal(applied.ApplicationId, Guid.Parse(result.Basis.AcceptanceRef.Id));
            Assert.False(result.Pieces[0].HasFullAcceptanceEvidence);
            Assert.Equal((await IssuedForStock(f)).ScopeProof.DecisionRef, Assert.Single(result.Basis.AcceptedRanges).BasisRef);
            Assert.Contains(ReturnSourceGap.QualityReturnPurpose, result.Missing);
            foreach (var bad in new[] { request with { RootId = Guid.NewGuid() }, request with { PoId = Guid.NewGuid() },
                         request with { PoRevisionId = Guid.NewGuid() }, request with { PoLineId = Guid.NewGuid() },
                         request with { ScheduleId = Guid.NewGuid() }, request with { CurrencyCode = "XXX" },
                         request with { CoordinateUnit = slice.CoordinateUnit with { Version = "999" } },
                         request with { ScopeSetRef = null! }, request with { BasisRevision = null! },
                         request with { ScopeSetRef = basis.ScopeSetRef with { Digest = "" } },
                         request with { EffectiveScopeRef = basis.EffectiveScopeRef with { Id = "" } },
                         request with { OriginalCommercialRef = basis.OriginalCommercialRef with { Version = "2" } },
                         request with { ReceiptFactRef = basis.ReceiptFactRef with { Owner = "OTHER" } },
                         request with { AcceptanceRef = basis.AcceptanceRef with { Digest = null! } },
                         request with { Selections = [selected with { ReceiptSliceRef = null! }] },
                         request with { Selections = [selected with { ReceiptSliceRef = reference with { Digest = basis.AcceptanceRef.Digest } }] },
                         request with { Selections = [selected with { SourcePortionId = Guid.NewGuid() }] },
                         request with { Selections = [selected with { SourceUom = "OTHER" }] } })
                await RefuseReturn(service, bad, "RET_SOURCE_IDENTITY_CONFLICT");
        }

        [CurrentPermissionPostgresFact]
        public async Task Return_Source_SameVersionCannotSwapLeaves()
        {
            var leaves = await SubmitMeasuredBatch(await server.CreateIsolatedDatabaseAsync(), "10", true,
                (h, owner) => new StockIqcResultSourceV1(h.Db, owner, ScopeFence(h)), null, [], "4",
                currentMove: true, policyMinimum: "3", unitsPerBox: 10);
            await using var a = leaves.Single(f => f.Task.BaseSlots.Length == 4);
            var b = leaves.Single(f => f.Task.BaseSlots.Length == 6);
            await GrantAcceptance(a);
            var gr = Acceptance(a);
            foreach (var leaf in leaves)
            {
                await Decide(leaf, await Approve(leaf, await Freeze(leaf, split: leaf == a
                    ? [new("0", "3", "ACCEPTED"), new("3", "4", "REJECTED")]
                    : [new("0", "5", "ACCEPTED"), new("5", "6", "REJECTED")])));
                await gr.IngestAsync(await GrNotice(leaf), default);
            }
            await gr.ResumeAsync(a.Task.Receipt, default);
            var first = await gr.HandoffAsync(a.Task.Receipt, a.Task.Part, "1", "1", default);
            var second = await gr.HandoffAsync(a.Task.Receipt, b.Task.Part, "1", "1", default);
            var left = Assert.Single(first.ReceiptSlices);
            var right = Assert.Single(second.ReceiptSlices);
            Assert.NotEqual(left.RootId, right.RootId);
            var service = new PurchaseReturnService(gr);
            var request = ReturnRequest(second, SelectOriginal(right, "10", "20"));
            foreach (var bad in new[] { request with { RootId = left.RootId },
                         request with { EffectiveScopeRef = first.EffectiveScopeRef },
                         request with { ReceiptLineId = first.ReceiptLineId },
                         request with { Selections = [SelectOriginal(left, "10", "20")] } })
                await RefuseReturn(service, bad, "RET_SOURCE_IDENTITY_CONFLICT");
            var actual = await service.ReadSourceAsync(request, default);
            Assert.Equal(right, Assert.Single(actual.Pieces).Slice);
            Assert.Equal(10m, actual.SelectedBaseQuantity);

            // 同一行混用份额或单位，错误不得随有误段的位置改变。
            var early = SelectOriginal(right, "10", "20");
            var late = SelectOriginal(right, "20", "30");
            var otherPortion = Guid.NewGuid();
            foreach (var mixed in new[]
            {
                ReturnRequest(second, early, late with { SourcePortionId = otherPortion }),
                ReturnRequest(second, early with { SourcePortionId = otherPortion }, late),
                ReturnRequest(second, early, late with { SourceUom = "OTHER" }),
                ReturnRequest(second, early with { SourceUom = "OTHER" }, late)
            })
                await RefuseReturn(service, mixed, "RET_PART_MULTI_PORTION", 422);
        }
    }
}
