using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using CP6.Entity.DomainModels.Plm;
using CP6.Tests.Platform;
using Microsoft.EntityFrameworkCore;
using System.Globalization;
using System.Text.Json;
using static CP6.Core.Services.Mes.MaterialValuesV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static MatEvidence MaterialProof(string owner, string id) =>
        new(new(owner, id, "1"), MaterialValuesV1.Digest(new { owner, id, mode = "DEMO" }));

    // 隔离上游只提供工程发生、授权、派生份额和原动作证据。禁止传入 WO 行号、义务号、MAT 回执或净量。
    private sealed class SimulatedMaterialSources(ReturnStockDimensionsV1 dimensions, string transferred, string retained)
        : IWorkOrderMaterialPlanSourceV1, IMaterialReadSourceV1
    {
        internal WorkOrderMaterialPlanV1 Plan = null!;
        internal Guid Pool;
        internal Guid? Side;
        internal MaterialClaimV1[] Grants = [];
        internal MaterialPhysicalV1[] Movements = [];
        internal MaterialPendingV1[] Pending = [];
        internal MaterialPendingV1[] SecondPagePending = [];
        internal bool Authorized = true;
        internal bool RejectFinal;
        internal bool HideOriginal;
        internal bool Service = true;
        internal string Mode = "DEMO";
        internal bool Gap;
        internal bool Duplicate;
        internal bool RejectCreation;
        internal int Confirmations;
        internal MatEvidence? Replaced;
        private Guid _transaction;
        internal const string BudgetJournal = "Test.SIMULATED.MaterialBudget";

        public Task<MaterialPlanBatchV1> HoldAsync(CP6Context db, ScopeAuthorizationLeaseV1 lease, ExecutionIntentIdentity intent,
            Guid? sourcePortionId, WorkOrderManufacturingSnapshotV1 snapshot, CancellationToken ct)
        {
            _transaction = db.Database.CurrentTransaction!.TransactionId;
            Assert.Same(db, lease.Database);
            var m = snapshot.Materials[0];
            var unit = m.Occurrence.UnitRef!;
            MatQuantity Q(string n) => new(n, new(unit.Owner, unit.Id.ToString("D"), unit.Version));
            var total = Format(MaterialValuesV1.Number(transferred) + MaterialValuesV1.Number(retained));
            MatEvidence P(string name) => MaterialProof("PLANNING", name);
            MatEvidence E(string name) => MaterialProof("PLM", name);
            var portions = new List<MaterialPortionV1>
            {
                new("to-wo", "TRANSFERRED", new("piece", "0", transferred), Q(transferred), P("start"), P("held"))
            };
            if (retained != "0") portions.Add(new("at-source", "RETAINED", new("piece", transferred, total), Q(retained),
                P("remainder"), P("still-held")));
            Plan = new(m.Occurrence.OccurrenceId, Assert.Single(m.OperationOccurrenceIds), m.Bom, MaterialValuesV1.Digest(m),
                m.Specification!, P("derived"), P("position"), P("lineage"), P("need").Ref,
                new("pieces","1",portions.Select(p => p.Range).ToArray()), E("unit"), E("usage"), E("loss"),
                Q(transferred), Q(total), portions.ToArray(), dimensions.ProductRef, dimensions.BaseUomRef, E("mapping"),
                P("allocation"), "1", "1");
            var lines = snapshot.Materials.Select((material,i) => i == 0 ? Plan : Plan with
            {
                OccurrenceId = material.Occurrence.OccurrenceId, Specification = material.Specification!,
                FrozenBindingDigest = MaterialValuesV1.Digest(material), DerivedOccurrence = P("second-position"),
                Allocation = P("second-allocation")
            }).ToArray();
            return Task.FromResult(new MaterialPlanBatchV1(db.CurrentTenantId, ScopeEnvironment, "DEMO", intent.ReservedRoot,
                sourcePortionId, intent.RequestDigest, lines));
        }

        public async Task RecordTransfersAsync(CP6Context db, ScopeAuthorizationLeaseV1 lease,
            WorkOrderIntakeReceiptV1 receipt, MaterialTransitionV1[] transfers, CancellationToken ct)
        {
            Assert.Equal(_transaction, db.Database.CurrentTransaction!.TransactionId);
            Assert.All(transfers, x => Assert.Equal(receipt.SnapshotDigest, x.Binding.SnapshotDigest));
            var actor = await db.Database.SqlQuery<Guid>($"""
                SELECT actor_id AS "Value" FROM cp6_main_owner_v1.operations
                WHERE tenant_id={db.CurrentTenantId} AND owner={WorkOrderService.IntakeJournal} AND operation_id={receipt.WorkOrderId}
                """).SingleAsync(ct);
            await new MainOwnerOperationJournalV1(db).Store(BudgetJournal, BudgetJournal, receipt.WorkOrderId,
                actor, MaterialValuesV1.Bytes(receipt), transfers, [receipt.SnapshotId], new { simulation = true }, ct);
        }

        public async Task ConfirmAsync(CP6Context db, ScopeAuthorizationLeaseV1 lease, MaterialPlanBatchV1 batch, CancellationToken ct)
        {
            Assert.Equal(_transaction, db.Database.CurrentTransaction!.TransactionId);
            Assert.Equal(MaterialValuesV1.Digest(Plan), MaterialValuesV1.Digest(batch.Lines[0]));
            if (++Confirmations == 2 && RejectCreation)
            {
                // 第二份上游分配撤销时，两行均已写入，普通已提交读取仍不能看见它们。
                Assert.Equal(2,batch.Lines.Length);
                var staged = await db.Database.SqlQuery<Guid>($"""
                    SELECT snapshot_id AS "Value" FROM cp6_mes_material_v1.wo_lines
                    WHERE tenant_id={batch.TenantId} AND root_id={batch.RootId}
                    """).ToArrayAsync(ct);
                Assert.Equal(2,staged.Length);
                Assert.Empty(await MaterialLedgerV1.List(db,batch.RootId,staged[0],ct));
                throw new OrderPriceCorrectionException("SIMULATED_SOURCE_REVOKED", 409);
            }
        }

        public Task<MaterialReadGrantV1?> AuthorizeAsync(CP6Context db, Guid actorId, MatBinding binding,
            string permission, CancellationToken ct) =>
            Task.FromResult<MaterialReadGrantV1?>(Authorized ? new(actorId, db.CurrentTenantId, ScopeEnvironment, Mode,
                "PLANNING", permission, BindingProof(binding), binding.ExecutionScope, binding.Purpose,
                Service ? actorId : null) : null);

        public Task<bool> CanDiscloseAsync(CP6Context db, MaterialReadGrantV1 grant, MaterialSourceWindowV1 original,
            CancellationToken ct) => Task.FromResult(!HideOriginal && original.Binding == grant.Binding && original.TenantId == grant.TenantId);

        internal MatEvidence Transition = null!;
        public Task<MaterialSourceWindowV1> HoldAsync(CP6Context db, MaterialReadGrantV1 grant, CancellationToken ct)
        {
            MatEvidence EvidenceFor(string name) => MaterialProof("MES_MAT", name);
            var first = new MaterialFactPageV1(1, 0, EvidenceFor("1"), Grants, Movements, Pending);
            var second = new MaterialFactPageV1(2, 1, EvidenceFor("2"), Duplicate ? Grants : [], [], SecondPagePending);
            return Task.FromResult(new MaterialSourceWindowV1(db.CurrentTenantId, ScopeEnvironment, "DEMO", Replaced ?? grant.Binding,
                Transition, Plan.SourceLineage, EvidenceFor("use"), Side is { } line ? [Pool,line] : [Pool],
                2, Gap ? [second] : [second, first],
                EvidenceFor("complete"), Plan.Portions.Select(p => p.Protection).ToArray()));
        }
        public Task ConfirmAsync(CP6Context db, MaterialReadGrantV1 grant, MaterialSourceWindowV1 window, CancellationToken ct)
        {
            if (RejectFinal) throw new OrderPriceCorrectionException("SIMULATED_SOURCE_REVOKED", 403);
            return Task.CompletedTask;
        }
    }

    private sealed record MaterialCase(MaterialObligationOwnerV1 Owner, SimulatedMaterialSources Source,
        StockCutRestrictionFixture Restrictions, Guid Id, Guid Claim, Guid Position, Guid Operation, OperationsOwnerV1 Authority,
        WorkOrderIntakeReceiptV1 Receipt, WorkOrderManufacturingSnapshotV1 Snapshot, MaterialLedgerV1.Head Head,
        StockControlReceiptV1 Reservation, ReturnStockDimensionsV1 Dimensions, Guid StockRoot);

    private static OperationsOwnerV1 MaterialAuthority(Harness h)
    {
        var catalog = new AuthorizationCatalogStoreV1();
        catalog.RegisterScope("mes-work-order", "工单", [1,2,3,4,5], 5);
        catalog.RegisterFields("mes-work-order", []);
        catalog.RegisterScope("wms-stock", "库存", [1,2,3,4,5], 1);
        catalog.RegisterFields("wms-stock", [new("UnitPrice", "单价")]);
        catalog.Seal();
        return new(h.Db, new OperationsHttp { HttpContext = h.Http }, _ => Task.FromResult(h.User), catalog.Capture);
    }

    private async Task<MaterialCase> MaterialScenario(Harness h, string transferred = "60", string retained = "0",
        bool rejectCreation = false, bool physical = false)
    {
        var scenario = await PhysicalReturnSetup(h, originalRoot: false, quantity: 100m);
        if (!physical)
        {
            var work = await PreparePhysical(scenario, "0", "100");
            await scenario.Owner.CommitPhysicalReturnAsync(scenario.Approval.Application.ApplicationId, work.Work.WorkId,
                Guid.NewGuid(), PhysicalAction(work));
        }
        var dims = scenario.Case.Dimensions;
        foreach (var action in new[] { "query", "add", ViewPermission, ReadPermission })
            await EngineeringAction(h, "mes-work-order", action);
        await EngineeringAction(h, "wms-stock", "edit");
        if (!await h.Db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_scope_authorization_v1.fences WHERE tenant_id={h.Tenant}
              AND environment_id={ScopeEnvironment} AND logical_domain='WF_AUTH') AS "Value"
            """).SingleAsync())
            await RegisterScope(h);
        var source = new SimulatedMaterialSources(dims, transferred, retained) { RejectCreation = rejectCreation };
        var authority = MaterialAuthority(h);
        var fence = ScopeFence(h);
        var wo = new WorkOrderService(h.Db, new MesSequenceService(h.Db), new NoOpWmsBridgeHook(), authority, fence,
            new("DEMO"), materialPlans: source);
        var version = (await wo.CreationContextAsync()).AuthorityVersion;
        // 输入来自隔离的工程、REL 及执行意图上游。实际工序映射、材料构造和建单落库使用生产方法。
        EngineeringSourceRefV1 EngineeringRef(string owner, Guid? id = null) =>
            new(owner, id ?? Guid.NewGuid(), "1", MaterialValuesV1.Digest(owner));
        ReleaseUseRef Rel(EngineeringSourceRefV1 r) => new(r.Owner, r.Id, r.Version, r.Digest);
        var site = EngineeringRef(EngineeringProductValuesV1.SiteOwner, dims.SiteId);
        var operation = Guid.NewGuid();
        var position = Guid.NewGuid();
        var request = new ExecutionIntentRequest("simulation-" + Guid.NewGuid(), new(h.Tenant, h.User, ScopeEnvironment, "DEMO"),
            Guid.NewGuid(), MaterialValuesV1.Digest("dispatch"), EngineeringRef("Main.Plm.EngineeringBaseline.v1"),
            MaterialValuesV1.Digest("manifest"), site, "TRIAL", "0", "1", "EA");
        var bytes = MaterialValuesV1.Bytes(request);
        var intent = new ExecutionIntentOriginal(new(request.ExecutionRequestKey, Guid.NewGuid(), Hash(bytes)), h.User,
            DateTime.UtcNow, request, bytes);
        var root = intent.Identity.ReservedRoot;
        var product = new EngineeringProductRefV1(EngineeringProductValuesV1.Owner, Guid.NewGuid(),"1", MaterialValuesV1.Digest("product"));
        var origin = new EngineeringRevisionRefV1("Main.Plm.EngineeringRevision.v1", Guid.NewGuid(), "1", MaterialValuesV1.Digest("origin"));
        var technical = new ReleaseUseTechnical(new(product.Owner, product.Id, product.Version, product.Digest),
            "PART", Rel(EngineeringRef("Main.Plm.EngineeringOutputRelations.v1")), MaterialValuesV1.Digest("technical"));
        var permit = new ReleaseReservationReceipt(new(Guid.NewGuid(),1, MaterialValuesV1.Digest("permit")), request.ExecutionRequestKey,
            root, intent.Identity.RequestDigest, Rel(EngineeringRef("REL")), h.User, Guid.NewGuid(), request.DispatchId,
            Rel(request.Baseline), request.TechnicalManifestDigest, Rel(EngineeringRef("CFG")), Rel(site), request.Purpose, technical,
            "0","1",[new(new("REL-QUANTITY-ENTRY-v1","EA","投入","WO","1",operation),"1","0","0","0")]);
        var routing = EngineeringRef(EngineeringRoutingValuesV1.Owner);
        var route = new EngineeringRoutingBodyV1("裁切", origin, product, site, "按图",
            [new(operation, "CUT", "裁切", 1, [], null, "APPLIES", "", "按图", [], [], [], "标准")]);
        var unit = new UomProfileRefV1(UomProfileValuesV1.Owner, Guid.NewGuid(), "1", MaterialValuesV1.Digest("unit"));
        var mbom = new EngineeringBomBodyV1("物料", "MBOM", origin, product, site, routing,
            [new(position, null, "sheet", 1, "原纸", EngineeringRef(EngineeringProductValuesV1.Owner), transferred,
                unit, "每件用量", "0", "比例", "APPLIES", "", "", "", operation, "")]);
        var manufacturing = new EngineeringManufacturingBodyV1("试制", origin, product, origin,
            EngineeringRef(EngineeringBomValuesV1.Owner), EngineeringRef(EngineeringBomValuesV1.Owner), routing, site,
            [new(Guid.NewGuid(), "MAP", [Guid.NewGuid()], [position], [operation], "按图", "1:1")],
            [new(Guid.NewGuid(), "PRIMARY", "试制", product, operation, [position], [], origin, "TARGET", "1", null, null,
                unit, null, null, "单件", "规格", "图纸", "", "")]);
        if (rejectCreation)
        {
            var other = mbom.Occurrences[0] with { OccurrenceId = Guid.NewGuid(), Path = "other", SemanticOrder = 2 };
            mbom = mbom with { Occurrences = [.. mbom.Occurrences, other] };
            manufacturing = manufacturing with
            {
                Mappings = [manufacturing.Mappings[0] with { MbomOccurrenceIds = [position,other.OccurrenceId] }],
                Outputs = [manufacturing.Outputs[0] with { InputOccurrenceIds = [position,other.OccurrenceId] }]
            };
        }
        var prepared = await WorkOrderService.AssembleIntake(intent, permit, null, new(origin.Owner,origin.Id,"1",origin.Digest),
            "isolated-engineering", JsonSerializer.Serialize(new { simulation = true, manufacturing, mbom }),
            manufacturing, route, mbom, mbom.Occurrences.Select(o => new OutputInputProofV1(o.OccurrenceId,
                EngineeringRef(QualitySpecificationValuesV1.Owner))).ToArray(),
            [new(routing, operation, EngineeringRef("Main.Plm.ControlledDocument.v1"), [])], EngineeringInput(), [],
            (_, _) => throw new InvalidOperationException());
        var receipt = await authority.ExecuteAsync(OperationsOwnerV1.Mes, "query", true, async (a, ct) =>
        {
            var lease = await fence.AcquireAsync(ct);
            var write = await a.ActionAsync(OperationsOwnerV1.Mes, "add", ct);
            var ticket = await write.BeginWorkOrderCreation(version, null, null, ct, root);
            return await wo.WriteIntake(a, write, ticket, new(h.Db), bytes, intent,
                prepared.Snapshot, prepared.Header, null, lease, null, ct);
        }, default);
        Assert.Equal(2, source.Confirmations);
        Task RequireSimulatedEngineering(OperationsAccessV1 a, WorkOrderIntakeReceiptV1 r, WorkOrderManufacturingSnapshotV1 s, CancellationToken ct)
        {
            Assert.Equal(receipt, r);
            Assert.Equal(prepared.Snapshot.BaselineOriginal, s.BaselineOriginal);
            Assert.Equal(h.User, a.ActorId);
            return Task.CompletedTask;
        }
        var head = await authority.ExecuteAsync(OperationsOwnerV1.Mes, "query", false, async (a, ct) =>
        {
            var id = Assert.Single(await MaterialLedgerV1.List(h.Db, root, receipt.SnapshotId, ct));
            return await MaterialLedgerV1.Read(h.Db, a, id, RequireSimulatedEngineering, ct);
        }, default);
        var binding = head.Transition.Binding;
        source.Transition = binding.TransitionRef;
        Guid? admittedRoot = null;
        if (physical)
        {
            var line = await h.Db.OutboundOrderDetails.AsNoTracking().SingleAsync(d => d.Id == Guid.Parse(scenario.Case.ShipmentLineId));
            var admitted = await PostMaterialStock(h, dims, line.ProductCd, null, "RECEIPT", "0", "100");
            admittedRoot = Assert.Single(admitted.Result!.Roots).RootId;
        }
        var pool = await h.Db.Stocks.AsNoTracking().SingleAsync(s => s.LocationCd == "RMA-Q");
        var stockRoot = admittedRoot ?? await h.Db.Database.SqlQuery<Guid>($"""
            SELECT DISTINCT r.root_id AS "Value" FROM cp6_stock_return_v1.root_receipts r
            JOIN cp6_stock_return_v1.movement_sequences m USING(tenant_id,movement_id)
            WHERE r.tenant_id={h.Tenant} AND m.pool_id={pool.Id}
            """).SingleAsync();
        var claim = await MaterialReserve(h, dims, head.Line, binding, pool.Id, stockRoot);
        source.Pool = pool.Id;
        source.Grants = [new(claim.Subject,"to-wo", MaterialValuesV1.Evidence(claim.Authority))];
        var restrictions = new StockCutRestrictionFixture(stockRoot);
        var stock = new StockOperationsService(h.Db, authority, null, physical ? new SimulatedMaterialUse() : restrictions);
        var owner = new MaterialObligationOwnerV1(h.Db, authority, stock, fence, new("DEMO"), RequireSimulatedEngineering, source);
        return new(owner, source, restrictions, binding.MaterialObligationId, claim.Subject, position, operation,
            authority, receipt, prepared.Snapshot, head, claim, dims, stockRoot);
    }

    private static async Task<StockControlReceiptV1> MaterialReserve(Harness h, ReturnStockDimensionsV1 dims, MaterialLineV1 material,
        MatBinding binding, Guid pool, Guid root)
    {
        var revision = await h.Db.Database.SqlQuery<long>($"""
            SELECT max(sequence) AS "Value" FROM cp6_stock_return_v1.movement_sequences WHERE tenant_id={h.Tenant} AND pool_id={pool}
            """).SingleAsync();
        var subject = Guid.NewGuid();
        var key = subject.ToString("D");
        const string producer = "WMS_RSV";
        var reference = Flat(MaterialProof(producer, key));
        var wire = new ReturnStockWireSourceV1(producer,"DEMAND",key,key,key,"1");
        var use = new ReturnStockUseV1("RESERVE",new(binding.Purpose, "1"), Demand(binding), Technical(material));
        var input = JsonSerializer.SerializeToElement(new { reservationKey=key,source=wire,sourceGrantRef=reference,requestedUse=use,
            poolId=pool,expectedPoolRevision=revision.ToString(CultureInfo.InvariantCulture),grantedQuantity="20",
            baseUomRef=dims.BaseUomRef,backing=new[]{new ReturnStockSpanV1(root,"0","20")},reason="隔离模拟已批准需求占用" },RmaJson);
        var request = new StockActionInputV1("CLAIM_CREATE", null, input);
        var business = StockQuantityActionV1.Project(request,true);
        var definition = new StockActionDefinitionV1("STK-SOURCE-ACTION-1",new(producer,key),request.WriteKind,reference,
            new("RESERVATION_KEY",key),business,StockPostingBusinessV1.Digest(business),new("SITE",reference,reference.Digest),"AUTHORIZED");
        var source = new SimulatedControl(definition,subject,Guid.NewGuid(),reference,"20",dims,pool,subject);
        var owner = FormalRmaAuthority(h);
        var stock = new StockMovementService(h.Db,new WmsSequenceService(h.Db),owner:owner);
        return await owner.ExecuteAsync(OperationsOwnerV1.Stock,"query",true,(a,t) =>
            stock.ApplySourceActionWithinOwnerAsync(a,source,definition.Locator,request,subject,t),default);
    }
}
