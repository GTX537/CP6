# WP04-06 交付报告

## 开工与前置

- Main 基线为 7a281ce477043ae969eee42b4c00852fde46d042，树为 0e9af0b513aa72d460b6e84fbfabd68428895cb7。#1375 已采用 WP04-05 原版选择、控制和普通读门。DEV-2 开工时空闲、干净，登记 CP6:WP04-06，Owner 为 CP6-EXEC，任务分支为 codex/wp04-06。
- WP02-10、WP02-13、WP04-05、WP04-33、WP10-47、WP11-01 及拆分余卡递归为 DONE。已核直接交付 SHA 属于远端基线，实际复用 Main 授权和原操作账、经营产品物料身份、UOM 与币种 Owner。
- 互斥资源覆盖 Main:erp-price-owner、原卡的四个 Price 文件及 EST 服务、控制器和相关合同。DEV-1 的 MAIN-HEALTH-01 差异与本卡逐路径核对。隔离 PostgreSQL 使用 55471，HTTP 探针使用 55472、55473、55474。
- 2026-12-04T19:42:33Z 开始执行。3 小时停模型线为 2026-12-04T22:42:33Z。

## 不变量与实际出口

1. 价格候选来自 Estimate 的准确租户、法人、Base、客户与完整十字段纸构成，生效日期显式传入。沿用 SheetPricePublishedHeadsV1 的生效版本与控制。当候选缺少唯一裁决时返回 CONFLICT。所有价格状态与键冲突先过 SheetPriceOriginalReadV1。
2. LookupCriteria 保留 EST-SELECTOR/2 的完整字段和非适用字段的明确空值。固定材料身份、角色、币种/UOM 原引用与全部计划数量档。整张费率需准确 PriceVersion 和独立版本化覆盖政策。两个成员分别进入证据、最终保护和反向索引。
3. PRICE 与 EST 分别核对 0..18 和 0..12 的精度能力。使用定点字符串与精确整数计算，明确在 EST 预期精度舍入的位置执行 HALF_EVEN。价格/UOM/币种引用保留原身份、版本、摘要和用途。
4. 唯一的 Main 外层 PostgreSQL 事务持有价格身份、独立覆盖政策和来源读取保护。每条材料采用时按原票据和当前 Owner 重核，原结果、审计、成员绑定一次提交。任一材料、授权或写入失败均无新 Run。确认中止才按原键重试，提交回包未知时可恢复原 Run。
5. I04 按稳定 eventId 与出站原 bytes 重投。异体单独存档，观察代次增量只来自已记通知。后续使用每次向实际 Owner 重核。历史原 Run、数量档与用量完整保留。

| Main 出口 | 权限与原键语义 |
| --- | --- |
| POST /api/main/v2/estimate-sheet-prices/lookup | EST query、金额及单价字段、普通 PRICE 读门、伙伴范围和依赖 Owner。返回价格原版本、两个来源成员、覆盖证据和作用域绑定的 Owner 票据。 |
| POST /api/main/v2/estimate-sheet-prices/runs | 同一读门用于原 Run 恢复。新决定另核 EST add 和金额、单价写权。Idempotency-Key 同体恢复，异体在原件可读后返回冲突。显式材料全集与每材料使用理由属于原命令。 |
| GET /api/main/v2/estimate-sheet-prices/runs/{key} | 先核 EST 读权，再逐项核 PRICE、Policy、材料和产品原件。不可读与缺失复用 PRICE_ORIGINAL_NOT_FOUND。 |
| POST /api/main/v2/sheet-prices/estimate-coverage-policies | 普通 PRICE 读门与当前 control/单价写权。覆盖政策的价格、材料、币种、度量和输出单位及适用窗口逐项固定。policyId 和 revision 已占用时，先读原件再回同体或报异体。 |
| 受信 Main SourceNotice 接线 | 以持久 outbox 为原件核对已授权的价格与政策，记录 RECORDED、DUPLICATE 或 CONFLICT。真实投递和跨域刷新由 WP14-08 联验。 |
| 旧 POST /api/estimate-calcs/calculate | 已退役对历史 Estimate 价表的直读。旧草稿试算仍用原通用码和公式。旧列表、历史价格原件和旧估算记录保持现有身份和结构。 |

