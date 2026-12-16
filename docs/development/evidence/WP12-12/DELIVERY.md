# WP12-12 既有审批 Owner 路由与单写切换

基线 `origin/main@e30d7c6c55b45e0a452f85bcc816609b8601ea4a`。DEV-2，CP6-EXEC。WP12-07（W185/W252）、WP12-08（W290/W306）、WP12-19（BUG-751/W301）交付的是协议与限定采用，不等于所有业务 Owner 完成。直接前置及 WP02-13b 均为 DONE；WP08-04b、WP09-04 与本卡资源交集为空。

## 实现前不变量

- 唯一登记为 `cp6_approval_binding_v2.registrations` 的租户、环境、业务类型和主体种类。只对准确的 ITER 身份提供切换。旧同步启动、办理及回调不能写 ITER；其他 Owner 不因存在登记而成为已切换。
- 以绑定既有不可变 `commands` 记录停写、核对水位、启用与暂停，复用同一 Actor 原键与授权根。不另建路由、原键或授权表。先有已提交的停写证据才能激活；旧写者、未核积压、错 pin 或版本竞争均不能双写。
- 既有持久意图只沿原提交、版本、决定、原件摘要和回执链恢复；来源不明的历史只隔离，不能推导批准、补造回执或回切同步写入。暂停保留既成事实及队列，阻止新送审和新派发。
- 当前读权先于披露和冲突；写操作在同一事务内核对配置权、可见范围、字段和最终 fence。原键同体返回原结果，异体冲突，提交未知只按原键恢复；40001 整笔重试。
- 诊断不把审批通过、引擎终态、运输接收和业务应用合并为一个结果。保留 `oa.app/2.0` 与 WFC 原封闭合同；真实发布和真实数据切换不在本卡。

## 路由边界

按 `task-plans/WP12.md#wp12-12` 和 `task-definitions.json` 的三项 scope、两项输出、两正两反验收交付。原 AC 中入口 APP-009、迁移 APP-046/047、ITER 的 APP-039/040 和持久交付、恢复为本卡核对重点。入口与线路的区分如下；表是现有实现的索引，不是可写的第二份登记。所有新入口沿用受信的 TenantId + EnvironmentId，绑定唯一键再加 BizType、SubjectKind。配置页核实修订和时间线，存量以各自的 Submission 选择原件为准，不拿当前发布替换。

| BizType / SubjectKind | 原写入者、当前 pin 和处置 |
|---|---|
| PLM_ITER_REVIEW / PLM_ITER_REVIEW | Main.Plm.EngineeringIteration.v1，ITER-OA-SNAPSHOT/1，CP6.Services，固定 /internal/plm/iteration-review-results/v1。复用已有持久链；旧服务、引擎、草稿、办理、正反回调均不得写。唯一准许切换的主体。 |
| FinJournalPost / GL_JOURNAL_POST、GL_REVERSAL_POST | 原生凭证、红冲按各自 SubjectKind 的原绑定；旧凭证的 JournalApprovalCallback 仍限旧链。不可借同 BizType 宣告迁移。 |
| WMS_TOOL_DISCARD / TOOL_DISPOSITION_REQUEST、WMS_LOCATION_RULE_REVIEW / LOCATION_RULE_PROPOSAL | 原固定业务登记、原版本、原回执；本卡不切换。 |
| PLM_DOCUMENT_REVIEW / DOCUMENT_REVISION、PLM_REQUIREMENT_SET_REVIEW / REQUIREMENT_SET_REVISION | 保持原持久登记和各自 pin；本卡不切换。 |
| A5_Budget、PUR_PR、PUR_PO、WMS_FEATURE_FLAG_CHANGE | 旧链只有 BizType，无可凭空补出的 SubjectKind，依次由 BudgetApprovalCallback、PrApprovalCallback、PoApprovalCallback、WmsFeatureFlagApprovalCallback 处理，保留原实例 FlowDefVersionId。 |
| 工程偏离、偏离申领及未识别业务 | 保留 Dispatcher 原禁写或原无回调异常。没有经核对的持久适配则不能打开切换；普通表单不派发业务回调。 |

### 操作与回退

1. 以现有 `oa-flow-admin` 的绑定读权读取 `GET /api/oa/app/v2/bindings/{id}/owner-route`，核对绑定版本、队列、旧实例、水位和 `etag`。非 ITER 仅 UNMIGRATED，未接入的队列不能读作零。ORIGINAL 表示 WP05 已交付的持久路由尚无切换批次，绝非同步回调回退口。配置绑定不会执行切换。
2. 在证明旧执行版本已下线、旧入口已封、旧绑定已停后，配置者携单个强 If-Match POST 同路径，封闭正文仅 commandId（小写 D）、action、reason。PREPARE 落停写记录，服务端生成批次。不能在未提交事务或保存点里用新证据提前放行。当前序号是原生根串行的后继，不是时间戳。旧实例只有可追溯来源，不冒充有应用关联；未决、未知状态或旧绑定仍在，禁止激活。
3. 再读核对同一批次，使用新键 ACTIVATE。须有已提交 PREPARED、准确登记、无旧写者、存量水位不变。变化时重新核对并 PREPARE，不得覆盖旧收据。新提交仍按原绑定区间解析，旧提交始终用原版本；终态、送达与应用不相互推导。
4. 回退只用 PAUSE，阻止新送审和后续领取，保留已准入工作、原确认和只读补链。查询后、发送前复核身份、权限和领取批次，复核未通过不发 POST。复核事务结束后不跨 HTTP 持锁，不能撤销在途请求：若此时暂停、OA 尚未受理，ITER 送审 POST 的 409 `ITERATION_REVIEW_ROUTE_PAUSED` 保留 `OUTCOME_UNKNOWN` 和原错误码；真实同键异体仍是 `CONFLICT`。重新 PREPARE、核对、ACTIVATE 后，到期领取原命令，先查原键，仅在 404 且复核通过时重送原字节，不恢复同步写入。此处在途暂停的处理由 R1 补齐，首轮只验证了发送前停发。
5. 失联时先 GET 同路径下 `commands/{commandId}`，或按原键、原标签和原正文重试。原键域为绑定已有租户、环境、操作者、命令；跨操作或异体 409，确定 40001 最多三次整笔重试，提交结果未知 504。404 不表示可换键。现有绑定命令读口不将切换结果强转成绑定写回执。

旧进程下线的运维核验不能由本机 PostgreSQL 证明；本卡证明的是候选版本旧写入路径封闭和隔离库内切换，不代表在运行的历史二进制已被替换。真实库切换、部署、发包、Actions 均未执行。

