# PG-ONLY-02 第一批交付记录

本轮为 DEV-2 的 PG-ONLY-02A。采用本机主总控派工单的范围和时间上限。基线为 096fd137f414df639e31e4a82980c34ba5174fe3。专项未列入 task-definitions.json，不新增依赖或变更台账。

## 改动和边界

- P01–P03、P09。三个 MES 兼容入口仍交给原权限服务，保留默认 30 天、数据库日历、分组、舍入和越界异常。经营看板只保留 PostgreSQL 三条查询，保持应用日界、租户过滤、整数计数、最近八笔排序与一分钟缓存。隐私清除在同一事务内先清除退出票据再清除授权。死信按原租约条件更新同一行，持久化成功才提交并推送。安全审计只校正过时说明。
- P04–P08。工作流扫描只允许 PostgreSQL 和既有 SQLite、内存测试提供程序。13 个无界字符串去掉旧类型声明，PostgreSqlModelConfiguration.cs:214–243 对原声明和无声明均映射至无长度限制的 bpchar。保留 SQLite 夹具对范围外模型的类型、排序和行版本适配。预算并发与 OA 版本回退改用所有权核实后的 Core 关系库。保留旧阶段末项 20260724000423_OaP0DraftAccess 的历史定位，当前回退前后核完整 PostgreSQL 迁移链。P05 种子不在本轮。
- P10–P14。身份初始化、服务签发记录和授权存储只使用 PostgreSQL。刷新令牌保留内存与 SQLite 测试分支。两个旧测试文件的业务断言并入现有关系测试。HTTP 夹具继续用真实 Kestrel 和隔离租户，通过数据库返回的缺表错误测试 503，不再删除共用表。旧 OA 阶段与浏览器建表入口保留供尚未迁出的调用者编译，调用时显式拒绝。未改共用工厂、枚举、故障分类、公共关系夹具、包、迁移、离线基线、宿主、工具或发布配置。

## 旧库测试逐项对照

下表同名表示保留原方法和全部参数分支。旧测试名按基线文件定位。仅有过时注释的内存用例不计作旧库用例。测试组名与本轮原件同名。

|原用例或文件|保留的判据|PostgreSQL 对应测试或独立覆盖|
|---|---|---|
|MesReportsRelationalTests.Daily_trend_fills_three_zero_days|查询前后两次读取数据库日期，跨午夜仍补三日零值|同名，empty|
|ReportParityRelationalTests.Mes_summary_and_trend_preserve_global_dates_states_and_decimal_rounding|按权限租户计算日期、状态、精度和舍入|同名，parity|
|ReportParityRelationalTests.Mes_process_progress_preserves_code_and_name_groups_and_code_order|工序代码与名称联合分组，按代码排序|同名，parity|
|ReportParityRelationalTests.Dashboard_preserves_tenant_kpis_recent_top_eight_soft_deleted_rows_and_cache|租户 KPI、前八笔、软删除语义、缓存|同名，parity|
|ReportParityRelationalTests.Mes_daily_trend_preserves_reachable_day_boundaries_and_failure_category|负数、零、1、366、367 天，368 天失败。旧库原生 530 仅作历史定位|同名，保留 PostgreSQL InvalidOperationException，parity|
|GdprRelationalTests.Purge_preserves_identity_tombstones_and_other_tenant|删除目标、保留墓碑及他租户授权和票据|同名，privacy 失败后补验见 purge|
|GdprRelationalTests.Native_tombstone_failure_rolls_back_purge_and_allows_later_success|删除发生后真实约束失败，跨表回滚并可重试。旧错误 547 对应 SQLSTATE 23514|同名，privacy 失败后补验见 purge|
|WorkflowNotificationRelationalTests.Two_actual_workers_selecting_same_due_row_publish_once|两条物理连接并发只发送一次|同名，以进程号区分，notify|
|WorkflowNotificationRelationalTests.Failed_actual_send_persists_backoff_and_retries_only_after_due_time|真实发送失败记录保留退避和尝试次数。当前迁移要求已领取原件待核对，另建相同到期时点的可重试样本核实到期前拒发、到期后只给目标收件人发送一次|同名，retry 失败后补验见 notice。独立样本不代表原件自动重发|
|BudgetLineVersionConcurrencySqlServerTests.Stale_version_token_rejects_second_writer_on_a_different_line|不同桶争同版本、旧写被拒、重读重试、旧删除失败|BudgetLineVersionConcurrencyPostgreSqlTests 同名，budget，另有 FinanceRelationalTests 同名，finance|
|BudgetSqliteTests.BudgetLine_UniqueIndex_SqliteStructural_Skipped|原来跳过的空维度唯一键和并发标记|BudgetLine_unique_index_uses_normalized_dimensions_and_tenant 核 SQLite 模型，Duplicate_empty_dimensions_violate_the_native_unique_index 核 PostgreSQL 23505 和原行，model、budget|
|OaP0HistoricalSqlServerTests.Historical_stage_keeps_v1_pin_and_supports_feature_rollback_without_downgrade|两版分别绑定办理人、停用拒新、旧任务可完成、旧头可读、迁移不降级|OaP0HistoricalPostgreSqlTests 同名，budget。未模拟旧数据库扩库|
|OaP0ModelTests.P0_tables_and_rowversions_are_mapped|表名、并发和读回语义|同名，model|
|OaP0ModelTests.P0_filtered_unique_indexes_are_exact|五个唯一索引及精确谓词|同名，按 PostgreSQL 引号和布尔常量逐项核对，model|
|OaP0ModelTests.Participant_indexes_are_tenant_leading_and_concrete|五个参与人索引列顺序|同名，model|
|OaP0ModelTests.P0_entities_keep_tenant_query_filters|五种实体均有租户过滤|同名，model|
|BrowserSessionSqlTests.cs 的 Real_refresh_read_before_logout_rechecks_family_inside_transaction|读后登出，事务内续期拒绝。旧分支 E-SEC-007，PostgreSQL 触发器原本返回 REAUTH_REQUIRED 并写拒绝证据|GrantStoreRelationalTests 同名，browser|
|BrowserSessionSqlTests.cs 的 Real_rotation_lock_excludes_logout_until_successor_is_committed|退出等待轮换提交，后继随原族撤销|GrantStoreRelationalTests 同名，browser|
|BrowserSessionSqlTests.cs 的 Real_refresh_family_remains_revocable_after_seventy_rotations|70 次轮换后原族及两份授权仍可撤销|GrantStoreRelationalTests 同名，browser|
|BrowserSessionSqlTests.cs 的 Genuine_rotated_token_reuse_still_revokes_all_user_sessions|提交后真重用，拒绝并撤销所有会话|GrantStoreRelationalTests 同名，browser|
|BrowserSessionSqlTests.cs 的 Real_refresh_cannot_upgrade_original_authentication_after_security_change|两个安全状态变化均不能升级原认证|GrantStoreRelationalTests 同名两例，rotation|
|GrantStoreSqlTests.Twenty_four_independent_SQL_connections_redeem_exactly_once|24 个独立连接仅一个成功|GrantStoreRelationalTests.Twenty_four_independent_connections_redeem_exactly_once，grants|
|GrantStoreSqlTests.Every_code_binding_is_exact_and_failed_attempt_does_not_consume|客户端、回调地址、大小写、尾空格、挑战和摘要绑定，失败不消耗|GrantStoreRelationalTests 同名六例，binding1、binding2|
|GrantStoreSqlTests.Expired_or_revoked_grants_fail_across_store_instances|授权到期、源到期、跨实例撤销|GrantStoreRelationalTests 同名三例，expired|
|GrantStoreSqlTests.Session_revocation_is_durable_and_ledger_contains_no_raw_code|撤权持久、无明文列、摘要一致|GrantStoreRelationalTests 同名，grants|
|GrantStoreSqlTests.Global_logout_revokes_only_original_refresh_family_and_keeps_expired_grant_for_logout|仅撤原族，已过期访问仍可按窗口退出|GrantStoreRelationalTests 同名，expired|
|GrantStoreSqlTests.Real_refresh_after_global_logout_does_not_revoke_unrelated_browser_or_native_sessions|退出后再续期拒绝，其他浏览器和原生会话不受影响|GrantStoreRelationalTests 同名，expiry|
|GrantStoreSqlTests.Logout_cookie_continuation_is_one_use_across_replicas_and_expires|跨实例只消费一次，过期拒绝|GrantStoreRelationalTests 同名，grants|
|GrantStoreRelationalTests.Concurrent_real_rotations_write_one_successor_and_preserve_reuse_revocation|并发输家不牵连胜者，提交后重用仍撤销。旧分支并发错误与 PostgreSQL 既有分类不同|同名，rotation|
|GrantStoreRelationalTests.Replacement_insert_failure_rolls_back_original_token_and_can_be_retried|真实约束失败回滚旧值，重试写入唯一后继|同名，rotation|
|ServiceTokenHttpSqlTests.Http_token_is_tenant_bound_and_verifiable_using_only_published_JWKS|按租户签发、仅用公开材料验证|同名，http|
|ServiceTokenHttpSqlTests.Only_successful_public_JWKS_is_cacheable_over_HTTP|只有成功的公开材料可缓存|同名，http|
|ServiceTokenHttpSqlTests.Missing_client_credentials_return_a_noncacheable_Basic_challenge|缺少客户端认证时拒绝且禁缓存|同名，http|
|ServiceTokenHttpSqlTests.Token_rejects_non_form_content_types_with_a_noncacheable_OAuth_error|四种非表单内容类型拒绝|同名，content|
|ServiceTokenHttpSqlTests.Issuance_rechecks_registered_tenant_in_SQL_even_when_another_tenant_is_active|停用、过期、不存在三种情况均复查所属租户，另一租户正常|同名，tenant|
|ServiceTokenHttpSqlTests.Unexpired_legacy_local_tenant_expiry_is_not_reinterpreted_as_UTC|本地未到期仍可签发|同名，tenant|
|ServiceTokenHttpSqlTests.HTTP_form_cannot_override_identity_or_repeat_fields|四种表单越权或重复字段拒绝|同名，form|
|ServiceTokenHttpSqlTests.Oversized_HTTP_body_is_rejected_without_issuing_a_token|两种传输方式下超长正文均拒绝|同名，failure|
|ServiceTokenHttpSqlTests.SQL_failure_has_no_static_configuration_fallback_or_sensitive_error|真实缺表错误只返回不可缓存的 503，无配置回退，无内部信息|同名，failure|
|ServiceTokenHttpSqlTests.Unavailable_SQL_catalog_wrapped_by_EF_returns_a_generic_503|不存在的数据库只返回通用 503|同名，failure|
|ServiceTokenHttpSqlTests.HTTP_proxy_transport_rejects_untrusted_or_ambiguous_forwarding|七种不可信代理或转发歧义|同名，R1 以参数中的 `-proto` 区分 r1-proxy1 和 r1-proxy2，避免匹配方法名|
|CrmIdentityConfigurationTests.Actual_registration_preserves_both_configured_tenants_and_reader_mapping|默认数据库下保留两个租户、区域、期限、发行方，拒绝映射到未登记租户的读取方|同名，另逐租户核唯一读取方。新增 Actual_registration_rejects_legacy_connection_options_before_registering_identity，确认旧选项在注册时被拒，见 r1-session|
|IntegrationEventRetryRelationalTests.Real_backoff_exhaustion_persists_dead_letter_and_actual_alert_log|真实退避、三次后停止、租户与事件对应、唯一告警、状态码和审计证据|同名，核原事件诊断和脱敏后的告警，复扫后核同一条记录，见 r1-retry|

BrowserSessionSqlTests.cs 属于原 GrantStoreSqlTests 分部。旧的两个分部共 12 个方法、20 条参数展开用例，对应现有 PostgreSQL 关系用例。额外保留会话与退出期限、单次最多清理 100 行、并发轮换与写失败回滚。旧清单中已不存在于基线的历史升级方法不计作本轮测试。服务 HTTP 文件名中的 Sql 表示关系库，原 11 个方法共 26 条展开用例，均沿用原筛选名称。

## 准入、锁序与状态出路

### 改动前

按开工提交和本轮 PRECHECK 核对。仅列本卡涉及的 PostgreSQL 行为。

|入口|允许|拒绝|撤权和期限|
|---|---|---|---|
|本地登录与浏览器会话|有效主体、有效租户、符合认证策略和版本的会话|停用、过期、版本变化、已退出或认证记录被拒|认证完成前复核，已提交变化从下一次当前性检查生效|
|续期|原记录有效、设备及客户端一致，原认证证据和会话族有效|失效或并发输家 E-SEC-007，认证失效可返回 REAUTH_REQUIRED，设备不符 E-SEC-024，真重用 E-SEC-008|原族退出不撤他族，提交后重用撤全部，完成前重核|
|身份初始化与服务令牌|配置租户、匹配发行方及现行来源，服务客户端启用并具备允许范围，租户有效|未配置租户不写服务记录，错误发行方拒绝，来源或租户失效不放行，目录不可用返回 503|签发时查当前目录，撤销记录和快照同事务。外部消费仍按原期限与传播机制|
|授权与退出|客户端、地址原文、挑战及摘要全匹配，双期限有效，原子消费一次|已用、过期、已撤或绑定不符拒绝，普通读与退出查找分开|撤销提交后下次读失效。访问截止后 24 小时仍可定位已消费授权用于退出，不能恢复访问|

### 改动后

|入口|允许|拒绝|撤权和期限|核对依据|
|---|---|---|---|---|
|本地登录与浏览器会话|同一有效主体、租户、策略与版本|同一停用、过期、版本变化、退出和认证拒绝条件|完成前和下次检查，未加宽限|AuthenticationCompletionGateV1.cs:17–36，BrowserSessionRelationalTests.cs:21–44、116–131|
|续期|仍要求记录、设备、客户端、认证证据和族一致|仍区分 E-SEC-007、REAUTH_REQUIRED、E-SEC-024 和 E-SEC-008|仍区分退出、并发失败和提交后真重用，完成前重核|RefreshTokenService.PostgreSql.cs:130–195，RefreshTokenService.cs:187–198，browser、rotation|
|身份初始化与服务令牌|仍核配置租户、发行方、来源、客户端、范围和租户有效期|未配置不写，错误发行方、失效来源和失效租户仍拒绝，目录故障 503|签发查目录，撤销和快照仍同事务，不另设外部时限|IdentityBootstrapService.cs:11–48，CrmServiceTokenRecordStore.cs:18–77，CrmOidcServiceTokens.cs:50–88，CrmOidcDirectory.cs:20–34|
|授权与退出|仍要求全部绑定和双期限，精确回调地址，消费一次|同一已用、过期、撤销和绑定不符条件|提交后下次读失效，原 24 小时退出窗口不变|CrmOidcGrantStore.cs:75–115、117–215，binding1、binding2、expiry、grants|

### 宿主入口及数据库依赖

这是既有调用路径的静态核对，不是新增角色授权或普通角色安装验收。没有新增 GET、路由、权限豁免或迁移。

1. 所有经过正式宿主的请求先过 Program.cs:3907–3943 的恢复准入、认证、租户和授权。普通库须 pg_catalog 的 USAGE，pg_database 的 SELECT，current_database() 和 shobj_description(oid,text) 的 EXECUTE。恢复标记存在时额外核目标 restore_admission、两侧数据库标识和网络地址、源库认证根、cp6_scope_authorization_v1.environment、版本与 cp6_privacy_disposition_v1.restore_outcomes。标识、版本或采纳结果不符拒绝。仅恢复控制身份使用这些附加权限，普通业务角色不新增授权。见 PrivacyRestoreAdmissionV1.cs:15–49 和 PrivacyRestoreNativeV1.cs:24–32。
2. 已登录请求按原身份读取 Sys_Users、Sys_Tenants、Sys_TenantSsoConfigs、Sys_RefreshTokens，以及有族标记时的 Sys_BrowserSessions。认证证据包括 cp6_authentication_v1.access_sessions、session_evidence、interactions。核查涉及模式的 USAGE、认证根 acquire() 的 EXECUTE 和 cp6_platform_admin_guard_v1 的 USAGE。范围环境普通读，实际命中 fences 或根的行锁须有对应 UPDATE，查询列须有读权。原有触发器按其执行身份延续，写有长度约束的业务表仍需 cp6_cp936_length_v1 的 EXECUTE。本卡未增触发器、函数或表，未改 Space 写接口，不新增 Space_AuditEvent 或 job_inputs 访问。
3. MES 操作员访问 api/mes/dashboard 下 summary/sp、daily-trend/sp、process-progress/sp，均经 mes-dashboard/query、Owner 认证根与业务范围核验后，再读可见工单、工序和产量。汇总按 numeric 逐级舍入，趋势按数据库日历，仍默认 30 天。Owner 缺失为 503 AUTHORITY_FENCE_UNAVAILABLE，修复装配后重查。OperationsOwnerV1.cs:505–508、518–543 按表名顺序先对 BusinessTables、再对 WmsRoleScope、Location、Warehouse、OutboundRoutingRule、ProductProcess、ProductMaterial、ProductMaster、MasterGenericCode、DefectCategory、InspectionTemplate 取 SHARE 表锁，所涉表须有 UPDATE 等可取锁权限，实际取数另需 SELECT。见 MesDashboardController.cs:86–113、OperationsOwnerV1.cs:278–308、MesDashboardService.Owner.cs:13–37、54–77。
4. 经营看板 api/Dashboard 先核当前主体和租户，再读缓存。未授权返回原 401 或 403。仅查询本租户 T_Order、T_WorkOrder、T_OutboundOrder、T_Stock、T_ProductMaster、T_StockTake，保留原日界和排序，不新增锁。无数据返回原空汇总。见 DashboardController.cs 和 DashboardTenantIsolationTests.cs:44–131。
5. 旧 api/platform/gdpr 的导出和删除入口仍要求平台管理员且返回 410，转受控导出或批准计划，不能靠确认参数删除。服务测试直接调用已授权的清除逻辑。先取目标身份及快照、撤令牌，再删 CrmOidcLogout、CrmOidcGrant，断自引用并按依赖删租户行，最后写墓碑与优先级发件箱，同事务提交。失败整笔回滚，排除故障后重新办理。见 GdprController.cs:16–48、GdprService.cs:186–229。
6. 登录、续期、服务客户端和退出。续期先查原摘要，再在事务内核认证根、认证证据、会话族行、刷新行及设备，写后继并终检。退出按不可变摘要定位族、Serializable 事务、认证根、族行 FOR UPDATE、待决退出、族和刷新行、授权、撤销快照。族锁读写要 SELECT 和 UPDATE。可重试数据库错误用新连接整笔重试，合计至多三次。授权保存沿用认证根与来源登记、待决退出和退役记录检查，消费用条件 UPDATE RETURNING，退出票据单次 DELETE RETURNING。已退出或过期重新认证，待决退出沿原处理者完成，不伪造成功。服务客户端不依赖浏览器登录，目录故障仅返回通用错误，修复再发。身份初始化先取租户会话锁再开 Serializable 事务，按租户锁 Bootstrap 行，来源复核后写目录。后台服务撤销按发行方、客户端、租户与记录标识锁行，同事务写撤销原件和快照。
7. 后台工作流和死信不经过 HTTP。任务按原租约和行版本抢占，完成时认证根、有效租户、任务行 FOR UPDATE、业务回调、保存及期限终检，失败回滚。过期租约由回收器接管，暂时失败按原退避重试，耗尽走失败路由或挂起。通知并发败方不重复发。已尝试而结果未明的通知由既有领取触发器置为状态 3 待核对，原工作进程迟到成功可写回 1，不能仅因时间到期重复发送。若没有迟到结果，需由原通知负责人核对，未在本批证明存在人工解除入口。死信以 Serializable 事务条件更新 T_IntegrationEvent 的租约字段，对 Sys_OperLog 查重并写入，持久化后才推送，失租拒绝，投递失败沿原重试机制。安全审计保留原截断、证据与保存点，尽力写失败不阻断登录。预算冲突重新读取版本再提交。OA 关闭新发起后，旧审批人仍按绑定版本办理。

## 实测与未完成项

**R1 指定的四组共 161 条全部通过，零失败、零跳过。** 首轮未过的两条已由原测试复验通过，代理七例已按限额分组复验。连同复用的 227 条，按用例及参数去重后共 388 条通过。未运行全量回归、真实业务库、旧库、跨仓联调、发布或迁移演练。

|验证|结果|证据|
|---|---|---|
|结构红态|开工提交加入新检查，1 条按预期失败，0 跳过，命中三处旧过程、连接、列类型和旧语句|red-build.log、red.trx、red.log:6–57|
|Release|按 /m:2 编译 CP6.Tests 及其项目引用、CP6.TenantStorage 和 CP6.Oidc.IntegrationTests，均为 0 错误。各入口记录 319、2、2 条警告，含重复依赖警告|green-build.log:330、653–656、670–679、692–701|
|测试重编|首轮修订隐私审计与通知测试，R1 修订注册和死信测试。两轮各重编一次 CP6.Tests，均为 241 条警告、0 错误。编译后同一步关闭编译服务|首轮 fix1-build.log:487–494，R1 fix2-r1-build.log:487–494|
|结构绿态与报表|结构与两条连接、Owner 反例 3/3，空报表 4/4，对照 4/4，看板租户 4/4，另两条 MES 范围与缺 Owner 通过|structure、empty、parity、dash、owner|
|工作流、OA、预算|模型 22/22，离线 Core 映射 4/4，预算并发和 OA 3/3，财务 2/2，SQLite 5/5，任务扫描 5/5。通知 5 条均在最终输入通过|model、mapping、budget、finance、sqlite、sqlitepin、jobs、race、notify、retry、notice|
|隐私|首次 1/3，两条清除在审计原文断言处失败。修订后仅重跑两条，2/2。约束 23514 之前已执行删除，回滚后目标、其他租户及快照一致，去除故障后完成|privacy、purge，GdprRelationalRollbackTests.cs:41–99，GdprRelationalTests.cs:110–145|
|授权、会话和服务 HTTP|02A 当时按分组通过 28 条授权测试，含一条未登记的提供程序拒绝用例。按类筛选会多选一条，02C R1 已将其移出，门禁核对见下文。ServiceTokenHttpSqlTests 26/26。模拟客户端、身份、通知收件端和故障，数据库锁与事务、HTTP 签发实跑|grants、expired、expiry、cleanup、browser、rotation、binding1–2、http、content、tenant、form、failure、R1 两个代理组|
|身份、权限与宿主|身份目录与来源配置 15/15，来源发布回滚等 4/4，普通角色 4/4，会话族并发 2/2，宿主工作流两种顺序补跑 2/2|boot1fix、boot2、boot3、legacy、origin、access、family、journal|
|其他直接回归|复用 business 88/88。R1 沿用首轮筛选，session 从 148/149 到 150/150，新增一条拒绝用例。retry 4/4，含三条事件重试和一条工作流通知|首轮 business、session、retry，R1 r1-session.trx、r1-retry.trx|
|首轮统计|排除预期红态和 SQL 探针，共 392 次用例执行，385 次通过、7 次失败、0 跳过。其中 5 条失败经补验通过。按用例及参数去重后 387 条，385 通过、2 失败、0 跳过|首轮 runs.jsonl、class-counts.json、case-inventory.json、各组 TRX|
|R1 实跑|session 150/150，retry 4/4，代理 3/3 和 4/4。四组退出码均为 0，无空组、失败或跳过|R1 runs.jsonl、filters.txt、r1-session.trx:918、r1-retry.trx:59、r1-proxy1.trx:36、r1-proxy2.trx:42|
|最终覆盖|首轮 387 条扣除 session 149、retry 4 和代理 7，保留 227 条成功记录。R1 覆盖原 160 条，新增注册拒绝 1 条。生产代码、其余用例、依赖及配置未变，复用其余成功输入。首轮 notice 中的同一通知用例以 R1 结果为准|首轮 case-inventory.json、各组 TRX，R1 reuse.txt、evidence-lines.txt|