## 原范围、验收与 AC

| 原范围 / 验收 | 本卡证据与接续 |
| --- | --- |
| 完整 selectorDigest、whole-sheet coverage、多材料和数量档 | PRICE P15/P17/P19/P21/P22，EST AC018/019/022/023。明确的整张政策和准确材料、完整构成、依赖 UOM/币种、活动档全部进入匹配与证明。第二材料缺失、只有 PRIMARY、纸层模式误用、替换背纸或超数量区间的场景拒绝。 |
| SourceRef、RateValue 和 Proof 无损 | PRICE P18/P19，修订 COM-PRICE-EST-UNIT-SCALE。精确的 PRICE 版本与 UOM/币种版本保留。EST 小数或单位精度第 13 位明确拒绝。 |
| OwnerGuard、真实事务、原件与暂停 | PRICE P20/P24/P25/P27。新的 Main 板纸材料成本 Run 持源门提交，保护对象和真实意图绑定。停用阻新采用，原 Run 的数量、用量和引用按原键恢复。 |
| SourceNotice、旧直读 | PRICE P23/P26/P28，EST AC065/066。价格和政策均追加 SourceNotice，重放去重、异体隔离、迟到只推进观察代次。旧直读已经收口。 |

## 剩余出口

| task-definitions.json 直接依赖边 | 后继验收 |
| --- | --- |
| WP04-06 → WP04-07 | 完整 EST Draft/Binding 接受、显式假设、复制后重获源证据及实际物料角色。技术用量、工程位置、分层与辅料使用各自 Owner。 |
| WP04-06 → WP14-02 | P27 的真实商业交接，保持估算引用、价格事实与报价决定边界。 |
| WP04-06 → WP14-03 | P02/P04/P05/P07/P15/P16/P18/P19/P21–24/P27 的正式目标原例。接续真压纹 Owner、非当前业务日原件、准确旧头、不同背纸、ImportDiv 变化与加密文件证据。压纹和历史业务时点的具体实际提供者请总控登记。 |
| WP04-06 → WP14-06 | P27 的财务组合以价格原版本和 EST 正式引用实测。 |
| WP04-06 → WP14-08 | P09/P11/P13/P20/P24–26 的跨域撤权、未知提交、迟到通知、完整 QTN/EST 最终参与和原结果审查。 |
| WP04-06 → WP14-09 | P23/P28 的旧写者纳管、历史采用、实际 PrimaryWriter 切换、真实迁移与回退演练。 |

隔离正例使用 SIMULATED 业务记录。只有压纹字典通过测试夹具提供模拟原件，PRICE 发布、PRICE 控制、材料身份、单位、币种和最终事务走实际 Main 合同。已归档的 MSBBPA010 原设计工作簿与 PRICE/EST R2 冻结文本用于核对。PA130 原母版继承模块记载的档案缺口，现行产品核验以冻结合同和实际原件为据。

## 验证与主线对照

验证证据目录为 D:/CP6-test-artifacts/WP04-06/exec-20261204T194233Z/。执行收口记录为 2026-12-04T20:47:27Z，停模型线为 2026-12-04T22:42:33Z。后端在可回收的 PostgreSQL 18 实例和 .NET SDK 10.0.404 Release 下按受影响集执行。全组及主线对照的源快照仅叠加了测试宿主默认回环端口 55475。定向复验用例自行指定回环端口，源码直接来自 DEV-2。