### 文件与权限

- `ApprovalOwnerRouteCutoverService.cs` 与 `ApprovalBindingOwnerV2.cs`：复用 registrations、heads、commands、原生认证根、当前菜单/动作/字段/Scope 与最终复核；查原键前必须先读得到绑定。无新表、授权、触发器、迁移或目录生成物。
- `ApprovalBindingController.cs`：只增加独立资源路径，保留旧方法返回合同。新增 POST 在 `OawfPermissionAttributeTests.cs` 以动词和路由模板登记，不增加方法名豁免。
- `ApprovalDispatcher.cs`、`ApprovalService.cs`、`FlowEngine.cs`、`FlowEngine.ApprovalStartV2.cs`：只封锁准确 ITER 业务键；已有 `TaskDecisionService.cs` 经过同一 RequireLegacyRuntime，无须改 DI、Program.cs 或复制判断。
- `IterationReviewOwnerV1.cs` 和 `ApprovalIntakeOwnerV2.cs`：只在新意图及最终门核路由，保留原结果恢复。`ToolApprovalDeliveryV1.cs`、`ApprovalDecisionDeliveryV2.cs` 为实际共用 worker，新增检查仅对 ITER；`IterationWithdrawalDeliveryV1.cs`、`IterationApplicationDeliveryV1.cs` 覆盖另两个发送口。未改变运输正文、原枚举、签名输入、租约或回执语义。
- `ApprovalBusinessProfileV2.cs`、`IterationReviewMappingV1.cs`：送审和投影取与业务回执、链页同一应用单元常量，不更改线值。其他 Owner 仍走原分支。
- `approvalBinding.ts`、`ApprovalBindingPanelV2.vue`、同名 spec：只读诊断，不提供切换按钮。`oa-iteration-browser.mjs` 复用本地实际登录夹具，新增模式要求显式固定端口，原模式不变。`ApprovalOwnerRouteCutoverTests.cs` 和 `ApprovalOwnerRouteCompatibilityTests.cs` 使用独立 PostgreSQL 数据与真实宿主。

### 前端匹配盘点

| 入口 | 目标与当前性 | 缺字段处理 |
|---|---|---|
| 读取绑定 → 路由诊断（成功和失败） | 当前请求、身份、组件代次；绑定、修订、时间线按 UUID 值，Owner、BizType、SubjectKind 逐项精确；状态和路径使用封闭映射 | 两侧均用 Object.hasOwn，缺失、空串、无效 UUID、无效计数或错误水位均不展示，零序号才允许批次为 null |
| 重新加载、翻页、历史、时间线、编辑或新增、身份切换、离页 | 清空旧诊断或终止其请求；进行中禁止并发切换，卸载和身份变更使迟到响应失效 | 未匹配不恢复旧内容；读权失效清理可见资料 |
| 原绑定保存、停用、查询原命令、重试 | 原流程无新增写草稿、提交键或持久缓存；保存绑定绝不隐式发起审批或切换路由 | 本卡未改变既有写回执协议，不把诊断结果当保存成功 |

## 剩余出口

| task-definitions 直接反向边 | 移交内容与未验范围 |
|---|---|
| WP14-07 | 工程许可、OA 决定、SPACE 的准确跨仓采用和逐 Owner 效果；本卡仅 Main 的 ITER，不以模拟外传替代跨域验收。 |
| WP14-08 | 跨域撤权、未知、迟到与原件恢复专项；移交批次、原键与队列核对方法。 |
| WP14-09 | 独占副本上的 PG 前滚、旧二进制停用和应用兼容回退演练；未迁移真实库。 |

其他业务 Owner 需分别提供适配与回执，不因此阻塞首个消费者；没有可核实未完成责任卡的缺口，建议新补充卡。不得把未验项回挂给已 DONE 的前置。

## 原 AC 对照

`docs/development/assessments/20261011/catalogs/engineering-oa.json` 的 targets/16，按主册原序。定向指实际运行的本卡适用断言，关联为只覆盖相邻行为；以验证清单及其 TRX 实跑为准。非本卡业务专属、历史数据或跨域组合未复演即 NOT_RUN，不据此宣告整个 OA-APP-01 关闭。表中用例前缀可在对应测试清单检索。

