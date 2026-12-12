# WP04-08 执行自查

逐项对应 `D:/CP6-test-artifacts/COORD/EXEC-SELFCHECK-20261202.md` A–H。运行计数、TRX、端口和主线归属见 [交付报告](DELIVERY.md)。

| 项 | 证据 |
| --- | --- |
| A1 | `EstimateCalculationOwnerV2.cs:128，EstimateCalc2PostgreSqlTests.cs:13`。`EstimateCalculationOwnerV2.LoadCalculationRun` 先走 `ReadFull` 再查子键。HTTP 探针对照不存在根、子 Run、命令键与实际撤权后的 Run、命令和 POST 回放，检查同体 404。 |
| A2 | `EstimateCalculationOwnerV2.cs:111，EstimateCalculationPanel.vue:154`。`ReadCalculationCommand` 检查原 Actor、普通估算范围及准确 Run 原件；A19 未观察到原键时统一缺失。前端保留键，原键查询缺失不证明未生效。 |
| A3 | `EstimateDraftOwnerV2.cs:279，EstimateCalculationOwnerV2.cs:128`。A10 原键、A11、A19 使用 WP04-07 的 `DraftAccess`、`ReadFull` 和 `RequireDraftDisclosure`。历史 Run 的披露门读取其准确草稿修订。 |
| A4 | `EstimateDraftPermissionRoutesTests.cs:11`。`EstimateDraftPermissionRoutesTests.EstimateDraft_routes_require_the_authenticated_estimate_owner` 按 HTTP 动词＋完整路径登记两个新端点。 |
| B1 | `EstimateCalcController.cs:15，EstimateSheetPriceOwnerV2.cs:160`。原 `api/estimate-calcs` 和 `EstimateCalcService` 沿原实现。旧 PRICE 的独立运行结果仍从原价格入口恢复。 |
| B2 | `EstimateCalcController.cs:245，EstimateCalculationContractV2.cs:5`。原试算 DTO 及入口未改动。新 v2 A10 使用独立封闭 DTO；原 A19 草稿回执先分流为原外封套。 |
| B3 | `EstimateDraftContractV2.cs:36，EstimateDraftCopyV2.cs:9`。注册的 v2 草稿新增可选逐档手工价和材料 coverage；历史快照缺这些扩展时仍可读取。依原 CALC2 规范，要计算需补齐准确证据。 |
| C1 | `EstimateCalculationInputV2.cs:34，estimateCalculationRecovery.ts:96`。估算、命令、Run、Binding 使用 `Guid`，Owner 的来源版本原值保留。组件通过 `calculationUuid` 按值匹配，按原摘要匹配版本。 |
| C2 | `EstimateCalcController.cs:272，EstimateCalculationOwnerV2.cs:45`。Idempotency-Key 复用 `DraftKey` 的 D 形规范，预计修订沿用 EST 安全整数，If-Match 用保存草稿原强标签。 |
| C3 | `EstimateCalc2PostgreSqlTests.cs:13，EstimateCalculationPanel.spec.ts:64`。`saved_draft_has_one_explainable_run_and_exact_tiers` 用大写 D 形查询原键；Vue 回执比较也有大小写探针。 |
| D1 | `20261212015000_EstimateCalculationV2.cs:33，EstimateCalc2MigrationPostgreSqlTests.cs:12`。`20261212015000_EstimateCalculationV2` 从草稿与原结果账的直接 ACL 及 schema USAGE 交集派生。前滚 ACL 探针验证默认直授清除。 |
| D2 | `EstimateCalc2MigrationPostgreSqlTests.cs:12`。只持草稿读取或缺原结果账 schema USAGE 的角色查不到 Run，见 `forward_preserves_draft_and_derives_run_permissions_from_original_roles`。 |
| D3 | `EstimateCalc2MigrationPostgreSqlTests.cs:12`。同一探针检查 PUBLIC、纯成员直接授权为零，继承有效时写读正常，撤组后失权。 |
| D4 | `EstimateCalc2MigrationPostgreSqlTests.cs:12`。同一探针固定迁移前原件摘要，迁移后逐份相等；Run 禁 UPDATE/DELETE/TRUNCATE。生成器回读 Core 审查目录。 |
| E1 | `EstimateCalculationPanel.vue:154，EstimateCalculationPanel.spec.ts:76`。`EstimateCalculationPanel` 提交前按估算／修订在 sessionStorage 保存原键、原正文、强标签和 identityStamp；刷新或换身份均重新核对。 |
| E2 | `EstimateCalculationPanel.vue:202`。技术回滚保原意图可重试；浏览器超时保原意图可查。收到可确认的业务前置拒绝或核对完整结果时清对应记录。 |
| E3 | `EstimateCalculationPanel.vue:128，EstimateDraftSourceDetails.spec.ts:32`。撤销在途请求并核当前身份戳、草稿修订和摘要。Vitest 覆盖来源页切换时的迟到成功及失败、计算面板切换身份和原结果恢复。 |
| E4 | `EstimateCalculationPanel.vue:128，EstimateDraftSourceDetails.vue:151`。当前 Vue 是保存草稿的读取与计算页。来源刷新、路由换对象／修订、读取权变化、身份切换和离开页面均使视图的在途操作失效。按估算和修订保存原意图，原键可在正确页面恢复。 |
| E5 | `EstimateCalculationPanel.vue:94，EstimateCalculationPanel.vue:202`。`EstimateCalculationPanel` 依 Owner 错误码显示业务缺口、刷新、原键查询或同键技术重试。A10 的前置拒绝零业务提交；记录的终态为 COMMITTED。 |
| E6 | `estimateCalculationRecovery.ts:140，EstimateCalculationPanel.spec.ts:64`。见下方回执比较表。Vitest 同时覆盖两边同缺、仅意图缺、仅回执缺和非有限数字。 |
| F1 | `EstimateCalculationOwnerV2.cs:69，EstimateCalc2ProbesPostgreSqlTests.cs:123`。外层 WP02-10 Main Owner 执行事务。Run、输入、Guard 和原命令一起提交；`CalculationJournalFault` 在 Run 暂存后触发命令账失败，核无孤儿。 |
| F2 | `EstimateSheetPriceOwnerV2.cs:332，EstimateCalc2ProbesPostgreSqlTests.cs:123`。`CalculationJournalFault` 在原命令账写入时注入 PostgreSQL 40001，透过同键整笔重试。既有 `Retry` 同样处理 40P01。真实提交回包故障由 `SheetPriceCommitProbe` 注入，查回原键返回同 Run。 |
| F3 | `EstimateCalc2ProbesPostgreSqlTests.cs:123，EstimateCalc2MaterialPostgreSqlTests.cs:136`。价格撤销及 BOM 新修订探针证明来源集合任一失效即零新增 Run；原命令账写入失败覆盖已执行第一写入的不完整事务。 |
| G1 | `AC-CROSSWALK.md:5，DELIVERY.md:51`。[原验收对照](AC-CROSSWALK.md) 逐项覆盖两个改挂缺口；直接后继和领域剩余出口见 DELIVERY。 |
| G2 | `EstimateCalcController.cs:253，EstimateCalc2PostgreSqlTests.cs:13`。估算来源页通过已保存正文启动并查询 CALC2，实际 API/PG 探针与 Vue 消费路径相互对应。封存和消费者采用由相应后继接续。 |

