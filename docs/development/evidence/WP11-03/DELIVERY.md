# WP11-03 供应商受益银行版本与秘密披露

## 卡级登记

WP11-03 在 `codex/wp11-03` 登记卡级 DONE。总控已登记 Draft PR，远端交付候选为 `4b9c11626238a0942208e6d71a20239737e874d7`。本地合并提交 `e94b4838fe64f494aae52efc326ca55513605029` 已纳入核实的 `origin/main@36c8987f33167ac22cbca541b60f6ccca0313d59`，合并无冲突。卡级登记在 PR 合入受保护 `main`、核对远端同时包含产品候选和本次台账提交后生效。实际合并 SHA 和合并后冒烟以总控回执为准。 [PR #1358](https://github.com/GTX537/CP6/pull/1358)

本卡新增 PostgreSQL 前滚迁移 `20261130103000_SupplierBeneficiaryBank`。前滚及非属主写者验收使用隔离 PostgreSQL 18 和模拟业务数据。实际环境迁移、发布及部署须逐次批准。

## 总控独立复核

首轮 `coord-verify-20261201T032455Z` 对 `65c55c817` 判定 FAIL。四项阻塞分别是旧 BP 付款引用回归、撤销核验资格后仍返回核验动作，页面仍可登记原键、非属主 BP 写者前滚后正式绑定缺权，以及正式绑定未覆盖提交期 40001 整笔重试。 [首轮复核原件](<D:/CP6-test-artifacts/WP11-03/coord-verify-20261201T032455Z/COORD-VERIFY.md>)

R2 `coord-verify-r2-20261201T053503Z` 判定 PASS，首轮四项阻塞全部闭合。复核远端交付头 `4b9c1162`，独立测试 `31883b9172b237283187d712478df0eaacb34409`（树 `3596b27a1707f3e4b79402eb1e9e21d930ef0da9`），两者差异为交付回执。与 `2e3066cd` 的旧 BP 对照在两侧各通过 1 项。非属主前滚、撤资格及两类 40001 组合通过 1 项。页面撤资格及原键处理通过 6 项，另 5 项由选择器排除。`36c8987f` 的 92 个增量路径与产品候选的 27 个路径无交集，合并组合仅有静态核对。 [R2 复核原件](<D:/CP6-test-artifacts/WP11-03/coord-verify-r2-20261201T053503Z/COORD-VERIFY.md>)

| R2 实测 | 通过 / 执行 | 原件 SHA-256 |
|---|---:|---|
| 主线旧 BP 付款、收款 | 1 / 1 | [ecb4205b6b65882887792171c4fc3feb1952e8561ebf76a4f155ce455692501b](<D:/CP6-test-artifacts/WP11-03/coord-verify-r2-20261201T053503Z/main-legacy/results.trx>) |
| 候选旧 BP 付款、收款 | 1 / 1 | [e1a76696d14156a6db8bc41e3bdee2c4b1ce9e77f3fad423be53d4fef3c9fc4e](<D:/CP6-test-artifacts/WP11-03/coord-verify-r2-20261201T053503Z/candidate-legacy/results.trx>) |
| 非属主前滚、撤资格及 40001 | 1 / 1 | [60fe951c7445c10de7ce45fd8143b146df738aa0988b52b4741489afd5bf0099](<D:/CP6-test-artifacts/WP11-03/coord-verify-r2-20261201T053503Z/candidate-bank/results.trx>) |
| 页面撤资格及原键处理 | 6 / 6 | [0d038376340b392b0189e518668e19e8584500ba3507c34dd1590e1e4dfccbbe](<D:/CP6-test-artifacts/WP11-03/coord-verify-r2-20261201T053503Z/web/vitest.json>) |

FIN-MASTER-01 原 AC 累计通过 94/156，附录 C 累计通过 69/239，必需修订运行场景 0。WP11-04 正式承接 42 项原 AC 和 105 组附录，WP14-08 正式承接 14 项和 40 组。补充卡建议保留 6 项和 25 组。专业发布原件验收（1 项和 22 组）、字段披露与安全定位（3 项和 3 组）暂挂 WP11-04，ERP 与 FIN-MASTER 付款银行映射联验（2 项原 AC）暂挂 WP11-20 的付款准备链，补充卡立卡后改挂。全部剩余项保持 NOT_RUN，逐项原断言及承接理由见原验收表。 [原 AC 承接](#原-ac-承接) · [原验收逐项状态](#原验收逐项状态)

## 有效时间与预算

| 执行轮次 | 有效秒数 | 累计秒数 | 计时原件 |
|---|---:|---:|---|
| 首轮全量及受影响复验 | 11,842 | 11,842 | [首轮交接](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/handoff.json>) |
| R1 四项阻塞返工及定向复验 | 3,625 | 15,467 | [R1 交接](<D:/CP6-test-artifacts/WP11-03/exec-20261201T040857Z-r1/handoff.json>) |
| R1b 银行正式绑定组合复验 | 1,297 | 16,764 | [R1b 最终交接](<D:/CP6-test-artifacts/WP11-03/exec-20261201T051053Z-r1-bank/handoff.json>) |

执行侧累计 16,764 秒（4 小时 39 分 24 秒）。首轮独立复核的四项阻塞返工及银行组合夹具补权产生超支。按总控授权，超 M 预算 14,400 秒的 2,364 秒计入缓冲，距 21,600 秒强制拆分线 4,836 秒，新增拆分 0。执行侧全量运行一次，后续按影响定向复验并复用对应源码树的原件。

## R1 追加复验 · 主线权限核实

主线可正式写入 BP 资料的非属主角色已具备取行版本所需的序列权限。此次只在夹具中为独立 BP 登录补齐 `USAGE ON SEQUENCE cp6_storage_core.rowversion_v1`（`SupplierBankPostgreSqlTests.cs:82`）。

- 在已核实的 `origin/main@2e3066cd`，普通资料确认就通过 `BusinessPartnerWorkspaceV1.Commands.cs:263` 调用 `TouchRoot` 更新伙伴行。核心基线迁移安装行版本触发器，清单含 `public."T_WebBusinessPartner"`（`PostgreSqlCoreTokenTablesV1.cs:127`）。`PostgreSqlTokenV1.cs:16–26` 以调用者权限对每次插入或更新执行 `nextval`。上轮缺少这一授权的独立登录只改 BP 名称，已经在同一触发器因序列权限不足报 42501。[上轮 PG 诊断](<D:/CP6-test-artifacts/WP11-03/exec-20261201T040857Z-r1/r1-bank-diagnostics.json>)
- 总控的前滚夹具第 28–33 行在主线状态对包含 `cp6_storage_core` 的 schema 授予序列 USAGE，第 44–45 行让非属主 BP 写者继承该角色，第 59 行才执行本卡迁移。历史实测只补 links/guards 后，该写者用同键确认得到 200。依据来自主线源码、前滚角色配置和隔离 PostgreSQL 记录。本卡迁移继续只负责新增正式绑定所需的授权。[前滚身份与授权](<D:/CP6-test-artifacts/WP11-03/coord-verify-20261201T032455Z/migration-check-r2.cs>) · [确认回执](<D:/CP6-test-artifacts/WP11-03/coord-verify-20261201T032455Z/migration-repeat/bp-bind.json>)

本轮从 15,467 秒接续。验证对象为 `Supplier_bank_forward_minimum_login_proof_successor_revocation_exports_originals_and_known_abort`。预期耗尽三次提交期 40001 后返回 503 TECHNICAL_RETRY，头、链接、命令、预览消费与 guard 均回到原值。同键首次语句中止后成功，首次成功只产生一份资料版本、链接、命令与 guard 增量，原键重放复用回执。

### 银行正式绑定组合实测

非属主 BP 写者预览与正式确认均为 200。连续三次提交期 40001 返回 503 TECHNICAL_RETRY，头、链接、命令、预览消费及 guard 均保留原值。同一预览和原键接着在语句期中止一次，第二次成功。重放返回同一回执，资料版本只增一，链接与命令各一条，guard 增一。普通改名对照提交期中止一次，保持 503 OPERATIONS_OUTCOME_UNKNOWN。来源版本表缺失及账套锁忙时，付款引用均返回 UNPROVEN。修正库日志记录了四次绑定注入中止、一次普通资料注入中止和零次权限拒绝。

| 运行 | 实测提交 / 树 | 通过 / 执行 / 跳过 | TRX SHA-256 |
|---|---|---:|---|
| [追加复验](<D:/CP6-test-artifacts/WP11-03/exec-20261201T051053Z-r1-bank/r4-bank/results.trx>) | `3d7f873c595c96c431a1307bda22ab5aeb432c52` / `c58d5e9a95576e35af8c58abe25c6af8fae54130` | 0 / 1 / 0 | `d182e921fc3c8e65b69eb1509fa4c8332d68e08efbc3e3b0205982e8d96e1b7e` |
| [夹具修正后复验](<D:/CP6-test-artifacts/WP11-03/exec-20261201T051053Z-r1-bank/r3-bank/results.trx>) | `31883b9172b237283187d712478df0eaacb34409` / `3596b27a1707f3e4b79402eb1e9e21d930ef0da9` | 1 / 1 / 0 | `364d66049ae98fb0c34520315afb3773d8d001c74f55c6d8cb047f6a3291b963` |

首次在普通 BP 改名的字段审计写入处被 PostgreSQL 拒绝。主线 `CP6Context.cs:2821` 把该记录与资料写入放在同一事务，总控前滚角色已经继承 public 审计表写权。修正在 `SupplierBankPostgreSqlTests.cs:59` 只为独立 BP 登录补 `public."Sys_FieldAuditLogs"` 的 INSERT，第 96 行验证它仍无 UPDATE、DELETE、TRUNCATE。两棵候选间只有此夹具差异。[字段审计失败位置与 PG 日志指纹](<D:/CP6-test-artifacts/WP11-03/exec-20261201T051053Z-r1-bank/field-audit-diagnostic.json>)。

本轮只选中一个测试方法，共执行两次。隔离端口依次为 55479、55478。累计到编写本回执为 16,706 秒，提交后精确用时见交接凭据。本轮校验范围为模拟 PostgreSQL，之前的 BP、页面、基线对照及 AC 承接仍按下方记录复用。[TRX 与 PostgreSQL 实测摘要](<D:/CP6-test-artifacts/WP11-03/exec-20261201T051053Z-r1-bank/verification.json>) · [清理及端口](<D:/CP6-test-artifacts/WP11-03/exec-20261201T051053Z-r1-bank/cleanup.json>) · [敏感信息扫描](<D:/CP6-test-artifacts/WP11-03/exec-20261201T051053Z-r1-bank/disclosure-scan.json>) · [变更范围](<D:/CP6-test-artifacts/WP11-03/exec-20261201T051053Z-r1-bank/candidate-scope.json>) · [最终提交、树与用时](<D:/CP6-test-artifacts/WP11-03/exec-20261201T051053Z-r1-bank/handoff.json>)。

## R1 返工不变量（2026-12-01 04:08:57 UTC）

从 `65c55c817` 接续 DEV-2。已核对总控 FAIL 回执、逐项剩余 AC、远端主线 `2e3066cd` 及在册席位，初始累计 11,842 秒。

1. BP 读取可选付款银行来源失败只令该字段返回 UNPROVEN 和空引用。旧付款及收款引用保持既有 HTTP 合同。权限、租户、事务冲突和未知写入结果各按原语义处理。
2. 核验资格须同时约束工作流动作、命令密封及执行。页面登记原键前复核可写性，资格撤销、迟到响应或拒绝响应丢失都不能把已知无权的操作登记为待提交。
3. 从既有 BP 正式写角色识别授权对象。链接和守卫按实际 INSERT、触发器更新、条件读取所用列逐项授权。银行和其他只读来源登录继续受原权限约束。
4. 正式采用或解除新付款银行绑定时，已知 40001 在整个 BP 事务边界重试，包含最后的提交。重试沿用原键、权限、版本、原件与审计，第三次已知中止返回 503 TECHNICAL_RETRY。其他 BP 入口及提交结果不明沿原协议。
5. 逐条将 24 项原 AC 和 120 组附录建议与正式未完成卡定义比对。能承接即登记卡号和理由，其余注明建议归属、范围与缺口。

## R1 返工交付

本轮从总控复核的 `65c55c817fd194d02f30b29afcb9c76393e8fb0f` 接续。首测提交为 `44df3dbb15028b846fc0d2dea1d0f9f6f99bfe4b`，树 `e8fb33290bec33abd7fea81dbaa05d1c3370b90d`。首个修正产品为 `d79ae44ac7f076e0d5dc01487384cac61896efbe`，树 `6b13c42e5ad339a3b369c04e923c4c9352dcb074`。最新候选为 `1f6d98a823ac8d8ce294dccbbb585f934ab647b7`，树 `8a5979e9a7037d5da22d065e9039c6ba05d4a447`，相对前一候选只在模拟 BP 角色建立时补给主线行版本序列的 USAGE。下方 2026-11-30 全量和对照记录属于首轮交付。本轮使用三棵候选源码快照和一棵主线对照快照，各含根 Directory.Build.props。主线仅叠加同一旧 BP 对照方法，每棵树分别编译。[首轮复核](<D:/CP6-test-artifacts/WP11-03/coord-verify-20261201T032455Z/COORD-VERIFY.md>) · [本轮验证索引](<D:/CP6-test-artifacts/WP11-03/exec-20261201T040857Z-r1/r1-verification.json>)

### 不变量与组合用例

| 出口 | 修复位置与用例断言 |
|---|---|
| BP 当前/资料页付款引用 | `CP6.Core/Services/Fin/BusinessPartnerFinanceReferenceReader.cs:57`、`:181`、`:288` 在原事务设保存点，单项来源缺失时回滚该项。已绑定银行单独校验账套来源繁忙及版本缺表（`:323`）。持久资料采用和写入仍经过原授权和最终来源核对。旧 BP 的付款、收款对照见下表。 |
| 核验、密封及原键 | `GlAccountWorkflowOwnerV1.cs:476` 的 Allowed 按核验动作独立访问当前专业资格。`GlAccountWorkflowOwnerV1.Commands.cs:346` 校验签发人、原件和终态。银行密封与执行分别见 `GlAccountWorkflowOwnerV1.SupplierBank.cs:58` 和第 169 行的 BankProof。`ProfessionalMasterView.vue:331` 在登记前刷新详情，`:347` 登记密封原键，`:353` 只清匹配的确定拒绝。实际资格管理员撤销/重授与 maker、checker 分开。Vue 同时覆盖初始缺权、表单打开后撤权、密封拒绝丢失、已提交响应丢失、另一原件占槽。 |
| 正式绑定与中止 | `BusinessPartnerWorkspaceV1.Commands.cs:34` 保留原 Owner 工作单元。第 75、90、103 行只对本人已保存且实际变更原生银行绑定的 PROFILE_APPLY 及已知 PostgreSQL 40001 进行整笔重试，重查同一原键、权限、预览和原资料版本。非绑定入口、无款项链接的资料修改及提交结果未知保留原分派。普通资料对照的断言为提交期 40001 只执行一次并得到原有 OPERATIONS_OUTCOME_UNKNOWN，实际执行结果见下表。 |
| 原子性、重放和来源 | `SupplierBankPostgreSqlTests.cs:114` 的同一模拟数据库查实际 BP 头、预览消费、命令、链接及 guard。绑定第三次中止应返回 503 TECHNICAL_RETRY，全部计数留在前值。重用同一预览和键后首次语句中止、下一次成功。原键重放只读既有回执、只增一版和一个 guard。该方法在同一权限配置上定义这些断言。后续另核已绑定的版本表失源和账套锁忙都只影响读字段。 |

### 前滚授权与实际语句

从主线最后的 `20261130060000_EngineeringDeviationPolicy` 前滚至本卡 `20261130103000_SupplierBeneficiaryBank`。迁移第 111–124 行收回 PUBLIC 对两表的授权，按已有 BP 资料能力找到非超级角色，包括继承和列级授权。识别条件为 heads.revision 可更新，profile_revisions 的八个正式写入列均可插入。修正版主机使用真实已登录会话和独立的非属主 BP 数据库登录。它与签发登录会话的主机共享临时签名配置，财务核验、银行维护及 BP 写者使用不同数据库权限。

| 对象 | 语句及所需权限 |
|---|---|
| `cp6_bp_finance_ref_v1` | USAGE 解析两张表及现有触发器引用。 |
| `links` | 精确原引用读取与新链接插入均用 tenant_id、partner_id、bp_revision、field、ledger_id、owner、source_id、version、digest、purpose。按列授 SELECT、INSERT。无 UPDATE、DELETE、TRUNCATE 或额外显式行锁。 |
| `guards` | 既有行触发器按 tenant_id、ledger_id 进行 INSERT … ON CONFLICT。INSERT、SELECT 涵盖这两键及 revision，仅 revision 可 UPDATE，既有唯一索引行锁维持递增。 |
| BP 与来源门 | BP 持有已部署的法人 Scope X、原键锁、伙伴表 SHARE ROW EXCLUSIVE 及 IAM 共享锁。主线 rowversion 触发器用 cp6_storage_core.rowversion_v1 的 USAGE，最新夹具在前滚前授予。会计、文件、资格来源沿既有读取门。新增绑定无权改写来源历史。注入器的 nextval 权限仅限模拟计数器。 |

### 旧 BP 引用对照

| 相同模拟输入 | 主线 `2e3066cd` | 候选 `44df3dbb1` |
|---|---|---|
| 从未绑定新银行的 BP，原 links 来源表离线，查付款 | 200 / UNPROVEN，空 Reference | 200 / UNPROVEN，空 Reference |
| 同一 BP 及账套查收款 | 200 / UNPROVEN | 200 / UNPROVEN |

对照使用同一测试文件，叠加摘要见[主线对照补件](<D:/CP6-test-artifacts/WP11-03/exec-20261201T040857Z-r1/baseline-probe.json>)。修正只新增已识别原生付款链接的账套来源忙处理，旧 BP 不经过该分支。绑定复验的覆盖与实际进度见本轮定向结果。

### 原 AC 承接

定向业务验收与 R3 原附录逐字段验收分别计数。原来仅建议补卡的 24 项 AC、120 组附录均比对了 383 个正式定义、396 个台账条目及原附录前驱。下表只计这 144 条。其余 38 项及 50 组仍归 WP11-04。

| 承接 | 原 AC | 附录 | 理由 |
|---|---:|---:|---|
| WP11-04，PLANNED | 4 | 55 | 旧读桥、真实采用与历史回执。TX07、BK07、CC07 指定的公开准备链，PR05 的遮罩前驱，以及税码替换后 TX07 原回执与 TX13 指定日期一并核对。 |
| WP14-08，PLANNED | 14 | 40 | 该专项以 WP11-03/04 为前置。以双方真实 Owner 验会话恢复、跨域撤权/迟到/接管和失源，含 BPR10、Q09、QR03、EX03 的逐步原信封。登记的是联验出口，各步仍须在原环境执行。 |
| 建议 Main FIN-MASTER 专业发布验收 | 1 | 22 | 原候选独立评分、设备中心专业发布预览、高位 BP 控制版本贯穿银行专业发布与 FM17 回执。WP11-39 的费率维护及 WP11-04 的消费回执各有独立合同。 |
| 建议 Main FIN-MASTER 字段披露与安全定位 | 3 | 3 | 隐藏目标编码冲突、嵌套 SourceRef 和错误主体/Scope/定位符的同形拒绝。 |
| 建议 Main ERP 与 FIN-MASTER 财务引用读桥联验 | 2 | 0 | FM27 批量完整性与控制版本表示，分别见 AC-SEC-10、AC-R2-06。既有 WP11-65 已 DONE，FM15 的 64+1 批与这里的 200 读桥输入有各自的原断言。 |

累计 62 项原 AC 与 170 组附录仍未完成。其中 WP11-04 承接 42 项 / 105 组，WP14-08 承接 14 项 / 40 组，保留补卡建议 6 项 / 25 组。逐行原文、去向、理由和前驱路径已登记。只调整了本报告的承接关系。[144 条改挂与保留清单](<D:/CP6-test-artifacts/WP11-03/exec-20261201T040857Z-r1/r1-ac-routing.json>) · [395 条完整状态](<D:/CP6-test-artifacts/WP11-03/exec-20261201T040857Z-r1/r1-ac-status.json>)


### 本轮定向、修正与复验记录

主线对照的临时测试文件首次编译缺少夹具命名空间，补齐后执行一次旧 BP 测试。首测的银行组合在独立 BP 主机登录时，既有身份触发器尝试锁住 cp6_scope_authorization_v1.fences，返回 42501。修正版改用同一真实登录会话跨副本认证，验证 BP 数据库写者时仅使用预览、确认及其必需事务权限。

首次银行复验在独立数据库身份下通过付款银行预览与普通资料预览。普通确认在主线伙伴表的行版本触发器内返回 42501，先于注入的提交中止。该次结果为 503 AUTHORITY_FENCE_UNAVAILABLE。最新提交在前滚前单独授予 cp6_storage_core.rowversion_v1 的 USAGE，Release 编译通过。迁移对 links/guards 的授权与上一棵源码树相同。

[两次失败的 SQL 权限及源树](<D:/CP6-test-artifacts/WP11-03/exec-20261201T040857Z-r1/r1-bank-diagnostics.json>)。卡内银行组合首测和一次复验已用完。最后一处夹具修正已提交及编译。当次交接时，绑定确认、两类 40001、来源降级和同键重放待复验。随后总控追加授权，实测数据见本报告首节。

BP 工作区浏览器首测在登录响应的 30 秒等待处超时，代理记录登录为 200。修正验证仅重跑该失败方法，使用同一页面产物、脚本和等待时限，独占浏览器及私有 PG。另有一条映射租约用例在 Login 阶段达到 HttpClient 原有的 15 秒时限。只重跑该方法并保留同一超时和断言。两项修正验证依次运行。身份前滚的断言多出既有权限 command-result.audit.read，方法、差异与主线原件逐一对应。[基线同败对照](<D:/CP6-test-artifacts/WP11-03/exec-20261201T040857Z-r1/bp-pre-existing.json>)。

| 源码 / 组 | 通过 / 执行 | TRX SHA-256 |
|---|---:|---|
| `2e3066cd0` [baseline-legacy](<D:/CP6-test-artifacts/WP11-03/exec-20261201T040857Z-r1/baseline-legacy/results.trx>) | 1 / 1 | `a42e7dba99c6e3e276443b6457aeb13714083416ac47220919cf37724fc0f31a` |
| `44df3dbb1` [final-legacy](<D:/CP6-test-artifacts/WP11-03/exec-20261201T040857Z-r1/final-legacy/results.trx>) | 1 / 1 | `f9ead3e31f039b9bf5d91e491d9f760cf95ee5df3b4b8a12ededc6b79dd247de` |
| `44df3dbb1` [final-bank](<D:/CP6-test-artifacts/WP11-03/exec-20261201T040857Z-r1/final-bank/results.trx>) | 0 / 1 | `4ad965218d65b20d1ef7a901c3ba81f91db3afdffda972cf7f642f4f74a11d67` |
| `d79ae44ac` [r3-bank](<D:/CP6-test-artifacts/WP11-03/exec-20261201T040857Z-r1/r3-bank/results.trx>) | 0 / 1 | `742215bb0070af476c4a2e6969c11c10d3cb7db9af47bd180c0b42c8b792d5ee` |
| `44df3dbb1` [final-bp](<D:/CP6-test-artifacts/WP11-03/exec-20261201T040857Z-r1/final-bp/results.trx>) | 43 / 44 | `b2f37abc21e1f5456f1dbdd2973f1da7a7351a9ac2b23aeb89b52eb323c62038` |
| `44df3dbb1` [final-bp-original](<D:/CP6-test-artifacts/WP11-03/exec-20261201T040857Z-r1/final-bp-original/results.trx>) | 1 / 1 | `0122e6e094d78dc86cba262858588b9d234e72545b69008f87c76df454e121c4` |
| `44df3dbb1` [final-bp-use](<D:/CP6-test-artifacts/WP11-03/exec-20261201T040857Z-r1/final-bp-use/results.trx>) | 18 / 18 | `ca748893eee34b4d2abef8e225b0024cde7a3d7108f64d73333e5ce1f5b0aa8b` |
| `44df3dbb1` [final-bp-mapping](<D:/CP6-test-artifacts/WP11-03/exec-20261201T040857Z-r1/final-bp-mapping/results.trx>) | 8 / 9 | `a6d3638c8b2b85869fd8ce8dd5b090390215f8a6567f32c2bb3fbd9e8da29b2d` |
| `44df3dbb1` [final-bp-browser](<D:/CP6-test-artifacts/WP11-03/exec-20261201T040857Z-r1/final-bp-browser/results.trx>) | 1 / 2 | `f61294277dd8525bdf896c50aada0b30690a2740cb40ae5540b8c95a27c28c6f` |
| `44df3dbb1` [final-bp-export-browser](<D:/CP6-test-artifacts/WP11-03/exec-20261201T040857Z-r1/final-bp-export-browser/results.trx>) | 1 / 1 | `c647f89db432b8d5c556e491cc5eb235e9cf9e825ae31cb67a93a4b28dfc80db` |
| `1f6d98a82` [r4-bp-browser](<D:/CP6-test-artifacts/WP11-03/exec-20261201T040857Z-r1/r4-bp-browser/results.trx>) | 1 / 1 | `816ba292627ae135408de7f68cc637430dcb8e9e794bb0e82d7e602e8e8958a7` |
| `1f6d98a82` [r4-bp-mapping](<D:/CP6-test-artifacts/WP11-03/exec-20261201T040857Z-r1/r4-bp-mapping/results.trx>) | 1 / 1 | `65ccbcb81849177430d6b764370b51e53bd2d4e2339fed68948e89cacfb5aeea` |

BP 首次定向选中 69 个不同方法，展开参数为 75 条。浏览器及映射复验只计受影响方法，不增加覆盖条数。Vue 三个受影响文件 33/33，类型构建及 Vite 发布构建各一次通过。[Vue 逐例结果](<D:/CP6-test-artifacts/WP11-03/exec-20261201T040857Z-r1/final-vue-targeted/vitest.json>) · [vue-tsc](<D:/CP6-test-artifacts/WP11-03/exec-20261201T040857Z-r1/final-type/run.json>) · [Vite](<D:/CP6-test-artifacts/WP11-03/exec-20261201T040857Z-r1/final-vite/run.json>)。

修正对页面和 BP 旧参考探针的输入没有影响。最新前端对应 44df3dbb1 产物（构建嵌入当时 SHA），其后整个 cp6.web 的 Git 源码相同。旧付款探针没有原生银行链接，修正的账套锁处理位于确认存在原生链接的分支。BP 其余方法没有创建本卡银行版本。同树功能、页面或主线底稿按上表复用。此前全量的 33 条同败已有总控对照，本轮未执行全量。

### 交接与工作区

本报告生成于 2026-12-01 05:08:48 UTC。上轮 11,842 秒，本轮至此 3,591 秒，累计 15,433 秒。M 卡目标 14,400 秒，本轮授权上限为累计 20,000 秒。最终提交、树及交接秒数由提交后凭据记录。原件使用本地 PostgreSQL 18 及模拟租户，私有快照、构建和数据库均已回收。DEV-2 继续登记 Main / WP11-03。远端任务分支仍在上轮交付 SHA，本轮只有本地提交。[清理及端口](<D:/CP6-test-artifacts/WP11-03/exec-20261201T040857Z-r1/cleanup.json>) · [敏感信息扫描](<D:/CP6-test-artifacts/WP11-03/exec-20261201T040857Z-r1/disclosure-scan.json>) · [逐文件范围](<D:/CP6-test-artifacts/WP11-03/exec-20261201T040857Z-r1/product-review.json>) · [完整差异统计](<D:/CP6-test-artifacts/WP11-03/exec-20261201T040857Z-r1/product-stat.txt>) · [席位](<D:/CP6-test-artifacts/WP11-03/exec-20261201T040857Z-r1/seat-status.json>) · [最终提交与工时](<D:/CP6-test-artifacts/WP11-03/exec-20261201T040857Z-r1/handoff.json>)。

独立检查 Main 前置 16 项、Platform 3 项均已 DONE。相对 origin/main 完整改动与 DEV-1 的 WP05-12 无交集。两侧工作流静态检查覆盖实际变更及依赖，未触发 Actions。

---

## 2026-11-30 首轮交付原记录

### 实现前不变量（2026-11-30 10:30 UTC）

基线 `2e3066cd0f0a44510480581a2af5f93644716dff`。DEV-2，Main，M 卡，FIN-MASTER-01。

| 范围 | 必须在组合用例中观察到的行为 |
|---|---|
| 身份与版本 | Root 永久固定账套、编码、供应商。每个版本固定实际受益人、国家、币种、付款用途、账户格式及其秘密。后继修改受益人保留旧版本、决定、用途和秘密。供应商银行的封闭请求拒绝 OWN_BANK、GlAccountId 等字段。 |
| 秘密 | 首次 REPLACE 生成独立随机秘密标识与加密原件。KEEP 仅沿当前草稿前驱继承。替换清除核验。公开摘要、列表、历史、原操作、错误、审计及导出不得包含账号明文或可枚举其值的摘要。 |
| 依据 | 核验者与制作者独立，证据绑定已保存秘密、主体、期间、币种及用途。准确 FILE 原件、撤销状态和 BP 实际受款链共同决定资格。复核人另须具备独立专业资格与揭示权限。 |
| 控制 | 沿 WP11-01 的提案、双步发布、原键、Scope 和对象头 CAS。暂停只要求当前账套、主体和控制权。恢复绑定最新完整时间线，逐段复核当前及未来依据。 |
| 披露 | 每次核租户、账套、主体、对象、动作、字段。揭示先核当前用途、准确版本和专门字段权，审计提交后再返回，响应 no-store。BP 映射只见准确付款用途的许可投影，无递归资格授予。 |
| 页面 | 每类展示绑定所需的全部读权。权限版本或主体切换销毁明文和旧请求结果。登记原键前检查写权，未知结果锁住后续写，加载时自动查询旧键，目录暂时失败退避重取。确定性拒绝仅清匹配旧键。 |
| 数据库 | 只锁本卡资料门或具体行，来源普通业务登录只读。逐对象补精确表权和函数执行权，收回 PUBLIC。从基线前滚复核旧原件。40001 在原事务边界整笔重试，耗尽返回 503 TECHNICAL_RETRY。 |
| 测试 | 模拟租户及本地 PG18，组合当前用途、明文、撤权、导出、列表、原键、后继历史及已知中止。实测和未完成按原 AC 逐条记账。 |

本次交付范围为供应商及实际受益人、币种国家和 LOCAL/IBAN/BIC 用途、银行秘密与独立核验批准、受控查询导出和 BP 引用。正向验收为后继历史、离线暂停和全时间线恢复。反向验收为本方账户隔离和各出口无权明文阻断。跨 Owner 的实际付款事务、消费意图和同事务 UseReceipt 接续 WP11-04。WP11-02 已交接 86 项原 AC 和 170 项附录待验，目标仍开放。

## 领取、范围与原件

总控以 Main 线派工，DEV-2 已绑定 CP6。开工核实 GitHub origin 的 main 为 `2e3066cd0f0a44510480581a2af5f93644716dff`，远端无同名任务分支和同卡 PR。10:30:03 UTC 从该提交登记 `CP6:WP11-03`，Owner 为 `CP6-EXEC`。互斥资源为 Main 财务基础资料 Owner、GlAccountService、GlAccountView 和 GlAccountController。实际产品修改沿 WP11-01 共用 Owner 和 WP11-02 专业主数据页接入。原台账和原卡由总控维护。

直接前置 WP02-10、WP02-13、WP02-14、WP02-15、WP04-02、WP11-01 及其递归前置和拆分余卡共 19 项。分别核对 Main、Platform 登记采纳提交，在各自 origin/main 上的祖先检查均成功。WP11-02 已合并至主线，其原键回读、暂时失败的退避及确定性拒绝处理在本页复用。[逐项前置证据](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/prerequisites.json>)

R3 原件共 74,205 行，SHA-256 为 `fe3093133f8fa6ca73a051c558dfd3b6141235c5235bbf28f9f5dd132a9310a8`。按物理行核读 156 项 AC，逐对象解析附录 C 的 239 组完整输入和预期。固定范围原件将预定工作簿 FIN-MASTER-01_機能詳細設計書.xlsx 标为 PLANNED_NOT_CREATED。另核对验收原件、目录、固定范围、回执及补读包。已覆盖与未完成沿上卡逐行核对，单列必需修订为 0。[原件散列与逐项定位](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/original-reread.json>)

## 对外入口与决定点

财务 HTTP 前缀为 `api/fin/bank/owner-v1`。账套上下文由当前用户签发，所有业务读取在事务内重新核对租户、当前用户、有效账套成员及权限。对 BP 选择与持有对象的读取同时检查法人、据点授权和 ERP 对象范围。下表的写操作均在 PostgreSQL 事务提交后返回。

| 入口 | 权限、披露与并发处理 |
|---|---|
| GET options、roots、partners | 财务 bank-view、通常内容字段与 BP profile-query。options 只签发可用账套。列表与选项按对象范围裁剪，账号固定遮罩。 |
| GET roots/{root}/workflow、revisions、history | 当前详情读取准确提案、版本及时间线。历史另核 bank-history，按提案号与修订截断。证据随 BankVerification 字段权裁剪。 |
| POST commands、commands/seal、commands/sealed | 制作、核验、撤销核验、送审、回退、批准、发布、暂停、恢复、退休均走原命令与对应 bank 动作。制作核编辑权，替换另核 bank-secret-write、BankSecret。核验核独立人员、专业资格、bank-reveal、证据字段与 FILE 原件。旧键核同一操作者、内容及原版本对象权。页面提交前保存按租户、账套与操作者密封的正文。 |
| GET commands/{operation} | bank-view、bank-history、当前内容字段、原操作者及原版本的 BP 对象范围。核验回执另核核验披露权。回执与普通审计不含账户原文。 |
| POST roots/{root}/publish-preview | bank-release、专业资格及独立批准，复核准确版本、开始及截止日期、对象头、范围修订、实际受款链、格式和核验原件。确认发布时重算并比对预览。BP 与核验控制版本以十进制字符串贯穿预览、发布和原键回读。 |
| POST selection、reveal | 复核业务日的准确已发布版本、供应商与实际受益人、币种、用途、有效核验。selection 只提供时点观察及付款银行引用。reveal 另核 bank-reveal 与 BankSecret 字段读权，必需披露审计与读取同事务，响应 no-store。 |
| POST queries、queries/{id}/resume。GET queries/{id}、roots/{root}/query | 查询开始以操作者原键和输入去重，每个操作者、账套和根独立递增代数。接管、来源读取、安装分事务记录。安装复核代数、持有者、轮次和账套修订。已完成原件可按原身份重读。查询向页面报告观察时点，当前资格须另验。 |
| POST exports、exports/pages | 清单与每页均核 bank-export、bank-view、字段和 BP 对象范围。随机保护票绑定操作者、账套、清单及有效期，范围或行集变更拒旧页。输出 UTF-8 BOM、CRLF、固定遮罩，单元格对引号和公式起始符转义。 |
| 原 BP 财务引用、正式资料确认和用途参与者 | 仅在准确 PAYMENT_BANK 原件属于本卡时进入银行参与者。在原 BP 事务内核原操作者、财务引用读字段、银行与关联方范围、做出选择的已发布版本。正式 BP 确认时绑定身份版本。当前采用复核有效性至提交。 |
| 原专业资格管理入口 | 增加 supplier-bank-review、supplier-bank-release 两个资格目的，沿用已有管理授权、有效期及整笔重试。其他专业目的保留原调用路径。 |

## 存储、测试环境与部署状态

新迁移 `20261130103000_SupplierBeneficiaryBank` 在原财务发布 schema 加入银行类型。秘密和原命令使用独立保护用途，保存不可变密文。核验、撤销、披露和查询原件均追加。银行业务角色只读格式、BP 及 FILE 来源，逐对象授予自身原件所需 SELECT、INSERT 和具体函数 EXECUTE。FILE 精确行锁与 FILE 现有 head 更新及处置外键互斥。正式 BP 绑定由具有 BP 写权的原事务执行。国家格式、专业资格和账套政策由受信来源提供。

测试使用 PostgreSQL 18 回环隔离实例、SDK 10.0.404 Release 与显式 SIMULATED 租户、银行账号和 FILE 检查器。HTTP 经实际 Main 主机、权限、事务和迁移，页面组件使用模拟 API。实际环境发布及迁移留待单独批准。

## 本卡正反验收与不变量实证

下表中的“银行组合”指 `Supplier_bank_forward_minimum_login_proof_successor_revocation_exports_originals_and_known_abort`。一次用例跨迁移、原始 HTTP、独立身份、准确版本及数据库提交边界，使用动态模拟账号，断言与回执均不记录账号。

| 原卡验收或不变量 | 用例与实际判据 |
|---|---|
| 正例一，受款人后继保留历史 | 银行组合通过 BP 正式预览和确认建立原付款银行绑定，切换三段真实受款链，独立核验后发布后继。比对原版保护字节、历史提案、用途版本及正式 BP 原引用。原引用维持准确旧版本、停用状态。当前有权揭示只读到后继。 |
| 正例二，离线暂停及恢复 | 银行组合在专业来源不可用时暂停。既有查询仅作时点观察，拒绝新揭示。当前与未来段有一段的 BP 受款依据失效时拒批恢复。业务日切换后对当时及以后所有段复核，批准、恢复，再揭示后继。 |
| 反例一，本方银行与供应商银行隔离 | 从前一迁移创建本方 BankAccount 和 FILE 原件后前滚。比对原 GlAccountId 及 FILE 字节。本方主键在供应商详情返回 NOT_THIS_KIND，供应商请求携带 GlAccountId、外来身份及批准字段返回 UNKNOWN_FIELD。 |
| 反例二，无权明文阻断 | 银行组合撤销 BankSecret 后拒绝揭示，同时读列表、导出页和原键均不含明文。必需披露审计写失败返回 503，成功及失败均 no-store。恢复授权后才可揭示准确当前版本。撤销 BP 据点权后重试详情相关读取、旧原键、查询与导出，检查对象不可见与快照过期。 |
| 权限、核验及格式 | 最小登录无 BP/FILE 来源表写权。制作者自验、错误文件摘要、无来源规则、错误 IBAN 校验位、BIC 路由国家不符及盲审分别被拒绝。合法格式仍需独立人员、准确原件及实际受款链。替换同遮罩账号清除旧核验，旧原件不迁移到新账号。 |
| CAS、事务与原键 | 强制 COMMIT 报 40001 一次后成功，仅存一个秘密。连续三次报 40001 返回 503 TECHNICAL_RETRY，无部分写入。解除故障后相同原键成功。篡改浏览器密封命令和他人读取原键均被拒绝。 |
| 受控导出、查询与准确来源 | 比对 UTF-8 BOM、CRLF、公式转义和遮罩。撤导出权限或行集变化后重复页无 CSV。新查询代数淘汰迟到安装，当前头保持 UNKNOWN，后续独立观察持久化后可重读且不授权付款。实际 BP scopeRevision 为字符串 `9007199254740993`，核验撤销修订为 `6`，确认发布与原键读取保持一致。 |
| 页面恢复与撤权 | SupplierBankView.spec.ts 通过真实 Vue 组件结合模拟 API 验证密封键落盘、账套请求失败后退避恢复、旧请求明文迟到丢弃、缺 BP 读权时无读写请求及持久待核查询接续。GlAccountView.spec.ts 与 ProfessionalMasterView.spec.ts 覆盖复用的页面恢复合同。 |
| 编辑页核验字段受限 | 编辑页区分隐藏与待核验。银行组合在字段隐藏时按 KEEP 保存草稿，重新授权后比对原核验身份。 |

银行角色不向来源表写入。组合中的账套配置、撤权和故障注入由测试管理员执行。正式 BP 配置与绑定由 BP 写者执行。银行所有者通过来源只读的业务登录走实际 HTTP。FILE 的内容及检查使用本地模拟服务，银行依据核对实际数据库中的准确文件版本、摘要及当前状态。

## 源码与范围复核

最终全量候选 `653f2194088344e18266498d190b4cf0348da246`，树 `594ecb9bb3448b25d547e61ecca3fefc9f489b95`。修正后产品候选 `e6771f40219d06b6b7c445bf44e0bb43b25afb4c`，树 `b8c9e34a7d825af8f989d9887519bc80c34d947e`。逐个 Git blob 验证临时源码快照，包含根 Directory.Build.props。按各自源码树和相同锁文件登记复用，产品通过的组保留原始 TRX。相对全量候选只更改银行编辑器、该页组件用例和银行组合用例。[全量候选与差异](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/candidate.json>) · [修正提交与差异](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/corrected.json>) · [修正后源码快照](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/r3-source.json>)

与 DEV-1 的 WP05-12 变更路径交集为零。共用发布入口沿原类型分派，只为供应商银行增加分支。BP 正式确认的新增动作由 PAYMENT_BANK 条件保护。对外读资格仍由原调用者及原主体决定。共用资格枚举增加两项银行目的，既有专业目的使用原行为。已运行相关 BP、财务、制造资格、付款、供应商、隐私及 FILE 调用组。没有更改 FILE 提供者、其他仓库、原卡或台账。工作流静态检查核对两侧共 26 条定义，均无本卡改动。[交付前两线范围复核](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/scope-handoff.json>) · [完整变更路径](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/scope-paths.json>) · [按文件和用例列出的选择范围](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/scope.json>) · [工作流事件及依赖](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/workflows-product.json>)

## 全量、一次修正与复验

开发中只运行银行组合、财务页面和定向类型检查。最终候选从同一提交快照依次执行前端定向、全量 Vitest、vue-tsc、Vite，再执行 .NET Release 锁定还原、构建与受影响回归。同一源码树的还原和测试共用相同的 artifacts-path。对照和复验按各自源码树另行登记。[全部受影响方法](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/scope.json>) · [各轮源码树与原件索引](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/validation-index.json>)

- 前端定向先通过 26/26。全量 Vitest 运行 408 个文件、3747 项用例，通过 3744 项，3 条断言失败。main.spec.ts 的两条权限预加载断言、SpaceHomeView.spec.ts 的一条语言包断言，以及 StockQcOwner.spec.ts 缺少 createI18n 所致的加载失败，均在 `2e3066cd` 上按文件各对照一次，失败身份与信息相同，记为 PRE_EXISTING。加载失败另计，没有将它计为已运行用例。候选 vue-tsc 和 Vite 均成功。[前后端失败逐项对照](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/baseline-comparison.json>)
- 后端 13 个业务分组包含 306 个不同方法，Theory 展开后按同一测试身份去重为 447 项。汇合全量及一次修正复验，共 414 项通过、33 项基线同败、0 项跳过。冷恢复需独立模拟来源库，另用封存的 W649-01 夹具和 W670-01 的 cold 场景在派工端口运行，候选与基线均实际执行。[去重后的逐项后端覆盖](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/coverage.json>) · [模拟来源与关停凭据](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/final-cold-source.json>)
- 33 项后端 PRE_EXISTING 包括 BP 历史迁移权限原件 1 项（基线迁移已增加 command-result.audit.read）、AP 前滚历史用例 1 项（42703，缺 AuditAtUtc）、隐私及权限 30 项（23 项身份投影无法表示，7 项事务已结束），以及隐私处置冷恢复 1 项（HTTP 预期 200，实际 422）。同一测试身份、错误签名和测试栈均在基线对照。[后端同败清单](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/proven-preexisting.json>)
- 全量银行测试在撤销 BP 据点权的夹具 SQL 使用了不存在的 can_write。修正为现有 can_manage。同时，编辑器将隐藏核验显示为受限，新增 Vue 提交断言与 HTTP 改名、保留核验身份的组合断言。修正后 27/27 项前端定向通过，完整类型检查、Vite、.NET Release 构建及银行组合均通过。后端产品代码及数据库迁移与全量候选逐字一致。[修正相对候选的三个文件](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/corrected.json>)
- 首轮 BP 组有 41 项在夹具初始化时被另一个已使用的实例目录挡住，1 项缺 Unicode 一致性数据。复验将创建独立实例的用例分开，余下 42 项使用新实例及官方 NormalizationTest-15.0.0 原件（SHA-256 `fb9ac8cc154a80cad6caac9897af55a4e75176af6f4e2bb6edc2bf8b1d57f326`），其中 41 项通过，1 项执行到历史迁移权限集合断言后失败。该断言首次进入业务逻辑后，在原基线单独对照一次，实际权限集合多出相同的 command-result.audit.read，调用位置和失败断言一致。先前通过的 3 项保留原结果。[BP 历史迁移准确基线对照](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/bp-forward-comparison.json>)
- 首轮混合夹具另有 4 项隐私恢复和 1 项实际浏览器失败。它们在独立基线均通过，修正树使用同样的独立夹具和选择器复验也全部通过，故单列为初轮差异。原混合组在恢复测试前执行了实际 HTTP 或浏览器来源登记，共用数据库。恢复辅助函数会收集此前各租户的墓碑，首轮报告 C02_SOURCE_NOT_APPROVED 或 HTTP 500。保留首轮失败原件及执行顺序。[基线未复现的五项](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/comparison-attention.json>) · [一次复验逐方法范围](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/r3-selectors.json>)

Release 构建 0 错误。全量和修正树各 259 个编译警告，基线 258 个。本卡新增的 EF1003 在银行测试夹具向动态业务登录授予模拟序列使用权的语句，角色名由 Npgsql QuoteIdentifier 处理，产品入口未新增编译警告。

所有同败项保留失败状态。已通过组和首次失败组的原件均可追溯到各自的提交与树，基线对照只选择本轮失败的方法或文件。

## 原目标接续

156 项原 AC 中，基线已验 70 项，本卡实测 24 项，余 62 项。239 组附录中，基线已验 69 组，本卡单列实测 0 组，余 170 组。同一控制的组合用例在验收表给出。附录要求准确服务信封、工单身份、源原件或特定并发序列时，须逐项具备证据才能转为已验。FIN-MASTER-01 继续开放。[逐项机读状态与原文行号](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/ac-status.json>)

## 工作区与用时

从席位登记至汇编本回执为 11788 秒。C 盘本轮源树、编译输出、前端产物、模拟数据和实例已回收。回环端口 55471–55479 无监听，本轮相关进程为零。原始证据保存在 D 盘。DEV-2 继续登记 CP6:WP11-03，分支 `codex/wp11-03` 留给总控复核，仅本地提交。未推送、建 PR、合并、触发 Actions、部署或 finish。交付提交的 SHA、树、最终计时及 `git status --porcelain` 原始输出由同目录的交接凭据记录。[回收核对](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/cleanup.json>) · [39 份原件散列及各实例停机核对](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/evidence-verification.json>) · [提交后交接凭据](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/handoff.json>)

## 交付差异

`git diff --stat origin/main...HEAD` 包括本回执。完整路径见逐项源文件清单。

```text
.../Erp/BusinessPartnerWorkspaceV1.Commands.cs     |   4 +
 .../Fin/BusinessPartnerFinanceReferenceReader.cs   | 123 ++++-
 CP6.Core/Services/Fin/FinanceMasterContentV1.cs    |  20 +-
 .../Services/Fin/GlAccountWorkflowContractsV1.cs   |  14 +-
 .../Fin/GlAccountWorkflowOwnerV1.BankDisclosure.cs | 203 ++++++++
 .../Fin/GlAccountWorkflowOwnerV1.BankQueries.cs    | 141 +++++
 .../Fin/GlAccountWorkflowOwnerV1.BankSources.cs    | 131 +++++
 .../Fin/GlAccountWorkflowOwnerV1.Commands.cs       |  46 +-
 .../Fin/GlAccountWorkflowOwnerV1.Professional.cs   |   1 +
 .../Fin/GlAccountWorkflowOwnerV1.SupplierBank.cs   | 247 +++++++++
 CP6.Core/Services/Fin/GlAccountWorkflowOwnerV1.cs  |  73 ++-
 CP6.Core/Services/Fin/GlAccountWorkflowStoreV1.cs  |   3 +-
 .../Fin/ManufacturingQualificationOwnerV1.cs       |   4 +-
 CP6.Core/Services/Fin/SupplierBankContractsV1.cs   |  40 ++
 .../Core/20261130103000_SupplierBeneficiaryBank.cs | 130 +++++
 CP6.Tests/Erp/SupplierBankPostgreSqlTests.cs       | 490 +++++++++++++++++
 .../Controllers/Fin/SupplierBankControllerV1.cs    | 132 +++++
 cp6.web/src/api/fin/professionalMaster.ts          |  36 +-
 cp6.web/src/router/index.ts                        |   4 +-
 cp6.web/src/views/fin/GlAccountView.vue            |   1 +
 .../src/views/fin/ProfessionalMasterContent.vue    |   6 +
 cp6.web/src/views/fin/ProfessionalMasterView.vue   |  94 +++-
 cp6.web/src/views/fin/SupplierBankDisclosure.vue   |  82 +++
 cp6.web/src/views/fin/SupplierBankDraftEditor.vue  |  76 +++
 cp6.web/src/views/fin/SupplierBankView.spec.ts     | 110 ++++
 docs/development/evidence/WP11-03/DELIVERY.md      | 578 +++++++++++++++++++++
 26 files changed, 2722 insertions(+), 67 deletions(-)
```

## 候选验证与对照原件

每组原件均保存执行参数、精简环境、源码提交和树、开始与结束时间。下表的 SHA-256 为该次 TRX、Vitest JSON 或命令日志。

| 组 | 秒 | 通过 / 失败 / 跳过 | 原件 | SHA-256 |
|---|---:|---|---|---|
| baseline-ap | 63 | 0 / 1 / 0 | [results.trx](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/baseline-ap/results.trx>) | `53379ee02b31b81f5df6dec18c3124657059c0c97b7256e7a606c4ee382d1c2e` |
| baseline-bp-forward | 75 | 0 / 1 / 0 | [results.trx](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/baseline-bp-forward/results.trx>) | `185a6df72687294737287cf8976d0bc7a9ffa7cc662dbebfb0d7456a426f7bc1` |
| baseline-build | 280 | 退出码 0 | [output.log](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/baseline-build/output.log>) | `2524c36ce3ba400d4b792160b0ad28339b707228de5e21f324075745197d9e2e` |
| baseline-privacy | 104 | 1 / 30 / 0 | [results.trx](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/baseline-privacy/results.trx>) | `588096f2ec10352b14966325b94c9615aff79e06bc438d81ac7dd924d14fe152` |
| baseline-privacy-cold | 77 | 0 / 1 / 0 | [results.trx](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/baseline-privacy-cold/results.trx>) | `900e8056c666c4b28435a4aae0cf114205a0d884e7095fb5f775413800ab5832` |
| baseline-privacy-restore | 146 | 4 / 0 / 0 | [results.trx](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/baseline-privacy-restore/results.trx>) | `819af862a3b82d426a66c06951b7f0f62a3d9c05de0e7d2ed874f50890163d5b` |
| baseline-restore | 10 | 退出码 0 | [output.log](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/baseline-restore/output.log>) | `d08272b8d1e023391bdebb58a2dae6b80635631267b7221685a8e87b2235f4cc` |
| baseline-ui-browser | 162 | 1 / 0 / 0 | [results.trx](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/baseline-ui-browser/results.trx>) | `c0e00cb21264b6bd014c780ee749e8387ebf7b3f09553794557b1c01ca0f0fa2` |
| baseline-vite | 17 | 退出码 0 | [output.log](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/baseline-vite/output.log>) | `0642da597f754ee68b742eaca01f4799bf223964ebe7f0a0d6032f8c6cd85f11` |
| baseline-web | 27 | 8 / 3 / 0 | [vitest.json](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/baseline-web/vitest.json>) | `a3a10a1802144fbd9f753e417d1d8708afdebdd5e16ec8aa45067537496e2b7b` |
| final-ap | 676 | 66 / 1 / 0 | [results.trx](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/final-ap/results.trx>) | `edec573f3132aa341cd9770518d9cad3634e18e7719fc7c3109afbb7b2e7e904` |
| final-bank | 171 | 0 / 1 / 0 | [results.trx](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/final-bank/results.trx>) | `dd3b95fdf9f907bd9e5ab60a20163eb06258e3106d53ecd18bdec6dc3ad77348` |
| final-bp | 47 | 3 / 41 / 1 | [results.trx](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/final-bp/results.trx>) | `b14d3017959949f2b9685a0df5304123e9dab90085f8f804307c00dac71c42e0` |
| final-bp-export-browser | 219 | 1 / 0 / 0 | [results.trx](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/final-bp-export-browser/results.trx>) | `83d72bc4020c3d8d1bcd6d9d6a9c549f31c04955929bf4c1ce2d79e5b715f626` |
| final-bp-mapping | 412 | 9 / 0 / 0 | [results.trx](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/final-bp-mapping/results.trx>) | `b1ea9162f70a98a0f216d2ab1ba53c2a7cacecd1a96c410cf89017561391f52d` |
| final-bp-use | 202 | 18 / 0 / 0 | [results.trx](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/final-bp-use/results.trx>) | `cdf62f3a714f48fa2351975701d58f33d027cdb0eebbc920be03c861e4d0e9e6` |
| final-build | 267 | 退出码 0 | [output.log](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/final-build/output.log>) | `a86a39f8278b3a67507be79c24eb69951156961fc9042fd1b414a78e68d005bf` |
| final-file | 326 | 44 / 0 / 0 | [results.trx](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/final-file/results.trx>) | `5020db006183cd0b60a4ee039f86756051f8d4896d729277ec3ddd8fe389f2ef` |
| final-master | 1230 | 55 / 0 / 0 | [results.trx](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/final-master/results.trx>) | `87e178f94216b5d31458785897e6618c77add490e90b8be8c03af10d9ce33c39` |
| final-privacy | 268 | 46 / 30 / 1 | [results.trx](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/final-privacy/results.trx>) | `02fc9eb600ec98383d7ed17b744c896238135c167376e954a3b182657fc71a24` |
| final-privacy-cold | 80 | 0 / 1 / 0 | [results.trx](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/final-privacy-cold/results.trx>) | `44686e9b08acc76358a1aedccae4d674ef95ecbc6f973638e857478d242a4479` |
| final-privacy-export | 182 | 23 / 0 / 0 | [results.trx](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/final-privacy-export/results.trx>) | `fd0d20bc818ed0de6db683411447de0787b17a146135251415305ee316698a3f` |
| final-privacy-restore | 374 | 7 / 4 / 0 | [results.trx](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/final-privacy-restore/results.trx>) | `bbea5a3ee65f6d092190c6f16a679d59e730fd4c550d11fcba4acd41dd4da027` |
| final-qualified | 1379 | 88 / 0 / 0 | [results.trx](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/final-qualified/results.trx>) | `0b708bce3c70973a44bc25a8e966c8a91e81efe597f637af13fc0d9037252c65` |
| final-restore | 8 | 退出码 0 | [output.log](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/final-restore/output.log>) | `f07e539707913f1617a4c465ad3914f7962026fe712846cba57730adce496b07` |
| final-types | 130 | 退出码 0 | [output.log](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/final-types/output.log>) | `e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855` |
| final-ui-browser | 509 | 7 / 1 / 0 | [results.trx](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/final-ui-browser/results.trx>) | `39fd3c715662c601fec7d1aec5eb28259ad68e50a57529a05423614394780033` |
| final-vite | 22 | 退出码 0 | [output.log](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/final-vite/output.log>) | `7983b633ba5111a25f21afb6d8bec5b40f65db80e88c13bc5f91e4eaf1b7b566` |
| final-vitest | 550 | 3744 / 3 / 0 | [vitest.json](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/final-vitest/vitest.json>) | `c0e7f0750b2340e63743771599565336b860d6cda250329fb2deb1aa30c1b7bd` |
| final-vue-targeted | 39 | 26 / 0 / 0 | [vitest.json](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/final-vue-targeted/vitest.json>) | `4691a564e1af57f26253e0bbe81fbf9bd114904cddd0cdc800458f188d66adab` |
| r3-bank | 211 | 1 / 0 / 0 | [results.trx](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/r3-bank/results.trx>) | `a1a60a1416742ee1b0fcee2cd52ba8ac228854750a16ff8feb67dfe594b28732` |
| r3-bp | 763 | 41 / 1 / 0 | [results.trx](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/r3-bp/results.trx>) | `d268a199dda5edad3246525f42087b6612eae4946f228859c80a87e6608f122c` |
| r3-build | 269 | 退出码 0 | [output.log](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/r3-build/output.log>) | `ab073275eaa73121554fc842fe7624ce9f8a14c2d23a4e9b849a9c7d58ea878c` |
| r3-privacy-restore | 144 | 4 / 0 / 0 | [results.trx](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/r3-privacy-restore/results.trx>) | `f01985cdc0e950015cb6706d5523848359a58617cf58fc1591be605168b4cfc2` |
| r3-restore | 3 | 退出码 0 | [output.log](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/r3-restore/output.log>) | `79e162590086f338d16862401696e55b16b63bebf6c40c875fe7a5887f2ccc76` |
| r3-types | 128 | 退出码 0 | [output.log](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/r3-types/output.log>) | `e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855` |
| r3-ui-browser | 159 | 1 / 0 / 0 | [results.trx](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/r3-ui-browser/results.trx>) | `34b2837b8d84ba0e727f02a8895067a3bfd63d5bb7f6beea38e3791b97ca11d6` |
| r3-vite | 16 | 退出码 0 | [output.log](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/r3-vite/output.log>) | `f239d0939aecf6470a9f2a15849a1784956bf175914120f122a334dfbd5bc1c5` |
| r3-vue-targeted | 34 | 27 / 0 / 0 | [vitest.json](<D:/CP6-test-artifacts/WP11-03/exec-20261130T103003Z/r3-vue-targeted/vitest.json>) | `cad8b99af2119c5d2ec4b2322faf6951706e09cbb1849c0c752bb155bb3f4293` |

## 原验收逐项状态

| 原编号 | 原场景及预期 | 状态 | 证据或缺口 | 未完成接续 |
|---|---|---|---|---|
| AC-GL-01 | 空白页面首次打开新增。独立Options/父选项取得合法Scope与scheme，不能依赖付款页先打开 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-GL-02 | 创建标准科目草稿。全部14旧字段有保留/衍生/专用动作映射，Root先SUSPENDED | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-GL-03 | 同Scope同Code第二个不同内容创建。CODE_CONFLICT，原Root不变 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-GL-04 | 跨法人/账套同Code但无当前Scope证明。LEDGER_CONTEXT_UNPROVEN，不落错误法人。合法各Scope唯一域独立 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-GL-05 | 父为自身或构成环。PARENT_CYCLE且零图写 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-GL-06 | 有效区间中途父从GROUP变POSTABLE。整区间扫描拒CHILD_INTERVAL_CONFLICT，非只验fromDate | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-GL-07 | 父链超过32层。DEPENDENCY_LIMIT，不能截断尾部当合法 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-GL-08 | 同scheme/role已有有效其他Root。完整域预览不可应用ROLE_INTERVAL_CONFLICT | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-GL-09 | 自动Role查0项或多项。分别NOT_CONFIGURED/UNPROVEN，无首资产兜底 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-GL-10 | 非POSTABLE新采用。拒绝，不能直接记GROUP | 未完成 | 须接入真实总账消费与原回执。 | WP11-04 |
| AC-GL-11 | 控制科目手工采用。拒绝。自动采用还须注册subledger匹配 | 未完成 | 须接入真实总账消费与原回执。 | WP11-04 |
| AC-GL-12 | RequirePartner=true但只有非空字符串。缺真实BP资格拒绝，不造UseReceipt | 未完成 | WP11-01 已证单凭非空伙伴串拒绝。本卡提供原件精确查验和持锁门。正式科目消费的 BP UseReceipt 和业务效果归 WP11-04。 | WP11-04 |
| AC-GL-13 | SINGLE币种不同或BASE_ONLY不合本位币。CURRENCY_MISMATCH，不能将null补JPY | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-GL-14 | 专业批准contra-account组合。只按精确批准组合，不硬编码Type天然方向 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-GL-15 | 模板含缺父/重复code/无权字段。全批零草稿，不创建一半 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-GL-16 | 模板preview成功后Scope变。FM20拒STALE，不直接导入active | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-GL-17 | 停用后新GL普通采用。DENIED。原GL07Receipt不变 | 未完成 | 须接入真实总账消费与原回执。 | WP11-04 |
| AC-GL-18 | 历史红冲引用停用科目。只回准确HISTORY_ONLY，FIN-GL独立更正守卫 | 未完成 | 须接入真实总账消费与原回执。 | WP11-04 |
| AC-TX-01 | 新建税码表单。不默认Rate/Direction/Recoverable/法域，显式专业选择 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-TX-02 | 比例0.100000。存六位字符串，显示10%，不存百分整数10 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-TX-03 | 负率/科学计数/超decimal(9,6)。INVALID_INPUT，不静默截断四舍五入 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-TX-04 | 税码Direction=0或缺失。封闭枚举拒绝，不按采购页面猜INPUT | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-TX-05 | OUTPUT可抵扣true。组合拒绝，输入税设置不移作销项 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-TX-06 | 政策不含率或适用组合。不得批准/发布。技术精度域不等职业许可 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-TX-07 | 明确有证0率。可选合法零税版本，区别未配置/未知 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-TX-08 | TaxId不存在。拒MASTER_NOT_CONFIGURED_NO_ZERO_FALLBACK | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-TX-09 | 新AP用途与方向/法域不匹配。拒准确字段，不自动换税码 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-TX-10 | 更改Rate后有限区间发布。完整时间线左旧/中新/右旧三段 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-TX-11 | 查询替换结束后的日期。回原v1而非MAX(sequence) | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-TX-12 | 新版本发布后旧AP/PO原金额。原Owner结果/原税率Ref保持，不由FM重算 | 未完成 | 已验 AP 税冻结、同键重读与旧采购缺版本拒绝。须对账已存在采购单的准确原税依据与金额。 | WP11-04 |
| AC-TX-13 | 政策撤销或读取离线。当前DENY/UNKNOWN，不能把缺项归零 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-TX-14 | includeInactive=false列表后用停用Id直调。仍最终拒绝，UI过滤不代守卫 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-BK-01 | 把旧BankAccount当供应商受益资料。明确NOT_THIS_KIND，保自身GlAccountId语义 | 本卡实测 | 原本方账户前滚后保留 GlAccountId，经银行详情明确返回 NOT_THIS_KIND。 | — |
| AC-BK-02 | 供应商银行请求含GlAccountId。封闭DTO拒UNKNOWN_FIELD，不生成资金映射 | 本卡实测 | 真实 HTTP 封闭请求拒绝 GlAccountId、租户、创建者、外来 Id 及批准字段。 | — |
| AC-BK-03 | Root供应商与实际Payee不同。完整Supplier→AP→Schedule→Payee链精确成立 | 本卡实测 | 真实 BP 付款链切换前拒绝错误终点，切换后新受益人可核验发布。根供应商变更被拒。 | — |
| AC-BK-04 | 只有SupplierId但真实链终点不同。BP_PAYEE_CHAIN_MISMATCH | 本卡实测 | 真实 BP 付款链切换前拒绝错误终点，切换后新受益人可核验发布。根供应商变更被拒。 | — |
| AC-BK-05 | 新Secret首次保存。只生成未核验草稿，验证列表空 | 本卡实测 | 首次保存核验列表为空，KEEP 附独立 FILE 原件后发布。更换同遮罩的秘密时原核验失效，旧密文逐字保留。 | — |
| AC-BK-06 | 原Owner核验已保存Secret承诺。KEEP附准确证据新v2，然后送审，不含未来Ref循环 | 本卡实测 | 首次保存核验列表为空，KEEP 附独立 FILE 原件后发布。更换同遮罩的秘密时原核验失效，旧密文逐字保留。 | — |
| AC-BK-07 | REPLACE新银行号还带旧verificationRef。清空核验并阻发布，旧核验不能挪用 | 本卡实测 | 首次保存核验列表为空，KEEP 附独立 FILE 原件后发布。更换同遮罩的秘密时原核验失效，旧密文逐字保留。 | — |
| AC-BK-08 | 同masked值但SecretRef不同。按真实秘密承诺/版本比较，不认同账户 | 本卡实测 | 首次保存核验列表为空，KEEP 附独立 FILE 原件后发布。更换同遮罩的秘密时原核验失效，旧密文逐字保留。 | — |
| AC-BK-09 | 审批人无secret.reveal。不能盲审BANK_REVIEW_DISCLOSURE_REQUIRED | 本卡实测 | 审核人撤 BankSecret 读权后无法批准。无权揭示与必需审计故障均不回账号，揭示响应 no-store。 | — |
| AC-BK-10 | 人类普通历史/详情读取。SecretRef/承诺/核验证据按当前字段权REDACTED | 本卡实测 | 核验字段撤权使状态呈受限并隐藏原件选择，历史和当前版本均从安全投影读取。 | — |
| AC-BK-11 | 无揭示权调用Reveal。WITHHELD，无原账号响应 | 本卡实测 | 审核人撤 BankSecret 读权后无法批准。无权揭示与必需审计故障均不回账号，揭示响应 no-store。 | — |
| AC-BK-12 | 有揭示权但RevealAudit存储失败。不披露明文，no-store响应不降级 | 本卡实测 | 审核人撤 BankSecret 读权后无法批准。无权揭示与必需审计故障均不回账号，揭示响应 no-store。 | — |
| AC-BK-13 | KEEP而界面值masked/null。保原Secret，不写空，不将mask当帐号 | 本卡实测 | 首次保存核验列表为空，KEEP 附独立 FILE 原件后发布。更换同遮罩的秘密时原核验失效，旧密文逐字保留。 | — |
| AC-BK-14 | LOCAL无规则或IBAN校验失败。可保未完草稿，不能送审。格式正确不等归属 | 本卡实测 | 缺 LOCAL 规则、错误 IBAN 校验位及 BIC 国家不符均不能核验。正确格式还须独立人员和准确 FILE 证据。 | — |
| AC-BK-15 | 非本册RECEIPT_BANK/CREDIT_MASTER。去准确Owner或UNPROVEN，不授新维护权 | 未完成 | 旧资料绑定要区分原收款银行、信用 Owner 和新付款银行。沿 WP11-65 的原桥核对正确转交或未证，并检查维护权。 | WP11-04 |
| AC-BK-16 | BP冻结请求缺可信boundBpId。UNPROVEN，不增加body字段猜主体 | 未完成 | 本卡验证银行时点与精确引用，原断言还要求消费方事务、可信绑定主体或旧原件。需在对应消费者联验。 | WP11-04 |
| AC-BK-17 | BP NEW_TRADE基础银行引用。当前完整字段返回，非PaymentAuthorization | 未完成 | 本卡验证银行时点与精确引用，原断言还要求消费方事务、可信绑定主体或旧原件。需在对应消费者联验。 | WP11-04 |
| AC-BK-18 | 银行当前启用但实际付款尚未发生。UseReceipt.isPaymentAuthorization=false。本册不发转款 | 未完成 | 本卡验证银行时点与精确引用，原断言还要求消费方事务、可信绑定主体或旧原件。需在对应消费者联验。 | WP11-04 |
| AC-BK-19 | 专业银行核验撤销。当前新采用拒。历史版本和原付款准备不改 | 未完成 | 已测撤销后新用途拒绝且历史原件不变，原付款准备的持久回执仍需由付款消费事务验证。 | WP11-04 |
| AC-BK-20 | 银行Root试图换supplierBpId。稳定身份拒，必要另新Root，不覆盖历史 | 本卡实测 | 真实 BP 付款链切换前拒绝错误终点，切换后新受益人可核验发布。根供应商变更被拒。 | — |
| AC-CC-01 | 成本中心空白页新建。有独立Options/字段/父及源选择，不拿Budget lookup冒维护 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-CC-02 | Type默认0或错误值。枚举拒，保原值于Legacy历史 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-CC-03 | Machine中心无真实MachineRef。草稿未证，不能批准/发布/新采用 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-CC-04 | Department无OrganizationRef或Process无ProcessRef。缺对应Owner身份阻有效采用，不模糊名称匹配 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-CC-05 | 跨Scope/自指/环父链。拒绝，不挂外法人中心 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-CC-06 | Machine节点新增子中心。类型结构拒绝 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-CC-07 | 同Machine两个Root有效区间重叠。MACHINE_INTERVAL_CONFLICT，完整候选不可应用 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-CC-08 | 显式CostCenterId。与Machine推导同样最终当前核验 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-CC-09 | Machine来源离线/不完整。UNPROVEN，不用缓存active或first行 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-CC-10 | Budget导入按Code存在但停用。新采用拒，不自动清成null维度 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-CC-11 | 暂停父中心。子新采用循父链拒。旧成本结果仍可读 | 未完成 | 暂停父中心已阻断子选择。待真实成本消费者读取历史结果。 | WP11-04 |
| AC-CC-12 | 恢复中心但机器已有冲突。必须重核当前完整唯一域，旧Decision不能覆盖新冲突 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-CC-13 | 退休中心。关闭未来投影不删原Role/Use历史。原Owner更正另处理 | 未完成 | 退休、相邻接替和按旧 Proposal 读取已验。须接原 Owner 的 Role、Use 与历史更正。 | WP11-04 |
| AC-CC-14 | 旧LinkMachineId只有裸串。标UNPROVEN，不自动合成Owner/version/digest | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-EV-01 | DRAFT修订。新Version/ProposalRevision，旧body/hash不变 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-EV-02 | SUBMITTED上直接改内容。拒绝，先撤回再开合法新草稿 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-EV-03 | 已RELEASED开后继。OPEN_SUCCESSOR新ProposalId，旧终态不改 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-EV-04 | 两个并发OPEN_SUCCESSOR。Scope X+ActiveProposalCAS至多一成功 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-EV-05 | maker同真实principal批准自己内容。MAKER_CANNOT_REVIEW，即使拥有review动作权 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-EV-06 | 审批后内容变或撤回后旧审批晚到。精确subject/revision拒STALE，无恢复APPROVED | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-EV-07 | 只批准未发布。Root仍不可新采用 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-EV-08 | 首次合法发布。Release/完整Timeline/Root启用/Command同commit | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-EV-09 | 替换区间零长度/逆序/过去日期。拒绝。日期边界按ledger业务日 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-EV-10 | 有限区间替换。旧余段保留、无重叠。to排除 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-EV-11 | 空洞日期。NO_EFFECTIVE_VERSION，不填最新版本 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-EV-12 | 发布预览后头/来源/日期变。STALE，真实新preview后才能新意图 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-EV-13 | 同preview换新command。PREVIEW_ALREADY_USED，不能重复Release | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-EV-14 | 暂停与新采用，暂停先X。新采用DENIED，零UseReceipt | 未完成 | 需真实消费者持共享门直至外层提交，并读取原 UseReceipt。 | WP11-04 |
| AC-EV-15 | 采用先S并提交，再暂停。真实原Receipt保留，后续新effect仍拒 | 未完成 | 需真实消费者持共享门直至外层提交，并读取原 UseReceipt。 | WP11-04 |
| AC-EV-16 | 相同useKey原成功重放。回原Receipt，不受新写能力重判 | 未完成 | 需真实消费者持共享门直至外层提交，并读取原 UseReceipt。 | WP11-04 |
| AC-EV-17 | 同useKey不同payload或换useKey同effect。冲突。不生第二个效果采用 | 未完成 | 需真实消费者持共享门直至外层提交，并读取原 UseReceipt。 | WP11-04 |
| AC-EV-18 | consumer只有共用DbContext没有外层DBTx。OWNER_PARTICIPANT_UNPROVEN | 未完成 | 需真实消费者持共享门直至外层提交，并读取原 UseReceipt。 | WP11-04 |
| AC-EV-19 | 真实消费者外层Uow。Intent先存→Use→最终结果→单commit。失败全回滚 | 未完成 | 需真实消费者持共享门直至外层提交，并读取原 UseReceipt。 | WP11-04 |
| AC-EV-20 | 恢复采用原首次审批而非RESTORE Decision。拒绝，不直接IsActive=true | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-EV-21 | 合法RESTORE Decision匹配当前Timeline/Control。恢复推进control/scope，原Release不改 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-EV-22 | 退休后恢复。终态拒绝，不重用旧Root/code | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-EV-23 | 专业服务离线时紧急暂停。可按当前IAM/Scope成功，专业服务不阻紧急阻用 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-EV-24 | 原命令提交成功但响应丢失。OUTCOME_UNKNOWN后原键查真实Receipt | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-EV-25 | 有历史读权而无release权查原命令。安全回原，不重执新release | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-EV-26 | 当前历史披露权也撤销。RECEIPT_WITHHELD，原Receipt未删除 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-EV-27 | 查询NOT_OBSERVED。不是永久无效果，只原键/原body恢复 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-EV-28 | Q1旧allow迟于Q2新UNKNOWN。generation/head/frontier拒安装，仅history | 未完成 | 与真实 BP、IAM、财务 Owner 组合验证该行的会话、读键、来源水位或工作者接管。保留各方原件和原响应，逐项比对原行。 | WP14-08 |
| AC-EV-29 | 页面刷新或worker重启。持久QueryHead仍UNKNOWN。旧epoch不写当前 | 未完成 | 与真实 BP、IAM、财务 Owner 组合验证该行的会话、读键、来源水位或工作者接管。保留各方原件和原响应，逐项比对原行。 | WP14-08 |
| AC-EV-30 | 真正新当前源cut恢复。新readKey、完整Owner集合、rev3后ALLOW。不复用旧cut | 未完成 | 与真实 BP、IAM、财务 Owner 组合验证该行的会话、读键、来源水位或工作者接管。保留各方原件和原响应，逐项比对原行。 | WP14-08 |
| AC-SEC-01 | 客户端传Tenant/Creator/Id/审批状态。封闭DTO拒，多租户来源可信Context | 本卡实测 | 真实 HTTP 封闭请求拒绝 GlAccountId、租户、创建者、外来 Id 及批准字段。 | — |
| AC-SEC-02 | 相同Code冲突目标隐藏。安全DUPLICATE_REQUIRES_AUTHORIZED_REVIEW不泄root/name | 未完成 | Main FIN-MASTER 的 FM05 隐藏目标编码冲突需安全拒绝。旧 writer 绑定和下游付款准备均不拥有这个创建入口。 | 建议新补充卡（Main FIN-MASTER 字段披露与安全定位） |
| AC-SEC-03 | 无权银行字段显示。REDACTED不同于EMPTY，不回写clear | 本卡实测 | 编辑页区分受限与待核验，KEEP 保存后回读原核验身份。 | — |
| AC-SEC-04 | 历史安全locator读取。当前字段权限仍生效，遮罩响应无原ref/hash | 未完成 | 在 BK08→BK09→EX03 的真实 IAM/财务撤权链核对历史 locator 的当前字段投影、引用及散列。 | WP14-08 |
| AC-SEC-05 | 原Role/代码索引与新Scope不同。准确LegacyAdapter带Scope，不跨ledger FirstOrDefault | 未完成 | 需旧资料适配器核对准确账套、角色与原件。 | WP11-04 |
| AC-SEC-06 | 导出完整固定有权集合。完整manifest与稳定排序，max10000，不反射实体 | 未完成 | 以 EX01 的完整有权集合和稳定顺序作为 EX03 重复页撤权的基准，逐项校验 10000 上限及原 manifest。 | WP14-08 |
| AC-SEC-07 | 导出银行数据。只masked，CSV公式转义不改内部原值 | 本卡实测 | 真实导出只含遮罩、单元格公式转义。旧票撤权拒重复页，版本变化拒混用。 | — |
| AC-SEC-08 | 导出时当前撤权。后续/重复page拒且无body | 本卡实测 | 真实导出只含遮罩、单元格公式转义。旧票撤权拒重复页，版本变化拒混用。 | — |
| AC-SEC-09 | 导出snapshot水位变化。STALE，显式新start，不混两个快照 | 本卡实测 | 真实导出只含遮罩、单元格公式转义。旧票撤权拒重复页，版本变化拒混用。 | — |
| AC-SEC-10 | BP一次批量漏项/重复/混Scope。整体UNPROVEN/拒，不虚构guardRevision | 未完成 | FM27 的 BP FinanceReference 批量读桥上限 200，须逐请求验唯一响应及原 Scope。WP11-04 的 FM15 每批 64 属另一合同，BP 读桥 WP11-65 已 DONE。 | 建议新补充卡（Main ERP 与 FIN-MASTER 付款银行映射联验） |
| AC-SEC-11 | REAL收到DEMO Secret或Owner证明。模式/路由拒绝，演示证据不能上生产 | 未完成 | 真实进程内采用时分别换入 DEMO Secret 与 DEMO 专业证明，核对 REAL 路由拒绝及零 Use。使用准确原件验证来源模式。 | WP11-04 |
| AC-SEC-12 | 签名/hash存在但源Owner不可解析。UNPROVEN，不把摘要当信任/专业批准 | 未完成 | 用无法由真实 Owner 解析的签名原件进入 FM15，检查未证、无专业批准与零消费效果。 | WP11-04 |
| AC-LEG-01 | 旧四表全部自有/共同字段。33+6项逐字段保留/适配/历史处置有据 | 未完成 | 本卡验证银行时点与精确引用，原断言还要求消费方事务、可信绑定主体或旧原件。需在对应消费者联验。 | WP11-04 |
| AC-LEG-02 | 旧Tenant继承与过时注释冲突。以真实BaseTenantEntity/EF为准，不能说没有Tenant | 未完成 | 本卡验证银行时点与精确引用，原断言还要求消费方事务、可信绑定主体或旧原件。需在对应消费者联验。 | WP11-04 |
| AC-LEG-03 | 缺旧法人/账套/日期。UNPROVEN，保原原值，不补默认地区/JPY/批准 | 未完成 | 需旧消费、正式绑定或历史更正入口提供真实所有者证据。 | WP11-04 |
| AC-LEG-04 | 旧本方账户与供应商账户。不混Owner/身份。LG01不能Binding新供应商 | 本卡实测 | 原本方账户前滚后保留 GlAccountId，经银行详情明确返回 NOT_THIS_KIND。 | — |
| AC-LEG-05 | 旧GL seed/import仍能直接写。O-FM-03不闭合，只阻相应真实开启 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-LEG-06 | 旧AP/AR未知税回零路径。消费适配未证，不能声称新守卫已部署 | 未完成 | 本轮 AP/AR 拒绝未知税且冻结实际税。正式消费者切换和逐入口采用仍待验。 | WP11-04 |
| AC-LEG-07 | 旧Payment/AP内层已保存。需要真实外层事务证明，不凭DbContext假原子 | 未完成 | 需旧消费、正式绑定或历史更正入口提供真实所有者证据。 | WP11-04 |
| AC-LEG-08 | 旧Reverse直接Posted。历史更正采用单列，不能声称全部writer已接门 | 未完成 | 需旧消费、正式绑定或历史更正入口提供真实所有者证据。 | WP11-04 |
| AC-LEG-09 | 旧报表读当前Type/NormalSide。标历史适配未证，缺版本不跳过异常行 | 未完成 | 需旧消费、正式绑定或历史更正入口提供真实所有者证据。 | WP11-04 |
| AC-LEG-10 | Legacy snapshot检查后原行变化。FM25原row/hash复核拒STALE，零绑定 | 未完成 | 需旧消费、正式绑定或历史更正入口提供真实所有者证据。 | WP11-04 |
| AC-LEG-11 | Legacy绑定无单writer/Scope证明。ADOPTION_GATE_UNPROVEN，不推历史专业批准 | 未完成 | 需旧消费、正式绑定或历史更正入口提供真实所有者证据。 | WP11-04 |
| AC-LEG-12 | 本候选静态检查与分数。业务全部NOT_RUN。作者无自PASS/接受/Main增量 | 未完成 | 由总控独立复核冻结 R3 候选的原评分、静态证据及业务 NOT_RUN。WP14-10 的开工条件已要求原验收通过，不能倒挂终验。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| AC-R1-01 | 保存后无Release草稿刷新。FM28返回真实ProposalId/revision/控制头，不从SourceRef猜 | 本卡实测 | 新建后从列表和详情读取真实对象头、草稿状态、准确版本及提案修订。 | — |
| AC-R1-02 | 独立Reviewer新会话。FM03真实RootId→FM28→准确FM08 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-R1-03 | 历史Proposal准确选中与撤权。完整历史revision可选。无权WITHHELD无摘要 | 未完成 | 在同一次跨域 IAM 撤权前后用准确 Proposal/revision 再读 FM28，保留授权成功和撤权后 WITHHELD 的完整信封。 | WP14-08 |
| AC-R1-04 | BP 2^53相邻合法版本。原字符串无损比较。不转number | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-R1-05 | BP Int64最大版本及越界。max合法，max+1/前导零/数字JSON拒 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-R1-06 | 持久FinanceLink全新会话无key。原五字段+可信BP上下文恢复真实绑定 | 未完成 | 与真实 BP、IAM、财务 Owner 组合验证该行的会话、读键、来源水位或工作者接管。保留各方原件和原响应，逐项比对原行。 | WP14-08 |
| AC-R1-07 | 旧key过期。FM27拒旧key。新FM26R新key不更新BP | 未完成 | 与真实 BP、IAM、财务 Owner 组合验证该行的会话、读键、来源水位或工作者接管。保留各方原件和原响应，逐项比对原行。 | WP14-08 |
| AC-R1-08 | 另一Actor恢复及错误主体。按新Actor授权重建。错误主体WRONG_SUBJECT | 未完成 | 与真实 BP、IAM、财务 Owner 组合验证该行的会话、读键、来源水位或工作者接管。保留各方原件和原响应，逐项比对原行。 | WP14-08 |
| AC-R1-09 | 恢复时撤权/原件失证/Owner离线。安全NOT_AUTHORIZED/UNPROVEN，不造enabled | 未完成 | 与真实 BP、IAM、财务 Owner 组合验证该行的会话、读键、来源水位或工作者接管。保留各方原件和原响应，逐项比对原行。 | WP14-08 |
| AC-R1-10 | 持久Link后真实后继发布。精确旧Ref保真、enabled=false，不自动升级 | 本卡实测 | 从正式 BP 绑定读取旧五字段，受益人后继后历史版本仍准确，enabled 为 false。 | — |
| AC-R1-11 | 专业批准activate=false。首次发布仍SUSPENDED。改true不复用批准 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-R1-12 | 有历史暂停Root伪首次启用。INITIAL_ENABLE_NOT_FIRST_RELEASE。需要RESTORE | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-R1-13 | 同Owner/id/version两正文。不可变身份唯一拒冲突，TX后继独立ProposalId | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-R1-14 | cut后安装前外域撤销。安装仅时点观察，不宣称当前许可 | 未完成 | 与真实 BP、IAM、财务 Owner 组合验证该行的会话、读键、来源水位或工作者接管。保留各方原件和原响应，逐项比对原行。 | WP14-08 |
| AC-R1-15 | 安装后返回前外域再次撤销。OBSERVED_AS_OF且currentEligibility=UNPROVEN | 未完成 | 与真实 BP、IAM、财务 Owner 组合验证该行的会话、读键、来源水位或工作者接管。保留各方原件和原响应，逐项比对原行。 | WP14-08 |
| AC-R1-16 | 来源离线历史重读。只原时点观察，TTL/通知不代当前证明 | 未完成 | 与真实 BP、IAM、财务 Owner 组合验证该行的会话、读键、来源水位或工作者接管。保留各方原件和原响应，逐项比对原行。 | WP14-08 |
| AC-R1-17 | Query worker与页面Actor不同。持久ownerActor仍准确，worker接管不换槽 | 未完成 | 与真实 BP、IAM、财务 Owner 组合验证该行的会话、读键、来源水位或工作者接管。保留各方原件和原响应，逐项比对原行。 | WP14-08 |
| AC-R1-18 | 机器中心完整依赖。父Organization与Machine门均保持到外层commit | 未完成 | 需真正的外层消费事务、最终权限或原消费者回读。 | WP11-04 |
| AC-R1-19 | 完整资源计划缺Machine门。实给缺门proof拒，零UseReceipt | 未完成 | 需真正的外层消费事务、最终权限或原消费者回读。 | WP11-04 |
| AC-R1-20 | 普通布尔字段隐藏。无原Version及间接摘要，两候选无法验证 | 未完成 | PR01 是退休历史 UseReceipt 披露反例 PR05 的原文前驱。在该次读以 PR02 的两个候选逐一检查受限布尔值、Version 和间接散列。 | WP11-04 |
| AC-R1-21 | 嵌套SourceRef值字段隐藏。整字段REDACTED，不留下间接oracle | 未完成 | 逐层核 FM04 的嵌套字段投影和摘要，WP11-04 的 UseReceipt 披露只覆盖消费原件，不能替代 Master 历史版本。 | 建议新补充卡（Main FIN-MASTER 字段披露与安全定位） |
| AC-R1-22 | 字段撤权后的命令与历史。原成功保真，公开回WITHHELD/NOT_VISIBLE无原摘要 | 未完成 | 需真正的外层消费事务、最终权限或原消费者回读。 | WP11-04 |
| AC-R1-23 | locator错root/Actor/Scope。统一NOT_FOUND_OR_NOT_VISIBLE不泄存在 | 未完成 | 需要 FM04 的 root、Actor、Scope 和随机 locator 同形拒绝。仅用跨域撤权联验无法证明全部静态定位组合。 | 建议新补充卡（Main FIN-MASTER 字段披露与安全定位） |
| AC-R1-24 | Legacy/Query/Export安全定位。安全随机locator，无原快照/策略摘要 | 未完成 | 本卡验证银行时点与精确引用，原断言还要求消费方事务、可信绑定主体或旧原件。需在对应消费者联验。 | WP11-04 |
| AC-R1-25 | 真实Owner意图同Uow暂存读取。完整subject/ref/registration/uow proof后才采用 | 未完成 | 需真正的外层消费事务、最终权限或原消费者回读。 | WP11-04 |
| AC-R1-26 | 同intent Ref换日/币种/items。逐字subject不匹配拒，不靠Master各自合法 | 未完成 | 需真正的外层消费事务、最终权限或原消费者回读。 | WP11-04 |
| AC-R1-27 | 别的事务或只有同DbContext。UNPROVEN，不假称同MainUow | 未完成 | 需真正的外层消费事务、最终权限或原消费者回读。 | WP11-04 |
| AC-R1-28 | 最后消费者实际结果。同intent/subjectDigest/uowId/Receipt唯一commit | 未完成 | 需真正的外层消费事务、最终权限或原消费者回读。 | WP11-04 |
| AC-R1-29 | 原成功重放和新的业务效果。原Receipt不变，新效果须新精确intent和当前门 | 未完成 | 需真正的外层消费事务、最终权限或原消费者回读。 | WP11-04 |
| AC-R1-30 | 领域负例先有准确Owner意图。缺税/错Payee/缺源不能借不匹配旧intent造结果 | 未完成 | 需真正的外层消费事务、最终权限或原消费者回读。 | WP11-04 |
| AC-R2-01 | FM28有无时间线。timelineRef/Body/expectedRevision同次一致，null三者成组 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-R2-02 | 暂停后仍暂停发布后继。新Timeline2、Control仍暂停、旧暂停Receipt保Timeline1 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-R2-03 | 另一Reviewer准备恢复。实际列表→FM28当前Ref→RESTORE Subject，无私有原件前驱 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-R2-04 | 拿旧暂停TimelineRef恢复。明确TIMELINE_SUBJECT_STALE，不猜当前id | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| AC-R2-05 | BP高位控制版本穿过银行预览。完整9007199254740993字符串及银行核验撤销控制6，从真实各Owner到Preview/Release/原键回执一致 | 本卡实测 | 实际 BP 范围控制 9007199254740993、核验撤销控制 6，以字符串贯穿预览、发布和原键读取。 | — |
| AC-R2-06 | BP依赖观察极限及错误域。Int64 max合法，MAIN-BP number/超界/null成功观察拒 | 未完成 | 由 Main ERP 身份提供者与财务桥联验 Int64 上界、数字 JSON、越界及 null 成功观察，WP11-20 实际付款未拥有源桥合同。 | 建议新补充卡（Main ERP 与 FIN-MASTER 付款银行映射联验） |
| GP01 | FM01。空白页面独立Options，不借其他页面的预载数据。 | 未完成 | 原组科目的准备链须与其消费反例一并核对 | WP11-04 |
| GP02 | FM05。完整草稿持久。Root仍SUSPENDED。银行Secret/核验原件为同准备链已暂存原件，公共Version只含承诺。 | 未完成 | 原组科目的准备链须与其消费反例一并核对 | WP11-04 |
| GP3W1 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头。不依赖fixture私有索引。 | 未完成 | 原组科目的准备链须与其消费反例一并核对 | WP11-04 |
| GP03 | FM07。静态和当前专业依据完备后才SUBMITTED。 | 未完成 | 原组科目的准备链须与其消费反例一并核对 | WP11-04 |
| GP3W2L | FM03。另一Reviewer独立FM03查询得到RootId，再读FM28真实当前Proposal。草稿无Release也可列出。 | 未完成 | 原组科目的准备链须与其消费反例一并核对 | WP11-04 |
| GP3W2 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头。不依赖fixture私有索引。 | 未完成 | 原组科目的准备链须与其消费反例一并核对 | WP11-04 |
| GP04 | FM08。不同真实principal复核。批准尚未生效。 | 未完成 | 原组科目的准备链须与其消费反例一并核对 | WP11-04 |
| GP3W3 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头。不依赖fixture私有索引。 | 未完成 | 原组科目的准备链须与其消费反例一并核对 | WP11-04 |
| GP05 | FM09。预览包含完整before/after。新ReleaseRef尚未生产，以null候选占位，不当原件引用。 | 未完成 | 原组科目的准备链须与其消费反例一并核对 | WP11-04 |
| GP06 | FM10。Source/Decision→Release→Timeline→Command同Uow，单一commit。原版本/时间线保留。 | 未完成 | 原组科目的准备链须与其消费反例一并核对 | WP11-04 |
| GL01 | FM01。空白页面独立Options，不借其他页面的预载数据。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| GL02 | FM05。完整草稿持久。Root仍SUSPENDED。银行Secret/核验原件为同准备链已暂存原件，公共Version只含承诺。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| GL3W1 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头。不依赖fixture私有索引。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| GL03 | FM07。静态和当前专业依据完备后才SUBMITTED。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| GL3W2L | FM03。另一Reviewer独立FM03查询得到RootId，再读FM28真实当前Proposal。草稿无Release也可列出。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| GL3W2 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头。不依赖fixture私有索引。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| GL04 | FM08。不同真实principal复核。批准尚未生效。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| GL3W3 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头。不依赖fixture私有索引。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| GL05 | FM09。预览包含完整before/after。新ReleaseRef尚未生产，以null候选占位，不当原件引用。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| GL06 | FM10。Source/Decision→Release→Timeline→Command同Uow，单一commit。原版本/时间线保留。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| TX01 | FM01。空白页面独立Options，不借其他页面的预载数据。 | 未完成 | TX01 是 TX07 的实际前驱。按原输入逐字段核对税码的公开输出，再由同事务消费或历史回执反查引用。 | WP11-04 |
| TX02 | FM05。完整草稿持久。Root仍SUSPENDED。银行Secret/核验原件为同准备链已暂存原件，公共Version只含承诺。 | 未完成 | TX02 是 TX07 的实际前驱。按原输入逐字段核对税码的公开输出，再由同事务消费或历史回执反查引用。 | WP11-04 |
| TX3W1 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头。不依赖fixture私有索引。 | 未完成 | TX3W1 是 TX07 的实际前驱。按原输入逐字段核对税码的公开输出，再由同事务消费或历史回执反查引用。 | WP11-04 |
| TX03 | FM07。静态和当前专业依据完备后才SUBMITTED。 | 未完成 | TX03 是 TX07 的实际前驱。按原输入逐字段核对税码的公开输出，再由同事务消费或历史回执反查引用。 | WP11-04 |
| TX3W2L | FM03。另一Reviewer独立FM03查询得到RootId，再读FM28真实当前Proposal。草稿无Release也可列出。 | 未完成 | TX3W2L 是 TX07 的实际前驱。按原输入逐字段核对税码的公开输出，再由同事务消费或历史回执反查引用。 | WP11-04 |
| TX3W2 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头。不依赖fixture私有索引。 | 未完成 | TX3W2 是 TX07 的实际前驱。按原输入逐字段核对税码的公开输出，再由同事务消费或历史回执反查引用。 | WP11-04 |
| TX04 | FM08。不同真实principal复核。批准尚未生效。 | 未完成 | TX04 是 TX07 的实际前驱。按原输入逐字段核对税码的公开输出，再由同事务消费或历史回执反查引用。 | WP11-04 |
| TX3W3 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头。不依赖fixture私有索引。 | 未完成 | TX3W3 是 TX07 的实际前驱。按原输入逐字段核对税码的公开输出，再由同事务消费或历史回执反查引用。 | WP11-04 |
| TX05 | FM09。预览包含完整before/after。新ReleaseRef尚未生产，以null候选占位，不当原件引用。 | 未完成 | TX05 是 TX07 的实际前驱。按原输入逐字段核对税码的公开输出，再由同事务消费或历史回执反查引用。 | WP11-04 |
| TX06 | FM10。Source/Decision→Release→Timeline→Command同Uow，单一commit。原版本/时间线保留。 | 未完成 | TX06 是 TX07 的实际前驱。按原输入逐字段核对税码的公开输出，再由同事务消费或历史回执反查引用。 | WP11-04 |
| BK01 | FM01。空白页面独立Options，不借其他页面的预载数据。 | 未完成 | BK01 是 BK07 的实际前驱。按原输入逐字段核对供应商银行的公开输出，再由同事务消费或历史回执反查引用。 | WP11-04 |
| BK02 | FM05。完整草稿持久。Root仍SUSPENDED。银行Secret/核验原件为同准备链已暂存原件，公共Version只含承诺。 | 未完成 | BK02 是 BK07 的实际前驱。按原输入逐字段核对供应商银行的公开输出，再由同事务消费或历史回执反查引用。 | WP11-04 |
| BK02W | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头。不依赖fixture私有索引。 | 未完成 | BK02W 是 BK07 的实际前驱。按原输入逐字段核对供应商银行的公开输出，再由同事务消费或历史回执反查引用。 | WP11-04 |
| BK02R | FM06。先BK02保存Secret和空核验草稿。Owner核验准确承诺后，KEEP原Secret修订v2，消除创建输入依赖未来核验的循环。 | 未完成 | BK02R 是 BK07 的实际前驱。按原输入逐字段核对供应商银行的公开输出，再由同事务消费或历史回执反查引用。 | WP11-04 |
| BK3W1 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头。不依赖fixture私有索引。 | 未完成 | BK3W1 是 BK07 的实际前驱。按原输入逐字段核对供应商银行的公开输出，再由同事务消费或历史回执反查引用。 | WP11-04 |
| BK03 | FM07。静态和当前专业依据完备后才SUBMITTED。 | 未完成 | BK03 是 BK07 的实际前驱。按原输入逐字段核对供应商银行的公开输出，再由同事务消费或历史回执反查引用。 | WP11-04 |
| BK3W2L | FM03。另一Reviewer独立FM03查询得到RootId，再读FM28真实当前Proposal。草稿无Release也可列出。 | 未完成 | BK3W2L 是 BK07 的实际前驱。按原输入逐字段核对供应商银行的公开输出，再由同事务消费或历史回执反查引用。 | WP11-04 |
| BK3W2 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头。不依赖fixture私有索引。 | 未完成 | BK3W2 是 BK07 的实际前驱。按原输入逐字段核对供应商银行的公开输出，再由同事务消费或历史回执反查引用。 | WP11-04 |
| BK04 | FM08。不同真实principal复核。批准尚未生效。 | 未完成 | BK04 是 BK07 的实际前驱。按原输入逐字段核对供应商银行的公开输出，再由同事务消费或历史回执反查引用。 | WP11-04 |
| BK3W3 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头。不依赖fixture私有索引。 | 未完成 | BK3W3 是 BK07 的实际前驱。按原输入逐字段核对供应商银行的公开输出，再由同事务消费或历史回执反查引用。 | WP11-04 |
| BK05 | FM09。预览包含完整before/after。新ReleaseRef尚未生产，以null候选占位，不当原件引用。 | 未完成 | BK05 是 BK07 的实际前驱。按原输入逐字段核对供应商银行的公开输出，再由同事务消费或历史回执反查引用。 | WP11-04 |
| BK06 | FM10。Source/Decision→Release→Timeline→Command同Uow，单一commit。原版本/时间线保留。 | 未完成 | BK06 是 BK07 的实际前驱。按原输入逐字段核对供应商银行的公开输出，再由同事务消费或历史回执反查引用。 | WP11-04 |
| CD01 | FM01。空白页面独立Options，不借其他页面的预载数据。 | 未完成 | CD01 是 CC07 的实际前驱。按原输入逐字段核对部门成本中心的公开输出，再由同事务消费或历史回执反查引用。 | WP11-04 |
| CD02 | FM05。完整草稿持久。Root仍SUSPENDED。银行Secret/核验原件为同准备链已暂存原件，公共Version只含承诺。 | 未完成 | CD02 是 CC07 的实际前驱。按原输入逐字段核对部门成本中心的公开输出，再由同事务消费或历史回执反查引用。 | WP11-04 |
| CD3W1 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头。不依赖fixture私有索引。 | 未完成 | CD3W1 是 CC07 的实际前驱。按原输入逐字段核对部门成本中心的公开输出，再由同事务消费或历史回执反查引用。 | WP11-04 |
| CD03 | FM07。静态和当前专业依据完备后才SUBMITTED。 | 未完成 | CD03 是 CC07 的实际前驱。按原输入逐字段核对部门成本中心的公开输出，再由同事务消费或历史回执反查引用。 | WP11-04 |
| CD3W2L | FM03。另一Reviewer独立FM03查询得到RootId，再读FM28真实当前Proposal。草稿无Release也可列出。 | 未完成 | CD3W2L 是 CC07 的实际前驱。按原输入逐字段核对部门成本中心的公开输出，再由同事务消费或历史回执反查引用。 | WP11-04 |
| CD3W2 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头。不依赖fixture私有索引。 | 未完成 | CD3W2 是 CC07 的实际前驱。按原输入逐字段核对部门成本中心的公开输出，再由同事务消费或历史回执反查引用。 | WP11-04 |
| CD04 | FM08。不同真实principal复核。批准尚未生效。 | 未完成 | CD04 是 CC07 的实际前驱。按原输入逐字段核对部门成本中心的公开输出，再由同事务消费或历史回执反查引用。 | WP11-04 |
| CD3W3 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头。不依赖fixture私有索引。 | 未完成 | CD3W3 是 CC07 的实际前驱。按原输入逐字段核对部门成本中心的公开输出，再由同事务消费或历史回执反查引用。 | WP11-04 |
| CD05 | FM09。预览包含完整before/after。新ReleaseRef尚未生产，以null候选占位，不当原件引用。 | 未完成 | CD05 是 CC07 的实际前驱。按原输入逐字段核对部门成本中心的公开输出，再由同事务消费或历史回执反查引用。 | WP11-04 |
| CD06 | FM10。Source/Decision→Release→Timeline→Command同Uow，单一commit。原版本/时间线保留。 | 未完成 | CD06 是 CC07 的实际前驱。按原输入逐字段核对部门成本中心的公开输出，再由同事务消费或历史回执反查引用。 | WP11-04 |
| CC01 | FM01。空白页面独立Options，不借其他页面的预载数据。 | 未完成 | CC01 是 CC07 的实际前驱。按原输入逐字段核对工序成本中心的公开输出，再由同事务消费或历史回执反查引用。 | WP11-04 |
| CC02 | FM05。完整草稿持久。Root仍SUSPENDED。银行Secret/核验原件为同准备链已暂存原件，公共Version只含承诺。 | 未完成 | CC02 是 CC07 的实际前驱。按原输入逐字段核对工序成本中心的公开输出，再由同事务消费或历史回执反查引用。 | WP11-04 |
| CC3W1 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头。不依赖fixture私有索引。 | 未完成 | CC3W1 是 CC07 的实际前驱。按原输入逐字段核对工序成本中心的公开输出，再由同事务消费或历史回执反查引用。 | WP11-04 |
| CC03 | FM07。静态和当前专业依据完备后才SUBMITTED。 | 未完成 | CC03 是 CC07 的实际前驱。按原输入逐字段核对工序成本中心的公开输出，再由同事务消费或历史回执反查引用。 | WP11-04 |
| CC3W2L | FM03。另一Reviewer独立FM03查询得到RootId，再读FM28真实当前Proposal。草稿无Release也可列出。 | 未完成 | CC3W2L 是 CC07 的实际前驱。按原输入逐字段核对工序成本中心的公开输出，再由同事务消费或历史回执反查引用。 | WP11-04 |
| CC3W2 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头。不依赖fixture私有索引。 | 未完成 | CC3W2 是 CC07 的实际前驱。按原输入逐字段核对工序成本中心的公开输出，再由同事务消费或历史回执反查引用。 | WP11-04 |
| CC04 | FM08。不同真实principal复核。批准尚未生效。 | 未完成 | CC04 是 CC07 的实际前驱。按原输入逐字段核对工序成本中心的公开输出，再由同事务消费或历史回执反查引用。 | WP11-04 |
| CC3W3 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头。不依赖fixture私有索引。 | 未完成 | CC3W3 是 CC07 的实际前驱。按原输入逐字段核对工序成本中心的公开输出，再由同事务消费或历史回执反查引用。 | WP11-04 |
| CC05 | FM09。预览包含完整before/after。新ReleaseRef尚未生产，以null候选占位，不当原件引用。 | 未完成 | CC05 是 CC07 的实际前驱。按原输入逐字段核对工序成本中心的公开输出，再由同事务消费或历史回执反查引用。 | WP11-04 |
| CC06 | FM10。Source/Decision→Release→Timeline→Command同Uow，单一commit。原版本/时间线保留。 | 未完成 | CC06 是 CC07 的实际前驱。按原输入逐字段核对工序成本中心的公开输出，再由同事务消费或历史回执反查引用。 | WP11-04 |
| GL07P | REQUIRED_CONSUMER_INTENT_READ。Owner从实际同一MainUow暂存空间读取完整intent。公开请求和STAGED字符串不构成证明。 | 未完成 | 原消费者外层意图、采用与结果 | WP11-04 |
| GL07 | FM15。Owner intent精确subject/Uow核对→FM同Uow采用→最终结果绑定同subject摘要与Uow→唯一commit。 | 未完成 | 原消费者外层意图、采用与结果 | WP11-04 |
| GL07C | DEMO_CONSUMER_OUTER_COMMIT。同一Uow、同一intent/subject摘要、同一采用Receipt。外层唯一commit，全部业务NOT_RUN。 | 未完成 | 原消费者外层意图、采用与结果 | WP11-04 |
| TX07P | REQUIRED_CONSUMER_INTENT_READ。Owner从实际同一MainUow暂存空间读取完整intent。公开请求和STAGED字符串不构成证明。 | 未完成 | 原消费者外层意图、采用与结果 | WP11-04 |
| TX07 | FM15。Owner intent精确subject/Uow核对→FM同Uow采用→最终结果绑定同subject摘要与Uow→唯一commit。 | 未完成 | 原消费者外层意图、采用与结果 | WP11-04 |
| TX07C | DEMO_CONSUMER_OUTER_COMMIT。同一Uow、同一intent/subject摘要、同一采用Receipt。外层唯一commit，全部业务NOT_RUN。 | 未完成 | 原消费者外层意图、采用与结果 | WP11-04 |
| BK07P | REQUIRED_CONSUMER_INTENT_READ。Owner从实际同一MainUow暂存空间读取完整intent。公开请求和STAGED字符串不构成证明。 | 未完成 | 本卡验证银行时点与精确引用，原断言还要求消费方事务、可信绑定主体或旧原件。需在对应消费者联验。 | WP11-04 |
| BK07 | FM15。Owner intent精确subject/Uow核对→FM同Uow采用→最终结果绑定同subject摘要与Uow→唯一commit。 | 未完成 | 本卡验证银行时点与精确引用，原断言还要求消费方事务、可信绑定主体或旧原件。需在对应消费者联验。 | WP11-04 |
| BK07C | DEMO_CONSUMER_OUTER_COMMIT。同一Uow、同一intent/subject摘要、同一采用Receipt。外层唯一commit，全部业务NOT_RUN。 | 未完成 | 本卡验证银行时点与精确引用，原断言还要求消费方事务、可信绑定主体或旧原件。需在对应消费者联验。 | WP11-04 |
| CC07P | REQUIRED_CONSUMER_INTENT_READ。Owner从实际同一MainUow暂存空间读取完整intent。公开请求和STAGED字符串不构成证明。 | 未完成 | 原消费者外层意图、采用与结果 | WP11-04 |
| CC07 | FM15。Owner intent精确subject/Uow核对→FM同Uow采用→最终结果绑定同subject摘要与Uow→唯一commit。 | 未完成 | 原消费者外层意图、采用与结果 | WP11-04 |
| CC07C | DEMO_CONSUMER_OUTER_COMMIT。同一Uow、同一intent/subject摘要、同一采用Receipt。外层唯一commit，全部业务NOT_RUN。 | 未完成 | 原消费者外层意图、采用与结果 | WP11-04 |
| EV01 | FM12。先前GL07已真实示例commit，停用保其原历史。本次X先于下一个新采用。 | 未完成 | 原消费者外层意图、采用与结果 | WP11-04 |
| EV02P | REQUIRED_CONSUMER_INTENT_READ。Owner从实际同一MainUow暂存空间读取完整intent。公开请求和STAGED字符串不构成证明。 | 未完成 | 原消费者外层意图、采用与结果 | WP11-04 |
| EV02 | FM15。Owner intent精确subject/Uow核对→FM同Uow采用→最终结果绑定同subject摘要与Uow→唯一commit。 | 未完成 | 原消费者外层意图、采用与结果 | WP11-04 |
| EV03 | FM15。相同原useKey终态重放，原Receipt不改。当前停用不撤销历史，也不允许新effect。 | 未完成 | 原消费者外层意图、采用与结果 | WP11-04 |
| EV04 | FM18。历史更正引用不要求重新启用GL。更正审批和结果仍FIN-GL。 | 未完成 | 原消费者外层意图、采用与结果 | WP11-04 |
| TX08W | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头。不依赖fixture私有索引。 | 未完成 | 在 TX07 原采用后发布有限期税码后继。逐步验原输出，在 TX13 核指定日期的 v1，并用原采用回执证明历史未改。 | WP11-04 |
| TX08 | FM06。已RELEASED头仅允许OPEN_SUCCESSOR语义，创建新ProposalId而不修改已释放旧Proposal。具体路由分支见补充规则。 | 未完成 | 在 TX07 原采用后发布有限期税码后继。逐步验原输出，在 TX13 核指定日期的 v1，并用原采用回执证明历史未改。 | WP11-04 |
| TX9W1 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头。不依赖fixture私有索引。 | 未完成 | 在 TX07 原采用后发布有限期税码后继。逐步验原输出，在 TX13 核指定日期的 v1，并用原采用回执证明历史未改。 | WP11-04 |
| TX09 | FM07。静态和当前专业依据完备后才SUBMITTED。 | 未完成 | 在 TX07 原采用后发布有限期税码后继。逐步验原输出，在 TX13 核指定日期的 v1，并用原采用回执证明历史未改。 | WP11-04 |
| TX9W2L | FM03。另一Reviewer独立FM03查询得到RootId，再读FM28真实当前Proposal。草稿无Release也可列出。 | 未完成 | 在 TX07 原采用后发布有限期税码后继。逐步验原输出，在 TX13 核指定日期的 v1，并用原采用回执证明历史未改。 | WP11-04 |
| TX9W2 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头。不依赖fixture私有索引。 | 未完成 | 在 TX07 原采用后发布有限期税码后继。逐步验原输出，在 TX13 核指定日期的 v1，并用原采用回执证明历史未改。 | WP11-04 |
| TX10 | FM08。不同真实principal复核。批准尚未生效。 | 未完成 | 在 TX07 原采用后发布有限期税码后继。逐步验原输出，在 TX13 核指定日期的 v1，并用原采用回执证明历史未改。 | WP11-04 |
| TX9W3 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头。不依赖fixture私有索引。 | 未完成 | 在 TX07 原采用后发布有限期税码后继。逐步验原输出，在 TX13 核指定日期的 v1，并用原采用回执证明历史未改。 | WP11-04 |
| TX11 | FM09。预览包含完整before/after。新ReleaseRef尚未生产，以null候选占位，不当原件引用。 | 未完成 | 在 TX07 原采用后发布有限期税码后继。逐步验原输出，在 TX13 核指定日期的 v1，并用原采用回执证明历史未改。 | WP11-04 |
| TX12 | FM10。Source/Decision→Release→Timeline→Command同Uow，单一commit。原版本/时间线保留。 | 未完成 | 在 TX07 原采用后发布有限期税码后继。逐步验原输出，在 TX13 核指定日期的 v1，并用原采用回执证明历史未改。 | WP11-04 |
| TX13 | FM04。有限替换后2026-11-02仍回v1。不按版本号最大取v2，不改TX07原采用。 | 未完成 | 在 TX07 原采用后发布有限期税码后继。逐步验原输出，在 TX13 核指定日期的 v1，并用原采用回执证明历史未改。 | WP11-04 |
| EV05WL | FM03。另一Reviewer独立FM03查询得到RootId，再读FM28真实当前Proposal。草稿无Release也可列出。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| EV05W | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头。不依赖fixture私有索引。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| EV05 | FM08。恢复Decision精确绑定timeline和control，不借原首次发布批准。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| EV06 | FM13。恢复不改原Version/Release/UseReceipt。Scope推进。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| EV07P | REQUIRED_CONSUMER_INTENT_READ。Owner从实际同一MainUow暂存空间读取完整intent。公开请求和STAGED字符串不构成证明。 | 未完成 | 原消费者外层意图、采用与结果 | WP11-04 |
| EV07 | FM15。Owner intent精确subject/Uow核对→FM同Uow采用→最终结果绑定同subject摘要与Uow→唯一commit。 | 未完成 | 原消费者外层意图、采用与结果 | WP11-04 |
| EV07C | DEMO_CONSUMER_OUTER_COMMIT。同一Uow、同一intent/subject摘要、同一采用Receipt。外层唯一commit，全部业务NOT_RUN。 | 未完成 | 原消费者外层意图、采用与结果 | WP11-04 |
| NG01 | FM05。明确拒绝，Master/Timeline/UseReceipt零新业务效果。不以失败样例声称实际运行。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| NG02P | REQUIRED_CONSUMER_INTENT_READ。准确Owner意图先核真，随后才对实际缺税/错Payee/缺Machine给领域拒绝。 | 未完成 | 原消费者外层意图、采用与结果 | WP11-04 |
| NG02 | FM15。明确拒绝，Master/Timeline/UseReceipt零新业务效果。不以失败样例声称实际运行。 | 未完成 | 原消费者外层意图、采用与结果 | WP11-04 |
| NG03P | REQUIRED_CONSUMER_INTENT_READ。准确Owner意图先核真，随后才对实际缺税/错Payee/缺Machine给领域拒绝。 | 未完成 | 原消费者外层意图、采用与结果 | WP11-04 |
| NG03 | FM15。明确拒绝，Master/Timeline/UseReceipt零新业务效果。不以失败样例声称实际运行。 | 未完成 | 原消费者外层意图、采用与结果 | WP11-04 |
| NG04P | REQUIRED_CONSUMER_INTENT_READ。准确Owner意图先核真，随后才对实际缺税/错Payee/缺Machine给领域拒绝。 | 未完成 | 原消费者外层意图、采用与结果 | WP11-04 |
| NG04 | FM15。明确拒绝，Master/Timeline/UseReceipt零新业务效果。不以失败样例声称实际运行。 | 未完成 | 原消费者外层意图、采用与结果 | WP11-04 |
| NG05 | FM10。明确拒绝，Master/Timeline/UseReceipt零新业务效果。不以失败样例声称实际运行。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| NG06 | FM08。明确拒绝，Master/Timeline/UseReceipt零新业务效果。不以失败样例声称实际运行。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| RC01 | FM10。示例故障发生在同一BK06真实示例commit后的传输。不是重新执行BK06。 | 未完成 | 本卡验证银行时点与精确引用，原断言还要求消费方事务、可信绑定主体或旧原件。需在对应消费者联验。 | WP11-04 |
| RC02 | FM17。查询人只有原历史查询权、没有release权，安全回原Receipt，零新Release。 | 未完成 | 本卡验证银行时点与精确引用，原断言还要求消费方事务、可信绑定主体或旧原件。需在对应消费者联验。 | WP11-04 |
| RC03 | FM17。历史读权撤销时隐藏原体。不删除/篡改原回执。 | 未完成 | 本卡验证银行时点与精确引用，原断言还要求消费方事务、可信绑定主体或旧原件。需在对应消费者联验。 | WP11-04 |
| RC04 | FM17。未观察到不证明永久零效果。仅同原key/body重送，不能另造重复资料。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| BP01 | FM26。准确选择先生成服务端完整key绑定，再被冻结BP request引用。 | 未完成 | 本卡验证银行时点与精确引用，原断言还要求消费方事务、可信绑定主体或旧原件。需在对应消费者联验。 | WP11-04 |
| BP02 | FM27。BP可信调用上下文boundBpId已匹配，先持FM门后BP门。只基础引用，不付款。 | 未完成 | 本卡验证银行时点与精确引用，原断言还要求消费方事务、可信绑定主体或旧原件。需在对应消费者联验。 | WP11-04 |
| BP03 | FM27。相同原body缺可信boundBpId上下文时，不可猜主体，不扩冻结DTO。 | 未完成 | 本卡验证银行时点与精确引用，原断言还要求消费方事务、可信绑定主体或旧原件。需在对应消费者联验。 | WP11-04 |
| BPR01 | REQUIRED_BP_FINANCE_LINK_READ。BP已合法持久的原五字段FinanceLink。全新会话无旧opaqueKey/localStorage。非递归adapter只读原link行，不扩冻结BP DTO。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| BPR02 | FM27。单独新会话晚于旧key expiry。完整key与FinanceLink不同，不要求BP存key。 | 未完成 | 在 BPR10 跨 Owner 撤权、迟到或失源恢复序列逐步校验 BPR02 的原信封。该步须由真实入口执行；源未齐时保留未运行。 | WP14-08 |
| BPR03 | FM26R。完全从持久原Ref和可信BP上下文解析，逐次重核当前Actor/L/Bp/完整源。新临时key不改链接，也不授新采用。 | 未完成 | 在 BPR10 跨 Owner 撤权、迟到或失源恢复序列逐步校验 BPR03 的原信封。该步须由真实入口执行；源未齐时保留未运行。 | WP14-08 |
| BPR04 | FM27。新Actor当前授权读原Link，准确K2只给对应主体/Actor。事务内重核后可以显示原银行引用。 | 未完成 | 在 BPR10 跨 Owner 撤权、迟到或失源恢复序列逐步校验 BPR04 的原信封。该步须由真实入口执行；源未齐时保留未运行。 | WP14-08 |
| BPR05 | FM26R。完全从持久原Ref和可信BP上下文解析，逐次重核当前Actor/L/Bp/完整源。新临时key不改链接，也不授新采用。 | 未完成 | 在 BPR05 跨 Owner 撤权、迟到或失源恢复序列逐步校验 BPR05 的原信封。该步须由真实入口执行；源未齐时保留未运行。 | WP14-08 |
| BPR06 | FM26R。完全从持久原Ref和可信BP上下文解析，逐次重核当前Actor/L/Bp/完整源。新临时key不改链接，也不授新采用。 | 未完成 | 在 BPR06 跨 Owner 撤权、迟到或失源恢复序列逐步校验 BPR06 的原信封。该步须由真实入口执行；源未齐时保留未运行。 | WP14-08 |
| BPR07 | FM26R。完全从持久原Ref和可信BP上下文解析，逐次重核当前Actor/L/Bp/完整源。新临时key不改链接，也不授新采用。 | 未完成 | 在 BPR07 跨 Owner 撤权、迟到或失源恢复序列逐步校验 BPR07 的原信封。该步须由真实入口执行；源未齐时保留未运行。 | WP14-08 |
| BPR08W | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头。不依赖fixture私有索引。 | 未完成 | 在 BPR10 跨 Owner 撤权、迟到或失源恢复序列逐步校验 BPR08W 的原信封。该步须由真实入口执行；源未齐时保留未运行。 | WP14-08 |
| BPR08 | FM06。真实新Proposal/Version，保旧Link准确v2，不自动升级。 | 未完成 | 在 BPR10 跨 Owner 撤权、迟到或失源恢复序列逐步校验 BPR08 的原信封。该步须由真实入口执行；源未齐时保留未运行。 | WP14-08 |
| BK20W1 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头。不依赖fixture私有索引。 | 未完成 | 在 BPR10 跨 Owner 撤权、迟到或失源恢复序列逐步校验 BK20W1 的原信封。该步须由真实入口执行；源未齐时保留未运行。 | WP14-08 |
| BK20 | FM07。静态和当前专业依据完备后才SUBMITTED。 | 未完成 | 在 BPR10 跨 Owner 撤权、迟到或失源恢复序列逐步校验 BK20 的原信封。该步须由真实入口执行；源未齐时保留未运行。 | WP14-08 |
| BK20W2L | FM03。另一Reviewer独立FM03查询得到RootId，再读FM28真实当前Proposal。草稿无Release也可列出。 | 未完成 | 在 BPR10 跨 Owner 撤权、迟到或失源恢复序列逐步校验 BK20W2L 的原信封。该步须由真实入口执行；源未齐时保留未运行。 | WP14-08 |
| BK20W2 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头。不依赖fixture私有索引。 | 未完成 | 在 BPR10 跨 Owner 撤权、迟到或失源恢复序列逐步校验 BK20W2 的原信封。该步须由真实入口执行；源未齐时保留未运行。 | WP14-08 |
| BK21 | FM08。不同真实principal复核。批准尚未生效。 | 未完成 | 在 BPR10 跨 Owner 撤权、迟到或失源恢复序列逐步校验 BK21 的原信封。该步须由真实入口执行；源未齐时保留未运行。 | WP14-08 |
| BK20W3 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头。不依赖fixture私有索引。 | 未完成 | 在 BPR10 跨 Owner 撤权、迟到或失源恢复序列逐步校验 BK20W3 的原信封。该步须由真实入口执行；源未齐时保留未运行。 | WP14-08 |
| BK22 | FM09。预览包含完整before/after。新ReleaseRef尚未生产，以null候选占位，不当原件引用。 | 未完成 | 在 BPR10 跨 Owner 撤权、迟到或失源恢复序列逐步校验 BK22 的原信封。该步须由真实入口执行；源未齐时保留未运行。 | WP14-08 |
| BK23 | FM10。Source/Decision→Release→Timeline→Command同Uow，单一commit。原版本/时间线保留。 | 未完成 | 在 BPR10 跨 Owner 撤权、迟到或失源恢复序列逐步校验 BK23 的原信封。该步须由真实入口执行；源未齐时保留未运行。 | WP14-08 |
| BPR09 | FM26R。完全从持久原Ref和可信BP上下文解析，逐次重核当前Actor/L/Bp/完整源。新临时key不改链接，也不授新采用。 | 未完成 | 在 BPR10 跨 Owner 撤权、迟到或失源恢复序列逐步校验 BPR09 的原信封。该步须由真实入口执行；源未齐时保留未运行。 | WP14-08 |
| BPR10 | FM26R。Owner离线明确UNPROVEN，不能从持久原Ref猜当前主体仍有效。 | 未完成 | 在 BPR10 跨 Owner 撤权、迟到或失源恢复序列逐步校验 BPR10 的原信封。该步须由真实入口执行；源未齐时保留未运行。 | WP14-08 |
| BPR64-1 | DOCUMENT_BP_INT64_BOUNDARY。字符串原字节/任意精度整数比较，绝不经过JS number。文书边界，业务NOT_RUN。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| BPR64-2 | DOCUMENT_BP_INT64_BOUNDARY。字符串原字节/任意精度整数比较，绝不经过JS number。文书边界，业务NOT_RUN。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| BPR64-3 | DOCUMENT_BP_INT64_BOUNDARY。字符串原字节/任意精度整数比较，绝不经过JS number。文书边界，业务NOT_RUN。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| BPR64-4 | DOCUMENT_BP_INT64_BOUNDARY。字符串原字节/任意精度整数比较，绝不经过JS number。文书边界，业务NOT_RUN。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| Q01 | FM21A。开始先持久增generation并当前UNKNOWN，不保旧allow作当前。 | 未完成 | 在 QR03 跨 Owner 撤权、迟到或失源恢复序列逐步校验 Q01 的原信封。该步须由真实入口执行；源未齐时保留未运行。 | WP14-08 |
| Q01C | REQUIRED_CURRENT_SOURCE_CAPTURE。真正新的readKey捕获完整Owner当前cut。历史原件版本未改，cut单独记录当前读取。 | 未完成 | 在 Q01C 跨 Owner 撤权、迟到或失源恢复序列逐步校验 Q01C 的原信封。该步须由真实入口执行；源未齐时保留未运行。 | WP14-08 |
| Q02 | FM21A。开始先持久增generation并当前UNKNOWN，不保旧allow作当前。 | 未完成 | 在 QR03 跨 Owner 撤权、迟到或失源恢复序列逐步校验 Q02 的原信封。该步须由真实入口执行；源未齐时保留未运行。 | WP14-08 |
| Q02C | REQUIRED_CURRENT_SOURCE_CAPTURE。真正新的readKey捕获完整Owner当前cut。历史原件版本未改，cut单独记录当前读取。 | 未完成 | 在 Q02C 跨 Owner 撤权、迟到或失源恢复序列逐步校验 Q02C 的原信封。该步须由真实入口执行；源未齐时保留未运行。 | WP14-08 |
| Q03 | INTERNAL_QUERY_APPLY。来源新撤销已知，但完整源集合重核尚未结束，当前保持UNKNOWN，不补为allow。 | 未完成 | 在 QR03 跨 Owner 撤权、迟到或失源恢复序列逐步校验 Q03 的原信封。该步须由真实入口执行；源未齐时保留未运行。 | WP14-08 |
| Q04 | INTERNAL_QUERY_APPLY。Q1旧ALLOW晚到，不能覆盖Q2 UNKNOWN/新frontier。历史原响应保留。 | 未完成 | 在 QR03 跨 Owner 撤权、迟到或失源恢复序列逐步校验 Q04 的原信封。该步须由真实入口执行；源未齐时保留未运行。 | WP14-08 |
| Q05 | FM21B。页面重开仍读持久UNKNOWN。 | 未完成 | 在 QR03 跨 Owner 撤权、迟到或失源恢复序列逐步校验 Q05 的原信封。该步须由真实入口执行；源未齐时保留未运行。 | WP14-08 |
| Q06 | FM21A。开始先持久增generation并当前UNKNOWN，不保旧allow作当前。 | 未完成 | 在 QR03 跨 Owner 撤权、迟到或失源恢复序列逐步校验 Q06 的原信封。该步须由真实入口执行；源未齐时保留未运行。 | WP14-08 |
| Q06R | INTERNAL_QUERY_TAKEOVER。真实持久Job CAS接管原query，epoch1→2且换claim。不靠叙述假定已换代。 | 未完成 | 在 QR03 跨 Owner 撤权、迟到或失源恢复序列逐步校验 Q06R 的原信封。该步须由真实入口执行；源未齐时保留未运行。 | WP14-08 |
| Q07 | INTERNAL_QUERY_APPLY。重启接管已令epoch2，epoch1即使generation正确也不能当前安装。 | 未完成 | 在 QR03 跨 Owner 撤权、迟到或失源恢复序列逐步校验 Q07 的原信封。该步须由真实入口执行；源未齐时保留未运行。 | WP14-08 |
| Q07C | REQUIRED_CURRENT_SOURCE_CAPTURE。真正新的readKey捕获完整Owner当前cut。历史原件版本未改，cut单独记录当前读取。 | 未完成 | 在 QR03 跨 Owner 撤权、迟到或失源恢复序列逐步校验 Q07C 的原信封。该步须由真实入口执行；源未齐时保留未运行。 | WP14-08 |
| QR01 | REQUIRED_SOURCE_REVOCATION_OBSERVATION。外域rev4在真实cut捕获后、安装前提交。FM本地Scope未写，安装只能选择时点观察。 | 未完成 | 在 QR03 跨 Owner 撤权、迟到或失源恢复序列逐步校验 QR01 的原信封。该步须由真实入口执行；源未齐时保留未运行。 | WP14-08 |
| Q08 | INTERNAL_QUERY_APPLY。完整新rev3 cut可成为选中时点观察。随后来源rev4不改变这份历史，也不授当前资格。 | 未完成 | 在 QR03 跨 Owner 撤权、迟到或失源恢复序列逐步校验 Q08 的原信封。该步须由真实入口执行；源未齐时保留未运行。 | WP14-08 |
| QR01B | REQUIRED_SOURCE_REVOCATION_OBSERVATION。另一外域控制revision在安装后/返回前发生，FM本地Scope仍不变。 | 未完成 | 在 QR03 跨 Owner 撤权、迟到或失源恢复序列逐步校验 QR01B 的原信封。该步须由真实入口执行；源未齐时保留未运行。 | WP14-08 |
| Q09 | FM21B。只报告cut捕获时的历史观察，currentEligibility=UNPROVEN。响应时不冒称外域仍允许，FM15另走真实最终门。 | 未完成 | 在 QR03 跨 Owner 撤权、迟到或失源恢复序列逐步校验 Q09 的原信封。该步须由真实入口执行；源未齐时保留未运行。 | WP14-08 |
| IS01 | FM05。明确拒绝，Master/Timeline/UseReceipt零新业务效果。不以失败样例声称实际运行。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| BK08 | FM16。无当前揭示权不返回原账号，原Version继续保存。 | 未完成 | 在 EX03 跨 Owner 撤权、迟到或失源恢复序列逐步校验 BK08 的原信封。该步须由真实入口执行；源未齐时保留未运行。 | WP14-08 |
| GD01 | FM01。空白页面独立Options，不借其他页面的预载数据。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| GD02 | FM05。完整草稿持久。Root仍SUSPENDED。银行Secret/核验原件为同准备链已暂存原件，公共Version只含承诺。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| GD3W1 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头。不依赖fixture私有索引。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| GD03 | FM07。静态和当前专业依据完备后才SUBMITTED。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| GD3W2L | FM03。另一Reviewer独立FM03查询得到RootId，再读FM28真实当前Proposal。草稿无Release也可列出。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| GD3W2 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头。不依赖fixture私有索引。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| GD04 | FM08。不同真实principal复核。批准尚未生效。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| GD3W3 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头。不依赖fixture私有索引。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| GD05 | FM09。预览包含完整before/after。新ReleaseRef尚未生产，以null候选占位，不当原件引用。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| CM01 | FM01。空白页面独立Options，不借其他页面的预载数据。 | 未完成 | 设备成本中心专业发布预览及其准备链，须核该步完整 Owner 输出。WP11-39 拥有成本吸收费率，原 CM05 未进入其费率写入或 WP11-04 的消费。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| CM02 | FM05。完整草稿持久。Root仍SUSPENDED。银行Secret/核验原件为同准备链已暂存原件，公共Version只含承诺。 | 未完成 | 设备成本中心专业发布预览及其准备链，须核该步完整 Owner 输出。WP11-39 拥有成本吸收费率，原 CM05 未进入其费率写入或 WP11-04 的消费。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| CM3W1 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头。不依赖fixture私有索引。 | 未完成 | 设备成本中心专业发布预览及其准备链，须核该步完整 Owner 输出。WP11-39 拥有成本吸收费率，原 CM05 未进入其费率写入或 WP11-04 的消费。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| CM03 | FM07。静态和当前专业依据完备后才SUBMITTED。 | 未完成 | 设备成本中心专业发布预览及其准备链，须核该步完整 Owner 输出。WP11-39 拥有成本吸收费率，原 CM05 未进入其费率写入或 WP11-04 的消费。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| CM3W2L | FM03。另一Reviewer独立FM03查询得到RootId，再读FM28真实当前Proposal。草稿无Release也可列出。 | 未完成 | 设备成本中心专业发布预览及其准备链，须核该步完整 Owner 输出。WP11-39 拥有成本吸收费率，原 CM05 未进入其费率写入或 WP11-04 的消费。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| CM3W2 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头。不依赖fixture私有索引。 | 未完成 | 设备成本中心专业发布预览及其准备链，须核该步完整 Owner 输出。WP11-39 拥有成本吸收费率，原 CM05 未进入其费率写入或 WP11-04 的消费。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| CM04 | FM08。不同真实principal复核。批准尚未生效。 | 未完成 | 设备成本中心专业发布预览及其准备链，须核该步完整 Owner 输出。WP11-39 拥有成本吸收费率，原 CM05 未进入其费率写入或 WP11-04 的消费。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| CM3W3 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头。不依赖fixture私有索引。 | 未完成 | 设备成本中心专业发布预览及其准备链，须核该步完整 Owner 输出。WP11-39 拥有成本吸收费率，原 CM05 未进入其费率写入或 WP11-04 的消费。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| CM05 | FM09。预览包含完整before/after。新ReleaseRef尚未生产，以null候选占位，不当原件引用。 | 未完成 | 设备成本中心专业发布预览及其准备链，须核该步完整 Owner 输出。WP11-39 拥有成本吸收费率，原 CM05 未进入其费率写入或 WP11-04 的消费。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| NG07 | FM06。明确拒绝，Master/Timeline/UseReceipt零新业务效果。不以失败样例声称实际运行。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| BK09 | FM04。历史读取用安全VersionLocator及独立disclosureDecisionId。Secret原件/承诺/核验证据不对普通读者泄露。 | 未完成 | 在 EX03 跨 Owner 撤权、迟到或失源恢复序列逐步校验 BK09 的原信封。该步须由真实入口执行；源未齐时保留未运行。 | WP14-08 |
| EX01 | FM22A。固定有权完整1行集合，不含明文账号。snapshot变化不得继续当新当前。 | 未完成 | 在 EX03 跨 Owner 撤权、迟到或失源恢复序列逐步校验 EX01 的原信封。该步须由真实入口执行；源未齐时保留未运行。 | WP14-08 |
| EX02 | FM22B。实际完整CSV页、BOM/CRLF、mask，历史下载不改原值。 | 未完成 | 在 EX03 跨 Owner 撤权、迟到或失源恢复序列逐步校验 EX02 的原信封。该步须由真实入口执行；源未齐时保留未运行。 | WP14-08 |
| EX03 | FM22B。重复页也按当前权限。撤权后没有body泄露。 | 未完成 | 在 EX03 跨 Owner 撤权、迟到或失源恢复序列逐步校验 EX03 的原信封。该步须由真实入口执行；源未齐时保留未运行。 | WP14-08 |
| LG01 | FM24。源账号原文受限保存，普通检查遮罩/无权字段不以null冒已空。不能把本方账户绑定供应商账户。 | 未完成 | 需要旧资料 Owner 准确原件与绑定过程。 | WP11-04 |
| WR01 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头。不依赖fixture私有索引。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| WR02 | FM28。历史列表的真实ProposalId/revision可直接选中。EXACT不回当前另一Proposal，不授旧状态写。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| WR03 | FM28。新会话撤权或字段被遮罩时不返回Proposal/Decision或可穷举原件摘要。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| KA01 | FM01。空白页面独立Options，不借其他页面的预载数据。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| KA02 | FM05。完整草稿持久。Root仍SUSPENDED。银行Secret/核验原件为同准备链已暂存原件，公共Version只含承诺。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| KA02W | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头。不依赖fixture私有索引。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| KA02R | FM06。activate改变即ProposalRevision推进和既有批准清除。内容不变可复用Version，批准主体仍变。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| KA3W1 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头。不依赖fixture私有索引。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| KA03 | FM07。静态和当前专业依据完备后才SUBMITTED。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| KA3W2L | FM03。另一Reviewer独立FM03查询得到RootId，再读FM28真实当前Proposal。草稿无Release也可列出。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| KA3W2 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头。不依赖fixture私有索引。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| KA04 | FM08。不同真实principal复核。批准尚未生效。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| KA3W3 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头。不依赖fixture私有索引。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| KA05 | FM09。预览包含完整before/after。新ReleaseRef尚未生产，以null候选占位，不当原件引用。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| KA06 | FM10。Source/Decision→Release→Timeline→Command同Uow，单一commit。原版本/时间线保留。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| KA07 | FM09。明确拒绝，Master/Timeline/UseReceipt零新业务效果。不以失败样例声称实际运行。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| KA08 | FM09。明确拒绝，Master/Timeline/UseReceipt零新业务效果。不以失败样例声称实际运行。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| QR02 | FM21B。来源已rev5，只重披露SourceCut时点观察。currentEligibility恒UNPROVEN。 | 未完成 | 在 QR03 跨 Owner 撤权、迟到或失源恢复序列逐步校验 QR02 的原信封。该步须由真实入口执行；源未齐时保留未运行。 | WP14-08 |
| QR03 | FM21B。外域离线也只披露既有历史观察。不得补当前许可。 | 未完成 | 在 QR03 跨 Owner 撤权、迟到或失源恢复序列逐步校验 QR03 的原信封。该步须由真实入口执行；源未齐时保留未运行。 | WP14-08 |
| IR01 | REQUIRED_CONSUMER_INTENT_READ。同一个已暂存Ref改变准确请求值，逐字subject比较拒绝。不能靠各Master本身合法放行。 | 未完成 | 原消费者外层意图、采用与结果 | WP11-04 |
| IR02 | REQUIRED_CONSUMER_INTENT_READ。同一个已暂存Ref改变准确请求值，逐字subject比较拒绝。不能靠各Master本身合法放行。 | 未完成 | 原消费者外层意图、采用与结果 | WP11-04 |
| IR03 | REQUIRED_CONSUMER_INTENT_READ。同一个已暂存Ref改变准确请求值，逐字subject比较拒绝。不能靠各Master本身合法放行。 | 未完成 | 原消费者外层意图、采用与结果 | WP11-04 |
| IR04 | REQUIRED_CONSUMER_INTENT_READ。即使databaseBinding字符串相同，同一DbContext/另一个事务不能读成同Uow暂存证明。 | 未完成 | 原消费者外层意图、采用与结果 | WP11-04 |
| IR05 | REQUIRED_CONSUMER_INTENT_READ。即使databaseBinding字符串相同，同一DbContext/另一个事务不能读成同Uow暂存证明。 | 未完成 | 原消费者外层意图、采用与结果 | WP11-04 |
| IR06 | REQUIRED_RESOURCE_PROOF_CHECK。完整计划包含Machine和父Organization。故意缺Machine门，不能产生正向UseReceipt。 | 未完成 | 原消费者外层意图、采用与结果 | WP11-04 |
| PR01 | FM04。布尔值遮罩同时不返回原Version/Root/Timeline/Control摘要。locator是独立随机映射，不能确认false/true候选。 | 未完成 | PR01 是 PR05 的实际前驱。按原输入逐字段核对财务主数据的公开输出，再由同事务消费或历史回执反查引用。 | WP11-04 |
| PR02 | DOCUMENT_HASH_ORACLE_CHECK。两个候选摘要都无法与人类响应任何源摘要比较。完整DEMO原件仅给设计审阅，不代表普通HTTP披露。 | 未完成 | 用 PR01 的原历史投影对两个候选计算等价检查，是 PR05 历史回执字段披露的同一读权反例。 | WP11-04 |
| PR03A | FM03。普通Reader从安全列表取得精确locator，再读字段投影。 | 未完成 | Main FIN-MASTER 的 FM03/FM04 精确 locator 与递归字段展示。与下游使用证明的读取合同不同，须比对原字段、隐藏引用及同形拒绝。 | 建议新补充卡（Main FIN-MASTER 字段披露与安全定位） |
| PR03 | FM04。FieldValue内部SourceRef也受递归原件披露门，不把隐藏机器证据hash透传。 | 未完成 | Main FIN-MASTER 的 FM03/FM04 精确 locator 与递归字段展示。与下游使用证明的读取合同不同，须比对原字段、隐藏引用及同形拒绝。 | 建议新补充卡（Main FIN-MASTER 字段披露与安全定位） |
| PR04 | FM17。仍有history权但requirePartner被遮罩，整份原CommandReceipt的hash/嵌套Ref也隐去。原持久Receipt不改。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| PR05 | FM18。历史回执完整Ref闭包不具备当前披露权即安全整拒，不附原receiptRef。 | 未完成 | 原消费者外层意图、采用与结果 | WP11-04 |
| PR06 | FM04。错root/跨Scope/错Actor/随机token都统一不可见。不能只按VersionId忽略绑定。 | 未完成 | Main FIN-MASTER 的 FM03/FM04 精确 locator 与递归字段展示。与下游使用证明的读取合同不同，须比对原字段、隐藏引用及同形拒绝。 | 建议新补充卡（Main FIN-MASTER 字段披露与安全定位） |
| RS01 | FM12。新真实暂停。原暂停命令Receipt只保此时旧TimelineRef，后继发布不会改它。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| RS02W | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头。不依赖fixture私有索引。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| RS02 | FM06。实际FM28前驱给全头。后继独立Proposal/Version，activate=false，不借发布恢复。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| GL30W1 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头。不依赖fixture私有索引。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| GL30 | FM07。静态和当前专业依据完备后才SUBMITTED。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| GL30W2L | FM03。另一Reviewer独立FM03查询得到RootId，再读FM28真实当前Proposal。草稿无Release也可列出。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| GL30W2 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头。不依赖fixture私有索引。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| GL31 | FM08。不同真实principal复核。批准尚未生效。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| GL30W3 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头。不依赖fixture私有索引。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| GL32 | FM09。预览包含完整before/after。新ReleaseRef尚未生产，以null候选占位，不当原件引用。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| GL33 | FM10。Source/Decision→Release→Timeline→Command同Uow，单一commit。原版本/时间线保留。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| RS03 | FM17。当前有权查询原暂停成功回执，仍然返回旧TimelineRef。不把历史回执改成新Timeline。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| RS04L | FM03。另一Reviewer独立FM03查询得到RootId，再读FM28真实当前Proposal。草稿无Release也可列出。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| RS04 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头。不依赖fixture私有索引。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| RS04S | FM08。明确拒绝，Master/Timeline/UseReceipt零新业务效果。不以失败样例声称实际运行。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| RS05 | FM08。RESTORE Subject的timelineRef逐字来自另一Reviewer自己的FM28响应，不能使用fixture私有索引或旧暂停回执。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| RS06 | FM13。真实新Timeline2、当前Control5及已批准RESTORE共同重核，控制6启用。旧Timeline/暂停回执仍保真。 | 基线已验 | 沿用 WP11-02 合并版登记。 | — |
| BR01 | REQUIRED_BP_IDENTITY_READ。同一BP当前身份范围经过真实Owner只读桥给出合法大于2^53的控制版本字符串。节点/边原版本仍准确。 | 未完成 | 由 Main 财务专业发布 Owner 联合 ERP 身份源验证准确高位控制版本、核验原件及发布回执。BR04 是 FM17 发布结果，WP11-04 的 FM18 消费回执和 WP11-20 的出款均不包含该结果。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| BR02 | REQUIRED_BANK_VERIFICATION_CURRENT。原有权专业Owner新事实恢复同一准确Secret/主体/币种核验。完整原件，演示仍不是真实银行核验。 | 未完成 | 由 Main 财务专业发布 Owner 联合 ERP 身份源验证准确高位控制版本、核验原件及发布回执。BR04 是 FM17 发布结果，WP11-04 的 FM18 消费回执和 WP11-20 的出款均不包含该结果。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| BR03W | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头。不依赖fixture私有索引。 | 未完成 | 由 Main 财务专业发布 Owner 联合 ERP 身份源验证准确高位控制版本、核验原件及发布回执。BR04 是 FM17 发布结果，WP11-04 的 FM18 消费回执和 WP11-20 的出款均不包含该结果。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| BR03 | FM06。实际FM28前驱给全头。后继独立Proposal/Version，activate=false，不借发布恢复。 | 未完成 | 由 Main 财务专业发布 Owner 联合 ERP 身份源验证准确高位控制版本、核验原件及发布回执。BR04 是 FM17 发布结果，WP11-04 的 FM18 消费回执和 WP11-20 的出款均不包含该结果。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| BK40W1 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头。不依赖fixture私有索引。 | 未完成 | 由 Main 财务专业发布 Owner 联合 ERP 身份源验证准确高位控制版本、核验原件及发布回执。BR04 是 FM17 发布结果，WP11-04 的 FM18 消费回执和 WP11-20 的出款均不包含该结果。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| BK40 | FM07。静态和当前专业依据完备后才SUBMITTED。 | 未完成 | 由 Main 财务专业发布 Owner 联合 ERP 身份源验证准确高位控制版本、核验原件及发布回执。BR04 是 FM17 发布结果，WP11-04 的 FM18 消费回执和 WP11-20 的出款均不包含该结果。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| BK40W2L | FM03。另一Reviewer独立FM03查询得到RootId，再读FM28真实当前Proposal。草稿无Release也可列出。 | 未完成 | 由 Main 财务专业发布 Owner 联合 ERP 身份源验证准确高位控制版本、核验原件及发布回执。BR04 是 FM17 发布结果，WP11-04 的 FM18 消费回执和 WP11-20 的出款均不包含该结果。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| BK40W2 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头。不依赖fixture私有索引。 | 未完成 | 由 Main 财务专业发布 Owner 联合 ERP 身份源验证准确高位控制版本、核验原件及发布回执。BR04 是 FM17 发布结果，WP11-04 的 FM18 消费回执和 WP11-20 的出款均不包含该结果。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| BK41 | FM08。不同真实principal复核。批准尚未生效。 | 未完成 | 由 Main 财务专业发布 Owner 联合 ERP 身份源验证准确高位控制版本、核验原件及发布回执。BR04 是 FM17 发布结果，WP11-04 的 FM18 消费回执和 WP11-20 的出款均不包含该结果。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| BK40W3 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头。不依赖fixture私有索引。 | 未完成 | 由 Main 财务专业发布 Owner 联合 ERP 身份源验证准确高位控制版本、核验原件及发布回执。BR04 是 FM17 发布结果，WP11-04 的 FM18 消费回执和 WP11-20 的出款均不包含该结果。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| BK42 | FM09。预览包含完整before/after。新ReleaseRef尚未生产，以null候选占位，不当原件引用。 | 未完成 | 由 Main 财务专业发布 Owner 联合 ERP 身份源验证准确高位控制版本、核验原件及发布回执。BR04 是 FM17 发布结果，WP11-04 的 FM18 消费回执和 WP11-20 的出款均不包含该结果。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| BK43 | FM10。Source/Decision→Release→Timeline→Command同Uow，单一commit。原版本/时间线保留。 | 未完成 | 由 Main 财务专业发布 Owner 联合 ERP 身份源验证准确高位控制版本、核验原件及发布回执。BR04 是 FM17 发布结果，WP11-04 的 FM18 消费回执和 WP11-20 的出款均不包含该结果。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |
| BR04 | FM17。原成功发布回执仍精确指含高位BP控制版本的预览。没有转换、截断或省为null。 | 未完成 | 由 Main 财务专业发布 Owner 联合 ERP 身份源验证准确高位控制版本、核验原件及发布回执。BR04 是 FM17 发布结果，WP11-04 的 FM18 消费回执和 WP11-20 的出款均不包含该结果。 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收） |

WP11-03 READY-FOR-REVIEW
