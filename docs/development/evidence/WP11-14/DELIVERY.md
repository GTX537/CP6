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

## R1 · 合并 MAIN-HEALTH-05 并重新生成 Core 审查目录

执行记录位于 `D:/CP6-test-artifacts/WP11-14/exec-20261206T165821Z/`。总控派工从 2026-12-06 16:58:21 UTC 起算，停模线为 18:28:21 UTC。DEV-2 以 `CP6-EXEC` 接续，WP02-10、WP02-13（含 WP02-13b）、WP11-04、WP11-08、WP11-10 均已交付。原任务定义中的封闭来源、完整计划和手工草稿合同与本报告原 AC 及下游边继续适用。

`28cbc2996057747cb708e7f496e5474224863156` 的树为 `cda7142297a13d8d02b29f28979674a3bbadee45`。第一父提交为原候选 `f3e02dbc089a1009efe5193e7009210d5c991fa8`，第二父提交为已核实的远端主线 `2b3b1b4a6db1e00be7288ea16ec3eecd70ed5d1e`。合并只有 `IdentityDirectoryCoreCatalogV1.cs` 一处冲突，取主线文件，逐对象审查目录实现与主线 Git blob 相同。原候选的旧过渡批准常量在此合并中移除。

### 审查目录增量与授权

在新的隔离 PostgreSQL 18 上以端口 55471 设置 `CP6_CORE_REVIEW_OUTPUT`，执行 `IdentityDirectoryCoreCatalogPostgresTests.Reviewed_catalog_matches_packaged_migrations`。重放范围为打包的 Core 和 IdentityPriority 迁移。原有目录条目逐条相同，新增以下对象。

| 类别 | 对象 |
| --- | --- |
| 迁移历史（324 → 325） | `20261206140000_GlSourceApplicationV1` |
| 函数（722 → 723） | `cp6_fin_journal_v1.guard_legacy_journal()` |
| 触发器（2343 → 2356） | `cp6_fin_journal_v1.allocations.immutable` |
| 触发器 | `cp6_fin_journal_v1.commands.immutable` |
| 触发器 | `cp6_fin_journal_v1.events.immutable` |
| 触发器 | `cp6_fin_journal_v1.inbox.immutable` |
| 触发器 | `cp6_fin_journal_v1.journal_revisions.immutable` |
| 触发器 | `cp6_fin_journal_v1.legs.immutable` |
| 触发器 | `cp6_fin_journal_v1.no_effect_receipts.immutable` |
| 触发器 | `cp6_fin_journal_v1.plans.immutable` |
| 触发器 | `cp6_fin_journal_v1.posted_legs.immutable` |
| 触发器 | `cp6_fin_journal_v1.receipts.immutable` |
| 触发器 | `cp6_fin_journal_v1.source_conflicts.immutable` |
| 触发器 | `cp6_fin_journal_v1.source_outbox.immutable` |
| 触发器 | `public.Fin_JournalEntry.gl_native_journal_guard` |

十二个 `immutable` 均调用既有 `cp6_main_owner_v1.immutable()`，最后一项调用新函数。迁移第 151–157 行撤销 PUBLIC 的函数授权，并从 `aclexplode(proacl)` 逐角色撤销具名非 Owner 直授。生成目录按 `aclexplode(coalesce(proacl, acldefault('f', proowner)))` 记录非 Owner ACL，新函数的 `nonOwnerAcl` 为 `[]`，PUBLIC EXECUTE 与具名非 Owner 直授均为零。原件为 `catalog-equivalence.json`。

`IdentityDirectoryDependenciesV1.json` 生成内容与主线 Git blob 字节相等，SHA-256 均为 `0155b8975907d4dd25a70e396a1e70e90552299aa16c2638a32480e504c338dd`。首次比较将 CRLF 的工作区检出文件与 LF 的生成文件直接比较，脚本停在写入目录前。换用主线 Git blob 复核后继续，生成器原件沿用同一次运行。生成后旧整库摘要为 `338df21b3a11afdfa45c05866f60973bd14e4572c4aadb4babf342ed9af499ce`，与原候选的实测批准值一致。

### 测试断言对照

