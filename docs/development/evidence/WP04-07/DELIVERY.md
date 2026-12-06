# WP04-07 估算完整草稿、来源关联与复制

## 执行依据

- 派工开始为 2026-12-05 19:31:44 UTC，M 卡停模型截止 22:31:44 UTC。固定基线为 Main #1377，`9303c99582c9fd37a35bcbcfd84ae53d62dd47fb`。DEV-2 由总控绑定 CP6，执行登记为 `CP6:WP04-07`，本地分支为 `codex/wp04-07`。
- 直接前置 WP02-10、WP02-13、WP04-02、WP04-06、WP04-33、WP05-04、WP05-08、WP05-09、WP05-11、WP11-10、WP11-39 及拆分余卡 WP02-13b 均为 DONE。递归核对 47 项。互斥资源为 `Main:erp-est-owner` 及 `EstimateCalcService.cs`、`EstimateCalcView.vue`、`EstimateCalcController.cs`。与 DEV-1 在途差异无交集。
- 采用 ERP-EST-01 有效基础 R1、GENERAL R2、finance-recovery 补充及 WP04-06 的原件接续。原件与日志目录为 `D:/CP6-test-artifacts/WP04-07/exec-20261205T193144Z`。

## 原范围与验收

| 原卡条目 | 候选实现和证据 |
| --- | --- |
| PAPER／GENERAL 固定 model、完整材料位置、用量、工序、数量档及 DraftRevision | 两种 profile 和纸主材模式在 Root 固定。全量 Body 持久追加在 WP04-06 的 `estimate_drafts`，同一事务锁、连续修订和强 ETag。调研稿明确保存用量、费用、材料范围和位置未知项。|
| 真实 Owner 查询 Context→Binding、Main Claim 与同根后继 | 伙伴、产品、单位、币种、价格各走真实普通读门，Context 固定主体、作用域、修订、准确候选和 10 分钟有效期。Main 来源的独立 Claim 由同表首关联修订形成，唯一域含租户、法人、Owner、业务根及 OptionKey。同根后继核对准确前驱。Main 受理以隔离库标明的原件验证。已解析客户须有同账户、同法人、同 BP 的准确 LINKED 映射，由实际 Main 参加者持守。 |
| RATE／FACTOR、复制重绑及 Vue 来源详情 | 假设的值、理由和依赖显式。专业费率接 WP11-39 的准确版本及普通读门。复制由持久原件重建全集，按依赖重绑 ID 与摘要，覆盖证明待重新取得。Vue 按对象、修订和当前身份读取安全详情。 |
| 正例，复制零旧 permit、零 Run／Usage | 整张价格以真实 Owner 入口发布并读取后绑定。复制产物的旧覆盖与 LookupTicket 为空，原父记录仍含原覆盖。运行账和采用原始绑定计数均为零。正式封存版本由隔离的原件提供者参与复制。 |
| 正例，首次 Main 关联不补填旧内部版本 | 引用原内部草稿和模拟准确封存版本，核关联前后原文摘要、父 Version 和空的历史 MainSource。 |
| 反例，缺价拒绝默认 30 或固定 20% | v2 缺价格记录 RATE_REQUIRED，价格计划保留显式 COST_ONLY，未给出价格值。原版独立试算合同仍走既有路径，旧公式回归纳入受影响集。 |
| 反例，异 Main 根不得改绑或伪装 MANUAL | A07 核同根及准确前驱，A08 封闭正文且沿用原 Claim，数据库同时阻止同 Root 改模型、作用域和已登记来源维度。 |

## 服务端和前端出口

所有下列路径位于 `/api/main/v2/estimates`，已登录并通过 Owner 的当前查询、字段和对象范围。写端依新效果核 add/edit、完整字段写权和 Base 管理权。带 `Idempotency-Key` 的变更使用 UUID。编辑、假设和绑定使用返回的强 `If-Match`。同键同体返回原成功回执，异体在普通读门后返回冲突。确认中止整笔使用原意图重试。COMMIT 未知按原键恢复。缺失、撤销读取与隐藏对象使用同一缺失正文。

| 动词和路径 | 请求重点及响应 |
| --- | --- |
| POST 根路径 | 法人、基地、完整 Body，产生新 UUID、修订、ETag 和原回执 |
| POST `/query` | 法人、基地、可选页游标，只通过普通读门的摘要参与分页 |
| GET `/{id}/edit` | 可带准确 `revision`，返回完整可读草稿、来源、差异状态和 ETag |
| POST `/{id}/lookups` | 选择器、准确来源身份及适用角色，返回 MATCH 候选及限时 Context |
| POST `/{id}/bindings` | Context、候选 ID、Main 方案键，写独立绑定及新修订 |
| PUT `/{id}/draft` | 完整封闭 Body，使用当前 ETag、来源引用和完整覆盖规则 |
| POST `/{id}/assumptions` | RATE 或 FACTOR、定点值及理由，RATE 提供同根真实币种与单位依赖 |
| POST `/{id}/copy` | 准确草稿修订或准确封存版本和目标基地。带 Main 来源时提交同根的有效 Context 和新方案键 |
| GET `/commands/{key}` | 按原键返回准确已提交的修订和回执 |

估算页面可用 `?estimateId=<UUID>&revision=<正整数>` 打开来源详情，省略修订号时读取当前。展示业务根、方案、交接八字段、每项来源和覆盖待重取状态。该页面只读，生命周期内的响应必须匹配当前 UUID、明确的修订、身份戳和请求控制器。

### 共用文件的改动依据

