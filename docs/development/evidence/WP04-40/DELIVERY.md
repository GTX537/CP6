# WP04-40 正式报价签发与接受的伙伴资格

## 整卡边界

甲段已随 Main #1534 合入。本次乙段基线为 `1981ae0e394a2ec6df2a627dfd6b1cb0866d60c6`。按[任务定义](../../task-definitions.json)和[单卡计划](../../task-plans/WP04.md#wp04-40)，正式报价 Owner 对真实封存版本分别消费一次客户资格。ISSUE 使用 SALES_NEW_SOURCE，ACCEPT 使用 SALES_CONFIRM。两者各有独立的操作号、用途号和效果号，消费者均为 Main.QTN。受保护的消费、原命令、审计及伙伴用途由外层一次提交。报价仍处于 SEALED，消费结果不能证明对客签发、客户同意或下一次交易资格。

乙段仅增加同连接 ReadCommitted 受理与映射核查及隔离用例。沿用甲段的权限目录、事务、原件、状态、真实审批与工程估算入口。没有新增 HTTP、DTO 字段、迁移、表、授权、生产模拟、前端或台账变更。旧订单和信用仍须使用 Serializable，采购与原 EnlistAsync 的允许身份和错误语义不变。下面的甲段记录保留当时的基线、文件行号和原始失败情况。整卡结论以本节和乙段实测为准。

### 来源和映射核对

|判断|本次核对和缺证处理|
|---|---|
|创建与来源|FormalQuoteStoreV1.Append 仅在创建或复制时调用可信提供方的 AtCreation。新有源消费只接受 CREATE 的 MAIN_INTAKE / INTAKE。沿用保护体中的 Id、Version、IntakeId、AccountId、Offer、Quote，分别表示交接根、请求版本、受理业务键、账户、报价键、报价根。IntakeId 按 OPP-INTAKE/1 保留文本键，兼容旧 JSON 字符串与空值。来源摘要合并创建正文摘要、原请求和原结果的实际字节摘要。客户、创建人、原操作、环境、证据模式、法人、受理事由和版本必须匹配。手工只能是明示的 MANUAL 且无受理和账户。没有创建证据的旧报价不可回贴。|
|当前读权|FormalQuoteOwnerV1.PartnerSession 先核身份、范围、读门和原键。原键命中先核当前报价、伙伴、估算和财务披露权。有源原件另核 commercial-intake 的 query、result、法人、可见字段及 BP mapping.read。撤权与未命中沿用内部 404 / OBJECT_FORBIDDEN。恢复不依赖映射仍有效或客户仍可交易，不能借异体冲突越过读门。|
|受理原件|CommercialIntakeService.QuoteSource 用报价原连接和原生事务核同库，沿用 HoldAsync 的授权规则、LockRoot、Find、Lookup。核首版冻结路由、交接根绑定、原请求和意图、当前槽、DECIDED、ACCEPTED、责任受理、需求保护体、决定审计、原命令及唯一 OPP-INTAKE/1 结果。原请求和原结果的账户与来源坐标须完全一致。替换、后续结果、失效、缺行和错绑均拒绝新用途。只读路径不调用 AsUser、RegisterWithinAsync、发布或发号。|
|伙伴映射|ErpOrderAuthoritativePartnerUseSource.ReadQuoteAsync 和旧入口共享选取核心。先核法人共享门、主写者与触发器，锁准确槽、反向认领、使用守卫以及两项启用的权威登记。BusinessPartnerWorkspaceV1.HoldQuoteMapping 复算语义摘要，核规范事件、同组织、原账户响应及签认、ACTIVE、唯一 LINKED 候选和当前决定。映射修订对应映射事件，决定位置对应签认，账户业务版对应观察与守卫。均按准确值核查，不借用投影、不按浮点比较。缺项、冲突、失效或出现更晚决定均拒绝。|
|共同期限与提交|沿用 PartnerValidation 的数据库取时。取得所有门后、两侧暂写及最终权限复查后，分别在同一时点核对受理登记、来源、账户观察、签认、报价、工程及财务期限，截止时刻不再放行。BpUseParticipant.Quote 只用已持门完成一次登记。用途表账户及映射修订与原件逐项相等，回执保留交接、受理、账户、决定和规范事件引用。回执摘要与报价证据、业务效果和审计互相绑定。|

### 乙段 R1 受理号与保存点

