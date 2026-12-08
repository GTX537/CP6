# WP08-03 真实工单创建、工程快照与 CP22 接收

| 卡级边界 | 候选实现 |
| --- | --- |
| 采用 WP08-17 原执行意图 | 以原预留根创建工单头，将 WP08-17 原请求字节与实际工单号记录到 `ExecutionIntentService.CreationJournal`。MES 工单原键与制造快照按同一事务提交。 |
| 在已采用用途下真实建单 | 具名创建调用 REL 预约、用途许可及偏离参加者。客户端只能选择已存在的原意图、准入原件和有权归属。用途条件、状态、数量及工程组成由服务端确定。 |
| 冻结工程资料 | 采用准确基线及 WP05-39 工程切点，记录冻结工序、材料位置、现场、用途、授权范围和原预约份额。配置替代引用真实解析记录并经原解析器复核。 |
| CP22 接收 | 计划来源预算参加者在建单事务持有原份额和最终核对，并与同一根、快照、原键、预算结果一次提交。准确来源份额进入原请求匹配。真实 PLAN-PO 注册及原槽联验由 WP06-11 接入。 |
| 技术后继和恢复 | 新工程版本由工程 Owner 追加。已存工单快照由原键与自己的摘要定位。原结果输出重查当前读权，确认未知继续使用同一原键。 |

开工主线 `4596860f5ec1de47fdbec65da02965c4b1864552`，使用 DEV-2 的 `codex/wp08-03`。首次核对 12 张直接前置及递归纳入的 68 张前置与拆分余卡全部 DONE。WP10-14 合入后以 `d12b5d74b72f210e1f64e4c57a5f7678013d5a61` 为候选基线，Core 审查目录依据两张卡的迁移重生成。本卡按接续裁定采用已提交工程切点和其他参加者的准入锁，任务台账由总控维护。 [执行原件](<D:/CP6-test-artifacts/WP08-03/exec-20261208T164612Z>)

## 准入与锁序

| 顺序 | 资源 | 获锁者与作用 |
| --- | --- | --- |
| 1 | Main 认证根及 MES 原生业务图 | `OperationsOwnerV1.ExecuteAsync` 从无调用方事务的连接开始，以现有业务图顺序取得授权及后续写入所需保护。 |
| 2 | 租户与环境的 Scope 租约 | `ScopeAuthorizationFenceV1.AcquireAsync` 保持同连接 ReadCommitted。读写权限和当前字段、对象资格仍按现有 Owner 门判断。 |
| 3 | REL 预约根 | 预约 Owner 沿用旧 Bind／Reserve／Close 的 advisory 锁键。 |
| 4 | MES 原执行键及预留根 | `ExecutionIntentService.HoldPendingAsync` 取得原意图行锁，明确核对原主体、原键、预留根和摘要。 |
| 5 | REL 用途许可根及工程来源 | REL 预约参加者沿用用途许可的 Dispatch 锁，读取当前已提交许可与预约，保留工程、现场与权限的原复核。 |
| 6 | DEV 源修订及有序 Scope | 必要路径采用 DEV 原 Claim，按原政策服务的顺序持有修订及逐 Scope 锁，逐项核对原 seal。无偏离路径采用签署许可中的明确适用性依据。 |
| 7 | CP22 原预算及工程切点 | 计划来源走同事务参加者，工程版本走 WP05-39 切点和原解析器。完成准入复核后才写入工单及日志。 |

根锁登记沿用主线事务本地 `set_config` 模式。保存点撤销会同时撤销取得的锁和登记。原 REL `ConfirmAsync` 对旧调用方的当前语义仍按历史用例复核。主要探针包括 `Wp0803_admission_locks_each_root_once_and_reacquires_after_savepoint`、`Wp0803_owner_close_waits_for_admission_and_late_commit_is_observed` 与 `Wp0803_work_order_adopts_original_intent_and_recovers_lost_commit`。

## 原键读门与旧写者