- 修订依据。SecurityAuditService.cs:70–83 对 PostgreSQL 仅保留规范安全错误码，清除原因属于自由文本。测试在真实审计调用前核原原因，落库后核平台租户、操作、时间、策略、结果与原文清除，失败回滚不得送审。生产脱敏规则不变。
- 现行迁移 20261123213000_WorkflowNotificationCompatibilityV1.cs:36–53 将已有尝试的通知置为待核对。原用例期望 0，实为 3。WorkflowNotificationRelationalTests.cs:152–220 同时验证原记录到期后仍不重发，以及单独构造的待发记录按原退避时间从一次尝试到两次尝试、正确清除错误。未把模拟待发记录当成真实失败原件的自动重试。
- 首轮执行差异。owner 中的两条流程宿主用例最初未收到 DOTNET_ROOT，按仓库运行器补上后由 journal 单独验过。boot1 在临时运行脚本解析阶段因编码失败，无用例结果，修正后由 boot1fix 实跑。form 原预估 3 条，实际 4 条，未超限。代理筛选中的 untrusted 同时命中方法名，proxy1 实跑 7 条超限，proxy2 发现 0 条。首轮两组保留原件，不作最终代理验收依据。R1 对照 ServiceTokenHttpSqlTests.cs:297–304，固定同一方法后按显示名是否包含 `-proto` 分组。默认、不可信和伪造转发来源共 3 条，缺失、明文、重复和逗号拼接协议共 4 条，互斥且覆盖全部七例。
- 测试都经本机重任务锁，串行单进程，单组上限 900 秒，复用 Release 输出。独立运行脚本以 --jobs 1 --no-build 约束并发，底层 dotnet test 使用 --no-build --no-restore 和 MaxCpuCount=1。红态单条直接经锁运行。锁等待按工具报告整数秒累计。提交前复用未改动产品代码与未改动用例的成功记录。无测试跳过计入通过。

### R1 两条回归的复验依据

1. 首轮 session.log:3–10 的注册失败发生在 DatabaseConnectionFactory.cs:30。默认提供程序为 PostgreSQL，旧选项在 CrmIdentityConfiguration.cs:46–47 就被拒绝。R1 用同一配置夹具只替换连接选项，注册过程不打开连接。CrmIdentityConfigurationTests.cs:56–107 核两个租户的区域及各自唯一读取方、期限和发行方，保留错配拒绝，另验旧写法在注册阶段报原错误且未登记运行时服务。两条均在 r1-session.trx 通过。
2. 首轮 retry.log:18–26 在系统用户名断言处中止。R1 对照 DeadLetterNotifier.cs:197–217、AuditEvidenceV1.cs:7–21。IntegrationEventRetryRelationalTests.cs:98–187 保留事件的原始诊断、调用次数和退避时点，第三次死信后再扫描，尝试仍为三次且无下次计划。两次新上下文读取均只有同一条租户告警，核事件路径、状态码 500、固定动作、空用户名、正文及客户端地址。审计 JSON 只准十个字段，逐项核值及事件标识，时间与数据库的差值小于一微秒。r1-retry.trx 的原用例已跑到最后，首轮 deadletter.sql 仅为辅助证据。未改生产脱敏规则。
3. 本批与相邻测试、夹具共核对 70 份。DeadLetterNotifierTests.cs:24、97–102，IntegrationEventRetryDeadLetterE2ETests.cs:23、122–127 和 SecurityAuditServiceTests.cs:12–44 的原文断言属于内存分支。GdprSubjectExportTests.cs:30–54 读取直接种入的历史数据。DatabaseWiringTests.cs:202–271 的旧配置用于拒绝或固定提供程序测试。未发现第三份需要同类修改的测试，明细见 R1 的 adjacent-reviewed.txt 和 adjacent-review.md。只做静态排查的文件不计为测试通过。

## 剩余引用与工时重估

估计按本次约 0.6–0.7 有效小时、一次测试重编及隔离库安装成本推算。后续锁协议、跨模块消费者和公共依赖需逐项核实，不能按本批文件数等比套用。下列均为有效开发和定向复验工时，不含等锁、独立复核、再派工或部署窗口。未变更已批准的总预算。

|后续范围|未退出的引用与验收出口|重估|
|---|---|---|
|P15–P25|伙伴、订单、报价、采购、仓库。原生 SQL、并发和恢复、库存事务、旧名测试。P22 的 PurchaseRequestApprovalSqlServerTests.cs:25 仍引用 OA 旧阶段签名，移植后方可删除兼容入口|4–7 小时|
|P26–P51|空间事件、任务、CAD、导入、发布和恢复，区分仅旧名和真实旧夹具，核对并发、审计与回滚|10–17 小时|
|P52–P65|公共上下文和模型转换、锁、数据库枚举、连接与故障类型、公共夹具、宿主配置。包括 Wp5ReportsRelationalFixture、CoreBusinessRelationalFixture、MesReportTestScope.cs:35–36、WorkflowSqliteSchema.cs:28–37 的兼容处理。P63 宿主清理仍待后续，R1 已补注册反例|6–10 小时|
|P66–P72|所有消费者退出后再处理直接及传递引用、项目与锁文件，保留历史模型对照资源，按最终图一次验证|3–5 小时|
|第三步|eng/crm/browser-fixture 仍链接 LegacyOidcTestSchema，需迁出旧建表调用。required-cases.json 有基线已失效的升级筛选。OA 演练脚本、C02 升级与隐私演练、工具、环境模板和发布门均未改。逐项定位见 PG-ONLY-01/DELIVERY.md:188–215|沿用原 60–100 小时初估，未因本轮缩减发布门|

R1 已将两份测试及代理分组复验纳入本批。其他批次估算沿用首轮依据，未改历史证据、已有迁移和离线基准。

## 工作记录

首轮 2026-12-30T22:36:54.579599Z 至 2026-12-30T23:45:26.314356Z，按原回执计墙钟 4111 秒，等锁 1772 秒，有效 2339 秒。编译与回归原件在 D:/CP6-test-artifacts/PG-ONLY-02/a-20261230T223654Z/。

R1 从 2026-12-31T01:03:14.776704Z 续做，起始提交 2edfd45457ba211615bea9982a3d7f6602dc6141。截至 2026-12-31T01:39:00.2225369Z，墙钟向上取整 2146 秒，等锁 1779 秒，有效 367 秒。最终以 RECEIPT-r1.md 为准。R1 有效上限 1800 秒，整批目标 5400 秒、上限 7200 秒，累计测试重编两次。R1 原件在 D:/CP6-test-artifacts/PG-ONLY-02/a-20261231T010314Z/，隔离库已停止，见 cluster.log:28–29。本卡只作本地普通提交，不推送或操作 PR、台账、其他工作树和席位。

|本地提交|内容|
|---|---|
|7238c915b|报表、隐私、死信与结构检查|
|ff0b928cb|工作流、预算与 OA|
|60f306d75|身份登录、服务令牌、授权和关系夹具|
|3fbb87741|对齐 PostgreSQL 既有审计策略与通知领取语义，仅调整失败测试|
|2edfd4545|首轮逐例对照、验证偏差和剩余出口。R1 提交见本机续做回执|

## PG-ONLY-02C 空间运行代码、Core 审计及回填

本机 DEV-2 以主总控指定的 02A 候选 ec2b93f8eaeeedab4740019a52412935ced73c05 为基线，已含本地核实的 origin/main b1956ab7。本段只记录 02C 差异。证据根为 D:/CP6-test-artifacts/PG-ONLY-02/c-20261231T014424Z/。下文短名对应同名 .filter、.log 和 .trx，steps.txt 按步记录开始、退出码、等锁秒和结束。PRECHECK.md 和 pg-compare.txt 可分别核对改前清单和逐文件比较。

### 边界及旧测试对照

沿用 PostgreSqlOnlySourceTests.Migrated_runtime_sources_do_not_use_legacy_database，在 02A 清单上精确加入本卡 16 个运行文件和 3 个直测文件。结构红态见 red-source.log 第 6–49 行，开工源码 19 个文件共 44 处命中，1 失败、0 跳过。首次 red 的执行脚本换行有误，未启动测试，修正脚本后复用 red-build。没有改动其他批夹具、公共数据库实现、包、已合迁移、离线基线或发布配置。

|原类和方法|保留的判据|替代、筛选及新增覆盖|
|---|---|---|
|SpaceAuditLedgerTests.Audit_and_integration_event_model_matches_storage_contract|表名、列长和可空性、四条业务约束、UTC 转换和租户领先索引|同名，audit-model。改验 bpchar、character(64)、两种时间类型、生成容量约束和八字节并发列|
|SpaceAuditQueryServiceTests.Sql_server_projection_gates_evidence_with_datalength_case|服务端 CASE、长度门、租户、关联、排序和两种时间线各取 1001 条|同类 PostgreSql_projection_gates_evidence_with_utf16_length_case，audit-model。旧 16384 字节对应 8192 个 UTF-16 代码单元。audit-native 的 Projection_and_page_preserve_utf16_boundary_and_hide_other_tenants 另验真实投影、中文和补充平面字符、尾空格、超限、空值、分页和跨租户同体|
|SpaceIntegrationEventOccurredAtUtcSqlServerTests.Two_connections_serialize_all_batches_under_session_app_lock|独立连接、501 条跨批、等待、业务时间不变、ERP 行不改、锁释放|SpaceIntegrationEventOccurredAtUtcPostgreSqlTests 同名，backfill。用第一批已提交后的屏障替代触发器延时。此时无未提交的更新行锁，另会话零等待取同资源失败，第二实例不能处理剩下的一行，首实例提交两批|
|SpaceIntegrationEventOccurredAtUtcSqlServerTests.Invalid_time_zone_after_lock_releases_for_next_context|错误时区的原错误码、释放、另一实例完成、无剩余、再取锁|同一 PostgreSQL 类同名，backfill。另加 Disconnected_session_releases_lock_and_rerun_finishes_only_pending_batch，定点终止本用例在隔离库中的首实例连接，复核剩一条、重取锁和无时区空跑|
|新增 SpaceAuditLedgerPostgreSqlTests.Seed_reentry_keeps_one_admin_grant_and_preserves_regular_role|独立上下文两次初始化，管理员一份菜单和读权，普通角色原有动作保留且未获审计读权|audit-native。原 SpaceAuditPermissionSeedTests 由 audit-seed 单独复验|

独立类型检查只用显式 PostgreSQL 模型，不打开连接。真实关系测试通过 CoreBusinessRelationalFixture 或 SpaceRelationalFixture 验证回环、专用库所有权和迁移链。测试入口沿用原有显式选择，所列关系组均以实际执行数为准。旧回填测试文件随主类改名，旧类与旧投影方法在活动代码及筛选中无其他引用。Space 集成测试中的旧名称和分部归 02D，本卡只调用已有 PostgreSQL 路径。

### PostgreSQL 锁、时间和恢复对照

数字为本仓源文件行号。两个版本的 SQL 文本、取时、等待上限和重试常量按开工头与工作树逐项比对，未对旧表变量脚本作全文替换。

|路径|改前|改后|
|---|---|---|
|审计和 UTC 回填|审计先按发生时间和 Id 双降序分页，再以原 PostgreSQL 长度投影。回填 12–67、219–243 先固定连接，再等会话锁 30000 ms，锁内查缺，按 Id 每 500 条开 ReadCommitted 事务，复核后释放|SpaceAuditQueryService.cs 195–228、301–319 仍在 SQL 过滤并在反序列化前复核原长和深度。SpaceIntegrationEventOccurredAtUtcBackfill.cs 12–60、191–208、215–237 仍为原资源、30000 ms、每批 500 条且会话锁跨提交，自开自关。失败后仅补空值|
|种子|SpaceAuditPermissionSeed.cs 134–147、197–208，执行策略、Serializable、事务锁 15000 ms、写入并验不变量、提交|132–148、473、713 起保持同序及 15000 ms，删除旧死锁转换。SQLite 和内存的进程门保留，未知提供程序拒绝|
|并发槽|EfSpaceAiCapacityLedger.cs 47–127、SpaceAiWorkSlotQueries.cs 18–122，ReadCommitted 最多 3 次，租户锁 15000 ms，建槽、查已有、计数、按槽号领取，命令最多 30 秒|账本 47–119、查询 18–89 仍依次执行 ON CONFLICT、FOR UPDATE、活跃计数、LIMIT 1 FOR UPDATE SKIP LOCKED，原超时在 finally 恢复。未改变拒绝上限、租户和调用方事务门|
|预算和恢复|账本 199–275、364–383、446–467、726 起，15000 ms 预算资源锁，先请求行再期间持有行，按 Id 写回，过期批量跳过锁行。恢复 138–151、346–361、577–609 按写准入锁运行后重查重放|账本 190–241、331–340、403–413、674 起，原 ReadCommitted、最多 3 次、四段行锁 SQL 不变。SpaceAiRunRecoveryService.cs 142、350、577–606 仍按租户和运行定位，再查原键，不给其他关系库无锁路径|
|文件|EfSpaceFileSafety.cs 166–258、446、544、586–616，业务准入、作业行、尝试、准确文件行，再核数据库时间，提交前再核|166–261、449、547、589–613 同序。引用查询沿用调用方事务，缺失返回空，不补写不自行提交。保留原未知提交读回|
|克隆|EfSpaceVersionClone.cs 45、101、489–526、717–859、1347 起，启动最多 3 次，写准入、作业、尝试、三张独立临时映射、重核和提交|14、492–505、538、615、840、1030 起，40001/40P01 和 23505 两个精确索引不变，映射主体逐字一致。只在当前事务中运行，失败回滚，保留原作业和尝试恢复|
|CAD、设计、租约、Excel、底图|SpaceCadParseService.cs 1431，SpaceDesignV1Service.cs 6508，SpaceEditLeaseService.cs 119、350–378、452，SpaceExcelCadApplyService.cs 606，SpaceExcelCadApplyJobStepExecutor.cs 1867，SpaceUnderlayHistory.cs 306。各自解析源、楼层或初始化资源等待 15000 ms。设计准入、租约自有命令、Excel 确认和执行各最多 3 次|同一调用点（租约时钟现为 451）经 SpaceResourceLocks.cs 17–24 选择原 DatabaseUtcClock，依旧读 clock_timestamp()。独立测试才走注入时钟。租约有外层或待保存更改时不接管重试。Excel 执行仍先锁楼层、文件、元数据，租约 FOR SHARE 后以库时钟复核|
|生成和公共资源|SpaceGenerationApplyStepExecutor.cs 302–324、1610–1682，运行、写权限复核、版本、模型。SpaceResourceLocks.cs 11–20 转交原资源及毫秒值|313–324、1610–1668 三处 FOR UPDATE 次序相同，保留非关系测试。SpaceResourceLocks.cs 11–14 仍转交原事务、原键和原等待，未加重试|

### 权限、拒绝与后续办理

本次没有新增端点、状态、数据库角色或授权。下表是本批调用所依赖的原权限和判断顺序，未给普通角色增加迁移或恢复权限。

|身份与入口|原有权限和访问边界|拒绝、撤权和恢复|
|---|---|---|
|HTTP 公共链，Program.cs 3908–3943|认证前 PrivacyRestoreAdmissionMiddlewareV1，普通库需 pg_catalog 的 USAGE、pg_database 的 SELECT、current_database() 和 shobj_description(oid,text) 的 EXECUTE。带恢复标记时另查 restore_admission、源库身份、认证根、environment 和 restore_outcomes，源库权限只归恢复通道。登录或会话校验按路径读取 Sys_Users、Sys_Tenants、Sys_TenantSsoConfigs、Sys_RefreshTokens，带浏览器会话族时查 Sys_BrowserSessions，认证模式 access_sessions、session_evidence、interactions。沿用根锁 acquire 的 EXECUTE、cp6_platform_admin_guard_v1 的 USAGE，范围 environment 普通 SELECT、fences 行锁需 SELECT 和 UPDATE|恢复准入不可证返回 503。租户解析、Space 身份、CSRF、换密和授权各按原位置执行，失效后不得靠历史结果放行|
|审计 GET，SpaceAuditController.cs 29–77、LocationPublishController.cs 103–105|events、timeline 和 publish/events 均需 space-audit:read，按菜单、角色和动作查当前权限。public 的 USAGE，Space_AuditEvent、T_IntegrationEvent 的 SELECT。读审计按原逻辑另需 INSERT 和 cp6_cp936_length_v1 的 EXECUTE|功能关闭时前两项返回稳定 404，不查数据。授权后的无匹配返回空列表，当前租户外的相同关联键与未命中同体。读审计记录失败不阻止已授权的安全投影。无新增 GET|
|前台设计、CAD、租约、Excel、底图、生成恢复|各原入口的模型编辑、来源上传、接管等权限和站点范围不变。强制审计的 POST、PUT、DELETE 需要 public 的 USAGE、Space_AuditEvent 的 INSERT 和 cp6_cp936_length_v1 的 EXECUTE。授权和会话在原事务准入和提交点复核。模型、版本、来源、文件、租约和运行按入口读取，FOR UPDATE 和 FOR SHARE 同需对应行的 SELECT、UPDATE。写入使用既有作业、命令、幂等记录、历史和业务表权限|冻结时披露另过模型读权、对象与站点、会话复核。读权失效不返回原结果。锁忙或租约过期先刷新租约和版本，原键重试沿用原内容。强制审计开始失败不办理，结果记录失败按原操作查回并核业务状态，不因未知结果重新生成键|
|后台生成、文件、克隆、Excel|后台不走浏览器登录。复核作业、租户、尝试和输入，原设计门读取 cp6_space_gate_v1.job_inputs 并读写 heads，涉及行锁的作业、尝试、来源、文件、版本和模型需 SELECT、UPDATE。克隆需要数据库 TEMP、源快照 SELECT、目标 INSERT，含原有触发器、约束和按调用者权限执行的函数所需权利。AI 容量另需事务咨询锁、槽与预算表读写、用量表读写|SpaceFrozenWriteGate.cs 72–93 拒冻结或过时输入。争用按原策略重试，提交确认未知查回原作业和尝试，已完成不重复办理。文件不存在不写。额度不足不发放，过期可由清理任务再次领取|
|宿主启动，Program.cs 1934–1943、2049|无 HTTP 身份。回填需要 T_IntegrationEvent 的 SELECT、UPDATE 及会话咨询锁、解锁函数执行权。种子需事务咨询锁，查 Sys_Tenants，读写 Sys_Menus、Sys_MenuActions、Sys_RoleMenus、Sys_RoleActions，只补管理员角色|回填锁忙、时区缺失或无效时按原错误中止，配置正确后重启续跑。种子未获锁或不变量不成立整笔不提交，后续重入修复。无管理员之外的新增读权|

### 模型、白名单和规模

- 本批结构检查写集内不豁免任何旧库语句。按派工排除 CP6.Entity/DomainModels/Space 下 Space_AbcSnapshot.cs 40、Space_Aisle.cs 21 和 25、Space_CodeRule.cs 24、Space_Template.cs 25、Space_Zone.cs 28 的无界列提示。分别为 ResultJson、Polygon 和 Centerline、Segments、Params、Polygon。SpaceContext.cs 185、270–272、608、6188–6190 等由 SpacePostgreSqlModelConfiguration.cs 9–160 统一转换，保留长度、UTC 分类和 IsDeleted 默认值。SpaceContextDesignFactory.cs 12–18 及 SpaceInfrastructureRegistration.cs 41–57 只核装配，沿用 Space 迁移配置。测试隔离例外仅限原 SQLite 和 InMemory 分支。
- Core 基线 20261002161715_PostgreSqlCoreBaselineV1.cs 2889–2995、5504 起和 Space 基线 20261002161945_PostgreSqlSpaceBaselineV1 按已有链装入隔离库。SpaceContext.cs 445–583、2720–2739、2988–3047、3658–3738、4267–4387 的租户键、版本号和克隆操作唯一索引、租约唯一性、文件、运行、槽位和预算索引不变。无新迁移或隐式建表，克隆只使用原事务内三张临时映射表。
- 审计页最大 100、时间线最多返回 1000、查询区间最长 31 天。回填每批 500，锁跨批，断开后从未填行续跑。租户平台槽上限 3。预算清理沿用当前租户满足条件且未锁定的全部过期行，无新批量限制。未做生产规模压力测试。

### 真实库对照与补充探针

十项目见 target.slnx，按 Release /m:2 复用已还原的依赖。green-build.log 第 696–697 行记录 341 个警告、0 错误，未静默忽略失败。所有构建和测试按步骤经 heavy-guard。测试只用本席位回环端口，--no-build、--jobs 1，底层 VSTest MaxCpuCount=1。每组真实库用例最多四条。纯模型、内存、反射及语言检查不作 PostgreSQL 通过数。未运行全量或远端工作流。