报价仅在识别受理号时复用 `CommercialWireV1.RequireKey`。上限是 128 个 Unicode 标量。空值、空串、全空白和控制字符无效，非全空白原值可含首尾空格。创建来源、受理表的 `text` 键、保护体、OPP-INTAKE/1 和用途依赖都按原值传递和比较。旧 UUID 字符串仍作为文本业务键。通用报价 Code 与受理入库规则保持原样。

每次外层尝试的 `PartnerValidation` 只保存一份当前受理证明和一份当前映射证明。受理按原交接锁代次判断，映射另有随事务回退的标记，因为保存点可能在两次取锁之间。同代重复读取不能延长受理租约。回退后旧登记继续阻止提交，直到同一交接根完整重取并复核对应原件。映射曾经参加时，单独重取受理不足以提交。旧句柄仍核自身代次。历史查回没有交接锁，保留独立的权限和期限复核。

开工头 `112089f0a8e7e1635395389f6d102461dd96f806` 的四条新增用例均复现失败。修订后 `green-Source/results/p001.trx` 的 12 项全部通过。第 19 行覆盖 126 个扩展汉字加首尾各一空格，从真实受理到 ISSUE、ACCEPT 和两次原键恢复，另核 129 标量、旧 UUID 和空值。第 16、18、20 行覆盖租约更新、未重取、换根、失败、再次回退、仅回退映射、旧句柄、历史读和撤权。第 9、23 行分别验证映射到期整笔回滚和交接锁计数。证据根为 `D:/CP6-test-artifacts/WP04-40/b-r1-20261225T193024Z/`，下方乙段初次交付的行号和计数保留原口径。

修订版按影响实跑 19 项，全部通过，无跳过。除主组外，拒绝组 1 项、双连接竞争 4 项、兼容组 2 项。四种映射操作的两种先后共 8 次均观察到 transactionid ShareLock。见 `run-counts.json`、`green-Race/results/p001.trx` 和 `run-methods.txt`。另按方法去重保留历史覆盖 215 项，见 `reuse-counts.json`，不计入本轮实跑。

### 有来源报价的部署前提与有效期

新用途在同一连接读取受理原件。数据库角色需要 `erp_integration` 的 USAGE 及以下九表的 SELECT。交接定位涉及 `ic_inbox_v1`、`ic_slot_v1`、`ic_handoff_v1`、`ic_request_v1`，决定及原结果涉及 `ic_decision_v1`、`ic_intake_v1`、`ic_result_v1`、`ic_command_v1`、`ic_execution_v1`。还须具备既有映射读取权限，并能在 `main_bp` 的 `mapping_slots`、`mapping_reverse_claims`、`mapping_use_guards`、`mapping_authorities` 取得共享行锁。

乙段独立复核的 `VB40_Role_staged_read_and_lock_permissions` 证明，仅有直报夹具权限会在受理读取处得到 42501，补读权后四张映射表只给 SELECT 仍不能取锁。隔离库逐表补单列 UPDATE 只用于定位缺口，不可照搬为生产授权。部署前须核实实际角色、最小授权和隔离边界。本轮不加授权或迁移，也未核验线上角色。

映射资格仍取原映射修订引用的账户观察，有效期 10 分钟，截止时刻起拒绝新用途。同版 CONFIRM 即使带来更新的观察也不会续期。独立复核的 `VB40_Confirm_with_fresh_account_does_not_renew_original_observation` 已在原观察截止时验证拒绝。WP04-41、WP04-11 接入长周期报价前须先确定如何更新资格证明。既有提交的查回仍按当前披露权办理。

### 乙段锁序与写者

