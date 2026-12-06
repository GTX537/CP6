# WP11-08 财务日历、期间和共同写入门交付报告

Main 线 DEV-2，执行人 CP6-EXEC，分支 `codex/wp11-08`。固定基线 `99bafc850b584f324ac82edeb6a5ea18cf5f0079`，基线树 `5f0d6e89aaa9ee722e3524cf80ff2edc7e952ffa`。R4 实际派发 2026-12-06 05:20:57 UTC，停模线 08:20:57 UTC。席位沿用前轮租约并执行 `resume`。前置 WP02-10、WP02-13、WP11-01 采用证据沿用总控已核结果。执行原件位于 `D:/CP6-test-artifacts/WP11-08/exec-20261206T052057Z`。

[任务定义](../../task-definitions.json#L22031) · [FIN-CLOSE-01](../../../design-handbook/modules/FIN-CLOSE-01.md) · [财务更正合同](../../../design-handbook/remediation/04-finance-correction-contracts.md) · [原 AC](../../assessments/20261011/catalogs/commercial-finance.json#L52543)

## R4 授权选择与入口

| 入口 | 主线现状 | 本卡选择 | 依据与用例 |
| --- | --- | --- | --- |
| GET `/api/fin/period` | 登录可读。菜单 604 有导航许可及四动作 | 启用菜单下的原角色菜单授权或任一有效角色动作，租户全量。无可读范围返回同形空列表 | `FiscalPeriodReadGateV1.OpenAsync` 复用当前权限，过滤同租户。WP11-39 受控列表与 R4。 `WP1108_period_reads_use_current_grants_and_hide_unreadable_periods` |
| GET `/api/fin/period/{id:guid}` | 无详情入口 | 复用列表普通读权，准确期间不可见与不存在同体 404 | 同一读门。上列 HTTP 用例比较详情、预检原始响应字节 |
| GET `/api/fin/period/{id}/pre-close-check` | 登录可读。W597-01 的执行人已有 `fin-period:close` | 仅现有 `fin-period:close`，同租户全量，其他权限均按缺失 404 | R3、WMS 动作前置读取先例。上列用例比较跨租户、停用、撤权与窄历史 Scope 404。PGT-017 原动作夹具维持 200 |
| GET `/api/fin/period/{id:guid}/operations/{operationId:guid}` | 无原结果查询 | 普通期间读权与原日志 actor 同时校验，缺失及不可见同体 404 | Main 原日志的 Owner、租户、actor、原键和对象身份。`WP1108_original_http_uses_the_ordinary_read_gate_and_hides_missing_keys` |
| POST `close`／`reopen` | IAM 当前动作权限，原响应 200 或业务拒绝 | 原入口保持动作、事务与无键响应。显式携带 `Idempotency-Key` 时，用同一动作和准确对象复核后加入原日志 | R1 和 WP02-10，`FiscalPeriodOperationV1.ApplyAsync`。未知提交由同原键恢复，原记录可在撤销动作但保留普通读权后查询 |
| POST `year-close`／`reopen-year` | 原四动作中的两个年度写入口 | 沿用原 IAM、授权、年度写集及原响应，采用已存在的财务重试入口 | R2，兼容用途仅限年度内部路径。正式锁期专用采用仍为 UNPROVEN |

`Program.cs` 将会计期间显式登记为租户全量资源，只支持 ScopeType 5。历史窄范围记录按不可见处理。角色授权、菜单动作种子与期间 Scope 夹具授权集保持主线定义。权限反射按 GET 与完整模板附加在 `OwnerPermissionRoutes.cs` 末尾，保留旧目录各项。

## 原范围、正反验收及原 AC

| 原卡条目 | 实现及验证边界 |
| --- | --- |
| 真实 Calendar／Period 历史身份、预建、连续期间及 opening 依据 | C01、C03、C11、C26、C27。已存在期间使用原持久 UUID 和准确业务日区间。中间缺期拒绝，首次须有独立 Owner 原日志的准确批准日历和期初引用。旧年度路由核期次全集、连续日期和状态。真实权威原件、存量核定与采用演练见剩余出口 |
| Open／Closing／Closed／YearClosed 独立状态，source／GL／worker／seed 共享最终门 | C08、C12、C14、C15、C25、C28。PostgreSQL 普通业务持期间共享行锁，关闭和重开持排他行锁，均延续到外层 COMMIT。旧年路由保持年度凭证语义，正式锁期用途和完整来源覆盖留待下游采用 |
| 普通写、Close 准入效果、专用调整用途与页面真实状态 | C07、C08、C10、C12、C19、C23–C25、C27。月结短事务只使用同一连接及事务内登记的单次原件，固定目的、日期、期间、凭证身份和来源。正式锁期调整返回 `LOCKED_PERIOD_EXTENSION_UNPROVEN`。Vue 展示四态，按原键匹配读取原结果。完整独立 Plan、审批和跨事务持久 Fence 归 WP11-56 |
| 正向，不存在的下期零建期。已 Closed 保持锁定 | C14、C26。只有实际需要次期汇兑镜像时，缺次期返回 `NEXT_PERIOD_UNPROVEN`，已月结返回原 `E-FIN-112`。缺镜像的历史结果明确阻断，禁止重造。无次期动作的本地月结也不插入下一期间 |
| 正向，Closing 仅让原准确效果执行，期间义务仍可解释 | C07、C08、C19、C22、C25。旧月结同一事务内登记折旧、FX 原件及次期镜像。普通或仿造用途拒绝。完整跨 Owner 义务 Manifest、精确独立复核和多阶段恢复未验收 |
| 反向，缺前期不作 NA，跨期不默认当天 | C03、C26、C28。用 `CALENDAR_GAP` 明示，并核定首期开账原件。普通过账使用凭证原日期，FX 用批准期间边界。外注成本和历史成本结转保留既有日期来源，C28 两处标 UNPROVEN |
| 反向，旧 EnsureOpen 及维护入口不得绕门 | C14、C25、C28。两重载只取已存在且开启记录。源码核对产品期间 INSERT 的既有唯一入口已收敛，未发现独立直接改期路由。关账、反结及年度控制共用排他门。PostingRuleSeed 只维护规则定义，真实生成凭证受普通门约束 |

原 AC 中 C02、C04–C07 的完整清单及批准生命周期，C09 的跨事务部分履行、C16–C18 的专业重开，C19–C25 的完整履行三轴及水位，C27 的完整历史报告，均须沿后续专业合同继续验收。C10 仅证明本卡采用 Main 原日志的单事务月结命令。历史旧月结无原键的单次调用仍走兼容入口。

## 共同门调用方

| 入口和源码锚点 | 接法与既有边界 |
| --- | --- |
| `FiscalPeriodService.EnsureOpenAsync`、`PeriodCloseService.CloseCoreAsync/ReopenCoreAsync/HoldFiscalYearAsync` | 旧预建旁路关闭。以已有持久期间原件进入按日期与主键排序的排他门。旧期间主键、操作者字段和状态数值保留 |
| `JournalEntryService.CreateDraftAsync/SubmitForReviewAsync/PostAsync/AutoPostCoreAsync/ReverseCoreAsync/RejectAsync` | 按原凭证日期或原期间主键持共享门。现有 Maker/Checker、借贷恒等、银行和预算规则仍在原入口。独立调用由入口拥有事务，已有事务仅参加 |
| `FxRevaluationService.RevalueCoreAsync/BuildPairAsync`、`PeriodCloseService.PostFxPairAsync` | 按当期末日和连续次期首日准入。原、镜两凭证按原写集同提交。已提交的旧原件核对配对。缺期、锁期保护见 C26 |
| `BankStatementService.CreateCoreAsync/ConfirmImportCoreAsync/AddLineCoreAsync/UpdateLineCoreAsync/DeleteLineCoreAsync` | 锁真实对账期间，保留银行状态、去重、整批导入及各自拒绝码 |
| `BankReconService.PostBankOnlyVoucherAsync/ManualMatchCoreAsync/UnmatchCoreAsync/LockCoreAsync/UnlockCoreAsync`、`BankReconService.AutoMatchPostgreSql.cs` | 对账状态写使用真实会话期间。单边项凭证按流水原日期进入 GL 门。自动配组及逐行凭证仍各自拥有原事务 |
| `AssetDepreciationService.RunCoreAsync/PostCoreAsync/AccrueCoreAsync/AccrueDisposalFinalCoreAsync`、`AssetDisposalService`、`AssetDepreciationWorker.ProcessOnceAsync` | 检查实际所属期间，启用折旧独立状态与主线工作量规则。Worker 沿取到的期末期间调用既有服务，月结只有期末本次实际折旧原件能使用准入用途 |
| `AutoVoucherEngine.GenerateCoreAsync`、`StockFinBridge.StockMoveOwner.cs`、`FinBridgeHook.ShipmentOwner.cs`、`FinBridgeHook.MesCompletionOwner.cs`、`IntegrationEventRetryWorker` | 自动、库存、出货、MES 与重试沿原 Owner 业务日期到 GL 或 AR／成本服务。既有消息原键、重试和错误分类保持调用方边界 |
| `JournalApprovalCallback.OnApprovedAsync/OnRejectedAsync` | OA 实际过账沿 `JournalEntryService.PostAsync`，保留用户身份和原复核约束 |
| `ArInvoiceService`、`ApInvoiceService`、`ReceiptService`、`PaymentService`、`ArSettlementService`、`ApSettlementService` | 草稿、凭证、资金分配和收付款按各 Owner 实际单据日期进入公共门。共同事务中的多腿与来源更新使用同一事务 |
| `FinCostServiceAdapter.PostSubcontractCostAsync`、`CostSettleService.SettleCoreAsync` | 具名旧日期用途，仍须准确落在同租户开启期间。旧源日期语义不切换，见兼容用途 |
| 维护与种子 | 原产品只有 `FiscalPeriodService.EnsureOpenAsync` 隐式建期。清理后产品源码无直接的 `FiscalPeriods.Add`。已批准模拟准备仅在 `SimulatedFiscalCalendar` 夹具。业务种子经普通 GL 门 |

| 写入路径 | 候选源码锚点 |
| --- | --- |
| 查询已有期间、月结／反结／财年控制 | `FiscalPeriodService.cs:42`、`:54`，`PeriodCloseService.cs:86`、`:139`、`:199`、`:468` |
| GL 草稿、提交、过账、自动、驳回、冲销 | `JournalEntryService.cs:48`、`:78`、`:98`、`:143`、`:194`、`:212`、`:273` |
| FX 与银行 | `FxRevaluationService.cs:39`，`BankStatementService.cs:86`、`:213`，`BankReconService.cs:234`、`:302`、`:385`、`:425`、`:513`、`:565`、`:584`，`BankReconService.AutoMatchPostgreSql.cs:34`、`:55` |
| 资产折旧、处置与定时触发 | `AssetDepreciationService.cs:95`、`:178`、`:239`、`:283`、`:305`、`:346`，`AssetDisposalService.cs:52`、`:143`、`:180`，`AssetDepreciationWorker.cs:72` |
| 自动凭证、库存、出货、MES 与 OA | `AutoVoucherEngine.cs:102`，`StockFinBridge.StockMoveOwner.cs:153`，`FinBridgeHook.ShipmentOwner.cs:135`，`FinBridgeHook.MesCompletionOwner.cs:40`，`IntegrationEventRetryWorker.cs:86`，`JournalApprovalCallback.cs:42` |
| 应收、应付、核销及收付款 | `ArInvoiceService.cs:90`、`:144`、`:190`、`:419`，`ApInvoiceService.cs:102`、`:173`，`ArSettlementService.cs:131`，`ApSettlementService.cs:131`，`ReceiptService.cs:71`、`:115`，`PaymentService.cs:71`、`:115` |
| 采购外注成本、MES 旧成本结转 | `FinCostServiceAdapter.cs:43`，`CostSettleService.cs:74` |

## 兼容用途

| 用途 | 唯一实际来源 | 反例／状态 | 后继 |
| --- | --- | --- | --- |
| `LegacyYearClose` | `PeriodCloseService.YearCloseCoreAsync` 及原 v2 补投 | `WP1108_year_end_holds_the_period_lock_until_outer_commit(false)` 验证普通同 Source 凭证等待后被拒。具名准入直接验证 Closed、准确原年度凭证及外层事务。C12、C25 正式采用 UNPROVEN | WP11-57 |
| `LegacyYearReopen` | `PeriodCloseService.ReopenYearCoreAsync` 镜像分录 | 同用例参数 true。普通凭证等到反年结提交后仍被月结锁拒。C12、C25 正式采用 UNPROVEN | WP11-58 |
| `LegacySubcontractCostDate` | `FinCostServiceAdapter` → `AutoVoucherEngine.GenerateSubcontractCostAsync` | 仅外注成本原事件可选用途，关闭期间照常拒绝。日期来自执行时刻，C28 UNPROVEN | 采购外注原 Owner 日期待总控登记 |
| `LegacyCostSettlementDate` | `CostSettleService.SettleCoreAsync` | 保留旧处理日落期和实际新门。不放行关闭状态。C28 UNPROVEN | WP11-35 的库存价值衔接和 WP11-56 的义务清单外，实际成本会计日期采用待总控登记 |
| `LegacyCostSettlementWithoutVoucher` | `CostSettleService.SettleCoreAsync` 按持久成本金额确认无过账腿后的原状态更新 | 准入仅接受空会计日期和空期间。`PGT017_cost_settle_zero_value_preserves_original_no_voucher_behavior` 保留原成本单状态变化、凭证／期间／序列零写断言。专业来源应用 C25 UNPROVEN | WP11-35、WP11-56 |
| `LegacyShipmentConfirmationDate` | `OutboundService.BuildFinInvoiceRequestAsync` → `ArInvoiceService.CreateFromShipmentAsync` → `PostOriginalInvoiceAsync` | 确认生成的发票日期冻结于原意图，重试按原值持门。独立旧桥在成本腿业务失败时保留已过账的原收入与关联，签名 Owner 整体提交或回滚。两条路径分别复测。正式发货事实日期绑定 C28 UNPROVEN | WP11-35 的库存价值衔接及 WP14-08 跨域采用。真实会计日期由总控登记 |
| `LegacyCreditMemoRevenue` | `ArInvoiceService.CreateCreditMemoAsync` → `PostOriginalInvoiceAsync` 的旧独立调用 | 同一准确 Open 期间持门。成本腿业务失败时保留原收入凭证，发票关联留给正式恢复。新普通过账和签名 Owner 保留各自原写事务。`PGT017_ar_credit_memo_recovers_prior_draft_and_replays_original_identity` 验证原草稿与两个原腿的准确恢复。多阶段专业采用 C25 UNPROVEN | WP14-08；旧红字来源正式采用责任待总控登记 |
| `LockedPeriodAdjustment` | 当前登记边界，尚无正式授予调用路径 | `LOCKED_PERIOD_EXTENSION_UNPROVEN` | WP11-57 后接 WP11-58 |

## R1 旧断言与模拟夹具

| 主线断言或等待点 | 本卡变化 | 依据 |
| --- | --- | --- |
| `Pgt017FiscalPeriodPostgreSqlTests.cs:79–81` 等待自动 INSERT | 自有夹具预建已批准的次期，等待本期状态 UPDATE。暂停优先和业务优先、旧 HTTP 200、次期 Open 原身份、FX 及回滚断言保留 | C26、R1 |
| `PeriodCloseServiceTests.cs:80,95` 缺期自动创建 | 正向在已准备次期上验证原 ID 和 Open。无次期动作仍零新行。有镜像动作的缺期覆盖独立服务和真实 HTTP | C26、R1 |
| `FiscalPeriodServiceTests.cs:35,63` 兼容建期及跨年 | 原边界、财年和跨年断言用已预建记录。两种重载缺失均零写，Closed 拒绝 E-FIN-112 | C26、R1 |
| AP `invoice-post`（基线 `Pgt017ApPostgreSqlTests.cs:512`）：`("periods", 1)` | `("periods", 0)`，断言期间行数不变 | C26；原卡正向验收“不存在的下期不自动创建或 open”；R5 裁定 |
| AP `payment-pay`（基线 `Pgt017ApPostgreSqlTests.cs:513`）：`("periods", 1)` | `("periods", 0)`，断言期间行数不变 | C26；原卡正向验收“不存在的下期不自动创建或 open”；R5 裁定 |
| AR `invoice-post`（基线 `Pgt017ArPostgreSqlTests.cs:641`）：`("periods", 1)` | `("periods", 0)`，断言期间行数不变 | C26；原卡正向验收“不存在的下期不自动创建或 open”；R5 裁定 |
| AR `invoice-credit`（基线 `Pgt017ArPostgreSqlTests.cs:642`）：`("periods", 1)` | `("periods", 0)`，断言期间行数不变 | C26；原卡正向验收“不存在的下期不自动创建或 open”；R5 裁定 |
| AR `receipt-receive`（基线 `Pgt017ArPostgreSqlTests.cs:644`）：`("periods", 1)` | `("periods", 0)`，断言期间行数不变 | C26；原卡正向验收“不存在的下期不自动创建或 open”；R5 裁定 |

夹具使用 `CP6.Tests/Fin/SimulatedFiscalCalendar.cs` 隔离模拟日期和既有原件。已锁期过账测试预置历史待审核凭证，原 Maker/Checker 和锁期错误断言保留。执行目录的 `fixture-preparation.json` 逐个记录测试名、夹具文件、行号和准备理由，含共享 MES、出货夹具。`removed-existing-assertions.json` 记录删除式断言锚点。

R5 裁定上表五个差分值直接表达缺期自动建期旧合同，纳入 R1 可更新的旧断言。两个比较函数均遍历包括 `periods` 在内的完整表清单并断言前后行数；此处保留显式差分 0，其余向量项不变。

## 原 AC 剩余出口与依赖边

| 依赖边 | 采用或原证据出口 |
| --- | --- |
| `WP11-08 → WP11-11` | 银行义务全集与跨期调节保持准确 Owner 结果，C16、C25 |
| `WP11-08 → WP11-12` | 预算采用真实财年、期间键和有效区间，C01、C03 |
| `WP11-08 → WP11-14` | GL 专业调整、期间不可变快照、正式原报表，C12、C14、C27 |
| `WP11-08 → WP11-35` | 库存价值 Owner 原源日期、完整应计和应用水位，C02、C19、C25、C28 |
| `WP11-08 → WP11-52` | 资产工作量、折旧义务 Manifest 和真实应用状态，C04、C19–C25 |
| `WP11-08 → WP11-56` | 专业 CheckRun、ClosePlan、独立复核、多事务部分履行／UNKNOWN Fence、原 Completion 与真实覆盖，C04–C10、C19–C27 |
| `WP11-08 → WP11-56 → WP11-57` | RP-CLOSE-03 正式锁期用途、锁期结转和年度 Plan，C11–C13、C25 |
| `WP11-08 → WP11-56 → WP11-57 → WP11-58` | 反年结镜像、独立重开影响批准、新代次及旧结果，C15–C18、C23、C27 |
| `WP11-08 → WP14-06` | 跨 Owner 原义务、GL 与源已应用的真实全链区分，C02、C19–C22、C25 |
| `WP11-08 → WP14-08` | 跨域撤权、源水位变化、晚到响应和原键恢复，C10、C23–C25、C28 |
| `WP11-08 → WP14-09` | 真实历史日历、期初、下期预建、回退及采用演练，C01、C03、C11、C26、C27 |

## A–G 自查

| 项 | 证据或不适用理由 |
| --- | --- |
| A1 | `PeriodController.cs:61`。`WP1108_period_reads_use_current_grants_and_hide_unreadable_periods`，实测跨租户、停用、撤权及范围与缺失字节同体 |
| A2 | `FiscalPeriodOperationV1.cs:20` 先过对象普通读门再定位原键。`WP1108_original_http_uses_the_ordinary_read_gate_and_hides_missing_keys` |
| A3 | `FiscalPeriodReadGateV1.cs:15` 复用于列表、详情、预检、原键。`WP1108_period_reads_use_current_grants_and_hide_unreadable_periods` |
| A4 | `OwnerPermissionRoutes.cs:344`。`PeriodController_GetRoutes_RegisterOrdinaryAndActionReadGates` |
| B1 | `PeriodController.cs:99` 的无键分支沿原 POST 动作和兼容响应。`PGT017_fiscal_period_write_and_pause_share_commit_order` |
| B2 | 不适用。旧入口请求不新增正文或字段，原键采用独立可选 HTTP 头 |
| B3 | C26 旧断言、R2 兼容用途与 R4 授权表记录全部有意变化 |
| C1 | `FiscalPeriodOperationV1.cs:20` 使用 Guid 值，`periodCloseRecovery.ts:13` 规范化比较，Vitest 大写原键匹配 |
| C2 | `PeriodController.cs:99` 原路由模型绑定保留。新增原键头沿 `SheetUnitPriceController` 的标准 D 形规则，读写按 UUID 值 |
| C3 | `Pgt017FiscalPeriodPostgreSqlTests.cs:341` 对照大写原键重放。`periodCloseRecovery.spec.ts` 另覆盖大写、空、继承字段和非有限状态 |
| D1 | 不适用。复用现有 Main Owner 原日志，未建表或函数 |
| D2 | 不适用。未新增原件 ACL。应用授权按现有权限及准确原件主体读取 |
| D3 | 不适用。未变更 PUBLIC 或成员角色直授 |
| D4 | 不适用。无迁移和旧期间回填 |
| E1 | `periodCloseRecovery.ts:50` 保存原键、动作和准确期间，绑定 identityStamp。Vue 用例覆盖换身份 |
| E2 | `PeriodCloseView.vue:116` 暂存直到确认。TECHNICAL_RETRY 和原结果未见时可按原键重试。已知业务回滚显示错误码 |
| E3 | `PeriodCloseView.vue:122` 核当前请求号、当前身份、准确期间、原键和动作。组件用例覆盖迟到结果 |
| E4 | 不适用。无可编辑草稿。已提交结果和已知回滚是页面清记录的明确入口，身份置换另行丢弃旧绑定 |
| E5 | `I18nFinScreenSeed.cs:159`、`PeriodCloseView.vue:116`。业务拒绝与原结果未知使用各自的错误提示 |
| E6 | `periodCloseRecovery.ts:20`、下表及 `periodCloseRecovery.spec.ts`。覆盖两侧同缺、单侧缺、继承字段、非法状态 |
| F1 | `FiscalPeriodWriteGateV1.cs:32` 参加者沿调用事务。`WP1108_month_close_and_ordinary_gl_serialize_at_the_same_period` 双连接探针 |
| F2 | `Pgt017FiscalPeriodPostgreSqlTests.cs:203`。`WP1108_lost_commit_acknowledgement_recovers_the_same_period_original` 覆盖 40001 整笔重试和原键恢复 |
| F3 | `Pgt017FiscalPeriodPostgreSqlTests.cs:593`。`PGT017_fiscal_period_rejection_rolls_back_the_full_write_set` 覆盖次期锁定的月结折旧与 FX，以及年结第二腿 E-FIN-104 回滚。跨 Owner 多批次范围留 WP11-56 |
| G1 | `task-definitions.json:22031`，剩余出口表逐行列出九条直接边与两条年度间接边。未确定的旧会计日期另标待总控登记 |
| G2 | `JournalEntryService.cs:142`。`WP1108_year_end_holds_the_period_lock_until_outer_commit` 验证真实 GL 先等后拒。其他真实消费者见共同门表，正式月年 Plan 和跨仓采用留给依赖卡 |

| 回执比较字段 | 比较方式 | 缺字段处理 |
| --- | --- | --- |
| commandId | 两侧规范化 UUID 值相等 | `Object.hasOwn`，任一侧缺失、空或零 UUID 拒绝 |
| periodId | 两侧规范化 UUID 值相等 | `Object.hasOwn`，任一侧缺失、空或零 UUID 拒绝 |
| action | 两侧仅允许 close／reopen，准确相同 | `Object.hasOwn`，任一侧缺失或空拒绝 |
| status | 结果是有限数字，必须与意图动作推出的原终态相同 | `Object.hasOwn`。缺失、空、非法数字，或意图动作缺失均拒绝 |

## 本地验证与交付处置

核心定向 `focused-5` 已执行 65 项，65 通过，零失败及跳过。TRX SHA-256 `4852d21bf6e0de70e40772dcb0a247b66dad5cc906e915344b5d66e087a80473`。证据含月结、年结／反年结的共享行锁与排他行锁提交顺序，R4 真实 HTTP，40001 确认中止及 COMMIT 回包丢失恢复。前端 `web-verified` 已通过两个 Vitest 文件共 9 项，完整 `vue-tsc --build --force` 及 Vite 构建退出 0。首次前端快照遗漏仓库共享 SDK 并触发两个源文件内的 TS 类型问题，已修正快照布局及本卡类型，保留早期日志。

运行口径为受影响集。PostgreSQL 18.6 与测试宿主位于隔离执行目录，数据库端口 55471、恢复端口 55472、HTTP 用夹具分配 55474–55479。后端为 Release、MSBuild `-m:1`、`RunConfiguration.MaxCpuCount=1`。每轮 `*-start.json` 与 `*-source-filters.json` 记录准确树和筛选器，各 `*.done.json` 与 TRX 对应。前端 `frontend-tested-files.json` 记录七份文件与受测快照的 SHA-256 对照。

负向控制 `red-corrected` 在固定主线产品代码加三项本卡断言上得到预期的 0 通过、3 失败、零跳过，复现原月结自动期间写入及不可读时与缺失返体不一致。TRX SHA-256 `4d7a8c8ac18cfa35c00211cd3808c3b6d00babc5c50a6c42d48318382cb12fca`。

第一轮受影响集 `affected` 共 440 项，427 通过、13 失败、零跳过。其权限反射 75 项、迁移归属 8 项、权限种子 30 项全部通过。TRX SHA-256 `9dc660633e39e18a42c0828e4ccd62d3e7d9f8d33ced63e0891deecf54092016`。失败涉及两项模拟日历缺期、WMS／MES 实际源日期与旧出货收入腿的留存。`final-repair` 定向复测这些路径。

补充组 `affected-supplemental` 原运行共 102 项，86 通过、16 失败、零跳过。TRX SHA-256 `86199bd0a77894d42b75608401091702e7157358aaad909779dcf31215bf8c9d`。其中 13 项在成功响应后的原期间行数断言上失败：固定基线要求新增一行，候选复用已批准期间，预期 2、实际 1。五个旧向量的固定基线行号和 13 个用例见 `affected-supplemental-count-comparison.json`；R5 按上表更新后，这 13 个完整用例在下述定向运行中全部通过。另两个红字事实恢复用例和一个零成本旧结转用例的用例结果见 `final-repair`。

`final-repair` 的 63 个用例全部通过、零跳过，TRX SHA-256 `ff72542bf7500eaa93dac8b15a9cf46543e0b6556a224d9ac5e0b5e096027e33`。该次测试进程在 `TenantManagementPostgres` 夹具清理时发生 `TaskCanceledException`，最终退出码为 1；隔离数据库目录已无 `postmaster.pid`，但这次命令不能记为进程成功。五个 `WP1108_receivable_and_payable_writes_use_the_approved_period_without_inserting` 用例均返回 HTTP 200，前后原期间整行 JSON 字节一致。生成的过账凭证全部引用原期间 ID，并通过借贷合计平衡检查。两项旧红字恢复复测保持原 ID、序号、原收入和已有成本凭证，随后重放原结果。归档出货、MES 竞争和恢复、零成本结转及大写原键重放的用例结果均通过。

按完整测试名合并 `affected`、`affected-supplemental`、`final-repair` 与 R5 定向原件并保留最新用例结果，共 547 项，547 通过、零失败、零跳过；R5 覆盖了全部 13 个原失败用例，未增加合并口径外用例。该数字跨多次不同源码树运行，不能称为在最终树一次完整运行；其中 `final-repair` 进程清理异常及退出码 1 如上，需另行处理。权限反射沿用原运行的 75 个通过用例。`r5-merged-summary.json` 保存原件摘要核验及合并结果；`fixture-preparation.json` 对应 42 个文件中的 228 个测试方法路径。前端原件为两个 spec 和完整构建，结果见上。

| 主线对照 | 主线和本卡证据 |
| --- | --- |
| W597-01 原期间路由 | 主线交付记录 14 项实际 PostgreSQL。候选同 14 项通过，年度断言保留，C26 指定缺期断言和锁等待点见前表。[W597-01](../W597-01/DELIVERY.md) |
| W608-01、W610-01 提交顺序 | 固定主线重放 24 项，24 通过。R5 前候选同名 24 项中 14 通过、10 项在旧自动建期差分上失败；补充组另有 3 个旧向量消费者同样失败。R5 定向复测这 24 项及另外 3 项均通过。`mainline-ap-ar-matched-cases.json` 记录原逐项对照。主线 TRX SHA-256 `59b8397e06dc6c66e8cec475b18a56cf9daa8566727b3b494ac736e5259e4b4c`。[W608-01](../W608-01/DELIVERY.md) · [W610-01](../W610-01/DELIVERY.md) |
| MAIN-HEALTH-01 | `mainline-attribution-check.json` 按受影响方法查先前失败归属。命中旧 W687 间歇记录，该方法本轮通过。R4 受影响反射组 75 项全通过 |

R5 所列 13 个旧差分失败用例已全部通过。历史 `final-repair` 的测试进程因夹具清理异常退出 1，虽然 63 个用例结果通过且自有数据库进程已停止，但该次命令不能记为成功；R5 禁止重跑其他组，需总控另行裁定其复验。真实日历和存量权威原件、正式锁期调整、跨 Owner 应用与回退按剩余出口继续验收。

2026-12-06 07:36 UTC 完成 R4 隔离测试及固定主线对照。R4 自起的四个后台驱动均已退出，55471–55479 复查无监听。R4 原候选的改动和字节摘要见 `candidate-file-list.json`，其提交、树与受测树对照见 `local-commit.json`，工作流两侧静态检查见 `workflow-audit.json`。R5 在原候选之上另增本次修订提交；保留 DEV-2 席位，未推送、创建 PR、触发 Actions、部署或执行真实库迁移。

一次源码回读的屏蔽留下了模拟夹具口令的部分前缀。完整值未输出，后续对凭据相关行执行整行排除。

R5 会话首个计时为 2026-12-06 07:39:18 UTC，单次定向测试于 07:42:20–07:57:16 UTC 执行，61 项全通过、零失败、零跳过，测试进程退出码 0。受测树 `5729113d1ba5caaf658be49bfd77377c447b8636`；与待交付树相比只有本报告不同。TRX 原件 `D:/CP6-test-artifacts/WP11-08/exec-20261206T052057Z/r5-targeted.trx`，SHA-256 `6e70facac78e39bbefa5f8b9ae83a490e73b034c88322b1cacd003c3197a246a`。筛选器、逐项合并和五处源码校验分别见 `r5-targeted-filter.json`、`r5-merged-summary.json`、`r5-source-review.json`。本次自有后台驱动和数据库均已退出，55471–55479 无监听。

R5 提交前远端主线已前进至 `a288e15e030bf09074e21ed3e16202d07bf947ca`（#1380，MAIN-HEALTH-02）。相对 `99bafc85` 的 11 个新增变更文件与本卡 82 个候选文件无路径重叠；这些变更涉及租户开通和身份目录，R5 受测树不含它们，集成后的兼容性未验证。按 R5 禁止变基及重跑其他组的要求，本次仍在 `95ad28950` 之上提交，交总控在后续集成时核定。