| 证据 | 源码树与执行结果 | TRX SHA-256 |
| --- | --- | --- |
| candidate.trx | 1440c4f66125bb7a1f7261e24ae728197128fd8e，108 项，96 通过，12 失败，0 跳过。WP04-06 新用例 12/12。 | 09c1235d493f7f37f728d57582af290948b99ddfc0c737ab4b3135959462c42b |
| candidate-recheck.trx | a2616754898ab569a729ce67d6118435cbf75a4c，25/25 通过，0 跳过。复验 WP04-06、ERP 权限种子和权限种子联锁。 | 766769252697234ca2b9b6c70c83cc12dadf3cf23115b2cc09ce9a4a2a68db88 |
| main-affected.trx | 0e9af0b513aa72d460b6e84fbfabd68428895cb7，12 项，1 通过，11 失败，0 跳过。仅一次失败对照及旧列表探针。 | 99c1076ca02b716d7e12cea3a305b6af8af64ba3db3d37edd706cb5affff0bb9 |

受影响集的新增失败是 ERP 权限种子只读目录的精确预期。追加 EST query 后已由复验通过，并验证既有角色授权清单保持原结果。其余 11 个权限反射用例与准确主线同指纹，见下表和 candidate-fingerprints.json。最终提交的产品与测试源与复验源码树逐路径核对，随后变化仅为本交付报告。

| 主线对照 | 结果 |
| --- | --- |
| CP6.Tests.ErpPermissionAttributeTests.EveryMutatingAction_IsGuarded_WithConventionalKeyOrExemption | 候选和主线同一失败指纹 |
| CP6.Tests.MesPermissionAttributeTests.AdoptedOwnerReads_RequireIndependentQuery_WhileLegacyUnadoptedReadsRemainUnchanged | 候选和主线同一失败指纹 |
| CP6.Tests.MesPermissionAttributeTests.EveryNonGetAction_IsGuarded_WithConventionalKey | 候选和主线同一失败指纹 |
| CP6.Tests.MesPermissionAttributeTests.MesControllers_AreDiscovered | 候选和主线同一失败指纹 |
| CP6.Tests.OawfPermissionAttributeTests.EveryMutatingAction_IsGuarded_WithConventionalKeyOrExemption | 候选和主线同一失败指纹 |
| CP6.Tests.PlanPubPermissionAttributeTests.EveryMutatingAction_IsGuarded_WithConventionalKeyOrExemption | 候选和主线同一失败指纹 |
| CP6.Tests.PlanPubPermissionAttributeTests.ReadPermissions_MatchCurrentDeclaredBindings | 候选和主线同一失败指纹 |
| CP6.Tests.PlanPubPermissionAttributeTests.ResourceKeys_MatchIndependentOracle_Exactly | 候选和主线同一失败指纹 |
| CP6.Tests.Wms.WmsPermissionAttributeTests.EveryMutatingAction_HasRequirePermission_WithConventionalKey | 候选和主线同一失败指纹 |
| CP6.Tests.Wms.WmsPermissionAttributeTests.ReadOnlyGetAction_UsesAReadOrManagementPermissionWhenPresent | 候选和主线同一失败指纹 |
| CP6.Tests.Wms.WmsPermissionAttributeTests.WmsControllers_AreDiscovered | 候选和主线同一失败指纹 |
| 旧 PRICE 列表 HTTP 状态和正文 | 候选与主线原件逐字节相等。SHA-256 为 02b96659b87e3b35869b1faceae41157ea6d9f5cb2c2018bc8cc9583287b3597。 |
| 旧 Calculate 退役红测 | red-legacy.trx 记录基线仍取隔离旧表价 999。SHA-256 为 6dd63cdc18802ca6225dc807f0fc71e89a4ae99ecd4e48b103b754915152c9c2。 |

前端定向 Vitest 27/27 通过，vue-tsc 和 Vite 构建通过。摘要见 candidate-web-frontend-summary.json。冻结 MSBBPA010 原工作簿索引见 original-workbook-index.json。

提交候选保留在 DEV-2 的本地工作分支，供总控独立复核。隔离实例、测试宿主与编译进程结束后按本卡路径和端口核对。验证范围为本地模拟业务原件和实际 Main 合同。

## 改动文件

