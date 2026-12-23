using CP6.Core.EFDbContext;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Wms;
using Microsoft.EntityFrameworkCore;
using static CP6.Core.Services.Mes.MaterialValuesV1;
using static CP6.Core.Services.Mes.OutputPrecisionV1;
using In = CP6.Core.Services.Wms.InboundReceiptContractV1;

namespace CP6.Core.Services.Mes;

public sealed partial class FinalOutputOwnerV1
{
    private sealed record OriginalCall(FulfilmentRefV1 RequestRef, Guid OriginalKey, Guid CommandKey,
        string Phase, byte[] OriginalBody);
    private sealed record ReceiptSource(FinalOutputV1 Output, InboundRequestRowV1 Row,
        InboundProductionRequestV1 Input, OutputGrantCommandV1 Original);

    private static void ValidateRequest(OutputGrantCommandV1 command)
    {
        if (command == null || command.RootId == Guid.Empty || command.OutputId == Guid.Empty ||
            command.RequestKey == Guid.Empty || !In.Reference(command.Request)) throw Error("OUTPUT_REQUEST_INVALID", 400);
    }

    private async Task<ReceiptSource> Request(OperationsAccessV1 a, OutputGrantCommandV1 command, bool write,
        CancellationToken ct, bool missingClosure = false)
    {
        ValidateRequest(command);
        var output = await Disclose(a, command.RootId, command.OutputId, ct);
        await Access(a, command.RootId, "output.receipt", ct, write);
        var reader = await a.SourceAsync(OperationsOwnerV1.Receipt, ct);
        var store = new InboundReceiptStoreV1(db);
        var row = await store.ByKey(a.ActorId, command.RequestKey, ct) ?? throw Hidden();
        if (row.EnvironmentId != output.Fact.Scope.Authority.EnvironmentId || row.EnvironmentId != await store.Environment(ct))
            throw Hidden();
        var (request, digest) = In.Production(row.Input);
        var place = request.Destination;
        await CheckPlace(ct);
        if (missingClosure) throw Hidden();
        reader.AtCommit(CheckPlace);
        if (write) _ = await a.ActionAsync(OperationsOwnerV1.Receipt, "post", ct);
        var requestRef = In.RequestRef(row);
        if (!In.SameReference(request.OutputRef, output.Reference)) throw Hidden();
        if (row.Digest != digest || request.RequestKey != command.RequestKey || request.SourceKind != row.SourceKind ||
            !In.SameReference(command.Request, requestRef) || request.OutputLineKey != output.LineKey ||
            request.SiteId != output.Site.Id || request.SourceKind != (output.Fact.Scope.Purpose == "TRIAL" ? "TRIAL" : "PRODUCTION") ||
            output.Fact.Scope.Purpose is not ("TRIAL" or "PRODUCTION") || request.InputUom != output.Unit ||
            request.ConversionRef != null) throw Error("RECEIPT_REQUEST_CONFLICT");
        return new(output, row, request, command with { Request = requestRef });

        async Task CheckPlace(CancellationToken t)
        {
            if (!await (from l in reader.TransferLocations() join w in db.Warehouses.AsNoTracking() on l.WarehouseCd equals w.WarehouseCd
                       where !w.IsDeleted && w.Id == place.WarehouseId && l.Id == place.LocationId select l.Id).AnyAsync(t))
                throw Hidden();
        }
    }

    // 先校验来源与暂存状态，最后取得 IN 请求门。库存执行方须先在其事务预取 Canonical 和叶。
    private async Task HoldCurrent(OperationsAccessV1 a, ReceiptSource source, CancellationToken ct)
    {
        var o = source.Output;
        var fact = o.Fact;
        var proof = await WorkOrder.HoldForAdmissionAsync(db, a, fact.Scope.RootId, fact.Fact, o.Candidate, ct);
        if (!Equal(proof.Receipt, fact)) throw Error("OUTPUT_SOURCE_CHANGED");
        if (o.Quality.Policy == null || await HoldPolicy(a, o.Quality.Binding, ct) != o.Quality.Policy)
            throw Error("QUALITY_POLICY_UNKNOWN");
        await ledger.Hold("source", fact.IdentityDomain, ct);
    }

