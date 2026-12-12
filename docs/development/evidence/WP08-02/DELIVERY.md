# WP08-02 资源运行停机事实、冲突与时间线

Main 线 DEV-1，执行人 CP6-EXEC，任务分支 `codex/wp08-02`。开工基线 `80db5a88e9640f0aaaeb47e695c328d8161a3012`，基线树 `96507bf45e52d39fc49ccf5fde4aa4da9e3b03e7`。S01-02、S01-05、S02-00、WP02-10、WP02-13、拆分余卡 WP02-13b 与 WP08-01 均为 DONE，登记的远端交付提交都是基线祖先。任务基线的 MES-RES-01 没有改挂至本卡的缺口。

[原卡](../../task-plans/WP08.md#wp08-02) · [WP08-01 已采用资源门](../WP08-01/DELIVERY.md) · [MES-RES-01 原验收逐项映射](AC-CROSSWALK.md)

卡定义来源依次核对 PostgreSQL 基线、实施评估、MES-RES-01 手册、计划与生产材料消费 R1、运营原验收目录。本卡使用 PostgreSQL 可序列化切点。材料及运营边沿已登记的原 Owner 继续采用准确版本和结果。[PostgreSQL 基线](../../08-postgresql-baseline.md) · [实施评估](../../assessments/20261011/implementation-assessment.json) · [MES-RES-01](../../../design-handbook/modules/MES-RES-01.md) · [计划与生产材料消费 R1](../../../design-handbook/remediation/05-planning-material-mapping.md) · [运营目录](../../assessments/20261011/catalogs/operations.json)

## 范围与验收

| 原范围或验收 | 交付边界 |
| --- | --- |
| Stage A 同事务保存 Evidence、Intent、Actor | 原命令与受理谱系取锁后冻结请求和认证原件，分别持久化 Evidence 和 Intent。同键同体返回原收件或终态，同键异体拒绝。收件后返回 202 和原键。 |
| Stage B 全资源、前驱和原 Actor 当前权 | Main 原生 PostgreSQL UoW 在同一可序列化快照重核原 Actor 的认证、动作和披露，以及 WP08-01 的设备、工作中心、当前效力与归属。稳定资源根按 WP08-01 的物理锁协议取锁。后继逐个比较记录头、有效头、决定和时间线。 |
| 运行、停机与来源矛盾 | 人工运行和停机、结束、内容／时间更正、撤回及完整冲突组处置使用独立 HTTP 动作。记录头、有效头、待核候选与冲突组可独立观察。旧事实、旧事件、原观察及回执保留。 |
| 原 Intent 恢复只产生一个决定 | 业务写、冲突、失效、时间线、终态回执及意图终态随同一事务提交。后台重试复用原记录，原键结果以当前范围披露。 |
| 202 或 PENDING 的语义 | READY 仅有收件。PENDING 业务决定保留证据和候选，有效头维持原值或为空。界面只在 APPLIED 时确认事实。 |
| Stage A 后撤权、跨租户与未知提交 | 后台以冻结的原 Actor 重新认证并检查当前动作，无商业效果时只登记技术重试。跨租户请求、撤权后的读取与缺失返回同体。确认中止用原键重试，回包丢失从原键查回。 |

事实、冲突、时间线和失效原件位于 `cp6_resource_fact_v1`。来源绑定位于同一 Owner schema，租户、来源、具体设备及原 Actor 全部匹配后才接纳。来源稳定版本与运输键分别保存，本次用明确标记的隔离模拟来源验证后版先到、缺前驱、恢复以及人工结束后的来源语义分歧。设备接入方的外部传输和独立授权仍需真实采用。新表使用已交付的可信租户映射，授权仅从原 Owner 台账和资源效力原件的直接 ACL 及 schema USAGE 派生。迁移新增本 Owner 的表和保护触发器，逐租户增加事实动作目录。Core 审查目录保留已有对象。

设备页面提供当前有权的记录头、有效时段、候选和冲突，并连接登记、结束、原键续办及整组处置。当前显示和原键在换身份或页面失效时作废。浏览器跨刷新只保存身份戳及原键，正文只保留在当前页面供已确认回滚的同体重试。状态观察沿用原状态枚举。工单、人员及文件引用保存在原件中，普通事实视图只披露事实字段。相应引用的独立授权随下游采用。时间线可作为后续输入。正式分窗、时间计量、OEE 发布和历史应用采用按下游合同接续。

## 共用路径与写者

| 文件 | 改动理由及旧入口验证 |
| --- | --- |
| `OperationsOwnerV1.cs` 与 `OperationsOwnerV1.ResourceFacts.cs` | 把单一快照与原会话重核接入本卡的限定调用。沿用 Main 认证根、原 Actor 当前授权和最终复核。其他入口沿用其原事务参数及 Actor。 |
| `ResourceGateStoreV1.cs` 与 `ResourceWriteGateV1.Facts.cs` | 从 WP08-01 的同一资源门采用已提交的资源版本及归属。新快照模式仅供事实调用，既有 WP08-01 读写与资源锁继续复测。 |
| `MachineController.cs`、`MesPermissionAttributeTests.cs` | 注册独立事实 URL 和精确的 HTTP 动词与路由模板，测试既有启用、状态、停机和资料入口。 |
| `Program.cs`、`MesPermissionSeed.cs` | 注入实际事实 Owner 和登记逐租户动作目录。新动作由当前角色配置显式授予，检查权限反射和种子。 |
| `IntegrationEventRetryWorker.cs` | 在既有队列完成当前处理后用独立租户 scope 续办事实，旧投递的跟踪状态不进入新事务。 |
| `MachineListView.vue` | 从有事实读权的设备打开事实面板。原设备创建、资料修订和停机入口分别保留原页面动作并执行既有规格。 |

旧设备状态／停机继续写旧状态及停机记录。本卡时间线由新事实 Owner 写入，旧运行、空白时间或旧状态推断没有进入新有效时间线。WP14-09 负责真实数据、旧写者兼容、回退及独立授权的切换。WP08-12 负责正式 OEE 的规则、切点和同一槽的唯一应用。

## 下游和剩余出口

| 台账边 | 后续实际采用或验证 |
| --- | --- |
| WP08-07 | 用原运行和停机事实、授权及切点构造真实执行 Basis，串联工序报工原件及预算。 |
| WP08-12 | 读取有效时段、候选争议、时间线与失效原件，验收完整知识切点、历史解释、准确分窗、争议交集、净运行并集及发布。 |
| WP13-14 | 以运行时来源和版本为输入，验收运营时间窗、分页、权限裁剪和 61 字段看板的完整 cut。 |
| WP14-05 | 真实制造追加料、报工、质量入库及领料链，逐 Owner 回读实际原键与决定。 |
| WP14-08 | 真实来源适配和证据解析、跨域撤权、技术迟到、原意图封闭与恢复，以及应用历史和原结果披露。 |
| WP14-09 | 真实旧写者兼容、旧数据摘要、前滚与回退演练及获准后的单写者切换。 |

知识历史、正式 OEE 贡献、生产采集身份、文件和导出完整合同以及真实环境演练保持待对应责任卡验收。[205 项原验收和修订映射](AC-CROSSWALK.md)

## 本地验证与自查

证据根 `D:/CP6-test-artifacts/WP08-02/exec-20261212T0010Z`。 [A–H 执行自查与红态对照](SELF-CHECK.md)

Windows、PostgreSQL 18 隔离实例、.NET SDK 10.0.404。最终 Release 构建 0 错误、97 条警告。测试预检通过后执行，PG 监听取 55440–55451 内的空闲端口，HTTP 夹具固定在 55452–55464。

| 最终组 | 通过／执行 | 失败 | TRX SHA-256 |
| --- | ---: | ---: | --- |
| 新增事实／原键／冲突与迁移 ACL | 15／15 | 0 | `A5B9E33EB39B241EABC8AE0B88F0133C5E5B194273EAFC1564FD5D6885D878A2` |
| WP08-01 资源门 | 18／18 | 0 | `1E2CA4A82DC49515B5769BA66271894CBE4720D7561A4520A58FA7BC9D48278C` |
| 旧设备、工作中心和设备创建 | 51／52 | 1 | `892912482740EB2FDC66D994A9266E55010B29599A7FD2C17AD4A094488C0424` |
| 资源来源、能力、归属及工程提供者 | 45／45 | 0 | `3595B851958A7CDA182FE0443601F9E37A2FB8BE1AE59A2BD8BDFAD87A4C7D76` |
| 相关历史迁移 | 0／2 | 2 | `81DD91CB8E0EFCABC6E5DE1A2AF4DCC9ACB0D0894606C7F7E660FAFA6A3F5C98` |
| Core 审查目录及依赖 | 5／5 | 0 | `CD80621C862F7B6745D677FEEAEFA85E6757A539670BE3CDF3BDDF4638E0F051` |
| 权限反射与种子 | 97／97 | 0 | `2099112F02968002959DEA847B724414B98DBEE604BBA78C0D8CFB017AEA14AD` |
| 旧设备监控与租户冻结 | 2／2 | 0 | `796D576AB3BE9C71FD0867655201EB40270607BC00E9AE75ED42C9F32CFAFE96` |

后端合计 233／236 通过，3 项与主线同指纹。前端 Vitest 32／32 通过，报告 SHA-256 `D8E9A47EC7E60E81A4A50866AE600FDD6CA10D7ECEB4C5CCED7DD02985733060`，`vue-tsc --build --force` 退出 0。锁文件与已安装项目逐版本核对一致。

Core 目录生成只追加一项本卡迁移和 11 个自有表触发器。生成目录 SHA-256 `D3679B4A1DA82678EF7165C811B9F99C124C2FF24F535267A8393F98E01AD159`。身份依赖目录与主线 SHA-256 相同。

### 主线对照

| 用例 | 候选与基线相同的指纹 | 基线 TRX SHA-256 |
| --- | --- | --- |
| `Machine_owner_forward_migration_adds_missing_catalog_without_granting_existing_tenants` | 负载／夹具顺序相关。两侧同一 52 项组合清单均为 51 项通过，旧约束 `department_mappings_object_kind_check` 在 `MachineOwnerPostgreSqlTests.cs:156` 报 PostgreSQL 23514。独立复核中候选与基线分别隔离单跑均为 1／1 通过。 | 组合 `4B3CD3A36D4AA142B7E98A3265D40F4747340AC017136DB1EBE758A17C9D60D0`，隔离单跑 `E18111A5ECAA31E068B01A80D75D1773ECB45D115E09FF02058FE1C17A04C1A8` |
| `Wp0512_upgrade_preserves_old_baseline_and_business_login_delegates_distinct_targets_without_issuing_permits` | 受限历史登录的来源只读断言失败，`Wp0512EngineeringFreezePostgreSqlTests.cs:405`。 | `03B0B2ACE82E7BB51ED25B87FFC9ACADC5081F38C10457C197EEA6168C5A3BA8` |
| `Business_partner_identity_forward_migration_observes_existing_rows_once_without_role_grants` | 历史预期目录与实际 `command-result.audit.read` 首项不同，`BusinessPartnerIdentityPostgreSqlTests.cs:286`。 | 同一历史迁移组 |

旧设备资料的未知字段请求，在固定主线和候选程序上都返回 400，移除诊断 traceId 后的正文 SHA-256 同为 `70796C702EC5E6CD98EADAE325A99DCC2BC72DB767B4ED0FF221197C048A579C`。两侧均接受相同旧形态。比对错误正文、异常、实际测试文件和行号，三个失败均属于主线已有范围。

设备 23514 组合失败的剩余出口交主线健康台账，核对旧约束与共用夹具顺序。独立复核的候选隔离单跑 TRX SHA-256 为 `C0F25C0D5F8E2C0B3C6A8DE16AB58BAB80693A0D6FADBC2EAB87B193F08775E5`。

在最终规格复核中补齐原状态观察枚举，并使普通视图保留事实字段、隐藏需单独授权的引用。修正所涉新增后端组单独重跑。既有资源门、旧入口、历史迁移、目录、权限反射、种子和前端输入保持原验证来源。

## 本地交接

原席位仍登记为 DEV-1 的 WP08-02，分支保留供总控复核。开工与交付复核时，资源 Owner 和四个互斥文件在其他席位均无交集。已回收本卡构建目录、隔离测试源码及 PostgreSQL 数据目录，席位端口监听为零。TRX、生成目录、比对原件、自查和本地提交清单保存在证据根。真实数据库迁移和环境采用按下游卡单列。

## R1 独立复核返工

独立复核的 BLOCKER-1 来自 `ExecuteAsync` 中库存／RMA 和工程 Owner 的旧重试。两条分支先递归，递归调用省略了 `resourceFactSnapshot` 和 `resourceFactSession`，非法组合越过校验。现在进入重试分派前即拒绝非 `Machine` 事实快照，以及缺少快照、只读或带委托的事实会话，统一返回 `AUTHORITY_FENCE_UNAVAILABLE`／503。合法组合走 `Machine` 入口。

新增两条定向用例。库存写启用事实快照，工程写提供事实会话且未启用事实快照。在 `babf1ef1` 产品代码上，两条均到达测试安装的事务内探针，收到 `LEGACY_RETRY_REACHED_FENCE`／409，与预期 503 不符。红态的代码来源、用例清单和原始断言保存在下述证据目录。

修复后两条均在事实组通过，确认非法组合在重试前返回 `AUTHORITY_FENCE_UNAVAILABLE`／503。

NIT-1 按归档原件补写 TC-123 与 TC-126。WP14-08 接续两台设备的撤回、待核与授权恢复，以及人工撤权后迟到证据的受限接入。[验收映射](AC-CROSSWALK.md)

设备 23514 组合失败沿用上表独立复核归因，由主线健康台账跟进。旧重试调用没有传入 `serializableFinanceWrite` 或 `serializablePurchaseReceipt`，后续共用 Owner 审查可单独核对现有调用组合和历史意图。

R1 证据根为 `D:/CP6-test-artifacts/WP08-02/exec-r1-20261212T0157Z/`。PostgreSQL 使用 DEV-1 固定端口 `55440–55451`，HTTP 使用 `55452–55464`。各绿态组执行前核对独立复核清单，事实组另纳入本轮两条回归。

| 验证 | 通过／总数 | 失败 | 跳过 | TRX 文件与 SHA-256 |
| --- | ---: | ---: | ---: | --- |
| 原代码上的两条拒绝用例 | 0／2 | 2（预期） | 0 | `red.trx` · `58573E8B5BB8FF013B491F1BA80288C0C1C8648E89AEBDE9D466EFC6693E5FA4` |
| 候选 `ResourceFactPostgresTests`（含两条回归） | 17／17 | 0 | 0 | `facts.trx` · `1ABDB314BE768BB182E1F9ED8DA9564E4CAEE43D1992BA2EAB32EA266AF7899E` |
| 候选 `OperationsOwner` 独立复核同组 | 3／3 | 0 | 0 | `operations.trx` · `CA4FAE2ECA9E4144C93587569D99B065F760A84F83FA361E3204AD44FB8E203B` |
| 候选 WP08-01 资源门 | 18／18 | 0 | 0 | `wp0801.trx` · `2CBDC439A9117C55B01CBBD22E4A1E7F2E2FA9310FFA8227C0D8E170C0ADBE37` |

候选构建成功，三个定向组各执行一次，合计 38／38。原始 TRX、清单预检及完成标志分别位于证据根的 `trx/`、`logs/*-List.done.json`、`logs/r1-Green.done.json`。R1 自查位于同一证据根的 `SELF-CHECK.md`，原卡自查的探针差异与验证来源仍见仓内自查表。

R1 构建输出和四组隔离 PostgreSQL 数据目录已回收，DEV-1 端口监听为零。DEV-1 继续登记 WP08-02，供总控复核。清理记录见 `logs/cleanup.done.json`。

## PR 与总控复核

- 产品候选与本台账拟纳入 [Draft PR #1417](https://github.com/GTX537/CP6/pull/1417)；当前远端主线尚未采用本候选。
- 首轮独立复核结论为 **FAIL**，原回执为 `D:/CP6-test-artifacts/WP08-02/coord-verify-20261212T012634Z/RECEIPT.md`，该结论保留。BLOCKER-1 为旧重试在新增参数校验前递归；R1 前移校验并补充两条红转绿回归，总控确认关闭。NIT-1 对 TC-123、TC-126 分写原场景、本轮证据及 WP14-08 剩余出口，总控确认关闭。
- 总控 R1 小返工复核：`D:/CP6-test-artifacts/WP08-02/R1-COORD-REVIEW-20261212.md`，最终结论 **PASS（经 R1）**。首轮独立复核后端 167/169、前端 10/10；两项历史失败与主线同指纹，设备迁移两侧隔离单跑均通过。

| 复核证据 | 通过／总数 | TRX SHA-256 |
| --- | ---: | --- |
| 首轮独立复核事实组 | 15／15 | `F8586B7CDBCAB5CF5E3489450D252D58B086DF246D4D33FDBB612F4020FF20AD` |
| 首轮独立复核 OperationsOwner 组 | 3／3 | `64C7231E7D2D038BD2A5F5A6FAD8E977317BF414F82B5410492DE7FC22A5FCA4` |
| R1 事实组 | 17／17 | `1ABDB314BE768BB182E1F9ED8DA9564E4CAEE43D1992BA2EAB32EA266AF7899E` |
| R1 OperationsOwner 组 | 3／3 | `CA4FAE2ECA9E4144C93587569D99B065F760A84F83FA361E3204AD44FB8E203B` |
| R1 WP08-01 资源门 | 18／18 | `2CBDC439A9117C55B01CBBD22E4A1E7F2E2FA9310FFA8227C0D8E170C0ADBE37` |

R1 的红态和绿态 TRX 位于 `D:/CP6-test-artifacts/WP08-02/exec-r1-20261212T0157Z/trx/`；首轮独立复核 TRX 位于其回执同目录的 `trx/`。两轮组数不相加作为独立用例总数。
