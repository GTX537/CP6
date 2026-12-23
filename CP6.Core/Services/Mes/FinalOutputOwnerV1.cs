using System.Globalization;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Wms;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Mes.MaterialValuesV1;
using static CP6.Core.Services.Mes.ProductionExecutionLedgerV1;
using static CP6.Core.Services.Mes.OutputPrecisionV1;

namespace CP6.Core.Services.Mes;

internal static class OutputPrecisionV1
{
    internal static string Fixed(decimal value) => InboundReceiptContractV1.Fixed(value);
}

public sealed partial class ProductionExecutionOwnerV1
{
    // 生成关系只从本次生产实际采用的制造快照读取。工序质量摘要不能充当最终检验政策。
    internal async Task<(ProductionEventV1 Event, ManufacturingOutputV1? Technical,
        WorkOrderManufacturingSnapshotV1 Snapshot)> OutputSource(OperationsAccessV1 access, Guid root,
        Guid executionId, CancellationToken ct)
    {
        // 此处只核已发生原件。新增产出由 WO 的 HoldForAdmissionAsync 持有当下的限制门。
        var work = await Load(access, root, false, ct);
        var value = await ledger.Original(access.ActorId, root, executionId, ct) ?? throw MaterialValuesV1.Hidden();
        await RequireDisclosure(access, work, value, ct);
        var evidence = value.Evidence;
        access.AtCommit(async last =>
        {
            if (site == null || !await site.CanDiscloseAsync(db, access.ActorId, OperationsOwnerV1.Freeze(evidence), last))
                throw MaterialValuesV1.Hidden();
        });
        var technical = work.Admission.Engineering.Manufacturing.Outputs.SingleOrDefault(o =>
            o.Role == "PRIMARY" && o.GeneratingOperationOccurrenceId == evidence.Scope.OccurrenceId);
        return (value, technical, work.Snapshot);
    }
}

public sealed partial class FinalOutputOwnerV1
{
    private readonly CP6Context db;
    private readonly ProductionExecutionOwnerV1 execution;
    private readonly FinalOutputLedgerV1 ledger;
    private readonly IOutputInspectionSourceV1? policy;
    private Guid Tenant => db.CurrentTenantId;
    private WorkOrderExecutionAdoptionV1 WorkOrder => execution.WorkOrderFacts;

    public FinalOutputOwnerV1(CP6Context db, ProductionExecutionOwnerV1 execution, IEnumerable<IOutputInspectionSourceV1> policies)
    {
        this.db = db;
        this.execution = execution;
        ledger = new(db);
        policy = policies.SingleOrDefault();
    }

    private async Task Access(OperationsAccessV1 access, Guid root, string? action, CancellationToken ct, bool write = true)
    {
        if (!access.OwnsContext(db) || action != null && write && !access.HoldsWriteFence) throw Unavailable();
        await execution.CheckWorkOrderAccess(access, root, ct);
        await Require("output.read");
        if (action != null) await Require(action);

        async Task Require(string name)
        {
            var right = await access.ActionAsync(OperationsOwnerV1.Production, name, ct);
            await Check(ct);
            right.AtCommit(Check);
            async Task Check(CancellationToken t)
            {
                if (!await right.ProductionWorkOrders().AnyAsync(w => w.Id == root, t)) throw Hidden();
            }
        }
    }

