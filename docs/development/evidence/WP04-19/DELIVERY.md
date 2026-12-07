# WP04-19 订单剩余份额后继组启用协议交付

Main／DEV-1，Owner `CP6-EXEC`，`codex/wp04-19`。交付为 `ord-schedule-successor-adoption/1` 设计合同和本报告。总控对 R1 增量直接复核为 `PASS`；同 PR 台账登记待合并及远端包含关系核对后生效。原目标 `ERP-ORD-01` 继续开放，原运行验收为 `NOT_RUN`。

## 开工与基线

- `origin` 为 `GTX537/CP6`。开工查询的远端 `main`、本地 `origin/main` 和接收时的 DEV-1 detached HEAD 均为 `6d1f7c4cc575d6558f9979638006ec75add19db6`（#1393）。工作区干净，远端无 `codex/wp04-19`，按分支和卡标题分别核对无同卡 PR。席位入口于 2026-12-07 10:23:12 UTC 登记 `CP6:WP04-19`。只读开工核对自 10:20:47 UTC 起，派工停模型上限为 2 小时。
- WP02-10、WP04-32 为直接前置。台账登记时复核完整递归依赖：WP04-32 的直接前置还有 WP02-10、WP02-13、WP02-22、WP04-02；WP02-13 的完整余卡 WP02-13b 也须完成。递归前置及余卡共 17 项，均为 `DONE`，清单见下方「有效时间与台账生效」。S01／S02 历史前置按台账依赖读取，WP 定义按 `task-definitions.json` 读取。原报告仅列出部分递归边，现予补全。 `task-definitions.json:6497–6503,7597–7602`。
- 本卡唯一互斥资源 `Main:erp-ord-owner`。派工并行 WP10-49 的 WMS 互斥资源和文件与本卡无重叠。只使用已登记的 DEV-1。端口池 55440–55464，设计检查 N/A，实际监听为零。 `task-definitions.json:6531–6533,21181–21205`。

## 原范围、验收和原 AC

