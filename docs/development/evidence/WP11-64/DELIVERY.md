# WP11-64 甲段交付说明

本段只检查本方账户一笔流水的当前证据。整卡未完成。没有连接真实资金系统，不付款、不退款、不改账，不写匹配、认领、占用或历史。所有正例的来源都是 **SIMULATED**。生产只返回缺源拒绝或资源不可见。

## 银行调用和读权

`GET /api/fin/bank-recon/{statementId}/accounts/{accountId}/lines/{lineId}/funds/{context}` 由原控制器的独立动作调用 `BankFundsVerificationV1`，服务从方法参数注入。外部标识必须是非空小写 D 形 UUID，原件内的 UUID 解码后按值比较。context 是既有账套上下文，五维 S 由服务端对当前主体解析。返回体只含来源、方式、状态、原因、恒假的执行许可。AVAILABLE 只代表此刻这份证据完整。OBSERVED 不能计执行，UNPROVEN 保留缺证原因，UNAVAILABLE 不代表空集。所有响应均禁止缓存。

- `FundsEvidencePermissionSeed` 只为各租户声明 614 的 verify-funds。既有 finActions、角色 1 和其他角色都没有获得这项授权。使用前须已有菜单、view、显式核验权限和覆盖对象的数据范围。旧账户没有可信的部门归属，核验仅接受显式全租户范围 5。未配置及限制范围均不可见。字段沿用当前权限聚合，隐藏任一相关字段都拒绝整份结论。
- `FundsEvidenceReadGateV1` 复用 CurrentPermissionContext、PostgreSqlPermissionReader、HasDeclaredAction 和 ManufacturingFinanceScopeV1，核启用的菜单及两项声明、成员、账套环境和有效期、单据与行的实际从属关系。账户的 GlAccountId 指向旧 Fin_GlAccount。两次读取均按当前租户、账套、旧科目及其原行摘要（含 xmin）关联登记决定和候选，只接受唯一映射。编码相同或 ID 碰巧相等均不能替代登记。再按账套业务日核启用的 GL 根、当前时间线唯一有效段、版本及原件摘要。映射缺失、歧义、失效、错账套、缺子键和撤权统一返回 404 RESOURCE_NOT_FOUND，不附带来源。
- 来源读前、答复前分别取只读用途的 RepeatableRead 快照，拒绝外层事务的暂存输入。两次须为同主体、同范围、同一份本地原件。来源调用不持有本地事务。最后以数据库时点统一判断证明时效。未持锁至业务提交，没有执行许可。正式账户绑定、用途和 BankReconGuard 共同门归 WP11-11。
- 生产登记和服务解析均只接受一个封闭的 UnavailableFundsSourceV1，常规启动检查拒绝混入或替换。隔离宿主在测试项目注入唯一的模拟来源。配置、查询串、REAL 账套模式均不能授权真源。HTTP 用例提供隔离身份，实际授权、银行服务和 PostgreSQL 读取均使用产品代码。

### 数据库读权

迁移执行角色名应只用小写字母、数字和下划线，旧迁移有同样限制。

应用动作授权与数据库读权都必须具备。运行角色需能使用 `public`、`cp6_fin_mfg_v1` 和 `cp6_fin_gl_v1` 模式，读取既有用户、组织、角色、菜单、动作、范围和字段授权，以及下列业务原件。

|模式|本次读取所需的原件|
|---|---|
|public|Fin_BankAccount、Fin_BankStatement、Fin_BankStatementLine、Fin_GlAccount。旧科目按整行和 xmin 核摘要|
|cp6_fin_mfg_v1|contexts、members、ledgers|
|cp6_fin_gl_v1|legacy_gl_decisions、roots、timelines、segments、versions，以及 legacy_gl_candidates 的 tenant_id、ledger_id、source_id、root_id、decision_id、row_digest 六列|

`20261224090000_FundsEvidenceV1` 只前滚授权。迁移时，同一普通角色须直接持有 `cp6_fin_gl_v1` 的 USAGE 和 `legacy_gl_decisions` 的表级 SELECT，才会取得上述六列的 SELECT。排除所有者、迁移执行者、超级用户、预置角色和 PUBLIC。纯成员随读组继承，撤组后失去来自该组的读权。迁移后新设读组需要单独配置相同的读权。

本迁移不授候选整表读权，不开放 original_cipher、initial_version_id、operation_id，不改变导入者原有 INSERT，不建表或函数。乙段目录和历史持久化另登记迁移号。数据库缺权属于运行配置问题，接口不将其转换成业务 404。

## 当前限制

