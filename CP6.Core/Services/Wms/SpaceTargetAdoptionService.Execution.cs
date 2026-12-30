using System.Globalization;
using System.Text.Json;
using CP6.Core.Services.Erp;
using CP6.Core.Services.Integration;
using CP6.Core.Services.Plm;
using Microsoft.EntityFrameworkCore;
using EI = CP6.Core.Services.Wms.ExecutionIntentStoreV1;
using Reader = CP6.Core.Services.Wms.SpaceTargetDefinitionService.AdoptionReader;
using static CP6.Core.Services.Integration.MainOwnerOperationJournalV1;
using static CP6.Core.Services.Wms.SpaceAdoptionWireV1;
using static CP6.Core.Services.Wms.SpaceTargetDefinitionService;

namespace CP6.Core.Services.Wms;

public sealed partial class SpaceTargetAdoptionService
{
    private sealed record Dispatch(SpaceGuardRequestV1? Request, bool Apply = false);
    private static EngineeringSourceRefV1 Binding(SpaceAdoptionOriginalV1 item) =>
        WriterBinding(item.Space, item.Envelope.Publication.TenantId, item.Plan.WarehouseId, item.WarehouseCode);

    internal static EngineeringSourceRefV1 WriterBinding(EI.Space space, Guid tenant, Guid warehouse, string code) =>
        new(Owner, space.EnvironmentId, "1", Digest(Encode(new
        {
            Space = space, TenantId = tenant, WarehouseId = warehouse, WarehouseCode = code,
            capability = SpaceBinAdoptionParticipantV1.Capability, epoch = "1"
        })));

    private static void ValidateCommand(SpaceAdoptionCommandV1 input)
    {
        if (input == null || input.OperationId == Guid.Empty || input.CanonicalId == Guid.Empty || !Hash(input.SemanticDigest)
            || input.Step == null || input.Step.AttemptId == Guid.Empty || Number(input.Step.ExecutionRevision) == 0
            || Number(input.Step.AttemptRevision) == 0 || input.Step.Kind is not ("ADOPT" or "LOOKUP_PROTECTION"
                or "CONTINUE_BUSINESS" or "ABANDON" or "CONFIRM_COMMITTED" or "RELEASE_SEALED")) throw Invalid();
    }

    public async Task<SpaceAdoptionViewV1> CommandAsync(Guid warehouse, SpaceAdoptionCommandV1 input,
        CancellationToken ct = default, SpaceAdoptionHeadersV1? headers = null)
    {
        ValidateCommand(input);
        var dispatch = await Run(warehouse, true, (access, reader, t) => Start(access, reader, warehouse, input, headers, t), ct);
        try
        {
            return await FinishRegistered(warehouse, input, dispatch, ct);
        }
        catch (OrderPriceCorrectionException e) when (e.Status == 412 || e is { Status: 503, Message: "TECHNICAL_RETRY" })
        {
            // 这里只能证明后续步骤未完成，不能把已提交的 Start 当作回滚。
            throw new OrderPriceCorrectionException("SPACE_ADOPTION_LOOKUP_REQUIRED", 409, e);
        }
    }

    private async Task<SpaceAdoptionViewV1> FinishRegistered(Guid warehouse, SpaceAdoptionCommandV1 input,
        Dispatch dispatch, CancellationToken ct)
    {
        if (dispatch.Request is { } request)
        {
            // 只有持久化的请求可以离开事务。丢包保留 WORKING 和原动作键，由原操作的恢复步骤继续。
            SpaceGuardResponseV1? response;
            try { response = await Source.DispatchAsync(request, ct); }
            catch (Exception e) when (e is TimeoutException or IOException or HttpRequestException)
            {
                response = null;
            }
            if (response != null)
            {
                var result = OperationsOwnerV1.Freeze(response);
                var apply = await Run(warehouse, true, (access, reader, t) =>
                    Observe(access, reader, warehouse, input, request, result, t), ct);
                dispatch = new(null, apply);
            }
        }
        if (dispatch.Apply)
            await Run(warehouse, true, (access, reader, t) => Apply(access, reader, warehouse, input, t), ct);
        return await OperationAsync(warehouse, input.OperationId, ct);
    }