| 原编号 | 原场景 | 本卡覆盖和边界 |
|---|---|---|
| APP-001 | 同Scope同Binding Head ETag并发发布两个timeline后继 | 关联 Binding_independent_connections；未测两个同时发布的 HTTP 201/412。 |
| APP-002 | Published F12已被S7固定；发布F13或停用绑定 | 定向 App_start_later_publication：停用后仍从原版本启动。 |
| APP-003 | EXCLUSIVE两规则同时true | 定向 App_intake_rule_errors：互斥冲突拒绝。 |
| APP-004 | 旧ORDERED_FIRST_MATCH两规则true | 定向 App_intake_rule_errors：旧有序规则按原顺序。 |
| APP-005 | 恶意//host/{bizId}或未知占位DetailRoute | 定向 Binding_closed_input：拒绝外链和错误占位符。 |
| APP-006 | 缺绑定/无角色 | 关联 App_start_missing_role、Binding_closed_input；缺绑定的全流程未复演。 |
| APP-007 | 业务对象未保存无Id，打开Panel | 未运行：非本次绑定管理页。 |
| APP-008 | 已保存有业务read无OA实例 | 未运行：业务侧 Panel 不在本次改动。 |
| APP-009 | 直接调用旧POST /api/wf/approval/submit | 定向 Wp1212_legacy_closed：原 POST 为 410，无新增实例。 |
| APP-010 | 同意图两个不同HTTP CommandId并发 | 关联 App_intake_two_connections；并发为真实双连接，不是双 HTTP。 |
| APP-011 | 同CommandId或SubmissionId异hash | 定向 App_intake_three_comparison_levels、Wp1212_actual_http 的原键异体冲突。 |
| APP-012 | Owner冻结后业务版本在锁前变更 | 关联 IterationReview_complete_set_CAS；未注入完全相同的锁前时点。 |
| APP-013 | 实例创建commit后进程崩溃、S回填未完成 | 关联 App_start_two_native_connections、App_start_failure；本地共享事务无独立 S 回填。 |
| APP-014 | 提交响应丢失后重试原key | 定向 App_intake_lost_commit_ack，原键保留原 pin。 |
| APP-015 | Tx D写决定后commit前抛错 | 定向 App_decision_policy_missing，故障后原任务不变。 |
| APP-016 | Tx D成功，Owner停机 | 定向 Wp1212_actual_http，停送后从原决定恢复。 |
| APP-017 | 代理U3代表U2合法批准 | 定向 App_decision_delegated_vote。 |
| APP-018 | 决定前grant撤销或当前命令权限撤销 | 定向 App_decision_delegated_vote、IterationReview_final_reviewer、Wp1212_final_configure。 |
| APP-019 | 提案人多角色/以代理身份办理自身提案 | Wp0520_submitter 通过；Wp0520_fb01 的提案人代理拒绝断言已执行，但后续独立会签失败，整例不记通过。 |
| APP-020 | 系统恢复缺人工职责票 | 定向 App_decision_policy_missing；系统不补造职责。 |
| APP-021 | 会签多票满足策略，system仅最终推进 | 关联 App_decision_serial_and_parallel；不宣告所有系统策略覆盖。 |
| APP-022 | Inbox commit后ACK丢失 | 定向 Decision_delivery_real_receiver_lost_ack。 |
| APP-023 | 同EventId相同hash重复10次 | 定向 Wp1212_actual_http：同原件十次、一次应用。 |
| APP-024 | 同EventId异digest或DecidedAt | 定向 Wp0520_gap_wire_bytes 原始字节冲突；时间字段单独篡改未测。 |
| APP-025 | 同实例修订不同DecisionId/不同内容 | 关联 App_receipt_conflicts；不同 DecisionId 全组合未跑。 |
| APP-026 | Owner两个线程应用同实例/修订 | 关联 IterationApplication_and_withdraw；未以两个同类应用请求代替该竞争。 |
| APP-027 | 先收到sequence2无1 | 定向 Wp0520_gap_wire_bytes。 |
| APP-028 | 旧worker过期后新worker claim，旧ACK到达 | 定向 Decision_delivery_two_connections。 |
| APP-029 | receiptRevision2先到后1 | 定向 Wp1212_h5、App_receipt_out_of_order。 |
| APP-030 | Owner应用commit、Receipt发送前崩溃 | 关联 Wp1212_h5，应用后暂停回执发送；未强杀进程。 |
| APP-031 | 回调Pending，操作员点击重放 | 未运行：无人工强制重放按钮。 |
| APP-032 | Rejected后内容修改 | 关联 Wp1212_h5 的独立新轮，不覆盖全部修改场景。 |
| APP-033 | Owner withdrawal先commit，Approved晚到 | 定向 IterationWithdrawal_late_approved、Wp0520_gap_wire_bytes。 |
| APP-034 | Owner APPLIED先commit，再withdraw | 定向 IterationApplication_open_issue 末尾撤回冲突。 |
| APP-035 | 原命令权限撤销但旧终态read保留 | 定向 Binding_unknown_commit、App_decision_rejection。 |
| APP-036 | 读权撤销再打开历史/下载证据 | 关联 Wp1212_h2、Binding_current_read；不是证据下载验收。 |
| APP-037 | 相同Id来自另Tenant或DEMO环境 | 关联 App_intake_wrong_scope、Wp0520_ac024；跨环境同 Id 未全测。 |
| APP-038 | Owner服务认证撤销或权限系统不可达 | 定向 Decision_delivery_revoked_current、App_receipt_lost_commit。 |
| APP-039 | ITER旧Round/CandidateVersion/digest/policy任一不匹配 | 关联 Wp0520_gap_wire_bytes：候选错配和冲突；未穷尽每个字段。 |
| APP-040 | ITER Approved但Blocking issue未VerifiedClosed | 定向 IterationApplication_open_issue、Wp1212_h5。 |
| APP-041 | ENG受测基线合法冻结前无最终验证PASS | 未运行：ENG 基线专属。 |
| APP-042 | REL同Baseline不同Purpose/范围 | 未运行：REL 范围专属。 |
| APP-043 | ECM v1批准、v2草案/批准待Owner接收 | 未运行：ECM 专属。 |
| APP-044 | PO接PoApprovalEvent Approved | 未运行：现有 PO 回调不等于新业务适配。 |
| APP-045 | PO wire适配 | 未运行：未改 PO wire。 |
| APP-046 | 旧Posted无精确应用关联 | 关联 Wp1212_dual_writer：旧审批通过且缺版本只作未核实，不生成应用事实；无真实 Posted 样本。 |
| APP-047 | 切换批次未确认旧worker/积压 | 定向 Wp1212_dual_writer、Wp1212_h1、Wp1212_actual_http，未停旧绑定、积压和跳步均不得激活。 |
| APP-048 | 不支持schema/枚举 | 关联 App_intake_wrong_scope、Wp1212_h4，未覆盖所有枚举。 |
| APP-049 | 技术证据丢失/被不同bytes同version替换 | 未运行：文件留存与同版本替换不是路由写者。 |
| APP-050 | 缺retentionPolicy或legalHold | 未运行：保留政策和法律保全未变更。 |
| APP-051 | 快速切对象/tenant导致旧GET迟到 | 定向 ApprovalBindingPanelV2.spec 实际按钮、迟到身份响应及两侧缺字段。 |
| APP-052 | 每个业务状态变更前后内容相同 | 未运行：所有业务变更快照不在本卡。 |
| APP-053 | 绑定发布与提交同时间竞争 | 关联 App_intake_receive_time_boundary，未测同一瞬时真实并发。 |
| APP-054 | BLOCKED业务应用恢复但内容未变且当前授权齐 | 定向 Wp1212_h5、IterationApplication_open_issue。 |
| APP-055 | BLOCKED恢复时当前Subject已新revision | 关联 IterationWithdrawal_late_approved，未测全部 BLOCKED 后继。 |
| APP-056 | 无法加入外层DB事务的旧Engine Submit | 关联 App_start_native_engine；未接跨库旧引擎。 |
| APP-057 | R1[t1,null)，在t2发布R2[t2,null) | 定向 Binding_open_intervals。 |
| APP-058 | 发布R2与送审争同Head锁，receivedAt=t2 | 关联 App_intake_receive_time_boundary；未测并发墙钟边界。 |
| APP-059 | 已排未来R3，发布开放R2覆盖R3 | 定向 Binding_future_switch。 |
| APP-060 | 停用再新发布 | 关联 Binding_open_intervals；未复演停用再发布全序列。 |
| APP-061 | 完整F1 HUMAN_TASK | 关联 App_decision_actual_all_votes，未按外部 F1 样例逐字节校验。 |
| APP-062 | F2合法system policy无Task | 未运行：F2 系统策略样例。 |
| APP-063 | F3原发起人无审批task有真实withdraw授权 | 关联 IterationWithdrawal_preserves_real_actor；未复放外部 F3。 |
| APP-064 | system无人工票却decisionMode=HUMAN | 关联 App_decision_policy_missing；未复放外部 F1 反例样例。 |
| APP-065 | F4 REL baseline+purpose+scope精确，无ITER字段 | 未运行：REL 专属。 |
| APP-066 | F5 G2 ECO无TargetBaseline/ITER Round | 未运行：ECO 专属。 |
| APP-067 | 相同ECO scopeRevision但签署范围摘要变化 | 未运行：ECO 范围摘要专属。 |
| APP-068 | F7结构PolicyRef进入并输出PO wire | 未运行：PO 专属。 |
| APP-069 | 传URL作Ref、缺version、Policy.version不同 | 关联 Binding_closed_input、App_intake_wrong_scope；引用组合未穷尽。 |
| APP-070 | Inbox已保存未验证返回F8并GET | 定向 Decision_delivery_pending_validation。 |
| APP-071 | Ownerreceipt2先到，1缺失 | 定向 Wp1212_h5：2 先到无投影，1 到连续恢复。 |
| APP-072 | 摄取ACK丢失，Owner GET receiptEventId | 关联 Wp1212_h5 的原事件查询、App_receipt_lost_commit。 |
| APP-073 | 链分页期间出现新revision，或cursor失效 | 定向 Receipt_recovery_actual_signed_snapshot、Receipt_recovery_lost_page。 |
| APP-074 | 回执n previousId不等n-1或同序异hash | 定向 App_receipt_conflicts、Receipt_recovery_mismatched_snapshot。 |
| APP-075 | 同CommandId改ownerOutboxId或reason | 关联 App_intake_three_comparison_levels；未穷尽各字段。 |
| APP-076 | 新Command同Submission仅运输Id不同 | 关联 App_intake_three_comparison_levels，同一提交恢复。 |
| APP-077 | 不同Submission同Intent、核心完全同、reason不同 | 关联 App_intake_three_comparison_levels，直接别名。 |
| APP-078 | 不同Submission同Intent且两个starter均合法但不同 | 关联 App_intake_wrong_scope，未构造两个均合法发起人。 |
| APP-079 | 已有RequestedSubmissionId alias再映射另canonical | 关联 App_intake_three_comparison_levels；未单独验证别名重定向。 |
| APP-080 | 用户U2有权代理U1撤回且本人无审批Task | 未运行：代理撤回组合。 |
| APP-081 | 机器只发送{commandId,reason}到内部withdraw | 关联 IterationWithdrawal_preserves_real_actor，未单发缺字段机器报文。 |
| APP-082 | body/url/事实Submission或Subject/hash任一不一致 | 关联 IterationWithdrawal_preserves_real_actor；未穷尽错配。 |
| APP-083 | Owner Tx W回滚或业务已Applied | 定向 IterationWithdrawal_native_workflow_missing、IterationApplication_open_issue。 |
| APP-084 | 同body成功但ACK丢失、原代理后续变化 | 关联 IterationWithdrawal_preserves_real_actor 丢 ACK 恢复，未叠加代理变化。 |
| APP-085 | 未完成命令原Grant撤销 | 定向 IterationWithdrawal_blocked。 |
| APP-086 | 仅If-Match过期，主体仍合法且实例可撤回 | 关联 IterationWithdrawal_preserves_real_actor 旧版本拒绝及原件发送。 |
| APP-087 | 同OwnerCommand改transport命令Id或OwnerOutboxId | 未运行：撤回传输原键变体。 |
| APP-088 | Approved与可信withdraw争同Instance锁 | 关联 Wp0520_gap_wire_bytes、IterationWithdrawal_late_approved，未复演相同实例锁时序。 |