- 甲段只查启用账户。停用账户的历史流水也返回 404，历史切点归第二段（乙段）。
- 核验字段权限只约束本次核验结论。旧对账页面及其读写入口仍沿用各自原有权限。
- `Startup:SkipHostedServices` 会移除启动检查，只剩服务解析时的来源检查。正式运行不得使用该模式。
- 本接口用隔离身份和 PostgreSQL 隔离库核对，普通成员通过 `SET ROLE` 在请求鉴权前切换。未验证本接口的真实登录、真实数据库或生产运行权限。

## 逐项核对

|核对对象|可接受条件|缺字段处理|
|---|---|---|
|签发与控制|登记与原件的来源、合同、机构、签发者、Owner、S、用途、OWN_FUNDS、账户和版本一致。原件 id、version、owner、原文字节摘要与当前已验证且未撤回的控制相符，登记、证明、控制均在期内|空值、未知撤回、错签发、错误引用或过期不放行|
|账户和流水|账户、单、行标识及本地版本，FIN-MASTER 科目引用四项、币种、方向、金额都与当前对象一致。账户、单、行的币种为 null、空串或全空白时各自按账套本位币核对|缺对象走同体 404，来源与可见对象不符为未证|
|原交易|独立期望与原始证明逐字段一致，根、交易、腿、双方非空，本方与方向、用途一致|严格 JSON 拒收未知、重复和缺失字段，双方同缺仍检查非空与业务语义|
|金额|外部 gross、fee、amount 为 28,8 规范串，按登记的币种精度无损核对，gross − fee = amount。旧 18,2 只做一致性对照|费未知不补零，不舍入，不推算外部原额|
|TRANSFER|OWN_BANK、SETTLED 和原 settlementRef|准备、审批、过账、冲销、核销或 HTTP 成功均不成立|
|CHECK|出票、提示、兑付引用和时序完整，CLEARED 才可用。ISSUED、PRESENTED、UNKNOWN 只观察。兑付前 VOID 须全部在途关闭|缺链、时间倒置、已兑付又作废、关闭不明均拒绝。跨读去重留丙段|
|CASH|OWN_CASH、明确政策与同币种限额、交付、受款人或有权代理、签收、当时及政策要求的当前出纳资格、独立合格复核、现金日记账|无供应商银行合法。缺政策、缺资格或备用金提款均拒绝|
|REFUND|独立已结算证明、原引用和根腿、原件完整、实际反向、双方互换，金额不超过原额|原链未证保留 CASH_STILL_EXECUTED，不改原款。累计防超退留丙段|

CP6.Platform.AspNetCore 0.11.0 从本机包元数据核实。公开入口为 AddCp6HttpResilience 的 V2 重载，含 profile、binding、authorityFactory。Cp6HttpV2Registration 是私有嵌套类型。只读标识为 IdempotentRead，Cp6HttpDeadline 提供取消与 CreateChild，Cp6HttpV2Exception 公开 Outcome，Cp6RetryDecision 有 WaitAsync，重试可用 Disabled。甲段无真实网络端口，不自动重试。来源抛出 HttpRequestException、IOException、超时或非请求方取消时仍复核读权，通过后答 UNAVAILABLE。核验服务不返回或记录这些异常的细节。请求方取消继续传播。隔离测试只注入来源异常，真实网络超时、外部日志及重试效果未实测。

## 原验收与剩余出口

|原项|甲段覆盖|未关闭的出口|
|---|---|---|
|范围 1，正 1、正 3|封闭四法，含未兑付、现金交接、资格及签发控制|乙段核目录与在途，丙段核仅计一次与合法分腿，WP11-69 核真实原件与撤回|
|范围 2，反 2|银行按对象读取，不合成 EMPTY，不据轮询释放|乙段核双向目录、历史、迟到、保留、别名、全写者、水位、永久关闭，WP11-69 核实源|
|范围 3，正 2|独立退款，金额及原链绑定|丙段核跨版本、换别名、二占、三类目标、整笔回滚、锁序与守恒|
|产出 1，正 4|真实银行读取链与 PostgreSQL，旧科目映射六列读权前滚|乙段另登记目录迁移、ACL、原件持久化与切点，丙段同事务参加、40001、丢回包、原键恢复及审计|
|产出 2，反 1、反 3|隔离正反例、生产缺源与误登记拒绝，批准及会计不合成资金事实|真实签发、部署、完整历史和持续保护均 NOT_RUN／UNPROVEN，归 WP11-69|
|反 4|撤权同体、零范围、错账套、同缺、旧入口、旧科目映射直接授权与继承|乙段目录 ACL 和历史权限，丙段错目标、同键异体与同权恢复|

按 task-definitions.json 的 dependencies 反查 14 条直接后继。下列各卡保留独立验收。

