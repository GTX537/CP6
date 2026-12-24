# WP04-40 甲段交付记录

本次只接直报。用例由隔离宿主提供内部续段坐标，正式报价 Owner 读取已提交的准确封存版，分别参加 ISSUE 和 ACCEPT 的客户资格检查。Main.QTN 消费原件证明本次资格采用，报价状态仍是 SEALED。它不能当成签发文件、客户同意、订单、付款、信用决定或下一次交易的凭证。

基线为 Main `80585336bce3052891767d5cf202a1555e4d99cf`。定义见 [WP04-40](../../task-plans/WP04.md#wp04-40) 和 [任务定义](../../task-definitions.json)。直接前置 WP02-03、10、13 及 13b，WP04-01、02、03、09、10、13，WP11-03、10、65，WP02-22、WP05-62、WP12-07 在该基线均为 DONE。WP04-13 的受理和保护源码与 ecfb1375 一致。写参加只依据本卡获准的 Main.QTN 原生 ReadCommitted 合同。无迁移、公开接口、前端、身份目录、动作豁免或自动角色授权变更。

## 实际边界

- 仅内部报价入口。报价使用当前会话，按原菜单、动作、组织范围、当前字段、据点和员工复核。204 的 issue 仍为原授权，confirm 仍指审批。query、command.read、customer.decide、price.read、source.read、costbasis.read 只入目录。无受理路径不用 mapping.read。BP 历史页对新消费者只给用途和档案修订等安全摘要。
- 直报须创建时已有独立手工来源。创建操作、原主体、法人、报价根、Offer、手工原因摘要、原正文、客户和当前有效版本全部匹配。既有保护原件没有该来源时不允许事后补贴。旧公开 DTO 不扩字段。生产未注册隔离来源，未提供完整续段、来源或参与证据时无新效果。
- 隔离模拟限组织和外部专业目录、商业价格及税价政策、手工来源、部署登记、账套上下文供应和专业输入。真实 PostgreSQL、当前权限、主写者、伙伴身份及档案、审批流程和投票、应用、工程、估算及原采用、适用银行和汇率走产品代码。用例的目录模拟在测试程序集内，未注册进生产。准确 LINKED 和真实受理留乙段。
- `QTN-STATE/1` 保留原封存链。消费使用独立 `Main.Erp.QuotePartnerConsumption.v1` 和 `QTN-BP-CONSUMPTION/1`，按主体与原键导出物理操作号。受保护命令、效果和审计写入 `cp6_main_owner_v1.operations`，用途写入 `main_bp.use_receipts`。参与者不提交。业务唯一为租户、消费者、报价根、正十进制版本、用途，伙伴原键另按租户、消费者和 UseKey 唯一。
- 原键恢复用新外层事务，先读权再查回，核对受保护命令、主体、效果、准确封存和伙伴回执。提交前另读回本次实际写集。40001 沿用整笔重试，未确认的提交回包丢失返回未知，不凭一次未命中补写。历史读取不重跑当前冻结或撤回的交易资格。无权限或不存在均沿用内部 OBJECT_FORBIDDEN 与 404 合同。

## 写入口和等待位置

下表源码路径相对 `CP6.Core/Services`，迁移在 `CP6.Persistence.PostgreSql/Migrations/Core`。S、X 为同一租户和法人上的共享、排他事务咨询锁。首等位置按竞争对象列出，前序 IAM 已阻塞时不能声称实际先等在后面的门。实测范围另见验证记录。

|写入方及顺序|报价持门和竞争结果|
|---|---|
|身份、角色和菜单变更经 AuthenticationCompletionGateV1 和 PostgreSQL 身份策略触发器，最终 UPDATE cp6_platform_admin_guard_v1.root 单例。|运营事务先取同根，后核当前主体、Scope 租约和最终权限。先提交的撤权使新请求隐藏，消费先提交则保留双方原件。|
|CREATE、PROFILE_APPLY 走 BusinessPartnerWorkspaceV1.Commands 的法人 X、命令、ScopeAsync、伙伴表 SHARE ROW EXCLUSIVE、Scope 行 FOR UPDATE、根、关系及修订。REGISTER、HOLD、RETIRE、RESTORE 也经过同一法人和正式写门。|切换后伙伴先取 IAM FOR SHARE。报价先 IAM，再取法人 S、伙伴表 SHARE、主写者与范围行 FOR SHARE。冻结先赢则拒绝，后赢则只影响新资格。20261120052000 的七表和旧根守卫、身份双触发器、用途不可变及禁截断均核对。|
|旧 BusinessPartnerService.Owner 新建、修改、删除和退休适配经 Commands 的登记分流。ErpCommerceAuthority 在切换后取 IAM、LockLegacyWriterAsync、法人 X。|未登记旧口维持原行为。已登记旧写按原门拦截，包含批写和 COPY，不靠运行时标志代替数据库触发器。真实 M_Base、基地授权和伙伴依赖角色逐个核验。|
|映射 LINK、CREATE_AND_LINK、REPLACE、UNLINK、CONFIRM、CORRECT_CURRENT 经 MappingCommands 的法人 X、命令、槽、反向认领与目标。投递和对账完成经 MappingDelivery、MappingReconcile 取 X。|共同法人门与直报 S 互斥。甲段无映射参加，不能用空账户推导直报。20261120114000 的十表和九表保护、后继映射及纠错双序证据留乙段。|
|旧银行、额度、链接、账套成员与上下文经 BusinessPartnerFinanceReferenceReader 的 SHARE NOWAIT。原生银行经 GlAccountWorkflowOwnerV1 的账套门、BankSources 的伙伴与文件门。|按档案取得链接，按身份版 EnlistAsync。账套必须为当前 REAL 环境和同法人。GlAccountScopeGateV1 用 pg_try_advisory_xact_lock 避免反序等待，禁止 S 升 X。仅证明真实引用，不执行付款或授信。|
|C03 经 ErpRequestHandler 的 Serializable、IAM、消息键，ErpQuotationOrderFactory 经 BP 法人 S、映射和 Main.Sales，再取估算、产品与旧报价。|未切换路径保留。两个 S 可共存，业务坐标独立，不能借用 C03 凭证。|
|PurchaseRequestSourceOwner 和 RfqRevisionOwner.Selection 先核供应商、来源、财务，经 Main.Pur 使用 PURCHASE_NEW_SOURCE。CreditBookingLocksV1 先 IAM、BP、命令、适用映射，再采用 Sales 用途。|旧 EnlistAsync 保留 Serializable 及原消费者白名单。未增 RELEASE 或信用用途，未改变重放和晚失败语义。|
|CommercialIntakeService.Receive 先交接根再事件/意图，Read 先根再请求，Decision 落受理和结果，Work 先发布再取根。|本次明确拒绝有源，不调用先写的发布链。准确受理、冻结路由、同库同连接和首等留乙段。|
|报价 SAVE、SUBMIT、正向 APPLY、SEAL 按适用来源、审批、技术、估算、根加锁，RECEIVE 读 OA，REVISE 清工作头。审批入站锁报价根，FSC 先 EST 再报价。|专用消费按 IAM、原键、BP、运营图、商业与适用 FX、OA、I07、EST、报价根取得门。最后核当前头和准确封存，沿父摘要和强标签追到送审前驱，按原稿号与修订核编辑人、提交人、投票人和代理人。改稿不抹旧消费。|
|工程政策、决定和撤回经 EngineeringQuoteOwnerV1 的政策及裁定根。估算撤回经 EstimateVersionOwnerV2 的草稿根和 Control。汇率经 FxPublicationStoreV1 的准入门与上下文。|锁齐后重读原版本、原率、用途、工程和估算采用，不取下一版，不重写 EST，不用 F09。首次业务写前排除本事务和已释放保存点内的自写，提交前复核期限与授权。|

## 原验收和后继

|原验收|甲段检查|剩余出口|
|---|---|---|
|BP031、045，Q060、071、119、152|直报两用途、共同提交、只读恢复和历史裁剪|本卡乙段补准确受理及映射，四格联验。WP04-41 和 WP04-11 接完整业务效果。|
|Q075、084、162|并发原键、确认中止、丢回包、撤写、同根及保存点|本卡乙段补交接、账户和映射准确修订及纠错竞争。|
|BP030、038、040，Q061、063、081、168|冻结、角色与基地、财务、工程、估算和终检|本卡乙段补错误映射及有源全链。|
|BP032、043、044，Q167、173|身份、异体、换键、反序、暂存和旧消费端|本卡乙段补受理与映射写者对照和跨来源联验。|
|Q128、168|按实际送审谱系查分离、批准和应用|本卡乙段仍须在有源链重验，不能用封存后的工作头替代原稿。|

直接依赖边只有 WP04-40 → WP04-41 与 WP04-40 → WP04-11。前者负责来源保存、复制、封存、认领、模板、PDF、签发及 H06，后者同时采用两卡，负责客户决定、停止、更正、恢复、F08 和整链联验。WP04-12 经 WP04-11 接 H07 与独立 Sales 用途。甲段不关闭整卡、原目标或修订，不放行下游。


## 关键核对和故障证据

原件被保护在报价自己的日志中。相同编号换动作或正文时，先按原主体和当前披露权核实原件，再答异体冲突。只读 CheckPartnerAsync 沿用实际准入流程，写入前停止。REGISTERED 可查原件，CONFLICT 只提示原意图不同，REJECTED 给出当前拒绝原因，UNKNOWN 无法证明，NOT_OBSERVED 只说明此时未观察到登记。任何后四种答复都不能抹去先前结果未知的命令。撤写留读仍可查回。没有客户端状态变更。

|比较对象|校验位置|缺字段处理|
|---|---|---|
|主体、环境、操作、原请求及审计|FormalQuoteOwnerV1.PartnerUse.cs 的 PartnerOriginal，按同一操作定位原请求、效果、对象和审计|无记录守读门，原件缺失或矛盾不返回成功。|
|来源、封存和审批|同文件的 ReadSeal、PartnerSession，FormalQuoteStoreV1.Trace 与 QuoteApprovalParticipantV1.RecheckSealed|无创建来源、错主体、缺父摘要、缺决定或应用、替换审批人一律拒绝。|
|伙伴、用途、档案和身份、财务链接|BpUseParticipant.Quote.cs 的 PrepareQuote、RequireQuoteReceipt，BusinessPartnerWorkspaceV1.Use.cs 的 QuoteDependencies 与 ReadQuoteFinance|无范围、角色、版本、链接或当前读证据不披露或拒绝。用稿件档案版本定位保护体，用真实身份版本参加财务核验。|
|工程、估算和汇率|FormalQuoteOwnerV1.Technical、FormalQuoteEstimateV1.RecheckQuoteUse、FormalQuoteOwnerV1.CheckPartnerRate|无工程原件或版本、采用、披露、币对、期限、用途任一不符均拒绝新效果。|

隔离证据根为 `D:/CP6-test-artifacts/WP04-40/a-20261224T131821Z/`。用例在 CP6.Tests/Erp/QuotePartnerUsePostgreSqlTests.cs 和 QuotePartnerUseRacePostgreSqlTests.cs。以下锁地址仅标识该次隔离实例。

- `verify-N1/results/p001.trx` 的 Core_two_real_uses 由第二连接读取两侧行事务号，按 pg_walinspect 的外层 COMMIT 和子事务集合核对。分别提交两次，冻结后读取两份原件，报价仍为 SEALED。历史不泄露报价标识。
- `verify-N5/results/p001.trx` 中，冻结先行的阻塞进程 22076、等待进程 20780，消费先行的阻塞进程 38628、等待进程 44248，首等均为 transactionid ShareLock，事务号分别为 1385 和 1652。同键竞争为 39908 阻塞 27500，事务号 2668。这里的先行门是 IAM 单例。每次整笔尝试只执行一次报价根加锁，两个已确认中止、一个晚失败、再一次中止和一次成功共五次，未观察到第二笔用途。另模拟单边写入被拦截、审批人提交前撤权和提交后断线。
- `verify-N6/results/p001.trx` 单独观察同一法人咨询锁 1337472710/1400801424。共享先行时 13916 阻塞 32704 的 ExclusiveLock，排他先行时 34384 阻塞 42072 的 ShareLock。不同法人可先取得锁。两种顺序各取一次同根，回滚保存点后计数为二。原件表的认证触发器见 20261022061500:27–28。
- 首轮失败保留在 `seal-red`、`probe-N2`、`probe-N4` 和 `probe-N6`。目录预期先失败，仅补动作后转绿。伙伴先建样再绑定工程法人修订，用 20261027230000:80 的现有身份采集函数对真实根复采，避免直接更改已归属的根。审批人停用先查当前启用状态再查授权，避免把停用误报为认证服务不可用。保存点内先在另一连接直接观察已提交原件，回滚后再走完整查回，防止原件写者自己持有的 IAM 门造成等待。上述修订均已在相关组复验。

## 验证口径

十项目清单在证据根 AllProjects.slnx。每一步先设 HEAVY_WAIT=14400，经 D:/CP6-local/tools/heavy-guard.ps1 加 WP0440-A- 步骤名排队。构建使用 dotnet build AllProjects.slnx -c Release /m:2，最后一次增量加 --no-restore。build1 验封存组合和动作红态，build2 验两用途和目录，build3 加资格、审批、并发和锁探针，build4 包含前述修订、只读核对与审计复核。前四次各 321 条警告。build5 仅两个测试文件变动，增量 241 条警告。五次错误均为零。未改既有依赖警告。产品输入见 build4-source.sha256 和 build5-source.sha256。

测试用 eng/development/run-cp6-tests.py，--configuration Release --pg-bin 指向本机 PostgreSQL 18，--ports 55952-55999 --jobs 1 --timeout-seconds 900 --no-build。调度器对 CP6.Tests/CP6.Tests.csproj 使用 --no-build --no-restore。每组的筛选、实际发现和结果分别见 groups.json 或 R7-fx.filter、分组目录的 partitions.json、summary.json 和 results/*.trx。验证只取最新适用结果，同一用例多次运行仅计一次。

|组|通过项|证据与范围|
|---|---:|---|
|N1|3|verify-N1 直报两用途、真实封存、来源和续段缺失|
|N2|7|verify-N2 与 finish-N2more。真实银行、档案和身份异版、账套及成员、准确汇率、主写者、供应商、依赖、工程与估算。提取银行夹具后重新验证的银行用例只计一次。|
|N4|2|verify-N4 首版和后继版，编辑、投票、应用错绑与撤权|
|N5|5|verify-N5 同键及冻结双序、确认回滚、缺单侧写入、终检失权、丢包重连|
|N6|4|verify-N6 错事务、反序、保存点、重复业务、隐藏、标签和锁计数|
|N7|2|probe-N7 旧 EnlistAsync 的用途与隔离拒绝，后续更改没有触及该方法或这项用例。finish-N7order 为 RFQ 规范序列化的两个顺序对照。|
|R1、R2、R3|34、12、6|verify-R1 至 R3，旧报价原件、伙伴、C03、映射历史和身份|
|R4、R5|12、18|verify-R4、R5，估算、工程、审批入站和回执|
|R7|10|verify-R7 的 4 项与 verify-R7fx 的 6 项。后者在嵌套类 FxHistoryAdmissionPostgreSqlTests 中，单独按实际类名筛选。|
|R8|5|verify-R8 首次 4 通过、1 失败。finish-R8retry 只重跑失败项，1 通过。详见下文。|
|R9、R10|5、24|verify-R9 信用。verify-R10 的 23 项和 core-early/results/p001.trx 的 1 项精确授权预期，种子和该断言未再变更。|

### 采购基线风险

原采购用例 `WP07_03_selected_quotes_freeze_exact_basis_successor_preserves_selection_and_submission_protects_all_grants` 在 CP6.Tests/Pur/RfqCommercialFlowPostgreSqlTests.cs:466 假定第一条输入报价行仍排在比较结果首位。产品在 RfqRevisionOwner.Inquiry.cs:87 产生随机行标识，RfqRevisionOwner.Store.cs:358 用 CanonicalContent，RfqCommercialWire.cs:203 按 rfqLineId、quoteVersionId、quoteLineId 排序 candidates。用例 459–467 却用 options[0]、options[1] 断言。首轮首项 reasons 为空，单独复跑通过。首次运行未保留两个随机行号，因此该次具体次序为推断。两种固定顺序对照已验证撤回原因跟随业务键，不能以复跑通过宣称原测试已修复。采购相关六个文件 Git 对象均与基线一致，见 rfq-baseline.txt。建议采购责任方按业务键定位后断言，本卡未改采购源码或旧测试。

### 结果和未覆盖项

按用例去重后，甲段新增 23 项、旧口 126 项，合计 149 项通过，0 跳过。checked.json 内 18 个成功组共 145 项，其中银行夹具变更前后重复一项，另计 verify-R8 首次已过的 4 项和 core-early 的目录精确断言 1 项。核对调度器实际发现数、退出码、未执行数、每个分组的 TRX 摘要和计数。首轮失败的步骤保留原退出码，不算整组通过。

- 追加的银行竞争见 finish-N2more/results/p001.trx。进程 44096 持有共享表门，43152 在 Fin_BankAccount 的 relation RowExclusiveLock 上等待。反向先持银行写表门时资格读取按 NOWAIT 拒绝，未留下用途。另验同账套两序即时退出、拒绝共享升排他、主写者 READ_ONLY、覆盖不全、先查空后另一连接提交再撤写。
- 未运行 N3、R6 和有源宽度联验。未运行整仓全量、外部系统、生产专业来源、发包、部署、迁移、Actions 或远端采用。没有新增对外 HTTP 或页面，未做双版本 HTTP 重放、统计耗时同分布证明。没有为每条旧写者逐一留存双向阻塞进程记录。未实测的旧写者首等顺序只据代码列出。原生付款银行和信用沿用原接口回归，本卡直报专项以真实收款银行为样本，未据此声称完成付款、授信或客户决定。
- 本提交只供本机总控复核甲段。独立复核、版本采用、登记、分支处置与席位释放由总控执行。
- 补充银行并发实测见 finish-N2more/results/p001.trx。阻塞进程 44096，等待进程 43152，首等位置为 Fin_BankAccount 上的 relation RowExclusiveLock。
- 交付前本地 origin/main 前进至 `9e416f90a6df1b1dfbb5dc6957bb8206a014a0d6`，相对派工基线仅新增 WP10-59 的合入，24 个变化路径与本卡 18 个路径无交集，含仓储迁移及身份目录变更。按派工保留既定基线。未接合该提交，未对接合结果运行测试。
