# WP07-06 采购到货源、GR 商业根与收货授权提供者

Main 线 DEV-1，基线 `89a59fe80352ce62faac933daab3e169ff139c05`。直接前置 S01-02、S01-05、S02-00、WP02-10、WP02-13、WP07-04、WP09-02 及余卡 WP02-13b 均已 DONE。WP10-13 已由 #1397 提供入库原信封协议。

## 合同依据

- PostgreSQL 租户基线、原评估和工序原验收目录。 [PostgreSQL 基线](../../08-postgresql-baseline.md)、[实施评估](../../assessments/20261011/implementation-assessment.json)、[原验收目录](../../assessments/20261011/catalogs/operations.json#L32942)
- 收货设计及涉及的财务修正、规划映射和 Owner 采用规则。 [PUR-GR-01](../../../design-handbook/modules/PUR-GR-01.md)、[财务修正合同](../../../design-handbook/remediation/04-finance-correction-contracts.md)、[规划物料映射](../../../design-handbook/remediation/05-planning-material-mapping.md)、[恢复信封结构](../../../design-handbook/remediation/assets/finance-recovery/contracts.schema.json)、[Owner 采用表](../../../design-handbook/remediation/assets/finance-recovery/owner-adoption.json)
- 上游交付依据为 PO 当前确认、QA 原逐叶质量接口和 IN 原始信封三条接线。 [WP07-04](../WP07-04/DELIVERY.md)、[WP09-02](../WP09-02/DELIVERY.md)、[WP10-13](../WP10-13/DELIVERY.md)

## 范围与不变量

| 原范围 | 交付 |
| --- | --- |
| 真实到货、来源、逐叶域和有效范围 | 到货原件按可信签发方及稳定事件归一。原到货行与交期、PO 行、来源份额逐项匹配。采购源和 Stock Occurrence 共享稳定叶身份，原区间按原到货坐标持久化。有效范围按各叶所绑定的单位保存。 |
| 全行合量核 PO 预算并向 IN 提供授权 | PO 读门复用原 Owner，读取同一 PostgreSQL 快照的商业修订、发行和当前供应商确认。按交期及份额合量核预算。保存带完整 Stock Manifest 和逐叶范围的原授权。IN 通过原采购参加者读取并复核当前授权。 |
| 商业、实收、质量分轴，原请求及非前缀 VOID | 商业登记、授权、Stock 实收原件与 Quality 状态分开记录。未知质量阻签发。已有合格免检依据表示明确免检。VOID 追加完整范围后继，保留原量、原坐标和原请求回执。 |

GR 决定读取本事务同一个 `pg_current_snapshot`。本事务写入的授权、后继及 PO 未提交决议排除在已提交事实外。暂存范围维持占用。同根持锁登记随保存点回滚，锁序为现行 PO 写者订单锁、到货根、GR 根。IN 进入最终持门前沿用 WP10-13 的 Stock 来源预收集。

授权、收货及更正原件写入同一个外层事务。40001 和 40P01 重试原请求体和原键。未知提交保留原键读取，物理源身份与区间继续排斥重复采用。当前授权变化后，详情、原键和冲突均走普通的同一对象读门。

| 原验收项 | 隔离验证依据 |
| --- | --- |
| 分批 40／60、准确叶坐标、IN 同事务采用 | 两批沿同一原 Occurrence 分别使用 `[0,40)` 和 `[40,100)`，WP10-13 登记并准备两批。首批的 Stock 原件、IN 入库和 GR 实收随同一事务落账。 |
| 未知质量不可按 PASS | 专业原件未证时授权拒绝。明确免检后可授权，授权与实际收货分开记录。 |
| 合量超收及并发 | 在已占 40 的交期提交 40 与 21 两行，合量拒绝且两行均未占用。模拟后版先到及补链，在提交切点核可用预算。 |
| 跨租户和当前无权的新效果 | 交叉租户到货原件被同体隐藏。撤销写权后拒绝新授权，原回执仍可按读权查询。 |
| 追加 VOID，原结果重核披露 | 同版异对象的强标签被拒。合法更正从 `[0,40)` 排除 `[10,20)`，保留原实收 40，当前有效 30。撤销披露后原键与不存在原键同体。 |
| UNKNOWN 原意图恢复 | 注入 COMMIT 后断线，保留原键查询成功。即使另键调用同一已提交商业范围，也只定位原商业效果。前端待确认期间只查询原键，只有明确回滚允许同键同体重试。 |

完整原验收和补充场景逐条见 [AC 映射](AC.md)，逐项对抗验证见 [A–H 自查](SELFCHECK.md)。

## 入口和写者

| 入口 | 归属及准入 |
| --- | --- |
| `GET /api/pur/gr/v1/scope`、`GET /api/pur/gr/v1/arrivals/{id}`、`GET /api/pur/gr/v1/receipts/{id}`、`GET /api/pur/gr/v1/commands/{id}` | `pur-gr:query`、原 PO／RFQ 和专业原件当前披露。原键限当前可信操作人。读取收货同时给出对象绑定的强标签。 |
| `POST /api/pur/gr/v1/arrivals`、`POST /api/pur/gr/v1/receipts`、`POST /api/pur/gr/v1/receipts/{id}/grant` | 新业务采用 `pur-gr:add`，原键重放先复核普通读权。客户端提交原件定位及稳定业务范围，专业原件通过同库可信提供者取得。 |
| `POST /api/pur/gr/v1/receipts/{id}/void` | 新业务另查 `pur-gr:scope.void` 和对象绑定强标签。正式 Stock 更正、原 Stock 操作、原商业范围版次及完整有效／排除区间必须一致。 |
| `RegisterInboundWithinOwnerAsync` 和 `IInboundReceiptSourceV1` | 采用 WP10-13 的 `RegisterPurchaseWithinOwnerAsync`。IN 原键取已提交授权的稳定 Permit。调用方持同一 PostgreSQL `SERIALIZABLE` 事务，提交点重读授权、PO 预算、专业依据及原 Stock 计划。 |
| `IQualityPurchaseSourceV1`、`IQualityMappedSourceV1` | 采购原生事务中的提供者从逐叶 Source、Part 和 Domain 读取 IQC Population/EffectMap，绑定发生时点、单位和数量。VOID 后续映射须有权专业后继。 |
| `GoodsReceiptService.ConfirmReceiveAsync`、`ApplyQcResultAsync`、旧采购收货页面 | 旧编号、旧行号及旧库存／质检回写继续归历史写者。新原件独立寻址，通过新入口写入。 |

## 共用入口核对

| 文件 | 变更依据与兼容证据 |
| --- | --- |
| `CP6.WebApi/Program.cs` | 登记采购提供者，允许当前数据库作用域解析其端口。WP10-13 仍通过现成的方法接收原参与者，保留原协议和原入库适配。现行 QA 公共注册及事务合同保持原样。 |
| `GoodsReceiptController.cs` | 为独立版本路由增设 `partial`。旧路由仍调用 `GoodsReceiptService`。权限反射保留原断言。 |
| `PurPermissionSeed.cs` | 补采购收货读动作和独立的范围更正动作。既有角色无自动继承的范围更正动作，由种子用例核对。 |
| `PurchaseOrderCommercialOwner.Responses.cs` | 使既有响应校验可接受同一快照内的响应证据。普通调用方仍以现行读取方式取证，采购既有测试核对原入口。 |
| `GoodsReceiptView.vue` | 从已具普通收货读权的页面打开独立页签，历史收货路径与组件用例继续运行。 |
| `IdentityDirectoryCoreCatalogV1.json` | Core 生成器增加本卡迁移、5 个函数和 5 个触发器，依赖目录维持原 SHA-256。DEV-2 同样新增 Core 迁移，后合并的一方需基于最新 main 重新生成。 |

## 前端原意图与回执

原意图统一在提交时按当前身份、动作、目标和输入生成。动作或目标切换、增删明细行和改稿发生在无待确认键时。查询类别或查询目标变化作废在途读取。换身份清理原草稿和存档，关闭重开按当前身份恢复旧键。收到匹配回执后解除锁定。明确回滚保留同键同体重试资格，发出重试前撤销资格，防止再次丢回包时重复发送。用户也可在明确回滚后进入修改，作废原键并以新键提交改稿。组件用例通过真实表单提交、修改、重开和认证事件验证恢复路径。

| 回执 | 比较字段 | 缺字段处理 |
| --- | --- | --- |
| 四类提交与原键恢复 | 原键、动作、`COMMITTED`、`resourceId` 和 `original.id` | 检查自有字段和非空值。任一侧缺必需配对字段时拒收回执并保留原键。 |
| 到货登记 | 意图与 `original` 的采购订单标识 | 任一侧缺失或无效时拒收并保留原键。 |
| 收货范围登记 | 意图与 `original` 的到货标识、PO 商业修订标识 | 任一侧缺失或无效时拒收并保留原键。 |
| 授权和更正 | 意图目标与 `resourceId` | 任一侧缺失或无效时拒收并保留原键。 |

## 下游及剩余出口

| 直接依赖 | 采用方式和仍待该卡验收的出口 |
| --- | --- |
| WP07-05 | 用 PO 决议、发行、分交期和本卡原预算接口组合变更／取消屏障。VOID 后仍保留原占用，正式释放由 PO Owner 绑定原实收和更正证据处理。延期异常和争议处置也由 PO Owner 执行。 |
| WP07-07 | 从原叶、实收域、范围版和对象强标签取得准确商业输入。接入四态 Quality 分区、替换与累积守恒、PO 验收事实及 MATCH 发放边界。 |
| WP09-03 | 以原 GR Source、Part、单位和范围绑定真实 IQC 任务、样品、结果以及后继。真实到货签发和专业检验原件的提供端接续此边与 WP10-14。正式接线需协调现行 Quality 权限门的 READ COMMITTED 与采购原件门的 SERIALIZABLE。本卡隔离用例在采购事务直接验证逐叶端口，Quality 现有公共事务及注册表保留原合同。 |
| WP10-14 | 用同一原生 UoW 组合采购参加者、真实入库、Stock 原回执、GR／PO 现行门及质量应用。专业 Stock 目的地／容量／估价完整证据及正式关闭需在接线时验证。 |
| WP11-35 | 以原本币商业版本、GR/Stock 原件和逐叶实收基准构建估价，区分实收与商业验收。 |
| WP14-04 | 用真实来源、确认、送货、检验、可用库存和规划供给执行采购闭环。 |
| WP14-06 | 联验 MATCH／退货及 MRX 原义务，实际消费或退货保持原收货域，独立更新财务义务。 |
| WP14-08 | 联验各 Owner 的撤权、UNKNOWN、迟到、后继缺口、锁互斥以及原结果补链。 |
| WP14-09 | 取得授权后验证真实来源注册、正式运行身份、环境迁移、旧入口切换及发布。 |

隔离测试用明确标记的专业证据执行真实 PostgreSQL、PO 读取与 IN 原参加者。真实到货签发、Stock／质量专业完整原件和正式更正仍需各权威源接线。装配缺失时新路径保持封闭。采购模块原验收、真实库迁移、部署及 PrimaryWriter 授权保持未运行。

## 主线与候选对照

| 比较项 | 主线 `89a59fe80352ce62faac933daab3e169ff139c05` 与候选 |
| --- | --- |
| 旧采购收货、采购商业、入库 | 旧 GR 服务、旧采购收货测试、WP10-13 入库代码和既有测试无差异。采购和入库回归候选通过，反射与种子只追加检查。 |
| Quality 当前授权 | 中间候选在直接 IQC 用例触发 `SCOPE_TRANSACTION_REQUIRED`，原 MES HTTP 用例调用采购解析时也由预期 `200` 变为 `503`。两者涉及现有授权门要求的 `READ COMMITTED`，中间候选曾切为采购原件使用的 `SERIALIZABLE`。已按主线恢复 Quality 两个共用文件，现有组复测 11／11，GR 逐叶端口独立在采购事务验证。 |
| Quality 映射探针 | `qa-red/tests.trx` 记录把原叶 ID 当作收货根 ID 时失败，`qa-alias-red/tests.trx` 记录等值 UUID 被字符串比较拦下。按原叶联结并按 UUID 值比较后最终 GR 组通过。 |
| PO 与历史迁移对象 | 旧表结构、触发器及依赖目录保持。迁移探针逐份比较旧原件 SHA-256，Core 目录由 PostgreSQL 18 实际迁移生成。 |
| 已知主线失败目录 | 依派工卡的 `MAIN-HEALTH-06/DELIVERY.md` 对照。已知财务、总账、库存租户组均在本次受影响集外。 |

## 验证证据

证据根为 `D:/CP6-test-artifacts/WP07-06/exec-20261208T060553Z`。各后端组使用 `verify.ps1` 对准确程序集先做 `--list-tests`，再使用 DEV-1 空闲 PostgreSQL 端口。可配置的真实 HTTP 夹具使用 `55452–55464`。动态 HTTP 的 `IdentityDirectoryConfiguredHttpPostgresTests` 与 `IdentityDirectoryHttpPostgresTests` 均标为 `未跑，原因：席位并行`。

| 组 | 通过／总数 | TRX SHA-256 |
| --- | ---: | --- |
| GR 新增及跨 Owner 联测 `final-gr-authority` | 7／7 | `e2fa812d1ac1937965811b96135af5821a0f32521b1748370f174411a9c6887f` |
| 采购既有及历史接口 `final-purchase` | 27／27 | `915e4ae13e979fdacb3ab56fca02753461c8d70c45c1f24cf31e35692d34f5ef` |
| WP10-13 与入库既有 `final-inbound` | 16／16 | `2f9464525ec7ff5787bcb39c19a9b7cda1cb5bc0cb5047fa6cb10cbf5773b11c` |
| WP09-02 质量回归 `fixed-quality` | 11／11 | `5a7ffea0c267508143fc7022810d3097bae6edf5f353e41e1e5c25756ebfa490` |
| 权限反射、种子、迁移归属及目录配置 `fixed-permissions` | 177／177 | `db1f433e8fe7cd3f2bbf30b9044c130a0eab4915c060e18511053817a9caf184` |
| 租户前滚迁移合同 `fixed-migration-contract` | 3／3 | `e288cdbea52626292bc2843fd288629a46e0e7996ed842680dfc5a8944856af1` |
| Core 审查目录守卫 `final-core` | 5／5 | `80eafad15352dc818ccfcd2ab0bed88b88381da5308ddfa9dada8a56121b0cf9` |
| 身份目录授权 `final-identity-auth` | 6／6 | `f9be71fc4fe8d985efbc7536a922643697e9d0ad7074a6471af0ec9a94dfa793` |
| 身份目录业务函数 `final-identity-business` | 2／2 | `0f01e337945c0069c4d0549fa3ff178626750e2aa7617fdb633fec3ce8108326` |
| 身份目录安装 `final-identity-install` | 1／1 | `270673fc8ed53ef89e372b1d88b8da8d4d5cfd32a8c32cb92fa6ce65bc076188` |
| 身份目录安装恢复 `final-identity-recovery` | 1／1 | `38273d620ac0512aab62e4af7dfd69b17f3f9df6ae857cfc662d48aa25210207` |
| 身份目录底层原件 `final-identity-base` | 5／5 | `e8bcd2f33fa810d581961c898d5c2dadf69470abba5ee83f5d3f18aed5815c5b` |
| 租户身份目录读取器 `final-identity-reader` | 9／9 | `3a2b6c4e07868a237189d56cb2cd6592d36bee688ebcb3cf33a1d082281dac98` |

后端合计 270／270，通过组均无失败和跳过。原始结果保存在各组 `tests.trx`，SHA-256 与通过数已核入 `candidate-tests.json`。

| 定向证据 | 通过／总数 | TRX SHA-256 |
| --- | ---: | --- |
| 初始事实切点红态 `red-cut` | 0／1 | `04bb140e9c7f7fab0eb7606fea27139b9875f3d4e61f0f5742ff238bbd2ed9a7` |
| 切点前滚绿态 `green-cut` | 1／1 | `1686f88697ab65a28682fed627ffa6419f6892ad49e17c8a379ffb33d5431e1c` |
| 逐叶映射红态 `qa-red` | 0／1 | `198c7ce25a09ec78d445739462bdf10297cfd599deccf8e8ef530bd73edb39e0` |
| 逐叶 UUID 等值红态 `qa-alias-red` | 0／1 | `17d9f0a48478f3a187df6a3ab433f91214358bdadf89d15f3c048fd339d2fc31` |
| Core 审查目录生成 `catalog-generation` | 1／1 | `3e1e70ec8b5079c21da89a64fe6728f70d4b6569fc8aa28fd6b1cf272190c3aa` |
| Quality 中间候选的事务兼容回归 `final-quality` | 9／11 | `8c53661f08fb8e72aca83701e13b72d2b3add380b8a619eab698a437b335f3fa` |

前端在 `frontend-confirmed-rollback` 记录 Vitest 10／10、`vue-tsc --build --force` 和 Vite build 成功。旧页面用例和版本化侧栏的真实组件用例均执行。前端红态 `frontend-rollback-red/vitest.log` 记录 2 项新增用例在修复前失败，日志 SHA-256 为 `1fe1e9625867ae55dea8683fa32dc6827dfe8d5be7175ed784cf293deddf9491`，最终日志 SHA-256 为 `89709fd0264c06f962a36a7169d7d3fad73fbae63393637eaa29c7694354fcde`。

本地前滚目录 SHA-256 为 `6199D25E1A43FC2DC179EB81AD543B2C062BF8F36F3B5E35EA988803F7864BB9`，依赖基线 SHA-256 为 `0155B8975907D4DD25A70E396A1E70E90552299AA16C2638A32480E504C338DD`。

最终源代码时间点的树为 `e6f7943d68fe5a18a1aee34b323711c68b247079`。复用采购既有组、入库组和目录组的成功结果。后续后端修正恢复既有 Quality 公共事务、变更 GR 的采购质量读端口并补 GR 和权限测试。迁移、Core 审查目录、PO 原预算判断与 IN 参加者路径在复用的程序集和最终代码之间一致。前端回滚恢复变更单独完成组件回归、类型检查及构建。

## 本地交付与席位

开工和交付复核时，WP07-06 的 `Main:PUR-GR-01`、`Main:goods-receipt` 及四个采购文件互斥资源与 WP05-39 的工程生命周期及商品服务资源没有交集。DEV-2 保留 WP05-39，INTEGRATION-1 保留其复核。`Program.cs` 的注册和 Core 审查目录按总控集成顺序并入。

基线复核时远端 `main` 仍为开工提交。本卡交付停在本地分支 `codex/wp07-06`，DEV-1 保留给总控复核。临时编译和隔离数据库目录的清理记录为 `workspace-cleanup.done`，测试、主线对照与红态证据仍保存在证据根。

## 同一 PR 的台账登记与复核

- 合并提交为产品候选 `496929616e968e6eb3ac3ac6ec4c16dc8ca8eeca`，树为 `a7ba60557b352fccfed9c2464d835d0b137e685d`。台账与候选一并提交审查。 [PR #1399](https://github.com/GTX537/CP6/pull/1399)
- 首轮复核被 OpenAI 内容审核中断，无结论。 [中断原件](<D:/CP6-test-artifacts/WP07-06/coord-verify-20261208T084221Z/INTERRUPTED.md>)
- 总控按原卡加补记重跑（Sol xhigh）裁定 **PASS**，后端 234／234、独立探针 3／3、前端 7／7，原验收及补充场景逐条核对。 [重跑复核回执](<D:/CP6-test-artifacts/WP07-06/coord-verify-20261208T084943Z/RECEIPT.md>)
- 合并 `main@2a6f4cd66adc7577b3d50a6881ca4c6d90d22df0` 后用 PostgreSQL 18.6 重新生成 Core 审查目录。相对新主线新增 `20261208061000_GoodsReceiptProviderV1`、5 个函数及 5 个触发器，逐对象与本卡原增量相同，独立依赖基线逐字节一致。合并后定向 223／225 通过，2 失败，0 跳过。Core 生成器另计 1／1。其中 2 项迁移失败与主线 4e8d8139 同指纹，按验收卡保留失败计数。 [目录核对](<D:/CP6-test-artifacts/WP07-06/merge-ledger-20261208T093300Z/logs/catalog-equivalence.json>) · [合并回归](<D:/CP6-test-artifacts/WP07-06/merge-ledger-20261208T093300Z/results/test-summary.json>)

| 分组 | 通过／总数 | 失败 | TRX SHA-256 |
| --- | ---: | ---: | --- |
| Core 生成器 | 1／1 | 0 | `ef784c00825922bcc6f7234c2ac522967ebe06b0be08cd858d33c0d8b68c1bb7` |
| Core 守卫 | 5／5 | 0 | `e62d736380d83959b73db50873c0f01bd927842d76cfb13e78e39c00ebf815a8` |
| GR 提供者 | 5／5 | 0 | `e196f4f8d8cae87883e8870e055f2605cbe7070d3a9073c95810be703d74d766` |
| WP10-13 入库协议 | 3／3 | 0 | `68e7085632466d042c8346454ccce387aff3a2b23381dd484d39a3edb3c2b245` |
| WP05-39 配置替代 | 23／23 | 0 | `31c1194e64ba31ed005eff8f9068f531e8d767e2552edfcd7b6d081d1051017f` |
| 前滚迁移 | 17／19 | 2 | `1acdd095dd45b3aa68c12d8e4c376d063d20a48b5d7458ccb7a6d3319934acec` |
| 权限反射与种子 | 170／170 | 0 | `d6ca6407e23a3ed57e268d66ca72a311c293fcbe7c38ee927cb77c86483eda49` |

- `Wp0512_upgrade_preserves_old_baseline_and_business_login_delegates_distinct_targets_without_issuing_permits` 与基线失败消息 SHA-256 一致（`86470df9f7a4b7eb4f0ef2c2106489e26bf9814510c257775abf4d67cbc90657`）。MAIN-HEALTH-06 第 108 项 UNPROVEN，WP05-12 逐对象 ACL 与函数权限复核。 [基线 TRX](<D:/CP6-test-artifacts/WP05-39/r1-verify-20261208T055212Z/trx/baseline/mig-single-wp0512/tests.trx>)
- `Business_partner_identity_forward_migration_observes_existing_rows_once_without_role_grants` 与基线失败消息 SHA-256 一致（`69266f568dc23fbeb20833f5e2c4e40e19dd720bddd99f137c639799f85139d9`）。MAIN-HEALTH-06 第 47 项 UNPROVEN，WP04-38 审计现行动作目录及无自动授权。 [基线 TRX](<D:/CP6-test-artifacts/WP05-39/r1-verify-20261208T055212Z/trx/baseline/mig-single-bp/tests.trx>)

### 有效时间与生效条件

按各轮 launch.ps1 至 run.done 计时。原执行 06:03:20Z–07:53:56Z 为 6,636 秒。本次 09:31:17Z 至台账提交准备时点 10:00:09Z 为 1,732 秒（估计，以原件为准）。累计 8,368 秒，L 卡预算 28,800 秒，强制拆卡点 43,200 秒，已用缓冲 0 秒。复核时长不计。

严格前置含递归依赖及拆分余卡，共 82 项，全部 DONE。 [前置核对](<D:/CP6-test-artifacts/WP07-06/merge-ledger-20261208T093300Z/results/prerequisites.json>)

PUR-PO-01 的指定缺口保留 32 项原验收和 4 项修订验收。剩余由 WP10-14 接续原商业数据下的真实物理收货及接收许可采用。质量商业应用由 WP07-07 接续，真实质检由 WP09-03 接续，逐项去向见 docs/development/evidence/WP07-06/AC.md。委外发料和不同成本事实仍由 WP07-12 接续。 [原验收与剩余出口](AC.md)

卡级 DONE 待 PR #1399 合入受保护的 main，且总控确认远端同时包含产品候选与台账提交后生效。PUR-GR-01 继续按原 AC 联验和下游实际采用关闭。动态 HTTP、全量运行和真实库迁移未列入本轮执行。