    public async Task<OutputPreparationV1> PrepareAsync(OutputPrepareCommandV1 command, CancellationToken ct = default)
    {
        var committed = await execution.RunWorkOrder<Func<OutputPreparationV1>>(true, async (a, t) =>
        {
            if (command is null || command.RootId == Guid.Empty || command.OperationId == Guid.Empty ||
                command.ExecutionId == Guid.Empty) throw Error("OUTPUT_INVALID", 400);
            var root = command.RootId;
            await Access(a, root, "output.declare", t);
            await ledger.Hold("command", command.OperationId, t);
            var input = Bytes(command);
            var old = await ledger.Original<OutputPreparationV1>(a, root, command.OperationId, "PLAN", null, t);
            if (old?.Plan is { } saved)
            {
                await DiscloseFact(a, saved.Fact, t);
                if (saved.ExecutionId != command.ExecutionId) throw Error("ORIGINAL_OPERATION_INPUT_CONFLICT");
                return () => old;
            }
            var source = await execution.OutputSource(a, root, command.ExecutionId, t);
            var e = source.Event;
            if (source.Technical == null || e.Receipt.State != "ENDED" || e.Evidence.Action != "COMPLETE" ||
                e.Receipt.Outputs is not [var candidate] || candidate.OutputId != source.Technical.OutputOccurrenceId ||
                candidate.OccurrenceId != e.Evidence.Scope.OccurrenceId || candidate.Basis.Id != command.ExecutionId ||
                !Exact(candidate.Basis, "MES-EXEC") || candidate.Basis.Version != "1" ||
                !e.Targets.Contains($"OUTPUT/{candidate.OutputId:D}")) throw Error("SOURCE_NOT_FINAL");
            var fact = WorkOrderRef(e);
            var revision = long.Parse(fact.Version, CultureInfo.InvariantCulture);
            if (await WorkOrder.Committed(root, fact.Id, revision, t) == null)
                return () => new OutputPreparationV1(command.OperationId, root, "WAITING_WO_FACT", null, []);
            var proof = await WorkOrder.HoldForAdmissionAsync(db, a, root, fact, candidate, t);
            if (await ledger.Claimed(proof.Receipt, t)) throw Error("PHYSICAL_OUTPUT_OVERLAP");
            // 先完成工程、质量与工单的来源复核，再在同一事务内签发。每次事务尝试独立保留结果。
            OutputPreparationV1? issued = null;
            a.AtCommit(async last =>
            {
                var expiry = await db.Database.SqlQueryRaw<DateTimeOffset>("""
                    SELECT clock_timestamp()+interval '60 seconds' AS "Value"
                    """).SingleAsync(last);
                var plan = new OutputPlanV1(command.ExecutionId, candidate, proof.Receipt, expiry,
                    Digest(new { command, candidate, proof.Receipt, expiry }));
                var result = new OutputPreparationV1(command.OperationId, root, "READY", plan, [fact]);
                await ledger.Append(a, proof.Receipt, command.OperationId, "PLAN", input, result, last, atFinalDecision: true);
                issued = result;
            });
            return () => issued ?? throw Unavailable();
        }, ct);
        return committed();
    }

    public Task<OutputDeclarationReceiptV1> DeclareAsync(OutputDeclarationV1 command, CancellationToken ct = default)
    {
        if (command == null || command.OperationId == Guid.Empty || command.RootId == Guid.Empty ||
            command.PlanId == Guid.Empty || !Hex(command.PlanDigest) || command.Partitions is not { Length: > 0 and <= 1000 }
            || command.Partitions.Any(p => p == null || !Text(p.Label))) throw Error("OUTPUT_INVALID", 400);
        var frozen = command with { Partitions = [.. command.Partitions] };
        return execution.RunWorkOrder(true, (a, t) => DeclareWithinAsync(a, frozen, t), ct);
    }

