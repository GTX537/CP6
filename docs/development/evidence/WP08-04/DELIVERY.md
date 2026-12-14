# WP08-04 工单下达与当前执行准入

## 2026-12-13 DEV-1 续接结论

**权限反射门禁未满足，暂不交付。** 完整正例在原 4,500,000 ms 上限内通过，TRX 用例耗时 1 小时 4 分 36.429 秒。P 未跑的 DEV、REL、ENGINEERING 和 CP22 四项本轮均通过。 原 P 记录及原 AC 表保留在下方，时点不同的结论以本节为准。没有修改台账、其他卡或 Issue。

本轮从 CP6-EXEC 的 `ad8c26ca555bf792b0371df3a76d520a1bdc7f04` 正常合入核准的 `origin/main@810982ed8ecacbc05aa20a2c7f44a7ca8cebecc0`，合并提交 `08f97a2153d563303f5d38317cf8fddf0d92292f`。两侧只有 Core 目录冲突。用隔离 PostgreSQL 18.6 与 CP6_CORE_REVIEW_OUTPUT 重生成，逐对象核对 2471 个触发器、764 个函数、347 项迁移，保留商业接收和工单下达。相对主线新增三个触发器、两个函数及本卡迁移。无生成开关复验 5/5。后续改动限未采用的本卡迁移、两份本卡测试与本报告，未改业务 Owner、鉴权公共实现或前端。本机跟踪目标随后前进到 #1423（a47e1c97a），增加的六份文件都是 WP03-23 台账或状态文档，未与本卡相交。

本轮证据根为 `D:/CP6-test-artifacts/WP08-04/fixed-20261213T030100Z`。下述文件按该根定位。以 .NET SDK 10.0.404 和本机锁定依赖离线 Release 构建，候选测试程序集 SHA-256 为 `8A5DF4E1ED953A833600694F034864E6830309E8B11F7AF67D8390202D2A7BE7`。115 个文件的输入见 `candidate-inputs.json`，程序集见 `assemblies.json`。每组先按准确筛选器核清单，再核 TRX 逐名结果、SHA-256、退出状态及隔离库归属。生成、诊断、红态和复验分别保留，未重复计数。

### 旧角色与前向迁移

- 先在本卡新增回归。旧角色直接持有工单 SELECT、两个 schema 的 USAGE 和公用日志 INSERT。旧库及下达迁移前两表均不存在。原派生规则使 handoffs、copy_applications 两表都出现直接及有效 INSERT。见 `trx/red.trx`。
- 迁移现按同一直接持有者计算。读取仍按原工单和日志读取授权，随日志 INSERT 取得下达写权还要求原工单表直接 UPDATE。未展开成员，未授新角色或追加旧表权限。合法写者探针显式持有工单 UPDATE。单独的只读工单组合验证两表均为 `SELECT:true:false`，依次为直接权限、有效读取、有效写入。保留原行摘要、PUBLIC、撤组、异租户和旧状态护栏检查。
- `trx/green.trx` 的首个对照带模拟角色的函数授权，不能与空库目录直接比较。改用独立空库核对目录。诊断 `acl-control2.patch` 从 WP05-12 角色授权前滚到 EstimateCalculationV2，再在事务中只应用主线余下的 CommercialIntakeAuthorityV1 原生迁移 SQL，核对后回滚，按候选完整前滚。独立空库与核准主线 Core 目录完全匹配。主线无这两表，候选仅新增读取。第 405 行检查范围内的可写表两侧各 55 张，双向差集均空。见 `trx/main-sql.trx` 2/2 和 `acl-verification.json`。临时对照已移出候选，正式回归保留。
- `legacy` 的 WP05-12 第 405 行、交易伙伴第 286 行仍失败。对比 P 的 `88b772997` 主线 TRX，正文和首个源位置均相同。核准主线相对该版的 Core 迁移只新增商业接收，交易伙伴动作来自 20261120162000。旧断言未改。见 `legacy-compare.json`。只做了本轮主线 SQL 专项对照，未整树重编纯主线。

### 完整下达与超时定位

1. 原 P 正例在原件恢复后超时。先对同一签署夹具做授权计数。历史读取 840 次授权、34,338 条 SQL，普通连接 11.052 秒，计划复用后 8.637 秒。当前读取 2,495 次授权、102,781 条 SQL，从 36.645 秒降至 27.522 秒。逐对象回调占其中 77,781 条。见 `measure.patch` 与 `trx/measure.trx`。提交后的同键读取也需要实际披露检查。
2. 仅给完整正例和授权探针的隔离连接设置 Npgsql MaxAutoPrepare=512、AutoPrepareMinUsages=2。完整正例从签署前保持连接，记录分段计数。同一 SQL 可复用计划，每次授权、租户、版本、对象和提交前回调照常执行。新增探针在 64 个独立事务中执行 320 条 SQL，原来预编译执行 0 次，修正后 64 次，撤权仍拒绝。原文件 57 条断言顺序保留，另验同键改 Claim 拒绝。见 `positive-preserved.json`。
3. 首次 `trx/positive.trx` 仍达 4,500,000 ms 上限。实际进程约 4,522 秒。前 15 段共 357,323 次授权、14,319,222 条 SQL，计时 4,382.261 秒。单是登记原生质量政策及目录用时 1,040.320 秒，独立 EXEC 用时 477.905 秒。已验证暂停后阻止执行及原下达仍可读。未凭中途记录签完整验收。见 `positive-stages.json`。
4. 两组本机回环测量显示约束进程亲和性可减少往返开销。复验由 `positive-local.ps1` 单独筛选原名，用同程序集、默认套接字回调和原超时，只有新进程及其子进程限定在 CPU 掩码 0x14。未改变系统设置或其他任务。复验 `trx/positive-local.trx` 1/1，SHA-256 为 `1AE9B92EAFA7376BD850C0DDA1302C204F59838E4967BC4D0389A5B35CCD2E64`。进程 3,898.551 秒。18 段累计 378,488 次授权、15,153,227 条 SQL。前 15 段与首次逐段授权数及 SQL 数完全相同，耗时降至 3,645.563 秒。见 `positive-compare.json`。复验开头约 3 分钟有独立 DEV 回归在另一端口运行。运行时长受机器调度影响，未证明其他机器或不限亲和性也能稳定在时限内。
5. 隔离库日志第 23 行记录模拟中止，见 positive-local-injection.json。实际路径验证两根组内缺 QAP 整笔拒绝、错配拒绝、40001 中止重试、提交丢回包、原键恢复和重放、改载荷及换键拒绝、三路通知不重复、下达不启动、EXEC 独立准入、暂停保护及原件保留。现场两槽错配、替换、旧副本封止和原回执通过。另一连接在 source_guard_document 同一物理关系锁上等待，释放后真实撤回，新下达拒绝，四种子键读取在撤权后与不存在同体。见 positive-local-checkpoints.log 与 positive-local-stages.json。

### 本轮结果与原复核卡

按原 P 319 项、缺跑 4 项和新增 2 项共 325 项核对。本候选本轮实跑 287 项，通过 284 项，失败 3 项，跳过 0 项，未重跑 38 项。首次超时另列，正例在下表只计末次结果。见 final-verified.json、final-summary.json 与 final-cases.json。

| 组 | 隔离端口 | 通过/执行 | 失败 | 跳过 | TRX SHA-256 |
| --- | --- | --- | --- | --- | --- |
| catalog | 55442 | 5/5 | 0 | 0 | E1034C19EE96FE106646A8D6EE4227032498566B3AE9E04CCC731A146C2EAAB8 |
| plm-dev | 55442 | 1/1 | 0 | 0 | F255B792B26501F34F57F4F6D2CF44491AB6A93C442B34D1E5693FFBEF413AE6 |
| intake-recovery | 55444 | 2/2 | 0 | 0 | 5A5679A8C6B5809018DCEA84FDD7EED4D9132A89384D9AFA6171124E6F710A37 |
| plm-access | 55446 | 1/1 | 0 | 0 | 964E2D47D76E4DB5C94A61F4B54B25E207055381B41FE463DCDFC3C2E859CF24 |
| release | 55448 | 8/8 | 0 | 0 | 49CD683FCD932DF9DAC7566B00C1DAC46C66EFEE69F2C32645239C015AF43F22 |
| legacy | 55446 | 0/2 | 2 | 0 | 27FF163E96567E57F4483D133F6B9AB17E0E94DBFC41366478D7DD900B8927F2 |
| mes | 无 | 54/54 | 0 | 0 | 289B0B301EEC025103BF4CADB717CE0719A6034A7A01952F2841E1405C9F537C |
| migration | 55446 | 8/8 | 0 | 0 | C441FF586F6CD1CCC11C0A250318294511A9F0A66C37B9E0E42B39EB374F4184 |
| permissions-v3 | 无 | 143/144 | 1 | 0 | 2D897DAF6064E7007BF920E22E517EEE9C0B0793E93C11F45D2C62D0E80545A0 |
| operations | 55446 | 10/10 | 0 | 0 | DDFBB069F64DB87CE940D93C4A8483D5FFCA99086A4499E597B3C4D398BC27F7 |
| resource | 55448 | 35/35 | 0 | 0 | CF3F6D91CF49D00E640ADE7B981D786437058E67EF8162BA1FBD49B7E6F7C090 |
| positive-local | 55440 | 1/1 | 0 | 0 | 1AE9B92EAFA7376BD850C0DDA1302C204F59838E4967BC4D0389A5B35CCD2E64 |
| trial | 55442 | 1/1 | 0 | 0 | B6850ECEEAD1CA853FFBB048E8AFBEABAFF20ADBCFD992CE1C377F7282AE831D |
| plm-owner | 55446 | 11/11 | 0 | 0 | 721F2432C3AEA69DB5A36D247DF7CBD68570390A513D29D000A3B1F12493584D |
| intent | 55444 | 3/3 | 0 | 0 | 07135B7A24B7C6F749C0062ECDBF03092ECCDDD2956225B537362FEF07F16EFC |
| quality-rel | 55448 | 1/1 | 0 | 0 | 1B9C8529E3A3CAC9A647AE695A72BEF5F430A38E1AB68875E6E487B33FA756AD |

