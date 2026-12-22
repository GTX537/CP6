# WP10-46 采购质量结果在库存正式应用与可用性回流

Main，DEV-4，分支 `codex/wp10-46`。原轮输入基线 `48f5e87aa6c248a33f2323dae55df49eb1fdc9e8`，R1 在原候选 `9c565307b` 上普通合并派工指定的 `2abe0079db1f8c47515286b3f82c862606688110`。见[任务定义](../../task-plans/WP10.md#wp10-46-采购质量结果在库存正式应用与可用性回流)、[跨 Owner 准入](../../decisions/DECISION-20261210-cross-owner-rc-admission.md)和[按影响验证](../../verification-by-impact.md)。

## R1 独立复核返工

合并提交 `7abdd02f6` 在采购夹具中保留默认 40 件、独立库 100 件和估值双叶 [0,19)、[19,79)，双方断言不变。新预留的逻辑池、PICK 和出库准入独立于质量门，已核准的质量原根仅豁免同根的旧待检拦截。补货 generate 的整笔重试仍限写入，库存质量快照仅限同库查询。保留主线的订单和工单触发器登记、全部新增权限路由。

1. 独立探针 `Verify1046_acl_unknown_rollback_quantity_and_changed_leaf` 仅改 GR 当前映射的 PartKey，原候选的实时可用量及新 cut 均错误返回 60。原读路径只比对历史任务、观察和审批。现在在同一 Serializable 事务内由 GR 核验当前叶，QAP 核验来源、控制版本、完整映射、总体、抽样、规则、方案、规格控制和当前族决定，IQC 核验提交快照、检验程序和批准。当前依据无法证明时不返回可用数字，披露失权沿用不可见合同。专业明确拒绝时整叶不可用。原 cut 只重核当前披露，内容固定。未借用要求 Read Committed 的写入租约，未签发新专业决定或 Use。
2. 独立回放在续办收到 `409 IQC_TASK_BASIS_CHANGED` 后查回 RECEIVED，原页仍锁在未明状态。现在按状态和业务码区分依据变化、原件冲突、权限变化和技术回滚，通过 i18n 给出对应提示。明确拒绝后可用原任务、原消息和原空对象续办。网络中断、`STOCK_QUALITY_OUTCOME_UNKNOWN`、状态与码不符或未分类冲突仍只能查回，即使刷新后查到 RECEIVED 也不得重发。无可编辑草稿，任务、决定、锁定状态和身份切换仍隔离旧请求。

本轮只处理上述两处。AC-IQC-067 至 084 和 STK-REV1-TC-017 至 024 中的等待恢复、先到消息后补根、启动或到期扫描、丢 Wake 后自动发现、租约 CAS 接管、双机崩溃、多别名及质量门与真实 SHIP 竞争仍未核销。授权调用方按键续办及独立预留回归不能抵扣这些原步骤。GR、SUP、生产签发、真实环境和原目标采用仍按文末出口跟踪。

## 业务边界

采购原收货已提交，IQC 专业决定已独立审核。本卡在 Stock 侧接收 IQC 的 STOCK 腿，不接收用户自报的质量、数量、根、权限或审批。接收不代表库存已应用，库存应用也不代表采购商业接受。IQC 的 GR 交接、Stock 应用、当前普通可用量及 GR 商业应用需要分别核对。

- 正例：以隔离数据生成 100 件采购到货，经 GR、IN、Stock 真实收货及 IQC 全检送审产生合格 [0,60)、Hold [60,100)。Stock 应用后实物仍为 100，原池、原根及流水数不增。其他限制有完整无命中证明时可用 60；召回 [50,70) 与 Hold 重叠 10，合并扣除后为 50；缺召回证明时不是 60、50 或 0，而是未知。这里的数量是指定用途下的结果，不是对外供给承诺。
- 测试边界：`CP6.Tests/Erp/IqcDecisionFixture.cs` 将原 40 件场景参数化。隔离库的到货、专业依据来自 `GrProfessionalFixture`、`IsolatedProfessionalOriginals`；检验程序、人员资格、内容批准和读权来自 `SimulatedIqcObservations` 及既有隔离 QAP 目录。非质量证明来自 `SimulatedOtherRestrictions`，显式给出四类版本头和范围，可变更、撤权或去掉其中一类。需求、领用审批等外部输入同样是隔离模拟。测试通过真实 Owner、授权表、原生 PostgreSQL 事务和持久结果运行，非生产签发、非真实库迁移。原 WP09-04 的模拟库存签发者不是本卡新场景的 Stock 结果来源。
- 模块装配：`IqcInspectionOwnerV1.Register` 注册库存应用、R5 结果源和普通使用参加者；`StockReadTenancyConfiguration` 在有非质量专业源时组装质量覆盖。生产不注册测试模拟。专业源缺失不能签发新效果，未取得限制证明不返回确定可用量。既有路由到兼容读库的库存读取不擅自改用其他库。

## 写者、原件与恢复

|入口|授权、原件、写入范围|
|---|---|
|IQC 工作台 → 读取处置及交接 → 库存接收原决定|POST `/api/wms/qc-inspection/purchase/v1/tasks/{task}/disposition/stock/{message}/ingest`，请求体仅空对象，Idempotency-Key 为原 STOCK 消息键。先核库存 query、IQC 任务范围、GR/专业证据和池读权，再核 `receipt.ingest` 及 IN 写门。原始键按原流、epoch、序号和腿派生。IQC 重建完整载荷逐字节比对，核对原叶、快照、映射、决定与替代关系。只写一次 IN 收件及 Stock Inbox，不写数量。|
|同一位置 → 应用到库存|同路径 POST `resume`，仍是同键空对象。只对已收件位置以当前 `source.resume` 和专业最终门执行。使用库存 Canonical、SOURCE_APPLICATION、原始结果摘要、同事务 Outbox，不更新收货状态、不重建 Lot、不新增正向 Receipt。新效果与 QAP Use、IQC 索引同事务；提交回调重读三份真实证据，缺一回滚。|
|同一位置 → 按库存原键查回|同一资源 GET，撤权、跨租户、缺任务或消息统一不可见。查回既有结果不要求重新授予写权，不拿历史凭据批准新使用。应用时在库、非当前、在库 Hold、非当前 Hold 分别保存，原有实物不因重发而增加。|
|库存查询 → 可用量与固定快照|原 `StockOperationsService.AvailabilityAsync`、`CaptureSourceCutAsync` 和 `ReadSourceCutAsync`。同一已提交快照按根、位置和区间恢复，限制与 Claim 求并集。当前决定撤回、被更正或后继尚未应用时不沿用旧放行。固定 cut 与当时原生头保留，回读重核用途和原件披露。|
|可信 Owner 的普通使用|原 `ApplySourceActionWithinOwnerAsync` 和 `PostSourceWithinOwnerAsync` 可显式传 `StockIqcUseV1`。按原请求和真实 Stock 结果复核 IQC/R5、用途、审批、局部范围和非质量限制，提交前再次比较。无参加者、缺证明或多根不能证明同一专业准入时拒绝；不把整池标记为全合格。原整池和旧写者的待检保护不放宽。|

- 收件/历史在独立 Serializable 中走原披露门；应用新效果在外层 Read Committed 中先持可信 IAM 和 Scope，在原采购准入上持 PO 相关根、Arrival 和 GR，Stock 关系门及原实收和应用地址按统一顺序预收，再持 IN 来源、请求、工程、质量族、目录和任务门。实际地址核对后复用库存批次；保存点回滚后按物理锁重新判断。未改其他独立写者的隔离等级。库存质量读取的 Serializable 选项只用于同库质量覆盖所需的可用量及 cut。
- 没有新迁移。收件在 `cp6_main_owner_v1.operations` 以独立 Owner 和业务键保存，引用原任务、根和叶。只把已提交记录当作可恢复事实；以顶层 xid 识别子事务。最终库存原件在 `cp6_stock_posting_v1.executions` 与 `outbox`，接入原 `cp6_quality_policy_v1.effect_uses` 和 `cp6_wms_iqc_v1.effect_uses`。不以时间戳模拟提交顺序，不增设新主表。
- PENDING_SOURCE 不造根；GAP 不越过缺失前驱。续办从原 IQC 出站和已提交收件重新定位，按序核对。旧版已被真实后继取代时，在当前门内逐跳验证替代关系，只记 SUPERSEDED 历史终态，不授予资格、不虚构新质量 Use，应用编号为空。当前版仍需完整应用。使用数据库持有的事务锁及原位置唯一约束，不给进程发放能脱离事务提交的令牌。续办由授权调用方触发，不声称已上线无人值守调度。
- 40001/40P01 只对确认中止的事务按同一输入重试；丢失 COMMIT 响应保留原键并查回，不以换键或超时认定未执行。接收与应用分开提交，应用失败时原接收仍可续办。

## 操作面回执匹配

|范围|核对内容|缺字段处理|
|---|---|---|
|请求及回执|任务、叶、原根、消息和决定 ID 按 UUID 值比较；原键规范化为小写 D 形|任一侧缺失、空串、null、零 UUID 或非法文本均不匹配|
|决定|固定 QA-IQC Owner，逐字段核对 id、version、digest、序号和语义摘要|逐字段要求自有属性及有效格式，双方同缺亦拒绝|
|已应用|应用位置、实物增量、在库与非当前数量、保留量和状态|用十进制整数刻度验证守恒和上界；缺失、非数、错状态不展示成功|
|等待与历史|RECEIVED、GAP、PENDING_SOURCE、SUPERSEDED 不表示可用|应用及数量字段必须显式为空，不接受字段省略|
|恢复|发出 POST 前按身份、任务和消息同步保留 UNKNOWN、步骤、原键和原正文。没有可编辑草稿或新强标签|换身份弃用旧记录；重挂先查原键；只在确定结果或明确回滚时恢复操作。切换对象、卸载及迟到响应按请求序号、身份和位置丢弃|

## R1 验收记录

本机原件在 `D:/CP6-test-artifacts/WP10-46/r1-20261222T113817Z/`，以下步骤均单独经 heavy-guard。独立复核原件在 `D:/CP6-test-artifacts/WP10-46-VERIFY/exec-20261219T201510Z/`。仅使用本机 PG18 隔离库和原合成来源，测试运行器使用 Release、`--no-build --jobs 1 --timeout-seconds 900`。各组报告中的 HEAD 为合并提交，实际输入还包括提交前的本卡增量，见 `build-inputs.json`、`incremental-inputs.json`、`web-inputs.json` 和 `input-check.json`。

|步骤|实测和复用边界|
|---|---|
|build|十项目离线锁定还原，Release /m:2 完整构建一次，315 条警告、0 个错误。|
|pg-iqc|7 项执行，5 项通过、2 项失败、0 跳过。savepoint、gap、stale_approval、ordinary_reservation 和 Wp0904_IF03_IF04 通过。real_leaf 和新增 current_purchase_basis 均遇到 SCOPE_TRANSACTION_REQUIRED，通用文档审批读取要求 Read Committed。|
|incremental、pg-recheck|共享目录解码和证据引用枚举，原读写者仍按原序执行原校验。库存快照按精确文档版本和摘要调用原件授权，保留父级、产品和文件读权，其他证据沿用 QAP 读门。改后仅增量编译测试项目依赖链，314 条警告、0 个错误。复验上述两项 2/2，0 跳过。前组五项保留原运行记录，不合称同一版全组通过。|
|current_purchase_basis|错叶、同叶映射修订或来源控制版本变化时，实时和新 cut 均 UNKNOWN，数量为空。提交前检验程序变化被拒绝。还原为 60，后继更正未送达和仅收件时均为 0，应用后可用 35、Hold 65。旧 cut 摘要及原 60 固定，撤权时隐藏。|
|pg-receipt、pg-roots|各 9/9，均无跳过。冲突夹具实际调用的五个方法覆盖 17 个参数场景，另验 WP1135 双叶两根。未涉及夹具的 PR 迁移和历史直建场景未跑。|
|pg-cross|9/9，0 跳过。权限路由反射 3 项，旧库存 Claim、逻辑池第二行拒绝、预留后拣货与出库、补货整笔重试、订单和工单锁计划各 1 项。|
|pg-original|原 Wp0903_Original_key_recovers_actual_40 独立库 1/1，全表零计数断言不变。全部运行使用 55952–55961，收尾无本轮 postmaster.pid 或端口监听，见 pg-release.json。|
|web-red、web、types|修复前仅筛新增明确拒绝场景，5/5 复现未明，另 9 项被筛掉。修复后 IqcStockApplication 与 IqcDispositionPanel 共 45/45，vue-tsc --build --force 退出 0。原浏览器回放仅作失败证据，本次组件按钮路径使用模拟 HTTP，未运行真实站点。|

独立复核的 `observations.txt:5–9` 和 `web/trace.json:8–56` 保留为修复前对照。原库存历史和两批实收等沿用下方对应运行观察。已核对切点读取和历史用例，主线仅给其限制夹具增加可选 QualitySpans，未设置时走原范围。新质量读门由本轮用例直接验证。未跑全量、Actions、真实库、生产签发或部署。

## 原轮验收记录

以隔离运行原件为准，不合并不同输入的计数。完整目标与真实消费者未在本卡核销。

本机原件：`D:/CP6-test-artifacts/WP10-46/exec-20261219T175035Z/`。按步骤独占锁、PG18 合成数据、端口 55962、单组上限 895 秒，测试均为 Release --no-build。完成后复查无本次实例 PID 文件，55952–55999 无监听。命令和时间见各步骤 JSON，重锁记录见同名 guard，失败原件不覆盖。

|步骤|结论及证据|
|---|---|
|build4|最终 Release 构建退出 0，242 条警告、0 错误。`build4-inputs.sha256` 核对全部 30 个产品和测试输入；程序集 SHA-256 为 `887B633F0D084A1A4B950582A9A7AB9AC3BAA2E2EAC15A34D6F60A1568BE07D1`。|
|pg3.trx|同程序集 8/8，0 失败、0 跳过。5 个 Wp1046 新例及原 PurchaseActualReceipt_posts_two_pending_batches、Wp0904_IF03_IF04、StockPosting_control_source_exact_claim 回归通过。覆盖 100→60/40、召回交集、已发 20、Hold 当前 5 和非当前 20、撤回、更正、失权、错叶、范围越界、伪原件拒绝、两份 Use 任一缺失回滚、保存点、双连接旧 cut、补链和丢回包。|
|type1、web2|vue-tsc --build --force 退出 0，IqcStockApplication 与 IqcDispositionPanel 两个文件 33/33，0 失败。输入与最终一致，包括未明请求卸载重挂、换身份、回执字段、409 和迟到响应。没有独立浏览器或外部环境回放。|
|old40.trx|在 build2 的独立库单跑 Wp0903_Original_key_recovers_actual_40，原全表零断言 1/1，未放宽。此后测试入口增加指定数据库能力，最终 pg3 另覆原 40 件 IQC 夹具。|
|早期范围回归|pg1 中 WmsPermissionAttributeTests 3 项通过；pg2 的 Wp0904_IF04、Wp0904_H5 和 StockSourceCut_history_pages 通过。仅引用对应未变路径的运行观察，不当作最终程序集全组通过。|

保留的失败和更正：

1. build1 期间仍有在途新增文件，测试引用的 StockIqcUseV1 未进入该次 Core 程序集，CS0246。build2 完整输入重新构建通过，后续以冻结输入核对。
2. pg1 共 7 项，6 通过、1 失败。ordinary_reservation 报 JSON_NUMBER_FORBIDDEN；限制枚举进入 IQC 摘要前改取规范名称，不放宽证据格式。pg2 与 pg3 的原例均通过。
3. pg2 共 9 项，8 通过、1 失败。旧 `PurchaseActualReceiptPostgreSqlTests.cs:129` 按全库 Owner 统计 IN 通知，期望 2、混跑为 11。同一程序集 `purchase-only.trx` 独立库 1/1。新增百件夹具改用原生 CreateIsolatedDatabaseAsync，原有全表断言保持；pg3 中旧实收与百件场景同跑通过。未声称原 pg2 的全部旧例任意混排无污染。

未运行全量、无新迁移故未跑目录及前滚门；未替其他卡修复夜测的端口、菜单、配置或旧 Profile 失败。旧入口保留隔离，未进行真实库、发布、生产切换、远端采用或 Actions 验证。

原项以 [operations.json](../../assessments/20261011/catalogs/operations.json) 的 targets/26、targets/22 和 [WP09-04 逐项记录](../WP09-04/DELIVERY.md) 为准。以下为本次交集及原样例剩余出口，测试简称对应 `CP6.Tests/Erp/StockIqcApplicationPostgreSqlTests.cs` 的 `Wp1046_` 同名前缀，不将等价边界探针计为完整原场景。

|原项或修订|本次核对点|未替代的原步骤及出口|
|---|---|---|
|STK-TC-030、031|real_leaf：待检未应用前可用零，未改写 PASSED|免检及跨产品时效不属本次必检决定；保留原质量政策门和 WP14-04 联验|
|STK-TC-032、033、034、042；AC-IQC-070、071|real_leaf：质量与召回重叠求并集，缺证明不出数字；ordinary_reservation：已占份额保留|原 P100/R30/Q25、完全重叠和额外本域 Hold、A90 预留30 的原组合，按 WP10-04、WP10-07、WP10-17、WP14-04 验收|
|STK-TC-035；AC-IQC-089、090、092|stale_approval：错叶、过期审批与程序变化零应用；仅使用原载荷，不接受自报分区|原免检范围、技术 NA 和恶意字段的全矩阵归专业门及 WP14-08|
|STK-TC-036；STK-REV1-TC-017；AC-IQC-067、068|真实 IQC 生产者本身要求先有 POSTED 根；接收方缺位置不生成根或应用|独立跨系统先到再补根的实链仍由 WP14-04、WP14-08 复验|
|STK-TC-037、038、039、106、114；STK-REV1-TC-021、023；AC-IQC-080、081|real_leaf、gap：原始流定位，重复交接复用应用；COMMIT 丢响应查旧键|本接口只接受已登记 STOCK 位置；不新开任意外部载荷入口，多运输别名、多专业族及双入口冲突仍需跨域联验|
|STK-TC-040；AC-IQC-072、073、076、099|ordinary_reservation：有实物使用后撤回，新使用不得绕过原共同门|双机并发赢家、旧流程跨 Owner 撤销及影响采用留 WP14-08|
|STK-TC-041；STK-REV1-TC-024；AC-IQC-069|gap、ordinary_reservation：按准确 [0,25) 区间核当前 5 和非当前 20，不回库|真实物流发运及追溯通知留相应物流 Owner，非本卡自动创建|
|STK-TC-063 至 075|real_leaf：固定 cut、改版后重读原 cut、撤销披露。savepoint：已提交水位|历史重述、分页导出、安全下载及未来资格不由本卡替换，沿用 WP10-05 出口|
|STK-TC-107；STK-REV1-TC-018、019、020；AC-IQC-077、078、079、084|gap：3 先到留 GAP，2 后到，重建消费服务续办 3；savepoint：锁回滚和同根登记|未声称运行后台超时租约、跨主机崩溃和多进程扫描，留 WP14-08|
|STK-TC-108、109、110；STK-REV1-TC-022；STK-COR-AC-03；AC-IQC-082、083|stale_approval：读权、写门、跨租户、回滚；接收和应用权限分别核验|旧写者切换及跨机 Producer 撤权、机器身份组合属 WP14-08、WP14-09|
|STK-TC-111、112、113|结果只代表本库存位置，等待与未知不是新终态|跨 Owner 执行封闭及真实别名竞争不属本卡，原责任与 WP14-08 保留|
|AC-IQC-057 至 065、074、075、106、107；补充 E01、E05、E06、E07、E08|接收与应用区分，保留原叶、重放、失效、历史及库存观察|GR／PO 四轴投影、分叶复合更正和供给回流见 WP07-07、WP14-04，未代其宣布完成|
|COM-GR-ORIGINAL-SCOPE-AND-COMPOSITE-ADOPTION POS／NEG|原叶绑定、完整决定、错域拒绝、无新实物|复合商业应用及所有跨域并发顺序留 WP07-07、WP14-04、WP14-08|
|OPS-IF-014 POS／NEG|QAP 与 IQC 采用实际库存原结果，缺任一 Use 或第二次写失败不得提交|其他真实消费者采用及跨进程撤权仍需各 Owner 联验|

未列入本次交集的其他 WMS-STOCK-01、QA-IQC-01 原项和修订（包括 OPS-IF-045 至 047 的上游专项）保留原责任。本次未做整目标复跑或状态更新。

## 逐项剩余出口

对照 `task-definitions.json` 的 dependencies 反查直接后继 8 项，不将其反向作为本卡前置。

|直接后继|实际接入和未覆盖范围|
|---|---|
|WP07-07|GR／PO 分叶商业应用、四轴视图和真实供给事实；AC-IQC-057 至 065。|
|WP08-13|追加料从净剩余、采购、收货、质量和 SUP 到重新领料的真实闭环。|
|WP14-04|采购、实收、IQC 和供给联验；含 C40／D60、VOID 有洞范围及 AC-IQC-074、075、106、107。|
|WP14-05|制造领料、质量入库、不同需求及真实 Claim 守恒。|
|WP14-06|真实退货、更正、财务义务与关账；库存质量决定不代替财务采用。|
|WP14-07|工程许可、OA 及 SPACE 位置证明的生产采用，真实非质量来源。|
|WP14-08|跨域多连接竞争、失权时间侧信道、迟到消息、失 Wake、托管扫描及跨进程接管；不把单进程重建等同全分布式验证。|
|WP14-09|真实专业签发注册、旧写者兼容及迁移回退演练、环境启用。|

实际 SUP 消费 WP06-05 不是第九条直接依赖。专业召回、盘点、库位及预留来源各自保留 WP10-17、WP10-16、WP10-06、WP10-07 等原出口。本卡不代 GR、SUP、其余 Owner 签发结果，也不表示已部署。

## R2 当前采购资格与库存读数

R1 独立复核在 `1cd54ac07` 上仅将当前总体的 `RequiresReleaseUse` 改为真，保持 `DispatchId` 为空。实时量和新 cut 仍显示 60。冻结绑定没有包含该用途要求，首读与终读的摘要相同也不能证明资格。

库存现在从同一 Serializable 快照取得 IN 已提交的原请求、库存结果和 GR 实收叶，按原业务根和数量核对。QAP 两条路径共用 `PlanPurchase`、`PlanMapping` 和 `ResolveCurrent`，重新判定用途、完整总体、全部生效候选、匹配时窗、规格、单位、技术不适用证明的当前控制及有效期、方案专业标准与抽样。IQC 共用任务、观察提交、程序、批准、现行决定和族义务核验。专业明确拒绝仍整叶不可用，不能证明当前资格时实时量与新 cut 返回 UNKNOWN 且可用量为空。披露失权仍隐藏。已签发 cut 不重算。

读取只观察同环境、同租户、同事务的 Scope 映射和覆盖，沿用规格与文档的原件、批准、文件及权限核验。新读者和其终检归外层事务。读取不申请写入租约，不登记族、任务、效果上下文或 Use。写入保留原有锁序、最终复核、效果范围、结果和 Use 要求。偏差预留确认、工程基线和 REL 派发准入依赖 Read Committed 写入围栏，在库存快照中无法证明时保守返回 UNKNOWN。未验证完整工程放行链。

回归 `Wp1046_release_use_and_current_professional_proofs_gate_live_and_new_cuts` 使用同一百件夹具，覆盖要求用途却无派发、有基线且用途未知却无派发、全集证明缺失、技术证明变化及方案标准停用。每次变化核两路未证、旧 cut 的摘要与 60、还原后两路 60 及九表无新增。普通预留另核同一用途反例的写入拒绝和恢复。沿用上表的原 AC 和八条直接出口。本轮未改页面、接口错误码、数据库结构或旧写者的登记边界。

本轮本机证据位于 `D:/CP6-test-artifacts/WP10-46/r2-20261222T141847Z/`。开工头加本轮 17 个代码和测试文件的输入见 `input.json`，程序集见 `assemblies.json`。一次十项目 Release 构建使用 `/m:2`，315 条警告、0 错误。四组均经独占锁使用 PostgreSQL 18、单作业及 `--no-build`，共 13 项通过，无失败、跳过或超时。各组保留筛选表达式、执行记录、汇总和 TRX。收尾所用 55952–55961 无监听。

|分组|实测结果|
|---|---|
|pg-read|3/3。real_leaf、current_purchase_basis、release_use。独立反例由错误的 60 改为未证，12 种变化逐次还原，更正后的普通量为 35。|
|pg-stock|4/4。savepoint、gap、stale_approval、ordinary_reservation。用途要求失证的预留仍拒绝为 409 IQC_TASK_BASIS_CHANGED，回滚未遗留新效果。|
|pg-qualification|5/5。IQC 最终准入两例、QAP 原叶与外层回滚一例、采购已过账原叶两例。Serializable 写入租约仍被拒绝。|
|pg-original|1/1。原键恢复和更正快照独立运行，保留原有全表零计数断言。|

页面与路由未变，复用 R1 组件 45 项、类型检查和路由反射 3 项。未重复执行无关用例、全量回归、真实站点、迁移、部署或 Actions。本轮结果仅适用于本机候选，未验证远端采用。

## R2 复核后的使用限制与后续验收

以下行号以产品提交 `c3f5e24ae` 接入主线 `a5345809e` 后的源码为准。后续卡的职责取自[任务定义](../../task-definitions.json)，联验范围与需要另行裁定的实现工作分开记录。

|复核项|现有行为与影响|后续责任|
|---|---|---|
|1. 工程依据与未知量|采购叶绑定工程基线、派发或需要偏差确认时，实时可用量和新 cut 返回 `UNKNOWN`，数量为空。写入门持有相应租约时仍可能放行。即使是普通采购叶，命中策略或关联方案的其他绑定带有基线，也会因逐项核对全部绑定而得到未知。这个限制只会少报，不会多报。GR 和 SUP 不应把未知当成零或沿用上一次的数量。见 `QualityPolicyOwnerV1.cs` 第 92 行、`.Sources.cs` 第 127–150、178–195、216–222 行及 `.Mapping.cs` 第 126–142 行。|WP07-07 核对四轴展示，WP06-05 按当前 cut 采用供给事实。两卡均未承接工程基线、派发及偏差的库存快照读取实现，责任卡待总控裁定。|
|2. 环境故障|写者覆盖缺失、环境不匹配或文档应用存储不可用时，读取可能返回 HTTP 500，未按暂不可用映射为 503。依据为 `ScopeAuthorizationFenceV1.cs` 第 60–77 行及 `IqcInspectionOwnerV1.Stock.cs` 第 101–110 行的异常分支。此项仅作静态分析，未实测 HTTP 响应。|统一故障码的实现责任卡待总控裁定。WP14-09 的旧写者切换演练仅覆盖兼容性。|
|3. 角色配置|查看采购库存可用量时，除库存查询、IQC 及 GR 原件披露权，还须按实际绑定取得 IN 收货、产品、厂区、单位、规格和受控文档等查看权限。缺任一必需读权时整个查询返回 404，与对象不存在相同。配置角色时应逐项核对所需范围。见 `InboundReceiptProtocolV1.cs` 第 225–239 行及 `QualitySpecificationAuthorityService.Sources.cs` 第 16–45 行。|WP14-04 核对采购实链的授权边界，WP14-08 联验跨域撤权。生产角色配置责任卡待总控裁定。|
|4. 专业依据一致性|对同一原件、叶和当前事实，专业提供者的 `HoldQualitySourceAsync` 与 `HoldQualitySourceForAdmissionAsync` 必须给出相同的业务资格。若只在写入方法中增设条件，库存快照就无法识别。见 `GoodsReceiptProviderV1.Quality.cs` 第 104–113、173–176 行。隔离签发方无法证明生产提供者满足该约定。|WP14-04 以实际采购来源联验读取与准入，WP14-09 核对切换兼容。真实提供者的实现及注册责任卡待总控裁定。|
|5. 多根查询成本|每个库存根分别复核当前决定及其专业依据，涉及规格、文档、产品和单位等共享锁。多根查询或批量生成 cut 与主数据写入并发时可能等待，未测耗时、吞吐或失败率。见 `StockKernel/StockIqcRestrictionsV1.cs` 第 63–91 行。|WP14-08 联验跨域撤权、未知结果和恢复。可在该场景观察等待，专项性能测量及优化责任卡待总控裁定。|

## 接合主线的影响

从共同祖先 `2abe0079d` 到指定主线新增或修改 105 个路径，产品侧 42 个路径，两侧没有同名改动。跨文件共用的收货读取按以下顺序核对。

1. WP07-05 将停止收货的判断放在登记、预算与许可路径。已过账读取仍从 `GoodsReceiptProviderV1.cs` 第 154–169、241–247 行按同一事务读取原实收和事实并核对披露。采购履约也调用这条历史读取。`GoodsReceiptProviderV1.Quality.cs` 只增加了采购履约参加者的注册，原叶、范围、数量和当前映射的核验未变。
2. `GoodsReceiptProviderV1.Inbound.cs` 第 273–296 行仅在查不到实收事实时增加无效果封闭原件的披露路径。第 345–361 行仍要求实收、未作废及已提交的真实成功结果。`InboundReceiptProtocolV1.PurchaseAdmission.cs` 第 9–16 行按原收货查 IN 请求，`IqcPurchaseSourceV1.cs` 第 35–48 行要求 `POSTED`，逐叶核对操作、实物根和原数量。封闭结果 `SEALED_NO_EFFECT` 不能形成合格库存，取消余额也不能改写原实收。
3. WP05-34 增加工单技术发布与投递，采购资格仍走 `ReservationSource`。WP10-25 的仓库委派、功能审批和在途控制没有替换库存查询及 IQC 当前门。WP08-19、WP10-56、WP10-57 为任务登记。共同迁移目录使用主线原件，本卡没有新增迁移。未发现改变本卡资格判定的语义冲突。

### 接合验证

2026-12-22 在 DEV-4 对普通合并后的输入树 `b2b7e03e44b43265145f6ef7644a78a8af383f5a` 验证。此时 HEAD 仍为产品祖先，合并内容已在暂存区，验证后仅补充本报告。证据目录为 `D:/CP6-test-artifacts/WP10-46/ledger-20261222T182704Z/`。十项目 Release 构建一次，`/m:2`，314 条警告、0 个错误。三组分别经独占锁，在隔离 PostgreSQL 18 使用 `--no-build --jobs 1 --timeout-seconds 900`。共执行 5 项，全部通过，无跳过或超时。

|原件|验证结果|
|---|---|
|`pg-quality`|2/2。原叶实收 100、Hold 40、普通可用 60，召回交叠后为 50。重复应用无新增实物，提交应答丢失按原键恢复。用途失证时实时量与新 cut 未知，旧 cut 仍为 60，恢复后两路均为 60。|
|`pg-receipt`|1/1。`WP07_05_actual_purchase_40_cancel_60_seals_original_and_recovers_commit` 保留已收 40、取消 60、在途归零，第二笔封闭无效果，原键重放返回原结果。|
|`pg-gates`|2/2。普通校验模式下核对打包迁移与已审目录、身份依赖与已审定义。未重新生成目录。|

`verification.json` 记录十项目程序集、筛选结果与 TRX 摘要，`pg-release.json` 记录所用 55952–55961 无残留监听。`reuse.json` 核对 R1 组件及权限相关文件和 R1、R2 定向测试原件。沿用未改路径的观察，未将旧结果计入本轮五项。未验证全量、真实签发、并发耗时或远端采用。原验收中的等待恢复、自动接管和真实发运竞争仍按第 86–122 行接续。产品和台账须随 #1483 受保护合入主线并回读确认后，单卡登记才生效，完整目标保持开放。
