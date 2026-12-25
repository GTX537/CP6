# WP11-64 甲段交付说明

本段只检查本方账户一笔流水的当前证据。整卡未完成。没有连接真实资金系统，不付款、不退款、不改账，不写匹配、认领、占用或历史。所有正例的来源都是 **SIMULATED**。生产只返回缺源拒绝或资源不可见。

## 银行调用和读权

`GET /api/fin/bank-recon/{statementId}/accounts/{accountId}/lines/{lineId}/funds/{context}` 由原控制器的独立动作调用 `BankFundsVerificationV1`，服务从方法参数注入。外部标识必须是非空小写 D 形 UUID，原件内的 UUID 解码后按值比较。context 是既有账套上下文，五维 S 由服务端对当前主体解析。返回体只含来源、方式、状态、原因、恒假的执行许可。AVAILABLE 只代表此刻这份证据完整。OBSERVED 不能计执行，UNPROVEN 保留缺证原因，UNAVAILABLE 不代表空集。所有响应均禁止缓存。

- `FundsEvidencePermissionSeed` 只为各租户声明 614 的 verify-funds。既有 finActions、角色 1 和其他角色都没有获得这项授权。使用前须已有菜单、view、显式核验权限和覆盖对象的数据范围。旧账户没有可信的部门归属，核验仅接受显式全租户范围 5。未配置及限制范围均不可见。字段沿用当前权限聚合，隐藏任一相关字段都拒绝整份结论。
- `FundsEvidenceReadGateV1` 复用 CurrentPermissionContext、PostgreSqlPermissionReader、HasDeclaredAction 和 ManufacturingFinanceScopeV1，核启用的菜单及两项声明、成员、账套环境和有效期、单据与行的实际从属关系。按该账套业务日读取启用的 GL 根、当前时间线唯一有效段、版本及原件摘要。同一科目不能代替账户身份。缺子键和撤权统一返回 404 RESOURCE_NOT_FOUND，不附带来源。
- 来源读前、答复前分别取只读用途的 RepeatableRead 快照，拒绝外层事务的暂存输入。两次须为同主体、同范围、同一份本地原件。来源调用不持有本地事务。最后以数据库时点统一判断证明时效。未持锁至业务提交，没有执行许可。正式账户绑定、用途和 BankReconGuard 共同门归 WP11-11。
- 生产登记和服务解析均只接受一个封闭的 UnavailableFundsSourceV1，启动检查拒绝混入或替换。隔离宿主在测试项目注入唯一的模拟来源。配置、查询串、REAL 账套模式均不能授权真源。HTTP 用例提供隔离身份，实际授权、银行服务和 PostgreSQL 读取均使用产品代码。

## 逐项核对

|核对对象|可接受条件|缺字段处理|
|---|---|---|
|签发与控制|登记与原件的来源、合同、机构、签发者、Owner、S、用途、OWN_FUNDS、账户和版本一致。原件 id、version、owner、原文字节摘要与当前已验证且未撤回的控制相符，登记、证明、控制均在期内|空值、未知撤回、错签发、错误引用或过期不放行|
|账户和流水|账户、单、行标识及本地版本，FIN-MASTER 科目引用四项、币种、方向、金额都与当前对象一致|缺对象走同体 404，来源与可见对象不符为未证|
|原交易|独立期望与原始证明逐字段一致，根、交易、腿、双方非空，本方与方向、用途一致|严格 JSON 拒收未知、重复和缺失字段，双方同缺仍检查非空与业务语义|
|金额|外部 gross、fee、amount 为 28,8 规范串，按登记的币种精度无损核对，gross − fee = amount。旧 18,2 只做一致性对照|费未知不补零，不舍入，不推算外部原额|
|TRANSFER|OWN_BANK、SETTLED 和原 settlementRef|准备、审批、过账、冲销、核销或 HTTP 成功均不成立|
|CHECK|出票、提示、兑付引用和时序完整，CLEARED 才可用。ISSUED、PRESENTED、UNKNOWN 只观察。兑付前 VOID 须全部在途关闭|缺链、时间倒置、已兑付又作废、关闭不明均拒绝。跨读去重留丙段|
|CASH|OWN_CASH、明确政策与同币种限额、交付、受款人或有权代理、签收、当时及政策要求的当前出纳资格、独立合格复核、现金日记账|无供应商银行合法。缺政策、缺资格或备用金提款均拒绝|
|REFUND|独立已结算证明、原引用和根腿、原件完整、实际反向、双方互换，金额不超过原额|原链未证保留 CASH_STILL_EXECUTED，不改原款。累计防超退留丙段|

CP6.Platform.AspNetCore 0.11.0 从本机包元数据核实。公开入口为 AddCp6HttpResilience 的 V2 重载，含 profile、binding、authorityFactory。Cp6HttpV2Registration 是私有嵌套类型。只读标识为 IdempotentRead，Cp6HttpDeadline 提供取消与 CreateChild，Cp6HttpV2Exception 公开 Outcome，Cp6RetryDecision 有 WaitAsync，重试可用 Disabled。甲段无真实网络端口，不模拟网络，不自动重试。网络超时、错误脱敏及外部重试效果均未实测。

## 原验收与剩余出口

|原项|甲段覆盖|未关闭的出口|
|---|---|---|
|范围 1，正 1、正 3|封闭四法，含未兑付、现金交接、资格及签发控制|乙段核目录与在途，丙段核仅计一次与合法分腿，WP11-69 核真实原件与撤回|
|范围 2，反 2|银行按对象读取，不合成 EMPTY，不据轮询释放|乙段核双向目录、历史、迟到、保留、别名、全写者、水位、永久关闭，WP11-69 核实源|
|范围 3，正 2|独立退款，金额及原链绑定|丙段核跨版本、换别名、二占、三类目标、整笔回滚、锁序与守恒|
|产出 1，正 4|真实银行读取链与 PostgreSQL|乙段前滚、ACL、原件持久化与切点，丙段同事务参加、40001、丢回包、原键恢复及审计|
|产出 2，反 1、反 3|隔离正反例、生产缺源与误登记拒绝，批准及会计不合成资金事实|真实签发、部署、完整历史和持续保护均 NOT_RUN／UNPROVEN，归 WP11-69|
|反 4|撤权同体、零范围、错账套、同缺、旧入口|乙段 ACL 和历史权限，丙段错目标、同键异体与同权恢复|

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

未改 IBankReconService、旧构造、旧请求类型、页面、数据库和权限豁免。无全量、前端、迁移、真实资金、外部系统、部署或 Actions 验证。
