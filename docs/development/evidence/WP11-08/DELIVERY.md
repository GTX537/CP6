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
## R6 期间锁、已结期入口与测试夹具

R6 自 2026-12-06 08:37:34 UTC 起计，停模线为 10:07:34 UTC。DEV-2 继续登记为 `CP6:WP11-08`。本地候选 `ba9fc51a138203e3c82294bf8b3a413f29a8657a` 合入已核实的 `origin/main@02ce56efd8560600ff9523478e898d195a101411`，合并提交 `4bcd5b220d84032aa2abc6b1a29919dc1835cf9e`，树 `655c4868539b5de48ab8fb37f0ad0f79c3183763`。两侧变更路径无重叠，合并无冲突。R1 的 C26 缺期零写、R2 的兼容用途、R3／R4 的期间读权和 R5 的五处差分继续按本报告对应章节验收。

| 总控阻塞 | R6 处理与证据 |
| --- | --- |
| 同事务重复请求期间行锁 | `FiscalPeriodWriteGateV1.cs:105` 在 PostgreSQL 成功持有行锁后才登记期间 ID 和锁模式。登记用 `set_config(..., true)`，由数据库随保存点回滚或事务结束撤销。日期与 ID 路径共用登记。重复进入时读取当前行，只有待锁行才发出行锁 SQL。排他锁满足共享读取。控制入口先取排他锁，已查调用方没有从共享升为排他的路径。 [PostgreSQL SET](https://www.postgresql.org/docs/18/sql-set.html) · [PostgreSQL 行锁](https://www.postgresql.org/docs/18/explicit-locking.html) |
| 已结期的银行与 GL 旧入口 | `BankStatementService.cs:86` 以 `LegacyBankStatementCreation` 核存在期间，按主线接受活动账户上一期一会话的请求。 `JournalEntryService.cs:48`、`:86` 以 `LegacyJournalDraftSubmission` 保留草稿和提交。 `:105`、`:107` 先核 Maker/Checker 再检查普通期间状态，月锁仍为 `E-FIN-112`，年锁仍为 `E-FIN-404`。两个具名用途限这些入口。 [主线银行](https://github.com/GTX537/CP6/blob/02ce56efd8560600ff9523478e898d195a101411/CP6.Core/Services/Fin/BankStatementService.cs#L79-L96) · [主线 GL](https://github.com/GTX537/CP6/blob/02ce56efd8560600ff9523478e898d195a101411/CP6.Core/Services/Fin/JournalEntryService.cs#L44-L87) |
| 撤回越界夹具 | 下表两条用例恢复原产品创建和提交步骤，保留批准期间准备入口和既有断言。 |

WP11-39 的 `GlAccountScopeGateV1.cs:27` 提供已持共享或排他锁可复用的模式先例。这里的期间行锁使用事务局部登记，读取时仍受原租户及期间谓词约束。登记与行锁的保存点生命周期由 PostgreSQL 保证，无进程内持锁缓存、无 `pg_locks` 推断。需要更强模式时，先前的共享锁不构成排他准入。

### 调用方锁核对

| 调用方 | R6 前是否重复取同一期 | R6 处理 |
| --- | --- | --- |
| 银行单边凭证 | 是。`BankReconService.cs:385` 先按会话 ID 与流水日期取锁，`:402` 转 GL 再按流水日取锁 | GL 复用同一期；跨期时两个目标仍各持一次 |
| 银行会话创建、导入、行编辑、匹配、锁与解锁 | 无前置期间门后再调 GL。`BankStatementService.cs:86`、`:214`，`BankReconService.cs:584`，`BankReconService.AutoMatchPostgreSql.cs:34` | 按实际会话期取门，独立业务事务分别持锁 |
| 独立汇兑重估 | 是。`FxRevaluationService.cs:39` 按本期 ID 后，`:45` 再按同期期末日过 GL；`:46` 镜像使用次期 | 本期复用；次期独立持锁 |
| 应收、红字与出货应收 | 是。`ArInvoiceService.cs:145`、`:159`、`:175`、`:190` 的旧来源准入、收入腿、成本腿和来源收尾可落同一期。冲销 `:410`、`:415`、`:419` 同理 | 各腿继续独立做业务检查。带签名 Owner 的外层事务内按行复用。兼容路径原先分开的事务分别持锁 |
| 应付与采购来源 | 是。`ApInvoiceService.cs:102` 的草稿门与 `:168`、`:173` 的 GL／状态在同一外层事务时重复，独立创建和提交各有事务 | 准入复用，不合并原事务边界 |
| 收付款与 AP／AR 核销 | 是，存在过账腿或冲销腿时。`PaymentService.cs:66`、`:71`、`:100`、`:110`、`:115`，`ReceiptService.cs:66`、`:71`、`:100`、`:110`、`:115`，`ApSettlementService.cs:103`、`:131`，`ArSettlementService.cs:103`、`:131` | 同期复用。无凭证腿时仍在原来源状态前单次核定；撤销涉及不同实际期间时分别持锁 |
| 库存财务 | 单个凭证腿无独立期间前置门。`StockFinBridge.StockMoveOwner.cs:87`、`:97`、`:153` 经原业务日和自动凭证入门；多腿同一事务可能再次进入 | 同期复用。Owner 回滚到保存点后释放在其后所取的锁，再入时重新取锁 |
| 出货财务 | 是。签名 Owner 以 `FinBridgeHook.ShipmentOwner.cs:75`、`:135` 调用应收，内部可先持草稿期再进入收入、成本和来源收尾。 `:86` 是失败保存点 | 同事务同期复用；回滚后的再次调用重新按实际期间取锁。旧出货独立事务边界保留 |
| MES 完工与成本结转 | 是。 `FinBridgeHook.MesCompletionOwner.cs:40` 进入原成本服务，`CostSettleService.cs:77` 的先行期间门与 `:136`、`:152`、`:179` 的 GL 腿同日 | 同期复用。零成本具名路径仍无 GL，保存点规则同上 |
| OA 回调 | 单次回调无前置期间锁后再取的路径。`JournalApprovalCallback.cs:42` 调原 GL 过账；回调保留制单与过账检查 | 继续由 GL 持门；同一外层事务已锁的期间可以复用 |
| 资产折旧、处置和折旧 worker | 部分重复。`AssetDepreciationService.cs:178` 至 `:208`，`:239` 至 `:250`，`AssetDisposalService.cs:143` 至 `:166`。折旧 worker 的期间候选读取后进入 `RunAsync`，该候选读取不带行锁 | 同期 GL 复用。月结具名折旧效果使用已锁期间。worker 继续在原外层事务控制提交 |
| 关账及年度入口 | 原具名调用已经传递已锁期间。 `PeriodCloseService.cs:86`、`:121`、`:137`、`:164`、`:468` | 月结和年结控制继续按原顺序取排他锁。镜像在原路径取次期共享锁；后续已持排他期可复用 |
| 自动凭证、外注、事件重试与业务种子 | 单个自动凭证入口通常只入 GL 门。 `AutoVoucherEngine.cs:105` 和 `FinCostServiceAdapter.cs:43`；`IntegrationEventRetryWorker.cs:138` 分派各原桥接入口。权限与菜单种子没有期间业务写入 | 不另外取锁。多个实际业务效果共享外层事务时由 GL／原业务门按期间复用，重试新事务重新取锁 |

### 夹具撤回清单

| 用例 | 撤回内容 | 主线步骤 |
| --- | --- | --- |
| `PeriodCloseServiceTests.Close_ThenPostToClosedPeriod_Blocked` | 删除直接写 `PendingReview` 凭证和手工指定期间、制单人 | `PeriodCloseServiceTests.cs:137` 调 `CreateDraftAsync`，`:138` 调 `SubmitForReviewAsync`，随后复核月结期仍拒绝过账 |
| `YearCloseTests.YearClosed_ManualPost_BlockedWithYearLockCode` | 删除直接写 `PendingReview` 凭证和手工指定期间、制单人 | `YearCloseTests.cs:206` 调 `CreateDraftAsync`，`:207` 调 `SubmitForReviewAsync`，随后复核年结期仍拒绝过账 |

按原 `fixture-preparation.json` 核对 42 文件、228 个方法。逐文件及方法记录见执行目录 `r6-fixture-audit.json`，原差异行见 `fixture-diff-redacted.txt`。其余夹具输入差异限于通过 `SimulatedFiscalCalendar.PrepareAsync` 预建已批准期间，包含按实际落期补齐和预设原期间状态。R1 月结等待点与缺期验收、R5 五处差分为既有裁定。前文 R1 小节所述直接准备历史待复核凭证的做法由 R6 撤回。

### R6 兼容用途剩余出口

| 旧用途 | 兼容边界与剩余工作 | 原 AC 和归属 |
| --- | --- | --- |
| `LegacyBankStatementCreation` | 仅创建会话时核已存在期间，后续实际写入仍经普通期间门。正式会话与义务模型采用为 **UNPROVEN** | C16、C25，`WP11-08 → WP11-11` |
| `LegacyJournalDraftSubmission` | 仅非已过账凭证的创建和提交。最终过账依普通门拒绝已结期；正式锁期用途和调整采用为 **UNPROVEN** | C12、C25、C27，`WP11-08 → WP11-14`，正式锁期用途沿 `WP11-56 → WP11-57` |


### R6 定向验证口径

执行原件位于 `D:/CP6-test-artifacts/WP11-08/exec-r6-20261206T083734Z`。PostgreSQL 55471，恢复端口 55472，HTTP 由 `CP6_TEST_OWNED_HTTP_PORTS=55474-55479` 分配。驱动使用每次新建的 `permission-consumption-r6-` 目录及单 MSBuild 节点，原件保存编译／测试退出码、监听记录和唯一 TRX。

首个编译命令已生成产品程序集，在编译新测试时因 `MemoryDistributedCacheOptions` 缺命名空间退出。修正引用后使用已生成的产品程序集继续编译测试项目，单次运行 `r6.filter.txt`。受测源树 `a2d25016ba5cb1e3964b1017cb76c74cfbfd9ace`，编译及续跑过程分别见 `r6-build-attempt.done.json` 与 `r6-test.started.json`。

本次运行首错为 `FiscalPeriodWriteGateV1.cs:112` 的 `System.FormatException`。EF Core 对读取登记的原始 SQL 执行字符串格式化时将空 JSON 字面量解析为占位符，尚未发出期间行锁 SQL。工作树已改为空字符串缺省值，并在应用侧构造空字典。 `r6-sql-format-check.json` 复现原格式异常及修正后的格式化结果。该检查只验证格式解析。受测树之后的产品差异限于此修正，按 R6 单次验证范围保留失败 TRX，修正后的 PostgreSQL 行锁计数、保存点、并发及旧入口结果尚未验证。

定向筛选纳入银行对账和建会话、GL、独立 FX、月／年结、期间、新增探针、原 R5 PGT017 消费者、权限反射及种子。OrderPriceCorrection 慢用例在 R5 白名单之外未跑。依赖动态 HTTP 宿主的 W636 中继及其它需要端口 0 的宿主未跑，原因是席位并行。W620 硬编码监听超过卡定范围。前端复用 `coord-verify-20261206T080739Z` 的 9 项 Vitest、类型检查和构建，R6 的前端路径与独立复核时相同。

执行初期源码回读中，一处夹具构造调用内的模拟口令字面量未被屏蔽。后续改为排除含凭据字段整行。按 R4 继续适用的凭据裁定，本轮记为未交付。工作分支和证据保留，由总控处置。

| R6 单次定向 | 通过 | 失败 | 跳过 |
| --- | ---: | ---: | ---: |
| 财务服务 | 97 | 0 | 0 |
| 权限反射与路由 | 78 | 0 | 0 |
| 种子 | 61 | 0 | 0 |
| 既有 PGT017 期间及 R5 消费者 | 3 | 58 | 0 |
| 新增 PostgreSQL 探针 | 0 | 4 | 0 |
| 合计 | 239 | 62 | 0 |

定向脚本从 08:54:14 至 09:03:40 UTC，退出码 1。 `r6.trx` SHA-256 为 `1a91cb017071c16167414087e9944ae8264bf2cdf6e05eeb15e6bfd4050bd9fd`，证据见 `r6-trx-summary.json`。其中 56 项含 SQL 格式解析首错，5 项记录 HTTP 500，另有 1 项 AR 创建／暂停用例达到 15 秒 HTTP 超时。两条撤回夹具用例各 PASS，实际走原产品创建和提交，到过账分别得到原月锁和年锁错误码。四项新 PostgreSQL 探针均在 SQL 格式解析阶段失败，未取得行锁次数或提交顺序的数据库证据。

实际观察到 127.0.0.1:55471 的隔离 PostgreSQL 与 127.0.0.1:55474 的 HTTP。驱动和端口观察均已退出，55471–55479 已无监听。保存验证和脚本原件，DEV-2 继续占用。

### R7 复验与最终计数

R7 首轮用 `d7f9b659` 复验四个探针和受 SQL 格式异常影响的期间与 R5 用例，65 项中 64 项通过。原七项均通过。保存点探针在两次事务内的计数、第二连接等待和提交后月结断言均通过后，最后一条事务对象身份断言失败。两次独立事务使用同一连接，Npgsql 的 `DbTransaction` 由该连接复用。 `Pgt017FiscalPeriodR6PostgreSqlTests.cs:186,200` 改为记录 EF Core 本次事务实例，同时保留对物理命令事务的原有检查。四个探针的原断言、模拟夹具输入与产品源码均沿用 R6。首轮 TRX SHA-256 为 `01bb1584a517874191a22ffd905374352b8c7639351620143a8de9c8925b248b`。

| PostgreSQL 探针 | R7 最终结果 |
| --- | --- |
| 银行单边凭证（`Pgt017FiscalPeriodR6PostgreSqlTests.cs:23`） | 实际生成凭证，同一事务对本期只发 1 条行锁 SQL。 |
| 独立汇兑重估（同文件 `:74`） | 同一事务对本期、次期各发 1 条行锁 SQL，实际各生成一张对应期间凭证。 |
| 保存点与双连接（同文件 `:100`） | 首次进入与保存点回滚后各发 1 条行锁 SQL，两个重复入口均为 0。第二连接的月结等待至首事务 COMMIT 后完成。新事务排他取锁 1 次，后续共享与排他入口复用。 |
| 已结期兼容（同文件 `:148`） | 已结期间可创建银行会话及提交待复核凭证。同人过账仍拒绝 E-FIN-111，换复核人后实际过账仍拒绝 E-FIN-112。 |

| 最终定向分组 | 通过 | 失败 | 跳过 |
| --- | ---: | ---: | ---: |
| 财务服务 | 97 | 0 | 0 |
| 权限反射与路由 | 78 | 0 | 0 |
| 权限种子 | 61 | 0 | 0 |
| 既有期间及 R5 消费者 | 61 | 0 | 0 |
| R6 PostgreSQL 探针 | 4 | 0 | 0 |
| 合计 | 301 | 0 | 0 |

最终运行于 2026-12-06 09:46:24–09:59:39 UTC，编译和测试均退出 0，受测树 `7a31f8a0541558b7ba94bc541ea5c7177f6888d3`。受测树与交付树的差异为本报告。筛选器与 R6 相同，按 TRX 用例名逐项比较无差异，R6 的 62 项原失败全部通过。TRX 原件为 `D:/CP6-test-artifacts/WP11-08/exec-20261206T090820Z/final.trx`，SHA-256 为 `c0840fa042740c041d3f430df3f0e2406b291cba5c48f95ddd6ef679afef7d7d`。同目录保留 `final.summary.json`、`r6-to-r7-case-comparison.json` 和实际监听记录。

R6 另列的五个 HTTP 500 均由对应宿主日志定位到期间门的 `FormatException`（`offset 94`），原键恢复的异常类型差异也出自同一处。AR 创建／暂停参数的 15 秒超时发生在初次登录，候选两轮及 `main@02ce56ef` 的一次同名同参对照均通过，底层超时原因未定位。七项首错与原件位置见 `r6-seven-first-errors.json` 和 R7 回执。主线对照 TRX SHA-256 为 `9c8eb2b98786478172f1fe1ebcf204eee8c48c039ee42037fc710e82301f29a0`。

本轮实际监听为 PostgreSQL 55471 和 HTTP 55474。恢复端口配置为 55472，HTTP 夹具范围为 55474–55479。W636 等需要动态 HTTP 宿主的用例未跑，原因：席位并行。W620 固定端口超出指定范围，其余 OrderPriceCorrection 慢用例未列入定向验证。前端沿用总控的 9 项 Vitest、Vue 类型检查与 Vite 构建原件。


## 同 PR 卡级登记与独立复核

[PR #1382](https://github.com/GTX537/CP6/pull/1382) 同时承载产品候选 `ca7f415ec89774fcfaede7a97335595eb9ffe491` 和本次台账提交。台账 `remote_main_sha` 暂记待包含的候选祖先，并非已经确认的远端合并 SHA；仅在 PR 合入受保护 main，且总控核对远端同时包含该候选和本次台账提交后，卡级 DONE 登记方生效。FIN-CLOSE-01 仍为 PLANNED，原 AC、修订验收和实际采用未随本卡关闭。

| 总控复核 | 结论和原件 |
| --- | --- |
| 首轮 | **FAIL**。合并树 362 项、0 失败；同事务重复取期间锁、已结期旧入口语义及两处夹具越权构成阻塞。[原回执](D:/CP6-test-artifacts/WP11-08/coord-verify-20261206T080739Z/RECEIPT.md) |
| R1 | **PASS**。上述三项闭合；384 项、0 失败、0 跳过，TRX SHA-256 `fdf9a498c7c057bb679568fe58eaabcf7811f95ae2d55d982fae95ba321da444`。[原回执](D:/CP6-test-artifacts/WP11-08/coord-verify-r1-20261206T100552Z/RECEIPT.md) |

执行侧最终 R7 为 301 项、0 失败、0 跳过，TRX SHA-256 `c0840fa042740c041d3f430df3f0e2406b291cba5c48f95ddd6ef679afef7d7d`；受测树与最终候选树仅交付报告不同。[R7 原回执](D:/CP6-test-artifacts/WP11-08/exec-20261206T090820Z/RECEIPT.md)。R4 的 547 项是跨多轮合并口径，不是最终树单次运行；R6 和此前失败、未覆盖范围以各轮原件为准。

总控裁定与返工依据如下，均位于 `D:/CP6-test-artifacts/WP11-08/`：

- `WP11-08-RULING-R1-CARD-20261206.md`：C26 取代 W597-01 缺期自动建期。
- `WP11-08-RULING-R2-CARD-20261206.md`：年结、反年结具名旧用途及通则。
- `WP11-08-RULING-R3-CARD-20261206.md`：预检权限。
- `WP11-08-RULING-R4-CARD-20261206.md`：普通读权与租户级范围。
- `WP11-08-RULING-R5-CARD-20261206.md`：五个共享向量差分。
- `WP11-08-REWORK-R6-CARD-20261206.md`、`WP11-08-REWORK-R7-CARD-20261206.md`：按首轮复核返工并复验。

## 有效时间与迁移登记

以下按每轮派发目录的 `launch.ps1` 最后写入 UTC 时间至 `run.done` 内记录的完成 UTC 时间相减，先求和再保留毫秒；不计轮次间等待、总控独立复核和本次台账工作。目录均在 `D:/CP6-test-artifacts/WP11-08/`。

| 派发目录 | 开始 UTC | 完成 UTC | 有效秒数 |
| --- | --- | --- | ---: |
| `dispatch-20261206` | 04:50:29.547418 | 04:56:48.229240 | 378.682 |
| `ruling-r1-dispatch-20261206` | 04:57:38.134539 | 05:04:13.619604 | 395.485 |
| `ruling-r2-dispatch-20261206` | 05:05:00.707009 | 05:12:48.040927 | 467.334 |
| `ruling-r3-dispatch-20261206` | 05:13:29.625797 | 05:19:49.503957 | 379.878 |
| `ruling-r4-dispatch-20261206` | 05:20:47.616113 | 07:37:49.123551 | 8221.507 |
| `ruling-r5-dispatch-20261206` | 07:38:56.126474 | 08:05:50.473702 | 1614.347 |
| `rework-r6-dispatch-20261206` | 08:37:11.709591 | 09:06:27.982259 | 1756.273 |
| `rework-r7-dispatch-20261206` | 09:07:56.822294 | 10:03:59.544330 | 3362.722 |

八轮合计 **16576.228 秒**。M 卡预算 **14,400 秒**，超出 **2176.228 秒**，记入缓冲；未达到 21,600 秒的强制拆卡线。本 PR 不新增卡定义。首轮至 R3 为按卡停报的裁定往返，R6–R7 为总控复核发现阻塞后的返工。严格前置全集为 S01-01、S01-02、S01-09、S02-00、WP02-01、WP02-02、WP02-03、WP02-07、WP02-10、WP02-13、WP02-13b、WP11-01，均为 DONE；其中三项直接前置及 WP02-13b 的交付提交均已核为当前 Main 的祖先。前置及递归核对原件见 `D:/CP6-test-artifacts/WP11-08/ledger-exec-20261206/strict.log` 和 `preconditions.log`。

无迁移。原 AC 的完整责任及直接、间接后继逐行见“原 AC 剩余出口与依赖边”；FIN-CLOSE-01 的 28 项原 AC 与 10 项必需修订仍为 NOT_RUN，不将局部证据记作目标完整通过。