| 入口 | 原件与读门 |
| --- | --- |
| 创建同体重放 | 先核 MES 原意图与原主体，再复用普通工单对象查询权限，最后比较已保存的原请求。 |
| 原意图结果查询 | 原执行键、预留根与摘要同时匹配，原结果仍须工单当前可见。未确定的结果保留 UNKNOWN。 |
| 指定工单快照查询 | 普通工单读门后核对快照 ID 与同一根的冻结结果，并复核冻结基线、许可预约及适用偏离披露权限。 |
| 旧工单读写 | 新库触发器仅对已有真实准入原结果的工单根拦截旧更新和删除。原表列、既有读入口及旧工单输入合同维持主线路径。 |

接口、页面和权限反射登记只增具名入口。旧的通用 WorkOrder 创建、查询与恢复入口继续由原服务处理。新页面保留同身份、同执行键的完整建单请求。需要偏离时，同时保存原许可和预约对应的全部 Claim seal。原请求重试遇到当前失读时仍保留入口，以准确匹配的原结果或明确关闭结束未知恢复。

| 共用入口 | 必要性与写者范围 |
| --- | --- |
| `WorkOrderService.cs`、`OperationsAccessV1.WorkOrderCreation.cs` | 用原工单序列、工单头及部门绑定，给具名入口传交付的预留根。旧入口仍按原方式分配根并验证部门版本。 |
| `WorkOrderController.cs`、`OwnerPermissionRoutes.cs` | 新增创建、原键、快照三个 POST 模板。原通用新增、编辑、删除、状态动作及 V1/V2 恢复的路由和权限映射保留。 |
| `ExecutionIntentPanel.vue` | 在原意图面板延迟加载具名建单，复用当前已准备的 REL/DEV 原件。原检查、登记及关闭仍调用原入口。 |
| `ExecutionIntentService.cs` 及 PLM 预约、许可和偏离服务 | 保留原有锁身份与既有写者决定点。事务内去重及保存点由公共锁登记提供，预约最终确认仍能识别旧调用方写入的关闭。 |
| 工程 SourceFence、配置替代服务及事务重试 | WP05-39 工程读锁支持保存点，冻结替代消费已存在的精确解析结果。死锁重试由具名建单显式启用。 |
| 旧工单头写者 | 通用编辑、软删、下达、关闭及旧生产结果对历史根仍使用旧表与权限。准确命中具名原件的头禁止旧写者落库。工序和物料的历史投影字段不作为冻结依据。 |

## 验收探针

| 原验收 | 核验入口 |
| --- | --- |
| 同原意图只创建唯一工单，技术后继保旧快照 | `Wp0803_work_order_adopts_original_intent_and_recovers_lost_commit` 覆盖 TRIAL 和 ENGINEERING，按原键比对唯一根、实际工单号、冻结摘要与技术后继。 |
| 客户端不能任意赋状态或凭当前 BOM 重建旧义务 | 具名 DTO 拒绝未声明字段，工单初态由服务端给定。工序与材料从准确冻结原件读取，快照读回校验已保存的摘要。 |
| 缺许可、预约或应有 DEV 时拒绝创建 | 原 REL/DEV 提供者为准入边界，原许可的正式后验路径保持 RequiredFenced。新场景覆盖缺预约零写，并复用许可暂停、预约关闭和 DEV 规则停止的对抗探针。 |
| 跨租户、失权及原结果披露 | 原意图、预约、工程原件、工单及快照都走同事务当前租户和各 Owner 读门。`Wp0803_cross_tenant_and_revoked_add_cannot_create_an_effect` 核对不同租户和失去新增权限的请求。缺失子键与失权场景经 MVC 过滤器核对 404 响应。 |
| 已提交原件保留，UNKNOWN 使用原键 | 本地前滚探针覆盖原件保护。建单 SQL 分别注入 40001 和 40P01，提交成功后另注入确认丢失。前端用例验证保留输入并按原键重试。 |
| CP22 原键与来源预算 | `Wp0803_cp22_simulated_budget_and_work_order_roll_back_and_commit_together` 在隔离数据库登记明确标记的模拟份额。第二腿拒绝后检查整笔回滚，同一原意图再建单并核对预算和工单一并提交，换来源重放返回原输入冲突。 |

