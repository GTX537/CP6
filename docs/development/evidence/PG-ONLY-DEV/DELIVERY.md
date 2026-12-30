# PG-ONLY-DEV 交付说明

本次只交付 DEV 编排、脚本、合同和本机隔离演练。没有部署、触发流水线、拉镜像或访问真实数据库。起点为 `52c85d877df93831e37e07c24665d65a29c4099a`，已含 PG-ONLY-01。切换时使用[一页操作单](../../../devops/DEV-AUTOMATIC-DEPLOYMENT.md)和[Lab 说明](../../../../deploy/lab/README.md)。

## 原入口与保护对照

| 原合同 | 本次落实 | 依据 |
| --- | --- | --- |
| DEV 使用宿主实例，UAT、PROD-LAB 共用脚本 | 仅 DEV 叠加 `dev.yaml`，固定 `postgres:18.7` 和项目卷，不发布数据库端口，拒绝类型、地址和外部默认连接覆盖 | `deploy/lab/compose/dev.yaml`、`test-cp6-lab-environment-contract.ps1`、`test-cp6-dev-postgres-contract.ps1` |
| 自动开关、触发分支、成功制品、锁内 main 新鲜度、串行环境锁 | 保留分类、构建、锁内复查和重试证据名。宿主锁从数据库准备一直持有到 Web 验证结束 | `azure-pipelines-dev.yml`、`Invoke-Cp6LabEnvironment.ps1`、`test-dev-cd-contract.ps1` |
| 2048 MiB、连续三次新连接、10 秒间隔、600 秒窗口、登录和查询各 5 秒 | 每次新建 TCP psql，核对数据库、身份、读权和非恢复状态。低内存不访问库，失败重计，证据不含原始异常 | `Wait-Cp6DevBackupReadiness.ps1`、`test-cp6-dev-backup-readiness.ps1` |
| 独立备份身份、唯一文件、校验、停机前验证 | pg_dump 自定义格式，SHA-256 旁文件和二次摘要，真实恢复到随机新库并核对表名、行数、行摘要。仅清理本次成功创建的库，任何失败阻断迁移 | `Backup-Cp6DevDatabase.ps1`、`test-cp6-dev-postgres-rehearsal.ps1` |
| 固定 API/Web 镜像，停旧应用后才迁移，健康与身份核对后才继续 | 仍校验构建和运行镜像 ID、版本与完整 SHA。数据库项目、卷和镜像也要匹配。一次性 db-init 使用迁移登录，API 不初始化，失败不自动套回旧版 | `test-cp6-dev-data-safety-contract.ps1`、`test-cp6-lab-environment-contract.ps1` |
| 不覆盖私人库，不清卷，不切公网 | 删除仅能处理旧 .bak 的 Import、sqlcmd 解析和专属用例。既有 Export 不在改动清单，传旧路径或缺少容器 ID 时新备份入口直接拒绝。白天服务器操作根项目，未改。演示、Tunnel 和生产 R2 均无修改 | `Export-Cp6DevSnapshot.ps1`、`Invoke-Cp6DaytimeServer.ps1`、白天服务器和 Tunnel 合同 |

## 各入口权限

| 入口 | 身份与权限 | 拒绝与恢复 |
| --- | --- | --- |
| 宿主编排 → 数据库初始化 | 仅容器本地 postgres 用 peer 建三种独立登录、设库属主和默认权限。已有角色不覆盖口令，异常成员关系或高权限拒绝。禁用管理员口令登录。 | 角色不符停止，由管理员核实后再获准执行。 |
| 备份 → 恢复 | 备份角色有 CONNECT、pg_read_all_data 和完整读取行策略表所需的 BYPASSRLS，无业务写权和建库权。这是专用集群的全库读取身份，不得给 API。管理员仅创建、删除本次临时库。迁移登录以普通库属主每批恢复 200 个对象，不重新导入角色和 ACL。 | 无法恢复、源数据并发改变或核对失败均不迁移，保留转储，修复并重新验证。 |
| db-init → API | 迁移登录为库属主，非集群超级用户。public 业务表默认 DML、序列使用和读取给运行登录，模块迁移按直接授权派生。收回四套历史写权，运行登录无建库、建模式、建表与临时表权限。 | 迁移或运行授权未通过，应用保持维护状态，核查后前滚。 |
| 认证前恢复准入 → 会话 | 普通库沿用 pg_catalog、pg_database、current_database() 与 shobj_description 的默认读执行权限，不给恢复标记专属权限。认证模式使用权、身份表、认证锁及其内层管理员保护锁，根表只需读取与 revision 列更新。 | 演练从普通角色调用认证锁。未用真实账号登录，HTTP 会话留到获准切换时验收。 |
| 空间审计和当前性 | public 下 Space_AuditEvent 继承业务写权，cp6_cp936_length_v1(text) 沿用基线函数权限。受保护模式的 job_inputs 由既有迁移派生读权。没有新增 GET、业务请求、触发器或验证函数。 | 本卡不改变 HTTP 审计失败及原键恢复语义。未声明所有模块路径已验收。 |