- 权限门禁要求零失败。权限反射和种子 143/144，另列在 release 的本卡两项通过。ErpPermissionAttributeTests.cs 第 125 行只报告 #1422 的 CommercialIntakeController 九个动作。核准主线路由文件直接通过编译器标准输入，与主线逐文件相同的四项测试源码、候选 WebApi 中同源的 ERP 控制器做定向对照，重现相同九项，规范换行后正文摘要相同。见 `erp-compare.json`。本卡只在 Mes 路由表追加六条 POST。未改 ERP、豁免或原断言。请总控协调主线归属并在修订基线恢复后复核。
- `previous-verified.json` 复算 P 的 21 份 TRX 和 319 条用例，核对原漏跑四项的首轮原件。78 个登记文件中 73 个哈希相同。旧目录、本卡迁移、两测试和报告不同。#1422 另含商业接收注册与迁移。本轮未重跑 38 项，包括 dev-http 1、intake-close 1、intake-owner 5、plm-rel 2、quality-other 22、quality-owner 7。P 中这些用例通过，相关用例和 Owner 源码未改，未见这些用例直接引用两张新表，作为未变路径的历史回归证据。整套程序集、目录和前滚环境已变化，不能据此认定本候选的完整组合也通过。详见 final-not-run.json。
- `front-reuse.json` 核对前端树与 P 一致，相关五份用例与首轮一致。复用首轮 28/28 Vitest，P 的类型检查与 gstack 离线浏览器记录。覆盖缺质量、TECHNICAL_RETRY 同体重试、UNKNOWN 仅查询和恢复后三路独立待接收。使用模拟身份与服务响应，未跑真实前后端联验。
- 原七项检查和 A1–H7 对照见本轮 `RECEIPT.md`。Owner 事务、当前源门、同键恢复、旧入口护栏、权限、子键披露及副本必须分别按实际证据判定。没有另造真实死锁、异序双根交叉、完整后版先到与补链场景。未核实际 PLM 发放、正式用途、真实执行、下游消费与远端采用。
- 原验收编号、九项工程缺口、工单编号及十二条直接下游仍按下文保留。WP05-17 接现场发放，WP08-06、WP08-07、WP08-18 分别接领退料、执行和正式用途，WP08-11 接变更日程。未关闭 #1420，未放行 WP08-05 互斥入口。未操作 PR、Actions、发包、部署或真实迁移。

## 2026-12-12 P 续接结论

**完整正例未通过，WP08-04 暂不具备交付条件。** 下表区分本轮结果与此前记录。完整正例在同键取回原件后达到 xUnit 的 4,500,000 ms 上限。原断言、顺序和超时保持不变，失败后未重跑。原 scope、十一项前置和 WP02-13b、原 AC、写者及十二条直接下游仍见下文。工程映射保留 ENG-BOM-01 四项与 ENG-ROU-01 五项。未更新台账，未关闭目标或 Issue。

本轮从 DEV-1 的 `d1c43fe65b95eb07544e3937880dd14c80c136d7` 合入总控核准的 `origin/main@88b772997fa7231dfd295ae66705ad61f10cf743`（含 #1421），本地合并为 `a2725ae9a2bcbd7dca4ee1ce219f356defec65d2`。本轮仅采用两侧原生迁移、重新生成 Core 审查目录、收录已在本席位的 PostgreSQL 重试用例并更新本报告。Owner 产品实现和完整正例均未额外修改。远端采用、独立复核、部署、真实迁移、下游实收及正式用途仍未验证。

隔离证据目录为 `D:/CP6-test-artifacts/WP08-04/p-20261212T202232Z`。本机 Windows、PostgreSQL 18.6、.NET SDK 10.0.404、Node 20.19.0，测试使用隔离模拟租户与已标记的质量映射、资源证明和技术包提供者。构建锁定本地缓存并禁用构建服务器，候选编译 315 个警告、0 错误。候选测试程序集 SHA-256 为 `17592D192FF2DDFE1E431E9BFE4E9DC05A93CC7DA408D528E9985F3A7529A9EE`，输入及程序集见 `logs/candidate-inputs.json` 和 `logs/assemblies.json`。重试源码与 R2 原件同为 `70E938910A61BB2C1C8E85E6EDD174A68076E0F09E4AE0FA33722D79FB303603`。

### 本轮范围和验收逐项结论

| 卡面要求 | 结论 | 证据及未闭合项 |
| --- | --- | --- |
| 完整 Root 组复核冻结技术、Source、QAP、资源及实际 Purpose | 部分验证 | 配套用例验证原预约、当前许可暂停与整笔拒绝。正例已确认两根均保留 DRAFT，并拒绝与快照不匹配的质量批准。工程撤回的同址物理锁尚未验完。 |
| 有效冻结工单下达并返回准确回执，Start 仍走独立门 | 阻塞 | 正例在丢回包后已按键读取原件，回执内容、独立门及暂停后的再次准入缺少完整结果。DEV、REL 的各自回归不能覆盖此末段。 |
| EXEC、MAT、SUP 独立通知和显示 | 部分验证 | 缺质量零通知及页面模拟显示有证据。成功后是否每路只发一次、是否仍未启动执行，均未验完。正式用途由 WP08-18 接续。 |
| 现场受控技术包回执及按键查询 | 未验完 | 已核对实现。旧副本替换、封止、错槽拒绝和历史查询仍须由原测试验证，实际发放由 WP05-17 接续。 |
| 技术撤回、缺 QAP、旧批准不得激活新快照 | 部分验证 | 缺 QAP 拒绝和快照不匹配有证据。同根多代及工程撤回完整联验待补。 |
| 跨租户、撤权、原件保留、当前披露权和 UNKNOWN | 部分验证 | 配套用例验证拒绝和读门，前端模拟验证 UNKNOWN 只查询。原键查询后的历史读取，以及撤销子键权限后响应是否与不存在时逐字节相同，仍未验完。 |

### 完整下达原步骤

`WorkOrderReleasePostgreSqlTests.cs` 的 SHA-256 为 `F03D366F1394C8995B794B600AD1C5509BDF26BF756F714C53179F71CD06DAEA`。单项清单仅含 `Wp0804_release_recovers_committed_original_and_keeps_execution_separate`。阶段原件见 `logs/positive-checkpoints.log`、`logs/positive-injection.json`、`logs/positive-result.json` 和 `trx/positive.trx`。

| UTC | 本轮确认范围 |
| --- | --- |
| 20:31:53 | 启动单项，监听 127.0.0.1 的 55440，其他测试按组使用独立实例。 |
| 20:37:38、20:43:05 | 完成冻结基线、独立许可与两根工单建单。 |
| 21:05:08 | 完成原生质量政策及目录登记。 |
| 21:27:11 | 已执行资源预检与 Claim。第二根缺质量义务后两根均为 DRAFT，另一快照的质量批准返回 QAP_SOURCE_MISMATCH，缺失快照返回 404。开始注入故障。 |
| 21:30:35、21:39:46 | 隔离 PostgreSQL 记录模拟事务中止。测试已越过提交回包丢失、503 OPERATIONS_OUTCOME_UNKNOWN 和两次尝试断言，并按原键读取提交原件，抵达第 312 行。 |
| 21:47:13 | 测试运行器退出 1，1 项执行、1 项超时失败。TRX 的 1 ms 结果字段不能表示真实用时，启动到退出共 4519.644 秒。 |

第 313–423 行没有后续完成检查点。回执业务字段、同键重放与换键拒绝、三路通知无重复、EXEC 独立最终门、暂停后拒绝、现场副本替换与封止、`source_guard_document` 同址物理锁和工程撤回、子键撤权同体均未取得完整通过证据。没有将已到达的阶段或配套用例算作正例通过。

