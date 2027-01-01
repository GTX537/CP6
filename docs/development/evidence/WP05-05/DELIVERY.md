# WP05-05a 版模原订单回执与 PE 未执行状态

本段修正 `NoOpPlateMoldPeApiService` 的发送与删除回执。Main 基线为 `3fbede40680925b9cfc71f629c894e411f45160c`，分支为 `codex/wp05-05a`。仅交本地候选，WP05-05 仍开放。依据为[原卡范围和验收](../../task-definitions.json#L9091-L9141)、[商业意图和退役边界](../../../design-handbook/modules/ENG-TOOL-01.md#L53-L54)、[未知结果与占位实现](../../../design-handbook/modules/ENG-TOOL-01.md#L78)及[旧路径说明](../../../design-handbook/modules/ENG-TOOL-01.md#L96)。

## 旧入口与回执消费

| 路径 | 当前行为和边界 |
| --- | --- |
| 注册 | `CP6.WebApi/Program.cs:1154–1156,1296–1298,1423` 分别登记版模来源、原订单关联和写入 Owner、ERP 版模服务及 NoOp PE。WMS 使用另一组接口。实际 PostgreSQL HTTP 测试经过 ERP 控制器和宿主装配。占位方法单独调用验证，未在 PostgreSQL 人为触发 PE。 |
| 调用占位实现 | 原 `CP6.Core/Services/Erp/IPlateMoldService.cs:71,79` 无外部调用却返回成功。现第 64–88 行在两条路径均返回 `Ok=false`，`Message` 以 `STUB_NOT_EXECUTED:` 开头，中文分别说明未执行发送和删除通知。沿用 `CP6.Entity/DTOs/Erp/PlateMoldDto.cs:269–273` 的两个字段，不新增状态字段，不按消息推断成功，不改历史结果。 |
| 未调用 PE | `PlateMoldService.cs:127,163,216,244` 和 `PlateMoldService.WriteOwner.cs:29–39` 将 PostgreSQL 写入分流给原 Owner。创建和改版返回真实订单关联与独立的 `peApi.ok=false`、`NOT_EXECUTED:`。持久回执仍为 `peState=NOT_EXECUTED`。纠正和版本化删除仅申请变更或取消。 |
| 非 PostgreSQL 旧路径 | `PlateMoldService.cs:155–157,210–211,238–239,256–257` 创建和改版透传 PE 结果，纠正和删除等待调用但不返回 PE 结果。`CP6.WebApi/Controllers/Erp/PlateMoldController.cs:63–94,101–109,121–128` 保留这两类响应。旧重建和级联逻辑删除仍在 `PlateMoldService.cs:265,315` 定义的方法中，本段未改、未运行。 |
| 编辑页、列表 | `cp6.web/src/views/erp/PlateMoldView.vue:255–265,342–349` 保存后按原键查询 `write-owner-v1/operations/{id}`。`cp6.web/src/auth/plateMoldWriteRecovery.ts:13–19,45–82` 只用核对后的原结果显示订单及 PE 状态。列表按原键恢复确切修订。旧响应的 `peApi.ok` 与提示不参与判定。 |
| 订单面板 | `PlateMoldSourcesView.vue:16–17` 打开 `ToolOrderLinkPanel.vue:5–14,46–53`，经 `cp6.web/src/api/erp/toolOrderLinks.ts:10–17` 调用 `order-link-owner-v1/commands` 和 `operations/{id}`。创建或登记关联独立于批准和 PE。没有修改界面、路由或注册。 |

下文及上表未写目录的后端文件均在 `CP6.Core/Services/Erp/`，页面及其测试均在 `cp6.web/src/views/erp/`。

## 回执比较盘点

| 位置 | 比较及实际结果 | 缺字段处理 |
| --- | --- | --- |
| `PlateMoldWriteOwnerV1.cs:122–155` | 创建或改版经原订单服务创建，`OWNER_APPLIED` 仅指该创建。按键核操作、对象、来源、原订单及请求原件。`OrderWriteOwnerV1.ToolIntent.cs:15–46` 核对原订单和行、版本及权限，固化请求摘要，返回 `REQUESTED`。 | 结果为空、对象或来源不符、请求原件缺失等均拒绝。未对全部历史 JSON 缺项做故障注入。 |
| `ToolOrderLinkOwnerV1.cs:20–48,84–144,156–184` | 核对持久关联、工具引用、租户、订单及行。已有引用漂移时禁止自动重建。同键同体取原结果，异体冲突。 | 无原键返回 `UNKNOWN`，原件缺失或不匹配不据此补发。无指针的首次创建与已登记后指针丢失分开处理。 |
| `plateMoldWriteRecovery.ts:45–65` | 核操作、动作、版模与订单身份、技术控制、商业状态和 PE 状态。变更和取消还核对意图种类、状态、摘要及订单和行标识。 | `PlateMoldView.spec.ts:118–137` 覆盖伪造已应用、意图单侧及两侧同缺订单标识，均拒绝并保留原键。未新增比较逻辑，未声称所有旧字段已逐项验证。 |
| `cp6.web/src/auth/toolOrderOperationRecovery.ts:30–45` | 核对原键、租户、工具、订单、行、版本、结果类型与 `NOT_EXECUTED`。 | 缺回执或必需标识、虚假 PE 状态等不能完成确认，保留待查记录。`ToolOrderLinkPanel.spec.ts:50–56` 验证错误状态与租户。 |

## 原验收与剩余出口

对照[原验收目录](../../assessments/20261011/catalogs/engineering-oa.json#L22493-L22688)。本次验证使用合成数据，实际采用仅指基线已有的本机服务路径。

| 原卡出口 | 已有证据和本段覆盖 | 仍缺部分 |
| --- | --- | --- |
| 完整技术身份与商业指令链，AC-E01、E14 | [W157](../W157-01/DELIVERY.md#L7-L15) 与 [W158](../W158-01/DELIVERY.md#L7-L13) 保留来源、原订单和行、请求摘要及原结果。两个共享短码的完整编号分开建单。HTTP 创建、改版按原键核对编号、修订和原订单字段。 | 工具观察与专业草稿未证明完整正式技术身份。三类指令到最终应用的全链绑定及跨端版本尚待原卡验收。 |
| 重复联动、未知只查原键，AC-E16 | 串行和并发同键同体返回相同回执，只有一个新订单和一条关联。已有唯一原明细不再建单。组件在 `UNKNOWN` 时保留原键，不自动重发。 | 外部对端未知、乱序或迟到结果的恢复，以及跨系统全过程仍未验。 |
| 已应用后本地丢回执，AC-E16 | 提交回包丢失后从原操作日志取回 `COMMITTED`，同键回放零新增。已登记指针漂移仍可查原件，拒绝新建。 | 丢失回包与本地耐久记录实际缺失是不同故障。后者依赖真实对端原键回查和安全补记，未模拟为已通过。 |
| NoOp 与真实匹配回执，AC-E14 | 两个占位分支红转绿。已采用的 PostgreSQL 路径区分创建成功和 PE 未执行。旧 `ok=true` 不能替代原键查询，错误请求状态、缺标识和租户不符被拒绝。 | 真实 PE 路由、投递和肯定回执未接入。完整跨端不匹配证据隔离与恢复仍缺。 |
| 真实变更和取消，AC-E14 | 原订单 Owner 同事务记录 `CHANGE_REQUEST` 和 `CANCEL_REQUEST`，请求与版模结果均为 `REQUESTED`，绑定原订单与行。 | 批准、执行、拒绝及匹配最终应用回执仍缺，不能把受理当作应用。 |
| 取消或删除不抹原单，AC-E13 | 版本化删除保留已确认订单、明细及版本，重复删除按原键取回同一请求。[WP05-04](../WP05-04/DELIVERY.md#L33-L36) 另有历史修订与副作用证据。 | 未验证非 PostgreSQL 旧级联路径、完整退役、工单、履约和实物义务。原卡仍需核全入口保护。 |

### 依赖边

[六条直接前置](../../task-definitions.json#L9100-L9111)及[绑定条件](../../task-definitions.json#L9154-L9171)均按本地基线核对。下游三条边均等待完整 WP05-05，不因本段解锁。

| 方向 | 本段采用与余项 |
| --- | --- |
| S01-02 → WP05-05 | 已完成。沿用既有 JSON 和结构比较，不增请求字段。 |
| S02-00 → WP05-05 | 已完成。只用隔离 PostgreSQL，不改存储或迁移。 |
| WP02-10 → WP05-05 | 已完成。版模和原订单复用共同事务、原结果与授权。 |
| WP02-13 → WP05-05 | 本卡及拆分余项 WP02-13b 已完成。沿用原审计，不增写者。 |
| WP04-32 → WP05-05 | [稳定 Sales 来源](../WP04-32/DELIVERY.md#L13-L20)已采用。原关联仍为 `NATIVE_ORDER_LINK_ONLY`，完整履约不在本段。 |
| WP05-04 → WP05-05 | [旧版模写入与原键入口](../WP05-04/DELIVERY.md#L17-L27)已采用。本段对照现有 HTTP 链路。 |
| WP05-05 → [WP14-07](../../task-definitions.json#L36536) | 工程许可、OA 决定与 SPACE 实际采用仍待联验。 |
| WP05-05 → [WP14-08](../../task-definitions.json#L36851) | 跨域撤权、未知、迟到及恢复仍待专项验收。 |
| WP05-05 → [WP14-09](../../task-definitions.json#L37297) | PostgreSQL 旧写者兼容与迁移回退演练仍待专项验收。 |

## 本轮证据

证据目录为 `D:/CP6-test-artifacts/WP05-05/a-20270101T095437Z/`。候选 46 项通过，0 失败，0 跳过。修复前的 2 项预期失败单列。已有报告只用于核实基线能力，本段未把历史结果计入通过数。

| 层级 | 结果及原件 |
| --- | --- |
| 十项目构建 | .NET SDK 10.0.404，`dotnet build target.slnx -c Release --no-restore /m:2 --disable-build-servers /p:UseSharedCompilation=false`。原实现与候选分别 321、319 条警告，均 0 错误。见 `red-build.log:656–659`、`green-build.log:652–655`。旧测试中两条可空版本警告仍在，候选第 387–388 行是原有断言。 |
| 占位适配器 | `CP6.Tests/Plm/EngineeringToolCommercialIntentTests.cs:9–23` 直接调用实际 NoOp，未连接外部服务。`red-stub/results/p001.trx:8–27` 发送及删除均在第 19 行实得 true。`green-stub/results/p001.trx:8–9` 同样两个分支通过，验证否定结果、状态前缀及中文提示。 |
| 已采用的版模和原订单服务 | `pg-writer/results/p001.trx:8–11` 四项通过。`CP6.Tests/Erp/LegacyToolWriterPostgreSqlTests.cs:42–52,71–90,138–148,212–395` 核对同键、丢回包、变更和取消、实际 HTTP 四写入口。新增第 264–285 行逐项比较创建和改版响应与真实原键结果。 |
| 已采用的原订单关联服务 | `pg-link/results/p001.trx:8–11`、`pg-link-http/results/p001.trx:8–11` 各四项通过。`CP6.Tests/Erp/ToolOrderLinkPostgreSqlTests.cs:37–87,115–124,139–146,195–231` 覆盖创建、登记、并发、丢回包、指针漂移、歧义、短码冲突和实际 HTTP 查询。 |
| 原页面与面板 | Vitest 4.1.11，Node 20.19.0，单工作进程，组件使用模拟 API。`vitest.log:4–13`、`vitest.json` 记录编辑页 19、列表 4、订单面板 9 项通过。新增第 55–72 行直接核对动态提示与原键调用次数，避免把页面常驻提示误作原操作结果。 |
| 环境与对应关系 | `target.slnx` 列出项目。`versions.txt`、`steps.txt`、`red-sha256.txt`、`green-sha256.txt`、`results-check.txt` 记录版本、等待、时长、输入、程序集和结果摘要。测试在提交前执行，运行器所记 HEAD 为基线。候选源码与程序集按摘要核对，测试和 WebApi 目录中 Core 副本一致。 |

构建和测试逐次使用 `heavy-guard.ps1`，`HEAVY_WAIT=14400`，构建独占并退出编译服务。后端使用 `eng/development/run-cp6-tests.py --configuration Release --no-build --jobs 1 --order-cases 4 --timeout-seconds 900 --ports 55850-55899`，精确选择见各组同名 `.filter`。库例只用本机隔离 PostgreSQL 18.6。实际 HTTP 使用本机回环宿主。各组 `summary.json`、`partitions.json` 与 TRX 对照发现和执行数。

未运行真实 PE、非 PostgreSQL 旧写链、真实业务环境、浏览器端到端、全量回归、Actions 或发布。未改变权限、迁移、库存、技术资格、订单生命周期和前端产品逻辑。未推送或改台账。
