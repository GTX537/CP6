# WP08-07 工序执行、报工与计量预算

DEV-2，Main，`codex/wp08-07`。开工基线 `9b3b588f6a2e85c27b2ff0b09fac47fa9fc18126`。范围见 [任务定义](../../task-definitions.json) 第 15500–15577 行、[单卡计划](../../task-plans/WP08.md#wp08-07)、[设计手册](../../../design-handbook/modules/MES-EXEC-01.md) 和 [验收覆盖](AC.md)。本次仅交付普通开工、报工、结束和提供者端。未关闭 MES-EXEC-01、ENG-ROU-01 或 MES-RES-01。

## 执行与边界

1. `ProductionExecutionOwnerV1` 以当前用户和可信租户运行。普通查询和原键查询核工单与报工的 query、对象范围、工程来源、现场披露和相关动作。写入经工单 start 和报工的准确 start、report 或 complete。沿用既有目录，未新增角色授权。WP02-10、WP02-13、WP02-13b 的 OperationsOwnerV1、ScopeAuthorizationFenceV1、原生命令日志负责当前权限、最终复核与事务。
2. 逐工单核 WO Intake、制造快照、实际工序行、工程工艺及产出关系。执行输入固定工单、交期、计划量、Task、工艺发生、下达、质量、资源 Claim、原预约和执行代次。WP08-04／04b 的 HoldCurrentExecutionAsync 保持原许可、质量义务、资源、暂停门至最终决定。下达时写的 PENDING 只表示待接收。本卡由执行事件记录该根和下达操作的实际采用，不改写旧通知。
3. 现场 Owner 通过 `IProductionEvidenceSourceV1` 在同事务提供已确认事实、同量纲等长物理坐标、稳定身份、人员与许可、原时刻、分段、逐项计量及目标，并负责保持和最终核验。生产无默认模拟实现。无原件不给操作，直接写入拒绝。WP08-02 的资源事实通过同一设备根锁、设备与站点权限、已提交快照、原事件和时间线读取。停机、冲突、错设备、错工单或不覆盖实际时刻均不能授权。工作中心本身不伪造设备运行事实。
4. 先取业务权限及工单准入，再核材料、资源。按来源、代次、计量域、Basis、工作依次取得事务锁，开工再按标识排序锁定各材料来源域。保存点回滚撤销相应锁登记。每个工序要求明确的许可份额，不向其他工序、单位或限制借额度。开工登记租户、物理域和稳定发生。按冻结工艺发生逐一核实已提交的前驱完工原件、同根份额和时序，分域承接另核现场登记，详见下文 R2。报工与结束沿原发生接续，数据库复合外键逐版核根、工序、代次、域及发生，另按来源和修订去重。增量不许重叠，累计保留原区间和分类。结束不接受新数量，未足量保守拒绝。正常模式无短产特批、迟到或更正。
5. WP08-05 的真实 WO 材料行、转移、承接和应用原件按工序读取。现场原件提供已登记的累计来源域 BasisDomainId，开工固定完整目标集，每个目标独立核 binding、application 和选择口径。同域只允许一个口径，以域标识作为 MES_EXEC 依据业务标识，按域签发一次版本、摘要和前驱，逐义务保留映射及投递目标。不同域即使口径相同仍独立接续。只输出 GOOD 或 PROCESSED 已证数量。新耗用只认当前依据，PENDING_BASIS_SUCCESSION 按同一稳定身份和真实普通增加链查回后继。OUTPUT 引用用 MES-EXEC，只有制造原件指定的 PRIMARY 生成工序结束后给出良品候选。提供者的读取结果不授予 Stock 写权，消费侧须在自己的最终事务中再次持有相应来源门。
6. `cp6_mes_exec_v1.events` 仅追加，保留完整确认输入、分段集合、计量、原始时间与时区、资源切点、目标和回执。作为发件原件随 MainOwnerOperationJournalV1 原命令及审计一并提交。普通新效果不走旧自动入库、倒冲或财务钩子。40001、40P01 只在已确认中止时整笔恢复。提交结果不明只允许查询原键。迁移只前滚，租户策略与原件保护触发器随目录核对。

## 写者和界面

|范围|写者及共同门|
|---|---|
|工单原下达、暂停|WorkOrderReleaseOwnerV1 维护根和暂停日志。下达状态由既有 PostgreSQL 触发器保护。新命令走当前准入，已提交原键恢复不重取新执行许可。|
|旧报工|ProductionResultService.cs 的 Start、Suspend、Resume、Complete、Report 都到 WriteOwnedAsync，另有 RecalculateProcessHoursAsync。ProductionResultService.Owner.cs 仅在已登记下达根拒绝上述入口。未下达的已建单和未登记对象继续原合同。旧表 ProductionResult 的 DTO、状态机与通知不变。|
|受控报工|ProductionResultController 的 GET execution/{no}、POST execution 和 GET execution/{root}/commands/{operation} 共用 mes-production-result 读门和服务端动作复核。封闭 JSON，禁止额外字段与重复属性。唯一写者为 ProductionExecutionLedgerV1.Append。|
|旧页面及读取|ProductionResultEntryView 查询工单后加载执行面板。已确认受控时隐藏旧操作。未登记工单保留原面板。旧列表、工时、财务恢复只解释旧事实，不从旧工序汇总推算本次产出。|

|比较对象|绑定字段|缺字段处理|
|---|---|---|
|工单与当前可执行项|工单号、根、快照、摘要、下达、发生、工序行、状态、前驱及当前 suspended|任一侧缺失或不一致不显示可提交动作。暂停时无新意图，历史成功与当前限制分列。|
|命令与原回执|operationId、全部意图字段、代次、域、时间、数量、版本及当前动作|两侧各核自有字段、非空、十进制字符串、UUID 值。状态或版本不匹配保留 UNKNOWN。|
|来源与产出|MES_SITE、MES_EXEC、MES-EXEC、MAT 各自的 owner、id、version、digest 和准确目标。材料逐域对照业务标识、版本、摘要及前驱。初次产出只认原命令第 1 版。|空值、错误 Owner、错键、错版或数量不符不清未决。产出摘要与单位仅检查合同格式，原意图没有独立预期值。|

执行面板不允许手工替换已确认现场原件。读取、刷新、换工单、换身份、权限变更、卸载均作废在途响应。写前同步存身份戳、键和正文。已知写前拒绝 REJECTED 保留业务原因，技术回滚 ROLLBACK 单独提示。两者允许原键原体重试或主动放弃后重读换键。异体冲突 CONFLICT 和结果未知 UNKNOWN 仅可查询，查无结果不改变原判定。匹配成功后清除原槽并重读当前工单。未决时切换工单保留原槽，身份变化时丢弃对应槽。没有强标签或单独可编辑的报工表单。

## 剩余出口

按 task-definitions.json 的直接依赖边共 15 项。

|任务|仍须采用或验证|
|---|---|
|WP05-24|专业评价与复测引用准确 Actual 和 Evidence。|
|WP05-31|DEV 逐实际使用、差异更正与释放。|
|WP05-35|REL 真实消费、超用更正、未决和结清。|
|WP05-37|量产反馈按真实群体、配置归集。|
|WP08-08|最终谱系、分批 allowance、质量总体及 Stock 消费。|
|WP08-11|排程全根组、当前资格和换机六阶段。|
|WP08-12|原时间槽、局部暂停、准确分窗和 OEE。|
|WP08-14|报工更正、返工、迟到、Basis 义务转移和副作用恢复。|
|WP08-18|正式生产许可、DEV 多限制与真实专业上下游接线。|
|WP09-05|过程与最终检验任务及测量复核。|
|WP11-40|真实工时、计量谱系和成本原子应用。|
|WP11-53|实际工作量折旧及完整期间 Claim。|
|WP14-05|追加料、报工、质量、入库和领料跨域联调。|
|WP14-08|跨域撤权、未知提交、迟到与恢复专项。|
|WP14-09|旧写者切换和应用回退演练。|

## 实测索引与复用边界

原开发证据根为 `D:/CP6-test-artifacts/WP08-07/exec-20261220T141825Z/`。R1 证据根为 `D:/CP6-test-artifacts/WP08-07/r1-20261221T014040Z/`。下表除页面用例 V 外均为 CP6.Tests/Mes 下 `ProductionExecution` 前缀文件内的实际探针。结果见后文。AC 表中涉及 R 的步骤仅说明长用例的检查内容，未完成的 R 不作为实测通过依据。

|代号|文件、用例及核对点|
|---|---|
|P|PostgreSqlTests.cs:21，Wp0807_two_operations_keep_two_hundreds_but_release_only_the_generating_hundred。两工序、前驱、原结果、40001、提交后失联、材料后继和最终量。|
|N|PostgreSqlTests.cs:122，Wp0807_exact_scope_generation_resources_classification_and_meter_reject_no_partial_effect。错交期、发生、代次、资源、限制、缩量、分类与最终拒绝。|
|T|PostgreSqlTests.cs:175，Wp0807_registered_material_domain_shares_one_chain_across_two_exact_targets。同域双目标、映射完整性、首版和后继。|
|D|PostgreSqlTests.cs:227，Wp0807_same_selector_separate_domains_and_same_code_distinct_occurrences。同口径不同域、跨根登记和同代码不同工艺发生。|
|A|BoundaryTests.cs:21，Wp0807_recovery_unknown_missing_revoked_and_foreign_are_indistinguishable。缺键、跨租户、专业撤权、动作撤权、菜单停用。|
|L|BoundaryTests.cs:74，Wp0807_release_registration_stops_legacy_and_suspended_commands_and_preserves_original。旧入口、暂停、封闭 JSON 和历史恢复。|
|C|BoundaryTests.cs:120，Wp0807_concurrent_commands_one_physical_share_only_once。双连接异键竞争。|
|S|BoundaryTests.cs:141，Wp0807_committed_cut_savepoints_and_lock_registration_in_both_orders。四种暂存情形、两序锁计数和已提交切点。|
|F|BoundaryTests.cs:201，Wp0807_pending_machine_conflict_blocks_new_report_but_not_committed_start。运行后出现相交停机，保原开工，阻新报工。|
|M|MigrationTests.cs:11，Wp0807_forward_retains_originals_and_acl_follows_direct_business_grantee。逐份摘要、直接授权、租户、继承与撤组，直接写库验证重复登记、来源修订、发生及前驱。|
|R|ReleaseTests.cs:13，Wp0807_real_release_holds_original_routing_claim_and_blocks_after_suspension。全链独立组达到 900 秒上限，无 TRX，留给夜间全量。本次不重复长组。|
|V|ProductionExecutionPanel.spec.ts 的工序执行、执行恢复边界，以及 ProductionInboundOwner.spec.ts 仅两条旧报工回归。|
|X|PredecessorTests.cs:9，Wp0807_cross_domain_successor_requires_exact_end_and_registered_share_until_commit。SC07 分域承接、错误绑定、最终撤权与守恒。|
|Y|PredecessorTests.cs:105，Wp0807_cross_domain_same_code_cannot_claim_unit_start_again_even_with_a_second_grant。同号不同发生，第二道另有首次投入额度仍不得重复计量。|

工程联验分两层。P、N 等隔离用例按 WP08-05 已采用的 AssembleIntake 输入边界提供模拟工程、REL、生产意图、专业下达输入、资源许可、人员、计量原件和计划份额。下达及暂停使用明确标记的同合同模拟记录。实际调用 WO 组装、建单、承接、MAT 读取、运行与停机 Owner、权限、执行、计量、原命令、Outbox 和 PostgreSQL。没有替代计量决定或预填最终数量。未重新执行历史超限的非空送审，未放宽审批限制。

ENG-ROU-01 AC-CFG-015 在本卡只核制造快照、冻结工序、准确 Task、资源与额度的消费。MES-RES-01 对照 [WP08-02](../WP08-02/AC-CROSSWALK.md) 和 F 复用真实事实切点与权限。前置下达证明见 [WP08-04b 的独立回归](../WP08-04b/DELIVERY.md#r1-双根复验) 第 178–186 行，历史 P 的 3903.2 秒仅说明前置门曾单独通过。全链 R 运行中的候选随后调整了隔离时钟精度、登记核对及页面回执字段。仍未证明本次候选的整条签署至执行链。生产真实现场提供者、跨主机采用和远端操作不在本轮。

## 原开发验证结果

|验证|结果与证据|
|---|---|
|十项目 Release|build4.log，/m:2，0 错误、314 警告。受测代码暂存树 bfd5d8b27a980b71f605400244c644e5fe1037b6，后续只补交付记录。|
|后端必要组|final/summary.json 和 results/p001.trx、p002.trx、p003.trx 合计 28/28，0 跳过。普通 16 项含权限反射 5、旧状态机 5、工时 4、旧完工 2。Core 与依赖目录各 1。隔离业务 10 项含 P、N、A、L、C、S、F、M 和两条旧 Owner／完工回归。|
|失败及复验|build1.log 的 Json 命名冲突已修正。probe1 为 5/6，M 的隔离旧日志用空字节触发已有要求的 JSON 解析。改用合法 JSON 后 M 在 final 通过。release/summary.json 的 R 为 timeout，未计入 28 项。|
|前端|初次组件缺失、HTTP 模拟牵入路由分别见 red-web、web1、legacy-web 日志。web-final.log 新增 8 项和旧报工 2 项全部通过，同文件其他 7 项由过滤器排除。type-final.log 对应 vue-tsc 退出 0。|
|浏览器|首次隔离页面加载未找到按钮，未提交。调整隔离打包构建常量与加载等待后，以 final 业务组导出的 execution.json 完成一次 Edge 回放。只模拟身份、HTTP 传输和原命令号，按实际请求完整比对。browser-final.log 为 375 像素、1 写 2 读、两道各 100。截图 execution.png。|
|隔离清理|pg-verified.json 复核实际 TRX 计数、摘要、运行器清理和端口 55471–55479 释放。|

## R1 增量验证

本地原头 `5fc8c9ed7b7b7c9ed0d6f67a38af052d656314fb` 已含主线 `9ba10337757293a756b01412148d1b9ad606278b`。此前夹具每条事件换稳定发生，原绿测没有证明 SC07 同发生。独立复核 `D:/CP6-test-artifacts/WP08-07-VERIFY/occ1.log` 记载开工后首报 40 被拒，`panel.log` 记载计量拒绝卡在未决、暂停未披露和第 2 版误收。材料按义务分配业务标识为静态发现。以上失败保留，未重复跑原失败输入。

|范围|本轮结果及证据|
|---|---|
|本地构建与 PG18|十项目 Release，/m:2，build.log 为 0 错误、314 警告。pg/summary.json 共 12/12，0 失败、0 跳过。p001.trx 两项目录门禁，p002.trx 十项业务及前滚。|
|发生与计量|P 用稳定的两次工序发生完成七次操作，首道新增 40、60，第二道报 100，首次投入合计 100，只有第二道提供候选 100，未自动入库。N、D、C、M 覆盖错换、重复、同代码不同工序、跨根、并发及数据库约束。|
|材料|T、D 使用两条真实 WO 材料行及 MAT 承接。模拟已登记的累计来源域，实测同域共享依据、分目标后继、异域隔离、映射缺失或互换拒绝。没有模拟执行结果或下游应用成功。|
|恢复与展示|L 已暂停时禁止新效果，按原键查询和重放均保留原成功。web.log 面板 15/15，type.log 对应 vue-tsc 退出 0。错版产出和未知 409 不能解除未决，计量拒绝可原体重试或放弃。|
|一次 Edge 回放|replay.mjs 使用 P 导出的 execution.json，模拟身份、权限、传输、写前计量拒绝、错版、查无结果及后续暂停。375 像素下两次写入均匹配原键原体，查回正确第 1 版后分列历史与当前状态。见 replay.log、paused.png。|

未变的旧权限、状态机、工时、完工与旧页面回归复用原开发 final 和 web-final.log，不计入本轮通过数。R 只将模拟后继改为引用开工发生，原 900 秒超时继续未证，不重跑整链。未验证生产接线、跨主机采用、完整修订闭环或下游正式消费。

未跑全量、远端验证、真实账户或生产库。受控主线、跨机复核、推送、PR、合并、席位及台账操作由总控接续。

## R2 跨工序前驱

原头 `075795187428d567418693125e7c1d8799d934ae` 的 P 仅证共用物理域。独立复核 `D:/CP6-test-artifacts/WP08-07-VERIFY-R1/sc07-domain.log:1–6` 记录 OP10 已结束，OP20 分域后读、写均被拒绝，仍为 4 条事件。SC07 依据见 [设计手册](../../../design-handbook/modules/MES-EXEC-01.md) 第 142 行及已核归档第 868–870、5239–5341、6001–6028、6440–6476 行。

按冻结工艺的 `DependsOn` 查同租户、同根、准确工艺发生的已提交头，核工序行、完工动作、结束状态及原命令日志。当前意图读取、新写入和写入最终复核共用此判定。现场 Owner 持有并最终确认分域承接登记 `Transfers`。每条登记绑定根、原预约、范围、单位、物理区间、两端工艺发生、代次、域、稳定发生以及前驱完工命令和回执摘要。提供登记时须覆盖全部直接前驱，每条恰好一次。只有同域同份额可省略登记，省略时保留旧摘要。客户端不能填写映射。开工后不可改域或换映射，承接同批不能再次认领首次投入。

本轮证据根为 `D:/CP6-test-artifacts/WP08-07/r2-20261221T022759Z/`。十项目 Release 构建一次，314 个警告，0 个错误。隔离 PG18 的 X、Y、P、D、N 共 5/5 通过，0 失败、0 跳过。见 `build.log`、`backend-input.txt`、`pg/partitions.json`、`pg/summary.json` 和 `pg/results/p001.trx`。

X 按现场合同模拟登记，OP10 固定发生累计 40→100，增量 40、60。前驱已报满但未结束、登记缺失或重复、错根、错发生、错回执、错时序及等长错位份额均在读写两侧拒绝。最终撤销前驱披露权后仍为 4 条事件，查不到被撤销的命令。恢复权限后同键开工，独立域 OP20 报工、结束 100。共 7 条事件，首次投入合计 100，只有 OP20 生成候选 100，库存和旧报工未增加。Y 另给同号后继独立首次投入额度，读写均拒绝。P、D、N 保留同域、同号不同发生及绑定回归。

专业输入沿用上文模拟边界。未提供映射而只替换域仍被拒绝。R1 的其他 PG、页面、类型及回放证据按未受影响部分复用。未重跑长链 R，未联验真实现场登记、完整 WO 登记协议或下游采用。