`trx/operations.trx` 中的 #1420 单基线用例记录初读、对象回调和平台终检授权 662、1815、18 次，共 2495 次，三个阶段 SQL 分别为 24910、77781、90 条，共 102781 条。前轮 R2 单基线为 6334 次授权、121976 条 SQL。21:46:23 的方法栈样本有 `ValidateFinalAsync`、`RequireEngineeringProduct` 和 `RequireFileContent`。采样不足以把超时精确归因于某条 SQL 或断言。下一步由总控按剩余预算拆分处理工程来源重复读取和下达完整正例验收，保留所有最终授权、对象、撤回门和原始单项验证。

### 本轮验收边界

- 生成器使用 CP6_CORE_REVIEW_OUTPUT 导出完整目录，逐对象确认恰好为两侧并集且身份依赖不变。相对主线仅新增本卡 3 个触发器、2 个函数和 1 条迁移。目录 SHA-256 为 `954572AFDD18A313AC43EFC7428100B1FD752B5EA9920FA88D9E261A7B72029A`。移除开关后验证实际采用。
- 配套 6 项覆盖双连接许可暂停、保存点前后原锁次数、本事务写入不能作为准入来源、缺质量义务零通知、跨租户和撤权拒绝、旧行摘要与直接 ACL、读门和种子。重试用例在 MES 和工程基线分别模拟一次与连续两次 40001。两笔事务 ID 不同，前者仅提交一条业务记录，后者返回 503 TECHNICAL_RETRY 且业务记录为零。未单独注入真实死锁。
- 原复核卡七项逐条对应 `REVIEW.md`，自查表及证据见 `RECEIPT.md`。同一工程基线下旧质量批准未能用于另一制造快照，质量策略另验旧审批包拒绝后续内容。同一根多代切换未联验。改载荷重放在 `WorkOrderReleaseOwnerV1.cs:71–80` 有字节比较和冲突拒绝，本轮没有独立下达改载荷或两根交叉并发的动态结果。
- 前端五个规格、所测组件及依赖锁与原候选相同，复用下文 28 项 Vitest 原件，逐文件对照在 `logs/unchanged.json`。本轮 gstack 在离线页面加载实际 Vue 组件及恢复逻辑，模拟身份、权限和服务，核对缺质量拒绝、确认回滚同键同体、未知后仅查询及恢复后的三路待接收和执行待准入。见 `logs/browser-final.log` 和 `logs/browser-final.png`。未进行真实浏览器至后端的端到端集成。
- 交易伙伴动作集合与 WP05-12 的只读断言在本轮主线和候选各失败一次。主线按 `logs/baseline-paths.json` 从 88b772997 导出所需源码并使用同一锁定缓存，单核受限编译关闭分析器，仅运行相同两项。原错误正文及首个源行均相同，见 `logs/baseline-comparison.json`。交易伙伴第 286 行的额外动作来自 20261120162000。WP05-12 第 405 行为多条件断言，新估算迁移需估算草稿和日志均有直接 INSERT。WP05-12 第 338–342、367–368 行直接授予 schema 使用权、表读取和日志 INSERT。若中途没有撤权，这些条件满足本卡迁移第 100–115 行的派生条件，handoffs 和 copy_applications 的 INSERT 也会命中旧断言。两侧未单独导出该角色迁移后的逐表 ACL。同一错误位置不证明授权集合完全相等，未改旧断言。前滚用例另验旧写者、实际直接持有人、成员撤组和 PUBLIC 边界。
- 工作流两侧每侧 13 个文件、52 个 uses 相同。12 个工作流仅手动触发，另 1 个仅匹配版本标签。基线采用总控提供且在本机核对的远端跟踪提交，未发起外部网络、Actions 或 PR 操作。构建和 PostgreSQL 夹具的工作目录保留在本卡隔离路径，未使用真实库。
- 本轮隔离副本使用 `vue-tsc --build --force`，退出 0。实际页面的身份、权限及网络边界仍须真实宿主集成检验。

### 定向结果与未运行项

候选去重后执行 319 项，316 通过、3 失败、无跳过。目录导出和主线对照另列，不计入候选。下表为 trx/ 下的原件。端口取自夹具 ownership.txt，无 PostgreSQL 实例的组标为无。分组 SHA-256、清单、进程及实例停止核对见 logs/final-verified.json。

| TRX | PostgreSQL 端口 | 通过 / 执行 | 失败 | SHA-256 |
| --- | --- | --- | --- | --- |
| catalog.trx | 55442 | 5 / 5 | 0 | F0CCF5EDA2AF1374F5FB1194DB65F43DD83F51C9E713F5EBE5A79F6AF2D46583 |
| release.trx | 55442 | 6 / 6 | 0 | DDAB2EF3116DFBBCA8016CF0A73A680306B55922E3234D1FC2187173FE061DFE |
| positive.trx | 55440 | 0 / 1 | 1 | 54ECDD01BEE10BC9D34F88805BE84D7CDB0733F5A55CE1217787976C5230366F |
| intent.trx | 55444 | 3 / 3 | 0 | C90B46C6246962C94A7D4A4086B16B735761454DD129D11AB815F219D275612D |
| intake-owner.trx | 55444 | 5 / 5 | 0 | 5C866D97A055F5A33368287FCCB7C1328E2CE6E37295F2B4E16F9C038F46F9DA |
| intake-close.trx | 55446 | 1 / 1 | 0 | 3AD80BBFDD9AABBD172A0275064378E3E069706E167A6932061A05E0115B9812 |
| trial.trx | 55444 | 1 / 1 | 0 | 39F72EBC8D7F1D32ADA9374CD367CC7EC5FE69D67E6CC1685F9ADD6A2D791C95 |
| mes.trx | 无 | 54 / 54 | 0 | C146486301497E856F455165D90EA8161D8FC251D40F55F1C57D043F694E147D |
| resource.trx | 55444 | 35 / 35 | 0 | 69D80B331B2CC2BCF6D309D2AB781EED41702F3AD49784F46F18D7387BE1B419 |
| quality-owner.trx | 55442 | 7 / 7 | 0 | AAA06F5EAAF5FD07EFF0E196469FB1947627601C02C1049816544E8CABB36A6C |
| quality-rel.trx | 55444 | 1 / 1 | 0 | 448A46D1F828A82A763C0B41C4090D265EE355A703F688F6010E343FF02A66CB |
| quality-other.trx | 55448 | 22 / 22 | 0 | EDE931ABB015111C10E8ADC391D4C4BB536E35F6816616286C335354BA7815E1 |
| plm-owner.trx | 55444 | 11 / 11 | 0 | 36B89D04AA80CF3980218C96F71B5167BED810A63E27EA4FDC72DD6B4F36114E |
| plm-rel.trx | 55442 | 2 / 2 | 0 | 61F1E938AF3482AFB2F02F5C2FC50675B4F482D05D8DD0DAEA2A067B8E8AA0B8 |
| dev-http.trx | 55446 | 1 / 1 | 0 | 0917FE8FE68E7A162DCC6037E117B2BD0E845748290B734C59559C4B49E111DD |
| operations.trx | 55442 | 10 / 10 | 0 | 5D888C4353C58BE9CDDD2DA2030EAA8A2D68126E8A7E5119FE984DD943F3ABB4 |
| permissions-v3.trx | 无 | 144 / 144 | 0 | 2E0BDD20B620D948C6CEE7D93D9D9E497F7021E92B33848B27D281006F5BFE5C |
| migration.trx | 55444 | 8 / 8 | 0 | A276CEA5AFF0DA3F422104C94C660605CE4DBC5C06A804EA2F48A64F342131D5 |
| legacy.trx | 55444 | 0 / 2 | 2 | 676C9E6997EB57FE2889AA47A5A25CAE5D07FC7CEBE1E868843AC98F4DBEBB2C |
| generate.trx | 55440 | 1 / 1 | 0 | D76FA45EAB57CEE683BB0C48415D6146F7990AB53A463FB4FBF0A742F3520E8B |
| baseline.trx | 55448 | 0 / 2 | 2 | A1E48807D966962A2C170BE06368003F688679996DF579F1D6F7213E3CCB82A0 |

本轮 NOT_RUN 共 4 项。清单和历史 TRX 摘要见 logs/final-not-run.json。受共同授权实现变化影响，旧通过不计为本轮结果。剩余时间不能保证长组完成并安全交接。

- `Wp0803_work_order_adopts_original_intent_and_recovers_lost_commit(purpose: "ENGINEERING")`
- `Wp0803_cp22_simulated_budget_and_work_order_roll_back_and_commit_together`
- `Wp0530_forward_originals_parallel_multilimit_lineage_replay_unknown_retry_and_stop`
- `ReleaseUse_forward_minimal_login_independent_trial_signature_original_retry_and_current_gate`

下文为原交付和历次补证记录。其中“当前”“待重生成”和相关进程描述仅指相应历史轮次。本轮采用上面的目录、验证结果及未验边界。

