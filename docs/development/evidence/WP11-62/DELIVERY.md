# WP11-62 应收权威来源目录和历史 Cut

Main 线 DEV-2，执行 CP6-EXEC。2026-12-06 20:41:31 UTC 领取，停模线 23:41:31 UTC。开工时 #1387 已合入，管理器拒绝卡面旧基线，复核后以 `aabd9c9f7c65809d9f1ea2ecf09d35f394d18653`、树 `6144868757ea24abb57594c327c7e5c0744982fa` 领取。两树间只有 MAIN-HEALTH-06 测试变更，与本卡互斥资源无交集。WP02-10、WP02-13（含 WP02-13b）、WP11-04、WP11-14 均为 DONE。

[原任务范围](../../task-plans/WP11.md#wp11-62) · [FIN-AR-01](../../../design-handbook/modules/FIN-AR-01.md) · [财务更正合同](../../../design-handbook/remediation/04-finance-correction-contracts.md) · [商业夹具版本](../../../design-handbook/remediation/assets/commercial-fixtures/current-v1-adoption.md) · [GL 来源交接](../WP11-14/DELIVERY.md#原-ac-和剩余出口)

## 实现不变量

- 原事实、来源证明及吸收关系使用账套、原件身份、精确版本和摘要。只追加，不用单号、旧状态、未结金额推导历史事实。
- publication、原事实、吸收关系和专用 GL 来源参加同一个 PostgreSQL 事务。按租户共用写门，回滚一并撤销。重复发布比较相同原键的整个规范批次，未知提交按原键恢复。
- 每个 Cut 使用同一 PostgreSQL 快照，分别按会计有效日和记录知识水位筛选。后到事实保原有效日与实际记录水位，固定的旧 Cut 不改变。
- 原 Owner 独立核证各事实流、历史范围和旧写者水位。覆盖缺失、旧表变更未核证、吸收或前驱缺失时返回 UNKNOWN。完整核证之后，无符合事实才能返回 EMPTY。
- 所有来源读取先核当前身份、租户、账套和完整字段读权，失权和不存在统一使用原来的隐藏形状。GL 继续按 WP11-14 的原 Envelope 校验精确来源和政策，保留旧入口原合同。
- 旧发票、明细、收款与核销由 PostgreSQL 触发器覆盖写入路径，只登记发现的旧变化与准确标识，不生成 D13/D14/D25/D17。无真实所有者证据的历史仍为 LEGACY_UNPROVEN。旧账龄和勾稽继续提供既有用途。

## 范围、验收与调用合同

| 原卡条目 | 候选证据 |
| --- | --- |
| D13／D14／D25／D17 当前与历史原事实、独立效果、吸收和完整 frontier | `ArSourceReader.ReadInUowAsync` 返回原字节与五字段 Ref、精确原币与本币、有效日、记录时间、提交序列及商业依据。吸收带原输入版本和精确占用量，逆向保原事实和反向金额，缺前驱或跨客户／币种的关系不给部分合计。用例 `WP1162_complete_cut_preserves_obligation_independent_effects_and_absorption`。 |
| 原子发布、不可变事实和准确旧资料映射 | `PublishInUowAsync` 在外层事务插入封闭批次，由 PostgreSQL 把写门、事实、关系和 D27 来源一次投影。已登记原键同体返回原结果，异体由当前读门后拒绝。发票头、明细、收款和核销的旧 SQL 写者由延迟触发器纳入，存原主键、变更前后摘要和水位。回滚、重试、回包丢失与迁移摘要均有定向用例。 |
| Credit／FX 的当前和历史 Cut，缺证 UNKNOWN | `IArSourceReader` 供同库消费，按当前主体、环境、租户、法人、账套和模式绑定作用域。取 `AsOf` 与 `KnowledgeCut` 两条独立边界，原样保留 `CommitSequence` 供原 Cut 重读。调用方必须把需要严格同库一致的其他 Owner 读取放在同实例、同连接和同一 PostgreSQL Repeatable Read／Serializable 事务。 |
| 正例：同 Cut 原义务、独立 effect 与相互吸收 | 原义务、收款、核销、贷项、D13 独立余额事件和吸收关系共同读取。例中同时验证高精度金额、未来有效日排除、逆向事实与原事实同时保留。 |
| 正例：经完整 writer／source 核证的空集合 | 每个账套的证书固定四条原事实流、四张旧表各自的原 Owner 核证及旧水位，证据体 Scope／日期／历史边界和摘要逐项匹配。只有证书完整且该 Cut 无事实返回 `EMPTY`。 |
| 反例：空表或仅当前未结／当前 Posted | 新表为空、少任何流、存量有未经核证的行版本，或前驱缺失均给 `UNKNOWN`。测试先使用空新表，再用当前 Posted／Reversed 的真实旧发票行验证；只有带准确摘要的原映射能补齐缺口。 |
| GL 接衔 | Finance AR 在不变的 `IGlSourceOriginalOwnerV1` 中按精确来源键、行、版本、事件、政策读取已发布的 D27 和腿依据。GL 原服务沿用其 Envelope、业务核心防重、政策与期间门。试验中真实 GL 接收已登记的模拟专业原件，双运输收据引用同一事件；撤销当前专用主体原件读权后，待核与原键读取走同一隐藏合同。 |

### 出口与状态

- `IArSourceReader.ReadInUowAsync` 接收可信调用方当前主体、五元 Scope、账套会计日 `AsOf`、可选 UTC `KnowledgeCut` 和整数 `CommitSequence`。首次捕获取该原生快照内的水位，重读取保留整组 Cut。当前授权不足或 Scope 不存在统一 `404 NOT_FOUND_OR_NOT_VISIBLE`。完整且有事实为 `KNOWN`，完整且无事实为 `EMPTY`。`UNKNOWN` 的空数组没有余额含义，调用方使用原因与原 Cut 诊断，不能填零或合并部分结果。账套时区换算由业务调用方先确定会计日。
- `PublishInUowAsync` 和 `ReadPublicationInUowAsync` 是 Main Owner 内部参加者。写者在同一事务完成业务写集后发布，提交由外层执行。原键为租户／账套／publication UUID。已确认 PostgreSQL `40001` 整笔按原键重试；提交回包未知查原键，原正文保持不变。相同原键正文冲突在确认当前读权后才返回 `409 AR_SOURCE_PUBLICATION_CONFLICT`。
- 跨域调用使用原始出处和依赖 Ref，`D13_OBLIGATION` 保商业原件与到期日，独立效果和部分吸收保原币／本币的精确十进制。当前 C# 参加者接收 `Guid` 和 `decimal` 值；跨服务或页面适配由消费卡采用其冻结 wire 编码。现有 Credit、FX、AR API、页面、账龄与勾稽调用形状沿用。
- `certificates` 与 `legacy_mappings` 仅由有权原件维护角色添加。映射按旧表、准确 UUID 和 UTC 规范化行摘要登记，原账套映射、非本 Scope、有证明的无业务效果分开保留。一个旧表的未经核证变更可保守使相同租户的现有证书失效，因为旧表缺账套键。当前生产例证与专用服务授权由后续 Owner 和 WP14 核定；工件仅使用明确标记的隔离模拟数据。
- PostgreSQL 新表按原表直接 ACL 与原 schema USAGE 授权。完整目录需要全部 AR 原业务表直接读权，发布还需共同 Owner 原操作写权。专用数据库登录沿用可信租户目录，普通共享 Core 调用以可信租户上下文、原表 ACL 和复合键隔离。普通运行角色不能发证、改源历史或直接写投影。

## 原 AC 与后续出口

原 FIN-AR 79 项验收按 `AC-REGISTER_R2.md` 和 catalog 登记。本卡证据是来源端口层，业务端到端验收仍由下列卡完成。 [原 AC 目录](../../assessments/20261011/catalogs/commercial-finance.json#L54470)

| 原 AC | 本卡交付部分 | 剩余验收及路径 |
| --- | --- | --- |
| AC05-01、02、03、05、06 | 按双 Cut 排除未来有效事实、纳较晚才已知的历史前驱或贷项，保正反原事实，旧链不明给 UNKNOWN；逐币种、账套和独立关系保真。 | WP11-26 → WP11-34 用同一真实 GL 快照完成账龄桶、清算分轴与原业务金额例证。WP11-46 采用 FX 历史敞口和独立汇率及负贷项。 |
| AC05-04、07；AC-R1-18、19 | 供给固定 AR 原生快照、角色门与端口范围；撤权后空／未证／原件均隐藏。 | WP11-26 → WP11-34 实现 GL-only 全外连接、导出重鉴权和向量诊断。 |
| AC01-01～06；AC02-01～06；AC-R1-02、17、20 | 原义务 Ref、商业来源与状态隔离可供计费和交付消费；验证 GL 原核心别名。 | WP04-22、WP10-21 和 WP11-26 完成真实 DEL／OUT／计费选择、原票和 Claim，WP11-27 完成最终应用。 |
| AC03-01～08；AC-R1-11～16；AC-R2-06～10 | 独立已发布 D27 和精确 Envelope 消费，别名不新增 GL 事件。原 publication 事务含二次写失败、原键恢复用例。 | WP11-26 → WP11-27 完成正式来源生产和原票据；WP11-16／17 交付实际 GL 结果；其他 AR 写者逐卡采用并证明原 65 项等业务写集。 |
| AC04-01～12；AC-R1-01、03～10；AC-R2-01～05 | D25、D14、D13 独立原数据约束及无主证时持续 UNKNOWN。 | WP11-26 → WP11-28／29／30／31 完成真实资金、独立 OA、清算、并发多款多票与反核销／补偿。 |
| AC06-01～10 | 可读 D17 及对原义务的依赖、记录知识边界与精确反向关系。 | WP11-26 → WP11-32／33 完成真实退货、CREDIT／INV、独立退款、容量与关闭。 |

### 任务定义的直接依赖边

| 下游 | 接续内容 |
| --- | --- |
| WP04-22 | 采用 AR 完整目录核对履约及其原 Scope。 [依赖](../../task-definitions.json#L6756) |
| WP10-21 | 接当前财务轴和准确原引用，下游补 DEL/H26/H27 实际接入与恢复页。 [依赖](../../task-definitions.json#L18866) |
| WP11-06 | 与 WP11-05 的信用政策与身份登记共同采用原义务、effect、吸收和 frontier。信用敞口恒等式、Sales 与预留全集由 WP11-06 完成。 [依赖](../../task-definitions.json#L21874) |
| WP11-26 | 原计费义务与经核证旧资料，后续业务 Apply 同事务发布；经 WP11-27～34 扩展收入、收款、核销、贷项、反向、退款和报告。 [依赖](../../task-definitions.json#L23461) |
| WP14-06 | 用实际 Owner 产物证明财务闭环与跨域原结果。 [依赖](../../task-definitions.json#L31169) |
| WP14-08 | 验证跨域撤权、未知提交及迟到事实恢复链。 [依赖](../../task-definitions.json#L31791) |
| WP14-09 | 经独立授权演练旧写者和历史核证、实库前滚、运行绑定及切回。 [依赖](../../task-definitions.json#L32201) |

## 主线对照

| 对照项目 | 基线及候选差异 |
| --- | --- |
| 基础迁移红测 | 固定主线缺 AR 来源事实表，定向用例在新目录存在性断言处失败；候选同用例通过。前滚前后旧发票、明细、收款、核销以同一排序计算摘要并验证相等。 |
| 旧入口 | `ArInvoiceController`、`ReceiptController`、AR 业务服务和 Vue 无请求或返回代码差异。原数据库写入仅增加同事务的提交时旧资料登记，保持原状态、原键和既有核销行为。 |
| GL 共用入口 | `GlSourceApplication` 仅让已登记来源的首次收件在进入待核前经过来源原读门。已存收件的同体重放及异体冲突继续校验原收件的披露权；接口、原封闭 wire、业务防重和期间门沿用。 |
| DI 与历史迁移测试 | `Program.cs` 将两个接口绑定同一 scoped Owner，对现有 API 入口无增删。WP11-14 目录测试锁定历史目标，逐对象投影加固定历史双摘要，最新完整目录由 Core Catalog 守卫比较。 |
| Core 审查目录 | 使用 PostgreSQL 18 的仓内生成器，以对比基线的迁移、函数、触发器及其 ACL 为验收。依赖目录保留原字节。 |

### 旧写者进入范围

| 原表 | 纳入的旧入口 |
| --- | --- |
| `Fin_ArInvoice`、`Fin_ArInvoiceLine` | 应收草稿、税冻结调用、过账、销售出货、销售退货贷项和发票红冲。发票被核销或解核销时的投影修改也进入同一门。 |
| `Fin_ArSettlement` | 核销增加、收款撤销时的旧核销删除，以及精确主键的维护 DML。 |
| `Fin_Receipt` | 收款与预收、核销更新已用额、收款撤销。 |
| 四张原表的 SQL writer | INSERT／UPDATE／DELETE 用延迟行触发器在提交时与原写一次提交。TRUNCATE 在原行移除前登记原摘要。旧键跨租户移动分别登记删除与增加，发证沿共同水位核对所有未映射版本。迁移开始前的旧原账由证书逐项核查，不写 AR 业务事实。 |

## 交付自查

| 检查 | 证据或适用范围 |
| --- | --- |
| A1 | `ArSourceReader.cs:232`、`:253` 共用隐藏错误。 `ArSourcePostgreSqlTests.cs:153` 用当前菜单、字段、跨租户和实际缺失 Scope 比对序列化响应字节。 |
| A2 | `ArSourceReader.cs:190` 原 publication 查询先读门。同体重放与异体冲突在 `:142` 使用同一门，撤权用例比较实际原键和缺键。 |
| A3 | Cut、publication 与 GL 人类读复用 `ArSourceReader.cs:253` 的普通读判定，GL 服务须有准确账套的专用读权。 `ArSourcePostgreSqlTests.cs:153`、`:261` 覆盖菜单停用、字段撤权和专用主体撤权。 |
| A4 | 无新增 HTTP 路由或反射豁免。既有 `GlJournalPermissionAttributeTests` 与权限反射组仍运行。 |
| B1 | `20261206205000_ArSourcePublicationV1.cs:292` 只在写集内追加旧变化登记，旧入口继续原服务流程。 `ArSourceMigrationPostgreSqlTests.cs:96` 前滚、回滚、旧写 DML 验证原行为及原摘要。 |
| B2 | 无旧请求 DTO、模型绑定、控制器改动，旧接口行为由原 AR 测试回归。 |
| B3 | 新作用仅为本卡要求的旧 writer 登记及 GL 待核前当前披露门。 `GlSourceApplication.cs:33` 至 `:40` 保留已存收件原路径；本报告「主线对照」记录差异。 |
| C1 | `ArSourceReader.cs:13`、`:312` 和迁移的 `uuid` 复合键按值比较，旧行按原表 UUID 和准确摘要匹配。 |
| C2 | AR 新端口使用进程内 Guid；GL 外部仍采用 `GlSourceContractV1` 已交付的小写 D 形与封闭 Envelope。 |
| C3 | `GlSourceApplicationPostgreSqlTests.WP1114_closed_wire_rejects_unknown_events_duplicate_fields_and_non_exact_amounts` 的非规范运输 ID 反例属于 GL 回归选择器。 |
| D1 | `20261206205000_ArSourcePublicationV1.cs:301` 清除继承自默认权限的具名直授，`:337` 起由旧表直接 grantee 和 schema USAGE 派生。 `ArSourceMigrationPostgreSqlTests.cs:16` 探针验证无原 schema USAGE 无发布权限。 |
| D2 | 同探针验证单个旧原表权限无法进入完整目录，全部原业务表读权才读事实，证书／映射不能由普通角色添加。 |
| D3 | 同探针检查 PUBLIC 和纯成员 schema／表／函数直接授权数为 0；真实 SET ROLE 执行一次写和读，撤组后失权。 |
| D4 | `ArSourceMigrationPostgreSqlTests.cs:96` 以同一算法比较前滚前后四张旧表。迁移 `:366` 只前滚。 |
| E1 | 不适用。无浏览器恢复状态改动。 |
| E2 | 不适用。原键恢复由进程内参加者提供，本卡无 UI 恢复流程。 |
| E3 | 不适用。无页面回执应用或页签改动。 |
| E4 | 不适用。无草稿 store 或按钮改动。 |
| E5 | 不适用。无页面拒绝处理或文案改动。 |
| E6 | 不适用。无前端意图及结果字段匹配；后台原键比较规范批次，来源 Ref 核必需的标识、Owner、版本、用途、摘要。 |
| F1 | `ArSourceReader.cs:142` 外层事务必须存在，参加者无 Commit。 `ArSourcePostgreSqlTests.cs:193` 外层回滚和后置冲突均无孤儿。 |
| F2 | `ArSourcePostgreSqlTests.cs:237` 实际双连接产生 `40001` 并按原键重试，`:193` 拦截真实 COMMIT 成功回包后按原键恢复。共享 IAM 重试入口沿用。 |
| F3 | 本卡无专业资金或库存多批 Apply。 `ArSourcePostgreSqlTests.cs:193` 验证批次中部分投影可写、后置重复失败时全批回滚。 |
| G1 | 「任务定义的直接依赖边」列齐七条直接消费边。FIN-AR、FX 及 GAP 的后续归属另列在原 AC 表。 |
| G2 | `ArSourcePostgreSqlTests.cs:261` 由真实 Main GL 接收服务采用真实 AR PostgreSQL 参加者。专业原件和策略明示为隔离模拟，下游依各自卡接手。 |

## 验证原件

2026-12-06 21:24:26 UTC 完成最终复验。全部受影响用例按名称去重为 **274 通过、0 失败、0 跳过**。财务和权限两组选中了同一个 GL 权限反射用例，汇总只计一次。原件根目录为 `D:/CP6-test-artifacts/WP11-62/exec-20261206T204131Z`。各表行对应 `<阶段>/tests.trx`。

| 阶段 | 通过／失败／跳过 | TRX SHA-256 |
| --- | ---: | --- |
| `red` | 0／1／0 | `877b6acd85f43a46f772fe731ac07b674afe36cbb66f3551375879997ea53a7a` |
| `migration` | 1／0／0 | `6e98b03d3f1820fcb46b0ee372380fdc7f0f1206d9c8c243425d043d56ccfdc4` |
| `source` | 6／0／0 | `729df1acf92d0fd864978f09b4cc1d3a75be58cf203d6d155fde2ef5d2b48038` |
| `source-guards` | 2／0／0 | `97b6369adbda0f5a1635f9111b689b87fbaa3fcb553aeb83b05a5889438ecf07` |
| `catalog` | 1／0／0 | `f26055c5814bdacfd86a6b1da58f4231480cd2bea55b09c505a4d0d2a78cbaf1` |
| `affected-finance` | 75／7／0 | `cc3174250a264ab5721bca54911d4fe160f36c24d7671d7f55b419061e4174e6` |
| `affected-permissions` | 150／0／0 | `bf3eebe40f70a363efb86a46709aa79f4bb56d4371c9bc9fecd742ff7361cf49` |
| `affected-directory-catalog` | 5／0／0 | `6f7b9192e48c03729aff3a6ef5b4df02dc5f57fd3eea81f1520e838abde877cc` |
| `affected-directory` | 23／0／0 | `2fcd2af6853948f6ae8c4ceac59901244cdaacf8ab51128b1aa112c80418a0ce` |
| `affected-directory-authorization` | 6／0／0 | `0e47676ab430a55f8a2c0c0d1707896a4cb9e1c604e814dbc5f3be1a6733b2b0` |
| `affected-directory-functions` | 2／0／0 | `1c7750282bfc878197b389445204a55357de90447250e7b069c0d6144293d10a` |
| `affected-directory-installation` | 0／1／0 | `26414025ef9c227f13e8d74fa76248f2a35e62c77a29fde3cc70cd756ed1a79a` |
| `affected-directory-recovery` | 1／0／0 | `c8daa3eee9d821b93818abc911b7929df15bc20360e17d8bba1845a975770856` |
| `affected-tenant` | 5／0／0 | `1eafb0ded2c36a3046ea58b221adf5773ded4891e4e5a400ff1864621a215eb0` |
| `baseline-credit` | 0／3／0 | `d46da33580bf6ea5856ea20d489f51a6c4fed5a8194341d158529eabe6310773` |
| `affected-recheck-finance` | 14／0／0 | `2a33a93c3af1ef78cad43ad3172eb6fe4a1cbbcc24339013a11430e1b39a4aa2` |
| `affected-recheck-installation` | 1／0／0 | `39f6cfe980eddb2a7e6a77f964dd1484c880d5dfd46709d905abe7ed5a3a4a24` |

- 固定主线三项旧贷项回归逐项复现相同失败正文。根因是夹具缺已批准期间，触发 `CALENDAR_GAP` 并导致另外两项下游断言失败。候选只补一行原模拟期间准备，原测试断言和产品旧入口保持原语义。逐项同体证据是 `mainline-credit-comparison.json`。
- 第一轮受影响集树 `d136b404cef7e3aee5831088f65e75e700490422`。财务组的另四项失败来自两个新夹具断言与两项 HTTP 宿主缺少 `DOTNET_ROOT`。身份目录 CLI 首轮缺实际 apphost。候选复验树 `91efea32eaa88e593835f52a4bf1a6b6eae10135` 补齐逐事实记录时间和提交序列，纠正两项测试断言，准备实际 GL HTTP 和 CLI 运行依赖。财务 14 项和 CLI 1 项复验全过，其他组复用相同输入的通过结果。候选源码树从复验到提交只追加本回执验证记录。
- 本卡定向用例使用隔离 PostgreSQL 18。PostgreSQL 55471，租户夹具 55473，已支持的 HTTP 夹具只分配 55474–55479。未改前端。三组 `IdentityDirectoryConfiguredHttpMatrixTests`、`IdentityDirectoryConfiguredHttpPostgresTests`、`IdentityDirectoryHttpPostgresTests` 未跑，原因：席位并行，夹具要求动态 HTTP。选择器未包含泛 OrderPriceCorrection 慢用例，三个 `WP1114_` 用例属于 GL。未运行全量。
- Core 审查目录生成器在 PostgreSQL 18 下通过。相对于固定主线只增加本卡的 1 条迁移、7 个函数和 19 个触发器。目录的逐对象差异在 `catalog/catalog.patch`。生成的依赖目录经 Git 行尾归一后与基线对象 `052222c587e9b08a181b1af805e5ae4207798b27` 完全相等。
- 当前远端基线仍是 `aabd9c9f7c65809d9f1ea2ecf09d35f394d18653`，复核未见同卡远端分支或 PR。DEV-1 与 INTEGRATION-1 均为空闲，互斥文件无重叠。候选分支 `codex/wp11-62` 保留在 DEV-2，席位为待总控复核的 active 状态。
- 本卡进程均已退出，55471–55479 无监听。执行工具的自动审批拒绝了对本卡 `work/` 的递归清理，返回 `blocked by policy`，因此该目录留给总控按派工卡处置。测试 TRX、目录生成证据及自查原件位于 `work/` 外。路径和进程证据见 `cleanup.json`。

## 提交文件

- [AR 来源读取与发布参加者](../../../../CP6.Core/Services/Fin/ArSourceReader.cs)
- [GL 收件读门](../../../../CP6.Core/Services/Fin/GlSourceApplication.cs)和 [Main 容器登记](../../../../CP6.WebApi/Program.cs)
- [PostgreSQL 迁移](../../../../CP6.Persistence.PostgreSql/Migrations/Core/20261206205000_ArSourcePublicationV1.cs)和 [Core 审查目录](../../../../CP6.Core/Persistence/Tenancy/IdentityDirectoryCoreCatalogV1.json)
- [来源验收](../../../../CP6.Tests/Fin/ArSourcePostgreSqlTests.cs)、[前滚与授权验收](../../../../CP6.Tests/Fin/ArSourceMigrationPostgreSqlTests.cs)、[GL 固定迁移探针](../../../../CP6.Tests/Fin/GlSourceMigrationPostgreSqlTests.cs)和 [旧贷项测试期间](../../../../CP6.Tests/Fin/ArCreditMemoServiceTests.cs)
- 本交付报告

## R1 · 历史知识截止的已提交水位

总控以 `21da3f04b113f451eea7497eb3c888c97216387e` 复核，130 项定向通过。复核阻塞为发布在外层提交前登记 `recorded_at`，而当时的读取端口用该时间回推序列，因此会把截止时尚未提交的 D25 认作已知。复核原件见 `D:/CP6-test-artifacts/WP11-62/coord-verify-20261206T213044Z/RECEIPT.md`。

- 读门通过后，在同一 PostgreSQL 快照内确定租户已提交前缀。租户时钟行将序列分配串行化并持锁到提交。当前事务自己的发布即使在该连接可见，也不能用来签发已提交水位。数据库观测时间标记这次读取，逐事实 `RecordedAt` 仍记录写门时间。
- 历史重读同时传回端口签发的 `KnowledgeCut`、`CommitSequence` 和 `FrontierProof`，以本节为调用合同。证明绑定完整 Scope、账套和该时间与序列，`AsOf` 仍是独立的会计有效日。只有时间、自报序列或无效证明统一返回 `UNKNOWN / KNOWLEDGE_CUT_UNPROVEN`。成功验证之后仍用原证书、八条流、旧写者水位和前驱确定 `KNOWN`、`EMPTY` 或其他 `UNKNOWN`。
- R1 对应 AC05-01、02、03、05、06 的历史知识边界。完整同 Cut、真实证空和当前旧行无法证明历史的验收沿用前述用例。Credit 在 WP11-06 与 WP11-05 的政策汇合，FX 由 WP11-46 采用历史证明。七条直接依赖边和其余原 AC 出口见上表。

实现见 [读门与已提交水位](../../../../CP6.Core/Services/Fin/ArSourceReader.cs#L63)、[证明校验](../../../../CP6.Core/Services/Fin/ArSourceReader.cs#L309)、[租户时钟行](../../../../CP6.Persistence.PostgreSql/Migrations/Core/20261206205000_ArSourcePublicationV1.cs#L95)。证明复用 [Main 持久化 Data Protection 密钥环](../../../../CP6.WebApi/Program.cs#L1615)。

双连接回归 `WP1162R1_historical_cut_requires_committed_frontier` 在已核证的隔离模拟 Scope 发布 D25。A 开事务发布并保持未提交，B 只做无行锁的目录 MVCC 查询，取得数据库时刻 T 和可见水位。完整读取仍按原要求取认证锁。预提交签发水位排除该 D25，A 提交后按 T 两次读取序列化结果相同，提交后签发的水位读回 D25。用例还验证缺证明、伪造证明、替换时间或序列都返回缺证。撤权回归在只有 T 的分支增加逐字节同体断言。见 [双连接回归](../../../../CP6.Tests/Fin/ArSourcePostgreSqlTests.cs#L155)。

### R1 验证原件

在本地 PostgreSQL 18 上完成。旧候选红测实得 `KNOWN`，预期 `UNKNOWN / KNOWLEDGE_CUT_UNPROVEN`。R1 定向合计 **70 通过、0 失败、0 跳过**。验证源码树为 `71b10951cd99bad57a8196acfea394a98f22a2e7`，验证后仅追加本报告。原件根为 `D:/CP6-test-artifacts/WP11-62/exec-20261206T220234Z`，下表组名对应 `<组名>/tests.trx`。

| 组名及范围 | 通过／失败／跳过 | TRX SHA-256 |
| --- | ---: | --- |
| `red`，原候选的历史 Cut 缺陷复现 | 0／1／0 | `b1ab53dcbe949b22294c38fea71dff20b7e72d35a3e79bed8e58152d3c448548` |
| `ar-gl`，AR Source、AR Credit Memo、GL Source 业务组 | 17／0／0 | `1b4ac85c4df8aa3963040f00309ef978612da4b80f204197a7cabc20be406a8c` |
| `migrations`，包括 AR 和 GL Source 迁移 | 21／0／0 | `d15298aa05aa5f1c34a2978ff27f0c856bd4ad6e8d3b318f54131a0a71e5586a` |
| `permission-reflection`，ERP／MES／OAWF／PlanPub／PUR／WMS | 32／0／0 | `3afec851d5d0bd0ae9792cc0a4746526be79fd4e4abd9cfaa5643a424477c523` |

迁移和目录对象与原候选逐 Git 对象相同，Core 审查目录组沿用总控独立复核 `core-catalog` 的 5／0／0，TRX SHA-256 为 `2805b004986914ba7a8e7592f7f6a811cb408c96823e5abb3939d79d8b1faa9e`，其余已过范围按 R1 卡复用，未计入本轮 70 项。业务端口只观察到 `127.0.0.1:55471`，业务端口违规为 0。动态身份目录 HTTP 用例未跑，原因是席位并行。

总控派发自 2026-12-06 21:59:12 UTC 起计，停模线为 23:29:12 UTC。22:17:36 UTC 清理完毕，`dotnet build-server shutdown` 退出 0，DEV-2 端口无监听，本轮 `work/` 已移除，TRX 已保留。开发分支仍登记在 DEV-2，交总控复核。

## 同 PR 登记与复核裁定

候选 `469aa251a1e3db296154932041bdfa566cb02d92`，树 `60a79f353906a421fac26e70ad06b2723648f1e1`；总控已建立 Draft [PR #1388](https://github.com/GTX537/CP6/pull/1388) 并登记席位。本节与卡级 DONE 为同一 PR 的候选登记。只有 #1388 合并至受保护的 `main`，且总控核实远端同时包含产品候选与本次台账提交后，本登记才生效；当前不表示远端已经采用、目标验收通过或已部署。前文所说“未见同卡远端分支或 PR”是首轮验证时的历史观察。

| 轮次 | 结论和依据 |
| --- | --- |
| 总控独立复核 | **FAIL**。候选定向 130 通过、0 失败，两个必做探针通过；附加历史探针因认证事务锁等待超时，不能视为该探针通过或失败的功能结论。静态审查确认仅凭提交前 `recorded_at` 回推 `knowledgeCut` 序列会纳入截止后才提交的事实。原件：`D:/CP6-test-artifacts/WP11-62/coord-verify-20261206T213044Z/RECEIPT.md`。 |
| R1 返工与验证 | 端口签发已提交水位并通过 Data Protection 证明绑定，只有时间的查询返回 `UNKNOWN / KNOWLEDGE_CUT_UNPROVEN`。双连接回归修复前红、修复后绿；定向 70/0，其中权限反射 32/0。原件：`D:/CP6-test-artifacts/WP11-62/exec-20261206T220234Z/`；裁定依据：`D:/CP6-test-artifacts/WP11-62/WP11-62-REWORK-R1-CARD-20261206.md`。 |
| 总控直接复核 | 总控直接审查 R1 增量 diff，裁定 **PASS**。结论记载于 `D:/CP6-test-artifacts/WP11-62/WP11-62-LEDGER-CARD-20261206.md`，未记录精确复核时刻；台账核对时刻不是复核发生时刻。 |

所属目标 FIN-AR-01 仍为 `PLANNED`。79 项原 AC 及 11 项关联修订运行场景均保持 `NOT_RUN`；两个历史静态记录仅作参考。上述七条直接依赖边、WP11-05 经 WP11-06 汇合的信用政策、WP11-46 的 FX 历史采用、WP11-26～34 与 WP11-64 的应收业务出口，以及 WP11-16/17 的 GL 结果，按 `roadmap.json` 所属目标的 `completion_audit` 逐条归属；本卡不新增卡定义。

## 有效时间与迁移登记

有效时间取每轮 `launch.ps1` 最后写入 UTC 至对应 `run.done` 内容中完成 UTC，不计轮间等待、总控独立复核或本次台账工作：

| 轮次 | 依据目录 | 起点 UTC | 终点 UTC | 秒数 |
| --- | --- | --- | --- | ---: |
| 首轮 | `D:/CP6-test-artifacts/WP11-62/dispatch-20261206/` | `2026-12-06T20:38:00.6262654Z` | `2026-12-06T21:27:43.0337017Z` | 2982.407 |
| R1 | `D:/CP6-test-artifacts/WP11-62/rework-r1-dispatch-20261206/` | `2026-12-06T21:59:04.4678563Z` | `2026-12-06T22:19:41.5687037Z` | 1237.101 |
| 合计 | 两轮原值相加后保留毫秒 |  |  | **4219.508** |

M 卡预算为 14400 秒，未超预算，新增缓冲 0 秒。四项直接前置 WP02-10、WP02-13、WP11-04、WP11-14 及递归前置和拆分余卡共 33 项均为 DONE；四项直接前置的产品提交已核对包含于开工远端主线 `aabd9c9f7c65809d9f1ea2ecf09d35f394d18653`。

新增前滚迁移为 `20261206205000_ArSourcePublicationV1`。迁移与授权验证原件为 `D:/CP6-test-artifacts/WP11-62/exec-20261206T220234Z/migrations/tests.trx`；按生成器更新 `IdentityDirectoryCoreCatalogV1.json`，目录新增本迁移对象，依赖目录保持不变。隔离 PostgreSQL 验证不表示真实业务库已经迁移。
