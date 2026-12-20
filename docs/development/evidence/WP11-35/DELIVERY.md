# WP11-35 库存价值来源、所有权与收货价值

DEV-4，分支 `codex/wp11-35`。本机已确认的 `origin/main` 与开工 HEAD 同为 `75902bec68e7b64a26810636254cf6323cadf2e4`。只读逐项核对九项直接前置和 WP02-13b 的 DONE 状态，20 个交付和采用 SHA 均可从基线到达。完整版本见派工目录的 PRECHECK.md。本卡互斥资源是 Main 的 fin-inv-owner 与 StockFinBridge.cs。未进入并行信用模块或订单录入页。

## 收货与计价

按 [原任务](../../task-plans/WP11.md#wp11-35-库存价值来源所有权与收货价值)、[FIN-INV-01](../../../design-handbook/modules/FIN-INV-01.md)、有效 R1 和 finance-recovery 承接 C01、C02 与这两类命令的本地结果查询。[原 AC 和修订逐项表](AC.md)保留全部 492 项与 18 个修订编号。目标保持开放。

- 真实 PO 商业修订在隔离库按 WP07-06 原夹具写入，采购 Owner 读取已提交的原订单、发行、商业行、交期及来源份额。调用 GR 登记、签发、IN 准备和过账，校验 WP10-14 的原收货许可和 WP10-03 的唯一执行结果。用逐叶原件、Stock Root、Stock 两腿中的入库腿、物理流水及发生刻度定位。没有按 SKU 合并或从商业总额分摊。测试不覆盖采购询价、下单审批的用户操作全链。
- 真实 GR 入口和 Stock 计划在已登记的 REAL 合同内执行。专业到货、质量和库位依据使用既有隔离夹具。权属、批准价格与政策由受信任提供方在 `cp6_fin_inv_v1.inputs` 按租户、环境、账套、收货根、行和版本提交完整原件。仅测试写入标注的模拟依据。业务角色不获该表写权，无签发 HTTP 接口。生产专业提供者未配置时等待证据。未授权启用真实写者或进行环境切换。
- C01 区分 Stock 的原始 UTC 发生刻度、财务首次观察时点和知识切点。先核完整商业关联及所有权事实，按发生日采用政策。只有在切点内已提交、资格及有效期满足、权属转移唯一且未撤销、买方承担风险时才承认。缺证保留待定，重复或互斥依据不合并。后版通过新观察保留历史。已经有价值效果的行只提示更正，不能重计。
- C02 仅接本币、明确逐叶批准单价、批准收货原层政策。通过 S01-04 InventoryDecimal 的 BigInteger 系数计算，按 S01-10 的原文本、数字和小数位无损保留单价及原额。超过允许的计算小数位不截断。原单位转基本单位由 Stock 原许可及其准确换算复核。单行 HALF_EVEN 或 HALF_UP 舍入，单行无余差。无据零价和缺价保留待定。后续有据合法零、临时价值、发出层序和多行余差归 WP11-36。
- 同一原生事务先持 IAM 和 Scope 租约，再持采购、Stock、IN 及适用的 FX 与财税原门。沿用 WP11-04 的采购税历史披露，不创设额外税码或总账科目。锁定实际账套成员、专业输入和 WP11-08 的发生日开放期间。提交前复核当前权限、来源、期限和租约。命令原文、审计、checkpoint、终态回执、效果、明细、当前头、原始价值层、GRNI 候选和本地 outbox 在同一连接提交。单个原始份额全额采用，余额版本 1 可用、2 已用，主键和条件更新防重。未发外部消息，未完成 AP、GL、资金或实体业务。
- 仅 PostgreSQL 确认回滚的 40001、40P01、55P03 整笔重试。确认丢失只通过原键查询，不能从查无结果推断无效果。C09 与原件详情在独立的历史事务内复读 GR、IN、Stock 和当前账套披露。C01 可信范围与请求范围不一致时，保留被拒请求，按授权分区保存六类历史记录，恢复只用持久字段。授权消失仍统一隐藏。

## 入口与共用文件

在成本核算页输入实际 GR 编号、行编号并选择可读账套。先核对来源，登记后再次核对，查看已批准的精确原币金额再确认。查看原结果时区分原命令、当前状态和是否产生价值。菜单停用、撤权或零可读范围不返回原件。

|接口|合同|
|---|---|
|GET `/api/fin/inventory/v1/ledgers`|可读核算账套|
|POST `receipts/{receipt}/lines/{part}/prepare`|在上述前缀下，X-Finance-Ledger 指定已授权账套。实际来源决定命令、主体、范围、原键、切点和摘要。准备不产生价值。|
|POST `valuation-sources`、`receipt-valuations`|R10 C01、C02。对准备命令重建当前合同，重放先核披露。|
|POST `commands/query`、`commands/original`|C09 状态及原回执、相同读权下的原决定详情。|

共用增量为 Core 身份目录的一条迁移、一个函数及一个触发器，Program 的一处注册，FinCostViewSeed 的 inventory-read、inventory-register、inventory-value 三个可选动作，CostSheetView 的有权入口和原采购测试夹具的双行选项。无自动授予角色。主线共用文件由总控串行复核。迁移仅前滚，真实库未操作。

`StockFinBridge.cs` 的旧凭证计算在直接调用和已提交事件恢复共用的 StockPosting 内识别正式 STOCK-POSTING 流水。即使外部再传 INBOUND 也不做旧暂估。旧 INBOUND、盘点和报废仍按原职责运行，原缺价 Skipped、已过账凭证或简单数量乘单价都不能填充 FIN-INV。没有修改旧 DTO、旧动作和未登记路径，也没有让旧桥触发正式写入。

## 回执比较盘点

|比较目标|实际核对|缺字段处理|
|---|---|---|
|页面意图|账套、GR、行、库存根、流水、命令、路由、四元范围、bindingDigest|逐字段 Object.hasOwn，拒绝空串和无效 UUID、摘要|
|C01|准备、回执及结果的三个 FIN-INV Ref，原行与余额行|两侧均须有 owner、id、version、digest，任意缺值、空白、错 Owner 均不确认|
|C02|原行、依据摘要、结果 Ref 与效果种类、原命令及回执摘要|缺失或不同保留未知，金额以原字符串展示|
|C09|命令、绑定、回执、结果摘要与详情|拒绝无回执的成功，未知只能继续查原件|
|切换与恢复|身份 stamp、组件代次、规范化对象和当前请求序号|写前同步保存 UNKNOWN。改账套、GR、行、重核、放弃回滚草稿统一作废旧准备。卸载保留未知，换身份丢弃。|

## 后续出口

|直接依赖|未由本卡关闭的义务|
|---|---|
|WP04-22|履约目录采用原价值、当前状态和完整切点。|
|WP11-36|计价算法、发出层消耗、合法零、临时值和分摊。|
|WP11-63|H30 专用绑定、独占资格与证明。|
|WP14-06|财务义务、退货纠正与关账全链。|
|WP14-08|跨域撤权、迟到、UNKNOWN 与恢复专项。|
|WP14-09|旧写者迁移、环境切换与回退演练。|

间接出口另保留 WP11-37 的 AP 清算、WP11-38 的发货价值、WP11-43 的成本结果、WP11-44 的后继冲正与 WP11-45 的全命令恢复、对账及切换。以上均未按整例执行。

## 验证索引

实测根为 `D:/CP6-test-artifacts/WP11-35/exec-20261220T010700Z/`。以下代号对应实测入口。原清单中的未运行整例不计通过。

|代号|原件和主断言|
|---|---|
|R|`InventoryValuationPostgreSqlTests.cs:109`，WP1135_Receipt_distinguishes_both_physical_roots_before_valuation。实际双行、已提交切点、时间先后、未知和冲突、无价及无据零、任意精度与同键恢复。|
|H|`InventoryValuationRecoveryPostgreSqlTests.cs:32`，WP1135_Original_after_void_uses_current_disclosure_and_exact_binding。实收更正后查同一原件、缺子键及撤权同体。|
|C|同文件第 102 行，WP1135_Second_line_rolls_back_then_serialization_and_two_commands_converge。第二行失败、提交前撤权、40001 及双命令同一效果。|
|K|同文件第 140 行，WP1135_Cut_rejects_late_approval_and_rechecks_current_before_effect。保存点、双连接原切点、并发计量、撤销和历史。|
|F|同文件第 182 行，WP1135_Failed_C01_uses_authorized_scope_and_rejects_all_eighteen_cold_mutations。隔离库新连接读取拒绝，18 项反例在读取的六份记录副本上逐项变异。|
|L|同文件第 228 行，WP1135_Receipt_and_finance_share_purchase_locks_in_both_orders_and_restore_savepoint。原根双序和保存点。|
|D|`InventoryValuationMigrationPostgreSqlTests.cs:13`，WP1135_Forward_keeps_originals_and_only_direct_business_grantees。旧原件、前滚和授权组。|
|B|R 对原生库存流水调用旧桥，另核 W636 旧采购暂估及无价兼容。|
|V|`InventoryReceiptPanel.spec.ts`，Vitest 七项。gstack 用实际服务回执回放一次，在途刷新后写 1、状态查 1、详情查 1。当前业务数据来自隔离库，回放使用本机 Vite 的 HTTP 替身重放该次原件，不声称生产网络、登录或真实外部权属采用。|

红态 `red/tests.trx` 在取得两个不同的原库存根后因缺价值表失败。首轮迁移用例暴露两处引用列数不匹配，改为显式引用含摘要的完整唯一键。重验中 `pg-owner3/tests.trx` 的提交前撤权返回 409，调整财务读门和采购 Scope 比较的先后顺序。前端原 npm 包装未解析 vitest，改由当前工作树的 Node 入口直接运行。待定工作曾在页面刷新时丢失原键，waiting-red.log 复现，保留原键并重查原工作后 waiting-green.log 七项通过。原始失败完整保留。

## 本地验证和交接

Release 十项目从当前席位编译，`build-final.log` 为 0 错误、319 警告。单一测试进程使用已构建输出，900 秒组上限。依据 `target.slnx` 的十项目和 `--artifacts-path` 直接使用 dotnet test，未使用依赖默认 bin/obj 的批量脚本。每一步分别通过 `pwsh -NoProfile -File D:/CP6-local/tools/heavy-guard.ps1 WP1135-<步骤>`。未触发全量或 Actions。

|步骤|证据|
|---|---|
|final-receipt|PostgreSQL 18，12 通过、0 失败、0 跳过。7 项 WP1135 和采购准入两种原件、实际双批收货、旧采购暂估、旧无价兼容共 5 个回归。|
|generate3、final-catalog|隔离库生成 1 项，随后在新库对已编入正式资源的目录与依赖定义核对，2 通过、0 跳过。|
|wire-final-recheck.log|实际响应经 R10 的 C02Request、C02Outcome、C09Result 字段、类型、分支和格式子集核对。没有把这个专用检查器当作完整 JSON Schema 引擎。|
|waiting-green.log、type-waiting.log|页面 Vitest 7 通过、0 跳过，vue-tsc --build 返回 0。|
|web-unknown.log、web-recovered.log|浏览器使用 pg-owner3 的原件。写入在途刷新，随后显示 300.00；命令只提交一次。回放之后的待定记录变更由组件用例和类型检查覆盖，未重复浏览器回放。|

[A–H 与附加自查](SELFCHECK.md) 列明适用探针和未覆盖部分。

保留本机分支供主总控交接。未推送、开 PR、合并或操作席位，不宣称远端采用。没有修改台账或生产数据。提交与工作区最终状态见派工目录 RECEIPT.md。

## R1 增量复验

上文和原自查表对应原执行头 `678d51a70`。本轮先合入主控已核实的 `dab7deed3`，合并头为 `7f9173a65`，只处理迁移目录顺序冲突。保留两侧定义后，增加前滚迁移 `20261220084000_InventoryObservationCutsV1`。主键增加观察时间，原版本与头摘要的唯一性、头和效果的外键不变。没有更改既存原件或授权。

- 已登记、未计价时保留真实缺证原因及原登记。只有同一已提交依据在后继切点首次达到权属条件，才可按原份额再登记该版本。按旧头摘要、版本和未用余额推进，旧待证工作仍按其原键查询。
- 已有计价效果时不生成写准备。按账套、收货、行及原效果的事务定位结果，复用原经办人的历史读权和当期披露校验。页面分列当前和原权属、源量、基本量、换算、单价、原额、确认额及层中实际保存的 GRNI 暂估候选。已关期间可复看，写入仍须通过期间门。

|比较目标|实际核对|缺字段处理|
|---|---|---|
|原登记与待证工作|原命令、绑定、工作或回执、原权属引用和原份额，当前状态另列|工作、回执或必要引用不完整时不展示为已确认|
|计价原件与候选|原行、来源及份额引用、当时数量和换算、结果、效果、事务、层、币种、原额、确认额与候选额|引用、标识、金额单侧或双侧缺失、非法精度、错行或错效果均拒绝匹配|
|终态重进|另存身份、账套、收货、行及效果定位，重新读取。改账套、收货、行、重核、放弃草稿、最终门否决、切换身份和卸载均使旧响应失效|未知写入先按原键恢复。身份不符不复用，重进效果不符不展示或提交|

本轮证据在 `D:/CP6-test-artifacts/WP11-35/r1-20261220T083548Z/`。业务与前滚 9 项、目录 2 项、页面 12 项均通过，类型检查退出 0。新增 `WP1135_Expiry_without_value_and_same_revision_crossing_keep_original_observations` 和 `WP1135_Reopen_reads_exact_value_and_GRNI_after_withdrawal_under_current_authority` 分别覆盖观察续办、原件复看及撤权。页面修复前 4 个新增用例失败，随后拆开到期和同版续办两种场景。浏览器对本轮隔离库原件回放一次，首次确认后再核对并刷新，计价只提交一次。原出口和未覆盖边界保持不变。增量自查和交接见派工目录 `RECEIPT-R1.md`。