- probes.log 第 3–7 行核验 Core 403 个迁移、Space 9 个、待应用 0。空库首次检查历史表时两条 42P01 已记录，随后两条迁移链完整。设计期和运行期关系模型差异为空、建表脚本逐字相同、迁移程序集及清单一致。catalog.log 第 2–92 行为真实列，第 93–172 行为索引，第 173–183 行为触发器。六个保留列均为 bpchar，审计摘要为 character(64)，事件时间为带时区时间戳，原 CreateDate 为无时区时间戳。Space 版本 Purpose 和 CreationSource 默认 0，租户实体 IsDeleted 默认 false，未把 Core 存量列推断为同一默认值。槽位、预算、租约、文件、运行、模型、版本、集成事件均保留 bytea 及 cp6_rowversion_v1。按迁移 SQL 核对租户领先索引、非空 RunId 和 CloneOperationId 的唯一条件及预算请求唯一性。
- Probes.cs 及 probes.log 验证无预建槽时五个并发请求恰得三个不同槽，锁住一个过期预留仍释放另一条，解锁后先释放一个再为零。文件缺失为 NotFound 且无新行。外层事务在保存点后建槽，回滚至保存点后无行，再建槽、释放保存点、其他连接仍不可见，外层回滚后无残留。
- Extra.cs 及 extra.log 验证同键并发恢复只生成一个当前替代运行。克隆用两个独立事务制造真实 40P01，回滚后第二次成功，再次重放返回同一作业。生成执行器在提交前由第二个连接对运行、版本、模型依次 FOR UPDATE NOWAIT，均得到 55P03，提交只增加一个内容修订和一个命令批次。仅该探针以限制租户、申请人和作业类型的测试授权替身进入业务路径，行锁和事务使用真实 PostgreSQL，不能据此声明宿主授权通过。
- Clone.cs 及 clone-probe.log 复用原完整快照数据及映射断言，调用当前事务内的 CloneSnapshotAsync。用目标最后一表的临时测试约束取得原生 23514，回滚到保存点后 12 张表无残留，原快照逐项摘要相同。重试验证原行和新行、逻辑身份、来源、校准、货架、库位、外部绑定及属性。外层回滚后再次核空。测试约束随保存点回滚，未改迁移。Scan.cs 及 scan-probe.log 仅在隔离库准备启用的租户并使用当前时钟，重放扫描成功和故障隔离两条原业务断言，使用测试扫描器，实际文件状态、作业、尝试和重试在 PostgreSQL 验证。
- 上述独立探针放在证据目录，未编入交付程序集。其结果单列，不抵消原测试失败。分别以 Probes、Extra、Clone 和 Scan 源文件定位。未测生产库、完整反病毒引擎或部署环境。

### 02C 首轮直测失败与复现（R1 前）

以下对照只替换 Space 基础设施的本批 13 个源文件，取自开工头，同一测试程序集、同一组其余依赖和所有权已核实的隔离 PostgreSQL 模式。第一次隔离构建因独立中间目录缺少 5 个引用程序集退出，补入本轮已编译引用后 opening-fix-build.log 为 0 错误。未对整仓开工头另建工作树或全量重编。failed-primary.txt 与 failed-opening.txt 的 12 个方法集合相等。原始预期和实际值逐条相符，单列为基线失败。

|候选分组|开工头 Space 对照|原方法与现象|现有证据和剩余出口|
|---|---|---|---|
|apply1|opening-apply1|Commit_fault_rolls_back_then_reuses_plan_on_retry、Apply_is_idempotent_and_commits_one_atomic_revision，预期 Queued 或 Succeeded，实际 Failed|SpaceAiAtomicApplySqlServerTests.cs 1153–1167 构造执行器未传 Main 授权。SpaceArtifactWriteTransaction.cs 54–59 明确拒绝。保留该拒绝|
|apply3、apply4|opening-set1|Reconcile_repairs_run_from_authoritative_committed_batch、Apply_materializes_hierarchy_rack_derivation_and_element、Apply_updates_existing_baseline_and_reconciles_rack_derivation，两条未成功，一条仍为 OLD-ZONE|同一执行入口。extra 另证三锁和同键并发恢复，仍需 02D 复验整个原提交、补偿与修复流程|
|files1|opening-set1、opening-set2|Scanner_outage_returns_file_to_quarantine_and_schedules_retry、Clean_scan_commits_file_job_and_attempt_atomically，租户不可用|SpaceFileSafetySqlServerTests.cs 1111–1116 创建随机租户上下文，未准备有效租户，15–16 固定历史时钟。EfSpaceFileSafety.cs 174–184 如实拒绝。scan-probe 另验有效租户及当前租约|
|clone1、clone4|opening-set2、opening-set3|Native_last_table_failure_rolls_back_snapshot_and_scheduled_retry_succeeds、Clone_remaps_row_ids_and_preserves_logical_identity、Planning_scenario_clones_pinned_history_without_taking_production_pointers、Empty_published_warehouse_clones_to_an_empty_draft，均在 Main 授权缺失处中止|SpaceVersionCloneRelationalEdgeTests.cs 39–54、SpaceVersionCloneSqlServerTests.cs 1186–1192 没有向处理器提供当前授权。clone-probe 另证映射、末表故障及回滚，不替代原后台调度和规划分支|
|design2|opening-set3|Create_element_accepts_null_content_hash_and_stale_fence_is_zero_write 第 1452 行原键重放期望 ParseChangesetStale，实际未抛异常|SpaceDesignV1Service.cs 758–767 先返回已登记结果，未到楼层租约时钟及新命令版本检查。需主控与 02D 核对重放合同，不在本卡改动业务判断|

### 验收结果与复用

首轮交付状态为 BLOCKED，续做结果见下文 02C R1。候选运行代码以 1f5b133a4 为准。下表仅计首轮有效筛选，每条用例计一次。四段本地提交只是拆分同一份已构建输入，未修改已测逻辑。失败对照、结构红态、单独探针及启动修正前的运行不并入候选计数。各组原始计数见 results.json。

|验收和筛选|发现|通过|失败|跳过|
|---|---:|---:|---:|---:|
|共用结构 source、审计模型 audit-model、原账本 audit-ledger、查询 audit-query、审计权限 audit-access、种子 audit-seed、时区 utc、端点反射 access-reflection|105|105|0|0|
|审计与种子 audit-native、双会话与断开 backfill|5|5|0|0|
|AI 容量 capacity1、恢复与生成 apply1–4|17|12|5|0|
|文件与底图 files1–3|10|8|2|0|
|克隆和楼层恢复 clone1–6|23|19|4|0|
|CAD cad1、设计 design1–4、租约 edit1–2、补偿 excel1、幂等 model1|21|20|1|0|
|capacity-plain1、apply-plain1、clone-plain1、gen、principal、parse、prepare、lease、match|54|54|0|0|
|SQL 生成 sqlgen、上下文装配 wiring、独立迁移 migration、ddl-space、ddl-core、ddl-generated|18|18|0|0|
|同根锁 erp-root、设计 erp-design、租约 erp-lease 和 erp-takeover、底图 erp-underlay、克隆 erp-clone|18|18|0|0|
|Excel 前台 erp-confirm 和 erp-compensate、后台 erp-worker-host、冻结门 erp-freeze|11|9|2|0|
|合计 58 组|282|268|14|0|

- A 组审计、时区、回填和权限门均有通过原件。B 组容量、首次建槽、过期跳锁、并发恢复、文件不存在及删除竞争由 capacity1、files2、probes、extra 验证。C 组 clone5–6 验证真实 40001 后恢复、调用方改动与事务、未知错误不重试和取消。Cad.cs、cad-probe.log 让应用时钟落后一年，先确认租约有效，再由另一连接持楼层锁跨过到期，释放后原 CAD 租约判断按库时钟拒绝并保留调用方事务。此探针直接调用 CAD 的取锁和校验方法。克隆及文件的原夹具失败详见上表。
- D 组 extra 的三锁探针、match、excel1、erp-confirm、erp-compensate、erp-worker-host、erp-underlay、wiring、ddl 各组及实际模型对照见同名原件。erp-root 按两种顺序在保存点内确认同根只锁一次，回滚后重取。首次 erp-worker 三例因脚本未传 DOTNET_ROOT，在宿主启动前失败。依照仓库运行器指定 .NET 安装目录后，原三例均通过。保留原件，不计重复次数。
- erp-freeze 两例为 SpaceFrozen_queued_apply_rechecks_frozen_or_revoked_at_the_worker 的两种入参。SpaceFrozenWriteGateWorkerPostgreSqlTests.cs 28–36 未像 SpaceExcelCadApplyWorkerWriteAuthorityPostgreSqlTests.cs 45 那样选择导入资格夹具，后者第 245 行要求 CanConfirm。两个预览的 CadReadyForConfirmation 和 CanConfirm 均为 false，早于冻结与撤权断言。opening-freeze 在相同测试宿主和开工头 Space 代码下同样失败。单独选择 SpaceImportPreviewPostgreSqlTests.cs 25–36 的模拟导入资格后 freeze-qualified 两例通过，仅证明该前提下的冻结和撤权分支，未替代未模拟的原两例。
- 本批未运行 02D 全部 Space 集成矩阵、02E 公共兼容清单、无关模块、全量回归及真实部署。无测试用例被当作已授权的生产资格、真实外部服务或上线证据。

### 02C 首轮交接与剩余出口（R1 前）

|范围|本次结果和待办|重估|
|---|---|---|
|P26–28|c2932f870 完成审计、回填和权限种子直测，独立交接点。主控仍需按最新主线和 02A 采用状态复核|复核约 0.5 小时|
|P29、P31–32、P34/36/39/41/51|9355d0743、b659d0673、1f5b133a4 分段保存在本地。原集成门未全绿，不据此采用。待主控核准夹具与合同归属后按受影响输入复验|复验约 0.5–1 小时，不含等锁|
|02D|按派工承接 P30、其他 Space 集成测试及共用夹具。上述 5 个生成、2 个文件、4 个克隆原用例需准备真实授权、租户和有效租约。另 1 个旧键重放预期由主控核合同，2 个冻结试验需决定导入准入前提。未代改任何一项|约 2–4 小时，依主控裁定|
|02E|公共配置、迁移归属与最终模型核对。上述列提示继续保留，不能按字面删列|约 0.5–1 小时|
|02A 与原 AC|主控负责 02A 接合和后续采用。WP13-07 已按派工解除等待，WP13-10 未开工。专项未单列在 task-definitions.json，本段只按 CARD.md 标出口，不改正式依赖、预算或状态|由主控排期|

## PG-ONLY-02C R1 复核修订

本轮从 `9befa0f445677b54e6f3be6176c24f82942e823d` 续做，原件在 `D:/CP6-test-artifacts/PG-ONLY-02/c-20261231T044604Z/`。只改测试及本记录。沿用前述产品版本、锁序、重试、权限和迁移，未改登记清单、门禁脚本或公共夹具的默认行为。

### 第一批复核与筛选

- `GrantStoreRelationalCases.cs` 的 `Grant_store_rejects_retired_provider_before_opening_a_connection` 原属 `GrantStoreRelationalTests`。02A 独立复核指出类筛选会选到 28 条，而 `oidc-provider` 要求 27 条。将拒绝用例独立为 `GrantStoreProviderTests`，保留打开连接前的失败判据。按 `scripts/Invoke-WmsPostgreSql.ps1` 第 25 行的完整类筛选运行，另用 `scripts/WmsPostgreSql.psm1` 第 27–41、56–67 行核对计数和大小写敏感的名称集合。
- `ServiceTokenHttpSqlTests` 的查询故障和目录不可用两个 503 分支都补查响应中没有 `access_token`，保留原错误、敏感内容和禁止缓存断言。该类 26 条 HTTP 用例均未纳入登记清单，只交 **PG-ONLY-R2** 评估登记，本轮不增删门禁。
- `PostgreSqlOnlySourceTests.cs` 在原 42 个路径上加入 `CrmOidcGrantStore.FamilyLogout.cs`、`CrmOidcGrantStore.SourceRetirement.cs`、`CrmOidcGrantStore.WebFamilyLogout.cs` 和 `RefreshTokenService.PostgreSql.cs`。原有 `HOLDLOCK`、`UPDLOCK`、`READPAST`、`ROWLOCK` 等继续按单词忽略大小写检查，新增 `GETDATE`、`GETUTCDATE`、`SYSDATETIME`、`SYSDATETIMEOFFSET`、`NOLOCK`、`XLOCK`、`TABLOCK`、`TABLOCKX`、`PAGLOCK`，不增白名单。
- `exact-filters.txt` 对照 30 项完整方法名筛选与各自登记条数、名称，`filter-files.txt` 和 `filter-symbols.txt` 记录筛选来源及涉及的名称。两批中的注册拒绝、报表拒绝、预算、OA 模型、结构检查、审计投影、种子、回填及生成拒绝均未扩大固定名单。MES 两个拒绝用例不在 `reports-empty` 的三个 MES 精确方法内。空间生成、克隆、文件、设计集成类保留原方法名，生成新增反例单跑，不加入 `space-ai`。冻结门仅加注释和单例宿主设置。日常运行器按发现结果分组，未改划分。空间演练第 205–221 行固定筛选和手工建模证据第 173–189 行要求的类及方法仍在。

### 首轮 14 条失败的复验

首轮 `failed-primary.txt` 与 `failed-opening.txt` 留存 12 个方法的失败对照，`erp-freeze`、`opening-freeze` 留存两种宿主参数。R1 保留原类名、方法名和入参。下表 14 条均已在本轮候选上通过，未拿首轮单独探针抵数。

|原失败及分组|本轮对照与实际判据|
|---|---|
|生成 5 条，apply1、apply3、apply4|沿用上表的原子提交、提交故障恢复、修复已提交批次、层级派生和既有基线更新。执行时钟改用本例当前 UTC。仅通过 `RunnerAsync` 为处理器准备实际角色 72、启用的用户、菜单、编辑和审核动作。额外的 `Commit_without_write_authority_keeps_the_draft_and_job_unchanged` 完成准备和校验后不传授权，提交返回 `JobProcessorUnavailable`，前后七种记录相同，区域、命令批次和明细均为空。|
|克隆 4 条，clone1、second/clone4|在完成事务中核实租户。空仓、完整映射、规划分支都用原作业处理器。末表失败用例先在缺授权时验证 `JobProcessorUnavailable`、未执行克隆批次、目标 12 表全空且作业仍在运行。再用原租约和授权触发 23514，核原件、回滚及调度第 2 次尝试成功。|
|文件扫描 2 条，files1|本例 UTC 对齐数据库微秒精度。干净扫描先设租户暂停，扫描器故障先设租户已过期。两者都先得到可重试的 `SPACE_FILE_SCAN_TENANT_INACTIVE`，文件保持隔离，作业与尝试保持运行。恢复同一租户，用原租约分别验证成功和隔离重试。扫描器为测试实现。|
|设计元素 1 条，design2|草稿版本推进后，原号同体返回首次结果，仅重放标志变为真。换新批次和命令号、使用当前楼层修订和过期内容版本，返回 `ParseChangesetStale`。每次分别以不跟踪查询比对版本、楼层、元素、属性、批次和命令，均无变化。|
|冻结门 2 条，erp-freeze|仅本用例的宿主设置 `ImportFixtureStartup.Flag`，模拟已具备导入资格。排队后冻结或撤权分别触发 `SOURCE_VERSION_FROZEN` 或 `SPACE_DESIGN_ACCESS_REVOKED`，均无应用副作用。同组另验未知结果在重领后仍阻止冻结，以及未选模拟资格时 `UNKNOWN`、不可确认、HTTP 422 且无应用作业。|

测试项目通过新增的 `SpaceWorkerWriteAuthority.cs:23–93` 实现 `ISpaceArtifactWriteAuthority`，仅由上述处理器显式选择。它在当前作业事务中调用 `DatabaseSharedContext` 和 `AuthenticationCompletionGateV1.AcquireAsync`，核实际租户的启用和到期。在生成提交入口及提交前，通过 `PermissionAggregator.BuildAsync` 走 PostgreSQL 权限读取器，校验原申请人、作业种类、角色动作及启用菜单。克隆按原实现仅请求租户核验。此处覆盖测试装配及真实数据库权限读取，未替换 WebApi 的授权实现，也未增加产品权限。

### R1 验收、复用与未覆盖

**R1 实跑 24 组，发现 100 条，执行并通过 100 条，失败和跳过均为 0。** 运行器在原十项目基础上加入本轮必需的 OIDC 测试项目。Release `/m:2` 一次构建，`main-build.log:697–700` 记录 341 个警告、0 错误，同一步关闭编译服务。未重编。构建和各组测试分别经 `heavy-guard`，按 R1 授权用两套隔离 PostgreSQL 18 和独立输出目录排队。每组 `--no-build --jobs 1`，由 VSTest 单进程执行，OIDC 按指定 27 条完整运行一次，其余每组最多四例。

|筛选与原件|发现|通过|失败|跳过|
|---|---:|---:|---:|---:|
|source、provider，结构和连接前拒绝|2|2|0|0|
|oidc27，仓库原筛选和逐名校验，见 oidc-gate.txt、oidc-names.txt|27|27|0|0|
|http503，两个服务令牌故障分支|2|2|0|0|
|apply1–4、apply-plain1，14 条已登记、1 条新增无授权、1 条非数据库|16|16|0|0|
|clone1、second/clone2–6、second/clone-plain1，含 3 条非数据库|26|26|0|0|
|files1、second/files2–3|10|10|0|0|
|design2、second/design1、second/design3–4|13|13|0|0|
|erp-freeze，排队后冻结或撤权、重领、无资格拒绝|4|4|0|0|

`groups.json`、两份 `steps.txt`、每组 `.filter` 和 `.trx` 记录实际输入与结果。`results.json` 按用例全名及参数去重，核对原失败 14 条、OIDC 27 条，以及上述四个空间集成类的登记项 14、23、10、13 条。全部在通过集合内。共 94 条使用隔离数据库，另 6 条为源码、打开连接前的拒绝或非数据库测试。

- 02C 首轮 58 组中，21 组 67 条（含 14 条失败）由本轮同类测试、结构和宿主结果替换。其余 37 组 215 条见 `reuse-c.json` 和首轮 `results.json`，产品输入、用例、依赖与配置不变，复用成功原件。首轮独立探针仅按原覆盖范围保留。
- 02A 沿用首轮 `case-inventory.json` 和该批 R1 的 `reuse.txt`、`evidence-lines.txt`。原 28 条授权测试由本轮 27 条登记和 1 条独立拒绝替换。原服务令牌 26 条中只改两条 503，其余 24 条沿用原 HTTP、正文格式、租户、表单、超长请求和代理验证。共用结构检查按本轮结果计一次。两批原统计有交集，不相加。
- 本轮关闭首轮 14 条失败及 02A 类筛选不符，未调整产品拒绝、注册清单和发布规则。未运行全仓、02D 其他用例、旧演练、真实环境或远端工作流。02D 的其他夹具与集成矩阵、02E 的公共配置和最终模型、第三步工具与发布门仍由主控排期。下表 9 条的准备和复验初估 1–2 有效小时，纳入 02D 原估算，不另增预算。

### 交接清单

|承接范围|定位和后续动作|
|---|---|
|第三步 3.1，CRM 工具与旧演练|浏览器 `eng/crm/browser-fixture/Program.cs` 第 50–59 行先建库再调用已停用的 `LegacyOidcTestSchema.CreateGrantTables`，可能留下空库。`eng/crm/erp-live-fixture/Initialize.cs` 第 108–110 行以旧连接调用身份初始化，现被 `IdentityBootstrapService.cs` 第 14–15 行拒绝。`eng/crm/identity-events-fixture/ProviderCases.cs` 第 83–88 行默认旧提供程序，`Program.cs` 第 51、174–185、391 行涉及已退历史迁移和旧授权存储，`IdentityLiveFixture.cs` 第 124–126 行也会在初始化被拒绝。显式 `provider-case PostgreSql` 另有入口。后续迁移或停用这些工具并更新说明，未连接旧库验证。|
|第三步 3.1–3.2，失效筛选|清单两项 `oidc-history-forward-*` 仍指向旧 `GrantStoreSqlTests`，原历史迁移用例在 02A 开工前已缺失。`scripts/invoke-oa-p0-staging-drill.ps1` 第 864–870 行仍选改名前的 `OaP0HistoricalSqlServerTests`，不能取得要求的至少一条结果。`scripts/verify-oa-p0.ps1` 第 62、110 行的旧 `SqlServer` 广筛也不会选中已改名的 OA、预算和回填类。后续应重做旧阶段演练及筛选，不能把普通 PostgreSQL 测试当作历史升级证据。|
|第三步 3.4，说明和历史边界|旧列类型说法见 `LocationPublishService.cs:524`、`LocationPublishServiceTests.cs:407`、`Sys_FieldAuditLog.cs:28`、`SpacePublishing.cs:10`。长度限制和载荷规模仍需保留。`OawfPermissionSeed.cs:18` 已标旧库留档，保留历史边界。`MesDashboardController.cs:85,96,107` 的三处旧过程名需与当前报表查询说明对齐，原地址不改。|
|02D，空间验证|静态发现 `SpaceValidationSqlServerTests.cs` 第 19、230 行的 `Validation_job_passes_reuses_and_preserves_ai_category`、`Incomplete_rack_blocks_version_and_emits_unified_issue` 分别经第 80、264 行进入第 452–456 行，处理器没有传写入授权。|
|02D，发布预览|同类调用在 `SpacePublishPreviewSqlServerTests.cs:375–379`。涉及第 17、213、287 行的 `Preview_is_deterministic_filterable_and_tenant_scoped`、`Adopted_location_create_is_wms_noop_in_publish_preview`、`Blocked_rename_preview_exposes_wms_impact`。|
|02D，发布编排|同类调用在 `SpacePublishOrchestratorSqlServerTests.cs:1155–1159`。涉及第 24、28、215、443 行的 `Wms_timeout_keeps_production_and_automatic_retry_completes`、`Wms_retry_rejects_tampered_persisted_mutation_before_applying`、`Success_activates_runtime_and_partial_requires_reconciliation`、`Historical_version_is_republished_as_new_attempt_without_rewriting_history`。最后一条还要核第 601–623 行历史重发执行器及发布编排授权。|

以上 9 条均在 `space-design-publish` 登记。共同依据为 `SpaceValidationInfrastructure.cs:492–504,576–600` 与 `SpaceArtifactWriteTransaction.cs:54–59`，历史重发另见 `SpaceHistoricalRepublishService.cs:485,554,605,624`。本轮只静态排查，未改、未跑，不推断它们从未被其他批执行或已实测失败。仅内存模式的 CAD 解析、Excel 预检和匹配用例不据此判为 PostgreSQL 失败。

## PG-ONLY-02B 伙伴事件、重放、采购和库位

本机 DEV-2，起点 `768eafc5c51171b2333933fa004927dfd1ef4666`，包含当时的 `origin/main`（`5e3ac29a7647786aebf8801468e6ac04863b219b`）。依据派工单第 46–65 行的裁定。交付时本地远端跟踪引用 origin/main 已前进至 6adace83134085ab85fce7b4aa613a94c2864ca4（#1615），其 Git 树与开工头相同。02B 仅交本地候选，尚无独立复核或远端采用结论。原件根目录为 `D:/CP6-test-artifacts/PG-ONLY-02/b-20261231T054540Z/`。开工对照使用十项目 Release 输出，产品和业务用例均取自起点，仅扩展原结构检查。

### 范围和红态

