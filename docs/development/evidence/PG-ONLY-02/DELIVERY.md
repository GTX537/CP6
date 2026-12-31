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
|授权、会话和服务 HTTP|GrantStoreRelationalTests 28/28，ServiceTokenHttpSqlTests 26/26。模拟边界包括合成客户端、测试身份、通知收件端和故障注入，数据库锁与事务、HTTP 签发均实跑|grants、expired、expiry、cleanup、browser、rotation、binding1–2、http、content、tenant、form、failure、R1 两个代理组|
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
