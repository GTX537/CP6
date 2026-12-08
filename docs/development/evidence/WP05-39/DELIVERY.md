# WP05-39 配置替代规则、方向性与有界解析

## 席位与范围

- Main 线 DEV-2，`CP6-EXEC`，本地分支 `codex/wp05-39`。开工远端 Main 为 `5ad320e9f8ae1c32286ec856762ce65f7b2ea2a2`。#1396 后任务分支快进到 `4e8d81390433e03753ac1f9d47a2b2b512e272f8`，按该基线重生成 Core 审查目录。
- 七项直接前置 S01-02、S02-00、WP02-10、WP02-13、WP05-09、WP05-10、WP10-47 以及递归前置和 WP02-13b 拆分余卡均在核实主线为 DONE。复用 WP05-09 已批准经营材料原件、WP05-10 准确发生位置和 Site 映射、WP10-47 原生 UOM source。
- 互斥资源为 `Main:engineering-lifecycle` 和 `CP6.Core/Services/Erp/ProductService.cs`。开工时 DEV-1 处理 WP10-04，收口复查时已转 WP10-13。两卡的登记互斥资源与本卡无重叠。WP10-13 在开发后期也更新了 Core 生成目录，目前这是两席位唯一同名改动路径。本卡在已含 WP10-04 的远端 Main 上只追加本卡对象。两卡中后合入的一卡须按届时已采用的 Main 重新生成目录。[席位差异原件](<D:/CP6-test-artifacts/WP05-39/exec-20261208T020953Z/seat-path-overlap.json>)
- 原卡来源全部核对。[PostgreSQL 基线](../../08-postgresql-baseline.md) · [固定实现评估](../../assessments/20261011/implementation-assessment.json) · [设计模块](../../../design-handbook/modules/PLM-LIFE-01.md) · [原验收目录](../../assessments/20261011/catalogs/engineering-oa.json) · [原任务定义和验收](../../task-plans/WP05.md#wp05-39)

## 实施与固定决定点

| 原范围 | 实际出口 |
| --- | --- |
| Required／Provided 准确版、发生位置、完整供给、单位比例和工程依据 | 目录逐项固定准确 CFG、需求 BOM、经营材料、UOM 与整个供给集合。专业批准须能在原 BOM Owner 回读。用原 UOM profile 的比例、基准、精度和包装约束计算每需求单位用量、损耗及总量。 |
| 方向、客户、Site、配置、活动、半开有效期、取整损耗和禁止范围 | 每个目录版本整体保存这些条件，强制规则重叠经审批点拒绝，禁止行对准确范围生效。原材料批准支持制造范围和精确取量。专业源没有可取整授权的场景继续拒绝发布该策略。 |
| 四态、明确选择和依赖 | 从 PostgreSQL 已提交目录解析。已知不匹配为 NO_MATCH，强制冲突或已过期选择为 CONFLICT，证据不足或缺显式选择为 UNKNOWN。MATCH 固定采用规则及全部本次依赖。页面展示组成、比例、损耗及后续条件。 |

| 原正反验收 | 对应证据 |
| --- | --- |
| B 替 A 获准，无隐式反向；整套和每单位用量可解释 | `Wp0539_native_direction_exact_kit_unit_history_and_old_work_order` 与 `Direction_complete_combination_and_loss_explain_consumption`。 |
| 多个可行备选要求显式选择、原规则及原选择可追 | `Wp0539_native_alternatives_choice_tag_binding_and_exact_half_open_windows` 与视图选择用例。 |
| 同名同价、默认 1:1、字符串顺序不能证明替代 | 使用按值比较的原角色、物料、发生位置及 UOM 依据。缺第二材料或未经证明的序列被阻止。见 `Wp0539_second_unproven_rule_rolls_back_publication_and_short_second_member_prevents_match` 与 `Scope_is_half_open_and_unproven_sequence_is_never_guessed`。 |
| MATCH 不授 REL 或商务许可；改规则保留旧工单材料 | 结果保留 REL、质量、商务和实际执行核对条件。历史目录、原解析、工单材料在前后分别回读。见套件与旧工单用例。 |

[逐条原 AC 与十二条直接依赖](AC.md) · [A–H 自查、回执匹配及读门对照](SELFCHECK.md)

## 可操作入口

现有工程选项规则页打开获准规则后可进入「配置替代规则」。API 根为 `/api/configuration-substitutions/owner-v1`，以下路径相对该根。写入继续通过 Main 的常规登录、CSRF、当前权限及最终授权围栏。

| 出口 | 合同 |
| --- | --- |
| GET scope、GET {id}?version=… | 查询本人范围及目录原件，可读明确历史版本，返回绑定根 UUID 与目录摘要的强标签。撤权和缺失同为 `RESOURCE_NOT_FOUND`。 |
| POST publications | CFG approve 和完整源 query。正文含 `operationId`、`configuration`、`expectedTag`、`rules`、`reason`。`ABSENT` 只在第一次发布使用。版本历史只追加。 |
| POST resolutions | CFG query 处理普通解析。传入 choice 时新决定需 CFG edit。已持久原键恢复仍按 query 复核。明确选择绑定准确目录版和规则 UUID，最终结果与审计共一事务。 |
| GET {id}/operations/{operation} | 当前原对象和全部原件读门。保留和同键同体回放一致的原结果。 |
| POST {id}/operations/{operation}/close | 正文含准确配置引用。确认没有提交时登记关闭原件，已提交时返回原结果。迟到提交遇到关闭原键后拒绝新写。 |

框架编程入口复用已验证的 PostgreSQL 同事务和授权检查。隔离环境只使用模拟对象。本轮制造技术兼容以已交付的原生 BOM 材料专业决定作依据，正式 VER／客户决策、非制造活动、批次顺序和取整授权的实际业务原件按 [剩余出口](AC.md#直接下游) 联验。

## 本地验证条件与证据

最终受测源码树（含测试）为 `891078f2760f7fc19e590fff4d2ff7199b824bcf`，最终基线树为 `5a7c84ddc3d3d232b35d836736f22c7a41746e2e`。.NET 证据来自 `7901168ae9d15f212963a7ee9471e4eeefd48a93`，两棵树之间只改动配置替代页面和前端编辑状态两个文件。.NET SDK 10.0.404、PostgreSQL 18.6、Node 20.19.0。脚本显式设置 DOTNET_ROOT，采用单构建进程并禁用构建服务器。PostgreSQL 使用 DEV-2 的 55471，HTTP 采用 55474–55479 范围中的空闲端口。运行先列用例，再运行受影响集。[验证脚本](<D:/CP6-test-artifacts/WP05-39/exec-20261208T020953Z/finalize.ps1>) · [完整开发差异](<D:/CP6-test-artifacts/WP05-39/exec-20261208T020953Z/review.patch>)

Core 目录按最新 Main #1396 重生成，逐对象差异为本卡 `catalogue_immutable` 触发器和迁移记录。Identity 依赖目录忽略行尾差异后与基线等价。生成器 1/1，TRX SHA-256 为 `14e26102d0f19bb060a8fc8885e9a5838a578c0588494063c3477a08aeb571d7`。[生成 TRX](<D:/CP6-test-artifacts/WP05-39/exec-20261208T020953Z/generate-main-1396/tests.trx>) · [目录差异](<D:/CP6-test-artifacts/WP05-39/exec-20261208T020953Z/catalogue-main-1396.diff>)

动态 HTTP 排除清单为 `IdentityDirectoryHttpPostgresTests` 4 项、`IdentityDirectoryConfiguredHttpPostgresTests` 1 项、`IdentityDirectoryConfiguredHttpMatrixTests` 7 项。未跑，原因：席位并行。已登记的原业务 UAT 和真实库前滚保留原证据状态。

开发期保留四态用例缺实现时的红态编译、首轮定向绿态及配置范围门红转绿。预审版 H2 的红态 TRX SHA-256 为 `952e4f2ba7e855865ce61720421e4d099148b91bdf90ca778caed34c8caa78bc`，实际查询一次，修正后实际零次。一次开发编译读到了不同步的 Core 构建产物，后续在稳定源码上整组重建复验。首次席位状态调用未先落盘，输出超过了卡内回读上限，后续状态均先落盘再摘要。[红态 TRX](<D:/CP6-test-artifacts/WP05-39/exec-20261208T020953Z/red-original-scope/tests.trx>)

| 分组 | 通过／执行 | 最终证据与 SHA-256 |
| --- | ---: | --- |
| 配置替代、锁、原键、前滚迁移和 H 探针 | 15／15 | `040dbb44ba06571a832e3f80b3783b30705a4f5e265a3d62f286dfa1db7e1926`。[TRX](<D:/CP6-test-artifacts/WP05-39/exec-20261208T020953Z/final-cfg/tests.trx>) |
| 工程 BOM、选项配置及其前滚 | 55／55 | `6db08d55b75c85a5688ede43b094c86c91f6bb33525f535db9df8d20130e0216`。[TRX](<D:/CP6-test-artifacts/WP05-39/exec-20261208T020953Z/final-engineering/tests.trx>) |
| ProductService 经营物料和原生 UOM | 24／24 | `fc1536510804f504f754033ee074f0248e3ae19f82eba45963bff6809629507f`。[TRX](<D:/CP6-test-artifacts/WP05-39/exec-20261208T020953Z/final-product-uom/tests.trx>) |
| 权限反射及种子 | 135／135 | `b784f5ab3dcb62f9845a2be4bd24dc62f0b20131c6b83038e49af3c0eaa437bf`。[TRX](<D:/CP6-test-artifacts/WP05-39/exec-20261208T020953Z/final-permissions/tests.trx>) |

身份目录初批 24 项成功沿用原记录。其余 34 项因集合共用进程配置的 PostgreSQL 目录而在夹具启动阶段失败。每组重新分配全新目录后只运行未完成的方法。首次单跑安装项发现缺少真实 CLI 的 apphost 路径，准备命令一度误用 `dotnet build --locked-mode`，随后用 `RestoreLockedMode` 锁定还原，实际 CLI 编译成功。所有配置、前置与编译记录均保留。[初批 TRX](<D:/CP6-test-artifacts/WP05-39/exec-20261208T020953Z/final-identity/tests.trx>) · [夹具恢复脚本](<D:/CP6-test-artifacts/WP05-39/exec-20261208T020953Z/run-identity-recovery.ps1>) · [CLI 构建和复验脚本](<D:/CP6-test-artifacts/WP05-39/exec-20261208T020953Z/run-install-cli.ps1>)

| 身份目录原件 | 最终采纳计数 | SHA-256 |
| --- | ---: | --- |
| 初批已完整执行的测试 | 24 | `225335858fca9942c5b007bddfd468dc11a67d72ec2ee02422206d9a63088002` |
| CRM 目录 | 11 | `71150c26fa0de38a1338010ae48e6388b1a1b8ed415057c5bcf4ef2160898b0f` |
| 目录业务函数 | 2 | `1e55a1a5b809a2d83d6e22490cae17eb4712451d685bcd91155685aaa008416e` |
| Core 目录和实际 ACL | 5 | `1a1450d6d44a9f6bb94e72ca32eb9f78df79f1d465d0c6b28d2f01e615fb4ab7` |
| 安装原键恢复 | 1 | `03a6aed3cfc614c5ea97465abb9039805bb052363e02604242a63cd64c311986` |
| 共享集合目录读取和安装控制 | 14 | `3b5f41e705251375b503e0015f6dcb9f107b248c419488ca4309f0fa6f95e0be` |
| 真实 CLI 安装和只读检查 | 1 | `a76932823b234dbe9104ed8a1caeb56934cff7c3303b4d11968d26036879ae1d`。[TRX](<D:/CP6-test-artifacts/WP05-39/exec-20261208T020953Z/identity-recheck-install-cli/tests.trx>) |

身份目录共 58 项通过。上述 .NET 五组按测试名称和类去重，共 287 项通过、最终零失败、零跳过。另有目录生成器运行一次，不重复计入。原批的准备失败和首轮未接入 CLI 的失败保留在原 TRX。[去重结果](<D:/CP6-test-artifacts/WP05-39/exec-20261208T020953Z/deduplicated-results.json>)

首轮前端 14／15。载入规则替换草稿时，旧操作键已作废，旧重试提示仍在显示。改为同时清空旧提示后，新增与既有视图 Vitest 15／15，零失败、零跳过。`vue-tsc --build --force` 和 Vite 构建退出码均为 0。最终 Vitest JSON SHA-256 为 `c1611e16abfb8bb59f367a62f1e075eb3e99eaf75107aa76910a6fee44f717cd`，Vite 构建日志为 `c5f2bd6caa5b53ac0f7c3618c2d391f4ff3623115c7c8d8b9115f13111d34d53`。[首次结果](<D:/CP6-test-artifacts/WP05-39/exec-20261208T020953Z/final-web/vitest.json>) · [最终前端退出码](<D:/CP6-test-artifacts/WP05-39/exec-20261208T020953Z/final-web-recheck/done.json>)

## 主线对照与集中自查

| 校对 | 候选结论 |
| --- | --- |
| 主线 #1396 的迁移及 Core 审查目录 | 以最新数据库原件重新生成。只有 WP05-39 的表触发器和迁移历史变化。现有目录约束、所有者与 ACL 对照用例通过。 |
| [MAIN-HEALTH-06](<D:/CP6-test-artifacts/MAIN-HEALTH-06/DELIVERY.md>) 及卡列出的已知失败 | 按历史故障和受影响筛选对照。本次候选没有用已知失败抵销门禁。当前 Main 的配置规则前滚用例在候选通过，沿用原场景断言。 |
| 共用 `Program.cs` | 常规请求入口需要注册独立 CFG 服务。本卡只追加一个 scoped 服务，保留原 Owner 注册与顺序，既有工程入口、经营物料读写、配置规则和权限组均通过。 |
| 共用 `ConfigurationRulesView.vue` 和 `identity.ts` | 现有获准配置规则页按需打开替代面板。登录身份变化走既有清理入口，仅额外清理该身份的替代草稿记录。前端既有配置规则用例纳入复验。 |
| 共用 Core 审查目录与 `ProductService.cs` | 审查目录变动与新版对象一致。原产品服务和既有测试断言保留原文件。通过经营物料和原 UOM 回归核对复用。 |
| 最新基线的完整差异 | 核对规格、准确原件、审批、并发、未知提交、权限、租户、迁移、敏感信息及范围。修正原键读门和旧草稿重试提示后复看受影响路径。[目录及 HTTP 恢复自查](SELFCHECK.md) |

## 交付边界

变更共 22 个文件，包含 CFG 替代合同及服务、PostgreSQL Core 迁移与审查目录、Web API 注册和控制器、配置规则页面及编辑状态、三份测试文件、三份交付文档。[完整改动文件清单](<D:/CP6-test-artifacts/WP05-39/exec-20261208T020953Z/changed-files.tsv>)

本卡提交留在 DEV-2 的 `codex/wp05-39`。派工指定由总控接续复核、推送和 PR，席位保持 active。台账和实际业务环境的采用仍待对应授权和核验。验证完成后删除本卡编译、前端构建和隔离 PostgreSQL 在内的 47 个临时目录，复核 55471–55479 无监听且无本卡验证进程。[清理凭据](<D:/CP6-test-artifacts/WP05-39/exec-20261208T020953Z/cleanup-complete.json>)