| 检查 | 原取得方式 | R1 取得方式 |
| --- | --- | --- |
| 前序目录和投影 | 反射取得私有 SQL，从迁移后结果投影出前序旧摘要 | 在前序迁移的隔离库读取前序目录和旧摘要，应用 GL 迁移后再次通过 `ReadAsync(..., measureLegacy: true)` 读取。移除 GL 迁移记录、GL schema 的新对象及 `public.Fin_JournalEntry.gl_native_journal_guard` 后，要求与前序目录逐对象相等。保留前序批准摘要 `38a79496ef3a1c7e519315b554dcb8b7537db1941fdb3261ceec0e0c8b1a4bc4`。 |
| 迁移后准入 | 原 `MatchesAsync` 检查完整旧批准摘要 | `DescribeDifference(ReviewedCatalog, after)` 必须返回空，检查完整嵌入目录。 |
| 原凭证与 ACL | 旧凭证摘要、PUBLIC 与成员直授、业务组读写和撤组失权 | `WP1114_forward_derives_original_acl_and_preserves_legacy_voucher` 的原件查询与断言逐字保留。 |

全仓按指定掩码工具复查两个移除的私有名，源码搜索无命中。R1 相对合并提交的可执行差异集中在嵌入 JSON 与上述迁移测试。前端路径与原候选一致，沿用 `exec-20261206T135146Z/web-final.done.json` 的 Vitest、vue-tsc、Vite 构建结果。动态身份 HTTP 和端口 0 用例未跑，原因是席位并行。当前验证不含全量及其他 OrderPriceCorrection 慢用例。

### R1 验证与固定主线对照

候选常规受影响集 174 项。按用例名合入独立夹具补跑和一次 15 秒登录超时复测后，173 通过、1 失败、0 跳过。目录生成 1 项和 W642 三次单独列账。

首次身份目录及 ERP 批次将不同测试集合放到了同一拥有者根目录，39 项被夹具初始化的目录防复用规则拦截，未进入用例主体。保留原 TRX，按测试类分配新根目录补齐这 39 项，全部通过。ErpTenantPostgresTests 10 项、IdentityTenantPostgresTests 原 5 项均通过。

候选期间组初跑 39 通过、1 失败。后者在 Login 触发 15 秒超时，单独复测同名方法两个参数场景均通过。主线对照使用固定 Git 树 `ca91c359d8f3295c27f8f8edc04f1a1b963fc97f`。第一次 tar 解包返回非零，改用临时 Git 索引核对树并导出同一提交后运行，前序候选证据沿用。