    private async Task<InboundReceiptFactV1[]> Calls(ReceiptSource source, CancellationToken ct)
    {
        var row = source.Row;
        var store = new InboundReceiptStoreV1(db);
        await store.HoldRequest(row.Id, ct);
        if (await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_inbound_receipt_v1.facts WHERE tenant_id={Tenant} AND request_id={row.Id}
              AND writer_xid=pg_current_xact_id_if_assigned()) AS "Value"
            """).SingleAsync(ct)) throw Error("RECEIPT_REQUEST_PENDING");
        var facts = await store.Committed(row.Id, await store.Capture(ct), ct);
        var call = facts.SingleOrDefault(f => f.Stage == "OWNER_CALL")?.Read<OriginalCall>();
        if (call == null || call.Phase != "SOURCE_GRANT" || call.CommandKey == Guid.Empty ||
            call.RequestRef != source.Original.Request || call.OriginalKey != row.RequestKey ||
            !call.OriginalBody.AsSpan().SequenceEqual(row.Input)) throw Error("RECEIPT_REQUEST_PENDING");
        return facts;
    }

    private Task<bool> Closed(Guid requestId, CancellationToken ct) => db.Database.SqlQuery<bool>($"""
        SELECT EXISTS(SELECT FROM cp6_mes_output_v1.closures WHERE tenant_id={Tenant} AND request_id={requestId}) AS "Value"
        """).SingleAsync(ct);

    private async Task<OutputGrantV1?> Issued(OperationsAccessV1 a, ReceiptSource source, CancellationToken ct)
    {
        var id = source.Row.Id;
        var operation = await db.Database.SqlQuery<Guid?>($"""
            SELECT operation_id AS "Value" FROM cp6_mes_output_v1.grants WHERE tenant_id={Tenant}
              AND output_id={source.Output.Id} AND request_id={id}
              AND writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned()
            """).SingleOrDefaultAsync(ct);
        if (operation == null) return null;
        var grant = await ledger.Original<OutputGrantV1>(a, source.Original.RootId, operation.Value, "GRANT",
            Bytes(source.Original), ct) ?? throw Unavailable();
        if (!Equal(grant, Grant(source))) throw Unavailable();
        return grant;
    }

    private static OutputGrantV1 Grant(ReceiptSource source)
    {
        var input = source.Input;
        var o = source.Output;
        var from = Number(input.SourceRange.From);
        var to = Number(input.SourceRange.To);
        if (from >= to || to > Number(o.Quantity) || Number(input.InputQty) != to - from ||
            o.Quality.Policy?.UnitKind == "DISCRETE" && (decimal.Truncate(from) != from || decimal.Truncate(to) != to) ||
            o.Partitions.Any(p => p.Serial && (Inside(Number(p.From), Number(p.To), from) ||
                                                Inside(Number(p.From), Number(p.To), to))))
            throw Error("OUTPUT_RANGE_INVALID");
        var pieces = new List<OutputCoordinateV1>();
        foreach (var map in o.Coordinates)
        {
            var start = Number(map.Output.From);
            var left = Math.Max(from, start);
            var right = Math.Min(to, Number(map.Output.To));
            if (left >= right) continue;
            QualityRangeV1 Project(QualityRangeV1 r) => Range(Number(r.From) + left - start, Number(r.From) + right - start);
            pieces.Add(new(Project(map.Physical), Project(map.Produced), Range(left, right)));
        }
        if (pieces.Sum(p => Number(p.Output.To) - Number(p.Output.From)) != to - from) throw Error("WAITING_LINEAGE");

        var id = source.Row.Id;
        var wire = new ReturnStockWireSourceV1("MES_OUTPUT", "PRODUCTION_RECEIPT", o.Reference.Id, o.LineKey,
            $"OUTPUT/{o.Id:D}/RECEIPT/{id:D}", o.Reference.Version);
        var leaf = new ReturnStockOccurrenceV1(wire.Producer, wire.ExecutionKey, "RECEIPT");
        var subject = new OutputReceiptSubjectV1(wire, "P1", Range(0, to - from));
        var request = source.Original.Request;
        var grant = new FulfilmentRefV1("MES", id.ToString("D"), "1",
            Digest(new { request, source.Row.ActorId, input, o.Reference, o.Allowance, leaf, subject, pieces, o.Quality.SourceKey }));
        return new(input.RequestKey, request, grant, o.Reference, o.Allowance, o.Quantity, leaf, subject, Range(from, to),
            pieces.ToArray(), o.Quality.SourceKey, o.Fact.Fact, o.Fact.Scope.WorkOrderNo, input);

        static bool Inside(decimal left, decimal right, decimal point) => left < point && point < right;
    }

    public Task<OutputGrantV1> GrantAsync(OutputGrantCommandV1 command, CancellationToken ct = default) =>
        execution.RunWorkOrder(true, (a, t) => GrantWithinAsync(a, command, t), ct);

    internal async Task<OutputGrantV1> GrantWithinAsync(OperationsAccessV1 a, OutputGrantCommandV1 command, CancellationToken ct)
    {
        var source = await Request(a, command, true, ct);
        var o = source.Output;
        var id = source.Row.Id;
        await ledger.Hold("command", id, ct);
        if (await Closed(id, ct)) throw Error("OUTPUT_REQUEST_CLOSED", 410);
        if (await Issued(a, source, ct) is { } saved) return saved;
        await HoldCurrent(a, source, ct);
        var facts = await Calls(source, ct);
        if (await Closed(id, ct) || facts.Any(f => f.Stage is "CLOSE_CALL" or "TERMINAL"))
            throw Error("OUTPUT_REQUEST_CLOSED", 410);
        if (facts.Any(f => f.Stage is "STOCK_PLAN" or "GRANT")) throw Error("RECEIPT_REQUEST_CONFLICT");
        var grant = Grant(source);
        var start = Number(grant.SourceRange.From);
        var end = Number(grant.SourceRange.To);
        if (await db.Database.SqlQuery<bool>($"""
            SELECT EXISTS(SELECT FROM cp6_mes_output_v1.grants g WHERE g.tenant_id={Tenant} AND g.output_id={o.Id}
               AND g.start_at<{end} AND g.end_at>{start}
               AND NOT EXISTS(SELECT FROM cp6_mes_output_v1.closures c WHERE c.tenant_id=g.tenant_id
                 AND c.request_id=g.request_id AND c.state='FENCED_NOT_SENT'
                 AND c.writer_xid IS DISTINCT FROM pg_current_xact_id_if_assigned())) AS "Value"
            """).SingleAsync(ct)) throw Error("OUTPUT_RANGE_RESERVED");
        await ledger.Append(a, o.Fact, id, "GRANT", Bytes(source.Original), grant, ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO cp6_mes_output_v1.grants(tenant_id,environment_id,root_id,execution_id,output_id,request_id,
              operation_id,leaf,start_at,end_at)
            VALUES({Tenant},{source.Row.EnvironmentId},{command.RootId},{o.Fact.ExecutionId},{o.Id},{id},{id},
                   {grant.Leaf.OccurrenceKey},{start},{end})
            """, ct);
        a.AtCommit(async last =>
        {
            if (!await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_mes_output_v1.grants WHERE tenant_id={Tenant} AND output_id={o.Id}
                    AND request_id={id} AND writer_xid=pg_current_xact_id_if_assigned()
                    AND start_at={start} AND end_at={end} AND leaf={grant.Leaf.OccurrenceKey}) AS "Value"
                """).SingleAsync(last) || await Closed(id, last)) throw Unavailable();
        });
        return grant;
    }

    public Task<OutputGrantV1> GrantOriginalAsync(OutputGrantCommandV1 command, CancellationToken ct = default) =>
        execution.RunWorkOrder(false, async (a, t) =>
            await Issued(a, await Request(a, command, false, t), t) ?? throw Hidden(), ct);

    // 只证明来源和该叶仍可参加，不能单独提交收货或替代 IN 的永久启动、Stock 及最终专业准入。
    internal async Task<OutputGrantV1> HoldForReceiptAsync(CP6Context transaction, OperationsAccessV1 a,
        OutputGrantCommandV1 command, FulfilmentRefV1 expectedGrant, OutputReceiptSubjectV1? subject, CancellationToken ct)
    {
        if (!ReferenceEquals(db, transaction) || !a.OwnsContext(db) || !a.HoldsWriteFence) throw Unavailable();
        var source = await Request(a, command, true, ct);
        var grant = await Issued(a, source, ct) ?? throw Hidden();
        if (!In.Reference(expectedGrant) || !In.SameReference(grant.GrantRef, expectedGrant) ||
            subject == null || subject != grant.Subject) throw Error("RECEIPT_SUBJECT_MISMATCH");
        await HoldCurrent(a, source, ct);
        var facts = await Calls(source, ct);
        if (await Closed(source.Row.Id, ct) || facts.Any(f => f.Stage is "CLOSE_CALL" or "TERMINAL"))
            throw Error("OUTPUT_REQUEST_CLOSED", 410);
        a.AtCommit(async last =>
        {
            if (await Closed(source.Row.Id, last) ||
                await new InboundReceiptStoreV1(db).HasStaged(source.Row.Id, "CLOSE_CALL", last)) throw Error("OUTPUT_REQUEST_CLOSED", 410);
        });
        return grant;
    }

    private async Task<(ReceiptSource Source, OutputClosureV1? Previous)> ResolveClose(OperationsAccessV1 a,
        OutputCloseCommandV1 command, bool write, CancellationToken ct)
    {
        ValidateRequest(command.Original);
        var root = command.Original.RootId;
        await Access(a, root, "output.receipt", ct, write);
        var reader = await a.SourceAsync(OperationsOwnerV1.Receipt, ct);
        if (!await reader.TransferLocations().AnyAsync(ct)) throw Hidden();
        if (write) await ledger.Hold("command", command.OperationId, ct);
        var saved = await ledger.ClosedRequest(a, root, command.OperationId, ct);
        // 查无编号也走同一读门。仅新关闭可以用本次申请创建记录。
        var source = await Request(a, saved ?? command.Original, write, ct, missingClosure: !write && saved == null);
        var original = command.Original;
        if (In.SameReference(original.Request, source.Original.Request))
            original = original with { Request = source.Original.Request };
        var previous = await ledger.Original<OutputClosureV1>(a, root, command.OperationId, "CLOSE",
            Bytes(command with { Original = original }), ct);
        if ((previous == null) != (saved == null)) throw Unavailable();
        return (source, previous);
    }

    public Task<OutputClosureV1> CloseAsync(OutputCloseCommandV1 command, CancellationToken ct = default) =>
        execution.RunWorkOrder(true, async (a, t) =>
        {
            if (command?.Original == null || command.OperationId == Guid.Empty) throw Error("OUTPUT_INVALID", 400);
            var (source, previous) = await ResolveClose(a, command, true, t);
            if (previous != null) return previous;
            var o = source.Output;
            var op = command.OperationId;
            var root = source.Original.RootId;
            var id = source.Row.Id;
            var bytes = Bytes(command with { Original = source.Original });
            await ledger.Hold("source", o.Fact.IdentityDomain, t);
            var facts = await Calls(source, t);
            if (await Closed(id, t)) throw Error("OUTPUT_REQUEST_CLOSED", 410);
            var grant = await Issued(a, source, t);
            var close = facts.SingleOrDefault(f => f.Stage == "CLOSE_CALL")?.Read<OriginalCall>();
            if (close != null && (close.RequestRef != source.Original.Request || close.CommandKey != op ||
                close.OriginalKey != op || close.Phase != "CLOSE" || close.OriginalBody.Length == 0))
                throw Error("RECEIPT_REQUEST_CONFLICT");
            // IN 的永久关闭记录与本域墓碑必须同时存在。单次查无计划、超时或派送不明不释放占用。
            var fenced = close != null && !facts.Any(f => f.Stage is "GRANT" or "STOCK_PLAN" or "TERMINAL");
            var state = !fenced ? "FENCE_ONLY" : grant == null ? "NOT_RESERVED" : "FENCED_NOT_SENT";
            var result = new OutputClosureV1(op, source.Row.RequestKey, source.Original.Request, grant?.GrantRef,
                state, state == "FENCED_NOT_SENT");
            await ledger.Append(a, o.Fact, op, "CLOSE", bytes, result, t);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO cp6_mes_output_v1.closures(tenant_id,environment_id,root_id,execution_id,output_id,request_id,operation_id,state)
                VALUES({Tenant},{source.Row.EnvironmentId},{root},{o.Fact.ExecutionId},{o.Id},{id},{op},{state})
                """, t);
            a.AtCommit(async last =>
            {
                if (!await Closed(id, last)) throw Unavailable();
            });
            return result;
        }, ct);

    public Task<OutputClosureV1> CloseOriginalAsync(OutputCloseCommandV1 command, CancellationToken ct = default) =>
        execution.RunWorkOrder(false, async (a, t) =>
        {
            if (command?.Original == null) throw Hidden();
            return (await ResolveClose(a, command, false, t)).Previous ?? throw Hidden();
        }, ct);
}
