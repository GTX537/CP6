# WP11-35 交付自查

## 自查表

路径代号沿用交付报告。P 为 `CP6.Core/Services/Fin/InventoryValuation/InventoryValuationOwnerV1`，后缀按实际分文件名。T 为 `CP6.Tests/Erp/InventoryValuationRecoveryPostgreSqlTests.cs`，R 为同目录 `InventoryValuationPostgreSqlTests.cs`，M 为 Core 迁移 `20261220011100_InventoryValuationV1.cs`，D 为 `CP6.Tests/Fin/InventoryValuationMigrationPostgreSqlTests.cs`。V、S、U 依次为 `cp6.web/src/views/fin/` 下的 `InventoryReceiptPanel.vue`、`InventoryReceiptPanel.spec.ts` 和 `inventoryReceiptRecovery.ts`。

|项|证据及边界|
|---|---|
|A1|P.cs:62–89，T:24–69，H。缺原键、跨范围、专业证据撤权、撤动作、当前 GR 不可用在 Owner 层序列化 404 同体。没有以毫秒计时证明常数耗时。|
|A2|P.Recovery.cs:34–72，P.cs:62–69，H、F。先查当前动作、价格字段与账套列表，再把原键限制到当前租户、主体和可读账套。未命中和不可披露不出具无效果证明。|
|A3|P.Recovery.cs:53–66、InventoryFailureV1.cs:112–137，H。沿用 GR 普通历史、IN QueryWithinOwner、Stock 原过账和当前财务读权。|
|A4|N/A，未加权限反射豁免。新控制器沿用 Authorize、OrderOwnerResult 和 Owner 原生授权。|
|B1|`StockFinBridge.cs`:64–76，R:113–118、W636。仅保留正式来源流水的既有专业归属。|
|B2|N/A，旧请求 DTO、路由和解析均未改，无新增旧字段或登记前读取。|
|B3|同 B1。真实来源流水即使另传 INBOUND 也不能走旧暂估。旧 INBOUND 缺价兼容义务只在旧桥，不构成正式价值确认。|
|C1|P.Source.cs:130–139，U:11–24，R:76–84、S:49。跨 Owner 引用按 UUID 值匹配，Owner、版本和摘要精确匹配。|
|C2|InventoryWireV1.cs:48–54，P.cs:148–194。新命令 ID 由服务生成并使用小写 D 形。页面路径的 UUID 输入按值处理，其他 Id 以闭合原件为准。|
|C3|R:76–84、S:49–65、web-unknown.log。大写引用与页面大写 GR 输入。|
|D1|M:146 至末尾，D:13–85。按原表及模式直接 ACL 交集分配，无成员展开。|
|D2|同 D1。版本或账套单项持权不读命令及结果，业务写组不取得 inputs 的 INSERT 权。|
|D3|D:36–76，直接 ACL 计数、SET ROLE 继承读写、撤组失权。|
|D4|M 的 Down 拒绝回退，D:13–85 从实际前一迁移前滚，两份旧业务原件按行比对。|
|E1|U:65–81，V:142–158、199–223，S:67、88。同 stamp、原键和正文，身份切换丢弃。|
|E2|V:142–161，S:88、136、154。已确认回滚同键重试，未知只查询，待定保留原工作及原键。|
|E3|V:72–110、169–224，S:67、112。序号、当前 stamp 和对象匹配，卸载、切换作废。|
|E4|V:77–89、136–141、192–216。统一清稿入口覆盖账套、GR、行、重新核对、放弃已回滚草稿，终态和换身份单独清理。S:88、112、136。|
|E5|V:53–67、148–167、178–197，S:136。区分已记录的范围拒绝、未落账的过期门、未知冲突和可重试回滚。|
|E6|U:5–64，S:49、122。回执比较表见交付报告。两侧与单侧缺值、错 Owner、错行和错依据均拒绝。|
|F1|P.cs:47–94、P.Commit.cs:14–189。外层事务唯一提交，价值、层、终态、Main 审计及本地出站一起回滚。C。|
|F2|P.cs:76–94，T:73–137、R:155–174。40001 整笔恢复，COMMIT 后丢确认先查原键。|
|F3|T:102–137。C02 以一条真实份额为命令，第二行在终态前失败时清除该行全部暂存效果，保留第一行已提交原件。多行同一命令不适用。|
|G1|任务定义反向依赖实查六条，逐行列在交付报告。|
|G2|R、H。真实 GR、IN、Stock 及新 FIN-INV 服务已参加，后续消费者保留各自出口。|
|H1|T:140–179、P.Source.cs:86–99，K。保存点未释放、释放后外层未提交、回滚和双连接旧切点。|
|H2|T:24–69、182–227，H、F。缺子键、已撤权、冲突及被拒范围均在披露后处理。|
|H3|T:228–263，L。采购和计价两种顺序，按 PO、RFQ、到货、GR 统计 1/2/1/1，回滚后累计 2/4/2/2。|
|H4|N/A，本卡没有新增 ETag 或 If-Match。准备命令按主体、范围和目标绑定，R 的摘要和自证版本篡改探针另验。|
|H5|N/A，无跨 Owner 事件补链或 applicationUnitId。用 K、H 验当前版迟到和原件回读。|
|H6|K、C、R。两命令竞争同份额、撤销后旧请求、冲突转移依据及两行独立计量。无跨目录桶转移，本卡不承担履约目录。|
|H7|N/A，CODE 卡。|

## 附加自查

|项|证据及结论|
|---|---|
|1 保存点和暂存|K、L、C，P.Recovery.cs:34–74。业务查询另开原生历史事务，不接受外层已开事务。命令表按顶层 xid 排除自写，再比对 Main 原件。无内存标志提交。|
|2 跨 Owner 字段|R:76–82、U:20–64、S:49 和 122。四字段缺失、空值、错误 Owner 和大写 UUID。|
|3 同根锁|L、T:228。双顺序和回滚重取，复用既有根登记。|
|4 刷新在途|S:67、V:142 和 199，浏览器 web-unknown.log、web-recovered.log。写一次、原键和原件各读一次，终态确认后清空。待定原键的红绿记录为 waiting-red.log 和 waiting-green.log。无本卡强标签。|
|5 409 与终态|S:136、V:148–167。版本门明确回滚后重准备，其他临时拒绝保留可查原请求，异体冲突不覆盖原结果。|
