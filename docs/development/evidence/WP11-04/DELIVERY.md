# WP11-04　FM15 同事务采用与旧资料绑定

## R2 迁移授权与角色组

DEV-2 从 R1 候选 `0522c4327b6a5f6e884a149785d22c8294b32588` 接续。总控发现，从不同角色组分别取得版本和业务原件读权的成员，在退出业务读组后仍能读取四张采用历史表。R2 要求由同一 ACL 受授角色直接持有一项授权所需的全部前提，组成员通过 PostgreSQL 成员资格取得和失去权限。[总控 R1 窄复核](<D:/CP6-test-artifacts/WP11-04/coord-verify-r1-20261202T123941Z/RECEIPT.md>)

| 迁移授权 | 同一角色须直接持有的权限 |
|---|---|
| 四张历史表 SELECT、`pin_use_scope` EXECUTE | 财务模式 USAGE、`versions` SELECT、业务原件模式 USAGE 及 `operations` SELECT。 |
| 五张采用表 INSERT、`pin_center_source` EXECUTE | 五表 INSERT 在历史读取条件上另需 `operations` INSERT。固定中心来源的函数另需 `center_sources` SELECT。 |
| 旧科目决定 SELECT、候选快照 INSERT | 读决定需财务模式 USAGE、`versions` SELECT、public 模式 USAGE 及 `Fin_GlAccount` SELECT。写候选同时满足读决定、五表写入及 `versions` INSERT。 |

迁移分别展开四张来源表与三个模式的 ACL，按受授角色 OID 匹配。新增 PG 用例以两个独立登录核验写组采用和读组退休历史，另覆盖表权与模式权来自不同组、写入前提部分继承及撤回两种合格组的成员资格。[授权来源与授予分支](../../../../CP6.Persistence.PostgreSql/Migrations/Core/20261202080000_FinanceMasterUseV1.cs) · [角色继承回归](../../../../CP6.Tests/Erp/FinanceMasterUseGrantPostgreSqlTests.cs)

总控权限矩阵探针与窄复核原件逐字节一致，SHA-256 为 `01240f7566f847fbba94584ac3537a270bb9e03b20b3c387746201946dbb8039`。分组成员在迁移后仍能使用两份原有读权，九张新表的 SELECT 均为 false。撤去业务读组后，版本读权为 true，业务原件读权为 false，九表仍全部拒读。模拟默认授权组和 PUBLIC 在新表上的残留均为零。旧请求、业务原结果、冻结税行的三份 SHA-256 前后逐一相等，独立探针另外比对了原结果、冻结税行及撤回写权前后的历史响应。[权限矩阵](<D:/CP6-test-artifacts/WP11-04/exec-20261202T134243Z-r2/migration-role-catalog.json>) · [三份原件摘要](<D:/CP6-test-artifacts/WP11-04/exec-20261202T134243Z-r2/r2-backend-wp11-04-r1-migration-grants.json>) · [独立原件比对](<D:/CP6-test-artifacts/WP11-04/exec-20261202T134243Z-r2/probe-legacy.json>)

首轮源码树 `62a74b2a5a4494b9d40b038b93796ba3e5a1876c` 执行 85 项，84 通过，1 失败，0 跳过。新增用例在登录后的 IAM 只读断言处中断。旧夹具从登录撤回登录触发器的临时写权，模拟角色把该写权配在组上。复验树 `089a178f1803610ff815ee1846eab0b454c179bf` 仅在该用例增加三行，把该项临时写权配给登录，沿用原来的撤权与只读断言。两次使用同一份产品迁移。[首轮 TRX](<D:/CP6-test-artifacts/WP11-04/exec-20261202T134243Z-r2/r2-backend.trx>) · SHA-256 `dee3e812c82e8a192e0deb18b72f7242917131e81385543baa8d4980442134dd`。

受影响用例单独复验 1/1 通过，0 跳过。写组成员经 AP 专业草稿入口提交 65 行，原键记录的批长为 64、1。税码退休后，独立读组登录按原业务键、发票及主体重算的两份摘要与发票回执逐一相等。撤回合格组成员资格后，读写成员再次实际读取九表均获 42501。九表及五个函数上 PUBLIC 和三个纯成员的直接 ACL 合计为零。主线前滚的最小财务登录、直接持权组的读写成员都保有用例所需权限。[单项复验 TRX](<D:/CP6-test-artifacts/WP11-04/exec-20261202T134243Z-r2/r2-recheck.trx>) · SHA-256 `bdeef551f2e08d31481060eefd3a2683a36f2a16e782fb646638a1562a21e0f6` · [成员登录及回执摘要](<D:/CP6-test-artifacts/WP11-04/exec-20261202T134243Z-r2/r2-recheck-wp11-04-r2-role-inheritance.json>)

去重共 85 项通过。本卡定向 PG 16 项（含迁移前后三摘要），总控原样授权矩阵及独立摘要探针各 1 项，AP 28 项，AR 39 项。84 项沿用首轮结果，其产品代码及对应测试源码均与复验树相同。两轮均在本地 PostgreSQL 18.6 用模拟数据前滚，端口分别为 55476、55477。两个实例均已停机，已核查监听和进程并回收本轮 C 盘临时目录。前端沿用 R1 定向 Vitest 的 30/30，本轮按卡免跑。原 AC 与附录的 395 行映射逐行一致，46 条 AC 和 162 个附录案例待接续。[分组与源码树核对](<D:/CP6-test-artifacts/WP11-04/exec-20261202T134243Z-r2/checks-r2.json>) · [前置、范围及出口核对](<D:/CP6-test-artifacts/WP11-04/exec-20261202T134243Z-r2/source-review-r2.json>) · [资源回收](<D:/CP6-test-artifacts/WP11-04/exec-20261202T134243Z-r2/cleanup.json>)

## R1 总控复核返工及复验

在本地 `codex/wp11-04@e5ee488cf387c9a0a23aa474ce36e77d61de8f0f` 上恢复 DEV-2，由 CP6-EXEC 执行。R1 产品验证源码树为 `d6c9e7ee3ee6456efe32dfc34a072eb9d0ab3fb7`，主线对照为 `2edd93341bfacbf9b8fb9d2e87d31873b68cf9f2`，树 `03eab8d93363d8d916b3706a38ccaccf6ea5f44e`。原 AC 剩余出口沿用本报告逐项台账。总控初轮结论和初轮执行方原件继续保留。[总控初轮复核](<D:/CP6-test-artifacts/WP11-04/coord-verify-20261202T110338Z/RECEIPT.md>)

| R1 修正 | 代码及验证 |
|---|---|
| 未登记 AP 的请求保持原封闭合同 | 同一授权事务内，按账套、实际 AP／AR 服务与用途查询登记，在取得 FM_SCOPE 前选定解析结果。未登记时，请求中出现 `businessEffectKey` 即返回原 MVC 400，包括值为空或无法解析为 UUID 的情况。无扩展字段的 AP 票以旧格式落票，原键重放同体，四类 Use 始终为零。[登记及请求选择](../../../../CP6.Core/Services/Fin/GlAccountWorkflowOwnerV1.InvoiceTax.cs) 第 206 行。[MVC 错误响应](../../../../CP6.WebApi/Controllers/Fin/FrozenTaxInvoiceControllerV1.cs) 第 49 行。[闭合请求体](../../../../CP6.WebApi/Controllers/Fin/TaxInvoiceRequestBinderV1.cs) 第 22 行。[PG 回归](../../../../CP6.Tests/Erp/FinanceMasterUnregisteredInvoicePostgreSqlTests.cs) 第 13 行。 |
| 迁移按业务原件读权给出逐表最小权限 | 对新表回收 PUBLIC 和默认授权。已有主数据版本读权且可读业务 journal 原件的角色，取得 `use_registrations`、`use_intents`、`use_receipts`、`use_results` 的 SELECT。具备业务 journal INSERT 的写者可插入五张采用表，证明和版本明细仅需 INSERT。旧科目决定按旧来源读权单独授予，写者可存入加密快照。PG 用例对三类角色逐表执行实际读取并核对写权限。仅版本角色对九张新表均获 42501。业务只读角色在退休后读取并重算两笔回执。迁移前后的旧请求、原结果、冻结税行三个摘要一致。[迁移角色条件](../../../../CP6.Persistence.PostgreSql/Migrations/Core/20261202080000_FinanceMasterUseV1.cs) 第 180 行。[逐表授权和原件用例](../../../../CP6.Tests/Erp/FinanceMasterUsePostgreSqlTests.cs) 第 234 行。 |
| 专业资料页只展示当前票种、请求和原键的结果 | 切换原键或票种同步作废旧请求并清空旧结果。冻结税额与采用查询在当前会话和读权下按请求序号及规范化键接收成功和失败。出站保留用户输入拼写，服务端小写 UUID 与大写输入可以匹配。旧键迟到的 404 不覆盖新键结果。[当前请求匹配](../../../../cp6.web/src/views/fin/ProfessionalMasterView.vue) 第 261 行。[两个新增组件用例](../../../../cp6.web/src/views/fin/ProfessionalMasterView.spec.ts) 第 194 行。 |

R1 仅运行卡指定组。后端同一候选快照中，FM15 5 项、专业主数据 10 项、AP／AR PostgreSQL 调用方 28／39 项、总控同构 PG 探针 2 项均通过。迁移和旧原件摘要用例包含在这些结果中。主线单个 PG 探针从同一份请求字节验证 400。两侧 `application/problem+json` 和响应字节一致，仅请求级 `traceId` 各自生成。[主线同请求正文对照](<D:/CP6-test-artifacts/WP11-04/exec-20261202T114812Z-r1/ap-http-parity.json>) · [后端所选组](<D:/CP6-test-artifacts/WP11-04/exec-20261202T114812Z-r1/r1-backend-groups.json>) · [迁移及已撤写权后的读回原件](<D:/CP6-test-artifacts/WP11-04/exec-20261202T114812Z-r1/probe-legacy.json>) · [逐表授权和退休回执摘要](<D:/CP6-test-artifacts/WP11-04/exec-20261202T114812Z-r1/r1-backend-wp11-04-r1-migration-grants.json>)

| 验证 | 通过／总数 | 失败／跳过 | 原件 · SHA-256 |
|---|---:|---:|---|
| R1 定向 PostgreSQL 与复核探针 | 84／84 | 0／0 | [r1-backend.trx](<D:/CP6-test-artifacts/WP11-04/exec-20261202T114812Z-r1/r1-backend.trx>) · `7420a92d56b424b56263a6e3188109b7b00123ea2737256fbeb3356fddc9a49c` |
| 主线同请求 PostgreSQL 对照 | 1／1 | 0／0 | [r1-main-oracle.trx](<D:/CP6-test-artifacts/WP11-04/exec-20261202T114812Z-r1/r1-main-oracle.trx>) · `c1db12bf5692adbc885fb079d36b64b2bbf6ecf83c64d1020a9b91a5e5d68b0c` |
| GlAccountView 和 ProfessionalMasterView（含原样追加的总控探针） | 30／30 | 0／0 | [r1-web.json](<D:/CP6-test-artifacts/WP11-04/exec-20261202T114812Z-r1/r1-web.json>) · `9721526149de8db9e7c8795e964cb9af3601c8d7342107a5d81a8dc4e0656b38` |

AR 复核将 140 行的顶层 xid 与保存点子事务关联到 WAL 同一条 COMMIT。保留第 65 行失败后的整笔回滚断言，另核验成功提交后的历史批长为 64、1，价税合计为 8827.00。探针副本和差异均存原件。隔离实例运行在 PostgreSQL 18.6，仅监听回环。候选使用 55474，主线对照使用 55475，C 盘临时源码、编译与数据库目录已回收。[PG 探针差异](<D:/CP6-test-artifacts/WP11-04/exec-20261202T114812Z-r1/coord-pg-adjustment.diff>) · [AR WAL 与批长原件](<D:/CP6-test-artifacts/WP11-04/exec-20261202T114812Z-r1/probe-ar.json>) · [隔离资源回收](<D:/CP6-test-artifacts/WP11-04/exec-20261202T114812Z-r1/cleanup.json>)

## 范围、基线与前置

Main，L 卡，FIN-MASTER-01。派工卡指定的基线为 `2edd93341bfacbf9b8fb9d2e87d31873b68cf9f2`（#1364）。开工时远端主线、跟踪引用和 DEV-2 的干净 detached HEAD 相同。远端无同分支、同卡 PR。先执行工作区 status，再由 CP6-EXEC 领取 Main 借用的 DEV-2。五项直接前置 WP02-10、WP02-13、WP11-01、WP11-02、WP11-03 的普通依赖闭包为 26 项。按台账继续展开 WP02-13b、WP02-14b 两张拆分余卡，共 28 项。基线中的状态全部为 DONE，逐项路径见原件 dependencies.json。互斥范围为 Main 的 fin-master-owner、GlAccountService.cs、GlAccountView.vue、GlAccountController.cs。DEV-1 的 WP05-30 占用工程偏差和 ApprovalDispatcher，资源无重叠。

原 scope 包括真实进程内 Enlist 和 Consumer UseIntent／Proof／Receipt／Finalize，持有至消费者提交的 FM_SCOPE 共同 S/X 及同一外层事务的 64+1 批，旧 CRUD、模板、seed、维护写者覆盖和仅生成 SUSPENDED 候选的旧资料绑定。原正例为第二批失败回滚全部 Use 与业务效果，以及退休版本按现读权历史读取。原反例为公共参加者越权提交和不全旧资料被当作已批准版本。产品采用者为 Main 实际应付与应收专业税票草稿服务。WP11-10 的 F09 业务汇率冻结已随基线合并。FM15 绑定资料版本，发票金额沿用原发票 Owner 的精确计税结果。模拟账套、业务资料和主体都在独立的 PostgreSQL 18 库中。生产数据转换、PrimaryWriter 启用、环境切换留给获得单独授权的 WP14。FIN-MASTER-01 仍有下游验收待完成。

## 开工前登记的不变量与实测入口

| 不变量 | 检查方式 |
|---|---|
| 消费者须持原生 PostgreSQL 连接和当前外层事务。意图由所登记的实际服务重读 | `Fm15_outer_uow_competition_intent_proof_abort_retry_and_unknown` 实测无事务、同进程另一上下文、旧事务对象、旧意图转到下一事务、同意图更换日期／币种／项目。|
| 意图、证明、准确版本、采用回执、业务行和引用回执的业务原件一次提交 | 同一用例在结果缺失时观察到 CONSUMER_RESULT_UNPROVEN，提前提交被延迟外键 23503 拒绝，回滚后四类记录均为零。只有业务 Owner 写入实际业务行、有权主体及准确原件后才能 Finalize。|
| 每批最多 64 项，任一批失败则整笔回滚 | `Fm15_second_batch_rollback_original_key_and_retired_history_use_minimum_login` 将第 65 行的税务辖区改错，核对四类记录为零、发票数不变。恢复正确输入后，两个批次分别有 64 项和 1 项，共用同一 xid。65 行价税合计 8827.00。|
| S/X 按完整账套持至提交，禁止 S 升级 X。所需真实外部来源不得缺门 | 原生竞争用例让两条独立连接依次取得 S，排他写者得到 TECHNICAL_RETRY，同事务尝试升级得到 FM_SCOPE_UPGRADE_DENIED。机器参加者用例在三个来源上分别由独立连接尝试排他行锁，并撤销父部门查询权限复核原回执来源闭包。GL 图用例覆盖 GROUP、手工控制科目、自动子账匹配与缺 BP 资格。|
| 重试、幂等和未知结果均保持原键及正文 | 三次在提交点注入 PostgreSQL 40001 后为 503 TECHNICAL_RETRY 且零效果。仅使提交确认丢失时，另一连接按原键读取 HISTORY_ONLY。消费登记禁用后可重放已提交原回执。换键同一效果、同键异体均拒绝。|
| 退休保留历史，读取须复核当前权限 | 应付票测试核对暂停及退休前后的整份历史，重新采用被拒，另一主体、错误账套、零可读账套、菜单动作撤销及未命中按相同响应核验。应收 `Fm15_registered_receivable_freezes_output_tax_in_actual_invoice_and_replays_original` 核对原销项税额 12.35、合计 135.80、真实发票行和准确版本。|
| 旧行保持原有值和空值，范围决定绑定准确原行。候选进入 SUSPENDED | `Fm15_legacy_sources_recheck_exact_decision_and_keep_unknown_fields_in_suspended_candidates` 比较迁入候选前后的完整旧行，验证零／一条真实范围决定、决定变更后旧预览 412、无币种、无时间线、无历史 Use。`Gl_owner_template_and_legacy_sources_are_atomically_suspended_and_legacy_writes_fail` 复测 CRUD、模板、seed 与维护 SQL。|
| 页面绑定当前身份、账套、原键和原体。迟到响应只改所属请求 | GlAccountView.spec.ts 和 ProfessionalMasterView.spec.ts 覆盖跨身份、草稿换键、确定回滚后原体重试、UNKNOWN、已有另一原键和发票历史读取中切换原键。|

## 正反验收回执