- opening-paths.txt、opening-hits.txt 覆盖原表 12 件。red-source.trx 及 red-source.log 第 6–26 行在 9 件本批文件发现 21 行旧实现，分别为 P19 六行、P20 四行、P22 九行、P25 两行。沿用 PostgreSqlOnlySourceTests 的单一断言，补入采购目录视图、旧会话号、方括号模式名和旧连接选项。最终按文件列入本轮 7 个产品源文件、7 个业务测试及夹具源文件，没有对整个模块作清零声明。
- P19 保留现有 PostgreSQL 单次取锁的 10000 毫秒预算、超时码和租户约束。去掉只由旧提供程序生成的死锁包装分支。P20 伙伴按租户及 CRM 账号、派送按租户及定长单号执行 FOR UPDATE。未动报价工厂。P22 只保留 PostgreSQL 的回调目标锁与原轻量测试路径，采购并发测试改用受管隔离库。最后消费者迁出后，按明示授权移除 OaP0SharedStageSqlServer 空壳，见 last-consumer.txt。P25 以原条件更新同一租约取得写锁。采购回调及库位消费在轻量分支前拒绝其他提供程序。
- 兼容项按路径保留。ErpDeliveryReplayService.cs:207、ErpInboxReplayService.cs:44、ErpRequestHandler.cs:340 的 `C03_REQUIRES_REAL_SQL_SERVER` 是已有异常码，本轮只改变提供程序判定。ErpSqlLock.cs:11 和 ErpOrderBridgeWorker.cs:43 的 `C03_REQUIRES_SQL_TRANSACTION` 不变。PurchaseRequestService.cs:231–234 和 WmsBinConsumer.cs:31–33 仅给既有 SQLite、InMemory 夹具留通路，轻量结果不计作 PostgreSQL 验收。
- ADR-DEVOPS-001-RELEASE-AUTHORITY-AND-REGISTRY.md 第 84 行明确保留历史类名。WmsProductionSqlServerTests.cs 第 32–43、116 行和 WmsProductionLocalTransactionTests.cs 第 19 行是同一个使用 PostgreSQL 的分部类。保留原类名、文件名、方法、发布筛选和清单，未更改 WmsProductionFactAttribute 或其他批共用的关系夹具。未改迁移、依赖、历史证据、离线基准或工作流。

**未纳入本批禁用检查的逐项核对。** 以下为开工头定位，均没有修改或豁免实际旧库执行语句。另行留待报价批的三件见剩余出口。

|路径与行号|保留原因|
|---|---|
|CP6.Core/Services/Erp/BusinessPartnerWorkspaceV1.MappingCommands.cs:252、MappingRenewal.cs:223、321、MappingStore.cs:167、174、Use.cs:206、300、398（同前缀）|scope_identity 为范围身份列，另有原观察、修订和行版本，均非旧库函数|
|CP6.Tests/Erp/BusinessPartnerMappingDecisionHttpPostgreSqlTests.cs:149、BusinessPartnerMappingRenewalMigrationPostgreSqlTests.cs:53、BusinessPartnerMappingRenewalPostgreSqlTests.cs:127、BusinessPartnerMappingRenewalRacePostgreSqlTests.cs:408–409、BusinessPartnerSupplementAuthorityPostgreSqlTests.cs:252|范围键查询、前滚、并发及授权样本使用原列|
|CP6.Tests/Erp/Wp0511SourceCheckPostgreSqlTests.cs:307|伪造 Owner 的拒绝反例|
|CP6.Tests/EstimateCalcServiceTests.cs:12–24、326–329|内存模型和历史列宽说明|
|CP6.Core/Services/ErpIntegration/ErpOrderAuthoritativePartnerUseSource.cs:41、54、97|NpgsqlTransaction 和范围列|
|CP6.Core/Services/Wms/MobileTaskV2Service.cs:487–492、1623，CP6.Entity/DomainModels/Wms/SlottingPlan.cs:50|轻量版本占位及关系事务。模型中的无界类型由 CP6.Core/Persistence/PostgreSqlModelConfiguration.cs:214–243、276 识别和转换|
|CP6.Core/Services/Wms/StockMovementService.cs:85、94–100、225–229|轻量分支及外层事务复用，不改变库存写入|
|CP6.Tests/WmsProductionLocalTransactionTests.cs:19、421、CP6.Tests/WmsProductionSqlServerTests.cs:32–43、116、CP6.Tests/Infra/WmsProductionFactAttribute.cs:22|发布合同的历史类名、Npgsql 物理会话及 CoreWms 选择器|

### 从宿主到提交的权限和锁

以下是本次变更前后相同的调用路径，按现有权限核对。未新增接口、跨 Owner 事务、角色或数据库对象，也没有声称完成普通角色的全链安装验收。

1. **公共宿主。** 正式 HTTP 路径沿用 Program.cs 第 3907–3943 行的恢复准入、认证、租户和授权。普通库需 pg_catalog 的 USAGE、pg_database 的 SELECT 及 current_database、shobj_description 的 EXECUTE。带恢复标记另核 restore_admission、源和目标标识、网络地址、源认证根、范围环境、版本和 restore_outcomes，限恢复控制身份。人类会话沿用 Sys_Users、Sys_Tenants、Sys_TenantSsoConfigs、Sys_RefreshTokens，有会话族时还读 Sys_BrowserSessions，以及 cp6_authentication_v1 下 access_sessions、session_evidence、interactions。保持模式 USAGE、认证根 acquire 执行权、cp6_platform_admin_guard_v1 的 USAGE、environment 读权，涉及 fences 和根行锁时需 UPDATE 及查询列读权。业务长度约束仍需 cp6_cp936_length_v1 执行权。未新增 Space 控制器写请求、强制审计或 job_inputs 访问。后台作业不经网页登录。
2. **人工重放。** ErpReplayController.cs 第 13–75 行和 ErpDeliveryReplayController.cs 第 12–91 行的 deadletters、delivery-deadletters 路由要求管理员身份、当前租户已配置，排除服务身份。集成运维路径经 IntegrationOpsController.cs 第 10–58 行和 ErpIntegrationOpsV1.cs 第 90–174 行，在 ReadCommitted 事务内绑定业务上下文、核读权和历史操作，再取认证根、复核当前人及动作权限、来源版本和资格，必要时由效果 Owner 保持准入。先锁操作，再按类别取消息及聚合、结果或桥接事务资源锁，重读资格，通过后才暂存。StageAsync 仍走既有同键 advisory 锁，未引入第二个业务根行锁。原件变化或冲突不能覆盖原决定。需原队列的 SELECT、状态 UPDATE、操作及审计 INSERT 和相关模式使用权。
3. **服务直接调度。** 收件和派送各自的 ScheduleOnceAsync 先核提供程序、开启 Serializable、同事务绑定业务库、复核租户启用和期限。收件按租户与操作号锁、查 InboxReplayAudit，再按消息锁 CommandInbox。派送按租户锁、查 DeliveryReplayAudit，按结果标识或桥接键锁资源，再按租户和标识对 Cp6_OutboxMessage 或 OrderBridgeDispatch 取 FOR UPDATE，需 SELECT 和 UPDATE。结果核版本、摘要、原信封与唯一死信并写回，桥接核租约、次数、结果及 T_Order 原单读权。主记录和审计同事务。40001、40P01 在释放原上下文后最多再试两次。原键同体返回旧回执，异体冲突不重置。
4. **入站与派送。** ErpIntegrationConfiguration.cs 第 107–130 行先验边车身份、主题、分区、类型和 1 MiB 上限。ErpRequestHandler.cs 第 25–146、184–224 行再验信封、租户和区域，进入 Serializable，人工续行先持认证根，切换伙伴路径先持 IAM。依次取消息、聚合锁，读写 CommandInbox、Aggregate、Request，核租户有效和伙伴写入资格，再对 T_WebBusinessPartner 取行锁并校验主数据，结果与业务同写。异体只累计冲突。40001、40P01 整笔再试一次，失败另开事务记录重试。桥接后台按租户、ReadCommitted、人工路径的授权根、桥接资源锁、派送行锁、租约及次数复核，人工路径再核原签发人、效果许可及来源，自动路径仍走原钩子。持锁时序、单次提交和十次耗尽条件不变。
5. **采购。** PurchaseRequestController.cs 第 78–97 行经 pur-pr:submit 和 IAM 当前执行人，服务核本人、租户及数据范围，读取未删除草稿及明细，依序核绑定、活跃实例、已发布版本，随流程写入单据、实例、待办和历史。自有事务才自行提交。审批或驳回由引擎核任务和办理人后回调，先查 pr_heads，已登记来源按原规则写 pr_approval_quarantine 并拒绝。未登记按原跟踪状态复用本事务暂存实体，否则对 Pur_PurchaseRequest 按 TenantId、bpchar 单号及未删除条件 FOR UPDATE，必要时重载。须有目标 SELECT、UPDATE，流程表相应读写和隔离表 INSERT。审批关联号按 Guid 值比对。回调不自行提交，旧关联不能覆盖重送。
6. **库位。** IntegrationEventDispatcher.cs 第 68–84 行的后台重试要求原租约，按事件标识传给 SpaceBridgeHook，不另造事件。WmsBinConsumer.cs 第 26–90 行在 Serializable 中按当前租户、事件、失败状态、租约和期限对 T_IntegrationEvent 条件 UPDATE，恰好一行后读取完成标记。普通发布继续使用原外层路径。读取 LocationDraftOwnerV1.cs 第 18–20 行的本租户隔离库位以及 SpaceBinAdoptionParticipantV1.cs 第 205–223 行的 anchors、reserved，两者均核身份或锚点。再批量读取库位、空间位置及相关库存，写 T_WmsBin 和原事件完成标记。需要相应模式 USAGE、查询 SELECT、事件 UPDATE、库位 INSERT 和 UPDATE。不改库存、不增全局锁、不在锁内新增外部访问。

### 状态出路和原键

本批没有新增状态或变更前端存档。下表区分原链已有的服务端处理，未对页面、真实外部投递或上线环境作判定。

|状态或观测|办理人及下一步|原键和写入结果|
|---|---|---|
|原消息已处理、重复或异体|边车重送同体返回成功。异体由来源方核对消息，不能覆盖原业务|保留旧原件，同键异体只累计冲突，拒绝为其继续出具证明|
|Processing、Pending 或调度成功|后台按原到期时间、租约与执行资格续办。原操作人按重放号读原决定和执行状态|首次受理记原键，已登记的同体重试读原回执。身份、原因或摘要不一致按冲突处理，不重置次数|
|过期、失租、来源或版本变化|原操作者重读资格与当前原件，活动租约由原工作进程完成或到期接管。撤权后不得新发|登记前拒绝不写成功。已发请求结果未明时先核原键，不能把 404、权限不足或暂时冲突当作未提交|
|故障、断线、UNKNOWN 或 NOT_OBSERVED|操作人按原号查询。确认故障回滚且条件仍满足才按原体重试，丢回包以持久回执为准|同键最多落一份审计。重放源失效不替换旧决定，不把暂时失败标为已完成|
|完成、拒绝、Blocked 或耗尽|Completed 查看原结果，Denied 或 Blocked 查看拒绝原因，Exhausted 由获授权人员核实依赖和资格后再发起合规操作|不把受控拒绝算作成功。未证明可更换效果 Owner 或自动解除阻塞|
|采购草稿、已送审、已批或驳回|申请人按权限送审，办理人审批或驳回。已批同关联幂等，驳回后原申请人可修改重送|并发读取同草稿的两次送审只保留一个活动实例。旧关联拒绝，约束失败回滚单据、任务、实例和历史|
|库位租约有效、失效或已完成|后台持有者写库位并记完成，竞争者失租不写。同一租约已完成则只取原结果。隔离区由来源 Owner 完成初始化或受控采用|失败回滚库位及标记，下一次仍按原事件核租约。重复投递不另造事件或重复处理明细|

### 原测试和替代判据

|原类和方法|保留判据与调整|PostgreSQL 入口及证据组|
|---|---|---|
|PurchaseRequestApprovalSqlServerTests.P0_AC_P06_ConcurrentDoubleSubmitReturnsOneActiveInstance|原来两次提交均返回唯一活动实例。现在用同一保存拦截器等两个事务都读到草稿，再同时放行，另核一条待办、持久状态及其他有效租户与不存在单号同拒绝|PurchaseRequestApprovalPostgreSqlTests 的同名方法，pur-race。CoreBusinessFact 在受管隔离库实跑，不要求旧阶段库|
|PurchaseRequestRelationalTests.Concurrent_double_submit_returns_one_native_active_instance|两个事务原版本相同，先后放行都得到同一实例|原类同名，pur-race|
|PurchaseRequestRelationalTests.Native_callback_write_failure_rolls_back_purchase_and_workflow_transaction|原生 CHECK 错误从旧 547 收敛到 23514，核约束名、不可重试、行版本、审批关联、任务及历史回滚并核目录无残留|原类同名，pur-race|
|PurchaseRequestRelationalTests.Callback_target_read_holds_native_lock_until_owning_workflow_transaction_finishes|不同后端会话，pg_blocking_pids 直接观察持有者，等待者解除后以 E-PUR-061 拒绝|原类同名，pur-race|
|PurchaseRequestRelationalTests.Actual_flow_engine_dispatcher_callback_commits_purchase_and_workflow_together|实际流程引擎经分派器持久化单据和任务，版本长度不变|原类同名，pur-flow|
|PurchaseRequestRelationalTests.Old_callback_cannot_overwrite_actual_rejected_then_resubmitted_correlation|驳回重送后旧审批号不能覆盖新关联|原类同名，pur-flow|
|PurchaseRequestRelationalTests.Purchase_request_creation_persists_an_implicit_uuid_v4|原生创建后重读版本 4 标识|原类同名，pur-flow|
|ErpHandlerRelationalTests.Real_preregistration_promotes_partner_with_atomic_inbox_journal_and_outbox、Missing_partner_has_stable_terminal_result_without_business_mutation|真实预登记、提升、收件、日志、结果以及缺失伙伴零订单。缺失用例基线已通过|原类同名，erp-native|
|ErpReplaySerializationRelationalTests.Inbox_replay_restarts_the_owned_transaction_after_native_40001、Delivery_replay_restarts_the_owned_transaction_after_native_40001|原并发重放、原生序列化错误、重建事务、审计唯一和业务结果全部保留|原类同名，erp-native|
|WmsBinConsumerRetryFenceTests.Fenced_consume_commits_bin_and_completion_marker_together、Fenced_consume_with_lost_lease_makes_no_wms_write、Fenced_consume_rolls_back_bin_and_marker_when_save_fails、Fenced_consume_holds_write_lock_until_marker_is_committed|原租约成功、失租、失败原子性和抢占阻塞，第一条增加新上下文同租约重投只返回完成标记且不再逐项处理|原类同名，wms-fence|

**开工头对照。** opening-erp.log 第 30–75 行显示 4 条中 3 条在预登记阶段抛 AUTHORITY_FENCE_UNAVAILABLE。ErpScenario.cs:46 直接创建没有 OperationsOwnerV1 的服务，BusinessPartnerService.Owner.cs:12–14、62–76 在授权入口先拒绝。按派工单第 51 行修测试装配。仅上述两个测试类改用 ErpReplayPostgreSqlSetup，按租户准备启用的测试人员、普通角色、本人范围、伙伴名称字段目录和新增动作，以同一主体和上下文调用真实 Owner 和预登记服务，保留原状态、行版本、绑定、报价及建单路径。未改共用 ErpScenario、SqlDatabaseFixture、ErpRelationalFixture 和生产授权条件。服务测试使用受控身份，不是交互登录验证。opening-pur 4 条通过，计入对照，不计候选新增通过数。

**筛选。** opening-list.log 和 green-list.log 两次各发现 32 条，filter-comparison.json 逐名核对。required-cases.json 第 263–266、305–308 行的 ERP 2＋2 名称不变。采购第 350–354 行为精确 5 条，另有原 UUID 用例和新类下的原 P06。verify-oa-p0.ps1 第 61 行 PurPr 旧筛选本来就不含该独立类，第 62、110 行 SqlServer 广筛不再覆盖迁出后的 P06。直接筛选 `FullyQualifiedName~PurchaseRequestApprovalPostgreSqlTests`，旧脚本切换由脚本批次接手，不改发布合同。WmsPostgreSql.psm1 第 56–82 行与 required-cases.json 第 438–468 行的 8 条主用例和 17 条 Bug163 精确名称、过滤条件、数量一致。该 25 条仅作发现对照，未重跑，不计业务通过。

### HTTP 夹具对照

erp-http 原先 8 条均在服务注册时因旧连接格式报错。opening-http 用留存的开工头 Release 程序集做对照，原分部文件 17 条均在进入断言前以同一原因失败。ErpHttpAuthorizationTests.cs 第 398–402、436–448、656 行改用 PostgreSQL 格式的无凭据环回占位。只在明确为内存队列的测试宿主中移除需要共享真实事务的可选 ErpIntegrationOpsV1，保持原有控制器直达服务的输入检查。生产注册和拒绝条件未变。真实库分部新增正式运维服务已注册断言，由 fix-ops、fix-message 分别实跑，内存结果不证明线上权限。

同类名 ErpHttpAuthorizationTests，原方法均未改名，按 fix-http.filter 运行以下 17 条。另两条真实库分部各用独立 PostgreSQL 根目录执行。

|原方法和现方法|判据|组|
|---|---|---|
|Csrf_enabled_cookie_free_event_ingress_reaches_its_sidecar_and_contract_checks，3 条|边车校验、无效消息丢弃、无新增请求|fix-http|
|Csrf_event_exemption_does_not_include_adjacent_or_child_paths，2 条|相邻路径和子路径不豁免|fix-http|
|Independent_service_scheme_validates_signature_issuer_audience_lifetime_and_claims_over_http|独立服务认证及无效身份拒绝|fix-http|
|Read_rechecks_recorded_revocation_and_current_tenant_client_authority|撤销及当前租户、客户端复核|fix-http|
|Request_metadata_is_single_valued_tenant_bound_and_not_overridden_by_query|请求元数据唯一且不能覆盖租户|fix-http|
|All_read_routes_return_only_matching_tenant_key_and_allowlisted_projection_fields|仅读本租户原键及允许字段|fix-http|
|Replay_requires_human_admin_and_never_accepts_service_read_credentials|人类管理员准入，拒服务身份，无效输入零审计|fix-http|
|Delivery_replay_routes_reject_anonymous_nonadmin_and_nonhuman_actors，3 条|结果和桥接重放的角色、身份、租户拒绝|fix-http|
|Delivery_replay_admin_bearers_reach_the_real_service_input_guard_with_csrf_enabled，2 条|管理员到达真实服务入参拒绝，审计为空|fix-http|
|Delivery_replay_admin_cookies_require_csrf_before_the_real_service_input_guard，2 条|先验 CSRF 再验服务入参|fix-http|
|Integration_ops_exposes_authenticated_main_catalog_on_postgresql|权限、期限、异体、故障回滚、丢回包、并发同键、同单双工作进程仅一个效果。测试效果 Owner 和外部投递为受控实现|fix-ops|
|Business_partner_original_proof_matches_real_commands_and_denies_unverified_sources|原消息处理、同键异体冲突、跨租户和原件不符拒绝|fix-message|

### 实跑和复用

本机 PostgreSQL 18.6，端口限本席位的 55471–55479，使用新建的隔离库和已核归属的 WP4 测试库。未访问真实库。target.slnx 列出九个主项目和直接涉及的 ERP 关系测试项目。red-build.log 和 green-build.log 分别为开工对照及候选 Release /m:2，均 322 个警告、0 错误。为修正 HTTP 夹具和扩展结构检查，仅重编一次 CP6.Tests，fix-build.log 第 493–500 行为 244 个警告、0 错误，编译服务已经关闭。各步单独由 heavy-guard 执行。测试用 --no-build、--jobs 1，底层 VSTest MaxCpuCount=1。直接指定开工头 DLL 对照时 VSTest 忽略项目级编译参数，没有执行构建。证据见各组同名 .filter、.trx、.log、steps.txt、results.json、final-counts.json。

|验证组|发现及结果|覆盖和复用依据|
|---|---|---|
|fix-source|1 通过|最终 14 个本批源文件进入原断言，含 HTTP 旧连接选项。此前 green-source 1 条不重复计数|
|erp-native|4 通过|原处理器 2 条和原生 40001 两条。每轮竞争有两个后端等待者，失败后新建上下文及事务，最终两个提交仅一份操作审计。未单独注入 40P01|
|fix-ops、fix-message|各 1 通过|HTTP 分部共用装配已变，新增运维授权注册断言。首轮 erp-ops、erp-message 各 1 条通过，不重复计数|
|erp-use、erp-mapping|4 条中先通过 3 条，余 1 条补验通过|WP04-02 的原件、冻结及外层回滚。WP04-03 首次因运行器未传 DOTNET_ROOT 在启动前失败，按 run-cp6-tests.py 第 370 行补齐后只复验这一条|
|fix-http|17 通过|原 10 个方法的全部轻量参数组合，启动失败及输入变更见上表|
|pur-race、pur-flow|各 4 通过|P06、原 6 条关系用例及 PermissionsRelationalTests.Production_data_scope_filters_real_purchase_requests_and_preserves_tenant_boundary。pur-race.trx 记录真实阻塞、释放前未完成和检查约束分类|
|pur-legacy|3 通过|WP07_02b2_rejects_modified_source_and_legacy_callback_is_quarantined、WP07_02b1_original_submission_round_stays_bound_after_simulated_rejection_and_new_revision、WP07_02w_quarantine_cannot_mask_current_round|
|pur-unit|31 通过|PurchaseRequestApprovalP0Tests、PurchaseRequestServiceTests、PurApprovalTests、PurApprovalIntegrationTests 全类，保留轻量路径|
|wms-fence、wms-isolation|4 和 2 通过|库位租约组及 LocationInitialization_real_bin_deactivator_and_publish_reader_fence_identity_and_anchor、SpaceBinAdoption_parent_child_commit_preserves_isolation_and_legacy_writers_cannot_consume|
|wms-unit|16 通过|WmsBinConsumerTests 全类及 DeleteRack_ThenRepublishSameCode_BinRebuiltActive_NotRejected|

去重后共 92 条通过，其中 PostgreSQL 27 条、轻量回归 64 条、源码检查 1 条，最终失败和跳过均为 0。最后一次重编只改变两个测试文件，未改 ERP 产品和独立测试程序集、伙伴映射、采购、库位的测试代码、依赖和相关运行参数，复用其同输入结果。用例发现不计通过。未跑全量、其余旧 ERP 矩阵、外部系统、真实浏览器、SQL Server、DEV、远端工作流或发布演练。未修改已合入的迁移，不将本机 18.6 的结果作为 18.7 发布证据。

### 剩余出口和重估

task-definitions.json 没有该清理专项的独立依赖边。按派工单划分工作，未写入台账。以下是后续工作的有效工时估计，不新增预算，不含等待与复核。

