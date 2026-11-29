# WP05-06 工具规格与实例双 Role 当前关联

状态：实施中，尚未交付。Main 线 DEV-2，Owner `CP6-EXEC`，分支 `codex/wp05-06`；基线 `c585aa980f08a052593b099436eddf3f31f6f9cf`。本轮起点 `2026-11-29T06:15:20Z`。派工卡要求不推送、不建 PR、不 finish，累计接近 9 小时仍未收口即停报。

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

## 验证计划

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

所有写出口的 40001 最多执行三次完整事务，包含重取当前授权和原键检查；耗尽 `TOOL_ASSOCIATION_RETRY_REQUIRED`（503）。只识别实际原执行／提交的 PostgreSQL 40001；网络丢失提交应答及清理错误不作为自动重试依据。重投冲突与新决定入口共用 Inbox 判定，对所有可访问受影响提案一起隔离；任何对象授权失败整笔回滚。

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

## 验证与交付记录

开发定向已观察到必要失败并修复：缺持久 Inbox／应用、来源或授权变化的迟到重投未持久失效、前端完整读权与确定性 4xx 恢复键。初版 40001 注入器只拦 Reader，未实际命中 INSERT；已改为同时拦 Reader／NonQuery，并断言实际三次执行次数，不能把原无效注入称为有效覆盖。

两次独立只读审查完成：规格审查发现并修复四项（同 delivery 原回执字段改写、停用实例无法作负向决定、失效向量的负向决定缺匹配轮次、Decide 忽略 Inbox 实际冲突）；修正均已复查并有定向回归。随后质量审查覆盖原件／迁移、权限、共同 HoldExact、原键／40001 和前端，没有新的确定阻断问题。静态通过不替代下面的实际验证结果。

最终源码 SHA／树、逐条验收、用例计数、TRX 路径和 SHA-256、前端结果、工时、分支及席位状态待最终候选运行后填写。
