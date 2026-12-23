# WP10-44 固定库存报表

执行登记为 WP10-44x，Main 的 DEV-4，分支 codex/wp10-44x。派工基线 959771915de0ea41763aaa3f66a5eb843fab78ff。依据[任务定义](../../task-definitions.json)、[原卡](../../task-plans/WP10.md#wp10-44)、[仓储报表](../../../design-handbook/modules/WMS-ANALYTICS-01.md)和[原验收目录](../../assessments/20261011/catalogs/operations.json)第 161503–161789 行。

## 使用和边界

在“库存与流水记录”选择库存池。选入本页只填入本页的明确编号，可继续编辑，不能据此声称覆盖全仓。固定报表只回答所选范围。实际库存切点设有 200 池和 20000 项来源事实的上限，超限提示缩小范围。不将几次独立取数拼成同一份全量。

|口径|输入与结果|
|---|---|
|当前库存|新建 Stock 切点，使用其原观察时间。未选用途时可用量为未评估。若需可用量，先通过本人有权读取的已授权库存切点核对准确用途和适用池。|
|当时已知|引用原报表编号和准确业务截止时间。取原切点的完整向量和全部原页，只纳入当时已知且已生效的实物腿。不能以时间字符串臆造原向量。|
|更正后重算|必须明确选择经核准的用途和业务截止时间。新建 EFFECTIVE_RESTATED 切点，更正按原生生效时刻和逆腿纳入。原件和原报告不变。|

用途上下文用原 Stock 切点编号、内容摘要、授权池和四字段绑定，需求和技术要求显式允许空值。原始入库目的不能代填本次动作。Stock 对指定用途执行当前准入检查，正式宿主缺专业提供者时不生成该用途报表。历史控制缺少业务时点证据时不披露今天的分配量或可用量。金额和币种未取得 Finance 权威估值，一律留空并说明原因。报表不调用当前均价，不以交易单价、估算或默认币种替代。

实物、在途、外部存放和消耗按原位置与有符号账腿分列。非库位腿的池只锚定来源。自有、客户和供应商寄售分别保存，无法确定的货主不纳入自有合计。仅合计同货主、基本单位、版本及位置的已知量，明细按 21 位、汇总按 38 位限制八位定点量。来源的 schema、摘要域、原生水位、纠正关系和区间可以展开查看。

运营卡在一次受原表锁保护的读取中固定三类单据表头，按库房而非库存池统计。入库 1、2，发运 Type=2 且状态 1、2、3，未结盘点 0–3，待审批为其中的 3。盘点两卡不可相加。入库、发运先核 space-site 当前读权和完整范围，再使用受信任配置 WmsAnalyticsCalendars.Sites 中的 TenantId、SiteId、TimeZone、Revision 和有效 Space_Site 映射。无法确认当地日期、权限或完整范围时标未知。历史报表不拼入今天的运营数据。跨来源仅保存各自的观察依据，不宣称全局原子。

## 入口和写者

|入口|权限及改变范围|
|---|---|
|原 report-center/owner-v1/stocks、transactions 与月报、ABC、呆滞、进出库记录及五个 CSV|原 ReportCenterService、ReportCenterService.Owner 和控制器方法不变。PostgreSQL 旧聚合和旧导出仍按原合同拒绝，普通记录不提升为历史快照。|
|GET analytics-v1/contexts/{cut}/{anchor}|按当前 actor、实际租户、报表和库存范围回读已授权用途，不从页面自报的业务引用生成资格。|
|POST analytics-v1/reports/{id} 与同号 resume|原键写入本域请求，固定定义、条件、池、双时间、用途和计划切点。Stock 只通过原生捕获与回读保存读取证据。报表原子保存完整行、来源、合计、运营成员、状态和回执。|
|GET analytics-v1/reports/{id}|重核当前权限、来源披露及原件，分页绑定身份、授权版本和快照。原意图存在但尚未发布时仅返回正在生成。|
|POST analytics-v1/exports/{id} 与同号 resume，GET 原编号与 download|按原快照单独登记导出意图。申请、生成和下载逐次核读权及导出动作。固定字节、行数、摘要和到期时间。JSON 保留原值，CSV 文本列防止公式解释，原值 JSON 保留量义，不给长期直链。|

新路由均位于 /api/wms/report-center 下。沿用 wms-report-center 和 wms-stock 的 query 及现有字段权。新动作 analytics.aggregate 和 analytics.evidence 分别保护合计与来源，历史另需 analytics.history，导出另需 export。已有菜单动作只补定义，不发角色授权。受限金额始终不输出。未新增表、函数或后台特权身份。

事务复用 OperationsOwnerV1 的 IAM 门、业务表和主数据表锁、来源授权及提交终检。意图、快照、导出请求和制品分别记录在 MainOwnerOperationJournalV1，业务地址含可信环境、主体和操作号，租户列保持原约束。用顶层事务号排除本事务保存点暂存。库存公开捕获在两个报表事务之间单独完成，发布前按同一已提交原件复核库存读门。只有确认中止的 40001、40P01 整笔重试，未知提交按原号查回。没有预留、入库、过账、调账、补偿或库位优化写入。

## 剩余出口

以下为 task-definitions.json 中直接依赖 WP10-44 的全部 7 条边。本卡不关闭 WMS-ANALYTICS-01。

|后继|定义行|需继续验证的实际采用|
|---|---:|---|
|WP10-45|21358|完整月报、ABC 的真实发生和排序、库龄、呆滞、桥健康分母、完整指标发布与展示。|
|WP14-04|32096|采购、收货、质量和供给变化的实际跨域报表。|
|WP14-05|32281|制造领料、追加料、报工和质量入库的实际来源。|
|WP14-06|32488|财务权威估值、原义务、退货纠正和关账联验。|
|WP14-07|32756|工程、审批、空间位置和实际用途专业依据。|
|WP14-08|33110|跨域撤权、迟到、原键恢复及多来源一致性。|
|WP14-09|33520|独占隔离副本前滚、旧写者兼容及切换回退演练。|

## 页面回执与恢复

新区域使用 ReportAnalyticsPanel.vue、useReportAnalytics.ts 和 types/wms/reportAnalytics.ts。先验证外层响应摘要，再使用与服务端匹配的字段和已有原件核对。摘要用于核对传输内容，不授予任何读写权限。

|入口|比较与时效|缺字段处理|
|---|---|---|
|载入指定用途|校验原切点、池集合、版本、允许的求值口径、动作及三类引用。变更池或用途编号立即撤下旧问题和结果。|需求和技术引用可显式为 null。缺字段、空串、无效摘要拒绝采用。|
|创建、续办、原键回读|同一验证器检查操作号和整份冻结请求。UUID 按值比较，时间按准确瞬间和小数精度校验。完整保留用途和生效时间。|原意图和响应两侧先各自验证。单缺、同缺、非法数值或版本不明均不清原键。|
|翻页|绑定当前身份、原报表、完整请求、主清单、摘要、总数、合计和卡片。仅偏移、后继游标及本页的行和来源随页变化。|数量未知必须有原因。非已知可用量不允许显示数值。来源头与原引用逐字段核对。|
|生成和下载|绑定原操作、快照编号、摘要、格式和行数。下载前复核当前授权，浏览器核对长度和 SHA-256 后才保存。|缺操作、摘要、类型、数量或过期时点不认定成功。|

发出写请求前按 identityStamp 同步保留编号、原正文、阶段及导出依据。未明时显示查回操作，重新挂载不发起写入。仅已登记的请求可以按服务器返回的进行中状态继续。明确回滚才可原号同体重试。切换身份丢弃旧记录。切换模式、池、用途、业务时间、原报表、查回编号、页面卸载或权限变化会作废旧请求序号。选入本页与手工编辑统一走同一监听。没有可绕过的清稿按钮或另存入口。直接返回、原编号查询和续办使用同一结果核对函数。

## 验收覆盖分工

对应 operations.json 中 WMS-ANALYTICS-01 的 18 条原 AC 和原文 145、172 行。下列用例名均省略 WP1044_ 前缀，运行结果另列。提供者已有代码和参考场景不抵本卡的消费者实测。

|原验收|本卡核查点|未核销部分|
|---|---|---|
|AC01|as_known_late_correction_exclusive_boundary_and_current_disclosure 对比原流水数，检查报表写者只有本域原件和 Stock 读取证据。|WP10-45 指标发布无副作用联验。|
|AC02|physical_100_ship_30_transit_and_consumed_preserve_signed_legs 走真实数量账 100 减 30 得 70。real_claim_distinct_questions_incomplete_source_and_unconfigured_host 用实际 Claim 及独立用途查可用量。|完整月报开闭平衡归 WP10-45。|
|AC03|实测仓内 55 加有符号调整 −5 得 50。同仓转移后仍为 50，跨仓两侧各为 40 和 10，合并仍为 50。转移后重复区间不得计量。|后继核完整月报范围与差异解释。|
|AC04|当时已知 100，业务月末 23:59:59.999 生效，较晚纠正后重述为 95。次月 00:00 的 10 不进入旧月。|整份月报的多站点自然月归后继。|
|AC05|ReportAbcPolicyV1.cs 的 END_CUMULATIVE_LE_V1 以末项累计判定。精度用例覆盖 80%、95%、100% 和非法分母。SlottingAbcV1.cs 第 11 行仍为 SLOT_PREFIX_LT_V1。|真实分组、排序、发布和页面解释由 WP10-45 与 WP10-28 分别验收。|
|AC06|保留有符号腿、发生、原引用和操作身份。按单位和版本隔离合计。|8/1/1 稳定同分、真实拆腿频次和完整分母归后继。|
|AC07|保留根和有效事件依据。|按根计算两种呆滞归后继。|
|AC08|基本单位和版本分组核对。|年龄四桶、未知桶与守恒归后继。|
|AC09|当时已知按原向量和有效日截取，未来业务事实不提前计入。|缺原入管来源和未来异常年龄归后继。|
|AC10|保留移动前后的原根范围。|位置停留与原始库龄归后继。|
|AC11|独立来源观察，不把失败目录当作业务成功分母。|运输率 0.6、失败队列与业务成功率归后继。|
|AC12|不调用补偿或消息重放。|人工补偿、样本与完整总量归后继。|
|AC13|committed_intent_only_lost_reply_pages_and_tenant_boundary 逐页比对 102 个池的原集合、完整 JSON 和异快照游标。5001 个池走明确的 REPORT_LIMIT。|大规模实际指标的全量分母仍归后继。|
|AC14|真实提交后丢回包，查原号见正在生成，续办后原键重放不重复发布。savepoints_top_level_rollback_and_later_commit_are_not_prior_evidence 验证暂存与并发。|未上线独立后台调度，恢复由授权调用者按原号驱动。|
|AC15|组件实测刷新、重挂、快切、迟返、身份变化和原件回读。|本页没有实时推送和轮询。后继联验其余分析页面。|
|AC16|数量与金额知识分轴，保原始版本、向量和摘要域。ops_cards_header_identity_local_day_and_independent_failure 核对原表头。|真实 Finance 历史估值没有采用，保留金额未知。|
|AC17|真实用户、租户、仓库及原来源门，撤销专业披露、报表权限或导出后拒绝查回和下载。http_no_store_strict_request_original_and_revoked_body 核拒绝头和正文。|跨域全链撤权保留 WP14-08。|
|AC18|固定 schema 与摘要域，CSV 公式、控制字符和全角前缀按安全文本输出。|后继核对按指标逐项采用新 schema。|
|原文 145|同一原根和库存向量区分 MOVE、SHIP，无用途未评估、缺专业证据未知。各阶段绑定四字段及 evaluation。四张运营卡独立计数、历史留空。|ABC 同分与完整运营看板归 WP10-45。|
|原文 172|授权请求至原报告、原页及完整导出，限制证明不全时保留未知，补齐只影响新切点。|历史控制没有时间证据时仍未知，未声称已补齐历史 Claim。|

## 证据与模拟边界

本机证据目录为 D:/CP6-test-artifacts/WP10-44/exec-20261223T092958Z/。本轮只用隔离 PostgreSQL 18 和合成的业务资料。RMA、实物收货、数量过账、Claim、纠正、切点、权限、报表、原件、回执与恢复由真实实现执行。模拟仅为专业输入、独立批准依据、站点日历与传输故障。SimulatedAnalyticsControls 绑定主体、租户、根、池、版本、动作及原件披露，不注册到产品。隔离宿主无专业源时验证指定用途被拒，非生产接线验收。

库存提供者的预检见 stock-input-2.log 和 source-trace.txt。原程序集与两份基线源码摘要已匹配，五项输入中当前空用途可用，带时点的空用途重算被入口拒绝。重述只允许已选择的准确用途，无问题使用当前口径验证。原库存来源合同参见 [WP10-05](../WP10-05/ADOPTION.md) 和 [WP10-46](../WP10-46/DELIVERY.md)。[WP02-23](../WP02-23/DELIVERY.md) 的原生目录不包含正式完整桥指标。

## 本地验证记录

所有步骤经 D:/CP6-local/tools/heavy-guard.ps1，标签以 WP1044- 开头。每个步骤保留同名日志，PG 运行目录包含 summary.json、筛选清单和 TRX。未将失败、未发现或跳过计入通过。

|步骤|结果和复用依据|
|---|---|
|build、build-2、build-3|均为十项目 Release /m:2，已有离线还原输入，三个不同源码输入各构建一次。最终 313 条警告、0 个错误。本卡代码无新增编译警告。WP1044.slnx、final-backend-inputs.json 保留项目清单和最终源文件摘要。|
|pg-core|最初 5 项中 3 项通过、2 项失败。两个租户的测试准备按不同编号重复创建共享菜单，触发 IX_Sys_Menus_MenuKey。修正为按稳定业务键复用，并在原生权限表上逐租户登记动作。失败原件保留。|
|pg-owner|修正后 9/9，未跳过。包含交接的 5 条场景和提交、运营卡、HTTP、精度探针。真实类型序列化样本取自本组原知用例。|
|pg-confirm|最终 8/8，未跳过。增加站点读权、独立阈值、同仓与跨仓及负调整、字段撤权、零范围、来源变更和重复范围反例。提交探针对应的 Committed 方法和用例未改变，复用 pg-owner 的 WP1044_savepoints_top_level_rollback_and_later_commit_are_not_prior_evidence。|
|web-spec、web-panel|首次 345 项中 344 项通过。同身份重新挂载时先渲染了空白提交表单，修复为 onBeforeMount 中恢复。新面板复测 336/336。旧页面 9/9 复用首组，未重跑。|
|web-types|vue-tsc --build cp6.web/tsconfig.json --force --pretty false 退出 0。|
|browser、browser-check、browser-bound、browser-local|内置浏览器接入失败后改用隔离的 Edge 和项目 Playwright。前两次因打包别名未接上录制响应而未完成，随后一次启动前的样本绑定断言写错，未启动浏览器。修正后完成一次回放。实际面板使用隔离用户的权限集合及已录制的服务端原件，核大写编号、已知数量与未知金额、运营、来源、刷新、切换口径。证据为 browser.png、browser-ready.png 和 browser-local.log。未登录真实宿主。|

PG 入口为 python eng/development/run-cp6-tests.py，参数 --configuration Release --ports 55986-55993 --jobs 1 --no-build --timeout-seconds 900。新增组按 FullyQualifiedName 匹配 WP1044_，pg-confirm 排除已复用的保存点用例。前端为 vitest run --root cp6.web --maxWorkers=1，仅 ReportAnalyticsPanel.spec.ts 和 ReportCenterOwner.spec.ts。测试开始前新服务尚无类型，未为编译期缺类型单独构建红态。initial.txt 是存在性对照。上述运行均为本地开发证据。

pg-regression 共 28/28，无跳过。按当前工作流的本地验证方式，只选 WmsReportCenterServiceTests 7 项、WmsPermissionAttributeTests 3 项、Report_center_owner_ 16 项和 IdentityDirectoryCoreCatalogPostgresTests 下的 Reviewed_catalog_matches_packaged_migrations、Identity_dependencies_match_the_reviewed_definitions 两项。前滚用例独立重放本次迁移两遍，核对动作不重复、角色授权不变及旧库存原件摘要。pg-release.json 中本轮四个工作目录残留实例标记为 0，55986–55993 无监听。

按不重复计数口径，后端新增 9 项（最终输入 8 项和同输入复用 1 项）、受影响回归和目录 28 项，前端新面板 336 项与旧页面 9 项通过。输入复用只涉及未变代码或合同。样本来自 build-2 对应的 pg-owner，后续前端实际消费的 JSON 类型及校验合同未变。web-inputs.json 及 input-check.txt 记录输入核对。各次排锁和运行时间以 timeline.json 与派工回执为准，预检探针、构建与业务验证分列。

没有跑全量或每周回归，没有单组超出 900 秒。没有向生产注册模拟、没有连接真实库、发布、运行 Actions 或修改台账。未单独注入报表数据库序列化失败，未用耗时统计证明不存时间差，未实测已批准的 Finance 历史金额或默认宿主上完整专业限制来源。没有把已测的固定输入和报表阈值视为完整分析发布。当前只交本地候选，后续复核、分支交接与席位处置由主控负责。
