# WP04-12 甲段｜报价行坐标与金额

本段交付内部计算。原卡的多单防重、确认复用、取消证明和同事务落单仍待乙、丙、丁段。没有数据库读写、迁移、锁、意图登记、销售草稿、页面或对外试算接口。没有新增宿主入口，认证前恢复、会话、权限动作、空间审计、数据库授权及 GET 清单均无变更。

依据为 [WP04-12 任务定义](../../task-definitions.json) 和 [ERP-QTN-01](../../../design-handbook/modules/ERP-QTN-01.md) 第 58–79、310–316、332–342 行。任务定义所列旧工厂按机会防重，当前正式报价在 `CP6.Core/Services/Erp`。本段改正式报价规则，旧工厂、控制器和页面保持原样。

## 如何使用计算结果

1. 后续 Q23 在同一可信租户、环境、报价下取得已核实的 `QuoteVersionV1` 和完整的 `QuoteAllocationSetV1`。分配集含报价标识、根上的 `AllocationSetRevision` 和所有分配的当前记录，含已释放历史。每项有分配标识、报价版号、修订号、原件摘要、状态和各原行区间。调用方负责证明快照完整、已提交、来源真实，核对原件摘要和整单释放依据。计算函数无法从缺行的列表推断缺失事实。
2. 调用内部 `FormalQuoteRulesV1.Allocate(version, set, requests)`。请求按原始 `LineId` 指定正数量，每行一次。按封版行匹配真实单位和精度，按行标识排序返回。相同产品的不同原行独立计量。任一行不合规即整次拒绝，不返回部分结果。
3. `QuoteAllocationPlanV1.Lines` 保留原单价、请求数量、各段的左右端点及净税额、行净税合计、含税额和有符号尾差。`Vector` 绑定报价、版号、集合修订及按分配标识排序的全部版本戳。每戳保留分配标识、版号、修订、原件摘要、状态和按行及数值起点排序的区间摘要。前版已释放记录保留版本戳，边界由上游对照原版核实，不用本版单位重算。前版仍占用时拒绝跨版分配。
4. Q23 需冻结完整行结果和向量。Q24 在锁内重读整组，比较 `Vector.Matches` 并逐项核对意图、行和所有区间。哪怕释放后余额复原、只改了另一行或仅修订推进，也要失效重预览。不能静默换段。该向量只覆盖分配，不能替代根、版本、控制、当前接受事实、策略、来源、权限和意图的完整检查。

### 数量和尾差

- `PREPARED` 是意图，既不占数也不产生分配戳。`COMMITTED` 保占，观察结果为 `UNKNOWN`、`CANCEL_PENDING` 或 `CANCEL_UNKNOWN` 时同样保占。这三个值是内部观察状态。只有有据的整份 `OWNER_RELEASED` 释放原段，不能按查无订单或部分撤销返还。缺坐标的未知结果及不认识的状态拒绝计算。
- 先校验整个快照。每行在左闭右开区间 `[0,Q)` 中排除占用，从最左空档依次取足，每行 1–200 段。拒绝重叠、空段、越界、超量、非规范十进制、超单位精度或需要第 201 段的请求。真实单位维度或单位键为 `BATCH_COUNT` 时，原行、请求、已占段都须为完整一次。
- 封版和分配共用 `FormalQuoteRulesV1.Endpoint`。沿用六位定标整数及中点取偶，先算 `F(x) = RoundMinor(x × unitPrice)`，再算 `G(x) = RoundMinor(F(x) × taxRate / 100)`。免税为零。每段取两端 F、G 的差，整行尾差为分配净额合计减 `F(请求数量)`，不改单价。数量格式化独立于金额上限。原封版总额结构、序列化和摘要入口不变。

例如单价 0.335、数量 3、金额两位、税率 10%，三次各取 1。中间一份经证明整单释放后，仍按同一对端点计算。

| 原行区间 | 净额 | 税额 | 尾差 |
| --- | ---: | ---: | ---: |
| [0,1) | 0.34 | 0.03 | 0 |
| [1,2) | 0.33 | 0.04 | -0.01 |
| [2,3) | 0.33 | 0.03 | -0.01 |
| 满覆盖合计 | 1.00 | 0.10 | -0.02 |

尾差列合计是三笔各自相对独立舍入的差。一次请求整行时，尾差为 0。

## 甲段验收

本机 .NET 10 Release 定向单测通过 29 项，失败 0，跳过 0。新增 [FormalQuoteAllocationTests](../../../../CP6.Tests/Erp/FormalQuoteAllocationTests.cs) 19 项，复用未修改的 [FormalQuoteRulesTests](../../../../CP6.Tests/Erp/FormalQuoteRulesTests.cs) 10 项。封版金额调用真实计算函数，报价来源、分配记录、修订与取消状态为内存样本。没有模拟数据库提交成功，也未运行整卡的 PostgreSQL 和页面验收。

| 检查 | 用例或位置 | 结果 |
| --- | --- | --- |
| 三次取量、释放重用、正负尾差、先净后税 | 新用例第 51、71 行 | 三段净税如上，固定封版总额摘要一致，可产生 +0.01 和 -0.01。 |
| 多空档、同品不同原行、准备和未知取消 | 第 80、106、153 行 | 左起取足，未证取消仍占，交错互补后净税守恒。 |
| 集合修订、已释放历史与跨行变化 | 第 114、194 行 | 换目标、换版、改状态、坐标或摘要均失效，重排行和区间不改变向量。 |
| 200/201 段、超量、重复、重叠、越界和错误精度 | 第 141、172、194、232、253 行 | 可取 200 段，第 201 段整次拒绝。六位坐标无截断。 |
| 批费不可拆、固定种子拆分 | 第 222、266 行 | 半次拒绝。种子 412 的 140 组逐步对照独立十进制取偶和整行封版，数量、净额、税额及含税额相符。 |
| 原封版回归 | 原用例第 105、124、134 行 | 中点取偶、非法数量、头金额溢出及未知税种均保持原行为。 |

## 原卡剩余出口

| 归属 | 入口与待验内容 |
| --- | --- |
| WP04-12 乙 | PostgreSQL 前滚建账。Q33 按租户、报价、显式 `clientIntentRef` 防重，异版或异行集冲突，服务端分配意图标识。Q34 读意图，Q35 仅取消无订单的准备态。Q23 接上述计算并冻结完整预览，Q25 按原号查回。验证真实读门、完整向量、未知恢复及并发。 |
| WP04-12 丙 | Q24 与 I10 在同一数据库、连接和事务核实报价及 Sales 创建、组织、字段权限交集。按当前接受决定、完整更正链、有效客户证据、BP 续证、控制和意图强标签、来源及全部向量决定是否仍可用。按租户、QTN 和 `OrderIntentId` 防第二单，命中复核完整来源。真实草稿、稳定行、来源范围和尾差、订单命令、独立 `SALES_NEW_SOURCE`、分配、意图、逐单采用登记、回执与审计消息同成败。验双连接抢段、最后一步失败回滚和未知提交查回。 |
| WP04-12 丁 | 确认仅复用原占用。I11 与实际整单取消同事务，仅从未商业确认且已排除未知、需求和库存效果时，整份分配一次释放。曾确认、取消未知或证据不全均保占。接页面预览、提交、断线及原号恢复，保留未登记旧路径。 |

后续入口按模块第 332–336 行先在事务外定位依赖闭包。事务内依次取得 IAM 和全部审批人策略 → QTN Command → 适用的 Q13 业务范围 → 非 QTN 来源范围（BP 先于 EST）→ BP Mapping、ReverseClaim、Root → EST Scope、Root、Control、Usage → QTN Scope、Root、Claim、Draft、Review、Version、Control、Acceptance、Fact、Intent、Allocation、观察 → Sales 业务槽和新根 → Audit、Outbox。各层按注册顺序取适用锁，持到提交。缺依赖或有环拒绝，持报价根后不得倒取来源锁。I11 同样须提前规划报价和销售两侧的门。技术未知按 Q25 查原键。

当前衔接点如下，尚未接入新事务。

- `QuoteFactImpactV1.cs:177–238` 的 `HoldCurrent`、`Append` 和 `Read` 提供接受决定的同步核查与逐单清单。后续在相同根保护下核当前事实和原件，再登记真实采用，影响消息不能替代当前核查。
- `SalesOrderDraftOwnerV1.cs:47–75,222–231` 已有来源槽与创建校验，现有来源白名单未含 QTN。I10 需要参加外层事务。`ErpIntegration/ErpQuotationOrderFactory.cs:79–80` 的机会防重不适用于多单。

### 直接依赖边

| 任务定义中的边 | 本段与后续责任 |
| --- | --- |
| WP02-10 → WP04-12 | 共同事务、原结果与授权基础已交付，乙丙丁接写入和原键恢复。 |
| WP02-13 → WP04-12 | 审计与拆分余卡 WP02-13b 已交付，后段核真实审计写入、读权和回滚。 |
| WP04-11 → WP04-12 | 已有接受决定和更正历史，丙段接当前事实与订单采用。 |
| WP04-14 → WP04-12 | 已有销售草稿与稳定行，丙段接同事务来源创建。 |
| WP04-12 → WP04-16 | 复用已分配数量，随实际审批、信用和商业确认验证不二扣。 |
| WP04-12 → WP14-02 | CRM 转化与商业交接联验，核对真实来源、原号及结果。 |
| WP04-12 → WP14-03 | 联验报价、多单、需求释放和计划转单。 |
| WP04-12 → WP14-06 | 联验财务原义务、退货纠正与关账的来源和金额。 |
| WP04-12 → WP14-08 | 跨域撤权、未知结果、迟到和恢复联验。 |
| WP04-12 → WP14-09 | 隔离副本验证旧写者兼容、前滚迁移及应用回退。 |

## 乙一｜分配建账与内部存取

本段基于 `04ddb6c5ff01d2ca6057ae5de8390ff886f41036`。增加 Core 前滚迁移 `20270117100000_QuoteAllocationLedgerV1`、[封闭合同](../../../../CP6.Core/Services/Erp/QuoteAllocationContractV1.cs)、[存取](../../../../CP6.Core/Services/Erp/QuoteAllocationStoreV1.cs)及[逐表核对](../../../../CP6.Core/Services/Erp/QuoteAllocationStoreV1.Projection.cs)。上文甲段的计算和 29 项验证沿用。本段没有 HTTP、销售建单、BP 新用途、释放动作或旧报价回填。

### 存取和完整性

- 调用方传入已验证的租户上下文、环境、证据模式及保护提供方，持有同一 PostgreSQL 连接和外层事务。首次准备时创建集合修订 1。相同租户、报价、显式业务引用按原文摘要唯一，原文只进受保护原件。业务引用和命令号各有用途，重复引用在存取层拒绝追加。同义查回及异义处置留给乙二。
- 每条意图、预览、分配写入共同原件账，绑定租户、环境、根、操作人、序号、前项摘要和本次标识。只读重放逐条核验保护封套、输入输出摘要、序号和前项。每一版用原封版、控制、接受计划、客户决定、原命令及事实链复验。用历史时点的完整集合调用甲段计算，核对整份计划、所有版本戳、单价、净税、含税、尾差及每段端点。集合跨报价版累积，首次准备以外只有占用变化推进集合修订。
- 共同账按事件顺序重建预期行，七表实存行与预期行双向做 `EXCEPT ALL`。无共同原件且无任何投影时 `Read` 返回 null。已有意图但未占用时返回带正修订的空集合。缺行、多行、断档、金额或坐标不符、无法验证的释放均拒绝。区间以不预舍入的 numeric 存储，逐行限定 1–200 段。最终核写再读本次暂写和全部投影，任何错误都须由外层整笔回滚。
- 当前只存储预览所需的向量，来源、IAM、政策和观察值由后续共同门提供。此处不签发可执行计划。分配写入只登记由外层提供的关联标识和来源摘要，没有创建或证明真实销售订单。历史释放只接受与整份原分配一致且有独立已提交证明的记录，没有生产证明提供方、写方法或普通角色释放写权。

### 入口、锁与权限清单

| 入口 | 依赖与权限 |
| --- | --- |
| 宿主 | 没有新增或修改请求入口。恢复准入中间件及恢复标记、登录和会话、Space 强制审计、只读 GET 清单均不涉及本段。没有授予恢复权限。 |
| 共同读路径 | 外层先取适用 IAM、命令和来源门。复用 `FormalQuoteStoreV1.Hold("root")` 和 `OwnerAdmissionLocksV1` 的事务登记，再核已提交切点、封版、控制、接受、Fact、意图及分配。保存点回滚撤销其后取得的锁和登记。需要 pg_catalog 内置咨询锁、会话本地设置、快照、当前事务标识、JSON 函数及 pg_locks、pg_stat_xact_all_tables 等目录读权。已提交切点核查要解析 `cp6_platform_admin_guard_v1.root` 的关系名，所以每次读账（包括只为判断无账）都需要该模式的 USAGE，只读角色也须单独授予。PUBLIC 的模式权限已撤销。读账不需要 root 的 SELECT、UPDATE，也不需要该模式函数的 EXECUTE，这些只在下面写入触发时需要。没有额外表锁或行锁。只读角色实际执行读账尚未单独实测。 |
| 原件直接授权 | 逐表取 cp6_quote_v1 与 cp6_main_owner_v1 的模式 USAGE 和 operations、seals、controls、acceptance_plans、customer_decisions、acceptance_facts、active_acceptances 七张原件表直接 SELECT 的交集。写入再核七表直接 INSERT。清 PUBLIC 和默认溢授权，没有成员直授和列授权。只读角色没有写权。 |
| Prepare | 共同读路径，INSERT operations、order_intents、order_intent_revisions，首次再 INSERT allocation_sets。 |
| SavePreview | 共同读路径，INSERT operations、order_previews。准备和预览都不占量。 |
| AppendAllocation | 共同读路径，重验计划和集合，再 INSERT operations、order_intent_revisions、allocation_sets、allocations、allocation_ranges。每次读及最终核写都需新七表 SELECT，allocation_releases 只读。 |
| 触发器和内层函数 | operations 的 authority_gate 经 cp6_authentication_v1.acquire、cp6_platform_admin_guard_v1.acquire 更新保护根。普通写组已有两模式 USAGE、函数 EXECUTE、root 的 SELECT 和 revision UPDATE。新七表沿用 cp6_main_owner_v1.immutable 拒绝更新、删除和截断，不新增函数授权。身份目录登记七项触发器与一个迁移。 |

### 状态与后续动作

| 状态 | 谁能做什么 |
| --- | --- |
| 无账 | 报价 Owner 可在持根后首次准备。不能由此断定 Sales 无订单。 |
| PREPARED | 可保存多份预览。乙二接取消和原编号查回，同引用终态不复活。 |
| 已预览 | 乙三取得全部实际门，丙在采用前重核。另一笔先占、换证、政策升版、跨日、撤权、精度变化等情形重新获取依据，旧计划不换段。 |
| COMMITTED | 仍占用。后续确认复用。断线或未知先由原人按原号查回，Sales 未能证明整单安全取消时继续保占并对账。 |
| 证据不全 | 拒绝使用该集合，由对应 Owner 补证或修复后重读，不按空集重建，不局部返还。 |

### 验证与剩余出口

证据根 `D:/CP6-test-artifacts/WP04-12/b1-20261230T115117Z/`。十项目 Release、/m:2，PostgreSQL 18 隔离库，端口 55471–55475。每次构建和每组测试分别经 heavy-guard，测试复用同一候选产物，--no-build、--jobs 1。步骤、过滤条件与退出码见 steps.log。首次构建的非必需节点复用参数被 PowerShell 拆开，未进入编译。移除后 red2-build 和 green-build 均为 316 条警告、0 个错误。仅新增的迁移用例在 red-pg 明确报告缺迁移，见 logs/p001.test.log 第 6–8 行。

| 编号 | 隔离 PostgreSQL 实测和结果 | 用例及证据 |
| --- | --- | --- |
| A1 | 迁移红转绿。迁移前后比较 15 张表的全部历史记录，每表至少 3 条，其中控制历史 9 条（三份报价各有草稿、已签发、已接受），七表不回填，直接权限、默认溢授清除、列权限、撤组和跨租户外键通过。 | WP0412B1_Migration_preserves_originals_and_intersects_direct_grants，group-a/results/p001.trx |
| A2 | 普通成员取锁前切换，准备、保存预览、登记分配、提交读回和撤组失权通过。 | WP0412B1_Ordinary_member_writes_under_root_then_loses_access，group-a/results/p002.trx |
| A3 | 装完迁移的旧入口实写，通过并发接受只生成一份事实。 | WP0411A2_Concurrent_acceptance_returns_one_fact，同上 |
| B1 | 两种次序同根只锁一次，回滚到保存点重新取锁。保存点释放前后拒认自写，第二连接不可见，外层回滚后无孤儿。 | WP0412B1_Root_is_shared_and_savepoints_never_publish_staged_rows，group-b/results/p001.trx |
| B2 | 双连接用 pg_blocking_pids 确认等待。同引用不双生，两份预览可以指向同一空档，先占后旧计划失效。改金额、意图、事实或集合向量拒绝。 | WP0412B1_Two_connections_share_reference_and_cannot_reuse_an_occupied_plan，同上 |
| B3 | 错版、错决定、错环境、跨租户、漏写、坏区间、修订断档、篡改摘要、无证释放、不可变和范围约束通过。隔离库故障注入仅在持表锁的测试事务内暂停不可变触发器，提交之前恢复。 | WP0412B1_Broken_journal_ranges_revisions_and_unproved_release_are_never_empty，同上 |
| C1、C2 | 身份目录和身份依赖两项通过。 | IdentityDirectoryCoreCatalogPostgresTests 的 Reviewed_catalog_matches_packaged_migrations 与 Identity_dependencies_match_the_reviewed_definitions，catalog/results/p001.trx |

以上 8 项无失败、无跳过。来源与客户答复使用既有隔离夹具。新计划的来源、审批头、IAM、策略和观察水位为样本，销售订单、回执标识和来源摘要为模拟输入。未实测生产来源、有效释放、跨版本释放后再分配、真实销售建单、确认和取消、未知提交恢复或页面。未跑全量、远端 Actions、真实迁移或部署。

直接依赖边沿用上表。WP02-10 和 WP02-13（含 WP02-13b）的共同事务原件已用于本段，业务审计、持久消息和原号恢复仍须随真实写门核对。WP04-11 的接受原件已接入，WP04-14 的真实草稿留丙。原乙段还剩乙二 Q33–35 与 Q25、乙三 Q23。丙负责 Q24/I10 同事务建单和多单不重占，丁负责确认不二扣、I11 未知保占与整单取消、页面。WP04-16 和 WP14-02、03、06、08、09 的出口均保留，未将模拟的分配写入计为整卡验收。

## 乙二｜准备、查看、取消准备及按原号查回

基线 `87294e479efaffdb897e9b201b3f5edbbeceb797` 已含甲段和乙一。本段只处理正式报价。准备不占量，不创建订单，不追加 BPUse、订单采用、商业事件或出站消息。Q34 返回当前意图，不给出分配坐标或金额。Q23 留乙三。未改旧报价工厂、页面、Sales 白名单、迁移和角色授权。

### 调用合同

共同前缀为 `/api/main/v1/quotations`。POST 的 `Idempotency-Key` 按既有 UUID D 形解析，按值比较。可选 `If-Match` 按报价控制强标签校验。Q35 必须另传单个 `X-Intent-If-Match`，格式为 `"QTN-INTENT:{orderIntentId:D}:{revision}"`，拒绝弱标签、通配符、列表及重复值。不接受 Fact 条件头。输入、行和取消正文均封闭。经办人、租户和环境均取自宿主及当前事务。