[原卡](../../task-plans/WP04.md#wp04-19)与 `task-definitions.json:6488–6551` 保持原定义。ACT 和 AC 使用原《ORD R02》1298–1351、3339–3363 行，《ORD R03》664–709、2599–2613、2731–2753 行。对应原件 SHA 与定位见 [原验收目录 R02](../../assessments/20261011/catalogs/commercial-finance.json#L18395)、[R03 物理原子性](../../assessments/20261011/catalogs/commercial-finance.json#L20410)和 [R03 迟到 Run](../../assessments/20261011/catalogs/commercial-finance.json#L20475)。

| 原条目 | 设计结论 | 原 AC 及未覆盖运行出口 |
| --- | --- | --- |
| 范围 1，按 ACT-029／030 明确剩余份额转出／转入、数量价格技术守恒 | §2–3 固化原责任坐标、Owner 原件、精确 UOM、原价税与技术映射。样例 A 发 30 保留，余 70 转 B40＋C30。 | `OD-R02-AC-029/030`、`OD-R03-AC-067`。实际原件、发运及信用前后 Cut 归 G02、G03。 |
| 范围 2，确定同库原子或协调启用协议、原退休／新生效唯一边界及 UNKNOWN | §1、§3.2、§5 采用 Planning 单一 PostgreSQL 成员事务，Sales 原退休和新生效随同一提交。原组及原命令恢复，缺证保持受控。 | `OD-R02-AC-030`、`OD-R03-AC-062/067`。实际并发与丢答归 G01、G04。 |
| 范围 3，版本化 Owner、锁序与故障点，不以先建新 Demand 再删旧代替切换 | §2、§4、§5 固定封闭输入、原件摘要、外层资源顺序与提交边界。历史及准备持久可追溯，只有一次组决定改变效力。 | `OD-R02-AC-029/030`、`OD-R03-AC-062`。共同门、所有 writer 封闭以及实际存储发布归 G01、G02、G05。 |
| 正例 1，一份剩余任何时刻最多一个有效供给输入 | §3.2 以坐标非重叠、唯一成员头及一个 MVCC 提交推演。准备或未知不会放行新成员。 | `OD-R02-AC-029/030`、`OD-R03-AC-067`。实际旧 Run 和双连接证明归 G01。 |
| 正例 2，重复原组启用只读同一组结果 | §5 命令槽与组决定复用原 `ActivationResult` 字节，持当前读门才披露。已经成功后重投没有新业务效果。 | `OD-R02-AC-030` 的结果凭证和原 ACT-046 原操作读边界。重放、撤权、异体和提交丢答归 G04。 |
| 反例 1，跨库原子无法证明时保持不可启用 | §1、§5 明确 `ACTIVATION_CAPABILITY_UNPROVEN`，禁止部分启用。准备和控制保持可核。 | `OD-R03-AC-062`。真实异库反例归 G01，运行采用归 G05。 |
| 反例 2，范围限于订单剩余份额 | §3 保留已发生的发运／开工和相应技术。修改实际工单、库存、共享供给、AR、已生效预留的决定仍归各原 Owner。 | `OD-R02-AC-030`、`OD-R03-AC-067`。真执行与信用原件由 G02、G03 接续。 |

[设计合同](../../contracts/ord-schedule-successor-adoption.md)保存精确场景与故障点。上述结论均为设计推演，产品行为、部署与实际原 AC 执行均 `NOT_RUN`。

## 核对的主线事实和设计输入

| 核对项 | 固定引用、已交付边界及本卡采用 |
| --- | --- |
| WP04-14／#1391 | [`SalesOrderDraftOwnerV1.cs:17–44`](../../../../CP6.Core/Services/Erp/SalesOrderDraftOwnerV1.cs#L17) 保留稳定行／交期、编辑版与有效版分离和 `ORD1:{orderId}:{base64url}` 强标签。原带引号标签的版本是 8 字节大端头版本的无填充 Base64URL。 [`OrderSourceFacts.cs:40–84`](../../../../CP6.Core/Services/Erp/OrderSourceFacts.cs#L40) 的 Npgsql 事务、原订单根先于明细、事务局部登记和保存点回滚。 [R2 报告:224–235](../WP04-14/DELIVERY.md#L224) |
| WP04-32／#1325 | 原订单、稳定原行／交期与作用范围目录，原 H10／H32 原件、源头、控制生效时点、原结果和发布水位。 [`OrderSourceReader.cs:92–123`](../../../../CP6.Core/Services/Erp/OrderSourceReader.cs#L92)、[`OrderSourceParticipant.cs:139–211`](../../../../CP6.Core/Services/Erp/OrderSourceParticipant.cs#L139)。合成历史证据和已交付写者清单分别见 [`DELIVERY.md:34–44`](../WP04-32/DELIVERY.md#L34) 与 [`:121–142`](../WP04-32/DELIVERY.md#L121)。Sales 原生已发和来源门覆盖本地观察，实际 WMS 发运与在途全集仍需各原 Owner 的证据。 |
| WP11-06／#1392 | 按交期证互斥：原 AR、订单未开票本金、唯一可计的有效预留正增量三项相加。缺同 Cut 目录、断链和双计返回 `UNKNOWN`。 [`CreditSalesExposureV1.cs:67–103`](../../../../CP6.Core/Services/Fin/CreditSalesExposureV1.cs#L67)、[`CreditExposureDirectoryV1.cs:98–165`](../../../../CP6.Core/Services/Fin/CreditExposureDirectoryV1.cs#L98)、[交付记录:7–17、47–54](../WP11-06/DELIVERY.md#L7)。新旧归属与预留最终参与留 G03。 |
| WP02-10／WP02-13／WP02-13b | 可信租户、当前权限及最终授权 fence，原生共同 UoW、原键及结果、UNKNOWN、本地审计／Outbox 与业务同提交。按各原角色决定披露，真实外部投递不当作 Owner 已应用。 [WP02-10:7–20](../WP02-10/card-closure/DELIVERY.md#L7)、[WP02-13:9–19](../WP02-13/card-closure/DELIVERY.md#L9)、[WP02-13b 交付](../WP02-13b/DELIVERY.md) |
| WP06-13 现有 Planning 底座 | 复用 Planning `operation → lineage → Sales` 局部顺序及真 H10／H32 原件处理。当前接收实现只涵盖初次 H10 与部分 H32，不能推定组采用。 [`DemandSourceIntake.cs:82–145,178–191`](../../../../CP6.Core/Services/Plan/DemandSourceIntake.cs#L82)、[`DemandSourceIntake.Authorization.cs:66–87`](../../../../CP6.Core/Services/Plan/DemandSourceIntake.Authorization.cs#L66)、[合成原件报告:81–84](../WP06-13/DELIVERY.md#L81) |

下表列出原卡 `source_refs`，每项保持原版本与适用边界。

| 输入 | 对设计的约束 |
| --- | --- |
| [PostgreSQL 基线:7–35](../../08-postgresql-baseline.md#L7)、[实施评估:5053–5065](../../assessments/20261011/implementation-assessment.json#L5053) | 使用 PostgreSQL，S02-00 只决定布局。保留既有 `TenantId`、Owner、原键与原件。旧生命周期用于辨识接线范围。 |
| [ERP-ORD-01:332、369–370](../../../design-handbook/modules/ERP-ORD-01.md#L332)、[commercial-finance 原目录](../../assessments/20261011/catalogs/commercial-finance.json#L18395) | 保留原 ACT-029/030 和 R02／R03 的数量、历史、晚到及未证边界。 |
| [商业物理合同:29–54、140–180](../../../design-handbook/remediation/02-commercial-physical-contracts.md#L29)、[共同事务与恢复:9–41、78](../../../design-handbook/remediation/03-transactions-and-recovery.md#L9) | 沿用封闭原 wire、原键、共同成员事务和 PostgreSQL 资源图。履约采用 F−1 后 F0 再 Owner 头。 |
| [商业 Owner 登记:100–132](../../../design-handbook/remediation/assets/commercial/commercial-owner-bindings-1.0.0.json#L100)、[商业 OpenAPI:10063–10245](../../../design-handbook/remediation/assets/commercial/commercial-wire-1.0.0.openapi.json#L10063)、[ORD／DEM 字段:1490–1501、1755–1767](../../../design-handbook/remediation/assets/commercial/ord-dem-fields-1.0.0.json#L1490) | 复用准确组成员、清单和结果形状，稳定 `ActivationGroupId`、不可变 `TransferOutInMap`，完整原件和原摘要独立保存。 |
| [Finance Recovery schema:440–478](../../../design-handbook/remediation/assets/finance-recovery/contracts.schema.json#L440)、[采用登记:274–290](../../../design-handbook/remediation/assets/finance-recovery/owner-adoption.json#L274) | 记录原生事务、锁和确定终态／未知；Sales 母集合、完整写者与同库可证。历史候选的 SQL Server 细节不移植。 |
| [共享消费映射:9–35](../../../design-handbook/remediation/07-shared-consumer-mappings.md#L9)、[sidecar:81–121](../../../design-handbook/remediation/assets/shared-consumers/sidecar-1.0.0.schema.json#L81)、[共享验收:108–120](../../../design-handbook/remediation/assets/shared-consumers/acceptance.json#L108)、[共享验证范围:1–6](../../../design-handbook/remediation/assets/shared-consumers/validation.json#L1) | 采用完整原件、版本／摘要域分离、未知回查与独立投影的共同纪律。工程和共享能力的静态设计验证不算 ORD 运行能力。 |

## 剩余出口与依赖边

`task-definitions.json` 对 `WP04-19` 的依赖回查得到且只得到 **WP06-02 与 WP04-20**。下表以消费方依赖提供方的方向列边，并列出实际运行门的责任分派。涉及信用、WMS、源和发布的提供者或专项联验不改变本卡的直接边。

| 剩余出口 | 原 AC／门 | 已有依赖边或责任来源 |
| --- | --- | --- |
| 真准备、不可拆组成员事务、旧 Run 与原组决定 | `OD-R02-AC-029/030`、`OD-R03-AC-062/067`，G01、G02、G04 | **WP06-02 → WP04-19**。原定义 `:12279–12322`。WP06-02 同时依赖 WP04-17 和 WP06-13，以真实释放和接收底座验证。 |
| 真 Sales 交期、旧谱系退休、精确转移和当前控制、原组恢复 | `OD-R02-AC-029/030`、`OD-R03-AC-062/067`，G01、G02、G04 | **WP04-20 → WP04-19、WP06-02**。原定义 `:6555–6596,6616–6622`。相关 H32 和实际发运按 WP04-18 与 WP10-19 原责任取证。 |
| 信用互斥归属、预留、同一 Cut 和 C04 两路锁序采用 | `OD-R02-AC-030` 的商业责任及 `OD-R03-AC-067`，G03 | WP04-20 在直接边上交付 Sales 采用。**WP11-07 → WP11-06** 的原边承接预留与 Sales／AR 最终参加。两卡联验证明实际同序或隔离，原定义 `:6574–6581,21951–21975`。 |
| 实际跨域撤权及迟到恢复 | `OD-R03-AC-062/067`，G04 | WP06-02、WP04-20 保各自运行验收，WP14-08 按原专项职责联验。原定义 `:31838–31844`。无新增依赖边。 |
| 独占测试副本前向迁移／旧写者切换／应用兼容回退演练 | `OD-R03-AC-062/067`，G05 | WP14-09 保留演练、原数据摘要与恢复核对。原定义 `:32248–32254`。无新增依赖边。 |
| 实际发布部署采用 | `OD-R03-AC-062/067`，G05 | 需独立授权，无责任卡，须总控／用户另行授权立卡。业务入口仍由 WP06-02、WP04-20 提供证据。 |

## 自查表 A–G

以下文件行号均指本报告的设计合同 `docs/development/contracts/ord-schedule-successor-adoption.md`，本表的场景为设计探针，运行状态均 `NOT_RUN`。N/A 表示该项需要的实际入口或交付物超出设计卡范围。

| 项 | 自查证据或 N/A 理由 |
| --- | --- |
| A1 | 合同 `:118,130,148`，设计探针「撤权／跨租户／缺键」要求统一 404 字节体，行／字段／动作权限复核后方可披露。实际 HTTP 两侧对照归 G04。 |
| A2 | 合同 `:80,117–118,148`，设计探针「原组查询先过当前读门」对比无命中、不可读及零可读范围的同体 404，另查有权同组同版异摘要 409 和同摘要原结果。真实响应及范围收窄／恢复归 G04。 |
| A3 | 合同 `:80,118`，设计探针「用普通 Owner 读门重核每个相关对象及字段」，包括菜单停用和撤掉当前能力。入口接线归 WP06-02／WP04-20。 |
| A4 | N/A。本卡没有新增实际 HTTP 端点或权限反射登记。 |
| B1 | 合同 `:87`，设计探针「未登记对象原路径，已登记范围有绕过即闭门」。本卡无旧入口写入。 |
| B2 | N/A。本卡无原 DTO 或旧入口修改，未运行旧请求重放。 |
| B3 | N/A。本卡无旧入口行为变更。 |
| C1 | 合同 `:15,38–40`，设计探针「UUID 按值、opaque 键按原值、等价集合顺序摘要不变」。 |
| C2 | 合同 `:15,25,38–40`，设计探针「外部 ID、版本、强标签和封闭字段按原合同判定」。 |
| C3 | 合同 `:15,38`，设计探针「同一主线 UUID 值的大写 D 形在内部匹配，原 wire 若要求标准小写 D 则拒绝外部大写或非规范输入」。未运行用例。 |
| D1 | N/A。本卡无表、函数或迁移。原表直接 ACL 及 schema `USAGE` 的采用约束在合同 `:72`。 |
| D2 | N/A。本卡无新增授权。原件权限逐对象的设计约束在合同 `:72`。 |
| D3 | N/A。本卡无 ACL 变动、撤组及合法成员用例。设计约束在合同 `:72`，实际证据归 G05。 |
| D4 | N/A。本卡无迁移，未执行迁移前后摘要验证。G05 保留该出口。 |
| E1 | N/A。本卡无前端恢复记录。设计仅规定 Owner 原键和原件恢复。 |
| E2 | N/A。本卡无前端存储状态。确认回滚与提交未知的后端设计分别见合同 `:125–126`。 |
| E3 | N/A。本卡无页面请求、页签或前端回执接线。 |
| E4 | N/A。本卡无草稿清空、替换入口或 store 变更。 |
| E5 | N/A。本卡无 i18n 或拒绝展示变更。设计区分已持久终局和预提交拒绝，见合同 `:116–130`。 |
| E6 | N/A。本卡无前端回执比较或 Vitest。服务端设计要求输入和证明的每个必填字段真实存在，缺字段不能互相匹配，见合同 `:29,38–40`。 |
| F1 | 合同 `:70–72,85`，设计探针「参加者只使用外层 UoW，业务、原回执及 Outbox 同提交」。运行归 G01。 |
| F2 | 合同 `:125–126`，设计探针「确认中止整笔按原键，COMMIT 回包丢失只恢复原组」。故障注入归 G04。 |
| F3 | 合同 `:71,125`，设计探针「第二批写失败，第一批与回执、消息同回滚」。双连接证据归 G01。 |
| G1 | 本报告「剩余出口与依赖边」逐行核对 `task-definitions.json:6567,12295` 的两条直接边。 |
| G2 | N/A。本卡是下游实现前置的 DESIGN。交付精确合同与绑定，真实消费者运行证据沿 WP06-02、WP04-20 接续。 |

## 文档检查与工作区处置

- 仓内检查为 `python -B scripts/check-docs-links.py` 加本卡两个 Markdown 路径、`git -c core.longpaths=true diff --check` 及相对固定 main 的完整差异集中检查。候选提交和精确 `origin/main` 的工作流审查使用 `node scripts/check-workflows.mjs`。实际日志与候选提交、树及席位复核记录一并放在 `D:/CP6-test-artifacts/WP04-19/exec-20261207T102047Z/work/`。工作流审查是静态检查。
- 产品编译、测试、迁移、数据切换、环境部署和 Actions 为 N/A。本卡不产生 TRX，也不复用主线产品测试来证明后继组运行。主线证据限上表列出的各自原范围。
- 只提交合同与本报告，保存 DEV-1 的本地任务分支供总控复核。总控负责后续推送、Draft PR、台账登记及席位收尾。

## R1 返工

总控复核原件 `D:/CP6-test-artifacts/WP04-19/coord-verify-20261207T104534Z/RECEIPT.md`，结论 `FAIL`。在 DEV-1 原分支从 `954473001a5b02baa50d7b6c9070fdae9dc134bd` 接续，复核依据为 `origin/main@6d1f7c4cc575d6558f9979638006ec75add19db6`。ACT-029／030 守恒、单事务切换、同组重放和跨库未证禁用沿用总控通过的设计结论。运行验收为 `NOT_RUN`，G01–G05 为 `UNPROVEN`。

| 复核阻塞 | R1 修改和引用核对 |
| --- | --- |
| C04 锁序 | 合同 `:83–84,89–103,147` 分列伙伴先取 BP 原件锁再盘点 Sales，以及订单先锁目标单再取 BP 原件锁再盘点其余订单。两路在盘点后进入信用策略和 Cut。已核对 `NOWAIT` 保存点、伙伴身份表锁、订单根及明细、账套行与咨询锁，以及目标单较大时的 AB／BA 等待环。G03 的实际同序／隔离证据由 `WP04-20`、`WP11-07` 承接，定义 `:6574–6581,21968–21975`，台账 `:217625,235520` 均为 `PLANNED`。 [CreditExposureOwnerV1.cs:69–104、130–161、196–199](../../../../CP6.Core/Services/Fin/CreditExposureOwnerV1.cs#L69)、[CreditSalesExposureV1.cs:31–49、54–72](../../../../CP6.Core/Services/Fin/CreditSalesExposureV1.cs#L31)、[BusinessPartnerFinanceReferenceReader.cs:172–195、337–377](../../../../CP6.Core/Services/Fin/BusinessPartnerFinanceReferenceReader.cs#L172)、[BusinessPartnerIdentityOwnerV1.cs:53–59、75–84、95–108](../../../../CP6.Core/Services/Erp/BusinessPartnerIdentityOwnerV1.cs#L53)、[CreditPolicyOwnerV1.cs:113–132](../../../../CP6.Core/Services/Fin/CreditPolicyOwnerV1.cs#L113)、[信用门定义:126–159](../../../../CP6.Persistence.PostgreSql/Migrations/Core/20261206234040_CreditPolicyRegistryV1.cs#L126) |
| 原组查询 | 合同 `:118,148` 先核当前读门及原对象披露权。无命中／不可读为逐字节同体 `404 NOT_VISIBLE`，有权同组同版异摘要为 `409 ACTIVATION_MANIFEST_CONFLICT`，同摘要读原结果。逐字核对原补充冲突句，并核对 OpenAPI 的查询能力、两种封闭形态与 404／409。 [商业物理合同:174](../../../design-handbook/remediation/02-commercial-physical-contracts.md#L174)、[OpenAPI:6089–6102、6137–6154、12481–12532](../../../design-handbook/remediation/assets/commercial/commercial-wire-1.0.0.openapi.json#L6089) |
| G05 责任归属 | 合同 `:149–150` 逐字引用 WP14-09 测试副本演练范围，实际发布部署采用需独立授权。检索 `task-definitions.json` 的 `scope`，核对 WP02-27／28／29 的包与候选交接、WP12-20b 的 OA 通知投递切换、WP14-09 的副本演练及 WP14-10 的本地验收／候选交接，均未覆盖本协议实际发布部署采用。该出口为「无责任卡，须总控／用户另行授权立卡」。 [定义:1922–1924、1968–1970、2018–2020](../../task-definitions.json#L1922)、[定义:28675–28684](../../task-definitions.json#L28675)、[定义:32248–32254](../../task-definitions.json#L32248)、[定义:32306–32312](../../task-definitions.json#L32306)、[PostgreSQL 基线:7–9](../../08-postgresql-baseline.md#L7) |

R1 的差异检查、静态工作流检查、本地链接检查及席位复核证据位于 `D:/CP6-test-artifacts/WP04-19/` 的 `R1-*` 记录。运行验收仅保留设计探针。DEV-1 用于保存本地返工提交，待总控复核。

## 同 PR 复核与生效

- 首轮总控独立复核 `FAIL`：C04 锁序与主线不一致、原组查询缺少已披露组的摘要冲突分支、G05 将实际发布部署采用错误归属 WP14-09。原件 `D:/CP6-test-artifacts/WP04-19/coord-verify-20261207T104534Z/RECEIPT.md`。
- R1 按两路主线锁序修订并保留可能等待环为 G03 `UNPROVEN`；原组查询明确 404／409／原结果三分支；G05 拆为 WP14-09 的独占测试副本演练和需独立授权的实际发布部署采用。实际发布部署采用无责任卡，须总控／用户另行授权立卡。返工依据 `D:/CP6-test-artifacts/WP04-19/WP04-19-REWORK-R1-CARD-20261207.md`，执行原件 `D:/CP6-test-artifacts/WP04-19/rework-r1-dispatch-20261207/codex-last.txt`。
- 总控直接复核 R1 增量 diff 后判 `PASS`，裁定来源 `D:/CP6-test-artifacts/WP04-19/WP04-19-LEDGER-CARD-20261207.md`。首轮 47 个本地链接和 R1 84 个本地链接均 0 错误；各轮文档差异和静态工作流检查通过，R1 原件为 `D:/CP6-test-artifacts/WP04-19/R1-diff-check.txt`、`R1-workflows-exit.txt`、`R1-docs-links.txt`。这只证明设计卡文档与复核，不代表产品运行通过。
- 同一 [Draft PR #1394](https://github.com/GTX537/CP6/pull/1394) 的候选为 `6c3950284a0b440b98a4ca41b74bffb0f2def04d`。台账的 `remote_main_sha` 字段暂存该待核候选祖先，不是已核实的远端 main 合并 SHA。仅在 PR 合并受保护 main 且总控确认远端同时包含候选和台账提交后，卡级 DONE 登记才生效。目标未关闭，原 AC 运行 `NOT_RUN`，G01–G05 均 `UNPROVEN`。

## 有效时间与台账生效

- 首轮 `launch.ps1` 最后写入 UTC `2026-12-07T10:20:22.7394707Z` 至 `run.done` 内容完成 UTC `2026-12-07T10:44:18.7538003Z`，计 `1436.0143296` 秒；R1 对应 `2026-12-07T10:53:25.8810625Z` 至 `2026-12-07T11:02:43.6511804Z`，计 `557.7701179` 秒。原件分别位于 `D:/CP6-test-artifacts/WP04-19/dispatch-20261207/` 与 `D:/CP6-test-artifacts/WP04-19/rework-r1-dispatch-20261207/`。
- 合计 `1993.7844475` 秒，台账按毫秒记 `1993.784` 秒，低于 M 卡 `14400` 秒预算和 `21600` 秒强制拆分线，不使用缓冲；不计轮间等待、总控复核与台账登记时间。
- 严格前置全集：S01-01、S01-02、S01-09、S02-00、WP02-01、WP02-02、WP02-03、WP02-07、WP02-10、WP02-13、WP02-13b、WP02-22、WP04-01、WP04-02、WP04-32、WP11-01、WP11-65；均为 `DONE`。递归边及状态原件 `D:/CP6-test-artifacts/WP04-19/ledger-exec-20261207/strict-prerequisites.json`。
