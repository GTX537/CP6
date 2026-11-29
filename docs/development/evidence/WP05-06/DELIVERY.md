# WP05-06 工具规格与实例双 Role 当前关联

> 同一 PR 的卡级 DONE 台账候选。生效条件见文末。[PR #1351](https://github.com/GTX537/CP6/pull/1351)

R1 返工移交时为 **READY-FOR-REVIEW**。Main 线 DEV-2，Owner `CP6-EXEC`，分支 `codex/wp05-06`。初轮基线为 `c585aa980f08a052593b099436eddf3f31f6f9cf`，起点为 `2026-11-29T06:15:20Z`。下文初轮运行记录保留原候选的结果，R1 结论单独登记。

## R1 实现前不变量

总控在 `122a2f0e` 复核发现 3 项失败。本轮已从原席位接续，按 `--no-ff` 合入 `origin/main@11a4a4f1278fa01cec7636f477b2fd042bd5908e`，合并提交 `12e018f46453e087b02cbb74331959ab1bf99fac`。AC-E08 为本卡直接验收项，38 条原 AC 的剩余出口沿用下表。

1. 关联读取只附带准确投影版、控制版、代次、轮次与双 Role 引用都相符的应用。证据页附带当前投影的应用，旧轮接收原件保留历史标记。两种 Role 顺序下均核对 v1／v2／v3 和撤回前后，确认历史仍可回读，撤回后的当前应用为空。
2. 序列化冲突重试整个写事务，每次重新检查原键和授权。关联写三次均收到 PostgreSQL 40001 时公开返回 HTTP 503 和 `TECHNICAL_RETRY`。应用写入耗尽必须保留原单槽、投影、Inbox 和原键 UNKNOWN。
3. 页面使用共享 `definitiveRejection` 判断明确拒绝。确定性 412 保留输入且清键。未知提交的持久记录仅含 `objectId`、`operationId`、`proposalId`，用户可以查询及关闭原操作，两个动作都不能重发提交。

## R1 返工结果

三项总控复核失败均已修复并通过定向验证。受验提交为 `dcbf91ea4746f1e2e747550b762af842e32030d5`，完整树为 `ecec074f111b4f76184cbf8be05838cc6575fe3a`。R1 相对合并提交改动 11 个文件。最终报告补记后的 HEAD、完整树、相对新 main 的 diff --stat 和末次席位复核保存在 [FINAL-STATE.json](D:/CP6-test-artifacts/WP05-06/exec-20261129T113720Z-r1/FINAL-STATE.json)。

| 复核项 | 修复位置与实际结果 |
| --- | --- |
| 历史投影与证据 | `ToolAssociationStoreV1.Evidence.cs:189` 将应用原件绑定到已确认的准确投影、控制版、代次、轮次和双引用。`ToolAssociationOwnerV1.cs:216` 的关联详情、历史与列表共用该规则。`ToolAssociationOwnerV1.Evidence.cs:75` 的证据分页沿用当前授权和投影，新增 `historicalReceiptIds` 标识本页过期向量的原接收回执，原件不变。实际 HTTP 在两种 Role 到达顺序下验证 v1/v2 无应用，v3 记录双方应用。撤回后 v1/v2/v3 仍表达当时事实，v3 可读历史应用，当前 v4 和证据页均无正面应用。见 `ToolAssociationReworkPostgreSqlTests.cs:23`。 |
| 应用写入 40001 耗尽 | `ToolAssociationOwnerV1.Evidence.cs:11` 复用 `EngineeringIterationService.cs:174` 的整笔重试。工程默认两次，关联所有写入口显式三次。实际 HTTP 在应用 INSERT 连续失败三次后返回 503 和 `TECHNICAL_RETRY`，原键仍 UNKNOWN，原单槽、投影版和 Inbox 保持原值，应用表零行。见 `ToolAssociationReworkPostgreSqlTests.cs:101`。既有提案、决定、重投、关闭及对等主体撤权回归一起通过。 |
| 组件恢复保护 | `toolAssociationRecovery.ts:55` 复用 main 的 `definitiveRejection`，`ToolAssociationPanel.vue:95` 提示技术冲突后查询原操作。组件对 503 技术重试和丢失应答逐项检查原始 localStorage 仅有三个准确 ID，从面板查询 UNKNOWN 后关闭同键，清键且提案仍只提交一次。另测带技术重试码、结果未知码和 Retry-After 的 409，保留确定性 412 清键、输入与版本检查。见 `ToolAssociationPanel.spec.ts:103`、`:130`。 |

| 定向验证 | 结果 | 原件 | SHA-256 |
| --- | --- | --- | --- |
| 本卡关联（含 R1 两项实际 HTTP 组合） | 28/28 通过 | [final-association/results.trx](D:/CP6-test-artifacts/WP05-06/exec-20261129T113720Z-r1/final-association/results.trx) | `64257e6de7694e33be63c0778fadb235dc28cf3676a8736c826b7853909066f2` |
| ERP 版模来源与技术规格 | 25/25 通过 | [final-erp-tool/results.trx](D:/CP6-test-artifacts/WP05-06/exec-20261129T113720Z-r1/final-erp-tool/results.trx) | `da38f1b7f28725ab64684aa35d67bfc3eeb20c45701bdfff04c58ac7eabf0b1b` |
| WP10-48 实例 | 14/14 通过 | [final-instance/results.trx](D:/CP6-test-artifacts/WP05-06/exec-20261129T113720Z-r1/final-instance/results.trx) | `ddf2754d51f4a44727c441e4dd1ebb0eb3749503d00a45fd770f41015da89e63` |
| ToolAssociationPanel.spec.ts | 34/34 通过 | [final-panel/vitest.json](D:/CP6-test-artifacts/WP05-06/exec-20261129T113720Z-r1/final-panel/vitest.json) | `7b34f60659ed71c49cc562bebb37b7762ded38957fa21a74cd60461d0f2b8e0d` |
| vue-tsc --build --force | 退出 0 | [final-types/output.log](D:/CP6-test-artifacts/WP05-06/exec-20261129T113720Z-r1/final-types/output.log) | `e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855` |
| Vite 构建 | 退出 0 | [final-vite/output.log](D:/CP6-test-artifacts/WP05-06/exec-20261129T113720Z-r1/final-vite/output.log) | `3ed5a3a5580f563cb902618cb87e7bcd26602be00c12bca70dfaad889e62ea87` |

每个定向组、组件、类型检查和 Vite 各执行一次。SDK 10.0.404 Release 锁定 restore 和 build 成功，编译 0 错误、252 条警告。后端三个组依次使用全新的 SIMULATED PostgreSQL 18 实例，均绑定 `127.0.0.1:55471`，停机后再启动下一组。前端在后端结束后执行。编译、数据库与前端源码快照位于本轮 C 盘临时目录。快照含根 `Directory.Build.props`，输入按 Git blob 核对。详细过滤器、命令、实际用例和起止时间见 [validation.json](D:/CP6-test-artifacts/WP05-06/exec-20261129T113720Z-r1/validation.json)。本轮未跑全量或使用修正复验额度，初轮全量结果属于其登记源码树。

8 个直接前置递归 16 项在新基线均为 DONE。原 AC 38/38 与总控复核目录一致，其中 AC-E08 本轮直接覆盖，AC-E03 沿用旧版模回归，其余 36 项仍按下表接续。此次 R1 没有增加或修改迁移。原交付的前滚迁移随分支保留且在本卡组再验一次。对照新主线完整差异检查通过，WP05-10 的合入文件没有返工编辑。

截至本报告补记，R1 用时 1843 秒，初轮已登记 8672 秒，累计 **10515 秒**。本地 `codex/wp05-06` 保留给总控复核。远端在 R1 开工时已有初轮分支 `122a2f0e`，本轮未推送、未创建 PR、未 finish。DEV-2 保持 ACTIVE。隔离库已停机，分配端口无监听，本轮临时目录已回收。最终移交时间与累计有效秒数另见 [最终状态](D:/CP6-test-artifacts/WP05-06/exec-20261129T113720Z-r1/FINAL-STATE.json)。

R1 交付相对 `origin/main@11a4a4f1` 的完整差异统计如下。

```text
.../Services/Plm/EngineeringIterationService.cs    |   4 +-
 CP6.Core/Services/Plm/ToolAssociationContractV1.cs |  13 +-
 .../Plm/ToolAssociationEvidenceContractV1.cs       |  32 +++
 .../Plm/ToolAssociationOwnerV1.Evidence.cs         |  82 ++++++
 CP6.Core/Services/Plm/ToolAssociationOwnerV1.cs    |  72 ++++--
 .../Plm/ToolAssociationStoreV1.Evidence.cs         | 220 ++++++++++++++++
 CP6.Core/Services/Plm/ToolAssociationStoreV1.cs    |   3 +-
 ...0261129070000_ToolAssociationCurrentRoundsV1.cs | 110 ++++++++
 ...AssociationEvidenceBoundariesPostgreSqlTests.cs | 217 ++++++++++++++++
 .../Erp/ToolAssociationReworkPostgreSqlTests.cs    | 147 +++++++++++
 .../Erp/ToolAssociationRoundsPostgreSqlTests.cs    | 279 +++++++++++++++++++++
 .../Controllers/Plm/ToolAssociationController.cs   |   6 +
 cp6.web/src/api/wms/toolAssociations.ts            |   3 +-
 cp6.web/src/auth/toolAssociationRecovery.ts        |  14 +-
 cp6.web/src/views/wms/ToolAssociationPanel.spec.ts | 100 +++++++-
 cp6.web/src/views/wms/ToolAssociationPanel.vue     |  44 ++--
 docs/development/evidence/WP05-06/DELIVERY.md      | 257 +++++++++++++++++++
 17 files changed, 1556 insertions(+), 47 deletions(-)
```

## 原卡范围及准入

按 [WP05-06 原卡](../../task-plans/WP05.md#wp05-06) 和 [任务定义](../../task-definitions.json) 实现：技术规格／版本与实例关联提案、真实 Owner schema 和不可变证据 Inbox；独立持久控制版、观察代次、轮次和投影版；完整双 Role 结果在真实 Owner HoldExact 与当前权限共同最终门下应用；相同回执去重、冲突隔离、旧轮只留历史。沿用 `ToolAssociationOwnerV1`、`ToolSpecificationOwnerV1` 和 WMS `ToolInstanceStoreV1` 的实际已采用合同及页面，不另造第二套规格和实物身份。

正向验收：同当前轮次的真实工程、实物 Role 产生 CONFIRMED 及应用回执；单 Role 到达不使另一 slot 无故过期；同 round 同 body 恢复原结果。反向验收：A 确认后 B 变化及迟到 A 不恢复确认；未知不显示撤销或确认；TTL、签名、先读后写或缺真实参与者保持 UNKNOWN／FENCED。

开工时 origin 为 `https://github.com/GTX537/CP6.git`，`git ls-remote` 核实 main 为上述基线、无同名远端分支。工作区入口完成重复任务／PR检查及 `start` 登记。8 个直接前置 S01-02、S01-07、S02-00、WP02-10、WP02-13、WP05-02、WP05-04、WP10-48 递归展开 16 项（含 WP02-13b）均 DONE，所列 Main 采用提交在基线祖先中。DEV-1 的 WP05-10 文件、`OperationsOwnerV1.cs`、FILE 提供者、台账和原卡均不修改。

原目标共有 38 条已恢复原 AC，逐条边界见下表。本卡承担规格与实例独立、同型号不同实例不继承资格、双 Role 当前证据及旧轮失效。商业联动、DOC 消费、影响／退役、VER／冻结与现场采用的完整链不因本卡自动完成。

## 代码写入前确定的不变量

1. **准确身份**：完整租户、提案、规格原版本／摘要、版模原生身份、工程产品原版本、实例原生版本／摘要和适用域共同构成 subject；不截断 No、不重定向 latest、不用同型号替代实例。
2. **独立版本轴**：控制版、observationGeneration、roundId、projectionRevision 分别持久化。单 Role 到达只更新本轮相应 slot；重新观察、控制变化、事实／权限失效才使旧轮失效。
3. **真实双 Role**：工程和实物 Role 从各自实际 Owner 动作、当前主体及原件生成封闭证据。完整同轮双 Role 才能应用 CONFIRMED；客户端声明、TTL、签名和先 GET 后保存均不替代真实参与者。
4. **共同最终门**：工程规格、版模来源、工程产品和实物实例准确头在同一实际 PostgreSQL 事务保护到提交；原决定主体及当前调用主体的动作、对象、字段、租户和源权限均复核。
5. **不可变 Inbox**：保留 Owner 原 bytes、原 native receipt、schema／adoption 绑定和 delivery 身份；同 delivery 同 body、同 native receipt 同 body 幂等；同键异文保留双方并隔离冲突，不能覆盖历史或重新确认。
6. **轮次应用原结果**：完整应用体包含准确 round／control／generation、双 Role 原引用。应用、投影历史、应用回执、RoundApplied 和命令原结果同事务。相同 round 相同 body 恢复原应用回执，异体隔离；旧 round／control／generation 仅记录历史并返回 STALE_OBSERVATION。
7. **未知和终态**：当前事实、权限或参与者缺证为 UNKNOWN／FENCED；不推断 REJECTED／REVOKED。明确拒绝／撤回保留既有控制语义，终态不能通过刷新或迟到证据复活；everConfirmed 只能 false→true。
8. **所有对外出口**：列表、详情、候选、证据、历史、原操作和关闭原操作均检查当前所需全部源读权与对象范围；隐藏字段及派生内容不能经摘要、原文或历史泄露。
9. **页面**：每类数据绑定全部所需读权，权限版本事件清空缓存及选择；写前先核可写性再登记原键；确定性 4xx 清除待恢复原键，未知提交只查原键。旧历史行不能执行当前动作。
10. **数据库和恢复**：只用隔离 PostgreSQL；新迁移函数撤销 PUBLIC EXECUTE。所有本卡写入口遇 SQLSTATE 40001 整笔重试（含授权与原键检查），耗尽返回明确可重试码，不映射为业务／授权结论；未知提交不盲重做。
11. **不扩大事实**：关联 CONFIRMED 不是技术发布、实例维护／校准合格、库存移动或 MES 执行许可；规格与实例原账和已有合同用例语义保持。

## 初轮验证计划

先写覆盖不变量的定向失败用例，再实现。组合矩阵为双 Role 顺序 × 同轮／旧轮 × 重投／异体 × 事实漂移／权限撤销 × 40001／未知提交，并验证真实对等 writer、同事务漂移、跨租户、字段和读权、前滚迁移原件不变。

开发只跑定向；最终源码候选仅跑一次派工范围全量（本卡、ERP 版模、WP05-02／04、WP10-48、OperationsOwner 和所改共享入口直接调用方）。必要修正后复验一次。Vue 定向后最终全量 Vitest 一次、vue-tsc 和 Vite；.NET 与前端顺序执行。SDK 10.0.404 Release，PostgreSQL 18，仅回环端口 55471–55479，SIMULATED 数据；restore/test 使用相同 artifacts 路径。C 盘构建及数据库临时目录回收，原件保存到 `D:/CP6-test-artifacts/WP05-06/exec-<UTC>/`。

## 对外出口及原命令处理

所有有对象的出口均由现有 `OperationsOwnerV1` 核对租户、当前主体、对象范围和字段可读性，读取原规格、版模、工程产品和实物需要四项 query：`plm-tool-specification`、`erp-plate-mold`、`plm-engineering-product`、`wms-plate-mold`。决定采用原决定主体当前权限，不用当前读取者的更大权限替代。所有 HTTP 出口保持认证、no-store；写入口由原实际 Program 的 CSRF 中间件保护。

| 出口（省略 `/api`） | 变化与权限／CAS／原键 |
| --- | --- |
| GET `/wms/specials/v1/tools/{id}/engineering-candidates` | 保留完整 No／Rev、分页和全部当前源读权；准确原引用，不自动选最新版。受新存储参与者保护检查影响，既有合同不变。 |
| GET `/wms/specials/v1/tools/{id}/engineering-links` | 保留先按对象范围过滤再分页；当前状态新增应用原件和 `isCurrent`。 |
| POST 同上 | 实物 `engineering-link`；原实例 `If-Match`、准确来源 HoldExact；新增持久 round；原 operationId 与完整原请求一起幂等。 |
| GET `/tool-associations/owner-v1/{id}?version=` | 当前／历史都核当前读权；历史 `isCurrent=false`，历史应用回执不作为当前确认。未取得新原生参与证明的迁移前确认显示 UNKNOWN。 |
| POST `/tool-specifications/owner-v1/instance-association-decisions` | 工程 `instance-associate`；保持原 ETag、subject／control／generation／round 检查。真实工程原决定、原生 envelope、Inbox；第二 Role 到齐才共同提交应用。 |
| POST `/wms/specials/v1/tools/engineering-link-decisions` | 实物 `engineering-link`；与工程独立 Owner／Role。同轮单 Role 不推进 generation；明确 REJECT／WITHDRAW 才终结，REFRESH 开新轮。 |
| GET `/tool-associations/owner-v1/operations/{id}` | 仅原命令主体可恢复；已提交原件继续要求全部当前源读权及对象范围。原 result bytes 未改写。 |
| POST `/tool-associations/owner-v1/operations/{id}/close` | 既有语义：只有尚未提交的本人原键可结束，不重发。未知键无对象，要求当前 WMS query；已有提交按上项披露。新增整笔 40001 重试。 |
| GET `/tool-associations/owner-v1/{id}/evidence?page=`（新增） | 全部当前源读权、对象／字段保护；每页 20 个不可变接收原回执及该当前轮应用原件。每页重新授权；不披露原 Owner 自由证据文本和授权 witness。 |
| POST `/tool-associations/owner-v1/{id}/evidence/redeliver`（新增） | 仅接受 `operationId/deliveryId/receipt(owner,id,version,digest)` 封闭输入；按准确原 Owner 要求对应写动作，并核全部当前源读权。真实原件必须来自本租户、本提案，浏览器不能提交任意 envelope／签名／批准布尔值。无需控制 ETag：只恢复接收／既有应用，发现失效或冲突可持久失效，不能重新确认；原键冲突及关闭行为沿用 journal。 |

所有写出口的 40001 最多执行三次完整事务，包含重取当前授权和原键检查；耗尽返回 HTTP 503 和 `TECHNICAL_RETRY`（R1 已按总控复核修正）。只识别实际原执行／提交的 PostgreSQL 40001；网络丢失提交应答及清理错误不作为自动重试依据。重投冲突与新决定入口共用 Inbox 判定，对所有可访问受影响提案一起隔离；任何对象授权失败整笔回滚。

保持既有 `Result.Applied` 表示本方命令已保存的含义；它不表示双 Role 已应用。新 `Application.RoundApplied=true` 只随完整双 Role 同事务应用原件产生，当前页面确认还须重新核验当前来源／权限和精确投影。此区分避免改写 WP10-48 的原命令合同。

原生 schema 由服务内实际 Role 适配器产生，包含 tenant／proposal／subject digest／round 原 query digest／control／generation、固定合同和 schema digest、准确 Owner adoption、原 receipt 与原决定 bytes。新增迁移 `20261129070000_ToolAssociationCurrentRoundsV1` 只新增四张证据表、不可变与一致性触发器；不回填旧证明、不增加业务授权，新增函数撤销 PUBLIC EXECUTE。前滚后旧 bytes／命令结果／授权原样保留。

## 38 条原 AC 与剩余出口

依据 [原 AC 目录](../../assessments/20261011/catalogs/engineering-oa.json)、[ENG-TOOL-01](../../../design-handbook/modules/ENG-TOOL-01.md) 和恢复的 `760c35b523260b23__ENG-TOOL-COMPATIBILITY.md`，并实际读取原 MSBBPA140／150 画面设计和单体试验工作簿。MSBBPA140 有 161 个编号行／160 个唯一编号（146 重复），MSBBPA150 有 113 个唯一编号；它们不是这 38 条 AC 的替代清单。旧工作簿的标签列数和尺寸精度与当前 X1 合同的差异已识别，属于 WP05-07 输出／兼容验收，本卡没有将原件判为不可恢复。

下表“未完成”表示本轮未运行该条完整跨模块原 AC；本卡子断言通过不关闭原 AC。列出的接续卡在派工基线均未 DONE；WP05-16 已 DONE，DOC 提供者已有交付，其消费者剩余任务明确归 WP05-07。

| 原 AC | 本卡覆盖及未完成出口 |
| --- | --- |
| AC-PLM-PG03-A031 | 准确实例与规格关联；**未完成**整段 T1 本次使用／工单限制，接 WP10-36、WP05-32／42。关联不是使用许可。 |
| AC-PLM-PG03-A032 | T2 不继承 T1 关联和历史；**未完成** T2 实际资格与本次使用，接 WP10-36、WP05-32／42。 |
| AC-SUP-011 | 同规格多个实例保持独立；**未完成**维护／可用状态完整流，接 WP10-36。 |
| AC-SUP-012 | 关联不修改技术修订；**未完成**实例维护不触发改版的完整业务操作，接 WP10-36。 |
| AC-SUP-013 | 原实例准确身份及未知资格；**未完成**逐实例生产准备和工单使用闸门，接 WP10-36、WP05-32／42。 |
| AC-SUP-014 | UNKNOWN 不提升为确认；**未完成**已验证规格＋未知校准的执行禁止链，接 WP10-36、WP05-32／42。 |
| AC-SUP-015 | **未完成**新旧技术包有约束共存及现场采用，接 WP05-07、WP05-39／40／41。 |
| AC-SUP-016 | 关联不报废资产；**未完成**替换技术与实物处置独立场景，接 WP05-07、WP10-36。 |
| AC-PLM-FB01-025 | **未完成**外购产品 BOM／Route 的有依据 N/A 与使用场景，接 WP05-11／12、WP05-32／42。 |
| AC-PLM-FB01-026 | **未完成**缺必需 Route 不得 N/A 冻结，接 WP05-12（消费 WP05-11）。 |
| AC-PLM-FB01-027 | 保留准确技术来源；**未完成**先冻结技术后指定实例的使用资格链，接 WP05-11／12、WP05-32／42、WP10-36。 |
| AC-E01 | 本卡准确关联完整 No／Rev，旧入口身份子断言复用 WP05-04 并回归；**未完成**输出标签／清单全场景，接 WP05-07。 |
| AC-E02 | 技术草稿既有合同回归；**未完成**完整未来实例／VER／发布准备链，接 WP05-11／12、WP05-32／42。 |
| AC-E03 | 原版模 expectedRowVersion／并发改版语义沿用 WP05-04，列入受影响回归；未新增该业务。旧已验收范围不另拆卡。 |
| AC-E04 | 本卡保留准确历史引用、不换 latest，旧入口复用 WP05-04；**未完成**历史清单输出与缺原件输出标识，接 WP05-07。 |
| AC-E05 | **未完成**13 列标签、版本选择与受限／缺失数据输出，接 WP05-07。 |
| AC-E06 | **未完成**标签下载不构成批准／资产或使用许可的完整输出流，接 WP05-07。 |
| AC-E07 | 本卡技术关联与实物状态独立；**未完成**实例 A／B 的维护资格全场景，接 WP10-36。 |
| AC-E08 | 本卡直接验收：准确原引用、双 Role 当前轮次、共同最终门、漂移后未知和禁止迟到复活，见定向／最终用例。无新增拆分余项；台账由总控按证据裁决。 |
| AC-E09 | 本卡不改 WMS／技术／VER 原账；**未完成**维护执行及不改写旧 VER 的业务流，接 WP10-36。 |
| AC-E10 | **未完成**真实 DOC 原件替代布尔声明、缺参与者与恢复新轮，接 WP05-07 消费已 DONE 的 WP05-16。 |
| AC-E11 | 本卡只验证 INSTANCE 的重复／冲突／迟到机制；**未完成** DOC 变化消息全链，接 WP05-07。 |
| AC-E12 | **未完成** where-used 分页、部分权限、缺 Owner 和 OPEN 重开，接 WP05-07。 |
| AC-E13 | 本卡终态不复活且不删除历史；**未完成** RETIRE／NULL、实际 receipt RETIRED 与后续 OPEN，接 WP05-07／40、WP10-36。 |
| AC-E14 | **未完成**商业原回执 OWNER_APPLIED 和 PE 未执行边界，接 WP05-05；本卡不调用商业／PE。 |
| AC-E15 | 本卡关联不等于许可且逐实例隔离；**未完成** T1／T2 的本次使用及工单约束，接 WP05-32／42、WP10-36。 |
| AC-E16 | 本卡 INSTANCE 原键、接收／应用去重、冲突、旧轮和当前授权；**未完成**商业／DOC／影响／标签全消费链，接 WP05-05／07。旧页面原键证据沿用 WP05-04。 |
| AC-PLM-PG04-A191 | 技术草稿合同回归、关联不伪造许可；**未完成**后续冻结及实际使用完整链，接 WP05-11／12、WP05-32／42。 |
| AC-PLM-PG04-A192 | 本卡不产生改版／批准；**未完成**例行维护完整操作，接 WP10-36。 |
| AC-PLM-PG04-A193 | 本卡准确 Spec 原版本和独立实例关联；**未完成** T1／T2 维护／使用证明独立场景，接 WP10-36。 |
| AC-PLM-PG04-A194 | 缺本实例准确规格关系不借用他件；**未完成**执行阻断、历史实绩完整展示，接 WP10-36、WP05-32／42。 |
| AC-PLM-PG04-A195 | **未完成**准确 Spec@2／Product@3／Route@4 的 VER 请求、真实受理和 Plan 引用。现有卡只明确 VER 提供者 WP05-22；**建议新补充卡**“工具适用验证请求与 VER 原受理关联”，归 Main 工程线。 |
| AC-PLM-PG04-A196 | **未完成** ACK 不等于验证接受、不得伪造 Plan、按原键恢复。与上一条同建议新补充卡，归 Main 工程线，消费 WP05-22。 |
| AC-PLM-PG04-A197 | **未完成**准确变更 ECR 的已知／未知生命周期，接 WP05-07。 |
| AC-PLM-PG04-A198 | **未完成**部分 where-used 不冒充全集、不改旧工单／WIP，接 WP05-07。 |
| AC-PLM-PG04-A199 | **未完成** Site A 已知与 Site B OPEN、技术和现场采用独立，接 WP05-07／17、WP10-36。 |
| AC-PLM-PG04-A200 | **未完成**技术废止不等于资产处置／空库存／全部完成，接 WP05-07、WP10-36。 |
| AC-PLM-PG05-X010 | 本卡逐实例 UNKNOWN 和保留历史；**未完成** DC1 有条件放行及 T1 本次许可完整使用链，接 WP05-24、WP05-32／42、WP10-36。 |

## 初轮验证与交付记录

开发定向已观察到必要失败并修复：缺持久 Inbox／应用、来源或授权变化的迟到重投未持久失效、前端完整读权与确定性 4xx 恢复键。初版 40001 注入器只拦 Reader，未实际命中 INSERT；已改为同时拦 Reader／NonQuery，并断言实际三次执行次数，不能把原无效注入称为有效覆盖。

两次独立只读审查完成：规格审查发现并修复四项（同 delivery 原回执字段改写、停用实例无法作负向决定、失效向量的负向决定缺匹配轮次、Decide 忽略 Inbox 实际冲突）；修正均已复查并有定向回归。随后质量审查覆盖原件／迁移、权限、共同 HoldExact、原键／40001 和前端，没有新的确定阻断问题。静态通过不替代下面的实际验证结果。

## 初轮不变量与正反验收对照

下表方法均位于 `CP6.Tests.Erp.OrderPriceCorrectionPostgreSqlTests`；以最终 `final-scope/results.trx` 中的原结果为准，循环组合在方法内逐项断言，不将循环数充作独立测试数。

| 不变量／原卡验收 | 实际用例及覆盖 | 最终结果 |
| --- | --- | --- |
| 1、11：准确来源、独立实例、不扩大资格 | `Tool_association_exact_candidates_and_two_real_owner_decisions_preserve_independent_native_facts`；`Tool_association_same_technical_version_keeps_instances_independent_and_allows_only_one_current_link_per_instance`。规格、实例原事实不被关联改写，同型号实例不借用另一实例资格。 | PASS |
| 2、3：同当前轮完整双 Role；单 Role 到达不失效另一 slot | `Wp0506_current_round_keeps_two_roles_and_persists_original_inbox_and_application`；`Wp0506_both_arrival_orders_duplicate_deliveries_keep_slots_and_restore_one_application`。两种到达顺序、单 slot UNKNOWN、完整 CONFIRMED、重复接收及原应用恢复。 | PASS |
| 4：实际共同最终门、真实对等 writer | `Tool_association_same_transaction_physical_change_rolls_back_decision_projection_and_journal`；`Tool_association_actual_peer_writer_waits_for_positive_application_and_lost_ack_keeps_original`。同事务事实漂移全回滚；实际对等 writer 等待持锁事务，丢失 ACK 保留原件。 | PASS |
| 4：重试必须重新核原决定主体权限 | `Wp0506_both_roles_retry_rechecks_revoked_peer_authority_and_never_applies_old_slots`。两种到达顺序，在第一次应用发生 40001 后独立连接撤销前一 Role 权限，重试为 UNKNOWN，不应用旧 slot。 | PASS |
| 5、6：原件不可变、同 round 同 body 恢复；异体冲突隔离 | `Wp0506_same_delivery_different_originals_and_same_round_different_application_are_quarantined`；`Wp0506_redelivery_key_collision_with_a_later_role_command_quarantines_before_application`。相同 delivery、相同已应用 round 及先占 delivery 后到真实决定的冲突均不能恢复确认。 | PASS |
| 5、7：原接收回执不改写，明确负向决定可结束冲突 | `Wp0506_same_delivery_returns_original_receipt_and_explicit_withdrawal_ends_a_quarantined_round`。原回执逐值相等；隔离后显式撤回终结，迟到不能复活。 | PASS |
| 2、7：A 确认后 B 变化，迟到 A 仅历史；未知不当撤销 | `Wp0506_late_role_after_refresh_source_or_authority_change_is_history_and_cannot_revive`。两种到达顺序 × 新轮／来源变化／权限变化，恢复来源或权限也不能复活；明确负向终态由既有 `Tool_association_technical_revision_never_silently_retargets_and_reject_or_withdraw_never_revives` 回归。 | PASS |
| 8：全部对外出口、当前授权、租户及对象边界 | `Wp0506_evidence_HTTP_checks_current_reads_write_role_tenant_object_csrf_and_closed_input`；既有 `Tool_association_HTTP_requires_both_current_owner_queries`、`Tool_association_professional_actions_are_independent_and_current_source_scopes_hide_history_and_recovery`、`Tool_association_actual_HTTP_pair_query_confirmation_csrf_and_original_recovery`。实际 Program／HTTP，而非绕过中间件的独立 handler。 | PASS |
| 3、5、10：缺真实参与者 FENCED；声明不替代实际证明 | `Wp0506_inbox_round_and_application_are_immutable_and_missing_participant_fences_writes`：四表原件不可变、禁用真实触发器时 503 且无部分结果、PUBLIC 函数执行权为零；HTTP 封闭输入拒绝新增声明字段，原生证据必须来自实际已保存 Role 决定。 | PASS |
| 10：40001 整笔重试及耗尽；未知提交按原协议恢复 | `Wp0506_serialization_retries_the_whole_proposal_and_exhaustion_is_retryable`；`Wp0506_decision_redelivery_and_close_retry_without_partial_inbox_or_application`；`Tool_association_lost_commit_ack_original_result_conflicts_and_close_are_durable`。提案／决定／重投／关闭均实际注入、最多三次，耗尽 503；丢失 ACK 查原键。 | PASS |
| 10、11：前滚不伪造旧证明，不改原 bytes 与授权 | `Wp0506_forward_migration_preserves_legacy_originals_and_authority_without_inventing_round_evidence`。在前一迁移创建合法旧原件后前滚，逐字节及授权比较；旧历史确认仍在，当前 UNKNOWN，双 Role 重新确认后才有新应用。 | PASS |
| 9：页面当前性、撤权、先检查再登记原键 | `ToolAssociationPanel.spec.ts` 29 项：四源 query 缺一即不读、权限事件及迟到响应、历史实例禁止写、等待期间撤权、8 类确定性 4xx 清键、5 类未知／可重试失败保留原键、停用当前实例仍可显式撤回。共享恢复调用方 `ToolInstancesView.spec.ts` 10 项一并回归。 | PASS |


## 初轮最终候选及执行结果

最终受验源码候选为 `7b09a258452b518ed211e07849de00a35cc3844c`，完整树 `b20bf5f75462e4cdf777c29e487e5fee1510f6b1`；固定比较基线为 `c585aa980f08a052593b099436eddf3f31f6f9cf`。所有最终 .NET、Vitest、类型检查、Vite 和 Chrome 均使用该已提交候选。C 盘两份测试快照逐 Git blob 校验，均含根 `Directory.Build.props`；两个快照的依赖锁文件相同。验收按源码树登记，没有把跨构建 DLL 摘要作为相等判据。

验证后仅补记本报告，14 个产品／测试文件 blob 与五个源码子树保持不变。补记后的本地 HEAD、完整树及源码相等证明写在外部 [FINAL-STATE.json](D:/CP6-test-artifacts/WP05-06/exec-20261129T061520Z/FINAL-STATE.json)，避免在报告内自引用自身提交号。[candidate.json](D:/CP6-test-artifacts/WP05-06/exec-20261129T061520Z/candidate.json) 保留受验提交的原始树、路径及审查结论。

| 验证 | 实际结果及范围 |
| --- | --- |
| .NET SDK 10.0.404 Release，锁定 restore＋build | PASS，0 错误、251 条编译警告；未将广域警告清理纳入本卡。restore／test 使用同一 `--artifacts-path`。 |
| 最终受影响范围 .NET 全量，仅一次 | 152 项：149 PASS、2 FAIL、1 SKIP；其中本卡关联 26/26 PASS，新增 12/12 PASS。17 个来源文件中的 131 个测试方法、既有 ERP 权限属性组及理论展开，以 TRX 实际计数为准；filter 内另有 6 个无 Fact/Theory 的 helper 名，不形成测试。 |
| 全量耗时 | `07:12:54Z` 至 `08:18:15Z`，约 65 分钟；既有 `Tool_association_new_tenant_capability_seed_never_grants_professional_or_physical_confirmation_to_roles` 单项约 46 分 14 秒，最终 PASS。该用例对当时 146 个合成租户逐项播种，未中断或重开全量。 |
| 后端基线一次对照 | 两个全限定名同败且完整错误消息逐字一致，标记 PRE_EXISTING：ERP `EveryMutatingAction_IsGuarded_WithConventionalKeyOrExemption` 的既有 BusinessPartner／CommercialProduct 权限属性清单，以及 `Operations_actual_Program_login_csrf_current_owner_and_transport_contracts` 的 `LOCATION_CONTROL_UNAVAILABLE`。基线过滤器也命中了 Oawf、PlanPub 两个同名静态方法，实际 4 项均 FAIL，原件完整保留；后两项不冒充候选受影响失败或本卡已修复项。 |
| 原 Chrome SKIP 的单项补验 | 同候选首次执行该浏览器用例，1/1 PASS。实际登录、原两页、准确版本、412 冲突保留输入、删除成功应答丢失后按原键恢复及无重复写均通过。首次全量的 SKIP 原记录保留；补验没有重跑已通过组。 |
| npm ci、全量 Vitest，仅一次 | 锁定依赖安装 PASS；404 个文件中 401 PASS、3 FAIL；已收集的 3655 个用例中 3652 PASS、3 FAIL、0 跳过。另有 `StockQcOwner.spec.ts` 套件加载错误，未收集的用例不计为通过。 |
| 前端一次基线对照 | 只跑三个失败文件：11 个已收集用例，8 PASS、3 FAIL，且保留同一 StockQc 加载错误。main 的两个断言、SpaceHome 的一个断言及 StockQc 的 `createI18n` mock 缺导出错误，归一化源码目录后内容全部一致，均 PRE_EXISTING。见 [frontend-comparison.json](D:/CP6-test-artifacts/WP05-06/exec-20261129T061520Z/frontend-comparison.json)。 |
| 受影响 Vue 组件 | `ToolAssociationPanel.spec.ts` 29/29、`ToolInstancesView.spec.ts` 10/10，在最终全量中均 PASS。 |
| vue-tsc／Vite | `vue-tsc --build --force` 和 Vite 构建均退出 0。本次 Chrome 使用该 Vite 产物；Vite 原日志保留体积提示。 |
| 静态和范围 | 完整 diff 规格／质量审查完成，修正点已复核；`git diff --check` 通过。工作流事件、过滤、实际路径及依赖检查复用 `workflows.json`，相关输入和路径集未变；没有触发 Actions。 |

后端 PRE_EXISTING 原失败涉及的控制器及 `OperationsOwnerV1.cs` 未修改；前端原失败文件与提供者未修改。没有为使全量变绿而跳过断言或扩大修复范围。最终候选无新增失败，未使用“修正后再跑一次全量”的额度。

本次均为 **SIMULATED**，PostgreSQL 18 隔离回环实例，使用分配范围内的 55471／55472；新迁移仅在隔离库验证。新关联面板由组件测试及真实 HTTP 共同验证；本次 Chrome 覆盖原两个版模页面。38 条原 AC 的跨模块完整业务场景仍以逐条未完成出口为准，不据此关闭整个 ENG-TOOL-01 目标。

浏览器夹具未装载完整业务语言包，旧标签显示翻译键；截图保留了故障注入的请求失败提示和之后的原键已提交状态。本次没有据此宣称完整本地化或页面视觉验收。

## 初轮原始证据及源码绑定

下列最终候选证据属于 `7b09a258452b518ed211e07849de00a35cc3844c`／树 `b20bf5f75462e4cdf777c29e487e5fee1510f6b1`；名称含 `baseline` 的两项属于 `c585aa980f08a052593b099436eddf3f31f6f9cf`／树 `4e03773c909e397991401cc669388f4017e4589d`。原命令、环境白名单、起止时间及停止状态在各目录 `run.json`，结果汇总见 [validation-summary.json](D:/CP6-test-artifacts/WP05-06/exec-20261129T061520Z/validation-summary.json)。

| 原件 | SHA-256 |
| --- | --- |
| [final-scope/results.trx](D:/CP6-test-artifacts/WP05-06/exec-20261129T061520Z/final-scope/results.trx) | `c0a8d6b226e30f1e10cca2297c0b574617032bb04b3ebf760d10864a36a95b0d` |
| [baseline-compare/results.trx](D:/CP6-test-artifacts/WP05-06/exec-20261129T061520Z/baseline-compare/results.trx) | `c8983bc1eff27995c77b2ef86b5ca56bc01d9741bcc8c89f9c9849deeb1bbb58` |
| [final-browser/results.trx](D:/CP6-test-artifacts/WP05-06/exec-20261129T061520Z/final-browser/results.trx) | `c9d7398031abb39358998f77e2d4beb1052ae39052fb5e595f89b97e1d540f3d` |
| [final-vitest/vitest.json](D:/CP6-test-artifacts/WP05-06/exec-20261129T061520Z/final-vitest/vitest.json) | `69098ad9132ef1e29ceaaad00d9fedbfbc9445d472ef9efc59cde778ee263b0c` |
| [baseline-web/vitest.json](D:/CP6-test-artifacts/WP05-06/exec-20261129T061520Z/baseline-web/vitest.json) | `ba6edce373c1fecc8557188fd92069276503dc5db7d4a3ace3881eaaff43a1c7` |
| [final-types/output.log](D:/CP6-test-artifacts/WP05-06/exec-20261129T061520Z/final-types/output.log) | `e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855` |
| [final-vite/output.log](D:/CP6-test-artifacts/WP05-06/exec-20261129T061520Z/final-vite/output.log) | `819d24a41bb293a76995bf2047cfa8148c7a1371d8ea957f3ded2febbe6a7003` |

[严格前置](D:/CP6-test-artifacts/WP05-06/exec-20261129T061520Z/strict-prerequisites.json) 记录 16 项 DONE 与 Main 采用祖先；[原始来源输入](D:/CP6-test-artifacts/WP05-06/exec-20261129T061520Z/original-source-inputs.json) 记录六份原 AC 来源及四份原工作簿实际散列。浏览器截图和原生请求／数据库计数保存在 `final-browser/`，未归档隔离库运行凭据。

## 初轮分支、工时和工作区

本轮自 `2026-11-29T06:15:20Z` 开始，报告补记于 `2026-11-29T08:37:15Z`；累计约 **2 小时 21 分钟**，含本地构建、测试和等待，没有跨会话先前工时。未接近 9 小时停报线。最终收尾时间和远端复核见 `FINAL-STATE.json`。

保留本地 `codex/wp05-06` 供总控独立复核；不 push、不建 PR、不合并、不部署、不改台账／原卡，不执行 finish。DEV-2 的 `CP6:WP05-06` 登记保持 ACTIVE，席位未释放；DEV-1 的 WP05-10 文件未修改。报告补记提交后 `git status --porcelain` 为空，最终状态原件另存。

本卡全部隔离 PostgreSQL 已停止，无 PID 文件、无分配端口监听、无本卡残留进程；已经核对绝对路径并回收 C 盘本轮临时目录，D 盘原件保留，见 [cleanup.json](D:/CP6-test-artifacts/WP05-06/exec-20261129T061520Z/cleanup.json)。

相对 origin/main 的最终差异（含本报告补记；没有其他路径）：

```text
CP6.Core/Services/Plm/ToolAssociationContractV1.cs |  13 +-
 .../Plm/ToolAssociationEvidenceContractV1.cs       |  32 +++
 .../Plm/ToolAssociationOwnerV1.Evidence.cs         | 108 ++++++++
 CP6.Core/Services/Plm/ToolAssociationOwnerV1.cs    |  73 ++++--
 .../Plm/ToolAssociationStoreV1.Evidence.cs         | 211 ++++++++++++++++
 CP6.Core/Services/Plm/ToolAssociationStoreV1.cs    |   3 +-
 ...0261129070000_ToolAssociationCurrentRoundsV1.cs | 110 ++++++++
 ...AssociationEvidenceBoundariesPostgreSqlTests.cs | 217 ++++++++++++++++
 .../Erp/ToolAssociationRoundsPostgreSqlTests.cs    | 279 +++++++++++++++++++++
 .../Controllers/Plm/ToolAssociationController.cs   |   6 +
 cp6.web/src/api/wms/toolAssociations.ts            |   3 +-
 cp6.web/src/auth/toolAssociationRecovery.ts        |  15 +-
 cp6.web/src/views/wms/ToolAssociationPanel.spec.ts |  61 ++++-
 cp6.web/src/views/wms/ToolAssociationPanel.vue     |  43 ++--
 docs/development/evidence/WP05-06/DELIVERY.md      | 201 +++++++++++++++
 15 files changed, 1330 insertions(+), 45 deletions(-)
```

WP05-06 READY-FOR-REVIEW

## 总控独立复核

| 轮次 | 结论 | 核对范围与原件 |
| --- | --- | --- |
| R1 | FAIL | 首轮候选 `122a2f0e` 有三项阻塞。历史投影附带后续应用回执，40001 耗尽的公开错误码不符，面板原键字段和关闭原操作缺少回归保护。[R1 复核](<D:/CP6-test-artifacts/WP05-06/coord-verify-20261129T111022Z/COORD-VERIFY.md>) |
| R2 | PASS | 三项阻塞均闭合。隔离 PostgreSQL 18.6 与实际 HTTP 验证历史应用、撤回后的当前证据及 40001 耗尽回滚。面板验证原键字段、同键查询和关闭及无重发。SDK 10.0.404 Release 构建通过，三组各运行一次，零跳过。[R2 复核](<D:/CP6-test-artifacts/WP05-06/coord-verify-r2-20261129T121150Z/COORD-VERIFY.md>) |

| R2 原件 | 通过／执行 | SHA-256 |
| --- | ---: | --- |
| [本卡定向 TRX](<D:/CP6-test-artifacts/WP05-06/coord-verify-r2-20261129T121150Z/target/results.trx>) | 28/28 | `65579d15890537d5fd2dd1e5b7071a71f3e4ad0e548d0a65a5eda741992624f0` |
| [自构 HTTP TRX](<D:/CP6-test-artifacts/WP05-06/coord-verify-r2-20261129T121150Z/custom/results.trx>) | 2/2 | `92f05744f128a7964b223458de80354fd78f5631882c9181c037c9c1560ee09b` |
| [面板 Vitest JSON](<D:/CP6-test-artifacts/WP05-06/coord-verify-r2-20261129T121150Z/web/vitest.json>) | 34/34 | `a4e7b7d35654df9b04ff63db9b364b306fa29a13e810f1aca0ed0d47df5c49b3` |

总控核对 `dcbf91ea4746f1e2e747550b762af842e32030d5`／树 `ecec074f111b4f76184cbf8be05838cc6575fe3a` 的 7,690 个源码 Git blob，产品候选 `2df4c9df7f7651279d4a0ebb167a6857eac8e418` 相对受验提交只更新 DELIVERY。唯一一次最终全量沿用首轮 `7b09a258`，R1 和 R2 均按上述范围定向。首轮后端 2 项失败、前端 3 项断言失败和 1 项套件加载错误继续按同基线的 PRE_EXISTING 原样登记。首轮 Chrome 跳过项已在同树补验 1/1。[R2 原件与计数](<D:/CP6-test-artifacts/WP05-06/coord-verify-r2-20261129T121150Z/verified-results.json>)

## 有效时间与预算

| 执行轮次 | 有效秒数 | 依据 |
| --- | ---: | --- |
| 初轮 | 8,672 | [最终状态 elapsedSeconds](<D:/CP6-test-artifacts/WP05-06/exec-20261129T061520Z/FINAL-STATE.json>) |
| R1 返工 | 1,869 | [最终状态 r1Seconds](<D:/CP6-test-artifacts/WP05-06/exec-20261129T113720Z-r1/FINAL-STATE.json>) |

执行侧累计 **10,541 秒（2 小时 55 分 41 秒）**，以 R1 最终状态的 `cumulativeSeconds` 为准。早前 R1 报告中的 10,515 秒是报告补记截点。L 预算 28,800 秒，余 18,259 秒，新增拆卡 0。计划累计 510,553.051 秒，登记关闭卡 87 张。

## 卡级台账生效

WP05-06 在 PR #1351 登记卡级 DONE。八个直接前置及递归依赖、拆分余卡共 16 项均为 DONE。登记时核实的 `origin/main@11a4a4f1278fa01cec7636f477b2fd042bd5908e` 已由合并提交 `12e018f46453e087b02cbb74331959ab1bf99fac` 纳入候选。PR 合入受保护 `main` 并核对远端同时包含产品候选 `2df4c9df7f7651279d4a0ebb167a6857eac8e418` 与本次台账提交后生效。实际合并 SHA 以 PR 回执为准。[严格前置原件](<D:/CP6-test-artifacts/WP05-06/exec-20261129T113720Z-r1/strict-prerequisites.json>)

前滚迁移 `20261129070000_ToolAssociationCurrentRoundsV1` 已在隔离 PostgreSQL 验证历史原件和授权保留，旧关联的当前状态需要新轮证据。真实库迁移和部署待各自批准。

ENG-TOOL-01 的 `completion_audit` 为 `OPEN_GAPS`。38 条原 AC 中，AC-E08 由本卡模拟通过，AC-E03 复用 WP05-04 的模拟验收并纳入本卡受影响回归，其余 36 条完整场景保持 `NOT_RUN`。工具 Owner 的两条共享必需修订场景保持 `NOT_RUN`，本卡提供关联端正反例，工程冻结侧按 WP05-11／12 接续。共享原 AC AC-PLM-FB01-027 在 ENG-PROD-01 的主缺口和本目标均由 WP05-32 接续。AC-PLM-PG04-A195／A196 暂挂 VER 提供者 WP05-22，补充卡立卡后改挂。[38 条原 AC 与剩余出口](#38-条原-ac-与剩余出口)

本次台账提交保留在本地 `codex/wp05-06`，DEV-2 仍由 `CP6-EXEC` 持有。