| 分组或证据 | 通过／失败／跳过 | 夹具初始化拒绝 | TRX SHA-256 |
| --- | ---: | ---: | --- |
| `baseline/control-1` | 2／0／0 | 0 | `e780e70ed19762e6fb5b92749b8dab2394828d52d26ccd8d400c0d25cd1b28b6` |
| `baseline/control-2` | 1／0／0 | 0 | `ddc8be2d2a03e5868868e01a226d4f8cd0951241f5b0a222a86769974a0e7fe7` |
| `baseline/w642-1` | 1／0／0 | 0 | `eaa3c8a0617d26332284f2458a325bf850ea992266833b971f116c19e34ca5f5` |
| `baseline/w642-2` | 1／0／0 | 0 | `b8ed023d4554ac4ef846d08c4aee576df101ec6477ede4bf3b7e1b51e8d701af` |
| `baseline/w642-3` | 0／1／0 | 0 | `b0944c772daaccd1c0f99c8fed5921b0833c2561af23d59de28b032e0c850482` |
| `candidate/core-catalog` | 5／0／0 | 0 | `6f9a5f55815d060f4a256d578c11c1194e6f08626a4a4a2524e76e3445fb1de2` |
| `candidate/erp-tenant` | 5／10／0 | 10 | `4e074e1d4e82663b0642efe8fcfe2bbc5e4f8a1a205523517217d4c62d746640` |
| `candidate/fiscal-period` | 39／1／0 | 0 | `d53334194610abf68ba0f76a2af6e27b3e90a93f2e6639276f81cf80cdaedb8c` |
| `candidate/fixture-1` | 11／0／0 | 0 | `0344e8a5c0c93a4d659f9dc7b6ebe5ad9857e954cc76841f4a0cdc88495320b9` |
| `candidate/fixture-2` | 10／0／0 | 0 | `e14523b4ce0496c2093c1c0b2f144b5da8360cc5c20158279a9215008660d90d` |
| `candidate/fixture-3` | 2／0／0 | 0 | `494cf78a4adbcb1dc9cfe6a95580d5ef413f687c61475cb45ac99fdae06802bd` |
| `candidate/fixture-4` | 1／0／0 | 0 | `cd078b0a9870f18b55d7f8f5ef5076633ecd08da101dc3440178633ea19c4922` |
| `candidate/fixture-5` | 1／0／0 | 0 | `6c94c0031bcb51d31f6fbd636d8fbe7dfada7ac622aebd96c5448d7f528ef06c` |
| `candidate/fixture-6` | 5／0／0 | 0 | `ddc64a70d3931ed56d2c54e6b124952770dc22acd772276a2d191abddcfaedf0` |
| `candidate/fixture-7` | 9／0／0 | 0 | `e4ce3775d5dcf701eb0df43ecb8fc1db56476e71b078c9568f37cdab8c37a883` |
| `candidate/fixture-login-retry-1` | 2／0／0 | 0 | `04118bb6033e69f9c498e3e8aec6a5c1b9bd5825a9fd116e07fe9763886b291e` |
| `candidate/generate` | 1／0／0 | 0 | `193033b9a8c0327c8c720fff657560b89ebf1c07d25893366d3bbcd7304b690f` |
| `candidate/gl-migration` | 2／0／0 | 0 | `43f6e726cfdc45bc39cecb77d5cc031ec508d9a31a4c8cafb7d6fa45ba540c1f` |
| `candidate/gl` | 9／0／0 | 0 | `d538908757ba30914f217256e74f1ffd7f8297220515fd25169d566f8dece47e` |
| `candidate/identity-directory` | 25／29／0 | 29 | `f9cf598fcf38e68a3070ac1403525ccb42a4457827d0adb4a3a516bf402baeb3` |
| `candidate/migrations` | 16／1／0 | 0 | `25cc7969150df3d3967e658c561efc0c6e104464161456656bca606abaaa8cb6` |
| `candidate/permission-reflection` | 32／0／0 | 0 | `f191b77b9bfb81f7ac621dd314aa33cfc34130731475b2992beff395942b4585` |
| `candidate/w642-1` | 0／1／0 | 0 | `13cba312d23a4defde4af0ff0034626afcd0e971646d0d4600679267ebc0b5dc` |
| `candidate/w642-2` | 0／1／0 | 0 | `b0b5b0b38193a176af7b6ed1454b3c7c7cfb5850f7620faf4ddd114e17b4e86a` |
| `candidate/w642-3` | 1／0／0 | 0 | `7a9297aec1abafe904e62a90d2ee6ee2774a44fb63a2ed7f40c5416a73178a88` |

| 候选失败方法 | 候选首错 | 固定主线同名对照 |
| --- | --- | --- |
| `PGT017_fiscal_period_year_close_and_role_revocation_share_commit_order` | Login 的 HttpClient 超时 15 秒，候选单独复测 2 项通过。 | 2 通过、0 失败、0 跳过，`control-1`。 |
| `ItemPlanningPolicy_forward_migration_preserves_originals_and_direct_role_acl_and_projects_old_fingerprint` | 在固定 WP06-01 迁移后，将该历史目录与已含 GL 迁移的完整 ReviewedCatalog 比较，ItemPlanningPolicyMigrationPostgreSqlTests.cs 第 67 行 Assert.Null 失败。 | 1 通过、0 失败、0 跳过，`control-2`。 |

WP06-01 用例所在文件位于 R1 返工范围之外，保持主线版本。该用例的固定历史终点与全目录预期在合入后不一致，仍为交付阻塞。

### W642 三次候选与三次固定主线对照

| 分支 | 次序 | 结果 | 用例秒数 | 批次秒数 | 首错 |
| --- | ---: | --- | ---: | ---: | --- |
| 候选 | 1 | 失败 | 43.562 | 148.788 | 旧 API 登录超时 15 秒，第 210 行 |
| 候选 | 2 | 失败 | 34.794 | 126.771 | 旧 API 登录超时 15 秒，第 210 行 |
| 候选 | 3 | 通过 | 63.404 | 147.008 | — |
| 固定主线 | 1 | 通过 | 41.697 | 94.552 | — |
| 固定主线 | 2 | 通过 | 42.157 | 101.596 | — |
| 固定主线 | 3 | 失败 | 39.025 | 115.954 | 旧 API 提交超时 15 秒，第 212 行 |