|出口|现状及负责人|估计|
|---|---|---|
|P18、P20 报价工厂、P21|等待 WP04-12c2 合入后由主总控另派。OrderService.cs:139、ErpQuotationOrderFactory.cs:23、46–59、DocNumber.cs:31、52–80 保持原状。仍须核普通、欠交、CRM 和正式报价多行建单、伙伴不可见、跨入口 ORD 唯一和外层回滚。本次 ERP 单据样本不抵扣这一组|约 2–4 小时|
|旧脚本和 ERP 共用夹具|P06 的旧广筛迁移、其余调用 ErpScenario.RegisterPartnerAsync 的旧场景和旧配置选择器由后续脚本及 ERP 夹具批次复核。只实跑本段所列的四条 ERP 独立关系用例，未改 03A 共用入口|约 1–3 小时，按后续实际消费者重估|
|PG-ONLY-R2 已知发布阻塞|PG-ONLY-01/DELIVERY.md 第 157–169 行的移动部分完成、补货、来源范围、功能开关审批四个业务效果仍未接通。另有 Bug163 的 LPN 创建与标签命令加入或保留调用方本地及环境事务四项，以及 LPN 失败保留本地回滚与环境中止两项。原断言和登记数全部保留，不能用拒绝替代成功。发布前须由相应 Owner 和 PG-ONLY-R2 解决|按业务路径裁定后另估，本批未解除发布阻塞|

## PG-ONLY-02D 空间集成测试与受管 PostgreSQL

DEV-2 按本机专项派工单第 59–92 行执行。开工头 `020948a83f46606a58a2ed507ba8dabf98aeea32` 含 02B 候选和已接合的 02A、02C。专项未在 task-definitions.json 单列。仅交本机测试候选，不代表独立复核、远端采用或演练放行。证据目录为 `D:/CP6-test-artifacts/PG-ONLY-02/d-20261231T065108Z/`。

### 基线与核对办法

- files.json、inventory.json 和 cases.json 冻结派工表 44 个文件、原行、类、分部、注解、集合、方法与参数。旧门标注为 34 个文件共 156 处。开工程序集实际发现 Space 195 条及 CP6.Tests 5 条，共 195 个方法、200 行。open.log、open-core.log 和 opening-discovery.json 逐条对应，无额外参数行。此数含暂留范围，不等于本批通过数。
- 原结构检查 PostgreSqlOnlySourceTests.Migrated_runtime_sources_do_not_use_legacy_database 在开工版本纳入候选 34 件后失败，red-source.log 第 6–80 行共 75 处命中。随后按各段实际改动路径收紧检查，未给已迁出的文件添加例外。依赖原 SpaceSqlServerCollection.Name 的类仍共用同一个禁并行集合。仅未选空间业务库时跳过业务 Fact。显式选择须为 PostgreSql，不可与迁移库混用。原受管夹具核专用角色、回环、库名、归属和迁移历史，再应用 Core 与 Space。用例仅释放自己的上下文，不再逐例建删库。
- 保留主类和分部、先前仅 PostgreSQL 的反例、模型或内存用例及独立迁移用例。只改现用登记的 Filter、CaseCommand、RequiredCaseNames、SourceDefinitions 和整组迁完后的 ProviderEligibility。已登记的名称一对一替换，ExpectedCases、历史 SourceEvidence 及无关项保持原值。checks 文件核验筛选、命令、所需名称集合和条数，discovery 文件核验实际发现。旧历史登记不以现用迁移冒充。
- 逐项表中每个现方法以表头的现类名为准。除单列的 CP6.Tests 外，项目和命名空间均为 `CP6.Space.IntegrationTests`。分组名对应同名 .filter、.log 和 .trx，过滤条件是 `FullyQualifiedName=命名空间.现类.现方法` 的精确并集。p 后为派工表编号，s、c、m、p 分别表示受管空间业务库、Core 报表库、独立迁移库、无外部数据库。参数行按实际显示名逐行计数。每次只跑一组，每组最多四行。
- 十项目 Release 使用 target.slnx、/m:2、已还原依赖，逐步经 heavy-guard，单独关闭编译服务。开工 red-build.log 为 341 个警告、0 错误。第一段 green1-build.log 中 CAD 解析并发的两处局部变量未接回受管连接，编译失败，未运行候选测试。更正后 correct1-build.log 为 266 个警告、0 错误。克隆末表约束的两处 EF1002 提示涉及测试内随机生成的 Guid 和固定前缀，不接外部标识。测试使用 --no-build、--jobs 1，底层 VSTest MaxCpuCount=1，按 TRX、退出码和实跑名核对。

### 本轮验收结论

34 个表内文件迁出旧实现，另新增业务 Fact、扩展作业授权夹具及共用结构检查，同步当前筛选。按原始显示名、参数、TRX 和返回码核对。final-results.json 留存每条最终采用的分组，initial2.json、initial3.json 保留修正前结果。源代码检查、故障对照、反例进程和复用证据均不叠加到下表。

|范围|发现并实跑|最终通过|失败|跳过|其中隔离 PostgreSQL|
|---|---:|---:|---:|---:|---:|
|P29–35|77|77|0|0|69|
|P36–41|40|40|0|0|37|
|P42–46 普通用例|54|54|0|0|44|
|P43 保留的旧恢复选择反例|2|2|0|0|0|
|合计|173|173|0|0|150|

最终仍发现 200 条，其中 141 条全名发生变化，参数值、分部归属和发现行数保持一致。其余 27 条本轮未执行，分组见剩余出口。现用清单 62 项中 9 项涉及迁名，共 148 行，135 行改名、13 行同名，逐名核实均在通过集合内。其余 53 项逐对象无差异，包括 wms-business 25、oidc-provider 27 和 identity-provider 28。它们未在本轮重跑。历史来源、原计数和离线证据未改。

|登记项|原数与现数|名称变化|现归属|
|---|---:|---:|---|
|space-ai|13|13|受管空间库|
|space-ai-caller-pg|1|1|仅 PostgreSQL 调用方未决改动|
|space-capacity-file|13|10|受管空间库|
|space-clone|23|23|主类和两个分部|
|space-design-publish|41|41|设计、验证、发布和 WMS|
|space-jobs-generation-retention|23|17|作业、生成和保留|
|space-cad-assets-collaboration|25|25|CAD、资产和协作|
|space-mapping|4|4|CAD 和 Excel 映射|
|reports-core-space|5|1|独立受管 Core 报表库|

第一至三段的 map、groups、checks、discovery、results 文件分别记录文件与方法映射、执行分组、登记对照、逐名发现和采用结果。checks3.json 对应上述最终清单，final-scope.json 记录变更字段及实际路径。各阶段的失败原件均保留。只对输入已变化或失败的用例补验。

### 真实数据库、事务与授权

- 第一段 ee62dbc79。空间 69 行、独立内存或模型 8 行，共 24 组 77 行。source1 通过。p30-s04.trx 第 20–21 行用三个物理会话核实阻塞、40001 传回、调用方 Added 未丢、重放及运行锁各读一次。p33-s01 和 p35-s01 的 TRX 第 13–14、22–23 行均记录两次真实 40001。楼层、CAD 的受控 40P01 在保存拦截器注入，保留取消、未知错误和耗尽断言，按事务标识确认整笔重试。两类证据分开。p32-s01 第 13 行为真实末表约束 23514。约束按本例租户、版本、随机名称隔离，在 finally 中撤销并反查，未留下业务迁移。
- p33-s01 验证调用方持有事务时楼层操作被拒，原事务与保存点仍在，保存后回退即不可见，释放后能再写，第二个连接在外层提交前不可见，外层回滚后两次写入均不留存。p34-s01 在驱动确认提交的回调中主动关闭写入连接，再抛出指定的回包丢失异常。新上下文从库中读到唯一映射，同键同体返回首次版本并标为重放，版本和幂等记录各一行。这是实际 PostgreSQL 提交加受控故障，并非外部网络事故。
- 第二段 02bbbcd3b。独立迁移 1 行、空间 36 行、独立模型及内存 3 行。green2-build.log 第 700–703 行为 343 个警告、0 错误。p38-m01.trx 第 21、24、27 行核未迁时 0/9、迁后与终检 9/0。首验 39 通过、1 失败。p38-s02.log 第 6 行及开工程序集 opening2-1.log 第 9 行都缺预期的真实 40001。直接指定开工 DLL 时 VSTest 忽略项目级参数，未调用编译。验证服务在 SpaceValidationInfrastructure.cs 第 147–170 行先读配置和快照、后开事务取锁。原夹具把第一笔挡在取配置阶段，第二笔可先完成。改由 ValidationSaveGate 在第一笔持锁并准备写运行时暂停，等第二笔建立 Serializable 快照再放行。correct2-build.log 第 60–63 行为 23 个警告、0 错误。p38-race.trx 第 13–14 行实见 40001，先写方新建，等待方复用，检查最终仅一个作业和一个运行。source2fix 通过。其他 39 条没有改动判据或运行输入，按原件复用，最终 40 行全部通过。
- 02C 交接的 9 条先用开工程序集对照。base-validation 中两条分别预期 Blocked、Passed，实为 Queued。base-Preview 三条、base-Orchestrator 四条均被 Validating 版本拒绝预览。SpaceValidationJobProcessor 在 SpaceValidationInfrastructure.cs 第 576–600 行开始与完成时均需主库授权，SpaceArtifactWriteTransaction.cs 第 54–61 行拒绝缺失授权。p38-s01 在原领取内先做无授权反例，核 JobProcessorUnavailable、校验仍在排队、作业仍在运行，再接入同租户授权完成原断言。未将拒绝改成成功。
- 权限入口为测试进程直接构造服务或处理器。无 HTTP、认证前恢复、浏览器会话、路由、IAM 管理或控制器强制审计变更。没有新增数据库角色、授权、函数或触发器。隔离库管理身份的结果不代表普通角色授权验收。WebApi 的 SpaceArtifactWriteAuthority 为内部类型，空间测试项目没有引用宿主，不扩程序集可见性或包。沿用 SpaceWorkerWriteAuthority 显式准备隔离租户，复用正式 DatabaseSharedContext、AuthenticationCompletionGateV1 及 PermissionAggregator 的 PostgreSqlPermissionReader 分支。校验及克隆仅核当前租户，生成还核原申请人、启用菜单、角色动作。实际读取 Sys_Tenants、Sys_Users、Sys_Roles、Sys_UserRoles、Sys_Menus、Sys_MenuActions、Sys_RoleActions 等，准备数据只写本轮隔离库。
- 作业元数据按原事务先取得认证根，读租户，再按租户及作业号锁 Space_Job，常规使用 FOR SHARE，完成使用 FOR UPDATE。两者均需相应 UPDATE 权限。使用数据库时间复核领取、期限及提交条件。设计写有额外 cp6_space_gate_v1.heads 和 job_inputs 的版本、绑定、申请人及输入核对。版本校验先读配置与快照，进入可串行化事务取版本资源锁，再读版本、冻结状态及依赖，决定复用或共同保存作业和运行。事务内临时冲突最多按原界限重试，调用方未决事务不被接管。扫描租户暂停或期满保持隔离，租户恢复后按原领取继续。旧入口、已发布历史和禁用路径不被借作重试后备。

### 选择和回收边界

- negative-results.json 逐项关联同名 negative-*.trx。未选业务库的 negative-none 只发现一条并提示需指定受管库，跳过一条，不计入任何通过数。unsupported、missing、wrong-role、wrong-db、wrong-owner、mixed、nonempty 分别为不支持的提供程序、缺连接、WP6 错用途、WP5 错库、同前缀的错误实际归属、业务与迁移混选、迁移库有异物。七次各精确发现一条并失败，逐项核对拒绝原因。未把失败进程算作成功用例。有效选择见各业务组的 WP5 归属与 Core 403、Space 9 个迁移、待应用 0 记录。独立迁移库使用不同归属。只在本机隔离实例内构造数据，未连接真实库、旧库、DEV 或启动容器。

### 第三段复验及权限

第三段 51f0e71b9。green3-build.log 第 700–703 行为 343 个警告、0 错误。18 组先验 54 行，50 成功、4 失败。另跑原选择反例两行。仅集中修正受影响的三个测试文件。correct3-build.log 第 60–63 行为 23 个警告、0 错误，编译服务在同一步退出。本段三组补验共五行，含与超时用例共用重试分支的篡改拒绝原例。其余 49 行用初验的单条成功记录，不把失败组整体记绿。source3fix 复验通过。

|入口及原件|原因、补验和边界|
|---|---|
|p43-s01 第 6、23 行，opening3-1 第 9 行，p43-gate|开工版与候选均在入队提交时报 23514、SPACE_WRITE_GATE_UNAVAILABLE。旧夹具随机生成版本号。按 SpaceFrozenWriteGateV1 迁移第 62–69、110–139 行准备真实版本和编辑来源，核 job_inputs 恰为导入和场景作业，文件扫描保持排队，原 18 个步骤和两次领取断言保留。步骤执行器仍为记录型测试实现。p43-s01.trx 第 13 行另见真实 23505 及作业尝试号约束。|
|p44-s01 第 8、16 行，p44-alone 第 8 行，p44-lease|补齐验证授权后，原超时装饰器在重试时仍走无租约的公开写入路径。单独复跑重现。第一次继续注入超时，第二次重新构造编排器并使用正式 Cp6SpaceWmsAdapter，由 SpacePublishOrchestrator.Execution.cs 第 704–708 行传递重新领取的租约。两次尝试后激活目标版本并核审计和指标。另一例对已篡改批次仍在应用前拒绝，发布指针和库位保持原状。|
|p44-s01 其余两条及 p44-s02|校验、发布、历史重发执行器和其内层克隆使用同一隔离租户，载入实际租户状态。成功激活、部分执行转对账、历史重发新建尝试且不改原历史、三条预览断言通过。部分结果和首次超时为受控适配器行为。02C 交接的九条均已逐条复验。|
|p45-s01 第 7、23 行，opening3-2 和 opening3-3 第 9 行，p45-lease|开工版与候选直接调用 ApplyBatchAsync 写新批次均被 SPACE_WMS_PUBLISH_LEASE_REQUIRED 拒绝。通过 SpaceJobCoordinator、EfSpaceJobQueue、EfSpaceJobLeaseStore 真正入队、领取和结束。直测用强类型委托反射绑定编排器使用的内部 ApplyPublishBatchAsync，不扩大产品可见性。无租约、对象错配及领取代次错配均拒绝，库位和操作表无写入。有效租约验证实际应用、公开入口重放、部分成功、唯一约束和库存货主筛选。该直测只准备发布作业及批次，完整发布尝试由 P44 覆盖。|
|P45 Core 及 P46 资产|Core 5 条用独立 WP5 报表库和每例独立租户，保留行版本、两个空码、非空唯一、两阶段换码与楼层筛选。控制塔外部查询和采纳目录各保留原桩或模拟器。资产与货架继续按指定约束名和 23514 核验跨租户归属。|

发布写入依次核隔离与已提交重放、进入可串行化事务、取得认证根、共享 Core 与 Space 事务。SpacePublishEffectAuthority.cs 第 51–90 行按租户、作业、发布对象及领取代次锁 Space_Job，读 Sys_Tenants，以库时核租约。Cp6SpaceWmsAdapter.cs 第 243–324 行在写 WmsBins 和 SpaceWmsOperations 后、提交前重核。错误对象、无效代次、撤销或过期没有独立提交。新增的是测试装配，对生产角色没有新授权。无租约的新写入仍由第 257–258 行拒绝。

### 第一段 容量、原子应用、文件、克隆和 CAD

#### P29　SpaceAiCapacityPersistenceTests（类名不变）

原文件 CP6.Space.IntegrationTests/SpaceAiCapacityPersistenceTests.cs。文件名不变。

|原方法及开工行|判据|现方法|登记筛选|本轮分组与结果|
|---|---|---|---|---|
|`Ef_model_and_registration_freeze_capacity_boundaries`（22）|容量模型与服务注册边界一致|同名|独立精确筛选|p29-p01，1 通过|
|`Three_concurrent_slots_succeed_and_fourth_is_rejected`（76）|并发三槽成功，第四槽拒绝|同名|space-capacity-file|p29-s01，1 通过|
|`Budget_is_atomic_idempotent_and_usage_charges_once`（184）|预算原子扣减，同键只计费一次|同名|space-capacity-file|p29-s01，1 通过|
|`Expired_unsent_budget_releases_but_monthly_charge_remains`（303）|释放未发送的过期预算，保留月累计|同名|space-capacity-file|p29-s01，1 通过|

#### P29　SpaceAiRetentionTests（类名不变）

原文件 CP6.Space.IntegrationTests/SpaceAiRetentionTests.cs。文件名不变。

|原方法及开工行|判据|现方法|登记筛选|本轮分组与结果|
|---|---|---|---|---|
|`Cleanup_purges_payloads_but_preserves_audit_identity`（20）|清理载荷，保留审计标识|同名|独立精确筛选|p29-p01，1 通过|
|`Cleanup_skips_retention_holds_and_published_history`（83）|保留已发布历史和持有中的数据，两组参数独立验证|同名|独立精确筛选|p29-p01，2 通过|
|`SqlServer_migration_and_cleanup_are_retry_safe`（136）|受管迁移后重复清理，第二次各计数为零|`PostgreSql_migration_and_cleanup_are_retry_safe`|space-jobs-generation-retention|p29-s01，1 通过|
|`SqlServer_tenant_lock_rejects_concurrent_cleanup`（179）|同租户事务锁竞争，第二个清理请求报忙|`PostgreSql_tenant_lock_rejects_concurrent_cleanup`|space-jobs-generation-retention|p29-s02，1 通过|

#### P30　SpaceAiAtomicApplySqlServerTests → SpaceAiAtomicApplyPostgreSqlTests

原文件 CP6.Space.IntegrationTests/SpaceAiAtomicApplySqlServerTests.cs。现用 CP6.Space.IntegrationTests/SpaceAiAtomicApplyPostgreSqlTests.cs。

|原方法及开工行|判据|现方法|登记筛选|本轮分组与结果|
|---|---|---|---|---|
|`Commit_without_write_authority_keeps_the_draft_and_job_unchanged`（22）|缺写入授权时草稿和作业不变|同名|独立精确筛选|p30-s01，1 通过|
|`Apply_is_idempotent_and_commits_one_atomic_revision`（57）|同键原子应用仅推进一次修订|同名|space-ai|p30-s01，1 通过|
|`Draft_change_marks_run_stale_without_apply_writes`（123）|草稿已变时原运行过期且不写入|同名|space-ai|p30-s01，1 通过|
|`Commit_fault_rolls_back_then_reuses_plan_on_retry`（163）|提交故障整笔回滚，重试沿用同一方案|同名|space-ai|p30-s01，1 通过|
|`Concurrent_same_key_creates_one_apply_job_and_replays`（216）|同键并发仅一份作业，重放命中|同名|space-ai|p30-s02，1 通过|
|`Queued_apply_cancels_idempotently_without_draft_writes`（278）|排队时幂等取消，不写草稿|同名|space-ai|p30-s02，1 通过|
|`Concurrent_cancel_same_key_replays_after_row_version_changes`（322）|行版本已变时并发取消仍按同键重放|同名|space-ai|p30-s02，1 通过|
|`Running_apply_acknowledges_cancel_at_worker_safe_point`（378）|运行中取消在安全点生效|同名|space-ai|p30-s02，1 通过|
|`Resource_failure_retries_same_apply_job_and_frozen_run`（419）|资源故障重试原作业和冻结运行|同名|space-ai|p30-s03，1 通过|
|`Failed_recovery_retires_current_run_before_replacement`（462）|恢复失败时先停止旧运行再替换|同名|space-ai|p30-s03，1 通过|
|`Reconcile_repairs_run_from_authoritative_committed_batch`（515）|依据已提交的权威批次修复未决状态|同名|space-ai|p30-s03，1 通过|
|`Stale_recovery_creates_new_run_and_obsoletes_old_proposals`（580）|过期恢复新建运行并使旧提议失效|同名|space-ai|p30-s03，1 通过|
|`Apply_materializes_hierarchy_rack_derivation_and_element`（623）|层级、货架派生和元素共同落库|同名|space-ai|p30-s04，1 通过|
|`Apply_updates_existing_baseline_and_reconciles_rack_derivation`（725）|更新既有基线并核对货架派生|同名|space-ai|p30-s04，1 通过|
|`External_principal_is_denied_before_generation_data_access`（951）|外部申请人在读取生成数据前被拒|同名|独立精确筛选|p30-p01，1 通过|

#### P30　SpaceAiAtomicApplySqlServerTests → SpaceAiAtomicApplyPostgreSqlTests

原文件 CP6.Space.IntegrationTests/SpaceAiCallerPendingPostgreSqlTests.cs。文件名不变。

|原方法及开工行|判据|现方法|登记筛选|本轮分组与结果|
|---|---|---|---|---|
|`PostgreSql_cancel_contention_preserves_pending_caller_changes_without_retry`（17）|真实 40001 传回调用方，待保存改动不丢且不擅自重试|同名|space-ai-caller-pg|p30-s04，1 通过|

#### P31　SpaceFileSafetySqlServerTests → SpaceFileSafetyPostgreSqlTests

原文件 CP6.Space.IntegrationTests/SpaceFileSafetySqlServerTests.cs。现用 CP6.Space.IntegrationTests/SpaceFileSafetyPostgreSqlTests.cs。

|原方法及开工行|判据|现方法|登记筛选|本轮分组与结果|
|---|---|---|---|---|
|`Clean_scan_commits_file_job_and_attempt_atomically`（19）|暂停租户先拒绝，恢复后文件、作业、尝试原子提交|同名|space-capacity-file|p31-s01，1 通过|
|`Scanner_outage_returns_file_to_quarantine_and_schedules_retry`（84）|过期租户先拒绝，扫描不可用则隔离并安排重试|同名|space-capacity-file|p31-s01，1 通过|
|`Ready_underlay_attachment_is_revisioned_and_idempotent`（135）|就绪底图附件有修订且重放幂等|同名|space-capacity-file|p31-s01，1 通过|
|`Underlay_calibration_is_audited_revisioned_and_idempotent`（307）|校准保留审计和修订，重放不重复|同名|space-capacity-file|p31-s01，1 通过|
|`Scan_and_retention_stores_do_not_cross_tenants`（513）|扫描和保留服务均不可跨租户|同名|space-capacity-file|p31-s02，1 通过|
|`Concurrent_source_reference_and_expiration_never_delete_a_referenced_file`（557）|引用与到期并发时不删除被引用文件|同名|space-capacity-file|p31-s02，1 通过|
|`Unused_source_is_logically_removed_idempotently_and_file_is_retained`（652）|无用来源幂等逻辑删除，文件仍保留|同名|space-capacity-file|p31-s02，1 通过|
|`Active_job_blocks_source_removal_but_terminal_job_is_retained_as_audit`（723）|活动作业阻断移除，终态作业保留审计|同名|space-capacity-file|p31-s02，1 通过|
|`Active_design_revision_blocks_source_removal`（815）|设计修订占用时拒绝移除|同名|space-capacity-file|p31-s03，1 通过|
|`Tombstone_survives_object_failure_and_can_be_completed_later`（879）|对象操作失败仍保留墓碑，可续办|同名|space-capacity-file|p31-s03，1 通过|

