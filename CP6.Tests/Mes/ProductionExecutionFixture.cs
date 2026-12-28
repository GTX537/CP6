using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Common;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Mes;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;
using CP6.Entity.DomainModels.Plm;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Mes.MaterialValuesV1;

namespace CP6.Tests.Erp;

public sealed partial class OrderPriceCorrectionPostgreSqlTests
{
    private static OperationsOwnerV1 ExecutionAuthority(Harness h)
    {
        var catalog = new AuthorizationCatalogStoreV1();
        RegisterQualityPolicyCatalog(catalog);
        catalog.RegisterScope(OperationsOwnerV1.Production, "报工", [1,2,3,4,5], 5);
        catalog.RegisterFields(OperationsOwnerV1.Production, []);
        catalog.RegisterScope(OperationsOwnerV1.Receipt, "收货", [1,2,3,4,5], 5);
        catalog.RegisterFields(OperationsOwnerV1.Receipt, [new("UnitPrice", "单价")]);
        catalog.Seal();
        return new(h.Db, new OperationsHttp { HttpContext = h.Http }, _ => Task.FromResult(h.User), catalog.Capture);
    }

    private sealed class SimulatedSite : IProductionEvidenceSourceV1
    {
        internal ProductionEvidenceV1? Current;
        internal ProductionScopeMappingV1? Mapping;
        internal bool RevokeAtCommit;
        internal bool Visible = true;
        internal Guid? IpqcReader;
        internal Guid? RevokeCompletionAtCommit;
        private Guid? hiddenCompletion;
        internal readonly Dictionary<Guid, ProductionScopeV1> Scopes = [];
        public Task<ProductionEvidenceV1?> HoldAsync(CP6Context transaction, ProductionScopeV1 scope, CancellationToken ct)
        {
            Assert.NotNull(transaction.Database.CurrentTransaction);
            Scopes[scope.OccurrenceId] = scope;
            return Task.FromResult(Current?.Scope.OccurrenceId == scope.OccurrenceId ? Current : null);
        }
        public Task<bool> ConfirmAsync(CP6Context transaction, ProductionEvidenceV1 evidence, CancellationToken ct)
        {
            hiddenCompletion = RevokeCompletionAtCommit;
            return Task.FromResult(!RevokeAtCommit && Equal(Current, evidence));
        }
        internal void RestoreCompletion() => hiddenCompletion = RevokeCompletionAtCommit = null;
        public Task<bool> CanDiscloseAsync(CP6Context transaction, Guid actor, ProductionEvidenceV1 evidence, CancellationToken ct) =>
            Task.FromResult(Visible && (actor == evidence.Scope.Authority.ActorId || actor == IpqcReader) && evidence.Source.Id != hiddenCompletion);
    }

