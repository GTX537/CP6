# WP12-18 连接器终态失败、错误边与原键恢复

Main 基线为 `3acb4cebbf17616e0c2c024c94cc9588c7a194b3`。DEV-2 借给 Main 线，原分支为 `codex/wp12-18`。S01-02、S02-00、WP02-10、WP02-13 及其余卡 WP02-13b、WP12-17 在同一主线台账均为 DONE。按卡登记开工，宿主重启后在原席位和原提交续接。

## 实现与合同

| 原范围 | 实现 |
| --- | --- |
| `ResultAssessment` 分开效果知识与可重试性 | 传输观察保留原状态。登记参与者对准确原操作、服务登记和证据的核证才可形成无效果事实。`FAILED` 和 `NOT_OBSERVED` 的普通观察保留 `UNKNOWN`、`HOLD`。已证实发生的部分效果也保留 `HOLD`。重试复用原 effectKey、运输键、输入字节及 pin，核对当前门、原窗口和实际发送配额。每份证明只领取一次。 |
| 冻结唯一 `TerminalFailureFact`，按原 epoch、token 和错误边应用 | 同 Scope 和原 Job 冻结一次。流程与作业更新、失败回执及 Outbox 参加同一事务。无错误边时挂起实例，原 token 留在原节点，多错误边进入 `INTEGRITY_HOLD`。常规扫描在进入执行器前识别已提交终态。 |
| 拆开原键恢复 | `QUERY_ORIGINAL` 查本地原件，或由当前合格 worker 查证远端原操作。`APPLY_KNOWN_RESULT` 要求准确结果或终态失败标识并沿原件本地应用。`RETRY_PROVEN_NO_EFFECT` 要求当前未终结且尚未消费的无效果评估。恢复命令沿原连接器命令槽回读，失败应用另核 `conn.failure.apply`。终态后到达的矛盾成功保留在原 ResultInbox，并记入原隔离表。 |

WP12-17 的派发准入、效果键、运输键、ResultInbox、成功回执和隔离记录保持原归属。新增 PostgreSQL 对象保存在 `cp6_oa_conn_v1`。迁移只前滚，并按原件表的直接 ACL 及 schema 的直接 `USAGE` 派生访问权。OA APP 非终态写入沿原操作槽和原事务。对于需要 APP 正式终结但当前 Recorder 无法给出完整决定证据的错误路由，终态失败仍可查询，本地应用待证据齐备后重做。

恢复命令的 `PENDING` 表示技术命令已接收。当前流程应用状态和业务 Owner 回执各自从准确原件读取。已提交失败事实、原成功结果、运输快照和业务决定各有独立标识。

| 共用入口 | 改动依据和既有覆盖 |
| --- | --- |
| `WfServiceJobService`、`IServiceTaskExecutor` | 已知终态须在一般 Job 状态闸前处理。新增内部结果分支，定时作业、原执行器及旧延迟 WebAPI 仍走原分支，由工作流和 PG 原生队列用例覆盖。 |
| `FlowEngine`、`FlowEngine.ApprovalDecisionV2` | 按已 pin 图暂存唯一错误路由或挂起。原通用失败、审批推进及子流程调用沿既有方法，由原错误边、审批及恢复测试覆盖。 |
| `ApprovalTaskDecisionOwnerV2.ConnectorResume` | 原 APP 操作槽增加失败参加者，负责同事务的作业与流程更新。原成功 Recorder、人工票及业务应用沿 WP12-17 回归覆盖。 |
| `ConnectorControlRuntimeV1.Dispatch`、`ConnectorResultApplicationService` | 终态检查和一次性重试位于原准入门。结果原样入箱，终态后的冲突沿原隔离表，由原键、入箱重放和既有派发行为用例覆盖。 |
| `ConnectorVersionControlService`、`ConnectorVersionControlController` | 增加准确 Job、原调用及带标签恢复路径。普通版本、控制、影响和原命令入口由既有 OA 连接器回归覆盖。 |
| `OawfMenuSeed`、`OawfPermissionAttributeTests` | 在 PostgreSQL 初始化入口登记独立的连接器恢复权限目录。写入口按 HTTP 动词及路由模板登记。旧种子回归及新目录探针核对动作登记、幂等和角色授权边界。 |
| 派发及浏览器夹具 | 补充模拟失败原件、可选诊断和本席位固定端口。既有断言沿用，依旧用应用自身的 HTTP 与 worker 入口。 |

## 验收与证据

