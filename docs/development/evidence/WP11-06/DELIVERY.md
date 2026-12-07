# WP11-06 信用完整敞口 Cut 和吸收守恒

## 执行范围

Main 基线为 `18250c16c47b7641c11f59d3ef7647141afa3209`。DEV-2 以 `CP6-EXEC` 登记 `CP6:WP11-06`，分支为 `codex/wp11-06`。开工核对 WP02-10、WP02-13、WP04-32、WP11-05、WP11-62 和审计拆分余卡 WP02-13b 均为 DONE，WP04-14 已合入。使用 DEV-2 的 PostgreSQL 端口 55471–55473 和受控 HTTP 端口 55474–55479。

| 原卡范围与验收 | 实现与证据入口 |
| --- | --- |
| 完整 AR 义务、收款贷项和相互吸收 | 使用 WP11-62 的 `IArSourceReader` 读同一事务快照的原件和签发水位。用原引用确定减项的唯一义务，校验负向贡献、吸收与恢复金额，同一减项在吸收后停止计量。保留原 AR 历史，由原端口按已签发 Cut 重读。 |
| Sales lineage、reservation 目录、互斥金额 | WP04-32 确认版本及交期原文经普通订单读门核对。销售 Owner 和信用 Owner 分别证明同一完整目录，提交事务外才能用于计算。分别累加 AR booked、订单 unbilled、有效 reserved 正增量。行或交期缺证、断链、重复头、跨表示冲突和金额域缺证进入 UNKNOWN。 |
| C05 持久 Evaluate、UNKNOWN 后继 | C05 保存不可变意图、评估、审计和原结果，沿用 WP02 的 Main 原结果账。同体重放返回原字节内容，异体键冲突和 C13 先重核原对象披露。C05 只观察敞口。原 UNKNOWN 保留，完整 Cut 后继由原结果账唯一键裁决。 |
| 全条目 AdoptionManifest | 订单和交期条目分别计数。服务端从完整销售盘点建立 expected 集合，原采用结果单独形成 adopted 集合。未证行保持未证，既无合成 Schedule 也无跳过第二交期的路径。 |
| 收款 100−30，吸收前后 70，反转历史 | `WP1106_credit_counts_receipt_once_before_absorption_after_absorption_and_after_reversal` 走真实 AR 发布、吸收、反转和签发 Cut 重读。 |
| 两 Schedule 逐条覆盖 | `WP1106_evaluation_original_key_successor_and_masked_reads_use_actual_owner_transactions` 走 Sales 原确认，两条交期先证明其中一条，再证明全集。 |
| 反例缺 Owner、循环、重复当前头、CUT 缺口 | `WP1106_credit_directory_never_adopts_uncommitted_or_missing_owner_originals`、`WP1106_credit_uses_certified_cut_and_refuses_duplicate_obligations_and_missing_predecessors`、`WP1106_credit_cut_refuses_cycles_and_does_not_count_its_own_uncommitted_facts`。 |

AR 收款义务在吸收前后均为 70。独立贷项采用同一算法，覆盖吸收前后均为 80 的路径。隔离销售夹具用一单两交期，部分采用时订单为 0/1、条目 1/2，完整采用后订单为 1/1、条目 2/2。完整候选 Cut 的三项分别为 AR 0、未开票 55、有效预留增量 5，总额 60。AR 为 0 的依据是经签发的真实空目录原件。反例的三个金额单元均无数值。前滚测试逐份比较旧原件摘要。