W642 候选为 2/3 失败，固定主线为 1/3 失败。三次对照均使用相同端口配置、独立 PostgreSQL 根目录和同名过滤器。

### 工作区、端口及原件

主线快照、编译和隔离 PostgreSQL 数据放在本轮 work 目录内。监听抽样记录显示 PostgreSQL 使用 55471、55473，HTTP 使用 55474、55476，均在 DEV-2 端口段内。原件见 owned-listeners.json、closeout-listeners.json、baseline-listeners.json，VSTest 控制监听单独识别。常规 Actions、前端重跑、全量、动态 HTTP／端口 0 及其余 OrderPriceCorrection 未执行。

相对主线的工作流相关路径无差异，本地 node scripts/check-workflows.mjs 退出码为 0。合并后 R1 增量为生成的审查目录 JSON、迁移测试适配和本段 DELIVERY。DEV-2 保留 CP6-EXEC 登记供总控复核，分支和提交留在本地。

隔离作业清理原件为 cleanup.done.json，work 目录已删除。TRX、SHA-256 清单、目录对象核对及运行脚本保留。

固定主线对照完成于 2026-12-06 18:15:11 UTC，清理启动于 18:16:06 UTC。两项均在 18:28:21 UTC 停模线前。

### R1 自查表

证据路径相对于本轮执行目录或仓库根目录，原业务验收与 E6 盘点详见本报告前文。

| 项 | 证据或适用性 |
| --- | --- |
| A1 | `CP6.Tests/Erp/GlJournalNativeEntryPostgreSqlTests.cs:24` 的 `WP1114_actual_http_original_conflict_and_same_404_after_ledger_access_is_revoked` 核对存在但不可读与缺失的 404 同体，见 `trx/candidate/gl/tests.trx`。 |
| A2 | `CP6.Core/Services/Fin/GlSourceApplication.cs:125` 的 `OpenLedger` 鉴别范围后进入原件恢复。同一 HTTP 用例验证原键、异包冲突与撤权。 |
| A3 | `CP6.WebApi/Controllers/Fin/GlJournalControllerV1.cs:115` 及其专业入口沿用 Main 当前普通读权；同一 HTTP 用例覆盖撤账套权。 |
| A4 | `CP6.Tests/Fin/GlJournalPermissionAttributeTests.cs:11` 按动词与模板校验新路由。六组反射原件见 `trx/candidate/permission-reflection/tests.trx`。 |
| B1 | 迁移 `20261206140000_GlSourceApplicationV1.cs:126` 只检查 native 预留 ID。`WP1114_forward_derives_original_acl_and_preserves_legacy_voucher` 保留旧凭证摘要。 |
| B2 | N/A，本轮无请求契约差异。原旧入口 `JournalEntryController.cs:53` 的 DTO 和绑定沿用。 |
| B3 | `JournalEntryService.AutoPostAsync` 的未定义源拒绝对应原卡反验收，`WP1114_pending_receipt_can_validate_original_and_all_approved_zero_legs_have_no_accounting_effect` 保存原单号与未验证场景证据。 |
| C1 | `GlSourceContractV1.cs:22` 及原 Vue 恢复规格以 UUID 值比较。合并前后 Vue 输入相同，其三项验证沿用既有结果。 |
| C2 | `GlSourceContractV1.cs:143` 使用既有的小写 D 格式边界，见 `WP1114_closed_wire_rejects_unknown_events_duplicate_fields_and_non_exact_amounts`。 |
| C3 | 同一用例含大写运输 UUID 负例，见 `trx/candidate/gl/tests.trx`。 |
| D1 | 迁移第 151–157、177–185 行按函数与原表直接 ACL 派生，`catalog-equivalence.json` 记录函数 ACL。 |
| D2 | 迁移第 158–165 行分别映射原业务操作、凭证、分录。`WP1114_forward_derives_original_acl_and_preserves_legacy_voucher` 验证政策读者不能读命令结果。 |
| D3 | `GlSourceMigrationPostgreSqlTests.cs:71–96` 覆盖 PUBLIC 和成员零直授、合法成员和撤组，目录快照同时核验具名非 Owner 函数直授。 |
| D4 | 迁移第 192–193 行只支持前滚。迁移测试第 49–55 行保留两次旧凭证摘要相等的断言，第 112 行起逐对象对比。 |
| E1 | 沿用 `glJournalDraft.ts:85` 的原键、原正文及身份戳测试。证据为 `web-final.done.json` 与 `GlJournalDraftPanel.spec.ts` 的身份切换用例。 |
| E2 | 沿用 `GlJournalDraftPanel.spec.ts` 的确认中止、同键重试及重试丢回包用例。 |
| E3 | 沿用 `GlJournalDraftPanel.spec.ts` 的身份切换与原键回执匹配用例。 |
| E4 | `glJournalDraft.ts:124` 及前文清空入口盘点，沿用面板组件换新、关闭、切页签、身份变化用例。 |
| E5 | 沿用面板回滚与未知结果的 i18n 用例，见前文 E5。 |
| E6 | `glJournalDraft.ts:53、67` 的自身属性、非空、有限数判定和前文缺字段盘点，`glJournalDraft.spec.ts` 覆盖两侧同缺与单侧缺。R1 前端无差异。 |
| F1 | `GlSourceApplication.cs:23、193` 沿用外层事务。`WP1114_confirmed_abort_retries_and_lost_commit_recovers_the_original_native_draft` 验证外层回滚及原件恢复。 |
| F2 | 同一用例注入 40001 和提交丢回包，见 `trx/candidate/gl/tests.trx`。 |
| F3 | `WP1114_unresolved_plan_blocks_readiness_then_original_successful_leg_freezes_amount_and_policy` 验证缺腿卡住整计划。实际第二批财务采用属 WP11-16。 |
| G1 | 前文原 AC 表及任务定义直接依赖仍覆盖 WP11-15、WP11-62、WP14-06、WP14-08、WP14-09，以及后续 WP11-16／17。 |
| G2 | `GlJournalNativeEntryPostgreSqlTests.cs:78` 的真实财务科目 Owner、WebApi 与 PostgreSQL 联调用例在候选上通过。拟制专业源原件继续限于隔离测试。 |