## 修订验收

| 场景 | 本卡结论与复核入口 |
|---|---|
| DR-COM-S6-PRECHECKPOINT-FINALAUTH POS | 路由采用范围：真实事务在读原命令前核当前权，机器派发不替代人的业务应用，领取与 POST 之间重核，最终门执行 Scope 验证。见 Wp1212_actual_http、Wp1212_final_configure、IterationReviewFactReceiverV1.cs:116。未执行全域 S6 v0.2 的旧版本矩阵。 |
| DR-COM-S6-PRECHECKPOINT-FINALAUTH NEG | 路由采用范围：撤权、旧标签和同键异体不能越过读写门；Wp0520_gap_wire_bytes 另核原始字节冲突单独留存，不覆盖决定。沿用 oa.app 原冲突码，不冒称已独立实现或验收全部 S6 DRIFT 状态。 |
| DR-PE-ITER-OA-PERSISTENT-APPLICATION-MAPPING POS | ITER-OA-APPLICATION/1：准确租户、环境、Owner、BizType、SubjectKind、服务、原轮次与摘要；Wp1212_actual_http 和 Wp1212_h5 验证原决定、应用单元、连续回执与单效果。 |
| DR-PE-ITER-OA-PERSISTENT-APPLICATION-MAPPING NEG | Wp1212_dual_writer、Wp1212_h4、Wp0520_gap_wire_bytes、IterationApplication_open_issue，拒绝双写和伪造，对错配、未决、权限变更不推导业务通过。 |

上述仅说明候选本地采用，不替代主线跨仓验收或更新台账。原始来源见 remediation/03-transactions-and-recovery.md:79、07-shared-consumer-mappings.md 与工程 OA 原册索引。

## A–H 自查与对抗探针

下表 R = `CP6.Core/Services/Oa/ApprovalOwnerRouteCutoverService.cs`，T = `CP6.Tests/Oa/ApprovalOwnerRouteCutoverTests.cs`，B = `CP6.Core/Services/Oa/ApprovalBindingOwnerV2.cs`，V = `cp6.web/src/views/oa/admin/ApprovalBindingPanelV2.vue`。用例列简写为唯一前缀，完整名和结果见同组预检与 TRX。红态只列实际观察到的失败；未单独造红的通过探针不伪称曾失败。