    internal async Task<OutputDeclarationReceiptV1> DeclareWithinAsync(OperationsAccessV1 a, OutputDeclarationV1 command,
        CancellationToken ct)
    {
        var root = command.RootId;
        await Access(a, root, "output.declare", ct);
        if (command.Partitions.Length > 1) await Access(a, root, "output.split", ct);
        await ledger.Hold("command", command.OperationId, ct);
        var input = Bytes(command);
        var old = await ledger.Original<OutputDeclarationReceiptV1>(a, root, command.OperationId, "DECLARE", null, ct);
        if (old != null)
        {
            await Disclose(a, root, old.Output.Id, ct);
            return await ledger.Original<OutputDeclarationReceiptV1>(a, root, command.OperationId, "DECLARE", input, ct)
                ?? throw Unavailable();
        }
        var prepared = await ledger.Original<OutputPreparationV1>(a, root, command.PlanId, "PLAN", null, ct);
        var plan = prepared?.Plan ?? throw Hidden();
        var source = await execution.OutputSource(a, root, plan.ExecutionId, ct);
        var e = source.Event;
        if (plan.Digest != command.PlanDigest || prepared!.OperationId != command.PlanId ||
            source.Technical is not { ProductRef: { } product, UnitRef: { } unit } technical ||
            technical.OutputOccurrenceId != plan.Candidate.OutputId ||
            e.Receipt.Outputs is not [var candidate] || candidate != plan.Candidate ||
            WorkOrderRef(e) != plan.Fact.Fact || e.Receipt.OperationId != plan.ExecutionId ||
            !e.Targets.Contains($"OUTPUT/{candidate.OutputId:D}")) throw Error("OUTPUT_PLAN_CHANGED");
        var proof = await WorkOrder.HoldForAdmissionAsync(db, a, root, plan.Fact.Fact, candidate, ct);
        var r = proof.Receipt;
        if (!Equal(r, plan.Fact) || r.ExecutionId != plan.ExecutionId ||
            r.Scope.Unit != candidate.Unit || r.Good != candidate.Quantity || r.Previous == null ||
            !Equal(e.Coverage, r.Coverage)) throw Error("WAITING_LINEAGE");
        await ledger.Hold("source", r.IdentityDomain, ct);
        if (await ledger.Claimed(r, ct)) throw Error("PHYSICAL_OUTPUT_OVERLAP");
        if (await db.Database.SqlQuery<bool>($"""SELECT transaction_timestamp()>={plan.ExpiresAt} AS "Value" """).SingleAsync(ct))
            throw Error("OUTPUT_PLAN_EXPIRED");
        if (await db.InboundReceipts.AsNoTracking().AnyAsync(x => x.WorkOrderNo == r.Scope.WorkOrderNo &&
            x.SourceType == CP6.Entity.DomainModels.Wms.InboundSourceType.Production, ct)) throw Error("WAITING_LINEAGE");

        var coordinates = Map(r);
        var quantity = Number(candidate.Quantity);
        var partitions = Partition(command.Partitions, quantity);
        var s = source.Snapshot;
        var audience = r.Scope.Authority;
        var binding = new OutputInspectionBindingV1(Tenant, audience.EnvironmentId, audience.EvidenceMode, a.ActorId,
            root, r.Fact.Id, r.IdentityDomain, r.ActualId, candidate.OutputId, candidate.Basis, product, s.Source.Site,
            s.Source.Baseline, s.Configuration, r.Scope.Purpose, r.Scope.Purpose == "TRIAL" ? "TRIAL_INSPECTION" : "FQC",
            unit, Range(0, quantity), Digest(coordinates));
        var inspection = await HoldPolicy(a, binding, ct);
        var id = Guid.NewGuid();
        var line = candidate.OutputId.ToString("D");
        var reference = new FulfilmentRefV1("MES", id.ToString("D"), "1",
            Digest(new { id, line, r, candidate, coordinates, binding }));
        var uom = new ReturnStockCodeV1(candidate.Unit, unit.Version);
        var allowance = new FulfilmentRefV1("MES", $"OUTPUT/{id:D}", "1",
            Digest(new { reference, uom, binding.Range, r.IdentityDomain, r.ActualId }));
        var output = new FinalOutputV1(id, reference, line, Fixed(quantity), uom, binding.Site, r, candidate,
            [r.Fact], coordinates, partitions, allowance, new(Guid.NewGuid(), "1", binding, inspection, []));
        var result = new OutputDeclarationReceiptV1(command.OperationId, output);
        await ledger.Append(a, r, command.OperationId, "DECLARE", input, result, ct);
        await ledger.Publish(a, result, ct);
        return result;
    }

    private static QualityRangeV1 Range(decimal from, decimal to) => new(Fixed(from), Fixed(to));