## R2 · 修正历史迁移用例的目录比较边界

总控裁定：WP06-01 测试只迁移到固定历史点 `20261206120000_ItemPlanningPolicyVersionsV1`，不能与随主线增加迁移的当前 `ReviewedCatalog` 比较。R1 所记 WP06-01 失败属于该断言设计缺陷。本轮从 `08a8c6ba8935a24a4d17ded015ee8385633ccbd7` 接续；总控于 2026-12-06 18:23:30 UTC 派工，45 分钟停模线为 19:08:30 UTC。

`CP6.Tests/ItemPlanningPolicyMigrationPostgreSqlTests.cs` 删除上述目录比较、仅供比较使用的变量及证据输出字段。保留迁移前旧摘要 `1142d357c7fcb5202ae812741dca98c10fb7b8fac52bec4ae617c933fa0d6fdc`、迁移后旧摘要 `38a79496ef3a1c7e519315b554dcb8b7537db1941fdb3261ceec0e0c8b1a4bc4`、去除本迁移对象后与迁移前的逐对象投影、原件相等以及全部 ACL 断言。修改既有断言依本轮明文裁定执行，优先于原派工卡的通用限制。实测原件 `wp06-fingerprint-evidence.json` 记录两次摘要、投影差异为空、原件相等、授权及撤组结果。

按 `*MigrationPostgreSqlTests.cs` 在全仓搜索 `ReviewedCatalog`，仅有两处：WP06-01 历史终点用例按上述处理；`CP6.Tests/Fin/GlSourceMigrationPostgreSqlTests.cs:121` 使用 `MigrateAsync()` 迁移到最新，保留其与完整审查目录的比较。没有其他需要同样处理的历史迁移用例。

### R2 定向验证

执行原件位于 `D:/CP6-test-artifacts/WP11-14/exec-20261206T182614Z/`。在上述父提交加本轮测试文件增量上构建，测试文件 SHA-256 为 `92ed16dd9668e5e90d6fbc64d89b95421f96e9ef57203251d2fdaf21cc53aebb`。三组分别使用新的隔离 PostgreSQL 18 根目录，串行运行；测试完成于 2026-12-06 18:37:55 UTC。