    private async Task<(SpaceAdoptionOriginalV1 Item, bool Registered, bool ActionDenied)> InspectCommand(
        OperationsAccessV1 access, Reader reader, Guid warehouse, SpaceAdoptionCommandV1 c,
        SpaceAdoptionHeadersV1? headers, CancellationToken ct, bool resolving = false)
    {
        var old = await CommandOriginal(access, warehouse, c.OperationId, ct);
        var item = await Disclose(reader, warehouse, old?.CanonicalId ?? headers?.Target ?? c.CanonicalId, ct);
        var actionDenied = false;
        if (resolving && old == null)
        {
            try { await Permission(access, warehouse, c.Step.Kind, ct); }
            catch (OrderPriceCorrectionException e) when (e is { Status: 403, Message: "ACTION_FORBIDDEN" }
                && item.Plan.SemanticDigest == c.SemanticDigest)
            {
                // 仅核对本人未登记的操作。仍须核对请求头和普通查看权，不能据此授权重送。
                actionDenied = true;
            }
        }
        if (headers != null && (headers.Target != c.CanonicalId || headers.OperationId != c.OperationId)) throw Invalid();
        if (string.IsNullOrEmpty(c.Etag) || headers is { Tag: null })
            throw new OrderPriceCorrectionException("IF_MATCH_REQUIRED", 428);
        if (headers != null && headers.Tag != c.Etag) throw StaleAction();
        if (old != null && old != c || item.Plan.SemanticDigest != c.SemanticDigest) throw Conflict();
        return (item, old != null, actionDenied);
    }

    private static async Task<bool> CheckStep(Frame frame, SpaceAdoptionCommandV1 c, CancellationToken ct)
    {
        var kind = c.Step.Kind;
        var replay = kind == "ADOPT" && frame.Intent.State != "OPEN";
        if (kind == "ABANDON" && frame.Intent.State == "APPLIED")
            throw new OrderPriceCorrectionException("ALREADY_APPLIED", 409);
        if (replay)
        {
            var a = (await frame.Store.Actions(ct)).Single(x => x.Kind == "PREPARE");
            if (c.Step != new SpaceAdoptionStepV1("ADOPT", a.Id, "1", "1")
                || c.Etag != $"\"WMSA1:{c.CanonicalId:D}:1:{a.Id:D}:1\"") throw StaleAction();
        }
        else if (frame.Tag != c.Etag || c.Step != frame.Next && c.Step != frame.Abandon) throw StaleAction();
        return replay;
    }

    // 与 Start 共用写保护和已提交原件查询。核对不登记、不认领动作，也不调用外部运输。
    public Task<SpaceAdoptionRegistrationV1> ResolveAsync(Guid warehouse, SpaceAdoptionCommandV1 input,
        SpaceAdoptionHeadersV1 headers, CancellationToken ct = default)
    {
        ValidateCommand(input);
        return Run<SpaceAdoptionRegistrationV1>(warehouse, true, async (access, reader, t) =>
        {
            var (item, registered, actionDenied) = await InspectCommand(access, reader, warehouse, input, headers, t, resolving: true);
            if (registered)
                return new(warehouse, input, "REGISTERED", await View(reader, item, input, t));

            var frame = await Open(item, t);
            if (frame.Decision?.Receipt != null)
                await reader.Locations(item.Plan.Members.Select(m => m.LocationId).ToArray(), t);
            if (actionDenied)
                return new(warehouse, input, "NOT_REGISTERED", Reason: "SPACE_ADOPTION_ACTION_DENIED");
            try
            {
                var replay = await CheckStep(frame, input, t);
                if (!replay && input.Step.Kind is ("ADOPT" or "LOOKUP_PROTECTION"))
                {
                    if (item.Check != "READY" || !await reader.Current(item.Cut, t)) throw Stale();
                    if (input.Step.Kind == "ADOPT") await Store.CheckReservation(item, t);
                    else await Store.RequirePredecessor(item, t);
                }
            }
            catch (OrderPriceCorrectionException e) when (e.Message is "RECOVERY_VERSION_STALE" or "STALE_PREDECESSOR"
                or "ALREADY_APPLIED" or "SPACE_ADOPTION_OVERLAP")
            {
                return new(warehouse, input, "REJECTED_BEFORE_REGISTRATION", Reason: e.Message);
            }
            return new(warehouse, input, "NOT_REGISTERED");
        }, ct);
    }