| 原卡验收 | 用例与实测结果 |
|---|---|
| 第二批失败，全部 Use 与业务效果回滚 | `Fm15_second_batch_rollback_original_key_and_retired_history_use_minimum_login`，通过。第 65 行失败后意图、证明、回执、绑定和发票均无新增。恢复原输入后，64+1 两批与同一张发票提交。 |
| 退休版本依当前读权读历史 | 同一用例通过。退休后能取回原准确版本和原回执。撤销当前读权后，与原键未命中的状态和响应体相同。 |
| 公共参加者无权独立提交 | `Fm15_outer_uow_competition_intent_proof_abort_retry_and_unknown`，通过。另一连接和已结束事务均被拒绝。缺真实业务原件时 Finalize 拒绝，外层提前 commit 得到 PostgreSQL 23503。 |
| 不完整旧资料进入 SUSPENDED 候选 | `Fm15_legacy_sources_recheck_exact_decision_and_keep_unknown_fields_in_suspended_candidates`，通过。原行空值保留，候选无已发布初版、无历史 Use。外账套的明确来源决定阻止本账套预览。 |

应付、应收、原生事务和旧资料用例见[验收测试](../../../../CP6.Tests/Erp/FinanceMasterUsePostgreSqlTests.cs)第 161、230、326、346 行。机器、工序和父部门并发用例见[来源门测试](../../../../CP6.Tests/Erp/FinanceProfessionalMasterPostgreSqlTests.cs)第 220 行。

## 下游采用合同与对外出口

1. 在受信任的账套登记中绑定租户、ledger、实际服务类型、consumer_owner、purpose、journal_prefix、result_contract 及适用的子账类型。服务实现 `IFinMasterUseConsumerV1.UseIntents`，必须从该服务已打开的业务 DbContext 取得。传入受信任的当前主体解析和业务原操作当前读权检查。登记或专业来源变更与业务采用走相同授权门。入口见 [消费者端口](../../../../CP6.Core/Services/Fin/FinMasterConsumerIntentsV1.cs) 第 9、18、24、43 行和 [参加入口](../../../../CP6.Core/Services/Fin/GlAccountWorkflowOwnerV1.Participation.cs) 第 38 行。
2. 业务 Owner 开启一次原生 PostgreSQL 事务。科目和税码支持 ReadCommitted 或 Serializable。中心和银行沿用 WP11-02/03 的 Serializable 来源快照要求，Join 在暂存前核验。按 IAM／账套与专业前置、FM_SCOPE S、需要的 BP 门、登记的机器／工序／部门来源、业务本地记录的顺序持有。财务维护写者取同域 X。中心同一批的来源按种类、ID 排序并逐行锁定。采用复读相同的账套、版本、控制、时间线、专业用途及来源。授权门和来源锁在外层提交或回滚时释放。参加者和公共控制器均无独立提交入口。[共同门](../../../../CP6.Core/Services/Fin/GlAccountScopeGateV1.cs)。[专业依赖](../../../../CP6.Core/Services/Fin/GlAccountWorkflowOwnerV1.Participation.cs) 第 152 行。
3. 构造 `FinMasterUseSubjectV1`，传完整 Scope（环境、租户、法人、账套、模式）、稳定 useKey、稳定 businessEffectKey、业务日期、三位币种、登记用途和 1–64 个有序项目。每项传唯一 itemKey、rootId、准确的五字段 expectedVersionRef、need 与专业字段。税须方向、辖区、类别。控制科目须登记的 subledger，有往来要求须实际 BP 采用原件。银行须准确供应商、受益人和当前 BP 原件。中心须能解析授权来源及父链。相同实际业务在重试时保持相同分批边界和行键。
4. 调用 `StageIntentAsync`，再用所返 intentRef 和完全相同的主体调用 `EnlistAsync`。按回执中的准确版本记业务，在同事务的业务 journal 保存真实业务对象及 `MasterUseReceipts`。逐批 `FinalizeAsync(intent,subject,receipt,operation,businessObject)`，最后由外层 Owner 唯一提交。Finalize 对照登记的 Owner/contract、原主体、当前真实 xid、实际对象和回执摘要。已提交重放返回 `Replayed=true`，只返回原结果，调用方不得再次写业务或 Finalize。接口见 [参加者](../../../../CP6.Core/Services/Fin/FinMasterUseParticipantV1.cs) 第 109、132、160、193 行。两个实际适配见 [应付](../../../../CP6.Core/Services/Fin/ApInvoiceService.cs) 第 14 行、[应收](../../../../CP6.Core/Services/Fin/ArInvoiceService.cs) 第 15 行及 [发票分批](../../../../CP6.Core/Services/Fin/GlAccountWorkflowOwnerV1.InvoiceUse.cs) 第 14 行。
5. `USE_INTENT_INVALID`、`CONSUMER_REGISTRATION_UNPROVEN`、`BUSINESS_EFFECT_REQUIRED`、`TAX_USE_DENIED` 等按 422 拒绝。不同原生事务、主体内容不匹配、准确版本变化、相同键不同输入或相同效果另键、最终原件未证，分别为 `DIFFERENT_OUTER_TRANSACTION`、`INTENT_SUBJECT_MISMATCH`、`VERSION_CHANGED`、`OPERATION_INPUT_CONFLICT`、`CONSUMER_RESULT_UNPROVEN`。登记不可见、不同租户或缺原件读权不得从恢复读取推断记录存在。确认回滚的 40001 整笔重试，耗尽返回 503 TECHNICAL_RETRY。提交结果未知保留原键／原体，只按原键查询。中心历史逐项复核冻结父链的当前对象读权，银行历史按冻结关系核验全部原往来单位的当前可见性。回执不能授权付款、过账、独立更正或下一次采用。
6. [HTTP 控制器](../../../../CP6.WebApi/Controllers/Fin/FrozenTaxInvoiceControllerV1.cs) 第 18、42、46 行。既有 `POST /api/fin/{ap|ar}/invoice/professional-drafts` 仅在当前账套登记对应 AP 或 AR 消费者后接收 `businessEffectKey`。未登记时出现该字段会返回原封闭 DTO 的 400，旧请求沿用原响应。既有 `GET …/commands/{operation}` 读取冻结税额。新增 `GET …/commands/{operation}/master-uses` 只回本税票的 HISTORY_ONLY、原准确版本和两个 false 许可标记。两种票共用 `VisibleInvoice` 和 `RequireInvoiceRead`，校验租户、当前账套、主体、菜单／动作、原件字段及实际业务对象。新读路由的不可读与缺失为同体 404。没有新增权限反射豁免。注册前原路由沿用旧取数、权限和响应，旧原件保持原字节且不会生成 Use 历史。
7. 科目原有 `POST …/templates/preview` 和 `POST …/commands` 的 import-template，沿用独立模板写权、scope revision、原 previewId 和原操作键。新预览记录原 SQL 行（含 xmin、空值及审计字段）的摘要与账套决定。已明确分配给同方案其他账套的旧科目从列表隐藏，按身份指定的预览返回 404。导入在 X 事务内复读。升级前不含完整来源的未执行旧预览须刷新，已提交的命令仍按原键读取。旧来源原件按租户／账套／来源分别保护。候选草稿有本次新建的技术标识。原行中的未知生效版本、专业批准、采用及账套决定均保持未知。独立发布后才会产生新的专业事实。[旧行与应用](../../../../CP6.Core/Services/Fin/GlAccountWorkflowOwnerV1.Templates.cs) 第 125、164 行。
8. 科目页面的草稿失效入口为切换账套／身份／权限、刷新、转到其他根、打开／关闭新建／修订／后继编辑器、修改科目及父级或币种、切换动作及原因／发布预览、打开／关闭模板、切换模板来源／日期／旧行选择和替换预览。一个同步深度监听在 store 统一使这些旧提交失效。只有原表单匹配才关闭。空白页按原成功回执重新打开准确的根，读取期间发生的后续编辑会保留。已知回滚可重用原键原体或解除后编辑换键。同一身份其他范围的记录不可查询，身份不同会移除旧恢复记录。拒绝原因经 i18n 展示。[恢复状态](../../../../cp6.web/src/auth/glAccountRecovery.ts) 第 25、33 行。专业资料页增加的入口是税票历史读取。更新票种或原键同步作废旧请求。当前请求、票种、会话读权和规范化 UUID 一致才接收结果或拒因。
9. 核对全部科目旧 writer。GlAccountController 的新增、修改、停用、模板导入经 [服务](../../../../CP6.Core/Services/Fin/GlAccountService.cs) 第 37、60、91、100 行已有的登记门。A3AccountSeed、FinCoaBackfillSeed 保留未登记科目方案的原种子逻辑。已登记方案的直接 INSERT／UPDATE／DELETE 和 TRUNCATE 均已有数据库保护。[已有迁移](../../../../CP6.Persistence.PostgreSql/Migrations/Core/20261119144500_GlAccountVersionWorkflowV1.cs) 第 227、241 行。新 [PostgreSQL 迁移](../../../../CP6.Persistence.PostgreSql/Migrations/Core/20261202080000_FinanceMasterUseV1.cs) 增加账套写水位、实际 xid 图和业务原件外键。直接持有版本与业务 journal 的 SELECT 及对应模式 USAGE 的角色取得历史表 SELECT。同一角色另有 journal INSERT 时才取得五张采用表 INSERT。采用方登录可继承该角色，退出后随之失权。运行登录对来源只读，精确来源固定函数采用限定模式和固定 search_path，PUBLIC 无调用权。

## 原始验收、证据来源与依赖方向

逐条核对 commercial-finance 目录与 FIN-MASTER-01 已接受原文（SHA-256 `fe3093133f8fa6ca73a051c558dfd3b6141235c5235bbf28f9f5dd132a9310a8`）全部 74,205 行，附录 C 含 390 条记录、239 组输入及预期，附录 D 含 156 条原 AC。固定交付清单将计划工作簿记为 PLANNED_NOT_CREATED，已用获接受的原文和逐项正文指纹核对。前卡累计 94 条 AC、69 个附录案例已验。下表采用业务不变量的实际执行证据，示例中固定的 DEMO GUID 和金额不充当本轮业务事实。SIMULATED 实测与真实环境切换分别登记。每条正文的原编号、位置、指纹和裁定见原件目录的 `original-reread.json` 与 `original-status.json`。

直接依赖边按原 task-definitions 复核。WP04-10、WP04-14 对应销售报价／草稿，WP07-03、WP07-04 对应采购询价／订单，WP11-11、12、14、18、26、35、39、52、60、62、66 分别对应本方银行、预算、总账、应付、应收、存货、成本、资产、财报、应收历史和 AP 参加底座，WP14-06、08、09 负责闭环、跨域恢复与旧写者演练。各 Owner 须按上述接口持有自己的外层效果并提交。表中带箭头表示通过在途依赖继续向后交付。建议补充卡为没有准确已立项 Owner 的验收归属，尚未建卡。

## 验证环境、源码树及结果

.NET SDK 10.0.404 Release，PostgreSQL 18.6，只监听回环，Node 20.19.0。使用卡内精简 PATH 和 Python 3.14.4。独立 C 盘源码快照包含根 Directory.Build.props。每棵树的 restore 和 test 共用其 artifacts-path。各次测试使用全新 permission-consumption 目录，后端全量端口 55478，原基线对照 55479，修正复验 55473。后端结束后依次执行前端验证。已有 Fin 纯逻辑测试使用其原有 EF InMemory 夹具。事务、竞争、前滚与最小登录验收均运行在 PostgreSQL。依赖锁记录中没有非可选依赖缺失或已安装版本差异。

后端全量候选 `c6cd4a43704d5ed87d448d14604ed10c7ff67d2e`，树 `b584b436684ba3b195cd1ed76792e1c55e9b71b0`。修正后的产品候选 `205ea7f8762723b4354eec7d1199d58ad9dba185`，树 `a00d5ca3d11c7974a38b66efba350af9af9f39c5`。原主线 `2edd93341bfacbf9b8fb9d2e87d31873b68cf9f2`，树 `03eab8d93363d8d916b3706a38ccaccf6ea5f44e`。初轮后端全量仅执行一次，修正涉及共享的原回执读权、旧科目范围、中心夹具及 Vue 发布恢复，受影响的方法和真实浏览器集中复验一次。其余成功结果复用原树，前端全量在修正树执行一次。比较依据为源码树及测试输入。[backend-filter.txt](<D:/CP6-test-artifacts/WP11-04/exec-20261202T073721Z/backend-filter.txt>) · [review-filter.txt](<D:/CP6-test-artifacts/WP11-04/exec-20261202T073721Z/review-filter.txt>) · [review-snapshot.json](<D:/CP6-test-artifacts/WP11-04/exec-20261202T073721Z/review-snapshot.json>)

| 范围 | 源码树前缀 | 总数 | 通过 | 失败 | 跳过 | 原件及 SHA-256 |
|---|---|---:|---:|---:|---:|---|
| 候选受影响后端全量 | b584b436684b | 172 | 166 | 6 | 0 | [final-backend.trx](<D:/CP6-test-artifacts/WP11-04/exec-20261202T073721Z/final-backend.trx>) · `a62823ce014efa3f369c722c3f77e582c89fcb1bd2ef3b8c43d38dbdf8249999` |
| 原基线一次对照 | 03eab8d93363 | 5 | 1 | 4 | 0 | [baseline-backend.trx](<D:/CP6-test-artifacts/WP11-04/exec-20261202T073721Z/baseline-backend.trx>) · `57a3d2150ab8a318298f976debac363d6e16e597d8fc5c3ec5168fefe46b8c22` |
| 修正后受影响组一次复验 | a00d5ca3d11c | 20 | 20 | 0 | 0 | [review-backend.trx](<D:/CP6-test-artifacts/WP11-04/exec-20261202T073721Z/review-backend.trx>) · `0a607e90b3464a2093dd31ae6a99d4d5e7c044990a56fd0613961e5e428b56a2` |
| 四个受影响 Vue 组件（4 个文件） | a00d5ca3d11c | 50 | 50 | 0 | 0 | [review-web-affected.json](<D:/CP6-test-artifacts/WP11-04/exec-20261202T073721Z/review-web-affected.json>) · `79ab76929c7903ae94eaa1fc1806589961a2c2a6560c333dcb11f12dfd39ee6a` |
| 前端全量（414 个文件） | a00d5ca3d11c | 3881 | 3878 | 3 | 0 | [review-web-full.json](<D:/CP6-test-artifacts/WP11-04/exec-20261202T073721Z/review-web-full.json>) · `fd65817fceb68235dd1ff3d774752490db81b1783993b31e92e58601c645b0f9` |
| 主线失败文件一次对照（3 个文件） | 03eab8d93363 | 11 | 8 | 3 | 0 | [baseline-web-failures.json](<D:/CP6-test-artifacts/WP11-04/exec-20261202T073721Z/baseline-web-failures.json>) · `7e945d57f34b8b2e63de5f3e087acd9bb4f8f26fb7feab575f175baad3d64597` |

后端失败逐项裁定如下。

| 候选全量失败方法 | 主线对照与最终处置 |
|---|---|
| `AdoptedOwnerReads_RequireIndependentQuery_WhileLegacyUnadoptedReadsRemainUnchanged` | 两棵树的完整断言相同，PRE_EXISTING。 |
| `EveryMutatingAction_IsGuarded_WithConventionalKeyOrExemption` | 两棵树的完整断言相同，PRE_EXISTING。 |
| `MesControllers_AreDiscovered` | 两棵树的完整断言相同，PRE_EXISTING。 |
| `EveryNonGetAction_IsGuarded_WithConventionalKey` | 两棵树的完整断言相同，PRE_EXISTING。 |
| `Gl_owner_browser_checks_actual_workflow_and_original_operation_recovery` | 主线 PASS，候选初轮刷新未重新打开已发布根。修正空白页按回执选择准确根，并以表单修订保护后来编辑。真实 Chrome 复验 PASS。 |
| `Fm15_machine_routing_and_parent_department_share_remain_held_until_outer_rollback` | 主线无此新增方法。初轮夹具只登记机器，缺工艺路线。改用包含真实机器和路线的既有授权目录。复验包括三处行锁和父部门撤权，PASS。 |

前端全量在 3 个文件复现失败。Vitest 登记 3 个失败断言，另有 1 个文件在加载时失败，未进入断言计数。

| 文件及失败用例 | 同条件主线对照 |
|---|---|
| main.spec.ts · permission preload at application startup does not issue protected requests from login with a stale authenticated marker | 主线与候选均失败。相同断言。 |
| main.spec.ts · permission preload at application startup retains preload on an authenticated workspace | 主线与候选均失败。相同断言。 |
| StockQcOwner.spec.ts · （测试文件加载） | 主线与候选均失败。两侧的 vue-i18n 模拟模块均缺少 createI18n，加载报错相同。 |
| SpaceHomeView.spec.ts · Space 首页语言包刷新 缓存立即显示，初始化仍拉取新增 Space 词条并刷新缓存 | 主线与候选均失败。相同断言。 |

类型检查 `vue-tsc --build --force` 与 Vite 生产构建退出码均为 0。受影响组件覆盖科目、专业资料、供应商银行和汇率页面。真实 Chrome 的初轮失败、基线和修正结果分别留档。[review-web-types.log](<D:/CP6-test-artifacts/WP11-04/exec-20261202T073721Z/review-web-types.log>) · [review-web-vite.log](<D:/CP6-test-artifacts/WP11-04/exec-20261202T073721Z/review-web-vite.log>) · [candidate-gl-browser-result.json](<D:/CP6-test-artifacts/WP11-04/exec-20261202T073721Z/candidate-gl-browser-result.json>) · [baseline-gl-browser-result.json](<D:/CP6-test-artifacts/WP11-04/exec-20261202T073721Z/baseline-gl-browser-result.json>) · [review-gl-browser-result.json](<D:/CP6-test-artifacts/WP11-04/exec-20261202T073721Z/review-gl-browser-result.json>)