[原卡定义](../../task-definitions.json#L21860) · [有效设计及原验收](../../../design-handbook/modules/FIN-CREDIT-01.md) · [AR 读取合同](../WP11-62/DELIVERY.md#范围验收与调用合同) · [信用政策合同](../WP11-05/DELIVERY.md) · [Sales 来源合同](../WP04-32/DELIVERY.md) · [销售草稿合同](../WP04-14/DELIVERY.md#下游合同)

## 入口及采用边界

- C03 `GET /api/fin/credit/v1/partners/{bpId}/credit-context`，C04 `GET /api/fin/credit/v1/orders/{orderId}/credit-context`。均绑定已发行的 `X-Finance-Context`，动作使用现行政策合同。金额使用精确字符串和可见、遮罩或未证状态。订单 ETag 含订单 ID 和引用摘要。
- C05 `POST /api/fin/credit/v1/evaluations` 使用服务端返回的订单主体、原政策和权限比较证据及规范化正文摘要。已确定提交后用 C07 查看评估，用 C13 `GET /api/fin/credit/v1/commands/{commandId}?method=POST&canonicalRoute=...` 取得 `EVALUATION` 终态。恢复用原 commandId 和原 CanonicalRoute。共享原结果账的外层 JSON 只封装原字节，C13 无损解封，包括 PostgreSQL text 不能表示的外域标识。受派工卡的同体规则约束，未命中和撤掉原披露权均返回同一 404。
- `GET /api/fin/credit/v1/partners/{bpId}/adoption-manifest` 是只读盘点。信用 Owner 按账套和伙伴持事务门后读取已提交的 `exposure_directories`，双专业证明继续通过原信用 Registry 核验。已写目录和评估不能原位改写。旧敞口证书缺损或旧订单原件缺项保持 UNKNOWN。
- 新目录的 SELECT 从直接持有信用专业原件、AR 原事实、Sales 原交期及 Main 原结果读权且拥有各原 schema USAGE 的角色派生。目录写入保留给安装与专业维护身份。新增 ACL 探针覆盖 PUBLIC、纯成员、缺原 schema USAGE、仅政策读权、合法成员和撤组。Core 审查目录只记录本迁移新增对象，身份依赖投影按行结束符归一后相等。
- `OrderEntryView` 在订单当前伙伴和账套下读取额度敞口，显示三项金额和来源时间，也显示明确未知或遮罩。金额保留字符串。既有政策提示、草稿面板及旧订单提交条件沿用。旧 `/api/fin/ar/credit/check` 和订单旧信用检查继续提供旧调用方的兼容观察。
- `Program.cs` 只登记本卡 Owner。 `OwnerPermissionRoutes.cs` 只追加本卡 HTTP 动词与模板。 `OrderSourceParticipant.cs` 增加已通过普通读门的批量交期原件读取，复用原摘要检查。 `FinCostViewSeed.cs` 声明本卡能力点，角色授权仍由既有权限流程管理。现有 AR Reader 和 GL 入口继续提供原合同。

| 受保护的读结果 | 验证 |
| --- | --- |
| C03 合法伙伴，来源缺证 | 实际 WebApi 返回 200、`Cache-Control: no-store`、UNKNOWN 和空金额。 |
| C05 同键同正文与异正文 | 完整序列化结果相等。异正文返回 `COMMAND_KEY_REUSED` 前重核原对象。 |
| C13 原结果 | 模拟提交完成后丢回包，原键重读已保存 E1。E2 竞争只允许一个后继，仍可读回 E1。C07 由路由反射和非法键探针覆盖，成功结果在 C13 验证。 |
| C13 撤掉订单读权 | 与不存在的键返回相同的 404 正文。大写非规范 C07 标识同体。 |

## 原 AC 映射与剩余出口

本表是卡级隔离证据。目标级 104 项原 AC 和 6 项必需修订以原台账登记为准。

| 原验收 | 卡级覆盖及界限 |
| --- | --- |
| 01-03～01-08 | C05 使用 WP11-05 的缺失、零额和显式无限政策。伙伴同时走普通对象和财务原件读门。真实适用角色、实际限额配置和新用途 I02 的最终受理按后续依赖边接续。 |
| 01-10～01-14，R1-01～R1-03，X13～14、X34～36 | 同一签发 Cut、负减项、吸收守恒和反转历史。源未完成和 FX 精确原件缺失均为 UNKNOWN。跨币种真实业务样例及其原 Finance FX 引用仍需权威原件。 |
| 01-15～01-19，R1-15～R1-19 | 观察不形成 ATP 或执行许可。服务端采用已证销售原件重读订单金额，遮罩金额保留状态。规范化金额使用 FIN-CREDIT 原精确类型。报价和新草稿完整专业价款、ATP 原件和 Sales 最新 I02 仍按其 Owner 后续任务联验。 |
| 02-01、02-05、04-13、04-20，R1-10～R1-13，X23～26 | C05 持久观察、原键恢复、UNKNOWN 唯一后继和撤权读取。原 R1 撤权案例记录 403，本卡按照派工卡的 404 同体规则验证。 |
| R1-04、X22、X40～44 | 分开证明应收、未开票、有效预留增量和双维采用覆盖。真实预留消费与激活沿下游卡执行。 |

| 直接依赖边 | 剩余出口 |
| --- | --- |
| [WP11-07](../../task-definitions.json#L21951) | 采用三类计量、目录证明和 C05 结果，完成 C06、C07 的预留分支、其他业务终态、特批、Sales 和 AR 最终事务、旧 writer 围栏及真实业务转移。实际 BP I02 和完整锁序在最终动作复核。 |
| [WP14-06](../../task-definitions.json#L30990) | 真实资金及贷项业务、正式额度和跨币种原件、完整报价或直接来源、精确净额与 Sales/AR 联验。 |
| [WP14-08](../../task-definitions.json#L31474) | 联验真实多域撤权、回包丢失、迟到原件、ATP 观察与原键恢复。 |
| [WP14-09](../../task-definitions.json#L31886) | 实际历史全量采用、真实写者的完整证明、接口部署绑定、数据库迁移及切换与切回。当前伙伴同步盘点最多 2,000 张订单或 20,000 条交期，超过返回 `SALES_EXPOSURE_REPORT_LIMIT`。实际历史数据规模待联验。 |

## 本机验证

执行原件目录为 `D:/CP6-test-artifacts/WP11-06/exec-20261207T070546Z/`。测试采用隔离模拟伙伴、确认交期、信用专业额度和完整目录原件。AR 读取、销售确认、信用政策、权限和事务执行用实际 Main 实现。候选源码树为 `c2b84b634477d13360d81ac8553f149cea066b62`，WebApi、测试和租户存储 CLI Release 构建通过。

- 最终前端 Vitest 66 通过、0 失败、0 跳过，报告 SHA-256 `de686e62622ea5ecdfd7f95a431ebe6a2386ec3b1a1c5dd12c2515c1bbeffd95`。`vue-tsc --build --force` 和 Vite 生产构建通过。
- Core 审查目录在最新迁移上生成，生成器 1 通过、0 失败，TRX SHA-256 `b1e581274f8ef3ffdca46ddf63935326ffcda18a8d7b3281f04a273b55277a5e`。候选的原审查目录另跑完整非动态校验。
- `IdentityDirectoryConfiguredHttpMatrixTests`、`IdentityDirectoryConfiguredHttpPostgresTests`、`IdentityDirectoryHttpPostgresTests` 未跑，原因：席位并行。订单调价慢用例及 GL 独立专业组按派工范围排除。信用与 AR 组保留既有信用读取、AR 到 GL 已有消费及迁移回归。

### E6 回执比较盘点

| 比较位置 | 必需字段与准则 | 缺字段处理 | 验证 |
| --- | --- | --- | --- |
| `creditExposure.ts:63` 解析伙伴查询 | 双方 `bpCd`、`legalEntityKey` 与唯一结果 `bpId`。比较字符串原值，UUID 规范化。 | 请求从当前账套及非空伙伴编码发起。查询响应缺字段、无唯一匹配、空或非法 `bpId` 时返回 UNKNOWN。 | `creditExposure.spec.ts`，`OrderEntryCreditExposure.spec.ts` |
| `creditExposure.ts:39` 应用伙伴敞口 | 当前请求和响应 `partnerId` 按 UUID 值匹配。会话、当前输入和在途请求由 `OrderEntryView.vue:268` 一起核对。 | 两侧都缺、任一侧缺、空 UUID 或不同伙伴均返回 UNKNOWN，旧请求结果被丢弃。 | `creditExposure.spec.ts:19`，`OrderEntryCreditExposure.spec.ts:24` |
| `creditExposure.ts:42` 显示金额 | 四个金额单元、币种、源时间与完整状态。金额是精确字符串。 | `Object.hasOwn` 逐字段读取。缺金额、时间或币种、金额值无效或币种不一致时返回 UNKNOWN。四个金额单元有显式遮罩时显示 REDACTED。 | `creditExposure.spec.ts` |

## A–G 自查

| 项 | 证据或适用范围 |
| --- | --- |
| A1 | `CreditControlController.cs` 的 `CreditResult` 统一隐蔽错误。 `CreditExposurePostgreSqlTests.cs:137` 比较撤订单读动作与缺键的完整序列化正文。AR 跨租户及无权使用 WP11-62 普通读门用例。C03 仅在普通伙伴仍可读时采用原合同显式遮罩金额。 |
| A2 | `CreditEvaluationV1.cs:183` 的 `Disclose` 在同键重放和冲突前重新核对本人、账套、伙伴、订单与 AR。原键并发、异体及撤权用例见 `WP1106_evaluation_original_key_successor_and_masked_reads_use_actual_owner_transactions`。 |
| A3 | `CreditSalesExposureV1.cs` 的 `Inventory` 和 `Order` 调用 `ParticipateOrderReadAsync`，AR 由 `IArSourceReader` 普通读门裁决。C05、C07 与 C13 复用同一读门。 |
| A4 | `OwnerPermissionRoutes.cs:422` 登记 HTTP 动词与模板。`WP1105_credit_policy_and_original_use_are_registered_by_route_and_verb` 覆盖整个信用控制器。 |
| B1 | 旧信用检查仍调用 `CheckCreditAsync`。本卡新增路径拥有自己的目录读取，旧信用组和订单回读组提供对照。 |
| B2 | N/A。既有 DTO、标识绑定和反序列化规则沿用。新增 C05 有自己的封闭正文。 |
| B3 | N/A。旧 API 行为沿用，订单页增加卡内只读显示。 |
| C1 | `CreditEvaluationV1.cs` 的 `CanonicalGuid`、`CreditExposureDirectoryV1.cs` 的 Schedule 身份计算和 `creditExposure.ts:39` 分别按主线标识语义匹配。外域原文无损留存。 |
| C2 | 入口使用标准小写 D 形 UUID。Credit 外域语义版本继续采用 WP11-05 的原字符串契约。 |
| C3 | PostgreSQL 原结果用例对非规范大写 UUID 核 404 同体。Vitest 验证已接收的伙伴 UUID 按值归一。 |
| D1 | `20261207071000_CreditExposureDirectoryV1.cs` ACL 读取直接 ACL 和原 schema USAGE。迁移探针以具名角色及纯成员验证。 |
| D2 | 仅持有信用政策来源读权的角色读不到目录。`WP1106_exposure_forward_migration_preserves_originals_and_uses_direct_owner_acl`。 |
| D3 | 同一迁移用例核对 PUBLIC、纯成员、组访问和撤组。Core 目录生成器与守卫核对函数直授。 |
| D4 | 同一迁移用例逐份比较原伙伴与旧额度来源摘要。迁移只前滚。 |
| E1 | N/A。订单页新增的观察会绑定当前会话和伙伴，原命令正文由服务端 Main 原结果账保存。 |
| E2 | N/A。新增 Vue 交互是只读查询。C05 的同键重放与未知提交已在服务端用例覆盖。 |
| E3 | `OrderEntryView.vue:268` 绑定当前身份与输入。`OrderEntryCreditExposure.spec.ts:24` 覆盖切换伙伴后丢弃迟到结果和撤权清除。 |
| E4 | N/A。草稿清除、替换和原提交键由原 store 管理。既有 `OrderDraftReplacement.spec.ts` 继续覆盖。 |
| E5 | 信用观察的 UNKNOWN 和 REDACTED 使用本地化显示。新增 Vue 观察只消费读结果。 |
| E6 | `creditExposure.ts:39` 的伙伴匹配要求双方 ID 存在且可规范化，金额必须显式可见且包含有效字符串。`creditExposure.spec.ts:19` 覆盖两侧同缺和单侧缺失。 |
| F1 | `CreditEvaluationV1.cs` 的 `PersistEvaluation` 使用外层 IAM 原生事务。第二次写入失败探针检查原来的 E1 和后继键。 |
| F2 | `CreditExposureOwnerV1.cs:202` 复用 40001 整笔重试。丢 COMMIT 回包的用例核对唯一已提交原结果及 C13。 |
| F3 | `CreditExposurePostgreSqlTests.cs:91` 在后继边写入后模拟第二条评估原件失败，检查回滚后仍只有原评估。 |
| G1 | 本报告列出任务定义的四条直接依赖边及其待验范围。 |
| G2 | Main 控制器实际使用 `CreditExposureOwnerV1`，Owner 实际读取 AR、Sales 和信用政策。新 C03 的 WebApi HTTP 覆盖在 `CreditPolicyRegistryPostgreSqlTests.cs:396`。 |

## 改动文件

| 目录 | 文件 |
| --- | --- |
| `CP6.Core/Services/Fin` | `CreditExposureArV1.cs`、`CreditExposureDirectoryV1.cs`、`CreditExposureOwnerV1.cs`、`CreditSalesExposureV1.cs`、`CreditEvaluationV1.cs` |
| `CP6.Core/Services/Erp` | `OrderSourceParticipant.cs` |
| `CP6.Core/Persistence/Tenancy` | `IdentityDirectoryCoreCatalogV1.json` |
| `CP6.Persistence.PostgreSql/Migrations/Core` | `20261207071000_CreditExposureDirectoryV1.cs` |
| `CP6.WebApi` | `Controllers/Fin/CreditControlController.cs`、`Program.cs`、`Seed/FinCostViewSeed.cs` |
| `CP6.Tests` | `Fin/ArSourcePostgreSqlTests.cs`、`Fin/CreditExposurePostgreSqlTests.cs`、`Fin/CreditPolicyMigrationPostgreSqlTests.cs`、`Fin/CreditPolicyRegistryPostgreSqlTests.cs`、`OwnerPermissionRoutes.cs` |
| `cp6.web/src` | `api/fin/creditExposure.ts`、`api/fin/creditExposure.spec.ts`、`views/erp/OrderEntryView.vue`、`views/erp/OrderEntryCreditExposure.spec.ts`、`views/erp/order/creditExposureMessages.ts` |

## 最终后端验证

冻结候选预检 19 组、292 个不同方法。实际共 322 个测试实例通过、0 失败、0 跳过。

| 组 | 通过 | 失败 | 跳过 | TRX SHA-256 |
| --- | ---: | ---: | ---: | --- |
| 信用控制、政策和评估 | 26 | 0 | 0 | `80147c1711e368f8b415693f815f22b54f8539fd6a214119caaa55e5e97ad13b` |
| AR 权威来源 | 12 | 0 | 0 | `42daa75f38a56cbb38c89679222fd2320d52271ff2e708e2169b77f8159611b9` |
| 销售草稿 | 14 | 0 | 0 | `38a8283bf66524ff71c606e1634ed80be44ce5adcdf1ade6535f6d096b7a7bf0` |
| 既有订单 Owner | 51 | 0 | 0 | `f9a53ceddaa9a34da0f1bc6d37395110c5f6824993c6006b3328390c334b5cf2` |
| 既有订单录入 | 8 | 0 | 0 | `4564daede11ddb935e146e0658f0305de1da2d7dbc9f6296e029b4069bfde622` |
| PostgreSQL 前滚迁移 | 19 | 0 | 0 | `3c302b4c2d5030e72401c7f00cff56e8800c88e9af844d4c107bcb1352c60220` |
| 迁移合同清单 | 7 | 0 | 0 | `db9b899cd49ed98d2b95611702cc835131a507632f2da220dd14d6dcfa1f3665` |
| 权限反射 | 33 | 0 | 0 | `b11683276290513539f68489dd130e989d8f9014cfe8d53379d94c9c9dec91f1` |
| 权限和种子 | 89 | 0 | 0 | `3318fa5eedda7b91f9eda7186a0be0b594c70e10fd5ebc0a50e1ede1938be13a` |
| 身份目录配置 | 18 | 0 | 0 | `9e694404df9b3ea0f905365810c6f26b1c142e8421a66046ea5c7e3824d408c8` |
| 身份目录 CRM | 11 | 0 | 0 | `cafc3659c93e018f5a188059da864b72438f921efc68b3ae183748f1cdab63bd` |
| 身份目录授权 | 6 | 0 | 0 | `aaaabf241fdcdc85c0c4391858afbb3e3fba654a31a11da8093bce3e7190e663` |
| 身份目录专业函数 | 2 | 0 | 0 | `26d0b9689e8622c7b4f6fd1639a9d677c0ec5ce0c58e3dd63bc51ef165759670` |
| Core 审查目录 | 5 | 0 | 0 | `2bcbe6ce37659dbe7ccb1beda840e6022d539f1d1675e5f2adab61405b838760` |
| 身份目录 CLI 安装 | 1 | 0 | 0 | `7253e7282be8dbf02d55ed4c3da717cc19ddcdc3ce862bf7a6dac204c563655c` |
| 身份目录 CLI 原提交恢复 | 1 | 0 | 0 | `940bb6b931779aa61975576bfdf692aa43abee83923809593346fccf6ede7f13` |
| 身份目录隔离 | 5 | 0 | 0 | `15f1fde24976062b87160f84ff12ce54abdf1c691653fb4a24f7f58bedb16000` |
| 身份租户边界 | 5 | 0 | 0 | `b2301c95d73ddff65e5119ec20dad4bef38da8aef510dd33f0cba09ba18a2b61` |
| 身份目录受限读取 | 9 | 0 | 0 | `e42f707f68b92c27d7760856a4a19b37233850dd10e65231556db5f09238e5c2` |

前滚迁移组断言 19/19，夹具清理报告 TaskCanceledException，进程退出 1。分组 PostgreSQL 的 WAL 检查点耗时 157.285 秒，随后记录正常停止。WP04-14 R2 记录相同清理现象。本卡新增前滚迁移用例隔离复跑 1/1，进程退出 0，TRX SHA-256 `6f3346ceb75f990d69817edc4070240cc7f82710526508f92c055b674ce71c7e`。详见 `migration-assertions-and-cleanup.txt` 和 `migration-shutdown-evidence.txt`。

## 主线对照

对照按 TRX 中的完整方法和实际用例名匹配。历史输入和本轮分组可查执行目录的 `UPSTREAM-COMPARISON.tsv`、`UPSTREAM-DIFFERENCES.tsv`、`MAIN-COMPARISON.tsv`。

| 对照来源 | 重叠用例 | 结果一致 | 结果差异 | 本卡失败 |
| --- | ---: | ---: | ---: | ---: |
| WP11-05 交付及 R1 | 219 | 219 | 0 | 0 |
| WP11-62 R1 | 57 | 57 | 0 | 0 |
| WP04-14 总控候选 | 157 | 156 | 1 | 0 |
| WP04-14 R2 候选 | 205 | 205 | 0 | 0 |
| WP04-14 R2 冻结主线 | 54 | 54 | 0 | 0 |
| WP04-14 冻结主线 | 1 | 1 | 0 | 0 |

WP04-14 初次总控对照中订单取消并发用例一度失败，其 R2 及本卡均通过。两个 `CALENDAR_GAP` 方法和 Fm15 原组用例按本卡范围排除。与 MAIN-HEALTH-06 的 110 条历史去向表有两个重叠用例，分别为真实 CLI 安装与未知提交恢复，两轮结果均通过。

## 交接状态

与已核实主线比对全部暂存差异，检查卡内范围、共享文件、旧入口、租户权限、敏感值和引用。WP11-15 并行涉及同一聚合目录及登记文件，采用顺序和目录重生成由总控处理。DEV-2 本地分支和席位保留给总控复核，工作流静态检查原件在执行目录。真实环境迁移和切换由对应 WP14 卡接续。

本次监听记录 52 条，应用及数据库没有席位越界。VSTest 进程间控制回环由测试平台分配并在监听证据中分列。回收 35 个本卡临时目录，结束后 55471–55479 无监听。保留 TRX、原验证日志、组摘要、监听证据和回执。

开工时一次席位状态输出超过单次回读限额，随后只回读小型摘要。首次前端筛选因参数展开误启动超出范围的测试，已停止本卡对应进程。该轮结果未计，后续每次校验均比对精确文件清单。

## R1 同一销售交期的三类计量互斥

总控复核 FAIL 原件为 `D:/CP6-test-artifacts/WP11-06/coord-verify-20261207T083351Z/RECEIPT.md`，复现见同目录 `CoordCreditExposureProbes.cs:57`。本轮接续 `6e83c64597050d562bfce7164f374576605e7cf6`，基于远端 `main` 的 `18250c16c47b7641c11f59d3ef7647141afa3209`。修复对应原范围的三类互斥及 R1-04、X22、X40～44。真实资金、FX、多域联验和历史全量采用仍按上表四条依赖边跟踪。

`CreditExposureDirectoryV1.Measure` 在销售原件验真和目录当前头核对后，用交期 UUID 同时检查已记账 AR 与未开票、有效预留。冲突沿信用 Owner 原路径返回 `REPRESENTATION_DOUBLE_COUNT`，敞口为 `UNKNOWN`，AR、未开票、有效预留及总额四个值均为空。未开票侧沿用原有订单级 AR 引用检查。未开票与预留共存时，预留须绑定同一当前谱系版本，金额须等于目标额减已承诺本金的正差额。

回归 `WP1106_credit_exposure_rejects_ar_and_stale_reservation_on_same_schedule` 通过实际信用 Owner 在隔离 PostgreSQL 上读取 AR、Sales 和模拟目录原件。有效 Cut 的 AR 为 `70.00000001`，另一交期的未开票为 `25`、独立预留为 `5`，合计 `100.00000001`。再分别用同一 AR 交期的滞后有效预留、滞后未开票目录核对四个空金额。既有测试断言保留。

运行证据在 `D:/CP6-test-artifacts/WP11-06/rework-r1-20261207T090754Z/`。首次绑定 55471 被 Windows 拒绝，夹具未执行断言，原件为 `red/run.log`。经卡内端口核对改用 55472。产品改动前的 `red-regression/run.log:6` 实测 `COMPLETE`、有效预留 `105.00000001`。

| 阶段或测试组 | 通过 | 失败 | 跳过 | TRX SHA-256 |
| --- | ---: | ---: | ---: | --- |
| 红态 `red-regression` | 0 | 1 | 0 | `c0425c98846860aec9108a1949a95a0acf30dbfead5b79bd249b1ae2be7e5c78` |
| 绿态信用 `final-credit` | 17 | 0 | 0 | `93a06488ac1f980b5c5d2022b395fb3a8e4107ac9d9c705357656441447fc881` |
| AR 来源 `final-ar-source` | 12 | 0 | 0 | `6850ec9aafe2603529193848f56a731ca851f37717a4a7f8d76ff2ecf73ff120` |
| 权限反射 `final-permission-reflection` | 33 | 0 | 0 | `52a3589a32d595b60cc7f8afd810dc71562313e7e11af9cafa33155d0d45edba` |
| 权限种子 `final-permission-seeds` | 89 | 0 | 0 | `5a02a91831ad4e85964098a5e4ff3b92502f3e2ee2ba144db26fe1f1ce9a5d34` |

最终候选四组各执行一次，计 151 通过、0 失败、0 跳过。`regression-outcomes.json` 单列同名用例的红绿结果。每组执行前通过 `--list-tests` 核对预检方法。监听证据 `LISTENERS.tsv` 记录 PostgreSQL 55472 与 WebApi 55474，VSTest 回环控制单列。前端、迁移与 Core 审查目录按各自文件未涉及而沿用总控原候选证据，完整仓库测试未执行。候选无失败项需另跑主线对照。

相对 Main 的 22 个文件范围经核对与总控复核时一致。R1 本地提交范围限计量实现、PostgreSQL 回归和本报告。复查证据见 `r1-review.md`，A–G 及 E6 自查见 `SELF-CHECK.md`。`cleanup.done.json` 记录编译输出和隔离 PostgreSQL 数据的回收结果，55471–55479 已无监听。本地分支与 DEV-2 席位保留给总控复核。


## 同 PR 台账与总控复核

产品候选 `f2e838a1621a7f4d9c92ad954a21949b33a82be3`（树 `a2b378e016b775299bb7b0b037c54a9c704a8efe`）与台账登记同在 [PR #1392](https://github.com/GTX537/CP6/pull/1392)。卡级 DONE 和台账中的 `remote_main_sha` 仅暂存待核包含的候选祖先；须待 PR 合并受保护的 main，且总控核实远端同时包含产品候选和台账提交后才生效。目标 FIN-CREDIT-01 仍为 PLANNED，不能据此宣称原 AC、必需修订或真实下游已完成。

| 顺序 | 裁定及原件 |
| --- | --- |
| 独立复核 FAIL | 候选 `6e83c64597050d562bfce7164f374576605e7cf6` 后端 263/0、前端 23/0；唯一阻塞为已入 AR 的交期在滞后目录中仍为有效预留时被重复计量。独立探针 1/2；迁移断言 19/19 后夹具清理超时、进程退出 1。原件 `D:/CP6-test-artifacts/WP11-06/coord-verify-20261207T083351Z/RECEIPT.md`。 |
| R1 红绿 | 产品修改前回归记录 `COMPLETE`、有效预留 `105.00000001`；修改后信用 17、AR 来源 12、权限反射 33、种子 89，共 151/0。原件 `D:/CP6-test-artifacts/WP11-06/rework-r1-20261207T090754Z/RECEIPT.md`。 |
| R1 增量总控直接复核 PASS | 总控直接看 diff 后裁定：有效预留同样按交期核对 AR，冲突返回 `REPRESENTATION_DOUBLE_COUNT`／`UNKNOWN`，其他交期照常计量。依据 `D:/CP6-test-artifacts/WP11-06/WP11-06-REWORK-R1-CARD-20261207.md`，裁定载于 `D:/CP6-test-artifacts/WP11-06/WP11-06-LEDGER-CARD-20261207.md`。 |

首轮 `D:/CP6-test-artifacts/WP11-06/exec-20261207T070546Z/RECEIPT.md` 的后端为 322/0、前端为 66/0；迁移 19/19 是断言数，夹具清理超时、进程退出 1；新增迁移用例隔离复跑 1/1、退出 0。R1 复用未改动的首轮前端、迁移和 Core 审查目录证据；各轮不相加。未运行范围见本报告「本机验证」。

所属目标保留 104 项原 AC 已审查、0 项目标级通过及 6 项必需修订的原有计数。本卡剩余出口逐条对齐本报告「直接依赖边」：

| 归属 | 本卡剩余出口 |
| --- | --- |
| WP11-07 | 采用三类计量和 C05；实际 BP I02、C06/C07–C12、预留、特批、Sales/AR 最终事务、完整锁序及旧 writer 围栏。 |
| WP14-06 | 真实资金与贷项、适用角色和正式额度、跨币种 FX、完整报价、精确净额及 Sales/AR 联验。 |
| WP14-08 | 真实多域撤权、回包丢失、迟到原件、ATP 观察与原键恢复联验。 |
| WP14-09 | 实际历史全量采用、真实写者证明、历史规模、部署绑定及经批准的真实库迁移、切换与切回。 |

### 有效时间与迁移登记

以每轮 `launch.ps1` 的最后写入 UTC 至同目录 `run.done` 所载完成 UTC 为口径，不计轮间等待、总控复核与台账工作：首轮 5,376.559 秒、R1 1,034.045 秒，合计 **6,410.604 秒**，低于 M 卡预算 14,400 秒。原件为 `D:/CP6-test-artifacts/WP11-06/dispatch-20261207/` 和 `D:/CP6-test-artifacts/WP11-06/rework-r1-dispatch-20261207/`。41 项递归严格前置及余卡均 DONE，核对原件为 `D:/CP6-test-artifacts/WP11-06/ledger-exec-20261207/strict-prerequisites.txt`。

前滚迁移为 `20261207071000_CreditExposureDirectoryV1`；生成器同步更新 `IdentityDirectoryCoreCatalogV1.json`，相对主线仅增加本迁移对象，`FinCostViewSeed` 追加三个信用动作。迁移验证为隔离环境，本次没有真实库迁移。
