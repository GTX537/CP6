# PostgreSQL 测试库模板

仅适用于 `CP6.Tests` 自建、按分区销毁的 PostgreSQL 实例。默认启用。要对照原路径，在启动跑测器的进程中设置 `CP6_TEST_PG_TEMPLATE=0`；取消设置后恢复默认。开关不改变发现、分区、端口分配、用例数量或断言。

| 入口 | 模板内容 | 复制后执行 |
| --- | --- | --- |
| `TenantManagementPostgresFixture.CreateIsolatedDatabaseAsync()` | Core、IdentityPriority 顺序迁移到最新版本 | 各用例的租户、用户、权限和业务数据 |
| `CommercialProtectionScenario.CreateAsync` 的普通路径 | Core、ErpIntegration 顺序迁移到最新版本 | 场景授权、测试表、密钥目录和业务原件 |
| `CurrentPermissionPostgresFixture.CreateTables` | 只建原模型差异中选定的权限表 | 用例专属的角色、成员和字段权限 |

每个实例只在首次需要时建对应模板。完整迁移按上下文顺序、迁移 ID、模型快照和程序集版本区分；部分建表按实际生成的 SQL 区分。在 `postgres` 上取会话级咨询锁，锁内复查目录。先在随机临时库执行初始化，关闭连接并禁止连接后才改为正式模板名。只复制封存的模板，不从测试中正在使用的数据库复制。模板与副本随本分区一起清理，不跨实例、分区或运行共享。

Windows 下的两种完整模板使用 `FILE_COPY`，权限子集和其他平台使用 `WAL_LOG`。前者会引入检查点，效果受文件数、磁盘和宿主负载影响。保留原实例的持久性设置。对照时同时检查包含检查点和清理的组总耗时，不只看复制语句耗时。

对象定义、对象授权、默认权限和迁移种子随库复制。Core 副本交付前重新生成恢复纪元和语言修订 UUID，防止不同库共享版本标识。菜单创建时间保留真实迁移时刻。集群角色及成员关系不是每库副本，数据库本身的授权和配置也不能靠模板复制。新增迁移涉及这些内容或依赖当前库名、OID、时间、随机种子时，先验证独立迁移库和复制库的差异；不等价就保留逐库初始化。不要把用例专属授权或数据提前放入模板。

语言修订在副本上用 `ALTER COLUMN ... TYPE uuid USING gen_random_uuid()` 按行重算。不能用普通 `UPDATE`，否则会触发语言写门，错误推进 `cp6_platform_admin_guard_v1.root.revision`。不关闭触发器，也不回写修订号。

等价性分两步验证：直建库封存后复制，逐字节比较数据转储；另对独立直建库和实际夹具副本比较结构、授权、行数和数据摘要。独立迁移只规范化 `restore_epoch.version`、`Sys_Langs.LanguageRevision` 和 `Sys_Menus.CreateDate`。前两项检查 UUID v4 和跨库唯一性，第三项保留时间顺序和相等关系；其余值包括迁移历史和序列状态不替换。

## 必须直接建库的路径

- 共享库继续按原顺序执行迁移。Space 等在已有业务数据上追加迁移的入口不替换整个库。
- 指定 `targetMigration`、前滚、旧布局升级、重放迁移、生成器、目录与依赖定义核对不能使用复制代替迁移。需从最新版本重放迁移时，显式走直建入口。
- 逻辑恢复的目标始终是空库，仍使用原 `pg_restore`，不从模板恢复。

## 定向验证

用现有 `eng/development/run-cp6-tests.py` 的 `--filter` 选择 `FullyQualifiedName~PostgresTemplateTests|FullyQualifiedName~TenantTemplateTests`。另跑 `Reviewed_catalog_matches_packaged_migrations` 与 `Identity_dependencies_match_the_reviewed_definitions`。按所在主机的重锁和席位政策运行，复用同一 Release 构建，给每次运行分配新输出目录。检查 `summary.json`、TRX 的计数与跳过项。比较性能时使用相同筛选和分区，分开报告首次建模板成本、用例中位数和包含启动及清理的分区耗时。