| 文件 | 必要性及兼容证据 |
| --- | --- |
| `BusinessPartnerWorkspaceV1.Store.cs` | 复用 BP 的可信 Base 读取及管理判定。PRICE 既有路径保留原默认值与原最终复核。定向 PRICE、EST 套件验证。 |
| `EstimateSheetPriceContractV2.cs`、`EstimateSheetPriceStoreV2.cs` | WP04-06 原原件加可选完整 Body 与相同表的元数据。对旧 Body 不输出空附加属性，覆盖历史读取保持原修订。 |
| `EstimateSheetPriceOwnerV2.cs` | 共用原件、读门、锁、原结果账和完整纸材核对。只有读取到完整草稿时才执行新增的完整输入约束，WP04-06 历史合同仍回归。 |
| `SheetPricePublicationV1.Estimate.cs`、`SheetPricePublicationV1.Reads.cs`、`SheetPricePublicationV1.cs` | 开放同事务又受 Owner 核权的范围、来源和 Claim 门。新增预条件透传限完整草稿声明的状态码，旧调用的默认错误处理继续适用。 |
| `ManufacturingFinanceScopeV1.cs`、`ManufacturingRateOwnerV1.Estimate.cs` | EST 在自己的 UoW 内读取准确专业费率和普通读门。共享锁去重只在已启用现有来源 fence 的事务运行，常规费率动作沿用原 SQL 和现有入口。 |
| `ManufacturingRateControlPostgreSqlTests.cs` | 沿用 WP11-39 现有专业原件、批准和当前角色设置，增加估算读取小数费率和撤权同体探针。原断言保留。 |
| `SheetPricePermissionRoutesTests.cs` | 复用已有 ERP 扫描豁免入口，以 HTTP 动词和路由模板匹配本卡新增端点。WP04-05／06 既有断言仍只读取各自登记集。 |

### 剩余出口与依赖边

| 直接后继 | 继续核验的事项 |
| --- | --- |
| `WP04-07 → WP04-08` | CALC2 认可的算法、实际材料量纲归一原件、完整实时来源闭包、精度和结果披露。其后 WP04-09 接正式封存 Version、Control、Usage 与 I03/I05。 |
| `WP04-07 → WP14-02` | Main 正式 `ESTIMATE_AND_QUOTE` 受理的原始来源及当前 Claim 的真实跨域采用。当前已验证本地 Claim 与来源协议，生产 Host 的 Main 原件适配待真实提供者登记。 |
| `WP04-07 → WP14-03` | 正式报价、估算和工作簿逐项联验，包括准确工程／用量、率、FX 及其他权威专业数据。 |
| `WP04-07 → WP14-06` | 财务原义务、估算精确专业来源和实际财务目标事务的组合场景。 |
| `WP04-07 → WP14-08` | 跨域撤权、通知迟到、原键恢复及真实外部对象的组合用例。 |
| `WP04-07 → WP14-09` | 旧估算原件采用、完整旧写者和真实环境切换。候选 DDL 仅在回环隔离 PostgreSQL 前滚。 |

## 验证与对照

本次执行窗口为 2026-12-05 19:31:44 UTC 至 2026-12-05 20:53:57 UTC。后端与前端分别按下表的受影响集完成，候选源码树为 `e3660462eb04fce89bd3046d2052f0eeb9ce7a30`。最终 Git 对象另见回执。

| 验证 | 结果 | 原件 |
| --- | --- | --- |
| 最终候选后端受影响集 | 143 项，132 通过，11 失败，其中 11 项与主线权限指纹相同 | candidate.trx SHA-256 `3875cb03a44d0d178e9d9dbb5eabffb1d1236629c42ab01500f6e06cd768ed25`。candidate-comparison.json |
| 完整草稿与 WP04-06 定向复验 | 20/20 通过 | dev06.trx SHA-256 `828fd40dc05ab648cbcc206ffbe4e5b62443d34c45ddb4ffdd1d4ff839a3c313` |
| WP11-39 准确专业费率定向 | 1/1 通过 | dev08.trx SHA-256 `24cfcf3513c45c8d26dce4b70e08fc16101ed11d47e2429c47389363b95b8932` |
| Vitest | 14/14 通过 | web-final-vitest.json |
| vue-tsc --build --force | 退出码 0 | web-complete-tsc.log |
| Vite build | 退出码 0 | web-complete-build.log |

后端使用 .NET SDK 10.0.404 Release、PostgreSQL 18.6，单线程本地验证。每轮使用新的隔离数据目录，PG 监听 55471，HTTP 许可 55474–55479。前端 Node v20.19.0，快照依赖与锁文件一致。候选后端复用同树已编译的 dev08 输出。dev08 的费率只读定向结果另见 dev08.trx。普通 Actions、全量、订单价格修正慢用例及真实环境未执行。

首轮前端快照少了仓库同级 SDK 与合同资源。保留同树已通过的 Vitest 原件，使用完整候选快照重跑类型检查和构建。