| 定向组 | 通过／失败／跳过 | 原始 TRX SHA-256 |
| --- | ---: | --- |
| `ItemPlanningPolicyMigrationPostgreSqlTests` | 1／0／0 | `58aacbee3a6e0c32ba460d42411be0e194e68e285b2c74bad4d582b7684b970d` |
| `GlSourceMigrationPostgreSqlTests` | 2／0／0 | `7cfb8f5ea9ebe1c1082f3afd118d355d9a37d04039e9e684945b51681f8f39de` |
| `IdentityDirectoryCoreCatalog*` | 5／0／0 | `6819f003f6055da2d9f20ab402938dc2bd19c0efc3625dcdcb09b443fffef783` |

合计 8 通过、0 失败、0 跳过。TRX 分别存于本轮 `trx/candidate/item-planning/tests.trx`、`trx/candidate/gl-source/tests.trx`、`trx/candidate/core-catalog/tests.trx`。数据库监听 `127.0.0.1:55471`；监听抽样见 `owned-listeners.json`，另见 VSTest 自身临时控制端口，按卡片不计为夹具端口。未运行动态 HTTP 宿主及其他测试组。

R1 相对主线的完整差异文件与本轮从相同基线和父提交生成的差异 SHA-256 均为 `fd4d5574fd94da126f77f8fa6dc680a42a01afeeec208f4947650978c1571997`，复用原有相同输入的审查及未受本轮影响的验证。本轮增量只涉及上述测试文件和本报告，原 scope、验收及 AC 映射与下游剩余出口仍见本报告前文。R1 的 W642 原始结果仍为候选 2/3 失败、固定主线 1/3 失败；按 R2 限定不重跑，不改变其归因。

本轮 PostgreSQL 和测试进程均已退出，监听端口已释放。自动审批拒绝清理已核实的 `D:/CP6-test-artifacts/WP11-14/exec-20261206T182614Z/work/`，工具返回 `blocked by policy`；按派工卡交总控删除该目录，TRX 位于其外并予保留。自查表为本轮 `selfcheck.md`，记录 A–G 各项证据或本轮不适用原因。

## R3 · 待验证收件先过当前读门

总控独立复核在 `f0b080c8e639bb933da5cf29775cf6c7235c4c9f` 上定向 169 项通过，独立探针 1 项通过、2 项失败。R3 裁定修复待验证收件的披露缺口，草稿共享 IAM 的 `40P01` 重试归主线级 NIT。DEV-2 接续原分支和租约，远端主线复核为 `2b3b1b4a6db1e00be7288ea16ec3eecd70ed5d1e`。WP02-10、WP02-13、WP02-13b、WP11-04、WP11-08、WP11-10 均已 DONE。完整父提交差异与总控复核原件的 SHA-256 同为 `96b1108c78feb89aa7defba5d5157c2f7e48b562c6764a4efe558cbec26b7a87`。

| 入口 | 本轮修复 |
| --- | --- |
| 待验证原键 | `CP6.Core/Services/Fin/GlSourceApplication.cs:104` 先校验账套和运输主体，再解开已存 Inbox 原包并核当前披露。授权通过才返回 202。 |
| 待验证同包、异体 | `GlSourceApplication.cs:355` 保留先验运输主体，再从 Inbox 原包核验读权。读门通过后才比较原字节并决定是否登记 `SOURCE_EVENT_CONFLICT`。缺失与撤权统一返回 404 `NOT_FOUND_OR_NOT_VISIBLE`。 |
| 来源 Owner 披露 | `GlSourceApplication.cs:395` 复用 `IGlSourceOriginalOwnerV1.CanReadInUowAsync`。已有 Receipt 的入口继续从 Event 保存的原件核当前读权。 |

### 回归和探针

`CP6.Tests/Fin/GlSourceApplicationPostgreSqlTests.cs:37` 的 `WP1114_pending_transport_requires_current_original_read_for_lookup_replay_and_conflict` 使用隔离 PostgreSQL 18、临时签名服务身份和模拟来源 Owner，进程内执行真实收件控制器和 MVC 响应格式化。未修复版本在撤权后错误新增 1 条冲突记录。最终候选对缺失键、待验证原键、同包重放和异体请求均返回 404，正文原始字节相等且冲突表零新增。复权后原键和同包为 202，异体为 409 `SOURCE_EVENT_CONFLICT`，并新增 1 条冲突记录。

