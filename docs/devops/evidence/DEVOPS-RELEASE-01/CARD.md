# DEVOPS-RELEASE-01 · 发布链对齐 PostgreSQL 与两机联合开发

- **状态**　只登记，未开工。排在 DEVOPS-LINUX-03 完成后。
- **卡型**　DevOps 治理卡，沿用 [DEVOPS-PGBASE-01](../DEVOPS-PGBASE-01/DELIVERY.md)（#1414）的登记方式，不进 roadmap。
- **授权**　2026-12-14 用户确认「登记，不开工」。2026-12-16 确认以下取舍标准和数据库基线。本次仅登记下列工作，现行发布规范、门禁和环境保持不变。

## 现状与问题

2026-12-14 总控按 `origin/main@fa1203bd` 核对了发布流程。结合[两机长期联合开发决定](../../../development/decisions/DECISION-20261216-two-host.md#两机长期联合开发)，开工时需复核以下依赖。

1. **数据库**　[DEV CD](../../../../azure-pipelines-dev.yml) 对宿主 SQL Server 的 `CP6_DEV` 做 `COPY_ONLY` 备份和 `RESTORE VERIFYONLY` 校验。[演示站](../../../../deploy/demo/README.md)使用 SQL 副本和 `cp6_default` 网络。[R2 主规范](../../../client/r2/README.md)和候选、源码、迁移及清单门禁仍以 SQL Server 为基线，现有 `LatestMigration` 只记录一条链的最新迁移。
2. **宿主**　DEV CD 绑定 `CP6-Deploy` 池的 Windows Agent，依赖 Windows PowerShell 5.1 和 Docker Desktop。Azure 制品桥使用 `Default` 池，原核对记录中的 Agent 为本机 `CP6-Windows`。本机 `cp6-demo` 为 `cp6.uk` 提供演示。需分别评估 DEV 发布链和演示站对后续工作和开发进度的影响。
3. **触发方式**　`client-contract.yml` 仅允许 `workflow_dispatch`，[Azure 制品桥](../../../../azure-pipelines.yml)配置为 `trigger: none`。两步都需手动运行，之后 DEV CD 才可能按上游成功事件及开关自动部署。相关手册需统一说明触发条件和授权边界。

## 已裁决事项

1. **Azure DEV 发布链**　若阻碍后续工作或拖慢开发进度，就不保留。停用、移植或运行发布链的每次实际操作均须单独取得用户明确授权。
2. **`cp6.uk` 演示站**　若阻碍后续工作或拖慢开发进度，就不保留。下线、迁移、切换 Tunnel 或恢复数据的每次实际操作均须单独取得用户明确授权。
3. **正式发布数据库**　采用 PostgreSQL 18.7。升级到 PostgreSQL 19 另立卡验证。

### 每次发布的数据库基线

- **Schema**　以该次发布冻结的 `main` 完整提交 SHA 为准，纳入[迁移目录](../../../../CP6.Persistence.PostgreSql/Migrations/)下 `Core`、`ErpIntegration`、`IdentityPriority`、`Space` 四条 PostgreSQL 迁移链的全部迁移。按[各自的迁移历史表](../../../../CP6.Core/Persistence/DatabaseMigrationProfile.cs#L30-L42)逐链核对。
- **生产首装**　从空库开始，按规定顺序前向应用全部迁移，再核对四条链的迁移记录。
- **数据备份**　PGBASE 带数据备份仅用于恢复和升级验证，禁止用于生产首装或确定发布 schema。

## 待决事项

- 开工时决定 `release-manifest.json` 是否从 Schema 2 升为 Schema 3，明确四链完整性校验和历史 Schema 2 清单的读取方式。
- .NET 运行时是否升级仍待用户裁决。

## 开工后的工作清单

1. 修订 [ADR-DEVOPS-001 门禁矩阵](../../adr/ADR-DEVOPS-001-RELEASE-AUTHORITY-AND-REGISTRY.md#5-github-r2-与-azure-等价矩阵)第 84 行，将 SQL Server 集成门禁改为 PostgreSQL 集成门禁。保留 GitHub R2 与 GHCR 的唯一生产候选和部署权威，Azure Shadow 只读验证。
2. 将 [R2 规范](../../../client/r2/README.md)中的生产输入、签名候选、Compose/Kubernetes 部署和迁移验收从 SQL Server 改为 PostgreSQL。同步 [DevOps 入口](../../README.md)、[发布流程](../../RELEASE-PROCESS.md)及[数据库选择与恢复](../../DATABASE-COMPATIBILITY.md)。
3. 将 [r2-candidate.yml](../../../../.github/workflows/r2-candidate.yml) 和 [wms-production-sql.yml](../../../../.github/workflows/wms-production-sql.yml) 的 SQL Server 服务与测试入口迁至 PostgreSQL，覆盖 WMS、OIDC 和 C02。候选阶段从冻结提交提取四链完整清单，替换扫描 `CP6.Core/Migrations` 只取最后一项的做法。
4. 将 `scripts/test-r2-source-gate.ps1`、`scripts/test-r2-artifacts.ps1`、`scripts/test-r2-deployment.ps1` 及 `scripts/test-r2-deployment-contract.ps1` 从 SQL Server 改为 PostgreSQL。按选定的清单版本核对 Provider、引擎版本、四链迁移 ID 与摘要、初始化制品哈希。同步 `deploy-r2.ps1`、`r2-deploy.yml`、`/health/release` 和 Shadow 校验脚本及夹具，验证缺链、缺项或摘要不符时拒绝放行。
5. 按两项取舍标准记录 DEV 发布链与演示站的处置意见，更新 [DEV 手册](../../DEV-AUTOMATIC-DEPLOYMENT.md)、[演示站手册](../../../../deploy/demo/README.md)和 [CLAUDE.md 部署入口](../../../../CLAUDE.md#部署相关入口)。若保留 DEV 链，评估并改造 Agent 池、Shell、部署就绪检查及 PostgreSQL 备份与恢复校验（`pg_dump`、`pg_restore`）。

本卡不执行 Actions、Azure 流水线、发包、部署、Tunnel 切换、真实库迁移或恢复。每次实际操作仍须单独取得用户明确授权。签名、扫描、SQL/E2E、环境审批和运行身份核对继续执行。

## 预算

文档修订为 S，约 3 小时。R2 门禁改造、DEV 链移植和演示站迁移按实际范围另估，沿用 `split_at_ratio` 1.5。