| 反射用例 | 候选消息 SHA-256 | 固定基线消息 SHA-256 | 归属 |
| --- | --- | --- | --- |
| CP6.Tests.Wms.WmsPermissionAttributeTests.ReadOnlyGetAction_UsesAReadOrManagementPermissionWhenPresent | c7382e388d1af766a70146cc4f37359a2d7fe5574399f172f9018cd03cf1f698 | c7382e388d1af766a70146cc4f37359a2d7fe5574399f172f9018cd03cf1f698 | PRE_EXISTING |
| CP6.Tests.MesPermissionAttributeTests.EveryNonGetAction_IsGuarded_WithConventionalKey | 8cbe9315a9bdec727c3efac72345de5c491a245faa1d97adb671d058135444fa | 8cbe9315a9bdec727c3efac72345de5c491a245faa1d97adb671d058135444fa | PRE_EXISTING |
| CP6.Tests.MesPermissionAttributeTests.MesControllers_AreDiscovered | c3f16ab1f2f29b1b055fb5cc50b3273799a8603e6f59d3620f54cd3864cd6957 | c3f16ab1f2f29b1b055fb5cc50b3273799a8603e6f59d3620f54cd3864cd6957 | PRE_EXISTING |
| CP6.Tests.ErpPermissionAttributeTests.EveryMutatingAction_IsGuarded_WithConventionalKeyOrExemption | 729194f2ae644f7c765f0fb7afcc51bc1e6ca06e50a39b87c7537c62c3c9e408 | 729194f2ae644f7c765f0fb7afcc51bc1e6ca06e50a39b87c7537c62c3c9e408 | PRE_EXISTING |
| CP6.Tests.OawfPermissionAttributeTests.EveryMutatingAction_IsGuarded_WithConventionalKeyOrExemption | eea73785f21af23d1d1480e746ce4e138452edf7c8f5025476e611bd3e7b0af5 | eea73785f21af23d1d1480e746ce4e138452edf7c8f5025476e611bd3e7b0af5 | PRE_EXISTING |
| CP6.Tests.Wms.WmsPermissionAttributeTests.WmsControllers_AreDiscovered | 7d0bb0d1b8c0b1a031b5058e9ea1d512e35f4e74b88378fd109b13c233e6c694 | 7d0bb0d1b8c0b1a031b5058e9ea1d512e35f4e74b88378fd109b13c233e6c694 | PRE_EXISTING |
| CP6.Tests.PlanPubPermissionAttributeTests.ResourceKeys_MatchIndependentOracle_Exactly | cf4816f533cf63db997afcc1c6e2b4bf90b0ba575205332bda3955d23533eec0 | cf4816f533cf63db997afcc1c6e2b4bf90b0ba575205332bda3955d23533eec0 | PRE_EXISTING |
| CP6.Tests.Wms.WmsPermissionAttributeTests.EveryMutatingAction_HasRequirePermission_WithConventionalKey | d4337d8ade6d3eb445c1f27cbd4eecd314b0f2ec40cb34327bb7a5197f0b73ac | d4337d8ade6d3eb445c1f27cbd4eecd314b0f2ec40cb34327bb7a5197f0b73ac | PRE_EXISTING |
| CP6.Tests.PlanPubPermissionAttributeTests.EveryMutatingAction_IsGuarded_WithConventionalKeyOrExemption | ea24e3fd8fd6051cfb6c7da9bcd27d25f907de00c3b2e246f4eeb49151ed49cd | ea24e3fd8fd6051cfb6c7da9bcd27d25f907de00c3b2e246f4eeb49151ed49cd | PRE_EXISTING |
| CP6.Tests.MesPermissionAttributeTests.AdoptedOwnerReads_RequireIndependentQuery_WhileLegacyUnadoptedReadsRemainUnchanged | 068154991efc1088f4e1ecd81c41a977acf1f522baed5c9ebc607fc5dac4bd47 | 068154991efc1088f4e1ecd81c41a977acf1f522baed5c9ebc607fc5dac4bd47 | PRE_EXISTING |
| CP6.Tests.PlanPubPermissionAttributeTests.ReadPermissions_MatchCurrentDeclaredBindings | b0d16e2c6f6beba075069e08206c1fd36fa9099724da506b984d3b3f86683f23 | b0d16e2c6f6beba075069e08206c1fd36fa9099724da506b984d3b3f86683f23 | PRE_EXISTING |

主线对照复用 WP10-03 的原失败指纹（failure-fingerprints.json）与 MAIN-HEALTH-01 的 attribution-final.json。原始测试报告以本卡目录的 TRX 为准。

### 原键恢复普通读门

| 路径 | 原回执关联对象 | 普通读门及结果 |
| --- | --- | --- |
| GET 原键 | 原回执的确切草稿修订、父来源及当时引用 | DraftAccess → ReadDraftCommand → ReadFull。当前任一来源不可披露时，统一缺失正文。 |
| 同键同体重放 | 同上 | 复用 ReadDraftCommand。只读取原决定。编辑权撤销后仍可在读权有效时回放。 |
| 占用键异体 | 原回执及请求指向的草稿 | 在同一读门读取原决定及请求对象，随后判冲突。隐藏任一对象时统一缺失正文。 |

## 本地交付

产品与用例文件如下。DELIVERY 随本地候选提交。

- `CP6.Core/Services/Erp/BusinessPartnerWorkspaceV1.Store.cs`
- `CP6.Core/Services/Erp/EstimateDraftContractV2.cs`
- `CP6.Core/Services/Erp/EstimateDraftCopyV2.cs`
- `CP6.Core/Services/Erp/EstimateDraftOwnerV2.cs`
- `CP6.Core/Services/Erp/EstimateDraftRulesV2.cs`
- `CP6.Core/Services/Erp/EstimateDraftSourcesV2.cs`
- `CP6.Core/Services/Erp/EstimateSheetPriceContractV2.cs`
- `CP6.Core/Services/Erp/EstimateSheetPriceOwnerV2.cs`
- `CP6.Core/Services/Erp/EstimateSheetPriceStoreV2.cs`
- `CP6.Core/Services/Erp/SheetPricePublicationV1.Estimate.cs`
- `CP6.Core/Services/Erp/SheetPricePublicationV1.Reads.cs`
- `CP6.Core/Services/Erp/SheetPricePublicationV1.cs`
- `CP6.Core/Services/Fin/ManufacturingFinanceScopeV1.cs`
- `CP6.Core/Services/Fin/ManufacturingRateOwnerV1.Estimate.cs`
- `CP6.Persistence.PostgreSql/Migrations/Core/20261205195000_EstimateFullDraftV2.cs`
- `CP6.Tests/Erp/EstimateDraftMigrationPostgreSqlTests.cs`
- `CP6.Tests/Erp/EstimateDraftPostgreSqlTests.cs`
- `CP6.Tests/Erp/ManufacturingRateControlPostgreSqlTests.cs`
- `CP6.Tests/EstimateDraftPermissionRoutesTests.cs`
- `CP6.Tests/SheetPricePermissionRoutesTests.cs`
- `CP6.WebApi/Controllers/Erp/EstimateCalcController.cs`
- `cp6.web/src/views/erp/EstimateCalcView.vue`
- `cp6.web/src/views/erp/estimate/EstimateDraftSourceDetails.spec.ts`
- `cp6.web/src/views/erp/estimate/EstimateDraftSourceDetails.vue`

本地分支留给总控复核。DEV-2 的执行登记保持活动状态。PR #1379 的同一 PR 台账登记须待合并并核对远端同时包含产品候选和台账提交后生效；目标验收、远端分支和发布环境仍由总控在后续阶段办理。进程、监听端口和清理原件见 runtime-closeout.json。

## A–G 自查

