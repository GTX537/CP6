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

## 原验收和后继

原卡交付同事务实际消费者适配、API 与持久化、Vue 交互和原结果查询，以及隔离 PostgreSQL 精确金额和竞争恢复。正向为回滚零 Use、旧订单原率、纯引用无金额。反向为选择过期拒换率、未知或结果缺失拒标 USED。原 AC F08–F12 及 F26 的新旧写者验证属于本卡。F26 的真实切换与迁移回退属于 WP14-09。原 FIN-FX-01 28 行验收原件使用 S2 R1 Markdown。相关订单工作簿的八个 R04 场景逐项核对。


## 实现范围与消费边界

手工 ERP 订单在既有写入 Owner 中取得当前主体和部门授权。提交使用实际开户账套、已登记的部门与消费者路由、原请求正文和已观察的选率。服务在原生 PostgreSQL 可串行化事务中保存四个事实，并以真实订单的 ID、号和行版本绑定结果。汇率保留十进制原文本，旧订单列加宽到 PostgreSQL 无固定尺度的 numeric，保留原字段和历史尺度。当前手工订单保存原币金额及冻结率，使用原件标为 REFERENCE_ONLY。

结果查询同时受当前汇率历史与 ERP 订单查询权限、账套、请求主体和实际订单可见性保护。选择过期必须重新观察，回包丢失保留原命令键。没有完整绑定的事务无法提交。相同业务效果的精确重放返回原订单和原命令键。

| 动词和路径 | 权限及行为 |
|---|---|
| POST /api/fin/fx/v1/use-selections | 汇率 read、source-read、resolve，加完整账套和字段范围。生成有期限的选择原件，供交易 Owner 复核。 |
| POST /api/orders | 保留 erp-order:add、当前订单对象与字段写权。受管新订单另查汇率权限、选率、锁门和部门路由登记。通过 X-Fx-Original-Key 回传真实原键。 |
| GET /api/fin/fx/v1/order-uses/{id:guid} | 汇率 read、source-read、history 与 erp-order:query。未发现、跨 Scope、不可读统一 404。 |

## 未完成消费路径

| 路径 | 当前基线中的合同缺口及接续 |
|---|---|
| 报价及 C03 报价转订单 | ErpOrderRequested 只有原币金额及报价版本。ErpQuotationOrderFactory 在事务中按执行日查旧汇率，两者之间缺受商业 Owner 认可的选择原件。WP04-10、WP04-11、WP04-12 尚需为批准报价及消费意图明确复用原报价率或按交易业务日观察新率的证据。 |
| 采购及 MATCH→AP | PurchaseOrder、ApInvoice 以 decimal(18,6) 承载汇率，ThreeWayMatchService 和 FinApServiceAdapter 把原裸率传给 AP。WP07-04、WP11-18、WP11-19 尚需确认实际 PO 与收票结果采用同一个精确冻结原件的路径及兼容规则。 |
| FIN 独立收付、核销及 GL | PaymentService、ReceiptService 接收裸率，核销读取原发票和收付两份裸率，JournalLine 仍用六位小数裸率。按 WP11-14、WP11-16、WP11-20、WP11-22、WP11-26、WP11-27、WP11-28 对应的真实交易主体、结算政策及 GL 证明接续。 |
| 工程审批回调 | WP05-30 活动席位占有 Main:engineering-deviation 和 ApprovalDispatcher.cs。对应入口留待总控协调。 |
| 实际环境采用 | WP14-09 负责隔离演练及实际切换边界。真实环境另按 WP14 授权。 |

## 原验收逐项映射

原始目录 FIN-FX-01 的 28 项与 S2 R1 主文 886–913 行对应。F01–F07、F25 的原验收历史采用见 WP11-09 DELIVERY，本轮候选的验证结果在下方登记。

