# WP05-10 配置与逐输出输入工序关系

> 按首轮、R1 返工和总控独立复核顺序记录证据。卡级台账登记及生效条件见文末。[PR #1350](https://github.com/GTX537/CP6/pull/1350)

## 开工范围

Main 的 DEV-1 于 2026-11-29T03:03:48Z 登记给 CP6-EXEC。分支 `codex/wp05-10` 起点为 `249b7f295d7184d0fe57137872221a01d4fd7fc3`。远端 main、跟踪引用与本地起点相符，工作区干净，同卡远端分支及各状态 PR 数均为 0。DEV-2 登记 WP05-18，卡定义的互斥资源交集为空。

原卡交付 ENG-OUTPUT-RELATIONS/1 的持久原结果、操作入口与正反例。输入、生成工序、逐个输出及原主 PRODUCT 须在同一配置闭包内。输出或配置变化须使旧检查与冻结预览失效。正例为同一产品在两个工序的两个输出及独立关系摘要。反例覆盖缺输入、缺工序、异配置、孤立输出、缺无输入依据、按品号或行号归并、旧 Baseline 后补。

六项直接前置 S01-02、S02-00、WP02-10、WP02-13、WP05-08、WP05-09 均为 DONE。递归与拆分增列 S01-01、S01-07、S01-09、WP02-01、WP02-02、WP02-03、WP02-07、WP02-13b、WP04-33、WP05-02、WP05-03、WP05-04、WP08-16、WP10-47，合计 20 项均为 DONE。

原目录三目标分别有 9、115、102 条分配。WP05-09 交接的 AC-CFG-001/002、AC-PLM-PG04-A067 至 A070 在本卡核准确工程与经营身份、Site、成员及版本差异。完整配置规则解析由 WP05-39 验收。两项多产出修订在本卡核关系集、独立摘要、缺映射和漂移，在 WP05-12 核同一冻结事务的新绑定、旧基线原件与消费者。工单、执行数量、验证、放行及库存分别沿原 Owner 的接续卡验收。

## 实现前固定的不变量

1. 每个输入、生成工序及输出以原发生位置标识。相同产品、规格、名称或顺序均不能合并两个位置。输出的技术版本、规格、逐输入引用、生成操作与关系依据精确绑定。中间产物保留身份与依赖方向。无输入生成必须有原专业证据。
2. 在同一租户、环境、工程修订与完整配置下核准 EBOM、MBOM、路线、制造来源和输出。逐位置复用 WP05-09 的配置资格、经营映射与原位置，逐操作复核 WP05-08 的适用性。未知配置、缺 Owner、缺映射、漏成员、额外或错配成员、无依据删行或跨 Site 拼接均不能取得可采用关系。检查主 PRODUCT 与至少一个真实主输出相符。
3. 按 ENG-OUTPUT-RELATIONS/1 约定排序、编码，并对独立域求摘要。保持原单 PRODUCT Manifest 的精确字节与原摘要。按版读取原件，按发生位置比较组成、配置与证据。旧基线永远从其冻结时原件读取。
4. 新版本或配置漂移在准确检查、预览和最终使用门核对。原检查、签署、命令与历史关系保持可追。缺新绑定时禁止消费为完整多输出，后继冻结由 WP05-12 承接。
5. 列表、详情、差异两端、历史、命令重放与回执逐一复核当前可信租户、主体、对象、动作、字段与实际来源。前端仅在所需读取权限齐全时显示对应私有数据。权限版本或身份变化清除缓存，并丢弃迟到响应。
6. 原命令键、输入、准确版本与控制 Etag 独立。业务原件、控制版本、审计与原回执在同一 PostgreSQL 事务提交。40001 交整笔重试，未知提交沿原键恢复。迁移如新增函数，须显式收回 PUBLIC EXECUTE 并与迁移前原件及有效授权对照。

## 实现与合同

沿用工程产品、修订、BOM、工艺、制造、质量规格和受控文档的现有 Owner。同一经营物料的两个位置分别固定经营原件、准确工程映射、厂区和规格。采用带选项的位置时复用 WP05-09 的 `MaterialConfigurationQualified`。共用 EBOM 可由两厂分别编制自己的 MBOM、路线及规格。涉及跨版本、跨厂、未核准配置或工序不适用时，专业人员可以读取草稿缺项。

逐输出核制造映射中的实际用料位置及生成操作。排除、补充和改变物料身份的映射另取批准文档。可换算单位按原生计量目录读取双方与共同基准的准确版本、分子和分母。缺换算来源时保留制造原件和缺项。中间输出作为后继工序的输入保持方向，合法无输入生成单独固定批准依据。

关系原件、控制版本、专业确认、原操作回执及审计继续使用既有 PostgreSQL 表。新输入字段 `itemMapping`、`mappingProofs` 可省略。原 Manifest 编码器和既有命令的编码保持兼容。独立关系摘要覆盖域名、一个 LF 与排除 `bodyDigest` 后的规范 JSON。既有准确关系读回时核验环境、租户、ID、版本、原始字节和域摘要。本卡新增迁移 0。

## 对外出口

共同入口使用现有登录主体和可信租户，数据范围由对象 Owner 检查，规格、文档、文件字段由原提供者决定。准确读取与写入均在事务最终点重核。写入沿原 CSRF、专业动作、角色互斥、原命令键和控制 Etag 协议。查询返回的 `readActions` 取自本次已核验的当前主体来源。

| 入口 | 授权、原件与并发行为 |
| --- | --- |
| 输出关系 `GET /api/plm-engineering-output-relations/owner-v1/scope`、列表和详情 | scope 返回租户、主体与环境。列表和详情逐对象核父修订数据范围与全部来源读取。详情可指定 version 与原版本 digest、独立 bodyDigest，摘要与版本不符返回 412。 |
| 输出关系 `GET /{id}/diff` | 两端均按准确版本授权。保留原分组路径。页面以 `occurrencesOnly=true` 取逐位置差异，按输入、生成工序、输出、制造数量和角色、映射及来源列出增删变化。 |
| 输出关系 `GET /roles` 与 `POST /commands` | 角色表按 review-policy 读取。CREATE、REVISE、POLICY、QUALIFY、WITHDRAW 各核原动作。签署固定同版来源与控制，写入后 40001 用原键从事务起点重新校验一次。 |
| 输出关系 `GET /operations/{id}`、`POST /operations/{id}/close` | 重放和披露均核原主体、命令合同及准确版本读权。UNKNOWN、CLOSED 和 COMMITTED 沿原协议恢复。同键不同输入及过期 Etag 均有独立错误。 |
| GET /api/engineering-manufacturing/owner-v1 及 /{id}、GET /api/quality-specification/owner-v1、GET /api/products/identity-owner-v1/{id} | 输出关系选择器从既有原生读取入口取数。制造和规格列表带各行实际读权。经营物料选择须匹配准确经营身份、版本及厂区，再按工程产品查规格。 |
| 工程来源检查 /api/engineering-source-checks/owner-v1 下的 POST /commands、GET /{id}、GET /revisions/{id}、GET /operations/{id} 及其 POST /close | 记录与复核命令所选准确关系、控制、资格和闭包。只有完整适用的 EBOM、MBOM、ROUTING 与主产品匹配时才能采用。变更使旧检查显示 STALE，保留检查原件和原摘要。 |
| 工程基线 /api/plm-engineering-baselines/owner-v1 下的 GET 列表、/{id}、/diff、/choices/{iteration} 及 POST /freeze | 按冻结时的原关系重新核固定绑定的完整元组。详情 `requireOutputs=true` 在历史单产品原件缺绑定时返回 422 / REQUIRED_OUTPUT_MAPPING。预览按当前检查重算漂移，提交继续使用原 Freeze 命令、评审收据及最终资格门。 |
| 输出关系、工程检查、基线页面及来源选择器 | 页面按来源读权显示数据。身份或权限版本变化清理详情、历史、差异、选择器与在途请求。准确历史允许输入冻结时的关系摘要。未知操作只持有原键和对象标识。 |

新分支沿现有 Owner、Controller 和 Vue 入口实现。卡定义列出的四个 ERP 产品文件用于互斥与原入口核对。S01/WP02 的基础合同、FILE 提供者、DEV-2 的 WP05-18 文件、原卡和状态台账均未修改。

## 候选与验证环境

产品候选 `421ac344a7e4a01dd0004242fe81bc817c94b936`，源码树 `2d69204959cc9bc8cd0d952556d7ac6b303d5aa6`。派工主线 `249b7f295d7184d0fe57137872221a01d4fd7fc3`，树 `c9e65fa3df5b61b17a3787df112e345deecc95f4`。本地开发只执行定向。以下全量取候选提交一次顺序运行的结果。报告补录的提交与源码树由外部回执列出。[候选、用例选择与精确过滤器](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/final-plan.json>) · [候选席位、双方互斥与前置采用](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/candidate-gates.json>) · [最终提交与树](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/RECEIPT.md>)。

Windows，.NET SDK 10.0.404 Release，锁定还原、构建与 test 共用 C 盘本轮 artifacts 路径。postgres (PostgreSQL) 18.6 仅监听本机 127.0.0.1:55440，各组单独创建 permission-consumption 夹具。v20.19.0 运行 Vue 验证。.NET、同败基线和前端依次执行。实际 PostgreSQL 承载 SIMULATED 租户、人员、工厂、物料、质量和工程数据，受控文件使用夹具服务。[运行版本](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/tools.json>) · [还原](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/final-build/restore-result.json>) · [Release 构建](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/final-build/build-result.json>)。

## 后端分组

| 候选分组 | 运行 | 通过 | 失败 | 跳过 | 结果 | 原件及 SHA-256 |
| --- | --- | --- | --- | --- | --- | --- |
| wp0510 | 9 | 9 | 0 | 0 | PASS | [TRX](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/final-wp0510/results.trx>) `ab79d6d1ab26bbffb0b1d045301f62515a3d13d1b0d61f0a30be3062476ce294` |
| operations | 21 | 20 | 1 | 0 | PRE_EXISTING | [TRX](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/final-operations/results.trx>) `e33056889e9a018f254f35e665f279fe714ac74dc735d8d804b78333cb0a9c65` |
| quality | 13 | 13 | 0 | 0 | PASS | [TRX](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/final-quality/results.trx>) `3893439aaf1f0ae01e824fed36eadfac9ba85ea0cac9617c43c065bbdafc3946` |
| bom | 26 | 26 | 0 | 0 | PASS | [TRX](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/final-bom/results.trx>) `2649f512ab1f3f9f10461da895a76d10d782564254111d72f9e41021ab34a47b` |
| engineering | 23 | 23 | 0 | 0 | PASS | [TRX](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/final-engineering/results.trx>) `1b867f22a88422d26feaf21257674e4d80cf3ab21b2698a6e2949d3744a006bd` |
| tc018 | 1 | 1 | 0 | 0 | PASS | [TRX](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/final-tc018/results.trx>) `cba6d358f68752355d2c9ecd9edadc031da26a22724c8d816353f139b7154e8f` |
| source-freeze | 23 | 23 | 0 | 0 | PASS | [TRX](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/final-source-freeze/results.trx>) `cf1fc4622106882e453ffe07063144e642860534cd09ac5d32b420ecd5e4c2cf` |
| engineering-consumers | 27 | 27 | 0 | 0 | PASS | [TRX](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/final-engineering-consumers/results.trx>) `c9ae90de5f35e70909c0751df7fbeb2f316e21a8021afb9b93c17c300b152834` |
| engineering-package | 9 | 9 | 0 | 0 | PASS | [TRX](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/final-engineering-package/results.trx>) `6d8caa0a200d21f0e7ffd45cdeda4355f26c40a1528098180aa24d753137d7e9` |
| routing-resources | 52 | 52 | 0 | 0 | PASS | [TRX](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/final-routing-resources/results.trx>) `abc7ed8a64b450d0e0b0501887f6b17b873f76423d60fca549558f114ee16dad` |
| routing | 30 | 29 | 1 | 0 | PRE_EXISTING | [TRX](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/final-routing/results.trx>) `b2ac48f9b7f4595df7ee6a92e50d510cae0ea5137d70e49cd39bd9c2c530ac32` |
| configuration | 41 | 40 | 1 | 0 | PRE_EXISTING | [TRX](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/final-configuration/results.trx>) `c3c743292f2291ea7788ee9e9a29be178071c4d3194dfd5d476af673ba18ad39` |
| erp | 22 | 22 | 0 | 0 | PASS | [TRX](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/final-erp/results.trx>) `83554ef11f896e0680a08338dd31fd3f79ba5a960d07ce81bfc71e2c5cdca6fb` |
| catalogue | 26 | 26 | 0 | 0 | PASS | [TRX](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/final-catalogue/results.trx>) `1ddbc8e93c15e7355bf36926a23af2d2745918cdceb22681a3a14df82468b023` |
| 合计 | 323 | 320 | 3 | 0 | 候选首次运行 | [分组与逐例明细](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/dotnet-summary.json>) |

只有失败组在固定主线树上作一次对照。菜单键冲突保留原组夹具顺序。断言名、数据库状态、消息与测试调用位置见对照原件。[逐项失败对照](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/backend-comparison.json>)。

| 组 | 基线通过/总数 | 同轮核对 | 基线原件及 SHA-256 |
| --- | --- | --- | --- |
| operations | 0/1 | PRE_EXISTING。`Operations_actual_Program_login_csrf_current_owner_and_transport_contracts` `LOCATION_CONTROL_UNAVAILABLE` | [TRX](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/baseline-operations/results.trx>) `6e08da6b8a671fa22f43f5fb29bd3a2e44982570ab6dcd8be9bea15010a616e6` |
| routing | 29/30 | PRE_EXISTING。`EngineeringRouting_legacy_preview_uses_actual_rows_keeps_decimal_originals_and_rejects_changed_import` `23505: duplicate key value violates unique constraint "PK_Sys_Menus"` | [TRX](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/baseline-routing/results.trx>) `50a6384adf02b45d782449c387274f314367f30f959949f173854faaf3cc3796` |
| configuration | 0/1 | PRE_EXISTING。`ConfigurationRule_forward_migration_preserves_legacy_configuration_original_candidate_and_grants` `42703: column "AuditAtUtc" of relation "Sys_FieldAuditLogs" does not exist` | [TRX](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/baseline-configuration/results.trx>) `4ed6aed6c0bd9e41e6784ede3212999946c8c036138e3681f85b13bdec025ab4` |

## 前端

| 范围 | 测试文件 | Vitest 套件通过/总数 | 用例通过/失败/跳过 | 原件及 SHA-256 |
| --- | --- | --- | --- | --- |
| final-web-focused | 5 | 5/5 | 47/0/0 | [Vitest JSON](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/final-web-focused/vitest.json>) `63a1b8e28b552d87324d0aa13a41f1165e4778e44e6992ba91deb48045316b10` |
| final-web-full | 404 | 786/791 | 3593/3/0 | [Vitest JSON](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/final-web-full/vitest.json>) `39016220166293440549642cd00eed6d1f4c603ce667725f952f4d3bec9a38f3` |
| baseline-web | 3 | 1/6 | 8/3/0 | [Vitest JSON](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/baseline-web/vitest.json>) `c8ab9d091709b54c9801bba5b501a80c301f9ee03069f94576b19f5c7d5d4c4f` |

三张业务页覆盖逐位置编辑与专业确认、主体及权限版本变更丢弃迟到响应、禁止读取摘要不符的历史结果、冻结前来源复核与原键恢复。受影响回归另含制造、质量规格页面。全量前端分类 `PRE_EXISTING`。[运行和对照](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/web-summary.json>)。

- `src/main.spec.ts`。`permission preload at application startup does not issue protected requests from login with a stale authenticated marker`、`permission preload at application startup retains preload on an authenticated workspace`
- `src/views/wms/StockQcOwner.spec.ts`。`(suite)`
- `src/views/space/__tests__/SpaceHomeView.spec.ts`。`Space 首页语言包刷新 缓存立即显示，初始化仍拉取新增 Space 词条并刷新缓存`

全量 404 个测试文件。3 个失败断言分别为 main.spec.ts 中 2 个、SpaceHomeView.spec.ts 中 1 个。另有 StockQcOwner.spec.ts 在收集阶段因 vue-i18n 模拟缺少 createI18n 导出而失败，该文件没有计入已运行的 3,596 个用例。固定主线在相同文件、用例和诊断处复现，三个测试文件的 Git blob 均相同。[逐条诊断正文](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/comparison.json>)。

`vue-tsc --build --force` 退出码 0。[日志](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/final-web-full/vue-tsc.log>) `e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855`。

`Vite build` 退出码 0。[日志](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/final-web-full/vite.log>) `0f40281156b4251b8df114beb22a8f86801ac5d6ff5d15ded1d7863935e4a4bc`。

## 原件与正反验收

| 正例、反例或不变量 | 实际用例 | 结果 |
| --- | --- | --- |
| 同一工程产品的两个产出按发生位置和生成工序独立保存，逐个输入及规格可追 | `OutputRelations_complete_native_graph_repeated_product_exact_wire_and_professional_currentness` | Passed |
| 同一 EBOM 在两个厂区分别采用准确路线、MBOM、规格和专业确认 | `Wp0510_two_sites_have_independent_qualified_views_for_one_exact_engineering_bom` | Passed |
| 经确认的经营物料、逐位置选项、工厂与工程规格准确匹配 | `Wp0510_business_occurrences_adopt_exact_site_mapping_and_owner_option_qualification` | Passed |
| 中间物流具有方向，无输入工序有原专业依据 | `OutputRelations_legitimate_native_no_input_basis_and_intermediate_flow_remain_legal` | Passed |
| 旧单 PRODUCT 的原生 Manifest 字节、摘要和参考归档黄金向量 | `Wp0510_single_product_native_manifest_preserves_exact_golden_bytes_and_digest` | Passed |
| 独立关系与绑定域摘要、原 Manifest 与精确配置在绑定投影中相符 | `EngineeringBaseline_output_binding_mapping_preserves_native_manifest_and_complete_relation_without_claiming_internal_freeze` | Passed |
| 缺投入、错工序、孤立中间输出、无主产品、异配置及遗漏 EBOM 发生位置 | `Wp0510_unmapped_edges_and_orphan_primary_fail_before_any_relation_receipt` | Passed |
| 无输入依据缺失、非独立角色、来源产品或规格不匹配 | `OutputRelations_independent_role_complete_inputs_spec_product_and_no_input_proof_boundaries` | Passed |
| 同一修订下父配置混用、存在未核准位置时专业确认失败 | `Wp0510_mixed_parent_configuration_and_unqualified_position_cannot_be_signed` | Passed |
| 增减项证据、单位准确版本及比率，跨维度缺权威来源时拒签并留原提议 | `Wp0510_missing_factory_mapping_exclusions_and_units_require_their_exact_owners` | Passed |
| 主产物及副产物规格独立，准确投入至工序映射缺失时拒签，不产生现场事务 | `Wp0510_primary_and_byproduct_definitions_preserve_quality_and_execution_boundaries` | Passed |
| 只改一个输出数量使旧检查失效，逐位置差异与原分组均可读，历史摘要不符返回 412 | `Wp0510_output_change_invalidates_check_and_identifies_each_occurrence_in_diff` | Passed |
| 检查采用准确 EBOM、MBOM、路线和主产品，额外组成拒绝，物理资格保持待核 | `OutputRelations_source_check_carries_separate_originals_and_keeps_physical_gates` | Passed |
| 配置修改和原生规格撤回影响现行可用性，保留签署时原件 | `OutputRelations_current_configuration_and_current_native_specification_withdrawal_invalidate_use` | Passed |
| 来源撤回使评审候选预览失效，再提交冻结仍受最终门约束 | `EngineeringBaseline_withdrawn_technical_source_rejects_new_freeze_and_leaves_no_original_effect` | Passed |
| 旧单 PRODUCT 基线准确可读，要求多输出时返回 REQUIRED_OUTPUT_MAPPING | `EngineeringBaseline_native_freeze_preserves_exact_originals_members_manifest_review_and_recovery` | Passed |
| 40001 在关系已插入后中止事务，整笔重试获得一版、一个控制和原键回执 | `Wp0510_serialization_interruption_after_insert_retries_original_command_once` | Passed |
| 不同连接并发撤回保留单一决定，租户与父对象授权在最终点复核 | `OutputRelations_two_connection_withdrawal_CAS_and_tenant_boundary` | Passed |
| 撤权后禁止原件与原键回执披露，最终点来源变化使操作回滚 | `OutputRelations_final_source_change_rolls_back_and_revocation_denies_originals` | Passed |
| 写入最终点异常回滚关系、控制和原结果 | `OutputRelations_write_final_authority_failure_rolls_back_original_control_and_journal` | Passed |
| 真实本机 HTTP、CSRF、现行专业权限、历史原键与过期 Etag | `OutputRelations_Program_HTTP_CSRF_exact_original_recovery_and_professional_actions` | Passed |

既有单 PRODUCT 参考归档 SHA-256 为 `1bae6ee316c113c92b1ab746a1c4401197727e0a751ace413a1da25034725b5c`。8 个接受向量从规范文本和 UTF-8 十六进制还原，完整 SHA-256 和逐项摘要均相符。V01 为 2,298 字节，摘要 `b491a7df8741882f7a65080186c383de979551debcb0880dbe2855aead551264`。V06、V07 归档给出拒绝结果，无可比字节，未将其计入产品负例通过数。候选与主线的原生 Manifest 编码器为同一 Git blob。[黄金向量逐项原件](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/golden-candidate/verified.json>)。

从真实测试导出的 ENG-OUTPUT-RELATIONS/1 与 ENG-BASELINE-OUTPUT-BINDING/1 通过独立 Draft 2020-12 Schema 校验。复算 NativeRef 长度与 SHA-256、逐集合闭包、关系域及绑定域摘要，核对同一配置、主 PRODUCT 与原 Manifest。双输出关系域摘要 `6e5d9424e24bde584c287f5ea818935b8cad695c0e7b3d7cc4dd031b6beb1f62`，绑定域摘要 `709fd43ad7f7867a23a0bbc73febf4772997f712ae18feedf8fdb19d2e1ddb49`。绑定投影用例固定的 Manifest 摘要 `98d14dcb6556c00537673886cf637a8a277e60b1e6af825bb557b5cd871ba0fb`。[校验与各文件 SHA-256](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/wire-verification.json>)。

[wire-native.json](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/wire-native.json>) · [binding-native.relations.json](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/binding-native.relations.json>) · [binding-native.manifest.json](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/binding-native.manifest.json>) · [binding-native.json](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/binding-native.json>)。

## 原 AC 与接续

三目标 226 项分配去重后共 135 条原 AC。按本轮完整原场景，17 条 SIMULATED PASS，118 条 NOT_RUN。每条未运行项列有未完成卡及原因。两条必需修订验收另列。原逐条断言、引用用例与核对表保存在原件目录。[原断言、测试及分配](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/original-ac-inventory.json>)。

| 原 AC | 目标 | 原场景 | 本轮完整场景 | 已验证部分或未完成归属及理由 |
| --- | --- | --- | --- | --- |
| `AC-SUP-001` | PROD | 同一工程Item不同Site经营映射 | SIMULATED PASS | 沿 WP05-02 双 Owner、经营入口及同码跨厂原例复验。 |
| `AC-SUP-002` | PROD | 名称一致不证明身份 | SIMULATED PASS | 沿 WP05-02 双 Owner、经营入口及同码跨厂原例复验。 |
| `AC-PLM-FB01-025` | PROD、BOM、ROU | 采购成品的有据例外 | NOT_RUN | WP05-11、WP05-12、WP05-32、WP05-42。本卡有据的采购成品 BOM 不适用已定向检查，接续完整技术包、冻结与用途。 |
| `AC-PLM-FB01-026` | PROD、BOM、ROU | 自制工艺缺失不是例外 | NOT_RUN | WP05-11、WP05-12。接续自制必需工艺检查和冻结否决。 |
| `AC-PLM-FB01-027` | PROD、BOM、ROU | 工具规格与实例分开 | NOT_RUN | WP05-06、WP05-32、WP05-42。接续规格和实物工具实例的后验使用。 |
| `AC-PLM-PG04-A173` | PROD | 候选身份关系不成为新经营主账｜正常路径 | SIMULATED PASS | 沿 WP05-02 双 Owner、经营入口及同码跨厂原例复验。 |
| `AC-PLM-PG04-A174` | PROD | 候选身份关系不成为新经营主账｜指定边界 | SIMULATED PASS | 沿 WP05-02 双 Owner、经营入口及同码跨厂原例复验。 |
| `AC-PLM-PG04-A175` | PROD | 采用映射核验身份而非名称｜正常路径 | SIMULATED PASS | 沿 WP05-02 双 Owner、经营入口及同码跨厂原例复验。 |
| `AC-PLM-PG04-A176` | PROD | 采用映射核验身份而非名称｜指定边界 | SIMULATED PASS | 沿 WP05-02 双 Owner、经营入口及同码跨厂原例复验。 |
| `AC-CFG-001` | BOM、ROU | 工程与经营身份各自可追 | NOT_RUN | WP05-39。本卡运行制造下游准确映射、成员及版本差异。完整配置入口须固定工程与经营双方原件。 |
| `AC-CFG-002` | BOM、ROU | 同名对象不能自动合并 | NOT_RUN | WP05-39。本卡运行制造下游准确映射、成员及版本差异。配置 Owner 须拒绝按两厂同名零件自动合并。 |
| `AC-CFG-003` | BOM、ROU | 重复零件不同位置正确保留 | SIMULATED PASS | 沿 WP05-09 同一材料两个发生位置与只改右侧的后继用量原例复验。 |
| `AC-CFG-004` | BOM、ROU | 循环结构不进入有效配置 | NOT_RUN | WP05-11、WP05-12。本卡验证循环形成缺项，完整技术包与冻结决定点仍待运行。 |
| `AC-CFG-005` | BOM、ROU | 工厂视图合理不同 | SIMULATED PASS | 同一原始 EBOM 支持两厂独立路线、MBOM、逐输出规格与专业确认。 |
| `AC-CFG-006` | BOM、ROU | 未解释缺行不能转换完成 | SIMULATED PASS | 缺失原工程位置不能建成闭包，标为排除还须有专业依据。 |
| `AC-CFG-007` | BOM、ROU | 技术工艺与实际工艺分别追踪 | NOT_RUN | WP08-03、WP08-07。接续技术版与真实工单工序、实际报工的关联核对。 |
| `AC-CFG-008` | BOM、ROU | 新工艺不改旧WO历史 | NOT_RUN | WP08-03、WP08-07。接续技术版与真实工单工序、实际报工的关联核对。 |
| `AC-CFG-009` | BOM、ROU | 合法选项形成可追配置 | NOT_RUN | WP05-39。接续 CFG 全范围规则选项、匹配与冲突裁决。 |
| `AC-CFG-010` | BOM、ROU | 缺必选不默认补齐 | NOT_RUN | WP05-39。接续 CFG 全范围规则选项、匹配与冲突裁决。 |
| `AC-CFG-011` | BOM、ROU | 单向替代受限 | NOT_RUN | WP05-39。接续 CFG 全范围规则选项、匹配与冲突裁决。 |
| `AC-CFG-012` | BOM、ROU | 临时替代不改永久BOM | NOT_RUN | WP05-29、WP05-26。接续临时偏离与永久工程变更的独立决定。 |
| `AC-CFG-013` | BOM、ROU | 跨Site明确共存 | NOT_RUN | WP05-39。接续 CFG 全范围规则选项、匹配与冲突裁决。 |
| `AC-CFG-014` | BOM、ROU | 序列范围无顺序不可猜 | NOT_RUN | WP05-39。接续 CFG 全范围规则选项、匹配与冲突裁决。 |
| `AC-CFG-015` | BOM、ROU | 技术匹配但无用途许可 | NOT_RUN | WP05-32。接续适用结果与 REL 用途授权。 |
| `AC-CFG-016` | BOM、ROU | 两个不兼容目标不能选最高版 | NOT_RUN | WP05-39。接续 CFG 全范围规则选项、匹配与冲突裁决。 |
| `AC-CFG-017` | BOM、ROU | 同物料不同Baseline并存 | NOT_RUN | WP08-08、WP10-17。接续真实产出与批次谱系。 |
| `AC-CFG-018` | BOM、ROU | 计划不能填实际 | NOT_RUN | WP08-08、WP10-17。接续真实产出与批次谱系。 |
| `AC-CFG-019` | BOM、ROU | 分Site受控共存 | NOT_RUN | WP05-36、WP05-40。接续分场所实际采用、回退及重新授权。 |
| `AC-CFG-020` | BOM、ROU | 回退不恢复旧许可 | NOT_RUN | WP05-36、WP05-40。接续分场所实际采用、回退及重新授权。 |
| `AC-PLM-PG03-M001` | BOM | 同品号两个产出位置分别保存 | SIMULATED PASS | 相同主产品在两道工序保留两条输出，技术关系保存没有产生工单、基线或库存事务。 |
| `AC-PLM-PG03-M002` | BOM | 已批准组不可被编辑覆盖 | NOT_RUN | WP05-12、WP08-08。本卡核已确认版只读与后继差异。冻结组将副产物 B 改 C 后，旧批次名称须随冻结与真实产出复核。 |
| `AC-PLM-PG03-M003` | BOM | 副产物并不表示质量不良 | SIMULATED PASS | 主产物与副产物分别采用原规格，专业确认只供技术引用，实际检验、生产和库存无新增。 |
| `AC-PLM-PG03-M004` | BOM | 必需输出身份缺失 | NOT_RUN | WP05-11、WP08-08。缺身份或准确规格已阻断技术关系。实际发生的 B 异常仍须沿受控技术包与现场记录核验。 |
| `AC-PLM-PG03-M005` | BOM | 一对多映射保持真实差异 | NOT_RUN | WP08-07、WP08-08。定向验证带方向的中间物流及独立 B 规格。完整原例一笔投入同时产生 A、B 和中间物流及现场投料、产出对照仍待执行。 |
| `AC-PLM-PG03-M006` | BOM | 缺工厂组合依据 | SIMULATED PASS | 两个独立已批规格不能替代现场的投入与生成工序映射，原规格仍能按版本读取。 |
| `AC-PLM-PG03-M007` | BOM | 共同Baseline下输出分别可辨 | NOT_RUN | WP05-12、WP08-03。接续共同基线与实际工单的逐产出固定。 |
| `AC-PLM-PG03-M008` | BOM | 后继B规格不回写旧产物 | NOT_RUN | WP05-12、WP08-03。接续共同基线与实际工单的逐产出固定。 |
| `AC-PLM-PG03-M009` | BOM | 理论70/20不生成真实产出 | NOT_RUN | WP08-07。本卡保留原技术配比与分母。现场提交计量和良率须由实际报工复核。 |
| `AC-PLM-PG03-M010` | BOM | 产率无分母不能批准使用 | NOT_RUN | WP08-07。分母来源及计量未知时，实际报工 Owner 仍须拒绝分摊并保留事实。 |
| `AC-PLM-PG03-M011` | BOM | 100kg边界差额5保持未知 | NOT_RUN | WP08-07、WP08-09。接续真实计量、差额及中间物流守恒。 |
| `AC-PLM-PG03-M012` | BOM | 中间物不能重复加到最终产出 | NOT_RUN | WP08-07、WP08-09。接续真实计量、差额及中间物流守恒。 |
| `AC-PLM-PG03-M017` | BOM | 同一B回执重送三次 | NOT_RUN | WP08-08、WP08-09。接续真实产出事件、去重与累计更正。 |
| `AC-PLM-PG03-M018` | BOM | 未计划输出不能被丢弃 | NOT_RUN | WP08-08、WP08-09。接续真实产出事件、去重与累计更正。 |
| `AC-PLM-PG03-M019` | BOM | 明确零与尚未回传区分 | NOT_RUN | WP08-08、WP08-09。接续真实产出事件、去重与累计更正。 |
| `AC-PLM-PG03-M020` | BOM | 累计10后12不是22 | NOT_RUN | WP08-08、WP08-09。接续真实产出事件、去重与累计更正。 |
| `AC-PLM-PG03-M021` | BOM | 产出70而只入库50 | NOT_RUN | WP10-15。接续真实 WMS 入库数量与原请求恢复。 |
| `AC-PLM-PG03-M022` | BOM | 入库响应丢失不重建生产 | NOT_RUN | WP10-15。接续真实 WMS 入库数量与原请求恢复。 |
| `AC-PLM-PG03-M023` | BOM | 合格A不能覆盖B用途缺项 | NOT_RUN | WP08-08、WP05-42。接续逐产出质量状态、谱系与专业用途。 |
| `AC-PLM-PG03-M024` | BOM | 降级不是多生产一份物料 | NOT_RUN | WP08-08、WP05-42。接续逐产出质量状态、谱系与专业用途。 |
| `AC-PLM-PG03-A015` | BOM | 两位置同件仍分开修订 | SIMULATED PASS | 沿 WP05-09 同一材料两个发生位置与只改右侧的后继用量原例复验。 |
| `AC-PLM-PG03-A016` | BOM | 无权直接改Frozen结构 | NOT_RUN | WP05-12。接续已冻结结构的后继与直接改写拒绝。 |
| `AC-PLM-PG03-A017` | BOM、ROU | 有据的工厂制造差异可批准 | SIMULATED PASS | 制造增减项与单位换算固定原批准文档、精确单位及共同基准，再由独立专业角色确认。 |
| `AC-PLM-PG03-A018` | BOM、ROU | 无来源系数不可批准 | SIMULATED PASS | 跨维度无权威系数时保留原输入与拟换算依据，确认失败。 |
| `AC-PLM-PG03-A021` | BOM | 无未解释重叠的规则可批准 | NOT_RUN | WP05-39。本卡覆盖材料范围重叠显式替换，接续完整 CFG 规则域的专业批准。 |
| `AC-PLM-PG03-A022` | BOM | 重叠规则不能按后保存优先 | NOT_RUN | WP05-39。本卡覆盖材料范围重叠显式替换，接续完整 CFG 规则域的专业批准。 |
| `AC-PLM-FB01-013` | BOM、ROU | 新规则不改旧Baseline | NOT_RUN | WP05-12、WP05-39。接续已冻结基线、后继规则与新活动解析。 |
| `AC-PLM-FB01-014` | BOM、ROU | MATCH无REL许可 | NOT_RUN | WP05-32、WP05-42。接续历史采用、当前用途授权及后验条件。 |
| `AC-PLM-FB01-015` | BOM、ROU | 历史采用与当前受阻并存 | NOT_RUN | WP05-32、WP05-42。接续历史采用、当前用途授权及后验条件。 |
| `AC-PLM-PG04-A067` | BOM、ROU | 配置上下文只引用权威产品身份｜正常路径 | NOT_RUN | WP05-39。本卡运行制造下游准确映射、成员及版本差异。配置入口须固定 E@2、经营物料与原双边映射。 |
| `AC-PLM-PG04-A068` | BOM、ROU | 配置上下文只引用权威产品身份｜指定边界 | NOT_RUN | WP05-39。本卡运行制造下游准确映射、成员及版本差异。配置入口须拒绝仅有显示名的临时产品。 |
| `AC-PLM-PG04-A069` | BOM、ROU | 两侧映射以身份与范围证明而非名称｜正常路径 | NOT_RUN | WP05-39。本卡运行制造下游准确映射、成员及版本差异。配置 Owner 须选择各厂区各自的有效映射和适用范围。 |
| `AC-PLM-PG04-A070` | BOM、ROU | 两侧映射以身份与范围证明而非名称｜指定边界 | NOT_RUN | WP05-39。本卡运行制造下游准确映射、成员及版本差异。配置 Owner 须对同码异规格的自动合并作出独立决定。 |
| `AC-PLM-PG04-A071` | BOM、ROU | 结构循环/未知需要显式阻塞｜正常路径 | NOT_RUN | WP05-11、WP05-12。接续全层级结构复核、未知项与冻结门。 |
| `AC-PLM-PG04-A072` | BOM、ROU | 结构循环/未知需要显式阻塞｜指定边界 | NOT_RUN | WP05-11、WP05-12。接续全层级结构复核、未知项与冻结门。 |
| `AC-PLM-PG04-A073` | BOM、ROU | 视图差异可存在但不能靠删行完成｜正常路径 | SIMULATED PASS | 制造增项及排除分别核原文档和两端位置，缺项按 MapId 列示。 |
| `AC-PLM-PG04-A074` | BOM、ROU | 视图差异可存在但不能靠删行完成｜指定边界 | SIMULATED PASS | 未映射原位置仍可从制造草稿追溯，缺权威排除依据的关系不能完成。 |
| `AC-PLM-PG04-A075` | BOM、ROU | 技术修订不回写旧WO｜正常路径 | NOT_RUN | WP08-03、WP08-07。接续实际工单新旧工艺与执行证据。 |
| `AC-PLM-PG04-A076` | BOM、ROU | 技术修订不回写旧WO｜指定边界 | NOT_RUN | WP08-03、WP08-07。接续实际工单新旧工艺与执行证据。 |
| `AC-PLM-PG04-A077` | BOM、ROU | 规则编制不能发明商业选择｜正常路径 | NOT_RUN | WP05-39。接续选项来源、全局配置规则和候选专业批准。 |
| `AC-PLM-PG04-A078` | BOM、ROU | 规则编制不能发明商业选择｜指定边界 | NOT_RUN | WP05-39。接续选项来源、全局配置规则和候选专业批准。 |
| `AC-PLM-PG04-A079` | BOM、ROU | 缺选择和互斥冲突分别处理｜正常路径 | NOT_RUN | WP05-39。接续选项来源、全局配置规则和候选专业批准。 |
| `AC-PLM-PG04-A080` | BOM、ROU | 缺选择和互斥冲突分别处理｜指定边界 | NOT_RUN | WP05-39。接续选项来源、全局配置规则和候选专业批准。 |
| `AC-PLM-PG04-A081` | BOM、ROU | 替代候选不等获准技术规则｜正常路径 | NOT_RUN | WP05-39。接续选项来源、全局配置规则和候选专业批准。 |
| `AC-PLM-PG04-A082` | BOM、ROU | 替代候选不等获准技术规则｜指定边界 | NOT_RUN | WP05-39。接续选项来源、全局配置规则和候选专业批准。 |
| `AC-PLM-PG04-A083` | BOM、ROU | 规则批准不扩大临时差异范围｜正常路径 | NOT_RUN | WP05-39、WP05-29。接续有界替代决定与临时偏离。 |
| `AC-PLM-PG04-A084` | BOM、ROU | 规则批准不扩大临时差异范围｜指定边界 | NOT_RUN | WP05-39、WP05-29。接续有界替代决定与临时偏离。 |
| `AC-PLM-PG04-A085` | BOM、ROU | 技术替代不自动传递｜正常路径 | NOT_RUN | WP05-39。接续方向、完整套件、业务边界与全部规则的有界解析。 |
| `AC-PLM-PG04-A086` | BOM、ROU | 技术替代不自动传递｜指定边界 | NOT_RUN | WP05-39。接续方向、完整套件、业务边界与全部规则的有界解析。 |
| `AC-PLM-PG04-A087` | BOM、ROU | 套件规则要求完整组合｜正常路径 | NOT_RUN | WP05-39。接续方向、完整套件、业务边界与全部规则的有界解析。 |
| `AC-PLM-PG04-A088` | BOM、ROU | 套件规则要求完整组合｜指定边界 | NOT_RUN | WP05-39。接续方向、完整套件、业务边界与全部规则的有界解析。 |
| `AC-PLM-PG04-A089` | BOM、ROU | 范围空白和字符顺序均非业务规则｜正常路径 | NOT_RUN | WP05-39。接续方向、完整套件、业务边界与全部规则的有界解析。 |
| `AC-PLM-PG04-A090` | BOM、ROU | 范围空白和字符顺序均非业务规则｜指定边界 | NOT_RUN | WP05-39。接续方向、完整套件、业务边界与全部规则的有界解析。 |
| `AC-PLM-PG04-A091` | BOM、ROU | MATCH需要完整可核范围｜正常路径 | NOT_RUN | WP05-39。接续方向、完整套件、业务边界与全部规则的有界解析。 |
| `AC-PLM-PG04-A092` | BOM、ROU | MATCH需要完整可核范围｜指定边界 | NOT_RUN | WP05-39。接续方向、完整套件、业务边界与全部规则的有界解析。 |
| `AC-PLM-PG04-A093` | BOM、ROU | 补输入和规则裁决不等随选结果｜正常路径 | NOT_RUN | WP05-39。接续方向、完整套件、业务边界与全部规则的有界解析。 |
| `AC-PLM-PG04-A094` | BOM、ROU | 补输入和规则裁决不等随选结果｜指定边界 | NOT_RUN | WP05-39。接续方向、完整套件、业务边界与全部规则的有界解析。 |
| `AC-PLM-PG04-A095` | BOM、ROU | 实际谱系不能由计划或当前主数据填造｜正常路径 | NOT_RUN | WP08-08、WP10-17。接续真实批次的实际谱系和差异处置。 |
| `AC-PLM-PG04-A096` | BOM、ROU | 实际谱系不能由计划或当前主数据填造｜指定边界 | NOT_RUN | WP08-08、WP10-17。接续真实批次的实际谱系和差异处置。 |
| `AC-PLM-PG04-A097` | BOM、ROU | 实际不符必须保留并回原Owner｜正常路径 | NOT_RUN | WP08-08、WP10-17。接续真实批次的实际谱系和差异处置。 |
| `AC-PLM-PG04-A098` | BOM、ROU | 实际不符必须保留并回原Owner｜指定边界 | NOT_RUN | WP08-08、WP10-17。接续真实批次的实际谱系和差异处置。 |
| `AC-PLM-PG04-A099` | BOM、ROU | 多个合法备选需明确选择｜正常路径 | NOT_RUN | WP05-39、WP05-32。接续多个合法候选、覆盖不足及用途授权。 |
| `AC-PLM-PG04-A100` | BOM、ROU | 多个合法备选需明确选择｜指定边界 | NOT_RUN | WP05-39、WP05-32。接续多个合法候选、覆盖不足及用途授权。 |
| `AC-PLM-PG04-A101` | BOM、ROU | 可见范围不代表完整规则范围｜正常路径 | NOT_RUN | WP05-39、WP05-32。接续多个合法候选、覆盖不足及用途授权。 |
| `AC-PLM-PG04-A102` | BOM、ROU | 可见范围不代表完整规则范围｜指定边界 | NOT_RUN | WP05-39、WP05-32。接续多个合法候选、覆盖不足及用途授权。 |
| `AC-PLM-PG04-A103` | BOM、ROU | 切换计划按真实范围而非筛选结果｜正常路径 | NOT_RUN | WP05-36、WP05-40。接续全范围切换、采用回执及后继依赖重评。 |
| `AC-PLM-PG04-A104` | BOM、ROU | 切换计划按真实范围而非筛选结果｜指定边界 | NOT_RUN | WP05-36、WP05-40。接续全范围切换、采用回执及后继依赖重评。 |
| `AC-PLM-PG04-A105` | BOM、ROU | 实际切换与受控回退不由状态强制传播｜正常路径 | NOT_RUN | WP05-36、WP05-40。接续全范围切换、采用回执及后继依赖重评。 |
| `AC-PLM-PG04-A106` | BOM、ROU | 实际切换与受控回退不由状态强制传播｜指定边界 | NOT_RUN | WP05-36、WP05-40。接续全范围切换、采用回执及后继依赖重评。 |
| `AC-PLM-PG04-A107` | BOM、ROU | 规则变化需要显式依赖重评｜正常路径 | NOT_RUN | WP05-36、WP05-40。接续全范围切换、采用回执及后继依赖重评。 |
| `AC-PLM-PG04-A108` | BOM、ROU | 规则变化需要显式依赖重评｜指定边界 | NOT_RUN | WP05-36、WP05-40。接续全范围切换、采用回执及后继依赖重评。 |
| `AC-PLM-PG04-A109` | BOM、ROU | 后继采用需当前条件和旧后果依据｜正常路径 | NOT_RUN | WP05-36、WP05-40。接续全范围切换、采用回执及后继依赖重评。 |
| `AC-PLM-PG04-A110` | BOM、ROU | 后继采用需当前条件和旧后果依据｜指定边界 | NOT_RUN | WP05-36、WP05-40。接续全范围切换、采用回执及后继依赖重评。 |
| `AC-PLM-LR02-033` | BOM、ROU | 方向明确的单向规则 | NOT_RUN | WP05-39。本卡只运行 BOM 经营材料位置的有向决定，接续完整 CFG/LCM 原操作及判断。 |
| `AC-PLM-LR02-034` | BOM、ROU | 无证据的逆向 | NOT_RUN | WP05-39。本卡只运行 BOM 经营材料位置的有向决定，接续完整 CFG/LCM 原操作及判断。 |
| `AC-PLM-LR02-035` | BOM、ROU | 两段不证明传递 | NOT_RUN | WP05-39。本卡只运行 BOM 经营材料位置的有向决定，接续完整 CFG/LCM 原操作及判断。 |
| `AC-PLM-LR02-036` | BOM、ROU | 两件套不得缺一 | NOT_RUN | WP05-39。本卡只运行 BOM 经营材料位置的有向决定，接续完整 CFG/LCM 原操作及判断。 |
| `AC-PLM-LR02-037` | BOM、ROU | 客户乙不能借甲范围 | NOT_RUN | WP05-39。本卡只运行 BOM 经营材料位置的有向决定，接续完整 CFG/LCM 原操作及判断。 |
| `AC-PLM-LR02-038` | BOM、ROU | 备选与冲突分开 | NOT_RUN | WP05-39。本卡只运行 BOM 经营材料位置的有向决定，接续完整 CFG/LCM 原操作及判断。 |
| `AC-PLM-LR02-039` | BOM、ROU | 相邻时间边界 | NOT_RUN | WP05-39。本卡只运行 BOM 经营材料位置的有向决定，接续完整 CFG/LCM 原操作及判断。 |
| `AC-PLM-LR02-040` | BOM、ROU | 输入或来源覆盖不足 | NOT_RUN | WP05-39。本卡只运行 BOM 经营材料位置的有向决定，接续完整 CFG/LCM 原操作及判断。 |
| `AC-PLM-LR02-041` | BOM、ROU | 受限规则的更窄采用 | NOT_RUN | WP05-40、WP05-36。接续 LCM 有界采用、旧实绩与原 Owner 回执。 |
| `AC-PLM-LR02-042` | BOM、ROU | LCM不能扩大规则 | NOT_RUN | WP05-40、WP05-36。接续 LCM 有界采用、旧实绩与原 Owner 回执。 |
| `AC-PLM-LR02-043` | BOM、ROU | 已准选项不强制新基线 | NOT_RUN | WP05-40、WP05-36。接续 LCM 有界采用、旧实绩与原 Owner 回执。 |
| `AC-PLM-LR02-044` | BOM、ROU | 旧WO不自动替换 | NOT_RUN | WP05-40、WP05-36。接续 LCM 有界采用、旧实绩与原 Owner 回执。 |
| `AC-PLM-LR02-045` | BOM、ROU | 新版不覆盖旧选择 | NOT_RUN | WP05-40、WP05-36。接续 LCM 有界采用、旧实绩与原 Owner 回执。 |
| `AC-PLM-LR02-046` | BOM、ROU | 撤回兼容依据后的已用对象 | NOT_RUN | WP05-40、WP05-36。接续 LCM 有界采用、旧实绩与原 Owner 回执。 |
| `AC-PLM-LR02-047` | BOM、ROU | 临时B替A联合三合同 | NOT_RUN | WP05-29、WP08-18。接续临时偏离和制造使用多合同准入。 |
| `AC-PLM-LR02-048` | BOM、ROU | 无合格替代也可保留停用问题 | NOT_RUN | WP05-40。接续停用问题和无替代的开放责任。 |
| `AC-PLM-PG05-X001` | BOM | 技术套件已证而现场C未到：不把两层齐套混为一体 | NOT_RUN | WP05-39、WP08-03。接续技术套件完整性与现场实物齐套的独立决定。 |
| `AC-PLM-PG05-X002` | BOM | 缺C的必要技术证据：不能批准部分组合为整套 | NOT_RUN | WP05-39、WP08-03。接续技术套件完整性与现场实物齐套的独立决定。 |
| `AC-PLM-PG05-X012` | BOM | 多产出B缺报：各账按自己的事件，整组不假关闭 | NOT_RUN | WP08-09、WP10-15。接续跨账缺报与全组关闭。 |
| `AC-PLM-PG03-M013` | ROU | 一个根过程两个输出行 | NOT_RUN | WP05-33、WP08-03。本卡保留两个产出及生成工序。共同根意图、一份输入预约和同一实际工单由后续入口核验。 |
| `AC-PLM-PG03-M014` | ROU | 不可分运行不能靠分单拼许可 | NOT_RUN | WP05-33、WP08-04。不可分共同过程需同时证明两产出的强制制造前置。 |
| `AC-PLM-PG03-M015` | ROU | 限定试制与未来销售分别审查 | NOT_RUN | WP05-32、WP05-42。本次限定试制与未来销售的用途条件分别裁决。 |
| `AC-PLM-PG03-M016` | ROU | 已得输入预约但操作次数未知 | NOT_RUN | WP05-33、WP08-07。必需操作次数未知须阻止建单并保留输入预约及原键。 |
| `AC-PLM-PG03-M025` | ROU | 停B需求但过程已真实发生 | NOT_RUN | WP08-15。停止需求后由 MES 证明已经发生的共同投入与未知 B 产出。 |
| `AC-PLM-PG03-M026` | ROU | 部分Owner失联不等无产出 | NOT_RUN | WP08-15、WP05-28。外协后果缺失时原执行及变更责任仍需明确保留。 |
| `AC-PLM-PG03-M027` | ROU | 120预约100投入20安全终结 | NOT_RUN | WP05-35、WP05-28。按原用量终结证明核 REL 数量余量和 ECM 库存义务。 |
| `AC-PLM-PG03-M028` | ROU | 关闭后到达新产出更正 | NOT_RUN | WP08-09、WP05-28。迟到真实更正须保留旧关闭和后继差额处置。 |
| `AC-PLM-PG03-M029` | ROU | 改B工序需核共同过程 | NOT_RUN | WP05-25、WP05-26。B 工序变化需触发对共同过程和 A 既有报告的影响分析。 |
| `AC-PLM-PG03-M030` | ROU | 明确无影响范围可以有限复用 | NOT_RUN | WP05-24、WP05-26。工程和 VER 分别证明未受影响的可复用要求范围。 |
| `AC-PLM-PG03-M031` | ROU | A通过B缺证 | NOT_RUN | WP05-24。技术验证须逐产出展示 A 已满足和 B 缺件，组关闭另判。 |
| `AC-PLM-PG03-M032` | ROU | 换Baseline仍保留旧输出身份 | NOT_RUN | WP05-22、WP08-08。后继验证计划及旧产出批的身份各自沿原基线。 |
| `AC-PLM-PG03-A019` | ROU | 技术规格齐备可提交受控版本 | NOT_RUN | WP05-11、WP05-12。工序输入和工具规格可固定独立原件，作业文档及完整配置包进入受控版本另验。 |
| `AC-PLM-PG03-A020` | ROU | 机器在线不能替缺作业规范 | NOT_RUN | WP05-11、WP08-01。本卡保留缺参数证据，机器在线与正式技术包缺规范的联合负例另验。 |

| 必需修订验收 | 本卡已验证部分 | 未完成出口 |
| --- | --- | --- |
| PE-ENG-MULTI-OUTPUT-MANIFEST-POS | 同产品两个发生位置、两道生成工序、独立关系和绑定投影摘要，原 Manifest 保持原字节。 | 完整场景 NOT_RUN。WP05-12 在同一内部制造 Freeze 事务固定评审、配置、原 Manifest 与新关系，然后核消费者。 |
| PE-ENG-MULTI-OUTPUT-MANIFEST-NEG | 缺输入、缺工序、孤立或异配置图被拒，旧单 PRODUCT 基线要求多输出时返回 422，历史原件按原版回读。 | 完整场景 NOT_RUN。WP05-12 验证内部制造 Freeze 的事务拒绝、旧绑定缺项及跨消费者不可后补。 |

## 集中审查与开发定向记录

产品提交与派工主线逐文件审查 40 个路径，核对逐位置闭包、来源资格、历史兼容、租户与主体、权限字段、原键和事务。差异空白检查通过。DEV-2 文件交集为 0，四个 ERP 锁定文件、FILE 提供者、Program.cs、原卡、台账与迁移路径变更数均为 0。两侧工作流事件及实际路径已本地核对。[原件](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/candidate-scope-review.json>) · [原件](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/candidate-workflows.json>)。

首份不变量草稿已留存。六项直接前置与其递归和拆分余卡均核过 DONE。Main 逐项核实其交付 SHA 在派工基线祖先链，Platform 前置核实至 `a07edc24160d10cb1e3936cc6f495ad4195dd8f0`。DEV-2 登记和互斥资源在开工、候选与交付时分别核对。[原件](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/invariants-before-code.md>) · [原件](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/development-gates.json>) · [原件](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/candidate-gates.json>)。

开发期一条经营映射用例遇到夹具菜单主键重复，已改走已有菜单授权方法。一次开发编译在接口参数调整期间读取了不一致的源码，随后在稳定源码上重新构建成功。早期结果只用于诊断。提交前最后一轮 PostgreSQL 6/6，通过准确数量差异、完整组成、缺映射、主副产物、单位证据及绑定复核。前端最后一轮 3 个套件 27/27。[原件](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/dev-new2/results.trx>) · [原件](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/dev-target3/build-result.json>) · [原件](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/dev-target5/results.trx>) · [原件](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/dev-web-2/vitest.json>)。

前端对照逐条去掉临时目录栈信息、保留诊断正文并核定失败测试文件的源码 blob。后端对照保留 SQLSTATE、测试位置与原消息。[原件](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/comparison.json>) · [原件](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/backend-diagnostic-check.json>)。

黄金字节比对工具首次在 Windows 将 verified.json 也匹配为向量文件。按归档内明列的八个接受向量 ID 重新读取同一批原件，比对、Schema 与独立域摘要均通过。这次只读取既有测试原件。

原范围、上下游合同与原动作断言见 [WP05-10 原卡](../../task-plans/WP05.md#wp05-10)、[任务定义](../../task-definitions.json)、[WP05-08 交付](../WP05-08/DELIVERY.md)、[WP05-09 交付](../WP05-09/DELIVERY.md)、[原 AC 目录](../../assessments/20261011/catalogs/engineering-oa.json)、[共享消费映射](../../../design-handbook/remediation/07-shared-consumer-mappings.md)及 [封闭 Schema](../../../design-handbook/remediation/assets/shared-consumers/sidecar-1.0.0.schema.json)。

候选与固定主线的 Release 构建各有 249 条警告、0 个错误。逐文件带位置的 214 条诊断按文件名、代码和正文比对一致。[构建警告核对](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/build-warning-comparison.json>)。


## 交付核对

开工 2026-11-29T03:02:01Z，报告截点 2026-11-29T05:53:13+00:00，连续有效 10272 秒。L 卡 8 小时，停报阈值约 9 小时。登记、准备、候选实测、对照与证据核验均计时。最终提交与临时目录回收核对见外部回执。[交付时刻、分支及工作区](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/RECEIPT.md>)。

DEV-1 继续由 CP6-EXEC 占用，分支 codex/wp05-10 留给总控复核。提交后 status --porcelain 由外部回执逐字保存。远端分支和 PR 数均为 0。隔离夹具 21 个均已停机，55440–55464 残余监听 0，本轮残余进程 0，C 盘本轮临时目录已回收。[回收记录](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/cleanup.json>) · [最终工作区与资源核对](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/delivery-gates.json>) · [双侧工作流及实际变更路径](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/delivery-workflows.json>)。

以下为 `git diff --stat origin/main...HEAD`。[提交后原字节](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/final-diff-stat.txt>)。

~~~text
 .../OperationsAccessV1.OutputRelations.cs          |   5 +
 CP6.Core/Services/Integration/OperationsOwnerV1.cs |  13 +-
 .../Mes/QualitySpecificationAuthorityService.cs    |   6 +-
 .../Services/Mes/QualitySpecificationContractV1.cs |   3 +-
 .../Services/Plm/EngineeringBaselineContractV1.cs  |   8 +-
 .../Services/Plm/EngineeringBaselineOwnerV1.cs     |  53 ++-
 .../Services/Plm/EngineeringBaselineValuesV1.cs    |   9 +
 .../Plm/EngineeringManufacturingContractV1.cs      |   3 +-
 .../Plm/EngineeringManufacturingOwnerV1.cs         |   6 +-
 .../Plm/EngineeringOutputRelationsContractV1.cs    |  12 +-
 .../Plm/EngineeringOutputRelationsOwnerV1.Diff.cs  |  51 +++
 .../EngineeringOutputRelationsOwnerV1.Sources.cs   | 132 ++++++-
 .../Plm/EngineeringOutputRelationsOwnerV1.cs       |  30 +-
 .../Plm/EngineeringOutputRelationsStoreV1.cs       |   6 +-
 .../Plm/EngineeringOutputRelationsValuesV1.cs      |  26 +-
 .../Plm/EngineeringSourceCheckContractV1.cs        |   2 +-
 ...ngineeringSourceCheckService.OutputRelations.cs |  27 +-
 .../Plm/EngineeringSourceCheckService.Sources.cs   |   3 +-
 .../Services/Plm/EngineeringSourceCheckService.cs  |   5 +-
 ...EngineeringBaselineBoundariesPostgreSqlTests.cs |   6 +
 .../Erp/EngineeringBaselineHttpPostgreSqlTests.cs  |  13 +-
 .../Erp/EngineeringBaselinePostgreSqlTests.cs      |   3 +
 .../EngineeringOutputRelationsPostgreSqlTests.cs   |  16 +-
 .../Erp/Wp0510OutputRelationsPostgreSqlTests.cs    | 398 +++++++++++++++++++++
 .../Plm/EngineeringBaselinesController.cs          |   2 +-
 .../Plm/EngineeringOutputRelationsController.cs    |   6 +-
 cp6.web/src/api/mes/qualitySpecification.ts        |   1 +
 cp6.web/src/api/plm/engineeringBaselines.ts        |   8 +-
 cp6.web/src/api/plm/engineeringManufacturing.ts    |   2 +-
 cp6.web/src/api/plm/engineeringOutputRelations.ts  |   9 +-
 cp6.web/src/api/plm/engineeringSourceCheck.ts      |   2 +-
 cp6.web/src/auth/engineeringSourcePermissions.ts   |  13 +
 .../src/views/plm/EngineeringBaselinesView.spec.ts |  21 +-
 cp6.web/src/views/plm/EngineeringBaselinesView.vue |  40 ++-
 .../plm/EngineeringOutputRelationsView.spec.ts     |  59 ++-
 .../views/plm/EngineeringOutputRelationsView.vue   | 129 +++++--
 .../views/plm/EngineeringOutputSourcePicker.vue    |  14 +-
 .../views/plm/EngineeringSourceCheckView.spec.ts   |   4 +-
 .../src/views/plm/EngineeringSourceCheckView.vue   |  21 +-
 docs/development/evidence/WP05-10/DELIVERY.md      | 349 ++++++++++++++++++
 40 files changed, 1393 insertions(+), 123 deletions(-)
~~~

WP05-10 READY-FOR-REVIEW

## R1 返工开工与不变量

本轮于 2026-11-29T06:26:20Z 接续四项总控 FAIL，累计前轮 10,327 秒。DEV-1 已 resume，分支 codex/wp05-10。远端 main 为 c585aa980f08a052593b099436eddf3f31f6f9cf，按 no-ff 合入后提交 2eaabfd4700516a9e6f7ef7b0116d0af1fb06b5a，树 9df80488d912f3da34413ae924a6b419b019df5b，无文本冲突。DEV-2 当前领取 WP05-06。

1. 确认中止的 40001 每次从事务起点重新取得主体、权限与来源。采用 WP05-18 的 RetrySerialization 分类和两次尝试上限，耗尽返回 503 TECHNICAL_RETRY。未知提交继续保留原键。WMS/ERP 原执行资源沿既有入口。
2. 已知缺项在登记原键前阻断确认。确定性拒绝复用 WP05-18 definitiveRejection，持有同一写锁时只清相同操作、对象和动作的原键。可重试响应和不确定结果保留恢复身份。
3. 同组替代项以同一权威规则和当前准确选项唯一选中，核该项和实际制造引用。未选项留在路线原件中。无唯一选择、选中项缺失或实际采用未选项均拒绝确认。
4. 经营 EBOM 的排除位置可以由该 MapId 上逐位置的本厂工程映射和批准文档提供身份依据。批准与当前配置逐次复核，零个 MBOM 终点合法。无对应身份、无文档或跨厂混用继续列缺项。

本轮限定 WP05-10 组合、Baseline/SourceCheck/OutputRelations、共享 OperationsOwner，以及抽取影响的 WP05-18 组与页面。前端定向、类型检查和 Vite 各一次。全量沿用 421ac344 的已核原件，R1 受影响组合另行登记。

## R1 返工交付

结论：四项复核 FAIL 已闭合，`WP05-10 READY-FOR-REVIEW`。本节为当前交付，前文首轮原件及原 AC 接续矩阵继续保留。

- Main 基线 `c585aa980f08a052593b099436eddf3f31f6f9cf`；无冲突 no-ff 合并提交 `2eaabfd4700516a9e6f7ef7b0116d0af1fb06b5a`，父提交为首轮 `4582c80211d0c5159541c4ed8853d76b118f5a37` 与上述 Main。
- 产品候选 `4085f761efd4a65939555c081e98517dbb9ed38d`，源码树 `eb041865ba0e88b46cd9ea69747c93f3f393fec4`。组合夹具修正提交 `3c8dcc48428ef0a4a8c8db352beb3685eafa992c`，源码树 `900a608eccc2cb09896c28367573f4f92a591c66`，只改两份 R1 测试文件；产品源码与前端输入保持一致。
- 相对最新 Main 的实现差异统计：`45 files changed, 1891 insertions(+), 142 deletions(-)`；完整 `git diff --stat` 保存在集中审查原件中。交付报告补记另计，无迁移。
- R1 开始 `2026-11-29T06:26:20Z`，本次统计至 `2026-11-29T08:21:47.462436+00:00`；本轮有效用时 **1h55m27s**，加前轮 **2h52m07s**，累计 **4h47m34s**（17,254 秒）。
- [接续入口](<D:/CP6-test-artifacts/WP05-10/exec-20261129T062620Z-r1/entry.json>) · [实现前不变量原件](<D:/CP6-test-artifacts/WP05-10/exec-20261129T062620Z-r1/invariants-before-code.md>) · [完整差异集中审查及复用核验](<D:/CP6-test-artifacts/WP05-10/exec-20261129T062620Z-r1/r1-scope-review.json>)。

### 不变量、修复位置与组合证据

| 复核项 | 实际修复 | 验证 |
| --- | --- | --- |
| 确认回滚的 40001 | [OperationsOwnerV1.cs:176](../../../../CP6.Core/Services/Integration/OperationsOwnerV1.cs#L176) 直接调用主线 `EngineeringIterationService.RetrySerialization`，每次从事务起点重取主体、权限、来源和快照；两次耗尽返回 `503 TECHNICAL_RETRY`。未知提交与真实授权错误保留原协议。WMS/ERP 资源不进入新增分支。 | [Wp0510RetryPostgreSqlTests.cs:46](../../../../CP6.Tests/Erp/Wp0510RetryPostgreSqlTests.cs#L46) 在业务写入后的日志点注入 40001，逐入口核业务表回滚、原键 UNKNOWN、同键恢复和重放无副作用；14 类写路径 × 首轮后成功/两次耗尽 = **28 个组合**。 |
| 已知缺项与确定性拒绝 | [EngineeringOutputRelationsView.vue:93](../../../../cp6.web/src/views/plm/EngineeringOutputRelationsView.vue#L93) 在登记原键前拦截已知不可确认状态；[outputRelationsRecovery.ts:57](../../../../cp6.web/src/auth/outputRelationsRecovery.ts#L57) 只清本次同操作、同对象、同动作原键。[definitiveRejection.ts:1](../../../../cp6.web/src/auth/definitiveRejection.ts#L1) 是 WP05-18 函数的等价搬移；503、未知结果及声明稍后重试的响应保留。 | 页面覆盖换算缺依据 × 确认、422 × 清理、503 × 保留、外部替换原键、写前复核和 Retry-After；WP05-18 页面及其后端 17 例同时通过。 |
| 互斥替代工序 | [EngineeringOutputRelationsOwnerV1.Sources.cs:95](../../../../CP6.Core/Services/Plm/EngineeringOutputRelationsOwnerV1.Sources.cs#L95) 与 [EngineeringOutputRelationsOwnerV1.Sources.cs:242](../../../../CP6.Core/Services/Plm/EngineeringOutputRelationsOwnerV1.Sources.cs#L242) 按当前准确配置唯一选定，保留路线原件，关系采用选中工序，并核制造映射、生成工序及前置引用。 | [Wp0510ReworkPostgreSqlTests.cs:13](../../../../CP6.Tests/Erp/Wp0510ReworkPostgreSqlTests.cs#L13)：唯一选定、移除未选项均可确认；选中项缺失、多选、未定均失败封闭。 |
| 有据 EXCLUDE 经营物料 | [EngineeringOutputRelationsContractV1.cs:13](../../../../CP6.Core/Services/Plm/EngineeringOutputRelationsContractV1.cs#L13) 增加可选逐 EBOM 位置映射；[EngineeringOutputRelationsOwnerV1.Sources.cs:174](../../../../CP6.Core/Services/Plm/EngineeringOutputRelationsOwnerV1.Sources.cs#L174) 以同 MapId 的批准文档及本厂准确经营身份映射消除缺项，保存原件及水位，不要求伪造 MBOM 终点。页面支持从实际 EBOM 排除位置选择本厂映射。 | [Wp0510ReworkPostgreSqlTests.cs:73](../../../../CP6.Tests/Erp/Wp0510ReworkPostgreSqlTests.cs#L73)：零终点 + 本厂映射 + 批准文档可确认；无证明、无映射仍拒绝；文档撤回后禁止采用并保持旧原件。页面对应选择与保存用例通过。 |

逐写入口结果见 [28 个组合原件索引](<D:/CP6-test-artifacts/WP05-10/exec-20261129T062620Z-r1/retry-entry-matrix.json>)。其中关系 CREATE/REVISE/POLICY/QUALIFY/WITHDRAW/close 六类，检查 commands/close 两类，基线 freeze/cancel/successor/successor-close 四类，修订 commands/close 两类。

合入 Main 后发现双方分别定义了 `EngineeringReadActions`。主线用于实际所需动作，本卡用于当前主体的查询动作，故将本卡助手及其调用点等价命名为 `EngineeringQueryReadActions`；没有改动 WP05-18 的后端实现。唯一改动的 WP05-18 文件为 `EngineeringIterationsView.vue`，仅将上述拒绝函数搬至共享文件。无迁移、账本或 DEV-2 当前 WP05-06 文件变更。

### 定向验证及来源

环境：Windows；.NET SDK 10.0.404 Release，PostgreSQL 18.6，Node v20.19.0。全部为 SIMULATED 数据与明确文件服务夹具。PG 在 C 盘隔离根、回环端口 55440；后端、页面、复验顺序执行。每个编译快照按 Git blob 核对，并含根 `Directory.Build.props`。

| 组 | 通过/执行 | TRX SHA-256 | 原件 |
| --- | --- | --- | --- |
| WP05-10 首轮 | 11/15 | `d6d0390cf767b5f903bb21fe87b51346fe44c3d2370be8809c849f5e8e967d6f` | [TRX](<D:/CP6-test-artifacts/WP05-10/exec-20261129T062620Z-r1/r1-wp0510/results.trx>) |
| Baseline / SourceCheck | 23/23 | `be4fa48d8fc22225a31b62e283eefe8a9d25fe1777f7eeb40ff922cdad9829a4` | [TRX](<D:/CP6-test-artifacts/WP05-10/exec-20261129T062620Z-r1/r1-source-freeze/results.trx>) |
| OutputRelations | 13/13 | `2e19f126169cdcf68d966ebd7320403ab22f79955b497fd91c370bcec01f4327` | [TRX](<D:/CP6-test-artifacts/WP05-10/exec-20261129T062620Z-r1/r1-output-relations/results.trx>) |
| OperationsOwner | 20/21 | `3a64c9396d25ed1a82fd0c582e1dab6b6acfc90d05c899e2b7667fe973725751` | [TRX](<D:/CP6-test-artifacts/WP05-10/exec-20261129T062620Z-r1/r1-operations/results.trx>) |
| WP05-18 | 17/17 | `2156ddeccf95070f79dce76510c82b0fdeb08b123a6a66be5375be81d01ddcbc` | [TRX](<D:/CP6-test-artifacts/WP05-10/exec-20261129T062620Z-r1/r1-wp0518/results.trx>) |
| R1 修正后复验（两文件） | 6/6 | `0c107c84b0399f92f94c3fa9433809bd4af90949241df58983370e8a677bbf48` | [TRX](<D:/CP6-test-artifacts/WP05-10/exec-20261129T062620Z-r1/r1-wp0510-recheck/results.trx>) |

最终有效覆盖 **89 例：88 通过，1 项已知同败**。WP05-10 首轮 9 个既有用例及关系 40001 两组通过；新增 4 例失败来自夹具：产品短码被截为六字符而查询仍用长码、旧工艺夹具未登记配置读取，以及两例故障注入超过客户端默认 15 秒等待。修正后只对两份 R1 文件的 6 例复验一次，全部通过；产品实现未因此更改。相同输入的 9 个既有 WP05-10 用例及其他已通过组复用首轮结果。

OperationsOwner 唯一失败 `Operations_actual_Program_login_csrf_current_owner_and_transport_contracts`，响应 `LOCATION_CONTROL_UNAVAILABLE`。用例与错误内容同首轮和当时主线对照一致；未记为通过，未扩大本卡去修库存库位问题。[逐项同败对照](<D:/CP6-test-artifacts/WP05-10/exec-20261129T062620Z-r1/operations-baseline-reuse.json>)，主线对照 TRX SHA-256 `6e08da6b8a671fa22f43f5fb29bd3a2e44982570ab6dcd8be9bea15010a616e6`。

四个页面 **86/86** 通过，`vue-tsc --build --force` 与 Vite 均 exit 0，各运行一次。Vite 保留既有大分块提示。[页面/类型/构建汇总](<D:/CP6-test-artifacts/WP05-10/exec-20261129T062620Z-r1/r1-web/web.json>) · [vitest 原件](<D:/CP6-test-artifacts/WP05-10/exec-20261129T062620Z-r1/r1-web/vitest.json>) · [Vite 源码身份](<D:/CP6-test-artifacts/WP05-10/exec-20261129T062620Z-r1/r1-web/release-identity.json>)。前端 JSON SHA-256 `20458e7e05e04b708b3247e257856b93eee5d07fdea153f77148c0da2504e1dc`。

后端与前端首轮来源为产品树 `eb041865ba0e88b46cd9ea69747c93f3f393fec4`；组合复验来源为 `900a608eccc2cb09896c28367573f4f92a591c66`。[Git blob 对照](<D:/CP6-test-artifacts/WP05-10/exec-20261129T062620Z-r1/r1-scope-review.json>) 证明其间仅两份测试夹具变化。本轮 **未跑全量**；全量沿用首轮产品 `421ac344` 的已登记原件（.NET 320/323、前端 3593/3596，及已登记集合加载失败），R1 仅运行返工卡要求的影响面。没有将首轮同败、NOT_RUN 或其他卡的出口改写为通过；WP05-39 配置 Owner、WP05-12 多输出实际 Freeze 事务等接续归属仍见上文原 AC 矩阵。

### 审查、工作区与恢复

完整 diff 已相对 `c585aa98` 集中核对规格、质量、敏感信息和范围；`git diff --check`、`node scripts/check-workflows.mjs` 通过。[工作流静态结果](<D:/CP6-test-artifacts/WP05-10/exec-20261129T062620Z-r1/workflow-check.log>) · [最终远端核对](<D:/CP6-test-artifacts/WP05-10/exec-20261129T062620Z-r1/remote-final.txt>) · [脱敏 API 运行原件索引](<D:/CP6-test-artifacts/WP05-10/exec-20261129T062620Z-r1/api-logs.json>)。

C 盘本轮临时根已回收，6 个 PG 夹具均确认停机，端口 55440–55464 无遗留监听，本卡进程 0；共享前端依赖缓存保留。[回收证据](<D:/CP6-test-artifacts/WP05-10/exec-20261129T062620Z-r1/cleanup.json>)。

分支 `codex/wp05-10` 保留本地提交。远端 main 为 `c585aa98`，任务远端分支仍为首轮 `4582c802`；本执行未 push、未建 PR、未 finish。DEV-1 保持 `CP6:WP05-10 / active`，未释放席位，等待总控独立复核。[席位记录](<D:/CP6-test-artifacts/WP05-10/exec-20261129T062620Z-r1/task-status.json>)。报告提交后的准确提交、完整差异统计及 `git status --porcelain` 见 [最终工作区回执](<D:/CP6-test-artifacts/WP05-10/exec-20261129T062620Z-r1/final-receipt.json>)；验证与用时汇总见 [源码树、计数及累计用时](<D:/CP6-test-artifacts/WP05-10/exec-20261129T062620Z-r1/delivery-result.json>)。

WP05-10 READY-FOR-REVIEW

## 总控独立复核

| 轮次 | 结论 | 核验范围与原件 |
| --- | --- | --- |
| R1 | FAIL | 首轮产品 `421ac344` 有四项阻塞，分别是 40001 耗尽响应、确定性拒绝留下页面原键、唯一选定替代工序被未选项阻断、有据 EXCLUDE 的经营物料位置缺少身份解析。[复核报告](<D:/CP6-test-artifacts/WP05-10/coord-verify-20261129T055900Z/COORD-VERIFY.md>) |
| R2 | PASS | 准确候选 `7afbb8832252d4b09b1a6bca2aa7edfde3f44a94` 的四项阻塞均闭合。Release 构建 0 错误，WP05-10 后端 15/15（含 28 个重试组合）、自构 HTTP 2/2、指定页面 69/69，零跳过。[复核报告](<D:/CP6-test-artifacts/WP05-10/coord-verify-r2-20261129T082636Z/COORD-VERIFY.md>) |

| R2 原件 | 通过/执行 | SHA-256 |
| --- | ---: | --- |
| [WP05-10 后端 TRX](<D:/CP6-test-artifacts/WP05-10/coord-verify-r2-20261129T082636Z/target/results.trx>) | 15/15 | `5abe0917321c15603efdd19a7e1157004b13e03cbd328539eac0be7088124e08` |
| [自构 HTTP TRX](<D:/CP6-test-artifacts/WP05-10/coord-verify-r2-20261129T082636Z/custom/results.trx>) | 2/2 | `a5def8be707d76faf6bf8697b1586fbcf3e95d239474f2f937e89d98f3387175` |

总控重新计算 `2eaabfd4` 合并树与原提交一致，并核对准确候选的 7,683 个源码 blob。全量沿用 `421ac344` 唯一一次运行，后续按 R1 影响面和 R2 指定范围定向验证。R1 后端唯一同败 `LOCATION_CONTROL_UNAVAILABLE` 保留为 PRE_EXISTING。[R2 复核原件](<D:/CP6-test-artifacts/WP05-10/coord-verify-r2-20261129T082636Z/execution.json>)

## 有效时间与预算

| 执行轮次 | 有效秒数 | 依据 |
| --- | ---: | --- |
| 首轮 | 10,327 | [最终回执 effectiveSeconds](<D:/CP6-test-artifacts/WP05-10/exec-20261129T030201Z/finished.json>) |
| R1 返工 | 6,963 | [最终回执 r1Seconds](<D:/CP6-test-artifacts/WP05-10/exec-20261129T062620Z-r1/final-receipt.json>) |

执行侧累计 **17,290 秒（4 小时 48 分 10 秒）**，以最终回执 `cumulativeSeconds` 为准。`delivery-result.json` 中的 17,254 秒是提交前的中间统计。L 卡预算 28,800 秒，余 11,510 秒，新增拆分 0。[中间统计](<D:/CP6-test-artifacts/WP05-10/exec-20261129T062620Z-r1/delivery-result.json>) · [最终回执](<D:/CP6-test-artifacts/WP05-10/exec-20261129T062620Z-r1/final-receipt.json>)

## 卡级台账生效

WP05-10 在同一 PR 登记卡级 DONE。开工复核的六项直接前置、递归依赖与拆分余卡共 20 项均为 DONE。登记时复核的远端 `main` 为 `c585aa980f08a052593b099436eddf3f31f6f9cf`，已包含在产品候选。合入受保护 `main` 后，核对远端同时包含产品候选 `7afbb8832252d4b09b1a6bca2aa7edfde3f44a94` 及本次台账提交，登记才生效。实际合并提交以 PR 回执为准。新增迁移 0。[PR #1350](https://github.com/GTX537/CP6/pull/1350)

| 目标 | 原 AC 分配 | SIMULATED PASS | 原 AC NOT_RUN | 必需修订 NOT_RUN |
| --- | ---: | ---: | ---: | ---: |
| ENG-PROD-01 | 9 | 6 | 3 | 2 |
| ENG-BOM-01 | 115 | 11 | 104 | 2 |
| ENG-ROU-01 | 102 | 7 | 95 | 2 |

三个目标的 `completion_audit` 均为 `OPEN_GAPS`。原 AC 按唯一编号去重后，17 条有模拟通过证据，118 条按矩阵的 26 张现有未完成卡接续。两条必需修订由 WP05-12 核验同一内部制造冻结事务、原件绑定与下游消费。配置 Owner 全范围解析由 WP05-39 承接。[原 AC 与接续](#原-ac-与接续)

台账提交保存在本地 codex/wp05-10 供总控接续。PR #1350 保持 Draft，远端分支头为已复核的产品候选。DEV-1 由 CP6-EXEC 继续持有，席位登记为 active。提交后的工作区状态随本次本地回执交付。
