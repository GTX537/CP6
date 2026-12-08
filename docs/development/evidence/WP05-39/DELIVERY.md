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

## R1 上游生效版本使用同一已提交切点

复核候选 `55ecad56db6b76d701e34eede453e845969275f9` 时，同一事务暂存上游撤回，替代目录仍为 v1，配置生效头却随未提交写入改变，导致 `UNKNOWN / CURRENT_SOURCE_UNPROVEN`。`ResolveOwned` 现在将替代目录、选择和上游版本判定绑定到同一个 `pg_current_snapshot()`。业务读取按 `pg_visible_in_snapshot` 过滤，并排除本事务顶层 XID。当前权限和字段披露继续由原 Owner 读门、最终授权围栏及原键恢复路径处理。[复核原件](<D:/CP6-test-artifacts/WP05-39/coord-verify-20261208T035355Z/RECEIPT.md>)

在本卡迁移 `20261208021500_ConfigurationSubstitutionsV1` 上补录上游原件的顶层写事务。迁移前已存在的原件视为早于切点，原文和摘要保持原值。新插入的版本、审批和定案原件在同事务由触发器登记写者，保存点回滚一并撤销。表沿用原 Owner ACL，新函数没有非 Owner 直授。Core 审查目录相对 `4e8d8139` 只增加本卡的登记、函数及触发器，Identity 依赖目录等价。[目录增量](<D:/CP6-test-artifacts/WP05-39/rework-r1-20261208T044348Z/catalog-delta.json>)

| 共用读取文件 | 增加切点读取的必要性与兼容证据 |
| --- | --- |
| `ConfigurationRuleStoreV1.cs`、`ConfigurationRuleOwnerV1.cs` | 暂存撤回或晚到提交需要从切点内的批准／撤回版本确定生效头。原查询、命令、错误码及版本原文沿用。以 WP05-10 既有配置组、旧调用方实际回归和 H1 CFG 探针复验。 |
| `EngineeringBomStoreV1.cs`、`EngineeringBomMaterialStoreV1.cs`、`EngineeringBomOwnerV1.Sources.cs`、`EngineeringBomOwnerV1.MaterialSources.cs`、`EngineeringBomOwnerV1.Substitution.cs` | BOM 原批准和后继批准窗口走相同切点。复用原专业依据核对和材料审批所用的计算，发布、BOM 审批、工单固定和原材料回读沿用原入口。以 WP05-09／WP05-10 既有 BOM 组和 H1 后继审批探针复验。 |
| `PhysicalSiteIdentityReaderV1.cs`、`BusinessPartnerIdentityOwnerV1.cs`、`CommercialProductIdentityReader.cs` | 从原身份版本核对切点内的 Site 启用、客户资格和材料在用情况。继续核授权、租户和来源完整性。客户切点读在终检重新核当前读权，旧资料写入仍用原版本比较。以 H1 三类身份头、H2 当前撤权及既有工程读取复验。 |
| `CommercialProductUnitOwnerV1.cs`、`UomProfileStoreV1.cs`、`UomProfileStoreV1.Product.cs`、`OperationalCatalogueEvidenceAdapter.cs` | 材料单位绑定和转换必须与获准材料原件从同一切点重核。原生单位公式、精度和调用权限沿用。以 H1 单位停用及重绑、原精确套件及 WP05-09 组复验。 |
| `EngineeringProductMappingService.cs`、`EngineeringProductMappingService.Applicability.cs`、`EngineeringProductStoreV1.cs`、`EngineeringProductStoreV1.Mapping.cs`、`EngineeringRevisionStoreV1.cs`、`EngineeringBaselineTechnicalSourcesV1.cs`、`EngineeringRoutingStoreV1.cs`、`EngineeringRoutingOwnerV1.cs`、`EngineeringRoutingOwnerV1.Sources.cs`、`EngineeringRoutingOwnerV1.Evidence.cs` | CFG 和 BOM 依据还会经原 Owner 核产品、映射、工程修订、工艺路线和路线单位的版本。该消费路径传递切点，原 Owner 写入及普通读取仍走原分支。以本卡既有真实工程来源、WP05-09／WP05-10 和权限回归复验。 |