| 原 AC | 本卡证据或剩余出口 |
|---|---|
| F08 | 手工订单拒报价用途选率。正式报价、转订单实际规则仍需 WP04-10、WP04-11、WP04-12。 |
| F09 | 手工订单四事实同事务。采购/财务真实结果接续 WP07-04、WP11-18、WP11-19、WP11-27。 |
| F10 | Order 入口使用实际事务对象和准确注册用途。未接入消费者见上表。 |
| F11 | 手工订单原键和经济键验证。跨消费者路径的联合验收待上述 Owner 接入。 |
| F12 | 手工订单原率回读。C03、PO、AP、AR 的原件谱系分别接续 WP04-12、WP07-04、WP11-18、WP11-26。 |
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
| 结果不完整或未发现 | 同一用例通过。持久化未完整绑定不能提交，未命中与不可读同体 404，模拟丢弃响应后原键读回。实际网络断连导致的首次 COMMIT 不确定未独立注入。 |
| 选择观察与最小授权 | `Fx_use_selection_preserves_exact_rate_without_creating_a_use` 和 `Fx_use_forward_preserves_raw_orders_and_grants_only_use_operations_to_business_login` 通过。观察零 Use。前滚保持旧字段文本，非 Owner 登录执行专用门并核对原件 INSERT 权限，专业来源保持只读。 |

| 轮次与源码树 | 通过／失败／跳过 | 原件 | SHA-256 |
|---|---|---|---|
| 唯一后端范围回归 · `b03b4e9ef65aa40e47fa099ed99fe8552be219f2` | 194／3／1，本卡 3／0／0 | [final-dotnet.trx](<D:/CP6-test-artifacts/WP11-10/exec-20261202T022851Z/final-dotnet.trx>) | `325f70e358f962b5b3f9eac135018bbafc7bc6460eb6e3f369bd780a37659b41` |
| 固定主线一次对照 · `050eb59fcd75499792500de079037ced1bdb2d69` | 1／4／0，名称过滤带入 PlanPub、Oawf 两个同名反射测试 | [main-counterexample.trx](<D:/CP6-test-artifacts/WP11-10/exec-20261202T022851Z/main-counterexample.trx>) | `088689f2c8875d952b37493fe943cb520f68e8ddc67107b589bfab61eb5e046b` |
| 反射修正及 C03 旧调用方 · `ae4a58db49dcf746621c5774e53c1535fd0a055a` | 19／1／0，其中 C03 旧调用方 11／0／0 | [verify-r1.trx](<D:/CP6-test-artifacts/WP11-10/exec-20261202T022851Z/verify-r1.trx>) | `dfd99f2d01d7fa953469d9443bbb4aff05e71aa2a7934ad020475a6aaed68324` |
| 价格恢复独立库修正 · `4bc73a4ef686aa342330817716f930caddf1fd77` | 1／0／0 | [verify-price.trx](<D:/CP6-test-artifacts/WP11-10/exec-20261202T022851Z/verify-price.trx>) | `bfa29587e0afd5cdcceceb4d84dfd791de313ef9fabb9f00b59304590a113203` |
| GL 浏览器补跑 · `ae4a58db49dcf746621c5774e53c1535fd0a055a` | 1／0／0，补足范围回归中唯一跳过项 | [gl-browser.trx](<D:/CP6-test-artifacts/WP11-10/exec-20261202T022851Z/gl-browser.trx>) | `355ed67acb66aa7b3926780d5c70d6bb771563d1d4e8659dfcbc5bc36d441ddb` |
| 前端定向 · `a417980e9d1bbeb2a21b0a8c45076219d51c96df` | 31／0／0 | [target-web.json](<D:/CP6-test-artifacts/WP11-10/exec-20261202T022851Z/target-web.json>) | `e6f369ca801f0216a012e707bde449680400799294273f2017c7a42ef18ea77e` |

后端范围回归覆盖汇率发布和旧入口、重估、专业财务主数据、订单写入及直接调用方。两次针对性修正只更动测试，后端产品输入与范围回归相同。三项失败的实际处置如下。