#### P32　SpaceVersionCloneSqlServerTests → SpaceVersionClonePostgreSqlTests

原文件 CP6.Space.IntegrationTests/SpaceVersionCloneRelationalEdgeTests.cs。文件名不变。

|原方法及开工行|判据|现方法|登记筛选|本轮分组与结果|
|---|---|---|---|---|
|`Native_last_table_failure_rolls_back_snapshot_and_scheduled_retry_succeeds`（21）|缺授权不写，末表 23514 后十二表全空，重试成功且临时映射清空|同名|space-clone|p32-s01，1 通过|
|`Concurrent_same_operation_returns_one_reservation_and_job`（151）|同操作并发仅产生一份预留和一份作业|同名|space-clone|p32-s01，1 通过|

#### P33　SpaceVersionCloneSqlServerTests → SpaceVersionClonePostgreSqlTests

原文件 CP6.Space.IntegrationTests/SpaceVersionCloneSqlServerTests.FloorRecoveryTests.cs。现用 CP6.Space.IntegrationTests/SpaceVersionClonePostgreSqlTests.FloorRecoveryTests.cs。

|原方法及开工行|判据|现方法|登记筛选|本轮分组与结果|
|---|---|---|---|---|
|`Design_v1_floor_waiter_recovers_native_conflict_as_revision_conflict`（16）|真实 40001 后异键返回版本冲突|同名|space-clone|p33-s01，1 通过|
|`Design_v1_floor_waiter_recovers_native_conflict_and_replays_same_key`（20）|真实 40001 后同键重放原楼层|同名|space-clone|p33-s01，1 通过|
|`Design_v1_floor_creation_preserves_unsaved_caller_changes`（99）|楼层创建保留调用方未保存改动|同名|space-clone|p33-s01，1 通过|
|`Design_v1_floor_creation_preserves_caller_owned_transaction`（118）|楼层创建不接管调用方事务，回退到原保存点后可继续写，另一连接看不到未提交行|同名|space-clone|p33-s01，1 通过|
|`Design_v1_floor_creation_unknown_failure_is_not_retried`（139）|未知故障原样抛出且仅尝试一次|同名|space-clone|p33-s02，1 通过|
|`Design_v1_floor_creation_recovery_honors_cancellation`（142）|取消后不继续重试，不留楼层或原键|同名|space-clone|p33-s02，1 通过|
|`Design_v1_floor_creation_recovery_is_bounded_and_rolls_back`（145）|40P01 达上限，三笔不同事务均回滚|同名|space-clone|p33-s02，1 通过|

#### P33　SpaceVersionCloneSqlServerTests → SpaceVersionClonePostgreSqlTests

原文件 CP6.Space.IntegrationTests/SpaceVersionCloneSqlServerTests.cs。现用 CP6.Space.IntegrationTests/SpaceVersionClonePostgreSqlTests.cs。

|原方法及开工行|判据|现方法|登记筛选|本轮分组与结果|
|---|---|---|---|---|
|`Warehouse_template_catalog_is_internal_scoped_and_preview_only`（23）|仓库模板目录仅内部可见，预览不写|同名|独立精确筛选|p33-p01，1 通过|
|`Draft_summary_reports_provenance_audit_times_and_open_blocking_count`（83）|草稿摘要保留来源、审计时间和未结阻断数|同名|space-clone|p33-s02，1 通过|
|`Queued_clone_cancellation_releases_the_reserved_draft`（169）|取消排队克隆释放草稿预留|同名|独立精确筛选|p33-p01，1 通过|
|`Published_snapshot_rows_are_immutable_in_the_context`（208）|已发布快照行不可改|同名|独立精确筛选|p33-p01，1 通过|
|`Migration_creates_clone_snapshot_tables_and_column`（243）|迁移生成快照表和指定列|同名|space-clone|p33-s03，1 通过|
|`Blank_mode_creates_an_idempotent_editable_draft_without_published_base`（322）|空白模式无发布基线，幂等创建可编辑草稿|同名|space-clone|p33-s03，1 通过|
|`System_template_mode_initializes_every_floor_and_persists_provenance`（376）|系统模板初始化全部楼层并保留来源|同名|space-clone|p33-s03，1 通过|
|`Tenant_template_mode_uses_only_the_current_tenant_template_scope`（469）|租户模板只使用当前租户范围|同名|space-clone|p33-s03，1 通过|
|`Design_v1_blank_create_supports_replay_and_rejects_a_base_version`（553）|空白创建支持重放且拒绝指定基线|同名|space-clone|p33-s04，1 通过|
|`Design_v1_floor_creation_is_explicit_idempotent_and_listed`（601）|显式创建楼层后可查询，同键幂等|同名|space-clone|p33-s04，1 通过|
|`Design_v1_floor_creation_fails_closed_on_stale_or_duplicate_input`（669）|过期或重复输入拒绝|同名|space-clone|p33-s04，1 通过|
|`Design_v1_floor_endpoints_reject_external_principals`（728）|外部主体不得操作楼层|同名|space-clone|p33-s04，1 通过|
|`Design_v1_concurrent_floor_initialization_allows_one_revision_winner`（788）|并发初始化仅一方推进修订|同名|space-clone|p33-s05，1 通过|
|`Empty_published_warehouse_clones_to_an_empty_draft`（875）|空仓发布版克隆为空草稿|同名|space-clone|p33-s05，1 通过|
|`Clone_remaps_row_ids_and_preserves_logical_identity`（910）|重映射物理行，保留逻辑标识|同名|space-clone|p33-s05，1 通过|
|`Duplicate_operation_returns_the_same_reservation_and_job`（1070）|重复操作沿用同一预留和作业|同名|space-clone|p33-s05，1 通过|
|`Planning_scenario_clones_pinned_history_without_taking_production_pointers`（1100）|规划场景固定历史版本，不抢生产指针|同名|space-clone|p33-s06，1 通过|

#### P34　SpaceCadMappingProfileSqlServerTests → SpaceCadMappingProfilePostgreSqlTests

原文件 CP6.Space.IntegrationTests/SpaceCadMappingProfileSqlServerTests.cs。现用 CP6.Space.IntegrationTests/SpaceCadMappingProfilePostgreSqlTests.cs。

|原方法及开工行|判据|现方法|登记筛选|本轮分组与结果|
|---|---|---|---|---|
|`Sql_migration_persists_rowversion_versions_and_tenant_scope`（18）|映射版本和行版本持久化，按租户隔离，提交后断开连接，用原号原文重放唯一结果|同名|space-mapping|p34-s01，1 通过|
|`Concurrent_same_key_create_returns_one_profile_and_replay`（78）|并发同键只建一个映射，另一个重放|同名|space-mapping|p34-s01，1 通过|

#### P34　SpaceCadParseSqlServerTests → SpaceCadParsePostgreSqlTests

原文件 CP6.Space.IntegrationTests/SpaceCadParseSqlServerTests.cs。现用 CP6.Space.IntegrationTests/SpaceCadParsePostgreSqlTests.cs。

|原方法及开工行|判据|现方法|登记筛选|本轮分组与结果|
|---|---|---|---|---|
|`Sql_start_cancel_and_retry_preserve_one_idempotent_lineage`（21）|启动、取消和重试保持同一幂等链|同名|space-cad-assets-collaboration|p34-s01，1 通过|

#### P35　SpaceCadProviderSqlServerTests → SpaceCadProviderPostgreSqlTests

原文件 CP6.Space.IntegrationTests/SpaceCadProviderSqlServerTests.RecoveryTests.cs。现用 CP6.Space.IntegrationTests/SpaceCadProviderPostgreSqlTests.RecoveryTests.cs。

|原方法及开工行|判据|现方法|登记筛选|本轮分组与结果|
|---|---|---|---|---|
|`Replace_waiter_recovers_native_serialization_conflict`（17）|真实序列化冲突后异键报版本冲突|同名|space-cad-assets-collaboration|p35-s01，1 通过|
|`Replace_waiter_replays_same_key_after_native_serialization_conflict`（21）|真实序列化冲突后同键重放|同名|space-cad-assets-collaboration|p35-s01，1 通过|
|`Replace_serialization_failure_retries_the_whole_transaction`（90）|受控 40001 从新事务重做全部保存|同名|space-cad-assets-collaboration|p35-s01，1 通过|
|`Replace_deadlock_retries_the_whole_transaction`（94）|受控 40P01 从新事务重做全部保存|同名|space-cad-assets-collaboration|p35-s01，1 通过|
|`Replace_unknown_unique_constraint_is_not_retried`（98）|无关唯一约束原样抛出，不重试|同名|space-cad-assets-collaboration|p35-s02，1 通过|
|`Replace_recovery_is_bounded_and_rolls_back`（102）|末次保存受控 40P01，重试有界且历史回滚|同名|space-cad-assets-collaboration|p35-s02，1 通过|
|`Replace_recovery_honors_cancellation`（106）|取消后停止保存并回滚|同名|space-cad-assets-collaboration|p35-s02，1 通过|
|`Replace_preserves_caller_pending_changes`（161）|保留调用方待保存改动|同名|space-cad-assets-collaboration|p35-s02，1 通过|
|`Replace_preserves_caller_transaction`（185）|保留调用方显式事务|同名|space-cad-assets-collaboration|p35-s03，1 通过|
|`Replace_preserves_caller_ambient_transaction`（207）|保留调用方环境事务|同名|space-cad-assets-collaboration|p35-s03，1 通过|

#### P35　SpaceCadProviderSqlServerTests → SpaceCadProviderPostgreSqlTests

原文件 CP6.Space.IntegrationTests/SpaceCadProviderSqlServerTests.cs。现用 CP6.Space.IntegrationTests/SpaceCadProviderPostgreSqlTests.cs。

|原方法及开工行|判据|现方法|登记筛选|本轮分组与结果|
|---|---|---|---|---|
|`Concurrent_replace_preserves_one_current_revision_and_immutable_evidence`（23）|并发替换仅一份当前修订，证据不可改|同名|space-cad-assets-collaboration|p35-s03，1 通过|
|`Legacy_certification_without_qualification_is_fail_closed`（124）|旧认证缺资格时拒绝|同名|space-cad-assets-collaboration|p35-s03，1 通过|
|`Legacy_certification_without_provider_version_is_fail_closed`（192）|旧认证缺提供者版本时拒绝|同名|space-cad-assets-collaboration|p35-s04，1 通过|

### 第二段 编辑、设计、验证、Excel 和生成

#### P36　SpaceEditLeaseSqlServerTests → SpaceEditLeasePostgreSqlTests

原文件 CP6.Space.IntegrationTests/SpaceEditLeaseSqlServerTests.cs。现用 CP6.Space.IntegrationTests/SpaceEditLeasePostgreSqlTests.cs。

|原方法及开工行|判据|现方法|登记筛选|本轮分组与结果|
|---|---|---|---|---|
|`Lifecycle_uses_database_time_and_fences_browser_sessions`（15）|租约按数据库时钟并绑定浏览器会话|同名|space-design-publish|p36-s01，1 通过|
|`Concurrent_acquire_preserves_one_floor_slot`（108）|并发取得同楼层租约仅留一槽|同名|space-design-publish|p36-s01，1 通过|
|`Expired_lease_can_be_reacquired_using_database_time`（169）|数据库时间已到期可重新领取|同名|space-design-publish|p36-s01，1 通过|
|`Renew_and_takeover_compete_without_deadlock_or_duplicate_slot`（231）|续租与接管竞争，无死锁或重复槽位|同名|space-design-publish|p36-s01，1 通过|
|`Sql_takeover_audit_is_immutable_for_async_update_and_delete`（331）|接管审计不可异步修改或删除|同名|space-design-publish|p36-s02，1 通过|

#### P37　SpaceDesignSceneSqlServerTests → SpaceDesignScenePostgreSqlTests

原文件 CP6.Space.IntegrationTests/SpaceDesignSceneSqlServerTests.cs。现用 CP6.Space.IntegrationTests/SpaceDesignScenePostgreSqlTests.cs。

|原方法及开工行|判据|现方法|登记筛选|本轮分组与结果|
|---|---|---|---|---|
|`Published_viewer_scene_uses_only_current_published_pointer`（22）|查看场景只读当前发布指针|同名|space-design-publish|p37-s01，1 通过|
|`Scene_uses_revision_authority_without_runtime_overlay`（79）|场景采用修订权威，不叠加运行态|同名|space-design-publish|p37-s01，1 通过|
|`Element_commands_update_delete_replay_and_audit_atomically`（408）|元素更新、删除、重放与审计原子完成|同名|space-design-publish|p37-s01，1 通过|
|`Element_group_merge_and_saved_compensation_are_atomic`（689）|元素组合并和已保存补偿原子完成|同名|space-design-publish|p37-s01，1 通过|
|`Element_group_split_compensation_and_redo_keep_new_identities_atomic`（879）|元素组拆分、补偿、重做保持新标识|同名|space-design-publish|p37-s02，1 通过|
|`Element_polygon_redraw_and_saved_compensation_keep_identity_atomic`（1149）|多边形重绘和补偿保持标识|同名|space-design-publish|p37-s02，1 通过|
|`Create_element_accepts_null_content_hash_and_stale_fence_is_zero_write`（1340）|允许空内容摘要，过期版本零写入|同名|space-design-publish|p37-s02，1 通过|
|`Manual_correction_lock_persists_and_fences_CAD_changesets`（1491）|人工纠正锁持久化并拦截 CAD 变更|同名|space-design-publish|p37-s02，1 通过|
|`Mixed_editor_batches_array_and_saved_compensation_are_atomic`（1699）|混合编辑、阵列和已保存补偿原子完成|同名|space-design-publish|p37-s03，1 通过|
|`Tenant_warehouse_template_is_idempotent_isolated_and_applyable`（2177）|租户仓库模板幂等、隔离且可应用|同名|space-design-publish|p37-s03，1 通过|
|`Warehouse_template_floor_apply_is_leased_atomic_and_replayable`（2332）|模板楼层应用有租约，原子且可重放|同名|space-design-publish|p37-s03，1 通过|
|`Layout_commands_create_coded_warehouse_atomically`（2464）|布局命令原子创建已编码仓库|同名|space-design-publish|p37-s03，1 通过|
|`Location_coding_previews_without_writes_and_applies_with_fences`（2939）|编码预览零写，应用时复核版本条件|同名|space-design-publish|p37-s04，1 通过|

#### P38　SpaceDesignV1SqlServerTests → SpaceDesignV1PostgreSqlTests

原文件 CP6.Space.IntegrationTests/SpaceDesignV1SqlServerTests.cs。现用 CP6.Space.IntegrationTests/SpaceDesignV1PostgreSqlTests.cs。

|原方法及开工行|判据|现方法|登记筛选|本轮分组与结果|
|---|---|---|---|---|
|`Migration_creates_the_idempotency_table_and_indexes`（20）|独立空库迁移创建幂等表、两个索引和 PostgreSQL 基线|同名|独立精确筛选|p38-m01，1 通过|
|`Idempotency_key_is_unique_per_tenant_principal_and_operation`（53）|幂等键按租户、主体与操作唯一|同名|space-design-publish|p38-s01，1 通过|

#### P38　SpaceValidationSqlServerTests → SpaceValidationPostgreSqlTests

原文件 CP6.Space.IntegrationTests/SpaceValidationSqlServerTests.cs。现用 CP6.Space.IntegrationTests/SpaceValidationPostgreSqlTests.cs。

|原方法及开工行|判据|现方法|登记筛选|本轮分组与结果|
|---|---|---|---|---|
|`Validation_job_passes_reuses_and_preserves_ai_category`（19）|校验通过后可复用，保留 AI 分类，缺授权先拒且不改运行和作业|同名|space-design-publish|p38-s01，1 通过|
|`Concurrent_same_input_reuses_one_run_and_one_job`（159）|并发相同输入只创建一个运行和作业|同名|space-design-publish|p38-s01，1 通过|
|`Incomplete_rack_blocks_version_and_emits_unified_issue`（230）|不完整货架阻断版本并生成统一问题，缺授权先拒且不改运行和作业|同名|space-design-publish|p38-s01，1 通过|
|`Concurrent_waiter_recovers_native_conflict_and_reuses_validation`（293）|真实 40001 后复用既有校验|同名|space-design-publish|p38-race，1 通过|
|`Validation_request_preserves_unsaved_caller_changes`（347）|校验请求保留未保存改动|同名|space-design-publish|p38-s02，1 通过|
|`Validation_request_preserves_caller_owned_transaction`（369）|校验请求保留调用方事务|同名|space-design-publish|p38-s02，1 通过|
|`Validation_unknown_failure_is_not_retried`（392）|未知故障不重试|同名|space-design-publish|p38-s02，1 通过|
|`Validation_recovery_honors_cancellation`（395）|取消时停止校验重试|同名|space-design-publish|p38-s03，1 通过|
|`Validation_recovery_is_bounded_and_rolls_back`（398）|受控 40P01 有界重试，不留运行、作业和版本改动|同名|space-design-publish|p38-s03，1 通过|

#### P39　SpaceExcelCadCompensationSqlServerTests → SpaceExcelCadCompensationPostgreSqlTests

原文件 CP6.Space.IntegrationTests/SpaceExcelCadCompensationSqlServerTests.cs。现用 CP6.Space.IntegrationTests/SpaceExcelCadCompensationPostgreSqlTests.cs。

|原方法及开工行|判据|现方法|登记筛选|本轮分组与结果|
|---|---|---|---|---|
|`Sealed_apply_history_undoes_and_redoes_atomically_in_sql_server`（23）|已封存应用历史原子撤销和重做|`Sealed_apply_history_undoes_and_redoes_atomically_in_postgresql`|space-cad-assets-collaboration|p39-s01，1 通过|

#### P40　SpaceExcelMappingSqlServerTests → SpaceExcelMappingPostgreSqlTests

原文件 CP6.Space.IntegrationTests/SpaceExcelMappingSqlServerTests.cs。现用 CP6.Space.IntegrationTests/SpaceExcelMappingPostgreSqlTests.cs。

|原方法及开工行|判据|现方法|登记筛选|本轮分组与结果|
|---|---|---|---|---|
|`Sql_migration_persists_rowversion_append_only_versions_and_tenant_scope`（21）|行版本、只追加的映射历史及租户隔离|同名|space-mapping|p40-s01，1 通过|
|`Concurrent_same_key_create_returns_one_profile_and_replay`（85）|同键并发只建一个映射，另一个重放|同名|space-mapping|p40-s01，1 通过|

#### P40　SpaceExcelPreflightSqlServerTests → SpaceExcelPreflightPostgreSqlTests

原文件 CP6.Space.IntegrationTests/SpaceExcelPreflightSqlServerTests.cs。现用 CP6.Space.IntegrationTests/SpaceExcelPreflightPostgreSqlTests.cs。

|原方法及开工行|判据|现方法|登记筛选|本轮分组与结果|
|---|---|---|---|---|
|`Sql_start_atomically_pins_source_job_and_idempotency`（20）|启动时原子固定来源、作业和原键|同名|space-cad-assets-collaboration|p40-s01，1 通过|

#### P41　SpaceGenerationPersistenceTests（类名不变）

原文件 CP6.Space.IntegrationTests/SpaceGenerationPersistenceTests.cs。文件名不变。

|原方法及开工行|判据|现方法|登记筛选|本轮分组与结果|
|---|---|---|---|---|
|`Generation_records_are_hidden_from_other_tenants`（27）|其他租户不可见生成记录|同名|独立精确筛选|p41-p01，1 通过|
|`Proposal_decisions_are_append_only`（71）|提议决定只能追加|同名|独立精确筛选|p41-p01，1 通过|
|`Ef_model_freezes_generation_tables_keys_and_guards`（115）|模型表、键和保护条件一致|同名|独立精确筛选|p41-p01，1 通过|
|`Decision_service_accepts_once_completes_review_and_replays`（229）|决定只接受一次，完成审核并支持重放|同名|space-jobs-generation-retention|p41-s01，1 通过|
|`Modified_values_materialize_once_for_a_same_source_rerun`（294）|同来源重跑只落一次修改值|同名|space-jobs-generation-retention|p41-s01，1 通过|
|`Migration_creates_tables_and_enforces_charge_and_run_deduplication`（397）|迁移建表后费用及运行均去重|同名|space-jobs-generation-retention|p41-s01，1 通过|

#### P41　SpaceRackGenerationProfileSqlServerTests → SpaceRackGenerationProfilePostgreSqlTests

原文件 CP6.Space.IntegrationTests/SpaceRackGenerationProfileSqlServerTests.cs。现用 CP6.Space.IntegrationTests/SpaceRackGenerationProfilePostgreSqlTests.cs。

|原方法及开工行|判据|现方法|登记筛选|本轮分组与结果|
|---|---|---|---|---|
|`Store_is_migrated_idempotent_immutable_and_tenant_scoped`（19）|货架生成配置幂等、不可改、隔离，错误归属命中指定 23514|同名|space-cad-assets-collaboration|p41-s01，1 通过|

### 第三段 授权、作业、发布、WMS 与资产库

#### P42　SpaceExternalGrantSqlServerTests → SpaceExternalGrantPostgreSqlTests

原文件 CP6.Space.IntegrationTests/SpaceExternalGrantSqlServerTests.cs。现用 CP6.Space.IntegrationTests/SpaceExternalGrantPostgreSqlTests.cs。

|原方法及开工行|判据|现方法|登记筛选|本轮分组与结果|
|---|---|---|---|---|
|`Sql_constraints_enforce_grant_scope_uniqueness_validity_and_tenant_fk`（20）|授权范围唯一、有效期和租户外键生效|同名|space-cad-assets-collaboration|p42-s01，1 通过|
|`Grant_update_can_replace_the_same_scopes_atomically`（126）|更新授权原子替换相同范围|同名|space-cad-assets-collaboration|p42-s01，1 通过|
|`Sql_access_scope_revalidates_expiry_and_policy_on_every_request`（208）|每次请求重核过期和政策|同名|space-cad-assets-collaboration|p42-s01，1 通过|

#### P42　SpaceExternalOrganizationSqlServerTests → SpaceExternalOrganizationPostgreSqlTests

原文件 CP6.Space.IntegrationTests/SpaceExternalOrganizationSqlServerTests.cs。现用 CP6.Space.IntegrationTests/SpaceExternalOrganizationPostgreSqlTests.cs。

|原方法及开工行|判据|现方法|登记筛选|本轮分组与结果|
|---|---|---|---|---|
|`Sql_constraints_enforce_type_scoped_code_current_member_and_tenant_fk`（18）|组织码按类型唯一，当前成员和租户外键受限|同名|space-cad-assets-collaboration|p42-s01，1 通过|

#### P42　SpaceExternalTenantIsolationTests（类名不变）

原文件 CP6.Space.IntegrationTests/SpaceExternalTenantIsolationTests.cs。文件名不变。