|直接后继|采用或实证|
|---|---|
|WP04-29|售后退款授权和实际现金结果|
|WP11-11|正式本方账户、GL 用途共同门与导入|
|WP11-20|应付转账准备、批准和出款记录|
|WP11-21|应付现金与支票证据采用|
|WP11-23|应付反核销、贷项及独立退款|
|WP11-28|收款认领与独立批准|
|WP11-29|清算 GL 与 FinalReceipt 原子应用|
|WP11-33|应收退款与撤销恢复|
|WP11-46|历史敞口重估及会计应用|
|WP11-49|银行整组匹配、原件更正与释放|
|WP11-69|真实机构、签发、账户、逐腿历史、全写者控制与跨端恢复|
|WP14-06|财务原义务、退货纠正与关账|
|WP14-08|跨域撤权、未知、迟到和恢复|
|WP14-09|PostgreSQL 旧写者兼容、迁移回退演练|

另有间接采用 WP11-47、WP11-50、WP11-51，分别保留次期履行、单边事项及关账切点。甲段不登记台账、不启用生产资金效果。

## 本机验证

### 甲段 R3

开工头 `1f2caead32d03e23a381e33eb7344d93801cae62`。证据根 `D:/CP6-test-artifacts/WP11-64/a-r3-20261225T181612Z/`。迁移改为按名称值排除执行者，三个所有者仍按 OID 排除，其余筛选条件、六列和不可转授权均未变。

|阶段|实测与原件|
|---|---|
|开工头迁移 SQL|在隔离 PostgreSQL 18 的最小表结构上执行开工头迁移的原 SQL，执行角色为 `Funds Exec-A`。`red2.log` 记录 SQLSTATE 42602 invalid name syntax。红态只跑了 SQL，未用新增用例在开工头上另行构建|
|候选|十项目 Release 构建一次，0 错误、318 条警告，未见本卡文件警告。`candidate/results/p001.trx` 通过身份目录门禁 2 项，`p002.trx` 通过数据库用例 3 项。共 5 项，失败和跳过均为 0|

- `Mapping_excludes_quoted_executor_and_repeats_only_six_grants_to_quoted_reader` 从程序集取得迁移原 SQL。没有符合条件的角色时不新增授权。执行者名含大写、空格和连字符时，三个所有者、执行者、PUBLIC、pg_monitor 和超级用户均未获授权。名称含双引号、连字符和中文的读组连续执行两次，都恰得六列且不可转授。
- `Mapping_forward`、`Ordinary_reader` 两项回归通过。两项目录门禁在未定义 CP6_CORE_REVIEW_OUTPUT 的进程中通过，身份目录无需更新。
- R2 其余 24 项核对输入后复用原件，见 reuse.txt，未计入本轮 5 项。未验证真实库和真实登录。

### 甲段 R2

开工头 `332d6f01f36da321532efe2d05741c46f6e4ceb7`。证据根 `D:/CP6-test-artifacts/WP11-64/a-r2-20261225T153455Z/`。两次经 heavy-guard 排队。十项目 Release 构建使用 `/m:2`，隔离 PostgreSQL 定向测试使用 `--no-build --jobs 1 --timeout-seconds 1800`。筛选式见各阶段的 `*-filter.txt`。

|阶段|实测与原件|
|---|---|
|开工头加用例|仅跑两条新增用例，均按预期失败。`red/logs/p001.test.log` 第 4–12 行显示普通成员查有效流水预期 200、实际 500，第 16–32 行显示读取候选表被拒绝，SQLSTATE 为 42501|
|迁移和目录|原生成器 `Reviewed_catalog_matches_packaged_migrations` 在输出模式运行 1 次。`catalog-check.txt` 核对迁移从 384 增至 385，仅增加本迁移。2,582 个触发器、802 个函数和身份依赖投影未变。新目录编入候选后另跑两项目录门禁|
|候选|构建 0 错误、78 条警告，未见本卡文件警告。`candidate/results/p001.trx` 至 `p004.trx` 分别通过登记 5 项、身份目录 2 项、银行和资金 19 项、原财务授权 2 项。共 28 项，失败和跳过均为 0。原财务授权断言未改。清场见 `released.txt`|

- `Ordinary_reader_inherits_mapping_for_both_sources_and_keeps_hidden_rows_identical` 从历史授权前建只读组，纯成员查有效流水在生产装配下得到 200 UNAVAILABLE，齐全模拟来源下得到 200 AVAILABLE。缺行、错账套、登记所指根停用、改绑至未登记旧科目均返回相同的 404 正文，并禁止缓存。
- `Mapping_forward_grants_only_six_columns_to_direct_readers_and_follows_revocation` 从前一迁移带数据前滚，旧科目、决定、候选逐行摘要及候选表级 ACL 未变。两组各得六列，其他角色无直接授权。纯成员读取成功，整表、三列受限字段及增删改均被拒绝，原连接撤组后立即失权。无待应用迁移或模型快照差异。
- `Old_bank_http_and_database_match_the_baseline` 在候选重跑，沿用首轮基线正文与数据库断言。下列历史记录中的迁移和验证范围分别以当轮为准。

