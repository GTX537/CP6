# WP07-07 来料检验应用前置核查

**状态为 BLOCKED。** 本次只提交前置缺口与复现证据。GR 和 PO 的验收应用、页面及供给读取尚未交付，不能据此开放下游。

## 必须取得的原件

[任务定义](../../task-definitions.json#L13999)和[单卡计划](../../task-plans/WP07.md#wp07-07)要求按原收货叶采用完整专业决定与范围证明。根据[原验收 GR-AC082](../../assessments/20261011/catalogs/operations.json#L33997)、[GR-AC098](../../assessments/20261011/catalogs/operations.json#L34205)和[GR-AC108](../../assessments/20261011/catalogs/operations.json#L34335)，收货 100 件、验收 90 件后，作废原区间 [20,40)，新有效范围为 [0,20) 和 [40,100)。新商业应用需要来自 IQC 的完整决定，接受 [0,20) 和 [40,90)，拒绝 [90,100)。实收和验收清单分别记 80 和 70。直接裁掉旧决定的 20 件，即使算术相同，也没有新范围的专业授权。

[WP07-06 原验收表](../WP07-06/AC.md#L111)明确把这项消费留给 WP07-07。[IQC 规范](../../../design-handbook/modules/QA-IQC-01.md#L100)要求同叶新总体、逐槽复用或排除的独立批准、新检验周期和新完整决定。[WP09-04 交付记录](../WP09-04/DELIVERY.md#L204)已将其列为缺项。已核对 9 个直接前置，按依赖和拆分父卡展开共 93 张，台账均为 DONE。

## 当前生产入口为何无法提供新证明

以下定位对应 `959771915de0ea41763aaa3f66a5eb843fab78ff`，与主控预检基线 `a7e48451` 比较的 20 组相关路径没有变化。

1. [GR 更正](../../../../CP6.Core/Services/Pur/GoodsReceiptProviderV1.Scope.cs#L125)同事务调用[IQC 失效处理](../../../../CP6.Core/Services/Wms/IqcSourceBarrierV1.cs#L59)。它清除旧决定，记录待重评义务和影响。旧凭证可查。
2. [登记](../../../../CP6.Core/Services/Wms/IqcInspectionOwnerV1.cs#L62)和[处置](../../../../CP6.Core/Services/Wms/IqcInspectionOwnerV1.Disposition.cs#L81)均由[实收参加者](../../../../CP6.Core/Services/Wms/IqcPurchaseSourceV1.cs#L14)读取当前已收原叶。[采购许可复核](../../../../CP6.Core/Services/Pur/GoodsReceiptProviderV1.Inbound.cs#L345)发现任一 VOID 即拒绝原许可。[普通历史披露](../../../../CP6.Core/Services/Wms/IqcInspectionOwnerV1.cs#L176)仍可读取，不能替代新效果准入。
3. [采购总体](../../../../CP6.Core/Services/Pur/GoodsReceiptProviderV1.Quality.cs#L118)按原叶数量核对，[质量策略](../../../../CP6.Core/Services/Mes/QualityPolicyOwnerV1.PurchaseAdmission.cs#L89)按原叶的完整数量区间制定计划。[任务读取和写入](../../../../CP6.Core/Services/Wms/IqcInspectionStoreV1.cs#L20)第 22、45 行都固定第一周期。[已有任务复用](../../../../CP6.Core/Services/Wms/IqcInspectionOwnerV1.cs#L90)还要求映射、总体和范围标签与旧任务一致。复测与裁决仍作用于原任务，不能激活新周期。
4. [签发决定及双路信封](../../../../CP6.Core/Services/Wms/IqcInspectionOwnerV1.Decisions.cs#L43)要求有效任务和批准包。只读参加方法能够核对已经签发的决定，不能代签或写入新任务。不能借[库存最终检查](../../../../CP6.Core/Services/Wms/IqcInspectionOwnerV1.Final.cs#L22)代替商业复核，不能用库存应用充当专业证明。

## 隔离复现

本机证据目录为 `D:/CP6-test-artifacts/WP07-07/exec-20261223T061112Z/`。仅给测试项目临时编入 `Wp0707ScopeProbe.cs`，未改产品源码、原测试文件或工程。测试方法为 `Wp0707_scope2_requires_new_iqc_original_after_nonprefix_void`。

| 步骤 | 本次观察 | 探针行号 |
| --- | --- | --- |
| 建立原件 | 实收 100，100 个槽，首次完整决定 90/10。GR 原包与当前决定均可查。 | 20–97、102–118 |
| 以原强标签提交更正 | 作废 [20,40)，GR 范围版本 2、有效量 80、状态 SCOPE_CONFLICT。IQC 状态为 REOPEN，当前决定为空，历史 GR 原包逐字节相同。 | 119–134 |
| 核对新范围 | 70/10 完整覆盖两段，旧 90/10 被判 CROSSES_VOID。 | 135–142 |
| 请求专业后继 | 用同叶、新范围标签调用 RegisterAsync，再用原任务当前标签和观察快照调用 FreezeAsync 送入完整 70/10。两个服务调用均返回 404 NOT_FOUND_OR_NOT_VISIBLE。 | 143–151 |
| 独立回读 | 按租户、环境、收货和叶查得任务 1、GR 信封 1。最后一次签发仍是原决定，当前决定为空，没有新信封。 | 152–169 |

复现以 [IqcDecisionFixture.cs](../../../../CP6.Tests/Erp/IqcDecisionFixture.cs#L28) 的单叶夹具为基础，改为末 10 个成员不合格。沿[现有百件夹具](../../../../CP6.Tests/Erp/StockIqcApplicationPostgreSqlTests.cs#L23)采用隔离库和真实库存结果读取器。外部专业证据和测量使用明确标记的合成数据，更正证明沿[原作废夹具](../../../../CP6.Tests/Erp/IqcInvalidationPostgreSqlTests.cs#L37)提供，绑定租户、环境、原收货、物理操作、范围版和原坐标。样本、测量、复核事件由原夹具通过业务状态机和存储写入。实收、任务、提交观察、独立审批、决定、发件、作废、失效和回读使用现有服务和 PostgreSQL 事务。没有绕过服务写入新任务、决定或证明，也没有执行库存质量应用或声称外部真实签发。

- 分别经 `heavy-guard.ps1` 的 `WP0707-build` 和 `WP0707-pg-scope2` 执行。十项目离线锁定 Release 构建一次，`/m:2`，314 个警告、0 个错误。探针仅供本次诊断，保留的测试程序集包含该探针，不应当作普通候选程序集复用。
- PG18 使用 55952–55961，`run-cp6-tests.py --no-build --configuration Release --jobs 1 --timeout-seconds 900`，按上述唯一方法名过滤。发现、列出、运行及通过均为 1，失败、跳过、超时均为 0。**通过只表明阻塞可复现**。原件见 `step.ps1`、`probe.targets`、`build.log`、`assemblies.json`、`pg-scope2/summary.json`、`pg-scope2/results/p001.trx` 第 10–13、31 行。收尾核对 `pg-release.json`，所用端口无监听，本次实例无残留 PID 文件。

## 覆盖与恢复

- 本次仅证明 GR-AC082、097 的实收范围更正和旧决定失效片段，以及 GR-AC098、106 的分区形状对照。GR-AC098 的后继应用和两份清单、GR-AC108 的新范围消息先到和更正后续办、GR-AC110 的手工和自动并发处理均未打通。R10–R13、R16–R17 的后继链缺原件。未核销任何完整原 AC 或 R1 组合场景。
- GR-AC021、033、043、049–064、066、068–070、078–079、082–083、086–089、092–095、097–111 的本卡其他分项保持未验。两种应用顺序、85/15 全量替换、40/60 逐叶、精度阻断、撤权、读门同体、原键恢复、供给读取、四轴显示及未知可用量均待实现。独立导出下载的责任未确认。原提供者、实收及接收截止等未证分项沿 [WP07-06 原验收表](../WP07-06/AC.md)保留。
- 旧写者 `POST {grNo}/apply-qc` 见 [GoodsReceiptController.cs](../../../../CP6.WebApi/Controllers/Pur/GoodsReceiptController.cs#L69) 与 [GoodsReceiptService.cs](../../../../CP6.Core/Services/Pur/GoodsReceiptService.cs#L223)。本轮保留原逻辑，未验证新单隔离。未改页面、迁移或权限，未运行相应专项、旧组或全量。
- 恢复条件为专业侧在同一原叶上建立新总体与获批的逐槽重评，能以新周期签发绑定当前范围的完整决定、ScopeProof 和 GR 原包。由主控确认实现归属和采用版本后，以原卡剩余预算续接，先验 GR 先于 Stock 的路径，再验反向顺序。保持原依赖、旧范围失效和采购只读复核边界。

## 直接后继与原验收剩余出口

下表逐条对应 `docs/development/task-definitions.json` 中将 WP07-07 列为直接依赖的 11 张卡。只标责任边界，均未在本轮实施。IQC 重评签发缺口不能转交联验代为实现。

| 任务 | 定义起始行 | 后续责任 |
| --- | ---: | --- |
| WP06-05 | 12727 | 结合各来源按份额去重，形成供给快照和回流。 |
| WP07-08 | 14078 | 发票匹配、AP 释放与原结果。 |
| WP07-10 | 14231 | 退货来源、可退范围和执行授权，含 GR-AC084–085。 |
| WP07-13 | 14520 | 委外财务、义务与关闭。 |
| WP07-14 | 14596 | GR 匹配来源全集、财务输入及更正准入。 |
| WP07-15 | 14668 | 委外实际消耗、退回和成品收货来源。 |
| WP08-13 | 15965 | 追加料采购、供给回流及重新领料。 |
| WP14-04 | 31999 | 采购到货、检验、入库与供给实链联验。 |
| WP14-06 | 32379 | 财务原义务、更正和关账联验。 |
| WP14-08 | 32863 | 跨域撤权、未明、迟到及恢复联验。 |
| WP14-09 | 33275 | 旧写者切换与迁移回退演练。 |