|写者|先后及等待位置|
|---|---|
|受理入站、决定、结果|Receive 先持交接根再取事件和意图，Decision 在同根写决定与结果，Work 的发布入口会先写。报价先 IAM 和报价命令门，只有新用途才在进入伙伴门之前取同一个 ic-handoff 事务咨询锁。锁后重验只读原件。已提交历史不重启决定。|
|LINK、CREATE_AND_LINK、REPLACE、UNLINK、CONFIRM、CORRECT_CURRENT|写者先持 IAM、法人 X、命令，再锁槽、按伙伴顺序锁反向认领并核目标。报价取法人 S 后对槽、认领、使用守卫取 FOR SHARE，保护当前客户、角色依赖、基地、财务，再锁运营图和审批、工程、估算、报价根。20261120114000 的十表法人写门与九表原件保护分别核触发器名称、函数、时机、事件及启用状态，重叠表两项均要成立。|
|投递、对账、纠错|MappingDelivery 和 MappingReconcile 分步领取并在完成时持法人 X。真实 CORRECT_CURRENT 依赖冲突投影、原事件、覆盖和审批决定，不能在无冲突时预制纠错。报价先行的这一序从对账写入开始竞争。报价不拿投影代替规范映射。|
|旧入口和其他共同门|C03、信用保留原 Serializable 前置，报价只在专用入口使用 ReadCommitted。无来源路径免受理和映射。员工在最后一次版本检查后的停用，由第二连接先提交，再放行报价提交，下一次动作重新判断。其余逐写者顺序及物理表见下方甲段与 R1 表。|

### 验收与直接后继

|原验收|本卡证据|剩余出口|
|---|---|---|
|BP031、045，Q060、071、119、152|直报和准确映射各两用途，真实封存、共同提交、冻结后恢复，回执不可复用|WP04-41 接保存、复制、封存、认领、模板、PDF、Q17 与 H06。WP04-11 采用两卡完成客户决定。|
|Q075、084、162|同键竞争、确认中止、失联后原键查回、角色与来源精确修订、同根及保存点|WP04-41、WP04-11 在各自完整业务提交与恢复时复验。|
|BP030、038、040，Q061、063、081、168|资格冻结、错误映射与来源、角色、基地、财务、工程、估算、撤权及期限不满足时零新效果|WP04-11 负责停止、更正、恢复、F08 与整链联验。|
|BP032、043、044，Q167、173|身份、隔离、错连、异体、漏门、反序、自写、回执配对及旧调用者核对|两张直接后继均须保留原合同。历史和纯读不登记新用途。|
|Q128、168|从真实 SUBMIT 前驱重建编辑人和投票人分离，首版和后继版均核应用与当前资格|WP04-41 和 WP04-11 在最终决定点继续复核。|

任务定义中的直接后继只有 WP04-41、WP04-11。WP04-12 经 WP04-11 续接 H07 及 Sales 独立用途。此处不宣布整个 ERP-BP-01 或后续目标验收完成。

### 乙段实测与证据

证据根为 `D:/CP6-test-artifacts/WP04-40/b-20261225T091916Z/`。T、X 分别指 CP6.Tests/Erp 下的 QuotePartnerUsePostgreSqlTests.cs 和 QuotePartnerUseRacePostgreSqlTests.cs。四格中的“通过”只表示伙伴资格消费。每格均从真实创建、保存、送审、OA 任务投票、接收、应用和封存进入。第二连接查两侧行及审计，按 WAL 外层提交与子事务号核同提交。只读检查不登记，冻结后同键同体与原键查询均返回原件，两动作共两条用途，回执不得复用。

|来源|动作及用途|结果|实测原件|
|---|---|---|---|
|直报|ISSUE / SALES_NEW_SOURCE|通过，账户和映射均为空|T:42，green-N1/results/p001.trx|
|直报|ACCEPT / SALES_CONFIRM|通过，独立命令及效果|T:42，green-N1/results/p001.trx|
|真实受理、准确 LINKED|ISSUE / SALES_NEW_SOURCE|通过，受理、投递、映射及签认行保持原样|T:334，final-N3main/results/p001.trx|
|真实受理、准确 LINKED|ACCEPT / SALES_CONFIRM|通过，独立用途与回执摘要|T:334，final-N3main/results/p001.trx|