| 原 AC | 场景与证据入口 |
| --- | --- |
| CONN-19 | 保留 HTTP ACK 与实际效果的独立状态。核对可靠拒绝、配额及窗口耗尽、唯一 `IsError` 边、无边挂起、歧义和强行把 Job 改回 `Pending`。 |
| CONN-21 | 采用 WP12-17 的成功原件恢复合同，并验证失败事实提交后独立 worker 接管、提交回包丢失、Outbox 省略导致整笔回滚、APP 缺 Recorder 时留待本地恢复。 |
| CONN-25 | 原结果同体沿原回执，异体沿原隔离记录。旧 epoch 迟到的矛盾成功保留准确结果，失败事实、失败回执和原 token 均保持已提交状态。 |

基线 PostgreSQL 探针 `red-ports.trx` 的 SHA-256 为 `B752C9E8B72D039AC69D3A8A41B767DDABEB0986C458ABBCF672072EB953AB93`。`FAILED` 和 `NOT_OBSERVED` 之后缺少独立效果评估。Job 被改回 `Pending` 后，基线向提供方多发出一次查询。挂起、错误边、崩溃、冲突、授权、事务与迁移的实现探针位于 [终态恢复探针](../../../../CP6.Tests/Oa/ConnectorFailureRecoveryTests.cs)和[前滚及 ACL 探针](../../../../CP6.Tests/Oa/ConnectorFailureForwardMigrationTests.cs)。

初版候选 `final-failure.trx` 为 19/19 通过，零失败、零跳过，SHA-256 为 `25B831227430502DB02F72CAC4DACB8BE759D3E42D44B8FA766F6C6C60A029A3`。上述两条主线红态已转绿。实际 PostgreSQL `40001`、`40P01` 中止后的事务重试分别重取原实例锁。已提交回包丢失时从原回执恢复，外呼计数为一次原发送、零次原键查询。

按[变更影响](../../verification-by-impact.md)选择终态、成功应用、工作流、原生队列、PostgreSQL 前滚与目录、权限种子及既有 OA 消费者。实际 Main HTTP、独立 hosted worker、PostgreSQL 与 Chrome 使用本地环境，业务数据为合成数据，外部提供方为 `SIMULATED`。本卡新增的 PostgreSQL 目录生成保持原 762 个函数，增加 1 个 Core 迁移和新表的 10 个触发器。

R0 初版把恢复动作放入年历连接器种子，触发了三项旧目录清单和精确计数断言。R0 第二候选移到 OA 菜单初始化入口后仍扩张了旧流程管理目录的精确期望，R1 按下节修复。定时草稿 HTTP 原组合在共享库中已有旧运行记录，随后用独立前置库通过。定时草稿 Chrome 使用动态 Vite 端口，R0 因席位并行排除。连接器管理页面的实际 Chrome 复测通过。

WP12-17 的 8 项既有原结果和应用回归本轮重跑。历史前滚 `OaConnResult_forward_migration_preserves_historical_app_commands_and_dispatch` 依赖的 WP12-11 构建件已从原路径清理。该项沿用 `late-final-results.trx` 中逐项核实的历史结果，SHA-256 为 `0E0465B64F27D2796A0C03D09B5D688981EF14EA127A5F7463E04F04A734D7D8`。本卡的隔离 PostgreSQL 前滚另验原准入、ResultInbox、隔离正文及 ACL。 [WP12-17 交付记录](../WP12-17/DELIVERY.md)

## R0 候选核对

受影响范围内的 292 项 .NET 用例均有通过记录。终态组首轮有 8 项在 Windows 套接字绑定阶段以 10013 失败，业务断言尚未执行。保留首轮 TRX，在原允许端口的 55476–55479 子范围用同一程序集逐项复测，8 项均通过。Vitest 为 3/3，`vue-tsc --build --force` 退出码为 0。

