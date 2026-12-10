# WP02-33（原称 WP02-05c）历史 CRM 原来源批准与首次 Bootstrap

开工与验证基线为 Main `9b0f7c626ff29a4f2e8c9af614b330c81e83963b`。交付前主线快进至 `077ec03fbf8a90ef5a1219f6e4e4f2ebef66e651`，两基线之间只有文档和台账变更。本卡按 [WP02-33](../../task-plans/WP02.md#wp02-33) 正式登记，范围及验收与原派工一致。初次执行以 WP02-05c 和 `codex/wp02-05c` 登记；用户选定编号方案 A 后，以 WP02-33 在 DEV-2 接续候选，现登记分支为 `codex/wp02-33`。前置 [WP02-05b](../WP02-05b/DELIVERY.md) 为 DONE。验收使用隔离 PostgreSQL 18 和明确标记的模拟历史原件。

## 专用路径

- `POST /api/platform/tenant/{id}/identity-source-v1/legacy-enrollment` 复用平台管理员原生会话、当前主体复核、CSRF 和批准时间窗。原键为 `OperationRef`。`ExpectedRevision` 为 `unregistered`，`ExpectedSourceSha256` 对应准确原绑定。请求必须提供 `Source`、`OwnerApprovalRef` 及批准起止时间。
- 原件保管方在独立提交中保留准确历史原件。`cp6_identity_legacy_v1.legacy_source_evidence` 保存租户、原绑定的规范 JSON UTF-8 字节、批准引用的 JSON UTF-8 字节和历史快照清单 SHA-256。清单按 `AggregateId` 序数排序，使用原 `IdentityVersion` 序列及其 `PayloadSha256`。单条事件的实际 UTF-8 字节仍按原 SHA-256 与冻结合同复核。保管方可为同一租户追加独立证据，成功回执关联准确租户及批准引用摘要。
- 申请、历史绑定和宿主当前绑定须完全一致。既有来源的 issuer、slug 及服务客户端冲突判定继续由共同校验处理。来源登记以修订 `0` 接纳。当前管理员在 PostgreSQL `Serializable` 事务持 IAM 门及原 Bootstrap 根锁，写入来源登记，按既有写者补齐缺失目录，再完成 Bootstrap 并存原回执。发现已有快照与当前 Main 原事实分歧时拒绝，保留历史字节、版本和摘要。
- `POST /api/platform/tenant/{id}/identity-source-v1/legacy-enrollment/read` 经原生当前会话及原批准人匹配，按原键返回已提交的原回执。缺租户、缺引用、缺原键及当前失权走同体响应。确定序列化中止按原键整笔重取证，提交结果未知时按原键查询。既有后继发布继续走 `commands` 和 `commands/read`。
- 专用迁移在 Main 建立同一身份来源 Owner 的附属 schema。回执沿原发布回执表和原 schema 的直接授权派生，历史证据的追加权归数据库 Owner。两张表仅追加。原来源、目录、会话及业务表的位置均保留。

## 未证门和下游

已存在的 Main `Snapshot` 原件记录租户、聚合、原版本、内容和摘要。旧目录原合同还记录 issuer、region、包及存储标识，撤权原件可交叉核对其 issuer。当前资料未证明某个真实未登记租户的完整历史 slug、service／reader 客户端全量映射及其与同一历史快照批次的绑定。宿主启动配置、候选来源摘要和申请中自报的批准引用均须另核独立历史原件。部署前的真实档案准备、生产环境和 CRM 实际采用保留为未证。

正式台账登记 `WP02-05b → WP02-33`。草案列出的两个采用接缝仍用于说明责任归属。正式台账中 WP02-06 与 WP02-30 已为 DONE，草案接缝尚未登记为直接前置。

| 正式依赖或草案采用接缝 | 本卡 Main 交付合同 | 剩余出口 |
| --- | --- | --- |
| WP02-05b → WP02-33 | 复用原生授权、批准窗口、精确前驱及原键原回执合同 | 真实历史原件须由来源保管方提供。 |
| WP02-33 → WP02-06（草案） | 同 TenantId 的准确绑定、首次 Bootstrap 完成后的原 C02 目录和可读版本边界 | 本补充路径的 CRM 实际采用、三方注册登录、冲突隔离、重建、旧会话和最终授权仍需对应环境证据。映射 `AC-ID01-01/04/05/06`、`AC-ID05-01/02/03`、`AC-TN04-04` 的适用 CRM 边界。 |
| WP02-33 → WP02-30（草案） | 同一 Main Bootstrap 及来源门，目录可用性来自已提交事实 | 本补充路径对独立入站与手工 Lead 原授权合同的实际采用仍需对应环境证据。 |

Main 本卡给出同一租户及同一来源接纳、原字节保全、拒绝错映射、完整目录条件及原键原结果。上表映射 [INT-ID-01](../../../design-handbook/modules/INT-ID-01.md) 和 [原 AC 目录](../../assessments/20261011/catalogs/foundation.json)。涉及新 slug、issuer 或 region 的变更及会话处置仍沿用 WP02-05b 后继合同。

## 验证与旧入口对照

证据目录为 `D:/CP6-test-artifacts/WP02-05c/exec-20261210T050008Z`。无缓存还原从 GitHub Packages 取得五个 `CP6.Platform.*` 0.11.0 包，`restore-auth-masked.log` 记录远端 GET 与 HTTP 200。

| 验收 | 实际证据 |
| --- | --- |
| 同一历史来源获批、原件保全、补齐目录、原键重放 | 原生 HTTP 允许当前管理员批准，保留全部旧快照，补齐缺少的角色快照，返回已完成的 C02 目录。同键批准和原键查询读回相同原始字节。 |
| 拒绝未批准及错来源 | 原有启动回归仍报 `C02_SOURCE_ENROLLMENT_REQUIRED`。反例覆盖缺历史证据、错租户、错 slug／issuer／region／client、前驱不符、历史清单不符、批准过期、撤权及同键异体。测试实际追加完整独立档案后可成功接纳，错误档案仍保全。 |
| 事务、并发和恢复 | 双连接证实未提交登记与 Bootstrap 不能开放目录。批准过期和故意回滚均无遗留，竞争只有一方生效。PostgreSQL 40001 重试原命令，提交回包注入丢失后沿原键查回已提交回执。Bootstrap 共用根锁，保存点回滚后重取。 |
| 主线旧请求重放 | `MAIN-COMPARISON.md` 对照新租户目录、已登记来源查询、旧发布的同来源拒绝和旧封闭 DTO 的 HTTP 400。四项原始响应字节一致。HTTP 400 组在两套隔离宿主固定相同诊断追踪标识。WP02-05b 可运行的后继发布回归继续核对真实后继及原回执。 |
| 前滚迁移和授权 | 隔离库前滚保留原快照。版本只读角色无回执访问权，继承合法角色的成员可读写回执，撤组立即失权。PUBLIC、纯成员及默认权限注入均按直接 ACL 检查。生成的 Core 审查目录仅追加本卡 1 项迁移、1 项函数、4 项触发器，原依赖目录字节一致。 |

最终有效结果为 373 项，371 通过，2 项为确切主线同指纹的 C03 冻结样例，无候选新增失败。租户事务组 62 项、权限反射与种子组 145 项全部通过。TRX 计数和 SHA-256 见 `TEST-RESULTS.md`，A–H 和红绿探针见同目录 `RECEIPT.md`。13 项动态 HTTP 宿主场景按席位限制记录为未运行，不计为通过。本卡使用 DEV-2 专属端口和隔离 PostgreSQL，远程 Actions 运行次数为零。

## 总控独立复核

总控独立复核 **PASS**：四组定向验证 165/165，无失败、无跳过；权限反射与种子 145/145，Core 目录重生成与候选逐字节一致，其他 Owner 表零改动。主线程序独立重放四个旧入口，响应逐字节一致。两项 C03 冻结样例与主线逐项同指纹；13 项动态 HTTP 宿主场景仍未运行。复核无 BLOCKER／NIT，原件为 `D:/CP6-test-artifacts/WP02-33/coord-verify-20261210T060517Z/RECEIPT.md`。

## 有效时间与生效条件

执行有效时间按各次 launch 至 `run.done` 计，独立复核和本次台账登记不计。首轮 04:11:20Z–04:15:41Z 约 261 秒，GitHub Packages 401 后停工、零产品改动；续做 04:59:10Z–05:58:38Z 约 3,568 秒，合计约 **3,829 秒**。原件分别为 `D:/CP6-test-artifacts/WP02-05c/dispatch-20261210/{launch.ps1,run.done}` 与 `D:/CP6-test-artifacts/WP02-05c/dispatch-r2-20261210/{launch.ps1,run.done}`。M 卡预算为已授权从 WP05-04 划拨的 14,400 秒，强制拆卡线为 21,600 秒。

## 集中审查

| 共用文件 | 改动理由及旧调用方的证据 |
| --- | --- |
| `IdentityBootstrapService.cs` | 历史批准参加者复用原根锁、目录枚举及完成写入。常规初始化仍走其原独立事务。主线目录重放和既有 Bootstrap 回归覆盖旧入口。 |
| `IdentitySnapshotWriter.cs` | 历史补齐对已有版本执行保全比较，缺失事实调用原写者。常规调用沿既有登记、锁、原摘要比较和版本分配走，写者回归覆盖。 |
| `IdentitySourceBindingV1.cs` | 加入历史原件查询和首次登记。常规来源注册及校验继续使用原函数，初始配置认领历史失败断言逐字保留。 |
| `IdentitySourcePublicationV1.cs` | 复用当前主体、时间窗、原绑定校验、映射冲突及回执原字节比较。新事务模式只用于历史接纳，后继发布原方法继续使用原事务模式。 |
| `IdentitySourceControllerV1.cs` | 加入两个独立 POST 路由并复用原生授权。旧 DTO、HTTP 状态和响应由实际主线重放核对。 |

DEV-2 保留 WP02-33 登记。台账与产品候选同属 [Draft PR #1407](https://github.com/GTX537/CP6/pull/1407)；卡级 DONE 在该 PR 正常合并并核对远端同时包含产品候选和台账提交后生效。