- T:112 起的 QuoteIntake 在隔离库按租户、法人、签发身份、版本、字段及有效期模拟 CRM 传输、外部资格、发号和部署登记。映射签发机构用既有隔离桥，最小接线允许按报价法人建样，旧默认仍为 JP-A。外部使用守卫先在独立事务持法人排他锁写入。Main 入站、授权、执行保护、决定、受理、原结果、观察和映射命令均走真实产品代码，消费方从数据库重新读取。测试没有向生产注册提供方。
- T:386、415、436、488、530 依次覆盖未接受、错绑、空账户、错版、错摘要、过期、停用、缺槽或守卫、错组织、冲突、缺决定、账户版本错一位、后续结果、撤权和最终截止点。后续结果用独立连接在同一交接根下注入无法证实的第二条目录行，确认不再使用旧结果。它不是实现新受理纠错命令的证据。X:211 的真实补件从 NEEDS_INFO 进入第二版 ACCEPTED。撤销 result 时不披露原件，恢复读权后查回原结果。
- X:332 对首版及再送审后封存版逐一核真实编辑集合和投票人，替换前驱、改为封存工作头、换主体、应用错绑和投票人撤权均拒绝。QTN 的审查依据仍为 FormalQuoteStoreV1.Trace、Editors 及 QuoteApprovalParticipantV1.RecheckSealed。X:1099 对员工停用的后手顺序先等待独立更新完成，确认报价仍未完成再放行。
- `final-N3race/results/p001.trx` 的八次竞争均真实等待在 IAM 单例的 transactionid ShareLock。按映射先、报价先的顺序，UNLINK 为 1427、1725，CONFIRM 为 2595、2881，CORRECT_CURRENT 为 2024、2305，REPLACE 为 3168、3462。解除、纠错或换指先提交时旧证据不能产生新效果。报价先提交则保留修订 1 的原件，后续旧证据被挡。CONFIRM 不改变映射版，两序均可继续。阻塞进程和等待进程见上述 TRX。独立法人 S/X 双序首等为 4016744888/75602769，见 green-N6。X:211 另证交接根等待 1183997615/81530747，见 final-N3main/results/p001.trx:19。
- 首次编译因测试局部变量重名失败，red2 编译后真实 LINK 推进法人修订，工程拒绝旧版。将建样顺序改为先 LINK 后工程选版，red3-Red/logs/p001.test.log:6–8 在甲段原入口复现 QUOTE_SOURCE_UNAVAILABLE。接入后 green-N3main 转绿。追加的 X:166 在 probe-Fences/logs/p001.test.log:18 复现保存点回滚后旧证明及异连接未被拒绝。定稿把受理证明绑定到原上下文、事务、主体和交接锁代次。沿用 OwnerAdmissionLocksV1，事务本地设置只作协调，不写业务表。final-N3main/results/p001.trx:12 证明两种误用均被拒绝，同根重复触达登记一次，回滚重取累计二次，旧证明仍失效。

### 验证与复用口径

逐次经 `heavy-guard.ps1 WP0440-B-步骤`，等待上限 14400 秒。证据目录的 guard.ps1、run.ps1、groups.json 和 AllProjects.slnx 保存命令及十项目清单。构建使用 `dotnet build AllProjects.slnx -c Release /m:2 --no-restore -v:minimal`。red、red2、red3 分别为首编和两项夹具修订，green 为首次接入，probe 为新增探针，final 为受理证明修订。定稿 0 错误、318 警告，未处理范围外警告。通过 eng/development/run-cp6-tests.py 使用 PostgreSQL 18、55952–55999、Release、--no-build、--jobs 1、每组 900 秒。没有超时或跳过。

|计入来源|通过数|覆盖和复用依据|
|---|---:|---|
|green-N1、N2、N4、N5、N6、N7|43|依次 3、17、5、10、6、2。直报、权限、财务、工程估算、审批、锁、恢复与身份隔离。|
|final-N3main、N3negative、N3race|13|依次 8、1、4。定稿覆盖全部有源用例，替代此前 N3 和探针同名结果。|
|green-R1、R2、R3、R6、R9、R8retry|88|依次 34、12、6、30、5、1。报价原件、伙伴和 C03、映射与历史、受理、信用及已变更的采购单项。|
|probe-Recovery|3|受理后版先到、补缺口、冻结路由及恢复。|
|甲段 R1 分组原件|83|工程、估算切点及计算、估算版本 9、10、8，审批 18，财务 10，采购未变四项 4，权限与外层 24。只作为既有覆盖，不计入本轮执行。|

本轮按实际影响去重，147 项通过，0 失败、0 跳过。共核对 56 个 WP0440 方法。coverage.ps1 对照基线、退出码、发现数、执行数、TRX 摘要、重复方法和源码声明。详见 coverage.json 和 coverage-methods.txt。定稿对 green 的变更集中在只供有源调用的受理证明、映射入口的主体参数和独立测试夹具，未改变直报和旧消费者路径。green-files.txt、probe-files.txt、final-files.txt 保存对应输入。