### 甲段 R1

开工头 `60db2354c62ac4f423fc59dba5e7e7750ff7974b`，已接合 `1981ae0e394a2ec6df2a627dfd6b1cb0866d60c6`。证据根 `D:/CP6-test-artifacts/WP11-64/a-r1-20261225T083901Z/`。两轮均由 heavy-guard 调用 verify.ps1，十项目 Release 构建各 0 错误、318 条警告。定向测试使用隔离 PostgreSQL、`--no-build --jobs 1 --timeout-seconds 900`，筛选见 red-filter.txt、candidate-filter.txt。

- `red/logs/p001.test.log` 第 38–55 行记录了有效映射下生产和模拟两条请求都预期 200、实际 404。第三条在建账套后新增旧科目，被原有写保护拒绝，未计为产品红态。已将碰撞科目和失效摘要的准备移至建账套前。
- `candidate/results/p001.trx` 通过 42 项登记、目录、路由和种子断言，`p002.trx` 通过 16 项资金核验，共 58 项，失败和跳过均为 0。不同 ID 有效映射下生产答 200 UNAVAILABLE，模拟齐全答 200 AVAILABLE。缺登记、同 ID 无登记、错账套、原行改动后恢复原值、两次读取间改绑至未登记科目均与缺键同体。三处币种留空、来源断线和断线期间撤权也通过。
- 隔离夹具调用 GlAccountService 和 ApMasterService 建旧科目和银行账户，按 PostgreSQL 导入表合同准备登记决定、候选、审批和时间线。未演练完整导入审批流程。数据库约束不允许重复有效映射，非唯一分支经代码核对，未撤销约束造数。
- 旧入口沿用首轮原件及 `D:/CP6-test-artifacts/WP11-64-VERIFY-A/comparison.txt` 的三条有权旧写对照。输入核对见 reuse.txt，未计入本轮 58 项。进程与端口检查见 released.txt。

### 甲段首轮记录

基线 `b6ca8a90fb4014b8617ee8862c2ca9c5befbd51a`。证据根 `D:/CP6-test-artifacts/WP11-64/a-20261225T025146Z/`。以下均经 heavy-guard，测试仅用 PostgreSQL 18.6 隔离库和本机端口 55952–55999。

|阶段|命令及证据|实测|
|---|---|---|
|基线|WP1164-red，step.ps1，CP6.Tests 引用链 Release /m:2，red/results/p001.trx、p002.trx|无新 GET 时反射用例按预期失败。旧对照 1 项通过。此时产品源码未变|
|候选|WP1164-candidate，verify.ps1，`dotnet build Verify.slnx -c Release --no-restore /m:2 -p:UseSharedCompilation=false --disable-build-servers`|十项目，0 错误、318 警告，未发现本卡新增文件警告。源码对应 candidate-sources.txt|
|定向|eng/development/run-cp6-tests.py，Release --no-build --jobs 1 --timeout-seconds 900。candidate/summary.json、partitions.json 和 results/p001–p004.trx|发现并执行 56 项，56 通过、0 失败、0 跳过。登记 5、权限过滤器 7、权限目录 6、当前权限快照 1、资金 PostgreSQL 12、旧银行回归 25|
|清场|released.txt|授权范围监听为零，记录的监听进程全部退出，无残留 postmaster.pid|

旧入口对照见 `FundsEvidencePostgreSqlTests.Old_bank_http_and_database_match_the_baseline`、red/results/p002.trx、candidate/results/p003.trx、replay-check.txt。原版和候选使用相同固定单号与行号。候选逐字节断言基线正文，另对照两份原始输出。

|路径或调用|旧版与候选结果|
|---|---|
|candidates、reconciliation-statement|HTTP 200，正文一致，读不写|
|auto-match、manual-match、generate-voucher、mark-pending、lock、unlock、unmatch|无对应写权限时 HTTP 403，正文一致，单和行未变、无匹配或凭证。带多余字段的请求未越过鉴权。未将其计为授权后 DTO 拒绝|
|原 BankReconService|挂账、锁定、解锁、手工匹配、解配实写均成功，解配后无匹配组和链接、流水回到未匹配，单据开放|
|PGT017 银行部分|会话和导入、自动匹配、单边制证、期间及提交失败等 25 项通过。未逐一做旧写动作获准后的双版本 HTTP 正文比较|

甲段首轮未改 IBankReconService、旧构造、旧请求类型、页面、数据库和权限豁免。首轮无全量、前端、迁移、真实资金、外部系统、部署或 Actions 验证。