    private static OutputCoordinateV1[] Map(WorkOrderExecutionReceiptV1 r)
    {
        var segments = new List<OutputCoordinateV1>();
        var start = Number(r.PhysicalFrom);
        var next = start;
        var offset = Number(r.Scope.From) - start;
        decimal cursor = 0;
        foreach (var p in r.Coverage.OrderBy(p => Number(p.From)))
        {
            var from = Number(p.From);
            var to = Number(p.To);
            if (from != next || to <= from || p.Classification is not ("GOOD" or "DEFECT")) throw Error("WAITING_LINEAGE");
            next = to;
            if (p.Classification != "GOOD") continue;
            segments.Add(new(Range(from, to), Range(from + offset, to + offset), Range(cursor, cursor + to - from)));
            cursor += to - from;
        }
        if (segments.Count is 0 or > 1000 || cursor != Number(r.Good) || next != Number(r.PhysicalTo) ||
            next + offset != Number(r.Scope.To) || next - start != cursor + Number(r.Defect)) throw Error("WAITING_LINEAGE");
        return segments.ToArray();
    }

    private static OutputPartitionV1[] Partition(OutputPartitionV1[] values, decimal quantity)
    {
        decimal cursor = 0;
        var result = new List<OutputPartitionV1>();
        foreach (var p in values.OrderBy(x => Number(x.From)))
        {
            var start = Number(p.From);
            var end = Number(p.To);
            if (start != cursor || end <= start || end > quantity ||
                p.Serial && (decimal.Truncate(start) != start || end != start + 1)) throw Error("PARTITION_INCOMPLETE");
            result.Add(p with { From = Fixed(start), To = Fixed(end) });
            cursor = end;
        }
        if (cursor != quantity) throw Error("PARTITION_INCOMPLETE");
        return result.ToArray();
    }

    private async Task<OutputInspectionProofV1?> HoldPolicy(OperationsAccessV1 a, OutputInspectionBindingV1 binding, CancellationToken ct)
    {
        if (policy == null) return null;
        var proof = await policy.HoldAsync(db, a.ActorId, binding, ct);
        if (proof == null) return null;
        if (proof.Binding != binding || proof.Mode != "REQUIRED" || proof.UnitKind is not ("DISCRETE" or "CONTINUOUS") ||
            !Exact(proof.Policy, "QA-POL") || !Version(proof.Policy.Version) ||
            !Exact(proof.Plan, "QA-PLAN") || !Version(proof.Plan.Version)) throw Error("QUALITY_POLICY_UNKNOWN");
        await Check(ct);
        a.AtCommit(Check);
        return proof;

        async Task Check(CancellationToken t)
        {
            if (!await policy.CanReadAsync(db, a.ActorId, proof, t)) throw Hidden();
            if (await policy.HoldAsync(db, a.ActorId, binding, t) != proof) throw Error("QUALITY_POLICY_UNKNOWN");
        }
    }

    private async Task DiscloseFact(OperationsAccessV1 a, WorkOrderExecutionReceiptV1 fact, CancellationToken ct)
    {
        var current = await WorkOrder.ReadWithinAsync(a, fact.Scope.RootId, fact.Fact.Id,
            long.Parse(fact.Fact.Version, CultureInfo.InvariantCulture), ct);
        if (!Equal(current.Receipt, fact)) throw Hidden();
    }

    private async Task<FinalOutputV1> Disclose(OperationsAccessV1 a, Guid root, Guid id, CancellationToken ct)
    {
        await Access(a, root, null, ct);
        var output = await ledger.Read(root, id, a.ActorId, ct);
        await DiscloseFact(a, output.Fact, ct);
        if (output.Quality.Policy is { } proof)
        {
            await Check(ct);
            a.AtCommit(Check);
            async Task Check(CancellationToken t)
            {
                if (policy == null || !await policy.CanReadAsync(db, a.ActorId, proof, t)) throw Hidden();
            }
        }
        return output;
    }

    public Task<FinalOutputV1> ReadAsync(Guid root, Guid id, CancellationToken ct = default) =>
        execution.RunWorkOrder(false, (a, t) => Disclose(a, root, id, t), ct);

    public Task<OutputDeclarationReceiptV1> OriginalAsync(Guid root, Guid operation, CancellationToken ct = default) =>
        execution.RunWorkOrder(false, async (a, t) =>
        {
            await Access(a, root, null, t);
            var result = await ledger.Original<OutputDeclarationReceiptV1>(a, root, operation, "DECLARE", null, t) ?? throw Hidden();
            if (result.OperationId != operation || !Equal(result.Output, await Disclose(a, root, result.Output.Id, t))) throw Hidden();
            return result;
        }, ct);

