# WP10-28a 库位优化内部分类与 Proposal 草稿

基线为 Main `7a0aa37057d2a467075159fb6384085a7c79bef1`，DEV-3 按 2026-12-16 总控通知 1 收窄范围。原卡 [WP10-28](../../task-plans/WP10.md#wp10-28) 与 [WMS-SLOT-01](../../../design-handbook/modules/WMS-SLOT-01.md) 仍有未交付出口。台账由副总控拆卡更新。

## 入口核对

| 原范围 | 已核实的合同与边界 | 本次处理 |
| --- | --- | --- |
| 真实 OUT 发生、固定 cut 和独立 ABC | `StockKernel/StockSourceCutContractV1.cs:34-48` 给出 Movement、腿、池与覆盖。`StockKernel/StockSourceFactsV1.cs:16-18,178-180` 保留原操作、序号及腿。`OutboundFulfilmentContractV1.cs:15-28` 描述履约单行和来源快照。三者均未定义仓库全集中真实发生的拆腿计数、更正规则与频次水位。WP10-19 仍为 PLANNED。 | 仅消费内部固定窗口的已汇总频次样例。缺少来源、发生政策、更正政策或完整覆盖时保持 UNKNOWN。未读取或改造发运统计。 |
| 拟移份额、目标、容量与版本 | `LocationRuleContractV1.cs:11-16,29-48` 的容量和 IsPickable 属于规则内容，AdmissionGrant 为 false。IsBlocked 也不能确定 LocationKind。 | 仅冻结有依据的内部草稿，缺证不选，禁止按库位编码补全类别。 |
| 独立批准原件 | `Oa/ApprovalBusinessProfileV2.cs:44-45`、`Oa/ApprovalBusinessEvidenceV2.cs:30-61`、`Oa/ApprovalReceiptIngestionV2.cs:56` 均未接纳 Slotting。`Program.cs:1149,1312` 的证据服务和旧库位服务不提供 Proposal 注册。 | 不复用库位规则审批，不开放提交、批准、调拨和搬货。等待 WP12-12 后的独立注册窗口。 |

表中 WMS 文件相对 `CP6.Core/Services/Wms`，OA 文件相对 `CP6.Core/Services`，Program 位于 `CP6.WebApi`。可信输入样例仅在隔离测试中创建。没有正式来源适配器、生产数据发布、迁移、新路由、前端入口或原命令写入。内部预览的版本和摘要只表达本次内容，不承担持久化、并发争头、审批许可和物理结果证明。

## 旧入口与写者台账

| 准确范围 | 现有入口和写点 | 本次边界 |
| --- | --- | --- |
| PostgreSQL 库位旧写入口 | `SlottingController.cs` 的 POST analyze、{no}/approve、{no}/cancel，`SlottingService.Owner.cs:17-25` | 沿用当前动作门和原对象可见性，未采用的效果仍拒绝。内部预览不接这些路由。 |
| PostgreSQL 历史读取 | `SlottingService.Owner.cs:13-16,26-48`、`OperationsAccessV1.Slotting.cs`、`SlottingView.vue` | owner-v1 仅查历史，按现权披露。旧统计为 LEGACY_ROW_COUNT，旧批准的物理结果为 UNKNOWN，坏 JSON 原文保留。无旧记录改写。 |
| 非 PostgreSQL 旧分析 | `SlottingService.cs:55-141` | 仍按 Txn 计行、按命名给建议并写旧计划。未作为新算法的数据源。 |
| 非 PostgreSQL 旧批准与取消 | `SlottingService.cs:143-277,279-309` | 旧流程可创建 MobileTaskV2 或取消 Pending，仍写旧状态。新草稿不调用这些方法。 |
| 客户端和其他消费者 | `cp6.web/src/api/wms/logistics.ts:64-84` 仍保留旧客户端方法。历史页面只读。报表和 Space 分别在 `ReportCenterService.cs:94`、`SpaceAnalyticsService.cs:129` 调用共享分类器。 | 旧 API、页面与 `AbcClassifier.cs:47-53` 的末项规则均未改。 |
| 扫描范围 | Main 的 CP6.Core、CP6.WebApi 产品源码检索 ISlottingService、SlottingPlans、T_SlottingPlan、SLOTTING，前端检索 slottingApi 和路由。 | 未发现其他计划新增调用。IAM 部门映射读计划标识。未核生产直连脚本、仓外客户端或旧任务族全量写点。 |

## 原验收与 R1 映射

按 [operations.json](../../assessments/20261011/catalogs/operations.json) 的 `/targets/39/cases/0..17` 核对，前 15 条为原 AC，末 3 条为必需补充向量。PASS 仅覆盖 28a 内部模型和本次隔离样例。需要真实来源或后续命令才能完整验证的条目仍记 NOT_RUN。R1 依据 [验收目录](../../../design-handbook/remediation/08-acceptance-catalog.json) 和 [共享消费者映射](../../../design-handbook/remediation/07-shared-consumer-mappings.md)。shared-consumers 的 validation 只覆盖设计资产，不计入运行验证。

| 编号 | 状态 | 覆盖或剩余出口 |
| --- | --- | --- |
| SLOT-01 | NOT_RUN | 内部检查窗口和独立标识。分析命令、天数快捷输入、同键回收和持久 Plan 由正式接入完成。 |
| SLOT-02 | PASS | 用例 102，完整零和空集为 NO_SAMPLE，缺源与更正缺口为 UNKNOWN，无草稿。 |
| SLOT-03 | PASS | 用例 72、198，逐分量 ordinal 全序，同维 14 位汇总和 13+8 写入上限。 |
| SLOT-04 | NOT_RUN | 用例 172 验证内部 PIK 前缀、缺类别和 blocked 处理。正式 MASTER 目标仍待接入。 |
| SLOT-05 | NOT_RUN | 用例 198 验证草稿预览拒绝跨行同根重叠。持久保存和 prepare 尚未接入。 |
| SLOT-06 | NOT_RUN | 用例 247 验证预览拒绝版本或摘要失配。未提交旧批准，留审批窗口。 |
| SLOT-07 | NOT_RUN | 草稿遗漏不产生任务，NO_MOVE 批准和结案待正式接入。 |
| SLOT-08 | NOT_RUN | WP10-29 负责丢响应后按原 dispatch 查回。 |
| SLOT-09 | NOT_RUN | WP10-29 负责部分登记、容量失败与续办。 |
| SLOT-10 | NOT_RUN | WP10-29 负责缺 Stock 原回执时保留未知。 |
| SLOT-11 | NOT_RUN | WP10-29 负责 NEW 下旧四写点围栏和实际 MOVE、Claim 守恒。 |
| SLOT-12 | NOT_RUN | WP10-29 负责停止与派发竞争。 |
| SLOT-13 | NOT_RUN | WP10-29 负责全 Stage 和 OLD 父子任务族。 |
| SLOT-14 | NOT_RUN | 内部检验租户及源仓边界。正式跨仓、游标与当前披露仍待接入。 |
| SLOT-15 | NOT_RUN | 回归旧批准和坏 JSON 读取。未演练旧数据导入。 |
| X3-R01，202–243 行 | NOT_RUN | 未复演完整原合同向量。 |
| X3-R03，244–376 行 | NOT_RUN | 未复演完整原合同向量。 |
| X3-R09，377–410 行 | NOT_RUN | 未复演完整原合同向量。 |
| ROOT-X3-X4-ABC-01-POS | PASS | 用例 48，单品 100% 分别为 A、C。 |
| ROOT-X3-X4-ABC-01-NEG | PASS | 用例 48 同时断言版本与分歧值。SlottingAbcV1.cs:50–75 独立计算，未调用 AbcClassifier。 |
| OPS-IF-018-POS | NOT_RUN | WP10-29 和 Transfer 负责 SourceDemand、全 current 门及一次登记。 |
| OPS-IF-018-NEG | NOT_RUN | WP10-29 负责拒绝同名 NEW 枚举和预检票据冒充执行许可。 |

## 依赖与剩余出口

[任务定义](../../task-definitions.json) 中原卡全部 9 项直接前置在入口基线均为 DONE。WP02-13b 也已 DONE。状态不代表下游已取得全部来源。

| 前置 | 本次使用或保留范围 |
| --- | --- |
| S01-02 | 结构、缺失值与精确身份。未新增外部 JSON 接口。 |
| S01-05 | 未改 TypeScript。正式页面仍需精确值与恢复。 |
| S02-00 | PostgreSQL 原生隔离夹具与原租户上下文。 |
| WP02-10 | 当前 Owner、作用域与最终权限核对。原键和写入事务留给正式接入。 |
| WP02-13 | 未新增持久效果，后续写入需同事务审计。 |
| WP05-02 | 保留产品、技术独立身份。未接真实工程发布。 |
| WP10-01 | 正式库位身份和条件的来源边界。MASTER 正式 LocationKind 需另卡。 |
| WP10-05 | 复用库存精确值和范围类型。真实发生统计读口需另卡。 |
| WP10-47 | 固定基本单位和容量维度引用。实际目录匹配留来源接入。 |

原卡直接下游仍依赖完整 WP10-28。不能以本次局部结果解除下列门禁。

| 下游 | 待验证 |
| --- | --- |
| WP10-29 | 有效批准版本、Transfer 原键、停止与原结果。 |
| WP14-04 | 采购来料、检验入库与供给更新闭环。 |
| WP14-05 | 制造追加料、报工质量入库与领料闭环。 |
| WP14-06 | 财务原义务、退货纠正与关账闭环。 |
| WP14-07 | 工程许可、OA 决定与 SPACE 实际采用。 |
| WP14-08 | 跨域撤权、UNKNOWN、迟到与恢复。 |
| WP14-09 | PostgreSQL 旧写者兼容及迁移回退演练。 |

## 验证与证据

两次均由服务器 heavy-guard 默认排队，使用 Release 默认分析器和原生 PostgreSQL 18。首次构建测试项目 0 错误，候选构建测试项目 0 错误、316 条警告，新增文件未报编译警告。测试期间 HEAD 为开工基线，候选源码通过 SHA-256 核对，重任务日志和 TRX 保留在 cp6dev。

```bash
~/CP6-test-artifacts/COORD/tools/heavy-guard.sh WP10-28-red python3 eng/development/run-cp6-tests.py --pg-bin /usr/lib/postgresql/18/bin --ports 55860-55899 --jobs 1 --configuration Release --output /tmp/w1028/red --filter "FullyQualifiedName~Slot28a_"
~/CP6-test-artifacts/COORD/tools/heavy-guard.sh WP10-28-green python3 eng/development/run-cp6-tests.py --pg-bin /usr/lib/postgresql/18/bin --ports 55860-55899 --jobs 1 --configuration Release --output /tmp/w1028/green --filter "FullyQualifiedName~Slot28a_|FullyQualifiedName~Slotting_owner_|FullyQualifiedName~WmsLogisticsServiceTests|FullyQualifiedName~AbcClassifier_UsesInclusiveBoundaries_AndDeterministicOrder" --http-timeout-seconds 60
```

| 组 | 计数 | TRX 路径与 SHA-256 |
| --- | --- | --- |
| 红态 R | 10 执行，10 失败，0 跳过 | `/tmp/w1028/red/results/p001.trx` · `7a63f1abb67d2feee2bd7c844029409ff67345e0d9a72cbc06d13d52ffaf17ec` |
| 绿态 G1 | 13 通过，0 失败，0 跳过 | `/tmp/w1028/green/results/p001.trx` · `66b07840ea91ad8cdf9689f39dc03a0da8cc741e62a337d8c90328dfcf424a55` |
| 绿态 G2 | 25 通过，0 失败，0 跳过 | `/tmp/w1028/green/results/p002.trx` · `9073e8285de1b0c8a679f9302402a6191d27824d12150b0a608b075689759458` |

R 在新增内部方法存在前通过仅测试用的扩展方法调用主线 PostgreSQL AnalyzeAsync，10 项都在入口收到 SLOTTING_OWNER_ADOPTION_UNPROVEN。这验证了原正式入口无法提供预览，未声称旧算法逐条运行至新断言。该扩展方法已移除，红态用例、合同及适配源保留于 `/tmp/w1028/red-source/`。红绿用例文件 SHA-256 均为 `801a66fc6e042a1e0e7619b3fb0010f6ba67e93338a9bcab03cb1438647fafec`。逐名比对 TRX，10 项均为 R 失败、G2 通过。

G1 包含 12 项 WmsLogisticsServiceTests 和 1 项共享 ABC 原边界回归。G2 包含 10 项新 PostgreSQL 用例和 15 项 Slotting_owner 历史回归，含原迁移登记两次复演、HTTP 拒绝旧写及当前披露。两组共 38 项通过，0 跳过。未新增数据库迁移、权限反射或前端变更，未跑其他迁移组、permissions-v3、前端和全仓回归。未运行 Actions。

| SlottingPlanningPostgreSqlTests.cs 行号与场景 | 证据 |
| --- | --- |
| 48，SLOT 单品 A 与共享末项 C、80/95 边界、零行和超 Int64 总次数 | R → G2，PASS |
| 72，产品、技术、货主、单位的 owner/id/version 及行键全序，同维精确 14 位汇总 | R → G2，PASS |
| 102，完整零、缺源、错窗、遗留行数、重复行、非法精度 | R → G2，PASS |
| 131，冻结目标、原份额、依据、遗漏、版本和摘要，五类零业务写入 | R → G2，PASS |
| 172，PIK 名称不能补足类别，blocked 和容量缺证不能生成选中草稿 | R → G2，PASS |
| 198，同根区间相邻、重叠、大写 UUID、超原范围、写入精度上限 | R → G2，PASS |
| 229，共享容量第二行不足、混技术维度、漏行及重复选择 | R → G2，PASS |
| 247，错计划、错分析、错 cut、内容或前版被改均被拒绝 | R → G2，PASS |
| 271，当前读权、租户、源仓、部分范围与撤权后再预览 | R → G2，PASS |
| 299，只读事务提交前注入 40001，整笔重入一次。提交后丢回包不自动重放 | R → G2，PASS |

只读预览没有持久命令键。以上故障注入不能证明将来的业务写入按原键恢复或正式批准不搬货。按通知保留这些未验出口。

## WP10-28x 续接预检（2026-12-23）

**BLOCKED。** DEV-4 在 Main `959771915de0ea41763aaa3f66a5eb843fab78ff` 核对了已合入的 #1455。正式建议需要来源和目标各自的库位类型原件。当前主线未找到可按库位和版本复核该类型的 MASTER 读取合同。本轮仅追加预检证据，未修改产品、依赖或旧数据。上文的测试结果仅属于 WP10-28a。

### 最小反例

[任务定义](../../task-definitions.json#L20043-L20051)要求提供者先交付正式 `LocationKind`，由 SLOT 固定准确版本。[模块设计](../../../design-handbook/modules/WMS-SLOT-01.md#L42)限定位置名称只能辅助搜索。即使目标标为 `PIK-A-1`、条件和容量齐全，缺少 `KindRef` 时，[草稿校验](../../../../CP6.Core/Services/Wms/SlottingProposalV1.cs#L38-L44)仍返回 `UNKNOWN`，没有可保存的草稿。[现有反例](../../../../CP6.Tests/Erp/SlottingPlanningPostgreSqlTests.cs#L172-L191)覆盖这个分支。[正例的两个类别](../../../../CP6.Tests/Erp/SlottingPlanningPostgreSqlTests.cs#L37-L38)由夹具直接提供。

| 已核对的内部来源 | 提供的依据及限制 |
| --- | --- |
| [原生库位](../../../../CP6.Entity/DomainModels/Wms/Location.cs#L14-L70)和[库位草稿](../../../../CP6.Core/Services/Wms/LocationDraftContractV1.cs#L14-L30) | 层级、区域、可拣、封锁、隔离以及手工或空间初始化来源，均不能确定正式库位类别。 |
| [WP10-01 类型化初始化](../../../../CP6.Core/Services/Wms/LocationDraftOwnerV1.Typed.cs#L21-L33)和[库位规则](../../../../CP6.Core/Services/Wms/LocationRuleContractV1.cs#L11-L16) | `READY_TYPED` 保存规则、容量和占用证明。`IsPickable` 表示操作条件。两者均未签发类别版本。 |
| [WP10-47 经营目录](../../../../CP6.Core/Services/Wms/OperationalCatalogueEvidenceAdapter.cs#L24-L32)和[WP10-57 隔离目录](../WP10-57/DELIVERY.md#L7) | 前者提供单位与容量指标，后者不提供拣选资格。 |

在上述基线用 `git grep -inE 'location_?kind|location_?type\b|location_?purpose\b|location_?category\b|location_?class\b|location_?role\b|location_?usage\b|bin_?kind\b' 959771915 -- CP6.Core/Services CP6.Entity CP6.Persistence.PostgreSql/Migrations/Core CP6.WebApi/Controllers` 只命中 `IReplenishService.cs:13` 的旧注释。同范围查 `\bKindRef\b` 只命中预览合同、校验和规范化三处。不能在 SLOT 内按名称、操作标志或模拟数据替主数据所有者签发类别。

### 恢复与剩余验收

1. 先定位或由 MASTER 交付租户、仓库、库位、类别版本、摘要及当前性可核的原件，再用一条有正量份额的正式建议验证。缺类别与确实无需移动须分别处理。
2. 核准同一切点下[已提交移动腿](../../../../CP6.Core/Services/Wms/StockKernel/StockSourceCutContractV1.cs#L35-L49)与[原清单发生](../../../../CP6.Core/Services/Wms/RmaInboundContractV1.cs#L9-L17)及更正的关联。`SHIP` 与 `TRANSIT_DISPATCH` 都允许[从库位到在途](../../../../CP6.Core/Services/Wms/StockKernel/StockPostingManifestV1.cs#L165-L169)。仅看移动方向无法区分两者，按整次过账计数也无法区分一个清单的多项发生。
3. 申请人与批准人须为不同人员。批准原件须保存准确建议、摘要和期限，批准不写库存或任务。[OA 接收入口](../../../../CP6.Core/Services/Oa/ApprovalBusinessEvidenceV2.cs#L34-L54)未登记 SLOT，不能套用库位规则审批。未新增依赖或更改审批路由。

本轮 SLOT-01 至 07、14 和 15 的适用部分、三个补充向量及 R1 均未实测。上文原验收与依赖表继续有效。SLOT-08 至 13 和转单时的复核归 WP10-29，WP14-04 至 WP14-09 的跨域验收仍开放。没有新接口、页面、迁移或模拟适配器，未运行构建、数据库测试和浏览器回放。未提交业务成果，也未解除下游开工条件。
