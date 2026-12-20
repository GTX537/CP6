using System.Text.Json;
using CP6.Core.EFDbContext;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using CP6.Core.Services.Sys;
using CP6.Core.Services.Wms;
using CP6.Core.Services.Wms.StockKernel;
using Microsoft.EntityFrameworkCore;
using CP6.Entity.DomainModels.Mes;
using static CP6.Core.Services.Mes.MaterialValuesV1;

namespace CP6.Core.Services.Mes;

public sealed class MaterialObligationOwnerV1 : IMaterialResidualReaderV1
{
    private readonly CP6Context db;
    private readonly OperationsOwnerV1 owner;
    private readonly StockOperationsService stock;
    private readonly ScopeAuthorizationFenceV1 fence;
    private readonly QualitySpecificationRuntimeV1 runtime;
    private readonly IMaterialReadSourceV1? source;
    private readonly MaterialUpstreamDisclosure disclose;

    public MaterialObligationOwnerV1(CP6Context db, OperationsOwnerV1 owner, StockOperationsService stock,
        ScopeAuthorizationFenceV1 fence, QualitySpecificationRuntimeV1 runtime, IWorkOrderService workOrders,
        IEnumerable<IMaterialReadSourceV1> sources)
        : this(db, owner, stock, fence, runtime,
            (workOrders as WorkOrderService ?? throw Unavailable()).CheckIntakeSources, sources.SingleOrDefault()) { }

    internal MaterialObligationOwnerV1(CP6Context db, OperationsOwnerV1 owner, StockOperationsService stock,
        ScopeAuthorizationFenceV1 fence, QualitySpecificationRuntimeV1 runtime, MaterialUpstreamDisclosure disclose,
        IMaterialReadSourceV1? source) =>
        (this.db, this.owner, this.stock, this.fence, this.runtime, this.disclose, this.source) =
        (db, owner, stock, fence, runtime, disclose, source);

    private sealed record Access(OperationsAccessV1 Reader, MaterialLedgerV1.Head Head, MaterialReadGrantV1 Grant);
    private async Task<T> Run<T>(string permission, Func<OperationsAccessV1, CancellationToken, Task<T>> body, CancellationToken ct)
    {
        if (!owner.Owns(db) || !fence.Owns(db)) throw Unavailable();
        try
        {
            return await EngineeringIterationService.RetrySerialization(() =>
                owner.ExecuteAsync(OperationsOwnerV1.Mes, "query", true, async (reader, token) =>
                {
                    var lease = await fence.AcquireAsync(token);
                    await reader.ActionAsync(OperationsOwnerV1.Mes, ViewPermission, token);
                    if (permission != ViewPermission) await reader.ActionAsync(OperationsOwnerV1.Mes, permission, token);
                    await reader.SourceAsync(OperationsOwnerV1.Stock, token);
                    if (source == null) throw Unavailable();
                    reader.AtCommit(t => fence.ValidateAsync(lease, t));
                    return await body(reader, token);
                }, ct), ct, retryDeadlock: true);
        }
        catch (OrderPriceCorrectionException e) when (e.Status is 403 or 404) { throw Hidden(); }
        catch (ScopeAuthorizationExceptionV1 e) when (e.Status is 403 or 404) { throw Hidden(); }
        catch (ScopeAuthorizationExceptionV1) { throw Unavailable(); }
    }

    private async Task<Access> Open(OperationsAccessV1 reader, Guid id, string permission, CancellationToken ct)
    {
        if (id == Guid.Empty) throw Hidden();
        var head = await MaterialLedgerV1.Read(db, reader, id, disclose, ct);
        if (head.Scope.TenantId != db.CurrentTenantId || head.Scope.EnvironmentId != fence.EnvironmentId ||
            head.Scope.ActorId != reader.ActorId || head.Scope.EvidenceMode != runtime.EvidenceMode) throw Hidden();
        var binding = head.Transition.Binding;
        var provider = source ?? throw Unavailable();
        async Task<MaterialReadGrantV1> Check(CancellationToken token)
        {
            var grant = await provider.AuthorizeAsync(db, reader.ActorId, OperationsOwnerV1.Freeze(binding), permission, token);
            if (grant == null || grant.ActorId != reader.ActorId || grant.TenantId != db.CurrentTenantId ||
                grant.EnvironmentId != fence.EnvironmentId || grant.Mode != runtime.EvidenceMode ||
                grant.Mode is not ("DEMO" or "REAL") || grant.Binding != BindingProof(binding) ||
                !Text(grant.Consumer) || grant.Permission != permission || grant.Purpose != binding.Purpose ||
                permission == ReadPermission && grant.ServicePrincipalId.GetValueOrDefault() == Guid.Empty ||
                !ValidScope(grant.Scope) || !SameScope(grant.Scope, binding.ExecutionScope)) throw Hidden();
            return OperationsOwnerV1.Freeze(grant);
        }
        var current = await Check(ct);
        reader.AtCommit(async t => { if (!Equal(current, await Check(t))) throw Hidden(); });
        return new(reader, head, current);
    }