    private sealed class ExecutionFixture(Harness h, ProductionExecutionOwnerV1 owner, SimulatedSite site, Guid root,
        string no, Guid[] operations, ProductionRunV1 run, ProductionMaterialTargetV1[] materials,
        ReleaseReservationShare[] shares, ResourceFactOwnerV1 facts, Func<Harness, ProductionExecutionOwnerV1> other)
    {
        internal ProductionExecutionOwnerV1 Owner => owner;
        internal SimulatedSite Source => site;
        internal ResourceFactOwnerV1 Facts => facts;
        internal ProductionExecutionOwnerV1 Other(Harness session) => other(session);
        internal Guid Root => root;
        internal string No => no;
        internal Guid[] Operations => operations;
        private readonly Guid[] generations = [Guid.NewGuid(), Guid.NewGuid()];
        private readonly Guid[] actuals = [Guid.NewGuid(), Guid.NewGuid()];
        private readonly Guid domain = Guid.NewGuid();
        private ProductionTransferV1? transferToSecond;
        private int minute;

        // 模拟现场登记两端身份及同批份额。前驱依据取自实际完工回执。
        internal void RegisterTransfer(ProductionExecutionReceiptV1 end)
        {
            var previous = site.Current!;
            var scope = previous.Scope;
            transferToSecond = new(root, scope.Reservation, scope.From, scope.To, scope.Unit,
                previous.PhysicalFrom, previous.PhysicalTo,
                new(operations[0], generations[0], domain, actuals[0]), end.OperationId, MaterialValuesV1.Digest(end),
                new(operations[1], generations[1], Guid.NewGuid(), actuals[1]));
        }

        internal async Task<ProductionExecutionCommandV1> Next(int index, string action, string good = "0", string defect = "0",
            string mode = "CUMULATIVE")
        {
            site.Current = null;
            var context = await owner.ContextAsync(no);
            var scope = site.Scopes[operations[index]];
            var at = $"08:{++minute:00}:00";
            var limits = shares.Where(s => s.Limit.OccurrenceId == operations[index]).ToArray();
            var total = Number(good) + Number(defect);
            var parts = new List<ProductionPartV1>();
            if (Number(good) > 0) parts.Add(new("0", good, "GOOD"));
            if (Number(defect) > 0) parts.Add(new(good, Format(total), "DEFECT"));
            var transfer = index == 1 ? transferToSecond : null;
            site.Current = new(scope, new("MES_SITE", Guid.NewGuid(), "1", MaterialValuesV1.Digest(at)),
                new("MES_WO", scope.Reservation.Id, "1", scope.Reservation.InputDigest),
                new("MES_SITE", h.User, "1", MaterialValuesV1.Digest(h.User)), generations[index], transfer?.Successor.IdentityDomain ?? domain,
                actuals[index], "0", "100", context.Operations[index].Revision, action, action == "REPORT" ? mode : "NONE",
                good, defect, FactTime(at), parts.ToArray(), limits.Select(l => new ProductionMeterV1(l.Limit,
                    l.Limit.Unit == "EA" ? "100" : "1")).ToArray(), [run], index == 0 ? materials : [])
                { Transfers = transfer == null ? null : [transfer], ScopeMapping = site.Mapping };
            var candidate = await owner.ContextAsync(no);
            return new(Guid.NewGuid(), candidate.Operations[index].Intent!);
        }

        internal Task<int> Count() => h.Db.Database.SqlQuery<int>($"""
            SELECT count(*)::int AS "Value" FROM cp6_mes_exec_v1.events WHERE tenant_id={h.Tenant} AND root_id={root}
            """).SingleAsync();

        internal async Task Export(ProductionExecutionContextV1 before, ProductionExecutionCommandV1 command,
            ProductionExecutionReceiptV1 receipt, ProductionExecutionContextV1 after)
        {
            var folder = Environment.GetEnvironmentVariable("WP0807_EVIDENCE");
            if (folder == null) return;
            await File.WriteAllBytesAsync(Path.Combine(folder, "execution.json"), MaterialValuesV1.Bytes(new { before, command, receipt, after }));
        }
    }

    // 工程、许可与下达输入在隔离库模拟。实际 WO 组装、MAT 承接、设备事实、报工和计量使用生产实现。
    private Task<ExecutionFixture> PrepareExecution(Harness h) => PrepareExecutionTargets(h, [Guid.NewGuid()]);