| 条目 | 证据或适用理由 |
| --- | --- |
| A1 | `EstimateDraftPostgreSqlTests.cs:29` 比较实际 HTTP 隐藏详情、原键、列表、复制和异体的 404 正文，逐字节同体。`EstimateDraftOwnerV2.cs:282` 核原行租户、所属者及各来源当前披露。 |
| A2 | `EstimateDraftOwnerV2.cs:269` 在查询原件之前验证查询、金额及价格字段、可读范围。`EstimateDraftOwnerV2.cs:254` 与 `EstimateDraftPostgreSqlTests.cs:29` 证明缺失和撤权同体，恢复读权后原回执逐字节相同。未单独采集时延分布。 |
| A3 | `EstimateDraftOwnerV2.cs:282` 用于编辑视图、列表、复制和原键回读。`ManufacturingRateOwnerV1.Estimate.cs:29` 使用普通费率版读门及全部可见来源。 |
| A4 | EstimateDraftPermissionRoutesTests.cs:10 按动词和路由模板登记。权限反射指纹见候选对照原件。 |
| B1 | EstimateCalcController.cs:1 既有 v1 路由继续走原试算服务。受影响集包含 EstimateCalcRegressionTests 和 WP04-04/06 旧入口用例。 |
| B2 | N/A，v1 DTO 和模型绑定路径无更新。v2 封闭 DTO 的 Main 清除反例见 `EstimateDraftPostgreSqlTests.cs:80`。 |
| B3 | N/A，旧入口的合同保持主线路径。WP04-06 已存覆盖稿不能被本卡完整稿 writer 误识别。 |
| C1 | `EstimateDraftOwnerV2.cs:282` 使用 Guid 值定位。`EstimateDraftPostgreSqlTests.cs:80` 覆盖继承的大整数版本按字符串保真，材料及工序复制按 Guid 重绑。 |
| C2 | EstimateSheetPriceContractV2.cs:109 的现有严格 JSON GUID 转换器用于新 DTO。路由及幂等键沿用主线按 Guid 值匹配。 |
| C3 | `EstimateDraftPostgreSqlTests.cs:29` 使用大写原键回放并比较原字节，既有 WP0406 封闭请求用例覆盖 JSON 大写 UUID 拒绝。 |
| D1 | 20261205195000_EstimateFullDraftV2.cs:59 清理函数的具名默认直授。表为原表追加元数据，沿用原 ACL 与 schema USAGE。`EstimateDraftMigrationPostgreSqlTests.cs:14` 核对。 |
| D2 | `EstimateDraftMigrationPostgreSqlTests.cs:14` 核对仅能读取价格覆盖政策的角色无法直接读取 EST 草稿。旧操作账 ACL 继续参与 WP04-06 迁移用例。 |
| D3 | `EstimateDraftMigrationPostgreSqlTests.cs:14` 验证 PUBLIC 和纯成员零直接权限、合法组员可追加，撤组后失权。 |
| D4 | `EstimateDraftMigrationPostgreSqlTests.cs:14` 对比前滚前后的历史 Body SHA-256，覆盖改作用域和拟用旧 writer 的直接拒绝。 |
| E1 | N/A，新增 Vue 页面仅查询草稿详情，无客户端写入恢复记录。 |
| E2 | N/A，Vue 无写入重试。服务端原键和未知提交见 F2。 |
| E3 | `EstimateDraftSourceDetails.vue:137` 和 `EstimateDraftSourceDetails.spec.ts:32` 证明切换 UUID、修订或身份后作废迟到响应。组件另核迟到错误。 |
| E4 | N/A，新增 Vue 来源详情不替换旧草稿 store，无提交键或草稿清空入口。生命周期清理仅去掉详情和在途请求。 |
| E5 | N/A，新增 Vue 无决定型写入错误。读取按当前请求和缺失状态显示 i18n 文案。 |
| E6 | `EstimateDraftSourceDetails.vue:137` 检查字段存在、UUID 格式和正安全整数。`EstimateDraftSourceDetails.spec.ts:57` 及单侧缺字段的用例验证不应用。 |
| F1 | `EstimateDraftPostgreSqlTests.cs:80` 以原生 PostgreSQL 双连接持 Claim 到 COMMIT，失败一侧零新根、零新回执。`EstimateDraftPostgreSqlTests.cs:175` 验复制时运行账和采用原始绑定均零写。 |
| F2 | `EstimateDraftPostgreSqlTests.cs:80` 注入 COMMIT 回包丢失，按同键恢复且同体重放。既有 WP04-06 的确认中止重试用例复用同一 Retry 与外层 Owner。 |
| F3 | N/A，本卡无库存多批次。`EstimateDraftPostgreSqlTests.cs:175` 以完整持久草稿验证价格采用无法替换已保存毛用量或复制旧签署。 |
| G1 | 「剩余出口与依赖边」列出任务定义的 6 条直接后继，逐项 AC 矩阵给出对应接续路径。 |
| G2 | `EstimateDraftPostgreSqlTests.cs:175` 使用实际价格原件和原 WP04-06 Lookup/Calculate 消费当前草稿。Vue 通过新 API 显示来源。正式 Main 受理及跨域工作簿按依赖边接续。 |

### 前端响应匹配

| 响应 | 比较字段 | 缺字段处理 |
| --- | --- | --- |
| GET 来源详情 | 归一 UUID、当前 AbortController、身份戳、正安全整数草稿修订。请求选定修订时必须一致。 | 必需属性必须是响应对象自有属性。UUID 缺失或不规范、数字无效、Body 有缺字段时拒绝应用。请求缺标识时不发送。 |
| 读取失败 | 当前请求控制器、当前身份及当前 query 权 | 失去当前上下文时忽略包括旧失败和 finally 状态。 |

## 原 AC 逐项核对

编号和场景摘自有效基础规范第 15175 行起、GENERAL R2 第 777 行起。正式目标级判定统一保持 NOT_RUN。表中的本卡证据仅记录当前卡实际执行的子场景。

