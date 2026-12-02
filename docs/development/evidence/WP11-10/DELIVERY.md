# WP11-10 业务汇率冻结与 F09 同事务用途

Main · DEV-2 · CP6-EXEC · FIN-FX-01 · M。开工基线为 `386839e971ff0de0b04af7dd7f5158503147310f`。远端同卡分支及 PR 为空。13 项递归前置及拆分余卡均为 DONE，其中直接前置 WP02-10、WP02-13、WP11-09 及 WP02-13b 的交付在基线提交图中。DEV-1 在途 WP05-30 的工程偏差及 ApprovalDispatcher.cs 由其独占，双方互斥资源无交集。

## 实施前不变量

- 真实消费者在已打开的同一 PostgreSQL 外层事务内依次保存完整 ConsumerIntent、准确 FxUse、真实 ConsumerResult 和独立 Binding。事务回滚则四项均不可见。Use 只含预分配的结果身份。
- 固定完整 Scope、准确用途、业务日期、直接方向、原率版本、控制和政策及其选择摘要。提交前在共同门内重核准确选择、消费者和当前授权，旧选择返回 RATE_SELECTION_STALE。
- 原命令按完整 Scope、主体、路由和键匹配。同键同体恢复原结果，同键异体 409。经济效果按 Scope、消费者、效果键、用途唯一。换率或换命令键保留同一效果槽。
- 结果未知只按原键观察。查无原件不推定永久无效果。无真实消费者结果及 Binding 不对外报告 USED。查询缺失、跨 Scope 和不可读同体 404。
- 已冻结交易仍按原率读取，历史原字段保持且不补造 Use。未登记币种按原入口及原授权运行。纯引用保存 REFERENCE_ONLY 且无金额。数值按合同的 decimal 文本表示。
- 发布、控制、旧与新写入在相关 FX 资源上用共同门裁决。最终 fence 持至外层提交。40001 整笔重试，已知重试耗尽为 TECHNICAL_RETRY，业务拒绝回滚。
- 新迁移按对象最小授权，PUBLIC 无权。专用函数限定对象 schema 和搜索路径。真实库迁移、切换、PrimaryWriter 属于 WP14，隔离测试按 SIMULATED 证据记录。
- 页面依据当前动作、对象和字段权限；权限版本变化清缓存。写前复核可写性，原键自动查询，确定性拒绝精确清除匹配键。
- 原件 GET 采用订单查询 Owner 的读判定。资料缺失、订单不可见或查询权限撤销时对外返回同体 404，恢复授权后读取原绑定。
- 页面在发出受管订单命令前持久化原键和请求正文。明确回滚后允许原键原文重试，用户提交修改时分配新键。未知结果继续查原件，404 仍保留未知状态，成功和确定性拒绝才清除对应恢复记录。
- 应用冷启动和订单页读取恢复记录时，先核对身份戳，再使用正文。只有当前命令键、订单正文和选率仍与原提交一致，成功回执才可重置表单或切换订单。后来录入的草稿及其恢复键须保留。

## 原验收和后继

按总控 R1 裁决，本卡交付 `FIN-FX-USE/1` 提供者合同及手工 ERP 订单的端到端采用，覆盖选择原件、同事务四事实、过期及用途拒绝、纯引用、原键恢复和旧记录 raw 兼容。正向验收为回滚零 Use、旧订单原率、纯引用无金额。反向验收为过期拒换率、结果未知或缺少绑定时仅按原键恢复。原 AC F08–F12、F26 的各真实消费者验收按下文依赖边接续。原 FIN-FX-01 的 28 条验收使用 S2 R1 Markdown，相关订单工作簿的八个 R04 场景已逐项核对。

## 实现范围与消费边界

手工 ERP 订单在既有写入 Owner 中取得当前主体和部门授权。提交使用实际开户账套、已登记的部门与消费者路由、原请求正文和已观察的选率。服务在原生 PostgreSQL 可串行化事务中保存四个事实，并以真实订单的 ID、号和行版本绑定结果。汇率保留十进制原文本，旧订单列加宽到 PostgreSQL 无固定尺度的 numeric，保留原字段和历史尺度。当前手工订单保存原币金额及冻结率，使用原件标为 REFERENCE_ONLY。

结果查询同时受当前汇率历史与 ERP 订单查询权限、账套、请求主体和实际订单可见性保护。选择过期必须重新观察，回包丢失保留原命令键。没有完整绑定的事务无法提交。相同业务效果的精确重放返回原订单和原命令键。

| 动词和路径 | 权限及行为 |
|---|---|
| POST /api/fin/fx/v1/use-selections | 汇率 read、source-read、resolve，加完整账套和字段范围。生成有期限的选择原件，供交易 Owner 复核。 |
| POST /api/orders | 保留 erp-order:add、当前订单对象与字段写权。受管新订单另查汇率权限、选率、锁门和部门路由登记。通过 X-Fx-Original-Key 回传真实原键。 |
| GET /api/fin/fx/v1/order-uses/{id:guid} | 汇率 read、source-read、history 与 erp-order:query。未发现、跨 Scope、不可读统一 404。 |

## 消费者事务接入