| 工件 | 最终通过数 | 原始 TRX SHA-256 |
| --- | ---: | --- |
| `final2-failure.trx` | 12 + 8 逐项复测 | `8D823D478764EA5CD80FF856186063FAC660AF3D0018810A1789CC70890F5962` |
| `final2-original.trx` | 8/8 | `87D15477EA101F0982042EC525B3DB38557E4BE98BB9D43DB13D04EDD04AC3A3` |
| `final2-control.trx` | 21/21 | `CE71539E039FF9EC138B40A5F5D2AA90546E081137CB9C6CE5D9AFC35D0328AA` |
| `final2-workflow.trx` | 66/66 | `D5F289E97861C6E97896137311CF7F7F6130C06A67C7C3833A6829AE3172F516` |
| `final2-native.trx` | 3/3 | `310646D11885374E9DBB19E783FE62C7283CBD72BB818A91802A5BD578F8DA1D` |
| `final2-catalog.trx` | 12/12 | `00C387C4DA6E79E607C8EEAFA8A1219951D062445A60DA953F65930DE294C5FC` |
| `final2-permissions.trx` | 155/155 | `F58564AF2904E0A4EE8F9773E731BC0B676C6F84F0663034F546CA42E28E1E24` |
| `final2-chrome.trx` | 1/1 | `FB77C0BAC920DA918D5C90363F82AB46C7034B7FB96BE2D1886F705BBA8AD8F4` |
| `final2-timer.trx` | 1/1 | `A28BC5328214BBF3AE5F16C0ED08137EBB183ECA63CE44F7607250C85853F55C` |
| `workflow-relational-recheck.trx` | 5/5 | `784FB810DD9503BEB0A8973B650255D669923C1F5E648DF6DA7A2A64362E0238` |

工件根为 `D:/CP6-test-artifacts/WP12-18/exec-20261213T130705Z`。回执列出 8 份复测 TRX、浏览器截图和原始页面记录的完整摘要。构建使用 `-m:2`、`--disable-build-servers`、`DOTNET_PROCESSOR_COUNT=4`，内存受限模式关闭分析器。

## R1 独立复核返工

派发列表继续使用原连接器列表和来源读门。评估、终态和失败回执沿恢复入口的 `conn.history` 读门。无历史权与无原件使用同一个原派发响应形状。矛盾成功的隔离原因只向有历史权的主体展示，其他列表读取者仍可见通用隔离状态。

恢复动作登记在 PostgreSQL 独立目录 `oa-connector-recovery`，保留 `conn.history`、`conn.recovery` 和 `conn.failure.apply` 原动作名。流程管理菜单仍负责基础读取和原准入控制。租户显式授予独立目录动作，菜单种子只登记词条。真实 PostgreSQL 种子探针验证独立目录、幂等及授权边界。

既有 `OaConn_real_tenant_seed_registers_manual_fire_without_granting_it` 的完整方法与原主线逐行相同。总控原复核已确认 `OawfPermissionAttributeTests.cs` 只补精确的 POST 恢复路由，`OaConnectorDispatchPostgreSqlTests.cs` 只补可选日志、旧连接器和错误边夹具参数，旧断言保持原表达式。两文件在 R1 无差异。 [独立复核回执](D:/CP6-test-artifacts/WP12-18/verify-20261213T160241Z/RECEIPT.md:49)

R1 定向验证共 205 项 .NET 通过，零失败、零跳过。控制种子文件的两个真实 PostgreSQL 用例分别由 control 和 failure 捕获。实际 Main HTTP 与 PostgreSQL 对比了缺失、无权、错误目录授权、正确授权和撤权。Vitest 3/3，Vue 类型检查退出 0。

| R1 工件 | 实际结果 | SHA-256 |
| --- | --- | --- |
| `red-list.trx` | 原候选 0/1，新增原件导致无权响应字节不同 | `0259FB42257809BAE4AEF20873E017E7A4AAD8FB36A5366CDB64C110B2D3B8C9` |
| `probe.trx` | 1/1 | `476A9772CE9E2DCA5FD743A1B31B32474C98B5E0C0417664F1C995EE20E2D68F` |
| `failure.trx` | 20/20 | `7B2738A1AB218D77FB7145A45996AC2FEDDBE5A553D65A0A84057D4E3EEC6E5D` |
| `original.trx` | 8/8 | `2D9A8C8ACE921D5BB67D0B173329A11959F0F089E9C83DC35F0D5C884FEB2DA3` |
| `control.trx` | 21/21 | `021575B6EF0DFF721A2FE53B5E086B1177FA9C053A771056FF5597CAF54EA605` |
| `permissions.trx` | 155/155 | `0F76846A4A2BE373B6444A5C6DE662315C40AA4F11ED4E7A00880224C143B352` |

R1 工件目录为 D:/CP6-test-artifacts/WP12-18/r1-20261213T173432Z。构建、列举、测试及 Web 验证各自取得并释放本机重负载锁。完整结果和 A–H 本轮增量见返工回执。

## 剩余出口与下游