原样复跑 `CoordSourceProbes.cs` 的 2 项来源探针，源码 SHA-256 为 `d4d10b212aca4811bc2e272fece4a429b1c422ee20c7866e1eaee4653ded3f49`。读门探针观察到四次 404，错误码相同，三次命中均经过 Owner 披露。双 PostgreSQL 连接探针核实 Inbox、Receipt、Event 和 Outbox 各 1 条，其中一条请求为重放。结果见执行目录下 `probe-results.json`，原始 JSON 位于 `trx/final/probe-source/`。

本轮执行原件位于 `D:/CP6-test-artifacts/WP11-14/exec-20261206T194724Z/`。待复核源码树为 `14b7bb89ee341fc0332f63596d92c972579c598e`，最终测试完成于 2026-12-06 20:10:47 UTC。下表修复前回归使用与最终候选相同的测试源码。一次修复前重跑在构建参数解析时退出，修正脚本后完成复跑。首次回归和构建诊断另存原件。

| 批次 | 通过／失败／跳过 | TRX SHA-256 |
| --- | ---: | --- |
| 修复前回归 `red-check/regression` | 0／1／0 | `62b95252ca8cd26ae4967b0cfcef1ef8eba76271f2da26331b66108c74f2a09f` |
| 最终 `regression` | 1／0／0 | `a36532b9f948bf571598078a0e34e24e998f3337b4afcba7865013fc6f7bbb6e` |
| 最终 `gl`，来源、迁移、权限与原生 HTTP | 11／0／0 | `9e448c27b7f0074122bb3c5c26c8656671207253dff628d1217cc3242aa6fda6` |
| 最终 `journal`，`JournalEntry*` | 15／0／0 | `5644a1dc60361b5d7a3fb0e0f5578b047a7a03d1db6620c1e1f8107fc44a6637` |
| 最终 `permission-reflection`，六组权限反射 | 32／0／0 | `931cef5462addede79141dbc40b4222d1dee741abee2be38536e37181456a027` |
| 最终 `probe-source`，总控来源探针 | 2／0／0 | `eb22d10b538098f9085437cb67166b0c048a4f61f9d6ccbd43bfd677da1d415b` |

最终定向 59 项通过，来源探针另计 2 项，均为零失败、零跳过。`TRX-SHA256.tsv` 可复核所有保存的 TRX。PostgreSQL 实测 55471，既有 HTTP 夹具实测 55474，见 `owned-listeners.jsonl`。动态宿主和端口 0 因席位并行排除。前端、期间门、W642 和其余组沿用总控复核原件。A–G（含 E6）逐项证据见本轮 `selfcheck.md`。

### 剩余出口及工作区

本轮补充 AC-01-01～06 与 AC-05-01～08 中待验证收件的原运输披露和当前读权恢复证据。原范围、正反验收和下游映射见前文。真实来源采用仍由专业 Owner 及 WP11-15／16／17、WP11-62 承接，WP14-06／08／09 分别负责闭环、撤权恢复和旧写者演练。

共享 IAM 确认中止重试未含 40P01，主线级跟进。`CP6.Core/Services/Sys/IamAdministrationV1.cs:47` 的草稿路径仍按主线处理，确定中止零提交，客户端可按同键重试。

本地 `codex/wp11-14` 与 DEV-2 租约保留给总控复核。测试、监视和隔离 PostgreSQL 进程已退出，端口已释放。自动审批以 `blocked by policy` 拒绝递归删除 `D:/CP6-test-artifacts/WP11-14/exec-20261206T194724Z/work/`，按卡交总控删除。7 份 TRX 均在该目录外保留。收尾证据见 `cleanup-denied.json`。

## 同一 PR 台账登记与复核结论

