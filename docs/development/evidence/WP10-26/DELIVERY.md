# WP10-26 套件计划前置核验

**BLOCKED，未交付产品功能。** 在 Main `9ba10337757293a756b01412148d1b9ad606278b` 上，单个带组件的工程候选已超过整份 OA 快照的大小上限。原键确认送审被拒，未形成可以冻结的审批原件。本次只保存阻断证据，未改工程、审批、套件、库存、迁移、页面或台账。

## 范围与复现

[任务定义](../../task-definitions.json#L19647)与[实施计划](../../task-plans/WP10.md#wp10-26)要求准确工程基线、逐输入输出发生与获准替代。组拆订单须固定原配方、Basis、Root 份额、基本单位、行业适用性和稳定指令。预览、批准和取消零数量效果。缺源、几何未支持、跨租户、撤权和提交未知均不能产生新效果。

隔离 PostgreSQL 18 上用一个工序、一个输入、一个输出和一个候选复现，每 1 EA 成套品 K 需要 2 EA 组件 A。以主线单工序夹具的工作中心、正式文档和主品规格为起点，新建含料 EBOM、MBOM、制造关系与输入规格，逐项确认专业资格。只有隔离数据、文件内容存储和扫描使用模拟。产品、规格审批、专业确认、工程检查、迭代送审和原键读取走原服务。未伪造 OA 成功或工程冻结。

| 观测 | 结果 |
|---|---|
| 关系资格、工程检查 | QUALIFIED、PASS。逐发生比对为 1 入、1 出、1 工序 |
| 原检查与技术引用 | 180,743 字节和 208,819 字节。技术引用编码后 278,428 个 Base64 字符 |
| 单成员与整份快照上限 | 单成员 279,360 字节，已经超出 262,144 字节上限 17,216 字节。未把单成员大小当作整份大小 |
| 原键结果 | REJECTED，`ITERATION_REVIEW_OA_SNAPSHOT_TOO_LARGE`。无成功结果 |
| 原生表回读 | 送审、投递、应用回执合计 0。基线、成员、冻结意图和库存流水各 0 |

[工程检查](../../../../CP6.Core/Services/Plm/EngineeringSourceCheckService.OutputRelations.cs#L15)绑定同一修订、配置、两张 BOM、路线及准确输出关系原文。[迭代映射](../../../../CP6.Core/Services/Plm/IterationReviewMappingV1.cs#L18)把技术原文编码后嵌入成员。[送审](../../../../CP6.Core/Services/Plm/IterationReviewOwnerV1.cs#L167)在写入轮次前拒绝超限快照，服务第 201 行对应 422。原键第 279 行返回已记录的拒绝。[OA 接收](../../../../CP6.Core/Services/Oa/ApprovalSubmissionWireV2.cs#L87)独立执行相同上限。[冻结](../../../../CP6.Core/Services/Plm/EngineeringBaselineOwnerV1.cs#L136)要求原应用回执、候选、检查原文和关系版本一致。

[单工序原夹具](../../../../CP6.Tests/Erp/EngineeringOutputRelationsPostgreSqlTests.cs#L68)清空两张 BOM 的发生行。[WP05-12 限内样例](../WP05-12/DELIVERY.md#L430)不能用来证明带料基线。原报告[已记录大原件缺口](../WP05-12/DELIVERY.md#L542)。本次只证明上述具体最小业务结构的受验原件被拒，未推断所有可能原件的理论最小长度。主线未发现另一条可保留该原件的已采用送审路径。

## 消费边界与恢复条件

- S01-02、S01-05、S02-00、WP02-10、WP02-13 含 13b 与 WP10-01 沿用派工确认。WP05-10 关系已实测，WP05-12 带料基线受阻。WP05-39 的 `ConfigurationSubstitutionService.cs:140–164` 要求准确配置、发生、范围和原解析。WP05-32、WP05-30 的用途许可和偏离保留至真实使用环节，计划不领额度。
- `InventoryIdentityOwnerV1.Sources.cs:49–86` 核产品、单位、映射和技术基线。`StockKernel/StockAvailabilityV1.cs:56–86` 按切点核原 Root 和份额。两者仅作静态接合核对。没有用旧订单、当前 BOM 或模拟审批生成正式指令。
- 旧写入口保留 `KittingService.Owner.cs:15–30` 的 PostgreSQL 拒绝。未开放 `KittingService.cs:171–226` 按当前组件逐腿记账的旧路径。`KittingController.cs:23–44,61–82,100–126` 及 `KitView.vue:1–3,28–46` 保持既有权限、请求和历史展示。无新写者。
- 恢复须先由 ITER/OA 与工程 Owner 交付可保留准确大原件的送审、决定及冻结路径。以同一业务结构验证非空发生、已应用决定和准确基线后，再由总控续派本卡。已确定拒绝的原键保留其结果。未修改上游上限或历史原件。

## 验收与剩余出口

[WMS-KIT-01](../../../design-handbook/modules/WMS-KIT-01.md) 与 operations.json 的 `/targets/38` 对应归档 SHA-256 为 `7a882fade5d085d5d26e61c074304c7e3befb16e58d00768e978960437c367ed`，实测一致。R1 未新增本模块修订。探针是前置核验，以下 15 项原 AC 与 2 项补充场景全部 NOT_RUN。

| 原号 | 本轮情况与后续责任 |
|---|---|
| KIT-01 | WP10-26 仍须验空、非正量、重复、循环与嵌套拒绝 |
| KIT-02 | WP10-26 验旧版快照与拆用选择，WP10-27 验原组套结果 |
| KIT-03 | 探针仅固定 2 A 对 1 K。WP10-26 仍须验 1 BOX 换算 10 EA 与 12+8 两段 |
| KIT-04 | WP10-26 验缺历史组成拒绝准备 |
| KIT-05 | WP10-26 验输出产品、技术、单位和基本量，WP10-27 验唯一全组结果 |
| KIT-06 | WP10-27 验末腿容量失败整组回滚 |
| KIT-07 | WP10-26 验计划指令防重和原键，WP10-27 验全腿回执与重放 |
| KIT-08 | WP10-27 验争用同一 Root 的数量提交 |
| KIT-09 | WP10-26 验未执行取消边界，WP10-27 验已发未决与封闭 |
| KIT-10 | WP10-26 验旧组成及前驱，WP10-27 验真实反向作业 |
| KIT-11 | WP10-26 验精确份额，WP10-27 验实绩谱系及汇总 |
| KIT-12 | WP10-26 验来源变化，WP10-27 验更正晚到和当前知识 |
| KIT-13 | WP10-26 验源目标读权、原件披露，WP10-27 验执行撤权 |
| KIT-14 | 仅静态核旧入口。WP10-26 验计划交集，WP10-27 验执行切换后拒绝 |
| KIT-15 | WP10-27 验旧部分成功对账 |
| X3-R06 | WP10-26 验准确换算、输出和原版选择，WP10-27 验原结果反拆 |
| X3-R09 | WP10-26 验单行 13 位上限，WP10-27 验 14 位只读汇总与未知、空集、跨维度 |

任务定义中直接后继另有 WP14-04 采购、WP14-05 制造、WP14-06 财务、WP14-07 工程审批、WP14-08 撤权恢复、WP14-09 迁移演练。后继均未在本轮执行。

## 验证原件

本机证据目录 `D:/CP6-test-artifacts/WP10-26/exec-20261220T224021Z/`。仓外 `KitSourceProbe.cs:18–125` 仅链接到隔离测试程序集。十项目 Release 构建一次，0 错误、314 警告，探针无警告。唯一方法 `Wp1026_one_component_one_output_requires_reviewable_baseline` 实跑 1、通过 0、失败 1、跳过 0，失败在第 124 行送审应成功的断言。见 `build1.log`、`pg1/summary.json`、`pg1/results/p001.trx`、`pg1/logs/p001.test.log:6`、`pg1/work/permission-consumption-p001/wp1026-source.json`。端口 55972–55977 均已释放，见 `ports-after.json`。未执行产品回归、迁移和前端验证。