复用目录为 `D:/CP6-test-artifacts/WP04-40/r1-20261224T184419Z/`，接合版 `8341d0ee07940066b55ba385a98854cf8e7def26`。R4、Calc、Estimate、R5、R7、R8、R10 仅取未受本卡改动影响的方法。基线间公共终检增加库位类型窗口，报价不登记库位类型，仍在共同权限终检后检查报价期限。相关真实链在本轮重验。原 R8 整组为 4 通过、1 失败，排除失败项。当前基线 RfqCommercialFlowPostgreSqlTests.cs:460–472 已改为按报价行号定位，green-R8retry 按新输入通过。这一结果取代下方历史待复验说明，本卡没有修改采购逻辑或断言。

本轮未跑全仓、外部真实 CRM、生产签发机构、部署角色全集、真实库迁移、对客发文、H06、H07、客户端或线上检查。没有为所有旧入口重录双向等待或证明 HTTP 响应耗时分布。受理结果后继的负向探针只证明消费拒绝。旧普通角色测试限原直报权限，不能推断生产映射角色的最小授权。仅本地交付，独立复核、远端采用、台账、分支处置和席位释放由主总控安排。

## 甲段首次交付记录（历史）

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

## 甲段 R1 修订和接合

本轮只修四处，整卡状态及原验收剩余出口不变。甲段起始提交 `cd7742a05c1e4e6257eda10a975603399b629567`，产品单独提交 `608d41c5141cbf6356874e3b65bf6d4e70f42c1c`，正式用例提交 `43dcf99ecbbf0e22dcbaab4ef16c6940cf59db5a`。核对目标变动的测试分部类，未发现重名。使用本地已有的 `7962ee0ea5d321781086e1a2e4b7c5cfd331e7cc` 普通合并，无冲突，接合提交 `8341d0ee07940066b55ba385a98854cf8e7def26`。相对目标的 20 个路径与甲段 18 个原路径加 R1 点名的两个文件一致。所有产品和测试的 Git 对象在接合前后相同。未访问远端。下列证据取代上文甲段首次交付中对应的验证和未接合说明，其他边界沿用。

证据根为 `D:/CP6-test-artifacts/WP04-40/r1-20261224T184419Z/`。用例来自本轮新增、甲段候选及独立复核的三份隔离探针。专业输入仍只在测试内模拟。真实业务调用从创建、送审、审批、应用和封存进入，未用模拟决定替代真实 OA，未新增生产注册。

### 报价状态路径

这里的签发和接受仅指甲段的伙伴资格消费。正常批准链为 SUBMIT → RECEIVE(APPROVED) → APPLY → SEAL。新用途还须命中当前封存版、准确手工来源、全部资格及期限。表中 T、X 指 CP6.Tests/Erp 下的 QuotePartnerUsePostgreSqlTests.cs 和 QuotePartnerUseRacePostgreSqlTests.cs，测试名省略 WP0440_ 前缀。路径在改动前列入证据根 paths.md。

|实际路径|何时能签发或接受|用例|
|---|---|---|
|CREATE → 一次或多次 SAVE → 正常批准链|准确手工直报可以。旧号导入、无创建原件、受理来源均不能走直报，旧版可按原读权查回。|T:40、88、540、769，Core_two_real、Gates_Legacy、Gates_consistent_intake|
|COPY → 重新选源和工程复核 → SAVE → 正常批准链|复制不继承原根来源。新根无独立创建来源时两用途都拒绝。|T:714 Gates_Copy|
|RECEIVE(APPROVED) 或正向 APPLY 后 REVISE → SAVE → 正常批准链|前一决定已放弃，重审后才可用。重复 SEAL 的 NO_CHANGE 不增加修订。|X:756 Approval_rejected，Decided、Revised|
|SEAL → REVISE → SAVE → 正常批准链|旧事实保留，新用途只认后继当前版并重核投票资格。|T:241 Approval_new_sealed_number|
|OA 退回发起人 → WITHDRAW → RECEIVE(WITHDRAWN) → APPLY → SAVE → 正常批准链|工作流为 RETURNED 时，报价仍为 REVIEW，不能改稿。正式撤回后才可改稿重送。|X:756 Returned，T:332–352、410–423|
|SUBMIT → 可选 WITHDRAW → RECEIVE(REJECTED) → APPLY → SAVE → 正常批准链|拒绝轮不能封存。改稿重审后可用。|X:756 Rejected、PendingRejected|
|SUBMIT → WITHDRAW → RECEIVE(WITHDRAWN) → APPLY → SAVE → 正常批准链|撤回生效后旧轮不可用，重新批准并封存后可用。|X:756 Withdrawn|
|OA 已经批准，报价依次 SUBMIT → WITHDRAW → RECEIVE(APPROVED) → APPLY → SEAL|待撤回请求没有改变已生效的 OA 决定。两用途都可提交并恢复。|T:503 Approval_Pending|
|未知跳转、前驱错绑、撤回人或版本替换、错轮、错应用、审批人员错绑|拒绝。真实原件在隔离库产生，负例在内存中替换已解封的链节点。|X:110、938 Approval_wrong、Approval_pending_rejects|

