# PG-ONLY-01 交付说明

本卡只执行 2026-12-30 PostgreSQL 决定的第一步。分支为 `codex/pg-only-01`。首轮基线为 `04ddb6c5ff01d2ca6057ae5de8390ff886f41036`，下文保留首轮实测记录。接合主线后的候选流程、复验与剩余出口见 [R1 复核](#r1-复核)。基线台账与任务定义均未登记该临时编号，无可列出的直接依赖边，未写台账。

## 部署影响

**现有 DEV 仍指向本机 SQL Server，不能直接替换应用。** 显式配置 `SqlServer` 会在读取数据库连接前报停用错误。省略提供程序会按 PostgreSQL 解析，旧连接参数不会自动转换，原数据也不会迁移。原库、备份、DEV 和发布环境均未操作。新库准备、数据核对、停写、切换和回退安排须单独决策。R2 的候选签名、生产数据库门禁和发布权威未变，本地验证不构成发布批准。

| 入口 | 本轮结果 | 核对位置 |
|---|---|---|
| API、DatabaseInit | 缺省或精确的 `PostgreSql` 通过。显式 `SqlServer` 提示已停用，空值、大小写变体和未知值均拒绝，不回显输入。生产校验使用同一判定。 | `CP6.WebApi/Program.cs:29–34`、`CP6.Core/Persistence/DatabaseOptions.cs:29–51`、`CP6.WebApi/Configuration/ProductionConfigurationValidator.cs:37–49` |
| 设计期、Space 默认注册 | 四个工厂共用配置入口和 PostgreSQL 缺省连接，保留命令行覆盖环境的顺序。Space 单参数注册使用 PostgreSQL。 | `DatabaseDesignTimeConfiguration.cs:38–42`、`CP6ContextDesignFactory.cs:13–51`、`SpaceContextDesignFactory.cs:12–18`、`SpaceInfrastructureRegistration.cs:38–57` |
| 四条链 | 使用 `CP6.Persistence.PostgreSql` 和 `public`。Core 使用 `__EFMigrationsHistory`，Space、IdentityPriority、ErpIntegration 分别追加同名后缀。初始化依次执行四条链，两个队列不再使用旧 Core 的归属。 | `DatabaseMigrationProfile.cs:20–38`、`Program.cs:1906–1924` |
| 离线模型对照 | 保留显式构造的旧模型、底层连接适配器及 SQL 方言分支供现有离线对照。启动与迁移归属均独立拒绝旧引擎。旧编译开关从两个项目及开发脚本移除。 | `DatabaseRuntimeSupport.cs:7–11`、`DatabaseModelCompatibilityTests.cs:66–89,122–183,350–364` |
| R2 候选 | Core 末项按 14 位时间排序并排除 Designer，Space 不参与。首轮末项为 `20270112100000_PurchaseRequestRevisionsV1`。R1 改用 PostgreSQL 执行集成检查。 | `.github/workflows/r2-candidate.yml:356–358,376` → `scripts/test-r2-artifacts.ps1:460,583` 的 `Database.LatestMigration` → `scripts/test-r2-deployment.ps1:174,245–246` 与 `Program.cs:3955–3975` 的 Core 已应用历史末项比较。触发仍是受保护版本标签。 |

没有新增或修改 HTTP 业务入口、角色、表、函数、触发器或状态机。宿主恢复准入、身份目录、强制审计、原件读权、保存点、重试和页面状态的权限与流程清单不适用。这里改变的是连接前的数据库选择以及启动时的迁移归属。

## 移除清单

按基线 Git blob 统计，行数按换行符和末行计，字节不含检出时可能增加的 CR。实际 `git diff --no-renames --numstat` 的旧目录删除行数与清单一致。未删未跟踪文件。另有两个只验证旧链的测试文件整份移除，单独列入测试差异，不混入迁移统计。

| 上下文 | 分类 | 件数 | 行数 | 字节数 |
|---|---|---:|---:|---:|
| CP6Context | Designer | 129 | 1,628,240 | 59,683,051 |
| CP6Context | Migration | 140 | 20,203 | 1,021,617 |
| CP6Context | Snapshot | 1 | 21,033 | 774,524 |
| ErpIntegrationContext | Designer | 3 | 1,415 | 53,411 |
| ErpIntegrationContext | Migration | 3 | 313 | 18,449 |
| ErpIntegrationContext | Snapshot | 1 | 525 | 19,896 |
| IdentityMessagingContext | Designer | 1 | 326 | 12,216 |
| IdentityMessagingContext | Migration | 1 | 176 | 10,686 |
| IdentityMessagingContext | Snapshot | 1 | 323 | 12,115 |
| SpaceContext | Designer | 47 | 265,788 | 11,355,489 |
| SpaceContext | Migration | 47 | 6,974 | 412,303 |
| SpaceContext | Script | 32 | 5,182 | 209,559 |
| SpaceContext | Snapshot | 1 | 9,303 | 399,965 |
| **合计** | | 407 | 1,959,801 | 73,983,281 |

- 180 个 Designer 逐一核对 `DbContext`、迁移 ID 或同名主文件、SQL Server 模型标记。四份快照在旧程序集，使用 SQL Server 模型配置。Space 的 32 个脚本都能关联到同 ID 的历史迁移，含批次分隔符或 SQL Server 类型。
- 其余 11 个手写 Core 迁移靠自身上下文和迁移属性定位。OIDC 两项、身份两项和 ERP 集成一项有 `dbo`、`uniqueidentifier`、`datetime2` 或 `rowversion`。两项 ERP 重放审计直接复用旧 ErpIntegration 的 UpOperations。退出旧 CRM 模型是该链上的空 Up 标记。末三项修复显式限制为 SQL Server。
- 按命名空间、类型名、迁移 ID、文件路径和脚本名检索消费者。PostgreSQL 自有快照、同名实体和已冻结的订单默认值均无旧程序集依赖。没有生产代码、种子或 PostgreSQL 链需要迁出旧定义。仅把 `20260908010000_CrmOidcGrantStore.cs:12–39` 中两张非 EF 表的 DDL 原样保留在 `CP6.Oidc.IntegrationTests/LegacyOidcTestSchema.cs`，由 OIDC 和浏览器测试共用。会话表改由测试原有的 EF 建表脚本提供。
- `sql-server-d6074aaa-contracts.json` 用固定提交的 Git 对象标识原始来源。保留原 Git blob、摘要和模型内容。测试只读内嵌合同。`eng/contracts`、历史报告及旧 136 条链归档读取器未改。Space 盘点工具的候选规则指向 PostgreSQL，基线匹配兼容历史证据。
- `eng/crm/legacy-exit-tests` 改用既有旧模型夹具，仍检查历史表不变和租户隔离，输出独立的模型隔离记录，不能当作历史升级验收。仅依赖 CrmFoundation 的源库围栏夹具在建库前明确拒绝，原检查逻辑保留。旧恢复脚本在找不到历史定义时先报停用，不读取连接。相关 SQL Server 专用演练待第三步处置。

## 验收与复用

同一席位在 Release、/m:2、--no-restore、--no-incremental 条件下，顺序构建 CP6.Tests 九项目闭包及 CP6.TenantStorage（--no-dependencies）。用时从 228.404 秒变为 185.070 秒，少 43.334 秒（19.0%）。各测一次，测量不含排队和编译服务释放。两次均无错误，两个构建各报 315 和 1 条警告。

| 程序集 | 基线字节 | 候选字节 | 减少字节 |
|---|---:|---:|---:|
| `CP6.Entity.dll` | 1,843,712 | 1,843,712 | 0 |
| `CP6.Core.dll` | 64,651,264 | 47,492,608 | 17,158,656 |
| `CP6.Space.Contracts.dll` | 1,734,144 | 1,734,144 | 0 |
| `CP6.Space.Domain.dll` | 461,824 | 461,824 | 0 |
| `CP6.Space.Application.dll` | 1,681,408 | 1,681,408 | 0 |
| `CP6.Space.Infrastructure.dll` | 8,475,136 | 4,589,056 | 3,886,080 |
| `CP6.Persistence.PostgreSql.dll` | 11,319,808 | 11,319,808 | 0 |
| `CP6.WebApi.dll` | 6,316,544 | 6,315,520 | 1,024 |
| `CP6.Tests.dll` | 52,426,752 | 52,412,416 | 14,336 |
| `CP6.TenantStorage.dll` | 72,704 | 72,704 | 0 |
| **合计** | 148,983,296 | 127,923,200 | 21,060,096 |

上述对比是同条件构建原始记录。后续两次仅重编测试项目以修正旧对照的期望，最终 CP6.Tests.dll 为 52,415,488 字节。两次均未更改产品行为。五处使用 Space 默认注册的离线夹具也改为 PostgreSQL 样例连接。旧参数 `-p:Cp6PostgreSqlDevelopment=true` 在 Space 集成和独立项目构建中仍可传入，仓库执行路径已无此开关。

| 验收项 | 实测结果 | 证据（相对本卡证据根） |
|---|---|---|
| 缺省、PostgreSql、SqlServer、未知值，启动、设计期与归属 | 基线 27 项预期失败。候选五类 139 项、生产配置 49 项和保留的修复检查 35 项共 223 项，首次 221 通过，2 项经定向修订通过。没有跳过。 | `red/results/p001.trx`、`offline/results/p001.trx`、`models1/results/p001.trx`、`models2/results/p001.trx` |
| 空库四链及一次性初始化 | 2/2。按启动顺序在同一隔离空库安装，Core 400、Space 8、IdentityPriority 1、ErpIntegration 4，各自完整匹配已打包 ID 序列，无待应用项。另验一次性初始化幂等及已有账号角色保留。 | `fresh/results/p001.trx` 的 `Empty_database_installs_all_four_default_chains_with_separate_histories`、`DatabaseInit_bootstraps_once_and_preserves_existing_account_and_role_configuration` |
| 身份目录 | 2/2。仅对照既有审核原件，未生成替换目录。 | `identity/results/p001.trx` 的 `Reviewed_catalog_matches_packaged_migrations`、`Identity_dependencies_match_the_reviewed_definitions` |
| Core 业务 | 2/2。并发撤销不能拼出未存在过的权限，动作、范围与字段使用相同的已提交视图。 | `core/results/p001.trx` 的 `Concurrent_role_revocation_cannot_create_a_permission_that_never_existed`、`Action_scope_and_field_visibility_follow_the_same_committed_view` |
| Space 业务 | 1/1。历史重发只修复缺失的旧子关联。另有 21/21 个 Space 生成器、注册、夹具选择、清理及重发证据检查。 | `business/results/p001.trx` 的 `PGT017_space_historical_republish_parent_repairs_only_missing_legacy_child_link`、`space-model/space-model.trx` |
| 独立工具和取值 | OIDC、CRM 浏览器、旧模型退出和源库围栏四个项目均编译通过。Space 清单工具 9/9。两个修改过的 PowerShell 脚本通过语法检查。R2 取值与隔离库 Core 末项一致。 | `support.log`、`inventory-tests.log`、`guard-tooltest.log`、`r2-latest.txt` |
| 主解决方案 | 21/21 个项目均有 Release 输出，0 错误、9 条警告，184.17 秒。原样传入旧开关。两种 Android 目标的 AOT 编译都完成。 | `full4.log:7–30,177,186–194,292–310`、`guard-build-full4.log` |

本地证据根为 `D:/CP6-test-artifacts/PG-ONLY-01/20261230T124100Z/`。原始构建与测试发现对比见 `before.json`、`after.json`、`before.names`、`after.names`，完整删除路径、Git 对象与分类见 `removed-files.md`、`migration-audit.json`。数据库组仅用隔离 PostgreSQL 18，端口限 55952–55999，四组均有停库标记。未对真实数据库、旧 SQL Server、备份、DEV、远程 Actions 或发布流程执行任何操作。OIDC 构建存在既有 NU1903 告警，依赖包处置留在第二步。

**两次定向修订。** 初测的失败源于主线已有模型演进，基线冻结在 d6074aaa。第一次按 `20261103051000_NativeTaskFormToIdentityV2` 对照新增可空任务标识，保留冻结合同全部原字段。按 `20261115161100_PurchaseMatchTenantIdentityV1` 核验三单匹配的租户复合候选键、外键、级联与明细索引，并按 `20261030010000_LocationDraftV1` 核验原租户过滤和隔离态过滤同时生效。复测两个 Core 样本时，冻结合同转绿，跨模型检查继续发现操作员容量差异。第二次仅按 `20261030023000_RmaPhysicalReturnV1` 将收货和库存流水两处 OperatorCd 的预期从 20 调整至 100，再验该样本通过。历史快照引用的四个 Git 对象均与原 GitBlob 相符。未改业务模型、身份目录或 PostgreSQL 迁移。

**主解决方案的复现条件。** 仓库固定 SDK 10.0.404。首次构建缺 maui-android，第二次补齐 Android 和 MAUI 后缺 Mono AOT 相关包，第三次 SDK 把宿主 win-x64 加入 Android 的发布运行时，出现 NU1102。按该 SDK 的本机清单，将 Microsoft.Android.Sdk.Windows 36.1.2、Microsoft.Maui.Sdk 10.0.0、.NET 10.0.15 的 Mono 工具与相应 Android 包还原到本卡私有目录。第四次仅对构建子进程指定 `DOTNETSDK_WORKLOAD_PACK_ROOTS` 和本机 JDK 21、Android SDK 位置，使用 `-p:UseDefaultPublishRuntimeIdentifier=false` 保持项目的 android-arm64 与 android-x64 目标，保留 Release 和 /m:2。未更改系统安装、global.json、锁文件或解决方案成员。构建步骤使用已还原依赖或仓库正式源配置，不把本地编译视为依赖安全审计。过程见 `solution.log`、`workload.log`、`full2.log`、`workload2.log`、`full3.log`、`toolchain.ps1` 和 `full4.log`。

**验证边界。** 仅覆盖上列定向场景。未运行全量回归、独立 SQL Server 专用测试或完整双库矩阵，未单独启用 Space 专用库的幂等表目录查询用例。测试修订仅改动模型对照类。其他已通过样本沿用同一产品输入，未重复执行。提交前本机 origin/main 已推进至 `b0d2882d883c01bd1ee8170f78b26762ef2bae1e`，相对派工基线多 20 个提交。两侧没有同路径改动，新目标包含 3 个 PostgreSQL 迁移文件变化。此处的链长、末项和验证结果均对应派工基线上的候选。采用前应按最新目标重新核对迁移、目录和 R2 末项。本席位未变基或合并。

## 测试差异

CP6.Tests 在同一发现命令下由 9,452 项变为 9,426 项，净减 26。五类由 144 项变为 139 项，退出设计期 SQL Server 正例 4 项、分发器 SQL Server 正例 1 项。其余变化为仅验证旧链的 23 项移除，新增生产校验和隔离空库测试各 1 项。已逐项对比发现清单，未移除 PostgreSQL 用例。发现数不代表全量执行。

| CP6.Tests 范围 | 基线 | 候选 |
|---|---:|---:|
| DatabaseModelCompatibility | 53 | 49 |
| DatabaseMigrationOwnership | 8 | 8 |
| DatabaseWiring | 40 | 39 |
| DatabaseInitializationMode | 5 | 5 |
| DatabaseProvider | 38 | 38 |
| OrderModelForeignKeyRepair | 12 | 5 |
| OrderModelIndexRepair | 25 | 22 |
| QuotationAuditColumnCapacityRepair | 17 | 8 |
| SpaceRetryLeaseMigration | 4 | 0 |
| ProductionConfigurationValidator | 48 | 49 |
| PostgreSqlInstallation | 0 | 1 |

`Canonical_provider_value_selects_requested_provider` 的旧 SQL Server 成功行由 `Retired_provider_fails_before_parsing_a_connection` 替代。归属用例中四个 SQL Server 成功行改为四个拒绝用例。独立项目按源码特性和方法核对，Space 集成移除 6 项、OIDC 移除 2 项、CRM 旧模型移除 1 项，均为单条旧迁移检查。独立项目未做全量发现，未计入 CP6.Tests。

下表按基线方法名列出删除或改名项。原方法名未改的参数调整另述。SQL Server 到 PostgreSQL 的离线模型对照、带 SqlServer 名称的跨库业务测试、重发证据不可删和 AI 清理与锁检查均保留。订单外键、索引和报价容量继续对照打包的 PostgreSQL 模型快照，长标识用 `CP6:OriginalName` 核对。三个旧 SQL 生成器的四项静态保护检查仍能离线运行。CAD 提供程序和货架生成配置的测试仅移除旧部署脚本重复回放，保留实际业务测试。

| 基线文件与行 | 用例 | 例数 | 处置与依据 |
|---|---|---:|---|
| `CP6.Oidc.IntegrationTests/GrantStoreSqlTests.cs:79` | `Forward_family_migration_preserves_legacy_credentials_without_upgrading_their_authentication` | 1 | 移除。仅验证旧浏览器会话升级，不再构造升级前的列和历史行。当前兑换、会话与注销业务用例保留。 |
| `CP6.Oidc.IntegrationTests/GrantStoreSqlTests.cs:91` | `Forward_migration_is_discoverable_and_generates_an_idempotent_script` | 1 | 移除。仅验证旧 OIDC 迁移发现及 SQL Server 幂等脚本。 |
| `CP6.Space.IntegrationTests/SpaceAiRetentionTests.cs:142` | `Migration_down_is_fail_closed_and_never_drops_audit_schema` | 1 | 移除。旧 SQL Server Down 的 THROW 防护。保留清理和租户锁业务检查。 |
| `CP6.Space.IntegrationTests/SpaceAiRetentionTests.cs:239` | `SqlServer_idempotent_deployment_script_runs_twice` | 1 | 移除。只回放已移除的 AI 保留策略 T-SQL 脚本。 |
| `CP6.Space.IntegrationTests/SpaceAssetLibrarySqlServerTests.cs:297` | `Migration_fails_closed_for_unverified_legacy_asset_ids` | 1 | 移除。旧资产 ID 在两次指定历史升级间的阻断检查，依赖 SQL Server 的迁移号和系统目录。保留资产库业务用例。 |
| `CP6.Space.IntegrationTests/SpaceDesignV1SqlServerTests.cs:20` | `Migration_creates_only_the_idempotency_table_and_indexes` | 1 | 改验。改验 PostgreSQL 的 pg_tables、pg_indexes 和已应用的 Space 基线，保留表与两项索引检查。 |
| `CP6.Space.IntegrationTests/SpaceHistoricalRepublishMigrationTests.cs:15` | `Migration_is_additive_and_rollback_is_forward_only` | 1 | 移除。只反射旧迁移的 Up 和 Down。单独的不可删除业务测试仍在。 |
| `CP6.Space.IntegrationTests/SpaceMigrationSqlGenerationTests.cs:25` | `SqlServer_keeps_its_native_migration_generator` | 1 | 改验。改验已停用引擎不能取得迁移生成器。 |
| `CP6.Space.IntegrationTests/SpacePublishRecoveryMigrationTests.cs:15` | `Recovery_migration_refuses_an_active_E06_S03_publish` | 1 | 移除。依赖 E06 S03 到 S04 的 SQL Server 脚本和旧版发布数据。 |
| `CP6.Space.IntegrationTests/SpacePublishRecoveryMigrationTests.cs:93` | `Idempotent_recovery_script_runs_twice_from_E06_S03` | 1 | 移除。只验证同一旧脚本重复执行。 |
| `CP6.Tests/Persistence/DatabaseInitializationModeTests.cs:12` | `SqlServerSupportsApplicationAndOneShotInitialization` | 2 | 改验。改验 API 和一次性初始化均拒绝已停用的配置。 |
| `CP6.Tests/Persistence/DatabaseProviderTests.cs:18` | `Missing_provider_defaults_to_sql_server_without_guessing_from_connection_string` | 1 | 改验。改验省略提供程序时使用 PostgreSQL，即便给出了 SQL Server 格式的连接。 |
| `CP6.Tests/Persistence/DatabaseProviderTests.cs:223` | `Sql_server_existing_migration_selection_is_not_replaced_by_implicit_defaults` | 1 | 改验。改用 Npgsql 断言已设置的迁移元数据不被隐式覆盖。 |
| `CP6.Tests/Persistence/DatabaseWiringTests.cs:47` | `Sql_server_design_factories_preserve_existing_migration_metadata` | 4 | 改验。四个设计期入口改验停用错误。 |
| `CP6.Tests/Persistence/DatabaseWiringTests.cs:74` | `Existing_space_registration_retains_sql_server_and_history` | 1 | 改验。默认 Space 注册改验独立 PostgreSQL 历史。 |
| `CP6.Tests/Persistence/DatabaseWiringTests.cs:112` | `Runtime_accepts_existing_sql_server_deployment` | 1 | 改验。手工指定旧提供程序时也必须拒绝启动。 |
| `CP6.Tests/Persistence/DatabaseWiringTests.cs:158` | `Missing_design_provider_environment_keeps_sql_server_default` | 4 | 改验。四个设计期入口的缺省值均改为 PostgreSQL。 |
| `CP6.Tests/Persistence/DatabaseWiringTests.cs:260` | `Sql_server_integrations_still_reject_mars` | 2 | 改验。身份和 ERP 的外部配置先拒绝旧提供程序，无需走 MARS 解析。 |
| `CP6.Tests/Persistence/OrderModelForeignKeyRepairTests.cs:51` | `Complete_chain_creates_each_missing_fk_with_check_and_frozen_actions` | 4 | 移除。只检查 SQL Server 的 WITH CHECK 级联脚本。四项业务键关系已在 PostgreSQL 快照核对。 |
| `CP6.Tests/Persistence/OrderModelForeignKeyRepairTests.cs:59` | `Original_136_chain_does_not_create_any_of_the_four_fks` | 1 | 移除。只检查旧 136 条链漏建外键。 |
| `CP6.Tests/Persistence/OrderModelForeignKeyRepairTests.cs:68` | `Forward_repair_has_exactly_four_transactional_sql_operations_and_no_model_changes` | 1 | 移除。只核旧修复的四条事务 SQL。 |
| `CP6.Tests/Persistence/OrderModelForeignKeyRepairTests.cs:98` | `Repair_rejects_other_providers_before_operations_and_rejects_down` | 1 | 移除。只校验旧迁移拒绝其他提供程序和回滚。 |
| `CP6.Tests/Persistence/OrderModelIndexRepairTests.cs:50` | `Complete_sql_chain_installs_each_frozen_nonunique_query_index` | 21 | 改验。改在 PostgreSQL 快照检查原名、唯一性、过滤和列顺序，去掉旧非聚集索引脚本断言。 |
| `CP6.Tests/Persistence/OrderModelIndexRepairTests.cs:58` | `Original_136_chain_does_not_install_any_of_the_21_omissions` | 1 | 移除。只检查旧 136 条链缺失的 21 个索引。 |
| `CP6.Tests/Persistence/OrderModelIndexRepairTests.cs:71` | `Forward_repair_is_discovered_and_contains_only_21_transactional_sql_operations` | 1 | 移除。只检查旧迁移中 21 条事务 SQL。 |
| `CP6.Tests/Persistence/OrderModelIndexRepairTests.cs:100` | `Repair_rejects_other_providers_before_creating_operations_and_rejects_down` | 1 | 移除。仅检查旧迁移拒绝其他提供程序和回滚。 |
| `CP6.Tests/Persistence/QuotationAuditColumnCapacityRepairTests.cs:62` | `Complete_chain_restores_each_capacity_while_preserving_native_collation` | 6 | 移除。只校验 SQL Server ALTER COLUMN 及本机排序规则。六列长度、可空性与继承注解保留。 |
| `CP6.Tests/Persistence/QuotationAuditColumnCapacityRepairTests.cs:67` | `Legacy_136_chain_preserves_the_historical_rebuild_and_has_no_capacity_repair` | 1 | 移除。只核对旧 136 条链的历史重建。 |
| `CP6.Tests/Persistence/QuotationAuditColumnCapacityRepairTests.cs:141` | `Forward_repair_contains_only_six_separate_default_transaction_sql_operations` | 1 | 移除。仅核旧迁移的六条事务 SQL。 |
| `CP6.Tests/Persistence/QuotationAuditColumnCapacityRepairTests.cs:153` | `Repair_rejects_non_sql_providers_and_is_forward_only` | 1 | 移除。仅检查旧迁移拒绝其他提供程序和回滚。 |
| `CP6.Tests/Space/SpaceRetryLeaseMigrationTests.cs:13` | `Retry_lease_migration_is_after_audit_and_has_reversible_contract` | 1 | 移除。只反射旧租约迁移的顺序和可逆性。 |
| `CP6.Tests/Space/SpaceRetryLeaseMigrationTests.cs:55` | `Completion_and_dead_letter_outbox_migration_is_strictly_incremental` | 1 | 移除。只断言旧增量迁移的列、索引和 SQL。 |
| `CP6.Tests/Space/SpaceRetryLeaseMigrationTests.cs:137` | `Completion_outbox_baseline_updates_only_historical_space_dead_rows` | 1 | 移除。将该旧迁移的回填 SQL 改写到 SQLite 上执行，专测旧链历史数据补写，未调用业务服务。 |
| `CP6.Tests/Space/SpaceRetryLeaseMigrationTests.cs:213` | `Occurred_at_utc_migration_is_strict_incremental_and_reversible` | 1 | 移除。只反射旧 UTC 时间列迁移和回滚。 |
| `eng/crm/legacy-exit-tests/LegacyExitModelTests.cs:24` | `RuntimeAndSnapshotDoNotOwnLegacyBusinessTables` | 1 | 改验。保留运行模型不映射旧表的业务断言，去掉对已退役 SQL Server 快照的依赖。 |
| `eng/crm/legacy-exit-tests/LegacyExitModelTests.cs:54` | `ForwardMigrationPreservesPhysicalTablesAndRejectsRollback` | 1 | 移除。只验证退出迁移的空操作、拒绝回滚和历史 SQL。 |
| `eng/crm/legacy-exit-tests/LegacyExitSqlTests.cs:20` | `SimulatedUpgradeRetainsTwentyPopulatedTablesAndCurrentIdentityErpIsolation` | 1 | 改验。保留二十张表的前后对照、租户隔离与 ERP 关联。改用既有旧模型夹具，移除模拟升级，不再生成原升级验收结论。 |

## R1 复核

本轮从 `657bc1ff89096339a28700f551d94f4d935ae474` 开始，已接合 `origin/main@87294e479efaffdb897e9b201b3f5edbbeceb797`。首轮只改了迁移末项。旧作业仍会用已经没有迁移的程序集创建 SQL Server 测试库，导致候选缺少签名归档所需的数据库报告。

| 入口 | 原行为 | 本轮行为 |
|---|---|---|
| 受保护标签候选、手动集成 | SQL Server 2022，设置旧库变量，按类名筛选 | `postgres:18.7` 服务只映射到 runner 环回地址。共用 `scripts/Invoke-WmsPostgreSql.ps1`，为每套测试新建并标记 WP6 隔离库。WMS 核对提供程序、库名、用途、归属和迁移历史后执行。未选择时普通发现可跳过，选了但缺连接则失败。 |
| WMS 报告 | 按进程退出码上传，可能接受跳过 | `eng/database-compatibility/required-cases.json` 的 `wms-business` 覆盖主文件 8 条、另一分部类 `WmsProductionLocalTransactionTests.cs` 的 17 条。保留全部 25 条的历史名称和断言。每组最多 4 条，逐组检查 TRX 计数、名称和结果，合并原结果、定义、执行关联后再核一次。上传名 `sql-evidence`、路径 `evidence/sql/wms-sql.trx`、下游 `SqlIntegrationReport` 不变。 |
| 手动 CRM OIDC、C02 | 整个 OIDC 项目和 C02 默认旧库命令 | 选择 `GrantStoreRelationalTests` 及 `provider-case PostgreSql all-provider`，对应登记的 27 条和 28 条（含安装）。保留两份上传名。C02 允许 PostgreSQL 基线后继续前滚，仍核对首项、已知前缀、全部已应用项、待迁移项和模型。独立 HTTP 夹具可指定环回端口。 |
| 发布合同与演示站 | 候选依赖源码、集成和镜像作业，演示编排使用 SQL Server 副本 | 触发、标签、权限、依赖、签名、审批、发布权威不变。演示编排只补停用说明，未操作站点。没有新增宿主请求、表、函数、触发器、权限、回执恢复或业务状态。 |

### PostgreSQL 的业务准入与原断言

**主总控裁定（2026-12-30）。** 用户已决定全面转 PostgreSQL、不再回头，SQL Server 上的结果不能再作发布依据。本卡先合入，候选流程的数据库检查保持失败即停，不跳过、不删减、不改判。下表四条和六条调用方事务用例考的是已在 PostgreSQL 上停用的旧命令，在补齐前发布候选会停在 sql-integration，**不能发版**。补齐工作单列为 PG-ONLY-R2，发版前必须完成：旧命令已停用的，验收拒绝且零写入；业务效果改由各新流程的受控入口验收，新入口未交付的如实列为发布缺口。目前没有发布计划，不挡日常开发。

**对发布候选仍是阻塞。** 旧迁移依赖已解除。主文件 8 条中有 4 条的预期与现行 PostgreSQL 合同冲突。仅补齐测试用户和角色不能恢复这些业务效果。未改生产代码，未模拟数据库提供程序、绕过 Owner、跳过测试或把拒绝结果改判为业务成功。

| 原断言 | 现行入口与证据 | 继续验收所需决定 |
|---|---|---|
| `Move_ConcurrentClaim_PartialCompletion_AndReplay_AreAtomic` 要求部分完成后扣减库存、生成余单并幂等重放 | `MobileTaskV2Service.Owner.cs:73–82` 拒绝旧命令。即使已授权也返回 `MOBILE_OWNER_ADOPTION_UNPROVEN`。新协议 `MobileWorkPostgreSqlTests.cs:146–149,167` 要求零派发、无库存流水。 | 由业务 Owner 明确可产生原库存效果的受控入口。不能用零派发代替部分完成。 |
| `Replenish_SourceAndMoveTask_StayTransactionalThroughCompletion` 要求原补货单生成移动任务并一同完成 | `ReplenishService.Owner.cs:54–74` 禁止旧写入，`ReplenishOwnerPostgreSqlTests.cs:197–220` 要求授权后仍拒绝。新执行协议使用审批与调拨。 | 确定原移动任务与调拨的等价验收，或另行交付受控操作。 |
| `SourceDocumentScopes_TranslateAndFailClosedOnSqlServer` 要求旧补货与上架策略读写路径按范围工作 | `ReplenishService.Owner.cs:39` 先查实际 Owner，`SlottingService.Owner.cs:13–23` 对旧查询要求新版本、对分析命令拒绝。 | 确定版本化读入口及分析授权的验收映射。 |
| `FeatureFlagApproval_EnforcesUniquePending_IdempotentReplay_AndAtomicApply` 要求同步审批生效 | `WmsFeatureFlagChangeService.cs:179–187` 在 PostgreSQL 保留决定并记为 `Failed / REQUIRED_FENCED`，不会创建开关行。 | 由开关审批 Owner 提供能完成原审批效果的路径，不能直接翻转开关。 |
| 同类事务回归中要求沿用调用方本地或环境事务的用例 | `OperationsOwnerV1.cs:255–269`、`IamAdministrationV1.cs:80–82` 禁止外层事务。 | 保留原断言，需单独决定如何验收原子性、回滚与调用方归属。 |

### 本轮验证与复用

原件在 `D:/CP6-test-artifacts/PG-ONLY-01/b-20261230T145253Z/`。本机为 PostgreSQL 18.6，流程固定 18.7。只在环回隔离库验证，未运行容器、Actions、签名、发布或部署。两份流程共用的脚本使用 WP6 归属入口和已登记清单，测试并发为 1。各项按用例名去重，未把安装步骤的重复执行计作新增样本。

| 项目 | 结果 | 原件 |
|---|---|---|
| 构建 | Release、/m:2，十项目和 OIDC、C02 独立项目均成功。额外项目使用证据目录。夹具修订后按影响重编，均为零错误，有警告。 | `build-main.log`、`build-crm.log`、`build-crm2.log`、`build-fixtures3.log`、`build-rollback.log` |
| 接合后的数据库 | 空库安装及 DatabaseInit 2/2。Core 402、Space 9、IdentityPriority 1、ErpIntegration 4，均无待迁移项。候选脚本与实库 Core 末项同为 `20270117100000_QuoteAllocationLedgerV1`。身份目录 2/2，夹具选择 9/9。 | `fresh`、`identity`、`selection` 各自的 `results/p001.trx`，`guard-reports.log:16` |
| WMS | 原 8 条实跑 8 条，通过 4 条（序列号三条、LPN 整树一条）。同类事务 17 条通过 11 条，另 6 条要求调用方事务。共 15/25，零跳过。首次 25 条全部失败，补入真实角色、范围、字段与 Owner 后通过 11 条。另 4 条保存后故障由 Owner 包装，复测同时核对外层错误、同一注入异常对象、保存次数与回滚后的全部原件，通过 4/4。 | `pass/sql/`、`retry/sql/`、`final/sql/wms-sql.trx`（11 通过、14 失败），最后四条独立原件 `rollback/sql/wms-1.trx`，去重见 `coverage-rollback.json`。没有改写旧报告。 |
| OIDC | 27/27。先通过 18 条。补齐租户及原认证记录，区分并发失败与提交后重用，复测 8 条转绿。登出触发器会先撤销原认证，最后一条核对必须重新认证及撤销原件后通过。 | `pass/oidc/`、`retry/oidc/`、`final/oidc/oidc-12.trx` |
| C02 | 28/28，含安装与 27 项业务。逐项调用当前 PostgreSQL 入口。修复读取器接口注册、跨租户游标前置条件及部门移动的版本化写入，原 HTTP 状态、游标拒绝、子树路径及快照版本断言保留。 | `pass/c02/*/summary.json`、`retry/c02/1/summary.json`、`final/c02/{6,11}/summary.json`、`guard-coverage.log` |
| 报告检查 | 未配置和仅旧变量均跳过且被门禁拒绝，显式缺连接直接失败。零条、空文件、漏项、重复、陌生用例、跳过和失败均被拒绝。只读提取 R2 原函数及参数绑定核实文件名、长度、摘要。该函数本身只检查文件，测试结果由上游门禁阻断。 | `guard-reports.log`、`final-r2-report.json`、`guard-reports-final.log:2–4`。后者在额外汇总不同格式时遇到类型错误，修复外部汇总程序后复用原始结果，见 `guard-coverage.log`。 |

首轮其余成功项引用上文 `20261230T124100Z` 的配置与模型、Core 权限、Space 业务及工具报告，未重跑同输入或整个解决方案。本轮没有执行完整 CRM 同进程组合、全量回归、实际标签发布或生产库演练。主线采用按上面的主总控裁定办理。发版前须先完成 PG-ONLY-R2，并重新核实候选和独立复核。

## 第二、三步剩余出口

下列为开发和复验工时的初估，不含排队、评审、真实环境切换和外部审批。没有把后续工作登记为完成，也未为它们指定未经台账确认的卡号。旧合同、脚本和环境的使用决定须由总控另行安排。

| 段落 | 工作与交付条件 | 估计工时 |
|---|---|---:|
| 2.1 | 按调用点区分旧提供程序分支、原生锁、并发列、双写 SQL 与 PostgreSQL 保持兼容所需的模型转换。去掉旧实现后复测身份、ERP、Space、WMS 和事务处理。保持 PostgreSQL 必要的类型和列约束。 | 32–48 小时 |
| 2.2 | 在最后一个消费者退出后移除 SqlClient、EF SqlServer 引用并按项目重建锁文件，核实设计期和发布产物。 | 4–8 小时 |
| 2.3 | 逐项区分 SQL Server 专用夹具、跨库业务断言和离线模型对照。为依据旧模型的断言先冻结等价 PostgreSQL 期望，再退出旧提供程序。 | 24–40 小时 |
| 3.1 | 清理兼容探针、迁移与转库工具、CRM 旧库演练和测试矩阵。归档专用入口，保留可复验的业务验收及历史来源。 | 24–40 小时 |
| 3.2 | 分开处理本地编排、环境模板、备份恢复脚本和已归档部署 SQL，设计隔离演练并核实调用方。 | 16–24 小时 |
| 3.3 | 核对候选、集成报告、部署身份、环境选择和工具依赖。发布规则变更单独决策，不能以本卡替代签名、制品、审批或真实验收。 | 12–20 小时 |
| 3.4 | 更新有效操作说明与开发入口，给过期说明加历史边界。既有审计证据、归档和决定保留。 | 8–16 小时 |

### R1 对旧迁移消费者的复查

核对工作流、脚本、项目、迁移路径及迁移 API 调用。仓库内候选和日常验证的直接断点为上述两份流程的数据库作业。下列独立入口按前述步骤承接，不以停用或源代码核对代替实测。

| 承接 | 入口和影响 |
|---|---|
| 2.3 | `IdentitySnapshotBatchSqlServerTests` 要求旧链 140 条，`OaP0HistoricalSqlServerTests` 要求旧历史末项。Space 各 SQL Server 专用建库、脚本和历史升级夹具见下方逐文件清单。保留业务判据，移植到 PostgreSQL 后再退出旧入口。 |
| 3.1 | `scripts/Test-Cp6DatabaseCompatibility.ps1`、`scripts/database-compatibility/` 和 `required-cases.json` 中旧提供程序、旧 Space/OIDC 筛选、历史脚本及升级要求不能直接对当前树执行。136 条历史基线读取的是指定归档源码。保留该归档，另行处理 MigrationProbe 的旧链计数、SqlUpgrade、RawOrder、RuntimeProbe 的 WorkSlotClaim 和 DatabaseTransfer。 |
| 3.1 | `eng/crm/` 下的 ERP 旧 SQL 测试与 live 初始化、身份 live 和默认初始化仍走旧库。`source-fence-rehearsal/New-SourceRestore.ps1` 与源库围栏依赖 CrmFoundation，已在读取连接前停用。OIDC 的 `ServiceTokenHttpSqlTests` 仅有 SQL Server 建表入口，C02 原历史升级和 `GdprPurgeAsync` 不在现有 PostgreSQL 清单。手动作业不调用这些旧入口，第三步补齐相应 PostgreSQL 专项，不能把当前关系库测试计作上述验收。 |
| 3.2 | `scripts/verify-oa-p0.ps1` 的旧库阶段、`invoke-oa-p0-staging-drill.ps1` 的历史扩库和回退演练、`tools/Invoke-SpaceGaReleaseRehearsal.ps1` 和 `CP6.Space.CadStartAcceptance` 的专用旧库建表需重新设计。Space GA 证据流程只核验记录。旧清单工具里用于匹配历史输入的路径和合成样例不要求恢复迁移。 |
| 3.2、3.4 | `deploy/demo/README.md` 和 `deploy/demo/compose.yaml` 保留历史 SQL Server 副本做法并标明停用。现有 DEV、Lab、根编排、演示副本、备份和导入依赖须单独安排新库、对账、切换和回退。 |
| 3.3 | `client-contract.yml` 和候选源码门按当前设计工厂选择 PostgreSQL 迁移程序集。部署检查 `test-r2-deployment.ps1:514` 的 `sqlserver` 是既有检查名，`CP6.WebApi/Program.cs:148–151` 注册的 `DatabaseReadinessHealthCheck` 调用当前上下文的 `CanConnectAsync`，不读取旧迁移。保留检查名及相应合同，实际部署仍须独立审批和验收。 |

### 逐文件核对范围

清单按仓库相对目录和文件名分组。依据提供程序类型、依赖、SQL Server 特有类型与语句、迁移历史和脚本调用点检索，再补入关联项目、锁文件和入口。一个文件可同时影响包和工具。文件入列表示需要检查，其中的 PostgreSQL 保护、测试中的反例以及历史来源应按职责保留。排除不可改的 PostgreSQL 迁移、归档清单、历史审计目录、派工记录、台账及生成目录。

#### 2.1 运行代码、模型转换和配置入口（92 个文件）

- `CP6.Core/EFDbContext/` 下的 `CP6Context.cs`
- `CP6.Core/Persistence/` 下的 `DatabaseConnectionFactory.cs`、`DatabaseContextOptions.cs`、`DatabaseFailureClassifier.cs`、`DatabaseMigrationProfile.cs`、`DatabaseOptions.cs`
- `CP6.Core/Persistence/` 下的 `DatabaseResourceLocks.cs`、`DatabaseSharedContext.cs`、`DatabaseUtcClock.cs`、`IdentityGenerationSqlServerV1.cs`、`OrderModelForeignKeyRepairSql.cs`
- `CP6.Core/Persistence/` 下的 `OrderModelIndexRepairSql.cs`、`PostgreSqlManagedTextV1.cs`、`PostgreSqlModelConfiguration.cs`、`PostgreSqlModelExpressions.cs`、`QuotationAuditColumnCapacityRepairSql.cs`
- `CP6.Core/Persistence/` 下的 `SqlServerIdentitySnapshotUpdateSqlGenerator.cs`
- `CP6.Core/Services/Common/` 下的 `DocNumber.cs`
- `CP6.Core/Services/CrmIdentity/` 下的 `CrmServiceTokenRecordStore.cs`、`IdentityBootstrapService.cs`、`IdentitySnapshotWriter.cs`
- `CP6.Core/Services/Erp/` 下的 `BusinessPartnerWorkspaceV1.MappingCommands.cs`、`BusinessPartnerWorkspaceV1.MappingRenewal.cs`、`BusinessPartnerWorkspaceV1.MappingStore.cs`、`BusinessPartnerWorkspaceV1.Use.cs`、`OrderService.cs`
- `CP6.Core/Services/ErpIntegration/` 下的 `ErpDeliveryReplayService.cs`、`ErpInboxReplayService.cs`、`ErpOrderAuthoritativePartnerUseSource.cs`、`ErpQuotationOrderFactory.cs`、`ErpRequestHandler.cs`
- `CP6.Core/Services/ErpIntegration/` 下的 `ErpSqlLock.cs`
- `CP6.Core/Services/Integration/` 下的 `DeadLetterNotifier.cs`
- `CP6.Core/Services/Mes/` 下的 `MesDashboardDapperService.cs`
- `CP6.Core/Services/Platform/` 下的 `GdprService.cs`
- `CP6.Core/Services/Pur/` 下的 `PurchaseRequestService.cs`
- `CP6.Core/Services/Space/Observability/` 下的 `SpaceAuditQueryService.cs`
- `CP6.Core/Services/Sys/` 下的 `RefreshTokenService.cs`、`SecurityAuditService.cs`
- `CP6.Core/Services/Wf/` 下的 `WfServiceJobService.cs`
- `CP6.Core/Services/Wms/` 下的 `MobileTaskV2Service.cs`、`StockMovementService.cs`、`WmsBinConsumer.cs`
- `CP6.Entity/` 下的 `BaseBizEntity.cs`
- `CP6.Entity/DomainModels/Space/` 下的 `Space_AbcSnapshot.cs`、`Space_Aisle.cs`、`Space_CodeRule.cs`、`Space_Template.cs`、`Space_Zone.cs`
- `CP6.Entity/DomainModels/Wf/` 下的 `Wf_ApprovalBinding.cs`、`Wf_Connector.cs`、`Wf_FlowData.cs`、`Wf_FlowDef.cs`、`Wf_FlowDefVersion.cs`
- `CP6.Entity/DomainModels/Wf/` 下的 `Wf_FlowInstance.cs`、`Wf_FlowTrigger.cs`、`Wf_FormData.cs`、`Wf_FormDef.cs`、`Wf_FormDefVersion.cs`
- `CP6.Entity/DomainModels/Wf/` 下的 `Wf_FormDraft.cs`、`Wf_InboxPref.cs`、`Wf_Notification.cs`
- `CP6.Entity/DomainModels/Wms/` 下的 `SlottingPlan.cs`
- `CP6.Persistence.PostgreSql/` 下的 `PostgreSqlRestoredOrderDefaultsV1.cs`
- `CP6.Space.Infrastructure/` 下的 `EfSpaceAiCapacityLedger.cs`、`EfSpaceFileSafety.cs`、`EfSpaceVersionClone.cs`、`SpaceAiRunRecoveryService.cs`、`SpaceAiWorkSlotQueries.cs`
- `CP6.Space.Infrastructure/` 下的 `SpaceCadParseService.cs`、`SpaceContext.cs`、`SpaceContextDesignFactory.cs`、`SpaceDesignV1Service.cs`、`SpaceEditLeaseService.cs`
- `CP6.Space.Infrastructure/` 下的 `SpaceExcelCadApplyJobStepExecutor.cs`、`SpaceExcelCadApplyService.cs`、`SpaceGenerationApplyStepExecutor.cs`、`SpaceInfrastructureRegistration.cs`、`SpaceResourceLocks.cs`
- `CP6.Space.Infrastructure/` 下的 `SpaceUnderlayHistory.cs`
- `CP6.WebApi/` 下的 `Program.cs`
- `CP6.WebApi/BackgroundServices/` 下的 `ErpOrderBridgeWorker.cs`、`SpaceIntegrationEventOccurredAtUtcBackfill.cs`
- `CP6.WebApi/Configuration/` 下的 `CP6ContextDesignFactory.cs`、`CrmIdentityConfiguration.cs`、`DatabaseRuntimeSupport.cs`、`ErpIntegrationConfiguration.cs`、`ProductionConfigurationValidator.cs`
- `CP6.WebApi/Controllers/Sys/` 下的 `DashboardController.cs`
- `CP6.WebApi/Seed/` 下的 `OawfPermissionSeed.cs`、`SpaceAuditPermissionSeed.cs`
- `CP6.WebApi/Services/` 下的 `CrmOidcGrantStore.cs`

#### 2.2 项目引用与依赖（24 个文件）

- `CP6.Core/` 下的 `CP6.Core.csproj`、`packages.lock.json`
- `CP6.Oidc.IntegrationTests/` 下的 `CP6.Oidc.IntegrationTests.csproj`、`packages.lock.json`
- `CP6.Persistence.PostgreSql/` 下的 `packages.lock.json`
- `CP6.Space.Infrastructure/` 下的 `CP6.Space.Infrastructure.csproj`、`packages.lock.json`
- `CP6.Space.IntegrationTests/` 下的 `CP6.Space.IntegrationTests.csproj`、`packages.lock.json`
- `CP6.Tests/` 下的 `CP6.Tests.csproj`、`packages.lock.json`
- `CP6.WebApi/` 下的 `packages.lock.json`
- `eng/crm/erp-integration-tests/` 下的 `CP6.ErpIntegration.SqlTests.csproj`、`packages.lock.json`
- `eng/crm/source-fence-tests/` 下的 `CP6.Crm.SourceFence.Tests.csproj`、`packages.lock.json`
- `tools/CP6.Crm.SourceFence/` 下的 `CP6.Crm.SourceFence.csproj`、`packages.lock.json`
- `tools/CP6.DatabaseCompatibility.Probe/` 下的 `CP6.DatabaseCompatibility.Probe.csproj`、`packages.lock.json`
- `tools/CP6.DatabaseCompatibility.TextProbe/` 下的 `CP6.DatabaseCompatibility.TextProbe.csproj`、`packages.lock.json`
- `tools/CP6.DatabaseTransfer/` 下的 `CP6.DatabaseTransfer.csproj`
- `tools/CP6.TenantStorage/` 下的 `packages.lock.json`

#### 2.3 测试、基准合同和数据库夹具（101 个文件）

- `CP6.Oidc.IntegrationTests/` 下的 `BrowserSessionRelationalTests.cs`、`BrowserSessionSqlTests.cs`、`GrantStoreRelationalCases.cs`、`GrantStoreSqlTests.cs`、`LegacyOidcTestSchema.cs`
- `CP6.Oidc.IntegrationTests/` 下的 `OidcRelationalFixture.cs`、`ServiceTokenHttpSqlTests.cs`
- `CP6.Space.IntegrationTests/` 下的 `Bug150RelationalFixture.cs`、`Cp6SpaceWmsAdapterSqlServerTests.cs`、`OwnedFixtureSelectionTests.cs`、`SpaceAiAtomicApplySqlServerTests.cs`、`SpaceAiCallerPendingPostgreSqlTests.cs`
- `CP6.Space.IntegrationTests/` 下的 `SpaceAiCapacityPersistenceTests.cs`、`SpaceAiRetentionTests.cs`、`SpaceAssetLibrarySqlServerTests.cs`、`SpaceCadMappingProfileSqlServerTests.cs`、`SpaceCadParseSqlServerTests.cs`
- `CP6.Space.IntegrationTests/` 下的 `SpaceCadProviderSqlServerTests.RecoveryTests.cs`、`SpaceCadProviderSqlServerTests.cs`、`SpaceDesignSceneSqlServerTests.cs`、`SpaceDesignV1SqlServerTests.cs`、`SpaceEditLeaseSqlServerTests.cs`
- `CP6.Space.IntegrationTests/` 下的 `SpaceExcelCadCompensationSqlServerTests.cs`、`SpaceExcelMappingSqlServerTests.cs`、`SpaceExcelPreflightSqlServerTests.cs`、`SpaceExternalGrantSqlServerTests.cs`、`SpaceExternalOrganizationSqlServerTests.cs`
- `CP6.Space.IntegrationTests/` 下的 `SpaceExternalTenantIsolationTests.cs`、`SpaceFieldPolicySqlServerTests.cs`、`SpaceFileSafetySqlServerTests.cs`、`SpaceGenerationPersistenceTests.cs`、`SpaceJobProcessorPersistenceTests.cs`
- `CP6.Space.IntegrationTests/` 下的 `SpaceJobSqlServerTests.ClaimRecoveryTests.cs`、`SpaceJobSqlServerTests.cs`、`SpaceLegacyRecoverySelectionTests.cs`、`SpaceMigrationSqlGenerationTests.cs`、`SpaceMigrationTestDatabase.cs`
- `CP6.Space.IntegrationTests/` 下的 `SpacePublishOrchestratorSqlServerTests.cs`、`SpacePublishPreviewSqlServerTests.cs`、`SpaceRackGenerationProfileSqlServerTests.cs`、`SpaceRelationalFixture.cs`、`SpaceReleaseRehearsalRecoverySqlServerTests.cs`
- `CP6.Space.IntegrationTests/` 下的 `SpaceSqlServerCollection.cs`、`SpaceSqlServerTests.cs`、`SpaceValidationSqlServerTests.cs`、`SpaceVersionCloneRelationalEdgeTests.cs`、`SpaceVersionCloneSqlServerTests.FloorRecoveryTests.cs`
- `CP6.Space.IntegrationTests/` 下的 `SpaceVersionCloneSqlServerTests.cs`、`SpaceWmsAdoptionServiceTests.cs`、`SqlServerFactAttribute.cs`
- `CP6.Tests/` 下的 `EstimateCalcServiceTests.cs`、`SpaceSqlIntegrationTests.cs`、`WmsProductionLocalTransactionTests.cs`、`WmsProductionSqlServerTests.cs`
- `CP6.Tests/DatabaseCompatibility/` 下的 `CoreBusinessRelationalFixture.cs`、`GdprRelationalRollbackTests.cs`、`GdprRelationalTests.cs`、`MesReportsRelationalTests.cs`、`PurchaseRequestRelationalTests.cs`
- `CP6.Tests/DatabaseCompatibility/` 下的 `ReportParityRelationalTests.cs`、`WorkflowNotificationRelationalTests.cs`、`Wp5ReportsRelationalFixture.cs`
- `CP6.Tests/Erp/` 下的 `BusinessPartnerMappingDecisionHttpPostgreSqlTests.cs`、`BusinessPartnerMappingRenewalMigrationPostgreSqlTests.cs`、`BusinessPartnerMappingRenewalPostgreSqlTests.cs`、`BusinessPartnerMappingRenewalRacePostgreSqlTests.cs`、`BusinessPartnerSupplementAuthorityPostgreSqlTests.cs`
- `CP6.Tests/Erp/` 下的 `Wp0511SourceCheckPostgreSqlTests.cs`
- `CP6.Tests/Fin/` 下的 `BudgetLineBreakdownTests.cs`、`BudgetLineVersionConcurrencySqlServerTests.cs`、`BudgetSqliteTests.cs`
- `CP6.Tests/Infra/` 下的 `OaP0SharedStageSqlServer.cs`、`SqlServerFactAttribute.cs`、`WmsProductionFactAttribute.cs`
- `CP6.Tests/Oa/` 下的 `OaP0HistoricalSqlServerTests.cs`、`OaP0ModelTests.cs`
- `CP6.Tests/Persistence/` 下的 `DatabaseFailureClassifierTests.cs`、`DatabaseInitializationModeTests.cs`、`DatabaseMigrationOwnershipTests.cs`、`DatabaseModelCompatibilityTests.cs`、`DatabaseProviderTests.cs`
- `CP6.Tests/Persistence/` 下的 `DatabaseResourceLockTests.cs`、`DatabaseSharedContextTests.cs`、`DatabaseUtcClockTests.cs`、`DatabaseWiringTests.cs`、`IdentitySnapshotBatchSqlServerTests.cs`
- `CP6.Tests/Persistence/` 下的 `OwnedFixtureSelectionTests.cs`、`OwnedTestDatabaseTests.cs`、`QuotationAuditColumnCapacityRepairTests.cs`
- `CP6.Tests/Persistence/Fixtures/` 下的 `sql-server-d6074aaa-contracts.json`
- `CP6.Tests/Pur/` 下的 `PurchaseRequestApprovalSqlServerTests.cs`
- `CP6.Tests/Space/` 下的 `SpaceAuditLedgerTests.cs`、`SpaceAuditQueryServiceTests.cs`、`SpaceIntegrationEventOccurredAtUtcSqlServerTests.cs`
- `CP6.Tests/Sys/` 下的 `ProductionConfigurationValidatorTests.cs`、`ProductionReadinessHealthCheckTests.cs`、`RefreshTokenSqliteTests.cs`、`RoleTenantIsolationTests.cs`
- `CP6.Tests/Wf/` 下的 `ServiceJobScanTests.cs`、`SubFlowTestHarness.cs`、`WorkflowSqliteSchema.cs`

#### 3.1 独立工具、源库演练及其测试（102 个文件）

- `contracts/c04a/` 下的 `TargetRollbackProtocol.cs`
- `eng/crm/browser-fixture/` 下的 `CP6.Oidc.BrowserFixture.csproj`、`FixturePermission.cs`、`Program.cs`
- `eng/crm/erp-integration-tests/` 下的 `BusinessPartnerSqlTests.cs`、`CP6.ErpIntegration.SqlTests.csproj`、`ErpRelationalFixture.cs`、`ErpReplaySerializationRelationalTests.cs`、`OrderSqlTests.cs`
- `eng/crm/erp-integration-tests/` 下的 `OwnedFixtureSelectionTests.cs`、`SqlDatabaseFixture.cs`、`SqlFailureProbe.cs`
- `eng/crm/erp-live-fixture/` 下的 `Initialize.cs`、`Operations.cs`、`Snapshot.cs`、`SqlOwnership.cs`、`StorageFault.cs`
- `eng/crm/identity-events-fixture/` 下的 `BusinessCases.cs`、`IdentityLiveFixture.cs`、`Program.cs`、`ProviderCases.cs`、`ProviderDispatcherCases.cs`
- `eng/crm/identity-events-fixture/` 下的 `ProviderDispatcherFailureCases.cs`、`ProviderFixtureSupport.cs`、`ProviderHttpCases.cs`、`ProviderServiceRevocationCases.cs`
- `eng/crm/legacy-exit-tests/` 下的 `CP6.Crm.LegacyExit.Tests.csproj`、`LegacyExitModelTests.cs`、`LegacyExitSqlTests.cs`
- `eng/crm/legacy-model-fixture/` 下的 `LegacyCrmFixtureContext.cs`
- `eng/crm/source-fence-rehearsal/` 下的 `Invoke-RestoredAcceptance.ps1`、`New-SourceRestore.ps1`、`Test-RestoreInputGuards.ps1`、`source-metadata.sql`
- `eng/crm/source-fence-tests/` 下的 `ActualSourceFreezerTests.cs`、`ActualSourceInspectorTests.cs`、`CP6.Crm.SourceFence.Tests.csproj`、`LocalSqlContainerTests.cs`、`SourceFenceTests.cs`
- `eng/crm/source-fence-tests/` 下的 `SqlFixture.cs`
- `eng/database-compatibility/` 下的 `OwnedTestDatabase.cs`、`required-cases.json`
- `eng/pg-baseline/` 下的 `Test-Cp6PgBaseline.ps1`
- `eng/wp01-01/decision-closure/` 下的 `build_candidate.py`
- `eng/wp02-02/storage-inventory/` 下的 `build_inventory.py`
- `tools/` 下的 `Invoke-SpaceGaReleaseRehearsal.ps1`、`Test-SpaceGaCadStartEvidence.ps1`、`Test-SpaceGaEvidence.Tests.ps1`、`Test-SpaceGaManualModelingEvidence.Tests.ps1`、`Test-SpaceGaManualModelingEvidence.ps1`
- `tools/` 下的 `Test-SpaceGaReleaseRehearsalEvidence.Tests.ps1`、`Test-SpaceGaReleaseRehearsalEvidence.ps1`、`Test-SpaceGaThreePathEvidence.Tests.ps1`、`Test-SpaceGaThreePathEvidence.ps1`
- `tools/CP6.Crm.SourceFence/` 下的 `ActualSourceFreezer.Recovery.cs`、`ActualSourceFreezer.RecoveryTargets.cs`、`ActualSourceFreezer.cs`、`ActualSourceInspector.cs`、`CP6.Crm.SourceFence.csproj`
- `tools/CP6.Crm.SourceFence/` 下的 `LocalSqlContainerInspector.cs`、`SourceFence.cs`
- `tools/CP6.DatabaseCompatibility.ApplicationProbe/` 下的 `NativeSnapshot.cs`、`ProbeArguments.cs`、`ProbeContexts.cs`、`ProbeHost.cs`
- `tools/CP6.DatabaseCompatibility.MigrationProbe/` 下的 `Program.cs`、`Wp2CatalogGates.cs`、`Wp2CatalogNegativeControls.cs`、`Wp2ConstraintWriteGates.cs`、`Wp2FinanceGates.cs`
- `tools/CP6.DatabaseCompatibility.MigrationProbe/` 下的 `Wp2MigrationHistoryGates.cs`、`Wp2OrderRelationWriteGates.cs`、`Wp2QuotationAuditWriteGates.cs`、`Wp2RawOrderGates.cs`、`Wp2SeedGates.cs`
- `tools/CP6.DatabaseCompatibility.MigrationProbe/` 下的 `Wp2SqlUpgradeGates.cs`、`Wp2WriteGates.cs`、`Wp6MigrationOwnership.cs`
- `tools/CP6.DatabaseCompatibility.Probe/` 下的 `CP6.DatabaseCompatibility.Probe.csproj`、`PlatformExperiments.cs`、`ProbeDatabase.cs`、`ProbeDdl.cs`、`ProbeModels.cs`
- `tools/CP6.DatabaseCompatibility.Probe/` 下的 `ProbeResults.cs`、`ProbeSafety.cs`、`Program.cs`、`TokenExperiments.cs`、`TransactionExperiments.cs`
- `tools/CP6.DatabaseCompatibility.RuntimeProbe/` 下的 `FailureGates.cs`、`IdentityCursorGates.cs`、`IdentityPageSnapshotGate.cs`、`Program.cs`、`ResourceLockGates.cs`
- `tools/CP6.DatabaseCompatibility.RuntimeProbe/` 下的 `RuntimeFixture.cs`、`SharedContextGates.cs`、`TransactionFailureGates.cs`、`WorkSlotClaimGates.cs`
- `tools/CP6.DatabaseCompatibility.TextProbe/` 下的 `CP6.DatabaseCompatibility.TextProbe.csproj`、`Program.cs`
- `tools/CP6.DatabaseTransfer/` 下的 `CP6.DatabaseTransfer.csproj`、`Program.cs`
- `tools/CP6.Space.CadStartAcceptance/` 下的 `Program.cs`

#### 3.2 编排、环境配置和历史部署脚本（11 个文件）

- 仓库根目录下的 `.env.example`、`docker-compose.yml`、`docker-start.bat`
- `deploy/` 下的 `export-langs.sql`、`import-langs.sql`
- `deploy/demo/` 下的 `compose.yaml`（历史 SQL Server 副本）
- `deploy/production/sql/main-sync-20260808/` 下的 `00-preflight.sql`、`01-cp6-context.sql`、`02-space-context.sql`、`03-postflight.sql`
- `k8s/` 下的 `db-deployment.yaml`

#### 3.2 脚本（37 个文件）

- 仓库根目录下的 `redeploy-cp6uk.ps1`、`start-wms-phase1.ps1`
- `CP6.Client.Api/scripts/` 下的 `update-openapi-client-surface.ps1`
- `docs/development/tools/` 下的 `manage_roadmap.py`、`test_acceptance_basis.py`
- `scripts/` 下的 `Backup-Cp6DevDatabase.ps1`、`Cp6.Sqlcmd.psm1`、`Import-Cp6DevSnapshot.ps1`、`Invoke-Cp6DaytimeServer.ps1`、`Invoke-Cp6LabEnvironment.ps1`
- `scripts/` 下的 `OaP0StagingDrill.Common.psm1`、`Test-Cp6DatabaseCompatibility.ps1`、`Test-OaP0StagingDrill.ps1`、`Wait-Cp6DevBackupReadiness.ps1`、`audit-log-monitor.ps1`
- `scripts/` 下的 `db-backup.ps1`、`invoke-oa-p0-staging-drill.ps1`、`test-cp6-dev-backup-readiness.ps1`、`test-cp6-dev-data-safety-contract.ps1`、`test-cp6-sqlcmd-resolution.ps1`
- `scripts/` 下的 `test-deploy-agent-readiness-contract.ps1`、`test-dev-cd-contract.ps1`、`test-r2-artifacts.ps1`、`test-r2-deployment-contract.ps1`、`test-r2-deployment.ps1`
- `scripts/` 下的 `test-r2-source-gate.ps1`、`verify-oa-p0.ps1`
- `scripts/database-compatibility/` 下的 `DatabaseCompatibilityBaseline.psm1`、`DatabaseCompatibilityEntries.psm1`、`DatabaseCompatibilityLifecycle.psm1`、`DatabaseCompatibilityResults.psm1`、`Test-DatabaseCompatibilityApplication.ps1`
- `scripts/database-compatibility/` 下的 `Test-DatabaseCompatibilityCleanup.ps1`、`Test-DatabaseCompatibilityEntries.ps1`、`Test-DatabaseCompatibilityLifecycle.ps1`、`Test-DatabaseCompatibilityResults.ps1`、`Test-DatabaseCompatibilityRunner.ps1`

#### 3.3 流水线和门禁（5 个文件）

- 仓库根目录下的 `azure-pipelines-deploy-agent-readiness.yml`、`azure-pipelines-dev.yml`
- `.github/workflows/` 下的 `r2-candidate.yml`、`wms-production-sql.yml`
- `scripts/` 下的 `check-workflows.mjs`

#### 3.4 使用说明与当前合同（81 个文件）

- 仓库根目录下的 `DEVELOPMENT-GUIDE.md`、`README.md`
- `deploy/` 下的 `runbook.md`
- `deploy/demo/` 下的 `README.md`（停用说明和后续演示方案）
- `deploy/lab/` 下的 `README.md`
- `deploy/production/sql/main-sync-20260808/` 下的 `README.md`
- `docs/approval/` 下的 `01-org-model.md`、`02-form-runtime.md`、`08-data-storage.md`、`README.md`
- `docs/architecture/` 下的 `CODEMAP.md`、`PROJECT_STRUCTURE.md`
- `docs/client/` 下的 `README.md`
- `docs/client/r2/` 下的 `01-production-inputs-raci.md`、`02-signing-candidate-artifacts.md`、`03-compose-kubernetes-deployment.md`、`README.md`
- `docs/crm/` 下的 `C01-SERVICE-IDENTITY.md`、`C04B-SIMULATED-ACCEPTANCE.md`、`CP6-SAAS-V1-PUBLIC-CONTRACT.md`、`CRM-OIDC-FIRST-SLICE.md`、`CRM-PRODUCT-FRAMEWORK.md`
- `docs/crm/` 下的 `CRM-V1-EXECUTABLE-SPEC.md`、`CRM-V1-PRD.md`
- `docs/development/` 下的 `05-implementation-assessment.md`、`07-detailed-tasks.md`、`08-postgresql-baseline.md`、`engineering-baselines-v1.md`、`engineering-iteration-v1.md`
- `docs/development/` 下的 `engineering-source-check-v1.md`、`location-hierarchy-v1.md`
- `docs/development/contracts/` 下的 `security-log-field-disposition-v1.md`
- `docs/devops/` 下的 `AZURE-PIPELINES-PLAN.md`、`CP6DB-POSTGRESQL-LOCAL-COPY.md`、`DATABASE-COMPATIBILITY.md`、`DEPLOY-AGENT-READINESS.md`、`DEV-AUTOMATIC-DEPLOYMENT.md`
- `docs/devops/` 下的 `ENVIRONMENT-STRATEGY.md`、`README.md`、`RELEASE-CD-ENGINEERING-CLOSEOUT.md`
- `docs/devops/adr/` 下的 `ADR-DEVOPS-001-RELEASE-AUTHORITY-AND-REGISTRY.md`
- `docs/manuals/` 下的 `00-CP6系统总览说明手册.md`、`CP6_全機能一覧と業務フロー.md`、`business-flow-walkthrough.md`
- `docs/oa/` 下的 `01-form-engine.md`、`08-data-storage.md`、`09-cp6-integration.md`、`README.md`、`oa-p0-migration-runbook.md`
- `docs/pub/` 下的 `00-org-model.md`、`01-rbac-multirole.md`、`02-function-permission.md`、`03-data-scope.md`、`05-common-foundation.md`
- `docs/pub/` 下的 `06-attachment.md`、`07-import-export.md`、`08-codegen.md`、`09-integration.md`
- `docs/space/` 下的 `00-data-model.md`、`03-code-engine.md`、`README.md`
- `docs/space/runbooks/` 下的 `publish-recovery.md`
- `eng/crm/browser-fixture/` 下的 `README.md`
- `eng/crm/erp-integration-tests/` 下的 `README.md`
- `eng/crm/erp-live-fixture/` 下的 `README.md`
- `eng/crm/identity-events-fixture/` 下的 `README.md`
- `eng/crm/source-fence-rehearsal/` 下的 `README.md`
- `eng/crm/source-fence-tests/` 下的 `README.md`
- `k8s/` 下的 `README.md`
- `migration/` 下的 `README.md`
- `tools/CP6.Crm.SourceFence/` 下的 `ACTUAL-FREEZE.md`、`ACTUAL-INSPECTION.md`、`LOCAL-CONTAINER.md`、`README.md`
- `tools/CP6.DatabaseCompatibility.ApplicationProbe/` 下的 `README.md`
- `tools/CP6.DatabaseCompatibility.MigrationProbe/` 下的 `README.md`
- `tools/CP6.DatabaseCompatibility.Probe/` 下的 `README.md`
- `tools/CP6.DatabaseCompatibility.RuntimeProbe/` 下的 `README.md`
- `tools/CP6.DatabaseCompatibility.TextProbe/` 下的 `README.md`
- `tools/CP6.Space.CadStartAcceptance/` 下的 `README.md`
- `tools/crm-legacy-inventory/` 下的 `README.md`