    public Task<OutputPreparationV1> PlanOriginalAsync(Guid root, Guid operation, CancellationToken ct = default) =>
        execution.RunWorkOrder(false, async (a, t) =>
        {
            await Access(a, root, null, t);
            var result = await ledger.Original<OutputPreparationV1>(a, root, operation, "PLAN", null, t) ?? throw Hidden();
            await DiscloseFact(a, result.Plan!.Fact, t);
            return result;
        }, ct);

    public Task<OutputSupplyV1> SupplyAsync(Guid root, Guid id, CancellationToken ct = default) =>
        execution.RunWorkOrder(false, async (a, t) =>
        {
            var supply = FinalOutputLedgerV1.Supply(await Disclose(a, root, id, t));
            await ledger.RequireDelivery(id, "SUP", Bytes(supply), t);
            return supply;
        }, ct);

    public Task<OutputPopulationV1> PopulationAsync(Guid root, Guid id, CancellationToken ct = default) =>
        execution.RunWorkOrder(false, async (a, t) =>
        {
            var output = await Disclose(a, root, id, t);
            await ledger.RequireDelivery(id, "QA", FinalOutputLedgerV1.QualityPayload(output), t);
            return output.Quality;
        }, ct);

    public Task<OutputQualitySourceV1> InspectionSourceAsync(Guid root, Guid id, CancellationToken ct = default) =>
        execution.RunWorkOrder(false, async (a, t) =>
        {
            var output = await Disclose(a, root, id, t);
            var source = FinalOutputLedgerV1.Inspection(output) ?? throw Error("QUALITY_POLICY_UNKNOWN");
            await ledger.RequireDelivery(id, "QA", Bytes(source), t);
            return source;
        }, ct);

    // SUP 按生成工序已采纳的事实查询。既有 WO 交接与 OUTPUT 发件原件通过同一份额和发生关联。
    public Task<OutputSupplyCutV1> SupplyForExecutionAsync(Guid root, Guid executionId, CancellationToken ct = default) =>
        execution.RunWorkOrder(false, async (a, t) =>
        {
            await Access(a, root, null, t);
            var source = await execution.OutputSource(a, root, executionId, t);
            if (source.Technical == null) throw Error("SOURCE_NOT_FINAL");
            var fact = WorkOrderRef(source.Event);
            var proof = await WorkOrder.ReadWithinAsync(a, root, fact.Id, long.Parse(fact.Version, CultureInfo.InvariantCulture), t);
            var r = proof.Receipt;
            if (r.Fact != fact || r.ExecutionId != executionId || !await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_mes_work_order_release_v1.handoffs WHERE tenant_id={Tenant}
                    AND root_id={root} AND snapshot_id={r.Scope.SnapshotId} AND operation_id={r.Scope.ReleaseId}
                    AND target='SUP' AND kind='RELEASED') AS "Value"
                """).SingleAsync(t)) throw Hidden();
            var unknown = new OutputSupplyCutV1("UNKNOWN", r, null, null, true);
            if (!proof.Effective || proof.PendingSuccessor) return unknown;
            var id = await db.Database.SqlQuery<Guid?>($"""
                SELECT output_id AS "Value" FROM cp6_mes_output_v1.outputs WHERE tenant_id={Tenant}
                AND root_id={root} AND generation={fact.Id} AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
                """).SingleOrDefaultAsync(t);
            if (id == null)
                return new OutputSupplyCutV1("WIP", r, Fixed(Number(r.Good)), null, proof.Restricted);
            var output = await Disclose(a, root, id.Value, t);
            if (!Equal(output.Fact, r) || output.Candidate.OutputId != source.Technical.OutputOccurrenceId) return unknown;
            var supplied = FinalOutputLedgerV1.Supply(output);
            await ledger.RequireDelivery(output.Id, "SUP", Bytes(supplied), t);
            return new OutputSupplyCutV1("OUTPUT", r, supplied.WorkInProcess, supplied, proof.Restricted);
        }, ct);
}