## 验收和剩余出口

本卡为专项派工，基线 `task-definitions.json` 和 `roadmap.json` 无同名条目或依赖边。不写台账。PG-ONLY-01 是派工明确前置，已在基线合入。新 PostgreSQL 入口由 DEV Lab 和 Azure 部署脚本实际引用。真实切换、操作系统授权、Docker/Azure 现场核对仍须单独批准，未指定后续责任卡。

## 本机验证

证据目录为 `D:/CP6-test-artifacts/PG-ONLY-DEV/20261230T172804Z/`。所有构建、用例分别经过 heavy-guard，测试串行。Windows PostgreSQL 18.6 在 127.0.0.1:55850 逐次新建隔离集群。演练用私有管道提供随机初始值，仅在本轮测试进程内使用合成配置。替换 Docker 命令入口，实际调用 psql、pg_dump、pg_restore、构建出的宿主和真实 EF 迁移。

| 验收 | 证据及结果 |
| --- | --- |
| 十项目 Release | `build-release.log`，CP6.Tests 和 CP6.TenantStorage 的依赖并集，/m:2，无编译错误，分别 316 和 1 条警告，构建后关闭服务。未运行全量回归。 |
| 编排与原保护 | `red.log` 先命中旧实现四处缺口。`contracts1.log` 十组通过，含 DEV、UAT、PROD-LAB 参数渲染、七项错误输入、六项就绪行为、制品和发布策略、代理与两项独立项目边界。末版备份与旧快照拒绝合同见 `contracts2.log`。 |
| 首次和重复 | `pg10.log`，管理员和租户各 1，Core、Space、IdentityPriority、ErpIntegration 分别 402、9、1、4 条。重复初始化计数及用户行摘要相同。`pg6.log` 确认宿主自身拒绝 SqlServer。 |
| 两版迁移 | `pg8.log`，在独立库用同一迁移程序集执行到 20270115100000_PurchaseRequestDecisionsV1，再交由 DatabaseInit 前滚到 20270117100000_QuoteAllocationLedgerV1。原 401 条历史摘要相同。未伪造旧历史，未反向迁移。 |
| 普通角色 | `pg5/postgres.log` 的认证内层权限错误已修复。`pg10.log` 证实运行登录能调用认证锁、读取身份表和空间输入，建表、建模式、建临时表均被拒绝。备份登录写业务表被拒绝。 |
| 真实备份和恢复 | `pg6/postgres.log` 发现只读成员仍受行级策略限制。`pg9/postgres.log` 发现整库单事务耗尽默认锁空间。修正后 `pg10/seeded.json` 和 `pg11/empty.json` 分别核对 8,563,631 和 1,950 字节转储、SHA-256、真实临时库数据和清理结果。 |
| 失败关闭 | `pg11.log`，让原生转储与恢复工具尝试不可用角色，实际失败。编排只走到 PostgreSQL 启动和容器定位，未停旧应用、未迁移。恢复失败也没有成功证据或遗留临时库。 |

未覆盖 `postgres:18.7` 镜像实际启动、容器内 peer 与 SCRAM 接线、卷持久性、部署代理权限、真实 Azure 变量和锁、现场制品与 API/Web 健康身份、公网验证及人工灾备恢复。没有把静态检查或临时库结果当作现场切换。切换后仍须按操作单单独核实。