| 条目 | 证据 / 不适用理由 |
|---|---|
| A1 | R:190、ApprovalBindingController.cs:51、T:48 Wp1212_h2 对比缺对象和停菜单的状态码与原始字节；Binding_current_read_fields_scope 补跨租户/字段。未测恒时。 |
| A2 | R:211、254，T:48 缺子键、命中后撤权、异体和旧标签先过同一范围门，不用查不到来推定未提交。 |
| A3 | B:54、69、94、102，R:190 复用 Actor、FieldsPermission、HeadFor、CompleteRead；T:155 最终撤配置权。 |
| A4 | CP6.Tests/OawfPermissionAttributeTests.cs:119，EveryMutatingAction_IsGuarded_WithConventionalKeyOrExemption 精确 POST 路由，无旧豁免集合放宽。 |
| B1 | ApprovalDispatcher.cs:19、35；ApprovalIntakeOwnerV2.cs:162、176；ApprovalDispatcherTests.Finished_UnregisteredBizType_Throws。只对合同保留的准确 ITER 键封旧路；其余登记不变。 |
| B2 | CP6.Tests/Oa/ApprovalOwnerRouteCompatibilityTests.cs:13 Wp1212_legacy_closed_decision；固定旧任务路径和请求，额外 primaryWriter 在进入业务前 400，旧提交 410。基线与候选比较去掉框架随机 traceId 的响应证据，不宣称随机标识一致。 |
| B3 | WP12.md:894、922；ApprovalService.cs:30、FlowEngine.cs:52、70、124、FlowEngine.ApprovalStartV2.cs:58、TaskDecisionService.cs:115；T:422 旧服务、指定版本、草稿、办理共用门、两个回调。 |
| C1 | R:35、190，V:94，ApprovalBindingPanelV2.spec.ts:25；后端 Guid、前端规范化 UUID，业务键仍按原字符比较。 |
| C2 | R:223、B:208，复用严格 JSON、Shape 和小写 D 非空命令 Id；T:89。 |
| C3 | T:89 非规范大写命令拒绝；ApprovalBindingPanelV2.spec.ts:25 大写结果 UUID 匹配。 |
| D1 | N/A，无新表、函数或 GRANT。 |
| D2 | N/A，没有扩大任何数据库角色的读取范围；切换记录复用原绑定命令 ACL。 |
| D3 | N/A，无新增直接授权，不变更 PUBLIC 或组成员。 |
| D4 | N/A，无 DDL 迁移；切换只追加不可变命令。T:451 从原决定原字节恢复，T:345 旧轮和新轮独立。 |
| E1 | 新增诊断只读，不创建缓存；V:18、109 身份改变清屏；PLM 原送审仍按 iterationReviewRecovery.ts:20 隔离，不另存业务私密正文。 |
| E2 | R:254、T:155 服务端确定回滚原键整笔重试、提交未知恢复；没有前端切换写命令。原送审失联保原键见 IterationReviewPanel.spec.ts:63。 |
| E3 | V:23、109、143，ApprovalBindingPanelV2.spec.ts:25、39 实际按钮、迟到身份切换、页签切走再切回的成功/失败丢弃（tabRed → ui）。 |
| E4 | N/A，新增界面只读，无新增写草稿或重置键；原页面入口盘点见 DELIVERY 前端匹配表。 |
| E5 | cp6.web/src/views/plm/IterationReviewPanel.vue:128 仅翻译 409 + ITERATION_REVIEW_ROUTE_PAUSED，提示恢复条件而不引导查决定；IterationReviewPanel.spec.ts:82，refusalRed → ui。 |
| E6 | V:94，ApprovalBindingPanelV2.spec.ts:53 双侧同缺、单侧缺、错误主体、非有限计数、缺批次和空水位，inventoryRed → ui。 |
| F1 | R:73、254 参加者不提交外层事务；T:155 最终撤权无孤儿，IterationReview_missing_outbox 回归。 |
| F2 | R:244、302，T:155 Wp1212_final_configure 注入 PostgreSQL 40001 和实际提交后丢包，验证两轮整笔进入与原命令同一收据。 |
| F3 | N/A，原子单位是单主体单批次，不做多批次经济资源扣减；T:192 未决积压拒绝整批启用。 |
| G1 | task-definitions.json 反查 3 条直接边，逐行列于 DELIVERY 剩余出口。 |
| G2 | T:345、451，真实 ITER 送审、决定、消费和业务效果，跨域验收不冒充本卡通过。 |
| H1 | T:116 Wp1212_h1：保存点插入未提交激活，自己和另一连接的旧快照均不可见；提交后新快照可见，倒退时间戳也不改序；同标签双写只有一个后继。 |
| H2 | T:48 Wp1212_h2：缺绑定、缺切换原键、当前读撤权、冲突和旧标签 404 同体。probe 中曾污染共享菜单，改为 finally 还原。 |
| H3 | T:300 Wp1212_h3：同一外层 Scope 取得原生物理行锁后，两个路由参加者不另取 FOR UPDATE；保存点回滚重取，计数 1→2。既有 Scope.ValidateAsync 的最终复核另计，未改共用锁协议。 |
| H4 | T:89 Wp1212_h4：两个相同序号绑定交叉标签、弱/多值/通配符、缺标签、伪造写者和未适配业务拒绝，无后继。 |
| H5 | T:345 Wp1212_h5：新轮 BLOCKED→独立验证→APPLIED，回执 2 先到、按原链页核应用单元、暂停后由 worker 补 1，连续回到 2；另跑 Wp0520_gap_wire_bytes。 |
| H6 | N/A，无经济量分桶。T:451 另核十次重复应用只有一条效果、一个回执版本。 |
| H7 | N/A，CODE 卡，不是 DESIGN 卡。 |

## 验证证据

证据根目录 `D:/CP6-test-artifacts/WP12-12/exec-20261215T160946Z/`，只读报告中的路径相对该目录。本次采用 `verification-by-impact.md` 的业务、权限、事务、前端、协议并集。先执行每组相同程序集和过滤器的 `--list-tests`，预检后执行；只选自有 PG 18（55471）、宿主段 55473–55478、Vite 55479，gstack 离线复核 55478 与宿主分时。数据库为合成业务原件，跨端外传为 SIMULATED，应用、回执、提交、失联和授权走实际服务，不操作真实库。全量回归留给夜间任务。