原实现按固定位置取 SUBMIT，导致 WITHDRAW_PENDING 后收到既有批准时误报原件损坏。FormalQuoteStoreV1.cs:97–156 校验逐条相位、父摘要、强标签和修订，RECEIVE 前只允许同轮出现一次 WITHDRAW。QuoteApprovalParticipantV1.cs:106–127、297–361 用登记时的主体、权限版本、命令、事由、提交标识和冻结前后行版本复算撤回事实和完整待撤回状态，再按真正的 SUBMIT 前驱重算评审快照、投票人分离、决定及应用。最终决定以同一轮的 OA 原件为准。

### 期限核对

旧路径用多个应用时点，ValidatedAt 还早于运营图。报价专用事务现在按每次重试重新收集受保护的输入。下表中的共同时间为本连接 pg_catalog.clock_timestamp()，不采用事务开始时间。初步选源与 I07 读取也从当前连接取时。锁后第一次整体核对用于生成消费原件与伙伴回执。两侧暂写、所有回调、最终主体和权限复查之后，再读适用账套期限和员工版本，重新取时整体判断。第二次失败由外层整笔回滚。

|输入|共同时间的判定和依据|
|---|---|
|直报创建来源|当前持门原件等于创建时绑定的完整来源，且时间严格早于 Origin.ValidUntil。FormalQuoteOwnerV1.PartnerUse.cs:235–242、260–261、272–278、294–299。|
|封存报价及商业来源|FormalQuoteRulesV1.Calculate:111–124 复算准确正文及来源，时间严格早于 ValidUntilUtc 与 Sources.ValidUntil。十分钟选源票是草稿至封存的条件，未新增封存后的选源票限制。|
|价格|同一 Calculate:148–157 逐行复核，价格起点包含，非空截止排除。手工价及估算价继续按原来源规则。|
|工程|EngineeringQuoteStoreV1.cs:12–30 让真实 I07 在本连接数据库时点核政策起点、负载测量起点及期限。最终时间不早于该观察点，且小于政策、裁定及适用负载最早截止 Basis.ValidUntil。原工程入口保留原时钟。|
|财务及汇率|BusinessPartnerWorkspaceV1.Use.cs:33–68、71–119 及 FormalQuoteOwnerV1.cs:244–252 登记实际上下文。PartnerValidation:136–166 逐个按租户、主体和准确标识读回期限，缺任一行或到期均拒绝。历史查回只判当前披露要求。汇率仍按封存 BusinessDate、币对、用途和版本核对 [ValidFrom, ToExclusive)，不以墙钟替换业务日。|

FormalQuoteOwnerV1.PartnerUse.cs:283–318、Integration/OperationsOwnerV1.cs:287–304 是两个判断位置。写入时 RecordedAt 与 ValidatedAt 来自同一点，后者按原合同输出毫秒。最后一次数据库时间返回后，仍有本地期限比较、金额复算、取消检查、提交调用、网络往返、数据库提交及持久化的间隔。未将检查时点等同于实际 COMMIT 时刻。T:647 使用真实报价根等待及慢三秒的应用时钟，X:782 使用超前应用时钟，X:900、920 仅在两侧暂写后将最后一次数据库取时固定在创建来源或账套上下文的截止值。

### 自写判断与连接复用