AC-PLM-PG04-A094 的复现条件是无获准优先关系的互斥规则重叠。用例选择首项后断言冲突仍在、没有采用项、候选证据和后续 REL 检查保留。[原 AC 和用例映射](AC.md)

### 已提交切点的红绿证据

| 探针 | 返工前 55ecad56 | R1 |
| --- | --- | --- |
| `Wp0539_H1_resolve_uses_committed_configuration_during_withdrawal` | 暂存撤回即 `UNKNOWN / CURRENT_SOURCE_UNPROVEN`，目录仍为 v1。 | 暂存及回滚后均 MATCH，提交撤回后 `UNKNOWN / CURRENT_SOURCE_UNPROVEN`。 |
| `Wp0539_H1_resolve_cut_ignores_configuration_committed_after_capture` | 第二连接在固定切点后提交撤回，旧切点也变为 UNKNOWN。 | 旧切点仍 MATCH，新切点见撤回并返回 UNKNOWN。 |
| `Wp0539_H1_resolve_uses_committed_bom_material_approval` | 暂存同窗后继批准即 `UNKNOWN / APPLICABILITY_UNPROVEN`。 | 暂存及回滚后均 MATCH，提交后继批准后 UNKNOWN。 |
| `Wp0539_H1_resolve_uses_committed_site_head` | 暂存 Site 停用即 `UNKNOWN / CURRENT_SOURCE_UNPROVEN`。 | 暂存及回滚后均 MATCH，提交后 UNKNOWN。 |
| `Wp0539_H1_resolve_uses_committed_customer_head` | 保存点回滚后最终业务头比较返回 412 `BUSINESS_PARTNER_IDENTITY_CHANGED`。 | 暂存及回滚后均 MATCH，提交资格变化后 UNKNOWN，当前权限仍经过终检。 |
| `Wp0539_H1_resolve_uses_committed_material_head` | 暂存材料作废即 `UNKNOWN / CURRENT_SOURCE_UNPROVEN`。 | 暂存及回滚后均 MATCH，提交后 UNKNOWN。 |
| `Wp0539_H1_resolve_uses_committed_material_unit_profile` | 暂存单位停用即 `UNKNOWN / APPLICABILITY_UNPROVEN`。 | 暂存及回滚后均 MATCH，提交后 UNKNOWN。 |
| `Wp0539_H1_resolve_uses_committed_material_unit_binding` | 暂存重绑即 `UNKNOWN / APPLICABILITY_UNPROVEN`。 | 暂存及回滚后均 MATCH，提交后 UNKNOWN。 |

六条主探针红态 TRX SHA-256 为 `83231406a639aa50a570de09192cafabae4c645b27a9ab48040fe8635f94a0f3`。两条单位探针在 55ecad56 源码副本执行，红态 TRX SHA-256 为 `5c7924cb97a6aa8eb911db2a9e00caae89588bdddfad17f4b07c0096e97ae162`。最终替代组 23／23 通过，TRX SHA-256 为 `fc410e1a875398a502004c964a84d4f0bda1fd8e2a1abfbcb75a6ff42f8781cc`。[主探针红态](<D:/CP6-test-artifacts/WP05-39/rework-r1-20261208T044348Z/sources-red/tests.trx>) · [单位探针红态](<D:/CP6-test-artifacts/WP05-39/rework-r1-20261208T044348Z/units-red/tests.trx>) · [替代组绿态](<D:/CP6-test-artifacts/WP05-39/rework-r1-20261208T044348Z/final-substitution/tests.trx>)

### 定向验收与交接