1. 用当前认证主体的 `X-Finance-Context` 调 `POST /api/fin/fx/v1/use-selections`。传 `BaseCurrency`、`QuoteCurrency`、`BusinessDate`、`Purpose`、`RateType`、`PolicyId`，路径为 `DIRECT`（默认）。保留 `resolutionId` 及应用该选择的业务意图。提供者按租户、账套、主体和上下文保存查询、政策、Rate、Timeline、Control、发布及来源引用和精确率文本，观察有效期为十分钟，`isExecutionPermit=false`。 [FxPublicationControllerV1.cs:42](../../../../CP6.WebApi/Controllers/Erp/FxPublicationControllerV1.cs#L42) · [FxPublicationContractsV1.cs:40](../../../../CP6.Core/Services/Fin/FxPublicationContractsV1.cs#L40) · [FxPublicationOwnerV1.Resolution.cs:10](../../../../CP6.Core/Services/Fin/FxPublicationOwnerV1.Resolution.cs#L10) · [FxPublicationStoreV1.cs:102](../../../../CP6.Core/Services/Fin/FxPublicationStoreV1.cs#L102)
2. 消费者 Owner 完成当前业务授权并打开原生 PostgreSQL `Serializable` 外层事务，使用同一 `CP6Context` 和连接调用 `BeginUse`。传 `FxUseCommandV1(ContextToken, SelectionId, CommandId, EffectKey)`、受信的 `FxConsumerRouteV1(Owner, Route, Purpose)`、当前 `actor`、真实业务 `subjectKey`、目标 `currency`、交易业务日 `date`、稳定序列化的 `businessIntent` 和取消令牌。消费者路由、主体、政策和用途须在该租户账套中已启用登记。手工订单以部门为主体键、客户主数据为币种来源，外部四个头为 `X-Finance-Context`、`X-Fx-Selection`、`X-Operation-Key`、`X-Fx-Effect-Key`。 [FxPublicationOwnerV1.Use.cs:14](../../../../CP6.Core/Services/Fin/FxPublicationOwnerV1.Use.cs#L14) · [FxPublicationOwnerV1.Use.cs:72](../../../../CP6.Core/Services/Fin/FxPublicationOwnerV1.Use.cs#L72) · [OrderService.WriteOwner.cs:15](../../../../CP6.Core/Services/Erp/OrderService.WriteOwner.cs#L15) · [OrderWriteOwnerV1.cs:152](../../../../CP6.Core/Services/Erp/OrderWriteOwnerV1.cs#L152) · [OrderController.cs:325](../../../../CP6.WebApi/Controllers/Erp/OrderController.cs#L325)
3. `BeginUse` 返回 `Pending` 时，已在该事务内写入 `ConsumerIntent` 和 `FxUse`。用 `Pending.ResultId` 保存真实业务结果，保持 `Pending.Rate` 的十进制原值。`REFERENCE_ONLY` 记录用途和汇率，无换算金额。成功持久化后调用 `BindUse(pending, new FxConsumerResultV1(Id, BusinessKey, Version), ct)`，填真实预分配 ID、持久化业务键和版本。`BindUse` 复核原事务及上下文，写入 `ConsumerResult` 和 `Binding`。消费者在自己的最终授权检查后统一提交，数据库的延迟外键要求四项闭合。任何业务或技术回滚会撤销四项。 [FxPublicationOwnerV1.Use.cs:126](../../../../CP6.Core/Services/Fin/FxPublicationOwnerV1.Use.cs#L126) · [FxPublicationOwnerV1.Use.cs:155](../../../../CP6.Core/Services/Fin/FxPublicationOwnerV1.Use.cs#L155) · [OrderService.cs:291](../../../../CP6.Core/Services/Erp/OrderService.cs#L291) · [OrderWriteOwnerV1.cs:168](../../../../CP6.Core/Services/Erp/OrderWriteOwnerV1.cs#L168) · [20261202030000_FxBusinessUseV1.cs:80](../../../../CP6.Persistence.PostgreSql/Migrations/Core/20261202030000_FxBusinessUseV1.cs#L80)
4. `BeginUse` 返回 `Original` 时直接使用保存的 `OriginalCommandId`、`Result`、`UseRef`、`AmountUsage` 和 `Rate`，跳过本次业务创建和 `BindUse`。结果未知时保留原命令、效果键、选择和请求正文。先按原键查询，重试用同键同体，账套、主体、路由和业务意图一致时恢复原结果。原件检查早于选择版本复核，既有结果保持冻结率。手工订单返回 `X-Fx-Original-Key`，原件查询仅返回当前授权可见且校验完整的绑定。其他 Owner 应用自己的结果可见性规则。暂未查到原件时保留未知状态。 [FxPublicationOwnerV1.Use.cs:35](../../../../CP6.Core/Services/Fin/FxPublicationOwnerV1.Use.cs#L35) · [FxPublicationOwnerV1.Use.cs:94](../../../../CP6.Core/Services/Fin/FxPublicationOwnerV1.Use.cs#L94) · [FxPublicationOwnerV1.Use.cs:179](../../../../CP6.Core/Services/Fin/FxPublicationOwnerV1.Use.cs#L179) · [OrderService.cs:148](../../../../CP6.Core/Services/Erp/OrderService.cs#L148) · [OrderController.cs:339](../../../../CP6.WebApi/Controllers/Erp/OrderController.cs#L339)

| 信号 | 消费者处置 |
|---|---|
| `RATE_SELECTION_STALE`（412），`FX_SCOPE_STALE`（412） | 新效果提交失败。重新观察当前选择或账套范围，由交易 Owner 明确确认后再发起。 |
| `USE_PURPOSE_DENIED`、`CURRENCY_SCOPE_MISMATCH`（422） | 按真实业务用途、币种及交易日纠正输入。 |
| `FX_USE_INTENT_REQUIRED`（400，受管订单缺交易意图时 409），`ADOPTION_UNPROVEN`（缺路由登记 422，事务或真实结果不符 503） | 补齐命令、路由登记和真实结果绑定。 |
| `OPERATION_INPUT_CONFLICT`、`FX_EFFECT_CONFLICT`（409） | 保留已使用的键和原件。异体或占用的经济效果拒绝新的写入。 |
| `ORDER_WRITE_OUTCOME_UNKNOWN`、`FX_HISTORY_UNPROVEN`（503），`NOT_FOUND_OR_NOT_VISIBLE`（404） | 未知提交按原键恢复。历史完整性校验失败、缺失或不可见时无 `USED` 回执。 |
| PostgreSQL `40001`，订单重试耗尽 `TECHNICAL_RETRY`（503） | 已确认事务中止时整笔使用原命令重试。 |

错误码和恢复实现见 [FxPublicationOwnerV1.Use.cs:80](../../../../CP6.Core/Services/Fin/FxPublicationOwnerV1.Use.cs#L80) · [FxPublicationOwnerV1.Use.cs:193](../../../../CP6.Core/Services/Fin/FxPublicationOwnerV1.Use.cs#L193) · [OrderService.WriteOwner.cs:28](../../../../CP6.Core/Services/Erp/OrderService.WriteOwner.cs#L28) · [OrderWriteOwnerV1.cs:81](../../../../CP6.Core/Services/Erp/OrderWriteOwnerV1.cs#L81) · [OrderWriteOwnerV1.cs:195](../../../../CP6.Core/Services/Erp/OrderWriteOwnerV1.cs#L195) · [EngineeringIterationService.cs:176](../../../../CP6.Core/Services/Plm/EngineeringIterationService.cs#L176)。

## 下游采用与剩余出口

箭头从采用方指向其前置。依赖边出处均为 `task-definitions.json` 的 `dependencies`，采用方在各自业务入口固定所用的提供者版本及原件。

| 路径 | 各下游卡的实际采用及依赖边 |
|---|---|
| 估算 | WP04-07 在估算草稿中固定专业只读汇率来源及准确版本，明确标记本地假设。本卡参加者支持 `REFERENCE_ONLY`。后续实际换算采用需先交付 `CONVERT` 提供者合同和精确换算金额原件。 [WP04-07 → WP11-10](../../task-definitions.json#L5389) · [WP04-07 TASK_DELIVERY](../../task-definitions.json#L5446) |
| 正式报价及 C03 报价转订单 | 将**商业 Owner 认可的选率原件**登记为 WP04-10／11／12 的输入。WP04-10 在正式报价版本保全依据，WP04-11 以接受版本固定依据，WP04-12 在 C03 同事务销售草稿明确沿用报价率或按交易业务日采用新选择，并绑定真实结果。WP04-14 承接实际销售草稿入口。 [WP04-10 → WP11-10](../../task-definitions.json#L5647) · [WP04-11 → WP04-10](../../task-definitions.json#L5743) · [WP04-12 → WP04-11、WP04-14](../../task-definitions.json#L5828-L5829) · [WP04-14 → WP11-10](../../task-definitions.json#L6023) |
| RFQ 及 PO | WP07-03 保留供应报价及选择依据，WP07-04 在 PO 最终门冻结精确原件并绑定真实订单。WP07-04 对「真实供应商资格与币种税费/FX资料最终采用」的 `TASK_DELIVERY` 条款为「提供者先交付，消费者固定已交付准确版本」。 [WP07-03 → WP11-10](../../task-definitions.json#L13470) · [WP07-04 → WP07-03、WP11-10](../../task-definitions.json#L13551-L13553) · [WP07-04 TASK_DELIVERY](../../task-definitions.json#L13604-L13611) |
| PO → MATCH → AP | WP07-14 提供完整 MATCH 原件和 Admission。WP11-18 在 AP 同事务采用实际 PO／GR／MATCH 来源及准确率，WP11-19 以完整 Manifest 向 GL 应用。 [WP07-14 → WP07-07](../../task-definitions.json#L14398) · [WP07-07 → WP07-06](../../task-definitions.json#L13804) · [WP07-06 → WP07-04](../../task-definitions.json#L13728) · [WP11-18 → WP07-14、WP11-10](../../task-definitions.json#L22804-L22806) · [WP11-19 → WP11-16、WP11-18](../../task-definitions.json#L22885-L22886) |
| 独立付款及 AP 核销 | WP11-20／21 采用出款及方式证据和实际业务率，WP11-22 保留发票与付款各自的原件、五组成金额和原键恢复。 [WP11-20 → WP11-19](../../task-definitions.json#L22959) · [WP11-21 → WP11-20](../../task-definitions.json#L23059) · [WP11-22 → WP11-16、WP11-21](../../task-definitions.json#L23140-L23141) |
| AR 义务、收款及核销 | WP11-26 保全计费义务切片及汇率谱系，WP11-27 保全收入应用，WP11-28／29 固定真实收款及清算原件，WP11-30 采用各款票率完成整批核销，WP11-34 用真实历史对账。 [WP11-26 → WP11-10](../../task-definitions.json#L23460) · [WP11-27 → WP11-16、WP11-26](../../task-definitions.json#L23560-L23561) · [WP11-28 → WP11-27](../../task-definitions.json#L23640) · [WP11-29 → WP11-16、WP11-28](../../task-definitions.json#L23745-L23746) · [WP11-30 → WP11-29](../../task-definitions.json#L23833) · [WP11-34 → WP11-27、WP11-30](../../task-definitions.json#L24178-L24179) |
| GL | WP11-14 采用准确 FX 来源及手工草稿，WP11-15 固定审批应用，WP11-16 保全实际入账与 Completion。 [WP11-14 → WP11-10](../../task-definitions.json#L22491) · [WP11-15 → WP11-14](../../task-definitions.json#L22562) · [WP11-16 → WP11-15](../../task-definitions.json#L22644) |
| 制造成本 | WP11-39 固定成本费率、标准 Basis 和币种来源版本。 [WP11-39 → WP11-10](../../task-definitions.json#L24605) |
| 重估及次期镜像 | WP11-46 采用真实历史敞口、批准的 closing rate 和真实 GL 原结果，WP11-47 依据准确原期结果形成次期镜像。 [WP11-46 → WP11-10、WP11-16、WP11-34](../../task-definitions.json#L25179-L25182) · [WP11-47 → WP11-46](../../task-definitions.json#L25272) |
| 旧写者与应用回退 | WP14-09 在独占副本验证旧写者兼容、切换与回退。真实环境迁移、切换和 PrimaryWriter 采用按 WP14 单独授权。 [WP14-09 → WP11-10](../../task-definitions.json#L32149) |

工程审批回调的剩余出口由总控按席位协调。`Main:engineering-deviation` 和 `ApprovalDispatcher.cs` 由 DEV-1 的 WP05-30 独占。

## 原验收逐项映射

原始目录 FIN-FX-01 的 28 项与 S2 R1 主文 886–913 行对应。F01–F07、F25 的原验收历史采用见 WP11-09 DELIVERY。下表的消费者依赖链用上节对应行的出处，重估与镜像分别用 [WP11-46 → WP11-10](../../task-definitions.json#L25179) 和 [WP11-47 → WP11-46](../../task-definitions.json#L25272)。

| 原 AC | 本卡证据或剩余出口 |
|---|---|
| F08 | 手工订单拒报价用途选率。正式报价、转订单实际规则仍需 WP04-10、WP04-11、WP04-12。 |
| F09 | 手工订单四事实同事务。采购、应付和应收结果按 PO、MATCH→AP 和 AR 行的依赖链接续。 |
| F10 | 订单入口使用真实事务对象和登记用途。其余真实注册和范围复核按各下游采用行完成。 |
| F11 | 手工订单已验证同效果复用精确结果、另键换率冲突及未知提交恢复。C03／销售草稿由 WP04-12／14，PO 由 WP07-04，AP／付款核销由 WP11-18／19／22，AR／收款核销由 WP11-26／27／29／30，GL 与重估由 WP11-14／16／46 按各自依赖链接续同效果重试、另键换率拒绝和原键核对。跨域恢复专项由 [WP14-08 → WP11-10](../../task-definitions.json#L31739) 承接。 |
| F12 | 手工订单保全原率与历史 raw。C03／销售草稿由 WP04-12／14，PO→MATCH→AP 由 WP07-04／14 和 WP11-18／19，应收由 WP11-26／27，收付核销由 WP11-22／29／30，GL／重估由 WP11-14／16／46 沿上表依赖链接续率改版或停用后历史 `UseRef` 与金额的保全，新业务按当前专业门复核。旧写者兼容按 [WP14-09 → WP11-10](../../task-definitions.json#L32149) 验收。 |
| F13 | WP11-46，历史 as-of 实际敞口。 |
| F14 | WP11-46，应付有符号估值与分录。 |
| F15 | WP11-46，应收及贷项符号。 |
| F16 | WP11-46，真实账面金额与前次估值。 |
| F17 | WP11-46，完整计划和缺项阻断。 |
| F18 | WP11-46，空敞口、零差及残差。 |
| F19 | WP11-47，准确次期镜像和原期履行。 |
| F20 | WP11-47，镜像政策下三轴证据。 |
| F21 | WP11-46，按是否已过账选择修订或独立更正。 |
| F22 | WP11-46，准确匹配 GL 原结果。 |
| F23 | WP11-46，GL 回包丢失后的原键恢复与应用。 |
| F24 | WP11-47，跨期正确和错误日期的镜像。 |
| F26 | 手工订单受管币种旧入口拒绝旁路。所有消费者写者覆盖及业务效果竞争还需上表接续，迁移回退及环境切换在 WP14-09。 |
| F27 | WP11-46，必需 BANK 敞口和历史全量。 |
| F28 | WP11-47，跨周期防重和非冲销策略。 |

必需修订 OPS-IF-021-POS、OPS-IF-021-NEG 归 WP11-47。OPS-IF-022-POS、OPS-IF-022-NEG 中 FX 历史敞口归 WP11-46。各项运行状态随对应真实 Owner 的验收登记。


## 验证原件

本地用 .NET SDK 10.0.404 Release、Windows、仅回环的 PostgreSQL 18.6、Node 20.19.0。财务政策、交易主体和数据库均为 SIMULATED。主线对照固定提交 `386839e9`，树 `050eb59fcd75499792500de079037ced1bdb2d69`。前滚原件逐条匹配 FIN-FX-01 的 28 项及订单工作簿的 8 项。[原 AC 校验](<D:/CP6-test-artifacts/WP11-10/exec-20261202T022851Z/original-acceptance-index.json>)

| 正反验收 | 本轮执行证据 |
|---|---|
| 业务回滚、历史原率、纯引用 | `Fx_use_order_keeps_frozen_original_replays_and_rejects_stale_selection` 通过。实际订单保存失败及三次 40001 耗尽均保留原件计数。发布后继后原结果和 12 位小数汇率可精确回读，AmountUsage 为 REFERENCE_ONLY。 |
| 过期选率与用途隔离 | 同一用例通过。报价选择用于订单返回 USE_PURPOSE_DENIED，旧选择用于新效果返回 RATE_SELECTION_STALE。同键异体、异键同效果换率冲突，精确原效果重放返回原命令键。 |
| 结果不完整或未发现 | 同一用例通过。持久化未完整绑定不能提交，未命中与不可读同体 404。 |
| COMMIT 已落库且回包丢失 | R1 新增用例在真实 PostgreSQL COMMIT 后用 EF `TransactionCommittedAsync` 注入异常，首次调用返回 `ORDER_WRITE_OUTCOME_UNKNOWN`。重试前由独立连接确认 Use 与订单已提交。同原键的 HTTP 重试回传原键与原订单，Use 原件、订单 ID 和 12 位小数冻结率一致，订单及 Use 数量保持原提交后的值。 [FxUsePostgreSqlTests.cs:186](../../../../CP6.Tests/Erp/FxUsePostgreSqlTests.cs#L186) · [OrderPriceCorrectionRacesPostgreSqlTests.cs:141](../../../../CP6.Tests/Erp/OrderPriceCorrectionRacesPostgreSqlTests.cs#L141) |
| 选择观察与最小授权 | `Fx_use_selection_preserves_exact_rate_without_creating_a_use` 和 `Fx_use_forward_preserves_raw_orders_and_grants_only_use_operations_to_business_login` 通过。观察零 Use。前滚保持旧字段文本，非 Owner 登录执行专用门并核对原件 INSERT 权限，专业来源保持只读。 |

| 轮次与源码树 | 通过／失败／跳过 | 原件 | SHA-256 |
|---|---|---|---|
| 唯一后端范围回归 · `b03b4e9ef65aa40e47fa099ed99fe8552be219f2` | 194／3／1，本卡 3／0／0 | [final-dotnet.trx](<D:/CP6-test-artifacts/WP11-10/exec-20261202T022851Z/final-dotnet.trx>) | `325f70e358f962b5b3f9eac135018bbafc7bc6460eb6e3f369bd780a37659b41` |
| 固定主线一次对照 · `050eb59fcd75499792500de079037ced1bdb2d69` | 1／4／0，名称过滤带入 PlanPub、Oawf 两个同名反射测试 | [main-counterexample.trx](<D:/CP6-test-artifacts/WP11-10/exec-20261202T022851Z/main-counterexample.trx>) | `088689f2c8875d952b37493fe943cb520f68e8ddc67107b589bfab61eb5e046b` |
| 反射修正及 C03 旧调用方 · `ae4a58db49dcf746621c5774e53c1535fd0a055a` | 19／1／0，其中 C03 旧调用方 11／0／0 | [verify-r1.trx](<D:/CP6-test-artifacts/WP11-10/exec-20261202T022851Z/verify-r1.trx>) | `dfd99f2d01d7fa953469d9443bbb4aff05e71aa2a7934ad020475a6aaed68324` |
| 价格恢复独立库修正 · `4bc73a4ef686aa342330817716f930caddf1fd77` | 1／0／0 | [verify-price.trx](<D:/CP6-test-artifacts/WP11-10/exec-20261202T022851Z/verify-price.trx>) | `bfa29587e0afd5cdcceceb4d84dfd791de313ef9fabb9f00b59304590a113203` |
| GL 浏览器补跑 · `ae4a58db49dcf746621c5774e53c1535fd0a055a` | 1／0／0，补足范围回归中唯一跳过项 | [gl-browser.trx](<D:/CP6-test-artifacts/WP11-10/exec-20261202T022851Z/gl-browser.trx>) | `355ed67acb66aa7b3926780d5c70d6bb771563d1d4e8659dfcbc5bc36d441ddb` |
| 前端定向 · `a417980e9d1bbeb2a21b0a8c45076219d51c96df` | 31／0／0 | [target-web.json](<D:/CP6-test-artifacts/WP11-10/exec-20261202T022851Z/target-web.json>) | `e6f369ca801f0216a012e707bde449680400799294273f2017c7a42ef18ea77e` |
| R1 PostgreSQL 定向一次 · `d73c81948d246495bf0d2ed1a83377ade58dc056` | 4／0／0，新增恢复用例 1／0／0 | [wp11-10-r1.trx](<D:/CP6-test-artifacts/WP11-10/exec-20261202T042928Z-r1/wp11-10-r1.trx>) | `7927899d9a8d66e3325d361c6ba8268995ca8c3a1b19abd6ee0d9f95484025db` |

R1 只更新恢复测试和本报告，验证沿用既有全量及基线对照原件。R1 定向测试的源码树与交付树仅相差本报告。

后端范围回归覆盖汇率发布和旧入口、重估、专业财务主数据、订单写入及直接调用方。两次针对性修正只更动测试，后端产品输入与范围回归相同。三项失败的实际处置如下。

- `CurrencyPolicy_forward_migration_preserves_existing_codes_max_menu_ID_and_requires_explicit_grants` 的 42703 和 AuditAtUtc 缺列在固定主线同例复现，记 PRE_EXISTING。
- `EveryMutatingAction_IsGuarded_WithConventionalKeyOrExemption` 初测 20 条，第 20 条是新增 POST 消费选率路由的非常规动作键。仅为 `POST /api/fin/fx/v1/use-selections` 登记 resolve 键，修正后 19 条与固定主线错误正文逐字符一致。
- `Price_recovery_catalog_registration_requires_explicit_current_grant_before_HTTP_read_and_close` 主线隔离对照通过。候选组合中共享库已有临时锚点 32720，正式锚点 209 播种遇到唯一键冲突。该用例改用独立库后定向通过，保留所有原断言。

后端与前端验证顺序执行。验证差异按源码树核对。[汇总及对照](<D:/CP6-test-artifacts/WP11-10/exec-20261202T022851Z/validation-summary.json>)

## R2 复核修正

| 修正 | 验收证据 |
|---|---|
| 原件查询参加既有账套事务，调用普通订单详情的当前动作、字段、订单头和明细读判定，并沿用其最终复核。订单不可见与原件缺失仍为同体 404。 | PG 用例在有角色查询授权时停用菜单、撤销查询动作定义。两种情况下的原件存在与缺失共四个回应，与缺失原件的 404 响应正文逐字节比较，并在恢复后读回同一原件。 [OrderReadOwnerV1.cs:103](../../../../CP6.Core/Services/Erp/OrderReadOwnerV1.cs#L103) · [FxPublicationOwnerV1.Use.cs:35](../../../../CP6.Core/Services/Fin/FxPublicationOwnerV1.Use.cs#L35) · [FxUseOrderReadPostgreSqlTests.cs:12](../../../../CP6.Tests/Erp/FxUseOrderReadPostgreSqlTests.cs#L12) |
| 页面在发送前保存命令键、效果键和完整请求正文，仅在收到明确的 `503 TECHNICAL_RETRY` 后提供按原键重试。提交已修改的正文或选率用新键。网络失败、其他 5xx 或统一 404 保留恢复记录，明确成功或确定性拒绝才清除对应记录。身份切换按会话规则清理原身份数据。 | PG 用例在同一请求的三次事务中触发真实 `40001`，检查零新增订单及 Use，按原键原文重试后各增加一条。页面用例覆盖刷新、在途请求期间重新进入、修改、重试与结果未知。 [FxUsePostgreSqlTests.cs:270](../../../../CP6.Tests/Erp/FxUsePostgreSqlTests.cs#L270) · [OrderEntryView.vue:144](../../../../cp6.web/src/views/erp/OrderEntryView.vue#L144) · [OrderEntryView.vue:363](../../../../cp6.web/src/views/erp/OrderEntryView.vue#L363) · [OrderReadOwner.spec.ts:63](../../../../cp6.web/src/views/erp/OrderReadOwner.spec.ts#L63) |
| 订单页通过现有 i18n 显示错误码所对应的原因。409 由页面提示，过期选率、用途拒绝等显示在订单表单。 | 页面用例覆盖受管币种缺少选择的 409、其他 FX 409、412 和 422，另复跑总控原版 409 探针。 [OrderEntryView.vue:345](../../../../cp6.web/src/views/erp/OrderEntryView.vue#L345) · [OrderEntryView.vue:431](../../../../cp6.web/src/views/erp/OrderEntryView.vue#L431) · [OrderReadOwner.spec.ts:212](../../../../cp6.web/src/views/erp/OrderReadOwner.spec.ts#L212) |

| R2 验证组与测试源码树 | 通过／失败／跳过 | 证据 |
|---|---|---|
| PostgreSQL 定向、ERP 反射、总控 PG 探针 · `823c1b5af1bebf6c147311d260fdc5a2f0777138` | 定向 6／0／0，含新增 2 例。反射 8／1／0。原版探针 2／0／0。 | SHA-256 `29310798933d95d7a9db58f534fa740b2edf89fbb4414b77bccf20427ab27eca`。[r2-pg.trx](<D:/CP6-test-artifacts/WP11-10/exec-20261202T051008Z-r2/r2-pg.trx>) |
| 订单页及相关组件、总控 409 探针 · `57c336d90c210c57726418903ed22ef46f085cfd` | 46／0／0，含 14 个新增组件用例和 1 个原版探针。 | SHA-256 `5e6f246f7d41d9f5df464c7bd77d9dc4c18c7e94ac884629eb56a013d07a6f80`。[r2-web.json](<D:/CP6-test-artifacts/WP11-10/exec-20261202T051008Z-r2/r2-web.json>) |

反射组的唯一失败是主线已有的 19 条动作命名差异，异常正文逐字符一致，记为 `PRE_EXISTING`。两份总控探针按原件字节临时加入验证。PG 探针覆盖并发同效果去重和跨主体、账套、租户的同体 404，页面探针核对 409 提示。恢复重试沿用服务端原有的已确认回滚语义。R2 各组执行一次，沿用既有全量和基线原件。后端测试树到交付树只相差前端和本报告，前端测试树到交付树只相差本报告。 [分组证据](<D:/CP6-test-artifacts/WP11-10/exec-20261202T051008Z-r2/r2-results.json>)

## R3 订单汇率恢复记录

| 修正 | 组件验收 |
|---|---|
| 首次进入应用和订单页时核对当前身份，删除属于其他身份的订单汇率记录。提交及确认回滚时同时保存身份戳。R1 定位器和 R2 正文的旧键已含完整身份戳，只有键与当前身份相同时才补记。[身份校验](../../../../cp6.web/src/auth/identity.ts#L25) · [冷启动入口](../../../../cp6.web/src/auth/AuthenticationBoundary.vue#L28) · [写入身份戳](../../../../cp6.web/src/views/erp/OrderEntryView.vue#L210) | 模拟应用关闭期间另一标签换身份，核对旧键和错放在当前键下的旧正文均已清除。相同身份冷启动保留原键原文重试，其他业务会话记录保留。[跨身份冷启动](../../../../cp6.web/src/views/erp/OrderReadOwner.spec.ts#L213) · [旧版同身份重试](../../../../cp6.web/src/views/erp/OrderReadOwner.spec.ts#L241) |
| 当前草稿保有自己的提交键。POST 回执和原件查询回执均按原键清理，表单更新还要求正文和选率与提交时一致。重新录入的草稿只收到成功提示，回执带有可读单号时显示原单号。[草稿所属提交](../../../../cp6.web/src/stores/order.ts#L66) · [表单匹配](../../../../cp6.web/src/views/erp/OrderEntryView.vue#L197) · [原键清理](../../../../cp6.web/src/views/erp/OrderEntryView.vue#L216) | 挂起旧 POST，清空并重进订单页。分别核对有无详情、同键内容修改、同内容另起草稿，以及新草稿已获得新恢复键时的迟到回包。原草稿仍匹配时沿用原成功流程。[新旧键并存的回包顺序](../../../../cp6.web/src/views/erp/OrderReadOwner.spec.ts#L289) · [原草稿成功](../../../../cp6.web/src/views/erp/OrderReadOwner.spec.ts#L335) · [编辑与另起草稿](../../../../cp6.web/src/views/erp/OrderReadOwner.spec.ts#L359) |

Vitest 4.1.11、Node 20.19.0、jsdom，身份、权限、订单和 API 回包使用模拟数据。测试源码树为 `dc4c2ba964f4e81c305efcf26caa9ddc09f3417d`，前端子树为 `fcac235e6d31386c78f074edefa75adf320a3f21`。五组各执行一次，订单页 39、订单取消 4、汇率组件 12、认证启动 25、同构探针 2，共 82 通过、0 失败、0 跳过。交付树相对测试树仅更新本报告。后端与全量验证沿用前轮原件。[Vitest 原件](<D:/CP6-test-artifacts/WP11-10/exec-20261202T060138Z-r3/r3-web.json>)（SHA-256 `a79ceee224504d7cef6371ca3916832471449929e9a8b28d97a35707eb5ef21a`） · [分组与用例](<D:/CP6-test-artifacts/WP11-10/exec-20261202T060138Z-r3/r3-results.json>)

总控 R2 回执第 2 项登记了身份与草稿的静态复现步骤。该目录内的 Vitest 源文件覆盖 409 提示。本轮据回执独立重建两例，将探针加入隔离快照，分别从仪表盘冷启动和订单页清空、重进、迟到回包的路径验证。[总控 R2 回执](<D:/CP6-test-artifacts/WP11-10/coord-verify-r2-20261202T053235Z/RECEIPT.md>) · [同构探针源码](<D:/CP6-test-artifacts/WP11-10/exec-20261202T060138Z-r3/CoordR2Recovery.spec.ts>)（SHA-256 `e04ebf4d12a1c489c29de4aa79dee98d21cdb08357eee5e27d9a1e1c90dab344`）

## R4 清空和替换草稿的入口

实施前确认三个不变量。

- 整单清空、重置或载入后，提交键和所选汇率随旧草稿一同失效。即使重新录入逐字节相同的正文，旧成功回执也只能提示原单已保存。
- 清空草稿与处置待确认的请求是两个动作。未取得确定结果前保留原恢复记录，新记录一旦写入，旧回执只能按自己的命令键清理。
- 原草稿未经替换且仍与冻结正文、选率和命令键匹配时，沿用已有成功流程。确认框取消和同身份切换步骤都保留原草稿。

订单 store 持有选率和草稿提交键。清空或替换时同步解除绑定并递增草稿版本。保存前的信用检查按开始时的版本复核，自动回填只用于首次打开的空草稿或仍属于原命令的草稿。恢复记录继续由页面按身份和原命令键处置。[统一失效](../../../../cp6.web/src/stores/order.ts#L71) · [页面选率绑定](../../../../cp6.web/src/views/erp/OrderEntryView.vue#L112) · [自动回填](../../../../cp6.web/src/views/erp/OrderEntryView.vue#L243) · [发送前复核](../../../../cp6.web/src/views/erp/OrderEntryView.vue#L392)

| 入口 | 提交键、选率与迟到回执 | 验收依据 |
|---|---|---|
| 第一步明细工具栏清空 | 确认后调用 `clearForm()`，在重建正文前解除绑定。取消确认时原表单仍可接收回执。 | [实际按钮及确认](../../../../cp6.web/src/views/erp/order/Step1HeaderAndDetails.vue#L84) · [清空实现](../../../../cp6.web/src/stores/order.ts#L216) · [同正文两种回包](../../../../cp6.web/src/views/erp/OrderDraftReplacement.spec.ts#L108) · [新记录逐字节保留](../../../../cp6.web/src/views/erp/OrderDraftReplacement.spec.ts#L127) · [取消清空](../../../../cp6.web/src/views/erp/OrderDraftReplacement.spec.ts#L159) |
| 页脚清空、搜索区新建 | 页脚确认后、新建按钮点击后递增页面代次，均经 `reset() → clearForm()` 解除绑定。取消页脚确认会直接返回。 | [页脚清空](../../../../cp6.web/src/views/erp/OrderEntryView.vue#L483) · [新建](../../../../cp6.web/src/views/erp/OrderEntryView.vue#L309) · [重置](../../../../cp6.web/src/stores/order.ts#L147) · [页脚清空重进用例](../../../../cp6.web/src/views/erp/OrderReadOwner.spec.ts#L261) |
| 按订单号或手配号载入 | 两种查法共享 `onLoad`。确认替换后先重置，读回成功再用 `loadFromDto` 替换。取消确认保留当前正文，过期响应经过代次和身份复核。 | [载入入口](../../../../cp6.web/src/views/erp/OrderEntryView.vue#L285) · [载入 DTO](../../../../cp6.web/src/stores/order.ts#L127) · [拒读、新建和取消](../../../../cp6.web/src/views/erp/OrderReadOwner.spec.ts#L475) |
| 新建／编辑／删除／查看的模式切换 | 实际改变操作模式时解除绑定，切回新建也不能重新取得原键。重复选择当前模式保留原草稿。 | [模式控件](../../../../cp6.web/src/views/erp/OrderEntryView.vue#L16) · [模式设置](../../../../cp6.web/src/stores/order.ts#L117) · [真实控件往返](../../../../cp6.web/src/views/erp/OrderDraftReplacement.spec.ts#L172) |
| 第一步整批引入部材 | 用 store 的明细集合 setter 替换全部明细，即使引入后正文完全相同也会解除绑定。无匹配行或查询失败时没有替换。 | [整批引入](../../../../cp6.web/src/views/erp/order/Step1HeaderAndDetails.vue#L283) · [集合替换](../../../../cp6.web/src/stores/order.ts#L79) · [相同明细重引入](../../../../cp6.web/src/views/erp/OrderDraftReplacement.spec.ts#L189) |
| 行复制、增删、移动及各步骤字段编辑 | 复制仅追加一个新行号。增删、排序和字段编辑作用于当前订单。正文有差异时回执只能提示。第二步编辑当前明细，第三步引入工程或材料也只改选中行。若局部编辑恢复到完全相同的正文，仍是同一份未替换草稿。 | [工具栏行操作](../../../../cp6.web/src/views/erp/order/Step1HeaderAndDetails.vue#L79) · [行复制](../../../../cp6.web/src/stores/order.ts#L201) · [明细编辑](../../../../cp6.web/src/views/erp/order/Step2BasicInfo.vue#L145) · [工程和材料引入](../../../../cp6.web/src/views/erp/order/Step3ProcessInfo.vue#L219) · [真实复制按钮](../../../../cp6.web/src/views/erp/OrderDraftReplacement.spec.ts#L204) |
| 提交、原件查询与已知回滚恢复 | 保存或查询成功时先按原键清记录，只有匹配原草稿才会载入结果、转查看或重置。信用检查期间发生替换会终止旧保存。收到确认回滚时，已主动清空的草稿也不会被自动回填。 | [原件事件](../../../../cp6.web/src/views/erp/OrderEntryView.vue#L163) · [成功分支](../../../../cp6.web/src/views/erp/OrderEntryView.vue#L415) · [保存前清空](../../../../cp6.web/src/views/erp/OrderDraftReplacement.spec.ts#L217) · [迟到回滚](../../../../cp6.web/src/views/erp/OrderDraftReplacement.spec.ts#L232) |
| 删除、取消订单与放弃确认 | 删除成功走 `reset()`，取消删除或信用确认直接返回。列表的业务取消只处理已选单号并刷新列表，不持有录入页 store。 | [删除确认与重置](../../../../cp6.web/src/views/erp/OrderEntryView.vue#L464) · [信用确认](../../../../cp6.web/src/views/erp/OrderEntryView.vue#L384) · [业务取消](../../../../cp6.web/src/views/erp/OrderCancelDialog.vue#L197) · [列表刷新](../../../../cp6.web/src/views/erp/OrderListView.vue#L122) · [删除迟到用例](../../../../cp6.web/src/views/erp/OrderReadOwner.spec.ts#L523) |
| 步骤切换、路由离开及身份切换 | 上下步只改步骤。普通订单页和独立窗使用同一组件，卸载递增页面代次并移除监听。同身份重进保留同一草稿，新草稿必须重新取得提交键。跨身份由 store 重置。 | [步骤切换](../../../../cp6.web/src/stores/order.ts#L122) · [普通路由](../../../../cp6.web/src/router/index.ts#L137) · [独立窗](../../../../cp6.web/src/router/index.ts#L312) · [卸载](../../../../cp6.web/src/views/erp/OrderEntryView.vue#L126) · [身份切换](../../../../cp6.web/src/stores/order.ts#L48) · [未替换草稿重进](../../../../cp6.web/src/views/erp/OrderReadOwner.spec.ts#L335) |

R4 使用 Node 20.19.0、Vitest 4.1.11、Element Plus 2.13.6 和 jsdom。九个新用例挂载订单录入页及真实第一步组件，从表单输入、明细按钮和确认框驱动流程，模拟身份、权限及 API 回包。迟到成功用例比较完整的序列化正文。新草稿已提交时还比较恢复记录全文、命令键和效果键。

| 轮次 | 通过／失败／跳过 | 测试源码树与原件 |
|---|---|---|
| 指定组件组与两份总控探针 | 92／0／0。订单读取与恢复 39、订单取消 4、真实草稿入口 9、认证启动 25、汇率组件 12、R3 探针 2、R2 探针 1。 | 源码树 `23d0e8369e813a9aa31dfa00c5003a4d9ba992b2`。SHA-256 `1d7eca4284021bb8c1c3b839113b1b0da255e92a75a6fcace2dee3f147cc8916`。[Vitest 原件](<D:/CP6-test-artifacts/WP11-10/exec-20261202T062933Z-r4/r4-web.json>) |
| 差异审查后的一次定向复验 | 50／0／0。订单读取与恢复 39、真实草稿入口 9、R3 探针 2。 | 源码树 `388ffd28f6732fb90dce4a4761d8d50ac38075a9`，与交付树仅相差本报告。SHA-256 `a7e9b34cc9f1a459690600631306e06466142c4d5bc65c249712893d4a5a2daa`。[复验原件](<D:/CP6-test-artifacts/WP11-10/exec-20261202T062933Z-r4/r4-recheck.json>) |

复验前将身份切换、新建和页脚清空三个入口原有的显式清理语句恢复为 R3 原文。其余首轮组件结果沿用，独立用例共 92 项。前端探针与总控 R3、R2 目录的原件分别逐字节核对，SHA-256 为 `e04ebf4d12a1c489c29de4aa79dee98d21cdb08357eee5e27d9a1e1c90dab344` 和 `f908fc5fdb9ef667dd25a41f57e7c2186315c37c7c4de16ab365cef6f448997d`。服务端沿用 R2 的 PostgreSQL 原件，R4 仅执行上述 Vitest。[R3 身份与草稿探针](<D:/CP6-test-artifacts/WP11-10/exec-20261202T062933Z-r4/CoordR2Recovery.spec.ts>) · [R2 拒绝提示探针](<D:/CP6-test-artifacts/WP11-10/exec-20261202T062933Z-r4/CoordFxFeedback.spec.ts>) · [分组与用例](<D:/CP6-test-artifacts/WP11-10/exec-20261202T062933Z-r4/r4-results.json>)

## 前端范围回归与复验

唯一全量 Vitest 在 `a417980e9d1bbeb2a21b0a8c45076219d51c96df` 上执行，3837 通过、6 断言失败、0 跳过，另有 StockQcOwner 文件加载错误。SHA-256 为 `0254371c78f2f5c7a5ffaa629fdd6b0d608d3fd3f6dc5adb7d8986716f482bb8`。[全量原件](<D:/CP6-test-artifacts/WP11-10/exec-20261202T022851Z/final-web.json>)

固定主线一次对照覆盖 4 个失败文件，33 通过、3 失败，另有同样的 StockQcOwner 文件加载错误。main.spec.ts 两例、SpaceHomeView.spec.ts 一例与全量中同例同错误，记 PRE_EXISTING。对照原件 SHA-256 为 `c996dda406d78886b45b877cb96e1d6ca4bf99f715ec22d31cd2a9e3c5a2b7b6`。[主线原件](<D:/CP6-test-artifacts/WP11-10/exec-20261202T022851Z/main-web.json>)

- 启动测试的前两项分别运行约 15.5 秒和 5.0 秒，达到原定超时。第三项随即在卸载期间报 DOM 片段错误。主线隔离对照三项均通过。已将这组冷启动测试的预算设为 60 秒，保留断言。最终产品树 `37dd9258c383ba1c26137ed8e0fad46a82f73c57` 上启动文件定向 25／0／0。此轮仍按定向负载执行。SHA-256 `22132ce5f748c4a954ea6f429e419cca4c76a56e466bc840af6eae8da8ef3b39`。[启动复验](<D:/CP6-test-artifacts/WP11-10/exec-20261202T022851Z/verify-startup-web.json>)
- `vue-tsc --build --force` 初测发现订单选率剪贴内容拆解后有 5 个未收窄的可空元素诊断。逐字段检查输入类型后，`0310791a61159163755201adb0313a458cb96133` 上 Vue 类型检查、Vite 构建均退出 0，受影响组件 31／0／0。之后只有启动测试夹具改变，前端产品输入相同。定向 SHA-256 `ef6d0d613b03560c2b35e354918489bc514191a80b9b7a05071eefffd282f86a`。[页面复验](<D:/CP6-test-artifacts/WP11-10/exec-20261202T022851Z/verify-web.json>) · [前端对照汇总](<D:/CP6-test-artifacts/WP11-10/exec-20261202T022851Z/frontend-comparison.json>)

## 本地交接

本地分支 `codex/wp11-10` 交付 FxUse 提供者合同及手工 ERP 订单的真实采用，含前滚迁移 `20261202030000_FxBusinessUseV1`。估算、报价、采购、财务和重估由各下游卡按上表在真实入口固定提供者合同并完成本域采用。总控已复核 R4 候选，DEV-2 保留原任务分支办理同 PR 台账。 [首次执行交接](<D:/CP6-test-artifacts/WP11-10/exec-20261202T022851Z/handoff.json>) · [R1 交接原件](<D:/CP6-test-artifacts/WP11-10/exec-20261202T042928Z-r1/handoff.json>) · [R2 交接原件](<D:/CP6-test-artifacts/WP11-10/exec-20261202T051008Z-r2/handoff.json>) · [R3 交接原件](<D:/CP6-test-artifacts/WP11-10/exec-20261202T060138Z-r3/handoff.json>) · [R4 交接原件](<D:/CP6-test-artifacts/WP11-10/exec-20261202T062933Z-r4/handoff.json>)

## 总控裁决与独立复核

首轮执行报 BLOCKED。总控按 WP07-04 TASK_DELIVERY 的提供者先交付条款改判为可复核，卡级验收为 FIN-FX-USE/1 提供者和手工 ERP 订单的端到端采用。估算、报价／C03、PO→MATCH→AP、FIN 收付／GL、制造成本与重估由下游采用，包括 WP04-07／10／14、WP07-03／04、WP11-14／18／26／39／46。 [WP07-04 TASK_DELIVERY](../../task-definitions.json#L13604-L13611) · [总控 R1 裁决原件](<D:/CP6-test-artifacts/WP11-10/WP11-10-DECISION-R1-CARD-20261202.md>)

| 总控复核轮次 | 结论 | 原件 |
|---|---|---|
| 第 1 轮 · c1ad0f72 | **FAIL**。原件 GET 的当前订单读权裁决过宽。503 确认回滚后无法按原键原文重试，409 缺提示，剩余出口遗漏 WP04-07。 | [coord-verify-20261202T044613Z](<D:/CP6-test-artifacts/WP11-10/coord-verify-20261202T044613Z/RECEIPT.md>) |
| 第 2 轮 · 5bdf5afd | **FAIL**。原件读权、503 原键原文重试与拒绝提示通过。冷启动仍保留旧身份的恢复正文，迟到成功可清空重新进入后录入的新草稿。 | [coord-verify-r2-20261202T053235Z](<D:/CP6-test-artifacts/WP11-10/coord-verify-r2-20261202T053235Z/RECEIPT.md>) |
| 第 3 轮 · 06c3e909 | **FAIL**。身份绑定及原键精确清理通过。第一步工具栏清空未使原提交键失效，重录相同正文后迟到成功可覆盖新草稿。 | [coord-verify-r3-20261202T061738Z](<D:/CP6-test-artifacts/WP11-10/coord-verify-r3-20261202T061738Z/RECEIPT.md>) |
| 第 4 轮 · 35498f81 | **PASS**。Vitest 92／0／0，含 R3、R2 原探针。独立检索草稿入口无遗漏，第一步清空解除原键与选率绑定，迟到成功保留新草稿。后端零差异，复用总控 R2 PostgreSQL 原件。 | [coord-verify-r4-20261202T065118Z](<D:/CP6-test-artifacts/WP11-10/coord-verify-r4-20261202T065118Z/RECEIPT.md>) |

全量只执行一次。按上文原件判定 PRE_EXISTING 的范围为币种迁移缺列、反射修正后剩余的 19 条差异、前端 3 个断言及 StockQcOwner 加载错误。价格恢复和 3 个启动用例的主线隔离对照通过，候选修正测试隔离或超时夹具后分别定向通过 1／0／0 和 25／0／0。 [后端对照](<D:/CP6-test-artifacts/WP11-10/exec-20261202T022851Z/validation-summary.json>) · [前端对照](<D:/CP6-test-artifacts/WP11-10/exec-20261202T022851Z/frontend-comparison.json>)

## 有效时间与预算

首轮 handoff.json effectiveSeconds 6,728 秒。R1 的 handoff 缺工时字段，取同轮派发 codex-run.jsonl 的 CreationTimeUtc 2026-12-02T04:24:03.1891104Z，至 handoff.json completedAtUtc 2026-12-02T04:41:46.9906252Z，四舍五入估算 1,064 秒。R2、R3、R4 分别取各轮 handoff.json 的 elapsedSeconds、secondsSinceDispatch、elapsedSeconds，为 1,270、1,557、1,382 秒。计执行区间及本地验证，轮间等待、总控独立复核及台账登记用时未计。合计 12,001 秒，M 预算 14,400 秒，余额 2,399 秒，拆卡线 21,600 秒，新增拆卡 0。 [首轮](<D:/CP6-test-artifacts/WP11-10/exec-20261202T022851Z/handoff.json>) · [R1](<D:/CP6-test-artifacts/WP11-10/exec-20261202T042928Z-r1/handoff.json>) · [R2](<D:/CP6-test-artifacts/WP11-10/exec-20261202T051008Z-r2/handoff.json>) · [R3](<D:/CP6-test-artifacts/WP11-10/exec-20261202T060138Z-r3/handoff.json>) · [R4](<D:/CP6-test-artifacts/WP11-10/exec-20261202T062933Z-r4/handoff.json>) · [R1 派发日志](<D:/CP6-test-artifacts/WP11-10/rework-r1-dispatch-20261202/codex-run.jsonl>)

R1 派发日志创建时间采用与 R3、R4 相同的派发时间口径。两轮同名日志的创建时间分别与各自 handoff 的 dispatchedUtc 和 dispatchUtc 一致。

## 同 PR 台账与生效

交付候选为 35498f81f0020907d722fa08ea270cb0e843227b。FIN-FX-01 的原 AC 已有 8／28 项 PASS，20 项原 AC 及 4 项必需修订待下游完成。PR #1364 合入受保护的 main 并核实远端同时包含交付候选与台账提交后生效。实际远端合并 SHA 以总控回执为准。 [Draft PR #1364](https://github.com/GTX537/CP6/pull/1364)