| 出口 | 直接依赖边 |
| --- | --- |
| 实际生产 OA、业务 Owner 的采用与原业务决定证据仍为 `UNPROVEN`。 | WP12-18 → WP14-07 |
| 生产 provider、撤权、迟到及原键恢复的跨域采样仍为 `UNPROVEN`。 | WP12-18 → WP14-08 |
| 生产数据库前滚和旧写者兼容演练须由批准的环境和发布流程执行。 | WP12-18 → WP14-09 |

代码与证据待总控独立复核。普通 Actions 与生产发布均为 `NOT_RUN`。DEV-2 保留 WP12-18 登记。

## PR 与总控复核

产品候选已登记于 [Draft PR #1428](https://github.com/GTX537/CP6/pull/1428)，本台账待纳入同一 PR。远端主线状态为 `PENDING_MERGE`。核实的主线为 `3acb4cebbf17616e0c2c024c94cc9588c7a194b3`，复核源为 `e6f6f6497588079ff0b3c7e68fa81a211faba1e9`，源树为 `575de6e92de98b18996a15fdf639264ab530930a`。

首轮总控独立复核为 **FAIL**，两项为派发历史权缺失及既有精确目录期望扩张。R1 在派发列表和恢复入口共享历史读门，并将三个恢复动作移至独立目录，既有精确用例恢复为主线原样。独立 R1 复核结论为 **PASS**。

| 原件 | 结论与实际范围 | 回执 SHA-256 |
| --- | --- | --- |
| [首轮执行](D:/CP6-test-artifacts/WP12-18/exec-20261213T130705Z/RECEIPT.md) | 292 项 .NET 去重通过，Vitest 3/3，Vue 类型与实际 OA Chrome 通过 | `5831d8b5913fa4af8c8da8819265bd14a3e2c70074e992fc9859345ed5599478` |
| [R1 执行](D:/CP6-test-artifacts/WP12-18/r1-20261213T173432Z/RECEIPT.md) | 205 项 .NET、Vitest 3/3 与 Vue 类型检查通过 | `4ec9efdd158de985cc7e481c8c23f695b88b2baa2552a93daa8543a724bae257` |
| [首轮独立复核](D:/CP6-test-artifacts/WP12-18/verify-20261213T160241Z/RECEIPT.md) | 受影响集 292/292。两项缺陷导致复核 FAIL，保留原结论 | `80d482bb0c38b15d5a1b3cf4c71f6f072d888a1e4438c208e25f376f9abc6a8a` |
| [R1 独立复核](D:/CP6-test-artifacts/WP12-18/verify-r1-20261213T190605Z/RECEIPT.md) | PASS。218 项去重通过，另运行目录生成一次。独立权限探针及现有种子精确断言通过 | `b9152aa15c939c06a63a4c2d716b8b2ea762d68852c51ee4af6d58e8ff9739b7` |

独立权限探针对两个派发核对准确作用域和目录停用前后的逐字节同体。红态 TRX SHA-256 为 `3DF1C1FE9C57D73390117DA20B890015709A3B7055ACFE83947B9F306D5133A5`，绿态 TRX SHA-256 为 `99DA81D054AB094F2BB2F3E97BD09340FEF3B6E623D0EB00B58082030BCBDFEC`。

CONN-19、CONN-21、CONN-25 按本机实际 Main 与隔离 PostgreSQL 证据核销，CONN-21 合验 WP12-17 的成功原件和本卡失败应用。OA-CONN-01 原验收 19/32，目标保持开放。生产 OA 及业务 Owner、生产 provider 与跨域原键恢复、获批环境前滚分别留 WP14-07、WP14-08、WP14-09。

| 执行段 | 起点 UTC | 终点 UTC | 计入秒数 |
| --- | --- | --- | ---: |
| dispatch-20261213 | 13:07:05.162Z | 13:19:16Z，整机崩溃 | 730.838 |
| resume-dispatch-20261213 | 13:53:55.749Z | 15:58:28.857Z | 7473.108 |
| r1-dispatch-20261213 | 17:34:13.607Z | 19:02:34.069Z | 5300.462 |

按总控核定的三段 launch 至 run.done 或整机崩溃计时，分别为 730.838、7473.108、5300.462 秒，累计 13504.408 秒。13:19:16Z 至 13:53:55Z 的中断、独立复核及台账工作不计。L 卡预算 28800 秒，强制拆卡点 43200 秒，未触发拆卡。

三个直接下游均仍有其他未完成前置。本次同步台账和生成页，产品测试证据沿用上述原件。