    private static StockRequestedUseV1 Use(MaterialLedgerV1.Head head) =>
        new("CONSUME", new(head.Transition.Binding.Purpose, "1"), Demand(head.Transition.Binding), Technical(head.Line));

    private async Task<MaterialResidualV1> Current(Access access, CancellationToken ct)
    {
        var head = access.Head;
        var b = head.Transition.Binding;
        var provider = source ?? throw Unavailable();
        var window = OperationsOwnerV1.Freeze(await provider.HoldAsync(db, OperationsOwnerV1.Freeze(access.Grant), ct));
        if (window == null || window.TenantId != db.CurrentTenantId || window.EnvironmentId != fence.EnvironmentId ||
            window.Mode != runtime.EvidenceMode || window.Binding != access.Grant.Binding || window.Transition != b.TransitionRef ||
            window.Lineage != head.Line.Plan.SourceLineage || !Proof(window.Authority, "MES_MAT") ||
            window.Pools is not { Length: > 0 and <= 200 } || window.Pools.Distinct().Count() != window.Pools.Length ||
            window.Pages == null || window.Protections == null || window.Protections.Any(p => !Proof(p)) ||
            window.Pages.Any(p => p == null || p.Claims == null || p.Pending == null || p.Movements == null ||
                p.Claims.Any(c => c == null) || p.Pending.Any(a => a == null || !ValidScope(a.Scope)) ||
                p.Movements.Any(m => m == null || m.Spans == null || m.Spans.Any(s => s == null))))
            throw Unavailable();
        await RequireDisclosure(access, window, ct);
        var status = await access.Reader.WorkOrders().Where(w => w.Id == b.RootWorkOrderId)
            .Select(w => new { w.Status, w.RowVersion }).SingleOrDefaultAsync(ct) ?? throw Hidden();
        if (status.RowVersion is not { Length: > 0 }) throw Unavailable();
        var control = await WorkOrderReleaseOwnerV1.MaterialControl(db, b, ct);
        var work = new MatEvidence(new("MES_WO", b.RootWorkOrderId.ToString("D"), Convert.ToBase64String(status.RowVersion)),
            Digest(new { status, control.Release, control.Suspension }));
        var reader = await access.Reader.SourceAsync(OperationsOwnerV1.Stock, ct);
        var cut = await stock.MaterialCut(reader, window, Use(head), ct);
        access.Reader.AtCommit(async t =>
        {
            await provider.ConfirmAsync(db, OperationsOwnerV1.Freeze(access.Grant), OperationsOwnerV1.Freeze(window), t);
            if (!await access.Reader.WorkOrders().AnyAsync(w => w.Id == b.RootWorkOrderId && w.RowVersion == status.RowVersion, t))
                throw Unavailable();
        });
        return MaterialResidualV1.Calculate(head, window, cut, work, control.Suspension != null ||
            status.Status is WorkOrderStatus.Interrupted or WorkOrderStatus.Cancelled);
    }

    private async Task RequireDisclosure(Access access, MaterialSourceWindowV1 original, CancellationToken ct)
    {
        async Task Check(CancellationToken t)
        {
            if (original.Binding != access.Grant.Binding || original.TenantId != db.CurrentTenantId ||
                original.EnvironmentId != fence.EnvironmentId || original.Mode != runtime.EvidenceMode ||
                !await source!.CanDiscloseAsync(db, OperationsOwnerV1.Freeze(access.Grant),
                    OperationsOwnerV1.Freeze(original), t)) throw Hidden();
        }
        await Check(ct);
        access.Reader.AtCommit(Check);
    }

    public Task<MaterialContextV1> ContextAsync(Guid id, CancellationToken ct) =>
        Run(ReadPermission, async (reader, token) => (await Current(await Open(reader, id, ReadPermission, token), token)).Context, ct);

    public Task<MaterialContextV1[]> ListAsync(Guid root, Guid snapshot, CancellationToken ct) =>
        Run(ViewPermission, async (reader, token) =>
        {
            await reader.RequireWorkOrderIdentity(root, token);
            var ids = await MaterialLedgerV1.List(db, root, snapshot, token);
            if (ids.Length == 0) throw Hidden();
            var result = new List<MaterialContextV1>();
            foreach (var id in ids)
                result.Add((await Current(await Open(reader, id, ViewPermission, token), token)).Context);
            return result.ToArray();
        }, ct);