    private async Task<Dispatch> Start(OperationsAccessV1 access, Reader reader, Guid warehouse,
        SpaceAdoptionCommandV1 c, SpaceAdoptionHeadersV1? headers, CancellationToken ct)
    {
        var (item, registered, _) = await InspectCommand(access, reader, warehouse, c, headers, ct);
        if (registered) return new(null);
        var frame = await Open(item, ct);
        var kind = c.Step.Kind;
        var replay = await CheckStep(frame, c, ct);

        if (!replay) await Permission(access, warehouse, kind, ct);
        if (!replay && kind != "ABANDON" && source == null)
            throw new OrderPriceCorrectionException("SPACE_ADOPTION_SOURCE_UNAVAILABLE", 503);
        await Journal.Store(CommandOwner, Contract, c.OperationId, access.ActorId, Encode(c),
            new { c.CanonicalId, c.Step, item.ExecutionId }, [warehouse, c.CanonicalId],
            new { action = kind, c.SemanticDigest, c.Etag }, ct);
        if (replay) return new(null);
        if (kind == "ABANDON")
        {
            // 失去完整写者保护时，查不到批次也不能据此宣告零效果。
            await Store.RequireCoverage(ct);
            access.AtCommit(Store.RequireCoverage);
            if (await db.Database.SqlQuery<bool>($"""
                SELECT EXISTS(SELECT FROM cp6_space_bin_v1.batches
                  WHERE tenant_id={Tenant} AND execution_id={item.ExecutionId}) AS "Value"
                """).SingleAsync(ct)) throw Unproven();
            var decision = await frame.Store.Seal(frame.Intent.Revision, "ADOPTION_ABANDONED", ct);
            var closure = new EngineeringSourceRefV1(Owner, Guid.NewGuid(), "1", Digest(System.Text.Encoding.UTF8.GetBytes(decision)));
            await Store.Decide(access, item, new(null, closure), decision, ct);
            return new(null);
        }

        if (Source.SandboxId != item.Space.SandboxScopeId) throw Unproven();
        if (kind == "CONTINUE_BUSINESS")
        {
            await RequireExecution(access, frame, ct);
            return new(null, true);
        }
        if (kind is "ADOPT" or "LOOKUP_PROTECTION")
        {
            await CurrentSource(access, item, ct);
            if (item.Check != "READY" || !await reader.Current(item.Cut, ct)) throw Stale();
            if (kind == "ADOPT")
            {
                await Store.RequireCoverage(ct);
                access.AtCommit(Store.RequireCoverage);
                await Store.Reserve(item, Binding(item), ct);
                await frame.Store.TakeOver(frame.Intent.Revision, frame.Intent.ExecutionEpoch, ct);
            }
            else await Store.RequireWriter(item, Binding(item), ct);
        }
        var action = await frame.Store.ClaimAction(frame.Action.Id, ct);
        return new(new(Tenant, c.CanonicalId, frame.Binding, action, frame.Decision?.Receipt?.Reference ?? frame.Decision?.Closure));
    }