| 原 AC | 场景入口 | WP04-07 证据边界及未完成出口 |
| --- | --- | --- |
| AC001 | A03创建内部草稿 | 本卡提供对应草稿、权限或来源基础。WP14-03 按业务工作簿的完整前置和数据重放 |
| AC002 | A03创建 | 本卡提供对应草稿、权限或来源基础。WP14-03 按业务工作簿的完整前置和数据重放 |
| AC003 | 保存合法已填字段 | 本卡提供对应草稿、权限或来源基础。WP14-03 按业务工作簿的完整前置和数据重放 |
| AC004 | CALCULATE | WP04-08 实现 CALC2 原场景与最终来源保护 |
| AC005 | 开Summary及Edit | 本卡提供对应草稿、权限或来源基础。WP14-03 按业务工作簿的完整前置和数据重放 |
| AC006 | 最终保存 | 本卡提供对应草稿、权限或来源基础。WP14-03 按业务工作簿的完整前置和数据重放 |
| AC007 | A06实际查询 | 本卡提供对应草稿、权限或来源基础。WP14-03 按业务工作簿的完整前置和数据重放 |
| AC008 | A07任选candidate | 本卡提供对应草稿、权限或来源基础。WP14-03 按业务工作簿的完整前置和数据重放 |
| AC009 | A07绑定 | 本卡提供对应草稿、权限或来源基础。WP14-03 按业务工作簿的完整前置和数据重放 |
| AC010 | A07绑定 | 本卡提供对应草稿、权限或来源基础。WP14-03 按业务工作簿的完整前置和数据重放 |
| AC011 | A07绑定 | 本卡提供对应草稿、权限或来源基础。WP14-03 按业务工作簿的完整前置和数据重放 |
| AC012 | A08保存 | 本卡提供对应草稿、权限或来源基础。WP14-03 按业务工作簿的完整前置和数据重放 |
| AC013 | A09 | 本卡提供对应草稿、权限或来源基础。WP14-03 按业务工作簿的完整前置和数据重放 |
| AC014 | A09→A08 | 本卡提供对应草稿、权限或来源基础。WP14-03 按业务工作簿的完整前置和数据重放 |
| AC015 | CALCULATE | WP04-08 实现 CALC2 原场景与最终来源保护 |
| AC016 | CALCULATE | WP04-08 实现 CALC2 原场景与最终来源保护 |
| AC017 | CALCULATE | WP04-08 实现 CALC2 原场景与最终来源保护 |
| AC018 | A06/A07 | 本卡提供对应草稿、权限或来源基础。WP14-03 按业务工作簿的完整前置和数据重放 |
| AC019 | A08/计算 | 本卡提供对应草稿、权限或来源基础。WP14-03 按业务工作簿的完整前置和数据重放 |
| AC020 | E15计算 | WP04-08 实现 CALC2 原场景与最终来源保护 |
| AC021 | E15计算 | WP04-08 实现 CALC2 原场景与最终来源保护 |
| AC022 | 计算 | 本卡提供对应草稿、权限或来源基础。WP14-03 按业务工作簿的完整前置和数据重放 |
| AC023 | 计算 | 本卡提供对应草稿、权限或来源基础。WP14-03 按业务工作簿的完整前置和数据重放 |
| AC024 | 计算 | WP04-08 实现 CALC2 原场景与最终来源保护 |
| AC025 | 计算 | 本卡提供对应草稿、权限或来源基础。WP14-03 按业务工作簿的完整前置和数据重放 |
| AC026 | 计算 | 本卡提供对应草稿、权限或来源基础。WP14-03 按业务工作簿的完整前置和数据重放 |
| AC027 | DIMENSIONAL计算 | WP04-08 实现 CALC2 原场景与最终来源保护 |
| AC028 | 计算 | WP04-08 实现 CALC2 原场景与最终来源保护 |
| AC029 | 提交 | 本卡提供对应草稿、权限或来源基础。WP14-03 按业务工作簿的完整前置和数据重放 |
| AC030 | 计算 | WP04-08 实现 CALC2 原场景与最终来源保护 |
| AC031 | 计算 | WP04-08 实现 CALC2 原场景与最终来源保护 |
| AC032 | 展示利润 | WP04-08 实现 CALC2 原场景与最终来源保护 |
| AC033 | E54直接算术 | WP04-08 实现 CALC2 原场景与最终来源保护 |
| AC034 | 计算 | WP04-08 实现 CALC2 原场景与最终来源保护 |
| AC035 | 计算封存 | WP04-08 实现 CALC2 原场景与最终来源保护 |
| AC036 | 显示汇总 | WP04-08 实现 CALC2 原场景与最终来源保护 |
| AC037 | A10仍给旧inputDigest | WP04-08 实现 CALC2 原场景与最终来源保护 |
| AC038 | 旧A10执行 | WP04-08 实现 CALC2 原场景与最终来源保护 |
| AC039 | 最终计算/封存 | WP04-08 实现 CALC2 原场景与最终来源保护 |
| AC040 | 最终I02 | WP04-08 实现 CALC2 原场景与最终来源保护 |
| AC041 | 新计算/封存/采用 | WP04-08 实现 CALC2 原场景与最终来源保护 |
| AC042 | 原A10 key/body/header重发 | WP04-08 实现 CALC2 原场景与最终来源保护 |
| AC043 | 重试 | 本卡提供对应草稿、权限或来源基础。WP14-08 重放原状态、权限撤销或原键响应组合 |
| AC044 | 原Key重放 | 本卡提供对应草稿、权限或来源基础。WP14-08 重放原状态、权限撤销或原键响应组合 |
| AC045 | 锁内重查Command | 本卡提供对应草稿、权限或来源基础。WP14-08 重放原状态、权限撤销或原键响应组合 |
| AC046 | 重放 | 本卡提供对应草稿、权限或来源基础。WP14-08 重放原状态、权限撤销或原键响应组合 |
| AC047 | 恢复 | 本卡提供对应草稿、权限或来源基础。WP14-08 重放原状态、权限撤销或原键响应组合 |
| AC048 | 同Key重放 | WP14-08 重放原状态、权限撤销或原键响应组合 |
| AC049 | A13 | WP04-08 → WP04-09 提供准确 Run 后封存、控制或真实消费者采用 |
| AC050 | A13 | WP04-08 → WP04-09 提供准确 Run 后封存、控制或真实消费者采用 |
| AC051 | A13封存 | WP04-08 → WP04-09 提供准确 Run 后封存、控制或真实消费者采用 |
| AC052 | 封存/采用 | WP04-08 → WP04-09 提供准确 Run 后封存、控制或真实消费者采用 |
| AC053 | 新Key重复封存 | WP04-08 → WP04-09 提供准确 Run 后封存、控制或真实消费者采用 |
| AC054 | 读历史Version | WP04-08 → WP04-09 提供准确 Run 后封存、控制或真实消费者采用 |
| AC055 | 页面mount | 本卡提供对应草稿、权限或来源基础。WP14-03 按业务工作簿的完整前置和数据重放 |
| AC056 | 新I03引用 | WP04-08 → WP04-09 提供准确 Run 后封存、控制或真实消费者采用 |
| AC057 | 目标执行 | WP04-08 → WP04-09 提供准确 Run 后封存、控制或真实消费者采用 |
| AC058 | I03 | WP04-08 → WP04-09 提供准确 Run 后封存、控制或真实消费者采用 |
| AC059 | 共同事务 | WP04-08 → WP04-09 提供准确 Run 后封存、控制或真实消费者采用 |
| AC060 | 原Owner回读 | WP04-08 → WP04-09 提供准确 Run 后封存、控制或真实消费者采用 |
| AC061 | 消费者修订 | WP04-08 → WP04-09 提供准确 Run 后封存、控制或真实消费者采用 |
| AC062 | I05 | WP04-08 → WP04-09 提供准确 Run 后封存、控制或真实消费者采用 |
| AC063 | 更正 | WP04-08 → WP04-09 提供准确 Run 后封存、控制或真实消费者采用 |
| AC064 | 同目标事务 | WP04-08 → WP04-09 提供准确 Run 后封存、控制或真实消费者采用 |
| AC065 | I04 | WP14-08 联验当前来源变化、通知投递或独立恢复 |
| AC066 | I04重放 | WP14-08 联验当前来源变化、通知投递或独立恢复 |
| AC067 | 旧成功结果应用 | WP14-08 联验当前来源变化、通知投递或独立恢复 |
| AC068 | 读取当前 | WP14-08 联验当前来源变化、通知投递或独立恢复 |
| AC069 | 普通较新success消息 | WP14-08 联验当前来源变化、通知投递或独立恢复 |
| AC070 | 恢复RefreshJob | WP14-08 联验当前来源变化、通知投递或独立恢复 |
| AC071 | A23 | 本卡提供对应草稿、权限或来源基础。WP14-03 按业务工作簿的完整前置和数据重放 |
| AC072 | A23 | 本卡提供对应草稿、权限或来源基础。WP14-03 按业务工作簿的完整前置和数据重放 |
| AC073 | A24 | WP14-09 核对状态、旧写者、准确旧源或部署切换 |
| AC074 | Main请求估算 | 本卡提供对应草稿、权限或来源基础。WP14-02 换成 Main 实际受理原件及跨域权限，再跑原场景 |
| AC075 | 保存当前后继 | 本卡提供对应草稿、权限或来源基础。WP14-03 按业务工作簿的完整前置和数据重放 |
| AC076 | 绑定保存 | 本卡提供对应草稿、权限或来源基础。WP14-03 按业务工作簿的完整前置和数据重放 |
| AC077 | A08 | 本卡提供对应草稿、权限或来源基础。WP14-03 按业务工作簿的完整前置和数据重放 |
| AC078 | 保存/计算 | 本卡提供对应草稿、权限或来源基础。WP14-03 按业务工作簿的完整前置和数据重放 |
| AC079 | 内部估算 | 本卡提供对应草稿、权限或来源基础。WP14-03 按业务工作簿的完整前置和数据重放 |
| AC080 | 新正式消费尝试 | WP14-03 按业务工作簿的完整前置和数据重放 |
| AC081 | 旧资料读取/采用 | WP14-09 核对状态、旧写者、准确旧源或部署切换 |
| AC082 | 新接入采用 | WP14-09 核对状态、旧写者、准确旧源或部署切换 |
| AC083 | 存量采用 | WP14-09 核对状态、旧写者、准确旧源或部署切换 |
| AC084 | Legacy读取 | WP14-09 核对状态、旧写者、准确旧源或部署切换 |
| AC085 | 字段采用 | WP14-09 核对状态、旧写者、准确旧源或部署切换 |
| AC086 | A27 | WP14-09 核对状态、旧写者、准确旧源或部署切换 |
| AC087 | A27 | WP14-09 核对状态、旧写者、准确旧源或部署切换 |
| AC088 | 准备读或最终提交 | WP14-09 核对状态、旧写者、准确旧源或部署切换 |
| AC089 | 设计交付 | WP14-03 按业务工作簿的完整前置和数据重放 |
| AC090 | 查询Version/历史回执 | 本卡提供对应草稿、权限或来源基础。WP14-08 重放原状态、权限撤销或原键响应组合 |
| AC091 | R1读取/存储/摘要 | 本卡提供对应草稿、权限或来源基础。WP14-03 按业务工作簿的完整前置和数据重放 |
| AC092 | 编码/相等比较 | WP14-03 按业务工作簿的完整前置和数据重放 |
| AC093 | Main来源绑定 | 本卡提供对应草稿、权限或来源基础。WP14-02 换成 Main 实际受理原件及跨域权限，再跑原场景 |
| AC094 | 请求解析 | 本卡提供对应草稿、权限或来源基础。WP14-03 按业务工作簿的完整前置和数据重放 |
| AC095 | 当前源关联门与本地事务 | 本卡提供对应草稿、权限或来源基础。WP14-02 换成 Main 实际受理原件及跨域权限，再跑原场景 |
| AC096 | A23 | 本卡提供对应草稿、权限或来源基础。WP14-02 换成 Main 实际受理原件及跨域权限，再跑原场景 |
| AC097 | 直接A10 | WP04-08 实现 CALC2 原场景与最终来源保护 |
| AC098 | 直接A13 | WP04-08 → WP04-09 提供准确 Run 后封存、控制或真实消费者采用 |
| AC099 | 各自Outbox提交 | WP04-08 → WP04-09 提供准确 Run 后封存、控制或真实消费者采用 |
| AC100 | 消费失效投影 | WP04-08 → WP04-09 提供准确 Run 后封存、控制或真实消费者采用 |
| AC101 | A28三轴 | WP14-08 联验当前来源变化、通知投递或独立恢复 |
| AC102 | A28 | WP14-08 联验当前来源变化、通知投递或独立恢复 |
| AC103 | A28 | WP14-08 联验当前来源变化、通知投递或独立恢复 |
| AC104 | A28重查 | WP14-08 联验当前来源变化、通知投递或独立恢复 |
| AC105 | A28应用 | WP14-08 联验当前来源变化、通知投递或独立恢复 |
| AC106 | A28 | WP14-08 联验当前来源变化、通知投递或独立恢复 |
| AC107 | A28 | WP04-08 实现 CALC2 原场景与最终来源保护 |
| AC108 | A09 | 本卡提供对应草稿、权限或来源基础。WP14-03 按业务工作簿的完整前置和数据重放 |
| AC109 | 计算 | WP04-08 实现 CALC2 原场景与最终来源保护 |
| AC110 | 保存/计算 | 本卡提供对应草稿、权限或来源基础。WP14-03 按业务工作簿的完整前置和数据重放 |