    public Task<RemainingBasisV1> RemainingAsync(Guid id, MaterialBasisRequestV1 input, CancellationToken ct)
    {
        var request = OperationsOwnerV1.Freeze(input);
        return Run(ReadPermission, async (reader, token) =>
        {
            var access = await Open(reader, id, ReadPermission, token);
            if (request == null || !Version(request.ExpectedMaterialRevision) || !ValidCut(request.AsKnownCut))
                throw Error("INVALID_WIRE", 400);
            var result = await Current(access, token);
            if (request.ExpectedMaterialRevision != access.Head.Application.MaterialRevision) throw Error("MATERIAL_REVISION_CHANGED");
            if (!Equal(result.Context.AsKnownCut, request.AsKnownCut) || result.Context.Knowledge == "UNKNOWN")
                throw Unavailable();
            return result.Native;
        }, ct);
    }

    public async Task<ResidualHandoffV1> ReadAsync(Guid obligation, MaterialReadRequestV1 input, CancellationToken ct)
    {
        var request = OperationsOwnerV1.Freeze(input);
        Validate(request);
        try { return await Capture(obligation, request.RequestKey, request, ct); }
        catch (OrderPriceCorrectionException e) when (e.Message == "OPERATIONS_OUTCOME_UNKNOWN")
        {
            // 提交回包丢失只按原键查询，未观察到不能解释为允许重执。
            try
            {
                var saved = await OriginalAsync(obligation, request.RequestKey, ct);
                if (saved.RequestDigest != Digest(request)) throw Error("REQUEST_KEY_CONFLICT");
                return saved;
            }
            catch (OrderPriceCorrectionException miss) when (miss.Status == 404) { throw Unavailable(); }
        }
    }

    public Task<ResidualHandoffV1> OriginalAsync(Guid obligation, string requestKey, CancellationToken ct) =>
        Capture(obligation, requestKey, null, ct);

    private Task<ResidualHandoffV1> Capture(Guid id, string key, MaterialReadRequestV1? request, CancellationToken ct) =>
        Run(ReadPermission, async (reader, token) =>
        {
            var access = await Open(reader, id, ReadPermission, token);
            if (!Key(key)) throw Error("INVALID_WIRE", 400);
            var consumer = access.Grant.Consumer;
            await MaterialLedgerV1.Lock(db, "read/" + Digest(new { consumer, Mapping, key }), token);
            var saved = await MaterialLedgerV1.Original(db, consumer, key, token);
            if (saved != null)
            {
                var authorized = access;
                if (saved.Obligation != id)
                {
                    if (request == null) throw Hidden();
                    authorized = await Open(reader, saved.Obligation, ReadPermission, token);
                    if (authorized.Grant.Consumer != consumer) throw Hidden();
                }
                await RequireDisclosure(authorized, Decode<MaterialSourceWindowV1>(saved.Source), token);
                await stock.RequireMaterialCut(await reader.SourceAsync(OperationsOwnerV1.Stock, token), saved.Cut,
                    saved.Anchor, Use(authorized.Head), token);
                if (saved.Obligation != id) throw Error("REQUEST_KEY_CONFLICT");
                if (request != null && !saved.Request.AsSpan().SequenceEqual(Bytes(request))) throw Error("REQUEST_KEY_CONFLICT");
                var result = Decode<ResidualHandoffV1>(saved.Body);
                if (result.RequestDigest != Hash(saved.Request) || result.NativeRemainingBasisRef.Digest != Hash(saved.Native) ||
                    !Equal(result.Binding, access.Head.Transition.Binding) ||
                    result.CaptureRef.Digest != Digest(result with { CaptureRef = result.CaptureRef with { Digest = "" } }))
                    throw Unavailable();
                MaterialResidualV1.ValidateProjection(result, Decode<RemainingBasisV1>(saved.Native));
                return result;
            }
            if (request == null) throw Hidden();
            var current = await Current(access, token);
            var binding = access.Head.Transition.Binding;
            if (request.BindingRef != BindingProof(binding)) throw Error("BINDING_MISMATCH");
            if (request.ExpectedMaterialRevision != access.Head.Application.MaterialRevision) throw Error("MATERIAL_REVISION_CHANGED");
            if (!SameScope(request.RequestedScope, binding.ExecutionScope)) throw Error("SCOPE_MISMATCH");
            if (!Equal(current.Context.AsKnownCut, request.AsKnownCut)) throw Unavailable();
            var capture = Guid.NewGuid();
            var handoff = current.Handoff(capture, request);
            await MaterialLedgerV1.Save(db, reader, consumer, key, id, capture, current.StockCut, current.Anchor,
                Bytes(request), Bytes(current.Native), Bytes(current.Window), handoff, token);
            return handoff;
        }, ct);

    public static T Parse<T>(byte[] body) where T : class
    {
        try { return JsonSerializer.Deserialize<T>(body, MaterialValuesV1.Json) ?? throw Error("INVALID_WIRE", 400); }
        catch (JsonException) { throw Error("INVALID_WIRE", 400); }
    }
}