- `verify.ps1` 显式设置 DOTNET_ROOT、PG 隔离目录与端口。续跑由 `pwsh -NoProfile -File timed.ps1 <超时秒数> <组名> <阶段> [过滤器]` 调度；重步骤一律 `pwsh -NoProfile -File D:/CP6-local/tools/heavy-guard.ps1 WP12-12-<组名>-<阶段> <命令>`，每步单独限时。完整过滤器、进程退出码、程序集及清单校验值在 `logs/<组名>-{list,test}.json`。仅预检的 app、guards 未计入通过数，最终 workflow 排除两例不相干的存储 Binding；access 保留权限反射和种子组。
- `dotnet build CP6.Tests/CP6.Tests.csproj -c Release --artifacts-path <根>/work/build --disable-build-servers /m:2 /nodeReuse:false -p:UseSharedCompilation=false -p:BuildInParallel=false -p:RestoreLockedMode=true -p:NuGetAudit=false -p:RestoreSources=C:/Users/tt/.nuget/packages /clp:ErrorsOnly /t:Rebuild`。候选 0 错误，314 条警告。初次命令参数拆分、包源及主线复演的路径分隔符错误另存 red、red2、replay 构建日志，未计测试。候选程序集 SHA-256 `6210BAE6434EDFBB30ECC79436C5CD924FDD41C15AF3FCEB1BE2E4C4E2D2F9F3`。
- `dotnet test` 同项目配置及禁用服务器参数，附 `--no-build --no-restore --filter <同组过滤器> --logger trx;LogFileName=<组>.trx --results-directory <根>/trx -- RunConfiguration.MaxCpuCount=1 xUnit.ParallelizeTestCollections=false`。routes 为 Wp1212；access 为权限、目录、传统办理/派发/审计和引擎；workflow 为绑定、受理、启动、决定、投递、摄取补链等；iter 为选择的 ITER 真实业务回归。
- 旧入口对照：从固定基线 `e30d7c6c` 用 git archive 只读提取 15 个有改动的原始已跟踪 .NET 文件逐一核对象。通过 `baseline.targets` 以原件编译，不带新增路由和切换测试，只添加兼容探针；编译输入见 `logs/CP6.*-original.txt`。同一目录重建候选后，两组输出 `closed-replay.json` 与 `closed-routes.json` SHA-256 均为 `EF4BFF15989FF2064D72C1CA2679AD70BDFE63BD2BB72561E3A21E5B00A45B0D`。比较固定路径、请求体摘要、400 正文（除请求独有 traceId）及 410 状态。不改原断言。
- 红态：red 旧入口仍走查绑定 E-WF-031 而非拒绝 ITER、诊断资源 404；green1 在冻结后启动测试宿主导致候选不再满足复核，调整为先建宿主登录再准备冻结来源，保留前后 Findings 断言。probe 的撤权用例停用共享菜单污染后续夹具，现用 finally 恢复。隔离复验 focus 发现 PAUSE 后撤回仍会发出（WITHDRAWN），增加撤回/应用回执两处发送门，routes 全绿。H1–H5 不把夹具污染当产品红态。
- `node node_modules/vitest/vitest.mjs run src/views/oa/admin/ApprovalBindingPanelV2.spec.ts src/views/plm/IterationReviewPanel.spec.ts`：web-red 5 失败、web-green 旧文案 1 失败、inventoryRed 3 失败、refusalRed 1 失败、tabRed 2 失败，最终 ui 38 通过。FlowAdmin.vue 传递页签活动态，迟到的成功、失败均作废；IterationReviewPanel.vue 仅对明确的路由停写给出未送审提示。未引入新写意图或缓存。强制 `node node_modules/vue-tsc/bin/vue-tsc.js --build --force` 和 `npm.cmd run build-only -- --outDir <根>/work/ui` 通过。初次 npm 找不到 vite，显式固定工具路径后成功；外部输出目录和块大小警告保留。未更换依赖。
- 真实 Chrome 走 OA 管理页、读取绑定、点击路由诊断，核对暂停、时间线与原版本固定数。无 API mock、无页面异常或失败响应。实测 `browser-routes/result.json` 和 `browser-routes/owner-route.png`（SHA-256 `893D6885184DBB39AF7C9EF9EC6667D22B34D64680C88F32783E39B29DD64D79`），gstack 另对实测诊断 DOM 片段离线复核 390 与 1440 宽度，见 `browser-routes/mobile.png`、`browser-routes/desktop.png`，不等同于手机整页实测。合成夹具外围导航存在未翻译的既有语言键。
- NOT_RUN：IterationReviewSubmissionHttp、IterationReviewPipelineHttp、ApprovalDecisionDeliveryHttp、ToolApprovalDeliveryHttp、ApprovalReceiptRecoveryHttp 中自行分配端口的 TLS 用例，因并行席位禁止端口 0。没有宣称真实外部网络、生产凭据、历史库或未适配 Owner 已采用。

| 文件 | 总数/通过/失败/跳过 | SHA-256 |
|---|---:|---|
| `trx/red.trx` | 2/0/2/0 | `86E03F5363A4DC08C28A2F2AC580BA7A8B6ACFCC352CACE29DB16E578B7D7240` |
| `trx/green1.trx` | 2/1/1/0 | `E5155BE634CFAC7E8E180FD0EF992D5760845F0892E828330C2DE360D222BFA6` |
| `trx/probe.trx` | 10/2/8/0 | `DEF1A34FB64C2F1DB47F44BDC40D1E8D5CE94CDE62069B2F405DE2719CE1720D` |
| `trx/focus.trx` | 9/8/1/0 | `CF74340BDACD9CED25A7F3A9169D539915FD4B2AF438ED03ABE25C83FDED3DD9` |
| `trx/replay.trx` | 1/1/0/0 | `C60492AFB28CFA2B00244A0F231EB31A09AB732AC307EA412D1F12D9F6C29E2D` |
| `trx/routes.trx` | 13/13/0/0 | `41E06A00B0ABA49B6CB78C9341FAFDEA8EFA294871EAD5455BB22163A22670DE` |
| `trx/access.trx` | 209/209/0/0 | `E2B400F72A84ED4C28871C23B907928647E441D10CEEF41F68FCBF4EBDB1CE77` |
| `trx/workflow.trx` | 74/74/0/0 | `BCB6A00FA8B30E1C14CC9DD03522C48854F8F774616E2D5D85CBFF61047F0F21` |
| `trx/iter.trx` | 19/18/1/0 | `491887914A6035238D8C1D77E441845A466F62F8EE88A2A190BE943C372B82D2` |
| `trx/control.trx` | 1/0/1/0 | `C2DF48DBF285A3CE0C694AE0C4D362A23AF1569E5CCE33EBC78D230A68CA9D36` |

### 结果和已知缺口

候选四组共 315 项，314 通过、1 失败、0 跳过；其中新增 13/13、权限与目录等 209/209、OA 工作流 74/74、ITER 回归 18/19。基线 control、replay 和红态不计入候选总数。最终前端 38/38，强制类型检查、构建及真实 Chrome 通过。

| 切换验收 | 结论 |
|---|---|
| 首个真实 ITER 单一应用 | PASS：Wp1212_actual_http 原决定重复接收与同一原键应用十次，仍是同一 APPLIED、修订 1、阶段 REVIEW_APPROVED；Wp1212_h5 在切换后启动新轮，经 BLOCKED 和独立复核后只应用一次。 |
| 存量固定、原决定和审计 | PASS：Wp1212_actual_http、Wp1212_h1、Wp1212_pause_between、Wp1212_pause_preserves 和 App_start_later_publication；保留水位、旧记录、原摘要和回执，未重建旧事实。 |
| 双写禁止 | PASS：Wp1212_dual_writer、Wp1212_legacy_submit 拦截启用的旧绑定、旧未决、旧启动和人工注入的正反回调；仅改 DI 不会打开写入。 |
| 其他业务不宣告迁移 | PASS：Wp1212_h4 对相同序号的未适配业务返回 UNMIGRATED 且禁止切换；旧办理、派发和未登记行为由 access 组复验。 |

