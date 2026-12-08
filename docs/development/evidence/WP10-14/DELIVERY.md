# WP10-14 采购实际收货、GR／PO 共同门与质量应用

R1 的范围、迁移和验证见[待检判断兼容旧租户写者](#r1-待检判断兼容旧租户写者)。

Main 线 DEV-1，执行方 CP6-EXEC，任务分支 `codex/wp10-14`。准入基线为 `2ca4ef4956fffd54ad778e6b46ad85569151fc88`（#1399）。远端分支和同卡 PR 开工时均无记录。S01-02、S01-05、S02-00、WP02-10、WP02-13、WP02-13b、WP07-06、WP09-02、WP10-13 均为 DONE，库存已提交切点 WP10-04 为 DONE。DEV-2 执行 WP10-05，登记资源与本卡无交集。

## 原范围与决定点

| 原范围 | 实现与验收 |
| --- | --- |
| 真实 PO／GR、准确逐叶许可及 IN／Stock／GR 同提交 | 原 GR 提供者把原许可 UUID、完整来源信封和逐行 Manifest 送入 WP10-13 的原请求入口。注册和冻结计划分别提交供下一阶段采用。物理执行只进入原 `CommitWithinOwnerAsync`，在同一 PostgreSQL `SERIALIZABLE` 事务里完成 Stock 源预算采用、业务数量流水、GR 实收事实及 IN 原回执。 |
| 待检及有据免检、IQC 实际来源 | Stock 的 `PENDING` 与有凭证的 `EXPLICIT_SKIP` 使用原逐行授权。待检的采购根禁止进入普通数量预留、分配或拣货。IQC 来源按已提交的 GR 叶、IN 凭证和精确 Stock Root 读取。原质量决定收件只索引同一业务身份和原字节，保留物理数量、批次及现行质量状态。 |
| 原结果与未知恢复 | 精确使用原许可与 GR 根查询或重放。原回执如仍可披露，返回程序集生成的原 IN 收货号和 Stock 操作。40001、40P01 支持按原许可整笔重试。提交回包不明时查询同一许可。 |

| 原验收 | 结论与证据 |
| --- | --- |
| PO100 两批 40／60 实收，待检禁止普通采用，Stock／IN／GR 同提交 | 隔离库四个实际 Stock Root 合计 100。两次实收中，各自的 GR、IN 原件与 Stock 执行共用一个 PostgreSQL 顶层事务 ID。实际 IQC 来源只在实收可读。见 [实收与同提交探针](../../../../CP6.Tests/Erp/PurchaseActualReceiptPostgreSqlTests.cs#L193)。 |
| 任一来源、容量或权限变化整笔回滚，缺 QC 不得通过，重复质量通知不增 Lot | 第二批第二行超过 99 容量时，库存和 IN 仍仅有第一批两行，GR 仍为 `NOT_RECEIVED`。专业依据后续失效和撤销实收权均阻止第二批。缺据拒出许可，通知后版先到与重复登记均不改变物理结果。见 [来源与回滚探针](../../../../CP6.Tests/Erp/PurchaseActualReceiptPostgreSqlTests.cs#L91)。 |
| 跨租户、本次无权拒绝新效果，保留已提交原件，重核披露和原键 | 跨租户专业原件在 GR 拒绝。本卡使用同一租户和读写门。撤权、错子键和不存在原根的查询回包逐字节相同。真实 COMMIT 后丢回包，从原许可取回原 IN 收货号和 Stock 操作。见 [跨租户专业原件](../../../../CP6.Tests/Erp/GoodsReceiptProviderInboundPostgreSqlTests.cs#L77)、[撤权与原键](../../../../CP6.Tests/Erp/PurchaseActualReceiptPostgreSqlTests.cs#L179) 和 [披露探针](../../../../CP6.Tests/Erp/PurchaseActualReceiptPostgreSqlTests.cs#L285)。 |

原 AC 与 32 项 PUR-PO-01 改挂见 [原验收映射](AC.md)。卡定义见 [任务定义](../../task-definitions.json#L18256) 和 [原任务卡](../../task-plans/WP10.md#wp10-14)。

- [PostgreSQL 基线](../../08-postgresql-baseline.md)
- [实施评估 WMS-IN-01](../../assessments/20261011/implementation-assessment.json#L9520)
- [WMS-IN-01 当前设计](../../../design-handbook/modules/WMS-IN-01.md)
- [事务与恢复修订](../../../design-handbook/remediation/03-transactions-and-recovery.md)
- [计划与物料映射修订](../../../design-handbook/remediation/05-planning-material-mapping.md)
- [恢复合同 schema](../../../design-handbook/remediation/assets/finance-recovery/contracts.schema.json)
- [Owner 采用目录](../../../design-handbook/remediation/assets/finance-recovery/owner-adoption.json)
- [运营原验收目录](../../assessments/20261011/catalogs/operations.json)

事务先取得现行授权根。库存原参加者预收 Canonical 及叶资源，采购提供者按 PO、Arrival、GR 持已有根门，IN 接续持本地来源与请求。PG `SERIALIZABLE` 将库存、GR、PO 及 IN 的读取固定到同一快照。采购在共同门采用 `StockCommittedCutV1`，保留原事务中的暂存事实互斥保护。权限失效的物理效果全部回滚。已提交历史保留，分别复核收货、GR 专业原件、目的范围和库存普通披露。

## 接口与原键

| 入口 | 现行许可与结果 |
| --- | --- |
| `POST /api/wms/inbound/v1/purchase-receipts/{id}/prepare` | `Idempotency-Key` 为原 GR 收货许可 UUID。首次准备或尚未冻结计划时须有绑定该 GR 目标的唯一强 `If-Match`。从已有 GR 门及当前 WMS 写门准备。 |
| `POST /api/wms/inbound/v1/purchase-receipts/{id}/post` | 使用同一原许可。不接受调用方重写来源、数量、仓位或质量结论。仅已提交的原计划可产生物理效果。原终态回放先过当前读门。 |
| `GET /api/wms/inbound/v1/purchase-receipts/{id}/results/{permit}` | 当前可读时原样返回原结果。原对象、原子键无命中或撤权统一 `404 IN_ORIGINAL_NOT_FOUND`。 |
| `HoldPurchaseInspectionSourceWithinOwnerAsync` | 调用方持原生事务。完整读门之后按 GR 原根和 part 查已提交 IN／Stock 关系，回准确原 leaf、政策来源、数量和 Stock Root。 |
| `ReceivePurchaseQualityNoticeWithinOwnerAsync` | 专业 Owner 先在同事务证明原决定、租户、环境、GR 与叶。收件登记使用原业务决定 ID、版本及叶去重。相同业务槽异文冲突。回 `RECEIVED`，由 WP10-46 继续核真实应用。 |

## 共用文件及旧写者

| 共用文件或旧入口 | 范围与兼容性依据 |
| --- | --- |
| `OperationsOwnerV1.cs` | 采购 IN 显式选择 `SERIALIZABLE`，以兼容 PO 既有预算参加门。其他入口沿用原默认事务。保留原认证根、出站前最终校验和异常协议。 |
| `GoodsReceiptProviderV1.Inbound.cs`、`GoodsReceiptProviderV1.Quality.cs` | 使用已交付的授权、GR 原件、Stock 来源及 QA 叶。新增 DI 将同一个实例接入 IN／质量来源注册，原接口与旧测试断言沿用。 |
| `StockMovementService.SourceControl.cs`、`StockMovementService.SourcePosting.cs`、`StockQuantityControlV1.cs` | 普通数量采用及正式发货、领用按已提交的待检采购根拦截。使用同一库存切点与原数据库分录。库存新效果拒绝 `STOCK_QUALITY_NOT_RELEASED`。 |
| `OutboundService.cs` | PostgreSQL 的旧出库分配从候选中排除库存切点内仍含待检采购根的库存行。未登记旧库存继续用原有 FEFO、Owner、质量和库位规则。 |
| `StockMovementService.Owner.cs`、`StockMovementService.MoveMetadata.cs` | 在旧预留、出库和移库写入前复核同一原始采购限制。原对象、动作、权限及原回执继续经现有门。 |
| `StockQcService.Owner.cs` | 已登记且待检的实收收到旧人工 PASS 时，先经原权限检查，再拒绝新质量效果。原非采购库存处理和质量限制保留。 |
| `InboundReceiptController.cs`、`OwnerPermissionRoutes.cs` | 追加采购版路由和对应 HTTP 动词＋模板条目。控制器旧 DTO、状态码及既有权限基线沿用。 |
| `InboundReceiptView.vue`、`inboundReceipt.ts` | 采购许可面板与旧收货、生产原键浏览分开。现行身份、原 GR、原许可及请求代次共同决定是否接受回执。 |
| `ConfirmReceiptAsync`、`ReceivePurchaseWithinOwnerAsync`、`WmsReceiveServiceAdapter` | 分属旧库存临时位、旧采购历史单与原 DTO。其结果不用于新的 PUR_GR 原许可和现代 IN 根，不把旧接口缺质检的处理当作新路径的免检依据。 |
| `PrepareProductionAsync`、旧生产回写与旧质检收货 | 保持 WP10-13 的生产、试制及各独立旧合同。真实制造来源采用由 WP10-15 执行。 |

本卡未新增数据库迁移。质量收件采用现有 Main Owner 不可变原件账，Stock、GR 与 IN 采用其现有表及权限。

切换采购 GR、经输入清空、切换身份、重新读取、确定结果和卸载各自对在途回执和原记录的处理，以及意图与回执逐字段的缺项处理见 [E1–E6 和回执必需字段](SELFCHECK.md#前端回执必需字段)。

## 15 条直接依赖边与剩余出口

| 下游 | 接续使用本卡的准确事实 |
| --- | --- |
| WP06-05 | 以原 GR 叶和已提交 IN／Stock 来源区分在途量、实收待检量及当前可用量，确保供给不双计。 |
| WP07-07 | 接 GR 原实收范围及不可变 Stock 关系，独立推进商业接受和 PO 后继。 |
| WP08-13 | 采购补料使用准确物理收货结果和剩余供给，随后完成重新领料。 |
| WP09-03 | 采用原到货叶、物理根及精确范围创建真实 IQC 任务、采样与测量。 |
| WP10-12 | 移动设备采用真实采购来源、现场和原许可，回写前保持原结果定位。 |
| WP10-32 | 越库采用真实来源份额与阶段接收回执，保独立后续发运身份。 |
| WP10-46 | 采用接收账、已提交 GR／IN／Stock 关系及专业决定，校验有效质量范围，接续待检到准确普通可用量。 |
| WP11-35 | 根据原 Stock 流水、原 GR 部件和物理发生时点接入原币、精确估价及库存价值。 |
| WP13-15 | 运营建议执行采用真正 Owner 回执和范围，恢复以原许可为准。 |
| WP14-04 | 联验真实专业到货、估价、PO 许可全生命周期、IQC、入库及供给。 |
| WP14-05 | 将缺料采购真实物理回执接回制造追加、验收和领料。 |
| WP14-06 | 联验真实采购原务、实际退回、非前缀纠正及财务结算。 |
| WP14-07 | 联验真实工程用途、现场／SPACE 关系及采购来源的准确许可。 |
| WP14-08 | 联验跨服务撤权、回包丢失、迟到、补链和停止路径的全目录。 |
| WP14-09 | 联验生产角色、存量原件兼容、真实前滚和切换批准。 |

WP07-05 的取消、延期和接收关闭屏障，以及 WP09-04 的专业判定和当前屏障是上述后继的各自前置。真实到货和专业授权签发实例的运行采用仍待相关业务验收。隔离夹具验证同库实收，正式路径遇到缺据会关闭新效果。

## 验证

执行证据目录为 `D:/CP6-test-artifacts/WP10-14/exec-20261208T100928Z`。隔离数据库只使用 55440–55451 中本卡选定的端口，HTTP 夹具只可使用 55452–55464。定向红态 `red/tests.trx` 为 0 通过、2 失败，SHA-256 `95e1286c5f1b8b15d290e89f9409d448e278f05c03cb42ae3cbad36d1c1fd723`。首轮接线复验 `green/tests.trx` 为 2 通过、0 失败，SHA-256 `d5d0f5a6f26204adee9a58be4c448b2258472bb416a607aa5501d9a10c29d616`。这两份是开发中定向证据。

外层事务探针首轮 `atomic/tests.trx` 为 1 通过、1 失败，SHA-256 `ff7c5bbd2c01d0d2f3c5a91387e85cc6be14d64352940e0a37525a23e63e3661`。最终授权回调重复调用入口时又追加回调，导致迭代失效。去掉重复注册后 `atomic-fixed/tests.trx` 为 2 通过、0 失败，SHA-256 `e8e9294ff5dee4f02cbcda0125f88134d274f0d31bb084b6143035f9cd0642f1`。原 IN 的最终来源及授权复核继续生效。各项红绿和验收场景见 [A–H 自查](SELFCHECK.md)。

开工时一条诊断枚举了 `CODEX_*` 变量名，未输出变量值。首次席位状态输出超过 20 KB 上限，后续使用落盘状态的字段摘要。前端第一次执行 `vitest list` 时 PowerShell 参数展开丢失文件选择器，已停止发现进程。修正后先核对文件清单，再执行定向测试。验证未运行全量测试。

### 第一轮候选

第一轮候选树为 `8ea5a7adfba38828c2da8094b47b622c73af4763`。后端在 .NET Release 与隔离 PostgreSQL 18 环境运行。脚本显式设置 `DOTNET_ROOT`、关闭构建服务器、限制为单测试工作进程，并在同一程序集先列出实际用例以核对端口限制。集中审查随后发现旧出库分配接受待检库存，另补定向复验。

| 组与 TRX | 总数 | 通过 | 失败 | 跳过 | SHA-256 |
| --- | ---: | ---: | ---: | ---: | --- |
| 本卡 PostgreSQL 与注册 `final-actual/tests.trx` | 2 | 2 | 0 | 0 | `13cdf3bd7fa914ef290b75312b69dac06c6a23f5bca8a3a4ab7c73bd64489989` |
| IN、生产与采购适配 `final-inbound/tests.trx` | 40 | 40 | 0 | 0 | `112617c2d35aa50807d16afd9107c025cfd08beda7dc134575a81d9652f11de0` |
| GR 提供者 `final-provider/tests.trx` | 7 | 7 | 0 | 0 | `ea33665b2e7c4a47022ac7ba216fa756f4c88181295bb91e74458fc77628e4e8` |
| 库存 `final-stock/tests.trx` | 302 | 294 | 8 | 0 | `7e73819947fa7325ea3133820991f22691148a3372822211f74eaead4d5ca657` |
| 权限反射与种子 `final-permissions/tests.trx` | 178 | 178 | 0 | 0 | `ab3103e97f6952442dd78cd5fe6ef7a5782192f00650137d50827b79994898d6` |
| Core 审查目录 `final-catalog/tests.trx` | 5 | 5 | 0 | 0 | `5a893d550e371bccc40c02e5b808f5b371ca2150696527923f3ff9dea5d5d3f3` |

前端 `final-frontend/` 核对预期三个 spec 文件后运行，19 项全部通过。`vue-tsc --build --force` 与 Vite 生产构建均退出 0。后端待检补闭环期间前端源码与锁文件保持相同，交付复用此次前端证据。

### 主线失败对照

库存组八个失败的用例名和错误正文，在 WP10-13 与 WP10-04 两份主线隔离证据中均逐项同指纹。第一轮机器对照见归档 `main-comparison.json`。WP10-13 主线总账 TRX 的 SHA-256 为 `4fb28ac1028bb7cbf073b74f4815044dd170353610e813c91a1ead447804c28e`，主线共享夹具 TRX 为 `0d18b577314055e35b8f9a503bdb328995905c90ce7723249e3e806c02d82fc8`。见 [WP10-13 对照记录](../WP10-13/DELIVERY.md#验证) 和 [WP10-04 对照记录](../WP10-04/DELIVERY.md#主线对照)。

| 用例 | 主线及第一轮候选指纹 |
| --- | --- |
| `ApplyAsync_StockTakeGain_Generates_AdjustGain` | 期望 100，实际 0 |
| `ApplyAsync_PurchaseInbound_Generates_InventoryReceived` | 期望 300，实际 0 |
| `ApproveGain_Generates_AdjustGain_DebitInventory_CreditNonOpIncome` | 期望 32，实际 0 |
| `ApproveLoss_Generates_AdjustLoss_DebitPendingLoss_CreditInventory` | 期望 25，实际 0 |
| `Scrap_ViaApplyAsync_Generates_InventoryScrapped_DebitNonOpExpense_CreditInventory` | 期望 100，实际 0 |
| `Approve_PropagatesUnitPrice_FromStockSnapshot_ToAdjTxn_AndVoucher` | 期望 21，实际 0 |
| `Stock_outbox_restore_candidate_cannot_redispatch_the_sources_original` | `PRIVACY_RESTORE_DATABASE_METADATA_MISMATCH` |
| `StockProfile_unregistered_native_trigger_and_withdrawn_stock_read_leave_no_new_effect` | `TenantStorageException` 的 `ConfigurationRejected` |

### 旧分配回归

`legacy-red/tests.trx` 为 1 通过、1 失败，SHA-256 `13eb4700fd99873c3f700652e0e7b99cf7c985b6c6311b92ff02713a412ffe5d`。旧分配选中待检采购库存，直到提交时才被原数据库门 `STOCK_REGISTERED_POSTING_REQUIRED` 拒绝，旧调用方收到 `OPERATIONS_OUTCOME_UNKNOWN`。本卡沿用原数据库门，在分配候选读取和旧库存写入前核对已提交的采购根。旧人工 PASS 也经过这条原件限制。

首次定向修正 `legacy-green/tests.trx` 已到人工 PASS 断言，因夹具把 `UnitPrice` 错登记到库存质检目录导致权限目录不匹配。该次 1 通过、1 失败，SHA-256 `dd78f63c0981e2b432ae2f79cf40e1b48171544e693d06eba82361498e4d91f8`。修正后库存质检使用原合同的空字段集合。

`legacy-fixed/tests.trx` 通过人工 PASS 和直接预留、出库拒绝断言，随后移库探针在同一实例重复挂接事务继承而失败。该次 1 通过、1 失败，SHA-256 `b630f8bb891f0b909fdc2870172d89c0aa947bbcfd26126bb57666684986964b`。移库改由既有 `MoveWithinOwnerAsync` 自行挂接来源事务。

修正夹具后的 `legacy-move/tests.trx` 共 2 项通过，SHA-256 `0a2bdcb51184c8c986e284e292964c8e9780f93d147b3267a1fd29126b9aa1e8`。出库分配跳过采购待检行，直接预留、出库、移库和人工 PASS 仍封闭。未登记的旧库存可正常分配。

### 最终验证

最终受测候选树为 `82b18120258dbe7879c1b18a596a33e8ab3e72e5`。采购实收、库存、出库与相关质量组按当前程序集重新列出并执行。前端和依赖锁文件与首轮候选一致，复用原件及对照记录 `frontend-reuse.json`。交付提交相对受测树仅追加本卡验证文档。

| 组与 TRX | 总数 | 通过 | 失败 | 跳过 | SHA-256 |
| --- | ---: | ---: | ---: | ---: | --- |
| 本卡 PostgreSQL 与注册 `ready-actual/tests.trx` | 2 | 2 | 0 | 0 | `453c9874a88059b6797e7036a178ed53ec1b6fb9515cd5cb83c1085510c59200` |
| IN、生产与采购适配 `ready-inbound/tests.trx` | 40 | 40 | 0 | 0 | `ceaf9fcf8f6a8d222dcc11899baa2cb4e18eab1aacbaec703c37374167ec6d40` |
| GR 提供者 `ready-provider/tests.trx` | 6 | 6 | 0 | 0 | `d295d1cfaba1859c547539c1e9378109bf46ff65960c415d186f5443c3e87473` |
| 权限反射与种子 `ready-permissions/tests.trx` | 178 | 178 | 0 | 0 | `2507bc0519a074c78a5b260fa88153c258e8432b14bb4196ceedf0f2ed873505` |
| 出库召回与再分配 `ready-outbound/tests.trx` | 1 | 1 | 0 | 0 | `12186c58eaf6ea481e9fa82f5e1999c4344623990cefbc658825de5864ea7c18` |
| 出库分配与库位 `ready-outbound-methods/tests.trx` | 28 | 28 | 0 | 0 | `7ddb422f25bf7f41576a23d4ade145ba87eff563851d03c3f92cda2580805bb2` |
| 质量 Owner `ready-quality-methods/tests.trx` | 16 | 16 | 0 | 0 | `5f9e1e5faf65d9c30bf48545db5bf3dd04d50a603181927d9ea127d04d3a290c` |
| Core 审查目录 `ready-catalog/tests.trx` | 5 | 5 | 0 | 0 | `371123e8db9a850a784707b0015be6c7eeba3b6da840ce0b699d2be43807ba6f` |
| 库存 `ready-stock/tests.trx` | 302 | 293 | 9 | 0 | `5c7e06a6d127f90d18722f1d80ea6adee1931151607f8f7b641dc813d0553a95` |
| 候选库恢复与清理独立复验 `ready-stock-dispatch-isolated/tests.trx` | 1 | 1 | 0 | 0 | `ac7091a827d945ebc11f44125cf52f13e3101e440854c15ac3b581bc759e7dd5` |

后端原始记录覆盖 578 个不同的用例，569 通过、9 失败、零跳过。库存组中的 8 项失败与主线表逐个同指纹，见 `main-comparison-ready.json`。额外的 `Stock_outbox_restore_dispatch_rechecks_the_actual_queue_at_transaction_authority` 在 `PrivacyRestoreCandidateFixture.DisposeAsync` 删除本地候选库时出现 Npgsql 读取超时，原始 TRX 保留该失败。单独复验完成业务断言和候选库清理，按每项的最后一次结果计为 570 通过、8 项主线既有失败、零跳过。各组计数与摘要集中在 `verification-index.json`。

### 验证边界

以下用例因席位并行及动态或范围外端口排除。`Stock_V1_adjustment_uses_current_authority`、`W620_lost_producer_and_FIN_commit`、`W636_lost_stock_and_finance_commit`，以及使用动态 HTTP 的 `IdentityDirectoryHttpPostgresTests`、`IdentityDirectoryConfiguredHttpPostgresTests`、`IdentityDirectoryConfiguredHttpMatrixTests`。本卡没有新增迁移，Core 目录使用既有生成结果核对。实收场景由明确标记的到货、Stock 专业依据和 QA 测试原件驱动，使用实际 PostgreSQL 和 Owner 代码执行。真实来货签发、真实 IQC、商业接受、专业质量库存采用、生产部署与真实库前滚按上表各责任卡接续。

## 工作区交接

隔离库 PostgreSQL 18.6 和本卡编译目录 `work/` 已清理。`cleanup.done` 记录本席位端口无监听，24 份 TRX 保留在原验证目录。`ready-candidate.json` 附 23 个改动文件以及两线资源核对，登记资源无交集。`acceptance-index.json` 记录 32 项原条目及 4 项修订逐个核对，列出 15 条直接下游依赖。

本地分支 `codex/wp10-14` 和 DEV-1 的 CP6-EXEC 登记保留给总控复核。交接核对时 DEV-2 登记 WP10-05，INTEGRATION-1 登记 WP10-05 总控复核。远端任务分支、PR、真实库前滚和部署均无本卡操作记录。

## R1 待检判断兼容旧租户写者

R1 从 `230a35f10f6ab10b2df0104931412fe41fec8de9` 接续，开工基线为 `origin/main@2ca4ef4956fffd54ad778e6b46ad85569151fc88`。本轮范围为恢复受限租户写者对无采购待检根库存的 V1／V2 移库和旧数量入口，同时保留已提交采购待检根的 422、原位数量和目标零写。原采购实收、同事务、回滚、质量收件、原许可恢复与披露权的验收依据仍见本报告原范围和 [AC 映射](AC.md)。

### 读取路径与授权

主线库存写者现有的 `T_Stock`、`T_StockTransaction` 和老移库绑定可证明当前库存行和流水。已提交采购出生根、采购意图逐行待检状态及根在库位的净数量在 `cp6_stock_posting_v1`。库存写者安装器的既有读权不能从这些库存行推导采购根，且 `QcStatus=Pending` 同时用于无采购根的旧库存。现有 `check_pool_write()` 在数据库写入触发器内保护登记过的数量，只能由触发器调用。选定的读入口在原事务的写入前执行，并以真实租户登录的 `session_user` 解析租户目录。

| 文件 | R1 接入及必要性 |
| --- | --- |
| [StockQuantityControlV1.cs](../../../../CP6.Core/Services/Wms/StockKernel/StockQuantityControlV1.cs) | 受限写者在原事务内获取同一已提交切点，并从已有租户策略及业务查询得到候选库存行。调用数据库判断后仍在原调用点返回 `422 STOCK_QUALITY_NOT_RELEASED`。普通 Owner 读取沿用原已提交分录查询。 |
| [StockMovementWriterStorageV1.cs](../../../../CP6.Core/Persistence/Tenancy/StockMovementWriterStorageV1.cs) | 用既有安装入口核对 `T_Stock` 的直接 SELECT 和原库存 schema 的直接 USAGE，并在授予原移库 schema USAGE 的同一事务授予布尔函数 EXECUTE。 |
| [20261208143500_StockPurchasePoolQualityV1.cs](../../../../CP6.Persistence.PostgreSql/Migrations/Core/20261208143500_StockPurchasePoolQualityV1.cs) | 新建库存 Owner 布尔读取函数。按原移库更新策略、原表直接 ACL 和两个原 schema 的直接 USAGE 派生已安装写者的 EXECUTE。函数固定 `search_path`，清理 PUBLIC 及默认具名直授，通过会话登录对应的可信租户锁定读取范围。参数为本事务捕获的切点和候选库存行 ID，结果只有一位。从切点排除本事务和晚提交事实，按 PUR_GR 出生行、同一根及库位净数量计算。 |
| [IdentityDirectoryCoreCatalogV1.json](../../../../CP6.Core/Persistence/Tenancy/IdentityDirectoryCoreCatalogV1.json) | Core PostgreSQL 生成器记录新增迁移与函数，作为准入审查目录。 |
| [租户移库用例](../../../../CP6.Tests/Erp/PurchaseActualReceiptTenantMovePostgreSqlTests.cs) 与 [前滚权限用例](../../../../CP6.Tests/Erp/StockPurchasePoolQualityMigrationPostgreSqlTests.cs) | 使用实际安装器、固定端口 HTTP 和 PostgreSQL 18 复验旧库存、真实已提交采购待检根、旧切点及会话租户。前滚夹具重放旧 ACL，核对表原件摘要和函数授权。 |

迁移影响为一个库存 Owner 函数及其 EXECUTE。库存分录仍有原 schema 和表 ACL，原表结构及触发器零变更。模拟到货和质量依据通过原 GR／IN 正式入口生成隔离库采购待检根。本卡未执行真实库前滚，也未部署。

### 定向红绿与目录生成

执行证据保存在 `D:/CP6-test-artifacts/WP10-14/rework-r1-20261208T143500Z`。返工前候选上，新增 V1 写者用例的旧库存移库返回 `503 AUTHORITY_FENCE_UNAVAILABLE`。既有 V2 用例未触发目标库位第二腿计数器。总控原探针记录具体 PostgreSQL 错误为 `42501`。

| TRX | 通过／总数 | SHA-256 |
| --- | ---: | --- |
| `red-purchase-move.trx` | 0／1 | `cd44236803c592fd3227e93c5e1f4f9542145af5023abfa06d2d3247bc3395d3` |
| `red-v2.trx` | 0／1 | `2d1b45aed09740028b5462160e62ce905ba609a0b3623e34698a5a519cf84638` |
| `green-purchase-move.trx` | 1／1 | `ccb29ff220921d455dabc75a11008a64fe16121458540c6810f63d6d4240ef32` |
| `catalog-generate.trx` | 1／1 | `6a61ac1f3294e957a93bc4e68da864be2d695a1cbdc2b81e771ac70a59327b49` |

新增用例首次启动因夹具缺少 `EnableV1Adjust` 被拒绝，原件保留为 `red.trx`。补齐前置后使用原产品代码取得上述 V1 红态。首次席位状态工具输出超过 20 KB，随后仅回读任务及席位字段摘要。

生成目录包含一条新迁移和一个新函数，生成文件 SHA-256 为 `f392d39bb265003801ffe84c5b548a721acd45f2c74cd69704dec809b6018f54`。原 Identity 依赖基线和生成结果字节一致，SHA-256 均为 `0155b8975907d4dd25a70e396a1e70e90552299aa16c2638a32480e504c338dd`。

### 最终定向验证

最终程序集使用 Release 和 PostgreSQL 18.6，构建禁用构建服务器，脚本显式设置 `DOTNET_ROOT`。各组先通过 `--list-tests` 核对方法与端口。共享组曾出现夹具冲突的七项库存用例单独使用各自的隔离库验证。前滚、目录及权限组使用 DEV-1 的空闲端口提前运行，后续队列核验程序集、预检清单与 TRX 摘要后复用同一结果。

| 组及 TRX | 通过／总数 | SHA-256 |
| --- | ---: | --- |
| 原采购实收 `purchase.trx` | 2／2 | `27d34827f3d44a467b8c6bc51a26b0b149598036260090798f07a5130e479847` |
| R1 租户 V1 与旧移库 `r1-purchase-move.trx` | 1／1 | `74250de2bb7c9696d548dbdd7f8ccbf5bd71697bf3dc2fb4e690e1b6f7acc97b` |
| 既有租户 V2 `v2-stock-creation-move.trx` | 1／1 | `109fa3f04daad1b64fad294b42cd25b165ab70ecc95b1a21152989d612bdbe51` |
| GR 提供者 `gr-provider.trx` | 6／6 | `1a9b0a2d6ff74e9b58916e0608c8d150933cf56a1439bba276918914e7729f06` |
| IN 协议 `inbound.trx` | 4／4 | `8218c550f65f2abdb34255e070100bc1f85242b469412e61395ff8e21b79838c` |
| 库存、出库与库存质检 `stock-outbound.trx` | 355／361 | `987d93b646ff9821ea09bad4d4146f29d2912a9da5c51b21701695d0ce588d23` |
| 独立库存夹具 `stock-isolated-*.trx` | 7／7 | 逐份见 `TRX-SHA256.csv` |
| 旧库存入库桥 `stock-inbound-bridges.trx` | 2／2 | `f86051b195159e97ba2a49b6f0c25e650909a9e32eab7e69dbabe09b068e5597` |
| 库存前滚与授权 `stock-migrations.trx` | 2／2 | `642dca8bba924e3c586a41b8e55b92d991a4c5a90d7ddb602938644d6d1f02d7` |
| Core 目录原组 `core-catalog.trx` | 4／5 | `45981e98c7bcd646e347d0c1adb1933ff8e57adf0897cbc69415a156e04337fc` |
| Core 目录比较复验 `core-catalog-guard.trx` | 1／1 | `bd5d02eff81c8181269e21952ac464957ab0a741f038e6b556a2e75ce019ec02` |
| 权限反射与种子 `permissions.trx` | 178／178 | `3895af967790281f00ab1f0ab7ca543a0b8c11793da1fac492b0b214b3eb2c64` |

Core 目录组首次运行时 PowerShell 保留了空的 `CP6_CORE_REVIEW_OUTPUT`，使目录比较项误入生成模式。显式清除该变量后，原产品程序集的目录比较项单独通过。Identity 安装组的真实 CLI 用例首次遇到两个集合复用同一 PostgreSQL 根目录，改用新隔离库单独通过，原组两项通过结果保留。Core 目录按五个唯一用例计为 5／5。Identity 非动态组按十五个唯一用例计为 15／15，首次与复验 TRX 摘要均在 `TRX-SHA256.csv`。

最终定向验证记录 586 次执行，对两项夹具／脚本故障采用各自的独立复验结果。584 个唯一用例中 578 通过，6 项库存总账断言的用例名和失败指纹与 `2ca4ef49` 主线逐个一致，零跳过、零新增失败。主线对照见 `final-main-comparison.json`，SHA-256 `d324291ae99c4934b746695db85e0b39a7c630d975b398d37f521bbbeba32e91`。28 份 TRX 的计数和摘要见 `TRX-SHA256.csv`，清单 SHA-256 `a769420994d909426b7e986335d94f212ff41de794360f00eea53c3b572a7c34`。受测源码及目录索引树为 `25a7e6c6fbb700e03b9deae0a1ee97321ab2b9df`。

端口 0 的既有 V1 调整综合用例和 Identity 动态 HTTP 宿主因席位并行排除。固定端口的新用例覆盖 V1 命令和旧移库，既有 V2 用例含调整、第二腿回滚及原结果。前端源码与依赖锁文件沿用总控已复核候选，复用前端 12／12 和类型检查退出 0 的证据，见总控 `coord-verify-20261208T130121Z/RECEIPT.md`。

### R1 工作区交接

实际监听均为 `127.0.0.1`，PostgreSQL 端口为 55440、55441、55444、55448，HTTP 为 55452、55453。监听原件见 `raw/listeners.csv`，编译产物及隔离 PostgreSQL 的清理见 `cleanup.done`，TRX 和失败对照原件保留在执行证据目录。

DEV-1 保留 `CP6:WP10-14` 登记和本地 `codex/wp10-14` 返工提交，交总控复核。远端主线核对为 `2ca4ef4956fffd54ad778e6b46ad85569151fc88`，远端任务分支核对为 `230a35f10f6ab10b2df0104931412fe41fec8de9`。其余席位按原登记运行。真实库前滚与项目采用由总控按任务依赖确认。

## 同一 PR 的复核与台账登记

- 产品候选为合并提交 `d6ade246c9425b8e31c60e95c9fef0ac532871b0`，树为 `807ad94d722eaf89f509f09eb00c21401e1c29e0`。 [PR #1401](https://github.com/GTX537/CP6/pull/1401)
- 首轮独立复核（Sol xhigh）裁定 **FAIL**。旧 V2 租户写者经过新增待检判断时遇 PostgreSQL 42501。独立探针为 CoordPurchaseProbes.cs。执行方曾枚举 CODEX_* 变量名，未打印值。 [首轮复核回执](<D:/CP6-test-artifacts/WP10-14/coord-verify-20261208T130121Z/RECEIPT.md>) · [首轮探针](<D:/CP6-test-artifacts/WP10-14/coord-verify-20261208T130121Z/CoordPurchaseProbes.cs>)
- R1 `10dfc005daabee5647898df9eb47f73cdf47afc2`。使用 SECURITY DEFINER 函数及安装器授权修复待检判断。新增 20261208143500_StockPurchasePoolQualityV1，其他 Owner 表结构保持原有定义。 [R1 执行原件](<D:/CP6-test-artifacts/WP10-14/rework-r1-20261208T143500Z>)
- R1 窄复核（Sol xhigh）裁定 **PASS_WITH_NITS**。609 项首跑 600 通过，1 项共享根冲突在候选和基线各自单跑通过，8 项与主线基线同指纹。权限反射与种子 178／178。目录恢复夹具清理超时，容量状态回显超过 20 KB。 [窄复核回执](<D:/CP6-test-artifacts/WP10-14/r1-verify-20261208T155833Z/RECEIPT.md>)
- 合并 `main@4596860f5ec1de47fdbec65da02965c4b1864552` 后用 PostgreSQL 18.6 重生成 Core 审查目录。相对新主线新增一条迁移和一个 `cp6_stock_move_v1.has_pending_purchase_pool` SECURITY DEFINER 函数记录，含原审查定义和授权投影。零触发器增量，无既有对象变更。增量与本卡原目录一致，独立依赖基线逐字节一致。目录生成器 1／1。定向 222／224 通过，2 失败，0 跳过。其中 2 项失败与 R1 主线对照同指纹，原始失败保留。迁移组另有 1 条夹具清理超时，业务断言结果与运行器退出码分列。 [目录核对](<D:/CP6-test-artifacts/WP10-14/merge-ledger-20261208T180056Z/results/catalog-equivalence.json>) · [定向测试原件索引](<D:/CP6-test-artifacts/WP10-14/merge-ledger-20261208T180056Z/results/test-summary.json>)

| 定向组 | 通过／总数 | 失败 | VSTest 退出码 | TRX SHA-256 |
| --- | ---: | ---: | ---: | --- |
| Core 生成器 | 1／1 | 0 | 0 | `0101a07df96c70767929d069d91b02f13a5d5a3ff73fe000bada84c533443500` |
| Core 目录守卫 | 5／5 | 0 | 0 | `1357d708773afee5bbc31eb908d8cf72df89e90ddb72dc14eb4365e8249396f6` |
| 采购实收 | 2／2 | 0 | 0 | `8cc0d0fdc505bc12f3efc6eb9288eafc0ea4e96fc77ff0cc4c988d825dce5c76` |
| 独立待检门探针 | 1／1 | 0 | 0 | `6ca691ebca42b7b055e99f8bb13aad36ea3a3f8cd4aab9c4a86e795e6ef67ec2` |
| 旧 V1 移库与采购待检 | 1／1 | 0 | 0 | `032509dd7fc307b772e62955d02f92fda57d87c42bb6e6d7e0501e7a5d0b8d1a` |
| 旧 V2 移库 | 1／1 | 0 | 0 | `1c2bdd36438ca6388af83d8dec03d15ec987f822724b865e8910d1368deb726c` |
| WP10-05 库存切点 | 10／10 | 0 | 0 | `b802405d9613bc639a1713a4d3333fb4c8550a67043fde3ab5da806e462eb5f4` |
| WP10-13 入库协议 | 4／4 | 0 | 0 | `e18392c3e6c6f0bb9b6a110d9fde37062d73f389b024a92b39048f48d56413ef` |
| 前滚迁移 | 17／19 | 2 | 1 | `9604066479f23ef13347d9f45e0ea3a06fb0db59a9afcf2f3813474bbf0c2032` |
| 采购待检前滚 | 1／1 | 0 | 0 | `8a4bae7d93ab9f20ee155932ab851683ca168aa5387812d804c953d36dbbc113` |
| 库存记账前滚 | 1／1 | 0 | 0 | `84a4c366d73661b85d6136045af461ec2fe41cf0927ab25ae07e2729de23d8fb` |
| 权限反射与种子 | 178／178 | 0 | 0 | `81a21e0a84ca6c9e4e948d65899bf58e074a5a5f674af9a6d1f936aa7fdc8f5a` |
| 独立授权探针 | 1／1 | 0 | 0 | `4a5bff8a835816ef8db3a6eff0cb60e3f00c4fc060a2cd0e54a5b764a7d2bef3` |

- `Wp0512_upgrade_preserves_old_baseline_and_business_login_delegates_distinct_targets_without_issuing_permits`，对照指纹 `2f59b8304f12f4bacc3ca434b4c17f54480fa45636d01c6a33bd75ede9bad41e`。R1 基线 TRX SHA-256 `31f2331e80519721a957fd70af24564c64c565ffdd28625c3c2a28aa94da482a`。
- `Business_partner_identity_forward_migration_observes_existing_rows_once_without_role_grants`，对照指纹 `95e2baa00f1bcd73b6c4a937c332f4ff9345b788a2477b53b84f9f5b59a693a4`。R1 基线 TRX SHA-256 `cc95852cb8807ce43bb0c69ddc3a3d0e83fa5a032fcf2d6b2a5c8459b34cc77a`。
- 迁移夹具清理超时。[xUnit.net 00:08:48.42] [Test Collection Cleanup Failure (TenantManagementPostgres)] System.Threading.Tasks.TaskCanceledException

### 有效时间与生效条件

按 launch 至 run.done 计算，复核时长不计入。首轮 10:05:06Z 至 12:53:40Z 为 10,114 秒，R1 14:34:21Z 至 15:57:18Z 为 4,977 秒，本次 18:00:29Z 至台账提交准备 19:04:43Z 为 3,854 秒（估计，以原件为准）。累计 18,945 秒，L 卡预算 28,800 秒，强制拆卡点 43,200 秒，已用缓冲 0 秒。

严格前置含传递依赖及拆分余卡，共 87 项，均为 DONE。 [严格前置](<D:/CP6-test-artifacts/WP10-14/merge-ledger-20261208T180056Z/raw/prerequisites.json>)

PUR-PO-01 的指定缺口移交 WP14-08，逐项保留 32 项来源场景和 4 项修订场景。剩余的跨 Owner 伪造、迟到、多实例复演、Unknown 与恢复由 WP14-08 联验。正式外部 START 与 IQC 任务创建由 WP14-04 接续。质量商业应用归 WP07-07，真实质检归 WP09-03，专业库存采用归 WP10-46。逐项去向见 docs/development/evidence/WP10-14/AC.md。委外发料和不同成本事实仍由 WP07-12 接续。 [原验收及去向](AC.md)

台账的 `remote_main_sha` 暂存待核包含的产品候选祖先。PR #1401 合入受保护的 `main`，且总控确认远端同时包含产品候选与台账提交后，卡级 DONE 生效。WMS-IN-01 继续按照原 AC 验收。动态端口、全量套件和真实业务数据库前滚未执行。
