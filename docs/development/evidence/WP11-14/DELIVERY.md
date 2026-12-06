# WP11-14 GL 准确来源、完整计划与手工草稿

Main 线 DEV-2 · 执行 CP6-EXEC · 分支 `codex/wp11-14`。远端起点 `a7215ae48b92ba48aa2de761d40c18048878e5eb`（#1384），起点树 `ac505154f0ecc36df72a6f2a558a398935284105`。2026-12-06 13:51:46 UTC 领取，停模线 16:51:46 UTC。WP02-10（#1238）、WP02-13（#1241）及余卡 WP02-13b（#1248）、WP11-04（#1365）、WP11-08（#1382）、WP11-10（#1364）在固定远端树均为 DONE。本卡资源为 `Main:fin-gl-owner`、`JournalEntryService.cs`、`JournalEntryView.vue`、`JournalEntryController.cs`。执行原件在 `D:/CP6-test-artifacts/WP11-14/exec-20261206T135146Z`。

- [任务定义](../../task-definitions.json#L22477)
- [FIN-GL-01](../../../design-handbook/modules/FIN-GL-01.md)
- [财务更正 R1 合同](../../../design-handbook/remediation/04-finance-correction-contracts.md)
- [原 AC 目录](../../assessments/20261011/catalogs/commercial-finance.json#L51460)
- [WP11-08 共同期间门](../WP11-08/DELIVERY.md#共同门调用方)
- [W699 会计政策及双方来源合同](../W699-01/DELIVERY.md)

## 原范围与验收

| 原范围 | 实现及证据 |
| --- | --- |
| 封闭来源、事件、腿及原 Envelope 防重和 PendingValidation | `GlSourceContractV1` 固定来源对、原有字段、精确日期和 Ref、KNOWN／MISSING 联合以及递归无重复属性。可信服务登记固定租户、环境、模式、法人和账套。原运输保加密原字节及摘要，业务核心只排运输 ID 和载荷摘要。SourceGuard 同事务串行，同核心新运输引用首收据，冲突保原字节和审计，未核定只有待验证收件。已核定的来源事件和 `GL_SOURCE_RECORDED` 同事务追加。 |
| 完整 Plan、稳定 Journal 与 SourceAllocation | `GlPostingPlanV1` 从已批准 Finance Owner 政策取完整规则集，核依赖 DAG，逐腿核来源金额、证据、映射、原币与本币平衡和实际分配。缺证整计划 UNRESOLVED。腿和 Journal／Result ID 稳定，同一原事件的修订追加原件，正式计划已定或已有成功腿拒绝替换。NA 有政策、决策和依据，全 NA 保存 `NO_ACCOUNTING_EFFECT`。 |
| MANUAL 单腿原来源、不可变草稿及 makers，安全查询和金额精确 DTO | 按真实账套与原业务日期进入 WP11-08 期间门，关闭期间可保存草稿。草稿归自己独立的 MANUAL 来源和单腿，原头 CAS 追加历史，真实操作者累积。继续使用原生 FIN-MASTER 科目选择，浏览器只拿绑定身份、账套、日或草稿行的定位符，留原引用的 KEEP 为保留历史；金额为十进制文本。读门贯穿列表、详情、历史、原键及冲突。 |
| 正向，全 NA | `WP1114_pending_receipt_can_validate_original_and_all_approved_zero_legs_have_no_accounting_effect`。显式无会计效果，凭证修订和 Posted 零写。 |
| 正向，一个 Owner 重复原 Envelope | `WP1114_two_PostgreSql_connections_replay_original_and_alias_without_duplicate_event`。双真实 PostgreSQL 连接，同运输和业务同体别名共用原 Event。 |
| 反向，单号存在不代成功，未知合同不随意 AutoPost | 单号匹配的旧 Posted 凭证与新待验证收件各自独立。未知自动枚举被拒。原生预留 Journal ID 的旧写旁路经数据库拒绝。 |
| 反向，已有成功腿不改金额或政策 | `WP1114_unresolved_plan_blocks_readiness_then_original_successful_leg_freezes_amount_and_policy`，模拟下游已提交正式腿链接，两项变更均拒，原状态及原 Plan 不动。 |

## 入口与恢复

| 入口 | 信任和返回 |
| --- | --- |
| `POST /internal/finance-gl/sources/v1` 与 `GET /internal/finance-gl/sources/v1/{transportEventId}` | 复用 Main 服务身份当前鉴别，使用独立 `GlSourceIntake` 范围登记。首次收据 201，原运输 200，待核 202，确认中止按原包重试，提交结果未知保原运输 ID；不可见或缺失同体 404，已占键异包须先过原件读门。 |
| `GET /api/fin/gl/v1/options`，`journals`，`journals/{id}`，`journals/{id}/revisions/{revision}` | 当前凭证菜单、租户全量、字段读取及账套成员。选定账套经 `X-Finance-Ledger` 提交，服务端核实际环境和成员关系。原修订从固定快照返回。 |
| `GET /api/fin/gl/v1/master-selections` | 复用当前财务主数据查看、字段及有效版本判定；输出只含显示值和安全定位符。 |
| `POST /api/fin/gl/v1/journals` 和 `journals/{id}/revisions` | IAM 同事务判 `fin-journal:add` 或 `fin-journal:revise`；同主体、账套、原命令键和原正文重放可查已提交结果。原头变化 412。 |
| `GET /api/fin/gl/v1/sources`，`sources/{id}`，`events/{id}`；`POST /api/fin/gl/v1/events/{id}/prepare` | 当前 GL 普通读门加来源 Owner 当前披露权。准备另需 `fin-journal:prepare`，业务源、政策、期间、原收据、计划头均在真实事务核定。 |
| `GET /api/fin/gl/v1/commands/{id}` | 按当前主体原键及原对象的普通读权恢复。无读权与缺键同体，历史科目当前披露权也被重核。 |

新 API 在 `GlJournalControllerV1` 执行，旧 `JournalEntryController` 的请求、路由、返回及正常旧用途继续由原实现承担。对已被本卡账务原件预留的准确 Journal ID，数据库拒绝经旧凭证表新增或变更；普通旧单号与枚举已登记的旧 writer 继续原路径。旧自动入口仅新增未定义来源枚举的显式拒绝。本地 PostgreSQL 前滚不重写存量，原件新 schema 的授权依据原业务表直接 ACL 加原 schema USAGE；新函数收回 PUBLIC 及具名非 Owner 直授。已结期不改变状态，草稿和实际过账继续区分。

原件门使用已批准的 `FinancePolicyOwnerV1` 政策和仓内实际 `GlAccountWorkflowOwnerV1`。接收、编排和账套浏览由服务 API 调用。制造成本、库存、应收、应付等来源须提供与封闭 Envelope 精确相等的完整业务核心、政策／合同以及专业腿依据。当前 Main 的旧记账入口和单号没有这些原件。测试仅在命名的 PostgreSQL 夹具注入隔离模拟来源。生产者未获登记时拒绝。已登记生产者的准确权威来源暂未核实时，保存待验证收件，零事件和过账。`GL_SOURCE_RECORDED` 只在核对成功后同事务写入。每个有权 NA 的腿保存独立不可变无会计效果收据，保留对应计划、源、规则、决策及计算依据。

## 原 AC 和剩余出口

表中「本卡」只覆盖列出的接收、准备、草稿和查询行为，统一的原验收台账由总控复核。

| 原 AC | 本卡证据或当前边界 | 剩余归属 |
| --- | --- | --- |
| AC-01-01、02、03，AC-R1-16 | 双连接验证同运输重放和业务同核心别名，保留两份原运输。异体冲突与原事实绑定。已过账前驱缺准确更正引用时拒第二个正向事件。 | 真实源发布及更正调用经 WP11-15 → WP11-16 → WP11-17 消费。 |
| AC-01-04、05、06 | 无来源原证时待验证，缺腿时 UNRESOLVED。可信环境／账套／模式／租户在门前比对，单号与旧凭证不构成成功。 | WP11-62 补准确 AR 义务、资金和核销证据，WP11-16 负责 Completion 实际证明。 |
| AC-02-02、03、04、05，AC-R1-10 | 完整规则腿集，无证保缺项，有授权的 NA 附独立无会计效果收据。全 NA 明确无会计效果，成功腿和已经就绪计划冻结。 | WP11-15 冻结活动审批，WP11-16 将 READY 校验接入真正过账门；合账后验全部适用腿。 |
| AC-02-01、06 | 保留计划全集、稳定凭证与结果身份。 | WP11-16 完成、部分完成和独立 Receipt；WP11-17 当前反向投影。 |
| AC-03-01～10，AC-R2-04 | 草稿保留原修订与 makers，作为准确审批的输入。 | WP11-15 和 WP12-07 送审冻结、OA I0/I1 原包、两种终态、决定链、应用锁序与回执，真正过账再交 WP11-16。 |
| AC-04-01～07、09、10，AC-R1-04～07，AC-R2-01～03 | 新路径准备只引用公开生效政策，金额与汇率使用各自原精度，关闭期间保存草稿遵守共同门，主数据定位符不授权过账。 | WP11-16 确定 FM 原 UTC／摘要、两批及多用途原结果、第二批回滚、全部守门和真过账。WP11-15 保留送审摘要／快照。 |
| AC-04-08 | 原运输及业务核心按内容查重，变金额冲突，已成功腿的原 Plan 不能重写。 | WP11-16、WP11-17 验证原真实 Posted 与新更正请求的接口一起工作。 |
| AC-05-01～08，AC-R1-08、09、11、12 | 本卡草稿／Prepare 保原键、原正文、原计划和查回范围。确认中止整笔重试，结果未知按当前读权查原件。 | WP11-16 实现真实 LegResult、失败恢复、worker epoch、来源流缺口及 Completion 查回；WP11-17 接反向后恢复。 |
| AC-06-01～10，AC-R1-01、13、14、15 | 封闭入站没有任意反向腿，源前驱与更正引用原件固定。 | WP11-17 OA 独立反向资格、成对原账事实及精确冲销；WP11-16 提供真实 Posted 原关系。 |
| AC-07-01、02、03、04、06 | 草稿及计划原修订保留固定版本，当前披露规则独立，UI 拒迟到回执和授权变化。 | WP11-17 提供完整历史 Ledger、实际 Posted／逆向原件和下载重鉴权；WP11-62 提供 AR 历史 Cut。 |
| AC-07-05、07、08、09 | 当前列表为范围内最近记录，缺现有权威证据时不补造历史。旧表按原职责运行。 | WP11-17 补固定快照所有页与来源影响查询，WP11-62 补 AR `LEGACY_UNPROVEN` 目录。WP14-06／08／09 分别补闭环验收、撤权恢复和旧写者演练。 |
| AC-R1-02、03 | 原生科目 `SELECT`、绑定当前主体与修订的 `KEEP`、原版本显示及失权遮罩，送审资格另核。 | WP11-15／16 扩展送审和实际 FM 采用。本卡原件来源证据仍由对应真实专业 Owner 核定。 |

### 任务定义中的直接下游

| 下游 | 交接内容 |
| --- | --- |
| WP11-15 · [依赖 WP11-14](../../task-definitions.json#L22562) | 接 `GlSourceApplication` 的完整计划、稳定 leg/journal/result、冻结的准确修订、makers、原命令结果。另加活动审批、OA 决定和独立应用。其下游 WP11-16（[依赖 WP11-15](../../task-definitions.json#L22644)）实现实际 Post/Completion，WP11-17（[依赖 WP11-16](../../task-definitions.json#L22722)）接整腿冲销及历史。 |
| WP11-62 · [依赖 WP11-14](../../task-definitions.json#L26441) | AR Owner 发布准确来源及历史 Cut，完整目录／吸收需要原证，接入 `IGlSourceOriginalOwnerV1`，不得用单号补造。 |
| WP14-06 · [依赖 WP11-14](../../task-definitions.json#L31121) | 验证财务原义务、退货纠正与关账闭环，核对各仓准确产物、GL 原键／结果及独立源效果。 |
| WP14-08 · [依赖 WP11-14](../../task-definitions.json#L31743) | 隔离环境验证跨域撤权、未知提交、迟到结果与各 Owner 原键恢复链。 |
| WP14-09 · [依赖 WP11-14](../../task-definitions.json#L32153) | 独占副本演练 PostgreSQL 前滚、旧 writer 切换、应用回退及原数据核对。真实库／生产切换和 PrimaryWriter 启用另需授权。 |

## 共用文件与主线对照

| 文件或入口 | 固定主线与候选对照 |
| --- | --- |
| `JournalEntryService.cs` | 旧 `JournalEntry` DTO、正常已定义来源及 WP11-08 期间语义沿用。候选仅对未定义 `VoucherSource` 取 `GL_SOURCE_CONTRACT_UNPROVEN`，依据本卡禁止未知 AutoPost。新迁移也防止旧 writer 使用 native 已预留 Journal ID，两者各具反例。 |
| `JournalEntryView.vue` 和 `JournalEntryController.cs` | 旧页面增加专业面板入口，旧组件交互与请求合约沿用。旧控制器无差异，新的封闭 DTO 仅从 `/api/fin/gl/v1/**` 解析。 |
| `FinancePolicyOwnerV1.cs`、`GlAccountWorkflowOwnerV1` | 新增消费读取前者以准确政策和合同双核，后者新增单独 partial 实现使用选择／历史。W699 的批准合同及成本采用和既有科目用例继续作为基线。 |
| `Program.cs`、`GlJournalPermissionSeedV1.cs`、`I18nFinScreenSeed.cs` | 增加明确新 Owner、独立服务登记、字段和范围定义、两项新动作与文案。`prepare`／`revise` 只声明，管理者须按租户赋给角色。原动作和角色种子保持原语义。 |
| `IdentityDirectoryCoreCatalogV1.cs` | 开工固定主线尚无逐对象目录。采用旧过渡指纹规则，用真实迁移目录投影排除本卡 schema、触发器及迁移登记后复得固定主线的批准值。MAIN-HEALTH-05 的合并顺序由总控按卡处理。 |
| `OwnerPermissionRoutes.cs` | 专业浏览器和可信服务入口分别按 HTTP 方法及路由登记。现有反射基线用例不改断言。 |
| `PostingRuleSeedTests.cs`、`StockFinBridgeTests.cs`、`FinBridgeHookTests.cs`、`FinCostServiceAdapterTests.cs` | 原断言全部保留。四个既有回归夹具补 WP11-08 要求的模拟批准期间。库存、出货和规则按原模拟业务日。旧 MES 结转及外注适配按其主线契约的执行日补前置原件。 |

交付前远端已推进到 `2b3b1b4a6db1e00be7288ea16ec3eecd70ed5d1e`（MAIN-HEALTH-05，#1385）。检查两侧自派工基线起的变更，唯一重叠是 `IdentityDirectoryCoreCatalogV1.cs`，三个 GL 互斥入口无重叠。#1385 已新增逐对象目录，并将 `IdentityTenantPostgresTests` 的旧 ERP 夹具切换到正式的分段迁移。固定派工树的测试结果保留原口径，合并后目录按派工卡由总控重新生成与核验。最新分支路径记录在 `final-baseline-scope.json`。

## 执行自查表 A–G

表中路径相对于仓库根目录。测试对应原始 TRX 和前端摘要见验证章节。

| 项 | 证据与边界 |
| --- | --- |
| A1 | `CP6.Tests/Erp/GlJournalNativeEntryPostgreSqlTests.cs:24` `WP1114_actual_http_original_conflict_and_same_404_after_ledger_access_is_revoked` 比较脱离账套范围、已存在无账套权、缺失三类响应正文。`CP6.Tests/Fin/GlSourceApplicationPostgreSqlTests.cs:27` 验证跨租户和模式隔离，同文件 `WP1114_closed_period_draft_preserves_all_makers_exact_amount_and_original_read_disclosure` 验证字段遮断和缺键同一业务错误。 |
| A2 | `CP6.Core/Services/Fin/GlSourceApplication.cs:125` `OpenLedger` 先过菜单、字段、范围和账套门，`Replay` 再核准确 Event／科目原件披露。`WP1114_actual_http_original_conflict_and_same_404_after_ledger_access_is_revoked` 覆盖原键、异体冲突和详情。真实 HTTP 逐字节比较，未做网络时延统计。 |
| A3 | `CP6.WebApi/Controllers/Fin/GlJournalControllerV1.cs:115` 新旧 IAM 读取使用 Main 当前权限来源；新专业入口统一经 `OpenLedger` 和 `RequireOrdinaryRead`。业务范围有额外专业 Owner 当前披露。`WP1114_actual_http_original_conflict_and_same_404_after_ledger_access_is_revoked` 验证动作撤销后只读续查和账套撤权。 |
| A4 | `CP6.Tests/Fin/GlJournalPermissionAttributeTests.cs:11` `WP1114_professional_and_source_routes_use_current_owner_guards` 逐 HTTP 方法和模板检查。已有主线权限豁免基线未改。 |
| B1 | `CP6.Persistence.PostgreSql/Migrations/Core/20261206140000_GlSourceApplicationV1.cs:126` 旧表守门只比准确 native ID。`WP1114_forward_derives_original_acl_and_preserves_legacy_voucher` 保持既有凭证摘要，`WP1114_unresolved_plan_blocks_readiness_then_original_successful_leg_freezes_amount_and_policy` 验证 native ID 不能绕到旧 writer。 |
| B2 | 不适用。`CP6.WebApi/Controllers/Fin/JournalEntryController.cs:53` 的旧请求模型和绑定完全沿用。`GlSourceContractV1.cs:84` 封闭 DTO 位于新路由，未加到旧接口，迁移守门保持按已登记 ID 判定。 |
| B3 | `JournalEntryService.AutoPostAsync` 对未定义枚举拒绝 `GL_SOURCE_CONTRACT_UNPROVEN`，来自原卡反验收；`WP1114_pending_receipt_can_validate_original_and_all_approved_zero_legs_have_no_accounting_effect` 验证无有效来源时的传统单号和未知枚举行为。 |
| C1 | `CP6.Core/Services/Fin/GlSourceContractV1.cs:22` 运输和账套使用类型化 UUID，库索引原生 `uuid`。`cp6.web/src/views/fin/glJournalDraft.ts:57` 统一转换外部 UUID 值用于比较，`glJournalDraft.spec.ts` 验证匹配。 |
| C2 | `CP6.Core/Services/Fin/GlSourceContractV1.cs:143` 对外 Envelope 的 UUID 使用主线小写 D 格式，旧路由仍沿原生绑定。`WP1114_closed_wire_rejects_unknown_events_duplicate_fields_and_non_exact_amounts` 验证严格边界。 |
| C3 | `CP6.Tests/Fin/GlSourceApplicationPostgreSqlTests.cs` `WP1114_closed_wire_rejects_unknown_events_duplicate_fields_and_non_exact_amounts` 拒上送大写运输 UUID；`glJournalDraft.spec.ts` 匹配结果方合法 UUID 的大小写值。 |
| D1 | `CP6.Persistence.PostgreSql/Migrations/Core/20261206140000_GlSourceApplicationV1.cs:152` 清理功能直授，`:177` 从直接 ACL 派生各表授予。`WP1114_forward_derives_original_acl_and_preserves_legacy_voucher` 验证未获原 schema USAGE 的角色无权。 |
| D2 | 同迁移 `:158` 按主业务操作、记账凭证和凭证分录分别映射。`WP1114_forward_derives_original_acl_and_preserves_legacy_voucher` 验证仅能读政策者不能读命令原结果，`posted_legs` 新角色只继承对应读权。 |
| D3 | `CP6.Tests/Fin/GlSourceMigrationPostgreSqlTests.cs:17` `WP1114_forward_derives_original_acl_and_preserves_legacy_voucher` 直接查 ACL，覆盖 PostgreSQL 默认授予清理、纯成员组有效的读写、撤组失权。 |
| D4 | 同迁移 `Down` 明确拒倒退。`WP1114_forward_derives_original_acl_and_preserves_legacy_voucher` 固定数据库前后对旧凭证全集规范表示取同一 SHA-256。 |
| E1 | `cp6.web/src/views/fin/glJournalDraft.ts:85` 按 `identityStamp` 绑定原键和原正文，在会话存储中恢复。`GlJournalDraftPanel.spec.ts` 「当前身份变化时丢弃迟到回执和旧表单」。 |
| E2 | `cp6.web/src/views/fin/GlJournalDraftPanel.vue` `write` 在重发前重新标记待查，只有确认回滚才能替换草稿，匹配真实结果才清相应记录。`GlJournalDraftPanel.spec.ts` 「确认中止可按原键重试，重试丢回包会重新保护待查原件」。 |
| E3 | 同面板 `ticket`、`active`、`accept`、`loadAccounts` 重核当前账套／页签／请求标记及身份。`GlJournalDraftPanel.spec.ts` 「保存丢回包后按原键查询，匹配结果才清理原提交」和身份切换用例。 |
| E4 | `glJournalDraft.ts:124` `replaceGlDraft` 统一处理。新建、打开历史、关闭、换账套、切来源页签、编辑字段和日期、换科目、增删行都经过同一判定。身份变化经 `clearGlDraftAuthority`，结果成功才经 `finishGlDraft`。面板按钮用例覆盖换新、关闭、切页签、身份变化，恢复存储单测覆盖拒替换未知和迟到回执。 |
| E5 | 面板 `write` 按服务状态和错误码显示 i18n。已确认未写的回滚不展示「查询原结果」，显示业务原因和允许重试；未知保原键和查询入口。`GlJournalDraftPanel.spec.ts` 确认中止与重试丢回包用例。 |
| E6 | `glJournalDraft.ts:53`、`:67` 用自身属性、非空和有限安全整数比对。两侧同缺及单侧缺、继承属性、空值与非有限数由 `glJournalDraft.spec.ts` 覆盖。字段盘点见下表。 |
| F1 | `CP6.Core/Services/Fin/GlSourceApplication.cs:23`、`:193` 要求外层 PostgreSQL 事务，参加者无内部提交。`WP1114_confirmed_abort_retries_and_lost_commit_recovers_the_original_native_draft` 在写命令终态前故障，外层回滚后只留重试的原件。 |
| F2 | `CP6.Tests/Erp/GlJournalNativeEntryPostgreSqlTests.cs:145` `WP1114_confirmed_abort_retries_and_lost_commit_recovers_the_original_native_draft` 注入 40001 和提交回包丢失，原键查回，修订仍只一份。 |
| F3 | 本卡无 FIN-MASTER 正式分批写入、资金或库存消耗，第二批真实采用归 WP11-16。`WP1114_unresolved_plan_blocks_readiness_then_original_successful_leg_freezes_amount_and_policy` 验证一腿 NA／另一腿未证时整体未就绪，`WP1114_confirmed_abort_retries_and_lost_commit_recovers_the_original_native_draft` 验证末尾失败整事务回滚。 |
| G1 | 上文「任务定义中的直接下游」列出五条直接依赖，以及至 WP11-16／17 的间接边。 |
| G2 | `CP6.Tests/Erp/GlJournalNativeEntryPostgreSqlTests.cs:79` `WP1114_manual_draft_consumes_real_finance_master_selection_and_keeps_exact_history_after_suspend` 使用真实 Main 财务科目 Owner、WebApi 和 PostgreSQL；实际下游接入独立交付。拟制专业源原件限测试。 |

### E6 回执比较字段

| 字段 | 意图端 | 结果端 | 缺字段处理 |
| --- | --- | --- | --- |
| `command`、`commandId` | 原提交命令自身属性，非空 UUID | 返回的自身 `commandId`，值相同 | 拒应用，保存待查原记录。 |
| `expectedRevision`、`revision` | 自身属性，有限非负安全整数 | 自身 `revision` 等于原头加一 | 任一缺失、非有限或修订不符均拒。 |
| `target` | 新建显式 `null`，原头必须为 0；修订是自身的对象 | 新建只接受第 1 修订；修订要求与同一对象匹配 | 意图没带目标属性不能等同于新建。 |
| `journalId`、`eventId` | 修订目标带二者；新建由服务端分配 | 二者都是自身非空 UUID，修订按规范值与目标一致 | 缺任一个不应用，即使两侧同缺。 |
| `kind`、`state` | 当前操作期望完成并存为草稿 | 自身值必须分别是 `COMPLETED`、`DRAFT` | 无字段或非终态不清原提交。 |
| `identityStamp`、账套、页签、请求轮次 | 取原操作和当前页面 | 通过发起该响应的请求上下文重新核验 | 任一失配，成功及错误都丢弃。 |

## 验证口径

受影响选择器按 `affected-source-filters.json` 列出完整类和方法。`affected-shards.json` 是实际后端命令输入。范围含凭证／自动凭证、应收与应付、银行、汇兑、库存、出货、外注、MES、OA 回调、期间及相关资产、权限／种子、财务政策与 FIN-MASTER、本卡新用例和非动态身份目录。已有测试沿用其各自夹具，本卡的新数据库验收使用隔离 PostgreSQL 18。未运行全量及泛订单改价组。

PostgreSQL 用 55471，恢复夹具用 55472，独立租户连接夹具用 55473。测试 HTTP 及专用库存财务／凭证审批／采购匹配设置在 55474–55479，W642 可配置中继为 55479。两次预检在编译阶段停止，仅用于补齐旧宿主和中继的实际端口限制。正式受影响组随后按固定树启动。

| 未跑组或用例 | 原因 |
| --- | --- |
| `IdentityDirectoryConfiguredHttpMatrixTests`、`IdentityDirectoryConfiguredHttpPostgresTests`、`IdentityDirectoryHttpPostgresTests` | 未跑，原因：席位并行。夹具使用动态 HTTP 监听。 |
| `W636_lost_stock_and_finance_commit_receipts_recover_once` | 未跑，原因：席位并行。旧中继使用端口 0 或固定 57114／57115。 |
| `W620_lost_producer_and_FIN_commit_acknowledgements_recover_one_event` | 未跑，原因：席位并行。旧中继固定使用 56937 和 56938。 |

受影响组固定在树 `438241c22e31cc0172d2a4523f5b060eebda1b7e`。后续候选树 `f0394d2a8142b2ecd2ff179f4a0757b4549ce863` 补四个旧测试夹具的八行期间准备，将目录投影用例移到单独迁移的数据库，并修正浏览器 UUID 比较语法及科目选择事件参数类型。共享数据库里的旧库存专用安装会改变 Core 目录探针的输入，两个固定指纹及原断言保持原值。`final-verification-delta.diff` 记录这两棵树的差异。未受影响的已成功结果按原输入复用。针对旧夹具、目录探针及 Vue 的复验按 `closeout-checks.done.json` 和 `web-final.done.json` 核对。

| 固定主线回放 | 对照结论 |
| --- | --- |
| 四个旧期间夹具的 15 个失败用例 | 固定派工树原程序逐项复现相同错误。补齐既有批准期间后该四组通过，产品旧入口和旧断言保持原语义。 |
| `IdentityTenantPostgresTests` 的 5 项 ERP 首装预检 | 固定派工树以 55473 独立复现，五项逐条错误文本一致，都止于 `ErpTenantRowSecurityV1.cs:110`。当前远端 #1385 已改用正式分段迁移准备，采用新主线夹具后的组合验证由总控复核。 |
| Core 新目录／投影目录 | 独立库探针通过候选完整指纹 `338df21b3a11afdfa45c05866f60973bd14e4572c4aadb4babf342ed9af499ce`，剔除本卡新 schema、触发器和迁移登记后等于派工主线 `38a79496ef3a1c7e519315b554dcb8b7537db1941fdb3261ceec0e0c8b1a4bc4`。原件 `identity-catalog-projection-run.json`。 |

主线精确对照 20 项，固定树 `ac505154f0ecc36df72a6f2a558a398935284105`，逐项证据在 `mainline-regression-cases.json`。

## 验证结果

| 运行原件 | 通过／失败／跳过 | 退出码 | TRX SHA-256 |
| --- | --- | --- | --- |
| `affected-finance.trx` | 513／22／0 | 1 | `91bb4c41e19decd632996609fef7ed13998a75a463d002569bd1920d5d067994` |
| `affected-identity-directory.trx` | 14／0／0 | 0 | `fb7901842fadd7e6aba4466b8ce5b1c3ebdd429999879d60f88978020b53ef9d` |
| `affected-identity-authorization.trx` | 6／0／0 | 0 | `83d87a6d1ede3864f2acda9c7302488f8285359d9d4f02223197a01872092d2d` |
| `affected-identity-functions.trx` | 2／0／0 | 0 | `5164f103f2264853a5ef019148fb2019b73b09e5e24eb0d1ec89ed2065ee145a` |
| `affected-identity-installation.trx` | 1／0／0 | 0 | `cd721c6989c1a160f0723f9cb80f8411f63fd5e6403f4e496fb9cc51625bbbe9` |
| `affected-identity-recovery.trx` | 1／0／0 | 0 | `0acb2c363f53fa43ae8e0d20cf10d9b8890f68566c5833c4aaf0c0d0237af2c8` |
| `affected-identity-tenant.trx` | 0／5／0 | 1 | `c187b0e668779b8d3987444c37c07ef75f6ba7b539730f29d694cb5c0f2913e8` |
| `isolated-login-retry-1.trx` | 1／0／0 | 0 | `ecff0c1020a27a6f90b9d8084f9f702db31bd17d31e129d386790bc70384516b` |
| `isolated-login-retry-2.trx` | 1／0／0 | 0 | `c5a874b147ace26b53c306d76911eded40a7eb4c8b7b8bd44ed63c1c282d7fb7` |
| `isolated-login-retry-3.trx` | 1／0／0 | 0 | `bb21fb2168eada2097f31d8e355188c22ae143dd5f138c1b26731351e265612c` |
| `isolated-login-retry-4.trx` | 1／0／0 | 0 | `ad29d09d2a8c5ac69f50e3bb776e139063a89c37593a5f5e0ffb358c441d7bd7` |
| `isolated-stock-retry-1.trx` | 0／1／0 | 1 | `e57e738108591f27bbfabfdce0a65f197302f3690119b7ebbf6d35039128ca3d` |
| `isolated-stock-retry-2.trx` | 1／0／0 | 0 | `177c1559c0eb938017f953f1b4cc1107340d2534d5b36c13b1f221fb8f043176` |
| `fixture-acceptance.trx` | 32／0／0 | 0 | `8f691fa57a76223bc427947a01dd0991b865b26fe58303a7664e1e3f9b94729a` |
| `mainline-regression.trx` | 0／20／0 | 1 | `0494246b012cbfa2e2c7ac8af65812f47968dbf285ad4d3fed7250f21ff4edcf` |

按用例名复核后端共 564 项，通过 558、失败 6、跳过 0。原始失利和复验各自保留，固定主线对照单独统计。

候选前端 Vitest、vue-tsc、Vite build 的退出码依次为 0、0、0。原件阶段为 `web-final`。

## 回归归属与交付状态

- 四个登录超时用例分别隔离复跑，通过 4 项。W642 库存原生回包恢复在独立数据库通过。
- W642 旧布局升级在全集止于 `StockReadStorageV1.cs:92`，隔离候选运行止于旧 API 未就绪。MAIN-HEALTH-01 归属记录曾记录同一布局预检的间歇失败。固定主线同范围隔离对照由 `mainline-stock-layout.done.json` 记录。
- 受影响结果按用例名合计 564 项，通过 558 项、失败 6 项、跳过 0 项。五项 ERP 租户安装预检在派工固定主线上逐项复现同一错误，另一项为上述 W642 旧布局验证。动态 HTTP 与中继排除项另见端口表。
- 本卡目录投影复验通过，原件为 `fixture-acceptance.trx`。身份目录读取、授权、业务函数、CLI 安装及恢复各组全部通过。
- `web-final.done.json` 记录最终前端 Vitest、vue-tsc 与 Vite 构建。收尾阶段任务以 `mainline-stock-layout.done.json` 为完成标志，临时构建／数据库目录删除结果以 `cleanup-owned-work.done.json` 为准，正式 TRX 在执行根目录中保留。
- 本地提交为总控复核使用，DEV-2 租约继续登记为 `CP6:WP11-14`。没有向远端写入分支、PR、Actions、环境或实际数据库。

## 改动文件

- `CP6.Core/Persistence/Tenancy/IdentityDirectoryCoreCatalogV1.cs`
- `CP6.Core/Services/Fin/FinancePolicyOwnerV1.cs`
- `CP6.Core/Services/Fin/GlAccountWorkflowOwnerV1.JournalDraft.cs`
- `CP6.Core/Services/Fin/GlDraftSelectionsV1.cs`
- `CP6.Core/Services/Fin/GlPostingPlanV1.cs`
- `CP6.Core/Services/Fin/GlSourceApplication.cs`
- `CP6.Core/Services/Fin/GlSourceContractV1.cs`
- `CP6.Core/Services/Fin/GlSourceStoreV1.cs`
- `CP6.Core/Services/Fin/JournalEntryService.cs`
- `CP6.Persistence.PostgreSql/GlJournalPermissionSeedV1.cs`
- `CP6.Persistence.PostgreSql/Migrations/Core/20261206140000_GlSourceApplicationV1.cs`
- `CP6.Tests/Erp/GlJournalNativeEntryPostgreSqlTests.cs`
- `CP6.Tests/Fin/FinBridgeHookTests.cs`
- `CP6.Tests/Fin/GlJournalPermissionAttributeTests.cs`
- `CP6.Tests/Fin/GlSourceApplicationPostgreSqlTests.cs`
- `CP6.Tests/Fin/GlSourceMigrationPostgreSqlTests.cs`
- `CP6.Tests/Fin/PostingRuleSeedTests.cs`
- `CP6.Tests/Fin/StockFinBridgeTests.cs`
- `CP6.Tests/OwnerPermissionRoutes.cs`
- `CP6.Tests/Pur/FinCostServiceAdapterTests.cs`
- `cp6.web/src/views/fin/glJournalDraft.spec.ts`
- `cp6.web/src/views/fin/glJournalDraft.ts`
- `cp6.web/src/views/fin/GlJournalDraftPanel.spec.ts`
- `cp6.web/src/views/fin/GlJournalDraftPanel.vue`
- `cp6.web/src/views/fin/JournalEntryView.vue`
- `CP6.WebApi/Controllers/Fin/GlJournalControllerV1.cs`
- `CP6.WebApi/Controllers/Internal/GlSourceIntakeControllerV1.cs`
- `CP6.WebApi/Program.cs`
- `CP6.WebApi/Seed/I18nFinScreenSeed.cs`
- `docs/development/evidence/WP11-14/DELIVERY.md`
