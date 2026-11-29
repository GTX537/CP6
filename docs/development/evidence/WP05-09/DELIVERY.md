# WP05-09 版本化 BOM、材料替代与有效性

首轮产品为 `37ea2b13`。本次返工结果见 [R1 返工验证与回执](#r1-返工验证与回执)。

## 首轮开工记录

基线为 `a09f9e272880963bba7a1e20ce88ff22d93d5273`，远端 main、跟踪引用及 DEV-1 起点一致。同卡远端分支和全部状态 PR 均为空。DEV-1 在 2026-11-28T22:28:06.601911Z 登记为 CP6-EXEC 的 `codex/wp05-09`。工作区起始干净，DEV-2 当前卡 WP03-26 的定义与本卡四项互斥资源交集为空。

直接前置 S01-02、S02-00、WP02-10、WP02-13、WP05-03、WP05-08、WP10-47 均已完成。递归核对还包括 S01-01、S01-07、S01-09、WP02-01、WP02-02、WP02-03、WP02-07、WP02-13b、WP04-33、WP05-02、WP05-04、WP08-16，台账 19 项均为 DONE。

原卡要求从 ProductMaterial 保留稳定位置、版本、精确数量与损耗、单位换算来源、配置和替代条件，独立适配经营材料，提供维护、比较、where-used、当前授权、原命令和 CAS。正例为同料双位置、精度与单位往返和后继有效性只影响合格新引用。反例为未知换算、旧列截断、未批准替代及范围外使用。原目标另含 115 条原 AC 与多产出修订，涉及制造映射、配置裁决、冻结、现场执行、库存与后继采用。

## 实现前固定的不变量与对外出口

1. 位置由租户、BOM、版本、Occurrence 标识。同材料不同位置逐一保存；比较、引用与批准都包含准确版本。经营旧行保留原件。
2. 数量和损耗以十进制原文传递。在同一事务核对经营材料版本、材料单位绑定、WP10-47 原单位、目标单位、基本单位和精确换算。缺失、不可表示、停用或歧义时禁止固定。
3. 替代有方向，批准绑定完整 BOM 原件、必需材料和完整提供集合。现场使用须同时符合已批准场所、客户、配置和半开时间窗。自由文本和部分套件不能授予资格。
4. 按原业务对象固定生产材料引用。新引用在资格决定点重检；按原键或工单回读已固定版本及材料证据。技术输入与实际生产、库存数量分别由各自 Owner 负责。
5. 草稿修改与专业批准区分动作，批准准确草稿版本并核 CAS。原键、输入指纹、版本、数据库并发令牌各自独立。业务、固定引用与原命令审计原子提交。
6. 所有披露含历史、比较、反查、原回执，均以当前可信租户、主体、动作、对象范围、字段目录及所有实际源的最终授权为准。PostgreSQL 40001 交给整笔事务重试；未知提交沿原键恢复。
7. 采购成品的 BOM 不适用必须取自同产品类别已批准的检查策略，后继冻结和使用保留原责任。

| 对外出口 | 决定点、权限与原命令 |
| --- | --- |
| BOM 页面及 commands 创建、修订 | BOM add/edit，准确工程修订、产品、经营映射和输入来源，原命令与版本/Etag。 |
| 材料批准 | BOM 当前对象及配置规则准确对象的专业 approve，原命令和原草稿 CAS。 |
| 工单材料固定与回读 | 工单范围及动作、BOM 与来源的当前读取；固定绑定工单原身份，原键恢复。 |
| BOM 列表、详情、历史、比较、where-used、工程组合内部读取 | 核每个实际披露的材料、单位、规则和映射；比较核两版，反查保留发生位置。 |
| 原命令查询、同键重放和关闭 | 核原主体、当前对象与所有来源。额度、命令、结果不因重试而重复。 |
| 原料选择、旧行预览、旧经营产品入口、技术包不适用检查 | 沿各原 Owner 接口与授权，核对受影响回归。 |

## 已落实的出口与决定点

页面使用现有 `/plm/engineering-bom`。以下 HTTP 路径相对 `/api/engineering-bom/owner-v1`。服务用会话的租户和主体，所有相关 Owner 的动作、字段目录、对象范围和提交前权限在同一 PostgreSQL 事务检查。HTTP 响应使用 `no-store`。

| 出口 | 输入、授权、原件与失败语义 |
| --- | --- |
| `POST commands` | CREATE 走 BOM add 和工程修订创建范围；REVISE 走 BOM edit，校验准确版本及 Etag。修改带材料范围的旧版前复核旧来源。保存位置、套件、适用规则和经营映射。原键重放核原输入。 |
| `GET /`、`GET {id}?version=…` | BOM query 及逐项来源授权。按实际版本披露草稿、缺项与历史原字节。 |
| `GET {id}/diff` | 分别读取并授权两版，比较整份适用范围以及每个稳定位置的原需与替代清单。 |
| `POST where-used` | 核查询材料准确版本、当前 BOM 范围及每项来源。给出命中的每个位置，同时支持原需料和替代成员的反查。 |
| `POST material-decisions` 的 APPROVE | BOM query/edit 与配置规则 approve。核工程修订、经营身份及场所映射、准确的现行 CFG、经营单位绑定和 WP10-47 原生换算。窗口重叠时明确列举所有受替换原批准，核其来源与专业权限。事务保存批准证据、操作回执及审计。 |
| `POST material-decisions` 的 PIN | BOM query 加工单 query/edit。锁内核真实工单的租户、身份、状态、经营产品、基地及客户，把显式确认的类型化选项同批准范围比较。按固定时点判断半开时间窗并在提交前复核，拒绝过期、适用后继、来源漂移及重复固定。 |
| `GET {id}/material-approval?version=…` | BOM query、确切 BOM 及所有实际引用来源。返回批准人、依据、逐位置原需与实际提供集合、单位绑定和准确转换关系。合规缺件返回空。 |
| `GET work-orders/{id}/materials` | 先核工单当前 query 及对象范围，再核已固定 BOM、被替换原件和转换来源。按固定原版返回数量、损耗、工单号和批准原件。 |
| `GET operations/{id}`、`POST operations/{id}/close`、同键重放 | 核原主体、合同及对象。对已提交材料决定复核原 BOM、原成员和实际工单读取权限。不同输入在授权后报冲突。未知键可按原协议关闭。浏览器按租户和主体保存恢复标识，并核决定类型、工单、版本和摘要。 |
| 工程组合读取与 WP10-47 单位换算 | 原工程修订及制造/BOM 组合读取会核新增字段的来源。目录查询仍经原 `ReadConversionAsync`；BOM 在同一事务复用其查询逻辑，核单位对象及当前字段授权。读操作无新命令。 |
| 页面维护和历史查阅 | 从已确认的经营/场所映射及工程修订选择准确配置，对一个位置录入完整套件，保存十进制原文。批准和固定各用独立动作。查看已固定工单时显示实际 BOM、位置和单位版本。 |

本卡以工单材料引用作为生产计划的技术输入。批准者明确绑定工程场所与工单基地代码。工单已有基地、客户、产品与状态由服务端读取，配置选项由获授权的工单操作者核对并随引用固定。现场投料、冻结和库存执行仍须各 Owner 的决定。采购成品继续使用已批准类别策略给出的 EBOM、MBOM 不适用依据。

前滚迁移 `20261128223000_EngineeringBomMaterialsV1` 在原 BOM schema 增加批准原件和工单材料引用两张只追加表。数据库按租户、BOM、版本关联批准，工单固定核真实租户、工单 ID 和原编号。迁移后现存 BOM 和 ProductMaterial 继续使用原版本及原操作键。迁移不推定历史批准。

## 本地候选与实际环境

开工依据为原派工卡、WP05 单卡定义和 ENG-BOM-01 设计模块。原单据与每份 Git 输入的摘要留作复核。[派工与输入摘要](<D:/CP6-test-artifacts/WP05-09/exec-20261128T223046Z/source-provenance.json>) · [原卡](../../task-plans/WP05.md#wp05-09) · [设计模块](../../../design-handbook/modules/ENG-BOM-01.md)

实现前草稿于 2026-11-28T22:30:46.4597408Z 固定，SHA-256 为 `acefbbf1af83c8498384ad494a9b0520855702af69fef1a18fd4f672f5e9d56e`。[当时的不变量与对外出口原件](<D:/CP6-test-artifacts/WP05-09/exec-20261128T223046Z/invariants-before-code.md>)

受测产品提交为 `37ea2b1308e0da37749eedfcd3ad4290c4650ad6`，树为 `714fad16f769a363399577d27946853cbc4fb9d4`。父提交为派工指定的 `a09f9e272880963bba7a1e20ce88ff22d93d5273`。报告追加提交只改变此 Markdown，最终提交、树和两树的非报告差异核对见外部回执。[最终交付回执](<D:/CP6-test-artifacts/WP05-09/exec-20261128T223046Z/RECEIPT.md>)

实际环境为 .NET SDK 10.0.404 Release、postgres (PostgreSQL) 18.6、Node.js v20.19.0。前端使用 Vue 3.5.32、Vitest 4.1.11、vue-tsc 3.2.6、Vite 8.1.5。还原使用锁定依赖，每一源码树的还原、构建与测试使用同一 C 盘 artifacts 路径。每组隔离 PostgreSQL 使用新建的 permission-consumption- 目录和回环 127.0.0.1:55443。业务数据及外部提供方为 SIMULATED，HTTP 用例经过实际 Program。[命令、环境与用例筛选](<D:/CP6-test-artifacts/WP05-09/exec-20261128T223046Z/final-plan.json>) · [候选程序集摘要](<D:/CP6-test-artifacts/WP05-09/exec-20261128T223046Z/candidate-assemblies.json>)

Release 构建为 0 个错误、249 条警告。该次输出中，本卡涉及文件的两条 EF1003 对应共同 Owner 已有的表锁语句。[构建原日志](<D:/CP6-test-artifacts/WP05-09/exec-20261128T223046Z/final-build/build.log>)

原目录的公开换算入口为 `POST /api/operational-catalogue/v1/unit-conversion`，按单位 query 与当前对象范围返回 KNOWN 或 UNKNOWN。该 POST 为读取查询，无写命令或恢复键。

### 卡内验收、不变量与实测

| 验收与不变量 | 用例与实测 |
| --- | --- |
| 同料双位置、方向、套件及反查 | `Wp0509_occurrences_loss_conversion_directional_kit_and_where_used_round_trip`，Passed。两个发生位置分别持有同一原需材料。右侧套件给出两个必需成员，原需及提供成员可按准确来源反查。 |
| 精度、单位批准、来源及损耗 | `Wp0509_occurrences_loss_conversion_directional_kit_and_where_used_round_trip`，Passed。PG 读回 23 位整数加 18 位小数的原用量，10/1 的核准单位换算及损耗保留 18 位小数。批准者、经营材料单位绑定、三项准确单位及换算来源均可追溯。 |
| 新旧引用、CAS、范围外拒绝 | `Wp0509_only_qualified_new_work_orders_adopt_successor_and_old_pin_remains_exact`，Passed。无批准时固定失败。重叠后继需明确取代。改右侧数量保留左侧和旧原文，合格新工单采用新版，旧工单及原回执保留原版。异产品、基地、客户和选项受阻。 |
| 时间窗与类型化配置 | `Wp0509_effective_time_is_half_open_and_options_use_exact_typed_values`，Passed。起点包含、终点排除。选项比较保留类型与精确值。 |
| 未来有效性、并发及原件只追加 | `Wp0509_future_window_keeps_old_eligible_and_concurrent_pins_choose_one_original`，Passed。已批准的未来版不提前排斥合格旧版。两连接固定同一工单仅一个原键成功。数据库拒绝覆盖批准及删除既有引用。 |
| 未知换算、待审替代及过期决定 | `Wp0509_unknown_conversion_and_unreviewed_substitution_never_create_approval`，Passed。无原生来源、维度不兼容和仅有自由文本的替代均不能获批。过期版本 CAS 被拒绝。 |
| 换算来源后继与旧固定 | `Wp0509_unit_successor_blocks_new_use_and_keeps_pinned_binding_ratio_and_original`，Passed。修改原单位比例后，新引用被拒绝。旧固定材料、原比例和原操作回执仍能按当下权限读取。 |
| 当前权限、真实 HTTP 与租户边界 | `Wp0509_http_professional_approval_work_order_action_and_revoked_original_disclosure`，Passed。专业批准授权、工单动作、源单位撤权、不同输入重放以及跨租户读取均有断言。历史、比较、原键与工单回读各自复核来源。 |
| 事务 40001 与同一原键 | `Wp0509_serialization_failure_after_write_retries_entire_decision_and_original_key_once`，Passed。批准和回执已写入未提交事务时，由 PostgreSQL 发出 40001。整笔重试，最终仅一份批准和一份原回执。 |
| 前滚迁移与 ProductMaterial 原件 | `Wp0509_forward_migration_preserves_original_bytes_command_grants_and_no_historical_approval`，Passed。从上一迁移切点建立真实旧经营行，比较 BOM 原字节、批准前状态、准确原命令与角色动作。撤销 query 后原回执受阻。 |
| 采购成品 BOM 不适用 | `Wp0509_purchased_BOM_exception_is_pinned_to_approved_category_policy`，Passed。实际技术包检查将 EBOM、MBOM 的不适用及理由指向准确已批准的产品类别策略。 |

### 最终候选验证原件

.NET 共 277 项，275 项通过。分组按准确方法去重，框架参数化用例分别计数。TRX 与 SHA-256 均属于本节注明的产品树，已有失败的一次基线对照单列。[逐项结果](<D:/CP6-test-artifacts/WP05-09/exec-20261128T223046Z/dotnet-summary.json>)

表中 final 组均使用产品树 `714fad16f769a363399577d27946853cbc4fb9d4`。标为 BASELINE 的后端组及前端 baseline-web 均使用指定主线树 `bf0e63fab20982559bcceff7b948ededcde0180c`。

| 组 | 通过/实测 | 判定 | TRX SHA-256 |
| --- | ---: | --- | --- |
| [bom](<D:/CP6-test-artifacts/WP05-09/exec-20261128T223046Z/final-bom/results.trx>) | 23/23 | PASS | `38fd1a02e7a554c759ed02ce82514e5575d128ffdb06972c0e66dace83159d6b` |
| [engineering](<D:/CP6-test-artifacts/WP05-09/exec-20261128T223046Z/final-engineering/results.trx>) | 23/23 | PASS | `05c3979c0dd5a4122ddaac87b2ce8bf1b6aa380ef65541b76c887352c023bed7` |
| [tc018](<D:/CP6-test-artifacts/WP05-09/exec-20261128T223046Z/final-tc018/results.trx>) | 1/1 | PASS | `e2455642cd7d8ce9ed61d5d3cbcab9ed25c921df57aeb8e361841ec96ca75086` |
| [source-freeze](<D:/CP6-test-artifacts/WP05-09/exec-20261128T223046Z/final-source-freeze/results.trx>) | 23/23 | PASS | `8fab25634618787efd651eff3bc9fa686f11f9f0d24be45cd9c062219dda975c` |
| [engineering-consumers](<D:/CP6-test-artifacts/WP05-09/exec-20261128T223046Z/final-engineering-consumers/results.trx>) | 27/27 | PASS | `b3ca44edf8a5f184d9cbb2f31ef9716c2e1fb192dbb395f7e636a29aba99a3e1` |
| [engineering-package](<D:/CP6-test-artifacts/WP05-09/exec-20261128T223046Z/final-engineering-package/results.trx>) | 9/9 | PASS | `48b53c6759ac1070045043baba03f70398fe08630499c7f00bb0548fbffa46ba` |
| [routing-resources](<D:/CP6-test-artifacts/WP05-09/exec-20261128T223046Z/final-routing-resources/results.trx>) | 52/52 | PASS | `12beb076922de167dec051185abee85b4ae9da4592653ffd51720f98b9628a99` |
| [routing](<D:/CP6-test-artifacts/WP05-09/exec-20261128T223046Z/final-routing/results.trx>) | 29/30 | PRE_EXISTING | `82a94b116d06bb35188d60d33acc0e80d297ce564376ef91629578fec38bc81f` |
| [configuration](<D:/CP6-test-artifacts/WP05-09/exec-20261128T223046Z/final-configuration/results.trx>) | 40/41 | PRE_EXISTING | `b205641e2a41186017ed98a16bf7f67166c40c53c694d2686a08e6a39c318f43` |
| [erp](<D:/CP6-test-artifacts/WP05-09/exec-20261128T223046Z/final-erp/results.trx>) | 22/22 | PASS | `57889dbb8c2b7683cf274839a045b1777f7025e05459257797f0bbf808284a44` |
| [catalogue](<D:/CP6-test-artifacts/WP05-09/exec-20261128T223046Z/final-catalogue/results.trx>) | 26/26 | PASS | `c0958fb101cedb9e7c99a7630b1ec98269a86f909d9f64cab1d45b49b757f57e` |
| [baseline-routing](<D:/CP6-test-artifacts/WP05-09/exec-20261128T223046Z/baseline-routing/results.trx>) | 29/30 | BASELINE | `1e5b20f2f61d0bc582979e50eff3bddce368101adac90bf4c1266c307b98492d` |
| [baseline-configuration](<D:/CP6-test-artifacts/WP05-09/exec-20261128T223046Z/baseline-configuration/results.trx>) | 0/1 | BASELINE | `2d91d32fe593e579d95041af1898be553d88b2e52b6a60bdc4512afd57f0bb55` |

TC018 在原定时限内通过。

`EngineeringRouting_legacy_preview_uses_actual_rows_keeps_decimal_originals_and_rejects_changed_import` 的全量原结果为失败。隔离库诊断为 `23505: duplicate key value violates unique constraint "PK_Sys_Menus"`。指定主线一次对照的判定为 PRE_EXISTING，原始计数保留失败。[SQLSTATE、测试位置和同轮原件](<D:/CP6-test-artifacts/WP05-09/exec-20261128T223046Z/backend-comparison.json>)

`ConfigurationRule_forward_migration_preserves_legacy_configuration_original_candidate_and_grants` 的全量原结果为失败。隔离库诊断为 `42703: column "AuditAtUtc" of relation "Sys_FieldAuditLogs" does not exist`。指定主线一次对照的判定为 PRE_EXISTING，原始计数保留失败。[SQLSTATE、测试位置和同轮原件](<D:/CP6-test-artifacts/WP05-09/exec-20261128T223046Z/backend-comparison.json>)

这两项出现在原派工预列失败之外。工艺组为复现共享菜单的初始化顺序，按原工艺组的一次相同筛选对照。配置迁移单独对照原失败方法，停在旧库准备阶段。[主线编译源逐项核验](<D:/CP6-test-artifacts/WP05-09/exec-20261128T223046Z/baseline-regression-source.json>) · [原候选计数](<D:/CP6-test-artifacts/WP05-09/exec-20261128T223046Z/dotnet-summary.json>) · [保留原计数的逐组归因](<D:/CP6-test-artifacts/WP05-09/exec-20261128T223046Z/dotnet-qualified.json>)

前端定向组件 11/11，全量 404 个测试文件，3575/3578 项通过，3 项断言失败、0 项跳过。判定 PRE_EXISTING。类型检查退出 0，Vite 生产构建退出 0。[强制类型检查](<D:/CP6-test-artifacts/WP05-09/exec-20261128T223046Z/final-web-full/vue-tsc-result.json>) · [构建身份和摘要](<D:/CP6-test-artifacts/WP05-09/exec-20261128T223046Z/final-web-full/release-identity.json>)

前端定向 Vitest JSON SHA-256 为 `bd20b444a951505a1de34242509957f7faa8fda75d84a139f020e9428b533fd9`。[JSON 原件](<D:/CP6-test-artifacts/WP05-09/exec-20261128T223046Z/final-web-focused/vitest.json>)

前端全量 Vitest JSON SHA-256 为 `b13b6512f83514fc4891d574796aa0924f360dbbbfec501a71e380de5dc51032`。[JSON 原件](<D:/CP6-test-artifacts/WP05-09/exec-20261128T223046Z/final-web-full/vitest.json>)

触发条件下的主线对照 Vitest JSON SHA-256 为 `cb4b7b818f9bcc9f538dbcc9d92ddb6d6fefcf962d9f4d00261187bb4bfb25ed`。[JSON 原件](<D:/CP6-test-artifacts/WP05-09/exec-20261128T223046Z/baseline-web/vitest.json>)

前端 `src/main.spec.ts`，PRE_EXISTING。两条启动权限预加载断言均观测到调用次数为 0。[同轮断言和诊断对照](<D:/CP6-test-artifacts/WP05-09/exec-20261128T223046Z/comparison.json>)

前端 `src/views/wms/StockQcOwner.spec.ts`，PRE_EXISTING。套件收集阶段失败，vue-i18n 模拟模块未导出 createI18n。[同轮断言和诊断对照](<D:/CP6-test-artifacts/WP05-09/exec-20261128T223046Z/comparison.json>)

前端 `src/views/space/__tests__/SpaceHomeView.spec.ts`，PRE_EXISTING。Space 首页启动时显示语言键，原断言期望已缓存的旧站点数量译文。[同轮断言和诊断对照](<D:/CP6-test-artifacts/WP05-09/exec-20261128T223046Z/comparison.json>)

开发期首批 4 个后端用例中有 3 个在准备经营映射后读取根产品时失败。该测试辅助读取器只注册了经营权限，改用同时注册工程与经营来源的读取器后，逐轮定向为 8/8、9/9、10/10。最后一次开发期页面定向 11/11。[首次定向原件](<D:/CP6-test-artifacts/WP05-09/exec-20261128T223046Z/probe2/results.trx>) · [最终开发期定向](<D:/CP6-test-artifacts/WP05-09/exec-20261128T223046Z/probe5/results.trx>)

开发期两次定向 Vitest 之后各运行了一次项目级 vue-tsc --build --force，两次退出均为 0，扩大了开发期仅做定向验证的范围。完整 .NET 回归、全量 Vitest 及 Vite 生产构建只在最终产品候选执行一轮。[开发期第一次类型检查](<D:/CP6-test-artifacts/WP05-09/exec-20261128T223046Z/probe-web1/vue-tsc-result.json>) · [开发期第二次类型检查](<D:/CP6-test-artifacts/WP05-09/exec-20261128T223046Z/probe-web2/vue-tsc-result.json>)

### 差异、席位与回收

相对指定基线的产品候选差异如下。交付提交的完整三点差异、逐文件清单及最终状态同时留在外部回执。[最终 git diff --stat origin/main...HEAD](<D:/CP6-test-artifacts/WP05-09/exec-20261128T223046Z/final-diff-stat.txt>) · [集中审查与受保护路径核对](<D:/CP6-test-artifacts/WP05-09/exec-20261128T223046Z/candidate-review.json>)

```text
 CP6.Core/Services/Integration/OperationsOwnerV1.cs |   9 +-
 CP6.Core/Services/Plm/EngineeringBomContractV1.cs  |   9 +-
 .../Plm/EngineeringBomMaterialContractV1.cs        |  29 ++
 .../Services/Plm/EngineeringBomMaterialStoreV1.cs  |  73 +++++
 .../Plm/EngineeringBomOwnerV1.MaterialSources.cs   | 112 +++++++
 .../Plm/EngineeringBomOwnerV1.Materials.cs         | 195 ++++++++++++
 .../Services/Plm/EngineeringBomOwnerV1.Sources.cs  |  33 ++-
 CP6.Core/Services/Plm/EngineeringBomOwnerV1.cs     |  13 +-
 CP6.Core/Services/Plm/EngineeringBomValuesV1.cs    |  30 ++
 .../Wms/OperationalCatalogueEvidenceAdapter.cs     |  50 ++--
 .../20261128223000_EngineeringBomMaterialsV1.cs    |  41 +++
 CP6.Tests/Erp/EngineeringBomPostgreSqlTests.cs     |   2 +-
 CP6.Tests/Erp/Wp0509BomMaterialsPostgreSqlTests.cs | 327 +++++++++++++++++++++
 .../Controllers/Plm/EngineeringBomController.cs    |   8 +
 cp6.web/src/api/plm/engineeringBom.ts              |  18 +-
 cp6.web/src/auth/engineeringBomRecovery.ts         |  20 +-
 cp6.web/src/views/plm/BomProvidedMaterials.vue     |  43 +++
 cp6.web/src/views/plm/EngineeringBomView.spec.ts   |  62 +++-
 cp6.web/src/views/plm/EngineeringBomView.vue       | 117 +++++++-
 docs/development/evidence/WP05-09/DELIVERY.md      |  50 ++++
 20 files changed, 1194 insertions(+), 47 deletions(-)
```

开工后的远端主线推进到 `30d9d86adbfa1472ea04b1bd60181830df7d4b4e`。远端变更和受测代码的交集见复核原件。派工定义、状态台账、FILE 提供者和两份 ERP 锁定文件均未变动。工作流静态检查覆盖主线及候选。[两侧工作流与依赖](<D:/CP6-test-artifacts/WP05-09/exec-20261128T223046Z/workflows-candidate.json>) · [交付前席位和资源](<D:/CP6-test-artifacts/WP05-09/exec-20261128T223046Z/before-receipt-gates.json>)

从 2026-11-28T22:24:52Z 起，至工件回收后核对累计 2 小时 12 分 55 秒。DEV-1 继续登记 CP6-EXEC 的 codex/wp05-09，状态 active，提交位于本地。远端任务分支和同卡 PR 均为空。最终 status --porcelain 原文及总时长在外部回执。

已回收本轮 C 盘临时根，17 个 PG 夹具均确认停机，回环端口监听 0，属于本轮的残留进程 0。原始测试、日志、命令及环境摘要保存在本轮 D 盘证据目录。真实库迁移、发布、部署和远端采用未执行。[夹具与进程回收](<D:/CP6-test-artifacts/WP05-09/exec-20261128T223046Z/cleanup.json>) · [日志原件及 SHA-256](<D:/CP6-test-artifacts/WP05-09/exec-20261128T223046Z/fixture-log-index.json>)

## 对应原 AC 的剩余出口

按指定主线的 ENG-BOM-01 目录逐项核对 115 个原场景。2 项有本轮完整合成证据，其余 113 项列明未运行部分及尚未完成的接续卡。下表按完整原场景登记，卡内局部覆盖见上方实测矩阵。[原断言全文、接续归属与理由](<D:/CP6-test-artifacts/WP05-09/exec-20261129T011238Z-r1/original-ac-inventory.json>)

| 原 AC | 原场景 | 本轮执行 | 剩余出口与归属 |
| --- | --- | --- | --- |
| `AC-CFG-001` | 工程与经营身份各自可追 | NOT_RUN（完整场景） | WP05-39 承担配置 Owner 验收，在配置上下文固定工程与经营双身份。WP05-10 接续制造视图采用和成员差异核对。 |
| `AC-CFG-002` | 同名对象不能自动合并 | NOT_RUN（完整场景） | WP05-39 承担配置 Owner 验收，验证同名对象不能自动合并。WP05-10 接续制造视图采用和成员差异核对。 |
| `AC-CFG-003` | 重复零件不同位置正确保留 | SIMULATED PASS | 对应本卡真实 EBOM 双位置读取及逐位置精确数量用例。 |
| `AC-CFG-004` | 循环结构不进入有效配置 | NOT_RUN（完整场景） | WP05-11、WP05-12。本卡验证循环形成缺项，完整技术包与冻结决定点仍待运行。 |
| `AC-CFG-005` | 工厂视图合理不同 | NOT_RUN（完整场景） | WP05-10。接续配置上下文及工厂制造映射，复验准确成员与差异。 |
| `AC-CFG-006` | 未解释缺行不能转换完成 | NOT_RUN（完整场景） | WP05-10。接续配置上下文及工厂制造映射，复验准确成员与差异。 |
| `AC-CFG-007` | 技术工艺与实际工艺分别追踪 | NOT_RUN（完整场景） | WP08-03、WP08-07。接续技术版与真实工单工序、实际报工的关联核对。 |
| `AC-CFG-008` | 新工艺不改旧WO历史 | NOT_RUN（完整场景） | WP08-03、WP08-07。接续技术版与真实工单工序、实际报工的关联核对。 |
| `AC-CFG-009` | 合法选项形成可追配置 | NOT_RUN（完整场景） | WP05-39。接续 CFG 全范围规则选项、匹配与冲突裁决。 |
| `AC-CFG-010` | 缺必选不默认补齐 | NOT_RUN（完整场景） | WP05-39。接续 CFG 全范围规则选项、匹配与冲突裁决。 |
| `AC-CFG-011` | 单向替代受限 | NOT_RUN（完整场景） | WP05-39。接续 CFG 全范围规则选项、匹配与冲突裁决。 |
| `AC-CFG-012` | 临时替代不改永久BOM | NOT_RUN（完整场景） | WP05-29、WP05-26。接续临时偏离与永久工程变更的独立决定。 |
| `AC-CFG-013` | 跨Site明确共存 | NOT_RUN（完整场景） | WP05-39。接续 CFG 全范围规则选项、匹配与冲突裁决。 |
| `AC-CFG-014` | 序列范围无顺序不可猜 | NOT_RUN（完整场景） | WP05-39。接续 CFG 全范围规则选项、匹配与冲突裁决。 |
| `AC-CFG-015` | 技术匹配但无用途许可 | NOT_RUN（完整场景） | WP05-32。接续适用结果与 REL 用途授权。 |
| `AC-CFG-016` | 两个不兼容目标不能选最高版 | NOT_RUN（完整场景） | WP05-39。接续 CFG 全范围规则选项、匹配与冲突裁决。 |
| `AC-CFG-017` | 同物料不同Baseline并存 | NOT_RUN（完整场景） | WP08-08、WP10-17。接续真实产出与批次谱系。 |
| `AC-CFG-018` | 计划不能填实际 | NOT_RUN（完整场景） | WP08-08、WP10-17。接续真实产出与批次谱系。 |
| `AC-CFG-019` | 分Site受控共存 | NOT_RUN（完整场景） | WP05-36、WP05-40。接续分场所实际采用、回退及重新授权。 |
| `AC-CFG-020` | 回退不恢复旧许可 | NOT_RUN（完整场景） | WP05-36、WP05-40。接续分场所实际采用、回退及重新授权。 |
| `AC-PLM-PG03-M001` | 同品号两个产出位置分别保存 | NOT_RUN（完整场景） | WP05-10。接续多产出、产出级准确规格及生成工序关系。 |
| `AC-PLM-PG03-M002` | 已批准组不可被编辑覆盖 | NOT_RUN（完整场景） | WP05-10。接续多产出、产出级准确规格及生成工序关系。 |
| `AC-PLM-PG03-M003` | 副产物并不表示质量不良 | NOT_RUN（完整场景） | WP05-10。接续多产出、产出级准确规格及生成工序关系。 |
| `AC-PLM-PG03-M004` | 必需输出身份缺失 | NOT_RUN（完整场景） | WP05-10。接续多产出、产出级准确规格及生成工序关系。 |
| `AC-PLM-PG03-M005` | 一对多映射保持真实差异 | NOT_RUN（完整场景） | WP05-10。接续多产出、产出级准确规格及生成工序关系。 |
| `AC-PLM-PG03-M006` | 缺工厂组合依据 | NOT_RUN（完整场景） | WP05-10。接续多产出、产出级准确规格及生成工序关系。 |
| `AC-PLM-PG03-M007` | 共同Baseline下输出分别可辨 | NOT_RUN（完整场景） | WP05-12、WP08-03。接续共同基线与实际工单的逐产出固定。 |
| `AC-PLM-PG03-M008` | 后继B规格不回写旧产物 | NOT_RUN（完整场景） | WP05-12、WP08-03。接续共同基线与实际工单的逐产出固定。 |
| `AC-PLM-PG03-M009` | 理论70/20不生成真实产出 | NOT_RUN（完整场景） | WP05-10、WP08-07。接续产率分母与计量审批。 |
| `AC-PLM-PG03-M010` | 产率无分母不能批准使用 | NOT_RUN（完整场景） | WP05-10、WP08-07。接续产率分母与计量审批。 |
| `AC-PLM-PG03-M011` | 100kg边界差额5保持未知 | NOT_RUN（完整场景） | WP08-07、WP08-09。接续真实计量、差额及中间物流守恒。 |
| `AC-PLM-PG03-M012` | 中间物不能重复加到最终产出 | NOT_RUN（完整场景） | WP08-07、WP08-09。接续真实计量、差额及中间物流守恒。 |
| `AC-PLM-PG03-M017` | 同一B回执重送三次 | NOT_RUN（完整场景） | WP08-08、WP08-09。接续真实产出事件、去重与累计更正。 |
| `AC-PLM-PG03-M018` | 未计划输出不能被丢弃 | NOT_RUN（完整场景） | WP08-08、WP08-09。接续真实产出事件、去重与累计更正。 |
| `AC-PLM-PG03-M019` | 明确零与尚未回传区分 | NOT_RUN（完整场景） | WP08-08、WP08-09。接续真实产出事件、去重与累计更正。 |
| `AC-PLM-PG03-M020` | 累计10后12不是22 | NOT_RUN（完整场景） | WP08-08、WP08-09。接续真实产出事件、去重与累计更正。 |
| `AC-PLM-PG03-M021` | 产出70而只入库50 | NOT_RUN（完整场景） | WP10-15。接续真实 WMS 入库数量与原请求恢复。 |
| `AC-PLM-PG03-M022` | 入库响应丢失不重建生产 | NOT_RUN（完整场景） | WP10-15。接续真实 WMS 入库数量与原请求恢复。 |
| `AC-PLM-PG03-M023` | 合格A不能覆盖B用途缺项 | NOT_RUN（完整场景） | WP08-08、WP05-42。接续逐产出质量状态、谱系与专业用途。 |
| `AC-PLM-PG03-M024` | 降级不是多生产一份物料 | NOT_RUN（完整场景） | WP08-08、WP05-42。接续逐产出质量状态、谱系与专业用途。 |
| `AC-PLM-PG03-A015` | 两位置同件仍分开修订 | SIMULATED PASS | 对应后继只改右侧用量、双位置和旧固定引用原件用例。 |
| `AC-PLM-PG03-A016` | 无权直接改Frozen结构 | NOT_RUN（完整场景） | WP05-12。接续已冻结结构的后继与直接改写拒绝。 |
| `AC-PLM-PG03-A017` | 有据的工厂制造差异可批准 | NOT_RUN（完整场景） | WP05-10、WP05-11。本卡核验经营单位换算，接续工厂制造视图映射的完整审批。 |
| `AC-PLM-PG03-A018` | 无来源系数不可批准 | NOT_RUN（完整场景） | WP05-10、WP05-11。本卡核验经营单位换算，接续工厂制造视图映射的完整审批。 |
| `AC-PLM-PG03-A021` | 无未解释重叠的规则可批准 | NOT_RUN（完整场景） | WP05-39。本卡覆盖材料范围重叠显式替换，接续完整 CFG 规则域的专业批准。 |
| `AC-PLM-PG03-A022` | 重叠规则不能按后保存优先 | NOT_RUN（完整场景） | WP05-39。本卡覆盖材料范围重叠显式替换，接续完整 CFG 规则域的专业批准。 |
| `AC-PLM-FB01-013` | 新规则不改旧Baseline | NOT_RUN（完整场景） | WP05-12、WP05-39。接续已冻结基线、后继规则与新活动解析。 |
| `AC-PLM-FB01-014` | MATCH无REL许可 | NOT_RUN（完整场景） | WP05-32、WP05-42。接续历史采用、当前用途授权及后验条件。 |
| `AC-PLM-FB01-015` | 历史采用与当前受阻并存 | NOT_RUN（完整场景） | WP05-32、WP05-42。接续历史采用、当前用途授权及后验条件。 |
| `AC-PLM-FB01-025` | 采购成品的有据例外 | NOT_RUN（完整场景） | WP05-11、WP05-12、WP05-32、WP05-42。本卡有据的采购成品 BOM 不适用已定向检查，接续完整技术包、冻结与用途。 |
| `AC-PLM-FB01-026` | 自制工艺缺失不是例外 | NOT_RUN（完整场景） | WP05-11、WP05-12。接续自制必需工艺检查和冻结否决。 |
| `AC-PLM-FB01-027` | 工具规格与实例分开 | NOT_RUN（完整场景） | WP05-06、WP05-32、WP05-42。接续规格和实物工具实例的后验使用。 |
| `AC-PLM-PG04-A067` | 配置上下文只引用权威产品身份｜正常路径 | NOT_RUN（完整场景） | WP05-39 承担配置 Owner 验收，由配置入口固定 E@2 与经营材料 M 的权威引用。WP05-10 接续制造视图采用和成员差异核对。 |
| `AC-PLM-PG04-A068` | 配置上下文只引用权威产品身份｜指定边界 | NOT_RUN（完整场景） | WP05-39 承担配置 Owner 验收，验证未解析工程身份阻止配置固定。WP05-10 接续制造视图采用和成员差异核对。 |
| `AC-PLM-PG04-A069` | 两侧映射以身份与范围证明而非名称｜正常路径 | NOT_RUN（完整场景） | WP05-39 承担配置 Owner 验收，在完整配置中按双 Site 的准确映射和范围采用。WP05-10 接续制造视图采用和成员差异核对。 |
| `AC-PLM-PG04-A070` | 两侧映射以身份与范围证明而非名称｜指定边界 | NOT_RUN（完整场景） | WP05-39 承担配置 Owner 验收，验证同码异规格不能经配置映射合并。WP05-10 接续制造视图采用和成员差异核对。 |
| `AC-PLM-PG04-A071` | 结构循环/未知需要显式阻塞｜正常路径 | NOT_RUN（完整场景） | WP05-11、WP05-12。接续全层级结构复核、未知项与冻结门。 |
| `AC-PLM-PG04-A072` | 结构循环/未知需要显式阻塞｜指定边界 | NOT_RUN（完整场景） | WP05-11、WP05-12。接续全层级结构复核、未知项与冻结门。 |
| `AC-PLM-PG04-A073` | 视图差异可存在但不能靠删行完成｜正常路径 | NOT_RUN（完整场景） | WP05-10。接续配置上下文、制造视图和来源覆盖。 |
| `AC-PLM-PG04-A074` | 视图差异可存在但不能靠删行完成｜指定边界 | NOT_RUN（完整场景） | WP05-10。接续配置上下文、制造视图和来源覆盖。 |
| `AC-PLM-PG04-A075` | 技术修订不回写旧WO｜正常路径 | NOT_RUN（完整场景） | WP08-03、WP08-07。接续实际工单新旧工艺与执行证据。 |
| `AC-PLM-PG04-A076` | 技术修订不回写旧WO｜指定边界 | NOT_RUN（完整场景） | WP08-03、WP08-07。接续实际工单新旧工艺与执行证据。 |
| `AC-PLM-PG04-A077` | 规则编制不能发明商业选择｜正常路径 | NOT_RUN（完整场景） | WP05-39。接续选项来源、全局配置规则和候选专业批准。 |
| `AC-PLM-PG04-A078` | 规则编制不能发明商业选择｜指定边界 | NOT_RUN（完整场景） | WP05-39。接续选项来源、全局配置规则和候选专业批准。 |
| `AC-PLM-PG04-A079` | 缺选择和互斥冲突分别处理｜正常路径 | NOT_RUN（完整场景） | WP05-39。接续选项来源、全局配置规则和候选专业批准。 |
| `AC-PLM-PG04-A080` | 缺选择和互斥冲突分别处理｜指定边界 | NOT_RUN（完整场景） | WP05-39。接续选项来源、全局配置规则和候选专业批准。 |
| `AC-PLM-PG04-A081` | 替代候选不等获准技术规则｜正常路径 | NOT_RUN（完整场景） | WP05-39。接续选项来源、全局配置规则和候选专业批准。 |
| `AC-PLM-PG04-A082` | 替代候选不等获准技术规则｜指定边界 | NOT_RUN（完整场景） | WP05-39。接续选项来源、全局配置规则和候选专业批准。 |
| `AC-PLM-PG04-A083` | 规则批准不扩大临时差异范围｜正常路径 | NOT_RUN（完整场景） | WP05-39、WP05-29。接续有界替代决定与临时偏离。 |
| `AC-PLM-PG04-A084` | 规则批准不扩大临时差异范围｜指定边界 | NOT_RUN（完整场景） | WP05-39、WP05-29。接续有界替代决定与临时偏离。 |
| `AC-PLM-PG04-A085` | 技术替代不自动传递｜正常路径 | NOT_RUN（完整场景） | WP05-39。接续方向、完整套件、业务边界与全部规则的有界解析。 |
| `AC-PLM-PG04-A086` | 技术替代不自动传递｜指定边界 | NOT_RUN（完整场景） | WP05-39。接续方向、完整套件、业务边界与全部规则的有界解析。 |
| `AC-PLM-PG04-A087` | 套件规则要求完整组合｜正常路径 | NOT_RUN（完整场景） | WP05-39。接续方向、完整套件、业务边界与全部规则的有界解析。 |
| `AC-PLM-PG04-A088` | 套件规则要求完整组合｜指定边界 | NOT_RUN（完整场景） | WP05-39。接续方向、完整套件、业务边界与全部规则的有界解析。 |
| `AC-PLM-PG04-A089` | 范围空白和字符顺序均非业务规则｜正常路径 | NOT_RUN（完整场景） | WP05-39。接续方向、完整套件、业务边界与全部规则的有界解析。 |
| `AC-PLM-PG04-A090` | 范围空白和字符顺序均非业务规则｜指定边界 | NOT_RUN（完整场景） | WP05-39。接续方向、完整套件、业务边界与全部规则的有界解析。 |
| `AC-PLM-PG04-A091` | MATCH需要完整可核范围｜正常路径 | NOT_RUN（完整场景） | WP05-39。接续方向、完整套件、业务边界与全部规则的有界解析。 |
| `AC-PLM-PG04-A092` | MATCH需要完整可核范围｜指定边界 | NOT_RUN（完整场景） | WP05-39。接续方向、完整套件、业务边界与全部规则的有界解析。 |
| `AC-PLM-PG04-A093` | 补输入和规则裁决不等随选结果｜正常路径 | NOT_RUN（完整场景） | WP05-39。接续方向、完整套件、业务边界与全部规则的有界解析。 |
| `AC-PLM-PG04-A094` | 补输入和规则裁决不等随选结果｜指定边界 | NOT_RUN（完整场景） | WP05-39。接续方向、完整套件、业务边界与全部规则的有界解析。 |
| `AC-PLM-PG04-A095` | 实际谱系不能由计划或当前主数据填造｜正常路径 | NOT_RUN（完整场景） | WP08-08、WP10-17。接续真实批次的实际谱系和差异处置。 |
| `AC-PLM-PG04-A096` | 实际谱系不能由计划或当前主数据填造｜指定边界 | NOT_RUN（完整场景） | WP08-08、WP10-17。接续真实批次的实际谱系和差异处置。 |
| `AC-PLM-PG04-A097` | 实际不符必须保留并回原Owner｜正常路径 | NOT_RUN（完整场景） | WP08-08、WP10-17。接续真实批次的实际谱系和差异处置。 |
| `AC-PLM-PG04-A098` | 实际不符必须保留并回原Owner｜指定边界 | NOT_RUN（完整场景） | WP08-08、WP10-17。接续真实批次的实际谱系和差异处置。 |
| `AC-PLM-PG04-A099` | 多个合法备选需明确选择｜正常路径 | NOT_RUN（完整场景） | WP05-39、WP05-32。接续多个合法候选、覆盖不足及用途授权。 |
| `AC-PLM-PG04-A100` | 多个合法备选需明确选择｜指定边界 | NOT_RUN（完整场景） | WP05-39、WP05-32。接续多个合法候选、覆盖不足及用途授权。 |
| `AC-PLM-PG04-A101` | 可见范围不代表完整规则范围｜正常路径 | NOT_RUN（完整场景） | WP05-39、WP05-32。接续多个合法候选、覆盖不足及用途授权。 |
| `AC-PLM-PG04-A102` | 可见范围不代表完整规则范围｜指定边界 | NOT_RUN（完整场景） | WP05-39、WP05-32。接续多个合法候选、覆盖不足及用途授权。 |
| `AC-PLM-PG04-A103` | 切换计划按真实范围而非筛选结果｜正常路径 | NOT_RUN（完整场景） | WP05-36、WP05-40。接续全范围切换、采用回执及后继依赖重评。 |
| `AC-PLM-PG04-A104` | 切换计划按真实范围而非筛选结果｜指定边界 | NOT_RUN（完整场景） | WP05-36、WP05-40。接续全范围切换、采用回执及后继依赖重评。 |
| `AC-PLM-PG04-A105` | 实际切换与受控回退不由状态强制传播｜正常路径 | NOT_RUN（完整场景） | WP05-36、WP05-40。接续全范围切换、采用回执及后继依赖重评。 |
| `AC-PLM-PG04-A106` | 实际切换与受控回退不由状态强制传播｜指定边界 | NOT_RUN（完整场景） | WP05-36、WP05-40。接续全范围切换、采用回执及后继依赖重评。 |
| `AC-PLM-PG04-A107` | 规则变化需要显式依赖重评｜正常路径 | NOT_RUN（完整场景） | WP05-36、WP05-40。接续全范围切换、采用回执及后继依赖重评。 |
| `AC-PLM-PG04-A108` | 规则变化需要显式依赖重评｜指定边界 | NOT_RUN（完整场景） | WP05-36、WP05-40。接续全范围切换、采用回执及后继依赖重评。 |
| `AC-PLM-PG04-A109` | 后继采用需当前条件和旧后果依据｜正常路径 | NOT_RUN（完整场景） | WP05-36、WP05-40。接续全范围切换、采用回执及后继依赖重评。 |
| `AC-PLM-PG04-A110` | 后继采用需当前条件和旧后果依据｜指定边界 | NOT_RUN（完整场景） | WP05-36、WP05-40。接续全范围切换、采用回执及后继依赖重评。 |
| `AC-PLM-LR02-033` | 方向明确的单向规则 | NOT_RUN（完整场景） | WP05-39。本卡只运行 BOM 经营材料位置的有向决定，接续完整 CFG/LCM 原操作及判断。 |
| `AC-PLM-LR02-034` | 无证据的逆向 | NOT_RUN（完整场景） | WP05-39。本卡只运行 BOM 经营材料位置的有向决定，接续完整 CFG/LCM 原操作及判断。 |
| `AC-PLM-LR02-035` | 两段不证明传递 | NOT_RUN（完整场景） | WP05-39。本卡只运行 BOM 经营材料位置的有向决定，接续完整 CFG/LCM 原操作及判断。 |
| `AC-PLM-LR02-036` | 两件套不得缺一 | NOT_RUN（完整场景） | WP05-39。本卡只运行 BOM 经营材料位置的有向决定，接续完整 CFG/LCM 原操作及判断。 |
| `AC-PLM-LR02-037` | 客户乙不能借甲范围 | NOT_RUN（完整场景） | WP05-39。本卡只运行 BOM 经营材料位置的有向决定，接续完整 CFG/LCM 原操作及判断。 |
| `AC-PLM-LR02-038` | 备选与冲突分开 | NOT_RUN（完整场景） | WP05-39。本卡只运行 BOM 经营材料位置的有向决定，接续完整 CFG/LCM 原操作及判断。 |
| `AC-PLM-LR02-039` | 相邻时间边界 | NOT_RUN（完整场景） | WP05-39。本卡只运行 BOM 经营材料位置的有向决定，接续完整 CFG/LCM 原操作及判断。 |
| `AC-PLM-LR02-040` | 输入或来源覆盖不足 | NOT_RUN（完整场景） | WP05-39。本卡只运行 BOM 经营材料位置的有向决定，接续完整 CFG/LCM 原操作及判断。 |
| `AC-PLM-LR02-041` | 受限规则的更窄采用 | NOT_RUN（完整场景） | WP05-40、WP05-36。接续 LCM 有界采用、旧实绩与原 Owner 回执。 |
| `AC-PLM-LR02-042` | LCM不能扩大规则 | NOT_RUN（完整场景） | WP05-40、WP05-36。接续 LCM 有界采用、旧实绩与原 Owner 回执。 |
| `AC-PLM-LR02-043` | 已准选项不强制新基线 | NOT_RUN（完整场景） | WP05-40、WP05-36。接续 LCM 有界采用、旧实绩与原 Owner 回执。 |
| `AC-PLM-LR02-044` | 旧WO不自动替换 | NOT_RUN（完整场景） | WP05-40、WP05-36。接续 LCM 有界采用、旧实绩与原 Owner 回执。 |
| `AC-PLM-LR02-045` | 新版不覆盖旧选择 | NOT_RUN（完整场景） | WP05-40、WP05-36。接续 LCM 有界采用、旧实绩与原 Owner 回执。 |
| `AC-PLM-LR02-046` | 撤回兼容依据后的已用对象 | NOT_RUN（完整场景） | WP05-40、WP05-36。接续 LCM 有界采用、旧实绩与原 Owner 回执。 |
| `AC-PLM-LR02-047` | 临时B替A联合三合同 | NOT_RUN（完整场景） | WP05-29、WP08-18。接续临时偏离和制造使用多合同准入。 |
| `AC-PLM-LR02-048` | 无合格替代也可保留停用问题 | NOT_RUN（完整场景） | WP05-40。接续停用问题和无替代的开放责任。 |
| `AC-PLM-PG05-X001` | 技术套件已证而现场C未到：不把两层齐套混为一体 | NOT_RUN（完整场景） | WP05-39、WP08-03。接续技术套件完整性与现场实物齐套的独立决定。 |
| `AC-PLM-PG05-X002` | 缺C的必要技术证据：不能批准部分组合为整套 | NOT_RUN（完整场景） | WP05-39、WP08-03。接续技术套件完整性与现场实物齐套的独立决定。 |
| `AC-PLM-PG05-X012` | 多产出B缺报：各账按自己的事件，整组不假关闭 | NOT_RUN（完整场景） | WP08-09、WP10-15。接续跨账缺报与全组关闭。 |

### 必需修订验收

| 原修订验收 | 本轮状态 | 接续卡与理由 |
| --- | --- | --- |
| PE-ENG-MULTI-OUTPUT-MANIFEST-POS | NOT_RUN | WP05-10 对接生成工序和各产出的准确关系。WP05-12 在同一 Freeze 事务固定配置、完整 Manifest 与双摘要。 |
| PE-ENG-MULTI-OUTPUT-MANIFEST-NEG | NOT_RUN | WP05-10 复核缺输入、操作、配置及旧单 PRODUCT 消费的边界。WP05-12 验证冻结拒绝及历史 Baseline 不可后补。 |


## R1 开工记录（2026-11-29 01:15 UTC，DEV-1）

原 scope、正反验收与剩余出口见上文逐条表。七项直接前置及其递归依赖和拆分余卡共 19 项已完成。原卡起点 a09f9e27，接续总控复核的 3baee89f，远端 main 为 30d9d86a。原 115 条 AC 中 2 条有完整证据，113 条原 AC 与两项修订验收仍由表列卡接续。本轮针对以下不变量验证。

| 不变量 | 对外出口、授权与原命令 | 组合覆盖 |
| --- | --- | --- |
| 材料及其派生数据仅在当前租户、主体和全部来源读权持续有效时展示。权限版本变化立即清空旧数据并作废在途响应。 | BOM 维护、历史、比较、材料批准与工单固定查询。服务端逐源核对象，页面按来源读权显示，写入仍按原命令恢复。 | 保留 BOM 查询，分别撤销工单、单位、配置规则查询，各覆盖静态缓存和在途返回。 |
| 父修订须采用准确的适用规则和选项，且每个可执行位置的条件均可由这些选项证明。自由文本和待评审位置保留在草稿。 | 页面采用范围、读取版本、材料批准与工单固定使用版本的资格判断。原操作回读和既有固定证据仍按读权限披露。 | 父配置缺失、规则或选项错配、两位置中仅一处不符、待评审，以及条件满足并批准固定。 |
| 后继批准的 CAS 集合等于指定范围、半开窗口内仍有有效片段的批准头。已固定工单保留原件。 | 原 APPROVE/PIN 命令、原摘要及操作键不变。按当前有效前驱复核可见性和批准动作。原版本和批准行足以计算，无需改批准模型。 | 覆盖千次以上历史、过时与准确 CAS、部分重叠窗口、旧工单与新引用。 |
| 工单检查函数的有效 PUBLIC EXECUTE 为 false。配置原 AC 由配置 Owner 与采用方分别验收。 | 本卡待发布迁移收回函数执行权。交付表列 WP05-39 和 WP05-10。 | 前滚前后目录与原件、有效 ACL、六项配置接续。 |

## R1 返工验证与回执

受测产品 `f9bc1b8420b489ab87f6c3f7daf9b76aa289b1fc`，树 `31dd8fe0e7275f4bdb93a6dc046fcf6a9dd7c47e`。修正夹具后的候选 `2ddc6e21303002147fa463574c30dd46267d8577`，树 `7ff8a5fdd8921323534d0c2ace53c688f60ca915`，只改一个测试方法。按源码树一致和同构建内产品程序集一致核对出处。R1 在同一 Release 输出中仅重编测试夹具，前后 13 个产品程序集的摘要一致。R1b 另行构建，其产品源码与 R1 一致，Git 差异限于测试夹具和本报告。最终交付提交只更新本报告。[两份提交与夹具修正](<D:/CP6-test-artifacts/WP05-09/exec-20261129T011238Z-r1/r1-fixture.json>) · [程序集逐一对照](<D:/CP6-test-artifacts/WP05-09/exec-20261129T011238Z-r1/fixture-assemblies.json>)

| 复核项 | 实现位置 | 实际验证 |
| --- | --- | --- |
| 来源撤权 | `EngineeringBomView.vue:119` 绑定材料来源读权，`:139` 筛选目录和版本快照，`:274` 接收工作区权限版本事件。每次变动废弃旧请求代次，清理工作区与明细，重新读取当前目录。 | `EngineeringBomView.spec.ts:86` 覆盖保留 BOM 查询权、分别撤工单／单位／规则查询、静态与在途的十种组合。同动作键下另验对象范围版本更新。 |
| 配置资格 | `EngineeringBomContractV1.cs:13` 为位置保存可选的准确名、类型和值，`:33` 输出资格。`EngineeringBomValuesV1.cs:82` 逐位置核条件，`EngineeringBomOwnerV1.Sources.cs:97` 核父修订、规则版本及原选项评审。`EngineeringBomOwnerV1.MaterialSources.cs:47` 与页面 `EngineeringBomView.vue:129` 采用同一资格。 | `Wp0509_missing_parent_configuration_blocks_approval_even_with_valid_scope_and_rows`，以及下表逐位置组合用例。已保存自由文本和待评审行可回读。批准与新工单固定要求各行可证。 |
| 后继批准 | `EngineeringBomMaterialStoreV1.cs:56` 投影同域历史，`:87` 按半开边界求有效版本。`EngineeringBomOwnerV1.Materials.cs:102` 仅比较和重新授权这些前驱，`:76` 在固定与最终提交时核时间。批准表、批准原件结构及历史字节沿用原合同。 | `Wp0509_successor_after_1001_approvals_compares_only_effective_window_heads`。第 1002 版只给 1001。第 1003 版横跨两个有效片段，缺一或多给已遮盖的第 1 版均拒绝，两个前驱准确时可以批准并固定。 |
| 迁移函数 | `20261128223000_EngineeringBomMaterialsV1.cs:36` 显式收回 PUBLIC 的函数执行权限。 | `Wp0509_forward_migration_preserves_original_bytes_command_grants_and_no_historical_approval`。实查函数从不存在到 PUBLIC EXECUTE=false，原 BOM 字节、操作回执及 17 条授权相同。[迁移前原件](<D:/CP6-test-artifacts/WP05-09/exec-20261129T011238Z-r1/r1-target/wp0509-migration-before.json>) · [迁移后原件及有效 ACL](<D:/CP6-test-artifacts/WP05-09/exec-20261129T011238Z-r1/r1-target/wp0509-migration-after.json>) |
| 原 AC 接续 | `DELIVERY.md:172` 与 `:224` 两组共六项，依照 WP05-08 的配置交接，逐项分给 WP05-39 配置 Owner 与 WP05-10 制造采用。 | 在已核实远端主线两卡均为 PLANNED。115 条原 AC 中 2 条已证明，113 条与两项必需修订继续按所列卡接续。[逐条原文与接续](<D:/CP6-test-artifacts/WP05-09/exec-20261129T011238Z-r1/original-ac-inventory.json>) |

### 定向执行结果

使用 .NET SDK 10.0.404 Release、PostgreSQL 18.6 与 SIMULATED 合成数据。R1 首轮三个后端组各执行一次，依次使用独立 C 盘 PG 根和回环端口 55443。工程组沿用 WP05-03 原工程组的 44 个用例。页面只运行 `EngineeringBomView.spec.ts`，其中包括关联的替代套件组件。

| 验证 | 通过／执行 | 原件 SHA-256 |
| --- | ---: | --- |
| WP05-09 | 13/13 | [R1b TRX](<D:/CP6-test-artifacts/WP05-09/exec-20261129T021444Z-r1b/target/results.trx>) `c83dcfe20894a4a6781c6d55ee40440991b6a9ffacfadcff48b4758da72b2156` |
| 原 EngineeringBomPostgreSqlTests | 13/13 | [TRX](<D:/CP6-test-artifacts/WP05-09/exec-20261129T011238Z-r1/r1-bom/results.trx>) `d19c879dbc8ccabf84466947207cd1aa13f93b2feb12b4419ecd6f11bfbf97c8` |
| WP05-03 工程组 | 44/44 | [TRX](<D:/CP6-test-artifacts/WP05-09/exec-20261129T011238Z-r1/r1-engineering/results.trx>) `565c70570377ae83adbf3f5b3bf58e282d03d518e82b76134ed4544c22d57e1a` |
| BOM 页面 Vitest | 24/24 | [Vitest JSON](<D:/CP6-test-artifacts/WP05-09/exec-20261129T011238Z-r1/r1-page/vitest.json>) `53c86a07ac1abef680e3c797651442082a1302d5a5aef32c517272ccb09a03c4` |
| vue-tsc --build --force | 退出 0，一次 | [日志](<D:/CP6-test-artifacts/WP05-09/exec-20261129T011238Z-r1/r1-page/vue-tsc.log>) `e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855` |
| Vite 生产构建 | 退出 0，一次 | [日志](<D:/CP6-test-artifacts/WP05-09/exec-20261129T011238Z-r1/r1-page/vite.log>) `5bd1a5cb148f4f72db2ed6265103c15969ceb5a49f1b0008e32c0173a31a8761` |

R1 首轮定向组为 12/13。新增组合用例在为同一产品创建第二个规则身份时触发 `CONFIGURATION_RULE_IDENTITY_CONFLICT`。修正后的夹具沿原规则身份修订、提交并批准后继版本。R1b 实测通过等值十进制条件、历史自由文本批准拦截新工单及父配置规则版本错配三个观察点。[R1 首轮 TRX](<D:/CP6-test-artifacts/WP05-09/exec-20261129T011238Z-r1/r1-target/results.trx>) · [R1b 逐项结果](<D:/CP6-test-artifacts/WP05-09/exec-20261129T021444Z-r1b/target/counts.json>)

全量沿用 `37ea2b1308e0da37749eedfcd3ad4290c4650ad6` 的原件，后端 275/277，前端 3575/3578，既有失败沿用首轮对照。本轮影响集中于 BOM 页面、材料合同与批准判定、工程读取和一条迁移授权，验证范围按返工卡收窄。[后端原件](<D:/CP6-test-artifacts/WP05-09/exec-20261128T223046Z/dotnet-summary.json>) · [前端原件](<D:/CP6-test-artifacts/WP05-09/exec-20261128T223046Z/final-web-full/web.json>)

### 修改文件与席位

- `CP6.Core/Services/Plm/EngineeringBomContractV1.cs`
- `CP6.Core/Services/Plm/EngineeringBomMaterialStoreV1.cs`
- `CP6.Core/Services/Plm/EngineeringBomOwnerV1.MaterialSources.cs`
- `CP6.Core/Services/Plm/EngineeringBomOwnerV1.Materials.cs`
- `CP6.Core/Services/Plm/EngineeringBomOwnerV1.Sources.cs`
- `CP6.Core/Services/Plm/EngineeringBomValuesV1.cs`
- `CP6.Persistence.PostgreSql/Migrations/Core/20261128223000_EngineeringBomMaterialsV1.cs`
- `CP6.Tests/Erp/Wp0509BomMaterialsPostgreSqlTests.cs`
- `cp6.web/src/api/plm/engineeringBom.ts`
- `cp6.web/src/views/plm/EngineeringBomView.spec.ts`
- `cp6.web/src/views/plm/EngineeringBomView.vue`
- `docs/development/evidence/WP05-09/DELIVERY.md`

开工起点 `a09f9e27`，接续 `3baee89f`。验证期间远端 main 推进至 `546c3b22`，主线变化均为 WP03 文档，与本卡文件交集为空。七个直接前置连同递归前置及拆分余卡共 19 项 DONE。DEV-1 持有 `codex/wp05-09`，状态 active，远端任务分支仍为 `3baee89f`，同卡 PR 数量 0。[资源、路径与前置核对](<D:/CP6-test-artifacts/WP05-09/exec-20261129T011238Z-r1/product-gates.json>) · [相对主线完整 diff 统计](<D:/CP6-test-artifacts/WP05-09/exec-20261129T011238Z-r1/delivery-stat.txt>) · [最终 porcelain](<D:/CP6-test-artifacts/WP05-09/exec-20261129T011238Z-r1/delivery-porcelain.txt>)

截至临时根回收，R1 有效用时 0 小时 59 分 35 秒。加上首轮 8050 秒，累计 3 小时 13 分 45 秒。C 盘临时根已删除，3 个专用 PG 全部停机，监听与残留进程均为 0。交付提交、最终累计用时与证据摘要见外部回执。[回收记录](<D:/CP6-test-artifacts/WP05-09/exec-20261129T011238Z-r1/cleanup.json>) · [最终回执](<D:/CP6-test-artifacts/WP05-09/exec-20261129T011238Z-r1/delivery.json>)

### R1b 总控授权复验

受测候选 `4229f15b401a8d963802c28fee008b04f2b73c25`，树 `a66d1908ef050495aff0072dc46b5191094cd0d1`。该提交已包含 `2ddc6e21` 的夹具修正。使用 .NET SDK 10.0.404 Release 和回环隔离 PostgreSQL 18.6，在该候选上完整执行一次 WP05-09 定向组，13 项全部通过，失败与跳过均为 0。用例名与原登记的 13 项逐一一致。其他组沿用上表 R1 结果。[选择与候选记录](<D:/CP6-test-artifacts/WP05-09/exec-20261129T021444Z-r1b/selection.json>)

R1 结束时累计用时 3 小时 14 分 46 秒。截至 C 盘临时目录回收，R1b 用时 7 分 10 秒，累计 3 小时 21 分 56 秒。隔离 PG 已停机，55443 端口监听与本轮残留进程均为 0。DEV-1 保持 active。[回收记录](<D:/CP6-test-artifacts/WP05-09/exec-20261129T021444Z-r1b/cleanup.json>) · [交付提交及最终累计用时](<D:/CP6-test-artifacts/WP05-09/exec-20261129T021444Z-r1b/delivery.json>)

## 同 PR 台账登记

Main 线 DEV-1 在 PR #1348 登记 WP05-09 卡级 DONE。产品候选为 `792acc115005d33c5764082449280e52732c20ef`，R1b 的受测提交为 `4229f15b401a8d963802c28fee008b04f2b73c25`，树为 `a66d1908ef050495aff0072dc46b5191094cd0d1`。候选在受测树上只更新本报告。已在任务分支本地合入 `origin/main@546c3b22`，合并提交 `bb169b6dd1732412a5d1e6f0adb3d263cf750009` 无冲突，纳入的是既有 WP03 台账与文档。[PR #1348](https://github.com/GTX537/CP6/pull/1348)

台账的 `source_sha` 和 `remote_main_sha` 固定同一待核包含的候选祖先。卡级 DONE 在 PR 合入受保护 `main` 且核对远端同时包含产品候选和本次台账提交后生效。实际合并 SHA 以 PR 回执为准。本轮台账核对复用各轮已经归档的业务验证，远端采用及合并后冒烟待 PR 合入。新增前滚迁移 `20261128223000_EngineeringBomMaterialsV1` 已在隔离 PostgreSQL 18.6 验证，实际环境迁移与部署待独立批准。

ENG-BOM-01 仍为开放目标。`AC-CFG-003`、`AC-PLM-PG03-A015` 的模拟通过原件取 R1b 的双位置精确用量和只改右侧用量用例。113 条原 AC 的完整场景与两条必需修订验收保持 NOT_RUN，按上表的现有未完成卡继续。`AC-CFG-001/002` 与 `AC-PLM-PG04-A067` 至 `A070` 的配置 Owner 验收归 WP05-39，制造视图采用与成员差异核对由 WP05-10 接续。[R1b TRX](<D:/CP6-test-artifacts/WP05-09/exec-20261129T021444Z-r1b/target/results.trx>)

## 总控独立复核

| 轮次 | 原结论 | 核对内容 |
| --- | --- | --- |
| R1 | FAIL | 页面来源撤权后残留、逐位置配置资格、后继批准 CAS 上限和迁移函数 PUBLIC 执行权四项阻塞。六条配置身份 AC 的 Owner 验收与下游采用需分别明确。[R1 原件](<D:/CP6-test-artifacts/WP05-09/coord-verify-20261129T004536Z/COORD-VERIFY.md>) |
| R2 | FAIL | 四项产品阻塞及六条配置 AC 的责任交接均已闭合。唯一失败项为跨构建产品程序集摘要判据。[R2 原件](<D:/CP6-test-artifacts/WP05-09/coord-verify-r2-20261129T022535Z/COORD-VERIFY.md>) |
| 总控裁定 | PASS_WITH_NITS | 不同输出目录在未启用 PathMap 时会在程序集内嵌入不同路径。按源码树一致和同构建内产品程序集一致核对出处。R1 至 R1b 的产品源码一致，R1 同构建内 13 个产品 DLL 摘要吻合，R1 与 R1b 共 139 份证据原件的 SHA-256 核对一致。[裁定原件](<D:/CP6-test-artifacts/WP05-09/coord-verify-r2-20261129T022535Z/COMMANDER-RULING.md>) |

R2 在候选 `792acc11` 上独立运行 WP05-09 定向组，另验证逐位置配置、两后继并发与页面撤权。前滚后实查 `PUBLIC EXECUTE=false`，原 BOM 字节、旧材料、原回执及 17 条已有授权一致。[独立验证结果](<D:/CP6-test-artifacts/WP05-09/coord-verify-r2-20261129T022535Z/results.json>)

| R2 验证 | 通过／实测 | 原件与 SHA-256 |
| --- | ---: | --- |
| WP05-09 PostgreSQL 定向 | 13/13 | `900fbfcfb6e7950c3783bd4d32ccb14003319990c3fd58ccd54ee21b37e0b3c5` [TRX](<D:/CP6-test-artifacts/WP05-09/coord-verify-r2-20261129T022535Z/target/results.trx>) |
| 自构逐位置配置与后继并发 | 2/2 | `102940e5d89f8430fe6a22185abf321d31bb1b6ddae29c1b963d1e6bf3011a7b` [TRX](<D:/CP6-test-artifacts/WP05-09/coord-verify-r2-20261129T022535Z/scenarios/results.trx>) |
| 自构页面撤权 | 1/1 | `2b41b144d56b252a87d34334cbb500d389c21c2d5be2017775e157bea5af6517` [Vitest JSON](<D:/CP6-test-artifacts/WP05-09/coord-verify-r2-20261129T022535Z/page-complete/vitest.json>) |

## 有效时间与预算

| 执行轮次 | 有效时间 | 秒数 | 原件 |
| --- | --- | ---: | --- |
| 初轮 | 2 小时 14 分 10 秒 | 8050 | [执行侧回执](<D:/CP6-test-artifacts/WP05-09/dispatch-20261128/codex-last.txt>) |
| R1 返工 | 1 小时 00 分 36 秒 | 3636 | [执行侧回执](<D:/CP6-test-artifacts/WP05-09/rework-r1-dispatch-20261129/codex-last.txt>) |
| R1b 复验 | 8 分 03 秒 | 483 | [执行侧回执](<D:/CP6-test-artifacts/WP05-09/rework-r1b-dispatch-20261129/codex-last.txt>) |
| 合计 | 3 小时 22 分 49 秒 | 12169 | [累计回执](<D:/CP6-test-artifacts/WP05-09/exec-20261129T021444Z-r1b/delivery.json>) |

本卡用时距 M 预算 14,400 秒还余 2,231 秒，强制拆分线为 21,600 秒，新增拆分 0。计划累计由 458,982.051 秒增至 471,151.051 秒，计划关闭卡由 83 张增至 84 张。DEV-1 交还总控时保留在本地任务分支，登记 active。

WP05-09 READY-FOR-REVIEW
