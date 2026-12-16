using System.Text.Json;
using System.Text.Json.Nodes;
using CP6.Core.EFDbContext;
using CP6.Entity.DomainModels.Wf;
using Microsoft.EntityFrameworkCore;

namespace CP6.Core.Services.Wf;

/// <summary>
/// 流程引擎状态机（OA 章03 §4/§5/§6）。SubmitAsync 建实例进首节点；ActAsync 办理(幂等)+会签判定+流转。
/// 会签三规则 EvaluateNodeCounts 抽为纯静态便于单测。审批人 → IApproverResolver；条件流转 → ConditionEvaluator。
/// </summary>
public partial class FlowEngine : IFlowEngine
{
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

    private readonly CP6Context _db;
    private readonly IApproverResolver _approver;
    private readonly IWfNotifier _notifier;
    private readonly ApprovalDispatcher _dispatcher;
    private readonly IReadOnlyDictionary<string, INodeHandler> _handlers;
    private readonly IApprovalStagePlanner _planner;
    internal bool DeferSynchronousWebApi { get; private set; }

    public FlowEngine(CP6Context db, IApproverResolver approver, IWfNotifier? notifier = null,
                      ApprovalDispatcher? dispatcher = null, IEnumerable<INodeHandler>? handlers = null,
                      IApprovalStagePlanner? planner = null)
    {
        _db = db;
        _approver = approver;
        _notifier = notifier ?? new NullWfNotifier();   // 无 SignalR 环境/单测 → 空推送
        _dispatcher = dispatcher ?? new ApprovalDispatcher(Array.Empty<IApprovalCallback>());  // 无业务回调（纯 OA/单测）→ 空分发
        _handlers = (handlers ?? DefaultHandlers()).ToDictionary(h => h.Type, StringComparer.OrdinalIgnoreCase);
        _planner = planner ?? new ApprovalStagePlanner(_approver);   // 测试 Engine(db) 不传 → 内部 new,保 Wf 测绿
    }

    // ★ T5：start/approval/end + parallelSplit/parallelJoin；A-T6：serviceTask；
    // ★ hardening A-T3：inclusiveSplit/inclusiveJoin（第 7/8 个，spec D3）；
    // ★ subflow B-T1：subFlow（第 9 个，spec §3.1）。九 handler。
    private static IEnumerable<INodeHandler> DefaultHandlers() => new INodeHandler[]
    {
        new StartNodeHandler(), new ApprovalNodeHandler(), new EndNodeHandler(),
        new ParallelSplitNodeHandler(), new ParallelJoinNodeHandler(),
        new ServiceTaskNodeHandler(Array.Empty<IServiceTaskExecutor>()),
        new InclusiveSplitNodeHandler(), new InclusiveJoinNodeHandler(),
        new SubFlowNodeHandler(),   // ★ 子流程 B-T1：第 9 个（缺省上限 100；DI 实例携 app 配置）
    };

    public async Task<Guid> SubmitAsync(string flowKey, Guid starterId, string varsJson, string? bizType = null,
        string? bizId = null, Guid? instanceId = null)
    {
        ApprovalDispatcher.RequireLegacyWriter(bizType);
        var resolved = await ResolveLatestFlowVersionAsync(flowKey);
        return await StartPinnedAsync(resolved.Version.Id, starterId, varsJson,
            bizType != null && bizId != null ? new FlowBusinessRef(bizType, bizId) : null, null,
            instanceId: instanceId);
    }

    public async Task<Guid> SubmitWithDeferredFollowUpsAsync(string flowKey, Guid starterId, string varsJson, CancellationToken ct)
    {
        var resolved = await ResolveLatestFlowVersionAsync(flowKey, ct);
        return await StartPinnedAsync(resolved.Version.Id, starterId, varsJson, null, null, ct, deferFollowUps: true);
    }

    internal async Task<Guid> StartPinnedAsync(
        Guid flowDefVersionId, Guid starterId, string varsJson,
        FlowBusinessRef? businessRef, FlowFormRef? formRef,
        CancellationToken ct = default, Guid? instanceId = null, bool deferFollowUps = false)
    {
        ApprovalDispatcher.RequireLegacyWriter(businessRef?.BizType);
        var version = await _db.Wf_FlowDefVersions.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == flowDefVersionId && x.Status == WfDefinitionVersionStatus.Published, ct)
            ?? throw new InvalidOperationException("E-WF-046");
        var head = await _db.Wf_FlowDefs.AsNoTracking().SingleAsync(x => x.Id == version.FlowDefId, ct);
        var schema = Deserialize(version.SchemaJson);
        var first = FirstNode(schema) ?? throw new InvalidOperationException($"流程 {head.FlowKey} 无节点");