**既有失败，不算通过。** `Wp0520_fb01_011_submitter_manager_cannot_approve_while_an_independent_cosigner_has_a_pending_task`：iter 与独立 control 在 `CP6.Tests/Erp/Wp0520IterationDecisionPostgreSqlTests.cs:62` 由 C 独立会签时均报 `ITERATION_REVIEW_CANDIDATE_NOT_READY`，首抛点 `CP6.Core/Services/Plm/IterationCandidateService.Reviews.cs:27`。前面的代理越权拒绝与无写入断言已执行。中间 ApprovalBusinessEvidenceV2.cs 的 Release 行号 54/58，该文件与用例、首抛文件的 Git 内容均与基线相同。control 使用复建的原始程序集，SHA-256 与 replay 相同。参见 `D:/CP6-test-artifacts/MAIN-HEALTH-06/DELIVERY.md:290` 的 UNPROVEN 和 `docs/development/evidence/WP05-32/DELIVERY.md:139`。不更改既有断言、不放宽候选当前性；冻结候选当前性与授权关系仍需另行复核，无已确认的未完成专项责任卡，建议新补充卡。

### 分支与交接

- 未变更 Program.cs、台账或工作流。后端及定向测试 `f546d7fd738ba88912791cbb1196ab158c10d839`；界面与浏览器适配 `a5c84af1562851095df2e4d974abe8a1cc568bf6`。两次提交后分别核实 origin、fetch main 并执行 `node scripts/check-workflows.mjs`，两侧各 13 份，12 手动、1 仅标签，普通分支及 PR 无触发；actions 和 buildx 依赖无变化。最终文档提交 SHA、树与复核见回执。
- 续派维持 e30d7c6c，不合入 `7a0aa37057d2a467075159fb6384085a7c79bef1` 仅测试宿主的 8 处变更，不冒称已在合入后目标验证。仅本地提交，不推送、不开 PR、不执行 finish；保留 DEV-2 交主总控。
- 测试后已核实席位段无监听、各 PG 数据目录无运行标记。执行环境拒绝递归删除，未绕过；本卡编译输出和 PG 目录尚待宿主按回执清单清理。保留证据根的 logs、trx、browser-routes、两份兼容对照及验证脚本。

## R1：恢复在途被暂停的 ITER 送审

首轮的 `Wp1212_pause_between_query_and_post` 在查询后、发送复核前暂停，无法证明复核结束后的行为。按 R1 从首轮头 `34a03fa8` 合入已核实的 `origin/main@8420fb08828663a6928276842e0d46b16134755d`，合并提交 `01e3a4c93e01c22b3666e48ef7193f19ca2e7019`，无冲突。以下证据替代首轮关于在途暂停及合并后验证的结论，不改首轮原始记录。

### 原因与边界

- 领取已提交 `OUTCOME_UNKNOWN`，`RecheckSend` 结束事务才发 POST。若配置者此时提交 PAUSE，`ApprovalIntakeOwnerV2.cs:162` 或 `:176` 拒绝新受理，回滚后由 `ApprovalIntakeControllerV2.cs:33`、`:39` 返回 409 和顶层 `code`。旧 worker 把该拒绝写成 `CONFLICT / RECEIVER_HTTP_409`。领取 SQL 排除冲突，`20261029231000_IterationReviewDeliveryV1` 保护终态，重新激活也无法取回原任务。
- 必须改共用 `ToolApprovalDeliveryV1.cs:170`、`:191`、`:203`：`IterationReviewDeliveryV1.cs:13` 直接委托它领取、判响应并提交，外层拿到的是已持久化的结果，无法在外层安全还原。只在原键查询 404 后实际 POST、受信 profile 为 ITER、HTTP 409、严格 JSON 顶层字符串 `code` 精确等于 `ApprovalOwnerRouteCutoverService.PausedCode` 时保留 `OUTCOME_UNKNOWN`，记录该码。此常量与 OA 拒绝端共用，既不匹配消息文本，也不把任意 409 解释为可重试。其他 profile、查询、真实异体及无法识别的 409 沿原冲突路径。
- 原 `FinishAsync` 仍复核登记、按租约和 epoch 条件更新、写尝试结果并提交；下次到期重新领取，先查原键再按当前许可决定是否发送。未扩大事务，没有跨 HTTP 持锁、改触发器、增加状态、补造业务原件或自动改写已存在的冲突终态。本变更防止新误判，不凭历史 `RECEIVER_HTTP_409` 猜测旧冲突成因。

### 可复现探针

`CP6.Tests/Oa/ApprovalOwnerRouteDeliveryTests.cs` 使用隔离 PG。`IterationReviewApplicationPostgreSqlTests.cs` 抽出冻结前的真实授权、流程与绑定准备；`IterationReviewSubmissionHttpPostgreSqlTests.cs` 抽出原 C02/TLS 宿主，复用真实 OA 控制器及传输。它与 `ToolApprovalDeliveryHttpPostgreSqlTests.cs` 用主线 `OwnedHttpPort` 选择登记端口，未配置席位时才沿用旧端口策略。保留既有断言。`ApprovalOwnerRouteCutoverTests.cs:300` 追加反序探针，不改变锁实现。

| 用例（省略 Wp1212_r1_） | 判据 |
|---|---|
| pause_after_post_before_intake_resumes_original_once | 两个不同 PG 后端。真实 GET 404，首次 POST 进入宿主、OA 受理前验证 worker 无事务且已领取，再由第二连接提交 PAUSE。将真实 409 原样返回，旁路连接读 delivery、结果和空原件；只推进到期时间，暂停不发。重新 PREPARE、ACTIVATE 后同键同字节 GET 404 → POST 201，原件与 pin 各一，FLOW 启动一次，重复决定和应用只留一条应用回执及 REVIEW_APPROVED。 |
| real_command_payload_conflict_stays_terminal | 在 POST 交错点真实受理原件，再以同键改 Reason，真实 `COMMAND_PAYLOAD_CONFLICT` 仍落 `CONFLICT / RECEIVER_HTTP_409`，不可再领且原件不变。 |
| non_iteration_post_with_pause_code_stays_conflict、pause_code_on_query_is_not_a_retryable_post | 模拟 WMS POST 和 ITER GET 同码拒绝，真实 PG worker 都保持冲突，后者不发 POST。 |
| original_receipt_requires_exact_owner_id_version_and_digest | 用真实回执作正例，逐一移除、置空、置 null 或错填 businessOwner、subjectId、businessRevision、contentDigest，16 例均应拒绝。 |