## 原交付记录

开工基线为 `2baae48a20a7cbddabd60070b81a41238d5f24a2`，DEV-1 分支为 `codex/wp08-04`。直接前置 11 张，递归采用的前置及拆分余卡共 73 张，均为 DONE。远端任务分支和同卡 PR 的开工查询均为空。DEV-2 上的 WP04-08 与本卡的 Owner 和四个指定文件无互斥交集。

原范围、前置绑定及验收由 [WP08-04](../../task-plans/WP08.md#wp08-04) 固定。十一项 `source_refs` 为 [数据库基线](../../08-postgresql-baseline.md)、[实施评估](../../assessments/20261011/implementation-assessment.json)、[MES-WO-01](../../../design-handbook/modules/MES-WO-01.md)、[规划夹具生成工具](../../../../tools/build_planning_fixture_patches.py)、[计划与物料消费](../../../design-handbook/remediation/05-planning-material-mapping.md)、[夹具说明](../../../design-handbook/remediation/assets/planning-fixtures/README.md)、[生成配方](../../../design-handbook/remediation/assets/planning-fixtures/generation-recipe.json)、[夹具补丁](../../../design-handbook/remediation/assets/planning-fixtures/patches.json)、[闭环清单](../../../design-handbook/remediation/assets/planning-fixtures/planning-closure-manifest.json)、[静态验证](../../../design-handbook/remediation/assets/planning-fixtures/validation.json)和[操作验收目录](../../assessments/20261011/catalogs/operations.json)。R1 夹具的 1347 项静态检查及 `NOT_RUN`、`UNPROVEN` 采用口径继续由原件记录。

## 本地实现和验收口径

| 原范围 | 本卡实现及验证入口 |
| --- | --- |
| 对完整 Root 组核冻结技术、Source、QAP、资源和当前 Purpose | 从 WP08-03 原键及固定快照得到每个根的完整工序，核对精确快照、来源委托、原 REL 预约和完整 DEV seal。WP09-02 原目录、原 TaskContext 与当前判定须匹配，WP08-01 的预检、Claim、Scope、资源版本及归属由原门保持。已建单阶段复用原事务参加者和原物理锁。正式用途依赖 WP08-18，当前返回 `REL_REQUIRED_FENCED`。 |
| 下达生成准确准入与原回执，执行独立 | 同交易保存原命令、每根绑定与三路通知。下达回执返回 `RELEASED` 与 `REQUIRES_CURRENT_ADMISSION`。WP08-07 的执行参加入口重核新准入，保留其真实执行登记与最终决定。受控根的旧状态写者由本 Owner 的工单触发器封止。 |
| 控制后继与三个独立状态 | 下达、暂停各自保存原命令及 EXEC、MAT、SUP 待接收项。暂停仅停止新的准入，已发生事实与历史回执继续保留。三路接收、正式后验和迟到事实联验走各自责任卡。 |
| 现场受控技术包副本采用、替换、封止及原键查询 | 现场 WO Owner 读取来源方证明和冻结工序的准确文件版本，按指定副本槽追加应用记录。替换以原应用键比较，并封止上一副本。独立原键查询重查当前工单、包及成员读权。WP05-17 接入真实 PLM 发送和接收原件。 |

原命令、冻结快照、REL、DEV、QAP 和 RES 参加事务的顺序为现有 Main 授权和工单表围栏、命令键、已建单来源及许可、排序后的 WO 根、QAP 目录及政策、排序后的资源根。源头已提交检查在采用前执行，依赖原件在对应的写者锁保护下复核。回滚到保存点时，持锁登记随数据库事务状态退回。事务使用 `ReadCommitted`，授权租约沿用 WP02 已交付协议。SERIALIZATION／死锁重试沿用原命令和同正文，提交回包未知按原键查询。

| 原验收 | 证据定位 |
| --- | --- |
| 有效冻结工单下达，真实执行有自己的最终门 | `Wp0804_release_recovers_committed_original_and_keeps_execution_separate` 走真实工单、QAP 与 RES 准入，比较下达后旧工单状态、真实报工数、独立执行参加以及暂停后的拒绝。 |
| 技术撤回或缺 QAP，整笔拒绝 | 缺 QAP PostgreSQL 用例检查零通知和原建单回执；完整用例覆盖第二根缺口及文档撤回。 |
| 迟到的旧批准不能激活新快照 | 完整用例把已登记质量原件用于同一工程基线的另一准确制造快照，期望 `QAP_SOURCE_MISMATCH`。 |
| 跨租户／当前无权，原件保留并按当前读权披露 | 缺 QAP 用例比较第二租户与不存在的响应；完整用例重核快照、子键、下达原件和现场副本撤权后的隐藏响应。 |
| 提交结果未知，按原键恢复 | 完整用例注入事务回滚与提交确认丢失，按原键恢复既有回执并拒绝以换键再次下达。前端组件用例保留同一请求直到匹配回执。 |

## 旧入口和共用文件

| 文件 | 追加范围与回归 |
| --- | --- |
| `WorkOrderService.Intake.cs`、`WorkOrderService.Owner.cs` | 复用 WP08-03 原件读取及归属核验，增加已建单的同事务准入。旧 Issue 的既有流程保留，为已加入受控下达的根映射专用触发器拒绝。WP08-03 及旧 MES 生命周期用例复验。 |
| `ExecutionIntentService.cs`、`MainOwnerOperationJournalV1.cs` | 新增 `CREATED` 的最终参加及提交来源读取。旧原键、`PENDING`、关闭及旧日志查询沿原协议。 |
| `ReleaseReservationContract.cs`、`ReleaseReservationService.cs`、`ReleaseReservationStore.cs`、`DeviationClaimService.cs` | 已建单分支在原锁上读取精确 REL 预约和原 DEV Claim，旧参加者继续用 PENDING 分支。 |
| `ResourceWriteGateV1.Admission.cs`、`ResourceWriteGateV1.Requirements.cs`、`OperationsAccessV1.ResourceControl.cs` | 让具名下达帧参加既有 RES 的 NEW_ADOPTION，跨组资源按同一物理地址获取。旧排程和执行参数仍由已交付入口验证。 |
| `QualityPolicyOwnerV1.Mapping.cs` | 开放具名工单质量准备的已建单分支，MQA 的既有登记和最终采用继续传入原缺省模式。 |
| `WorkOrderController.cs`、`Program.cs`、`MesPermissionSeed.cs`、`OwnerPermissionRoutes.cs`、`MesPermissionSeedTests.cs` | 追加具名 API、DI 及逐租户动作登记。专用种子探针验证幂等且无角色直授。动态事务判权按动词与路由模板登记，原测试断言保留。 |
| `RequirePermissionAttribute.cs`、`MesPermissionAttributeTests.cs` | 工单下达的五个 GET 声明普通 `query` 动作，主动选择 404 同体。原权限过滤器的既有 403 和 Space 审计行为继续走原分支。独立探针比较固定 404 JSON 与缓存标头。 |
| `ExecutionIntakePanel.vue` | 原建单结果显示后挂接受控下达面板，原建单正文、状态码与旧入口维持现有合同。 |

### 旧写者台账

| 旧入口 | 准确写入范围与本卡约束 |
| --- | --- |
| `WorkOrderService.CreateAsync`、`UpdateAsync`、`DeleteAsync`、`ExpandFromOrderAsync` | 原手工、订单展开、编辑和删除继续走自己的对象 Scope、关联约束和原建单围栏。已冻结头、物料、工序及原建单日志受 WP08-03 保护。 |
| `WorkOrderService.IssueAsync`、`CancelAsync` | 原下达可更新尚未登记受控下达的工单状态，保留原 `issue` 权限和关联检查。登记了 `Main.Mes.WorkOrderRelease.Root.v1` 后，旧状态写入由 `mes_work_order_current_admission` 阻止。旧取消仍先核原工单及活动出库关联。 |
| `ProductionResultService` 的 `start`、`suspend`、`resume`、`complete` 及原报工 | 旧状态、时间及数量写入沿用原动作和报工事务。受控根的 `T_WorkOrder.Status` 变更受同一 PostgreSQL 围栏，独立执行采用由 WP08-07 接续。 |
| `QualityInspectionService` 原检验提交 | 旧检验及工单检验状态保留原校验。写到受控根的旧 `Status` 变更受同一 PostgreSQL 围栏，正式检验、入库与生产联验归原责任卡。 |

前滚测试覆盖受限旧写者与原数据兼容。旧报工和原检验状态用候选 MES 受影响组复验。 [WP08-03 原写者运行态列](../WP08-03/DELIVERY.md#运行态列)

## 原 AC 接续

改挂原件来自 [WP08-03 原 AC](../WP08-03/AC.md) 与 [WP08-17 原 AC](../WP08-17/DELIVERY.md#原-ac-逐条出口)。本表描述本卡的验证点和未闭合的完整场景。

| 目标及原编号 | 本卡检查和后续责任 |
| --- | --- |
| ENG-BOM-01 `AC-PLM-FB01-027` | 下达确认冻结工序和现行资格，准确的工具规格、实例和双工序实际验证由 WP05-21、WP10-36 接续。正式后验由 WP05-42、WP08-18 接续。 |
| ENG-BOM-01 `AC-CFG-015` | 固定 BOM 组成、许可、Site 和预约份额，按原来源拒绝缺失或失效许可。正式生产及实际领料接续 WP08-18、WP08-06。 |
| ENG-BOM-01 `AC-PLM-FB01-014` | MATCH、无许可的建单与原预约变更分别走真实 Owner 检查。正式用途或独立用途申请接续 WP05-42。 |
| ENG-BOM-01 `AC-PLM-FB01-015` | 原回执保留且新下达受当前许可控制。真实消费及历史采用并列接续 WP05-35、WP05-36。 |
| ENG-ROU-01 `AC-PLM-FB01-027` | 固定工序发生及资源资格，准确分开规格与实例。双工序场景接续 WP05-21，现场实例接续 WP10-36，正式后验接续 WP05-42。 |
| ENG-ROU-01 `AC-CFG-015` | 固定 ROU 及现场，许可和逐工序份额在下达复核。当前独立执行与正式用途接续 WP08-07、WP08-18。 |
| ENG-ROU-01 `AC-PLM-FB01-014` | 技术匹配与取得许可分别检查，许可缺失拒绝创建或下达。正式用途接续 WP05-42。 |
| ENG-ROU-01 `AC-PLM-FB01-015` | 原工序、许可和下达回执保留，新准入受当前头控制。实际消费与目标采用接续 WP05-35、WP05-36。 |
| ENG-ROU-01 `AC-PLM-PG03-M015` | 保留试制的准确用途；后续销售依独立裁决，由 WP05-42、WP08-18 接续。 |
| WO-AC-018 | 资源 Claim 重核原 Site、工序及许可窗口，变更日程接续 WP08-11。 |
| WO-AC-027 | Resource ReferenceCheck 无完整 Claim 时拒绝新下达。 |
| WO-AC-028 | 使用 NEW_ADOPTION 预检及执行 Owner 参加帧；正式采用接续 WP08-18。 |
| WO-AC-029 | 快照、Site、日期、用途和资源原件按值比较。全量计划变化接续 WP08-11。 |
| WO-AC-030 | 工序集合及所有必要 Claim 完整才提交。实际候选多工序及 UNKNOWN 责任由 WP08-18 联验。 |
| WO-AC-031 | 持久化回执与分路通知，原键恢复。三路重投和下游实收分别由 WP08-07、WP08-06、WP08-18 接续。 |
| WO-AC-032 | 下达保留执行待准入状态。首次投入、实际消费与出入库由 WP08-07、WP08-18 接续。 |
| WO-AC-033 | 采用 WP08-01 原工作中心及资源资格，工序执行所用的当前证据由 WP08-07 接续。 |
| WO-AC-034 | 外协专业授权、实际供应者和资源条件由 WP08-18、WP05-42 接续。 |
| WO-AC-035 | 暂停保护新准入，范围取消和恢复需 WP08-18 联验执行与原取消义务。 |
| WO-AC-036 | 暂停只建立新准入围栏，真实子作业及安全处置由 WP08-07、WP08-18 接续。 |
| WO-AC-037 | 新准入重读 REL、DEV，不延用原成功。重新启用和实际份额验证由 WP08-18 接续。 |
| WO-AC-038 | 固定制造快照，日程与资源变更由 WP08-11 接续。 |
| WO-AC-041 | 运行工作身份与下达命令分开，真实子执行防重由 WP08-07 接续。 |
| WO-AC-042 | 下达按冻结 Root Scope，子批预算与重叠保护由 WP08-07 接续。 |
| WO-AC-048 | 已提交回执和原键保留，真实 MAY_EXECUTE 绑定及恢复由 WP08-07、WP08-18 接续。 |
| WO-AC-077 | 本卡使用当前事务授权租约，后台持有人续办、过期与复活由 WP08-18、WP14-08 接续。 |
| WO-AC-082 | RES 当前不成立时阻新准入。有效运行停机证据及实际执行由 WP08-07、WP08-18 接续。 |
| 原文 17.1 下达任务 | 本地核对下达 Owner 及原键，后续真实接线依下表。 |

## 下游与剩余出口

| 直接依赖边 | 实际采用及联验 |
| --- | --- |
| WP05-07 | 从工单准确快照、工序资格和原结果核双角色工具文档与影响。 |
| WP05-17 | 连接真实发放和当前撤回、现场副本原应用及封止；纸本去向按 WP05-17 的独立承接处理。 |
| WP05-23 | 试制申请绑定准确用途、原意图、真实根及下达回执，联合取消与恢复。 |
| WP05-27 | ECN 逐对象从历史与当前实际适用结果核采用，闭合相关影响。 |
| WP05-36 | 逐目标核真实下达、现场与后继代次，保历史及当前受阻的各自证据。 |
| WP08-06 | 接 MAT 通知、准确义务与材料数量，不由下达直接构造库存成功。 |
| WP08-07 | 接 EXEC 的实际执行资格、工序、预算、报告、计量和有效运行事实，保持最终执行门。 |
| WP08-11 | 真实日程、换机六阶段、资源重新判定和原结果。 |
| WP08-18 | 接 WP05-42 后验 Purpose、正式 DEV 多限制与 REL，联合实际生产、Source、QAP 和资源。 |
| WP14-05 | 制造追加料、真实报工、质量入库及领料闭环。 |
| WP14-08 | 生产语义的撤权、未知提交、迟到及完整恢复。 |
| WP14-09 | PostgreSQL 真实租户旧写者兼容、前滚及获准后的回退和写者切换。 |

来自动作原件的 CP22 份额继续随已提交 WP08-03 快照可查。真实 PLAN 来源与份额当前门由 WP06-11 提供。带 CP22 原份额的工单在当前来源尚不可核时停在 `WORK_ORDER_SOURCE_CURRENT_REQUIRED`。 [WP08-03 的 CP22 剩余出口](../WP08-03/DELIVERY.md#原-ac-和后续依赖)

## 验证原件

本地验证目录为 `D:/CP6-test-artifacts/WP08-04/exec-20261212T023909Z`。实际环境为 Windows、PostgreSQL 18.6、.NET SDK 10.0.404 及 Node.js 20.19.0。验证脚本限定 DEV-1 端口，隔离 PostgreSQL、临时输出和编译产物位于本卡 `work/`。生产部署、真实数据库迁移和 PrimaryWriter 按授权卡另行验证。

执行期间 `main` 经 #1418 合入 WP04-08，远端核对为 `9f319e59903d361be5b2deeace95817fb7e6deb1`。两卡路径交集只有 `IdentityDirectoryCoreCatalogV1.json`，证据见 `logs/remote-overlap.json`。本候选按派工基线生成并验证目录。合入最新 `main` 后须以两组 Core 迁移重新生成和验证该目录。

交付前使用派工指定的注册表复核了五项互斥资源，未发现活动席位交集。DEV-1 保持本任务登记，其余两个席位在复核时空闲。登记及远端主线见 `logs/seat-delivery-summary.json`。

| 定向验证 | 当前证据 |
| --- | --- |
| 首个已建单预约探针红转绿 | `wp0804-red.trx` 得到 `EXECUTION_INTENT_NOT_PENDING`，SHA-256 `E9761E0591949E6C5DD7F5E48BFD6E618C8C6554BCF8BD72E166822549B7D766`。`wp0804-green.trx` 通过 1 项，SHA-256 `DD12CEF98E7C9F876F039893925F4DE9D42C8DA4EEE0F4A860473426152502AC`。 |
| 前端五个受影响规格文件 | 28/28 通过，`logs/front-vitest.json` SHA-256 `B0DE8B93BAADFC63F0395A07F86E7AA7E4292D86E59513BB581282067137FF5C`，`vue-tsc --build --force` 退出 0。 |
| Core 审查目录 | 生成探针 `Reviewed_catalog_matches_packaged_migrations` 通过。候选目录 SHA-256 `18FBDA629B2A9FEE046A4AAE3C9466EEA7D86DC1ECF67A6A90932A59C9BF5319`。`final-catalog.trx` 5/5 通过，SHA-256 `A5C36D9AD81252C73F9CBFC984406221C367C6555AA6FBC58451AC2463A17F33`。 |
| 权限反射与种子 | `final-permissions-v3.trx` 146/146 通过，SHA-256 `4DAB22163F7F9DFFF0317F7EB78BA610E1A91F316CEA777C0480F0C826DE284F`。现有 Space SQLite 并发种子用例未纳入 PostgreSQL 验收筛选。 |
| WP08-17 原执行意图回归 | `final-intent.trx` 3/3 通过，SHA-256 `EEFDBD2652A41B0278B703C97BEAA65DD66F09B3F5BC07EBF956723494F48445`。 |
| WP08-03 建单回归 | `final-intake.trx` 9/9 通过，SHA-256 `7A6479D92DA46981826A615C5B8BCC0F44D6D7BECC255F08A1AC3DD2BDDC429D`。 |
| PLM 许可、预约与偏离占用 | `final-plm.trx` 17/17 通过，SHA-256 `ACC8271051549C394864D1BA9A47774C198E71AB8E8D2EFEEA548BDDFCF95205`。 |
| WP08-04 前滚、当前准入锁与缺质量义务 | `final-new-guards.trx` 3/3 通过，SHA-256 `F3DCFD71CD6731F0C7FBECFFA8E0CA8FA2DC926C2A3845E0484AB9D8D842E229`。 |
| 既有工单与 `ProductionResult*` | `final-mes.trx` 54/54 通过，SHA-256 `E15C332E5C131A2356D0F4C49ED97038B0755071403B59A671542A3F9F445881`。 |
| WP09-02 QAP 与质量策略 | `final-quality.trx` 30/30 通过，SHA-256 `5AD176E9F10E22D716157CA9802D08FFB07D7C638E9A227215B261DBC9DF6DEF`。旧封闭 HTTP 合同的候选原件与主线原件 SHA-256 相等。 |
| WP08-01/02 资源门和资源事实 | `final-resource.trx` 35/35 通过，SHA-256 `6C4BA97C189E46D0E58ACABEB87F07EEBAF744DB0FE3B78028DF554E237FB5AD`。旧资源接口同一无效请求的规范化响应与派工基线 SHA-256 相等。 |
| PostgreSQL 迁移回归 | `final-migration.trx` 8 通过、2 失败，SHA-256 `A661EABBCE665E052FB8A66DF7740A7B857A81A15AFB1CDC04A656BD3ED09DFD`。两项失败的测试名、正文和首个堆栈位置与派工基线一致，逐项证据见 `logs/migration-baseline-fingerprints.json`。设备 Owner 前滚用例通过。 |
| 完整下达夹具定向检查 | `wp0804-effects.trx` 中完整场景的审批人缺项目读权，改用原签署夹具已有的独立项目成员。`wp0804-native-next.trx` 在 QAP 提交前报 `REL_OUTSIDE_WINDOW`，SHA-256 `51629149CF29292A663F7DB4FAB76B7509ED7BF28BCC2399E4C1948EF5C00847`。最终用例使用明确的隔离许可时窗与固定资源时钟。 |
| QAP 质量原件键红态 | `final-new-positive.trx` 中，旧准备接口返回单独的上下文摘要，读取方以已持久化的整份决定摘要查找，得到 `WORK_ORDER_QUALITY_OBLIGATION_REQUIRED`。SHA-256 `FB7318F397FA4BACD141EF8EA59FC8E40953AE71CC46EC1638E6B98035B6F549`。准备接口改用 QAP 存储实际返回的原件键，探针校验该键可命中完整原件且等于其正文摘要。 |
| QAP 原件键修订后回归 | `final-quality-context-recheck.trx` 的 `NONE`、`EXEMPT` 两项全部通过，SHA-256 `2B5A2A88E4A2280DCA55C3E893758DA8C24CA735204111CC78C107A1B25A44ED`。 |
| 完整下达验收 | 修订后的 `final-new-positive-v2` 已按 `--list-tests` 预检启动。隔离 PostgreSQL 在 07:51:33 UTC 记录了写通知前的 `40001` 故障注入，见 `logs/final-new-positive-v2-rollback-observed.txt`。以 `WP08-04-最终验证结果齐备.json` 中 `final-new-positive-v2-Test.done.json` 的计数与 TRX 摘要判定运行结果。 |

基线定向重放 4 项，2 通过、2 失败。`wp0804-baseline-compare.trx` SHA-256 为 `C70AB72334AE8551B73CC01C4A3786DAEDF304EB440B5ECA8BDAFFEDBFE95585`。

| 基线用例 | 观察结果 |
| --- | --- |
| `Wp0512_upgrade_preserves_old_baseline_and_business_login_delegates_distinct_targets_without_issuing_permits` | `AssertSourcesReadOnly` 第 405 行，`Assert.True` 得到 `False`。 |
| `Business_partner_identity_forward_migration_observes_existing_rows_once_without_role_grants` | 第 286 行，实际动作集合比旧预期多 `command-result.audit.read`。 |
| `QualityFinal_old_closed_policy_entry_rejects_extra_mapping_before_writing` | 400 `QAP_COMMAND_INVALID`，零持久效果。固定响应原件 SHA-256 `5EEE155A1A36977F60FAC53A8FC8597D7964DEF690FFEB90928CE42B318054A4`。 |
| `Wp0801_postgres_unregistered_legacy_http_rejects_unknown_field_and_accepts_original_shape` | 额外字段 400，原对象不变。原形状重放成功。去除请求追踪字段后的拒绝体 SHA-256 `70796C702EC5E6CD98EADAE325A99DCC2BC72DB767B4ED0FF221197C048A579C`。 |

## A 至 H 自查及探针

`WorkOrderReleasePostgreSqlTests.cs` 沿用既有 PostgreSQL 夹具登记已提交工程、REL 预约、QAP 政策和资源 Claim。隔离夹具的 QAP 来源映射、专业资格与现场技术包标为模拟。产品入口对缺失或重复的专业提供者保持关闭。

| 项 | 检查位置与证据 |
| --- | --- |
| A1 | `WorkOrderReleaseOwnerV1.Visible` 使用普通工单 Scope 和统一隐藏响应。跨租户、同租户无权限、原件撤权分别取自缺 QAP 与完整下达 PostgreSQL 用例的固定 404 正文比较。 |
| A2 | `WorkOrderReleaseOwnerV1.OriginalAsync` 先核根对象，`DiscloseOriginal` 复核组内工单、QAP、RES 的读权。技术副本和暂停原键各有独立查询。完整下达用例比较不存在快照、工序 Claim、原键及撤权回执。 |
| A3 | 查询和原件恢复使用 `OperationsOwnerV1` 的 `Mes/query`，各方来源通过 `SourceAsync`。`HoldCurrentExecutionAsync` 同时要求 `Mes/start` 当前权限。 |
| A4 | `OwnerPermissionRoutes.cs` 只追加 `(HTTP 动词, 路由模板)`；反射及权限种子作为候选独立组。 |
| B1 | 原 Release API 单独登记。`WorkOrderService.Owner.IssueAsync` 仍走旧参数和流程。本次 PostgreSQL 触发器只封止持有下达绑定的工单，前滚探针核对原受限写者。 |
| B2 | 旧 DTO 保持字节合同。既有 `QualityFinal_old_closed_policy_entry_rejects_extra_mapping_before_writing` 和 `Wp0801_postgres_unregistered_legacy_http_rejects_unknown_field_and_accepts_original_shape` 在基线与候选重放。 |
| B3 | 受控工单的旧状态更新映射 `WORK_ORDER_CURRENT_ADMISSION_REQUIRED`，范围依据为独立执行门与 WP08-03 旧写者护栏。未登记分支由前滚、原 intake 与 MES 生命周期用例检查。 |
| C1 | `WorkOrderReleaseIdentityV1` 统一构造 Snapshot 与工序标识。服务用 `Guid` 比较，前端复用 `sameWorkOrderId`。 |
| C2 | API 的 `Guid`/`:guid` 与工单原入口一致，业务摘要沿用 `EngineeringProductValuesV1.ValidDigest`。 |
| C3 | `workOrderReleaseRecovery.spec.ts` 的“大写原键按 UUID 值匹配”及旧入口 JSON 大写 UUID 重放。 |
| D1 | 前滚 `Wp0804_forward_keeps_old_rows_and_derives_original_direct_grants` 验证清理默认授权和直接 ACL 派生。 |
| D2 | 同用例验证仅有旧工单写权的角色无新 schema 访问。新表采用原工单权限和原日志权限交集。 |
| D3 | 同用例验证 PUBLIC、纯成员直授为零，组成员行级访问、跨租户阻止及撤组失权。 |
| D4 | 同用例对迁移前后的两份旧工单执行相同规范化字节摘要比较。Migration `Down` 拒绝执行反向迁移。 |
| E1 | `workOrderReleaseRecovery.ts` 将原操作键、完整请求和 `identityStamp` 放在原工单快照的 session slot。身份不符时移除此记录。 |
| E2 | `WorkOrderReleasePanel.spec.ts` 通过真实按钮路径验证确认回滚后的同键同体、放弃后改稿换键，以及未知结果调用原键查询。 |
| E3 | `WorkOrderReleasePanel.capture` 每个响应检查请求序号、认证、原根和快照。组件用例先换工单再释放迟到响应，验证丢弃。 |
| E4 | 匹配成功、首次请求确定拒绝和确认回滚后的放弃共用 `clearReleaseDraft`；读取时换身份删除原记录。切换工单、卸载或变更权限作废在途请求；未决记录按原工单保存。 |
| E5 | 组件以 i18n 错误码映射确定拒绝和业务下一步，确认回滚给出原键重试，未确定结果保留原键。“缺 QAP”是决定前拒绝。 |
| E6 | 下表逐项说明比较字段、缺字段处理和用例。 |
| F1 | `ReleaseAsync` 在 `OperationsOwnerV1.ExecuteAsync` 的根事务中保存回执及三路通知。各参加者留在本地事务，缺 QAP 探针检查原建单及下达写集。 |
| F2 | 完整下达 PostgreSQL 用例用非查询拦截器注入 `40001`，下一次提交后注入丢失回包，同键找回原件并检查无重复三路通知。 |
| F3 | 完整下达 PostgreSQL 用例发起两个完整根的请求，第二根缺质量原件，核对两根仍可读为待下达。 |
| G1 | 本报告“下游与剩余出口”覆盖台账任务定义的 12 条直接边，ENG-BOM-01/ENG-ROU-01 的九个改挂缺口逐项映射。 |
| G2 | WorkOrder Release 直接使用已交付的建单、REL／DEV、QAP 和 RES Owner 入口。独立真实业务动作走各后继卡。 |
| H1 | `Wp0804_created_root_holds_original_reservation_and_rechecks_withdrawal` 排除保存点自写，并让另一连接的许可暂停与先取得准入的事务竞争。完整下达用例增加真实受控文档撤回与当前工程准入等待的观察。 |
| H2 | `Wp0804_missing_quality_obligation_leaves_no_release_binding_or_handoff` 对比外租户与不存在响应。完整下达用例逐字节比较已提交回执、技术复制回执、快照与工序子键在撤权及不存在时的响应。`Work_order_release_read_without_query_uses_the_same_not_found_body` 另外检查入口权限过滤器。 |
| H3 | `Wp0804_created_root_holds_original_reservation_and_rechecks_withdrawal` 用原 `WorkOrderAdmissionTrace` 统计执行意图实际 `FOR UPDATE`。准入与确认合计一次，保存点回滚后一次。 |
| H4 | 完整下达用例让两个副本槽都处于版本 1，用第一槽原操作键覆盖第二槽，断言 `WORK_ORDER_TECHNICAL_COPY_CHANGED`。 |
| H5 | 完整下达用例从原快照和原工序构造专业原件定位，原原件的错误快照被拒，正确快照取得 QAP、Claim、下达及原键恢复。跨代真实完成结果由 WP08-18、WP05-36 接续。 |
| H6 | 缺 QAP、两根完整组、切换快照、下达和执行分离、提交未知同键恢复都在新增探针。实际投料、生产与经济量守恒是 WP08-06、WP08-07、WP08-18 的下游口径。 |
| H7 | N/A，本卡为 CODE 卡。 |

原生探针见 [已建单预约与同锁恢复](../../../../CP6.Tests/Mes/WorkOrderReleasePostgreSqlTests.cs#L20)、[缺质量义务与跨租户](../../../../CP6.Tests/Mes/WorkOrderReleasePostgreSqlTests.cs#L100)、[完整下达与原键恢复](../../../../CP6.Tests/Mes/WorkOrderReleasePostgreSqlTests.cs#L211)、[前滚和直接授权](../../../../CP6.Tests/Mes/WorkOrderReleaseMigrationPostgreSqlTests.cs#L13)、[入口隐藏正文](../../../../CP6.Tests/MesPermissionAttributeTests.cs#L22)和[逐租户种子](../../../../CP6.Tests/MesPermissionSeedTests.cs#L162)。

| 回执字段 | 缺字段处理 | 探针 |
| --- | --- | --- |
| `operationId` | 两侧用 `Object.hasOwn`，要求有效 UUID，再按值比较。 | 两侧同缺和大写原键。 |
| `roots` | 两侧要求自有、非空数组，长度相等且每个根恰有一条匹配。 | 原根数量不同与重复根。 |
| `rootId`、`snapshotId` | 两侧用 `Object.hasOwn`，要求有效 UUID，再按值比较。 | 逐字段单侧缺失与两侧同缺。 |
| `snapshotDigest` | 两侧要求自有摘要，按规范摘要原文比较。 | 缺摘要的组件原键响应保留草稿。 |
| `lifecycle`、恢复 `state` | 两者都要求自有字段，回执生命周期须为 `RELEASED`，恢复外层须为 `COMMITTED`。 | 恢复用例只接受匹配的已提交完整回执。 |
| 恢复外层 `rootId`、`operationId`、`receipt` | 三者都要求自有字段，原根与原键按 UUID 值比较，内层回执逐项匹配。 | `workOrderReleaseRecovery.spec.ts` 验证外层字段缺失和仅从原型继承时均保留原请求。 |

## 正例补证

原 `final-new-positive-v2` 没有写出完成摘要或 TRX。停止后的隔离 PostgreSQL 证实，07:51:33 UTC 注入 `40001` 后，同键重试于 07:55:16 UTC 提交一份下达及三路通知，08:22:33 UTC 提交暂停及另三路通知，08:35:36 UTC 提交第二代副本。旧运行缺少完整的测试终态证据。

在旧数据库中，受控文档仍是 `AVAILABLE`。08:39:25 UTC 的 PostgreSQL 日志显示，取消的语句在等待更新 `cp6_platform_admin_guard_v1.root`，随后 PostgreSQL 快速关闭。原末段撤回探针使用任意被持有事务阻塞的查询判定成功，在平台授权锁处即可满足条件，无法证明到达文档锁。REL 参加者为当前事务启用原生工程来源围栏，补证夹具以独立连接核对撤回触发器实际使用的 `cp6_engineering_baseline_v1.source_guard_document` 上的物理锁、等待者及持有者，随后调用原撤回入口。保留 `40001`、已提交后丢回包和原有业务断言，测试附阶段记录和有界等待。

续做证据目录为 `D:/CP6-test-artifacts/WP08-04/exec-resume-20261212T091222Z`。旧运行时间线见 `logs/v2-committed-timeline.log`，取消和关闭记录见 `logs/v2-injection-and-shutdown.masked.log`。续做使用 `df837e701d33ed924fc2bcacd594410937eaf865` 编译并预检两组。正例和其余五项分别从 55440 和 55444 启动隔离 PostgreSQL，两组均设了单测上限和任务级看门进程。

| 续做组 | 结果与 TRX |
| --- | --- |
| WorkOrderRelease 配套探针 | 5/5 通过。覆盖原预约当前准入、保存点、撤权、缺质量义务、隔离前滚及权限。 `workorder-release-r2.trx` SHA-256 `3C8784F4AF889E84C7EE23B91D00E4D675B4380A9E89B1C32005374480843E4E`。 |
| 完整下达正例 | 续做时限中止。10:45:39 UTC 进入故障注入阶段，未得到完整断言结果。 `positive-r2.trx` 为中止原件，执行计数为 0，SHA-256 `03969EF612C071458B7374EE6DE971015B053E477730CC5FFA399B42C8FA7C90`。 |

限时监控先抓取 `logs/positive-r2-Stop-104545-40264.stack`，再停止本卡测试。已复核无本卡遗留 PostgreSQL 或 .NET 测试进程，也无席位端口监听。完整正例仍缺通过 TRX。恢复时保留原有故障注入和业务断言，在现有 DEV-1 分支单独为该用例预留充分运行时间，再核其原生回执及精确物理撤回锁。

## 2026-12-14 方案 A 验收登记

WP08-04 在 Draft PR #1436 中登记卡级 DONE，仅核销下列已验证部分。R5 产品候选为 `9d3b84e3a121a69e86ebb8c8d27cfd71b8c18916`，树 `3c880a8793099fa8e9fd934a6d18da63af9bcb98`。本次同步已核实的 `main@db5500174dfcc44c8248631fbbe778159e1a42e5`，合并净差为一份 Linux 席位文档与两项席位工具。实际远端采用待同一 PR 合入后核实，台账登记为 `PENDING_MERGE`。MES-WO-01、原验收整项和公开修订场景继续按责任卡关闭。 [Draft PR #1436](https://github.com/GTX537/CP6/pull/1436)

### 核销证据

依据 `D:/CP6-test-artifacts/WP08-04/split-verify-20261213T173604Z/RECEIPT.md` 第 5A 节及逐项对应表。最新独立复核 `D:/CP6-test-artifacts/WP08-04/f1-verify-r5-20261214T030732Z/RECEIPT.md` 为 PASS_WITH_NITS。紧凑 JSON 在两种响应路径下的字节边界一致。仅解析路径按重建的紧凑 UTF-8 计量，原文空白和转义写法已丢失。

| 原范围 | 本次登记的实证 |
| --- | --- |
| 完整 Root 组当前门 | 原预约与当前许可、冻结技术、QAP 和资源 Claim 实际参加。缺第二根 QAP 时整组回滚，另有保存点重取锁、工程文档同址锁及真实撤回拒绝。隔离业务源和专业证据按夹具范围。 |
| 下达、回执及独立执行 | 唯一提交、准确原回执、下达无生产实绩、独立 EXEC 门及异号暂停后阻新执行。保留适用 DEV／REL 当前检查及正式用途、未接入 CP22 的受限行为。 |
| 控制与现场副本 | 下达及异号暂停的 EXEC／MAT／SUP 分路待收件、控制原件可查。现场包准确匹配、两槽错配拒绝、应用、替换、封止及撤权隐藏通过。 |
| 否定、恢复与旧入口 | 缺 QAP、另一根旧质量原件错配、技术撤回、跨租户及撤权同体、40001、提交丢回包、同键原体恢复、换键及改载荷拒绝。旧入口、权限和隔离前滚按 5A 的 release、intake、catalog、permissions-v3、旧写者和角色原件核销。 |
| B1／F1 | R5 原始 F1 1/1，独立 14/14，补充 24/24，合同 3/3，自补 22/22，合同矩阵 112/112，正式 Vitest 67/67，vue-tsc 通过。503 同键重试后确定拒绝恢复改稿，未知、矛盾回包、超限及撤权保持原键。独立 Chrome 字节边界 12/12，常规 16/16，独立行为 10/10。 |

PostgreSQL 完整正例采用 `0a391feefcb093556ee67f34924a2a1d6d9dd070` 的 `D:/CP6-test-artifacts/WP08-04/positive-final-20261214T004412Z/trx/positive-local.trx`，1/1 通过，18 个检查点，TRX SHA-256 为 `E48D747DFC0CCF5DF3A58612E232B2E7EBD3CB86E696C8AAC4691F3313E99F88`。R5 独立复核证明原 462 个核验对象只有面板及规格两个非后端运行输入不同。同步主线亦不改该输入。目录生成 1/1、catalog 5/5、permissions-v3 146/146、原键隐藏 404 同体 1/1 沿独立回执。台账工作未编译、未重跑产品测试。

### 原 AC 局部核销与余项

以上文原表第 193–220 行在 F1 产品候选中的行号、拆卡复核第 5A 节实证及本表界定核销。表中每行仅登记已验证的局部结果。

| 原表行／原 AC | 已验证部分 | 未闭合出口 |
| --- | --- | --- |
| 193、197 · BOM／ROU AC-PLM-FB01-027 | 冻结 BOM 和准确工序发生进入真实下达的 QAP／资源门，资源夹具核对工作中心和机器组合。 | 工具规格、实例、双工序与正式后验归 WP05-21、WP10-36、WP05-42、WP08-18。 |
| 194、198 · BOM／ROU AC-CFG-015 | 冻结组成、路由、Site、许可和逐工序份额。当前暂停门拒绝新采用。 | 正式用途、实际执行及领料分别由 WP08-07、WP08-18、WP08-06 接续。 |
| 195、199 · BOM／ROU AC-PLM-FB01-014 | 缺预约拒建单、原预约校验和许可暂停拒准入。 | 准确技术 MATCH 且无已签 REL 的真实建单拒绝归 B3，正式用途归 WP05-42。 |
| 196、200 · BOM／ROU AC-PLM-FB01-015 | 保留原工序、许可和回执，同键防重，新决定重核来源及许可，撤回后拒绝新下达。 | 真实消费与采用由 WP05-35、WP05-36 接续。 |
| 201 · ROU AC-PLM-PG03-M015 | 使用准确 TRIAL 用途通过隔离下达。 | 后续销售裁决归 WP05-42、WP08-18。 |
| 202 · WO-AC-018 | 冻结 Site、工序与资源窗口，定向资源组核条件变化。 | 日程变更归 WP08-11。 |
| 203、206 · WO-AC-027／030 | 全组合法 Claim 采用，跨根缺 QAP 整笔不写，定向资源组核准确路线和组合。 | 缺必要 Claim 的 WO Owner 实际负例归 B5，实际多工序、UNKNOWN 和份额联验归 WP08-18。 |
| 204、205 · WO-AC-028／029 | 当前 ACTIVE 资源预检和 Claim，下达锁定准确快照、Site、资格、用途和资源。 | 正式采用与实际资源日程分别由 WP08-18、WP08-11 接续。 |
| 207、208 · WO-AC-031／032 | 提交丢回包按原键恢复、三路防重，保留 Draft 与独立 EXEC。 | B2 保留同号暂停，重投实收及首次投入和消费归 WP08-07、WP08-06、WP08-18。 |
| 209、210 · WO-AC-033／034 | 复用 WP08-01 资源预检、精确工序和通用资源条件。 | 执行所需证据及实际外协供应者归 WP08-07、WP08-18、WP05-42。 |
| 211、212 · WO-AC-035／036 | 异号暂停保留原件、阻新 EXEC，并持久化三路待接收状态。 | 同号行为归 B2，取消范围、恢复及真实子作业归 WP08-07、WP08-18。 |
| 213、214 · WO-AC-037／038 | 当前 REL、DEV 门与原件保留，冻结头、旧图和制造快照准确。 | 恢复份额与最终决定归 WP08-18，日程和资源变化归 WP08-11。 |
| 215、216、217 · WO-AC-041／042／048 | 下达与执行身份分离，固定 Root Scope，缺义务整笔拒绝并保留原回执恢复。 | WP08-07 接真实子执行身份、预算与防重，WP08-18 联验 MAY_EXECUTE。 |
| 218、219 · WO-AC-077／082 | 事务重试、终点授权、资源条件及当前 RES 准入门。 | 持有人续办、过期、实际停机和有效执行归 WP08-07、WP08-18、WP14-08。 |
| 220 · 原文 17.1 | 下达 Owner、持久状态、原回执与原键，B1 已修。 | B2–B5 及原下游实际采用。 |

WP08-04b 只登记 PLANNED，前置为 WP08-04，余项如下。B1 已在 WP08-04 的 F1 核销。

1. B2 核实同 OperationId 的下达与暂停。允许时写入、原键恢复、重放和三路通知须按下达或暂停区分，并证实暂停围栏。拒绝时须在写决定前给出业务错误且零暂停效果。异号暂停及当前权披露原下达回执继续验证。
2. B3 在 BOM 和 ROU 分别构造准确 MATCH、无当前已签 REL 的场景，实走建单 Owner，证实拒绝且零工单、零冻结原件、零下达与执行效果。保留合法许可及准确预约对照。
3. B4 补同根多代批准迟到的可达时序，证明旧批准无法激活后继快照或准入，原件仍按当前权披露。若不可达，逐入口证明建单、快照持久化、技术后继及 QAP 的约束，同时给出可达后继路径证据。
4. B5 构造技术与资源引用匹配但缺必要 Claim 的实际 WO Owner 拒绝，证明零 Root 绑定及零三路效果。实际多工序 UNKNOWN 和份额仍由 WP08-18 联验。

上述原 12 条依赖边保留，台账按拆卡规则展开严格前置，所有下游继续等待 WP08-04b。真实 PLM 发放、生产执行、实际消费、CP22 来源与份额、正式后验、外部部署和真实库迁移继续按原表承接。

### 工时、登记与历史

原卡台账此前没有 `card_execution`。依据独立拆卡复核第 5A 节采用原执行 56,328 秒，L 卡预算 28,800 秒，强制拆卡线 43,200 秒。超原卡上限的 27,528 秒记入缓冲。按 WP03-19b 先例，WP08-04b 从父卡继承的额度为 0 秒，另获批缓冲预算 14,400 秒。F1 的核定 4,004.568 秒计入该预算，剩余 10,395.432 秒，B2–B5 未开工。

| F1 执行段 | 计入秒数 |
| --- | ---: |
| 首轮 | 1,331.491 |
| R1 | 823.000 |
| R2 | 577.052 |
| R3 | 339.110 |
| R4 | 542.594 |
| R5 | 391.321 |

各段依据 `D:/CP6-test-artifacts/WP08-04/WP08-04-LEDGER-CARD-20261214.md`、首轮及 R1–R5 派工目录的启动与结束记录。R1 后台正例句柄等待、正例运行、独立复核和台账工作不计。台账本次增加实际 60,332.568 秒，其中缓冲已使用新增 31,532.568 秒。子卡尚未使用的获批额度单独保留。

各原件仍在 `D:/CP6-test-artifacts/WP08-04/`。拆卡复核 FAIL 见 `split-verify-20261213T173604Z/RECEIPT.md`。F1 首轮、R1、R2、R3、R4 的独立 FAIL 分别见 `f1-verify-20261214T001952Z`、`f1-verify-r1-20261214T011513Z`、`f1-verify-r2-20261214T020748Z`、`f1-verify-r3-20261214T022924Z`、`f1-verify-r4-20261214T025044Z` 内的 `RECEIPT.md`。R5 执行回执在 `f1-r5-20261214T025932Z/RECEIPT.md`。先前超时和两项主线同指纹迁移失败按原件保留。