|入口|输入与返回|授权和决定|
|---|---|---|
|Q33 POST `/{id}/versions/{versionNo}/order-intents`|`clientIntentRef` 和 `lines`。每行指定原 `lineId`、`unit` 与规范十进制字符串 `requestedQuantity`。返回 `commandKey`、`action` 和 `intent`。|普通报价读权、来源及回执字段权、`order-source.read`，新写另需 `order-source.prepare`。首次核准确封版、控制、原接受决定、有效指针、更正链、争议及原行单位、精度、数量和整批限制。服务器分配意图号，首修订 1。|
|Q34 GET `/{id}/order-intents/{intentId}`|按租户、环境、报价和意图查当前修订，返回报价、版本、意图号、修订、状态、强标签、引用和原行。|普通对象和字段读门、`order-source.read`。不要求仍有准备权或原命令查询权。|
|Q35 POST `/{id}/order-intents/{intentId}/cancel`|正文 `reason`，结果形状同 Q33。|同 Q33 新写。只准 PREPARED 及已证无订单。缺证明返回 503 `QUOTE_ORDER_ABSENCE_UNPROVEN`。过期或错对象强标签返回 412，终态不再取消。|
|Q25 GET `/commands/{key}`|按当前租户和原 Actor 读已提交的历史结果。先查要约、签发、控制、事实更正、接受，再查意图命令。|原人当前 `command.read` 加该原件全部披露权。新写动作撤回仍能查。其他人的命令不会进入本人的查回结果。|

`erp-quotation` 的两个新动作只登记到菜单 204 的目录，未自动授予任何角色。Q33 按租户、报价和显式业务引用定位。行按 UUID 排序，异版、异行、异量、异单位均冲突。另号同义只写自己的查回原件，不再次准备。取消后继续返回 CANCELLED，新业务用新引用。原命令用原号同体重放返回当时结果，异义且可披露返回 409。没有读权、不可见、缺对象及子键均沿用同一 404。响应禁止缓存。命令保护封套绑定环境、主体、方法、规范路由、完整正文及实收条件头，保留实收头数组。回读核原件、摘要、对象、结果、审计及历史修订，暂写只供提交前核对。

### 取消的生产边界和状态出路

`SalesOrderDraftOwnerV1.ValidateCreate` 只接 DIRECT_EVIDENCED、EXTERNAL_AUTHORIZED 和 REPEAT_REFERENCE。`QuoteAllocationStoreV1.AppendAllocation` 只保存调用方给出的关联标识。现有代码不能证明全部销售草稿只能和本账同事务产生。生产 Q35 未接无订单证明方，即使账中没有占用也拒绝取消。销售 Owner 后续须锁定真实业务槽，按租户、环境、报价、意图、修订及摘要出具同一事务持续到提交的独立证明，并排除在途和未知。隔离提供者仅用于验证该合同。取消仅追加修订，不动分配集合或旧计划。旧计划按原事件顺序仍可核对，采用前必须仍为 PREPARED 且修订一致。

|当前事实|可执行动作及下一步|
|---|---|
|可读且准确接受有效|有准备权者 Q33。单位不合、精度或整批限制不满足时改正该批，换新命令号。|
|PREPARED|获准读者 Q34，原人 Q25。来源换代、跨日、政策变化或撤回后旧命令仍是历史。新业务须重核接受。后续 Q23 会另核当时全部交易资格。|
|无订单已证|具准备权者持当前标签 Q35 后为 CANCELLED。引用终态保留。生产缺证明时继续保留准备，销售 Owner 核实并补接证明前不能取消，可独立准备其他业务。|
|已采用、在途、订单未知或已经取消|查看 Q34、原人 Q25，由销售经办人核对原单。不能通过 Q35 放回数量，不影响其他独立意图。整单取消和释放属 I11。|
|撤权、缺证、不可读|停止操作，身份管理员或原件 Owner 核实授权与证据后按原号重查。查不到不能证明未提交，不以坏账当空账。|
|回滚、迟交、断线、未知|确证本次回滚才能同号同体重试。先前已有未知时仍保留原号和正文，原人查 Q25，未观察到不换号。持续未决交报价 Owner 按原件与授权核实。|

### 逐入口锁和数据库权限

下表按路径叠加。涉及的模式均需 USAGE，表读均需 SELECT，函数调用均需 EXECUTE。测试的普通成员通过组继承，未变更迁移或生产实授。

