# WP07-05 采购订单变更、取消与供应延期反馈

## 合同与边界

基线 9ba10337757293a756b01412148d1b9ad606278b，开发席 DEV-2。范围及验收见 [任务计划](../../task-plans/WP07.md#wp07-05-po变更取消与供应延期反馈) 和 [采购订单主规范](../../../design-handbook/modules/PUR-PO-01.md)。原件按派工指定的 SHA256 只读核对。完整清单见 [124 条原 AC、118 个补充场景及 9 项修订](AC-MAPPING.md)。独立目标仍需完整原配方、修订及远端采用证据。

开发合同以真实已发行的商业订单为入口。在 WP07-04 的发行版、供应商回应链、原 PR 执行份额和 WP07-06、WP10-14 的采购实收原件上履约。实收不按验收或发票量再次累加。历史价格八位、金额四位、参考汇率十二位及旧数量八位原件保留，履约数量为六位十进制文本。变更支持未履约份额的同源分交期转移，未来交期留待重新确认。延期通知不增加订量。收货关闭与采购执行关闭独立，不关闭财务账期。

### 业务入口与恢复

| 操作 | 当前授权与持久结果 |
|---|---|
| GET /api/pur/po/v1/orders/{id}/fulfilment | 复用普通订单当前权限、原来源和商业字段，另查 work.read、command.read、GR 及 IN 原件，按需穿透库存和专业依据。读取无副作用。 |
| POST /api/pur/po/v1/orders/{id}/fulfilment | 带 Idempotency-Key。操作 START、RESUME、ABANDON，分别核对 cancel.apply、change.apply、supply.delay、receiving.close 或 procurement.close。登记动作不把旧角色自动升级为新动作持有人。 |
| GET /api/pur/po/v1/commands/{id} | 主体、现场、读动作和字段仍可见时，返回原 HTTP 状态和原字节。已记录的业务决定按原键恢复。无法观察的提交保持 UNKNOWN。 |

首次请求固定工作标识、原修订、订单版本、原因和逐交期／份额提案。专业签发按工作标识在 cp6_po_v1.evidence 和 evidence_readers 中取得当前原件，绑定原提案摘要、范围摘要、发行凭证、精确 Owner、版本、有效期与依据。缺少批准时不安装业务停止。批准后查原在途并写工作、保护量、证据依赖和唤醒通知。续办持原工作版本，原范围变化后重新核对。跨次推进只读已提交的关闭原件。即使封闭在当前事务中刚完成，也要等下一次观察。正式应用后不能撤回历史。

已执行 PR 份额的授权和 Claim 原样保留。PR 自己核对来源根、版本、数量、单位、原执行回执与当前准入。以应用、份额和原 Grant 代次派生处置键，追加 pr_po_dispositions 与 pr_outbox。商业订单同步写应用、当前量及 SUP_SOURCE_SUCCESSOR。调用方仅在最外层原生 SERIALIZABLE 事务提交。撤权、过期、处置失败或其他参加者失败会一起回滚。40001 与 40P01 重走同键同体。提交回包丢失只查原命令。

### 原写者与切换

| 写者 | 登记范围与切换条件 |
|---|---|
| PurchaseOrderService.CreateAsync、SubmitForApprovalAsync、CancelAsync、审批回调、RefreshStatusAsync | 原 Pur_PurchaseOrder 与旧行继续沿原编号、合同和累计。旧头取消不写新商业订单。没有给旧单补造来源授权，旧登记迁移仍须独立决定。 |
| PurchaseOrderCommercialOwner 创建、发行、供应回应与确认 | 原来源组和批准准备单仍走原入口。新工作复用订单锁、当前商业读门和原命令存储。一般订单时间线不披露履约专用原件。 |
| GoodsReceiptService、WMS 旧采购适配 | 历史采购编号及其库存回写保留，不能由新接口把旧编号解释成版本化订单。 |
| GoodsReceiptProviderV1 登记、签发、准备及库存最终门 | 同一 ReceiptBudget 检查停止及有效上限。来货原件仍登记，匹配已关闭范围时记录差异及原来源处置引用。不能以到货通知代替已入库数量。 |
| InboundReceiptProtocolV1、Stock 原操作 | 原请求、原许可、原库存计划及封闭键共同定位。沿用原协议 StartClose、Seal、Query，封闭后旧计划不得产生新库存。 |
| PurchaseRequestSourceOwner、RFQ | 源预算按已执行份额追加处置。RFQ 组停止只处理未建单范围，不替代消费后处置。 |

### 页面与回执

已发行订单标识、选择份额、切换动作、数量、交期增删、原因改稿、读取新范围、收起、换身份与卸载均经草稿作用域使旧请求失效。每笔提交在网络发送前按身份保存原键、原正文、路径摘要和尝试代次。结果未知只查原键。技术回滚可同键重试或修改后换键。异体占用保持待核，业务拒绝显示已记决定或回滚后的处理方式。

| 对比项 | 匹配规则 | 缺字段处理 |
|---|---|---|
| 身份与尝试 | 当前 identityStamp、当前请求序号、同一草稿、原正文、代次、请求摘要 | 仅比较自身字段，空值或非有限数字不通过 |
| 命令与目标 | UUID 按值比较，命令、目标、PO、工作、修订均须一致 | 任一侧缺、双侧缺、空串、null 均保留原键 |
| 业务工作 | 种类、步骤、工作资源、业务版本、阶段、商业结果和返回效果一致 | 未知枚举或缺版本不得完成，成功应用须有应用标识 |
| 外部证明 | 按 Owner、原工作 id、版本、摘要和范围逐项核对 | 缺项、错 Owner、错对象或错版本阻断 |

### 下游逐边出口

| 直接依赖卡 | 原件与后续责任 |
|---|---|
| WP04-18 | 使用原订单执行量、取消应用和迟到差异，汇总销售订单变化影响范围。 |
| WP05-27 | ECN 逐对象发布、批准边界和采购准备跟踪。 |
| WP05-36 | 以具体工作、后继修订和实际采用凭证核对逐对象后果。 |
| WP05-40 | 继任和停用对未结采购、在途及历史履约的影响。 |
| WP14-04 | 采购来料、检验入库和后继供给跨域联验。实际计划侧回流见 WP06-05，质量商业采用见 WP07-07。 |
| WP14-06 | 财务原义务、退回、纠正和结账联验。 |
| WP14-08 | 多主体撤权、迟到和提交未知按原意图恢复联验。 |
| WP14-09 | 旧写者版本共存、前滚和应用回退联验。 |

超出本次工作范围且未找到明确实施责任卡的能力包括新增商业量及改价授权、后继商业版再发行、独立远程来源的处置调度与租约、旧系统无许可漏报实收的跨库取证和补录。验收任务不承担这些缺失实现。

## 定向验证与证据

证据根为 `D:/CP6-test-artifacts/WP07-05/exec-20261220T185010Z/`。十项目清单 WP0705.slnx，Release，/m:2。按方法过滤、--no-build、--jobs 1 和单组 900 秒运行。隔离 PostgreSQL 18 使用 55471–55479。生成目录与 Git 中的独立依赖原件相同，Core 只新增 1 条迁移和 1 个不可变触发器。

| 代号与用例 | 实测内容 | 证据 |
|---|---|---|
| A · WP07_05_actual_purchase_40_cancel_60_seals_original_and_recovers_commit | 真 PR 份额与原执行、准备、建单、审批凭据采用、发行、供应确认，已收 40，未决 60。两个登记键只计一份。停止先行，封闭原 IN 与 Stock 后才允许处置，原有效 40、实收 40、在途 0、来源已处置 60。提交后丢应答查回原字节，收货关闭后迟到到货仍保留。 | pg-06 |
| B · WP07_05_arrival_first_dispute_scope_change_and_delay_are_not_quantity_shortcuts | 40 后追加实收 10，原 60 遭拒。延期按原键重放只产生一个有前驱的供应后继。变更保持 50 已收不动，转移未来 30 和 20。 | pg-06，后继分交期读回见 pg-07 |
| WP07_05_supplier_successor_disputes_held_portion_and_preserves_original_application_gate | 真实回应链新增撤回后，停止屏障下仍显示争议，不可计算余量，不生成应用或来源处置。 | pg-06 |
| WP07_05_foreign_tenant_revoked_action_and_withdrawn_supplier_cannot_apply | 真实控制器检查撤权与缺失同体，另一租户拥有同类授权也不能写。动态供应同意撤回后不应用。 | authority |
| WP07_05_second_source_failure_rolls_back_whole_application_and_stale_approval_cannot_freeze | 未批准不装屏障，原工作旧版本不能续办。第二份额失败时第一笔处置、应用和回执均回滚，按原键恢复两份。 | multi |
| C · PurchaseOrderWork.spec.ts、PurchaseOrderCommercialPanel.spec.ts | 8 个新增与 21 个原有组件用例。刷新、身份变化、同键重试、改稿换键、迟到回包、缺字段及动作隐藏。 | web-01、web-02、type-01、browser-result.json、browser-recovery.png |
| D · WP07_05_forward_preserves_sources_and_only_direct_business_roles_can_read_dispositions | 逐份原件摘要、默认授权、直接角色和撤组后失权。 | catalog-gen、catalog-gates |
| 提交截面和锁 | WP07_05_work_proof_excludes_savepoints_and_commit_after_snapshot、WP07_05_PO_and_GR_each_lock_once_in_both_orders_and_reacquire_after_savepoint。 | contracts、locks |
| 受影响回归 | 按动词和模板核对原权限，核旧取消、接收范围、供应回应后版先到、真实两批收货及原键恢复。 | contracts、gr-reg |

模拟范围限隔离测试中的上游批准、供应商、商业及外部专业输入，浏览器回放使用本地模拟接口。实际权限读取、PR 授权及执行与处置、GR、IN、库存、事务、原件、审计、出站和回执均在隔离 PostgreSQL 执行。专业证据缺失不产生最终效果。未使用真实人员或业务数据库。未执行全量、跨仓联验或生产发布。

### 发现与修订

- 首次构建的测试反序列化引用与同名命名空间冲突，已使用 RfqCommercialWire.Json 明确选定合同。
- pg-01 和 pg-02 分别发现夹具重复授权和异步返回后丢失请求主体。复用原授权并用现有专用请求访问器保持身份，未放松产品权限。
- pg-03 发现 CLOSE_CALL 的事实编号与原调用键不相同。IN 现在从已提交调用核对原键、请求及正文摘要。pg-04 发现库存封闭时误用新收货预算，改为在提交点核对原停止、原计划和无效果凭据，pg-05、pg-06 已验证。
- web-red 首轮模拟模块缺少导出，未执行用例。web-red2 的 5 条错配及缺字段断言均复现，web-01 新组件 8 条均通过。原准备单测试在异步计算摘要完成前即断言，改为等接口调用，web-02 仅复验该条。

### 结果汇总

- 十项目 Release 的最终构建为 build-08，0 错误。选定的后端方法按 TRX 名称去重 24 个均通过，无跳过。另有目录生成 1 次。pg-06 三条流程通过，pg-07 仅对新增后继文书读回断言复验 B，后继表中数量为 50、30、20，原来源份额仍只有一份。
- 页面两份组件测试合计 29 个不同用例通过。类型检查退出 0，之后只调整准备单测试的异步等待。隔离浏览器单次回放验证断线刷新后 1 次提交和 1 次查回。浏览器没有操作真实账号。
- 各隔离组均已结束，无遗留本次数据库进程标记。核对时 55471–55479 监听数为零。每组用例发现、TRX 和清理结果见各目录的 summary.json。去重清单为 verified-methods.txt，命令及分组为 commands.md。
- 当前仅交付本地候选，未推送、未开 PR 或运行 Actions，未改变台账和席位。