同一 PostgreSQL 后端尚未上报的表计数可跨提交保留。复现时异连接已读到前一笔原件，本连接 pg_stat_xact_all_tables 仍显示插入 1，本事务没有该关系的 RowExclusiveLock。仅凭计数误拒原键恢复和估算切点。EngineeringQuoteStoreV1.cs:45–64 与 EstimateCalculationSourcesV2.cs:115–120 共用同一条快照查询，要求 track_counts 开启，除 IAM 协调根外，将实际写计数与当前后端仍持有的同一关系 RowExclusiveLock 配对。保存点释放后父事务继承写锁。保留两个原错误码和估算快照语义。用途账的显式插入锁移到最后一次自写检查之后，避免将手工预锁与旧统计配对。产品不延时、不强制刷新统计。今后若另有调用者在检查前对上笔写过的表显式预取同模式锁，仍可能保守拒绝，应在预锁前完成检查。X:393、689、742 核子事务、释放保存点、自写、异连接可见、同后端立即查回和新用途。测试中刷新统计只用于建立可复现的前笔计数起点。

### 九张表的写者和保护

以迁移 20261120052000_BusinessPartnerUseV1.cs:50–87、125–139 的七表写入及禁截断守卫为准。切换租户的同法人目录写入必须持有排他咨询锁，消费取共享咨询锁并在准备、完成和提交前验守卫。读取原伙伴根与身份表的既有保护未取消。表中 Store 指 BusinessPartnerWorkspaceV1.Store.cs。没有新增产品表、迁移、函数或授权。

|表|需防的写入|现有保护或替代办法|
|---|---|---|
|main_bp.use_writer_scopes|切换主写者、改为只读|法人共享锁与切换写者排他锁互斥，另对主写者行 FOR SHARE 并校验 WORKSPACE。|
|main_bp.scopes|启停法人、变更覆盖范围或配置修订|同法人锁加范围行 FOR SHARE，要求启用且覆盖完整。|
|main_bp.bases|改基地归属、停用或替换来源版本|同法人锁，Store:119–138 同时锁定基地、授权、M_Base，核真实启用状态。|
|main_bp.base_grants|角色撤销基地可读权、增删角色行|同法人锁加可读授权行 FOR SHARE。X:799 真实撤权双序。|
|main_bp.option_values|代码值失效、替换、插入或删除|同法人锁覆盖增删，Store:204–210 对已读目录行 FOR SHARE。|
|main_bp.heads|新建、登记、冻结、退休、恢复和档案更新推进头|法人锁互斥，Store:214–234 准确联接头与档案，核伙伴行版本。X:42 冻结双序。|
|main_bp.relations|档案写者增删或替换客户依赖关系|同法人锁保护关系集合，按槽位闭包核角色及每个目标版本。Store:248、290–305。|
|main_bp.profile_revisions|档案写者追加新修订或试图替换历史|修订表本身不属于上述七表。20261120023000_BusinessPartnerWorkspaceV1.cs:62–66、134–143 的唯一键和历史不可变、禁截断触发器保护旧行，追加行不能替换被法人锁保护的当前头。|
|public."M_Staff"|主数据写者通过更新、软删除、换基地或替换员工影响有效性|不受 BP 法人锁约束。报价角色只有 SELECT。按租户、员工和基地读取有效行，首次记录主键和八字节 RowVersion，写前和最终授权后用新快照重核。最后读到的已提交版本是判定边界，未阻塞其后的独立写者。X:852 验停用先后两序。|

X:615 用独立连接配置隔离角色和数据，业务连接切换角色并验证非超级、无 BYPASSRLS。九张表逐张尝试原 SHARE 均须返回 42501。原权限下走 SEAL、读取、ISSUE、ACCEPT 和两次原键恢复。外围模块给予夹具所需权限，不能据此推断线上角色的最小授权。

### 复现、验证与复用