产品候选为 `4f66fcd5fac419858f6e84427ec98a85b4a42548`（树 `9b0ca7ca60b87db91c348de9340fe41930256a19`），登记于 [Draft PR #1386](https://github.com/GTX537/CP6/pull/1386)。本卡 DONE 为卡级登记；**须该 PR 合入受保护 main，且总控核实远端同时包含产品候选与本台账提交后才生效**。台账的 `remote_main_sha` 只暂存产品候选，并非已核实的远端合并提交。FIN-GL-01 仍为 PLANNED，不能用卡级证据关闭整个目标。

- 总控独立复核 [原件](D:/CP6-test-artifacts/WP11-14/coord-verify-20261206T184701Z/RECEIPT.md) 总体 **FAIL**：候选定向 169/0，独立探针 1 通过、2 失败。待验证收件撤权后泄露存在及冲突的阻塞成立。
- R3 修复待验证原键、同包重放与异包冲突的当前读门；定向 59/0（含权限反射 32/0），总控来源探针原样复跑另计 2/0，原件见 `D:/CP6-test-artifacts/WP11-14/exec-20261206T194724Z/`。本报告 R3 小节保留用例、哈希及模拟边界。
- 总控对 R3 增量直接看 diff 复核 **PASS**，结论载于 `D:/CP6-test-artifacts/WP11-14/WP11-14-LEDGER-CARD-20261206.md`，裁定依据为 `D:/CP6-test-artifacts/WP11-14/WP11-14-REWORK-R3-CARD-20261206.md`。前次复核提出的草稿 40P01 重试按裁定记为共享 IAM 的主线级 NIT，确定中止零提交、客户端可同键重试；不挂本目标 gap。
- 合并与返工的总控裁定原件依次为 `D:/CP6-test-artifacts/WP11-14/WP11-14-MERGE-R1-CARD-20261206.md`、`D:/CP6-test-artifacts/WP11-14/WP11-14-REWORK-R2-CARD-20261206.md` 和上述 R3 卡。R2 修正 MAIN-HEALTH-05 R3 卡引入的历史迁移目录比较断言设计缺陷。

FIN-GL-01 的 79 项原 AC 和 28 项必需修订运行场景仍为 NOT_RUN。前文逐行剩余出口与任务定义对照：WP11-15 负责审批冻结和采用 WP12-07 的 OA 原包；WP11-16 负责真实过账、Completion 和恢复；WP11-17 负责反向与完整历史；WP11-62 负责 AR 原证与历史 Cut；WP14-06、WP14-08、WP14-09 分别负责全链、撤权恢复和旧写者／迁移演练。各项 AC 对应和依赖方向见本报告“原 AC 和剩余出口”与“任务定义中的直接下游”。

## 有效时间与迁移登记

按每轮 `launch.ps1` 最后写入 UTC 至同目录 `run.done` 内容的完成 UTC 计算，排除轮次间等待、总控独立复核及本台账卡：

| 派发目录（均位于 `D:/CP6-test-artifacts/WP11-14/`） | 开始 UTC | 完成 UTC | 秒数 |
| --- | --- | --- | ---: |
| `dispatch-20261206` | 13:48:14.3534479 | 16:57:01.1993649 | 11326.845917 |
| `merge-r1-dispatch-20261206` | 16:58:14.1346459 | 18:22:32.0882800 | 5057.9536341 |
| `rework-r2-dispatch-20261206` | 18:23:24.2783194 | 18:43:48.4418263 | 1224.1635069 |
| `rework-r3-dispatch-20261206` | 19:41:04.1031108 | 20:15:13.6502677 | 2049.5471569 |

合计 19658.5102149 秒，按毫秒登记 **19658.510 秒**；M 卡预算 14400 秒，超出 **5258.510 秒**，未达 21600 秒强制拆分线。MAIN-HEALTH-05 改变身份目录准入导致 R1 合并返工及 R2 历史断言修正；首轮复核 FAIL 后 R3 修复读门。首轮超 3 小时停模线约 9 分钟，总控给予宽限写回执。

新增前滚迁移 `20261206140000_GlSourceApplicationV1`：隔离 PostgreSQL 前滚及旧原件／直接 ACL 验证原件为 `D:/CP6-test-artifacts/WP11-14/exec-20261206T182614Z/trx/candidate/gl-source/tests.trx`，2/0；`IdentityDirectoryCoreCatalogV1.json` 按 MAIN-HEALTH-05 生成器更新，仅增加本迁移对象，详见本报告 R1 目录表。未运行真实库迁移。