## 回执比较

| 路径 | 必需成员 | 缺字段处理 |
| --- | --- | --- |
| POST 原回执和 A19 读回 | 原键、估算 ID、修订、强标签、输入摘要、公式摘要、COMMITTED、Run ID、RunNo、结果摘要 | `matchesCalculationReceipt` 先验证意图和值侧字段均存在且非空。整数必须安全、有限且为正。缺任一项不更新页面，不删除原键。 |
| POST Run 或 A11 Run | 估算 ID、修订、公式摘要、Run ID、RunNo、输入/结果摘要、各档显示必需字段 | `matchesCalculationRun` 双侧检查引用完整后逐字段验值。数量和金额为非空十进制字符串，明确定义的可空槽接受 null。 |
| 身份、入口和请求代次 | 当前 identityStamp、估算与修订、强标签、输入摘要、当前请求 | `matchesCalculationIntent` 联合 AbortController 及当前身份检查。未命中丢弃响应；切换和迟到错误使用相同判定。 |

## H 节探针

| 项 | 探针与结果原件 |
| --- | --- |
| H1 | `EstimateCalc2ProbesPostgreSqlTests.cs:16`。`self_writes_and_late_commits_do_not_enter_the_committed_cut` 将真实草稿原件写在保存点内，切点签发拒绝。双连接先签切点、后提交来源，原切点不包含后来原件。首轮集成在 IAM 合法协调根写入后错误拒绝，调整为仅区分协调根与业务自写后，`green-api2.trx` 转绿。另在价格探针的提交栅栏处查真实锁键，保护从 Guard 延续到提交。 |
| H2 | `EstimateCalc2PostgreSqlTests.cs:13`。`saved_draft_has_one_explainable_run_and_exact_tiers` 比较缺失根、Run、原键以及撤权后的 A11、A19、同键回放。固定基线 `red-api-retry.trx` 缺计算入口，候选实际进入 Run 与对照路径。 |
| H3 | `EstimateCalc2ProbesPostgreSqlTests.cs:48`。`physical_draft_lock_is_shared_and_reacquired_after_savepoint` 在真实 PostgreSQL 对物理获取函数计数，两参加者合计一次，另一连接不能拿同一锁；保存点回滚后可拿，重进再取一次。已有 WP04-06 锁协议由本卡复用。 |
| H4 | `EstimateCalc2ProbesPostgreSqlTests.cs:100`。`other_root_strong_tag_and_missing_cost_yield_zero_runs` 同修订拿 A 标签计算 B，返回 STALE，零 Run；随后 B 正确标签走缺项判定。 |
| H5 | `EstimateCalc2PostgreSqlTests.cs:13，EstimateCalc2MaterialPostgreSqlTests.cs:13`。HTTP 算术探针按原规范独立计算 FormulaDigest、inputDigest，与 A10/历史 Run/原键往返；错误 FormulaDigest 被拒。材料与 Main 探针沿用绑定 ref、当前准入回执和原件版本；相同输入/修订/公式的第二命令只产生回执。 |
| H6 | `EstimateCalc2MaterialPostgreSqlTests.cs:13，EstimateCalculationMathV2.cs:204`。服务档核舍偶、显式零价、COST_ONLY；纸材档核 2350/4500、M2/CASE/JOB 分项与固定耗用、错覆盖、毛利、超上限零新 Run；模拟材料探针核原毛用量、旧 BOM 失效和零新增。 |
| H7 | N/A。卡类型为 CODE，运行探针与依赖登记逐项记录。 |