    private static async Task Permission(OperationsAccessV1 access, Guid warehouse, string kind, CancellationToken ct)
    {
        if (kind is "ADOPT" or "LOOKUP_PROTECTION" or "CONTINUE_BUSINESS")
            await Authorize(access, warehouse, "space-adopt", ct);
        if (kind is "LOOKUP_PROTECTION" or "CONTINUE_BUSINESS")
            await Authorize(access, warehouse, "space-resume", ct);
        if (kind == "ABANDON") await Authorize(access, warehouse, "space-abandon", ct);
        if (kind is "CONFIRM_COMMITTED" or "RELEASE_SEALED") await Authorize(access, warehouse, "space-finalize", ct);
    }

    private async Task<Frame> Reopen(OperationsAccessV1 access, Reader reader, Guid warehouse, SpaceAdoptionCommandV1 command,
        CancellationToken ct)
    {
        if (await CommandOriginal(access, warehouse, command.OperationId, ct) != command) throw Hidden();
        var item = await Disclose(reader, warehouse, command.CanonicalId, ct);
        await Permission(access, warehouse, command.Step.Kind, ct);
        return await Open(item, ct);
    }

    private async Task<bool> Observe(OperationsAccessV1 access, Reader reader, Guid warehouse, SpaceAdoptionCommandV1 command,
        SpaceGuardRequestV1 request, SpaceGuardResponseV1 reply, CancellationToken ct)
    {
        var f = await Reopen(access, reader, warehouse, command, ct);
        var item = f.Item;
        if (f.Action.Id != request.Action.Id || f.Action.State != "WORKING"
            || f.Action.AttemptEpoch != request.Action.AttemptEpoch || f.Action.AttemptRevision != request.Action.AttemptRevision
            || request.Binding.PrepareDigest != f.Binding.PrepareDigest)
            // 封闭或另一轮查回已经推进原步骤。丢弃迟到回包，由 FinishRegistered 按原号读最新结果。
            return false;
        var o = reply.Outcome;
        var expected = f.Decision?.Receipt?.Reference ?? f.Decision?.Closure;
        if (o == null || request.Decision != expected || reply.Decision != expected || o.Owner != SourceOwner
            || o.ActionKey != f.Action.Id || o.ActionDigest != Digest(System.Text.Encoding.UTF8.GetBytes(f.Action.Payload))
            || o.PrepareRequestKey != f.Binding.Prepare.RequestKey || o.PrepareRequestDigest != f.Binding.PrepareDigest
            || o.ExecutionIntentId != item.ExecutionId || o.ScopeDigest != item.ScopeDigest
            || o.CandidateDigest != item.Plan.SemanticDigest) throw Conflict();
        if (o.State == "UNKNOWN" || o.State == "NOT_OBSERVED") return false;
        var valid = f.Action.Kind switch
        {
            "PREPARE" => o.State == "PROTECTED",
            "CONFIRM_COMMITTED" => o.State == "CONFIRMED_TRANSITIONED",
            "RELEASE_SEALED" => o.State is "RELEASED" or "CLOSED_NO_EFFECT",
            _ => false
        };
        if (!valid || o.Coverage != "COMPLETE" || o.PendingApplications != 0 || o.Receipt == null
            || !Ref(Reference(o.Receipt), SourceOwner) || reply.ExpiresAt <= await Now(ct)
            || o.State != "CLOSED_NO_EFFECT" && (!Text(o.PrepareId) || !Text(o.GuardEpoch) || !Text(o.ControlRevision))
            || !await Source.MatchesOutcomeOwnedAsync(access, request, reply, ct))
            throw Conflict();
        access.AtCommit(async t =>
        {
            if (!await Source.MatchesOutcomeOwnedAsync(access, request, reply, t) || reply.ExpiresAt <= await Now(t))
                throw Unproven();
        });
        await f.Store.Observe(f.Action.Id, f.Action.AttemptEpoch, o, ct);
        if (f.Action.Kind != "PREPARE") return false;
        var guard = Reference(o.Receipt);
        await CurrentSource(access, item, ct, guard);
        await Store.RequireWriter(item, Binding(item), ct);
        var ready = await f.Store.Ready(f.Intent.Revision, f.Intent.ExecutionEpoch, ct);
        var p = item.Envelope.Publication;
        var execution = new SpaceBinExecutionV1(item.ExecutionId, item.Plan.CanonicalId, ready.ExecutionEpoch,
            Tenant, access.ActorId, p.Site, item.WarehouseCode, p.System + "/" + p.Namespace,
            item.PublicationId, Number(p.SourceRevision), item.Plan.SemanticDigest, item.Cut, Binding(item), 1, guard,
            SpaceBinAdoptionParticipantV1.Capability, await BindLines(item, access.ActorId, ct));
        await Writer.BindOwnedAsync(access, execution, reply.ExpiresAt, ct);
        return true;
    }