|原方法及开工行|判据|现方法|登记筛选|本轮分组与结果|
|---|---|---|---|---|
|`Collaboration_graph_filters_same_business_ids_in_memory`（18）|内存协作图按租户隔离相同业务键|同名|独立精确筛选|p42-p01，1 通过|
|`Collaboration_graph_filters_same_business_ids_in_sql_server`（32）|PostgreSQL 协作图按租户隔离相同业务键|`Collaboration_graph_filters_same_business_ids_in_postgresql`|space-cad-assets-collaboration|p42-s02，1 通过|

#### P42　SpaceFieldPolicySqlServerTests → SpaceFieldPolicyPostgreSqlTests

原文件 CP6.Space.IntegrationTests/SpaceFieldPolicySqlServerTests.cs。现用 CP6.Space.IntegrationTests/SpaceFieldPolicyPostgreSqlTests.cs。

|原方法及开工行|判据|现方法|登记筛选|本轮分组与结果|
|---|---|---|---|---|
|`Policy_update_can_replace_the_same_field_under_filtered_index`（19）|部分索引下可替换同一字段|同名|space-cad-assets-collaboration|p42-s02，1 通过|
|`Policy_constraints_enforce_current_uniqueness_and_tenant_fk`（54）|当前政策唯一及租户外键生效|同名|space-cad-assets-collaboration|p42-s02，1 通过|

#### P43　SpaceJobProcessorPersistenceTests（类名不变）

原文件 CP6.Space.IntegrationTests/SpaceJobProcessorPersistenceTests.cs。文件名不变。

|原方法及开工行|判据|现方法|登记筛选|本轮分组与结果|
|---|---|---|---|---|
|`Default_registration_exposes_twelve_explicit_processors`（22）|默认注册仅含十二个显式处理器|同名|独立精确筛选|p43-p01，1 通过|
|`Filtered_runner_persists_only_import_and_build_scene_steps`（105）|按过滤条件仅持久化导入和场景步骤，版本门恰好绑定导入和场景两条作业|同名|space-jobs-generation-retention|p43-gate，1 通过|
|`Retry_reuses_only_matching_successful_checkpoints`（203）|重试只复用匹配的成功检查点|同名|space-jobs-generation-retention|p43-s01，1 通过|
|`Explicit_retry_reuses_matching_checkpoints_from_retry_lineage`（311）|显式重试只沿重试链复用匹配检查点|同名|space-jobs-generation-retention|p43-s01，1 通过|

#### P43　SpaceJobSqlServerTests → SpaceJobPostgreSqlTests

原文件 CP6.Space.IntegrationTests/SpaceJobSqlServerTests.ClaimRecoveryTests.cs。现用 CP6.Space.IntegrationTests/SpaceJobPostgreSqlTests.ClaimRecoveryTests.cs。

|原方法及开工行|判据|现方法|登记筛选|本轮分组与结果|
|---|---|---|---|---|
|`Claim_waiter_recovers_native_attempt_number_conflict`（16）|真实 23505 后仅一个领取尝试|同名|space-jobs-generation-retention|p43-s01，1 通过|
|`Claim_unknown_unique_constraint_is_not_retried`（73）|未知唯一冲突不重试|同名|space-jobs-generation-retention|p43-s02，1 通过|
|`Claim_attempt_number_recovery_is_bounded_and_rolls_back`（76）|尝试号冲突有界重试且回滚|同名|space-jobs-generation-retention|p43-s02，1 通过|
|`Claim_attempt_number_recovery_honors_cancellation`（79）|尝试号冲突遵守取消|同名|space-jobs-generation-retention|p43-s02，1 通过|
|`Claim_serialization_failure_retries_the_whole_transaction`（82）|40001 后新事务整笔重试|同名|space-jobs-generation-retention|p43-s02，1 通过|
|`Claim_deadlock_retries_the_whole_transaction`（85）|40P01 后新事务整笔重试|同名|space-jobs-generation-retention|p43-s03，1 通过|

#### P43　SpaceJobSqlServerTests → SpaceJobPostgreSqlTests

原文件 CP6.Space.IntegrationTests/SpaceJobSqlServerTests.cs。现用 CP6.Space.IntegrationTests/SpaceJobPostgreSqlTests.cs。

|原方法及开工行|判据|现方法|登记筛选|本轮分组与结果|
|---|---|---|---|---|
|`Two_workers_competing_for_one_job_create_one_attempt`（22）|两工人竞争只创建一次尝试|同名|space-jobs-generation-retention|p43-s03，1 通过|
|`Expired_lease_takeover_abandons_old_attempt_and_fences_old_worker`（70）|过期接管废弃旧尝试，旧工人不得继续|同名|space-jobs-generation-retention|p43-s03，1 通过|
|`Successful_checkpoint_is_reused_only_for_matching_input_and_processor`（133）|成功检查点需输入和处理器匹配|同名|space-jobs-generation-retention|p43-s03，1 通过|
|`Cancellation_is_observed_at_safe_checkpoint_without_losing_lease`（184）|在安全点感知取消且不丢租约|同名|space-jobs-generation-retention|p43-s04，1 通过|
|`Final_expired_attempt_is_deadlettered_instead_of_claimed_again`（233）|最后一次过期转死信，不再领取|同名|space-jobs-generation-retention|p43-s04，1 通过|
|`Active_business_key_is_unique_and_tenant_scoped`（272）|活跃业务键在租户内唯一|同名|space-jobs-generation-retention|p43-s04，1 通过|
|`Concurrent_duplicate_delivery_returns_one_active_job`（308）|重复并发投递只生成一个活动作业|同名|space-jobs-generation-retention|p43-s04，1 通过|
|`Attempt_foreign_key_and_query_filter_reject_cross_tenant_job_access`（355）|跨租户查询不可见，外键报 23503|同名|space-jobs-generation-retention|p43-s05，1 通过|
|`Progress_query_returns_attempts_and_open_issue_counts`（404）|进度含尝试和未结问题数|同名|space-jobs-generation-retention|p43-s05，1 通过|

#### P44　SpacePublishOrchestratorSqlServerTests → SpacePublishOrchestratorPostgreSqlTests

原文件 CP6.Space.IntegrationTests/SpacePublishOrchestratorSqlServerTests.cs。现用 CP6.Space.IntegrationTests/SpacePublishOrchestratorPostgreSqlTests.cs。

|原方法及开工行|判据|现方法|登记筛选|本轮分组与结果|
|---|---|---|---|---|
|`Wms_timeout_keeps_production_and_automatic_retry_completes`（24）|WMS 超时保留生产版本，自动重试可完成|同名|space-design-publish|p44-lease，1 通过|
|`Wms_retry_rejects_tampered_persisted_mutation_before_applying`（28）|重试在应用前拒绝已篡改的持久化变更|同名|space-design-publish|p44-lease，1 通过|
|`Success_activates_runtime_and_partial_requires_reconciliation`（215）|成功激活运行态，部分成功须对账|同名|space-design-publish|p44-s01，1 通过|
|`Historical_version_is_republished_as_new_attempt_without_rewriting_history`（443）|重发历史版本创建新尝试，不重写原历史|同名|space-design-publish|p44-s01，1 通过|

#### P44　SpacePublishPreviewSqlServerTests → SpacePublishPreviewPostgreSqlTests

原文件 CP6.Space.IntegrationTests/SpacePublishPreviewSqlServerTests.cs。现用 CP6.Space.IntegrationTests/SpacePublishPreviewPostgreSqlTests.cs。

|原方法及开工行|判据|现方法|登记筛选|本轮分组与结果|
|---|---|---|---|---|
|`Preview_is_deterministic_filterable_and_tenant_scoped`（17）|预览稳定，可过滤且租户隔离|同名|space-design-publish|p44-s02，1 通过|
|`Adopted_location_create_is_wms_noop_in_publish_preview`（213）|已采纳库位的创建对 WMS 无副作用|同名|space-design-publish|p44-s02，1 通过|
|`Blocked_rename_preview_exposes_wms_impact`（287）|改名受阻时预览包含 WMS 影响|同名|space-design-publish|p44-s02，1 通过|

#### P45　Cp6SpaceWmsAdapterSqlServerTests → Cp6SpaceWmsAdapterPostgreSqlTests

原文件 CP6.Space.IntegrationTests/Cp6SpaceWmsAdapterSqlServerTests.cs。现用 CP6.Space.IntegrationTests/Cp6SpaceWmsAdapterPostgreSqlTests.cs。

|原方法及开工行|判据|现方法|登记筛选|本轮分组与结果|
|---|---|---|---|---|
|`Migration_adapter_and_transaction_contracts_close`（23）|迁移、适配与事务合同一致，无租约、错对象和错领取代次均拒绝且零写入|同名|space-design-publish|p45-lease，1 通过|
|`Inventory_spatial_filter_joins_container_to_its_unique_stock_owner`（138）|库存空间筛选只关联唯一货主|同名|space-design-publish|p45-lease，1 通过|
|`Abc_query_translates_and_enforces_warehouse_and_half_open_window`（201）|ABC 查询限定仓库和半开时间窗|同名|space-design-publish|p45-s01，1 通过|

#### P45　SpaceWmsAdoptionServiceTests（类名不变）

原文件 CP6.Space.IntegrationTests/SpaceWmsAdoptionServiceTests.cs。文件名不变。

|原方法及开工行|判据|现方法|登记筛选|本轮分组与结果|
|---|---|---|---|---|
|`Refresh_and_bind_preserve_wms_identity_and_code`（26）|刷新绑定保留 WMS 标识及编码|同名|独立精确筛选|p45-p01，1 通过|
|`Place_uses_wms_identity_and_rack_level_dimensions`（87）|放置使用 WMS 标识和层尺寸|同名|独立精确筛选|p45-p01，1 通过|
|`Batch_binding_conflict_has_no_side_effect`（127）|批量绑定冲突无副作用|同名|独立精确筛选|p45-p01，1 通过|
|`Refresh_tracks_code_drift_then_missing_as_blocking_issues`（175）|刷新区分编码漂移与缺失|同名|独立精确筛选|p45-p01，1 通过|
|`Ready_version_rejects_binding_without_side_effect`（239）|就绪版本拒绝绑定且无副作用|同名|独立精确筛选|p45-p02，1 通过|
|`Inactive_wms_location_is_blocking_and_cannot_be_bound`（276）|无效库位阻断且不可绑定|同名|独立精确筛选|p45-p02，1 通过|
|`Retired_geometry_cannot_be_adopted`（309）|已退役几何不可采纳|同名|独立精确筛选|p45-p02，1 通过|
|`Unavailable_wms_fails_closed_without_catalog_writes`（344）|WMS 不可用时不改目录|同名|独立精确筛选|p45-p02，1 通过|
|`SqlServer_refresh_and_bind_persist_rowversion_and_identity`（359）|刷新和绑定持久化行版本及标识|`PostgreSql_refresh_and_bind_persist_rowversion_and_identity`|space-design-publish|p45-s01，1 通过|
|`SqlServer_place_uses_wms_identity_and_level_dimensions`（392）|真实库放置使用 WMS 标识及层尺寸|`PostgreSql_place_uses_wms_identity_and_level_dimensions`|space-design-publish|p45-s02，1 通过|
|`SqlServer_batch_conflict_is_atomic`（429）|真实库批量冲突整笔回滚|`PostgreSql_batch_conflict_is_atomic`|space-design-publish|p45-s02，1 通过|

#### P45　SpaceSqlIntegrationTests（类名不变）

原文件 CP6.Tests/SpaceSqlIntegrationTests.cs。文件名不变。

|原方法及开工行|判据|现方法|登记筛选|本轮分组与结果|
|---|---|---|---|---|
|`AnalyticsControlTower_TranslatesNullableFloorFilter_OnSqlServer`（70）|可空楼层筛选可翻译并只返回目标楼层|`AnalyticsControlTower_TranslatesNullableFloorFilter_OnPostgreSql`|reports-core-space|p45-c01，1 通过|
|`UniqueIndex_SameNonNullCode_SecondInsertThrows`（139）|相同非空码第二次写入触发 23505|同名|reports-core-space|p45-c01，1 通过|
|`UniqueIndex_TwoNullCodes_BothCoexist`（161）|两个空码允许共存|同名|reports-core-space|p45-c01，1 通过|
|`TwoPhaseReorder_SwapCodes_NullIntermediate_Succeeds`（178）|经空码中转交换两行编码|同名|reports-core-space|p45-c01，1 通过|
|`RowVersion_ConcurrentUpdate_SecondThrows`（215）|行版本变更后陈旧写抛并发异常|同名|reports-core-space|p45-c02，1 通过|

#### P46　SpaceAssetLibrarySqlServerTests → SpaceAssetLibraryPostgreSqlTests

原文件 CP6.Space.IntegrationTests/SpaceAssetLibrarySqlServerTests.cs。现用 CP6.Space.IntegrationTests/SpaceAssetLibraryPostgreSqlTests.cs。

|原方法及开工行|判据|现方法|登记筛选|本轮分组与结果|
|---|---|---|---|---|
|`Library_is_scope_aware_idempotent_and_cross_tenant_safe`（25）|资产库按范围隔离、幂等，跨租户归属命中指定 23514|同名|space-cad-assets-collaboration|p46-s01，1 通过|

### 保留项、复用与剩余出口

以下行号为本轮未改动文件的开工行。所有空间集成测试文件均相对 CP6.Space.IntegrationTests。专用恢复与共享夹具未纳入本批结构检查，旧门仍有 14 个标注，分别是专用恢复 1 个和 SpaceSqlServerTests 的 13 个。已迁出的 34 件均未保留旧库实现。

|归属与文件|已核情况及剩余动作|本轮未跑行数|
|---|---|---:|
|P43 SpaceLegacyRecoverySelectionTests.cs 第 14–60 行|原类及方法 Selected_Space_provider_does_not_enable_legacy_backup_restore 保留。p43-selection 精确筛选两行 SqlServer、PostgreSql，仅反射核原 Fact 在选业务或历史库时不触发专用恢复。不构造恢复类，不连接旧库。|0|
|P46 SpaceReleaseRehearsalRecoverySqlServerTests.cs 第 14–64、121–154 行|原 Checksum_backup_restore_preserves_published_and_wms_state 与原件保留。等待 03A 等价隔离演练、校验和、恢复后发布指针与 WMS 状态对照。不可按选择测试报演练通过。|1|
|P47 Bug150RelationalFixture.cs 第 7、49、120、149–164 行，SpaceRelationalFixture.cs 第 11、40、127、156–174、217 行，OwnedFixtureSelectionTests.cs 第 18–69 行|按裁定只增受管 PostgreSQL 选择。旧公共分支、Bug150 独立归属及旧 Fact 矩阵留末批。新入口反例另见上文。|4|
|P48 SpaceMigrationSqlGenerationTests.cs 第 28–29 行及 SpaceMigrationTestDatabase.cs 第 49、117–129 行|旧枚举拒绝及历史停用提示保留，交 02E 同窗。8 条生成器用例有 02C sqlgen 通过原件，本轮不重复。|8|
|P48 SpaceSqlServerTests.cs 第 6、466、520、907、993–1059 行|保留主类、13 条业务与 1 条独立迁移。普通筛选 space-base、旧链负控和历史专测交末批。|14|
|P49 SpaceSqlServerCollection.cs 第 3–6 行和 SqlServerFactAttribute.cs 第 3–24 行|集合名、DisableParallelization、夹具生命周期和旧 Fact 均保留。最后消费者及演练退出后才可收口。|0|

- 03A 需接手 tools/Invoke-SpaceGaReleaseRehearsal.ps1 第 205–210、250–253 行和 tools/Test-SpaceGaManualModelingEvidence.ps1 第 173–175、245–246 行等旧类名、文件名及配套证据测试。它们在迁名前即与历史发布合同关联，本轮未获授权改发布脚本。现用筛选从 checks3.json 按类及方法交接，不把旧脚本直接视作可用。清单原有已失效的历史专项如旧设计幂等、资产和保留脚本未重指到普通业务用例。历史档案和发布合同未改。
- 直接服务回归复用 02C 及其 R1 的原件。对比 R1 开工头 9befa0f44 至本轮开工头，空间 Application、Domain、Infrastructure 无代码差异。本轮也未改产品。reuse.json 摘取 `D:/CP6-test-artifacts/PG-ONLY-02/c-20261231T044604Z/reuse-c.json` 中 backfill、gen、principal、parse、prepare、lease、match、sqlgen、wiring、erp-root、erp-confirm、erp-compensate、erp-underlay、erp-lease、erp-takeover、erp-design、erp-clone、erp-worker-host 共 18 组 93 行，原执行见同级 c-20261231T014424Z。仅复用原验证范围，不与本轮去重结果相加。SpaceFrozenWriteGateAiPostgreSqlTests 按主控指定沿用已补跑结果。未运行全仓、其他席位、Actions、真实环境或发布流程。
- 本机 PostgreSQL 18 回环端口 55471。pg-stop 返回 0，确认实例标记消失后只回收本轮 pgdata，357673555 字节。closed.txt 记录完整路径和回收时间。日志、TRX、摘要和开工对照保留。共 98 次逐步取锁，以 lock-waits.json 统计工具报告的等待 5835 秒，最长一次 401 秒。最长构建约 201 秒，最长测试约 95 秒，均在限制内。编译修正一次、测试夹具修正两次，未增加返工轮次。
- 已验部分约 0.75 有效小时，精确工时和最终提交见本轮派工目录 RECEIPT.md。余下公共夹具、旧门和 27 行重新验收预计 1–2 有效小时，03A 专用恢复及配套脚本另估 2–4 小时，需按届时合同、02E 协同和排锁实测重估。均留在原专项预算中，不在此登记工时或批准扩时。独立复核、远端采用、席位与分支处置交本机主总控。

### 末批逐项清单

以上 27 行本轮均未执行，原类和原方法不变。P46 等 03A 的替代方案，P47、P48 等末批。表中独立项均可按空间集成项目的原类及方法全名定位。这里只列发现和判据，不据此宣称演练成功。

|原类|原方法与行号|判据|原筛选|
|---|---|---|---|
|SpaceReleaseRehearsalRecoverySqlServerTests|`Checksum_backup_restore_preserves_published_and_wms_state`（15）|旧备份校验与恢复后发布、WMS 状态一致|独立定位|
|OwnedFixtureSelectionTests|`Space_role_without_business_aliases_rejects_before_connection_and_does_not_select_history`（13）|业务用途缺输入时连接前拒绝，不激活历史|独立定位|
|OwnedFixtureSelectionTests|`History_role_without_history_aliases_rejects_before_connection_and_does_not_select_business`（25）|历史用途缺输入时拒绝，不激活业务|独立定位|
|OwnedFixtureSelectionTests|`Other_valid_role_does_not_activate_space_discovery_or_migration_validation`（40）|其他合法用途不激活任一空间入口|独立定位|
|OwnedFixtureSelectionTests|`No_wp6_scope_preserves_unselected_legacy_behavior`（50）|未选 WP6 时维持旧门行为|独立定位|
|SpaceMigrationSqlGenerationTests|`All_PostgreSql_profiles_register_the_common_migration_generator`（18）|Core、Space、IdentityPriority、ErpIntegration 四种生成器配置|独立定位|
|SpaceMigrationSqlGenerationTests|`Retired_provider_cannot_select_a_migration_generator`（25）|停用提供程序不得选迁移生成器|独立定位|
|SpaceMigrationSqlGenerationTests|`Unrelated_operations_keep_the_original_PostgreSql_SQL`（33）|无关操作保持原 PostgreSQL SQL|独立定位|
|SpaceMigrationSqlGenerationTests|`Exact_Core_creates_become_one_guarded_install_without_mutating_source_operations`（48）|Core 前置操作归并，输入不变|独立定位|
|SpaceMigrationSqlGenerationTests|`Space_table_prerequisites_precede_the_first_dependent_column`（74）|表前置条件早于首个依赖列|独立定位|
|SpaceSqlServerTests|`Migration_creates_only_design_tables_and_separate_history`（22）|仅设计表和独立迁移历史|space-history-migration-creates-only-design-tables-and-separate-history|
|SpaceSqlServerTests|`Personnel_source_event_identity_is_unique_per_tenant_site_source`（52）|人员事件标识按租户、站点和来源唯一|space-base|
|SpaceSqlServerTests|`Personnel_runtime_queries_translate_and_return_utc_timestamps`（96）|人员查询可翻译并返回 UTC 时间|space-base|
|SpaceSqlServerTests|`Device_mapping_and_event_ledger_persist_with_rowversion_and_identity`（169）|设备映射和事件保留行版本与身份|space-base|
|SpaceSqlServerTests|`File_hash_deduplication_is_enforced_per_tenant`（314）|文件摘要按租户去重|space-base|
|SpaceSqlServerTests|`Same_file_can_feed_multiple_versions_and_source_hash_lookup`（358）|同文件供多版本使用，支持按摘要查来源|space-base|
|SpaceSqlServerTests|`Composite_foreign_keys_reject_cross_tenant_source_lineage`（421）|复合外键禁止跨租户来源谱系|space-base|
|SpaceSqlServerTests|`Database_restricts_physical_delete_of_a_referenced_file`（494）|被引用文件不得物理删除|space-base|
|SpaceSqlServerTests|`Tenant_site_and_version_number_constraints_are_enforced`（533）|租户、站点和版本号约束|space-base|
|SpaceSqlServerTests|`Same_site_id_is_isolated_between_tenants`（568）|相同站点号跨租户隔离|space-base|
|SpaceSqlServerTests|`RowVersion_rejects_the_second_concurrent_model_update`（599）|行版本拒绝第二次并发更新|space-base|
|SpaceSqlServerTests|`Published_version_cannot_be_mutated_through_the_context`（631）|已发布版本不可经上下文修改|space-base|
|SpaceSqlServerTests|`Common_elements_and_attributes_persist_with_tenant_isolation`（670）|通用元素及属性按租户隔离|space-base|
|SpaceSqlServerTests|`Rack_levels_persist_independent_specifications_with_tenant_isolation`（814）|货架层规格独立持久化且按租户隔离|space-base|

## PG-ONLY-02E1 第一段　重放入口与启用配置

DEV-2 从 34518f223aa7ecf7b6257e1c6ac5d8b6f8c5b1cd 交本地候选。证据根 D:/CP6-test-artifacts/PG-ONLY-02/e1-20261231T091921Z/。本节接替 02B 内存宿主中卸载授权服务的做法。没有改登记、包、迁移、工作进程、原生重放服务或运维服务的事务实现。

### 请求、身份与拒绝