        var inst = new Wf_FlowInstance
        {
            Id = instanceId ?? Guid.NewGuid(),
            FlowDefVersionId = version.Id,
            FormDefVersionId = formRef?.FormDefVersionId,
            FormDataId = formRef?.FormDataId,
            FlowKey = head.FlowKey,
            BizType = businessRef?.BizType,
            BizId = businessRef?.BizId,
            VarsJson = string.IsNullOrWhiteSpace(varsJson) ? "{}" : varsJson,
            StarterId = starterId,
            Status = FlowInstanceStatus.Running,
            CurrentNode = first.Id,
            Creator = starterId.ToString(),
        };
        _db.Wf_FlowInstances.Add(inst);
        AddHistory(inst.Id, first.Id, starterId, "submit", null);

        var previouslyDeferred = DeferSynchronousWebApi;
        var deferUntilCommit = deferFollowUps || (_db.Database.IsNpgsql() && _db.Database.CurrentTransaction != null
            && businessRef?.BizType == "A5_Budget");
        DeferSynchronousWebApi = previouslyDeferred || deferUntilCommit
            || (_db.Database.IsNpgsql() && businessRef?.BizType is "PUR_PR" or "PUR_PO");
        try
        {
            var root = SpawnToken(inst, first, parent: null, fork: null);
            await EnterNodeAsync(inst, schema, first, root);
            await DispatchIfFinishedAsync(inst, starterId, null);
            await _db.SaveChangesAsync(ct);
            if (!deferUntilCommit)
                await FastPathSubFlowResumeAsync(ct);
        }
        finally { DeferSynchronousWebApi = previouslyDeferred; }
        return inst.Id;
    }

    /// <summary>
    /// 就地起草稿：把 Draft 实例推进进流程（spawn 根 token + 进首节点 + 读模型随推进落库）。
    /// 仅发起人可提交；非草稿态/越权 → E-WF-003。幂等性同 SubmitAsync（一次 SaveChanges）。
    /// </summary>
    public async Task StartDraftAsync(Guid instanceId, Guid actorId)
    {
        var inst = await _db.Wf_FlowInstances.FirstOrDefaultAsync(i => i.Id == instanceId)
                   ?? throw new InvalidOperationException("E-WF-003");
        if (inst.StarterId != actorId) throw new InvalidOperationException("E-WF-003");        // 越权提交
        if (inst.Status != FlowInstanceStatus.Draft) throw new InvalidOperationException("E-WF-003"); // 非草稿态
        ApprovalDispatcher.RequireLegacyWriter(inst.BizType);

        var schema = await LoadSchemaAsync(inst);
        var first = FirstNode(schema) ?? throw new InvalidOperationException($"流程 {inst.FlowKey} 无节点");

        inst.Status = FlowInstanceStatus.Running;
        inst.CurrentNode = first.Id;
        inst.Modifier = actorId.ToString();
        inst.ModifyDate = DateTime.Now;
        AddHistory(inst.Id, first.Id, actorId, "submit", null);

        var root = SpawnToken(inst, first, parent: null, fork: null);
        await EnterNodeAsync(inst, schema, first, root);
        await DispatchIfFinishedAsync(inst, actorId, null);
        await _db.SaveChangesAsync();
        await FastPathSubFlowResumeAsync();   // ★ 子流程 fast path（起即终态子实例即时收敛；无 subFlow=O(1) no-op）
    }

    /// <summary>
    /// 办理外壳（WFS P1 Task 6 并发幂等）：把单次办理委托给 <see cref="ActOnceAsync"/>，
    /// 遇乐观并发冲突（并行兄弟分支近同时办结，join 计数脏读 → <see cref="DbUpdateConcurrencyException"/>）
    /// 则重读全部追踪实体后重试，最多 3 次（attempt 0/1/2）。重试时重读 inst/token/task → 重算 join
    /// 计数，序列化"双 1/2 丢失唤醒"竞态。单线程下首次即成功返回，行为零变化。
    /// </summary>
    public async Task ActAsync(Guid taskId, Guid actorId, bool approve, string? comment = null)
    {
        for (int attempt = 0; ; attempt++)
        {
            try { await ActOnceAsync(taskId, actorId, approve, comment); break; }
            catch (DbUpdateConcurrencyException) when (attempt < 2)
            {
                // 败方重读全部追踪实体（拿到胜方已落库的 token/inst RowVersion）→ 重试重算 join 计数
                foreach (var e in _db.ChangeTracker.Entries().ToList()) await e.ReloadAsync();
            }
        }
        await FastPathSubFlowResumeAsync();   // ★ 子流程 fast path：非子终态办理时 Local 空集 O(1) no-op
    }

    /// <summary>
    /// act-as 办理：actorId（代理人 me）代 onBehalfOf（被代理人 X）办理其待办。
    /// 办理逻辑与 ActAsync 等价（推进/计票），但履历 ActualHandlerId = actorId (me)、OnBehalfOfId = onBehalfOf (X)。
    /// onBehalfOf = null 时行为同 ActAsync（既有路径零改）。控制器 AssertActiveGrant 先闸，引擎 AssertActorMayHandleAsync 复验（防御纵深）。
    /// </summary>
    public async Task ActAsAsync(Guid taskId, Guid actorId, Guid? onBehalfOf, bool approve, string? comment = null)
    {
        if (_db.Database.IsNpgsql() && _db.Database.CurrentTransaction is not null)
        {
            // The per-item Owner holds the current authority and commits the decision. Persist
            // follow-up tasks with the decision so workers can handle them after commit.
            var defer = DeferSynchronousWebApi;
            DeferSynchronousWebApi = true;
            try { await ActOnceAsync(taskId, actorId, approve, comment, onBehalfOf); }
            finally { DeferSynchronousWebApi = defer; }
            return;
        }

        for (int attempt = 0; ; attempt++)
        {
            try { await ActOnceAsync(taskId, actorId, approve, comment, onBehalfOf); break; }
            catch (DbUpdateConcurrencyException) when (attempt < 2)
            {
                foreach (var e in _db.ChangeTracker.Entries().ToList()) await e.ReloadAsync();
            }
        }
        await FastPathSubFlowResumeAsync();   // ★ 子流程 fast path（同 ActAsync）
    }

    private async Task ActOnceAsync(Guid taskId, Guid actorId, bool approve, string? comment = null,
        Guid? onBehalfOf = null)
    {
        var task = await _db.Wf_FlowTasks.FirstOrDefaultAsync(t => t.Id == taskId)
                   ?? throw new InvalidOperationException("任务不存在");
        var inst = await _db.Wf_FlowInstances.FirstOrDefaultAsync(i => i.Id == task.InstanceId);
        if (inst is null) return;
        if (!ManagedDecision) RequireLegacyRuntime(inst);
        if (task.Status != FlowTaskStatus.Pending || inst.Status != FlowInstanceStatus.Running) return;

        if (!ManagedDecision) await AssertActorMayHandleAsync(task, actorId, onBehalfOf);   // ★ 归属闸（P0 票#1）：非本人/非委派/非系统 → E-WF-029
        // Resolve the exact accepted source before touching votes, history or form snapshots.
        var schema = await LoadSchemaAsync(inst);

        task.Status = approve ? FlowTaskStatus.Approved : FlowTaskStatus.Rejected;
        task.Comment = comment;
        task.Modifier = actorId.ToString();
        task.ModifyDate = DateTime.Now;
        AddHistory(inst.Id, task.NodeId, actorId, approve ? "approve" : "reject", comment);
        var handledStep=await UpdateFormToOnHandleAsync(task, actorId, approve, comment, onBehalfOf);

        // ★ T10：办结时存一份该关卡表单快照（与送签快照同 StepSeq，形成"入→出"两条留痕）
        var doneTok = await _db.Wf_FlowTokens.FirstOrDefaultAsync(t => t.Id == task.TokenId);
        if (doneTok is not null)
        {
            var seq = handledStep ?? await _db.Wf_FlowFormTos
                .Where(f => f.InstanceId == inst.Id && f.NodeId == task.NodeId && f.TokenId == task.TokenId)
                .Select(f => (int?)f.StepSeq).MaxAsync() ?? NextStepSeq(inst.Id);
            var snapNode = FindNode(schema, task.NodeId);
            if (snapNode is not null) WriteSnapshot(inst, snapNode, doneTok, seq);
        }

        // 前加签人审完 → 激活被挂起的原审批人任务（章07 §3），使其重新可办
        if (approve && task.AddSignSource == "before" && ManagedDecision)
        {
            var parent=_personalFormRuntime
                ?await _db.Database.SqlQuery<Guid>($"SELECT parent_task_id AS \"Value\" FROM cp6_personal_form_v2.add_sign_links WHERE task_id={task.Id}").SingleAsync()
                :await _db.Database.SqlQuery<Guid>($"SELECT parent_task_id AS \"Value\" FROM cp6_native_tasks_v2.app_add_sign_links WHERE task_id={task.Id}").SingleAsync();
            var original=await _db.Wf_FlowTasks.SingleAsync(t=>t.Id==parent);
            original.Status=FlowTaskStatus.Pending;inst.ModifyDate=DateTime.Now;
            return; // A before-sign vote cannot complete an `any` node before its parent has acted.
        }
        if (approve && task.AddSignSource == "before")
            await ReactivateSuspendedAsync(inst.Id, task.NodeId);

        // 会签判定：取本 token 本节点在途/已决任务（排除作废，避免退回重入旧轮任务串台；含刚改的，identity-map 反映未存修改）
        var nodeTasks = await _db.Wf_FlowTasks
            .Where(t => t.InstanceId == inst.Id && t.NodeId == task.NodeId
                        && t.TokenId == task.TokenId
                        && t.StageIndex == task.StageIndex && t.StageRound == task.StageRound
                        && t.Status != FlowTaskStatus.Cancelled)
            .ToListAsync();
        int approved = nodeTasks.Count(t => t.Status == FlowTaskStatus.Approved);
        int rejected = nodeTasks.Count(t => t.Status == FlowTaskStatus.Rejected);
        var (decided, passed) = EvaluateNodeCounts(approved, rejected, nodeTasks.Count, task.Countersign);

        // ★ Task6/Fix4：写触达 inst 行 → UPDATE 带 WHERE RowVersion=@orig。置于 decided 判定之前，
        // 使"停泊（!decided 早退）"与"推进/驳回"两条 mutating 路径都参与 RowVersion 乐观并发，序列化
        // 并行会签的非终票（杜绝"双双读到对方仍 Pending → 双双停泊 → 丢失唤醒"令实例永卡 Running）。
        // 幂等 = 仅刷时间戳，单线程行为零变化；败方抛 DbUpdateConcurrencyException → ActAsync 重试重算。
        inst.ModifyDate = DateTime.Now;

        if (!decided)
        {
            if (!ManagedDecision) await _db.SaveChangesAsync();   // Native TxD saves the whole operation.
            return;
        }

        CancelPendingTasks(nodeTasks);   // 节点已决，作废本节点其余在途
        if (passed)
        {
            var tok = await _db.Wf_FlowTokens.FirstOrDefaultAsync(t => t.Id == task.TokenId);
            var plan = (tok is null || string.IsNullOrEmpty(tok.StagePlanJson))
                ? null
                : JsonSerializer.Deserialize<List<RuntimeApprovalStage>>(tok.StagePlanJson, JsonOpts);

            if (plan is null)
            {
                // 单档:与今天逐字等价(无 stage 过滤 + 直接 AdvanceToken)
                SkipPendingFormTos(inst.Id, task.NodeId, task.TokenId);
                if (tok is not null) await AdvanceToken(inst, schema, tok);
            }
            else
            {
                SkipPendingFormTos(inst.Id, task.NodeId, task.TokenId, task.StageIndex, task.StageRound);
                int k1 = task.StageIndex + 1;
                if (k1 < plan.Count)
                {
                    var node = FindNode(schema, task.NodeId)!;
                    await EnterStageAsync(inst, schema, node, tok!, plan, k1);   // 同节点同 token 建下档
                }
                else
                {
                    await AdvanceToken(inst, schema, tok!);                       // 末档过 → 去下一节点
                }
            }
        }
        else
        {
            // hardening B-T2 驳回分流（spec §4.1）：token 有 fork 血缘且本层 split 配 prune → 剪枝；否则既有连坐一行不改。
            // Reuse the exact source resolved before the decision mutation.
            var rejTok = await _db.Wf_FlowTokens.FirstOrDefaultAsync(t => t.Id == task.TokenId);
            var pruned = false;
            if (rejTok is not null && rejTok.ForkId is not null)
            {
                pruned = await TryPruneBranchAsync(inst, schema, rejTok, actorId, comment);
            }
            if (!pruned)
            {
                inst.Status = FlowInstanceStatus.Rejected;
                if (ManagedDecision)
                    foreach (var active in SnapshotTokens(inst.Id)) CancelPendingTasksOfToken(inst.Id, active.Id);
                CancelAllActiveTokens(inst.Id);   // ★ 驳回 = terminate，兄弟分支连坐
                VoidPendingFormTos(inst.Id);      // ★ T9：驳回连坐，全 Pending 传签履历行 → 作废
            }
        }
        if (!ManagedDecision)
        {
            var origin = approve ? ApprovalCompletionOrigin.TaskApproval : ApprovalCompletionOrigin.None;
            await DispatchIfFinishedAsync(inst, actorId, comment, origin);
            await _db.SaveChangesAsync();
        }
    }

    /// <summary>
    /// 若实例已达终态（通过/驳回），调终态分发器反向回调业务。<b>必须在最终 SaveChangesAsync 之前调用</b>：
    /// 回调与本引擎共享 scoped DbContext，回调若抛异常则流程终态与业务变更一并不落库（原子，OA2-D5）。
    /// </summary>
    private async Task DispatchIfFinishedAsync(Wf_FlowInstance inst, Guid decidedBy, string? reason,
        ApprovalCompletionOrigin origin = ApprovalCompletionOrigin.None)
    {
        RequireLegacyRuntime(inst);
        // ★ 子流程第一段（spec D5）：子终态窗口内只原子入队唤醒凭据（Withdrawn 走 TaskCenterService.WithdrawAsync 的对称钩子）
        if (inst.Status is FlowInstanceStatus.Approved or FlowInstanceStatus.Rejected)
            SubFlowResume.EnqueueIfChild(_db, inst);

        if (inst.Status == FlowInstanceStatus.Approved)
        {
            if (!string.Equals(inst.BizType, "SFS", StringComparison.OrdinalIgnoreCase))
                await _dispatcher.OnInstanceFinishedAsync(inst, approved: true, decidedBy, reason: null, origin);
            await _notifier.FlowApprovedAsync(inst.StarterId, inst.Id, inst.FlowKey);   // ★ D-1 N-T5
        }
        else if (inst.Status == FlowInstanceStatus.Rejected)
        {
            if (!string.Equals(inst.BizType, "SFS", StringComparison.OrdinalIgnoreCase))
                await _dispatcher.OnInstanceFinishedAsync(inst, approved: false, decidedBy, reason, origin);
            await _notifier.FlowRejectedAsync(inst.StarterId, inst.Id, inst.FlowKey, reason);   // ★ D-1 N-T5
        }
    }

    /// <summary>会签三规则（纯函数）。返回 (是否已决, 是否通过)。</summary>
    public static (bool decided, bool passed) EvaluateNodeCounts(int approved, int rejected, int total, string? countersign)
    {
        switch ((countersign ?? "all").Trim().ToLowerInvariant())
        {
            case "any":   // 或签：任一同意即过；全驳才否
                if (approved > 0) return (true, true);
                if (rejected >= total) return (true, false);
                return (false, false);
            case "veto":  // 一票否决：任一反对即死；全同意才过
            case "all":   // 会签：全同意才过；任一驳回即否
            default:
                if (rejected > 0) return (true, false);
                if (approved >= total) return (true, true);
                return (false, false);
        }
    }

    // ── 进入节点：按 node.Type 多态分发到 INodeHandler（token 为操作主语）。兼容保留 CurrentNode 代表节点 ──
    internal async Task EnterNodeAsync(Wf_FlowInstance inst, FlowSchema schema, FlowNode node, Wf_FlowToken token)
    {
        inst.CurrentNode = node.Id;   // 兼容：保留代表节点
        var type = (node.Type ?? "approval").Trim().ToLowerInvariant();
        if (ManagedRuntime)
        {
            if (++_approvalTransitions > 1000) throw new CP6.Core.Services.Sys.ScopeAuthorizationExceptionV1(_personalFormRuntime ? "FORM_TRANSITION_LIMIT" : "APP_START_TRANSITION_LIMIT", 422);
            if (type == "servicetask")
            {
                // APP 只允许精确 pin 的异步派发。当前授权、外呼和本地应用由原 Job 独立核验。
                if (_personalFormRuntime)
                    throw new CP6.Core.Services.Sys.ScopeAuthorizationExceptionV1("FORM_SERVICE_OWNER_REQUIRED", 422);
                if (node.ServiceKind != ServiceKind.WebApi || node.ServiceConnectorPin == null)
                {
                    Suspend(inst, node, "APP_NODE_OWNER_REQUIRED");
                    return;
                }
            }
            if (type == "end")
            {
                ConsumeToken(token);
                AddHistory(inst.Id, node.Id, Guid.Empty, "end", ManagedDecision
                    ? "Reached end during recorded human decision" : "Reached end without an approval decision");
                FinishIfDrained(inst); return;
            }
        }
        if (!_handlers.TryGetValue(type, out var handler))
            throw new InvalidOperationException($"未知节点类型：{node.Type}（节点 {node.Id}）");
        await handler.OnEnterAsync(new NodeContext { Inst = inst, Schema = schema, Node = node, Token = token, Engine = this });
    }

    /// <summary>节点到期时间（章07 §4）：配齐 TimeoutHours + TimeoutAction 才限时，否则不限时。</summary>
    internal static DateTime? NodeDueAt(FlowNode node)
        => node.TimeoutHours is int h && h > 0 && !string.IsNullOrWhiteSpace(node.TimeoutAction)
            ? DateTime.Now.AddHours(h)
            : null;

    /// <summary>委派替换（章07 §5）：原审批人处有效委派期 → 返回 (代理人, 被代理人)；否则 (原人, null)。</summary>
    internal async Task<(Guid assignee, Guid? delegatedFrom)> ResolveActualAssigneeAsync(Guid approverId)
    {
        // Native approval preserves the person entrusted with the duty. A current act-as grant
        // authorizes a later human action; it never replaces the original task principal.
        if (ManagedRuntime) return (approverId, null);
        var now = DateTime.Now;
        var d = await _db.Wf_FlowDelegates
            .Where(x => x.GrantorId == approverId && x.Enable && x.ValidFrom <= now && x.ValidTo >= now)
            .OrderByDescending(x => x.CreateDate)
            .FirstOrDefaultAsync();
        return d is null ? (approverId, null) : (d.DelegateId, approverId);
    }

    // ── NextNodeAsync 已退役：token 排他流转改由 AdvanceToken（FlowEngine.Tokens.cs）承担，等价旧兜底结束 ──

    internal void Suspend(Wf_FlowInstance inst, FlowNode node, string reason)
    {
        inst.Status = FlowInstanceStatus.Suspended;
        AddHistory(inst.Id, node.Id, ManagedRuntime ? Guid.Empty : inst.StarterId, "suspend", reason);
    }

    /// <summary>
    /// 异步服务任务成功恢复（spec §4.4，<b>幂等 P0-2</b>）：重载 inst/schema/token；
    /// 幂等闸 = token 已消费/取消（非 Active）<b>或</b> 已离开服务节点（NodeId != nodeId）→ 直接 no-op
    /// （防 worker 崩溃重投 / 重试导致二次推进）。否则合并 outputVars（经 <see cref="ServiceVarsHelper.MergeOutputVars"/>，
    /// 保留前缀 wf./sys./_internal. 被拦截，记 serviceVars 履历）→ <see cref="AdvanceToken"/> 沿成功边推进
    /// → 终态分发 → SaveChanges。整体包乐观并发重试×3（仿 <see cref="ActAsync"/>）。
    /// </summary>
    internal async Task ResumeServiceTokenAsync(Guid instanceId, Guid tokenId, string nodeId,
        Dictionary<string, object?>? outputVars)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                var inst = await _db.Wf_FlowInstances.FirstOrDefaultAsync(i => i.Id == instanceId);
                if (inst is null) return;
                var token = await _db.Wf_FlowTokens.FirstOrDefaultAsync(t => t.Id == tokenId);
                // ★ P0-2 幂等闸：已恢复（消费/取消）或已离开该服务节点 → 不二次推进
                if (token is null || token.Status != FlowTokenStatus.Active || token.NodeId != nodeId) return;

                var schema = await LoadSchemaAsync(inst);

                await StageServiceSuccess(inst, token, schema, outputVars);
                await DispatchIfFinishedAsync(inst, inst.StarterId, null, ApprovalCompletionOrigin.Continuation);
                await _db.SaveChangesAsync();
                await FastPathSubFlowResumeAsync();   // ★ 子流程 fast path（服务任务恢复触达子终态时收敛；内部吞并发冲突不触外层重试）
                return;
            }
            catch (DbUpdateConcurrencyException) when (attempt < 2
                && (!_db.Database.IsNpgsql() || _db.Database.CurrentTransaction is null))
            {
                foreach (var e in _db.ChangeTracker.Entries().ToList()) await e.ReloadAsync();
            }
        }
    }

    private async Task StageServiceSuccess(Wf_FlowInstance instance, Wf_FlowToken token, FlowSchema schema,
        Dictionary<string, object?>? output)
    {
        if (output is { Count: > 0 })
        {
            var result = ServiceVarsHelper.MergeOutputVars(instance.VarsJson, output);
            instance.VarsJson = result.VarsJson;
            AddHistory(instance.Id, token.NodeId, ManagedRuntime ? Guid.Empty : instance.StarterId, "serviceVars",
                $"merged: [{string.Join(",", result.MergedKeys)}]; skipped: [{string.Join(",", result.SkippedKeys)}]");
        }
        await AdvanceToken(instance, schema, token);
    }

    /// <summary>
    /// 异步服务任务失败耗尽路由（spec §4.3，<b>幂等</b>）：重载 inst/schema/token；幂等闸同
    /// <see cref="ResumeServiceTokenAsync"/>（token 已离开 → no-op）。先把标准错误变量 <c>wf.serviceError</c>
    /// <b>直写</b>进 inst.VarsJson（保留命名空间，<b>不</b>经 MergeOutputVars 的 wf.* 拦截）；
    /// 节点有 IsError 出边 → <see cref="AdvanceAlongErrorEdge"/>，否则 <see cref="Suspend"/>。整体重试×3。
    /// </summary>
    internal async Task FailServiceTokenAsync(Guid instanceId, Guid tokenId, string nodeId, string? reason)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                var inst = await _db.Wf_FlowInstances.FirstOrDefaultAsync(i => i.Id == instanceId);
                if (inst is null) return;
                var token = await _db.Wf_FlowTokens.FirstOrDefaultAsync(t => t.Id == tokenId);
                if (token is null || token.Status != FlowTokenStatus.Active || token.NodeId != nodeId) return;

                var schema = await LoadSchemaAsync(inst);
                var node = FindNode(schema, nodeId);
                if (node is null) return;

                // ★ P1-4：标准错误变量直写 wf.serviceError（受控保留路径，不走 MergeOutputVars 的 wf.* 拦截）
                inst.VarsJson = WriteServiceError(inst.VarsJson, nodeId, reason);

                if (schema.Edges.Any(e => e.From == nodeId && e.IsError == true))
                    await AdvanceAlongErrorEdge(inst, schema, token);   // 走错误边
                else
                    Suspend(inst, node, "服务任务失败:" + reason);

                await DispatchIfFinishedAsync(inst, inst.StarterId, reason, ApprovalCompletionOrigin.Continuation);
                await _db.SaveChangesAsync();
                await FastPathSubFlowResumeAsync();   // ★ 子流程 fast path（服务任务失败路由触达子终态时收敛；同上）
                return;
            }
            catch (DbUpdateConcurrencyException) when (attempt < 2
                && (!_db.Database.IsNpgsql() || _db.Database.CurrentTransaction is null))
            {
                foreach (var e in _db.ChangeTracker.Entries().ToList()) await e.ReloadAsync();
            }
        }
    }

    /// <summary>把标准错误变量 <c>wf.serviceError{nodeId,message,failedAtUtc}</c> 直接写进 VarsJson（spec §4.3/P1-4）。
    /// 直写保留 <c>wf.</c> 命名空间（区别于 OutputVars 合并的 wf.* 拦截）。jobId/kind 在此层未知 → 省略。</summary>
    private static string WriteServiceError(string? varsJson, string nodeId, string? reason)
    {
        JsonObject root;
        if (!string.IsNullOrWhiteSpace(varsJson))
        {
            try   { root = JsonNode.Parse(varsJson)?.AsObject() ?? new JsonObject(); }
            catch { root = new JsonObject(); }
        }
        else root = new JsonObject();

        var wf = root["wf"] as JsonObject;
        if (wf is null) { wf = new JsonObject(); root["wf"] = wf; }
        wf["serviceError"] = new JsonObject
        {
            ["nodeId"]      = nodeId,
            ["message"]     = reason,
            ["failedAtUtc"] = DateTime.UtcNow.ToString("O"),
        };
        return root.ToJsonString();
    }

    internal sealed record ConnectorFailureRoute(string State, string? Edge);

    // 调用方已持原实例和 token 锁。本方法只暂存准确错误边或原节点挂起。
    internal async Task<ConnectorFailureRoute> StageConnectorFailureAsync(Wf_FlowInstance instance, Wf_FlowToken token,
        FlowSchema schema, string reason)
    {
        var node = FindNode(schema, token.NodeId);
        var edges = schema.Edges.Where(edge => edge.From == token.NodeId && edge.IsError == true).Take(2).ToArray();
        if (node == null || edges.Length > 1 || edges.Any(edge => FindNode(schema, edge.To) == null))
            return new("INTEGRITY_HOLD", null);

        instance.VarsJson = WriteServiceError(instance.VarsJson, token.NodeId, reason);
        if (edges.Length == 0)
        {
            Suspend(instance, node, "连接器终态失败");
            return new("APPLIED_SUSPENDED", null);
        }

        var edge = edges[0];
        AddHistory(instance.Id, node.Id, Guid.Empty, "connectorFailureRoute", reason);
        await AdvanceAlongErrorEdge(instance, schema, token);
        return new("APPLIED_ERROR_EDGE", edge.Id ?? edge.To);
    }

    private static void CancelPendingTasks(IEnumerable<Wf_FlowTask> tasks)
    {
        foreach (var t in tasks)
            if (t.Status is FlowTaskStatus.Pending or FlowTaskStatus.Suspended) t.Status = FlowTaskStatus.Cancelled;
    }

    /// <summary>激活节点下被挂起的任务（前加签人审完后，原审批人任务 Suspended→Pending）。</summary>
    private async Task ReactivateSuspendedAsync(Guid instanceId, string nodeId)
    {
        var suspended = await _db.Wf_FlowTasks
            .Where(t => t.InstanceId == instanceId && t.NodeId == nodeId && t.Status == FlowTaskStatus.Suspended)
            .ToListAsync();
        foreach (var t in suspended) t.Status = FlowTaskStatus.Pending;
    }

    internal void AddHistory(Guid instanceId, string nodeId, Guid actorId, string action, string? comment)
        => _db.Wf_FlowHistories.Add(new Wf_FlowHistory
        {
            Id = Guid.NewGuid(),
            InstanceId = instanceId,
            NodeId = nodeId,
            ActorId = actorId,
            Action = action,
            Comment = comment,
        });

    internal async Task<FlowSchema> LoadSchemaAsync(Wf_FlowInstance instance, CancellationToken ct = default)
    {
        if (ManagedRuntime && instance.Creator is ApprovalRuntimeV2 or PersonalFormRuntimeV2)
            return Deserialize((await ApprovalPublication(instance.FlowDefVersionId!.Value, ct)).Fields["SchemaJson"]!);
        return await LoadLegacySchemaAsync(_db, instance, ct);
    }

    internal static async Task<FlowSchema> LoadOriginalDispatchSchemaAsync(
        CP6Context db, Guid environment, Wf_FlowInstance instance, CancellationToken ct)
    {
        if (instance.Creator is not (ApprovalRuntimeV2 or PersonalFormRuntimeV2))
            return await LoadLegacySchemaAsync(db, instance, ct);
        var publication = await ReadRuntimePublication(db, environment, instance.FlowDefVersionId!.Value, ct);
        return Deserialize(publication.Fields["SchemaJson"]!);
    }

    internal static async Task<FlowSchema> LoadLegacySchemaAsync(CP6Context db, Wf_FlowInstance instance, CancellationToken ct)
    {
        RequireLegacyRuntime(instance);
        if (instance.FlowDefVersionId is not Guid versionId)
        {
            // A current head cannot establish what this historical instance actually executed.
            throw new InvalidOperationException("UNVERIFIED_LEGACY");
        }
        var version = await db.Wf_FlowDefVersions.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == versionId && x.Status == WfDefinitionVersionStatus.Published, ct)
            ?? throw new InvalidOperationException("E-WF-046");
        return Deserialize(version.SchemaJson);
    }

    internal async Task ActOnceWithoutRetryAsync(
        Guid taskId, Guid actorId, Guid? onBehalfOf, bool approve, string? comment)
    {
        await ActOnceAsync(taskId, actorId, approve, comment, onBehalfOf);
        await FastPathSubFlowResumeAsync();
    }

    private async Task<FlowVersionResolution> ResolveLatestFlowVersionAsync(string flowKey, CancellationToken ct = default)
    {
        var head = await _db.Wf_FlowDefs.SingleOrDefaultAsync(x => x.FlowKey == flowKey && x.Enable, ct)
                   ?? throw new InvalidOperationException("E-WF-029");
        var version = await _db.Wf_FlowDefVersions
            .Where(x => x.FlowDefId == head.Id && x.Status == WfDefinitionVersionStatus.Published)
            .OrderByDescending(x => x.Version).FirstOrDefaultAsync(ct);
        if (version == null)
        {
            throw new InvalidOperationException("UNVERIFIED_LEGACY");
        }
        return new(head, version);
    }

    internal async Task<Guid> ResolvePinnedSubFlowVersionAsync(
        Wf_FlowInstance parent, string nodeId, string legacySubFlowKey, CancellationToken ct = default)
    {
        if (ManagedRuntime)
        {
            var publication = await ApprovalPublication(parent.FlowDefVersionId!.Value, ct);
            return Guid.Parse(publication.DependencyRefs.Single(x => x.Kind == "FLOW" && x.Location == nodeId).Version!);
        }
        RequireLegacyRuntime(parent);
        if (parent.FlowDefVersionId is Guid parentVersionId)
        {
            var dependency = await _db.Wf_FlowDefVersionDependencies.AsNoTracking()
                .SingleOrDefaultAsync(x => x.FlowDefVersionId == parentVersionId &&
                                           x.NodeId == nodeId && x.DependencyType == "SubFlow", ct);
            if (dependency != null) return dependency.TargetFlowDefVersionId;
        }
        throw new InvalidOperationException("UNVERIFIED_LEGACY");
    }

    private static FlowSchema Deserialize(string json)
        => JsonSerializer.Deserialize<FlowSchema>(json, JsonOpts) ?? new FlowSchema();

    private static FlowNode? FirstNode(FlowSchema s)
        => !string.IsNullOrEmpty(s.Start) ? FindNode(s, s.Start) : s.Nodes.FirstOrDefault();

    internal static FlowNode? FindNode(FlowSchema s, string id) => s.Nodes.FirstOrDefault(n => n.Id == id);

    internal static bool IsType(FlowNode n, string type) => string.Equals(n.Type, type, StringComparison.OrdinalIgnoreCase);

    internal static ApproverRule? BuildRule(FlowNode n)
    {
        if (string.IsNullOrWhiteSpace(n.ApproverStrategy)) return null;
        if (!Enum.TryParse<ApproverStrategy>(n.ApproverStrategy, ignoreCase: true, out var strat)) return null;
        return new ApproverRule(strat, n.ApproverLevels, n.ApproverRoleId, n.ApproverUserId)
        {
            FieldName = n.ApproverFieldName,
            MapKey    = n.ApproverMapKey,
            When      = n.ApproverWhen,
            Filter    = n.ApproverFilter,
            Members   = n.ApproverMembers?.Select(MapSpec).ToList(),
        };
    }

    /// <summary>设计期叶 spec → 运行期叶 ApproverRule(无 Members)。</summary>
    internal static ApproverRule MapSpec(ApproverSpec s)
    {
        Enum.TryParse<ApproverStrategy>(s.Strategy, ignoreCase: true, out var strat);
        return new ApproverRule(strat, s.ApproverLevels, s.ApproverRoleId, s.ApproverUserId)
        {
            FieldName = s.FieldName, MapKey = s.MapKey, When = s.When, Filter = s.Filter,
        };
    }
}
