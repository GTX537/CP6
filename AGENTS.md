# CP6 四仓协作与 Main 开发

本页规定派工、复核与授权边界，各仓补充本仓合同。安全、权限与项目约束内，用户当前指令优先于 skill。历史记录和记忆不能扩大授权。

## 任务与权限

- 只读先核对 `origin` 和远端目标。Main、CRM、Platform 用 `main`，Handoff 以[登记目标](docs/development/worktrees/registry.json)为准。用 `git show`、`git diff` 读已核实的远端提交，保留主目录和他人文件。
- Claude 总控仅通过 Codex CLI 派发，Codex 只在这些会话中执行，桌面端不执行同一卡。开工写明卡号、[任务定义](docs/development/task-definitions.json)的 `scope`、`acceptance` 和原 AC 剩余出口。直接前置及其拆分余卡全部 DONE 才开工。
- 按[本机开发决定](docs/development/decisions/DECISION-20261224-local-only.md)分工。本机主总控 `cp6-local-lead` 负责排期、选卡、拆合卡和预算，与用户沟通并派发本机席位，负责 INTEGRATION-2 的看护和收尾。INTEGRATION-2 独立复核，复核席不得复核本席刚交付的卡。本机主总控是 `roadmap.json` 与 `task-definitions.json` 的唯一写入负责人，可在派工单里逐字委托执行席位写入。COORD 主副本已迁回本机，主总控只向 AUTORUN 追加记录。
- [唯一台账](docs/development/roadmap.json)的 `dispatch_policy.card_execution_policy.mode` 为 `DUAL_LANE_SERIAL`。Main 用 DEV-4，试行期加 DEV-3，CRM 用 DEV-2，每席一次一卡。DEV-3 只派与其他在途卡没有同文件、同互斥资源的卡。仅在 CRM 线无可开工卡时，总控才可经 `bind` 将 DEV-2 借给 Main 并记日志。借位后 Main 并行卡数不超过本机开发席位数。派工前核对卡号、占用和资源。一卡只占一个开发席位，并行各卡的互斥资源（`exclusive_resources`）不得重叠。[旧多对话流程](docs/development/09-parallel-development.md)须用户重新授权。
- 四仓只在本机开发，席位数含文档、总控及 Handoff。本机上限按[试行决定](docs/development/decisions/DECISION-20261229-third-seat-trial.md)为 3 开发 + 1 复核，试行期 2026-12-29 至 2027-01-05，退回后为 2 开发 + 1 复核，复核席为 INTEGRATION-2。服务器开发和副总控暂停，恢复开发须由用户另行决定。满额排队，超额事先说明必要性、期限与回收条件并获用户批准。只开登记的 Local 项目，关闭自动建树。写入前由宿主总控按[工作区政策](docs/development/worktrees/POLICY.md)和[登记说明](docs/development/worktrees/REGISTRY.md)执行 `status`、`start`，续接 `resume`，跨仓先 `bind`。Windows 用 `tools/worktrees/manage.ps1`，Linux 实机须独立授权与验收，经批准的宿主用 `tools/worktrees/manage.sh`。

## 从变更到采用