- 两个列表都在投影前调用 RequireLegacyListReadAsync。三条 POST 只调用 ScheduleLegacyAsync，退掉无服务直读和直接调用 ScheduleAsync、ScheduleResultAsync、ScheduleBridgeAsync 的通路。原生服务留给运维和后台流程。正常停用无运行时，返回 404。已启用的合法管理员缺少运维装配时，在读队列或排程之前返回 503 和单一 code=C03_ERP_UNAVAILABLE。已进入排程后遇到不可用仍返回 503、UNKNOWN 和原 operationId。
- 正式路径的空编号或非法版本由 ErpIntegrationOpsV1.Validate / ScheduleLegacyAsync 返回 400 REPLAY_INPUT_INVALID。02B 的夹具卸载运维服务才会得到 C03_REPLAY_INPUT_INVALID 或 C03_DELIVERY_REPLAY_INPUT_INVALID。没有改变正式错误码。没有改变角色、CSRF、路由、摘要、版本、Blocked 与原回执。配置禁用仍提前退出，启用时连显式构造的选项也经 EnsurePostgreSql，再用 DatabaseConnectionFactory 校验。移除两个宿主的旧客户端和 MARS 分支，保留租户、签发方、服务身份、回环边车、共享连接和保存点。
- 宿主入口及条件权限按 Program.cs、PrivacyRestoreAdmissionV1、IntegrationOpsAuthorityV1 和 PostgreSqlPermissionReader 核对。下列模式均需 USAGE，查询需 SELECT，函数需 EXECUTE。普通请求先读 pg_catalog.pg_database，执行 current_database()、shobj_description(oid,text)。恢复标记另查目标 cp6_privacy_disposition_v1.restore_admission、两侧数据库身份，控制端取认证根并读 cp6_scope_authorization_v1.environment、restore_epoch、restore_outcomes，仅恢复控制身份具备这些条件权限。证据异常返回 503，由恢复负责人核对。
- 认证及会话链按身份读 public.Sys_Users、Sys_Tenants、Sys_TenantSsoConfigs、Sys_RefreshTokens，带网页会话族还读 Sys_BrowserSessions，涉及 cp6_authentication_v1.access_sessions、session_evidence、interactions。租户从登录身份取得。角色为 1 或 Admin 的人类用户，拒绝服务身份、无主体、越租户和伪造请求。匿名或身份无效 401，非管理员、非人、缺 CSRF 或租户不符 403。两 GET、三 POST 均不属于 Space 强制审计，也不取范围 fences 或作业锁。
- 两个列表和三条排程共用 Main 当前权。读有效租户、用户、部门、角色、用户角色、角色菜单、菜单、菜单动作、角色动作、角色数据范围、字段权限。要求 integration-ops 的 query、全租户范围，列表另需 evidence 和 NativeEvidence 可见。新排程还需可见证据及对应动作。运维查回先检查当前读权，字段撤权按原合同遮蔽。认证根涉及 cp6_authentication_v1.acquire() → cp6_platform_admin_guard_v1.acquire()，后者读 root.singleton、revision 并 UPDATE revision，两个模式都要 USAGE。排程读取 cp6_main_owner_v1.operations、两类旧审计，写原件时 INSERT operations，资源锁用 pg_try_advisory_xact_lock。写侧约束需要 public.cp6_cp936_length_v1 和 PostgreSQL 编码、长度函数。

|既有入口与办理人|授权之后读写和次序|
|---|---|
|GET deadletters，当前管理员|队列绑定 Main、验明细读权，按租户只读 erp_integration.CommandInbox。取 100 项以内，不返回载荷，错误码经 SafeCode|
|GET delivery-deadletters，同一读权|再核活动租户，读 Cp6_OutboxMessage 和 OrderBridgeDispatch，各最多 100，合并排序再取 100，错误码同样过滤|
|POST deadletters/{messageId}/replay，replay|读 CommandInbox、Request、Aggregate。Owner 保护成立后锁消息再锁聚合，更新 CommandInbox，插入 InboxReplayAudit|
|POST delivery-deadletters/results/{outboxId}/replay，deliver|读 Request 验原结果。锁结果，Cp6_OutboxMessage FOR UPDATE，读写该表和 Cp6_DeadLetterRecord，插入 DeliveryReplayAudit|
|POST delivery-deadletters/bridges/{orderKey}/replay，replay|读 Request 和 public.T_Order，验来源及保护，锁桥接，OrderBridgeDispatch FOR UPDATE 并更新，插入 DeliveryReplayAudit|
|后台服务|原处理器、投递及桥接 worker 按原队列、租约及当前授权再核执行资格。不是后台代用户提交。外部效果 Owner 缺证时登记 Blocked，不写排程。没有修改 worker 身份和授权|

三条 POST 在 RC 队列事务绑定同连接 Main。先验现权、查原号，设 10 秒锁等待、取认证根，再核现权和原号，查原生证据及适用保护，再取 operation 锁复读。未阻塞才锁上表目标并重核路由、资格、版本和来源。写侧涉及的 FOR UPDATE 需要 SELECT 和 UPDATE，原生阶段重入同一事务资源锁；行版本触发器 cp6_storage_erp.set_rowversion_v1 使用 rowversion_v1 序列 USAGE 和 nextval、int8send。保存队列后写操作原件及审计，同笔提交。没有新增锁、外呼或随列表增长的写入。实测权限是隔离库内真实业务授权，数据库连接由夹具 Owner 建立，未模拟最小 SQL 登录、生产会话准入或恢复控制端。

|服务答复|首次发送|此前发送结果未明后重试|操作员出路|
|---|---|---|---|
|400 输入无效、401/403、停用 404、缺装配 503|当前未送入写入，可在纠正后重新发起|保原号和原正文，不能由拒绝推断上一笔未登记|管理员修复权限或装配后查 /api/integration-ops/v1/replays/{operationId}，无读权由权限负责人恢复|
|409 NATIVE_VERSION_CHANGED、ORIGINAL_IDENTITY_CONFLICT、NATIVE_NOT_ELIGIBLE|刷新原件，核实无登记后再形成新请求|仍按原号核后再办|来源 Owner 核版本、摘要、租约和原动作，禁止仅改摘要强行重放|
|409 REPLAY_OPERATION_CONFLICT|原号已占用，核本人原件|不覆盖他人或异体的决定|原办理人按原号同体核实，不能换人冒领|
|409 Blocked|已登记，保原号，未排程|同号同体读原决定|来源 Owner 补足保护，运维人员重新核实资格后再发起|
|202 Scheduled 或其重复答复|保存原号对账|查同一份回执，不追加任务|按 CurrentExecution 核后台执行、业务结果或再次耗尽，排程不代表业务完成|
|数据库失败、临时争锁、断线、迟到回包|保原号原体，先查|保原号原体，先查|读到 NOT_OBSERVED 仍须考虑在途提交，恢复权限后仅本人同号同体续试，不能据此自动换号|

本段未新增网页存储、原号结束操作或核对端点。查回沿用现行观察合同，NOT_OBSERVED 只说明本次未观察到，不提供预判所有新提交条件的承诺。旧接口没有另发资格票期限，运维新接口仍按票据过期规则刷新。无新状态，原审计、运维目录、同号查回、效果执行及任务查询沿用原表。

### 逐项对照和实测

门禁检索见 methods.txt 和 selectors.txt。run-cp6-tests.py:27–30 的两个单列方法保留，新增真实库类登记到 CurrentPermissionPostgres 集合。Controllers.Integration 没有单列 GET 反射清单，ErpPermissionAttributeTests:46 只枚举 Controllers.Erp。本次用 ErpLegacyReplayPostgreSqlTests 的两个 GET 路由清单逐一校验当前证据权，整类实跑，并跑完原 ERP 权限类。未新增任何反射豁免。

以下 17 项原类 ErpHttpAuthorizationTests、方法名和参数组合均保留。green-discovery.log:38–54 发现，green-unit.trx 实跑。凭据相关参数只写情形，未摘录其内容。

|序号|原方法与候选方法（同名）|对应判据及补充位置|
|---|---|---|
|1、2、3|Csrf_enabled_cookie_free_event_ingress_reaches_its_sidecar_and_contract_checks|合法边车请求进入合同丢弃，错误与缺失各 401，队列未新增|
|4、5|Csrf_event_exemption_does_not_include_adjacent_or_child_paths|相邻、子路径各 403 E-SEC-010|
|6|Independent_service_scheme_validates_signature_issuer_audience_lifetime_and_claims_over_http|签发方、受众、时效、身份、签名|
|7|Read_rechecks_recorded_revocation_and_current_tenant_client_authority|当前撤销、租户和客户端状态|
|8|Request_metadata_is_single_valued_tenant_bound_and_not_overridden_by_query|不可借查询或重复请求头覆盖租户|
|9|All_read_routes_return_only_matching_tenant_key_and_allowlisted_projection_fields|三类读投影、跨租户和软删|
|10|Replay_requires_human_admin_and_never_accepts_service_read_credentials|拒绝匿名、非人、非管理员、错租户；两种管理员均到真实格式拒绝。跨租户正向读、无载荷、仅死信与脱敏转入 green-legacy，核对数据库原值|
|11、12、13|Delivery_replay_routes_reject_anonymous_nonadmin_and_nonhuman_actors|列表、结果、桥接逐路由拒绝服务身份、主体伪造和租户错误，零审计|
|14、15|Delivery_replay_admin_bearers_reach_the_real_service_input_guard_with_csrf_enabled|结果、桥接均从两种管理员到 400 REPLAY_INPUT_INVALID|
|16、17|Delivery_replay_admin_cookies_require_csrf_before_the_real_service_input_guard|结果、桥接各验 CSRF 缺失拒绝、正确后真实格式拒绝|

- first-red-build.log 为开工产品加新断言，red-host.log:7–26 先抓到两个旧配置、两处可选读和三个直排，red-close.log:7–12 真实库缺服务时旧列表返回 200。first-green-build.log:508–515 为十项目 Release /m:2，247 警告、0 错误，已关闭编译服务。green-unit 共 53 通过，含上述 17、显式旧选项拒绝 1、结构 1、CrmIdentityConfigurationTests 18 和 ErpPermissionAttributeTests 16。结构检查只给显式拒绝旧选项的指定测试行豁免，不允许产品使用。
- green-legacy 三条均通过。Disabled_and_missing_ops_close_both_lists_and_all_three_commands 验停用 404、缺装配 503 同体且 no-store、业务及原件计数不变。Legacy_lists_require_current_evidence_and_commands_recheck_revocation 验两租户两列表、两种角色、原摘要和版本、动作撤销、字段隐藏与三个空编号。Legacy_replay_preserves_origin_rollback_lost_response_and_competing_actors 验三种原版与摘要变更、最后落账失败回滚、丢回包查回、同号同体、两人同号竞争和换人冲突，最终一条入站、两条交付审计和三份回执。外部效果保护使用模拟 Owner，回包在测试宿主提交后断开。
- green-ops、green-message 各通过 1 条，对应上文 02B 表的 Integration_ops_exposes_authenticated_main_catalog_on_postgresql 和 Business_partner_original_proof_matches_real_commands_and_denies_unverified_sources。覆盖目录、动作和字段撤销、同号恢复、争锁超时、Blocked、后台再验、重启查回、原件与消息一致性。未启浏览器。
- 02B 后 Core 迁移及 WebApi 依赖有变化。沿用 02B 的独立测试项目与筛选，green-native.trx 复验 ErpHandlerRelationalTests 两条（缺伙伴、预登记成功），ErpReplaySerializationRelationalTests 两条（入站和交付并发下原生 40001 后重开事务），4 条全部通过。未执行 03A 的全矩阵或 BridgeWorkerSqlTests。
- 首段去重 62 条通过、失败和跳过均为 0。所有步骤独立加锁，步骤、筛选、日志和 TRX 见 steps.txt 及各同名文件。只验证本机候选。无真实库、旧库、外部 ERP、发布或远端采用。剩余出口按本卡第二段及后继清单，专项在 task-definitions.json 无独立边。

## PG-ONLY-02E1 第二段　模型、订单约束与兼容映射

本段接第一段 d2191796e0368cc6d54b9c0135ea3537f5c36ecc。证据仍在 D:/CP6-test-artifacts/PG-ONLY-02/e1-20261231T091921Z/。只验既有合同，不生成模型期望、迁移或旧库 DDL。

### P57 独立期望

1. CP6.Tests.csproj:26 的内嵌资源、BaseSha d6074aaad3098b61adaeda902b92bf24b3eb0c04 和四个上下文固定。Core、Space、IdentityPriority、ErpIntegration 分别为 232、83、4、8 个历史实体。按字段解析历史行，核表、列、提供程序 CLR 类型、可空、默认字面量、长度、Unicode、精度、并发和生成策略。时间默认值含冒号，先分列再解析存储描述。逐键核主键、候选键、外键列序、主表、级联和唯一性，索引核列序、唯一性、原过滤，业务检查核原表达式和译后引用列。历史名称经 CP6:OriginalName 对照，不能拿缩短后的名字替换原证据。
2. 已提交的四份 Migrations/*/*ModelSnapshot.cs 给出数据库期望。逐实体核完整字段集合与存储类型、容量、排序、可空、并发及生成策略，另经 EF 迁移差异检查和脚本核归属、历史表与全部迁移。设计工厂和实际运行合同继续独立对照。历史中没有查询表达式，按 CP6Context.cs:750、759、2566、2670–2678 和 SpaceContext.cs 的逐类隔离规则核表达式树，包含库位隔离态、系统及租户资产与版本、生成配置与版本、归档 AI 用量、工作槽和不带全局过滤的队列。
3. 逐项例外依据为已采用的 PG 快照及迁移。生成行版本为非空 bytea 八字节，重放输入仍为普通二进制。原二进制排序字段 Core 4、ERP 5 改用 C。RmaPhysicalReturnV1 只把 InboundReceipt 和 StockTransaction 的 OperatorCd 从 20 增至 100。PurchaseMatchTenantIdentityV1 将 MatchNo 单列候选键及外键改成 TenantId、MatchNo，撤两个单列索引，保留明细三列唯一索引。LocationDraftV1:10–13 对唯一索引 IX_T_Location_LocationCd 增加 NOT "IsInitializationQuarantined"，并保留查询隔离条件。
4. 唯一新增实体为 CrmIdentityTenantGeneration。对照历史属性，Core 快照新增 JournalEntry.MakerUserId、Machine.AuditPgVersion、Sys_FieldAuditLog 和 Sys_OperLog 各自的 AuditEvidenceJson、AuditAtUtc，Sys_SecurityLog 的同两字段及 ContextJson，Sys_RefreshToken 的 CompletionRejectedAtUtc、AuthenticationVersion、CompletionPending，Sys_Tenant 的 QuickSwitchAllowed、AuthenticationPolicyRevision，Sys_User.CredentialRevision、Wf_FlowFormTo.NativeTaskId、Location.IsInitializationQuarantined，共 17 列。NativeTaskId 另核可空 Guid 和 uuid。其他三个上下文没有额外实体或字段。

### P55 直接调用和非源码输入

|保留项|调用处和保留理由|
|---|---|
|PostgreSqlManagedTextV1|PostgreSqlMigrationPrerequisitesV1:12、CoreBaselineV1:21、SpaceMigrationSqlGenerationTests:70、TextProbe/Program.cs:78。保留 CP936 欧元、不可映射字符按 UTF-16 单元替换及受管文本函数|
|PostgreSqlModelConfiguration|CorePostgreSqlModelConfiguration:76、SpacePostgreSqlModelConfiguration:160、IdentityMessagingContext:15、ErpIntegrationContext:73。PostgreSqlModelIdentifiers:30–80 保存原名，PostgreSqlTextQuerySqlGenerator:39 使用业务排序，MigrationProbe/Wp2CatalogGates:226 核同一排序。保留原聚集索引注解判断、字符类型及旧注解清理|
|PostgreSqlModelExpressions|CorePostgreSqlModelConfiguration:86、PostgreSqlModelConfiguration:59、124、127、151、162 调 RawText、Utf16Length 和 Translate。保 ISJSON 的对象、数组和空值、LEN 尾空格、年月、范围及拒绝未知语法|
|PostgreSqlRestoredOrderDefaultsV1|CoreBaselineV1:17411 引用 InstallSql。保留八个 CreateDate 历史时钟输入及第 124–127 行对时区和 clock_timestamp() 的解释，不执行旧表达式|

非源码链见 p55-other.txt、p55-calls.txt。TextProbe.csproj:16、18、19 按源码链接前三项；eng/wp01-01/decision-closure/build_candidate.py:251、254 只作清单选取。其余为 docs 下历史审计、设计和开发记录。E4、E6 不能按旧词删掉这些输入，03A 续核 MigrationProbe、TextProbe 及工具筛选。该四个文件不作修改。源码门只扣除指定拒绝断言里的旧类型与函数、上述注解和映射字面量、恢复规则中的时钟字面量和相应历史注释，继续检查同行其余内容。

### P54 旧消费者与替代

|已退已跟踪文件（均在 CP6.Core/Persistence）|原消费者|替代证据|
|---|---|---|
|OrderModelForeignKeyRepairSql.cs|OrderModelForeignKeyRepairTests.Existing_object_guard_validates_each_fk_without_rewriting_data_or_constraints|原方法核快照原名、物理名长度与无碰撞，原四个 Frozen_snapshot_has_each_required_global_business_key_cascade 展开项核定义。OrderCatalogPostgreSqlTests.Foreign_key_detail、material、process、note 在 pg_constraint 按子表、主表、有序列、既有触发器及级联逐项验，拒多租户列、错误主表、逆序和同名 RESTRICT|
|OrderModelIndexRepairSql.cs|OrderModelIndexRepairTests.Same_name_guard_checks_the_complete_definition_without_destructive_ddl|原方法核清单和排除对象，原 Postgre_sql_snapshot_retains_each_nonunique_query_index 展开 21 条。All_query_indexes_match_and_reject_same_name_drift 逐个核 pg_index 的列序、有效性、可用性、唯一、过滤、方法、排序和包含列。逐次替入同名错序、降序、唯一、带过滤、包含列和异排序规则后拒绝|
|QuotationAuditColumnCapacityRepairSql.cs|QuotationAuditColumnCapacityRepairTests.Public_commands_are_read_only_and_each_targets_exactly_one_frozen_column 和 Guards_check_native_metadata_raw_byte_capacity_and_preserve_collation_without_data_rewrites|前者替换为 Frozen_columns_have_six_independent_capacity_constraints，后者核对排序、非计算和无默认。原 Frozen_model_and_inherited_attribute_require_nullable_unicode_100 展开六条保留。Audit_header、calc、detail 下各 creator/ modifier 在实际列验可空、无隐藏换型、cp6_ci_as_provider_v1、100 个 UTF-16 单元边界、尾空格和 101 单元拒绝，须命中对应列的 23514|

替换后未见其他可执行消费者，检索见 repair-active.txt，除类型定义只剩源码门的禁回清单。其他 145 处非 C# 文件为 docs/audits 或 docs/development 下历史引用。历史复验可按开工头 git show 定位，不复活旧修复入口。原修复语句、旧客户端及本机旧数据库均未运行。

目录探针只在 CurrentPermissionPostgres 新建的专用库按 Core 迁移顺序安装，预置订单、明细和三张报价表样本；Test Owner 需建库、建表、迁移与隔离库内 DDL 权限，业务角色没有因此增权。表及约束名来自固定清单和已提交的快照。每一反例使用事务或保存点，外层回滚后复读五张样本表，按 Id 排序核对逐行信息摘要。没有在真实对象上执行 DDL，也没有改业务保存点、生产授权、历史迁移或数据。

### 筛选与剩余出口

- 旧 Sql_server_preserves_every_existing_snapshot_entity_contract 的四项改为 Postgre_sql_preserves_frozen_d6074aaa_entity_contract。Postgre_sql_retains_all_existing_keys_foreign_keys_indexes_facets_and_tenant_filters 保留四项，真实目录以外的 PG 差异独立由 Postgre_sql_matches_the_adopted_migration_snapshot 四项核对。Postgre_sql_binary_sensitive_identity_and_idempotency_fields_retain_explicit_collation 保留两项。Tenant_queries_keep_actual_tenant_predicates_and_global_refresh_token_exception 的两种提供程序改为两个租户，Durable_generation_is_a_tenant_keyed_nonnegative_counter_separate_from_rowversion 的两种提供程序改为运行和设计入口。Frozen_sql_baseline_detects_an_existing_column_facet_change 改成 PostgreSQL 真变异，另加 Frozen_contract_rejects_* 的键、外键、索引列序与唯一、类型、空值、默认值、精度、行版本、排序和隔离过滤反例。其余按原名核对，按类名筛选见 second-list.filter、second-unit.filter。专项无独立台账边，不更改台账。
- 不同表达只按已采纳的差异逐字段办理。新差异要先定位采用的迁移或独立合同，不能回写历史样本。目录同名异义、容量越界或意外漂移须停下相关退役并交来源 Owner 核对。未决归档重验交 03A，未核清前不关闭 E6、02F。

### 第二段实测和后续估计

- red-model-source.log:6–15 在删除前检出三个修复脚本和七处旧提供程序构造或分支。model-proof.trx 四个已采用快照与脚本全通过，冻结合同三项通过、Core 一项报告原过滤为空与现行非隔离条件不同。按 LocationDraftV1 原迁移加精确例外，fix-model-proof.trx 只补 Core 及八项新变异，9/9 通过后才退旧构造。未从待验模型反生成基准。
- 删除三个类型、替换两种构造入口及原用例后，second-green-build.log:654–661 的十项目构建 320 警告、0 错误。second-list.log 发现 117 项，second-unit.trx 通过 105 项，其中模型 61、外键 5、索引 22、报价 8、迁移归属 8、结构 1。新的测试输入包括调整后的对照函数、运行上下文、连接占位、删除旧类型后的程序集和扩大的源码范围。没有把中间验证累加到交付数。
- 隔离 PostgreSQL 18.6 的 second-fk、second-index、second-audit-four、second-audit-two 分别通过 4、1、4、2 条，second-install 通过 1 条 Empty_database_installs_all_four_default_chains_with_separate_histories。合计 117 通过，0 失败、0 跳过。第一段同名源码门扩大输入后以本次为准，两段按测试身份去重 178 项。第一段 HTTP 和原生重放结果复用第一段提交，第二段只删除无引用脚本类并更改模型与目录测试及报告，未改 HTTP、服务、生产模型、迁移、依赖图或重放夹具。
- 23 次重步骤含编译与发现，逐次经 heavy-guard，编译后同一步关闭服务。仅本席位回环端口，未执行全量、真实环境、旧库修复、工具发布或 Actions。data-inventory.txt、closed.txt 核停库后回收本轮 10 个数据目录共 2871241003 字节，日志、摘要和 TRX 留存。
- 估计有效工时（不含锁等待、复核，不增加专项预算）：E2 订单及工厂约 2–4 小时，待 WP04-12 丁一；原 E3 的 P54、P55、P57 已并入本卡，不再单计；E4 身份与上下文 2–4 小时；E5 公共依赖 2–4 小时；E6 枚举、连接和夹具末检 3–5 小时，须等消费者退出；02F 最终图约 1–2 小时；03A 工具、恢复与旧矩阵约 4–8 小时。后续由主总控按实际排期、剩余额度和采用情况重核。