| 分组 | 通过／执行 | TRX SHA-256 |
| --- | ---: | --- |
| 配置替代 PostgreSQL 与单元用例 | 23／23 | `fc410e1a875398a502004c964a84d4f0bda1fd8e2a1abfbcb75a6ff42f8781cc` |
| WP05-09／WP05-10 工程 BOM 与配置 | 53／53 | `b2c5f5db8fd556a20c5b1164d620750ec54296557f7a2a20ab10e3dba398960d` |
| 权限反射与种子 | 135／135 | `de67c12bbcc38efa25c6279482203444a8a7470f2645cd944c2d30e49f2825f4` |
| PostgreSQL 前滚迁移 | 10／10 | `3122d2aa51d514e66430d8515ce889f17b43b991b628876bafd5c582e4660` |
| IdentityDirectory Core 目录守卫 | 5／5 | `36357230686c9a8be5e74863ee75270a6ee938b30808fdffae9f536001a95cfe` |

五组共 226 项通过，零失败、零跳过。各组运行前以 `--list-tests` 对照独立复核中的固定端口组，本卡新加八条切点探针和一条 A094 用例。Core 生成器另计 1／1，TRX SHA-256 为 `2c2d4e0cdafe947f06f5edda80d2cb1446471ea33d9cc29610b00ebca3ab29d1`。前端的 15 项 Vitest 与类型检查沿用独立复核的同一前端源码。动态 HTTP 组按席位并行排除。正式业务原件、下游采用和真实环境验证仍由原 AC 表的对应任务承接。[验证汇总](<D:/CP6-test-artifacts/WP05-39/rework-r1-20261208T044348Z/validation-summary.json>) · [A–H 自查](SELFCHECK.md)

远端主线复核为 `4e8d8139`，本轮沿已含该主线的 `codex/wp05-39` 续办。七项直接前置均为 DONE，与 WP10-13 的登记互斥资源无交集。早期一次批量掩码回读的合计输出超过 20 KB，后续改为分段。提交、工作区与清理凭据见[返工回执](<D:/CP6-test-artifacts/WP05-39/rework-r1-20261208T044348Z/RECEIPT.md>)。

## 同 PR 台账登记与复核