    private async Task<ExecutionFixture> PrepareExecutionTargets(Harness h, Guid[] basisDomains, bool sameCode = false,
        bool repeatUnitStart = false, bool scopeRegistered = false)
    {
        var facts = await PrepareFacts(h);
        var machine = Assert.Single(await new ResourceSourceOwnerV1(h.Db, facts.Authority).ListAsync("MACHINE")).Reference;
        var site = (await facts.Gate.ReadAsync("MACHINE", machine.Id)).EffectPlan!.Site;
        foreach (var action in new[] { "query", "add", "start", "release", ViewPermission }) await EngineeringAction(h, OperationsOwnerV1.Mes, action);
        foreach (var action in new[] { "query", "start", "report", "complete" }) await EngineeringAction(h, OperationsOwnerV1.Production, action);
        if (!scopeRegistered) await RegisterScope(h);
        var a = ExecutionAuthority(h);
        var fence = ScopeFence(h);
        EngineeringSourceRefV1 RefFor(string name) => new(name, Guid.NewGuid(), "1", MaterialValuesV1.Digest(name));
        ReleaseUseRef Rel(EngineeringSourceRefV1 r) => new(r.Owner, r.Id, r.Version, r.Digest);
        var dims = new ReturnStockDimensionsV1(site.Id,
            new(EngineeringProductValuesV1.BusinessOwner, Guid.NewGuid().ToString("D"), "1", MaterialValuesV1.Digest("模拟原料")),
            null!, null!, null!, new("EA", "1"), null!, null!, null, null);
        var plans = new SimulatedMaterialSources(dims, "100", "0");
        var wo = new WorkOrderService(h.Db, new MesSequenceService(h.Db), new NoOpWmsBridgeHook(), a, fence,
            new("DEMO"), materialPlans: plans);
        var version = (await wo.CreationContextAsync()).AuthorityVersion;
        var operations = new[] { Guid.NewGuid(), Guid.NewGuid() };
        var positions = basisDomains.Select(_ => Guid.NewGuid()).ToArray();
        var request = new ExecutionIntentRequest("simulation-" + Guid.NewGuid(), new(h.Tenant, h.User, ScopeEnvironment, "DEMO"),
            Guid.NewGuid(), MaterialValuesV1.Digest("dispatch"), RefFor("Main.Plm.EngineeringBaseline.v1"),
            MaterialValuesV1.Digest("manifest"), site, "TRIAL", "0", "100", "EA");
        var bytes = Bytes(request);
        var intent = new ExecutionIntentOriginal(new(request.ExecutionRequestKey, Guid.NewGuid(), MaterialValuesV1.Hash(bytes)), h.User,
            DateTime.UtcNow, request, bytes);
        var root = intent.Identity.ReservedRoot;
        var product = new EngineeringProductRefV1(EngineeringProductValuesV1.Owner, Guid.NewGuid(), "1", MaterialValuesV1.Digest("product"));
        var origin = new EngineeringRevisionRefV1("Main.Plm.EngineeringRevision.v1", Guid.NewGuid(), "1", MaterialValuesV1.Digest("origin"));
        var relations = RefFor("Main.Plm.EngineeringOutputRelations.v1");
        var technical = new ReleaseUseTechnical(new(product.Owner, product.Id, product.Version, product.Digest),
            "PART", Rel(relations), MaterialValuesV1.Digest("technical"));
        var shares = operations.SelectMany(op => new ReleaseReservationShare[] {
            new(new(op == operations[0] || repeatUnitStart ? "REL-UNIT-START-v1" : "REL-QUANTITY-ENTRY-v1",
                "EA", "本工序投入", "WO", "100", op), "100", "100", "0", "0"),
            new(new("REL-OPERATION-OCCURRENCE-v1", "次", "工序开始", "WO", "2", op), "1", "1", "0", "0") }).ToArray();
        var permit = new ReleaseReservationReceipt(new(Guid.NewGuid(), 1, MaterialValuesV1.Digest("permit")), request.ExecutionRequestKey,
            root, intent.Identity.RequestDigest, Rel(RefFor("REL")), h.User, Guid.NewGuid(), request.DispatchId,
            Rel(request.Baseline), request.TechnicalManifestDigest, Rel(RefFor("CFG")), Rel(site), request.Purpose, technical,
            "0", "100", shares);
        var routing = RefFor(EngineeringRoutingValuesV1.Owner);
        var route = new EngineeringRoutingBodyV1("工艺", origin, product, site, "按图",
            [new(operations[0], "OP10", "裁切", 1, [], null, "APPLIES", "", "按图", [machine], [], [], "标准"),
             new(operations[1], sameCode ? "OP10" : "OP20", "加工", 2, [operations[0]], null, "APPLIES", "", "按图", [machine], [], [], "标准")]);
        var unit = new UomProfileRefV1(UomProfileValuesV1.Owner, Guid.NewGuid(), "1", MaterialValuesV1.Digest("unit"));
        var mbom = new EngineeringBomBodyV1("物料", "MBOM", origin, product, site, routing,
            positions.Select((p, n) => new BomOccurrenceV1(p, null, $"sheet-{n}", n + 1, "原纸",
                RefFor(EngineeringProductValuesV1.Owner), "100", unit, "每件用量",
                "0", "比例", "APPLIES", "", "", "", operations[0], "")).ToArray());
        var manufacturing = new EngineeringManufacturingBodyV1("试制", origin, product, origin,
            RefFor(EngineeringBomValuesV1.Owner), RefFor(EngineeringBomValuesV1.Owner), routing, site,
            [new(Guid.NewGuid(), "MAP", [Guid.NewGuid()], positions, [operations[0]], "按图", "1:1")],
            [new(Guid.NewGuid(), "PRIMARY", "试制", product, operations[1], positions, [], origin, "TARGET", "1", null, null,
                unit, null, null, "单件", "规格", "图纸", "", "")]);
        var uses = operations.Select(id => new EngineeringCheckOperationInputV1(routing, id, RefFor("Main.Plm.ControlledDocument.v1"), [])).ToArray();
        var engineering = new ProductionEngineeringV1(route, manufacturing, uses, relations);
        var prepared = await WorkOrderService.AssembleIntake(intent, permit, null, new(origin.Owner, origin.Id, "1", origin.Digest),
            "isolated-engineering", JsonSerializer.Serialize(new { simulation = true, engineering, mbom }),
            manufacturing, route, mbom, positions.Select(p => new OutputInputProofV1(p, RefFor(QualitySpecificationValuesV1.Owner))).ToArray(), uses,
            EngineeringInput(), [], (_, _) => throw new InvalidOperationException());
        prepared.Header.DeliveryDate = new DateTime(2026,12,20);
        var receipt = await a.ExecuteAsync(OperationsOwnerV1.Mes, "query", true, async (read, ct) =>
        {
            var lease = await fence.AcquireAsync(ct);
            var writer = await read.ActionAsync(OperationsOwnerV1.Mes, "add", ct);
            var ticket = await writer.BeginWorkOrderCreation(version, null, null, ct, root);
            return await wo.WriteIntake(read, writer, ticket, new(h.Db), bytes, intent, prepared.Snapshot,
                prepared.Header, null, lease, null, ct);
        });
        Task Disclose(OperationsAccessV1 read, WorkOrderIntakeReceiptV1 r, WorkOrderManufacturingSnapshotV1 s, CancellationToken ct)
        {
            Assert.Equal(receipt, r);
            Assert.Equal(h.User, read.ActorId);
            Assert.Equal(prepared.Snapshot.BaselineOriginal, s.BaselineOriginal);
            return Task.CompletedTask;
        }
        var materialTargets = await a.ExecuteAsync(OperationsOwnerV1.Mes, "query", false, async (read, ct) =>
        {
            var rows = new List<ProductionMaterialTargetV1>();
            foreach (var id in await MaterialLedgerV1.List(h.Db, root, receipt.SnapshotId, ct))
            {
                var mat = await MaterialLedgerV1.Read(h.Db, read, id, Disclose, ct);
                var index = Array.IndexOf(positions, mat.Line.Plan.OccurrenceId);
                rows.Add(new(id, BindingProof(mat.Transition.Binding), mat.Application.ReceiptId, "PROCESSED", basisDomains[index]));
            }
            Assert.Equal(positions.Length, rows.Count);
            return rows.ToArray();
        });
        var released = new WorkOrderReleaseRootV1(root, receipt.SnapshotId, receipt.SnapshotDigest,
            operations.Select(op => new WorkOrderReleaseOccurrenceV1(op, MaterialValuesV1.Digest(op), Guid.NewGuid())).ToArray());
        var releaseId = Guid.NewGuid();
        var claims = released.Occurrences.Select(o =>
        {
            var name = WorkOrderReleaseIdentityV1.Occurrence(root, receipt.SnapshotId, o.OccurrenceId);
            var original = new ResourceAdoptionCandidateV1(name, "WO_RELEASE", WorkOrderReleaseIdentityV1.Snapshot(released),
                routing, o.OccurrenceId, [machine], Guid.NewGuid(), "1", FactTime("07:00:00").Instant(),
                FactTime("10:00:00").Instant(), FactTime("09:30:00").Instant());
            return new ResourceClaimReceiptV1(o.ResourceClaimId!.Value, "EXEC", "ADMITTED_PENDING_OWNER", name, "WO_RELEASE",
                MaterialValuesV1.Digest(original), original.CommitBefore, [new(machine,"1","0","1",site)], original,
                AdmissionDigest: MaterialValuesV1.Digest(original));
        }).ToArray();
        // 按已采用的 WO 合同提供隔离下达原件。执行侧仍从已提交根、命令、结果和通知逐项核对。
        await a.ExecuteAsync(OperationsOwnerV1.Mes, "release", true, async (writer, ct) =>
        {
            var journal = new MainOwnerOperationJournalV1(h.Db);
            var releaseCommand = new WorkOrderReleaseCommandV1(releaseId, [released]);
            var targets = new[] { "EXEC", "MAT", "SUP" };
            var result = new WorkOrderReleaseReceiptV1(releaseId, [new(root, receipt.SnapshotId, receipt.SnapshotDigest,
                receipt.WorkOrderNo, "RELEASED", "REQUIRES_CURRENT_ADMISSION",
                targets.Select(t => new WorkOrderReleaseHandoffV1(t, "PENDING")).ToArray())]);
            await journal.Store(WorkOrderReleaseOwnerV1.ReleaseJournal, WorkOrderReleaseOwnerV1.ReleaseJournal,
                releaseId, h.User, MainOwnerOperationJournalV1.Encode(releaseCommand), result, [root], new { simulation = true }, ct);
            await journal.Store(WorkOrderReleaseOwnerV1.RootJournal, WorkOrderReleaseOwnerV1.RootJournal,
                root, h.User, MainOwnerOperationJournalV1.Encode(new { OperationId = releaseId, receipt.SnapshotId, receipt.SnapshotDigest }),
                releaseId, [root], new { simulation = true }, ct);
            foreach (var targetOwner in targets)
                await h.Db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT INTO cp6_mes_work_order_release_v1.handoffs(tenant_id,root_id,operation_id,snapshot_id,target,kind)
                    VALUES({h.Tenant},{root},{releaseId},{receipt.SnapshotId},{targetOwner},'RELEASED')
                    """, ct);
            return true;
        });
        Task<ProductionAdmissionV1> SimulatedProfessionalInput(OperationsAccessV1 access, ProductionReleaseV1 registration,
            WorkOrderManufacturingSnapshotV1 snapshot, bool admit, CancellationToken ct) =>
            Task.FromResult(new ProductionAdmissionV1(registration, claims, engineering));
        var source = new SimulatedSite();
        var owner = new ProductionExecutionOwnerV1(h.Db, a, fence, new("DEMO"), facts.Gate, Disclose,
            SimulatedProfessionalInput, source);
        var received = await facts.Owner.ReceiveActualAsync(machine.Id, Guid.NewGuid(), new("ACTUAL_RUN",
            FactTime("08:00:00"), FactTime("08:55:00"), null, null, "模拟运行", new("MES_WO", root, "1"), null, []));
        var decision = await facts.Owner.RetryAsync(received.IntentId);
        var fact = await facts.Owner.ReadFactAsync(decision.CommandResult!.FactId!.Value);
        ProductionExecutionOwnerV1 Other(Harness session)
        {
            var authority = ExecutionAuthority(session);
            return new(session.Db, authority, ScopeFence(session), new("DEMO"),
                new ResourceWriteGateV1(session.Db, authority, TestResourceSigning(), TimeProvider.System), Disclose,
                SimulatedProfessionalInput, source);
        }
        return new(h, owner, source, root, receipt.WorkOrderNo, operations, new(machine, fact.FactId,
            fact.Effective!.EventId, fact.TimelineVersion), materialTargets, shares, facts.Owner, Other);
    }
}