前滚用例由既有最小来源读权登录开始，对照旧税票原响应、当前写入／函数权限、来源表无写权、PUBLIC 无调用权。旧资料试验另用同租户、同科目方案、不同账套的明确决定核验拒绝和原件保真。修正后的读权复核覆盖冻结的中心父链和银行关系参与方。付款侧完整业务提交仍交 AP 依赖边。[backend-validation.json](<D:/CP6-test-artifacts/WP11-04/exec-20261202T073721Z/backend-validation.json>) · [frontend-validation.json](<D:/CP6-test-artifacts/WP11-04/exec-20261202T073721Z/frontend-validation.json>)

在已核对实例归属的本轮隔离簇上用只读事务取回原生意图、证明、正文、最终绑定和真实业务 journal 字节。逐批从原字节重算 UseReceiptBody 摘要并与实际发票中的引用相等，同时核对版本行数。应付 64+1 两批均为 xid 7675，对应同一张 8827.00 的发票原件。另存应付恢复单批、应收单批及四条旧资料来源。抓取时三条根为 SUSPENDED，一条为 ENABLED。专门的旧行导入用例中，两条新候选仍为 SUSPENDED，时间线修订均为空。[native-originals.json](<D:/CP6-test-artifacts/WP11-04/exec-20261202T073721Z/native-originals.json>) · [review-finance/manifest.json](<D:/CP6-test-artifacts/WP11-04/exec-20261202T073721Z/review-finance/manifest.json>)

## 交付状态

产品差异相对基线共 24 个文件，含一项 PostgreSQL 前滚迁移。交付另含本报告。源码差异通过 git diff --check、规格和权限集中审查、凭据字面量检查及工作流核查。两端工作流无改动。完整统计及移交提交身份见最终只读回执。[review-stat.txt](<D:/CP6-test-artifacts/WP11-04/exec-20261202T073721Z/review-stat.txt>) · [source-review.json](<D:/CP6-test-artifacts/WP11-04/exec-20261202T073721Z/source-review.json>) · [handoff-stat.txt](<D:/CP6-test-artifacts/WP11-04/exec-20261202T073721Z/handoff-stat.txt>) · [handoff.json](<D:/CP6-test-artifacts/WP11-04/exec-20261202T073721Z/handoff.json>)

从席位登记到报告封存为 12,803 秒，含隔离环境准备与等待。C 盘本轮临时快照、编译输出、前端产物和隔离数据库已回收，检查时无本轮存活进程或端口监听。原始测试记录保存在 D:/CP6-test-artifacts/WP11-04/exec-20261202T073721Z。DEV-2 保留给 CP6-EXEC 和 `codex/wp11-04`，待总控独立复核。本地提交后核对工作区 clean，报告提交的完整 SHA／树、远端核对及最终时间另存 handoff.json。没有推送、创建 PR、合并、Actions、部署、真实库迁移或 finish。[cleanup.json](<D:/CP6-test-artifacts/WP11-04/exec-20261202T073721Z/cleanup.json>)

## 同 PR 台账与远端生效