### R1 验证

依据 `docs/development/verification-by-impact.md:3`、`:8`、`:10` 至 `:13`，覆盖本卡前缀、共享投递、ITER 业务恢复、其他 profile 和指定会签用例，不跑全量。证据根 `D:/CP6-test-artifacts/WP12-12/exec-20261216T075557Z`。脚本 `timed.ps1` → `verify.ps1`，每次单独由 `pwsh -NoProfile -File D:/CP6-local/tools/heavy-guard.ps1 WP12-12-<组>-<阶段> <命令>` 加锁限时，显式 DOTNET_ROOT。PG18 55471/55472、HTTP 55473–55478、浏览器 55479。构建及测试参数沿用本文首轮验证命令，Release、禁用构建服务器，候选 `/t:Rebuild` 0 错误、314 警告。每组先 `--list-tests` 后同程序集、同过滤器 `--no-build --no-restore` 测试，精确命令参数与证据摘要见脚本和 `logs/<组>-{list,test}.json`。

修复前只加测试，产品代码为上述合并头，`FullyQualifiedName~Wp1212_r1_` 在 P:151（P 为上述新增探针文件）实得 `CONFLICT` 而不是 `OUTCOME_UNKNOWN`，此前已断言真实 409 暂停码。四个反例首次即绿，不伪称曾红。红态测试程序集 SHA-256 `466B5EE2FCFCBC5B516EE10994F020FA4475DBA94E4CA22B68D3D8D55CC33BB1`，候选 `39A257A030D4F28701B478D298423EB370BFD1C3BAA8096854C2E720AFA5671F`。

| TRX（相对证据根） | 输入及组别 | 通过 / 失败 / 跳过 | SHA-256 |
|---|---|---|---|
| `trx/r1red.trx` | 合并头加探针，R1 | 4 / 1 / 0 | `CE6DB992C477AD37A5460EAA0141D1413ACBD87E10A6BDDA0755032C49F1DD78` |
| `trx/r1green.trx` | 修复后，同一过滤器 | 5 / 0 / 0 | `FABC4B0DCC4DF7B401CC8C0F8A669FEDB7273D15356EE34FFFEC9DECB615A8F7` |
| `trx/r1routes.trx` | 候选，`FullyQualifiedName~Wp1212_` | 18 / 0 / 0 | `1DBE877329DFE68B92BA43981A42264FBAC718DCD0CE069202E65361DC342C27` |
| `trx/r1delivery.trx` | 候选，共用投递及恢复 | 27 / 0 / 0 | `0E7808B7CA211511185A79BB1DAD51EF71E584ECD8587FF5FB8ED1A936F19852` |
| `trx/r1fb.trx` | 候选，`FullyQualifiedName~Wp0520_fb01_011` | 0 / 1 / 0 | `FD746591E250E00021DDB0EEA5EACBE93D7045EC05C5625F88247F8CC14C9317` |
| `trx/r1control.trx` | 独立主线，同一会签过滤器 | 0 / 1 / 0 | `994461DFAF4603D90AA096AC7BE9D1B58D33FE300EC91AA364DF110F0081D265` |

候选代码提交 `e4448729a5c7fc70ec6bad8f5d895736ff0fdab2`。R1 五例已含在本卡组中，去重后候选共 46 例，45 通过、1 基线同指纹失败、0 跳过。H1–H5 均通过，包括同根正反序与保存点回滚重取。发送前暂停与在途拒绝分别验证，未将一个窗口的结果代替另一个。实际浏览器 `browser-routes/result.json` 为 PASS，`browser-routes/owner-route.png` SHA-256 `84AAC54F4B6171ADC471D80D032B0F1C55EDFE5A7B27C01E9047A3938D257B7F`；`closed-r1routes.json` SHA-256 `EF4BFF15989FF2064D72C1CA2679AD70BDFE63BD2BB72561E3A21E5B00A45B0D`，与首轮旧主线重放一致。

共用投递组过滤器为 `(FullyQualifiedName~Tool_delivery_|FullyQualifiedName~IterationReview_|FullyQualifiedName~ToolApprovalDelivery|FullyQualifiedName~IterationReviewDelivery|FullyQualifiedName~IterationApplication_|FullyQualifiedName~IterationWithdrawal_|FullyQualifiedName~WP1115_same_outbox)&FullyQualifiedName!~IterationWithdrawal_actual_C02_TLS`。覆盖 WMS 和 ITER 实际 TLS 送审。撤回 `IterationWithdrawal_actual_C02_TLS` 及非目标的文档、需求集、位置送审动态端口宿主未跑，原因是席位并行禁止端口 0；不计通过。前端组件及权限专项沿用首轮证据，R1 未改对应入口，未重跑。

### 会签失败的独立对照

代码提交后再次核实 `origin/main@ca054cca224d07c97408758a4d20a6a8ac92b6b0`，相对合并基线仅 5 份治理文档变化。`control.ps1` 从该提交独立归档到 `work/control`，逐文件核对 5,618 个 Git 原件（`logs/control-inputs.txt` SHA-256 `C4F9AF795BB17F83108EB56172573E8DBCF91E3343B02C0F8128EB45CC755442`）。独立 Release 重建 0 错误、314 警告，测试程序集 SHA-256 `2150FD9BC1D7D1AFD956F70FEE685EA1FED6CC7BBC8CDB13133EF976EE789CC5`，另起隔离 PG，非复用候选程序集。

两边均通过提交人经理拒绝及无写入断言，在独立会签人签署处失败。`logs/r1fb-test.log:9`、`:11`、`:18` 指向工作树，`logs/r1control-test.log` 同行指向独立归档；均为 `Wp0520IterationDecisionPostgreSqlTests.cs:62` 调用、`IterationCandidateService.Reviews.cs:27` 抛出 `OrderPriceCorrectionException: ITERATION_REVIEW_CANDIDATE_NOT_READY`。与首轮同指纹，独立主线可复现，判为基线既有失败，不计通过、不推断根因、不修改会签逻辑或放松断言。原 AC、修订映射及 WP14-07/08/09 剩余出口不变。验证后已删除本轮编译输出、独立归档副本和六组 PG 临时目录，保留脚本、日志、TRX 和浏览器原件。