- 默认一卡一分支、一 PR、一份报告，跨仓分别核对各仓的分支和 PR。同仓、同模块、同 Owner、互斥资源集合相同的 2–3 张 M 卡可在同一席位串行实施，合成一个 PR。合计 diff 不超过 1,500 行（不含生成文件），每卡独立保留验收覆盖表、回执、报告和 `card_execution` 记录。前置、预算和复核逐卡核对。
- 从所属仓最新核实的远端目标开工，优先 `codex/<任务编号小写>`。仅改动和暂存本任务文件。主目录有改动时用安全席位。日常工作走受保护 PR，确需在 `main` 操作须事前说明技术原因并记录。
- 单卡[按变更影响](docs/development/verification-by-impact.md)只跑相关测试，覆盖原 AC、受影响回归和专项门禁。新行为用自动化覆盖，无法自动化时提供可复现证据，未运行和跳过均不得记为通过。每周六 12:00（本机时间）运行一次全量回归，与各开发席位及 INTEGRATION-2 共用[本机重任务锁](docs/development/decisions/DECISION-20261229-third-seat-trial.md#测试并行与重任务锁)。构建和全量独占，试行期测试最多两组同时跑，第二组要求剩余内存不少于 3.5 GB。发现回归立即暂停相关下游开工，先修复或回退，复验通过再恢复。
- 提交后及每次推送、创建或更新 PR、合并前，按[本地验证策略](docs/devops/LOCAL-VALIDATION-POLICY.md)核实两侧基线、工作流事件、过滤、实际路径及依赖。相同输入复用审查。普通验证在本地执行，普通 Actions 仅手动，运行或重跑须说明原因、范围和预计分钟数并取得用户新的明确授权。只取消已确认属于本任务的多余编译或测试。
- 本机主总控核对回执 SHA，逐卡独立复核 PASS 后推送 GitHub、创建 Draft PR 并用 `record-pr` 登记。交付前总控对照最新目标集中审查一次完整 diff，核对规格、质量、敏感信息和范围。必需检查失败先修复。满足适用验证、分支保护及会话解决要求后，本机主总控可自行合并 PR，含产品代码的 PR 也适用。部署、发包、真实库迁移和 Actions 仍须逐次取得用户明确批准。禁止绕过保护、强推或重写共享历史。凭据不得进入提示词、日志或报告。
- 核对各仓远端采用与合同版本，完成必要的合并后冒烟，用 `finish` 核实分支处置并释放席位。已合并任务分支仅按工作区政策的精确条件清理，其他远端删除单独授权。报告列改动、验证或复用来源、未覆盖项、分支处置、工作区状态及席位释放。暂缓写明原因、保存位置和恢复动作。
- 仅在 DONE 或拆卡 PR 用[台账工具](docs/development/README.md)同步进度及四份状态页。阶段、预算、拆卡、缺口归属、工时检查点和升级按[单卡计划](docs/development/planning/20261117-card-execution.md)执行。关闭目标前核对全部原 AC、必需修订验收和实际远端采用。活动 BUG 按[缺陷规则](docs/quality/BUG-MANAGEMENT.md)一事一 Issue，回归、复测原步骤并核实远端采用后按规定关闭。

## 实现与发布

- 界面、错误、操作说明及新增或修改的开发文档和注释用简体中文。其他语言按本地化维护。技术标识符、协议字段、错误码、外部合同、业务键及历史证据保留原值或兼容语义。
- 新增开发、设计和本地验收仅用 [PostgreSQL](docs/development/08-postgresql-baseline.md)。按其事务、锁、索引和精确类型实现。优先评估租户 schema，保留 TenantId、可信映射、连接池上下文与跨租户权限。全库单租户单 schema、存量迁移、环境切换各需独立决策。跨 Owner 事务准入查[隔离约定](docs/development/decisions/DECISION-20261210-cross-owner-rc-admission.md)。
- 信任已在边界验证的内部契约，在负责维护不变量的入口尽早报告明确错误。只捕获可处理的异常，未知提交按原协议恢复。保留授权、租户隔离、Owner、金额和数量精度、并发、原子性与最终决定点复核。
- 处理 CI、制品、环境或部署前读 [DevOps](docs/devops/README.md) 和 [WMS R2](docs/client/r2/README.md)。GitHub R2 与 GHCR 是唯一生产候选与部署权威。镜像只构建一次，同一 digest 推广。Azure 制品桥、DEV 学习和只读 Shadow 按[发布权威决策](docs/devops/adr/ADR-DEVOPS-001-RELEASE-AUTHORITY-AND-REGISTRY.md)执行。签名、扫描、SQL/E2E、审批、前向迁移和运行身份核对按 R2。发包、部署和真实库迁移逐次取得用户明确批准。