- 初次构建在新增测试的数组表达式处缺一处右花括号，纠正后复现版十项目 Release 构建为 0 错误、241 警告。产品改动前以 cd7742a05 为底，red-Red 的 5 项全部失败。快钟误拒、慢钟跨期限仍写两侧、同后端已提交写入误拒、两个用途误报原件损坏均已重现。普通角色在业务连接逐表得到 42501，随后准备数据的另一连接在估算切点误拒，未据该次失败推断产品首个报错表。权限首错的独立证据为 WP04-40-VERIFY-A/role3/results/p001.trx:10–41，分别涉及主写者目录、伙伴头和员工表。red-Paths 的复制和六种重送分支 2/2。红态详情见 red-verified.json 及各组日志。
- 接合后只做一次十项目定稿构建，命令为 `dotnet build AllProjects.slnx -c Release /m:2 --no-restore -v:minimal`，0 错误、318 警告，没有处理本卡外依赖警告。每次重步骤均设 HEAVY_WAIT=14400，使用 heavy-guard.ps1 WP0440-R1-步骤。测试由 eng/development/run-cp6-tests.py 以 Release、--no-build、--jobs 1、55952–55999 和单组至多 900 秒执行。首轮筛选见 groups.json、groups.ps1，复核见 final-verified.json、partition-comparison.txt、expected-wp0440.txt、final-names.txt 及各 results/*.trx。按 17 组的发现数、执行数、退出码、跳过数、TRX 摘要和方法分区核对。首轮 166 个方法、184 项用例，无跨组重复，183 通过，1 失败，0 跳过。甲段的 43 个 WP0440 方法与执行集合完全相等。
- 各次日志、SHA 和检查点均保留。复现时同连接跨提交统计残留、两侧跨过截止仍写入的原件见 red-Red/logs/p001.test.log:19–32、63–80。定稿 final-N6/results/p001.trx:18–20 在计数仍为 1 时完成三次核验。final-N5/results/p001.trx:33–34 从 20:21:50.721022 UTC 等待至 20:21:54.716822 UTC，截止 20:21:54.6817878 UTC，放锁后 QUOTE_SOURCE_UNAVAILABLE，两侧均零行。基地授权两序首等为法人咨询锁，冻结两序首等为事务号，银行停用后手在 Fin_BankAccount 的 RowExclusiveLock 上等待。

|接合版本分组|首轮通过 / 执行|覆盖|
|---|---:|---|
|N1、N2、N4、N5、N6、N7|43 / 43|分别 3、17、5、10、6、2，包含原 23 项和新增 20 项|
|R1、R5|52 / 52|正式报价旧入口、规则与迁移 34，真实审批 18|
|R4、Calc、Estimate|27 / 27|工程报价 9，估算切点及计算 10，估算版本 8|
|R2、R3、R9|23 / 23|伙伴旧用途和 C03 共 12，历史与映射 6，信用 5|
|R7、R10|34 / 34|适用财务与汇率 10，权限目录、属性、种子互锁与运营 24|
|R8|4 / 5|采购旧消费者，单项处置如下|

旧采购 `WP07_03_selected_quotes_freeze_exact_basis_successor_preserves_selection_and_submission_protects_all_grants` 在 RfqCommercialFlowPostgreSqlTests.cs:466 观察到首项原因为空数组。与甲段 verify-R8 首轮现象相同。第 459–467 行按输入行撤回却按候选位置断言，RfqRevisionOwner.Inquiry.cs:87 随机生成行标识，RfqCommercialWire.cs:203 按业务键排序。rfq-inputs.txt 核实相关六个文件在最初主线、接合目标和定稿均为同一对象。X:586 的固定正反序均通过，证明按业务键读取的撤回原因不丢失。首次失败没有保留随机行号，具体排列是推断。本卡没有修改采购代码和旧断言。

单项复跑限定上述完整方法名，使用同一构建和测试参数，超时上限 360 秒。retry-R8.log 显示守卫等待 14,400 秒后以 75 退出。第二次排队开始于 2026-12-25T01:17:17.0997734Z，到 01:34:06.3389259Z 仍未取得锁，在七小时墙钟上限前只结束本任务的等待进程。retry2-R8.pending-limit、没有测试启动标记和没有 TRX 共同证明两次均未启动测试。没有重跑已成功用例，也没有把旧版本单项通过计入本轮。R8 首轮仍为 4/5，整轮保留 BLOCKED。恢复时由本机主总控在确认后续时间安排后，仅重验这一失败项，保留首轮证据。旧断言若需改为按业务键核对，由相应责任方处理。

本轮复用甲段的受影响组筛选清单、十项目清单和未变更的原验收依赖分析，核实脚本、项目路径、目标变更、方法分区及输入。没有把此前任何成功运行重复计入接合结果。同输入的原通过项不单独复跑。复现后产品、用例及主线夹具均变化，按本轮派工重验受影响组。除原件权限归因与采购历史对照外，实测结论均来自本轮。N3、R6、准确 LINKED、真实受理及纠错、四格联验留乙段。未覆盖真实外部来源、部署角色全集、全部旧写者的双连接阻塞轨迹、HTTP 时延分布、全仓回归、对客签发和客户决定、H06、H07 或远端采用。没有运行普通 Actions、部署、发包或真实库迁移。