本地已通过真实 TRIAL、ENGINEERING、原键恢复、H1 四方竞争及晚到提交、CP22 预算与原预约错配、跨租户和当前撤权、受限旧写者原地前滚。前端受影响的 27 项和类型检查均通过。MES 旧入口组 54 项中的五项财务失败在准确主线逐项复现。 [执行计数与 TRX 摘要](<D:/CP6-test-artifacts/WP08-03/exec-20261208T164612Z/RESULTS.md>)、[A–H 自查](<D:/CP6-test-artifacts/WP08-03/exec-20261208T164612Z/SELFCHECK.md>)、[主线对照](<D:/CP6-test-artifacts/WP08-03/exec-20261208T164612Z/BASELINE.md>)

## 迁移

仅在本地隔离 PostgreSQL 前滚 `20261208165000_MesWorkOrderIntakeV1`。冻结资料与结果沿用已有不可变操作日志。工单触发器以原行上的租户和根辨识已经采用的原件。触发器函数固定 `search_path`，PUBLIC 和其他角色无直接执行权。Core 审查目录在包含 WP10-14 的基线上由 PostgreSQL 18 重生成。WP08-03 的目录增量为该迁移、函数及工单触发器，身份依赖目录逐行相同。 [生成证据](<D:/CP6-test-artifacts/WP08-03/exec-20261208T164612Z/catalog-rebased>)

## 原 AC 和后续依赖

164 个改挂原编号、台账行、前置证据及原场景后续去向见 [AC 映射](<D:/CP6-test-artifacts/WP08-03/exec-20261208T164612Z/AC.md>)。MES-WO-01 的其他连续场景按 WP08-17 的逐条验收入口承接。正式 Purpose、已采用后的实际 DEV 多限制联合链及后验专业消费者由 WP08-18 接入。

设计依据为原任务的源引用，共十一项。 [数据库基线](../../08-postgresql-baseline.md)、[实施评估](../../assessments/20261011/implementation-assessment.json)、[MES-WO-01](../../../design-handbook/modules/MES-WO-01.md)、[规划夹具生成工具](../../../../tools/build_planning_fixture_patches.py)、[计划与材料映射](../../../design-handbook/remediation/05-planning-material-mapping.md)、[夹具 README](../../../design-handbook/remediation/assets/planning-fixtures/README.md)、[生成配方](../../../design-handbook/remediation/assets/planning-fixtures/generation-recipe.json)、[补丁](../../../design-handbook/remediation/assets/planning-fixtures/patches.json)、[闭环清单](../../../design-handbook/remediation/assets/planning-fixtures/planning-closure-manifest.json)、[验证清单](../../../design-handbook/remediation/assets/planning-fixtures/validation.json)、[操作目录](../../assessments/20261011/catalogs/operations.json)

| 直接下游 | 采用的本卡原件 |
| --- | --- |
| WP05-07 | 从工单快照关联原工序、工具和文件引用。 |
| WP05-22、WP05-23 | 采用试制实际工单、原范围、原执行意图回绑作为受测对象。 |
| WP05-25 | 以不改写的原工单快照追踪工程变化的影响。 |
| WP06-11 | 采用 CP22 接收、同事务预算参加及原执行键回读。 |
| WP08-04 | 采用固定根、用途、范围和发生工序，建立真实下达与当前准入。 |
| WP08-05 | 采用准确的冻结材料位置与用量依据。 |
| WP08-10 | 采用固定根和完整的工序集合。 |
| WP08-18 | 采用实际工单、用途预约、偏离引用及原键回执联调正式生产。 |
| WP14-05、WP14-08、WP14-09 | 按各卡的制造闭环、撤权与未知恢复、旧写者兼容演练采用真实根及源回执。 |

生产部署、实际库迁移和写者切换依照 WP14 逐次授权。席位与分支处置由总控逐卡复核。