| 后继／直接断言 | 场景 | WP04-07 证据边界及未完成出口 |
| --- | --- | --- |
| GAC01 | GENERAL材料钢材KG/EA，纸对象不存在，保存并计算 | 本卡覆盖模型、来源或复制中的相关子场景。WP14-03 重放业务工作簿的完整声明与断言 |
| GAC02 | GENERAL输入F/C/B或paperInfo | 本卡覆盖模型、来源或复制中的相关子场景。WP14-03 重放业务工作簿的完整声明与断言 |
| GAC03 | 真实线缆M/EA、紧固件EA/EA | WP04-08 复核正式计算、量纲覆盖和实际来源守卫 |
| GAC04 | 材料率KG而用量L | WP04-08 复核正式计算、量纲覆盖和实际来源守卫 |
| GAC05 | 输出单位同code但binding版本已换，RATE仍依旧outputRef | WP04-08 复核正式计算、量纲覆盖和实际来源守卫 |
| GAC06 | 两个Owner材料同名不同版本或组织 | 本卡覆盖模型、来源或复制中的相关子场景。WP14-03 重放业务工作簿的完整声明与断言 |
| GAC07 | 工程Item和ERP物料两侧都有但mapping未知 | 本卡覆盖模型、来源或复制中的相关子场景。WP14-03 重放业务工作簿的完整声明与断言 |
| GAC08 | ESTIMATE_SPECIFICATION完整且RATE假设、UOM币种真实 | 本卡覆盖模型、来源或复制中的相关子场景。WP14-03 重放业务工作簿的完整声明与断言 |
| GAC09 | 人工材料规格但使用冒称Owner钢材价格 | 本卡覆盖模型、来源或复制中的相关子场景。WP14-03 重放业务工作簿的完整声明与断言 |
| GAC10 | 材料身份未知无规格而name非空 | 本卡覆盖模型、来源或复制中的相关子场景。WP14-03 重放业务工作簿的完整声明与断言 |
| GAC11 | 位置确实NOT_REQUIRED且null | 本卡覆盖模型、来源或复制中的相关子场景。WP14-03 重放业务工作簿的完整声明与断言 |
| GAC12 | 来源要求Occurrence而位置null | 本卡覆盖模型、来源或复制中的相关子场景。WP14-03 重放业务工作簿的完整声明与断言 |
| GAC13 | 同物料LEFT/RIGHT两个真实Occurrence | 本卡覆盖模型、来源或复制中的相关子场景。WP14-03 重放业务工作簿的完整声明与断言 |
| GAC14 | 同来源Occurrence重复两行换basisKey/rate | 本卡覆盖模型、来源或复制中的相关子场景。WP14-03 重放业务工作簿的完整声明与断言 |
| GAC15 | MaterialUse过程与CostLine.processId不一致 | 本卡覆盖模型、来源或复制中的相关子场景。WP14-03 重放业务工作簿的完整声明与断言 |
| GAC16 | 只改变展示顺序 | 本卡覆盖模型、来源或复制中的相关子场景。WP14-03 重放业务工作簿的完整声明与断言 |
| GAC17 | q100/200且PER_LOT3L | WP04-08 复核正式计算、量纲覆盖和实际来源守卫 |
| GAC18 | 每生产批3L且3批，未给本情景总量 | WP04-08 复核正式计算、量纲覆盖和实际来源守卫 |
| GAC19 | 输入净用量但损耗归一未证 | WP04-08 复核正式计算、量纲覆盖和实际来源守卫 |
| GAC20 | Owner gross用量被人工改值但仍带usageBinding | WP04-08 复核正式计算、量纲覆盖和实际来源守卫 |
| GAC21 | NOT_COSTED材料有明确范围原因 | WP04-08 复核正式计算、量纲覆盖和实际来源守卫 |
| GAC22 | NOT_COSTED没有理由或仍有收费行 | WP04-08 复核正式计算、量纲覆盖和实际来源守卫 |
| GAC23 | 无任何成本行 | WP04-08 复核正式计算、量纲覆盖和实际来源守卫 |
| GAC24 | NONE_CONFIRMED有材料或缺理由 | WP04-08 复核正式计算、量纲覆盖和实际来源守卫 |
| GAC25 | GENERAL误用DIMENSIONAL | WP04-08 复核正式计算、量纲覆盖和实际来源守卫 |
| GAC26 | 纸profile原100/200示例 | WP04-08 复核正式计算、量纲覆盖和实际来源守卫 |
| GAC27 | 纸WHOLE_SHEET又加F主纸 | WP04-08 复核正式计算、量纲覆盖和实际来源守卫 |
| GAC28 | 纸主材加真实胶料KG/EA且paperRole=null | WP04-08 复核正式计算、量纲覆盖和实际来源守卫 |
| GAC29 | GENERAL改profile为纸却沿用旧RATE | 本卡覆盖模型、来源或复制中的相关子场景。WP14-03 重放业务工作簿的完整声明与断言 |
| GAC30 | PRICE只有旧selector签名无v2能力 | 本卡覆盖模型、来源或复制中的相关子场景。WP14-03 重放业务工作簿的完整声明与断言 |
| GAC31 | 任一sourceMember如ERP映射离线但PRIMARY成功 | WP04-08 复核正式计算、量纲覆盖和实际来源守卫 |
| GAC32 | SourceNotice命中BOM/Route member | WP14-08 联验跨域通知、权限和原键恢复 |
| GAC33 | 新notice途中旧refresh成功迟回 | WP14-08 联验跨域通知、权限和原键恢复 |
| GAC34 | A10响应丢失，原key重试 | WP04-08 复核正式计算、量纲覆盖和实际来源守卫 |
| GAC35 | 同key换v1/v2路由或schema | WP14-08 联验跨域通知、权限和原键恢复 |
| GAC36 | 旧命令终态且当前写权撤销、读权保留 | WP14-08 联验跨域通知、权限和原键恢复 |
| GAC37 | 当前读/成本披露权撤销 | WP14-08 联验跨域通知、权限和原键恢复 |
| GAC38 | A13确认的结构披露与计划不同 | WP04-08 → WP04-09 接准确版本和真实消费者 |
| GAC39 | v2复制材料/usage/rate跨层依赖 | 本卡覆盖模型、来源或复制中的相关子场景。WP14-03 重放业务工作簿的完整声明与断言 |
| GAC40 | 复制真实Main源但缺新OptionKey Claim | 本卡覆盖模型、来源或复制中的相关子场景。WP14-02 重放真实 Main Claim。WP04-08 核计算处不得绕过 |
| GAC41 | 旧v1→v2采用 | WP14-09 联验版本采用、旧写者与切换 |
| GAC42 | 旧纸稿转GENERAL | WP14-09 联验版本采用、旧写者与切换 |
| GAC43 | QTN无v2 decoder或仅自报supported | WP04-08 → WP04-09 接准确版本和真实消费者 |
| GAC44 | QTN真实支持v2、准确Version/tier及全部当前门 | WP04-08 → WP04-09 接准确版本和真实消费者 |
| GAC45 | QTN显示/文档模板仅支持纸字段 | WP04-08 → WP04-09 接准确版本和真实消费者 |
| GAC46 | 新v2估算后旧Quote/订单历史回读 | WP04-08 → WP04-09 接准确版本和真实消费者 |
| GAC47 | 新Version替代已采用旧Version | WP04-08 → WP04-09 接准确版本和真实消费者 |
| GAC48 | 来源技术Frozen但VER未通过 | WP04-08 → WP04-09 接准确版本和真实消费者 |
| GAC49 | 一般材料明细试图写OrderMaterial/BOM | WP04-08 → WP04-09 接准确版本和真实消费者 |
| GAC50 | 旧写者仍能改已接入scope | WP14-09 联验版本采用、旧写者与切换 |
| GAC51 | 币种、数量精度、金额边界、零价理由或舍入临界 | WP04-08 复核正式计算、量纲覆盖和实际来源守卫 |
| GAC52 | 真实多批、非线性配方/联副产分摊需求 | WP04-08 复核正式计算、量纲覆盖和实际来源守卫 |
| R01-A | GAC26、GAC41 | 本卡覆盖模型、来源或复制中的相关子场景。WP14-03 重放业务工作簿的完整声明与断言 |
| R01-B | GAC02、GAC26 | 本卡覆盖模型、来源或复制中的相关子场景。WP14-03 重放业务工作簿的完整声明与断言 |
| R01-C | GAC23、GAC26 | 本卡覆盖模型、来源或复制中的相关子场景。WP14-03 重放业务工作簿的完整声明与断言 |
| R02-A | GAC27、GAC29、GAC30 | 本卡覆盖模型、来源或复制中的相关子场景。WP14-03 重放业务工作簿的完整声明与断言 |
| R02-B | GAC27、GAC30 | 本卡覆盖模型、来源或复制中的相关子场景。WP14-03 重放业务工作簿的完整声明与断言 |
| R02-C | GAC26、GAC30 | 本卡覆盖模型、来源或复制中的相关子场景。WP14-03 重放业务工作簿的完整声明与断言 |
| R02-D | GAC30–GAC33、GAC38、GAC44 | WP04-08 复核正式计算、量纲覆盖和实际来源守卫 |
| R02-E | GAC29、GAC39、GAC42 | 本卡覆盖模型、来源或复制中的相关子场景。WP14-03 重放业务工作簿的完整声明与断言 |