- CP6.Core/Services/Erp/EstimateCalcService.cs
- CP6.Core/Services/Erp/EstimateSheetPriceContractV2.cs
- CP6.Core/Services/Erp/EstimateSheetPriceOwnerV2.cs
- CP6.Core/Services/Erp/EstimateSheetPriceStoreV2.cs
- CP6.Core/Services/Erp/EstimateSheetPriceValuesV2.cs
- CP6.Core/Services/Erp/SheetPricePreflightV1.cs
- CP6.Core/Services/Erp/SheetPricePublicationStoreV1.cs
- CP6.Core/Services/Erp/SheetPricePublicationV1.Estimate.cs
- CP6.Persistence.PostgreSql/Migrations/Core/20261204195000_EstimateSheetPriceV2.cs
- CP6.Tests/Erp/EstimateSheetPriceMigrationPostgreSqlTests.cs
- CP6.Tests/Erp/EstimateSheetPricePostgreSqlTests.cs
- CP6.Tests/Erp/SheetPricePublicationPostgreSqlTests.cs
- CP6.Tests/ErpPermissionSeedTests.cs
- CP6.Tests/SheetPricePermissionRoutesTests.cs
- CP6.WebApi/Controllers/Erp/EstimateCalcController.cs
- CP6.WebApi/Controllers/Erp/SheetUnitPriceController.cs
- CP6.WebApi/Program.cs
- CP6.WebApi/Seed/ErpPermissionSeed.cs
- docs/development/evidence/WP04-06/DELIVERY.md

## 自查表