- `CurrencyPolicy_forward_migration_preserves_existing_codes_max_menu_ID_and_requires_explicit_grants` 的 42703 和 AuditAtUtc 缺列在固定主线同例复现，记 PRE_EXISTING。
- `EveryMutatingAction_IsGuarded_WithConventionalKeyOrExemption` 初测 20 条，第 20 条是新增 POST 消费选率路由的非常规动作键。仅为 `POST /api/fin/fx/v1/use-selections` 登记 resolve 键，修正后 19 条与固定主线错误正文逐字符一致。
- `Price_recovery_catalog_registration_requires_explicit_current_grant_before_HTTP_read_and_close` 主线隔离对照通过。候选组合中共享库已有临时锚点 32720，正式锚点 209 播种遇到唯一键冲突。该用例改用独立库后定向通过，保留所有原断言。

后端与前端验证顺序执行。验证差异按源码树核对。[汇总及对照](<D:/CP6-test-artifacts/WP11-10/exec-20261202T022851Z/validation-summary.json>)

## 前端范围回归与复验

唯一全量 Vitest 在 `a417980e9d1bbeb2a21b0a8c45076219d51c96df` 上执行，3837 通过、6 断言失败、0 跳过，另有 StockQcOwner 文件加载错误。SHA-256 为 `0254371c78f2f5c7a5ffaa629fdd6b0d608d3fd3f6dc5adb7d8986716f482bb8`。[全量原件](<D:/CP6-test-artifacts/WP11-10/exec-20261202T022851Z/final-web.json>)

固定主线一次对照覆盖 4 个失败文件，33 通过、3 失败，另有同样的 StockQcOwner 文件加载错误。main.spec.ts 两例、SpaceHomeView.spec.ts 一例与全量中同例同错误，记 PRE_EXISTING。对照原件 SHA-256 为 `c996dda406d78886b45b877cb96e1d6ca4bf99f715ec22d31cd2a9e3c5a2b7b6`。[主线原件](<D:/CP6-test-artifacts/WP11-10/exec-20261202T022851Z/main-web.json>)

- 启动测试的前两项分别运行约 15.5 秒和 5.0 秒，达到原定超时。第三项随即在卸载期间报 DOM 片段错误。主线隔离对照三项均通过。已将这组冷启动测试的预算设为 60 秒，保留断言。最终产品树 `37dd9258c383ba1c26137ed8e0fad46a82f73c57` 上启动文件定向 25／0／0。此轮仍按定向负载执行。SHA-256 `22132ce5f748c4a954ea6f429e419cca4c76a56e466bc840af6eae8da8ef3b39`。[启动复验](<D:/CP6-test-artifacts/WP11-10/exec-20261202T022851Z/verify-startup-web.json>)
- `vue-tsc --build --force` 初测发现订单选率剪贴内容拆解后有 5 个未收窄的可空元素诊断。逐字段检查输入类型后，`0310791a61159163755201adb0313a458cb96133` 上 Vue 类型检查、Vite 构建均退出 0，受影响组件 31／0／0。之后只有启动测试夹具改变，前端产品输入相同。定向 SHA-256 `ef6d0d613b03560c2b35e354918489bc514191a80b9b7a05071eefffd282f86a`。[页面复验](<D:/CP6-test-artifacts/WP11-10/exec-20261202T022851Z/verify-web.json>) · [前端对照汇总](<D:/CP6-test-artifacts/WP11-10/exec-20261202T022851Z/frontend-comparison.json>)

## 本地交接

本地分支 `codex/wp11-10` 保留手工 ERP 订单及 F09 的已验证实现，含前滚迁移 `20261202030000_FxBusinessUseV1`。本卡的完整消费者范围仍开放，缺口见未完成消费路径。正式报价转单的选率责任、采购到应付的精确率证明以及财务 Owner 的实际结果合同确定后，从本地提交按 DEV-2 登记恢复。测试源码树、最终提交、完整差异统计、花费与席位核对见交接原件。[交接原件](<D:/CP6-test-artifacts/WP11-10/exec-20261202T022851Z/handoff.json>)