## 同一 PR 台账与总控复核

- 产品候选为 `58a921fb07a2bdeb454488ca254cc7c6af0cc291`，登记在 [PR #1379](https://github.com/GTX537/CP6/pull/1379)。本卡台账中的 `remote_main_sha` 暂记远端必须包含的候选祖先，并非已确认合并 SHA。只有该 PR 合入受保护 main，且总控核对远端同时包含产品候选和本次台账提交后，卡级 DONE 登记才生效；ERP-EST-01 的原 AC、必需修订及后继实际采用仍未全部完成。
- 总控首轮独立复核 **FAIL**：合并树 `c2bd8aa847cb3f858367f60eca4f29c570fdb759` 的后端定向 139/139（其中权限反射 74/74、迁移 3/3、独立探针 2/2）及前端 14/14 均通过；七项原 HTTP 用例因固定端口未运行，故当轮存在卡定验证缺口。原件：`D:/CP6-test-artifacts/WP04-07/coord-verify-20261206T034618Z/RECEIPT.md`。
- 总控补充复核 **PASS_WITH_NITS**：同一合并树补跑上述七项原用例 7/7 通过。NIT 为原 HTTP 用例写死端口，属主线 WP04-04～06 既有写法，按复核裁定非阻塞。原件：`D:/CP6-test-artifacts/WP04-07/coord-verify-r1-20261206T040537Z/RECEIPT.md`。

### 有效时间与迁移登记

本卡仅有一轮执行，按执行窗口 `2026-12-05 19:31:44 UTC` 至 `2026-12-05 20:53:57 UTC` 的实际起止计 **4,933 秒**。不计总控复核、等待和本次台账工作。M 卡预算 14,400 秒；未新增拆卡或动用缓冲。新增迁移为 `20261205195000_EstimateFullDraftV2`，仅在隔离 PostgreSQL 验证前滚及权限、旧原件摘要，未迁移真实业务库。