总控已将产品候选 `ed8e1d30b1798b42fee4b314dd70d673f1372906` 推送至 `codex/wp11-04`，创建 [Draft PR #1365](https://github.com/GTX537/CP6/pull/1365) 并登记 DEV-2。执行侧 R2 复验树为 `089a178f1803610ff815ee1846eab0b454c179bf`，候选树为 `bd1ad0f484893c4e7998574ae8aa055535026b7b`，差异只有本交付报告。开工基线及本轮核对的远端 main 均为 `2edd93341bfacbf9b8fb9d2e87d31873b68cf9f2`。PR #1365 合入受保护的 main 后，须核实远端同时包含产品候选与本次台账提交，届时本登记生效。实际远端合并 SHA 以总控回执为准。

按总控裁决由各直接下游卡采用本卡进程内 FM15 提供者合同，并按各卡职责接入或联验真实消费者的外层事务、采用与业务效果。适用卡为 WP04-10、WP04-14、WP07-03、WP07-04、WP11-11、WP11-12、WP11-14、WP11-18、WP11-26、WP11-35、WP11-39、WP11-52、WP11-60、WP11-62、WP11-66、WP14-06、WP14-08、WP14-09。

### 总控三轮复核

| 轮次 | 结论 | 复核结果 | 原件 |
|---|---|---|---|
| 初轮 | FAIL | 未登记 AP 接纳扩展字段并落票。仅有版本读权的角色取得新表 SELECT。专业资料页迟到 404 覆盖新键结果，大写 UUID 丢回执。 | [总控回执](<D:/CP6-test-artifacts/WP11-04/coord-verify-20261202T110338Z/RECEIPT.md>)、[结果原件](<D:/CP6-test-artifacts/WP11-04/coord-verify-20261202T110338Z/results.json>) |
| R1 | FAIL | 迁移展开继承的有效权限并直接授给成员，撤销业务读组成员资格后仍能读四张新表。未登记 AP 和专业资料页回归通过。 | [总控回执](<D:/CP6-test-artifacts/WP11-04/coord-verify-r1-20261202T123941Z/RECEIPT.md>)、[结果原件](<D:/CP6-test-artifacts/WP11-04/coord-verify-r1-20261202T123941Z/results.json>) |
| R2 | PASS | 隔离 PostgreSQL 84/84，零失败、零跳过。迁移前后旧请求、业务原结果和冻结税行摘要 3/3 相同。撤组后九张新表残余可读 0。 | [总控回执](<D:/CP6-test-artifacts/WP11-04/coord-verify-r2-20261202T145604Z/RECEIPT.md>)、[结果原件](<D:/CP6-test-artifacts/WP11-04/coord-verify-r2-20261202T145604Z/results.json>) |

执行侧后端受影响范围和 Vitest 全量各执行一次，R1、R2 返工均使用定向验证。各轮原件与复用边界见上文。

### 有效时间与预算

初版 12,831 秒取 handoff.json 的 elapsedSeconds。R1 以 resume.json 的 updated_at 2026-12-02T11:48:26.666006Z 至 handoff-r1.json 的 checkedUtc 2026-12-02T12:33:36.666080Z，按整秒为 2,710 秒。R2 取 handoff-r2.json 的 elapsedSecondsFromR2Resume，为 4,113 秒。累计 19,654 秒，含执行侧本地验证，轮间等待、总控独立复核和台账登记用时未计。L 卡预算 28,800 秒，余 9,146 秒，强制拆分线 43,200 秒，新增拆分 0。 [初版交接](<D:/CP6-test-artifacts/WP11-04/exec-20261202T073721Z/handoff.json>) · [R1 恢复登记](<D:/CP6-test-artifacts/WP11-04/exec-20261202T114812Z-r1/resume.json>) · [R1 交接](<D:/CP6-test-artifacts/WP11-04/exec-20261202T114812Z-r1/handoff-r1.json>) · [R2 交接](<D:/CP6-test-artifacts/WP11-04/exec-20261202T134243Z-r2/handoff-r2.json>)

### FIN-MASTER-01 剩余缺口归属

本卡登记 DONE 后，目标继续开放。原 AC 通过 110/156，附录 C 通过 77/239，必需修订运行场景 0。按总控 R1 裁决登记以下五行。四类建议补充卡由总控记入治理待办，补充卡立卡后改挂。 [总控 R1 裁决原件](<D:/CP6-test-artifacts/WP11-04/WP11-04-LEDGER-R1-DECISION-CARD-20261202.md>)

| 主归属 | 原 AC | 附录 C | 逐项承接与暂挂范围 |
|---|---:|---:|---|
| WP14-08 | 22 | 49 | 合计 22 条原 AC／49 个附录 C。跨域撤权、Unknown、迟到、接管与恢复专项。19 条原 AC／46 个附录 C（原 AC AC-EV-28、AC-EV-29、AC-EV-30、AC-SEC-04、AC-SEC-06、AC-SEC-11、AC-SEC-12、AC-R1-03、AC-R1-06、AC-R1-07、AC-R1-08、AC-R1-09、AC-R1-14、AC-R1-15、AC-R1-16、AC-R1-17、AC-R1-20、AC-R1-22、AC-R1-24，附录 C RC01、RC02、RC03、BPR02、BPR03、BPR04、BPR05、BPR06、BPR07、BPR08W、BPR08、BK20W1、BK20、BK20W2L、BK20W2、BK21、BK20W3、BK22、BK23、BPR09、BPR10、Q01、Q01C、Q02、Q02C、Q03、Q04、Q05、Q06、Q06R、Q07、Q07C、QR01、Q08、QR01B、Q09、BK08、BK09、EX01、EX02、EX03、QR02、QR03、PR01、PR02、PR05）。建议新补充卡「Main FIN-MASTER 字段披露与安全定位」暂挂 WP14-08，3 条原 AC／3 个附录 C（原 AC AC-SEC-02、AC-R1-21、AC-R1-23，附录 C PR03A、PR03、PR06）。补充卡立卡后改挂。 |
| WP11-39 | 4 | 35 | 合计 4 条原 AC／35 个附录 C。制造成本费率与标准 Basis 的 FM15 同事务采用。3 条原 AC／26 个附录 C（原 AC AC-CC-11、AC-CC-13、AC-R1-19，附录 C CD01、CD02、CD3W1、CD03、CD3W2L、CD3W2、CD04、CD3W3、CD05、CD06、CC01、CC02、CC3W1、CC03、CC3W2L、CC3W2、CC04、CC3W3、CC05、CC06、CC07P、CC07、CC07C、NG04P、NG04、IR06）。建议新补充卡「Main FIN-MASTER 专业发布原件验收」的设备成本中心部分与 AC-LEG-12 暂挂 WP11-39，1 条原 AC／9 个附录 C（原 AC AC-LEG-12，附录 C CM01、CM02、CM3W1、CM03、CM3W2L、CM3W2、CM04、CM3W3、CM05）。补充卡立卡后改挂。AC-LEG-12 是 WP14-10 的开工前置。保留 WP11-02 的旧建税码 400 前置写入非阻塞建议。 |
| WP11-20 | 6 | 33 | 合计 6 条原 AC／33 个附录 C。应付转账准备、批准与真实出款的 FM15 同事务采用。WP11-66 提供应付参加底座，由 WP11-20 接续业务验收，2 条原 AC／17 个附录 C（原 AC AC-BK-18、AC-BK-19，附录 C BK01、BK02、BK02W、BK02R、BK3W1、BK03、BK3W2L、BK3W2、BK04、BK3W3、BK05、BK06、BK07P、BK07、BK07C、NG03P、NG03）。建议新补充卡「Main ERP 与 FIN-MASTER 付款银行映射联验」暂挂 WP11-20，2 条原 AC／0 个附录 C（原 AC AC-SEC-10、AC-R2-06）。补充卡立卡后改挂。建议新补充卡「Main MAIN-BP 与财务银行引用联验」暂挂 WP11-20，2 条原 AC／3 个附录 C（原 AC AC-BK-16、AC-BK-17，附录 C BP01、BP02、BP03）。补充卡立卡后改挂。建议新补充卡「Main FIN-MASTER 专业发布原件验收」的银行部分暂挂 WP11-20，0 条原 AC／13 个附录 C（附录 C BR01、BR02、BR03W、BR03、BK40W1、BK40、BK40W2L、BK40W2、BK41、BK40W3、BK42、BK43、BR04）。补充卡立卡后改挂。 |
| WP11-18 | 9 | 44 | 合计 9 条原 AC／44 个附录 C。其余下游消费者的 FM15 同事务采用由 WP11-18 负责本行归属，按 DELIVERY 由各卡接续。WP11-18 2 条原 AC／23 个附录 C（原 AC AC-LEG-06、AC-R1-30，附录 C TX01、TX02、TX3W1、TX03、TX3W2L、TX3W2、TX04、TX3W3、TX05、TX06、TX08W、TX08、TX9W1、TX09、TX9W2L、TX9W2、TX10、TX9W3、TX11、TX12、TX13、NG02P、NG02）。WP11-14 3 条原 AC／21 个附录 C（原 AC AC-GL-17、AC-GL-18、AC-LEG-08，附录 C GP01、GP02、GP3W1、GP03、GP3W2L、GP3W2、GP04、GP3W3、GP05、GP06、GL07P、GL07、GL07C、EV01、EV02P、EV02、EV03、EV04、EV07P、EV07、EV07C）。WP11-66 1 条原 AC／0 个附录 C（原 AC AC-LEG-07）。WP11-11 1 条原 AC／0 个附录 C（原 AC AC-BK-15）。WP11-60 1 条原 AC／0 个附录 C（原 AC AC-LEG-09）。WP07-04 1 条原 AC／0 个附录 C（原 AC AC-TX-12）。AC-LEG-06 计入 WP11-18，WP11-26 联验应收侧。AC-R1-30 计入 WP11-18，WP11-66、WP11-39 分别联验应付参加底座及制造成本侧。两项联合出口均只计一次。 |
| WP14-09 | 5 | 1 | 合计 5 条原 AC／1 个附录 C。PostgreSQL 旧写者兼容、迁移与回退演练，并接续真实数据迁移、环境切换、PrimaryWriter 启用。5 条原 AC／1 个附录 C（原 AC AC-SEC-05、AC-LEG-01、AC-LEG-02、AC-LEG-10、AC-LEG-11，附录 C LG01）。WP14-10 接续发布候选交接，交接单列，原验收编号无独立条目，计数为 0。 |
| 合计 | 46 | 162 | 上述原编号均维持 NOT_RUN。 |

## 原 AC 和附录 C 逐项出口

156 条原 AC 中，前卡已验 94 条，本轮实测 16 条，待接续 46 条。239 个附录 C 案例中，前卡已验 69 个，本轮实测 8 个，待接续 162 个。正式卡号已对照基线台账，所有待接续卡均未完成。[dependencies.json](<D:/CP6-test-artifacts/WP11-04/exec-20261202T073721Z/dependencies.json>) · [original-reread.json](<D:/CP6-test-artifacts/WP11-04/exec-20261202T073721Z/original-reread.json>) · [original-status.json](<D:/CP6-test-artifacts/WP11-04/exec-20261202T073721Z/original-status.json>)

| 原编号 | 原要求 | 裁定 | 证据或未完成依赖边及理由 |
|---|---|---|---|
| AC-GL-01 | 空白页面首次打开新增。独立Options/父选项取得合法Scope与scheme，不能依赖付款页先打开 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-GL-02 | 创建标准科目草稿。全部14旧字段有保留/衍生/专用动作映射，Root先SUSPENDED | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-GL-03 | 同Scope同Code第二个不同内容创建。CODE_CONFLICT，原Root不变 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-GL-04 | 跨法人/账套同Code但无当前Scope证明。LEDGER_CONTEXT_UNPROVEN，不落错误法人；合法各Scope唯一域独立 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-GL-05 | 父为自身或构成环。PARENT_CYCLE且零图写 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-GL-06 | 有效区间中途父从GROUP变POSTABLE。整区间扫描拒CHILD_INTERVAL_CONFLICT，非只验fromDate | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-GL-07 | 父链超过32层。DEPENDENCY_LIMIT，不能截断尾部当合法 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-GL-08 | 同scheme/role已有有效其他Root。完整域预览不可应用ROLE_INTERVAL_CONFLICT | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-GL-09 | 自动Role查0项或多项。分别NOT_CONFIGURED/UNPROVEN，无首资产兜底 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-GL-10 | 非POSTABLE新采用。拒绝，不能直接记GROUP | 本轮实测 | GL 图用例在已暂存的真实同事务意图上验证 GROUP、手工控制科目、自动子账不匹配和缺 BP 证明。准确登记 AR 的自动采用成功，测试外层最后回滚。 |
| AC-GL-11 | 控制科目手工采用。拒绝；自动采用还须注册subledger匹配 | 本轮实测 | GL 图用例在已暂存的真实同事务意图上验证 GROUP、手工控制科目、自动子账不匹配和缺 BP 证明。准确登记 AR 的自动采用成功，测试外层最后回滚。 |
| AC-GL-12 | RequirePartner=true但只有非空字符串。缺真实BP资格拒绝，不造UseReceipt | 本轮实测 | GL 图用例在已暂存的真实同事务意图上验证 GROUP、手工控制科目、自动子账不匹配和缺 BP 证明。准确登记 AR 的自动采用成功，测试外层最后回滚。 |
| AC-GL-13 | SINGLE币种不同或BASE_ONLY不合本位币。CURRENCY_MISMATCH，不能将null补JPY | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-GL-14 | 专业批准contra-account组合。只按精确批准组合，不硬编码Type天然方向 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-GL-15 | 模板含缺父/重复code/无权字段。全批零草稿，不创建一半 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-GL-16 | 模板preview成功后Scope变。FM20拒STALE，不直接导入active | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-GL-17 | 停用后新GL普通采用。DENIED；原GL07Receipt不变 | 待接续 | WP11-14。凭证 Owner 需在手工草稿与历史更正上交付自己的提交原件。税票的暂停、退休、重放不替代凭证结果。 |
| AC-GL-18 | 历史红冲引用停用科目。只回准确HISTORY_ONLY，FIN-GL独立更正守卫 | 待接续 | WP11-14。凭证 Owner 需在手工草稿与历史更正上交付自己的提交原件。税票的暂停、退休、重放不替代凭证结果。 |
| AC-TX-01 | 新建税码表单。不默认Rate/Direction/Recoverable/法域，显式专业选择 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-TX-02 | 比例0.100000。存六位字符串，显示10%，不存百分整数10 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-TX-03 | 负率/科学计数/超decimal(9,6)。INVALID_INPUT，不静默截断四舍五入 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-TX-04 | 税码Direction=0或缺失。封闭枚举拒绝，不按采购页面猜INPUT | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-TX-05 | OUTPUT可抵扣true。组合拒绝，输入税设置不移作销项 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-TX-06 | 政策不含率或适用组合。不得批准/发布；技术精度域不等职业许可 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-TX-07 | 明确有证0率。可选合法零税版本，区别未配置/未知 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-TX-08 | TaxId不存在。拒MASTER_NOT_CONFIGURED_NO_ZERO_FALLBACK | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-TX-09 | 新AP用途与方向/法域不匹配。拒准确字段，不自动换税码 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-TX-10 | 更改Rate后有限区间发布。完整时间线左旧/中新/右旧三段 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-TX-11 | 查询替换结束后的日期。回原v1而非MAX(sequence) | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-TX-12 | 新版本发布后旧AP/PO原金额。原Owner结果/原税率Ref保持，不由FM重算 | 待接续 | WP07-04。本轮留存应付票原金额。采购订单也要冻结并与后继税率逐笔对账。 |
| AC-TX-13 | 政策撤销或读取离线。当前DENY/UNKNOWN，不能把缺项归零 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-TX-14 | includeInactive=false列表后用停用Id直调。仍最终拒绝，UI过滤不代守卫 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-BK-01 | 把旧BankAccount当供应商受益资料。明确NOT_THIS_KIND，保自身GlAccountId语义 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。原本方账户前滚后保留 GlAccountId，经银行详情明确返回 NOT_THIS_KIND。 |
| AC-BK-02 | 供应商银行请求含GlAccountId。封闭DTO拒UNKNOWN_FIELD，不生成资金映射 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。真实 HTTP 封闭请求拒绝 GlAccountId、租户、创建者、外来 Id 及批准字段。 |
| AC-BK-03 | Root供应商与实际Payee不同。完整Supplier→AP→Schedule→Payee链精确成立 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。真实 BP 付款链切换前拒绝错误终点，切换后新受益人可核验发布；根供应商变更被拒。 |
| AC-BK-04 | 只有SupplierId但真实链终点不同。BP_PAYEE_CHAIN_MISMATCH | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。真实 BP 付款链切换前拒绝错误终点，切换后新受益人可核验发布；根供应商变更被拒。 |
| AC-BK-05 | 新Secret首次保存。只生成未核验草稿，验证列表空 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。首次保存核验列表为空，KEEP 附独立 FILE 原件后发布；更换同遮罩的秘密时原核验失效，旧密文逐字保留。 |
| AC-BK-06 | 原Owner核验已保存Secret承诺。KEEP附准确证据新v2，然后送审，不含未来Ref循环 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。首次保存核验列表为空，KEEP 附独立 FILE 原件后发布；更换同遮罩的秘密时原核验失效，旧密文逐字保留。 |
| AC-BK-07 | REPLACE新银行号还带旧verificationRef。清空核验并阻发布，旧核验不能挪用 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。首次保存核验列表为空，KEEP 附独立 FILE 原件后发布；更换同遮罩的秘密时原核验失效，旧密文逐字保留。 |
| AC-BK-08 | 同masked值但SecretRef不同。按真实秘密承诺/版本比较，不认同账户 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。首次保存核验列表为空，KEEP 附独立 FILE 原件后发布；更换同遮罩的秘密时原核验失效，旧密文逐字保留。 |
| AC-BK-09 | 审批人无secret.reveal。不能盲审BANK_REVIEW_DISCLOSURE_REQUIRED | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。审核人撤 BankSecret 读权后无法批准；无权揭示与必需审计故障均不回账号，揭示响应 no-store。 |
| AC-BK-10 | 人类普通历史/详情读取。SecretRef/承诺/核验证据按当前字段权REDACTED | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。核验字段撤权使状态呈受限并隐藏原件选择，历史和当前版本均从安全投影读取。 |
| AC-BK-11 | 无揭示权调用Reveal。WITHHELD，无原账号响应 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。审核人撤 BankSecret 读权后无法批准；无权揭示与必需审计故障均不回账号，揭示响应 no-store。 |
| AC-BK-12 | 有揭示权但RevealAudit存储失败。不披露明文，no-store响应不降级 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。审核人撤 BankSecret 读权后无法批准；无权揭示与必需审计故障均不回账号，揭示响应 no-store。 |
| AC-BK-13 | KEEP而界面值masked/null。保原Secret，不写空，不将mask当帐号 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。首次保存核验列表为空，KEEP 附独立 FILE 原件后发布；更换同遮罩的秘密时原核验失效，旧密文逐字保留。 |
| AC-BK-14 | LOCAL无规则或IBAN校验失败。可保未完草稿，不能送审；格式正确不等归属 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。缺 LOCAL 规则、错误 IBAN 校验位及 BIC 国家不符均不能核验；正确格式还须独立人员和准确 FILE 证据。 |
| AC-BK-15 | 非本册RECEIPT_BANK/CREDIT_MASTER。去准确Owner或UNPROVEN，不授新维护权 | 待接续 | WP11-11。本方收款银行配置和供应商付款银行须在资金 Owner 的真实入口区分。信用主数据还需其所属 Owner。 |
| AC-BK-16 | BP冻结请求缺可信boundBpId。UNPROVEN，不增加body字段猜主体 | 待接续 | 建议新补充卡（Main MAIN-BP 与财务银行引用联验）。冻结 BP 请求、可信 boundBpId 和跨 Owner 原响应属于 BP 消费桥，当前直接财务依赖边未承担完整的 BP 侧验收。 |
| AC-BK-17 | BP NEW_TRADE基础银行引用。当前完整字段返回，非PaymentAuthorization | 待接续 | 建议新补充卡（Main MAIN-BP 与财务银行引用联验）。冻结 BP 请求、可信 boundBpId 和跨 Owner 原响应属于 BP 消费桥，当前直接财务依赖边未承担完整的 BP 侧验收。 |
| AC-BK-18 | 银行当前启用但实际付款尚未发生。UseReceipt.isPaymentAuthorization=false；本册不发转款 | 待接续 | WP11-66 → WP11-20。付款准备需准确供应商与受益人、BP 原件、银行核验撤销及真实付款准备结果。由 AP 参加底座传至转账 Owner。 |
| AC-BK-19 | 专业银行核验撤销。当前新采用拒；历史版本和原付款准备不改 | 待接续 | WP11-66 → WP11-20。付款准备需准确供应商与受益人、BP 原件、银行核验撤销及真实付款准备结果。由 AP 参加底座传至转账 Owner。 |
| AC-BK-20 | 银行Root试图换supplierBpId。稳定身份拒，必要另新Root，不覆盖历史 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。真实 BP 付款链切换前拒绝错误终点，切换后新受益人可核验发布；根供应商变更被拒。 |
| AC-CC-01 | 成本中心空白页新建。有独立Options/字段/父及源选择，不拿Budget lookup冒维护 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-CC-02 | Type默认0或错误值。枚举拒，保原值于Legacy历史 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-CC-03 | Machine中心无真实MachineRef。草稿未证，不能批准/发布/新采用 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-CC-04 | Department无OrganizationRef或Process无ProcessRef。缺对应Owner身份阻有效采用，不模糊名称匹配 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-CC-05 | 跨Scope/自指/环父链。拒绝，不挂外法人中心 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-CC-06 | Machine节点新增子中心。类型结构拒绝 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-CC-07 | 同Machine两个Root有效区间重叠。MACHINE_INTERVAL_CONFLICT，完整候选不可应用 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-CC-08 | 显式CostCenterId。与Machine推导同样最终当前核验 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-CC-09 | Machine来源离线/不完整。UNPROVEN，不用缓存active或first行 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-CC-10 | Budget导入按Code存在但停用。新采用拒，不自动清成null维度 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-CC-11 | 暂停父中心。子新采用循父链拒；旧成本结果仍可读 | 待接续 | WP11-39。本卡验证真实机器与祖先来源锁，制造成本 Owner 仍须保存成本效果，验证缺门、新采用及原历史更正的整笔结果。 |
| AC-CC-12 | 恢复中心但机器已有冲突。必须重核当前完整唯一域，旧Decision不能覆盖新冲突 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-CC-13 | 退休中心。关闭未来投影不删原Role/Use历史；原Owner更正另处理 | 待接续 | WP11-39。本卡验证真实机器与祖先来源锁，制造成本 Owner 仍须保存成本效果，验证缺门、新采用及原历史更正的整笔结果。 |
| AC-CC-14 | 旧LinkMachineId只有裸串。标UNPROVEN，不自动合成Owner/version/digest | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-EV-01 | DRAFT修订。新Version/ProposalRevision，旧body/hash不变 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-EV-02 | SUBMITTED上直接改内容。拒绝，先撤回再开合法新草稿 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-EV-03 | 已RELEASED开后继。OPEN_SUCCESSOR新ProposalId，旧终态不改 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-EV-04 | 两个并发OPEN_SUCCESSOR。Scope X+ActiveProposalCAS至多一成功 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-EV-05 | maker同真实principal批准自己内容。MAKER_CANNOT_REVIEW，即使拥有review动作权 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-EV-06 | 审批后内容变或撤回后旧审批晚到。精确subject/revision拒STALE，无恢复APPROVED | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-EV-07 | 只批准未发布。Root仍不可新采用 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-EV-08 | 首次合法发布。Release/完整Timeline/Root启用/Command同commit | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-EV-09 | 替换区间零长度/逆序/过去日期。拒绝；日期边界按ledger业务日 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-EV-10 | 有限区间替换。旧余段保留、无重叠；to排除 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-EV-11 | 空洞日期。NO_EFFECTIVE_VERSION，不填最新版本 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-EV-12 | 发布预览后头/来源/日期变。STALE，真实新preview后才能新意图 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-EV-13 | 同preview换新command。PREVIEW_ALREADY_USED，不能重复Release | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-EV-14 | 暂停与新采用，暂停先X。新采用DENIED，零UseReceipt | 本轮实测 | 应付实际业务接口和原生参加者用例覆盖准确意图、授权、唯一提交、原键重放及新效果拒绝。64+1、暂停和退休的行数与原回执在隔离 PostgreSQL 实测。 |
| AC-EV-15 | 采用先S并提交，再暂停。真实原Receipt保留，后续新effect仍拒 | 本轮实测 | 应付实际业务接口和原生参加者用例覆盖准确意图、授权、唯一提交、原键重放及新效果拒绝。64+1、暂停和退休的行数与原回执在隔离 PostgreSQL 实测。 |
| AC-EV-16 | 相同useKey原成功重放。回原Receipt，不受新写能力重判 | 本轮实测 | 应付实际业务接口和原生参加者用例覆盖准确意图、授权、唯一提交、原键重放及新效果拒绝。64+1、暂停和退休的行数与原回执在隔离 PostgreSQL 实测。 |
| AC-EV-17 | 同useKey不同payload或换useKey同effect。冲突；不生第二个效果采用 | 本轮实测 | 应付实际业务接口和原生参加者用例覆盖准确意图、授权、唯一提交、原键重放及新效果拒绝。64+1、暂停和退休的行数与原回执在隔离 PostgreSQL 实测。 |
| AC-EV-18 | consumer只有共用DbContext没有外层DBTx。OWNER_PARTICIPANT_UNPROVEN | 本轮实测 | 外层 UoW 组合用例逐一替换同意图的日期、币种、项目，区分同上下文无事务、另一连接及已结束事务。原生句柄和数据库 xid 均核对。 |
| AC-EV-19 | 真实消费者外层Uow。Intent先存→Use→最终结果→单commit；失败全回滚 | 本轮实测 | 应付实际业务接口和原生参加者用例覆盖准确意图、授权、唯一提交、原键重放及新效果拒绝。64+1、暂停和退休的行数与原回执在隔离 PostgreSQL 实测。 |
| AC-EV-20 | 恢复采用原首次审批而非RESTORE Decision。拒绝，不直接IsActive=true | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-EV-21 | 合法RESTORE Decision匹配当前Timeline/Control。恢复推进control/scope，原Release不改 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-EV-22 | 退休后恢复。终态拒绝，不重用旧Root/code | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-EV-23 | 专业服务离线时紧急暂停。可按当前IAM/Scope成功，专业服务不阻紧急阻用 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-EV-24 | 原命令提交成功但响应丢失。OUTCOME_UNKNOWN后原键查真实Receipt | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-EV-25 | 有历史读权而无release权查原命令。安全回原，不重执新release | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-EV-26 | 当前历史披露权也撤销。RECEIPT_WITHHELD，原Receipt未删除 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-EV-27 | 查询NOT_OBSERVED。不是永久无效果，只原键/原body恢复 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-EV-28 | Q1旧allow迟于Q2新UNKNOWN。generation/head/frontier拒安装，仅history | 待接续 | WP14-08。与真实 BP、IAM、财务 Owner 组合验证该行的会话、读键、来源水位或工作者接管。保留各方原件和原响应，逐项比对原行。 |
| AC-EV-29 | 页面刷新或worker重启。持久QueryHead仍UNKNOWN；旧epoch不写当前 | 待接续 | WP14-08。与真实 BP、IAM、财务 Owner 组合验证该行的会话、读键、来源水位或工作者接管。保留各方原件和原响应，逐项比对原行。 |
| AC-EV-30 | 真正新当前源cut恢复。新readKey、完整Owner集合、rev3后ALLOW；不复用旧cut | 待接续 | WP14-08。与真实 BP、IAM、财务 Owner 组合验证该行的会话、读键、来源水位或工作者接管。保留各方原件和原响应，逐项比对原行。 |
| AC-SEC-01 | 客户端传Tenant/Creator/Id/审批状态。封闭DTO拒，多租户来源可信Context | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。真实 HTTP 封闭请求拒绝 GlAccountId、租户、创建者、外来 Id 及批准字段。 |
| AC-SEC-02 | 相同Code冲突目标隐藏。安全DUPLICATE_REQUIRES_AUTHORIZED_REVIEW不泄root/name | 待接续 | 建议新补充卡（Main FIN-MASTER 字段披露与安全定位）。Main FIN-MASTER 的 FM05 隐藏目标编码冲突需安全拒绝。旧 writer 绑定和下游付款准备均不拥有这个创建入口。 |
| AC-SEC-03 | 无权银行字段显示。REDACTED不同于EMPTY，不回写clear | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。编辑页区分受限与待核验，KEEP 保存后回读原核验身份。 |
| AC-SEC-04 | 历史安全locator读取。当前字段权限仍生效，遮罩响应无原ref/hash | 待接续 | WP14-08。在 BK08→BK09→EX03 的真实 IAM/财务撤权链核对历史 locator 的当前字段投影、引用及散列。 |
| AC-SEC-05 | 原Role/代码索引与新Scope不同。准确LegacyAdapter带Scope，不跨ledger FirstOrDefault | 待接续 | WP14-09。本轮核对科目原行及范围决定变动，四表字段清点、源行变动、单写者证明及其他旧资料由迁移回退演练逐件验收。 |
| AC-SEC-06 | 导出完整固定有权集合。完整manifest与稳定排序，max10000，不反射实体 | 待接续 | WP14-08。以 EX01 的完整有权集合和稳定顺序作为 EX03 重复页撤权的基准，逐项校验 10000 上限及原 manifest。 |
| AC-SEC-07 | 导出银行数据。只masked，CSV公式转义不改内部原值 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。真实导出只含遮罩、单元格公式转义；旧票撤权拒重复页，版本变化拒混用。 |
| AC-SEC-08 | 导出时当前撤权。后续/重复page拒且无body | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。真实导出只含遮罩、单元格公式转义；旧票撤权拒重复页，版本变化拒混用。 |
| AC-SEC-09 | 导出snapshot水位变化。STALE，显式新start，不混两个快照 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。真实导出只含遮罩、单元格公式转义；旧票撤权拒重复页，版本变化拒混用。 |
| AC-SEC-10 | BP一次批量漏项/重复/混Scope。整体UNPROVEN/拒，不虚构guardRevision | 待接续 | 建议新补充卡（Main ERP 与 FIN-MASTER 付款银行映射联验）。FM27 的 BP FinanceReference 批量读桥上限 200，须逐请求验唯一响应及原 Scope。WP11-04 的 FM15 每批 64 属另一合同，BP 读桥 WP11-65 已 DONE。 |
| AC-SEC-11 | REAL收到DEMO Secret或Owner证明。模式/路由拒绝，演示证据不能上生产 | 待接续 | WP14-08。按原例在跨域真实主体、字段披露、模式、定位、撤权或传输丢失链保留前后原件。本轮发票读权及 404 证明只覆盖税票入口。 |
| AC-SEC-12 | 签名/hash存在但源Owner不可解析。UNPROVEN，不把摘要当信任/专业批准 | 待接续 | WP14-08。按原例在跨域真实主体、字段披露、模式、定位、撤权或传输丢失链保留前后原件。本轮发票读权及 404 证明只覆盖税票入口。 |
| AC-LEG-01 | 旧四表全部自有/共同字段。33+6项逐字段保留/适配/历史处置有据 | 待接续 | WP14-09。本轮核对科目原行及范围决定变动，四表字段清点、源行变动、单写者证明及其他旧资料由迁移回退演练逐件验收。 |
| AC-LEG-02 | 旧Tenant继承与过时注释冲突。以真实BaseTenantEntity/EF为准，不能说没有Tenant | 待接续 | WP14-09。本轮核对科目原行及范围决定变动，四表字段清点、源行变动、单写者证明及其他旧资料由迁移回退演练逐件验收。 |
| AC-LEG-03 | 缺旧法人/账套/日期。UNPROVEN，保原原值，不补默认地区/JPY/批准 | 本轮实测 | 无权威绑定时保全旧科目原行和缺失币种，候选无来源决定、无生效时间线、无采用。独立来源决定只对应准确账套和行摘要。 |
| AC-LEG-04 | 旧本方账户与供应商账户。不混Owner/身份；LG01不能Binding新供应商 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。原本方账户前滚后保留 GlAccountId，经银行详情明确返回 NOT_THIS_KIND。 |
| AC-LEG-05 | 旧GL seed/import仍能直接写。O-FM-03不闭合，只阻相应真实开启 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-LEG-06 | 旧AP/AR未知税回零路径。消费适配未证，不能声称新守卫已部署 | 待接续 | WP11-18／WP11-26。登记的专业应付／应收草稿已验。两个业务 Owner 的旧收票与计费路径须各自证明未知税、事务和采用。 |
| AC-LEG-07 | 旧Payment/AP内层已保存。需要真实外层事务证明，不凭DbContext假原子 | 待接续 | WP11-66。应付票草稿已有外层事务证据。付款侧旧内层保存及完整预算参加须在 AP 支付底座重验。 |
| AC-LEG-08 | 旧Reverse直接Posted。历史更正采用单列，不能声称全部writer已接门 | 待接续 | WP11-14。凭证 Owner 需在手工草稿与历史更正上交付自己的提交原件。税票的暂停、退休、重放不替代凭证结果。 |
| AC-LEG-09 | 旧报表读当前Type/NormalSide。标历史适配未证，缺版本不跳过异常行 | 待接续 | WP11-60。财报 Owner 负责按历史类型与余额方向读取并披露缺失版本。 |
| AC-LEG-10 | Legacy snapshot检查后原行变化。FM25原row/hash复核拒STALE，零绑定 | 待接续 | WP14-09。本轮核对科目原行及范围决定变动，四表字段清点、源行变动、单写者证明及其他旧资料由迁移回退演练逐件验收。 |
| AC-LEG-11 | Legacy绑定无单writer/Scope证明。ADOPTION_GATE_UNPROVEN，不推历史专业批准 | 待接续 | WP14-09。本轮核对科目原行及范围决定变动，四表字段清点、源行变动、单写者证明及其他旧资料由迁移回退演练逐件验收。 |
| AC-LEG-12 | 本候选静态检查与分数。业务全部NOT_RUN；作者无自PASS/接受/Main增量 | 待接续 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收）。由总控独立复核冻结 R3 候选的原评分、静态证据及业务 NOT_RUN。WP14-10 的开工条件已要求原验收通过，不能倒挂终验。 |
| AC-R1-01 | 保存后无Release草稿刷新。FM28返回真实ProposalId/revision/控制头，不从SourceRef猜 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。新建后从列表和详情读取真实对象头、草稿状态、准确版本及提案修订。 |
| AC-R1-02 | 独立Reviewer新会话。FM03真实RootId→FM28→准确FM08 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-R1-03 | 历史Proposal准确选中与撤权。完整历史revision可选；无权WITHHELD无摘要 | 待接续 | WP14-08。在同一次跨域 IAM 撤权前后用准确 Proposal/revision 再读 FM28，保留授权成功和撤权后 WITHHELD 的完整信封。 |
| AC-R1-04 | BP 2^53相邻合法版本。原字符串无损比较；不转number | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-R1-05 | BP Int64最大版本及越界。max合法，max+1/前导零/数字JSON拒 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-R1-06 | 持久FinanceLink全新会话无key。原五字段+可信BP上下文恢复真实绑定 | 待接续 | WP14-08。与真实 BP、IAM、财务 Owner 组合验证该行的会话、读键、来源水位或工作者接管。保留各方原件和原响应，逐项比对原行。 |
| AC-R1-07 | 旧key过期。FM27拒旧key；新FM26R新key不更新BP | 待接续 | WP14-08。与真实 BP、IAM、财务 Owner 组合验证该行的会话、读键、来源水位或工作者接管。保留各方原件和原响应，逐项比对原行。 |
| AC-R1-08 | 另一Actor恢复及错误主体。按新Actor授权重建；错误主体WRONG_SUBJECT | 待接续 | WP14-08。与真实 BP、IAM、财务 Owner 组合验证该行的会话、读键、来源水位或工作者接管。保留各方原件和原响应，逐项比对原行。 |
| AC-R1-09 | 恢复时撤权/原件失证/Owner离线。安全NOT_AUTHORIZED/UNPROVEN，不造enabled | 待接续 | WP14-08。与真实 BP、IAM、财务 Owner 组合验证该行的会话、读键、来源水位或工作者接管。保留各方原件和原响应，逐项比对原行。 |
| AC-R1-10 | 持久Link后真实后继发布。精确旧Ref保真、enabled=false，不自动升级 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。从正式 BP 绑定读取旧五字段，受益人后继后历史版本仍准确，enabled 为 false。 |
| AC-R1-11 | 专业批准activate=false。首次发布仍SUSPENDED；改true不复用批准 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-R1-12 | 有历史暂停Root伪首次启用。INITIAL_ENABLE_NOT_FIRST_RELEASE；需要RESTORE | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-R1-13 | 同Owner/id/version两正文。不可变身份唯一拒冲突，TX后继独立ProposalId | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-R1-14 | cut后安装前外域撤销。安装仅时点观察，不宣称当前许可 | 待接续 | WP14-08。与真实 BP、IAM、财务 Owner 组合验证该行的会话、读键、来源水位或工作者接管。保留各方原件和原响应，逐项比对原行。 |
| AC-R1-15 | 安装后返回前外域再次撤销。OBSERVED_AS_OF且currentEligibility=UNPROVEN | 待接续 | WP14-08。与真实 BP、IAM、财务 Owner 组合验证该行的会话、读键、来源水位或工作者接管。保留各方原件和原响应，逐项比对原行。 |
| AC-R1-16 | 来源离线历史重读。只原时点观察，TTL/通知不代当前证明 | 待接续 | WP14-08。与真实 BP、IAM、财务 Owner 组合验证该行的会话、读键、来源水位或工作者接管。保留各方原件和原响应，逐项比对原行。 |
| AC-R1-17 | Query worker与页面Actor不同。持久ownerActor仍准确，worker接管不换槽 | 待接续 | WP14-08。与真实 BP、IAM、财务 Owner 组合验证该行的会话、读键、来源水位或工作者接管。保留各方原件和原响应，逐项比对原行。 |
| AC-R1-18 | 机器中心完整依赖。父Organization与Machine门均保持到外层commit | 本轮实测 | 机器、工序、父部门三个实际来源头在采用后由独立连接逐行尝试排他锁，均被 55P03 拒绝。测试外层结尾回滚。 |
| AC-R1-19 | 完整资源计划缺Machine门。实给缺门proof拒，零UseReceipt | 待接续 | WP11-39。本卡验证真实机器与祖先来源锁，制造成本 Owner 仍须保存成本效果，验证缺门、新采用及原历史更正的整笔结果。 |
| AC-R1-20 | 普通布尔字段隐藏。无原Version及间接摘要，两候选无法验证 | 待接续 | WP14-08。按原例在跨域真实主体、字段披露、模式、定位、撤权或传输丢失链保留前后原件。本轮发票读权及 404 证明只覆盖税票入口。 |
| AC-R1-21 | 嵌套SourceRef值字段隐藏。整字段REDACTED，不留下间接oracle | 待接续 | 建议新补充卡（Main FIN-MASTER 字段披露与安全定位）。逐层核 FM04 的嵌套字段投影和摘要，WP11-04 的 UseReceipt 披露只覆盖消费原件，不能替代 Master 历史版本。 |
| AC-R1-22 | 字段撤权后的命令与历史。原成功保真，公开回WITHHELD/NOT_VISIBLE无原摘要 | 待接续 | WP14-08。按原例在跨域真实主体、字段披露、模式、定位、撤权或传输丢失链保留前后原件。本轮发票读权及 404 证明只覆盖税票入口。 |
| AC-R1-23 | locator错root/Actor/Scope。统一NOT_FOUND_OR_NOT_VISIBLE不泄存在 | 待接续 | 建议新补充卡（Main FIN-MASTER 字段披露与安全定位）。需要 FM04 的 root、Actor、Scope 和随机 locator 同形拒绝。仅用跨域撤权联验无法证明全部静态定位组合。 |
| AC-R1-24 | Legacy/Query/Export安全定位。安全随机locator，无原快照/策略摘要 | 待接续 | WP14-08。按原例在跨域真实主体、字段披露、模式、定位、撤权或传输丢失链保留前后原件。本轮发票读权及 404 证明只覆盖税票入口。 |
| AC-R1-25 | 真实Owner意图同Uow暂存读取。完整subject/ref/registration/uow proof后才采用 | 本轮实测 | 应付实际业务接口和原生参加者用例覆盖准确意图、授权、唯一提交、原键重放及新效果拒绝。64+1、暂停和退休的行数与原回执在隔离 PostgreSQL 实测。 |
| AC-R1-26 | 同intent Ref换日/币种/items。逐字subject不匹配拒，不靠Master各自合法 | 本轮实测 | 外层 UoW 组合用例逐一替换同意图的日期、币种、项目，区分同上下文无事务、另一连接及已结束事务。原生句柄和数据库 xid 均核对。 |
| AC-R1-27 | 别的事务或只有同DbContext。UNPROVEN，不假称同MainUow | 本轮实测 | 外层 UoW 组合用例逐一替换同意图的日期、币种、项目，区分同上下文无事务、另一连接及已结束事务。原生句柄和数据库 xid 均核对。 |
| AC-R1-28 | 最后消费者实际结果。同intent/subjectDigest/uowId/Receipt唯一commit | 本轮实测 | 应付实际业务接口和原生参加者用例覆盖准确意图、授权、唯一提交、原键重放及新效果拒绝。64+1、暂停和退休的行数与原回执在隔离 PostgreSQL 实测。 |
| AC-R1-29 | 原成功重放和新的业务效果。原Receipt不变，新效果须新精确intent和当前门 | 本轮实测 | 应付实际业务接口和原生参加者用例覆盖准确意图、授权、唯一提交、原键重放及新效果拒绝。64+1、暂停和退休的行数与原回执在隔离 PostgreSQL 实测。 |
| AC-R1-30 | 领域负例先有准确Owner意图。缺税/错Payee/缺源不能借不匹配旧intent造结果 | 待接续 | WP11-18／WP11-66／WP11-39。准确意图下的缺税、错收款人和缺机器均须分别保留真实业务 Owner 的拒绝原件。 |
| AC-R2-01 | FM28有无时间线。timelineRef/Body/expectedRevision同次一致，null三者成组 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-R2-02 | 暂停后仍暂停发布后继。新Timeline2、Control仍暂停、旧暂停Receipt保Timeline1 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-R2-03 | 另一Reviewer准备恢复。实际列表→FM28当前Ref→RESTORE Subject，无私有原件前驱 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-R2-04 | 拿旧暂停TimelineRef恢复。明确TIMELINE_SUBJECT_STALE，不猜当前id | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| AC-R2-05 | BP高位控制版本穿过银行预览。完整9007199254740993字符串及银行核验撤销控制6，从真实各Owner到Preview/Release/原键回执一致 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。实际 BP 范围控制 9007199254740993、核验撤销控制 6，以字符串贯穿预览、发布和原键读取。 |
| AC-R2-06 | BP依赖观察极限及错误域。Int64 max合法，MAIN-BP number/超界/null成功观察拒 | 待接续 | 建议新补充卡（Main ERP 与 FIN-MASTER 付款银行映射联验）。由 Main ERP 身份提供者与财务桥联验 Int64 上界、数字 JSON、越界及 null 成功观察，WP11-20 实际付款未拥有源桥合同。 |
| GP01 | FM01。空白页面独立Options，不借其他页面的预载数据。 | 待接续 | WP11-14。凭证消费需以前序科目创建、送审、复核、发布和准确查询作为同组原例的前驱。 |
| GP02 | FM05。完整草稿持久；Root仍SUSPENDED。银行Secret/核验原件为同准备链已暂存原件，公共Version只含承诺。 | 待接续 | WP11-14。凭证消费需以前序科目创建、送审、复核、发布和准确查询作为同组原例的前驱。 |
| GP3W1 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 待接续 | WP11-14。凭证消费需以前序科目创建、送审、复核、发布和准确查询作为同组原例的前驱。 |
| GP03 | FM07。静态和当前专业依据完备后才SUBMITTED。 | 待接续 | WP11-14。凭证消费需以前序科目创建、送审、复核、发布和准确查询作为同组原例的前驱。 |
| GP3W2L | FM03。另一Reviewer独立FM03查询得到RootId，再读FM28真实当前Proposal；草稿无Release也可列出。 | 待接续 | WP11-14。凭证消费需以前序科目创建、送审、复核、发布和准确查询作为同组原例的前驱。 |
| GP3W2 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 待接续 | WP11-14。凭证消费需以前序科目创建、送审、复核、发布和准确查询作为同组原例的前驱。 |
| GP04 | FM08。不同真实principal复核；批准尚未生效。 | 待接续 | WP11-14。凭证消费需以前序科目创建、送审、复核、发布和准确查询作为同组原例的前驱。 |
| GP3W3 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 待接续 | WP11-14。凭证消费需以前序科目创建、送审、复核、发布和准确查询作为同组原例的前驱。 |
| GP05 | FM09。预览包含完整before/after；新ReleaseRef尚未生产，以null候选占位，不当原件引用。 | 待接续 | WP11-14。凭证消费需以前序科目创建、送审、复核、发布和准确查询作为同组原例的前驱。 |
| GP06 | FM10。Source/Decision→Release→Timeline→Command同Uow，单一commit。原版本/时间线保留。 | 待接续 | WP11-14。凭证消费需以前序科目创建、送审、复核、发布和准确查询作为同组原例的前驱。 |
| GL01 | FM01。空白页面独立Options，不借其他页面的预载数据。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| GL02 | FM05。完整草稿持久；Root仍SUSPENDED。银行Secret/核验原件为同准备链已暂存原件，公共Version只含承诺。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| GL3W1 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| GL03 | FM07。静态和当前专业依据完备后才SUBMITTED。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| GL3W2L | FM03。另一Reviewer独立FM03查询得到RootId，再读FM28真实当前Proposal；草稿无Release也可列出。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| GL3W2 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| GL04 | FM08。不同真实principal复核；批准尚未生效。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| GL3W3 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| GL05 | FM09。预览包含完整before/after；新ReleaseRef尚未生产，以null候选占位，不当原件引用。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| GL06 | FM10。Source/Decision→Release→Timeline→Command同Uow，单一commit。原版本/时间线保留。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| TX01 | FM01。空白页面独立Options，不借其他页面的预载数据。 | 待接续 | WP11-18。以完整税码发布与后继区间重放作为应付收票原采用的前驱，逐例比对期望。 |
| TX02 | FM05。完整草稿持久；Root仍SUSPENDED。银行Secret/核验原件为同准备链已暂存原件，公共Version只含承诺。 | 待接续 | WP11-18。以完整税码发布与后继区间重放作为应付收票原采用的前驱，逐例比对期望。 |
| TX3W1 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 待接续 | WP11-18。以完整税码发布与后继区间重放作为应付收票原采用的前驱，逐例比对期望。 |
| TX03 | FM07。静态和当前专业依据完备后才SUBMITTED。 | 待接续 | WP11-18。以完整税码发布与后继区间重放作为应付收票原采用的前驱，逐例比对期望。 |
| TX3W2L | FM03。另一Reviewer独立FM03查询得到RootId，再读FM28真实当前Proposal；草稿无Release也可列出。 | 待接续 | WP11-18。以完整税码发布与后继区间重放作为应付收票原采用的前驱，逐例比对期望。 |
| TX3W2 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 待接续 | WP11-18。以完整税码发布与后继区间重放作为应付收票原采用的前驱，逐例比对期望。 |
| TX04 | FM08。不同真实principal复核；批准尚未生效。 | 待接续 | WP11-18。以完整税码发布与后继区间重放作为应付收票原采用的前驱，逐例比对期望。 |
| TX3W3 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 待接续 | WP11-18。以完整税码发布与后继区间重放作为应付收票原采用的前驱，逐例比对期望。 |
| TX05 | FM09。预览包含完整before/after；新ReleaseRef尚未生产，以null候选占位，不当原件引用。 | 待接续 | WP11-18。以完整税码发布与后继区间重放作为应付收票原采用的前驱，逐例比对期望。 |
| TX06 | FM10。Source/Decision→Release→Timeline→Command同Uow，单一commit。原版本/时间线保留。 | 待接续 | WP11-18。以完整税码发布与后继区间重放作为应付收票原采用的前驱，逐例比对期望。 |
| BK01 | FM01。空白页面独立Options，不借其他页面的预载数据。 | 待接续 | WP11-66 → WP11-20。完整供应商银行草稿、核验、复核、发布原例是 AP 转账准备时冻结银行的前驱。 |
| BK02 | FM05。完整草稿持久；Root仍SUSPENDED。银行Secret/核验原件为同准备链已暂存原件，公共Version只含承诺。 | 待接续 | WP11-66 → WP11-20。完整供应商银行草稿、核验、复核、发布原例是 AP 转账准备时冻结银行的前驱。 |
| BK02W | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 待接续 | WP11-66 → WP11-20。完整供应商银行草稿、核验、复核、发布原例是 AP 转账准备时冻结银行的前驱。 |
| BK02R | FM06。先BK02保存Secret和空核验草稿；Owner核验准确承诺后，KEEP原Secret修订v2，消除创建输入依赖未来核验的循环。 | 待接续 | WP11-66 → WP11-20。完整供应商银行草稿、核验、复核、发布原例是 AP 转账准备时冻结银行的前驱。 |
| BK3W1 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 待接续 | WP11-66 → WP11-20。完整供应商银行草稿、核验、复核、发布原例是 AP 转账准备时冻结银行的前驱。 |
| BK03 | FM07。静态和当前专业依据完备后才SUBMITTED。 | 待接续 | WP11-66 → WP11-20。完整供应商银行草稿、核验、复核、发布原例是 AP 转账准备时冻结银行的前驱。 |
| BK3W2L | FM03。另一Reviewer独立FM03查询得到RootId，再读FM28真实当前Proposal；草稿无Release也可列出。 | 待接续 | WP11-66 → WP11-20。完整供应商银行草稿、核验、复核、发布原例是 AP 转账准备时冻结银行的前驱。 |
| BK3W2 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 待接续 | WP11-66 → WP11-20。完整供应商银行草稿、核验、复核、发布原例是 AP 转账准备时冻结银行的前驱。 |
| BK04 | FM08。不同真实principal复核；批准尚未生效。 | 待接续 | WP11-66 → WP11-20。完整供应商银行草稿、核验、复核、发布原例是 AP 转账准备时冻结银行的前驱。 |
| BK3W3 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 待接续 | WP11-66 → WP11-20。完整供应商银行草稿、核验、复核、发布原例是 AP 转账准备时冻结银行的前驱。 |
| BK05 | FM09。预览包含完整before/after；新ReleaseRef尚未生产，以null候选占位，不当原件引用。 | 待接续 | WP11-66 → WP11-20。完整供应商银行草稿、核验、复核、发布原例是 AP 转账准备时冻结银行的前驱。 |
| BK06 | FM10。Source/Decision→Release→Timeline→Command同Uow，单一commit。原版本/时间线保留。 | 待接续 | WP11-66 → WP11-20。完整供应商银行草稿、核验、复核、发布原例是 AP 转账准备时冻结银行的前驱。 |
| CD01 | FM01。空白页面独立Options，不借其他页面的预载数据。 | 待接续 | WP11-39。成本归集按原例重放部门和机器维度全发布链，再由制造成本 Owner 提交并证明结果。 |
| CD02 | FM05。完整草稿持久；Root仍SUSPENDED。银行Secret/核验原件为同准备链已暂存原件，公共Version只含承诺。 | 待接续 | WP11-39。成本归集按原例重放部门和机器维度全发布链，再由制造成本 Owner 提交并证明结果。 |
| CD3W1 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 待接续 | WP11-39。成本归集按原例重放部门和机器维度全发布链，再由制造成本 Owner 提交并证明结果。 |
| CD03 | FM07。静态和当前专业依据完备后才SUBMITTED。 | 待接续 | WP11-39。成本归集按原例重放部门和机器维度全发布链，再由制造成本 Owner 提交并证明结果。 |
| CD3W2L | FM03。另一Reviewer独立FM03查询得到RootId，再读FM28真实当前Proposal；草稿无Release也可列出。 | 待接续 | WP11-39。成本归集按原例重放部门和机器维度全发布链，再由制造成本 Owner 提交并证明结果。 |
| CD3W2 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 待接续 | WP11-39。成本归集按原例重放部门和机器维度全发布链，再由制造成本 Owner 提交并证明结果。 |
| CD04 | FM08。不同真实principal复核；批准尚未生效。 | 待接续 | WP11-39。成本归集按原例重放部门和机器维度全发布链，再由制造成本 Owner 提交并证明结果。 |
| CD3W3 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 待接续 | WP11-39。成本归集按原例重放部门和机器维度全发布链，再由制造成本 Owner 提交并证明结果。 |
| CD05 | FM09。预览包含完整before/after；新ReleaseRef尚未生产，以null候选占位，不当原件引用。 | 待接续 | WP11-39。成本归集按原例重放部门和机器维度全发布链，再由制造成本 Owner 提交并证明结果。 |
| CD06 | FM10。Source/Decision→Release→Timeline→Command同Uow，单一commit。原版本/时间线保留。 | 待接续 | WP11-39。成本归集按原例重放部门和机器维度全发布链，再由制造成本 Owner 提交并证明结果。 |
| CC01 | FM01。空白页面独立Options，不借其他页面的预载数据。 | 待接续 | WP11-39。成本归集按原例重放部门和机器维度全发布链，再由制造成本 Owner 提交并证明结果。 |
| CC02 | FM05。完整草稿持久；Root仍SUSPENDED。银行Secret/核验原件为同准备链已暂存原件，公共Version只含承诺。 | 待接续 | WP11-39。成本归集按原例重放部门和机器维度全发布链，再由制造成本 Owner 提交并证明结果。 |
| CC3W1 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 待接续 | WP11-39。成本归集按原例重放部门和机器维度全发布链，再由制造成本 Owner 提交并证明结果。 |
| CC03 | FM07。静态和当前专业依据完备后才SUBMITTED。 | 待接续 | WP11-39。成本归集按原例重放部门和机器维度全发布链，再由制造成本 Owner 提交并证明结果。 |
| CC3W2L | FM03。另一Reviewer独立FM03查询得到RootId，再读FM28真实当前Proposal；草稿无Release也可列出。 | 待接续 | WP11-39。成本归集按原例重放部门和机器维度全发布链，再由制造成本 Owner 提交并证明结果。 |
| CC3W2 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 待接续 | WP11-39。成本归集按原例重放部门和机器维度全发布链，再由制造成本 Owner 提交并证明结果。 |
| CC04 | FM08。不同真实principal复核；批准尚未生效。 | 待接续 | WP11-39。成本归集按原例重放部门和机器维度全发布链，再由制造成本 Owner 提交并证明结果。 |
| CC3W3 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 待接续 | WP11-39。成本归集按原例重放部门和机器维度全发布链，再由制造成本 Owner 提交并证明结果。 |
| CC05 | FM09。预览包含完整before/after；新ReleaseRef尚未生产，以null候选占位，不当原件引用。 | 待接续 | WP11-39。成本归集按原例重放部门和机器维度全发布链，再由制造成本 Owner 提交并证明结果。 |
| CC06 | FM10。Source/Decision→Release→Timeline→Command同Uow，单一commit。原版本/时间线保留。 | 待接续 | WP11-39。成本归集按原例重放部门和机器维度全发布链，再由制造成本 Owner 提交并证明结果。 |
| GL07P | REQUIRED_CONSUMER_INTENT_READ。Owner从实际同一MainUow暂存空间读取完整intent；公开请求和STAGED字符串不构成证明。 | 待接续 | WP11-14。凭证 Owner 需在手工草稿与历史更正上交付自己的提交原件。税票的暂停、退休、重放不替代凭证结果。 |
| GL07 | FM15。Owner intent精确subject/Uow核对→FM同Uow采用→最终结果绑定同subject摘要与Uow→唯一commit。 | 待接续 | WP11-14。凭证 Owner 需在手工草稿与历史更正上交付自己的提交原件。税票的暂停、退休、重放不替代凭证结果。 |
| GL07C | DEMO_CONSUMER_OUTER_COMMIT。同一Uow、同一intent/subject摘要、同一采用Receipt；外层唯一commit，全部业务NOT_RUN。 | 待接续 | WP11-14。凭证 Owner 需在手工草稿与历史更正上交付自己的提交原件。税票的暂停、退休、重放不替代凭证结果。 |
| TX07P | REQUIRED_CONSUMER_INTENT_READ。Owner从实际同一MainUow暂存空间读取完整intent；公开请求和STAGED字符串不构成证明。 | 本轮实测 | 应付实际业务接口和原生参加者用例覆盖准确意图、授权、唯一提交、原键重放及新效果拒绝。64+1、暂停和退休的行数与原回执在隔离 PostgreSQL 实测。 |
| TX07 | FM15。Owner intent精确subject/Uow核对→FM同Uow采用→最终结果绑定同subject摘要与Uow→唯一commit。 | 本轮实测 | 应付实际业务接口和原生参加者用例覆盖准确意图、授权、唯一提交、原键重放及新效果拒绝。64+1、暂停和退休的行数与原回执在隔离 PostgreSQL 实测。 |
| TX07C | DEMO_CONSUMER_OUTER_COMMIT。同一Uow、同一intent/subject摘要、同一采用Receipt；外层唯一commit，全部业务NOT_RUN。 | 本轮实测 | 应付实际业务接口和原生参加者用例覆盖准确意图、授权、唯一提交、原键重放及新效果拒绝。64+1、暂停和退休的行数与原回执在隔离 PostgreSQL 实测。 |
| BK07P | REQUIRED_CONSUMER_INTENT_READ。Owner从实际同一MainUow暂存空间读取完整intent；公开请求和STAGED字符串不构成证明。 | 待接续 | WP11-66 → WP11-20。付款准备需准确供应商与受益人、BP 原件、银行核验撤销及真实付款准备结果。由 AP 参加底座传至转账 Owner。 |
| BK07 | FM15。Owner intent精确subject/Uow核对→FM同Uow采用→最终结果绑定同subject摘要与Uow→唯一commit。 | 待接续 | WP11-66 → WP11-20。付款准备需准确供应商与受益人、BP 原件、银行核验撤销及真实付款准备结果。由 AP 参加底座传至转账 Owner。 |
| BK07C | DEMO_CONSUMER_OUTER_COMMIT。同一Uow、同一intent/subject摘要、同一采用Receipt；外层唯一commit，全部业务NOT_RUN。 | 待接续 | WP11-66 → WP11-20。付款准备需准确供应商与受益人、BP 原件、银行核验撤销及真实付款准备结果。由 AP 参加底座传至转账 Owner。 |
| CC07P | REQUIRED_CONSUMER_INTENT_READ。Owner从实际同一MainUow暂存空间读取完整intent；公开请求和STAGED字符串不构成证明。 | 待接续 | WP11-39。本卡验证真实机器与祖先来源锁，制造成本 Owner 仍须保存成本效果，验证缺门、新采用及原历史更正的整笔结果。 |
| CC07 | FM15。Owner intent精确subject/Uow核对→FM同Uow采用→最终结果绑定同subject摘要与Uow→唯一commit。 | 待接续 | WP11-39。本卡验证真实机器与祖先来源锁，制造成本 Owner 仍须保存成本效果，验证缺门、新采用及原历史更正的整笔结果。 |
| CC07C | DEMO_CONSUMER_OUTER_COMMIT。同一Uow、同一intent/subject摘要、同一采用Receipt；外层唯一commit，全部业务NOT_RUN。 | 待接续 | WP11-39。本卡验证真实机器与祖先来源锁，制造成本 Owner 仍须保存成本效果，验证缺门、新采用及原历史更正的整笔结果。 |
| EV01 | FM12。先前GL07已真实示例commit，停用保其原历史；本次X先于下一个新采用。 | 待接续 | WP11-14。凭证 Owner 需在手工草稿与历史更正上交付自己的提交原件。税票的暂停、退休、重放不替代凭证结果。 |
| EV02P | REQUIRED_CONSUMER_INTENT_READ。Owner从实际同一MainUow暂存空间读取完整intent；公开请求和STAGED字符串不构成证明。 | 待接续 | WP11-14。凭证 Owner 需在手工草稿与历史更正上交付自己的提交原件。税票的暂停、退休、重放不替代凭证结果。 |
| EV02 | FM15。Owner intent精确subject/Uow核对→FM同Uow采用→最终结果绑定同subject摘要与Uow→唯一commit。 | 待接续 | WP11-14。凭证 Owner 需在手工草稿与历史更正上交付自己的提交原件。税票的暂停、退休、重放不替代凭证结果。 |
| EV03 | FM15。相同原useKey终态重放，原Receipt不改；当前停用不撤销历史，也不允许新effect。 | 待接续 | WP11-14。凭证 Owner 需在手工草稿与历史更正上交付自己的提交原件。税票的暂停、退休、重放不替代凭证结果。 |
| EV04 | FM18。历史更正引用不要求重新启用GL；更正审批和结果仍FIN-GL。 | 待接续 | WP11-14。凭证 Owner 需在手工草稿与历史更正上交付自己的提交原件。税票的暂停、退休、重放不替代凭证结果。 |
| TX08W | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 待接续 | WP11-18。以完整税码发布与后继区间重放作为应付收票原采用的前驱，逐例比对期望。 |
| TX08 | FM06。已RELEASED头仅允许OPEN_SUCCESSOR语义，创建新ProposalId而不修改已释放旧Proposal；具体路由分支见补充规则。 | 待接续 | WP11-18。以完整税码发布与后继区间重放作为应付收票原采用的前驱，逐例比对期望。 |
| TX9W1 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 待接续 | WP11-18。以完整税码发布与后继区间重放作为应付收票原采用的前驱，逐例比对期望。 |
| TX09 | FM07。静态和当前专业依据完备后才SUBMITTED。 | 待接续 | WP11-18。以完整税码发布与后继区间重放作为应付收票原采用的前驱，逐例比对期望。 |
| TX9W2L | FM03。另一Reviewer独立FM03查询得到RootId，再读FM28真实当前Proposal；草稿无Release也可列出。 | 待接续 | WP11-18。以完整税码发布与后继区间重放作为应付收票原采用的前驱，逐例比对期望。 |
| TX9W2 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 待接续 | WP11-18。以完整税码发布与后继区间重放作为应付收票原采用的前驱，逐例比对期望。 |
| TX10 | FM08。不同真实principal复核；批准尚未生效。 | 待接续 | WP11-18。以完整税码发布与后继区间重放作为应付收票原采用的前驱，逐例比对期望。 |
| TX9W3 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 待接续 | WP11-18。以完整税码发布与后继区间重放作为应付收票原采用的前驱，逐例比对期望。 |
| TX11 | FM09。预览包含完整before/after；新ReleaseRef尚未生产，以null候选占位，不当原件引用。 | 待接续 | WP11-18。以完整税码发布与后继区间重放作为应付收票原采用的前驱，逐例比对期望。 |
| TX12 | FM10。Source/Decision→Release→Timeline→Command同Uow，单一commit。原版本/时间线保留。 | 待接续 | WP11-18。以完整税码发布与后继区间重放作为应付收票原采用的前驱，逐例比对期望。 |
| TX13 | FM04。有限替换后2026-11-02仍回v1；不按版本号最大取v2，不改TX07原采用。 | 待接续 | WP11-18。以完整税码发布与后继区间重放作为应付收票原采用的前驱，逐例比对期望。 |
| EV05WL | FM03。另一Reviewer独立FM03查询得到RootId，再读FM28真实当前Proposal；草稿无Release也可列出。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| EV05W | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| EV05 | FM08。恢复Decision精确绑定timeline和control，不借原首次发布批准。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| EV06 | FM13。恢复不改原Version/Release/UseReceipt；Scope推进。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| EV07P | REQUIRED_CONSUMER_INTENT_READ。Owner从实际同一MainUow暂存空间读取完整intent；公开请求和STAGED字符串不构成证明。 | 待接续 | WP11-14。凭证 Owner 需在手工草稿与历史更正上交付自己的提交原件。税票的暂停、退休、重放不替代凭证结果。 |
| EV07 | FM15。Owner intent精确subject/Uow核对→FM同Uow采用→最终结果绑定同subject摘要与Uow→唯一commit。 | 待接续 | WP11-14。凭证 Owner 需在手工草稿与历史更正上交付自己的提交原件。税票的暂停、退休、重放不替代凭证结果。 |
| EV07C | DEMO_CONSUMER_OUTER_COMMIT。同一Uow、同一intent/subject摘要、同一采用Receipt；外层唯一commit，全部业务NOT_RUN。 | 待接续 | WP11-14。凭证 Owner 需在手工草稿与历史更正上交付自己的提交原件。税票的暂停、退休、重放不替代凭证结果。 |
| NG01 | FM05。明确拒绝，Master/Timeline/UseReceipt零新业务效果；不以失败样例声称实际运行。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| NG02P | REQUIRED_CONSUMER_INTENT_READ。准确Owner意图先核真，随后才对实际缺税/错Payee/缺Machine给领域拒绝。 | 待接续 | WP11-18。现有第二批实测不匹配辖区。原例指定的未配置税 Root 须由收票 Owner 以完整准确输入单独执行。 |
| NG02 | FM15。明确拒绝，Master/Timeline/UseReceipt零新业务效果；不以失败样例声称实际运行。 | 待接续 | WP11-18。现有第二批实测不匹配辖区。原例指定的未配置税 Root 须由收票 Owner 以完整准确输入单独执行。 |
| NG03P | REQUIRED_CONSUMER_INTENT_READ。准确Owner意图先核真，随后才对实际缺税/错Payee/缺Machine给领域拒绝。 | 待接续 | WP11-66 → WP11-20。付款准备需准确供应商与受益人、BP 原件、银行核验撤销及真实付款准备结果。由 AP 参加底座传至转账 Owner。 |
| NG03 | FM15。明确拒绝，Master/Timeline/UseReceipt零新业务效果；不以失败样例声称实际运行。 | 待接续 | WP11-66 → WP11-20。付款准备需准确供应商与受益人、BP 原件、银行核验撤销及真实付款准备结果。由 AP 参加底座传至转账 Owner。 |
| NG04P | REQUIRED_CONSUMER_INTENT_READ。准确Owner意图先核真，随后才对实际缺税/错Payee/缺Machine给领域拒绝。 | 待接续 | WP11-39。本卡验证真实机器与祖先来源锁，制造成本 Owner 仍须保存成本效果，验证缺门、新采用及原历史更正的整笔结果。 |
| NG04 | FM15。明确拒绝，Master/Timeline/UseReceipt零新业务效果；不以失败样例声称实际运行。 | 待接续 | WP11-39。本卡验证真实机器与祖先来源锁，制造成本 Owner 仍须保存成本效果，验证缺门、新采用及原历史更正的整笔结果。 |
| NG05 | FM10。明确拒绝，Master/Timeline/UseReceipt零新业务效果；不以失败样例声称实际运行。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| NG06 | FM08。明确拒绝，Master/Timeline/UseReceipt零新业务效果；不以失败样例声称实际运行。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| RC01 | FM10。示例故障发生在同一BK06真实示例commit后的传输；不是重新执行BK06。 | 待接续 | WP14-08。按原例在跨域真实主体、字段披露、模式、定位、撤权或传输丢失链保留前后原件。本轮发票读权及 404 证明只覆盖税票入口。 |
| RC02 | FM17。查询人只有原历史查询权、没有release权，安全回原Receipt，零新Release。 | 待接续 | WP14-08。按原例在跨域真实主体、字段披露、模式、定位、撤权或传输丢失链保留前后原件。本轮发票读权及 404 证明只覆盖税票入口。 |
| RC03 | FM17。历史读权撤销时隐藏原体；不删除/篡改原回执。 | 待接续 | WP14-08。按原例在跨域真实主体、字段披露、模式、定位、撤权或传输丢失链保留前后原件。本轮发票读权及 404 证明只覆盖税票入口。 |
| RC04 | FM17。未观察到不证明永久零效果；仅同原key/body重送，不能另造重复资料。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| BP01 | FM26。准确选择先生成服务端完整key绑定，再被冻结BP request引用。 | 待接续 | 建议新补充卡（Main MAIN-BP 与财务银行引用联验）。冻结 BP 请求、可信 boundBpId 和跨 Owner 原响应属于 BP 消费桥，当前直接财务依赖边未承担完整的 BP 侧验收。 |
| BP02 | FM27。BP可信调用上下文boundBpId已匹配，先持FM门后BP门；只基础引用，不付款。 | 待接续 | 建议新补充卡（Main MAIN-BP 与财务银行引用联验）。冻结 BP 请求、可信 boundBpId 和跨 Owner 原响应属于 BP 消费桥，当前直接财务依赖边未承担完整的 BP 侧验收。 |
| BP03 | FM27。相同原body缺可信boundBpId上下文时，不可猜主体，不扩冻结DTO。 | 待接续 | 建议新补充卡（Main MAIN-BP 与财务银行引用联验）。冻结 BP 请求、可信 boundBpId 和跨 Owner 原响应属于 BP 消费桥，当前直接财务依赖边未承担完整的 BP 侧验收。 |
| BPR01 | REQUIRED_BP_FINANCE_LINK_READ。BP已合法持久的原五字段FinanceLink；全新会话无旧opaqueKey/localStorage。非递归adapter只读原link行，不扩冻结BP DTO。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| BPR02 | FM27。单独新会话晚于旧key expiry；完整key与FinanceLink不同，不要求BP存key。 | 待接续 | WP14-08。在 BPR10 跨 Owner 撤权、迟到或失源恢复序列逐步校验 BPR02 的原信封。该步须由真实入口执行；源未齐时保留未运行。 |
| BPR03 | FM26R。完全从持久原Ref和可信BP上下文解析，逐次重核当前Actor/L/Bp/完整源；新临时key不改链接，也不授新采用。 | 待接续 | WP14-08。在 BPR10 跨 Owner 撤权、迟到或失源恢复序列逐步校验 BPR03 的原信封。该步须由真实入口执行；源未齐时保留未运行。 |
| BPR04 | FM27。新Actor当前授权读原Link，准确K2只给对应主体/Actor；事务内重核后可以显示原银行引用。 | 待接续 | WP14-08。在 BPR10 跨 Owner 撤权、迟到或失源恢复序列逐步校验 BPR04 的原信封。该步须由真实入口执行；源未齐时保留未运行。 |
| BPR05 | FM26R。完全从持久原Ref和可信BP上下文解析，逐次重核当前Actor/L/Bp/完整源；新临时key不改链接，也不授新采用。 | 待接续 | WP14-08。在 BPR05 跨 Owner 撤权、迟到或失源恢复序列逐步校验 BPR05 的原信封。该步须由真实入口执行；源未齐时保留未运行。 |
| BPR06 | FM26R。完全从持久原Ref和可信BP上下文解析，逐次重核当前Actor/L/Bp/完整源；新临时key不改链接，也不授新采用。 | 待接续 | WP14-08。在 BPR06 跨 Owner 撤权、迟到或失源恢复序列逐步校验 BPR06 的原信封。该步须由真实入口执行；源未齐时保留未运行。 |
| BPR07 | FM26R。完全从持久原Ref和可信BP上下文解析，逐次重核当前Actor/L/Bp/完整源；新临时key不改链接，也不授新采用。 | 待接续 | WP14-08。在 BPR07 跨 Owner 撤权、迟到或失源恢复序列逐步校验 BPR07 的原信封。该步须由真实入口执行；源未齐时保留未运行。 |
| BPR08W | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 待接续 | WP14-08。在 BPR10 跨 Owner 撤权、迟到或失源恢复序列逐步校验 BPR08W 的原信封。该步须由真实入口执行；源未齐时保留未运行。 |
| BPR08 | FM06。真实新Proposal/Version，保旧Link准确v2，不自动升级。 | 待接续 | WP14-08。在 BPR10 跨 Owner 撤权、迟到或失源恢复序列逐步校验 BPR08 的原信封。该步须由真实入口执行；源未齐时保留未运行。 |
| BK20W1 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 待接续 | WP14-08。在 BPR10 跨 Owner 撤权、迟到或失源恢复序列逐步校验 BK20W1 的原信封。该步须由真实入口执行；源未齐时保留未运行。 |
| BK20 | FM07。静态和当前专业依据完备后才SUBMITTED。 | 待接续 | WP14-08。在 BPR10 跨 Owner 撤权、迟到或失源恢复序列逐步校验 BK20 的原信封。该步须由真实入口执行；源未齐时保留未运行。 |
| BK20W2L | FM03。另一Reviewer独立FM03查询得到RootId，再读FM28真实当前Proposal；草稿无Release也可列出。 | 待接续 | WP14-08。在 BPR10 跨 Owner 撤权、迟到或失源恢复序列逐步校验 BK20W2L 的原信封。该步须由真实入口执行；源未齐时保留未运行。 |
| BK20W2 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 待接续 | WP14-08。在 BPR10 跨 Owner 撤权、迟到或失源恢复序列逐步校验 BK20W2 的原信封。该步须由真实入口执行；源未齐时保留未运行。 |
| BK21 | FM08。不同真实principal复核；批准尚未生效。 | 待接续 | WP14-08。在 BPR10 跨 Owner 撤权、迟到或失源恢复序列逐步校验 BK21 的原信封。该步须由真实入口执行；源未齐时保留未运行。 |
| BK20W3 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 待接续 | WP14-08。在 BPR10 跨 Owner 撤权、迟到或失源恢复序列逐步校验 BK20W3 的原信封。该步须由真实入口执行；源未齐时保留未运行。 |
| BK22 | FM09。预览包含完整before/after；新ReleaseRef尚未生产，以null候选占位，不当原件引用。 | 待接续 | WP14-08。在 BPR10 跨 Owner 撤权、迟到或失源恢复序列逐步校验 BK22 的原信封。该步须由真实入口执行；源未齐时保留未运行。 |
| BK23 | FM10。Source/Decision→Release→Timeline→Command同Uow，单一commit。原版本/时间线保留。 | 待接续 | WP14-08。在 BPR10 跨 Owner 撤权、迟到或失源恢复序列逐步校验 BK23 的原信封。该步须由真实入口执行；源未齐时保留未运行。 |
| BPR09 | FM26R。完全从持久原Ref和可信BP上下文解析，逐次重核当前Actor/L/Bp/完整源；新临时key不改链接，也不授新采用。 | 待接续 | WP14-08。在 BPR10 跨 Owner 撤权、迟到或失源恢复序列逐步校验 BPR09 的原信封。该步须由真实入口执行；源未齐时保留未运行。 |
| BPR10 | FM26R。Owner离线明确UNPROVEN，不能从持久原Ref猜当前主体仍有效。 | 待接续 | WP14-08。在 BPR10 跨 Owner 撤权、迟到或失源恢复序列逐步校验 BPR10 的原信封。该步须由真实入口执行；源未齐时保留未运行。 |
| BPR64-1 | DOCUMENT_BP_INT64_BOUNDARY。字符串原字节/任意精度整数比较，绝不经过JS number；文书边界，业务NOT_RUN。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| BPR64-2 | DOCUMENT_BP_INT64_BOUNDARY。字符串原字节/任意精度整数比较，绝不经过JS number；文书边界，业务NOT_RUN。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| BPR64-3 | DOCUMENT_BP_INT64_BOUNDARY。字符串原字节/任意精度整数比较，绝不经过JS number；文书边界，业务NOT_RUN。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| BPR64-4 | DOCUMENT_BP_INT64_BOUNDARY。字符串原字节/任意精度整数比较，绝不经过JS number；文书边界，业务NOT_RUN。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| Q01 | FM21A。开始先持久增generation并当前UNKNOWN，不保旧allow作当前。 | 待接续 | WP14-08。在 QR03 跨 Owner 撤权、迟到或失源恢复序列逐步校验 Q01 的原信封。该步须由真实入口执行；源未齐时保留未运行。 |
| Q01C | REQUIRED_CURRENT_SOURCE_CAPTURE。真正新的readKey捕获完整Owner当前cut；历史原件版本未改，cut单独记录当前读取。 | 待接续 | WP14-08。在 Q01C 跨 Owner 撤权、迟到或失源恢复序列逐步校验 Q01C 的原信封。该步须由真实入口执行；源未齐时保留未运行。 |
| Q02 | FM21A。开始先持久增generation并当前UNKNOWN，不保旧allow作当前。 | 待接续 | WP14-08。在 QR03 跨 Owner 撤权、迟到或失源恢复序列逐步校验 Q02 的原信封。该步须由真实入口执行；源未齐时保留未运行。 |
| Q02C | REQUIRED_CURRENT_SOURCE_CAPTURE。真正新的readKey捕获完整Owner当前cut；历史原件版本未改，cut单独记录当前读取。 | 待接续 | WP14-08。在 Q02C 跨 Owner 撤权、迟到或失源恢复序列逐步校验 Q02C 的原信封。该步须由真实入口执行；源未齐时保留未运行。 |
| Q03 | INTERNAL_QUERY_APPLY。来源新撤销已知，但完整源集合重核尚未结束，当前保持UNKNOWN，不补为allow。 | 待接续 | WP14-08。在 QR03 跨 Owner 撤权、迟到或失源恢复序列逐步校验 Q03 的原信封。该步须由真实入口执行；源未齐时保留未运行。 |
| Q04 | INTERNAL_QUERY_APPLY。Q1旧ALLOW晚到，不能覆盖Q2 UNKNOWN/新frontier；历史原响应保留。 | 待接续 | WP14-08。在 QR03 跨 Owner 撤权、迟到或失源恢复序列逐步校验 Q04 的原信封。该步须由真实入口执行；源未齐时保留未运行。 |
| Q05 | FM21B。页面重开仍读持久UNKNOWN。 | 待接续 | WP14-08。在 QR03 跨 Owner 撤权、迟到或失源恢复序列逐步校验 Q05 的原信封。该步须由真实入口执行；源未齐时保留未运行。 |
| Q06 | FM21A。开始先持久增generation并当前UNKNOWN，不保旧allow作当前。 | 待接续 | WP14-08。在 QR03 跨 Owner 撤权、迟到或失源恢复序列逐步校验 Q06 的原信封。该步须由真实入口执行；源未齐时保留未运行。 |
| Q06R | INTERNAL_QUERY_TAKEOVER。真实持久Job CAS接管原query，epoch1→2且换claim；不靠叙述假定已换代。 | 待接续 | WP14-08。在 QR03 跨 Owner 撤权、迟到或失源恢复序列逐步校验 Q06R 的原信封。该步须由真实入口执行；源未齐时保留未运行。 |
| Q07 | INTERNAL_QUERY_APPLY。重启接管已令epoch2，epoch1即使generation正确也不能当前安装。 | 待接续 | WP14-08。在 QR03 跨 Owner 撤权、迟到或失源恢复序列逐步校验 Q07 的原信封。该步须由真实入口执行；源未齐时保留未运行。 |
| Q07C | REQUIRED_CURRENT_SOURCE_CAPTURE。真正新的readKey捕获完整Owner当前cut；历史原件版本未改，cut单独记录当前读取。 | 待接续 | WP14-08。在 QR03 跨 Owner 撤权、迟到或失源恢复序列逐步校验 Q07C 的原信封。该步须由真实入口执行；源未齐时保留未运行。 |
| QR01 | REQUIRED_SOURCE_REVOCATION_OBSERVATION。外域rev4在真实cut捕获后、安装前提交；FM本地Scope未写，安装只能选择时点观察。 | 待接续 | WP14-08。在 QR03 跨 Owner 撤权、迟到或失源恢复序列逐步校验 QR01 的原信封。该步须由真实入口执行；源未齐时保留未运行。 |
| Q08 | INTERNAL_QUERY_APPLY。完整新rev3 cut可成为选中时点观察；随后来源rev4不改变这份历史，也不授当前资格。 | 待接续 | WP14-08。在 QR03 跨 Owner 撤权、迟到或失源恢复序列逐步校验 Q08 的原信封。该步须由真实入口执行；源未齐时保留未运行。 |
| QR01B | REQUIRED_SOURCE_REVOCATION_OBSERVATION。另一外域控制revision在安装后/返回前发生，FM本地Scope仍不变。 | 待接续 | WP14-08。在 QR03 跨 Owner 撤权、迟到或失源恢复序列逐步校验 QR01B 的原信封。该步须由真实入口执行；源未齐时保留未运行。 |
| Q09 | FM21B。只报告cut捕获时的历史观察，currentEligibility=UNPROVEN；响应时不冒称外域仍允许，FM15另走真实最终门。 | 待接续 | WP14-08。在 QR03 跨 Owner 撤权、迟到或失源恢复序列逐步校验 Q09 的原信封。该步须由真实入口执行；源未齐时保留未运行。 |
| IS01 | FM05。明确拒绝，Master/Timeline/UseReceipt零新业务效果；不以失败样例声称实际运行。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| BK08 | FM16。无当前揭示权不返回原账号，原Version继续保存。 | 待接续 | WP14-08。在 EX03 跨 Owner 撤权、迟到或失源恢复序列逐步校验 BK08 的原信封。该步须由真实入口执行；源未齐时保留未运行。 |
| GD01 | FM01。空白页面独立Options，不借其他页面的预载数据。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| GD02 | FM05。完整草稿持久；Root仍SUSPENDED。银行Secret/核验原件为同准备链已暂存原件，公共Version只含承诺。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| GD3W1 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| GD03 | FM07。静态和当前专业依据完备后才SUBMITTED。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| GD3W2L | FM03。另一Reviewer独立FM03查询得到RootId，再读FM28真实当前Proposal；草稿无Release也可列出。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| GD3W2 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| GD04 | FM08。不同真实principal复核；批准尚未生效。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| GD3W3 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| GD05 | FM09。预览包含完整before/after；新ReleaseRef尚未生产，以null候选占位，不当原件引用。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| CM01 | FM01。空白页面独立Options，不借其他页面的预载数据。 | 待接续 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收）。设备成本中心专业发布预览及其准备链，须核该步完整 Owner 输出。WP11-39 拥有成本吸收费率，原 CM05 未进入其费率写入或 WP11-04 的消费。 |
| CM02 | FM05。完整草稿持久；Root仍SUSPENDED。银行Secret/核验原件为同准备链已暂存原件，公共Version只含承诺。 | 待接续 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收）。设备成本中心专业发布预览及其准备链，须核该步完整 Owner 输出。WP11-39 拥有成本吸收费率，原 CM05 未进入其费率写入或 WP11-04 的消费。 |
| CM3W1 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 待接续 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收）。设备成本中心专业发布预览及其准备链，须核该步完整 Owner 输出。WP11-39 拥有成本吸收费率，原 CM05 未进入其费率写入或 WP11-04 的消费。 |
| CM03 | FM07。静态和当前专业依据完备后才SUBMITTED。 | 待接续 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收）。设备成本中心专业发布预览及其准备链，须核该步完整 Owner 输出。WP11-39 拥有成本吸收费率，原 CM05 未进入其费率写入或 WP11-04 的消费。 |
| CM3W2L | FM03。另一Reviewer独立FM03查询得到RootId，再读FM28真实当前Proposal；草稿无Release也可列出。 | 待接续 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收）。设备成本中心专业发布预览及其准备链，须核该步完整 Owner 输出。WP11-39 拥有成本吸收费率，原 CM05 未进入其费率写入或 WP11-04 的消费。 |
| CM3W2 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 待接续 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收）。设备成本中心专业发布预览及其准备链，须核该步完整 Owner 输出。WP11-39 拥有成本吸收费率，原 CM05 未进入其费率写入或 WP11-04 的消费。 |
| CM04 | FM08。不同真实principal复核；批准尚未生效。 | 待接续 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收）。设备成本中心专业发布预览及其准备链，须核该步完整 Owner 输出。WP11-39 拥有成本吸收费率，原 CM05 未进入其费率写入或 WP11-04 的消费。 |
| CM3W3 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 待接续 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收）。设备成本中心专业发布预览及其准备链，须核该步完整 Owner 输出。WP11-39 拥有成本吸收费率，原 CM05 未进入其费率写入或 WP11-04 的消费。 |
| CM05 | FM09。预览包含完整before/after；新ReleaseRef尚未生产，以null候选占位，不当原件引用。 | 待接续 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收）。设备成本中心专业发布预览及其准备链，须核该步完整 Owner 输出。WP11-39 拥有成本吸收费率，原 CM05 未进入其费率写入或 WP11-04 的消费。 |
| NG07 | FM06。明确拒绝，Master/Timeline/UseReceipt零新业务效果；不以失败样例声称实际运行。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| BK09 | FM04。历史读取用安全VersionLocator及独立disclosureDecisionId；Secret原件/承诺/核验证据不对普通读者泄露。 | 待接续 | WP14-08。在 EX03 跨 Owner 撤权、迟到或失源恢复序列逐步校验 BK09 的原信封。该步须由真实入口执行；源未齐时保留未运行。 |
| EX01 | FM22A。固定有权完整1行集合，不含明文账号；snapshot变化不得继续当新当前。 | 待接续 | WP14-08。在 EX03 跨 Owner 撤权、迟到或失源恢复序列逐步校验 EX01 的原信封。该步须由真实入口执行；源未齐时保留未运行。 |
| EX02 | FM22B。实际完整CSV页、BOM/CRLF、mask，历史下载不改原值。 | 待接续 | WP14-08。在 EX03 跨 Owner 撤权、迟到或失源恢复序列逐步校验 EX02 的原信封。该步须由真实入口执行；源未齐时保留未运行。 |
| EX03 | FM22B。重复页也按当前权限；撤权后没有body泄露。 | 待接续 | WP14-08。在 EX03 跨 Owner 撤权、迟到或失源恢复序列逐步校验 EX03 的原信封。该步须由真实入口执行；源未齐时保留未运行。 |
| LG01 | FM24。源账号原文受限保存，普通检查遮罩/无权字段不以null冒已空；不能把本方账户绑定供应商账户。 | 待接续 | WP14-09。本轮核对科目原行及范围决定变动，四表字段清点、源行变动、单写者证明及其他旧资料由迁移回退演练逐件验收。 |
| WR01 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| WR02 | FM28。历史列表的真实ProposalId/revision可直接选中；EXACT不回当前另一Proposal，不授旧状态写。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| WR03 | FM28。新会话撤权或字段被遮罩时不返回Proposal/Decision或可穷举原件摘要。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| KA01 | FM01。空白页面独立Options，不借其他页面的预载数据。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| KA02 | FM05。完整草稿持久；Root仍SUSPENDED。银行Secret/核验原件为同准备链已暂存原件，公共Version只含承诺。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| KA02W | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| KA02R | FM06。activate改变即ProposalRevision推进和既有批准清除；内容不变可复用Version，批准主体仍变。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| KA3W1 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| KA03 | FM07。静态和当前专业依据完备后才SUBMITTED。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| KA3W2L | FM03。另一Reviewer独立FM03查询得到RootId，再读FM28真实当前Proposal；草稿无Release也可列出。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| KA3W2 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| KA04 | FM08。不同真实principal复核；批准尚未生效。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| KA3W3 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| KA05 | FM09。预览包含完整before/after；新ReleaseRef尚未生产，以null候选占位，不当原件引用。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| KA06 | FM10。Source/Decision→Release→Timeline→Command同Uow，单一commit。原版本/时间线保留。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| KA07 | FM09。明确拒绝，Master/Timeline/UseReceipt零新业务效果；不以失败样例声称实际运行。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| KA08 | FM09。明确拒绝，Master/Timeline/UseReceipt零新业务效果；不以失败样例声称实际运行。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| QR02 | FM21B。来源已rev5，只重披露SourceCut时点观察；currentEligibility恒UNPROVEN。 | 待接续 | WP14-08。在 QR03 跨 Owner 撤权、迟到或失源恢复序列逐步校验 QR02 的原信封。该步须由真实入口执行；源未齐时保留未运行。 |
| QR03 | FM21B。外域离线也只披露既有历史观察；不得补当前许可。 | 待接续 | WP14-08。在 QR03 跨 Owner 撤权、迟到或失源恢复序列逐步校验 QR03 的原信封。该步须由真实入口执行；源未齐时保留未运行。 |
| IR01 | REQUIRED_CONSUMER_INTENT_READ。同一个已暂存Ref改变准确请求值，逐字subject比较拒绝；不能靠各Master本身合法放行。 | 本轮实测 | 外层 UoW 组合用例逐一替换同意图的日期、币种、项目，区分同上下文无事务、另一连接及已结束事务。原生句柄和数据库 xid 均核对。 |
| IR02 | REQUIRED_CONSUMER_INTENT_READ。同一个已暂存Ref改变准确请求值，逐字subject比较拒绝；不能靠各Master本身合法放行。 | 本轮实测 | 外层 UoW 组合用例逐一替换同意图的日期、币种、项目，区分同上下文无事务、另一连接及已结束事务。原生句柄和数据库 xid 均核对。 |
| IR03 | REQUIRED_CONSUMER_INTENT_READ。同一个已暂存Ref改变准确请求值，逐字subject比较拒绝；不能靠各Master本身合法放行。 | 本轮实测 | 外层 UoW 组合用例逐一替换同意图的日期、币种、项目，区分同上下文无事务、另一连接及已结束事务。原生句柄和数据库 xid 均核对。 |
| IR04 | REQUIRED_CONSUMER_INTENT_READ。即使databaseBinding字符串相同，同一DbContext/另一个事务不能读成同Uow暂存证明。 | 本轮实测 | 外层 UoW 组合用例逐一替换同意图的日期、币种、项目，区分同上下文无事务、另一连接及已结束事务。原生句柄和数据库 xid 均核对。 |
| IR05 | REQUIRED_CONSUMER_INTENT_READ。即使databaseBinding字符串相同，同一DbContext/另一个事务不能读成同Uow暂存证明。 | 本轮实测 | 外层 UoW 组合用例逐一替换同意图的日期、币种、项目，区分同上下文无事务、另一连接及已结束事务。原生句柄和数据库 xid 均核对。 |
| IR06 | REQUIRED_RESOURCE_PROOF_CHECK。完整计划包含Machine和父Organization；故意缺Machine门，不能产生正向UseReceipt。 | 待接续 | WP11-39。本卡验证真实机器与祖先来源锁，制造成本 Owner 仍须保存成本效果，验证缺门、新采用及原历史更正的整笔结果。 |
| PR01 | FM04。布尔值遮罩同时不返回原Version/Root/Timeline/Control摘要；locator是独立随机映射，不能确认false/true候选。 | 待接续 | WP14-08。按原例在跨域真实主体、字段披露、模式、定位、撤权或传输丢失链保留前后原件。本轮发票读权及 404 证明只覆盖税票入口。 |
| PR02 | DOCUMENT_HASH_ORACLE_CHECK。两个候选摘要都无法与人类响应任何源摘要比较；完整DEMO原件仅给设计审阅，不代表普通HTTP披露。 | 待接续 | WP14-08。按原例在跨域真实主体、字段披露、模式、定位、撤权或传输丢失链保留前后原件。本轮发票读权及 404 证明只覆盖税票入口。 |
| PR03A | FM03。普通Reader从安全列表取得精确locator，再读字段投影。 | 待接续 | 建议新补充卡（Main FIN-MASTER 字段披露与安全定位）。Main FIN-MASTER 的 FM03/FM04 精确 locator 与递归字段展示。与下游使用证明的读取合同不同，须比对原字段、隐藏引用及同形拒绝。 |
| PR03 | FM04。FieldValue内部SourceRef也受递归原件披露门，不把隐藏机器证据hash透传。 | 待接续 | 建议新补充卡（Main FIN-MASTER 字段披露与安全定位）。Main FIN-MASTER 的 FM03/FM04 精确 locator 与递归字段展示。与下游使用证明的读取合同不同，须比对原字段、隐藏引用及同形拒绝。 |
| PR04 | FM17。仍有history权但requirePartner被遮罩，整份原CommandReceipt的hash/嵌套Ref也隐去；原持久Receipt不改。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| PR05 | FM18。历史回执完整Ref闭包不具备当前披露权即安全整拒，不附原receiptRef。 | 待接续 | WP14-08。按原例在跨域真实主体、字段披露、模式、定位、撤权或传输丢失链保留前后原件。本轮发票读权及 404 证明只覆盖税票入口。 |
| PR06 | FM04。错root/跨Scope/错Actor/随机token都统一不可见；不能只按VersionId忽略绑定。 | 待接续 | 建议新补充卡（Main FIN-MASTER 字段披露与安全定位）。Main FIN-MASTER 的 FM03/FM04 精确 locator 与递归字段展示。与下游使用证明的读取合同不同，须比对原字段、隐藏引用及同形拒绝。 |
| RS01 | FM12。新真实暂停；原暂停命令Receipt只保此时旧TimelineRef，后继发布不会改它。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| RS02W | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| RS02 | FM06。实际FM28前驱给全头；后继独立Proposal/Version，activate=false，不借发布恢复。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| GL30W1 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| GL30 | FM07。静态和当前专业依据完备后才SUBMITTED。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| GL30W2L | FM03。另一Reviewer独立FM03查询得到RootId，再读FM28真实当前Proposal；草稿无Release也可列出。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| GL30W2 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| GL31 | FM08。不同真实principal复核；批准尚未生效。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| GL30W3 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| GL32 | FM09。预览包含完整before/after；新ReleaseRef尚未生产，以null候选占位，不当原件引用。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| GL33 | FM10。Source/Decision→Release→Timeline→Command同Uow，单一commit。原版本/时间线保留。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| RS03 | FM17。当前有权查询原暂停成功回执，仍然返回旧TimelineRef；不把历史回执改成新Timeline。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| RS04L | FM03。另一Reviewer独立FM03查询得到RootId，再读FM28真实当前Proposal；草稿无Release也可列出。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| RS04 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| RS04S | FM08。明确拒绝，Master/Timeline/UseReceipt零新业务效果；不以失败样例声称实际运行。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| RS05 | FM08。RESTORE Subject的timelineRef逐字来自另一Reviewer自己的FM28响应，不能使用fixture私有索引或旧暂停回执。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| RS06 | FM13。真实新Timeline2、当前Control5及已批准RESTORE共同重核，控制6启用；旧Timeline/暂停回执仍保真。 | 前卡已验 | 沿用 WP11-03 合并交付中的逐行证据。沿用 WP11-02 合并版登记。 |
| BR01 | REQUIRED_BP_IDENTITY_READ。同一BP当前身份范围经过真实Owner只读桥给出合法大于2^53的控制版本字符串；节点/边原版本仍准确。 | 待接续 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收）。由 Main 财务专业发布 Owner 联合 ERP 身份源验证准确高位控制版本、核验原件及发布回执。BR04 是 FM17 发布结果，WP11-04 的 FM18 消费回执和 WP11-20 的出款均不包含该结果。 |
| BR02 | REQUIRED_BANK_VERIFICATION_CURRENT。原有权专业Owner新事实恢复同一准确Secret/主体/币种核验；完整原件，演示仍不是真实银行核验。 | 待接续 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收）。由 Main 财务专业发布 Owner 联合 ERP 身份源验证准确高位控制版本、核验原件及发布回执。BR04 是 FM17 发布结果，WP11-04 的 FM18 消费回执和 WP11-20 的出款均不包含该结果。 |
| BR03W | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 待接续 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收）。由 Main 财务专业发布 Owner 联合 ERP 身份源验证准确高位控制版本、核验原件及发布回执。BR04 是 FM17 发布结果，WP11-04 的 FM18 消费回执和 WP11-20 的出款均不包含该结果。 |
| BR03 | FM06。实际FM28前驱给全头；后继独立Proposal/Version，activate=false，不借发布恢复。 | 待接续 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收）。由 Main 财务专业发布 Owner 联合 ERP 身份源验证准确高位控制版本、核验原件及发布回执。BR04 是 FM17 发布结果，WP11-04 的 FM18 消费回执和 WP11-20 的出款均不包含该结果。 |
| BK40W1 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 待接续 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收）。由 Main 财务专业发布 Owner 联合 ERP 身份源验证准确高位控制版本、核验原件及发布回执。BR04 是 FM17 发布结果，WP11-04 的 FM18 消费回执和 WP11-20 的出款均不包含该结果。 |
| BK40 | FM07。静态和当前专业依据完备后才SUBMITTED。 | 待接续 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收）。由 Main 财务专业发布 Owner 联合 ERP 身份源验证准确高位控制版本、核验原件及发布回执。BR04 是 FM17 发布结果，WP11-04 的 FM18 消费回执和 WP11-20 的出款均不包含该结果。 |
| BK40W2L | FM03。另一Reviewer独立FM03查询得到RootId，再读FM28真实当前Proposal；草稿无Release也可列出。 | 待接续 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收）。由 Main 财务专业发布 Owner 联合 ERP 身份源验证准确高位控制版本、核验原件及发布回执。BR04 是 FM17 发布结果，WP11-04 的 FM18 消费回执和 WP11-20 的出款均不包含该结果。 |
| BK40W2 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 待接续 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收）。由 Main 财务专业发布 Owner 联合 ERP 身份源验证准确高位控制版本、核验原件及发布回执。BR04 是 FM17 发布结果，WP11-04 的 FM18 消费回执和 WP11-20 的出款均不包含该结果。 |
| BK41 | FM08。不同真实principal复核；批准尚未生效。 | 待接续 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收）。由 Main 财务专业发布 Owner 联合 ERP 身份源验证准确高位控制版本、核验原件及发布回执。BR04 是 FM17 发布结果，WP11-04 的 FM18 消费回执和 WP11-20 的出款均不包含该结果。 |
| BK40W3 | FM28。完整公开受权workflow读，返回业务ProposalId/revision及准确头；不依赖fixture私有索引。 | 待接续 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收）。由 Main 财务专业发布 Owner 联合 ERP 身份源验证准确高位控制版本、核验原件及发布回执。BR04 是 FM17 发布结果，WP11-04 的 FM18 消费回执和 WP11-20 的出款均不包含该结果。 |
| BK42 | FM09。预览包含完整before/after；新ReleaseRef尚未生产，以null候选占位，不当原件引用。 | 待接续 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收）。由 Main 财务专业发布 Owner 联合 ERP 身份源验证准确高位控制版本、核验原件及发布回执。BR04 是 FM17 发布结果，WP11-04 的 FM18 消费回执和 WP11-20 的出款均不包含该结果。 |
| BK43 | FM10。Source/Decision→Release→Timeline→Command同Uow，单一commit。原版本/时间线保留。 | 待接续 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收）。由 Main 财务专业发布 Owner 联合 ERP 身份源验证准确高位控制版本、核验原件及发布回执。BR04 是 FM17 发布结果，WP11-04 的 FM18 消费回执和 WP11-20 的出款均不包含该结果。 |
| BR04 | FM17。原成功发布回执仍精确指含高位BP控制版本的预览；没有转换、截断或省为null。 | 待接续 | 建议新补充卡（Main FIN-MASTER 专业发布原件验收）。由 Main 财务专业发布 Owner 联合 ERP 身份源验证准确高位控制版本、核验原件及发布回执。BR04 是 FM17 发布结果，WP11-04 的 FM18 消费回执和 WP11-20 的出款均不包含该结果。 |