| 项目 | 证据或适用说明 |
| --- | --- |
| A1 | CP6.Tests/Erp/EstimateSheetPricePostgreSqlTests.cs:275 的 WP0406_http_recovery_checks_read_authority_before_replaying_or_exposing_an_occupied_key。实际 Program 比较无读权与缺原键的响应字节，含 GET、同体 POST、异体 POST。普通 PRICE 读门继续核法人、Base、客户及外部原件权限。 |
| A2 | CP6.Core/Services/Erp/EstimateSheetPriceOwnerV2.cs:132 的 RequireEstimateRead 在 Load 和持久原通知查询之前。WP0406_estimate_held_price_identity_through_real_commit_and_recovers_lost_reply 复验仅失去写权时仍能恢复，异体在可读时冲突。 |
| A3 | CP6.Core/Services/Erp/SheetPricePublicationV1.Estimate.cs:41 的 ResolveEstimates、GuardEstimates、RequireNoticeOriginal 复用 SheetPriceOriginalReadV1。EST 成本字段读取和动作在实际 UoW 内复核。 |
| A4 | CP6.Tests/SheetPricePermissionRoutesTests.cs:24 以 HTTP 动词与准确路由模板登记。WP0406_estimate_price_routes_use_authenticated_owner_decisions 检查入口显式授权和 Owner 结果处理。通用反射历史条目沿用。 |
| B1 | CP6.Tests/Erp/SheetPriceLegacyObservationTests.cs:11 的 WP0404_legacy_price_list_keeps_original_status_and_body_for_unregistered_scope，候选与主线的 legacy-response.bin 逐字节对照。历史价格原件前滚摘要复验见 D4。 |
| B2 | CP6.Entity/DTOs/Erp/EstimateCalcDto.cs:22 的既有 EstimateCalcDto 请求模型和控制器旧入口均保留。WP0406_request_rejects_duplicate_missing_or_noncanonical_fields 对新 v2 入口验证缺项、重复字段及非规范 UUID。 |
| B3 | CP6.Core/Services/Erp/EstimateCalcService.cs:239 的 CalculateAsync 已移除旧表选价。WP0406_legacy_estimate_calculate_does_not_consume_old_price_table 在基线复现 999，候选回到旧常规试算。旧价格列表对照见 B1。 |
| C1 | CP6.Core/Services/Erp/EstimateSheetPriceValuesV2.cs:16 对选择器生成摘要。价格、物料、命令和策略使用 Guid/准确版本比较。SelectorDigest 规范物料集合与依赖顺序，保留活动数量档的业务顺序。多材料回执用例交换材料提交顺序并按原意图恢复。 |
| C2 | CP6.Core/Services/Erp/EstimateSheetPriceContractV2.cs:89 的 EstimateSheetPriceRequestV2 校验闭合字段与小写 D 形 UUID。命令请求头继续使用 D 形值比较。原 Owner、version、digest、purpose 逐字段核对。 |
| C3 | CP6.Tests/Erp/EstimateSheetPricePostgreSqlTests.cs:266 的 WP0406_request_rejects_duplicate_missing_or_noncanonical_fields，另由 WP0406_http_recovery_checks_read_authority_before_replaying_or_exposing_an_occupied_key 以大写请求头恢复同一键。 |
| D1 | CP6.Persistence.PostgreSql/Migrations/Core/20261204195000_EstimateSheetPriceV2.cs:99 以原表直接 ACL 加原 schema 的直接 USAGE 推导权限。实际隔离迁移用例同时构造缺 schema USAGE 与纯成员。 |
| D2 | CP6.Tests/Erp/EstimateSheetPriceMigrationPostgreSqlTests.cs:14 的迁移用例验证仅有价格版本读权的角色可读覆盖政策原件，查询依赖索引、通知及操作账仍受各业务原件直接权限限制。 |
| D3 | CP6.Tests/Erp/EstimateSheetPriceMigrationPostgreSqlTests.cs:14 的迁移用例确认 PUBLIC 和纯成员 schema、表、函数直接授权为零。成员继承可读写，撤组后失权。 |
| D4 | CP6.Tests/Erp/EstimateSheetPriceMigrationPostgreSqlTests.cs:14 的 WP0406_forward_migration_retains_price_and_estimate_originals_and_derives_only_direct_group_acl 对照历史 Standard、Estimate、旧估算原件三份 SHA-256，验证前滚后逐份相等。 |
| E1 | N/A，本卡使用 Main 内部与 HTTP 消费入口，前端恢复记录沿用现行实现。 |
| E2 | N/A，本卡新增恢复全部由 Main 原命令账处理。实际重试与未知回包见 F2。 |
| E3 | N/A，本卡未接入浏览器的结果应用或请求序号。SourceNotice 的持久化先后见 F3。 |
| E4 | N/A，旧草稿清空、切换和提交键逻辑沿用。 |
| E5 | N/A，本卡通过 Owner 错误码对外提供业务拒绝，页面文案和新 Binder 的展示归后继。 |
| E6 | N/A，前端回执匹配沿用现有业务入口。受影响前端组件按回归口径验证。 |
| F1 | CP6.Core/Services/Erp/EstimateSheetPriceOwnerV2.cs:36 的 CalculateAsync 使用 Main 外层事务。WP0406_complete_material_and_quantity_coverage_adopts_both_originals_and_preserves_history_after_retire 注入第二材料的落库失败并核零绑定、原键缺失。 |
| F2 | CP6.Tests/Erp/EstimateSheetPricePostgreSqlTests.cs:176 的 WP0406_estimate_held_price_identity_through_real_commit_and_recovers_lost_reply 使用两物理连接证明实际提交前价格身份锁仍在，模拟真实 PostgreSQL 40001 和随后的回滚确认丢失，并覆盖 COMMIT 成功后的回包丢失。WP0406_price_guard_reacquires_the_identity_after_savepoint_rollback 核回滚释放及实际重取。 |
| F3 | CP6.Tests/Erp/EstimateSheetPricePostgreSqlTests.cs:45 的多材料用例先核缺项零效果，再验完整价格通知重放、同键异体、旧通知迟到和历史字节相等。精度用例覆盖另一活动数量档落在政策边界之外。 |
| G1 | 本报告六条剩余出口逐边对应 task-definitions.json:5383、30362、30474、31012、31548、31958 的直接消费者，承接 WP04-05 的价格与估算剩余出口。 |
| G2 | CP6.Core/Services/Erp/EstimateSheetPriceOwnerV2.cs:36 的 Main 实际服务在 PostgreSQL 同事务持有 Owner 源门、核算材料成本、写绑定索引并保原结果。WP0406 的实际 Program 读取和重放走相同 Owner。后继完整 Draft 和 QTN 按依赖边采用。 |