- 产品候选 `71f5a728ad7f5e9b314834c21e5ffe82d0047357`，树 `35ccea0d163f3908375fbc49d2b9fcdf144ca188`。同分支台账登记见 [PR #1398](https://github.com/GTX537/CP6/pull/1398)。
- 首轮总控复核（Sol xhigh）裁定 **FAIL**。同事务暂存 CFG 撤回使解析读取当前生效头，触发 H1。R1 修正后定向 226 项通过，目录生成 1 项通过。 [首轮复核原件](<D:/CP6-test-artifacts/WP05-39/coord-verify-20261208T035355Z/RECEIPT.md>) · [R1 执行原件](<D:/CP6-test-artifacts/WP05-39/rework-r1-20261208T044348Z/>)
- R1 窄复核于 06:06Z 被 OpenAI 内容审核中断。总控接手执行并裁定 **PASS_WITH_NITS**。420 项中 417 通过，2 项迁移是基线 `4e8d8139` 同指纹失败，1 项总控探针在准备阶段构造无效。跨 Owner 既有组通过。 [接手原件](<D:/CP6-test-artifacts/WP05-39/r1-verify-20261208T055212Z/RECEIPT.md>)
- 合并 `main@89a59fe80352ce62faac933daab3e169ff139c05` 后重生成 Core 审查目录。相对新主线仅增加本卡迁移记录、1 个函数及 16 个触发器，逐对象与候选原增量一致。Identity 依赖基线的 Git blob SHA-256 为 `0155b8975907d4dd25a70e396a1e70e90552299aa16c2638a32480e504c338dd`，与生成文件逐字节相同。合并后定向 215/217 通过，2 失败、0 跳过。2 项迁移失败与 4e8d8139 基线同指纹，原样登记为失败。 Core 生成器另计 1/1。 [目录等价证据](<D:/CP6-test-artifacts/WP05-39/merge-ledger-20261208T084351Z/logs/catalog-equivalence.json>) · [验证摘要](<D:/CP6-test-artifacts/WP05-39/merge-ledger-20261208T084351Z/logs/test-summary.json>)

| 本次分组 | 通过／总数 | 失败 | TRX SHA-256 |
| --- | ---: | ---: | --- |
| Core 目录生成器 | 1／1 | 0 | `8a5aa418650b037c2e8f075ba38b9695c8b879fa7792a711e36ee37378f9b715` |
| Core 目录守卫 | 5／5 | 0 | `9a7089211dc9bcc71608c14d13672fd49ddcc20e8cf9add2d86f357fa28b2ac2` |
| 配置替代 | 23／23 | 0 | `7c2ebf1b52c5c492f15cbd7712326ac9ec192199bc10ae277d5ab576638b8b8f` |
| 入库回执协议 | 3／3 | 0 | `d9e27823978a352cf04d9d851825f3e1ebdad74e5f79cc17e21144513e78f059` |
| 迁移 | 16／18 | 2 | `e98a859c9cc0b4521b9b12b8f0d7cd4c46524929009313c629e2b11a250fec52` |
| 权限反射与种子 | 168／168 | 0 | `da6daac80aaec20be6a38df6a283e6f55faf85c0b9eb3a3d3213aed7b4d57862` |

- `Wp0512_upgrade_preserves_old_baseline_and_business_login_delegates_distinct_targets_without_issuing_permits` 的失败消息 SHA-256 为 `86470df9f7a4b7eb4f0ef2c2106489e26bf9814510c257775abf4d67cbc90657`。MAIN-HEALTH-06 第 108 项 UNPROVEN，WP05-12 逐对象 ACL 与函数权限复核。
- `Business_partner_identity_forward_migration_observes_existing_rows_once_without_role_grants` 的失败消息 SHA-256 为 `69266f568dc23fbeb20833f5e2c4e40e19dd720bddd99f137c639799f85139d9`。MAIN-HEALTH-06 第 47 项 UNPROVEN，WP04-38 审计现行动作目录及不自动授权。

### 上游写事务登记

R1 在以下 15 张上游原件表增加 `substitution_writer_xid xid8` 与 `substitution_source_writer` 的 BEFORE INSERT 触发器，函数为 `cp6_configuration_substitution_v1.record_source_writer()`。只登记写事务，旧业务原文和原 Owner ACL 保持原值。总控 NIT-1 核对的主线先例为 `20261103045000_PendingApproverResolutionsV2`。

- `cp6_business_partner_identity_v1.versions`、`cp6_configuration_rule_v1.versions`、`cp6_engineering_baseline_v1.baselines`。
- `cp6_engineering_bom_v1.material_approvals`、`cp6_engineering_bom_v1.versions`、`cp6_engineering_iteration_v1.versions`。
- `cp6_engineering_product_v1.mapping_versions`、`cp6_engineering_product_v1.versions`、`cp6_engineering_revision_v1.working_versions`。
- `cp6_engineering_routing_v1.versions`、`cp6_iteration_review_v1.submissions`、`cp6_physical_site_identity_v1.versions`。
- `cp6_product_identity_v1.versions`、`cp6_uom_profile_v1.product_versions`、`cp6_uom_profile_v1.versions`。

### 有效时间与生效条件

以各轮 `launch.ps1` 至 `run.done` 记时。首轮 02:09:10Z–03:52:00Z 为 6,170 秒，R1 04:43:24Z–05:48:47Z 为 3,923 秒。本次从 08:42:37Z 至台账提交准备时点 09:10:08Z 为 1,651 秒（估计，以原件为准）。累计 11,744 秒，L 卡预算 28,800 秒，强制拆卡点 43,200 秒，缓冲 0 秒。复核耗时不计。

严格前置含拆分余卡，共 21 项，均为 DONE。远端采用按所属仓逐项核对。 [前置采用](<D:/CP6-test-artifacts/WP05-39/merge-ledger-20261208T084351Z/logs/prerequisite-adoption.txt>)

卡级 DONE 待 PR #1398 合入受保护的 main，且总控确认远端同时包含产品候选和本台账提交后生效。台账的 `remote_main_sha` 暂存待核包含的产品候选祖先。PLM-LIFE-01 的原 AC、下游实际采用及正式业务场景继续按 [原验收与剩余出口](AC.md) 联验。