|入口和顺序|所需对象与操作|
|---|---|
|四入口，认证前|Program.cs 的 PrivacyRestoreAdmissionMiddlewareV1 先读 pg_catalog.pg_database 的 oid、datname，调用 current_database()、shobj_description(oid,text)。普通库到此为止。带恢复标记时才读目标 cp6_privacy_disposition_v1.restore_admission，核两库身份用 inet_server_addr、inet_server_port，控制库事务内取认证根、读 cp6_scope_authorization_v1.environment 和 cp6_privacy_disposition_v1.restore_epoch、restore_outcomes，保持至响应完成。恢复角色独立，不给普通业务组恢复权限。|
|四入口，会话及租户|沿用登录签发和请求认证。AccessTokenAuthentication、AuthenticationInteractionStoreV1 查撤销、有效主体及会话，读 public.Sys_Users、Sys_Tenants、Sys_TenantSsoConfigs、Sys_RefreshTokens、Sys_BrowserSessions，cp6_authentication_v1.access_sessions、session_evidence、interactions。设备会话另核设备与策略版本 device_versions、device_policy_versions、shared_windows 及设备目录。启用 CRM 统一登录（CrmOidc:Enabled）时，网页令牌带会话族，请求认证和授权复查都要查 Sys_BrowserSessions 的 SELECT，缺它四个入口全部答 401。操作日志会尝试写 public.Sys_OperLogs，写不进不影响业务结果。TenantMiddleware 确定租户，沿用 CSRF、强制改密和 Authorize。非 Space 路由，不触发 Space_AuditEvent 或 cp6_cp936_length_v1。|
|四入口，业务读门|IAM 先取 cp6_authentication_v1.acquire → cp6_platform_admin_guard_v1.acquire，root 需 SELECT、UPDATE(revision)。身份、角色、部门、菜单、动作、字段及数据范围逐表见 [WP04-11 身份与范围](../WP04-11/DELIVERY.md#身份与范围)。cp6_scope_authorization_v1.writers_ready 核 pg_trigger、current_setting、unnest、format、to_regclass，读 environment，fences 按租户、环境、WF_AUTH 取 FOR UPDATE，需列级 UPDATE 权，终检再核 epoch、row_version、enabled、writer_profile 及映射。复用 Visible、RequireDisclosure 的 query、price.read、source.read、UnitPrice、Amount 和业务组织范围，有估算时另核 costbasis.read、估算查询范围及金额。|
|Q33、Q35|IAM 与范围 → 按主体和命令号预读、取 offer-command 事务咨询锁并复查 → 准确版及适用来源披露 → 跨入口碰撞核对 → 新写动作及报价根 → 封版、控制、接受、Fact、意图与全账 → 适用无订单证明 → 审计及末检。跨入口披露使用独立保存点，回滚不带出其锁与终检。意图和引用串行保护复用报价根，无倒取来源锁。Q33 首次 INSERT cp6_quote_v1.order_intents、order_intent_revisions，第一笔再 INSERT allocation_sets。Q35 有证仅 INSERT order_intent_revisions。两者 INSERT cp6_main_owner_v1.operations，含受保护回执和 audit_json。无 UPDATE、DELETE 或释放写权。|
|Q34|走 ExecuteOfferAsync 的只读 query 分支，身份和可信范围 → 普通对象可见门 → 准确子键和来源 → 报价根与完整重放 → 复读权限 → 最后整体核来源期限。无新交易运营图表锁、命令写锁、业务追加或独立提交。|
|Q25 及跨入口核对|IAM、范围及原件读权 → 本人共同原件 → 原有各自披露路径或意图准确版、来源、报价根与重放。旧命令所需表、来源和函数沿用 [WP04-11 公共读和签发原件](../WP04-11/DELIVERY.md#公共读和签发原件) 及该文历史用途清单。命中意图不要求当前仍可新签发或接受。无新写。|
|四入口，来源和业务原件|受理来源仅复用 HoldQuoteAsync 的历史 query、result 和 ReadQuoteMapping 的法人、据点读门，见 [WP04-11 条件来源](../WP04-11/DELIVERY.md#受理续证和有条件的工程来源)。读 cp6_main_owner_v1.operations 的租户、Owner、操作、Actor、合同、状态、对象、输入与摘要、结果、审计。读 cp6_quote_v1.bindings、claims、seals、controls、acceptance_plans、customer_decisions、acceptance_facts、active_acceptances 及乙一七表全部列。读原件执行 pg_current_snapshot、pg_current_xact_id_if_assigned、pg_backend_pid、current_setting、pg_locks、pg_stat_xact_all_tables，共根锁用 set_config、hashtextextended、pg_advisory_xact_lock。核账用 to_jsonb、jsonb_each、jsonb_array_elements、jsonb_build_object，写入用 jsonb_populate_recordset。|
|写入内层|operations 的 authority_gate 经 cp6_authentication_v1.before_change 取上述两层 acquire。延迟检查、内层 JSON 及二进制函数沿用 [WP04-11 提交和间接调用](../WP04-11/DELIVERY.md#提交和间接调用)。七表沿用 cp6_main_owner_v1.immutable。已安装触发器由数据库调用。报价根锁由 OwnerAdmissionLocksV1 在同事务登记，回滚保存点后重取。业务和命令原件由外层一次提交。|

### 乙二验收与原卡出口

证据目录为 `D:/CP6-test-artifacts/WP04-12/b2-20261230T152835Z/`，步骤见 steps.log，逐例结果见 verified-tests.txt。十项目 Release、/m:2，每次构建结束释放编译服务。数据库为本席位 PostgreSQL 18 隔离库，使用分配区间内的 55850–55854。每步单独经 heavy-guard，--no-build、--jobs 1，单组最多四条库例。分组见下表，编号对应 [意图用例](../../../../CP6.Tests/Erp/QuoteOrderIntentPostgreSqlTests.cs) 的方法前缀。

|检查|实测范围与证据|
|---|---|
|红态与构建|red-build、green-build、final-build 各 316 条警告、0 个错误。red-routes 只运行新增权限断言，缺路由失败，见 logs/p001.test.log 第 3–10 行。routes/results/p001.trx 两个完整权限测试类 20 项通过，含新增断言，未放宽旧豁免。|
|A1–A4|first-a 的两连接同引用、同号异体、准确行单位及数量、强标签、并发取消与采用、缺证或失证、已占和未知共四项通过。旧计划仍可核验，无法继续采用。|
|B1–B4|first-b 双向碰撞和隐藏、40001 和丢提交回包、对象或子键与撤权同体、保存点与最后一笔审计失败四项通过。|
|D1–D4|first-d 四项通过。Kestrel 实际 HTTP、普通组成员、严格输入、缓存头与隐藏字节，接受撤回及异版重用，查空后迟交，乙一原件属性顺序、原文和摘要比对。|
|最终读路径|复核发现 Q34 若在普通事务的前置回调核期限，后续授权等待仍可能跨过到期点。最终改为报价只读事务，授权结束后按数据库时点复验。source 组 A3、A4、B3 和受理过期 Source 四项通过，read 组 D1、D2、D4 三项通过。其余 A1、A2、B1、B2、B4、D3 不经过变动的 Q34 事务分支，命令写入和原号查询的实际参数及验证输入未变，复用 first-a、first-b、first-d，不重复执行。|
|原路径回归|ledger-1 的 QuoteAllocationStorePostgreSqlTests 四项与 recovery-1 的 QuoteIssuePostgreSqlTests.Recovery 三项全部通过。QuoteAcceptanceRacePostgreSqlTests 选择 24 项，race-8、race-2、race-6、race-1、race-3、race-7 均通过，涵盖并发、普通成员、原编号、提交未知、受理和更正。按影响定向选择，另有 8 项没有运行，未计入通过。随后主总控用同一编译产物补跑这 8 项，全部通过，原件在 D:/CP6-test-artifacts/WP04-12/b2-lead-20261230T170850Z/，race-4、race-5 各 4 项。详见 remaining-race.txt。|
|合计|候选 70 次通过，去重 64 项，无失败、无跳过。红态单独保留。分组脚本在剩余 317 有效秒时以 65 停止排入后续组，已执行的测试组退出码均为 0。|

验证期间本地 origin/main 从派工基线推进至 `52c85d877df93831e37e07c24665d65a29c4099a`。#1608 涉及 PostgreSQL 工程配置和两个工作流，480 个差异文件与本卡 18 个文件无交集。上述实测只对应派工基线上的本地候选，未合入新目标联验。

测试服务使用隔离主体和动作过滤适配器，Owner 的授权、范围、共同事务、封套重放和数据库写入为实际代码。没有用生产身份、实际 CRM 或客户证据，未跑完整 Program 登录链。成功取消使用模拟销售证明，失证在提交前拦截。旧计划和模拟占用只用于核验状态迁移，没有创建真实订单。甲段未变计算复用上文 29 项，乙一未变迁移和目录复用上文 A1、C1、C2。没有运行全量、远端 Actions、真实迁移、发布或部署。

|原 AC 或依赖|本次覆盖和剩余出口|
|---|---|
|正例一报价多单不重占|A1、A2 证明不同业务引用可以独立准备、同义不重建。乙三 Q23 核全门和向量，丙 Q24/I10 核真实多单并发、同事务建单与不超量。|
|正例确认不二扣|本段不消费数量，丁随订单确认核原占用复用。|
|反例 UNKNOWN 不释放|A3、A4 确认缺证明、未知或已占均不能用 Q35 退量。真实整单取消未知与释放原件由丁 I11 验证。|
|反例不按机会一单去重、不冒部分释放|意图按报价和业务引用区分，未改旧机会工厂。丙核真实按意图防第二单，丁核不允许部分释放及页面恢复。|
|WP02-10、WP02-13（含 13b）→ WP04-12|已消费共同事务、可信身份、原件及审计。此段无外部业务消息，丙随订单核持久交付。|
|WP04-11、WP04-14 → WP04-12|已使用封版、原接受及更正事实。Sales 草稿和稳定行、实际无订单持续证明待 Sales 接入，不能据 Q34 推断已建单。|
|WP04-12 → WP04-16、WP14-02、03、06、08、09|逐边责任沿用上文“直接依赖边”。重新从 task-definitions.json 反查一致，未提前解锁。|

## 乙三｜Q23 报价转单可分配预览

基线 `096fd137f414df639e31e4a82980c34ba5174fe3`，已含乙一 #1606、乙二 #1609。新入口为 `POST /api/main/v1/quotations/{id}/versions/{versionNo}/order-source-preview`。本段只冻结计划。生产尚无报价来源的 Sales 建单资格提供方。其余门通过后仍返回 503 `QUOTE_SALES_CREATION_UNPROVEN`，由销售订单负责人补接。隔离测试显式提供的证明不能用于生产。未新增迁移、角色授权、订单、占量、BP 用途、估算用途或消息，未改旧报价工厂、Sales 来源白名单或页面。

### 输入、结果和后续办理

- 使用单个 UUID D 形 `Idempotency-Key`。可选 `If-Match` 按控制强标签核对，拒绝意图和 Fact 条件头。封闭正文为 `orderIntentId`、`salesOrganization`、可选 `expectedPlanId` 和 `mappingRenewalId`。组织代码须对应当前租户启用的销售部门映射及健康组织树。租户、环境、主体、原行、单位、数量及价格均从受保护上下文和原件读取。
- 首次预览不传旧计划号。指定旧计划时只核同一经办人、准确意图和版本，依据改变会拒绝，不能静默改段。要采用变动后的依据，经办人须核清原结果，再显式发起新预览。每份计划有独立 `planId`，同一空档可同时预览。返回 `commandKey`、`action`、`intent` 和 `preview`。后者列组织、币种、集合修订、按行单价、数量、净额、税、含税额、净额尾差和升序半开区间的净税。十进制保持字符串。历史及新回执均标 `requiresRevalidation=true`。
- Q25 和同号同体为历史查回。共用乙二的命令地址、保护封套、实收头、方法、路由、完整正文和审计。新增可空属性为空时不序列化。已提交的计划按原账重放，历史披露核实原件、准确意图与当时全计划。异义且可披露返回 409。撤销新写资格不会让已提交历史变成未登记。原人失去回执读权、对象或子键不可见时统一 404，禁止据此换号。
- 采用仍归丙段。旧 `AppendAllocation` 不能直接消费携带销售资格的 Q23 计划。丙段须持同一事务的全部共同门，精确比对全向量、计划和销售原件，再与真实订单及采用清单一次提交。只按旧余额、只看预览号或以历史查回代替当前核准均不可用。

|当前状态或变化|办理人和出路|
|---|---|
|可读 PREPARED，依据完整|有预览、准备和销售资格的经办人发起 Q23。本人查 Q25，读者查 Q34。计划不改变准备状态。|
|缺建单证明、临时不可用或锁未证|销售负责人接入正式证明，相关来源负责人恢复共同门。原意图保留，可办其他独立业务。已证本次回滚才能原号同体再试。|
|QUOTE_SALES_CREATION_DENIED|仅在销售证明主体准确、有效且受保护时返回 409。由销售订单负责人核实该意图的建单条件。|
|QUOTE_SALES_CREATION_CHANGED、QUOTE_SALES_CREATION_EXPIRED、QUOTE_SALES_CREATION_UNPROVEN|证明变化或过期返回 412，未核实证明返回 503。销售订单负责人核对证明对象、当前期限和版本。恢复后重新预览，不记成确定拒绝。|
|经办人不可读、缺动作或字段权限，找不到报价、版本、组织、意图或本人计划|统一 404。经办人核对地址、组织和身份，权限管理员恢复后再查。不能据此判断原号未登记。|
|QUOTE_EXPIRED|报价经办人找客户重新确认或出新版。续办客户关系证明不能延长报价期限。|
|QUOTE_NOT_ISSUED、QUOTE_REISSUE_REQUIRED、DOCUMENT_NOT_REGISTERED、QUOTE_NOT_ACCEPTED|报价经办人核对封版、签发件及客户决定，补办签发或接受后再准备。换版须用新业务引用。|
|QUOTE_MAPPING_EXPIRED|接受时的关系证明已过期。请先重新续证，再带上续证编号预览。只办证、只确认原关系均不换证。|
|QUOTE_MAPPING_RENEWAL_INVALID、QUOTE_MAPPING_RENEWAL_EXPIRED|经办人核对本次受理的客户、账户、法人和关系修订。错号改正，过期请客户档案负责人重新续证。|
|QUOTE_PREVIEW_RENEWAL_CHANGED|经办人核对旧结果，带新续证另号预览，不沿用旧计划号。其他人另办续证不会自动替换已选证。|
|QUOTE_APPROVER_DISABLED、QUOTE_APPROVER_INELIGIBLE|原审批人停用或不再具有该报价的审批资格。请审批负责人核对人员和确认权限，必要时按现行流程重新送审。|
|QUOTE_SALESPERSON_DISABLED、QUOTE_SALESPERSON_CHANGED|销售负责人核实原业务员及所属据点，恢复有效档案或换人出新版。复核期间档案变化须重新预览。|
|QUOTE_PREVIEW_FACT_CHANGED、CUSTOMER_EVIDENCE_CHANGED、ACCEPTANCE_EVIDENCE_REQUIRED、CUSTOMER_EVIDENCE_UNAVAILABLE|客户证据负责人核对原决定、争议、代表权和证据版本，必要时完成更正。证据失效时不能凭历史预览继续。|
|PARTIAL_ACCEPTANCE_REQUIRES_NEW_VERSION、EVIDENCE_DOCUMENT_MISMATCH|报价经办人向客户核对签发文件、范围和内容。仅部分接受或附带改动时出新版。|
|ASSESSMENT_UNAVAILABLE、ASSESSMENT_UNPROVEN、CORRECTION_PLAN_STALE|更正负责人复核最新评估和更正链。待可取得有效评估后重新预览。|
|QUOTE_STALE、QUOTE_PREVIEW_AUTHORITY_CHANGED、QUOTE_PREVIEW_APPROVAL_CHANGED、QUOTE_PREVIEW_BASIS_CHANGED|经办人核实最新封版和控制、部门和权限、审批政策及依据，变化后另号预览。|
|QUOTE_SOURCE_STALE、QUOTE_SOURCE_EXPIRED、QUOTE_SOURCES_REQUIRED、QUOTE_LINE_SOURCE_INVALID|报价负责人核对商业版本、有效期、行单位、精度及价格原件。原版不再适用时重出新版。|
|QUOTE_OWNER_PRICE_MISMATCH、QUOTE_PRICE_SOURCE_INVALID、QUOTE_ZERO_FORBIDDEN|定价负责人核对原价来源、零价政策和适用版本，修正后重新报价。|
|QUOTE_RATE_CHANGED、QUOTE_FX_INVALID、QUOTE_ENGINEERING_CHANGED、QUOTE_ENGINEERING_COVERAGE_UNPROVEN、QUOTE_ESTIMATE_MISMATCH|财务、工程或估价负责人按原币对、适用日、技术裁定和估算用途复核。变更后按新依据办理。|
|BP_FROZEN、QUOTE_PARTNER_CHANGED、QUOTE_MAPPING_UNPROVEN|客户档案负责人核实交易冻结、伙伴档案、关联账户及映射决定，恢复有效关系或按新客户依据重出报价。|
|QUOTE_DECISION_CHANGED、QUOTE_DECISION_MISMATCH、QUOTE_APPLICATION_REQUIRED、QUOTE_WITHDRAWAL_MISMATCH|审批负责人核对批准决定、撤回记录和应用回执，补齐或重走审批。|
|QUOTE_REVIEW_EVIDENCE_INVALID、QUOTE_REVIEW_POLICY_INVALID、QUOTE_REVIEW_ACTOR_MISMATCH|审批负责人按提交时的政策核对审批人、代理人和投票原件，必要时重新送审。|
|SOURCE_OFFER_CLAIM_REQUIRED、SOURCE_BINDING_CONFLICT、INCOMPLETE、QUOTE_ORIGINAL_UNAVAILABLE、REPLAY_EVIDENCE_UNAVAILABLE|报价负责人会同受理方核对认领、受理结果、发布前驱及受保护原件，补齐后再试。|
|QUOTE_PREVIEW_ALLOCATION_CHANGED、QUOTE_ALLOCATION_EXCEEDED、QUOTE_ALLOCATION_BATCH_INVALID、QUOTE_ALLOCATION_RANGE_LIMIT|销售经办人重核剩余量、完整批次和每行 200 段限制，调整需求后另行准备。|
|QUOTE_ADOPTIONS_UNPROVEN、QUOTE_ALLOCATION_EVIDENCE_UNAVAILABLE、QUOTE_ALLOCATION_OVERLAP、QUOTE_ALLOCATION_INVALID、QUOTE_ALLOCATION_RANGE_INVALID|报价与销售负责人对账，核清采用、占量及释放的逐笔对应后再试。|
|QUOTE_COMMAND_INVALID、COMMAND_KEY_REUSED|经办人核对请求字段及条件头。原号已用于其他正文时先查回，确认另办才换号。|
|QUOTE_SOURCE_UNAVAILABLE、OWNER_PARTICIPANT_UNPROVEN、LOCK_PLAN_UNPROVEN、AUDIT_UNAVAILABLE、TECHNICAL_RETRY|来源、平台或审计负责人分别恢复读源、共同事务保护或审计。仅在本次已证回滚、此前无未决提交时可按原号同体再试。|
|部门、菜单、字段或身份变化|权限管理员复核。不可读时不披露存在性，恢复当前读权后原人查原号。权限版本变化须重新预览。|
|另一行占用、整份释放、余量不足、整批或段数限制|经办人重核全账，不自动替换，按原行和单位重新准备或显式重新预览。已释放历史仍入戳。只阻断该报价不完备的核对。|
|QUOTE_INTENT_NOT_PREPARED，包括 CANCELLED、COMMITTED、在途或未知|停止新预览，查 Q34、本人 Q25 和销售原结果。取消后的新需求另立意图。未明交销售与报价负责人核实，不释放坐标。|
|OPERATIONS_OUTCOME_UNKNOWN、断线、未观察到|保留编号、正文与条件头，原人查 Q25。仍未明时由报价负责人核实命令原件、账与审计，不覆盖原请求。|

### 乙三返工 R1｜受理报价选证与丙段准入

直接录入时省略 `mappingRenewalId`。CRM 受理时，不传沿用原接受所用的关系证明，传入时只能使用指定的已提交证明。编号为非空 UUID，空值省略，保留旧命令封套。办理续证仍用 WP04-42 的独立入口。经办人先确认本报价的受理来源，再按该来源的账户和客户关系办理，取返回的 `proofId`。续证从本次账户取证的来源时刻起十分钟内有效，右端点已失效。不得自动改取较新的证明。

Q23 复用 Q28 的接受原件、伙伴用途及映射门。BP 证明按关系签发，不含报价号。报价方另外核对报价、封版、要约、受理请求和结果。更换证明时，按原观察或原续证还原当时的全部依赖，与接受回执逐项比对。新证明须对应同租户、法人、账户、伙伴、关系修订、原始观察、身份版本和签认决定。计划在 `MAPPING_RENEWAL` 来源中保存新证明编号、版本和摘要，不改原接受回执或用途。客户接受证据仍核完整原件、代表权和授权版本，单独刷新观察到期时刻不改变旧计划依据。每次使用和最后一次授权等待后均核有效期。

丙段 Q24/I10 生成草稿须在同一事务重新核对上述来源、明确选用的续证和计划全部依据，再核销售证明、占量和订单。过期、换证、人员或依据变化均不得直接采用历史计划。换证后须重新预览。Q28 仍按原接受证据查询，Q25 仅返回历史结果。

### 锁序、原件和失效

1. Q23 经 `OfferRun` 取得身份、可信范围、普通披露和报价意图读权。预读本人原号，缺号时先保护审批人，取得 `offer-command` 后复查。先核目标版、组织及意图子键。已命中走原披露，跨域碰撞复用乙二保存点。新写再查独立 `order-source.preview`、`order-source.prepare`、订单读写和字段、受理及映射范围、文档和客户证据读权。原审批人预检失败时仍先核经办人的伙伴披露及指定旧计划的归属。菜单 204 仅登记预览动作，默认不授角色。
2. 新预览与 Q28 共用 `CurrentAcceptanceBasis` 和 `ProtectAcceptance`。核签发件、文档、接受原决定、原用途、原计划和完整更正前驱。依次为伙伴命令、要约业务范围、适用受理和 BP 法人门、映射与反向认领、伙伴和身份、运营图及适用工程和 EST 取证、原审批复算、评估及当前客户证据、报价根。持根后复验已持来源、最新封版、控制和接受指针，核事实、争议、采用清单、意图及七表。Q23 不创建封版，不取新封版槽。
3. 以准确版的订单、回执、分配和来源摘要双向比对采用清单。错位拒绝，不叠加两边数量。报价账仍重放全部历史，按原版核释放证明。按每条原行最左空档计算，单行最多 200 段，整批不可拆。依次固化根和工作头修订、控制、封版摘要、意图修订和摘要、有效 Fact、审批决定流与应用回执、政策、IAM 和范围快照、BP 与来源、逐行 EST 水位、接受复核摘要、采用清单修订与摘要、分配集合及含释放的逐笔戳。新计划另绑定经办人、销售组织及映射部门、计划摘要和销售证明。
4. 最后取得 Sales 同连接保护。预览与命令、审计同事务追加，复读计划原件和七表、命令、控制及销售证明。最终授权等待之后按数据库时点整体复核有效期。40001 整笔重试，提交未明不出回滚证明。Q25 走乙二原顺序和历史读门，只增销售读范围与计划比对，不取新销售资格、不执行新交易。

### Q23 与原号查回的逐入口权限

以下为应用运行要求。每个涉及的模式均需 USAGE，函数均需 EXECUTE。各行按实际分支叠加。未改实授，部署前仍由对应负责人核实。普通成员测试通过组继承，覆盖直报路径；没有用该组推断最小授权。

|入口及阶段|对象、锁和权限|
|---|---|
|Q23、Q25，认证之前|Program.cs 3907 起，PrivacyRestoreAdmissionMiddlewareV1 查询 pg_catalog.pg_database 的 oid、datname，执行 current_database()、shobj_description(oid,text)。普通库到此为止。带恢复标记才读 cp6_privacy_disposition_v1.restore_admission，调用 inet_server_addr、inet_server_port，独立控制库另核认证根、cp6_scope_authorization_v1.environment、cp6_privacy_disposition_v1.restore_epoch、restore_outcomes，持至响应完成。恢复角色单独配置，普通业务角色不授。|
|两入口，登录和会话|沿用乙二宿主路径。public 的 Sys_Users、Sys_Tenants、Sys_TenantSsoConfigs、Sys_RefreshTokens、带会话族时的 Sys_BrowserSessions 和 cp6_authentication_v1.access_sessions、session_evidence、interactions 逐表 SELECT。设备分支另查 device_versions、device_policy_versions、shared_windows 和设备目录。TenantMiddleware、CSRF、改密门、Authorize、RequirePermission 仍适用。public.Sys_OperLogs 尝试 INSERT。两入口均非 Space，不写 Space_AuditEvent，本次预览表约束不调用 cp6_cp936_length_v1。|
|两入口，身份与围栏|cp6_authentication_v1.acquire → cp6_platform_admin_guard_v1.acquire，含后者模式 USAGE 和 root 的 SELECT、UPDATE(revision)。[身份与范围](../WP04-11/DELIVERY.md#身份与范围)中的角色、角色成员、菜单、字段权限、数据范围和健康部门树各表 SELECT。cp6_authentication_v1.identity_admission_revisions 读 tenant_id、object_key、revision，cp6_order_owner_v1.department_mappings 读 tenant_id、code、department_id、enabled。健康树用 pg_catalog.bpcharsend、convert_from。cp6_scope_authorization_v1.environment 只读，fences 需 SELECT 和 UPDATE 支持 FOR UPDATE。writers_ready 内查 pg_trigger，调用 current_setting、unnest、format、to_regclass。|
|两入口，原件读取|cp6_main_owner_v1.operations 的租户、Owner、操作、主体、合同、输入、摘要、状态、对象、结果与审计 SELECT。cp6_quote_v1.bindings、claims、seals、controls、acceptance_plans、customer_decisions、acceptance_facts、active_acceptances、correction_plans 及乙一七表 SELECT。七表逐行转 JSON 核对所有列。原件与锁调用 pg_current_snapshot、pg_current_xact_id_if_assigned、pg_backend_pid、current_setting、set_config、hashtextextended、pg_advisory_xact_lock、pg_advisory_xact_lock_shared、clock_timestamp、count，读 pg_locks、pg_stat_xact_all_tables。投影用 to_jsonb、jsonb_each、jsonb_array_elements、jsonb_build_object。|
|Q25 及 Q23 原号重放|原人 command.read、query、price.read、source.read、order-source.read、报价范围及金额和单价读权。有估算另核 costbasis.read 和 EST 查询、范围、金额。销售订单 erp-order.query 和 order 的单价、金额读权，按已存组织重新核映射和范围。受理仅走 [历史披露](../WP04-11/DELIVERY.md#受理续证和有条件的工程来源)，不因原号重放重新登记用途。命中别类原号按其自身披露权限核对，沿用乙二及 [签发原件](../WP04-41/DELIVERY.md#丙段普通角色权限清单)。|
|Q23 新预览，资格和签发|以上读权另加 order-source.preview、order-source.prepare、document.read、customer.evidence.read 和 erp-order.add，销售字段 UnitPrice、Amount 读写交集。销售组织按请求的业务代码核真实映射，不从报价据点推导。cp6_quote_v1.document_plans、issued_documents 和 main_bp.use_receipts SELECT。I08 和更正后适用的 I18 需同连接保护；原件责任方另核其权限。Sales 提供方未接入，无订单表写权需求。|
|Q23 新预览，BP 与 EST|[完整准入](../WP04-11/DELIVERY.md#历史用途和完整准入)及[条件来源逐表清单](../WP04-11/DELIVERY.md#受理续证和有条件的工程来源)按 Q28 分支。main_bp.scopes、use_writer_scopes、bases、base_grants、option_values、public.M_Base 均 SELECT 和 FOR SHARE，需要 UPDATE，分别可用 revision、primary_writer、base_cd、base_cd、code 与 M_Base 锁列权限。public.M_Staff SELECT 并复验行版本。读伙伴 heads、profile_revisions、relations，调用 main_bp.lock_use_scope、use_scope_held、use_scope_key、use_guards_ready 及 cp6_business_partner_identity_v1.payload。公开伙伴主表、身份表、财务和工程来源各 SHARE 或 SHARE ROW EXCLUSIVE 表锁需相应表级 UPDATE。运营图按 [WP04-41 运营图](../WP04-41/DELIVERY.md#丙段普通角色权限清单) 第 269–277 行逐表 UPDATE 取锁，单纯取锁不要求额外 SELECT。EST 有引用时查 cp6_estimate_price_v2.estimate_drafts、versions、calculation_runs、usages、controls、usage_corrections，按原件复核，不追加使用。|
|Q23 受理、财务与审批增量|仅受理来源读 erp_integration.ic_inbox_v1、ic_slot_v1、ic_handoff_v1、ic_request_v1、ic_decision_v1、ic_intake_v1、ic_command_v1、ic_execution_v1、ic_result_v1 和 cp6_quote_v1.outbox。main_bp.mapping_slots、mapping_reverse_claims、mapping_use_guards、mapping_authorities 需 SELECT、UPDATE(tenant_id) 支持 FOR SHARE。映射版本、观察、身份、决定、事件和指定 mapping_renewals 只读。沿用或显式选用续证时另核 customer.decide，换证最多再开封一份原接受时的旧证。预览不写续证、命令或审计三表，不发布。财务依赖的 SHARE NOWAIT 亦需表级 UPDATE，bank_proof 内调 bank_material，汇率适用 gate、pin_context。审批 decisions、submissions 和 ready 逐层调用按 [WP04-41 间接路径](../WP04-41/DELIVERY.md#五条路径的函数视图和间接调用)，覆盖 decision、tasks、start、intake、binding、workflow_authoring 各模式，核 pg_trigger 和 to_regprocedure。|
|Q23 追加及内层|仅 INSERT cp6_quote_v1.order_previews 的 tenant_id、quote_id、intent_id、intent_revision、plan_id、set_revision、plan_digest 和 cp6_main_owner_v1.operations 的计划与命令原件。调用 jsonb_populate_recordset。authority_gate 经 cp6_authentication_v1.before_change 及两层 acquire。延迟触发 cp6_location_rule_review_control_v1.command_complete、cp6_controlled_document_v1.availability_complete、cp6_requirement_impact_v1.complete，按 Owner 分流。内层 JSON、二进制和外键检查见 [提交和间接调用](../WP04-11/DELIVERY.md#提交和间接调用)。已安装触发器由数据库调用。无配额集合、订单、用途和 outbox 写入。|

### 原 AC 与依赖边

|原验收或依赖|覆盖和剩余出口|
|---|---|
|一报价合法分给多单，无重叠超量|本段仅证意图与计划不占量、全账补集和变化失效。丙段 Q24/I10 须复验资格、并发争用、同事务真实多单不超占。|
|确认不二扣|本段未确认，丁段与 WP04-16 复核既有占用转换。|
|取消未知不能释放|预览无释放权，未知、取消中、取消未知仍保占。丁段以 I11 验实际整单取消与未知结果。|
|不按机会一单去重，不以部分释放冒充 I11|本段按准确意图和原行，不复用旧工厂。丙段核销售来源唯一，丁段核全量释放及页面。|
|WP02-10、WP02-13 及余卡 WP02-13b|使用当前授权、外层共同事务、原号和审计。丙段随真实销售效果补持久交付。|
|WP04-11、WP04-14|消费签发、接受、证据更正和采用清单。正式 Sales 证明、稳定行、新用途和同事务建单留丙。|
|WP04-16、WP14-02、WP14-03、WP14-06、WP14-08、WP14-09|沿用本文件“直接依赖边”逐卡分工，分别保留确认、CRM 交接、多单计划、财务、撤权及恢复、旧写者与前滚验证。不解锁下游。|

### 乙三验收与验证复用

证据根为 `D:/CP6-test-artifacts/WP04-12/b3-20261230T183300Z/`，分组、退出码及逐项结果见 steps.log、test-list.txt、verified-tests.txt 和各组 results 下全部 TRX。每步经 WP0412-B3 重锁，Release 十项目 /m:2，构建后释放编译服务。单席串行，PostgreSQL 18 隔离库，端口区间 55850–55854，测试使用 --no-build、--jobs 1。T 指 [Q23 数据库用例](../../../../CP6.Tests/Erp/QuoteOrderPreviewPostgreSqlTests.cs)，U 指 [分配计算用例](../../../../CP6.Tests/Erp/FormalQuoteAllocationTests.cs)，新增前缀均为 WP0412B3_。

|组|实测和原件|
|---|---|
|红态|red-routes 只跑新增动作断言，因路由不存在失败。red-denial 的 T:D6 只在销售方明确拒绝时失败，预期 409、实得 503。两组日志见各自 logs/p001.test.log 第 3–10 行。|
|构建|red-build 通过。green-build 遇到 CS0833，审批与来源两个属性同名，改为 Approval 与 Pricing 后 candidate-build 通过。新增 D5、D6 后 probe-build 通过。分开校验销售证明与资格后 final-build 为 316 条警告、0 个错误。没有因测试写错而重编。|
|preview-first|4 项通过。T:C1 双连接同空档各存一份计划，未提交不可见、无占量或订单、维持两份既有 BP 用途。新旧命令碰撞和撤写留读。T:D1 换证、旧计划失效、换证后另批直接准备、审批人失权。T:D2 缺完整门、证据和资格变化、审计失败整笔回滚。T:D3 普通组成员先切角色，Kestrel 实际 HTTP 核封闭输入、大写 UUID、原号字节、no-store、子键和字段撤销同体，以及缺 Sales 提供方的 503。|
|preview-unit|26 项通过，含两套 ERP 权限清单和 5 项新增计算及原件核对。U:C2 验 0.335 × 3 得 0.34、0.33、0.33，中段复用仍 0.33。U:C3 同品不同原行、整批、200/201 段。U:C4 另一行改变和整份释放后，等额余额仍不匹配。另两项核跨 Owner 错主体、错版本字段、缺失和采用目录缺侧或重复。|
|preview-last|2 项通过。T:D4 序列化失败后整笔重试、提交回包丢失查回、取消后不得使用。T:D5 错对象、弱标签、星号、列表和重复头，销售部门停用再启仍失效，另一连接抢先撤回来源后拒绝签发。|
|qualified|final-build 后复验修改所及的销售证明判断和拒绝提示。p001 为 U 的销售证明用例，p002 为 T:D2、D5、D6，4 项通过，覆盖有效明确拒绝 409、过期 412、缺证及错 Owner 503，均无孤儿。前组其余输入与实际分支未变，复用通过原件。|
|recovery、ledger|final-build 下 QuoteIssuePostgreSqlTests.Recovery 3 项和 QuoteAllocationStorePostgreSqlTests 4 项通过。覆盖旧原号、按版披露、范围变化、普通组及撤组、同根双序与保存点、双连接和损坏历史。|
|current、decision|同一产物定向跑 QuoteAcceptanceRacePostgreSqlTests 8 项通过。包括双标签更正、丢提交回包、采用链回滚、普通成员、撤回和证据未证、过期、换版及客户冻结。|
|intent-read、intent-history|同一产物复验乙二 B1–B4、D1、D2、D4 和 Source 共 8 项。包括新旧命令域碰撞、未提交隔离和审计回滚、提交未知与撤权、旧封套、版本更替、受理期限和普通成员 HTTP。|

成功组共 59 次通过，按用例去重 56 项，零失败、零跳过。qualified 重验的 D2、D5、销售证明用例只各计一次。两份预期失败的红态和一次编译错误单列，不计入通过。各 TRX 汇总在 counts.txt。preview-unit 有一个旧权限用例名称被脱敏，按全组 26 项均执行且通过核数。原算法仅将结果类型公开以便返回，未变算术与旧迁移沿用甲段及乙一 A1、C1、C2 证据。

已按影响选取接受竞态 8/32 和原意图 8/13，其他 24 项接受竞态和 5 项原意图未在本轮运行，不计通过。来源和外部决定使用原隔离夹具，模拟 Sales 证明仅在测试中接入。C2–C4 使用构造的数量、占用和释放历史，未执行真实释放。HTTP 为 Kestrel、隔离主体及权限适配器，Owner、数据库和成员组为实测，未跑完整 Program 登录链或生产最小权限组。无正式 Sales 建单、确认、取消、迁移、真实 CRM 采用、页面、全量、远端 Actions、推送或部署。


### 乙三返工 R1 验证记录

本轮以 `17bd5bd5b679c428feaa71f6b62de419bb5869b1` 为开工头。证据根为 `D:/CP6-test-artifacts/WP04-12/b4-20261230T204410Z/`。以下只列本轮实测，上一节保留原候选的历史记录。每步均经本机重任务锁。十项目 Release 构建，使用 PostgreSQL 18 隔离库，测试串行，组内数据库用例不超过 4 条。详见 steps.log、locks.txt、counts.txt、verified-tests.txt 和各组 TRX。

|分组|结果|
|---|---|
|红态|red-reasons 四项分别得到 422、404、404、404。red-renewal 两项分别因客户证据仅刷新期限误判旧计划变化、原关系证明到期返回 503 失败。|
|构建与复测|red-build、green-build 均 316 条警告、0 错误。focus-reasons 三项人员用例通过，报价到期用例误将不足一微秒的尾数截到截止前。只改测试，按 PostgreSQL 首个不早于截止的可表示时间复测。boundary-build 239 条警告、0 错误。产品输入比对见 green-inputs.txt、boundary-inputs.txt。|
|[新增隔离库用例](../../../../CP6.Tests/Erp/QuoteOrderPreviewRenewalPostgreSqlTests.cs)|focus-reasons 的 A2–A4、boundary-expiry 的 A1、boundary-renewal 的 B1–B3 共 7 项通过。包括商业来源和报价先后到期、三种人员改变及撤权同体、有效期单独刷新、终检时到期、原观察和原续证两条换证路径、另一租户报价及同租户其他客户的证明、无效编号、命令异体和旧计划失效。|
|上轮预览|extra-preview-first 4 项、extra-preview-last 3 项、extra-preview-unit 26 项通过。覆盖乙三预览全部 7 条数据库用例、分配和证明 5 项、权限清单 21 项。decision-preview 另跑原接受预览 4 项通过，覆盖受理前证据到期、换版、客户冻结和普通成员。|
|受影响的旧入口|acceptance 4 项、original 4 项通过。覆盖原受理接受、再谈、直接录入、错误客户、映射保存点、旧封版的审批人停用和失权、业务员行版本竞态。|
|历史和读权|access-history 4 项通过。覆盖同根锁及保存点、旧封套、不可读子键和受理授权期限。|

最终按用例去重 56 项通过，零跳过。包含上轮 41 项、本轮新增 7 项和补选 8 项。上轮其余 15 项按影响未跑，逐项见证据根的 b3-not-run.txt。红态 6 项及测试时钟问题 1 项单列，不计通过。

未改变生产证明提供方。模拟时钟、客户证据、销售证明和本机受理夹具只用于隔离测试。未连接真实 CRM、销售系统或真实库，未跑完整登录链、页面、全量回归和远端 Actions。控制器明确列出的 75 个错误码与状态表逐项静态核对，见 reasons.txt，未逐码注入。

## 丙一　WP04-12c1 销售资格、无单证明与 I10

本段以 `b1956ab7407632f9bade7428c3c2f4a9304d479c` 为基线。Q23、Q35 与原号读取沿用已登记的请求和路由。销售草稿 Owner 在请求作用域内同时提供资格和无单证明。I10 只在共同事务内暂写，没有 HTTP 路由、独立提交或 Q24 写入口。其他专业提供方缺失仍按各自协议拒绝。隔离测试中，受理、商业来源和客户证据使用原有夹具，销售资格使用实际订单 Owner。乙三模拟销售证明只作兼容和故障注入。

### 入口、锁和原件

1. Q23 按乙三的顺序核身份、审批主体、原号、报价版、意图、组织和权限。指定旧计划先查原人已经提交的受保护分配条目，核租户、环境、报价、版本、意图、计划及投影摘要，尚不持报价根。伙伴、受理及适用 BP 映射、反向认领、伙伴根、工程、EST、审批、客户证据先于报价根。再读控制、接受、事实、更正链、意图、采用与分配全账。最后取得销售来源槽，核订单普通详情读权、创建权、健康部门和字段。签发依据包含准确主体、计划与向量、权限及组织版本、资格和最早实际截止。按摘要派生证明号，复取不续期。审批人本人缺部门且使用范围 2 或 3 的映射异常才按失去审批资格处理。
2. Q35 先核身份和原命令，再查适用来源、报价根、控制和意图强标签，持全账后按同一销售槽核查历史根、独立来源、原命令、用途和分配。槽由租户、QTN 和小写 D 形意图组成。已废弃也算建过单。无单证明绑定准确意图修订和摘要。只追加 CANCELLED、回执和审计，最终复读取消原件、投影及槽，无释放操作。
3. I10 复用 Q23 的共同门，强制指定本人的已提交计划。先取得销售命令和来源，再在已持门内独立核对完整计划、封版、当前有效接受、证据、采用、主体与销售权限。随后取 ORD 单号，写 DRAFT 锚点，沿用 OrderSourceFacts.LockNative 取得新根，再写修订、来源、行映射和销售命令。同连接、实际事务及本次门必须同时匹配。外层最终回调复读销售原件和命令、首版、行、独立 Main.Sales 用途、采用清单与真实分配。缺项回滚。最后一次授权等待结束后，PartnerValidation 以同一数据库时点检查各项截止。
4. 来源原件绑定完整报价封版、接受决定、当前 PROVEN 事实、逐项更正、有效客户证据、交接、伙伴、所选映射、币税、工程、计划及行。行按租户、意图和原行键确定，保留原单位、数量、单价、区间净税、含税及有符号尾差。整个来源计算 SourceDigest，回执另存 FactSnapshotDigest。原件受保护，业务历史只读已提交值，提交回调单独核对本次暂写。普通创建仍只接受旧三类。报价草稿允许补充非冻结字段，禁止导入改行、重复引用、直接废弃或改写客户、币种和行。报价单位没有销售 UomProfile 的等价证明，不能据此建立交期。缺交期及其他商业项仍阻确认。
5. 前滚 `20270123100000_QuoteSalesOrderSourceV1` 只扩展来源约束，新增 quote_sources、quote_lines、不可变保护、旧写者检查及延迟完整性检查。旧来源、根和历史不改写。仅从直接持有根原输入、原命令和意图键、修订快照、共同原件读权且有模式 USAGE 的角色派生读权，写权再取三表直接 INSERT 的交集。触发器由数据库调用，不向 PUBLIC 或纯成员发放直接权限。已查 pg_trigger、pg_proc、FULL JOIN、CATALOG_UNPROVEN 和 prosrc，身份目录随打包迁移复核。

### 逐入口权限增量

|入口与身份|原权限及本段增量|
|---|---|
|Q23、Q25、Q35 和销售草稿，认证前|PrivacyRestoreAdmissionMiddlewareV1 需要 pg_catalog USAGE、pg_database 的 oid 和 datname SELECT，以及 current_database、shobj_description EXECUTE。恢复标记另走 restore_admission、inet_server_addr、inet_server_port 及独立控制库身份、environment、restore_epoch 和 restore_outcomes，普通业务角色不授恢复权限。|
|经办人登录、身份和范围|沿用乙三清单。public 的 Sys_Users、Sys_Tenants、Sys_TenantSsoConfigs、Sys_RefreshTokens、有会话族时的 Sys_BrowserSessions，cp6_authentication_v1 的 access_sessions、session_evidence 和 interactions 均 SELECT。身份根两层 acquire 执行权、cp6_platform_admin_guard_v1 USAGE 和 root SELECT、UPDATE(revision)。角色、菜单动作、字段、部门和自定义范围均读取。environment 只读，fences 的 FOR UPDATE 需 SELECT、UPDATE。沿用 Sys_OperLogs 尝试写入。非 Space，无 Space_AuditEvent 写入。|
|Q23 新预览、审批主体|沿用乙三第 264–272 行逐表权限及间接调用。审批人单独按本人 query、confirm、字段和数据范围查询。经办人受理续证另需 customer.decide。销售侧 erp-order.query、add，UnitPrice 和 Amount 读写，读 identity_admission_revisions、department_mappings、健康部门树、T_Order、roots、quote_sources、operations、allocations、use_receipts。读取 pg_locks、pg_stat_xact_all_tables，执行 pg_current_snapshot、pg_backend_pid、hashtextextended、pg_advisory_xact_lock、current_setting 和 set_config。所选映射读取 mapping_revisions、mapping_account_observations 或 mapping_renewals。无销售表、分配或新用途写入。|
|Q25 与同号查回|原人按报价、命令、意图、受理、证据和销售组织的当前披露范围查原件，保留字段读门。无新增写权，无 Sales 再签发。|
|Q35 取消|乙二的准备权、读权、命令与意图投影权限，加同槽的 roots、quote_sources、operations、allocations、use_receipts 只读。取消不委托创建，不要求订单 add。|
|I10 内部参加|无独立宿主身份，沿用上述共同门。T_DocSequence INSERT、UPDATE、SELECT，T_Order INSERT、SELECT、UPDATE 和 T_OrderDetail SELECT、UPDATE 支持原生锁。草稿模式 USAGE，roots、revisions、quote_sources、quote_lines 与 operations SELECT、INSERT。延迟保护还需读取 T_Order、operations、allocations、order_intent_revisions、use_receipts，解析首版 JSON。触发器依赖 cp6_main_owner_v1.immutable、内建 convert_from、jsonb_array_length、format 与锁函数。丙二负责新增用途、分配、清单、外层回执、审计消息权限及整体提交。|
|销售草稿读写|原订单和全部明细共同读门，字段读权、组织范围及编辑动作沿用 WP04-14。来源按已提交加密原件核对根、命令和稳定行。未改 GET 路由或权限豁免，未增加用户可直接调用的来源原件入口。|

### 状态、原号和办理人

以下原号规则适用于 Q23 和 Q35。Q25 和同号重放以原人当前读权披露。只有实际确认未生效，且业务正文或目标改变时才新编号。无结果、断线和 404 都不证明未登记。

|服务端结果或状态|首次发送|已有未明结果的重试|办理人和出路|
|---|---|---|---|
|已登记且同体|保留回执|取同一回执|经办人看原计划或已取消意图。PREPARED 可再预览，不占量，建单仍等丙二。|
|登记前明确拒绝且有回滚证明|修正后再办|保留原号，先查前次|业务经办人核正文或标签。原号已登记则按其实际决定处理。|
|已登记异体 409|不覆盖原号|保留原号查原文|原人核对后，独立新业务用新号。暂时冲突不作终态。|
|40001、明确回滚或暂时失败|整笔重试，原号原文|原号查回后同体重试|系统在重试上限内处理，持续失败由平台负责人排查，不能凭失败返量。|
|断线、提交不明、未观察到|保留原号和正文|继续查原号|平台负责人核对事务，销售负责人对照销售命令和采用。未核实前不换号、不取消。|
|404、撤权、他人计划或缺子键|不透露存在性|不清原号|权限管理员恢复可见性，原人再查。撤写留读仍可读历史。|
|销售明确拒绝 409、资格改变或过期 412、缺证 503|拒绝未写计划|核原号，不按失败覆盖原结果|销售负责人分别核建单条件、更新依据重预览、恢复提供方后原号查回。|
|客户退休、未登记、缺角色、版本旧|不签发|先查原号|BP_RETIRED、BP_NOT_REGISTERED、BP_ROLE_MISSING、BP_VERSION_STALE 均由客户档案负责人核登记及角色版本。|
|关系过期、续证失效或选证变化|选准确新证重预览|保留旧计划查原件|客户档案负责人续证，有 customer.decide 的经办人明确选证。Q28 UNKNOWN 不替代 Q23 选证判定。|
|审批人失权或 QUOTE_POLICY_CHANGED|不签发|先查原号|审批负责人恢复适用权限和部门或重新送审。报价过期、商业来源变化由报价负责人复核后重新报价，证据更正由客户证据负责人核对。|
|已建、已废弃、在途、未知、原件失配|不另建、不取消|按原命令查回|销售负责人核实销售根、独立用途、回执和分配。只有 PREPARED 且确证无单才能 Q35，原有占用留给 I11。|
|I10 缺共同门、跨连接或核写失败|外层整笔失败|外层按原号恢复|销售负责人和报价负责人核原件，缺独立用途、采用和分配不允许单独落单。缺商业字段由销售经办人补录，单位和交期仍需对应专业依据。|

### 原验收与责任边

|验收或任务定义中的边|本段和剩余出口|
|---|---|
|合法多单且无超占|Q23 零新增用途、订单和占量，按准确意图去重。丙二须以 Q24 双连接验证多单抢段、正向提交及故障恢复。|
|确认不二扣|本段只写 DRAFT，不确认。丁段及 WP04-16 验证确认只转换已有占用，补足后续商业字段与交期。|
|取消未知不释放|Q35 只取消未采用意图，真实订单直接废弃被拦。丁段 I11 验从未确认、未知保占与整单释放。|
|不按机会去重、不部分释放|唯一键为租户、QTN、意图，保留旧三类来源。无按机会去重和局部释放。丙二验同机会多单，丁段验整单语义及页面。|
|WP02-10、WP02-13 和 WP02-13b → WP04-12|共同授权、事务和原件继续使用。丙二补真实采用的持久审计与交付。|
|WP04-11、WP04-14 → WP04-12|消费当前接受事实、更正链与销售草稿稳定行。丙二继续接整笔用途和采用。|
|WP04-12 → WP04-16|销售确认、审批与信用，以及占用转换。|
|WP04-12 → WP14-02、WP14-03|分别联验 CRM 转化交接和多单需求计划。|
|WP04-12 → WP14-06、WP14-08、WP14-09|分别联验财务原义务、撤权及未知恢复、旧写者与前滚回退。均未解锁。|

### 验收与本地证据

原件在 `D:/CP6-test-artifacts/WP04-12/c1-20261231T014113Z/`。steps.log 记每组过滤、取锁时点和退出码，单组 logs 与 results 保留测试日志及 TRX，counts.txt、verified-tests.txt、unique-tests.txt 记录统计和去重来源。十项目 Release /m:2，编译后同一步关闭编译服务。隔离 PostgreSQL 18，端口 55850–55854，pg_ctl 等待启动完成。各组独立 heavy-guard，复用 Release，--no-build、--jobs 1。没有测试自身写错导致的重编。运行时长和等锁分开记在回执。

T 指 [销售参加测试](../../../../CP6.Tests/Erp/QuoteSalesParticipantPostgreSqlTests.cs)，下列新增编号统一前缀 WP0412C1_。预览、意图、续证和草稿原有用例按 test-list.txt 的方法名选择。

|验收|结果与输入|
|---|---|
|红态|red-build 编译通过，red-sales 的 A1 缺生产接口、B1 缺来源表、C1 缺参加方法，D4 六个提示均未命中，共 9 个预期失败，详见 logs/p001.test.log 第 3–95 行。红态不计入通过数。|
|构建与范围|red-build、candidate-build、final-build、plan-build 各 319 个警告、0 错误。最后两次分别纳入身份目录、独立读门和更正后保存点探针，以及旧计划无差别查询与 SQL 计数。完整输入差异见 candidate-inputs.txt、final-inputs.txt、reviewed-inputs.txt，最后构建产物摘要见 plan-assemblies.txt。|
|A 组|a 4 项。T:A1 用宿主同一注册方法解析实际 Sales Owner，二次复取资格一致，仍零占量、零订单和原有两项伙伴用途。A2 错主体缺证、孤立 CLOSED 命令同时拦 Q23 和 Q35。A3 第二连接不能抢已持来源槽，提交后可取。A4 撤写留读、撤字段读后与缺号同体。明确拒绝与缺证、过期分流另由原 WP0412B3_D6 注入，未伪造生产已采用订单。|
|B 组|b 3 项。T:B1 原根、修订、命令和订单逐份比对，拦旧根伪装。B2 直接 ACL、低权查看者、普通成员实际写预览与撤组失权。B3 跨租户和 UUID 文本异形。catalog-generate 从隔离库生成，catalog 正式执行 Reviewed_catalog_matches_packaged_migrations 与 Identity_dependencies_match_the_reviewed_definitions 两项通过。未改依赖投影。|
|C 组|c 4 项。T:C1 暂写真实订单、稳定行、金额与来源摘要，另一连接不可见，缺用途时整笔回滚。C2 无门、跨连接、错事务和失效门。C3 正反锁序和保存点重取计数。C4 伪造 QTN、旧修订、直接废弃、改来源和单独强制完整性检查均拒绝。|
|D 组|d 3 项。T:D1 两种部门范围下审批人缺部门，D2 已有他人计划叠加过期和缺号同体，D3 新续证不改原接受，复取计划仍有效。unit 另有 6 个 D4 提示、24 个分配计算或跨 Owner 原件单测和 21 个 ERP 权限断言。|
|附加探针及复验|selfcheck 的 T:H1 普通成员先切角色，实际更正后暂写，核主体验证、完整前驱、有效证据和冻结行。保存点未释放、释放后、回滚后都不能当作已提交，丢失实际写入时终检失败。复核发现旧计划号在开封本人原件前还有投影存在性短路，已移除。plan-recheck 重验 A1、C1、D2、D3，gate-recheck 重验 A4、C2、C4、H1。D2 同比原件查询次数和正文。其余既有通过项的输入路径、迁移和授权未变，按影响复用，不重复计数。|
|原意图和预览|intent 4 项，含双连接争用、强标签、提交回包丢失和撤权；preview-1、preview-2 共 7 项，含实际 HTTP、审批及证据变动、无提供方、拒绝、复核到期和整笔重试。旧注入只验证协议分流。|
|原接受、续证和审批|renew-1、renew-2 共 7 项。报价与来源截止、审批和业务员失权、旧接受回执、续证替换及跨客户或跨租户选证。|
|旧销售草稿|draft-1 至 draft-4 共 13 项，含真实写入、原号、稳定行、导入、保存点、并发和重试，实际宿主权限与旧迁移直授。|

按完整用例名去重后 99 项通过，零失败、零跳过。共 107 次绿态执行，含受后续代码变化影响的 8 项复测，目录生成另列。实际销售资格、无单和临时建单分别由 T:A1、A3 和 C1 验证。明确拒绝 409 用已知拒绝的夹具验证协议，未在生产环境造单。丙一未改第三方证据责任，不宣称缺少专业提供方的宿主可以无条件办理。未运行全量、真实 CRM、真实库迁移、部署、远端 Actions 或前端测试。

复核时本机跟踪目标已到 `5e3ac29a7647786aebf8801468e6ac04863b219b`，相对派工基线的 24 个变化路径与本段无同文件，未合并、变基或重新取远端。测试针对本分支，合并结果仍须由主控核对。耗时超过 4400 秒目标的部分主要用于统一旧计划查询路径及其复测、完整旧草稿和续证回归，仍受 5200 秒上限约束。丙二、丁一、丁二暂沿用派工估算 4600、3900、2700 有效秒，合计 11200 秒。与整卡剩余额度的差额由主控核算，未在本席位扩时。

## 丙二 WP04-12c2 本人计划建单与原号查回

本段从丙一接合头 `e5d64b9d99dfd712b7e892ca8ff445e805ad825c` 开始。先修提交 `e26ed055ead4bf7fbe93f59ee0f501b170b0867b` 把最早截止从跨请求资格摘要中分离。主体、计划、授权版本和资格结论须一致。每次仍签发本次最早截止，I10 和提交终检都不允许抵达右端点。独立销售用途的币种按原接受用途验证，报价币种按封版和订单来源验证。未改既有迁移或身份目录。

### 合同与实际写入顺序

- Q24 在 QuoteAcceptanceController 接 POST `/api/main/v1/quotations/{id}/versions/{versionNo}/order-source-requests`。规范导出只有类型引用，按照派工裁定沿用意图封套，封闭输入为 `orderIntentId` 与 `planId`。组织、所选关系证明、行、数量和价税均从本人的受保护计划、意图和封版取得。客户端不能覆盖。幂等号按 UUID 值识别，两枚单一强标签分别核当前控制及实际意图修订。成功在原命令响应的 `order` 中给出本单、行、来源、事实及前驱、分配、用途和回执。完整销售原件保留接受决定和逐份更正，响应不展开其他订单的影响清单。按现有记录编码，FactSnapshotDigest 的域为 `QTN-ACCEPTANCE-FACT-SNAPSHOT-1`。原准备、取消、预览的新增可选字段为空时不序列化。
- 新请求先核身份、报价可见性、审批人，再锁共同原号并复读，核同域与旧域冲突。按 Q23 现有共同门保护封版业务、伙伴原号、受理、映射及反向认领、伙伴和依赖、工程、估算、报价根、控制、决定、完整事实链、意图和分配。原接受依赖按原观察或原续证还原，新用途只取明确选用的同关系证明。持门内复算完整水位、全分配集合和逐行最左空档。Q23 的预览动作只用于取得预览，Q24 另核准备和销售建单资格。版本、授权、审批、证据、组织、集合或区间变化不自动换证、换价或换段。
- 同连接先重放受保护账本及七表投影，再由 I10 核准入、销售原号、唯一槽、单号、订单根及稳定行，登记真实 DRAFT、来源和销售命令。沿报价事务的伙伴门追加独立 Main.Sales / SALES_NEW_SOURCE。受限采用路径要求同一 I10 原件，旧 AppendAllocation 仍拒绝直接采用销售计划。追加 COMMITTED、原区间和集合修订，清单在原前缀上逐次追加 OrderId、ReceiptId、AllocationId、SourceDigest，最后写报价命令、回执与审计。回调复核原件、七表双向差集、采用和用途。最后一次授权等待后用同一数据库时点复核期限。40001 从外层重试。已进入提交而未获确定结果时不补写失败。
- Q25 沿用 GET `/api/main/v1/quotations/commands/{commandKey}`。原人读门通过后查受保护的历史，核签发文档、原接受及当时客户证据、伙伴和适用估算、受理、销售组织与整单读权，核原始销售命令、首版、稳定行、用途、分配和清单。历史无需重新签发销售资格。同意图另号只允许完全同义的请求指回原命令，不能生成另一份成功命令。原键异义须有披露权。旧订单保留原事实，即使已发生更正。建稿不改变报价控制或客户决定，不发 OPP-QUOTE/1 或 Won，不触发确认、释放、需求、库存。更正和停止的逐单持久影响仍由原合同使用已追加的采用清单。

### 逐入口权限和间接调用

|入口与身份|权限与依赖|
|---|---|
|Q24、Q25 的宿主、经办人|认证前 PrivacyRestoreAdmissionMiddlewareV1 需 pg_catalog USAGE、pg_database 的 oid 和 datname SELECT、current_database 与 shobj_description EXECUTE。带恢复标记时另走丙一列明的控制库身份及 restore_admission、environment、restore_epoch、restore_outcomes、inet_server_addr、inet_server_port，普通角色不授恢复权限。登录与会话读取 Sys_Users、Sys_Tenants、Sys_TenantSsoConfigs、Sys_RefreshTokens，带会话族读取 Sys_BrowserSessions，读取 cp6_authentication_v1 的 access_sessions、session_evidence、interactions。两层 acquire EXECUTE，cp6_platform_admin_guard_v1 USAGE 和 root SELECT、UPDATE(revision)，角色、菜单、字段、组织、范围及 environment SELECT，fences SELECT、UPDATE 取锁。沿用 Sys_OperLogs。非 Space 入口，不需 Space_AuditEvent。业务表约束沿用 cp6_cp936_length_v1。|
|Q25 和 Q24 历史命中|沿用乙三与丙一权限表的命令、报价 query、price.read、source.read、order-source.read、document.read、customer.evidence.read、适用 costbasis.read 及 EST 范围、伙伴档案、受理与映射披露。销售 erp-order.query、UnitPrice、Amount 读权。读取 cp6_order_owner_v1.department_mappings、部门范围、T_Order、T_OrderDetail、cp6_sales_order_draft_v1 的 roots、revisions、quote_sources、quote_lines、main_bp.use_receipts、cp6_main_owner_v1.operations、cp6_quote_v1 历史及七表。无销售再建授权。|
|Q24 新写与审批主体|经办人另需 order-source.prepare 和销售 add、同组织及单价金额读写，续证需 customer.decide。审批人以本人独立身份核准，受理、工程、估算、银行、汇率、角色及审批 ready() 的间接表、BP 法人门及行锁和运营图表锁逐项沿用乙三第 264–272 行和丙一第 340–346 行，FOR SHARE、FOR UPDATE 及表锁所需 UPDATE 均保留。|
|I10 和报价事务内部|丙一 I10 的 T_DocSequence、T_Order、T_OrderDetail、草稿四表与命令权限，另需 main_bp.use_receipts 的 INSERT、序列 USAGE，以及 cp6_quote_v1.order_intent_revisions、allocation_sets、allocations、allocation_ranges 和 cp6_main_owner_v1.operations 的 INSERT。读取 pg_locks、pg_stat_xact_all_tables、pg_current_snapshot、当前事务、数据库时间，调用报价锁、BP 保护、JSON 投影和既有不可变、外键、延迟完整性触发器。quote_complete 读取销售根、首版、稳定行、原始订单、销售命令、报价分配、意图修订和伙伴用途。无新增授权、迁移或发布身份。|

### 原号、终态与下一步

|答复|首次发送|前次结果未明后的重试|经办人与后续路径|
|---|---|---|---|
|成功或同号同义|保留原回执，转销售补录|按原号核实，仍取第一份|原经办人从 Q25 找回。销售补充未冻结字段，单位和交期按丁一处理。|
|登记前格式错误、缺标签或明确拒绝|核对意图、计划号和两枚标签后改正|保留前次编号和正文，先查 Q25|经办人核实未生效后再改稿。旧预览不得替代建单。|
|已登记异体 409|不覆盖原命令|留原号查真实结果|原经办人核对原文。同一意图另号同义只指回原命令，改源拒绝。真正增加订单才新办业务引用、意图及预览。|
|暂时故障或已证回滚|已证回滚可同键同体再试|不以本次回滚推断前次结果|40001 自动重取门。故障持续由平台负责人核实事务，缺销售或报价证据由双方对账。暂时冲突不写永久拒绝。|
|断线、提交不明、在途或未观察到|保留原号、正文及双标签，只查原号|同前，不换号自动重发|Q25 的未命中不证明无效果。平台核提交，销售核原单、用途和命令，报价核占量、清单和回执。缺侧仍保占，提交未知不补写失败。|
|404、身份或读权变化|不推断不存在|保留原编号|权限负责人核当前范围、组织、来源和字段后由原人查回。撤写留读仍可恢复，其他人不能接用。|
|依据、证据、人员、组织、政策、可用区间改变或过期|停止提交，按错误码补正|先按原号查回，未明时不替换|客户证据负责人处理更正，伙伴负责人续证，审批与业务负责人复核人员、政策及报价。经办人重做 Q23，明确确认当前整份计划。单纯期限顺延仍可复核原计划。|
|Q35 先完成或订单已采用|取消态不再建单，已采用取原结果|保留原编号核实|销售与报价按原意图核对，不能复活已取消的意图。要新增业务另办。计量不足不部分写入。|

页面保存、清除编号、刷新及换人交接由丁二负责。服务端只以已提交原件答复历史查询。现有 Q25 空号与不可读均为同体 404，不额外提供“确定未生效”的推断。

### 原验收与依赖出口

|原验收或依赖边|本段职责及余项|
|---|---|
|多单不超占、不按机会去重|同一版本按原行标识及全量分配向量重算，销售唯一槽按租户、QTN 和意图。CRM 跨仓真实机会采用留 WP14-02、WP14-03。|
|确认不二扣|本段只建 DRAFT。报价单位到销售单位的准确对应、交期补录和复用既有占用归丁一，确认时的数据库限制及正式商业确认归 WP04-16。|
|未知不释放、不以部分释放冒充整单取消|本段没有释放写入。丁一随 I11 证明从未确认、无未知及下游效果后才可整份取消。丁二接页面和原号恢复。|
|WP02-10 → WP04-12|使用现有主体、授权、共享事务、原结果和最终核验。|
|WP02-13 及 13b → WP04-12|使用现有命令审计和持久记录。无新增外发商业事件。|
|WP04-11 → WP04-12|消费签发、接受、客户证据、更正链和订单影响清单。|
|WP04-14 → WP04-12|消费销售资格、真实草稿、稳定行和原始命令。不解除原编辑限制。|
|WP04-12 → WP04-16|销售确认、信用、审批及确认所需数据库限制归该卡。|
|WP04-12 → WP14-02|真实 CRM 交接、来源和结果联验。|
|WP04-12 → WP14-03|多单、需求释放和计划转单联验。|
|WP04-12 → WP14-06|原义务、退货纠正、关账的来源和金额联验。|
|WP04-12 → WP14-08|跨域撤权、迟到、未知及查回联验。|
|WP04-12 → WP14-09|隔离副本的旧写者、迁移和应用回退联验。|

### 分组验证与证据

证据目录为 `D:/CP6-test-artifacts/WP04-12/c2-20261231T044342Z/`。steps.log 记录排队、取得重锁及退出时间。每次编译为十项目 Release、/m:2，编译结束在同一步关闭编译服务。各测试组分别经过 heavy-guard，使用 --no-build、--jobs 1，数据库组最多四项，隔离 PostgreSQL 18 使用本席 55952–55956。逐项见各组 results、logs、counts.txt、verified-tests.txt。测试使用真实 PostgreSQL、报价和销售参加者。身份适配器、商业目录、客户证据、评估、受理上游与账户提供方使用隔离夹具。HTTP 为 Kestrel 及真实控制器，使用模拟主体，不代表真实 CRM 或生产登录链。

下表的 H 指 QuoteOrderSourceHttpPostgreSqlTests.cs，T 指 QuoteOrderSourcePostgreSqlTests.cs，M 指 QuoteSalesRefreshPostgreSqlTests.cs。新用例前缀 WP0412C2_。

|组|验收与依据|
|---|---|
|red-build、red-refresh、fix-build、fix-refresh|原候选真实销售方的客户证据和财务上下文延期两项均在 OrderPreview 的整份证明比较报 QUOTE_SALES_CREATION_CHANGED。先修后两项均通过，实际到期仍拒绝。两次构建均 319 条警告、0 错误。|
|red-orders、candidate-build|H 的 A1、B1、C1、D4 在未接 Q24 的构建上均因路由不存在返回 404。接入后十项目构建 319 条警告、0 错误。|
|orders|四项通过。H:A1 先切普通成员再发 HTTP，客户证据延期后按原计划建稿，核首单、用途、采用和同号查回。H:B1 查 pg_blocking_pids 证实同空档两连接等待，迟到一方 412。H:D4 真实 HTTP 提交回包丢失、同号重放和撤写留读，撤证据权与缺号同体。M 的财务用例改用人民币档案、美元报价，续期后原计划建单并查回。|
|source|T:A2 同一受理来源三单，原观察与明确续证均提交，净额 0.34、0.33、0.33，税 0.03、0.04、0.03，尾差 0、−0.01、−0.01，原价 0.335，受理报价消息数不变。T:B2 同意图异号同义指回，换计划拒绝。T:D1 最后命令审计失败及遗漏采用均整笔回滚。上述三项通过。T:C2 误将证据编号不符的 422 预期为 412，单列补验。|
|boundary|四项通过。T:A3 同品两行分别保持原行、另一行变化全计划失效、第二行不足不写第一行。T:B3 实测 Q35 先取锁、后到建单被拒。T:C3 伙伴用途写入时推进时钟至右端点，全部回滚。H:C1 拒绝错对象、重复、列表、弱标签、星号、不适用头以及旧接受和预览原号。|
|retry、unit|四项数据库用例通过，T:D3 在独立用途处注入 40001，证据门和用途实际重取，最终只有一单。复测丙一真实销售证明、他人计划和指定续证。权限反射、权限种子和分配计算 45 项均通过，含多空档、200/201 段、整批、真实精度、释放历史和等余额异向量。|
|probe-build|更正测试期望并补充并发、整批、旧入口与保存点用例，第一次因测试自身修改重编，242 条警告、0 错误。按 candidate-inputs.txt、probe-inputs.txt 以及二者对应的 assemblies 文件复核，只有两份测试代码和 CP6.Tests.dll 变化，已通过组在其用例、产品和输入未变时复用，不重复执行。|
|additional|四项通过。T:C2 对旧证据编号期望 422 ACCEPTANCE_EVIDENCE_REQUIRED，对正确引用下换代表期望 412 CUSTOMER_EVIDENCE_CHANGED。更正后首单仍返 Fact1，新单按 Fact3 和有效新证提交。T:B4 同意图两连接争用同一来源槽，只登记首个命令。T:D2 在真实保存点未释放和释放后均拒绝提前查回，回滚到保存点丢失报价命令后终检拒绝提交，外层回滚无单无占用。H:C4 用同一请求验证建单前后旧预览的 400、no-store 和字段错误对象全部字节一致。|
|batch|四项通过。T:A4 半次整批费被拒，整批一次建单，免税为零。乙二 D1、D3 核原意图 HTTP、迟交与同键串行，乙三返工 B3 核原接受续证换证。|
|preview-first、preview-last|QuoteOrderPreviewPostgreSqlTests 七项全过。覆盖双连接同空档、失效旧计划、审计、来源失效、字节同体、资格拒绝和断线恢复。|
|ledger、sales-guards|QuoteAllocationStorePostgreSqlTests 四项通过，丙一 C1、C2、C3、H1 四项通过。含普通成员与撤权、同根两序和保存点、分配投影缺失、跨连接或过时销售门、临时销售原件、同事务缺侧不能提交。|
|draft、quote-recovery|旧销售草稿四项、QuoteIssuePostgreSqlTests.Recovery 三项及乙二 D4 全过。含无下游效果、后补来源、稳定交期、竞争与断线、撤权、版本文档和旧封套原字节。|
|draft-read、draft-write|旧草稿另外八项通过。包含实际宿主的不可见与不存在同体、跨单标签、保存点锁登记、导入原子性、导入文件边界、40001 和已引用交期保护。合计复测旧草稿十二项。|
|renewals、preview-rights|八项通过。续证及人员用例 B1–B2、A1–A4，乙二 A1、D2。加上 batch 的 B3 已覆盖原续证与到期回归七项，含续证替换、原证过期和审批人失权。|
|impact|两项通过。WP0411C2_Impact_rollback_delivery_gap_and_ordinary_group 重放后版先到、等待前驱、补链恢复。WP0411B_Second_impact_missing_rolls_back_stop_then_preserves_each_simulated_order 证实第二笔影响缺侧整笔退回，补齐后保留原单。两项是旧影响用例，采用模拟订单。丙二真实订单的更正路径单列在 T:C2。|

21 组测试记录共 111 次通过，按完整用例名去重 110 项，零跳过。M 的同名财务上下文用例前后两种输入只计一项。unit 有一项名称经本机工具屏蔽，按独立过滤组的 45 项全部通过计数。red-refresh、red-orders 六项预期失败和 source 的一次断言错误均有后续通过原件。未把失败记录计入通过项。十六项新增 A–D 用例全部通过。四组各选一项先在旧路由状态实跑，其余细项无逐条红态，不把旧程序未实现路由当作业务失败定位。

### 范围、差异与余项重估

- 交易规模按 Q33 最多 200 行，每行最多 200 段。计划和回执按原行保留，完整历史校验随该报价的分配记录增长。单元用例验证 200 与 201 段边界，未构造满 200 行各 200 段的数据库压测。旧入口 C4 只对比同一候选建单前后的字段错误字节，排除请求跟踪号。old-route-diff.txt 核对开工时跟踪主线，旧 Q23 输入声明和原控制器方法未改。未另建主线程序做跨程序整包比较。
- PostgreSQL 隔离整笔路径、普通成员和模拟来源有证据，未运行全量、真实依赖与生产最小权限组、远端 Actions、迁移发布、真实库、前端、跨仓或部署。旧草稿的两条迁移专测未重跑，丙一迁移不改。未验证所有撤权排列或耗时不可区分性。未解锁确认、交期或整单取消。
- 本机跟踪基线从 `5e3ac29a7647786aebf8801468e6ac04863b219b` 推进至 `6adace83134085ab85fce7b4aa613a94c2864ca4`。两目标间 76 个路径与丙一和丙二均无同文件。未主动拉取、合并或变基，实测限本席候选。以 target-comparison.txt 和提交后的工作流静态检查为据，主控采用前复核最新目标。
- 本段仅交本地候选，未关闭 WP04-12。丁一暂估 3900 有效秒，含单位对应、交期补录、既有占用复用、整单释放与未知保占。丁二暂估 2700 有效秒，含页面、原号和跨页签恢复。确认时数据库限制归 WP04-16，跨仓与迁移联验仍按上表分工。以上为下段估算，不代表新增授权或预算。

## 丁一 WP04-12d1　报价订单的整单废弃、交期和原分配复用

开工头为 `44225e5cbbeaa3c373302f6a21f7de35f63cb8f6`。本段沿用 Q33 → Q23 → Q24/I10 真实草稿。丁一完成并经总控采用前，建单入口不对用户开放。本段不新增页面或公开释放接口。原规范 QTN-I11-R2 的 SHA-256 与商业绑定相符，核过第 461–463、702–710 行和 E124–126。旧 H 对应 Q24 同事务 COMMITTED，旧 C 对应销售确认对同一分配的引用。I11 只处理从未确认的原草稿。

### 建错的草稿怎么办

有整单查看和作废权限的销售经办人可以取消建错的报价草稿。在销售草稿里核对订单号，填好原因，点“作废整单并归还占量”。如果被拒，请销售负责人查原命令，再请需求、库存和信用负责人核对后续记录。

销售经办人先读整单及最新强标签，用原有整单废弃动作提交原因和唯一命令键。仅永久废弃整单时才同时归还全部原区间。禁止丢弃一个编辑版来返量。成功后旧单不再进入编辑，原意图仍为 COMMITTED，原来源、行、销售用途、分配和采用清单保留。重新办理须用新的客户引用、意图和预览。Q35 只取消未采用的 PREPARED 意图。

|情形|负责人和下一步|
|---|---|
|已占且来源有效|销售确认方核同一份原账。另一个经办人已有本人预览且能读原单时只获知已建单，不能取走他人的原键。|
|草稿无误，需交期|销售经办人按稳定行补收货资料、交期量和日期。报价 Main.UOM 由受保护的封版复验。销售 UomProfile 按主体、合同、编号、版本及摘要读取。只接受同代码、同量纲、有效的一比一基准单位，逐量精确核对双方精度与销售包装条件。不能对应时由单位档案负责人补证，再读当前版。不改原报价行或四舍五入换算。|
|建错且明确无后续效果|有整单读取及删除权的销售人员按最新版本一次作废整单，报价方按新预览重用空档。旧报价或伙伴失去新交易资格不阻断历史纠错。|
|已有商业确认、存在需求或出库、在途引用、部分取消|保留原分配，交销售变更或履约负责人。需求和库存负责人按准确订单处理引用，不能因当前显示草稿推断历史未确认。|
|UNKNOWN、CANCEL_UNKNOWN、CANCEL_PENDING、提交回包丢失|销售原经办人按原键查询。若已提交，展示同一取消结果。未查到不能当无效果，继续保占。由决定、需求、库存负责人核对原件，证据仍不全交两边负责人对账。|
|错标签、部门改挂、撤权|可披露时刷新当前标签。销售组织按现行部门和当前授权判断，原建单部门仍留在原证明。缺号、缺子键、无权均隐藏。权限恢复后按原键查，不由其他人换号重发。|

### 原号保留和读写边界

|答复|首次提交|已有未明尝试后的重试|
|---|---|---|
|成功、同键命中|按回执核实目标、版本和操作，结束本次办理|沿用原结果，不追加第二份占量或释放|
|请求缺项、标签错误、登记前拒绝|修正内容、重新读取目标，同体重试可用原号，改稿换号|先保留原号并查回原结果，不能用本次拒绝认定早前无效果|
|异体冲突、登记后碰撞|查原号，核实已登记内容，处置后新请求换号|保持原定位并核实冲突，不把暂时拒绝写成终态|
|已证实回滚|同键同体重试，改稿另取号|只在原结果也已核清时换号|
|暂时失败、断线、超时|保留原号和原文，查询原命令|继续查原号，拒绝补偿占量|
|404、权限或范围变化|重新核实身份及范围，不以缺号证实无效果|保留原号，恢复读权后查回|
|来源、事实、期限变化|失效的新交易计划按现状重新预览，历史取消核旧件|先查原号，已提交按历史读取，未明不换号|

销售取消沿用 `POST /api/main/v1/sales-orders/{orderId}/draft-cancellations`，查询沿用 `POST …/command-results/query`。Q25 原人查回比较初始分配摘要，按释放证明和当前修订反推并核对，不接受任意旧摘要。Q23、Q24、Q25、Q33、Q34、Q35 使用同一个账本重放门。按事件发生顺序逐版核对当时的区间和金额，释放只追加一次集合修订。更正与停止通知继续按完整采用清单发送，不丢失旧单。导入仍不能替换受保护行。非报价草稿使用既有请求、原命令、编辑及丢弃规则。

确认消费由 Sales 的内部 `EnlistQuoteConsumption` 参加外层销售写事务。它要求相同上下文、事务、当前整单权限、强标签、原始订单回执、原始销售用途和有效事实，绑定准确订单版、来源与现有 COMMITTED 分配，在提交前复验。绑定本身不改变订单生命周期、数量、金额、信用或需求。WP04-16 负责真实商业批准、信用、技术和放开有效版限制。本段不能用绑定替代商业确认，也不提供绕过这些门的 HTTP 入口。

### 逐入口权限、锁序及最终决定

|入口|从宿主到事务提交的权限和锁|
|---|---|
|全部 HTTP 入口|沿用本页乙三第 264–268 行及丙二第 415–423 行。认证前普通库需 pg_catalog 的 USAGE、pg_database 的 SELECT、current_database() 和 shobj_description(oid,text) 的 EXECUTE。只有带标记的恢复库才读 cp6_privacy_disposition_v1.restore_admission、调用 inet_server_addr 和 inet_server_port，并在独立控制库保护认证根、cp6_scope_authorization_v1.environment 和 cp6_privacy_disposition_v1.restore_epoch、restore_outcomes。恢复角色不授普通用户。|
|会话、IAM 及审计|读 public.Sys_Users、Sys_Tenants、Sys_TenantSsoConfigs、Sys_RefreshTokens，带会话族读 Sys_BrowserSessions，读 cp6_authentication_v1.access_sessions、session_evidence、interactions。设备分支同乙三。执行 cp6_authentication_v1.acquire 及 cp6_platform_admin_guard_v1.acquire，含两模式 USAGE、root 的 SELECT、UPDATE(revision)。角色、动作、菜单、字段、部门树、身份修订、范围和部门映射均 SELECT。报价范围环境只读，fences 的 FOR UPDATE 需 SELECT、UPDATE。普通宿主尝试写 Sys_OperLogs。无 Space 路由，不写 Space_AuditEvent，未新增 cp6_cp936_length_v1 约束。|
|销售查阅、原号与补录|本人当前 erp-order.query、整单范围、单价金额读权。保存另需 edit 和字段写权，取消用 del。订单和全部明细 SELECT，FOR UPDATE、FOR SHARE 另需相应 UPDATE。读取 cp6_sales_order_draft_v1.roots、revisions、quote_sources、quote_lines，读 cp6_main_owner_v1.operations。保存原件沿 WP04-14 权限，INSERT revisions、operations，UPDATE roots 的 head_version、editing_version、discarded。核文件、工程父件、业务凭证的原件及当前读权。交期另需 uom-profile.query、档案范围和 cp6_uom_profile_v1.heads、versions、product_heads、product_versions 的 SHARE 表锁所需 UPDATE，实际取数的头及版本需 SELECT。查回不申请新交易资格。|
|报价计划、建单与历史|沿用乙三、丙二的身份、审批、受理、BP、EST、报价及销售共同门和原写权。Q24 在同事务、同根下重用已校验账本，在首笔暂写前再核原件数量、完整投影、当时来源与当前向量。历史另读销售更正证明、销售原始命令、不可变修订及分配。第二人只能以本人计划和本人当前读权限核对已建状态。原人查回仍要求 command.read。|
|销售整单取消|事务前只定位不可变报价根和槽，每次重试重新规划。事务内先取身份、命令锁，核销售当前权限并复查来源。库存出库、工单和信用账保护先于报价根，public.T_WorkOrder、T_OutboundOrder、cp6_fin_credit_v1.booking_events 需 SHARE 表锁的 UPDATE 及查询 SELECT。随后同租户报价根、封版、历史接受及事实、原意图、分配、采用清单、销售原始用途、销售来源槽、订单根和引用。订单锁沿用 OrderSourceFacts.LockNative，销售登记交期和计划接收共用原生订单锁。查询 cp6_sales_order_source_v1.legacy_originals、confirmed_scopes、operations，cp6_planning_demand_source_v1.lineages，cp6_sales_order_draft_v1.import_previews、schedule_references，含历史修订和原决定。无单、缺侧、提交未明均不推定安全。|
|取消暂写、审计和最终检查|在同一事务追加销售修订、原命令与审计、更正原件、报价原件与审计、整份释放及集合修订。cp6_sales_order_draft_v1.quote_corrections、cp6_quote_v1.allocation_releases、allocation_sets、cp6_main_owner_v1.operations 需 SELECT 和 INSERT。已装触发器由数据库执行，内层读取同一销售根、来源、相邻修订、订单、分配、释放、命令、引用、需求、工单及出库。函数包括 pg_current_xact_id、pg_current_xact_id_if_assigned、pg_current_snapshot、pg_visible_in_snapshot、sha256、encode、convert_from、jsonb_build_object 和原账的 JSON 投影及事务锁函数。原件暂写按当前事务号、整笔命令和后继核对，最后一次授权等待结束后再核写，提交时延迟约束作双向配对。历史读取使用独立语句的已提交快照和未暂写门，避免把子事务当成已提交。|
|销售确认消费|无新 HTTP 路由。外层销售写事务提供当前授权、交易上下文和最后回调。核现行销售权限、完整报价及采用原件、有效接受指针、当前事实链、争议、订单和稳定行。复用上述查询及槽、根锁，只有 operations 新增消费绑定与审计，分配账无增量。商业准入另由 WP04-16 负责。|

Core 前滚号为 20270124100000。新证明表读权及写权由销售和报价原件的直接授权交集推导，核表级和列级 ACL，不把组权复制给纯成员。原报价角色不因只读销售头或报价账而取得释放权。身份目录以隔离安装生成结果核对，身份依赖文件内容相同。原报价来源不可变，销售确认和复活已废弃稿的更新仍被拒绝。

### 原验收、复用范围和依赖出口

|验收或边|本段交付及后续责任|
|---|---|
|同一报价多单不超占，不按机会去重|D3 两行三单先释放中段，再释放两侧并合取两个空档，原价和尾差逐段核。A1 比较绑定前后整本账。|
|确认不二扣|A1、A4 真实 Sales 参加者绑定、同命令重放、外层回滚及取消竞争。未执行商业批准或让草稿变为正式订单。|
|未知保占，不部分释放|B1、B2、C1、C3、D1、D2、D3、D4 补齐整单取消、缺证拒绝、回包丢失和双侧原件查询。原销售单及原意图不删除、不复活。|
|WP02-10 → WP04-12|复用可信租户、主体、组织范围和外层事务最终权限。|
|WP02-13、13b → WP04-12|复用原命令、审计和持久消息。无额外外发成功事件。|
|WP04-11 → WP04-12|复读原接受、事实、争议、更正和逐单影响。后继封版与接受对照每一份采用和已证实的释放。|
|WP04-14 → WP04-12|复用订单根、稳定行和交期、保存、取消、查回及已登记引用保护。|
|WP04-12 → WP04-16|由该卡接真实信用、技术和审批门，以及商业确认的有效版、消费绑定和后续事实。|
|WP04-12 → WP14-02、WP14-03|分别联验真实 CRM 交接及多单商业结果、订单需求释放和计划转单。|
|WP04-12 → WP14-06、WP14-08、WP14-09|分别联验原义务及退货纠正、跨域撤权及迟到恢复、旧写者和迁移回退。|
|丁二|页面及跨页签原号恢复。丁一未改前端提交流程，只补原销售面板的错误文案。|

### 丁一隔离证据

证据位于 `D:/CP6-test-artifacts/WP04-12/d1-20261231T071113Z/`。分组名对应目录中的 results 和 logs，重锁与返回码见 steps.log。十项目 Release、/m:2，关闭编译服务。隔离 PostgreSQL 18 由原测试工具启动，本席 55952–55956。所有重步骤分别持锁，--no-build、--jobs 1。新用例位于 QuoteOrderCorrectionPostgreSqlTests.cs，前缀 WP0412D1_。

|分组|内容及证据|
|---|---|
|red-build、red-release|原控制器和真实 Q33、Q23、Q24 后，B1 报 ORDER_DRAFT_QUOTE_RELEASE_REQUIRED，D4 报 QUOTE_ORDER_SOURCE_CONFLICT。A2 先撞到已存在的单位档案，未触达目标断言。|
|catalog-build、catalog-generate、red-schedule|改为读取真实已有档案，A2 实际保存报 ORDER_DRAFT_SCHEDULE_UOM_MISMATCH。A3 原夹具重复登记工程权限，性能样本超出价格数量上限，均在后续改正。隔离迁移生成的身份依赖摘要与原文件相同，核心目录只增加本次触发器、函数变化和迁移号。|
|candidate-build、candidate2-build|第一次编译因新类型和原正式报价更正类型重名、缺上下文命名空间失败。改名并补引入后构建成功。|
|first、consume|各 4 项通过。A2、A3 走真实销售开单、备注、收货、日历、稳定行、精确交期、错证及在途引用。D4 同计划换当前意图标签返回原单。A1 实测错行、错价税、错分配、绑定重放和外层回滚。B3 更正后旧来源不得确认。A4、B1、C1 覆盖竞争、回收和下游保占。|
|probes-build、red-successor|追加探针及前滚外键断言，产品程序集与 candidate2 相同。C2 改挂、撤权、缺计划与命令同体，History 在历史销售快照曾确认但当前为草稿时拒绝。Successor 复现 QUOTE_SOURCE_IN_USE。Other 误用独立审批人，其无销售预览资格，后改为实际销售同事并明确估算范围。|
|release、migration|分别 4、3 项通过。D1 查回提交丢包，C4 整笔重试和旧预览，C3 四种保存点及回滚状态和遗漏证明。D2 对照旧原件、普通角色和撤组。B4 冻结伙伴、推进至报价期限之后，仍能凭准确旧件取消。D3 中段净额 0.33、税额 0.04、尾差 −0.01，余两段合计净额 0.67、税额 0.06，旧单逐份可查。|
|timing|单行报价连续真实建 31 张单，各次均只完整读取一次账本。历史 1、10、30 张时 Q24 整笔耗时依次 1347、1390、1314 毫秒，见 timing/results/p001.trx。只测隔离库单次样本，不推断生产分位数，未测 200 行满载。|
|final-build、cross|新增取消前定位及命令计数，补强更正原件关联，修复后继封版条件。十项目构建成功，321 条警告、0 错误。跨版、第二人、编辑后整单取消及错修订、错摘要、删减分配四项通过。原人能查回旧版订单和取消回执；第二人可见时只获知已建，未获原人的命令读取权。|
|catalog、unit、ui|核心目录和身份依赖两测通过。ErpPermissionAttributeTests、ErpPermissionSeedTests、FormalQuoteAllocationTests 共 45 项通过。SalesOrderDraftPanel.spec.ts 5 项通过。前端只改错误文案，未扩写提交流程。|
|boundaries、safe|最终候选各 4 项通过。补强取消前定位、后继原件和命令计数后重新验证 D2、D3、C3、C4、B4、C1、D1、A4。包含真实普通组取消、冻结伙伴、单一订单阻塞、未知状态、丢包、两连接竞争和最后一步回滚。|
|orders、legacy|各 4 项通过。丙二 A1、B2、C2、D3 实跑建单、同意图重放、更正与序列化重试。普通草稿实跑创建及原键查询、废弃与有效版分离、交期稳定、引用保护和导入整批原子性。|
|ledger、history|各 4 项通过。账本旧组验证缺侧拒绝及孤立释放外键拒绝、保存点、普通成员及撤组、双连接竞争。历史组验证 WP0411B 两笔旧采用仍阻止换版、WP0412B2 D2 禁止复活原引用、乙三 D3 字节同体、丙一 C3 两种顺序都复用原生根锁且回退后重新获取。|
|late|4 项通过。真实订单原号之外，复验已有通知的后版先到、缺口和补链交付，旧草稿准确修订撤权、交期引用两序和保存点，以及旧意图缺少子键和冲突时的同体读门。通知旧用例采用隔离样本，不作为真实跨仓交付证明。|
|preflight|最终取消预查和证明关联改动后复验 4 项。C2 改挂及撤权，A1 绑定回滚和重复消费后保占，A3 销售开单、修改、保存后已引用交期保护，History 曾确认后退回草稿仍拒绝。|

**验收统计和复用。** 最终构建 11 组 .NET 共 83 项通过，0 失败、0 跳过。另复用本轮 A2、B3、D4、Performance 四项。A2 的单位及交期保存、B3 的更正事实拒绝、D4 的换号同计划采用和 Performance 的单版 Q24 路径无后续实质变更。后续调整限取消预查、后继及证明核对、跨版终止和相应用例。按 candidate2、probes、final 的 inputs 和 dll 清单结合用例内容核实，实际受影响者在最终构建重验。总计覆盖 87 项 .NET，其中新用例 20 项。另有前端 5 项。按分组计数，unit 中 1 个名称经本机工具屏蔽，仅按该组的全部通过计。所有构建合计 102 次通过，早期 8 次失败均有后续通过记录，零跳过。详细见 counts.txt、verified-tests.txt、summary.txt。

**未覆盖和边界。** 真实报价、销售草稿与分配在隔离 PostgreSQL 运行。身份、商业目录、客户证据、时钟、文件存取和部分上游采用隔离夹具，未核生产依赖或最小生产角色。未运行全库回归、全部叶子字段破坏排列、主线另起程序逐字节对照、耗时不可区分性、200 行各 200 段数据库满载、真实跨仓联调、部署、真实库迁移或 Actions。页面按钮沿旧回归，未实跑跨页签、断网与正式登录的全组合。未更改旧 OrderService、旧报价工厂或单号生成。销售更正、占量及审计在本地同一事务完成，无独立补偿或新网络调用。

**剩余工作。** 本段只交本地候选给主总控。工作区基线与远端差异由 target-comparison.txt 和提交后静态工作流核对记录。原卡不在此关闭。丁二的页面、原键存档和跨标签页恢复仍按丙段估算约 2700 有效秒。真实商业确认及其数据库限制由 WP04-16 后续验收。跨仓与旧系统切换按上表分别处理，以上估算不增加授权或预算。

## 丁二 WP04-12d2　正式报价建单与销售接续

本段开工基线为 Main 的 10614f81620b4bdb058496cd5c1eeb359e7d93f7（#1620）。与丁一复核候选 fbb5144ea0499bee14e001c2e5bc0607a0b32a8b 对照，ERP 服务、控制器、前端、用例和 Core 迁移目录无差异。以下按实际调用路径区分先前证据和本段补验。

### 原验收和后续责任

|验收或依赖|本段依据与边界|
|---|---|
|一报价多单，按原行精确分配|丙二 A2 记录三单的原价 0.335，净额 0.34、0.33、0.33，税额 0.03、0.04、0.03，尾差 0、−0.01、−0.01。A3 同品两行分开，A4 整批费不可拆。前端仅展示服务端金额和区间。|
|确认不二扣|丁一 A1、A4 由销售参加者绑定既有分配，核同事务、重复调用和外层回滚。该证据只覆盖消费原占量。|
|取消未知保占|销售原命令、稳定行、全部修订、采用及释放缺任何一侧，或存在未决和下游效果时禁止返量。销售原人按原号查，报价侧查不到单没有释放效力。|
|不按机会去重，不能部分释放|业务引用在租户和报价内唯一，每次重开另取意图。交期修改、丢弃编辑、Q35 撤准备均不释放分配。释放后原采用清单继续供停止通知、历史和更正使用。|
|WP02-10、WP02-13 和 13b → WP04-12|沿用当前权限、共同事务、最后围栏、原命令、审计和持久消息，不另发成功通知。|
|WP04-11、WP04-14 → WP04-12|沿用接受事实、更正和受理续证，消费销售真实草稿、稳定行与交期、保存和整单作废。|
|WP04-12 → WP04-16|商业审批、信用和技术准入及确认数据库门由该卡处理。放开时还需同时改 SalesOrderDraftOwnerV1.Consumption.cs 的提交前复核（现要求仍是编辑稿、没有有效版）和 SalesOrderDraftOwnerV1.cs 的 RequireVisible（现要求报价单有编辑版）。须用已确认的准确有效版及绑定替代这两个前提，不能简单移除校验。|
|WP04-12 → WP14-02|真实 CRM 交接及结果联验。|
|WP04-12 → WP14-03|多单义务、需求释放和计划转单联验。|
|WP04-12 → WP14-06|原义务、退货纠正和财务关账联验。|
|WP04-12 → WP14-08|跨域撤权、迟到和结果未知恢复联验。|
|WP04-12 → WP14-09|隔离副本验证旧写者、数据迁移及应用回退。|

**部署前须核实读账身份。** 有整单释放记录后，重放账本需要读取销售更正表 cp6_sales_order_draft_v1.quote_corrections、销售来源、对应版本和原命令。仅有报价表权限的数据库角色不能完成该核验。分离角色部署应由授权负责人按原件披露范围配齐模式 USAGE 和相应 SELECT，或由同时具备两侧原件读权的服务身份执行。不得因此给报价用户授作废权，缺证明不能按空账处理。

### 使用入口、权限与数据去向

建单入口随前端构建开关 VITE_CP6_QTN_ORDERS 默认关闭。仅在用户另行决定开放后，才由前端发布负责人将其设为字符串 true，按既有流程重新构建并发布。该开关只控制页面可见性，现有 HTTP 权限和数据库确认限制保持生效。本段没有修改线上配置。打开正式报价的 REAL 封存版，在“销售订单”中填业务引用、按原行选数量、准备意图，填销售组织。受理报价需要换证时，由有客户决定权限的经办人选择或办理同关系续证。预览后须勾选本人整份确认，再创建销售草稿。其他人不能接管原号。只读用户可按意图编号刷新。报价历史版只供核查，后继工作稿不能代替封存原件建单。

新建入口仍沿用丁一第 525–533 行及丙二第 419–422 行的完整前置权限。下面逐入口补充本段的实际使用、普通数据库身份及锁。每次查回重新鉴权，未新增匿名或免权限路由。

|入口及办理人|宿主、数据读写、锁与终检|
|---|---|
|所有 HTTP 入口的公共部分|先由 PrivacyRestoreAdmissionMiddlewareV1 读 pg_catalog.pg_database（oid、datname），需模式 USAGE，执行 current_database()、shobj_description(oid,text)。带标记库另按丁一恢复准入和独立控制库分支处理，不授给普通业务角色。认证读取 Sys_Users、Sys_Tenants、Sys_TenantSsoConfigs、Sys_RefreshTokens，网页会话族读取 Sys_BrowserSessions，cp6_authentication_v1 下的 access_sessions、session_evidence、interactions。执行认证及 cp6_platform_admin_guard_v1 的 acquire，含 USAGE、root 的 SELECT 和 UPDATE(revision)。角色、动作、菜单、部门、字段、范围、environment 需 SELECT，fences 的行锁需 SELECT 和 UPDATE。普通操作日志沿用 Sys_OperLogs。非 Space 请求，无 Space_AuditEvent。既有业务约束按原路径执行 cp6_cp936_length_v1。|
|Q28 当前接受、Q29 控制及 Q34 意图，经办人或只读人员|Q28 需 query 并核当前接受、批准、客户证据、伙伴和适用受理、估算。UNKNOWN 不能授予新写资格。Q29 includeControl 走 audit.read，核封存摘要、金额、版号、标签。Q34 需 order-source.read、source.read、报价和价格及来源范围，取对应版本、原受理和完整账本，只从原计划 → 分配 → 已证整单释放推导 released，不返回他人命令号。|
|Q33 准备和 Q35 撤准备，本人|order-source.prepare 及上述读权。身份、原命令锁和复读 → 准确版本与来源 → 报价根、控制、接受、事实、意图和全账。Q33 按租户、报价和业务引用及完整原行集处理。Q35 另核目标意图强标签、PREPARED 和销售槽内无单证明。读写 cp6_quote_v1 意图与修订、集合及 cp6_main_owner_v1.operations。共同门内写审计并复验。Q35 从不修改销售占量。|
|Q23、Q24、I10，报价经办人、批准人、销售参加者|Q23 另需 order-source.preview，Q23 和 Q24 均核 prepare、销售 add、组织、单价和金额读写。续证核 customer.decide，办理续证另走已有 BP 映射权限。审批人按本人权限查，所用表及间接函数详见第 264–272、340–346、419–422 行。按丙二第 411–412 行顺序保护原号、上游、报价全账、销售槽、单号和新根，重算整份并在同事务写销售草稿、稳定行、用途、分配、采用及原件，最后授权等待后再验期限。Q23 新回包带原控制、Fact 摘要和报价与销售证明的较早截止，旧封套缺省时仍可读，不用旧预览直接执行。|
|Q25，本人或另一位当前有权者|本人 command.read 加丙二第 420 行完整当前披露门，读取初始占量和已证释放后的原分配。另一位经办人只可按自己的计划和当前读门核实已建，不能取原人的编号。Q25 原件不覆盖当前状态，展示前再读 Q34。|
|Sales 整单与按号查询、补录、作废|erp-order.query、当前组织、UnitPrice 和 Amount 读权。编辑要 edit 和字段写，作废要 del。T_Order、明细、roots、revisions、quote_sources、quote_lines、operations 及文件、工程父件等原件按丁一第 529 行读取。整单只为 QTN 增加原行、精确单位和分配投影，保存正文仍走封闭旧 DTO。销售原命令按 operation、commandKey 查。单位查询使用 uom-profile.query 和可读范围，读 UomProfile 的头和版本，锁所需 UPDATE 同第 529 行。交期日期和收货按文件原件及其版本、摘要验真。|
|Sales 取消与三类后续写者|新顺序取代丁一第 531 行的三张 SHARE 表锁。事务前只定位。身份和原命令 → 验销售权限与来源 → 报价根、历史、意图、分配 → 销售槽 → LockNative 的 T_Order 和明细 → 当前租户和订单的 roots FOR UPDATE → 检查三个触发器 → 新语句复读全部效果 → 修订、更正、释放、审计和终检。销售应用对工单、出库和信用事件仅需 SELECT，roots 锁需 SELECT 和 UPDATE，查 pg_trigger、to_regprocedure、regclass。原件暂写和提交检查见第 532 行。|
|工单、出库、信用写入者|Core 20270125100000 在 T_WorkOrder、T_OutboundOrder 的插入和更新、booking_events 的追加之后，以最终租户和订单号或订单 ID 查 QTN 根。guard_quote_effect 固定 search_path，以安装者权限读取 T_Order 和 roots，FOR SHARE OF roots 需 SELECT 和 UPDATE，写者不因该触发器获得销售表读写权或函数直接执行权。函数无动态 SQL，PUBLIC 无 EXECUTE。写者先到时取消等待，随后复读效果。取消先到时写者等待，作废后拒绝同单引用。缺任一触发器时拒绝释放。不同租户或其他订单不竞争这条销售草稿行。|

### 状态、恢复及回执核对

|业务状态|谁处理、下一步和影响|
|---|---|
|未准备、数量不足、使用旧计划|报价经办人核业务引用和原行，已准备先刷新意图。换价、换证、换组织、集合或任一行变化须重预览、整份确认。不能局部建单。|
|已准备未建|本人可预览，或填写原因由服务核实确无销售单后撤准备。占量不变。|
|建单成功、待补资料|有权销售人员从原单打开或在销售草稿输入订单 ID，核当前部门和整单读权。补录备注、收货与带日历凭据的交期。原单位历史版仍可读，修改交期须重选当前版。精度不足不舍入，找单位档案负责人。|
|已经被其他人办理、缺标签、旧标签|报价经办人刷新意图，已建联系原人。428、412 重新取控制和意图，不换号重复建单。缺号和不可读对外同体。|
|未知或已撤权|原经办人恢复读权后按原号查。查回与写入分开，另一页持锁时可只读。仍无法核实由平台核提交、报价核完整分配、销售核原单，不能销号或自动返量。其他业务对象可以继续。|
|部分处置、曾确认、未知效果或作废中|继续占量，按销售原号查，需求、库存和信用负责人核实后续效果。曾确认走履约或变更。|
|原单已作废|Q34 显示已作废，旧意图仍为 COMMITTED，Q25 原单和销售原命令可查，采用和历史保留。原单不能重开，重做须新引用、新意图和新计划。|

|比较对象|核对依据|缺字段处理|
|---|---|---|
|恢复记录与整份请求|身份、报价和版本、动作、键、原正文、控制与适用意图标签。Q24 正文只有 orderIntentId 和 planId。Sales 按动作、订单、强标签和下一头修订复验。|必需字段无自有值、空、非有限数或损坏则禁止发送，不用双方同缺判相等。稳定 UUID 按值，销售原键按服务端原文。|
|Q33、Q34、Q35|原行 UUID、单位、数量、业务引用、修订、状态及强标签。Q34 按当前已提交释放证明决定能否打开。|只有历史命令和未采用的意图可省略 released，当前已采用的 Q34 缺该状态不打开。|
|Q23 与 Q24|计划、组织、币种、控制、Fact、集合修订、每行区间、净税、含税和尾差。销售订单、稳定行、来源、Fact 与前驱、原客户证据、分配、用途及回执须分别完整。|前驱可为空数组，不可缺失。直客可无受理或映射，无续证时 renewalId 可空。旧封套的非本动作结果可空。金额不由浏览器重算。|
|Sales 读取及原命令|QTN 核原单、稳定行、原行、数量、币税、单位和交期，保存及作废核原定位、修订、结果、范围、时间、能否打开。|有效版、未填的可选证据、日期及供给目标按旧合同可空。asOf 按本次读取，replayed 可随查回改变。必需字段异常不展示成功，原号保留。|

### 丁二核查与本机隔离证据

证据根为 D:/CP6-test-artifacts/WP04-12d2/20261231T092653Z/。目录下 steps.log 对应每次排队、取锁、退出和筛选条件，counts.txt 与 verified-tests.txt 指向各组 results/*.trx。构建均为本机十项目 Release、/m:2，默认共享编译，同一步关闭编译服务。PostgreSQL 18 由仓内隔离运行器使用 55852–55856，每组最多四项，--no-build、--jobs 1。浏览器 55871。原件按阶段保留，失败和跳过均不计通过。

下表中的 W 为 QuoteOrderWorkflowPostgreSqlTests.cs，D 为 QuoteOrderCorrectionPostgreSqlTests.cs，S 为 QuoteOrderSourcePostgreSqlTests.cs，H 为 QuoteOrderSourceHttpPostgreSqlTests.cs。均位于 CP6.Tests/Erp。用例前缀分别是 WP0412D2（含 Volume）、WP0412D1、WP0412C2。丁一 evidence 的 timing、history 和 late 原件在 D:/CP6-test-artifacts/WP04-12/d1-20261231T071113Z/，丙二在 D:/CP6-test-artifacts/WP04-12/c2-20261231T044342Z/。

|核查项|逐项结果及依据|
|---|---|
|释放后查原建单、销售打开保存、建错整单取消|sample-green 的 W:88 Wire 先创建，再保存、取消，Q34 标作废，Q25 仍与准备及建单原结果相同。save 的 D:A3 补收货文件、交期和备注，release 的 D:D1 丢回包并发重放只释放一次。|
|第二人、标签和另一命令先完成|versions 的 D:Other_operator 核本人计划和现权，撤权及他人原号均隐藏。boundary 的 H:C1 覆盖错对象、弱、重复等标签。FormalQuoteOwnerV1.OrderSource.cs:19–23 在 OfferRolledBack 的 QUOTE_ORDER_ALREADY_ADOPTED 上退出原事务后重取本人历史，常规先到走 PriorOrder。丙二 additional 的 S:B4 复用竞争结果，未人为绕过身份锁强迫进入少见捕获分支。|
|原单改挂和已用历史|save 的 D:C2 当前部门与失权同体，release 的 D:History 曾确认后退回草稿仍拒绝。versions 的 WP0411B_Unproven_alone 和 sample-green 的 W:130 Released_version_one 已实际接受第二版，后者新建另一张订单并查回前版原单。|
|历史规模及重放|丁一 timing 的 D:Performance 同一报价 1、10、30 张历史订单分别为 1347、1390、1314 毫秒，每笔一次受保护重放。沿用未变的账本缓存和向量路径，未以丙段代替，未重测生产时延。|
|200 行|versions 首个 200 行全档案价样本在审批入站前报 SNAPSHOT_SCHEMA_INVALID。volume 的 W:178 复算仅完整正文和来源已超过 262144 字节（ApprovalSubmissionWireV2.cs:89）。W:193 改用合同允许、审批政策明确开启的 200 行议价样本，实际送审、接受、建单、200 条不同稳定行、保存正文小于 2 MiB、改备注、整单作废全部通过。TRX 全用例 37.89 秒，非单次 Q24 耗时。未改变审批快照协议，录入前显示两项上限。未测每行各 200 段的极限。|
|三表写入与最小权限|sample-red 中第二租户所需 ROW EXCLUSIVE 在 T_WorkOrder 被整表 SHARE 阻挡。sample-green 已放行无关写入，同单写入如期超时，夹具误把可重试异常限定为 DbUpdateException。versions 的 W:16 核原始 55P03，证明异租户同号、同租户异单能写，同单等待且作废后再写被拒。acl 的 D:D2 撤掉三表 INSERT 和 UPDATE 及新函数直接调用权后，普通成员仍可完成取消。该组为隔离测试组，其余表沿用原夹具授权，并非完整生产最小角色。|
|目录、旧写者及读门|catalog-generate 生成的 Core 目录仅三条触发器、函数及迁移号变化，身份依赖逐项无差异。catalog 两测、writers 的工单、出库生成、实际发运及信用减少四测、legacy 的原草稿四测、unit 的权限反射全类、权限种子及分配共 45 测通过。|
|A 多单与坐标|source 的 H:A1、B1、D4 和 S:A2 重新实跑，含普通成员、争同一空档、撤写留读和三单逐分尾差。boundary 的 S:A3、A4、B3 核同品两行、第二行不足、整批费和 Q35 先取得保护。|
|B 确认及 I11|save 的 D:A1 销售真实参加者在同一连接和外层事务绑定原分配，前后账量不变，外层回滚无孤立绑定。acl 的 D:A4、C1、C3 核取消竞争、未知决定和缺最后原件回滚。release 的 D:D3 再用中段和多空档仍守恒，D:C4 重新执行 40001 及旧计划失效。|
|C 披露、历史和恢复|D:C2、D:Other_operator、W:88、W:130 及 H:D4。原键查回走当前授权，释放后两侧原号可查，原人失权后不再展示。|
|单位换版|sample-red 原样复现旧单位只改备注被拒，sample-green W:60 旧交期未改仍逐笔核历史原件、允许改备注。用旧版新增交期报 ORDER_DRAFT_QUOTE_UNIT_STALE。报价单位不匹配、精度不足和新版分别提示。|
|D 保存点、重试和旧合同|journal 的 S:D2、D3、C2、H:C4 通过，覆盖内层保存点未提交、40001、换证保留原 Fact、旧预览同请求不多接字段。prior 的乙二 D1、D3、D4 和乙三 D3 通过，覆盖严格正文、强标签、缺子键与撤权同体、迟交同键和旧封套摘要。|

**页面原号与操作入口。** 正式报价记录按准确租户、环境、经办人、代办身份和报价分区。原始意图仅含业务引用、行、单位、数量，采用请求另保留本人确认过的计划及 Fact 核对值。成功后仅留本机查订单所需的原命令号、版本和意图号。销售恢复地址和最小存档按下文 R1 执行，完整销售正文仅留在当前编辑内存。锁不可用、存储失败和查询不可用分开提示。只读查回不等待页面写锁，清理须复读同一份存档。换人清屏，原人记录隔离保留。Q25 404 不能据此结束未决。明确回滚后的发送资格只在未变的原编辑态有效。

|入口|失效与恢复|实测|
|---|---|---|
|另办、切换根或版本、替换意图、改引用或数量、换组织或续证、取消勾选、第二窗口办理、身份变化和卸载|quoteOrders.ts 的 reset、replace、clearPlan、hide、changed 和同步 watch 集中处理。清除本次发送资格，原未决记录只读。未决引用不占用其他业务引用。|QuoteOrderPanel.spec.ts 的两次预览、双击、过期、未知、迟到、重挂、改稿、撤写、锁中变动和 200 行。|
|销售读取、重读、清空、替换单据、编辑、预检、换人、跨窗口与卸载|salesOrderDraft.ts 的 replace、revise、invalidateEditing、syncIdentity。单据失去可见性先撤下编辑区，恢复后按原单读取。作废成功再查 Q34，原单已释放不再显示打开按钮。|SalesOrderDraftPanel.spec.ts 的重挂、同单重开、交期和导入边界，QuoteOrderPanel.spec.ts 的实际面板保存、作废与读取失败后恢复。|

**构建及验证结论。** red-build、catalog-build、final-build、volume-build 分别为红态、加入迁移及合同、同步目录并更正异常断言、调整满载样本并增加档案价下界反例。全部编译成功，警告数分别为 321、321、319、244，0 错误。测试自身修改重编两次。final-assemblies.txt 和 volume-assemblies.txt 显示仅测试程序集变化。后续复用前一构建产品和用例输入一致的成功项。按组计 .NET 共 98 次，其中 93 次通过，5 次失败，0 跳过。排除重复生成目录和重复的跨版样本，最终覆盖 91 项，其中 unit 一项名称被脱敏，以该组 TRX 计数为准。全部早期失败有后续通过或对应的受限反例，未把 200 行全档案价写成成功。

**页面验证。** ui-red 记录入口缺失、仍可导入和刷新无原号。ui-first 的两个失败由测试把历史命令意图当作 Q34、缺 released 引起。ui-check 的模拟锁未传播拒绝，补齐后检出清稿还能重试的问题，见 ui-panel。两侧均改为本次编辑独有的重试资格。ui-reopen 记录读权恢复后缺少重读原单按钮。最终 ui-verified 两个面板 24 项通过，另复用 ui-check 中未再改动的正式报价、客户接受及字段核对三组 78 项，共 102 项。types-first 的样本可空与联合类型错误已修正，types-verified 的 vue-tsc 通过。browser-first 超时，browser-next 定位到隔离夹具的单位接口引入了应用依赖。修正夹具后 browser-check 通过，复看截图去重作废提示，browser-verified 验真实 Chromium 按钮、单次建单、补录收货与交期、保存、整单作废、第二窗口和刷新只查。最终仅拓宽编号输入框，以 browser-layout 再验编号无截断及原按钮流程，证据为 final-preview.png、final-sales.png、final-discarded.png 和 final-pending.png。

**适用范围。** 数据库用例实跑本机隔离 PostgreSQL、报价与销售 Owner、参加者、迁移、约束和相应控制器。商业目录、受理、客户证据、身份和部分上游为隔离夹具。前端样本来自 W:88 的真实服务类型序列化，浏览器使用模拟接口和主体，未联生产登录、真实 CRM 或真实库。未跑全量、生产角色部署、远端 Actions、统计时延等价、全排列并发或商业确认。未新增构建发布或部署授权。

**登记建议。** 本卡原四项验收可按主控裁定建议“可登记完成（带限制）”。前提为独立复核和主线采用。保持建单入口默认关闭，开放由用户决定。审批快照大小、部署读账角色和 WP04-16 的两处确认准入须单独落实。其他下游边见本段依赖表，执行席未改台账。

## WP04-12d2 首轮返工 R1（2026-12-31）

本节更新丁二的交期、撤权、恢复与验证结论。入口继续默认关闭。本轮没有新增或更改服务端生产合同、鉴权、迁移、数据库角色、审批限制及商业确认。第 594–601 行的依赖表、第 603 行的部署读权和第 613–620 行的宿主、办理人、业务表及函数权限、锁序与终检仍适用。销售手工核对也走原有 `POST /main/v1/sales-orders/command-results/query`，只提交 COMMAND、动作和原编号。仍由销售核对原经办人、现组织、字段和原件读权，作废还须核实整份释放。

### 交期怎么改

销售经办人在原单选当前启用的同码、同量纲、一比一基准单位，核对包装倍数，再填数量、日期和日历原件。单位版号、摘要和用途照原合同核对。报价精度为 0 至 6，销售档案为 0 至 1024，交期同时满足两者。按十进制文本去掉小数末尾的零，整数末尾的零保留。精度 0 时，1 与 1.0 都发 1，1.1 不能加入。未把精确量转成浮点数，未放宽交期 18 位整数、6 位小数的输入上限。

原行数量 2、包装倍数 2、交期 1 时，销售保存接口给出 422 和 `UOM_PACK_MULTIPLE_VIOLATION`。销售先验单位和包装，随后才写修订及原命令。首次确定拒绝后请移除该交期，改为 2，重新加入并保存。只产生一份新修订。若原请求断线，须先核实原结果，不能从后来的拒绝或 404 推断未登记。

### 谁能查回销售命令

|办理入口|身份及存档|操作与边界|
|---|---|---|
|报价页进入销售、原单作废后回到报价页|只用本次正式报价读门返回的 `recoveryScope`，由 `quoteOwner` 统一取租户、环境、经办人和 SELF 或委托人标识。再按销售目标、动作分区，记录来源报价。|原人重登先重新取得报价和销售读权。即使原单已作废而不能打开，报价页也能查本报价的销售命令。撤写留读仍可查。换人、换租户、换环境、切换代理均不能继承旧发送资格。|
|独立销售页|销售整单和个人资料不提供完整的稳定主体。无已核实主体时仅使用本次界面周期。同周期的报价与独立页用临时索引识别同一在途命令，最后一条结束后清索引。界面周期无认证能力。|离开前请保留原操作和原号。重登后在“重新登录后查询本人原命令”输入两者，只按当前权限查回，不按显示名拼接旧记录。手工结果只显示已提交的订单和当时版本，不清别的登录周期的存档，不载入草稿。原号遗失或一直无法核实，交平台核提交和销售核原单，不能换号碰运气。|
|旧版与重试|旧页签和 v2 仅迁入身份戳完全相同的记录。v3 保存动作、命令号、目标、强标签、预期修订、来源标识、主体、已发送与回滚标志。迁入先写后核，再移除原槽。|不持久化销售备注、作废原因、整单、显示名或登录凭据。已证回滚者重挂后只能改办，未明者只能查。只在当前未修改的编辑上下文保留可重试的冻结正文。|

报价根的浏览器写锁与销售订单的浏览器写锁分开。独立页和报价页按同一订单 ID 串行。新发或重试在锁中复读目标、权限、标签和存档，发送前先记已发未明。读原结果不等写锁，结束时再取锁并核对存档。在编辑 B 时查 A，只有 A 的存档与结果提示变化，B 的正文、编辑版本、交期录入、强标签及重试资格不变。换到 C、卸载、换登录后，旧成功和失败均丢弃。

|服务端答复或变化|首次发送或此前均已证回滚|存在未明尝试|操作人下一步|
|---|---|---|---|
|确定登记前拒绝、缺标签、旧标签|核对应请求、禁止缓存与业务码后解除本次约束|只读查询不因再次拒绝销号|原人改稿换号，标签变化先重读|
|同号确证回滚|每次独立核对。报价核 `noEffectProven` 和命令号，销售按本次请求、原槽、操作、目标、标签、正文及 503 `TECHNICAL_RETRY` 核对，回包若带号还须一致|禁止发起未明重试，查回失败仍保留|未改动时本人可同号同体再试，改办后使用新号|
|已登记冲突、一般忙碌、暂停、断线、结果未知、错号或回执不全|保留原号，禁止重发|继续保号|原人查原结果，异体冲突另由业务负责人核对登记|
|401、403、404、撤范围或撤字段|写前读失败不发送，已发保号。撤下对应内容、金额、计划和发送资格|同样保号，不按无效果处理|恢复读权后重新读取。只失写保留读入口，恢复后重新核对|
|来源变化、换价、组织或续证变动、过期|未发先废计划，已确定拒绝后解除相应约束|先查回原命令|报价经办人核客户决定与当前意图，重新预览并确认整份|
|有效提交回执|核准原件后结束|同一校验通过才结束|按当前权限重新读取销售单或刷新 Q34，已作废不再打开|

销售原键比对沿用第 634–639 行的缺字段规则。自动恢复另核目标和预期修订。手工只有定位器时严格核动作、逐字原号、回执及目标 UUID、正整数修订、提交结果、范围、时间和标志。缺值、错号或不完整均不展示成功。销售接口错误原封套只有状态和业务码，见 `OrderOwnerResultAttribute.cs:12–17`，不要求其新增回显字段。报价跨窗口、切换意图或版本、换证、改行、取消勾选、另办、失读、卸载均撤销旧发送资格。销售清空、打开、改正文或交期、导入预检、换人、同单跨窗、撤权及卸载由 store 的 replace、revise、invalidateEditing 和 syncIdentity 统一处理。

### R1 复验与原验收

本机证据在 `D:/CP6-test-artifacts/WP04-12d2/r1-20261231T120548Z/`。本轮从 `c64cba808dc05547ba1795f926d78738fecf33cf` 增补。下表 Q、P、V 分别指 QuoteOrderPanel、SalesOrderDraftPanel、quoteOrderChecks 的 spec.ts。服务端测试在 CP6.Tests/Erp。

|复核项|用例及实测|
|---|---|
|1 包装拒绝|QuoteScheduleHttpPostgreSqlTests.cs:21–126 的 WP0412D2R1_Sales_put 使用本机回环 HTTP、正式控制器、结果过滤器、销售 Owner 和隔离 PostgreSQL。核 422、no-store、原命令表无记录、修订和标签不变，改 2 后得到修订 2。P:304 走按钮改量换号，P:326 查回 404 或 422 均保未决。|
|2 连续回滚|Q:337、P:326 两次回滚后同体第三次成功或改稿换号，断线、一般忙碌和错号只查。P:396 旧页签和 v2 已回滚记录迁入只改办。V:62–97 区分历史未明、确认回滚、错号及无缓存指令缺失。|
|3 失读与恢复|Q:383、448 和 P:304、411、427 覆盖控制、意图、Q24、销售整单、等待中撤写、恢复重读。QuoteAcceptancePanel.spec.ts:1184–1200 核默认关闭、启用及撤读隐藏。|
|4 重新登录|Q:402 覆盖原人重登、其他人、异租户、异环境、委托、只读、已作废无入口仍可查。P:361 手工原号与迟到回复，P:441、464 同一登录跨入口和跨页签保号。销售存档无备注及原因。|
|5 精度|P:282、298 验 0、18、19、1024，尾零和非零小数、六位原值及错误单位。真实 PUT 用例另证销售精度 0 拒绝原始 1.0 和 1.1，四档均接受整数 1。|
|6 分单查询|P:490 分别查 A 的保存、作废，核 B 的草稿、标签、编辑代次和交期输入不变，跨页签更新只动 A。换到 C 后迟到成功和失败均不采用。|

- `ui-red.log` 初次 21 项失败。补查独立页、权限等待、双向跨页和作废提示时的失败见 `ui-mid.log`、`ui-authority-red.log`、`ui-window-red.log`、`ui-label-red.log`。首次五文件联跑缺 Pinia，已修夹具。`ui-final.log:5–6` 五文件 138 项全部通过。随后只改销售面板、文案及对应报价面板断言，`ui-verified.log:5–6` 四面板 119 项通过，V 的 19 项及依赖未变，按 `ui-inputs.txt`、`ui-verified-inputs.txt` 复用。最终类型检查见 `steps.log:58–60`，退出 0。
- `api-http/results/p001.trx:11–15` 首个夹具没有预建销售单位，未到保存。改为显式建档，十项目 Release 重编后 `api-profile/results/p001.trx:8、24` 一项通过、无跳过。身份、宿主和上游为隔离夹具，不代表真实登录。后端两次构建均无错误，分别有 321、244 条警告。
- `browser-verified.log:1–4` 和同名前缀四张截图使用真实浏览器、固定时钟、模拟主体和可变接口，沿用服务端序列化样本。两次确证回滚后同号预览、保存，重读版本 2 和交期，写前失读撤屏。截断 Q24 和整单作废回包，跨窗口、刷新后分别查回，建单和作废各一次。真实 PUT 与浏览器分开取证。
- 原证据在同级 `20261231T092653Z/verified-tests.txt`。本轮未修改后端产品和原测试，原候选涉及的 13 份后端输入摘要一致，见 `reuse.txt`。重新编译的程序集带起点提交号，摘要有差异，按源码和不变的合同复用。原件第 5–6、26、41–42 行核多单、同品分行、空档互斥、尾差守恒，第 14–15、40、43 行核同事务、重试及丢回包，第 1、36 行核消费不二次占量，第 2–3、24–27、38 行核未决保占、整份释放与部分拒绝。原 AC 按主控的销售真实参加者判据满足，须独立复核及主线采用后才建议登记完成。
- 保留原限制。未跑全量、真实登录或跨仓、生产角色、所有并发次序、计时不可区分和合并树。200 行全档案价的审批快照仍超限，议价样本不能替代。已完成历史中人为改动某行分配量的矛盾回包仍属后续项，实际服务会复核原件，见 FormalQuoteOwnerV1.OrderSource.cs:140–155。本轮未改历史合同或开放入口。

### 丁二 R2 重新登录后的跨窗口核对

本次只修第 4 项。上节 R1 的文件行号对应 `fa99df6771bfe63f3b6f335c626e0b3158bcc892`。原问题是报价页重新核实本人后只读了旧号，独立销售页仍按新周期查找。即使草稿本身可读，原命令查询返回 404 也不能证明保存没有发生。

|场景|经办人能做什么|页面依据与限制|
|---|---|---|
|原人重登后已从正式报价核实主体|报价页和独立销售页均可查同一原号。未明期间不能另存或作废同一订单，其他订单照常办理。|报价面板挂载销售子面板前要核当前周期。按 `quoteOwner` 取租户、环境、经办人、本人或委托人。只要该主体仍有记录，读取时就更新既有的周期索引，不必等到下次写入。|
|销售页先开、通知尚未送达|先开页面收到索引变化即重读。写前已在读单的，取得最新草稿后还要重读存档。|新发、重试仍在订单锁内核单。相同目标按 UUID 值比较，未明优先于已证回滚。撤销一条回滚记录不能结束另一条未明记录。回滚确认迟到也须复查。|
|已经核清或面板关闭期间有变化|另一窗口查清 A 后，编辑 B 不再等待过时的查询。重新展开销售面板会重读，主动读单会撤旧提示。|用原号、操作、主体和当前请求核对等待项。重新挂载即使复用同一 Pinia 也读最新列表。旧回复与存档不符时只刷新列表，不覆盖正在编辑的另一单。最后一条核清后只清本周期本主体的索引。|
|尚无本周期主体证明、换人或失权|没有证明时只能查本周期记录，跨周期按原操作和原号手工查询。失读保号，恢复读权后重读。原号遗失或无法取得结论时交平台核提交、销售核订单。|不按显示名认人，不用上一周期报价头建立关联。索引不给读写权限，旧周期的成功、拒绝或已证回滚都不恢复原文发送资格。存储字段、后端、全局登录和入口开关不变。|

沿用第 634–639、687–706 行的原号去留、回执字段及缺字段处理。销售清空、打开、换稿、改交期、预检、换身份、撤权、卸载和同单跨窗更新仍由 store 统一使原发送资格失效。本次再处理同单出现未明或原号被替换时的重试失效。旧页签与 v2 只按相同周期迁入，销售正文仅在内存中保留。

#### R2 复验

本机证据目录为 `D:/CP6-test-artifacts/WP04-12d2/r2-20261231T155959Z/`。Q、P 分别为 `QuoteOrderPanel.spec.ts`、`SalesOrderDraftPanel.spec.ts`。下表均用隔离模拟数据。

|探针|修复前证据|最终证据|
|---|---|---|
|Q:444，报价先核、销售先开、写前重读期间核实|ui-repro.log:28–33，三条都发送两次。ui-notice-red.log:28–29，草稿读回后仍有旧失读提示。|ui-final.log:28–30，三个时序均只发送一次，两个入口同号，重读清旧提示，未明仍只查。|
|Q:480、509、543、563、581、596，迟到、回滚与隔离|ui-lifecycle-red.log:31–38，未显示旧号或使用过期报价头。ui-retry-red.log:33–38，同单另有未明仍能重试。|ui-final.log:31–42，旧答复无效，核实前已证回滚与已知未明并存时不再发。异租户、环境、经办、委托均不接手。|
|P:396、411、474、497、523、545、583，迁入、跨入口、重挂和异单保护|ui-lifecycle-red.log:97–102，旧号残留或查 A 阻塞 B。|ui-final.log:65–81，未明与回滚分流，查清后重挂不查旧号，通知或旧查询先到均保留 B 编辑并能保存。|
|先前五项及入口|原反例与真实 PUT 见 R1 复验。|Q:379、425、642，P:282、298、304、326、444、460、583。ui-final.log:20–27、43、52–63、69–71、77–81，覆盖包装、连续回滚、撤权、精度与异单。ui-candidate.log:196 核默认关闭和撤读。|

- 四面板 `ui-candidate.log:241–242` 共 136 项通过。原接受夹具未注册 `el-card`，第 95–96 行有 Vue 警告。随后只改独立页主动读单时清提示及 Q、P 用例。按 `ui-candidate-inputs.txt`、`ui-final-inputs.txt` 和实际调用路径复用未涉及该操作的正式报价与接受两组 60 项。最终 Q、P 共 78 项全部通过，见 `ui-final.log:83–84`。类型检查见 `steps.log:34–36`，退出 0。无变化的报价回执校验 19 项及后端证据沿用 R1。
- `browser.cjs:29–62、104–192` 用临时浏览器上下文、回环 55871、独立页面和模拟接口。首轮定位误选同名下拉项，按按钮角色修正后实测。最终 `browser-final.log:1–5` 和同名前缀三张截图记录保存一次、两次原查 404、一次按原号核实成功。先开与后开页面均显示同号，另单可编辑，核清后重读修订 2，无自动重发。未接入真实身份、真实业务服务或数据库。原验收及下游责任沿用第 586–607 行，须独立复核及主线采用后再判断整卡完成。

## WP04-12fx 独立核验（2027-01-01）｜销售草稿保留的报价率

本次只核一笔直接报价生成的销售草稿。新增 `CP6.Tests/Erp/QuoteSalesFxEvidencePostgreSqlTests.cs` 中的 `WP0412FX_Sales_original_keeps_sealed_quote_rate_and_amounts_after_successor`。沿用 M1 的隔离发布、CNY 伙伴和 USD 报价，结合 ThirdsQuote 与 TakeOne 取首份。未改产品、既有测试、配置或台账，`VITE_CP6_QTN_ORDERS` 保持默认关闭。

|核对点|实测证据（行号均指新增文件）|
|---|---|
|订单反查报价|第 41–57、66–90、115–146 行。客户接受后经真实 Q24 销售参加者提交。另开同租户上下文，按订单 ID 读 QTN 草稿首版、稳定行及 QTN/1 明细引用，再由销售读门还原受保护原件。按其中报价 ID 和版号 1 读取指定封版，复算内容摘要，核完整封版、原意图、接受决定及接受计划的 Fx。销售编辑版 1 尚无有效版。|
|原币和占用|第 93–111、138–151 行。BP 用途回执币种 CNY，整份 USD 报价为 3 × 0.335，税率 10%，净额、税和含税额为 1.00、0.10、1.10。首份区间 [0,1) 的净额、税和含税额为 0.34、0.03、0.37，尾差 0。按本人 Q24 原号恢复，核全结果摘要、订单、回执、计划、分配、来源及事实摘要。查询前后均只多一单，唯一占用为 COMMITTED，分配集修订 2，整本摘要不变。|
|后继率与历史|第 18–31、59–64、82–91、156–181 行。按同账套、Root、RATE 和准确版本 ID 查已提交记录，核 FIN-FX-01、序号、规范摘要、RATE_VERSION、CNY/USD、PolicyId 和唯一允许用途 QUOTE_ESTIMATE。率日 2026-11-19，报价业务日 2026-11-22。同率日的后继版从 11 月 21 日生效，时间线对该业务日的命中从 1234567890123456.123456789012 变为 0.000000000001。再换上下文核对同一单、同一原号，原报价率、金额及占用均不变。|

**隔离边界。** 汇率草稿、复核和发布使用本机测试宿主与 PostgreSQL，来源观察、专业依据、资格和策略为合成数据。账套由夹具建立，财务上下文由 LocalLedger 提供。商业目录、价源及范围由 DemoQuoteHost 提供，身份、授权、审批参与身份、时钟与客户证据由测试夹具提供。报价和销售使用实际 Owner，核查包含内部原件读取。没有实测外部商业来源、生产宿主接线、生产角色、CRM 受理链、旧 C03 工厂或页面。单价、税率、伙伴用途及手工订单用途都不能证明报价选率或交易许可。

**F08 仍为 NOT_RUN。** 仅证明草稿保留报价依据。交易能否复用、须重新冻结或拒绝，交易日及完整策略修订、真实结果绑定，以及同一事务的 consumer_intents、business_uses、consumer_results、use_bindings 四事实均未实测。未据此决定交易政策。原四项验收沿用既有证据，本次未重跑完整原例、正式确认、跨域恢复或全量回归。第 594–601 行的前置及六项下游出口不变。

**本机原件。** `D:/CP6-test-artifacts/WP04-12/fx-20270101T155244Z/`。基于 `c9af998fe201cd87b4e552b70a0cca035cc8779d` 加新增测试构建。输入摘要见 `build-input.sha256`。两步分别经 heavy-guard，见 `steps.log:1–4`。Release 构建用 `--no-restore /m:2`，321 个警告、0 个错误，新增文件无警告。PostgreSQL 18 用本席 55852–55859、`--no-build --jobs 1`，仅筛上述用例。`pg/partitions.json:4–9`、`pg/summary.json:16–28` 和 `pg/results/p001.trx:8、24` 对应实跑 1 项、通过 1 项、失败和跳过均为 0。以上只补 WP11-10 交付报告第 60 行涉及的销售草稿追溯证据。