    private async Task<SpaceBinExecutionV1> RequireExecution(OperationsAccessV1 access, Frame f, CancellationToken ct)
    {
        var item = f.Item;
        var original = await Journal.ReadCommitted(SpaceBinAdoptionParticipantV1.Owner, item.ExecutionId, ct);
        if (original?.Input == null || original.Actor != access.ActorId || f.Intent.State != "READY"
            || f.Action.LastConfirmed?.Receipt == null || !Matches(original, original.Input)) throw Unproven();
        var execution = JsonSerializer.Deserialize<SpaceBinExecutionV1>(original.Input) ?? throw Unproven();
        if (execution.CanonicalId != item.Plan.CanonicalId || execution.Generation != f.Intent.ExecutionEpoch
            || execution.ExecutionId != item.ExecutionId || execution.PublicationId != item.PublicationId
            || execution.SemanticDigest != item.Plan.SemanticDigest || execution.WriterBinding != Binding(item)
            || execution.Protection != Reference(f.Action.LastConfirmed.Receipt)
            || !Encode(execution.Cut).AsSpan().SequenceEqual(Encode(item.Cut))) throw Unproven();
        return execution;
    }

    private async Task<bool> Apply(OperationsAccessV1 access, Reader reader, Guid warehouse,
        SpaceAdoptionCommandV1 command, CancellationToken ct)
    {
        var f = await Reopen(access, reader, warehouse, command, ct);
        if (f.Decision != null) return false;
        var item = f.Item;
        var execution = await RequireExecution(access, f, ct);
        await CurrentSource(access, item, ct, execution.Protection);
        await Store.RequireWriter(item, execution.WriterBinding, ct);
        // EI 的短保存点到这里均已释放。首次初始化直接参加根事务，不能放在 Apply 的回调中。
        var results = await Writer.EnlistOwnedAsync(access, execution, ct);
        var writes = await Store.Map(item, ct);
        if (writes.Length != item.Plan.Members.Length || results.Length != writes.Length) throw Unproven();
        for (var index = 0; index < writes.Length; index++)
        {
            var m = item.Plan.Members[index];
            var w = writes[index];
            var r = results[index];
            if (w.SourceId != m.SourceId || w.LocationId != m.LocationId || w.OperationId != m.Mapping.Id
                || w.Action != m.Change || w.Effect != r.Effect || w.LocationEtag != r.Etag
                || !Hash(w.BinDigest) || !Hash(w.NativeDigest)) throw Unproven();
        }
        var digest = Digest(Encode(writes));
        var reference = new EngineeringSourceRefV1(Owner, Guid.NewGuid(), "1", Digest(Encode(new
            { item.Plan.CanonicalId, item.ExecutionId, item.Plan.SemanticDigest, digest, execution.Protection })));
        var receipt = new SpaceAdoptionReceiptV1(reference, item.Plan.CanonicalId, item.ExecutionId,
            item.Plan.SemanticDigest, digest, writes);
        var eiDecision = await f.Store.Apply(f.Intent.Revision, f.Intent.ExecutionEpoch, _ =>
            Task.FromResult(new EI.EffectResult(Evidence(reference), JsonSerializer.Serialize(receipt))), ct);
        await Store.Decide(access, item, new(receipt, null), eiDecision, ct);
        access.AtCommit(t => Store.RequireWriter(item, execution.WriterBinding, t));
        return true;
    }
}
