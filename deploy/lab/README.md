# CP6 本机 Lab 编排

| 环境 | Compose 项目 | Web | API | RabbitMQ 管理页 | 数据库 |
| --- | --- | ---: | ---: | ---: | --- |
| DEV | `cp6-dev` | 18080 | 19991 | 16072 | 容器内 `cp6_dev_pg` |
| UAT | `cp6-uat` | 28080 | 29991 | 26072 | 原配置 `CP6_UAT` |
| PROD-LAB | `cp6-prod-lab` | 38080 | 39991 | 36072 | 原配置 `CP6_PROD_LAB` |

DEV 切换依照[一页操作步骤](../../docs/devops/DEV-AUTOMATIC-DEPLOYMENT.md)。本次没有执行环境切换。演示站、私人根项目和公网入口各自独立。UAT 与 PROD-LAB 只使用原有 `compose.yaml` 和原端口、DPAPI 配置。本次未切换两者，现行宿主已拒绝旧数据库类型，不能据此推广新制品。PROD-LAB 仅用于实验，不能替代生产门禁。

## DEV 执行边界

- 使用 PowerShell 7，脚本按项目合并 `compose/compose.yaml` 和 `compose/dev.yaml`。PostgreSQL 18.7 仅在项目网络内提供服务，独占 `cp6-dev_pg-data`。不可把 `postgres` 映射到外部地址，不接受旧的 `-SqlHost`、`-SqlPort` 或外部默认连接。
- Azure 将原有五项受保护变量定向映射到部署进程。迁移、运行和备份使用独立登录。数据库管理员只从容器本地以 peer 方式建角色和核对临时库。脚本在受限临时目录分别生成迁移、运行、消息服务的 raw env 文件，结束时清理。不得记录展开后的 Compose 配置、容器环境或原始数据库错误。
- `Build` 仍封装已核对的 CI 制品。DEV `Deploy` 只接受不可变的 API 和 Web 镜像 ID。宿主锁覆盖 PostgreSQL 就绪、备份恢复、基础设施、停旧应用、一次性迁移、权限复核、API 与 Web 验证。运行进程跳过数据库初始化。失败后保留证据、卷和转储，不自动启动旧版 API。
- `Stop` 仅停止该项目容器。禁止清卷、删除旧库、从旧快照导入或使用根项目白天服务器脚本操作 DEV。
- 先按操作单排除旧服务自启风险并留存受保护项目基线。仅手动获准首次切换且目标容器和卷均不存在时勾选 `firstDevDatabase`。日常重发要求已有容器和独占外部卷，缺失即停。不得用 Compose 单独建库。
- 现场核实 Docker 磁盘映像目录和两盘空间预算，设置 `CP6_DEV_DOCKER_DATA_PATH`、`CP6_DEV_DUMP_MIB`、`CP6_DEV_RESTORE_MIB`。证据按当前运行和轮次分目录，禁止覆盖或重定向。转储只覆盖快照时可见的提交，恢复会丢失之后到停应用之间的写入。

## 离线核对

在仓库根目录、无真实配置的独立进程中运行下列合同。使用模拟输入，只渲染 Compose，无需启动 Docker 引擎。开发席位执行时仍须逐次经过本机重任务锁。

```powershell
pwsh -NoProfile -File scripts/test-cp6-lab-environment-contract.ps1
pwsh -NoProfile -File scripts/test-cp6-dev-postgres-contract.ps1
pwsh -NoProfile -File scripts/test-cp6-dev-backup-readiness.ps1
pwsh -NoProfile -File scripts/test-cp6-dev-data-safety-contract.ps1
```

`scripts/test-cp6-dev-postgres-rehearsal.ps1` 另需已构建的 Release 宿主、本机 PostgreSQL 18 客户端和服务端工具、新的证据目录及独占环回端口。它自建并停止演练集群，保留本轮证据，不连接已有服务。
